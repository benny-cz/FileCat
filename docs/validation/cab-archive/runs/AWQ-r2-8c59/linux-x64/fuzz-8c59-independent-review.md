# Independent review: zip-archives oracle change (10174163b) and e5e4 fuzz-transport equivalence at candidate 2c65

Reviewed 2026-12-04, read-only. Checkout `{tmp}\worktrees\cab-2c65-package` at
`2c65dedc916bbd73bdcdcdd8e43b9194d5341519` (HEAD checked). e5e4 = `e5e4a4f476d8cf620c65c4773e82c294ecf016a7`
(`git merge-base --is-ancestor` e5e4 2c65 checked). Paths below are relative to that checkout unless stated.

Method: `git show`/`git diff` of both commits; static reference tracing through `src`, the harness and its linked
fixtures; an independent Python re-derivation of the test's ZIP and of both end-record rules; a scan of the managed reports
inside the 46 sealed `cab-fuzz-candidate-e5e4-*-evidence.tar.gz` transports (Python `tarfile`, streamed, nothing
extracted). Not done: I did not build anything, did not replay the two campaign inputs the commit message mentions, and
did not touch the Ubuntu guest, the Mac or any running process. Helper scripts (scratch, not evidence):
`{scratch}\scripts\end_record_check.py` and
`{scratch}\scripts\scan_transports.py`.

## Verdicts

- **A: sound. No defect found.** The exemption fires only when the fresh verifier refuses at the strict catalog's
  end-record step, which is the profile's own rule for that stage; the independent byte count matches the catalog's
  candidate rule exactly. The product behavior agrees with the ZIP profile design and with the plan's Verifying state.
  The plan's FZ05 row does not mention the exception yet (non-blocking). The new test pins the behavior. By code analysis
  it gives the same bytes on all three platforms; I did not run it. Non-blocking suggestions S1 to S6 below.
- **B: every family except zip is equivalent at 2c65.** No target reaches code in the six changed product files. The
  changed harness file runs only under `zip-archives`. **zip (`zip-archives`) is not equivalent**: its oracle changed,
  so it must run at 2c65, as `{tmp}\cand-2c65\FREEZE.txt` already plans. The e5e4 reports agree: none lists a
  method of the changed classes.

## A. Commit 10174163b (zip-archives oracle)

The commit replaces the zip target's calls to the shared `WriterRun.RebuildAndVerify` (`WriterTargets.cs:60-87`,
identical at e5e4 and 2c65) with a ZIP-only copy (`ZipTargets.cs:142-162`). The copy returns null, and the input counts
as refused (`ZipTargets.cs:42,81,91`), only when the verifier throws `UnsupportedFeature` **and**
`EndRecordCandidates(bytes) >= 2` (`ZipTargets.cs:157`). Every other verifier refusal still becomes the oracle's
`InvalidOperationException` (`:159-160`). Apart from the new catch, the copy behaves like the shared helper: no
`wrapStage`, password or CAB arguments; `RebuildAsync`'s grant and `VerifyAsync`'s CAB parameters default to null
(`ArchiveTransformClient.cs:23-24`, `ArchiveVerificationClient.cs:37-40`); and the manifest-digest check is kept
(`:154`).

### A1. Soundness

**1. Every way the verifier can refuse with UnsupportedFeature, in the order it runs.**

| Step | Location | Can it throw UnsupportedFeature for a ZIP stage? |
|---|---|---|
| Parent profile and features check | `src/FileCat.Core/Archives/ArchiveVerificationClient.cs:46-47,50,61` | Only `ArchiveZipFeatures.Validate` (`ArchiveZipMetadata.cs:168-171`), for a malformed features record. That record comes from the plan (`ArchiveZipTransformPlan.cs:135`), not from the stage bytes. |
| Parent request and grant validation | `ArchiveAssessmentClient.cs:66-67` | Depends on the request only, not on the stage bytes. |
| Worker format gate | `src/FileCat.Archives/Writing/ArchiveAssessmentWorker.cs:33-34` | No: ZIP is implemented. |
| Worker full-source digest | `ArchiveAssessmentWorker.cs:48-50` | No (SourceChanged). |
| Catalog preconditions | `StrictZipCatalog.cs:38` Invalid, `:40` BudgetExceeded (`ArchiveWriteContracts.cs:278`), `:41` Invalid, `:48` read (Invalid on truncation) | No. |
| **Catalog end-record scan** | `StrictZipCatalog.cs:50-55` | **Yes, at `:53`, when it finds the second candidate.** |
| All other catalog refusals | `StrictZipCatalog.cs:65,71,77,80,85,95,99,117,130,143,147`, then ParseCentral, ParseExtras, Text, CompareDecoder | Yes, but every one runs after `:53`. |
| Manifest | `ArchiveAssessmentWorker.cs:74` (`ArchiveZipFeatures.Level`/`Create`) | Runs after the catalog. |

