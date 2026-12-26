# L-B9: services, controls and start of the desktop program

2026-12-24. The part (L-B9a) converts `src/FileCat.App/Services`, `Controls`, the start-up code and the themes, without the files of Disk usage. It was made on top of L-B7 (`c88d056e8`) and stands
after L-B12's first half in the history. The mark `safety` was set with it.

## The result

| | Before | After |
|---|---|---|
| `check --package L-B9a` | 2,333 findings (A-01 2,240, A-04 21, A-06 3, A-07 1, A-08 41, A-09 9, A-12 18) | 0 |
| Messages in the five areas | 0 | 985 |
| Calls of `LocalizedText.Rendered` in these files | 5 | 23 (listed below) |

`part:L-B9a` is under `converted` in `ratchet.json`. `FileCat.App` may have 291 exemptions now, `FileCat.Core` 768 (one more); the reasons are below.

| Area | Messages | With a plural | With a selector | As `LocalizedText` (`deferred`) | `safety` |
|---|---|---|---|---|---|
| `Startup` | 48 | 1 | 2 | 46 | 11 |
| `SettingsImport` | 44 | 4 | 1 | 42 | 0 |
| `Services` | 210 | 10 | 10 | 179 | 91 |
| `Controls` | 326 | 7 | 13 | 234 | 11 |
| `ReportText` | 357 | 17 | 12 | 192 | 111 |
| **Total** | **985** | **39** | **38** | **693** | **224** |

By role: label 248, report 201, error 181, status 100, notification 85, accessibleHelp 41, accessibleName 32, tooltip 31, column 25, announcement 10, title 8, button 8, menuItem 7, dialogBody 5, choice 2, proposedName 1. `FileCat.Core` has 14 new messages in `Names` (the words of 13 enums and of the sort fields) and two changed notes (`Metadata.NoReparseType`, `State.PortableDataFolderRootNotWritable`).

**Attributes** that the package added (counted in the added lines of `src`, without the generated files): `[Technical]` 170 (168 of them in `FileCat.App`), `[return: Technical]` 22, `[DisplayText]` 30, `[Tokens]` 9. Reasons, by group: names that Windows, Linux, macOS, Avalonia, WebKit and
Git use (window classes, properties, D-Bus names, environment variables, file names); keys of columns, themes, palettes, commands and automation; identities, versions and digests that a report quotes; codes of the picture worker and of
the archive worker; command lines of helper processes; log lines; the names of formats in the imports from other file managers. `[Tokens]`: `DescendantFocusAutomation.cs` (three classes), `AdministratorWindow`, `ArchiveWorker`,
`PictureRefusal`, `UpdateCheck`, `WindowsContextMenu`, `StartupOptions`.

**Markers** (82 in these files):

- **`technical`, 63 on a line:** a program's own name 4; the answer of `--version`, which scripts and package tests read 2; a line of the log 2; the census's diagnostics 5; a style class 5; names of files, folders and programs of Linux, macOS,
  Git and WebKitGTK 15; an environment variable or command line of WebKitGTK 3; names in the Registry, of window classes, mutexes and drag formats 5; keys and parts of keys of the theme's colors 2; refusals inside the worker process 4 and
  the decoder's own message 1; and once each: hexadecimal digits (2 places), names of font families, a sample that measures the font, the automation ID of a row, a field of Git's output, a section of Git's configuration, the section
  names of an INI file, the name and version of a file format, the diagnostics archive that support reads, a line that a test of the helper reads, Avalonia's exception text (T-30), the longest tooltip (decision 20) and others.
- **`technical` for a whole file, 6:** `Controls/AtSpiApplicationParent.cs`, `Controls/MacLayoutNotices.cs`, `Services/LinuxPictureProcessPolicy.cs`, `Services/NativeBenchmark.cs`, `Services/PictureWorkerLifetime.cs`,
  `Services/SyntheticListingProvider.cs` (the accessibility bus, AppKit's class names, the worker's own process, and two benchmarks that a developer runs).
- **`same-process`, 4:** the search over shown text in `CommandSearch.cs` 3 (row Q-L-B9-1); the tooltip on the screen is compared with the new one 1. **`stored-form`, 1:** the name of a profile in the settings.
- **`pending`, 8 in these files and 1 in `ViewModels/MainViewModel.cs`:** `MainViewModel.Notify(string, bool, string?)` (L-B10b) and eight helpers of `Formatters` (decision 22).

**Codes of the picture worker (T-59, row Q-L-B9-5).** Sites in `src/FileCat.App/Services/PictureWorker.cs` unless another file is named. `PictureWorkerReasonTests` covers every code.

| Site (line) | Condition | Code | What the window says |
|---|---|---|---|
| 52, 54 | The worker still has rights of root, or cannot tell | `rights` | the general sentence of the worker's rights |
| 63 | More bytes than the limit | `too-large:<whole MiB>` | it is larger than {limit}, which is more than FileCat shows. |
| 91 | The bytes do not begin with `%PDF-` | `no-pdf-header` | it has no PDF header. |
| 96 | The PDF has no such page | `page-unavailable` | the requested PDF page is unavailable. |
| 100 | A page without a usable size | `page-size` | the PDF page declares an invalid size. |
| 158 | The decoder does not know the format | `unsupported-kind` (new) | FileCat does not show this kind of picture. |
| 158 | Any other failure to open | `damaged` (new) | it is damaged or not a picture. |
| 160 | Width or height of 0 or less | `no-size` (new) | it declares no size. |
| 162 | More than 100 megapixels | `too-many-pixels:<width>x<height>` (new) | at {width} × {height} pixels it is larger than FileCat shows (100 megapixels). |
| 175 | The decoder ends with another result | `undecodable:<result>` (new) | it could not be decoded ({result}). |
| 70; `LinuxPictureSandbox.cs` 87 | Any other exception | `decoder:<message>` | the message as it is |
| written nowhere | An unknown or empty line counts as this one | `failed` | it could not be decoded. |

