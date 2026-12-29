using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BRMM_Core;

public sealed class BrmmCoreClient : IDisposable
{
    private const string BrickrustLatestReleaseApi = "https://api.github.com/repos/KoT3isGood/brickrust/releases/latest";
    private const string BrickrustReleasesApi = "https://api.github.com/repos/KoT3isGood/brickrust/releases?per_page=5";
    private const string TempStagingPrefix = ".brmm-staging-";
    private const string TempExtractPrefix = ".brmm-tmp-";

    private static readonly string[] SupportedModExtensions = { ".pak", ".zip", ".dll" };

    private static readonly HashSet<string> SharedRuntimeDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "libgcc_s_seh-1.dll",
        "libwinpthread-1.dll",
        "libstdc++-6.dll",
        "brickworks.dll",
        "xinput1_3.dll"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Uri _apiBaseUri;

    public BrmmCoreClient(HttpClient? httpClient = null, Uri? apiBaseUri = null)
    {
        _httpClient = httpClient ?? new HttpClient();
        _ownsHttpClient = httpClient is null;
#if RELEASE || DEBUG
        _apiBaseUri = apiBaseUri ?? new Uri("https://exp.brmm.ovh/api/");
#else
        _apiBaseUri = apiBaseUri ?? new Uri("http://localhost:5168/api/");
#endif
    }

    public async Task<BrmmUser> LoginAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        using var response = await PostJsonAsync(
            "account",
            new AccountRequest { Token = token, Id = string.Empty },
            cancellationToken);