The worker sends only the reason code over the wire (`ArchiveAssessmentWorker.cs:140-147`), and the parent rethrows it
(`ArchiveAssessmentClient.cs:69-71,159-165`). The harness therefore cannot see the catalog's message, so a byte-level
discriminator is the right design. The scan is the first content check. It does not stop at the first candidate: it
throws on the second one. So for a stage with two or more candidates, the verifier's outcome is fixed by `:53`. The only
UnsupportedFeature sources that run earlier are the parent checks, and those do not depend on the stage's content. They
cannot correlate with a content-formed decoy, and a defect in them would fail on ordinary inputs. Under the guard,
"UnsupportedFeature and two or more candidates" is equivalent to "refused at `StrictZipCatalog.cs:53`".

**2. `EndRecordCandidates` against the catalog rule.**

- **Search range.** The catalog reads `R = min(L, 76+22+65535)` bytes (`:46`) and scans region positions
  `[max(0, R-22-65535), R-22]`. In file offsets that is `[max(0, L-65,557), L-22]`, because 65,633 is at least 65,557. The
  harness loops over `[max(0, L-22-65535), L-22]` (`ZipTargets.cs:171`). The ranges are the same.
- **Predicate.** Both read a little-endian u32 equal to `0x06054b50` (`StrictZipCatalog.cs:23`; `ZipTargets.cs:172`) and a
  u16 at +20 equal to `L - pos - 22` (int comparison in both).
- **Decision.** The catalog throws at the second hit; the harness counts all hits and requires at least 2.
- **Length under 22.** The catalog refuses with Invalid before scanning; the harness returns 0. This cannot change the
  guard.
- **Property check.** A Python re-implementation of both rules gave identical decisions on 3,000 random buffers
  (lengths 22 to about 132 KiB, including 65,556, 65,557, 65,558, 65,633 and 65,634), with candidates planted at both edges
  of the range: 0 mismatches.
- **Independence.** The code is independent (no call into the catalog). The rule is deliberately the same.

**3. Could it hide a real writer defect?**

For each exempted input, nothing checks the writer's output any more. Before this commit those inputs crashed, so they
were never content-checked either. As a class, no defect is hidden.

A second candidate needs a 32-bit end signature plus a 16-bit field equal to the remaining distance. The writer emits the
end signature only in the final record (`ZipRewriteEngine.cs:194-201`). Every other byte it writes is one of:

- a fixed signature;
- a header field from the plan: the ForCaptured metadata or the source's metadata;
- a content-determined value: payload bytes, a CRC, a size or an offset.

In modes 0 to 2 the archive comment is always empty:

- Modes 0 and 2 have no source; the features record is `ArchiveZipFeatures.Create([])` (`ArchiveZipTransformPlan.cs:135`)
  and the writer uses `catalog?.Comment ?? []` (`ZipRewriteEngine.cs:96`).
- Mode 1's source is written by `ZipArchive` without a comment (`ZipTargets.cs:195-206`).

So the real end record is the last 22 bytes. A writer bug that duplicates, misplaces or pads end records yields 0 or 1
candidates, and the oracle still fails. Only crafted content can raise the count to 2.

**4. Could it hide a verifier defect?**

- If the catalog wrongly reported a second end record, the independent count would be 1, and the oracle still fails.
- On stages with two or more candidates, no other catalog check runs anyway.
- The opposite direction is a pre-existing gap: if the catalog *accepted* an ambiguous ZIP, no oracle would notice. The
  runtime reader takes the end record nearest the end (`StrictZipCatalog.cs:57-59`) and would agree. See S3.

### A2. Product behavior against the design note and FZ05

