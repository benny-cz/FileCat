# L-B3: jobs, file system, permissions, edit sessions

2026-12-23. Part a (L-B3a) converts `src/FileCat.Core/Jobs`, part b (L-B3b) `src/FileCat.Core/FileSystem`, `Permissions` and `Edit`.
The branch stands on L-B2 and L-B6 and holds `main` as it was after 1.2.0 (`52f172d05`). Commits: `2a05b54a4` (the package), `69e878b56`
(the merge of `main`), `0b05acccb` (expectations and roles).

## The result

Every title of an operation, every reason, refusal, summary and report line of the engine is a message of the catalog. The windows, the
Operations view, both programs' dialogs and the reports show them in the language of the window; journals and logs keep English.

| Area | Messages | Texts | What it holds |
|---|---:|---:|---|
| `JobTitles` | 41 | 90 | The titles of operations, one whole text for each kind, for one item and for several |
| `Jobs` | 911 | 1,023 | Issues, reasons, undo, recovery of interrupted work, storage history, synchronization |
| `FileSystem` | 373 | 394 | Names, links, the bin, ownership, drives, NTFS compression and EFS, cloud states |
| `Permissions` | 399 | 422 | What a right means, why a change is refused, what a system call reported |
| `Edit` | 433 | 510 | Edits of archive members and server files: copies, discarding, retiring, recovery |

- **A job has typed words.** `Job.TitleText`, `SummaryText` and `WaitReason` are `LocalizedText`; `Title` and `Summary` are their
  renderings. The item a job works on is a value (`JobItem`: a name and what is done with it), so no program cuts a suffix off a name.
- **An issue is a `LocalizedText` with values.** Equal issues are grouped by their content, in every language, and whether an issue's
  message names its path already is worked out from the message's values (T-63).
- **A storage problem keeps two faces.** `StorageProblem.Message` stays the English text that the journal stores and the reports quote
  (rule R2); `Text` is the live message for a window. The stored bytes and their hashes did not change.
- **A failed step says what failed in one text**, "Could not …", at the place that does the step; the reason follows after a colon.
- **The bin** is a selector over `BinKind`: whole sentences for the Recycle Bin, the Mac's Trash and the trash of Linux.
- **The last system error survives a text.** The first text of a process opens the catalog, and that work overwrote the error of the
  system call that the text was about (error 203 in place of the real one). `KeptSystemError` keeps it; the rule is item 10 of C-10.

## Changed English texts

Compared with the old code by a script over all 2,437 texts: 1,938 are word for word the old ones. The others follow these rules.

| Where | Before | Now | Rule |
|---|---|---|---|
| Titles, waiting reasons, undo lines, notes with a name | Move "a.txt" to … ; The name cannot contain '?'. | Move “a.txt” to … ; The name cannot contain “?”. | E-01 |
| Everything that names the bin on Linux and macOS | Move 3 items to Trash; Restored from Trash. | Move 3 items to the Trash; Restored from the Trash. | E-04 |
| Counts | 1/1 steps finished | 1/1 step finished | E-06 |
| The one-line summary of a job's issues | Security metadata lost (photo.jpg). / … (1,000 items). / Not copied: the disk is full (b.txt); 1,000 other issues. | photo.jpg: Security metadata lost. / 1,000 items: … / b.txt: Not copied: the disk is full. 1,000 other issues. | E-02, C-14. A name that the message says already is not repeated |
| An operation that a pair of places does not support, 19 texts | Delete from a {from} location to a {to} location is not supported. Nothing was changed. | Deleting from a {from} location is not supported. Nothing was changed. | E-08, by hand (below) |
| Kinds of drives | NoRootDirectory, CDRom, Ram | No root directory, CD-ROM, RAM disk | E-08, by hand |
| Refusals of an edit's removal and its folders | another program has "x" open; close it, then try again | Another program has “x” open; close it, then try again. | C-14, E-02: whole sentences with a period |
| More than three names in a list | a, b, c, … / “a”, “b”, “c” and 2 more | a, b, c, and 2 more / “a”, “b”, “c”, and 2 more | C-07 |
| Limits and sizes | exceeds 1 MiB; 7 bytes; ({n} bytes) | the same words, from a size | E-09, C-12 |
| Keys in sentences | F5; Command-Shift-Period; Alt+Enter | The key of the command, or the key's name on this system | E-05, C-08 |
| A step that failed with a number | … staging. (errno 5) | … staging (errno 5). | E-02 |
| Names and paths inside sentences | whole | at most 80 and 160 characters | E-15 |

