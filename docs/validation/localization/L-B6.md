# L-B6: inspectors, file records and the disk usage analysis

2026-12-23. Part a (L-B6a) converts `src/FileCat.Core/Analysis`, part b (L-B6b) `Records`, part c (L-B6c) `Inspect`. The three parts were
converted side by side; in the history they stand on L-B2 and before L-B3.

## The result

The properties page, the file record windows, the inspector of programs, media and archives, the disk usage windows' own words, their
comparisons and the reports in text, Markdown and HTML speak through the catalog. CSV stays English and is byte for byte what it was.

| Part | Areas | Messages | Texts | Findings before | After |
|---|---|---:|---:|---:|---:|
| L-B6a | `Analysis`, `Analysis2` | 1,194 | 1,264 | 1,839 | 0 |
| L-B6b | `Records` | 813 | 1,085 | 1,352 | 0 |
| L-B6c | `Inspect`, `Inspect2` | 723 | 1,022 | 2,004 | 0 |

`Names` got 11 names of values. `part:L-B6a`, `part:L-B6b` and `part:L-B6c` are under `converted` in `ratchet.json`.

## How the English was compared

- **By text:** a script compared all 3,371 texts with the old code. 2,847 are word for word the old ones; the other 524 were read. They
  follow the rules named in the tables below.
- **By output, reports:** the old and the new program wrote the same 2,008 report files. All 643 CSV files are identical, and 77 other
  text files; the rest differs only by the rules below, `<bdi>` around values and `text-align:start`.
- **By output, inspectors:** the old and the new program inspected the same 1,836 real files (programs, libraries, packages, pictures, ELF
  files): 1,690 reports and 146 without one in both. No report has another number of lines; the lines that differ do so by the quotation
  marks (E-01), the singular (E-02, E-06) and the mark "…" (E-07).
- **CAB-D-03** keeps its accepted words "3 files in 2 CAB folders": the count of files is a finished phrase of its own inside the sentence.

## Inspectors (L-B6c): changed English

| Rule | Before | Now |
|---|---|---|
| E-02/E-06 | "1 bytes", "(1 entries)", "1 more are not listed", "1 frames (APNG)", Matroska "1 channels", PE "1 paragraphs", "Imports (1 libraries)", "Delay-load imports (1 libraries)", "1 more functions are not listed", "1 handlers", "1 functions", "1 methods, 1 fields", "in 1 pages" | the singular: "1 byte", "(1 entry)", "1 more is not listed" and so on; other numbers read as before |
| E-09 | counts of 1,000 and more without a separator; decimals always with a point | the regional format's digits |
| E-01 | "x" around an ICC profile's name and around quoted resource names | “x” |
| E-07 | attribute texts over 512 characters end in "..." | they end in "…" |

### Exemptions of the inspectors

- `[FormatIdentifiers]`: ELF 9, Mach-O 7, PE 5 (RichProducts, Identity, PeFormat, MachineName, Access), APK 2 (KnownName, Typed),
  HashName, CodecName, WaveEncoding, Image.Format, AndroidVersion.
- `[Technical]`: `ReportValues.Code`, `MpegFrame.Version`, `SignedData.Day` (return), CAB `Bits`/`Dump`, media `TimeCode`,
  `SignatureTrustAnswer.Format`, the APK entry names. `[Tokens]`: `FileDetailsReport.Keys`. No marker comments.

### Decided in the inspectors

- Names of PE directories ("Export table", …) are messages although CONVERSION_RULES §3.9 names them among the identifiers: the program
  shows them as words, not as `IMAGE_DIRECTORY_ENTRY_…`.
- The lower-case word "track" for a track of no known kind stays. An arm of the ELF property names that no value reached is gone.
- 13 messages of HiddenData became `deferred`, because a report holds them for longer than the call.
- The terminal found an item's four times by their labels ("Created", …). It now asks for `FileDetailsReport.Keys`, which the Windows
  reader sets.
