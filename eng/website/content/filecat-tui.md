# filecat-tui, a two-panel terminal file manager

Browse files, work with archives and review copy and move operations from a keyboard-driven terminal.
filecat-tui runs over SSH, in tmux, and in local Windows, Linux and macOS terminals. It shares FileCat's
file operations, workspaces and job journals with the desktop app.

[Download filecat-tui](/download/#the-terminal-ui-filecat-tui) · [Browse terminal themes](#themes)

[![filecat-tui in a terminal showing the Projects and Backup panels with two files marked](/screenshots/terminal/filecat-tui-panels.png)](/screenshots/terminal/filecat-tui-panels.png)

## Watch filecat-tui on a Mac

The terminal demo shows tabs, file reviews, archive browsing, Trash and Undo, and all eight themes. It is a silent screen recording with English action captions.

{{video3}}

## Review a copy before starting it

Open the source folder in one panel and the destination in the other. Mark the files and press F5
to see which items will be copied and where they will go. Start or queue the copy from the review,
then press F12 to see its progress and results in Operations.

[![Copy review showing the destination folder and per-file paths before the copy starts](/screenshots/terminal/filecat-tui-copy-review.png)](/screenshots/terminal/filecat-tui-copy-review.png)

Use F3 to read a file as text or hex, F4 to open it in your editor, and Ctrl+O to open a shell in the
current folder. You can compare directories, search inside archives, or browse an SFTP, FTPS or FTP server.
The [desktop edition](/) also offers picture and PDF previews.

## Install

The Windows x64 and Linux editions are stable: on Linux, Debian 13, Ubuntu 24.04 and 26.04 LTS and Linux Mint 22.x
on amd64, and, with limits that the release notes list, Fedora 45 on x86_64 and Ubuntu 26.04 LTS on ARM64. Windows
ARM64 and macOS on Apple silicon are previews. On Windows, filecat-tui's Setup installs it with Start Menu shortcuts
and can add `filecat-tui` to PATH. On Linux, the Debian packages and the Fedora RPMs set up the launch guard. For
the server tarball, follow the [one-time launch guard instructions](/download/#first-start-the-launch-guard). Run
the app as your regular user.

filecat-tui 1.2.0 also passed install and upgrade checks on MX Linux 25.4 AHS, LMDE 7, openSUSE Leap 16.1 and Fedora 44 KDE Plasma.
See [Downloads](/download/#the-terminal-ui-filecat-tui) for signed packages and setup.

Ubuntu amd64 also has a [signed Snap preview](/snap/) for local file operations.

## Themes

ANSI is the default and uses your terminal's own palette. In a truecolor terminal, open **Actions (C) → Theme…**.
Use the arrow keys to preview a theme, Enter to save it, or Esc to return. System follows the terminal background
and picks High Contrast when the operating system reports it.

These eight captures show the same folders and selections in FileCat 1.1.1 on Windows. Select a screenshot to
open it at full size.

- **Classic** [![Classic theme in filecat-tui with light panels and two files marked](/screenshots/terminal/filecat-tui-theme-classic.png)](/screenshots/terminal/filecat-tui-theme-classic.png)
- **Classic Dark** [![Classic Dark theme in filecat-tui with dark panels and two files marked](/screenshots/terminal/filecat-tui-theme-classic-dark.png)](/screenshots/terminal/filecat-tui-theme-classic-dark.png)
- **DOS Commander** [![DOS Commander theme in filecat-tui showing its blue panels and command bar](/screenshots/terminal/filecat-tui-theme-dos-commander.png)](/screenshots/terminal/filecat-tui-theme-dos-commander.png)
- **Terminal** [![Terminal theme in filecat-tui with charcoal panels and a bright selection cursor](/screenshots/terminal/filecat-tui-theme-terminal.png)](/screenshots/terminal/filecat-tui-theme-terminal.png)
- **Cyberpunk** [![Cyberpunk theme in filecat-tui showing Projects and Backup side by side](/screenshots/terminal/filecat-tui-theme-cyberpunk.png)](/screenshots/terminal/filecat-tui-theme-cyberpunk.png)
- **Psychedelic** [![Psychedelic theme in filecat-tui showing the active and target panels](/screenshots/terminal/filecat-tui-theme-psychedelic.png)](/screenshots/terminal/filecat-tui-theme-psychedelic.png)
- **Steampunk** [![Steampunk theme in filecat-tui showing Projects and Backup side by side](/screenshots/terminal/filecat-tui-theme-steampunk.png)](/screenshots/terminal/filecat-tui-theme-steampunk.png)
- **High Contrast** [![High Contrast theme in filecat-tui with distinct focus and selection indicators](/screenshots/terminal/filecat-tui-theme-high-contrast.png)](/screenshots/terminal/filecat-tui-theme-high-contrast.png)
