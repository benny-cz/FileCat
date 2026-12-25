# L-A4: one choice of language per process

2026-12-22. Branch `l10n/MR-A2-language-choice`, which stands on the head of MR-A1 (`7514344dd`). One commit:
`3b8f7d878ebc1557c05b5844e3bdbdf123e9a850`.

## Result

The package is done. Every program of FileCat fixes the language of its interface before it words anything: the option
`--ui-language`, the variable `FILECAT_UI_LANGUAGE`, the choice in the settings, the list of the operating system, and then
English. An elevated process and a worker look at the option alone. The choice is stored in `language.json`, which FileCat and
filecat-tui share, and every program that FileCat starts gets the language from its parent.

English is the only language of this build, so what a person sees stays the same, with two exceptions in filecat-tui: its help
and its manual page name the new option, and a wrong use of it is refused with a sentence and exit code 2.

Two gates stay open with the plan's defaults: **G-EX2-ELEV** (elevated runs on the Windows and Linux machines) and
**G-EX2-GUI** (graphical sessions on macOS, GNOME and KDE, the Snap and the AppImage).

## Commands

All on `3b8f7d878`. "Medium" is a run at medium integrity with the token of the session's shell
(`FILECAT_CI_SESSION_SHELL_TOKEN=1`, `eng/validation/run-medium-integrity-test.ps1`). Every row ended without a failed test
unless it says so.

| Command | Where | Passed | Skipped |
|---|---|---|---|
| `BUILD` from a clean worktree | Windows 11 x64 | 0 warnings, 0 errors, 129 s | |
| Build of `eng/Screenshots` and of `tests/FileCat.Screenshots` | Windows | 0 warnings, 0 errors each | |
| `CHECKS`: `generate --check`, `validate` | Windows, Linux, macOS | 0 errors, 0 warnings, 0 notes | |
| `L10N-TESTS` | Windows, elevated and medium | 1,848 | 0 |
| | Linux x64 (WSL, Ubuntu 24.04), as a user and as root | 1,846 | 2 |
| | macOS 27.2 arm64 | 1,846 | 2 |
| `WindowsTokenAuthorityTests` | Windows, elevated / medium | 7 / 4 | 0 / 3 |
| Core.Tests: state, settings, autosave, authority, diagnostics, commands | Windows medium / Linux / macOS | 269 / 378 / 376 | 155 / 46 / 48 |
| App.Tests: start-up, administrator window, context menu, catalogs | Windows medium / Linux / macOS | 73 / 79 / 79 | 27 / 15 / 15 |
| Terminal.Tests, all | Windows medium / Linux / macOS | 454 / 1,084 / 434 | 667 / 37 / 687 |
| Application.Tests, all | Windows medium / Linux / macOS | 24 / 46 / 26 | 24 / 2 / 22 |
| Platform.Windows.Tests: broker, elevation, shell host, permissions | Windows medium | 200, 1 failed | 85 |
| A published FileCat, `Measure-Startup.ps1 -StartCheck en`, self-contained and framework-dependent | Windows medium, on a desktop nobody sees | both start in `en` | |
| Both screenshot tools with `--ui-language`, and with a wrong use of it | Windows | right pictures; exit code 2 | |

**The failed test** is `WindowsFileRecordsTests.A_file_reads_with_its_exact_times_IDs_links_layout_and_permissions`. It fails on
drive C: of this workstation since the Windows build of that afternoon, with and without this work ([L-A3](L-A3.md)).

**The skips of `L10N-TESTS`** on Linux and macOS are the two tests of the languages that Windows keeps for each process. The three
skipped cases of `WindowsTokenAuthorityTests` ask for an integrity level above the one that the test has.

**The first medium run found a mistake in a test.** Seven cases of `ElevationBrokerArgumentsTests` took the runner's authority,
while the helper that they speak for always runs elevated. The commit has the corrected test; the 17 tests of the broker, the
helper's catalogs and the test host passed again in both kinds of run, and the table counts them so.