## Changed English texts

447 of the 1,146 old texts differ in form; every line of that list was read twice. What is not named here is the same English put together differently.

In the left column `{0}`, `{1}` … stand for the old expressions.

**E-01, quotation marks around a name** (8)

| Message | Before | Now |
|---|---|---|
| `Startup.XDisplayRefused` | FileCat could not open a window on the X display "{0}": the X server did not accept the connection. … | FileCat could not open a window on the X display “{display}”: the X server did not accept the connection. … |
| `Startup.AnotherSessionOwnsWorkspaceAutosave` | Another FileCat session owns the usual workspace autosave. This window saves its layout as named workspace '{0}' so it can be opened later. | Another FileCat session owns the usual workspace autosave. This window saves its layout as named workspace “{name}” so it can be opened later. |
| `Services.RuleContrastTooLow.nameOnActivePanel` | Rule '{0}' name on {1} active panel has {2}:1 contrast; it needs at least {3}:1. Try {4} or choose a different background. | Rule “{rule}” name on {theme} active panel has {ratio}:1 contrast; it needs at least {minimum}:1. Try {color} or choose a different background. |
| `Services.RuleContrastTooLow.nameOnInactivePanel` | Rule '{0}' name on {1} inactive panel has {2}:1 contrast; it needs at least {3}:1. Try {4} or choose a different background. | Rule “{rule}” name on {theme} inactive panel has {ratio}:1 contrast; it needs at least {minimum}:1. Try {color} or choose a different background. |
| `Services.RuleContrastTooLow.iconOnActivePanel` | Rule '{0}' icon on {1} active panel has {2}:1 contrast; it needs at least {3}:1. Try {4} or choose a different background. | Rule “{rule}” icon on {theme} active panel has {ratio}:1 contrast; it needs at least {minimum}:1. Try {color} or choose a different background. |
| `Services.RuleContrastTooLow.iconOnInactivePanel` | Rule '{0}' icon on {1} inactive panel has {2}:1 contrast; it needs at least {3}:1. Try {4} or choose a different background. | Rule “{rule}” icon on {theme} inactive panel has {ratio}:1 contrast; it needs at least {minimum}:1. Try {color} or choose a different background. |
| `Controls.NoItemsMatchFilter` | No items match the filter "{0}". (new line) Esc clears the filter. | No items match the filter “{filter}”. (new line) {esc} clears the filter. |
| `Controls.LoadingPreviewOf` | Loading preview of "{0}"… | Loading preview of “{name}”… |

**E-02, punctuation that glued pieces left** (2)

| Message | Before | Now |
|---|---|---|
| `ReportText.StorageIdentityFactsWithoutBinding` | volume {0}; binding "unavailable"; object {1} | volume {volume}; binding unavailable; object {object} |
| `ReportText.ContinuationChildIdUncertain` | Continuation child ID: "uncertain"; this predecessor cannot authorize another transfer or cleanup until lineage is explicitly reviewed. | Continuation child ID: uncertain; this predecessor cannot authorize another transfer or cleanup until lineage is explicitly reviewed. |

**E-05, the name of a key as a screen reader says it** (4)

| Message | Before | Now |
|---|---|---|
| `Controls.UpDownMoveFocus` | Up and Down move focus. | Up Arrow and Down Arrow move focus. |
| `Controls.LeftRightScrollColumns` | Left and Right scroll the columns; Shift with the wheel also scrolls columns. | Left Arrow and Right Arrow scroll the columns; Shift with the wheel also scrolls columns. |
| `Controls.CloseDialogHelp` | Cancel this dialog without applying changes. Esc also closes it. | Cancel this dialog without applying changes. Escape also closes it. |
| `Controls.PathLineHelp` | Alt+Up opens the keyboard-accessible ancestor menu; Ctrl+L edits the full location. | Alt+Up Arrow opens the keyboard-accessible ancestor menu; Control+L edits the full location. |

**E-06, a real singular** (18)

