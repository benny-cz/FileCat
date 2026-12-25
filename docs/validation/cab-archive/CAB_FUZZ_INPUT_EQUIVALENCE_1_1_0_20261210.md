# CAB fuzz input equivalence for the FileCat 1.1.0 source (10 December 2026)

An independent review of whether FileCat's two CAB fuzz campaigns are still evidence for the 1.1.0 source, commit
`4af9eee838007e291985faecd0960c67851e4949` on `claude/release-1-1-0` (called **N** below). For each target the question is
whether everything the fuzz harness builds, links, instruments, seeds or runs executes the same instructions, for every
input, in the build of the tested commit and in the build of N. A shift of SharpFuzz's coverage location IDs is reported
but, as in the ROUTE-FINAL review, it does not by itself make a target unequal: it moves coverage-map slots and changes
no instruction that an input executes.

The reviewer did not write the code or the records and judged from the code, its own builds and its own tools. It ran no
fuzz campaign and changed no product, harness or ledger file. The release candidate is cut later; its diff from N needs
its own check (an addendum, as the 347b review did).

## Verdicts

**Writing campaign (candidate 8c59; receipts `fuzz-shared`, 11 targets, and `fuzz-affected`, 16 targets): 26 targets
EQUIVALENT, 1 NOT EQUIVALENT.**

- `publication-races` (`fuzz-shared`) is **not equivalent**. The Unix archive job route it drives changed on its path:
  `ArchiveNativeJobBackend<T>.ExecuteCore` (a new source-root recheck and a new branch of the addition conflict review),
  the `ArchiveJobPlanning` constructor, the `ArchivePlan` record, `JobJournal.Create`, `Write` and `Flush` (held-name
  checks), `Job`'s constructor, `SourcePathReview.Capture`, and the Unix stat layer the route's review and publication
  use (`statx` now also asks for the group, and `UnixStat` values now compare the file type and the group). It needs new
  runs on Linux and on the macOS structured lane (section 9).
- The other 26 targets are **equivalent**. For 19 of them no method they can reach differs; `zip-archives`, which ran
  at 2c65, is one of them. For `journal-state`, `journal-record`, `session-record`, `capture-record`, `save-copy-intent`,
  `save-copy-receipt` and `rar5-writer` the only differences in their closure cannot run for any input of the target
  (section 8).
- The shared family keeps its 24 CPU-hour floor and both reach counters without `publication-races`: the ten equivalent
  targets hold 106,280 CPU-seconds (29.52 CPU-hours).

**Reading campaign (gate G-READ (a): the mixed-candidate audit of 469 over sources 5a12 and 1e2, with the ledger's
structured lanes at 913 and 105 and the corpus replay at 469): 2 of 9 targets EQUIVALENT, 7 NOT EQUIVALENT.**

- `cab-header` and `cab-mszip-decoder` are **equivalent** for their Linux runs (source 5a12) and for their part of the
  469 corpus replay.
- `cab-reader`, `cab-set`, `cab-test`, `cab-lzx-decoder`, `cab-lzx-tokens`, `cab-inspector` and `authenticode-signature`
  are **not equivalent**. The CAB reader, set resolver, layout, Test, LZX decoder, CAB inspector and PE certificate-table
  reader changed after 5a12 (the review fixes of 1 and 2 December, the decoder reuse of CABR-Q4, and the root guard
  work), and the signed seeds of the last two changed shape.
- The structured lanes the ledger cites, win-x64 at 913 and osx-arm64 at 105, are **not equivalent for any of the nine
  targets**: their harness oracles predate the 5a12 oracle rebase, and for seven targets the product changed too.
- **Open point 1.** Candidate 8c59's own campaign ran a complete CAB read family at e5e4, after every one of those
  fixes: 34.558 CPU-hours, every target at 2.955 CPU-hours or more, all eleven reach counters at 1,000 or more, with
  structured cab-read lanes at 8c59 and replays of its corpora at 347b on all three RIDs. Its **code is equivalent to
  N for all nine targets** (section 8.4). But its image took the cab-read seed folders from the reviewed 913 seed
  archive, and N's harness builds different seeds for five targets. So that family is fully equivalent for
  `cab-header`, `cab-set`, `cab-mszip-decoder` and `cab-lzx-decoder`, and for `cab-reader`, `cab-test`,
  `cab-lzx-tokens`, `cab-inspector` and `authenticode-signature` only in code. Citing it would cut the new read runs to
  those five targets (section 9), or to none if the seed difference is accepted. That choice is a ledger decision
  outside this review.

## 0. Commits

Every hash was resolved with `git rev-parse`; every commit is an ancestor of N (`git merge-base --is-ancestor`).

| Role | Commit | Committed |
|---|---|---|
| **N**, the 1.1.0 source (`claude/release-1-1-0`) | `4af9eee838007e291985faecd0960c67851e4949` | 2026-12-10 |
| Reading: candidate of the mixed-candidate audit | `4693358d699c43ec5b9bd63642486112479073bd` (469) | 2026-12-01 |
| Reading: tested source of eight targets (nine runs) | `5a12d00f419722797c2a8501df8cd71b93110d29` (5a12) | 2026-12-01 |
| Reading: tested source of `cab-reader` | `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c` (1e2) | 2026-12-01 |
| Reading: the Windows structured lane | `9139963aafb1d02eb913b4e3a4c66b12f89d7228` (913) | 2026-11-30 |
| Reading: the macOS structured lane's source packet | `105280f58fc93d79ec5e4a48d7849a4ce9be22e5` (105) | 2026-11-30 |
| Reading: that lane record's "current tested source" (no Core, Archives or harness change from 105) | `10f42a77a5ed1e06f399aa9d550c2e87882ae028` (10f) | 2026-11-30 |
| Writing: tested commit of the receipts | `8c59e7765e0b6683443ae964ae4805b62946b384` (8c59) | 2026-12-04 |
| Writing: image of 74 runs (every target but `zip-archives`) | `e5e4a4f476d8cf620c65c4773e82c294ecf016a7` (e5e4) | 2026-12-03 |
| Writing: image of the six `zip-archives` runs | `2c65dedc916bbd73bdcdcdd8e43b9194d5341519` (2c65) | 2026-12-04 |
| Writing: ROUTE-FINAL candidate of the last review | `347b1632e00c63f9ba6ce185e3f6d48234e857e9` (347b) | 2026-12-06 |
| Seeds only: the source named for the 8c59 image's reused seed folders | `074977cb97318c2879c212808c5a885a37be3ecd` (074) | 2026-12-01 |

The writing receipts name 8c59, but the campaign's Linux binaries were built at e5e4 and 2c65. This review compares the
build of each run's own image commit with N, so it also covers the carry from e5e4 and 2c65 to 8c59 that the 347b review
left to the campaign's own record (its note 7.7). For fuzz inputs 2c65 equals 8c59: they differ in one App file.

## 1. Method and tools

- **Worktrees.** Detached worktrees of my own, named `cabfz-<short>` in the shared worktree folder, at N, 8c59, e5e4,
  5a12, 1e2, 913 and 105, removed afterwards. The release branch and the shared checkout were only read.
