# Terminal UI capture · 2026-12-10

The five PNGs in [`terminal/`](terminal/) show filecat-tui, FileCat's terminal UI, as the README presents it. Each is
the real screen of the program, run in a pseudo-terminal of 120 columns by 32 rows and read cell by cell with the pyte
terminal emulator; [`eng/Screenshots/render-terminal.py`](../../eng/Screenshots/render-terminal.py) then drew those
cells, with their colors and attributes, as a terminal window. No screen was edited.

| Evidence | Value |
| --- | --- |
| Source | `claude/release-1-1-0` at `5bd69120d150b7e3d0dbd30e87626ea7c8417cba` |
| Build | `dotnet publish src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj -c Release -r linux-x64 --self-contained true -p:FileCatHumanCheck=true -p:Version=1.1.0 -p:VersionPrefix=1.1.0 -p:StartupHookSupport=false` |
| `filecat-tui --version` | `filecat-tui 1.1.0+5bd69120d150b7e3d0dbd30e87626ea7c8417cba (Terminal.Gui 2.6.0 / ANSI) - human-check build, not a release` |
| `filecat-tui` SHA-256 | `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927` |
| `FileCat.Terminal.dll` SHA-256 | `29dddf105b006471dc7a15c8829b98b72371ab73bd3fd004b8bc8d333c6816f5` |
| Host | Ubuntu 24.04.4 LTS under WSL 2 (kernel 6.18.58.1-microsoft-standard-WSL2) on Windows 11 x64 |
| Screen parser | pyte 0.8.2 and wcwidth 0.9.5, from [`requirements-pty.txt`](../../eng/TerminalHostComparison/requirements-pty.txt) with `--require-hashes` |
| `eng/Screenshots/capture-terminal.py` SHA-256 | `afd2b406f061c2937651929874239143ac9580a9fde1b6bef6e0718dda051828` |
| `eng/Screenshots/render-terminal.py` SHA-256 | `485bc1b08049a7354f95f70cc3dbecfd0b1af2529b72e38e7a683a644d91ddef` |
| Renderer | Python 3.13.13 and Pillow 12.2.0 on Windows; DejaVu Sans Mono 2.37 (`fonts-dejavu-core` 2.37-8 from the same Ubuntu: regular `c805f9436dbc268644c1d9584f01a601a653e028e08fd74b9b949f6cf8304d88`, bold `3a3c502eeff669a231549e80df9f7c49de109bafe303170409e905d0b31a38fe`) at 16 px, cells of 10 × 20 px |

| PNG (1228 × 702) | Shows | SHA-256 |
| --- | --- | --- |
| `filecat-tui-panels.png` | The panels: Projects active, `build.log` and `report-q3.pdf` marked, the cursor on `release-notes.md`, Backup the target | `542aa0b570eff083706f48d9af8576d1dc94951a31298400cd75014b16525c08` |
| `filecat-tui-copy-review.png` | F5 on the two marked files: the copy review before Start | `38d0c0f427ae8000122831e4debfddef0048765d68423b483c101b11e85cdc2a` |
| `filecat-tui-viewer.png` | F3 on `release-notes.md`: the read-only text view | `c5e004b688190377d4809efc54dffa946af9084bb5612c00f00eead7ca6dad00` |
| `filecat-tui-disk-usage.png` | D on Projects: Disk usage after its scan | `aea7f6de863148ed5bf3449218f162211465f1e39a5909c22f87a3c87f2a1c5a` |
| `filecat-tui-help.png` | F1: the key atlas | `e51b6b62793f9af01f29430e54c19926698bb41e401ed8c1d3e96d28020b49a6` |

## The session

- **The human-check build.** It differs from the release build only at the start: it keeps its machine launch guard
  in the account's own home instead of the installed `/run/lock` endpoints, shows the legacy-process census as advice,
  and says so in `--version` and `--help`. The panels, reviews, viewer, Disk usage and Help are the release code. It
  let the capture run without changing the host's `/run/lock`.
- **Synthetic files only.** `capture-terminal.py` creates `/tmp/demo` (Projects with 18 items, Backup with 8, about
  50 MB of generated content with fixed times) and an empty home folder, and removes them afterwards. No user files.
- **No account name.** The program ran in an unprivileged user namespace (`unshare --user --map-user=4242
  --map-group=4242`), so the status line shows the files' owner as `4242:4242`, an ID without a name. Nothing else
  changes inside the namespace: the same processes, files and terminal.
- **A terminal that answers.** The script answers what a real terminal answers: the cursor position, DA1, DECRQM for
  modes 7 and 2027, and OSC 10 and 11 with the foreground `#d3d7cf` and background `#1e1e1e` that the renderer then
  uses. `TERM=xterm-256color`, `LANG=C.UTF-8`, and `LS_COLORS` from Ubuntu's `dircolors -b` (coreutils 9.4), as an
  Ubuntu shell sets it. The default theme draws with the terminal's own colors, so the renderer chose them: GNOME
  Terminal's Tango palette, with bold text in the eight basic colors drawn bright, as xterm does.
- **What the renderer draws itself.** Box-drawing lines and the block and shade characters (Disk usage's bars) are
  drawn as shapes, so lines join from cell to cell; a light shade is a 25 percent mix of the foreground into the
  background. Every other character is DejaVu Sans Mono's glyph. The window frame and its title are the renderer's.
  The terminal's own cursor is not drawn: filecat-tui marks the focused row itself.

## Commands

In WSL, from the source above (pyte installed into `~/fc-readme-tui/pty-lib` with
`pip install --target … --require-hashes -r eng/TerminalHostComparison/requirements-pty.txt`):

```sh
dotnet publish src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj -c Release -r linux-x64 \
  --self-contained true -p:FileCatHumanCheck=true -p:Version=1.1.0 -p:VersionPrefix=1.1.0 \
  -p:StartupHookSupport=false -o ~/fc-readme-tui/pub
unshare --user --map-user=4242 --map-group=4242 env FILECAT_PYTE_PATH=~/fc-readme-tui/pty-lib \
  python3 eng/Screenshots/capture-terminal.py ~/fc-readme-tui/pub/filecat-tui ~/fc-readme-tui/final
```

Then, for each screen (on Windows here; the fonts copied from `/usr/share/fonts/truetype/dejavu`):

```sh
python eng/Screenshots/render-terminal.py final/01-panels.json docs/screenshots/terminal/filecat-tui-panels.png \
  --title "filecat-tui — /tmp/demo" --font DejaVuSansMono.ttf --bold DejaVuSansMono-Bold.ttf
```

with `02-copy-review`, `03-viewer`, `04-disk-usage` and `05-help` for the other four. The capture also wrote the
Actions menu filtered by "copy" and Operations after the copy ran (`06-actions`, `07-operations`), which the README
does not use. A repeated capture differs only in `notes-backup.tar.gz`'s size, since gzip records the time it ran.
