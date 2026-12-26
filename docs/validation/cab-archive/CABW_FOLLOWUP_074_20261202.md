# CABW: follow-up review of the fixes for CAB writing (stage 3), with dispositions

Evidence `CABW-review` (follow-up) for gate condition G-WRITE (f); the first review is [recorded here](CABW_REVIEW_074_20261201.md).

Follow-up reviewed: the fixes on branch `codex/cab-archive` at `2540abbea` (2 December 2026), read-only, by an
independent reviewer that had not seen the implementation work or its fixes (an AI agent given the first review, its
disposition record, the plan, the stage documents and the code). The follow-up was limited to the first review's
findings and questions and to the code their fixes changed. Dispositions: 2 December 2026, on the same branch; every
commit named is on it, and every code change has a regression test registered in
`eng/validation/cab-archive/test-cases.json` that fails without the change.

## Verdicts on the first review

W-01, W-02, W-03, W-05, W-06 and W-07 resolved; W-08 moot with Quantum decoding removed; Q1 to Q5 answered or fixed. W-04 was partly resolved: its remainder is fixed below. No new finding.

## Dispositions of the new findings

| Finding | Severity | Disposition | Commit | Regression test |
|---|---|---|---|---|
| W-04 (remainder) | Low | Fixed | aafe7dd34 | `CabProviderWritingTests.The_refusal_comes_before_the_volume_and_incomplete_listing_reasons`, extended to CreateFile and Recycle |

No High or Medium finding remains.

## Answers to the questions

- **Test inventory.** `TESTS.md` now lists the W-01, W-02 and W-05 tests (2c1429151); W-05's test is `ArchiveCapturedInputsTests.A_folder_creation_in_a_cabinet_is_refused_at_admission_with_CAB_OP_08`.
- **W-02 lane.** The Windows lane of the candidate's requalification sets `FILECAT_EDIT_LIVE_SMB` to a folder on a disposable SMB share, as it sets `FILECAT_TEST_REMOTE_FOLDER` for the trust case; until that run the test has not run in a lane.
- **W-06 and W-07 tests.** W-07's test checks the per-folder file ranges; their first entries are computed once per rewrite in one pass over the entries. W-06's scale case runs in the candidate's scale lane (`FILECAT_ARCHIVE_SCALE=1`).

## The follow-up review as delivered

The text below is the reviewer's, unchanged except that local paths are replaced by placeholders.

---

## CABW follow-up: the fixes of the source-074 CAB writing review

- First review: `CABW-review-074.md` (candidate `074977cb97318c2879c212808c5a885a37be3ecd`).
- Disposition record: `docs/validation/cab-archive/CABW_REVIEW_074_20261201.md`.
- Code reviewed: read-only checkout `<local path>`, detached HEAD `2540abbea`. Every line
  number below is at `2540abbea`.
- Method: reading only (`git show`, `git log`, `git diff`, ripgrep). Nothing was built, restored, run or tested.
  Whether a test catches a regression is reasoned from the code.

### Scope read

**Fixing commits (production hunks, read in full):** `56ad651b8` (`CabRewriteEngine`, `WindowsFileOperations.EditCopy`,
`ArchiveProvider.ExplainUnavailable`), `cfcb743a2` (the W-03 and W-05 hunks: `CabTexts`, `ArchiveCabTransformPlan`,
`ArchiveNativeJobBackend`, `ArchiveWorkflowReview`, `ArchiveJournaledTarPreparation`, `ArchiveNativeMoveSources`,
`ArchiveJobPlanning`, `ArchiveCreationDialog`, `MainViewModel.Archives`, `UI_TEXT.md`), `66d6c1ba2` (W-06),
`a8f750372` (W-07), `1ea2cd277` (Q5), `33099555a` (Q1 test), `2f53bc786` (the Q2 plan sentence), and for W-08 the
Quantum removal `21502f722` (rule and planner hunks). For W-02's history, `8ad16cccf` (the rename it reverted).