        return await DeserializeResponseAsync<BrmmUser>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ModCard_v>> GetModsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await PostJsonAsync("mods", new { }, cancellationToken);
        return await DeserializeResponseAsync<List<ModCard_v>>(response, cancellationToken);
    }

    public async Task<Modpack> DownloadModpackAsync(
        string token,
        string modpackId,
        string applicationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modpackId);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);

        string relativeUrl = $"download/{Uri.EscapeDataString(modpackId)}?version=0&token={Uri.EscapeDataString(token)}";
        using var response = await _httpClient.GetAsync(new Uri(_apiBaseUri, relativeUrl), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        string tempPath = Path.Combine(Path.GetTempPath(), "BRMM-modpack-" + Guid.NewGuid().ToString("N") + ".brmp");
        try
        {
            await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await source.CopyToAsync(destination, cancellationToken);
            }

            Modpack modpack = await Task.Run(() => BrmmCoreStorage.ImportModpack(applicationDirectory, tempPath), cancellationToken);
            if (string.IsNullOrWhiteSpace(modpack.Name))
                throw new JsonException("The downloaded modpack has no name.");

            return modpack;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    public async Task<BrmmAdditionalInfo> GetAdditionalInfoModelAsync(CancellationToken cancellationToken = default)
    {
        using var response = await PostJsonAsync("additionalInfo", new { }, cancellationToken);
        return await DeserializeResponseAsync<BrmmAdditionalInfo>(response, cancellationToken);
    }

    public async Task EnsureBrickworksInstalledAsync(
        string gameDirectory,
        CancellationToken cancellationToken = default,
        Action<string, int>? stageProgress = null,
        Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        if (BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
            return;

        string win64Dir = Path.Combine(gameDirectory, "BrickRigs", "Binaries", "Win64");
        if (!Directory.Exists(win64Dir))
            throw new DirectoryNotFoundException($"Brick Rigs Win64 directory not found at '{win64Dir}'.");

        stageProgress?.Invoke("Installing Brickworks", 0);
        WriteLog(log, $"[CORE] Brickworks not detected in '{win64Dir}'. Downloading latest release from GitHub...");

        GitHubRelease release = await FetchLatestBrickrustReleaseAsync(cancellationToken);
        if (release.Assets.Count == 0)
            throw new InvalidOperationException($"GitHub release '{release.TagName}' for KoT3isGood/brickrust has no downloadable assets.");

        stageProgress?.Invoke("Installing Brickworks", 25);

        string tempDir = Path.Combine(Path.GetTempPath(), "BRMM-brickrust-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var dllAssets = release.Assets
                .Where(a => !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl) &&
                            !string.IsNullOrWhiteSpace(a.Name) &&
                            a.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .ToList();

            bool hasDirectCoreDlls =
                dllAssets.Any(a => a.Name!.Equals("brickworks.dll", StringComparison.OrdinalIgnoreCase)) &&
                dllAssets.Any(a => a.Name!.Equals("xinput1_3.dll", StringComparison.OrdinalIgnoreCase));

            if (hasDirectCoreDlls)
            {
                int done = 0;
                foreach (var asset in dllAssets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string fileName = Path.GetFileName(asset.Name!);
                    string destPath = Path.Combine(win64Dir, fileName);
                    await DownloadGitHubFileAsync(asset.BrowserDownloadUrl!, destPath, cancellationToken);
                    done++;
                    int pct = 25 + (done * 70 / dllAssets.Count);
                    stageProgress?.Invoke("Installing Brickworks", pct);
                    WriteLog(log, $"[CORE] Installed '{fileName}' -> '{destPath}'");
                }
            }
            else
            {
                GitHubReleaseAsset zipAsset = SelectBestZipAsset(release.Assets)
                    ?? throw new InvalidOperationException(
                        $"No compatible .zip or .dll release asset found in KoT3isGood/brickrust ({release.TagName}).");

                string zipPath = Path.Combine(tempDir, "brickrust.zip");
                await DownloadGitHubFileAsync(zipAsset.BrowserDownloadUrl!, zipPath, cancellationToken);
                stageProgress?.Invoke("Installing Brickworks", 65);

                string extractDir = Path.Combine(tempDir, "extracted");
                Directory.CreateDirectory(extractDir);
                await Task.Run(() => ExtractZipWithCancellation(zipPath, extractDir, cancellationToken), cancellationToken);
                stageProgress?.Invoke("Installing Brickworks", 80);

                await Task.Run(() =>
                {
                    string? brickworksDll = Directory
                        .GetFiles(extractDir, "brickworks.dll", SearchOption.AllDirectories)
                        .FirstOrDefault();

                    if (brickworksDll is null)
                        throw new FileNotFoundException("Downloaded brickrust archive does not contain 'brickworks.dll'.");

                    string loaderDir = Path.GetDirectoryName(brickworksDll)!;
                    foreach (string dllPath in Directory.GetFiles(loaderDir, "*.dll", SearchOption.TopDirectoryOnly))
                    {
                        string fileName = Path.GetFileName(dllPath);
                        string destPath = Path.Combine(win64Dir, fileName);
                        if (File.Exists(destPath))
                            ClearReadOnly(destPath);
                        File.Copy(dllPath, destPath, overwrite: true);
                        WriteLog(log, $"[CORE] Installed '{fileName}' -> '{destPath}'");
                    }

                    string targetXinput = Path.Combine(win64Dir, "xinput1_3.dll");
                    if (!File.Exists(targetXinput))
                    {
                        string? xinputDll = Directory
                            .GetFiles(extractDir, "xinput1_3.dll", SearchOption.AllDirectories)
                            .FirstOrDefault();
                        if (xinputDll is not null)
                            File.Copy(xinputDll, targetXinput, overwrite: true);
                    }
                }, cancellationToken);
            }

            if (!BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
                throw new InvalidOperationException("Brickrust downloaded, but 'brickworks.dll' or 'xinput1_3.dll' is still missing in Win64.");

            Directory.CreateDirectory(BrmmCoreStorage.GetBrickworksDirectory(gameDirectory));
            stageProgress?.Invoke("Installing Brickworks", 100);
            WriteLog(log, $"[CORE] Successfully installed brickrust ({release.TagName}) to '{win64Dir}'.");

            if (OperatingSystem.IsLinux())
            {
                WriteLog(log, "[CORE] Linux/Proton note: ensure Steam launch options include WINEDLLOVERRIDES=\"xinput1_3=n,b\" %command%");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private async Task<GitHubRelease> FetchLatestBrickrustReleaseAsync(CancellationToken cancellationToken)
    {
        GitHubRelease? latest = await TryGetGitHubJsonAsync<GitHubRelease>(BrickrustLatestReleaseApi, cancellationToken);
        if (latest is not null && !latest.Draft && latest.Assets.Count > 0)
            return latest;

        var releases = await TryGetGitHubJsonAsync<List<GitHubRelease>>(BrickrustReleasesApi, cancellationToken);
        GitHubRelease? fallback = releases?.FirstOrDefault(r => !r.Draft && r.Assets.Count > 0);
        return fallback ?? throw new InvalidOperationException("Could not find any published release for KoT3isGood/brickrust.");
    }

    private async Task<T?> TryGetGitHubJsonAsync<T>(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("BRMM-Launcher/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return default;

        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken);
    }

    private async Task DownloadGitHubFileAsync(string url, string destinationPath, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("BRMM-Launcher/1.0");

        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (File.Exists(destinationPath))
            ClearReadOnly(destinationPath);

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, cancellationToken);
    }

    private static GitHubReleaseAsset? SelectBestZipAsset(List<GitHubReleaseAsset> assets)
    {
        var zips = assets
            .Where(a => !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl) &&
                        !string.IsNullOrWhiteSpace(a.Name) &&
                        a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (zips.Count == 0)
            return null;

        return zips.FirstOrDefault(a =>
                   a.Name!.Contains("win", StringComparison.OrdinalIgnoreCase) ||
                   a.Name.Contains("brickworks", StringComparison.OrdinalIgnoreCase) ||
                   a.Name.Contains("release", StringComparison.OrdinalIgnoreCase))
               ?? zips.FirstOrDefault(a =>
                   !a.Name!.Contains("source", StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.Contains("docs", StringComparison.OrdinalIgnoreCase))
               ?? zips[0];
    }

    public async Task LoadModpackAsync(
        Modpack modpack,
        IEnumerable<ModCard_v> globalMods,
        string token,
        string applicationDirectory,
        string gameDirectory,
        CancellationToken cancellationToken = default,
        Action<int>? downloadProgress = null,
        Action<string, int>? stageProgress = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(modpack);
        ArgumentNullException.ThrowIfNull(globalMods);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        if (modpack.ModList is null)
            throw new InvalidDataException("The modpack has no mod list.");

        string modpackLabel = string.IsNullOrWhiteSpace(modpack.Name) ? "Unnamed" : modpack.Name;
        WriteLog(log, $"[CORE] Checking {modpack.ModList.Count} mod(s) in modpack '{modpackLabel}' for updates...");
        stageProgress?.Invoke("Checking for mod updates...", 0);

        var globalModsById = new Dictionary<string, ModCard_v>(StringComparer.OrdinalIgnoreCase);
        foreach (ModCard_v gm in globalMods)
        {
            if (!string.IsNullOrWhiteSpace(gm.Identifier))
                globalModsById[gm.Identifier] = gm;
            if (!string.IsNullOrWhiteSpace(gm.PermamentUrl))
                globalModsById.TryAdd(gm.PermamentUrl, gm);
            if (!string.IsNullOrWhiteSpace(gm.Modid))
                globalModsById.TryAdd(gm.Modid, gm);
        }

        string modsDirectory = Path.Combine(applicationDirectory, "Mods");
        string pakDirectory = Path.Combine(gameDirectory, "BrickRigs", "Content", "Paks", "~mods");
        string gameModsDirectory = Path.Combine(gameDirectory, "BrickRigs", "Mods");
        string dllModsDirectory = BrmmCoreStorage.GetBrickworksDirectory(gameDirectory);
        string disabledDllsRoot = GetDisabledBrickworksDirectory(applicationDirectory);
        string cachePath = Path.Combine(applicationDirectory, "mods.config");

        Directory.CreateDirectory(modsDirectory);
        Directory.CreateDirectory(pakDirectory);
        Directory.CreateDirectory(gameModsDirectory);
        Directory.CreateDirectory(dllModsDirectory);
        Directory.CreateDirectory(disabledDllsRoot);

        // Clean leftover staging directories inside Mods from any prior interrupted run
        CleanupStaleTempDirectories(modsDirectory, TempStagingPrefix);

        string stagingDirectory = Path.Combine(modsDirectory, TempStagingPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);

        List<ModCacheEntry> existingCache = await Task.Run(() => ReadCache(cachePath), cancellationToken);
        var modNamesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pendingList = new List<(ModpackMod Mod, string DisplayName, bool IsUpdate, int LatestVersionType, int LatestVersion, int? LatestVersionId, DateTime? LatestUpdatedAt)>();
        var updates = new List<PendingModDownload>();

        bool modpackMetadataChanged = false;

        try
        {
            foreach (ModpackMod mod in modpack.ModList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateModId(mod.Modid);

                if (mod.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                {
                    WriteLog(log, $"[CORE] Skipping local mod '{mod.Modid}'.");
                    continue;
                }

                globalModsById.TryGetValue(mod.Modid, out ModCard_v? globalMod);
                bool hasLocalArchive = HasLocalArchive(modsDirectory, mod.Modid);
                string displayName = !string.IsNullOrWhiteSpace(globalMod?.Name) ? globalMod.Name! : mod.Modid;
                modNamesById[mod.Modid] = displayName;

                if (globalMod is null)
                {
                    if (!hasLocalArchive)
                        throw new InvalidOperationException($"No global mod data was supplied for '{mod.Modid}', and no downloaded copy is available.");

                    WriteLog(log, $"[CORE] Mod '{mod.Modid}' was not found in global mod list; using existing local archive.");
                    continue;
                }

                ModVersionInfo? targetVersion = BrmmCoreStorage.ResolveModVersion(
                    globalMod,
                    mod.Version,
                    mod.PinVersionId ? mod.VersionId : null,
                    allowFallback: false);

                int latestVersionType = targetVersion?.Type ?? mod.Version;
                int latestModVersion = targetVersion is not null
                    ? (targetVersion.ModVersion == 0 && globalMod.Versions.Length == 1 && globalMod.ModVersion > 0
                        ? globalMod.ModVersion
                        : targetVersion.ModVersion)
                    : globalMod.ModVersion;
                int? latestVersionId = targetVersion?.Id ?? (mod.PinVersionId ? mod.VersionId : null);
                DateTime? latestUpdatedAt = targetVersion?.UpdatedAt;

                ModCacheEntry? cachedEntry = existingCache.FirstOrDefault(
                    e => string.Equals(e.Modid, mod.Modid, StringComparison.OrdinalIgnoreCase));

                bool cachedArchiveMatchesVariant =
                    cachedEntry is not null &&
                    cachedEntry.ModVersion.HasValue &&
                    cachedEntry.ModVersion.Value == latestModVersion &&
                    (!cachedEntry.Version.HasValue || cachedEntry.Version.Value == latestVersionType) &&
                    (!latestVersionId.HasValue || (cachedEntry.VersionId.HasValue && cachedEntry.VersionId.Value == latestVersionId.Value)) &&
                    (!latestUpdatedAt.HasValue || (cachedEntry.UpdatedAt.HasValue && AreDatesEquivalent(cachedEntry.UpdatedAt.Value, latestUpdatedAt.Value)));

                bool modpackDateOutdated =
                    latestUpdatedAt.HasValue &&
                    (!mod.UpdatedAt.HasValue || !AreDatesEquivalent(latestUpdatedAt.Value, mod.UpdatedAt.Value));

                bool versionChanged = latestModVersion != mod.ModVersion;
                bool versionIdChanged = latestVersionId.HasValue && mod.VersionId != latestVersionId.Value;

                bool needsUpdate =
                    versionChanged ||
                    modpackDateOutdated ||
                    versionIdChanged ||
                    !cachedArchiveMatchesVariant;

                if (!needsUpdate && hasLocalArchive)
                {
                    if (targetVersion is not null && !mod.VersionId.HasValue)
                    {
                        mod.VersionId = targetVersion.Id;
                        modpackMetadataChanged = true;
                    }

                    WriteLog(log, $"[CORE] Mod '{displayName}' ({mod.Modid}) is up to date (v{latestModVersion}).");
                    continue;
                }

                var reasons = new List<string>();
                if (!hasLocalArchive)
                    reasons.Add("missing local archive");
                if (versionChanged)
                    reasons.Add($"ModVersion {mod.ModVersion} -> {latestModVersion}");
                if (versionIdChanged)
                    reasons.Add($"VersionId {mod.VersionId?.ToString(CultureInfo.InvariantCulture) ?? "none"} -> {latestVersionId?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
                if (modpackDateOutdated)
                    reasons.Add($"update_time {mod.UpdatedAt?.ToString("u") ?? "none"} -> {latestUpdatedAt?.ToString("u")}");
                if (hasLocalArchive && !cachedArchiveMatchesVariant)
                    reasons.Add("local cache mismatch");

                bool isUpdate = hasLocalArchive;
                WriteLog(
                    log,
                    isUpdate
                        ? $"[CORE] Update detected for mod '{displayName}' ({mod.Modid}) [{string.Join(", ", reasons)}]."
                        : $"[CORE] Mod '{displayName}' ({mod.Modid}) queued for download [{string.Join(", ", reasons)}].");

                pendingList.Add((mod, displayName, isUpdate, latestVersionType, latestModVersion, latestVersionId, latestUpdatedAt));
            }

            int totalToDownload = pendingList.Count;
            int downloadedCount = 0;

            if (totalToDownload == 0)
            {
                WriteLog(log, "[CORE] All mods are up to date. Nothing to download.");
                downloadProgress?.Invoke(100);
                stageProgress?.Invoke("Downloading Mods", 100);
            }
            else
            {
                int updateCount = pendingList.Count(p => p.IsUpdate);
                int newCount = totalToDownload - updateCount;
                WriteLog(log, $"[CORE] Starting download queue: {updateCount} update(s), {newCount} new mod(s).");
                stageProgress?.Invoke("Downloading Mods", 0);

                foreach (var item in pendingList)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int startPct = Math.Max(1, downloadedCount * 100 / totalToDownload);
                    string actionLabel = item.IsUpdate ? "Updating" : "Downloading";
                    string stageLabel = $"{actionLabel} {item.DisplayName} ({downloadedCount + 1}/{totalToDownload})";

                    WriteLog(log, $"[CORE] {actionLabel} mod '{item.DisplayName}' ({item.Mod.Modid}) [{downloadedCount + 1}/{totalToDownload}]...");
                    stageProgress?.Invoke(stageLabel, startPct);

                    int lastReportedPct = startPct;
                    long lastReportTicks = Environment.TickCount64;
                    bool reportedUnknownLength = false;

                    string stagedPath = Path.Combine(stagingDirectory, item.Mod.Modid);
                    string extension = await DownloadModAsync(
                        item.Mod,
                        item.LatestVersionType,
                        item.LatestVersionId,
                        token,
                        stagedPath,
                        fileFraction =>
                        {
                            if (fileFraction < 0)
                            {
                                if (!reportedUnknownLength)
                                {
                                    reportedUnknownLength = true;
                                    stageProgress?.Invoke(stageLabel, -2);
                                }
                                return;
                            }

                            double overallFraction = (downloadedCount + fileFraction) / totalToDownload;
                            int pct = Math.Clamp((int)(overallFraction * 100), 1, 99);
                            long now = Environment.TickCount64;

                            if (pct != lastReportedPct && (now - lastReportTicks >= 50 || pct >= 99))
                            {
                                lastReportedPct = pct;
                                lastReportTicks = now;
                                downloadProgress?.Invoke(pct);
                                stageProgress?.Invoke(stageLabel, pct);
                            }
                        },
                        cancellationToken);

                    long sizeKb = new FileInfo(stagedPath + extension).Length / 1024;

                    updates.Add(new PendingModDownload(
                        item.Mod,
                        item.DisplayName,
                        item.IsUpdate,
                        item.LatestVersionType,
                        item.LatestVersion,
                        item.LatestVersionId,
                        item.LatestUpdatedAt,
                        stagedPath + extension,
                        extension));

                    downloadedCount++;
                    int donePct = Math.Max(1, downloadedCount * 100 / totalToDownload);
                    string doneLabel = item.IsUpdate ? "Updated" : "Downloaded";
                    WriteLog(log, $"[CORE] {doneLabel} '{item.DisplayName}' ({item.Mod.Modid}) -> '{item.Mod.Modid}{extension}' ({sizeKb} KB).");
                    downloadProgress?.Invoke(donePct);
                    stageProgress?.Invoke($"{doneLabel} {item.DisplayName} ({downloadedCount}/{totalToDownload})", donePct);
                }

                stageProgress?.Invoke("Downloading Mods", 100);
                await Task.Delay(250, cancellationToken);
            }

            int totalToInstall = modpack.ModList.Count(m => m.Enable);
            int installedCount = 0;
            stageProgress?.Invoke("Loading Mods", 0);

            if (updates.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (PendingModDownload update in updates)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        WriteLog(
                            log,
                            update.IsUpdate
                                ? $"[CORE] Replacing old archive for updated mod '{update.DisplayName}' ({update.Mod.Modid})..."
                                : $"[CORE] Storing downloaded mod '{update.DisplayName}' ({update.Mod.Modid})...");

                        RemoveInstalledMod(update.Mod.Modid, cachePath, applicationDirectory, pakDirectory, gameModsDirectory, dllModsDirectory, disabledDllsRoot, log);

                        string destination = Path.Combine(modsDirectory, update.Mod.Modid + update.Extension);
                        foreach (string ext in SupportedModExtensions)
                        {
                            if (ext.Equals(update.Extension, StringComparison.OrdinalIgnoreCase))
                                continue;

                            string otherArchive = Path.Combine(modsDirectory, update.Mod.Modid + ext);
                            if (File.Exists(otherArchive))
                            {
                                ClearReadOnly(otherArchive);
                                File.Delete(otherArchive);
                                WriteLog(log, $"[CORE] Removed old archive format '{otherArchive}'.");
                            }
                        }

                        MoveFileCrossDevice(update.StagedPath, destination, overwrite: true);
                        update.Mod.Version = update.LatestVersionType;
                        update.Mod.ModVersion = update.LatestVersion;
                        update.Mod.VersionId = update.LatestVersionId;
                        update.Mod.UpdatedAt = update.LatestUpdatedAt;
                        modpackMetadataChanged = true;

                        WriteLog(
                            log,
                            update.IsUpdate
                                ? $"[CORE] Applied update for '{update.DisplayName}' ({update.Mod.Modid}) -> '{destination}' (v{update.LatestVersion})."
                                : $"[CORE] Saved '{update.DisplayName}' ({update.Mod.Modid}) -> '{destination}' (v{update.LatestVersion}).");
                    }
                }, cancellationToken);
            }

            WriteLog(log, $"[CORE] Disabling all mods in GameDir='{gameDirectory}'...");
            await Task.Run(
                () => DisableAllMods(gameDirectory, pakDirectory, gameModsDirectory, dllModsDirectory, disabledDllsRoot, log),
                cancellationToken);

            List<ModCacheEntry> cache = await Task.Run(() => ReadCache(cachePath), cancellationToken);

            bool hasEnabledDllMod =
                string.Equals(modpack.ModLoader, "Brickworks", StringComparison.OrdinalIgnoreCase) ||
                modpack.ModList.Any(mod =>
                    mod.Enable && File.Exists(Path.Combine(modsDirectory, mod.Modid + ".dll")));

            if (hasEnabledDllMod && !BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
            {
                await EnsureBrickworksInstalledAsync(gameDirectory, cancellationToken, stageProgress, log);
            }

            foreach (ModpackMod mod in modpack.ModList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string displayName = modNamesById.TryGetValue(mod.Modid, out string? knownName) ? knownName : mod.Modid;

                if (!mod.Enable)
                {
                    WriteLog(log, $"[CORE] Mod '{displayName}' ({mod.Modid}) is disabled; skipping installation.");
                    if (updates.Any(u => string.Equals(u.Mod.Modid, mod.Modid, StringComparison.OrdinalIgnoreCase)))
                    {
                        SetCacheEntry(cache, mod.Modid, string.Empty, mod);
                        await Task.Run(() => WriteCache(cachePath, cache), cancellationToken);
                    }
                    continue;
                }

                int beforeInstallPct = totalToInstall == 0 ? 100 : Math.Max(1, installedCount * 100 / totalToInstall);
                string loadingStageLabel = $"Loading {displayName} ({installedCount + 1}/{totalToInstall})";
                WriteLog(log, $"[CORE] Loading mod '{displayName}' ({mod.Modid}) [{installedCount + 1}/{totalToInstall}]...");
                stageProgress?.Invoke(loadingStageLabel, beforeInstallPct);

                int lastReportedInstallPct = beforeInstallPct;
                long lastInstallTicks = Environment.TickCount64;

                await Task.Run(() => InstallModSync(
                    mod,
                    modsDirectory,
                    gameModsDirectory,
                    pakDirectory,
                    dllModsDirectory,
                    disabledDllsRoot,
                    cache,
                    fraction =>
                    {
                        if (totalToInstall <= 0)
                            return;

                        double overall = (installedCount + Math.Clamp(fraction, 0.0, 1.0)) / totalToInstall;
                        int pct = Math.Clamp((int)(overall * 100), 1, 99);
                        long now = Environment.TickCount64;
                        if (pct != lastReportedInstallPct && (now - lastInstallTicks >= 75 || pct >= 99))
                        {
                            lastReportedInstallPct = pct;
                            lastInstallTicks = now;
                            stageProgress?.Invoke(loadingStageLabel, pct);
                        }
                    },
                    cancellationToken,
                    log), cancellationToken);

                // Persist cache after each installed mod so large extracted ZIPs are remembered even if a later mod fails
                await Task.Run(() => WriteCache(cachePath, cache), cancellationToken);

                installedCount++;
                int installPct = totalToInstall == 0 ? 100 : Math.Max(1, installedCount * 100 / totalToInstall);
                stageProgress?.Invoke($"Loaded {displayName} ({installedCount}/{totalToInstall})", installPct);
            }

            await Task.Run(() => WriteCache(cachePath, cache), cancellationToken);

            if (modpackMetadataChanged && BrmmCoreStorage.IsValidModpackName(modpack.Name))
            {
                await Task.Run(() => BrmmCoreStorage.SaveModpack(applicationDirectory, modpack), cancellationToken);
                WriteLog(log, $"[CORE] Saved updated metadata for modpack '{modpack.Name}'.");
            }

            stageProgress?.Invoke("Loading Mods", 100);
            if (totalToInstall > 0)
                await Task.Delay(200, cancellationToken);

            downloadProgress?.Invoke(100);
            WriteLog(log, $"[CORE] Finished loading modpack '{modpackLabel}': {installedCount} mod(s) enabled, {updates.Count(u => u.IsUpdate)} updated.");
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
            {
                try
                {
                    ClearDirectoryReadOnly(stagingDirectory);
                    Directory.Delete(stagingDirectory, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup
                }
            }
        }
    }

    private static string GetPakTargetFileName(string modId) =>
        modId.EndsWith("_P", StringComparison.Ordinal) ? modId + ".pak" : modId + "_P.pak";

    private static void WriteLog(Action<string>? log, string message)
    {
        Trace.WriteLine(message);
        log?.Invoke(message);
    }

    private static DateTime NormalizeUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime();

    private static bool AreDatesEquivalent(DateTime a, DateTime b) =>
        Math.Abs((NormalizeUtc(a) - NormalizeUtc(b)).TotalSeconds) <= 1.0;

    private static void MoveFileCrossDevice(string sourcePath, string destPath, bool overwrite = true)
    {
        string? destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        if (File.Exists(destPath))
            ClearReadOnly(destPath);

        try
        {
            File.Move(sourcePath, destPath, overwrite);
        }
        catch (IOException)
        {
            File.Copy(sourcePath, destPath, overwrite);
            ClearReadOnly(sourcePath);
            File.Delete(sourcePath);
        }
    }

    private static void MoveDirectoryCrossDevice(string sourceDir, string destDir)
    {
        if (Directory.Exists(destDir) || File.Exists(destDir))
            throw new IOException($"Target '{destDir}' already exists.");

        string? parentDir = Path.GetDirectoryName(destDir);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        try
        {
            Directory.Move(sourceDir, destDir);
        }
        catch (IOException) when (!Directory.Exists(destDir) && !File.Exists(destDir))
        {
            CopyDirectoryRecursive(sourceDir, destDir);
            ClearDirectoryReadOnly(sourceDir);
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSubDir = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSubDir);
        }
    }

    private static string GetDisabledBrickworksDirectory(string applicationDirectory) =>
        Path.Combine(applicationDirectory, "DisabledDlls");

    private static bool HasLocalArchive(string modsDirectory, string modId) =>
        SupportedModExtensions.Any(ext => File.Exists(Path.Combine(modsDirectory, modId + ext)));

    private async Task<HttpResponseMessage> PostJsonAsync<T>(string relativePath, T body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_apiBaseUri, relativePath))
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json")
        };

        HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string error = await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();
            throw new HttpRequestException($"BRMM API request '{relativePath}' failed: {error}");
        }

        return response;
    }

    private static async Task<T> DeserializeResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        T? value = await JsonSerializer.DeserializeAsync<T>(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            JsonOptions,
            cancellationToken);

        return value ?? throw new JsonException($"The BRMM API returned an empty or invalid {typeof(T).Name} response.");
    }

    private async Task<string> DownloadModAsync(
        ModpackMod mod,
        int versionType,
        int? versionId,
        string token,
        string stagedPath,
        Action<double>? fileProgress,
        CancellationToken cancellationToken)
    {
        string version = versionType.ToString(CultureInfo.InvariantCulture);
        string url = versionId is > 0
            ? $"download/{Uri.EscapeDataString(mod.Modid)}?version={Uri.EscapeDataString(version)}&versionId={versionId.Value.ToString(CultureInfo.InvariantCulture)}&token={Uri.EscapeDataString(token)}"
            : $"download/{Uri.EscapeDataString(mod.Modid)}?version={Uri.EscapeDataString(version)}&token={Uri.EscapeDataString(token)}";
#if RELEASE || DEBUG
        var baseUri = _apiBaseUri;
#else
        var baseUri = new Uri("https://localhost:32769/");
#endif

        using var response = await _httpClient.GetAsync(
            new Uri(baseUri, url),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        string extension = GetDownloadExtension(response.Content.Headers.ContentDisposition);
        string stagedFile = stagedPath + extension;
        long? totalBytes = response.Content.Headers.ContentLength;

        if (totalBytes is null or <= 0)
            fileProgress?.Invoke(-1);

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(stagedFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int bytesRead;

        while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            totalRead += bytesRead;

            if (totalBytes is > 0)
                fileProgress?.Invoke((double)totalRead / totalBytes.Value);
        }

        fileProgress?.Invoke(1.0);
        return extension;
    }

    private static string GetDownloadExtension(ContentDispositionHeaderValue? disposition)
    {
        string? filename = disposition?.FileNameStar ?? disposition?.FileName;
        string extension = filename is null ? ".pak" : Path.GetExtension(filename.Trim('"'));
        if (!SupportedModExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"The mod download has unsupported file extension '{extension}'.");
        return extension.ToLowerInvariant();
    }

    private static void InstallModSync(
        ModpackMod mod,
        string modsDirectory,
        string gameModsDirectory,
        string pakDirectory,
        string dllModsDirectory,
        string disabledDllsRoot,
        List<ModCacheEntry> cache,
        Action<double>? extractProgress,
        CancellationToken cancellationToken,
        Action<string>? log = null)
    {
        string pakPath = Path.Combine(modsDirectory, mod.Modid + ".pak");
        string dllPath = Path.Combine(modsDirectory, mod.Modid + ".dll");
        string zipPath = Path.Combine(modsDirectory, mod.Modid + ".zip");

        ModCacheEntry? cached = cache.FirstOrDefault(entry => string.Equals(entry.Modid, mod.Modid, StringComparison.OrdinalIgnoreCase));
        if (!File.Exists(pakPath) && !File.Exists(dllPath) && cached is not null && !string.IsNullOrWhiteSpace(cached.Mod_filename))
        {
            string cachedPath = Path.GetFullPath(cached.Mod_filename);
            if (IsWithin(cachedPath, Path.GetFullPath(gameModsDirectory)) && Directory.Exists(cachedPath))
            {
                EnableCachedMod(mod.Modid, cache, gameModsDirectory, pakDirectory, dllModsDirectory, disabledDllsRoot);
                SetCacheEntry(cache, mod.Modid, cachedPath, mod);
                WriteLog(log, $"[CORE] Enabled cached mod '{mod.Modid}' -> '{cachedPath}'");
                return;
            }
        }

        if (File.Exists(pakPath))
        {
            string targetPath = Path.Combine(pakDirectory, GetPakTargetFileName(mod.Modid));
            string disabledPath = targetPath + "_disable";
            if (File.Exists(disabledPath))
                File.Delete(disabledPath);

            // Clean up legacy .pak without _P suffix
            string legacyPakPath = Path.Combine(pakDirectory, mod.Modid + ".pak");
            if (!string.Equals(legacyPakPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(legacyPakPath))
                    File.Delete(legacyPakPath);
                if (File.Exists(legacyPakPath + "_disable"))
                    File.Delete(legacyPakPath + "_disable");
            }

            if (File.Exists(targetPath))
                ClearReadOnly(targetPath);

            File.Copy(pakPath, targetPath, overwrite: true);
            SetCacheEntry(cache, mod.Modid, targetPath, mod);
            WriteLog(log, $"[CORE] Installed PAK mod '{mod.Modid}' -> '{targetPath}'");
            return;
        }

        if (File.Exists(dllPath))
        {
            string targetPath = Path.Combine(dllModsDirectory, mod.Modid + ".dll");
            string disabledInFolder = Path.Combine(disabledDllsRoot, "standalone", mod.Modid + ".dll");
            string legacyDisabledExt = targetPath + "_disable";
            string legacyUnderscore = Path.Combine(dllModsDirectory, "_" + mod.Modid + ".dll");

            if (File.Exists(disabledInFolder))
                File.Delete(disabledInFolder);
            if (File.Exists(legacyDisabledExt))
                File.Delete(legacyDisabledExt);
            if (File.Exists(legacyUnderscore))
                File.Delete(legacyUnderscore);

            Directory.CreateDirectory(dllModsDirectory);
            if (File.Exists(targetPath))
                ClearReadOnly(targetPath);

            File.Copy(dllPath, targetPath, overwrite: true);
            SetCacheEntry(cache, mod.Modid, targetPath, mod);
            WriteLog(log, $"[CORE] Installed DLL mod '{mod.Modid}' -> '{targetPath}'");
            return;
        }

        if (!File.Exists(zipPath))
            throw new FileNotFoundException($"No downloaded archive exists for mod '{mod.Modid}'.", zipPath);

        if (cached is not null && !string.IsNullOrWhiteSpace(cached.Mod_filename))
        {
            string cachedPath = Path.GetFullPath(cached.Mod_filename);
            if (IsWithin(cachedPath, Path.GetFullPath(gameModsDirectory)) && Directory.Exists(cachedPath))
            {
                EnableCachedMod(mod.Modid, cache, gameModsDirectory, pakDirectory, dllModsDirectory, disabledDllsRoot);
                SetCacheEntry(cache, mod.Modid, cachedPath, mod);
                WriteLog(log, $"[CORE] Enabled cached ZIP mod '{mod.Modid}' -> '{cachedPath}'");
                return;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Extract directly inside gameModsDirectory so moving into targetPath is an instant same-volume rename
        Directory.CreateDirectory(gameModsDirectory);
        string extractionDirectory = Path.Combine(gameModsDirectory, TempExtractPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extractionDirectory);
        try
        {
            ExtractZipWithCancellation(zipPath, extractionDirectory, cancellationToken, extractProgress);

            string[] rootDirectories = Directory.GetDirectories(extractionDirectory);
            string[] rootFiles = Directory.GetFiles(extractionDirectory);
            string targetPath;

            if (rootDirectories.Length == 1 && rootFiles.Length == 0)
            {
                string folderName = Path.GetFileName(rootDirectories[0]);
                targetPath = Path.Combine(gameModsDirectory, folderName);
                DeleteExistingTargetAndDisabledCompanion(targetPath, gameModsDirectory, disabledDllsRoot, log);
                MoveDirectoryCrossDevice(rootDirectories[0], targetPath);
            }
            else
            {
                targetPath = Path.Combine(gameModsDirectory, mod.Modid);
                DeleteExistingTargetAndDisabledCompanion(targetPath, gameModsDirectory, disabledDllsRoot, log);
                MoveDirectoryCrossDevice(extractionDirectory, targetPath);
            }

            SetCacheEntry(cache, mod.Modid, targetPath, mod);
            WriteLog(log, $"[CORE] Installed ZIP mod '{mod.Modid}' -> '{targetPath}'");
        }
        finally
        {
            if (Directory.Exists(extractionDirectory))
            {
                try
                {
                    ClearDirectoryReadOnly(extractionDirectory);
                    Directory.Delete(extractionDirectory, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup
                }
            }
        }
    }

    private static void ExtractZipWithCancellation(
        string zipPath,
        string destinationDirectory,
        CancellationToken cancellationToken,
        Action<double>? progress = null)
    {
        string fullDestRoot = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);

        long totalUncompressed = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.Length > 0)
                totalUncompressed += entry.Length;
        }

        long processedBytes = 0;
        byte[] buffer = new byte[131072]; // 128 KB

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relativePath = entry.FullName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            if (string.IsNullOrEmpty(relativePath))
                continue;

            string destPath = Path.GetFullPath(Path.Combine(destinationDirectory, relativePath));
            if (!destPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Zip entry '{entry.FullName}' resolves outside target directory.");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            string? parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using Stream entryStream = entry.Open();
            using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: false);

            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                fileStream.Write(buffer, 0, read);
                processedBytes += read;

                if (progress is not null && totalUncompressed > 0)
                    progress(Math.Clamp((double)processedBytes / totalUncompressed, 0.0, 1.0));
            }
        }

        progress?.Invoke(1.0);
    }

    private static void DeleteExistingTargetAndDisabledCompanion(
        string targetPath,
        string gameModsDirectory,
        string disabledDllsRoot,
        Action<string>? log)
    {
        if (File.Exists(targetPath))
        {
            ClearReadOnly(targetPath);
            File.Delete(targetPath);
            WriteLog(log, $"[CORE] Removed existing file '{targetPath}' before installing mod.");
        }
        else if (Directory.Exists(targetPath))
        {
            ClearDirectoryReadOnly(targetPath);
            Directory.Delete(targetPath, recursive: true);
            WriteLog(log, $"[CORE] Replaced existing mod folder '{targetPath}'.");
        }

        if (IsWithin(Path.GetFullPath(targetPath), Path.GetFullPath(gameModsDirectory)))
        {
            string rel = Path.GetRelativePath(gameModsDirectory, targetPath);
            string disabledCompanion = Path.Combine(disabledDllsRoot, "mods", rel);
            if (Directory.Exists(disabledCompanion))
            {
                ClearDirectoryReadOnly(disabledCompanion);
                Directory.Delete(disabledCompanion, recursive: true);
            }
        }
    }

    private static void CleanupStaleTempDirectories(string parentDirectory, string prefix)
    {
        if (!Directory.Exists(parentDirectory))
            return;

        foreach (string dir in Directory.GetDirectories(parentDirectory, prefix + "*", SearchOption.TopDirectoryOnly))
        {
            try
            {
                ClearDirectoryReadOnly(dir);
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Ignore locked temp folders
            }
        }
    }

    private static void DisableAllMods(
        string gameDirectory,
        string pakDirectory,
        string gameModsDirectory,
        string dllModsDirectory,
        string disabledDllsRoot,
        Action<string>? log = null)
    {
        CleanupStaleTempDirectories(gameModsDirectory, TempExtractPrefix);

        foreach (string directory in new[] { pakDirectory, gameModsDirectory })
        {
            if (!Directory.Exists(directory))
                continue;

            foreach (string pakPath in Directory.GetFiles(directory, "*.pak", SearchOption.AllDirectories))
                MoveFileCrossDevice(pakPath, pakPath + "_disable", overwrite: true);
        }

        MoveDllsToDisabled(dllModsDirectory, Path.Combine(disabledDllsRoot, "standalone"), log);

        string legacyWin64Brickworks = Path.Combine(gameDirectory, "BrickRigs", "Binaries", "Win64", "brickworks");
        if (!string.Equals(legacyWin64Brickworks, dllModsDirectory, StringComparison.OrdinalIgnoreCase))
            MoveDllsToDisabled(legacyWin64Brickworks, Path.Combine(disabledDllsRoot, "legacy_win64"), log);

        MoveDllsToDisabled(gameModsDirectory, Path.Combine(disabledDllsRoot, "mods"), log);
    }

    private static void MoveDllsToDisabled(string sourceRoot, string disabledTargetRoot, Action<string>? log = null)
    {
        if (!Directory.Exists(sourceRoot))
        {
            WriteLog(log, $"[CORE] Skip DLL scan (not found): '{sourceRoot}'");
            return;
        }

        string[] files = Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories);
        int moved = 0;

        foreach (string filePath in files)
        {
            string fileName = Path.GetFileName(filePath);
            bool isDll = fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            bool isLegacyDisabledDll = fileName.EndsWith(".dll_disable", StringComparison.OrdinalIgnoreCase);
            if (!isDll && !isLegacyDisabledDll)
                continue;

            string cleanName = isLegacyDisabledDll ? fileName[..^"_disable".Length] : fileName;
            cleanName = cleanName.TrimStart('_');
            if (SharedRuntimeDlls.Contains(cleanName))
            {
                WriteLog(log, $"[CORE] Kept runtime DLL: '{filePath}'");
                continue;
            }

            string relativeDir = Path.GetDirectoryName(Path.GetRelativePath(sourceRoot, filePath)) ?? string.Empty;
            string destDir = string.IsNullOrEmpty(relativeDir) || relativeDir == "."
                ? disabledTargetRoot
                : Path.Combine(disabledTargetRoot, relativeDir);

            Directory.CreateDirectory(destDir);
            string destPath = Path.Combine(destDir, cleanName);

            ClearReadOnly(filePath);
            MoveFileCrossDevice(filePath, destPath, overwrite: true);
            moved++;
            WriteLog(log, $"[CORE] Disabled DLL: '{filePath}' -> '{destPath}'");
        }

        WriteLog(log, $"[CORE] Scanned '{sourceRoot}' ({files.Length} total files) — moved {moved} DLL(s).");
    }

    private static void ClearReadOnly(string path)
    {
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
    }

    private static void ClearDirectoryReadOnly(string directory)
    {
        if (!Directory.Exists(directory))
            return;

        foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
        {
            try { ClearReadOnly(file); } catch { }
        }
    }

    private static void RemoveInstalledMod(
        string modId,
        string cachePath,
        string applicationDirectory,
        string pakDirectory,
        string gameModsDirectory,
        string dllModsDirectory,
        string disabledDllsRoot,
        Action<string>? log = null)
    {
        List<ModCacheEntry> cache = ReadCache(cachePath);
        ModCacheEntry? cached = cache.FirstOrDefault(entry => string.Equals(entry.Modid, modId, StringComparison.OrdinalIgnoreCase));
        if (cached is not null)
        {
            if (!string.IsNullOrWhiteSpace(cached.Mod_filename))
            {
                string cachedPath = Path.GetFullPath(cached.Mod_filename);
                string appMods = Path.GetFullPath(Path.Combine(applicationDirectory, "Mods"));
                string gameMods = Path.GetFullPath(gameModsDirectory);
                string gamePaks = Path.GetFullPath(pakDirectory);
                string gameDlls = Path.GetFullPath(dllModsDirectory);
                if (IsWithin(cachedPath, appMods) || IsWithin(cachedPath, gameMods) || IsWithin(cachedPath, gamePaks) || IsWithin(cachedPath, gameDlls))
                {
                    if (File.Exists(cachedPath))
                    {
                        ClearReadOnly(cachedPath);
                        File.Delete(cachedPath);
                        WriteLog(log, $"[CORE] Removed old installed file '{cachedPath}'.");
                    }
                    else if (Directory.Exists(cachedPath))
                    {
                        ClearDirectoryReadOnly(cachedPath);
                        Directory.Delete(cachedPath, recursive: true);
                        WriteLog(log, $"[CORE] Removed old installed folder '{cachedPath}'.");
                    }
                }

                if (IsWithin(cachedPath, gameMods))
                {
                    string disabledCompanionFolder = Path.Combine(disabledDllsRoot, "mods", Path.GetRelativePath(gameModsDirectory, cachedPath));
                    if (Directory.Exists(disabledCompanionFolder))
                    {
                        ClearDirectoryReadOnly(disabledCompanionFolder);
                        Directory.Delete(disabledCompanionFolder, recursive: true);
                    }
                }
            }

            cache.Remove(cached);
            WriteCache(cachePath, cache);
        }

        string extractedFallbackDir = Path.Combine(gameModsDirectory, modId);
        if (Directory.Exists(extractedFallbackDir))
        {
            ClearDirectoryReadOnly(extractedFallbackDir);
            Directory.Delete(extractedFallbackDir, recursive: true);
        }

        string pakPath = Path.Combine(pakDirectory, GetPakTargetFileName(modId));
        if (File.Exists(pakPath))
            File.Delete(pakPath);
        if (File.Exists(pakPath + "_disable"))
            File.Delete(pakPath + "_disable");

        string legacyPakPath = Path.Combine(pakDirectory, modId + ".pak");
        if (!string.Equals(legacyPakPath, pakPath, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(legacyPakPath))
                File.Delete(legacyPakPath);
            if (File.Exists(legacyPakPath + "_disable"))
                File.Delete(legacyPakPath + "_disable");
        }

        string dllPath = Path.Combine(dllModsDirectory, modId + ".dll");
        if (File.Exists(dllPath))
            File.Delete(dllPath);
        string disabledDllPath = Path.Combine(disabledDllsRoot, "standalone", modId + ".dll");
        if (File.Exists(disabledDllPath))
            File.Delete(disabledDllPath);
        if (File.Exists(dllPath + "_disable"))
            File.Delete(dllPath + "_disable");
        string legacyUnderscore = Path.Combine(dllModsDirectory, "_" + modId + ".dll");
        if (File.Exists(legacyUnderscore))
            File.Delete(legacyUnderscore);
    }

    private static void EnableCachedMod(
        string modId,
        List<ModCacheEntry> cache,
        string gameModsDirectory,
        string pakDirectory,
        string dllModsDirectory,
        string disabledDllsRoot)
    {
        ModCacheEntry? entry = cache.FirstOrDefault(item => string.Equals(item.Modid, modId, StringComparison.OrdinalIgnoreCase));
        if (entry is null || string.IsNullOrWhiteSpace(entry.Mod_filename))
            return;

        string path = Path.GetFullPath(entry.Mod_filename);
        if (!IsWithin(path, Path.GetFullPath(gameModsDirectory)) &&
            !IsWithin(path, Path.GetFullPath(pakDirectory)) &&
            !IsWithin(path, Path.GetFullPath(dllModsDirectory)))
            return;

        if (File.Exists(path + "_disable"))
            MoveFileCrossDevice(path + "_disable", path, overwrite: true);

        if (Directory.Exists(path))
        {
            foreach (string disabledFile in Directory.GetFiles(path, "*.pak_disable", SearchOption.AllDirectories))
            {
                string enabledFile = disabledFile[..^"_disable".Length];
                MoveFileCrossDevice(disabledFile, enabledFile, overwrite: true);
            }

            if (IsWithin(path, Path.GetFullPath(gameModsDirectory)))
            {
                string relativeModFolder = Path.GetRelativePath(gameModsDirectory, path);
                string disabledModFolder = Path.Combine(disabledDllsRoot, "mods", relativeModFolder);
                if (Directory.Exists(disabledModFolder))
                {
                    foreach (string disabledDll in Directory.GetFiles(disabledModFolder, "*.dll", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(disabledModFolder, disabledDll);
                        string dest = Path.Combine(path, rel);
                        MoveFileCrossDevice(disabledDll, dest, overwrite: true);
                    }
                }
            }
        }

        if (IsWithin(path, Path.GetFullPath(dllModsDirectory)))
        {
            string rel = Path.GetRelativePath(dllModsDirectory, path);
            string fileName = Path.GetFileName(rel).TrimStart('_');
            string relDir = Path.GetDirectoryName(rel) ?? string.Empty;
            string disabledDll = Path.Combine(disabledDllsRoot, "standalone", relDir, fileName);
            string enabledDll = Path.Combine(dllModsDirectory, relDir, fileName);
            if (File.Exists(disabledDll))
                MoveFileCrossDevice(disabledDll, enabledDll, overwrite: true);
        }
    }

    private static List<ModCacheEntry> ReadCache(string cachePath)
    {
        if (!File.Exists(cachePath))
            return new List<ModCacheEntry>();

        return JsonSerializer.Deserialize<List<ModCacheEntry>>(File.ReadAllText(cachePath), JsonOptions)
            ?? throw new JsonException($"The mod cache '{cachePath}' contains invalid JSON.");
    }

    private static void WriteCache(string cachePath, List<ModCacheEntry> cache)
    {
        string? directory = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(cachePath, JsonSerializer.Serialize(cache, JsonOptions));
    }

    private static void SetCacheEntry(List<ModCacheEntry> cache, string modId, string path, ModpackMod mod)
    {
        cache.RemoveAll(entry => string.Equals(entry.Modid, modId, StringComparison.OrdinalIgnoreCase));
        cache.Add(new ModCacheEntry
        {
            Modid = modId,
            Mod_filename = path,
            Version = mod.Version,
            VersionId = mod.VersionId,
            ModVersion = mod.ModVersion,
            UpdatedAt = mod.UpdatedAt
        });
    }

    private static bool IsWithin(string path, string directory)
    {
        string prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateModId(string? modId)
    {
        if (string.IsNullOrWhiteSpace(modId) || modId is "." or ".." ||
            modId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            modId.Contains('/') || modId.Contains('\\'))
            throw new InvalidDataException($"Invalid mod identifier '{modId}'.");
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    private sealed class AccountRequest
    {
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("assets")] public List<GitHubReleaseAsset> Assets { get; set; } = new();
    }

    private sealed class GitHubReleaseAsset
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
    }

    private sealed record PendingModDownload(
        ModpackMod Mod,
        string DisplayName,
        bool IsUpdate,
        int LatestVersionType,
        int LatestVersion,
        int? LatestVersionId,
        DateTime? LatestUpdatedAt,
        string StagedPath,
        string Extension);
}

