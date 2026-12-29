using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using BRMM_Core;
using BRMM_EXPER.Functions;
using BRMM_EXPER.Views;
using CoreModpack = BRMM_Core.Modpack;

namespace BRMM_EXPER.Models.Pages
{
    public partial class Modpack_page : ContentPage
    {
        private const string BannerApiBaseUrl = "https://exp.brmm.ovh/api/banner";
        private const string CustomVersionOption = "Custom...";
        private const int MaxImageBytes = 5 * 1024 * 1024;
        private const int IconDecodeWidth = 192;
        private const int RowIconDecodeWidth = 96;
        private const int BannerDecodeWidth = 1000;
        private const int MaxRowIconCache = 48;

        private static readonly string DiskImageCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BRMM", "Cache", "Images");

        private static readonly HttpClient SharedIconHttp = new() { Timeout = TimeSpan.FromSeconds(12) };
        private static readonly SemaphoreSlim IconFetchLimiter = new(4, 4);

        private static readonly ImmutableSolidColorBrush SuccessBannerBg = new(0xFF14291E);
        private static readonly ImmutableSolidColorBrush SuccessBannerBorder = new(0xFFF5961A);
        private static readonly ImmutableSolidColorBrush ErrorBannerBg = new(0xFF2B1418);
        private static readonly ImmutableSolidColorBrush ErrorBannerBorder = new(0xFFEF4444);

        private static readonly ImmutableSolidColorBrush ActiveTabBg = new(0xFF1B1B22);
        private static readonly ImmutableSolidColorBrush ActiveTabBorder = new(0xFFF5961A);
        private static readonly ImmutableSolidColorBrush ActiveTabFg = new(0xFFFFFFFF);
        private static readonly ImmutableSolidColorBrush InactiveTabBg = new(0x00000000);
        private static readonly ImmutableSolidColorBrush InactiveTabBorder = new(0x00000000);
        private static readonly ImmutableSolidColorBrush InactiveTabFg = new(0xFF9CA3AF);

        private readonly BatchObservableCollection<ModpackModRow> _visibleModRows = new();
        private readonly BatchObservableCollection<OnlineModPickRow> _visibleCatalogRows = new();
        private readonly List<ModpackModRow> _modRowScratch = new();
        private readonly List<OnlineModPickRow> _catalogScratch = new();

        private readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Bitmap)>> _rowIconCache = new();
        private readonly LinkedList<(string Key, Bitmap Bitmap)> _rowIconLru = new();

        private CoreModpack? _modpack;
        private string? _savedModpackName;
        private Dictionary<string, ModCard_v> _catalogById = new(StringComparer.OrdinalIgnoreCase);
        private List<ModCard_v> _catalogMods = new();
        private List<string> _gameVersions = new();
        private bool _versionsFetchStarted;
        private bool _isPopulatingVersions;
        private bool _isVersionEdited;
        private bool _confirmingDelete;
        private bool _suppressVersionSelectionChanged;

        // Pending DLL confirmation state
        private enum PendingDllActionType { None, EnableLoaderOnly, AddLocalFiles, AddCatalogMod, EnableExistingRow }
        private PendingDllActionType _pendingDllAction;
        private List<string>? _pendingLocalDllPaths;
        private OnlineModPickRow? _pendingCatalogDllRow;
        private ModpackModRow? _pendingEnableRow;

        public event EventHandler? BackRequested;
        public event EventHandler<CoreModpack>? PlayRequested;
        public event EventHandler<CoreModpack>? ModpackUpdated;
        public event EventHandler<string>? ModpackDeleted;

        public Modpack_page()
        {
            InitializeComponent();

            ModsListBox.ItemsSource = _visibleModRows;
            CatalogModsListBox.ItemsSource = _visibleCatalogRows;

            ModsTabButton.Click += (_, _) => SelectTab(showMods: true);
            DetailsTabButton.Click += (_, _) => SelectTab(showMods: false);

            BackButton.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
            DismissStatusButton.Click += (_, _) => StatusBanner.IsVisible = false;

            PlayButton.Click += (_, _) =>
            {
                if (_modpack is not null)
                    PlayRequested?.Invoke(this, _modpack);
            };

            SaveChangesButton.Click += (_, _) => SaveDetails();
            DeleteButton.Click += (_, _) => HandleDeleteClick();
            ExportButton.Click += async (_, _) => await ExportModpackAsync();

            VersionComboBox.SelectionChanged += OnVersionComboSelectionChanged;
            CustomVersionTextBox.TextChanged += (_, _) =>
            {
                if (!_isPopulatingVersions)
                    _isVersionEdited = true;
            };

            ChangeBannerButton.Click += async (_, _) => await PickBannerAsync();
            DetailsChangeBannerButton.Click += async (_, _) => await PickBannerAsync();
            ClearBannerButton.Click += (_, _) => ClearBanner();
            DetailsClearBannerButton.Click += (_, _) => ClearBanner();

            ChangeIconButton.Click += async (_, _) => await PickIconAsync();
            SidebarEditIconButton.Click += async (_, _) => await PickIconAsync();
            ClearIconButton.Click += (_, _) => ClearIcon();

            DllLoaderDetailsSwitch.Click += (_, _) => OnDllLoaderToggleRequested();
            DllConfirmCancelButton.Click += (_, _) => CancelDllConfirmation();
            DllConfirmAcceptButton.Click += (_, _) => AcceptDllConfirmation();

            ModSearchBox.TextChanged += (_, _) => RefreshModsList();
            EnableAllButton.Click += (_, _) => SetAllModsEnabled(true);
            DisableAllButton.Click += (_, _) => SetAllModsEnabled(false);

            AddLocalModButton.Click += async (_, _) => await AddLocalModsAsync();
            OpenAddOnlineModButton.Click += (_, _) => OpenCatalogOverlay();
            CloseAddModOverlayButton.Click += (_, _) => AddOnlineModOverlay.IsVisible = false;
            CatalogSearchBox.TextChanged += (_, _) => RefreshCatalogOverlay();

            SelectTab(showMods: true);
            UpdateDllLoaderVisuals();
        }

        private void SelectTab(bool showMods)
        {
            ModsTabPanel.IsVisible = showMods;
            DetailsTabPanel.IsVisible = !showMods;

            ModsTabButton.Background = showMods ? ActiveTabBg : InactiveTabBg;
            ModsTabButton.BorderBrush = showMods ? ActiveTabBorder : InactiveTabBorder;
            ModsTabButton.Foreground = showMods ? ActiveTabFg : InactiveTabFg;

            DetailsTabButton.Background = !showMods ? ActiveTabBg : InactiveTabBg;
            DetailsTabButton.BorderBrush = !showMods ? ActiveTabBorder : InactiveTabBorder;
            DetailsTabButton.Foreground = !showMods ? ActiveTabFg : InactiveTabFg;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty)
            {
                if (!IsVisible)
                {
                    AddOnlineModOverlay.IsVisible = false;
                    CancelDllConfirmation();
                    ResetDeleteConfirmation();
                    DisposePreviewImages();
                    ClearRowIconCache();
                }
                else if (_modpack is not null)
                {
                    LoadArtwork();
                }
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            DisposePreviewImages();
            ClearRowIconCache();
        }

