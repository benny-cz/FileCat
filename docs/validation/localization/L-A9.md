# L-A9: the screenshot sweep and the terminal scenarios

2026-12-23. Branch `l10n/MR-A2-language-choice`, commit `4f0b4bf33f83bdfd4a9924827f54ac4c5ea010b5`.

## Result

The package is done. Two tools show what a conversion did to the interface, and both ran over the unconverted product, so the
starting numbers of Stage B are known.

- **The desktop sweep** (`tests/FileCat.Screenshots`, mode `sweep`) pictures everything that FileCat's windows show and writes each text down:
  where it stands, whether it is FileCat's wording or data, and whether it is shortened, cut, broken inside a word, outside its window
  or over something else.
- **The terminal scenarios** (`TerminalScenarioCapture`) reach 62 pages by keys and write each page's cells and texts at four sizes.
- **`eng/validation/Invoke-LayoutSweep.ps1`** compares the sweep of a language with the English one, and lists the shown texts that
  still equal a text of the source.
- **The baseline of accessible names** (`tests/FileCat.App.Tests/Baseline/automation-names.txt`) holds what a screen reader is told today.

The product changes in one point that no user sees: the controls that draw their own text can say what they drew.

## The four runs

Windows 11 x64, 24 processors, without an administrator's rights, nothing else running.

| Run | Result | Time | Texts | FileCat's wording without brackets |
|---|---|---:|---:|---:|
| `SHOTS en` | 276 pictures, 0 failed | 109 s | 57,835 | 22,581 |
| `SHOTS qps-ploc --compare-layout …/en/layout.json` | 276 pictures, 0 failed; 0 flags that English lacks | 118 s | 57,835 | 22,581 |
| `FRAMES en` | 62 scenarios, 248 frames, 35 kinds of page | 8 s | 5,563 | 0 |
| `FRAMES qps-ploc` | 62 scenarios, 248 frames, 35 kinds of page | 9 s | 5,563 | 0 |

- **Desktop total: 22,581.** It is the number that Stage B brings to 0. The test language changes nothing yet, because no text is in a catalog.
- **Terminal total: 0**, which says nothing yet: an unconverted text is a `string` there and counts as data (Q-L-A9-1). The number to watch is
  that of the check for unconverted texts.
- **`-Check Unconverted`** over the units of the whole product: 20,907 lines on the desktop (1,114 different texts of 1,592) and 2,327 in the
  terminal (711 of 1,592). It takes 2 s for each.
- **The runs repeat.** The English and the `qps-ploc` sweep differ in 14 of the 57,835 texts: free space on this computer's drives, and the
  size of the run's own files. Two runs of the frames differ in file IDs and in the times of three pages.

The 276 pictures: 217 of commands, 25 tooltips, 13 menus, 7 pages of Settings, 6 scenes, 5 context menus, the main window, the command search and one
open list. 270 show the main window, 6 a window of its own.

### What the English sweep found

| Flag | Texts | What they are |
|---|---:|---|
| `trimmed` | 805 | Names and paths, shortened where the design says so. L-C3 lists the places |
| `clipped` | 3 | Two menu texts are cut by the menu's width limit: "Open focused folder in new target tab" (Panels, in two pictures) and "Lock tab at root (returns here when revisited)" (a tab's menu). For L-C3 and L-C9 |
| `brokenWord` | 2 | A path in the Copy and in the Move dialog |
| `offWindow`, `overlap` | 0 | |

### Commands that the sweep does not run

`sweep-skip.txt` names 18, each with its reason: `file.open`, `file.openWith`, `file.openWithSystem`, `file.edit`, `file.properties`, `file.reveal`,
`terminal.open`, `net.connect` and `net.disconnect` open another program's or the system's window; `clipboard.copy`, `.cut`, `.paste`, `.copyNames`,
`.copyPaths` and `.copyUnc` use the clipboard of the person at the computer; `nav.home` shows the names in their folder; `app.checkUpdates` needs the
Internet; `app.exit` ends the window.