- **Builds,** in each worktree, as the structured-lane runners and the fuzz image build do: `dotnet build
  src/FileCat.Archives/FileCat.Archives.csproj -c Release -p:NuGetAudit=false -p:CopyLocalLockFileAssemblies=true`, then
  the harness project, with `--disable-build-servers -m:1 -nodeReuse:false -p:UseSharedCompilation=false` and SDK
  10.0.101 as `global.json` pins it. Every build succeeded. The harness's copies of Core, Archives, Rar15 and
  SharpCompress are byte-identical to the Archives build's, the check the preparer makes. N was also built on Linux (WSL
  Ubuntu 24.04, the same SDK, from `git archive` of N): every method body and type of the five assemblies equals the
  Windows build, the third-party assemblies are byte-identical, and `deps.json` and `runtimeconfig.json` differ only in
  line endings.
- **Method bodies:** a dnlib 4.4.0 comparer of my own (the dnlib version the harness ships). It compares every method's
  attributes, opcodes, operands by name, constants, branch targets by index, exception handlers and locals, and every
  type's shape. Compiler-generated ordinals (`<M>b__12_0`, `<>c__DisplayClass5_0`, state machines, the source
  generator's file-local hash) are normalized; a reference to a generated method or type carries the hash of that
  member's own canonical body, so renumbering is ignored but a swapped or edited lambda is not. Members whose normalized
  names collide are matched as multisets.
- **Reachability per target:** a rapid-type-analysis closure over the five assemblies a fuzz process loads from the
  product and the harness (harness, Core, Archives, Rar15, SharpCompress), from each target's own entry plus every
  product member the harness binds by reflection for that target (section 5). Seed builders are not roots: seeds were
  generated and compared instead (section 7).
- **Dynamic check of the closure:** structured mutation of every target but `publication-races` on N's harness with
  the JIT's method summary on (section 5).
- **Instrumentation:** the harness's own `instrument`, `instrument-tar` and `instrument-codecs` on copies of each
  build's product assemblies, with the preparer's environment (`SHARPFUZZ_ENABLE_ON_BRANCH_CALLBACK=1` except for the
  codecs, `DOTNET_EnableDiagnostics=0`), then the same comparer with integer constants masked.
- **Seeds:** `make-worker-seeds` of each build's harness into fresh folders (twice at N), compared byte for byte, and
  for signed seeds by length, PKCS #7 blob offsets, DER tag trees and the bytes outside the blobs.
- **The release manifest tool:** built at N (`0.1.0-preview+4af9eee8…`, `FileCatSourceState` clean) and loaded by
  reflection; every per-path predicate evaluated for every path and case ID (section 10).
- Helper scripts and outputs stayed in a scratch folder outside the repository: the comparer and reachability tool,
  `intersect.py`, `compare_seeds.py`, `jitcheck.py` and the build, seed and instrumentation scripts.

## 2. Path counts

`git diff --name-only --no-renames <tested> N` (no rename detection, so a moved file is listed under both names):

| Tested commit | Paths | Added | Modified | Deleted |
|---|---:|---:|---:|---:|
| 8c59 | 2,285 | 1,747 | 537 | 1 |
| e5e4 | 2,417 | 1,872 | 544 | 1 |
| 2c65 | 2,288 | 1,748 | 539 | 1 |
| 347b | 1,599 | 1,085 | 513 | 1 |
| 5a12 | 3,491 | 2,339 | 1,150 | 2 |
| 1e2 | 3,490 | 2,339 | 1,149 | 2 |
| 469 | 2,960 | 2,279 | 679 | 2 |
| 913 | 4,047 | 2,694 | 1,351 | 2 |
| 105 | 4,094 | 2,902 | 1,190 | 2 |

The deleted paths are `src/FileCat.Core/Compare/NamePairing.cs` (every pair) and, from the reading sources,
`tests/FileCat.Core.Tests/ArchiveFolderRecoveryTests.cs`. Of these paths, the fuzz build inputs are:

| From | Core | Archives | Rar15, SharpCompress | Harness folder | Ten helpers | `TestData` | Root build files | Scripts in `eng/validation/archive-writing/` |
|---|---:|---:|---:|---:|---:|---:|---|---|
| 8c59, 2c65 | 160 | 9 | 0 | 0 | 1 (`CabSignedFixture.cs`) | 7 | `.gitattributes`, `Directory.Packages.props`, `FileCat.slnx` | `test_manifest_edit_binding.py` |
| e5e4 | 162 | 9 | 0 | 1 (`ZipTargets.cs`) | 1 | 7 | the same three | the same |
| 347b | 158 | 9 | 0 | 0 | 0 | 7 | the same three | none |
| 5a12 | 194 | 30 | 0 | 6 | 4 | 7 | the same three | `run_structured_lanes_windows.ps1`, `verify_authenticode_seed_semantics.py`, `test_manifest_edit_binding.py` |
| 1e2, 469 | 194 | 30 | 0 | 6 | 4 | 7 | the same three | 1e2: the first and last of these; 469: the last |
| 913, 105 | 196 | 30, 32 | 0 | 6, 7 | 4 | 7 | the same three | 14 and 17 scripts |

## 3. What the fuzz build reads, at N against the tested commits

- **Harness project.** At N it has 25 Compile items (`dotnet msbuild -getItem:Compile`, Release): its 15 sources and
  the ten linked `FileCat.Core.Tests` helpers. It has no ProjectReference; its HintPath references are
  `FileCat.Core.dll`, `FileCat.Archives.dll` and `FileCat.SharpCompress.dll` from the Release output, and it uses
  SharpFuzz `[2.3.0]`. `ArchiveFuzzHarness.csproj`, `packages.lock.json` and `toolchain.json` have the same blobs at 913,
  105, 5a12, 1e2, 469, e5e4, 8c59, 347b and N.
- **Harness sources.** The harness folder is the same tree (`1b821d94`) at 8c59, 2c65, 347b and N. At e5e4 only
  `ZipTargets.cs` differs; only `zip-archives` runs it, and that target ran at 2c65. From 5a12 and 1e2 six sources
  changed (`CabReadTargets.cs`, `CabSignatureTargets.cs`, `CabWriteTargets.cs`, `PublicationTargets.cs`,
  `WorkerTargets.cs`, `ZipTargets.cs`); after 1e2 the only change in `CabReadTargets.cs` is one expected status string of
  the `cab-inspector` oracle. From 913 and 105, `CabReadTargets.cs` also carries the 5a12 oracle rebase (618 changed
  lines).
