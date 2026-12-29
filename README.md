
<p align="center">
  <img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/main_logo.png" alt="BRMM Main Logo">
</p>

## System Requirements

```text
OS: Windows 10/11 (x64 / ARM64), Linux (x64 / ARM64 — Debian/Ubuntu/Mint, Fedora/Nobara/Bazzite, Arch/CachyOS, AppImage, or portable .tar.gz / .zip), or macOS (x64 / ARM64 — portable)
Game: Brick Rigs, version 1.6+ (Steam / Proton supported on Linux)
```

---

## What Is This?

**BRMM (Brick Rigs Mod Manager)** is an unofficial, cross-platform, plug-and-play mod and modpack management solution for **Brick Rigs**, built with **.NET 11** and **Avalonia UI** for **Windows, Linux (wide distro support), and macOS**. With BRMM, you can:

- Browse and discover mods and modpacks in a clean GUI (with multiple Home screen layouts).
- Enjoy full support for all types of mods.
- Get automatic updates whenever mods are updated.
- Create, edit, import, and share custom modpacks, and launch Brick Rigs directly with a chosen modpack.
- Stay up to date automatically with the built-in cross-platform **`BRMMupdater`** (supports `.zip` and `.tar.gz` updates).

For those concerned about privacy and usage terms, our [Privacy Policy](https://rt.brmm.ovh/tosandprivacy) and [Terms and Conditions](https://rt.brmm.ovh/tosandprivacy) are available online.

---

# Using BRMM

## BRMM Showcase

<!-- Todo update this when i push it from exp to global -->
<img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/ss_brmm_home.PNG" alt="BRMM Home Screenshot">
<img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/ss_brmm_mod_installation.PNG" alt="BRMM Mod Installation Screenshot">
<img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/ss_brmm_modpacks.PNG" alt="BRMM Modpacks Screenshot">
<img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/ss_brmm_mods.PNG" alt="BRMM Mods Screenshot">

---

## Getting Started with BRMM

Download the latest release for your operating system from the [Releases](https://github.com/BrickRigs-AI/BRMM/releases) page or [exp.brmm.ovh](https://exp.brmm.ovh):

### Windows (`.msi` or Portable `.zip`)

**Installer (`.msi` — Recommended):**
1. Download **`BRMMSetup.msi`** from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Run the installer:
   <img src="https://github.com/ControllerPog/BRMM/blob/main/Assets/Img/ss_brmm_installator.PNG" alt="BRMM Installer Screenshot">
3. Follow the setup wizard, leave **Launch BRMM** checked on the Finish screen, and enjoy!

**Portable (`.zip`):**
1. Download **`BRMM-win-x64.zip`** (or **`BRMM-win-arm64.zip`**) from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Extract the archive to a folder of your choice and run **`BRMM.exe`**.

### Linux

BRMM supports most modern Linux distributions via native packages, universal binaries, or portable archives:

#### Debian / Ubuntu / Linux Mint (`.deb`)
1. Download **`brmm_<version>_amd64.deb`** from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Install it with `apt`:
   ```bash
   sudo apt install ./brmm_<version>_amd64.deb
   ```
3. Launch **`brmm`** from your terminal or Application Menu.

#### Fedora / Nobara / Bazzite / RHEL-based (`.rpm`)
1. Download the **`.rpm`** package from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Install it:
   ```bash
   sudo dnf install ./brmm-*.rpm
   ```
   *(On immutable distros like **Bazzite** / Fedora Silverblue, use `rpm-ostree install ./brmm-*.rpm` or use the AppImage / Portable build.)*
3. Launch **`brmm`** from your terminal or Application Menu.

#### Arch Linux / CachyOS / Manjaro / EndeavourOS (`.pkg.tar.zst`)
1. Download the **`.pkg.tar.zst`** package from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Install it with `pacman`:
   ```bash
   sudo pacman -U ./brmm-*.pkg.tar.zst
   ```
3. Launch **`brmm`** from your terminal or Application Menu.

#### Universal Linux Binary (`.AppImage`)
Works across virtually all Linux distributions (including openSUSE, SteamOS / Steam Deck, NixOS, Void, etc.) without system installation:
1. Download the **`.AppImage`** file from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Make it executable and run it:
   ```bash
   chmod +x BRMM-*.AppImage
   ./BRMM-*.AppImage
   ```

#### Portable / Any Other Distro (`.tar.gz` / `.zip`)
1. Download **`BRMM-linux-x64.tar.gz`** (or **`BRMM-linux-arm64.tar.gz`** / `.zip`) from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Extract it and run BRMM:
   ```bash
   mkdir -p ~/BRMM && tar -xzf BRMM-linux-x64.tar.gz -C ~/BRMM
   cd ~/BRMM
   chmod +x BRMM BRMMupdater
   ./BRMM
   ```

### macOS — Portable (`.tar.gz` / `.zip`)
1. Download **`BRMM-osx-arm64.tar.gz`** (Apple Silicon) or **`BRMM-osx-x64.tar.gz`** (Intel) from [Releases](https://github.com/BrickRigs-AI/BRMM/releases/latest).
2. Extract it and run BRMM:
   ```bash
   mkdir -p ~/BRMM && tar -xzf BRMM-osx-arm64.tar.gz -C ~/BRMM
   cd ~/BRMM
   chmod +x BRMM BRMMupdater
   ./BRMM
   ```

---

## Contributing to BRMM

### Source Code

Anyone who wants to improve BRMM is welcome to open a pull request targeting `Src`. Please include a clear description of your changes so your PR is easier to review and approve. This is a **semi-community project**, so please don't fork it into another public repository unless it is used to contribute back to this project.

You can build and run BRMM from source (or compile portable `.zip` / `.tar.gz` archives and `.msi` / `.deb` installers for Windows, Linux, and macOS) using [these instructions](Assets/Documentation/src.md).

### Uploading Mods

Any Brick Rigs modder can upload and manage their mods on BRMM via [exp.brmm.ovh](https://exp.brmm.ovh) for experimental builds.

---

## Credits

- [TLM](https://github.com/anonymous-editor): For creating the original BRMM and inspiring the project.
- [Akizek](https://github.com/xAkizek): For taking the screenshots for BRMM.