# L-A3: formatting engine, direction, deferred text

2026-12-22. Branch `l10n/MR-A1-infrastructure`. Three commits, of which the last is the package's state:

| Commit | Holds |
|---|---|
| `6c2737c4f4a20f1e97ec73726bd55d57c86d200c` | The runtime (`Fmt`, `LocalizedText`, `Fault`, `RegionalFormat`, `KeyNames`, `TextDirection`, `AccessKeys`), the areas `Units` and `Lists`, rule V-09 for every type, the tests |
| `6dd6606d86ed21c48ad54c6465a0b456a54f2640` | The measuring program and `Measure-Lookups.ps1` |
| `0fee05b4bd373bf82e87e1e95ad9f8bd60e67265` | Rows of test data that hold a system's own regional data |

## Result

The package is done. Every placeholder type formats as `FORMATTING.md` says, in the eleven languages of the fixture registry
and in English. A text can be kept with its values, logged in English, thrown with an exception and stored in a record that a
later start shows in another language.

Nothing that a person sees changes. No text of FileCat calls the engine yet, isolation is off, and the log and the two crash
writers write the same English as before, because no exception carries a FileCat text yet.

## Commands

On `0fee05b4b` unless a row names another commit.

| Command | Exit | Result |
|---|---|---|
| `BUILD` from a clean worktree | 0 | 0 warnings, 0 errors, 138 s |
| `L10N-TESTS` on Windows 11 x64, Linux x64 (WSL, Ubuntu 24.04) and macOS 27.2 arm64 | 0 | 1,675 passed, 0 failed, 0 skipped on each |
| `TEST FileCat.Core.Tests Diagnostics` (on `6dd6606d8`) | 0 | Windows 28 passed. Linux and macOS 27 passed, 1 skipped |
| `CHECKS`: `generate --check`, `validate`, on Windows, Linux and macOS | 0 | 0 errors, 0 warnings, 0 notes |
| `python eng/ci/gitlab/generate.py --check` | 0 | The GitLab files match the workflows |
| `Measure-Lookups.ps1`, three times (on `6dd6606d8`) | 0 | The next table |

The skipped test is `RootDiagnosticsTests.Neither_the_log_nor_a_crash_report_is_kept(assumed: False)`: it needs a test host that
runs elevated or as root. The Windows run was elevated and has it.

The first run on Linux and macOS, on `6dd6606d8`, failed in one and in three cases. All were expectations that held for
Windows alone, and `0fee05b4b` corrects them: macOS groups a Swiss number with U+0027, and both systems write U+202F before
"PM". The engine passes the system's own data on, as `FORMATTING.md` §2.2 asks.

## Numbers against the budget (plan §4.13)

`Measure-Lookups.ps1` on the workstation of [L-A6](L-A6.md); each number is the best of five repetitions.

| Number | Run 1 | Run 2 | Run 3 | Budget |
|---|---|---|---|---|
| `lookupNs`, a text without values | 12.2 | 13.9 | 12.6 | 50 |
| `formatNs`, a count and a name | 195 | 218 | 211 | 1,000 |
| `deferredNs`, the same text made first and shown later | 338 | 265 | 264 | none |
| `first600Ms`, the first 600 texts of a new process | 5.6 | 5.3 | 4.4 | part of the terminal's 5 ms |

**The last one needs attention in L-A4.** The terminal has 5 ms for `Loc.Start`, `OpenProfile` and these 600 texts together,
and L-A4 measures the three. Nearly all of the time is the first text; the other 599 take about 0.3 ms.

**What was slow and is fixed.** The first version needed 17.8 ms. The published files hold no machine code for the library's
generic types over value types of FileCat's, tuples or enums (a list of a struct, an empty array of one, LINQ over tuples), so
the runtime compiled them at every start. The language registry, the message tables and the formatter now use arrays, small
classes and plain loops where a start needs them. This is why `UiLanguage.Categories` and `LayoutTwins` are arrays.

