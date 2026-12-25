# Terminal theme gallery · 2026-12-12

The eight `filecat-tui-theme-*.png` screenshots show the built-in palettes in the released
[FileCat 1.1.1 Windows x64 terminal ZIP](https://www.filecat.eu/releases/1.1.1/filecat-tui-1.1.1-win-x64.zip).
The older [ANSI and workflow screenshots](CAPTURE-2026-12-10-TUI.md) remain available.

The capture used the released `filecat-tui.exe` with SHA-256
`df2bf3073f62af7c4c9035e73a54a322275f008b8fef7f7d46c5954bb7dbb1c7`. A 108 × 26 Windows
[pseudo-console](../../eng/TerminalHostComparison/conpty.py) ran the executable separately for each palette
with `--theme NAME --colors truecolor`, a fresh `--data` folder, and synthetic Projects and Backup folders.
Each capture marked `build.log` and `report-q3.pdf` in Projects, then placed the cursor on `release-notes.md`.

The [terminal renderer](../../eng/Screenshots/render-terminal.py) drew the captured cells with DejaVu Sans Mono
at 16 px. The rendered window title names the palette. Each PNG is 1108 × 582 pixels.
