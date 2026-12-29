using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BRMM_Core;
using BRMM_EXPER.Models;

namespace BRMM_EXPER.Models.Pages
{
    public sealed class ModLinkItem
    {
        private static Geometry? _steamIcon;
        private static Geometry? _discordIcon;
        private static Geometry? _boostyIcon;
        private static Geometry? _patreonIcon;
        private static Geometry? _externalIcon;

        public string Label { get; }
        public string Url { get; }
        public string Tooltip { get; }
        public Geometry IconData { get; }

        public ModLinkItem(string url, IEnumerable<string>? knownLinkTypes = null)
        {
            Url = url;
            Label = DetectLabel(url, knownLinkTypes);
            Tooltip = $"{Label}: {url}";
            IconData = GetIcon(Label);
        }

        private static string DetectLabel(string url, IEnumerable<string>? knownLinkTypes)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                string host = uri.Host;
                if (knownLinkTypes is not null)
                {
                    foreach (string type in knownLinkTypes)
                    {
                        if (!string.IsNullOrWhiteSpace(type) &&
                            host.Contains(type, StringComparison.OrdinalIgnoreCase))
                            return type;
                    }
                }

                if (host.Contains("steam", StringComparison.OrdinalIgnoreCase)) return "Steam";
                if (host.Contains("discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
                if (host.Contains("boosty", StringComparison.OrdinalIgnoreCase)) return "Boosty";
                if (host.Contains("patreon", StringComparison.OrdinalIgnoreCase)) return "Patreon";
            }

            return "External Link";
        }

        private static Geometry GetIcon(string label) => label.ToLowerInvariant() switch
        {
            "steam" => _steamIcon ??= Geometry.Parse(
                "M12 2a10 10 0 0 0-9.95 9.04l5.35 2.21a2.82 2.82 0 0 1 1.6-.49l2.4-3.48v-.05a3.78 3.78 0 1 1 3.78 3.78h-.09l-3.43 2.45a2.82 2.82 0 0 1-5.58.7L2.28 14.6A10 10 0 1 0 12 2zm-3.43 15.9a2.12 2.12 0 0 0 3.87-1.15 2.12 2.12 0 0 0-2.97-1.94l1.15.48a1.56 1.56 0 1 1-1.2 2.88l-.85-.35v.08zm9.11-8.67a2.52 2.52 0 1 0-5.04 0 2.52 2.52 0 0 0 5.04 0zm-4.4 0a1.89 1.89 0 1 1 3.78 0 1.89 1.89 0 0 1-3.78 0z"),
            "discord" => _discordIcon ??= Geometry.Parse(
                "M19.27 5.33C17.94 4.71 16.5 4.26 15 4a.09.09 0 0 0-.1.05c-.21.37-.44.86-.6 1.24a18.27 18.27 0 0 0-5.48 0 12.64 12.64 0 0 0-.61-1.24.07.07 0 0 0-.07-.03c-1.5.26-2.93.71-4.27 1.33a.07.07 0 0 0-.03.03C2.72 9.42 1.82 13.38 2.27 17.29a.08.08 0 0 0 .03.06 18.49 18.49 0 0 0 5.56 2.81.09.09 0 0 0 .1-.03c.43-.58.81-1.2 1.14-1.85a.09.09 0 0 0-.05-.12 12.2 12.2 0 0 1-1.74-.83.09.09 0 0 1-.01-.15c.12-.09.23-.18.35-.28a.09.09 0 0 1 .09-.01c3.65 1.67 7.6 1.67 11.21 0a.09.09 0 0 1 .09.01c.12.1.23.19.35.28a.09.09 0 0 1-.01.15c-.56.33-1.14.61-1.74.83a.09.09 0 0 0-.05.12c.34.65.72 1.27 1.14 1.85a.09.09 0 0 0 .1.03 18.42 18.42 0 0 0 5.57-2.81.09.09 0 0 0 .03-.06c.52-4.53-.87-8.46-3.19-11.91a.06.06 0 0 0-.03-.03zM8.68 14.81c-1.1 0-2-1.01-2-2.25s.89-2.25 2-2.25c1.12 0 2.02 1.02 2 2.25 0 1.24-.88 2.25-2 2.25zm6.64 0c-1.1 0-2-1.01-2-2.25s.89-2.25 2-2.25c1.12 0 2.02 1.02 2 2.25 0 1.24-.88 2.25-2 2.25z"),
            "boosty" => _boostyIcon ??= Geometry.Parse(
                "M12 2L4 14h6l-1 8 11-12h-6l-2-8z"),
            "patreon" => _patreonIcon ??= Geometry.Parse(
                "M0 .48v23.04h4.22V.48zm15.385 0c-4.764 0-8.641 3.88-8.641 8.65 0 4.755 3.877 8.623 8.641 8.623 4.75 0 8.615-3.868 8.615-8.623C24 4.36 20.136.48 15.385.48z"),
            _ => _externalIcon ??= Geometry.Parse(
                "M14 3v2h3.59l-9.83 9.83 1.41 1.41L19 6.41V10h2V3h-7zm5 16H5V5h7V3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7h-2v7z")
        };
    }