- **ZIP worker profile design.** The Framing row (`docs/validation/archive-writing/ZIP_WORKER_PROFILE_DESIGN.md:16`) lists
  "several end records that could be valid" as refused. Verification "runs the same strict catalog … FileCat's own output
  has no exemption" (`:60-61`). Refusing such a stage and publishing nothing is consistent with both. The existing catalog
  test already pins the same refusal for sources (`tests/FileCat.Core.Tests/ArchiveZipCatalogTests.cs:201,226`,
  `fake-end-in-comment`).
- **Plan §7.1.** The Verifying failure outcome is "Original unchanged; no 'best effort' publication"
  (`docs/design/FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md:541`). Consistent.
- **FZ05** (`FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md:1186`): "every successful result accepted by strict verifier and
  independent qualification oracle". A stage that fresh verification refuses is not a successful result of the operation,
  so the requirement as written still holds. The harness had enforced the stronger reading, "every stage the writer
  completes verifies", and now carves out one class. That exception is recorded only in the design note (`:66-72`) and in
  `ZipTargets.cs:18-19,132-141`. Recording it against FZ05 too (plan §13.3 or `FUZZ_CAMPAIGN_SETUP.md`) would keep the
  requirement and the oracle in step. Non-blocking.
- **Wording of the new design paragraph** (non-blocking):
  - "Stored content" is narrower than what the oracle accepts. The oracle accepts any stage with two or more candidates.
    That also covers verbatim bytes inside Deflate stored blocks at levels 0 to 2, and content-chosen header values such
    as a CRC of `0x06054b50` in a descriptor (in the product, with a large enough central directory). All of these are
    content-determined, so the behavior is right; the note just describes a subset.
  - "The profile leaves the writer no layout that avoids it" is stronger than the code. The catalog also admits unsigned
    descriptors (`StrictZipCatalog.cs:277-288`) and a ZIP64 end record plus locator even when no field needs them
    (`:73-94`), so another layout could dodge one particular decoy. But content can carry one decoy per layout, so no fixed
    layout avoids every crafted input. Suggested wording: "no layout that avoids every such content".

### A3. The new test (`tests/FileCat.Core.Tests/ArchiveZipPipelineTests.cs:149-174`)

**What it pins:**

- the 236-byte length, which fixes the layout the decoy depends on;
- the catalog's `UnsupportedFeature` with "more than one possible end record", the `:53` step;
- the real `archive-verify` child process refusing with `UnsupportedFeature`.

If the layout ever changes, the test fails loudly rather than passing silently: either the length assertion fails, or the
verifier accepts and `ThrowsAsync` fails. Messages are plain literals (`ArchiveWriteContracts.cs:19-24`), not localized.

**Portability: identical bytes on Windows, Linux and macOS.** New members get `ArchiveZipMetadata.ForCaptured`
(`ArchiveZipMetadata.cs:131-141`; called at `ArchiveZipTransformPlan.cs:124`):

- recording host Unix on every platform, with external attributes `(0x1a4|0x8000)<<16`;
- an extended timestamp with the modification time only (9-byte UT field, local and central);
- no NTFS or owner fields, and an empty comment;
- a DOS time from the input's explicit `localOffsetMinutes` (60), not the machine's time zone;
- `dosAttributes` (0x24) not used by the ZIP plan.

Level 3 is stored: the bytes are copied, with no zlib involved (`ZipRewriteEngine.cs:144,151`). The descriptor is signed
and 16 bytes long (`:166-171`), and the extra fields are canonical (`:248-281`). There is no `OperatingSystem`,
`TimeZoneInfo` or `Environment` use in `ZipRewriteEngine.cs`, `ArchiveZipTransformPlan.cs` or `ArchiveZipMetadata.cs`.

The decoy depends only on lengths:

| Part | Bytes |
|---|---|
| Local header (30 + 7 + 9) | 46 |
| Stored data | 90 |
| Descriptor | 16 |
| Central record (46 + 7 + 9) | 62 |
| End record | 22 |
| **Total** | **236** |

The decoy sits at offset 124 (payload offset 78). Its comment-length field is at offset 144, the low half of the
descriptor's compressed size, 90, which equals 236 - 124 - 22. In general, a member of length L aligns when
L = central size + 28. My independent Python re-derivation of the writer layout gave 236 bytes, a refusal under the
catalog rule, and a harness count of 2.

