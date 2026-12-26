# Terminal gallery capture · 2026-11-30

The [Terminal gallery PNG](windows/Terminal.png) is an off-screen Skia render
of FileCat's MainWindow on Windows 11 26H2 x64, build 26320.10022. The render
scale was 1 and the resolved list typeface was Cascadia Mono. It shows the
Lean ANSI palette with charcoal panels, blue directory names and prompt,
and a gray reverse-video file cursor.

| Evidence | Value |
| --- | --- |
| Source | Terminal with the Lean ANSI palette at base revision `949f74b0f0b9874f5138cf2bb9002cd057830717` |
| Rendered `FileCat.dll` SHA-256 | `33bb52c28895460adfa756fb0954678c12b74f5449818fda35eebc5c9ec753ef` |
| `eng/Screenshots/prepare-showcase.py` SHA-256 | `b14f9004594d3672e8880313cfdc8965cba27cb4581e67289d53cea0173e2043` |
| PNG | 1600 × 960, SHA-256 `88e1201133ca98ac84d5f8a8a952b8a5c471e9fb2372e00a73e910b68c84db36` |

The showcase generator created 56 synthetic files and a 2 × 2 workspace with
three tabs per pane. Projects is active, Documents is the target,
`Architecture.md` has the cursor, and `Project notes.txt` is marked. FileCat
wrote the gallery PNG directly.

The Lean ANSI captures are in `.tmp/tui-theme-captures/20261130-lean-ansi`. The
720 × 540 view puts the cursor on the marked file and shows both scrollbars.
The 640 × 480 view shows the key bar at minimum window width. The other
captures show the copy review, Settings, About, and the View menu.

Use the owned showcase fixture and pass its Projects and Documents paths as
`$left` and `$right`. The overview uses the generated `$workspace` file.

```powershell
dotnet run --project eng/Screenshots -c Release -- "$shot/overview" $left $right --workspace $workspace --themes Terminal --size 1600x960 --focus 'Architecture.md' --mark 'Project notes.txt'
dotnet run --project eng/Screenshots -c Release -- "$shot/narrow" $left $right --themes Terminal --size 720x540 --focus 'Project notes.txt' --mark 'Project notes.txt'
```

## Lean ANSI validation

The Windows Release solution build succeeded. The file lists, cursor, marks,
command prompt, and key bar matched the approved 1320 × 546 preview pixel for
pixel in the Terminal build.

The same assembly passed 77 focused App tests and seven Skia rendering
tests. Reports are `TerminalLeanAnsiApp.trx` and `TerminalLeanAnsiRendering.trx`
in their respective projects' `TestResults` directories.

## Slate-blue revision validation

The earlier slate-blue build had SHA-256
`d013e33ab826626aa59ab1a46185935968d0b77b3e18e102cf507dd3ee4a5dd8`.
Its captures are in `.tmp/tui-theme-captures/20261130-final`. The build passed 77
focused App tests and six Skia rendering tests. These cover live theme
switching, dialog contrast, key-label trimming at minimum width, and moving
the cursor onto a marked row whose text has already rendered. Reports are
`TerminalVisualFinalApp.trx` and `TerminalVisualFinalRendering.trx` under their
respective projects' `TestResults` directories.

## Initial theme validation

These results cover the initial Terminal build. Its `FileCat.dll` had SHA-256
`6467b547161fe90ab495601d077ec5a1dd54dbca9c55097b466272cda5d8233d`.
The initial captures are in `.tmp/tui-theme-captures/20261130` and include
Classic Dark and DOS Commander comparisons, text and hex viewers, the copy
review, permanent-delete confirmation, Settings, About, the View menu, and a
toolbar tooltip.

### Windows native source-build checks

The initial build ran in the disposable Windows 11 25H2 x64 desktop
(build 26200) with an isolated profile. UI Automation found four visible
`*.*` filter fields after pointer-driven panel creation. The keyboard journey
confirmed Terminal in About on first launch, previewed and canceled the picker,
kept Terminal with Enter, discarded a Settings draft, and confirmed the saved
choice after restart. Both journeys ran at medium integrity. The three
administrator transfer cases ran at high integrity and passed with zero skips.

The receipts and original native PNGs are retained under `.tmp/tui-theme-native`.

| Receipt | SHA-256 |
| --- | --- |
| `TerminalPanelFinal-df3c33bf088b4c52a5151fa2894cfd1f/panel-final.json` | `bb1f442bb35685edbae8117ce8144b4a769a4bb2a192c76cd0642e3c7e977df9` |
| `TerminalJourney-a78832a009d3415fbe551c3a8f3fd173/result.txt` | `b45d4a43dbc7906432f0f8522adc9c146d125047f1458a56e38c49e6534b4b62` |
| `TerminalHigh-510789df53294525a6310503837f2140/high-rerun.xml` | `52973356af3623962c4ee793c610dc108b9cc03572b1cb94ae815e90ad27bf8c` |

### Ubuntu WSL headless check

On Ubuntu 24.04 x64 in WSL, Cascadia Mono was absent and the Skia filename
test resolved DejaVu Sans Mono at scale 1. The shaped names rendered at both
tested sizes and kept the provider's identity in accessibility details and
clipboard text. All 33 command and Unix terminal shell-selection tests and
26 focused App tests passed. The XML reports are in
`.tmp/tui-theme-captures/20261130`.

### Windows Release test runs

| Suite | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 3,927 | 328 | 0 |
| Rendering | 989 | 11 | 0 |
| Core | 11,176 | 1,439 | 0 |

Core used the standard project output for the archive worker. Rendering ran
from an uncompressed workspace directory with a separate temporary directory
for its protected-path and NTFS allocation fixtures. The TRX files are under
each test project's `TestResults` directory.
