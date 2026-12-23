using System.Diagnostics;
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
        _apiBaseUri = apiBaseUri ?? new Uri("https://exp.brmm.ovh/api/");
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
        using var response = await _httpClient.GetAsync(new Uri(_apiBaseUri, relativeUrl), cancellationToken);
        response.EnsureSuccessStatusCode();
        Modpack modpack = await DeserializeResponseAsync<Modpack>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(modpack.Name))
            throw new JsonException("The downloaded modpack has no name.");

        BrmmCoreStorage.SaveModpack(applicationDirectory, modpack);
        return modpack;
    }

    public async Task<BrmmAdditionalInfo> GetAdditionalInfoModelAsync(CancellationToken cancellationToken = default)
    {
        using var response = await PostJsonAsync("additionalInfo", new { }, cancellationToken);
        return await DeserializeResponseAsync<BrmmAdditionalInfo>(response, cancellationToken);
    }

    public async Task EnsureBrickworksInstalledAsync(
        string gameDirectory,
        CancellationToken cancellationToken = default,
        Action<string, int>? stageProgress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        if (BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
            return;

        string win64Dir = Path.Combine(gameDirectory, "BrickRigs", "Binaries", "Win64");
        if (!Directory.Exists(win64Dir))
            throw new DirectoryNotFoundException($"Brick Rigs Win64 directory not found at '{win64Dir}'.");

        stageProgress?.Invoke("Installing Brickworks", 0);
        Trace.WriteLine($"[CORE] Brickworks not detected in '{win64Dir}'. Downloading latest release from GitHub...");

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
                    Trace.WriteLine($"[CORE] Installed '{fileName}' -> '{destPath}'");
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
                ZipFile.ExtractToDirectory(zipPath, extractDir);
                stageProgress?.Invoke("Installing Brickworks", 80);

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
                    Trace.WriteLine($"[CORE] Installed '{fileName}' -> '{destPath}'");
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
            }

            if (!BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
                throw new InvalidOperationException("Brickrust downloaded, but 'brickworks.dll' or 'xinput1_3.dll' is still missing in Win64.");

            Directory.CreateDirectory(BrmmCoreStorage.GetBrickworksDirectory(gameDirectory));
            stageProgress?.Invoke("Installing Brickworks", 100);
            Trace.WriteLine($"[CORE] Successfully installed brickrust ({release.TagName}) to '{win64Dir}'.");

            if (OperatingSystem.IsLinux())
            {
                Trace.WriteLine("[CORE] Linux/Proton note: ensure Steam launch options include WINEDLLOVERRIDES=\"xinput1_3=n,b\" %command%");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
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
            Action<string, int>? stageProgress = null)
    {
        ArgumentNullException.ThrowIfNull(modpack);
        ArgumentNullException.ThrowIfNull(globalMods);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        if (modpack.ModList is null)
            throw new InvalidDataException("The modpack has no mod list.");

        var globalModsById = globalMods
            .Where(mod => !string.IsNullOrWhiteSpace(mod.Identifier))
            .GroupBy(mod => mod.Identifier!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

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

        var updates = new List<PendingModDownload>();
        string stagingDirectory = Path.Combine(Path.GetTempPath(), "BRMM-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);

        int totalToDownload = 0;
        foreach (ModpackMod mod in modpack.ModList)
        {
            if (mod.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                continue;

            globalModsById.TryGetValue(mod.Modid, out ModCard_v? cachedGlobalMod);
            bool needsUpdate = cachedGlobalMod is not null && cachedGlobalMod.ModVersion != mod.ModVersion;
            bool hasLocalArchive = HasLocalArchive(modsDirectory, mod.Modid);

            if (needsUpdate || !hasLocalArchive)
                totalToDownload++;
        }

        int downloadedCount = 0;
        void ReportDownloadProgress()
        {
            int pct = totalToDownload == 0 ? 100 : Math.Max(1, downloadedCount * 100 / totalToDownload);
            downloadProgress?.Invoke(pct);
            stageProgress?.Invoke("Downloading Mods", pct);
        }

        try
        {
            stageProgress?.Invoke("Downloading Mods", 0);
            if (totalToDownload == 0)
                ReportDownloadProgress();

            foreach (ModpackMod mod in modpack.ModList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateModId(mod.Modid);

                if (mod.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase))
                    continue;

                globalModsById.TryGetValue(mod.Modid, out ModCard_v? globalMod);
                bool needsUpdate = globalMod is not null && globalMod.ModVersion != mod.ModVersion;
                bool hasLocalArchive = HasLocalArchive(modsDirectory, mod.Modid);

                if (!needsUpdate && hasLocalArchive)
                    continue;

                if (globalMod is null)
                    throw new InvalidOperationException($"No global mod data was supplied for '{mod.Modid}', and no downloaded copy is available.");

                string stagedPath = Path.Combine(stagingDirectory, mod.Modid);
                string extension = await DownloadModAsync(mod, token, stagedPath, cancellationToken);
                updates.Add(new PendingModDownload(mod, globalMod.ModVersion, stagedPath + extension, extension));

                downloadedCount++;
                ReportDownloadProgress();
            }

            if (totalToDownload > 0)
            {
                stageProgress?.Invoke("Downloading Mods", 100);
                await Task.Delay(250, cancellationToken);
            }

            int totalToInstall = modpack.ModList.Count(m => m.Enable);
            int installedCount = 0;
            stageProgress?.Invoke("Loading Mods", 0);

            foreach (PendingModDownload update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RemoveInstalledMod(update.Mod.Modid, cachePath, applicationDirectory, pakDirectory, gameModsDirectory, dllModsDirectory, disabledDllsRoot);

                string destination = Path.Combine(modsDirectory, update.Mod.Modid + update.Extension);
                foreach (string ext in SupportedModExtensions)
                {
                    if (ext.Equals(update.Extension, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string otherArchive = Path.Combine(modsDirectory, update.Mod.Modid + ext);
                    if (File.Exists(otherArchive))
                        File.Delete(otherArchive);
                }

                MoveFileCrossDevice(update.StagedPath, destination, overwrite: true);
                update.Mod.ModVersion = update.LatestVersion;
            }

            Trace.WriteLine($"[CORE] Disabling all mods in GameDir='{gameDirectory}'...");
            DisableAllMods(gameDirectory, pakDirectory, gameModsDirectory, dllModsDirectory, disabledDllsRoot);
            List<ModCacheEntry> cache = ReadCache(cachePath);

            bool hasEnabledDllMod =
                string.Equals(modpack.ModLoader, "Brickworks", StringComparison.OrdinalIgnoreCase) ||
                modpack.ModList.Any(mod =>
                    mod.Enable && File.Exists(Path.Combine(modsDirectory, mod.Modid + ".dll")));

            if (hasEnabledDllMod && !BrmmCoreStorage.IsBrickworksInstalled(gameDirectory))
            {
                await EnsureBrickworksInstalledAsync(gameDirectory, cancellationToken, stageProgress);
            }

            foreach (ModpackMod mod in modpack.ModList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!mod.Enable)
                    continue;

                await InstallModAsync(mod, modsDirectory, gameModsDirectory, pakDirectory, dllModsDirectory, disabledDllsRoot, cache, cancellationToken);
                installedCount++;
                int installPct = totalToInstall == 0 ? 100 : Math.Max(1, installedCount * 100 / totalToInstall);
                stageProgress?.Invoke("Loading Mods", installPct);
            }

            WriteCache(cachePath, cache);

            if (totalToInstall == 0)
                stageProgress?.Invoke("Loading Mods", 100);
            else
                await Task.Delay(200, cancellationToken);

            downloadProgress?.Invoke(100);
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
                Directory.Delete(stagingDirectory, recursive: true);
        }
    }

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
        string token,
        string stagedPath,
        CancellationToken cancellationToken)
    {
        string version = mod.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string url = $"download/{Uri.EscapeDataString(mod.Modid)}/?version={Uri.EscapeDataString(version)}&token={Uri.EscapeDataString(token)}";
        using var response = await _httpClient.GetAsync(new Uri(_apiBaseUri, url), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        string extension = GetDownloadExtension(response.Content.Headers.ContentDisposition);
        string stagedFile = stagedPath + extension;
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(stagedFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, cancellationToken);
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

    private static async Task InstallModAsync(
        ModpackMod mod,
        string modsDirectory,
        string gameModsDirectory,
        string pakDirectory,
        string dllModsDirectory,
        string disabledDllsRoot,
        List<ModCacheEntry> cache,
        CancellationToken cancellationToken)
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
                return;
            }
        }

        if (File.Exists(pakPath))
        {
            string targetPath = Path.Combine(pakDirectory, mod.Modid + ".pak");
            string disabledPath = targetPath + "_disable";
            if (File.Exists(disabledPath))
                File.Delete(disabledPath);
            File.Copy(pakPath, targetPath, overwrite: true);
            SetCacheEntry(cache, mod.Modid, targetPath);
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
            File.Copy(dllPath, targetPath, overwrite: true);
            SetCacheEntry(cache, mod.Modid, targetPath);
            Trace.WriteLine($"[CORE] Installed DLL mod '{mod.Modid}' -> '{targetPath}'");
            return;
        }

        if (!File.Exists(zipPath))
            throw new FileNotFoundException($"No downloaded archive exists for mod '{mod.Modid}'.", zipPath);

        cancellationToken.ThrowIfCancellationRequested();
        string extractionDirectory = Path.Combine(Path.GetTempPath(), "BRMM-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extractionDirectory);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, extractionDirectory);
            string[] rootDirectories = Directory.GetDirectories(extractionDirectory);
            string[] rootFiles = Directory.GetFiles(extractionDirectory);
            string targetPath;

            if (rootDirectories.Length == 1 && rootFiles.Length == 0)
            {
                string folderName = Path.GetFileName(rootDirectories[0]);
                targetPath = Path.Combine(gameModsDirectory, folderName);
                if (Directory.Exists(targetPath) || File.Exists(targetPath))
                    throw new IOException($"Cannot install mod '{mod.Modid}': target '{targetPath}' already exists.");
                MoveDirectoryCrossDevice(rootDirectories[0], targetPath);
            }
            else
            {
                targetPath = Path.Combine(gameModsDirectory, mod.Modid);
                if (Directory.Exists(targetPath) || File.Exists(targetPath))
                    throw new IOException($"Cannot install mod '{mod.Modid}': target '{targetPath}' already exists.");
                MoveDirectoryCrossDevice(extractionDirectory, targetPath);
            }

            SetCacheEntry(cache, mod.Modid, targetPath);
        }
        finally
        {
            if (Directory.Exists(extractionDirectory))
                Directory.Delete(extractionDirectory, recursive: true);
        }

        await Task.CompletedTask;
    }

    private static void DisableAllMods(
        string gameDirectory,
        string pakDirectory,
        string gameModsDirectory,
        string dllModsDirectory,
        string disabledDllsRoot)
    {
        foreach (string directory in new[] { pakDirectory, gameModsDirectory })
        {
            if (!Directory.Exists(directory))
                continue;

            foreach (string pakPath in Directory.GetFiles(directory, "*.pak", SearchOption.AllDirectories))
                MoveFileCrossDevice(pakPath, pakPath + "_disable", overwrite: true);
        }

        MoveDllsToDisabled(dllModsDirectory, Path.Combine(disabledDllsRoot, "standalone"));

        string legacyWin64Brickworks = Path.Combine(gameDirectory, "BrickRigs", "Binaries", "Win64", "brickworks");
        if (!string.Equals(legacyWin64Brickworks, dllModsDirectory, StringComparison.OrdinalIgnoreCase))
            MoveDllsToDisabled(legacyWin64Brickworks, Path.Combine(disabledDllsRoot, "legacy_win64"));

        MoveDllsToDisabled(gameModsDirectory, Path.Combine(disabledDllsRoot, "mods"));
    }

    private static void MoveDllsToDisabled(string sourceRoot, string disabledTargetRoot)
    {
        if (!Directory.Exists(sourceRoot))
        {
            Trace.WriteLine($"[CORE] Skip DLL scan (not found): '{sourceRoot}'");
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
                Trace.WriteLine($"[CORE] Kept runtime DLL: '{filePath}'");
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
            Trace.WriteLine($"[CORE] Disabled DLL: '{filePath}' -> '{destPath}'");
        }

        Trace.WriteLine($"[CORE] Scanned '{sourceRoot}' ({files.Length} total files) — moved {moved} DLL(s).");
    }

    private static void ClearReadOnly(string path)
    {
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
    }

    private static void RemoveInstalledMod(
        string modId,
        string cachePath,
        string applicationDirectory,
        string pakDirectory,
        string gameModsDirectory,
        string dllModsDirectory,
        string disabledDllsRoot)
    {
        List<ModCacheEntry> cache = ReadCache(cachePath);
        ModCacheEntry? cached = cache.FirstOrDefault(entry => string.Equals(entry.Modid, modId, StringComparison.OrdinalIgnoreCase));
        if (cached is not null && !string.IsNullOrWhiteSpace(cached.Mod_filename))
        {
            string cachedPath = Path.GetFullPath(cached.Mod_filename);
            string appMods = Path.GetFullPath(Path.Combine(applicationDirectory, "Mods"));
            string gameMods = Path.GetFullPath(gameModsDirectory);
            string gamePaks = Path.GetFullPath(pakDirectory);
            string gameDlls = Path.GetFullPath(dllModsDirectory);
            if (IsWithin(cachedPath, appMods) || IsWithin(cachedPath, gameMods) || IsWithin(cachedPath, gamePaks) || IsWithin(cachedPath, gameDlls))
            {
                if (File.Exists(cachedPath))
                    File.Delete(cachedPath);
                else if (Directory.Exists(cachedPath))
                    Directory.Delete(cachedPath, recursive: true);
            }

            if (IsWithin(cachedPath, gameMods))
            {
                string disabledCompanionFolder = Path.Combine(disabledDllsRoot, "mods", Path.GetRelativePath(gameModsDirectory, cachedPath));
                if (Directory.Exists(disabledCompanionFolder))
                    Directory.Delete(disabledCompanionFolder, recursive: true);
            }

            cache.Remove(cached);
            WriteCache(cachePath, cache);
        }

        string pakPath = Path.Combine(pakDirectory, modId + ".pak");
        if (File.Exists(pakPath))
            File.Delete(pakPath);
        if (File.Exists(pakPath + "_disable"))
            File.Delete(pakPath + "_disable");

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

    private static void SetCacheEntry(List<ModCacheEntry> cache, string modId, string path)
    {
        cache.RemoveAll(entry => string.Equals(entry.Modid, modId, StringComparison.OrdinalIgnoreCase));
        cache.Add(new ModCacheEntry { Modid = modId, Mod_filename = path });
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

    private sealed record PendingModDownload(ModpackMod Mod, int LatestVersion, string StagedPath, string Extension);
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
    [JsonPropertyName("additional_mods")] public List<ModCard_v> AdditionalMods { get; set; } = new();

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
    [JsonPropertyName("Version_name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public int Type { get; set; }
    [JsonPropertyName("modversion")] public int ModVersion { get; set; }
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
    [JsonPropertyName("ModVersion")] public int ModVersion { get; set; }
    [JsonPropertyName("Enable")] public bool Enable { get; set; }
}

public sealed class ModCacheEntry
{
    [JsonPropertyName("Modid")] public string Modid { get; set; } = string.Empty;
    [JsonPropertyName("Mod_filename")] public string Mod_filename { get; set; } = string.Empty;
}

public sealed class BrmmAdditionalInfo
{
    [JsonPropertyName("tags")] public string[] Tags { get; set; } = Array.Empty<string>();
    [JsonPropertyName("versions")] public string[] Versions { get; set; } = Array.Empty<string>();
    [JsonPropertyName("links")] public string[] Links { get; set; } = Array.Empty<string>();
}