<!--
The website's home page: eng/website/build_site.py renders it as https://www.filecat.eu/.
Its text is drawn from README.md. Link only pages and pictures of the website, never repository files or GitHub.
A picture's address /screenshots/X is copied from docs/screenshots/X.
The site builder replaces the release and contact paragraphs and video directives across the home and terminal pages:
- {{release}}: Windows x64 downloads from the latest stable release, plus the newest release notice and links to the
  release and download pages. Before the first release, this shows a preparation notice;
- {{contact}}: the contact line, with the address that SECURITY.md and docs/PRIVACY.md give.
- {{video1}}, {{video2}}, {{video3}}: local MP4, poster and caption assets when present.
-->

# FileCat — a free multi-panel file manager for Windows, Linux and macOS

Open folders side by side, switch between locations with tabs, and browse archives from the same window.
Review where files will go before you copy or move them.

For Windows x64, choose a signed installer or a portable ZIP. On Linux, native packages include
[signed pacman installs for Arch Linux and CachyOS](/arch/). macOS builds are available as previews.

{{release}}

[Linux and macOS downloads](/download/) · [Terminal edition](/filecat-tui/) · [Support](/support/)

On Windows x64, [install the desktop app with Scoop](/download/#install-with-scoop-on-windows-x64).
For the terminal, [install filecat-tui with mise](/download/#install-with-mise-on-windows-or-linux-x64) on Windows or Linux x64.

[![FileCat on Windows: Architecture.md selected in Projects, Documents marked as the target, four panels with three tabs each](/screenshots/windows/WorkspaceSelected-20261030.png)](/screenshots/windows/WorkspaceSelected-20261030.png)

*FileCat on Windows, with four panels and twelve tabs. This screenshot was rendered from development source.*

## Watch everyday file work

This short Windows demo shows two panels and tabs, a copy review, file organization, and Undo. It is a silent screen recording with English action captions.

{{video1}}

## Why FileCat

| When you need to… | FileCat gives you… |
|---|---|
| Keep several places in view | Dockable panels, tabs, bookmarks, named workspaces and an explicit source and destination for each operation. |
| Get a large job done without losing track | Per-drive queues, progress and results for individual items, a durable job journal, and a review of work interrupted by a crash. |
| Rescue deleted files | Read-only NTFS, FAT and exFAT scans of disks or images, lost-partition search, evidence-based recovery states and partial-byte reporting. |
| Understand a file before acting | Built-in text, hex, picture, page and structured-info viewers; checksums and signatures; streams, attributes and file-system details. |
| Work outside a local folder | Archives, SMB, SFTP, FTPS, FTP, and Windows phones and cameras, with each location's supported actions explained in the interface. |
| Work over SSH or without a desktop | filecat-tui: two panels in a terminal, with the same reviews, jobs, archives and servers as the desktop app. |

Recovery scans are read-only to FileCat, but a mounted file system may still write its own metadata. Use a disk image or read-only protection when the source must stay byte-identical; recovery cannot guarantee every file.

## Watch advanced workflows

See four panels and tabs, file inspection, archives, SFTP, disk usage, and reviewed Update and Mirror operations across Windows, Ubuntu, and macOS.

{{video2}}

## FileCat in a terminal

[**filecat-tui**](/filecat-tui/) is FileCat for terminals: two keyboard-driven panels on the same engine as the desktop app, sharing
its settings, workspaces and job journals. It runs in Windows Terminal or another console with virtual-terminal
support, and in Linux and macOS terminals, also over SSH and inside tmux, with no graphical session. It ships as a
Setup and a console ZIP for Windows x64 and ARM64, `.deb` packages, an RPM and server tarballs for Linux, and an
archive for macOS. It refuses to start as administrator or root, apart from its read-only elevated session.

Ubuntu amd64 users can also try the [signed, strictly confined Snap preview](/snap/). Close other FileCat
windows and terminals before starting it, and install updates manually from FileCat.eu.

[![filecat-tui with two panels: Projects active with two files marked and the cursor on release-notes.md, Backup as the target, and the F-key bar below](/screenshots/terminal/filecat-tui-panels.png)](/screenshots/terminal/filecat-tui-panels.png)

*Projects is active with two files marked; Backup is the target. Names take the terminal's own colors and
`LS_COLORS`.*

- **Panels:** tabs, history, sorting, marks with their total size, a filter, type-ahead jump, full, long and brief
  listings, hidden items, a hotlist of bookmarked folders and `~` for your home folder. The mouse focuses, marks and
  scrolls, and its Back and Forward buttons move through a panel's history where the terminal reports them (Windows
  Terminal does not); it never approves a review.
- **Reviewed file work:** copy (F5), move (F6), rename (F2), new folder (F7), Trash (F8) and permanent deletion
  (Shift+F8, confirmed by typing `delete`). A review shows where everything goes before anything starts; each job then
  appears in Operations (F12) with its journal, and Undo (Ctrl+Z) where supported.
- **Find, compare and synchronize:** Find, compare directories, one-way Synchronize (Update or Mirror), checksums and
  checksum-manifest checks, Bulk Rename and working sets.
- **Look inside:** F3 shows text or hex with less's keys and file facts for programs, APKs, media, images and HTML.
  F4 hands a file to `$VISUAL` or `$EDITOR`, and Ctrl+O opens your shell in the folder.
- **Archives and servers:** browse, view, extract and search archives, and change them through the same confined
  worker as the desktop app. SFTP (also with SSH agent sign-in), FTPS and FTP; a new host key or certificate is
  trusted only when you type `trust`.
- **More tools:** Disk usage in the manner of ncdu, Properties and permissions, deleted-file recovery from disk images,
  and on Windows the Registry and phones and cameras.

[![filecat-tui's copy review: two items from Projects into the literal destination Backup, the mapping of build.log, and Enter/F8 Start, F9 Queue and Esc Cancel](/screenshots/terminal/filecat-tui-copy-review.png)](/screenshots/terminal/filecat-tui-copy-review.png)

*The copy review (F5): where each item goes, before anything starts.*

In a truecolor terminal, choose **Theme…** from the Actions menu (C) to preview a different palette.
[Browse all eight filecat-tui themes](/filecat-tui/#themes).

Pictures, PDF pages and web pages are drawn only by the desktop app, as are the thumbnail grid and more than two
panels; filecat-tui has no update check.

## Make it yours

Choose **View → Theme…** to preview a theme in the desktop app. Press Enter to keep it or Esc to return. Animated
effects can be turned off, and system high contrast takes priority.

**Terminal** uses the Lean ANSI palette with charcoal panels, muted blue for directory names and the prompt, a gray
reverse-video file cursor, and an F1–F12 command strip. Select any picture for its full size.

- **Terminal · Windows** [![FileCat desktop Terminal theme with four charcoal panes, blue directory names and a gray file cursor](/screenshots/windows/Terminal.png)](/screenshots/windows/Terminal.png)
- **Classic · Windows** [![FileCat desktop Classic theme with four light panels and three tabs each](/screenshots/windows/Classic.png)](/screenshots/windows/Classic.png)
- **Classic Dark · macOS** [![FileCat desktop Classic Dark theme on macOS, with four panels and three tabs each](/screenshots/macos/ClassicDark.png)](/screenshots/macos/ClassicDark.png)
- **Classic Dark · Ubuntu** [![FileCat desktop Classic Dark theme on Ubuntu, with four panels and three tabs each](/screenshots/ubuntu/ClassicDark.png)](/screenshots/ubuntu/ClassicDark.png)
- **DOS Commander · Windows** [![FileCat desktop DOS Commander theme with four blue panels and three tabs each](/screenshots/windows/DosCommander.png)](/screenshots/windows/DosCommander.png)
- **High Contrast · Windows** [![FileCat desktop High Contrast theme with four panels and three tabs each](/screenshots/windows/HighContrast.png)](/screenshots/windows/HighContrast.png)
- **Cyberpunk · Windows** [![FileCat desktop Cyberpunk theme with four panels and three tabs each](/screenshots/windows/Cyberpunk.png)](/screenshots/windows/Cyberpunk.png)
- **Psychedelic · Windows** [![FileCat desktop Psychedelic theme with four panels and three tabs each](/screenshots/windows/Psychedelic.png)](/screenshots/windows/Psychedelic.png)
- **Steampunk · Windows** [![FileCat desktop Steampunk theme with four panels and three tabs each](/screenshots/windows/Steampunk.png)](/screenshots/windows/Steampunk.png)

*Windows Classic Dark is the theme of the picture at the top of this page. These are renders of FileCat's main window
from its development source on the named systems, not of installed packages.*

## Platforms

**Windows 11 x64 is stable** and Windows 10 version 1607 or later on x64 is supported. Preview packages cover
Windows 11 ARM64 and macOS 26 or later on Apple silicon. The Windows packages are code-signed. The macOS app is ad-hoc signed without notarization.

- [Signed APT instructions](/download/) cover FileCat and filecat-tui for Debian 13,
  Ubuntu 24.04 and 26.04 LTS, Linux Mint 22.x and 27 Cinnamon, Kubuntu 26.04.1 LTS, and Zorin OS 18.2 Core on amd64.
  Ubuntu 26.04 LTS also has ARM64 packages.
- [Signed pacman](/arch/) provides the desktop app for Arch Linux and CachyOS x86_64. A clean install and upgrade were verified on CachyOS with KDE Plasma Wayland and Btrfs.
- [Signed DNF](/fedora/) provides FileCat and filecat-tui for Fedora 45 Workstation and KDE Plasma on x86_64.
- **NixOS 26.11** uses the FileCat.eu flake for the desktop app on x86_64.

FileCat 1.2.0 also passed install and upgrade checks on MX Linux 25.4 AHS, LMDE 7, openSUSE Leap 16.1 and Fedora 44 KDE Plasma.
See [Downloads](/download/) for packages and setup.

See the [release notes](/releases/) for limits on Btrfs and Linux ARM64.

Each release's page lists every file with its size and SHA-256, and FileCat's packed sources, whose SOURCE.txt says
how to build them. FileCat is built with C#, .NET 10 and Avalonia 12, and is MIT-licensed.

AI helps build FileCat and helps question it. Security reviews probe trust boundaries; QA tests exercise failures and
interruptions; UX reviews challenge awkward paths and unclear results. Findings are checked with automated tests and
native platform runs. People decide what ships.

## Privacy and security

FileCat runs on your device. It needs no account and sends no usage analytics; settings, history, job records and logs
stay in your profile. The update check, on by default for new profiles, reads one small file from this website and
never downloads or installs anything. The [privacy policy](/privacy/) says what FileCat keeps and sends, and the
[security policy](/security/) how to report a vulnerability privately.

{{contact}}
