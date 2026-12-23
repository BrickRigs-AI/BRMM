using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using BRMM_Core;
using BRMM_EXPER.Functions;
using BRMM_EXPER.Views;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Home_Minmalistic : UserControl
    {
        private const string NewsFeedUrl = "https://fluppisoft.com/br-news.json";
        private const string DiscordUrl = "https://exp.brmm.ovh";
        private const string CreateProjectUrl = "https://exp.brmm.ovh/mod_construct";
        private const string QuickLoginUrl = "https://exp.brmm.ovh/quicklogin";

        private static readonly HttpClient NewsHttpClient = CreateHttpClient();

        private IReadOnlyList<ModCard_v>? _allMods;
        private List<BrNewsItem> _newsItems = new();
        private int _newsIndex;
        private bool _newsLoaded;

        public event EventHandler<Modpack>? PlayRequested;
        public event EventHandler<Modpack>? LocalModpackDetailsRequested;
        public event EventHandler<ModCard_v>? InstallRequested;
        public event EventHandler<ModCard_v>? DetailsRequested;
        public event EventHandler? DiscoveryRequested;

        public Home_Minmalistic()
        {
            InitializeComponent();

            DiscordTileButton.Click += (_, _) => OpenExternalUrl(DiscordUrl);
            DiscoveryTileButton.Click += (_, _) => DiscoveryRequested?.Invoke(this, EventArgs.Empty);
            CreateProjectButton.Click += (_, _) => OpenExternalUrl(CreateProjectUrl);
            SignInProjectsButton.Click += (_, _) => ProtocolAuthService.StartBrowserLogin(QuickLoginUrl);

            NewsTileButton.Click += (_, _) =>
            {
                if (_newsItems.Count > 0 && !string.IsNullOrWhiteSpace(_newsItems[_newsIndex].Url))
                    OpenExternalUrl(_newsItems[_newsIndex].Url!);
            };

            PrevNewsButton.Click += (_, _) => CycleNews(-1);
            NextNewsButton.Click += (_, _) => CycleNews(1);

            ProjectsItemsPanel.AddHandler(ModCard.InstallRequestedEvent, OnProjectInstallRequested);
            ProjectsItemsPanel.AddHandler(ModCard.DetailsRequestedEvent, OnProjectDetailsRequested);

            AppSettings.Changed += OnAppSettingsChanged;
            MainWindow.AuthStateChanged += OnAuthStateChanged;

            RefreshModpackList();
            RefreshProjects();
            _ = LoadNewsAsync();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && IsVisible)
            {
                RefreshModpackList();
                RefreshProjects();
            }
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Launcher/1.0");
            return client;
        }

        private void OnAppSettingsChanged(BRMM_Config _)
        {
            if (IsVisible)
                RefreshModpackList();

            RefreshProjects();
        }

        private void OnAuthStateChanged(BRMM_Config _) => RefreshProjects();

        public void SetPopularItems(IReadOnlyList<ModCard_v>? mods)
        {
            _allMods = mods;
            RefreshProjects();
        }

        public void RefreshModpackList()
        {
            ModpacksListPanel.Children.Clear();

            IReadOnlyList<Modpack> packs;
            try
            {
                packs = BrmmCoreStorage.GetLocalModpacks(MainWindow.ApplicationDirectory);
            }
            catch
            {
                packs = Array.Empty<Modpack>();
            }

            var sorted = packs
                .OrderByDescending(p => p.LastPlayed.HasValue)
                .ThenByDescending(p => p.LastPlayed ?? DateTime.MinValue)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            EmptyModpacksText.IsVisible = sorted.Count == 0;

            foreach (Modpack pack in sorted)
                ModpacksListPanel.Children.Add(BuildModpackRow(pack));
        }

        private Control BuildModpackRow(Modpack pack)
        {
            string initials = Modpage.GetInitials(pack.Name);
            int enabledCount = pack.ModList?.Count(m => m.Enable) ?? 0;
            string lastPlayedText = FormatLastPlayed(pack.LastPlayed);

            var card = new Border { Classes = { "ModpackRowCard" } };
            card.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                    LocalModpackDetailsRequested?.Invoke(this, pack);
            };

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 12
            };

            var iconBox = new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(10),
                Background = SolidColorBrush.Parse("#25252D"),
                ClipToBounds = true,
                Child = new TextBlock
                {
                    Text = initials,
                    FontSize = 15,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBox, 0);

            var infoStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 3
            };
            infoStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(pack.Name) ? "Unnamed Modpack" : pack.Name,
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = $"{lastPlayedText} • {enabledCount} mod{(enabledCount == 1 ? "" : "s")}",
                FontSize = 12,
                Foreground = SolidColorBrush.Parse("#9CA3AF"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(infoStack, 1);

            var playBtn = new Button
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(9),
                Background = SolidColorBrush.Parse("#F5961A"),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new PathIcon
                {
                    Width = 18,
                    Height = 18,
                    Foreground = Brushes.White,
                    Data = Geometry.Parse("M8,17.18V6.82Q8,6.4 8.3,6.11Q8.6,5.82 9,5.82q0.13,0 0.26,0.04T9.53,5.97l8.15,5.18q0.23,0.15 0.34,0.38q0.11,0.23 0.11,0.48t-0.11,0.47t-0.34,0.38L9.53,18.02Q9.4,18.1 9.26,18.14Q9.13,18.18 9,18.18q-0.4,0-0.7-0.29T8,17.18ZM10,12Zm0,3.35L15.25,12L10,8.65v6.7Z")
                }
            };
            ToolTip.SetTip(playBtn, $"Play {pack.Name}");
            playBtn.Click += (_, e) =>
            {
                e.Handled = true;
                PlayRequested?.Invoke(this, pack);
            };
            Grid.SetColumn(playBtn, 2);

            grid.Children.Add(iconBox);
            grid.Children.Add(infoStack);
            grid.Children.Add(playBtn);
            card.Child = grid;
            return card;
        }

        public void RefreshProjects()
        {
            ClearProjectCards();

            BRMM_Config? config = AppSettings.Current ?? new ConfigManager().ReloadConfig();
            bool isSignedIn = config is not null
                              && !string.IsNullOrWhiteSpace(config.Token)
                              && config.User is not null
                              && config.User.Id != "-0";

            if (!isSignedIn)
            {
                ProjectsScrollViewer.IsVisible = false;
                EmptyProjectsPanel.IsVisible = false;
                NotLoggedInProjectsPanel.IsVisible = true;
                return;
            }

            NotLoggedInProjectsPanel.IsVisible = false;

            if (_allMods is null)
            {
                ProjectsScrollViewer.IsVisible = false;
                EmptyProjectsPanel.IsVisible = false;
                return;
            }

            BrmmUser user = config!.User!;
            var myMods = _allMods
                .Where(mod => IsUserProject(mod, user))
                .ToList();

            if (myMods.Count == 0)
            {
                ProjectsScrollViewer.IsVisible = false;
                EmptyProjectsPanel.IsVisible = true;
                return;
            }

            EmptyProjectsPanel.IsVisible = false;
            ProjectsScrollViewer.IsVisible = true;

            foreach (ModCard_v mod in myMods)
            {
                ProjectsItemsPanel.Children.Add(new ModCard { DataContext = mod });
            }
        }

        private void ClearProjectCards()
        {
            foreach (Control child in ProjectsItemsPanel.Children)
            {
                if (child is ModCard card)
                    card.DataContext = null;
            }
            ProjectsItemsPanel.Children.Clear();
        }

        private static bool IsUserProject(ModCard_v mod, BrmmUser user)
        {
            if (MatchesUser(mod.Owner, user))
                return true;

            return mod.Members != null && mod.Members.Any(m => MatchesUser(m, user));
        }

        private static bool MatchesUser(BrmmContributor? contributor, BrmmUser user)
        {
            if (contributor is null)
                return false;

            if (!string.IsNullOrWhiteSpace(contributor.Id) && !string.IsNullOrWhiteSpace(user.Id))
                return string.Equals(contributor.Id, user.Id, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(contributor.Username) && !string.IsNullOrWhiteSpace(user.Username))
                return string.Equals(contributor.Username, user.Username, StringComparison.OrdinalIgnoreCase);

            return false;
        }

        private void OnProjectInstallRequested(object? sender, RoutedEventArgs e)
        {
            if ((e.Source as Control)?.DataContext is ModCard_v mod)
                InstallRequested?.Invoke(this, mod);
        }

        private void OnProjectDetailsRequested(object? sender, RoutedEventArgs e)
        {
            if ((e.Source as Control)?.DataContext is ModCard_v mod)
                DetailsRequested?.Invoke(this, mod);
        }

        private async Task LoadNewsAsync()
        {
            if (_newsLoaded) return;
            _newsLoaded = true;

            try
            {
                var items = await NewsHttpClient.GetFromJsonAsync<List<BrNewsItem>>(NewsFeedUrl);
                if (items is { Count: > 0 })
                {
                    _newsItems = items
                        .OrderByDescending(i => i.Date ?? DateTimeOffset.MinValue)
                        .ToList();
                    _newsIndex = 0;
                    RenderCurrentNews();
                    return;
                }
            }
            catch
            {
                // Fallback text below if offline
            }

            NewsTitleText.Text = "Brick Rigs News";
            NewsSummaryText.Text = "Unable to load news right now.";
            NewsDateText.Text = "";
            PrevNewsButton.IsVisible = false;
            NextNewsButton.IsVisible = false;
        }

        private void CycleNews(int delta)
        {
            if (_newsItems.Count == 0) return;
            _newsIndex = (_newsIndex + delta + _newsItems.Count) % _newsItems.Count;
            RenderCurrentNews();
        }

        private void RenderCurrentNews()
        {
            if (_newsItems.Count == 0) return;

            BrNewsItem item = _newsItems[_newsIndex];
            NewsTitleText.Text = item.Title ?? "Brick Rigs News";
            NewsSummaryText.Text = item.Summary ?? string.Empty;
            NewsDateText.Text = item.Date.HasValue
                ? item.Date.Value.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
                : string.Empty;

            bool multiple = _newsItems.Count > 1;
            PrevNewsButton.IsVisible = multiple;
            NextNewsButton.IsVisible = multiple;

            if (!string.IsNullOrWhiteSpace(item.PreviewImage))
                _ = LoadNewsPreviewImageAsync(item.PreviewImage);
        }

        private async Task LoadNewsPreviewImageAsync(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
                    return;

                byte[] bytes = await NewsHttpClient.GetByteArrayAsync(uri);
                await using var ms = new MemoryStream(bytes);
                NewsBackgroundImage.Source = new Bitmap(ms);
            }
            catch
            {
                // Keep default Fluppisoft.jpg
            }
        }

        private static string FormatLastPlayed(DateTime? lastPlayed)
        {
            if (lastPlayed is not DateTime dt)
                return "Never played";

            var utc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
            var span = DateTime.UtcNow - utc;
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;

            if (span.TotalMinutes < 1) return "Played just now";
            if (span.TotalHours < 1) return $"Played {(int)span.TotalMinutes}m ago";
            if (span.TotalDays < 1) return $"Played {(int)span.TotalHours}h ago";
            if (span.TotalDays < 30) return $"Played {(int)span.TotalDays}d ago";
            return $"Played {utc.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
                // Ignore browser launch failures
            }
        }

        private sealed class BrNewsItem
        {
            [JsonPropertyName("title")] public string? Title { get; set; }
            [JsonPropertyName("summary")] public string? Summary { get; set; }
            [JsonPropertyName("url")] public string? Url { get; set; }
            [JsonPropertyName("date")] public DateTimeOffset? Date { get; set; }
            [JsonPropertyName("preview_image")] public string? PreviewImage { get; set; }
        }
    }
}