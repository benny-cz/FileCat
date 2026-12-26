# FileCat 1.1.0

FileCat 1.1.0 is the second stable release of FileCat, a keyboard-first, multi-panel file manager in the tradition of Altap Salamander, Total Commander and FAR Manager. It adds **filecat-tui**, FileCat for terminals; reading and writing of Microsoft cabinet (CAB) files; installation on Windows 10; and a reworked Disk usage.

**Windows 11 x64 is the stable tier**, and Windows 10 version 1607 or later is supported on x64. Windows 11 ARM64, Debian 13, Ubuntu 24.04/26.04 LTS and Linux Mint 22.x on amd64, and macOS 26 or later on Apple silicon ship as **previews**. Their packages come from the same source and also call themselves 1.1.0; the [preview limits](#known-limitations) below apply to them.

**FileCat's home is now [www.filecat.eu](https://www.filecat.eu/).** FileCat's GitHub repository can no longer be reached, so 1.1.0 has no GitHub release, attestation or issue tracker. FileCat 1.0.0 cannot tell you that 1.1.0 exists: see [upgrading from 1.0.0](#installing-upgrading-and-removing).

These notes compare 1.1.0 with 1.0.0. Tag `v1.1.0` points at `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`, the source of release candidate `v1.1.0-rc.1`. This release publishes that candidate's packages unchanged, and its packed sources are that commit's.

## Downloads

Every file is on the [release page](https://www.filecat.eu/releases/1.1.0/) with its size and SHA-256, and downloads from `https://www.filecat.eu/releases/1.1.0/` followed by its name. The [download page](https://www.filecat.eu/download/) helps you choose, and [all releases](https://www.filecat.eu/releases/) are listed on the website.

| Your system | Tier | Packages |
|---|---|---|
| Windows 11 x64 (build 22000 or later; versions Microsoft still services) | **Stable** | `FileCat-1.1.0-win-x64-setup.exe` (installer, recommended) · `FileCat-1.1.0-win-x64-portable.zip` · `FileCat-1.1.0-win-x64-fdd.zip` |
| Windows 10 x64, version 1607 or later | Supported | The same three x64 packages |
| Windows 11 ARM64 | Preview | `FileCat-1.1.0-win-arm64-setup.exe` · `FileCat-1.1.0-win-arm64-portable.zip` · `FileCat-1.1.0-win-arm64-fdd.zip` |
| Debian 13, Ubuntu 24.04 or 26.04 LTS, or Linux Mint 22.x; amd64 | Preview | `filecat_1.1.0_amd64.deb` · `FileCat-1.1.0-x86_64.AppImage` · `FileCat-1.1.0-linux-x64.tar.gz` |
| macOS 26 or later on Apple silicon | Preview | `FileCat-1.1.0-osx-arm64.zip` (ad-hoc signed, not notarized) |

The terminal UI, **filecat-tui**, has packages of its own:

| Your system | Packages |
|---|---|
| Windows 11 or Windows 10, x64 | `filecat-tui-1.1.0-win-x64.zip` |
| Windows 11 ARM64 (preview) | `filecat-tui-1.1.0-win-arm64.zip` |
| Debian, Ubuntu or Linux Mint, amd64 (preview) | `filecat-tui_1.1.0_amd64.deb` · `filecat-tui-1.1.0-linux-x64.tar.gz` |
| macOS 26 or later on Apple silicon (preview) | `filecat-tui-1.1.0-osx-arm64.tar.gz` (ad-hoc signed, not notarized) |

- **Windows installer:** installs for all users, under Program Files by default, and needs administrator approval. Only the installed build has the administrator helper. It retries one displayed plan after an access-denied failure and, on x64, serves **Inspect with authorization…** in the permissions inspector.
- **Windows versions:** the x64 installer accepts Windows 11, Windows 10 version 1607 or later, and Windows Server 2016 or later with Desktop Experience, which it does not check; the 1.0.0 installer refused Windows 10 and Windows Server 2019 and 2022. 1.1.0 was qualified on Windows 10 22H2; of the Windows Server versions, only 2016 has been tried. The ARM64 installer needs Windows 11. The x64 package also runs on Windows 11 ARM64, emulated, and About says so.
- **Windows portable ZIP:** self-contained; keeps settings, history and other state in `Data\` beside the app. No administrator helper.
- **Windows framework-dependent ZIP:** needs the matching .NET 10 runtime and gets .NET fixes from that installed runtime. No administrator helper, and it cannot run the confined archive-writing worker.
- **Linux:** the `.deb` installs to `/opt/filecat` with a `filecat` command and a menu entry, and sets up FileCat's launch guard. The AppImage and the tarball run from wherever you put them, after a [one-time step](#installing-upgrading-and-removing) as root; the tarball's `install-desktop-entry.sh` adds a menu entry for your account. Other distributions and desktops are not claimed.
- **macOS:** FileCat.app, which needs the same one-time step.
- **filecat-tui:** self-contained. Each archive has a README with its first steps; the `.deb` installs the `filecat-tui` command and its manual page. filecat-tui refuses to start as administrator or root.

The release also holds one manifest per platform (`FileCat-1.1.0-windows-assets.json`, `FileCat-1.1.0-linux-assets.json`, `FileCat-1.1.0-macos-assets.json`), an SPDX SBOM for each package payload (`sbom-1.1.0-*.spdx.json`), `FileCat-1.1.0-linux-x64-appimage-runtime-source.tar.gz` (the AppImage runtime's corresponding source, with a script that rebuilds the runtime and relinks it against a changed libfuse), `SHA256SUMS`, and FileCat's packed sources, `FileCat-1.1.0-source.tar.gz` and `FileCat-1.1.0-source.zip`. That makes 37 files: 34 verified candidate files, two source archives and `SHA256SUMS`.

## Verifying downloads

- **Hashes.** The release page shows each file's SHA-256, and `SHA256SUMS` lists them all. Each platform manifest lists the name, size in bytes and SHA-256 of every other file for its platform, the source commit, and the candidate tag that built those bytes. Compute yours with `Get-FileHash -Algorithm SHA256 FILE` (PowerShell), `sha256sum FILE` (Linux) or `shasum -a 256 FILE` (macOS), and compare.
- **Manifest SHA-256:** windows `d0b308cecb1567e6c89119123f2727a3fc4e1db42a77be77b7250d613a92e5ed`, linux `963a8e16653166a91600d7b0be5a56018bd8dfc5b1ba094a8664048bd5dffd8d`, macos `7cb5451286a424aefc6c74cc7e5a886864efbdc81f0658b8e07cc5a028341a61`. The manifests were written when the packages were built: their `CandidateRef` names `v1.1.0-rc.1`, and their `CandidateQualified` and `SigningVerified` fields always read `false`, because a manifest pins bytes and records no decision.
- **No attestation.** FileCat 1.0.0's GitHub release carried GitHub's attestation; 1.1.0 is not on GitHub and has none. The hashes come from the same website as the files, so they show that a download arrived intact, not who made it. On Windows, the Authenticode signatures below show who signed the files.
- **Windows signatures.** Both Setups, their uninstallers, and every program and library in the Windows packages, filecat-tui's console ZIPs included, carry an Authenticode signature. Files their vendors signed, such as Microsoft's, keep the vendor's signature. Every other one, FileCat's own included, is signed with FileCat's code-signing certificate, an individual-validated certificate from SSL.com held in SSL.com's eSigner service, with an RFC 3161 timestamp; Windows shows the certificate's subject as the verified publisher. Check a file with `Get-AuthenticodeSignature FILE` (status `Valid`) or in Properties → Digital Signatures. A ZIP file itself carries no signature; the files inside it do.
- **macOS.** The app and filecat-tui are ad-hoc signed and not notarized: their signatures show that the files are intact but name no publisher. `codesign --verify --deep --strict FileCat.app` checks the bundle.
- **Linux.** The `.deb` packages, the AppImage and the tarballs carry no signature of their own; check them by hash. Inside the runtime-source bundle, `sha256sum -c --strict SHA256SUMS` checks its sources.
- **SBOMs** list each payload's files, reviewed dependencies, runtime pack and source commit. They describe composition; they are not signatures.
- **Candidate record:** tagged run `3182880964` passed all 23 automatic jobs. Its final private-upload recheck timed out after the signed draft was uploaded; a separate check verified all 34 draft files by ID, size, SHA-256 and download. The owner passed the installed check on a physical Windows 11 Pro 26H2 x64 PC with Smart App Control On, using a browser-downloaded Setup.

## Installing, upgrading and removing

**Installing**
- **Windows installer:** run it and approve Windows' prompt. A desktop shortcut is optional.
- **Windows ZIPs:** extract and run; nothing is installed. To write archives, run a portable copy from a folder you own: on first use it gives the archive worker read access to its program files, never to `Data\`. For deleted-file recovery, keep FileCat and its state on another disk, or start it with `--data` pointing to another disk. If you also open administrator windows from a ZIP copy, read [Known limitations](#known-limitations) first; an installed FileCat in its default Program Files folder avoids that risk.
- **Debian, Ubuntu and Linux Mint:** `sudo apt install ./filecat_1.1.0_amd64.deb`. The package sets up the launch guard, for which it now depends on `systemd` or `systemd-standalone-tmpfiles`. It recommends WebKitGTK (`libwebkit2gtk-4.1-0`) for the page view, `libsecret-1-0` for saved passwords, `xdg-utils`, and `libglib2.0-0` and `shared-mime-info` for **Open with…**. Where the system restricts unprivileged user namespaces, as Ubuntu 24.04 and later do, it also installs an AppArmor profile (`/etc/apparmor.d/filecat`) so that the page view's WebKit sandbox can run. To change archives with the AppImage, extract it onto an ext4 drive, or use the `.deb`.
- **macOS:** extract with `ditto -x -k FileCat-1.1.0-osx-arm64.zip DESTINATION`; a plain `unzip` lost the bundle's signing metadata in a preview check. Do the launch-guard step below. If macOS blocks the first start, choose **Open Anyway** in System Settings → Privacy & Security, then confirm.
- **filecat-tui:** on Windows, extract the ZIP and run `filecat-tui.exe` in Windows Terminal or another console with virtual-terminal support. On Linux, `sudo apt install ./filecat-tui_1.1.0_amd64.deb`, or unpack the tarball and do the launch-guard step. On macOS, unpack the archive and do the launch-guard step; if macOS refuses to run filecat-tui, allow it once in System Settings → Privacy & Security. F1 lists every key; F10 quits. The filecat-tui `.deb` conflicts with the 1.0.0 desktop package, which apt would offer to remove: install `filecat_1.1.0_amd64.deb` first, or both with one `apt install`.

**First start: the launch guard**

FileCat and filecat-tui share a machine-wide launch guard: two root-owned lock files that let FileCat's processes recognize each other and keep an older FileCat from working on the same files. FileCat opens them and never writes to them. Windows needs nothing, and the `.deb` packages create the guard themselves. Otherwise, do this once per machine:

- **Linux tarball** (the desktop app's or filecat-tui's), in the unpacked folder: `sudo ./install-launch-guard.sh`. It installs `/etc/tmpfiles.d/filecat-launch-guard.conf`, so the guard is there after every reboot.
- **Linux AppImage:** the same rule by hand:

  ```sh
  printf 'f /run/lock/filecat-launch-v1.admission 0644 root root -\nf /run/lock/filecat-launch-v1.active 0644 root root -\n' |
    sudo tee /etc/tmpfiles.d/filecat-launch-guard.conf >/dev/null
  sudo systemd-tmpfiles --create /etc/tmpfiles.d/filecat-launch-guard.conf
  ```

- **macOS:** in Terminal, in the folder that contains FileCat.app, run `sudo ./FileCat.app/Contents/Resources/install-launch-guard.sh`. It creates two empty root-owned files in `/Library/Application Support/FileCat/launch-v1`. filecat-tui's archive ships the same script as `install-launch-guard.sh`; one run covers both.

If a `.deb`, a tarball or filecat-tui already set up the guard on this machine, no step is needed. Without the guard, FileCat refuses to start, before it writes anything. On Linux and macOS it gives the reason, with the step to take, only on standard error, so start it from a terminal to read it.

**Upgrading from 1.0.0**
- **Download 1.1.0 from the website.** FileCat 1.0.0's update check asks GitHub, which no longer answers, so 1.0.0 never offers 1.1.0: its automatic check stays silent, and **Help → Check for updates** says "No stable release has been published yet." From 1.1.0 on, the check asks www.filecat.eu.
- **Close FileCat 1.0.0 first.** 1.1.0 refuses to start while an older FileCat runs, on every system, and writes nothing then. On Windows a message box says "FileCat did not start, and wrote nothing: …" and asks you to close other FileCat windows that may be older versions.
- **Installer:** run the 1.1.0 Setup over 1.0.0. It closes FileCat first if it is running, replaces the program files and keeps your settings, workspaces and journals.
- **Portable ZIP:** replace everything except `Data\`. A portable 1.1.0 copy started while an older copy runs meets the refusal above. **Framework-dependent ZIP:** replace the folder.
- **`.deb`:** `sudo apt install ./filecat_1.1.0_amd64.deb` over the installed version. FileCat's APT repository does not carry 1.1.0; if you added it, remove it so that `apt update` stops failing: `sudo rm /etc/apt/sources.list.d/filecat.sources /etc/apt/keyrings/filecat-archive-keyring.gpg`.
- **Scoop:** the FileCat bucket does not carry 1.1.0; use the portable ZIP. To keep your settings, copy the `Data` folder from Scoop's FileCat folder (`scoop prefix filecat` shows it; Scoop keeps `Data` under `persist\filecat`) into the new portable folder, then `scoop uninstall filecat`.
- **AppImage, tarball, macOS app:** replace them, then do the launch-guard step.
- **Going back to an older build:** first finish or review open edits (File → Edit sessions) and interrupted operations. An older build opens state written by a newer one read-only and says so. An older FileCat does not open cabinets: it shows a restored cabinet tab as unreadable, keeps the files of an interrupted cabinet job for review and the working files of an unfinished cabinet edit, and changes none of them. It shows a saved Terminal theme as System.

**Removing**
- **Windows installer:** Settings → Apps → Installed apps → FileCat → Uninstall. It first closes FileCat if it runs from that folder. If FileCat asks about running operations or unsaved changes, answer it there and choose **Check again**, or choose **End FileCat**. It then removes the files it installed, its shortcuts and its uninstall entry, and last the program folder once it is empty, so other files in a folder you chose stay. It keeps, on purpose:
  - your settings, history and journals in `%APPDATA%\FileCat` and `%LOCALAPPDATA%\FileCat`;
  - `HKLM\SOFTWARE\FileCat.AdministratorTransfers`, the administrator window's remembered settings, if you saved any;
  - `HKLM\SOFTWARE\FileCat\PrivilegedHost\UsedPlans`, the helper's record of plans it has run. A plan runs at most once; entries expire after two days and the record prunes itself. Removing it at uninstall would let a just-used plan run again after a reinstall;
  - the per-user AppContainer profile `FileCat.ArchiveWriter.v1`, made for the archive worker the first time it ran for you. An administrator's uninstall cannot reach every user's profile.

  Delete them yourself if you want them gone.
- **Windows ZIPs**, filecat-tui's included: delete the folder. A portable copy keeps its state in `Data\` inside it; a framework-dependent copy keeps it in `%APPDATA%\FileCat` and `%LOCALAPPDATA%\FileCat`, as the installer does, and filecat-tui keeps its state with the desktop app's. The AppContainer profile can stay, as above.
- **Debian, Ubuntu and Linux Mint:** `sudo apt remove filecat` removes the program and its AppArmor profile, and `sudo apt remove filecat-tui` the terminal UI. For the AppImage or a tarball, delete the files; if you ran the desktop tarball's `install-desktop-entry.sh`, also delete `~/.local/share/applications/filecat.desktop`. A tarball's `sudo ./install-launch-guard.sh --remove`, or `sudo rm /etc/tmpfiles.d/filecat-launch-guard.conf` for the rule you made by hand, removes the guard's rule; its lock files go at the next reboot. Your settings stay in `~/.config/FileCat` and `~/.local/share/FileCat`.
- **macOS:** move FileCat.app to the Trash, and delete filecat-tui's folder. Your settings stay in your account. To remove the guard as well, run `sudo ./FileCat.app/Contents/Resources/install-launch-guard.sh --remove` (or filecat-tui's `sudo ./install-launch-guard.sh --remove`) while no FileCat runs, before you delete the last of them.

## What's new since 1.0.0

**Packages and startup**
- **filecat-tui**, FileCat for terminals, ships with packages for every system (see below).
- The x64 installer installs on Windows 10 version 1607 or later (see **Windows 10** below).
- FileCat and filecat-tui share a machine-wide launch guard. Windows and the `.deb` packages need nothing; the AppImage, the tarballs and the macOS app need a one-time step as root (see [Installing](#installing-upgrading-and-removing)). A new FileCat refuses to start while an older FileCat runs, and writes nothing then.
- The update check asks www.filecat.eu instead of GitHub (see [Privacy and the update check](#privacy-and-the-update-check)).
- The `.deb` and the AppImage carry AppStream metadata, which software centers read to describe FileCat; the package description and the menu entry's comment read "Multi-panel file manager with built-in viewers and recovery". The Windows installer's publisher and support links and the Linux packages' metadata point at www.filecat.eu.
- On its first start, with no saved window position, FileCat fits its window to the screen, title bar and borders included, and centers it. Before, on a 1366 × 768 laptop the title bar was above the screen and the function key bar behind the taskbar.

**filecat-tui: FileCat in a terminal (new)**
- A two-panel FileCat for the Windows console and for Linux and macOS terminals, also over SSH and inside tmux, without a graphical session. Copies, moves, renames and deletions are reviewed before they run, and each becomes a job in Operations (F12) with a journal, and Undo (Ctrl+Z) where supported. It shares settings, workspaces and journals with the desktop app. F1 or ? opens a searchable Help; on Linux and macOS, a manual page describes the options.
- **Panels:** tabs, history, sorting, marks with their total size, a filter, type-ahead jump, free space, full, long and brief listings (Alt+T), hidden items (Alt+.), a bookmark hotlist and ~ for the home folder (as in the desktop app). The mouse focuses, marks and scrolls, and its Back and Forward buttons move as Alt+Left and Alt+Right do where the terminal reports them (Windows Terminal does not); it never approves a review. Below 60 × 18 characters, down to 40 × 12, one panel browses and the viewer reads; reviews wait for a larger window.
- **Files:** copy (F5), move (F6, also across mounts), rename (F2), duplicate, new folder (F7), new file, Trash (F8), permanent deletion (Shift+F8, confirmed by typing `delete`) and FileCat's own file clipboard. Find, compare directories, one-way Synchronize (Update or Mirror; a permanent Mirror is confirmed by typing `delete`), checksums and checksum-manifest checks (SHA-384 included), Bulk Rename and working sets.
- **Viewing:** F3 shows text or hex with less's keys (`/` and `?` search, `:` go to, wrapping, line numbers, follow) and file facts for programs (PE, ELF, Mach-O), APKs, media, images and HTML. F4 hands a file to `$VISUAL` or `$EDITOR`. Ctrl+O opens your shell in the folder; on Linux and macOS the panel then follows the folder you leave the shell in. Text and hex file comparison, and reviewed hex patches of local files.
- **Archives:** browse, view, extract and search inside; pack, add, move in, rename, remove and edit members, and create folders, through the same confined archive worker as the desktop app. An archive that needs a password asks for it.
- **Servers:** SFTP, FTPS and FTP, with answers you type for trust: `trust` for a new host key or certificate, `CHANGE` for a changed one, `PLAIN` for unencrypted FTP. SSH agent sign-in (`sftp+agent://user@host/path`), transfers between local and server panels, moves on one server, and server edits. A server's question that arrives in the background waits instead of taking the screen.
- **Actions menu:** C opens the Actions menu, which lists actions with their keys; typing filters it fuzzily. Panel headings say where the cursor is ("12/1,006 items"), as do Disk usage and Find results when a list is longer than the screen. Operations shows byte counts as sizes and estimates the time left in hours and minutes. `FILECAT_ICONS=nerd` puts a Nerd Font icon before each name in the panels, and the theme picker lists your own themes first.
- **More tools:** Disk usage in the manner of ncdu (ordered by name, size, files or time, files grouped by extension, type or age), with up to four kept analyses and report export; Properties and permissions (Windows access rules: inspect, grant and remove one rule; Linux mode and access-list changes; macOS permissions shown read-only); on Windows, the Registry with reviewed edits under HKEY_CURRENT_USER, and phones and cameras (MTP); deleted-file recovery from disk images (NTFS, FAT, exFAT).
- **Looks and keys:** the default ANSI theme uses your terminal's own colors, and the desktop's themes are there too; user themes in `terminal-theme.json`, `LS_COLORS`, `NO_COLOR`, ASCII glyphs and `--charset`. Optional vi keys (`"navigation": "vi"` in `terminal-keys.json`), key overrides in the same file, and key capture (F1, then K), which shows what each key delivers through SSH and tmux. Copy path, name or hash to the system clipboard, over SSH through OSC 52 when you set `FILECAT_OSC52=1`. `--choosedir FILE` lets a shell function change to FileCat's last folder. The cursor rests on the focused row, where screen readers and magnifiers follow it; right-to-left names, emoji and wide characters keep the columns aligned.
- **Safety:** a held or repeated key never approves a review; destructive confirmations take a typed word; names and messages are shown escaped, and reviews keep the end of a long name that tells it apart.

**Cabinets (CAB)**
- FileCat opens Microsoft cabinet files (`.cab`): it lists, views, extracts and tests them, including sets of cabinets, which are listed whole through their first cabinet; **Test archive integrity** covers CAB as well as ZIP. Cabinets compressed with Quantum are listed but not extracted. Names without a UTF-8 mark are read as Western European. Attributes stored in a cabinet are shown, not applied to extracted files. On Windows, a set on a FAT32, exFAT or UDF drive, such as a USB stick, is read whole.
- Ctrl+PgDn opens the cabinets inside Windows programs and installer packages, read-only.
- The viewer's Info mode shows a cabinet's structure, its reserved areas, the set it belongs to, and whether it carries a digital signature and still matches that signature's hash. On Windows, for a cabinet on a local NTFS or ReFS drive, Info also shows whether Windows accepts the signature, as FileCat's verification helper reports it. The check runs offline, with certificate revocation checking off, so it does not detect a revoked certificate. Elsewhere, Info says why the cabinet was not checked.
- On Windows x64 (NTFS), Linux x64 (ext4) and macOS (APFS), **Pack** (Alt+F5) creates cabinets with LZX, MSZIP or no compression (stored), with a choice of LZX window, up to the format's 2 MiB, and of level (LZX: Normal, or Smaller, which is much slower; MSZIP: Normal, Fast or Smaller). Single cabinets can be changed: add, replace, rename, delete and edit members. Changing a signed cabinet asks you to confirm first, and the saved cabinet is unsigned. Sets of cabinets and cabinets inside other files stay read-only. A cabinet stores only files, so it cannot hold an empty folder, and F7 is not available in one.
- Packing records times as local time in steps of two seconds. On Windows it also records the files' read-only, hidden, system and archive attributes, which Windows' own tools restore and FileCat's extraction does not; on Linux and macOS, a file without write permission is recorded as read-only. Names outside ASCII are stored as UTF-8, which `expand` and Explorer read and `extrac32` does not.

**Windows 10**
- The x64 installer installs FileCat on Windows 10 version 1607 or later, and on Windows Server 2016 or later. The 1.0.0 installer stopped on Windows 10 with "FileCat Setup requires Windows 11 or Windows Server 2016 (x64)."; its portable ZIP ran there. Setup refuses Windows older than Windows 10 version 1607 before it starts.
- On Windows 10, editing a file inside an archive or on a server (F4) failed with "The process cannot access the file because it is being used by another process", and so did saving a copy of such an edit. Windows 10 refuses to rename a file into a folder that a program holds open with the right to delete it, as FileCat holds its private edit folders. For a rename within one folder, FileCat now leaves the folder unnamed, which Windows 10 allows, after checking that the folder holds the file's only name.
- NTFS compression and EFS changes still need Windows 11, and FileCat says so. The page view needs the Microsoft Edge WebView2 Runtime, which Windows 10 usually receives with Edge's updates; where it is missing, FileCat says that it is a free download from Microsoft.

**Archives**
- **Password-protected ZIP members** (ZipCrypto, and WinZip AES with 128, 192 or 256 bits) open. Entering such an archive lists its names under a note, and Reread (Ctrl+R) asks for the password; a wrong one asks again. The members then view, copy out and open like any others, each checked against its CRC or AES authentication code. FileCat keeps the password only while a tab, operation or viewer uses the archive, never saves it, and clears it when the last of them lets go. The format does not record how a password with accented letters was encoded, so FileCat tries UTF-8, the code pages of your regional format, Windows-1252 and IBM 437. Encrypted ZIPs stay read-only; members with PKWARE strong encryption, or a compression method other than stored or Deflate, say so and stay closed.
- **Accented names in ZIP and RAR 4 archives** keep their letters. A name not marked as UTF-8 is read as UTF-8 where it is valid UTF-8, and otherwise in the DOS code page of your regional format (CP852 for Czech, CP437 for English), as Windows Explorer and 7-Zip read it. Before, each accented letter showed as a replacement character, and a copied-out member got the damaged name; files already copied out keep it, so copy them out again. When FileCat rebuilds such a ZIP to add or change members, the members it carries over keep their names; that rebuild used to store the replacement characters.
- A RAR 5 member opened without the archive's password says to Reread the archive, instead of claiming that FileCat never asks for passwords.
- **Pack** (Alt+F5) shows **Compression method** and **Compression level** as separate rows: ZIP and RAR5 offer **Store (no compression)**, and TAR, gzip, bzip2 and Zstandard name their fixed method. Adding to an existing ZIP says that new files use Deflate at the normal level. The dialog no longer closes on a click outside it.
- A slow first start of the archive worker, as on a busy computer right after installing, no longer makes an archive read-only: the worker has two minutes to start. Before, it had 30 seconds from its launch, and running out was reported as "This archive needs more memory or expanded data than FileCat currently allows for writing. It remains read-only." A worker that runs out of time now says "FileCat stopped processing this archive safely. No replacement was published." and names the phase; one the CPU limit stopped says that it exceeded its CPU allowance.
- Moving or packing only links now ends with "Nothing was added; …" and what was kept, instead of saying that the archive holds metadata FileCat cannot preserve.
- Linux: when the confined archive writer cannot run, FileCat says why: the systemd user session lacks cgroup delegation for CPU, memory or processes, the kernel lacks Landlock ABI 8, or FileCat runs outside the delegated user service.
- Linux and macOS: F4 on a member of a ZIP in a folder reached through a symbolic link was refused; it now opens. After an archive job, tabs inside a nested archive, and tabs that show the archive through a folder link, are refreshed.

**Disk usage**
- **A new layout** gives the chart and the table the window: one navigation row, a summary line and a compact toolbar. Tiles, segments and rows share one menu (right-click, Shift+F10 or the Menu key).
- **A quicker start.** Disk usage on a panel folder scans it at once, with the options folded away; **Always show options before scanning** brings the form back. A new tab offers **Scan** for the active panel's folder, the volumes with bars of their used and free space, and up to eight folders the panels visited last. One scanned folder opens on its contents, a bare `C:` scans the drive's root, and Enter starts the analysis from the form.
- **Charts:** colors stand for the same categories in every theme; the treemap reaches files, cut off by area instead of depth; the sunburst draws only the rings there are and names segments with callouts beside the rings; chart and table show the same level, and the arrow keys stay among siblings.
- **The table** is a tree: folders open in place, each row shows its share of its folder, and every column sorts. The inspector takes only spare width, and the split you drag between chart and table stays for the session.
- **Plain words and honest coverage:** "Scanning · results so far" while a scan runs, progress in the summary line (with a bar for whole-volume scans), Coverage details that name what was not read, why, and what to do, unavailable commands that say why, recorded states in words, and history rows that name the scanned location.
- **Keys:** Esc leaves a text box first and closes only the current tab, asking when it holds results or typed setup; the keyboard returns to the command after Save, Open, Compare and Export; the mouse's Back and Forward buttons move through Disk usage's history; History opens an entry as a tab of the Disk usage window.
- Results opened in a panel now offer file commands for the entries FileCat has checked live ("Checking the recorded files and folders…"); in 1.0.0 such a panel could only be browsed.
- In private-index and comparison views, a chart click selects the table row, lists keep the keyboard while a row is read, Enter applies a query ("Not applied" shows while the box differs), and keys follow the shared keymap.
- **Rescan all** keeps the panel filter; mark boxes and rows have names for screen readers; tabs, folder arrows and close buttons are larger targets; toolbar rows never cut a button in half, and a window narrower than 640 pixels says why it shows no chart.
- **Volume capacity** draws a stacked bar beside its figures: this analysis's allocation, other used space, free space, and what the filesystem reports as neither used nor free. In the memory view, **Go to…** takes a typed path within the analysis. A folder opened from its tile grows from that tile when **Animate theme effects** is on and the desktop does not ask for reduced motion. The chart and the table share the spare height under one aligned heading, and both inspectors show what was not read above the amount.

**Copying, comparing and synchronizing**
- **F5 between local folders** reviews where everything goes before it starts: **Destination interpretation** (Choose when ambiguous, Into folder, Use exact name), **Path syntax**, a paged list of each source and its destination with "(exists)" marks, and "Preparing source identities… n/N" for large selections. **A typed destination is now taken literally:** `~` and `%VARIABLES%` are expanded only when you choose **Expand ~ and variables**. 1.0.0 always expanded them.
- On Linux and Windows, F5 and F6 from search results and working sets go through the same review. On Windows such a copy takes ordinary files and folder trees: a result that is a link is refused ("A selected result is a link or unsupported item…"), and a result that changed since it was listed asks you to search or refresh first.
- **Compare directories and Synchronize pair names the way the target folder does:** letter case and Unicode forms, on NTFS, APFS and HFS+, FAT, casefold folders, and network and server folders. Names the target may take for one another are held back with the reason, "Checking names in the target: n of N" shows progress, and a Mirror removal is checked again when it runs. In 1.0.0, names were paired regardless of letter case only on Windows, and never across Unicode forms, so a Mirror could remove the target's only copy of a file, on macOS for example.
- Linux: two folders that overlap through a bind mount are recognized. Synchronize says "The two folders overlap: one lies inside the other under another path, such as a bind mount.", and a copy or move into itself is refused.

**Panels, tabs and settings**
- **Import settings** from Total Commander (its INI file, a saved `.tab` file, or the directory hotlist), Double Commander (the profile folder, `doublecmd.xml`, a tab set or a hotlist), Altap Salamander 4.0 (an exported `.reg` file) and Far Manager 3 (a `.farconfig` export): Settings → Import settings. Tabs become named workspaces, hotlists and shortcuts become bookmarks, and six preferences can be taken over (toolbar, command line, function key bar, hidden and system files, natural number sorting, directories first). A review shows everything before **Import**. It is not offered while settings are read-only, or in an administrator window or FileCat running as root.
- **Rename tab…** (Panels menu and the tab's own menu) gives a tab a name of its own, saved with the workspace and kept by Copy tab to target; clearing it returns to the folder's name.
- **Open with…** in FileCat's item menu, also for local files in Find and working sets. Linux lists the registered applications and can show the other installed ones; macOS uses Launch Services and can browse for an app. On Windows, **FileCat actions… → Open with…** opens Windows' own chooser.
- In a panel, typing `~` opens your home folder on every system, and Ctrl+. shows or hides hidden items (Ctrl+H still does). Hidden means the Hidden or System attribute on Windows and a name beginning with a dot on Linux and macOS; Settings → Behavior says so.
- Bulk rename (Ctrl+M) on `..` with nothing marked previews every visible file and folder of the panel; marks still take priority.
- Dragging with the right mouse button marks the rows it crosses, or unmarks them when it starts on a marked row. In picture view it marks the tiles it crosses, or draws a box from empty space. The list scrolls while you hold the pointer past its edge, and a right-click without dragging still opens the menu.
- **Terminal** theme for the desktop app (View → Theme…): the Lean ANSI palette with charcoal panels, muted blue for directory names and the prompt, a gray reverse-video file cursor, and square F1–F12 keycaps.
- In the F3 picture view, Ctrl+C, or **Copy image** in its menu, copies the picture to the clipboard.
- Windows: NTFS compression and EFS jobs show their progress: "known once everything is counted" until the count ends, then items done of all, file data rewritten, a percentage and the time left, on the taskbar too. A running job no longer says "The requested scope was not fully completed."
- Windows: the Extra data column's tooltip says how to read NTFS extended attributes (Alt+Shift+Enter → Read extended attributes… → F3).
- Windows: in a Git worktree that contains a junction or another reparse point, tracked files and folders keep their Git badges ("tracked-only snapshot"), and untracked items stay plain.

**Several FileCat processes**
- The desktop app and filecat-tui can run at the same time, and they take turns changing files. While one of them runs a file operation, the other refuses to start one ("Another FileCat session is changing files; browse here and retry when it is done."), and a FileCat started meanwhile waits for it, the desktop app up to 10 seconds and filecat-tui up to 30, before it refuses to start.
- Two desktop sessions of one profile (a second one starts with `--new-instance`) no longer overwrite each other's state. The second saves its layout as a named workspace ("Session …"), which you can open later; settings and history keep what each session changed; working sets merge, and a working-set save made from an outdated copy is refused instead of overwriting.

**Deleted-file recovery**
- **Scanning a drive takes the whole machine** (Windows and macOS). A scan of a live drive starts only while no other FileCat window or filecat-tui session runs and this FileCat has no file changes in progress, and while it runs, FileCat and filecat-tui refuse to start beside it (an older FileCat is not held back; see [Known limitations](#known-limitations)). FileCat itself then writes only to other disks: a change that would write to the scanned disk, or to a disk FileCat cannot identify, is refused with the reason. Disk images are scanned as before.
- **Linux:** a live drive is scanned under the same exclusive scan, and FileCat now holds the drive exclusively while it reads, so nothing can mount it meanwhile. The drive must be unmounted: one with a mounted file system is refused before the question, with how to unmount it (1.0.0 scanned mounted partitions). A scan is also refused while any other FileCat runs, an older one included, and root's census decides where your account cannot see every process. filecat-tui scans a live disk too: R on a whole disk in `/dev`, such as `sdb`. This path passed the mixed-version gate on a physical USB stick with the real 1.0.0 Linux payload.

**Linux and macOS: a mount that stops answering**
- A network, FUSE or WebDAV mount that stops answering now holds only its own listings and background work, as a drive does on Windows. Before, every local folder shared one queue, so one stopped mount could stall every local listing, on macOS for as long as the mount stayed stopped. FileCat finds the mount that holds a path in the system's mount table, without touching the mount. The notice "… is not responding. Other drives keep working…" names the mount, and queued jobs queue per mount, as per drive on Windows.

**Security fixes**
- **Run a command for each item** (Ctrl+G) hands each command the item it names. In 1.0.0, quoted names reached cmd.exe garbled; a program file in the item's folder, such as a `where.bat`, could run in place of the program named; a command whose item's folder was gone ran in another folder; and a name could run as code where a program reads a word again as code, such as `python -c`, `perl -e` or an `ssh` remote command. Now cmd.exe receives the line as written, programs never come from the item's folder (run one there by its path, `.\name` or `./name`), an item whose folder is gone or unreadable fails without running anything, and such words take only plain names. In a shell line, a name beginning with `-` is written `.\-name` or `./-name`. Some commands that ran before are now refused, with the reason: see [Known limitations](#known-limitations).
- **The command line** (Windows) starts cmd.exe with `/D /V:OFF /S`, so a line holding two quoted names keeps its quotes and `!` is never expanded. In a network (UNC) folder, the command line and Open terminal no longer start cmd.exe, which ran in C:\Windows instead, where a relative command such as `del *.tmp` would act; use a mapped network drive, or choose PowerShell or pwsh as the terminal in Settings. On every system, a name inserted into the command line that begins with `-` is written with its folder (`.\-name`, `./-name`).

**Fixes**
- Switching to a tab reads its folder again, so changes made while it was hidden appear; a newly opened tab is read once.
- Panel content no longer shifts when another panel becomes active.
- Drop-down lists in dialogs close on a click elsewhere, and that click no longer closes the dialog.
- Linux: the interface font is the first installed of Ubuntu Sans, Ubuntu, Noto Sans, DejaVu Sans and Liberation Sans. Before, FileCat took the first installed font, which could be a decorative one.
- Windows: NTFS compression and EFS jobs were refused before their first change when an administrator FileCat had created FileCat's folders; they now run. A refusal's reason now shows in the notification, the job row and the report.
- Windows: files dragged from FileCat into Thunderbird, and into other programs that ask for the file list in several forms, arrive.
- FTP: a file you select that the server's listing marks as a link can be copied out with F5; links inside copied folders are still skipped.

## Known limitations

**Release scope**
- Performance is measured, not held to frozen numeric targets on a reference machine.
- No study with uncoached users or with experienced screen-reader users was made. The desktop app's accessibility rests on automated NVDA, Orca and VoiceOver runs and their recorded findings. filecat-tui keeps its cursor on the focused row, which a VTE-based terminal's accessibility reported correctly; it was not tried with Orca or NVDA themselves.
- 1.1.0 is published only on www.filecat.eu. FileCat's APT repository and Scoop bucket, which GitHub hosted, do not carry it, and it is not offered through WinGet, the AUR or the Microsoft Store.

**Remote transfers.** Jobs copy one file at a time. At a 100 ms round trip, each small file takes about 0.3 s over SFTP either way, about 0.6 s as an FTPS download and about 1 s as an FTPS upload. These figures come from one OpenSSH 9.6p1 server and one FTPS test server with an added 100 ms delay.

**Startup and several FileCat processes**
- The AppImage, the tarballs and the macOS app start only after the one-time launch-guard step. On Linux and macOS a refused start gives its reason only on standard error: started from a menu or the Finder, FileCat then seems not to start at all. A graphical refusal dialog is planned for a later release.
- An older FileCat (1.0.0 or earlier) does not take part in the launch guard. 1.1.0 refuses to start while one runs, but cannot keep one from starting later; do not run an older FileCat beside 1.1.0.
- FileCat processes take turns changing files, and a scan of a live drive needs every other FileCat closed (see [What's new](#whats-new-since-100)).

**Windows 11 x64 and all Windows packages**
- An administrator window runs the program files of the copy that opened it. A portable or framework-dependent copy runs from its own folder, which your ordinary account, and any program running as you, can usually change. The same holds for an installed copy you put outside Program Files. If you open administrator windows from such a copy, keep it in a folder only administrators can change, such as one under Program Files, or use the installer's default folder.
- The consent that **Inspect with authorization…** shows appears on your normal desktop, where another program can draw over its text but cannot press it. Read the path and the change shown before you approve.
- Of the Windows Server versions the x64 installer accepts, only Windows Server 2016 was tried, in one virtual machine with a pre-release 1.0.0 build. Server Core is untried, and About names Server 2016 "Windows 10 (build 14393, x64)".
- Under heavy load the page view can wait up to 90 s for WebView2 to start. The status line says so after 10 s; after 90 s the viewer says WebView2 did not start and shows the file's text.
- In a network (UNC) or `\\?\` folder, cmd.exe does not run: the command line, Open terminal and Run a command for each item refuse it there.

**Windows 10**
- NTFS compression and EFS changes need Windows 11. The page view needs the WebView2 Runtime.
- Windows 10 on ARM cannot run the x64 packages, and the ARM64 packages need Windows 11.
- Microsoft no longer services Windows 10 Home and Pro, apart from Extended Security Updates.

**Windows 11 ARM64 (preview)**
- Not tested on physical ARM64 devices.
- The confined archive-writing worker is not available; ZIPs keep the older ZIP route where it is available. The Owner column and **Inspect with authorization…** are not offered. Shell extensions that exist only as x64 DLLs cannot load, as in Explorer on ARM64.

**Linux (preview)**
- Only the systems named under [Downloads](#downloads) are claimed. Not available: the Registry, phones and cameras (MTP), programs' own icons and Shell thumbnails, and administrator retry.
- The released packages do not carry the polkit mechanism behind **Inspect with authorization…**.
- Archive writing needs the `.deb` or a payload extracted onto ext4 (a mounted AppImage cannot run the worker), your systemd user session's delegation of CPU, memory and processes, and a kernel with Landlock ABI 8 or later; Ubuntu 22.04's kernel and session cannot run it. A plain SSH login is outside the user service, so filecat-tui started there cannot change archives: start it in a user-service terminal, for example with `systemd-run --user --pty`.
- The page view needs WebKitGTK.

**macOS (preview)**
- The app and filecat-tui are ad-hoc signed and not notarized, so macOS asks you to allow them on the first start (**Open Anyway** in System Settings → Privacy & Security). Not available: the Registry, MTP, programs' own icons and Shell thumbnails, administrator retry, and the Owner and Group columns.
- Permissions are shown, not changed: released macOS builds, filecat-tui included, make no mode, access-list, group or Finder-flag changes. **Change attributes and times** still sets timestamps and Finder Hidden.
- Attribute values are read only for folders; for files, names and sizes are listed. The archive worker's memory is sampled and the worker is stopped above its budget, which a fast allocation can exceed between samples; it is not a hard ceiling. Finder's Put Back does not know FileCat's deletions; FileCat's Undo restores them.

**Everywhere**
- The terminal viewer has no syntax highlighting. In Disk usage, a typed **Go to…** path is available in the memory view, not the private-index view. Syntax highlighting and private-index path entry remain planned for a later release.
- Keep a separate backup. Recovery asks for read-only access, but a mounted file system can still change its own metadata during a scan; use a disk image or storage-level read-only protection when the source must stay byte-identical. Recovery is not guaranteed, and ext4 and APFS undelete are not supported. filecat-tui recovers deleted files from disk images only.
- Changing an archive rebuilds it beside the original, needs free space for a second copy and has no undo. Limits: 100,000 members, 8 GiB per member, 64 GiB in all, an 80 GiB archive. An archive FileCat cannot write back exactly stays read-only and says why.
- Cabinets: a change compresses again every group of files that it touches. One job puts at most about 1.1 GiB into an LZX cabinet at the Smaller level, 1.7 GiB at the Normal level, and just under 2 GiB into an MSZIP or stored one. A cabinet signed only through a Windows catalog gets no warning before a change, because its file carries no signature. An installer package can require that a cabinet beside it carries a particular signature or hash, which FileCat cannot see from the cabinet alone, so changing a cabinet that an `.msi` refers to can make the installation fail.
- The hex editor saves in place through a journal, but not atomically. Recycle Bin or Trash support and atomic replacement differ by location; FileCat reports a provider that cannot replace atomically.
- Pictures decode in a separate worker and the page view runs without scripts or network requests, but process separation does not make every parser a full sandbox.
- A checksum match shows integrity; only a trusted signature shows where a file came from.
- **Run a command for each item** refuses, with the reason: a name with a control character; a name beginning with `-` where a program could read it as an option; a placeholder where the command's own text would undo the quoting; special characters in a batch file's arguments; in a network or `\\?\` folder on Windows, cmd.exe and the other shells except PowerShell and pwsh, batch files, and `{name}`, `{stem}` and `{ext}` (use `{file}`); a name that is not plain in a word that a program reads again as code; and on Windows, a name with a character that the system's code page turns into punctuation or a space. Some ordinary commands are refused on the safe side, and programs that evaluate an argument themselves (`vim -c`, `gdb -ex`, a script's own eval) are outside the check.
- Compare directories and Synchronize ask the target folder about names: at a 30 ms network round trip, 100,000 new names take over three minutes before the review shows.
- Linux and macOS: a folder reached through a symbolic link into a stopped mount waits in the queue of the link's own mount, so it can hold that mount's listings too, and listing the folder that holds a mount point (such as `/mnt`) waits with the stopped mount, as `ls -l` does. A new mount gets its own queue within about two seconds. A Disk usage operation that would touch three mounts at once, such as FileCat's private analysis store on one, the profile on another and an export folder on a third, is refused, as one that touches three drives is on Windows.
- Disk usage needs an ordinary FileCat, not one running as administrator or root. filecat-tui's Disk usage keeps its analysis in memory and stops near 58,000 paths ("Scan limit at N paths; totals partial").
- filecat-tui draws the desktop's themes only in a truecolor terminal; at 16 or 256 colors every theme uses the terminal's own ANSI colors.
- FileCat shows pictures and reads media metadata; it does not play audio or video. Its interface is in English.
- Once, on a hosted Windows test machine, a picture's first decode took longer than its 30 s; the next decode in the same test run took 2.4 s. The cause is not known; it did not happen again in 1.0.0's release-candidate test runs. If a picture does not decode within its 30 s, FileCat says which step took the time, and you can open the picture again.

## Privacy and the update check

- FileCat needs no account and sends no usage analytics. Settings, workspaces, history, job records, caches and logs stay in your profile, or in a portable copy's `Data\` folder. FileCat connects to the network when you use remote or network locations, and for the update check.
- **The update check is on by default for new profiles.** Settings → Privacy → Automatically check for updates turns it off, and a saved off setting stays off. When FileCat starts and its last completed check is at least a day old, it reads one small file from FileCat's website over HTTPS, `https://www.filecat.eu/update/v1/stable.json`. The request carries FileCat's version in the User-Agent (`FileCat/1.1.0`) and no other identifier: no account, device or installation identifier, no cookie and no usage data. The website's server logs the request as any web server does: its time, the network address it came from, the file asked for and the User-Agent. FileCat follows redirects only within www.filecat.eu. An administrator window, or FileCat running as root, never checks automatically, because it does not use your saved settings and cannot know whether you turned the check off.
- A check that fails offline or times out counts as done and stays silent. A check still running when you close FileCat does not, so it runs again at the next start.
- A newer release opens a dialog with **Not now**, **Skip this version** and **Open release page**, which opens the release's page on www.filecat.eu in your browser. The check never downloads or installs anything. **Help → Check for updates** asks at any time, skipped versions included; when it cannot complete, it says so and names `https://www.filecat.eu/releases/`.
- FileCat 1.0.0 asked GitHub's releases API instead, which no longer answers for FileCat.
- filecat-tui has no update check. It copies to your terminal's clipboard over OSC 52 only when you set `FILECAT_OSC52=1`, and never reads the clipboard.
- **Tools → Export diagnostics** makes a local ZIP for you to check and share yourself. It holds no file contents or credentials. Unless diagnostic mode is on, the paths in its log and crash reports are replaced with hashes, but a message can still name a file, folder or server, such as a bare file name or a server's name. Its `settings.json` is plain text and names saved server hosts and user names, key-file, start and tool paths, and Find's ignored folders.
- Saved connection passwords go to the operating system's credential store where there is one, and otherwise last only for the session; they never go into the settings file. Archive passwords are never saved. Page view loads only the page and the images, style sheets and fonts in its own folder, with scripts off.

See the [privacy policy](https://www.filecat.eu/privacy/).

## Reporting problems and security issues

- **Security issues:** report them privately by email to the maintainer, at the address the [security policy](https://www.filecat.eu/security/) gives, with "FileCat security" in the subject. Do not post a security problem in public. Say what an attacker controls, the impact, the FileCat version (Help → About) and package, your operating system and its version, and the smallest reproduction you can share. Expect an acknowledgement within 7 days and an assessment within 14; confirmed issues are fixed in a security release and disclosed once users can update.
- **Other problems and questions:** email the maintainer at the same address, with the version, package and operating system. FileCat has no public issue tracker. Check a diagnostics ZIP before you attach it, and leave out personal files.
- **Servicing:** FileCat has no updater; each fix ships as a new release, announced by the update check. After a .NET security fix that affects FileCat, a rebuilt self-contained release follows within 14 days; the framework-dependent ZIP gets runtime fixes from the installed .NET runtime.
