# Unreleased changes

## Windows 10

The x64 installer installs FileCat on Windows 10 version 1607 or later, and on
Windows Server 2016 or later. The 1.0.0 installer accepted only Windows 11 and
Windows Server 2016; on Windows 10 it stopped with "FileCat Setup requires
Windows 11 or Windows Server 2016 (x64)." Its portable ZIP has no such check and
runs on Windows 10.

On Windows 10, editing a file inside an archive or on a server failed with "The
process cannot access the file because it is being used by another process", and
so did saving a copy of such an edit. Windows 10 refuses to rename a file into a
folder that a program holds open with the right to delete it, and FileCat holds
its private edit folders that way. For a rename within one folder, FileCat now
leaves the folder unnamed, which Windows 10 allows, after checking that the
folder holds the file's only name.

On Windows 10, NTFS compression and EFS changes still need Windows 11, and
FileCat says so. Windows older than 10 version 1607 is refused before Setup
starts. The ARM64 installer still needs Windows 11: Windows 10 on ARM cannot run
x64 programs.

## The first window fits small screens

On its first start, with no saved window position, FileCat opened at 1280 × 800
pixels in the middle of the screen. Where less room was left above the taskbar,
such as the 728 pixels of a 1366 × 768 laptop, the title bar was above the
screen and the function key bar behind the taskbar. That window is now sized to
fit there with its title bar and borders, and centred. Saved positions were
already fitted to the screen.

## Terminal theme

Choose **View → Theme… → Terminal** or select **Terminal** under **Settings →
Appearance**. Terminal uses the Lean ANSI palette with charcoal panels,
muted blue for directory names and the prompt, a gray reverse-video file
cursor, and square F1–F12 keycaps.
It works with the existing FileCat layouts, commands, and viewers. System high
contrast takes priority.

FileCat saves `Terminal` as the theme ID in the existing schema 1 settings file.
Older builds open that file using their System light, dark, or high-contrast
appearance. Their theme picker and Settings show System for that saved ID.
Confirming the selection can save the displayed choice in its place.

Appearance and combined appearance-and-workspace transfers keep their V1
formats. An older build rejects either packet if it contains the `Terminal`
theme ID, before applying any settings or workspace changes.

## Accented names in ZIP and RAR 4 archives

ZIP members whose names are not marked as UTF-8, and RAR 4 members without
RAR's Unicode name, keep their accented letters. Archivers store such names
in a DOS code page: "Pojistné podmínky.pdf" becomes `50 6F … 6E 82 20 … 6D A1
6E …` in CP437. FileCat read those bytes as UTF-8, so the listing showed the
replacement character for each accented letter. Copying such a member out
gave the copy the damaged name on disk.

A name that is valid UTF-8 is still read as UTF-8, as archives made on macOS
and Linux store it. Any other name is read in the OEM code page of your
regional format: CP852 for Czech, CP437 for English. Windows Explorer and
7-Zip do the same with the system's code page. Names marked as UTF-8 do not
change. Files already copied out with damaged names keep them; copy them
out again.

Where FileCat rebuilds such a ZIP itself to add or change members, the
members it keeps keep their names; that rebuild used to store the
replacement characters in them.

## Password-protected ZIP archives

FileCat opens ZIP members protected by a password, with classic ZIP
encryption (ZipCrypto) or WinZip AES (128, 192 or 256 bits). Entering such an
archive lists its names as before, under a note; Reread (Ctrl+R) asks for the
password, and a wrong one asks again. The members then view, copy out and open
like any others, each checked against its CRC or AES authentication code.
FileCat keeps the password only while a tab, operation or viewer uses the
archive, never saves it, and clears it when the last of them lets go.

The format does not record how a password with accented letters was encoded,
so FileCat tries UTF-8 and the code pages of your regional format, Windows-1252
and IBM 437, and keeps the one that opens a member. Creating or changing
encrypted ZIPs is not supported: such an archive stays read-only. Members using
PKWARE strong encryption, or a compression method other than stored or Deflate,
say so and stay closed. Where FileCat cannot identify the archive file (a drive
without file IDs), it asks you to extract the archive to a local folder first.

A RAR 5 member opened without the archive's password now says to Reread the
archive to enter it, instead of claiming that FileCat never asks for passwords.

## Numpad keys in filecat-tui

In terminals with the kitty keyboard protocol, such as Windows Terminal 1.25.2733 and later, numpad Enter typed an
unwanted character, shown as `\u{E046}`, instead of running a command, accepting a review or submitting a password. Every
numpad key now does what the same key on the main keyboard does, so 1 to 9 on the numpad open hotlist folders too. The
Menu key opens the Actions menu in terminals that pass it on; Windows Terminal opens its own menu. Pause and the media and
volume keys type nothing.

Also fixed:

- Numpad 5 with NumLock off could end filecat-tui.
- In those terminals, characters typed with a dead key or an input method were lost.
- On Linux and macOS, in terminals without that protocol, some numpad keys did nothing or acted as another key.

## filecat-tui's elevated session on Fedora

- Fedora: `sudo filecat-tui-admin` starts the read-only elevated session after installing the RPM, as it does with the
  `.deb`. In 1.2.0 it needed the full path, `/opt/filecat-tui/filecat-tui-admin`.

## An always-open command line in filecat-tui

filecat-tui can keep a command line open under the panels, so a command no longer needs `;` first. It is off by default.
To turn it on, choose **Command line: always open** in the Actions menu, or set `"commandLineAlwaysOpen": true` in
`terminal-commands.json`. While it is on:

- What you type goes into the line, and Enter runs it in the active folder. FileCat then waits for a key, so you can read
  the output; `"waitAfterCommand": false` turns that wait off.
- Letters no longer act as commands. Press Ctrl+G, then the letter, then Enter: Ctrl+G, D, Enter shows disk usage.
- On an empty line, Space, `+`, `-`, `*`, `?` and `!` work as before, and `:` opens the Actions menu.
- Ctrl+P and Ctrl+N bring back earlier commands. FileCat forgets them when it exits.

With the setting on or off:

- `cd folder` on the command line moves the active panel. Before, it had no visible effect.
- The Actions menu also lists the panel commands on letters and signs, and Ctrl+G opens it, as Shift+F10 does.

FileCat 1.2.0 does not know the new setting. If it uses the same settings folder, it reports `terminal-commands.json` and
ignores the whole file, so opening files with Enter is off there.

## EFS on other Windows editions and versions

FileCat changes EFS protection on Windows 11 Pro, Enterprise and Education. On other editions, such as Home, Pro for
Workstations and Enterprise Evaluation, and on Windows 10, **EFS protection…** and **Back up EFS key…** were missing from
**File → Inspect** and from command search. They are now shown there, dimmed, with the reason.

## Removable drives on Fedora and Arch Linux

**Computer** now lists removable drives on Fedora, Arch and other systems that mount them in `/run/media`.

## The column-profile limit with a screen reader

In Settings → Columns, New and Duplicate lead straight to naming the new profile. When it is the tenth and last one, a
screen reader now reads "Maximum profiles reached (10)." together with that name.

## FileCat as a Flatpak (preview)