- 64-bit numbers above `long.MaxValue` show 9,223,372,036,854,775,807, because the message arguments hold `long`.

## File records (L-B6b): changed English

| Rule | Before | Now |
|---|---|---|
| E-08 | states and kinds in reports and in the terminal's properties: "NotInspected", "NotApplicable", "SymbolicLink", "BlockDevice" … | "Not inspected", "Not applicable", "Symbolic link", "Block device" … |
| E-08 | the scope in "Allocated": "Entry", "MainData", "DirectoryPolicy" … | "entry", "main data", … (the words of the metadata columns) |
| E-02/E-06 | "1 bytes", "… 1 more bytes", "1 more extents are not listed", "1 report sharing", limits, blocks and inodes of 1; "(-1 bytes)" of a damaged HFS+ journal header | the singular (English takes it for -1 too) |
| E-02 | a long name of one entry whose checksum differs: "they may belong to another name" | "it may belong to another name" |
| E-13 | `RecordText.Bytes`: "(32 MiB)", "(1.25 GiB)" | "(32.0 MiB)", "(1.3 GiB)": one decimal below 100 |
| E-13 | `RecordText.Short`: "32 MiB", "4 KiB blocks" (Layout of ext4), "2.25 KiB"; a negative size "-1 bytes" | "32.0 MiB", "4.0 KiB blocks", "2.3 KiB"; "unknown". `Core/FileSystem/FolderContents.cs` (folder totals) and four texts of `WindowsFileRecords*.cs` use it too |
| E-09 | link counts of 1,000 and more without a separator | the regional format's digits |
| C-07 | "{account} can a, b and c."; three or more fields in the sentences about ext4 | "a, b, and c" |
| – | macOS flags of a file that are all unknown: " · , 0x…" | the empty parts are gone |

System messages are not framed yet: `ErrorText.ForPeople` returns them as they are, so E-12 changed no text here.

### Exemptions of the file records

- `[FormatIdentifiers]` 6: `AccessText.Broad` (SDDL names and SIDs), `NtfsLog.Operations`, `NtfsAttributeTypes.Name`, the modes of fscrypt,
  the names of mount(8) and of chflags(1) on macOS.
- `[Technical]` 11: names of attributes (`LinuxDetailsFGetXattr`, two local functions `Value`), paths of the system (`MountTable`,
  `RawDevice`, two frameworks), `HfsJournalSummary.Kind`, the name of a FAT table, the check sum of an inode (return), a queue's key.
- Markers 6: "the system's own message" 2 (`UnixFileRecords.cs`, `UnixFileRecords.Ext4.cs`), "names as acl_to_text writes them" 2, "a folder/a file of the
  kernel's own" 2.

### Decided by a value now

- **T-65**: the two reasons of the Btrfs properties are compared as `LocalizedText`.
- Not in the list of T-numbers, found while the callers were repaired:
  - The report called an item a reparse point when the source of its tag was "FileAttributeTagInfo". Now `FileDetailsSnapshot.ReparsePoint`.
  - `WindowsTerminalPermissionReader` and `MainViewModel.FileRecord.cs` accepted an identity only when its source was "FileIdInfo" (they
    name the object whose permissions are shown by it). Now `DetailsIdentity.WindowsFileId`, which only the Windows reader sets.
  - `JournalEntryTag.KindText` compared the short reasons with "none". Now it asks the flags.
  - The case mode of a ZFS mount was a text; now `ZfsCaseMode`.

### Decided in the file records

- `RecordText.Wrap` fixes the language of its lines (a line alone has no meaning to say again) and breaks only at spaces, as before.
- Records has general labels of its own ("Kind", "Size", "Yes", …) and does not borrow those of Inspect, except `InspectMsg.None`, whose
  note is general now.
