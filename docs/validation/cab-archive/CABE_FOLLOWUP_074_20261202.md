# CABE: follow-up review of the fixes for cabinets inside programs and installer packages (extra), with dispositions

Evidence `CABE-review` (follow-up) for gate condition G-EMB (d); the first review is [recorded here](CABE_REVIEW_074_20261201.md).

Follow-up reviewed: the fixes on branch `codex/cab-archive` at `2540abbea` (2 December 2026), read-only, by an
independent reviewer that had not seen the implementation work or its fixes (an AI agent given the first review, its
disposition record, the plan, the stage documents and the code). The follow-up was limited to the first review's
findings and questions and to the code their fixes changed. Dispositions: 2 December 2026, on the same branch; every
commit named is on it, and every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json` that fails without the change.

## Verdicts on the first review

E-01 to E-06 and E-08 resolved (E-06 with the completion of 01886ffaf); E-07 partly resolved, its remainder fixed below; Q1, Q3, Q5, Q6 and Q7 resolved, Q4 moot, Q2 partly resolved (EF-01).

## Dispositions of the new findings

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| E-07 (remainder) | Low | Fixed | 834db6188 | `CabTextTests.Texts_fit_their_maximum`, which now substitutes each text's longest `{reason}` (CAB-H-06 205, documented 190 before) |
| EF-01 | Low | Fixed | 834db6188 | `CabTextTests.Texts_fit_their_maximum` with `{type}` at 80 and a named `{language}` at 64 (CAB-H-10 245) |
| EF-02 | Low | Fixed | 834db6188 | `CabTestUiTests.Only_a_cabinet_in_an_archive_or_a_host_listing_counts_as_nested` |

No High or Medium finding remains.

## Answers to the questions

- **Q1 (an unexamined `Media` name).** Intended: `EMBEDDED_AND_SIGNATURES.md` §2.2 step 5 sets `Cut` when a limit stops the search while candidates remain, and a name not yet opened is such a candidate; whether it is missing cannot be known without opening it, which the limit forbids. CAB-H-04 says the list may be incomplete.
- **Q2 (record and lanes).** The record names the E-02, E-03 and E-06 tests and E-06's completion (2c1429151); the three rows carry `G-EMB` like the stage's other regression tests (1e06c6444).
- **Q3 (the mini-state memo).** Pinned (89ce50ac5): `CompoundFileReaderTests.Mini_streams_whose_root_chain_is_broken_walk_it_once` fails with the memo disabled.

## The follow-up review as delivered

The text below is the reviewer's, unchanged except that local paths are replaced by placeholders.

---

## CABE follow-up review (source 074): cabinets inside programs and installer packages

Reviewer: independent; did not write the code or its fixes. Checkout `<local path>`, detached
HEAD `2540abbea1c518feb7d5c11f33fa14adbbca586c`. Read-only: nothing was built, restored, run or modified; only file
reads and `git show/diff/log`. Every line number below is at `2540abbea`. Claims about cost are arithmetic from the
code, not measurements.

### Scope read

- First review `CABE-review-074.md` and the disposition record `docs/validation/cab-archive/CABE_REVIEW_074_20261201.md`
  (treated as claims).
- Fix commits and their production diffs: `56ad651b8` (E-01, E-02, E-03, E-04, first part of E-06), `cfcb743a2` (E-05,
  E-07, E-08), `2f53bc786` (Q2, Q3, Q6, Q7), `85b20f908` (the `CabFiles` part that Q5's answer cites), `8f553d3c2` and the
  merge `01886ffaf` (`git diff 01886ffaf^1 01886ffaf -- src`: `CompoundFileReader.StartsLikeCabinet`, completing E-06),
  and `git diff 074977cb 2540abbea` of every CABE file.
- Production code as it is now, in full: `CompoundFileReader.cs`, `EmbeddedCabinetHostReader.cs`, `MsiCabinetIndex.cs`,
  `PeCabinetLocator.cs`, `HostBudget.cs`. In part: `CabFiles.cs` (`CabDiskFiles.OpenRead`, `ObserveLeaf`),
  `CabDirectory.cs` (`ObserveOpened`, `WindowsIdentity`), `ArchiveFormats.ContainsCabinets`, `ArchiveProvider.cs`
  (`CanTest`, `ExplainUnavailable`), `ArchiveProvider.Writing.IsCabinet`, `MainViewModel.Tools.TryOpenAsArchiveAsync`,
  `MainViewModel.Preparation.PreparationScope`, `DeviceIoScheduler` (`Run`, `WorkItem`), `MainViewModel.Archives.TestArchives`,
  `TabViewModel.OnListingChanged` (banner), `CabTexts` (`NoCabinetInside`, `ShortName`, `Size`), `DisplayNameEscaping.Escape`,
  `CabHeader.LooksLikeCabinet`, `Entries.cs` (`ItemRef.FileSystemPath`), `Location.IsFileSystem`.
- Regression tests named by the record or added for it: `MsiCabinetIndexTests.Schema_strings_are_compared_without_decoding_each_reference`
  (with `MsiTestTableWriter`'s oversized option); `EmbeddedCabinetHostReaderTests` (E-02, E-06, Q7, the CAB-H-06 notes,
  `LargeCompoundFile`); `CompoundFileReaderTests.Declared_sizes_are_checked_against_the_file_before_any_chain_index_is_allocated`
  and `More_than_16384_entries_and_chains_above_the_limit_are_refused`; `EmbeddedCabinetUiTests` (E-04, E-08, F7, CAB-H-01/02);
  `PeCabinetLocatorTests.A_resource_walk_cut_at_its_entry_limit_still_scans_the_overlay` (with `PeTestBuilder`);
  `ListingNotesUiTests` (banner); `CabTextTests.Texts_fit_their_maximum`; their rows in `eng/validation/cab-archive/test-cases.json`.
- Specification: `EMBEDDED_AND_SIGNATURES.md` §2.2, §2.3, §2.5, §2.6; plan §3.1, §5.2.4, the WP-R5 paragraph of §5.2.8
  (line 1165), §6.1 C-CFB-CHAIN; `UI_TEXT.md` §1 and §8.4; `FORMAT.md` B.2; the new `TESTS.md` rows.

### Findings and questions of the first review

| ID | Verdict | Evidence at `2540abbea`; regression test |
|---|---|---|
| E-01 | Resolved | `MsiCabinetIndex.cs:78-86` (`_Tables`) and `:96-111` (`_Columns`) take each reference through `TryReference` (`:180-190`), which returns a span of `_StringData` and decodes nothing; `SequenceEqual` with `"Media"`, `"DiskId"`, `"LastSequence"`, `"Cabinet"` (`:85`, `:101`, `:107-109`) ends at the first length difference, so a reference costs at most the identifier's length. Only the `Media.Cabinet` column is still decoded, bounded (`:145-146`, cap at `:200`). The comparison is equivalent to the old ordinal string test (every old decoding path maps ASCII bytes to the same characters). Test `MsiCabinetIndexTests.cs:103-114`: a 1 MiB pool string named 64 times by `_Tables` (`MsiTestTableWriter.cs:22`, `:50`) with a 32 MiB allocation bound; the old code allocated 64 strings of 2 MiB, so it **would fail without the fix**. It covers `_Tables`; the `_Columns` loop is covered by reading only. |
| E-02 | Resolved | One chain per candidate: `StartsLikeCabinet` (`CompoundFileReader.cs:236-260`) reads 26 bytes from the first sector or mini sector without a chain; `RetainStream` (`:191-221`) builds the only chain; validation reads through that descriptor (`OpenStream(descriptor, budgetedReads: true)`, `:223-224`; `EmbeddedCabinetHostReader.cs:152-157`) and `Release` (`:227-230`; host `:164`) returns a rejected one. Floyd uses `current` as the tortoise (`:288-310`): about 2 steps per sector for a chain that ends at its size, and a stream that is no candidate costs no chain. Test `EmbeddedCabinetHostReaderTests.cs:1041-1082` (generated version-3 file, one stream of 2,500,000 sectors): the old double reservation (5,000,000 > 4,194,304) cut the listing, so it **would fail without the fix**; it also asserts that the peek holds no index and the descriptor exactly 2,500,000. It does not pin the step reduction (a re-added `slow` cursor would still pass: 7.5 M steps < 16.7 M). |
| E-03 | Resolved | `BuildChain` refuses `required > addressable` or an invalid start before reserving or allocating (`:280-284`); addressable is the file's sectors (`:271`) or min(mini FAT entries, root mini units) (`:265-267`). `EnsureMiniState` remembers a failed build (`:331`, `:340-344`). `MsiCabinetIndex.ReadStream` (`:248-261`) allocates only after `OpenStream` passed that check, so the remaining allocation for a short chain is at most min(file length, 16 MiB). Test `CompoundFileReaderTests.cs:399-533`: the single 0x80000000-byte stream (1 MiB bound), the 16,383 streams through `OpenStream` and `RetainStream`, the host open and the `_StringData` case each **would fail without the pre-check**. The mini variant (`:476-511`) passes with either the pre-check or the `miniStateFailed` memo alone, so the memo itself is not pinned (Question 3). |
| E-04 | Resolved | `MainViewModel.Tools.cs:533` links `scope.Stop.Token` and `Services.Io.StoppingToken`; `:558` passes it to `Services.Io.Run`; the work item hands the same token to the work (`DeviceIoScheduler.cs:108-109`, `:216`) and completes the awaited task as cancelled (`:233-236`). The probe receives it (`:547`); `ContainsCabinets` passes it to the host reader (`ArchiveFormats.cs:184-188`). `PreparationScope` cancels `Stop` on a listing change and on tab close (`MainViewModel.Preparation.cs:27-28`). Test `EmbeddedCabinetUiTests.cs:40-66`: the probe waits on `ct.WaitHandle` and must be signalled by navigation; `default`'s handle never signals, so it **would fail without the fix**. |
| E-05 | Resolved | `PeCabinetLocator.cs`: the entry limit sets `entriesCut` (`:140`, `:167`), not `cut`; the overlay runs unless the list is full or the budget ended (`:87-88`); the result still reports the cut (`:94`). Test `PeCabinetLocatorTests.cs:61-71` (65,535 language entries, a cabinet resource and an overlay cabinet): two cabinets and `Cut`; **would fail** with the old `cut = true`. |
| E-06 | Resolved (completed in `01886ffaf`) | `EmbeddedCabinetHostReader.cs:150-151`: the 64-cabinet check runs only after `StartsLikeCabinet` accepted the stream by `CabHeader.LooksLikeCabinet` on 26 bytes (`CompoundFileReader.cs:239-259`; `CabHeader.cs:20-21`), the spec's definition of a candidate (§2.2 step 2). Test `EmbeddedCabinetHostReaderTests.cs:1084-1128`: 64 `DataNN.cab` streams plus `Binary.Icon` holding arbitrary bytes or `MSCF` version 1.2 give no cut; a 65th cabinet does. It **fails at the candidate and with the first fix's 4-byte `MSCF` probe** (version-1.2 case). The record still names only `56ad651b8` and "Pending" for this row. |
| E-07 | Partly resolved | Fixed: CAB-H-01 is `CabTexts.NoCabinetInside` (`CabTexts.cs:57`), used by both assemblies (`EmbeddedCabinetHostReader.cs:294-295`, `MainViewModel.Tools.cs:549`); CAB-H-02 (`:97`), CAB-H-06 (`:291-292`) and CAB-H-10 (`PeCabinetLocator.cs:128`) pass names through `ShortName`; CAB-H-12 uses `CabTexts.Size` (`:160`); the banner escapes each note (`TabViewModel.cs:1029`) and keeps the full text, as plan §5.2.4 requires ("The panel banner retains the full note text"), so leaving out the cap is correct. Remaining: CAB-H-06 can still exceed its maximum of 190 (`UI_TEXT.md:569`): an 80-unit name with the reason "the directory of the named cabinet could not be checked" (`EmbeddedCabinetHostReader.cs:211`; `UI_TEXT.md:583`) gives 205 characters. `CabTextTests.Texts_fit_their_maximum` cannot see it: it substitutes `{reason}` only for CAB-S-08 (`CabTextTests.cs:79`) and keeps the 8-character placeholder elsewhere. Tests: the escaping of CAB-H-06 (`EmbeddedCabinetHostReaderTests.cs:576-608`, `x\u0081.cab`) and of the banner (`ListingNotesUiTests.cs:68-70`) **would catch a regression**; CAB-H-01/02 are asserted only with names that need no escaping (`EmbeddedCabinetUiTests.cs:81-86`) and CAB-H-12 only by its prefix (`EmbeddedCabinetHostReaderTests.cs:75`), so reverting those parts fails no test. |
| E-08 | Resolved | `MainViewModel.Archives.cs:449`, `:460`, `:470`: a file row without a file-system path whose name `ArchiveProvider.CanTest` accepts (`ArchiveProvider.cs:82`, by name) gives CAB-T-14. Test `EmbeddedCabinetUiTests.cs:151-155`: **would fail** (CAB-T-10) without the fix. Side effect on non-archive panels: EF-02. |
| Q1 | Resolved | `ArchiveProvider.cs:182-184`: CreateDirectory explains CAB-OP-08 whenever `IsCabinet` (`ArchiveProvider.Writing.cs:108-109`: scheme `arc` and a container named `.cab`, so nested and embedded members), without the former file-system condition. Tests `EmbeddedCabinetUiTests.cs:182-183`, `:259-261`; `CabConsumerTests.cs:289`, `:299`. |
| Q2 | Partly resolved | Identifiers and positions in decimal without separators: `UI_TEXT.md:572-573`, `:579-582`; widths in the length test (`CabTextTests.cs:63-64`). But `UI_TEXT.md:580` allows `{language}` to be the language's name, the code writes a name of up to 64 characters (`PeCabinetLocator.cs:127`), and the test gives `{language}` 13; see EF-01. |
| Q3 | Resolved | Refusal as implemented (`CompoundFileReader.cs:144-145`); `FORMAT.md:525-526` and `TESTS.md:682` now say so; `CompoundFileReaderTests.cs:255-261` asserts the refusal. |
| Q4 | Moot | Informational; E-02 is resolved independently of the frequency. |
| Q5 | Resolved (answer matches the code) | `CabFiles.cs:42-53`: the neighbour opened must be a regular file with the listed identity and length; times are no longer compared. A file whose listed length lags still gets CAB-H-06 "it could not be opened as a regular file" (`EmbeddedCabinetHostReader.cs:245-246`), which the answer accepts as a file that is changing. No test names this case. |
| Q6 | Resolved | Intended and documented (`FORMAT.md:529-532`); code unchanged (`CompoundFileReader.cs:162`, `:170-172`). |
| Q7 | Resolved | `MsiCabinetIndex.cs:61-62` gives an empty list without a Media stream; `EmbeddedCabinetHostReader.cs:174-180` adds CAB-H-05 only when the budget is not exhausted (otherwise the cut). Test `EmbeddedCabinetHostReaderTests.cs:655-680` covers the Media part and **would fail** (null, CAB-H-05) without the fix; no test names the budget part. |

### New findings in changed code

#### EF-01 (Low): CAB-H-10 can exceed its documented maximum, and the length test cannot notice

- Where: `src/FileCat.Archives/Cab/PeCabinetLocator.cs:124-128` (CAB-H-10, changed by `cfcb743a2`), `:127` and `:265-275`
  (`Safe` of a named language), `:247`; `docs/design/cab/UI_TEXT.md:572`, `:579-582` (changed by `2f53bc786`);
  `tests/FileCat.Core.Tests/CabTextTests.cs:63-64`.
- What: `{type}` of a named resource type is now `CabTexts.ShortName(visit.Type.Text)`. The raw name is at most 64 units
  (`:247`), but escaping can lengthen it and `ShortName` caps at 80 (`CabTexts.cs:127-139`), while the maximum of 178
  assumes 64. `{language}` of a named language is `Safe(visit.Language.Text)`, up to 64 characters; `UI_TEXT.md:580`
  allows a name there yet calls it a decimal number, and the length test gives it 13.
- Failure scenario: a program whose resource type and resource name are each 64 zero-width spaces (each escaped as
  `\u200B`, so both shorten to 80 units) and whose language ID has five digits gets a 186-character CAB-H-10; with a
  64-character language name instead, 245. The named-language case was already 213 before the E-07 fix.
  `Texts_fit_their_maximum` passes because it uses 64 and 13.
- Suggested fix: cap `{type}` at 64 displayed units (or raise the maximum); for a named language, either document a
  name of up to 64 characters and size the maximum for it, or shorten it; give the test `type` and `language` their real
  widths, and substitute every `{reason}` alternative of CAB-H-06 (which also exposes the remainder of E-07).

#### EF-02 (Low): Test archive shows CAB-T-14 for cabinets on remote panels and in the Recycle Bin

- Where: `src/FileCat.App/ViewModels/MainViewModel.Archives.cs:457-462` (`cfcb743a2`).
- What: any `File` row without a file-system path whose name ends in `.cab` sets `nestedCabinet`. `FileSystemPath` is
  null whenever the row's parent is not an `fs` location (`Entries.cs:207`, `Location.cs:67`): SFTP, FTP, MTP, Recovery
  and Recycle Bin rows as well as archive members and host listings.
- Failure scenario: on an SFTP panel the user focuses `driver.cab` and runs Test archive. The notice is "A cabinet inside
  another archive or file cannot be tested in place. Copy it to a folder with F5 and test the copy." The cabinet is not
  inside an archive or file. The WP-R5 paragraph of plan §5.2.8 (line 1165) gives CAB-T-14 for a nested or embedded
  cabinet and CAB-T-10 for a selection without eligible files; before the fix this case showed CAB-T-10.
- Suggested fix: set `nestedCabinet` only when the row's parent is an archive location (`item.Parent.Scheme is
  Schemes.Archive or Schemes.Zip`, which includes the host listing), or give non-local cabinets their own text.

### Questions

1. `EmbeddedCabinetHostReader.cs:206`: with 64 cabinets listed, every further `Media` name sets `Cut` before it is
   examined, so a package with 64 embedded cabinets and one missing external cabinet shows CAB-H-04 instead of a CAB-H-06
   note. Since E-06, streams cut only for a further candidate. Is an unexamined `Media` name meant to count as a
   candidate (§2.3 step 9)?
2. The disposition record still lists E-02, E-03 and E-06 as "Pending" with `56ad651b8` as their only commit; at
   `2540abbea` their tests exist (`EmbeddedCabinetHostReaderTests.cs:1041`, `:1084`; `CompoundFileReaderTests.cs:400`) and
   E-06 was completed in `01886ffaf`. In `test-cases.json` these three (lines 11748, 11749, 11756) carry only their WP
   lane, while the other CABE regression tests also carry `G-EMB` (lines 11396, 11397, 11401). Intended?
3. Should the `miniStateFailed` memo (`CompoundFileReader.cs:331`, `:340-344`) get a test that fails without it (for
   example a counting source that sees the root chain's FAT reads once)?

### Areas not covered

- Nothing was built or run. CABR and CABW fixes, and `CabDirectory`'s new volume fallbacks beyond what Q5 depends on,
  were not reviewed.

### Counts

Findings of the first review not resolved: 1 (E-07, partly resolved). New findings: High 0, Medium 0, Low 2 (EF-01,
EF-02).
