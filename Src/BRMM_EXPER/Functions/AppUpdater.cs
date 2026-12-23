using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Functions
{
    public sealed class AppUpdateInfo
    {
        public required Version Version { get; init; }
        public required string TagName { get; init; }
        public required string ReleasePageUrl { get; init; }
        public required string DownloadUrl { get; init; }
        public required string AssetName { get; init; }
        public bool IsDebPackage { get; init; }
    }

    internal static class AppUpdater
    {
        private const string RepoOwner = "BrickRigs-AI";
        private const string RepoName = "BRMM";
        private static readonly string LatestReleaseUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
        private static readonly string AllReleasesUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases?per_page=10";

        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
        private static readonly Regex SemVerRegex = new(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?", RegexOptions.Compiled);

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Launcher/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public static Version GetCurrentVersion()
        {
            Version? v = Assembly.GetExecutingAssembly().GetName().Version;
            if (v is null)
                return new Version(0, 0, 0);

            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }

        public static async Task<AppUpdateInfo?> CheckForUpdatesAsync(
            bool includePrerelease,
            CancellationToken cancellationToken = default)
        {
            Version currentVersion = GetCurrentVersion();
            GitHubRelease? release = await FetchTargetReleaseAsync(includePrerelease, cancellationToken);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
                return null;

            Version? remoteVersion = ParseVersion(release.TagName);
            if (remoteVersion is null || remoteVersion <= currentVersion)
                return null;

            GitHubAsset? asset = SelectPlatformAsset(release.Assets);
            if (asset is null || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl) || string.IsNullOrWhiteSpace(asset.Name))
                return null;

            return new AppUpdateInfo
            {
                Version = remoteVersion,
                TagName = release.TagName,
                ReleasePageUrl = release.HtmlUrl ?? $"https://github.com/{RepoOwner}/{RepoName}/releases",
                DownloadUrl = asset.BrowserDownloadUrl,
                AssetName = asset.Name,
                IsDebPackage = asset.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase)
            };
        }

        public static async Task<bool> DownloadAndApplyUpdateAsync(
            AppUpdateInfo update,
            Action<string>? statusCallback = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsTrustedGitHubUrl(update.DownloadUrl))
                throw new InvalidOperationException("Untrusted update download URL.");

            if (OperatingSystem.IsLinux() && update.IsDebPackage && IsSystemDebInstall())
            {
                return await ApplyDebianDebUpdateAsync(update, statusCallback, cancellationToken);
            }

            string appDir = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string updaterName = OperatingSystem.IsWindows() ? "BRMMupdater.exe" : "BRMMupdater";
            string mainExeName = Path.GetFileName(Environment.ProcessPath);
            if (string.IsNullOrWhiteSpace(mainExeName))
                mainExeName = OperatingSystem.IsWindows() ? "BRMM.exe" : "BRMM";

            string bundledUpdater = Path.Combine(appDir, "updaterbrmm", updaterName);
            if (!File.Exists(bundledUpdater))
                bundledUpdater = Path.Combine(appDir, updaterName);

            if (!File.Exists(bundledUpdater))
            {
                DevLog.Warn($"Updater not found at '{bundledUpdater}'. Opening release page instead.");
                OpenUrl(update.ReleasePageUrl);
                return false;
            }

            string tempUpdaterDir = Path.Combine(Path.GetTempPath(), "BRMM-Updater-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempUpdaterDir);

            string bundledDir = Path.GetFullPath(Path.GetDirectoryName(bundledUpdater)!)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (bundledDir.Equals(appDir, pathComparison))
            {
                File.Copy(bundledUpdater, Path.Combine(tempUpdaterDir, updaterName), overwrite: true);
            }
            else
            {
                foreach (string file in Directory.GetFiles(bundledDir))
                {
                    string dest = Path.Combine(tempUpdaterDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                }
            }

            string tempUpdaterExe = Path.Combine(tempUpdaterDir, updaterName);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(
                    tempUpdaterExe,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            statusCallback?.Invoke($"Launching updater for {update.TagName}...");
            DevLog.Info($"Launching external updater for {update.TagName} ({update.AssetName})...");

            var psi = new ProcessStartInfo
            {
                FileName = tempUpdaterExe,
                WorkingDirectory = tempUpdaterDir,
                UseShellExecute = OperatingSystem.IsWindows()
            };

            if (OperatingSystem.IsWindows() && !CanWriteToDirectory(appDir))
            {
                psi.Verb = "runas";
            }

            psi.ArgumentList.Add("--pid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--url");
            psi.ArgumentList.Add(update.DownloadUrl);
            psi.ArgumentList.Add("--target");
            psi.ArgumentList.Add(appDir);
            psi.ArgumentList.Add("--exe");
            psi.ArgumentList.Add(mainExeName);

            Program.ReleaseSingleInstanceForRestart();
            try
            {
                Process.Start(psi);
            }
            catch (Win32Exception ex)
            {
                DevLog.Warn($"Updater launch canceled or failed: {ex.Message}");
                return false;
            }

            ShutdownApp();
            return true;
        }

        private static async Task<bool> ApplyDebianDebUpdateAsync(
            AppUpdateInfo update,
            Action<string>? statusCallback,
            CancellationToken cancellationToken)
        {
            string? currentExe = Environment.ProcessPath;
            string debPath = Path.Combine(Path.GetTempPath(), $"BRMM_{update.Version}.deb");
            statusCallback?.Invoke($"Downloading {update.AssetName}...");
            DevLog.Info($"Downloading Debian update package from '{update.DownloadUrl}'...");

            using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var dest = new FileStream(debPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await source.CopyToAsync(dest, cancellationToken);
            }

            statusCallback?.Invoke("Installing .deb update...");
            var installProc = Process.Start(new ProcessStartInfo
            {
                FileName = "pkexec",
                ArgumentList = { "apt-get", "install", "-y", debPath },
                UseShellExecute = false
            });

            if (installProc is null)
                return false;

            await installProc.WaitForExitAsync(cancellationToken);
            try { if (File.Exists(debPath)) File.Delete(debPath); } catch { }

            if (installProc.ExitCode != 0)
            {
                DevLog.Error($"Debian package update failed with exit code {installProc.ExitCode}.");
                return false;
            }

            // Release single-instance lock BEFORE launching the updated binary
            Program.ReleaseSingleInstanceForRestart();

            string relaunchPath =
                File.Exists("/opt/brmm/BRMM") ? "/opt/brmm/BRMM" :
                File.Exists("/opt/brmm/BRMM_EXPER") ? "/opt/brmm/BRMM_EXPER" :
                File.Exists("/usr/bin/brmm") ? "/usr/bin/brmm" :
                File.Exists("/usr/share/BRMM/BRMM") ? "/usr/share/BRMM/BRMM" :
                currentExe ?? "brmm";

            Process.Start(new ProcessStartInfo
            {
                FileName = relaunchPath,
                UseShellExecute = false
            });

            ShutdownApp();
            return true;
        }

        private static bool IsSystemDebInstall()
        {
            string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            return baseDir.StartsWith("/opt/brmm", StringComparison.Ordinal) ||
                   baseDir.StartsWith("/usr/share/", StringComparison.Ordinal);
        }

        private static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".write_test_" + Guid.NewGuid().ToString("N"));
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ShutdownApp()
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
                else
                    Environment.Exit(0);
            });
        }

        private static async Task<GitHubRelease?> FetchTargetReleaseAsync(bool includePrerelease, CancellationToken ct)
        {
            if (!includePrerelease)
            {
                GitHubRelease? latest = await TryGetJsonAsync<GitHubRelease>(LatestReleaseUrl, ct);
                if (latest is not null && !latest.Draft && latest.Assets.Count > 0)
                    return latest;
            }

            List<GitHubRelease>? releases = await TryGetJsonAsync<List<GitHubRelease>>(AllReleasesUrl, ct);
            if (releases is null)
                return null;

            return releases
                .Where(r => !r.Draft && r.Assets.Count > 0 && (includePrerelease || !r.Prerelease))
                .OrderByDescending(r => ParseVersion(r.TagName) ?? new Version(0, 0, 0))
                .FirstOrDefault();
        }

        private static async Task<T?> TryGetJsonAsync<T>(string url, CancellationToken ct)
        {
            using HttpResponseMessage response = await Http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return default;

            response.EnsureSuccessStatusCode();
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct);
        }

        private static GitHubAsset? SelectPlatformAsset(List<GitHubAsset> assets)
        {
            var valid = assets
                .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
                .ToList();

            if (OperatingSystem.IsWindows())
            {
                return valid.FirstOrDefault(a =>
                           a.Name!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                           a.Name.Contains("win", StringComparison.OrdinalIgnoreCase))
                       ?? valid.FirstOrDefault(a =>
                           a.Name!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                           !a.Name.Contains("linux", StringComparison.OrdinalIgnoreCase) &&
                           !a.Name.Contains("arm", StringComparison.OrdinalIgnoreCase));
            }

            if (OperatingSystem.IsLinux())
            {
                if (IsSystemDebInstall())
                {
                    GitHubAsset? deb = valid.FirstOrDefault(a =>
                        a.Name!.EndsWith(".deb", StringComparison.OrdinalIgnoreCase));
                    if (deb is not null)
                        return deb;
                }

                return valid.FirstOrDefault(a =>
                    a.Name!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    a.Name.Contains("linux", StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        private static Version? ParseVersion(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            Match m = SemVerRegex.Match(tag);
            if (!m.Success)
                return null;

            int major = int.Parse(m.Groups[1].Value);
            int minor = int.Parse(m.Groups[2].Value);
            int build = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            return new Version(major, minor, build);
        }

        private static bool IsTrustedGitHubUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                return false;

            return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
            }
        }

        private sealed class GitHubRelease
        {
            [JsonPropertyName("tag_name")] public string? TagName { get; set; }
            [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
            [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
            [JsonPropertyName("draft")] public bool Draft { get; set; }
            [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = new();
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
        }
    }
}