| Message | Before | Now |
|---|---|---|
| `Startup.RememberedWorkspaceSkippedFolders.one` | The remembered workspace skipped 1 unavailable or linked folders. | The remembered workspace skipped {count} unavailable or linked folder. |
| `Services.PreviousMoveCompletedInPart.one` | The previous move fully completed 0 of 1 items. Open Operations (Ctrl+J) to review or retry it, or select the remaining originals and Cut again. | The previous move fully completed {done} of {total} item. Open Operations ({operations}) to review or retry it, or select the remaining originals and Cut again. |
| `Services.DragOfLocalAndOtherItems.one` | The selection has {0} local and 1 non-file-system items. Copy or extract the complete selection to a folder with F5 first. | The selection has {local} local and {others} non-file-system item. Copy or extract the complete selection to a folder with {copy} first. |
| `Controls.BytesOfSideSelected.left.one` | Left file, offset 0x{0}, 1 selected bytes. | Left file, offset {offset}, {count} selected byte. |
| `Controls.BytesOfSideSelected.right.one` | Right file, offset 0x{0}, 1 selected bytes. | Right file, offset {offset}, {count} selected byte. |
| `Controls.ModifiedBytesUnsaved.one` | 1 modified bytes, unsaved | {count} modified byte, unsaved |
| `ReportText.IssuesWarnings.one` | 1 warnings | {count} warning |
| `ReportText.IssuesErrors.one` | 1 errors | {count} error |
| `ReportText.OnlySomeCommandResultsReadable.one` | Report warning: only {0} of 1 retained command results were readable at export time. | Report warning: only {written} of {total} retained command result was readable at export time. |
| `ReportText.OnlySomeDetailsReadable.one` | Report warning: only {0} of 1 retained details were readable at export time. | Report warning: only {written} of {total} retained detail was readable at export time. |
| `ReportText.SourceRootsNotRetainedInReport.one` | 1 source roots are not retained in this report; their paths may no longer be available after tracking closes. | {count} source root is not retained in this report; its path may no longer be available after tracking closes. |
| `Controls.CopiedSelectedBytes` | Copied 1 bytes selected as … | (when the size is one byte) Copied 1 byte selected as … |
| `Controls.CopiedVisibleBytes` | Copied 1 bytes in the captured visible lines as … | (when the size is one byte) Copied 1 byte in the captured visible lines as … |
| `Controls.BytesSelectedAt` | Left file: 1 bytes selected at 0x{0} | (when the size is one byte) Left file: 1 byte selected at 0x{0} |
| `Controls.SelectedBytesRange` | Selected bytes 0 through 0, 1 bytes | (when the size is one byte) Selected bytes 0 through 0, 1 byte |
| `Controls.SelectedSourceBytes` | Selected source bytes 0 through 0, 1 bytes | (when the size is one byte) Selected source bytes 0 through 0, 1 byte |
| `ReportText.ActualDataProcessed` | Actual data processed: 1 bytes (…) | (when the size is one byte) Actual data processed: 1 byte (…) |
| `ReportText.ExactEvidence` | Exact evidence: 1 bytes; SHA-256 {0} | (when the size is one byte) Exact evidence: 1 byte; SHA-256 {0} |

**E-09, digits by the person's regional format** (3)

| Message | Before | Now |
|---|---|---|
| `Controls.RowPosition` | 12345 of 20000 | 12,345 of 20,000 |
| `Controls.RowPositionSentence` | Item 12345 of 20000. | Item 12,345 of 20,000. |
| `Services.PictureDecodingTimeout.starting.other` | decoding it took longer than 30 seconds (its decoder took 2.5 s to start) | (with a Czech regional format) decoding it took longer than 30 seconds (its decoder took 2,5 s to start). |

**E-13, a size written by the formatting engine** (1)

| Message | Before | Now |
|---|---|---|
| `ReportText.RecordedSourceLength` | Recorded source length: 1234 bytes; Linux birth stamp: {0}. | Recorded source length: 1,234 bytes; Linux birth stamp: {0}. |

**E-08, words instead of members' names, in reports.** The old reports wrote the name of the enum's member. The lines are the same, but these words changed; members with one word stay as they were.

| Where | Before → now |
|---|---|
| recorded phase of an archive transaction | ReadyToPublish → Ready to publish; CommittedWithRetainedArtifacts → Committed with retained artifacts; NotCommitted → Not committed; RolledBack → Rolled back; NeedsReview → Needs review |
| recorded phase of a same-object archive update | SnapshotReserved → Snapshot reserved; SnapshotCreated → Snapshot created; TransactionOpened → Transaction opened; SnapshotSealed → Snapshot sealed; CommitIntent → Commit intent; CommittedWithRetainedArtifacts → Committed with retained artifacts; RolledBackWithRetainedArtifacts → Rolled back with retained artifacts; NeedsReview → Needs review |
| recorded phase of an archive artifact cleanup | DeleteIntent → Delete intent; NeedsReview → Needs review |
| recorded phase of an archive recovery | DeleteIntent → Delete intent; NeedsReview → Needs review |
| recorded phase of an archive restoration | CommitIntent → Commit intent; NeedsReview → Needs review |
| “Recorded state” in the review of an exchanged update | MetadataApplied → Metadata applied; ExchangeIntent → Exchange intent; NotPublished → Not published; CleanupIntent → Cleanup intent; NeedsReview → Needs review |
| verified target of an archive recovery | OriginalIntact → Original intact; PublishedIntact → Published intact; RestoredIntact → Restored intact |
| “Kind” and “Requested action” | CreateDirectory → Create directory; CreateFile → Create file; ArchiveUpdate → Archive update; ArchiveTest → Archive test; Elevated → Run as administrator; CreateLink → Create link; VerifyChecksums → Verify checksums; ApplyCommand → Apply command; VerifyBeside → Verify checksums and signatures; StorageTransform → Storage change; ReviewedAnalysisCopy → Copy of reviewed entries |
| outcome of an issue | CanceledBeforeChange → Canceled before change; PartiallyApplied → Partially applied |
| “Status” of a storage operation | UnknownRemainder → Unknown remainder |
| effect of an example; “observed effect” | AlreadySatisfied → Already satisfied; NotProcessed → Not processed |
| kind of a reason | WindowsLimitation → Windows limitation; FileCatBoundary → FileCat boundary; PermissionOrPolicy → Permission or policy; TransientFailure → Transient failure; IdentityChanged → Identity changed |
| state of an EFS key | MatchedAvailable → Matched available; InteractionRequired → Interaction required |
| reserved and sealed sidecars | AssessedSource → Assessed source; ExpectedOutput → Expected output; VerifiedOutput → Verified output; OriginEvidence → Origin evidence; CreationMetadata → Creation metadata |
| “Disposition” of a call | NotAttempted → Not attempted |
| “No-call reason” | StateChanged → State changed; PreparationFailed → Preparation failed |
| section of a permission report | VolumePolicy → Volume policy; FileCapabilities → File capabilities |

