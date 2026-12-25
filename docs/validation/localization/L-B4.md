# L-B4: archives

2026-12-24. The package converts the archive code in two parts: L-B4a is `src/FileCat.Core/Archives`, L-B4b is `src/FileCat.Archives` with
its libraries and worker and `src/FileCat.Application`. It was converted beside L-B3, L-B5 and L-B8 and stands after them in the history.

## The result

Reading, creating, changing and testing archives, their recovery, and the reviews of copying and deleting that the terminal program shows
speak through the catalogs.

| Component | Areas | Messages | Texts | Findings before | After |
|---|---|---:|---:|---:|---:|
| `FileCat.Core` | `Archives`, `Archives2`, `Cab` | 1,005 | 1,100 | 1,715 | 0 |
| `FileCat.Archives` | `Cab`, `Formats`, `Rar`, `Writing` | 807 | 814 | 1,081 | 0 |
| `FileCat.Application` | `Drafts` | 92 | 93 | 289 | 0 |

`part:L-B4a` and `part:L-B4b` are under `converted` in `ratchet.json`. **`FileCat.Core` has no finding left in any folder.** The files under
`eng/localization/accepted/` hold 671 and 684 conversions. 257 messages carry the mark `safety`.

## Changed English texts

No wording of the document `docs/design/cab/UI_TEXT.md` changed. Two comparisons say so: 625 of its cells came out of `docs` letter by letter
as they were, and a comparison of every wording cell with `main` found 18 that differ, all of them a number, a key's name or the marks between
keywords.

A script compared all 2,004 texts with the old code. The 228 that equal no old one were read; most are halves of an old composed sentence that
stands whole now. These are the changes:

| Rule | Before | Now |
|---|---|---|
| E-06, E-02 | all 1 members intact; 1 members intact | 1 member intact |
| E-02 | the plural for one: Replace 1 existing members; 1 duplicated names; 1 links, special files or unrepresentable names … Their originals stay where they are; 1 added timestamps have finer precision; nested more than 1 levels deep; 1 archives could not be fully tested | the singular of the same sentence |
| E-03 | Archive saved; moved 3 files and 1 folders. | Archive saved; moved: 3 files, 1 folder. |
| E-03 | Archive saved; removed 2 files …; 1 source items were not confirmed removed | Archive saved; removed: 2 files …; 1 source item was not confirmed removed |
| E-03 | 3 files will be skipped either way; skipped originals stay where they are. | Skipped either way: 3 files; skipped originals stay where they are. |
| E-01 | "x" around a member, a folder, a link's target or a path | “x” |
| E-05 | F2, F3, F5, F8, Ctrl+R in a sentence | the key that the person has bound; the same for everybody who keeps the default keys |
| E-08 | "runs as administrator", "Open a new copy review." put together from pieces | the same words in whole sentences |
| E-09 | 65,535; 10,000; 1,024 written in the source | the digits and marks of the regional format; the same where it groups with commas |
| E-13 | "1.2 GB (1,234,567,890 bytes)" and "1024 MiB" built by hand | the sizes of the program ("1 GiB") |
| C-14 | Damaged: {reason} with its last stop cut off | the reason as its source wrote it |
| owner's decision on the RAR library | The archive's compressed data is damaged: {English detail of the RAR 1.5 library} | The archive's compressed data is damaged. The detail stays in the inner exception and so in the log. |
| no rule | a control character in the name of a mount point showed "?" in the review of a deletion | it is shown escaped, as everywhere else |

The ratio of a decompression bomb stays "1000:1": it counts nothing, so E-09 does not cover it.

## The document of the cabinet texts

28 tables of `UI_TEXT.md` are written from the catalogs now (`eng/localization/docs.json`); `docs --check` reports one that is not current. A
cell with a value shows the placeholder instead (`{limit}`, `{f5}`, `{count}`), and §1 of the document says how to read it.

- Not in a marked table, and named in a closed list of the tests: the texts that the desktop app still words (CAB-P-03 to P-10, RV-08, 08e, 09,
  16 to 19, N-09, F-01; L-B10 and L-B11), S-08 and T-20, which are put together from others, D-06, D-08, D-13 and S-35 of the inspector, D-20 and D-23.
- 24 messages have no row in the document, and none was invented: the details of N-02, N-07, H-06 and S-22, method names and errors of a
  damaged file that the document never listed.
- CAB-D-03 is two messages, "3 files" and "… in 2 CAB folders (…)" ([L-B6](L-B6.md)); its table shows both.
- The inventory `eng/validation/cab-archive/test-cases.json` names the two new facts of `CabUiTextTests`.

## The check before and after

| | Before | After |
|---|---:|---:|
| `check --package L-B4a` | 1,715 errors (A-01 1,659, A-12 53, A-08 3) | 0 |
| `check --package L-B4b` | 1,370 errors (A-01 1,258, A-12 111, A-07 1) | 0 |
| Exemptions, `FileCat.Core` | 668 | 764 |
| Exemptions, `FileCat.Archives` | 1 | 37 |
| Exemptions, `FileCat.Application` | 0 | 48 |

Most exemptions are `[Technical]` on names and codes that are no words: 54 in `Core/Archives`, 27 in `FileCat.Archives`, 47 in
`FileCat.Application`, of which 46 are the stored names and the colors of the themes. The markers are

| Kind | Where | Reason |
|---|---|---|
| technical, whole file (4) | `LinuxArchiveGuestIsolation`, `LinuxArchiveGuestTransport`, `LinuxArchiveProcessPolicy`, `MacArchiveIsolation` | the confined worker writes them to its parent, which words what a person reads |
| technical (22 and 18) | `Core/Archives`, `FileCat.Archives`, `FileCat.Application` | names of private and control files, parts of cache keys, an encoding's own name, texts of a library that are only compared, the column names of an installer's table |
| stored-form (8) | `Core/Archives` | the field names of a journal's records |

