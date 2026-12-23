using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BRMM_Core;

namespace BRMM_EXPER.Models.SubPage
{
    public sealed class ModVersionOption
    {
        public int Type { get; }
        public int ModVersion { get; }
        public bool HasExplicitModVersion { get; }
        public string DisplayText { get; }

        public ModVersionOption(int type, int modVersion, string displayText, bool hasExplicitModVersion)
        {
            Type = type;
            ModVersion = modVersion;
            DisplayText = displayText;
            HasExplicitModVersion = hasExplicitModVersion;
        }

        public static ModVersionOption FromVersionInfo(ModVersionInfo info)
        {
            string versionName = string.IsNullOrWhiteSpace(info.Name)
                ? $"v{info.ModVersion}"
                : info.Name;

            return new ModVersionOption(
                type: info.Type,
                modVersion: info.ModVersion,
                displayText: $"{versionName}",
                hasExplicitModVersion: true);
        }

        public override string ToString() => DisplayText;
    }

    public sealed class ModpackItem
    {
        private const int IconDecodeWidth = 88; // 2x DPI for 44x44 border

        public Modpack Modpack { get; }
        public string Name { get; }
        public string Subtitle { get; }
        public string Initials { get; }
        public Bitmap? Icon { get; private set; }
        public bool HasIcon => Icon is not null;
        public bool HasNoIcon => Icon is null;

        public ModpackItem(Modpack modpack)
        {
            Modpack = modpack;
            Name = string.IsNullOrWhiteSpace(modpack.Name) ? "Unnamed Modpack" : modpack.Name;
            Initials = GetInitials(modpack.Name);
            Icon = DecodeIcon(modpack.Imge);

            int count = modpack.ModList?.Count ?? 0;
            string countText = count == 1 ? "1 mod" : $"{count} mods";
            Subtitle = string.IsNullOrWhiteSpace(modpack.Version)
                ? countText
                : $"{countText} • Br version: {modpack.Version}";
        }

        public void ReleaseIcon()
        {
            Bitmap? old = Icon;
            Icon = null;
            if (old is not null)
                Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }

        private static string GetInitials(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "??";

            string[] parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";

            return name.Length >= 2
                ? name[..2].ToUpperInvariant()
                : name.ToUpperInvariant();
        }

        private static Bitmap? DecodeIcon(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
                return null;

            try
            {
                // 1. Local file path (for older modpacks)
                if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                    source.Length <= 512 &&
                    File.Exists(source))
                {
                    using var fileStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return DecodeValidatedStream(fileStream);
                }

                // 2. Data URI or raw Base64 string (stored by CreateModpack)
                string raw = source;
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int commaIndex = raw.IndexOf(',');
                    if (commaIndex < 0)
                        return null;
                    raw = raw[(commaIndex + 1)..];
                }

                byte[] bytes = Convert.FromBase64String(raw);
                using var memoryStream = new MemoryStream(bytes, writable: false);
                return DecodeValidatedStream(memoryStream);
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap? DecodeValidatedStream(Stream stream)
        {
            Span<byte> header = stackalloc byte[12];
            int read = stream.Read(header);
            if (read < 12 || !IsSupportedImage(header[..read]))
                return null;

            stream.Position = 0;
            try
            {
                return Bitmap.DecodeToWidth(stream, IconDecodeWidth, BitmapInterpolationMode.MediumQuality);
            }
            catch (ArgumentException)
            {
                stream.Position = 0;
                return new Bitmap(stream);
            }
        }

        private static bool IsSupportedImage(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12)
                return false;

            // PNG
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                return true;

            // JPEG
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                return true;

            // GIF
            if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8')
                return true;

            // BMP
            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
                return true;

            // WebP ("RIFF"...."WEBP")
            if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
                return true;

            // ICO
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)
                return true;