public sealed class BrmmUser
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("username")] public string? Username { get; set; }
    [JsonPropertyName("bio")] public string? Bio { get; set; }
    [JsonPropertyName("supporttier")] public int SupportTier { get; set; }
    [JsonPropertyName("joindate")] public DateTime JoinDate { get; set; }
}

public sealed class ModCard_v
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("descriptionmd")] public string? DescriptionMarkdown { get; set; }
    [JsonPropertyName("modid")] public string? Modid { get; set; }
    [JsonPropertyName("permamenturl")] public string? PermamentUrl { get; set; }
    [JsonPropertyName("modversion")] public int ModVersion { get; set; }
    [JsonPropertyName("download")] public int Downloads { get; set; }
    [JsonPropertyName("follows")] public int Follows { get; set; }
    [JsonPropertyName("organizationid")] public string? OrganizationId { get; set; }
    [JsonPropertyName("owner")] public BrmmContributor? Owner { get; set; }
    [JsonPropertyName("members")] public BrmmContributor[] Members { get; set; } = Array.Empty<BrmmContributor>();
    [JsonPropertyName("betatesters")] public BrmmContributor[] BetaTesters { get; set; } = Array.Empty<BrmmContributor>();
    [JsonPropertyName("links")] public string[] Links { get; set; } = Array.Empty<string>();
    [JsonPropertyName("create_time")] public DateTime? CreatedAt { get; set; }
    [JsonPropertyName("modpack")] public bool IsModpack { get; set; }
    [JsonPropertyName("tags")] public string[] Tags { get; set; } = Array.Empty<string>();
    [JsonPropertyName("supported_versions")] public string[] SupportedVersions { get; set; } = Array.Empty<string>();
    [JsonPropertyName("versions")] public ModVersionInfo[] Versions { get; set; } = Array.Empty<ModVersionInfo>();

    [JsonIgnore]
    public string? Identifier => !string.IsNullOrWhiteSpace(PermamentUrl) ? PermamentUrl : Modid;

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Identifier ?? "Unnamed mod" : Name;
}