A search with the compiler for places where a text turns into a plain string found 40 in all libraries; twelve wrappers were superfluous and are
gone, the rest are only shown or intended. What `LocalizedText.Rendered(…)` still wraps in the libraries: the terminal's own reason why a folder
may not be used (`LocalCopyDraft`, `LocalDeleteDraft`; L-B12), `RecycleText.Explain` (L-B10a), the title of a step with administrator rights
(L-B7), and two texts that are rendered before they reach a value of the metadata columns.

## Decided

- Names of formats are identifiers ("ZIP", "TAR (gzip)", "RAR"). Only worded names are messages: "disc image", "cabinets inside a file",
  "RAR ({count} volumes)".
- The library for RAR 1.5 is untouched and has no reference to `FileCat.Core`; `Rar15Errors` in `FileCat.Archives` words its errors.
- A refusal has its text for people attached. The readers ask for that text and no longer compare it with the exception's message
  (`ArchiveWriteMessages.Attached`, `OwnText`); the technical sentence stays in the details of an issue.
- The log line of a failed archive job holds the English of the text for people; before, it was the technical sentence.
- `filecat-l10n generate` refuses a message of another area in a file that `FileCat.Archives.Writing` links, with the place
  (`LinkedSources.cs`, row Q-L-B4-5).
- The manifest test took its "build that lists no CAB route" from two files of an old commit, which no longer compile. It derives that list
  from the working file.
- The closing texts of an archive's recovery are recorded in English with the message beside them, as [L-B5](L-B5.md) asks: "Post-publication
  cleanup completed after explicit review" and its siblings.
- Search and paging warnings, the kinds of hidden data, a file's reading error and the reasons of the appearance check waited for this
  package; they are texts now.

## What later parts see

- L-B7: `WindowsArchiveJobBackend` hands out eight texts as `LocalizedText.Rendered("…")`; `WindowsFileTransaction.PinSource` and
  `RequireOrdinaryFile` take strings.
- L-B9a: the four archive reviews of the desktop app pass "User approved …" as a rendered text.
- L-B10, L-B11: the rows of `UI_TEXT.md` named above; `Drafts` names controls of the desktop app ("Into folder", "Use exact name", "Skip",
  "Keep both"), so these messages get the field `quotes` when the controls are messages.
- L-B12: `ITerminalSessionPaths.Refusal` returns a string; a person's own theme has a rendered name and description.
- `Fault`, `ArchiveWriteException` and `ArchiveWriteMessages` take texts; `UserMessageKey` is gone.
- Seen and left alone: a review names the choice "Keep both (rename incoming)", the dialog calls it "Keep both: rename the copy".

## Tests

- New: `CabDocumentTableTests` (2), two facts in `CabUiTextTests`, `GeneratorTests.Linked_file_that_uses_another_area_is_refused`. Renamed:
  `CabTextTests.Sizes_use_the_application_s_wording_in_the_regional_format` and `Numbers_are_grouped_by_the_regional_format_and_count_from_1`.
- Changed expectations: the rows of the table above; every other change of a test follows a new type.
- `test_check_test_run` and `test_check_ci_partition` after the two new cases of the inventory: 12 tests, no failure.
- `test_manifest_cab_prelist`: 105 passed, 1 skipped. The archive fuzz harness ran the seeds of its 29 targets without a failure.

The parts on a branch of their own, before they were joined with the other packages:

| Tests | System | Passed | Skipped | Failed |
|---|---|---:|---:|---:|
| FileCat.Core.Tests, whole | Windows, ordinary rights | 12,707 | 1,705 | 1 |
| FileCat.Application.Tests, whole | Windows | 24 | 26 | 0 |
| FileCat.Terminal.Tests, whole | Windows | 496 | 670 | 0 |
| FileCat.Platform.Windows.Tests, whole | Windows, ordinary rights | 1,866 | 1,096 | 0 |
| FileCat.App.Tests, 97 classes of archives and operations | Windows, ordinary rights | 1,236 | 204 | 0 |

- The failure is the time-out of `ComparisonContentRetirementTests` that the list in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md) names.
  The class passed three times alone.

The whole solution with L-B4 joined, on Windows with ordinary rights, on 24 December (`d0423a5f5`):

| Tests | Passed | Skipped | Failed |
|---|---:|---:|---:|
| FileCat.App.Tests, both parts | 4,516 | 359 | 1 |
| FileCat.Application.Tests | 24 | 26 | 0 |
| FileCat.Core.Tests | 12,873 | 1,738 | 0 |
| FileCat.Localization.Tests | 2,348 | 1 | 0 |
| FileCat.Platform.Windows.Tests | 1,884 | 1,096 | 0 |
| FileCat.Remote.Tests | 2,692 | 228 | 0 |
| FileCat.Rendering.Tests | 1,164 | 11 | 0 |
| FileCat.Terminal.Tests | 593 | 681 | 0 |
| Together | 26,094 | 4,140 | 1 |

- The failure: `OwnerColumnTests.Esc_skips_only_name_wait_…` gave a listing three seconds on a loaded machine. The class passed four times alone
  (48 tests each). The helper that it uses waits up to half a minute now; what it waits for is unchanged.
- Skipped tests need another system, a prepared account or a device; none is new.
- Linux and macOS: with the whole-solution runs of the merge request.
- Not run: archives on a FAT volume in Windows Sandbox (the script that starts it copies the catalogs now; only the copying was tried), and an
  elevated Windows process.
- What the screens show in "qps-ploc" is taken together with the next part and stands in its record.