        /// <summary>Supplies the online mod catalog so mod names, descriptions, tags, versions, and icons resolve.</summary>
        public void SetAvailableMods(IReadOnlyList<ModCard_v>? globalMods)
        {
            _catalogMods = globalMods is null
                ? new List<ModCard_v>()
                : globalMods.Where(m => !m.IsModpack && !string.IsNullOrWhiteSpace(m.Identifier))
                            .OrderByDescending(m => m.Downloads)
                            .ToList();

            _catalogById = _catalogMods
                .GroupBy(m => m.Identifier!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

            if (_modpack is not null)
                RefreshModsList();
        }

        /// <summary>Supplies supported game versions for the modpack version picker.</summary>
        public void SetGameVersions(IEnumerable<string>? versions)
        {
            _gameVersions = (versions ?? Array.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (_modpack is not null)
            {
                string targetVersion = _isVersionEdited
                    ? ResolveEditedVersion()
                    : (_modpack.Version ?? string.Empty);
                PopulateVersionSelector(targetVersion);
            }
        }

        /// <summary>Opens this page for a specific local modpack.</summary>
        public void LoadModpack(CoreModpack pack)
        {
            _modpack = pack;
            _savedModpackName = pack.Name;
            _modpack.ModList ??= new List<ModpackMod>();

            StatusBanner.IsVisible = false;
            AddOnlineModOverlay.IsVisible = false;
            CancelDllConfirmation();
            ResetDeleteConfirmation();
            SelectTab(showMods: true);

            _isVersionEdited = false;
            NameTextBox.Text = pack.Name ?? string.Empty;
            DescriptionTextBox.Text = pack.Description ?? string.Empty;
            PopulateVersionSelector(pack.Version);

            if (_gameVersions.Count == 0 && !_versionsFetchStarted)
                _ = EnsureGameVersionsLoadedAsync();

            UpdateHeaderTexts();
            UpdateDllLoaderVisuals();
            LoadArtwork();
            RefreshModsList();
        }

        private async Task EnsureGameVersionsLoadedAsync()
        {
            _versionsFetchStarted = true;
            try
            {
                using var coreClient = new BrmmCoreClient(SharedIconHttp);
                BrmmAdditionalInfo info = await coreClient.GetAdditionalInfoModelAsync();
                if (info.Versions is { Length: > 0 })
                {
                    await Dispatcher.UIThread.InvokeAsync(() => SetGameVersions(info.Versions));
                }
            }
            catch
            {
                // Offline / unreachable; custom version input remains available
            }
        }

        private void PopulateVersionSelector(string? currentVersion)
        {
            _isPopulatingVersions = true;
            try
            {
                var options = new List<string>(_gameVersions);
                if (!options.Contains(CustomVersionOption, StringComparer.OrdinalIgnoreCase))
                    options.Add(CustomVersionOption);

                VersionComboBox.ItemsSource = options;

                string trimmed = currentVersion?.Trim() ?? string.Empty;
                int matchIndex = string.IsNullOrEmpty(trimmed)
                    ? -1
                    : options.FindIndex(v => !string.Equals(v, CustomVersionOption, StringComparison.OrdinalIgnoreCase) &&
                                             string.Equals(v, trimmed, StringComparison.OrdinalIgnoreCase));

                if (matchIndex >= 0)
                {
                    VersionComboBox.SelectedIndex = matchIndex;
                    CustomVersionTextBox.IsVisible = false;
                    CustomVersionTextBox.Text = string.Empty;
                }
                else
                {
                    VersionComboBox.SelectedIndex = options.Count - 1; // Custom...
                    CustomVersionTextBox.IsVisible = true;
                    CustomVersionTextBox.Text = trimmed;
                }
            }
            finally
            {
                _isPopulatingVersions = false;
            }
        }

        private void OnVersionComboSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isPopulatingVersions)
                return;

            _isVersionEdited = true;

            bool isCustom = VersionComboBox.SelectedItem is string selected &&
                            string.Equals(selected, CustomVersionOption, StringComparison.OrdinalIgnoreCase);

            CustomVersionTextBox.IsVisible = isCustom;
            if (isCustom)
                CustomVersionTextBox.Focus();
        }

        private string ResolveEditedVersion()
        {
            if (VersionComboBox.SelectedItem is string selected &&
                !string.Equals(selected, CustomVersionOption, StringComparison.OrdinalIgnoreCase))
            {
                return selected.Trim();
            }

            return CustomVersionTextBox.Text?.Trim() ?? string.Empty;
        }

        private void UpdateHeaderTexts()
        {
            if (_modpack is null) return;

            string name = string.IsNullOrWhiteSpace(_modpack.Name) ? "Unnamed Modpack" : _modpack.Name;
            HeaderTitleText.Text = name;
            HeaderAuthorText.Text = string.IsNullOrWhiteSpace(_modpack.Author) ? "by Unknown" : $"by {_modpack.Author}";

            string version = _modpack.Version?.Trim() ?? string.Empty;
            bool hasVersion = version.Length > 0;
            HeaderVersionText.Text = hasVersion ? $"Version: {version}" : string.Empty;
            HeaderVersionText.IsVisible = hasVersion;
            HeaderVersionDot.IsVisible = hasVersion;

            HeaderLastPlayedText.Text = $"Last played: {FormatLastPlayed(_modpack.LastPlayed)}";
            IconFallbackText.Text = GetInitials(name);
        }

        // ---- DLL Modloader Toggle & Confirmation Popup ----