**It is the campaign's stage.** The test input is the zip target's mode-2 base stage: name "payload" (`ZipTargets.cs:88`)
and the same `Input()` values (`:191-193`). `payload[0] = 0x74`, so `FuzzInputAttributes.FromPayload` also gives 0x24.

**Minor gaps:**

- The test does not assert that both children were reaped, as the class's `Transform` helper does (`:39`).
- It cannot exercise `EndRecordCandidates`, which lives only in the harness. That function is covered only by the replay
  of the two campaign inputs, which I did not rerun.

### Non-blocking suggestions

- **S1. Keep the independent content oracle on the exempt path.** The runtime reader takes the end record nearest the end,
  which is the writer's real one (`StrictZipCatalog.cs:57-59`). So `Same(expected, Read(stage))` could still run before
  returning null. The exemption would then waive only the strict verifier's acceptance, not the content check, which
  closes the per-input masking in A1.3. I have not run this.
- **S2. Make the exemption countable.** For example, `Stats.OracleSkipped`: it is reported and has no floor
  (`verify_fuzz_candidate_transport.py:254`). Today exempted inputs cannot be told apart from typed refusals in a
  campaign report.
- **S3. Check the end record in both directions.** Assert `EndRecordCandidates(bytes) == 1` for every stage the verifier
  accepts (modes 0 to 2, and mode 2's accepted mutants) and for every source mode 3 admits. That would catch a regression
  in which the catalog accepts an ambiguous ZIP.
- **S4. Mode 2 could keep mutating an exempt base stage.** The FZ07 oracle does not need the base to verify; that input
  space is now dropped. Minor.
- **S5. Docs.** Record the FZ05 exception and fix the two wording points in A2.
- **S6. Test.** Optionally assert the children were reaped, and that `zip[124..128]` is `PK\x05\x06`, to document the
  mechanism.

## B. Equivalence of the e5e4 transports at 2c65

### Changed build inputs (checked)

`git diff --name-only --no-renames e5e4 2c65` lists 147 paths. `fuzz_build_input`
(`verify_fuzz_candidate_transport.py:297-310`) selects exactly these seven, matching the task and `FREEZE.txt`:

- `eng/validation/archive-writing/ArchiveFuzzHarness/ZipTargets.cs`
- `src/FileCat.Core/Archives/Linux/LinuxArchiveCgroup.cs`
- `src/FileCat.Core/Archives/Linux/LinuxArchiveIsolation.cs`
- `src/FileCat.Core/Archives/Linux/LinuxArchiveJobBackend.cs`
- `src/FileCat.Core/Commands/CommandRegistry.cs`
- `src/FileCat.Core/State/JsonFileStore.cs`
- `src/FileCat.Core/State/StateModels.cs`

Nothing else under `eng/validation/archive-writing/` changed: the runner, preparer, sealer and verifier are identical. The
harness csproj, `packages.lock.json`, `toolchain.json`, the 10 linked fixtures (`ArchiveFuzzHarness.csproj:22-33`),
`Directory.Build.*`, `global.json` and `NuGet.Config` are unchanged. The changed `ArchiveZipPipelineTests.cs` and
`LinuxArchiveCgroupTests.cs` are not linked into the harness.

### Reachability facts used in the table

**F1. ZipTargets.cs.** The file declares only `static class ZipArchives` (`ZipTargets.cs:21`), which has no static state
(`Version` is a const). It is referenced only under the `zip-archives` key:

- libFuzzer dispatch, `Program.cs:294`;
- replay, `Program.cs:177`;
- seed generation, `Program.cs:204` (`Seeds()` unchanged);
- structured mutation, `StructuredMutation.cs:198`.

The other writer targets use the shared `WriterRun`, which is unchanged (`WriterTargets.cs:60-87`; callers
`CabWriterTarget.cs:121`, `ContainerWriterTargets.cs:80,90,172`, `StandaloneTargets.cs:71,124`,
`StatefulTargets.cs:53`). For other targets, only the harness DLL's bytes differ, and the changed class is never loaded or
JIT-compiled.

**F2. Linux archive backend** (`LinuxArchiveCgroup`, `LinuxArchiveIsolation`, `LinuxArchiveJobBackend`). The only entry
points into the closure {JobBackend, Process, Isolation, GuestIsolation, Cgroup} are outside the harness:

- `src/FileCat.App/Services/AppServices.cs:464` (`LinuxArchiveJobBackend.Create`);
- `src/FileCat.App/Services/ArchiveWorker.cs:21-30` (`LinuxArchiveIsolation`);
- `src/FileCat.ArchiveWorker/Program.cs:11-19` (`LinuxArchiveGuestIsolation`/`Transport`).

Inside Core, the callers are only `LinuxArchiveProcess.cs:56-93` (itself called only by the job backend),
`LinuxArchiveGuestIsolation.cs:26` and `LinuxArchiveIsolation.cs:51,117,155`. The new members (`RuntimeProblem`,
`DelegationProblem`, `MissingControllerProblem`, `LandlockAbi`) are called elsewhere only from
`tests/FileCat.Core.Tests/LinuxArchiveCgroupTests.cs`, which is not in the harness.

The harness references only `FileCat.Core`, `FileCat.Archives` and `FileCat.SharpCompress` (`ArchiveFuzzHarness.csproj:16-19`).
`FileCat.Archives` never references the Linux folder, and the harness's reflection lookups
(`Program.cs:339,386,462,593-627`, `ContainerWriterTargets.cs:211-212`) do not name these types. Worker roles run in
process (`WorkerTargets.cs:78-111`: `ArchiveAssessmentWorker.Run*AfterIsolation`,
`ArchiveTransformWorker.RunAfterIsolation`), never through `LinuxArchiveProcess` or cgroups.

The one job-backend target, `publication-races`, runs only on Linux and macOS (`PublicationTargets.cs:37-38`). It calls
`UnixArchiveJobBackend.Create` with in-process launchers and the default availability (`PublicationTargets.cs:103-106,131`;
`UnixArchiveJobBackend.cs:48-58`). The Linux wrapper (`LinuxArchiveJobBackend.cs:13-28`) wraps that factory, not the
other way round. `publication-races` does reach `LinuxArchiveNative` through `UnixArchiveNative.cs:23`, and that file did
not change.

**F3. CommandRegistry.cs.** The change adds `CommandIds.RenameTab` and one `Add` in `CreateDefault`. No file outside
`src/FileCat.App` references `CommandRegistry`, `CommandIds` or `FileCat.Core.Commands`, and there is no module
initializer in Core or Archives.

**F4. JSON state** (`JsonFileStore.cs`, `StateModels.cs`). The change touches `SaveCore`'s temp-file mode and adds
`TabState.CustomName`, which also changes the source-generated `StateJsonContext`.

- **JsonFileStore callers:** `Search/WorkingSets.cs:62,223` and `State/WindowsSettingsFile.cs:28,66`. These are
  constructed only by `FileCat.App` (`AppServices.cs:32,138`).
- **StateModels types** are used only by `Core/Tools/*` (whose users outside Tools are App and `FileCat.Platform.Windows`),
  `Search/WorkingSets.cs`, and `State/{AppearanceTransferV1,DialogSizeMemory,WindowsSettingsFile}` (users: App and each
  other).
- **Parsers the harness reaches** (`JobJournal`, `EditSessions`/`EditSessionStore`, `EmbeddedCabinetHostReader`,
  `ArchiveProvider`, `ZipProvider`) import `FileCat.Core.State` only for `ProcessAuthority`, which did not change.

**F5. Build-only effects, not behavior.**

- `FileCat.Core.dll` changes in the six files. `FileCat.Archives` and `SharpCompress` sources are unchanged; I did not
  check whether their built bytes are identical.
- The three Linux classes are in the instrumented namespace (`Program.cs:47-53`). The e5e4
  `instrumented-types-core-clean.json` lists 29 Linux-folder types out of 653 Core types, these three among them.
- SharpFuzz 2.3.0 numbers locations from a fixed-seed generator in instrumentation order. I checked this by reflection on
  the package in the NuGet cache: `SharpFuzz.IdGenerator` is built with `new Random(0x130F4C29)` and returns 16-bit IDs.
- So the 2c65 instrumented Core will likely give many unchanged locations different coverage IDs from e5e4's. That
  changes libFuzzer's feedback labels, like a different seed, but not what any reached code does.
- CommandRegistry and State are outside the instrumented namespaces and have no such effect.

### Per-family table

"Equivalent" means the changed inputs cannot change the target's executed behavior. Build bytes differ only as in F5.

| Family (targets) | Equivalent | ZipTargets.cs | Linux archive backend | Command registry | JSON state |
|---|---|---|---|---|---|
| tar (tar-strict, member-keys, create-inputs, update-changes, verify-output) | **Yes** | These targets dispatch to Tar, MemberKeys, CreateInputs, UpdateChanges and VerifyOutput, never ZipArchives; the writer targets use the unchanged shared WriterRun (F1). | In-process worker roles only; `tar-strict` calls StrictTarCatalog by reflection (`Program.cs:599-605`); no job backend (F2). | Never referenced from Core, Archives or the harness (F3). | Not reachable from the TAR catalog, plans or worker roles (F4). |
| compressed-streams (gzip-strict, bzip2-strict, zstd-strict, standalone-streams) | **Yes** | Strict wrapper streams via `Format.Bind` (`Program.cs:585-597`); `standalone-streams` uses StandaloneTargets and the shared WriterRun (F1). | In-process roles; no backend, process or cgroup code (F2). | Unreachable (F3). | Unreachable (F4). |
| sevenzip (sevenzip-strict, sevenzip-password, sevenzip-writer) | **Yes** | Format reflection (`Program.cs:606-612,620`) and ContainerWriters with the shared WriterRun (F1). | In-process roles; password sessions are FileCat.Archives code (F2). | Unreachable (F3). | Unreachable (F4). |
| rar5 (rar5-strict, rar5-password, rar5-writer) | **Yes** | Format reflection (`Program.cs:613-620`) and ContainerWriters (F1). | In-process roles (F2). | Unreachable (F3). | Unreachable (F4). |
| zip (zip-archives) | **No: rerun at 2c65** | This is the target's own oracle; `RebuildAndVerify` and `EndRecordCandidates` changed (`ZipTargets.cs:142-176`), so the e5e4 run (stopped by this finding) cannot carry over. | Not reached either (in-process roles, `ZipTargets.cs:146,151,209`), so the oracle change is the only difference. | Unreachable (F3). | Unreachable (F4). |
| shared (worker-frames, stream-faults, repeated-cancel, publication-races, journal-state, journal-record, session-record, capture-record, save-copy-intent, save-copy-receipt, manifest-member) | **Yes** | WorkerFrames, StreamFaults, RepeatedCancellation, PublicationRaces and the reflection record parsers (`Program.cs:333-516`); none touches ZipArchives (F1). | `publication-races` differs from its family: on Linux it drives `UnixArchiveJobBackend` with in-process roles and reaches only the unchanged `LinuxArchiveNative`, never the three changed classes. The others never construct a backend (F2). | Unreachable (F3). | The record parsers (EditSessionStore, EditSaveCopy*, JobJournal, ArchiveTransactionCollector) use `FileCat.Core.State` only for ProcessAuthority, never JsonFileStore or StateModels (F4). |
| cab-read (cab-header, cab-reader, cab-set, cab-mszip-decoder, cab-lzx-decoder, cab-lzx-tokens, cab-test, cab-inspector, authenticode-signature) | **Yes** | CabReadTargets only (F1). | No worker process or backend; Core CAB and Inspect code plus Archives CAB readers (F2). | Unreachable (F3). | Unreachable (F4). |
| cab-signature (cab-trust-answer; "cab-trust" in the structured lanes) | **Yes** | CabSignatureTargets only (F1). | SignatureTrustAnswer and CabInspector only (F2). | Unreachable (F3). | Unreachable (F4). |
| cab-write (cab-strict-catalog, cab-lzx-roundtrip, cab-mszip-roundtrip, cab-writer, cab-plan-assessment) | **Yes** | CabWriteTargets, CabWriterTarget (shared WriterRun, `CabWriterTarget.cs:121`) and CabPlanAssessmentTarget (F1). | In-process roles for cab-writer; no backend (F2). | Unreachable (F3). | Unreachable (F4). |
| cab-embedded (pe-cabinet-locator, cfb-msi, cab-host-reader) | **Yes** | CabEmbeddedTargets only (F1). | No backend; EmbeddedCabinetHostReader is Archives code (F2). | Unreachable (F3). | EmbeddedCabinetHostReader uses `FileCat.Core.State` only for ProcessAuthority (F4). |

Proposed one-line equivalence reasons for the declaration (each run lists all seven):

- **ZipTargets.cs:** "Harness-only ZipArchives class, dispatched only for zip-archives (Program.cs:177,204,294;
  StructuredMutation.cs:198); WriterRun and every other target unchanged."
