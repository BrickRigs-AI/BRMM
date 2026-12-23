using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using BRMM_Core;
using BRMM_EXPER.Models.Pages;
using BRMM_EXPER.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace BRMM_EXPER.Models.SubPage
{
    public partial class CreateModpack : ContentPage
    {
        private const int MaxImageBytes = 5 * 1024 * 1024;
        private const int IconPreviewDecodeWidth = 204;   // 2x DPI for 102x102
        private const int BannerPreviewDecodeWidth = 620; // popup width
        private static readonly string[] FallbackGameVersions =
        {
            "Latest Version", "1.11.0", "1.10.7", "1.9", "1.8"
        };
        private string? _iconBase64;
        private string? _bannerBase64;

        public event EventHandler<Modpack>? ModpackCreated;

        public CreateModpack()
        {
            InitializeComponent();

            SelectBannerButton.Click += async (_, _) => await PickBannerAsync();
            SelectIconButton.Click += async (_, _) => await PickIconAsync();
            ImportModpackButton.Click += async (_, _) => await ImportModpackAsync();
            CreateButton.Click += OnCreateClick;
            ModpackNameTextBox.TextChanged += (_, _) => HideError();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsVisibleProperty && !IsVisible)
                ResetForm();
        }

        public void SetGameVersions(IEnumerable<string>? versions)
        {
            var list = (versions ?? Array.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Reverse() // puts "Latest Version", "1.11.0", "1.10.7"... at the top
                .ToList();

            if (list.Count == 0)
                list.AddRange(FallbackGameVersions);

			string? previous = GameVersionComboBox.SelectedItem as string
				?? (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();

			GameVersionComboBox.Items.Clear();
			GameVersionComboBox.ItemsSource = list;

			int index = previous is null
                ? 0
                : list.FindIndex(v => string.Equals(v, previous, StringComparison.OrdinalIgnoreCase));
            GameVersionComboBox.SelectedIndex = index >= 0 ? index : 0;
        }
        private async Task PickBannerAsync()
        {
            HideError();
            var result = await PickImageAsBase64Async("Select Modpack Banner", BannerPreviewDecodeWidth);
            if (result is null)
                return;

            var (base64, bitmap) = result.Value;
            _bannerBase64 = base64;

            Bitmap? old = BannerImage.Source as Bitmap;
            BannerImage.Source = bitmap;
            ScheduleDispose(old);
        }

        private async Task PickIconAsync()
        {
            HideError();
            var result = await PickImageAsBase64Async("Select Modpack Icon", IconPreviewDecodeWidth);
            if (result is null)
                return;

            var (base64, bitmap) = result.Value;
            _iconBase64 = base64;

            Bitmap? old = IconImage.Source as Bitmap;
            IconImage.Source = bitmap;
            IconPlaceholder.IsVisible = false;
            ScheduleDispose(old);
        }

        private async Task<(string Base64, Bitmap Preview)?> PickImageAsBase64Async(string title, int previewDecodeWidth)
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } storageProvider)
            {
                ShowError("File picker is not available on this platform.");
                return null;
            }

            IReadOnlyList<IStorageFile> files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
            });

            if (files.Count == 0)
                return null;

            try
            {
                await using Stream fileStream = await files[0].OpenReadAsync();
                using var memoryStream = new MemoryStream();
                await fileStream.CopyToAsync(memoryStream);

                byte[] bytes = memoryStream.ToArray();
                if (bytes.Length == 0)
                {
                    ShowError("The selected image file is empty.");
                    return null;
                }

                if (bytes.Length > MaxImageBytes)
                {
                    ShowError("Image is too large. Please choose an image smaller than 5 MB.");
                    return null;
                }

                if (!IsSupportedImage(bytes))
                {
                    ShowError("Unsupported image format. Use PNG, JPEG, WebP, BMP, or GIF.");
                    return null;
                }

                Bitmap? bitmap = await Task.Run(() => DecodePreview(bytes, previewDecodeWidth));
                if (bitmap is null)
                {
                    ShowError("Could not decode the selected image.");
                    return null;
                }

                string mime = GetMimeType(files[0].Name);
                string base64 = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";

                return (base64, bitmap);
            }
            catch (Exception ex)
            {
                DevLog.Error($"Failed to load selected image: {ex}");
                ShowError($"Failed to load image: {ex.Message}");
                return null;
            }
        }

        private async Task ImportModpackAsync()
        {
            HideError();

            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider is not { } storageProvider)
            {
                ShowError("File picker is not available on this platform.");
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
                ShowError("Could not access the selected file path.");
                return;
            }

            ImportModpackButton.IsEnabled = false;
            CreateButton.IsEnabled = false;
            try
            {
                Modpack imported = await Task.Run(() =>
                    BrmmCoreStorage.ImportModpack(MainWindow.ApplicationDirectory, sourcePath));

                ModpackCreated?.Invoke(this, imported);
                IsVisible = false; // triggers OnPropertyChanged -> ResetForm()
            }
            catch (Exception ex)
            {
                DevLog.Error($"Failed to import modpack: {ex}");
                ShowError($"Failed to import modpack: {ex.Message}");
            }
            finally
            {
                ImportModpackButton.IsEnabled = true;
                CreateButton.IsEnabled = true;
            }
        }

        private void OnCreateClick(object? sender, RoutedEventArgs e)
        {
            CreateModpack_f();
        }

        public void CreateModpack_f()
        {
            HideError();

            string? name = ModpackNameTextBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                ShowError("Please enter a modpack name.");
                return;
            }

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            {
                ShowError("Modpack name cannot contain invalid filename characters.");
                return;
            }

            string version = (GameVersionComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "1.11";
            string modLoader = (ModLoaderComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "None";

            Modpack modpack = new Modpack
            {
                Name = name,
                Description = ModpackDescriptionTextBox.Text?.Trim() ?? string.Empty,
                Author = AppSettings.Current.User.Username,
                Imge = _iconBase64 ?? string.Empty,
                Banner = _bannerBase64 ?? string.Empty,
                Version = version,
                ModLoader = modLoader,
                ModList = new List<ModpackMod>()
            };

            try
            {
                BrmmCoreStorage.CreateModpack(MainWindow.ApplicationDirectory, modpack);
                ModpackCreated?.Invoke(this, modpack);
                IsVisible = false; // triggers OnPropertyChanged -> ResetForm()
            }
            catch (Exception ex)
            {
                DevLog.Error($"Failed to create modpack: {ex}");
                ShowError($"Failed to create modpack: {ex.Message}");
            }
        }

        public void ResetForm()
        {
            ModpackNameTextBox.Text = string.Empty;
            ModpackDescriptionTextBox.Text = string.Empty;
            GameVersionComboBox.SelectedIndex = 0;
            ModLoaderComboBox.SelectedIndex = 0;
            HideError();

            _iconBase64 = null;
            _bannerBase64 = null;

            Bitmap? oldIcon = IconImage.Source as Bitmap;
            IconImage.Source = null;
            IconPlaceholder.IsVisible = true;
            ScheduleDispose(oldIcon);

            Bitmap? oldBanner = BannerImage.Source as Bitmap;
            BannerImage.Source = null;
            ScheduleDispose(oldBanner);
        }

        /// <summary>
        /// Converts a stored Base64 / Data URI image string back into an Avalonia Bitmap.
        /// Returns null if empty or invalid.
        /// </summary>
        public static Bitmap? Base64ToBitmap(string? value, int decodeWidth = 0)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            try
            {
                string raw = value;
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int commaIndex = raw.IndexOf(',');
                    if (commaIndex < 0)
                        return null;
                    raw = raw[(commaIndex + 1)..];
                }

                byte[] bytes = Convert.FromBase64String(raw);
                if (!IsSupportedImage(bytes))
                    return null;

                return decodeWidth > 0
                    ? DecodePreview(bytes, decodeWidth)
                    : new Bitmap(new MemoryStream(bytes, writable: false));
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap? DecodePreview(byte[] bytes, int decodeWidth)
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.MediumQuality);
            }
            catch (ArgumentException)
            {
                try
                {
                    using var fallbackStream = new MemoryStream(bytes, writable: false);
                    return new Bitmap(fallbackStream);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static bool IsSupportedImage(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12)
                return false;

            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true; // PNG
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true; // JPEG
            if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8') return true; // GIF
            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return true; // BMP
            if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return true; // WebP

            return false;
        }

        private static void ScheduleDispose(Bitmap? bitmap)
        {
            if (bitmap is not null)
                Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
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
    }
}