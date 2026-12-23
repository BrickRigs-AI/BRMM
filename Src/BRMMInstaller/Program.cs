using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using WixSharp;
using WixSharp.CommonTasks;
using WixSharp.Controls;

class Program
{
    static void Main()
    {
        string distDir = FindDistFolder()
            ?? throw new DirectoryNotFoundException(
                "Could not find 'dist' folder. Run the build command first.");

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

        string iconPath = Path.Combine(installerDir, "icon.ico");
        string bannerPath = Path.Combine(installerDir, "banner.png");         // 493 x 58 px
        string backgroundPath = Path.Combine(installerDir, "background.png"); // 493 x 312 px

        Console.WriteLine($"Packing '{distDir}' (Main EXE: {mainExeName})...");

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

            // Register brmm:// custom URL protocol (for /quicklogin)
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm", "", "URL:BRMM Protocol"),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm", "URL Protocol", ""),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm\DefaultIcon", "", $"[INSTALLDIR]{mainExeName},0"),
            new RegValue(RegistryHive.LocalMachine, @"Software\Classes\brmm\shell\open\command", "", $"\"[INSTALLDIR]{mainExeName}\" \"%1\""),

            // Show "Launch BRMM" checkbox on the Finish screen (checked by default)
            new Property("WIXUI_EXITDIALOGOPTIONALCHECKBOX", "1"),
            new Property("WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT", "Launch BRMM"),

            // Define launch action (triggered when Finish is clicked with the checkbox checked)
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
        project.Version = new Version("1.0.0.0");
        project.Platform = Platform.x64;
        project.UI = WUI.WixUI_InstallDir;
        project.RemoveDialogsBetween(NativeDialogs.WelcomeDlg, NativeDialogs.InstallDirDlg);

        // Wire Finish button -> LaunchBRMM when the checkbox is checked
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

    static string? FindDistFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "dist");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        string cwdCandidate = Path.Combine(Environment.CurrentDirectory, "dist");
        return Directory.Exists(cwdCandidate) ? cwdCandidate : null;
    }
}