public sealed class BrmmContributor
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("username")] public string? Username { get; set; }
    [JsonPropertyName("supporttier")] public int SupportTier { get; set; }
}

public sealed class ModVersionInfo
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("Version_name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public int Type { get; set; }
    [JsonPropertyName("modversion")] public int ModVersion { get; set; }
    [JsonPropertyName("update_time")] public DateTime? UpdatedAt { get; set; }

    [JsonPropertyName("additional_mods")]
    [JsonConverter(typeof(AdditionalModListConverter))]
    public List<ModCard_v> AdditionalMods { get; set; } = new();
}

internal sealed class AdditionalModListConverter : JsonConverter<List<ModCard_v>>
{
    public override List<ModCard_v> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return new List<ModCard_v>();

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected array for additional_mods.");

        var list = new List<ModCard_v>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
                return list;

            if (reader.TokenType == JsonTokenType.Null)
                continue;

            if (reader.TokenType == JsonTokenType.String)
            {
                string? id = reader.GetString();
                if (!string.IsNullOrWhiteSpace(id))
                    list.Add(new ModCard_v { PermamentUrl = id, Modid = id });
                continue;
            }

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                ModCard_v? card = JsonSerializer.Deserialize<ModCard_v>(ref reader, options);
                if (card is not null)
                    list.Add(card);
                continue;
            }

            reader.Skip();
        }

        throw new JsonException("Unexpected end of JSON while reading additional_mods.");
    }

    public override void Write(Utf8JsonWriter writer, List<ModCard_v> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);
}

