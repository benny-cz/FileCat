# L-B1: values instead of words

2026-12-23. Branch `l10n/MR-B1-typed-values`. Commits: `3d13978d8d8ed573ac38e45b9bc2c4d2518f0152` (the fixtures), `e3d34b22bafa801659994b20b58e8cfc2ef38699` (the libraries), `51b79ea98a5144d2c5741c83ba1b29bcbfdf80f8` (the desktop app),
`33dd3bd0895dbafdf4bd14ecfd718297e3a3d72b` (the terminal), `41401b8cc2404d837f094dcbc9dc9eb71b791520` (existing terminal tests).

## Result

The package is done. No place in FileCat decides any more by reading a text that it shows, and no value is stored as people read
it. The packages that follow can translate a text without changing what the program does.

- **In the libraries, the desktop app and the terminal** the places of `CONVERSION_RULES.md` §5 that belong to this package ask an
  enum, a flag, a key or an exception's reason. §5.2.1 there lists what was built and under which name.
- **Key chords** are stored in one invariant form (`Ctrl+Alt+PageDown`) and shown with the key names of the language. The Settings
  box shows names, reads both forms and saves the invariant one. Every file that an earlier version wrote still loads.
- **Errors** have a class of their own (`ErrorClass`), and `ErrorText.ForPeople` is the one place that words a foreign exception.
- **What an English user can notice:** two things, both listed below.

## Changed English texts

| Where | Before | Now | Reason |
|---|---|---|---|
| The keyboard reference and the dialog that changes a shortcut, in the part that names the default | The stored form: Delete, Shift+Delete, Ctrl+Delete, Insert, Ctrl+Shift+PageUp, Ctrl+Shift+PageDown, Escape, Back, Ctrl+Comma | The shown form, as in every menu: Del, Shift+Del, Ctrl+Del, Ins, Ctrl+Shift+PgUp, Ctrl+Shift+PgDn, Esc, Backspace, `Ctrl+,` | Rule E-05: one name per key. 12 of 184 default shortcuts |
| The terminal's page "Key capture", and in its Help the keys that a person gave to a movement | Backspace | Bksp | The terminal's own name for that key, which its hint rows use already |

Every other text is byte for byte what it was. The proof for texts that several values make: a comparison of the old and the new
build by reflection for the 229 commands' groups, the 184 default shortcuts and the 160 pairs of role and result of the terminal's
eight themes, and the existing tests of the texts.

## Three flaws that went with the text tests

- A shortcut with the comma key was lost when Settings was saved, because the list of shortcuts was cut at every comma.
- Settings refused a saved filter with an invalid name but selected another filter.
- On a Windows in another language than English, Enter on a share that denied access read the folder again instead of offering the
  sign-in: the program looked for the English words of the error.

## The fixtures

Written by the unchanged program before any code changed (commit `3d13978d8`), except the terminal's key file.

| File | What it holds |
|---|---|
| `tests/FileCat.Core.Tests/Baseline/key-display-names.tsv` | 181 key chords with the names that version 1.2.0 showed on Windows and Linux and on macOS |
| `tests/FileCat.App.Tests/Baseline/settings-keybindings.json` | A settings file with a changed shortcut |
| `tests/FileCat.App.Tests/Baseline/profile-tokens/` | Settings, workspace and a saved analysis view with the second choice of every stored token |
| `tests/FileCat.Terminal.Tests/Baseline/terminal-keys.json` | A key file of the terminal, written by hand: `filecat-tui` only reads this file and has no code that writes it. `TerminalKeyFileTests.Written_file_holds_invariant_forms` therefore writes one from every default chord's stored form |

`.gitattributes` keeps every `Baseline` folder at line feeds. The two throwaway test classes that wrote the files were not committed.

## The rows of CONVERSION_RULES.md §5

Tests with a row's number in their name ask the producer and the consumer. "Now" names the member; the details stand in §5.2.1 there.

