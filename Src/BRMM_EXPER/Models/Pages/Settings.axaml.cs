using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BRMM_Core;
using BRMM_EXPER.Functions;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Settings : UserControl
    {
        private static readonly JsonSerializerOptions CacheJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly string AppDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BRMM");

        private readonly ConfigManager _configManager = new();
        private BRMM_Config? _config;
        private readonly string _version = BrmmCoreConfig.GetVersion();
        private bool _eventsAssigned;
        private bool _isUpdatingUi;
        private bool _isClearingCache;

        public event EventHandler<BRMM_Config>? ConfigChanged;
        public event EventHandler<string>? HomeVariantChanged;

        public Settings()
        {
            InitializeComponent();
            AssignButtonClickEvents();
            UpdateEverything();
            SelectHomeVariant(AppSettings.HomeVariant);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty && IsVisible && !_isClearingCache)
                _ = RefreshCacheSummaryAsync();
        }

        public void UpdateEverything()
        {
            _config = _configManager.ReloadConfig();
            if (_config is null)
            {
                UpdateAccountUi();
                _ = RefreshCacheSummaryAsync();
                return;
            }

            _config.Allowences ??= new AllowenceConfig();
            _config.Main_Style ??= new StyleConfig();
            UpdateUi();
            SetupPage_f();
            AppSettings.Publish(_config);
            _ = RefreshCacheSummaryAsync();
        }

        public void SelectHomeVariant(string? styleOrVariant)
        {
            string variant = AppSettings.NormalizeHomeVariant(styleOrVariant);
            int targetIndex = variant switch
            {
                "Home1" => 1,
                "Home2" => 2,
                _ => 0
            };

            _isUpdatingUi = true;
            try
            {
                if (HomeScreenStyleComboBox.SelectedIndex != targetIndex)
                    HomeScreenStyleComboBox.SelectedIndex = targetIndex;
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private bool IsSignedIn()
        {
            return _config is not null
                   && !string.IsNullOrWhiteSpace(_config.Token)
                   && _config.User is not null
                   && _config.User.Id != "-0";
        }

        private void UpdateAccountUi()
        {
            if (IsSignedIn() && _config?.User is { } user)
            {
                AccountStatusText.Text = $"Signed in as: {user.Username}";
                ManageAccountButton.Content = "Sign out";
            }
            else
            {
                AccountStatusText.Text = "Sign in to your Brmm account.";
                ManageAccountButton.Content = "Sign in";
            }
        }

        private void UpdateUi()
        {
            if (_config is null)
            {
                UpdateAccountUi();
                return;
            }

            _isUpdatingUi = true;
            try
            {
                ExperimentalBRMM.IsChecked = _config.Experimental ?? false;
                DeveloperSettings.IsChecked = _config.Allowences.Developer_Settings ?? false;
                DiscordRPCButton.IsChecked = _config.Allowences.Discord_Rpc ?? false;
                TelemetryButton.IsChecked = _config.Allowences.Telementry ?? false;
                GamePathTextBox.Text = _config.Game_Directory ?? string.Empty;
                SelectHomeVariant(_config.Main_Style?.Home_Page_Style);
                UpdateAccountUi();
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private void AssignButtonClickEvents()
        {
            if (_eventsAssigned) return;
            _eventsAssigned = true;

            ManageAccountButton.Click += OnManageAccountClick;

            ExperimentalBRMM.IsCheckedChanged += OnSettingChanged;
            DeveloperSettings.IsCheckedChanged += OnSettingChanged;
            DiscordRPCButton.IsCheckedChanged += OnSettingChanged;
            TelemetryButton.IsCheckedChanged += OnSettingChanged;

            HomeScreenStyleComboBox.SelectionChanged += OnHomeScreenStyleChanged;
            GamePathTextBox.TextChanged += OnGamePathChanged;
            BrowseGamePathButton.Click += OnBrowseGamePathClick;
            ClearCacheButton.Click += OnClearCacheClick;
        }

        private async Task RefreshCacheSummaryAsync()
        {
            if (_isClearingCache)
                return;

            try
            {
                long cachedBytes = await Task.Run(ScanCacheBytes);
                if (_isClearingCache)
                    return;

                ClearCacheStatusText.Text = $"Clear cache ({FormatGigabytes(cachedBytes)})";
            }
            catch
            {
                ClearCacheStatusText.Text = "Clear cache";
            }
        }

        private async void OnClearCacheClick(object? sender, RoutedEventArgs e)
        {
            if (_isClearingCache)
                return;

            _isClearingCache = true;
            ClearCacheButton.IsEnabled = false;
            ClearCacheButton.Content = "Clearing...";
            ClearCacheStatusText.Text = "Clearing cache...";

            try
            {
                CacheClearResult result = await Task.Run(ClearCacheCore);
                ModCard.ClearFailedImageCache();

                string savedGb = FormatGigabytes(result.FreedBytes);
                ClearCacheStatusText.Text = $"Clear cache — {savedGb} saved";
                DevLog.Success($"Cleared cache: {savedGb} saved (kept {result.KeptLocalFiles} LOCAL& mod(s)).");
            }
            catch (Exception ex)
            {
                ClearCacheStatusText.Text = $"Failed to clear cache: {ex.Message}";
                DevLog.Error(ex, "Failed clearing cache");
            }
            finally
            {
                _isClearingCache = false;
                ClearCacheButton.Content = "Clear Cache";
                ClearCacheButton.IsEnabled = true;
            }
        }

        private static long ScanCacheBytes()
        {
            string modsDir = Path.Combine(AppDirectory, "Mods");
            string imagesDir = Path.Combine(AppDirectory, "Cache", "Images");

            long totalBytes = 0;

            if (Directory.Exists(modsDir))
            {
                foreach (string file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try { totalBytes += new FileInfo(file).Length; } catch { }
                }
            }

            if (Directory.Exists(imagesDir))
            {
                foreach (string file in Directory.EnumerateFiles(imagesDir, "*", SearchOption.AllDirectories))
                {
                    try { totalBytes += new FileInfo(file).Length; } catch { }
                }
            }

            return totalBytes;
        }

        private static CacheClearResult ClearCacheCore()
        {
            string modsDir = Path.Combine(AppDirectory, "Mods");
            string cacheConfigPath = Path.Combine(AppDirectory, "mods.config");
            string imagesDir = Path.Combine(AppDirectory, "Cache", "Images");

            int keptLocalFiles = 0;
            long freedBytes = 0;

            if (Directory.Exists(modsDir))
            {
                foreach (string file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly).ToArray())
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                    {
                        keptLocalFiles++;
                        continue;
                    }

                    if (TryDeleteCachedFile(file, out long bytes))
                        freedBytes += bytes;
                }

                foreach (string dir in Directory.EnumerateDirectories(modsDir, ".brmm-staging-*", SearchOption.TopDirectoryOnly).ToArray())
                {
                    TryDeleteDirectory(dir);
                }
            }

            if (File.Exists(cacheConfigPath))
            {
                try
                {
                    List<ModCacheEntry>? entries = JsonSerializer.Deserialize<List<ModCacheEntry>>(
                        File.ReadAllText(cacheConfigPath), CacheJsonOptions);

                    List<ModCacheEntry> localEntries = entries?
                        .Where(e => !string.IsNullOrWhiteSpace(e.Modid) &&
                                    e.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                        .ToList() ?? new List<ModCacheEntry>();

                    if (localEntries.Count == 0)
                    {
                        if (TryDeleteCachedFile(cacheConfigPath, out long bytes))
                            freedBytes += bytes;
                    }
                    else if (entries is not null && localEntries.Count != entries.Count)
                    {
                        File.WriteAllText(cacheConfigPath, JsonSerializer.Serialize(localEntries, CacheJsonOptions));
                    }
                }
                catch
                {
                    if (TryDeleteCachedFile(cacheConfigPath, out long bytes))
                        freedBytes += bytes;
                }
            }

            if (Directory.Exists(imagesDir))
            {
                foreach (string file in Directory.EnumerateFiles(imagesDir, "*", SearchOption.AllDirectories).ToArray())
                {
                    if (TryDeleteCachedFile(file, out long bytes))
                        freedBytes += bytes;
                }
            }

            return new CacheClearResult(keptLocalFiles, freedBytes);
        }

        private static bool TryDeleteCachedFile(string path, out long fileBytes)
        {
            fileBytes = 0;
            try
            {
                if (!File.Exists(path))
                    return false;

                fileBytes = new FileInfo(path).Length;
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);

                File.Delete(path);
                return true;
            }
            catch (Exception ex)
            {
                DevLog.Warn($"Could not delete cached file '{path}': {ex.Message}");
                return false;
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;

                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        FileAttributes attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                    catch { }
                }

                Directory.Delete(path, recursive: true);
            }
            catch
            {
                // Ignore locked temp directory
            }
        }

        private static string FormatGigabytes(long bytes) =>
            string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB");

        private readonly record struct CacheClearResult(int KeptLocalFiles, long FreedBytes);

        private void OnManageAccountClick(object? sender, RoutedEventArgs e)
        {
            _config ??= _configManager.ReloadConfig() ?? new BRMM_Config();

            if (IsSignedIn())
            {
                _config.Token = null;
                _config.User = new BrmmUser
                {
                    Id = "-0",
                    Username = "Guest",
                    Bio = "",
                    SupportTier = 0,
                    JoinDate = DateTime.Now
                };

                SaveAndBroadcast();
                UpdateAccountUi();
                DevLog.Info("Signed out of BRMM account.");
            }
            else
            {
                AccountStatusText.Text = "Waiting for browser authorization...";
                ProtocolAuthService.StartBrowserLogin("https://exp.brmm.ovh/quicklogin");
                DevLog.Info("Started browser Quick Login from Settings.");
            }
        }

        private void OnHomeScreenStyleChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi) return;

            string selected = (HomeScreenStyleComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default";
            string variant = AppSettings.NormalizeHomeVariant(selected);

            if (_config is not null)
            {
                _config.Main_Style ??= new StyleConfig();
                _config.Main_Style.Home_Page_Style = variant;
                SaveAndBroadcast();
            }
            else
            {
                AppSettings.SetHomeVariant(variant);
            }

            HomeVariantChanged?.Invoke(this, variant);
            DevLog.Info($"Home screen style changed to '{selected}' ({variant}).");
        }

        private void OnSettingChanged(object? sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi || _config is null) return;

            _config.Allowences ??= new AllowenceConfig();
            _config.Experimental = ExperimentalBRMM.IsChecked ?? false;
            _config.Allowences.Developer_Settings = DeveloperSettings.IsChecked ?? false;
            _config.Allowences.Discord_Rpc = DiscordRPCButton.IsChecked ?? false;
            _config.Allowences.Telementry = TelemetryButton.IsChecked ?? false;

            SaveAndBroadcast();
            DevLog.Info(
                $"Settings updated (Experimental={_config.Experimental}, Dev={_config.Allowences.Developer_Settings}, " +
                $"RPC={_config.Allowences.Discord_Rpc}, Telemetry={_config.Allowences.Telementry}).");
        }

        private void OnGamePathChanged(object? sender, TextChangedEventArgs e)
        {
            if (_isUpdatingUi || _config is null) return;

            _config.Game_Directory = string.IsNullOrWhiteSpace(GamePathTextBox.Text)
                ? null
                : GamePathTextBox.Text.Trim();

            SaveAndBroadcast();
        }

        private async void OnBrowseGamePathClick(object? sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null || _config is null) return;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Brick Rigs Game Directory",
                AllowMultiple = false
            });

            if (folders.Count == 0) return;

            string? selectedPath = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(selectedPath)) return;

            _isUpdatingUi = true;
            try
            {
                GamePathTextBox.Text = selectedPath;
            }
            finally
            {
                _isUpdatingUi = false;
            }

            _config.Game_Directory = selectedPath;
            SaveAndBroadcast();
            DevLog.Success($"Game directory updated to '{selectedPath}'.");
        }

        private void SaveAndBroadcast()
        {
            if (_config is null) return;
            _configManager.UpdateConfig(_config);
            AppSettings.Publish(_config);
            ConfigChanged?.Invoke(this, _config);
        }

        private void SetupPage_f()
        {
            BRMMCoreVersion.Text = $"{_version} ●︎ by Brick Rigs Modded team";
        }
    }
}

