using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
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
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Views;

public enum StatusIndicatorKind
{
    Auto,
    Download,
    Play,
    Login,
    Logout,
    Account,
    Error
}

public enum StepVisualState
{
    Pending,
    Active,
    Done,
    Error
}

public sealed class ModpackStepItem : INotifyPropertyChanged
{
    private static readonly IBrush PendingDotBrush = new ImmutableSolidColorBrush(0xFF52525B);
    private static readonly IBrush ActiveDotBrush = new ImmutableSolidColorBrush(0xFFF5961A);
    private static readonly IBrush DoneDotBrush = new ImmutableSolidColorBrush(0xFF22C55E);
    private static readonly IBrush ErrorDotBrush = new ImmutableSolidColorBrush(0xFFEF4444);

    private static readonly IBrush PendingTextBrush = new ImmutableSolidColorBrush(0xFF9CA3AF);
    private static readonly IBrush ActiveTextBrush = new ImmutableSolidColorBrush(0xFFFFFFFF);
    private static readonly IBrush DoneTextBrush = new ImmutableSolidColorBrush(0xFFD4D4D8);
    private static readonly IBrush ErrorTextBrush = new ImmutableSolidColorBrush(0xFFFCA5A5);

    private StepVisualState _state = StepVisualState.Pending;
    private string _detailText = "Waiting";
    private bool _isVisible = true;

    public ModpackStepItem(string title, bool isVisible = true)
    {
        Title = title;
        _isVisible = isVisible;
    }