| Row | Now | Tests |
|---|---|---|
| T-01 | `DriveKind` on `DriveTag`; icons, the size cell, the start view and the panel's detail line read it | `DriveKindTests`, `RowKindTests.T01_…` |
| T-02 | `DiskBus` with `DiskBuses.OfWindows` and `.OfDiskutil`; a bus that FileCat has no name for keeps the system's word | `DiskBusTests` |
| T-03 | `DiskSpaceViewModel.IsPlainlyObserved`, `.IsAmountUnknown` | `RowKindTests.T03_…` (2) |
| T-04 | `AnalysisTableColumn`, `DiskSpaceWindow.ColumnTitle` | `RowKindTests.T04_…` |
| T-05 | `_progressStatus`, `DiskSpaceWindow.StatusAfterProgress` | `RowKindTests.T05_…` |
| T-06 | The stored chart names stay tokens; `AnalysisSavedCatalog.DecodeEntry` reads the baseline's file | `TokenChoiceTests.T06_…` |
| T-07 | `EditSaveProblem` as an exception's reason, `JobRequest.IsEditSessionCommit`, `EditUnsupportedKind` | `TypedProblemTests` (Core, Application, App) |
| T-08 | `InterruptedJob.AdvisesNewTransfer` | `RowKindTests.T08_…` |
| T-09, T-10, T-11, T-12 | `AboutFactKey`, `AppearanceTransferKind`, `CompareInputField`, `OverlayLineKind`; "all categories" is no category | `RowKindTests.T09_…` to `T12_…` |
| T-13, T-51 | `PanelRuleField` from `AppearanceCustomizationPolicy.ValidRule` | `TypedProblemTests.T51_…`, `TokenChoiceTests` |
| T-14 | `SavedFilterProblem` with `FilterDefinitionField` | `TypedProblemTests.T14_…` (3) |
| T-15 | `SyncPlanner.IsEmpty` | `RowKindTests.T15_…` |
| T-16 | `VerificationFindingKind` | `TypedProblemTests.T16_…` (Core, App), `VerificationTests` |
| T-17 | `LocalCopyDraft.CanRead` by `ErrorClass` | `TypedProblemTests.T17_…` (Application) |
| T-18, T-19, T-49 | `ArchivePasswordProblem`, `IsRequirementRefusal`, `IsEfsRefusal`; the word "password" is searched only in the archive library's own exceptions | `TypedProblemTests` (Core) |
| T-20, T-56 | `StateFileKind`, `StateSaveProblem` | `StateFileKindTests`, `TypedProblemTests.T20_…` (App) |
| T-21 | `CatalogNames.Matches` is there; the four comparisons stay until their files are converted | `CatalogNamesTests`, `LocationNameTests` (Core, Platform.Windows) |
| T-22, T-54 | `InspectionField.Key`, `InspectionSection.Key`, the names in `InspectionSection.Keys` | `FieldKeyTests` (Core) |
| T-23, T-64 | `NtfsLog.Keys`; `entriesDiffer` in the comparison of permissions | `FieldKeyTests` (Core, Platform.Windows) |
| T-24 | `RecoveryVolume.FileSystem` is null when it is unknown | `TypedProblemTests.T24_…` (2) |
| T-25 | `KeyTrust` | `TypedProblemTests.T25_…` |
| T-26 | `BrokerPurpose`; the reason is worded for the purpose where it is made | `TypedProblemTests.T26_…` (Platform.Windows) |
| T-27 | `AutomationRowKind` | `RowKindTests.T27_…` (2) |
| T-28 | `QuickViewPane` keeps the facts and the note apart and joins them once | `RowKindTests.T28_…` |
| T-29 | `TipLine` with `TipLineKind`; every tooltip is a list of lines | `RowKindTests.T29_…`, `ReparsePresentationTests`, `ColumnTooltipRenderingTests` |
| T-31 | `KeyChord.ToString` is the stored form; `KeyNames` shows and reads names; `KeyChord.ToDisplayString` and `DisplayNames` are gone | `KeyChordStoredFormTests`, `KeyBindingStorageTests`, `TerminalKeyFileTests`, `KeyNamesTests` |
| T-33 | The test was dead (no code sets such a status) and is removed | `TerminalStateTests.T33_…` |
| T-34 | The row's family | `TerminalStateTests.T34_…` |
| T-35 | `_statusIsDeviceReread` | `TerminalMtpDownloadTests.Failed_device_refresh_…` |
| T-36 | `LocalTerminalSession.IsPlainDenial` | `TerminalStateTests.T36_…` (2) |
| T-38 | `InspectionLine.Key` | `FieldKeyTests.T38_…`, `TerminalStateTests.T38_…` (9 cases) |
| T-40 | `PaintedTheme.Resolution` by `TerminalRole` | `TerminalStateTests.T40_…`, `TerminalThemeResolutionTests` |
| T-42 | `EncodingGuess.Kind` | `EncodingGuessKindTests`, `TerminalStateTests.T42_…` |
| T-50 | `notFound` beside the problem | `TypedProblemTests.T50_…` (2) |
| T-52 | `SettingsPage` in the tab's `Tag` | `TokenChoiceTests.T52_…` |
| T-53 | `AnalysisTabItem.BaseName`; two style classes on the buttons of an interrupted operation | `TokenChoiceTests.T53_…` |
| T-55 | `CommandCategory`, ten members | `CommandCategoryTests`, `RowKindTests.T55_…`, `KeyboardReferenceTests` |
| T-57 | `FileListRule.Id` and `.BuiltInId` | `TokenChoiceTests.T57_…` (3) |
| T-62 | `HexEditorWindow.IsSaving` | `UnsavedWindowTests` |
| E-04 | `BinKind`, `RecycleText.Kind` | `BinKindTests` |
| §4.8 | `ErrorClass`, `ErrorText.ForPeople`, the area `Core.Errors` with four messages | `ErrorClassTests`, `ErrorTextTests` |