## Commands

| Command | Where | Result |
|---|---|---|
| `BUILD`, with the screenshot tool in the solution | Windows 11 x64 | 0 warnings, 0 errors, 142 s beside a run in WSL |
| `CHECKS`, all six | Windows | exit code 0 each, 0 errors, 0 warnings, 0 notes; `counts.json` has the same bytes as after L-A7 |
| `L10N-TESTS` | Windows | 2,320 passed, 0 failed, 1 skipped (the test of the release form, which needs its own build), 88 s |
| `tests/FileCat.Terminal.Tests`, whole, over the changed `TerminalFrame.cs` | Windows | 449 passed, 0 failed, 673 skipped for the system, 23 s |
| `LayoutReportTests`, `SweepListTests` | Windows, Linux x64 (WSL, Ubuntu 24.04), macOS 27.2 arm64 | 10 and 23 passed, 0 failed, on each |
| `LayoutSweepScriptTests` | Windows / Linux and macOS | 14 passed / 11 passed, 3 skipped (no PowerShell 7 there) |
| `TerminalScenarioCapture`, `en` and `qps-ploc` | Linux, as a user and once as root | 60 scenarios, 240 frames, 35 kinds of page (34 as root), 8 s each; the two about the Registry do not apply |
| The two sweeps | Linux | 276 pictures each, 0 failed, the same IDs as on Windows; 58,296 texts, 22,480 without brackets; 0 flags that English lacks; 149 s and 124 s |
| `TerminalScenarioCapture`, `en` and `qps-ploc` | macOS, at low priority | 60 scenarios, 240 frames, 35 kinds of page, 9 s each |
| The two sweeps | macOS, at low priority | 276 pictures each, 0 failed, the same IDs; 57,255 texts, 20,260 without brackets; 0 flags that English lacks; 346 s and 343 s; the English flags are those of Windows |

The sweeps on Linux and macOS ran on a working commit. The commit above differs from it in the line ends of the files and in the pages of two terminal
scenarios; the scenarios and the tests ran again on its sources on all three systems.

## Tests

| Class | Cases | What it shows |
|---|---:|---|
| `LayoutReportTests` (Rendering) | 10 | Each flag on a small window that has exactly that fault; the fixed sizes; every visible text; the comparison with English; the seven controls that draw their own text |
| `SweepListTests` (App) | 23 | The list of skipped commands against the command registry; the sample's 5 folders and 30 files; what counts as data |
| `LayoutSweepScriptTests` (Localization) | 14 | The script on small files: a literal and a text with a hole are listed, data and other classes are not, a wrong parameter or file gives exit code 2; what counts as the test language's brackets |
| `TerminalScenarioCapture` (Terminal) | 1 | Every scenario reaches its page and draws at every size, each row as wide as the terminal |

## What was found on the way

- **The command search was pictured without its list.** Offscreen, a popup that is a window takes the focus, and the search closes when it loses it.
  The two pictures of the search draw popups into the window.
- **Back showed the person's own folder** in the picture of `nav.back`. The left tab now visits a folder of the sample first.
- **The first report had 4,839 cut and 1,572 overlapping texts**, all false: half-scrolled rows, buttons that the place bar keeps on its menu, the
  strip of the quick search that covers the status row. The rules that remain are in `TESTS.md` §5.1.
- **Storage analysis refuses an administrator's process**, so the sweep needs one without those rights, and the tool says so.
- **`TESTS.md` §9 called the right folder of the sample empty.** With an empty one, three scenarios cannot show the page they are named after.
  The sample is now that of the experiment it comes from.
- **Two scenarios show another page on Linux and macOS** than the list assumed: `permissions` opens the page for the file mode, and
  `retained-edits` has a page of its own. The list says so now.