namespace BRMM_EXPER
{
    public static class AppSettings
    {
        public static BRMM_Config? Current { get; private set; }
        public static string HomeVariant { get; private set; } = LoadHomeVariant();

        public static event Action<BRMM_Config>? Changed;
        public static event Action<string>? HomeVariantChanged;

        public static void Publish(BRMM_Config config)
        {
            Current = config;

            if (!string.IsNullOrWhiteSpace(config.Main_Style?.Home_Page_Style))
            {
                string normalized = NormalizeHomeVariant(config.Main_Style.Home_Page_Style);
                if (HomeVariant != normalized)
                {
                    HomeVariant = normalized;
                    HomeVariantChanged?.Invoke(normalized);
                }
            }

            Changed?.Invoke(config);
        }

        public static string NormalizeHomeVariant(string? styleOrVariant) => styleOrVariant?.Trim() switch
        {
            "Compact" or "Home1" => "Home1",
            "Minimalistic" or "Home2" => "Home2",
            _ => "Home0"
        };

        public static void SetHomeVariant(string? styleOrVariant)
        {
            string normalized = NormalizeHomeVariant(styleOrVariant);
            if (HomeVariant == normalized)
                return;

            HomeVariant = normalized;

            try
            {
                var configManager = new ConfigManager();
                var config = configManager.ReloadConfig();
                if (config is not null)
                {
                    config.Main_Style ??= new StyleConfig();
                    if (config.Main_Style.Home_Page_Style != normalized)
                    {
                        config.Main_Style.Home_Page_Style = normalized;
                        configManager.UpdateConfig(config);
                    }

                    Current = config;
                    Changed?.Invoke(config);
                }
            }
            catch (Exception ex)
            {
                DevLog.Warn($"Could not persist home screen style: {ex.Message}");
            }

            HomeVariantChanged?.Invoke(normalized);
        }

        private static string LoadHomeVariant()
        {
            try
            {
                var config = new ConfigManager().ReloadConfig();
                Current = config;
                return NormalizeHomeVariant(config?.Main_Style?.Home_Page_Style);
            }
            catch
            {
                return "Home0";
            }
        }
    }
}