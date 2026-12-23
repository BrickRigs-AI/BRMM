using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using BRMM_Core;
using BRMM_EXPER.Functions;
using BRMM_EXPER.Views;
using System;

namespace BRMM_EXPER.Models.SubPage
{
    public partial class Setup : ContentPage
    {
        private bool Login_With_Brmm = true;
        public MainWindow? mainWindow;

        public Setup()
        {
            InitializeComponent();
            Configure_f();
        }

        public void Configure_f()
        {
            FirstPage.IsVisible = true;
            Account.IsVisible = false;
            Settings.IsVisible = false;

            string GamePath = BrmmCoreStorage.FindGameInstallPath();
            GamePathTextBox.Text = GamePath;

            BrmmAccountModeButton.Click += (s, e) =>
            {
                Login_With_Brmm = true;
                GuestModeButton.BorderThickness = new Thickness(0);
                BrmmAccountModeButton.BorderThickness = new Thickness(1.5);
            };

            GuestModeButton.Click += (s, e) =>
            {
                Login_With_Brmm = false;
                BrmmAccountModeButton.BorderThickness = new Thickness(0);
                GuestModeButton.BorderThickness = new Thickness(1.5);
            };

            ChangeGamePathButton.Click += async (s, e) =>
            {
                var topLevel = TopLevel.GetTopLevel(this);
                if (topLevel is null || !topLevel.StorageProvider.CanPickFolder)
                    return;

                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Select Game folder",
                    AllowMultiple = false
                });

                if (folders.Count > 0)
                {
                    var localPath = folders[0].TryGetLocalPath();
                    if (localPath is not null)
                    {
                        GamePathTextBox.Text = localPath;
                    }
                }
            };

            StartButton.Click += (s, e) =>
            {
                FirstPage.IsVisible = false;
                Settings.IsVisible = true;
            };

            NextButton.Click += (s, e) =>
            {
                Settings.IsVisible = false;
                Account.IsVisible = true;
            };

            FinishButton.Click += (s, e) =>
            {
                Setup_f();
            };
        }

        public void Setup_f()
        {
            BrmmUser user = new BrmmUser
            {
                Id = "-0",
                Username = "Guest",
                Bio = "",
                SupportTier = 0,
                JoinDate = DateTime.Now
            };

            AllowenceConfig allowences = new AllowenceConfig
            {
                Discord_Rpc = DiscordRPCCheckBox.IsChecked,
                Telementry = TelemetryCheckBox.IsChecked
            };

            string homeStyle = (HomeScreenStyleComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default";

            BRMM_Config config = new BRMM_Config
            {
                User = user,
                Experimental = ExperimentalBRMM.IsChecked,
                Token = "",
                Allowences = allowences,
                Game_Directory = GamePathTextBox.Text,
                Main_Style = new StyleConfig
                {
                    Home_Page_Style = homeStyle,
                    MainColor = "#101013",
                    SecondaryColor = "#000000",
                    ThirdColor = "#1c1c20",
                    Text_Primary_Color = "#FFFFFF",
                    Text_Secondary_Color = "#cccccc"
                }
            };

            var configManager = mainWindow?.ConfigManager ?? new ConfigManager();
            configManager.UpdateConfig(config);

            if (Login_With_Brmm)
            {
                LoginToBrmm_f();
            }
            else if (mainWindow != null)
            {
                mainWindow.SetupPage.IsVisible = false;
            }
        }

        public void LoginToBrmm_f()
        {
            if (FinishButton.Content is TextBlock tb)
                tb.Text = "Waiting for browser... (Click to retry)";

            ProtocolAuthService.StartBrowserLogin("https://exp.brmm.ovh/quicklogin");
        }
    }
}