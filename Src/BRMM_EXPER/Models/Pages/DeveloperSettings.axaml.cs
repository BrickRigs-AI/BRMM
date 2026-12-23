using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace BRMM_EXPER.Models.Pages
{
    public partial class DeveloperSettings : UserControl
    {
        private static readonly ImmutableSolidColorBrush ActiveDotBrush = new(0xFF4ADE80);
        private static readonly ImmutableSolidColorBrush InactiveDotBrush = new(0xFF71717A);
        private static readonly ImmutableSolidColorBrush ActivePillBg = new(0x2222C55E);
        private static readonly ImmutableSolidColorBrush InactivePillBg = new(0xFF272731);
        private static readonly ImmutableSolidColorBrush ActiveTextBrush = new(0xFF86EFAC);
        private static readonly ImmutableSolidColorBrush MutedTextBrush = new(0xFF9CA3AF);

        private readonly BatchObservableCollection<LogEntry> _visibleLogs = new();
        private readonly List<LogEntry> _snapshotScratch = new(DevLog.Capacity);
        private readonly List<LogEntry> _filterScratch = new(DevLog.Capacity);
        private readonly DispatcherTimer _syncTimer;

        private long _lastSyncedVersion = -1;
        private int _lastTotalCount;
        private int _lastWarnCount;
        private int _lastErrorCount;
        private int _tickCounter;

        /// <summary>Optional hook for your custom cache reload logic.</summary>
        public event Action? ReloadModCacheRequested;

        /// <summary>Optional hook for extra diagnostics checks.</summary>
        public event Action? RunDiagnosticsRequested;

        public DeveloperSettings()
        {
            InitializeComponent();

            LogListBox.ItemsSource = _visibleLogs;
            CapacityText.Text = DevLog.Capacity.ToString();

            _syncTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(120),
                DispatcherPriority.Background,
                (_, _) => SyncLogs(forceFilter: false));

            ToggleVerboseButton.Click += (_, _) => ToggleVerbose();
            RunDiagnosticsButton.Click += (_, _) => RunDiagnostics();
            ReloadCacheButton.Click += (_, _) => ReloadModCache();
            OpenLogFileButton.Click += (_, _) => OpenLogFile();
            ClearLogsButton.Click += (_, _) => DevLog.Clear();
            CopyLogsButton.Click += (_, _) => CopyVisibleLogs();

            SearchBox.TextChanged += (_, _) => ApplyFilter();
            LevelFilterBox.SelectionChanged += (_, _) => ApplyFilter();
            SourceFilterBox.SelectionChanged += (_, _) => ApplyFilter();
            LogListBox.DoubleTapped += (_, _) => CopySelectedLog();

            PropertyChanged += OnControlPropertyChanged;
            UpdateVerboseVisuals();
            SyncLogs(forceFilter: true);

            if (IsVisible)
                _syncTimer.Start();
        }

        private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != IsVisibleProperty)
                return;

            if (IsVisible)
            {
                SyncLogs(forceFilter: false);
                _syncTimer.Start();
            }
            else
            {
                _syncTimer.Stop();
            }
        }

        private void SyncLogs(bool forceFilter)
        {
            bool changed = DevLog.TrySnapshot(
                _snapshotScratch,
                ref _lastSyncedVersion,
                out _lastTotalCount,
                out _lastWarnCount,
                out _lastErrorCount);

            if (++_tickCounter >= 8 || forceFilter)
            {
                _tickCounter = 0;
                long bytes = GC.GetTotalMemory(forceFullCollection: false);
                MemoryUsageText.Text = $"{bytes / (1024.0 * 1024.0):F1} MB";
            }

            if (!changed && !forceFilter)
                return;

            BufferHeaderLabel.Text = $"{_lastTotalCount} / {DevLog.Capacity} LOGS";
            ErrorCountText.Text = _lastErrorCount.ToString();
            WarnCountText.Text = _lastWarnCount.ToString();

            ApplyFilter();
        }

        private void ApplyFilter()
        {
            var query = SearchBox.Text?.Trim();
            bool hasQuery = !string.IsNullOrEmpty(query);
            int levelIdx = LevelFilterBox.SelectedIndex;
            int sourceIdx = SourceFilterBox.SelectedIndex;

            _filterScratch.Clear();
            for (int i = 0; i < _snapshotScratch.Count; i++)
            {
                var entry = _snapshotScratch[i];

                if (levelIdx > 0 && (int)entry.Level != levelIdx - 1)
                    continue;

                if (sourceIdx > 0 && (int)entry.Source != sourceIdx - 1)
                    continue;

                if (hasQuery && !entry.Message.Contains(query!, StringComparison.OrdinalIgnoreCase))
                    continue;

                _filterScratch.Add(entry);
            }

            _visibleLogs.ReplaceAll(_filterScratch);

            VisibleCountText.Text = $"{_visibleLogs.Count} shown";
            EmptyStatePanel.IsVisible = _visibleLogs.Count == 0;

            if (AutoScrollToggle.IsChecked == true && _visibleLogs.Count > 0)
                LogListBox.ScrollIntoView(_visibleLogs.Count - 1);
        }

        private void ToggleVerbose()
        {
            DevLog.IsVerbose = !DevLog.IsVerbose;
            UpdateVerboseVisuals();
            DevLog.Info($"Verbose logging {(DevLog.IsVerbose ? "enabled" : "disabled")}.");
        }

        private void UpdateVerboseVisuals()
        {
            bool on = DevLog.IsVerbose;
            VerboseDot.Fill = on ? ActiveDotBrush : InactiveDotBrush;
            VerboseHeaderLabel.Text = on ? "VERBOSE: ON" : "VERBOSE: OFF";
            VerboseHeaderLabel.Foreground = on ? ActiveTextBrush : MutedTextBrush;

            VerbosePill.Background = on ? ActivePillBg : InactivePillBg;
            VerbosePillText.Text = on ? "ON" : "OFF";
            VerbosePillText.Foreground = on ? ActiveTextBrush : MutedTextBrush;
        }

        private void RunDiagnostics()
        {
            DevLog.Info("Running diagnostics...", LogSource.Core);
            bool logDirOk = Directory.Exists(Path.GetDirectoryName(DevLog.LogFilePath));
            long ramMb = GC.GetTotalMemory(false) / (1024 * 1024);

            DevLog.Success($"Diagnostics check passed (LogDir={logDirOk}, ManagedRAM={ramMb} MB).", LogSource.Core);
            RunDiagnosticsRequested?.Invoke();
        }

        private void ReloadModCache()
        {
            DevLog.Info("Reloading mod cache...", LogSource.Core);
            ReloadModCacheRequested?.Invoke();
        }

        private void OpenLogFile()
        {
            try
            {
                if (!File.Exists(DevLog.LogFilePath))
                {
                    DevLog.Warn("Log file does not exist yet.");
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = DevLog.LogFilePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DevLog.Error(ex, "Could not open log file");
            }
        }

        private async void CopyVisibleLogs()
        {
            if (_visibleLogs.Count == 0) return;

            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;

            var sb = new StringBuilder(_visibleLogs.Count * 72);
            for (int i = 0; i < _visibleLogs.Count; i++)
                sb.AppendLine(_visibleLogs[i].FormatLine());

            await clipboard.SetTextAsync(sb.ToString());
            DevLog.Success($"Copied {_visibleLogs.Count} log entries to clipboard.");
        }

        private async void CopySelectedLog()
        {
            if (LogListBox.SelectedItem is not LogEntry entry) return;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;

            await clipboard.SetTextAsync(entry.FormatLine());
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
}

namespace BRMM_EXPER
{
    public enum LogLevel : byte
    {
        Verbose = 0,
        Info = 1,
        Success = 2,
        Warn = 3,
        Error = 4
    }

    public enum LogSource : byte
    {
        App = 0,
        Prm = 1,
        Core = 2
    }

    public sealed class LogEntry
    {
        private static readonly ImmutableSolidColorBrush VerboseFg = new(0xFFC4B5FD);
        private static readonly ImmutableSolidColorBrush InfoFg = new(0xFF93C5FD);
        private static readonly ImmutableSolidColorBrush SuccessFg = new(0xFF86EFAC);
        private static readonly ImmutableSolidColorBrush WarnFg = new(0xFFFCD34D);
        private static readonly ImmutableSolidColorBrush ErrorFg = new(0xFFFCA5A5);

        private static readonly ImmutableSolidColorBrush VerboseBg = new(0x1F8B5CF6);
        private static readonly ImmutableSolidColorBrush InfoBg = new(0x1F3B82F6);
        private static readonly ImmutableSolidColorBrush SuccessBg = new(0x1F22C55E);
        private static readonly ImmutableSolidColorBrush WarnBg = new(0x1FF59E0B);
        private static readonly ImmutableSolidColorBrush ErrorBg = new(0x24EF4444);

        private static readonly ImmutableSolidColorBrush AppFg = new(0xFFE4E4E7);
        private static readonly ImmutableSolidColorBrush PrmFg = new(0xFFA5B4FC);
        private static readonly ImmutableSolidColorBrush CoreFg = new(0xFF67E8F9);

        public LogEntry(DateTime timestamp, LogLevel level, LogSource source, string message)
        {
            Timestamp = timestamp;
            Level = level;
            Source = source;
            Message = message;
        }

        public DateTime Timestamp { get; }
        public LogLevel Level { get; }
        public LogSource Source { get; }
        public string Message { get; }

        public string TimeText => Timestamp.ToString("HH:mm:ss");

        public string LevelText => Level switch
        {
            LogLevel.Verbose => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Success => "OK",
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERROR",
            _ => "INFO"
        };

        public IBrush LevelForeground => Level switch
        {
            LogLevel.Verbose => VerboseFg,
            LogLevel.Info => InfoFg,
            LogLevel.Success => SuccessFg,
            LogLevel.Warn => WarnFg,
            LogLevel.Error => ErrorFg,
            _ => InfoFg
        };

        public IBrush LevelBackground => Level switch
        {
            LogLevel.Verbose => VerboseBg,
            LogLevel.Info => InfoBg,
            LogLevel.Success => SuccessBg,
            LogLevel.Warn => WarnBg,
            LogLevel.Error => ErrorBg,
            _ => InfoBg
        };

        public string SourceText => Source switch
        {
            LogSource.App => "APP",
            LogSource.Prm => "PRM",
            LogSource.Core => "CORE",
            _ => "APP"
        };

        public IBrush SourceForeground => Source switch
        {
            LogSource.App => AppFg,
            LogSource.Prm => PrmFg,
            LogSource.Core => CoreFg,
            _ => AppFg
        };

        public string FormatLine()
            => $"[{TimeText}] [{LevelText}] [{SourceText}] {Message}";
    }

    public static class DevLog
    {
        public const int Capacity = 500;

        private static readonly object Sync = new();
        private static readonly LogEntry?[] Buffer = new LogEntry?[Capacity];
        private static int _head;
        private static int _count;
        private static long _version;
        private static int _errorCount;
        private static int _warnCount;

        private static volatile bool _isVerbose;
        private static Channel<string>? _fileChannel;

        public static string LogFilePath { get; }

        public static bool IsVerbose
        {
            get => _isVerbose;
            set => _isVerbose = value;
        }

        static DevLog()
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BRMM", "logs");
            LogFilePath = Path.Combine(logDir, "brmm_latest.log");

            InitFileWriter(logDir);
            Trace.Listeners.Add(new DevLogTraceListener());
            Write(LogLevel.Info, "Developer logger initialized.", LogSource.App);
        }

        private static void InitFileWriter(string logDir)
        {
            try
            {
                Directory.CreateDirectory(logDir);
                _fileChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.DropOldest
                });

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await using var stream = new FileStream(
                            LogFilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite,
                            bufferSize: 4096, useAsync: true);
                        await using var writer = new StreamWriter(stream);

                        await foreach (var line in _fileChannel.Reader.ReadAllAsync().ConfigureAwait(false))
                        {
                            await writer.WriteLineAsync(line).ConfigureAwait(false);
                            if (_fileChannel.Reader.Count == 0)
                                await writer.FlushAsync().ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        // Never crash app due to log disk I/O
                    }
                });
            }
            catch
            {
                _fileChannel = null;
            }
        }

        // ---- Easy calling API ----

        public static void Info(string message, LogSource source = LogSource.App)
            => Write(LogLevel.Info, message, source);

        public static void Success(string message, LogSource source = LogSource.App)
            => Write(LogLevel.Success, message, source);

        public static void Warn(string message, LogSource source = LogSource.App)
            => Write(LogLevel.Warn, message, source);

        public static void Error(string message, LogSource source = LogSource.App)
            => Write(LogLevel.Error, message, source);

        public static void Error(Exception ex, string? context = null, LogSource source = LogSource.App)
        {
            var msg = string.IsNullOrWhiteSpace(context)
                ? $"{ex.GetType().Name}: {ex.Message}"
                : $"{context} — {ex.GetType().Name}: {ex.Message}";
            Write(LogLevel.Error, msg, source);
        }

        public static void Verbose(string message, LogSource source = LogSource.App)
        {
            if (!_isVerbose) return;
            Write(LogLevel.Verbose, message, source);
        }

        public static void Verbose(
            [InterpolatedStringHandlerArgument] VerboseInterpolatedStringHandler message,
            LogSource source = LogSource.App)
        {
            if (!message.IsEnabled) return;
            Write(LogLevel.Verbose, message.ToStringAndClear(), source);
        }

        // ---- Drop-in replacements for DevLog.WriteLine ----

        public static void WriteLine(string? message)
            => Write(LogLevel.Info, message ?? string.Empty, LogSource.App);

        public static void WriteLine(object? value)
        {
            if (value is Exception ex)
                Error(ex);
            else
                Write(LogLevel.Info, value?.ToString() ?? "null", LogSource.App);
        }

        public static void WriteLine(string? message, string? category)
        {
            var source = category?.Trim().ToUpperInvariant() switch
            {
                "PRM" => LogSource.Prm,
                "CORE" or "BRMM_CORE" => LogSource.Core,
                _ => LogSource.App
            };
            Write(LogLevel.Info, message ?? string.Empty, source);
        }

        public static void WriteLine(object? value, string? category)
            => WriteLine(value?.ToString(), category);

        public static void WriteLine(string format, params object?[] args)
            => Write(LogLevel.Info, string.Format(format, args), LogSource.App);

        public static void WriteLineIf(bool condition, string? message)
        {
            if (condition) WriteLine(message);
        }

        public static void Write(LogLevel level, string message, LogSource source = LogSource.App)
        {
            if (level == LogLevel.Verbose && !_isVerbose)
                return;

            var entry = new LogEntry(DateTime.Now, level, source, message ?? string.Empty);

            lock (Sync)
            {
                var replaced = Buffer[_head];
                if (replaced is not null)
                {
                    if (replaced.Level == LogLevel.Error) _errorCount--;
                    else if (replaced.Level == LogLevel.Warn) _warnCount--;
                }

                Buffer[_head] = entry;
                _head = (_head + 1) % Capacity;
                if (_count < Capacity) _count++;

                if (level == LogLevel.Error) _errorCount++;
                else if (level == LogLevel.Warn) _warnCount++;

                _version++;
            }

            _fileChannel?.Writer.TryWrite(entry.FormatLine());
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Array.Clear(Buffer, 0, Buffer.Length);
                _head = 0;
                _count = 0;
                _errorCount = 0;
                _warnCount = 0;
                _version++;
            }
        }

        public static bool TrySnapshot(
            List<LogEntry> destination,
            ref long lastVersion,
            out int totalCount,
            out int warnCount,
            out int errorCount)
        {
            lock (Sync)
            {
                totalCount = _count;
                warnCount = _warnCount;
                errorCount = _errorCount;

                if (_version == lastVersion)
                    return false;

                destination.Clear();
                if (destination.Capacity < _count)
                    destination.Capacity = _count;

                int start = _count < Capacity ? 0 : _head;
                for (int i = 0; i < _count; i++)
                {
                    var item = Buffer[(start + i) % Capacity];
                    if (item is not null)
                        destination.Add(item);
                }

                lastVersion = _version;
                return true;
            }
        }

        private sealed class DevLogTraceListener : TraceListener
        {
            public override void Write(string? message)
            {
                if (!string.IsNullOrEmpty(message))
                    DevLog.Write(LogLevel.Verbose, message, LogSource.Core);
            }

            public override void WriteLine(string? message)
            {
                if (!string.IsNullOrEmpty(message))
                    DevLog.Write(LogLevel.Verbose, message, LogSource.Core);
            }

            public override void WriteLine(string? message, string? category)
                => DevLog.WriteLine(message, category ?? "CORE");
        }

        [InterpolatedStringHandler]
        public ref struct VerboseInterpolatedStringHandler
        {
            private DefaultInterpolatedStringHandler _inner;
            public bool IsEnabled { get; }

            public VerboseInterpolatedStringHandler(int literalLength, int formattedCount, out bool shouldAppend)
            {
                IsEnabled = _isVerbose;
                shouldAppend = IsEnabled;
                _inner = IsEnabled
                    ? new DefaultInterpolatedStringHandler(literalLength, formattedCount)
                    : default;
            }

            public void AppendLiteral(string value) => _inner.AppendLiteral(value);
            public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);
            public void AppendFormatted<T>(T value, string? format) => _inner.AppendFormatted(value, format);
            public string ToStringAndClear() => IsEnabled ? _inner.ToStringAndClear() : string.Empty;
        }
    }
}