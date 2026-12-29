using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using WixSharp;
using WixSharp.CommonTasks;
using WixSharp.Controls;
using ZstdSharp;
using RegistryHive = WixSharp.RegistryHive;

class Program
{
    static void Main(string[] args)
    {
        if (args.Contains("--deb", StringComparer.OrdinalIgnoreCase))
        {
            BuildDeb();
            return;
        }

        if (args.Contains("--rpm", StringComparer.OrdinalIgnoreCase))
        {
            BuildRpm();
            return;
        }

        if (args.Contains("--arch", StringComparer.OrdinalIgnoreCase))
        {
            BuildArch();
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

    // Wspólny helper dla linuksowych buildów
    static (string distDir, string mainBinName, string srcRoot, string installerDir, string outDir, string rawVersion) PrepareLinuxContext()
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
        return (distDir, mainBinName, srcRoot, installerDir, outDir, rawVersion);
    }

    static bool IsLinuxExecutable(string filePath, string mainBinName)
    {
        string fileName = Path.GetFileName(filePath);
        string ext = Path.GetExtension(filePath);
        return fileName.Equals(mainBinName, StringComparison.OrdinalIgnoreCase) ||
               fileName.Equals("BRMMupdater", StringComparison.OrdinalIgnoreCase) ||
               string.IsNullOrEmpty(ext) ||
               ext.Equals(".sh", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".so", StringComparison.OrdinalIgnoreCase);
    }

    static string GetDesktopEntryText(string mainBinName) =>
        "[Desktop Entry]\n" +
        "Type=Application\n" +
        "Name=BRMM\n" +
        "Comment=Brick Rigs Mod Manager\n" +
        $"Exec=/opt/brmm/{mainBinName} %u\n" +
        "Icon=brmm\n" +
        "Terminal=false\n" +
        "Categories=Game;Utility;\n" +
        "MimeType=x-scheme-handler/brmm;\n";

    static string GetLauncherScriptText(string mainBinName) =>
        "#!/bin/sh\n" +
        $"exec /opt/brmm/{mainBinName} \"$@\"\n";

    // =========================================================================
    // 1. DEBIAN / LINUX MINT (.deb)
    // =========================================================================
    static void BuildDeb()
    {
        var (distDir, mainBinName, _, installerDir, outDir, rawVersion) = PrepareLinuxContext();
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
            using (var tar = new TarWriter(gz, TarEntryFormat.Gnu, leaveOpen: true))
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

        byte[] dataTarGz = BuildLinuxDataTarGz(distDir, mainBinName, iconPngPath, prefixDotSlash: true);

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

    // =========================================================================
    // 2. ARCH LINUX / CACHYOS (.pkg.tar.zst)
    // =========================================================================
    static void BuildArch()
    {
        var (distDir, mainBinName, _, installerDir, outDir, rawVersion) = PrepareLinuxContext();
        string archVersion = rawVersion.Split('+')[0].Replace('-', '_');
        string pkgPath = Path.Combine(outDir, $"brmm-{archVersion}-1-x86_64.pkg.tar.zst");
        string iconPngPath = Path.Combine(installerDir, "icon.png");

        Console.WriteLine($"Packing '{distDir}' into Arch .pkg.tar.zst (Main binary: {mainBinName}, Version: {archVersion})...");

        const UnixFileMode mode755 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        const UnixFileMode mode644 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead;

        long totalBytes = Directory.GetFiles(distDir, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);

        string pkgInfo =
            $"pkgname = brmm\n" +
            $"pkgbase = brmm\n" +
            $"pkgver = {archVersion}-1\n" +
            $"pkgdesc = BRMM - Brick Rigs Mod Manager\n" +
            $"url = https://exp.brmm.ovh\n" +
            $"builddate = {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\n" +
            $"packager = Brick Rigs Modded Team <support@brmm.ovh>\n" +
            $"size = {totalBytes}\n" +
            $"arch = x86_64\n" +
            $"license = custom\n" +
            $"depend = glibc\n" +
            $"depend = gcc-libs\n" +
            $"depend = libx11\n" +
            $"depend = libice\n" +
            $"depend = libsm\n" +
            $"depend = fontconfig\n";

        using var fsOut = System.IO.File.Create(pkgPath);
        using var zstd = new CompressionStream(fsOut);
        using var tar = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: true);

        // .PKGINFO musi być pierwszym wpisem w paczce Arch Linuxa
        WriteTarTextEntry(tar, ".PKGINFO", pkgInfo, mode644);

        var createdDirs = new HashSet<string>(StringComparer.Ordinal);
        void EnsureDir(string tarDir)
        {
            if (!tarDir.EndsWith('/')) tarDir += "/";
            if (createdDirs.Add(tarDir))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, tarDir)
                {
                    Mode = mode755,
                    Uid = 0,
                    Gid = 0
                });
            }
        }

        EnsureDir("opt/");
        EnsureDir("opt/brmm/");
        EnsureDir("usr/");
        EnsureDir("usr/bin/");
        EnsureDir("usr/share/");
        EnsureDir("usr/share/applications/");

        foreach (string dir in Directory.GetDirectories(distDir, "*", SearchOption.AllDirectories))
        {
            string relDir = Path.GetRelativePath(distDir, dir).Replace('\\', '/');
            EnsureDir($"opt/brmm/{relDir}/");
        }

        foreach (string file in Directory.GetFiles(distDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(distDir, file).Replace('\\', '/');
            using var fs = System.IO.File.OpenRead(file);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"opt/brmm/{rel}")
            {
                Mode = IsLinuxExecutable(file, mainBinName) ? mode755 : mode644,
                Uid = 0,
                Gid = 0,
                DataStream = fs
            });
        }

        WriteTarTextEntry(tar, "usr/bin/brmm", GetLauncherScriptText(mainBinName), mode755);
        WriteTarTextEntry(tar, "usr/share/applications/brmm.desktop", GetDesktopEntryText(mainBinName), mode644);

        if (System.IO.File.Exists(iconPngPath))
        {
            EnsureDir("usr/share/icons/");
            EnsureDir("usr/share/icons/hicolor/");
            EnsureDir("usr/share/icons/hicolor/256x256/");
            EnsureDir("usr/share/icons/hicolor/256x256/apps/");

            using var iconStream = System.IO.File.OpenRead(iconPngPath);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "usr/share/icons/hicolor/256x256/apps/brmm.png")
            {
                Mode = mode644,
                Uid = 0,
                Gid = 0,
                DataStream = iconStream
            });
        }

        Console.WriteLine($"Arch package built successfully: {pkgPath}");
    }

    // =========================================================================
    // 3. FEDORA / NOBARA / BAZZITE (.rpm - czysty C#, działa z Windowsa!)
    // =========================================================================
    static void BuildRpm()
    {
        var (distDir, mainBinName, _, installerDir, outDir, rawVersion) = PrepareLinuxContext();
        string rpmVersion = rawVersion.Split('-', '+')[0];
        string rpmPath = Path.Combine(outDir, $"brmm-{rpmVersion}-1.x86_64.rpm");
        string iconPngPath = Path.Combine(installerDir, "icon.png");

        Console.WriteLine($"Packing '{distDir}' into .rpm (Main binary: {mainBinName}, Version: {rpmVersion})...");

        // Zbierz listę plików docelowych w RPM
        var entries = new List<(string targetPath, byte[] data, int mode, bool isDir)>();

        void AddDir(string path) => entries.Add((path, Array.Empty<byte>(), 0x41ED, true)); // 040755

        AddDir("/opt/brmm");
        foreach (string dir in Directory.GetDirectories(distDir, "*", SearchOption.AllDirectories))
        {
            string relDir = Path.GetRelativePath(distDir, dir).Replace('\\', '/');
            AddDir($"/opt/brmm/{relDir}");
        }

        foreach (string file in Directory.GetFiles(distDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(distDir, file).Replace('\\', '/');
            int mode = IsLinuxExecutable(file, mainBinName) ? 0x81ED : 0x81A4; // 0100755 vs 0100644
            entries.Add(($"/opt/brmm/{rel}", System.IO.File.ReadAllBytes(file), mode, false));
        }

        entries.Add(("/usr/bin/brmm", Encoding.UTF8.GetBytes(GetLauncherScriptText(mainBinName)), 0x81ED, false));
        entries.Add(("/usr/share/applications/brmm.desktop", Encoding.UTF8.GetBytes(GetDesktopEntryText(mainBinName)), 0x81A4, false));

        if (System.IO.File.Exists(iconPngPath))
        {
            entries.Add(("/usr/share/icons/hicolor/256x256/apps/brmm.png", System.IO.File.ReadAllBytes(iconPngPath), 0x81A4, false));
        }

        // 1. Zbuduj payload CPIO (SVR4 newc) + GZip
        byte[] payloadGz;
        int mtime = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            {
                int ino = 1;
                foreach (var e in entries)
                {
                    string cpioName = "." + e.targetPath;
                    WriteCpioEntry(gz, cpioName, e.data, e.mode, ino++, mtime);
                }
                WriteCpioEntry(gz, "TRAILER!!!", Array.Empty<byte>(), 0, 0, 0);
            }
            payloadGz = ms.ToArray();
        }

        // 2. Zbuduj główny Header RPM
        byte[] headerBytes = BuildRpmHeader(entries, rpmVersion, "1", mtime);

        // 3. Zbuduj Signature Header (SHA256 + MD5 + rozmiar)
        byte[] headerAndPayload = new byte[headerBytes.Length + payloadGz.Length];
        Buffer.BlockCopy(headerBytes, 0, headerAndPayload, 0, headerBytes.Length);
        Buffer.BlockCopy(payloadGz, 0, headerAndPayload, headerBytes.Length, payloadGz.Length);

        byte[] sigHeaderBytes = BuildRpmSignatureHeader(headerBytes, headerAndPayload);

        // 4. Zapisz plik .rpm (96-bajtowy Lead + Signature + Header + Payload)
        using (var rpm = System.IO.File.Create(rpmPath))
        {
            byte[] lead = new byte[96];
            lead[0] = 0xED; lead[1] = 0xAB; lead[2] = 0xEE; lead[3] = 0xDB; // magic
            lead[4] = 3; lead[5] = 0; // RPM v3.0
            lead[6] = 0; lead[7] = 0; // Binary package
            lead[8] = 0; lead[9] = 1; // x86_64 arch
            byte[] leadName = Encoding.ASCII.GetBytes($"brmm-{rpmVersion}-1");
            Array.Copy(leadName, 0, lead, 10, Math.Min(leadName.Length, 65));
            lead[76] = 0; lead[77] = 1; // Linux OS
            lead[78] = 0; lead[79] = 5; // Header-style signature
            rpm.Write(lead);

            rpm.Write(sigHeaderBytes);
            rpm.Write(headerBytes);
            rpm.Write(payloadGz);
        }

        Console.WriteLine($"RPM built successfully: {rpmPath}");
    }

    static byte[] BuildLinuxDataTarGz(string distDir, string mainBinName, string iconPngPath, bool prefixDotSlash)
    {
        const UnixFileMode mode755 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        const UnixFileMode mode644 =
            UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead;

        string p = prefixDotSlash ? "./" : "";

        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Gnu, leaveOpen: true))
        {
            var createdDirs = new HashSet<string>(StringComparer.Ordinal);
            void EnsureDir(string tarDir)
            {
                if (!tarDir.EndsWith('/')) tarDir += "/";
                if (createdDirs.Add(tarDir))
                {
                    tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, tarDir)
                    {
                        Mode = mode755,
                        Uid = 0,
                        Gid = 0
                    });
                }
            }

            if (prefixDotSlash) EnsureDir("./");
            EnsureDir($"{p}opt/");
            EnsureDir($"{p}opt/brmm/");
            EnsureDir($"{p}usr/");
            EnsureDir($"{p}usr/bin/");
            EnsureDir($"{p}usr/share/");
            EnsureDir($"{p}usr/share/applications/");

            foreach (string dir in Directory.GetDirectories(distDir, "*", SearchOption.AllDirectories))
            {
                string relDir = Path.GetRelativePath(distDir, dir).Replace('\\', '/');
                EnsureDir($"{p}opt/brmm/{relDir}/");
            }

            foreach (string file in Directory.GetFiles(distDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(distDir, file).Replace('\\', '/');
                using var fs = System.IO.File.OpenRead(file);
                tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, $"{p}opt/brmm/{rel}")
                {
                    Mode = IsLinuxExecutable(file, mainBinName) ? mode755 : mode644,
                    Uid = 0,
                    Gid = 0,
                    DataStream = fs
                });
            }

            WriteTarTextEntry(tar, $"{p}usr/bin/brmm", GetLauncherScriptText(mainBinName), mode755);
            WriteTarTextEntry(tar, $"{p}usr/share/applications/brmm.desktop", GetDesktopEntryText(mainBinName), mode644);

            if (System.IO.File.Exists(iconPngPath))
            {
                EnsureDir($"{p}usr/share/icons/");
                EnsureDir($"{p}usr/share/icons/hicolor/");
                EnsureDir($"{p}usr/share/icons/hicolor/256x256/");
                EnsureDir($"{p}usr/share/icons/hicolor/256x256/apps/");

                using var iconStream = System.IO.File.OpenRead(iconPngPath);
                tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, $"{p}usr/share/icons/hicolor/256x256/apps/brmm.png")
                {
                    Mode = mode644,
                    Uid = 0,
                    Gid = 0,
                    DataStream = iconStream
                });
            }
        }
        return ms.ToArray();
    }

    // --- Pomocnicze funkcje binarne dla RPM ---
    static void WriteCpioEntry(Stream s, string name, byte[] data, int mode, int ino, int mtime)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name + "\0");
        string hdr =
            "070701" +
            ino.ToString("x8") +
            mode.ToString("x8") +
            "00000000" + // uid
            "00000000" + // gid
            "00000001" + // nlink
            mtime.ToString("x8") +
            data.Length.ToString("x8") +
            "00000000" + // devmajor
            "00000000" + // devminor
            "00000000" + // rdevmajor
            "00000000" + // rdevminor
            nameBytes.Length.ToString("x8") +
            "00000000";  // check

        s.Write(Encoding.ASCII.GetBytes(hdr));
        s.Write(nameBytes);
        int hdrPad = (4 - ((110 + nameBytes.Length) % 4)) % 4;
        for (int i = 0; i < hdrPad; i++) s.WriteByte(0);

        s.Write(data);
        int dataPad = (4 - (data.Length % 4)) % 4;
        for (int i = 0; i < dataPad; i++) s.WriteByte(0);
    }

    static byte[] BuildRpmHeader(List<(string targetPath, byte[] data, int mode, bool isDir)> entries, string version, string release, int mtime)
    {
        long totalSize = entries.Sum(e => (long)e.data.Length);
        var dirNames = entries.Select(e => Path.GetDirectoryName(e.targetPath)!.Replace('\\', '/') + "/").Distinct().ToList();
        var dirIndexes = entries.Select(e => dirNames.IndexOf(Path.GetDirectoryName(e.targetPath)!.Replace('\\', '/') + "/")).ToArray();
        var baseNames = entries.Select(e => Path.GetFileName(e.targetPath)).ToArray();
        var fileSizes = entries.Select(e => e.data.Length).ToArray();
        var fileModes = entries.Select(e => (short)e.mode).ToArray();
        var fileMtimes = entries.Select(_ => mtime).ToArray();
        var fileFlags = entries.Select(_ => 0).ToArray();
        var fileUsers = entries.Select(_ => "root").ToArray();
        var fileGroups = entries.Select(_ => "root").ToArray();
        var fileDigests = entries.Select(e => e.isDir ? "" : Convert.ToHexString(SHA256.HashData(e.data)).ToLowerInvariant()).ToArray();
        var fileLinks = entries.Select(_ => "").ToArray();
        var fileRdevs = entries.Select(_ => (short)0).ToArray();
        var fileInodes = entries.Select((_, i) => i + 1).ToArray();
        var fileLangs = entries.Select(_ => "").ToArray();

        var tags = new List<(int tag, int type, byte[] data, int count)>
        {
            (100, 8, Encoding.UTF8.GetBytes("C\0"), 1), // HEADERI18NTABLE
            (1000, 6, Encoding.UTF8.GetBytes("brmm\0"), 1), // NAME
            (1001, 6, Encoding.UTF8.GetBytes(version + "\0"), 1), // VERSION
            (1002, 6, Encoding.UTF8.GetBytes(release + "\0"), 1), // RELEASE
            (1004, 9, Encoding.UTF8.GetBytes("BRMM - Brick Rigs Mod Manager\0"), 1), // SUMMARY
            (1005, 9, Encoding.UTF8.GetBytes("Manage, create, and launch Brick Rigs mods and modpacks.\0"), 1), // DESCRIPTION
            (1006, 4, PackInt32(mtime), 1), // BUILDTIME
            (1009, 4, PackInt32((int)Math.Min(int.MaxValue, totalSize)), 1), // SIZE
            (1014, 6, Encoding.UTF8.GetBytes("Proprietary\0"), 1), // LICENSE
            (1016, 9, Encoding.UTF8.GetBytes("Amusements/Games\0"), 1), // GROUP
            (1020, 6, Encoding.UTF8.GetBytes("https://exp.brmm.ovh\0"), 1), // URL
            (1021, 6, Encoding.UTF8.GetBytes("linux\0"), 1), // OS
            (1022, 6, Encoding.UTF8.GetBytes("x86_64\0"), 1), // ARCH
            (1028, 4, PackInt32Array(fileSizes), entries.Count), // FILESIZES
            (1030, 3, PackInt16Array(fileModes), entries.Count), // FILEMODES
            (1033, 3, PackInt16Array(fileRdevs), entries.Count), // FILERDEVS
            (1034, 4, PackInt32Array(fileMtimes), entries.Count), // FILEMTIMES
            (1035, 8, PackStringArray(fileDigests), entries.Count), // FILEDIGESTS
            (1036, 8, PackStringArray(fileLinks), entries.Count), // FILELINKTOS
            (1037, 4, PackInt32Array(fileFlags), entries.Count), // FILEFLAGS
            (1039, 8, PackStringArray(fileUsers), entries.Count), // FILEUSERNAME
            (1040, 8, PackStringArray(fileGroups), entries.Count), // FILEGROUPNAME
            (1044, 6, Encoding.UTF8.GetBytes($"brmm-{version}-{release}.src.rpm\0"), 1), // SOURCERPM
            (1095, 4, PackInt32Array(fileInodes), entries.Count), // FILEINODES
            (1096, 8, PackStringArray(fileLangs), entries.Count), // FILELANGS
            (1116, 4, PackInt32Array(dirIndexes), entries.Count), // DIRINDEXES
            (1117, 8, PackStringArray(baseNames), entries.Count), // BASENAMES
            (1118, 8, PackStringArray(dirNames), dirNames.Count), // DIRNAMES
            (1124, 6, Encoding.UTF8.GetBytes("cpio\0"), 1), // PAYLOADFORMAT
            (1125, 6, Encoding.UTF8.GetBytes("gzip\0"), 1), // PAYLOADCOMPRESSOR
            (1126, 6, Encoding.UTF8.GetBytes("9\0"), 1), // PAYLOADFLAGS
            (5011, 4, PackInt32(8), 1), // FILEDIGESTALGO (SHA256 = 8)
        };

        return SerializeRpmHeaderStructure(tags, immutableTag: 63);
    }

    static byte[] BuildRpmSignatureHeader(byte[] headerBytes, byte[] headerAndPayload)
    {
        string sha256Hex = Convert.ToHexString(SHA256.HashData(headerBytes)).ToLowerInvariant();
        byte[] md5Bytes = MD5.HashData(headerAndPayload);

        var tags = new List<(int tag, int type, byte[] data, int count)>
        {
            (269, 6, Encoding.UTF8.GetBytes(sha256Hex + "\0"), 1), // RPMSIGTAG_SHA256
            (1000, 4, PackInt32(headerAndPayload.Length), 1), // RPMSIGTAG_SIZE
            (1004, 7, md5Bytes, 16), // RPMSIGTAG_MD5
        };

        byte[] raw = SerializeRpmHeaderStructure(tags, immutableTag: 62);
        int pad = (8 - (raw.Length % 8)) % 8;
        if (pad == 0) return raw;
        byte[] padded = new byte[raw.Length + pad];
        Buffer.BlockCopy(raw, 0, padded, 0, raw.Length);
        return padded;
    }

    static byte[] SerializeRpmHeaderStructure(List<(int tag, int type, byte[] data, int count)> tags, int immutableTag)
    {
        tags.Sort((a, b) => a.tag.CompareTo(b.tag));

        using var store = new MemoryStream();
        var indexEntries = new List<(int tag, int type, int offset, int count)>();

        foreach (var t in tags)
        {
            int align = t.type switch { 3 => 2, 4 => 4, 5 => 8, _ => 1 };
            while (store.Length % align != 0) store.WriteByte(0);

            int offset = (int)store.Length;
            store.Write(t.data);
            indexEntries.Add((t.tag, t.type, offset, t.count));
        }

        // Immutable region trailer
        int trailerOffset = (int)store.Length;
        byte[] trailerData = new byte[16];
        WriteBigEndianInt32(trailerData, 0, immutableTag);
        WriteBigEndianInt32(trailerData, 4, 7); // BIN
        WriteBigEndianInt32(trailerData, 8, -((indexEntries.Count + 1) * 16));
        WriteBigEndianInt32(trailerData, 12, 16);
        store.Write(trailerData);

        var finalIndex = new List<(int tag, int type, int offset, int count)>
        {
            (immutableTag, 7, trailerOffset, 16)
        };
        finalIndex.AddRange(indexEntries);

        byte[] storeBytes = store.ToArray();
        using var outMs = new MemoryStream();
        outMs.Write(new byte[] { 0x8E, 0xAD, 0xE8, 0x01, 0x00, 0x00, 0x00, 0x00 }); // Header magic + v1 + reserved

        byte[] counts = new byte[8];
        WriteBigEndianInt32(counts, 0, finalIndex.Count);
        WriteBigEndianInt32(counts, 4, storeBytes.Length);
        outMs.Write(counts);

        foreach (var idx in finalIndex)
        {
            byte[] entry = new byte[16];
            WriteBigEndianInt32(entry, 0, idx.tag);
            WriteBigEndianInt32(entry, 4, idx.type);
            WriteBigEndianInt32(entry, 8, idx.offset);
            WriteBigEndianInt32(entry, 12, idx.count);
            outMs.Write(entry);
        }

        outMs.Write(storeBytes);
        return outMs.ToArray();
    }

    static byte[] PackInt32(int v) { var b = new byte[4]; WriteBigEndianInt32(b, 0, v); return b; }
    static byte[] PackInt32Array(int[] arr) { var b = new byte[arr.Length * 4]; for (int i = 0; i < arr.Length; i++) WriteBigEndianInt32(b, i * 4, arr[i]); return b; }
    static byte[] PackInt16Array(short[] arr) { var b = new byte[arr.Length * 2]; for (int i = 0; i < arr.Length; i++) { b[i * 2] = (byte)(arr[i] >> 8); b[i * 2 + 1] = (byte)arr[i]; } return b; }
    static byte[] PackStringArray(IEnumerable<string> arr)
    {
        using var ms = new MemoryStream();
        foreach (var s in arr) { ms.Write(Encoding.UTF8.GetBytes(s)); ms.WriteByte(0); }
        return ms.ToArray();
    }
    static void WriteBigEndianInt32(byte[] buf, int offset, int v)
    {
        buf[offset] = (byte)(v >> 24);
        buf[offset + 1] = (byte)(v >> 16);
        buf[offset + 2] = (byte)(v >> 8);
        buf[offset + 3] = (byte)v;
    }

    // =========================================================================
    // ISTNIEJĄCE METODY POMOCNICZE (bez zmian)
    // =========================================================================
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
            Uid = 0,
            Gid = 0,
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