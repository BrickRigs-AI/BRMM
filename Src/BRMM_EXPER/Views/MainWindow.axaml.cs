using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BRMM_Core;
using BRMM_EXPER.Functions;
using BRMM_EXPER.Models;
using BRMM_EXPER.Models.Pages;
using BRMM_EXPER.Models.SubPage;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Views;

public partial class MainWindow : Window
{
    private const int MaxHistorySize = 20;

    private const string DownloadIconPath =
        "M11.63,15.51q-0.17-0.06-0.32-0.21L7.7,11.7Q7.4,11.4 7.41,11T7.7,10.3Q8,10 8.41,9.99q0.41-0.01 0.71,0.29L11,12.15V5q0-0.43 0.29-0.71T12,4t0.71,0.29T13,5v7.15l1.88-1.88q0.3-0.3 0.71-0.29T16.3,10.3q0.27,0.3 0.29,0.7T16.3,11.7l-3.6,3.6q-0.15,0.15-0.33,0.21T12,15.58t-0.38-0.06ZM6,20q-0.82,0-1.41-0.59T4,18V16q0-0.43 0.29-0.71T5,15t0.71,0.29T6,16v2H18V16q0-0.43 0.29-0.71T19,15t0.71,0.29T20,16v2q0,0.82-0.59,1.41T18,20H6Z";

    private const string PlayIconPath =
        "M8,17.18V6.82Q8,6.4 8.3,6.11Q8.6,5.82 9,5.82q0.13,0 0.26,0.04T9.53,5.97l8.15,5.18q0.23,0.15 0.34,0.38q0.11,0.23 0.11,0.48t-0.11,0.47t-0.34,0.38L9.53,18.02Q9.4,18.1 9.26,18.14Q9.13,18.18 9,18.18q-0.4,0-0.7-0.29T8,17.18ZM10,12Zm0,3.35L15.25,12L10,8.65v6.7Z";

    public static readonly string ApplicationDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BRMM");

    private static Geometry? _downloadIconGeometry;
    private static Geometry? _playIconGeometry;
    private static readonly HttpClient AuthHttpClient = CreateApiHttpClient();
    private readonly BrmmCoreClient _brmmCoreClient = new(CreateApiHttpClient());
    private readonly ConfigManager _configManager = new();
    internal ConfigManager ConfigManager => _configManager;
    private readonly List<string> _pageHistory = new();
    private string _currentPage = "Home0";
    private string _selectedHomeVariant = AppSettings.HomeVariant;
    private BrmmAdditionalInfo? _additionalInfo;
    private IReadOnlyList<ModCard_v>? _loadedMods;
    private Modpack? _editingModpack;
    private string? _populatedHomeVariant;
    private string? _appliedGameDirectory;
    private bool? _appliedExperimental;
    private bool _isSyncingHomeCombo;
    private bool _isLoadingModpack;
    private bool _isDownloadingModpack;
    private bool _isPlayingGame;
    private DispatcherTimer? _launchAnimationTimer;
    private CancellationTokenSource? _launchWaitCts;
    private CancellationTokenSource? _gameMonitorCts;
    private string _launchBaseText = "Launching Brick Rigs";
    private int _launchDotCount;

    public static event Action<BRMM_Config>? AuthStateChanged;