**The nineteen refusals.** The old sentence put the member name of the operation into one pattern ("Undo from a file location to a file
location is not supported"). A name put into a sentence would read wrongly for most of them, so each has a sentence of its own: *Copy
from a … to a …*, *Move from a … to a …*, *Extracting from a … to a …*, *Creating links to items of a … in a …*, *Recycling from a …*,
*Deleting from a …*, *Renaming in a …*, *Changing attributes in a …*, *Creating a folder in a …*, *Creating a file in a …*, *Verifying
checksum files in a …*, *Verifying checksums and signatures in a …*, *Running a command for items of a …*, *Updating an archive in a …*,
*Undo in a …*, *Restoring from a …*, *Calculating checksums in a …*, *Changing the Registry from a …*, *Running as administrator in a …*.

**Shown before, corrected here:** while an undo ran, both programs showed the piece of a sentence after its last path separator as the
current item (`b.txt"`); they show the item's name. While originals are removed after an archive was made, the item's own name is shown.

`Baseline/job-titles.tsv` holds the 73 titles that the unconverted program wrote on each of the three systems. By hand it was edited for
E-01 (37 lines for each system) and E-04 (two lines each for Linux and macOS). `Baseline/error-advice.tsv` holds the nineteen sentences
of `ErrorText.Describe`; none changed.

## The check before and after

| | Before | After |
|---|---:|---:|
| `check --package L-B3a` | 1,202 texts outside the catalog | 0 |
| `check --package L-B3b` | 1,719 texts outside the catalog | 0 |
| `inventory --text-flow`, both parts | 173 places that join, compare, search or cut a text | the comparisons of identifiers |

Two of the 173 read a text for people. `PredictMetadataLoss` raised the first letter of a word (now a selector), and the drive list
compared the typed word with "This PC" (now `CatalogNames.Matches`, T-21: in the language of the window or in English).

**Exemptions: 53 in part a, 115 in part b**

| Where | Number | Reason |
|---|---:|---|
| `JobJournal.*`, `JournalRecovery.*`, `StorageReview*`, `StorageTransformJournalWriter` | 23 | `[Technical]`: fields, notes and reasons of a journal, which stay English |
| `JobModel`, `Job`, `Executors`, `StreamTransferExecutor`, `JobManager`, `ErrorClass` | 11 | `[Technical]`: device keys, paths, codes, the cause that a log line names |
| Markers in `Jobs` | 19 | Names of files (4), stored forms (5), places where a test may stop (2), paths of folders and a location (3), the key of a device (1), and four `pending` markers on `RecycleText` for L-B10a and L-B13a |
| `StorageTransforms`, `SystemPrompts`, `UnixFileOperations`, `LinuxPosixAcl`, `LocalFolderNameFacts`, `Ownership`, … | 35 | `[Technical]`: codes, names of attributes and kernel files, file-system types; one `[FormatIdentifiers]` |
| Markers in `FileSystem` | 7 | Formats that the system defines (quarantine attribute, trash record, status file), names of temporary files, the system's own message as an exception's whole text |
| `LinuxPermissionService*`, `DarwinPermissionService`, `NativeCallText`, … | 26 | `[Technical]`: names of system calls, ACL letters, sources of a value that no window shows |
| `Edit*`, `UnixExactRemoval`, `NativeEditStorage` | 47 | `[Technical]` on stored fields, names and roles of files; `[Tokens]` on the names FileCat gives; two markers on names of temporary files |

## What later parts see

- `JobIssue`, `Job`, `UndoPlan`, `UndoReport`, `SyncGroup`, `BoundReplacement`, `BoundDeletion`, `BoundMove`, `RecycleResult`,
  `EditDiscardResult`, `EditRetirementResult`, `PermissionBinding…`, `OwnerRead`, `PrincipalName`, `CloudObservation` and the validators
  of names (`PathUtil.ValidateNewName`, `SafeNames.Validate`) hand out `LocalizedText`.
- `Job.SetCurrent(name, phase)` and `SetCurrentStep(text)` replace a name with a suffix. The words " (verifying)" and their like are
  still made by both programs (L-B10b, L-B12a).
- `ErrorText.WithoutFinalPeriod` and the bridges `RecycleText.Destination`, `BareDestination`, `FromDestination`, `Explain` stay until
  their last callers are converted.
- An edit's kept folder is a value on the exception (`RetainedEditCreation`); each program adds its own way to the list of edits.
- `IPartialContent.Caveat` and `IEnumerationSink.ReportNote` have default bodies: a class with the old signature stops implementing them
  without an error. Look for `string` in such members when a type changes.

**For L-B5:** the stored fields of the journals take `ToStored()` beside the English; `JobRequest.Description` becomes a
`LocalizedText?`; `transferIntentProblemText` beside the stored field; `Core.Jobs.UntitledOperation`; T-08, T-39, T-48, T-58.
**For L-B9 to L-B11:** `OverlayDialogService.ReviewLine` finds the paths of a finished line by its quotation marks, labels and arrow, and
`OperationDialogs.SpokenSummary` finds the example by its opening quotation mark. Both know “ ” beside " " now, so English keeps its
bold paths and its spoken example. A translation has other marks: they have to read the segments of the text (`ToSegments()`).
**For L-B7:** `ElevatedStepResult.Message`, `ElevationModel.Title` and the insides of `WindowsLegacyEditRemoval` are strings still.

## Closed rows of the text-flow table

T-21 (the drive list's typed name), T-45, T-63. The row of §4.12.3 for edit records is done here too: `DisplayName`, `DisplayContainer`
and `DisplayTarget` are no longer written into an edit's record (`SessionRecordTextTests`; older records load, an older FileCat does
not read the fields).

## Tests

Windows, at medium integrity, with the temporary folder on an uncompressed drive. The first runs were made before `main` was merged; the
corrected classes, `main`'s own classes and the localization tests ran on the merged tree.

| Project | First whole run | Afterwards |
|---|---|---|
| FileCat.Core.Tests | 14,464: 12,740 passed, 1,705 skipped, 19 failed | The 13 classes again: 182, 180 passed, 2 skipped |
| FileCat.App.Tests, both shards | 4,769: 4,388 passed, 354 skipped, 27 failed | The eight classes again: 0 failed |
| FileCat.Platform.Windows.Tests | 2,962: 1,835 passed, 1,096 skipped, 31 failed | The two classes again: 84 passed |
| FileCat.Rendering.Tests | 1,175: 1,164 passed, 11 skipped | |
| FileCat.Remote.Tests | 2,839: 2,613 passed, 226 skipped | |
| FileCat.Terminal.Tests | 1,166: 496 passed, 670 skipped | 1,273 with `main`'s: 593 passed, 680 skipped |
| FileCat.Application.Tests | 50: 24 passed, 26 skipped | |
| FileCat.Localization.Tests | 2,346: 2,344 passed, 1 skipped, 1 failed | The class again: passed |

What the 77 failures of the product's projects were:

- 51 made a job by reflection with a string as its title. The constructor takes a `LocalizedText`.
- 20 expected words that the table above changes (E-01, E-04, E-05, E-06, E-08, the one-line summary).
- Five showed slips of the conversion, corrected in the code: a list of lost streams had got an "and" (now joined as before up to three
  names), "7 B" stood for "7 bytes", and a chord in the catalog was not in its stored form. The tool refuses such a chord now.
- One (`GitSubfolderBadgeTests`) ran into the load of the workstation and passes alone.

`UndoLifecycleUiTests` then found that the undo window made paths bold by their straight quotation marks; see "For L-B9 to L-B11" above.
The localization test that failed used a chord in lower case, which the tool refuses since this package.

Of the 26 projects outside the solution 25 build. Two archive probes needed the new types (`ArchiveFuzzHarness`, `macos-vm-worker`);
`eng/TerminalHostComparison/Consolonia` does not build on `main` either.

**New tests:** `JobTitleTextTests` (the titles against the old program's, the bin's wording, both under a pseudo-language),
`JobIssueSummaryTests`, `ErrorTextTests.Describe_keeps_its_nineteen_sentences`, `SessionRecordTextTests`,
`LocStartTests.First_texts_of_a_process_keep_the_last_system_error`, a line in `ValidatorTests` for the written form of a chord.

## The language "qps-ploc" on the screen, with L-B6

State `0b05acccb`: the desktop sweep and the terminal's frames in English and in "qps-ploc", with the ordinary rights of the account.
The check ran twice: with the texts of these five parts, as the checklist asks, and with the texts of the whole program before any conversion.

| | Texts shown | In brackets | Listed with these parts' texts | Listed with all texts |
|---|---:|---:|---:|---:|
| Desktop sweep, 1280×720 | 57,318 | 6,650 (285 different) | 3,463 places, 158 texts | 16,171 places, 926 texts |
| Terminal frames | 5,572 | 36 (14 different), beside 147 rows with the terminal's own "[name↑]" | 468 places, 135 texts | 2,317 places, 711 texts |

A script looked for the code of a later part that writes each listed text. With these parts' texts it found it for all 158 and for 133 of
the 135; the other two are the line "Changed  2026-12-23 …" of the terminal's Properties page, which prints the field's key instead of its label
(`LocalTerminalSession.Properties.cs:224`; its package corrects that). With all texts
seven texts of the desktop and 19 of the terminal are left: folders of the sample ("bin", "results", "Local"), rows that a window or a page
puts together ("alpha.txt, file"; "Move 1 item"; "Done: 1 hashed"), a tab's name in a small letter ("view") and the Registry's own name HKU.
**No listed text belongs to a converted part.**

The comparison of the layout with the English run gives 1,738 places that English lacks: 1,571 truncated, 99 clipped, 68 overlapping. After L-B2
it gave 1,569, 99 and 68, so these parts bring no new kind of finding. Nearly all are sizes in the Size column (L-C2, L-C3).

The whole-solution runs on three systems and `STARTUP` belong to the merge request and are recorded with its last package.
