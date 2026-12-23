using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BRMM_Core;
using BRMM_EXPER.Functions;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Settings : UserControl
    {
        private readonly ConfigManager _configManager = new();
        private BRMM_Config? _config;
        private readonly string _version = BrmmCoreConfig.GetVersion();
        private bool _eventsAssigned;
        private bool _isUpdatingUi;

        public event EventHandler<BRMM_Config>? ConfigChanged;
        public event EventHandler<string>? HomeVariantChanged;

        public Settings()
        {
            InitializeComponent();
            AssignButtonClickEvents();
            UpdateEverything();
            SelectHomeVariant(AppSettings.HomeVariant);
        }

        public void UpdateEverything()
        {
            _config = _configManager.ReloadConfig();
            if (_config is null)
            {
                UpdateAccountUi();
                return;
            }

            _config.Allowences ??= new AllowenceConfig();
            _config.Main_Style ??= new StyleConfig();
            UpdateUi();
            SetupPage_f();
            AppSettings.Publish(_config);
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
        }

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