FileCat's desktop app is also available as a Flatpak for x86_64 Linux, from FileCat's own signed repository. It needs a
small service on the system itself, the package `filecat-flatpak-bridge`, which keeps two FileCats from changing the same
files at once. The package is in FileCat's APT, DNF and pacman repositories; on NixOS it is the option
`programs.filecat.flatpakBridge.enable` of FileCat's module. Without the service FileCat does not start, and says what to
install. It also needs Linux 6.5 or later. [How to install both](https://www.filecat.eu/flatpak/)

It differs from FileCat's other Linux packages:

- **A profile of its own.** Settings, history and saved passwords are in `~/.var/app/eu.filecat.FileCat`. Those of the other
  packages stay as they are.
- **Files.** It shows all your files, disks and open shares. `/usr`, `/etc` and a few other folders are the Flatpak's own,
  and a note there says so.
- **Programs.** It cannot start your system's programs, so terminals, the command line, your own tools and external editors
  are off and say why. Open, Open with… and Reveal go through your desktop, which asks which program to use the first few
  times for each kind of file.
- **Archives.** It writes ZIP archives only. It reads the same ones as the other packages.
- **Not available:** owners, groups and changing permissions, and recovery from drives and disks. Recovery from disk images
  works.
- **Saved server passwords.** A server's folder that was open last time connects when you first use it.

## First start on Windows

On a Windows 11 PC that had never run FileCat, the first start took up to a minute or more before the window appeared. Windows
checks each program file that is new to the PC when it is first loaded, one after another.

- **Setup** now has Windows check FileCat's files before its last page, many at a time. This takes about 20 seconds, and two
  minutes at most. In a test VM the first window then appeared within 2 seconds, instead of 29 to 81. Setup changes no
  security setting. After the next restart of Windows the files are checked once more: the first start then took 4 to
  26 seconds there, and after a second restart 2 to 3.
- **The portable ZIP** has the files checked side by side while it starts. In the same VM the first window appeared after 7 to
  28 seconds, instead of 46 and 72.

## The viewer

- A viewer (F3) whose file is still loading no longer takes the keyboard from the window you have gone back to. Before, Esc
  pressed there could close the viewer.
- Find (F7) and the checksums (Ctrl+K) keep the keyboard when you open them before the file has loaded or while it is refreshed
  (F5). Only a picture or a PDF, which has no Find, still takes it from there.
- After a refresh, the checksum panel could say "Computing…" for good, or show the checksum of the file's earlier content.
  Opened again after Space or Backspace to another picture, it still named the first one. Both are fixed.

## Startup times in the diagnostics log

Each start of FileCat now adds one line to its diagnostics log: how many milliseconds after the process was created it
passed its launch checks, started the window system, opened its settings, showed the window and drew the panels.

## Saving to servers over SFTP

Before FileCat saves an edited file to a server, it checks that every folder above the file is an ordinary folder and not a
link. Until now it read the whole list of files in each of them, several times for every save. It now asks an OpenSSH server,
which most Linux servers use for SFTP, about each folder instead.

- Files in the folders further up no longer slow a save down. With 10,000 of them in one, a save to a test server took
  24 seconds and now takes less than one. FileCat still reads the list of the folder that holds the file.
- Saving is quicker over a slow connection. With 50 ms for each round trip to the server and a file eight folders deep, a save
  took 18 seconds and now takes 5.
- Saving also works where your account may pass through a folder above but not list it, as `/home` is set up on some servers.
- filecat-tui makes this check for each file it copies or moves into a server folder, so that is faster too. Over the same
  connection, copying 10 small files into a folder seven levels deep took 68 seconds and now takes 14.

Nothing changes with FTP, which has no such request, or with other SFTP servers, some of which answer for the folder that a
link leads to.

## Locked keyrings and saved server passwords

On Linux and macOS, FileCat keeps server passwords and key passphrases in the desktop keyring or the keychain.

- With a server's folder open from last time and the keyring locked, FileCat brought up the unlock prompt as it started.
  It now waits until you use that panel, for example with Reread (Ctrl+R). With the keyring unlocked, the panel still
  connects by itself.
- After you cancelled the unlock prompt, FileCat asked for the password without saying why. It now says that the keyring
  is locked, and notes it in the diagnostics log.
- A button pressed by a screen reader or by voice control now counts as starting to work, like a key or a click: before,
  Connect pressed that way could leave the panel at "Not connected yet".

## Moving into an archive in filecat-tui

With the rule Replace, F6 into an archive asks for the words "move and replace",
but the field took only eight characters, so such a move could not be started.
It can now.

## Changed

FileCat reads your own command titles and key-bar labels, `lang/<culture>.json`,
from its settings folder and no longer from beside the executable. If you use
such a file, copy its `lang` folder there: to `%APPDATA%\FileCat` on Windows,
`~/.config/FileCat` on Linux, `~/Library/Application Support/FileCat` on macOS,
or `Data` in a portable copy. An administrator window shows FileCat's own labels.

"Review marked items…" is now `Ctrl+Shift+M`. It was `Ctrl+Alt+M`, which types a
character on several keyboard layouts. A shortcut that you chose yourself stays.

Menus name keys as the rest of FileCat does: "Alt+Enter" and "Ctrl+PgUp", not
"Alt+Return" and "Ctrl+PageUp", and on macOS words instead of signs.

An input method, as for Chinese, Japanese and Korean, can be used in the quick
search of the file list. What you are composing stands underlined behind the
typed text, and only the finished text is searched for. Esc drops it.

On macOS the application menu starts with "About FileCat" and "Settings…". Until
now it offered "About Avalonia", the window of the library that draws FileCat's
interface.

When FileCat cannot start on Windows, it says why in a message box, now also
when it was started from the desktop or the Start menu.

On Linux, Hebrew text is drawn with Noto Sans Hebrew, DejaVu Sans, Liberation
Sans or FreeSans, the first of them that is installed. Before, the system chose
the font. The packages for Debian, Ubuntu, Fedora and Arch Linux suggest fonts
for Hebrew and Chinese; none is installed without your asking.

filecat-tui writes counts, sizes, dates and times in your regional format. In
columns a date keeps its form, for example 2026-12-24.

filecat-tui no longer cuts a warning, a question or a long title at the end of
its row: it goes on in the rows below. A note that finds no more rows ends with
"...".

`FILECAT_RTL=reorder` tells filecat-tui that your terminal shows the letters of
a row in the order in which they are sent, so that FileCat itself puts Hebrew
and Arabic names in order. With `FILECAT_RTL=escape` it shows such names
escaped. Without the variable FileCat decides by the terminal, as before.

In GNOME Terminal and other terminals that are built on VTE, filecat-tui showed
names in right-to-left scripts such as Hebrew backwards. They read in order now.

In FileCat's windows a name in a right-to-left script such as Hebrew or Arabic
no longer changes the order of the words around it. What you copy or save holds
none of the invisible marks that do this.

The search for commands ignores accents: `resume` finds a label `Résumé` that
you gave a command.

Many messages are worded anew. A count has a form of its own for one and for
several: "1 folder could not be read", "5 folders could not be read". Questions
before moving or deleting name the items after a colon: "Delete permanently: 3
files? This cannot be undone." Names stand between “ and ”.

An error that the system reports follows FileCat's own sentence, with the
system's number: "The item was not found. System message: “…” (Windows error 2)."
