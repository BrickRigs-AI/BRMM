using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using BRMM_Core;
using BRMM_EXPER.Views;

namespace BRMM_EXPER.Models.Pages
{
    /// <summary>
    /// My Modpacks page listing modpacks stored locally on this device.
    /// </summary>
    public partial class MyModpacks : UserControl
    {
        private const string AllVersionsOption = "ALL";

        /// <summary>
        /// Base directory where BRMM stores its data (modpacks live in "Modpacks").
        /// </summary>
        public static readonly string ApplicationDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BRMM");

        private static Geometry? _playIconGeometry;
        private static Geometry? _clockIconGeometry;
        private static Geometry? _modsIconGeometry;

        private static readonly ImmutableSolidColorBrush MutedTextBrush = new(0xFF9CA3AF);
        private static readonly ImmutableSolidColorBrush ErrorBannerBg = new(0xFF2B1416);
        private static readonly ImmutableSolidColorBrush ErrorBannerBorder = new(0xFFEF4444);
        private static readonly ImmutableSolidColorBrush SuccessBannerBg = new(0xFF14291E);
        private static readonly ImmutableSolidColorBrush SuccessBannerBorder = new(0xFF22C55E);

        private IReadOnlyList<Modpack> _allModpacks = Array.Empty<Modpack>();
        private bool _isUpdatingFilters;

        public event EventHandler<Modpack>? PlayRequested;
        public event EventHandler<Modpack>? DetailsRequested;
        public event EventHandler<Modpack>? ModpackImported;

        public MyModpacks()
        {
            InitializeComponent();

            SearchBox.TextChanged += (_, _) => ApplyFilters();
            SortComboBox.SelectionChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters();
            };
            VersionFilterComboBox.SelectionChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters();
            };
            ImportModpackButton.Click += async (_, _) => await ImportModpackAsync();
            DismissStatusButton.Click += (_, _) => HideStatus();

            RefreshModpackList();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ClearModpackCards();
        }

        /// <summary>
        /// (Re)reads local modpacks from disk, updates version filter options, and rebuilds the list.
        /// </summary>
        public void RefreshModpackList()
        {
            try
            {
                _allModpacks = BrmmCoreStorage.GetLocalModpacks(ApplicationDirectory);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to read local modpacks");
                _allModpacks = Array.Empty<Modpack>();
                ShowStatus($"Failed to read local modpacks: {ex.Message}", isError: true);
            }

            UpdateVersionFilterOptions();
            ApplyFilters();
        }

        private void UpdateVersionFilterOptions()
        {
            string previousSelection = VersionFilterComboBox.SelectedItem as string ?? AllVersionsOption;

            var versions = _allModpacks
                .Select(p => p.Version?.Trim())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var options = new List<string>(versions.Count + 1) { AllVersionsOption };
            options.AddRange(versions);

            _isUpdatingFilters = true;
            try
            {
                VersionFilterComboBox.ItemsSource = options;
                int restoreIndex = options.FindIndex(o =>
                    string.Equals(o, previousSelection, StringComparison.OrdinalIgnoreCase));
                VersionFilterComboBox.SelectedIndex = restoreIndex >= 0 ? restoreIndex : 0;
            }
            finally
            {
                _isUpdatingFilters = false;
            }
        }

        private void ApplyFilters()
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            string selectedVersion = VersionFilterComboBox.SelectedItem as string ?? AllVersionsOption;
            bool filterByVersion = !string.Equals(selectedVersion, AllVersionsOption, StringComparison.OrdinalIgnoreCase);
            bool sortByRecentlyPlayed = SortComboBox.SelectedIndex == 1;

            IEnumerable<Modpack> queryable = _allModpacks.Where(pack =>
            {
                if (filterByVersion &&
                    !string.Equals(pack.Version?.Trim(), selectedVersion, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (query.Length == 0)
                    return true;

                return ContainsIgnoreCase(pack.Name, query)
                       || ContainsIgnoreCase(pack.Description, query)
                       || ContainsIgnoreCase(pack.Author, query);
            });

            List<Modpack> filtered = sortByRecentlyPlayed
                ? queryable
                    .OrderByDescending(pack => pack.LastPlayed ?? DateTime.MinValue)
                    .ThenBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList()
                : queryable
                    .OrderBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

            ClearModpackCards();

            foreach (Modpack pack in filtered)
                ModpacksViewer.Children.Add(CreateModpackCard(pack));

            if (filtered.Count == 0)
            {
                EmptyStateText.Text = _allModpacks.Count == 0
                    ? "No modpacks found yet. Create or import one to get started."
                    : "No modpacks match your search or version filter.";
                EmptyStateText.IsVisible = true;
                ModpacksViewer.IsVisible = false;
            }
            else
            {
                EmptyStateText.IsVisible = false;
                ModpacksViewer.IsVisible = true;
            }
        }

        private void ClearModpackCards()
        {
            var cards = new List<ModCard>(ModpacksViewer.Children.Count);
            foreach (Control child in ModpacksViewer.Children)
            {
                if (child is ModCard card)
                {
                    card.InstallButton.Click -= OnPlayClick;
                    card.DetailsButton.Click -= OnDetailsClick;
                    card.InstallButton.Tag = null;
                    card.DetailsButton.Tag = null;
                    cards.Add(card);
                }
            }

            // Detach before clearing DataContext so cards don't inherit MainViewModel
            ModpacksViewer.Children.Clear();

            foreach (ModCard card in cards)
                card.DataContext = null;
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

        private async Task ImportModpackAsync()
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } storageProvider)
            {
                ShowStatus("File picker is not available on this platform.", isError: true);
                return;
            }

            IReadOnlyList<IStorageFile> files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Modpack",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("BRMM Modpack (*.brmp, *.brm)")
                    {
                        Patterns = new[] { "*.brmp", "*.brm" }
                    },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count == 0)
                return;

            string? sourcePath = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                ShowStatus("Could not access the selected file path.", isError: true);
                return;
            }

            ImportModpackButton.IsEnabled = false;
            try
            {
                Modpack imported = await Task.Run(() =>
                    BrmmCoreStorage.ImportModpack(ApplicationDirectory, sourcePath));

                string displayName = string.IsNullOrWhiteSpace(imported.Name)
                    ? Path.GetFileNameWithoutExtension(sourcePath)
                    : imported.Name;

                RefreshModpackList();
                ShowStatus($"Imported modpack '{displayName}'.", isError: false);
                ModpackImported?.Invoke(this, imported);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to import modpack");
                ShowStatus($"Failed to import modpack: {ex.Message}", isError: true);
            }
            finally
            {
                ImportModpackButton.IsEnabled = true;
            }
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
            PlayRequested?.Invoke(this, pack);
            DevLog.Info($"Load requested for local modpack '{pack.Name}' from {ApplicationDirectory}.");
        }

        private void ShowStatus(string message, bool isError)
        {
            StatusText.Text = message;
            StatusBanner.Background = isError ? ErrorBannerBg : SuccessBannerBg;
            StatusBanner.BorderBrush = isError ? ErrorBannerBorder : SuccessBannerBorder;
            StatusBanner.IsVisible = true;
        }

        private void HideStatus()
        {
            StatusText.Text = string.Empty;
            StatusBanner.IsVisible = false;
        }

        private static bool ContainsIgnoreCase(string? source, string value) =>
            !string.IsNullOrEmpty(source) &&
            source.Contains(value, StringComparison.OrdinalIgnoreCase);
    }
}