## Findings of the text-flow report that no row named

The report lists every comparison, search, cut and dictionary lookup on a text. These fitted the pattern of a row and were settled by it:

| Finding | Now | Pattern of |
|---|---|---|
| A cabinet's missing part, an archive that expands too far, an EFS refusal, a file that is no regular file | `CabReadProblem`, `MemberLimitProblem`, `ArchiveWriteException.IsEfsRefusal`, `ArchiveFileProblem` | T-18 |
| An edit record that cannot be used, by its explanation | `EditSessionRecord.UnsupportedKind` | T-07 |
| The start-up guard's refusal | `LaunchSetupProblem` | T-20 |
| A lease that another process holds | `inUse` beside the text | T-50 |
| Deleted NTFS data whose length is unknown | `RecoveryItem.IsValidDataUnknown` | T-24 |
| The registry view in a job's text | `RegistryImport.ViewToken` | T-57 |
| Whether a cabinet's hash matches; the "Build ID" note of an ELF file | A local `bool?`; a field key | T-64, T-22 |
| The desktop's protocol names (SFTP, FTPS, FTP) cut out of a longer name | `RemoteProtocols.ShortName` | T-04 |
| A gesture cut at a comma in two tooltips | The gesture is no longer cut | T-31 |
| Enter on a share that denied access | `MainViewModel.DeniedShare` | T-36 |
| Help's page found by its heading (23 headings in the terminal) | `HelpSection`, `HelpParagraph` | T-52 |
| The terminal's "not found" for a clipboard program | `TerminalHandoff.Resolve` tells it | T-50 |
| Whether the person chose the terminal's drawing characters, by the reason's words | `TerminalGlyphs.Chosen` | T-64 |
| The names of basic Windows rights compared and replaced | `WindowsAccessKind` | T-02 |
| " inside" cut from a count of losses | `LocalTerminalSession.RecoveryInsideCounts` | T-28 |

## The report before and after

`filecat-l10n inventory --text-flow`, 25 s for the whole product.

| Operation | Before | After |
|---|---:|---:|
| join | 1,584 | 1,646 |
| compare | 939 | 866 |
| search | 246 | 215 |
| cut | 30 | 23 |
| parse | 22 | 22 |
| case | 9 | 9 |
| pad | 1 | 1 |

- **139 rows went, 90 came:** 88 of the new ones are joins, most of them the same join at a new place; the other two compare a scheme
  and a word of macOS' `diskutil`.
- **The 1,136 rows that are no joins were read.** 1,064 compare values that are no texts: schemes, command, theme and column IDs,
  stored tokens, paths, names of files and members. In 72 the literal reads like a text. They are: words that other programs, file
  formats and servers write (registry headers, Total Commander and Salamander settings, PGP and minisign lines, `smbclient`,
  FluentFTP, SSH.NET, X11); stored tokens (`Culture`, `Comfortable`, `Sunburst`, `Rows`, `ReadBack`, the kinds and attributes of a
  panel rule); and the rows of later packages: T-21 (2), T-37 (1), T-43 (4), T-44 (2).