## Numbers against the budget (plan §4.13)

`Measure-Lookups.ps1`, three times on the workstation of [L-A6](L-A6.md), as an ordinary process.

| Number | Run 1 | Run 2 | Run 3 | Budget |
|---|---|---|---|---|
| `startMs` (`Loc.Start` and `OpenProfile`) | 3.51 | 3.41 | 3.27 | |
| `first600Ms` (the first 600 texts of the same process) | 0.57 | 0.55 | 0.55 | |
| Both together, the terminal's start | **4.08** | **3.97** | **3.82** | 5 |
| `lookupNs` | 21.3 | 17.9 | 18.5 | 50 |
| `formatNs` | 234 | 240 | 253 | 1,000 |
| `deferredNs` | 327 | 329 | 351 | none |

**What was slow and is fixed.** The first version needed 20 to 30 ms for `startMs`. 14 ms of it was .NET's library of
identities, which was loaded to answer whether the process is elevated. `WindowsTokenAuthority` now reads the integrity level
from the token itself, with the same answer when something fails: elevated. `WindowsTokenAuthorityTests` holds it against .NET's
library for the process and for a borrowed identity of each level. The rest was code that the published files hold no machine
code for (LINQ and lists over value types), as in L-A3.

## How rules were read where the plan leaves room

The first four are clarified in the plan as well (§4.7.6, §4.9, §4.13, §4.16.2).

- **What a parent hands on.** The administrator window, the elevated helper and the process with the Windows context menu get
  `--ui-language` when the parent's own language is somebody's choice or a match of the system's list. English that is only what
  is left is not handed on: an explicit `en` would make Windows show its own texts in English there too.
- **What a decision tells.** `Source` is the source that was asked last. `DisabledChoice` is set only when the stored choice
  decides, `PreviewOffer` only when the system's list decides.
- **Whether a front end can show a language** is asked for the language of an offer too, and never for English.
- **The elevated helper's list of catalogs** holds Recovery's too, because `FileCat.Platform.Windows` brings it into that process.
- **A choice that cannot be read** (`language.json` damaged, too large, of a later format) gives one line in the log and counts
  as no choice.

## English texts that changed

All three are filecat-tui's, as §4.16.2 lists them; the third is the refusal of §4.7.1.

- **The usage** names `[--ui-language ID]` first, and its lines are broken so that none is longer than before.
- **The help** of each system has the line "--ui-language ID starts in that interface language; en is always available."
- **A wrong use** says "--ui-language takes one language ID and comes before the other options".

## What differs from the plan's text

- **`WindowsTokenAuthority` and `ProcessAuthority`** changed, for the budget (above).
- **`JsonFileStore` and `SharedStateFile`** share one bounded reader, which `LanguageChoiceFile` uses as well.
- **`TestHostTests.cs`** stands beside `TestHost.cs`: it is the test that each of the eight assemblies sets the flag.
- **The Probe** also takes `--elevated`, and holds the start-up hook that was in the localization tests.
- **The Snap's wrapper and the two manual pages** name the option, because the help does.

## Known limits

- **Until L-A8 the registry holds English alone.** `--ui-language de` is refused by no program; it gives one line in the log and
  English. The tests use the eleven languages of the fixture registry.
- **`language.json` has no writer in a program yet.** The setting and the command that change it come with L-C1.

## For later packages

- **L-A5**: `ProbeProcess` removes `FILECAT_UI_LANGUAGE` from a child's environment before it sets what a test asks for.
- **L-C1**: `Loc.Decision` holds the source, the offer of a Preview and the disabled choice. `LanguageChoiceFile` has `Read` and
  `Update`, which takes the writer's lock. A test that writes a choice needs a private folder (`WorkspaceAutosaveSlot`) and
  `ProcessAuthority.Assume(false)`, because an elevated process saves nothing.
