# Fuzz input-equivalence review: 8c59 (T) → final candidate tip (F)

An independent review of the input equivalence that lets the final candidate 347b1632e carry candidate 8c59's fuzz receipts (`fuzz-shared`, `fuzz-affected`): the review of the branch tip 2fa8a9f7a (F) and its addenda for the later commits cb0997c0c, 43050b680, c2a6153e2, 3480f11ba and 347b1632e, made on 5 and 6 December 2026, each by a separate reviewer given the code and the question, not the conclusion. They are retained as written; they name no machine path, account or host.

**Verdict: EQUIVALENT.** The 8c59 fuzz campaign is still evidence for the reviewed tip, for both reused cases, `fuzz-shared` (11 targets) and `fuzz-affected` (16 targets). Since 3cf3, the 8c59 → tip diff has two more paths that the fuzz build reads:

- `src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs` compiles into the instrumented `FileCat.Core.dll`. Nothing the harness builds, links or runs can construct it.
- `tests/FileCat.Core.Tests/CabSignedFixture.cs` is linked into the harness. None of the 27 targets calls it. In the CAB seed builders it no longer computes 256 extra certificates that the builders never wrote, and every seed comes out the same as before.

Builds of both commits in the reviewer's own worktrees confirm this. Every method body outside the three changed Core types is identical. The seeds are byte-identical, or structurally identical where they hold random keys. The manifest tool's rules accept all 453 paths for both cases. They refuse the control cases. Their blob pins match. Nothing blocks the reuse. Section 7 lists latent weaknesses of the checker, which this diff does not use.

## 0. Commits and method
- **T** = `8c59e7765e0b6683443ae964ae4805b62946b384`: the tested commit of the reused receipts.
- **P** = `3cf34ba85b1786e40c3fbac002031f7570437546`: the candidate of the earlier review (8c59 → 3cf3, 444 paths, verdict EQUIVALENT).
- **F** = `2fa8a9f7ae1a1c34fd807851d88ca30334e4b87f`: the tip of `codex/cab-archive` that was reviewed (`git rev-parse codex/cab-archive`). The review started at `f7debcc13768886443cbe9df6ba58f11b95e41bd`, and the branch moved during it. F differs from f7de only in `eng/validation/cab-archive/test_manifest_cab_prelist.py` (one commit, "Test the review fixes' input-equivalence exception for the fuzz cases"). That path is already in the T→f7de list, so T→F lists the same 453 paths. A later tip needs its own diff check.
- **Method:**
  - The shared worktree was only read.
  - I made two detached worktrees of my own, one at F and one at T. In them I built the manifest tool, `src/FileCat.Archives` (Release, `-p:CopyLocalLockFileAssemblies=true`, as the fuzz image build does) and the harness. Both worktrees were removed afterwards.
  - Helper scripts and outputs stayed in a scratch folder outside the repository:
    - a predicate runner that loads the tool by reflection
    - an independent transcription of the rules
    - a dnlib method-body comparer
    - seed and DER structure comparers
  - I read every changed source in full where it matters: both fuzz inputs, the harness and its targets, and the lane scripts.

## 1. Path counts (verified)
- `git diff --name-only T F` lists **453 paths**: 420 added and 33 modified.
  - There are no deletions, renames or copies. `--name-status -M` and `--no-renames` both give 420 A and 33 M.
  - There are no mode changes: 452 files are 100644 and 1 is 100755 (`eng/package-linux.sh`).
  - There are no symlinks, no submodules and no non-ASCII names.
- **437 paths** have the same blob at P and F. Here I rely on the earlier review and spot-checked it (section 5):
  - 418 records under `docs/validation/cab-archive/runs/`: 352 .json, 36 .trx, 23 .tar.gz, 4 .md, 3 .txt
  - 19 others
- **16 paths** differ between P and F:
  - 9 had the same blob at T and P, so they are new to the T→F list.
  - 7 were already in the T→P list and changed again.
- `git diff --name-only T P` minus `T F` is empty: no earlier change was reverted.
- I ran two blob-identity methods: `git ls-tree` dumps, and per-path `git rev-parse <commit>:<path>`. They agree.

## 2. What the fuzz build and campaign read (re-verified at F)
- **Harness project** (`eng/validation/archive-writing/ArchiveFuzzHarness/ArchiveFuzzHarness.csproj`, same blob at T and F):
  - It has no ProjectReference.
  - Its HintPath references take `FileCat.Core.dll`, `FileCat.Archives.dll` and `FileCat.SharpCompress.dll` from the Release output.
  - It references SharpFuzz `[2.3.0]`.
  - It links exactly ten `FileCat.Core.Tests` helpers: CabTestBuilder, CabFixtureInputs, CabFixtures, CabTestParser, LzxTestStream, DeflateTestBits, **CabSignedFixture**, PeTestBuilder, CompoundFileTestWriter and MsiTestTableWriter.
  - Default globbing compiles only the harness folder.
  - All 15 harness `.cs` files, `packages.lock.json` and `toolchain.json` have identical blobs at T and F.