    public string Title { get; }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            OnPropertyChanged();
        }
    }

    public StepVisualState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusBrush));
            OnPropertyChanged(nameof(TitleBrush));
            OnPropertyChanged(nameof(TitleWeight));
        }
    }

    public string DetailText
    {
        get => _detailText;
        set
        {
            if (_detailText == value) return;
            _detailText = value;
            OnPropertyChanged();
        }
    }

    public IBrush StatusBrush => _state switch
    {
        StepVisualState.Active => ActiveDotBrush,
        StepVisualState.Done => DoneDotBrush,
        StepVisualState.Error => ErrorDotBrush,
        _ => PendingDotBrush
    };

    public IBrush TitleBrush => _state switch
    {
        StepVisualState.Active => ActiveTextBrush,
        StepVisualState.Done => DoneTextBrush,
        StepVisualState.Error => ErrorTextBrush,
        _ => PendingTextBrush
    };

    public FontWeight TitleWeight => _state == StepVisualState.Active ? FontWeight.Bold : FontWeight.SemiBold;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ModpackProgressItem : INotifyPropertyChanged
{
    private static readonly IBrush DefaultTitleBrush = new ImmutableSolidColorBrush(0xFFFFFFFF);
    private static readonly IBrush MutedTitleBrush = new ImmutableSolidColorBrush(0xFF71717A);

    private static readonly IBrush ActiveProgressBrush = new ImmutableSolidColorBrush(0xFFF5961A);
    private static readonly IBrush MutedProgressBrush = new ImmutableSolidColorBrush(0xFF3F3F46);
    private static readonly IBrush ErrorProgressBrush = new ImmutableSolidColorBrush(0xFFEF4444);

    private static readonly IBrush NeutralBg = new ImmutableSolidColorBrush(0xFF17171F);
    private static readonly IBrush NeutralFg = new ImmutableSolidColorBrush(0xFF9CA3AF);
    private static readonly IBrush MutedBg = new ImmutableSolidColorBrush(0xFF17171F);
    private static readonly IBrush MutedFg = new ImmutableSolidColorBrush(0xFF71717A);
    private static readonly IBrush ActiveBg = new ImmutableSolidColorBrush(0x33F5961A);
    private static readonly IBrush ActiveFg = new ImmutableSolidColorBrush(0xFFF5961A);
    private static readonly IBrush DoneBg = new ImmutableSolidColorBrush(0xFF14291E);
    private static readonly IBrush DoneFg = new ImmutableSolidColorBrush(0xFF86EFAC);
    private static readonly IBrush ErrorBg = new ImmutableSolidColorBrush(0xFF2B1418);
    private static readonly IBrush ErrorFg = new ImmutableSolidColorBrush(0xFFFCA5A5);

    public enum BadgeTone { Neutral, Active, Muted, Done, Error }

    private string _statusText;
    private BadgeTone _tone;
    private bool _isIndeterminate;
    private int _progressPercent;

    public ModpackProgressItem(string modId, string displayName, string initialStatus, BadgeTone tone = BadgeTone.Neutral)
    {
        ModId = modId;
        DisplayName = displayName;
        _statusText = initialStatus;
        _tone = tone;
    }

    public string ModId { get; }
    public string DisplayName { get; }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged();
        }
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set
        {
            if (_isIndeterminate == value) return;
            _isIndeterminate = value;
            OnPropertyChanged();
        }
    }

    public int ProgressPercent
    {
        get => _progressPercent;
        private set
        {
            if (_progressPercent == value) return;
            _progressPercent = value;
            OnPropertyChanged();
        }
    }

    public IBrush TitleForeground =>
        _tone is BadgeTone.Muted or BadgeTone.Done || string.Equals(_statusText, "Disabled", StringComparison.Ordinal)
            ? MutedTitleBrush
            : DefaultTitleBrush;

    public IBrush ProgressForeground => _tone switch
    {
        BadgeTone.Muted or BadgeTone.Done => MutedProgressBrush,
        BadgeTone.Error => ErrorProgressBrush,
        _ => ActiveProgressBrush
    };

    public IBrush BadgeBackground => _tone switch
    {
        BadgeTone.Active => ActiveBg,
        BadgeTone.Muted => MutedBg,
        BadgeTone.Done => DoneBg,
        BadgeTone.Error => ErrorBg,
        _ => NeutralBg
    };

    public IBrush StatusForeground => _tone switch
    {
        BadgeTone.Active => ActiveFg,
        BadgeTone.Muted => MutedFg,
        BadgeTone.Done => DoneFg,
        BadgeTone.Error => ErrorFg,
        _ => NeutralFg
    };

    public void SetState(string statusText, BadgeTone tone, int progressPercent = 0, bool isIndeterminate = false)
    {
        bool wasMuted = _tone is BadgeTone.Muted or BadgeTone.Done || string.Equals(_statusText, "Disabled", StringComparison.Ordinal);

        StatusText = statusText;
        if (_tone != tone)
        {
            _tone = tone;
            OnPropertyChanged(nameof(BadgeBackground));
            OnPropertyChanged(nameof(StatusForeground));
            OnPropertyChanged(nameof(ProgressForeground));
        }

        bool isMutedNow = _tone is BadgeTone.Muted or BadgeTone.Done || string.Equals(_statusText, "Disabled", StringComparison.Ordinal);
        if (wasMuted != isMutedNow)
            OnPropertyChanged(nameof(TitleForeground));

        IsIndeterminate = isIndeterminate;
        ProgressPercent = Math.Clamp(progressPercent, 0, 100);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private const int MaxHistorySize = 20;

    private const string DownloadIconPath =
        "M11.63,15.51q-0.17-0.06-0.32-0.21L7.7,11.7Q7.4,11.4 7.41,11T7.7,10.3Q8,10 8.41,9.99q0.41-0.01 0.71,0.29L11,12.15V5q0-0.43 0.29-0.71T12,4t0.71,0.29T13,5v7.15l1.88-1.88q0.3-0.3 0.71-0.29T16.3,10.3q0.27,0.3 0.29,0.7T16.3,11.7l-3.6,3.6q-0.15,0.15-0.33,0.21T12,15.58t-0.38-0.06ZM6,20q-0.82,0-1.41-0.59T4,18V16q0-0.43 0.29-0.71T5,15t0.71,0.29T6,16v2H18V16q0-0.43 0.29-0.71T19,15t0.71,0.29T20,16v2q0,0.82-0.59,1.41T18,20H6Z";

    private const string PlayIconPath =
        "M8,17.18V6.82Q8,6.4 8.3,6.11Q8.6,5.82 9,5.82q0.13,0 0.26,0.04T9.53,5.97l8.15,5.18q0.23,0.15 0.34,0.38q0.11,0.23 0.11,0.48t-0.11,0.47t-0.34,0.38L9.53,18.02Q9.4,18.1 9.26,18.14Q9.13,18.18 9,18.18q-0.4,0-0.7-0.29T8,17.18ZM10,12Zm0,3.35L15.25,12L10,8.65v6.7Z";

    private const string LoginIconPath =
        "M12,21v-2h7V5h-7V3h7q0.82,0 1.41,0.59T21,5v14q0,0.82-0.59,1.41T19,21H12Zm-2-4l-1.38-1.45L11.17,13H3v-2h8.17L8.62,8.45L10,7l5,5l-5,5Z";

    private const string LogoutIconPath =
        "M5,21q-0.82,0-1.41-0.59T3,19V5q0-0.82 0.59-1.41T5,3h7v2H5v14h7v2H5Zm11-4l-1.38-1.45L17.17,13H9v-2h8.17l-2.55-2.55L16,7l5,5l-5,5Z";

    private const string AccountIconPath =
        "M12,12q-1.65,0-2.82-1.18T8,8q0-1.65 1.18-2.82T12,4q1.65,0 2.82,1.18T16,8q0,1.65-1.18,2.82T12,12Zm-8,8v-2.8q0-0.85 0.44-1.56t1.16-1.09q1.55-0.78 3.15-1.16T12,13q1.65,0 3.25,0.39t3.15,1.16q0.72,0.38 1.16,1.09t0.44,1.56V20H4Zm2-2h12v-0.8q0-0.28-0.14-0.5t-0.36-0.35q-1.35-0.67-2.72-1.01T12,15q-1.4,0-2.78,0.34T6.5,16.35q-0.22,0.13-0.36,0.35T6,17.2V18Z";

    private const string ErrorIconPath =
        "M12,17q0.43,0 0.71-0.29T13,16q0-0.43-0.29-0.71T12,15q-0.43,0-0.71,0.29T11,16q0,0.43 0.29,0.71T12,17Zm-1-4h2V7h-2v6Zm1,9q-2.08,0-3.9-0.79t-3.18-2.14q-1.35-1.35-2.14-3.17T2,12q0-2.08 0.79-3.9t2.14-3.18q1.35-1.35 3.17-2.14T12,2q2.08,0 3.9,0.79t3.18,2.14q1.35,1.35 2.14,3.17T22,12q0,2.08-0.79,3.9t-2.14,3.18q-1.35,1.35-3.17,2.14T12,22Zm0-2q3.35,0 5.68-2.32T20,12q0-3.35-2.32-5.68T12,4Q8.65,4 6.32,6.32T4,12q0,3.35 2.32,5.68T12,20Z";

    private static readonly Regex StageCounterRegex = new(@"\((\d+)/(\d+)\)\s*$", RegexOptions.Compiled);
    private static readonly Regex SizeKbRegex = new(@"\((\d+)\s*KB\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    public static readonly string ApplicationDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BRMM");

    private static Geometry? _downloadIconGeometry;
    private static Geometry? _playIconGeometry;
    private static Geometry? _loginIconGeometry;
    private static Geometry? _logoutIconGeometry;
    private static Geometry? _accountIconGeometry;
    private static Geometry? _errorIconGeometry;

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

    // Live modpack download/load dropdown state
    private readonly ObservableCollection<ModpackStepItem> _progressSteps = new();
    private readonly ObservableCollection<ModpackProgressItem> _progressMods = new();
    private readonly Dictionary<string, ModpackProgressItem> _progressModsById = new(StringComparer.OrdinalIgnoreCase);
    private ModpackStepItem? _stepCheckUpdates;
    private ModpackStepItem? _stepDownloadMods;
    private ModpackStepItem? _stepInstallBrickworks;
    private ModpackStepItem? _stepLoadMods;
    private ModpackStepItem? _stepLaunchGame;
    private string? _activeDownloadingModId;
    private bool _activeDownloadingIsUpdate;
    private bool _hasModpackProgressData;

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
        PopupStepsList.ItemsSource = _progressSteps;
        PopupModsList.ItemsSource = _progressMods;
        CloseDownloadPopupButton.Click += (_, _) => SetDownloadPopupOpen(false);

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

    private void OnDownloadIndicatorClick(object? sender, RoutedEventArgs e)
    {
        if (!_hasModpackProgressData)
            return;

        SetDownloadPopupOpen(!DownloadDetailsPopup.IsVisible);
    }

    private void OnDownloadDetailsBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        SetDownloadPopupOpen(false);
    }

    private void SetDownloadPopupOpen(bool open)
    {
        bool show = open && _hasModpackProgressData;
        DownloadDetailsPopup.IsVisible = show;
        DownloadDetailsBackdrop.IsVisible = show;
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
            SetDownloadStatus($"Updating to {update.TagName}...", showIndicator: true, indicator: StatusIndicatorKind.Download);
            await AppUpdater.DownloadAndApplyUpdateAsync(
                update,
                status => Dispatcher.UIThread.Post(() =>
                    SetDownloadStatus(status, showIndicator: true, indicator: StatusIndicatorKind.Download)));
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
                SetDownloadStatus($"Sign-in rejected: {error}", showIndicator: true, indicator: StatusIndicatorKind.Error);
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

            SetDownloadStatus("Signing in...", showIndicator: true, indicator: StatusIndicatorKind.Login);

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
            SetDownloadStatus($"Signed in as {username}", showIndicator: true, indicator: StatusIndicatorKind.Account);

            await Task.Delay(2500);
            if (!_isLoadingModpack && !_isDownloadingModpack)
                SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, "Unexpected error handling brmm:// protocol callback");
            SetDownloadStatus("Sign-in failed", showIndicator: true, indicator: StatusIndicatorKind.Error);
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

    public void SetDownloadStatus(
        string status,
        int percent = -1,
        bool isLaunching = false,
        bool showIndicator = false,
        StatusIndicatorKind indicator = StatusIndicatorKind.Auto)
    {
        if (!isLaunching)
            StopLaunchAnimation();

        DownloadStatusText.Text = status;

        StatusIndicatorKind resolvedKind = ResolveIndicatorKind(status, isLaunching, indicator);
        DownloadIndicatorIcon.Data = GetIndicatorGeometry(resolvedKind);

        if (isLaunching)
        {
            DownloadIndicator.IsVisible = true;
            DownloadProgressBar.IsVisible = true;
            DownloadProgressBar.IsIndeterminate = true;
            if (_hasModpackProgressData)
                PopupOverallStatusText.Text = status;
            UpdateIndicatorClickability();
            return;
        }

        if (percent == -2)
        {
            DownloadIndicator.IsVisible = true;
            DownloadProgressBar.IsVisible = true;
            DownloadProgressBar.IsIndeterminate = true;
            UpdateIndicatorClickability();
            return;
        }

        DownloadProgressBar.IsIndeterminate = false;

        if (percent < 0)
        {
            DownloadIndicator.IsVisible = showIndicator;
            DownloadProgressBar.IsVisible = false;
            DownloadProgressBar.Value = 0;

            if (_hasModpackProgressData && showIndicator)
                PopupOverallStatusText.Text = status;

            if (!showIndicator && !_isLoadingModpack && !_isPlayingGame)
                ClearModpackProgressTracker();
        }
        else
        {
            DownloadIndicator.IsVisible = true;
            DownloadProgressBar.IsVisible = true;
            DownloadProgressBar.Value = Math.Clamp(percent, 0, 100);
        }

        UpdateIndicatorClickability();
    }

    private void UpdateIndicatorClickability()
    {
        bool canOpenDropdown = DownloadIndicator.IsVisible && _hasModpackProgressData;
        DownloadDropdownChevron.IsVisible = canOpenDropdown;
        DownloadIndicator.Cursor = canOpenDropdown ? HandCursor : Cursor.Default;

        if (!canOpenDropdown)
            SetDownloadPopupOpen(false);
    }

    private static StatusIndicatorKind ResolveIndicatorKind(
        string status,
        bool isLaunching,
        StatusIndicatorKind requested)
    {
        if (requested != StatusIndicatorKind.Auto)
            return requested;

        if (isLaunching)
            return StatusIndicatorKind.Play;

        if (string.IsNullOrWhiteSpace(status))
            return StatusIndicatorKind.Download;

        if (status.Contains("sign out", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("signed out", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("signing out", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("log out", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("logged out", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("logout", StringComparison.OrdinalIgnoreCase))
            return StatusIndicatorKind.Logout;

        if (status.Contains("signed in", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("logged in", StringComparison.OrdinalIgnoreCase))
            return StatusIndicatorKind.Account;

        if (status.Contains("signing in", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("log in", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("login", StringComparison.OrdinalIgnoreCase))
            return StatusIndicatorKind.Login;

        if (status.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("reject", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return StatusIndicatorKind.Error;

        if (status.Contains("launched", StringComparison.OrdinalIgnoreCase))
            return StatusIndicatorKind.Play;

        return StatusIndicatorKind.Download;
    }

    private static Geometry GetIndicatorGeometry(StatusIndicatorKind kind) => kind switch
    {
        StatusIndicatorKind.Play => _playIconGeometry ??= Geometry.Parse(PlayIconPath),
        StatusIndicatorKind.Login => _loginIconGeometry ??= Geometry.Parse(LoginIconPath),
        StatusIndicatorKind.Logout => _logoutIconGeometry ??= Geometry.Parse(LogoutIconPath),
        StatusIndicatorKind.Account => _accountIconGeometry ??= Geometry.Parse(AccountIconPath),
        StatusIndicatorKind.Error => _errorIconGeometry ??= Geometry.Parse(ErrorIconPath),
        _ => _downloadIconGeometry ??= Geometry.Parse(DownloadIconPath)
    };

    private void StartLaunchAnimation()
    {
        StopLaunchAnimation();

        _launchBaseText = OperatingSystem.IsLinux()
            ? "Launching Brick Rigs (Proton)"
            : "Launching Brick Rigs";
        _launchDotCount = 1;

        SetDownloadStatus($"{_launchBaseText}.", isLaunching: true, indicator: StatusIndicatorKind.Play);

        _launchAnimationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _launchAnimationTimer.Tick += (_, _) =>
        {
            _launchDotCount = (_launchDotCount % 3) + 1;
            string txt = $"{_launchBaseText}{new string('.', _launchDotCount)}";
            DownloadStatusText.Text = txt;
            if (_hasModpackProgressData)
                PopupOverallStatusText.Text = txt;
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
            SetDownloadStatus("Loading mods...", showIndicator: true, indicator: StatusIndicatorKind.Download);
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
            SetDownloadStatus("Update failed", showIndicator: true, indicator: StatusIndicatorKind.Error);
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
            SetDownloadStatus("Modpack has no valid ID", showIndicator: true, indicator: StatusIndicatorKind.Error);
            return;
        }

        string token = GetAuthToken();

        _isDownloadingModpack = true;
        try
        {
            DevLog.Info($"Downloading modpack '{modpackCard.Name}' ({modpackId})...", LogSource.Core);
            SetDownloadStatus($"Downloading modpack '{modpackCard.Name}'...", showIndicator: true, indicator: StatusIndicatorKind.Download);
            if (!_isPlayingGame)
                ConfigManager.DiscordRpc.SetPresence("Downloading Modpack", modpackCard.Name ?? "Modpack");

            Modpack downloaded = await _brmmCoreClient.DownloadModpackAsync(
                token,
                modpackId,
                ApplicationDirectory);

            RefreshAllModpackLists();

            SetDownloadStatus($"Downloaded '{downloaded.Name}'", showIndicator: true, indicator: StatusIndicatorKind.Download);
            DevLog.Success($"Downloaded modpack '{downloaded.Name}' ({modpackId}).", LogSource.Core);

            await Task.Delay(2500);
            if (!_isLoadingModpack && !_isDownloadingModpack)
                SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            DevLog.Error(ex, $"Failed to download modpack '{modpackCard.Name}'", LogSource.Core);
            SetDownloadStatus($"Download failed: {ex.Message}", showIndicator: true, indicator: StatusIndicatorKind.Error);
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
            SetDownloadStatus("Game directory not found — check Settings", showIndicator: true, indicator: StatusIndicatorKind.Error);
            return;
        }

        if (_loadedMods is null)
        {
            DevLog.Warn($"Cannot launch '{pack.Name}': mods are still loading from API.");
            SetDownloadStatus("Wait for mods to finish loading", showIndicator: true, indicator: StatusIndicatorKind.Error);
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

            if (_stepLaunchGame is not null)
            {
                _stepLaunchGame.State = StepVisualState.Active;
                _stepLaunchGame.DetailText = "Starting game...";
            }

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
                if (_stepLaunchGame is not null)
                {
                    _stepLaunchGame.State = StepVisualState.Done;
                    _stepLaunchGame.DetailText = "Launched";
                }

                DevLog.Success($"Brick Rigs launched successfully with modpack '{pack.Name}'.");
                SetDownloadStatus("Brick Rigs launched", showIndicator: true, indicator: StatusIndicatorKind.Play);

                _gameMonitorCts?.Cancel();
                _gameMonitorCts?.Dispose();
                _gameMonitorCts = new CancellationTokenSource();
                _ = MonitorBrickRigsExitAsync(_gameMonitorCts.Token);

                await Task.Delay(2000, cts.Token);
            }
            else
            {
                _isPlayingGame = false;
                if (_stepLaunchGame is not null)
                {
                    _stepLaunchGame.State = StepVisualState.Error;
                    _stepLaunchGame.DetailText = "Timed out";
                }
                DevLog.Warn("Timed out after 90s waiting for Brick Rigs process to appear.");
            }

            _isLoadingModpack = false;
            SetDownloadStatus("Ready", percent: -1);
        }
        catch (OperationCanceledException)
        {
            StopLaunchAnimation();
            _isPlayingGame = false;
            _isLoadingModpack = false;
            DevLog.Warn($"Launch canceled for modpack '{pack.Name}'.");
            SetDownloadStatus("Ready", percent: -1);
        }
        catch (Exception ex)
        {
            StopLaunchAnimation();
            _isPlayingGame = false;
            _isLoadingModpack = false;
            MarkActiveStepsAsError(ex.Message);
            DevLog.Error(ex, $"Failed to load/launch modpack '{pack.Name}'", LogSource.Core);
            SetDownloadStatus($"Failed: {ex.Message}", showIndicator: true, indicator: StatusIndicatorKind.Error);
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
        InitializeModpackProgressTracker(modpack, globalMods);

        try
        {
            SetDownloadStatus("Checking for mod updates...", percent: 0, indicator: StatusIndicatorKind.Download);

            await _brmmCoreClient.LoadModpackAsync(
                modpack,
                globalMods,
                token,
                applicationDirectory,
                gameDirectory,
                cancellationToken,
                stageProgress: (stage, reportedPercent) =>
                    Dispatcher.UIThread.Post(() => HandleStageProgressUpdate(stage, reportedPercent)),
                log: message =>
                    Dispatcher.UIThread.Post(() => HandleCoreProgressLog(message)));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            MarkActiveStepsAsError(ex.Message);
            DevLog.Error(ex, $"Failed to load modpack '{modpack.Name}'", LogSource.Core);
            SetDownloadStatus("Download failed", showIndicator: true, indicator: StatusIndicatorKind.Error);
            throw;
        }
    }

    private void InitializeModpackProgressTracker(Modpack modpack, IEnumerable<ModCard_v> globalMods)
    {
        _progressSteps.Clear();
        _progressMods.Clear();
        _progressModsById.Clear();
        _activeDownloadingModId = null;
        _activeDownloadingIsUpdate = false;

        _stepCheckUpdates = new ModpackStepItem("Check for mod updates");
        _stepDownloadMods = new ModpackStepItem("Download mods");
        _stepInstallBrickworks = new ModpackStepItem("Install Brickworks", isVisible: false);
        _stepLoadMods = new ModpackStepItem("Load mods into game");
        _stepLaunchGame = new ModpackStepItem("Launch Brick Rigs");

        _stepCheckUpdates.State = StepVisualState.Active;
        _stepCheckUpdates.DetailText = "Checking...";

        _progressSteps.Add(_stepCheckUpdates);
        _progressSteps.Add(_stepDownloadMods);
        _progressSteps.Add(_stepInstallBrickworks);
        _progressSteps.Add(_stepLoadMods);
        _progressSteps.Add(_stepLaunchGame);

        var lookup = new Dictionary<string, ModCard_v>(StringComparer.OrdinalIgnoreCase);
        foreach (ModCard_v gm in globalMods)
        {
            if (!string.IsNullOrWhiteSpace(gm.Identifier))
                lookup[gm.Identifier] = gm;
            if (!string.IsNullOrWhiteSpace(gm.PermamentUrl))
                lookup.TryAdd(gm.PermamentUrl, gm);
            if (!string.IsNullOrWhiteSpace(gm.Modid))
                lookup.TryAdd(gm.Modid, gm);
        }

        if (modpack.ModList is not null)
        {
            foreach (ModpackMod mod in modpack.ModList)
            {
                if (string.IsNullOrWhiteSpace(mod.Modid))
                    continue;

                bool isLocal = mod.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase);
                lookup.TryGetValue(mod.Modid, out ModCard_v? card);

                string displayName = isLocal
                    ? mod.Modid["LOCAL&".Length..]
                    : !string.IsNullOrWhiteSpace(card?.Name)
                        ? card.Name!
                        : mod.Modid;

                string initialStatus = !mod.Enable
                    ? "Disabled"
                    : isLocal
                        ? "Local"
                        : "Pending";

                var item = new ModpackProgressItem(mod.Modid, displayName, initialStatus);
                _progressMods.Add(item);
                _progressModsById[mod.Modid] = item;
            }
        }

        string packTitle = string.IsNullOrWhiteSpace(modpack.Name) ? "Modpack" : modpack.Name;
        PopupModpackTitleText.Text = packTitle;
        PopupOverallStatusText.Text = "Checking for mod updates...";
        PopupModsCountText.Text = _progressMods.Count.ToString(CultureInfo.InvariantCulture);
        PopupErrorBanner.IsVisible = false;
        PopupErrorText.Text = string.Empty;

        _hasModpackProgressData = true;
        UpdateIndicatorClickability();
    }

    private void ClearModpackProgressTracker()
    {
        _hasModpackProgressData = false;
        _activeDownloadingModId = null;
        _progressSteps.Clear();
        _progressMods.Clear();
        _progressModsById.Clear();
        PopupErrorBanner.IsVisible = false;
        PopupErrorText.Text = string.Empty;
        SetDownloadPopupOpen(false);
    }

    private void HandleStageProgressUpdate(string stage, int reportedPercent)
    {
        if (reportedPercent == -2)
            SetDownloadStatus(stage, percent: -2, indicator: StatusIndicatorKind.Download);
        else
            SetDownloadStatus($"{stage} {reportedPercent}%", percent: reportedPercent, indicator: StatusIndicatorKind.Download);

        if (!_hasModpackProgressData)
            return;

        if (stage.Equals("Checking for mod updates...", StringComparison.OrdinalIgnoreCase))
        {
            PopupOverallStatusText.Text = "Checking for mod updates...";
            if (_stepCheckUpdates is not null)
            {
                _stepCheckUpdates.State = StepVisualState.Active;
                _stepCheckUpdates.DetailText = "Checking...";
            }
            return;
        }

        if (stage.Equals("Downloading Mods", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepCheckUpdates is { State: StepVisualState.Active })
            {
                _stepCheckUpdates.State = StepVisualState.Done;
                _stepCheckUpdates.DetailText = "Done";
            }

            if (_stepDownloadMods is not null)
            {
                if (reportedPercent >= 100)
                {
                    _stepDownloadMods.State = StepVisualState.Done;
                    if (_stepDownloadMods.DetailText == "Waiting" || _stepDownloadMods.DetailText.Contains('%'))
                        _stepDownloadMods.DetailText = "Done";
                    PopupOverallStatusText.Text = "Downloads complete";
                }
                else
                {
                    _stepDownloadMods.State = StepVisualState.Active;
                    _stepDownloadMods.DetailText = reportedPercent > 0 ? $"{reportedPercent}%" : "Starting...";
                    PopupOverallStatusText.Text = reportedPercent > 0
                        ? $"Downloading mods • {reportedPercent}%"
                        : "Downloading mods...";
                }
            }
            return;
        }

        if (stage.StartsWith("Downloading ", StringComparison.OrdinalIgnoreCase) ||
            stage.StartsWith("Updating ", StringComparison.OrdinalIgnoreCase) ||
            stage.StartsWith("Downloaded ", StringComparison.OrdinalIgnoreCase) ||
            stage.StartsWith("Updated ", StringComparison.OrdinalIgnoreCase))
        {
            Match counterMatch = StageCounterRegex.Match(stage);
            string counterSuffix = counterMatch.Success
                ? $" ({counterMatch.Groups[1].Value}/{counterMatch.Groups[2].Value})"
                : string.Empty;

            PopupOverallStatusText.Text = reportedPercent >= 0
                ? $"Downloading mods • {reportedPercent}%{counterSuffix}"
                : $"Downloading mods{counterSuffix}";

            if (_stepDownloadMods is not null && _stepDownloadMods.State != StepVisualState.Done)
            {
                _stepDownloadMods.State = StepVisualState.Active;
                if (counterMatch.Success)
                    _stepDownloadMods.DetailText = $"{counterMatch.Groups[1].Value} / {counterMatch.Groups[2].Value}";
            }

            if (!string.IsNullOrWhiteSpace(_activeDownloadingModId) &&
                _progressModsById.TryGetValue(_activeDownloadingModId, out ModpackProgressItem? activeMod))
            {
                string prefix = _activeDownloadingIsUpdate ? "Updating" : "Downloading";
                if (reportedPercent == -2)
                {
                    activeMod.SetState(prefix, ModpackProgressItem.BadgeTone.Active, isIndeterminate: true);
                }
                else if (stage.StartsWith("Downloading ", StringComparison.OrdinalIgnoreCase) ||
                         stage.StartsWith("Updating ", StringComparison.OrdinalIgnoreCase))
                {
                    int modPercent = ComputeSingleItemPercent(stage, reportedPercent);
                    activeMod.SetState($"{prefix} {modPercent}%", ModpackProgressItem.BadgeTone.Active, progressPercent: modPercent);
                }
            }
            return;
        }

        if (stage.Equals("Installing Brickworks", StringComparison.OrdinalIgnoreCase))
        {
            PopupOverallStatusText.Text = reportedPercent >= 100
                ? "Brickworks installed"
                : $"Installing Brickworks • {Math.Clamp(reportedPercent, 0, 100)}%";

            if (_stepInstallBrickworks is not null)
            {
                _stepInstallBrickworks.IsVisible = true;
                if (reportedPercent >= 100)
                {
                    _stepInstallBrickworks.State = StepVisualState.Done;
                    _stepInstallBrickworks.DetailText = "Installed";
                }
                else
                {
                    _stepInstallBrickworks.State = StepVisualState.Active;
                    _stepInstallBrickworks.DetailText = $"{Math.Clamp(reportedPercent, 0, 100)}%";
                }
            }
            return;
        }

        if (stage.Equals("Loading Mods", StringComparison.OrdinalIgnoreCase) ||
            stage.StartsWith("Loading ", StringComparison.OrdinalIgnoreCase) ||
            stage.StartsWith("Loaded ", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepDownloadMods is { State: StepVisualState.Active })
            {
                _stepDownloadMods.State = StepVisualState.Done;
                _stepDownloadMods.DetailText = "Done";
            }

            Match counterMatch = StageCounterRegex.Match(stage);
            string counterSuffix = counterMatch.Success
                ? $" ({counterMatch.Groups[1].Value}/{counterMatch.Groups[2].Value})"
                : string.Empty;

            if (_stepLoadMods is not null)
            {
                if (stage.Equals("Loading Mods", StringComparison.OrdinalIgnoreCase) && reportedPercent >= 100)
                {
                    _stepLoadMods.State = StepVisualState.Done;
                    _stepLoadMods.DetailText = "Done";
                    PopupOverallStatusText.Text = "Mods loaded into game";
                }
                else
                {
                    _stepLoadMods.State = StepVisualState.Active;
                    if (counterMatch.Success)
                        _stepLoadMods.DetailText = $"{counterMatch.Groups[1].Value} / {counterMatch.Groups[2].Value}";
                    PopupOverallStatusText.Text = $"Loading mods into game{counterSuffix}";
                }
            }
        }
    }

    private static int ComputeSingleItemPercent(string stage, int overallPercent)
    {
        Match match = StageCounterRegex.Match(stage);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int indexOneBased) ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int total) ||
            total <= 0)
        {
            return Math.Clamp(overallPercent, 0, 100);
        }

        int itemPercent = (overallPercent * total) - ((indexOneBased - 1) * 100);
        return Math.Clamp(itemPercent, 0, 100);
    }

    private static string FormatSizeKb(long kb)
    {
        if (kb >= 1024L * 1024L)
            return string.Create(CultureInfo.InvariantCulture, $"{kb / (1024.0 * 1024.0):0.##} GB");
        if (kb >= 1024L)
            return string.Create(CultureInfo.InvariantCulture, $"{kb / 1024.0:0.#} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{kb} KB");
    }

    private void HandleCoreProgressLog(string rawMessage)
    {
        if (!_hasModpackProgressData || string.IsNullOrWhiteSpace(rawMessage))
            return;

        string clean = rawMessage.StartsWith("[CORE] ", StringComparison.Ordinal)
            ? rawMessage["[CORE] ".Length..]
            : rawMessage;

        if (clean.StartsWith("All mods are up to date.", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepCheckUpdates is not null)
            {
                _stepCheckUpdates.State = StepVisualState.Done;
                _stepCheckUpdates.DetailText = "All up to date";
            }
            if (_stepDownloadMods is not null)
            {
                _stepDownloadMods.State = StepVisualState.Done;
                _stepDownloadMods.DetailText = "Skipped";
            }
            return;
        }

        if (clean.StartsWith("Starting download queue:", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepCheckUpdates is not null)
            {
                _stepCheckUpdates.State = StepVisualState.Done;
                _stepCheckUpdates.DetailText = "Done";
            }
            if (_stepDownloadMods is not null)
            {
                _stepDownloadMods.State = StepVisualState.Active;
                _stepDownloadMods.DetailText = clean["Starting download queue:".Length..].Trim().TrimEnd('.');
            }
            return;
        }

        if (clean.StartsWith("Brickworks not detected", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepInstallBrickworks is not null)
            {
                _stepInstallBrickworks.IsVisible = true;
                _stepInstallBrickworks.State = StepVisualState.Active;
                _stepInstallBrickworks.DetailText = "Downloading...";
            }
            return;
        }

        if (clean.StartsWith("Successfully installed brickrust", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepInstallBrickworks is not null)
            {
                _stepInstallBrickworks.IsVisible = true;
                _stepInstallBrickworks.State = StepVisualState.Done;
                _stepInstallBrickworks.DetailText = "Installed";
            }
            return;
        }

        if (clean.StartsWith("Disabling all mods", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepCheckUpdates is { State: StepVisualState.Active })
            {
                _stepCheckUpdates.State = StepVisualState.Done;
                _stepCheckUpdates.DetailText = "Done";
            }
            if (_stepDownloadMods is { State: StepVisualState.Active })
            {
                _stepDownloadMods.State = StepVisualState.Done;
                _stepDownloadMods.DetailText = "Done";
            }
            if (_stepLoadMods is not null)
            {
                _stepLoadMods.State = StepVisualState.Active;
                _stepLoadMods.DetailText = "Preparing...";
            }
            return;
        }

        if (clean.StartsWith("Finished loading modpack", StringComparison.OrdinalIgnoreCase))
        {
            if (_stepLoadMods is not null)
            {
                _stepLoadMods.State = StepVisualState.Done;
                _stepLoadMods.DetailText = "Done";
            }
            return;
        }

        ModpackProgressItem? target = FindModItemInLog(clean);
        if (target is null)
            return;

        if (clean.StartsWith("Skipping local mod", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Local", ModpackProgressItem.BadgeTone.Neutral, progressPercent: 0);
        }
        else if (clean.Contains("is up to date", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Up to date", ModpackProgressItem.BadgeTone.Muted, progressPercent: 100);
        }
        else if (clean.StartsWith("Update detected for mod", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Update queued", ModpackProgressItem.BadgeTone.Neutral, progressPercent: 0);
        }
        else if (clean.Contains("queued for download", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Queued", ModpackProgressItem.BadgeTone.Neutral, progressPercent: 0);
        }
        else if (clean.StartsWith("Updating mod ", StringComparison.OrdinalIgnoreCase))
        {
            _activeDownloadingModId = target.ModId;
            _activeDownloadingIsUpdate = true;
            target.SetState("Updating", ModpackProgressItem.BadgeTone.Active, progressPercent: 1);
        }
        else if (clean.StartsWith("Downloading mod ", StringComparison.OrdinalIgnoreCase))
        {
            _activeDownloadingModId = target.ModId;
            _activeDownloadingIsUpdate = false;
            target.SetState("Downloading", ModpackProgressItem.BadgeTone.Active, progressPercent: 1);
        }
        else if (clean.StartsWith("Updated '", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(_activeDownloadingModId, target.ModId, StringComparison.OrdinalIgnoreCase))
                _activeDownloadingModId = null;

            Match kb = SizeKbRegex.Match(clean);
            string label = kb.Success && long.TryParse(kb.Groups[1].Value, out long size)
                ? $"Updated • {FormatSizeKb(size)}"
                : "Updated";
            target.SetState(label, ModpackProgressItem.BadgeTone.Muted, progressPercent: 100);
        }
        else if (clean.StartsWith("Downloaded '", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(_activeDownloadingModId, target.ModId, StringComparison.OrdinalIgnoreCase))
                _activeDownloadingModId = null;

            Match kb = SizeKbRegex.Match(clean);
            string label = kb.Success && long.TryParse(kb.Groups[1].Value, out long size)
                ? $"Downloaded • {FormatSizeKb(size)}"
                : "Downloaded";
            target.SetState(label, ModpackProgressItem.BadgeTone.Muted, progressPercent: 100);
        }
        else if (clean.Contains("is disabled; skipping", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Disabled", ModpackProgressItem.BadgeTone.Neutral, progressPercent: 0);
        }
        else if (clean.StartsWith("Loading mod ", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Loading", ModpackProgressItem.BadgeTone.Active, isIndeterminate: true);
        }
        else if (clean.StartsWith("Installed PAK mod", StringComparison.OrdinalIgnoreCase) ||
                 clean.StartsWith("Installed DLL mod", StringComparison.OrdinalIgnoreCase) ||
                 clean.StartsWith("Installed ZIP mod", StringComparison.OrdinalIgnoreCase) ||
                 clean.StartsWith("Enabled cached", StringComparison.OrdinalIgnoreCase))
        {
            target.SetState("Loaded", ModpackProgressItem.BadgeTone.Done, progressPercent: 100);
        }
    }

    private ModpackProgressItem? FindModItemInLog(string cleanMessage)
    {
        foreach (ModpackProgressItem item in _progressMods)
        {
            if (cleanMessage.Contains($"({item.ModId})", StringComparison.OrdinalIgnoreCase) ||
                cleanMessage.Contains($"'{item.ModId}'", StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    private void MarkActiveStepsAsError(string errorMessage)
    {
        if (!_hasModpackProgressData)
            return;

        PopupOverallStatusText.Text = "Failed";
        PopupErrorText.Text = errorMessage;
        PopupErrorBanner.IsVisible = true;

        foreach (ModpackStepItem step in _progressSteps)
        {
            if (step.State == StepVisualState.Active)
            {
                step.State = StepVisualState.Error;
                step.DetailText = "Failed";
            }
        }

        if (!string.IsNullOrWhiteSpace(_activeDownloadingModId) &&
            _progressModsById.TryGetValue(_activeDownloadingModId, out ModpackProgressItem? activeMod))
        {
            activeMod.SetState("Failed", ModpackProgressItem.BadgeTone.Error, progressPercent: 100);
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
}