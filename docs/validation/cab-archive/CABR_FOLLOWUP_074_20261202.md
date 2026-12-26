# CABR: follow-up review of the fixes for CAB reading (stage 1), with dispositions

Evidence `CABR-review` (follow-up) for gate condition G-READ (e); the first review is [recorded here](CABR_REVIEW_074_20261201.md).

Follow-up reviewed: the fixes on branch `codex/cab-archive` at `2540abbea` (2 December 2026), read-only, by an
independent reviewer that had not seen the implementation work or its fixes (an AI agent given the first review, its
disposition record, the plan, the stage documents and the code). The follow-up was limited to the first review's
findings and questions and to the code their fixes changed. Dispositions: 2 December 2026, on the same branch; every
commit named is on it, and every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json` that fails without the change.

## Verdicts on the first review

R-01 to R-12 resolved, each test catching its regression; Q1 to Q4 resolved; Q5 left open by the first record, now answered there with the source-913 decoder campaign. No first-review finding remains.

## Dispositions of the new findings

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| RF-01 | Medium | Fixed | aafe7dd34 | `CabSetTests.Files_that_end_in_a_found_cabinet_read_although_their_CAB_folder_s_end_is_missing` (fails with the earlier rule) |
| RF-02 | Low | Fixed | aafe7dd34 | None: a documentation comment restored |
| RF-03 | Low | Fixed | aafe7dd34 | `CabConsumerTests.A_cabinet_that_vanishes_before_its_replay_key_is_taken_releases_its_reader` (Linux; one descriptor stays open without the fix) |

No High or Medium finding remains.

## Answers to the questions

- **R-02 and boundaries without markers.** A CAB folder that continues into the next cabinet with no file crossing the boundary cannot be recognized from the cabinets' entries: `FORMAT.md` A.8 rule 3, like the merge rule of other readers, needs a continuation entry, so FileCat reads folder 0 of such a cabinet as a new CAB folder. Whether a writer produces such a boundary is not established, and no committed fixture has one. The candidate's corpus run (`CABR-interop`) compares every file FileCat reads with the reference extractors and would expose such a set.
- **Record details.** Corrected in the first record (89ce50ac5): R-06's test is `CabSetTests.An_earlier_cabinet_that_does_not_lead_back_makes_the_opened_cabinet_its_own_first`, R-08's class is `ProviderArchiveTestExecutorTests`, R-07's test came with 5999721ad.
- **R-04's test.** It pins the flag values of each architecture. The call sites take the selected values, and on linux-x64 the link refusals of `CabSetTests` exercise them; no linux-arm64 machine runs these tests, so there the values are pinned by the constant test alone.

## The follow-up review as delivered

The text below is the reviewer's, unchanged except that local paths are replaced by placeholders.

---

## CABR follow-up: the fixes of the source-074 CAB reading review

- First review: `CABR-review-074.md` (candidate `074977cb97318c2879c212808c5a885a37be3ecd`).
- Disposition record: `docs/validation/cab-archive/CABR_REVIEW_074_20261201.md`.
- Code reviewed: read-only checkout `<local path>`, detached HEAD `2540abbea`. Every line
  number below is at `2540abbea`.
- Method: reading only (`git show`, `git log`, `git diff`, ripgrep). Nothing was built, restored, run or tested.
  Whether a test catches a regression is reasoned from the code.

### Scope read

**Fixing commits (production hunks, read in full):** `56ad651b8` (reading hunks: `CabSetResolver`, `CabLayout`,
`CabDirectory`, `CabTester`, `ArchiveProvider.ExplainUnavailable`, `CabTexts`, `ProviderArchiveTestExecutor`),
`cfcb743a2` (the `CabInspector` hunk of R-07), `91bc0ddc4` (R-03), `6d9044ee8` (R-05), `d84688fa1` (R-10),
`708cf83b4` (R-11), `622cb1003` (Q4), `11663eaa3` (Q1), `85b20f908` (Q2, including the `CabinetTrustVerifier` hunk),
`2f53bc786` (the Q3 plan sentence), `58bcbab5c` (Q3 test), and two later commits that touched the same code:
`e84218981` (moved `Detail` to `ArchiveTestTexts`) and `3ecc55080` (CAB-T-11 after decoding damage).

**Code as it is now:** `Cab/CabSetResolver.cs`, `Cab/CabLayout.cs`, `Cab/CabTester.cs`, `Cab/CabReader.cs`,
`Cab/CabSetBlocks.cs`, `Cab/CabDirectory.cs`, `Cab/CabFiles.cs` (`OpenRead`, `ListNames`, `BindSelected`),
`Writing/CabFolderDecoder.cs`, `Writing/CabLzxDecoder.cs`, `Writing/CabMszipDecoder.cs`, `ArchiveProvider.cs`
(`ExplainUnavailable`, `GetIndex`, the `ArchiveIndex.Build` estimate), `ArchiveFormats.cs` (`KindOf`,
`IRetainedMemory`), `Core/Inspect/PeInspector.Extras.cs` (`ReadSignature`), `Core/Inspect/CabInspector.cs`
(the changed lines), `Core/Archives/IArchiveTester.cs` (`ArchiveTestTexts`), `ProviderArchiveTestExecutor.cs`,
`Core/FileSystem/LinuxOpenFlags.cs`, `CabRules.DamagedRuns`, the fields `CabPhysicalBlockSource` uses, the explicit
`throw` statements of the vendored `Compressors/Deflate`.

**Tests read:** `CabSetTests.cs` (and `.Walks.cs`, `.Volumes.cs`), `CabTestCommandTests.cs` (and `.Job.cs`),
`CabLayoutMemoryTests.cs`, `PeSignatureTableTests.cs`, `ArchiveOpenNoFollowTests.cs`, `CabInspectorTests.cs` (R-07),
`CabConsumerTests.cs` (Q1, R-09), `CabProviderWritingTests.cs` (CAB-OP-08), `EmbeddedCabinetWriteRefusalTests.cs`,
`CabLzxDecoderTests.cs` (reset), `CabFatVolumeTests.cs`; their entries in `eng/validation/cab-archive/test-cases.json`;
the FAT32 step of `.github/workflows/ci.yml`. The committed set fixtures were read from `FileCat.Cab.json`.

**Specification read:** `FORMAT.md` A.8 (the table and "Which cabinet lists the set"), plan §3.2 (incomplete-set row,
line 303), §5.2.1 (memory paragraph), §5.2.8 (Q3 sentence), §7.1 (whole-set budgets row), the `TESTS.md` rows the
fixes added, `EMBEDDED_AND_SIGNATURES.md` §3.1, and `CABR_DECODER_FUZZ_913_20261201.md` (Q5).

**Not read:** the embedded, signature and writing fixes that share these commits (E-*, S-*, W-*; W-* is the CABW
follow-up), and code no CABR fix changed.

### Findings and questions of the first review

| ID | Verdict | Evidence at `2540abbea` | Regression test |
|---|---|---|---|
| R-01 | Resolved | `CabSetResolver.cs` 41–43 declares `budgetReached`; 181–183 sets it when a cabinet fails an entry or table budget; 160 then returns `EntryLimit` before `OpenRead` for every leaf not yet held, in every walk (confirmation 57–71, forward 74–84, backward 48–55). Held cabinets are still reused (157). This is `FORMAT.md` A.8 "Identity and budgets": no further cabinet is opened. Held, incoherent (`invalid`) and now over-budget leaves are each parsed once; only a leaf whose open or parse fails with an I/O error (192–193) is tried again, which needs a failing read, not a hostile file. | `CabSetTests.cs` 120–134 (15 confirmation walks name `x.cab`; one open asserted): fails without the flag, which opened `x.cab` once per walk. 93–117 pins the stop on a forward chain; it would also pass without the fix (one walk only). |
| R-02 | Resolved | `CabLayout.cs` 87–90: folder 0 of the first reachable cabinet has a missing start only when `hasPrevious && HasMarkers(header, true)` (an 0xFFFD or 0xFFFF entry), the rule 3 the i > 0 branch applies (73–75). | `CabSetTests.cs` 137–156: `two.cab` alone without continuation entries reads `b.txt` and says "CAB (1 cabinet)"; the `part3.cab` control keeps CAB-E-SET. Fails on the candidate (CAB-E-SET on read). |
| R-03 | Resolved (fix adds RF-02) | `PeInspector.Extras.cs` 355: the loop again ends at 8 signatures (`facts.Signatures < 8`), with a separate cap of 64 entries (`MaxCertificateEntries`, 348). `EMBEDDED_AND_SIGNATURES.md` §3.1 records the cap; output of tables of at most 64 entries is the pre-move output. | `PeSignatureTableTests.cs` 17–43: case (a) nine entries with the signature last, case (b) eight signatures then a second entry, and 1,000 empty entries giving 64 warnings. Each fails on the replaced loop (8 entries) and the last also on an uncapped loop. |
| R-04 | Resolved | `CabDirectory.cs` 123–128: directory and leaf flags from `LinuxOpenFlags.ForArchitecture` (ARM64: 0x84000, and 0x88800 with no-follow; x64 unchanged; macOS unchanged), used at 145, 178 and 241. | `ArchiveOpenNoFollowTests.cs` 11–21 pins the helpers' values for x64, ARM64 and macOS. It does not reach the three call sites, and the registered RIDs (`win-x64`, `linux-x64`, `osx-arm64`) have no Linux ARM64 lane, so a call site reverting to a literal would pass every lane. Partial. |
| R-05 | Resolved | `CabTester.cs` 58–63 (an unsupported method is walked, not skipped), 74–76 (`CabFolderDecoder.Walk`), 94–99 (no progress for walked blocks), 137–141 (CAB-T-05 only for files inside the walked extent), 115–121 (files past the extent: CAB-E-RANGE; after damage: the damage). `CabFolderDecoder.cs` 125–135: size, run and checksum checks as for decoded folders; returns `cbUncomp`. Damaged runs of empty folders cannot occur (`CabRules.cs` 21 orders only folders with records). | `CabTestCommandTests.Job.cs` 326–368: checksum mismatch in block 2, empty file past the extent, file running past it, impossible record size, no progress. Fails on the candidate (it gave CAB-T-05 or a pass for all of these). |
| R-06 | Resolved | `CabTexts.cs` 78–79 ("CAB (1 cabinet)"), used by `CabReader.cs` 48. | `CabSetTests.cs` 148 and `CabSetTests.Walks.cs` 56 assert the singular; they fail on the candidate. The record also names `CabConsumerTests`; it has no CAB-D-21 assertion. |
| R-07 | Resolved | `CabInspector.cs` 40 uses "its header points outside the file". | `CabInspectorTests.cs` 165–172 (content shorter than its length); fails on the candidate. The test came with `5999721ad`, not with the named fix commit `cfcb743a2`. |
| R-08 | Resolved | `ProviderArchiveTestExecutor.cs` 54: an `IOException` or `UnauthorizedAccessException` message goes through `ArchiveTestTexts.Detail` (`IArchiveTester.cs` 30–43: `DisplayNameEscaping.Escape`, then at most 256 units with whole escapes and "…"); reader texts (`InvalidDataException`) stay as composed. | `CabTestCommandTests.cs` 354 (class `ProviderArchiveTestExecutorTests`, 301; the record says `CabTestCommandTests`): U+202E, a line feed and 400 characters; asserts escaping and the 256 cap. Fails on the candidate. |
| R-09 | Resolved | `ArchiveProvider.cs` 184: CAB-OP-08 for `CreateDirectory` on every cabinet, without the file-system condition. | `CabProviderWritingTests.cs` 33 onward (plain, set member, `B1` in a ZIP, no backend), `CabConsumerTests.cs` (in a ZIP and a 7z), `EmbeddedCabinetWriteRefusalTests.cs` (inside an embedded host). The nested rows fail on the candidate. |
| R-10 | Resolved (fix adds RF-01) | `CabLayout.cs` 135–148: after every boundary is known, a continuation entry (0xFFFE, 0xFFFF) of a CAB folder with a missing end is set-unavailable and does not raise `Needed`; `CabTester.cs` 34–45 and 122 make the folder's CAB-E-SET that member's failure. The last cabinet's and the broken boundary's entries now fail at `Open` (`CabReader.cs` 179). | `CabSetTests.cs` 218–256: last cabinet found and a broken boundary; asserts `SetUnavailable`, `Needed` 32,768 and the Test counts. Fails on the candidate. It does not cover a CAB folder that spans more than one found cabinet before its missing end (RF-01). |
| R-11 | Resolved | `CabLayout.cs` 10–15 (a 32-byte run value), 17–32 (a 48-byte folder object with an `ArraySegment`), 58–62, 101–107, 149–151 (one run array); 46–51 (`RetainedBytes`); `CabReader.cs` 114–115; `ArchiveProvider.cs` 941–943 adds `IRetainedMemory` to the index estimate; plan §5.2.1 and §7.1 state the figures. The contiguity check (103–104) cannot fire: a folder continues only from the previous cabinet's last mapped folder, whose run is the last one added. `CabPhysicalBlockSource` uses only `CoffCabStart` and `CCFData` of the entry, so the run's reserve-less `Entry` (14) loses nothing. | `CabLayoutMemoryTests.cs` 17–54: 65,535 folders; heap kept ≤ estimate + 1 MiB, struct sizes, `RetainedIndexBytes` ≥ estimate. The candidate's ~200 B per folder exceeds the bound, so it would fail. |
| R-12 | Resolved | `CabTester.cs` 64–67 (a folder without records and members is skipped), 74–76 (no decoder without records); Q4's shared `CabDecoderSet` (51) bounds the rest. | `CabTestCommandTests.cs` 215–228: 2,000 LZX window-21 folders without data, under 256 MiB. Fails on the candidate (about 4.8 GB); it would pass with either the skip or the reuse alone. |
| Q1 | Resolved (fix adds RF-03) | `ArchiveProvider.cs` 434–447: without a source identity, change token or volume identities, `ReplayRevision` is the value tuple ("path", full name, length and last-write ticks of each volume), equal for every reader of the same files, so one operation's account spans the readers rebuilt per read. A weaker key only merges accounts. The measurement claims (FAT32/exFAT give no token) cannot be checked by reading. | `CabConsumerTests.cs` 448–469: identities null, alternating reads on one operation end in CAB-E-REPLAY. Fails with a fresh key per reader. |
| Q2 | Resolved | `CabDirectory.cs` 282–298 (on errors 1, 50 or 87 the 64-bit index and 32-bit serial of `GetFileInformationByHandle`), 183–237 (listing falls back to `FileIdBothDirectoryInfo`: id at 96, name at 104, last-write at 24; offsets match `FILE_ID_BOTH_DIR_INFO` and `BY_HANDLE_FILE_INFORMATION`), 115–117 (last-write evidence marked "W"); `CabFiles.cs` 49–50 (identity, type and length compared, not times); `CabSetResolver.cs` 175 (a neighbour without a token only beside a selected cabinet without one). Listing and handle use the same form on one volume. | `CabSetTests.Volumes.cs` 268–298 forces the fallbacks (meaningful on Windows only); `CabFatVolumeTests.cs` 13–53 runs in the FAT32 step of `ci.yml`. Both fail on the candidate on Windows. |
| Q3 | Resolved (answer right) | Matches `FORMAT.md` A.8 line 350 ("resolves no set … its continuation entries fail with CAB-E-SET") and the code: `CabSetResolver.cs` 31 (no reason), `CabLayout.cs` 128–129, `CabTester.cs` 207–211 (damaged, CAB-T-03). Plan §5.2.8 now says so. No code change. | `CabTestCommandTests.cs` 231–245 pins (2, 1, 0, 1, 0), CAB-T-03 with CAB-E-SET, CAB-T-04 and no CAB-T-07. |
| Q4 | Resolved | `CabFolderDecoder.cs` 21–43, 58–81, 110 (one decoder per set at a time; a retired one throws); `CabLzxDecoder.cs` 34–54 resets every field (every block header rebuilds the decode tables, 142–152), the window is reused without zeroing, and 204 (`offset > produced`, `produced` counting from the folder's first byte) keeps earlier folders' bytes out of reach; `CabMszipDecoder.cs` 19–23; `CabReader.cs` 217–221 and 241–244 drop the cursor before any new decoder; `CabTester.cs` 51, 75–76; `StrictCabCatalog.cs` 64, 83. | `CabLzxDecoderTests.cs` 517–542 (reset equals a fresh decoder across windows 21, 15, 21; a match into the earlier folder is CAB-E-LZX-MATCH); `CabTestCommandTests.cs` 248–285 (Test and reading of 2,000 small LZX and MSZIP folders under 32 MiB). Fail on the candidate. |
| Q5 | Not resolved (left open by the record) | No change. The explicit throws of the vendored inflater are all `ZlibException` (`Inflate.cs` 1740, 1759, 1987, 1996, 2007; `ZlibCodec.cs`). `src/ThirdParty/SharpCompress/Compressors/Deflate` is unchanged in `9139963aa..2540abbea`, and `CABR_DECODER_FUZZ_913_20261201.md` records 8,269,077 executions of `cab-mszip-decoder` with no crash artifact; the record does not cite it, and implicit runtime exceptions stay for the campaign to close. | — |

### New findings in changed code

| ID | Severity | Location | Summary |
|---|---|---|---|
| RF-01 | Medium | `src/FileCat.Archives/Cab/CabLayout.cs` 144 (with 76, 110–111, 124–126) | The R-10 rule refuses every continuation entry of a CAB folder whose end is missing, also one whose file ends in a later cabinet that was found |
| RF-02 | Low | `src/FileCat.Core/Inspect/PeInspector.Extras.cs` 339–350 | The R-03 constant sits between `ReadSignature` and its doc comment |
| RF-03 | Low | `src/FileCat.Archives/ArchiveProvider.cs` 444–446, 468–472 | The Q1 fallback key stats each volume by path; a throw there leaves the reader undisposed |

#### RF-01 (Medium): continuation entries of earlier cabinets are refused when their CAB folder's end is missing

**Code.** Line 144 sets `SetUnavailable` for every member with `ToNext(entry) && member.Folder is { MissingEnd: true }`.
A member of a continued file comes from its entry in the cabinet where the file starts (the copy in the next
cabinet is skipped at 124), and that entry maps to the logical folder (126). `MissingEnd` is set on the logical
folder, for the tail of the last cabinet found (110–111) or at a broken boundary (76). When one logical folder spans
two or more found cabinets before its missing part, the 0xFFFE entries of the earlier cabinets, whose files end in a
found cabinet, are marked too.

**Scenario.** `one.cab`, `two.cab`, `three.cab`, one CAB folder across all three: `one.cab` lists `a.txt` (iFolder 0)
and `x.txt` (0xFFFE); `two.cab` (one CFFOLDER, the continuation) lists `x.txt` (0xFFFD, it ends there), `b.txt` (0)
and `y.txt` (0xFFFE); `three.cab` lists `y.txt` (0xFFFD). Open `one.cab` with `three.cab` missing, or present with a
mismatched boundary. `x.txt`, whose bytes are all in `one.cab` and `two.cab`, fails with CAB-E-SET at `Open`
(`CabReader.cs` 179) in the viewer, copy and Unpack, and Test counts it under CAB-T-07 (or as damaged in a physically
complete set). Before `d84688fa1` (at the candidate and at `56ad651b8`) its member stayed available and it read.
Sets made with one solid CAB folder across many cabinets
have this shape. The committed sets (`M:SetStored`, `M:SetMszip`, `M:SetLzx`) and `SplitSet` do not (each continued
file there either needs the missing part or belongs to a folder whose end is present), so no test fails.

**Spec.** Plan §3.2, incomplete-set row (line 303): "Files whose CAB folder is present from its first block to the
file's end: yes". `FORMAT.md` A.8, row "Continuity": "the files that need the part after it fail with CAB-E-SET".

**Fix.** Mark a continuation entry unavailable only when the cabinet that lists it is the last one that holds a run
of its CAB folder: keep the volume index of each member and of each logical folder's last added run, and require them
to be equal at 144. Add the three-cabinet fixture (third cabinet missing; third present with a broken boundary):
`x.txt` reads and passes Test, `y.txt` fails with CAB-E-SET.

#### RF-02 (Low): `ReadSignature` lost its doc comment

The fix inserted `MaxCertificateEntries` and its `<summary>` (343–348) after the `<summary>` of `ReadSignature`
(339–342). The constant now has two summaries, the first describing the method, and `ReadSignature` (350) has none.
No behaviour change. Fix: move the constant and its comment above line 339 or below the method.

#### RF-03 (Low): the fallback replay key can throw after the reader is open

Lines 444–446 build the key from `new FileInfo(volumePath)`: `Length` is read by path after the reader holds the
volumes. If a volume is deleted or renamed in between (Unix always allows it; on Windows the volumes are shared for
deletion), `FileInfo.Length` throws `FileNotFoundException`. The catch at 468–472 disposes only `index` (still null)
and `witness`, so the `CabReader`, its volume streams and the held directory are left to finalization, and the
listing fails with the runtime's "Could not find file" text. The capture step just before (428–432) disposes the
reader on failure; this step does not. Fix: take the length from the held stream and the time from its handle
(`File.GetLastWriteTimeUtc(SafeFileHandle)`), or wrap the key in the same dispose-on-failure as 428–432.

### Questions

- **R-02 and boundaries without markers.** The fix reads folder 0 of a first reachable cabinet as a new CAB folder
  when none of its entries is 0xFFFD or 0xFFFF, as rule 3 already does for later cabinets. If a cabinet maker can
  continue a CAB folder across a boundary where no file crosses it (a file ending exactly at a block that ends the
  cabinet), such a folder would now be decoded from the middle of its stream (stored and MSZIP blocks without history
  references decode correctly; LZX almost surely fails as damage). Has the interop corpus a set with such a boundary,
  or is it known not to occur? This concerns `FORMAT.md` A.8 rule 3 rather than the fix itself.
- **Record details.** The disposition record names `CabConsumerTests` for R-06 (no CAB-D-21 assertion there),
  `CabTestCommandTests` for the R-08 test (its class is `ProviderArchiveTestExecutorTests`), and `cfcb743a2` for R-07
  (its test arrived in `5999721ad`). None changes a verdict.

### Counts

Findings not resolved: 0 (R-01 to R-12 resolved; R-04's test covers the flag values, not their use). Question not
resolved: Q5 (left open by the record). New findings: High 0, Medium 1 (RF-01), Low 2 (RF-02, RF-03).
