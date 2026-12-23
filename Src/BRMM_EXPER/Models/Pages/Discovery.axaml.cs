using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BRMM_Core;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Discovery : ContentPage
    {
        private const string AllOption = "ALL";
        private const string BannerApiBaseUrl = "https://exp.brmm.ovh/api/banner";
        private const int PageSize = 24;

        private readonly DispatcherTimer _searchDebounceTimer;
        private string[] _apiTags = Array.Empty<string>();
        private string[] _apiVersions = Array.Empty<string>();
        private IReadOnlyList<ModCard_v> _allItems = Array.Empty<ModCard_v>();
        private List<ModCard_v> _filteredItems = new();
        private int _renderedCount;
        private bool _isUpdatingFilters;
        private bool _hasLoadedOnce;

        public event EventHandler<ModCard_v>? InstallRequested;
        public event EventHandler<ModCard_v>? DetailsRequested;

        public Discovery()
        {
            InitializeComponent();

            _searchDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                ApplyFilters(resetPage: true);
            };

            SearchBox.TextChanged += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                _searchDebounceTimer.Start();
            };

            SortFilterComboBox.SelectionChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters(resetPage: true);
            };

            TagFilterComboBox.SelectionChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters(resetPage: true);
            };

            VersionFilterComboBox.SelectionChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters(resetPage: true);
            };

            Modpacks.IsCheckedChanged += (_, _) =>
            {
                if (!_isUpdatingFilters)
                    ApplyFilters(resetPage: true);
            };

            LoadMoreButton.Click += (_, _) => RenderNextPage();

            ModpacksViewer.AddHandler(ModCard.InstallRequestedEvent, OnCardInstallRequested);
            ModpacksViewer.AddHandler(ModCard.DetailsRequestedEvent, OnCardDetailsRequested);

            PopulateFilterOptions();
            UpdateEmptyState();
        }

        public void SetAdditionalInfo(BrmmAdditionalInfo? info)
        {
            _apiTags = info?.Tags ?? Array.Empty<string>();
            _apiVersions = info?.Versions ?? Array.Empty<string>();
            PopulateFilterOptions();
        }

        public void SetMods(IReadOnlyList<ModCard_v>? items)
        {
            _allItems = items ?? Array.Empty<ModCard_v>();
            _hasLoadedOnce = true;

            PopulateFilterOptions();

            if (IsVisible)
                ApplyFilters(resetPage: true);
            else
                UpdateEmptyState();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty)
            {
                if (IsVisible)
                {
                    if (_hasLoadedOnce)
                        ApplyFilters(resetPage: true);
                    else
                        UpdateEmptyState();
                }
                else
                {
                    _searchDebounceTimer.Stop();
                    ClearCards();
                }
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _searchDebounceTimer.Stop();
            ClearCards();
        }

        private void PopulateFilterOptions()
        {
            string prevTag = TagFilterComboBox.SelectedItem as string ?? AllOption;
            string prevVersion = VersionFilterComboBox.SelectedItem as string ?? AllOption;

            // Merge official API tags with any extra tags found on loaded mods
            var tags = _apiTags
                .Concat(_allItems.SelectMany(item => item.Tags ?? Array.Empty<string>()))
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Preserve API version order (reversed: Latest Version, 1.11.0, 1.10.7, ..., 1.0, Legacy)
            // and append any extra versions from loaded mods
            var versions = new List<string>();
            var seenVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string v in _apiVersions.Reverse())
            {
                string trimmed = v?.Trim() ?? string.Empty;
                if (trimmed.Length > 0 && seenVersions.Add(trimmed))
                    versions.Add(trimmed);
            }

            foreach (string v in _allItems.SelectMany(item => SplitVersions(item.SupportedVersions)))
            {
                if (seenVersions.Add(v))
                    versions.Add(v);
            }

            var tagOptions = new List<string>(tags.Count + 1) { AllOption };
            tagOptions.AddRange(tags);

            var versionOptions = new List<string>(versions.Count + 1) { AllOption };
            versionOptions.AddRange(versions);

            _isUpdatingFilters = true;
            try
            {
                TagFilterComboBox.ItemsSource = tagOptions;
                int tagIndex = tagOptions.FindIndex(t => string.Equals(t, prevTag, StringComparison.OrdinalIgnoreCase));
                TagFilterComboBox.SelectedIndex = tagIndex >= 0 ? tagIndex : 0;

                VersionFilterComboBox.ItemsSource = versionOptions;
                int versionIndex = versionOptions.FindIndex(v => string.Equals(v, prevVersion, StringComparison.OrdinalIgnoreCase));
                VersionFilterComboBox.SelectedIndex = versionIndex >= 0 ? versionIndex : 0;
            }
            finally
            {
                _isUpdatingFilters = false;
            }
        }

        private void ApplyFilters(bool resetPage)
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            string selectedTag = TagFilterComboBox.SelectedItem as string ?? AllOption;
            string selectedVersion = VersionFilterComboBox.SelectedItem as string ?? AllOption;
            bool showModpacksOnly = Modpacks.IsChecked == true;
            bool filterByTag = !string.Equals(selectedTag, AllOption, StringComparison.OrdinalIgnoreCase);
            bool filterByVersion = !string.Equals(selectedVersion, AllOption, StringComparison.OrdinalIgnoreCase);

            IEnumerable<ModCard_v> filtered = _allItems.Where(item =>
            {
                if (item.IsModpack != showModpacksOnly)
                    return false;

                if (filterByTag && !(item.Tags?.Any(t =>
                        string.Equals(t?.Trim(), selectedTag, StringComparison.OrdinalIgnoreCase)) ?? false))
                    return false;

                if (filterByVersion && !SplitVersions(item.SupportedVersions).Any(v =>
                        string.Equals(v, selectedVersion, StringComparison.OrdinalIgnoreCase)))
                    return false;

                if (query.Length == 0)
                    return true;

                return ContainsIgnoreCase(item.Name, query)
                       || ContainsIgnoreCase(item.Description, query)
                       || ContainsIgnoreCase(item.Owner?.Username, query)
                       || (item.Tags?.Any(t => ContainsIgnoreCase(t, query)) ?? false);
            });

            filtered = SortFilterComboBox.SelectedIndex switch
            {
                1 => filtered.OrderByDescending(i => i.Follows).ThenByDescending(i => i.Downloads),
                2 => filtered.OrderByDescending(i => i.CreatedAt ?? DateTime.MinValue),
                3 => filtered.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => filtered.OrderByDescending(i => i.Downloads).ThenByDescending(i => i.Follows)
            };

            _filteredItems = filtered.ToList();

            string noun = showModpacksOnly
                ? (_filteredItems.Count == 1 ? "modpack" : "modpacks")
                : (_filteredItems.Count == 1 ? "mod" : "mods");

            if (resetPage)
            {
                ClearCards();
                _renderedCount = 0;
                ResultsScrollViewer.Offset = new Vector(0, 0);
            }

            if (_filteredItems.Count == 0)
            {
                ModpacksViewer.IsVisible = false;
                LoadMoreButton.IsVisible = false;
                UpdateEmptyState();
                return;
            }

            EmptyStateText.IsVisible = false;
            ModpacksViewer.IsVisible = true;
            RenderNextPage();
        }

        private void RenderNextPage()
        {
            int end = Math.Min(_renderedCount + PageSize, _filteredItems.Count);
            for (int i = _renderedCount; i < end; i++)
                ModpacksViewer.Children.Add(CreateCard(_filteredItems[i]));

            _renderedCount = end;

            int remaining = _filteredItems.Count - _renderedCount;
            if (remaining > 0)
            {
                LoadMoreButton.Content = $"Load more ({remaining} remaining)";
                LoadMoreButton.IsVisible = true;
            }
            else
            {
                LoadMoreButton.IsVisible = false;
            }
        }

        private ModCard CreateCard(ModCard_v item)
        {
            var card = new ModCard { DataContext = item };

            // ModCard skips auto-loading when IsModpack is true (for local Base64 modpacks),
            // so load online modpack images explicitly when PermamentUrl exists.
            if (item.IsModpack && !string.IsNullOrWhiteSpace(item.PermamentUrl))
            {
                string id = Uri.EscapeDataString(item.PermamentUrl);
                _ = card.SetBannerAsync($"{BannerApiBaseUrl}/{id}/banner_image.webp");
                _ = card.SetIconAsync($"{BannerApiBaseUrl}/{id}/icon_image.webp");
            }

            return card;
        }

        private void ClearCards()
        {
            var cards = new List<ModCard>(ModpacksViewer.Children.Count);
            foreach (Control child in ModpacksViewer.Children)
            {
                if (child is ModCard card)
                    cards.Add(card);
            }

            // Detach before clearing DataContext so cards don't inherit MainViewModel
            ModpacksViewer.Children.Clear();

            foreach (ModCard card in cards)
                card.DataContext = null;

            _renderedCount = 0;
            LoadMoreButton.IsVisible = false;
        }

        private void UpdateEmptyState()
        {
            if (!_hasLoadedOnce)
            {
                EmptyStateText.Text = "Loading mods...";
                EmptyStateText.IsVisible = true;
                return;
            }

            bool showModpacksOnly = Modpacks.IsChecked == true;
            if (_allItems.Count == 0)
                EmptyStateText.Text = "No mods available right now.";
            else
                EmptyStateText.Text = showModpacksOnly
                    ? "No modpacks match your search or filters."
                    : "No mods match your search or filters.";

            EmptyStateText.IsVisible = true;
        }

        private void OnCardInstallRequested(object? sender, RoutedEventArgs e)
        {
            if (GetModFromEvent(e) is { } mod)
                InstallRequested?.Invoke(this, mod);
        }

        private void OnCardDetailsRequested(object? sender, RoutedEventArgs e)
        {
            if (GetModFromEvent(e) is { } mod)
                DetailsRequested?.Invoke(this, mod);
        }

        private static ModCard_v? GetModFromEvent(RoutedEventArgs e) =>
            (e.Source as Control)?.DataContext as ModCard_v
            ?? (e.Source as Visual)?.FindAncestorOfType<ModCard>()?.DataContext as ModCard_v;

        private static IEnumerable<string> SplitVersions(string[]? supportedVersions) =>
            (supportedVersions ?? Array.Empty<string>())
                .SelectMany(v => (v ?? string.Empty).Split(new[] { ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0);

        private static bool ContainsIgnoreCase(string? source, string value) =>
            !string.IsNullOrEmpty(source) &&
            source.Contains(value, StringComparison.OrdinalIgnoreCase);
    }
}