    public sealed class ContributorItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public string? Id { get; }
        public string Username { get; }
        public string Initials { get; }
        public string? AvatarUrl { get; }
        public Bitmap? Avatar { get; private set; }
        public bool HasAvatar => Avatar is not null;
        public bool HasNoAvatar => Avatar is null;

        public ContributorItem(BrmmContributor contributor, string? avatarUrl = null)
        {
            Id = contributor.Id;
            Username = contributor.Username ?? string.Empty;
            Initials = Modpage.GetInitials(Username);
            AvatarUrl = avatarUrl;
        }

        public void SetAvatar(Bitmap? bitmap)
        {
            Bitmap? old = Avatar;
            if (ReferenceEquals(old, bitmap))
                return;

            Avatar = bitmap;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Avatar)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAvatar)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasNoAvatar)));

            if (old is not null)
                Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }

        public void ReleaseAvatar() => SetAvatar(null);
    }

    public abstract class DescriptionSegment
    {
    }

    public sealed class MarkdownSegment : DescriptionSegment
    {
        public MarkdownSegment(string markdown)
        {
            Markdown = markdown;
        }

        public string Markdown { get; }
    }

    public sealed class GallerySegment : DescriptionSegment, INotifyPropertyChanged, IDisposable
    {
        private readonly List<GallerySlideItem> _slides;
        private int _currentIndex;
        private bool _disposed;

        public GallerySegment(IEnumerable<(string Src, string Alt)> images)
        {
            _slides = images.Select(i => new GallerySlideItem(i.Src, i.Alt)).ToList();
            Dots = Enumerable.Range(0, _slides.Count)
                .Select(i => new GalleryDotItem(this, i, i == 0))
                .ToList();
        }

        public IReadOnlyList<GalleryDotItem> Dots { get; }

        public bool HasMultipleSlides => _slides.Count > 1;

        public Bitmap? CurrentImage => CurrentSlide?.Image;

        public bool HasNoImage => CurrentSlide?.Image is null;

        public string CurrentAlt => CurrentSlide?.Alt ?? string.Empty;

        public string CounterText => $"{_currentIndex + 1} / {_slides.Count}";

        public string StatusText
        {
            get
            {
                GallerySlideItem? slide = CurrentSlide;
                if (slide is null) return string.Empty;
                if (slide.Failed) return "Failed to load image";
                return slide.Image is null ? "Loading image..." : string.Empty;
            }
        }

        private GallerySlideItem? CurrentSlide =>
            _currentIndex >= 0 && _currentIndex < _slides.Count ? _slides[_currentIndex] : null;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Step(int delta, Func<string, CancellationToken, Task<Bitmap?>> imageLoader, CancellationToken ct)
        {
            if (_slides.Count <= 1)
                return;

            int next = (_currentIndex + delta + _slides.Count) % _slides.Count;
            SelectIndex(next, imageLoader, ct);
        }

        public void SelectIndex(int index, Func<string, CancellationToken, Task<Bitmap?>> imageLoader, CancellationToken ct)
        {
            if (index < 0 || index >= _slides.Count || index == _currentIndex)
                return;

            Dots[_currentIndex].IsActive = false;
            _currentIndex = index;
            Dots[_currentIndex].IsActive = true;

            NotifySlideChanged();
            _ = LoadSlideAsync(index, imageLoader, ct);
        }

        public async Task LoadSlideAsync(int index, Func<string, CancellationToken, Task<Bitmap?>> imageLoader, CancellationToken ct)
        {
            if (_disposed || index < 0 || index >= _slides.Count)
                return;

            GallerySlideItem slide = _slides[index];
            if (slide.Image is not null || slide.IsLoading || slide.Failed)
                return;

            slide.IsLoading = true;
            try
            {
                Bitmap? bitmap = await imageLoader(slide.Url, ct);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || ct.IsCancellationRequested)
                    {
                        if (bitmap is not null)
                            Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
                        return;
                    }

                    if (bitmap is null)
                    {
                        slide.Failed = true;
                    }
                    else
                    {
                        slide.Image = bitmap;
                        slide.Failed = false;
                    }

                    if (index == _currentIndex)
                        NotifySlideChanged();
                });
            }
            catch (OperationCanceledException)
            {
                // Ignorujemy anulowanie przy zmianie/zamknięciu strony
            }
            catch
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed)
                        return;

                    slide.Failed = true;
                    if (index == _currentIndex)
                        NotifySlideChanged();
                });
            }
            finally
            {
                slide.IsLoading = false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (GallerySlideItem slide in _slides)
            {
                Bitmap? bmp = slide.Image;
                slide.Image = null;
                if (bmp is not null)
                    Dispatcher.UIThread.Post(bmp.Dispose, DispatcherPriority.Background);
            }
        }

        private void NotifySlideChanged()
        {
            OnPropertyChanged(nameof(CurrentImage));
            OnPropertyChanged(nameof(HasNoImage));
            OnPropertyChanged(nameof(CurrentAlt));
            OnPropertyChanged(nameof(CounterText));
            OnPropertyChanged(nameof(StatusText));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed class GallerySlideItem
    {
        public GallerySlideItem(string url, string alt)
        {
            Url = url;
            Alt = alt;
        }

        public string Url { get; }
        public string Alt { get; }
        public Bitmap? Image { get; set; }
        public bool IsLoading { get; set; }
        public bool Failed { get; set; }
    }

    public sealed class GalleryDotItem : INotifyPropertyChanged
    {
        private static readonly IBrush ActiveBrush = SolidColorBrush.Parse("#FF961B");
        private static readonly IBrush InactiveBrush = SolidColorBrush.Parse("#40FFFFFF");

        private bool _isActive;

        public GalleryDotItem(GallerySegment owner, int index, bool isActive)
        {
            Owner = owner;
            Index = index;
            _isActive = isActive;
        }

        public GallerySegment Owner { get; }
        public int Index { get; }

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive == value)
                    return;

                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotWidth)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotBrush)));
            }
        }

        public double DotWidth => _isActive ? 22 : 8;
        public IBrush DotBrush => _isActive ? ActiveBrush : InactiveBrush;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public partial class Modpage : UserControl
    {
        private const string SiteBaseUrl = "https://exp.brmm.ovh";
        private const string BannerApiBaseUrl = "https://exp.brmm.ovh/api/banner";
        private const string UserIconApiBaseUrl = "https://exp.brmm.ovh/api/user/icon";
        private const string OrgIconCdnBaseUrl = "https://cdn.brmm.ovh/BRMM-Organisations";
        private const int ModIconDecodeWidth = 156;
        private const int AvatarDecodeWidth = 72;
        private const int GalleryDecodeWidth = 1280;
        private const long MaxRemoteImageBytes = 10 * 1024 * 1024;
        private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(7);

        private static readonly string DiskCacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BRMM", "Cache", "Images");

        private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private static readonly Regex HtmlImgRegex = new(
            @"<img\b[^>]*?>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AnySrcAttrRegex = new(
            @"\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)'|([^\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AnyAltAttrRegex = new(
            @"\balt\s*=\s*(?:""([^""]*)""|'([^']*)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlHrRegex = new(
            @"<hr\s*/?>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlBrRegex = new(
            @"<br\s*/?>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MarkdownImageRegex = new(
            @"!\[([^\]]*)\]\(([^)\r\n]+)\)",
            RegexOptions.Compiled);

        private static readonly Regex MarkdownGalleryImageRegex = new(
            @"!\[([^\]]*)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)",
            RegexOptions.Compiled);

        private static readonly Regex MarkdownImageLinkRegex = new(
            @"\[([^\]]*)\]\(((?:https?://|//|/)[^)\s]+?\.(?:png|jpe?g|webp|gif)(?:\?[^)\s]*)?)\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BareImageUrlRegex = new(
            @"https?://\S+?\.(?:png|jpe?g|webp|gif)(?:\?\S*)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InlineGalleryRegex = new(
            @"^(?:\[gallery\]|:::gallery)([\s\S]*?)(?:\[/gallery\]|:::)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private string[] _knownLinkTypes = Array.Empty<string>();
        private CancellationTokenSource? _iconCts;
        private CancellationTokenSource? _contributorsCts;
        private CancellationTokenSource? _descriptionCts;
        private Bitmap? _modIconBitmap;
        private Bitmap? _ownerAvatarBitmap;
        private List<ContributorItem> _memberItems = new();
        private List<ContributorItem> _betaTesterItems = new();
        private readonly List<GallerySegment> _activeGalleries = new();

        public event EventHandler<ModCard_v>? InstallRequested;

        public Modpage()
        {
            InitializeComponent();
            DataContextChanged += Modpage_DataContextChanged;
            InstallButton.Click += OnInstallClick;
        }

        public void SetAdditionalInfo(BrmmAdditionalInfo? info)
        {
            _knownLinkTypes = info?.Links ?? Array.Empty<string>();
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Launcher/1.0");
            return client;
        }

        private void OnInstallClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ModCard_v mod)
                InstallRequested?.Invoke(this, mod);
        }

        private async void OnLinkClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.Tag is not string rawUrl)
                return;

            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return;

            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(uri);
        }

        private void OnGalleryPrevClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not GallerySegment gallery || _descriptionCts is null)
                return;

            gallery.Step(-1, LoadGalleryBitmapAsync, _descriptionCts.Token);
        }

        private void OnGalleryNextClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not GallerySegment gallery || _descriptionCts is null)
                return;

            gallery.Step(1, LoadGalleryBitmapAsync, _descriptionCts.Token);
        }

        private void OnGalleryDotClick(object? sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not GalleryDotItem dot || _descriptionCts is null)
                return;

            dot.Owner.SelectIndex(dot.Index, LoadGalleryBitmapAsync, _descriptionCts.Token);
        }

        private static Task<Bitmap?> LoadGalleryBitmapAsync(string url, CancellationToken ct) =>
            LoadImageFromUrlOrCacheAsync(url, GalleryDecodeWidth, ct);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (DataContext is ModCard_v && ModIconImage.Source is null)
                ApplyModDataContext();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ClearModIcon();
            ClearContributors();
            ClearDescription();
        }

        private void Modpage_DataContextChanged(object? sender, EventArgs e)
        {
            ApplyModDataContext();
        }

        private void ApplyModDataContext()
        {
            string supportedVersionsDisplay = "-";
            string createdAtDisplay = "-";
            string tagsDisplay = string.Empty;
            string? descriptionMarkdown = null;

            ClearModIcon();

            if (DataContext is ModCard_v mod)
            {
                ModIconFallbackText.Text = GetInitials(mod.Name);
                supportedVersionsDisplay = BuildSupportedVersionsDisplay(mod.SupportedVersions);
                createdAtDisplay = CreatedAtDisplay(mod.CreatedAt);
                tagsDisplay = BuildTagsDisplay(mod.Tags);
                descriptionMarkdown = mod.DescriptionMarkdown;
                UpdateContributors(mod);
                UpdateLinks(mod.Links);

                string? rawId = !string.IsNullOrWhiteSpace(mod.PermamentUrl)
                    ? mod.PermamentUrl
                    : mod.Identifier;

                if (!string.IsNullOrWhiteSpace(rawId))
                {
                    string id = Uri.EscapeDataString(rawId);
                    string iconUrl = $"{BannerApiBaseUrl}/{id}/icon_image.webp";
                    _ = LoadModIconAsync(iconUrl);
                }
            }
            else
            {
                ModIconFallbackText.Text = "??";
                ClearContributors();
                UpdateLinks(null);
            }

            if (TagsDisplayText is not null)
            {
                TagsDisplayText.Text = tagsDisplay;
                TagsDisplayText.IsVisible = tagsDisplay.Length > 0;
            }

            SetDescriptionMarkdown(descriptionMarkdown);

            if (SupportedVersionsDisplayText is not null)
                SupportedVersionsDisplayText.Text = supportedVersionsDisplay;

            if (CreatedAtDisplayText is not null)
                CreatedAtDisplayText.Text = createdAtDisplay;
        }

        private void SetDescriptionMarkdown(string? rawMarkdown)
        {
            ClearDescription();

            var cts = new CancellationTokenSource();
            _descriptionCts = cts;

            List<DescriptionSegment> segments = ParseDescriptionSegments(rawMarkdown ?? string.Empty);

            if (DescriptionViewer is not null)
            {
                DescriptionViewer.Markdown = string.Empty;
                DescriptionViewer.IsVisible = false;
            }

            if (DescriptionBlocksList is not null)
            {
                DescriptionBlocksList.ItemsSource = segments;
                DescriptionBlocksList.IsVisible = segments.Count > 0;
            }

            foreach (GallerySegment gallery in segments.OfType<GallerySegment>())
            {
                _activeGalleries.Add(gallery);
                _ = gallery.LoadSlideAsync(0, LoadGalleryBitmapAsync, cts.Token);
            }
        }

        private void ClearDescription()
        {
            _descriptionCts?.Cancel();
            _descriptionCts?.Dispose();
            _descriptionCts = null;

            if (DescriptionBlocksList is not null)
            {
                DescriptionBlocksList.ItemsSource = null;
                DescriptionBlocksList.IsVisible = false;
            }

            foreach (GallerySegment gallery in _activeGalleries)
                gallery.Dispose();
            _activeGalleries.Clear();

            if (DescriptionViewer is not null)
                DescriptionViewer.Markdown = string.Empty;
        }

        private static List<DescriptionSegment> ParseDescriptionSegments(string raw)
        {
            var segments = new List<DescriptionSegment>();
            if (string.IsNullOrWhiteSpace(raw))
                return segments;

            var mdBuffer = new StringBuilder();
            var galleryBuffer = new List<string>();
            string[] lines = raw.Replace("\r\n", "\n").Split('\n');

            bool inCodeFence = false;
            bool inGallery = false;
            string galleryOpenTag = "[gallery]";

            void FlushMarkdown()
            {
                string block = mdBuffer.ToString().Trim();
                mdBuffer.Clear();
                if (string.IsNullOrWhiteSpace(block))
                    return;

                string prepared = PrepareDescriptionMarkdown(block);
                if (!string.IsNullOrWhiteSpace(prepared))
                    segments.Add(new MarkdownSegment(prepared));
            }

            foreach (string line in lines)
            {
                string trimmed = line.Trim();

                if (!inGallery &&
                    (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                     trimmed.StartsWith("~~~", StringComparison.Ordinal)))
                {
                    inCodeFence = !inCodeFence;
                    mdBuffer.AppendLine(line);
                    continue;
                }

                if (inCodeFence)
                {
                    mdBuffer.AppendLine(line);
                    continue;
                }

                if (!inGallery)
                {
                    Match inlineMatch = InlineGalleryRegex.Match(trimmed);
                    if (inlineMatch.Success)
                    {
                        List<(string Src, string Alt)> inlineImages = ExtractGalleryImages(inlineMatch.Groups[1].Value);
                        if (inlineImages.Count > 0)
                        {
                            FlushMarkdown();
                            segments.Add(new GallerySegment(inlineImages));
                            continue;
                        }
                    }

                    if (trimmed.Equals("[gallery]", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Equals(":::gallery", StringComparison.OrdinalIgnoreCase))
                    {
                        inGallery = true;
                        galleryOpenTag = trimmed;
                        galleryBuffer.Clear();
                        continue;
                    }

                    mdBuffer.AppendLine(line);
                    continue;
                }

                bool isCloseTag =
                    (galleryOpenTag.Equals("[gallery]", StringComparison.OrdinalIgnoreCase) &&
                     trimmed.Equals("[/gallery]", StringComparison.OrdinalIgnoreCase)) ||
                    (galleryOpenTag.Equals(":::gallery", StringComparison.OrdinalIgnoreCase) &&
                     trimmed.Equals(":::", StringComparison.OrdinalIgnoreCase));

                if (isCloseTag)
                {
                    inGallery = false;
                    string galleryRaw = string.Join('\n', galleryBuffer);
                    List<(string Src, string Alt)> images = ExtractGalleryImages(galleryRaw);

                    if (images.Count > 0)
                    {
                        FlushMarkdown();
                        segments.Add(new GallerySegment(images));
                    }
                    else
                    {
                        mdBuffer.AppendLine(galleryOpenTag);
                        foreach (string gLine in galleryBuffer)
                            mdBuffer.AppendLine(gLine);
                        mdBuffer.AppendLine(trimmed);
                    }

                    galleryBuffer.Clear();
                    continue;
                }

                galleryBuffer.Add(line);
            }

            if (inGallery)
            {
                mdBuffer.AppendLine(galleryOpenTag);
                foreach (string gLine in galleryBuffer)
                    mdBuffer.AppendLine(gLine);
            }

            FlushMarkdown();
            return segments;
        }

        private static List<(string Src, string Alt)> ExtractGalleryImages(string blockText)
        {
            var images = new List<(string Src, string Alt)>();
            var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string rawSrc, string rawAlt)
            {
                string decoded = WebUtility.HtmlDecode(rawSrc).Trim();
                string normalized = NormalizeMarkdownImageUrl(decoded);
                if (!Uri.TryCreate(normalized, UriKind.Absolute, out Uri? uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return;

                if (!seenUrls.Add(normalized))
                    return;

                string alt = WebUtility.HtmlDecode(rawAlt).Trim();
                images.Add((normalized, string.IsNullOrEmpty(alt) ? "Gallery image" : alt));
            }

            foreach (Match m in MarkdownGalleryImageRegex.Matches(blockText))
                TryAdd(m.Groups[2].Value, m.Groups[1].Value);

            foreach (Match m in HtmlImgRegex.Matches(blockText))
            {
                Match srcMatch = AnySrcAttrRegex.Match(m.Value);
                if (!srcMatch.Success)
                    continue;

                string src = srcMatch.Groups[1].Success ? srcMatch.Groups[1].Value
                    : srcMatch.Groups[2].Success ? srcMatch.Groups[2].Value
                    : srcMatch.Groups[3].Value;

                Match altMatch = AnyAltAttrRegex.Match(m.Value);
                string alt = altMatch.Success
                    ? (altMatch.Groups[1].Success ? altMatch.Groups[1].Value : altMatch.Groups[2].Value)
                    : "Gallery image";

                TryAdd(src, alt);
            }

            if (images.Count == 0)
            {
                foreach (Match m in MarkdownImageLinkRegex.Matches(blockText))
                    TryAdd(m.Groups[2].Value, m.Groups[1].Value);
            }

            if (images.Count == 0)
            {
                foreach (Match m in BareImageUrlRegex.Matches(blockText))
                    TryAdd(m.Value, "Gallery image");
            }

            return images;
        }

        private static string PrepareDescriptionMarkdown(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            // Zachowujemy bloki kodu (``` / ~~~) bez modyfikacji HTML wewnątrz
            string[] lines = raw.Replace("\r\n", "\n").Split('\n');
            var result = new StringBuilder(raw.Length);
            var textChunk = new StringBuilder();
            bool inCodeFence = false;

            string TransformChunk(string chunk)
            {
                if (string.IsNullOrEmpty(chunk))
                    return string.Empty;

                string text = HtmlImgRegex.Replace(chunk, match =>
                {
                    Match srcMatch = AnySrcAttrRegex.Match(match.Value);
                    if (!srcMatch.Success)
                        return match.Value;

                    string src = srcMatch.Groups[1].Success ? srcMatch.Groups[1].Value
                        : srcMatch.Groups[2].Success ? srcMatch.Groups[2].Value
                        : srcMatch.Groups[3].Value;

                    Match altMatch = AnyAltAttrRegex.Match(match.Value);
                    string alt = altMatch.Success
                        ? WebUtility.HtmlDecode(altMatch.Groups[1].Success ? altMatch.Groups[1].Value : altMatch.Groups[2].Value)
                            .Replace("[", string.Empty)
                            .Replace("]", string.Empty)
                            .Trim()
                        : "image";

                    if (string.IsNullOrEmpty(alt))
                        alt = "image";

                    return $"\n\n![{alt}]({NormalizeMarkdownImageUrl(WebUtility.HtmlDecode(src))})\n\n";
                });

                text = HtmlHrRegex.Replace(text, "\n\n---\n\n");
                text = HtmlBrRegex.Replace(text, "  \n");
                text = MarkdownImageHelper.ToMarkdownImages(text);
                text = MarkdownImageRegex.Replace(text, match =>
                {
                    string alt = match.Groups[1].Value;
                    string url = NormalizeMarkdownImageUrl(match.Groups[2].Value);
                    return $"![{alt}]({url})";
                });

                return text;
            }

            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                    trimmed.StartsWith("~~~", StringComparison.Ordinal))
                {
                    if (!inCodeFence)
                    {
                        result.Append(TransformChunk(textChunk.ToString()));
                        textChunk.Clear();
                        inCodeFence = true;
                        result.AppendLine(line);
                    }
                    else
                    {
                        inCodeFence = false;
                        result.AppendLine(line);
                    }
                    continue;
                }

                if (inCodeFence)
                    result.AppendLine(line);
                else
                    textChunk.AppendLine(line);
            }

            if (textChunk.Length > 0)
                result.Append(TransformChunk(textChunk.ToString()));

            return result.ToString().Trim();
        }

        private static string NormalizeMarkdownImageUrl(string rawUrl)
        {
            string url = rawUrl.Trim();
            if (url.StartsWith("//"))
                url = "https:" + url;
            else if (url.StartsWith('/'))
                url = SiteBaseUrl + url;

            return url
                .Replace(" ", "%20")
                .Replace("(", "%28")
                .Replace(")", "%29");
        }

        private void UpdateLinks(string[]? links)
        {
            if (LinksList is null)
                return;

            var items = (links ?? Array.Empty<string>())
                .Where(url => !string.IsNullOrWhiteSpace(url) &&
                              Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) &&
                              (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                .Select(url => new ModLinkItem(url.Trim(), _knownLinkTypes))
                .ToList();

            LinksList.ItemsSource = items;
            LinksList.IsVisible = items.Count > 0;
        }

        private async Task LoadModIconAsync(string url)
        {
            var cts = new CancellationTokenSource();
            _iconCts = cts;

            Bitmap? bitmap = await LoadImageFromUrlOrCacheAsync(url, ModIconDecodeWidth, cts.Token);
            if (cts.IsCancellationRequested || _iconCts != cts)
            {
                if (bitmap is not null)
                    Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
                return;
            }

            if (bitmap is null)
                return;

            Bitmap? old = _modIconBitmap;
            _modIconBitmap = bitmap;
            ModIconImage.Source = bitmap;
            ModIconImage.IsVisible = true;
            ModIconFallbackText.IsVisible = false;

            if (old is not null)
                Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }

        private void ClearModIcon()
        {
            _iconCts?.Cancel();
            _iconCts?.Dispose();
            _iconCts = null;

            ModIconImage.Source = null;
            ModIconImage.IsVisible = false;
            ModIconFallbackText.IsVisible = true;

            Bitmap? old = _modIconBitmap;
            _modIconBitmap = null;
            if (old is not null)
                Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }

        private void UpdateContributors(ModCard_v mod)
        {
            ClearContributors();

            var cts = new CancellationTokenSource();
            _contributorsCts = cts;

            BrmmContributor? owner = mod.Owner;

            if (owner is not null && !string.IsNullOrWhiteSpace(owner.Username))
            {
                OwnerNameText.Text = owner.Username;
                OwnerInitialText.Text = GetInitials(owner.Username);
                OwnerSection.IsVisible = true;

                if (!string.IsNullOrWhiteSpace(owner.Id))
                    _ = LoadOwnerAvatarAsync(BuildUserAvatarUrl(owner, mod.OrganizationId), cts);
            }

            _memberItems = BuildContributorList(mod.Members, exclude: owner, organizationId: mod.OrganizationId);
            MembersList.ItemsSource = _memberItems;
            MembersSection.IsVisible = _memberItems.Count > 0;

            _betaTesterItems = BuildContributorList(mod.BetaTesters, organizationId: mod.OrganizationId);
            BetaTestersList.ItemsSource = _betaTesterItems;
            BetaTestersSection.IsVisible = _betaTesterItems.Count > 0;

            foreach (ContributorItem item in _memberItems)
            {
                if (!string.IsNullOrWhiteSpace(item.AvatarUrl))
                    _ = LoadContributorAvatarAsync(item, cts);
            }

            foreach (ContributorItem item in _betaTesterItems)
            {
                if (!string.IsNullOrWhiteSpace(item.AvatarUrl))
                    _ = LoadContributorAvatarAsync(item, cts);
            }
        }

        private async Task LoadOwnerAvatarAsync(string url, CancellationTokenSource cts)
        {
            Bitmap? bitmap = await LoadImageFromUrlOrCacheAsync(url, AvatarDecodeWidth, cts.Token);
            if (cts.IsCancellationRequested || _contributorsCts != cts)
            {
                if (bitmap is not null)
                    Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
                return;
            }

            if (bitmap is null)
                return;

            Bitmap? old = _ownerAvatarBitmap;
            _ownerAvatarBitmap = bitmap;
            OwnerAvatarImage.Source = bitmap;
            OwnerAvatarImage.IsVisible = true;
            OwnerInitialText.IsVisible = false;

            if (old is not null)
                Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }

        private async Task LoadContributorAvatarAsync(ContributorItem item, CancellationTokenSource cts)
        {
            Bitmap? bitmap = await LoadImageFromUrlOrCacheAsync(item.AvatarUrl!, AvatarDecodeWidth, cts.Token);
            if (cts.IsCancellationRequested || _contributorsCts != cts)
            {
                if (bitmap is not null)
                    Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
                return;
            }

            if (bitmap is not null)
                item.SetAvatar(bitmap);
        }

        private void ClearContributors()
        {
            _contributorsCts?.Cancel();
            _contributorsCts?.Dispose();
            _contributorsCts = null;

            OwnerNameText.Text = string.Empty;
            OwnerInitialText.Text = "??";
            OwnerAvatarImage.Source = null;
            OwnerAvatarImage.IsVisible = false;
            OwnerInitialText.IsVisible = true;
            OwnerSection.IsVisible = false;

            Bitmap? oldOwnerAvatar = _ownerAvatarBitmap;
            _ownerAvatarBitmap = null;
            if (oldOwnerAvatar is not null)
                Dispatcher.UIThread.Post(oldOwnerAvatar.Dispose, DispatcherPriority.Background);

            MembersList.ItemsSource = null;
            MembersSection.IsVisible = false;
            foreach (ContributorItem item in _memberItems)
                item.ReleaseAvatar();
            _memberItems.Clear();

            BetaTestersList.ItemsSource = null;
            BetaTestersSection.IsVisible = false;
            foreach (ContributorItem item in _betaTesterItems)
                item.ReleaseAvatar();
            _betaTesterItems.Clear();
        }

        private static string BuildUserAvatarUrl(BrmmContributor contributor, string? organizationId = null)
        {
            string encodedId = Uri.EscapeDataString(contributor.Id!);
            bool isOrganisation = contributor.SupportTier == -10 ||
                                  (!string.IsNullOrWhiteSpace(organizationId) &&
                                   string.Equals(organizationId, contributor.Id, StringComparison.OrdinalIgnoreCase));

            return isOrganisation
                ? $"{OrgIconCdnBaseUrl}/{encodedId}.webp"
                : $"{UserIconApiBaseUrl}/{encodedId}.webp";
        }

        private static List<ContributorItem> BuildContributorList(
            IEnumerable<BrmmContributor>? source,
            BrmmContributor? exclude = null,
            string? organizationId = null)
        {
            var result = new List<ContributorItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (source is null)
                return result;

            foreach (BrmmContributor contributor in source)
            {
                if (contributor is null || string.IsNullOrWhiteSpace(contributor.Username))
                    continue;

                if (exclude is not null && IsSameContributor(contributor, exclude))
                    continue;

                string key = !string.IsNullOrWhiteSpace(contributor.Id)
                    ? $"id:{contributor.Id}"
                    : $"name:{contributor.Username}";

                if (!seen.Add(key))
                    continue;

                string? avatarUrl = !string.IsNullOrWhiteSpace(contributor.Id)
                    ? BuildUserAvatarUrl(contributor, organizationId)
                    : null;

                result.Add(new ContributorItem(contributor, avatarUrl));
            }

            return result;
        }

        private static bool IsSameContributor(BrmmContributor a, BrmmContributor b)
        {
            if (!string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(b.Id))
                return string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(a.Username) && !string.IsNullOrWhiteSpace(b.Username))
                return string.Equals(a.Username, b.Username, StringComparison.OrdinalIgnoreCase);

            return false;
        }

        public static string GetInitials(string? name)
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

        private static string BuildTagsDisplay(string[]? tags)
        {
            var clean = (tags ?? Array.Empty<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToList();

            return clean.Count == 0
                ? string.Empty
                : "# " + string.Join(" | ", clean);
        }

        private static string CreatedAtDisplay(DateTime? createdAt)
        {
            if (createdAt is not DateTime created)
                return string.Empty;

            var utcTime = created.Kind == DateTimeKind.Utc
                ? created
                : created.ToUniversalTime();

            var span = DateTime.UtcNow - utcTime;
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;

            if (span.TotalSeconds < 60)
                return "just now";
            if (span.TotalMinutes < 60)
                return $"{(int)span.TotalMinutes} minutes ago";
            if (span.TotalHours < 24)
                return $"{(int)span.TotalHours} hours ago";
            if (span.TotalDays < 30)
                return $"{(int)span.TotalDays} days ago";
            if (span.TotalDays < 365)
                return $"{(int)(span.TotalDays / 30)} months ago";

            return $"{(int)(span.TotalDays / 365)} years ago";
        }

        private static string BuildSupportedVersionsDisplay(string[]? supportedVersions)
        {
            var items = (supportedVersions ?? Array.Empty<string>())
                .SelectMany(v => (v ?? string.Empty).Split(new[] { ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (items.Count == 0)
                return "-";

            if (items.Any(v =>
                    v.Contains("Latest", StringComparison.OrdinalIgnoreCase) ||
                    v.Contains("Leatest", StringComparison.OrdinalIgnoreCase)))
            {
                return "Latest";
            }

            return string.Join(" - ", items);
        }

        private static async Task<Bitmap?> LoadImageFromUrlOrCacheAsync(string url, int decodeWidth, CancellationToken ct)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return null;

                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
                string diskPath = Path.Combine(DiskCacheDirectory, hash + ".img");

                if (File.Exists(diskPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(diskPath) <= DiskCacheTtl)
                {
                    Bitmap? fromDisk = await Task.Run(() => DecodeFile(diskPath, decodeWidth), ct);
                    if (fromDisk is not null)
                        return fromDisk;

                    TryDeleteFile(diskPath);
                }

                using HttpResponseMessage response = await SharedHttpClient.GetAsync(
                    uri, HttpCompletionOption.ResponseHeadersRead, ct);

                if (!response.IsSuccessStatusCode)
                    return null;

                string? mediaType = response.Content.Headers.ContentType?.MediaType;
                if (mediaType is not null &&
                    !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Equals("binary/octet-stream", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (response.Content.Headers.ContentLength is > MaxRemoteImageBytes)
                    return null;

                Directory.CreateDirectory(DiskCacheDirectory);
                string tempPath = diskPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

                try
                {
                    long totalRead = 0;
                    await using (Stream networkStream = await response.Content.ReadAsStreamAsync(ct))
                    await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
                    {
                        byte[] buffer = new byte[16 * 1024];
                        int read;
                        while ((read = await networkStream.ReadAsync(buffer, ct)) > 0)
                        {
                            totalRead += read;
                            if (totalRead > MaxRemoteImageBytes)
                                break;
                            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                    }

                    if (totalRead < 12 || totalRead > MaxRemoteImageBytes)
                    {
                        TryDeleteFile(tempPath);
                        return null;
                    }

                    File.Move(tempPath, diskPath, overwrite: true);
                }
                catch
                {
                    TryDeleteFile(tempPath);
                    return null;
                }

                Bitmap? bitmap = await Task.Run(() => DecodeFile(diskPath, decodeWidth), ct);
                if (bitmap is null)
                    TryDeleteFile(diskPath);

                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap? DecodeFile(string path, int decodeWidth)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Span<byte> header = stackalloc byte[12];
                int read = stream.Read(header);
                if (read < 12 || !IsSupportedImage(header[..read]))
                    return null;

                stream.Position = 0;
                try
                {
                    return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.MediumQuality);
                }
                catch
                {
                    stream.Position = 0;
                    return new Bitmap(stream);
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool IsSupportedImage(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12)
                return false;

            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;
            if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8') return true;
            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return true;
            if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return true;
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00) return true;

            return false;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }
}