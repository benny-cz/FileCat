# L-B7: Windows

2026-12-24. The package converts the Windows library and its two helper programs: L-B7a is the files directly in
`src/FileCat.Platform.Windows`, L-B7b its folders, `src/FileCat.PrivilegedHost` (the administrator helper with the consent windows) and
`src/FileCat.ShellHost` (the helper for Shell pictures). It was converted beside L-B4 and L-B5 and stands after them in the history.

## The result

| Component | Areas | Messages | Findings before | After |
|---|---|---:|---:|---:|
| `FileCat.Platform.Windows`, top folder | `Windows`, `Windows2` | 1,644 | 2,070 | 0 |
| `FileCat.Platform.Windows`, folders | `Elevation`, `Permissions`, `Archives`, `Mtp`, `Shell`, `Analysis`, `Recovery`, `Html` | 1,199 | 1,636 for the three | 0 |
| `FileCat.PrivilegedHost` | `Consent` | 39 | | 0 |
| `FileCat.ShellHost` | `ShellHost` | 11 | | 0 |

95 messages have plural forms, 37 choose their text by a value, 367 carry the mark `safety`. `part:L-B7a` and `part:L-B7b` are under `converted`
in `ratchet.json`; the files under `eng/localization/accepted/` hold 706 and 636 conversions. `FileCat.ShellHost` stays an English program: its
messages are answers to its parent, so it carries no translations (`FileCatLocalizedCatalogs` is `false` there).

**No library of FileCat has a text of its own in its code any more.** What is left is in the two programs (12,175 findings in the desktop app,
5,891 in filecat-tui, 6 in its Windows host), in the native files, the installers and the system files.

## Changed English texts

A script compared all texts with the old code; every line that it named was read, by the helper that converted the part and again after the join.

| Rule | How many | Before | Now |
|---|---:|---|---|
| E-01 | 29 | "x" or 'x' around a file, folder, device or Registry name | “x” |
| E-02, C-14 | 26 | a reason that was glued behind another text: the old edit folder could not be opened (…) | a sentence of its own: The old edit folder could not be opened (…). |
| E-02 | 1 | Portable FileCat cannot run drives directly: … | Portable FileCat cannot read drives directly: … ([L-B1](L-B1.md) had asked for it) |
| E-06 | 51 | {count} more entries are not listed; 1 names in use | the singular where the number is one |
| E-08 | 3 | notinspected; readonly, notcontentindexed; MainData | not inspected; read-only, not content-indexed; main data |
| E-09 | some 40 | a line number, a limit or a count without grouping | grouped as the regional format says, from 1,000 on |
| E-13 | 2 | 12 MiB free; 0.5 MiB of free space | 12.0 MiB free; 512 KiB of free space |
| E-15 | 112 placeholders | a name, path or foreign text of any length inside a sentence | shortened above 80, 160 or 256 units |
| no rule | 1 | .NET's own sentence, when the archive worker could not read FileCat's files | The archive worker cannot read FileCat's own files in … |

Three kinds of values are never shortened: what a consent window shows, a value that stands in a row of its own, and the folder and name in the
title of a hard link's section.

**The same reports from the old and the new program.** A small program printed the reports about 170 real items with the library of `52f172d05`
and with the new one: system files, folders, a drive's root, a file with streams, a sparse, a compressed and a WOF-compressed file, links that
work and one that does not, files with up to nine hard links, locked files, a network path; ten Registry keys; the words for every right and every
combination of inheritance flags of an access rule. The program ran with the rights of an administrator, so the records of NTFS are in the 318 reports. Every difference is one of the rules above, a size
in the form of L-B6 ("4.0 KiB" for "4 KiB"), an extended attribute's text that is no longer cut at 100 characters (L-B2), a list of three with its
last comma (L-B2), or a value that Windows had changed between the two runs. The Registry listings and the words of access rules are equal letter by letter.

## The consent windows

- The step texts of an administrator plan, the three kinds of windows and the message box that stands in for them are whole messages. Paths, Registry
  keys and names stand in them **whole**: a shortened path would ask for the approval of something the person cannot read. Registry data is still cut at 180
  characters, as before.
