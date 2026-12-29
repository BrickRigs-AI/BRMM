using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using BRMM_Core;
using BRMM_EXPER.Views;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Home_Old : UserControl
    {
        private const double CardWidth = 640;

        public static readonly string ApplicationDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BRMM");

        private static Geometry? _playIconGeometry;
        private static Geometry? _clockIconGeometry;
        private static Geometry? _modsIconGeometry;
        private static readonly ImmutableSolidColorBrush MutedTextBrush = new(0xFF9CA3AF);

        public event EventHandler<Modpack>? PlayRequested;
        public event EventHandler<Modpack>? DetailsRequested;

        public Home_Old()
        {
            InitializeComponent();
            CreateModpackButton.Click += OnCreateModpackClick;
            AppSettings.Changed += _ =>
            {
                if (IsVisible)
                    RefreshModpackList();
            };
            RefreshModpackList();
        }

        private void OnCreateModpackClick(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
                mainWindow.CreateModpackPage.IsVisible = true;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && IsVisible)
                RefreshModpackList();
        }

        /// <summary>
        /// Splits the catalog into mods and modpacks and sorts both by downloads then follows.
        /// </summary>
        public void SetPopularItems(IReadOnlyList<ModCard_v>? items)
        {
            if (items is null || items.Count == 0)
            {
                PopularModsViewer.ItemsSource = null;
                PopularModpacksViewer.ItemsSource = null;
                return;
            }

            var popularMods = items
                .Where(item => !item.IsModpack)
                .OrderByDescending(item => item.Downloads)
                .ThenByDescending(item => item.Follows)
                .ToList();

            var popularModpacks = items
                .Where(item => item.IsModpack)
                .OrderByDescending(item => item.Downloads)
                .ThenByDescending(item => item.Follows)
                .ToList();

            PopularModsViewer.ItemsSource = popularMods;
            PopularModpacksViewer.ItemsSource = popularModpacks;
        }

        /// <summary>
        /// (Re)reads local modpacks from disk, sorted by most recently played first, and rebuilds the list.
        /// </summary>
        public void RefreshModpackList()
        {
            IReadOnlyList<Modpack> modpacks;
            try
            {
                modpacks = BrmmCoreStorage.GetLocalModpacks(ApplicationDirectory)
                    .OrderByDescending(pack => pack.LastPlayed ?? DateTime.MinValue)
                    .ThenBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to read local modpacks");
                modpacks = Array.Empty<Modpack>();
            }

            var oldCards = new List<ModCard>(MyModpacksViewer.Children.Count);
            foreach (Control child in MyModpacksViewer.Children)
            {
                if (child is ModCard card)
                {
                    card.InstallButton.Click -= OnPlayClick;
                    card.DetailsButton.Click -= OnDetailsClick;
                    card.InstallButton.Tag = null;
                    card.DetailsButton.Tag = null;
                    oldCards.Add(card);
                }
            }

            // Detach before clearing DataContext so cards don't inherit MainViewModel
            MyModpacksViewer.Children.Clear();

            foreach (ModCard card in oldCards)
                card.DataContext = null;

            foreach (Modpack pack in modpacks)
                MyModpacksViewer.Children.Add(CreateModpackCard(pack));

            bool hasModpacks = modpacks.Count > 0;
            MyModpacksScrollViewer.IsVisible = hasModpacks;
            EmptyModpacksPanel.IsVisible = !hasModpacks;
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

            var card = new ModCard { DataContext = modpackVm, Width = CardWidth };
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
            card.DetailsButton.Click += OnDetailsClick;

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

        private void OnPlayClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.Tag is Modpack pack)
                LoadModpack(pack);
        }

        private void OnDetailsClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.Tag is Modpack pack)
            {
                if (DetailsRequested is not null)
                    DetailsRequested.Invoke(this, pack);
                else if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
                    mainWindow.OpenModpackEditor(pack);

                DevLog.Verbose($"Details requested for local modpack '{pack.Name}' from {ApplicationDirectory}.");
            }
        }

        private void LoadModpack(Modpack pack)
        {
            DevLog.Info($"Load requested for local modpack '{pack.Name}' from {ApplicationDirectory}.");
            PlayRequested?.Invoke(this, pack);
        }
    }
}