- Time stamps labelled UTC and hexadecimal numbers are `code` values.
- The sentences about damaged structures that name a size read from the disk take plural counts, because the size can be negative there.
- `RecordText.Bytes` and `Short` say "512 bytes" below 1 KiB as today; the style `binary` alone would write "512 B".
- Fixed limits in sentences are passed as numbers, so that the text follows the constant.
- Sizes of ZFS above `long.MaxValue` are shown as that number, because the message arguments hold `long`.
- "Only {got} of the volume header (inside its HFS wrapper)'s {needed} bytes …" is an odd sentence of today; its words stay.

## Disk usage analysis (L-B6a): changed English

How it was checked: a temporary test (not committed) wrote 2,008 files of reports and texts from the unconverted build and again from
the converted one.

- 643 of 643 CSV files are the same byte for byte.
- 77 of 77 files with other texts (names, summaries, reasons, evidence) are the same byte for byte.
- Markdown: 237 of 644 are the same, 407 differ. HTML: without the new `<bdi>` elements and with the old alignment (see section 7)
  the same 237 and 407. All differences are of the kinds below.
- Of the texts that the dump does not reach, 1,292 stand in a catalog word for word (numbers and sizes set aside). The others were
  put together from pieces before; `lost.txt` in this folder lists them.

By rule:

- **E-08, an enum's name becomes words** (Markdown and HTML only): "PossiblyStale" -> "Possibly stale", "IdentityMismatch" -> "Identity
  mismatch", "SourceUnavailable" -> "Source unavailable", "CompleteUnderPolicy" -> "Complete under policy", "MetadataChanged" ->
  "Metadata changed", "PathBased" -> "Path based", "CompatibleIdentityAndVersion" -> "Compatible identity and version",
  "AbsoluteDifference" -> "Absolute difference", "CurrentAmount" -> "Current amount", "CurrentOrPrevious" -> "Current or previous".
- **E-09, grouped digits in sentences** (Markdown and HTML): the summary line, missing states ("Pending: 1,234"), "first 32 of 1,201
  displayed aliases", the numbers of rows, the totals at the head of a comparison. Amounts in cells of their own keep plain digits, so
  that a table can be pasted.
- **E-02, blanks, stops and grammar of glued pieces**:
  - "... known values are subtotals. " no longer has a blank at its end;
  - the last stop of a comparison's note was shown as `\u002E` in Markdown and HTML and is a stop now (see section 9);
  - "1 small file path", "1 direct file path with unknown size." (singular);
  - the summary of a filter without a query no longer begins with " · ".
- **E-13, sizes by the engine**: "1,234 bytes" instead of "1,234 B" in the texts about logical size and allocation; limits such as
  "64 MiB" come from the constant that sets the limit.
- **E-12, a message of the system is framed**: outcomes of the saved analysis store ("The saved analysis was kept; deletion was not
  completed. ...") and unreadable recovery files take the system's message through `ErrorText.ForPeople`. It is no longer cut at 400
  characters.

Not changed: everything that a file keeps (.fcdsa, .fcdsc, the CSV, names and tokens).

### Exemptions of the analysis

134 exemptions: 35 `technical` markers, 1 file marker, 2 `stored-form` markers, and 96 attributes (`[Technical]` 71,
`[return: Technical]` 24, `[Tokens]` 1). Outside of the part there is one more marker, on `TextSegments.ToHtml()` (the elements of a page).

Markers by reason: keys of tree items 5, keys of compared entries 4, names of raw name encodings 4, notation of an escaped character 2,
notation of a name that is no text 1, keys of color categories 2, extensions of file names 2, suffixes of inventory files 1, keys of
all locations / file-type families / alias groups / age bands / recorded facts 6, field names of saved inventories and of a saved filter 2,
codes that inventories store 1, a rule of the scan policy 1, a query of the filter language 1, names of Windows privileges 1, a temporary
file's name 1, the content of a lock file 1. File marker: `AnalysisReportPage.cs` (the markup of a report; all its words come from the
catalog). Attributes stand on parameters, fields, properties and return values that hold IDs, keys, tokens, codes and paths.