    private static HttpClient CreateApiHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Launcher/1.0");
        return client;
    }

    private void StartResize(WindowEdge edge, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Normal &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginResizeDrag(edge, e);
        }
    }

    private void LeftResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.West, e);

    private void RightResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.East, e);

    private void TopResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.North, e);

    private void BottomResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.South, e);

    private void TopLeftResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.NorthWest, e);

    private void TopRightResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.NorthEast, e);

    private void BottomLeftResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.SouthWest, e);

    private void BottomRightResize(object? sender, PointerPressedEventArgs e)
        => StartResize(WindowEdge.SouthEast, e);

    public MainWindow()
    {
        InitializeComponent();
        DevLog.Info($"MainWindow starting (AppDir='{ApplicationDirectory}', HomeVariant='{_selectedHomeVariant}').");
        SetupPage.mainWindow = this;
        SetupPage_f();
        HideAllPages();
        ShowPage(_selectedHomeVariant);
        AssignButtonClickEvents();
        SyncHomeComboBoxes(_selectedHomeVariant);
        Program.ProtocolUriReceived += OnProtocolUriReceived;
        _ = LoadModsAsync();
#if !DEBUG
        _ = CheckForAppUpdatesAsync();
#endif
    }

    private async Task CheckForAppUpdatesAsync()
    {
        try
        {
            var cfg = _configManager.GetConfig() ?? _configManager.ReloadConfig();
            bool experimental = cfg?.Experimental ?? false;

            AppUpdateInfo? update = await AppUpdater.CheckForUpdatesAsync(experimental);
            if (update is null)
                return;

            DevLog.Info($"Update available: {update.TagName} ({update.AssetName}).");
            SetDownloadStatus($"Updating to {update.TagName}...", showIndicator: true);
            await AppUpdater.DownloadAndApplyUpdateAsync(
                update,
                status => Dispatcher.UIThread.Post(() =>
                    SetDownloadStatus(status, showIndicator: true)));
        }
        catch (Exception ex)
        {
            DevLog.Warn($"Update check skipped: {ex.Message}");
        }
    }

    private string GetAuthToken()
        => (_configManager.GetConfig() ?? _configManager.ReloadConfig())?.Token ?? string.Empty;

    private void RefreshAllModpackLists()
    {
        HomePage_var0.RefreshModpackList();
        HomePage_var1.RefreshModpackList();
        HomePage_var2.RefreshModpackList();
        MyModpacksPage.RefreshModpackList();
    }

    private async void OnProtocolUriReceived(string rawUri)
    {
        try
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();

            if (!ProtocolAuthService.TryValidateAuthCallback(
                    rawUri,
                    out string? code,
                    out string? codeVerifier,
                    out string? legacyToken,
                    out string error))
            {
                DevLog.Warn($"Ignored brmm:// auth callback: {error}");
                SetDownloadStatus($"Sign-in rejected: {error}", showIndicator: true);
                return;
            }

            string? finalToken = legacyToken;

            if (string.IsNullOrEmpty(finalToken) &&
                !string.IsNullOrEmpty(code) &&
                !string.IsNullOrEmpty(codeVerifier))
            {
                DevLog.Warn("Received auth code, but no code-exchange endpoint is configured.");
                return;
            }

            if (string.IsNullOrWhiteSpace(finalToken))
            {
                DevLog.Warn("Auth callback did not contain a valid token.");
                return;
            }

            SetDownloadStatus("Signing in...", showIndicator: true);

            var cfg = _configManager.GetConfig() ?? _configManager.ReloadConfig() ?? new BRMM_Config();
            cfg.Token = finalToken;

            try
            {
                using var response = await AuthHttpClient.PostAsJsonAsync(
                    "https://exp.brmm.ovh/api/account",
                    new { token = finalToken });

                if (response.IsSuccessStatusCode)
                {
                    var fetchedUser = await response.Content.ReadFromJsonAsync<BrmmUser>();
                    if (fetchedUser != null)
                        cfg.User = fetchedUser;
                }
                else
                {
                    DevLog.Warn($"Account lookup returned HTTP {(int)response.StatusCode}.");
                }
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to fetch account details during Quick Login");
            }

            _configManager.UpdateConfig(cfg);
            SettingsPage.UpdateEverything();
            ApplyConfig(cfg);
            AuthStateChanged?.Invoke(cfg);

            if (SetupPage.IsVisible)
                SetupPage.IsVisible = false;

            string username = cfg.User?.Username ?? "BRMM Account";
            DevLog.Success($"Signed in via Quick Login as '{username}'.");
            SetDownloadStatus($"Signed in as {username}", showIndicator: true);

            await Task.Delay(2500);
            if (!_isLoadingModpack && !_isDownloadingModpack)
                SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Unexpected error handling brmm:// protocol callback");
            SetDownloadStatus("Sign-in failed", showIndicator: true);
        }
    }

    private void SetupPage_f()
    {
        try
        {
            var config = _configManager.GetConfig() ?? _configManager.ReloadConfig();

            if (config is not null)
            {
                SetupPage.IsVisible = false;
                SettingsPage.UpdateEverything();
                ApplyConfig(config);
                DevLog.Info($"Configuration loaded (GameDir='{config.Game_Directory}').");
            }
            else
            {
                SetupPage.IsVisible = true;
                SetupPage.mainWindow = this;
                DeveloperSettingsButton.IsVisible = false;
                DevLog.Warn("Configuration not found — displaying first-time setup.");
            }
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Failed to initialize configuration during startup");
            SetupPage.IsVisible = true;
            SetupPage.mainWindow = this;
            DeveloperSettingsButton.IsVisible = false;
        }
    }

    private void AssignButtonClickEvents()
    {
        Home_button.Click += (s, e) => ShowPage(_selectedHomeVariant);
        DiscoveryButton.Click += (s, e) => ShowPage("Discovery");
        Settings_button.Click += (s, e) => ShowPage("Settings");

        HomePage_var2.DiscoveryRequested += (_, _) => ShowPage("Discovery");
        HomePage_var2.LocalModpackDetailsRequested += (_, pack) => OpenModpackEditor(pack);
        HomePage_var2.PlayRequested += async (_, pack) => await PlayModpackAsync(pack);
        HomePage_var2.InstallRequested += async (_, mod) => await HandleModOrModpackActionAsync(mod);
        HomePage_var2.DetailsRequested += (_, mod) =>
        {
            ModpagePage.DataContext = mod;
            ShowPage("Modpage");
        };

        SettingsPage.ConfigChanged += (_, config) => ApplyConfig(config);
        SettingsPage.HomeVariantChanged += (_, variant) => SetHomeVariant(variant);
        AppSettings.HomeVariantChanged += variant =>
        {
            if (_selectedHomeVariant != variant)
                SetHomeVariant(variant);
        };

        SetupPage.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !SetupPage.IsVisible)
            {
                var fresh = _configManager.ReloadConfig();
                SettingsPage.UpdateEverything();
                if (fresh is not null)
                    ApplyConfig(fresh);
            }
        };

        SetupPage.HomeScreenStyleComboBox.SelectionChanged += (s, e) =>
        {
            if (_isSyncingHomeCombo) return;

            if (SetupPage.HomeScreenStyleComboBox.SelectedItem is ComboBoxItem selectedItem)
            {
                string selectedStyle = selectedItem.Content?.ToString() ?? "Default";
                SetHomeVariant(selectedStyle);
                DevLog.Verbose($"Setup Home screen style changed to '{selectedStyle}' ({_selectedHomeVariant}).");
            }
        };

        HomePage_var0.PopularModsViewer.AddHandler(ModCard.InstallRequestedEvent, OnModInstallClick);
        HomePage_var0.PopularModsViewer.AddHandler(ModCard.DetailsRequestedEvent, OnModDetailsClick);
        HomePage_var0.PopularModpacksViewer.AddHandler(ModCard.InstallRequestedEvent, OnModInstallClick);
        HomePage_var0.PopularModpacksViewer.AddHandler(ModCard.DetailsRequestedEvent, OnModDetailsClick);
        HomePage_var0.DetailsRequested += (_, pack) => OpenModpackEditor(pack);
        HomePage_var1.LocalModpackDetailsRequested += (_, pack) => OpenModpackEditor(pack);

        ModpackEditPage.BackRequested += (_, _) => GoBack();
        ModpackEditPage.PlayRequested += async (_, pack) => await PlayModpackAsync(pack);
        ModpackEditPage.ModpackUpdated += (_, _) =>
        {
            RefreshAllModpackLists();
            if (!_isLoadingModpack && !_isPlayingGame && _currentPage == "Modpack")
                UpdatePresenceForPage(_currentPage);
        };
        ModpackEditPage.ModpackDeleted += (_, _) =>
        {
            _editingModpack = null;
            RefreshAllModpackLists();
        };

        HomePage_var0.PlayRequested += async (s, pack) => await PlayModpackAsync(pack);
        MyModpacksPage.PlayRequested += async (s, pack) => await PlayModpackAsync(pack);
        MyModpacksPage.ModpackImported += (s, _) =>
        {
            RefreshAllModpackLists();
            DevLog.Success("Modpack imported; refreshed modpack lists.");
        };

        HomePage_var1.PlayRequested += async (s, pack) => await PlayModpackAsync(pack);
        HomePage_var1.InstallRequested += async (s, mod) => await HandleModOrModpackActionAsync(mod);
        HomePage_var1.DetailsRequested += (s, mod) =>
        {
            ModpagePage.DataContext = mod;
            ShowPage("Modpage");
            DevLog.Verbose($"Opened details for '{mod.Name}' from Home Compact.");
        };

        DiscoveryPage.InstallRequested += async (s, mod) => await HandleModOrModpackActionAsync(mod);
        DiscoveryPage.DetailsRequested += (s, mod) =>
        {
            ModpagePage.DataContext = mod;
            ShowPage("Modpage");
            DevLog.Verbose($"Opened details for '{mod.Name}' from Discovery.");
        };

        ModpagePage.InstallRequested += async (s, mod) => await HandleModOrModpackActionAsync(mod);

        CreateModpackButton.Click += (s, e) =>
        {
            CreateModpackPage.IsVisible = true;
            if (!_isLoadingModpack && !_isPlayingGame)
                ConfigManager.DiscordRpc.SetPresence("Creating a Modpack", "Building new modpack");
        };
        CreateModpackPage.CloseButton.Click += (s, e) =>
        {
            CreateModpackPage.IsVisible = false;
            UpdatePresenceIfIdle();
        };
        CreateModpackPage.CancelButton.Click += (s, e) =>
        {
            CreateModpackPage.IsVisible = false;
            UpdatePresenceIfIdle();
        };
        CreateModpackPage.ModpackCreated += (s, _) =>
        {
            RefreshAllModpackLists();
            UpdatePresenceIfIdle();
            DevLog.Success("New modpack created; refreshed modpack lists.");
        };

        DeveloperSettingsButton.Click += (s, e) => ShowPage("Developer");
        ModpacksButton.Click += (s, e) => ShowPage("MyModpacks");

        DeveloperSettingsPage.ReloadModCacheRequested += () => _ = ReloadAllCachesAsync();
        DeveloperSettingsPage.RunDiagnosticsRequested += RunMainWindowDiagnostics;

        AddModToModpackPage.CloseRequested += (s, e) =>
        {
            AddModToModpackPage.IsVisible = false;
            UpdatePresenceIfIdle();
        };
        AddModToModpackPage.ModsAdded += (s, count) =>
        {
            RefreshAllModpackLists();
            UpdatePresenceIfIdle();
            DevLog.Success($"Added {count} mod(s) to modpack.");
        };

        BackButton.Click += (s, e) => GoBack();
        MinimizeButton.Click += (s, e) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (s, e) => ToggleMaximizeRestore();
        CloseButton.Click += (s, e) => Close();
    }

    public void SetHomeVariant(string? styleOrVariant)
    {
        string variant = AppSettings.NormalizeHomeVariant(styleOrVariant);
        _selectedHomeVariant = variant;

        AppSettings.SetHomeVariant(variant);
        SyncHomeComboBoxes(variant);
        PopulateActiveHomeVariant(variant);

        if (IsHomePageKey(_currentPage))
            ShowPage(variant, pushHistory: false);
    }

    public void OpenModpackEditor(Modpack pack)
    {
        _editingModpack = pack;
        ModpackEditPage.LoadModpack(pack);
        ShowPage("Modpack");
    }

    private void SyncHomeComboBoxes(string variant)
    {
        int index = variant switch
        {
            "Home1" => 1,
            "Home2" => 2,
            _ => 0
        };

        _isSyncingHomeCombo = true;
        try
        {
            if (SetupPage.HomeScreenStyleComboBox.SelectedIndex != index)
                SetupPage.HomeScreenStyleComboBox.SelectedIndex = index;

            SettingsPage.SelectHomeVariant(variant);
        }
        finally
        {
            _isSyncingHomeCombo = false;
        }
    }

    private static bool IsHomePageKey(string? page)
        => page is "Home" or "Home0" or "Home1" or "Home2";

    private void ApplyConfig(BRMM_Config config)
    {
        _configManager.ReloadConfig();
        ConfigManager.DiscordRpc.SetEnabled(config.Allowences?.Discord_Rpc == true);

        bool devEnabled = config.Allowences?.Developer_Settings ?? false;
        DeveloperSettingsButton.IsVisible = devEnabled;
        if (!devEnabled && _currentPage == "Developer")
            ShowPage(_selectedHomeVariant, pushHistory: false);

        bool gameDirChanged = !string.Equals(_appliedGameDirectory, config.Game_Directory, StringComparison.Ordinal);
        if (gameDirChanged && (string.IsNullOrWhiteSpace(config.Game_Directory) || Directory.Exists(config.Game_Directory)))
        {
            _appliedGameDirectory = config.Game_Directory;
            RefreshAllModpackLists();
            RefreshActiveHomeVariant();
        }

        bool experimental = config.Experimental ?? false;
        if (_appliedExperimental != experimental)
        {
            _appliedExperimental = experimental;
            RefreshActiveHomeVariant();
        }
    }

    private void RefreshActiveHomeVariant()
    {
        if (_loadedMods is null)
            return;

        _populatedHomeVariant = null;
        PopulateActiveHomeVariant(_selectedHomeVariant);
    }

    private async Task ReloadAllCachesAsync()
    {
        try
        {
            RefreshAllModpackLists();
            await LoadModsAsync();
            DevLog.Success("Mod & modpack cache reload completed.");
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Cache reload failed");
        }
    }

    private void RunMainWindowDiagnostics()
    {
        try
        {
            if (Directory.Exists(ApplicationDirectory))
                DevLog.Success($"App directory OK: {ApplicationDirectory}");
            else
                DevLog.Warn($"App directory does not exist yet: {ApplicationDirectory}");

            var config = _configManager.GetConfig() ?? _configManager.ReloadConfig();
            if (config is null)
            {
                DevLog.Warn("Config: Not initialized (Setup incomplete).");
            }
            else
            {
                string gameDir = !string.IsNullOrWhiteSpace(config.Game_Directory)
                    ? config.Game_Directory
                    : BrmmCoreStorage.GetConfiguredGameDirectory(ApplicationDirectory);

                if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
                    DevLog.Success($"Game directory OK: {gameDir}");
                else
                    DevLog.Error($"Game directory missing or invalid: '{gameDir}'");
            }

            if (_loadedMods is null)
                DevLog.Warn("API mods cache is currently empty / still loading.");
            else
                DevLog.Success($"API mods cache OK ({_loadedMods.Count} mods loaded).");

            if (_additionalInfo is null)
                DevLog.Warn("AdditionalInfo (tags/versions/links) not loaded yet.");
            else
                DevLog.Success($"AdditionalInfo OK ({_additionalInfo.Tags.Length} tags, {_additionalInfo.Versions.Length} versions).");
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Diagnostics encountered an unexpected error");
        }
    }

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    public void GoBack()
    {
        if (_pageHistory.Count == 0)
            return;

        string previousPage = _pageHistory[^1];
        _pageHistory.RemoveAt(_pageHistory.Count - 1);

        if (IsHomePageKey(previousPage))
            previousPage = _selectedHomeVariant;

        ShowPage(previousPage, pushHistory: false);
    }

    public void SetDownloadStatus(string status, int percent = -1, bool isLaunching = false, bool showIndicator = false)
    {
        if (!isLaunching)
            StopLaunchAnimation();

        DownloadStatusText.Text = status;

        if (isLaunching)
        {
            _playIconGeometry ??= Geometry.Parse(PlayIconPath);
            DownloadIndicatorIcon.Data = _playIconGeometry;
            DownloadIndicator.IsVisible = true;
            DownloadProgressBar.IsVisible = true;
            DownloadProgressBar.IsIndeterminate = true;
            return;
        }

        _downloadIconGeometry ??= Geometry.Parse(DownloadIconPath);
        DownloadIndicatorIcon.Data = _downloadIconGeometry;
        DownloadProgressBar.IsIndeterminate = false;

        if (percent < 0)
        {
            DownloadIndicator.IsVisible = showIndicator;
            DownloadProgressBar.IsVisible = false;
            DownloadProgressBar.Value = 0;
        }
        else
        {
            DownloadIndicator.IsVisible = true;
            DownloadProgressBar.IsVisible = true;
            DownloadProgressBar.Value = Math.Clamp(percent, 0, 100);
        }
    }

    private void StartLaunchAnimation()
    {
        StopLaunchAnimation();

        _launchBaseText = OperatingSystem.IsLinux()
            ? "Launching Brick Rigs (Proton)"
            : "Launching Brick Rigs";
        _launchDotCount = 1;

        SetDownloadStatus($"{_launchBaseText}.", isLaunching: true);

        _launchAnimationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _launchAnimationTimer.Tick += (_, _) =>
        {
            _launchDotCount = (_launchDotCount % 3) + 1;
            DownloadStatusText.Text = $"{_launchBaseText}{new string('.', _launchDotCount)}";
        };
        _launchAnimationTimer.Start();
    }

    private void StopLaunchAnimation()
    {
        if (_launchAnimationTimer is not null)
        {
            _launchAnimationTimer.Stop();
            _launchAnimationTimer = null;
        }
    }

    private async Task LoadModsAsync()
    {
        try
        {
            SetDownloadStatus("Loading mods...", showIndicator: true);
            DevLog.Info("Fetching mods from API...", LogSource.Core);

            _loadedMods = await _brmmCoreClient.GetModsAsync();
            _populatedHomeVariant = null;

            DevLog.Success($"Loaded {_loadedMods.Count} mods from API.", LogSource.Core);

            PopulateActiveHomeVariant(_selectedHomeVariant);
            DiscoveryPage.SetMods(_loadedMods);

            SetDownloadStatus("Ready", percent: -1);
            ModpackEditPage.SetAvailableMods(_loadedMods);
            _ = LoadAndApplyAdditionalInfoAsync();
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Failed to load mods from API", LogSource.Core);
            DiscoveryPage.SetMods(Array.Empty<ModCard_v>());
            SetDownloadStatus("Update failed", showIndicator: true);
        }
    }

    private async Task LoadAndApplyAdditionalInfoAsync()
    {
        try
        {
            _additionalInfo = await _brmmCoreClient.GetAdditionalInfoModelAsync();
            CreateModpackPage.SetGameVersions(_additionalInfo.Versions);
            DiscoveryPage.SetAdditionalInfo(_additionalInfo);
            ModpagePage.SetAdditionalInfo(_additionalInfo);
            DevLog.Info(
                $"Loaded {_additionalInfo.Tags.Length} tags, " +
                $"{_additionalInfo.Versions.Length} versions, " +
                $"{_additionalInfo.Links.Length} link types.",
                LogSource.Core);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Failed to load additionalInfo", LogSource.Core);
        }
    }

    private void PopulateActiveHomeVariant(string variant)
    {
        if (_loadedMods is null || _populatedHomeVariant == variant)
            return;

        if (variant != "Home0")
            HomePage_var0.SetPopularItems(null);

        if (variant != "Home1")
            HomePage_var1.SetPopularItems(null);

        if (variant != "Home2")
            HomePage_var2.SetPopularItems(null);

        if (variant == "Home0")
            HomePage_var0.SetPopularItems(_loadedMods);
        else if (variant == "Home1")
            HomePage_var1.SetPopularItems(_loadedMods);
        else if (variant == "Home2")
            HomePage_var2.SetPopularItems(_loadedMods);

        _populatedHomeVariant = variant;
        DevLog.Verbose($"Populated home variant '{variant}' with {_loadedMods.Count} items.");
    }

    private async void OnModInstallClick(object? sender, RoutedEventArgs e)
    {
        if (GetModFromEvent(sender, e) is not { } mod)
        {
            DevLog.Warn("Install clicked, but failed to resolve ModCard_v from event.");
            return;
        }

        await HandleModOrModpackActionAsync(mod);
    }

    private void OnModDetailsClick(object? sender, RoutedEventArgs e)
    {
        if (GetModFromEvent(sender, e) is not { } mod)
        {
            DevLog.Warn("Details clicked, but failed to resolve ModCard_v from event.");
            return;
        }

        ModpagePage.DataContext = mod;
        ShowPage("Modpage");
        DevLog.Verbose($"Opened details for mod: {mod.Name}");
    }

    private async Task HandleModOrModpackActionAsync(ModCard_v mod)
    {
        if (mod.IsModpack)
        {
            await DownloadOnlineModpackAsync(mod);
            return;
        }

        if (!_isLoadingModpack && !_isPlayingGame)
            ConfigManager.DiscordRpc.SetPresence("Adding Mod to Modpack", mod.Name ?? "Selecting modpack");

        AddModToModpackPage.Open(ApplicationDirectory, mod);
        DevLog.Verbose($"Opened Add-to-Modpack overlay for: {mod.Name}");
    }

    private async Task DownloadOnlineModpackAsync(ModCard_v modpackCard)
    {
        if (_isDownloadingModpack)
        {
            DevLog.Warn($"Ignored download for '{modpackCard.Name}': another modpack download is already running.");
            return;
        }

        string? modpackId = modpackCard.Identifier;
        if (string.IsNullOrWhiteSpace(modpackId))
        {
            DevLog.Error($"Modpack '{modpackCard.Name}' has no valid ID.", LogSource.Core);
            SetDownloadStatus("Modpack has no valid ID", showIndicator: true);
            return;
        }

        string token = GetAuthToken();

        _isDownloadingModpack = true;
        try
        {
            DevLog.Info($"Downloading modpack '{modpackCard.Name}' ({modpackId})...", LogSource.Core);
            SetDownloadStatus($"Downloading modpack '{modpackCard.Name}'...", showIndicator: true);
            if (!_isPlayingGame)
                ConfigManager.DiscordRpc.SetPresence("Downloading Modpack", modpackCard.Name ?? "Modpack");

            Modpack downloaded = await _brmmCoreClient.DownloadModpackAsync(
                token,
                modpackId,
                ApplicationDirectory);

            RefreshAllModpackLists();

            SetDownloadStatus($"Downloaded '{downloaded.Name}'", showIndicator: true);
            DevLog.Success($"Downloaded modpack '{downloaded.Name}' ({modpackId}).", LogSource.Core);

            await Task.Delay(2500);
            if (!_isLoadingModpack && !_isDownloadingModpack)
                SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, $"Failed to download modpack '{modpackCard.Name}'", LogSource.Core);
            SetDownloadStatus($"Download failed: {ex.Message}", showIndicator: true);
        }
        finally
        {
            _isDownloadingModpack = false;
            UpdatePresenceIfIdle();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        DevLog.Info("MainWindow closing.");
        Program.ProtocolUriReceived -= OnProtocolUriReceived;
        StopLaunchAnimation();
        _launchWaitCts?.Cancel();
        _launchWaitCts?.Dispose();
        _launchWaitCts = null;
        _gameMonitorCts?.Cancel();
        _gameMonitorCts?.Dispose();
        _gameMonitorCts = null;
        ConfigManager.DiscordRpc.Dispose();
        base.OnClosed(e);
    }

    private async Task PlayModpackAsync(Modpack pack)
    {
        if (_isLoadingModpack)
        {
            DevLog.Warn($"Ignored launch for '{pack.Name}': another modpack is currently loading.");
            return;
        }

        var config = _configManager.GetConfig() ?? _configManager.ReloadConfig();
        string gameDirectory = !string.IsNullOrWhiteSpace(config?.Game_Directory)
            ? config.Game_Directory
            : BrmmCoreStorage.GetConfiguredGameDirectory(ApplicationDirectory);

        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            DevLog.Error($"Cannot launch '{pack.Name}': game directory not found ('{gameDirectory}').");
            SetDownloadStatus("Game directory not found — check Settings", showIndicator: true);
            return;
        }

        if (_loadedMods is null)
        {
            DevLog.Warn($"Cannot launch '{pack.Name}': mods are still loading from API.");
            SetDownloadStatus("Wait for mods to finish loading", showIndicator: true);
            return;
        }

        string token = GetAuthToken();
        int modCount = GetModpackModCount(pack);
        string modCountLabel = $"{modCount} {(modCount == 1 ? "mod" : "mods")}";

        _launchWaitCts?.Cancel();
        _launchWaitCts?.Dispose();
        var cts = new CancellationTokenSource();
        _launchWaitCts = cts;

        _isLoadingModpack = true;
        try
        {
            DevLog.Info($"Loading modpack '{pack.Name}' into '{gameDirectory}'...", LogSource.Core);
            ConfigManager.DiscordRpc.SetPresence($"Starting {pack.Name}", $"Loading {modCountLabel}");

            await LoadModpackWithProgressAsync(pack, _loadedMods, token, ApplicationDirectory, gameDirectory, cts.Token);

            BrmmCoreStorage.SaveModpack(ApplicationDirectory, pack);
            DevLog.Info($"Saved modpack state for '{pack.Name}'. Launching Brick Rigs...", LogSource.Core);

            StartLaunchAnimation();
            BrmmCoreStorage.LaunchGame();
            _isPlayingGame = true;
            ConfigManager.DiscordRpc.SetPresence($"Playing {pack.Name}", $"with {modCountLabel}");
            BrmmCoreStorage.RecordLastPlayed(ApplicationDirectory, pack);

            RefreshAllModpackLists();
            if (ModpackEditPage.IsVisible)
                ModpackEditPage.LoadModpack(pack);

            bool launched = await BrmmCoreStorage.WaitForGameLaunchAsync(TimeSpan.FromSeconds(90), cts.Token);

            StopLaunchAnimation();
            if (launched)
            {
                DevLog.Success($"Brick Rigs launched successfully with modpack '{pack.Name}'.");
                SetDownloadStatus("Brick Rigs launched", showIndicator: true);

                _gameMonitorCts?.Cancel();
                _gameMonitorCts?.Dispose();
                _gameMonitorCts = new CancellationTokenSource();
                _ = MonitorBrickRigsExitAsync(_gameMonitorCts.Token);

                await Task.Delay(2000, cts.Token);
            }
            else
            {
                _isPlayingGame = false;
                DevLog.Warn("Timed out after 90s waiting for Brick Rigs process to appear.");
            }

            SetDownloadStatus("Ready", percent: -1);
        }
        catch (OperationCanceledException)
        {
            StopLaunchAnimation();
            _isPlayingGame = false;
            DevLog.Warn($"Launch canceled for modpack '{pack.Name}'.");
            SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            StopLaunchAnimation();
            _isPlayingGame = false;
            DevLog.Error(ex, $"Failed to load/launch modpack '{pack.Name}'", LogSource.Core);
            SetDownloadStatus($"Failed: {ex.Message}", showIndicator: true);
        }
        finally
        {
            _isLoadingModpack = false;
            if (!_isPlayingGame)
                UpdatePresenceForPage(_currentPage);
        }
    }

    private async Task MonitorBrickRigsExitAsync(CancellationToken ct)
    {
        int missedChecks = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(5000, ct);

                if (IsBrickRigsRunning())
                {
                    missedChecks = 0;
                }
                else
                {
                    missedChecks++;
                    if (missedChecks >= 2)
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _isPlayingGame = false;
            if (!_isLoadingModpack)
                UpdatePresenceForPage(_currentPage);
        });
    }

    private static bool IsBrickRigsRunning()
    {
        var processes = Process.GetProcesses();
        bool running = false;
        foreach (var p in processes)
        {
            try
            {
                if (!running && p.ProcessName.Contains("BrickRigs", StringComparison.OrdinalIgnoreCase))
                    running = true;
            }
            catch
            {
                // Ignore inaccessible processes
            }
            finally
            {
                p.Dispose();
            }
        }

        return running;
    }

    private static int GetModpackModCount(Modpack pack)
    {
        string[] candidateProps = { "Mods", "ModIds", "ModList", "ModsList", "InstalledMods", "Items", "Entries" };
        var type = pack.GetType();

        foreach (string propName in candidateProps)
        {
            var prop = type.GetProperty(propName);
            if (prop?.GetValue(pack) is ICollection col)
                return col.Count;

            if (prop?.GetValue(pack) is IEnumerable enumerable and not string)
            {
                int count = 0;
                foreach (var _ in enumerable)
                    count++;
                return count;
            }
        }

        return 0;
    }

    public async Task LoadModpackWithProgressAsync(
        Modpack modpack,
        IEnumerable<ModCard_v> globalMods,
        string token,
        string applicationDirectory,
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        try
        {
            SetDownloadStatus("Downloading Mods 0%", percent: 0);

            await _brmmCoreClient.LoadModpackAsync(
                modpack,
                globalMods,
                token,
                applicationDirectory,
                gameDirectory,
                cancellationToken,
                stageProgress: (stage, reportedPercent) =>
                    Dispatcher.UIThread.Post(() =>
                        SetDownloadStatus($"{stage} {reportedPercent}%", percent: reportedPercent)));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, $"Failed to load modpack '{modpack.Name}'", LogSource.Core);
            SetDownloadStatus("Download failed", showIndicator: true);
            throw;
        }
    }

    private static ModCard_v? GetModFromEvent(object? sender, RoutedEventArgs e)
        => (e.Source as Control)?.DataContext as ModCard_v
           ?? (sender as Control)?.DataContext as ModCard_v
           ?? (e.Source as Visual)?.FindAncestorOfType<ModCard>()?.DataContext as ModCard_v
           ?? (sender as Visual)?.FindAncestorOfType<ModCard>()?.DataContext as ModCard_v;

    private void HideAllPages()
    {
        HomePage_var0.IsVisible = false;
        HomePage_var1.IsVisible = false;
        HomePage_var2.IsVisible = false;
        ModpagePage.IsVisible = false;
        SettingsPage.IsVisible = false;
        DeveloperSettingsPage.IsVisible = false;
        MyModpacksPage.IsVisible = false;
        CreateModpackPage.IsVisible = false;
        AddModToModpackPage.IsVisible = false;
        DiscoveryPage.IsVisible = false;
        ModpackEditPage.IsVisible = false;
    }

    public void ShowPage(string page, bool pushHistory = true)
    {
        if (pushHistory && page != _currentPage)
        {
            if (_pageHistory.Count >= MaxHistorySize)
                _pageHistory.RemoveAt(0);

            _pageHistory.Add(_currentPage);
        }

        if (_currentPage == "Modpage" && page != "Modpage")
        {
            ModpagePage.DataContext = null;
        }

        string previous = _currentPage;
        _currentPage = page;
        HideAllPages();

        switch (page)
        {
            case "Home0":
            case "Home":
                PopulateActiveHomeVariant("Home0");
                HomePage_var0.IsVisible = true;
                break;

            case "Home1":
                PopulateActiveHomeVariant("Home1");
                HomePage_var1.IsVisible = true;
                break;

            case "Home2":
                PopulateActiveHomeVariant("Home2");
                HomePage_var2.IsVisible = true;
                break;

            case "Discovery":
                DiscoveryPage.IsVisible = true;
                break;

            case "Modpage":
                ModpagePage.IsVisible = true;
                break;

            case "Settings":
                SettingsPage.IsVisible = true;
                break;

            case "Developer":
                DeveloperSettingsPage.IsVisible = true;
                break;

            case "MyModpacks":
                MyModpacksPage.RefreshModpackList();
                MyModpacksPage.IsVisible = true;
                break;
            case "Modpack":
                ModpackEditPage.IsVisible = true;
                break;
            default:
                DevLog.Warn($"ShowPage called with unknown page key '{page}'.");
                break;
        }

        UpdatePresenceIfIdle();

        if (previous != page)
            DevLog.Verbose($"Navigated: {previous} -> {page}");
    }

    private void UpdatePresenceIfIdle()
    {
        if (!_isLoadingModpack && !_isDownloadingModpack && !_isPlayingGame)
            UpdatePresenceForPage(_currentPage);
    }

    private void UpdatePresenceForPage(string page)
    {
        switch (page)
        {
            case "Home0":
            case "Home1":
            case "Home2":
            case "Home":
                ConfigManager.DiscordRpc.SetPresence("Browsing Home", "Idle");
                break;
            case "Discovery":
                ConfigManager.DiscordRpc.SetPresence("Discovering Mods", "Browsing catalog");
                break;
            case "Modpage":
                var mod = ModpagePage.DataContext as ModCard_v;
                string label = mod?.IsModpack == true ? "Viewing Modpack" : "Viewing Mod";
                ConfigManager.DiscordRpc.SetPresence(label, mod?.Name ?? "Details");
                break;
            case "MyModpacks":
                ConfigManager.DiscordRpc.SetPresence("My Modpacks", "Browsing local modpacks");
                break;
            case "Modpack":
                if (_editingModpack is not null)
                {
                    int count = GetModpackModCount(_editingModpack);
                    ConfigManager.DiscordRpc.SetPresence(
                        $"Editing {_editingModpack.Name}",
                        $"{count} {(count == 1 ? "mod" : "mods")}");
                }
                else
                {
                    ConfigManager.DiscordRpc.SetPresence("Editing Modpack", "Customizing mods");
                }
                break;
            case "Settings":
                ConfigManager.DiscordRpc.SetPresence("In Settings", "Configuring BRMM");
                break;
            case "Developer":
                ConfigManager.DiscordRpc.SetPresence("Developer Settings", "Diagnostics & Cache");
                break;
        }
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if ((e.Source as Visual)?.FindAncestorOfType<Button>() is not null)
            return;

        if (e.ClickCount == 2)
            ToggleMaximizeRestore();
        else
            BeginMoveDrag(e);
    }

    public async Task LoadModpackWithProgressAsync(
        Modpack modpack,
        IEnumerable<ModCard_v> globalMods,
        string token,
        string applicationDirectory,
        string gameDirectory)
    {
        try
        {
            SetDownloadStatus("Downloading Mods 0%", percent: 0);

            await _brmmCoreClient.LoadModpackAsync(
                modpack,
                globalMods,
                token,
                applicationDirectory,
                gameDirectory,
                downloadProgress: reportedPercent =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (reportedPercent >= 100)
                            SetDownloadStatus("Launching Brick Rigs...", isLaunching: true);
                        else
                            SetDownloadStatus($"Downloading Mods {reportedPercent}%", percent: reportedPercent);
                    }));

            SetDownloadStatus("Launching Brick Rigs...", isLaunching: true);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, $"Failed to load modpack '{modpack.Name}'", LogSource.Core);
            SetDownloadStatus("Download failed", showIndicator: true);
            throw;
        }
    }
}