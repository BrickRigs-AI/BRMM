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
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Functions
{
    public enum LinuxPackageType
    {
        None,
        Deb,
        Rpm,
        RpmOstree,
        Arch,
        AppImage
    }

    public sealed class AppUpdateInfo
    {
        public required Version Version { get; init; }
        public required string TagName { get; init; }
        public required string ReleasePageUrl { get; init; }
        public required string DownloadUrl { get; init; }
        public required string AssetName { get; init; }
        public LinuxPackageType PackageType { get; init; } = LinuxPackageType.None;
    }

    internal static class AppUpdater
    {
        private const string RepoOwner = "BrickRigs-AI";
        private const string RepoName = "BRMM";
        private const int PerPage = 100;
        private const int MaxPages = 10;

        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
        private static readonly Regex SemVerRegex = new(@"(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?", RegexOptions.Compiled);
        private static readonly Regex ExperimentalNameRegex = new(@"(?:^|[^a-zA-Z])(?:exp\d*|experimental|unstable)(?:$|[^a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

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
                return new Version(0, 0, 0, 0);

            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));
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

            LinuxPackageType detectedPkgType = DetectSystemLinuxPackageType();
            string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            bool allowArchiveFallback = !IsSystemInstallDirectory(baseDir) || CanWriteToDirectory(baseDir);

            GitHubAsset? asset = SelectPlatformAsset(release.Assets, detectedPkgType, allowArchiveFallback);
            if (asset is null || string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl) || string.IsNullOrWhiteSpace(asset.Name))
                return null;

            LinuxPackageType resolvedPkgType = asset.Name switch
            {
                var n when n.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) => LinuxPackageType.AppImage,
                var n when n.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) => LinuxPackageType.Deb,
                var n when n.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase) =>
                    detectedPkgType == LinuxPackageType.RpmOstree ? LinuxPackageType.RpmOstree : LinuxPackageType.Rpm,
                var n when n.EndsWith(".pkg.tar.zst", StringComparison.OrdinalIgnoreCase) ||
                           n.EndsWith(".pkg.tar.gz", StringComparison.OrdinalIgnoreCase) ||
                           n.EndsWith(".pkg.tar.xz", StringComparison.OrdinalIgnoreCase) => LinuxPackageType.Arch,
                _ => LinuxPackageType.None
            };

            return new AppUpdateInfo
            {
                Version = remoteVersion,
                TagName = release.TagName,
                ReleasePageUrl = release.HtmlUrl ?? $"https://github.com/{RepoOwner}/{RepoName}/releases",
                DownloadUrl = asset.BrowserDownloadUrl,
                AssetName = asset.Name,
                PackageType = resolvedPkgType
            };
        }

        public static async Task<bool> DownloadAndApplyUpdateAsync(
            AppUpdateInfo update,
            Action<string>? statusCallback = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsTrustedGitHubUrl(update.DownloadUrl))
                throw new InvalidOperationException("Untrusted update download URL.");

            if (OperatingSystem.IsLinux())
            {
                if (update.PackageType == LinuxPackageType.AppImage)
                    return await ApplyAppImageUpdateAsync(update, statusCallback, cancellationToken);

                if (update.PackageType != LinuxPackageType.None)
                    return await ApplyLinuxSystemPackageUpdateAsync(update, statusCallback, cancellationToken);

                if (IsRunningAsAppImage())
                {
                    DevLog.Warn("Running from read-only AppImage without an AppImage update asset. Opening release page.");
                    OpenUrl(update.ReleasePageUrl);
                    return false;
                }
            }

            string appDir = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (OperatingSystem.IsLinux() && IsSystemInstallDirectory(appDir) && !CanWriteToDirectory(appDir))
            {
                DevLog.Warn($"Cannot write to system directory '{appDir}' for archive update. Opening release page.");
                OpenUrl(update.ReleasePageUrl);
                return false;
            }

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
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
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

        private static async Task<bool> ApplyAppImageUpdateAsync(
            AppUpdateInfo update,
            Action<string>? statusCallback,
            CancellationToken cancellationToken)
        {
            if (!OperatingSystem.IsLinux())
                return false;

            string? appImagePath = Environment.GetEnvironmentVariable("APPIMAGE");
            if (string.IsNullOrWhiteSpace(appImagePath) || !File.Exists(appImagePath))
            {
                DevLog.Warn("APPIMAGE path not found. Opening release page instead.");
                OpenUrl(update.ReleasePageUrl);
                return false;
            }

            string tempPath = Path.Combine(Path.GetTempPath(), $"BRMM-{Guid.NewGuid():N}.AppImage");
            statusCallback?.Invoke($"Downloading {update.AssetName}...");
            DevLog.Info($"Downloading AppImage update from '{update.DownloadUrl}'...");

            try
            {
                using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    response.EnsureSuccessStatusCode();
                    await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var dest = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await source.CopyToAsync(dest, cancellationToken);
                }

                File.SetUnixFileMode(
                    tempPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

                statusCallback?.Invoke($"Installing {update.AssetName}...");
                string targetDir = Path.GetDirectoryName(appImagePath)!;

                if (CanWriteToDirectory(targetDir))
                {
                    File.Move(tempPath, appImagePath, overwrite: true);
                }
                else
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "pkexec",
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add("install");
                    psi.ArgumentList.Add("-m");
                    psi.ArgumentList.Add("755");
                    psi.ArgumentList.Add(tempPath);
                    psi.ArgumentList.Add(appImagePath);

                    var proc = Process.Start(psi);
                    if (proc is null)
                        return false;

                    await proc.WaitForExitAsync(cancellationToken);
                    if (proc.ExitCode != 0)
                    {
                        DevLog.Error($"AppImage install failed with exit code {proc.ExitCode}.");
                        return false;
                    }
                }

                Program.ReleaseSingleInstanceForRestart();
                Process.Start(new ProcessStartInfo
                {
                    FileName = appImagePath,
                    WorkingDirectory = targetDir,
                    UseShellExecute = false
                });

                ShutdownApp();
                return true;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        private static async Task<bool> ApplyLinuxSystemPackageUpdateAsync(
            AppUpdateInfo update,
            Action<string>? statusCallback,
            CancellationToken cancellationToken)
        {
            string? currentExe = Environment.ProcessPath;
            string safeAssetName = Path.GetFileName(update.AssetName);
            if (string.IsNullOrWhiteSpace(safeAssetName))
                safeAssetName = $"BRMM_{update.Version}.pkg";

            string pkgPath = Path.Combine(Path.GetTempPath(), safeAssetName);
            statusCallback?.Invoke($"Downloading {update.AssetName}...");
            DevLog.Info($"Downloading Linux system package ({update.PackageType}) from '{update.DownloadUrl}'...");

            using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var dest = new FileStream(pkgPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await source.CopyToAsync(dest, cancellationToken);
            }

            try
            {
                statusCallback?.Invoke($"Installing {update.AssetName}...");
                var psi = new ProcessStartInfo
                {
                    FileName = "pkexec",
                    UseShellExecute = false
                };

                switch (update.PackageType)
                {
                    case LinuxPackageType.Deb:
                        psi.ArgumentList.Add("apt-get");
                        psi.ArgumentList.Add("install");
                        psi.ArgumentList.Add("-y");
                        psi.ArgumentList.Add(pkgPath);
                        break;

                    case LinuxPackageType.Rpm:
                        psi.ArgumentList.Add("dnf");
                        psi.ArgumentList.Add("install");
                        psi.ArgumentList.Add("-y");
                        psi.ArgumentList.Add(pkgPath);
                        break;

                    case LinuxPackageType.RpmOstree:
                        psi.ArgumentList.Add("rpm-ostree");
                        psi.ArgumentList.Add("install");
                        psi.ArgumentList.Add("--idempotent");
                        psi.ArgumentList.Add(pkgPath);
                        break;

                    case LinuxPackageType.Arch:
                        psi.ArgumentList.Add("pacman");
                        psi.ArgumentList.Add("-U");
                        psi.ArgumentList.Add("--noconfirm");
                        psi.ArgumentList.Add(pkgPath);
                        break;

                    default:
                        return false;
                }

                var installProc = Process.Start(psi);
                if (installProc is null)
                    return false;

                await installProc.WaitForExitAsync(cancellationToken);

                if (installProc.ExitCode != 0)
                {
                    DevLog.Error($"Linux package update ({update.PackageType}) failed with exit code {installProc.ExitCode}.");
                    return false;
                }

                if (update.PackageType == LinuxPackageType.RpmOstree)
                {
                    statusCallback?.Invoke("Update staged via rpm-ostree. Reboot your system to apply.");
                    DevLog.Info("Bazzite/rpm-ostree update staged; reboot required to boot into new deployment.");
                    return true;
                }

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
            finally
            {
                try { if (File.Exists(pkgPath)) File.Delete(pkgPath); } catch { }
            }
        }

        private static bool IsRunningAsAppImage()
        {
            if (!OperatingSystem.IsLinux())
                return false;

            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APPIMAGE")))
                return true;

            string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            return baseDir.StartsWith("/tmp/.mount_", StringComparison.Ordinal);
        }

        private static bool IsSystemInstallDirectory(string baseDir)
        {
            return baseDir.StartsWith("/opt/brmm", StringComparison.Ordinal) ||
                   baseDir.StartsWith("/usr/share/", StringComparison.Ordinal);
        }

        private static LinuxPackageType DetectSystemLinuxPackageType()
        {
            if (!OperatingSystem.IsLinux())
                return LinuxPackageType.None;

            if (IsRunningAsAppImage())
                return LinuxPackageType.AppImage;

            string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            if (!IsSystemInstallDirectory(baseDir))
                return LinuxPackageType.None;

            if (File.Exists("/run/ostree-booted") || CommandExists("rpm-ostree"))
                return LinuxPackageType.RpmOstree;

            if (CommandExists("apt-get"))
                return LinuxPackageType.Deb;

            if (CommandExists("dnf"))
                return LinuxPackageType.Rpm;

            if (CommandExists("pacman"))
                return LinuxPackageType.Arch;

            return LinuxPackageType.None;
        }

        private static bool CommandExists(string commandName)
        {
            if (File.Exists($"/usr/bin/{commandName}") || File.Exists($"/bin/{commandName}"))
                return true;

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
                return false;

            foreach (string dir in pathEnv.Split(':'))
            {
                if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, commandName)))
                    return true;
            }

            return false;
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
            var allReleases = new List<GitHubRelease>();

            for (int page = 1; page <= MaxPages; page++)
            {
                string url = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases?per_page={PerPage}&page={page}";
                List<GitHubRelease>? pageReleases = await TryGetJsonAsync<List<GitHubRelease>>(url, ct);
                if (pageReleases is null || pageReleases.Count == 0)
                    break;

                allReleases.AddRange(pageReleases);

                if (pageReleases.Count < PerPage)
                    break;
            }

            if (allReleases.Count == 0)
                return null;

            return allReleases
                .Where(r => !r.Draft && r.Assets.Count > 0 && !string.IsNullOrWhiteSpace(r.TagName))
                .Where(r => includePrerelease || !IsExperimentalRelease(r))
                .OrderByDescending(r => r.PublishedAt ?? r.CreatedAt)
                .ThenByDescending(r => ParseVersion(r.TagName) ?? new Version(0, 0, 0, 0))
                .FirstOrDefault();
        }

        private static bool IsExperimentalRelease(GitHubRelease release)
        {
            if (!string.IsNullOrWhiteSpace(release.TagName) &&
                release.TagName.Contains("exp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(release.Name) &&
                ExperimentalNameRegex.IsMatch(release.Name))
            {
                return true;
            }

            return false;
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

        private static GitHubAsset? SelectPlatformAsset(
            List<GitHubAsset> assets,
            LinuxPackageType pkgType,
            bool allowArchiveFallback)
        {
            var valid = assets
                .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
                .ToList();

            Architecture arch = RuntimeInformation.ProcessArchitecture;

            if (OperatingSystem.IsWindows())
            {
                return FindBestArchive(valid, arch, "win")
                       ?? valid.FirstOrDefault(a =>
                           a.Name!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                           !ContainsOtherOsMarker(a.Name) &&
                           IsCompatibleArchitecture(a.Name, arch));
            }

            if (OperatingSystem.IsLinux())
            {
                if (pkgType == LinuxPackageType.AppImage)
                {
                    return valid.FirstOrDefault(a =>
                               a.Name!.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) &&
                               IsExactOrPreferredArch(a.Name, arch))
                           ?? valid.FirstOrDefault(a =>
                               a.Name!.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) &&
                               IsCompatibleArchitecture(a.Name, arch));
                }

                GitHubAsset? pkgAsset = pkgType switch
                {
                    LinuxPackageType.Deb => SelectPackageByArch(valid, arch, n => n.EndsWith(".deb", StringComparison.OrdinalIgnoreCase)),
                    LinuxPackageType.Rpm or LinuxPackageType.RpmOstree => SelectPackageByArch(valid, arch, n => n.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase)),
                    LinuxPackageType.Arch => SelectPackageByArch(valid, arch, n =>
                        n.EndsWith(".pkg.tar.zst", StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(".pkg.tar.gz", StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(".pkg.tar.xz", StringComparison.OrdinalIgnoreCase)),
                    _ => null
                };

                if (pkgAsset is not null)
                    return pkgAsset;

                if (!allowArchiveFallback)
                    return null;

                return FindBestArchive(valid, arch, "linux");
            }

            if (OperatingSystem.IsMacOS())
            {
                return FindBestArchive(valid, arch, "osx", "mac", "darwin");
            }

            return null;
        }

        private static GitHubAsset? SelectPackageByArch(
            List<GitHubAsset> assets,
            Architecture arch,
            Func<string, bool> extensionPredicate)
        {
            return assets.FirstOrDefault(a => extensionPredicate(a.Name!) && IsExactOrPreferredArch(a.Name!, arch))
                   ?? assets.FirstOrDefault(a => extensionPredicate(a.Name!) && IsCompatibleArchitecture(a.Name!, arch));
        }

        private static GitHubAsset? FindBestArchive(
            List<GitHubAsset> assets,
            Architecture arch,
            params string[] osKeywords)
        {
            bool MatchesOs(string name) => osKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
            static bool IsTarGz(string name) =>
                (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) &&
                 !name.EndsWith(".pkg.tar.gz", StringComparison.OrdinalIgnoreCase)) ||
                name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
            static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

            if (OperatingSystem.IsWindows())
            {
                return assets.FirstOrDefault(a => IsZip(a.Name!) && MatchesOs(a.Name!) && IsExactOrPreferredArch(a.Name!, arch))
                       ?? assets.FirstOrDefault(a => IsZip(a.Name!) && MatchesOs(a.Name!) && IsCompatibleArchitecture(a.Name!, arch));
            }

            return assets.FirstOrDefault(a => (IsTarGz(a.Name!) || IsZip(a.Name!)) && MatchesOs(a.Name!) && IsExactOrPreferredArch(a.Name!, arch))
                   ?? assets.FirstOrDefault(a => (IsTarGz(a.Name!) || IsZip(a.Name!)) && MatchesOs(a.Name!) && IsCompatibleArchitecture(a.Name!, arch));
        }

        private static bool IsExactOrPreferredArch(string name, Architecture arch)
        {
            return arch switch
            {
                Architecture.Arm64 => name.Contains("arm64", StringComparison.OrdinalIgnoreCase) ||
                                      name.Contains("aarch64", StringComparison.OrdinalIgnoreCase),
                Architecture.X64 => name.Contains("x64", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("amd64", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("x86_64", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }

        private static bool IsCompatibleArchitecture(string name, Architecture arch)
        {
            bool hasArm64 = name.Contains("arm64", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("aarch64", StringComparison.OrdinalIgnoreCase);
            bool hasX64 = name.Contains("x64", StringComparison.OrdinalIgnoreCase) ||
                          name.Contains("amd64", StringComparison.OrdinalIgnoreCase) ||
                          name.Contains("x86_64", StringComparison.OrdinalIgnoreCase);

            return arch switch
            {
                Architecture.Arm64 => !hasX64,
                Architecture.X64 => !hasArm64,
                _ => true
            };
        }

        private static bool ContainsOtherOsMarker(string name)
        {
            return name.Contains("linux", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("osx", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("mac", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("darwin", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("source", StringComparison.OrdinalIgnoreCase);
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
            int revision = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
            return new Version(major, minor, build, revision);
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
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
            [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
            [JsonPropertyName("draft")] public bool Draft { get; set; }
            [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
            [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
            [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = new();
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
        }
    }
}