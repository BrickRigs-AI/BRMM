using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using WixSharp;
using WixSharp.CommonTasks;
using WixSharp.Controls;

class Program
{
    static void Main(string[] args)
    {
        if (args.Contains("--deb", StringComparer.OrdinalIgnoreCase))
        {
            BuildDeb();
            return;
        }

        BuildMsi();
    }

    static void BuildMsi()
    {
        string distDir = FindFolder("dist")
            ?? throw new DirectoryNotFoundException(
                "Could not find 'dist' folder. Run the Windows build command first.");

        string mainExePath =
            Directory.GetFiles(distDir, "*.exe")
                .FirstOrDefault(f => Path.GetFileName(f).Equals("BRMM.exe", StringComparison.OrdinalIgnoreCase))
            ?? Directory.GetFiles(distDir, "*.exe")
                .FirstOrDefault(f => Path.GetFileName(f).Equals("BRMM_EXPER.exe", StringComparison.OrdinalIgnoreCase))
            ?? Directory.GetFiles(distDir, "*.exe")
                .FirstOrDefault(f =>
                {
                    string name = Path.GetFileName(f);
                    return !name.Equals("BRMMupdater.exe", StringComparison.OrdinalIgnoreCase) &&
                           !name.Equals("createdump.exe", StringComparison.OrdinalIgnoreCase);
                })
            ?? throw new FileNotFoundException($"Could not find main BRMM executable inside '{distDir}'.");

        string mainExeName = Path.GetFileName(mainExePath);
        string srcRoot = Directory.GetParent(distDir)!.FullName;
        string installerDir = Path.Combine(srcRoot, "BRMMInstaller");
        string outDir = Path.Combine(srcRoot, "installer_out");
        Directory.CreateDirectory(outDir);

        string rawVersion = ResolveBrmmVersion(mainExePath, srcRoot);
        Version msiVersion = ToMsiVersion(rawVersion);

        string iconPath = Path.Combine(installerDir, "icon.ico");
        string bannerPath = Path.Combine(installerDir, "banner.png");
        string backgroundPath = Path.Combine(installerDir, "background.png");

        Console.WriteLine($"Packing '{distDir}' (Main EXE: {mainExeName}, Version: {msiVersion})...");

        var project = new Project("BRMM",
            new Dir(new Id("INSTALLDIR"), @"%ProgramFiles%\BRMM",
                new Files($@"{distDir}\*.*")
            ),

            new Dir(@"%ProgramMenu%\BRMM",
                new ExeFileShortcut("BRMM", $"[INSTALLDIR]{mainExeName}", ""),
                new ExeFileShortcut("Uninstall BRMM", "[System64Folder]msiexec.exe", "/x [ProductCode]")
            ),

            new Dir(@"%Desktop%",
                new ExeFileShortcut("BRMM", $"[INSTALLDIR]{mainExeName}", "")
            ),

            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm", "", "URL:BRMM Protocol"),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm", "URL Protocol", ""),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm\DefaultIcon", "", $"[INSTALLDIR]{mainExeName},0"),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm\shell\open\command", "", $"\"[INSTALLDIR]{mainExeName}\" \"%1\""),

            new Property("WIXUI_EXITDIALOGOPTIONALCHECKBOX", "1"),
            new Property("WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT", "Launch BRMM"),