- The text was escaped as a whole before. Each value is escaped where it enters the text now, because the marks that a right-to-left language
  needs around a value would be escaped too. Control and direction characters are written out as before.
- The windows follow the direction of the language (`TDF_RTL_LAYOUT`, or `MB_RTLREADING` and `MB_RIGHT`).
- The native calls stand behind `IConsentWindows`, so the tests read exactly what Windows would get. **No real consent window was shown.**

## The check before and after

| | Before | After |
|---|---:|---:|
| `check --package L-B7a` | 2,070 errors (A-01 2,003, A-04 36, A-12 28, A-03 2, A-08 1) | 0 |
| `check --package L-B7b` | 1,636 errors (A-01 1,602, A-12 31, A-04 2, A-08 1) | 0 |
| Exemptions, `FileCat.Platform.Windows` | 1 | 221 |
| Exemptions, `FileCat.PrivilegedHost` | 0 | 3 |
| Exemptions, `FileCat.ShellHost` | 0 | 8 |
| Exemptions, `FileCat.Core` | 763 | 767 |

Of these, 92 are markers, all `technical`; the others are `[Technical]` on names and codes that are no words.

| Reason of the markers | How many |
|---|---:|
| names and notations of Windows and its kernel for paths, volumes, streams, disks, pipes and the Registry's roots | 19 |
| a security descriptor in its text form, its flags and parts | 15 |
| for the diagnostics log, or a trace or an answer that only tests read | 12 |
| the name of a temporary file, or its start | 10 |
| the system's own message as the whole message | 10 |
| what another program reads: queries, options, privileges, codes, an answer to a page | 10 |
| names of FileCat's files and of the program as others see it, the system's name and version, a time zone | 9 |
| a .reg file, which is the same in every language | 4 |
| an identity or version that other observations are compared with | 3 |

`LocalizedText.Rendered(…)` stands at six places on purpose: four in the message box that passes on the finished texts of the window, one where a device's
folder asks the provider's general reason, which is a string by its interface, and none that hides a text.

## Decided

- The step texts of a plan are messages of `FileCat.Platform.Windows`, not of the helper: the method that words them lives there, and FileCat's own
  job list uses it too. The helper loads that catalog.
- `ElevationPlan.Title` stays the English string of the signed plan. The text for the window stands beside it (`TitleText`) and is not written, so nothing
  that is stored, hashed or signed changed.
- Names of Windows' calls and headings such as LSN, USN, VCN and SDDL are `code` placeholders; Registry paths are paths with Windows' separator.
- Labels that `FileCat.Core` has too are messages of their own here (rule A-15).

## What later parts see

- L-B9 to L-B11: `MainViewModel.Elevation.cs:131` and `AdministratorFileRetry.cs` join "As administrator: " with a title; `MainViewModel.Registry.cs:864, 874` join
  "Exists. " with a note and put a view's label into lower case; `CompareWindow.cs:755` looks for ": " in a finished text; `QuickViewPane.cs:409` and
  `ViewerWindow.cs:1394` cut a final period.
- L-B12 to L-B14: "Phones and cameras" can come from `MtpProvider.PlaceName`; `TerminalText.cs:222` and `LocalTerminalSession.CommandLine.cs:255` cut a final period.
- L-B16: `NativeBootstrap.cpp` has its caption and eight refusals in English; two titles of `org.filecat.permissions.policy` are the consent titles' words.
- L-C7: isolation is switched on for the desktop app and the helper together. A value in a consent text goes through `ElevationConsent.Whole` or another escaping placeholder.

## Seen and left alone

- A Registry link whose target is longer than 180 characters is shown shortened and cannot be followed, because the shown text is what the program goes by.
- The section about `$LogFile` puts words for unknown items between quotation marks as if they were names (“an item”).

## Tests

- New: `ConsentDialogDirectionTests`, `ConsentRequestKindTests` (`TESTS.md` §4.6), cases for long paths and escaped data in `ElevationConsentTextTests`.
- Five acceptance tools of `tests/FileCat.NativeAcceptance` waited for titles of operations with straight quotation marks, which L-B3 had changed; they accept
  both now. A script then searched all tests, tools and scripts for pieces of old texts that no catalog holds any more: nothing else is out of date.