The other changes follow a rule in the same way:

- **E-02:** the size and date in the quick view have no " · " behind them when a file has no date; the text of the diagnostics preview does not end with a line break; the warnings of a list item do not begin with ", " any more (that comma
  belonged to the text in front of them).
- **E-06:** constant limits have a singular that English never shows (30 seconds, 100 megapixels, 128 items and so on).
- **E-09:** all counts of the operation, storage and permission reports, and "confirmed deletions x of y", follow the regional format; they were written with the invariant one. In a report that is kept as evidence they still are.
- **E-15:** inside a sentence a name is cut at 80 characters, a path at 160 and an outside text at 256. Names: `Startup.AnotherSessionOwnsWorkspaceAutosave`, `SettingsImport.CouldNotReadCompanionFile`, `Services.RuleContrastTooLow`,
  `Controls.LoadingPreviewOf`. Paths: `Services.ChooseVerifiedStateLocation`, `.StorageProviderCouldNotExposeItem`, `.SourceCouldNotBeVerified`, `.AdministratorLauncherMissing`. Outside texts: `Startup.InstanceFileNotLocked`,
  `.InstanceFileNotOpened`, `.InstanceLifetimeNotLocked`, `Controls.NoItemsMatchFilter`, `.ListFilter`, `.LocationInView`. Every path in a report, in the archive reviews' line and in the path line is whole.

## Members whose type changed

They are `LocalizedText` now (or `LocalizedText?`, a list of it, or an event that carries it, where the type is written out). Everything is internal to the program unless marked "Core".

**Notifications and program state**

- `MainViewModel.Notify(LocalizedText message, bool isError = false, string? actionCommandId = null)`; `Notify([DisplayText] string message)` for a text that a `[DisplayText]` member returned; the old
  `Notify(string, bool, string?)` stays with the marker `pending (removed by L-B10b, …)`.
- `AppServices.AdministratorTransferWarning`, `.AdministratorWorkspaceWarning`, `.AppearanceWarning`, `.ElevatedSaveNotice`, `.LocalStateVolumeRepairAdvice` (`LocalizedText?`), `.StateSaveFailed` (`event Action<LocalizedText>?`).
- `UpdateCheck.Result.Error`, `UpdateCheck.CouldNotCheck`; `CommandSearch.Detail`; `RateLimitInput.TryParse(…, out LocalizedText? error)`; `AdministratorFileRetry.Title`, `.ReviewText`; `RecoveryReviewRecord.Display`, `.OpenLabel`.

**Files, dragging, archives**

- `DropTargetAdmission.ChangedTargetMessage`, `.ExternalMoveRefusal`, `.StagedMoveRefusal` and the refusals of `.Hover`, `.Check`, `.CompletePaths`; `DragExport.PrepareAsync` (its refusal);
  `FileClipboard.TryBeginMove(out LocalizedText?)`; `PackEstimateResult.Text`.
- `IArchiveRetainedCleanupReview`: `.TargetDescription`, `.Title`, `.KeepSummary`, `.ActionLabel`, `.CompletedText`, `.Report(LocalizedText outcome)`; `.ArchiveLine` replaces `.ArchiveHeading` (a heading and the path became one line).

**Appearance, settings, diagnostics**

- `ThemePalette.DisplayName`, `.Description` (read-only now, looked up when asked); `ThemeManager.DisplayName`, `.Description`; `AppearanceContrastReview.Issue.Message`; `ImportReview.Notes`, `.Note`; `DiagnosticsBundle.Summary.Preview`, `.Preview(…)`.

**Reports**

- `ReportQuotes` (all members), `StorageOperationText.Action`, `.Scope`, `.Identity`, `.Completeness`, `.Details`; `PermissionOperationReport.PropagationScope`, `.DescribePropagation`, `.Describe`, `.TreeScopeLines`;
  `InterruptedRecoveryReport.ArchiveSummary`, `.RemoteUploadWarning`, `.LegacyZipReviewWarning`, `.RemoteUploadReviewWarning`; `StorageCallEvidenceText.EfsConsent`.

**Pictures and pages**

- `PictureDecoder.TimeoutText`; `PageView.Failed` (`event Action<LocalizedText>?`), `.LoadCompleted`; `IPageEngine.Loaded`; `PageEngines.Create`, `LinuxPageEngine.Unavailable`, `.Create`, `.SandboxSkippedHere`, `.Loaded`,
  `MacPageEngine.Unavailable`, `.Create`, `.Loaded`. The constant `PageEngines.NoDataFolder` became a message.

**File list, columns, viewers**

- `ColumnSpec.Header`, `.DisplayHeader`; `ColumnChoice.Description`; `ColumnDescriptions.For`, `.Known`; `HeaderHelpFor(…, KeyChord? detailsKey, …)` takes the key instead of its name.
- `FileListControl.ItemLocation`, `.ItemWarnings`, `.GitStatusLabel` (`LocalizedText?`); `HexCompareView.Status`; `HexView.SetEditingState`, `.SetSearchFeedback`, `.SemanticStatus`; `TextViewer.SelectionEnded`, `.SemanticStatus`;
  `ContentCopyResult.Error`, `.Describe`; `ContentCopy.CanceledMessage`.