**Stored display text, not changed, for L-B5:** the default label "Previous observations" of the older scan
(`AnalysisCapturedComparisonBundle.Capture` and `AnalysisIndexedComparison.CaptureBundleAsync`, parameter `previousLabel`). It is written
into a saved comparison (.fcdsc) and shown again when the file is opened.

### The reports

- `AnalysisHumanReport` and both comparison reports write Markdown and HTML in the language of the interface. The line that names the
  language follows the title; in English there is none.
- HTML: `lang` on the root, `dir="rtl"` for a right-to-left language, every text through `TextSegments.ToHtml()`: first-strong values in
  `<bdi>`, left-to-right values in `<bdi dir="ltr">`, a path and each of its names nested, separators plain. No isolation characters.
- Names and locations stand whole in cells of their own, escaped as before (Q-L-B6-1).
- CSV: English, by `AnalysisReportCsv` inside `Loc.EnglishScope()`; the column names and worded values are constants of
  `AnalysisReportTokens`, marked `[Tokens]` (Q-L-B6-2). positions.json: `englishDocuments` has `AnalysisReportCsv.*`, `englishScopeSites` has
  `AnalysisHumanReport.WriteAsync` and `AnalysisComparisonReportForm.WriteAsync`.
- The two comparison reports (in memory and indexed) wrote the same document twice. Both now collect facts and rows, and one class,
  `AnalysisComparisonReportForm`, writes them. The dump shows the same CSV and the same differences for both.

### Decided in the analysis

- **Alignment.** A page in a right-to-left language had its cells pinned to the left. The style sheet now says `text-align:start` instead of
  `text-align:left`: the same look in English, the right side in Hebrew. One word in `AnalysisReportPage.ReportStyle`.
- English HTML has the `<bdi>` elements too: names from the disk can be in any script.
- A Markdown heading of a column escapes only "|": the words are the catalog's.
- `AnalysisNames.NameOf`/`AnalysisTreeItem.Name` stay strings for the App; Core's outputs use `Title`.
- A group's label is a function of its value. Scratch records hold only a location's label, no words. Names of group rows are no longer cut
  at 256 characters in Core.
- Values such as a query or a time zone go through the engine's escaping too.
- "Captured panel filter" (heading) and "captured panel filter" (inside a line) stay two messages.
- "[unix bytes] ..." is a notation of a name that is no text. It stays untranslated.
- Reports keep "Unsupported: 3" as today through the selector `MissingState`; the words of `DisplayName` ("Not supported here") are those that
  the windows already used.
- Amounts above the largest `long` go through `BytesBeyondCount`.
- A comparison in memory and an indexed one share the messages whose texts are equal.
- "True/False" and "yes/no/not captured" stay as the reports had them.
- Error messages of internal guards have the names that the tool made from their first words.
- The glossary is empty in every part, so no entry was added.

## For later packages

**From the inspectors**

- `WindowsFileRecords*.cs` (L-B7a) still build their texts from literals; their strings are only wrapped.
- Report lines are padded by characters. A language with wide characters needs cells there later.
- `InspectionLine.Text` is `[DisplayText]`: App and Terminal may get A-02/A-03 findings where they cut or search it.
- `Fmt.List` nests one level for each item. Use `ReportValues.Names` for long lists from outside.

**From the file records**

- L-B7a (`Platform.Windows`): `WindowsFileRecords.Wrap` still returns strings; `field.ToString().ToLowerInvariant()` and `OperationWords` inside joined
  sentences (`WindowsFileRecords.Log.cs`); `PadRight` on a time (`UsnJournal.cs`); `observation.State.ToString()` still shows the enum's member name
  in `.AllocatedRanges.cs`, `.HardLinks.cs`, `.Retrieval.cs` and `WindowsFileRecords.cs`.
