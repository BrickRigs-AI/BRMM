## Running BRMM From Source Code

The source code is located inside the `Src` folder and is split into four projects:
- `BRMM_Core` — shared core logic, mod/modpack storage, and API client
- `BRMM_EXPER` — main cross-platform Avalonia desktop application (Windows, Linux, macOS)
- `BRMMupdater` — standalone cross-platform auto-updater binary (supports `.zip` and `.tar.gz` updates on Windows, Linux, and macOS)
- `BRMMInstaller` — builds both the Windows `.msi` (`WixSharp`) and Linux `.deb` packages

### Prerequisites

To build and run BRMM from source, you'll need:
- **[.NET 11 SDK](https://dotnet.microsoft.com/download)** (or newer)
- **Windows:** **Visual Studio** (with the **.NET desktop development** workload) — *or JetBrains Rider / VS Code with C# Dev Kit*
- **Linux / macOS:** Any IDE/editor (**JetBrains Rider** or **VS Code** with C# Dev Kit) or just the `dotnet` CLI (`dpkg-deb` is preinstalled on Debian/Ubuntu for `.deb` packaging; `tar`/`zip` for portable archives)
- **WiX Toolset CLI v6.0.2** *(Windows only — needed if you plan to build the `.msi` installer)*:
  ```bat
  dotnet tool install --global wix --version 6.0.2
  ```

> [!TIP]
> You no longer need `.NET Framework 4.7.2`, `WebView2`, or the `Visual Studio Installer Projects` extension. All NuGet dependencies (`Avalonia`, `SkiaSharp`, `DiscordRichPresence`, `WixSharp_wix4.bin`, etc.) are restored automatically when you open or build the project.

If your IDE ever reports missing dependencies, run a manual restore from the project folder:
```bash
dotnet restore
```

### Running the App

#### Windows (Visual Studio)
1. Open the `BRMM_EXPER` solution (`.sln` / `.slnx`) in **Visual Studio**.
2. Set **`BRMM_EXPER`** as the Startup Project and press **F5**.

#### Linux / macOS (Terminal)
From the `Src` folder:
```bash
dotnet run --project "$(find ./BRMM_EXPER -name '*.csproj' ! -name '*Test*' | head -n 1)"
```

*(You can also build without running via `dotnet build` on that `.csproj`.)*

---

## Building Portable Archives & Installers (`.zip` / `.tar.gz` / `.msi` / `.deb`)

All installer outputs (`.msi`, `.deb`) are placed in `Src/installer_out/`, and portable multi-OS archives (`.zip`, `.tar.gz`) are placed in `Src/publish/`.

### All OSes Portable Builds + Windows `.msi` (`cmd.exe` in `Src\`)

Builds `BRMM_Core`, publishes self-contained `BRMM_EXPER` + `BRMMupdater` binaries for **all target platforms** (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`), packages `publish/BRMM-<rid>.zip` (and `publish/BRMM-linux-*.tar.gz`), and builds the Windows `.msi` installer from `dist\`:

```bat
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; function Get-Proj($d){ $p=@(Get-ChildItem $d -Recurse -Filter *.csproj | Where-Object { $_.Name -notmatch 'Test' }); if($p.Count -ne 1){ Write-Host ('Multiple or zero .csproj files in ' + $d + ':'); $p.FullName; exit 1 }; $p[0].FullName }; $dist=Join-Path $PWD 'dist'; $pub=Join-Path $PWD 'publish'; if(Test-Path $dist){ Remove-Item $dist -Recurse -Force }; if(Test-Path $pub){ Remove-Item $pub -Recurse -Force }; New-Item -ItemType Directory $dist | Out-Null; New-Item -ItemType Directory $pub | Out-Null; $core=Get-Proj '.\BRMM_Core'; $exper=Get-Proj '.\BRMM_EXPER'; $upd=Get-Proj '.\BRMMupdater'; $inst=Get-Proj '.\BRMMInstaller'; dotnet build $core -c Release; if($LASTEXITCODE){exit $LASTEXITCODE}; $rids=@('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64'); foreach($rid in $rids){ $out=if($rid -eq 'win-x64'){ $dist } else { Join-Path $pub $rid }; New-Item -ItemType Directory $out -Force | Out-Null; dotnet publish $exper -c Release -r $rid --self-contained true -p:DebugType=None -o $out; if($LASTEXITCODE){exit $LASTEXITCODE}; dotnet publish $upd -c Release -r $rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $out; if($LASTEXITCODE){exit $LASTEXITCODE}; Get-ChildItem $out -Filter *.pdb -Recurse | Remove-Item -Force; $zip=Join-Path $pub ('BRMM-' + $rid + '.zip'); if(Get-Command tar -ErrorAction SilentlyContinue){ tar -a -cf $zip -C $out . ; if($rid -like 'linux-*'){ tar -czf (Join-Path $pub ('BRMM-' + $rid + '.tar.gz')) -C $out . } } else { Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -Force } }; if($env:OS -eq 'Windows_NT'){ dotnet run --project $inst -c Release; if($LASTEXITCODE){exit $LASTEXITCODE} }"
```

### Single-Target Installer Builds on Windows (`cmd.exe` in `Src\`)

**Windows (`.msi` only):**
```bat
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; function Get-Proj($d){ $p=@(Get-ChildItem $d -Recurse -Filter *.csproj | Where-Object { $_.Name -notmatch 'Test' }); if($p.Count -ne 1){ Write-Host ('Multiple or zero .csproj files in ' + $d + ':'); $p.FullName; exit 1 }; $p[0].FullName }; $dist=Join-Path $PWD 'dist'; if(Test-Path $dist){ Remove-Item $dist -Recurse -Force }; New-Item -ItemType Directory $dist | Out-Null; dotnet build (Get-Proj '.\BRMM_Core') -c Release; if($LASTEXITCODE){exit $LASTEXITCODE}; dotnet publish (Get-Proj '.\BRMM_EXPER') -c Release -r win-x64 --self-contained true -p:DebugType=None -o $dist; if($LASTEXITCODE){exit $LASTEXITCODE}; dotnet publish (Get-Proj '.\BRMMupdater') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $dist; if($LASTEXITCODE){exit $LASTEXITCODE}; Get-ChildItem $dist -Filter *.pdb -Recurse | Remove-Item -Force; dotnet run --project (Get-Proj '.\BRMMInstaller') -c Release"
```

**Linux (`.deb` built from Windows):**
```bat
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; function Get-Proj($d){ $p=@(Get-ChildItem $d -Recurse -Filter *.csproj | Where-Object { $_.Name -notmatch 'Test' }); if($p.Count -ne 1){ Write-Host ('Multiple or zero .csproj files in ' + $d + ':'); $p.FullName; exit 1 }; $p[0].FullName }; $dist=Join-Path $PWD 'dist-linux'; if(Test-Path $dist){ Remove-Item $dist -Recurse -Force }; New-Item -ItemType Directory $dist | Out-Null; dotnet build (Get-Proj '.\BRMM_Core') -c Release; if($LASTEXITCODE){exit $LASTEXITCODE}; dotnet publish (Get-Proj '.\BRMM_EXPER') -c Release -r linux-x64 --self-contained true -p:DebugType=None -o $dist; if($LASTEXITCODE){exit $LASTEXITCODE}; dotnet publish (Get-Proj '.\BRMMupdater') -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $dist; if($LASTEXITCODE){exit $LASTEXITCODE}; Get-ChildItem $dist -Filter *.pdb -Recurse | Remove-Item -Force; dotnet run --project (Get-Proj '.\BRMMInstaller') -c Release -- --deb"
```

### On Linux / macOS (`bash` in `Src/`)

#### All OSes Portable Builds (`bash`)

Run this from `Src/` to build `BRMM_Core` and publish portable `.zip` / `.tar.gz` archives for all OSes (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`) into `Src/publish/`:

```bash
set -e

get_proj() { find "$1" -name '*.csproj' ! -name '*Test*' | head -n 1; }

CORE_PROJ="$(get_proj ./BRMM_Core)"
EXPER_PROJ="$(get_proj ./BRMM_EXPER)"
UPDATER_PROJ="$(get_proj ./BRMMupdater)"

rm -rf publish
mkdir -p publish

dotnet build "$CORE_PROJ" -c Release

for RID in win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64; do
    OUT="publish/$RID"
    mkdir -p "$OUT"
    dotnet publish "$EXPER_PROJ" -c Release -r "$RID" --self-contained true -p:DebugType=None -o "$OUT"
    dotnet publish "$UPDATER_PROJ" -c Release -r "$RID" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$OUT"
    find "$OUT" -name '*.pdb' -delete

    if command -v zip >/dev/null 2>&1; then
        (cd "$OUT" && zip -qr "../BRMM-${RID}.zip" .)
    elif command -v python3 >/dev/null 2>&1; then
        python3 -c "import shutil; shutil.make_archive('publish/BRMM-${RID}', 'zip', '$OUT')"
    fi

    if [[ "$RID" == linux-* || "$RID" == osx-* ]]; then
        tar -czf "publish/BRMM-${RID}.tar.gz" -C "$OUT" .
    fi
done
```

#### Linux `.deb` Package (`bash`)

Run this script from `Src/` to build `BRMM_Core`, publish `BRMM_EXPER` + `BRMMupdater` for `linux-x64`, and package `installer_out/brmm_<version>_amd64.deb` using `dpkg-deb`:

```bash
set -e

get_proj() { find "$1" -name '*.csproj' ! -name '*Test*' | head -n 1; }

EXPER_PROJ="$(get_proj ./BRMM_EXPER)"
CORE_PROJ="$(get_proj ./BRMM_Core)"
UPDATER_PROJ="$(get_proj ./BRMMupdater)"

rm -rf dist-linux deb_stage
mkdir -p dist-linux deb_stage/DEBIAN deb_stage/opt/brmm deb_stage/usr/bin deb_stage/usr/share/applications installer_out

dotnet build "$CORE_PROJ" -c Release
dotnet publish "$EXPER_PROJ" -c Release -r linux-x64 --self-contained true -p:DebugType=None -o dist-linux
dotnet publish "$UPDATER_PROJ" -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o dist-linux
find dist-linux -name '*.pdb' -delete

MAIN_BIN=$( ([ -f dist-linux/BRMM ] && echo BRMM) || ([ -f dist-linux/BRMM_EXPER ] && echo BRMM_EXPER) || basename "$(find dist-linux -maxdepth 1 -type f -executable ! -name 'BRMMupdater' ! -name 'createdump' | head -n 1)" )
VER=$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' "$EXPER_PROJ" | head -n 1)
[ -n "$VER" ] || VER="1.0.0"
VER="${VER%%+*}"
VER="${VER//-/\~}"

cp -a dist-linux/. deb_stage/opt/brmm/
chmod +x "deb_stage/opt/brmm/$MAIN_BIN"
[ -f deb_stage/opt/brmm/BRMMupdater ] && chmod +x deb_stage/opt/brmm/BRMMupdater

INSTALLED_KB=$(du -sk deb_stage/opt/brmm | cut -f1)

cat > deb_stage/usr/bin/brmm <<EOF
#!/bin/sh
exec /opt/brmm/$MAIN_BIN "\$@"
EOF
chmod 755 deb_stage/usr/bin/brmm

cat > deb_stage/usr/share/applications/brmm.desktop <<EOF
[Desktop Entry]
Type=Application
Name=BRMM
Comment=Brick Rigs Mod Manager
Exec=/opt/brmm/$MAIN_BIN %u
Icon=brmm
Terminal=false
Categories=Game;Utility;
MimeType=x-scheme-handler/brmm;
EOF

if [ -f ./BRMMInstaller/icon.png ]; then
    mkdir -p deb_stage/usr/share/icons/hicolor/256x256/apps
    cp ./BRMMInstaller/icon.png deb_stage/usr/share/icons/hicolor/256x256/apps/brmm.png
fi

cat > deb_stage/DEBIAN/control <<EOF
Package: brmm
Version: $VER
Section: games
Priority: optional
Architecture: amd64
Maintainer: Brick Rigs Modded Team <support@brmm.ovh>
Installed-Size: $INSTALLED_KB
Depends: libc6, libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libfontconfig1
Homepage: https://exp.brmm.ovh
Description: BRMM - Brick Rigs Mod Manager
 Manage, create, and launch Brick Rigs mods and modpacks.
EOF

cat > deb_stage/DEBIAN/postinst <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
EOF
cp deb_stage/DEBIAN/postinst deb_stage/DEBIAN/postrm
chmod 755 deb_stage/DEBIAN/postinst deb_stage/DEBIAN/postrm

dpkg-deb --build --root-owner-group deb_stage "installer_out/brmm_${VER}_amd64.deb"
rm -rf deb_stage
```

> [!NOTE]
> The installer version is automatically read from the published `BRMM_EXPER` assembly/project version. Optional installer assets (`icon.ico`, `icon.png`, `banner.png`, `background.png`) can be placed inside `Src/BRMMInstaller/`.