**Start-up**

- `Program.NoDisplayMessage`, `DesktopAdmission.TryOpenInstalled(out LocalizedText?)`, `.ShowRefusal(LocalizedText)`, `StartupRefusalAlert.Format`, `StartupOptions.LinkDraftProblem` (`LocalizedText?`, row Q-L-B9-3),
  `App.AdministratorNotice`, `App.CrashNotice(LocalizedText detail)`.

**Core**

- `LaunchGuardSetup.Explain`, `LaunchRefusal.BusyAdvice`, `AppPaths.PortableUnavailableReason`. The bridge `StateFileKindText.DisplayName()` is deleted; its last callers were in this part.

**Texts that are still wrapped with `LocalizedText.Rendered` in these files** (23 calls): the title of a dialog (`DialogLayout`, L-B11 hands it over); a listing's error, progress, notes, details and cell texts (`FileListControl`,
`RichTip`: the listing holds finished strings, each from a `[DisplayText]` member); a date that `Formatters.Date` wrote with the precision that the listing states (`FileListControl`, `QuickViewPane`); names, categories and reasons of
commands (`CommandSearch`: L-B10 holds them as strings); two reasons of a provider's interface (`DragExport`, `DropTargetAdmission`); a JSON-quoted text of FileCat's own (`ReportQuotes.Text`).

## New types, and changes outside the part's files

- **New enums** (they choose a whole text): `RulePlace` {NameOnActivePanel, NameOnInactivePanel, IconOnActivePanel, IconOnInactivePanel}, `PanelActivity` {Active, Inactive} and `PalettePlace` (16 places of a theme's text or
  boundary, from MarkedNameOnActivePanel to KeyBarKey) in `AppearanceContrastReview.cs`;
  `PictureKind` {Picture, Pdf} and `PictureDecodingStage` {Starting, Reading, Answering} (`PictureRefusal.cs`); `PanelRole` {Source, Target, None} (`AutomationRowKind.cs`); `ComparedSide` {Left, Right} (`HexCompareView.cs`).
- **New classes:** `PictureRefusal` and `PictureRefusedException` (the reply line of the picture worker, T-59); `ReportQuotes` (values that a report quotes as JSON); `ArchiveReviewReport`
  (how all four archive reviews begin).
- **`FileCat.Core`** (24 files with the generated ones): 14 new messages in `Names` and two changed notes; `DisplayName()` for `ArchiveTransactionPhase`, the phases of content update, cleanup, recovery, restoration and exchange,
  `ArchiveContentRecoveryTarget`, `StorageCompleteness`, `StorageObservationState`, `StorageReasonKind`, `StorageEffect`, `StorageEfsKeyState`, `StepOutcome`, `SortField`; `StorageOutcomeCounts.Describe()`;
  `FileDetailsFields.NoReparseType`, `.ReparseTypeTitle`; `[Technical]` on the field ID of `MetadataService.Peek`; the types above.
- **Callers, only by type:** `ViewModels/MainViewModel.cs` (the three `Notify`), `.AdministratorTasks.cs`, `.ArchiveRecovery.cs`; `Views/CompareWindow.cs`, `HexEditorWindow.cs`, `MarkedItemsReview.cs`, `ViewerWindow.cs`.
- **`positions.json`:** 10 `workerMembers`: the census helper (`RecoveryProcessCensus.RunHelper`), the archive worker's three entry points, the Linux picture sandbox, the picture worker, and the four members of the context-menu host.

## Decided

1. **Codes of the picture worker (T-59).** The list of `CONVERSION_RULES.md` §5.1 has eight codes. Five more: `unsupported-kind`, `damaged`, `no-size`, `too-many-pixels:<width>x<height>` and `undecodable:<result>`. With `failed`
   alone, five sentences of FileCat would have lost their English. Row T-59 names them now. A line is at most 512 bytes for the reader too (it was 4,096).
2. **`decoder:<message>`** is shown as the decoder or the system wrote it, as before. E-12 (the frame "System message: “…”") is L-B16's.
3. **The detail of `UnixWorkerIdentity.Refusal`** (which identity did not change) is no longer shown: the reply is `rights`, and its sentence is the general one that existed.
4. **Fifteen reasons of the picture decoder got a final period in the catalog** and the role `error`. The quick view cut the period of a finished text and added its own (C-14 forbids it). Now each reason ends its sentence, and the next
   sentence follows with `Fmt.Sentences`; the shown English is the same. `ViewerWindow` still cuts a period with `ErrorText.WithoutFinalPeriod`, so its text is the same as well; only the short notice "Page 2 could not be shown: …"
   there has the period of the reason now, as it already had for every reason of the PDF library. Fourteen of the reasons begin with a small letter, as before, because they follow a colon; `validate` warns about each of their 21 texts
   (V-17).
5. **Counts in the reports are regional** (E-09); they were invariant `N0`. Sequences, versions and byte endpoints stay plain digits, and a report that is kept as evidence is written with the invariant format.
6. **Permission reports:** a combination of permission sections names all its parts ("Ordinary" is no longer shown), "no part" for none, and "other parts (0x…)" for bits that this FileCat does not know.
7. The refusals inside the confined worker process (sandbox, process policy, lifetime) stay English behind `decoder:`. What the parent process refuses became messages.
8. `Notify(string, bool, string?)` stays until L-B10b converts the view models; it logs what it is given. An error is logged after it is shown, so that a fault of the log cannot hide it.
9. Theme names and descriptions use the messages of `FileCat.Application`. They are looked up when somebody asks, not kept in the palettes, because every start makes the palettes. The contrast review has whole sentences per place
   (selectors).
