using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BRMM_Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Models
{
    public partial class ModCard : UserControl
    {
        private const string BannerApiBaseUrl = "https://exp.brmm.ovh/api/banner";
        private const int IconDecodeWidth = 128;
        private const int BannerDecodeWidth = 600;
        private const double ViewportPreloadMargin = 100;
        private const long MaxRemoteImageBytes = 10 * 1024 * 1024;
        private const long MaxMemoryCacheBytes = 12L * 1024 * 1024; // 12 MB hard cap
        private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(7);

        private static readonly string DiskCacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BRMM", "Cache", "Images");

        private static readonly HttpClient SharedHttpClient = CreateHttpClient();
        private static readonly SemaphoreSlim DownloadLimiter = new(4, 4);

        // Cache & deduplication state (all guarded by CacheLock)
        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, LinkedListNode<CacheEntry>> MemoryCache = new();
        private static readonly LinkedList<CacheEntry> CacheLru = new();
        private static readonly Dictionary<string, InFlightEntry> InFlight = new();
        private static readonly HashSet<string> FailedKeys = new();
        private static long _cachedBytes;
        private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
        public static readonly RoutedEvent<RoutedEventArgs> InstallRequestedEvent =
            RoutedEvent.Register<ModCard, RoutedEventArgs>(nameof(InstallRequested), RoutingStrategies.Bubble);

        public static readonly RoutedEvent<RoutedEventArgs> DetailsRequestedEvent =
            RoutedEvent.Register<ModCard, RoutedEventArgs>(nameof(DetailsRequested), RoutingStrategies.Bubble);

        public event EventHandler<RoutedEventArgs>? InstallRequested
        {
            add => AddHandler(InstallRequestedEvent, value);
            remove => RemoveHandler(InstallRequestedEvent, value);
        }

        public event EventHandler<RoutedEventArgs>? DetailsRequested
        {
            add => AddHandler(DetailsRequestedEvent, value);
            remove => RemoveHandler(DetailsRequestedEvent, value);
        }

        private CancellationTokenSource? _iconCts;
        private CancellationTokenSource? _bannerCts;
        private CacheEntry? _iconEntry;
        private CacheEntry? _bannerEntry;
        private string? _pendingIconSource;
        private string? _pendingBannerSource;
        private string? _currentIconKey;
        private string? _currentBannerKey;
        private bool _isNearViewport;

        private sealed class CacheEntry
        {
            public string Key { get; }
            public Bitmap Bitmap { get; }
            public long EstimatedBytes { get; }
            public int RefCount { get; set; }
            public bool DisposeScheduled { get; set; }

            public CacheEntry(string key, Bitmap bitmap, long estimatedBytes)
            {
                Key = key;
                Bitmap = bitmap;
                EstimatedBytes = estimatedBytes;
            }
        }

        private sealed class InFlightEntry
        {
            public Task<CacheEntry?> Task { get; init; } = null!;
            public int Waiters { get; set; }
        }

        private static bool IsLocalModpack(ModCard_v mod) =>
            mod.IsModpack && string.IsNullOrWhiteSpace(mod.PermamentUrl);

        public ModCard()
        {
            InitializeComponent();
            EffectiveViewportChanged += OnEffectiveViewportChanged;

            InstallButton.Click += (_, _) => RaiseEvent(new RoutedEventArgs(InstallRequestedEvent, this));
            DetailsButton.Click += (_, _) => RaiseEvent(new RoutedEventArgs(DetailsRequestedEvent, this));
            AuthorLinkText.PointerPressed += OnAuthorLinkPointerPressed;
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                MaxConnectionsPerServer = 4
            };

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Launcher/1.0");
            return client;
        }

        private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
        {
            bool hasViewport = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0;
            bool near = hasViewport &&
                        Bounds.Width > 0 &&
                        Bounds.Height > 0 &&
                        IsEffectivelyVisible &&
                        e.EffectiveViewport.Inflate(ViewportPreloadMargin).Intersects(new Rect(Bounds.Size));

            if (near == _isNearViewport)
                return;

            _isNearViewport = near;

            if (DevLog.IsVerbose && DataContext is ModCard_v mod)
                DevLog.Verbose($"[IMG VP] '{mod.Name}' near={near} (bounds={Bounds.Width:0}x{Bounds.Height:0})");

            if (near)
            {
                if (!string.IsNullOrWhiteSpace(_pendingIconSource))
                    _ = LoadPendingIconAsync(_pendingIconSource);

                if (!string.IsNullOrWhiteSpace(_pendingBannerSource))
                    _ = LoadPendingBannerAsync(_pendingBannerSource);
            }
            else
            {
                ReleaseIconVisual();
                ReleaseBannerVisual();
            }
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            if (DataContext is ModCard_v mod)
            {
                IconFallbackText.Text = GetInitials(mod.Name);
                TagsList.ItemsSource = BuildDisplayTags(mod);
                UpdateLastUpdatedDisplay(mod);

                ClearIcon();
                ClearBanner();

                AuthorLinkText.Cursor = !IsLocalModpack(mod) && mod.Owner is not null
                    ? HandCursor
                    : Cursor.Default;

                if (mod.IsModpack)
                {
                    InstallButtonText.Text = "Download";

                    if (string.IsNullOrWhiteSpace(mod.PermamentUrl))
                        return;
                }
                else
                {
                    InstallButtonText.Text = "Install";
                }

                if (!string.IsNullOrWhiteSpace(mod.PermamentUrl))
                {
                    string id = Uri.EscapeDataString(mod.PermamentUrl);
                    _ = SetBannerAsync($"{BannerApiBaseUrl}/{id}/banner_image.webp");
                    _ = SetIconAsync($"{BannerApiBaseUrl}/{id}/icon_image.webp");
                }
                else
                {
                    DevLog.Verbose($"[IMG] '{mod.Name}' has no PermamentUrl; using fallback initials.");
                }
            }
            else
            {
                if (DataContext is not null)
                    DevLog.Warn($"[MODCARD] Unexpected DataContext type: {DataContext.GetType().Name}");

                TagsList.ItemsSource = null;
                UpdateLastUpdatedDisplay(null);
                AuthorLinkText.Cursor = Cursor.Default;
                ClearIcon();
                ClearBanner();
            }
        }

        private static List<string> BuildDisplayTags(ModCard_v mod)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (mod.Tags is { Length: > 0 } tags)
            {
                for (int i = 0; i < tags.Length; i++)
                {
                    string? raw = tags[i];
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;

                    string trimmed = raw.Trim();
                    if (trimmed.Contains("Latest", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains("Leatest", StringComparison.OrdinalIgnoreCase))
                    {
                        trimmed = "Latest";
                    }

                    if (seen.Add(trimmed))
                        result.Add(trimmed);
                }
            }

            string? versionTag = BuildSupportedVersionTag(mod.SupportedVersions);
            if (!string.IsNullOrWhiteSpace(versionTag) && seen.Add(versionTag))
                result.Add(versionTag);

            return result;
        }

        private static string? BuildSupportedVersionTag(string[]? supportedVersions)
        {
            if (supportedVersions is null || supportedVersions.Length == 0)
                return null;

            var items = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < supportedVersions.Length; i++)
            {
                string? raw = supportedVersions[i];
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string[] parts = raw.Split(new[] { ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int j = 0; j < parts.Length; j++)
                {
                    string trimmed = parts[j].Trim();
                    if (trimmed.Length == 0)
                        continue;

                    if (trimmed.Contains("Latest", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains("Leatest", StringComparison.OrdinalIgnoreCase))
                    {
                        return "Latest";
                    }

                    if (seen.Add(trimmed))
                        items.Add(trimmed);
                }
            }

            if (items.Count == 0)
                return null;

            return items.Count == 1
                ? items[0]
                : $"{items[0]}-{items[^1]}";
        }

        private void UpdateLastUpdatedDisplay(ModCard_v? mod)
        {
            DateTime? updatedUtc = mod is null ? null : ResolveLastUpdatedUtc(mod);

            if (updatedUtc is DateTime utc)
            {
                LastUpdatedText.Text = FormatLastUpdated(utc);
                ToolTip.SetTip(LastUpdatedPanel, $"Last updated: {utc.ToLocalTime():dd.MM.yyyy HH:mm}");
                LastUpdatedPanel.IsVisible = true;
            }
            else
            {
                LastUpdatedText.Text = string.Empty;
                ToolTip.SetTip(LastUpdatedPanel, null);
                LastUpdatedPanel.IsVisible = false;
            }
        }

        private static DateTime? ResolveLastUpdatedUtc(ModCard_v mod)
        {
            DateTime? latestPublic = null;
            DateTime? latestAny = null;

            if (mod.Versions is { Length: > 0 } versions)
            {
                for (int i = 0; i < versions.Length; i++)
                {
                    ModVersionInfo? version = versions[i];
                    if (version is null || !IsValidTimestamp(version.UpdatedAt))
                        continue;

                    DateTime utc = NormalizeUtc(version.UpdatedAt!.Value);
                    if (latestAny is null || utc > latestAny.Value)
                        latestAny = utc;

                    if (version.Type != 2 && (latestPublic is null || utc > latestPublic.Value))
                        latestPublic = utc;
                }
            }

            if (latestPublic.HasValue)
                return latestPublic;

            if (latestAny.HasValue)
                return latestAny;

            return IsValidTimestamp(mod.CreatedAt)
                ? NormalizeUtc(mod.CreatedAt!.Value)
                : null;
        }

        private static bool IsValidTimestamp(DateTime? dt) =>
            dt.HasValue && dt.Value.Year >= 2020;

        private static DateTime NormalizeUtc(DateTime dt) =>
            dt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                : dt.ToUniversalTime();

        private static string FormatLastUpdated(DateTime utc)
        {
            TimeSpan span = DateTime.UtcNow - utc;
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;

            if (span.TotalSeconds < 60)
                return "just now";
            if (span.TotalMinutes < 60)
            {
                int mins = (int)span.TotalMinutes;
                return mins == 1 ? "1 min ago" : $"{mins} mins ago";
            }
            if (span.TotalHours < 24)
            {
                int hours = (int)span.TotalHours;
                return hours == 1 ? "1 hour ago" : $"{hours} hours ago";
            }
            if (span.TotalDays < 30)
            {
                int days = (int)span.TotalDays;
                return days == 1 ? "1 day ago" : $"{days} days ago";
            }
            if (span.TotalDays < 365)
            {
                int months = Math.Max(1, (int)(span.TotalDays / 30));
                return months == 1 ? "1 month ago" : $"{months} months ago";
            }

            int years = Math.Max(1, (int)(span.TotalDays / 365));
            return years == 1 ? "1 year ago" : $"{years} years ago";
        }

        private void OnAuthorLinkPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;

            if (DataContext is not ModCard_v mod || IsLocalModpack(mod) || mod.Owner is null)
                return;

            string id = $"{mod.Owner.Id}";
            if (string.IsNullOrWhiteSpace(id))
                return;

            string encodedId = Uri.EscapeDataString(id);
            string url = mod.Owner.SupportTier == -10
                ? $"https://exp.brmm.ovh/profile?orgid={encodedId}"
                : $"https://exp.brmm.ovh/profile?id={encodedId}";

            e.Handled = true;
            OpenUrl(url);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DevLog.Warn($"[MODCARD] Failed to open profile URL '{url}': {ex.Message}");
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _isNearViewport = false;
            ClearIcon();
            ClearBanner();
        }

        public Task SetIconAsync(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                ClearIcon();
                return Task.CompletedTask;
            }

            _pendingIconSource = source;
            return _isNearViewport ? LoadPendingIconAsync(source) : Task.CompletedTask;
        }

        public Task SetBannerAsync(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                ClearBanner();
                return Task.CompletedTask;
            }

            _pendingBannerSource = source;
            return _isNearViewport ? LoadPendingBannerAsync(source) : Task.CompletedTask;
        }

        private async Task LoadPendingIconAsync(string source)
        {
            string cacheKey = MakeCacheKey(source, IconDecodeWidth);
            if (_currentIconKey == cacheKey && _iconEntry is not null)
                return;

            ReleaseIconVisual();
            _currentIconKey = cacheKey;

            if (TryAcquireCachedEntry(cacheKey, out CacheEntry? cached))
            {
                ApplyIcon(cached);
                return;
            }

            var cts = new CancellationTokenSource();
            _iconCts = cts;

            CacheEntry? entry = await LoadImageCachedAsync(source, cacheKey, IconDecodeWidth);
            if (entry is null)
            {
                if (_iconCts == cts && _currentIconKey == cacheKey)
                    ReleaseIconVisual();
                return;
            }

            if (cts.IsCancellationRequested || _iconCts != cts || _currentIconKey != cacheKey || !_isNearViewport)
            {
                DevLog.Verbose($"[IMG] Discarded late icon decode (scrolled/canceled): {ShortenSource(source)}");
                ReleaseEntry(entry);
                return;
            }

            ApplyIcon(entry);
        }

        private async Task LoadPendingBannerAsync(string source)
        {
            string cacheKey = MakeCacheKey(source, BannerDecodeWidth);
            if (_currentBannerKey == cacheKey && _bannerEntry is not null)
                return;

            ReleaseBannerVisual();
            _currentBannerKey = cacheKey;

            if (TryAcquireCachedEntry(cacheKey, out CacheEntry? cached))
            {
                ApplyBanner(cached);
                return;
            }

            var cts = new CancellationTokenSource();
            _bannerCts = cts;

            CacheEntry? entry = await LoadImageCachedAsync(source, cacheKey, BannerDecodeWidth);
            if (entry is null)
            {
                if (_bannerCts == cts && _currentBannerKey == cacheKey)
                    ReleaseBannerVisual();
                return;
            }

            if (cts.IsCancellationRequested || _bannerCts != cts || _currentBannerKey != cacheKey || !_isNearViewport)
            {
                DevLog.Verbose($"[IMG] Discarded late banner decode (scrolled/canceled): {ShortenSource(source)}");
                ReleaseEntry(entry);
                return;
            }

            ApplyBanner(entry);
        }

        private void ApplyIcon(CacheEntry entry)
        {
            _iconEntry = entry;
            IconImage.Source = entry.Bitmap;
            IconImage.IsVisible = true;
            IconFallbackText.IsVisible = false;
        }

        private void ApplyBanner(CacheEntry entry)
        {
            _bannerEntry = entry;
            BannerImage.Source = entry.Bitmap;
            BannerImage.IsVisible = true;
        }

        private void ClearIcon()
        {
            _pendingIconSource = null;
            ReleaseIconVisual();
        }

        private void ClearBanner()
        {
            _pendingBannerSource = null;
            ReleaseBannerVisual();
        }

        private void ReleaseIconVisual()
        {
            _iconCts?.Cancel();
            _iconCts?.Dispose();
            _iconCts = null;
            _currentIconKey = null;

            IconImage.Source = null;
            IconImage.IsVisible = false;
            IconFallbackText.IsVisible = true;

            CacheEntry? old = _iconEntry;
            _iconEntry = null;
            if (old is not null)
                ReleaseEntry(old);
        }

        private void ReleaseBannerVisual()
        {
            _bannerCts?.Cancel();
            _bannerCts?.Dispose();
            _bannerCts = null;
            _currentBannerKey = null;

            BannerImage.Source = null;
            BannerImage.IsVisible = false;

            CacheEntry? old = _bannerEntry;
            _bannerEntry = null;
            if (old is not null)
                ReleaseEntry(old);
        }

        public static void ClearFailedImageCache()
        {
            int count;
            lock (CacheLock)
            {
                count = FailedKeys.Count;
                FailedKeys.Clear();
            }

            if (count > 0)
                DevLog.Info($"[IMG] Cleared {count} failed image cache key(s).");
        }

        private static bool TryAcquireCachedEntry(string cacheKey, out CacheEntry entry)
        {
            lock (CacheLock)
            {
                if (MemoryCache.TryGetValue(cacheKey, out var node))
                {
                    CacheLru.Remove(node);
                    CacheLru.AddFirst(node);
                    node.Value.RefCount++;
                    entry = node.Value;
                    return true;
                }
            }

            entry = null!;
            return false;
        }

        private static void ReleaseEntry(CacheEntry entry)
        {
            Bitmap? toDispose = null;
            lock (CacheLock)
            {
                entry.RefCount--;
                if (entry.RefCount <= 0 && !entry.DisposeScheduled)
                {
                    entry.DisposeScheduled = true;
                    toDispose = entry.Bitmap;
                }
            }

            if (toDispose is not null)
                ScheduleDispose(toDispose);
        }

        private static void ScheduleDispose(Bitmap bitmap)
        {
            Dispatcher.UIThread.Post(bitmap.Dispose, DispatcherPriority.Background);
        }

        private static Task<CacheEntry?> LoadImageCachedAsync(string source, string cacheKey, int decodeWidth)
        {
            lock (CacheLock)
            {
                if (MemoryCache.TryGetValue(cacheKey, out var node))
                {
                    CacheLru.Remove(node);
                    CacheLru.AddFirst(node);
                    node.Value.RefCount++;
                    return Task.FromResult<CacheEntry?>(node.Value);
                }

                if (FailedKeys.Contains(cacheKey))
                {
                    DevLog.Verbose($"[IMG] Skipping cached failure: {ShortenSource(source)}");
                    return Task.FromResult<CacheEntry?>(null);
                }

                if (InFlight.TryGetValue(cacheKey, out var existingFlight))
                {
                    existingFlight.Waiters++;
                    return existingFlight.Task;
                }

                var flight = new InFlightEntry
                {
                    Waiters = 1,
                    Task = FetchDecodeAndCacheAsync(source, cacheKey, decodeWidth)
                };
                InFlight[cacheKey] = flight;
                return flight.Task;
            }
        }

        private static async Task<CacheEntry?> FetchDecodeAndCacheAsync(string source, string cacheKey, int decodeWidth)
        {
            Bitmap? bitmap = null;
            long fileBytes = 0;
            try
            {
                (bitmap, fileBytes) = await LoadImageCoreAsync(source, decodeWidth);
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"[IMG FAIL] Failed loading '{ShortenSource(source)}'");
            }

            List<Bitmap>? toDispose = null;
            CacheEntry? resultEntry = null;
            long cachedBytesSnapshot = 0;
            int cacheCountSnapshot = 0;
            int pixelW = 0;
            int pixelH = 0;
            bool oversizedForCache = false;
            long estimatedBytes = 0;

            lock (CacheLock)
            {
                int waiters = 0;
                if (InFlight.TryGetValue(cacheKey, out var flight))
                {
                    waiters = flight.Waiters;
                    InFlight.Remove(cacheKey);
                }

                if (bitmap is not null)
                {
                    pixelW = bitmap.PixelSize.Width;
                    pixelH = bitmap.PixelSize.Height;
                    estimatedBytes = Math.Max(1L, (long)pixelW * pixelH * 4L);
                    resultEntry = new CacheEntry(cacheKey, bitmap, estimatedBytes)
                    {
                        RefCount = waiters
                    };

                    oversizedForCache = estimatedBytes > MaxMemoryCacheBytes;
                    toDispose = PutCachedBitmapLocked(resultEntry);

                    if (resultEntry.RefCount <= 0 && !resultEntry.DisposeScheduled)
                    {
                        resultEntry.DisposeScheduled = true;
                        toDispose ??= new List<Bitmap>(1);
                        toDispose.Add(resultEntry.Bitmap);
                    }

                    cachedBytesSnapshot = _cachedBytes;
                    cacheCountSnapshot = MemoryCache.Count;
                }
                else
                {
                    FailedKeys.Add(cacheKey);
                }
            }

            if (toDispose is not null)
            {
                if (DevLog.IsVerbose)
                    DevLog.Verbose($"[IMG LRU] Evicted/disposed {toDispose.Count} bitmap(s).");

                foreach (Bitmap oldBitmap in toDispose)
                    ScheduleDispose(oldBitmap);
            }

            if (oversizedForCache)
                DevLog.Warn($"[IMG] Bitmap ({estimatedBytes / 1024} KB) exceeds {MaxMemoryCacheBytes / (1024 * 1024)} MB cache limit: {ShortenSource(source)}");

            if (resultEntry is not null && DevLog.IsVerbose)
            {
                using var proc = Process.GetCurrentProcess();
                DevLog.Verbose(
                    $"[MEM] {pixelW}x{pixelH} ({fileBytes / 1024} KB) | " +
                    $"Cache={cachedBytesSnapshot / 1024 / 1024} MB ({cacheCountSnapshot} imgs), " +
                    $"Managed={GC.GetTotalMemory(false) / 1024 / 1024} MB (G2={GC.CollectionCount(2)}), " +
                    $"WorkingSet={proc.WorkingSet64 / 1024 / 1024} MB | {ShortenSource(source)}");
            }
            else if (resultEntry is null)
            {
                DevLog.Warn($"[IMG] Image marked as failed: {ShortenSource(source)}");
            }

            return resultEntry;
        }

        private static List<Bitmap>? PutCachedBitmapLocked(CacheEntry entry)
        {
            if (entry.EstimatedBytes > MaxMemoryCacheBytes)
                return null;

            List<Bitmap>? evicted = null;

            if (MemoryCache.TryGetValue(entry.Key, out var existing))
            {
                _cachedBytes -= existing.Value.EstimatedBytes;
                CacheLru.Remove(existing);
                MemoryCache.Remove(entry.Key);

                existing.Value.RefCount--;
                if (existing.Value.RefCount <= 0 && !existing.Value.DisposeScheduled)
                {
                    existing.Value.DisposeScheduled = true;
                    evicted ??= new List<Bitmap>();
                    evicted.Add(existing.Value.Bitmap);
                }
            }

            while (_cachedBytes + entry.EstimatedBytes > MaxMemoryCacheBytes && CacheLru.Last is { } oldestNode)
            {
                CacheEntry oldest = oldestNode.Value;
                _cachedBytes -= oldest.EstimatedBytes;
                MemoryCache.Remove(oldest.Key);
                CacheLru.RemoveLast();

                oldest.RefCount--;
                if (oldest.RefCount <= 0 && !oldest.DisposeScheduled)
                {
                    oldest.DisposeScheduled = true;
                    evicted ??= new List<Bitmap>();
                    evicted.Add(oldest.Bitmap);
                }
            }

            var node = CacheLru.AddFirst(entry);
            MemoryCache[entry.Key] = node;
            entry.RefCount++; // cache owns 1 ref
            _cachedBytes += entry.EstimatedBytes;

            return evicted;
        }

        private static async Task<(Bitmap? Bitmap, long FileBytes)> LoadImageCoreAsync(string source, int decodeWidth)
        {
            // 1. Remote URL: stream directly to disk cache (zero giant byte[] / LOH allocations)
            if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                string diskPath = GetDiskCachePath(uri.AbsoluteUri);

                if (IsDiskCacheValid(diskPath))
                {
                    long cachedSize = GetFileLengthSafe(diskPath);
                    Bitmap? fromDisk = await Task.Run(() => DecodeFile(diskPath, decodeWidth, uri.AbsoluteUri));
                    if (fromDisk is not null)
                        return (fromDisk, cachedSize);

                    DevLog.Warn($"[IMG] Corrupt/unreadable disk cache deleted: '{ShortenSource(uri.AbsoluteUri)}'");
                    TryDeleteFile(diskPath);
                }

                await DownloadLimiter.WaitAsync();
                try
                {
                    using HttpResponseMessage response = await SharedHttpClient.GetAsync(
                        uri, HttpCompletionOption.ResponseHeadersRead);

                    if (!response.IsSuccessStatusCode)
                    {
                        DevLog.Warn($"[IMG HTTP] {(int)response.StatusCode} ({response.ReasonPhrase}) for '{ShortenSource(uri.AbsoluteUri)}'");
                        return (null, 0);
                    }

                    string? mediaType = response.Content.Headers.ContentType?.MediaType;
                    if (mediaType is not null && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        DevLog.Warn($"[IMG] Unexpected Content-Type '{mediaType}' for '{ShortenSource(uri.AbsoluteUri)}'");
                        return (null, 0);
                    }

                    if (response.Content.Headers.ContentLength is > MaxRemoteImageBytes)
                    {
                        DevLog.Warn($"[IMG] Remote image exceeds {MaxRemoteImageBytes / (1024 * 1024)} MB ({response.Content.Headers.ContentLength} B): '{ShortenSource(uri.AbsoluteUri)}'");
                        return (null, 0);
                    }

                    long downloadedBytes = await DownloadToFileAsync(response.Content, diskPath, MaxRemoteImageBytes);
                    if (downloadedBytes <= 0)
                        return (null, 0);

                    Bitmap? bitmap = await Task.Run(() => DecodeFile(diskPath, decodeWidth, uri.AbsoluteUri));
                    if (bitmap is null)
                    {
                        TryDeleteFile(diskPath);
                        return (null, 0);
                    }

                    return (bitmap, downloadedBytes);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    DevLog.Warn($"[IMG NET] Request failed ({ex.Message}) for '{ShortenSource(uri.AbsoluteUri)}'");
                    return (null, 0);
                }
                finally
                {
                    DownloadLimiter.Release();
                }
            }

            //Local file path (for older modpacks)
            if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                source.Length <= 512 &&
                File.Exists(source))
            {
                long size = GetFileLengthSafe(source);
                Bitmap? localBitmap = await Task.Run(() => DecodeFile(source, decodeWidth, source));
                return (localBitmap, size);
            }

            //Data URI or raw Base64 string (stored by CreateModpack)
            return await Task.Run(() =>
            {
                string raw = source;
                bool isDataUri = raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
                if (isDataUri)
                {
                    int commaIndex = raw.IndexOf(',');
                    if (commaIndex < 0)
                    {
                        DevLog.Warn($"[IMG SKIP] Malformed data URI (missing comma): '{ShortenSource(source)}'");
                        return ((Bitmap?)null, 0L);
                    }
                    raw = raw[(commaIndex + 1)..];
                }

                raw = raw.Trim();

                // Reject obvious non-Base64 values (placeholders, missing file paths, too short for any image header)
                if (raw.Length < 16 || (!isDataUri && (raw.Contains('\\') || raw.Contains(' '))))
                {
                    DevLog.Warn($"[IMG SKIP] Invalid/missing local image path or placeholder: '{ShortenSource(source)}'");
                    return ((Bitmap?)null, 0L);
                }

                byte[] buffer = new byte[((raw.Length + 3) / 4) * 3];
                if (!Convert.TryFromBase64String(raw, buffer, out int bytesWritten))
                {
                    DevLog.Warn($"[IMG SKIP] Invalid Base64 image value: '{ShortenSource(source)}'");
                    return ((Bitmap?)null, 0L);
                }

                return (DecodeBytes(buffer, bytesWritten, decodeWidth, "base64"), (long)bytesWritten);
            });
        }

        private static bool IsDiskCacheValid(string path) =>
            File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= DiskCacheTtl;

        private static long GetFileLengthSafe(string path)
        {
            try
            {
                return File.Exists(path) ? new FileInfo(path).Length : 0;
            }
            catch (Exception ex)
            {
                DevLog.Verbose($"[IMG] Failed reading file size for '{path}': {ex.Message}");
                return 0;
            }
        }

        private static async Task<long> DownloadToFileAsync(HttpContent content, string diskPath, long maxBytes)
        {
            string tempPath = diskPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(DiskCacheDirectory);

                long totalRead = 0;
                await using (Stream networkStream = await content.ReadAsStreamAsync())
                await using (var fileStream = new FileStream(
                    tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
                {
                    byte[] buffer = new byte[16 * 1024];
                    int read;

                    while ((read = await networkStream.ReadAsync(buffer)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > maxBytes)
                            break;

                        await fileStream.WriteAsync(buffer.AsMemory(0, read));
                    }
                }

                if (totalRead > maxBytes)
                {
                    DevLog.Warn($"[IMG DL] Aborted download (exceeded {maxBytes} B): {Path.GetFileName(diskPath)}");
                    TryDeleteFile(tempPath);
                    return 0;
                }

                if (totalRead < 12)
                {
                    DevLog.Warn($"[IMG DL] Downloaded payload too small ({totalRead} B): {Path.GetFileName(diskPath)}");
                    TryDeleteFile(tempPath);
                    return 0;
                }

                File.Move(tempPath, diskPath, overwrite: true);
                return totalRead;
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, $"[IMG DL] Failed writing '{Path.GetFileName(diskPath)}'");
                TryDeleteFile(tempPath);
                return 0;
            }
        }

        private static string MakeCacheKey(string source, int decodeWidth) =>
            $"{decodeWidth}:{ComputeSha256Hex(source)}";

        private static string GetDiskCachePath(string url) =>
            Path.Combine(DiskCacheDirectory, ComputeSha256Hex(url) + ".img");

        private static string ComputeSha256Hex(string input)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(hash);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                DevLog.Verbose($"[IMG] Failed deleting '{path}': {ex.Message}");
            }
        }

        private static Bitmap? DecodeFile(string path, int decodeWidth, string? sourceForLog = null)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Span<byte> header = stackalloc byte[12];
                int read = stream.Read(header);
                if (read < 12 || !IsSupportedImage(header[..read]))
                {
                    DevLog.Warn($"[IMG SKIP] Not a supported image file: '{ShortenSource(sourceForLog)}'");
                    return null;
                }

                stream.Position = 0;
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
            catch (Exception ex)
            {
                DevLog.Error(ex, $"[IMG FAIL] DecodeFile failed for '{ShortenSource(sourceForLog)}'");
                return null;
            }
        }

        private static Bitmap? DecodeBytes(byte[] bytes, int count, int decodeWidth, string? sourceForLog = null)
        {
            if (!IsSupportedImage(bytes.AsSpan(0, count)))
            {
                DevLog.Warn($"[IMG SKIP] Not a supported image ({count} B) from '{ShortenSource(sourceForLog)}'");
                return null;
            }

            try
            {
                using var stream = new MemoryStream(bytes, 0, count, writable: false);
                return Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.MediumQuality);
            }
            catch (ArgumentException)
            {
                try
                {
                    using var fallbackStream = new MemoryStream(bytes, 0, count, writable: false);
                    return new Bitmap(fallbackStream);
                }
                catch (Exception ex)
                {
                    DevLog.Error(ex, $"[IMG FAIL] Decode failed ({count} B) from '{ShortenSource(sourceForLog)}'");
                    return null;
                }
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

        private static string ShortenSource(string? source)
        {
            if (string.IsNullOrEmpty(source))
                return "<empty>";
            return source.Length > 72 ? source[..72] + "..." : source;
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
    }
}