- App: `MainViewModel.FileRecord.cs` wraps `ex.Message` with `Rendered`; it needs `ErrorText.ForPeople`.
- Texts of `Core/FileSystem` that Records showed wrapped until L-B3 converted that folder: `ReparsePresentation.Describe(tag).Label`,
  `UnixPermissions.StickyDirectoryRestriction` and `SetIdSuppression`, `CloudObservation.PinPolicy/LocalContent/Synchronization`,
  `MacMaterializationPolicy.RequiredReason`, the reason in `FileSystemRecordNotReadText`.
- `Fmt.Wrapped` breaks at spaces only. A text without spaces (Chinese) stays one long line, and widths count characters, not cells.

**From the analysis**

**For every package:** a `LocalizedText` where an API takes `object` compiles and is no string: `ItemsSource`, `SelectedItem`, `Equals`. The list of cleanup recipes
held the text objects, so a choice in it was not found; eight rendering tests showed it. A search over App, Terminal, Application,
Platform.Windows, PrivilegedHost and Core found no other place. (The other mistake that no check sees, a text created before the error
code of a system call is read, cannot happen any more: [L-B3](L-B3.md), `KeptSystemError`.)

**For single packages:**

- **L-B5**: the stored label "Previous observations" (`AnalysisCapturedComparisonBundle.Capture`, `AnalysisIndexedComparison.CaptureBundleAsync`; saved in `.fcdsc`).
- **L-B15** (Disk usage windows):
  - `AnalysisDeferredIndexedMatches.cs:68` and `DiskSpaceViewModel.DeferredSelection.cs:134` build the filter summary by hand; Core has it as
    `AnalysisFilterRequest.Summary`;
  - `DiskSpaceWindow.Reports.cs:101` passes an English "All captured locations" as the name of the scope;
  - `DiskSpaceWindow.MemoryMarks.cs:128` has its own "Missing observation";
  - lists should show `AnalysisTreeItem.Title`;
  - the App words freshness and metrics differently from the report.
- **Terminal's package**: `LocalTerminalSession.DiskUsage.cs:753` puts a reason in lower case (C-14); line 612 shows the technical `Family`.

## Tests

- New: `InspectorLanguageTests`; `AnalysisReportLanguageTests`;
  `IsolationTests.Html_puts_each_value_into_an_element_and_holds_no_isolate`;
  `WindowsPageStackTests.The_properties_page_shows_the_four_times_of_the_details_report`.
- The whole project FileCat.Core.Tests, both shards of the desktop tests, Rendering, Remote, Platform.Windows, Terminal and Application ran
  with these parts and L-B3 together: the totals are in [L-B3](L-B3.md#tests).
- The record tests that need Linux or macOS (46 are skipped on Windows) run in the whole-solution runs of the merge request.
- What the screens show in "qps-ploc" was taken for these parts and L-B3 together:
  [L-B3](L-B3.md#the-language-qps-ploc-on-the-screen-with-l-b6). No listed text belongs to these parts.

## Faults of the program that were seen and left alone

- Rich header of PE: the weight that makes the linker's entry win (+100,000) is less than two product numbers (65,536 each), so an entry
  of a newer compiler can win although the comment says that the linker's entry decides.
- A manifest is shown under `<?xml version="1.0" encoding="utf-16"?>` whatever encoding the file names.
- `IsNumber` in `Inspection.cs` aligns only numbers with at most one "." to the right.
- "Only 47 of the volume header (inside its HFS wrapper)'s 512 bytes …" puts the possessive after a bracket.
- `FileObservationRequests.cs`: the refusal without an admission is a fault of the program itself, but its text can reach people; it is a
  message now (`NoObservationAdmission`).
- The comparison reports escaped each note as if it were a file name, so its last stop came out as `\u002E`. In Markdown and HTML this is gone
  with the conversion (E-02). The CSV still has it, because the CSV must not change.