- **The three Linux files:** "Confined Linux worker composition, reached only from FileCat.App and FileCat.ArchiveWorker;
  the harness runs worker roles in process and calls UnixArchiveJobBackend directly; no e5e4 report lists a method of
  these classes."
- **CommandRegistry.cs:** "UI command table (tab.rename), referenced only by FileCat.App."
- **JsonFileStore.cs and StateModels.cs:** "UI settings and workspace persistence (temp-file mode, TabState.CustomName),
  reached only via WorkingSets, WindowsSettingsFile and Tools from FileCat.App."

### Evidence from the sealed e5e4 transports

I scanned all 46 `cab-fuzz-candidate-e5e4-*-evidence.tar.gz` transports in
`{tmp}\worktrees\cab-archive\.tmp\storage-evidence\ubuntu`. Every `index.json` names candidate
`e5e4a4f476d8cf620c65c4773e82c294ecf016a7`. For each transport I read both the long and the short run's
`managed_report.production_methods`. List sizes range from 5 to 1,539 methods, so the 2,048 cap (`Program.cs:534`) was
never reached.

| Family | Transports | Targets present | Methods of the changed classes |
|---|---|---|---|
| tar | 0 | none | n/a |
| compressed-streams | 0 | none | n/a |
| sevenzip | 1 | sevenzip-password | 0 |
| rar5 | 6 | all 3 | 0 |
| zip | 0 | none | n/a |
| shared | 11 | all 11 | 0 |
| cab-read | 11 | all 9 | 0 |
| cab-signature | 0 | none | n/a |
| cab-write | 12 | all 5 | 0 |
| cab-embedded | 5 | all 3 | 0 |