**Code as it is now:** `Writing/CabRewriteEngine.cs` (whole file), `Writing/StrictCabCatalog.cs` (budget, `Manifest`,
file order), `Platform.Windows/WindowsFileOperations.EditCopy.cs` (`PublishEditCopyCore`), `Elevation/NtFile.cs`
(`Rename`), `ArchiveProvider.cs` (`GetCapabilities`, `ExplainUnavailable`), `ArchiveProvider.Writing.cs`
(`ReadOnlyReason`, `CachedWriteRefusal`, `IsCabinet`), `ArchiveCabTransformPlan.cs` (budget start, folder rules,
refusals), `ArchiveWriteOptions.cs` (`ArchiveCabBudget.CatalogRetainedBytes`), `ArchiveWriteContracts.cs`
(`AddMetadata`), `ArchiveWriteManifest.Reserve`, `ArchiveWorkflowReview.cs` (consents, `Guard`, `CabFacts`, the heap it
passes), `ArchiveWriteMessages.ForUser`, `ArchiveNativeJobBackend.cs` (`Execute`, the CAB parts and summary),
`ArchiveJobPlanning.cs` (constructor), `CabTexts.cs` (CAB-OP and guard members), `CabRules.cs` (Quantum rule),
`App/ViewModels/MainViewModel.Commands.cs` (`EditNew`, `Explain`), `WindowsArchiveRestorationLease.cs`,
`ArchiveContentRestoration.cs`, `ArchiveJournaledSnapshotPreparation.cs` (`ReviewInputs`), `CabMszipEncoder.cs` (what
it uses).

**Tests read:** `CabRewriteEngineTests.cs` (W-01, W-07, Q1, Q5), `WindowsArchiveEfsEditTests.cs` (W-02),
`CabReviewTests.cs`, `CabProviderWritingTests.cs` (CAB-OP-08 and refusal rows), `CabConsumerTests.cs` and
`EmbeddedCabinetWriteRefusalTests.cs` (nested CAB-OP-08), `ArchiveJobPlanningTests.cs` (W-05), `CabBudgetTests.cs` and
`ArchiveWriterScaleTests.cs` (W-06), `CabMszipCodecTests.Encoder.cs` (Q4); their entries in
`eng/validation/cab-archive/test-cases.json`.

**Specification read:** plan §4.6 rule 7, §5.2.5, §5.5.2 step 3, §5.7.3 step 4, §5.8.1 (Save copy and recovery
bullets), §6.3; `UI_TEXT.md` §1 (storage, placeholders, singular table), §2 and §3 rows of CAB-OP, CAB-RV and
CAB-RV-G; `TESTS.md` (attachment table, the rows the fixes added).

**Not read:** writing code that no CABW fix changed; the reading-side fixes (CABR follow-up), except the decoder
reuse in `StrictCabCatalog` and `CabRewriteEngine`, which serves both.

### Findings and questions of the first review

