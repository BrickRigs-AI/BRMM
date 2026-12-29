using System;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading.Tasks;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
            Console.Title = "BRMM Updater";

        if (!TryParseArgs(args, out int waitPid, out string? url, out string? targetDir, out string exeName))
        {
            Console.WriteLine("Usage: BRMMupdater --pid <pid> --url <archive_url> --target <app_dir> --exe <exe_name>");
            Console.WriteLine("Example:");
            Console.WriteLine("  BRMMupdater.exe --pid 1234 --url https://github.com/BrickRigs-AI/BRMM/releases/latest/download/BRMM-win-x64.zip --target \"C:\\Games\\BRMM\" --exe BRMM.exe");
            return 1;
        }

        if (!IsTrustedUrl(url!))
        {
            Console.WriteLine("Rejected untrusted update URL: " + url);
            return 1;
        }

        string rootDir = Path.GetFullPath(targetDir!);
        string workDir = Path.Combine(Path.GetTempPath(), "BRMM-Update-" + Guid.NewGuid().ToString("N"));
        bool isTarGz = IsTarGzUrl(url!);
        string tempArchive = Path.Combine(workDir, isTarGz ? "update.tar.gz" : "update.zip");
        string tempExtract = Path.Combine(workDir, "extracted");

        try
        {
            if (waitPid > 0)
            {
                Console.WriteLine($"Waiting for BRMM (PID {waitPid}) to close...");
                WaitForProcessExit(waitPid, TimeSpan.FromSeconds(30));
            }

            Directory.CreateDirectory(rootDir);
            Directory.CreateDirectory(workDir);
            Directory.CreateDirectory(tempExtract);

            Console.WriteLine("Downloading update from: " + url);
            await DownloadWithProgressAsync(url!, tempArchive);

            Console.WriteLine("Extracting update archive...");
            await ExtractArchiveAsync(tempArchive, tempExtract, isTarGz);

            // Handle archives that wrap all files inside a single subfolder
            string sourceRoot = tempExtract;
            string[] topDirs = Directory.GetDirectories(tempExtract);
            string[] topFiles = Directory.GetFiles(tempExtract);
            if (topDirs.Length == 1 && topFiles.Length == 0 &&
                (File.Exists(Path.Combine(topDirs[0], exeName)) || Directory.Exists(Path.Combine(topDirs[0], exeName))))
            {
                sourceRoot = topDirs[0];
            }

            string normalizedRoot = rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;

            string[] files = Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories);
            Console.WriteLine($"Installing {files.Length} file(s) into {rootDir}...");

            foreach (string file in files)
            {
                string relativePath = Path.GetRelativePath(sourceRoot, file);
                string destPath = Path.GetFullPath(Path.Combine(rootDir, relativePath));

                StringComparison comparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                if (!destPath.StartsWith(normalizedRoot, comparison))
                    throw new InvalidDataException($"Blocked unsafe archive path: {relativePath}");

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                await CopyWithRetryAsync(file, destPath);

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    string fileName = Path.GetFileName(destPath);
                    string ext = Path.GetExtension(destPath);

                    if (fileName.Equals(exeName, StringComparison.Ordinal) ||
                        fileName.Equals("BRMMupdater", StringComparison.Ordinal) ||
                        string.IsNullOrEmpty(ext) ||
                        ext.Equals(".sh", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".so", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".dylib", StringComparison.OrdinalIgnoreCase))
                    {
                        File.SetUnixFileMode(
                            destPath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                }

                Console.WriteLine("Updated: " + relativePath);
            }

            Console.WriteLine("Update completed.");

            string exePath = Path.Combine(rootDir, exeName);
            if (OperatingSystem.IsMacOS() && Directory.Exists(exePath) && exePath.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"Launching {exeName}...");
                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    Arguments = $"\"{exePath}\"",
                    WorkingDirectory = rootDir,
                    UseShellExecute = false
                });
            }
            else if (File.Exists(exePath))
            {
                Console.WriteLine($"Launching {exeName}...");
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = rootDir,
                    UseShellExecute = OperatingSystem.IsWindows()
                });
            }
            else
            {
                Console.WriteLine($"Could not find {exeName} in {rootDir}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Error during update: " + ex.Message);
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir))
                    Directory.Delete(workDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static async Task ExtractArchiveAsync(string archivePath, string destinationDir, bool isTarGz)
    {
        if (!isTarGz)
        {
            ZipFile.ExtractToDirectory(archivePath, destinationDir, overwriteFiles: true);
            return;
        }

        await using FileStream fs = File.OpenRead(archivePath);
        await using var gzip = new GZipStream(fs, CompressionMode.Decompress);
        await TarFile.ExtractToDirectoryAsync(gzip, destinationDir, overwriteFiles: true);
    }

    private static bool IsTarGzUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return false;

        string path = uri.AbsolutePath;
        return path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DownloadWithProgressAsync(string url, string destinationPath)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BRMM-Updater/1.0");

        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using Stream source = await response.Content.ReadAsStreamAsync();
        await using var dest = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int lastPercent = -10;
        int read;

        while ((read = await source.ReadAsync(buffer)) > 0)
        {
            await dest.WriteAsync(buffer.AsMemory(0, read));
            totalRead += read;

            if (totalBytes is > 0)
            {
                int percent = (int)(totalRead * 100 / totalBytes.Value);
                if (percent >= lastPercent + 10 || percent == 100)
                {
                    lastPercent = percent;
                    Console.WriteLine($"Downloading... {percent}% ({totalRead / 1024 / 1024.0:F1} / {totalBytes.Value / 1024 / 1024.0:F1} MB)");
                }
            }
        }
    }

    private static bool TryParseArgs(
        string[] args,
        out int waitPid,
        out string? url,
        out string? targetDir,
        out string exeName)
    {
        waitPid = 0;
        url = null;
        targetDir = null;
        exeName = OperatingSystem.IsWindows() ? "BRMM.exe" : "BRMM";

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pid" when i + 1 < args.Length && int.TryParse(args[i + 1], out int pid):
                    waitPid = pid;
                    i++;
                    break;
                case "--url" when i + 1 < args.Length:
                    url = args[++i];
                    break;
                case "--target" when i + 1 < args.Length:
                    targetDir = args[++i];
                    break;
                case "--exe" when i + 1 < args.Length:
                    exeName = Path.GetFileName(args[++i]);
                    break;
            }
        }

        // Positional fallback: <url> <targetDir>
        if (string.IsNullOrWhiteSpace(url) && args.Length >= 2 && !args[0].StartsWith("--"))
        {
            url = args[0];
            targetDir = args[1];
        }

        return !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(targetDir);
    }

    private static void WaitForProcessExit(int pid, TimeSpan timeout)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
                proc.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch
        {
            // Process already exited
        }
    }

    private static async Task CopyWithRetryAsync(string source, string destination)
    {
        for (int attempt = 1; attempt <= 6; attempt++)
        {
            try
            {
                if (!OperatingSystem.IsWindows() && File.Exists(destination))
                {
                    File.Delete(destination);
                }
                else if (File.Exists(destination))
                {
                    FileAttributes attrs = File.GetAttributes(destination);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(destination, attrs & ~FileAttributes.ReadOnly);
                }

                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 6)
            {
                await Task.Delay(300);
            }
            catch (UnauthorizedAccessException) when (attempt < 6)
            {
                await Task.Delay(300);
            }
        }
    }

    private static bool IsTrustedUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }
}