            new PathFileAction(
                new Id("LaunchBRMM"),
                $@"[INSTALLDIR]{mainExeName}",
                "",
                "INSTALLDIR",
                Return.asyncNoWait,
                When.After,
                Step.InstallFinalize,
                Condition.Always,
                Sequence.NotInSequence)
        );

        project.GUID = new Guid("8E5F2C3A-9B41-4F7A-9C22-4A7D6E1B8F01");
        project.Version = msiVersion;
        project.Platform = Platform.x64;
        project.UI = WUI.WixUI_InstallDir;
        project.RemoveDialogsBetween(NativeDialogs.WelcomeDlg, NativeDialogs.InstallDirDlg);

        project.WixSourceGenerated += document =>
        {
            var ui = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "UI");
            ui?.Add(new XElement(ui.Name.Namespace + "Publish",
                new XAttribute("Dialog", "ExitDialog"),
                new XAttribute("Control", "Finish"),
                new XAttribute("Event", "DoAction"),
                new XAttribute("Value", "LaunchBRMM"),
                new XAttribute("Order", "1"),
                new XAttribute("Condition", "WIXUI_EXITDIALOGOPTIONALCHECKBOX = 1 and NOT Installed")));
        };

        project.OutDir = outDir;
        project.OutFileName = "BRMMSetup";
        project.MajorUpgrade = new MajorUpgrade
        {
            Schedule = UpgradeSchedule.afterInstallInitialize,
            AllowSameVersionUpgrades = true,
            DowngradeErrorMessage = "A newer version of BRMM is already installed."
        };

        project.ControlPanelInfo.Manufacturer = "Brick Rigs Modded Team";
        project.ControlPanelInfo.UrlInfoAbout = "https://exp.brmm.ovh";

        if (System.IO.File.Exists(iconPath))
            project.ControlPanelInfo.ProductIcon = iconPath;

        if (System.IO.File.Exists(bannerPath))
            project.BannerImage = bannerPath;

        if (System.IO.File.Exists(backgroundPath))
            project.BackgroundImage = backgroundPath;

        string msiPath = project.BuildMsi();
        if (string.IsNullOrWhiteSpace(msiPath) || !System.IO.File.Exists(msiPath))
            throw new Exception("MSI build failed. Check WiX output above.");

        Console.WriteLine($"MSI built successfully: {msiPath}");
    }

    static void BuildDeb()
    {
        string distDir = FindFolder("dist-linux")
            ?? throw new DirectoryNotFoundException(
                "Could not find 'dist-linux' folder. Run the Linux build command first.");

        string mainBinPath =
            Directory.GetFiles(distDir)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("BRMM", StringComparison.OrdinalIgnoreCase))
            ?? Directory.GetFiles(distDir)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("BRMM_EXPER", StringComparison.OrdinalIgnoreCase))
            ?? Directory.GetFiles(distDir)
                .FirstOrDefault(f =>
                {
                    string name = Path.GetFileName(f);
                    return string.IsNullOrEmpty(Path.GetExtension(name)) &&
                           !name.Equals("BRMMupdater", StringComparison.OrdinalIgnoreCase) &&
                           !name.Equals("createdump", StringComparison.OrdinalIgnoreCase);
                })
            ?? throw new FileNotFoundException($"Could not find main Linux BRMM binary inside '{distDir}'.");

        string mainBinName = Path.GetFileName(mainBinPath);
        string srcRoot = Directory.GetParent(distDir)!.FullName;
        string installerDir = Path.Combine(srcRoot, "BRMMInstaller");
        string outDir = Path.Combine(srcRoot, "installer_out");
        Directory.CreateDirectory(outDir);

        string rawVersion = ResolveBrmmVersion(mainBinPath, srcRoot);
        string debVersion = ToDebVersion(rawVersion);

        string debPath = Path.Combine(outDir, $"brmm_{debVersion}_amd64.deb");
        string iconPngPath = Path.Combine(installerDir, "icon.png");

        Console.WriteLine($"Packing '{distDir}' into .deb (Main binary: {mainBinName}, Version: {debVersion})...");

        const UnixFileMode mode755 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        const UnixFileMode mode644 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead;

        long totalBytes = Directory.GetFiles(distDir, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
        long installedKb = Math.Max(1, totalBytes / 1024);

        byte[] controlTarGz;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            using (var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
            {
                string controlText =
                    $"Package: brmm\n" +
                    $"Version: {debVersion}\n" +
                    $"Section: games\n" +
                    $"Priority: optional\n" +
                    $"Architecture: amd64\n" +
                    $"Maintainer: Brick Rigs Modded Team <support@brmm.ovh>\n" +
                    $"Installed-Size: {installedKb}\n" +
                    $"Depends: libc6, libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libfontconfig1\n" +
                    $"Homepage: https://exp.brmm.ovh\n" +
                    $"Description: BRMM - Brick Rigs Mod Manager\n" +
                    $" Manage, create, and launch Brick Rigs mods and modpacks.\n";

                string postInst =
                    "#!/bin/sh\n" +
                    "set -e\n" +
                    "if command -v update-desktop-database >/dev/null 2>&1; then\n" +
                    "    update-desktop-database -q /usr/share/applications || true\n" +
                    "fi\n" +
                    "if command -v gtk-update-icon-cache >/dev/null 2>&1; then\n" +
                    "    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true\n" +
                    "fi\n";

                WriteTarTextEntry(tar, "./control", controlText, mode644);
                WriteTarTextEntry(tar, "./postinst", postInst, mode755);
                WriteTarTextEntry(tar, "./postrm", postInst, mode755);
            }

            controlTarGz = ms.ToArray();
        }

        byte[] dataTarGz;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: true))
            {
                var createdDirs = new HashSet<string>(StringComparer.Ordinal);
                void EnsureDir(string tarDir)
                {
                    if (!tarDir.EndsWith('/')) tarDir += "/";
                    if (createdDirs.Add(tarDir))
                    {
                        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, tarDir)
                        {
                            Mode = mode755
                        });
                    }
                }

                EnsureDir("./");
                EnsureDir("./opt/");
                EnsureDir("./opt/brmm/");
                EnsureDir("./usr/");
                EnsureDir("./usr/bin/");
                EnsureDir("./usr/share/");
                EnsureDir("./usr/share/applications/");

                foreach (string dir in Directory.GetDirectories(distDir, "*", SearchOption.AllDirectories))
                {
                    string relDir = Path.GetRelativePath(distDir, dir).Replace('\\', '/');
                    EnsureDir($"./opt/brmm/{relDir}/");
                }

                foreach (string file in Directory.GetFiles(distDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(distDir, file).Replace('\\', '/');
                    string fileName = Path.GetFileName(file);
                    string ext = Path.GetExtension(file);

                    bool isExecutable =
                        fileName.Equals(mainBinName, StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("BRMMupdater", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrEmpty(ext) ||
                        ext.Equals(".sh", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".so", StringComparison.OrdinalIgnoreCase);

                    using var fs = System.IO.File.OpenRead(file);
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"./opt/brmm/{rel}")
                    {
                        Mode = isExecutable ? mode755 : mode644,
                        DataStream = fs
                    });
                }

                string launcherScript =
                    "#!/bin/sh\n" +
                    $"exec /opt/brmm/{mainBinName} \"$@\"\n";
                WriteTarTextEntry(tar, "./usr/bin/brmm", launcherScript, mode755);

                string desktopFile =
                    "[Desktop Entry]\n" +
                    "Type=Application\n" +
                    "Name=BRMM\n" +
                    "Comment=Brick Rigs Mod Manager\n" +
                    $"Exec=/opt/brmm/{mainBinName} %u\n" +
                    "Icon=brmm\n" +
                    "Terminal=false\n" +
                    "Categories=Game;Utility;\n" +
                    "MimeType=x-scheme-handler/brmm;\n";
                WriteTarTextEntry(tar, "./usr/share/applications/brmm.desktop", desktopFile, mode644);

                if (System.IO.File.Exists(iconPngPath))
                {
                    EnsureDir("./usr/share/icons/");
                    EnsureDir("./usr/share/icons/hicolor/");
                    EnsureDir("./usr/share/icons/hicolor/256x256/");
                    EnsureDir("./usr/share/icons/hicolor/256x256/apps/");

                    using var iconStream = System.IO.File.OpenRead(iconPngPath);
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./usr/share/icons/hicolor/256x256/apps/brmm.png")
                    {
                        Mode = mode644,
                        DataStream = iconStream
                    });
                }
            }

            dataTarGz = ms.ToArray();
        }

        byte[] debianBinary = Encoding.ASCII.GetBytes("2.0\n");
        long mtime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using (var deb = System.IO.File.Create(debPath))
        {
            deb.Write(Encoding.ASCII.GetBytes("!<arch>\n"));
            WriteArMember(deb, "debian-binary", debianBinary, mtime);
            WriteArMember(deb, "control.tar.gz", controlTarGz, mtime);
            WriteArMember(deb, "data.tar.gz", dataTarGz, mtime);
        }

        Console.WriteLine($"DEB built successfully: {debPath}");
    }

    static string ResolveBrmmVersion(string mainBinaryPath, string srcRoot)
    {
        string dllPath = Path.ChangeExtension(mainBinaryPath, ".dll");
        string inspectPath = System.IO.File.Exists(dllPath) ? dllPath : mainBinaryPath;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(inspectPath);
            string? candidate = StripBuildMetadata(info.ProductVersion);
            if (!IsEmptyOrDefaultVersion(candidate))
                return candidate!;

            candidate = StripBuildMetadata(info.FileVersion);
            if (!IsEmptyOrDefaultVersion(candidate))
                return candidate!;
        }
        catch { }

        if (System.IO.File.Exists(dllPath))
        {
            try
            {
                var asmVer = AssemblyName.GetAssemblyName(dllPath).Version;
                if (asmVer != null && !IsEmptyOrDefaultVersion(asmVer.ToString()))
                    return TrimTrailingZeroRevision(asmVer);
            }
            catch { }
        }

        string experDir = Path.Combine(srcRoot, "BRMM_EXPER");
        if (Directory.Exists(experDir))
        {
            foreach (string csproj in Directory.GetFiles(experDir, "*.csproj", SearchOption.AllDirectories))
            {
                try
                {
                    var doc = XDocument.Load(csproj);
                    string? csprojVer =
                        doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value ??
                        doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ApplicationDisplayVersion")?.Value ??
                        doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "FileVersion")?.Value;

                    csprojVer = StripBuildMetadata(csprojVer);
                    if (!string.IsNullOrWhiteSpace(csprojVer))
                        return csprojVer;
                }
                catch { }
            }
        }

        return "1.0.0";
    }

    static string? StripBuildMetadata(string? ver)
    {
        if (string.IsNullOrWhiteSpace(ver))
            return null;

        int plusIdx = ver.IndexOf('+');
        return (plusIdx >= 0 ? ver[..plusIdx] : ver).Trim();
    }

    static bool IsEmptyOrDefaultVersion(string? ver)
        => string.IsNullOrWhiteSpace(ver) || ver is "1.0.0" or "1.0.0.0" or "0.0.0" or "0.0.0.0";

    static string TrimTrailingZeroRevision(Version v)
        => v.Revision > 0
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}.{v.Revision}"
            : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    static Version ToMsiVersion(string raw)
    {
        string numericPart = raw.Split('-', '+')[0];
        var parts = numericPart.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out int n) ? n : 0)
            .ToArray();

        int major = parts.Length > 0 ? parts[0] : 1;
        int minor = parts.Length > 1 ? parts[1] : 0;
        int build = parts.Length > 2 ? parts[2] : 0;
        int rev = parts.Length > 3 ? parts[3] : 0;
        return new Version(major, minor, build, rev);
    }

    static string ToDebVersion(string raw)
        => raw.Split('+')[0].Replace('-', '~');

    static void WriteTarTextEntry(TarWriter tar, string path, string text, UnixFileMode mode)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(text));
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path)
        {
            Mode = mode,
            DataStream = ms
        });
    }

    static void WriteArMember(Stream stream, string name, byte[] data, long mtime)
    {
        string header =
            name.PadRight(16)[..16] +
            mtime.ToString().PadRight(12)[..12] +
            "0".PadRight(6) +
            "0".PadRight(6) +
            "100644".PadRight(8) +
            data.Length.ToString().PadRight(10)[..10] +
            "`\n";

        stream.Write(Encoding.ASCII.GetBytes(header));
        stream.Write(data);

        if ((data.Length & 1) == 1)
            stream.WriteByte((byte)'\n');
    }

    static string? FindFolder(string folderName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, folderName);
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        string cwdCandidate = Path.Combine(Environment.CurrentDirectory, folderName);
        return Directory.Exists(cwdCandidate) ? cwdCandidate : null;
    }
}