- **Product graph:** Archives references Core, Rar15 and ThirdParty/SharpCompress. Core references only BouncyCastle.
- **Build-system files:** the only build-system file in the diff is the manifest tool's `.csproj`. No `Directory.Build.*`, `Directory.Packages.props`, `global.json`, `NuGet.Config`, `.editorconfig`, `.gitattributes`, lock file, `.slnx` or `TestData` file changed.
- **Lanes behind the receipts:**
  - **Linux libFuzzer campaign:** 74 runs at e5e4a4f4 and 6 at 2c65dedc, carried to T by the campaign list's own 7-path record.
    - It was built by the validation host's scratch `build_fuzz_candidate_ubuntu.sh`. That script runs `dotnet build` on Archives and on the harness, then `pack_fuzz_harness.py`, then `prepare_fuzz_candidate_guest.py`.
    - The preparer runs `instrument` (types `FileCat.Core.Archives.*`, `.Inspect.CabInspector*`, `.Edit.*`, ...), `instrument-tar` and `instrument-codecs`.
    - The runs were then scheduled by `run_fuzz_candidate.py`.
    - Seeds:
      - Legacy and cab-write folders were copied from the reviewed source-074 seed image. The cab-read folders are the reviewed 913 seed archive (`8cdb53da…`), not the source-074 seed image. (Corrected on 10 December 2026, after the manifest was built: this line first named the source-074 seed image for the cab-read folders as well. See [the input-equivalence review for 1.1.0](../../CAB_FUZZ_INPUT_EQUIVALENCE_1_1_0_20261210.md), section 7. This copy's digest in `index.json` is the digest from before the correction.)
      - Shared, embedded and trust folders were generated by the candidate's own harness (`make-worker-seeds`), and by `make_session_fuzz_seeds.py` for the seven record targets.
  - **win-x64 and osx-arm64 structured lanes:**
    - They ran at T, from the source packet `d4778082…`, through `run_structured_lanes_{unix.sh,windows.ps1}` with the uninstrumented harness.
    - Their seeds are the Linux image's seed archives. The runner's own `make-worker-seeds` step runs before the lanes, and the lanes do not use its output.
- **No lane-script change:**
  - None of these scripts changed: the 12 scripts `pack_fuzz_harness.py` packs, the preparer, the lane runners, the seed makers, the sealer and the verifiers.
  - In `eng/validation/archive-writing/` only `test_manifest_edit_binding.py` changed.
  - No lane script reads anything under `docs/`.
- **Runtime reads by the harness:**
  - CAB fixtures from `tests/FileCat.Core.Tests/TestData/Archives` (found by walking up to `FileCat.slnx`)
  - its own module hashes
  - its inputs and environment variables
  - temporary folders
  - None of these is a changed path.
- **Blobs at the measured commits:** the four fuzz-input files of the diff (the two route files, MacArchiveProcess.cs and CabSignedFixture.cs) have the same blob at e5e4a4f4, 2c65dedc and T. So the images that were measured held the pinned T versions.

## 3. Verdict per path changed since 3cf3 (16 paths, reviewed independently)

| Path (blob P → F) | Fuzz input? | Verdict and reason |
|---|---|---|
| `src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs` (`ed8caddb` → `83d0934f`; T = P) | **Yes** (compiled and instrumented in `FileCat.Core.dll`) | **Equivalent: unreachable.** See 3.1. |
| `tests/FileCat.Core.Tests/CabSignedFixture.cs` (`0bf234b8` → `52c11abb`; T = P) | **Yes** (one of the ten linked helpers) | **Equivalent: changes no target execution and no seed.** See 3.2. |
| `src/FileCat.App/ViewModels/MainViewModel.Operations.cs` (`89b340c5` → `9d073d63`) | No | App only. Nothing in the harness graph references FileCat.App. |
| `tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs` (`2ac72c99` → `be32a4e8`) | No | App.Tests. The harness compiles no App test. |
| `tests/FileCat.Core.Tests/ArchiveWorkerSessionDiagnosticsTests.cs` (`c86667db` → `ba2357a8`) | No | A Core.Tests test class, not one of the ten linked helpers. |
| `tests/FileCat.Core.Tests/MacArchiveProcessTests.cs` (`7318b61f` → `333e1ec2`) | No | As above. |
| `tests/FileCat.Core.Tests/ArchiveDiscoveryWarningTests.cs` (`dca130f1` → `798f7ff2`) | No | As above. |
| `docs/design/cab/TESTS.md` (`c6a751ca` → `96743eab`) | No | Test-plan prose: one row of the release-manifest table changed. The linked helpers only cite it in comments. `test_fuzz_timeout_classes.py` names it in a docstring but does not read it. |
| `docs/validation/cab-archive/ROUTE_BUNDLE_FORMAT.md` (`96f87c8b` → `4dbd5f80`) | No | Validation prose. |
| `eng/ArchiveReleaseManifest/ArchiveReleaseManifest.csproj` (`7e35d6e8` → `393a210a`) | No | The manifest tool's project. It gains a target that records `git status` as the tool's own `AssemblyMetadata`. The harness build never evaluates it. |
| `eng/ArchiveReleaseManifest/CabPrelist.cs`, `Program.cs` | No | The manifest tool, including these rules. |
| `eng/validation/archive-writing/test_manifest_edit_binding.py` | No | A manifest test. It is not packed, run or referenced by any fuzz script. |
| `eng/validation/cab-archive/CabCompositionProbe/Program.cs` | No | The composition probe, its own project. The harness does not reference it. |
| `eng/validation/cab-archive/cab_route_fixture.py`, `test_manifest_cab_prelist.py` | No | Manifest test and fixture. The fixture is imported only by the two manifest tests. |

### 3.1 `MacArchiveProcess.cs`
**What changed (verified):**
- a `kernelCpuLimit` field
- `TotalProcessorTime` reports at least the kernel limit for a worker that exited 152 (`CpuLimitExit` and the new static `ReportedCpu`)
- `Output` is now a new nested `ExitAwaitingOutput` stream, which waits up to 1 s for exit at end of output
- the private constructor takes the limit, and `Start` passes it in

`MacArchiveJobBackend`, in the same file, is unchanged.

**Callers (git grep at F, all `*.cs`, `*.csproj`, `*.props`, `*.targets`):**
- The only constructor is private and is called only by `MacArchiveProcess.Start`.
- `Start` and `BundleProblem` are called only from:
  - `MacArchiveJobBackend.Create`'s local function and lambda
  - tests: `MacArchiveProcessTests`, `ArchiveCreationWorkflowTests.Linux`, `tests/FileCat.WorkerProbe/MacArchiveProbe.cs`
- `MacArchiveJobBackend.Create` is called only from `src/FileCat.App/Services/AppServices.cs:465`.
- `ReportedCpu` and `CpuLimitExit` are used only inside the file and by tests (`ArchiveWorkerSessionDiagnosticsTests`, `MacArchiveProcessTests`).
- Nothing in Core, Archives, Rar15, SharpCompress, the harness or its ten helpers refers to any of them. `UnixArchiveJobBackend` does not refer to the macOS types.

**Harness worker paths:**
- Every fuzz target runs the worker session through an in-process stand-in: `InProcessWorker`, `ScriptedWorker` or `RecordingWorker` (WorkerTargets, WriterTargets, StatefulTargets, StandaloneTargets, ZipTargets, ContainerWriterTargets, CabWriterTarget).
- PublicationTargets uses `UnixArchiveJobBackend.Create(Tar, Assess, Transform, Verify)` with in-process launchers.
- This holds on every lane, including the osx-arm64 structured lanes.

**Reflection and initializers:**
- The harness resolves by name only EditSaveCopyRecord, EditSaveCopyIntent, ArchiveTransactionCollector, EditSessionStore and JobJournal members, Archives.Writing types and Rar types.
- Core, Archives, Rar15 and SharpCompress contain no `GetTypes`, `RunClassConstructor`, `Activator.CreateInstance`, `ModuleInitializer` or `GetAssemblies`.
- The static fields of `MacArchiveProcess` and the new `ExitAwaitingOutput.ExitWait` run only when the type is touched, and nothing on a harness path touches it. The `LibraryImport` declarations are unchanged.
- **Conclusion:** no harness entry point (libFuzzer dispatch, structured mutation, corpus replay, replay commands, seed builders, canary) can construct, JIT-compile or initialize the changed code.

**What the change does to the build:**
- `instrument` rewrites the type's IL without running it. Core gains 2 instrumented types: `ExitAwaitingOutput` and its `ReadAsync` state machine (section 4).
- Methods instrumented after it get shifted SharpFuzz location IDs. This is coverage bookkeeping, not executed behaviour.

### 3.2 `CabSignedFixture.cs`
**Two changes (verified):**
- The `Extra` lambda (256 untrusted ECDSA certificates) now builds each certificate with `request.Create(SubjectName, X509SignatureGenerator.CreateForECDsa(key), …, RandomNumberGenerator.GetBytes(8))` instead of `CreateSelfSigned`, so no private key is attached. Only `RawData` is used, as before.
- The private `Build(...)` reads `Extra.Value` only when `extraCertificates > 0`. Before, `Extra.Value.Take(0)` forced all 256 certificates and then wrote none.

**Harness uses:**
- The harness never uses `Variant`, `ExtraCertificates` or any `BuildWith*` method.
- Every harness and helper use is `.Sign(CabSignedFixture.Build)`. Through `CabTestBuilder.Sign(Func<byte[], byte[]>)` this binds the `Build(byte[])` overload, which calls `Build(cabinet, [])` with `extraCertificates = 0`.
- The callers are seed builders only:
  - `CabReadTargets.Seeds` for `authenticode-signature` and `cab-inspector`
  - `CabWriteTargets.Seeds("cab-strict-catalog")`, through those seeds and `CabFixtures.Signed()`
  - `CabPlanAssessmentTarget.Seeds()`, through `CabFixtures.Signed()`
- No `Exercise` path and no static initializer calls it. `CabFixtures` has no static fields, and `WorkerFixtures.Cabinet` is the unsigned `B1`.
- None of the 27 targets of the two reused receipts reaches `CabSignedFixture` at all.
- `make-worker-seeds` writes those targets' seed folders before the first signed CAB seed is built.

**Effect:**
- The bytes of every signed seed come from identical code at T and F.
- The only behavioural difference is that a computation the T builders discarded is gone. That computation took about two minutes on macOS, in a pre-lane step whose output the lanes do not use.
- The type initializer is unchanged except for the lambda body.

## 4. Empirical check (own worktrees at T and F)
- **Builds:** Archives, with Core, builds at both T and F, and so does the harness. The tip harness compiles the changed fixture.
- **Instrumentation,** exactly as the preparer runs it, on scratch copies:

  | Assembly | T types | F types | Difference |
  |---|---|---|---|
  | Core | 655 | 657 | Added: `MacArchiveProcess/ExitAwaitingOutput` and its `<ReadAsync>` state machine. Renumbered compiler-generated nested types of `MacArchiveProcess` and `ArchiveWriteRoutes`. |
  | Archives | 309 | 309 | none |
  | Codecs | 315 | 315 | none |

  All required-type checks pass.
- **Method bodies (dnlib):** each body was compared as opcodes, operands by full name and constants. The Regex source generator's file-local type names were normalized: they embed a hash of the generated file's path, which differs between any two checkouts.

  | Comparison | Result |
  |---|---|
  | Uninstrumented `FileCat.Core.dll` | Every body outside `MacArchiveProcess`, `ArchiveWriteRoutes` and `ArchiveRouteEvidence` (with their nested types) is identical. |
  | `FileCat.Archives.dll` (4714 bodies), Rar15, `FileCat.SharpCompress.dll` | Identical. Instrumented Archives and SharpCompress are identical too, including their location IDs. |
  | Harness DLL | 1917 of 1919 bodies are identical. The two that differ are CabSignedFixture's `Extra` lambda and its private `Build`. |
  | Instrumented `FileCat.Core.dll` | 2955 bodies in 292 other types differ **only in integer constants**. Since the uninstrumented bodies are identical, these constants are the shifted SharpFuzz location IDs. The earlier review only inferred this; it is now verified. Some of these types run under the reused targets (for example `ArchiveWorkerProtocol` and `ArchiveWritePolicy`). The shift moves libFuzzer coverage-map slots, which would steer a rerun's exploration differently, but it changes no instruction any input executes. |
- **Seeds** (`make-worker-seeds`, twice per commit, 30 target folders):
  - **27 folders are byte-identical in all four runs.** These include every generated folder of the two receipts' targets: worker-frames, stream-faults, repeated-cancel, publication-races, verify-output, create-inputs, update-changes, member-keys, standalone-streams, zip-archives, sevenzip-writer and rar5-writer.
  - 8 signed seeds (authenticode-signature, cab-inspector, cab-strict-catalog) vary within each commit, because each process makes new RSA keys. Their lengths are constant, and their DER tag trees (tags, nesting, OIDs) are identical in all four runs.
  - Where the random serial numbers encode to the same length (T run 2 and both F runs), the full DER trees and every byte outside the PKCS #7 blobs are identical. T run 1 differs from T run 2 in the same way, so this is run-to-run variation.

## 5. Spot-check of the earlier review (paths whose blob is the same at P and F)
I agree with every verdict checked:

1. `src/FileCat.Core/Archives/ArchiveWriteRoutes.cs`: a fuzz build input, unreachable.
   - Re-run at F, the reference search finds only the two route files, `NativeEditStorage.cs` (which nothing in the graph references), App `AppServices`, the manifest tool and tests.
   - The harness's reflection list names neither type.
   - The section 4 body comparison confines the code change to these types.
2. `src/FileCat.Core/Archives/ArchiveRouteEvidence.cs`: the same.
3. `README.md`: no csproj, props or targets refers to it, and neither does the harness or any lane script.
4. `docs/CAPABILITIES.md`: the same.
5. `eng/package-linux.sh`: neither the fuzz image build nor any script in `archive-writing/` invokes it. The image build uses `dotnet build` only.
6. `eng/validation/test_package_linux_publish_modes.py`: a package-builder test, referenced by no fuzz script.
7. `src/FileCat.App/Views/DiskSpaceWindow.cs` and `DiskSpaceWindow.Indexed.cs`: App only.
8. `tests/FileCat.Core.Tests/ArchiveWriteRoutesTests.cs`: not a linked helper.
9. `tests/FileCat.App.Tests/ArchiveProductionCompositionTests.cs`: App.Tests.
10. `tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Navigation.cs` and `.Indexed.cs`: Rendering.Tests.
11. The 23 `.tar.gz` files:
    - They are exactly `StructuredEvidence8c59`.
    - Each holds only `reports/`, `machine.txt`, `build.log` and `done.txt`. There are no seeds or corpora.
    - They were added after T, and no lane reads `docs/`.
12. `docs/validation/cab-archive/runs/AWQ-r2-8c59/edit-check-8c59-{win,ubuntu,mac}.txt` and the 4 `runs/*.md`: retained reports and review copies.
13. `docs/release/1.2.0/*.md` (4 files) and `docs/validation/cab-archive/{CAB_CANDIDATE_2C65_20261204,IMPLEMENTATION_STATUS,ROUTE_DECISION}.md`: prose. `ROUTE_DECISION.md` is read only by the manifest tool.
14. A sample receipt, `runs/AWQ-r2-8c59/linux-x64/fuzz-shared.json`: read only by the manifest tool.
15. The earlier review's claims that the build-system files, the packet scripts, the `TestData` fixtures and all ten helpers but `CabSignedFixture` are unchanged: still true at F.

## 6. Rule and pin check (eng/ArchiveReleaseManifest/CabPrelist.cs at F)
- **Tool used:** my own build at F, loaded by reflection. Its version is `0.1.0-preview+2fa8a9f7…` and its `FileCatSourceState` is `clean`.
- **Per-path predicates** over all 453 paths, for each fuzz case. Each path matched exactly one rule, and 0 paths were refused.

  | Rule | Paths |
  |---|---|
  | `EquivalentInputChange` | 434: runs `.json` 352, `.trx` 36, StructuredEvidence8c59 `.tar.gz` 23, named tool, test and record files 8, validation `.md` 4, runs `.md` 4, release `.md` 4, manifest tool 3 |
  | `EquivalentFuzzInputChange` | 15: `README.md`, `docs/CAPABILITIES.md`, `eng/package-linux.sh`, the publish-modes test, three App sources, two App tests, four Core test classes, two Rendering tests |
  | `EquivalentRouteListingChange` | 2: the two route files |
  | `EquivalentFuzzHelperFixChange` | 2: MacArchiveProcess.cs and CabSignedFixture.cs |
- **Independent transcription:** a separate script transcribes the rules from the source. It agrees with the reflection run on all 906 evaluations.
- **End to end:** I ran `CheckInputEquivalence` against scratch records listing exactly the actual diff.
  - It **accepts** `fuzz-shared` and `fuzz-affected`.
  - It **refuses** `xunit-full`, `native-ten-formats`, `interop-write` and `xunit-scale`. For `xunit-full` and `native-ten-formats` the same 19 paths are refused, including the three Core sources and CabSignedFixture.
- **Pins** (full blobs, all matching `git rev-parse`):

  | File | T blob | F blob |
  |---|---|---|
  | `MacArchiveProcess.cs` | `ed8caddb45230243c7de535cf4aabf9c6005887b` | `83d0934f75fa4440f710976bdb347b5eb5bc710e` |
  | `CabSignedFixture.cs` | `0bf234b8a66094fece7a60b13fe5e087d11a2118` | `52c11abbfbe0e8ab9f179a160ad3675c580a9cbe` |
  | `ArchiveWriteRoutes.cs` | `26947d9876dd32967f87c049fd4b8b01a5bebb7e` | `04ed851fded15464d627abdc7923ce6777baa4f5` |
  | `ArchiveRouteEvidence.cs` | `cb31d6884349f5e6619d5b032967f8a7f0a6b42c` | `a0f7584d8dbb160e7394e32a1154b3d308c0706d` |

  Probes:
  - The helper rule is false for a non-fuzz case.
  - It is false for the intermediate blobs at `a0ad7aa1a` (MacArchiveProcess) and `a684c8d78` (CabSignedFixture).
  - It is false for a route file.
  - The listing rule is false for MacArchiveProcess and for `xunit-full`.
  - Both rules are blob-bound rather than commit-bound: a receipt tested at 3cf3 (which has the same blob as T) is accepted.
- **Negative controls:** all are refused for both fuzz cases:
  - Core sources: `ArchiveWritePolicy.cs`, `UnixArchiveJobBackend.cs`, `MacArchiveIsolation.cs`
  - project and lock files: the Core `.csproj` and Archives `packages.lock.json`
  - harness files: `Program.cs`, `WorkerTargets.cs`, the harness `.csproj` and its lock file
  - helpers and fixtures: `CabFixtures.cs`, `CabTestBuilder.cs` and a `TestData` CAB
  - build-system files: `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `NuGet.Config`
  - pipeline scripts: `pack_fuzz_harness.py`, `prepare_fuzz_candidate_guest.py`, `make_session_fuzz_seeds.py`, `run_structured_lanes_unix.sh`, `run_fuzz_guest.py`, `run_fuzz_candidate_campaign_guest.py`
- **Breadth:**
  - For this diff, the fuzz-case rules accept exactly the 453 paths, and each acceptance is justified (sections 3 and 5).
  - The rules are broader than this diff in the ways listed in section 7. Every path those latent clauses name is either a genuine non-input of the harness or pinned to blobs that do not occur in this pair.

## 7. Notes and latent weaknesses (none blocks this reuse)
1. **Rename blind spot in `CheckInputEquivalence`.**
   - The tool's `git diff --name-only` uses git's default rename detection, so a renamed file is listed only under its new name. I checked this with git 2.54 in a scratch repository.
   - A fuzz input moved to an accepted location (for example as a `.json` under `docs/validation/cab-archive/runs/`) would therefore pass without its source path being checked.
   - This diff has no renames or deletions. Suggested fix: `--no-renames` in both the tool and the records.
2. **General rule accepts fuzz pipeline scripts by path alone.** `EquivalentInputChange` accepts, for every case including the fuzz cases:
   - `seal_fuzz_candidate_guest.py` (packed into the harness packet)
   - `run_corpus_replay_unix.sh`, `run_corpus_replay_windows.ps1`, `collect_fuzz_corpora_guest.py`
   - the verifiers and seed-parity tools
   - retained corpus and seed archives

   This repeats note 5 of the earlier review. None of them changed T→F.
3. **`EquivalentStructuredRunnerSchedulerChange` also applies to the fuzz cases.** It accepts the Windows structured-lane runner between two pinned blobs. It cannot match this pair, because the runner did not change.
4. **Old literals in `EquivalentFuzzInputChange`.** It still lists 13 paths from earlier candidate pairs that are not in this diff:
   - `src/FileCat.App/Program.cs`, `FileListControl*`, `GitStatusReader.cs`
   - seven App tests
   - `CabRecordingBackend.cs` and `ArchiveLocalPathTests.cs`, through `LinkedTabRefreshChange`

   All are genuine non-inputs. Path-only acceptance stays sound while the harness project, which no rule accepts, compiles neither App nor any test class.
5. **Wording.** The rule comment in `CabPrelist.cs` and `ROUTE_BUNDLE_FORMAT.md` say the harness's *read* targets build the signed seeds. The CAB *write* targets' seed builders (`cab-strict-catalog`, `cab-plan-assessment`) do too, through `CabFixtures.Signed()`, with the same `Build(cabinet)`. The conclusion is unaffected.
6. **Self-approval.** The rules that accept this diff arrive in the same diff, through the `eng/ArchiveReleaseManifest/` prefix. This review is the independent check of them.
7. **e5e4 and 2c65.** The campaign ran at e5e4 and 2c65 and was carried to T by its own 7-path record. I did not re-review that step. The four fuzz-input files of this diff have the same blob at e5e4, 2c65 and T.
8. **Uncommitted work after F.** When this review ended, the shared CAB worktree held uncommitted edits, which are not part of F:
   - `MacArchiveProcess.cs`: a new `ExitAwaitingInput` stream, a class-level `ExitWait`, and both nested streams made `internal`
   - `ArchiveLinkedTabRefreshTests.cs`
   - `MacArchiveProcessTests.cs`

   If they are committed, `MacArchiveProcess.cs` gets a new blob, and the pinned exception will refuse both fuzz receipts until the pin is moved. That is the safe direction. The new blob then needs its own review.

   I only read that edit; I did not review it. It does not appear to add a caller outside the class. Making the streams `internal` lets anything that sees Core's internals construct them, so the review of the new blob must recheck the callers.
9. **No byte-identical build.** A byte-identical F build is impossible. The differences are: commit stamps, MVIDs, path-derived file-local type names, the two changed Core types, the harness fixture, and Core's shifted coverage IDs. None changes what any input executes (section 4).

## 8. Verified vs inferred
- **Verified:**
  - path inventory and blob identity
  - the lane, seed and packet scripts
  - the reference, reflection and initializer searches
  - builds at T and F
  - the instrumented type sets
  - method-body equality and the coverage-ID shift
  - seed equality (bytes, or DER structure for the signed seeds)
  - the tool's predicates by reflection and by independent transcription
  - end-to-end acceptance and refusal
  - pins and probes
  - the git rename behaviour
- **Inferred:**
  - That the guest's Linux builds match mine apart from paths. The same sources and lock files, and the comparisons above, support it.
  - That no type initializer of the changed Core type runs. This rests on the absence of any reference plus `beforefieldinit` semantics; I did not trace it at run time.
- **Not done:** I did not inspect the sealed runs' reached-method lists. Only metadata (bytes, SHA-256) of the transports is in the repository, and the receipts' verification records hold method counts, not names.

**Final verdict: EQUIVALENT.** No path in the 453-path diff 8c59 → F changes what the fuzz campaign or its structured lanes executed or seeded for `fuzz-shared` and `fuzz-affected`. The manifest's rules for the two cases accept exactly this diff, with correct pins.

## Addendum: cb0997c0c (`cb0997c0c093ecd4db8a801f1266a7d1db204437`)

**Verdict: EQUIVALENT once the pin is moved.** The `MacArchiveProcess.cs` change flagged in note 8 above is now committed. It is unreachable from every fuzz target, as before, and the two test files it came with are not compiled by the harness. The 8c59 fuzz campaign remains evidence for `cb0997c0c`, for `fuzz-shared` and `fuzz-affected`, once `EquivalentFuzzHelperFixChange` pins the new blob.

As committed at `cb0997c0c`, the tool still pins `83d0934f…`. So it refuses both fuzz receipts at this commit (verified below). That is the safe direction.

### A.1 The diff
- `codex/cab-archive` moved from F = `2fa8a9f7a` to `cb0997c0c` in two commits:
  - `d9ec4a92496fa867a1635e7aa426829739306216` changes `src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs` and `tests/FileCat.Core.Tests/MacArchiveProcessTests.cs`.
  - `cb0997c0c` changes `tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs`.
- `git diff --name-only 2fa8a9f7a cb0997c0c` lists exactly these three paths.
- `git diff --name-only 8c59e7765 cb0997c0c` is the same 453-path list as before: 420 added, 33 modified, with no deletions, renames or mode changes. All three paths were already in it.
- Blobs of `MacArchiveProcess.cs` (`git rev-parse`):

  | Commit | Blob |
  |---|---|
  | 8c59 | `ed8caddb45230243c7de535cf4aabf9c6005887b` |
  | 2fa8a9f7a | `83d0934f75fa4440f710976bdb347b5eb5bc710e` |
  | cb0997c0c | `235f0976f881cc7270afbffed91093bc76942a09` |

  This matches the blob the pin is to be moved to. The committed change is the edit I read in the worktree, unaltered.

### A.2 Claim 1 confirmed: the new code is unreachable from every fuzz target
**What changed:**
- `Input` now returns a new nested `ExitAwaitingInput`, which waits up to `ExitWait` for the worker's exit when a write or flush fails.
- `ExitAwaitingOutput` and `ExitAwaitingInput` are `internal` nested classes.
- `ExitWait` moved from `ExitAwaitingOutput` to a `static readonly` field of `MacArchiveProcess`.
- New private static helpers `AwaitExit` and `AwaitExitAsync`.
- The constructor wraps the worker's standard input.
- `MacArchiveJobBackend` is unchanged.

**No new callers.** I ran a `git grep` at `cb0997c0c` (all `*.cs`, `*.csproj`, `*.props`, `*.targets`) for `ExitAwaitingInput`, `ExitAwaitingOutput`, `AwaitExit`, `AwaitExitAsync`, `ExitWait`, `MacArchiveProcess` and `MacArchiveJobBackend`.
- Inside Core, the nested streams are constructed only by `MacArchiveProcess`'s private constructor. The wait helpers are private and called only by the two streams.
- The only new references outside the file are in `MacArchiveProcessTests`, which constructs both streams and reads `ExitWait`.
- The other matches are the same as at F:
  - App `AppServices`
  - the manifest tool
  - tests: `ArchiveCreationWorkflowTests.Linux`, `ArchiveWorkerSessionDiagnosticsTests`, the WorkerProbe, and a comment in `NativeDescriptorPolicyTests`
  - an unrelated `BrowserExitWait` in `FileCat.Platform.Windows`
- Nothing in Core, Archives, Rar15, SharpCompress, the harness or its ten helpers refers to any of them.
- The harness's sources, project and ten helpers have the same blobs at 2fa8a9f7a and `cb0997c0c`. So every fuzz target still runs the worker session through its in-process stand-ins.

**Visibility.** Making the two streams `internal` exposes them to Core's `InternalsVisibleTo` list, which includes `FileCat.ArchiveFuzzHarness` and `FileCat.Archives`. Neither references them: Archives is unchanged, and the harness DLL built at `cb0997c0c` has all 1919 method bodies identical to the one built at 2fa8a9f7a (A.4).

**Static state:**
- `MacArchiveProcess` has no explicit static constructor, and the harness graph has no `ModuleInitializer`.
- Its type initializer now sets `ExitWait` beside `SampleInterval` and `bundleProblems`. The `ExitAwaitingOutput` initializer is gone.
- With `beforefieldinit`, that initializer runs only when a static field is first used. The only users are `Monitor`, `BundleProblem` and the two wait helpers, and no harness path reaches any of them.
- Even if it ran, it would only store two `TimeSpan` values and an empty dictionary.

**Reflection:** unchanged. The harness resolves only the named types listed in 3.1. Core, Archives, Rar15 and SharpCompress do not enumerate or activate types, and no reflection string in the harness graph names a macOS type.

### A.3 Claim 2 confirmed: the test files are not compiled by the harness
- `tests/FileCat.Core.Tests/MacArchiveProcessTests.cs` adds five Unix-only tests of the two streams and a shell child helper. It is a `FileCat.Core.Tests` test class, not one of the ten linked helpers.
- `tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs` adds an Avalonia UI test. It is App.Tests.
- The harness project (blob unchanged) compiles its own folder plus the ten named helpers.
- The rules accept both paths for the fuzz cases by name: `EquivalentFuzzInputChange`, with `LinkedTabRefreshChange` for the App test.

### A.4 Method-body comparison (own detached worktrees at 2fa8a9f7a and `cb0997c0c`, removed afterwards)
Method: the same dnlib comparer as section 4, with path-derived generated names normalized. Both commits build: Archives with Core, the harness, and at `cb0997c0c` the manifest tool.

| Comparison | Result |
|---|---|
| `FileCat.Core.dll`, uninstrumented, 2fa8a9f7a → `cb0997c0c` | 33241 → 33265 bodies, 33223 identical. **Outside `MacArchiveProcess` and its nested types, 0 differences of any kind.** Inside it, 51 methods are added, removed or changed. |
| `FileCat.Core.dll`, instrumented, 2fa8a9f7a → `cb0997c0c` | Outside `MacArchiveProcess`, 558 bodies in 56 types differ **only in integer constants** (shifted SharpFuzz location IDs), and 0 differ otherwise. |
| `FileCat.Core.dll`, instrumented, **8c59 → `cb0997c0c`** | Outside the three changed types (`MacArchiveProcess`, `ArchiveWriteRoutes`, `ArchiveRouteEvidence`), 2955 bodies in 292 types differ only in location IDs, and 0 differ otherwise. This is the same count as 8c59 → F. |
| Instrumented type sets | Core 657 → 661. All differences are within `MacArchiveProcess`: new `ExitAwaitingInput` and its `WriteAsync`/`FlushAsync` state machines, a new `AwaitExitAsync` state machine, and renumbered `DrainError`, `Finish` and `ReadAsync` state machines. Archives 309 = 309, codecs 315 = 315. |
| Instrumented Archives (4714 bodies) and SharpCompress (4679), Rar15 (34), harness DLL (1919) | All bodies identical, 2fa8a9f7a → `cb0997c0c`. |

Inside `MacArchiveProcess`, the 51 differences break down as follows:
- **New code:** `ExitAwaitingInput` and its members, `AwaitExit`, `AwaitExitAsync`.
- **Changed bodies:** the constructor, `get_Input`, `.cctor`, `ExitAwaitingOutput.Ended`/`ReadAsync`.
- **Removed:** the old `ExitAwaitingOutput..cctor`.
- **Renumbered compiler-generated lambdas and state machines:** these make `Start`, `BundleProblem`, `Finish` and `DrainError` count as "changed" only because the names of their generated helpers moved.

### A.5 Seeds
I ran `make-worker-seeds` twice at each commit: eight runs across 8c59, F (twice) and `cb0997c0c`.
- **27 of the 30 target folders are byte-identical in all eight runs.** These include every generated folder of the two receipts' targets.
- The eight signed seeds keep constant lengths. Their DER tag trees are identical in all eight runs, and their full DER trees and outside bytes are identical within each length group. For every file, one group holds both 8c59 and `cb0997c0c` runs.

### A.6 The tool at `cb0997c0c` and the pin
I loaded the tool built at `cb0997c0c` (`0.1.0-preview+cb0997c0…`, `FileCatSourceState` clean) by reflection:
- For both fuzz cases it accepts 452 of the 453 paths (434, 15, 2 and 1 by the same rules as before) and **refuses `MacArchiveProcess.cs`**. That is because `EquivalentFuzzHelperFixChange` still pins (`ed8caddb…`, `83d0934f…`) and the pair is now (`ed8caddb…`, `235f0976…`).
- `CheckInputEquivalence` refuses both fuzz cases and the four controls.
- With the pin moved to (`ed8caddb45230243c7de535cf4aabf9c6005887b`, `235f0976f881cc7270afbffed91093bc76942a09`), the helper-fix rule matches that pair, and the other 452 paths already pass.
- A commit that only moves the pin and fixes the wording (`CabPrelist.cs`, `ROUTE_BUNDLE_FORMAT.md`) adds no path to the 453 and no fuzz input. `EquivalentInputChange` accepts both files, through the `eng/ArchiveReleaseManifest/` prefix and the `.md` rule. Any other later change needs a fresh check.

**Addendum verdict: EQUIVALENT** for `cb0997c0c`, given the pin move. Claims 1 and 2 are confirmed. Outside `MacArchiveProcess`, Core's code is identical to 2fa8a9f7a, and identical to 8c59 apart from the three changed types. The only remaining differences are SharpFuzz coverage location IDs. Note 8 above is resolved by this addendum.

## Addendum: 43050b680 (`43050b6801a74f76d605d84dd0a3d2f900eb6f14`)

**Verdict: EQUIVALENT.** At `43050b680` the tool's rules accept all 459 paths for both `fuzz-shared` and `fuzz-affected`. All three claims are confirmed:
1. The six App test files are compiled only by `FileCat.App.Tests`, and they change no other file.
2. Nothing changed since `cb0997c0c` is a fuzz input.
3. The predicate check passes for all 459 paths.

### B.1 The diff
- **Commits since `cb0997c0c`:** there are seven, two more than listed in the request.
  - The two extra commits are `7ffbc65b95e7e32eec22a53e6f63b999ac5195f5` and `5a82a02c8778a3390a916ec81f430233169eb3db`. Like `f011b76be` and `5ad0862cf`, they touch only the manifest tool (`CabPrelist.cs`, and a comment in its `.csproj`), its fixture and tests, `TESTS.md` and `ROUTE_BUNDLE_FORMAT.md`.
  - The other five are `a11a40d05` (the pin), `0a8057305` (the six App tests) and `43050b680` (four of them added to the rule), plus `f011b76be` and `5ad0862cf`.
- **`cb0997c0c` → `43050b680`:** 12 paths, all modified:
  - the six App tests
  - `eng/ArchiveReleaseManifest/CabPrelist.cs`
  - `eng/ArchiveReleaseManifest/ArchiveReleaseManifest.csproj`
  - `eng/validation/cab-archive/cab_route_fixture.py`
  - `eng/validation/cab-archive/test_manifest_cab_prelist.py`
  - `docs/design/cab/TESTS.md`
  - `docs/validation/cab-archive/ROUTE_BUNDLE_FORMAT.md`
- **8c59 → `43050b680`:** 459 paths (420 added, 39 modified).
  - The list is the same with and without rename detection, and there are no deletions or mode changes.
  - It is exactly the earlier 453 plus the six App tests. Nothing left the list.

### B.2 Claim 1 confirmed: the six App tests are not compiled by the harness
- All six files live in `tests/FileCat.App.Tests/`, which only `FileCat.App.Tests` compiles, by its default glob:
  - `ArchiveCreationWorkflowTests.cs` and `.Linux.cs`
  - `ArchiveZipWorkerNativeUiTests.cs`
  - `ArchiveStandaloneUiTests.cs`
  - `ArchiveEditNativeUiTests.cs`
  - `ArchiveMemberNativeUiTests.cs`
- No `.csproj`, `.props` or `.targets` names or links any of them, or any other file from that folder.
- No fuzz lane script names them or App.Tests.
- The harness project (blob unchanged) compiles its own folder and the ten `FileCat.Core.Tests` helpers, all unchanged.
- **Commit `0a8057305` changes only these six files.** It replaces the fixed 60/90/120 s settle waits, and the 20 s waits for a real worker's job in `ArchiveCreationWorkflowTests` (other waits there keep 20 s), with `ArchiveCreationWorkflowTests.WorkerJobWait = ArchiveWorkerSession.StartupAllowance + 1 minute`. That reads an existing Core constant (2 minutes); `ArchiveWorkerSession.cs` is unchanged since 8c59.

### B.3 Claim 2 confirmed: nothing else since `cb0997c0c` is a fuzz input
- `git diff --name-only --no-renames cb0997c0c 43050b680` is empty for:
  - `src/`, `tests/FileCat.Core.Tests/` (helpers and `TestData`), `eng/validation/archive-writing/` (harness and lane scripts)
  - every build-system file and `FileCat.slnx`
- So every fuzz build input at `43050b680` is blob-identical to `cb0997c0c`. The cb0997c0c addendum's builds, body comparisons and seed runs therefore apply unchanged.
- The other six paths are non-inputs, as established in section 3:
  - the manifest tool; its `.csproj` change only rewords the comment on its source-state target
  - its fixture and tests
  - the test plan and the bundle doc

### B.4 Claim 3 confirmed: all 459 paths pass for both fuzz cases
**Tool:** built at `43050b680` in my own detached worktree (removed afterwards): version `0.1.0-preview+43050b68…`, `FileCatSourceState` clean. I listed paths with `--no-renames`, as the tool now does.

**Per-path predicates, for each fuzz case:**

| Rule | Paths |
|---|---|
| `EquivalentInputChange` | 434 |
| `EquivalentFuzzInputChange` | 21: the 15 before plus the six App tests |
| `EquivalentRouteListingChange` | 2 |
| `EquivalentFuzzHelperFixChange` | 2 |

- **0 refused**, and each path matches exactly one rule.
- The independent transcription, updated for the moved pin and the four new literals, agrees on all 918 evaluations.

**End to end:**
- `CheckInputEquivalence` **accepts** `fuzz-shared` and `fuzz-affected`.
- It refuses `xunit-full`, `native-ten-formats`, `interop-write` and `xunit-scale`. For `xunit-full` and `native-ten-formats` it refuses the same 25 paths, including the three Core sources, `CabSignedFixture.cs` and the six App tests.

**Pins:**
- `MacArchiveProcess.cs` is now pinned at (`ed8caddb…`, `235f0976f881cc7270afbffed91093bc76942a09`).
  - It is accepted at `cb0997c0c` and `43050b680`.
  - It is refused for 2fa8a9f7a's old blob, the intermediate blob at `a0ad7aa1a`, and the non-fuzz cases.
- The `CabSignedFixture.cs` and route-list pins are unchanged and match.

**Negative controls:** all 22 real fuzz inputs are still refused for both cases.

### B.5 Rule changes since `cb0997c0c`
I diffed the whole equivalence region of `CabPrelist.cs` (from `CheckInputEquivalence` to `ExpectedCases`). Exactly four things changed:
1. **`--no-renames`:** `CheckInputEquivalence` now uses `git diff --name-only --no-renames`. This resolves note 7.1: a renamed input is now listed under its old path too.
2. **The pin move.**
3. **Rule comment wording:** it now names the read and write targets' seed builders. This resolves note 7.5; `ROUTE_BUNDLE_FORMAT.md` was fixed to match.
4. **Four App-test literals** added to `EquivalentFuzzInputChange`, all genuine non-inputs.

Nothing else in the rules changed, and neither did the receipt-reuse caller (`NamesCandidate`, `CheckBundleReceipts`). Notes 7.2–7.4 (latent breadth) still stand. They are not used by this diff.

**Addendum verdict: EQUIVALENT** for `43050b680`. The 8c59 fuzz campaign remains evidence for `fuzz-shared` and `fuzz-affected` at this commit.

## Addendum: c2a6153e2 (`c2a6153e22f80c2ce40665936fbe5c072673593b`)

**Verdict: EQUIVALENT.** The 8c59 fuzz campaign is still evidence for `c2a6153e2`, for `fuzz-shared` and `fuzz-affected`. There is one commit since `43050b680`. It changes two files: the CAB case inventory and the CAB test plan. Nothing in the fuzz build or campaign reads either file. The tool's rules did not change, and they accept all 460 paths for both fuzz cases:
1. One path is new to the list: `eng/validation/cab-archive/test-cases.json`. `docs/design/cab/TESTS.md` was already in it.
2. Neither file is read by:
   - the harness build or its build-system inputs
   - the harness packet or the lane scripts
   - the seed builders or the corpora

   Every fuzz build input at `c2a6153e2` has the same blob as at `cb0997c0c`. So the builds, method-body comparisons and seed runs of A.4 and A.5 still apply.
3. Both paths pass `EquivalentInputChange`, through exact-path clauses that are older than 8c59. A transcription of the rules and the compiled rules agree: 0 of the 460 paths are refused.

### C.1 The diff
- **Commits since `43050b680`:** one, `c2a6153e22f80c2ce40665936fbe5c072673593b`. Its parent is `43050b680`.
- **`43050b680` → `c2a6153e2`:** 2 paths, both modified, and both 100644 before and after:

  | Path | 8c59 blob | `43050b680` blob | `c2a6153e2` blob |
  |---|---|---|---|
  | `docs/design/cab/TESTS.md` | `c6a751ca` | `bdb60b7a` | `514447f2` |
  | `eng/validation/cab-archive/test-cases.json` | `3e605741` | `3e605741` | `1826683d` |

  The list is the same with `--no-renames`, with git's default rename detection and with `-M -C`.
- **8c59 → `c2a6153e2`:** 460 paths: 420 added and 40 modified.
  - There are no deletions, renames, copies or type changes. With `--no-renames`, with the default and with `-M -C`, `--name-status` gives only A and M.
  - Rename detection cannot hide a path here, because the pair has no deletion. Copy detection never removes a path from `--name-only`. `--find-copies-harder` hit git's rename limit, and I did not raise it.
  - **Modes:** the 420 added files are 100644. Of the modified files, 39 stay 100644 and 1 stays 100755 (`eng/package-linux.sh`). There are no mode changes, symlinks or submodules.
  - The list is exactly the 459 paths of B.1 plus `test-cases.json`. That file has the same blob from 8c59 to `43050b680` and first changes in `c2a6153e2`. Nothing left the list.
  - The other 458 paths have the same blob at `43050b680` and `c2a6153e2`, so their verdicts in sections 3 and 5 and in addenda A and B stand.

### C.2 What changed in the two files (verified)
**`test-cases.json`** (parsed at both commits):
- The schema (`filecat-cab-test-cases/1`), the `selections` and the `lanes` are unchanged.
- The case count goes from 1262 to 1278.
- One row is removed: the linked-tab test under its old name, `Tabs_shown_through_a_link_are_compared_on_their_device_queue_and_then_refreshed`.
- 17 rows are added:
  - 8 rows of `FileCat.App.Tests.ArchiveLinkedTabRefreshTests` (package WP-W8, lane WP-W8): the renamed test and seven more.
  - 9 rows of `FileCat.Core.Tests.ArchiveWorkerSessionDiagnosticsTests` (package WP-W10, lane WP-W10-suites): the two macOS CPU-limit theories, with 2 and 7 rows.
- No other row changed, and the remaining rows keep their order.
- No row names a fuzz lane or a fuzz target. Ten older rows mention fuzzing, all unchanged. They are xUnit tests of Core.Tests:
  - `ArchiveFuzzTests`
  - `InspectorFuzzTests`
  - the friend-assembly row of `CabWorkerPlacementTests`

**`TESTS.md`:**
- In §2.27 (WP-W8), the linked-tab row becomes eight rows.
- In §2.29 (WP-W10), the `ArchiveWorkerSessionDiagnosticsTests` row is extended.
- Both describe the same tests as the inventory rows. §6 (Fuzzing) is unchanged.

### C.3 Readers of the two paths (whole repository at `c2a6153e2`)
**Method:** I ran `git grep` at `c2a6153e2` over every tracked file for:
- the names (`test-cases`, `cases.json`, `TESTS.md`) and the inventory's schema string
- code that builds paths into `docs/design/cab/`, or that reads `eng/validation/cab-archive/` by directory or glob
- items in every `.csproj`, `.props`, `.targets` and `.slnx`, and every workflow

**Readers of `eng/validation/cab-archive/test-cases.json`:**

| Reader | What it is |
|---|---|
| `eng/ArchiveReleaseManifest/CabPrelist.cs` | The manifest tool. `Context` reads the file and requires its text to equal the candidate's blob. `CheckXunit` binds each xUnit receipt to the file's SHA-256 and checks that receipt's cases against it. `EquivalentInputChange` names it. The fuzz branch of `CheckReceipt` never uses the inventory. |
| `eng/validation/cab-archive/check-test-run.py` | Writes and checks xUnit TRX receipts. The file is its default inventory. |
| `eng/validation/cab-archive/check-ci-partition.py` | Checks a CI Core test partition's TRX against the inventory. It loads `check-test-run.py`. |
| `.github/workflows/ci.yml` | Two steps run `check-ci-partition.py` on the Core TRX: one in job `portable-core` (macOS only) and one in `macos-archive-core`. No workflow builds or runs the fuzz harness. |
| `cab_route_fixture.py`, `test_manifest_cab_prelist.py` | The manifest tool's fixture and tests. Variant commits of the tool take the file from the working tree, and the tests build tested commits that differ in it. Only the two manifest tests (this one and `test_manifest_edit_binding.py`) import the fixture. |
| `test_check_ci_partition.py`, `test_check_test_run.py` | Tests of the two checkers. They build synthetic inventories and share only the schema string with the file. |
| `.gitattributes` | Sets `text eol=lf` for this file. It is an attribute, not a reader. |
| Records under `docs/validation/` | Review prose, and earlier mixed-campaign verification records that list the path among changed paths. This is data, and nothing in the fuzz lanes reads it. |

**Readers of `docs/design/cab/TESTS.md`:**
- `CabPrelist.cs` names it in `EquivalentInputChange`.
- `test_manifest_cab_prelist.py` (`TEST_PLAN`) takes its blob at a fixed earlier commit to build tested commits. It never reads the candidate's text.
- Everything else only cites it in comments, docstrings or messages:
  - 42 test sources (37 in Core.Tests, 5 in App.Tests). Three of them are linked helpers of the harness: `CabFixtureInputs.cs`, `CabFixtures.cs` and `LzxTestStream.cs`, all unchanged since 8c59.
  - `test_fuzz_timeout_classes.py`, in its docstring. The test itself loads `run_fuzz_guest.py`.
  - `CabInterop/Program.cs`, in a usage message.
  - `FileCat.App.Tests.csproj`, in an XML comment.
- In `docs/design/cab/`, code reads only `UI_TEXT.md`, which is unchanged since 8c59. Its readers are the tests' text oracle `tests/CabUiText.cs`, two test classes, a sandbox script and the manifest test. The harness compiles none of them; its one mention of `UI_TEXT.md`, in `CabSignatureTargets.cs`, is a comment.

### C.4 Nothing the fuzz build or campaign reads changed
**Tree identity, `43050b680` → `c2a6153e2`.** These have the same object IDs at both commits:
- `src/`, `tests/`, `eng/validation/archive-writing/`, `eng/ArchiveReleaseManifest/` and `.github/`
- `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `NuGet.Config`, `global.json`, `.editorconfig`, `.gitattributes` and `FileCat.slnx`

Only `eng/validation/cab-archive/` and `docs/design/cab/` differ.

**Since `cb0997c0c`:** `git diff --no-renames cb0997c0c c2a6153e2` lists nothing under `src/`, `tests/FileCat.Core.Tests/` or `eng/validation/archive-writing/`, and no build-system file. Its 13 paths are the 12 of B.1 plus `test-cases.json`. So the A.4 builds and body comparisons and the A.5 seed runs apply to `c2a6153e2` unchanged.

**MSBuild:**
- The harness project (blob `89570c51`, unchanged) compiles its own folder through the default globs, which cover only the project's folder. It also compiles the ten named helpers.
- No `.csproj`, `.props`, `.targets` or `.slnx` names either file or any path under `docs/` or `eng/validation/cab-archive/`. The only match is the XML comment above.
- No project sits in a folder above either file, and the only `Directory.Build.*` files are at the root.
- So no build compiles, embeds or copies either file.

**The harness at run time** reads:
- `tests/FileCat.Core.Tests/TestData/Archives`, found through `FileCat.slnx`
- its own modules, its inputs, environment variables and temporary folders

The only `docs/` strings in its sources are member names inside a synthetic seed.

**Packet and lane scripts:**
- `pack_fuzz_harness.py` packs the harness build outputs, the harness's own source files and twelve named scripts.
- Under `eng/validation/archive-writing/`, nothing changed after `43050b680`. Since 8c59, only the manifest test `test_manifest_edit_binding.py` changed.
- No script there names either file. The one other `cases.json` there is a fixture file that `make-windows-resource-policy-fixtures.ps1` writes and reads in its own fixture folder.
- The only scripts that read the whole tree are packers: `make_source_packet.sh` and the root `Zip-GitFiles.ps1`. They archive every tracked file without interpreting it.

**The campaign's own classifier.** `fuzz_build_input` in `verify_fuzz_candidate_transport.py` counts as build inputs the root build files, the product folders, the harness folder and the ten linked helpers. On both path lists it finds the same four build inputs at `43050b680` and `c2a6153e2`: the three Core sources and `CabSignedFixture.cs`. Neither changed file is one of them.

### C.5 The rules at `c2a6153e2`
**The rules are unchanged.**
- `CabPrelist.cs` is blob `614fec46a9f2b40a81db46a8022c23a11b03629d` at both commits.
- The whole `eng/ArchiveReleaseManifest/` tree is `470702234aafe67cdc8c5389af2f5617f71bcfac` at both.
- So `CheckInputEquivalence`, all eight predicates, `NamesCandidate`, `CheckBundleReceipts`, `CheckReceipt` and `ExpectedCases` are as B.5 describes.

**The rule for each new path.** Both paths pass `EquivalentInputChange`, through clauses that hold for every case:
- `path == "eng/validation/cab-archive/test-cases.json"`. Its comment says the receipt checkers and this tool read the inventory, and no build or test does. That matches C.3.
- `path == "docs/design/cab/TESTS.md"`.
- Both clauses date from 2 December 2026. They are present at 8c59, 3cf3, F (2fa8a9f7a) and `43050b680`, so this diff approves nothing new.
- No other rule matches either path. `EquivalentFuzzInputChange` is false for both.

**The inventory does not reach the fuzz receipts.**
- The fuzz branch of `CheckReceipt` checks only families, targets, CPU floors, reach counters and sources.
- None of the six fuzz receipts in `AWQ-r2-8c59` mentions the inventory or the test plan.

### C.6 Evaluating the rules over all 460 paths
I used two evaluations. Neither needed a build.

**1. A Python transcription** of `CheckInputEquivalence`'s disjunction and the eight predicates.
- It takes the path list from git, as the tool does.
- It runs the pinned-blob checks through `git rev-parse <commit>:<path>`, only where the C# short-circuit reaches them.
- **Literal check:** I compared the string literals of the C# region (from `CheckInputEquivalence` to `ExpectedCases`) with those of the transcription.
  - Every path, prefix, suffix, case ID and git argument appears in both, and so do all 12 pinned blob IDs.
  - The C#-only literals are record field names, messages and the `.`/`..` checks.
- On 8c59 → `43050b680` it reproduces B.4: 434, 21, 2 and 2 paths per rule, 0 refused, and 25 refused for `xunit-full`.

**2. The compiled rules.** I loaded them by reflection from a copy of a tool build that already existed in the shared CAB worktree. I did not build it.
- The build's portable PDB records SHA-256 checksums of the compiled `CabPrelist.cs` (`9863bea5…`) and `Program.cs` (`388006f6…`). These are the SHA-256 values of `c2a6153e2`'s two blobs as checked out, with CRLF line endings (their attribute is `eol=crlf`).
- The DLL's CodeView ID matches the PDB's.
- The build names itself `0.1.0-preview+0a8057305…`, with `FileCatSourceState` `dirty`. Its file times fall between the commit times of `0a8057305` and `43050b680`, so it was compiled from the working tree before `43050b680` was committed. The checksums show that the tool's sources already held the committed text.
- The tool's `.csproj` is blob `3a416aa2` at `0a8057305`, `43050b680` and `c2a6153e2`.
- I called the predicate methods directly, applying the lambda's case gating as written in the source. I also called `CheckInputEquivalence` itself.

**Result:** the two evaluations agree on all 4600 evaluations (460 paths × 10 cases). For each fuzz case:

| Rule | Paths |
|---|---|
| `EquivalentInputChange` | 435: the 434 before plus `test-cases.json` (runs `.json` 352, `.trx` 36, StructuredEvidence8c59 `.tar.gz` 23, named tool, test and record files 9, validation `.md` 4, runs `.md` 4, release `.md` 4, manifest tool 3) |
| `EquivalentFuzzInputChange` | 21 |
| `EquivalentRouteListingChange` | 2 |
| `EquivalentFuzzHelperFixChange` | 2 |

**0 paths are refused**, and each path matches exactly one rule.

**End to end:** I ran the compiled `CheckInputEquivalence` against scratch records that list exactly the diff. Git only read the worktree's object store.
- It **accepts** `fuzz-shared` and `fuzz-affected`.
- It refuses all eight control cases:
  - `xunit-full`, `native-ten-formats`, `xunit-scale`, `xunit-budgets`, `native-jobs` and `qualification-composition`, each over the same 25 paths as in B.4
  - `interop-write` and `interop-cross`, over 21 paths each
- It refuses a `fuzz-shared` record for `c2a6153e2` that lists the 459 paths of 8c59 → `43050b680`.

**Pins:** I read each blob with `git rev-parse` at 8c59 and `c2a6153e2`. None changed since `43050b680`, and all four pairs equal the pinned pairs.

| File | 8c59 blob | `c2a6153e2` blob |
|---|---|---|
| `MacArchiveProcess.cs` | `ed8caddb…` | `235f0976…` |
| `CabSignedFixture.cs` | `0bf234b8…` | `52c11abb…` |
| `ArchiveWriteRoutes.cs` | `26947d98…` | `04ed851f…` |
| `ArchiveRouteEvidence.cs` | `cb31d688…` | `a0f7584d…` |

- `ZipTargets.cs` and `run_structured_lanes_windows.ps1` have the same blob at 8c59 and `c2a6153e2`, so their pinned rules cannot match.
- **Probes:**
  - The helper rule is false for `xunit-full`, and false for the old blob at 2fa8a9f7a.
  - The route rule is false for `MacArchiveProcess.cs` and for `xunit-full`.

**Negative controls:** I tried 35 real fuzz inputs under both fuzz cases. None was accepted:
- harness files: the `.csproj`, the lock file, `toolchain.json`, `Program.cs`, `WorkerTargets.cs` and `ZipTargets.cs`
- the nine linked helpers other than `CabSignedFixture.cs`, and a `TestData` file
- product files: `ArchiveWritePolicy.cs`, `UnixArchiveJobBackend.cs`, the Core `.csproj` and the Archives lock file
- the seven root build files
- eight lane scripts, including `run_structured_lanes_windows.ps1` and `replay_wrapper_guest.py`

### C.7 Notes for a reader of the record
1. **New records are needed.**
   - Each of the three r2 bundles can reuse its two 8c59 fuzz receipts only with new input-equivalence records. Each record must name `c2a6153e22f80c2ce40665936fbe5c072673593b` and list exactly these 460 paths, in git's order.
   - Records made for `43050b680` do not carry over, because the tool compares the candidate and the path list exactly. I verified the path-list refusal by running the stale list, and the candidate check by reading the code.
   - This is the safe direction.
2. **The inventory change concerns the xUnit receipts, not the fuzz receipts.**
   - `CheckXunit` binds every xUnit receipt to the candidate inventory's SHA-256.
   - `xunit-full` must name the candidate anyway (`NamesCandidate`).
   - Fuzz receipts never read the inventory.
3. **Path-only acceptance.**
   - Both files are accepted by name for every case. That is sound only while nothing that builds, packs or runs the fuzz lanes reads them. C.3 and C.4 verify this for this commit.
   - If a fuzz script ever reads the inventory, for example to choose targets, this clause would let inventory edits through unchecked. This is the same kind of weakness as note 7.4.
4. **Earlier notes.** Notes 7.2 to 7.4 still stand, and this diff does not depend on them. I did not re-review note 7.7, the carry of the campaign from e5e4 and 2c65 to 8c59.

### C.8 Verified vs inferred
**Verified:**
- the commit and path lists, including renames, deletions and modes
- blob and tree identities
- the structure of the inventory and test-plan changes
- the reader search across code, scripts, project files and workflows
- the harness project, the build-system files and the packet contents
- that no lane script changed or names either file
- the result of the campaign's own classifier
- that the rules are unchanged
- the predicate counts, both by transcription and by the compiled rules
- end-to-end acceptance and refusal
- the pins, probes and negative controls

**Inferred:**
- That builds at `c2a6153e2` equal those at `cb0997c0c` apart from commit stamps. Every input is blob-identical, but I built nothing.
- That the existing tool build carries the rule code of `c2a6153e2`. This rests on three facts:
  - the PDB checksums of its two sources
  - the unchanged `.csproj`
  - the generated sources hold no rule code

**Not done:**
- I ran no build, no test and no fuzz rerun.
- I did not run the manifest's Python tests, because they build the tool.
- I did not check the new inventory rows against the test sources or the suite results. That is outside the fuzz question.

**Addendum verdict: EQUIVALENT** for `c2a6153e2`. The 8c59 fuzz campaign remains evidence for `fuzz-shared` and `fuzz-affected` at this commit.

## Addendum: 3480f11ba (`3480f11bacc2f75a3e159f0689f5f110cfc23c8c`)

**Verdict: EQUIVALENT.** The 8c59 fuzz campaign is still evidence for `3480f11ba`, for `fuzz-shared` and `fuzz-affected`. There is one commit since `c2a6153e2`. It changes five files: two `FileCat.Core.Tests` test classes, the manifest tool's rules, the manifest tool's Python test and the bundle-format prose. Nothing in the fuzz build or campaign compiles, links or reads any of them:
1. One path is new to the list: `tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs`. The other four were already in it and changed again.
2. Both test classes are compiled only by `FileCat.Core.Tests`. The harness compiles its own folder and the ten named helpers, all unchanged since `c2a6153e2`. I built the harness and the product assemblies at 8c59, `c2a6153e2` and `3480f11ba` in my own worktrees:
   - From `c2a6153e2` to `3480f11ba`, every method body is identical in all five assemblies, before and after instrumentation.
   - From 8c59 to `3480f11ba`, the differences lie only where section 4 and A.4 put them, with the same counts.
   - Seeds are unchanged.
3. The only rule change is one exact-path literal in `EquivalentFuzzInputChange`, and only the two fuzz cases consult it. My transcription of the rules and my own build of the tool agree on every evaluation:
   - All 461 paths pass for both fuzz cases.
   - Every other case refuses the new test class.

### D.1 The diff
- **Commits since `c2a6153e2`:** one, `3480f11bacc2f75a3e159f0689f5f110cfc23c8c`. Its parent is `c2a6153e22f80c2ce40665936fbe5c072673593b`. Both 8c59 and `c2a6153e2` are ancestors of it.
- **`c2a6153e2` → `3480f11ba`:** 5 paths, all modified, all 100644 before and after:

  | Path | 8c59 blob | `c2a6153e2` blob | `3480f11ba` blob |
  |---|---|---|---|
  | `docs/validation/cab-archive/ROUTE_BUNDLE_FORMAT.md` | `282a58b6` | `a95d9ad8` | `9931675d` |
  | `eng/ArchiveReleaseManifest/CabPrelist.cs` | `d318542c` | `614fec46` | `c1d4c4c1` |
  | `eng/validation/cab-archive/test_manifest_cab_prelist.py` | `648b3bf3` | `96c1b93a` | `a6a7a627` |
  | `tests/FileCat.Core.Tests/ArchiveDiscoveryWarningTests.cs` | `dca130f1` | `798f7ff2` | `1e2fb2b9` |
  | `tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs` | `0cd12cef` | `0cd12cef` | `4bfda407` |

  The list is the same with `--no-renames`, with git's default rename detection and with `-M -C`.
- **8c59 → `3480f11ba`:** 461 paths: 420 added and 41 modified.
  - There are no deletions, renames, copies or type changes. With `--no-renames`, with the default and with `-M -C`, `--name-status` gives only A and M. Rename detection cannot hide a path, because the pair has no deletion.
  - **Modes:** the 420 added files are 100644. Of the modified files, 40 stay 100644 and 1 stays 100755 (`eng/package-linux.sh`). There are no mode changes, symlinks, submodules or non-ASCII names.
- **Against the 460 paths of addendum C:**
  - **New:** exactly one path, `tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs`. Its blob is `0cd12cef` at e5e4a4f4, 2c65dedc, 8c59 and `c2a6153e2`. It first changes in `3480f11ba`.
  - **Already listed, content changed again:** `ROUTE_BUNDLE_FORMAT.md`, `CabPrelist.cs`, `test_manifest_cab_prelist.py` and `ArchiveDiscoveryWarningTests.cs`.
  - Nothing left the list.
  - The other 456 paths have the same blob at `c2a6153e2` and `3480f11ba`, so their verdicts in sections 3 and 5 and in addenda A to C stand.

### D.2 What changed in the five files (verified from the diffs)
- **`ArchiveMultipartRarTests.cs`:**
  - `In_place_secondary_volume_rewrite_does_not_reuse_the_old_catalog` now calls `Thread.Sleep(40)` before it rewrites the volume. The new comment says this puts the change in a later tick of a coarse change-time clock.
  - `Replaced_secondary_volume_does_not_reuse_the_old_catalog` now calls `Thread.Sleep(40)` before `File.Copy`.
  - Nothing else changed. The file declares one public sealed class, `FileCat.Core.Tests.ArchiveMultipartRarTests`.
- **`ArchiveDiscoveryWarningTests.cs`:** the private nested `RewriteOnWarningSink.ReportIssue` calls `Thread.Sleep(40)` before it takes `BeforeToken` and rewrites the archive. It gains a comment, and nothing else changed.
- **`CabPrelist.cs`:** one hunk, three added lines in `EquivalentFuzzInputChange`, just before `LinkedTabRefreshChange(path)`:
  - a two-line comment
  - the clause `path == "tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs" ||`
- **`test_manifest_cab_prelist.py`:**
  - a `TICK_FIX_PATHS` list
  - the test setup now records that path's 8c59 blob
  - the fuzz-acceptance test includes the path in its tested commit
  - a new test, `test_refuses_other_conditions_across_the_change_time_tests`, expects an `xunit-budgets` receipt across the change to be refused
- **`ROUTE_BUNDLE_FORMAT.md`:** one sentence now names `ArchiveMultipartRarTests` among the classes the harness does not compile.

### D.3 Readers of the five paths (whole repository at `3480f11ba`)
**Method:**
- I ran `git grep` at `3480f11ba` over every tracked file for:
  - the five file names and the two class names
  - code that builds paths into `docs/validation/cab-archive/` or reads it by directory or glob
  - unittest discovery and importers of the manifest test modules
- I searched every `.csproj`, `.props`, `.targets` and `.slnx` file for items that name `FileCat.Core.Tests` files, for wildcard items and for the five names. I searched every workflow for the names and for builds of the harness or the tool.
- I ran an MSBuild evaluation (`dotnet msbuild -getItem:Compile`, Release) of every project that links `FileCat.Core.Tests` files, and of the product projects.

| Path | Readers | What each reader is |
|---|---|---|
| `ArchiveMultipartRarTests.cs` | `FileCat.Core.Tests.csproj` | Compiles it by the default glob. It is among the evaluation's 856 Compile items. |
| | `CabPrelist.cs` | The new clause. |
| | `test_manifest_cab_prelist.py` | `TICK_FIX_PATHS`. It reads the path's blob at 8c59 to build tested commits. |
| | `test-cases.json` | The `wp-r4-core` selection, an xUnit filter (`FullyQualifiedName~ArchiveMultipartRarTests`) for lane WP-R4. No case row names the class. |
| | 74 files under `docs/` | Prose: `TESTS.md`, `ROUTE_BUNDLE_FORMAT.md`, a 1.0.0 evidence page and two security evidence pages. Data: 69 path-and-SHA-256 source manifests under `docs/validation/disk-space/`, which no code outside `docs/` reads. |
| `ArchiveDiscoveryWarningTests.cs` | `FileCat.Core.Tests.csproj` | The default glob. |
| | `CabPrelist.cs` | The clause for the review fixes' test classes, added after 3cf3. |
| | `test_manifest_cab_prelist.py` | `REVIEW_FIX_PATHS`. |
| | `test-cases.json` | The same `wp-r4-core` selection, with no case rows. |
| | 71 files under `docs/` | The same kinds as for the RAR class. |
| `CabPrelist.cs` | `ArchiveReleaseManifest.csproj` | Compiles it, with its 2 Compile items: `CabPrelist.cs` and `Program.cs`. The tool references Core. Core's `InternalsVisibleTo` names the tool, which only lets the tool see Core. |
| | `cab_route_fixture.py` | Builds the tool for the manifest tests. |
| | Others | Nothing else references the tool project, and no workflow builds it. |
| `test_manifest_cab_prelist.py` | `CabPrelist.cs` | Names it in `EquivalentInputChange`. |
| | Others | It is run by hand (`unittest discover -s eng/validation/cab-archive -p test_manifest_cab_prelist.py`). Nothing imports it, and no workflow runs it. |
| `ROUTE_BUNDLE_FORMAT.md` | No code reads it | `test_manifest_cab_prelist.py` uses the name only as the target of a simulated rename. Earlier input-equivalence records and campaign reports list it among their changed paths, which is data. |

**Readers of the folder.** Apart from the run records the manifest tool is handed as evidence, code reads three files in `docs/validation/cab-archive/` by name: `CORPUS.json`, `IMPLEMENTATION_STATUS.md` and `ROUTE_DECISION.md`. The readers are:
- the CabCorpus tool
- the release-register validator and its test
- the manifest fixture
- three Core test classes, which read `CORPUS.json`

A test of the mixed-campaign verifier names a synthetic `status.md`, but in its own temporary repository. None of these three files changed since `c2a6153e2`, and none of the readers is in the fuzz graph.

**No other project can compile the two test files:**
- `FileCat.App.Tests` (445 Compile items), `FileCat.Platform.Windows.Tests` (309), `CabInterop` (16) and the harness link `FileCat.Core.Tests` files only by explicit name. None of them names either class.
- Of the 49 project and solution files, only three sit in an ancestor folder of a changed path:
  - `FileCat.slnx`, which globs nothing
  - the tool's `.csproj`
  - `FileCat.Core.Tests.csproj`
- The only wildcard Compile, None, Content or resource items in any project or build file are:
  - App's `Assets\**`
  - `FileCat.Archives.Writing`'s `../FileCat.Archives/Writing/*.cs`
  - `FileCat.Core.Tests`'s `TestData\**`

**No fuzz script names any of the five files:**
- The scripts in `eng/validation/archive-writing/` that name `FileCat.Core.Tests` are of three kinds:
  - xUnit batch runners and packers
  - seed builders or harness sources that read `TestData/Archives`, which is unchanged since 8c59
  - the transport verifier's list of linked helpers
- Workflows run `FileCat.Core.Tests` as xUnit. None builds or runs the harness. `FileCat.slnx`, which CI builds, lists neither the harness nor anything else under `eng/validation/`.

### D.4 Nothing the fuzz build or campaign reads changed
**Tree identity, `c2a6153e2` → `3480f11ba`.** These have the same object IDs at both commits:
- `src/`
- `tests/FileCat.Core.Tests/TestData`
- `tests/FileCat.App.Tests`
- `eng/validation/archive-writing/`, which includes the harness folder `1b821d94`. That folder has the same tree at 8c59.
- `.github/`
- `docs/design/`
- `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `NuGet.Config`, `global.json`, `.editorconfig`, `.gitattributes`, `.gitignore` and `FileCat.slnx`

The ten linked helpers have the same blobs at 8c59, `c2a6153e2` and `3480f11ba`, except `CabSignedFixture.cs`, which is pinned (`0bf234b8` → `52c11abb`, as before). The only `Directory.Build.*` files are at the root.

**What the harness compiles (verified two ways):**
- **MSBuild evaluation:** at `3480f11ba` the harness has 25 Compile items, its 15 sources plus the ten helpers.
- **The harness's portable PDB** from my build at `3480f11ba` records 28 documents:
  - the 15 harness sources
  - the ten helpers
  - three generated files under `obj/`

  Every recorded SHA-256 equals the checked-out file. Neither changed test file appears.
- The product projects (Core 719 Compile items, Archives 108, Rar15 3, SharpCompress 482) compile only their own folders. Archives references Core, Rar15 and SharpCompress.

**Builds:**
- I built in three detached worktrees of my own, at 8c59, `c2a6153e2` and `3480f11ba`, all removed afterwards. Each ran:
  - `dotnet build src/FileCat.Archives/FileCat.Archives.csproj -c Release -p:CopyLocalLockFileAssemblies=true -p:NuGetAudit=false`
  - then the harness project, as the lanes do
- I compared the builds with a dnlib 4.4.0 method-body comparer. dnlib 4.4.0 is the copy the harness build ships.
  - It compares opcodes, operands by full name, constants, branch targets by index, exception handlers and locals.
  - It normalizes file-local type names, which embed a hash of the generated file's path.
- Each assembly's informational version names its own commit, so the MVIDs differ. Byte identity is not expected.

| Comparison | Result |
|---|---|
| Uninstrumented, `c2a6153e2` → `3480f11ba` | All method bodies identical: Core 33265 bodies, Archives 4714, Rar15 34, SharpCompress 4679, harness 1919. Type counts are equal. |
| Uninstrumented Core, 8c59 → `3480f11ba` | 33218 → 33265 bodies. **Outside `MacArchiveProcess`, `ArchiveWriteRoutes` and `ArchiveRouteEvidence` (with their nested types), 0 differences of any kind.** Inside them: `ArchiveRouteEvidence` +2. `ArchiveWriteRoutes` 9 added, 9 removed (renumbered lambdas and display classes) and 3 changed. `MacArchiveProcess` 52 added, 7 removed and 8 changed. |
| Uninstrumented Archives, Rar15 and SharpCompress, 8c59 → `3480f11ba` | Identical. |
| Harness, 8c59 → `3480f11ba` | 1917 of 1919 bodies identical. The two that differ are `CabSignedFixture`'s private `Build(...)` and its `<.cctor>b__73_9` lambda (the extra certificates), as in section 4. |
| Instrumented, `c2a6153e2` → `3480f11ba` | All bodies identical in Core, Archives and SharpCompress, including SharpFuzz location IDs. The instrumented type lists are equal, in order. |
| Instrumented Core, 8c59 → `3480f11ba` | Outside the three types, 2955 bodies differ **only in integer constants** (shifted location IDs), and 0 differ otherwise. This is the body count recorded in section 4 and A.4. I count them in 144 top-level types, or 334 declaring types when nested types are counted separately. Section 4's "292 types" uses another count. |
| Instrumented Archives and SharpCompress, 8c59 → `3480f11ba` | Identical, including location IDs. |
| Instrumented type sets | Core: 655 at 8c59, 661 at `c2a6153e2`, 661 at `3480f11ba`. Archives 309 at all three, codecs 315 at all three. From 8c59 to `3480f11ba`, 10 types are added and 4 removed, all nested in `ArchiveWriteRoutes` and `MacArchiveProcess`. The harness's required-type checks pass, and they include the preparer's lists. |

**How I instrumented:** I ran the harness's own `instrument`, `instrument-tar` and `instrument-codecs` commands on scratch copies, with the preparer's environment: `SHARPFUZZ_ENABLE_ON_BRANCH_CALLBACK=1` except for codecs, and `DOTNET_EnableDiagnostics=0`.

**Seeds:** I ran `make-worker-seeds` once at 8c59 and twice at `3480f11ba`. Each run wrote 30 folders and 741 files, with the same names.
- **27 folders are byte-identical in all three runs.** They include every generated folder of the two receipts' targets: worker-frames, stream-faults, repeated-cancel, publication-races, verify-output, create-inputs, update-changes, member-keys, standalone-streams, zip-archives, sevenzip-writer and rar5-writer.
- **The 8 signed seeds** (authenticode-signature 4, cab-inspector 1, cab-strict-catalog 3) vary inside their PKCS #7 SignedData blobs, because each process makes new keys. Otherwise they match in all three runs:
  - their lengths are constant
  - the blobs sit at the same offsets
  - the blobs have identical DER tag trees and OIDs
  - every byte outside the blobs is identical

**Packet, lanes and corpora:**
- `pack_fuzz_harness.py` packs the harness outputs, the harness folder's own sources (a `*.cs` glob of that folder only) and twelve named scripts. It packs none of the five files.
- `prepare_fuzz_candidate_guest.py` takes the product from the Archives output and the harness from its own output.
- Both structured-lane runners build only Archives and the harness.
- At runtime the harness reads:
  - `TestData/Archives`, found through `FileCat.slnx`
  - its own modules
  - its inputs and temporary folders
- Every lane script, seed builder and retained corpus archive has the same blob at 8c59 and `3480f11ba`.
  - In `eng/validation/archive-writing/`, only the manifest test `test_manifest_edit_binding.py` differs from 8c59.
  - The only `.tar.gz` files in the diff are the 23 StructuredEvidence8c59 report archives (section 5, item 11).
  - In `docs/validation/cab-archive/`, only `ROUTE_BUNDLE_FORMAT.md` changed since `c2a6153e2`.

**The campaign's own classifier.** `fuzz_build_input` in `verify_fuzz_candidate_transport.py` (unchanged since `c2a6153e2`) finds the same four build inputs in the 461 paths as in the 460: the three Core sources and `CabSignedFixture.cs`. It finds none in the five paths of `c2a6153e2` → `3480f11ba`.

### D.5 The rules at `3480f11ba`
**What changed.**
- In `eng/ArchiveReleaseManifest/`, only `CabPrelist.cs` changed: `Program.cs` and the `.csproj` are unchanged.
- In `CabPrelist.cs` the only change is the clause and its comment (D.2).
- `CheckInputEquivalence`, the other seven predicates, `LinkedTabRefreshChange`, `NamesCandidate`, `CheckBundleReceipts`, `CheckReceipt` and `ExpectedCases` are unchanged.
- The 12 pinned blob IDs are unchanged.

**The rule for each path changed since `c2a6153e2`**, for the two fuzz cases. Each path matches exactly one rule:

| Path | Rule and clause |
|---|---|
| `ROUTE_BUNDLE_FORMAT.md` | `EquivalentInputChange`: `docs/validation/cab-archive/` with `.md` |
| `CabPrelist.cs` | `EquivalentInputChange`: the `eng/ArchiveReleaseManifest/` prefix |
| `test_manifest_cab_prelist.py` | `EquivalentInputChange`: exact path |
| `ArchiveDiscoveryWarningTests.cs` | `EquivalentFuzzInputChange`: the clause for the review fixes' test classes, added after 3cf3. Its new blob needed no rule change. |
| `ArchiveMultipartRarTests.cs` | `EquivalentFuzzInputChange`: the new clause |

**Scope.**
- `EquivalentFuzzInputChange` is called once, in `CheckInputEquivalence`, behind `(caseId is "fuzz-shared" or "fuzz-affected")`.
- The new literal sits outside `LinkedTabRefreshChange`, which the interop rule shares, and outside `EquivalentInputChange`. So it cannot widen any other case.
- The compiled rules confirm this. The path is admitted for `fuzz-shared` and `fuzz-affected` only, and refused for the other 15 case IDs.

**Soundness.** The admitted file is compiled only by `FileCat.Core.Tests`, and nothing in the fuzz build, packet, lanes, seed builders or corpora reads it (D.3 and D.4).

**Minimality.**
- The change adds one exact literal: no prefix, pattern or pin.
- I probed eleven near-miss paths and all were refused for all 17 case IDs:
  - a different letter case
  - a partial name, or a `.Volumes.cs` file
  - a `.bak` suffix
  - the same name under `FileCat.App.Tests`, the harness folder, `TestData` or a subfolder
  - a leading slash
  - a sibling class (`ArchiveLegacyRarTests.cs`)
  - the `FileCat.Core.Tests` project file

**Path-only acceptance.** Like the other test-class literals, the clause would also admit later edits of this file for the fuzz cases. That stays sound while the harness compiles only its folder and the ten named helpers. Changing that would take one of these:
- an edit of the harness project
- an edit of a root build file
- a new MSBuild auto-import file on the harness's ancestor path

The rules refuse all of these. I probed 12 `Directory.Build.props`, `.targets` and `.rsp` locations, and 11 were refused for both fuzz cases. The one admitted, `eng/ArchiveReleaseManifest/Directory.Build.props` (by the tool's prefix), can only reach projects under that folder. That last point is MSBuild's lookup rule, which I inferred and did not test.

### D.6 Evaluating the rules over all 461 paths
**1. A Python transcription** of `CheckInputEquivalence`'s disjunction and the eight predicates.
- I wrote it independently from the `3480f11ba` source.
- It checks pinned blobs through `git rev-parse` only where the C# short-circuit reaches them.
- **Literal check:** the C# region (from `CheckInputEquivalence` to `ExpectedCases`) has 259 string literals, 227 of them distinct.
  - Every path, prefix, suffix, case ID and all 12 pinned blob IDs appear in the transcription.
  - The 23 `StructuredEvidence8c59` entries are equal as sets, and so are the 29 `EquivalentFuzzInputChange` literals.
  - The 22 literals only in the C# are record field names, the schema and result strings, messages, the `.`/`..` checks and the two git argument prefixes.

**2. The compiled rules.**
- I built the tool myself at `3480f11ba` in a clean detached worktree. It reports `0.1.0-preview+3480f11bacc2f75a3e159f0689f5f110cfc23c8c` and `FileCatSourceState` `clean`.
- Its PDB checksums for `CabPrelist.cs` (`d191d512…`) and `Program.cs` (`388006f6…`) equal the SHA-256 of the `3480f11ba` blobs as checked out with CRLF (`eol=crlf`).
- I loaded it by reflection and called each predicate, applying the lambda's case gating as written.
- I also called `CheckInputEquivalence` itself.

**Agreement.** The two evaluations agree on all ten per-rule flags and the verdict in:
- all 7837 evaluations (461 paths × 17 case IDs: the 10 of C.6, plus `production-composition` and the six package cases)
- the 85 evaluations of the five `c2a6153e2` → `3480f11ba` paths
- the 204 probe evaluations

**Per rule, for each fuzz case:**

| Rule | Paths |
|---|---|
| `EquivalentInputChange` | 435: runs `.json` 352, `.trx` 36, StructuredEvidence8c59 `.tar.gz` 23, named tool, test and record files 9, validation `.md` 4, runs `.md` 4, release `.md` 4, manifest tool 3 |
| `EquivalentFuzzInputChange` | 22: the 21 before plus `ArchiveMultipartRarTests.cs` |
| `EquivalentRouteListingChange` | 2 |
| `EquivalentFuzzHelperFixChange` | 2 |

**0 paths are refused**, and each path matches exactly one rule.

**Other cases, 8c59 → `3480f11ba`:**
- These cases refuse 26 paths each, the 25 of C.6 plus `ArchiveMultipartRarTests.cs`:
  - `xunit-full`, `native-ten-formats`, `xunit-scale`, `xunit-budgets`, `native-jobs`
  - `qualification-composition`, `production-composition`
  - the six package cases
- `interop-write` and `interop-cross` refuse 22 paths each, the 21 of C.6 plus `ArchiveMultipartRarTests.cs`.
- Evaluated with the `3480f11ba` tool, the 460-path list of 8c59 → `c2a6153e2` reproduces C.6: 435, 21, 2 and 2 paths per rule, and 25 and 21 refusals.

**Other cases, `c2a6153e2` → `3480f11ba`:** every non-fuzz case refuses exactly the two test files, and both fuzz cases accept all five paths.

**End to end:** I ran the compiled `CheckInputEquivalence` against scratch records that list exactly the diff. Git only read the object store.

| Records | Result |
|---|---|
| 8c59 → `3480f11ba` | **Accepts** `fuzz-shared` and `fuzz-affected`. Refuses the other 15 case IDs ("does not match the candidate's non-input changes"). |
| `c2a6153e2` → `3480f11ba` | The same. |
| Candidate `3480f11ba` with the stale 460-path list | Refused for all 17 case IDs. |

**Pins.** The blobs at 8c59 and `3480f11ba` equal the pinned pairs. None changed since `c2a6153e2`.

| File | 8c59 blob | `3480f11ba` blob |
|---|---|---|
| `MacArchiveProcess.cs` | `ed8caddb…` | `235f0976…` |
| `CabSignedFixture.cs` | `0bf234b8…` | `52c11abb…` |
| `ArchiveWriteRoutes.cs` | `26947d98…` | `04ed851f…` |
| `ArchiveRouteEvidence.cs` | `cb31d688…` | `a0f7584d…` |

`ZipTargets.cs` (`7cf8490c`) and `run_structured_lanes_windows.ps1` (`386c807f`) have the same blob at 8c59 and `3480f11ba`, so their pinned rules cannot match.

**Negative controls.** I evaluated 1676 paths the fuzz build or lanes read, under both fuzz cases with the 8c59 → `3480f11ba` pair:
- the harness folder (18 files)
- the ten helpers
- `TestData` (235 files)
- the five product folders the campaign's classifier counts (1324 files)
- the eight root build files
- 81 fuzz, seed, replay, corpus, seal and verify scripts in `eng/validation/archive-writing/`

Results:
- **Accepted:** only the four pinned files, by their pins, and the 11 scripts that `EquivalentInputChange` names by path (note 7.2). None of those 11 is in this diff.
- **Refused:** everything else. This includes `pack_fuzz_harness.py`, `prepare_fuzz_candidate_guest.py`, the seed makers, both structured-lane runners, `run_fuzz_guest.py`, `run_fuzz_candidate_campaign_guest.py` and `replay_wrapper_guest.py`.

### D.7 Notes for a reader of the record
1. **New records are needed.**
   - Each of the three r2 bundles can reuse its two 8c59 fuzz receipts only with new input-equivalence records. Each record must name `3480f11bacc2f75a3e159f0689f5f110cfc23c8c` and list exactly these 461 paths, in git's order.
   - Records made for `c2a6153e2` do not carry over. I verified the refusal of the stale list.
2. **Every other case must run again on the candidate.**
   - Both changed test classes are compiled by `FileCat.Core.Tests`, and every non-fuzz rule refuses them. That covers the `xunit-full`, `xunit-scale`, `xunit-budgets`, native, composition, interop and package receipts.
   - This applies whether the receipts were tested at 8c59 or at `c2a6153e2`.
   - In a final bundle, `xunit-full`, `native-ten-formats`, `native-jobs`, `production-composition` and the package cases must name the candidate anyway (`NamesCandidate`).
3. **Path-only acceptance.** The new literal is not blob-pinned, the same weakness as note 7.4 and C.7.3. D.5 explains why it stays sound.
4. **Wording.** The rule comment and `ROUTE_BUNDLE_FORMAT.md` say the Windows Sandbox lane WP-R4 needs the RAR tests' delay. The RAR test's own comment gives a general reason: a coarse change-time clock. The commit message reports the Sandbox failures in the TAR test. I did not verify any of this. The reason for the change does not affect this verdict, because the harness compiles neither class.
5. **Self-approval.** The rule that admits the new path arrives in the same commit (note 7.6). This addendum is the independent check of it.
6. **Earlier notes.**
   - Notes 7.2 to 7.4 still stand, and this diff does not depend on them.
   - I did not re-review note 7.7, the carry of the campaign from e5e4 and 2c65 to 8c59. Both changed test files have the same blob at e5e4a4f4, 2c65dedc and 8c59.
7. **Branch tip.** When I finished, `codex/cab-archive` was at `3480f11ba`. A later tip needs its own diff check.

### D.8 Verified vs inferred
**Verified:**
- the commit and path lists, including renames, deletions, copies and modes
- blob and tree identities
- the content of all five changes
- the reader search across code, scripts, project files and workflows
- the MSBuild Compile items of the harness, product and linking projects
- the harness PDB's documents and checksums
- builds at 8c59, `c2a6153e2` and `3480f11ba`
- the method bodies, uninstrumented and instrumented
- the instrumented type sets
- seed equality: bytes, and DER structure for the signed seeds
- the campaign's classifier
- the rules, by transcription with a literal check and by the compiled tool, PDB-bound to the commit
- end-to-end acceptance and refusal
- pins, probes and negative controls

**Inferred:**
- That the campaign's own Linux builds and instrumentation match my Windows builds apart from paths. The same sources and lock files, the IL-only instrumentation, and the agreement of my 8c59 → candidate figures with sections 4 and A.4 support this.
- That an MSBuild auto-import file under `eng/ArchiveReleaseManifest/` cannot reach the harness project. This follows from MSBuild's lookup rule.

**Not done:**
- I ran no fuzz campaign and no xUnit test.
- I did not run the manifest's Python tests. They build tool variants and make commits, and another process was running them in the shared worktree.
- I did not verify the commit message's Windows Sandbox figures.
- I did not inspect the sealed runs' reached-method lists.

**Addendum verdict: EQUIVALENT** for `3480f11ba`. The 8c59 fuzz campaign remains evidence for `fuzz-shared` and `fuzz-affected` at this commit.

## Addendum: 347b1632e (`347b1632e00c63f9ba6ce185e3f6d48234e857e9`)

**Verdict: EQUIVALENT.** The 8c59 fuzz campaign is still evidence for `347b1632e`, for `fuzz-shared` and `fuzz-affected`. Five commits follow `3480f11ba`: three record commits, a merge of `main` that brings two `main` commits, and `347b1632e` itself, which changes the manifest tool's rules, their Python test and the bundle-format prose. Unlike in the earlier addenda, two of the changed files compile into the `FileCat.Core.dll` that the harness links and instruments:
1. 248 paths are new to the list, which now has 709, and 8 listed paths changed again. Two of the new paths are fuzz build inputs: `src/FileCat.Core/Jobs/StreamTransferExecutor.cs` and `src/FileCat.Core/Resources/ResourceProvider.cs`. Nothing else that the fuzz build, packet, lanes, seed builders or corpora read changed.
2. I built the product assemblies and the harness at 8c59, `3480f11ba` and `347b1632e` in my own worktrees. From `3480f11ba` to `347b1632e`, exactly two methods differ across all five assemblies, before and after instrumentation:
   - the body of `StreamTransferExecutor.Transfer`, which gains the selected-link condition
   - the new virtual `ResourceProvider.CanCopySelectedFileLink`, which returns false

   Neither type is instrumented, so no SharpFuzz location ID moved. The seeds are unchanged.
3. No fuzz target can reach the changed code:
   - Only the job executor factory creates the executor. In product code only `JobManager` calls the factory, and nothing in the harness graph constructs a `JobManager` or calls the factory.
   - Only that executor calls the new virtual method. Only FileCat.Remote overrides it, and FileCat.Remote is not in the fuzz build.
   - No fuzz target constructs any `ResourceProvider`.
4. The new rule applies only to the two fuzz cases, and it pins both blobs of each Core file. My transcription of the rules and my own build of the tool agree on every evaluation. All 709 paths pass for both fuzz cases. Every other case refuses the seven merged product and test files, so those cases must run again on `347b1632e`.

### E.1 The diff
**Commits since `3480f11ba`.** There are five. Both 8c59 and `3480f11ba` are ancestors of `347b1632e`.

| Commit | Parents | What it changes |
|---|---|---|
| `556e2edec446e6b5242f369770a25dabc14310a5` | `3480f11ba` | Adds 46 run records ("the final candidate 3480's receipts"). |
| `d12d98e9315478d3978b4d88f38f7f7dd2b636e7` | `556e2edec` | Adds 193 run records. |
| `872e78a53e3aa7ca332b1a7b9a2791ba0dd89e8d` | `d12d98e93` | Adds two validation `.md` files and changes six `.md` files: the four release pages, `IMPLEMENTATION_STATUS.md` and `ROUTE_BUNDLE_FORMAT.md`. |
| `7728dc45bd0759d53f15ead9f26cd53cec10425f` | `872e78a53`, `c39a1d7b0c95708bf04eb6681602fdda12dcba37` | Merges `main`. |
| `347b1632e` | `7728dc45b` | Changes `CabPrelist.cs`, `test_manifest_cab_prelist.py` and `ROUTE_BUNDLE_FORMAT.md`. |

**The merge.**
- The merge base is `a875b4633`, which an earlier merge had already brought into the branch.
- `main` adds two commits:
  - `f0c194170ffb07f79af5c2552a4e536579fd318e` ("Allow copying selected FTP files marked as links", 5 files)
  - `c39a1d7b0` ("Copy F3 viewer images to the clipboard", 2 files)
- The merge's tree (`bcb4379d…`) equals the tree that `git merge-tree --write-tree 872e78a53 c39a1d7b0` computes. So git resolved the merge automatically, and the merge commit adds no content of its own.
- Against its first parent, the merge changes exactly the seven files of the two `main` commits.

**Path counts.**
- **`3480f11ba` → `347b1632e`:** 256 paths, 242 added and 14 modified.
  - The list is the same with `--no-renames`, with git's default rename detection and with `-M -C`.
  - The added files are 100644. The modified ones stay 100644.
- **8c59 → `347b1632e`:** 709 paths, 662 added and 47 modified.
  - The list is the same with all three diff modes.
  - There are no deletions, renames, copies or type changes. Without a deletion, rename detection cannot hide a path.
  - **Modes:** the 662 added files are 100644. Of the modified files, 46 stay 100644 and 1 stays 100755 (`eng/package-linux.sh`).
  - There are no symlinks, no submodules and no non-ASCII names.

**Against the 461 paths of addendum D:**
- **248 paths are new:**
  - **242 added files:**
    - 239 run records under `docs/validation/cab-archive/runs/`:
      - by folder: `AWQ-final-3480` 119, `ROUTE-FINAL-conditions-3480` 74, `WP-X1-native-3480` 12, and the `WP-W10-*-3480` folders and files 34
      - by kind: 167 `.json`, 35 `.trx`, 30 `.tar.gz`, 4 `.md`, 3 `.txt`
    - two validation `.md` files: `CAB_FINAL_REVIEW_3CF3_20261205.md` and `CAB_ROUTE_FINAL_3480_20261206.md`
    - `tests/FileCat.Rendering.Tests/PictureClipboardTests.cs`
  - **6 modified files from the merge.** Each has the same blob at e5e4a4f4, 2c65dedc, 8c59 and `3480f11ba`:
    - `src/FileCat.App/Views/ViewerWindow.cs`
    - `src/FileCat.Core/Jobs/StreamTransferExecutor.cs`
    - `src/FileCat.Core/Resources/ResourceProvider.cs`
    - `src/FileCat.Remote/Sftp/SftpProvider.cs`
    - `tests/FileCat.Remote.Tests/FtpIntegrationTests.cs`
    - `tests/FileCat.Remote.Tests/FtpJobTests.cs`
- **8 paths were already listed and changed again:** the four `docs/release/1.2.0/FILECAT_1_2_RELEASE_*.md` pages, `IMPLEMENTATION_STATUS.md`, `ROUTE_BUNDLE_FORMAT.md`, `CabPrelist.cs` and `test_manifest_cab_prelist.py`.
- Nothing left the list. The other 453 paths have the same blob at `3480f11ba` and `347b1632e`, so their verdicts in sections 3 and 5 and in addenda A to D stand.

**Blobs of the 14 modified paths** (`git rev-parse`). The e5e4a4f4 and 2c65dedc blobs equal the 8c59 blobs for all 14.

| Path | 8c59 | `3480f11ba` | `7728dc45b` | `347b1632e` |
|---|---|---|---|---|
| `docs/release/1.2.0/FILECAT_1_2_RELEASE_BLOCKERS.md` | `c54fbabb` | `131f6d5b` | `8310a962` | `8310a962` |
| `…_EVIDENCE_INDEX.md` | `ec341f3e` | `e99f0d21` | `488e32e8` | `488e32e8` |
| `…_EXECUTION_REPORT.md` | `aa875bcf` | `886aea20` | `ac5dbda7` | `ac5dbda7` |
| `…_ISSUES.md` | `793edb09` | `ae4a7538` | `29fc1399` | `29fc1399` |
| `docs/validation/cab-archive/IMPLEMENTATION_STATUS.md` | `1f79850a` | `520b5df2` | `42c63e4c` | `42c63e4c` |
| `docs/validation/cab-archive/ROUTE_BUNDLE_FORMAT.md` | `282a58b6` | `9931675d` | `ac589f02` | `dda21967` |
| `eng/ArchiveReleaseManifest/CabPrelist.cs` | `d318542c` | `c1d4c4c1` | `c1d4c4c1` | `5568589f` |
| `eng/validation/cab-archive/test_manifest_cab_prelist.py` | `648b3bf3` | `a6a7a627` | `a6a7a627` | `2dd26c59` |
| `src/FileCat.App/Views/ViewerWindow.cs` | `df2b894e` | `df2b894e` | `837d6e14` | `837d6e14` |
| `src/FileCat.Core/Jobs/StreamTransferExecutor.cs` | `1f23a924` | `1f23a924` | `a4e7719c` | `a4e7719c` |
| `src/FileCat.Core/Resources/ResourceProvider.cs` | `d3365596` | `d3365596` | `c424d03a` | `c424d03a` |
| `src/FileCat.Remote/Sftp/SftpProvider.cs` | `34eeb3cd` | `34eeb3cd` | `6439fbf5` | `6439fbf5` |
| `tests/FileCat.Remote.Tests/FtpIntegrationTests.cs` | `7ebec4a7` | `7ebec4a7` | `31154f34` | `31154f34` |
| `tests/FileCat.Remote.Tests/FtpJobTests.cs` | `0014173e` | `0014173e` | `362a0535` | `362a0535` |

**The merged Core blobs are not `main`'s.**
- At `f0c194170` and `c39a1d7b0`, the two Core files are `acfe0040` and `f113b265`.
- The branch's own earlier changes to them, `e1326bfb9` and `6ef2d18c4`, are ancestors of 8c59 and not of `c39a1d7b0`.
- In `347b1632e`, each file is 8c59's file plus exactly the lines that `f0c194170` changed. I compared the changed lines of `git diff a875b4633 f0c194170` and `git diff 8c59 347b1632e` for both files, and they are identical.
- The pins name these merged blobs.

### E.2 What changed (verified from the diffs)
**The two Core files**, from `f0c194170`:
- `StreamTransferExecutor.cs`: one condition in `Transfer()`. A selected root marked as a link used to be skipped unconditionally. Now it is skipped only if one of these holds:
  - `Job.Kind != JobKind.Copy`
  - `root.Kind != EntryKind.File`
  - `!providers.For(root.Parent).CanCopySelectedFileLink(root)`
- `ResourceProvider.cs`: a new `public virtual bool CanCopySelectedFileLink(ItemRef item) => false`, with a doc comment.

**The other merged files:**
- `SftpProvider.cs` (FileCat.Remote): overrides that method, returning true for FTP profiles.
- `FtpIntegrationTests.cs` and `FtpJobTests.cs` (FileCat.Remote.Tests):
  - the test FTP server can omit a name from LIST
  - a new theory checks that a selected file missing from LIST is copied, and is skipped during a folder copy
- `ViewerWindow.cs` (App): copies a picture to the clipboard.
- `PictureClipboardTests.cs` (Rendering.Tests): a new test class for that.

**`CabPrelist.cs`** (35 lines added, 1 removed, in four hunks):
1. `CheckInputEquivalence`'s disjunction gains a last term, `EquivalentCopyLinkMergeChange(...)`.
2. The new predicate `EquivalentCopyLinkMergeChange`.
3. Two record clauses in `EquivalentInputChange`:
   - the three `AWQ-final-3480/edit-check-3480-{win,ubuntu,mac}.txt` paths
   - any path under `ROUTE-FINAL-conditions-3480/replays/` that ends in `.tar.gz`
4. A clause in `EquivalentFuzzInputChange` that names five paths: `ViewerWindow.cs`, `SftpProvider.cs`, the two FTP test files and `PictureClipboardTests.cs`.

**`test_manifest_cab_prelist.py`:**
- new constants: `COPY_LINK_CORE_PATHS`, `COPY_LINK_OTHER_PATHS` and `RECORD_3480_PATHS`
- an "edited transfer executor" blob
- the fuzz-acceptance test now includes these paths in its tested commit
- four new tests:
  - an `xunit-scale` receipt across the Core files is refused
  - an `xunit-budgets` receipt across the other merged files is refused
  - a `fuzz-shared` receipt tested on an edited executor is refused
  - `interop-write` and `xunit-scale` receipts across the 3480 record files are accepted

**`ROUTE_BUNDLE_FORMAT.md`:** one paragraph describes the merge and the two kinds of record files. Commit `872e78a53` also changed it by two lines of prose.

**The record commits** add only records under `docs/`, and change release and validation prose.

**The replay packets.** I listed every member without extracting anything. The 30 replay packets hold 134 members, all regular files named `reports/<target>.json`. There are no seeds or corpora.

### E.3 Readers of the changed paths (whole repository at `347b1632e`)
**Method:**
- I ran `git grep` over every tracked file for the names of:
  - the changed files and their classes
  - the record folders (`AWQ-final-3480`, `ROUTE-FINAL-conditions-3480`, `WP-W10-*-3480`, `WP-X1-native-3480`)
  - the record files (`edit-check-3480`, `replay-3480`)
  - the two new `.md` files
- I looked for code that globs or walks `docs/`.
- I searched every `.csproj`, `.props`, `.targets` and `.slnx` for items that link files from another folder.
- I searched the workflows for builds of the harness or the tool.
- I ran an MSBuild evaluation (`dotnet msbuild -getItem:Compile`, Release) of the harness, the tool and the four product projects.

| Paths | Readers | What each reader is |
|---|---|---|
| `StreamTransferExecutor.cs`, `ResourceProvider.cs` | `FileCat.Core.csproj` | Compiles both by its default glob. They are among its 719 Compile items. So they are in the `FileCat.Core.dll` the harness links. Neither type matches the `instrument` filter (E.6). |
| | `CabPrelist.cs` | The new pinned rule. |
| | `test_manifest_cab_prelist.py` | `COPY_LINK_CORE_PATHS`. The test reads the 8c59 blobs to build tested commits. |
| | `docs/validation/disk-space/*.json` and three `.md` pages | Path-and-SHA-256 source manifests and prose. They are data: outside `docs/`, only `.gitattributes` and `.gitignore` name that folder. |
| `ViewerWindow.cs` | `FileCat.App.csproj` | Its default glob. App is referenced by App.Tests, Rendering.Tests and other UI harnesses. Nothing in the harness graph references it. |
| `SftpProvider.cs` | `FileCat.Remote.csproj` | Its default glob. Remote is referenced only by App, Remote.Tests and the RemoteCrashHarness. |
| `FtpIntegrationTests.cs`, `FtpJobTests.cs` | `FileCat.Remote.Tests.csproj` | Its default glob. App.Tests links two other files from that folder (`FakeSftp.cs`, `TestSshd.cs`), not these. |
| `PictureClipboardTests.cs` | `FileCat.Rendering.Tests.csproj` | Its default glob. |
| All seven merged files | `CabPrelist.cs`, `test_manifest_cab_prelist.py` | Rule literals, and the test's path lists. |
| `CabPrelist.cs` | `ArchiveReleaseManifest.csproj` | Compiles it: 2 Compile items, this file and `Program.cs`, with a ProjectReference to Core. No other project references the tool, and no workflow builds it. |
| `test_manifest_cab_prelist.py` | `CabPrelist.cs` | Names it in `EquivalentInputChange`. It is run by hand, and nothing imports it. |
| Four release `.md` pages, `IMPLEMENTATION_STATUS.md` | `validate_cab_release_register.py` and its test | The release-register validator, loaded by `validate-release-issue-register.py`. |
| | the CabCorpus tool | Reads `IMPLEMENTATION_STATUS.md` as its ledger. Only its own project names it. |
| | `test_manifest_cab_prelist.py` | Uses `IMPLEMENTATION_STATUS.md` as `EVIDENCE_NOTE` in tested commits. |
| `ROUTE_BUNDLE_FORMAT.md`, the two new `.md` files | No code | The manifest test uses `ROUTE_BUNDLE_FORMAT.md` only as a simulated rename target. Release pages and records cite the files. |
| 239 run records | `CabPrelist.cs`, `test_manifest_cab_prelist.py` | Outside `docs/`, only these two name a record folder or file: the rule literals, and `RECORD_3480_PATHS`. The manifest tool reads bundle and receipt files only when they are handed to it as evidence. Records under `docs/` cite one another. |

**Nothing in the fuzz build or campaign reads any of these paths:**
- **The harness project.** Its blob is unchanged. The evaluation gives 25 Compile items: its 15 sources and the ten linked helpers. It has no ProjectReference. Its HintPath references are `FileCat.Core.dll`, `FileCat.Archives.dll` and `FileCat.SharpCompress.dll`, and it uses SharpFuzz `[2.3.0]`.
- **The product projects** compile only their own folders: Core 719 items, Archives 108, Rar15 3, SharpCompress 482. Archives references Core, Rar15 and SharpCompress. Core references only BouncyCastle.
- **The harness's portable PDB** from my build at `347b1632e` records 28 documents: the 15 sources, the ten helpers and three generated `obj/` files. Every SHA-256 equals the checked-out file. No changed file appears.
- **The lane scripts.** No script in `eng/validation/archive-writing/` reads `docs/` except six named JSON checkpoints under `docs/validation/archive-writing/`. Those are read by non-fuzz verifiers, and none of them changed. I found no code that globs or walks `docs/`. The workflows neither build nor run the harness or the tool.
- **Tree identity, `3480f11ba` → `347b1632e`.** These have the same object IDs at both commits:
  - `src/FileCat.Archives`, `src/FileCat.Archives.Rar15`, `src/FileCat.Archives.Writing` and `src/ThirdParty`
  - all of `tests/FileCat.Core.Tests`, including the ten helpers and `TestData`
  - `tests/FileCat.App.Tests`
  - `eng/validation/archive-writing/`, including the harness folder `1b821d94`, which is the same at 8c59
  - `.github/` and `docs/design/`
  - the nine root build files: `Directory.Build.props`, `.targets`, `Directory.Packages.props`, `NuGet.Config`, `global.json`, `.editorconfig`, `.gitattributes`, `.gitignore` and `FileCat.slnx`

  In `src/FileCat.Core`, only the two files changed. No lock file, project file or build-system file changed.
- **8c59 → `347b1632e`:**
  - In `eng/validation/archive-writing/`, only the manifest test `test_manifest_edit_binding.py` differs.
  - Of the ten helpers and `TestData`, only `CabSignedFixture.cs` differs. It is pinned.
  - In the product folders, the five files the rules pin differ: the three of addenda A to D and the two new Core files.
- **The campaign's own classifier.** `fuzz_build_input` in `verify_fuzz_candidate_transport.py`, unchanged, finds:
  - 6 build inputs in the 709 paths: the four of addendum D plus the two Core files
  - exactly those two in the 256 paths since `3480f11ba`

### E.4 Builds and method bodies (own worktrees, removed afterwards)
**Builds.** I made detached worktrees of my own at 8c59, `3480f11ba` and `347b1632e`. In each, I ran these commands as the lanes do, adding `--disable-build-servers -m:1 -nodeReuse:false`:
- `dotnet build src/FileCat.Archives/FileCat.Archives.csproj -c Release -p:NuGetAudit=false -p:CopyLocalLockFileAssemblies=true`
- then the harness project
- at `347b1632e`, before both, the manifest tool

Every build succeeded with no warning. The harness's copies of Core, Archives and SharpCompress are byte-identical to the product build's, which is the check the preparer makes.

**Comparer.** I wrote a dnlib 4.4.0 comparer of my own. dnlib 4.4.0 is the version the harness build ships.
- For each method, it compares the attributes, the opcodes, the operands by full name, the constants, the branch targets by index, the exception handlers and the locals.
- For each type, it compares the attributes, base type, interfaces, fields and method list.
- It normalizes source-generator file-local type names, which embed a hash of the generated file's path.

The informational versions name each commit, so the bytes and MVIDs differ.

| Comparison | Result |
|---|---|
| Uninstrumented, `3480f11ba` → `347b1632e` | Core: 34196 → 34197 methods (33265 → 33266 bodies). **34195 methods are identical.** One body changed: `StreamTransferExecutor::Transfer()`, 414 → 429 instructions. One method was added: `ResourceProvider::CanCopySelectedFileLink`. One type's shape changed: `ResourceProvider` gains that method. All other types are identical. Archives (4755 methods), Rar15 (34), SharpCompress (4905) and the harness (1920) are identical. |
| The IL of the change | `Transfer` gains one contiguous block of 15 instructions after the link-flag test: `Job.Kind`, `ItemRef.Kind`, `ProviderRegistry.For(root.Parent)` and a `callvirt` of `CanCopySelectedFileLink`, with their branches. With branch targets normalized, the instructions before and after the block are identical. Every branch target and both exception handlers shift by exactly the block's length, and the locals are identical. The new method is `ldc.i4.0; ret`. It is `public virtual` with a new slot (`newslot`), so it overrides nothing. |
| Uninstrumented, 8c59 → `347b1632e` | Core: 34149 → 34197 methods. **Outside `MacArchiveProcess`, `ArchiveWriteRoutes`, `ArchiveRouteEvidence`, `StreamTransferExecutor` and `ResourceProvider` (with their nested types), 0 differences of any kind.** Inside them: 64 methods added, 16 removed and 12 changed. That is D.4's 63, 16 and 11, plus the method and the body above. Archives, Rar15 and SharpCompress are identical. The harness: 1918 of 1920 methods are identical. The two that differ are `CabSignedFixture`'s, as in section 4. |
| Uninstrumented, 8c59 → `3480f11ba` | Reproduces D.4: 63 added, 16 removed and 11 changed, all inside the three earlier types. |

### E.5 No fuzz target can reach the changed code
**Method.** I built a reverse-reference closure over the IL of the five assemblies a harness process loads from the product: the harness, Core, Archives, Rar15 and SharpCompress, as built at `347b1632e`. The closure starts from a seed and adds:
- every method that refers to a closure member by `call`, `callvirt`, `newobj`, `ldftn`, `ldvirtftn` or a method token
- the base and interface slots a virtual member can be dispatched through, and the slots' callers
- for any virtual member, conservatively, every creator of an instance of its type or of a derived type, because outside code may dispatch to it
- the methods that touch a compiler-generated state machine or closure class, or a type with a type initializer

A seed is unreachable from the fuzz build if the closure holds:
- no harness method
- none of the members the harness resolves by reflection: Core's `EditSaveCopyRecord.Decode`, `EditSaveCopyIntent.Decode`, `EditSessionStore.ParseRecord` and `ParseCaptureRecord`, `JobJournal.ReadBoundedLines` and `ReadRecords`, and the `ArchiveTransactionCollector` members; and the Archives catalog readers, strict streams, crypto budget, password sessions and `RarReader.Open`

No `ldstr` in the five assemblies names `StreamTransferExecutor`, `CanCopySelectedFileLink`, `JobExecutors`, `JobManager`, `ResourceProvider` or `ProviderRegistry`.

**`StreamTransferExecutor` (construction, `Execute` and the selected-link condition).**
- The type is `internal sealed`, with one constructor and no type initializer. `Execute` overrides `ExecutorBase.Execute`, and `Transfer`, where the change is, is a private instance method. So the change runs only on an instance.
- In the five assemblies, the only `newobj` of the executor is in `JobExecutors.CreateFor`. In the whole repository, the only other one is in FileCat.Remote's `SftpJobs`, which nothing in the fuzz build references.
- The closure from the constructor and the static `CanHandle` has **32 methods, all in Core**:
  - `JobExecutors.CreateFor` and both `Create` overloads
  - 24 `JobManager` methods, including two lambdas and an async state machine: `Run`, `Start`, `Schedule`, the `Submit*` family and others
  - three `SyncGroup` methods
  - the two seeds

  It holds no harness, Archives, Rar15 or SharpCompress method, and no reflection entry point.
- The closure from `JobManager`'s four constructors is the four constructors themselves. Nothing in the harness graph constructs a `JobManager`. In product code, only App's `AppServices` does.
- **Verdict:** a harness process can never create the executor, so `Transfer` and the new condition never run.
- **The publication target**, the only harness code that makes a `Job`, uses `JobKind.ArchiveUpdate`. It calls `UnixArchiveJobBackend.Create(...).Execute(new ArchiveJobExecution(...))` directly, not through the executor factory. Even through the factory, `ArchiveUpdate` would select the archive backends, not the copy and extract case.

**`ResourceProvider.CanCopySelectedFileLink` and the new virtual slot.**
- In the five assemblies, there is one declaration of a method with this name (`ResourceProvider`'s) and one call site (`StreamTransferExecutor.Transfer`). The only override in the repository is FileCat.Remote's `SftpProvider`.
- I ran the conservative closure from the method, which adds every constructor of every `ResourceProvider` subclass in the five assemblies. The subclasses are `ZipProvider`, `ComputerProvider`, `LocalFileSystemProvider`, `PortableFileSystemProvider`, `HiddenDataProvider`, `UnixNetworkProvider`, `ResultSetProvider`, Archives' `ArchiveProvider`, and the base itself.
  - The closure has **104 methods: 103 in Core, 1 in Archives (the `ArchiveProvider` constructor)**.
  - It holds no harness method and no reflection entry point.
  - So no fuzz target constructs any `ResourceProvider`.
- The new member is a new slot. The method bodies of Core, Archives, Rar15 and SharpCompress are unchanged, so no existing virtual call dispatches differently and no subclass gains an override. `ResourceProvider` has no fields and no type initializer.
- **Verdict:** the method changes the behaviour of no type a target uses.

**A wider seed is uninformative.** I also seeded the closure with every member of the executor's type. Interface-slot expansion of its nested helpers (for example `ListSink : IEnumerationSink`) then admits every caller of those interfaces. The closure grows to 20080 methods, harness included. It ignores that no instance of the executor or its private nested types can exist without the constructor. So the constructor is the right seed.

### E.6 Instrumentation
**Method.**
- I ran the harness's own `instrument`, `instrument-tar` and `instrument-codecs` commands, in the clean phase and in the canary phase (`patch-canary` first). I used the preparer's environment: `SHARPFUZZ_ENABLE_ON_BRANCH_CALLBACK=1`, except for the codecs, and `DOTNET_EnableDiagnostics=0`.
- The guest rewrites the copies that sit beside the harness. Windows refuses to overwrite an assembly the running harness has loaded, so I ran the harness from one folder and had it rewrite identical copies in a sibling folder.

**Results:**
- **Instrumented type lists.** Clean and canary, at `3480f11ba` and `347b1632e`, the lists are byte-identical, in order: Core 661, Archives 309, codecs 315. At 8c59 they are Core 655, Archives 309, codecs 315, and all required-type checks pass. The Core filter is `FileCat.Core.Archives.*`, `Inspect.CabInspector*`, `Inspect.AuthenticodeSignature*`, `Inspect.SignatureTrustAnswer*`, `Edit.*` and `Jobs.JobJournal*`. It selects neither `Jobs.StreamTransferExecutor` nor `Resources.ResourceProvider`.
- **`3480f11ba` → `347b1632e`, instrumented.**
  - Core, clean and canary: 34195 methods identical, and the same two differences as uninstrumented. **0 bodies differ in integer constants.**
  - Archives and SharpCompress: identical, including location IDs.
- **Why no ID moved** (verified from SharpFuzz 2.3.0's IL). `IdGenerator` draws every location ID from `new Random(319769641)`, in instrumentation order. A change inside an instrumented type therefore shifts the IDs of everything instrumented after it, as `MacArchiveProcess` and `ArchiveWriteRoutes` did. A change outside the instrumented types shifts nothing.
- **8c59 → `347b1632e`, instrumented Core.** Outside the five changed types, 2955 bodies differ **only in integer constants**, and 0 differ otherwise. They lie in 292 declaring types (taken from metadata) and 144 top-level types. A further 55 bodies inside the three earlier types differ only in constants. These are the same figures as 8c59 → `3480f11ba`, and as section 4 and A.4.
  - D.4 also gave "334 declaring types". My count reproduces 334 when init-only setters, whose full names carry `modreq(IsExternalInit)`, are parsed as separate types. The metadata count is 292.
  - Archives and SharpCompress are identical from 8c59, including location IDs.

### E.7 Seeds
I ran the uninstrumented harness's `make-worker-seeds` four times: once at 8c59, once at `3480f11ba` and twice at `347b1632e`. Each run wrote 30 folders and 741 files, with the same names and the same per-folder counts.
- **27 folders are byte-identical in all four runs.** They include every generated folder of the two receipts' targets: worker-frames, stream-faults, repeated-cancel, publication-races, verify-output, create-inputs, update-changes, member-keys, standalone-streams, zip-archives, sevenzip-writer and rar5-writer.
- **The 8 signed seeds** are authenticode-signature (4), cab-inspector (1) and cab-strict-catalog (3). In all four runs:
  - each file keeps its length
  - its PKCS #7 SignedData blobs sit at the same offsets
  - the blobs have identical DER tag trees (tags, nesting and OIDs)

  Each process makes new keys, so the blob length depends on the run. It is 1525 bytes in the 8c59 run and in the second `347b1632e` run, and 1527 bytes in the `3480f11ba` run and in the first `347b1632e` run. Each length group mixes commits, so this is run-to-run variation.
  - Within a group, the full DER trees and every byte outside the blobs are identical.
  - Across the groups, the only difference outside the blobs is the zero padding after each blob, which absorbs the two-byte difference.

### E.8 The rules at `347b1632e`
**What changed.**
- In `eng/ArchiveReleaseManifest/`, only `CabPrelist.cs` changed (blob `c1d4c4c1` → `5568589f`). `Program.cs` (`daf811b2`) and the `.csproj` (`3a416aa2`) are unchanged.
- The four hunks are listed in E.2.
- These are unchanged:
  - the other five predicates (`EquivalentInteropInputChange`, `EquivalentZipSeedChange`, `EquivalentStructuredRunnerSchedulerChange`, `EquivalentRouteListingChange`, `EquivalentFuzzHelperFixChange`), the `Program.Extract.cs` clause and `LinkedTabRefreshChange`
  - the receipt check around them: `NamesCandidate`, `CheckBundleReceipts`, `CheckReceipt` and `ExpectedCases`
  - the 12 earlier pinned blob IDs

**The rule for each path changed since `3480f11ba`**, for the two fuzz cases. Each path matches exactly one rule.

| Paths | Count | Rule and clause |
|---|---|---|
| Run records `.json` | 167 | `EquivalentInputChange`: `docs/validation/cab-archive/runs/` with `.json` |
| Run records `.trx` | 35 | the same, with `.trx` |
| Replay report packets | 30 | `EquivalentInputChange`: the new `ROUTE-FINAL-conditions-3480/replays/` and `.tar.gz` clause |
| Edit check reports | 3 | `EquivalentInputChange`: the three new exact paths |
| Run `.md`, validation `.md`, release `.md` | 4, 4, 4 | `EquivalentInputChange`: the `.md` clauses |
| `CabPrelist.cs`; `test_manifest_cab_prelist.py` | 1; 1 | `EquivalentInputChange`: the tool prefix; the exact path |
| `ViewerWindow.cs`, `SftpProvider.cs`, the two FTP tests, `PictureClipboardTests.cs` | 5 | `EquivalentFuzzInputChange`: the new clause |
| `StreamTransferExecutor.cs`, `ResourceProvider.cs` | 2 | `EquivalentCopyLinkMergeChange` |

**Scope and pins of the new Core exception.**
- `EquivalentCopyLinkMergeChange` checks three things, in this order:
  1. `caseId is "fuzz-shared" or "fuzz-affected"`
  2. that the path is one of the two Core files
  3. that the pair of the tested and candidate blobs (`git rev-parse`) equals the pinned pair
- The pins, against `git rev-parse` at 8c59 and `347b1632e`:
  - `StreamTransferExecutor.cs` (`1f23a924f2c44eabcc440368a41d71985ffbe4a2`, `a4e7719ceb35baa9325a59951b15e4b178fb3533`)
  - `ResourceProvider.cs` (`d3365596c7e4953f14bc22dae839b4c149d39f3d`, `c424d03a2d0b73c631eb6082a808a122d45b71da`)
- **Probes with the compiled rule:**

  | Probe | Result |
  |---|---|
  | (8c59, `347b1632e`), both files, both fuzz cases | true |
  | (`3480f11ba`, `347b1632e`) | true: the rule binds blobs, not commits |
  | candidate `f0c194170`, which holds `main`'s own blob | false |
  | older tested blobs (`2195cc14` for the executor, `b9e6f0ae` for the provider) | false |
  | (8c59, `3480f11ba`) and the reversed pair | false |
  | `xunit-full`, `native-ten-formats`, `interop-write`, `qualification-composition`, `production-composition`, `package-deb`, `xunit-budgets` | false |
  | `MacArchiveProcess.cs` and `SftpProvider.cs` | false |
  | the route and helper rules for the two Core files | false |
  | `EquivalentFuzzInputChange`, `EquivalentInputChange` and `EquivalentInteropInputChange` for the two Core files | false |

**Soundness.** Each admitted path is one of these:
- unreachable Core code (E.5) whose instrumentation is unchanged (E.6)
- a file the harness does not compile (E.3)
- a record that no build, test or lane reads (E.3)

**Minimality.**
- The Core exception names two files and two exact blob pairs, and only the two fuzz cases consult it.
- The five new `EquivalentFuzzInputChange` literals are exact paths outside `LinkedTabRefreshChange`, so they widen no other case.
- I probed 32 near-miss paths under all 17 case IDs. 28 were refused everywhere:
  - other letter case, partial or sibling names, `.bak` and `.orig` suffixes
  - the same names under `src/FileCat.Core`, `FileCat.Core.Tests` or the harness folder
  - a subpath, and a leading slash
  - `SftpJobs.cs`, the Remote, Remote.Tests and Core project files, `Executors.cs`, `JobManager.cs` and `ProviderRegistry.cs`
  - a fourth `edit-check-3480` name, a `.gz` suffix and a folder `AWQ-final-3481`
  - a `.tgz` packet, a packet beside `replays/`, a folder `replays-x` and a folder `ROUTE-FINAL-conditions-3481`
  - a `build.log` in a new run folder

  The four accepted probes were accepted for every case, by clauses that admit them by path alone:
  - two `.tar.gz` files under `replays/`, one of them two levels deep (note E.10.3)
  - two `.json`/`.trx` records under a new run folder, by the older general clause

### E.9 Evaluating the rules
**1. A Python transcription** of `CheckInputEquivalence`'s disjunction: its eight predicates and the `Program.Extract.cs` clause.
- I wrote it independently from the `347b1632e` source, with a label for each `EquivalentInputChange` clause.
- It checks pinned blobs through `git rev-parse` only where the C# short-circuit reaches them.
- **Literal check:** the C# region, from `CheckInputEquivalence` to `ExpectedCases`, has 283 string literals, 242 of them distinct.
  - Every path, prefix, suffix, case ID and all 16 pinned blob IDs appear in the transcription.
  - The sets were compared as sets: the edit-check trio, the 23 `StructuredEvidence8c59` entries, the 34 `EquivalentFuzzInputChange` literals and the 4 `LinkedTabRefreshChange` literals.
  - The literals found only in the C# are record field names, the schema and result strings, messages, the `.`/`..`/space literals and the two git argument prefixes.

**2. The compiled rules.**
- I built the tool myself at `347b1632e` in a clean detached worktree. It reports `0.1.0-preview+347b1632e00c63f9ba6ce185e3f6d48234e857e9` and `FileCatSourceState` `clean`.
- Its PDB checksums for `CabPrelist.cs` (`d6619b5d…`) and `Program.cs` (`388006f6…`) equal the SHA-256 of the `347b1632e` blobs as checked out with CRLF (`eol=crlf`).
- I loaded it by reflection, called each predicate with the case gating of the lambda as written, and called `CheckInputEquivalence` itself.

**Agreement.** The two evaluations agree on all nine per-rule flags and on the verdict in:
- 12053 rows for 8c59 → `347b1632e` (709 paths × 17 case IDs)
- 4352 rows for `3480f11ba` → `347b1632e`
- 7837 rows for 8c59 → `3480f11ba`
- 544 probe rows

**Per rule, 8c59 → `347b1632e`, for each fuzz case:**

| Rule | Paths |
|---|---|
| `EquivalentInputChange` | 676: runs `.json` 519, `.trx` 71, replay packets 30, StructuredEvidence8c59 `.tar.gz` 23, named tool, test and record files 9, runs `.md` 8, validation `.md` 6, release `.md` 4, manifest tool 3, edit check reports 3 |
| `EquivalentFuzzInputChange` | 27: the 22 before plus the five merged non-Core files |
| `EquivalentRouteListingChange` | 2 |
| `EquivalentFuzzHelperFixChange` | 2 |
| `EquivalentCopyLinkMergeChange` | 2 |

**0 paths are refused**, and each path matches exactly one rule.

**Other cases:**
- **8c59 → `347b1632e`:**
  - These cases refuse 33 paths each, the 26 of D.6 plus the seven merged files: `xunit-full`, `native-ten-formats`, `xunit-scale`, `xunit-budgets`, `native-jobs`, `qualification-composition`, `production-composition` and the six package cases.
  - `interop-write` and `interop-cross` refuse 29 paths each, the 22 of D.6 plus the seven.
- **`3480f11ba` → `347b1632e`:** every one of those 15 case IDs refuses exactly the seven merged files, which include both Core files. Both fuzz cases accept all 256 paths.
- **The 461-path list, evaluated with the `347b1632e` tool,** reproduces D.6: 435, 22, 2 and 2 paths per rule, 0 refused for the fuzz cases, and 26 and 22 refusals for the others.

**End to end.** I ran the compiled `CheckInputEquivalence` against scratch records that list exactly the diff. Git only read the object store.

| Records | Result |
|---|---|
| 8c59 → `347b1632e` | **Accepts** `fuzz-shared` and `fuzz-affected`. Refuses the other 15 case IDs ("does not match the candidate's non-input changes"). |
| `3480f11ba` → `347b1632e` | The same. |
| Candidate `347b1632e` with the stale 461-path list | Refused for all 17 case IDs. |

**Negative controls.** I evaluated, under both fuzz cases with the 8c59 → `347b1632e` pair, 1927 paths the fuzz build or lanes read:
- the harness folder (18 files)
- the ten helpers
- `TestData` (235)
- the five product folders that the campaign's classifier counts (Core 721, Archives 110, Rar15 5, Archives.Writing 2, SharpCompress 486)
- eight root build files
- every other file in `eng/validation/archive-writing/` (332)

Results:
- **Accepted:** 18 paths.
  - the six pinned files, by their pins
  - the twelve `eng/validation/archive-writing/` files that `EquivalentInputChange` names by path: the eleven of note 7.2 and D.6, plus the manifest test `test_manifest_edit_binding.py`, which is in the diff
- **Refused:** the other 1909, in both cases.

### E.10 Notes for a reader of the record
1. **New records are needed.**
   - Each of the three bundles can reuse its two 8c59 fuzz receipts only with new input-equivalence records. Each record must name `347b1632e00c63f9ba6ce185e3f6d48234e857e9` and list exactly these 709 paths, in git's order.
   - The 3480 records, with 461 paths, do not carry over. I verified the refusal.
   - The campaign verification records name candidate 8c59 and are unaffected.
2. **Every other case must run again on `347b1632e`.**
   - The merge changes Core, App, Remote and their tests, which the suites, native, interop, composition and package lanes build. Every non-fuzz rule refuses the seven merged files.
   - `xunit-full`, `native-ten-formats`, `native-jobs`, `production-composition` and the package cases must name the candidate anyway (`NamesCandidate`).
   - When I finished, the shared worktree held untracked record folders of such reruns (`WP-W10-interop-347b`, `WP-W10-native-jobs-347b`, `WP-W10-package-347b`, `WP-X1-native-347b`). They are not part of `347b1632e`, and a later tip that adds them needs its own diff check.
3. **Path-only acceptance.**
   - The replay clause admits, for every case, any `.tar.gz` under `ROUTE-FINAL-conditions-3480/replays/`, at any depth and with any name, including a future corpus or seed archive.
   - Today that folder holds only the 30 report packets. Those packets contain only `reports/*.json`, and no code reads them.
   - Thirty exact names, or a set like `StructuredEvidence8c59`, would be tighter. This is the same kind of weakness as notes 7.2 and 7.4, C.7.3 and D.7.3.
   - The five new fuzz literals are path-only too. That stays sound while the harness compiles only its folder and the ten helpers, and references only Core, Archives and SharpCompress. Changing that would need an edit that no rule admits (D.5).
4. **The pins are blob-bound.**
   - Any tested commit with 8c59's blob and any candidate with `347b1632e`'s blob of each Core file qualifies.
   - A later re-merge or edit that changes either file is refused until the pin is moved and the new blob reviewed. That is the safe direction.
5. **Wording.** I checked the rule comment and the new `ROUTE_BUNDLE_FORMAT.md` paragraph against the repository (E.3 to E.5), and they are accurate. One clarification: the executor is the copy and extract executor for file-system destinations only when `StreamTransferExecutor.CanHandle` holds. A local copy between folders on disk takes `TransferExecutor`.
6. **Self-approval.** The rules that admit the merge arrive in `347b1632e` itself (note 7.6). This addendum is the independent check of them.
7. **Earlier notes.**
   - Notes 7.2 to 7.4 still stand, and this diff does not depend on them. `ZipTargets.cs` and `run_structured_lanes_windows.ps1` have the same blob at 8c59 and `347b1632e`.
   - I did not re-review note 7.7, the carry of the campaign from e5e4 and 2c65 to 8c59. The two new fuzz inputs have the same blob at e5e4a4f4, 2c65dedc and 8c59, so the measured images held the pinned 8c59 versions.
8. **Branch tip.** When I finished, `codex/cab-archive` was at `347b1632e`.

### E.11 Verified vs inferred
**Verified:**
- the commit and path lists, including renames, deletions, copies and modes
- blob and tree identities
- that the merge equals git's automatic merge, and that the merged Core lines are exactly `f0c194170`'s
- the content of every change, and the members of the replay packets
- the reader search across code, scripts, project files and workflows
- the MSBuild Compile items of the harness, the tool and the product projects
- the PDB documents and checksums:
  - the harness's 28
  - the tool's two sources
  - Core's 722 on-disk sources, including the two changed files. Its other 78 documents are generated in memory.
- builds at 8c59, `3480f11ba` and `347b1632e`
- the method bodies, uninstrumented and instrumented (clean and canary)
- the instrumented type lists, and the location-ID counts
- SharpFuzz's fixed-seed ID generator
- the reverse-reference closures, and the reflection and string checks
- the seeds: bytes, and DER structure for the signed seeds
- the campaign's classifier
- the rules: by a transcription with literal and set checks, and by the compiled tool, bound to the commit by version, source state and PDB checksums
- end-to-end acceptance and refusal
- the pins, probes and negative controls

**Inferred:**
- That the campaign's Linux builds and instrumentation match my Windows builds apart from paths. Several things support this:
  - the sources and lock files are the same
  - the instrumentation is IL-only and seeded deterministically
  - my 8c59 → `3480f11ba` figures reproduce sections 4, A.4 and D.4
  - I instrumented copies in a sibling folder, not beside the harness. The instrumenter reads the module and writes it back, and nothing in it depends on the folder.
- That the static closure covers every runtime path to the changed code. It models calls, delegates, virtual and interface slots, compiler-generated classes, type initializers and the harness's reflection entry points. It does not model reflection by computed names, and I found no such name for these types in the harness graph. Nor does it model instances created by the runtime. The executor has no parameterless constructor, and no code names its type.
- That adding a `newslot` virtual leaves every existing slot's dispatch unchanged. This is CLR semantics; the identical method bodies of every other type support it.

**Not done:**
- I ran no fuzz campaign and no xUnit test.
- I did not run the manifest's Python tests. They write blobs and commits into the shared object store and build tool variants.
- I did not inspect the sealed runs' reached-method lists.
- I did not re-review the 3480 conditions' replay results. I only listed their packets.

**Addendum verdict: EQUIVALENT** for `347b1632e`. The 8c59 fuzz campaign remains evidence for `fuzz-shared` and `fuzz-affected` at this commit.