            return false;
        }
    }

    public partial class AddModToModpack : ContentPage
    {
        private string _applicationDirectory = string.Empty;
        private ModCard_v? _mod;
        private List<ModpackItem> _currentItems = new();

        public event EventHandler? CloseRequested;
        public event EventHandler<int>? ModsAdded;

        public AddModToModpack()
        {
            InitializeComponent();
            WireEvents();
        }

        public AddModToModpack(string applicationDirectory, ModCard_v mod)
        {
            InitializeComponent();
            WireEvents();
            Open(applicationDirectory, mod);
        }

        public void Open(string applicationDirectory, ModCard_v mod)
        {
            _applicationDirectory = applicationDirectory ?? throw new ArgumentNullException(nameof(applicationDirectory));
            _mod = mod ?? throw new ArgumentNullException(nameof(mod));

            LoadVersions();
            ModpacksListBox.UnselectAll();
            LoadModpacks();
            IsVisible = true;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty && !IsVisible)
                ReleaseModpackItems();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ReleaseModpackItems();
        }

        private void WireEvents()
        {
            CloseButton.Click += OnCloseClick;
            DoneButton.Click += OnDoneClick;
            ModpacksListBox.SelectionChanged += OnSelectionChanged;
        }

        private void LoadVersions()
        {
            List<ModVersionOption> options;

            if (_mod?.Versions is { Length: > 0 } versions)
            {
                options = versions
                    .Where(v => v is not null)
                    .OrderBy(v => v.Type)
                    .Select(ModVersionOption.FromVersionInfo)
                    .ToList();
            }
            else
            {
                int fallbackModVersion = _mod?.ModVersion ?? 0;
                options = new List<ModVersionOption>
                {
                    new(0, fallbackModVersion, "Stable", hasExplicitModVersion: false),
                    new(1, fallbackModVersion, "Unstable", hasExplicitModVersion: false)
                };
            }

            GameVersionComboBox.ItemsSource = options;
            GameVersionComboBox.SelectedIndex = options.Count > 0 ? 0 : -1;
        }

        private void LoadModpacks()
        {
            HideError();
            ReleaseModpackItems();

            if (_mod is null || string.IsNullOrWhiteSpace(_mod.Identifier))
            {
                ShowEmptyState("The selected mod has no valid identifier.");
                return;
            }

            try
            {
                IReadOnlyList<Modpack> allModpacks = BrmmCoreStorage.GetLocalModpacks(_applicationDirectory);
                string modId = _mod.Identifier;

                _currentItems = allModpacks
                    .Where(pack => pack.ModList is null || !pack.ModList.Any(item =>
                        string.Equals(item.Modid, modId, StringComparison.OrdinalIgnoreCase)))
                    .Select(pack => new ModpackItem(pack))
                    .ToList();

                ModpacksListBox.ItemsSource = _currentItems;

                if (_currentItems.Count == 0)
                {
                    ShowEmptyState(allModpacks.Count == 0
                        ? "No local modpacks found."
                        : "All modpacks already contain this mod.");
                }
                else
                {
                    ModpacksListBox.IsVisible = true;
                    EmptyStateTextBlock.IsVisible = false;
                }
            }
            catch (Exception ex)
            {
                ShowEmptyState("Failed to load modpacks.");
                ShowError(ex.Message);
            }

            UpdateDoneButtonState();
        }

        private void ReleaseModpackItems()
        {
            ModpacksListBox.ItemsSource = null;

            foreach (ModpackItem item in _currentItems)
                item.ReleaseIcon();

            _currentItems.Clear();
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            UpdateDoneButtonState();
        }

        private void UpdateDoneButtonState()
        {
            DoneButton.IsEnabled = _mod is not null && (ModpacksListBox.SelectedItems?.Count ?? 0) > 0;
        }

        private void OnDoneClick(object? sender, RoutedEventArgs e)
        {
            if (_mod is null)
                return;

            List<ModpackItem> selected = ModpacksListBox.SelectedItems?
                .OfType<ModpackItem>()
                .ToList() ?? new List<ModpackItem>();

            if (selected.Count == 0)
                return;

            HideError();

            ModVersionOption? selectedOption = GameVersionComboBox.SelectedItem as ModVersionOption;
            int versionType = selectedOption?.Type ?? 0;

            try
            {
                foreach (ModpackItem item in selected)
                {
                    BrmmCoreStorage.AddMod(_applicationDirectory, item.Modpack, _mod, versionType);

                    if (selectedOption is { HasExplicitModVersion: true } && !string.IsNullOrWhiteSpace(_mod.Identifier))
                    {
                        ModpackMod? added = item.Modpack.ModList.FirstOrDefault(m =>
                            string.Equals(m.Modid, _mod.Identifier, StringComparison.OrdinalIgnoreCase));

                        if (added is not null && added.ModVersion != selectedOption.ModVersion)
                        {
                            added.ModVersion = selectedOption.ModVersion;
                            BrmmCoreStorage.SaveModpack(_applicationDirectory, item.Modpack);
                        }
                    }
                }

                ModsAdded?.Invoke(this, selected.Count);
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                ShowError($"Failed to add mod: {ex.Message}");
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void ShowEmptyState(string message)
        {
            ModpacksListBox.IsVisible = false;
            EmptyStateTextBlock.Text = message;
            EmptyStateTextBlock.IsVisible = true;
            DoneButton.IsEnabled = false;
        }

        private void ShowError(string message)
        {
            ErrorTextBlock.Text = message;
            ErrorTextBlock.IsVisible = true;
        }

        private void HideError()
        {
            ErrorTextBlock.Text = string.Empty;
            ErrorTextBlock.IsVisible = false;
        }
    }
}