- **Joins** are step 1 of every conversion part and stay until then.

## Tests

Each commit's classes ran when it was made: the new ones and the existing ones that touch what it changed. The whole solution runs
once for the merge request, after its last package; its numbers stand in that package's receipt.

| What | System | Passed | Skipped | Failed |
|---|---|---:|---:|---:|
| Libraries (`e3d34b22b`): classes of seven projects | Windows | 2,540 | 923 | 0 |
| | Linux | 819 | 119 | 0 |
| | macOS | 776 | 148 | 0 |
| Desktop app (`51b79ea98`): every class of the App, Core, drawing and Application tests that touches a changed file | Windows | 3,921 | 352 | 0 |
| The same: its five new classes | Windows | 111 | 0 | 0 |
| The same: the changed and the new classes | Linux | 382 | 6 | 0 |
| Terminal (`33dd3bd08`, `41401b8cc`): the whole terminal project | Windows | 488 | 676 | 0 |
| | Linux, ten runs with one processor each | 1,127 each | 37 each | 0 |
| The whole localization project (`333c2d05b`) | Windows | 2,328 | 1 | 0 |
| The same (`41401b8cc`) | Linux | 2,322 | 6 | 0 |

- **Skipped** are cases for another system, most of them the terminal's: its private terminal needs Linux. The localization test skipped
  on Windows and on Linux (`Release_form_has_no_test_language`) needs a second build in the release form, which the CI job makes. The other
  five on Linux are three of the layout script, which needs PowerShell, and two of Windows' preferred languages.
- `VerificationTests` in the elevated shell of the workstation: 14 of 42 fail with the old and the new code alike, because an elevated
  process saves no settings. At medium integrity all pass.
- The fifteen projects outside the solution build without a warning. The desktop app's commit was also built alone.
- The six checks (`generate`, `sync`, `docs`, `validate`, `check`, `ratchet`) end with 0 errors and one accepted warning.
- **Gate G-EX10-STRERROR** ran: [its receipt](G-EX10-STRERROR.md). The default stands.

### Existing terminal tests that pressed a key too early

Two CI jobs of Stage A's merge request ended red with three terminal tests that this work had not touched. The whole terminal
project was then run on one processor per process, which shows such races within minutes: fifteen tests pressed a key while the
program still read in the background. Each now waits for the state that its next key needs. No check got weaker, and two got
stricter: they hold the lanes on which FileCat reads, so that nothing can be read behind their back. The list stands in the
ledger.

What the runs also showed: **the terminal reads the facts of a panel's rows twice** when a frame is drawn while they are read,
because that frame asks for them again (`LocalTerminalSession.Facts.cs`, `FactsFor`). The second answer equals the first; it costs
time on a slow mount. It is not changed here and is listed for a later release.

## Decided on the way

- **`ForPeople` returns the whole foreign message**, escaped. The plan's `LocalizedText.Foreign` cuts at 256 characters, and until every
  component makes its exceptions with `Fault`, FileCat's own longer sentences pass through it.
- **The error class stays a token in `JobIssue.Cause` and `ErrorRequest.ErrorClass`,** which journals hold and the terminal shows;
  code compares it with `ErrorClass.X.Token()`.
- **`KeyNames.TryParseDisplay` tries the shown names first,** because `KeyChord.TryParse` takes any word for the name of a key. A
  modifier alone is refused. A word that no table knows is still taken for a key's name, as before.
- **T-36 is narrower than its row.** The row's condition would have shown "permission denied" for FileCat's own refusals too, which say
  more; the runtime's own denial alone gets the two words, as today.
- **T-53's second site uses style classes** instead of an enum in `Tag`, because `Tag` holds the row's item.
- **A tooltip line has three kinds,** not two: the line that names a source was found by its words as well.
- **`CommandCategory` has ten members,** not the eight that the row listed: "Find" and "Disk usage" are groups too.
- **Decisions behind windows were moved into `internal static` members,** as `TESTS.md` §4.5 asks: `StatusAfterProgress`, `ByteRangeProblem`,
  `OtherKind`, `SaysHowToSave`, `DeniedShare`, `LinuxExtentSection`, `MacEntryProblem`, `SetBack`, `SharedMembers`, `StaticFactsText`,
  `IsPlainDenial` and others.