**What stays.** The first use of the regional format costs about 10 ms, because the runtime loads its culture data then. Any
.NET program pays it once, and FileCat pays it today.

## How rules were read where the plan leaves room

These are clarified in the plan's documents as well.

- **The `long` duration** has up to two units, as Q-L-A3-9 says; `ListPlain` joins them ("2 hours, 5 minutes").
- **`binaryWhole`**: a value that is not a whole number of its unit is written in the style `binary`.
- **A rate that is not finite** is `RateZero`, as `FORMATTING.md` §5 says, and no fallback.
- **The fingerprint** of a deferred message stands in the descriptor as 32 raw bytes; `CATALOG_FORMAT.md` §10.2 now gives the
  form of the hashed arguments.
- **`{key:…}`** holds the text that the source or the translation wrote. It is isolated like a key name and not looked up.
- **Rule V-09** measures a `msg` placeholder with the longest typed word when its `example` is one of the component's typed
  words.
- **`SegmentKind`** has a member `RightToLeft` for `{rtl:…}`.
- **A lone half of a surrogate pair**, which a Windows file name can hold and JSON cannot, is stored as its visible escape.

## Known limits

- **V-09 has one sample per type** (`FORMATTING.md` §12). A size in the style `exact` and a duration in the style `long` can be
  longer than their sample.
- **Regional data are the system's.** The rows for a system name it (`counts@macos`); an update of a system's data can change
  what they expect.

## What differs from the plan's text

- **`KeyChord.ToInvariantString()`** came with L-A2.
- **The benchmark** also prints `deferredNs`, from Q-L-A3-16.
- **`TextDirection`** has its table from the generator of the terminal's Unicode table
  (`eng/unicode/generate_terminal_unicode.py`), which now writes both from the same pinned data. The terminal's table did not
  change.

## The merge request MR-A1 (L-A6, L-A1, L-A2, L-A3)

L-A3 is its last package, so its own checks are recorded here (plan §7.1). All on `0fee05b4b`.

### `STARTUP`

A is `552eea29a` (the merge base with the stamps of L-A6), B is `0fee05b4b`. Both were published on 2026-12-22 with the same
options, each from a clean worktree at its commit, and measured in 80 pairs on the workstation.

| Number | A, median | B, median | Median of the paired differences B − A | Limit |
|---|---|---|---|---|
| `firstFrameMs` | 974.3 | 974.25 | **−4.05 ms** | 10 ms for one merge request, 25 ms for all |
| `privateBytes` | 88,479,744 | 88,649,728 | **−40,960** | 8 MB for all |

The start is as fast as before within what the measurement can see ([L-A6](L-A6.md) has its spread).

**The 90th percentile of the memory is not this work's.** It is 89.8 MB for A and 127.8 MB for B. A start now and then holds
about 40 MB more and is slower. In this run it were 5 of 80 starts of A and 9 of 80 of B; in L-A6's four runs of A against
itself up to 7 of 40.

```powershell
# in a clean worktree at each commit; <a|b> is the side
./eng/publish.ps1 -Version 0.0.0-l10n -Runtime win-x64 -PayloadOnly -ArtifactDirectory artifacts/l10n/startup/<a|b>
./eng/validation/Measure-Startup.ps1 -A artifacts/l10n/startup/a/publish/win-x64 -B artifacts/l10n/startup/b/publish/win-x64 -Pairs 80 -Out artifacts/l10n/startup/run5.json
```

| File, kept outside git | SHA-256 |
|---|---|
| `FileCat.dll` of A | `fa4a1bea833fd796e484e862ed4fee2e84d48a1e4797ba691f498d8530579758` |
| `FileCat.dll` of B | `5afe89edff2a7e394f47532b5981b32afa0081b08ea9e15a315b81ed6d37bc71` |
| `run5.json` | `b15e4f2d1d091b8c9146a8c685d5ed690917be1a5e9d94a5778b876f25b9e7b0` |