- **Text is wider on Linux** with the fonts of a plain WSL: 20 texts are cut there in English, most of them menu texts with a long shortcut. L-C3 judges each system
  against its own English run.

## The baseline of names

`automation-names.txt` has 833 different names in 1,704 lines, each with the ID of its picture. A name that the main window has is listed
for the picture `main` alone. Left out are names that hold data: paths, drives, accounts, files, sizes and times. The list was read
through before the commit; it holds nothing of the computer that it was made on.

## What differs from the plan's text

The appendix has these points as paragraphs "As built by package L-A9" (`TESTS.md` §5.1 and §9). What a reader of the plan would not
expect:

- `tests/FileCat.Screenshots` is part of `FileCat.slnx`, because `SHOTS` follows `BUILD` with `--no-build`. CI compiles the tool with it.
- `scene:workspace-offer` opens a saved workspace: FileCat shows its message with the four buttons then, not at the start of the program.
- `-Check Unconverted` does not refuse an entry of `sweep-data.txt` that equals a text of the source (Q-L-B16-17). The sample's folders `Archive` and
  `Documents` are such texts. L-B16 decides.

## Stage A's close

Stage A goes to `main` as one merge request (ledger, "Decided without the owner", 1). `main` at `b96b798e2` is merged into the branch with
`027084bed`. The last commit that changes the product or a test is `8c0370485`; it corrects one test.

### The whole solution's tests

2026-12-23, Release builds with the test languages, filter `Gate!=release`.

- **Windows** ran every project of a clean worktree at `027084bed`, at medium integrity with the token of the session's shell, three lanes, 31 minutes.
- **Linux** and **macOS** ran the seven projects that they can build, as an ordinary user, with `generate --check` and `validate`. Their copy of the
  repository lacks `main`'s newest commits, so they ran a commit made for the transport, `43558dbbb`, whose tree
  `4ecf587b3d00a4a01a74c62b7d5c6934225abeac` is that of `8c0370485`. All builds had 0 warnings, and no file was changed afterwards.

| Project | Windows 11 x64 | Linux x64 (WSL, Ubuntu 24.04) | macOS 27.2 arm64 |
|---|---|---|---|
| FileCat.Core.Tests | 12,574 passed, 1,700 skipped | 13,604 passed, 665 skipped | 13,530 passed, 739 skipped |
| FileCat.App.Tests | 4,298 passed, 355 skipped | 4,163 passed, 490 skipped | 4,134 passed, 519 skipped |
| FileCat.Platform.Windows.Tests | 1,837 passed, 1,096 skipped | | |
| FileCat.Remote.Tests | 2,613 passed, 226 skipped | 2,497 passed, 342 skipped | 2,757 passed, 82 skipped |
| FileCat.Localization.Tests | 2,320 passed, 1 skipped | 2,315 passed, 6 skipped | 2,315 passed, 6 skipped |
| FileCat.Rendering.Tests | 1,164 passed, 11 skipped | 1,163 passed, 12 skipped | 1,160 passed, 15 skipped |
| FileCat.Terminal.Tests | 455 passed, 667 skipped | 1,085 passed, 37 skipped | 435 passed, 687 skipped |
| FileCat.Application.Tests | 24 passed, 24 skipped | 46 passed, 2 skipped | 26 passed, 22 skipped |
| **Sum** | **25,285 passed, 4,080 skipped** | **24,873 passed, 1,554 skipped** | **24,357 passed, 2,070 skipped** |

**No test failed on Linux or macOS.** The first run on Windows had 118 failures, and none of them comes from the product:

- 117 came from the folder that the run used for temporary files. It lay inside a worktree, so other accounts could write to it and it belonged to a Git
  repository. Tests of private storage and of Git badges refuse such a folder. The same build ran them again with a private folder outside every
  repository: 114 pass, and 3 are skipped because they belong to Unix. By project: App 28, Platform.Windows 85, Terminal 3, Core 1.