- No report, long or short, contains a method of `LinuxArchiveCgroup`, `LinuxArchiveIsolation` or `LinuxArchiveJobBackend`.
  All three, with their nested types, were instrumented in the e5e4 images, so they could have appeared.
- `publication-races-long-e5e4-2` (long and short) reached 9 methods in `FileCat.Core.Archives.Linux`, all in the
  unchanged `LinuxArchiveNative`: `RequireOrdinaryIdentity()`, its two lambdas and closure constructors, `Read(...)`,
  `ReadPath(...)`, and the two static constructors. This matches F2.
- `CommandRegistry`, `JsonFileStore`, `StateModels` and the harness are not instrumented (`Program.cs:47-53,76-81`), so
  their absence from the lists says nothing. The static tracing above is the argument for them.
- **Caveat.** A method is recorded only when one of its locations with a not-yet-seen 16-bit ID runs
  (`Program.cs:262-266`). Core and Archives are instrumented in separate processes (`prepare_fuzz_candidate_guest.py:102-106,122-126`)
  from the same seeded sequence, so their location IDs coincide and the lists can miss methods. Absence is supporting
  evidence, not proof.
- Side observation, outside this review: the same aliasing folds Core and Archives locations together in libFuzzer's
  coverage map. This is pre-existing; I did not measure its effect.

### Scope caveat

This verdict covers the e5e4 to 2c65 delta only. The folder holds no e5e4 transport for the tar and compressed-streams
families, sevenzip-strict, sevenzip-writer or cab-trust-answer. The e5e4 record notes that cab-trust-answer's e5e4 seal
was refused and a replacement queued (`docs/validation/cab-archive/CAB_CANDIDATE_E5E4_20261203.md:102-103`).

- If those targets get e5e4 transports later, this review applies to them unchanged.
- If transports from older candidates are listed instead, `input_equivalence` diffs from the older tested commit
  (`verify_fuzz_candidate_transport.py:323-345`), and those longer diffs need their own review. The folder holds 17e
  transports for sevenzip-strict and -writer, and 1c7, 5175, 913 and 458 transports for cab-trust-answer.
