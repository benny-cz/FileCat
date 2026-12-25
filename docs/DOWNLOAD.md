# Download FileCat

<!-- filecat-download-release: 1.2.0 -->

**On this page**

- [Choose your download](#choose-your-download) · [WinGet](#install-with-winget-on-windows-11-x64) · [Scoop](#install-with-scoop-on-windows-x64)
- Linux · [APT](#install-from-the-signed-apt-repository) · [pacman](#install-on-arch-linux) · [Fedora](#install-on-fedora) · [openSUSE](#install-on-opensuse-tumbleweed) · [NixOS](#install-on-nixos) · [AppImage](#run-the-appimage-on-linux-x86_64)
- [Terminal edition](#the-terminal-ui-filecat-tui) · [Verify your download](#check-your-download)

## Choose your download

Choose your operating system and processor architecture.

On Windows 11 x64, you can also [install FileCat from the Microsoft Store](https://apps.microsoft.com/detail/xpddh26h8bfntp). [Get help with FileCat](SUPPORT.md) if you have trouble installing or starting it.

| Your system | Start here | Other package options |
|---|---|---|
| Windows 11 or Windows 10 (version 1607 or later) · x64 | [Installer (.exe)](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-x64-setup.exe) | [Portable ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-x64-portable.zip) · [Framework-dependent ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-x64-fdd.zip) |
| Windows 11 · ARM64 (preview) | [Native ARM64 installer (.exe)](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-arm64-setup.exe) | [Native ARM64 portable ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-arm64-portable.zip) · [Framework-dependent ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-arm64-fdd.zip) |
| Debian 13, Ubuntu 24.04/26.04 LTS, Linux Mint 22.x and 27 Cinnamon, Kubuntu 26.04.1 LTS, Zorin OS 18.2 Core · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) · [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat_1.2.0_amd64.deb) | On Debian and Ubuntu: [AppImage](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-x86_64.AppImage) · [Portable tar.gz](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-linux-x64.tar.gz) (both need the [one-time guard step](#first-start-the-launch-guard)) |
| Pop!_OS 26.04 LTS · amd64 (verified on COSMIC and ext4) | [Signed APT repository](#install-from-the-signed-apt-repository) | Uses the `resolute` suite for FileCat and filecat-tui |
| MX Linux 25.4 AHS (Xfce) and LMDE 7 (Cinnamon) · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) | Verified on ext4. Use the `trixie` suite for both apps. |
| Arch Linux, CachyOS, EndeavourOS or Manjaro Stable · x86_64 | [Signed pacman repository](#install-on-arch-linux) | [Standalone pacman package and signature](https://www.filecat.eu/arch/) |
| Kali Rolling 2026.4 · amd64 (verified on X11 and ext4) | [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat_1.2.0_amd64.deb) | [Install or upgrade with local packages](https://www.filecat.eu/releases/1.2.0/#installing-upgrading-and-removing) |
| NixOS 26.11 · x86_64 | [Nix flake](#install-on-nixos) | [Original AppImage with FUSE and nix-ld](#run-the-original-appimage-on-nixos) |
| Fedora 45 Workstation or KDE Plasma · x86_64 (stable, with [limits](https://www.filecat.eu/releases/1.2.0/#known-limitations)) | [Signed DNF repository](#install-on-fedora) | [FileCat RPM](https://www.filecat.eu/releases/1.2.0/filecat-1.2.0-1.fc45.x86_64.rpm) with the [launch-guard RPM](https://www.filecat.eu/releases/1.2.0/filecat-launch-guard-1.2.0-1.fc45.x86_64.rpm) (install both with one `sudo dnf install`) |
| Fedora 44 KDE Plasma · x86_64 | [Signed DNF repository](#install-on-fedora) | Verified with FileCat's Fedora 45 RPMs on Btrfs with SELinux enforcing. |
| openSUSE Tumbleweed · x86_64 (verified on KDE Plasma Wayland and Btrfs) | [Signed zypper repository](#install-on-opensuse-tumbleweed) | [Tumbleweed install guide](https://www.filecat.eu/opensuse/) |
| openSUSE Leap 16.1 · x86_64 (KDE Plasma X11) | [Signed zypper repository](#install-on-opensuse-tumbleweed) | Verified with FileCat's Tumbleweed RPMs on Btrfs with SELinux enforcing. |
| Ubuntu 26.04 LTS · ARM64 (stable, with [limits](https://www.filecat.eu/releases/1.2.0/#known-limitations)) | [Signed APT repository](#install-from-the-signed-apt-repository) · [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat_1.2.0_arm64.deb) | [AppImage](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-aarch64.AppImage) · [Portable tar.gz](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-linux-arm64.tar.gz) (both need the [one-time guard step](#first-start-the-launch-guard)) |
| macOS 26+ · Apple silicon (preview) | [Application ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-osx-arm64.zip) | Ad-hoc signed, not notarized; needs the [one-time guard step](#first-start-the-launch-guard) |

FileCat is stable on Windows 11 x64 and supports Windows 10 version 1607 or later on x64 (verified on Windows 10 22H2). The tables list the supported Linux systems and packages for the desktop app and **filecat-tui**. Preview packages cover Windows 11 ARM64 and macOS 26 or later on Apple silicon. See the [code signing policy](#code-signing-policy) and the [release notes for platform limits](https://www.filecat.eu/releases/1.2.0/#known-limitations).

The [current FileCat release](https://www.filecat.eu/releases/1.2.0/) has release notes, package sizes and SHA-256 checksums. You can also browse [all FileCat releases](https://www.filecat.eu/releases/).

**Upgrading from 1.0.0:** download the current release from this page. FileCat 1.0.0 checks the former GitHub distribution for updates. From 1.1.0 onward the update check uses FileCat.eu.

### Install with WinGet on Windows 11 x64

Run this in Windows Terminal.

```powershell
winget install --id XPDDH26H8BFNTP --source msstore --exact
```

WinGet installs FileCat from the Microsoft Store listing. It may ask you to accept the Store terms on first use.

### Run FileCat as a portable file manager on Windows

The portable ZIP runs without an installer and includes its own .NET runtime.

1. Download the [Windows x64 portable ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-x64-portable.zip) or the
   [Windows 11 ARM64 preview ZIP](https://www.filecat.eu/releases/1.2.0/FileCat-1.2.0-win-arm64-portable.zip).
   [Verify the SHA-256](#check-your-download).
2. Extract the entire ZIP into a folder you can write to, such as a new folder under Documents.
3. Open `FileCat.exe` from the extracted folder as your regular user. FileCat stores settings, history
   and job journals in `Data/` beside the executable. Keep that folder when moving the portable copy.

### APT, Scoop and other channels

#### Install with Scoop on Windows x64

Add the FileCat.eu bucket once, then install the portable Windows x64 build.

```powershell
scoop bucket add filecat https://www.filecat.eu/scoop/bucket.git
scoop install filecat/filecat
```

Run `scoop update` to refresh the bucket and `scoop update filecat` to upgrade FileCat.

If you installed from the standalone manifest or an older bucket, back up `Data` from the directory
shown by `scoop prefix filecat`. Uninstall with `scoop uninstall filecat`, install from the FileCat.eu
bucket, then restore `Data` before launching FileCat. If you already have a bucket named `filecat`,
remove it with `scoop bucket rm filecat` before adding the new one.

#### Run the AppImage on Linux x86_64

On NixOS, follow the [NixOS instructions](#install-on-nixos) to configure FUSE and `nix-ld`.

Use the permanent download URL for the current desktop release. Before running it, compare the SHA-256
with the AppImage entry on the current [FileCat release page](https://www.filecat.eu/releases/).

```sh
curl -fL -o FileCat-x86_64.AppImage https://www.filecat.eu/download/latest/FileCat-x86_64.AppImage
sha256sum FileCat-x86_64.AppImage
```

On first use, set up the machine launch guard. Skip this step if a FileCat package or setup script
already provisioned it on this machine.

```sh
printf 'f /run/lock/filecat-launch-v1.admission 0644 root root -\nf /run/lock/filecat-launch-v1.active 0644 root root -\n' |
  sudo tee /etc/tmpfiles.d/filecat-launch-guard.conf >/dev/null
sudo systemd-tmpfiles --create /etc/tmpfiles.d/filecat-launch-guard.conf
```

Run the AppImage as your regular user. Download from the same URL for later releases.

```sh
chmod +x FileCat-x86_64.AppImage
./FileCat-x86_64.AppImage
```

#### Install on NixOS

The FileCat desktop app for NixOS 26.11 on x86_64 is available from the FileCat.eu flake.

**System flake.** Add `inputs.filecat.url = "tarball+https://www.filecat.eu/nix/filecat-flake.tar.gz";`
to your system flake. Include `inputs.filecat.nixosModules.default` in your NixOS modules list and
set `programs.filecat.enable = true;`. The module installs FileCat and sets up the shared launch guard.
Apply the configuration with `sudo nixos-rebuild switch --flake .`. For later releases, close FileCat,
run `nix flake update --refresh filecat`, then rebuild from the same directory.

**Nix profile.** Set up the [shared launch guard](#run-the-appimage-on-linux-x86_64) once if it has
not already been provisioned. Install and run FileCat as your regular user.

```sh
nix --extra-experimental-features 'nix-command flakes' profile install \
  'tarball+https://www.filecat.eu/nix/filecat-flake.tar.gz#filecat'
filecat
```

To update your profile, close FileCat and run
`nix --extra-experimental-features 'nix-command flakes' profile upgrade --refresh filecat`.

##### Run the original AppImage on NixOS

[Download and verify the AppImage and set up its launch guard](#run-the-appimage-on-linux-x86_64).
Then add these settings to your NixOS configuration, rebuild and sign in again.

```nix
programs.fuse.enable = true;
programs.nix-ld = {
  enable = true;
  libraries = with pkgs; [
    dbus fontconfig fuse3 glib gtk3 icu krb5 libGL libice libsecret libsm
    libx11 libxcursor libxi libxrandr lttng-ust_2_12 webkitgtk_4_1
  ];
};
```

Run the AppImage as your regular user.

```sh
chmod +x FileCat-x86_64.AppImage
FUSERMOUNT_PROG=/run/wrappers/bin/fusermount3 ./FileCat-x86_64.AppImage
```

Use the flake for PDF previews. Archive writing is unavailable from the mounted AppImage.
[FileCat for NixOS](https://www.filecat.eu/nix/)

#### Install from the signed APT repository

Choose the suite and architecture for your system. The repository provides both FileCat and filecat-tui.

| System | Suite | Architecture |
|---|---|---|
| Debian 13, MX Linux 25.4 AHS, LMDE 7 | `trixie` | `amd64` |
| Ubuntu 24.04 LTS, Linux Mint 22.x, Zorin OS 18.2 Core | `noble` | `amd64` |
| Ubuntu 26.04 LTS, Kubuntu 26.04.1 LTS, Linux Mint 27 Cinnamon, Pop!_OS 26.04 LTS | `resolute` | `amd64` |
| Ubuntu 26.04 LTS on ARM64 | `resolute` | `arm64` |

Both apps passed a clean install, a 1.1.1 → 1.2.0 upgrade and a local file copy on MX Linux 25.4 AHS and LMDE 7.
On MX AHS with systemd, the stock Liquorix kernel (7.3.9-2, Landlock ABI 11) and ext4, both apps created TAR archives
with the sandbox enabled. For TUI archive creation from SSH, run `systemd-run --user --pty --wait filecat-tui`.

Download the archive signing key and display its fingerprint. A new Ubuntu or Debian installation may lack `curl`,
so the first command installs it.

```sh
sudo apt install curl
curl -fSLO https://www.filecat.eu/apt/filecat-archive-keyring.gpg
gpg --show-keys --with-fingerprint filecat-archive-keyring.gpg
```

Verify that the fingerprint is `7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41` before trusting the key.

```sh
sudo install -Dm0644 filecat-archive-keyring.gpg /etc/apt/keyrings/filecat-archive-keyring.gpg
```

Replace `YOUR_SUITE` and `YOUR_ARCH` with the values from the table. If you have an older FileCat APT source
from GitHub Pages, replace that entry with the FileCat.eu source below.

```sh
sudo tee /etc/apt/sources.list.d/filecat.sources >/dev/null <<'EOF'
Types: deb
URIs: https://www.filecat.eu/apt/
Suites: YOUR_SUITE
Components: main
Architectures: YOUR_ARCH
Signed-By: /etc/apt/keyrings/filecat-archive-keyring.gpg
EOF
sudo apt update
sudo apt install filecat
```

Install the terminal UI with `sudo apt install filecat-tui`. To update, run `sudo apt update` and then
`sudo apt install --only-upgrade filecat` or `sudo apt install --only-upgrade filecat-tui` for the installed package.

After `sudo apt update`, software centers that read AppStream catalogs from third-party APT repositories
can find FileCat.

[FileCat APT repository](https://www.filecat.eu/apt/)

### Install on Arch Linux

Use the signed pacman repository on FileCat.eu for the desktop app on Arch Linux, CachyOS, EndeavourOS and Manjaro Stable x86_64.
On CachyOS 261123 with KDE Plasma Wayland and Btrfs, a clean install of 1.2.0 and an upgrade from 1.1.1 passed.
Both checks also passed on EndeavourOS Titan-Nova and Manjaro 27.1 Stable with KDE Plasma Wayland and ext4.
See the [Btrfs limits](https://www.filecat.eu/releases/1.2.0/#known-limitations).

On EndeavourOS, an older installation with the Plasma X11 session may need the distro's
[Plasma 6.8 migration](https://forum.endeavouros.com/t/kde-plasma-x11-session-removed-from-archrepos-plasma-moved-to-wayland-only/81977)
before the first system update.

Download the archive signing key and display its fingerprint.

```sh
curl -fSLO https://www.filecat.eu/apt/filecat-archive-keyring.gpg
gpg --show-keys --with-fingerprint filecat-archive-keyring.gpg
```

Verify that the fingerprint is `7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41` before trusting the key.

```sh
sudo pacman-key --add filecat-archive-keyring.gpg
sudo pacman-key --lsign-key 72007348715FBBAC82476A5A74DC017E83E60E41
```

Add the repository to `/etc/pacman.conf`.

```ini
[filecat]
SigLevel = Required TrustedOnly
Server = https://www.filecat.eu/arch/$arch
```

Install with `sudo pacman -Syu filecat-bin`. Later releases arrive through `sudo pacman -Syu`.
[Signed pacman guide](https://www.filecat.eu/arch/)

### Install on Fedora

FileCat's signed DNF repository serves both apps for Fedora 45 Workstation and KDE Plasma on x86_64.
On **Fedora 44 KDE Plasma**, the same Fedora 45 RPMs passed a clean install, an upgrade from locally signed 1.1.1
test RPMs and a local copy in both apps. The test used Fedora 44's own dependencies, stock Btrfs and SELinux enforcing.

Add the repository and install FileCat:

```sh
sudo curl -fsSL -o /etc/yum.repos.d/filecat.repo https://www.filecat.eu/fedora/filecat.repo
sudo dnf install filecat
```

DNF asks twice before it trusts FileCat's archive key, "FileCat APT Archive" (the key of FileCat's APT and pacman
repositories), once for the repository's metadata and once for its packages. Answer `y` only if it shows the
fingerprint `72007348715FBBAC82476A5A74DC017E83E60E41`. `sudo dnf install filecat-tui` adds the terminal UI. Both
packages bring `filecat-launch-guard`, which sets up the [launch guard](#first-start-the-launch-guard). Later releases
arrive through `sudo dnf upgrade`.

To remove FileCat, run `sudo dnf remove filecat filecat-tui`; to stop using the repository, run
`sudo rm /etc/yum.repos.d/filecat.repo`.

[FileCat DNF repository](https://www.filecat.eu/fedora/)

### Install on openSUSE Tumbleweed

Use the signed FileCat.eu Tumbleweed repository for both apps on Tumbleweed or **Leap 16.1** x86_64.
Keep your distro's own repositories for dependencies. Both apps passed a clean install, an upgrade from locally
signed 1.1.1 test RPMs and a local copy on Tumbleweed 20261222 (KDE Plasma Wayland) and Leap 16.1
(KDE Plasma X11), both with stock Btrfs and SELinux enforcing.

```sh
sudo zypper addrepo https://www.filecat.eu/opensuse/filecat.repo
sudo zypper refresh filecat-tumbleweed
```

When zypper asks you to trust the archive key, compare its fingerprint with
`7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41`. Then install the apps you want.

```sh
sudo zypper install --from filecat-tumbleweed filecat filecat-tui
```

Both RPMs install the shared launch guard automatically. To upgrade both apps, run
`sudo zypper update --repo filecat-tumbleweed filecat filecat-tui`.
On Btrfs, the desktop can create ZIP archives. Terminal archive creation requires a qualified filesystem and sandbox.
[Tumbleweed install guide](https://www.filecat.eu/opensuse/) · [Release limits](https://www.filecat.eu/releases/1.2.0/#known-limitations)

### Linux: choose where FileCat saves its state

If your home is mounted with ecryptfs, FileCat cannot save settings or workspaces on that mount. It says so in one notice, which names its state folder and explains this workaround and its privacy cost. You can start the installed desktop with an explicit, private state folder on a local ext4 volume that you own:

```sh
state=/path/on/your/ext4-volume/FileCat
install -d -m 700 -- "$state" "$state/tmp"
TMPDIR="$state/tmp" filecat --data "$state"
```

Replace the example path with your chosen location and use the same command on later launches; the normal menu entry still uses your default home. Close other FileCat sessions before switching. The new folder starts with new settings and does not copy the old state. Keep the old folder until you have saved and reopened the new workspace. A `--data` folder on the same ecryptfs mount will still be refused.

**Choose the volume's privacy deliberately.** A plain ext4 partition outside your encrypted home stores settings and workspace data without that home's encryption. If you need encryption at rest, use a separately encrypted local volume and verify its encryption yourself; FileCat does not establish that from the filesystem name. `TMPDIR` moves ordinary runtime temporary files to the chosen folder, but some .NET instance-lock files can still use `/tmp`. FileCat does not silently move your state to another volume.

### The terminal UI (filecat-tui)

filecat-tui brings FileCat's two-panel workspace, file operations and archives to a terminal or SSH session. See the [filecat-tui guide](https://www.filecat.eu/filecat-tui/).

#### Install with mise on Windows or Linux x64

With [mise](https://mise.jdx.dev/) installed, download the FileCat configuration into a new folder.
On Windows, run these commands.

```powershell
New-Item -ItemType Directory filecat-mise
Set-Location filecat-mise
Invoke-WebRequest https://www.filecat.eu/mise/filecat-tui/mise.toml -OutFile mise.toml
```

On Linux, create a folder and save the configuration with
`curl -fsSLo mise.toml https://www.filecat.eu/mise/filecat-tui/mise.toml`. Then review the configuration and run the
same installation commands on either platform.

```sh
mise trust
mise install
```

Before the first launch on Linux, follow the [launch guard setup](#first-start-the-launch-guard) if it has not
been installed already. `mise where http:filecat-tui` shows the folder containing `install-launch-guard.sh`.
Start the app with `mise exec -- filecat-tui`.

#### Install with mise on macOS (Apple silicon preview)

On macOS 26 or later with [mise](https://mise.jdx.dev/) installed, save and review the Apple-silicon configuration in a new folder.

```sh
mkdir filecat-mise
cd filecat-mise
curl -fsSLo mise.toml https://www.filecat.eu/mise/filecat-tui/macos/mise.toml
mise trust
mise install
```

Set up the [launch guard](#first-start-the-launch-guard) before the first interactive launch if it is absent.
`mise where http:filecat-tui` shows the folder with `install-launch-guard.sh`.
Start filecat-tui with `mise exec -- filecat-tui` and update it from the same folder with `mise upgrade`.
The macOS console build is ad-hoc signed and unnotarized.

Run `mise upgrade` from that folder when you want a newer release. Mise checks the archive against the published SHA-256.

| Your system | Download |
|---|---|
| Windows 11 or Windows 10 · x64 | [Installer (.exe)](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-win-x64-setup.exe) · [Console ZIP](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-win-x64.zip) |
| Windows 11 · ARM64 (preview) | [Installer (.exe)](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-win-arm64-setup.exe) · [Console ZIP](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-win-arm64.zip) |
| Ubuntu 24.04/26.04 LTS · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) · [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat-tui_1.2.0_amd64.deb) · [Server tar.gz](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-linux-x64.tar.gz) |
| Debian 13, Linux Mint 22.x and 27 Cinnamon, Kubuntu 26.04.1 LTS, Zorin OS 18.2 Core · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) · [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat-tui_1.2.0_amd64.deb) |
| Pop!_OS 26.04 LTS · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) (`resolute`) |
| MX Linux 25.4 AHS and LMDE 7 · amd64 | [Signed APT repository](#install-from-the-signed-apt-repository) (`trixie`) |
| EndeavourOS Titan-Nova and Manjaro 27.1 Stable · x86_64 | [Portable tar.gz](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-linux-x64.tar.gz). Uses the guard from `filecat-bin` or the [one-time guard step](#first-start-the-launch-guard). |
| Kali Rolling 2026.4 · amd64 (verified on ext4) | [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat-tui_1.2.0_amd64.deb) |
| Fedora 45 and Fedora 44 KDE Plasma · x86_64 | [Signed DNF repository](#install-on-fedora) · [RPM](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-1.fc45.x86_64.rpm) with the [launch-guard RPM](https://www.filecat.eu/releases/1.2.0/filecat-launch-guard-1.2.0-1.fc45.x86_64.rpm) |
| openSUSE Tumbleweed and Leap 16.1 · x86_64 | [Signed zypper repository](#install-on-opensuse-tumbleweed) |
| Ubuntu 26.04 LTS · ARM64 | [Signed APT repository](#install-from-the-signed-apt-repository) · [Debian package (.deb)](https://www.filecat.eu/releases/1.2.0/filecat-tui_1.2.0_arm64.deb) · [Server tar.gz](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-linux-arm64.tar.gz) |
| Ubuntu 26.04 · amd64 (preview) | [Signed strict Snap and installation instructions](https://www.filecat.eu/snap/) |
| macOS 26+ · Apple silicon (preview) | [Console tar.gz](https://www.filecat.eu/releases/1.2.0/filecat-tui-1.2.0-osx-arm64.tar.gz) |

Each archive has a README with its first steps. filecat-tui refuses to start as administrator or root, apart from its read-only elevated session, which starts only through `filecat-tui-admin`: on Windows from Setup's **FileCat Terminal (administrator, read-only)** shortcut (the ZIPs have none), and on Linux and macOS with `sudo filecat-tui-admin` for the `.deb`, `sudo /opt/filecat-tui/filecat-tui-admin` for the RPM, or `sudo ./filecat-tui-admin` in an unpacked tarball or archive.

**Windows Setup:** filecat-tui's Setup installs it for all users in its own folder, `FileCat Terminal` under Program Files, and needs administrator approval. It has its own uninstall entry and two Start Menu shortcuts: **FileCat Terminal**, and **FileCat Terminal (administrator, read-only)** for the read-only elevated session. Its option **Add filecat-tui to PATH for new terminals**, on by default, makes `filecat-tui` a command in the terminals you open afterwards; the Start Menu starts it either way. Setup leaves PATH as it is when a `filecat-tui` command is already found there, such as a ZIP copy's, so to move from the ZIP to Setup, take the ZIP's folder off PATH and delete it before you run Setup. The x64 Setup accepts Windows 11 and Windows 10 version 1607 or later; the ARM64 Setup needs Windows 11.

**Debian packages:** the filecat-tui `.deb` conflicts with FileCat desktop packages older than 1.2.0, which apt would offer to remove. Install or upgrade the desktop package first, or both with one `apt install`.

The Snap preview uses its own settings and takes the shared FileCat launch lock exclusively. Close
other FileCat windows and terminals before starting it. Download and verify each Snap update from
FileCat.eu. The preview supports local file operations and excludes archive creation and live-device scans.

### Check your download

Check each download's SHA-256 before you install it. The release page lists every file's SHA-256. Its Windows, Linux and macOS asset manifests also show each package's name, size, SHA-256 and source commit. Use `Get-FileHash FILE` on Windows, `sha256sum FILE` on Linux, or `shasum -a 256 FILE` on macOS.

### First start: the launch guard

FileCat and filecat-tui share a machine-wide launch guard: two root-owned lock files that let FileCat's processes tell each other apart and keep an older FileCat from working on the same files. FileCat opens them and never writes to them.

- **Windows:** nothing to do. A new FileCat does refuse to start while an older one runs ("Close other FileCat windows that may be older versions…"): close the older FileCat first. Setup closes FileCat itself before it upgrades; a portable copy beside an older one meets this refusal.
- **Debian packages (.deb) and Fedora or Tumbleweed RPMs:** the packages provision the guard, the RPMs through `filecat-launch-guard`.
- **Linux tar.gz:** once per machine, in the unpacked folder:

  ```sh
  sudo ./install-launch-guard.sh
  ```

  It installs `/etc/tmpfiles.d/filecat-launch-guard.conf`, so the guard is there after every reboot. `sudo ./install-launch-guard.sh --remove` removes it again.
- **Linux AppImage:** follow the [one-time setup in the AppImage instructions](#run-the-appimage-on-linux-x86_64).
- **macOS:** once per Mac, in Terminal, in the folder that contains FileCat.app:

  ```sh
  sudo ./FileCat.app/Contents/Resources/install-launch-guard.sh
  ```

  It creates two empty root-owned files in `/Library/Application Support/FileCat/launch-v1`. filecat-tui's archive ships the same script; one run covers both. Without it FileCat says: "run FileCat's install-launch-guard.sh with sudo first".

Without the guard, FileCat refuses to start, before it writes anything, and says why, with the step to take: started from a menu or the Finder, the desktop app shows it in a window; started from a terminal, FileCat and filecat-tui write it to standard error.

### Which package fits your workflow?

- **Windows installer:** installs for all users, under Program Files by default, after administrator approval. It includes the administrator-helper route for supported operations. The x64 installer accepts Windows 10 version 1607 or later, Windows Server 2016 or later and Windows 11, including Windows 11 on ARM64, which runs it emulated. The ARM64 installer needs Windows 11. Run over an earlier version, it replaces the program files and keeps your settings ([upgrading](SERVICING.md#how-users-upgrade)).
- **Windows portable ZIP:** the [portable setup instructions](#run-filecat-as-a-portable-file-manager-on-windows) show how to run it and keep its settings. It has no administrator helper. Before you open administrator windows from it, read where to keep it in the [security policy](../SECURITY.md#administrator-windows-from-portable-copies). For disk recovery, put FileCat and its state on another disk, or use `--data` on another disk as described in the [README](../README.md#try-a-local-build).
- **Windows framework-dependent ZIP:** needs the .NET 10 Runtime for its architecture and receives .NET security fixes through that runtime. It has no administrator helper. The .NET SDK is required only when [building from source](../README.md#try-a-local-build).
- **Linux:** the `.deb` packages and the `filecat` RPM install FileCat for all users in `/opt/filecat`, with a `filecat` command and a menu entry, and provision the launch guard, the RPM through `filecat-launch-guard`. The AppImage and the tar.gz run from wherever you put them, after the [guard step](#first-start-the-launch-guard); the tar.gz's `install-desktop-entry.sh` adds a menu entry for you, and `./install-desktop-entry.sh --remove` takes it away.
- **macOS application ZIP:** the app is ad-hoc signed and not notarized. On first start, use **Open Anyway** in System Settings → Privacy & Security and confirm. To preserve signing metadata when extracting in Terminal, run `ditto -x -k FILECAT_ZIP DESTINATION_DIR` with the ZIP filename you downloaded.

**Archive writing:** the new worker routes cover Windows x64/NTFS, Linux x64/ext4 and macOS ARM64/APFS. Windows ARM64 has no qualified new archive-writing route. On Btrfs, the default on Fedora, Tumbleweed and Leap, and on Linux ARM64, FileCat's Pack offers ZIP only and says why the other formats are missing, and filecat-tui cannot pack there. The framework-dependent Windows ZIPs cannot run the new worker. A portable x64 copy in a folder you own gives the worker read access to its program files on first use, never to its `Data` folder. A mounted AppImage cannot run the worker; use the `.deb` or extract it onto ext4. On macOS, FileCat samples the worker's memory and stops it above its budget; a fast allocation can exceed that budget between samples, so it is not a hard ceiling. On Linux, archive writing needs the systemd user session's delegation of CPU, memory and processes and a kernel with Landlock ABI 8 or later, such as Linux 7.0. Ubuntu 24.04's original 6.8 kernel and the default kernels of Debian 13 and NixOS 26.11 are older: on Ubuntu 24.04 and Linux Mint 22, install the 7.0 HWE kernel; on NixOS, set `boot.kernelPackages = pkgs.linuxPackages_latest;`. Ubuntu 22.04's kernel and session cannot run the confined writer. See [what works where](CAPABILITIES.md#known-gaps-in-v1-planned-later) for target restrictions.

See [what works where](CAPABILITIES.md) for platform and location limits. The release page also contains the package manifests, software bills of materials (SBOMs), the Linux AppImage runtime's source bundle and FileCat's packed sources. The [README](../README.md) introduces FileCat and its source-build route.

## Removing FileCat

- **Windows installer:** Settings → Apps → Installed apps → FileCat → Uninstall. It removes the files it installed, its shortcuts and its uninstall entry, then the program folder once it is empty, so other files in a folder you chose stay. It keeps, on purpose:
  - your settings, history and journals in `%APPDATA%\FileCat` and `%LOCALAPPDATA%\FileCat`;
  - `HKLM\SOFTWARE\FileCat.AdministratorTransfers`, the appearance and workspace you chose to remember for administrator windows, if any;
  - `HKLM\SOFTWARE\FileCat\PrivilegedHost\UsedPlans`, the administrator helper's record of the plans it has run (random plan identifiers and their times). A plan runs at most once, and the helper drops entries older than two days; removing the record at uninstall would let a just-used plan run again after a reinstall;
  - the per-user AppContainer profile `FileCat.ArchiveWriter.v1`, made for the archive-writing worker the first time it ran for you, which an administrator's uninstall cannot reach for every user.

  Delete them yourself if you want them gone.
- **Windows ZIPs:** delete the folder. A portable copy keeps its state in `Data/` inside it; a framework-dependent copy keeps it in `%APPDATA%\FileCat` and `%LOCALAPPDATA%\FileCat`, as an installed one does. The AppContainer profile can stay, as above.
- **Debian, Ubuntu and Linux Mint:** `sudo apt remove filecat` removes the `.deb`, its AppArmor profile and its guard rule. For the tarball, run `./install-desktop-entry.sh --remove` if you added its menu entry and `sudo ./install-launch-guard.sh --remove` for its guard rule, then delete the folder. For the AppImage, delete the file; `sudo rm /etc/tmpfiles.d/filecat-launch-guard.conf` removes the guard rule you set up for it. Keep that rule while another FileCat or filecat-tui tarball or AppImage on this computer still uses it. The lock files in `/run/lock` go at the next restart. Your settings stay in your home folder (by default `~/.config/FileCat` and `~/.local/share/FileCat`).
- **Fedora 44 and 45:** `sudo dnf remove filecat` removes the program, and `sudo dnf remove filecat-tui` the terminal UI. Once neither is installed, `sudo dnf remove filecat-launch-guard` removes the guard's rule if DNF did not remove it with them; the guard's lock files go at the next reboot. To stop using FileCat's repository, `sudo rm /etc/yum.repos.d/filecat.repo`.
- **openSUSE Tumbleweed and Leap:** `sudo zypper remove filecat filecat-tui filecat-launch-guard` removes both apps and the guard's rule. To stop using the repository, run `sudo zypper removerepo filecat-tumbleweed`.
- **macOS:** move FileCat.app to the Trash. Your settings stay in your account. Once FileCat and filecat-tui are both gone, `sudo ./FileCat.app/Contents/Resources/install-launch-guard.sh --remove` (run before you delete the app) removes the guard.
- **filecat-tui:** close it first. For its Windows Setup, choose Settings → Apps → Installed apps → FileCat Terminal → Uninstall: it removes the files it installed, its shortcuts, its uninstall entry and the `filecat-tui` entry it added to PATH, and your settings stay. `sudo apt remove filecat-tui` removes the `.deb` and `sudo dnf remove filecat-tui` the RPM; otherwise delete its folder.

## Code signing policy

**The Windows packages are signed.** The four Setups, FileCat's and filecat-tui's for x64 and ARM64, and their uninstallers carry an Authenticode signature, and so does every program and library inside the Windows Setups and ZIPs, filecat-tui's included. Files that their vendors signed, such as Microsoft's, keep the vendor's signature. Every other one, FileCat's own included, is signed with FileCat's code-signing certificate: an individual-validated certificate from SSL.com, held in SSL.com's eSigner service. Windows shows the certificate's subject as the verified publisher. Each signature uses SHA-256 and carries an RFC 3161 timestamp, so it stays valid after the certificate expires. A ZIP file itself is not signed; the files inside it are. Check a file with `Get-AuthenticodeSignature FILE` in PowerShell (status `Valid`) or in its Properties → Digital Signatures. The previews, up to 1.0.0-preview.11, were unsigned.

**How signing runs.** Signing runs in FileCat's private continuous integration for a release-candidate tag. The signing job exists only on protected `main` and protected `v*` tags, starts only by hand, and only for a listed maintainer; the eSigner credentials are protected, masked variables that reach only the signing steps. The job checks the unsigned files against the build job's manifest, signs one canary file and checks it against the pinned certificate before it signs the rest, verifies every signature against Windows' roots with revocation, and keeps the signed packages in a private draft. Nothing is published until the maintainer approves it. A stable release publishes the qualified candidate's signed packages unchanged: its tag builds and signs nothing.

**Other platforms.** The macOS app and filecat-tui's macOS archive are ad-hoc signed and not notarized: their signatures show that the files are intact but name no publisher. The Linux `.deb` packages, RPMs, AppImages and tarballs on the release page carry no signature of their own; check them against their published SHA-256 hashes. FileCat's DNF repository holds the same three RPMs with a signature added by FileCat's archive key, the key of its APT and pacman repositories (fingerprint `7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41`), so those files have other SHA-256 hashes than the release page's; DNF checks their signatures and the signature of the repository's metadata.

SignPath Foundation declined FileCat's application on 2026-10-31 because the project did not yet have enough independent public visibility; the maintainer then chose the SSL.com route above.

The maintainer owns source changes and release approval. See FileCat's [privacy policy](PRIVACY.md) and [security reporting policy](../SECURITY.md).