- **Names of enums that a person sees** are written as `<Enum>Text.DisplayName` from the start and return `string` until their file is
  converted, so that package changes the type only.
- **The V-17 warning for `Core.Errors.Errno` stays:** `FORMATTING.md` §13 fixes the text "errno {number}".
- **`positions.json` has 964 sinks** (952 before): the new members got their roles, eight stale rows went.

### The ratchet's record

Six exemptions are new; each is a value that is technical by design.

| Project | Exemptions | Findings | The new exemptions |
|---|---|---|---|
| FileCat.App | 0 | 11,898 → 11,889 | none |
| FileCat.Archives | 0 → 1 | 1,087 → 1,081 | The word "password" in the archive library's own exceptions (`ArchiveFormats.cs:766`) |
| FileCat.Core | 1 → 4 | 13,366 → 13,323 | The token of an `ErrorClass`; the field keys of the inspectors; those of the NTFS log |
| FileCat.Platform.Windows | 0 → 1 | 3,664 → 3,640 | The token of a registry view |
| FileCat.Recovery | 0 → 1 | unchanged | The name of a file system as the disk gives it |

## Where the plan's text was corrected

- `CONVERSION_RULES.md` §5.1: T-05, T-16, T-29, T-33, T-34, T-35, T-36, T-38, T-53, T-55; §5.2.1 is new; §5.3 says that a shown name is
  tried before `KeyChord.TryParse`.
- The main plan: §4.8 on what `ForPeople` returns until L-B16; Q-L-B1-13.
- `TESTS.md` §4.5: where rows of `FileCat.Archives`, T-35, T-42's producer and the names of Windows rights are tested.

## What L-B2 found afterwards

[L-B2](L-B2.md) corrected three slips of this package before any release: a toolbar tooltip that showed the stored form of its chord,
a second question mark before an uncertain signature, and two test classes that the selection of classes above had missed
(`MetadataTests`, `MoreInspectorTests`). Since then each part of FileCat.Core runs the whole Core project.

## For later packages

- **L-B4b, L-B6:** the signed note of a cabinet (`ArchiveProvider.cs:273`), the RAR warning about missing volumes (`RarReader.cs:112`) and
  the loss notes of a recovery (`RecoveryProvider.cs:555`, `Model.cs:132`) are compared with a text that the same process made. By the
  pattern of T-65 the converting package compares the two `LocalizedText`s.
- **L-B10, L-B11:** the same for `MainViewModel.Archives.cs:631` and `DropTargetAdmission.cs:25`. `OverlayDialogService.ReviewLine` still
  finds a label at the start of a line, for its bold face only.
- **L-B12 to L-B14:** the same for `ArchiveEdit.cs:609, 638`, `DiskUsageExport.cs:197`, `RemoteEdit.cs:616, 648`, `Hex.cs:139, 261`,
  `HexRecovery.cs:103`, `PathChecks.cs:326`, `LocalTerminalSession.cs:758, 2290`, `Display.cs:1008`, `ViewerInspect.cs:129`, `Sync.cs:283`,
  `Facts.cs:306`, `ArchiveRead.cs:114, 217` and `Program.cs:473`.
- **T-21:** `CatalogNames.Matches` has no caller yet. The packages that convert `ComputerProvider.cs:53`, `UnixNetworkProvider.cs:79`,
  `RecycleBinProvider.cs:160` and `WindowsNetwork.cs:53` write the calls. On Linux and macOS the list of drives is shown as "Computer",
  but typing that word does not open it; `CatalogNames.Matches` with the shown name cures it.
- **First letters:** `Executors.cs:2419` and `MtpProvider.cs:202` raise the first letter of a text that another member made.
- **L-B7, L-B16:** the sentence "Portable FileCat cannot run drives directly" is kept word for word and wants a better one.
- **Ratchet:** the six exemptions of commit `e3d34b22b` stay; everything else that L-B1 marks changes no count.