- The part on its own branch, before it was joined: `FileCat.Platform.Windows.Tests` 1,905 passed, 1,096 skipped; `FileCat.Core.Tests` 12,850 and 1,738;
  `FileCat.Terminal.Tests` 592, 680 and one failure that did not come back; 84 classes of `FileCat.App.Tests` 793, 242 and three failures of this
  computer's drive C: (Windows error 1920; 11 of 11 pass on another drive).

## The language "qps-ploc" on the screen, with L-B4, L-B5 and L-B8

State `c88d056e8`: the desktop sweep and the terminal's frames in English and in "qps-ploc", with the ordinary rights of the account. The check ran
twice, with the texts of the parts L-B4a, L-B4b, L-B7a, L-B7b and L-B8a and with the texts of the whole program before any conversion.

| | Texts shown | In brackets | Listed with these parts' texts | Listed with all texts |
|---|---:|---:|---:|---:|
| Desktop sweep, 1280×720 | 57,318 | 6,678 (303 different) | 5,975 places, 99 texts | 16,168 places, 921 texts |
| Terminal frames | 5,580 | 272 (67 different), some of them rows with the terminal's own "[name↑]" | 239 places, 39 texts | 2,274 places, 701 texts |

A script looked for the code of a later part that writes each listed text. What it could not name was read: sizes ("3.1 KiB"), the Registry's own names
HKLM and HKU, times after a label in brackets, folders of the sample, the name and build of Windows, and rows that the two programs still put together
("Copy 3 items", "Done: 1 hashed"). **No listed text belongs to a converted part.** These parts seldom show in the pictures: most of their texts are refusals,
reports about special files and windows with administrator rights.

The comparison of the layout with the English run gives 1,739 places that English lacks (1,572 truncated, 99 clipped, 68 overlapping); with L-B3 there were
1,738. The two "qps-ploc" runs mark exactly the same places, so the one is a difference between the two English runs.

## The whole solution on three systems

State `c88d056e8`, that is with main up to `0a1a80201`, all with `Gate!=release`; Windows with the ordinary rights of the account.

| Tests | Windows: passed, skipped, failed | Linux x64 (WSL) | macOS ARM64 |
|---|---:|---:|---:|
| FileCat.App.Tests | 4,517, 359, 0 | 4,371, 501, 4 | 4,347, 529, 0 |
| FileCat.Application.Tests | 24, 26, 0 | 48, 2, 0 | 28, 22, 0 |
| FileCat.Core.Tests | 12,873, 1,738, 0 | 13,937, 669, 0 | 13,835, 771, 0 |
| FileCat.Localization.Tests | 2,348, 1, 0 | 2,343, 6, 0 | 2,343, 6, 0 |
| FileCat.Platform.Windows.Tests | 1,905, 1,096, 0 | | |
| FileCat.Remote.Tests | 2,692, 228, 0 | 2,576, 344, 0 | 2,838, 82, 0 |
| FileCat.Rendering.Tests | 1,164, 11, 0 | 1,163, 12, 0 | 1,160, 15, 0 |
| FileCat.Terminal.Tests | 593, 681, 0 | 1,232, 41, 1 | 572, 702, 0 |
| Together | 26,116, 4,140, 0 | 25,670, 1,575, 5 | 25,123, 2,127, 0 |

What failed on Linux, and what was done:

- Three cases of `ColumnProfileTests` and one of `OwnerColumnTests`: the list of the columns that a profile can take was a static list of **rendered** titles, and on
  Linux a test in "qps-ploc" asked for it first. The program fixes its language before that, so no user could see it. `317b88444`: the list keeps the texts, and rule
  A-13 of the analyzer looks into functions that a static initializer hands to LINQ or to a method of a collection. It finds no other place in the product.
- `TerminalReplaceTests.Replace_keeps_the_previous_version_as_a_note_…`: the line is one word longer since rule E-04 and breaks inside the words that the test looks for.
  `00e0730dc`: the test reads a wide frame.