- **The ten helpers** (blobs):

  | Helper | 913, 105, 5a12, 1e2, 469 | e5e4, 8c59 | 347b, N |
  |---|---|---|---|
  | `CabTestBuilder.cs` | `9b4a6b54` | `9b4a6b54` | `9b4a6b54` |
  | `CabFixtureInputs.cs` | `ed1efc23` | `ed1efc23` | `ed1efc23` |
  | `CabFixtures.cs` | `0be1d633` | `09fa1f2c` | `09fa1f2c` |
  | `CabTestParser.cs` | `66fa56e0` | `66fa56e0` | `66fa56e0` |
  | `LzxTestStream.cs` | `576dfff3` | `576dfff3` | `576dfff3` |
  | `DeflateTestBits.cs` | `627403cc` | `627403cc` | `627403cc` |
  | `CabSignedFixture.cs` | `9360de33` | `0bf234b8` | `52c11abb` |
  | `PeTestBuilder.cs` | `c48581bc` | `53bc7fba` | `53bc7fba` |
  | `CompoundFileTestWriter.cs` | `ebb6c62b` | `ebb6c62b` | `ebb6c62b` |
  | `MsiTestTableWriter.cs` | `d153aa93` (913 and 105: `2807a57d`) | `a59d551d` | `a59d551d` |

  From 8c59 to N only `CabSignedFixture.cs` changed: the fix that the 347b review pinned, used only by seed builders.
- **Fixtures read at run time.** `tests/FileCat.Core.Tests/TestData/Archives` (tree `51c93649` from 913 to 347b,
  `f898c484` at N) gains six ZIP password fixtures (`FileCat.ZipPassword.*.zip`) and a README change. The harness reads
  fixtures only by name (`CabReadTargets.Fixture` and `CabEmbeddedTargets` take CAB and package fixtures), and so do the
  seed makers (`Tar.tar.zst`, two RAR and eight 7z files). Nothing enumerates the folder.
- **Product projects.** Core, Archives, Rar15 and SharpCompress compile their own folders. Archives references Core,
  Rar15 and SharpCompress; Core references only BouncyCastle. From 8c59 to N the Core and Archives project files only add
  `InternalsVisibleTo` entries (`FileCat.Terminal`, `FileCat.Terminal.Tests`). `FileCat.Archives.Writing.csproj`, which
  the fuzz build does not build, excludes three new host files. The lock files of Core, Archives and SharpCompress have
  the same blobs from 5a12 to N.
- **Root build files.** `Directory.Build.props`, `Directory.Build.targets`, `global.json`, `NuGet.Config` and
  `.editorconfig` are unchanged from every tested commit. `Directory.Packages.props` adds three package versions
  (Terminal.Gui, Consolonia, Wcwidth) that no project of the fuzz build uses; `.gitattributes` adds rules for two license
  folders and `eng/linux/filecat-tui.1`; `FileCat.slnx` adds projects, and the harness only tests that the file exists.
- **Built outputs besides the five assemblies.** Every other file of the harness output (BouncyCastle, the four DiscUtils
  assemblies, LTRData.Extensions, SharpFuzz, SharpFuzz.Common, dnlib, `deps.json`, `runtimeconfig.json`) is
  byte-identical at e5e4, 8c59, 5a12 and N.
- **Lane, packet and seed scripts.** In `eng/validation/archive-writing/` nothing outside the harness folder changed
  from 347b to N, and from 8c59 or e5e4 only the manifest test `test_manifest_edit_binding.py`, which no lane runs. From
  5a12 also `run_structured_lanes_windows.ps1` (the build flags `--disable-build-servers -m:1`, the change the manifest
  tool pins) and the seed verifier `verify_authenticode_seed_semantics.py`. `make_session_fuzz_seeds.py`, which makes the
  seven record targets' seeds, reads nothing but its arguments and is unchanged.

## 4. Builds and method bodies

Methods per assembly: total / identical / changed / added / removed. A method counts as changed if its attributes or
its body differ after the normalization of section 1. That includes a change of the compiler's nullable annotations
alone (`NullableContextAttribute` moves when other members of a type change); the comparer marks those
attribute-only, and section 8 says where one matters.

| Pair | Core | Archives | Rar15 | SharpCompress | Harness |
|---|---|---|---|---|---|
| 8c59 → N | 36,794 / 33,725 / 392 / 2,521 / 58 | 4,885 / 4,744 / 10 / 119 / 1 | identical (34) | identical (4,905) | 1,920 / 1,916 / 4 / 0 / 0 |
| e5e4 → N | 36,794 / 33,701 / 401 / 2,536 / 58 | as 8c59 | identical | identical | 1,920 / 1,909 / 6 / 4 / 0 |
| 5a12 → N | 36,800 / 33,513 / 443 / 2,682 / 64 | 4,914 / 4,585 / 88 / 200 / 27 | identical | identical | 1,929 / 1,746 / 38 / 126 / 4 |
| 1e2 → N | as 5a12 | as 5a12 | identical | identical | 1,929 / 1,748 / 36 / 126 / 4 |
| 913 → N | 36,800 / 33,507 / 447 / 2,683 / 64 | 4,914 / 4,585 / 88 / 200 / 27 | identical | identical | 1,932 / 1,688 / 51 / 153 / 7 |
| 105 → N | as 913 | 4,914 / 4,578 / 91 / 204 / 27 | identical | identical | 1,932 / 1,687 / 52 / 153 / 7 |
| N on Windows → N on Linux | identical | identical | identical | identical | identical |

- From 8c59 the four harness differences are all in `CabSignedFixture` (its static constructor, the two lambdas of the
  extra certificates and the private `Build`), as the 347b review found; from e5e4 also `ZipTargets`.
- Archives, 8c59 → N: `ArchiveFormats.OpenShared`, `ArchiveMemberTag` (a new field), `ArchiveProvider.EnumerateAsync`,
  `GetItemRef` and `OpenReadView`, `RarArchive.DecodeRar4Name` (legacy names in the OEM code page),
  `RarReader.Open(int, …)` (the message for a locked encrypted member), `ArchiveReadPasswordRequiredException` moved to
  Core, and four new terminal hosts under `Writing/`.
- Core, 8c59 → N: differences in 218 top-level types, among them ZIP password reading (`ZipDecryption`, `ZipProvider`,
  `ZipIndex` and new streams), the job journal's held directories and copy receipts (`JobJournal`, `JournalRecovery`,
  `Job`), the edit-session store's creation and commit paths, the Unix stat layer, launch guards and terminal support.
- Assembly-level differences: the informational version (the commit), the new `InternalsVisibleTo` attributes, and a
  `System.Console` reference in Archives. Resources are identical.

## 5. Reachability per target, and its check

**Roots.** For each target: its `Exercise` entry in the harness (for the CAB read targets, the private per-target method
`CabReadTargets.Exercise` dispatches to), plus the product members the harness binds by reflection for that target:
`JobJournal.ReadBoundedLines(Stream, bool)` and `ReadRecords(IEnumerable<string>, Action)`; the
`ArchiveTransactionCollector` constructor, `Read`, `DamagedRecord` and `Snapshot`; `EditSessionStore.ParseRecord` and
`ParseCaptureRecord`; `EditSaveCopyIntent.Decode` and `EditSaveCopyRecord.Decode`; the strict TAR, 7z and RAR5 catalog
entries and the three strict wrapper streams' constructors; the crypto budget and the 7z and RAR5 password sessions; and
`RarReader.Open(List<Stream>, …)` for `rar5-writer`. The shared dispatchers (`<Main>$`, `StructuredMutation`,
`CabReadTargets.Exercise`) are not roots, because they name every target.