10. Program names that a settings import proposes as workspace names ("Total Commander") stay literals with a marker. "Double Commander favorite" is a message of the role `proposedName`.
11. `Formatters.SafeName` around a finished reason is removed (A-09), and `ex.Message` in a notice became `ErrorText.ForPeople(ex)`. A provider's own text in the list goes through one function that removes foreign isolates and
    escapes control characters.
12. Reasons that are a fragment after a colon and end the text have the role `label` and a note that says so.
13. Reports: "True" and "False" stay words of the catalog; `binding unavailable` in the reports for people, JSON's `null` in the page of recorded calls; a kind that this FileCat does not know is shown as it is recorded.
14. The archive reviews show the archive's path whole (up to 32,767 characters) in one line with what happens to it; what they say about kept and removed files is marked `safety`.
15. Start-up: commands and script names that a person types are `code` placeholders; `"flatpak update"` keeps its straight quotation marks, because it is typed. The two refusals that added `ex.Message` add `ErrorText.ForPeople(ex)`.
16. The help of the column "Reparse type" uses the words of the column's own cells. "File-system details…" has two texts: with the command's key and, when the command has none, without.
17. The filter's text is cut at 256 characters inside a sentence (E-15). In the path line's tooltip and accessible name the path is whole.
18. An item's warnings in the list are a list without a leading comma. A screen reader hears "Up Arrow", "Control" and "Escape" (E-05).
19. The results of a copy in the viewers are six messages with four variants each, so that no language has to put "selected" or "as hex" somewhere else. The names of WebKitGTK's packages and its environment variable are `code`.
20. The longest tooltip of the list (8,192 characters) is still cut there, with a `technical` marker (A-02), instead of a limit for every value in it.
21. `safety` also marks the labels that tell the source panel from the target panel, the EFS facts and consents, and the names of permission sections.
22. Helpers of `Formatters` that later packages still call carry `pending` markers with the package of the last caller: `Size` (L-B11a), `SizeWithUnit`, `ExactSize`, `Plural` (L-B11b), `Rate`, `AverageDataRate`, `TimeLeft`,
    `TimeSpanRange` (L-B10a). `Date`, `DateWithSeconds`, `Attributes`, `SizeCell`, `SafeName`, `WrappablePath` and `DescribeHiddenNameCharacters` stay: the list's cells use them.
23. `Controls/DiskSpace/AnalysisChartControl.Export.cs:114` (A-05) is left to L-B15c: the same total stands in a sentence of line 66, which that package converts, and `Fmt` takes no `UInt128`. Its twin
    `AnalysisChartControl.cs:705` (A-06) reads `Loc.Language.Culture` now.
24. **A value from a file that this FileCat does not know** is never worded as a known one: an unknown outcome of a copy is "Publication unconfirmed", and an unknown kind of operation is shown as it is recorded.
25. The exception for a missing instance file (Linux and macOS) has no message of FileCat's own any more, only the attached text: a start with `--data` ordinarily takes this way, and nobody reads the text then. `ErrorText.ForPeople`
    and `Fault.English` give FileCat's text as before.

## For later packages

**View models (L-B10)**