| ID | Verdict | Evidence at `2540abbea` | Regression test |
|---|---|---|---|
| W-01 | Resolved | `CabRewriteEngine.cs` 72: a source member the cursor's CAB folder does not hold (`SourceCursor.Holds`, 253) takes the same path as a member without a cursor: it must be empty in the plan and the catalog (79) and its catalog digest is used (80); the cursor is not touched, and `Finish` (88) still checks the folder. A non-empty member outside the cursor still throws `InvalidRequest` (79). | `CabRewriteEngineTests.cs` 178–211: the emptied folder after the touched last folder, and before it (the review's scenario). Both fail on the candidate (`Copy` refused the member). The rule-7 attachment table of `TESTS.md` was not extended with this row, as the first review asked. |
| W-02 | Resolved | `WindowsFileOperations.EditCopy.cs` 187–189: `NtFile.Rename(output, tx is null ? null : directory, name, …)`: without a transaction a leaf name renames within the stage's own folder, which was created relative to the held folder (152); no path is resolved (`NtFile.cs` 279–284). CAB Save copy (`replaceExisting` false, 126) is an atomic no-replace rename; other formats on a share keep their replace rename. | `WindowsArchiveEfsEditTests.cs` 453–484 (UNC destination, then the occupied name). It runs only where `FILECAT_EDIT_LIVE_SMB` names a UNC folder (registry kind "optional"); no CI lane or validation record sets it, so ordinary lanes would not catch a return of the `\??\` form (drive-letter destinations work either way). |
| W-03 | Resolved | CAB-OP-01 to -06, -10a/b, -11 and CAB-RV-G1 to G3 are `CabTexts` members with the catalog wording, `Size` and invariant `N0` (`CabTexts.cs` 36–47), used by the planner (`ArchiveCabTransformPlan.cs` 320–340, 390, 410–411), the dialog (`ArchiveCreationDialog.cs` 293, 295, 308) and the guards (`ArchiveWorkflowReview.cs` 306–316, `ArchiveJournaledTarPreparation.cs` 50; `InvalidRequest` shows the text, `ArchiveWriteMessages.ForUser`). CAB-RV lines: sizes, `N0` and the singular table (`ArchiveNativeJobBackend.cs` 354–389); CAB-RV-03 and CAB-RV-13 share `CabPortions` (404–427), only CAB-RV-03 adds the explanation, and neither is shown when no portion applies (370, 260). CAB-RV-01 (173) and CAB-P-07 (`MainViewModel.Archives.cs` 350) escape the name. | `CabReviewTests.cs` (15 cases, e.g. 348–387 cost line and full catalog shape, 566–610 summary with the no-portion case). They fail on the candidate (raw byte counts, "1 CAB folders", "Cabinet: ."). |
| W-04 | Partly resolved | Done: CAB-OP-08 for every cabinet (`ArchiveProvider.cs` 184). Not done: `ReadOnlyReason` still returns the CAB reason without CAB-RO-NEXT (`ArchiveProvider.Writing.cs` 77; the file is unchanged since the candidate), and the generic arm appends " Copy (extract) members with F5 …" (`ArchiveProvider.cs` 190–192). Reachable: Shift+F4 (`EditNew`) asks `ExplainUnavailable(CreateFile)` (`MainViewModel.Commands.cs` 174, 222), which a cabinet never grants; in a listed set member on a composed route it says "{CAB-RO-01} Copy (extract) members with F5 to work with them in a folder." instead of CAB-RO-01 + CAB-RO-NEXT (plan §5.2.5, `ReadOnlyReason` bullet). | `CabProviderWritingTests.cs` 33 onward and `CabConsumerTests`/`EmbeddedCabinetWriteRefusalTests` catch the CAB-OP-08 part (nested rows fail on the candidate). `The_refusal_comes_before_the_volume_and_incomplete_listing_reasons` (123–150) covers TransferTarget, Delete, Rename and ExternalEdit, which used CAB-RO-NEXT already at the candidate; no test covers `CreateFile` or `Recycle`. |
| W-05 | Resolved | `ArchiveJobPlanning.cs` 18–25: a CAB plan with a `CreateFolderEntry` change throws `UnsupportedFeature` with CAB-OP-08 attached as the user text and the refusal ID, before queueing (`ArchiveTargetReview.cs` 39) and in the job (`ArchiveNativeJobBackend.cs` 97). | `ArchiveJobPlanningTests.cs` 31–39; fails on the candidate (no exception). Not listed in `TESTS.md`. |
| W-06 | Resolved | `ArchiveWriteOptions.cs` 131 onward: `CatalogRetainedBytes` rebuilds the strict catalog's charge (`StrictCabCatalog.cs` 45, 53, 151: tables, 128 per entry, 4 MiB, names, metadata, 512, features) from the assessment; the planner charges it in both processes and keeps only 640 bytes per member (`ArchiveCabTransformPlan.cs` 147, 154). The names and metadata it no longer charges twice are the catalog's own instances (`StrictCabCatalog.cs` 169–170). The worker adds any excess of its catalog over the figure (`CabRewriteEngine.cs` 35–40). The parent passes its review heap without the source manifest (`ArchiveWorkflowReview.cs` 205), so nothing is counted twice. | `CabBudgetTests.cs` 137–160 (figure equals the catalog's for four fixtures with 65,535 entries among them; the planner refuses when the figure does not fit): fails on the candidate. `ArchiveWriterScaleTests.cs` 40–78 is opt-in (`FILECAT_ARCHIVE_SCALE=1`); no record of a run yet. The four fixtures have no CAB-folder reserve, so the `features[10]` term is not exercised (that term is the cbCFFolder byte that CAB-OP-06 also reads). |
| W-07 | Resolved | `CabRewriteEngine.cs` 46–48 and 130–137: one prefix sum per rebuild gives each source folder's first file (the strict catalog keeps files grouped in folder order, `StrictCabCatalog.cs` 72, 147); the cursor takes its range (58–59, 241–253). | `CabRewriteEngineTests.cs` 561–592 checks every folder's range on five uneven folders; it would catch a wrong range, not a return to the quadratic count. |
| W-08 | Moot | Quantum decoding left the scope (`QUANTUM_SCOPE_DECISION_20261201.md`); any Quantum folder makes the cabinet read-only (`CabRules.cs` 70–72, CAB-RO-18), so the strict catalog refuses it and the writer never gets one; the planner's branch is a guard (`ArchiveCabTransformPlan.cs` 273). | — |
| Q1 | Resolved | A test was added (`33099555a`). | `CabRewriteEngineTests.cs` 594–614: 96 MiB of zeros, window 15, levels 2 and 3, read back through the strict catalog, whose decoder applies the expansion check after `MemberLimits.RatioAfter`. A change that compresses zeros past 1,000:1 would fail it. |
| Q2 | Resolved (answer right) | The lease observes the current target afresh (`WindowsArchiveRestorationLease.cs` 40) and requires its version, metadata and origin digests to equal the journaled output (41–42), else `NeedsReview`; that observed target is what `ArchiveJournaledSnapshotPreparation` reviews (`ArchiveContentRestoration.cs` 42–43; `ArchiveJournaledSnapshotPreparation.cs` 129). A signed or broken target has other bytes and cannot match. Plan §5.8.1 says so. | No new test was named; the check is the lease's existing comparison. |
| Q3 | Resolved | The leaf-name rename is back (W-02). The stated intent ("a mistake") cannot be checked by reading. | See W-02. |
| Q4 | Resolved (answer right) | The encoder uses the runtime's `DeflateStream` (`CabMszipEncoder.cs` 2, 26) and the decoder the vendored inflater; the encoder tests assert `LastConsumed` equals each block's length (`CabMszipCodecTests.Encoder.cs` 30, 75, 108), which is the strict catalog's unused-bytes rule, on every registered RID. | Those tests. |
| Q5 | Resolved | `CabRewriteEngine.cs` 139–147 (`ReadSource`: an early end in a raw copy is `SourceChanged`, used at 117 and 121) and 296–304 (`NextBlock`: decoder damage or an early end is `SourceChanged`, used by `Consume` and `Finish`). Other I/O errors stay errors. The cursor now reuses one decoder state per rebuild (45, 250). | `CabRewriteEngineTests.cs` 616–649: a source truncated after step 3 (raw copy) and a flipped payload byte (re-decoded folder) both give `SourceChanged`; on the candidate they threw `EndOfStreamException` and `InvalidDataException`. |

### New findings in changed code

None. I read the changed hunks listed above for defects the fixes introduced (the W-01 branch and `Holds`, the
prefix sum, `ReadSource`/`NextBlock` and the shared decoder set, the restored rename, the CAB-OP, CAB-RV and guard
builders against `UI_TEXT.md` including every singular form, the admission refusal, the budget figure against the
catalog's charge and the review's heap) and found none.

### Questions

- **Test inventory.** `TESTS.md` names neither the W-01 test (the attachment table has no row for a re-encoded last
  folder) nor the W-02 and W-05 tests; all three are registered in `test-cases.json`. Should `TESTS.md` list them?
- **W-02 lane.** Is there a lane that sets `FILECAT_EDIT_LIVE_SMB`? Without one, the only test of the UNC rename never
  runs.

### Counts

Findings not resolved: 1 (W-04, partly resolved: CAB-RO-NEXT is still missing where `ReadOnlyReason` returns the CAB
reason). New findings: High 0, Medium 0, Low 0.