**Closure.** Calls, `newobj`, `ldftn` and type touches add methods and type initializers. A virtual or interface call
reaches the implementation in every constructed type below the declared member. A constructed type's overrides of
framework members (`Stream.Read`, `IAsyncStateMachine.MoveNext`, `ToString` and so on) are reachable, because the
framework calls them. A referenced value type counts as constructed. A type named by `ldtoken` or passed as a
`JsonSerializer` type argument counts as constructed with every constructor and property accessor, recursively through
its property, field, base and attribute-named types. This last rule over-approximates `typeof` lookups (see
`journal-state` in section 8.1), which is the safe direction.

**Dynamic check.** On N's harness, each target but `publication-races` (the Unix route; this host is Windows) ran
structured mutation for five seconds with `DOTNET_JitDisasmSummary=1`. The seeds were the `make-worker-seeds` folders,
`make_session_fuzz_seeds.py --platform windows` for the record targets, and fixtures and small generated archives for
the format targets. Every Core, Archives and SharpCompress method the JIT compiled, 22 to 1,921 per target, lies in
that target's static closure. An earlier version of the closure without the recursive serializer rule missed eight
members of `session-record`'s nested JSON types; that is why the rule exists. The check tests soundness on real
executions, not completeness.

**Intersection.** A method counts against a target if it differs between the two builds (changed, added or removed)
and lies in the target's closure in either build. Writing targets:

| Target | Closure at N (methods) | Reachable differences from e5e4 (the same from 8c59) |
|---|---:|---|
| `worker-frames` | 4,119 | 0 |
| `stream-faults` | 6,480 | 0 |
| `repeated-cancel` | 6,434 | 0 |
| `publication-races` | 10,706 | 148: 58 changed, 86 added, 4 removed |
| `journal-state`, `journal-record` | 1,052; 924 | 5 each, only through `typeof(JobJournal)` |
| `session-record`, `capture-record`, `save-copy-intent`, `save-copy-receipt` | 285; 103; 136; 125 | 2 each, only through `typeof(EditSessionStore)` |
| `manifest-member` | 48 | 0 |
| `tar-strict` | 155 | 0 |
| `gzip-strict`, `bzip2-strict`, `zstd-strict` | 72; 163; 619 | 0 |
| `sevenzip-strict`, `sevenzip-password` | 1,834; 1,840 | 0 |
| `rar5-strict`, `rar5-password` | 403; 409 | 0 |
| `member-keys`, `create-inputs`, `update-changes` | 6,416; 6,402; 6,415 | 0 |
| `verify-output`, `standalone-streams` | 3,748; 6,485 | 0 |
| `sevenzip-writer` | 7,153 | 0 |
| `rar5-writer` | 7,535 | 29: 2 changed in Archives, 27 added in Core |
| `zip-archives` | 6,441 | 0 from 2c65 and 8c59 (the 6 from e5e4 are e5e4's older `ZipTargets.cs`, which no `zip-archives` run used) |

Read targets:

| Target | Closure at N | From 5a12 (`cab-reader`: 1e2) | From 913 | From 105 | From e5e4 (section 8.4) |
|---|---:|---|---|---|---|
| `cab-header` | 181 | 0 | 6 (harness oracle) | 6 (harness oracle) | 0 |
| `cab-reader` | 813 | 90 | 93 | 93 | 16 |
| `cab-set` | 937 | 89 | 97 | 97 | 16 |
| `cab-mszip-decoder` | 63 | 0 | 1 (harness oracle) | 1 (harness oracle) | 0 |
| `cab-lzx-decoder` | 38 | 5 | 6 | 6 | 0 |
| `cab-lzx-tokens` | 156 | 5 | 11 | 11 | 0 |
| `cab-test` | 1,156 | 92 | 101 | 101 | 16 |
| `cab-inspector` | 357 | 25 | 29 | 29 | 18 |
| `authenticode-signature` | 544 | 19 | 25 | 25 | 18 |

## 6. Instrumentation

| Assembly | Instrumented types at 5a12 / e5e4 / 8c59 / N | Bodies that differ only in integer constants, 8c59 → N | Bodies that differ otherwise |
|---|---|---:|---|
| Core (`instrument`) | 651 / 653 / 655 / 692 | 6,348 | exactly the 392 of section 4 |
| Archives (`instrument-tar`) | 309 / 309 / 309 / 333 | 3,589 | exactly the 10 of section 4 |
| SharpCompress (`instrument-codecs`) | 315 / 315 / 315 / 315 | 0 | none (identical, location IDs included) |

- The required-type checks of the harness and the preparer pass at every build. The Core type list grows by ZIP
  password types, `ArchiveLegacyNames`, `LegacyNameEncoding`, new `MacArchiveProcess` streams and renumbered
  display classes of `ZipProvider`, `ZipIndex`, `EditSessionStore` and `JobJournal`. The Archives list grows by the four
  terminal hosts in `FileCat.Archives.Writing`.
- SharpFuzz draws location IDs from a fixed-seed generator in instrumentation order, so inserted or changed instrumented
  types shift the IDs of every later type: in Core and Archives almost every body differs in its constants. The
  constants that differ are the location IDs and the method-name strings of the OnBranch callback, whose
  compiler-generated ordinals moved; after masking them (with integer-load and branch encodings normalized), the bodies
  that still differ are exactly the uninstrumented differences of section 4. The same holds from e5e4 (6,331 and 401 in
  Core, 3,589 and 10 in Archives) and from 5a12 (6,264 and 443 in Core, 3,471 and 88 in Archives).
- So instrumentation adds no difference of its own. The shift moves libFuzzer's coverage-map slots and the method names
  in the reach reports; a new run would explore differently, but no input executes another instruction because of it.
  Every target of both campaigns is affected by the shift alike, and it is not counted against any.

## 7. Seeds

Two questions: whether N's seed builders produce what the tested commit's produced, and whether the seeds a campaign
actually ran equal what N builds. For the second, the 8c59 campaign's structured-lane evidence (in the repository)
lists each target's seed inventory, names, sizes and SHA-256, and those lanes ran the Linux image's seed archives.

- **Generated seed folders** (`make-worker-seeds`, at e5e4, 8c59 and N twice): the folders of the writing targets are
  byte-identical in all four runs: `worker-frames` 13 files, `stream-faults` 12, `repeated-cancel` 3,
  `publication-races` 181, `create-inputs` 4, `update-changes` 3, `member-keys` 18, `verify-output` 3,
  `standalone-streams` 16, `zip-archives` 12, `sevenzip-writer` 22 and `rar5-writer` 18. So are the folders of all nine
  read targets except the signed seeds (below).
- **The 8c59 image's seeds, writing targets.** Every folder that `make-worker-seeds` builds is byte-identical with N's
  output, except one file of `zip-archives`: `assess-runtime.bin` is a generation from before `2faa36681` ("Pin ZIP
  fuzz assessment seed timestamps"). Generations before that commit differ from one another only in four DOS
  timestamp fields (offsets 12, 74, 113 and 171; for example 5a12's and N's), so the image's file is the same seed with
  another clock reading. I count that as run-to-run variation, like the signed seeds' keys.
- **The 8c59 image's seeds, record targets:** byte-identical with the output of `make_session_fuzz_seeds.py` at N
  (Unix paths; `manifest.json` aside, which the lanes skip).
- **Format targets** (`tar-strict`, the three strict wrapper targets, `sevenzip-strict`, `sevenzip-password`,
  `rar5-strict`, `rar5-password`): their seed folders are fixed files in the image, made by unchanged scripts from
  fixtures that did not change.
- **Signed seeds** (`authenticode-signature` 4, `cab-inspector` 1): between e5e4, 8c59 and N they keep their length,
  blob offsets, DER tag trees and every byte outside the PKCS #7 blobs (each process makes new keys). Between 5a12 and N
  they do not: each signed seed is 32 bytes longer at N (for example `signed-cab.bin` 1,606 → 1,638 bytes), because
  `CabSignedFixture` changed after 5a12 (the root guard work).
- **Read targets from 5a12 and 1e2:** `cab-header` 17, `cab-lzx-decoder` 8, `cab-lzx-tokens` 6, `cab-mszip-decoder` 3,
  `cab-set` 5 and `cab-test` 23 files are byte-identical with N; `cab-reader`'s 18 are identical at 1e2 and N (5a12
  lacks the regression seed `empty-outside-folder.bin` that 1e2 added). The 469 audit's runs used these generated
  seeds (its report lists the same counts; the 1e2 image adds the finding's input).
- **The 8c59 image's seeds, read targets.** They are the reviewed 913 seed archive (`8cdb53da…`, the archive of the 913
  and 105 structured lanes), and they equal what 913's builder makes. Compared with N's builder: `cab-header` 17,
  `cab-set` 5, `cab-mszip-decoder` 3 and `cab-lzx-decoder` 8 files are identical; `cab-reader` lacks
  `empty-outside-folder.bin`; `cab-test` lacks `test-details-dropped.bin`; `cab-lzx-tokens` holds the seven seeds of the
  pre-rebase input format (`lzx-raw.bin`, `tokens-*.bin`) instead of N's six `grammar-*.bin`; `cab-inspector`'s
  `signed.bin` and `authenticode-signature`'s signed seeds have the old fixture's shape, and `authenticode-signature`
  holds five seeds (with `signed-blob-pe.bin`) instead of N's six (with `signed-pe-table.bin` and `signed-pe-nine.bin`).
  074's builder, which the records name as the image's seed source, makes N's unsigned read seeds, not these.

## 8. Per-target verdicts

### 8.1 `fuzz-shared` (11 targets; Linux runs at e5e4, structured lanes at 8c59)

| Target | Linux run (CPU-seconds) | Verdict |
|---|---|---|
| `worker-frames` | `worker-frames-long-e5e4-1` (10,694) | **EQUIVALENT.** No reachable method differs; seeds identical. |
| `stream-faults` | `stream-faults-long-e5e4-1` (10,697) | **EQUIVALENT.** As above. |
| `repeated-cancel` | `repeated-cancel-long-e5e4-2` (10,171) | **EQUIVALENT.** As above. |
| `publication-races` | `publication-races-long-e5e4-2` (9,080) | **NOT EQUIVALENT.** 58 reachable methods changed and 86 were added, on the route the target drives (see the verdicts above). Every input runs the changed `JobJournal.Create` and `Write`, `Job`'s constructor, the `ArchivePlan` copy and, on Linux, the changed `statx` request and `UnixStat` construction; the new conflict-review branch, the source-root recheck and the held-directory journal binding are new code in the same methods. The target can now reach the 1.1.0 journal holding and copy-receipt code (`JobJournal` and `LinuxHeldJournalDirectory`), the reviewed-source checks and the extended stat facts, none of which the campaign ran. |
| `journal-state` | `journal-state-long-e5e4-1` (10,682) | **EQUIVALENT.** `ReadBoundedLines(Stream, bool)`, `ReadRecords`, `JournalRecord` and every `ArchiveTransactionCollector` member are unchanged. The five differences in the closure (the replaced `JobJournal` instance constructor and three members of `LinuxHeldJournalDirectory`) come only from the `typeof(JobJournal)` rule: the harness uses `typeof(JobJournal)` to find the two static methods and the assembly, and never constructs a `JobJournal`. `JobJournal` has no type initializer. |
| `journal-record` | `journal-record-long-e5e4-1` (10,689) | **EQUIVALENT.** As `journal-state`. |
| `session-record` | `session-record-long-e5e4-1` (10,674) | **EQUIVALENT.** `ParseRecord` and every type it deserializes are unchanged. The two differences are new default interface members of `IFileSystemOperations` (`SupportsReviewedMoveWithParents` and `SupportsReviewedDirectoryCopy`, both `=> false`), reached only through `typeof(EditSessionStore)`; the target constructs no `EditSessionStore` and no file-system operations. |
| `capture-record` | `capture-record-long-e5e4-1` (10,684) | **EQUIVALENT.** As `session-record`. |
| `save-copy-intent` | `save-copy-intent-long-e5e4-1` (10,665) | **EQUIVALENT.** As `session-record`. |
| `save-copy-receipt` | `save-copy-receipt-long-e5e4-1` (10,663) | **EQUIVALENT.** As `session-record`. |
| `manifest-member` | `manifest-member-long-e5e4-1` (10,661) | **EQUIVALENT.** No reachable method differs. |

Family: 115,360 CPU-seconds in the receipt; 106,280 in the ten equivalent targets, above the 86,400 floor. The reach
counters `record-kind-9` (172,330) and `input-schema-4-attributes` (2,453,743) come from targets other than
`publication-races`, which keeps neither. Structured lanes at 8c59: the win-x64 shared group (10 targets, 5.355
CPU-hours, `publication-races` skipped as on every Windows pass) is equivalent; the osx-arm64 shared group (11 targets,
5.863 CPU-hours) is equivalent except for `publication-races`' own report (353.4 CPU-seconds, 5,893 calls).

### 8.2 `fuzz-affected` (16 targets; Linux runs at e5e4, `zip-archives` at 2c65; structured lanes at 8c59)

| Family | Target | Linux runs (CPU-seconds) | Verdict |
|---|---|---|---|
| tar | `tar-strict` | two runs (22,927) | **EQUIVALENT.** No reachable method differs; seeds are the image's fixed files. |
| | `member-keys` | two runs (23,862) | **EQUIVALENT.** No reachable method differs; seeds identical. |
| | `create-inputs` | two runs (23,971) | **EQUIVALENT.** As above. |
| | `update-changes` | two runs (24,217) | **EQUIVALENT.** As above. |
| | `verify-output` | two runs (24,286) | **EQUIVALENT.** As above. |
| compressed streams | `gzip-strict` | two runs (26,776) | **EQUIVALENT.** No reachable method differs. |
| | `bzip2-strict` | runs 3 and 4 (26,910) | **EQUIVALENT.** As above. |
| | `zstd-strict` | two runs (26,855) | **EQUIVALENT.** As above. |
| | `standalone-streams` | two runs (30,050) | **EQUIVALENT.** No reachable method differs; seeds identical. |
| 7z | `sevenzip-strict` | two runs (40,440) | **EQUIVALENT.** No reachable method differs. |
| | `sevenzip-password` | two runs (40,806) | **EQUIVALENT.** As above. |
| | `sevenzip-writer` | two runs (40,620) | **EQUIVALENT.** No reachable method differs; seeds identical. |
| RAR5 | `rar5-strict` | two runs (40,815) | **EQUIVALENT.** No reachable method differs. |
| | `rar5-password` | two runs (40,827) | **EQUIVALENT.** As above. |
| | `rar5-writer` | two runs (40,866) | **EQUIVALENT.** The oracle reads each stage with `RarReader`, and two of its methods changed. (1) `RarArchive.DecodeRar4Name`, with the new `ArchiveLegacyNames` and `LegacyNameEncoding` behind it, runs only when a volume starts with the RAR 4 signature and not the 8-byte RAR5 one (`RarArchive.Read`). Every stage the oracle reads first passed the fresh verifier, whose `StrictRar5Framing` refuses anything without the RAR5 signature, so no input reaches it. (2) `RarReader.Open(int, …)` changed only the message of the `InvalidDataException` it throws for an encrypted member it cannot decrypt, under the same condition; the oracle turns that exception into its failure in both builds. Seeds identical. |
| ZIP | `zip-archives` | six runs at 2c65 (120,813) | **EQUIVALENT.** 2c65's harness and product equal 8c59's, and from 8c59 no reachable method differs. Seeds: eleven identical, and the image's `assess-runtime.bin` differs from N's only in its four DOS timestamps (section 7). |

Every family keeps its floor. The structured lanes at 8c59 (tar, compressed, 7z, RAR5 and ZIP groups on win-x64 and
osx-arm64, each 4.6 CPU-hours or more) are equivalent by the same analysis.

### 8.3 Reading campaign: the 469 audit and the lanes the ledger cites

| Target | Linux runs in the 469 audit (CPU-hours) | Verdict for those runs and their part of the 469 replay | Windows lane (913) | macOS lane (105) |
|---|---|---|---|---|
| `cab-header` | `cab-header-long-read-5a12-1` (2.986) | **EQUIVALENT.** Nothing in `CabHeader`, `CabRules`, `CabNames` or `CabSignatureLocator` or in the harness's `Header` changed; seeds identical. | **NOT EQUIVALENT:** its `Header` oracle predates the 5a12 rebase. | **NOT EQUIVALENT:** the same. |
| `cab-reader` | `cab-reader-long-reader-1e2-2` (4.941) | **NOT EQUIVALENT.** 90 reachable differences: `CabReader` (`Open`, `List`, `NewCursor`, its constructor), `CabLayout`, `CabSetResolver`, `CabPhysicalRun`, `CabLogicalFolder`, `CabSetBlocks`, `CabFolderDecoder` and `CabLzxDecoder` (one decoder state reused per reader, Test run and catalog, CABR-Q4), `CabTexts`, and the harness's `Reader`, compiled against the changed run type. | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `cab-set` | `cab-set-long-read-5a12-1` (3.414) | **NOT EQUIVALENT.** As `cab-reader`, with the set walk (CABR-Q2, R-10, the set directory reader). | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `cab-mszip-decoder` | `cab-mszip-decoder-long-read-5a12-1` (2.442) | **EQUIVALENT.** `CabMszipDecoder` only gained `Reset`, which the target never calls; its constructor, `DecodeBlock` and `LastConsumed` are unchanged; seeds identical. | **NOT EQUIVALENT:** its `Mszip` oracle predates the 5a12 rebase. | **NOT EQUIVALENT:** the same. |
| `cab-lzx-decoder` | `cab-lzx-decoder-long-read-5a12-1` (3.881) | **NOT EQUIVALENT.** `CabLzxDecoder`'s constructor, `DecodeBlock`, `DecodeTokens` and `ReadHeader` changed for the reused state (window fields no longer read-only, `windowSize`, `mainCount`, `Reset`). | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `cab-lzx-tokens` | `cab-lzx-tokens-long-read-5a12-1` (3.561) | **NOT EQUIVALENT.** As `cab-lzx-decoder`. | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `cab-test` | `cab-test-long-read-5a12-2` (3.618) | **NOT EQUIVALENT.** As `cab-reader`, and `CabTester` (the Test command rows; R-05, walking folders Test cannot decode). | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `cab-inspector` | `cab-inspector-long-read-5a12-1` (2.479) | **NOT EQUIVALENT.** `CabInspector.Inspect` and `TrustStatus` (new statuses for a helper that declined to ask Windows, a new text for a non-local file), the new `Situation`, `CabTexts.ShortName`, `InspectionReport.ToText`, the harness oracle's expected status, and the signed seed (32 bytes longer). | **NOT EQUIVALENT** | **NOT EQUIVALENT** |
| `authenticode-signature` | `authenticode-signature-long-read-5a12-1` (1.793) and `-topup-read-5a12-3` (0.996) | **NOT EQUIVALENT.** `PeInspector.ReadSignature`'s certificate-table loop now stops after eight signatures or 64 examined entries (before: eight examined entries), `InspectionReport.ToText` changed, and the four signed seeds are 32 bytes longer. | **NOT EQUIVALENT** | **NOT EQUIVALENT** |

The 469 corpus replay ran 469's harness, whose product equals 5a12's and whose `CabReadTargets.cs` differs from N only in
the `cab-inspector` status string; its `cab-header` and `cab-mszip-decoder` parts are therefore equivalent, and the
others are not.

The 469 audit's own claim, that from 5a12 and 1e2 to 469 only `CabReadTargets.cs` and `WorkerTargets.cs` changed among
fuzz build inputs and that the reasons are target-specific, holds: 5a12 → 1e2 changes three harness methods
(`CabReadTargets.Reader` and its seed iterator), 1e2 → 469 only `WorkerTargets.cs` (and the scheduler flags of
`run_structured_lanes_windows.ps1`). It was a comparison with 469, not with N.

### 8.4 Supplement for open point 1: candidate 8c59's CAB read family (e5e4)

| Target | Runs (CPU-hours) | Code: reachable differences from e5e4 | Seeds the runs used, against N's builder | Verdict |
|---|---|---|---|---|
| `cab-header` | `cab-header-long-e5e4-1` (2.981) | 0 | identical (17) | **EQUIVALENT** |
| `cab-reader` | `-long-e5e4-1` and `-2` (5.383) | 16 (below) | lacks `empty-outside-folder.bin` (17 of N's 18) | **Code equivalent; seeds differ** |
| `cab-set` | `-long-e5e4-1` (3.730) | the same 16 | identical (5) | **EQUIVALENT** |
| `cab-mszip-decoder` | `-long-e5e4-1` (3.373) | 0 | identical (3) | **EQUIVALENT** |
| `cab-lzx-decoder` | `-long-e5e4-1` (4.009) | 0 | identical (8) | **EQUIVALENT** |
| `cab-lzx-tokens` | `-long-e5e4-1` and `-2` (5.387) | 0 | the seven pre-rebase seeds, none of N's six | **Code equivalent; seeds differ** |
| `cab-test` | `-long-e5e4-1` (3.367) | the same 16 | lacks `test-details-dropped.bin` (22 of N's 23) | **Code equivalent; seeds differ** |
| `cab-inspector` | `-long-e5e4-1` (3.372) | 18 (below) | `signed.bin` in the old fixture's shape | **Code equivalent in effect; seeds differ** |
| `authenticode-signature` | `-long-e5e4-1` (2.955) | 18 (below) | five old seeds against N's six; no PE-table seeds | **Code equivalent in effect; seeds differ** |

Why the code differences cannot run:

- **`cab-reader`, `cab-set`, `cab-test`:** the 16 differences are all in `UnixFiles` and `UnixStat`: 8 bodies (the
  `statx` request, `FromStatx`, `FromMacStat`, `StatHandle`, `UnixStat`'s constructor, `Equals`, `GetHashCode`,
  `PrintMembers`), 4 attribute-only and 4 added accessors. They are reached only through `SourceChangeToken.FromHandle`
  and `ReadIdentity`, which `CabReader.Open`, `Rediscover` and `CabSetResolver` call only for a volume stream that
  `is FileStream`; the other stat calls are in `CabDirectory`, behind the disk file access the targets never construct.
  The harness's `CabFuzzFiles` returns its `CountedStream`, a `MemoryStream`, for every volume.
- **`cab-inspector`:** 18 differences: `InspectionReport.ToText` and the helpers it now uses (13 added, 3 removed), and
  `UnixFiles.MountOf` (attribute-only). `ToText` now joins the lines of the new `ToLines`; the lines, their order, their
  indentation and the trimming of trailing spaces in table rows are the same, so it returns the same text for every
  report, and the harness calls it only to compare two inspections. `MountOf`'s body is unchanged and is not reached
  anyway: `CabInspector.Situation` returns `NotWindows` off Windows and, on Windows, `NotALocalFile` before asking about
  the network when there is no local path; the target's `MemoryContentSource` has none.
- **`authenticode-signature`:** `ToText` and its helpers as above, and `PeInspector.StringAttribute` (an ellipsis
  character became three dots), which runs only under a CLR header (`dirs[14].Rva != 0`); the target's PE is built by
  the harness with only the certificate-table directory set, so no input has one.

The seed differences come from the image (section 7): its read seeds are the reviewed 913 seed archive, while the
harness that ran them, and N's, build newer seeds for five targets. The fuzzed code is N's for all nine, and the family
met every floor: 34.558 CPU-hours, every target at 2.955 or more, all eleven reach counters at 1,000 or more
(`folder-cache` 1,699 and `test-decoded-only` 1,045 the lowest). But under this review's definition the seeds are fuzz
inputs, so five targets are equivalent in code only. What they lack: the regression input of the 5a12 `cab-reader`
finding, the details-dropped Test cabinet, the post-rebase token grammar seeds (the pre-rebase seeds are fed to the new
grammar as arbitrary bytes) and the PE certificate-table seeds, among them the nine-entry table for the entry bound
that changed after 5a12 and before e5e4. Whether that matters for G-READ (a) is the release worker's decision.

The campaign's own independent review (`fuzz-8c59-independent-review.md`, 4 December) found every family but ZIP
equivalent from e5e4 to 2c65. The structured cab-read lanes at 8c59 (win-x64 5.116 CPU-hours in two passes, osx-arm64
4.765) and the cab-read replays at 347b (16,413 inputs on each RID, no failure) ran the same code and the same image
seeds, and carry the same verdicts.

## 9. New runs: lanes and floors

**Writing campaign: `publication-races`.**

- **linux-x64, libFuzzer lane.** An image built from the candidate as the 8c59 campaign's was: Archives and the harness
  built, `pack_fuzz_harness.py`, `prepare_fuzz_candidate_guest.py` (clean and canary instrumentation), runs scheduled by
  `run_fuzz_candidate_campaign_guest.py` with each driver and harness pinned to one vCPU by `pin_pairs.py`, sealed by
  `seal_fuzz_candidate_guest.py` and verified on the host by `verify_fuzz_candidate_transport.py` (campaign mode, in a
  mixed-candidate listing with the ten equivalent runs). Floor: C-FUZZ-TARGET, 2 CPU-hours (7,200 CPU-seconds) for the
  target. The shared family's 24 CPU-hours (C-FUZZ-FAMILY) and its two reach counters (C-FUZZ-REACH, 1,000) are already
  met by the ten equivalent targets.
- **osx-arm64, structured lane.** A pass of the shared group with `run_structured_lanes_unix.sh` on the candidate and
  its seed archive, verified by `verify_structured_lanes.py` at the §13.6 floor of 4 CPU-hours for the RID. The verifier
  wants every folder of the group's seed archive in each pass, so the pass covers all eleven shared targets.
- **win-x64:** nothing; the Windows lanes skip the Unix publication route.
- The target's corpus belongs in the candidate's replay set, as the ROUTE-FINAL replays had it.

**Reading campaign, if G-READ (a) stays on the 469 audit:**

- **linux-x64, libFuzzer lane** (the same pipeline): new runs of `cab-reader`, `cab-set`, `cab-test`,
  `cab-lzx-decoder`, `cab-lzx-tokens`, `cab-inspector` and `authenticode-signature`. Floors: at least 2 CPU-hours each
  (C-FUZZ-TARGET) and together at least 18.572 CPU-hours, so that the family reaches 24 with the equivalent `cab-header`
  (2.986) and `cab-mszip-decoder` (2.442) (C-FUZZ-FAMILY); every reach counter at 1,000 or more (C-FUZZ-REACH):
  `folder-cache` (`cab-reader`), `set-split-joined` (`cab-set`), `test-checked`, `test-decoded-only` and `test-damaged`
  (`cab-test`), and `lzx-verbatim`, `lzx-aligned`, `lzx-uncompressed-across-frames`,
  `lzx-odd-uncompressed-at-frame-end` and `lzx-e8-changed` (`cab-lzx-tokens`). `mszip-history` (37,871) is carried by
  the equivalent `cab-mszip-decoder` run.
- **win-x64 and osx-arm64, structured lanes** (`run_structured_lanes_windows.ps1`, `run_structured_lanes_unix.sh`,
  `verify_structured_lanes.py`): a pass of the cab-read group on each RID at 4 CPU-hours, all nine targets, since no
  structured pass the ledger cites is equivalent.
- **Final corpus replay** on win-x64 and osx-arm64 (`collect_fuzz_corpora_guest.py`, `run_corpus_replay_windows.ps1`,
  `run_corpus_replay_unix.sh`, `verify_corpus_replay.py`) of the new runs' corpora; the 469 replay of the `cab-header` and
  `cab-mszip-decoder` corpora stays valid.

**Reading campaign, if G-READ (a) moves to candidate 8c59's CAB read family (section 8.4):**

- If its seed difference is not accepted: new runs of the five targets whose seeds differ, `cab-reader`, `cab-test`,
  `cab-lzx-tokens`, `cab-inspector` and `authenticode-signature`, from N's seeds, on the same Linux pipeline. Floors: at
  least 2 CPU-hours each, which also keeps the family above 24 CPU-hours with the four equivalent targets (`cab-header`
  2.981, `cab-set` 3.730, `cab-mszip-decoder` 3.373 and `cab-lzx-decoder` 4.009, 14.093 together); the reach counters
  `folder-cache`, the three Test counters and the five LZX counters at 1,000 or more from the new runs, while
  `set-split-joined` (6,508) and `mszip-history` (18,423) are carried. The structured cab-read group needs a pass on each
  RID at 4 CPU-hours (the verifier wants all nine targets in a pass), and the new corpora a replay on win-x64 and
  osx-arm64.
- If the seed difference is accepted: no new run.

A mixed listing may also combine equivalent runs of both campaigns, as the mixed-candidate audits do; the floors are the
same.

## 10. The release manifest tool's rules

The tool built at N (`CabPrelist.cs` differs from 347b's only by the clause for `docs/release/1.1.0/RELEASE_GATES.json`)
was loaded by reflection, and every per-path predicate was evaluated over the 2,285 paths from 8c59 to N for the 17 case
IDs.

| Rule, for `fuzz-shared` and `fuzz-affected` | Paths |
|---|---:|
| `EquivalentInputChange` | 895 (871 under `docs/validation/cab-archive/`, 14 release pages, 5 `eng/validation/cab-archive/` scripts and files, the tool's 3 files, `TESTS.md`, `test_manifest_edit_binding.py`) |
| `EquivalentFuzzInputChange` | 28 (App, Remote and Rendering sources and tests, Core test classes, `README.md`, `docs/CAPABILITIES.md`, the Linux package builder and its test) |
| `EquivalentRouteListingChange` | 2 (`ArchiveWriteRoutes.cs`, `ArchiveRouteEvidence.cs`: their blobs are 347b's, and the pins hold) |
| `EquivalentFuzzHelperFixChange` | 1 (`CabSignedFixture.cs`: its blob is 347b's, and the pin holds) |
| refused | **1,359** |

- Where the rules decide, they hold for this diff: every accepted path is either not a fuzz build input (sections 3 and
  5) or a pinned file whose code no target reaches (the route files) or that only seed builders use (`CabSignedFixture`,
  section 7).
- They cannot decide the rest. The refused paths include the 158 other Core sources, the 9 Archives sources, the 7
  `TestData` files, the three root build files and every App, Terminal, Platform and test path the rules do not name.
  The pinned exceptions refuse `MacArchiveProcess.cs`, `StreamTransferExecutor.cs` and `ResourceProvider.cs`, whose
  blobs changed after 347b (the safe direction). This review decides those paths by building and reading instead
  (sections 3 to 8). Of those three, only `ResourceProvider.cs` has a changed member in any target's closure (the new
  `NameFacts` property, in `publication-races`' closure, which is not equivalent anyway); the other two reach no target.
- So a 1.1.0 bundle cannot reuse the 8c59 fuzz receipts through the tool as it stands; it would need new rules or pins
  for these paths, or new receipts. That is not changed here.

## 11. Verified, inferred, not done, and open points

**Verified:**
- the commits, their ancestry, and the path lists with and without rename detection
- blob and tree identities of the harness, helpers, fixtures, build files, lock files and lane scripts
- the harness project's Compile items and references
- builds at N, 8c59, e5e4, 5a12, 1e2, 913, 105 and 074 on Windows, and at N on Linux, with identical method bodies across
  the two platforms
- the method-body comparisons, the instrumented type lists, the preparer's required-type sets and the masked comparison
  of instrumented bodies
- the per-target closures, with the dynamic JIT check for 35 targets
- the seeds: the builders' output at e5e4, 8c59, 5a12, 1e2, 913, 105, 074 and N (bytes, and DER structure for signed
  seeds); the seeds the 8c59 image ran, from the seed inventories in its structured-lane evidence; the reviewed 913 seed
  archive; and `make_session_fuzz_seeds.py`'s output at N
- the manifest tool's predicates by reflection over all paths and case IDs
- by reading: every claim of section 8 about the code a reachable difference sits in (the `FileStream` guards, the RAR
  signature dispatch and the RAR5 framing check, the encrypted-member condition, `Situation`, `ToText`, the CLR-header
  guard, the `typeof` uses, the default interface members)

**Inferred:**
- That the campaigns' own Linux builds of e5e4, 2c65, 5a12 and 1e2 equal my Windows builds of those commits apart from
  paths and MVIDs. N's Linux and Windows builds have identical bodies; the SDK is pinned and the lock files are the
  same.
- That the static closure covers every runtime path. It models calls, delegates, virtual and interface dispatch,
  framework callbacks, type initializers, `typeof` and serializer reflection and the harness's reflection entries. It
  does not model reflection by computed names; I found none on these targets' paths besides the harness's own.
- That `ToText`'s refactor returns the same text for every report, by reading both versions line by line.
- That the 8c59 image's `zip-archives` seed `assess-runtime.bin` differs from N's only in its timestamps: I have its
  hash, not its bytes, and the generator before `2faa36681` varied only those fields.

**Not done:**
- No fuzz campaign, corpus replay or xUnit test. The campaigns' corpora and transports are not in the repository.
- `publication-races` was not run in the dynamic check (Unix only).
- The sealed runs' reached-method lists were not inspected; the repository holds only their counts.

**Open points:**
1. **G-READ (a) evidence.** The 469 audit's family is equivalent for two targets and not for seven. Candidate 8c59's
   CAB read family is equivalent in code for all nine, and in seeds for four (section 8.4). Which runs the gate cites,
   and whether the seed difference of five targets is acceptable, is the release worker's and the ledger's decision;
   section 9 gives the runs each choice needs.
2. **The candidate.** N is not the candidate. When it is cut, its diff from N needs its own check of the paths this
   review relies on (the product folders, the harness, the helpers, `TestData`, the build files and the lane scripts).
3. **`publication-races`** needs the runs of section 9 before `fuzz-shared` can stand for the candidate.
4. **The manifest tool** refuses 1,359 of the 2,285 paths for both fuzz cases (section 10).
5. **Seed provenance in the records.** The 347b review and the records say the 8c59 image copied its legacy, cab-read and
   cab-write seed folders from the reviewed source-074 seed image. Its cab-read folders are in fact the 913 seed archive,
   which 074's own builder does not reproduce (section 7). This does not affect the writing receipts.
6. **Earlier notes.** The 347b review's notes on path-only acceptance (7.2 to 7.4, C.7.3, D.7.3, E.10.3) still apply.
   This diff does not depend on them: it was decided by building and reading, not by the rules.