- 1 was a flaw of a test of this stage: `LanguageChoiceFileTests.Update_replaces_atomically_and_keeps_a_bak_file` looked for `.tmp` in the whole path of a
  file and not in its name. `8c0370485` corrects it, and the class passes in the first folder too.

The table's column for Windows has the second results of these 118 tests.

**The skips.** The solution has 10,969 test methods. 10,141 of them ran on at least one of the three systems: 7,690 on all three, 1,167 on Windows
only, 733 on Linux only, 69 on macOS only, 482 on two. The other 828 need something that a plain run does not have:

| It needs | Test methods |
|---|---:|
| A prepared machine, account, volume, server or lane | 598 |
| Somebody to ask for it in a variable: a measurement, a corpus, a prepared volume, a live server | 174 |
| An elevated or a root process | 31 |
| Another test that starts it as its child | 5 |
| Something else: WebKitGTK, which is not installed (6), an idle test guest (3), and eleven single cases | 20 |

One of the 828 comes from this work: `TestLanguageTests.Release_form_has_no_test_language` reads a build of its own and passed with
[L-A8](L-A8.md). The others are in the baseline as they are here.

### Start-up

`Measure-Startup.ps1`, `win-x64`, both builds published on the same day with the same options, at medium integrity on a desktop of its own. A is the first half's
head `1b020a239`, B is `027084bed`.

| Run | Pairs | First frame: median of A, of B | Median paired difference | Private bytes, median paired difference |
|---|---:|---|---|---|
| 6 | 80 | 1,134.6 ms, 1,169.9 ms | +6.9 ms (95 % interval −13.8 to +30.7) | −57,344 (−294,912 to +182,272) |
| **7** | 240 | 1,203.6 ms, 1,227.5 ms | **−2.55 ms** (−14.1 to +9.1) | **+161,792** (−59,392 to +247,808) |

Run 6 was too noisy to decide anything, so it was repeated with three times as many pairs. Run 7 counts. Neither shows a change that can be told from zero, and
the stop condition of 10 ms is not met. The running sum in the ledger is now −6.60 ms and +120,832 bytes for the whole stage.

| File, kept outside git | SHA-256 |
|---|---|
| `FileCat.dll` of A | `8869f192ff1edc98138bd94f86bb64524dd4eb7b3aa60ecba8b2ba9d4f52f371` |
| `FileCat.dll` of B | `740699c0ba5d5a4fb1c39d7f0b401efa9cd1a36e13e0ea6f4fee07f55eba3b4e` |
| `run6.json` | `06a61960eef5b56f74397c2c46b2c72f0e75c0bcb26ac666038b6c47e62197b6` |
| `run7.json` | `48dc5e7f01ccf0ba4c62ea2ebb81c01c5de89fe5b46b1b9c7a325187b359e012` |

### Open after Stage A

- The two offline Nix builds from source: done on 2026-12-23, with two corrections of the build ([L-A8](L-A8.md)).
- The macOS desktop package with the changed packaging script. Its counterparts for Windows, Linux and the terminal ran with [L-A8](L-A8.md).
- The gates G-EX2-ELEV and G-EX2-GUI ([L-A4](L-A4.md)). Their defaults hold.

## Not committed

Pictures, lists of texts and frames hold paths, drives and account names of the computer. They stay in `artifacts/l10n`, which git ignores.

## For later packages

- Run the sweep and the frames without an administrator's rights. The exit check of a desktop part is `SHOTS qps-ploc <folder>`, then
  `Invoke-LayoutSweep.ps1 -Check Unconverted -Texts <folder>/texts.tsv -Units <the part's units.tsv>`.
- L-B1 refreshes `automation-names.txt` in its first commit.
- L-B12 to L-B14 add the page kinds that no scenario reaches: 35 of 103 are reached today.
- L-C3 gives a drawn text its `Place`, and the comparison its exit code.
