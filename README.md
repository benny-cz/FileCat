# ![FileCat app icon](docs/images/filecat-icon-72.png) FileCat

**A file manager for everyday work, with serious tools when you need to go deeper.**

FileCat puts local disks, removable storage, archives and remote servers in a multi-panel,
multi-tab workspace on Windows, Linux and macOS. See the destination before an operation and
its result afterward; inspect unfamiliar files or recover deleted data when the work goes deeper.

[Download FileCat](https://www.filecat.eu/download/) · [See what FileCat does](#why-filecat) · [Build from source](#try-a-local-build)

**Releases:** [filecat.eu/releases](https://www.filecat.eu/releases/) lists what is public, with notes and
file hashes. For 1.2.0, Windows 11 x64 and the [Linux systems under Platforms](#platforms) are stable, Windows 10
version 1607 or later on x64 is supported, and Windows 11 ARM64 and macOS are previews. **filecat-tui** is
FileCat in a terminal.

**Contents**

- [Features and screenshots](#explore-filecat)
- [Terminal edition](#filecat-in-a-terminal)
- [Themes](#make-it-yours)
- [Platforms and installation](#platforms)
- [Development and validation](#development-and-validation)
- [Documentation](#documentation)

[![FileCat on Windows: Architecture.md selected in Projects, Documents marked as target, four panels with three tabs each](docs/screenshots/windows/WorkspaceSelected-20261030.png)](docs/screenshots/windows/WorkspaceSelected-20261030.png)

*FileCat on Windows, with four panels and twelve tabs. This [screenshot](docs/screenshots/CAPTURE-2026-10-30.md)
was rendered from development source.*

### Watch: everyday file work

See a 1:29 Windows session with two panels and tabs, a copy review, a move, Trash and Undo. The demo shows Classic Dark, Terminal and DOS Commander.

[![Watch FileCat handle files in two panels and tabs on Windows](docs/video/exports/video1-poster.jpg)](docs/video/exports/video1.mp4)

[Watch with a scene guide](https://www.filecat.eu/videos/everyday-file-work/) · [English action captions](docs/video/exports/video1.vtt) · [Recreation script](docs/video/PRODUCTION_SCRIPT.md). The screen recording is silent.

## Why FileCat

| When you need to… | FileCat gives you… |
|---|---|
| [Keep several places in view](#arrange-the-workspace-around-the-task) | Dockable panels, tabs, bookmarks, named workspaces and an explicit source and destination for each operation. |
| [Get a large job done without losing track](#work-with-visible-outcomes) | Per-drive queues, progress and results for individual items, a durable job journal, and a review of work interrupted by a crash. |
| [Rescue deleted files](#recover-deleted-files) | Read-only NTFS, FAT and exFAT scans of disks or images, lost-partition search, evidence-based recovery states and partial-byte reporting. |
| [Understand a file before acting](#look-inside-files-not-just-at-their-names) | Built-in text, hex, picture, page and structured-info viewers; checksums and signatures; streams, attributes and file-system details. |
| [Work outside a local folder](#go-beyond-a-local-directory) | Archives, SMB, SFTP, FTPS, FTP, and Windows phones/cameras, with each location's supported actions explained in the UI. |
| [Work over SSH or without a desktop](#filecat-in-a-terminal) | filecat-tui: two panels in a terminal, with the same reviews, jobs, archives and servers as the desktop app. |

## Inspect a program without running it

[![FileCat Info viewer showing PE headers, security features and signature-presence status for Windows notepad.exe](docs/screenshots/windows/InspectorPE-20261030.png)](docs/screenshots/windows/InspectorPE-20261030.png)

*Info view reads the structure of `notepad.exe` without executing it. No embedded signature is
shown; a catalog signature may still apply, and this view does not verify trust.*

The hero and inspector view are genuine off-screen renders of current Windows source,
not installed-package or native-interaction acceptance. The [capture record](docs/screenshots/CAPTURE-2026-10-30.md)
describes their scenarios.

## Try a local build

Install the .NET SDK selected by [`global.json`](global.json). From the repository root:

```sh
dotnet build FileCat.slnx
dotnet run --project src/FileCat.App
```

Pass a folder after `--` to open it, or choose two starting locations:

```sh
dotnet run --project src/FileCat.App -- --left PATH --right PATH
```

Try opening two folders, viewing a file with F3, and reviewing the displayed destination
before starting a copy with F5. This runs local source code; it is not a signed or
release-qualified package.

Use `--profile NAME` for another saved workspace identity or `--data FOLDER` to put FileCat's
settings, history, workspaces, journals, logs, caches and managed scratch in one chosen folder.
A Windows portable ZIP uses `FileCat.portable` to keep that state in `Data/` beside the app.
On Linux and macOS, runtime temporary files use the system temporary directory unless `TMPDIR`
is set before launch; some instance-lock files can still use `/tmp`. For disk recovery,
choose another disk for `--data` and follow FileCat's write-location check before scanning.

## Explore FileCat

### Watch: advanced workflows

The 5:09 demo follows real tasks on Windows, Ubuntu and macOS: four panels and tabs, executable inspection, archives, a fictional SFTP server, disk usage, desktop Update, and a reviewed Mac terminal Mirror.

[![Watch FileCat compare, inspect, browse archives, use SFTP and analyze disk usage](docs/video/exports/video2-poster.jpg)](docs/video/exports/video2.mp4)

[Watch with a scene guide](https://www.filecat.eu/videos/advanced-file-workflows/) · [English action captions](docs/video/exports/video2.vtt) · [Recreation script](docs/video/PRODUCTION_SCRIPT.md). The screen recording is silent.

### Arrange the workspace around the task

- Start with two panels or dock more beside and above them. Each panel keeps its own tabs,
  target and history. Lock a tab, reopen a closed one, save a workspace, or jump to a bookmark.
- Browse very large folders with virtualized listings. Switch **View → Show pictures** to a thumbnail
  grid that still includes folders and other files, with the same selection and file actions.
  Search names as you type, filter with masks, switch column profiles, and request expensive
  metadata only when you need it.
- Find files by name, content or metadata (Alt+F7). Results act on the original files. Flat view,
  persistent working sets and duplicate finding give different ways to assemble a task.
- Compare files in text or binary; compare folder trees and preview **Update** or **Mirror**
  actions before applying them.
- Git status appears on local file and folder icons: clean, changed, added, untracked or conflicted.
  It refreshes in the background without fetching missing objects or running repository hooks.

### Recover deleted files

Open **Tools → Recover deleted files** on a supported drive, whole disk or raw/fixed-VHD
image. FileCat reads NTFS, FAT12/16/32 and exFAT; it can find deleted partitions, use a
backup GPT or boot sector, and look for deleted FAT folders no live directory points to.
Results open in an ordinary panel, so you can preview candidates and copy them to a safe target.

Instead of a confidence percentage, each item says **Recoverable**, **Uncertain**,
**Partly lost**, **Overwritten** or **Name only**, with the evidence behind that state.
Unknown bytes are shown as missing in the viewer and as named zero-filled ranges in a copy;
overwritten items cannot be copied. FileCat requests read-only source access and refuses a
recovery destination on the same physical disk. A mounted filesystem can still update its own
metadata during a scan; use a disk image or storage-level read-only protection when the source
must remain byte-identical. Recovery is not guaranteed, and ext4/APFS undelete is not supported.
[Recovery details and limits](docs/CAPABILITIES.md#locations).

### Work with visible outcomes

- **Know the target.** Copy and move show their destination before Start. Jobs can start now or
  queue per drive; a later panel navigation cannot silently retarget them.
- **Know the result.** The Operations view separates completed, failed, skipped and uncertain
  items. Replacement copies are staged before publication where the provider permits it.
  A journal records interrupted work for review and supports guarded undo only where it is safe.
- **Know the delete semantics.** FileCat checks the Recycle Bin or Trash outcome. Where a provider
  cannot recycle, it asks before permanent deletion instead of presenting a false safety net.
- **Know the source.** Download-origin marks follow supported copies and archive extraction.
  SFTP host keys and FTPS certificates are checked; plain FTP requires an explicit choice.
  Checksum matches show integrity, while a trusted signature can establish provenance.
- **Limit elevated work.** In an installed Windows build, access-denied items can be retried
  through a helper for the displayed plan, with an administrator approval for that plan.
  The portable and framework-dependent ZIPs have no such helper.

On Windows, **Tools → Open FileCat as administrator** opens a separate administrator
window after Windows approval. Every administrator window starts through `FileCat.AdminLauncher.exe`
beside `FileCat.exe`, which Windows' prompt names "FileCat administrator window"; it removes the
.NET runtime's environment settings, such as a profiler, before FileCat starts.
**Tools → Change journal of this drive** offers the same Windows approval when needed and
opens the selected NTFS or ReFS journal. An access-denied local
folder offers **Reopen folder as administrator**. In **Create link**, **Review as administrator**
brings a local symbolic link, hard link or junction into the new window for a fresh preview.
The viewer, checksums, Find, Registry and portable recovery also offer administrator review
when needed. Find retries the blocked local folders with the original criteria. Bulk Rename
can review its prepared changes, and the Operations pane can retry a denied empty-file creation
or recursive attribute and timestamp change.
For local copy, same-drive move, rename and folder creation, **Review denied items as administrator**
in the access-denied dialog waits for the ordinary operation to finish, then opens one retry review.
The installed broker handles plans that fit its operations. Portable FileCat reviews the retry in
a separate administrator window, which also handles transfers that need the original conflict prompts.
Canceling that review makes the original retry available again in Operations.

An administrator window runs the program files of the copy that opened it. By default the installer
puts them under Program Files, which only administrators can change. A portable or framework-dependent
copy runs from its own folder, which your ordinary account, and any program running as you, can
usually change. If you open administrator windows from such a copy, keep it in a folder only
administrators can change, such as one under Program Files, or use the installer.

An administrator window keeps out of your saved state: it starts with the default settings and
saves none, keeps no log, and uses none of your history, journals or edit sessions. Settings →
**Copy appearance and workspace between sessions…** brings your look and panels into it.
FileCat started as root on Linux or macOS likewise starts with the default settings and saves nothing.

**File → Inspect → Permissions and ownership** shows the selected item's owner, mode and access
rules in plain language beside their exact values, each section with the review actions available
there; in an administrator window, or as root, it is read-only. A local mode change requires a verified
binding to the selected object. On macOS this release changes no permissions: the inspector shows
them, and mode, access-list, group and Finder-flag changes await macOS qualification. On Linux and
macOS, **Change attributes and times…** changes timestamps, and on macOS Finder Hidden, independently
of mode. **Tools → Recover deleted files → Authorize and scan** requests read-only access to the
selected device on Linux and macOS.

Untrusted content crosses narrower boundaries where implemented: pictures decode in a worker,
HTML Page preview has scripts and network requests disabled, and Windows Shell extensions run
outside the main process. These boundaries differ by platform; the
[capability matrix](docs/CAPABILITIES.md) and [security policy](SECURITY.md) state their limits.
Other parser and helper routes have different OS boundaries; process separation alone does not
make every parser a full sandbox.

### Look inside files, not just at their names

- **Built-in viewers:** F3 reads text and hex from very large files without loading the whole
  file. Search, go to line or byte offset, follow a growing file, inspect encodings and checksums,
  or use Ctrl+Q for quick view. Picture view supports zoom and pan; Space and Backspace move through
  the panel's visible pictures without opening another window. PDFs open as visual pages with
  page navigation and document details in Info. Page view renders local HTML and Markdown without
  fetching from the web; a contained Markdown link opens in another viewer.
- **Inspectors:** Info view reports PE, ELF, Mach-O, APK/AAB, image, audio, video and HTML
  structure without executing or playing the file. A fixed-length hex editor offers a protected
  baseline, bounded undo, journaled save, Save As and patch export; in-place saves are not atomic.
- **Data beneath the file:** inspect NTFS streams, Unix extended attributes, macOS resource forks
  and permissions. On macOS, attribute values are read for folders only; a file's are listed by
  name and size. **File-system details** (Ctrl+Alt+Enter) summarize an item's metadata, and
  **Read full record** adds NTFS extent records, hard-link names, sparse ranges and WOF backing on
  Windows, and the supported native fields on Linux and macOS; both show metadata only.
  **Read file-system record** then shows what the file system itself records: IDs, exact times
  with timestamp checks, journal entries, links, reparse and cloud data, clusters, streams and
  attributes with what they say, and security. In an administrator window it adds NTFS's raw
  records (the MFT record and its runs, `$LogFile`, `$Secure`, index entries and the item's
  journal history); FileCat run as root adds ext4's on-disk inode, FAT entries and HFS+'s
  journal. On Windows, **Tools → Change journal of this drive** lists a drive's USN journal.
- **Verify deliberately:** calculate hashes, check checksum manifests and automatic sidecars,
  or verify minisign/OpenPGP signatures. Weak hashes are labelled as integrity checks rather than
  proof of origin.

### Go beyond a local directory

- Browse nested **ZIP, CAB, 7z, RAR 1.5–7, TAR/compressed TAR, single compressed files and ISO/UDF**
  images. Damaged members are reported. On Windows x64 (NTFS), Linux x64 (ext4) and macOS (APFS),
  create and change TAR (plain, gzip, bzip2 and Zstandard), 7z, RAR5, ZIP and CAB archives and single
  `.gz`, `.bz2` and `.zst` files: a confined worker rebuilds the archive beside the original and
  checks it before replacing it. An archive FileCat cannot write back exactly stays read-only and
  says why. So does one in a place FileCat cannot write safely (such as a cloud-synced folder, or
  a file with another hard link), except a ZIP, which keeps the old ZIP route there.
  The new worker needs a supported package: Windows x64 setup or self-contained portable,
  Linux `.deb` or an extracted portable payload, or the macOS app. See the
  [package restrictions](docs/DOWNLOAD.md#which-package-fits-your-workflow).
- Work with **SMB shares, SFTP, FTPS and FTP** from panels, including explicit remote edit
  sessions. Remote uploads use temporary names where supported; FileCat reports providers that
  cannot replace atomically. An SSH terminal opens from an SFTP panel.
- On Windows, browse **phones and cameras over MTP**, the **Registry** in explicit 32/64-bit
  views, and native Shell actions. Windows native copy keeps supported ReFS block cloning and
  SMB offload. Platform-specific behavior is documented in the
  [capability matrix](docs/CAPABILITIES.md).

## More ways to work

- **Rename many files without surprises.** Use masks, counters, dates or regular expressions.
  A live preview catches collisions before the job starts, with guarded undo afterward.
- **Run your own tools on a selection.** Preview each command for selected files and folders on
  disk, then see its exit code and output tail in the job results.
- **Keep control close.** Search the command palette, change keyboard bindings, open a terminal
  at the current folder, or start an SSH terminal from an SFTP panel.
- **Create links where supported.** Make symbolic or hard links, or Windows junctions, after
  FileCat checks the target and file system.

## FileCat in a terminal

### Watch: filecat-tui on a Mac

This 2:16 terminal session covers two panels, tabs, reviewed operations, archive browsing, Trash and Undo, and all eight named themes.

[![Watch filecat-tui on a Mac terminal](docs/video/exports/video3-poster.jpg)](docs/video/exports/video3.mp4)

[Watch with a scene guide](https://www.filecat.eu/videos/filecat-tui-macos/) · [English action captions](docs/video/exports/video3.vtt) · [Recreation script](docs/video/PRODUCTION_SCRIPT.md). The screen recording is silent.

**filecat-tui** is FileCat for terminals: two keyboard-driven panels on the same engine as the
desktop app, sharing its settings, workspaces and job journals. It runs in Windows Terminal or
another console with virtual-terminal support, and in Linux and macOS terminals, also over SSH and
inside tmux, with no graphical session. Get it from the
[download page](docs/DOWNLOAD.md#the-terminal-ui-filecat-tui): a Setup and a console ZIP for Windows
x64 and ARM64, `.deb` packages, an RPM and server tarballs for Linux, and an archive for macOS. It
refuses to start as administrator or root, apart from its read-only elevated session. F1 or `?` opens
a searchable Help; on Linux and macOS, a manual page describes the options.

Ubuntu amd64 users can also try the [signed, strictly confined Snap preview](https://www.filecat.eu/snap/).
The preview takes the shared FileCat launch lock exclusively during the session. Close other FileCat
windows and terminals before starting it. Its updates are installed manually from FileCat.eu.

[![filecat-tui with two panels: Projects active with two files marked and the cursor on release-notes.md, Backup as the target, and the F-key bar below](docs/screenshots/terminal/filecat-tui-panels.png)](docs/screenshots/terminal/filecat-tui-panels.png)

*Projects is active with two files marked; Backup is the target. Names take the terminal's own
colors and `LS_COLORS`. A [capture](docs/screenshots/CAPTURE-2026-12-10-TUI.md) of the 1.1.0 source
in a 120 × 32 terminal on Ubuntu 24.04 under WSL, over synthetic files.*

- **Panels:** tabs, history, sorting, marks with their total size, a filter, type-ahead jump,
  full, long and brief listings (Alt+T), hidden items (Alt+.), a hotlist of bookmarked folders and
  `~` for your home folder. The mouse focuses, marks and scrolls, and its Back and Forward buttons
  move through a panel's history where the terminal reports them (Windows Terminal does not); it
  never approves a review.
- **Reviewed file work:** copy (F5), move (F6), rename (F2), new folder (F7), Trash (F8) and
  permanent deletion (Shift+F8, confirmed by typing `delete`). A review shows where everything goes
  before anything starts; each job then appears in Operations (F12) with its journal, and Undo
  (Ctrl+Z) where supported. A held or repeated key never approves a review.
- **Find, compare and synchronize:** Find, compare directories, one-way Synchronize (Update or
  Mirror), checksums and checksum-manifest checks, Bulk Rename and working sets.
- **Look inside:** F3 shows text or hex with less's keys (`/` and `?` search, `:` go to, follow)
  and file facts for programs (PE, ELF, Mach-O), APKs, media, images and HTML. F4 hands a file to
  `$VISUAL` or `$EDITOR`, and Ctrl+O opens your shell in the folder.
- **Archives and servers:** browse, view, extract and search archives, and change them through the
  same confined worker as the desktop app. SFTP (also with SSH agent sign-in), FTPS and FTP; a new
  host key or certificate is trusted only when you type `trust`.
- **More tools:** Disk usage in the manner of ncdu, Properties and permissions, deleted-file
  recovery from disk images (NTFS, FAT, exFAT), and on Windows the Registry and phones and cameras
  (MTP).
- **Looks and keys:** your terminal's own colors by default and the desktop's themes in a truecolor
  terminal, `NO_COLOR` and ASCII glyphs; optional vi keys and your own key bindings. The Actions
  menu (C) lists commands with their keys and filters as you type.

| The copy review (F5) | Disk usage (D) |
|---|---|
| [![filecat-tui's copy review: two items from Projects into the literal destination Backup, the mapping of build.log, and Enter/F8 Start, F9 Queue and Esc Cancel](docs/screenshots/terminal/filecat-tui-copy-review.png)](docs/screenshots/terminal/filecat-tui-copy-review.png) | [![filecat-tui's Disk usage of Projects: sizes, shares, item counts, modification dates and bars for each entry, photos-2026 first at 35 percent](docs/screenshots/terminal/filecat-tui-disk-usage.png)](docs/screenshots/terminal/filecat-tui-disk-usage.png) |

| The viewer (F3) | Help (F1) |
|---|---|
| [![filecat-tui's read-only text view of release-notes.md with line numbers and the viewer's keys](docs/screenshots/terminal/filecat-tui-viewer.png)](docs/screenshots/terminal/filecat-tui-viewer.png) | [![filecat-tui's Help, the key atlas: a cat drawn in text and the panel keys with what each does](docs/screenshots/terminal/filecat-tui-help.png)](docs/screenshots/terminal/filecat-tui-help.png) |

Pictures, PDF pages and web pages are drawn only by the desktop app, as are the thumbnail grid and
more than two panels; filecat-tui has no update check.

### Terminal themes

ANSI is the default and uses your terminal's own palette. In a truecolor terminal, open
**Actions (C) → Theme…**. Use the arrow keys to preview a theme, Enter to save it, or Esc to return.
System follows the terminal background and selects High Contrast when the operating system reports it.

| Classic Dark | DOS Commander |
|---|---|
| [![Classic Dark theme in filecat-tui with dark panels and two files marked](docs/screenshots/terminal/filecat-tui-theme-classic-dark.png)](docs/screenshots/terminal/filecat-tui-theme-classic-dark.png) | [![DOS Commander theme in filecat-tui showing its blue panels and command bar](docs/screenshots/terminal/filecat-tui-theme-dos-commander.png)](docs/screenshots/terminal/filecat-tui-theme-dos-commander.png) |

<details>
<summary>Six more terminal themes</summary>

| Classic | Terminal |
|---|---|
| [![Classic theme in filecat-tui with light panels and two files marked](docs/screenshots/terminal/filecat-tui-theme-classic.png)](docs/screenshots/terminal/filecat-tui-theme-classic.png) | [![Terminal theme in filecat-tui with charcoal panels and a bright selection cursor](docs/screenshots/terminal/filecat-tui-theme-terminal.png)](docs/screenshots/terminal/filecat-tui-theme-terminal.png) |

| Cyberpunk | Psychedelic |
|---|---|
| [![Cyberpunk theme in filecat-tui showing Projects and Backup side by side](docs/screenshots/terminal/filecat-tui-theme-cyberpunk.png)](docs/screenshots/terminal/filecat-tui-theme-cyberpunk.png) | [![Psychedelic theme in filecat-tui showing the active and target panels](docs/screenshots/terminal/filecat-tui-theme-psychedelic.png)](docs/screenshots/terminal/filecat-tui-theme-psychedelic.png) |

| Steampunk | High Contrast |
|---|---|
| [![Steampunk theme in filecat-tui showing Projects and Backup side by side](docs/screenshots/terminal/filecat-tui-theme-steampunk.png)](docs/screenshots/terminal/filecat-tui-theme-steampunk.png) | [![High Contrast theme in filecat-tui with distinct focus and selection indicators](docs/screenshots/terminal/filecat-tui-theme-high-contrast.png)](docs/screenshots/terminal/filecat-tui-theme-high-contrast.png) |

</details>

Each screenshot shows the same two folders and selections in FileCat 1.1.1 on Windows.
[Full theme gallery](https://www.filecat.eu/filecat-tui/#themes) ·
[Capture details](docs/screenshots/CAPTURE-2026-12-12-TUI-THEMES.md)

## Make it yours

Choose **View → Theme…** to preview a theme in the desktop app. Press Enter to keep it or Esc to return.
Animated effects can be turned off, and system high contrast takes priority.

**Terminal** uses the Lean ANSI palette with charcoal panels, muted blue for directory
names and the prompt, a gray reverse-video file cursor, and an F1–F12 command strip.
Select any image for its full-size version.

[![FileCat Terminal theme on Windows with four charcoal panes, blue directory names, and a gray file cursor](docs/screenshots/windows/Terminal.png)](docs/screenshots/windows/Terminal.png)

| Windows · Classic | Windows · Psychedelic |
|---|---|
| [![FileCat Classic theme on Windows, four panels with three tabs each](docs/screenshots/windows/Classic.png)](docs/screenshots/windows/Classic.png) | [![FileCat Psychedelic theme on Windows, four panels with three tabs each](docs/screenshots/windows/Psychedelic.png)](docs/screenshots/windows/Psychedelic.png) |

| Windows · DOS Commander | macOS · Classic Dark |
|---|---|
| [![FileCat DOS Commander theme on Windows, four panels with three tabs each](docs/screenshots/windows/DosCommander.png)](docs/screenshots/windows/DosCommander.png) | [![FileCat Classic Dark theme on macOS, four panels with three tabs each](docs/screenshots/macos/ClassicDark.png)](docs/screenshots/macos/ClassicDark.png) |

### More themes and platform views

[Windows Classic Dark](docs/screenshots/windows/WorkspaceSelected-20261030.png) is shown in the workspace image
above. Classic, Psychedelic, DOS Commander and macOS Classic Dark are shown immediately above.

| Windows · Cyberpunk | Windows · Steampunk |
|---|---|
| [![FileCat Cyberpunk theme on Windows, four panels with three tabs each](docs/screenshots/windows/Cyberpunk.png)](docs/screenshots/windows/Cyberpunk.png) | [![FileCat Steampunk theme on Windows, four panels with three tabs each](docs/screenshots/windows/Steampunk.png)](docs/screenshots/windows/Steampunk.png) |

| Windows · High Contrast | Ubuntu · Classic Dark |
|---|---|
| [![FileCat High Contrast theme on Windows, four panels with three tabs each](docs/screenshots/windows/HighContrast.png)](docs/screenshots/windows/HighContrast.png) | [![FileCat Classic Dark theme on Ubuntu, four panels with three tabs each](docs/screenshots/ubuntu/ClassicDark.png)](docs/screenshots/ubuntu/ClassicDark.png) |

These off-screen captures show FileCat's MainWindow rendered from development source on the
named operating systems. The capture records document the original gallery, the updated Steampunk
header, and the Terminal showcase. [Original gallery](docs/screenshots/CAPTURE-2026-10-29.md) ·
[Steampunk capture](docs/screenshots/CAPTURE-2026-11-02-STEAMPUNK.md) ·
[Terminal capture](docs/screenshots/CAPTURE-2026-11-30-TERMINAL.md)

## Platforms

In 1.2.0, **Windows 11 x64 is stable**, and Windows 10 version 1607 or later on x64 is supported.
Preview builds from the same source cover Windows 11 ARM64 and macOS 26+ on Apple silicon. The Windows
packages are code-signed. The macOS app uses ad-hoc signing without notarization
([code signing policy](docs/DOWNLOAD.md#code-signing-policy)).

- **Signed APT** provides FileCat and filecat-tui for Debian 13, Ubuntu 24.04 and 26.04 LTS,
  Linux Mint 22.x and 27 Cinnamon, Kubuntu 26.04.1 LTS, Pop!_OS 26.04 LTS, Zorin OS 18.2 Core,
  MX Linux 25.4 AHS and LMDE 7 on amd64. Ubuntu 26.04 LTS also has ARM64 packages.
- **Signed pacman** provides the desktop app for Arch Linux, CachyOS, EndeavourOS and Manjaro Stable on x86_64.
  The [download guide](docs/DOWNLOAD.md#install-on-arch-linux) lists the tested KDE Plasma setups.
- **Signed DNF** provides both apps for Fedora 45 Workstation and KDE Plasma and was verified on Fedora 44 KDE Plasma, all on x86_64.
- **[Signed zypper](#install-on-opensuse-tumbleweed)** provides both apps for openSUSE Tumbleweed and was verified on Leap 16.1, both on x86_64.
- **Nix flake** provides the desktop app for NixOS 26.11 on x86_64.

See the [FileCat 1.2.0 release notes](https://www.filecat.eu/releases/1.2.0/#known-limitations) for limits on Btrfs and Linux ARM64.

The x64 installer accepts Windows 10 version 1607 or later, and Windows Server 2016 or later with
Desktop Experience, which it does not check. Windows 10 22H2 and Windows Server 2016 were each tried
in a virtual machine; Windows Server 2019, 2022 and 2025 have not been tried. The 1.0.0 x64 installer
refused Windows 10. The ARM64 installer needs Windows 11.
Windows provides MTP, Registry and native Shell actions. The Unix builds use their own trash,
permission, keyring and device-authorization paths. See [what works where](docs/CAPABILITIES.md)
for differences by platform and location.

On Windows or Linux x64, [install filecat-tui with mise](docs/DOWNLOAD.md#install-with-mise-on-windows-or-linux-x64)
to get new terminal releases from FileCat.eu.

On Fedora 45 or the verified Fedora 44 KDE Plasma setup, install FileCat and filecat-tui from the
[signed DNF repository](docs/DOWNLOAD.md#install-on-fedora); later releases arrive through `sudo dnf upgrade`.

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

### Install on openSUSE Tumbleweed

The signed FileCat.eu Tumbleweed repository also works on **openSUSE Leap 16.1 x86_64** with Leap's own
repositories for dependencies. Both apps passed a clean install and an upgrade from locally signed 1.1.1 test RPMs
on Tumbleweed 20261222 (KDE Plasma Wayland) and Leap 16.1 (KDE Plasma X11), both with Btrfs and SELinux enforcing.

```sh
sudo zypper addrepo https://www.filecat.eu/opensuse/filecat.repo
sudo zypper refresh filecat-tumbleweed
```

Trust the archive key when zypper shows fingerprint `7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41`.
Install both apps with `sudo zypper install --from filecat-tumbleweed filecat filecat-tui`.
To upgrade them, run `sudo zypper update --repo filecat-tumbleweed filecat filecat-tui`.
[Tumbleweed guide](https://www.filecat.eu/opensuse/) · [Btrfs limits](https://www.filecat.eu/releases/1.2.0/#known-limitations)

## Development and validation

FileCat keeps you oriented as routine file work grows into a deeper investigation. It is built
with **C# · .NET 10 · Avalonia 12** and is **MIT-licensed**.

AI helps build FileCat and helps question it. Security reviews probe trust boundaries; QA tests
exercise failures and interruptions; UX/UI reviews challenge awkward paths and unclear results.
Findings are checked with automated tests and native platform runs. People decide what ships;
the [1.2.0 release plan](docs/release/1.2.0/FILECAT_1_2_0_RELEASE_PLAN.md) records how this release is
qualified, and the [1.0.0 release dashboard](docs/release/1.0.0/FILECAT_1_0_RELEASE_EXECUTION_REPORT.md)
the first release's gates.

Contributors can run the full solution suite from the repository root:

```sh
dotnet test FileCat.slnx
```

Local package scripts, dependency-lock updates, SBOMs and the pinned AppImage runtime are
covered in the [developer build guide](docs/BUILDING.md).

## Documentation

- [Downloads and package choices](docs/DOWNLOAD.md) — packages, verification, removal and code signing
- [What works where](docs/CAPABILITIES.md) — supported platforms, locations and actions
- [Create a file list](docs/CREATE_FILE_LIST.md) — reusable formats, fields and output choices
- [Privacy policy](docs/PRIVACY.md)
- [Third-party notices](THIRD-PARTY-NOTICES.md)
- [Security policy and vulnerability reporting](SECURITY.md)