### The whole solution's tests

On 2026-12-22 (19:36 to 20:04), Release build of the clean worktree at `0fee05b4b`, Windows 11, filter `Gate!=release`, every
project at medium integrity with the token of the session's shell (`FILECAT_CI_SESSION_SHELL_TOKEN=1`,
`eng/validation/run-medium-integrity-test.ps1`), three lanes at a time.

| Project | Passed | Skipped | Failed | Total |
|---|---|---|---|---|
| FileCat.Core.Tests | 12,553 | 1,694 | 2 | 14,249 |
| FileCat.App.Tests (shards `focus` and `remainder`) | 4,262 | 354 | 5 | 4,621 |
| FileCat.Platform.Windows.Tests | 1,815 | 1,096 | 5 | 2,916 |
| FileCat.Remote.Tests | 2,612 | 226 | 0 | 2,838 |
| FileCat.Localization.Tests | 1,675 | 0 | 0 | 1,675 |
| FileCat.Rendering.Tests | 1,153 | 11 | 0 | 1,164 |
| FileCat.Terminal.Tests | 441 | 667 | 0 | 1,108 |
| FileCat.Application.Tests | 23 | 24 | 0 | 47 |
| **Sum** | **24,534** | **4,072** | **12** | **28,618** |

**The 12 failures are drive C: of this workstation, not this work.** The computer was updated to the Windows Insider build
26320.10270 that afternoon. Since then, Windows refuses on its drive C: to list the hard links of a file ("The request is
not supported"), does not give back the reparse data that a test has written, and has no NTFS transactions. The temporary
folder of a test lies there. The failed tests are rows of `LinkTargetColumnTests` (2), `AnalysisRecordValueOrderingTests`
(2), `FileDetailsWindowsNativeTests` (3), `WindowsArchiveEfsUpdateTests` (2), `WindowsFileRecordsTests` (1),
`WindowsArchiveTargetProbeTests` (1) and `AliasSafetyTests` (1). The same tests were run again in the hour after, on the
commit before this work (`e29843b62`) and on this one, with the same token and with the temporary folder on C: or on E:

| Tests | `e29843b62`, C: | `e29843b62`, E: | `0fee05b4b`, E: |
|---|---|---|---|
| The three classes of Core and App | 7 of 41 fail | 30 run, all pass | 41 run, all pass |
| The four classes of Platform.Windows | the same 5 of 85 fail | 1 of 85 fails | the same 1 of 85 fails |

The one that fails on E: alone (`The_record_lists_the_files_streams_with_what_they_say`, "External-backing state is
unavailable") passes on C:, in the run above too. So each test of the solution that can run here passes on this commit on at
least one of the two drives, and no failure is new. What FileCat itself does on that Windows build is a question for its own
work.

**The skips, by what the test needs:**

| It needs | Tests |
|---|---|
| Linux, macOS or a file system that only they have | 2,167 |
| A prepared Windows fixture or lane (a disposable volume, an EFS account, the archive containment lane) | 1,396 |
| A server, a network share or a device | 274 |
| Somebody to ask for it (a measurement, a corpus, a prepared volume named in a variable) | 146 |
| An elevated process | 68 |
| Another mount, account or key store | 21 |

No test of this merge request is among them: all 1,675 of the localization project ran, here as on Linux and macOS, and
`StartupBenchmarkOptionTests` ran too. In the test files that the merge request changes, five skipped tests of
`AnalysisRenderingTests` need Unix or an APFS volume; the change there is one type name written in full.

## For L-A4

- `Loc.Start` runs before the first text. It should not touch the current culture before a number or a date needs it, and not
  use LINQ or lists of value types.
- `LocalizedText.ToString()` has no cache yet; it comes with `Loc.Freeze`.
- `Loc.ProcessRegional` is the invariant format until `Start` stores the result of `RegionalFormat.Detect`.