- `MainViewModel.Notify(string, bool, string?)` has the marker `pending (removed by L-B10b, …)`. A C# caller with a `LocalizedText` takes the new overload by itself; with an interpolated string it still takes the old one, silently.
- The reports take an outcome or a title as `LocalizedText`, and the callers wrap constants: `MainViewModel.ArchiveRecovery.cs:60, 65, 83` ("User-approved exact cleanup completed…", and line 65 adds "Recovery tracking closure
  confirmed." with `+`), `.Interrupted.cs:301-309`. They become messages; the copy that is kept stays English through `RecoveryReviewRecord.Capture`.
- Still glued or changed in case: `MainViewModel.Elevation.cs:131` ("As administrator: " + title), `.Registry.cs:864` ("Exists. " + note) and `:874` (a view's label in lower case), `.Hex.cs:98, 132` (around `Blocker`).
- `TabViewModel.cs:159` and `Views/PanelView.axaml.cs:1086` put `Formatters.SafeName` around `column.DisplayHeader`, which is a finished text now (A-09). `TabViewModel.cs:160` shows `sort.Field.ToString()`: use `SortField.DisplayName()`.
  `TabViewModel.Metadata.cs:19` has the constant text `NotRead`; `TabViewModel.Verification.cs:98-107` glues "Checked …; File → Verify checksums…"; the listing notes there are finished texts that go through `SafeName`.
- `ColumnProfileSet.ForElevatedSession` returns titles that are rendered at the call. `MainViewModel.AnalyzeDiskSpaceTitle` and `.AnalyzeSelectedFoldersTitle` are L-B10's.
- `MainViewModel.Operations.cs:1386` still uses the bridge `ProcessAuthority.RunningAs`. `MainViewModel.Recovery.cs:536` lists the folders of `SingleInstance.UsualWriteFolders`.
  `.PermissionTree.cs`, `.DarwinAclTree.cs` and `.WindowsAclReset.cs` render `PermissionOperationReport.TreeScopeLines`, which are `LocalizedText`s.
- The free space ("{size} free") is written in three places: `MainViewModel.Lists.cs:230`, `TabViewModel.cs:1284` and `:1346`. Avalonia itself writes the keys behind the items of a menu ("Ctrl+C", "Tab"), in English.
- "Phones and cameras" (`MainViewModel.Lists.cs:129`, `.Sftp.cs:523`) can use `MtpProvider.PlaceName`. `UserNotification.OccurrenceLabel` ("Repeated {n} times") is L-B10b's.

**Windows and dialogs (L-B11)**

- The messages of this part name these buttons, headings and items; when they get messages, `quotes` should tie the two: "Review report" (`ReportText.ArchiveSummary…`), "Hide for now" (`ReportText.RecoveryReportExceedsDetailBudget`),
  "View recorded calls", "Save call details", "Next recorded call page", "Copy visible source text", "Copy displayed text", "Select byte range", "Open full viewer", "Retry".
- `Views/ViewerWindow.cs:811` and `:1395` cut a final period (`ErrorText.WithoutFinalPeriod`, `TrimEnd('.')`). The picture reasons end their sentence now, so "This picture cannot be shown: {detail}" and the next sentence can be joined
  with `Fmt.Sentences`. `CompareWindow.cs:755` looks for ": " in a finished text. `HexEditorWindow.cs:999` and `SettingsDialog.cs:372` glue around a reason.
- `HexEditorWindow.cs`, `ViewerWindow.cs` and `CompareWindow.cs` wrap strings for `HexView.SetEditingState`, `.SetSearchFeedback` and `HexCompareView`; the strings themselves are theirs, as are the texts of `_copyNotice.Show(…)`.
- "Shift+click" in `Views/CompareTextView.cs:303, 673` needs the form `{shift}+click` with `new KeyChord("Shift", KeyMods.None)`: a mouse action is no key chord (the path line has the same for "Ctrl+click" in the path line).
- Three windows have their own copy of words that messages have now: `Views/AppearanceEditor.cs:299` "System (light or dark)" (use `ThemeManager.DisplayName`) and `:374` "warning" and its neighbors,
  `Views/StorageChangeDialog.cs:356-358` "Compress", "Remove compression", "Encrypt with EFS" (use `StorageOperationText.Action`). `Views/SettingsDialog.cs:587, 676` shows the stored date format "Culture" as it is.
- In the pseudo-language the size column cuts "[977 KB…]": its width fits the English text.
- `Views/OperationIssueDialog.cs:19` and `Views/OperationsView.axaml:317` can use the new `DisplayName()` of `IssueSeverity` and `StepOutcome`.
- `Classes.Add("…")` is no technical position for the tool; each call needs a marker or a constant with `[Technical]` (25 calls in `src/FileCat.App`).

**Disk usage (L-B15)**

- `check --package L-B15c`: 679 findings (A-01 654, A-04 6, A-05 1, A-07 11, A-12 7). The A-05 is `AnalysisChartControl.Export.cs:114` (decision 23).
- `ServicesMsg` and `ControlsMsg` are full of short labels ("Size", "Modified" …): look there before you make one.

**Installer, scripts and console (L-B16, L-C1, L-C10)**

- `decoder:` messages, and every reason that `ErrorText.ForPeople` takes from .NET, are the "system messages" of E-12.
- The lines `UI language:` and `Regional format:` in `environment.txt` are L-C1's and are not written yet. What FileCat prints to a console is still plain English without a scope (Q-L-B9-2).
- Three acceptance programs and one harness that run only on test machines expect the changed English now (“Tests”).

## Traps

- **An enum selector gives its first text for a value that it has no text for** (`Loc.MissingVariant`). Old code often had a careful last arm, such as `_ => "Publication unconfirmed"`. Where the value comes from a file, test it with
  `Enum.IsDefined` first: `Enum.TryParse("77", …)` succeeds, and its text is "77" again. One such arm had been lost, and the report would have said "Copy committed". `w/defaults.py` lists every last arm of the old code that gave a text,
  `w/removed.py` every old condition that is gone, and `w/order.py` every call whose arguments could be swapped unnoticed.
- `Fmt.Sentences(a, b)` puts one space between its parts and no period. A part that ends in an inserted reason needs a reason that ends its sentence. A test found this, not the reading of the changed texts.
- The joiners (`Fmt.Parts`, `Fmt.Sentences`, `Fmt.Lines`, `Fmt.LabelValue` …) leave out a part that is null or empty; a placeholder of a message does not. An empty reason leaves "Cannot preview: " with nothing behind it, and a field
  with an empty value would be read as "Name" in the spoken report, where it was "Name: " (`SpokenReport.cs:39`; no inspector was looked for that gives such a field).
- A `LocalizedText` in an interpolated string, or passed to a parameter of type `object`, compiles and is rendered at once (`implicit.sh` finds the first, not the second).
- A list, dictionary or `Lazy` in a static field that is filled through LINQ keeps the first language (rule A-13 finds them now).
- Tests that read the English of a report must not depend on the culture of the thread: the reports use the process's regional format.
- `ToolTip.SetTip`, `Content`, `Header` and `ItemsSource` take an `object`: without `.ToString()` the control gets the `LocalizedText` itself, and code that reads the value back `as string` finds null.

The first trap was looked for in every part that was converted before: 157 last arms of the old library code and 64 of the terminal's. Three readers of journals took a number for the name of a
state or an outcome; they ask for a defined value now (`12524f086`). Nothing else was found.

## Seen, not changed

- Texts of the list name commands by other names than their titles: "Use Refresh" (the command's title is "Reread"), "Enable Show hidden items" ("Show hidden files and folders").
- The list's help says "Sort: None" where the tab says "Unsorted".
- The text viewer draws its notice inside the text area with a fixed left-to-right direction.

## Tests

**The joined state** (this part with L-B2 to L-B8 and the first half of L-B12), Windows, at medium integrity:

| Whole project, on `44766fadb` | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| `FileCat.App.Tests`, partition `focus` | 1,709 | 1,553 | 0 | 156 |
| `FileCat.App.Tests`, partition `remainder` | 3,223 | 3,019 | 0 | 204 |
| `FileCat.Rendering.Tests` | 1,175 | 1,164 | 0 | 11 |
| `FileCat.Terminal.Tests` | 1,409 | 713 | 0 | 696 |
| `FileCat.Application.Tests` | 50 | 24 | 0 | 26 |
| `FileCat.Localization.Tests` | 2,352 | 2,351 | 0 | 1 |

At `44766fadb`: `check --all` and the six checks of the catalogs end with 0 errors; the solution builds without warnings. Linux and macOS follow with the whole-solution runs of the merge request.

**The part alone** (`499c320f5`), at medium integrity:

| Whole project, on `499c320f5` | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| `FileCat.App.Tests`, partition `focus` | 1,709 | 1,553 | 0 | 156 |
| `FileCat.App.Tests`, partition `remainder` | 3,223 | 3,019 | 0 | 204 |
| `FileCat.Rendering.Tests` | 1,175 | 1,164 | 0 | 11 |
| `FileCat.Core.Tests` | 14,611 | 12,873 | 0 | 1,738 |
| `FileCat.Terminal.Tests` | 1,274 | 593 | 0 | 681 |
| `FileCat.Localization.Tests` (without the gate `release`) | 2,349 | 2,348 | 0 | 1 |

**The first whole run of the App tests, on `0083f4db9`, had 36 failures** (6 and 30; Rendering had none). By cause:

- **1 was a fault of the conversion:** `QuickViewLifetimeTests.Recognized_but_damaged_picture_explains_hex_fallback`. The notice had lost the period before its next sentence (decision 4 above). The code is corrected, the test is as it was.
- **17 expected English that a rule changed:** E-01 `NoDisplayStartupTests` 1, `QuickViewLifetimeTests` 1; E-02 `FileListNamePresentationTests` 7; E-06 `HexEditorSemanticsTests` 2, `OperationReportTests` 1, `StorageOperationsUiTests` 1;
  E-08 `ArchiveInterruptedRecoveryTests` 1, `StorageEfsEvidenceTextTests` 2; E-09 `PictureDecoderTimeoutTextTests` 1. Their expectations are corrected; the last one now checks both an invariant and a Czech regional format.
- **8 reach into the program and met a changed type:** `ViewerPageSearchTests` 5, `PictureViewerTests` 1, `ListingNotesUiTests` 1, `RowKindTests.T28` 1. They use `LocalizedText` now and still check the English.
- **9 cases of `RowKindTests` (T01, T29) decide under a pseudo-language** and compared a text that was English even there. They now pin the English in English and the same message under the pseudo-language.
- **1 failed under load:** `BackgroundDecisionTests.A_conflict_in_the_copy_the_user_waits_for_takes_the_keyboard_to_Review_decision` found no focused control. It passed in the next run and in the last one.

**A second fault was found by reading, not by a test:** the report of an interrupted copy would have said "Copy committed" for a recorded outcome that this FileCat does not know, where it used to say "Publication unconfirmed"
(“Traps”, the first). It is corrected in `499c320f5`, with a new test that fails on the code before. It was found by comparing the 14 last arms of the old code that gave a text, and the 86 old conditions that are gone, with the new
code. The arguments of the 42 calls where a swap would go unnoticed were read too. Nothing else was lost.

**New tests** (methods as in `TESTS.md`): `PictureWorkerReasonTests` 5, `StartupDisplayFailureTests` 2 (4 cases), `NotificationLogTests` 1, `ReportLanguageLineTests` 4 (42 cases, over the report builders of the desktop program). Added to old classes:
`RecoveryReviewStoreTests.A_recorded_value_that_is_not_known_is_never_worded_as_a_known_one`, and in `ArchiveRetainedCleanupUiTests` and `ArchiveCreationCleanupUiTests`
`The_kept_cleanup_report_is_English_and_only_the_shown_one_names_its_language`.

**Pictures in "qps-ploc"** (taken at `ca1b9643c`; the later commit changes no text that they show): the headless sweep of the desktop program, Classic, 1280 × 720, ended with exit 0 after 408 s: 57,315 texts, of them 14,853 interface
texts without brackets, all from parts that are not converted. The "Unconverted" check against the units from before lists 5,026 of them with 38 old places of these files, because the words are the same. Each one was followed; none is shown
by these files:

- **4,146 are data:** file extensions 3,879, the sample file `echo` 263, folder names 2, the product name 1, and a stored profile name 1.
- **880 come from view models and windows:** "{size} free" 549 (`MainViewModel.Lists.cs:230`, `TabViewModel.cs:1284`), "Delete" 271, and 60 others (labels in Settings, permissions, storage changes and Disk usage; keys in menus).

In the picture of the main window the headers, sizes, the notice of the empty folder and the function keys come from the catalog.

**Acceptance programs that run only on test machines** expect the changed English now, but did not run: `tests/FileCat.NativeAcceptance/Program.cs`, `linux-atspi-quick-view-remote.py`, `linux-orca-hex-editor-state.py`,
`mac-ax-viewer-checksum.py`. All tests and scripts were searched for the 104 pieces of old texts that no catalog contains any more: 18 places have one, and all are still right (numbers, names and keys that are placeholders now).