- With both corrections on Linux: the whole of `FileCat.Terminal.Tests` 1,233 passed and 41 skipped, 72 tests of the four classes around the columns 71 and 1,
  `AnalyzerTests` 58; on Windows 85 tests of these classes and one of `FileCat.Rendering.Tests`, all passed.
- `e5d569a95` changed four placeholders of rows after the whole runs (names and folders that stay whole): on Windows 255 tests of the classes about it passed and
  34 were skipped, `FileCat.Localization.Tests` 2,348 and 1.

Skipped tests need another system, a prepared account, a device or a virtual machine; none is new. The 26 projects outside the solution build as before (the comparison
program `eng/TerminalHostComparison/Consolonia` does not build on `main` either). The cheap steps of the CI jobs `producer-policy` and `gitlab:generated-files` passed here.

### Start-up

All builds were published on the same day with the same options and started on an invisible desktop, on eight processors that nothing else of this work used.

**Each unit**, eleven builds in turn, 120 rounds; the same build stood in the rounds twice as the control (−2.60 ms, 95 % interval −10.2 to +2.1):

| Unit | Builds | Median paired difference (95 % interval) | Private bytes |
|---|---|---|---|
| L-B1 | `027084bed` → `41401b8cc` | +1.30 ms (−9.4 to +15.1) | +243,712 |
| L-B2 | `41401b8cc` → `3845c6b67` | −3.55 ms (−10.1 to +4.7) | +423,936 |
| L-B6 | `3845c6b67` → `01b0e5772` | +0.05 ms (−7.6 to +6.7) | +282,624 |
| L-B3 | `01b0e5772` → `2a05b54a4` | +6.20 ms (−0.4 to +16.1) | +1,796,096 |
| merge of `main` (1.2.0) | `2a05b54a4` → `37d5c6f52` | +15.65 ms (+8.3 to +22.5) | +194,560 |
| L-B8 | `37d5c6f52` → `7a68a6da0` | +0.20 ms (−9.3 to +4.2) | −20,480 |
| merge of `main` | `7a68a6da0` → `4d21452f2` | −2.05 ms (−7.9 to +4.3) | +208,896 |
| L-B5, L-B4 | `4d21452f2` → `9bf4132cf` | +3.70 ms (−2.8 to +6.7) | +67,584 |
| L-B7 | `9bf4132cf` → `00e0730dc` | −0.40 ms (−5.2 to +5.9) | +129,024 |

No unit is above 10 ms.

**The whole work against `main`** (`4558f2c7a`: `main` at `0a1a80201` with the measuring code of L-A6), `Measure-Startup.ps1`, 240 pairs: **+24.75 ms** (95 % interval +16.2 to +30.8) and +2,228,224 bytes for `00e0730dc`. That is nearly the whole budget of 25 ms, so the cause was looked for:

- A sampling profile and the trace of the garbage collector showed a full collection that `main` makes before the window exists, and that the new build often made while the
  window was built, where it takes 12 to 16 ms instead of 3. The number of large arrays decides when it comes, and every start copied the descriptors of all message tables,
  1,007,741 bytes, into such arrays, although only a stored text needs them. §4.2 of the plan had meant them to stay in the assembly.
- `0c61812d1`: a table asks for these bytes when it needs them (`StaticBytes`). A profile without `language.json` costs no exception any more either (2 ms). Tests:
  `MessageTableTests.Asks_for_the_descriptors_once_and_only_for_a_stored_text`, `LanguageChoiceFileTests.Missing_file_throws_no_exception_inside`.
- Before and after the correction, 100 rounds in turn: −20.7 ms (95 % interval −30.4 to −11.9).

**The result, `STARTUP` with 240 pairs, `main` → `0c61812d1`: +13.20 ms (95 % interval +1.5 to +26.1) and +600,064 bytes.** What is left are small costs: the list of languages
(1.5 ms), the texts of the commands and of the key bar (about 4 ms), the message tables (3 ms). `FileCat.Localization.Tests` with the correction: 2,350 passed, 1 skipped.

## Not run

- The 1,096 Windows tests that need a prepared virtual machine or a fixture, and a real consent window with administrator rights.
