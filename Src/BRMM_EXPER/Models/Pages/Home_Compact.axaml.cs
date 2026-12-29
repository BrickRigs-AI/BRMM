using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using BRMM_Core;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Home_Compact : UserControl
    {
        private const int ModpacksPageSize = 6;
        private const int ModsPageSize = 10;

        public static readonly string ApplicationDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BRMM");

        private static Geometry? _playIconGeometry;
        private static Geometry? _clockIconGeometry;
        private static Geometry? _modsIconGeometry;
        private static readonly IBrush MutedTextBrush = SolidColorBrush.Parse("#9CA3AF");

        private List<Modpack> _allModpacks = new();
        private List<Modpack> _orderedModpacks = new();
        private List<ModCard_v> _popularMods = new();

        private int _shownModpacksCount;
        private int _shownModsCount;
        private bool _sortByRecentlyPlayed;
        private bool _hasLoadedModsOnce;

        public event EventHandler<Modpack>? PlayRequested;
        public event EventHandler<Modpack>? LocalModpackDetailsRequested;
        public event EventHandler<ModCard_v>? InstallRequested;
        public event EventHandler<ModCard_v>? DetailsRequested;

        public Home_Compact()
        {
            InitializeComponent();

            OrderNoneMenuItem.Click += (_, _) => SetModpackOrder(recentlyPlayed: false);
            OrderRecentlyPlayedMenuItem.Click += (_, _) => SetModpackOrder(recentlyPlayed: true);

            ShowMoreModpacksButton.Click += (_, _) => RenderNextModpacksPage();
            ShowMoreModsButton.Click += (_, _) => RenderNextModsPage();

            PopularModsViewer.AddHandler(ModCard.InstallRequestedEvent, OnOnlineCardInstallRequested);
            PopularModsViewer.AddHandler(ModCard.DetailsRequestedEvent, OnOnlineCardDetailsRequested);

            AppSettings.Changed += _ =>
            {
                if (IsVisible)
                    RefreshModpackList();
            };
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty)
            {
                if (IsVisible)
                {
                    RefreshModpackList();
                    RenderPopularMods(reset: true);
                }
                else
                {
                    ClearModpackCards();
                    ClearPopularModCards();
                }
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ClearModpackCards();
            ClearPopularModCards();
        }

        /// <summary>
        /// Compatibility helper (LastPlayed is now stored directly inside the .brm file via BrmmCoreStorage.RecordLastPlayed).
        /// </summary>
        public static void RecordRecentlyPlayed(string? modpackName)
        {
            if (string.IsNullOrWhiteSpace(modpackName))
                return;

            try
            {
                Modpack? match = BrmmCoreStorage.GetLocalModpacks(ApplicationDirectory)
                    .FirstOrDefault(p => string.Equals(p.Name, modpackName, StringComparison.OrdinalIgnoreCase));

                if (match is not null)
                    BrmmCoreStorage.RecordLastPlayed(ApplicationDirectory, match);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed to record LastPlayed for '{modpackName}'");
            }
        }

        /// <summary>
        /// Supplies the online mod catalog and sorts popular mods by downloads then follows.
        /// </summary>
        public void SetPopularItems(IReadOnlyList<ModCard_v>? items)
        {
            if (items is null)
            {
                _popularMods = new List<ModCard_v>();
                _hasLoadedModsOnce = false;
                ClearPopularModCards();
                return;
            }

            _hasLoadedModsOnce = true;
            _popularMods = items
                .Where(item => !item.IsModpack)
                .OrderByDescending(item => item.Downloads)
                .ThenByDescending(item => item.Follows)
                .ToList();

            if (IsVisible)
                RenderPopularMods(reset: true);
        }

        /// <summary>
        /// (Re)reads local modpacks from disk and rebuilds the list.
        /// </summary>
        public void RefreshModpackList()
        {
            try
            {
                _allModpacks = BrmmCoreStorage.GetLocalModpacks(ApplicationDirectory).ToList();
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to read local modpacks");
                _allModpacks = new List<Modpack>();
            }

            RebuildOrderedModpacks();

            if (IsVisible)
                RenderModpacks(reset: true);
        }

        private void SetModpackOrder(bool recentlyPlayed)
        {
            _sortByRecentlyPlayed = recentlyPlayed;
            ModpackOrderDropDown.Content = recentlyPlayed ? "Recently played" : "None";
            RebuildOrderedModpacks();
            RenderModpacks(reset: true);
        }

        private void RebuildOrderedModpacks()
        {
            if (_sortByRecentlyPlayed)
            {
                _orderedModpacks = _allModpacks
                    .OrderByDescending(pack => pack.LastPlayed ?? DateTime.MinValue)
                    .ThenBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
            else
            {
                _orderedModpacks = _allModpacks
                    .OrderBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }

        private void RenderModpacks(bool reset)
        {
            if (reset)
            {
                ClearModpackCards();
                _shownModpacksCount = 0;
            }

            if (_orderedModpacks.Count == 0)
            {
                EmptyModpacksText.IsVisible = true;
                MyModpacksViewer.IsVisible = false;
                ShowMoreModpacksButton.IsVisible = false;
                return;
            }

            EmptyModpacksText.IsVisible = false;
            MyModpacksViewer.IsVisible = true;
            RenderNextModpacksPage();
        }

        private void RenderNextModpacksPage()
        {
            int end = Math.Min(_shownModpacksCount + ModpacksPageSize, _orderedModpacks.Count);
            for (int i = _shownModpacksCount; i < end; i++)
                MyModpacksViewer.Children.Add(CreateModpackCard(_orderedModpacks[i]));

            _shownModpacksCount = end;

            int remaining = _orderedModpacks.Count - _shownModpacksCount;
            if (remaining > 0)
            {
                ShowMoreModpacksButton.Content = $"Show More ({remaining} remaining)";
                ShowMoreModpacksButton.IsVisible = true;
            }
            else
            {
                ShowMoreModpacksButton.IsVisible = false;
            }
        }

        private void RenderPopularMods(bool reset)
        {
            if (reset)
            {
                ClearPopularModCards();
                _shownModsCount = 0;
            }

            if (_popularMods.Count == 0)
            {
                EmptyModsText.Text = _hasLoadedModsOnce
                    ? "No mods available right now."
                    : "Loading mods...";
                EmptyModsText.IsVisible = true;
                PopularModsViewer.IsVisible = false;
                ShowMoreModsButton.IsVisible = false;
                return;
            }

            EmptyModsText.IsVisible = false;
            PopularModsViewer.IsVisible = true;
            RenderNextModsPage();
        }

        private void RenderNextModsPage()
        {
            int end = Math.Min(_shownModsCount + ModsPageSize, _popularMods.Count);
            for (int i = _shownModsCount; i < end; i++)
                PopularModsViewer.Children.Add(new ModCard { DataContext = _popularMods[i] });

            _shownModsCount = end;

            int remaining = _popularMods.Count - _shownModsCount;
            if (remaining > 0)
            {
                ShowMoreModsButton.Content = $"Show More ({remaining} remaining)";
                ShowMoreModsButton.IsVisible = true;
            }
            else
            {
                ShowMoreModsButton.IsVisible = false;
            }
        }

        private Control CreateModpackCard(Modpack pack)
        {
            string name = string.IsNullOrWhiteSpace(pack.Name) ? "Unnamed modpack" : pack.Name;
            string author = string.IsNullOrWhiteSpace(pack.Author) ? "Unknown author" : pack.Author;
            string version = string.IsNullOrWhiteSpace(pack.Version) ? "1.0" : pack.Version;
            int modCount = pack.ModList?.Count ?? 0;
            string modCountText = modCount == 1 ? "1 mod" : $"{modCount} mods";

            var modpackVm = new ModCard_v
            {
                Name = name,
                Description = pack.Description,
                Owner = new BrmmContributor { Username = author },
                IsModpack = true,
                Tags = new[] { version },
                Downloads = 0,
                Follows = 0,
            };

            var card = new ModCard { DataContext = modpackVm };
            _ = card.SetIconAsync(pack.Imge);
            _ = card.SetBannerAsync(pack.Banner);

            _playIconGeometry ??= Geometry.Parse(
                "M320-202v-560l440 280-440 280Zm66.67-280Zm0 158.67L636-482 386.67-640.67v317.34Z");
            _clockIconGeometry ??= Geometry.Parse(
                "M480-80q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Zm0-80q134 0 227-93t93-227q0-134-93-227t-227-93q-134 0-227 93t-93 227q0 134 93 227t227 93Zm132-212L440-464v-216h80v184l148 148-56 56Z");
            _modsIconGeometry ??= Geometry.Parse(
                "M480-120 120-400l66-51 294 229 294-229 66 51-360 280Zm0-160L120-560l360-280 360 280-360 280Zm0-101 229-179-229-179-229 179 229 179Z");

            card.DataStackPanel.Children.Clear();
            card.DataStackPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new PathIcon
                    {
                        Width = 17,
                        Height = 17,
                        Foreground = MutedTextBrush,
                        Data = _modsIconGeometry,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = modCountText,
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = MutedTextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            });
            card.DataStackPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new PathIcon
                    {
                        Width = 17,
                        Height = 17,
                        Foreground = MutedTextBrush,
                        Data = _clockIconGeometry,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = FormatLastPlayed(pack.LastPlayed),
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = MutedTextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            });

            card.InstallButtonText.Text = "Play";
            card.InstallIcon.Data = _playIconGeometry;

            card.InstallButton.Tag = pack;
            card.DetailsButton.Tag = pack;
            card.InstallButton.Click += OnPlayClick;
            card.DetailsButton.Click += OnLocalDetailsClick;

            return card;
        }

        private static string FormatLastPlayed(DateTime? lastPlayedUtc)
        {
            if (lastPlayedUtc is not DateTime utc)
                return "Never played";

            DateTime local = utc.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
                : utc.ToLocalTime();

            if (local.Date == DateTime.Today)
                return $"Today, {local:HH:mm}";
            if (local.Date == DateTime.Today.AddDays(-1))
                return $"Yesterday, {local:HH:mm}";

            return local.ToString("dd.MM.yyyy HH:mm");
        }

        private void ClearModpackCards()
        {
            var oldCards = new List<ModCard>(MyModpacksViewer.Children.Count);
            foreach (Control child in MyModpacksViewer.Children)
            {
                if (child is ModCard card)
                {
                    card.InstallButton.Click -= OnPlayClick;
                    card.DetailsButton.Click -= OnLocalDetailsClick;
                    card.InstallButton.Tag = null;
                    card.DetailsButton.Tag = null;
                    oldCards.Add(card);
                }
            }

            // Detach before clearing DataContext so cards don't inherit MainViewModel
            MyModpacksViewer.Children.Clear();

            foreach (ModCard card in oldCards)
                card.DataContext = null;

            _shownModpacksCount = 0;
            ShowMoreModpacksButton.IsVisible = false;
        }

        private void ClearPopularModCards()
        {
            var oldCards = new List<ModCard>(PopularModsViewer.Children.Count);
            foreach (Control child in PopularModsViewer.Children)
            {
                if (child is ModCard card)
                    oldCards.Add(card);
            }

            PopularModsViewer.Children.Clear();

            foreach (ModCard card in oldCards)
                card.DataContext = null;

            _shownModsCount = 0;
            ShowMoreModsButton.IsVisible = false;
        }

        private void OnPlayClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.Tag is Modpack pack)
                PlayRequested?.Invoke(this, pack);
        }

        private void OnLocalDetailsClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.Tag is Modpack pack)
            {
                LocalModpackDetailsRequested?.Invoke(this, pack);
                DevLog.Verbose($"Details requested for local modpack '{pack.Name}'.");
            }
        }

        private void OnOnlineCardInstallRequested(object? sender, RoutedEventArgs e)
        {
            if (GetModFromEvent(e) is { } mod)
                InstallRequested?.Invoke(this, mod);
        }

        private void OnOnlineCardDetailsRequested(object? sender, RoutedEventArgs e)
        {
            if (GetModFromEvent(e) is { } mod)
                DetailsRequested?.Invoke(this, mod);
        }

        private static ModCard_v? GetModFromEvent(RoutedEventArgs e) =>
            (e.Source as Control)?.DataContext as ModCard_v
            ?? (e.Source as Visual)?.FindAncestorOfType<ModCard>()?.DataContext as ModCard_v;
    }
}