        private static bool IsDllLoaderEnabled(CoreModpack? pack)
        {
            if (pack is null || string.IsNullOrWhiteSpace(pack.ModLoader))
                return false;

            string val = pack.ModLoader.Trim();
            return !val.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                   !val.Equals("Off", StringComparison.OrdinalIgnoreCase) &&
                   !val.Equals("False", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsDllMod(string modId)
        {
            string modsDir = Path.Combine(MainWindow.ApplicationDirectory, "Mods");
            if (File.Exists(Path.Combine(modsDir, modId + ".dll")))
                return true;

            if (_catalogById.TryGetValue(modId, out ModCard_v? catalogMod))
                return IsCatalogModDll(catalogMod);

            return false;
        }

        private static bool IsCatalogModDll(ModCard_v mod)
        {
            if (!string.IsNullOrWhiteSpace(mod.Identifier))
            {
                string cachedDll = Path.Combine(MainWindow.ApplicationDirectory, "Mods", mod.Identifier + ".dll");
                if (File.Exists(cachedDll))
                    return true;
            }

            if (mod.Tags is { Length: > 0 })
            {
                foreach (string tag in mod.Tags)
                {
                    if (tag.Contains("dll", StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("brickworks", StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("brickrust", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        private void UpdateDllLoaderVisuals()
        {
            bool enabled = IsDllLoaderEnabled(_modpack);
            DllLoaderDetailsSwitch.IsChecked = enabled;
        }

        private void OnDllLoaderToggleRequested()
        {
            if (_modpack is null) return;

            bool currentlyEnabled = IsDllLoaderEnabled(_modpack);
            if (!currentlyEnabled)
            {
                DllLoaderDetailsSwitch.IsChecked = false;
                PromptEnableDllMods(
                    PendingDllActionType.EnableLoaderOnly,
                    "Are you sure that you want to enable .dll mods for this modpack? Native .dll mods run executable code directly inside Brick Rigs only enable mods from authors you trust.");
            }
            else
            {
                SetDllLoaderEnabled(false);
            }
        }

        private void SetDllLoaderEnabled(bool enabled)
        {
            if (_modpack is null) return;

            _modpack.ModLoader = enabled ? "Brickworks" : "None";
            int disabledDllCount = 0;

            if (!enabled)
            {
                for (int i = 0; i < _modpack.ModList.Count; i++)
                {
                    ModpackMod item = _modpack.ModList[i];
                    if (item.Enable && IsDllMod(item.Modid))
                    {
                        item.Enable = false;
                        disabledDllCount++;
                    }
                }
            }

            try
            {
                BrmmCoreStorage.SaveModpack(MainWindow.ApplicationDirectory, _modpack);
                UpdateDllLoaderVisuals();
                RefreshModsList();
                ModpackUpdated?.Invoke(this, _modpack);

                if (enabled)
                {
                    DevLog.Info($"Enabled DLL modloader (Brickworks) for '{_modpack.Name}'.");
                    ShowStatus("DLL Modloader enabled (Brickworks).", isError: false);
                }
                else
                {
                    string extra = disabledDllCount > 0 ? $" Disabled {disabledDllCount} .dll mod(s)." : string.Empty;
                    DevLog.Info($"Disabled DLL modloader for '{_modpack.Name}'.{extra}");
                    ShowStatus($"DLL Modloader turned OFF.{extra}", isError: false);
                }
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed updating DLL modloader state for '{_modpack.Name}'");
                ShowStatus($"Failed to update modloader: {ex.Message}", isError: true);
                UpdateDllLoaderVisuals();
            }
        }

        private void PromptEnableDllMods(PendingDllActionType action, string message)
        {
            _pendingDllAction = action;
            DllConfirmMessageText.Text = message;
            DllConfirmOverlay.IsVisible = true;
        }

        private void CancelDllConfirmation()
        {
            DllConfirmOverlay.IsVisible = false;
            _pendingDllAction = PendingDllActionType.None;
            _pendingLocalDllPaths = null;
            _pendingCatalogDllRow = null;
            _pendingEnableRow = null;
            UpdateDllLoaderVisuals();
        }

        private void AcceptDllConfirmation()
        {
            if (_modpack is null)
            {
                CancelDllConfirmation();
                return;
            }

            PendingDllActionType action = _pendingDllAction;
            List<string>? localPaths = _pendingLocalDllPaths;
            OnlineModPickRow? catalogRow = _pendingCatalogDllRow;
            ModpackModRow? enableRow = _pendingEnableRow;

            DllConfirmOverlay.IsVisible = false;
            _pendingDllAction = PendingDllActionType.None;
            _pendingLocalDllPaths = null;
            _pendingCatalogDllRow = null;
            _pendingEnableRow = null;

            SetDllLoaderEnabled(true);

            switch (action)
            {
                case PendingDllActionType.AddLocalFiles when localPaths is not null:
                    AddLocalModPaths(localPaths);
                    break;

                case PendingDllActionType.AddCatalogMod when catalogRow is not null:
                    ExecuteAddCatalogMod(catalogRow);
                    break;

                case PendingDllActionType.EnableExistingRow when enableRow is not null:
                    ToggleModRow(enableRow, newValue: true);
                    break;
            }
        }

        private void LoadArtwork()
        {
            if (_modpack is null) return;

            Bitmap? oldBanner = BannerImage.Source as Bitmap;
            Bitmap? newBanner = DecodeStoredImage(_modpack.Banner, BannerDecodeWidth);
            BannerImage.Source = newBanner;
            BannerImage.IsVisible = newBanner is not null;
            ScheduleDispose(oldBanner);

            Bitmap? oldIcon = IconImage.Source as Bitmap;
            Bitmap? newIcon = DecodeStoredImage(_modpack.Imge, IconDecodeWidth);
            IconImage.Source = newIcon;
            IconImage.IsVisible = newIcon is not null;
            IconFallbackText.IsVisible = newIcon is null;
            ScheduleDispose(oldIcon);
        }

        private void DisposePreviewImages()
        {
            Bitmap? oldBanner = BannerImage.Source as Bitmap;
            BannerImage.Source = null;
            BannerImage.IsVisible = false;
            ScheduleDispose(oldBanner);

            Bitmap? oldIcon = IconImage.Source as Bitmap;
            IconImage.Source = null;
            IconImage.IsVisible = false;
            IconFallbackText.IsVisible = true;
            ScheduleDispose(oldIcon);
        }

        // ---- Virtualized Row Icons (Disk Cache + Bounded 48-icon LRU) ----

        private async void OnModIconHostDataContextChanged(object? sender, EventArgs e)
        {
            if (sender is not Panel host || host.Children.Count < 2)
                return;

            if (host.Children[0] is not TextBlock fallback || host.Children[1] is not Image img)
                return;

            img.Source = null;
            img.IsVisible = false;
            fallback.IsVisible = true;

            if (host.DataContext is not IModIconRow row || string.IsNullOrWhiteSpace(row.IconUrl))
                return;

            string url = row.IconUrl;
            if (TryGetRowIcon(url, out Bitmap? cached))
            {
                img.Source = cached;
                img.IsVisible = true;
                fallback.IsVisible = false;
                return;
            }

            Bitmap? loaded = await LoadRowIconAsync(url);
            if (loaded is null)
                return;

            if (!IsVisible || !ReferenceEquals(host.DataContext, row))
                return;

            Bitmap stored = PutRowIcon(url, loaded);
            img.Source = stored;
            img.IsVisible = true;
            fallback.IsVisible = false;
        }

        private bool TryGetRowIcon(string url, out Bitmap? bitmap)
        {
            if (_rowIconCache.TryGetValue(url, out var node))
            {
                _rowIconLru.Remove(node);
                _rowIconLru.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }

            bitmap = null;
            return false;
        }

        private Bitmap PutRowIcon(string url, Bitmap bitmap)
        {
            if (_rowIconCache.TryGetValue(url, out var existing))
            {
                if (!ReferenceEquals(existing.Value.Bitmap, bitmap))
                    ScheduleDispose(bitmap);
                _rowIconLru.Remove(existing);
                _rowIconLru.AddFirst(existing);
                return existing.Value.Bitmap;
            }

            while (_rowIconLru.Count >= MaxRowIconCache && _rowIconLru.Last is { } oldest)
            {
                _rowIconCache.Remove(oldest.Value.Key);
                _rowIconLru.RemoveLast();
                ScheduleDispose(oldest.Value.Bitmap);
            }

            var node = _rowIconLru.AddFirst((url, bitmap));
            _rowIconCache[url] = node;
            return bitmap;
        }

        private void ClearRowIconCache()
        {
            foreach (var entry in _rowIconLru)
                ScheduleDispose(entry.Bitmap);

            _rowIconLru.Clear();
            _rowIconCache.Clear();
        }

        private static async Task<Bitmap?> LoadRowIconAsync(string url)
        {
            string diskPath = Path.Combine(
                DiskImageCacheDir,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".img");

            if (File.Exists(diskPath))
            {
                Bitmap? fromDisk = await Task.Run(() => DecodeImageFileSafe(diskPath, RowIconDecodeWidth));
                if (fromDisk is not null)
                    return fromDisk;
            }

            await IconFetchLimiter.WaitAsync();
            try
            {
                using var response = await SharedIconHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                    return null;

                byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                if (!IsSupportedImage(bytes))
                    return null;

                try
                {
                    Directory.CreateDirectory(DiskImageCacheDir);
                    await File.WriteAllBytesAsync(diskPath, bytes);
                }
                catch
                {
                    // Ignore disk write failure
                }

                return await Task.Run(() => DecodePreview(bytes, RowIconDecodeWidth));
            }
            catch
            {
                return null;
            }
            finally
            {
                IconFetchLimiter.Release();
            }
        }

        private static Bitmap? DecodeImageFileSafe(string path, int decodeWidth)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return DecodeStream(fs, decodeWidth);
            }
            catch
            {
                return null;
            }
        }

        // ---- Details & Artwork Editing ----

        private void SaveDetails()
        {
            if (_modpack is null) return;

            string? newName = NameTextBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(newName))
            {
                ShowStatus("Modpack name cannot be empty.", isError: true);
                return;
            }

            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.Contains('/') || newName.Contains('\\'))
            {
                ShowStatus("Modpack name contains invalid filename characters.", isError: true);
                return;
            }

            bool renamed = !string.IsNullOrWhiteSpace(_savedModpackName) &&
                           !string.Equals(_savedModpackName, newName, StringComparison.OrdinalIgnoreCase);

            if (renamed)
            {
                string targetFile = Path.Combine(MainWindow.ApplicationDirectory, "Modpacks", newName + ".brm");
                if (File.Exists(targetFile))
                {
                    ShowStatus($"A modpack named '{newName}' already exists.", isError: true);
                    return;
                }
            }

            try
            {
                string? oldName = _savedModpackName;
                string newVersion = ResolveEditedVersion();

                _modpack.Name = newName;
                _modpack.Version = newVersion;
                _modpack.Description = DescriptionTextBox.Text?.Trim() ?? string.Empty;

                BrmmCoreStorage.SaveModpack(MainWindow.ApplicationDirectory, _modpack);

                if (renamed && !string.IsNullOrWhiteSpace(oldName))
                {
                    try { BrmmCoreStorage.DeleteModpack(MainWindow.ApplicationDirectory, oldName); }
                    catch (FileNotFoundException) { }
                }

                _savedModpackName = newName;
                _isVersionEdited = false;
                UpdateHeaderTexts();
                ModpackUpdated?.Invoke(this, _modpack);

                DevLog.Success($"Saved changes for modpack '{newName}' (Version='{newVersion}').");
                ShowStatus("Saved modpack changes.", isError: false);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed to save modpack '{newName}'");
                ShowStatus($"Failed to save: {ex.Message}", isError: true);
            }
        }

        private async Task PickBannerAsync()
        {
            if (_modpack is null) return;
            var picked = await PickImageAsync("Select Modpack Banner", BannerDecodeWidth);
            if (picked is null) return;

            _modpack.Banner = picked.Value.Base64;
            Bitmap? old = BannerImage.Source as Bitmap;
            BannerImage.Source = picked.Value.Preview;
            BannerImage.IsVisible = true;
            ScheduleDispose(old);

            PersistQuietly("Banner updated.");
        }

        private void ClearBanner()
        {
            if (_modpack is null) return;
            _modpack.Banner = string.Empty;

            Bitmap? old = BannerImage.Source as Bitmap;
            BannerImage.Source = null;
            BannerImage.IsVisible = false;
            ScheduleDispose(old);

            PersistQuietly("Banner removed.");
        }

        private async Task PickIconAsync()
        {
            if (_modpack is null) return;
            var picked = await PickImageAsync("Select Modpack Icon", IconDecodeWidth);
            if (picked is null) return;

            _modpack.Imge = picked.Value.Base64;
            Bitmap? old = IconImage.Source as Bitmap;
            IconImage.Source = picked.Value.Preview;
            IconImage.IsVisible = true;
            IconFallbackText.IsVisible = false;
            ScheduleDispose(old);

            PersistQuietly("Icon updated.");
        }

        private void ClearIcon()
        {
            if (_modpack is null) return;
            _modpack.Imge = string.Empty;

            Bitmap? old = IconImage.Source as Bitmap;
            IconImage.Source = null;
            IconImage.IsVisible = false;
            IconFallbackText.IsVisible = true;
            ScheduleDispose(old);

            PersistQuietly("Icon removed.");
        }

        private void PersistQuietly(string statusMessage)
        {
            if (_modpack is null) return;
            try
            {
                BrmmCoreStorage.SaveModpack(MainWindow.ApplicationDirectory, _modpack);
                ModpackUpdated?.Invoke(this, _modpack);
                ShowStatus(statusMessage, isError: false);
                DevLog.Info($"Updated modpack '{_modpack.Name}': {statusMessage}");
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed saving modpack '{_modpack.Name}'");
                ShowStatus($"Save failed: {ex.Message}", isError: true);
            }
        }

        private async Task<(string Base64, Bitmap Preview)?> PickImageAsync(string title, int decodeWidth)
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } provider)
                return null;

            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
            });

            if (files.Count == 0)
                return null;

            try
            {
                await using Stream stream = await files[0].OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);

                byte[] bytes = ms.ToArray();
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                {
                    ShowStatus("Image must be non-empty and under 5 MB.", isError: true);
                    return null;
                }

                if (!IsSupportedImage(bytes))
                {
                    ShowStatus("Unsupported image format. Use PNG, JPEG, WebP, BMP, or GIF.", isError: true);
                    return null;
                }

                Bitmap? preview = await Task.Run(() => DecodePreview(bytes, decodeWidth));
                if (preview is null)
                {
                    ShowStatus("Could not decode the selected image.", isError: true);
                    return null;
                }

                string mime = GetMimeType(files[0].Name);
                string base64 = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                return (base64, preview);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed to pick modpack image");
                ShowStatus($"Failed to load image: {ex.Message}", isError: true);
                return null;
            }
        }

        // ---- Mods Management (Local, Online, Versions, Enable/Disable, Remove) ----

        private static string? ResolveCurrentUserId()
        {
            try
            {
                return new ConfigManager().ReloadConfig()?.User?.Id;
            }
            catch
            {
                return null;
            }
        }

        private static bool CanAccessPrivateVersion(ModCard_v mod, string? currentUserId)
        {
            if (string.IsNullOrWhiteSpace(currentUserId))
                return false;

            string userId = currentUserId.Trim();

            if (!string.IsNullOrWhiteSpace(mod.Owner?.Id) &&
                string.Equals(mod.Owner.Id.Trim(), userId, StringComparison.OrdinalIgnoreCase))
                return true;

            if (mod.Members?.Any(m => m is not null && !string.IsNullOrWhiteSpace(m.Id) &&
                string.Equals(m.Id.Trim(), userId, StringComparison.OrdinalIgnoreCase)) == true)
                return true;

            if (mod.BetaTesters?.Any(t => t is not null && !string.IsNullOrWhiteSpace(t.Id) &&
                string.Equals(t.Id.Trim(), userId, StringComparison.OrdinalIgnoreCase)) == true)
                return true;

            return false;
        }

        private static (List<ModpackModVersionOption> Options, ModpackModVersionOption Selected) BuildModVersionOptions(
            ModpackMod item,
            ModCard_v? catalogMatch,
            bool isLocal,
            string? currentUserId)
        {
            if (isLocal)
            {
                string extLabel = GetLocalModExtensionLabel(item.Modid);
                var localOption = new ModpackModVersionOption(
                    type: 0,
                    versionId: null,
                    modVersion: item.ModVersion,
                    updatedAt: item.UpdatedAt,
                    displayText: "Local",
                    subtitleText: extLabel,
                    isLatestForType: true);

                return (new List<ModpackModVersionOption> { localOption }, localOption);
            }

            if (catalogMatch?.Versions is { Length: > 0 } rawVersions)
            {
                bool allowPrivate = CanAccessPrivateVersion(catalogMatch, currentUserId);

                var accessible = rawVersions
                    .Where(v => v is not null &&
                                (v.Type != 2 ||
                                 allowPrivate ||
                                 item.Version == 2 ||
                                 (item.VersionId.HasValue && v.Id == item.VersionId.Value)))
                    .OrderBy(v => v.Type == 2 ? 1 : 0)
                    .ThenByDescending(v => v.UpdatedAt ?? DateTime.MinValue)
                    .ThenByDescending(v => v.ModVersion)
                    .ThenByDescending(v => v.Id)
                    .ToList();

                if (accessible.Count > 0)
                {
                    var latestIdByType = new Dictionary<int, int>();
                    foreach (ModVersionInfo v in accessible)
                    {
                        if (!latestIdByType.ContainsKey(v.Type))
                            latestIdByType[v.Type] = v.Id;
                    }

                    var options = accessible
                        .Select(v => ModpackModVersionOption.FromVersionInfo(
                            v,
                            isLatestForType: latestIdByType.TryGetValue(v.Type, out int latestId) && v.Id == latestId))
                        .ToList();

                    ModpackModVersionOption? selected = null;
                    if (item.VersionId is > 0)
                    {
                        selected = options.FirstOrDefault(o => o.VersionId == item.VersionId.Value);
                    }

                    selected ??= options
                        .Where(o => o.Type == item.Version)
                        .OrderByDescending(o => item.ModVersion > 0 && o.ModVersion == item.ModVersion ? 1 : 0)
                        .FirstOrDefault();

                    selected ??= options[0];
                    return (options, selected);
                }
            }

            int fallbackModVer = catalogMatch?.ModVersion > 0 ? catalogMatch.ModVersion : item.ModVersion;
            string typeLabel = item.Version == 2 ? "Private" : "Public";
            string verSub = fallbackModVer > 0 ? $"v{fallbackModVer}" : string.Empty;
            var fallback = new ModpackModVersionOption(
                type: item.Version,
                versionId: item.VersionId,
                modVersion: fallbackModVer,
                updatedAt: item.UpdatedAt,
                displayText: typeLabel,
                subtitleText: verSub,
                isLatestForType: true);

            return (new List<ModpackModVersionOption> { fallback }, fallback);
        }

        private static string GetLocalModExtensionLabel(string modId)
        {
            string modsDir = Path.Combine(MainWindow.ApplicationDirectory, "Mods");
            if (File.Exists(Path.Combine(modsDir, modId + ".dll"))) return ".dll archive";
            if (File.Exists(Path.Combine(modsDir, modId + ".zip"))) return ".zip archive";
            if (File.Exists(Path.Combine(modsDir, modId + ".pak"))) return ".pak archive";
            return "Local archive";
        }

        private void RefreshModsList()
        {
            if (_modpack is null)
            {
                _visibleModRows.ReplaceAll(new List<ModpackModRow>());
                ModCountText.Text = "0 enabled / 0 total";
                ModsTabButton.Content = "Mods (0)";
                EmptyModsPanel.IsVisible = true;
                return;
            }

            string? query = ModSearchBox.Text?.Trim();
            bool hasQuery = !string.IsNullOrEmpty(query);
            string? currentUserId = ResolveCurrentUserId();

            int enabledCount = 0;
            _modRowScratch.Clear();

            for (int i = 0; i < _modpack.ModList.Count; i++)
            {
                ModpackMod item = _modpack.ModList[i];
                if (item.Enable) enabledCount++;

                bool isLocal = item.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase);
                _catalogById.TryGetValue(item.Modid, out ModCard_v? catalogMatch);

                string displayName = isLocal
                    ? item.Modid["LOCAL&".Length..]
                    : !string.IsNullOrWhiteSpace(catalogMatch?.Name)
                        ? catalogMatch.Name
                        : item.Modid;

                string description = isLocal
                    ? "Local mod archive"
                    : !string.IsNullOrWhiteSpace(catalogMatch?.Description)
                        ? catalogMatch.Description
                        : $"Mod ID: {item.Modid}";

                string tagsLine = isLocal
                    ? (IsDllMod(item.Modid) ? "# Local | .dll" : "# Local | .pak / .zip")
                    : catalogMatch?.Tags is { Length: > 0 } tags
                        ? "# " + string.Join(" | ", tags)
                        : $"# by {catalogMatch?.Owner?.Username ?? "Unknown"}";

                string? iconUrl = !isLocal && !string.IsNullOrWhiteSpace(catalogMatch?.PermamentUrl)
                    ? $"{BannerApiBaseUrl}/{Uri.EscapeDataString(catalogMatch.PermamentUrl)}/icon_image.webp"
                    : null;

                var (versionOptions, selectedVersion) = BuildModVersionOptions(item, catalogMatch, isLocal, currentUserId);

                if (hasQuery &&
                    !displayName.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !description.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !tagsLine.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !item.Modid.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !selectedVersion.DisplayText.Contains(query!, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _modRowScratch.Add(new ModpackModRow(item, displayName, description, tagsLine, iconUrl, versionOptions, selectedVersion));
            }

            _visibleModRows.ReplaceAll(_modRowScratch);
            ModCountText.Text = $"{enabledCount} enabled / {_modpack.ModList.Count} total";
            ModsTabButton.Content = $"Mods ({_modpack.ModList.Count})";
            EmptyModsPanel.IsVisible = _visibleModRows.Count == 0;
        }

        private void OnVersionComboDataContextChanged(object? sender, EventArgs e)
        {
            if (sender is not ComboBox cb)
                return;

            _suppressVersionSelectionChanged = true;
            try
            {
                if (cb.DataContext is ModpackModRow row && row.HasMultipleVersions)
                {
                    cb.ItemsSource = row.VersionOptions;
                    cb.SelectedItem = row.SelectedVersion;
                }
                else
                {
                    cb.ItemsSource = null;
                    cb.SelectedItem = null;
                }
            }
            finally
            {
                _suppressVersionSelectionChanged = false;
            }
        }

        private void OnModVersionSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressVersionSelectionChanged || _modpack is null)
                return;

            if (sender is not ComboBox cb || cb.DataContext is not ModpackModRow row)
                return;

            if (cb.SelectedItem is not ModpackModVersionOption selected)
                return;

            if (ReferenceEquals(selected, row.SelectedVersion))
                return;

            ApplyModVersionChange(row, selected, cb);
        }

        private void ApplyModVersionChange(ModpackModRow row, ModpackModVersionOption selected, ComboBox cb)
        {
            if (_modpack is null)
                return;

            int prevVersion = row.Model.Version;
            int? prevVersionId = row.Model.VersionId;
            int prevModVersion = row.Model.ModVersion;
            DateTime? prevUpdatedAt = row.Model.UpdatedAt;
            bool prevPin = row.Model.PinVersionId;

            try
            {
                row.Model.Version = selected.Type;
                row.Model.VersionId = selected.VersionId;
                row.Model.ModVersion = selected.ModVersion;
                row.Model.UpdatedAt = selected.UpdatedAt;
                row.Model.PinVersionId = !selected.IsLatestForType && selected.VersionId is > 0;

                BrmmCoreStorage.SaveModpack(MainWindow.ApplicationDirectory, _modpack);
                row.SelectedVersion = selected;
                ModpackUpdated?.Invoke(this, _modpack);

                DevLog.Info($"Changed version of '{row.DisplayName}' in '{_modpack.Name}' to '{selected.DisplayText}' (Type={selected.Type}, VersionId={selected.VersionId}, Pin={row.Model.PinVersionId}).");
                ShowStatus($"Changed '{row.DisplayName}' to version '{selected.DisplayText}'.", isError: false);
            }
            catch (Exception ex)
            {
                row.Model.Version = prevVersion;
                row.Model.VersionId = prevVersionId;
                row.Model.ModVersion = prevModVersion;
                row.Model.UpdatedAt = prevUpdatedAt;
                row.Model.PinVersionId = prevPin;

                _suppressVersionSelectionChanged = true;
                try
                {
                    cb.SelectedItem = row.SelectedVersion;
                }
                finally
                {
                    _suppressVersionSelectionChanged = false;
                }

                DevLog.Error(ex, $"Failed changing version for '{row.ModId}'");
                ShowStatus($"Failed to change version: {ex.Message}", isError: true);
            }
        }

        private void OnModEnableCheckBoxClick(object? sender, RoutedEventArgs e)
        {
            if (_modpack is null || sender is not CheckBox cb || cb.DataContext is not ModpackModRow row)
                return;

            bool newValue = cb.IsChecked == true;
            if (newValue == row.Model.Enable)
                return;

            if (newValue && !IsDllLoaderEnabled(_modpack) && IsDllMod(row.ModId))
            {
                cb.IsChecked = false;
                _pendingEnableRow = row;
                PromptEnableDllMods(
                    PendingDllActionType.EnableExistingRow,
                    $"'{row.DisplayName}' is a .dll mod, and the DLL Modloader is currently OFF for this modpack. Are you sure you want to enable .dll mods?");
                return;
            }

            ToggleModRow(row, newValue, cb);
        }

        private void ToggleModRow(ModpackModRow row, bool newValue, CheckBox? cb = null)
        {
            if (_modpack is null) return;

            try
            {
                BrmmCoreStorage.SetModEnabled(MainWindow.ApplicationDirectory, _modpack, row.ModId, newValue);
                row.IsEnabled = newValue;

                int enabledCount = _modpack.ModList.Count(m => m.Enable);
                ModCountText.Text = $"{enabledCount} enabled / {_modpack.ModList.Count} total";
                ModpackUpdated?.Invoke(this, _modpack);
                DevLog.Verbose($"Mod '{row.DisplayName}' {(newValue ? "enabled" : "disabled")} in '{_modpack.Name}'.");
            }
            catch (Exception ex)
            {
                if (cb is not null)
                    cb.IsChecked = row.Model.Enable;
                DevLog.Error(ex, $"Failed toggling mod '{row.ModId}'");
                ShowStatus($"Could not update mod: {ex.Message}", isError: true);
            }
        }

        private void OnRemoveModClick(object? sender, RoutedEventArgs e)
        {
            if (_modpack is null || (sender as Control)?.DataContext is not ModpackModRow row)
                return;

            try
            {
                BrmmCoreStorage.RemoveMod(MainWindow.ApplicationDirectory, _modpack, row.ModId);
                RefreshModsList();
                ModpackUpdated?.Invoke(this, _modpack);
                DevLog.Info($"Removed mod '{row.DisplayName}' from '{_modpack.Name}'.");
                ShowStatus($"Removed '{row.DisplayName}'.", isError: false);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed removing mod '{row.ModId}'");
                ShowStatus($"Failed to remove mod: {ex.Message}", isError: true);
            }
        }

        private void SetAllModsEnabled(bool enabled)
        {
            if (_modpack is null || _modpack.ModList.Count == 0) return;

            bool dllLoaderOn = IsDllLoaderEnabled(_modpack);
            int skippedDlls = 0;

            try
            {
                for (int i = 0; i < _modpack.ModList.Count; i++)
                {
                    ModpackMod item = _modpack.ModList[i];
                    if (enabled && !dllLoaderOn && IsDllMod(item.Modid))
                    {
                        item.Enable = false;
                        skippedDlls++;
                    }
                    else
                    {
                        item.Enable = enabled;
                    }
                }

                BrmmCoreStorage.SaveModpack(MainWindow.ApplicationDirectory, _modpack);
                RefreshModsList();
                ModpackUpdated?.Invoke(this, _modpack);

                if (skippedDlls > 0)
                    ShowStatus($"Enabled non-.dll mods (skipped {skippedDlls} .dll mod(s) because DLL Modloader is OFF).", isError: false);
                else
                    ShowStatus(enabled ? "Enabled all mods." : "Disabled all mods.", isError: false);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Failed updating mod states");
                ShowStatus($"Failed to update mods: {ex.Message}", isError: true);
            }
        }

        private async Task AddLocalModsAsync()
        {
            if (_modpack is null) return;

            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } provider)
                return;

            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Local Mod File(s)",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Brick Rigs Mods (*.pak, *.zip, *.dll)")
                    {
                        Patterns = new[] { "*.pak", "*.zip", "*.dll" }
                    },
                    FilePickerFileTypes.All
                }
            });

            if (files.Count == 0)
                return;

            var nonDllPaths = new List<string>();
            var dllPaths = new List<string>();

            foreach (IStorageFile file in files)
            {
                string? localPath = file.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(localPath))
                    continue;

                if (Path.GetExtension(localPath).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    dllPaths.Add(localPath);
                else
                    nonDllPaths.Add(localPath);
            }

            if (nonDllPaths.Count > 0)
                AddLocalModPaths(nonDllPaths);

            if (dllPaths.Count > 0)
            {
                if (IsDllLoaderEnabled(_modpack))
                {
                    AddLocalModPaths(dllPaths);
                }
                else
                {
                    _pendingLocalDllPaths = dllPaths;
                    string previewName = dllPaths.Count == 1
                        ? $"'{Path.GetFileName(dllPaths[0])}' is a .dll mod"
                        : $"{dllPaths.Count} selected file(s) are .dll mods";

                    PromptEnableDllMods(
                        PendingDllActionType.AddLocalFiles,
                        $"{previewName}, and the DLL Modloader is currently OFF for this modpack. Are you sure you want to enable .dll mods and add it?");
                }
            }
        }

        private void AddLocalModPaths(List<string> paths)
        {
            if (_modpack is null) return;

            int addedCount = 0;
            foreach (string localPath in paths)
            {
                try
                {
                    BrmmCoreStorage.AddLocalMod(MainWindow.ApplicationDirectory, _modpack, localPath);
                    addedCount++;
                    DevLog.Success($"Added local mod '{Path.GetFileName(localPath)}' to '{_modpack.Name}'.");
                }
                catch (Exception ex)
                {
                    DevLog.Error(ex, $"Failed adding local mod '{localPath}'");
                    ShowStatus($"Failed to add '{Path.GetFileName(localPath)}': {ex.Message}", isError: true);
                }
            }

            if (addedCount > 0)
            {
                RefreshModsList();
                ModpackUpdated?.Invoke(this, _modpack);
                ShowStatus($"Added {addedCount} local mod(s).", isError: false);
            }
        }

        private void OpenCatalogOverlay()
        {
            if (_catalogMods.Count == 0)
            {
                ShowStatus("Online mod catalog is still loading or empty.", isError: true);
                return;
            }

            CatalogSearchBox.Text = string.Empty;
            RefreshCatalogOverlay();
            AddOnlineModOverlay.IsVisible = true;
        }

        private void RefreshCatalogOverlay()
        {
            if (_modpack is null) return;

            string? query = CatalogSearchBox.Text?.Trim();
            bool hasQuery = !string.IsNullOrEmpty(query);

            var existingIds = new HashSet<string>(
                _modpack.ModList.Select(m => m.Modid),
                StringComparer.OrdinalIgnoreCase);

            _catalogScratch.Clear();
            for (int i = 0; i < _catalogMods.Count; i++)
            {
                ModCard_v mod = _catalogMods[i];
                string name = mod.Name ?? string.Empty;
                string author = mod.Owner?.Username ?? string.Empty;
                string tags = mod.Tags is { Length: > 0 } ? string.Join(" | ", mod.Tags) : string.Empty;

                if (hasQuery &&
                    !name.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !author.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                    !tags.Contains(query!, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool alreadyAdded = !string.IsNullOrWhiteSpace(mod.Identifier) && existingIds.Contains(mod.Identifier);
                _catalogScratch.Add(new OnlineModPickRow(mod, alreadyAdded, BannerApiBaseUrl));

                if (_catalogScratch.Count >= 100)
                    break;
            }

            _visibleCatalogRows.ReplaceAll(_catalogScratch);
        }

        private void OnAddCatalogModClick(object? sender, RoutedEventArgs e)
        {
            if (_modpack is null || (sender as Control)?.DataContext is not OnlineModPickRow row)
                return;

            if (!IsDllLoaderEnabled(_modpack) && IsCatalogModDll(row.Mod))
            {
                _pendingCatalogDllRow = row;
                PromptEnableDllMods(
                    PendingDllActionType.AddCatalogMod,
                    $"'{row.Name}' appears to be a .dll mod, and the DLL Modloader is currently OFF for this modpack. Are you sure you want to enable .dll mods and add it?");
                return;
            }

            ExecuteAddCatalogMod(row);
        }

        private void ExecuteAddCatalogMod(OnlineModPickRow row)
        {
            if (_modpack is null) return;

            try
            {
                BrmmCoreStorage.AddMod(MainWindow.ApplicationDirectory, _modpack, row.Mod);
                RefreshModsList();
                RefreshCatalogOverlay();
                ModpackUpdated?.Invoke(this, _modpack);

                DevLog.Success($"Added '{row.Name}' (and dependencies) to '{_modpack.Name}'.");
                ShowStatus($"Added '{row.Name}' to modpack.", isError: false);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed adding online mod '{row.Name}'");
                ShowStatus($"Failed to add mod: {ex.Message}", isError: true);
            }
        }

        // ---- Export & Delete ----

        private async Task ExportModpackAsync()
        {
            if (_modpack is null) return;

            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } provider)
                return;

            string safeName = string.IsNullOrWhiteSpace(_modpack.Name) ? "Modpack" : _modpack.Name;
            IStorageFile? file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Modpack",
                SuggestedFileName = safeName,
                DefaultExtension = "brmp",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("BRMM Portable Modpack (*.brmp)") { Patterns = new[] { "*.brmp" } },
                    new FilePickerFileType("BRMM Modpack (*.brm)") { Patterns = new[] { "*.brm" } }
                }
            });

            string? destPath = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(destPath))
                return;

            try
            {
                await Task.Run(() => BrmmCoreStorage.ExportModpack(MainWindow.ApplicationDirectory, _modpack, destPath));
                DevLog.Success($"Exported modpack '{safeName}' to '{destPath}'.");
                ShowStatus($"Exported to {Path.GetFileName(destPath)}.", isError: false);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"Failed exporting modpack '{safeName}'");
                ShowStatus($"Export failed: {ex.Message}", isError: true);
            }
        }

        private void HandleDeleteClick()
        {
            if (_modpack is null || string.IsNullOrWhiteSpace(_savedModpackName))
                return;

            if (!_confirmingDelete)
            {
                _confirmingDelete = true;
                DeleteButton.Content = "Confirm Delete?";
                return;
            }

            try
            {
                string deletedName = _savedModpackName;
                BrmmCoreStorage.DeleteModpack(MainWindow.ApplicationDirectory, deletedName);
                DevLog.Warn($"Deleted modpack '{deletedName}'.");

                _modpack = null;
                _savedModpackName = null;
                ResetDeleteConfirmation();
                ModpackDeleted?.Invoke(this, deletedName);
                BackRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                ResetDeleteConfirmation();
                DevLog.Error(ex, "Failed deleting modpack");
                ShowStatus($"Delete failed: {ex.Message}", isError: true);
            }
        }

        private void ResetDeleteConfirmation()
        {
            _confirmingDelete = false;
            DeleteButton.Content = "Delete";
        }

        // ---- Helpers ----

        private void ShowStatus(string message, bool isError)
        {
            StatusBanner.Background = isError ? ErrorBannerBg : SuccessBannerBg;
            StatusBanner.BorderBrush = isError ? ErrorBannerBorder : SuccessBannerBorder;
            StatusText.Text = message;
            StatusBanner.IsVisible = true;
        }

        private static string FormatLastPlayed(DateTime? lastPlayedUtc)
        {
            if (lastPlayedUtc is not DateTime utc)
                return "Never";

            DateTime local = utc.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
                : utc.ToLocalTime();

            if (local.Date == DateTime.Today)
                return $"Today, {local:HH:mm}";
            if (local.Date == DateTime.Today.AddDays(-1))
                return $"Yesterday, {local:HH:mm}";

            return local.ToString("dd.MM.yyyy HH:mm");
        }

        private static Bitmap? DecodeStoredImage(string? value, int decodeWidth)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            try
            {
                if (File.Exists(value))
                {
                    using var fs = new FileStream(value, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return DecodeStream(fs, decodeWidth);
                }

                string raw = value;
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = raw.IndexOf(',');
                    if (comma < 0) return null;
                    raw = raw[(comma + 1)..];
                }

                byte[] bytes = Convert.FromBase64String(raw.Trim());
                if (!IsSupportedImage(bytes)) return null;
                return DecodePreview(bytes, decodeWidth);
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap? DecodePreview(byte[] bytes, int decodeWidth)
        {
            using var ms = new MemoryStream(bytes, writable: false);
            return DecodeStream(ms, decodeWidth);
        }

        private static Bitmap? DecodeStream(Stream stream, int decodeWidth)
        {
            try
            {
                return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.MediumQuality);
            }
            catch (ArgumentException)
            {
                stream.Position = 0;
                return new Bitmap(stream);
            }
        }

        private static bool IsSupportedImage(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12) return false;
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;
            if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8') return true;
            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return true;
            if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return true;
            return false;
        }

        private static string GetMimeType(string fileName) =>
            Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                ".gif" => "image/gif",
                _ => "application/octet-stream"
            };

        internal static string GetInitials(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "MP";
            string[] parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
            return name.Length >= 2 ? name[..2].ToUpperInvariant() : name.ToUpperInvariant();
        }

        private static void ScheduleDispose(Bitmap? bitmap)
        {
            if (bitmap is not null)
                Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
        }

        private sealed class BatchObservableCollection<T> : ObservableCollection<T>
        {
            public void ReplaceAll(List<T> source)
            {
                CheckReentrancy();
                Items.Clear();
                for (int i = 0; i < source.Count; i++)
                    Items.Add(source[i]);
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
    }

    public interface IModIconRow
    {
        string? IconUrl { get; }
        string Initials { get; }
    }

    public sealed class ModpackModVersionOption
    {
        public ModpackModVersionOption(
            int type,
            int? versionId,
            int modVersion,
            DateTime? updatedAt,
            string displayText,
            string subtitleText,
            bool isLatestForType)
        {
            Type = type;
            VersionId = versionId;
            ModVersion = modVersion;
            UpdatedAt = updatedAt;
            DisplayText = displayText;
            SubtitleText = subtitleText;
            IsLatestForType = isLatestForType;
        }

        public int Type { get; }
        public int? VersionId { get; }
        public int ModVersion { get; }
        public DateTime? UpdatedAt { get; }
        public string DisplayText { get; }
        public string SubtitleText { get; }
        public bool IsLatestForType { get; }

        public static ModpackModVersionOption FromVersionInfo(ModVersionInfo info, bool isLatestForType)
        {
            string typeText = info.Type == 2 ? "private" : "public";
            string versionName = string.IsNullOrWhiteSpace(info.Name)
                ? (info.Type == 2 ? $"Private Version {info.Id}" : $"Public Version {info.Id}")
                : info.Name;

            string verPrefix = info.ModVersion > 0 ? $"v{info.ModVersion} • " : string.Empty;
            string? ago = FormatRelativeTime(info.UpdatedAt);
            string subtitle = ago is null
                ? $"{verPrefix}{typeText}"
                : $"{verPrefix}{typeText} • {ago}";

            return new ModpackModVersionOption(
                type: info.Type,
                versionId: info.Id > 0 ? info.Id : null,
                modVersion: info.ModVersion,
                updatedAt: info.UpdatedAt,
                displayText: versionName,
                subtitleText: subtitle,
                isLatestForType: isLatestForType);
        }

        private static string? FormatRelativeTime(DateTime? updatedAt)
        {
            if (!updatedAt.HasValue || updatedAt.Value == default || updatedAt.Value == DateTime.MinValue)
                return null;

            DateTime utc = updatedAt.Value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(updatedAt.Value, DateTimeKind.Utc)
                : updatedAt.Value.ToUniversalTime();

            TimeSpan diff = DateTime.UtcNow - utc;
            if (diff < TimeSpan.Zero)
                diff = TimeSpan.Zero;

            if (diff.TotalSeconds < 60)
                return "just now";
            if (diff.TotalMinutes < 60)
            {
                int mins = (int)diff.TotalMinutes;
                return mins == 1 ? "1 min ago" : $"{mins} mins ago";
            }
            if (diff.TotalHours < 24)
            {
                int hours = (int)diff.TotalHours;
                return hours == 1 ? "1h ago" : $"{hours}h ago";
            }
            if (diff.TotalDays < 30)
            {
                int days = (int)diff.TotalDays;
                return days == 1 ? "1d ago" : $"{days}d ago";
            }
            if (diff.TotalDays < 365)
            {
                int months = Math.Max(1, (int)(diff.TotalDays / 30));
                return months == 1 ? "1 mo ago" : $"{months} mo ago";
            }

            int years = Math.Max(1, (int)(diff.TotalDays / 365));
            return years == 1 ? "1 yr ago" : $"{years} yr ago";
        }

        public override string ToString() =>
            string.IsNullOrWhiteSpace(SubtitleText) ? DisplayText : $"{DisplayText} ({SubtitleText})";
    }

    public sealed class ModpackModRow : IModIconRow, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private ModpackModVersionOption _selectedVersion;

        public ModpackModRow(
            ModpackMod model,
            string displayName,
            string description,
            string tagsLine,
            string? iconUrl,
            IReadOnlyList<ModpackModVersionOption> versionOptions,
            ModpackModVersionOption selectedVersion)
        {
            Model = model;
            DisplayName = displayName;
            Description = description;
            TagsLine = tagsLine;
            IconUrl = iconUrl;
            Initials = Modpack_page.GetInitials(displayName);
            VersionOptions = versionOptions;
            _selectedVersion = selectedVersion;
        }

        public ModpackMod Model { get; }
        public string ModId => Model.Modid;
        public string DisplayName { get; }
        public string Description { get; }
        public string TagsLine { get; }
        public string? IconUrl { get; }
        public string Initials { get; }

        public IReadOnlyList<ModpackModVersionOption> VersionOptions { get; }
        public bool HasMultipleVersions => VersionOptions.Count > 1;
        public bool HasSingleVersion => VersionOptions.Count <= 1;

        public ModpackModVersionOption SelectedVersion
        {
            get => _selectedVersion;
            set
            {
                if (ReferenceEquals(_selectedVersion, value))
                    return;

                _selectedVersion = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedVersion)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentVersionDisplay)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentVersionSubtitle)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasVersionSubtitle)));
            }
        }

        public string CurrentVersionDisplay => _selectedVersion.DisplayText;
        public string CurrentVersionSubtitle => _selectedVersion.SubtitleText;
        public bool HasVersionSubtitle => !string.IsNullOrWhiteSpace(_selectedVersion.SubtitleText);

        public bool IsEnabled
        {
            get => Model.Enable;
            set
            {
                if (Model.Enable == value) return;
                Model.Enable = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }
    }

    public sealed class OnlineModPickRow : IModIconRow
    {
        public OnlineModPickRow(ModCard_v mod, bool alreadyAdded, string bannerBaseUrl)
        {
            Mod = mod;
            IsAlreadyAdded = alreadyAdded;
            Initials = Modpack_page.GetInitials(Name);
            IconUrl = !string.IsNullOrWhiteSpace(mod.PermamentUrl)
                ? $"{bannerBaseUrl}/{Uri.EscapeDataString(mod.PermamentUrl)}/icon_image.webp"
                : null;
        }

        public ModCard_v Mod { get; }
        public bool IsAlreadyAdded { get; }
        public string? IconUrl { get; }
        public string Initials { get; }
        public string Name => string.IsNullOrWhiteSpace(Mod.Name) ? (Mod.Identifier ?? "Unnamed") : Mod.Name;
        public string Description => string.IsNullOrWhiteSpace(Mod.Description) ? $"by {Mod.Owner?.Username ?? "Unknown"}" : Mod.Description;
        public string TagsLine => Mod.Tags is { Length: > 0 }
            ? "# " + string.Join(" | ", Mod.Tags)
            : $"# by {Mod.Owner?.Username ?? "Unknown"}";
        public bool CanAdd => !IsAlreadyAdded;
        public string ButtonText => IsAlreadyAdded ? "Added" : "Add";
    }
}