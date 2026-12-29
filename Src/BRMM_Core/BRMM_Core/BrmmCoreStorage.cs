using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace BRMM_Core;

public static class BrmmCoreStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private const string BrickRigsAppId = "552100";

    public static string GetBrickworksDirectory(string gameDirectory) =>
        Path.Combine(gameDirectory, "brickworks");

    public static bool IsBrickworksInstalled(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return false;

        string win64Dir = Path.Combine(gameDirectory, "BrickRigs", "Binaries", "Win64");
        return File.Exists(Path.Combine(win64Dir, "brickworks.dll")) &&
               File.Exists(Path.Combine(win64Dir, "xinput1_3.dll"));
    }

    public static IReadOnlyList<Modpack> GetLocalModpacks(string applicationDirectory)
    {
        string directory = GetModpackDirectory(applicationDirectory);
        Directory.CreateDirectory(directory);
        var modpacks = new List<Modpack>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.brm", SearchOption.TopDirectoryOnly))
        {
            Modpack modpack = JsonSerializer.Deserialize<Modpack>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException($"Modpack '{path}' contains invalid JSON.");
            modpack.ModList ??= new List<ModpackMod>();
            modpacks.Add(modpack);
        }

        return modpacks.OrderBy(pack => pack.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static Modpack CreateModpack(string applicationDirectory, Modpack modpack)
    {
        ValidateName(modpack.Name);
        SaveModpack(applicationDirectory, modpack);
        return modpack;
    }

    public static void SaveModpack(string applicationDirectory, Modpack modpack)
    {
        ArgumentNullException.ThrowIfNull(modpack);
        ValidateName(modpack.Name);
        modpack.ModList ??= new List<ModpackMod>();
        Directory.CreateDirectory(GetModpackDirectory(applicationDirectory));
        string path = GetModpackPath(applicationDirectory, modpack.Name!);
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(modpack, JsonOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }

    public static void DeleteModpack(string applicationDirectory, string name)
    {
        string path = GetModpackPath(applicationDirectory, name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Modpack '{name}' does not exist.", path);
        File.Delete(path);
    }

    public static void AddMod(string applicationDirectory, Modpack modpack, ModCard_v mod, int version = 0) =>
        AddMod(applicationDirectory, modpack, mod, version, versionId: null, pinVersion: false);

    public static void AddMod(string applicationDirectory, Modpack modpack, ModCard_v mod, int version, int? versionId) =>
        AddMod(applicationDirectory, modpack, mod, version, versionId, pinVersion: false);

    public static void AddMod(string applicationDirectory, Modpack modpack, ModCard_v mod, int version, int? versionId, bool pinVersion)
    {
        ArgumentNullException.ThrowIfNull(modpack);
        ArgumentNullException.ThrowIfNull(mod);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddModAndDependencies(modpack, mod, version, versionId, pinVersion, added, isRoot: true);
        SaveModpack(applicationDirectory, modpack);
    }

    internal static ModVersionInfo? ResolveModVersion(
        ModCard_v? mod,
        int versionType,
        int? versionId = null,
        bool allowFallback = false)
    {
        if (mod?.Versions is null || mod.Versions.Length == 0)
            return null;

        if (versionId is > 0)
        {
            ModVersionInfo? byId = mod.Versions.FirstOrDefault(v => v is not null && v.Id == versionId.Value);
            if (byId is not null)
                return byId;
        }

        ModVersionInfo? byType = mod.Versions
            .Where(v => v is not null && v.Type == versionType)
            .OrderByDescending(v => v.UpdatedAt ?? DateTime.MinValue)
            .ThenByDescending(v => v.ModVersion)
            .ThenByDescending(v => v.Id)
            .FirstOrDefault();

        if (byType is not null || !allowFallback)
            return byType;

        return mod.Versions
            .Where(v => v is not null && v.Type == 0)
            .OrderByDescending(v => v.UpdatedAt ?? DateTime.MinValue)
            .ThenByDescending(v => v.ModVersion)
            .ThenByDescending(v => v.Id)
            .FirstOrDefault()
            ?? mod.Versions
                .Where(v => v is not null)
                .OrderByDescending(v => v.UpdatedAt ?? DateTime.MinValue)
                .ThenByDescending(v => v.ModVersion)
                .ThenByDescending(v => v.Id)
                .FirstOrDefault();
    }

    private static void AddModAndDependencies(
        Modpack modpack,
        ModCard_v mod,
        int version,
        int? versionId,
        bool pinVersion,
        HashSet<string> added,
        bool isRoot)
    {
        string? id = mod.Identifier;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidDataException("A selected mod or dependency has no identifier.");
        if (!added.Add(id))
            return;

        ModVersionInfo? selectedVersion = ResolveModVersion(
            mod,
            version,
            isRoot ? versionId : null,
            allowFallback: !isRoot);

        int resolvedType = selectedVersion?.Type ?? (isRoot ? version : 0);
        int modVersion = selectedVersion is not null
            ? (selectedVersion.ModVersion == 0 && mod.Versions.Length == 1 && mod.ModVersion > 0
                ? mod.ModVersion
                : selectedVersion.ModVersion)
            : mod.ModVersion;

        if (!modpack.ModList.Any(item => string.Equals(item.Modid, id, StringComparison.OrdinalIgnoreCase)))
        {
            modpack.ModList.Add(new ModpackMod
            {
                Modid = id,
                Version = resolvedType,
                VersionId = selectedVersion?.Id ?? (isRoot ? versionId : null),
                PinVersionId = isRoot && pinVersion && (selectedVersion?.Id ?? versionId) is > 0,
                ModVersion = modVersion,
                UpdatedAt = selectedVersion?.UpdatedAt,
                Enable = true
            });
        }

        if (selectedVersion?.AdditionalMods is not null)
        {
            foreach (ModCard_v dependency in selectedVersion.AdditionalMods)
            {
                if (dependency is null)
                    continue;

                AddModAndDependencies(modpack, dependency, version, versionId: null, pinVersion: false, added, isRoot: false);
            }
        }
    }

    public static void AddLocalMod(string applicationDirectory, Modpack modpack, string sourceFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);
        string extension = Path.GetExtension(sourceFile);
        if (!extension.Equals(".pak", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only .pak, .zip, and .dll mod files can be added.");
        if (!File.Exists(sourceFile))
            throw new FileNotFoundException("The selected local mod file does not exist.", sourceFile);

        string fileName = Path.GetFileName(sourceFile);
        string localId = "LOCAL&" + Path.GetFileNameWithoutExtension(sourceFile);
        string modsDirectory = Path.Combine(applicationDirectory, "Mods");
        Directory.CreateDirectory(modsDirectory);
        File.Copy(sourceFile, Path.Combine(modsDirectory, "LOCAL&" + fileName), overwrite: true);
        if (!modpack.ModList.Any(item => string.Equals(item.Modid, localId, StringComparison.OrdinalIgnoreCase)))
        {
            modpack.ModList.Add(new ModpackMod { Modid = localId, Version = 0, Enable = true });
            SaveModpack(applicationDirectory, modpack);
        }
    }

    public static void RemoveMod(string applicationDirectory, Modpack modpack, string modId)
    {
        modpack.ModList.RemoveAll(item => string.Equals(item.Modid, modId, StringComparison.OrdinalIgnoreCase));
        SaveModpack(applicationDirectory, modpack);
    }

    public static void SetModEnabled(string applicationDirectory, Modpack modpack, string modId, bool enabled)
    {
        ModpackMod mod = modpack.ModList.FirstOrDefault(item => string.Equals(item.Modid, modId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Mod '{modId}' is not in modpack '{modpack.Name}'.");
        mod.Enable = enabled;
        SaveModpack(applicationDirectory, modpack);
    }

    public static Modpack ImportModpack(string applicationDirectory, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The modpack file does not exist.", sourcePath);

        var fileInfo = new FileInfo(sourcePath);
        if (fileInfo.Length == 0)
            throw new InvalidDataException("The selected modpack file is empty (0 bytes).");

        string extension = Path.GetExtension(sourcePath);
        string modpackDirectory = GetModpackDirectory(applicationDirectory);
        Directory.CreateDirectory(modpackDirectory);

        if (extension.Equals(".brm", StringComparison.OrdinalIgnoreCase))
            return ImportJsonModpack(applicationDirectory, File.ReadAllText(sourcePath), "The selected .brm file is invalid.");

        if (!extension.Equals(".brmp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a .brm or .brmp modpack file.");

        ModpackFileKind kind = DetectModpackFileKind(sourcePath);

        if (kind == ModpackFileKind.Json)
            return ImportJsonModpack(applicationDirectory, File.ReadAllText(sourcePath), "The .brmp file contains invalid JSON.");

        if (kind == ModpackFileKind.GZip)
        {
            using FileStream fs = File.OpenRead(sourcePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz);
            return ImportJsonModpack(applicationDirectory, sr.ReadToEnd(), "The gzipped .brmp file is invalid.");
        }

        if (kind != ModpackFileKind.Zip)
            throw new InvalidDataException("The selected .brmp file is not a valid ZIP, JSON, or GZip modpack.");

        string tempDirectory = Path.Combine(Path.GetTempPath(), "BRMM-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            try
            {
                ZipFile.ExtractToDirectory(sourcePath, tempDirectory);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(
                    "The .brmp archive is incomplete or corrupted (missing ZIP End of Central Directory). Try re-exporting or re-downloading it.",
                    ex);
            }

            string[] modpackFiles = Directory.GetFiles(tempDirectory, "*.brm", SearchOption.AllDirectories);
            if (modpackFiles.Length == 0)
                throw new InvalidDataException("The .brmp archive does not contain a .brm modpack.");

            Modpack imported = ImportJsonModpack(
                applicationDirectory,
                File.ReadAllText(modpackFiles[0]),
                "The modpack inside the .brmp archive is invalid.");

            string modsDirectory = Path.Combine(applicationDirectory, "Mods");
            Directory.CreateDirectory(modsDirectory);
            foreach (string file in Directory.EnumerateFiles(tempDirectory, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(file).Equals(".brm", StringComparison.OrdinalIgnoreCase))
                    continue;
                string destination = Path.Combine(modsDirectory, Path.GetFileName(file));
                File.Copy(file, destination, overwrite: true);
            }

            return imported;
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static Modpack ImportJsonModpack(string applicationDirectory, string json, string invalidMessage)
    {
        Modpack imported = JsonSerializer.Deserialize<Modpack>(json, JsonOptions)
            ?? throw new JsonException(invalidMessage);
        imported.ModList ??= new List<ModpackMod>();
        SaveModpack(applicationDirectory, imported);
        return imported;
    }

    private enum ModpackFileKind { Unknown, Zip, Json, GZip }

    private static ModpackFileKind DetectModpackFileKind(string path)
    {
        byte[] header = new byte[64];
        int read;
        using (FileStream fs = File.OpenRead(path))
            read = fs.Read(header, 0, header.Length);

        if (read >= 4 && header[0] == 0x50 && header[1] == 0x4B &&
            ((header[2] == 0x03 && header[3] == 0x04) || (header[2] == 0x05 && header[3] == 0x06)))
            return ModpackFileKind.Zip;

        if (read >= 2 && header[0] == 0x1F && header[1] == 0x8B)
            return ModpackFileKind.GZip;

        int offset = 0;
        if (read >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
            offset = 3; // skip UTF-8 BOM

        while (offset < read && (header[offset] == ' ' || header[offset] == '\t' || header[offset] == '\r' || header[offset] == '\n'))
            offset++;

        if (offset < read && header[offset] == (byte)'{')
            return ModpackFileKind.Json;

        return ModpackFileKind.Unknown;
    }

    public static void ExportModpack(string applicationDirectory, Modpack modpack, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string extension = Path.GetExtension(destinationPath);
        if (extension.Equals(".brm", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(destinationPath, JsonSerializer.Serialize(modpack, JsonOptions));
            return;
        }
        if (!extension.Equals(".brmp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Export destination must end in .brm or .brmp.");

        string tempDirectory = Path.Combine(Path.GetTempPath(), "BRMM-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string name = string.IsNullOrWhiteSpace(modpack.Name) ? "Modpack" : modpack.Name;
            File.WriteAllText(Path.Combine(tempDirectory, name + ".brm"), JsonSerializer.Serialize(modpack, JsonOptions));
            string modsDirectory = Path.Combine(applicationDirectory, "Mods");
            foreach (ModpackMod mod in modpack.ModList.Where(item => item.Modid.StartsWith("LOCAL&", StringComparison.OrdinalIgnoreCase)))
            {
                string prefix = "LOCAL&" + mod.Modid["LOCAL&".Length..];
                foreach (string archive in Directory.Exists(modsDirectory)
                    ? Directory.EnumerateFiles(modsDirectory, prefix + ".*", SearchOption.TopDirectoryOnly)
                    : Array.Empty<string>())
                {
                    File.Copy(archive, Path.Combine(tempDirectory, Path.GetFileName(archive)), overwrite: true);
                }
            }
            if (File.Exists(destinationPath))
                File.Delete(destinationPath);
            ZipFile.CreateFromDirectory(tempDirectory, destinationPath);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    public static string GetConfiguredGameDirectory(string applicationDirectory)
    {
        string configPath = Path.Combine(applicationDirectory, "game-directory.txt");
        if (File.Exists(configPath))
        {
            string savedPath = File.ReadAllText(configPath).Trim();
            if (Directory.Exists(savedPath))
                return savedPath;
        }

        return FindGameInstallPath() ?? string.Empty;
    }

    public static void SaveGameDirectory(string applicationDirectory, string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        string fullPath = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(fullPath))
            throw new DirectoryNotFoundException($"Game directory '{fullPath}' does not exist.");
        Directory.CreateDirectory(applicationDirectory);
        File.WriteAllText(Path.Combine(applicationDirectory, "game-directory.txt"), fullPath);
    }

    public static string? FindGameInstallPath()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        string? steamPath = Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
            "InstallPath",
            null) as string;
        if (string.IsNullOrWhiteSpace(steamPath))
            steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrWhiteSpace(steamPath))
            return null;

        string libraryFolders = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraryFolders))
            return null;

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
        foreach (string line in File.ReadLines(libraryFolders))
        {
            string[] parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();
            if (parts.Length >= 2 && parts[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                libraries.Add(parts[1].Replace("\\\\", "\\", StringComparison.Ordinal));
        }

        foreach (string library in libraries)
        {
            string manifest = Path.Combine(library, "steamapps", "appmanifest_552100.acf");
            if (!File.Exists(manifest))
                continue;
            string? installDirectory = File.ReadLines(manifest)
                .Select(line => line.Split('"', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => part.Trim())
                    .Where(part => part.Length > 0)
                    .ToArray())
                .Where(parts => parts.Length >= 2 && parts[0].Equals("installdir", StringComparison.OrdinalIgnoreCase))
                .Select(parts => parts[1])
                .FirstOrDefault();
            if (installDirectory is not null)
                return Path.Combine(library, "steamapps", "common", installDirectory);
        }

        return null;
    }

    public static void LaunchGame(string? steamPath = null)
    {
        if (OperatingSystem.IsWindows())
        {
            steamPath ??= Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
                "InstallPath",
                null) as string;
            if (string.IsNullOrWhiteSpace(steamPath))
                steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;

            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                string steamExe = Path.Combine(steamPath, "Steam.exe");
                if (File.Exists(steamExe))
                {
                    Process.Start(new ProcessStartInfo(steamExe, $"-applaunch {BrickRigsAppId}")
                    {
                        UseShellExecute = true
                    });
                    return;
                }
            }

            Process.Start(new ProcessStartInfo($"steam://rungameid/{BrickRigsAppId}")
            {
                UseShellExecute = true
            });
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                Process.Start(new ProcessStartInfo("steam", $"-applaunch {BrickRigsAppId}")
                {
                    UseShellExecute = false
                });
                return;
            }
            catch
            {
                Process.Start(new ProcessStartInfo("xdg-open", $"steam://rungameid/{BrickRigsAppId}")
                {
                    UseShellExecute = false
                });
                return;
            }
        }

        Process.Start(new ProcessStartInfo($"steam://rungameid/{BrickRigsAppId}")
        {
            UseShellExecute = true
        });
    }

    public static bool IsBrickRigsRunning()
    {
        int selfPid = Environment.ProcessId;
        Process[] processes;

        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return false;
        }

        try
        {
            foreach (Process process in processes)
            {
                try
                {
                    if (process.Id == selfPid)
                        continue;

                    if (process.ProcessName.Contains("BrickRigs", StringComparison.OrdinalIgnoreCase))
                        return true;

                    if (OperatingSystem.IsLinux())
                    {
                        string cmdlinePath = $"/proc/{process.Id}/cmdline";
                        if (File.Exists(cmdlinePath))
                        {
                            string cmdline = File.ReadAllText(cmdlinePath);
                            if (cmdline.Contains("BrickRigs", StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
                catch
                {
                    // Process exited or access denied
                }
            }

            return false;
        }
        finally
        {
            foreach (Process process in processes)
            {
                try { process.Dispose(); } catch { }
            }
        }
    }

    public static async Task<bool> WaitForGameLaunchAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (IsBrickRigsRunning())
        {
            await Task.Delay(1500, cancellationToken);
            return true;
        }

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsBrickRigsRunning())
                return true;

            await Task.Delay(500, cancellationToken);
        }

        return false;
    }

    public static void RecordLastPlayed(string applicationDirectory, Modpack modpack, DateTime? playedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(modpack);
        modpack.LastPlayed = playedAtUtc ?? DateTime.UtcNow;
        SaveModpack(applicationDirectory, modpack);
    }

    internal static bool IsValidModpackName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.Contains('/') &&
        !name.Contains('\\');

    private static string GetModpackDirectory(string applicationDirectory) => Path.Combine(applicationDirectory, "Modpacks");

    private static string GetModpackPath(string applicationDirectory, string name)
    {
        ValidateName(name);
        return Path.Combine(GetModpackDirectory(applicationDirectory), name.Trim() + ".brm");
    }

    private static void ValidateName(string? name)
    {
        if (!IsValidModpackName(name))
            throw new ArgumentException("Modpack name must be a non-empty filename.", nameof(name));
    }
}