public sealed class Modpack
{
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("Description")] public string? Description { get; set; }
    [JsonPropertyName("Author")] public string? Author { get; set; }
    [JsonPropertyName("Imge")] public string? Imge { get; set; }
    [JsonPropertyName("Banner")] public string? Banner { get; set; }
    [JsonPropertyName("Version")] public string? Version { get; set; }
    [JsonPropertyName("ModLoader")] public string? ModLoader { get; set; }
    [JsonPropertyName("LastPlayed")] public DateTime? LastPlayed { get; set; }
    [JsonPropertyName("ModList")] public List<ModpackMod> ModList { get; set; } = new();
}

public sealed class ModpackMod
{
    [JsonPropertyName("Modid")] public string Modid { get; set; } = string.Empty;
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("version_id")] public int? VersionId { get; set; }
    [JsonPropertyName("pin_version_id")] public bool PinVersionId { get; set; }
    [JsonPropertyName("ModVersion")] public int ModVersion { get; set; }
    [JsonPropertyName("update_time")] public DateTime? UpdatedAt { get; set; }
    [JsonPropertyName("Enable")] public bool Enable { get; set; }
}

public sealed class ModCacheEntry
{
    [JsonPropertyName("Modid")] public string Modid { get; set; } = string.Empty;
    [JsonPropertyName("Mod_filename")] public string Mod_filename { get; set; } = string.Empty;
    [JsonPropertyName("version")] public int? Version { get; set; }
    [JsonPropertyName("version_id")] public int? VersionId { get; set; }
    [JsonPropertyName("ModVersion")] public int? ModVersion { get; set; }
    [JsonPropertyName("update_time")] public DateTime? UpdatedAt { get; set; }
}

public sealed class BrmmAdditionalInfo
{
    [JsonPropertyName("tags")] public string[] Tags { get; set; } = Array.Empty<string>();
    [JsonPropertyName("versions")] public string[] Versions { get; set; } = Array.Empty<string>();
    [JsonPropertyName("links")] public string[] Links { get; set; } = Array.Empty<string>();
}