# FileCat CAB support: tests, fixtures, fuzzing and interoperability

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md` ("the plan"). It holds the test catalog of every
work package, the recipe of every fixture, the specification of every fuzz target, the interoperability corpus and
matrix, and the requirement tracing. The plan cites its section numbers and test class names. IDs are the plan's:
WP-… packages, D-… decisions, C-… constants, EX… experiments, CAB-… strings and codes, G-… gates, OQ-n open
questions.

Every test below is written as stated. A test that cannot be written as stated is a stop condition of its package
(plan §8): the package's ledger row becomes Failed, with the reason. A test that reports itself skipped is not
evidence: each opt-in lane names the machine that must run it. The tests of Quantum decoding (WP-Q1, WP-Q2) were
removed with that scope on 1 December 2026 (plan §10.2, OQ-1); the tests of FileCat's Quantum refusal stay.

## 1. Conventions

### 1.1 Where tests live

| Project | Kind of test | Notes |
|---|---|---|
| `tests/FileCat.Core.Tests` (xUnit v3; references `FileCat.Core`, `FileCat.Archives`) | Structures, codecs, readers, strict catalog, planner, engines, wire, provider, jobs with real worker children, Unix native backends | Fixtures are copied from `TestData/**` to the output folder and read from `AppContext.BaseDirectory/TestData/Archives`. Real workers are `ArchiveAssessmentClientTests.Child.Start(nonce, role)` (the WorkerProbe); classes that use them carry `[Collection(ArchiveWorkerIntegrationCollection.Name)]`. Scripted workers follow `ArchiveAssessmentClientTests.Scripted` |
| `tests/FileCat.App.Tests` (xUnit v3, Avalonia headless, no parallel tests) | Dialogs, commands, panels, reviews as the user meets them | Windows are opened with `AccessibilityTests.OpenMainWindow(…)` and closed with `AccessibilityTests.Close(…)`; controls are found by accessible name, buttons by text |
| `tests/FileCat.Platform.Windows.Tests` | Windows backend (`WindowsArchiveJobBackend`), attribute capture, the helper's trust mode, the trust verifier | Windows only |
| `tests/` (shared case files) | Cases compiled into more than one project | Each project lists a shared file with its own `<Compile Include="..\Name.cs" Link="Name.cs" />`; there is no wildcard |
| `eng/validation/archive-writing/ArchiveFuzzHarness` | Coverage-guided targets (§6), in the new files `CabReadTargets.cs`, `CabCodecTargets.cs`, `CabWriteTargets.cs`, `CabHostTargets.cs` (plan §7.4) | Never shipped. The harness references `FileCat.Core`, which grants it its internals, and `FileCat.Archives`, which grants them from WP-R7 on: `FileCat.Archives.csproj` gains `<InternalsVisibleTo Include="FileCat.ArchiveFuzzHarness" />` (row N11 of plan §2.4; §2.9). The CAB targets use the CAB types directly and implement `ICabFileAccess` and `ICabBlockSource`; the existing targets keep their reflection. The test-side builders below are compiled into the harness as linked source files. Every CAB target runs on files in memory and writes nothing to disk (plan §7.4) |
| `eng/validation/cab-archive/CabCorpus`, `CabLzxBenchmark`, `CabInterop` | Corpus builder, size and speed measurement, fixture builder and interoperability runner (§7.4) | Never shipped; not part of `FileCat.slnx`; each is built by its own `dotnet run --project` and has its `packages.lock.json` (plan §5.1) |

**Test-side builders and stream writers.** All are test-only, live in `tests/FileCat.Core.Tests`, are written from the
plan's appendices alone, and share no code with the product: each has its own layout, checksum and bit-writing code.
"Created by" is the package that writes the type; a later package extends it only where this file says so.

| Type | Created by | What it is | Also linked into |
|---|---|---|---|
| `CabTestBuilder` (§3.2) | WP-F1 | The cabinet builder: writes any cabinet or set byte for byte from `FORMAT.md` Part A, sound or damaged | `CabInterop`, the fuzz harness |
| `CabTestParser` | WP-F1 | Reads a cabinet's header, tables and `CFDATA` records strictly, with code of its own; `CabInterop make-fixtures` uses it to accept the `makecab` cabinets and to write their pins, so that the pins do not come from the product's parser | `CabInterop` |
| `CabFixtureInputs` (§3.1) | WP-F1 | The fixture inputs: every generated input, the same bytes on every machine | `CabInterop`, the fuzz harness |
| `CabFixtures` (§3.1, §3.2) | WP-F1; each later package adds the fixtures that its tests name first | Gives a test the committed cabinets with their pins (`FileCat.Cab.json`) and every built fixture by its name of §3, with the outcome that corpus R expects of it (§7.1, R-19) | `CabInterop`, the fuzz harness (seeds) |
| `LzxTestStream` | WP-F1 | The LZX test stream writer, described below | `CabInterop`, the fuzz harness (target `cab-lzx-tokens`) |
| `DeflateTestBits` | WP-F1 | A writer of hand-assembled deflate blocks (stored blocks, and fixed-Huffman blocks with given literals and matches), for MSZIP payloads that the runtime's deflater does not produce | The fuzz harness |
| `CabSignedFixture` (§3.6) | WP-F1 | Builds the signature area of a structurally signed cabinet with a key that exists only in the test's memory | The fuzz harness |
| `CabUiText` | WP-0A; L-B4 (localization) | Test-side reader of the cabinet texts by their IDs. A row of `UI_TEXT.md` that the tool writes gives its text through the source catalogs (`CatalogForTests.ByRef`): the messages with that ID joined with a space, the text for one when a count of 1 is asked for, and the text of a named selector member. A row outside the tool's comments gives the document's own cell: the exact first cell is the ID, the text stands in the Text/Field/Line/Format column. For running-text definitions use the **definition** in §4 (CAB-D-01) or §5 (CAB-S-08a/c/d), starting at its labelled text; join wrapped lines with one space. The largest lengths always come from the document. Limits and keys, which the catalogs hold as placeholders, get their values from a table of the helper, not from the product. Missing/duplicate canonical definitions fail. Test a plural, its singular, a text of several messages, a withdrawn ID and CAB-D-20 before using the helper as an oracle, and pin the IDs that the document holds itself. | Shared by all three test projects |
| `CabTestBlocks` | WP-R2 | An `ICabBlockSource` over the records of one CAB folder of a byte array, located by `CabTestParser`; decoder tests run on it before any reader exists. It gives each record's `CabBlockCheck` from the builder's own checksum routine by the rule of plan §5.2.2: `Matches` when the stored and the computed value are equal, `NotSupplied` when the stored value is 0 and the computed one is not, `Mismatch` otherwise | The fuzz harness |
| `CabMemoryFiles` | WP-R3 | An in-memory `ICabFileAccess` (see "In-memory files") | The fuzz harness |
| `PeTestBuilder`, `CompoundFileTestWriter` (§3.7) | WP-E1 | Write program files and compound files from `FORMAT.md` Part B | `CabInterop`, the fuzz harness |
| `CabPlanFixtures` (§5.3) | WP-W5 | Assesses a cabinet in the test process for planner tests | — |

**The LZX test stream writer.** `LzxTestStream` writes the payloads of one LZX CAB folder from `CODECS.md` §3. It has
two modes.

- *Token mode* builds valid streams from tokens. The caller gives the window exponent, the header bit and translation
  size, the size of every frame (1 to 32,768 bytes), the LZX blocks (type and size; for an uncompressed block its R0,
  R1, R2 and its bytes) and, for each verbatim or aligned offset block, its tokens: a literal byte, or a match with
  its length and either an explicit offset or a repeat index. The writer gives every tree a complete code, sends the
  trees by the run rule of `CODECS.md` §5.7, writes the tokens as §3.6 reads them, pads each frame as §3.7 says, and
  puts the padding byte of an odd uncompressed block where §3.4 says. Its code rule: with n used elements of a tree
  and k the smallest number for which 2^k is at least n, the first 2^k − n used elements in element order get the
  length k − 1 and the others the length k; a tree with one used element gives that element and the lowest other
  element the length 1; an unused tree has all lengths 0. A stream of this mode passes the decoder's code checks and
  reaches its token paths, which is what the fuzz target `cab-lzx-tokens` needs.
- *Raw mode* leaves every field to the caller: a block's type and size fields; the lengths of each tree as given,
  complete or not; the sequence of pretree operations; the number of padding bits before an uncompressed block's
  R0; a padding byte that is present, absent, or placed at the end of the earlier payload; tokens that run past a
  frame or a block; bytes after a frame. The refusal tests are built in this mode.

**In-memory files.** `CabReader`, `CabSetResolver`, `CabTester` and `EmbeddedCabinetHostReader` reach files only
through `ICabFileAccess` (plan §5.2.3): `OpenRead(path, followFinalLink)`, which returns a seekable read-only stream
of a regular file and otherwise throws `IOException` or `UnauthorizedAccessException`, and `ListNames(directory)`.
The product's `CabReader.Open(path, verifyOpened, ct)` and `EmbeddedCabinetHostReader.Open(path, verifyOpened, ct)`
pass `new CabDiskFiles(verifyOpened)`. The unit tests of the reader, of sets, of the tester and of the host reader,
and every CAB fuzz target, pass `CabMemoryFiles` through the overloads `CabReader.Open(path, files, ct)`,
`CabTester.Run(path, files, progress, ct)` and `EmbeddedCabinetHostReader.Open(path, files, ct)`, whose `files`
argument is an `ICabFileAccess`.

`CabMemoryFiles` holds one virtual directory of named files; a file is a byte array or a generated stream (its bytes
are computed when read, so a set with 128 MiB of tables costs the test no memory of its own). The directory is
case-sensitive or not, as the test chooses. `OpenRead` of a name the directory does not hold throws
`FileNotFoundException`. A test can mark a name as one that cannot be opened: `ListNames` lists it, and `OpenRead`
throws the exception the test chose, an `IOException` or an `UnauthorizedAccessException`. `CabMemoryFiles` records
every `OpenRead` (path and `followFinalLink`), every `ListNames` call, and whether each stream it handed out was
closed. Tests assert on those records ("no name outside the directory was asked for", "`ListNames` was called
once", "the stream of the third cabinet was closed"). What `CabDiskFiles` does with links, directories and special
files is tested on disk (`ArchiveOpenNoFollowTests`, §2.6, and the rows of §4.3 marked "on disk"). The host locators
take an `ICabSource` and a `HostBudget` (`EMBEDDED_AND_SIGNATURES.md` §2.2, §2.3) and run on byte arrays and
generated sources. A test that goes through `ArchiveProvider` (entering a member, capabilities, volumes) works on
files in a temporary folder, because the provider opens archives by path.

**Texts.** A test that asserts a text ID compares the complete shown string with the text of that ID,
obtained through `CabUiText`, with the placeholders filled as the test states. Where `UI_TEXT.md` gives
a rule beside a text (a portion that is left out when its number is zero, a reason or detail chosen from a list), the
test builds the expected string from the cell by that rule. This file cites IDs and
does not restate a wording. A text that appears here in quotation marks is an existing text of the application, the
name of a field or section, or a placeholder's value that `UI_TEXT.md` defines without an ID. `CabTextTests` (§2.3)
ties the members of `CabTexts` to their IDs. `CabDocumentTableTests` (`docs/design/localization/TESTS.md` §4.2) requires
that every ID of `UI_TEXT.md` has its message and that the tool's tables there are current. Numbers and sizes in a text
follow the regional format of the test (`FORMATTING.md` there).

**Platforms column.** `3`: runs in the ordinary suites on Windows, Linux and macOS. `W`: Windows only. `U`: Linux and
macOS only. A `W` or `U` test calls `Assert.Skip` with its reason on the other systems; its evidence is the run on the
named test machine. A test that needs an elevated process or root takes the assumed case of the shared scope,
`ProcessAuthorityScopes.ElevatedOrRoot(true)`, and so runs everywhere; no run is elevated.

### 1.2 Names and CI partitions

- On macOS, CI runs the Core tests in two jobs split by name (`.github/workflows/ci.yml`). The macOS leg of
  `portable-core` runs the filter `FullyQualifiedName!~SevenZip&FullyQualifiedName!~Rar&FullyQualifiedName!~ArchivePassword`;
  the job `macos-archive-core` runs `FullyQualifiedName~SevenZip|FullyQualifiedName~Rar|FullyQualifiedName~ArchivePassword`.
  WP-R3 appends `&FullyQualifiedName!~Cab` to the first and `|FullyQualifiedName~Cab` to the second (plan §8.5 item
  11), so a Core test whose fully qualified name contains `Cab` runs in `macos-archive-core`. Before WP-R3 the same
  tests run in the other job.
- Rule (D-X04): every Core test class that decodes or encodes cabinet data has `Cab` in its class name. Classes named
  `Archive…` or `Listing…` without `Cab` test shared contracts and stay in the other job. A method whose own name
  contains `cab` in a class without it also runs in the archive job; each test still runs once, because the two
  filters are complements.
- App tests are split by `eng/validation/Get-AppCiShardFilter.ps1` (terms `Find`, `Compare`, `Edit`, `Archive`,
  `Analysis`, `QuickView`, `Icon`, `Metadata`); no change.
- Preserve the existing archive/ordinary floors of 100/1,000. WP-R3 uses the §1.3 case inventory in both macOS jobs. Check actual CAB case membership, partition and applicable results, including each required theory variant. Ordinary CI may skip an opt-in qualification case. Its named gate requires a passing receipt from its designated machine with that condition exercised. An optional owner-supplied lane (§3.5) carries no gate credit. WP-R7 and WP-X2 reconcile the inventory with this catalog. See main §8.5 item 11.
- Method names are sentences in snake case, as in the repository.

### 1.3 How tests are run

- Build: `dotnet build FileCat.slnx -c Release -nodeReuse:false`, without warnings (plan §8).
- One class: build its project and start the built test assembly:
  `dotnet tests/FileCat.Core.Tests/bin/Release/net10.0/FileCat.Core.Tests.dll -class FileCat.Core.Tests.CabReaderTests -noLogo`.
  One method: the same with `-method FileCat.Core.Tests.CabReaderTests.<method>`. `-showLiveOutput` shows output while
  it runs. The same switches apply to `FileCat.App.Tests.dll` and `FileCat.Platform.Windows.Tests.dll`.
- App tests and Windows platform tests run unelevated. From an elevated shell they are started with
  `eng/validation/run-medium-integrity-test.ps1 -Project <project> -LogFileName <name>.trx -Filter "<filter>"`.
- On the test machines, sealed runs use `eng/validation/archive-writing/run_windows_test_packet.ps1` and
  `run_unix_test_packet.sh` with a shard entry `PATH.csproj#ClassA+ClassB`; the runner's rules apply (one tester per
  machine, 10 GiB free, never `parallel:on` on the Windows test machine).
- The three tools are run by the commands of plan §8 (`CabCorpus`, `CabLzxBenchmark`, `CabInterop`); §7.4 lists every
  form of `CabInterop`. `CabLzxBenchmark` and `CabInterop make-fixtures` run `makecab.exe` and therefore run on the
  Windows test machine.
- **Branches (D-X08).** A package's tests are written and run on the package's branch `cab/<package id>`, which is
  one pull request into its stage branch (`cab/read`, `cab/embedded`, `cab/signature`, `cab/write`);
  WP-0A, WP-L0 and WP-F1 are pull requests into `main`. Follow main §8 for dependency ancestry, incorporation of the released reader before any extra/write merge, `full-ci` on code and validation PRs, and transfer of still-valid evidence to the integration candidate.
- **Records.** For a package run, select the classes listed for that package in each affected test project. For a
  full gate, use the complete project suites required below. Keep the original TRX, logs, `summary.json` and
  status in the machine's sealed run. The existing summary has suite counts, exit codes and failed names. It
  cannot identify a successful case or tell which theory row was skipped. Use the following receipt for xUnit
  evidence. A package with no xUnit work records its specified tool output or review.

**xUnit receipt (WP-0A).** Add `eng/validation/cab-archive/check-test-run.py` and its checked-in
`test-cases.json` inventory. Each package extends the inventory for its named cases. Give each fact or required
theory row a stable public case ID. Pin its project, full class, method and, for a theory, the exact adapter
display name for that synthetic variant. Pin the applicable RIDs, owning package and qualifying lanes. The
inventory distinguishes ordinary tests, required opt-in cases (named gate and prerequisite from §1.4), and
explicitly optional machine-local observations. For a required conditional check inside a generally passing test
(for example the full-corpus limb of an encoder test), make that limb a separately reported fact or theory row
which skips when its input is absent. Passing its small-input sibling gives no credit for the gated limb.

The checker runs on the test machine against the just-finished results. Match each TRX
`UnitTestResult.testId` to `UnitTest.id` and its `TestMethod.className/name` within that project. Match a theory's
`UnitTestResult.testName` to its pinned variant as well. Require the intended project/shard selection from the
actual runner invocation, successful exit codes, a TRX for each expected shard, reconciled counts and a successful
runner status. CI uses the executed job's selection, exit status and TRX. Refuse a missing, duplicate, ambiguous or
wrong-shard case and a failed result. Require `Passed` for each applicable required case in its qualifying lane.
A skip outside that lane is recorded as `NotExecuted`. The native lane, scale lane or corpus lane supplies its own
passing evidence. Keep the package's run and any later repeat identifiable separately.

Write UTF-8 JSON with `schema="filecat-cab-test-run/1"`, `lane` (package, gate or CI-shard ID),
`rid`, `testedCommit`, `testedTree`, `sourcePacketSha256`, `inventorySha256` and `suites[]`. Verify a sealed
packet's tree equals the tested commit's Git tree and its SHA-256 equals the packet digest accepted by the runner.
For CI on a clean checkout record the checked-out commit and tree, with `sourcePacketSha256=null`. Each suite
carries `project`, `selection` (`full` or a checked-in shard ID naming its exact filter), `assemblySha256`,
`trxSha256`, `exitCode`, `total`, `passed`, `skipped`, `failed` and `cases[]` of
`{caseId,outcome}` for the inventory cases it ran. Each digest is lowercase hex SHA-256 of the named bytes.
Verify `inventorySha256` against the checked-in inventory of the tested tree. Run the checker with the finished
run folder, that inventory, expected lane/RID, producer commit/tree and packet digest (the clean CI job provides
its checkout instead), and an output file. It exits nonzero on a mismatch. The machine that produced the sealed
run attests these facts. The retained TRX digest lets an authorized verifier reproduce the receipt from that run.
Sort suites by project/selection and cases by ID. Emit only allowlisted identifiers and these fields.
Raw display names, failure output, machine/account names and paths stay in the sealed run. A second invocation on
the same inputs must reproduce the same receipt bytes. The ledger records its hash and tested commit. Store package
receipts at `docs/validation/cab-archive/runs/<package id>-<rid>.json`; preserve earlier receipts referenced by a
gate when recording a rerun.

G-READ (d) requires complete Core and App on win-x64, linux-x64 and osx-arm64, plus Windows platform tests on
win-x64. The Unix native platform tests live in Core. G-WRITE (e) and G-REQUAL also require complete Remote and
Rendering on all three. Full runs use unfiltered test projects or the exact disjoint, exhaustive CI partitions
whose receipts cover the same project, RID, commit and matching build inputs. Mandatory opt-in cases run on their
named test machine. A focused package receipt supports the cases it actually ran. It can also satisfy a gate
condition only when its actual project selections, cases, platform, opt-ins and tested inputs meet the whole
condition under main §§7.5–9. A class-filtered run cannot supply a full-suite receipt. Gate records under
`CABR-<rid>`, `CABW-suites` and the route bundles cite the applicable receipts by SHA-256.

### 1.4 Opt-in environment variables

| Variable | Used by | Effect |
|---|---|---|
| `FILECAT_ARCHIVE_SCALE=1` | `ArchiveWriterScaleTests`; `CabSetTests.A_set_at_its_entry_budget_is_listed_found_and_tested_as_far_as_it_was_read` | Runs the member-limit measurements (existing variable) |
| `FILECAT_ARCHIVE_FUZZ_ROUNDS`, `_START`, `_FORMAT`, `_DIR`, `_ALLOC_MB`, `_KEEP` | `ArchiveFuzzTests` | Rounds (default 100), first round, one row only, folder for damaged copies, allocation budget in MiB (default 512), folder that keeps a failing round's bytes (existing) |
| `FILECAT_INSPECT_FUZZ_ROUNDS`, `_START`, `_FORMAT` | `InspectorFuzzTests` | The same for inspectors (default 200 rounds; existing) |
| `FILECAT_ARCHIVE_TXF_NATIVE=1`, `FILECAT_ARCHIVE_APP_ASSETS`, `FILECAT_ARCHIVE_PACKAGE_ROUTE=1` | Windows real-worker lanes | Existing |
| `FILECAT_ARCHIVE_LINUX_NATIVE=1`, `FILECAT_ARCHIVE_LINUX_APP`; `FILECAT_ARCHIVE_MAC_NATIVE=1`, `FILECAT_ARCHIVE_MAC_APP` | Linux and macOS real-worker lanes | Existing |
| `FILECAT_PROFILE_V2_EXPORT_ROOT` | `ArchiveWriteProfileV2Tests`, `ArchiveCabProfileTests` | Exports profile vectors for `verify_profile_contracts.py` (existing; §5.1) |
| `FILECAT_CAB_FDI=1` | `CabTestBuilderTests`, `CabFdiAcceptanceTests` | New. On the Windows test machine: runs `expand.exe` and `extrac32.exe` as black boxes on temporary files |
| `FILECAT_CAB_CORPUS_DIR` | `CabLzxEncoderTests`, `CabBudgetMeasurementTests` | New. Folder that holds the corpus files of `CODECS.md` §7.1; a test refuses a file whose hash differs from `CORPUS.json` |
| `FILECAT_CAB_LOCAL_DIR` | `CabLocalLaneTests` | New. Machine-local folder of owner-supplied cabinets (§3.5) |
| `FILECAT_CAB_SYSTEM_SIGNED=1` | `CabAuthenticodeDigestTests`, `CabinetTrustTests` | New. Reads Windows' own cabinets in place (§3.5, §3.6) |
| `FILECAT_CAB_SIGNTOOL` | `CabSigntoolLaneTests` | New. Full path of `signtool.exe` for the digest-signing lane (§3.6) |
| `FILECAT_CAB_IEXPRESS=1` | `CabLocalLaneTests` | New. Builds an IExpress package in a temporary folder (§3.5) |
| `FILECAT_TEST_FAT_DRIVE` | `CabFatVolumeTests`, `FatDriveRecordTests` | Existing. On Windows: the root of a writable FAT32 drive (`CabFatVolumeTests` also takes exFAT) |
| `FILECAT_TEST_EFS=1` | `CabEfsTests` | Existing. On a disposable Windows NTFS fixture with EFS enabled: encrypts the tests' cabinets |
| `FILECAT_TEST_REMOTE_FOLDER` | `CabinetTrustVerifierTests` | New. On Windows: a writable folder on a disposable network share (`\\server\share\folder`), opened through a local directory symbolic link (§2.14) |
| `FILECAT_EDIT_LIVE_SMB` | `WindowsArchiveEfsEditTests` | Existing. On Windows: a folder of a disposable SMB share, given as a UNC path, that a member's saved copy is published into |
| `FILECAT_CAB_TRUST_SANDBOX_INPUT`; `_CABS`, `_CATALOG_FILES`, `_PROGRAMS`, `_OUT`, `_GUARD_ONLY=1` | `CabinetTrustTests` | New. The Windows Sandbox trust lane (`eng/validation/cab-archive/trust-sandbox`): the folder its inputs are written to; in a stage, the cabinets, catalog-listed files or signed programs to check (separated by `;`) and the output file; `_GUARD_ONLY=1` builds the guard's chains only |
| `FILECAT_CAB_GUARD_SURVEY`, `FILECAT_CAB_GUARD_SURVEY_OUT` | `CabinetTrustTests` | New. A file that lists signed files, one per line, and the output file of the guard's survey over them (an optional observation) |

### 1.5 The plan's open questions

This file is written for the defaults of plan §10.2. Under an alternative, exactly this changes in the tests:

| Question | Alternative | Change to this file |
|---|---|---|
| OQ-1 | Answered on 1 December 2026: Quantum is dropped | WP-Q1, WP-Q2, their fixtures and G-QTM are removed. The ordinary stages keep using opaque method-2 bytes to exercise CAB-E-QTM-NONE, CAB-T-05 and whole-cabinet CAB-RO-18, taking nothing from the withdrawn algorithm |
| OQ-2 | Extraction on Windows applies read-only, hidden and system | In §4.1, `Copying_members_out_gives_bytes_and_times_and_applies_no_attribute` is replaced on Windows by an assertion that the three attributes are applied through the open handle after the time is set, and stays as it is on Linux and macOS; the row "Hidden-file filter" expects the stored bits in `Attributes`; the class `CabExtractionAttributesTests` and the regression tests of the shared extraction executor are written in WP-R3; the extraction confirmation's added line gets a test in `CabBrowsingUiTests`; the test of CAB-P-03 (§5.6) expects the text without the sentence the plan removes |
| OQ-3 | A change re-encodes at level 2 | Every `ForCab(Preserve, level: 3)` of §2 and §5 becomes level 2, with the profile values `[10, 2, 2, 0, 255, 0, …]`; `Only_the_combinations_of_the_validation_table_are_profiles` (§5.1) allows `Preserve` with level 2 and refuses level 3; the `ExtraCpu` expectations for re-encoded bytes use C-LZX-CPU-NORMAL; `CabRewriteEngineTests.A_touched_CAB_folder_keeps_method_and_window_and_is_decoded_once` compares with the encoder at level 2; matrix W states level 2 for its re-encoded rows |
| OQ-4 | Another release assignment | Nothing but the version in the validator command of §2.31 |
| OQ-5 | Optional information before publishing a separate member copy | If adopted, add a `CabSignedChangeUiTests` row before `CaptureSaveCopy` for the exact title/text of §10.2, Cancel and Proceed, and an unavailable source with unknown signature state. Keep all fresh-name, alias and collision tests under either policy |
| OQ-6 | Moot since OQ-1 removed Quantum (1 December 2026) | No Quantum encoder or fixture is written |
| OQ-7 | 32-bit code is wanted in the corpus too | Keep the frozen six `items` and require the separately pinned C7 in `x86Contingency`. `FILECAT_CAB_CORPUS_DIR` supplies all seven bytesets; both the determinism limbs and G-LZX-1 through G-LZX-5 use the seven-item scope, including all nine speed inputs and each one-file result. Changing from the default runs the checks affected by the additional item |
| OQ-8 | The user can choose the reading of names without a UTF-8 mark | A package after WP-R3 adds `CabNamesCodePageTests` (the ten tables of 128 characters, each pinned) and `CabNameEncodingCommandTests` (the command, its choices, the navigation to the same path with the chosen session text). `ArchiveKindCoverageTests.A_session_names_a_kind_only_by_its_exact_defined_name` gains rows: `Cab;names=1250` is `Cab`; the suffix on any other kind, an unknown number and `Cab;names=` fall back to the file name. `CabNamesTests` passes the table of the reading to `Decode`. The read-only tests of §5.4 gain the new text for a cabinet opened with another reading; the tests of CAB-N-03 expect the added sentence |
| OQ-9 | An edited file takes the working copy's attributes | `ArchiveInputAttributesCaptureTests.An_owned_edit_input_carries_no_DosAttributes` (§2.16) is replaced by an assertion that both supported edit-store versions carry the working copy's attributes like any capture; the rows of §2.25 and §5.3 for a replaced file whose input has none, and the expectation of §5.6 that a commit keeps the old entry's bits, are removed |

## 2. Test catalog by work package

One subsection per work package of plan §8 (34 packages). The subsections 2.1 to 2.32 keep the numbers they had; WP-F1
and WP-X4 are 2.33 and 2.34. The order of work is the plan's: WP-0A, WP-L0 and WP-F1 first.

Fixture names: `M:…` made with `makecab` (§3.1), `B:…` and `R:…` built by `CabTestBuilder` (§3.2), `S:…` signed (§3.6), `H:…` host files (§3.7), `P:…` planner sources (§5.3). Projects: Core = `tests/FileCat.Core.Tests`, App =
`tests/FileCat.App.Tests`, Win = `tests/FileCat.Platform.Windows.Tests`. Platforms are `3` unless a row says otherwise.
A row's "Asserts" cell says what the test sets up, where the fixture column does not say it all, and what it
asserts.

### 2.1 WP-0A

`ArchiveKindCoverageTests` and `ArchiveWriteFormatCoverageTests` exist in Core and in App with the same class and
method names; each half calls the sites its project can reach. `Every_kind_has_an_explicit_arm` and
`Every_format_has_an_explicit_arm` loop over `Enum.GetValues` of the enum and over the value cast from 999, and apply
this table. The test fails when a defined value does not give the outcome that the table lists for it at that
package, or when 999 does not throw (or, for `KindOf`, is accepted). Where the CAB code of a site arrives in a later
package, WP-0A adds the explicit `Cab` arm with a throwing or refusing body (rows A06, C02 to C05 and C14), so that
from WP-0A on no defined value is served by a default arm that returns a result (plan §2.4, "One test per enum"); a
default arm that throws still serves `Cab` at rows C44, C49 and A18 to A20 until the package of the row, and this
table lists that outcome. Such a row states the
outcome for `Cab` from WP-0A and from the later package; the later package changes the expectation in the same
method, in the commit that replaces the arm's body. A row marked with a later package needs a profile, a plan or a
worker branch that exists only from that package on: the package adds the row's `Cab` case then.

| Row of plan §2.4 | Site and how the test reaches it | Defined values | 999 |
|---|---|---|---|
| A05 | `ArchiveFormats.Describe(kind)` | The twelve existing texts unchanged; `Cab` CAB-D-20; `EmbeddedCabinets` CAB-D-22 | `ArgumentOutOfRangeException` |
| A06 | `ArchiveFormats.Open(path, kind, name, null)` on a file of 64 zero bytes | No existing kind gives the exception of the last arm; `DiscImage`, which the last arm served before, gives its own "This is not an ISO 9660 or UDF disc image.". `Cab`: from WP-0A its explicit arm throws `InvalidDataException` "This file is not in an archive format FileCat reads."; from WP-R3 CAB-E-NOTCAB with the detail for a missing signature. `EmbeddedCabinets`: from WP-0A its explicit arm throws the same exception; from WP-E2 CAB-H-01 with the file's name | `InvalidDataException` "This file is not in an archive format FileCat reads." |
| A12, A25 | `ArchiveFormats.KindOf(name of the value, "x.bin")` | Returns the value | `KindOf("999", "x.bin")` is null; `KindOf("999", "x.7z")` is `SevenZip` |
| A21 | `ArchiveProvider.HasPasswordPreparation` on a location whose session is the value's name | True for `Rar` and `SevenZip` only | False for session "999" |
| P10 (App) | The delegate `services.Archives.PreparePasswordNavigation` on a location whose session is the value's name, with dialogs absent | `Rar`, `SevenZip`: no `NotSupportedException` (the call ends as it does today for a missing file); every other kind: `NotSupportedException` | `NotSupportedException` |
| C02 to C05 | `new ArchiveWriteProfile(format)` and `new ArchiveWriteProfile(format, version: 2)` without options | Version 1: 0 to 8 give a version-1 profile of 16 bytes; `Rar5` and `Cab` throw `ArchiveWriteException` with `InvalidRequest`. Version 2 without options: every format throws `InvalidRequest`; for `Cab` the refusal comes from its explicit arm, which returns false from WP-0A until WP-W1. From WP-W1 the arm has its rule: `ForCab(Lzx, 21, 2)` is a profile, and §5.1 tests every combination | `InvalidRequest` |
| C57, C58 | `ArchiveWriteMessages.ForUser(new ArchiveWriteException(UnsupportedFeature, "x"), format, ArchiveJobPhase.ReadingArchive)` | Starts "This TAR " (four formats), "This 7z archive ", "This RAR archive ", "This ZIP ", "This compressed file " (three), and for `Cab` "This " followed by CAB-D-23; with a null format "This archive " (unchanged) | `ArgumentOutOfRangeException` |
| C14 (WP-W5 for the `Cab` arm) | `ArchiveCapturedInputs.CreatePlan` through the existing helper `WorkflowCreationPlan` for one valid profile of each format | The planner type is the format's own (the TAR planner for the four TAR formats only). `Cab`: no profile exists until WP-W1, so the case starts there; from WP-W1 until WP-W5 the explicit `Cab` arm, which WP-0A added, throws the `InvalidRequest` exception of `Invalid()`; from WP-W5 the planner is `ArchiveCabTransformPlan` | Not constructible: the profile constructor refuses 999 (row C02) |
| C52, C53 (WP-W3 for the `Cab` arm) | `ArchiveVerificationClient.VerifyAsync` with an expectation of each format and a scripted worker that is never started | No defined format reaches the final `else throw`; each fails or passes in its own features check. `Cab`: the case starts with WP-W1, when a profile exists; until WP-W3 the allowlist refuses it with the existing `UnsupportedFeature` text "This archive verification profile has not been implemented."; from WP-W3 it reaches `ArchiveCabFeatures.Validate` | Not constructible |
| W01, W03, W07 (WP-W3 and WP-W6 for the `Cab` branches) | A real worker child per role (`archive-assess-v2`, `archive-transform-v2`) and format, given an empty source | For the ten existing formats the refusal is the format's own (`InvalidArchive` or the format's text), never a text that ends in "has not been implemented.". `Cab`: the case starts with WP-W1. The assessment worker's allowlist refuses it with "This worker profile has not been implemented." until WP-W3, from which the refusal is the strict catalog's `InvalidArchive`. The transform request with format 10 is refused by `ReadRequest` with `ProtocolViolation` until WP-W6 (row C48), from which the worker's `Cab` branch answers | Not constructible |
| C11, C41 to C43 (WP-W1) | `CabBudgetTests` (§2.15) | — | — |
| C44, C49 | `ArchiveTransformWire.MinimumOutputLength(format)` | Ten existing values unchanged (1024, 20, 14, 9, 24, 32, 20, 14, 9, 22); `Cab` throws until WP-W1, then 36 | `ProtocolViolation` |
| C46 (WP-W5) | `ArchiveTransformWire.OutputBound(plan)` for one plan of each planner type | No planner type reaches the default arm; from WP-W5 a CAB plan gives `ArchiveCabTransformPlan.OutputBound` | — |
| C48 (WP-W6) | `CabWorkerPipelineTests.A_request_with_format_10_passes_the_allowlist_and_one_with_11_does_not` (§2.25) | — | — |
| A18 to A20, P11, P13 (WP-W7; P13 in App) | `ReaderKind(format)`; `CommitNativeArchiveSessionAsync` with a session record of each format | The nine existing arms map to their kinds. `Cab`: until WP-W7 the `NotSupportedException` of the last arm, which throws for it as for 999; from WP-W7 `ArchiveKind.Cab` | `NotSupportedException` "This archive edit profile is unavailable." |
| C19, C20, C70, C72, P01, P05 (WP-W7) | The allowlists of `ArchiveJournaledSnapshotPreparation`, `ArchiveNativeJobBackend`, `EditSessionRecord.HasValidShape`, `AppServices.QualificationBackends` and `ArchiveCleanupReview.CommonScope` | Each admits its existing formats. `Cab`: refused by each list until WP-W7, as any format the list does not name; admitted from WP-W7. No other new value is admitted | Refused as before |
| P30, P34 (App, WP-W8) | `ArchiveCreationFormat.DefaultProfile` and the dialog's `Selection` for every entry of `ArchiveCreationFormat.All` | Each entry yields a valid profile of its own format; `Cab` yields `ForCab(Lzx, 21, 2)` | — |
| E01, E02 | The release-manifest tool's `Profiles` (a tool run, below) | WP-0A: `Cab` gives no profile and is skipped; WP-W1: `ForCab(Lzx, 21, 2)` | Throws |

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `ArchiveKindCoverageTests` (Core, App) | `Every_kind_has_an_explicit_arm` | The table above | 64 zero bytes |
| `ArchiveKindCoverageTests` (Core) | `A_session_names_a_kind_only_by_its_exact_defined_name` | Accept `Cab`, `EmbeddedCabinets` and each existing exact name. Reject case variants, whitespace, numeric/negative values, comma lists, `Zip`, empty and null, then use `ByName`. Rename a known TAR to `x.bin`: forcing `Tar` reproduces `x.tar`, while invalid sessions behave exactly like no session. Run through `GetIndex`, `TryGetWriteTarget`, `HasPasswordPreparation` and the App navigation seam. ZIP has its own provider. | Existing TAR fixture |
| | `The_persisted_names_keep_their_order_and_the_two_new_ones_come_last` | `Enum.GetNames<ArchiveKind>()` equals the twelve existing names in today's order followed by `Cab`, `EmbeddedCabinets` (values 12 and 13) | — |
| | `Open_takes_a_token_and_the_existing_arms_ignore_it` | `ArchiveFormats.Open(path, kind, name, null, ct)` with a cancelled token opens one fixture of each of the twelve existing kinds exactly as without the token | the existing fixtures of `ArchiveFormatTests` |
| `ArchiveWriteFormatCoverageTests` (Core, App from WP-W7) | `Every_format_has_an_explicit_arm` | The table above | — |
| `ArchiveWriteFormatCoverageTests` (Core) | `The_wire_numbers_are_fixed_and_Cab_is_10` | `Zip` 0 to `Rar5` 9 unchanged; `(int)ArchiveWriteFormat.Cab == 10` | — |
| | `Cab_has_no_version_1_profile` | `new ArchiveWriteProfile(ArchiveWriteFormat.Cab)` and the same with levels 1 to 3 throw `InvalidRequest`; 16 bytes `[10, 1, 0, 8388608]` are refused by `ArchiveWriteProfileEncoding.Decode` | — |

Tool run: the existing check `eng/validation/archive-writing/test_manifest_edit_binding.py`, started by its own command
(`python -I -X utf8 -m unittest discover -s eng/validation/archive-writing -p "test_manifest_edit_binding.py" -v`),
builds `eng/ArchiveReleaseManifest` from the checkout and runs it. It passes on the WP-0A commit, and the manifest of
its accepting case lists no `Cab` profile (plan §2.4, E01).
Test `check-test-run.py` against two synthetic TRX suites sharing a method name in different projects. Give a theory
two distinct required rows and keep aggregate counts constant while replacing one with a duplicate, a skip or a
different argument. Each substitution fails in the qualifying lane. A valid skip in ordinary CI still requires
the matching opt-in lane. Reject an unmatched test ID, absent shard, nonzero exit, wrong source packet and a focused
run offered as a full gate. The accepted fixture reproduces identical receipt bytes and exposes only the §1.3 fields.
The package creates the ledger `docs/validation/cab-archive/IMPLEMENTATION_STATUS.md` with the rows, columns and
initial statuses of plan §9: one row per requirement of §11, 34 package rows in the order of plan §8, the gate
condition rows, the route rows and OQ-1 to OQ-9; every row Planned, except WP-Q1, WP-Q2, the Quantum requirements and
gate G-QTM, which are Removed (OQ-1, 1 December 2026). No test reads the ledger. Existing tests that WP-0A changes are in §9.

### 2.2 WP-L0

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabCorpusTests` (Core) | `Corpus_record_is_unchanged` | The SHA-256 of `docs/validation/cab-archive/CORPUS.json` (found by walking up from the test folder to `FileCat.slnx`), taken over its bytes with every CR LF replaced by LF, equals the constant written into the test when WP-L0 commits the file | `CORPUS.json` |
| | `Corpus_record_names_the_items_of_the_plan` | The record has the layout of `CODECS.md` §7.2: `items` holds exactly C1 to C6 with the file names, lengths and SHA-256 values of `CODECS.md` §7.1; `commit` is `1ec1207f5fe26d10be806a4896ab0cad49ff0af5`; `sdk` is "10.0.101"; `c3Command` is the list of the recipe's lines with the placeholders `<export>` and `<out>`. Check the OQ-7 ledger disposition: the optional `x86Contingency` object must exist unless six was confirmed before freeze. When present, independently verify C7's `win-x86` command, PE I386/ReadyToRun identity, bytes and SHA-256 | `CORPUS.json` |

Tool run (the package's evidence, on the Windows test machine): the `CabCorpus` command of plan §8 with `--record`
builds the six files and the §7.2 contingency when required into an owned folder, exits 0 and prints the frozen hashes; a hash that differs
is the package's stop condition. Without `--record` the same command only verifies the hashes of an existing folder.
WP-L0 does not depend on WP-F1: the tool has its own generators. That the shared fixture generator agrees with the
corpus item C6 is asserted in §2.33.

### 2.3 WP-R1

**`CabConstantsTests`** (Core). `Constants_have_the_planned_values` has one assertion per row of this table, labelled
with the ID. WP-R1 creates the class with the rows it owns; each later package adds its rows in the same method. The
asserted member is the one plan §6 names in "Declared in"; its declaration carries the ID in a comment. "Behavior
test" is the test that exercises the limit itself; a class followed by a section is specified there.

| ID | Asserted member and value | Added by | Behavior test |
|---|---|---|---|
| C-CAB-HEADER | `CabFormat.HeaderBytes` = 36 | WP-R1 | `CabHeaderTests.A_36_byte_cabinet_has_no_CAB_folders_and_no_files` |
| C-CAB-MAX | `CabFormat.MaxCabinetBytes` = 0x7FFFFFFF | WP-R1 | `ArchiveCabTransformPlanTests` (§5.5, CAB-OP-04); `CabArchiveWriterTests.Complete_refuses_a_length_above_the_maximum` |
| C-CAB-FOLDER-MAX | `CabFormat.MaxFolderBytes` = 0x7FFF8000 | WP-R1 | `ArchiveCabTransformPlanTests` (§5.5, CAB-OP-03 and CAB-OP-11) |
| C-CAB-FILES | `CabFormat.MaxFiles` = 65,535 | WP-R1 | `ArchiveCabTransformPlanTests` (§5.5, CAB-OP-01) |
| C-CAB-FOLDERS-WRITE | `CabFormat.MaxWritableFolders` = 1,024 | WP-R1 | `CabRulesTests.Each_header_level_fixture_names_exactly_its_rule_and_place` (`R:ro07`; 1,024 CAB folders have no finding); `StrictCabCatalogTests` (§5.2) |
| C-CAB-NAME | `CabFormat.MaxNameBytes` = 255 | WP-R1 | `CabNamesTests.A_name_of_255_bytes_encodes_and_one_of_256_does_not` |
| C-CAB-FRAME | `CabFormat.FrameBytes` = 32,768 | WP-R1 | `CabFolderDecoderTests.A_block_of_zero_or_more_than_32768_bytes_is_damage` |
| C-CAB-BLOCK-STORED | `CabFormat.MaxStoredBlock` = 32,768 | WP-R1 | `CabRulesTests.Blocks_at_the_FDI_limit_pass_and_one_byte_more_is_OversizedBlock`; `StrictCabCatalogTests` (§5.2) |
| C-CAB-BLOCK-MSZIP | `CabFormat.MaxMszipBlock` = 32,780 | WP-R1 | The same two |
| C-CAB-BLOCK-LZX | `CabFormat.MaxLzxBlock` = 38,912 | WP-R1 | The same two |
| C-CAB-BLOCK-QTM | `CabFormat.MaxQuantumBlock` = 43,008 | WP-R1 | The same two |
| C-CAB-BLOCK-READ | `CabFormat.MaxReadBlock` = 65,535 | WP-R1 | `CabFolderDecoderTests.A_payload_of_65535_bytes_is_accepted`; `CabSetTests.A_joined_payload_above_65535_bytes_is_damage` |
| C-CAB-CSUM | `CabChecksum.Compute`: asserted by its vectors, not by a number | WP-R1 | `CabChecksumTests` |
| C-CAB-RESERVE-MAX | `CabFormat.MaxHeaderReserve` = 60,000; `MaxFolderReserve` = 255; `MaxDataReserve` = 255 | WP-R1 | `CabHeaderTests.Reserves_of_any_size_that_fits_are_read_and_60001_is_a_strict_refusal` |
| C-CAB-READ-BUFFER | `CabFormat.ReadBufferBytes` = 65,524, and equal to `ArchiveIoAuthority.MaximumReadBytes` | WP-R1 | `CabHeaderTests.The_file_table_is_read_through_the_read_buffer`; `CabRulesTests.Only_block_headers_are_walked_through_the_read_buffer`; `StrictCabCatalogTests` (§5.2, the read count) |
| C-CAB-CANCEL-ENTRIES | `CabHeader.CancelEveryEntries` = 1,024 | WP-R1 | `CabHeaderTests.Cancellation_is_seen_within_1024_entries` |
| C-SIG-MAX | `CabSignatureLocator.MaxBytes` = 4,194,304 | WP-R1 | `CabSignatureLocatorTests.A_broken_signature_reference_is_reported_unreadable` |
| C-UI-NAME | `CabTexts.MaxNameChars` = 80 | WP-R1 | `CabTextTests.A_name_is_shortened_in_the_middle_to_80_characters` |
| C-CAB-CANCEL-RECORDS | `CabRules.CancelEveryRecords` = 4,096 | WP-R2 | `CabRulesTests.Cancellation_is_seen_within_4096_records` |
| C-MSZIP-SCRATCH | `CabMszipDecoder.ScratchBytes` = 98,306 | WP-R2 | `CabMszipCodecTests.A_payload_of_65535_bytes_with_a_full_history_decodes` |
| C-LZX-HEADERS-PER-FRAME | `CabLzxDecoder.MaxHeadersPerFrame` = 64 | WP-R2 | `CabLzxDecoderTests.Sixty_four_block_headers_in_one_frame_decode_and_sixty_five_do_not` |
| C-CAB-FOLDER-CACHE | `CabReader.MaxCachedFolderBytes` = 16,777,216 | WP-R3 | `CabReaderTests.A_CAB_folder_whose_files_need_more_than_16_MiB_uses_the_cursor` (§4.2) |
| C-CAB-REPLAY-SLACK | `ArchiveReadOperation.CabReplaySlackBytes` = 67,108,864; `MaxCabFolderKeys` = 1,048,576 | WP-R3 | `CabConsumerTests.A_read_operation_bounds_reverse_and_alternating_folder_access` (§4.2) |
| C-CAB-SET-MAX | `CabSetResolver.MaxCabinets` = 1,024 | WP-R4 | `CabSetTests.A_cycle_ends_at_the_repeated_file_and_a_chain_of_1025_is_incomplete` (§4.3) |
| C-CAB-SET-FOLDERS | `CabSetResolver.MaxFolderEntries` = 1,048,576 | WP-R4 | `CabSetTests.A_set_stops_at_its_entry_and_table_budgets` (§4.3) |
| C-CAB-SET-TABLES | `CabSetResolver.MaxTableBytes` = 134,217,728 | WP-R4 | The same method |
| C-CAB-TEST-LINES | `CabTester.MaxLines` = 200 | WP-R5 | `CabTestCommandTests.More_than_200_lines_end_in_a_count` (§4.4) |
| C-CAB-RESERVE-SHOWN | `CabInspector.ReserveBytesShown` = 64 | WP-R6 | `CabInspectorTests.Set_fields_flags_reserved_fields_and_reserves_have_their_fields` (§4.5) |
| C-CAB-DETAILS-FOLDERS | `CabInspector.FoldersShown` = 64 | WP-R6 | `CabInspectorTests.Sixty_four_CAB_folders_are_listed_and_the_rest_counted` (§4.5) |
| C-SIG-DIGEST-MAX | `CabAuthenticodeDigest.MaxBytes` = 134,217,728 | WP-R6 | `CabInspectorTests.Cases_FileCat_does_not_compare_say_why` (§4.5) |
| C-PE-HEADER | `PeCabinetLocator.MaxHeaderOffset` = 1,048,576 | WP-E1 | `PeCabinetLocatorTests.Headers_that_lie_give_an_empty_list` |
| C-PE-SECTIONS | `PeCabinetLocator.MaxSections` = 96 | WP-E1 | The same method |
| C-PE-RES-ENTRIES | `PeCabinetLocator.MaxResourceEntries` = 25,000 | WP-E1 | `PeCabinetLocatorTests.Resource_loops_and_huge_counts_end_within_25000_entries` |
| C-PE-OVERLAY-SCAN | `PeCabinetLocator.MaxOverlayScan` = 16,777,216 | WP-E1 | `PeCabinetLocatorTests.The_scan_covers_16_MiB_and_a_found_cabinet_does_not_use_it_up` |
| C-HOST-SCAN-BUFFER | `PeCabinetLocator.ScanBufferBytes` = 65,536 | WP-E1 | `PeCabinetLocatorTests.The_overlay_is_scanned_through_64_KiB_reads` |
| C-HOST-READ | `HostBudget.MaxReadBytes` = 67,108,864 for a file of 1 byte and 209,715,200 for a file of 100 MiB | WP-E1 | `HostBudgetTests.Reads_are_refused_once_they_would_pass_the_larger_of_64_MiB_and_twice_the_file` |
| C-HOST-CANDIDATES | `HostBudget.MaxCandidates` = 4,096 | WP-E1 | `HostBudgetTests.The_4097th_candidate_is_refused` |
| C-HOST-CHAIN-STEPS | `HostBudget.MaxChainSteps` = 16,777,216 | WP-E1 | `HostBudgetTests.Chain_steps_are_refused_once_they_would_pass_16777216` |
| C-CFB-ENTRIES | `CompoundFileReader.MaxEntries` = 16,384 | WP-E1 | `CompoundFileReaderTests.More_than_16384_entries_and_chains_above_the_limit_are_refused` |
| C-CFB-FAT-SECTORS | `CompoundFileReader.MaxFatSectors` = 65,536 | WP-E1 | `CompoundFileReaderTests.Header_values_outside_the_rules_are_refused` |
| C-CFB-FAT-CACHE | `CompoundFileReader.FatCacheSectors` = 64 | WP-E1 | `CompoundFileReaderTests.A_chain_that_needs_more_than_64_FAT_sectors_reads_to_its_bytes` |
| C-CFB-CHAIN | `CompoundFileReader.MaxChainSectors` = 4,194,304 | WP-E1 | `CompoundFileReaderTests.More_than_16384_entries_and_chains_above_the_limit_are_refused` |
| C-MSI-POOL | `MsiCabinetIndex.MaxPoolBytes` = 16,777,216 | WP-E1 | `MsiCabinetIndexTests.Pools_tables_and_row_counts_above_their_limits_make_the_table_unusable` |
| C-MSI-TABLES | `MsiCabinetIndex.MaxTableStreamBytes` = 1,048,576 | WP-E1 | The same method |
| C-MSI-ROWS | `MsiCabinetIndex.MaxRows` = 65,536 | WP-E1 | The same method |
| C-HOST-CABS | `HostBudget.MaxCabinets` = 64 | WP-E1 | `PeCabinetLocatorTests.Sixty_four_cabinets_are_listed_and_the_cut_is_flagged`; `EmbeddedCabinetHostReaderTests.At_most_64_cabinets_are_listed_and_the_cut_is_a_warning` |
| C-HOST-NAME-PART | `HostBudget.NamePartChars` = 64 | WP-E1 | `PeCabinetLocatorTests.Names_follow_the_table_of_EMBEDDED_2_2` |
| C-MSI-EXTERNAL | `EmbeddedCabinetHostReader.MaxExternalNames` = 64 | WP-E2 | `EmbeddedCabinetHostReaderTests.Sixty_four_external_names_are_tried_whether_or_not_they_open` |
| C-SIG-TIMEOUT | `CabinetTrustVerifier.BaseTimeout` = 10 s; `BytesPerExtraSecond` = 52,428,800; `MaxTimeout` = 120 s | WP-S1 | `CabinetTrustVerifierTests.The_time_limit_is_10_seconds_plus_1_per_50_MiB_at_most_120` |
| C-CAB-PASSES-ASSESS | `ArchiveCabBudget.AssessmentSourcePasses` = 4, the value of the `Cab` arm of `ArchiveAssessmentClient` | WP-W1 | `CabBudgetTests.An_assessment_of_a_cabinet_may_read_four_times_its_length`; `StrictCabCatalogTests` (§5.2, the pass count: at most three are used) |
| C-CAB-PASSES-SOURCE | `ArchiveCabBudget.TransformSourcePasses` = 5, the value of the `Cab` arm of `ArchiveTransformClient` | WP-W1 | `CabBudgetTests.A_transform_may_read_the_source_five_times_and_each_input_once`; `CabRewriteEngineTests.The_source_is_read_in_at_most_four_passes_and_each_input_once` (at most four are used) |
| C-CAB-PASSES-INPUT | `ArchiveCabBudget.InputPasses` = 1, the value of the `Cab` arm of `ArchiveTransformClient` | WP-W1 | The same two methods |
| C-CAB-MIN-OUTPUT | `ArchiveTransformWire.MinimumOutputLength(Cab)` = 36 | WP-W1 | `CabBudgetTests.The_smallest_cabinet_output_is_36_bytes`; `ArchiveCabProfileTests` (§5.1) |
| C-CAB-BLOCK-MSZIP-W | `CabMszipEncoder.MaxBlock` = 32,775 | WP-W4 | `CabMszipCodecTests.Five_incompressible_frames_stay_within_32775_bytes` |
| C-MSZIP-LEVELS | `CabMszipEncoder.Level(int)`: 1 gives `Fastest`, 2 `Optimal`, 3 `SmallestSize` | WP-W4 | `CabMszipCodecTests.Levels_1_2_and_3_round_trip_and_3_is_not_larger_than_1_on_text` |
| C-LZX-E8-SIZE | `CabLzxEncoder.E8Size` = 12,000,000 | WP-L1 | `CabLzxEncoderTests.The_stream_header_carries_bit_1_and_12000000` |
| C-LZX-FRAME-MAX | `CabLzxEncoder.MaxFramePayload` = 36,864 | WP-L1 | `CabLzxEncoderTests.The_frame_guard_emits_the_unit_of_an_oversized_frame_uncompressed` (the unit test of `CODECS.md` §5.9) |
| C-LZX-UNIT-FRAMES, C-LZX-BLOCK-UNITS, C-LZX-CACHE, C-LZX-HASH-BITS | `CabLzxEncoder.UnitFrames` = 4; `BlockUnits` = 16; `CacheEntries` = 32; `HashBits` = 18 | WP-L1 to WP-L4, each with the code that uses the constant; WP-L5 updates a value it changes | `CabLzxEncoderTests.Parameters_have_the_recorded_values` |
| C-LZX-DEPTH, C-LZX-PASSES, C-LZX-EXTENDED | `CabLzxEncoder.Depth(CabLzxLevel)` = 48 for `Normal` and 1,024 for `Best`; `Passes(CabLzxLevel)` = 2 and 4; `Extended(CabLzxLevel)` = false and true | WP-L1 to WP-L4, each with the code that uses the constant; WP-L5 updates a value it changes | The same method |
| C-LZX-PRICE-DEFAULTS | `CabLzxEncoder.DefaultLiteralBits` = 8; `DefaultMatchBits` = 10; `DefaultLengthBits` = 7 | WP-L1 to WP-L4, with the code that uses the constants | The same method; `CabLzxEncoderTests.Prices_start_at_8_10_and_7_and_an_unused_element_costs_the_longest_length_plus_one` |
| C-LZX-CANCEL-CALLS | `CabLzxEncoder.CancelEveryCalls` = 4,096 | WP-L4 | `CabLzxEncoderTests.Cancellation_is_seen_during_match_search_and_parsing` |
| C-LZX-ENC-MEM | `CabLzxEncoder.MaxMemoryBytes` = 83,886,080 | WP-L4 | `CabLzxEncoderTests.Memory_is_within_the_constant` |
| C-CAB-STAGE-MIN, C-CAB-BOUND-LZX | `ArchiveCabTransformPlan.OutputBound`: at least 1,024; `blocks × (8 + 36,864)` for an LZX CAB folder | WP-W5 | `ArchiveCabTransformPlanTests` (§5.3) |
| C-LZX-CPU-BEST, C-LZX-CPU-NORMAL | `ArchiveCabTransformPlan.ExtraCpu`: 4 s and 1 s per MiB | WP-W5 | `ArchiveCabTransformPlanTests` (§5.3); the measurement WP-W10-M1 (§2.29) |
| C-CAB-CPU-NOTICE | `ArchiveCabReviewFacts.CpuNoticeSeconds` = 60 | WP-W5 | `CabNativeJobTests` and `CabReviewTests` (§5.6, CAB-RV-06) |

Constants of plan §6 without a declared member are not in the method. C-LZX-DEC-MEM is measured by
`CabLzxDecoderTests.The_decoder_s_arrays_total_at_most_2_4_MiB_at_window_21`. C-LZX-SPEED-BEST, C-LZX-SPEED-NORMAL
and C-LZX-NORMAL-SIZE are conditions of gates G-LZX-4 and G-LZX-5, measured by `CabLzxBenchmark` (§2.23).
C-CODEC-BLOCK-WORK is bounded by the time limits of the decoder fuzz targets (§6). C-FUZZ-FAMILY, C-FUZZ-TARGET and
C-FUZZ-REACH are checked on each campaign's seal (§6). The three pass constants are members of `ArchiveCabBudget`,
the static class that WP-W1 adds to `ArchiveWriteOptions.cs`, and are the values of the arms that WP-W1 writes (rows
C11 and C41 to C43 of plan §2.4).

**`CabTextTests`** (Core). The class reads `UI_TEXT.md` through `CabUiText` and the source file
`src/FileCat.Core/Archives/Cab/CabTexts.cs` from the checkout.

| Method | Asserts |
|---|---|
| `Every_text_of_CabTexts_equals_UI_TEXT` | For every member of `CabTexts` whose declaration line carries a text ID in its comment: a property equals `CabUiText.Text(id)`; a text that takes values, called with the values of the test's list, equals `CabUiText.Fill(id, values)`, also for one where the text has a form for one. A member that takes values and is missing in the list fails the test. No ID occurs twice. After each package the IDs that package owes are present: WP-R1 CAB-RO-01 to CAB-RO-20, CAB-RO-NEXT, CAB-E-NOTCAB, CAB-E-ISCAB, CAB-E-VERSION; WP-R2 CAB-E-DATA, CAB-E-BLOCK, CAB-E-METHOD, CAB-E-QTM-NONE, CAB-E-MSZIP-SIG, CAB-E-MSZIP-DATA, CAB-E-LZX-BLOCK, CAB-E-LZX-TREE, CAB-E-LZX-MATCH, CAB-E-LZX-SHORT; WP-R3 CAB-E-RUN, CAB-E-RANGE, CAB-E-RESERVE, and CAB-N-06, the constant with which `ArchiveProvider.EnumerateAsync` compares a note (plan §5.2.4); WP-R4 CAB-E-SET; WP-Q1 CAB-E-QTM-MATCH, CAB-E-QTM-SHORT; WP-W3 CAB-V-01, CAB-V-02; WP-W5 CAB-OP-01 to CAB-OP-07, CAB-OP-10a, CAB-OP-10b, CAB-OP-11; WP-W7 CAB-OP-08, CAB-OP-09, CAB-RV-G1 to CAB-RV-G3, CAB-N-06w; WP-E2 CAB-H-01. The three texts that WP-0A writes (CAB-D-20, CAB-D-22, CAB-D-23) are literals in `ArchiveFormats.Describe` and `ArchiveWriteMessages.Name`, asserted by the coverage tests of §2.1, and no package moves them |
| `Texts_fit_their_maximum` | For every row of `UI_TEXT.md` with a Max value: the text with every placeholder at the length that the Max rule of `UI_TEXT.md` §1 gives for it is at most Max characters long. Of a text from the catalogs every form is measured. A placeholder without a known length fails the test |
| `ShortName_keeps_39_and_40_units_and_never_splits_a_surrogate_pair` | WP-R1 checks plain lengths 80/81, both cuts across a surrogate pair, controls, U+202E, line separator, valid joining characters and lone surrogates. The result is already safe to display, at most 80 units, with complete escape tokens at both cuts. Existing App `FormattersTests` keep their exact visible and spoken results. |
| `Sizes_use_the_application_s_wording_in_the_regional_format` | WP-R1, on the size style `unit` (`Fmt.Size`) while the current culture is de-DE, whose separators a person with that regional format sees in English texts too: 0 → "0 bytes"; 1 → "1 byte"; 1,023 → "1.023 bytes"; 1,024 → "1 KB"; 1,536 → "1,5 KB"; 999,999 → "976,6 KB"; 1,000,000 → "977 KB"; 1,048,576 → "1,0 MB"; 13,002,342 → "12,4 MB"; 2,147,483,647 → "2,0 GB". Under the invariant culture each equals what the App's `Formatters.SizeWithUnit` gives (asserted in `CabCommandTextTests`, App, from WP-R5 on) |
| `The_method_form_covers_every_value_of_typeCompress` | WP-R1, on `CabTexts.Method`: 0x0000 → "stored"; 0x0001 → "MSZIP"; 0x0F03 → "LZX 32 KiB"; 0x1403 → "LZX 1 MiB"; 0x1503 → "LZX 2 MiB"; 0x0E03 → "LZX, window exponent 14"; 0x0A72 → "Quantum, level 7, memory 1 KiB"; 0x1572 → "Quantum, level 7, memory 2 MiB"; 0x0972 → "Quantum, level 7, memory exponent 9"; 0x0004 → "unknown method 4"; 0x0100 → "stored, reserved bits 0x0100"; 0x1613 → "LZX, window exponent 22, reserved bits 0x0010"; 0xFFF2 → "Quantum, level 15, memory exponent 31, reserved bits 0xE000", which has the 59 characters of the Max rule. For all 65,536 values the result is at most 59 characters long and the call does not throw |
| `A_name_is_shortened_in_the_middle_to_80_characters` | WP-R4 exercises the 80-unit display bound via CAB-N-08 on names of length 80, 81 and 200. WP-R5 tests U+0001 at a retained edge, including the six visible characters of its escape, in the actual issue and spoken text. The `Member` used for identity retains its original value. |
| `Numbers_are_grouped_by_the_regional_format_and_count_from_1` | Added by WP-R2. CAB-E-DATA for the first block of the first CAB folder says block 1 and CAB folder 1; for block 65,535 the number has the thousands separator of the regional format, "65.535" while the current culture is de-DE. The singular forms of `UI_TEXT.md` §1 ("1 file", "1 folder", "1 CAB folder is", "1 data block", "1 minute", "1 file name", "1 cabinet", each with the verb in the singular) are asserted where their texts are tested (§4.3, §4.4, §4.5, §5.6) |
| `No_source_line_cites_a_text_ID_that_UI_TEXT_does_not_assign` | A scan of the comments of `src/**/*.cs` (in the manner of `DebuggerBreakPolicyTests`): every `CAB-…` ID found is a row of `UI_TEXT.md`; an ID that `UI_TEXT.md` marks as not assigned is found nowhere |

**Structures, checksum, names, signature area, header rules**

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabHeaderTests` (Core) | `Every_makecab_fixture_reads_to_its_recorded_header_and_tables` | Every field of `CabHeader`, each `CabFolderEntry` and each `CabFileEntry` equals the pins that `CabTestParser` wrote; `HeaderEnd` and `TableBytes` equal the pinned offsets | Every `M:` cabinet |
| | `A_36_byte_cabinet_has_no_CAB_folders_and_no_files` | Parse succeeds; both lists empty; `HeaderEnd` 36; `TableBytes` 0; `FileTableDamage` null | `B:empty36` |
| | `Optional_fields_are_read_in_the_order_reserve_previous_next` | The three sizes, the reserve bytes and the four strings are those built; a header without flag 0x0001 has null previous strings | `B:set-middle-reserve` |
| | `Entries_keep_every_field_and_the_name_bytes_as_stored` | A CAB folder entry keeps `coffCabStart`, `cCFData`, `typeCompress` and its reserve bytes; a file entry keeps `cbFile`, `uoffFolderStart`, `iFolder` (also 0xFFFD to 0xFFFF), `date`, `time`, all 16 bits of `attribs` and the name bytes without the NUL | `M:Reserve`, `B:set-middle-reserve`, `R:ro10` |
| | `TableBytes_counts_the_two_tables_as_stored` | `cFolders × (8 + cbCFFolder)` plus, for each entry read, 16 + name bytes + 1 | `M:Reserve`, `M:Names` |
| | `A_version_other_than_1_3_is_not_a_cabinet` | Rows 1.2, 1.4, 2.0, 0.3: `InvalidDataException` CAB-E-VERSION with {major} and {minor}; `LooksLikeCabinet` false | `B0` with the version bytes changed |
| | `LooksLikeCabinet_needs_26_bytes_MSCF_and_03_01` | 25 bytes false; `ISc(` false; `MSCF` with `03 01` at offsets 24 and 25 true | — |
| | `A_file_that_is_not_a_cabinet_says_why` | CAB-E-NOTCAB with each of its four details. Cut header: the first 35 bytes of `B0`. Missing signature: 64 zero bytes. The tests of step 1 run in the fixed order of plan §5.2.1: a file of 10 bytes that begins with `41 42 43 44` has no cabinet signature, although it is also too short; the first 10 bytes of `B0`, the three bytes `4D 53 43` and an empty file are cut short; the first 30 bytes of `B0` with the version bytes `02 01` are cut short and not CAB-E-VERSION. Header points outside the file: flag 0x0004 with `cbCFHeader` larger than the bytes left; `cFolders` 65,535 in a 100-byte file; `B0` with flag 0x0004 set and cut to 38 bytes is cut short, because its size bytes are missing; `coffFiles` below the end of the CAB folder array; `coffFiles` = the file length + 1. Neighbour name without an end: each of the four strings as 256 bytes without a NUL | built from `B0`, `B:set-middle-reserve` |
| | `An_InstallShield_cabinet_is_named_as_such` | A file of 64 bytes that starts with `49 53 63 28`, and a file of exactly those four bytes: CAB-E-ISCAB, not CAB-E-NOTCAB, because this test comes first (plan §5.2.1) | `B:isc`, built |
| | `Reading_never_touches_a_byte_at_or_after_the_limit` | With `start` 512 and `limit` = 512 + length inside a larger buffer, a counting source sees no read at or beyond `limit`; the header equals the one read at offset 0, and its offsets count from `start` | `B1` |
| | `Counts_larger_than_the_file_are_refused_before_anything_is_sized_from_them` | `cFolders` 65,535 in a 100-byte file: the thread allocates under 1 MiB before the refusal. `cFiles` 65,535 in a file with room for three entries: three entries are read, `FileTableDamage` is set, and the list was sized for at most `(limit − coffFiles) / 18` entries (under 1 MiB allocated) | built |
| | `The_file_table_stops_at_the_first_bad_entry_and_keeps_the_earlier_ones` | Rows: an entry past the end, a name without NUL in 256 bytes, an empty name: two entries kept, `FileTableDamage` set to the matching detail of CAB-N-07 | `B:table-cut`, `B:name-256`, `B:name-empty` |
| | `The_file_table_is_read_through_the_read_buffer` | A counting source serves no read above 65,524 bytes (C-CAB-READ-BUFFER), and for the file table at most its length / 65,524 + 2 reads | `B:files-65535` |
| | `Reserves_of_any_size_that_fits_are_read_and_60001_is_a_strict_refusal` | Header reserves of 60,000 and of 65,535 bytes with CAB folder and data block reserves of 255 bytes parse with their bytes; `CabRules.ClassifyHeader` has no finding at 60,000 and names `InvalidHeader` at 60,001 | built |
| | `Reserved_fields_unknown_flags_and_a_wrong_cbCabinet_do_not_stop_reading` | Each of the three reserved fields set to 1; flags 0x0008 and 0x8000; `cbCabinet` 100 too large, 100 too small and 0; 16 bytes after the cabinet: all parse (EX5-8) | built from `B0` |
| | `Cancellation_is_seen_within_1024_entries` | A token cancelled after the first read of the file table ends in `OperationCanceledException` before entry 2,049 of 65,535 | `B:files-65535` |
| `CabChecksumTests` (Core) | `The_three_makecab_vectors_have_their_checksums` | 45-byte stored block (`cbData` 45, `cbUncomp` 45) → 0x58152957; MSZIP payload of `CODECS.md` §2.4 (23, 45) → 0xE16C454C; LZX payload of §4.6 vector 1 (66, 45) → 0xD7459366 | EX12-1 to EX12-3 |
| | `One_two_and_three_trailing_bytes_fold_with_the_first_byte_highest` | Payloads `11`, `11 22`, `11 22 33`, `11 22 33 44` with `cbData` = `cbUncomp` = their length → 0x00010010, 0x00021120, 0x00122230, 0x44372215 | — |
| | `A_data_block_reserve_belongs_to_the_second_pass` | Payload `11`, sizes 1 and 1, reserve `A1 A2 A3` → 0x00A0A2B3; a single pass over header and payload gives another value | — |
| | `Every_record_of_every_makecab_fixture_has_the_checksum_it_carries` | Recomputed checksum equals `csum` for each physical record, each fragment of a split block on its own | Every `M:` cabinet |
| `CabNamesTests` (Core) | `Bytes_80_to_9F_map_by_the_fixed_table_and_the_rest_one_to_one` | The 32 pairs of `FORMAT.md` A.6; 00 to 7F and A0 to FF map to the same code point; 256 different characters | — |
| | `Flagged_names_decode_as_standard_UTF_8_with_four_byte_sequences` | `C5 99 65 C4 8D 2D E6 97 A5 E6 9C AC 2E 74 78 74` → "řeč-日本.txt"; `73 6D 69 6C 65 2D F0 9F 98 80 2E 74 78 74` → "smile-😀.txt"; `63 61 66 C3 A9 2E 74 78 74` → "café.txt" | EX2-9 |
| | `Invalid_UTF_8_under_the_flag_falls_back_and_says_so` | `C0 AF`, `ED A0 80`, `ED A0 BD ED B8 80`, `E6 97`, `F4 90 80 80`: the table reading is returned and `invalidUtf8` is true | — |
| | `Unflagged_high_bytes_are_reported_as_legacy_bytes` | `63 61 66 E9` → "café", `9E 65 6E 61` → "žena"; `legacyBytes` true; false for an ASCII name | EX2-8 |
| | `Backslashes_become_slashes_and_slashes_stay` | `a\b/c` → `a/b/c` | — |
| | `Decoding_is_the_same_under_any_culture_and_without_code_page_providers` | Same results with `CultureInfo.CurrentCulture` set to tr-TR and ja-JP | — |
| | `Encoding_uses_ASCII_without_the_flag_and_UTF_8_with_it` | "dir/a.txt" → `64 69 72 5C 61 2E 74 78 74`, flag clear; "café.txt" → `63 61 66 C3 A9 2E 74 78 74`, flag set | — |
| | `A_name_of_255_bytes_encodes_and_one_of_256_does_not` | `TryEncode` for ASCII and for two-byte characters at both lengths; false at 256 | — |
| | `Encoding_then_decoding_returns_the_raw_path` | For 40 fixed paths with ASCII, BMP and astral characters | — |
| | `A_rename_keeps_the_bytes_of_every_segment_it_does_not_change` | `TryRename` (`FORMAT.md` A.6), each row with name, flag and `reencoded`. `64 69 72 5C 61 2E 74 78 74` to "dir/b.txt" → `64 69 72 5C 62 2E 74 78 74`, clear, false. The separator byte 0x2F of `64 69 72 2F 61 2E 74 78 74` is kept. `63 61 66 E9 5C 61 2E 74 78 74` (clear) to "café/b.txt" → `63 61 66 E9 5C 62 2E 74 78 74`, clear, false. `63 61 66 C3 A9 5C 61 2E 74 78 74` (set) to "café/b.txt" → `63 61 66 C3 A9 5C 62 2E 74 78 74`, set, false. `6F 6C 64 5C 63 61 66 E9 2E 74 78 74` (clear) to "new/café.txt" → `6E 65 77 5C 63 61 66 E9 2E 74 78 74`, clear, false | — |
| | `A_rename_sets_or_drops_the_flag_by_what_the_name_then_holds` | `64 69 72 5C 61 2E 74 78 74` (clear) to "dir/é.txt" → `64 69 72 5C C3 A9 2E 74 78 74`, set, false. `C3 A9 2E 74 78 74` (set) to "e.txt" → `65 2E 74 78 74`, clear, false. `63 61 66 C3 A9 5C 61 2E 74 78 74` (set) to "café/ž.txt" → `63 61 66 C3 A9 5C C5 BE 2E 74 78 74`, set, false. `41 2E 74 78 74` to "a.txt" → `61 2E 74 78 74` (a change of case is a change) | — |
| | `A_rename_that_would_mix_two_encodings_stores_the_whole_name_as_UTF_8` | `63 61 66 E9 5C 61 2E 74 78 74` (clear) to "café/ž.txt" → `63 61 66 C3 A9 5C C5 BE 2E 74 78 74`, set, `reencoded` true. With another segment count, `63 61 66 E9 2E 74 78 74` (clear) to "d/café.txt" → `64 5C 63 61 66 C3 A9 2E 74 78 74`, set, true; `61 2E 74 78 74` to "d/a.txt" → `64 5C 61 2E 74 78 74`, clear, false | — |
| | `A_renamed_name_longer_than_255_bytes_is_refused` | A result of 255 bytes is returned and one of 256 bytes is false; a name of 200 unflagged high bytes whose rename makes the whole name UTF-8 (400 bytes) is false | — |
| | `A_neighbour_name_is_one_safe_path_segment` | `IsNeighbourName(ReadOnlySpan<byte>)`: true for `part2.cab`, for a name of 255 bytes and for names with the bytes E9, 80 and 9F, which decode to characters that are not control characters; false for an empty name, a name of 256 bytes, `..\x.cab`, `sub\x.cab`, `sub/x.cab`, `C:x.cab`, `x.cab:s`, `.`, `..`, `NUL`, `CON`, `nul.cab`, `Con.x.cab`, `LPT1.cab`, `COM9`, `CONIN$`, `x.cab.`, `x.cab` followed by a space, and a name with one of the bytes 01, 1F, 7F, 81, 8D, 8F, 90 and 9D, each of which decodes to a character for which `char.IsControl` is true. `IsNeighbourName(string)` gives the same answer for the decoded form of every row, and false for a name that holds U+FFFD, the mark of a byte that `MsiCabinetIndex` could not decode (`EMBEDDED_AND_SIGNATURES.md` §2.3 step 7) | — |
| `CabSignatureLocatorTests` (Core) | `The_layout_of_FORMAT_A_9_is_found_when_every_field_agrees` | The area starts at `cbCabinet` and reaches the end of the file; `unreadable` false; areas of exactly 2 bytes and of exactly 4 MiB are found | `S:structural`, built |
| | `A_broken_signature_reference_is_reported_unreadable` | Rows: offset ≠ `cbCabinet`; offset + length ≠ file length; length 1; length 4 MiB + 8: the result is null and `unreadable` is true | `R:ro20` |
| | `Other_reserves_are_not_signatures` | No reserve flag; a zero 20-byte reserve; first two values not 0 and 16; `cbCFHeader` 19 with the values 0 and 16: null and not unreadable | `B0`, built |
| | `A_longer_reserve_that_begins_with_0_and_16_still_refers_to_a_signature` | `cbCFHeader` 24: the area is found | `R:ro14c` |
| `CabRulesTests` (Core) | `A_makecab_cabinet_without_set_flags_has_no_finding` | `ClassifyHeader` is null; so it is for a cabinet with exactly 1,024 CAB folders | `M:` single cabinets, built |
| | `Each_header_level_fixture_names_exactly_its_rule_and_place` | `ClassifyHeader` returns the rule of §3.2's table, with `CabFinding.Folder` and `CabFinding.File` as the table's column "Place" gives them. The column follows the paragraph "The place a finding names" of plan §4.5: a rule about a file entry names the first entry that breaks it, counted from 0 in the `CFFILE` table, and that entry's CAB folder when its index is below `cFolders`; a rule about a CAB folder names that CAB folder alone; a rule about the header, about rules 2 and 3 of the layout or about bytes after the cabinet names neither | Every `R:` fixture of level H |
| | `The_place_is_the_first_entry_or_CAB_folder_that_breaks_the_rule` | Rows in which more than one place breaks the rule. `B1` with a reserved attribute bit on `l/one.bin` and on `s/one.txt`, entries 3 and 5: `UnknownAttributes` with `File` 3 and `Folder` 1. `B1` with `typeCompress` 0x0004 on CAB folders 1 and 2: `UnknownCompressionMethod` with `Folder` 1 and `File` −1. `B1` with `l/two.bin` and `s/two.txt` each placed 3 bytes before the end of its predecessor: `OverlappingFiles` with `File` 4 and `Folder` 1 | built from `B1` |
| | `The_first_matching_row_in_table_order_wins` | In the order of plan §4.5: a set flag with an unknown flag → `SetMember`; an unknown flag with a reserved field → `UnknownHeaderFlags`; a broken signature reference with the bytes after `cbCabinet` it leaves unexplained → `BrokenSignatureReference`; a reserved field with trailing data → `ReservedFieldInUse`; method 4 in one CAB folder with reserved `typeCompress` bits in another → `UnknownCompressionMethod`; a Quantum CAB folder with level 0 while the decoder is absent → `UnknownCompressionBits`; a reserved attribute bit with a name that is not UTF-8 → `UnknownAttributes`; a name clash with overlapping files → `NameClash` | built |
| | `WireReason_is_InvalidArchive_for_two_rules_and_UnsupportedFeature_for_the_rest` | `InvalidHeader`, `InvalidArchive` → `InvalidArchive`; every other member → `UnsupportedFeature`; all 21 members of `CabRefusal` are covered | — |
| | `Text_gives_the_CAB_RO_text_of_each_rule` | `CabRules.Text`: `InvalidHeader` and `InvalidArchive` CAB-RO-05; `SetMember` CAB-RO-01; `UnknownHeaderFlags` CAB-RO-03; `ReservedFieldInUse` CAB-RO-02; `BrokenSignatureReference` CAB-RO-20; `SignedWithExtraReserve` CAB-RO-14; `TrailingData` CAB-RO-04; `TooManyCabFolders` CAB-RO-07; `UnknownCompressionMethod` CAB-RO-09; `UnknownCompressionBits` CAB-RO-08; `QuantumUnavailable` CAB-RO-18; `NonStandardLayout` CAB-RO-06; `UnknownAttributes` CAB-RO-10; `NameNotUtf8` CAB-RO-11; `UnsafeName` CAB-RO-12; `NameClash` CAB-RO-19; `OverlappingFiles` CAB-RO-13; `UnownedBytes` CAB-RO-16; `OversizedBlock` CAB-RO-15; `UnusedBlockBytes` CAB-RO-17 | — |
| | `Runs_that_can_lie_one_after_another_are_sound` | `DamagedRuns` is false for every CAB folder; a CAB folder with `cCFData` 0 is never damaged; a gap between two runs is tolerated; a run that ends exactly where the next begins is sound, also with a data block reserve of 5 bytes (13 bytes a record) | every single `M:` cabinet, `B1`, `M:Reserve`, `R:ro06e`, the two controls of `B:run-overlap` |
| | `A_run_that_reaches_into_the_next_run_or_past_the_file_is_damaged` | The flag is set for that CAB folder alone: `cCFData × (8 + cbCFData)` from its `coffCabStart` passes the next CAB folder's start by one byte; passes the end of the file by one byte | `B:run-overlap`, `B:run-past-end` |
| | `CAB_folders_that_share_a_start_are_all_damaged` | 4,096 CAB folders with one `coffCabStart` and `cCFData` 1: every one is flagged; the one CAB folder that lies after them is not | `B:run-shared` |

WP-R1 also exercises the table/run boundary with a header that claims a second file exactly where the first
nonempty CAB folder begins. The reader keeps the first file, reports file-table damage and reads no block bytes.
An entry whose NUL is the final byte before the bound succeeds. Repeat both at a nonzero embedded start.

### 2.4 WP-R2

Decoder tests run on `CabTestBlocks` (§1.1), because no reader exists yet. `LzxTestStream` rows name the mode they use
where it matters.

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabBitReaderTests` (Core) | `Words_mode_reads_16_bit_little_endian_words_most_significant_bit_first` | Over `5B 80 80 8D`: `Read(1)` 1, `Read(16)` 0x00B7, `Read(15)` 0x0D80 | first bytes of `CODECS.md` §4.6 vector 1 |
| | `Bytes_mode_reads_each_byte_most_significant_bit_first` | Over `D1 23 C0`: `Read(16)` 0xD123, `Read(8)` 0xC0 | — |
| | `Peek_does_not_consume_and_bits_beyond_the_payload_read_as_zero` | `Peek(16)` twice gives the same value; a `Peek` past the end reads zeros and leaves `Overrun` false; a `Skip` past the end sets it | — |
| | `A_word_counts_only_when_both_of_its_bytes_are_in_the_payload` | Words mode over three bytes: consuming a bit of the second word sets `Overrun` | — |
| | `Position_counts_whole_words_from_the_start_and_AlignWord_skips_to_the_boundary` | With `start` 5: after one consumed bit `Position` is 7; `AlignWord` consumes the 15 bits left; on a boundary it consumes none | — |
| | `Read_takes_0_to_32_bits_in_steps_of_at_most_16` | `Read(0)` is 0; `Read(32)` equals two `Read(16)` joined, the first read highest | — |
| `CabMszipCodecTests` (Core; the decoder half) | `The_makecab_vector_decodes_to_its_45_bytes` | Output equals the input of `CODECS.md` §2.4; `LastConsumed` 23 | §2.4 vector |
| | `A_block_without_CK_is_refused` | First byte `44`; a payload of one byte: CAB-E-MSZIP-SIG | §2.4 vector |
| | `A_cut_block_and_a_wrong_length_are_damage` | Last byte removed; output span of 44 and of 46 bytes: CAB-E-MSZIP-DATA | §2.4 vector |
| | `Bytes_after_the_deflate_stream_are_tolerated_and_LastConsumed_stops_before_them` | The vector followed by `00`, by `00 00`, by `00 00 00 00` and by `FF`: the same 45 bytes; `LastConsumed` 23 each time | §2.4 vector (EX14-4) |
| | `A_stream_the_inflater_rejects_is_the_same_damage` | A deflate block of the reserved type 3: CAB-E-MSZIP-DATA, never a `ZlibException` | `DeflateTestBits` |
| | `Blocks_that_refer_back_need_the_carried_history` | Each block of the first CAB folder decoded by a fresh decoder: at least one fails; decoded in order by one decoder: the CAB folder equals its inputs, and `LastConsumed` equals every payload's length | `M:Mszip` |
| | `A_match_at_distance_32768_reaches_the_first_byte_of_the_previous_block` | Block 2 is a fixed-Huffman block with one match of length 258 at distance 32,768; output equals the first 258 bytes of block 1 | `DeflateTestBits` |
| | `The_first_block_of_a_CAB_folder_has_no_history` | The same block as first block: CAB-E-MSZIP-DATA | `DeflateTestBits` |
| | `A_payload_of_65535_bytes_with_a_full_history_decodes` | After a first block of 32,768 bytes, a payload of `CK`, 13,099 empty stored blocks and one final stored block of 33 bytes (65,535 bytes): 33 bytes out, `LastConsumed` 65,535 | `DeflateTestBits` |
| | `The_decoder_drives_the_vendored_inflater_and_changes_no_vendored_file` | `CabMszipDecoder.cs` names `SharpCompress.Compressors.Deflate.ZlibCodec` and neither `System.IO.Compression` nor `StrictDeflateReadStream`; after a block that failed, a new decoder decodes the vector (the inflater was ended) | the checkout's sources; §2.4 vector |
| `CabLzxDecoderTests` (Core) | `Vector_1_the_makecab_uncompressed_block_decodes` | The 66-byte payload gives the 45 bytes; `LastConsumed` 65; `PadPending` true | `CODECS.md` §4.6 vector 1 |
| | `Vector_2_abc_decodes_at_every_window` | Rows 15 to 21: "abc"; `LastConsumed` 19; `PadPending` true | vector 2 |
| | `Vector_3_the_makecab_verbatim_block_decodes` | The 90-byte payload gives the 312 bytes with the SHA-256 of §4.6; `LastConsumed` 90 | vector 3 |
| | `Vectors_4_and_5_decode_the_same_47_bytes_from_a_verbatim_and_an_aligned_block` | Both payloads give the input of vector 4 | vectors 4, 5 |
| | `Vector_6_an_uncompressed_byte_then_a_verbatim_block_decodes_to_aaaa` | "aaaa"; `PadPending` false | vector 6 |
| | `Vector_7_the_refusals_have_their_keys` | From vector 2: type bits 0 → CAB-E-LZX-BLOCK; size field 0 → CAB-E-LZX-BLOCK; cut to 12 bytes → CAB-E-LZX-SHORT. From vector 6: byte 4 set to `00` → CAB-E-LZX-MATCH; set to `02` → CAB-E-LZX-MATCH. A code set that is not complete → CAB-E-LZX-TREE | vectors 2, 6; `LzxTestStream` (raw) |
| | `Vector_8_every_makecab_window_decodes_to_its_inputs` | Rows 15 to 21, through `CabFolderDecoder`: every member's SHA-256 equals its pin. For every block `LastConsumed` equals the payload length, except that a CAB folder's last block may leave one byte when `PadPending` is true | `M:Lzx15` to `M:Lzx21` |
| | `The_padding_byte_of_an_odd_block_that_ends_a_frame_is_the_first_byte_of_the_next_payload` | 65,536 `Random` bytes, window 15, header bit clear, as three uncompressed blocks of 1, 32,767 and 32,768 bytes. With the second block's padding byte at the start of the second payload (payloads of 32,801 and 32,785 bytes) the data decodes and `LastConsumed` equals both lengths; bit mode then starts at byte 1 of the second payload, a new word origin at an odd offset. With the byte at the end of the first payload, and with no byte, the second frame is refused with CAB-E-LZX-BLOCK | `B:lzx-odd-at-frame-end` and its two variants (EX14-1) |
| | `PadPending_is_true_only_while_an_odd_uncompressed_block_s_byte_is_unconsumed` | True after an odd uncompressed block that ends the CAB folder, with and without its byte in the payload (`LastConsumed` is the same in both; EX5-17); false after an even uncompressed block, after a verbatim block, and once the next block header was read | `LzxTestStream` |
| | `A_size_field_of_0_is_refused_and_0xFFFFFF_is_accepted` | Size 0 in an uncompressed and in a verbatim block: CAB-E-LZX-BLOCK. 16,777,216 `Random` bytes as one uncompressed block with the size field 0xFFFFFF followed by a block of one byte: decodes | `LzxTestStream` (EX14-2) |
| | `A_code_set_must_be_complete_or_empty` | A single code of length 1 in the main, length, aligned and pre-trees; a single code of length 2; three codes of length 1; the lengths 2, 2, 2; the lengths 2, 2, 2, 3: CAB-E-LZX-TREE. The lengths 1, 2, 2, and a set with a second unused code of length 1: decode. An all-zero length tree in a literal-only block decodes; a match that needs an element of that empty tree: CAB-E-LZX-TREE | `LzxTestStream` (raw; EX5-6, EX14-5) |
| | `Tree_runs_past_the_range_and_code_19_before_a_code_above_16_are_refused` | CAB-E-LZX-TREE | `LzxTestStream` (raw) |
| | `Tree_lengths_are_old_minus_code_and_persist_between_blocks` | Two verbatim blocks, the second of which sends only zero deltas, decode; an uncompressed block between them leaves the lengths unchanged | `LzxTestStream` |
| | `Aligned_blocks_send_the_aligned_tree_first_and_use_it_from_three_footer_bits` | A block with offsets whose footers have exactly 3 and more than 3 bits decodes. The input is 64 `Random` bytes followed by a copy of 9 of them at offset 23 (a footer of exactly 3 bits) and a copy at offset 45 (4 bits), so that the other reading of the rule, three plain bits, would copy other bytes | `LzxTestStream` (EX5-14) |
| | `A_match_offset_is_at_least_1_at_most_W_minus_3_and_within_the_bytes_produced` | A literal then offset 1; 50 literals then offset 50: decode. 50 literals then offset 51: CAB-E-LZX-MATCH (EX10-11). Offsets W − 4 and W − 3 as the first token of the third frame at window 15: decode (EX14-7). A repeat match through a header value of 0, of one more than the bytes produced, and of W − 2 after W bytes: CAB-E-LZX-MATCH; through W − 3: decodes. Header values 0, 0xFFFFFFFF and 0x7FFFFFFF that no match uses: decode (EX14-13, EX14-14) | `LzxTestStream` |
| | `A_match_may_not_cross_the_end_of_its_frame_or_of_its_LZX_block` | A match of 16 bytes and one of 9 bytes that start 8 bytes before the end of the first frame of a two-frame block; a match of 4 bytes that starts 2 bytes before the end of its LZX block: CAB-E-LZX-MATCH each | `LzxTestStream` (raw; EX14-6) |
| | `Uncompressed_blocks_pad_1_to_16_bits` | A header that ends on a word boundary followed by 16 zero bits decodes; followed by none it does not give the input | `LzxTestStream` (raw; EX5-4) |
| | `An_uncompressed_block_continues_across_frames_without_padding` | Three frames in one block; the second and third payload begin with data bytes | `LzxTestStream`; `random.bin` of `M:Lzx18` |
| | `Frames_shorter_than_32768_bytes_before_the_last_are_decoded` | 10,000; 16,384; 32,767 | `LzxTestStream` (EX5-5) |
| | `A_reset_decoder_starts_a_new_CAB_folder_whatever_its_window` | One decoder reset between CAB folders of windows 21, 15 and 21 decodes each folder's frames as a new decoder does; after a reset to 15, a match of length 2 at offset 2 after one byte is CAB-E-LZX-MATCH (the earlier folder's bytes are out of reach) | `LzxTestStream` |
| | `Untranslate_follows_the_block_count_the_last_ten_bytes_and_an_unsigned_size` | On `Untranslate` directly: `E8` at `length − 10` untouched; a frame of 10 bytes untouched; sizes 0x80000000, 0xFFFFFFFF, 0xFFF00000 compared unsigned; block index 32,767 translated and 32,768 not, at the same byte offset | `CODECS.md` §3.8 (EX5-12, EX12-7, EX12-8) |
| | `Translation_changes_the_output_and_never_the_window` | Header bit set, size 12,000,000; a 100-byte frame with the literals `E8 10 00 00 00` at offset 5 and a match that copies those five bytes to offset 30: the output holds `E8 0B 00 00 00` at 5 and `E8 F2 FF FF FF` at 30 | `LzxTestStream` |
| | `A_clear_header_bit_turns_translation_off` | Bytes with `E8` sequences come out unchanged | `LzxTestStream` |
| | `Sixty_four_block_headers_in_one_frame_decode_and_sixty_five_do_not` | CAB-E-LZX-BLOCK for 65 | `LzxTestStream` |
| | `Bytes_after_a_frame_are_ignored_and_counted_out_by_LastConsumed` | Payload extended by 1, 2, 4 zero bytes and by `FF FF`: same output; `LastConsumed` unchanged | from `M:Lzx18` (EX12-6) |
| | `Needing_a_bit_beyond_the_payload_is_refused_and_looking_ahead_is_not` | A valid frame whose last code ends in the last word decodes; the same with its last word removed, and an uncompressed block whose data or padding byte is missing: CAB-E-LZX-SHORT | `LzxTestStream` |
| | `Decoding_allocates_nothing_after_construction` | Zero bytes allocated by the thread over all blocks | `M:Lzx21` |
| | `The_decoder_s_arrays_total_at_most_2_4_MiB_at_window_21` | The lengths of the instance's arrays, times their element sizes, sum to at most 2,516,582 bytes; `CabLzxDecoder.cs` does not name `ArrayPool` | — |
| | `A_window_exponent_outside_15_to_21_is_an_argument_error` | 14 and 22: `ArgumentOutOfRangeException` | — |
| `CabFolderDecoderTests` (Core) | `Stored_blocks_need_cbData_equal_to_cbUncomp` | CAB-E-BLOCK otherwise; for a stored block `LastConsumed` equals the payload length | built |
| | `A_block_of_zero_or_more_than_32768_bytes_is_damage` | `cbUncomp` 0 and 32,769: CAB-E-BLOCK with {block} and {folder} counted from 1 | built |
| | `A_checksum_mismatch_stops_at_its_block_and_blocks_without_a_checksum_are_counted` | `CabBlockCheck.Mismatch` in block 2: CAB-E-DATA with {block} 2, {folder} 1; `NotSupplied` blocks raise `BlocksWithoutChecksum`, and `Matches` blocks do not. The stored zero of `B:csum-computes-zero` raises the count even though the calculation gives zero; `Blocks` counts every block | `B:bad-csum-2`, `B:zero-csum`, `B:csum-computes-zero` |
| | `A_method_it_cannot_decode_is_refused_at_construction_without_a_window` | Methods 4 and 15; LZX windows 14 and 22: CAB-E-METHOD with the {method} form of CAB-D-09. Method 2 with memory 10 to 21: CAB-E-QTM-NONE (FileCat has no Quantum decoder, OQ-1). Under 64 KiB allocated in each case | — |
| | `Reserved_typeCompress_bits_are_ignored_when_reading` | 0x8000 and 0x0100 on stored data; 0x8001, 0x0101, 0x0011, 0x1F01 on MSZIP; 0x1213, 0x12F3, 0x3203, 0xF203 on LZX window 18: the data decodes | built (EX5-8, EX14-3) |
| | `A_payload_of_65535_bytes_is_accepted` | An LZX frame followed by zero bytes up to 65,535: decodes | built |
| | `The_expansion_rule_stops_a_CAB_folder_after_64_MiB_above_1000_to_1` | `InvalidDataException` with `MemberLimits.ExpansionRatioText` at the first block after 64 MiB; a CAB folder of 64 MiB exactly, and one at 885 to 1, decode | `B:bomb-lzx` and its two controls |
| | `The_expansion_text_is_the_existing_sentence` | `MemberLimits.ExpansionRatioText` equals the sentence `UI_TEXT.md` §8.2 quotes; the existing expansion tests of the other formats pass unchanged | — |
| | `Produced_Consumed_LastConsumed_LastPayloadLength_and_Blocks_count_what_the_blocks_say` | Per block and in total | `M:Mszip` |
| | `PadPending_passes_the_LZX_decoder_s_property_through` | True after vector 1 as a one-block CAB folder; false for stored and MSZIP data | built |
| `CabRulesTests` (Core; the block half) | `Each_block_level_fixture_names_exactly_its_rule` | `ClassifyBlocks` returns the rule and the place of §3.2's table: a rule about a CAB folder or its blocks names the first CAB folder, in table order, that breaks it, and no file; the file range that ends beyond its CAB folder's data (`R:ro05i`) names the file entry and its CAB folder. `B1` whose CAB folders 1 and 2 each have a block with `cbUncomp` 0 gives `Folder` 1. `ClassifyHeader` has no finding for these fixtures, except for `R:ro15q` while the Quantum decoder is absent: there it returns `QuantumUnavailable`, and the row is asserted on `ClassifyBlocks` alone. The order of plan §4.5 ("The walk of level B"): `B1` with a block of `cbUncomp` 0 in CAB folder 1 and a file range beyond the data of CAB folder 0 gives `Folder` 1 and no file; `B1` with a fourth CAB folder that has one block and no file gives `UnownedBytes` for CAB folder 3; a cabinet whose only CAB folder has method 4 and a block of 50,000 payload bytes has 0 in `FolderOversizedBlocks`; `M:OnlyEmpty` with `cbCabinet` raised by 8 and eight bytes appended gives `NonStandardLayout` with `Folder` −1; a walk that meets a finding in CAB folder 0 still fills the facts of CAB folders 1 and 2 | Every `R:` fixture of level B; built from `B1` |
| | `Blocks_at_the_FDI_limit_pass_and_one_byte_more_is_OversizedBlock` | `cbData` 32,780 (MSZIP), 38,912 (LZX), 43,008 (Quantum): no finding; 32,781, 38,913, 43,009: `OversizedBlock`. A stored block cannot pass its limit without another finding: `cbData` 32,769 with `cbUncomp` 32,769 is `InvalidArchive` | built; `R:ro15a`, `R:ro15b`, `R:ro15q` |
| | `The_first_matching_row_of_level_B_wins` | A short block before the last together with an oversized block → `NonStandardLayout`; a record outside the file together with data after the last file → `InvalidArchive` | built |
| | `Block_facts_count_sizes_data_bytes_and_oversized_blocks` | The three lists of `CabBlockFacts` (`FolderUncompressed`, `FolderDataBytes`, `FolderOversizedBlocks`) equal the pins, one value per CAB folder. The record has no count of blocks without a checksum: the walk decodes no payload and judges no checksum, so the facts of `B:zero-csum` equal those of `B0` | `M:Mszip`, `B:zero-csum`, `B0`, `B:oversized-lzx` |
| | `Only_block_headers_are_walked_through_the_read_buffer` | A counting source serves no read above 65,524 bytes (C-CAB-READ-BUFFER) and at most `Length / 65,524 + 8` reads, also for 10,000 records of 9 bytes: a refill of the buffer, not a block header, is one read | `M:Lzx21`, `B:blocks-10000` |
| | `Runs_that_DamagedRuns_refuses_are_not_walked` | The finding is `InvalidArchive` with the first damaged CAB folder's index; the source serves no read inside a refused run; over all CAB folders at most `Length / 8` record headers are read, also when 100 CAB folders each claim 65,535 blocks in a file of 1 MiB | `B:run-shared`, `B:run-overlap`, built |
| | `Cancellation_is_seen_within_4096_records` | A token cancelled after the first read ends in `OperationCanceledException` before record 8,193 of 10,000 | `B:blocks-10000` |
| `CabWorkerPlacementTests` (Core) | `The_worker_project_compiles_no_file_of_the_browsing_folder` | `src/FileCat.Archives.Writing/FileCat.Archives.Writing.csproj` has no `Compile` item under `../FileCat.Archives/Cab/`; every worker-side CAB file of plan §5.1 that exists lies directly in `src/FileCat.Archives/Writing/` | the checkout's sources |
| | `Worker_side_CAB_files_use_no_path_probing_and_no_host_or_signature_code` | No file `src/FileCat.Archives/Writing/Cab*.cs` or `StrictCabCatalog.cs` names the namespace `FileCat.Archives.Cab`, `System.IO.File`, `System.IO.Directory`, `ICabFileAccess`, `CabDiskFiles`, `PeCabinetLocator`, `CompoundFileReader`, `MsiCabinetIndex`, `HostBudget`, `AuthenticodeSignature`, `CabAuthenticodeDigest` or `ISignatureTrustVerifier` (a source scan in the manner of `DebuggerBreakPolicyTests`). The scan covers the files that WP-W3, WP-W4, WP-L1 and WP-W6 add | the checkout's sources |
| | `Validation_console_and_harness_access_is_explicit_and_buildable` | Compare existing Core and Archives friend sets plus `FileCat.CabInterop` from WP-F1, `FileCat.ArchiveFuzzHarness` in Archives from WP-R7 (already in Core), and `FileCat.CabLzxBenchmark` from WP-L5. Build each out-of-solution console/harness with the actual linked sources when it first uses internal types. The isolated Writing project needs no extra friend. | checkout |

Also in this package: `CabConstantsTests` and `CabTextTests` gain their WP-R2 rows (§2.3).

WP-R2 tests two CAB folders whose minimum header runs are disjoint but a later record of the first claims bytes
in the second. Fail at that record before a payload read crosses the next start, retain the first folder's earlier
complete records and leave the second folder independently readable. Exercise the case in the WP-R3 reader.
Also supply one complete LZX frame whose enclosing uncompressed block promises one more byte. Reading all produced
bytes succeeds, then finalizing the complete folder fails CAB-E-LZX-SHORT. The WP-R5 Test keeps the decoded file
count and reports the outstanding block as a CAB folder error. WP-W3 strict admission refuses the cabinet.

### 2.5 WP-R3

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabReaderTests` (Core) | The methods of §4.2 | — | — |
| `CabConsumerTests` (Core), `CabEfsTests` (Core; W), `CabBrowsingUiTests` (App) | The methods of §4.1 | — | — |
| `ArchiveCabCompatibilityTests` (Core) | The first three methods of its table in §5.7 | — | — |
| `ListingNotesTests` (Core) | `A_reader_s_notes_are_kept_apart_from_warnings_and_leave_the_listing_complete` | A fake reader that implements `IListingNotes` with two notes and calls `warn` once: `ArchiveIndex.Notes` holds the two notes; `Warnings` holds the one warning and no note. The same reader without the warning: `CompleteListing` is true | fake reader |
| | `Notes_are_read_after_the_listing_was_enumerated` | A fake reader that adds its note while `List` runs: the index holds it | fake reader |
| | `A_reader_without_notes_lists_exactly_as_before` | `Notes` is empty; rows and `DetailsText` of three existing fixtures are unchanged (empty for files, "→ a.txt" for the generated TAR link) | `Rar5.rar`, `7Zip.LZMA2.7z`, generated TAR |
| | `EnumerateAsync_reports_notes_for_the_root_only_and_after_the_warnings` | A recording sink on the root sees `ReportIssue` for each warning and then `ReportNote` for each note; on a directory inside the archive it sees no `ReportNote` | fake reader with a directory |
| | `A_sink_without_ReportNote_receives_nothing_for_a_note` | A sink class that does not declare the member compiles and collects no issue from a listing that has notes only | fake reader |
| | `The_panel_s_listing_keeps_notes_and_clears_them_like_issues` | `ListingModel` on the root: `Listing.Notes` holds the notes and `Listing.Issues` is empty; after the model lists another location the notes are gone | fake reader |
| | `Member_details_show_in_the_Details_text_and_a_link_target_comes_first` | `ArchiveMemberTag.DetailsText` for details only, a link only, and both | fake reader |
| | `MemberDetails_is_left_out_of_JSON_when_null` | The serialized tag has no such property | — |
| `ListingNotesUiTests` (App) | `The_banner_shows_the_last_issue_when_there_is_one_and_the_notes_otherwise` | Notes only: the banner is the notes joined by one space. An issue and notes: the banner is the last issue. Neither: the banner is as it was | fake provider |
| | `Completed_listings_expose_bounded_notes_on_the_list_automation_peer` | Read the real `FileListAutomationPeer.GetItemStatus()` and `GetHelpText()` for complete roots with rows and without rows. Both contain the ordinary status and each applicable note once. With six safe short notes, both include the first four and CAB-N-10 for two. Exercise the 1,024-unit added-text bound with longer notes and CAB-N-10 for one. A partial or failed listing keeps its warning/error status, a focused member row never repeats root notes, and moving to a directory without notes clears them from both properties | fake provider |
| | `The_Details_column_can_be_chosen_for_any_panel_and_is_in_no_default_set` | `ColumnProfileSet.Choices` holds `("details", "Details", false, 180)` after "attr"; `Create` maps the key to `ColumnField.Details` and back; no default profile has the column. With the column chosen, a cabinet's file row shows CAB-D-10 and a link in a folder panel shows its target | `M:Mszip`, a folder with a link |
| `ArchiveFormatTests` (Core; extended) | `A_cabinet_is_known_by_its_suffix_and_by_its_signature` | `ByName`: "x.cab" and "x.CAB" → `Cab`; ".cab", "x.wixlib", "x.devicemetadata-ms" → null. `BySignature`: `MSCF` with `03 01` at 24 → `Cab`; version 1.2, 25 bytes only, `ISc(` → null | built |
| | `Damaged_archives_of_every_format_report_damage_never_other_errors` | Its seed list gains two cabinets (40 rounds each, as for the others) | `M:Mszip`, `M:Lzx18` |
| `FindTooltipTests` (App) | `The_inside_archives_tooltip_names_CAB` | The tooltip is CAB-F-01 | — |

CI check: on the package's pull request, which carries the label `full-ci`, the result file of `macos-archive-core`
lists `CabReaderTests` and the result file of the macOS leg of `portable-core` lists no class with `Cab` in its name
(§1.2). Stop condition of the package: a consumer of listings treats a note as an issue; the rows of §4.1 marked
"notes" are the proof that none does.

### 2.6 WP-R4

Exercise the disk seam on all three platforms and its in-memory equivalent. Open siblings relative to the selected parent, verify the entry/opened identity and pre-parse handle token, and swap the parent name, the leaf, or replace a held leaf with a link to its same target between listing and open/reuse. Each yields the held original object or an incomplete/changed listing. Include an exact match, two folded matches, denied enumeration, 65,537 entries, excess total name units, repeated resolution without growth, and a spooled CAB set with a plausible neighbor beside its spool. No spool directory is enumerated. Check stable rejected entries do not trigger perpetual refresh; appearance/replacement invalidates once. These are requirements for both R4 and the E2 external-MSI cases.

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabSetTests` (Core) | The methods of §4.3 | — | — |
| `ArchiveOpenNoFollowTests` (Core) | `A_regular_file_opens_and_is_verified_like_OpenShared` | `ArchiveFormats.OpenSharedNoFollow` returns a readable stream; `verifyOpened` is called with the path and the handle; the file can be read, written and deleted by others meanwhile | temporary file |
| | `A_link_in_the_final_component_is_refused_and_the_existing_opener_still_follows_it` (U; on Windows the junction row) | A symbolic link to a regular file: `IOException`; `OpenShared` on the same path opens the target. On Windows the final junction produces `IOException` or `UnauthorizedAccessException` before its target is read (plan §5.2.6) | `TemporaryLinkFixture` |
| | `A_directory_and_a_FIFO_are_refused` (the FIFO row U) | A directory: `IOException` on Linux and macOS, `UnauthorizedAccessException` on Windows. A FIFO: `IOException`, without waiting for a writer | temporary directory, FIFO |
| | `A_link_in_an_earlier_component_is_followed` | A file reached through a linked directory opens | `TemporaryLinkFixture` |
| `ArchiveVolumeRediscoveryTests` (Core) | `RAR_volume_sets_are_rediscovered_exactly_as_before` | For a multi-volume listing, removing a volume, adding one and replacing one give the same refresh or refusal texts as on the baseline commit (the three texts are pinned in the test from a run before the change) | `Rar5.multi.part01.rar` to `part06.rar` |
| | `A_reader_with_IVolumeRediscovery_is_asked_and_one_without_is_not` | Two fake readers; the delegate given to `KeepVolumes` is called at publication and at reuse only for the first | fake readers |
| | `Rediscovered_paths_are_compared_by_the_safety_comparer_and_tokens_still_count` | A path that differs only as `PathUtil.SafetyComparer` allows is equal; a changed token still refuses reuse | fake reader |
| `CabSetUiTests` (App) | `Unpack_of_a_selection_that_holds_a_whole_set_extracts_each_file_once` | Four cabinets selected: one `Extract` job with the ten files, from the first cabinet; each of the three later cabinets gives an ordinary notice with CAB-N-08 and no job; no "Archive warnings" question is asked | `M:SetMszip` |
| | `Unpack_of_a_later_cabinet_shows_its_note_and_extracts_nothing` | Unpack's `CollectSink` implements `ReportNote` and keeps the notes (row P27 of plan §2.4). The notice is CAB-N-08 with {name} = the first cabinet's file name, shown as an ordinary notice and not as an error; no job is submitted. For the second cabinet of `B:set-notes`, which is signed, the notice is its two notes, CAB-N-08 and CAB-N-06, joined by one space. For a cabinet without files and without a note the existing notice "… has no members to extract." stays. It also stays, followed by the warning as today, for a signed cabinet whose file table is cut before its first entry: that listing gave a warning (CAB-N-07) beside its note, so the note is not shown in its place | `M:SetMszip` cabinet 3; `B:set-notes`; `B:empty36`; built |

`ArchiveMultipartRarTests`, `ArchiveLegacyRarTests` and `ArchiveDiscoveryWarningTests` pass unchanged.
`CabTextTests.A_name_is_shortened_in_the_middle_to_80_characters` comes with this package (§2.3).

### 2.7 WP-R5

`CabTestCommandTests` (Core), `ProviderArchiveTestExecutorTests` (Core) and `CabTestUiTests` (App): the methods of
§4.4. The command texts:

| Class (project) | Method | Asserts |
|---|---|---|
| `CabCommandTextTests` (App) | `Test_archive_integrity_is_described_and_found_by_its_keywords` | The description of `CommandIds.TestArchive` is CAB-C-01; its keywords are the five of CAB-C-02; a command search for "test cab" finds the command |
| | `Unpack_is_found_by_cab` | The keywords of `CommandIds.Unpack` are the five of CAB-C-05 |

WP-E2 and WP-W8 add their methods to `CabCommandTextTests` (§2.13, §2.27). The ZIP cases of `ArchiveUpdateTests`
(its two `ArchiveTest` submissions) pass unchanged.

### 2.8 WP-R6

`CabInspectorTests` (Core) and `CabInfoViewUiTests` (App): the methods of §4.5. The reader and the digest:

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `AuthenticodeSignatureTests` (Core) | `Read_fills_the_facts_the_PE_inspector_shows` | `AuthenticodeSignature.Read(blob, facts)`: `Fields` holds "Signed by", "Issued by", "Certificate valid" and "Hash" with the fixture's certificate and SHA-256; `Certificates` has one row; `Algorithm` is SHA-256; `SignedHash` is the digest the fixture signed; `Signatures` is 1 | the blob of `S:structural` |
| | `It_reads_one_ContentInfo_and_ignores_what_follows` | With 0 to 7 zero bytes after the `ContentInfo`: the same facts | the blob |
| | `A_nested_signature_gets_the_prefix_and_raises_the_count` | The nested signer's fields carry the prefix "Nested signature: "; `Signatures` is 2 | the blob of `S:nested` |
| | `A_blob_that_is_not_PKCS_7_throws_and_keeps_what_was_appended` | `Read` throws only the two exceptions of `EMBEDDED_AND_SIGNATURES.md` §3.1. 64 `Random` bytes: `AsnContentException`, no field. A valid blob cut inside its signer part: `AsnContentException`, and the fields read before the cut are in the facts. A well-formed `signedData` whose certificate field holds bytes that are no certificate: `CryptographicException` from the certificate loader | built |
| `CabAuthenticodeDigestTests` (Core) | `The_digest_covers_the_four_ranges_of_FORMAT_A_9` | Equals a SHA-256 the test computes over bytes 0 to 3, 8 to 35, reserve bytes 0 and 1, and the end of the header to `cbCabinet` | `S:structural` |
| | `Bytes_outside_the_ranges_do_not_change_it_and_bytes_inside_do` | Changing bytes 4 to 7, reserve bytes 2 to 19 or a byte of the signature area keeps it; changing one byte of each range changes it | `S:structural` |
| | `SHA_1_SHA_256_SHA_384_and_SHA_512_are_computed` | Each equals the test's own computation | `S:structural` |
| | `Cancellation_is_seen_while_hashing` | A cancelled token ends `Compute` with `OperationCanceledException` | `M:Lzx21` with a signature added |
| | `Windows_own_signed_cabinets_match_their_signed_digest` (W, `FILECAT_CAB_SYSTEM_SIGNED=1`) | For every cabinet under the Windows directory that carries a signature: the digest equals the signed digest; at least one cabinet was checked | read in place (§3.5) |
| `InspectorFuzzTests` (Core; extended) | `Damaged_files_give_reports_with_warnings_never_exceptions` | New rows "cab" and "cab-signed" | `M:Mszip`, `S:structural` |
| `PeSignatureTableTests` (Core) | `A_signature_after_eight_other_entries_is_still_read` | A PE whose certificate table holds eight X.509 entries and then a SignedData entry shows the signer's fields and no warning, as before the reader moved (the limit is 8 signatures, not 8 entries) | built |
| | `Eight_signatures_in_the_first_entry_end_the_table` | A first entry with a signature and seven nested ones, then a second SignedData entry: "Signatures" is "8 (the others nested in the first)"; the second entry is not read | built |
| | `A_table_of_many_small_entries_stops_at_the_entry_bound` | A table of 1,000 empty SignedData entries gives exactly `PeInspector.MaxCertificateEntries` (64) warnings "The signature could not be read: …" | built |

`InspectorTests` and `InspectorCrossCheckTests` pass unchanged; add before/after PE report comparisons for multiple WIN_CERTIFICATE entries, sibling nested signatures, missing certificate, nonmatching signer identifier and malformed DER after an earlier readable entry (same fields, order and warning). Verify the CAB-only total cap, malformed trailing bytes and a SignedData with the wrong encapsulated OID cannot yield CAB-S-20; a changed PE report is the package's stop condition.

### 2.9 WP-R7

| What | Asserts or produces | Evidence |
|---|---|---|
| `ArchiveFuzzTests.Damaged_archives_are_refused_or_listed_never_crashed_on` (Core; extended) | The rows of §3.3 pass on the three platforms | `CABR-win-x64`, `CABR-linux-x64`, `CABR-osx-arm64` |
| `CabInteropReadTests.Every_cabinet_of_corpus_R_reads_to_its_recorded_bytes` (Core) | One row per entry of §7.1: names in order, sizes, SHA-256 of every member, the notes and warnings recorded | The same three |
| `CabInteropReadTests.Corpus_R_holds_every_variant_gate_G_READ_names` (Core) | The list of §7.1, which the class holds as data (`CorpusR`), has stored, MSZIP, LZX at each window 15 to 21, the three sets and the `B:` fixtures that R-19 names | The same three |
| The nine read-family fuzz targets of plan §7.4 (`cab-header`, `cab-reader`, `cab-set`, `cab-mszip-decoder`, `cab-lzx-decoder`, `cab-lzx-tokens`, `cab-test`, `cab-inspector`, `authenticode-signature`) | §6: 24 CPU-hours across the family, at least 2 in each target, every reach counter of the CAB read family at 1,000 or more, no open finding | `CABR-fuzz` |
| Corpus R | The `read` form of `CabInterop` (§7.4) on the three test machines | `CABR-interop` |
| The complete Core, App and platform suites | Each role supplies its complete §1.3 selections on the candidate to merge and its applicable required case receipts | `CABR-win-x64`, `CABR-linux-x64`, `CABR-osx-arm64` |
| The previous-release check, step 1 | §5.7 | With the three suite records |
| The CI floor | Keep both original floors. Verify each expected CAB case, including theory variants in the correct partition's TRX and its applicable platform outcome, against the checked-in inventory. A missing or skipped required variant fails at an unchanged aggregate count. | Row WP-R7 |
| Row N11 of plan §2.4 | `FileCat.Archives.csproj` gains `<InternalsVisibleTo Include="FileCat.ArchiveFuzzHarness" />`, the entry `FileCat.Core.csproj` already has; no other project file of the product changes. `CabWorkerPlacementTests.FileCat_Archives_grants_its_internals_to_the_fuzz_harness_and_to_no_other_new_assembly` (§2.4) pins the list. The harness builds; its CAB targets use the CAB types directly, implement `ICabFileAccess` and `ICabBlockSource`, and compile the test-side builders of §1.1 as linked source files; the existing targets keep their reflection and run as before | Row WP-R7 |
| The stage-1 documents of plan §8.5 (items 1, 4, 5, 6, 7, 10, 11, 13) | No xUnit test. The release text holds CAB-REL-01r and CAB-REL-02 word for word from `UI_TEXT.md` §7; the other documents hold the drafted sentences. Use §2.31’s register and CI controls in WP-R7 for the reading vehicle. The independent review compares the drafts | `CABR-review` |
| The independent review of stage 1 and its one follow-up | No open High or Medium finding. A finding that leads to a code change gets a regression test in the class of the code it touches | `CABR-review` |

The package ends with gate G-READ recorded as Passed and the merge of `cab/read` into `main` by one pull request with
the label `full-ci` (plan §8).

### 2.10 WP-Q1

Removed by the owner's decision of 1 December 2026 (plan §10.2, OQ-1): FileCat does not decode Quantum. No test of this package is written.

### 2.11 WP-Q2

Removed by the owner's decision of 1 December 2026 (plan §10.2, OQ-1): FileCat does not decode Quantum. No test, fixture or campaign of this package is written.

### 2.12 WP-E1

Exercise a mini cabinet and ordinary cabinet with the same numerical start ID, a fragmented 4,095-byte mini stream (64 mini sectors), a mini index outside the root mini stream, two stream maps which individually fit but together exceed C-CFB-CHAIN, and a separate cursor on each accepted stream. Assert complete bytes, a 16 MiB peak for chain-index arrays and CAB-H-04 on a cut. PE cases cover an overlay with no resources, an out-of-file certificate offset, a zero-record folder starting at its end, and an invalid overlay size followed by a real cabinet. MSI cases include an inconsistent table schema, a code-page-0 high-byte external name, malformed UTF-8 at 65001, and case-distinct external names.

The fixtures are built in the tests by `PeTestBuilder` and `CompoundFileTestWriter`, which this package creates
(§3.7). The locators and readers of this package take an `ICabSource`, so every test runs on a byte array or a
generated source; each makes its own `new HostBudget(length)`. The package also adds the form `make-msi` to
`CabInterop` and commits the installer-package fixture `H:msi`, built with it on the Windows test machine, with its
provenance record (§3.7; plan §8.3).

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `HostBudgetTests` (Core) | `Reads_are_refused_once_they_would_pass_the_larger_of_64_MiB_and_twice_the_file` | For a file of 1 byte: `TryRead` of 67,108,864 bytes in pieces is true and one byte more is false. For a file of 100 MiB the limit is 209,715,200 bytes; lengths from 128 MiB through `long.MaxValue` cap at 268,435,456 | — |
| | `The_4097th_candidate_is_refused` | 4,096 calls of `TryCandidate` are true, the next is false | — |
| | `Chain_steps_are_refused_once_they_would_pass_16777216` | `TryChainSteps` up to the sum 16,777,216 is true; one step more is false | — |
| | `Exhausted_is_set_by_the_first_refusal_and_stays_set` | False before; true after a refused call of each of the three kinds | — |
| `PeCabinetLocatorTests` (Core) | `A_cabinet_in_an_RCDATA_resource_is_found_with_name_range_and_details` | One `HostCabinet`: name `RCDATA-CABINET-1033.cab`, offset and length of the resource, details CAB-H-10 with {type} RCDATA, {name} CABINET, {n} 1033; `Cut` false | `H:pe-rcdata` |
| | `Names_follow_the_table_of_EMBEDDED_2_2` | A resource with the ID 7 → `RCDATA-#7-1033.cab`; numeric type 23 → `TYPE23-…` with {type} "type 23"; a named type → its name; the name "A B/C" → `A_B_C`; a name of 80 characters is cut to 64; two equal names: the second gets " (2)" before `.cab` | `PeTestBuilder` |
| | `Cabinets_in_the_overlay_are_found_and_decoys_skipped` | Two cabinets named `overlay-<offset as 8 upper-case hexadecimal digits>.cab`, each with CAB-H-11 for its offset in decimal; an `MSCF` with version 1.2 and a cabinet cut short are skipped, and the scan goes on at the next byte after each; a length is `cbCabinet`, extended by a signature area that fits | `H:pe-overlay` |
| | `The_overlay_ends_at_the_certificate_table` | A cabinet placed after the table's offset is not found | `PeTestBuilder` |
| | `The_scan_covers_16_MiB_and_a_found_cabinet_does_not_use_it_up` | Cabinet, 15,500,000 zero bytes, cabinet: both found; with 16,900,000 zero bytes, only the first is found and `Cut` is true. The scan limit is 16,777,216 bytes. | generated source |
| | `The_overlay_is_scanned_through_64_KiB_reads` | A counting source serves no read above 65,536 bytes during the scan; a cabinet whose `MSCF` lies across two reads (overlay offset 65,534) is found | `PeTestBuilder` |
| | `Sixty_four_cabinets_are_listed_and_the_cut_is_flagged` | 65 resources that are cabinets: 64 entries and `Cut` true | `H:pe-many` |
| | `A_range_that_an_earlier_resource_already_had_is_skipped` | 100 data entries with the same offset and size give one cabinet and one candidate | `H:pe-repeat` |
| | `Headers_that_lie_give_an_empty_list` | `e_lfanew` above 1 MiB; 97 sections; a section outside the file; no resource directory **and no overlay cabinet**; an optional-header magic that is neither 0x10B nor 0x20B: an empty list, no exception. `e_lfanew` of exactly 1 MiB and 96 sections are read | `PeTestBuilder` |
| | `Resource_loops_and_huge_counts_end_within_25000_entries` | A repeated (offset, level) is skipped; a finite backwards offset can be read; 65,535 claimed entries: the walk ends after 25,000 visits | `PeTestBuilder` |
| | `A_candidate_must_parse_inside_its_own_range` | A resource whose tables pass its size, one whose range leaves its section, one whose file table is damaged, and one with a nonempty run whose `coffCabStart` is at or beyond its limit are not entries | `PeTestBuilder` |
| | `Candidates_and_reads_count_against_the_budget` | 4,097 decoys that pass `LooksLikeCabinet` before a valid cabinet: the valid one is not found and `Cut` is true. Resources whose candidate tables cost more than 64 MiB of reads in a file of 1.2 MiB: `Cut` is true and a valid cabinet in a later resource is not found | `H:pe-candidates`, `H:pe-read-budget` |
| | `Cancellation_is_seen_per_entry_per_64_KiB_and_per_candidate` | A token cancelled at the first read ends the search with `OperationCanceledException` | `H:pe-many`, a 16 MiB overlay |
| | `PE32_and_PE32_plus_images_are_read` | Same entry from both | `PeTestBuilder` |
| `CompoundFileReaderTests` (Core) | `Version_3_and_version_4_files_list_their_root_streams` | `RootStreams` has the raw names, starting sectors and sizes; `RootClassId` is the installer class | `H:cfb-v3`, `H:cfb-v4` |
| | `Streams_in_ordinary_sectors_in_fragments_and_in_the_mini_stream_read_to_their_bytes` | `OpenStream` gives the bytes; the stream is seekable and read-only | `H:cfb-v4`, `H:cfb-fragmented`, `H:cfb-mini` |
| | `Streams_inside_storages_are_not_listed` | Only root-level streams | `CompoundFileTestWriter` |
| | `Header_values_outside_the_rules_are_refused` | Major version 5; sector shift 10; mini shift 7; cutoff 8,192; a FAT sector count that differs from the DIFAT's; more than 65,536 FAT sectors; more DIFAT sectors than the bound of `FORMAT.md` B.2: `Open` throws an `InvalidDataException` that is not a `NotAnInstallerPackageException` (steps 1 and 2 of `EMBEDDED_AND_SIGNATURES.md` §2.3) | `CompoundFileTestWriter` |
| | `A_compound_file_that_is_no_installer_package_throws_NotAnInstallerPackageException` | A sound compound file whose root entry has another class ID, and one whose entry 0 is not a root entry: `Open` throws `NotAnInstallerPackageException`, which is an `IOException` with the message "Not a Windows Installer package." (step 3) | `CompoundFileTestWriter` |
| | `Sector_numbers_outside_the_file_and_looping_chains_end_with_an_error` | A FAT loop, a DIFAT loop, a mini FAT loop: `InvalidDataException` within the step bound | `CompoundFileTestWriter` |
| | `A_looped_directory_tree_cannot_hang_the_reader` | Sibling links that form a cycle: the listing ends, each entry visited once | `CompoundFileTestWriter` |
| | `A_stream_shorter_than_its_size_fails_where_its_chain_ends` | Read error at that offset | `CompoundFileTestWriter` |
| | `More_than_16384_entries_and_chains_above_the_limit_are_refused` | A directory of 16,385 entries is refused by `Open` (`InvalidDataException`: a longer directory is damage of the package, `FORMAT.md` B.2); a stream of 4,194,305 sectors is refused by `OpenStream` (a generated source) | `CompoundFileTestWriter` |
| | `A_chain_that_needs_more_than_64_FAT_sectors_reads_to_its_bytes` | A version-3 file with 100 FAT sectors and a stream whose chain alternates among them: the bytes are right, and the counting source sees a FAT sector read twice | `CompoundFileTestWriter` |
| | `Chain_steps_are_charged_to_the_budget` | After `OpenStream` of a stream of 1,000 sectors the budget has charged all FAT transitions observed by the counting source, including repeat visits for cycle checks (at least 1,000 steps) | `H:cfb-fragmented` |
| | `Declared_sizes_are_checked_against_the_file_before_any_chain_index_is_allocated` | Review E-03 (`EMBEDDED_AND_SIGNATURES.md` §2.5, Allocation): a version-3 stream that declares 0x80000000 bytes with a start sector outside the file, and a mini stream whose root entry declares about 2 GiB with a start sector outside the file: `OpenStream` throws `InvalidDataException` and the thread allocates less than 1 MiB (a chain sized from the declared size is 16 MiB). With 16,383 such streams, and with 16,383 mini streams under that root: every `OpenStream` and `RetainStream` is refused within a bounded allocation, the budget holds no index, and `EmbeddedCabinetHostReader.Open` of the package stays bounded too. A `_StringData` stream that declares 16 MiB in a file of a few sectors makes `ExternalCabinets` null without an allocation of that size | `CompoundFileTestWriter`, `MsiTestTableWriter` |
| | `Mini_streams_whose_root_chain_is_broken_walk_it_once` | Twenty mini streams under a root whose chain is a cycle: the first open walks the root chain and fails as damaged; the other nineteen fail at once and use no further chain step of the host budget (E-03; CABE follow-up) | built |
| `MsiCabinetIndexTests` (Core) | `Stream_names_decode_by_the_three_ranges` | `4136 44F0 422F 41BE 4164` → "sample.cab"; `4840 3F7F 4164 422F 4836` → "_Tables" with `isTable` true | EX9-3 |
| | `The_Media_table_is_read_with_two_and_four_byte_sequence_columns` | `ExternalCabinets` returns `FCEXT1.CAB` for the rows `1, 2, '#sample.cab'` and `2, 3, 'FCEXT1.CAB'`, from both schemas | `H:msi-built` (EX9-7) |
| | `Three_byte_string_references_and_long_strings_are_read` | A pool with the top bit set; a string announced by a zero length | `H:msi-built` |
| | `External_names_come_in_row_order_without_repeats_and_stream_names_are_left_out` | Values that start with `#` are not returned; an exact repeat is returned once; distinct spellings remain for the exact-first lookup; a table with 70 external names returns 65 (64 requests plus proof of a cutoff); a repeated oversized pool string produces bounded rejected previews | `H:msi-built` |
| | `Unreadable_tables_give_null` | A string reference out of range; a wrong row width: `ExternalCabinets` is null | `H:msi-built` with a bad string reference |
| | `Pools_tables_and_row_counts_above_their_limits_make_the_table_unusable` | A pool of 16 MiB + 1; a `_Columns` stream of 1 MiB + 1; 65,537 `Media` rows: null. At the limits the table is read | `CompoundFileTestWriter` |
| | `A_name_in_another_code_page_is_returned_with_U_FFFD_for_each_high_byte` | A pool with code page 1250 and the cabinet name bytes `9E 65 6E 61 2E 63 61 62`: the value is returned in its row's place as U+FFFD followed by `ena.cab`; the ASCII names of the other rows are returned unchanged. A pool with code page 0 or 65001 decodes the UTF-8 name `C5 BE 65 6E 61 2E 63 61 62` to its characters. The host reader refuses a name with U+FFFD (§2.13) | `H:msi-built` |
| | `The_committed_package_has_exactly_the_recorded_streams` | `_Tables`, `_Columns`, `_StringPool`, `_StringData`, `Media`, `File`, `sample.cab` and nothing else | `H:msi` |

### 2.13 WP-E2

The host reuses WP-R4’s anchored observations. Exercise a hard link to the package, two concurrent cursors on one external file with independent offsets and disposal, an invalid external header after a valid 26-byte prefix, a newly present or replaced neighbor, a persistent rejected neighbor, a pinned-parent rename, and zero candidates before a search cutoff. Check CAB-H-06 or CAB-H-04 as appropriate and bounded rediscovery without perpetual invalidation.

The last package of the embedded extra: it also carries the extra's documents (plan §8.5 items 1, 4 and 6: the
ADR-07 clause, the Ctrl+PgDn sentence of `docs/CAPABILITIES.md`, CAB-REL-01e), one independent review with one
follow-up, and the merge of `cab/embedded` once gate G-EMB is Passed.

`EmbeddedCabinetHostReaderTests` opens the reader through `EmbeddedCabinetHostReader.Open(path, ICabFileAccess, ct)`
over `CabMemoryFiles` (§1.1), which holds the host file and the files beside it. A row whose fixture says "on disk"
goes through `ArchiveProvider` or `ArchiveFormats` on a temporary copy, because entering a member, the capabilities,
the volume witnesses and `ContainsCabinets` work by path.

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `EmbeddedCabinetHostReaderTests` (Core) | `A_program_file_lists_its_cabinets_and_each_opens_as_a_nested_cabinet` | `Format` CAB-H-13; `CabinetCount` is the number of members; members end in `.cab`, have no time, `Size` = `CompressedSize` = the cabinet's length and the details of §2.12; `SharesCursor` is false; two members opened at once read independently; `CabMemoryFiles` records one `OpenRead` of the host file, with `followFinalLink` true. On disk: entering a member lists its files and reads their bytes | `H:pe-both`, also on disk |
| | `An_installer_package_lists_its_streams_and_the_cabinets_beside_it` | `Format` CAB-H-14; `sample.cab` with CAB-H-12 and its {size}; `FCEXT1.CAB` with CAB-H-12x; note CAB-H-03; no warning; the file beside the package was opened with `followFinalLink` false and `ListNames` was called at most once | `H:msi` with `FCEXT1.CAB` beside it |
| | `Package_streams_are_found_by_content_in_raw_name_order` | Two cabinet streams are listed in the order of their raw directory names; a table stream, a stream under 36 bytes and a stream that only starts with `MSCF` are not; a stream whose starting sector an earlier stream had is skipped | `H:msi-built`, `H:cfb-shared-chain` |
| | `Member_names_end_in_cab_and_are_safe_and_unique` | A stream `Data1` → `Data1.cab`; a stream `x.CAB` keeps its name; an external file `setup.bin` → `setup.bin.cab`; a character outside `A–Z a–z 0–9 . _ -` becomes `_`; two equal names: the second gets " (2)" before `.cab` | `H:msi-built` |
| | `Mini_stream_and_fragmented_cabinets_spool_to_their_exact_bytes` | The member's stream and, on disk, the spool have the cabinet's SHA-256 | `H:cfb-mini`, `H:cfb-fragmented`, also on disk |
| | `A_file_without_cabinets_fails_with_CAB_H_01_and_a_compound_file_that_is_no_package_with_CAB_H_02` | Each text is an `InvalidDataException` with {name} = the file's name. `Open` of a file that starts with neither `4D 5A` nor the compound-file signature throws CAB-H-01. `Open` of a compound file that is no installer package turns the `NotAnInstallerPackageException` of step 3 into CAB-H-02. A program file without cabinets, a program file whose headers cannot be read, and a compound file that fails step 1 or 2 of `EMBEDDED_AND_SIGNATURES.md` §2.3 open with `CabinetCount` 0, and their `List` throws CAB-H-01 | `H:pe-none`, a text file, `CompoundFileTestWriter`, `PeTestBuilder` |
| | `External_cabinets_follow_the_neighbour_rules_and_each_failure_is_note_CAB_H_06` | Beside the package only: every recorded `OpenRead` of a sibling is a plain name of the package's directory with `followFinalLink` false. Not a member, each with one note CAB-H-06 whose {name} is the value of the `Media` table and whose {reason} is one of the five of `UI_TEXT.md` §8.4. A name the directory does not hold: "it was not found". Two names that match without regard to case, and none exactly, in a case-sensitive directory: "more than one file matches its name". A name whose `OpenRead` throws `IOException`, and one whose `OpenRead` throws `UnauthorizedAccessException`: "it could not be opened as a regular file". A file whose first 26 bytes do not satisfy `LooksLikeCabinet`: "it is not a cabinet". The values `sub\X.CAB`, `..` and `A:B.CAB`, a value with the character U+0081, the value with U+FFFD that `ExternalCabinets` returns for a name in another code page, and the package's own name: "its name is not one FileCat follows"; for none of these does `CabMemoryFiles` record a request with `followFinalLink` false. A name longer than 8.3, `LONGNAME1.CAB`, is opened and is a member | `H:msi-built` |
| | `Unreadable_tables_keep_the_package_s_streams_with_note_CAB_H_05` | The cabinet streams are listed; the note CAB-H-05 is present; no external cabinet is listed | `H:msi-built` with a bad string reference |
| | `A_package_whose_Media_table_has_no_rows_names_no_cabinet_beside_it_and_has_no_CAB_H_05` | A package built by `MsiTestTableWriter` without its Media stream (a table without rows has none) and with one cabinet stream: `MsiCabinetIndex.ExternalCabinets` gives an empty list, not null; the host listing lists the stream's cabinet, has no CAB-H-05 and is not cut | `MsiTestTableWriter` |
| | `At_most_64_cabinets_are_listed_and_the_cut_is_a_warning` | 65 resources; 65 package streams; 40 package streams with 30 cabinets beside the package, which count together: 64 members each time (in the last row the 40 streams and the first 24 files), and CAB-H-04 arrives through `warn`, so the listing is incomplete. With 64: no warning (C-HOST-CABS) | `H:pe-many`, built |
| | `Sixty_four_external_names_are_tried_whether_or_not_they_open` | A `Media` table with 65 external names, of which the first 64 name no file and the 65th names a cabinet beside the package: `CabMemoryFiles` records no request for the 65th name, no external member is listed, each of the 64 names has its note CAB-H-06, and CAB-H-04 arrives through `warn`. With 64 names, whether they open or not: no warning (C-MSI-EXTERNAL) | `H:msi-built` |
| | `An_exhausted_budget_ends_the_search_with_the_warning` | Candidates (4,097 decoys) and chain steps (8,000 streams over one chain): the cabinets found so far are listed, CAB-H-04 is a warning, and the listing ends within the test's time limit of 60 seconds | `H:pe-candidates`, `H:cfb-chain-steps` |
| | `A_version_3_cabinet_stream_of_more_than_2097152_sectors_is_listed_through_one_retained_chain` | Review E-02: a generated version-3 package whose one stream `big.cab` runs through 2,500,000 sectors of 512 bytes (between 2,097,152 and 4,194,304) and starts with `B0`. The 26-byte probe holds no index, `RetainStream` holds the stream's 2,500,000 indices once, and the budget still has room for the rest of C-CFB-CHAIN. The host listing lists the cabinet with the stream's size, is not cut and has no CAB-H-04 | generated source |
| | `Exactly_64_cabinet_streams_and_a_later_stream_that_is_no_cabinet_give_no_CAB_H_04` | Review E-06: 64 cabinet streams `DataNN.cab` and, after them in raw-name order, a stream `Binary.Icon` that holds arbitrary bytes or `MSCF` with version 1.2 (no candidate): the 64 are listed, the listing is not cut and has no CAB-H-04. A 65th cabinet stream in its place: 64 members and CAB-H-04 through `warn` (C-HOST-CABS) | `CompoundFileTestWriter` |
| | `An_elevated_FileCat_gets_note_CAB_H_07_and_cannot_enter_a_member` | Under `ProcessAuthorityScopes.ElevatedOrRoot(true)`: the note CAB-H-07 with {authority} = `ProcessAuthorityScopes.RunningAs`; entering a member throws the existing "Nested archives cannot be opened while FileCat runs … because they require a user-local spool." with the same authority; F5 of the member succeeds. Under `ProcessAuthorityScopes.Ordinary()` the note is absent | `H:pe-rcdata` on disk |
| | `The_host_file_and_its_external_cabinets_are_volumes` | `VolumePaths` is the host file, then the external cabinets that were opened; `Rediscover` returns the same paths resolved again without opening them; an external cabinet that appears, disappears or changes after the listing refuses reuse of the index | `H:msi` on disk |
| | `ContainsCabinets_answers_without_navigating` | `ArchiveFormats.ContainsCabinets(path, ct)` opens the reader, returns `CabinetCount > 0 || Cut` and disposes it without calling `List`. True for a program file with a cabinet; false for one without, for a program file whose headers cannot be read and for a compound file that fails step 1 or 2. Only the errors of `Open` pass through: CAB-H-01 for a file that starts with neither signature, CAB-H-02 for a compound file that is no package. For a damaged copy the answer is true, false, one of those two texts or an `IOException` of the read; no other exception leaves the call | `H:pe-rcdata`, `H:pe-none`, built, damaged copy; on disk |
| | `BySignature_gives_EmbeddedCabinets_for_MZ_and_compound_files_after_every_existing_test` | `4D 5A` and the compound-file signature give `EmbeddedCabinets`; the fixtures of every existing kind keep their kind | built; the fixtures of `ArchiveFormatTests` |
| | `A_member_copied_out_is_an_ordinary_cabinet_file` | The copied file equals the cabinet and opens by name | `H:pe-rcdata` on disk |
| | `A_reopened_host_computes_the_same_names_and_reports_a_name_that_is_gone` | Same names twice; after the file changes, the existing error `"<name>" is not in the archive.` | `H:pe-both` on disk |
| | `Damaged_hosts_are_refused_or_listed_never_crashed_on` | Rows `pe`, `msi`: 100 rounds of the damage of `ArchiveFuzzTests`, 60 s and 512 MiB per round, in memory. Each round ends with a listing, with an `InvalidDataException` or with an `IOException`; no other exception leaves `Open`, `List` or a member's stream | `H:pe-both`, `H:msi` |
| `EmbeddedCabinetWriteRefusalTests` (Core) | `No_location_of_either_kind_offers_a_write_capability` | For the host root, a member, a directory and a file inside a member: `GetCapabilities` has none of `Delete`, `TransferTarget`, `Rename`, `CreateDirectory`, `MoveSource` or the edit capability; `TryGetWriteTarget` is false | `H:pe-both`, `H:msi`, on disk |
| | `The_reasons_are_CAB_H_08_for_the_host_and_the_existing_one_inside` | Host root: `ReadOnlyReason` is CAB-H-08. Inside a member: "Archives inside other archives are read-only." | same |
| | `The_host_kind_has_no_write_profile_and_no_format_maps_to_it` | `WriteProfiles` has no `EmbeddedCabinets` key; `ReaderKind` returns it for no `ArchiveWriteFormat` | — |
| `EmbeddedCabinetUiTests` (App) | `Ctrl_PgDn_on_a_program_file_with_a_cabinet_opens_the_host_listing` | The tab's location has the session `EmbeddedCabinets` | `H:pe-rcdata` |
| | `Ctrl_PgDn_on_a_file_without_a_cabinet_shows_the_reason_and_stays` | A program file without one: the notice CAB-H-01; a compound file that is no package: CAB-H-02; the location is unchanged | `H:pe-none`, built |
| | `Enter_on_exe_and_msi_keeps_its_meaning` | No navigation into the file | `H:pe-rcdata`, `H:msi` |
| | `Unpack_and_Find_do_not_look_inside_program_files` | Unpack offers nothing for them; a Find inside archives reports no member of them | `H:pe-rcdata` |
| | `Change_commands_are_unavailable_with_CAB_H_08_in_the_host_listing_and_the_nested_reason_inside` | F5 in, F6, F7, F8, F2, F4: unavailable with the two reasons of `EmbeddedCabinetWriteRefusalTests` | `H:pe-rcdata` |
| | `F3_on_a_member_shows_the_cabinet_s_Info_view_without_a_Windows_state` | The Info view opens by itself; its "Status" is CAB-S-33 on Windows for a signed member and CAB-S-34 for an unsigned one | `H:pe-overlay` |
| | `Testing_inside_an_embedded_cabinet_shows_CAB_T_14` | The notice is CAB-T-14; no job is submitted | `H:pe-rcdata` |
| | `A_restored_tab_reopens_the_host_listing_and_a_member` | Both locations survive a save and load of the tab state | `H:pe-both` |
| `CabCommandTextTests` (App; added) | `Enter_is_described_and_found_by_its_keywords` | The description of `CommandIds.Enter` is CAB-C-03; its keywords are the six of CAB-C-06 | — |

The strict catalog's part of D-E02, that it admits only a cabinet that is the whole file, is proven in stage 3 by
`StrictCabCatalogTests.The_strict_catalog_admits_only_a_cabinet_that_is_the_whole_file` (§5.2, WP-W3); it is not part
of gate G-EMB.

The embedded fuzz family (`pe-cabinet-locator`, `cfb-msi`, `cab-host-reader`) runs its campaign in memory, with the
reach counters of plan §7.4: a cabinet found in a resource, in an overlay, in a package stream and as an external
cabinet,
and a budget of `HostBudget` exhausted (§6). Evidence of gate G-EMB: `CABE-tests` is the run of §2.12 and of this
table on the three machines; `CABE-readonly` is the run of `EmbeddedCabinetWriteRefusalTests` and of the App test of
change commands; `CABE-fuzz`; `CABE-review`. Stop condition: a location of either new kind reports any write
capability.

### 2.14 WP-S1

Exercise a read-sharing lease acquired before report parsing (`CabInspectorTrustTests.A_broken_signature_reference_asks_nothing`,
`The_inspector_passes_the_hash_of_the_area_it_read`; `CabinetTrustVerifierTests.No_writer_can_open_the_file_while_the_check_runs`).
Replace the viewer path with another unsigned CAB or another CAB with the identical signature area but different payload.
Compare the report with the originally held object, or obtain FileChanged
(`CabinetTrustVerifierTests.A_cabinet_put_at_the_viewer_s_path_after_the_lease_is_never_the_one_checked`). A modified hex
overlay forwarding LocalPath (`CabInspectorTrustTests.A_modified_hex_overlay_that_forwards_the_path_asks_nothing`), remote
junction (`CabinetTrustVerifierTests.A_cabinet_reached_through_a_link_to_a_network_folder_is_not_local`: a junction cannot
lead to a network folder, so the link is a directory symbolic link), unguardable ancestor
(`CabinetTrustVerifierTests.A_folder_of_the_path_that_cannot_be_guarded_gives_no_lease_and_no_check`), unknown change
evidence (`FatDriveRecordTests.A_signed_cabinet_on_FAT32_is_not_checked_and_says_why`: FAT32 keeps no change time; no volume
that gives a 128-bit file ID without change evidence is available to the tests) and an ordinary-token fallback
(`CabinetTrustVerifierTests.The_helper_runs_at_low_integrity_or_not_at_all`) never produce acceptance. Inject a second frame
(`CabinetTrustVerifierTests.A_second_frame_after_the_answer_is_Unavailable_and_ends_the_helper`), trailing byte, nonzero exit
after a valid reply (`Extra_output_or_a_nonzero_exit_refuses_a_valid_answer`), failure before/after the ready handshake
(`A_helper_that_fails_before_or_after_its_ready_frame_is_Unavailable`,
`A_helper_that_cannot_start_ends_early_or_answers_a_malformed_line_is_unavailable`), and cancellation while waiting for EOF
(`Cancellation_while_waiting_for_EOF_ends_the_helper_process`,
`The_helper_is_ended_and_released_after_a_check_a_time_out_and_a_cancellation`). Verify release of process/job/handles
(`The_helper_is_ended_and_released_after_a_check_a_time_out_and_a_cancellation`,
`The_native_helper_s_process_job_and_pipes_are_released_after_a_check_a_time_out_and_a_cancellation`,
`An_abandoned_exit_wait_stops_touching_the_process_after_disposal`). Inject two matching catalogs (first refused, second
accepted), SHA1-only membership even with a good embedded signature, and a failed catalog verification with no embedded
area. Assert the exact structural/Windows state pair
(`CabinetTrustTests.The_catalog_search_takes_the_first_accepted_catalog_and_the_state_pair_follows`). The fixed Windows
cases require no network or certificate-store change.

The last package of the signature extra: it also carries the extra's documents (plan §8.5 items 1, 3, 4 and 6: the
ADR-07 clause, the paragraph of ADR-06, the Windows sentence of `docs/CAPABILITIES.md`, CAB-REL-01s), one independent
review with one follow-up, and the merge of `cab/signature` once gate G-SIG is Passed.

`CabinetTrustVerifier(string helperPath, Func<string, string, ITrustHelper>? start = null)` starts the helper through
`start(executable, arguments)`, which returns an `ITrustHelper`: the process's `Input` and `Output` streams, bounded `WaitForExit` and `Kill()`. Without the argument, `start` is an adapter over
`RestrictedProcess.Start(executable, arguments, lowIntegrity: true, memoryLimitBytes: 1L << 30, requireLowIntegrity: true)`
(`EMBEDDED_AND_SIGNATURES.md` §3.3). The fault rows of `CabinetTrustVerifierTests` pass a scripted `ITrustHelper`,
called "stand-in" below; it records whether `Kill` ran. Integration tests requiring a verifier acquire a real temporary `FileContentSource` on Windows. The pure status-mapping tests remain platform-independent. The answer line is formatted and parsed by
`SignatureTrustAnswer` and the status text is chosen by `CabInspector.TrustStatus`, both in `FileCat.Core`, so their
tests run on the three platforms.

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabinetTrustTests` (Win; W) | `The_helper_answers_one_request_with_one_line_and_exits` | `FileCat.ShellHost.exe --verify-trust`: the ready message, then for a request of kind 6 the line `v1;800B0100;none;<16 hexadecimal digits>:<32 hexadecimal digits>`, at most 80 characters, whose identity equals the test's own `FileIdInfo` of the file; exit code 0 | `B0` |
| | `A_request_of_another_kind_ends_the_trust_mode_with_code_3` | A request of kind 1: no answer line; exit code 3 | `B0` |
| | `The_serve_mode_is_unchanged` | The existing `ShellHostTests` pass unchanged; in `--serve` mode a request of kind 6 ends the helper like any unknown kind | — |
| | `A_structurally_signed_cabinet_is_untrusted_and_a_changed_one_has_a_bad_digest` | Embedded result 0x800B0109; with one data bit flipped 0x80096010; for the cabinet whose link hash covers another number 0x80096010 | `S:structural`, `S:link` (EX16-4, EX13-3) |
| | `A_file_that_is_not_a_cabinet_answers_notcab` | `v1;notcab;none;…` for a recognized non-CAB subject; an identification API failure exits without a success frame | a FileCat-built PE and a text file |
| | `The_helper_runs_at_low_integrity` | The helper process's integrity level is low while it answers, when started as the verifier starts it | `B0` |
| | `The_request_carries_the_no_window_no_revocation_and_cache_only_flags` | The `WINTRUST_DATA` that `CabinetTrust` builds, for the file call and for the catalog call: `dwUIChoice` 2, `fdwRevocationChecks` 0, `dwProvFlags` 0x1010, `dwStateAction` 1 and then 2, the cabinet subject GUID, and the helper's own handle; `CabinetTrust.Verify` makes the verify call and then always the close call with the same action, choice, subject and flags, also after the verification failed, and returns the verification's result | — |
| | `The_guard_verdict_is_the_offline_code_of_a_chain_that_needs_a_root_not_installed` | `CabinetTrust.GuardVerdict` of a chain error status: none for 0, 0x1 and 0x04000000 alone; 0x800B0109 for 0x20 and 0x21; 0x800B010A for 0x10000 and 0x10021; 0x800B0111 for 0x04000020 and 0x04010000. `GuardChainFlags` is 0x104 (`CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE | CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL`) (CABS Q-3); `CERT_CHAIN_PARA` as the helper declares it keeps its nested alignment on 64-bit Windows: the requested usage at 8, the OID array at 24, 32 bytes. `CabinetTrust.StampVerdict` gives 0x80096005 (TRUST_E_TIME_STAMP) wherever `GuardVerdict` gives a code and none elsewhere; the signer stores are ROOT, TRUST, CA and MY (CABS Q-6; Root first, as trust sandbox run 4 listed them); `RootBits` is 0x10020, `DistrustBit` 0x04000000, `TimeStampTimeFlag` 0x200 (`CERT_CHAIN_TIMESTAMP_TIME`), and `ftTime` of CRYPT_TIMESTAMP_INFO as the helper declares it is at 72; `LowerQualityFlag` is 0x80, `OtherChainNeedsRoot` 0x80000000, and CERT_CHAIN_CONTEXT's lower-quality count and array are at 24 and 32 | — |
| | `The_root_guard_builds_the_chains_of_every_signer_and_of_its_time_stamp_with_root_update_off` | With a scripted chain call that records each build (certificate, flags, usage, validation time, additional store): a countersignature that verifies gives the signer's chain for code signing at the signing time with 0x104 and 0x304, then the countersigner's for time stamping the same two ways; a verdict on both countersigner builds gives 0x80096005, on one only `RootNotAdded` (guard review G-01). A token that verifies gives the signer's chains at the token's time with the token's certificate in their store (G-02), the token signer's without a usage at the current time and for time stamping at the token's time both ways, and 0x80096005 for a verdict on the token signer (G-07); with both kinds, only the countersignature decides and a verdict on the token's chains alone gives `RootNotAdded`; a countersignature that does not verify gives current-time chains and 0x80096003 before the signer's code; two SignerInfos are each chained and the first deciding chain that fails gives the code; a token whose certificate is only in the message's bag is chained; an unsigned cabinet builds no chain | `S:structural` with the signers and time stamps of `CabSignedFixture.Variant`, built |
| | `Two_time_stamps_of_a_kind_are_both_chained_and_the_second_decides_nothing_known` | Two countersignatures: both countersigners are chained, a verdict on the second's alone gives `RootNotAdded`, on the first's 0x80096005 (G-03). Two tokens: Windows verifies neither (it answers 0x57), so the signer is chained at the current time and a missing root anywhere gives 0x57. A token without a SignerInfo builds no token chain and lets Windows be asked (G-08) | `CabSignedFixture.Variant` with second time stamps, built |
| | `The_chain_walk_answers_only_what_Windows_is_known_to_answer` | `CabinetTrust.ChainWalk`: the first deciding chain that fails by its root bits alone gives its code (0x800B0109, 0x800B010A, 0x80096005), and a distrusted first signer's chain (0x04000020, run 11's 0x04000024) 0x800B0111, also with a later root failure; a deciding chain with another error before or after it (run 8: a later signer's distrust), distrust after another signer (run 11: `CERT_E_REVOKED`) or in a time stamp's chain, a root failure with another bit, two candidate builds that differ before an answer, or after one where either could change it (V2-04), or a root needed only by an undeciding chain give `RootNotAdded`, or `DistrustedNotChecked` (0xA0CA0002) where every chain that needs a root is distrusted, also after nested signatures (R-05); no root needed gives none; `OtherChainNeedsRoot` alone gives `RootNotAdded`, with 0x20 the selected chain's 0x800B0109; an error before the chains comes first (G-04) | — |
| | `A_signer_certificate_in_a_signer_store_is_found_after_the_message_s_and_chained_with_that_store` | Through the seam that takes the signer stores, an in-memory store with the signer's certificate (which the message lacks): the signer is found and chained with that store in its additional store, and 0x20 gives 0x800B0109; without the store no chain is built and Windows is asked (VN-1; G-07) | `CabSignedFixture.Variant` without the signer's certificate, an in-memory store |
| | `A_lookup_that_misses_the_message_puts_the_signer_stores_into_every_chain_of_the_message` | Through the seam that takes the signer stores, an in-memory store with the second signer's and the countersigner's certificates: a second signer missing from the message puts the store into both signers' chains; a countersigner missing from it is found there, its countersignature verifies, and the signer's and countersigner's chains see the store; with no lookup missing the message no chain sees it (trust sandbox run 4) | `CabSignedFixture.Variant` without the second signer's or the countersigner's certificate, an in-memory store |
| | `A_verified_token_s_certificates_are_in_every_chain_of_the_message` | Two signers, the stamped one with a token over the signature of the SignerInfo encoded first: the token verifies, and the other signer's chain and the stamped signer's chains, at the token's time, have the token's certificate in their store; the guard declines (`RootNotAdded`), since against its own SignerInfo's signature the token fails (V2-12) | `CabSignedFixture.Variant` with `TokenOverSecondSignature` |
| | `A_time_stamp_chain_that_fails_before_a_later_signer_s_failing_chain_gives_the_time_stamp_s_answer` | Two signers, the countersigned one first (`SecondSignerFiller` pads the other so that it sorts after it): the signer, its countersigner and then the second signer are chained; the countersigner's root missing gives 0x80096005, the second signer's 0x800B0109, both 0x80096005, as Windows answered in trust sandbox run 12 (V2-11) | `CabSignedFixture.Variant` with `SecondSignerFiller` |
| | `A_signer_store_certificate_that_may_issue_a_bag_certificate_is_chained_and_its_missing_root_declines` | A bag certificate issued by a test CA that is not in the bag: with that CA in the injected signer store, the guard chains it like a bag certificate and its missing root (0x10000) gives `RootNotAdded`; with an empty store, nothing of it is built and Windows may be asked (R-01) | `CabSignedFixture.Variant` with `IssuedCertificate` |
| | `The_signer_store_walk_goes_on_to_issuers_issuers_starts_from_signers_and_stamps_and_shares_the_cap` | F-5 of the follow-up to the focused verification, through the injected signer store: the issuing CA there only as cross-certified by a test upper CA, with the upper CA, gives `RootNotAdded` for the upper CA's missing root and Windows may be asked without it (two levels); with the signer's certificate only in the store, a store certificate of the signer's subject cross-certified by the upper CA is chained like a bag certificate and its missing root declines, and likewise from the countersigner's certificate (`StampFlaw.WithoutCertificate`); a bag at `MaxBagCertificates` with the issued certificate may be asked, and the issuing CA found in the store makes one more, so the chains are unknown and the guard declines; a store search that ends with E_INVALIDARG (the `store` injection point) ends the check | `CabSignedFixture.Variant` with `IssuedCertificate`, `SignerCertificate = false` (with `UnrelatedCertificate`), `ExtraCertificates`; test-made upper CA and cross-certificates |
| | `A_signature_carrying_more_certificates_than_the_guard_chains_declines` | A bag of `CabinetTrust.MaxBagCertificates` certificates (the signer's and 63 self-signed others) is chained whole and Windows may be asked; one more makes the guard decline (`RootNotAdded`) after as many bag builds, with no root missing (V2-08) | `CabSignedFixture.Variant` with `ExtraCertificates` |
| | `A_token_on_a_later_SignerInfo_whose_check_depends_on_the_signature_taken_declines` | Two signers, the stamped one encoded second: a token over its own SignerInfo's signature (which Windows 26100 answered `NTE_BAD_HASH` for, checking it against the first SignerInfo's; Q-6 host parity) and one over the first SignerInfo's signature give `RootNotAdded` with or without a missing root, the signer chained at the current time in the first (V2-12: another build may check a token against its own SignerInfo's signature); a token on the first SignerInfo, alone or with the second signer padded to sort after it, gives 0x80096005 for its stamper's chain and 0x800B0109 for the second signer's | `CabSignedFixture.Variant` with and without `TokenOverSecondSignature`, and with `SecondSignerFiller` |
| | `A_token_signer_s_first_chain_is_built_with_the_stores_Windows_may_have_had_when_it_verified_the_token` | The signer found only in an in-memory signer store, then a valid token: the token signer's chain without a usage is built with the message's and the token's certificates and with those and the store's; a verdict on the second build only gives `RootNotAdded`, on both 0x80096005 | `CabSignedFixture.Variant` without the signer's certificate, with a token |
| | `A_token_s_signer_is_looked_up_in_the_token_and_the_message_only` | With the signer's certificate only in an in-memory signer store and a token without its signer's certificate, the token's signer in the store too: the token does not verify, Windows is asked with no root missing, and with one missing the answer is `CRYPT_E_NOT_FOUND` (0x80092004), as Windows answered in trust sandbox run 10 for a token signer only Root, CA or the user's My held, also after a signer's lookup had missed the message; with the signer in the message, likewise | `CabSignedFixture.Variant` without the signer's and the token's certificates, in-memory stores |
| | `A_nested_signature_is_chained_when_the_primary_one_may_fail_and_a_root_it_needs_makes_the_guard_decline` | A nested signature by the second signer: with every primary chain fine it is not walked; with the primary signer's chain not time valid it is chained, with the primary message's certificates and its own, and a root it needs gives `RootNotAdded`, none Windows asked; under a primary signature that does not verify it is walked too, and a root it needs gives `RootNotAdded`, not `TRUST_E_NOSIGNATURE` (trust sandbox run 5; host parity) | `CabSignedFixture.Variant` with `Nested` |
| | `Nested_signatures_beyond_the_most_the_guard_walks_leave_Windows_unasked` | Signatures nested `MaxNested` deep under a primary signer whose chain is not time valid are walked and Windows is asked; one level more gives `RootNotAdded` | `CabSignedFixture.Variant` nested 32 and 33 deep |
| | `Signed_content_that_is_no_indirect_data_has_no_signature_for_Windows` | Signed content that does not decode as SPC_INDIRECT_DATA, with the test root not installed: `TRUST_E_NOSIGNATURE` (0x800B0100), as Windows answers it (host parity), not `TRUST_E_BAD_DIGEST` | `CabSignedFixture.Variant` with `UndecodableContent` |
| | `A_countersignature_without_a_signing_time_is_chained_for_code_signing_and_decides_nothing` | A countersignature that verifies without a signing time: its signer is chained for code signing after the signer; when only that chain needs a root that is not installed, `RootGuard` and `GuardedEmbedded` give `SignatureTrustAnswer.RootNotAdded` (0xA0CA0001); a signer's verdict comes first; with a changed payload the answer is 0x80096010 (CABS Q-6) | `S:structural` with `StampFlaw.WithoutTime`, built |
| | `A_signer_s_time_stamp_is_its_first_countersignature_or_else_its_first_token` | `CabinetTrust.Stamp`: the first countersignature, also after a token; else the first token; none without either (CABS Q-6) | — |
| | `The_guard_s_chain_build_requests_the_usage_it_is_given` | `NativeChainCall` for a self-signed certificate whose only enhanced key usage is server authentication: `CERT_TRUST_IS_NOT_VALID_FOR_USAGE` (0x10) for code signing and for time stamping, not for server authentication nor without a usage; `CERT_TRUST_IS_UNTRUSTED_ROOT` (0x20) (CABS V-04) | a certificate made by the test |
| | `Every_certificate_of_the_bags_is_chained_and_one_that_needs_a_root_keeps_Windows_unasked` | A token and an unrelated certificate: the signer's, the token signer's and the unrelated certificates are chained once each with `BagChainFlags` (0x105), without a usage at the current time; a missing root (0x20) or partial chain (0x10000) in one of them alone gives `RootNotAdded` (the guard review's question 2, the trust sandbox's program experiment) | `CabSignedFixture.Variant` with a token and `UnrelatedCertificate` |
| | `The_guard_s_chain_build_marks_a_status_whose_other_chains_need_a_root` | `NativeChainCall` for a leaf whose CA certificate was issued twice, by two test roots, in an in-memory store: `OtherChainNeedsRoot` with 0x20; with one issuer only, not | certificates made by the test |
| | `The_guard_s_chain_build_checks_validity_at_the_time_it_is_given` | `NativeChainCall` for a self-signed certificate that expired a year ago: `CERT_TRUST_IS_NOT_TIME_VALID` at the current time, not two years ago, and its root not installed either way (G-01) | a certificate made by the test |
| | `The_root_guard_reads_the_signer_of_a_Windows_catalog` | The first catalog file of Windows' catalog store: at least one chain is built, each with 0x104 or, for a time-stamped signer's second build, 0x304, and the native statuses give no verdict | the system's catalog store |
| | `A_test_signature_s_root_is_not_installed_and_its_digest_is_checked_without_asking_Windows` | `CabinetTrust.GuardedEmbedded` with the native chain call: 0x800B0109 for the test signature, whose root is not installed; 0x80096010 for a changed payload and for a wrong link hash (the signer's signature and the subject interface package's digest, which Windows reports before a chain error); none for an unsigned cabinet | `S:structural`, built |
| | `A_signer_without_a_certificate_anywhere_is_not_chained_and_Windows_is_asked` | A message without SignerInfo, a signer whose certificate is in no store with an empty or with an unrelated bag, and two signers without certificates: no chain is built and neither `RootGuard` nor `GuardedEmbedded` answers, so Windows is asked; a first signer without its certificate and a second whose chain needs a root not installed: only the second is chained, and the answer is 0x80096002 (CABS Q-6) | `S:structural` without signer or certificates, built |
| | `Only_answers_Windows_was_seen_to_give_before_the_chains_are_given` | `CabinetTrust.IsObservedTokenFailure` holds for the token failures Windows was seen to report (`STATUS_INVALID_SIGNATURE`, `NTE_BAD_HASH`, `CRYPT_E_NOT_FOUND`, `CRYPT_E_INVALID_INDEX`, format refusals) and not for others; `CabinetTrust.DigestFailure` gives `TRUST_E_BAD_DIGEST` only for that code; a countersignature value that is no SignerInfo gives 0x80096003 with a root missing, as Windows answered it in the host parity, the signer chained at the current time, and lets Windows be asked without (V2-13) | `CabSignedFixture.Variant` with `CountersignatureValue` |
| | `Only_a_bad_signature_counts_as_a_signature_that_does_not_verify` | `CabinetTrust.Verified` with the last error set: `STATUS_INVALID_SIGNATURE`, `NTE_BAD_SIGNATURE`, `CRYPT_E_HASH_VALUE`, `CRYPT_E_AUTH_ATTR_MISSING` and a format refusal give `Fails`; a lack of memory and a provider's failure (`NTE_FAIL`, `NTE_PROVIDER_DLL_FAIL`, `E_FAIL`) throw with that code; `CRYPT_E_UNKNOWN_ALGO`, `NTE_BAD_ALGID`, `NTE_BAD_KEY` and no code give `Unknown` (V2-05, R-04); `CabinetTrust.EnumerationEnded` accepts `CRYPT_E_NOT_FOUND` and `ERROR_NO_MORE_FILES` and throws on any other code | — |
| | `Each_native_check_s_failure_is_handled_where_the_guard_makes_the_check` | `CabinetTrust.InjectedFailure` fails one native check at a time with a code from each of its lists, every chain needing a root: the signer's signature (`NTE_BAD_SIGNATURE` 0x800B0100, `CRYPT_E_UNKNOWN_ALGO` `RootNotAdded`, `NTE_NO_MEMORY` throws), the digest (`TRUST_E_BAD_DIGEST` 0x80096010, no code `RootNotAdded`), the bag enumeration's end (`E_INVALIDARG` throws), the countersignature (`NTE_BAD_SIGNATURE` 0x80096003; `CRYPT_E_UNKNOWN_ALGO` `RootNotAdded` with the signer and the countersigner chained at the stamp's time and at the current time; `NTE_NO_MEMORY` throws) and the token (`NTE_BAD_HASH` 0x80090002, `NTE_BAD_ALGID` `RootNotAdded`, `E_OUTOFMEMORY` throws) (R-04, R-06) | `CabSignedFixture.Variant` |
| | `Only_a_format_refusal_of_the_signed_message_lets_Windows_be_asked` | `CabinetTrust.IsFormatRefusal`: true for CRYPT_E_NO_MATCH, TRUST_E_NOSIGNATURE, TRUST_E_SUBJECT_FORM_UNKNOWN, CRYPT_E_BAD_MSG, CRYPT_E_INVALID_MSG_TYPE, CRYPT_E_BAD_ENCODE, CRYPT_E_ASN1_BADTAG and CRYPT_E_ASN1_EOD; false for CRYPT_E_FILE_ERROR, CRYPT_E_ASN1_MEMORY, CRYPT_E_ASN1_INTERNAL, CRYPT_E_ASN1_BADARGS, CRYPT_E_ASN1_ERROR, CRYPT_E_MSG_ERROR, SEC_E_INSUFFICIENT_MEMORY, NTE_FAIL, NTE_PROVIDER_DLL_FAIL, TRUST_E_SYSTEM_ERROR, NTE_NO_MEMORY, E_OUTOFMEMORY, E_FAIL, a sharing violation, access denied and 0 (CABS V-02) | — |
| | `A_cabinet_without_a_signature_Windows_can_decode_is_left_to_Windows_and_one_it_cannot_read_ends_the_check` | `RootGuard` builds no chain and has no answer for a cabinet without a reserve, with a 20-byte reserve that is no signature (zero bytes; bytes 1 to 20), with `R:ro20` references (offset `cbCabinet` + 8, an area 8 bytes short of the end, length 1), with a signature area of zero bytes, of DER that is no ContentInfo or of a ContentInfo of data, and with a signature truncated to half or whose first tag is SET: `CryptQueryObject` refuses each with CRYPT_E_NO_MATCH (CABS question 4). A signed cabinet held without sharing makes it throw `Win32Exception` 0x80070020 without a chain (CABS V-04) | built |
| | `The_check_asks_Windows_about_the_file_only_after_the_guard_and_never_when_it_has_a_verdict` | `CabinetTrust.Check` with a scripted chain call and a recording call of Windows: with status 0 the guard's chain comes first, then Windows' verify and close for the file (choice 1); with 0x20 no call of Windows for the file; the answer is 0x800B0109 either way (CABS SF-01) | `S:structural`, built |
| | `A_catalog_is_asked_about_only_after_the_guard_and_never_when_it_has_a_verdict` | `CabinetTrust.VerifyCatalogs` for a system file that a catalog lists and Windows accepts: with the native chain call, recorded, the guard's code-signing chain comes before Windows' catalog call (choice 2) and the result is 0, so Windows is asked only where the guard passed (CABS V-05); with 0x10000 the result is 0x800B010A and Windows is not asked (CABS SF-01) | a system file listed in a catalog |
| | `The_catalog_search_takes_the_first_accepted_catalog_and_the_state_pair_follows` | `CabinetTrust.SearchCatalogs` with scripted results per algorithm: two catalogs holding the file, the first refused (0x800B0109) and the second accepted, give 0 and SHA-1 membership is not asked; for an unsigned cabinet the state is CAB-S-03. SHA-1 membership only (no SHA-256 catalog) gives 0 after both searches; with a good embedded signature the state is CAB-S-02. A refused catalog (0x800B0004) and no embedded signature area give that code and CAB-S-04; the first refusal stays the result across both algorithms; no catalog gives null. A search that ends early disposes the enumeration it stopped. Each state goes through the helper's line (`SignatureTrustAnswer`) and `CabInspector.TrustStatus` | scripted |
| | `The_catalog_member_names_the_file_its_hash_and_the_catalog` | `CabinetTrust.CatalogMember` (the `WINTRUST_CATALOG_INFO` of the catalog call): its size, catalog version 0, the catalog's path, the hash's hexadecimal tag, the file's path and handle, the hash and its length, no catalog context, and the administrator context; the algorithms are SHA256 then SHA1 | `B0` |
| | `The_guard_s_answer_is_Windows_answer_for_every_test_signature` | For each of `TrustVariants` (70 signatures, two time stamps of a kind, a token without a SignerInfo, tokens on the SignerInfo encoded second, tokens checked after a lookup missed the message, time stamps whose signer is named by key identifier, signed content of another type or that does not decode, nested signatures by either signer under a primary one that passes, has a bad digest or a bad signature, a ContentInfo of data as a nested signature's, a token's or a countersignature's value (V2-06: Windows answers `CRYPT_E_INVALID_MSG_TYPE` for the nested one in place of the primary answer; V2-13: Windows answers `TRUST_E_COUNTER_SIGNER` for the countersignature), and two signers with the time-stamped one first (V2-11) among them, and each with a payload byte changed: signers with and without certificates in the message, bad signer signatures, countersignatures and tokens that verify and that do not, in either encoded order), `GuardedEmbedded` with the native chain call against Windows' own answer (`VerifyFile`, asked without the guard: no root program lists these test roots): the guard's answer is Windows', or it lets Windows be asked, or it declined (`RootNotAdded`); and it answered whenever it built a chain (CABS Q-3, Q-6) | `TrustVariants`, built |
| | `The_trust_sandbox_writes_its_inputs` (`FILECAT_CAB_TRUST_SANDBOX_INPUT`) | The trust sandbox's fixtures (`TrustVariants`) and the test certificates of their signers, countersigner, token signer and an unrelated one, written by one process (`eng/validation/cab-archive/trust-sandbox/Start-TrustSandbox.ps1`) | `TrustVariants` |
| | `A_trust_sandbox_stage_finds_the_guard_s_answer_to_be_Windows` (`FILECAT_CAB_TRUST_SANDBOX_CABS`, `FILECAT_CAB_TRUST_SANDBOX_OUT`) | In a stage of the trust sandbox, run as its standard user with test certificates in the machine's and the user's stores: for each cabinet the parity of `The_guard_s_answer_is_Windows_answer_for_every_test_signature`, written with the guard's chains. `check_trust_sandbox.py` then requires every stage, that every chain Windows built for a cabinet the guard let it be asked about was built by the guard first (the CAPI2 log), and that no stage changed the machine's stores | the trust sandbox's inputs |
| | `A_trust_sandbox_catalog_stage_records_the_guard_s_chains_before_each_Windows_catalog_check` (`FILECAT_CAB_TRUST_SANDBOX_CATALOG_FILES`, `FILECAT_CAB_TRUST_SANDBOX_OUT`) | In the trust sandbox's catalog stage, for each catalog that lists a system file: one line with the time of the guard's first chain of the catalog's signer and the time Windows was asked about the file against that catalog, so that `check_trust_sandbox.py` compares Windows' catalog chains with the guard's (the guard review's question 4); at least one line | system files of the sandbox |
| | `A_trust_sandbox_program_stage_records_the_guard_and_Windows_for_signed_programs` (`FILECAT_CAB_TRUST_SANDBOX_PROGRAMS`, `FILECAT_CAB_TRUST_SANDBOX_OUT`) | In the trust sandbox's program experiment (`Start-TrustSandbox.ps1 -Programs -ProgramRoots`): for each signed program, the guard's chains and then Windows' own check with the helper's flags, also where the guard would keep Windows from being asked, one line each; the store snapshots show whether Windows added a root (the guard review's question 2) | signed programs given to the run |
| | `The_guard_alone_surveys_its_answers_over_signed_files` (`FILECAT_CAB_GUARD_SURVEY`, `FILECAT_CAB_GUARD_SURVEY_OUT`; optional) | The guard alone (`RootGuard`, root auto update off, Windows never asked) over the listed files: one line each with its answer, time, chain builds and their flags, usages and statuses, for the decline rate on real signatures and its causes (V2-08) | files listed by the run |
| | `Windows_own_cabinets_give_the_states_of_EX7` (`FILECAT_CAB_SYSTEM_SIGNED=1`) | Select and identify in-place Windows cabinets showing at least one accepted embedded signature, one accepted catalog without an embedded signature and one with neither. Record the OS build and hashes. Compare the exact local offline native results on the same guarded bytes. Other system cabinets need not be accepted on every machine; lack of a required case leaves the lane unqualified | read in place |
| `CabinetTrustVerifierTests` (Win; W) | `A_checked_answer_gives_both_results` | `v1;00000000;none;<identity>` → `Checked`, 0, null; `v1;800B0100;00000000;<identity>` → `Checked`, 0x800B0100, 0; `v1;notcab;none;<identity>` → `NotACabinet` | stand-in |
| | `The_time_limit_is_10_seconds_plus_1_per_50_MiB_at_most_120` | The limit computed for a file of 0 bytes is 10 s; of 50 MiB 11 s; of 100 MiB 12 s; of 5,500 MiB and of 1 TiB 120 s | — |
| | `A_helper_that_does_not_answer_is_ended_at_the_limit` | A stand-in that stays silent, on a small file: after 10 seconds `Kill` ran and the outcome is `TimedOut` | stand-in |
| | `A_helper_that_cannot_start_ends_early_or_answers_a_malformed_line_is_unavailable` | `start` throws; the stand-in exits before the ready message; exits after it; answers a line that `SignatureTrustAnswer.TryParse` refuses (`v2;…`, a line of 81 characters, a result that is not hexadecimal, a line with a field missing, an empty line): `Unavailable` each | stand-in |
| | `An_answer_about_another_file_is_FileChanged` | The identity in the line differs from the verifier's own handle | stand-in |
| | `A_change_token_that_differs_after_the_answer_is_FileChanged` | While the stand-in holds its answer, the test changes the file's last-write time (an attribute change needs no write access to the data): `FileChanged` | stand-in |
| | `A_signature_area_other_than_the_one_the_inspector_read_is_FileChanged_and_no_helper_starts` | `signatureAreaSha256` of other bytes: `FileChanged`; `start` was not called. An unsigned cabinet with an empty hash goes on to the helper | `S:structural`, `B0` |
| | `A_file_held_open_for_writing_is_FileChanged` | Another handle with write access exists: `FileChanged` | `B0` |
| | `A_lease_leaves_other_programs_free_to_rename_into_the_folders_of_its_path` | While a lease of an unsigned cabinet is held, another program renames a file within the cabinet's folder, replaces a file there by rename, moves a file into it from another folder and creates a file in it, each without error; renaming the cabinet and renaming its folder both fail with a sharing violation | `B0` |
| | `A_sharing_conflict_on_a_folder_of_the_path_is_FileChanged` | Another program holds the cabinet's folder with delete access, so the lease, which shares reading and writing but never deletion, cannot open it: no lease and `FileChanged` (not `Unavailable`); after that handle closes, a lease is acquired and the outcome is `Checked` | `B0` |
| | `No_writer_can_open_the_file_while_the_check_runs` | While a blocking stand-in waits, a write open fails with a sharing violation and reads succeed and a delete/rename open is refused until the lease ends | `B0` |
| | `Cancellation_ends_the_helper_process` | A token cancelled while the stand-in is silent: `Kill` runs and `Verify` throws `OperationCanceledException` within 2 seconds; it returns no result | stand-in |
| | `An_abandoned_exit_wait_stops_touching_the_process_after_disposal` | The exit wait of the native helper (`GuardedProcessExit`) polls a stand-in process that never exits; once the helper is disposed, as `Verify` does after a time limit or a cancellation, the wait returns false with exit code -1 within 10 seconds of a 60-second wait and polls no more; a second disposal releases nothing again, and a later wait returns at once | — |
| | `A_second_frame_after_the_answer_is_Unavailable_and_ends_the_helper` | After a valid answer the stand-in sends another whole frame: the same answer again, an answer that accepts the file (0, 0), or an empty `Status.None`: `Unavailable` (0, no catalog), `Kill` ran, and the helper was released once | stand-in |
| | `A_helper_that_fails_before_or_after_its_ready_frame_is_Unavailable` | Before its ready frame, and in the answer's place after it, the stand-in ends with a failure code, sends a `Status.Failed` frame, or its pipe breaks (`IOException`): `Unavailable` (0, no catalog), `Kill` ran, the helper was released once. Before the ready frame nothing was written to the helper; after it, exactly one request of kind 6 and size 1 naming the held file's volume GUID path | stand-in |
| | `The_helper_is_ended_and_released_after_a_check_a_time_out_and_a_cancellation` | The stand-in is released (disposed once) before `Verify` returns: after a check (`Checked`); after a time-out, killed too; after a cancellation while `Verify` waits for the end of the output that follows a valid answer, killed too, with `OperationCanceledException` within 2 seconds. A start that returns only after the time limit, or after a cancellation, gets its helper killed and released as soon as it exists | stand-in |
| | `The_native_helper_s_process_job_and_pipes_are_released_after_a_check_a_time_out_and_a_cancellation` | Through the verifier's own start (the adapter over `RestrictedProcess.Start`): after a check by `FileCat.ShellHost.exe` (`Checked`, 0x800B0100, no catalog; exit code 0), and after a time-out (`TimedOut`) and a cancellation of a helper that sends its ready frame and never answers (`FileCat.WorkerProbe --verify-trust`; exit code 1, the job's end), the helper process has ended, and within 10 seconds no handle of the test process refers to it, to one of its threads or to its job, and the parent's ends of its pipes are closed | `B0` |
| | `A_cabinet_put_at_the_viewer_s_path_after_the_lease_is_never_the_one_checked` | The viewer opened a signed cabinet through a folder junction. After the lease is acquired, writing another cabinet over it and renaming one onto its name both fail, and the junction is pointed at another unsigned cabinet, then at one with the identical signature area over another payload. With `FileCat.ShellHost.exe` the report's status is the held cabinet's, CAB-S-06, while the cabinet now at the viewer's path has CAB-S-04 or CAB-S-05 of its own; a stand-in that answers about the cabinet now at the viewer's path and accepts it (0, 0) gives CAB-S-31 with the reason of `FileChanged` | `S:structural`, `B0`, `S:structural` with a flipped data bit |
| | `A_cabinet_reached_through_a_link_to_a_network_folder_is_not_local` (`FILECAT_TEST_REMOTE_FOLDER`) | A signed and an unsigned cabinet in a folder on a network share, opened through a local directory symbolic link (a path that names no server and no network drive): no lease, the outcome `NotLocal`, no helper start, and the status CAB-S-33 or CAB-S-34 | `S:structural`, `B0` |
| | `A_folder_of_the_path_that_cannot_be_guarded_gives_no_lease_and_no_check` | The cabinet's folder denies the user the right to traverse it as an object, while the cabinet still opens by its full path: no lease, the outcome `Unavailable`, no helper start, and the status CAB-S-31 or CAB-S-37 with the reason of `Unavailable` | `S:structural`, `B0` |
| | `The_helper_runs_at_low_integrity_or_not_at_all` | The verifier's own start runs `FileCat.ShellHost.exe` at low integrity (S-1-16-4096). For an executable it cannot start at low integrity it throws "The trust helper could not start at low integrity. No ordinary-token fallback was started." and starts nothing; a lease's `Verify` then gives `Unavailable`, and the status is CAB-S-31 or CAB-S-37 with the reason of `Unavailable` | `S:structural`, `B0` |
| | `A_check_leaves_the_picture_helper_untouched` | After a timed-out check the application's `ShellHostClient` has the same process, failure count and enabled state as before, and no `--serve` process was started | stand-in |
| `FatDriveRecordTests` (Win) | `A_signed_cabinet_on_FAT32_is_not_checked_and_says_why` (`FILECAT_TEST_FAT_DRIVE`) | A signed cabinet on the FAT32 drive: no lease, the outcome `NotLocal`, and the status CAB-S-33 (FAT32 gives no 128-bit file ID and keeps no change time, `EMBEDDED_AND_SIGNATURES.md` §3.3 step 1) | built, signed |
| `SignatureTrustAnswerTests` (Core) | `Format_writes_the_line_of_the_helper` | `Format` of (not a cabinet: false, embedded 0x800B0100, catalog null, volume serial 0x0123456789ABCDEF, a file ID of 32 digits) is `v1;800B0100;none;0123456789ABCDEF:` followed by the 32 digits; a catalog result of 0 is `00000000`; `NotACabinet` gives `v1;notcab;none;…`; the digits are upper-case and the line has at most 80 characters | — |
| | `TryParse_accepts_exactly_that_shape` | Every line that `Format` writes parses back to an equal value and formats to the same line. Refused, with false: `v2;…`; lower-case digits; 7 or 9 digits in a result; 15 digits in the serial; 31 digits in the file ID; a missing or an added field; a space or a line break anywhere; `notcab` with a catalog part other than `none`; an empty line; a line of 81 characters | — |
| `CabInspectorTrustTests` (Core) | `TrustStatus_is_the_pure_mapping_of_both_tables` | `CabInspector.TrustStatus(situation, result, carriesSignature, brokenReference)` returns the status text of every row of `EMBEDDED_AND_SIGNATURES.md` §3.4 for `CabTrustSituation.Asked` with a `Checked` result, CAB-S-31 or CAB-S-37 with the reason of the outcome for `Asked` with `TimedOut`, `FileChanged`, `Unavailable` and `NotACabinet`, and the texts of §3.5 for `NotWindows`, `NotALocalFile` and `NoVerifier`, for which the result is not read (two different results give the same text). With `brokenReference` true it returns CAB-S-32 in every situation | — |
| | `Each_row_of_the_table_after_a_Windows_check_gives_its_status` | With a fake `ISignatureTrustVerifier`, the "Status" field for each row of `EMBEDDED_AND_SIGNATURES.md` §3.4. (0, none) and (0, 0x800B0109) → CAB-S-01; (0, 0) → CAB-S-02; (0x800B0100, 0) → CAB-S-03; (0x800B0100, none) and (0x800B0100, 0x800B0109) → CAB-S-04; 0x80096010 with none, 0 and another code → CAB-S-05; 0x800B0109 → CAB-S-06; 0x800B010A → CAB-S-07; 0x800B0101, 0x800B0111, 0x800B0004 → CAB-S-08 with CAB-S-08a, CAB-S-08c, CAB-S-08d; 0x800B010C and 0x80092010 → CAB-S-09 with the code; 0x800B0109 and 0x800B0101 with catalog 0 → CAB-S-12 with the code | `S:structural`; `B0` for the rows without a signature |
| | `A_check_that_did_not_finish_gives_its_reason` (W) | `TimedOut`, `FileChanged`, `Unavailable`, `NotACabinet`: CAB-S-31 with the reason of the outcome for a signed cabinet, CAB-S-37 with the same reason for an unsigned one | `S:structural`, `B0` |
| | `A_check_the_helper_declined_says_Windows_might_add_a_root` | `CabInspector.TrustStatus` for `Asked` with a `Checked` result whose embedded code is `SignatureTrustAnswer.RootNotAdded` (0xA0CA0001): CAB-S-31 with the reason "Windows might add a root certificate to this computer to check it.", without a catalog, with an accepted one and with a refused one; for a file without a signature area whose catalog result is that code, CAB-S-37 with the same reason (G-06) | — |
| | `A_check_the_helper_declined_for_a_distrusted_certificate_says_so` | `CabInspector.TrustStatus` for `Asked` with a `Checked` result whose embedded code is `SignatureTrustAnswer.DistrustedNotChecked` (0xA0CA0002): CAB-S-31 with the reason "a certificate of the signature is distrusted on this computer.", with or without an accepted catalog; a declined catalog of a file without a signature area is CAB-S-37 with "a certificate of its signature is distrusted on this computer." (R-05) | — |
| | `The_lines_follow_what_is_shown` | CAB-S-10 when the reader's fields are shown; CAB-S-23 when the hash field is shown; CAB-S-24 when Windows accepts (0) and FileCat's field is CAB-S-21, and when Windows reports 0x80096010 and FileCat's field is CAB-S-20; no CAB-S-24 when they agree or no Windows result exists | `S:structural`, the same with a flipped data bit |
| | `The_inspector_passes_the_hash_of_the_area_it_read` | The fake receives the held `FileContentSource` at lease acquisition, then the SHA-256 of the parsed signature area at `lease.Verify`; the latter is empty for an unsigned cabinet | `S:structural`, `B0` |
| | `Nested_embedded_and_network_cabinets_ask_nothing` (W) | The fake verifier saw no call; the status is CAB-S-33 or CAB-S-34 | `S:structural` inside a ZIP, inside `H:pe-overlay`, and under a UNC path string |
| | `A_cabinet_the_helper_finds_on_no_local_volume_gives_the_state_of_one_that_is_not_local` (W) | A verifier that gives no lease and the outcome `NotLocal` (as for a cabinet behind a remote junction): the status is CAB-S-33 for `S:structural` and CAB-S-34 for `B0`, the verifier was asked twice and verified nothing; `TrustStatus(Asked, NotLocal, …)` gives the same two texts | `S:structural`, `B0` |
| | `A_broken_signature_reference_asks_nothing` | CAB-S-32; no `Verify` call. The lease may be acquired before the header is parsed (the WP-S1 rule that the exact file is held before any report is built), and it is released unused | `R:ro20` |
| | `A_modified_hex_overlay_that_forwards_the_path_asks_nothing` (W) | A `HexPatchOverlay` over a cabinet file, with one unsaved byte changed and the file's path as its `LocalPath`: `CabInspector.Inspect` and `Inspectors.Inspect` give CAB-S-33 for `S:structural` (whose field "Signed hash matches the file" is CAB-S-21, the edited bytes') and CAB-S-34 for `B0`; the verifier saw no call | `S:structural`, `B0` |
| | `Listing_copying_and_testing_never_ask_the_verifier` | Call count 0 after each | `S:structural` |
| `CabinetTrustWiringTests` (App) | `The_verifier_is_set_on_Windows_when_the_helper_exists_and_nowhere_else` | After the services are composed: on Windows with the helper executable present `Inspectors.TrustVerifier` is a `CabinetTrustVerifier`; without the executable, and on Linux and macOS, it is null | — |

The target `cab-trust-answer` exercises `SignatureTrustAnswer.TryParse` and `Format` (a parsed line formats back to
itself) and `CabInspector.TrustStatus`, all in `FileCat.Core`; it needs nothing of `FileCat.Platform.Windows` and
runs 2 CPU-hours (§6).
Evidence of gate G-SIG: `CABS-windows` is the run of `CabinetTrustTests` on the Windows test machine with
`FILECAT_CAB_SYSTEM_SIGNED=1`; `CABS-faults` is the run of `CabinetTrustVerifierTests`; `CABS-fuzz`; `CABS-review`.
Stop condition: the check needs a certificate store change, network access or elevation.

### 2.15 WP-W1

`ArchiveCabProfileTests` (Core): the methods of §5.1. `CabBudgetTests` (Core), each with a scripted worker in the
manner of `ArchiveTransformClientTests.Unsolicited_source_and_over_bound_stage_requests_are_refused_before_touching_streams`:

| Class | Method | Asserts |
|---|---|---|
| `CabBudgetTests` | `An_assessment_of_a_cabinet_may_read_four_times_its_length` | Reads that total 4 × `SourceLength` are served; the next byte is refused (C-CAB-PASSES-ASSESS) |
| | `A_transform_may_read_the_source_five_times_and_each_input_once` | 5 × original and 1 × each input are served; one byte more of either is refused (C-CAB-PASSES-SOURCE, C-CAB-PASSES-INPUT) |
| | `The_smallest_cabinet_output_is_36_bytes` | A receipt of 35 bytes is `ProtocolViolation`; 36 passes the length check (C-CAB-MIN-OUTPUT) |
| | `The_ten_formats_keep_their_pass_counts` | TAR 3, 7z 6 (and 5 for assessment), the others 4; input passes RAR5 2, 7z with BCJ2 4, the others 1; a format value of 999 throws in each of the three switches |
| `CabProfileCopyTests` | `A_cabinet_profile_rebuilt_without_its_Cab_options_is_refused_and_with_them_is_equal` | For `ForCab(Preserve, level: 3)` and `ForCab(Lzx, 21, 2)`: a profile built from `Format`, `Version`, `CompressionLevel`, `DictionaryBytes`, `SevenZip` and `Rar5` alone throws `InvalidRequest`; with `cab:` added it equals the original (row P15 of plan §2.4). The path through `PrepareNativeArchiveCommandAsync` is asserted in §5.6 |

Also: `python -I eng/validation/archive-writing/sevenzip-feasibility/verify_profile_contracts.py <export root>` prints
PASS for 79 profiles, the 60 existing ones and the 19 CAB profiles of §5.1; the release-manifest tool lists `Cab` with
`profileVersion` 2 and `encodedBytes` 52 for `ForCab(Lzx, 21, 2)`. `CabConstantsTests` gains its WP-W1 rows: the
three pass constants of `ArchiveCabBudget` and C-CAB-MIN-OUTPUT (§2.3).

### 2.16 WP-W2

`ArchiveInputAttributesRegressionTests` and the extended `ArchiveTransformWireTests`: §5.7. The captures:

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `WindowsArchiveAttributeCaptureTests` (Win; W) | `Capture_reads_the_four_attributes_through_the_open_handle` | Rows read-only, hidden, system, archive, all four, none: `DosAttributes` is 0x01, 0x02, 0x04, 0x20, 0x27, 0; other attributes of the file (compressed, not content indexed) never appear | temporary files |
| | `The_attributes_are_those_of_the_captured_handle_not_of_a_later_path_lookup` | Changing the file's attributes after the capture does not change the observation | temporary file |
| `ArchiveInputAttributesCaptureTests` (Core) | `Unix_capture_stores_archive_and_read_only_from_the_owner_s_write_bit` (U) | Modes 0644 and 0755: `DosAttributes` 0x20; modes 0444 and 0555: 0x21 | temporary files |
| | `An_owned_edit_input_carries_no_DosAttributes` | The reviewed CAB edit descriptor projects the replacement to null on each platform, both for native `IArchiveOwnedEditInput` and the path-backed session. The working file may be read-only (and hidden on Windows). An ordinary capture of the same bytes preserves its observed bits | a working copy |
| | `The_observation_passes_the_value_to_its_input_and_Matches_ignores_it` | `ArchiveFileObservation.Input(id).DosAttributes` equals the observation's value, null included; two observations that differ only in `DosAttributes` match as before | — |

### 2.17 WP-W3

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `ArchiveCabMetadataTests` (Core) | `The_record_is_schema_attributes_date_time_and_the_name_bytes` | `Encode` for `b.txt` of `B0`: `01 20 00 2F 5C 5D 6C 05 00 62 2E 74 78 74` (14 bytes); all 16 bits of `attribs` are kept; `Decode` returns the four values | `B0` |
| | `Decode_refuses_another_schema_length_or_a_name_that_maps_elsewhere` | Schema 2; a missing byte; an extra byte; name length 0 and 256; name bytes whose `CabNames.Decode` differs from the member's `Name`: `ArchiveManifestMember.Invalid()` | built |
| | `The_record_holds_no_CAB_folder_index_and_no_offset` | The metadata of a file is byte-identical in two cabinets that place it in different CAB folders and offsets | `B1`, built |
| `ArchiveCabFeaturesTests` (Core) | `The_layout_is_46_bytes_plus_10_per_CAB_folder` | Every field of plan §5.6 at its offset for a cabinet of three CAB folders; length 76; `FolderCount` 3 | `B1` |
| | `The_signature_bit_and_the_reserve_digest_are_set_from_the_header` | `CarriesSignature` true for `S:structural`; the SHA-256 of the 40 reserve bytes for `M:Reserve`, of the empty string for `B0` | `S:structural`, `M:Reserve`, `B0` |
| | `Validate_refuses_other_schemas_lengths_count_sums_and_values_the_catalog_refuses` | Schema 2; length 45 and 77; file counts whose sum differs from the member count given; 1,025 CAB folders; method 4; a set flag; an unknown header flag | built |
| `StrictCabCatalogTests` (Core) | The methods of §5.2 | — | — |
| `ArchiveWitnessWireTests` (Core) | The methods of §5.7 | — | — |
| `CabRefusalWordingTests` (Core) | The catalog half of §5.4 | — | — |
| `CabAssessmentPipelineTests` (Core; worker collection) | `A_real_worker_assesses_a_cabinet_with_members_features_and_witnesses` | Members in file-entry order with SHA-256; features; one `ArchiveCabFolderWitness(Sha256, RunBytes, BlocksWithoutChecksum, IncorrectZeroChecksums)` per CAB folder. `RunBytes` is the number of bytes of the CAB folder's `CFDATA` records, headers, reserves and payloads, equal to the pinned data bytes, and 0 for the CAB folder without data of `M:EmptyFolder`; each lies between 0 and the source length, and their sum is at most the source length (plan §5.5.2 step 1). `BlocksWithoutChecksum` is 0 for `B1`, the block count for `B:zero-csum`, and 1 for `B:csum-computes-zero`, whose computed field is zero. `IncorrectZeroChecksums` is zero for this last case, and equals the block count for `B:zero-csum`. The profile is the requested `ForCab(Preserve, level: 3)` | `B1`, `M:Lzx21`, `M:Reserve`, `M:EmptyFolder`, `B:zero-csum`, `B:csum-computes-zero` |
| | `A_real_worker_refuses_each_refusal_fixture_with_its_wire_reason` | The reason of §3.2's table for every `R:` fixture; the child is reaped | Every `R:` fixture |
| | `Fresh_verification_requires_every_required_witness` | With real verification workers. A stage whose raw CAB folder differs from the source in one reserve byte, or in one checksum field, while the manifest still matches: the observed `Sha256` of that CAB folder differs from the required witness, and the result is `VerificationFailed` with CAB-V-01 attached under `ArchiveWriteMessages.UserMessageKey`. The parent checks the observed run length against the physical records and compares the complete source and stage runs. A worker claiming the old hash and length over altered physical bytes also fails. The unchanged stage passes | built from `M:Reserve` |
| | `Fresh_verification_requires_a_checksum_on_every_block_of_an_encoded_CAB_folder` | With real verification workers. A stage in which one block of a CAB folder listed in `encodedFolders` stores the checksum 0 while its computed checksum is not 0: its `IncorrectZeroChecksums` and `BlocksWithoutChecksum` are both 1, and the result is `VerificationFailed` with CAB-V-02 attached under `ArchiveWriteMessages.UserMessageKey`. The same stage with that CAB folder not listed passes, when verified under the matching raw proof. A listed CAB folder whose block stores its computed zero has counts (1,0) and passes the encoded-field check | built from `B1`, `B:csum-computes-zero` |
| | `The_verification_worker_also_sends_the_witness_record` | `observed.FolderWitnesses` has the features' count, and for an unchanged stage each witness equals the assessment's in `Sha256`, `RunBytes`, `BlocksWithoutChecksum` and `IncorrectZeroChecksums` | `B1` |

`CabConstantsTests` and `CabTextTests` gain their WP-W3 rows; `CabWorkerPlacementTests` covers `StrictCabCatalog.cs`.
WP-W3 also tests CAB-specific acceptance at the actual parent endpoint. Supply self-consistent generic digests with
a wrong revision, directory-typed member, wrong folder file/byte count, bad decoded name, short run, or checksum
counter exceeding its block count. Also give a plausible equal-size source-entry swap, or a false zero-field
count that fits the folder count. The physical source admission scan rejects them before costs or questions.
Each inconsistent worker response faults the protocol. Missing/null index lists, duplicates,
overlap and an uncovered output folder (including a zero-block folder) fail before worker launch. For a mixed stage,
use independent literal source/stage slices and a scripted verifier reporting plausible matching witnesses. Change
a raw folder's reserve, a record checksum, block reserve, or equivalent compressed payload, one at a time. Each
must still fail the parent's direct comparison. A valid raw folder relocating without any preserved-byte change
passes. An encoded record with noncanonical zero fails CAB-V-02 even if its witness reports zero incorrect fields.
Test a nonempty opaque header reserve with a known hash and bytes: the planner supplies only length/digest, the
worker materializes the actual bytes, and a changed byte in the sealed result fails. Verify unchanged, zero-length
and signature-removed outputs, and exact restoration of a signed original over its matching unsigned output.
`CabAssessmentPipelineTests` is the class that tests both verification failures, CAB-V-01 and CAB-V-02, with real
workers; §5.7 tests the same two comparisons of `ArchiveVerificationClient.VerifyAsync` with a scripted worker and
cites these two methods. The strict catalog's part of D-E02 is a method of `StrictCabCatalogTests` (§5.2).

### 2.18 WP-W4

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabMszipCodecTests` (Core; the encoder half) | `Each_frame_is_deflated_on_its_own_and_starts_with_CK` | `EncodeFrame` returns the payload length; every payload inflates alone with the runtime's inflater to its frame | inputs I1, I2 |
| | `Five_incompressible_frames_stay_within_32775_bytes` | 32,768 bytes from each of five SplitMix64 seeds: payload length ≤ 32,775 | generated |
| | `The_stored_fallback_is_one_final_stored_block` | Payload is `43 4B 01 00 80 FF 7F` followed by the frame | generated |
| | `A_frame_of_one_byte_and_of_32768_bytes_encode` | Both round-trip through `CabMszipDecoder` | generated |
| | `Levels_1_2_and_3_round_trip_and_3_is_not_larger_than_1_on_text` | Through `CabMszipDecoder` in sequence; `LastConsumed` equals every payload's length | input I1 |
| `CabArchiveWriterTests` (Core) | `A_created_cabinet_has_the_standard_layout_and_the_header_it_was_given` | The five rules of `FORMAT.md` A.1 hold; `flags`, `setID` and `iCabinet` are those of the `CabOutputHeader`; `cbCabinet` = length; reserved fields 0; version 1.3 | test-only driver |
| | `The_stage_is_written_once_in_order_plus_one_rewrite_of_the_header_and_CAB_folder_array` | A recording stream sees ascending writes and one rewrite inside `[0, coffFiles)` | driver |
| | `Every_block_it_encodes_carries_its_checksum` | Recomputed by the builder's own routine; `WriteBlock` writes the checksum also when it computes to 0 | driver |
| | `Stored_and_MSZIP_cabinets_pass_the_strict_catalog_and_read_back` | Admitted; `CabReader` gives the inputs | driver |
| | `EndFolder_requires_the_planned_block_count` | One block fewer than `PlannedBlocks`: `EndFolder` throws `InvalidOperationException`; one block more never reaches it: `WriteBlock` and `WriteRawRecord` refuse the extra block with `InvalidOperationException` and write nothing | driver |
| | `Complete_refuses_a_length_above_the_maximum` | A stage whose length passes C-CAB-MAX: `BudgetExceeded` | driver, length-faking stream |
| | `Raw_records_are_copied_with_their_reserves_and_WriteBlock_needs_no_data_reserve` | `WriteRawRecord` writes the record's bytes; `WriteBlock` with `cbCFData` 5 throws | `M:Reserve` |
| | `A_header_reserve_and_its_flag_are_written_as_given` | Flag 0x0004 with the sizes (40, 0, 0) and the 40 bytes; the flag with three zero sizes keeps the flag and the four size bytes | driver |
| | `All_empty_files_give_one_CAB_folder_without_data_and_no_files_give_36_bytes` | `cCFData` 0, `typeCompress` 0 and `coffCabStart` = `cbCabinet`; the cabinet without files is 36 bytes with `coffFiles` 36 | driver |
| | `A_raw_CAB_folder_without_data_takes_the_offset_of_the_next_CAB_folder` | `FORMAT.md` A.1 rule 4 | driver |
| `CabFdiAcceptanceTests` (Core; W; `FILECAT_CAB_FDI=1`) | `Windows_extracts_the_MSZIP_worst_case_block` | A cabinet with a 32,775-byte block and a second file extracts with `expand.exe` to the inputs | generated |

`CabConstantsTests` gains its WP-W4 rows; `CabWorkerPlacementTests` covers the two new files.

### 2.19 WP-L1

The classes of §2.19 to §2.23 are in Core. Inputs are I1 to I7 and I9 of §3.1 unless stated; "round trip" means
`Encode`, decode with `CabLzxDecoder` at the same window, compare, and require `LastConsumed` = payload length for
every frame, except for the one padding byte that an odd uncompressed last block may leave. With
`FILECAT_CAB_CORPUS_DIR` set, every round-trip method also runs on C1 to C6 at every window; those runs are on the
three test machines and are the "Done when" evidence of WP-L1 to WP-L4. `CabLzxEncoder.Parse` selects where the
tokens come from (`CabLzxParse { Optimal, Greedy, Literals }`, `CODECS.md` §5.1): `Literals` is the parser of WP-L1,
`Greedy` that of WP-L2, and `Optimal`, the parser of WP-L3, is the value of a new instance from then on. The two
test parsers stay in the code; only tests and the fuzz target `cab-lzx-roundtrip` set the property.
`CabLzxEncoder.FrameGuardCount` is the number of times the frame guard acted in the last `Encode`.

| Class | Method | Asserts |
|---|---|---|
| `CabLzxEncoderTests` | `A_literal_only_parse_round_trips_at_every_window` | `Parse = Literals`; windows 15 to 21 |
| | `Every_frame_but_the_last_is_32768_bytes_and_every_payload_at_most_36864` | Also one `writeBlock` call per frame, in order, with the frame's `cbUncomp`, and exactly `length` bytes read from the input |
| | `The_stream_header_carries_bit_1_and_12000000` | For every input, text included, the first payload begins `5B 80 80 8D` (C-LZX-E8-SIZE; D-C09) |
| | `Encode_can_be_called_again_on_the_same_instance` | A second `Encode` with another window, level and input gives the bytes a new instance gives for them |
| | `Arguments_outside_their_ranges_are_refused` | Windows 14 and 22, lengths 0 and 0x7FFF8001: `ArgumentOutOfRangeException`; an input that ends early: `EndOfStreamException` |
| | `Data_that_codes_do_not_shrink_goes_into_uncompressed_blocks` | I3: every payload ≤ 32,789 bytes |
| | `An_odd_last_unit_written_uncompressed_ends_with_its_padding_byte` | A random input of 32,769 bytes: the last payload ends with a zero byte that the decoder leaves (`PadPending` true) |
| | `A_length_of_one_byte_and_of_exactly_one_frame_encode` | Round trip |
| | `The_frame_guard_emits_the_unit_of_an_oversized_frame_uncompressed` | The four-frame test configuration of `CODECS.md` §5.9, with `Parse = Literals`. The input is one unit of 131,072 bytes: the first frame holds the byte values `i mod 256` for i = 0 to 32,767, and the other three frames hold `61 62` repeated. The unit as a whole is cheaper compressed, and its first frame alone would need more than 40,000 bytes, so the guard acts: `FrameGuardCount` is 1; the output is one uncompressed LZX block of four frames; every payload is at most 36,864 bytes; round trip through `CabLzxDecoder`. Control: `Lines` of the same length with `Parse = Literals` leaves `FrameGuardCount` at 0 and gives compressed blocks (C-LZX-FRAME-MAX). The interoperability half is `CabFdiAcceptanceTests.Windows_extracts_the_frame_guard_cabinet` (§2.22) |
| | `Parameters_have_the_recorded_values` | The constants of plan §6.2 that exist so far (§2.3) |
| `CabLzxCodeTests` | `Lengths_reproduces_the_six_worked_examples` | The lengths and codes of the table of `CODECS.md` §5.7 |
| | `No_used_element_and_one_used_element_give_two_codes_of_length_1` | No element used: elements 0 and 1 get the length 1. One element used: it and the lowest other element |
| | `Lengths_are_complete_and_within_16_7_and_15_bits` | Kraft sum exactly 1 for 1,000 seeded histograms of each tree size; a Fibonacci-weighted histogram of 40 elements is limited to 16; equal counts are ordered by element number |
| | `Sending_a_tree_reproduces_the_worked_example` | The operations of the example of `CODECS.md` §5.7 for its 24 lengths |
| | `Trees_are_sent_with_operations_17_18_and_19_as_specified` | Zero runs of 4 to 19 and 20 to 51; longer runs in pieces; equal runs of 4 and 5; the pretree counts the operation that follows a 19; `CabLzxDecoder` reads back the same lengths |
| | `Lengths_persist_between_blocks_and_across_an_uncompressed_block` | The second block's deltas are against the first block's lengths |

### 2.20 WP-L2

| Class | Method | Asserts |
|---|---|---|
| `CabLzxMatchFinderTests` | `Every_reported_match_is_real_and_at_most_the_window_minus_4_away` | Compare every returned match to the input bytes from index zero, also for the seeded 4-symbol sequence in EX-ASTRA-2, crossing the first 32,768-byte frame. At position 33,874 offset 1,234 must never have length above 3. No offset above W − 4 at any window |
| | `Lengths_increase_and_each_offset_is_the_smallest_for_its_length_or_longer` | The list rule of `CODECS.md` §5.4 |
| | `No_match_crosses_a_frame_end_or_exceeds_257_bytes` | No binary-tree insertion in the last two positions; the penultimate pair is still inserted in `last2` |
| | `The_cache_keeps_its_shortest_and_longest_halves` | Assert the selected halves for every §5.10 configuration, including a 16-entry cache |
| | `The_two_byte_table_gives_the_most_recent_position_of_a_pair` | The candidate of length 2 has the smallest offset of that pair within W − 4 |
| | `A_search_visits_at_most_its_depth_and_stops_beyond_the_largest_offset` | A counter of visited nodes per position |
| `CabLzxEncoderTests` | `A_greedy_parse_round_trips_at_every_window` | `Parse = Greedy`. Also after an `Encode` of another input on the same instance: no match comes from the earlier call |

### 2.21 WP-L3

| Class | Method | Asserts |
|---|---|---|
| `CabLzxEncoderTests` | `The_parse_never_costs_more_than_literals_under_its_own_prices` | Per frame |
| | `The_emitted_elements_are_the_elements_the_parser_counted` | For every unit the histograms of the tokens written (main, length, the low three footer bits) equal the histograms of the parser's last pass |
| | `A_token_stores_the_parser_s_choice` | No explicit-offset token has an offset equal to R0, R1 or R2 at its position; every repeat-index token refers to the offset the parser meant; the emitter's mirror of R0 to R2 raises no `InvalidOperationException` on any input |
| | `A_full_length_match_is_taken_and_its_positions_are_not_expanded` | 65,536 zero bytes: the tokens of the second frame are 127 matches of 257 bytes and one of 129 bytes, each through R0. A period of three bytes behaves the same (step F) |
| | `Prices_start_at_8_10_and_7_and_an_unused_element_costs_the_longest_length_plus_one` | The first pass of the first unit uses C-LZX-PRICE-DEFAULTS; a later pass prices an unused element at the tree's longest length + 1, capped at 16; with no length element used the length tree keeps 7 |
| | `Both_levels_round_trip_at_every_window` | Normal and Best, with `Parse` left at `Optimal`, the value of a new instance |
| | `Output_is_identical_across_runs_and_platforms` | In this package: two runs in one process and two processes on one machine give equal hashes; the pinned table comes with WP-L4 |

### 2.22 WP-L4

| Class | Method | Asserts |
|---|---|---|
| `CabLzxEncoderTests` | `Blocks_join_split_and_close_by_the_cost_rules` | An uncompressed block when `own ≥ raw`; a split when `split < merged`; a close at the configured block-unit limit and at the end of the CAB folder; every LZX block begins and ends on a unit boundary |
| | `An_aligned_block_is_written_exactly_when_it_is_cheaper` | `aligned < verbatim` |
| | `Each_unit_is_parsed_from_the_end_state_of_the_unit_before_it` | Text, then a `Random` unit that is written uncompressed, then text: the three values in the uncompressed block's header equal the discarded parse’s end state; a newly found offset may exceed the bytes available at the start of the block, but must be valid when used after it; round trip |
| | `Every_frame_below_block_32768_is_translated` | I2 round-trips; an `E8` in the last ten bytes of a frame is written unchanged; the header is the same for I1 |
| | `Translate_and_Untranslate_are_inverse_and_stop_at_block_32768` | On both functions directly |
| | `Parameters_have_the_recorded_values` | All constants of plan §6.2 for the encoder, and the constraints of `CODECS.md` §5.10: unit bytes × block limit ≤ 2,097,152; each value inside its range |
| | `Memory_is_within_the_constant` | The lengths of the encoder's arrays, times their element sizes, sum to at most `CabLzxEncoder.MaxMemoryBytes`; every array is allocated in the constructor; `Encode` allocates nothing |
| | `Cancellation_is_seen_during_match_search_and_parsing` | Instrument visits and parser relaxations separately. Cancel in a high-depth search and mid-pass; observe `OperationCanceledException` within 4,096 inner work items in either case |
| | `Input_is_read_a_unit_at_a_time_and_output_written_at_least_once_per_closed_block` | A counting stream and callback: no more than the configured unit size is read ahead of the unit being encoded |
| | `The_encoder_s_cabinets_pass_the_strict_catalog` | Cabinets written through `CabArchiveWriter` at windows 15 to 21 and both levels are admitted by `StrictCabCatalog`, with each file's SHA-256 and no incorrect zero checksum. The inputs (not I1 to I9) make one full unit of text and a slice of I2, then a random tail of 9,999 bytes: the last unit is an odd uncompressed block ending with its padding byte, the one byte the catalog allows after a frame's data |
| | `Output_is_identical_across_runs_and_platforms` | Each input at each window 15 to 21 and both levels is encoded twice; the SHA-256 of the concatenated payloads equals the table pinned in the test. With `FILECAT_CAB_CORPUS_DIR` set, the same for C1 to C6 against a second pinned table |
| `CabFdiAcceptanceTests` (W; `FILECAT_CAB_FDI=1`) | `Windows_extracts_the_frame_guard_cabinet` | The four-frame reference configuration and input of the frame-guard test of §2.19, encoded with `Parse = Literals` and written through `CabArchiveWriter`, with a second file: `expand.exe` extracts both to their inputs |
| | `Windows_extracts_every_window_and_both_levels` | I1 and I2 at windows 15 to 21, Normal and Best |

The pinned tables are written by WP-L4 from a run on the Windows test machine and must then hold on the Linux and
macOS test machines and in CI. WP-L4 also writes the fuzz target `cab-lzx-roundtrip` (§6), which fuzzes the window,
the level and the parser, and runs it for 2 CPU-hours without a finding; the target's share of the write family's
campaign belongs to WP-W9 (§2.28).

### 2.23 WP-L5

| What | Asserts or produces |
|---|---|
| `CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms` and `Parameters_have_the_recorded_values` | The two tables and the parameter values are pinned again after tuning, in the commit that ends tuning and changes plan §6.2 |
| The reference binaries | `CabLzxBenchmark` hashes `makecab.exe` and `cabinet.dll` before it starts. With SHA-256 values other than the two of `CODECS.md` §7.3 it produces no gate report, exits non-zero and prints the hashes it found: the package stops and reports them |
| G-LZX-1, G-LZX-2 | The report holds, for each window 15 to 21, FileCat's and `makecab`'s payload bytes for the solid layout and for each of the six one-file cabinets, with the cabinet lengths beside them. Best, solid: FileCat ≤ `makecab` at each window. Best, per file: the sum of the six ≤ the sum of the six at each window; a file where FileCat is larger is named |
| G-LZX-3 | Every FileCat cabinet of both layouts, both levels and every window is extracted to identical bytes by `expand`, `extrac32`, Explorer's CAB handler, bsdtar and 7-Zip, by the rules of §7.2. For a one-file cabinet `expand -F:*` writes the file under the cabinet's name (EX5-19), and the bytes of that one file are compared |
| G-LZX-4 | Best: the solid corpus at window 21 at 0.5 MiB/s or faster on the Windows test machine, single thread; each of the eight speed inputs at windows 15 and 21 in at most 3 s of processor time per MiB; `Memory_is_within_the_constant` passes and the benchmark's peak working set is under 192 MiB |
| G-LZX-5 | Normal: solid payload ≤ 1.05 × `makecab`'s at each window; the solid corpus at window 21 at 2.0 MiB/s or faster; each of the eight speed inputs at windows 15 and 21 in at most 1.5 s per MiB; the memory conditions of G-LZX-4 |

The report records each §5.10 candidate actually tried, which gate stopped it, tool identities and the passing production tuple. The layout check must reject reordered names, a new CAB folder and unequal time or attribute words even with equal payload sums. Record the maximum interval between worker I/O for the speed lane. If the prescribed schedule ends without a passing tuple, WP-L5 stops for a plan revision.

### 2.24 WP-W5

`ArchiveCabTransformPlanTests` (Core): the methods of §5.3 (every rule of plan §4.6) and of §5.5 (CAB-OP-01 to
CAB-OP-07, CAB-OP-10a, CAB-OP-10b and CAB-OP-11). The planner reports the first refusal that applies in the order
of plan §4.5: CAB-OP-07, then CAB-OP-06 (§4.6 rule 2), then CAB-OP-01, CAB-OP-02, CAB-OP-03, CAB-OP-11, CAB-OP-05,
CAB-OP-04 and last the processor-time refusal, CAB-OP-10a or CAB-OP-10b (§4.6 rule 10), which is tested only for a
job that encodes LZX data; §5.5 tests that order, a request that breaks rule 2 and a limit included.
`CabBudgetTests` gains:

| Method | Asserts |
|---|---|
| `The_transform_allowance_adds_ExtraCpu_before_the_cap` | For a CAB plan with `ExtraCpu` of 100 s, `ArchiveTransformWire.Prepare` puts 100 s into `ArchiveTransformInvocation.ExtraCpu`, and the processor allowance of `ArchiveTransformClient.RebuildAsync` is `min(7200, 30 + 2 × MiB + 100 + 0.005 × members)`; for a plan of each of the other planners the field is zero and the allowance is the existing one (row N8 of plan §2.4) |

`CabConstantsTests` and `CabTextTests` gain their WP-W5 rows; the coverage rows C14 and C46 change (§2.1).

### 2.25 WP-W6

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabRewriteEngineTests` (Core) | `Each_operation_of_plan_3_3_gives_the_planned_cabinet` | One row per operation of the first table of plan §3.3: Pack to a new cabinet; new names added; zero-length files only added; an existing file replaced; a file deleted; every file of one CAB folder deleted; the last file deleted; a file renamed; a directory renamed; an edit commit (a replacement whose input has no `DosAttributes`). The result passes `StrictCabCatalog`, its manifest equals the plan's `Expected`, and `CabReader` reads the expected names and bytes | `B1`, `M:Mszip`, `M:Lzx16`, `M:Stored`, `B:empty36` |
| | `Raw_CAB_folders_are_byte_identical_and_their_witnesses_match` | Records of every unchanged CAB folder equal the source's; the output's witnesses equal `RequiredWitnesses`; a rename leaves every CAB folder raw, also in a cabinet with CAB folder and data block reserves | `B1`, `M:Reserve` |
| | `A_raw_copy_that_differs_from_its_witness_is_SourceChanged` | A source stream that returns another byte for one record on its second read: `SourceChanged` | `B1` |
| | `Touching_every_CAB_folder_reads_each_from_its_own_files` | Five stored CAB folders of 1, 3, 2, 4 and 2 files; deleting the first file of every folder (each folder decoded again from its own file range, which one prefix sum gives, CABW W-07): the strict catalog of the result lists the other files in order, each with the SHA-256 of its own bytes | built |
| | `Ninety_six_MiB_of_zeros_packed_with_LZX_pass_FileCat_s_own_expansion_check` (levels 2 and 3) | A cabinet packed by `CabRewriteEngine.Rebuild` with LZX at window 15 from one file of 96 MiB of zeros is read back by `StrictCabCatalog.Read`, whose decoder applies the expansion limit of 1,000 after 64 MiB (`MemberLimits.RatioAfter`); the file has its 96 MiB. Measured: 125,384 bytes at both levels (CABW-Q1) | built |
| | `A_source_that_changes_after_step_1_is_SourceChanged_where_it_is_read_again` | `B1` and the Preserve profile; the source changes when the engine first writes the stage (step 3, just before step 4). A rename (every CAB folder raw) with the source cut 4 bytes into the first data record, and a delete of `m/two.txt` (CAB folder 1 decoded again) with one payload byte of its first block changed: both throw `ArchiveWriteException` with `SourceChanged`, not the read's `EndOfStreamException` or `InvalidDataException` | `B1` |
| | `A_touched_CAB_folder_keeps_method_and_window_and_is_decoded_once` | `typeCompress` unchanged; the new payloads equal those of `CabLzxEncoder` at level 3 for the same bytes. Step 4 of plan §5.7.3 decodes the touched source CAB folder exactly once, in order: a counting source serves each byte of that CAB folder's records at most four times in the whole call, once for the digest, at most once for the walk of the block headers, once for the strict decoding of step 1 and once for step 4 | `M:Lzx16` |
| | `One_encoder_serves_every_LZX_CAB_folder_of_a_call` | Two touched LZX CAB folders share one encoder allocation. Measure its retained arrays separately from the full process peak; assert the §6.3 retained-data ceiling during `Rebuild` | built |
| | `New_files_form_one_CAB_folder_in_the_order_of_their_encoded_names` | `zeta.txt`, `Alpha.txt`, `é.txt` are stored in the order `Alpha.txt`, `zeta.txt`, `é.txt` in one last, encoded CAB folder whose `typeCompress` is that of the last source CAB folder with blocks that is stored, MSZIP or LZX; 0x1503 for a source without one | `B1`, `B:empty36` |
| | `Zero_length_files_without_a_CAB_folder_are_attached_to_the_last_output_CAB_folder` | After the one data file of the last CAB folder is deleted, that CAB folder is dropped and its two empty files are entries of the CAB folder before it, after its other entries, at its uncompressed size; that CAB folder's records and witness are unchanged. New files that are all empty are attached the same way, in the order of their encoded names, and every CAB folder stays raw. When the one data file of `B:data-and-empty` is deleted, no CAB folder is left: one CAB folder with `cCFData` 0 and `typeCompress` 0 holds the empty file at offset 0 | `B:empties`, `B1`, `B:data-and-empty` |
| | `With_no_file_left_the_raw_CAB_folders_stay_and_without_them_the_header_alone` | Deleting the one empty file of `M:OnlyEmpty` keeps its CAB folder raw: 44 bytes, `cFolders` 1, `cFiles` 0. Deleting every file of `B1`: 36 bytes, `cFolders` 0. The same in a cabinet with a header reserve of 40 bytes: 80 bytes, the reserve kept | `M:OnlyEmpty`, `B1`, built |
| | `Untouched_files_keep_name_bytes_flag_attributes_date_and_time` | Entry bytes equal, also for an unflagged high-byte name and an invalid date | `M:Names1252`, built |
| | `A_replaced_file_follows_the_attribute_table_of_FORMAT_A_6` | An input with `DosAttributes` 0x02 replaces an entry with 0x61: the result is 0x42 (the input's four bits, the old `_A_EXEC`), with the old name bytes and name flag. An input without `DosAttributes` replaces an entry with 0x43: the result is 0x63. Date and time come from the input | built with `_A_EXEC` |
| | `A_renamed_file_gets_the_name_of_TryRename_and_keeps_everything_else` | A directory rename over names with unflagged high bytes keeps those bytes; the conflict case of §2.3 is stored as UTF-8 with the flag; date, time and the other attribute bits are unchanged; every CAB folder is raw | `B:rename` |
| | `A_CAB_folder_without_checksums_is_encoded_with_them_and_a_raw_one_keeps_none` | After a delete in the first CAB folder of `B:zero-csum-b1`: its encoded checksum fields all equal the expected values (`IncorrectZeroChecksums` 0); the untouched CAB folders keep their counts | `B:zero-csum-b1` |
| | `Zero_length_files_of_an_emptied_CAB_folder_join_a_re_encoded_last_CAB_folder` | A change that empties a CAB folder of everything but zero-length files, whose last output CAB folder is the touched, re-encoded one: the zero-length files join that folder (plan §4.6 rule 7), the transform succeeds and the cabinet verifies (CABW W-01) | built |
| | `A_source_that_is_not_the_assessed_one_is_SourceChanged` | A source whose SHA-256 is not `expectedRevision`: `SourceChanged` after one pass over the source, the engine's own digest, and before the strict catalog reads anything (the counting source serves each byte once). An input with another length or hash; a surviving source file whose bytes differ from the catalog's hash: `SourceChanged` | `B1` |
| | `LZX_cabinets_of_every_window_and_level_pass_the_strict_catalog` | Creation at windows 15 to 21, levels 2 and 3: admitted; no payload byte is unused | inputs I1, I2 |
| | `The_worker_derives_the_CAB_folder_plan_from_the_request_alone` | `Rebuild` given only profile, edits, additions and inputs produces the parent's expectation | `B1` |
| | `A_signed_source_gives_the_unsigned_shape` | No reserve, flag 0x0004 clear, `cbCabinet` = length, nothing after it | `S:structural` |
| | `A_header_reserve_setID_and_iCabinet_are_kept` | The 40 reserve bytes and the sizes are equal; the flag with three zero sizes is kept; `setID` and `iCabinet` of the source are in the result | built with reserves (40, 0, 0) |
| | `The_source_is_read_in_at_most_four_passes_and_each_input_once` | Count bytes **requested from the real proxy**, including short native completions, on `B1` and an admitted cabinet of 1,024 tiny consecutive folders. Source requests are at most four times its length; input requests cover each alias once. Use the same captured ID twice to assert two input aliases, two lengths in the CPU/I/O expression and one traversal of each alias. Bounds also hold at buffer edges and over a short last record; early EOF fails. Count the direct parent's physical comparison separately. | `B1`, built |
| | `The_returned_manifest_carries_the_hashes_observed_while_writing` | It equals the plan's `Expected`; with an input whose bytes differ from its declared hash the call fails with `SourceChanged` and returns none | `B1` |
| | `Cancellation_is_seen_between_blocks` | `OperationCanceledException`; the stage is left for the caller | `M:Lzx21` |
| | `Stored_and_LZX_results_are_identical_on_every_platform` | SHA-256 of the result equals a table pinned in the test | `B1` with fixed edits |
| `CabWorkerPipelineTests` (Core; worker collection) | `Real_workers_create_a_cabinet_of_each_method` | Rows stored, MSZIP level 2, LZX window 21 level 2: transform child, fresh verification child, digest equality | inputs I1, I10 |
| | `Real_workers_change_a_cabinet_and_verify_its_raw_CAB_folders` | Replace in one CAB folder of three; the required witnesses pass and the encoded CAB folder has no incorrect checksum field | `B1` |
| | `A_request_with_format_10_passes_the_allowlist_and_one_with_11_does_not` | `ReadRequest`: `ProtocolViolation` for 11 | — |

The rows of the second table of plan §3.3 that are refusals are tested in §5.4 (CAB-RO-01, CAB-RO-14, CAB-RO-20 and
the other strict refusals) and §5.5 (CAB-OP-06, CAB-OP-07); a cabinet signed only through a Windows catalog is an
unsigned file and needs no test of its own. `CabWorkerPlacementTests` covers `CabRewriteEngine.cs`.

### 2.26 WP-W7

`CabNativeJobTests` (Core for Linux and macOS, Win for Windows; shared cases in `tests/CabNativeJobCases.cs`),
`CabSignedChangeTests`, `CabEditSessionTests`, `CabReviewTests`, `CabProviderWritingTests` (all Core): the methods of
§5.6. `CabRefusalWordingTests`: the parent half of §5.4. `ArchiveCabCompatibilityTests`: the rest of its table in
§5.7. `CabSigntoolLaneTests.A_change_with_consent_gives_a_cabinet_that_signtool_signs_again` (§3.6). The App half of
`ArchiveWriteFormatCoverageTests` starts here (§2.1). In addition:

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabProviderNotesTests` (Core) | `A_signed_cabinet_that_can_be_changed_gets_CAB_N_06w_and_any_other_CAB_N_06` | A recording sink of `ArchiveProvider.EnumerateAsync` on the cabinet's root. With a composed route, for a plain signed cabinet, `GetCapabilities` grants `TransferTarget` and the sink receives CAB-N-06w and not CAB-N-06; `CabReader.Notes` and `ArchiveIndex.Notes` still hold CAB-N-06, because the provider substitutes the text when it reports. The sink receives CAB-N-06 for a signed cabinet that is a set member, for one nested in a ZIP, for one whose listing has a write refusal (`R:ro14a`), and for any signed cabinet without a route | `S:structural`, `B:set-notes`, `R:ro14a` |
| `CabTestCommandTests` (Core; added) | `A_cabinet_FileCat_would_not_change_gets_the_note_for_changes` | §4.4 (CAB-T-11) | §4.4 |

`CabTextTests` gains its WP-W7 rows.

### 2.27 WP-W8

`CabCreationDialogTests`, `CabSignedChangeUiTests`, `CabMemberCommandUiTests` (all App) and the extended
`ArchiveDialogViewportTests`: the methods of §5.6. `ArchiveCreationWorkflowTests` gains the row `[Cab, 0]` by itself
(§9). In addition:

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `ArchiveVanishedFolderTests` (Core) | `NearestExistingFolder_is_the_longest_prefix_the_index_still_has` | For the location `a/b/c` after the last file below `a/b` was removed: `a`; when nothing of `a` is left: the root; for a folder that exists: null, because nothing vanished (`IArchiveFolderRecovery` names a surviving folder only for one the complete index no longer has, so the tab neither moves nor shows CAB-N-09). For a cabinet and for a ZIP | `B1`, a ZIP |
| `ArchiveVanishedFolderUiTests` (App) | `A_tab_in_a_folder_that_vanished_goes_to_the_nearest_one_with_CAB_N_09` | A second tab shows `s/` of a cabinet; F8 of the last file of `s/` in the first tab: the second tab shows the root and its banner is CAB-N-09 with {name} = `s`. The same through the separate ZIP provider. A renamed folder also gets accurate wording. A disappeared archive, incomplete replacement listing or tab navigated elsewhere keeps its normal failure/current location. A disk folder is handled as before | `B1`, a ZIP |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `Tabs_shown_through_a_link_are_compared_on_their_own_lane_and_then_refreshed` | After an archive job whose archive is recorded with its folder resolved, while every resolution of a path is held (as on a hung network folder), no tab is asked to refresh and the tabs' device still runs other work. Once released, each place a tab shows (the folder shown through a folder link, the archive, another folder) is compared once, on the I/O lane `link comparisons` and never on the UI thread; the tab showing the archive and the tab showing its folder are refreshed once each and the tab showing the other folder is not | A ZIP in a linked folder, another folder |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `One_hung_place_holds_neither_the_other_places_nor_the_device` | While only the comparison of the other folder hangs, the places shown through the link are compared and their tabs refreshed, and the tabs' device still runs other work; after release, three comparisons in all and the other folder's tab is not refreshed (findings 1 and 2 of the review of the final candidate, 5 December 2026: on the one Unix device `/` a hung mount held a worker of every local listing, read and copy per finished job) | The same |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `A_place_is_compared_once_at_a_time_however_many_jobs_finish_meanwhile` | While the first comparisons hang, a job on an archive in the other folder, three on the archive and one on a second archive beside it finish. The folder shown through the link is compared twice (with the first archive, which it does not show, then once with the two archives that waited), the archive's place once: three comparisons, where one per tab and job made 15. The folder's two tabs and the archive's tab are refreshed once each | The same, a second ZIP beside the first and one in the other folder |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `A_place_that_shows_an_archive_ends_its_comparisons_and_an_archive_it_compares_never_waits` | While the first comparisons hang, a job on a second archive beside the first and another job on the first archive finish. The folder shown through the link, which shows the first archive, is compared once and its tab refreshed once; the other folder compares the first archive once (the repeated job adds nothing) and then the second; the first archive's path is resolved twice, the second's once | The same and a second ZIP beside the first |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `A_tab_closed_or_shown_elsewhere_while_its_place_is_compared_is_not_refreshed_and_its_place_not_compared_again` | While the comparisons of a job on an archive in a folder no tab shows hang and a job on the archive waits for them, the folder's tab moves to the other folder and the archive's tab is closed: no tab is asked to refresh, the folder shown through the link and the archive's place are compared once each (not again for the job that waited), and the other folder, which tabs still show, twice | The same and a ZIP in a third folder |
| `ArchiveLinkedTabRefreshTests` (App; Linux and macOS) | `A_tab_shown_elsewhere_while_its_place_is_found_to_show_the_archive_is_not_refreshed` | While the comparison that finds the folder shown through the link to show the archive's folder hangs, its tab moves to the other folder: the folder is compared once and no tab is asked to refresh, the moved tab included | The same |
| `ArchiveLinkedTabRefreshTests` (App) | `A_tab_inside_an_archive_in_an_archive_is_refreshed_after_a_job_on_the_outer_archive` | After a job on an outer ZIP, a tab inside the ZIP it holds is asked to refresh once (as spelled, or through a comparison where the job records the folder resolved and the tab does not, as macOS through `/var`); a tab inside the ZIP held by an archive of another name is not; every resolution runs on the lane | Two ZIPs, each holding a ZIP |
| `ArchiveLinkedTabRefreshTests` (App) | `The_comparisons_lane_is_no_drive_the_window_reports` | `MainViewModel.DeviceHealthText` gives no text for the lane `link comparisons`, whether it stops or resumes responding; a drive's two texts are unchanged | — |
| `ArchiveLocalPathTests` (Core) | `Another_archive_folder_or_spelling_never_matches_the_reviewed_archive` | `ArchiveLocalPath.Matches` admits the reviewed archive as named or through `..`; another name, another folder, the folder, another letter case and a trailing separator never match | Temporary folders |
| `ArchiveLocalPathTests` (Core; Linux and macOS) | `A_folder_link_matches_while_it_leads_to_the_reviewed_folder_and_never_after_it_is_pointed_elsewhere` | Through a folder link the archive matches its review, which records the folder resolved; after the link is pointed at another folder, neither that name nor another matches | Temporary folders and a link |
| `ArchiveLinkedEditIndexTests` (Core; Linux and macOS) | `A_cabinet_listed_through_a_folder_link_serves_its_edit_from_the_open_listing` | F4 on a member of a cabinet listed through a folder link, whose review records the folder resolved: the member's bytes are read through the open listing; one retained index before and after (finding 4 of the verification of 3 December 2026: a second index listed and hashed the cabinet again) | A temporary folder, a link to it and B0 |
| `ArchiveLinkedEditIndexTests` (Core; Linux and macOS) | `A_ZIP_listed_through_a_folder_link_serves_its_edit_from_the_open_listing` | The same for a ZIP, through the ZIP provider | A temporary folder, a link to it and a one-file ZIP |
| `CabCommandTextTests` (App; added) | `Pack_is_described_for_every_format_and_found_by_cab` | The description of `CommandIds.Pack` is CAB-C-07; its keywords are the four of CAB-C-04 | — |

### 2.28 WP-W9

No xUnit class. The package depends on WP-W6. It writes the write-family targets of plan §7.4 that do not exist yet
(`cab-strict-catalog`, `cab-mszip-roundtrip`, `cab-writer`, `cab-plan-assessment`; `cab-lzx-roundtrip` exists since
WP-L4), runs the campaign of the five targets, and extends the generators of the shared worker-frame, protocol,
publication and recovery targets so that they produce record kind 9 and `TransformInput` records of schema 4 (§6).
Floor: 24 CPU-hours across the write family with at least 2 in each of its five targets. The seal shows at least
1,000 inputs for every reach condition of the CAB write family (plan §7.4): each value of `CabRefusal` that the
build's strict catalog can return (`QuantumUnavailable` included), each
class of plan §4.6 rule 1 planned, rule 7 applied, the frame guard applied (the encoder's `FrameGuardCount` above
0), and a raw and an encoded CAB folder written in one cabinet. Evidence: `CABW-fuzz`. The campaign of the shared
targets runs in WP-X1 (§2.30). When a later package changes code that a target exercises, that target's floor is
repeated (plan §7.5).

### 2.29 WP-W10

| What | Asserts or produces | Evidence |
|---|---|---|
| `ArchiveWriterScaleTests` (Core; `FILECAT_ARCHIVE_SCALE=1`) with the rows "cab-stored", "cab-mszip", "cab-lzx" | The existing bounded-stack and linear-time assertions with 65,535 members (§9), on the three test machines | `CABW-scale` |
| `ArchiveWriterScaleTests.An_LZX_update_at_the_entry_limit_with_the_longest_names_passes_the_dry_run_and_the_worker` (Core; `FILECAT_ARCHIVE_SCALE=1`) | An LZX cabinet of 65,534 one-byte files whose stored names have 255 bytes; adding a 65,535th file with the Preserve profile: the strict catalog's `RetainedHeapBytes` equals `ArchiveCabBudget.CatalogRetainedBytes` of its assessment, the parent's dry run (`ArchiveCabTransformPlan.CreateCaptured`) gives 65,535 entries, and the worker's `CabRewriteEngine.Rebuild` writes a cabinet of 65,535 files that the strict catalog reads; the output line gives the catalog figure and both times (plan §6.3, W-06) | `CABW-scale` |
| `ArchiveWorkerSessionDiagnosticsTests` and `ArchiveAssessmentClientTests` (Core; added 3 December 2026, after the installed route's first worker start took over 30 s) | `A_start_slower_than_the_idle_allowance_completes_within_the_startup_allowance`: a worker whose first progress comes after six idle allowances, within its start-up allowance, completes. `A_worker_out_of_time_is_stopped_as_a_worker_timeout_not_a_resource_refusal` (out of time before and after its first progress): stopped and reaped, `WorkerUnavailable` with the phase `startup` or `idle`, and the text "FileCat stopped processing this archive safely. No replacement was published." (plan of archive writing §11.7). `CPU_and_memory_overruns_stay_resource_refusals`: `BudgetExceeded`. `A_worker_the_kernel_stopped_at_its_CPU_allowance_is_a_resource_refusal` (the conversation broken off, or completed with a non-zero exit, at a processor time equal to the allowance, before any sample of the monitor saw it): `BudgetExceeded`. `A_stalled_worker_is_stopped_and_reaped_on_no_progress_or_user_cancellation`: without cancellation, `WorkerUnavailable` with the phase `idle`. Added 5 December 2026 (finding 3 of the review of the final candidate: on macOS the kernel stops the worker at its CPU limit with SIGXCPU, exit 152, while the parent's last sample falls short of the limit): `A_macOS_worker_stopped_at_its_CPU_limit_short_of_its_last_sample_is_a_resource_refusal` (the conversation broken off, or completed): a worker that exited 152 with a last sample 4 ms short of its 2 s allowance is reported at the limit and refused as `BudgetExceeded` naming the CPU allowance. `A_macOS_worker_reports_at_least_its_kernel_CPU_limit_only_when_that_limit_stopped_it` (seven rows): exit 152 raises a sample below the limit to the limit and keeps one at or above it; the exits 137, 153 and 0 and a worker still running keep the sample | `CABW-suites` |
| Interoperability matrix W | §7.2 through the `write` form of `CabInterop` (§7.4) | `CABW-interop` |
| WP-W10-M1 | `CabBudgetMeasurementTests` (Core; needs `FILECAT_CAB_CORPUS_DIR`; run on the three test machines). `The_strict_catalog_needs_at_most_half_its_allowance`: processor seconds per MiB of cabinet length are at most 1 (half of the 2 s allowance) for the solid corpus cabinets that FileCat writes at LZX windows 15 and 21. `Encoding_needs_at_most_half_its_allowance`: per MiB of input, stored and MSZIP level 3 at most 1 s, LZX level 2 at most 1.5 s (half of 2 + 1), LZX level 3 at most 3 s (half of 2 + 4), on C1 and C3. Also measure the largest real no-protocol-progress interval over every encoder setting admitted by tuning (<30 s), proposed retained peak (≤256 MiB), live managed heap under the 384 MiB child limit on Unix, and process footprint within each real platform limit with 65,535 short and maximum-length unique names. An admitted phase exceeding budget fails; an over-budget input must refuse before the allocation or publication. Include repeated input aliases and an original plus replacement, so the measured invocation charges the sum of alias lengths plus output members and edits. Each test writes its measured values to the test output; a value above its limit fails the test and is the package's stop condition | `CABW-budgets` |
| Scripts | §8 (rows E11, E12, E14 of plan §2.4) | Row WP-W10 |
| Suites | The complete Core, App, Remote and Rendering suites on each test machine, plus the Windows platform suite on win-x64. Keep the role-specific full receipts of §1.3. | `CABW-suites` |
| The previous-release check, steps 1 to 3 | §5.7 | With `CABW-suites` |
| Route qualification | For each platform: the commit, the run of `CabNativeJobTests` on that platform's backend, the rows of matrix W run on it, and the scale and budget measurements, each with its SHA-256 | `AWQ-win-x64-NTFS/cab`, `AWQ-linux-x64-ext4/cab`, `AWQ-osx-arm64-apfs/cab` |

The package records conditions (b) to (e) of gate G-WRITE in the ledger; condition (a) belongs to WP-W9 and WP-X1,
condition (f) to WP-X3 (plan §9).

### 2.30 WP-X1

No new class. The package runs on the integrated behavior-and-tuning candidate (§8 of the main plan) (after WP-W8, WP-W9 and WP-W10):
`ArchiveInputAttributesRegressionTests` and `ArchiveWitnessWireTests`; the complete suites on the three test machines;
the real-worker lanes of the ten formats (`ArchiveCreationWorkflowTests` native theories,
`ArchiveZipWorkerNativeUiTests`, `ArchiveStandaloneUiTests`, `ArchiveEditNativeUiTests`, `ArchiveMemberNativeUiTests`);
the package route lanes on every payload (Windows installed and portable, `.deb`, the AppImage refusal, the macOS
app and its separate launcher). Record named outcomes. On approved configurations each ordinary 12-case native lane gains the CAB case and exercises Pack/Add/Delete/Test. Mounted AppImage must refuse with its route reason. The macOS launcher retains its own case inventory. A route left unlisted at WP-X4 must refuse in production. Keep pre-list qualification composition separate from final production receipts. Add this matrix to
`PACKAGE_ROUTE_TESTS.md`; every fuzz family of the ten formats that the shared changes reach, to its floor (§6); the
campaign of the shared stateful, protocol and recovery targets with the generators that WP-W9 extended, 24 CPU-hours
with at least 1,000 inputs for each reach condition of the shared family (a record of kind 9 produced and read; a
`TransformInput` record of schema 4 with a non-null `DosAttributes`), whose seal is also the evidence
`CABW-fuzz-shared` of gate G-WRITE (a). Supply the bundle checker for the `ArchiveReleaseManifest --cab-prelist`
invocation in main §9. Keep the existing qualified routes' evidence distinct, check all three legacy-format
`/r2` bundles and all three proposed `/cab` bundles, and compare their xUnit receipts with §1.3. Refuse a plain
aggregate summary in place of a per-case receipt. Existing no-flag invocations on the unlisted build still work.
The pre-list manifest records this build. Evidence of gate G-REQUAL:
`AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2`,
`AWQ-osx-arm64-apfs/r2` (each: the commit, the ten formats' regression runs and fuzz seals on that platform),
`AWQ-packages/r2` and `AWQ-manifest/r2`. Stop condition: a regression in any of the ten formats.

### 2.31 WP-X2

| What | Asserts |
|---|---|
| `python3 eng/validation/validate-release-issue-register.py` | Exit 0 and the same output as before the change (recorded before it in the package's run record) |
| `python3 eng/validation/validate-release-issue-register.py --release <version>` | First supply/test at WP-R7, extend for each new vehicle. Default and explicit 1.0.0 give identical baseline output. On a disposable checkout with separate read and write registers, verify assigned gates, an omitted middle issue, bad totals, a missing whole register, mismatched evidence, a missing/duplicate gate and an invalid version. Draft Open is legal. For writing, `--prepackage` accepts an open ROUTE-FINAL only after the implementation gates pass and the owner has decided. `--candidate` refuses until ROUTE-FINAL passes for these very packages. Both workflows execute their intended version. |
| CI floors | Reconcile CAB membership after writing tests land. Check expected class/method identities for both partitions, native-pass receipts and the original population floors (§1.2). |
| The stage-3 documents of plan §8.5 (items 1, 2, 4, 6, 9, 10) and the license records of §10 | No xUnit test. The release text holds CAB-REL-01w and CAB-REL-03 word for word from `UI_TEXT.md` §7; the other documents hold the drafted sentences; `docs/validation/cab-archive/ROUTE_DECISION.md` holds the request, the evidence IDs and the gates, and its owner's line is empty. The review of WP-X3 compares them |

This package lists no route and changes no route test: that is WP-X4.

### 2.32 WP-X3

No test. One independent review of stage 3 and one follow-up limited to its findings; a finding that leads to a code
change gets a regression test in the class of the code it touches. The package ends with no open High or Medium
finding and with gate G-WRITE Passed (condition (f)); evidence `CABW-review`.

### 2.33 WP-F1

The package creates the test-side builders and stream writers of §1.1, the fixture inputs, `CabInterop` with its
`make-fixtures` form, and the `makecab` fixtures of §3.1 with their record. It depends on WP-0A only, so its tests use
no product parser or decoder.

| Class (project) | Method | Asserts | Fixture |
|---|---|---|---|
| `CabTestBuilderTests` (Core) | `The_builder_s_checksum_gives_the_three_makecab_vectors` | 0x58152957, 0xE16C454C and 0xD7459366 for the three blocks of EX12-1 to EX12-3 | — |
| | `The_builder_reproduces_the_stored_makecab_cabinet_byte_for_byte` | Built from the inputs and from the set ID, names, dates, times and attributes of the record, the cabinet equals the committed file | `M:Stored` |
| | `The_parser_reads_back_what_the_builder_wrote` | `CabTestParser` returns every field, entry and record the builder was given | `B0`, `B1`, a set of three cabinets |
| | `BuildSet_splits_blocks_and_writes_continuation_entries_by_FORMAT_A_8` | Flags 0x0002, 0x0003, 0x0001; at each boundary carry a pending payload for each zero `cbUncomp` until the first nonzero terminal record, and test a block with three fragments; the entries continued to the next cabinet and those continued from the previous one are the same list in the same order | a stored, an MSZIP and an LZX set |
| | `The_LZX_stream_writer_reproduces_vectors_1_and_2_byte_for_byte` | An uncompressed block of the 45 bytes with the header bit set, the size 12,000,000 and R0 = 15 gives the 66 bytes of vector 1; "abc" with the header bit clear gives the 20 bytes of vector 2 | `CODECS.md` §4.6 |
| | `Token_mode_codes_are_complete` | For trees with 1, 2, 3, 5 and 300 used elements the lengths follow the rule of §1.1 and their Kraft sum is exactly 1; an unused tree has all lengths 0 | — |
| | `Hand_assembled_deflate_blocks_inflate_with_the_runtime_s_inflater` | A stored block, and a fixed-Huffman block with literals and one match of length 258 at distance 1, give the expected bytes | `DeflateTestBits` |
| | `The_signed_fixture_has_the_layout_of_FORMAT_A_9` | Flag 0x0004; sizes (20, 0, 0); reserve bytes `00 00 10 00`, then the offset `cbCabinet` and a size that reaches the end of the file; the area is one DER `ContentInfo` whose content types are those of EX7-4 and whose message digest attribute is the SHA-256 of the content bytes of its indirect data, and whose link hash is the SHA-256 of the four bytes of `cbCabinet` (EX16-2, EX16-3) | `S:structural` |
| | `Windows_extracts_what_the_builders_build` (W, `FILECAT_CAB_FDI=1`) | `expand.exe -F:*` extracts `B0`, `B1` and a token-built LZX cabinet (a verbatim and an aligned offset block over two frames, with explicit and repeat offsets, among them in the aligned block a match at offset 23 into `Random` bytes, whose footer has exactly three bits) to the builder's inputs; `extrac32.exe` extracts a three-cabinet set of `BuildSet` | built; each cabinet has two files or more |
| `CabFixtureInputsTests` (Core) | `Inputs_have_their_recorded_lengths_and_hashes` | I1 to I25 have the lengths of §3.1 and the SHA-256 values of `FileCat.Cab.json` | — |
| | `A_line_of_Lines_is_55_bytes` | The first 55 bytes are the text of §3.1 for k = 0 and end with CR LF | — |
| | `The_sparse_generator_reproduces_corpus_item_C6` | `Sparse(4,194,304)` with the seed 0x46434142 has the SHA-256 `b00e86a6e3125196bb5a39e98d1d46126aedaee3e384c6812d8957035bb944d9` | — |
| `CabFixturesTests` (Core) | `Every_committed_cabinet_matches_its_record` | Each committed `FileCat.Cab.*.cab` and `FileCat.CabSet.*.cab` of this package has the length and SHA-256 of `FileCat.Cab.json`, and each record has its file; the record names `makecab.exe` and `cabinet.dll` with the two SHA-256 values of `CODECS.md` §7.3 | the committed files |
| | `The_record_s_structure_equals_a_fresh_parse` | `CabTestParser` over each committed cabinet gives the header fields, CAB folder fields, block counts and file entries of the record | the committed files |
| | `The_committed_cabinets_have_the_properties_their_tests_rely_on` | The structural rows of the acceptance table of §3.1, checked again on the committed files | the committed files |

Tool run (the package's evidence, on the Windows test machine, unelevated): `CabInterop make-fixtures` by the command
of plan §8. It checks the reference binaries first and accepts each cabinet by §3.1. The package's stop condition is
that `makecab.exe` or `cabinet.dll` is not the pinned one: the tool then writes nothing and reports the hashes.

### 2.34 WP-X4

The package runs only after WP-X3 and after the owner's decision is recorded in
`docs/validation/cab-archive/ROUTE_DECISION.md`; without a decision that lists at least one route it stops before
listing anything.

| What | Asserts |
|---|---|
| `ArchiveWriteRoutesTests`, `ArchiveProductionCompositionTests`, `test_manifest_edit_binding.py` | The new pinned values of §9, changed in the same commit as the route list. The CAB rows of `ArchiveWriteRoutes.Qualified` are exactly the routes the owner's line lists, each with its `…/cab` evidence ID, and the ten formats' rows cite the `…/r2` records (D-X03). Reject arbitrary text, descendant-only IDs, missing or duplicate cases, skipped required outcomes, wrong RID/revision or package digest, and candidate/approval disagreement per main §9. Test approval of one route and of three |
| The release manifest | Normal generation checks all three `/r2` bundles and exactly the approved `/cab` bundles. A one-route approval with an invalid or absent `/r2` on either other platform fails. A build with a CAB row refuses `--cab-prelist`. Check the actual production route, packaging and refusal lanes on this candidate. Both CAB modes refuse a dirty checkout even with `--allow-dirty`, a tool whose build recorded a dirty checkout, and a tool or FileCat.Core of another commit. Normal generation requires each runtime's payload, built from the candidate, and refuses a composition probe report, or a package lane's worker or FileCat.dll, that is not that payload's. The owner's decision is read whole: one decision heading, the record's last section, one date line no later than the candidate commit, one table of route rows, and no table line or date line of a decision before it; the request table's "Owner's decision" column agrees with it for each requested route. Input equivalence lists a renamed path under both names. The composition probe refuses an app, FileCat.Core or worker that is not the payload's at the commit it reports (`test_manifest_cab_prelist.py`, whose table cases run through `--check-cab-listing`). Record the validated output as `AWQ-manifest/final` (rows E16, E17 of main §2.4). |
| The ledger | `ROUTE-DECISION` cites the owner's dated line. G-LZX-1 through G-LZX-5, G-WRITE and G-REQUAL have passed. ROUTE-FINAL cites the final candidate manifest and its hash. Retain `AWQ-manifest/r2` as the earlier G-REQUAL output. |
| `README.md` | "CAB" is among the formats written (plan §8.5 item 5) |
| The merge | `cab/write` is merged into `main` by one pull request with the label `full-ci`, whose CI run is green |

## 3. Fixtures and recipes

Rules: nothing that FileCat did not make is committed. A `makecab` cabinet of FileCat-owned content is committed with
its recipe, tool version, inputs and SHA-256. A program or installer that carries a vendor's code is built in the
test or stays on the test machine. Committed files live in `tests/FileCat.Core.Tests/TestData/Archives/` with names
`FileCat.Cab…`; their pins are JSON files beside them. Tests compare against pins, never against a rebuilt cabinet.

Who builds what, and in which package:

| Fixtures | Built by | Where | Package | Committed |
|---|---|---|---|---|
| `M:` single cabinets and sets (§3.1) | The pinned `makecab.exe`, run by `CabInterop make-fixtures` | The Windows test machine | WP-F1 | Yes, with `FileCat.Cab.json` |
| `B0`, `B1`, `B:…`, `R:…` (§3.2) | `CabTestBuilder`, with `LzxTestStream` and `DeflateTestBits`, in the test that uses them | Every platform, at test time | The builder: WP-F1. Each fixture: the package its row names, which adds it to `CabFixtures` | No |
| `S:…` (§3.6) | `CabSignedFixture` and `CabTestBuilder.Sign` | Every platform, at test time | `S:structural`: WP-F1; the others: WP-R6 | No |
| `H:…` built (§3.7) | `PeTestBuilder`, `CompoundFileTestWriter` | Every platform, at test time | WP-E1; `H:cfb-shared-chain` and `H:cfb-chain-steps`: WP-E2 | No |
| `H:msi` (§3.7) | Windows Installer automation, run by `CabInterop make-msi` | The Windows test machine | WP-E1 | Yes, recorded in `FileCat.Cab.json` |

### 3.1 `makecab` fixtures

**Inputs.** `CabFixtureInputs` generates every input; the same source file is compiled into `CabInterop`, which
writes the inputs to disk for `makecab`. SplitMix64 is the routine of `CODECS.md` §7.1; item `n` uses the seed
`0x46434200 + n`.

| Generator | Definition |
|---|---|
| `Lines(n, seed)` | For k = 0, 1, …: the ASCII text `FileCat cabinet fixture line `, k as seven decimal digits, one space, the next SplitMix64 output as 16 lower-case hexadecimal digits, CR LF (55 bytes a line); cut to n bytes |
| `Code(n, seed)` | Repeated: 8 + (output mod 33) bytes, each `0x40 + (output mod 16)` of a fresh output; then `E8` and the four little-endian bytes of `(output mod 65,536) − 32,768`; cut to n bytes |
| `Random(n, seed)` | The outputs as little-endian 64-bit values; cut to n bytes |
| `Repeat(n)` | The 61 characters `FileCat repeats this line so that every method finds matches.` and CR LF (63 bytes), repeated; cut to n bytes |
| `Sparse(n, seed)` | n zero bytes; at offsets 1000, 5096, 9192, … (step 4,096) while 16 bytes fit: two outputs, little-endian |
| `Ladder(seed)` | One generator runs through the seven steps. For k = 0 to 6: `B` = the next 4,096 bytes of `Random` (512 further outputs, so each step has its own `B`); emit `B`, `Repeat(24,576 × 2^k − 4,096)`, `B`. Length 3,149,824. The second copy of step k lies 24,576 × 2^k bytes after the first, which an LZX window of exponent 15 + k reaches and a smaller one does not |

| Item | File | Content | Bytes |
|---|---|---|---|
| I1 | `text.txt` | `Lines` | 200,000 |
| I2 | `code.bin` | `Code` | 131,072 |
| I3 | `random.bin` | `Random` | 65,536 |
| I4 | `repeat.txt` | `Repeat` | 100,000 |
| I5 | `sparse.bin` | `Sparse` | 100,000 |
| I6 | `exact.bin` | `Lines` | 32,768 |
| I7 | `odd.bin` | `Lines` | 45,113 |
| I8 | `empty.txt` | — | 0 |
| I9 | `ladder.bin` | `Ladder` | 3,149,824 |
| I10 | `small.txt` | The 45 bytes of `CODECS.md` §2.4 | 45 |
| I11 to I20 | `f00.txt` to `f09.txt` | First half `Lines`, second half `Random` (the first half is the smaller one when the size is odd). One generator serves the item: `Lines` takes one output when it begins a line, a line that is then cut included, and `Random` goes on with the outputs after it | 90,000; 5,000; 400,000; 30; 250,000; 0; 120,000; 700,000; 64; 200,000 (EX2-15) |
| I21 to I25 | `attr-ra.txt`, `attr-ha.txt`, `attr-sa.txt`, `attr-rhs.txt`, `attr-none.txt` | Copies of I10 with the Windows attributes read-only + archive, hidden + archive, system + archive, read-only + hidden + system, none | 45 each |

Every input's modification time is set to 2026-01-15 12:34:56 UTC before `makecab` runs. `makecab` writes the local
time at the build machine's current offset (EX2-10), so the pins record the `date` and `time` fields that were
written, and tests assert those fields, never an instant.

**Directive files.** Common head, then the lines of the variant. `<in>` and `<out>` are temporary folders.

```
.Set DiskDirectoryTemplate=<out>
.Set SourceDir=<in>
.Set RptFileName=nul
.Set InfFileName=nul
.Set Cabinet=ON
.Set MaxDiskSize=0
.Set MaxCabinetSize=0
.Set FolderSizeThreshold=0
.Set UniqueFiles=OFF
```

| Fixture | Committed file | Method lines | File lines |
|---|---|---|---|
| `M:Stored` | `FileCat.Cab.Stored.cab` | `.Set Compress=OFF` | Mix |
| `M:Mszip` | `FileCat.Cab.Mszip.cab` | `.Set Compress=ON`, `.Set CompressionType=MSZIP` | Mix |
| `M:Lzx15` to `M:Lzx21` | `FileCat.Cab.Lzx15.cab` to `FileCat.Cab.Lzx21.cab` | `.Set Compress=ON`, `.Set CompressionType=LZX`, `.Set CompressionMemory=<15 to 21>` | Mix, then `.New Folder` and `"ladder.bin" "ladder.bin"` |
| `M:Names` | `FileCat.Cab.Names.cab` | MSZIP; the directive file is saved as UTF-8 with a byte-order mark | Names |
| `M:Names1252` | `FileCat.Cab.Names1252.cab` | MSZIP; the directive file is saved in code page 1252 | `"small.txt" "café.txt"`, `"small.txt" "žena.txt"` |
| `M:EmptyFolder` | `FileCat.Cab.EmptyFolder.cab` | MSZIP | `"text.txt" "text.txt"`, `.New Folder`, `"empty.txt" "only-empty\e1.txt"`, `"empty.txt" "only-empty\e2.txt"`, `.New Folder`, `"small.txt" "after.txt"` |
| `M:OnlyEmpty` | `FileCat.Cab.OnlyEmpty.cab` | MSZIP | `"empty.txt" "empty.txt"` |
| `M:Reserve` | `FileCat.Cab.Reserve.cab` | MSZIP, `.Set ReservePerCabinetSize=40`, `.Set ReservePerFolderSize=3`, `.Set ReservePerDataBlockSize=5` | `"text.txt" "text.txt"`, `"small.txt" "one.txt"`, `.New Folder`, `"small.txt" "a.txt"`, `"small.txt" "b.txt"` |
| `M:SetStored`, `M:SetMszip`, `M:SetLzx` | `FileCat.CabSet.Stored.1.cab` to `.6.cab`; `FileCat.CabSet.Mszip.1.cab` to `.4.cab`; `FileCat.CabSet.Lzx.1.cab` to `.4.cab` | As above, LZX with `CompressionMemory=17`; in the head `.Set CabinetNameTemplate=FileCat.CabSet.<Method>.*.cab`, `.Set DiskLabelTemplate=Disk*`, `.Set MaxDiskSize=307200`, `.Set FolderSizeThreshold=900000` replace the head's values | `"f00.txt" "f00.txt"` to `"f09.txt" "f09.txt"`, one per line |

Every single cabinet has `.Set CabinetNameTemplate=<its committed file name>` in its head. A set's cabinets keep the
names `makecab` gave them, because the headers name each other by those names. The count of a set's cabinets is the
one `makecab` produces; the numbers above are those of EX2-15.

Mix:

```
"text.txt" "text.txt"
"small.txt" "small.txt"
"code.bin" "bin\code.bin"
"random.bin" "bin\random.bin"
.New Folder
"repeat.txt" "deep\d1\d2\d3\keep.txt"
"sparse.bin" "sparse.bin"
"empty.txt" "empty.txt"
"exact.bin" "exact.bin"
"odd.bin" "odd.bin"
```

Names:

```
"small.txt" "plain.txt"
"small.txt" "café.txt"
"small.txt" "řeč-日本.txt"
"small.txt" "smile-😀.txt"
"small.txt" "UPPER and lower.TXT"
"small.txt" "dup.txt"
"exact.bin" "dup.txt"
"attr-ra.txt" "props\P-ra.txt"
"attr-ha.txt" "props\P-ha.txt"
"attr-sa.txt" "props\P-sa.txt"
"attr-rhs.txt" "props\P-rhs.txt"
"attr-none.txt" "props\P-none.txt"
"small.txt" "<the letter n 250 times>.txt"
"small.txt" "<the letter m 251 times>.txt"
```

**The reference binaries are pinned.** `CabInterop make-fixtures --work <empty folder outside the repository>` runs on
the Windows test machine, unelevated. Before anything else it hashes `makecab.exe` and `cabinet.dll` of the Windows
system folder. Their SHA-256 values must be `0580E09A7C12F3144FCEF1EEA64067B5BA36A2070D31DB01B697CAC1CA64D369` and
`5A40A149FA96A2788BA281E2E964AC983DE3C6EA931E9DF44B6693F1FAE10EDF` (`CODECS.md` §7.3). With any other binary the tool
writes no cabinet, prints the two hashes it found and exits non-zero: that is the stop condition of WP-F1, and the
package reports the hashes.

**Building and accepting.** The tool writes the inputs, sets times and attributes, writes each directive file, runs
`makecab.exe /F <file>.ddf`, parses each cabinet with `CabTestParser`, and accepts a cabinet only when all of the
following hold. A cabinet that fails is not committed, and the failure is a stop condition of WP-F1.

| Fixture | Must hold |
|---|---|
| All | `expand.exe -F:* <cabinet> <folder>` (for a set: `extrac32.exe /Y /A /E /L <folder> <first cabinet>`) gives files equal to the inputs; for `M:OnlyEmpty`, which has one file, `extrac32.exe` is used instead (EX5-19); for `dup.txt`, `expand` keeps the first entry (EX5-15) |
| `M:Stored`, `M:Mszip` | Two CAB folders; `typeCompress` 0x0000 and 0x0001; every block but a CAB folder's last has `cbUncomp` 32,768; every checksum is non-zero; `M:Mszip` has at least one block with `cbData` 32,775, the frame that lies wholly inside `random.bin` (EX2-5) |
| `M:Lzx15` to `M:Lzx21` | Three CAB folders; `typeCompress` 0x0F03 to 0x1503 (EX2-2) |
| `M:Names` | `attribs` 0x20 for ordinary ASCII names other than the five attribute entries and 0xA0 for the three names with other characters; the stored bytes of those three are the UTF-8 bytes of §2.3; the five attribute entries carry 0x21, 0x22, 0x24, 0x07, 0x00; two entries named `dup.txt` with the expected SHA-256 of `small.txt` and `exact.bin` in that order, taken directly from their distinct inputs. Extract both by occurrence in the read lane; `expand` alone only witnesses the first; names of 254 and 255 bytes (EX2-7 to EX2-9) |
| `M:Names1252` | Name bytes `63 61 66 E9 2E 74 78 74` and `9E 65 6E 61 2E 74 78 74`; `attribs` 0x20 |
| `M:EmptyFolder` | Three CAB folders, the second with `cCFData` 0 and the `coffCabStart` of the third (EX2-3) |
| `M:OnlyEmpty` | 70 bytes; one CAB folder with `cCFData` 0 and `coffCabStart` 70 |
| `M:Reserve` | `flags` 0x0004; sizes 40, 3, 5; every reserve byte zero (EX3-2) |
| Sets | At least three cabinets, each 307,200 bytes but the last; flags 0x0002, 0x0003 …, 0x0001; one `setID`; at least one record with `cbUncomp` 0; at least one entry with `iFolder` 0xFFFF; at least one cabinet whose `szCabinetPrev` is not the cabinet before it; at every boundary the entries continued to the next cabinet and those continued from the previous one are the same list in the same order (EX2-15, EX14-15) |

`make-fixtures` then writes `FileCat.Cab.json`: the versions and SHA-256 of `makecab.exe`, `cabinet.dll` and
`expand.exe`; the Windows build; each input's name, length and SHA-256; each directive file's text, with the two
folders written as the placeholders `<in>` and `<out>`; for each
cabinet its file name, length, SHA-256, header fields, the end of the header and the length of the two tables, per
CAB folder `typeCompress`, `cCFData`, uncompressed size, data bytes (the bytes of its `CFDATA` records: headers,
reserves and payloads), payload bytes (the sum of `cbData`), the count of blocks without a checksum (any stored `csum`
of 0), and
per file entry the name bytes in hexadecimal, `cbFile`, `uoffFolderStart`, `iFolder`, `date`, `time`, `attribs` and
the content's SHA-256. `CabFixtures` reads this file. The cabinets are not reproducible on a machine with another
time zone; the pins are what the tests check.

The EX-ASTRA-1 16,384-byte small-media sets are frozen separately under
`tests/FileCat.Core.Tests/TestData/Archives/CabFragments/{Stored,Mszip,Lzx}`. Run
`python eng/validation/cab-archive/make_small_media_fixtures.py --work <empty scratch folder>` on the pinned Windows
machine to rebuild them. `FileCat.Cab.Fragments.json` records the source recipe and hash, normalized DDF text, tool
hashes, cabinet hashes and block fields, and the independently extracted source hash. The generator checks each
complete set with 7-Zip 24.01; Windows `extrac32` refuses these small-media sets as recorded by EX-ASTRA-1.

### 3.2 Fixtures built by `CabTestBuilder`

`CabTestBuilder` (test-only, `tests/FileCat.Core.Tests/CabTestBuilder.cs`, WP-F1) writes any cabinet byte for byte from
`FORMAT.md` Part A. It shares no code with the product: it has its own checksum routine and its own layout code.

| Member | Effect |
|---|---|
| `AddFolder(typeCompress, blocks…)` | Adds a CAB folder. A block is `Stored(bytes)`; `Mszip(bytes)` (the runtime's deflater behind `CK`, each frame on its own); `LzxRaw(bytes)` (one uncompressed LZX block per frame by `LzxTestStream`, header bit clear, R0 = R1 = R2 = 1, the padding byte of an odd last block written); `Lzx(stream)` (the payloads of an `LzxTestStream`); or `Raw(payload, cbUncomp)`. Per block: `Checksum(value)`, `Reserve(bytes)`, `CbData(value)`, `CbUncomp(value)` override what is written |
| `AddFile(name or name bytes, folder, offset, size, attribs = 0x20, date = 0x5C2F, time = 0x6C5D)` | Adds a file entry exactly as given; `folder` may be 0xFFFD to 0xFFFF. The default date and time are 2026-01-15 13:34:58 |
| `Reserve(header, folder, data, headerBytes)` | Sets flag 0x0004, the three sizes and the header reserve bytes |
| `Set(setId, iCabinet, previous, previousDisk, next, nextDisk)` | Sets the set flags and strings |
| `Field(name, value)` | Overrides one header or CAB folder field after layout: `reserved1` to `reserved3`, `cbCabinet`, `coffFiles`, the version bytes, `flags`, `cFolders`, `cFiles`, `coffCabStart[i]`, `cCFData[i]` |
| `Gap(place, bytes)`, `Trailing(bytes)` | Inserts bytes before the file table, before the first block, between two CAB folders' data, after the last record inside `cbCabinet`, or after the cabinet |
| `Sign(fixture)` | Adds the reserve of `FORMAT.md` A.9 and appends the signature area of §3.6 |
| `Build()`, `BuildSet(parts)` | The bytes; for a set, the cabinets with split blocks and continuation entries by `FORMAT.md` A.8 |

Base cabinets (WP-F1): **`B0`**: one stored CAB folder with `a.txt` = `Lines(40,000)` and `b.txt` = the 5 bytes `bravo`
(blocks of 32,768 and 7,237 bytes; checksums written). **`B1`**: CAB folder 0 MSZIP with `m/one.txt` 50,000,
`m/two.txt` 10, `m/three.txt` 20,000 bytes; CAB folder 1 LZX window 16, written with `LzxRaw`, with `l/one.bin`
70,000, `l/two.bin` 5; CAB folder 2 stored with `s/one.txt` 5, `s/two.txt` 40,000 (contents `Lines` with seeds 101
to 107). Both are admitted by the strict catalog.

**Edge cases for reading** (each is `B0` with the change stated, unless it says "built"). "Package" is the package
whose test uses the fixture first.

| Fixture | Content | Package |
|---|---|---|
| `B:empty36` | Built: the 36-byte header alone | WP-R1 |
| `B:isc` | Built: 64 bytes that start with `49 53 63 28`, the rest zero | WP-R1 |
| `B:table-cut`; `B:name-256`; `B:name-empty` | Built from `B0`: set `cFiles` to 3 and keep the file table and data runs in place. The missing third entry would begin at the first data block, where the file-table bound stops the read. The two intact entries still extract. The other fixtures add a third entry with 256 bytes before its NUL or an empty name. | WP-R1 |
| `B:files-65535` | Built: 65,535 entries, one with data | WP-R1 |
| `B:set-middle-reserve` | Built: flags 0x0007, reserves (8, 2, 0), all four strings | WP-R1 |
| `B:run-overlap`; `B:run-past-end` | Built from two stored CAB folders of one 1,000-byte block each (records of 1,008 bytes): `cCFData` of the first set to 127, so that 127 × 8 bytes pass the second's `coffCabStart` (126 ends exactly there); `cCFData` of the second set to 127, which passes the end of the file. Each also with a data block reserve of 5 bytes, where 78 records of 13 bytes pass and 77 do not | WP-R1 |
| `B:run-shared` | Built: 4,096 CAB folders with one `coffCabStart` and `cCFData` 1, each with one file of 1,000 bytes; after their one block a further CAB folder with `ok.txt` | WP-R1 |
| `B:zero-csum`; `B:zero-csum-2` | Every checksum 0; only block 2's checksum 0. In both, each such block's computed checksum is not 0, so the block is one without a checksum (`CabBlockCheck.NotSupplied`) | WP-R2 |
| `B:csum-computes-zero` | Built: one stored CAB folder whose one block is the four bytes `04 00 04 00` (`cbData` = `cbUncomp` = 4), file `z.bin`. By `FORMAT.md` A.7 the checksum of this record computes to 0, and 0 is stored: the checksum is absent (`CabBlockCheck.NotSupplied`), while its stored field equals the writer’s expected value | WP-R2 |
| `B:bad-csum-2`; `B:mszip-bad-2`; `B:lzx-bad-2` | One payload byte of block 2 inverted, checksum kept; the same in three-block MSZIP and LZX CAB folders holding three files, one ending in each block | WP-R2 |
| `B:stored-4-bad-2`; `B:stored-4-zero-2` | Built: one stored CAB folder of three blocks (32,768, 32,768 and 24,464 bytes) with `one.txt` 20,000 bytes, `two.txt` 30,000, `three.txt` 20,000 and `four.txt` 20,000 (`Lines`), so that `one.txt` lies in block 1 and `four.txt` in block 3. The first has one payload byte of block 2 inverted and its checksum kept; the second is sound, and only block 2's checksum is 0 | WP-R3; WP-R5 |
| `B:oversized-lzx`; `B:oversized-mszip` | Built: an LZX block followed by zero bytes to `cbData` 40,000; an MSZIP block of three stored deflate blocks, `cbData` 32,785 | WP-R2 |
| `B:bomb-lzx` | Built in token mode: 2,100 LZX frames of zero bytes, each a payload of about 32 bytes (matches of 257 bytes in two-bit tokens; about 1,020 to 1 over the CAB folder), 65.6 MiB when decoded; two controls: 2,048 such frames (64 MiB exactly), and 2,100 frames followed by zero bytes to 37 bytes each (885 to 1) | WP-R2 |
| `B:blocks-10000` | Built: one stored CAB folder of 10,000 blocks of one byte | WP-R2 |
| `B:lzx-odd-at-frame-end` | Built in raw mode: one LZX CAB folder (window 15, header bit clear) of 65,536 `Random` bytes as three uncompressed blocks of 1, 32,767 and 32,768 bytes; the padding byte of the second block is the first byte of the second payload (payloads of 32,801 and 32,785 bytes); files `a.bin` and `b.bin` of 32,768 bytes. Variants `-early` (the byte ends the first payload) and `-none` (no byte). The first is admitted by the strict catalog | WP-R2 |
| `B:mszip-trailing` | Built: one MSZIP CAB folder of two blocks (50,000 bytes of `Lines`) whose first payload is followed by `00 00` and whose last by `FF`; `cbData` and checksums fit the longer payloads (EX14-4) | WP-R3 |
| `B:range-past`; `B:folder-index`; `B:marker-no-flag` | `b.txt` with size 10; with `iFolder` 5; with `iFolder` 0xFFFE and no set flag | WP-R3 |
| `B:method-4`; `B:method-15`; `B:lzx-w14`; `B:lzx-w22` | `typeCompress` 0x0004 (and a variant of it with a third entry `e.txt` of length 0); 0x000F; 0x0E03; 0x1603 | WP-R3 |
| `B:block-40000`; `B:block-zero` | A stored block with `cbData` = `cbUncomp` = 40,000; block 2 with `cbUncomp` 0 in a cabinet without set flags | WP-R3 |
| `B:reserve-garbage` | Built: reserves (8, 0, 4) that are not a signature reference; each MSZIP payload replaced by the bytes `43 4B 07` followed by `Random` bytes to its length (the signature, then a deflate block of the reserved type, so that the error is CAB-E-MSZIP-DATA), checksums 0; a second variant with one inverted payload byte and its checksum kept | WP-R3 |
| `B:unsafe-names` | Built: files named `\abs.txt`, `..\escape.txt`, `C:\abs.txt`, `a.txt:stream`, `ctl` + byte 01 + `.txt`, `CON`, `dot.`, `space` + a space, and one safe name | WP-R3 |
| `B:bad-utf8`; `B:slash` | A flagged name `C0 AF 2E 74 78 74`; a name `dir/a.txt` | WP-R3 |
| `B:trailing-16`; `B:cbcabinet` | 16 bytes after the cabinet; `cbCabinet` 100 too large, 100 too small and 0 (three rows) | WP-R3 |
| `B:overlap-gap` | Three rows: `b.txt` at offset 39,995 (it overlaps `a.txt`); the CAB folder longer by 10 bytes with `b.txt` after a gap of 10; unknown flag 0x0008 with `attribs` 0x0120 on `b.txt` | WP-R3 |
| `B:short-frames` | Built: MSZIP blocks of 5,000 bytes each (EX4-3) | WP-R2 (`R:ro06s`) |
| `B:quantum-q` | Two folders. The one-byte `q.bin` has method 0x0A72, `cbUncomp` 1 and a single arbitrary zero payload byte, which FileCat never decodes. The stored `s.txt` remains readable | WP-R1 (`R:ro08`, `R:ro18`) |
| `B:single-file-folders` | Built: three CAB folders (MSZIP, LZX window 15, stored) with one file each; variants with `cbCabinet` 0, with `cbCabinet` larger than the file, and with the reserves (0, 0, 4), whose four reserve bytes in each record are `Random` | WP-R3 |
| `B:cache-reverse` | Built: one stored CAB folder of 100,000 bytes with 1,000 files of 100 bytes whose entries are written in descending offset order | WP-R3 |
| `B:cache-over`; `B:cache-at` | Built in token mode: one LZX CAB folder (window 15) of 513 frames of zero bytes with `first.bin` (100 bytes at offset 0) and `last.bin` (100 bytes) that ends at offset 16,777,217; the same with `last.bin` ending at 16,777,216 | WP-R3 |
| `B:cache-short`; `B:cache-claim` | Built: a stored CAB folder of three blocks whose files cover the first 40,000 bytes only; `B0` with `b.txt` at offset 16,777,000 | WP-R3 |
| `B:cache-over-bad` | `B:cache-over` with one payload byte of block 300 inverted and its checksum kept | WP-R3 |
| `B:control-names` | Built: `B0` with a third and a fourth file whose unflagged names are `63 7F 2E 74 78 74` and `63 81 2E 74 78 74` (the characters U+007F and U+0081, which the index's rule lets pass on every platform) | WP-R3 |
| `B:notes-all` | Built: a stored cabinet with an unflagged name `63 61 66 E9 2E 74 78 74`, a flagged name `C0 AF 2E 74 78 74`, a directory `d\` with two files, signed by `Sign` | WP-R3 |
| `B:damaged-250` | Built: 250 one-block stored CAB folders with wrong checksums, one file each | WP-R5 |
| `B:folders-70` | Built: 70 stored CAB folders | WP-R6 |
| `B:rename` | Built: one MSZIP CAB folder with the names `63 61 66 E9 5C 61 2E 74 78 74` and `63 61 66 E9 5C 62 2E 74 78 74` (unflagged), `75 74 66 5C C3 A9 2E 74 78 74` (flagged) and `70 2F 71 2E 74 78 74` | WP-W6 |
| `B:empties`; `B:data-and-empty`; `B:zero-csum-b1` | `B1` with a fourth, MSZIP CAB folder that holds `e/data.txt` (100 bytes) and the empty files `e/zero1.txt`, `e/zero2.txt`; one stored CAB folder with `d.txt` (5 bytes) and the empty `z.txt`; `B1` with every checksum 0 | WP-W6 |

**Sets** (built by `BuildSet`; WP-R4). The cabinets of a built set are named `<fixture>.1.cab`, `<fixture>.2.cab` and
so on unless the row says otherwise.

| Fixture | Content |
|---|---|
| `B:set-two` | Two stored cabinets: one CAB folder of 105,000 bytes (`x.txt` 60,000, `y.txt` 40,000, `z.txt` 5,000) cut inside block 2, so that `x.txt` and `y.txt` are continued entries and `z.txt` is a plain entry of the second cabinet. The same as MSZIP and as LZX |
| `B:set-three` | Three MSZIP cabinets in which `big.bin` crosses the whole second cabinet (0xFFFF there) and the third cabinet's `szCabinetPrev` names the first |
| `B:set-fragments` | WP-F1 freezes the three sets from the owned inputs and DDF variants in EX-ASTRA-1 at 16,384 bytes per disk with the §3 provenance, byte pins and expected source hash. WP-R4 reads these checked-in bytes on every platform. Also build two short variants: clear a middle fragment's checksum or alter that fragment while keeping its original nonzero checksum. For CAB-T-06 split the valid `B:oversized-mszip` payload across three parts, each below 32,780 bytes. |
| `B:set-many-blocks` | Two stored parts, one file, matching continuing entries. Part 1 holds 65,534 one-byte complete frames and one one-byte leading fragment. Part 2 finishes the fragment with one byte and `cbUncomp=2`, then holds a final one-byte frame. Use raw byte `61` throughout and canonical physical checksum fields. The file spans 65,536 logical frames and contains 65,537 bytes. |
| `B:set-notes` | A complete set of two stored cabinets with the names and the directory of `B:notes-all`; both cabinets are signed |
| `B:set-other-id`; `B:set-skip-index`; `B:set-no-flag`; `B:set-not-cabinet` | `B:set-two` whose second cabinet has another `setID`; has `iCabinet` 2; lacks flag 0x0001; is a text file |
| `B:set-other-method` | `B:set-two` (MSZIP) whose second cabinet's first CAB folder has `typeCompress` 0x0000 |
| `B:set-other-entry`; `B:set-count`; `B:set-order` | `B:set-two` whose second cabinet's entry for `y.txt` differs in its name bytes, in `cbFile`, in `uoffFolderStart`, in `date`, in `time`, in `attribs` (six rows); whose second cabinet has one continued entry fewer; whose second cabinet lists the two continued entries in the other order |
| `B:set-split-zero`; `B:set-split-bad`; `B:set-join-big` | `B:set-two` with the checksum 0 in the first part of the split block; with a wrong checksum in its second part; an MSZIP set whose split block's two records carry 40,000 payload bytes each |
| `B:set-names` | Pairs of cabinets whose next name, and pairs whose previous name, is `..\x.cab`, `sub\x.cab`, `sub/x.cab`, `C:x.cab`, `x.cab:s`, `.`, `..`, `NUL`, `x.cab.`, `x.cab` followed by a space, or holds one of the bytes 01, 7F, 81, 8D, 8F, 90 and 9D (control characters by `char.IsControl` after decoding); the directory also holds a valid cabinet under the plain name `x.cab` |
| `B:set-cycle`; `B:set-1025` | Two cabinets whose next strings name each other; 1,025 generated cabinets in one chain, each with one small file |
| `B:set-no-lead-back` | The two cabinets of `B:set-two` as `x.cab` (index 0, flag 0x0002) and `y.cab` (index 1, flag 0x0001, previous `x.cab`), with a second CAB folder in `y.cab` that holds `own.txt`; the next string of `x.cab` names `w.cab`, which is absent |
| `B:set-length` | Two cabinets of one LZX CAB folder (window 15, token mode) of 2,240 frames of zero bytes; ordinary payloads are padded to 40 bytes, while the compressed tree-header frames need up to 80 bytes. The first cabinet ends inside block 401; one file `big.bin` of 73,400,320 bytes. The verified set remains below the 700:1 expansion bound. |
| `B:set-folders-budget`; `B:set-files-budget`; `B:set-tables-budget` | Generated streams: 17 cabinets of 65,535 CAB folder entries each; 16 cabinets of 65,535 file entries each; 8 cabinets of 65,535 file entries with names of 255 bytes |

**One fixture per row of plan §4.5** (each is `B0` with the change stated, unless it says "built"). "Level" is the
plan's: H `ClassifyHeader`, B `ClassifyBlocks`, D decoding in the strict catalog. The fixtures of level H come with
WP-R1, those of level B with WP-R2, those of level D with WP-W3, with two exceptions: `R:ro06e` comes with WP-R1,
whose test of the run rule uses it, and `R:ro05k`, `R:ro17a` and `R:ro17n` come with WP-R3, whose reader tests use
them.

| Fixture | Change | `CabRefusal` | Place (`Folder`, `File`) | Level | Wire reason |
|---|---|---|---|---|---|
| `R:ro05a`; `R:ro05n` | `coffFiles` = file length + 1; flag 0x0002 with a next name of 256 bytes without a NUL | (`CabHeader.Read` throws) | none: no finding | H | `InvalidArchive` |
| `R:ro05b` | `cbCabinet` = file length + 1 | `InvalidHeader` | −1, −1 | H | `InvalidArchive` |
| `R:ro05c` | Reserve flag with `cbCFHeader` 60,001 (the bytes are present) | `InvalidHeader` | −1, −1 | H | `InvalidArchive` |
| `R:ro05d` | `B:table-cut`: `cFiles` 3 with two entries in the file | `InvalidHeader` | −1, −1 | H | `InvalidArchive` |
| `R:ro01a`; `R:ro01b` | Flag 0x0002 with next strings; flag 0x0001 with previous strings | `SetMember` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro01c` | `b.txt` with `iFolder` 0xFFFD, 0xFFFE, 0xFFFF (three rows), no set flag | `SetMember` | −1, 1 | H | `UnsupportedFeature` |
| `R:ro03` | `flags` 0x0008; 0x8000 (two rows) | `UnknownHeaderFlags` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro02` | `reserved1`, `reserved2`, `reserved3` = 1 (three rows) | `ReservedFieldInUse` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro20` | A 20-byte reserve that begins `00 00 10 00` and 64 bytes after the cabinet, with the offset `cbCabinet` + 8; with offset + length 8 short of the file's end; with the length 1; with the length 4 MiB + 8 and that many bytes after the cabinet (four rows) | `BrokenSignatureReference` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro14a`; `R:ro14b`; `R:ro14c` | `S:structural` with reserve sizes (20, 3, 0); with the byte at reserve offset 12 set to 1; with `cbCFHeader` 24 | `SignedWithExtraReserve` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro04` | 16 bytes `Random` after `cbCabinet` | `TrailingData` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro07` | Built: 1,025 CAB folders without data, one empty file each | `TooManyCabFolders` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro09` | `typeCompress` 0x0004; 0x000F (two rows) | `UnknownCompressionMethod` | 0, −1 | H | `UnsupportedFeature` |
| `R:ro08` | `typeCompress` 0x8000 and 0x0100 on stored data; MSZIP 0x0101; LZX 0x0E03, 0x1603, 0x1513, 0x3503; Quantum with level 0 (0x0A02), level 8 (0x0A82), memory 9 (0x0972), memory 22 (0x1672) (eleven rows; the Quantum rows are `B:quantum-q` with the field changed and need no decoder) | `UnknownCompressionBits` | 0, −1 | H | `UnsupportedFeature` |
| `R:ro18` | `B:quantum-q` | `QuantumUnavailable` | 0, −1 | H | `UnsupportedFeature` |
| `R:ro06a`; `R:ro06b` | Four zero bytes before the file table; before the first block (offsets adjusted) | `NonStandardLayout` | −1, −1 | H | `UnsupportedFeature` |
| `R:ro06c`; `R:ro06d` | The entry of `b.txt` before that of `a.txt`; built: two CAB folders with entries in the order 1, 0 | `NonStandardLayout` | 0, 1; 0, 1 | H | `UnsupportedFeature` |
| `R:ro05m` | `b.txt` with `iFolder` 5 | `InvalidArchive` | −1, 1 | H | `InvalidArchive` |
| `R:ro10` | `b.txt` with `attribs` 0x0120 | `UnknownAttributes` | 0, 1 | H | `UnsupportedFeature` |
| `R:ro11` | `b.txt` with the flagged name `C0 AF 2E 74 78 74` | `NameNotUtf8` | 0, 1 | H | `UnsupportedFeature` |
| `R:ro12` | `b.txt` named `..\escape.txt`; `\abs.txt`; `C:\abs.txt`; `a.txt:stream`; with the unflagged name bytes `63 7F 2E 74 78 74`; with `63 81 2E 74 78 74` (six rows; the last two are the names of `B:control-names`, which the browsing reader lists as readable and `ArchiveWritePolicy.ValidateName` refuses) | `UnsafeName` | 0, 1 | H | `UnsupportedFeature` |
| `R:ro19` | `a.txt` renamed `a`, `b.txt` renamed `a\b.txt` | `NameClash` | 0, 0 | H | `UnsupportedFeature` |
| `R:ro13` | `b.txt` at offset 39,995 (the CAB folder holds 40,005 bytes) | `OverlappingFiles` | 0, 1 | H | `UnsupportedFeature` |
| `R:ro16a`; `R:ro16c` | `b.txt` at offset 40,010 (the CAB folder holds 40,015 bytes); `a.txt` at offset 10 with `b.txt` after it (the CAB folder holds 40,015 bytes) | `UnownedBytes` | 0, 1; 0, 0 | H | `UnsupportedFeature` |
| `R:ro05r` | `B:run-overlap` | `InvalidArchive` | 0, −1 | B | `InvalidArchive` |
| `R:ro05e`; `R:ro05f`; `R:ro05g` | A stored block with `cbUncomp` 0; with `cbData` 100 and `cbUncomp` 101; an MSZIP block with `cbUncomp` 32,769 | `InvalidArchive` | 0, −1 | B | `InvalidArchive` |
| `R:ro05h`; `R:ro05i` | `cCFData` 3 with two records in the file; `b.txt` with size 10 | `InvalidArchive` | 0, −1; 0, 1 | B | `InvalidArchive` |
| `R:ro06e`; `R:ro06f` | `B1` with eight zero bytes between the data of CAB folders 0 and 1 (offsets adjusted); eight zero bytes after the last record, with `cbCabinet` = the file length | `NonStandardLayout` | 1, −1; 2, −1 | B | `UnsupportedFeature` |
| `R:ro06s` | `B:short-frames` | `NonStandardLayout` | 0, −1 | B | `UnsupportedFeature` |
| `R:ro15a`; `R:ro15b` | Built: an LZX block followed by zero bytes to `cbData` 38,913; an MSZIP block of an empty fixed block and two stored blocks, `cbData` 32,781 (EX5-1) | `OversizedBlock` | 0, −1 | B | `UnsupportedFeature` |
| `R:ro16b` | The CAB folder holds 40,015 bytes; the files cover 40,005 | `UnownedBytes` | 0, −1 | B | `UnsupportedFeature` |
| `R:ro05j`; `R:ro05k` | `B:bad-csum-2`; built: an MSZIP block with checksum 0 whose deflate stream lacks its last byte | `InvalidArchive` | none: no finding | D | `InvalidArchive` |
| `R:ro17a`; `R:ro17n` | Built: one LZX CAB folder (window 15) whose one block is vector 2 of `CODECS.md` §4.6 followed by two zero bytes (`cbData` 22, checksum recomputed), file `abc.txt` of 3 bytes; `B1` with one zero byte after the first payload of its LZX CAB folder | `UnusedBlockBytes` | none: no finding | D | `UnsupportedFeature` |
| `R:ro17m` | `B:mszip-trailing` | `UnusedBlockBytes` | none: no finding | D | `UnsupportedFeature` |

Each fixture triggers its row and no earlier row of the table of plan §4.5; `CabRulesTests` (§2.3, §2.4) and
`CabRefusalWordingTests` (§5.4) assert that. The column "Place" is the pair `CabFinding.Folder`, `CabFinding.File`
that the classifier of the fixture's level returns, by the paragraph "The place a finding names" of plan §4.5; where a
row holds fixtures with different places, the pairs stand in the fixtures' order. In `B0`, `a.txt` is entry 0 and
`b.txt` entry 1 of CAB folder 0. `InvalidHeader` and `TooManyCabFolders` are conditions about the header and name no
place. A gap between two block runs names the CAB folder that starts after the gap (`R:ro06e`), and a last record that
does not end at `cbCabinet` names the last CAB folder that has blocks (`R:ro06f`). A row marked "none" has no finding
of `ClassifyHeader` or `ClassifyBlocks`: the header does not parse, or the rule is found by decoding (level D);
`CabRules.ExplainRefusal` then names no place (§5.4). Rule 1 of `FORMAT.md` A.1 has no fixture: it holds by
definition, because no field places the CAB folder array; level H tests rules 2 and 3 (`R:ro06a`, `R:ro06b`) and level
B rules 4 and 5 (`R:ro06e`, `R:ro06f`). A stored block is never `OversizedBlock`: a stored `cbData` other than
`cbUncomp` is `InvalidArchive` (`R:ro05f`; `FORMAT.md` A.7). The depth and length limits of the index cannot be
reached by a cabinet's names of at most 255 bytes, so that row of `FORMAT.md` A.6 has no fixture. The counterpart of
`R:ro17a` that the strict catalog admits is vector 2 alone (`cbData` 20): the one byte left is the padding byte of
`CODECS.md` §3.7.

**Planner sources.** The fixtures with the prefix `P:` (`P:names`, `P:attributes`, `P:reserve-header`,
`P:set-fields`, `P:folders-1024`, `P:last-empty`) are defined with the planner tests in §5.3.
They are built by `CabTestBuilder` like the fixtures above and are members of `CabFixtures`; `P:folders-1024` is
added by WP-W3, the others by WP-W5.

### 3.3 Fixtures of the in-test mutation suite

`ArchiveFuzzTests.Damaged_archives_are_refused_or_listed_never_crashed_on` gains these rows (WP-R7), each with the default 100 rounds, 60 seconds and 512 MiB per round. A row is a committed file name, which the
suite copies to `damaged.<rest of the name>`, so the copy ends in `.cab`:

`FileCat.Cab.Stored.cab`, `FileCat.Cab.Mszip.cab`, `FileCat.Cab.Lzx15.cab`, `FileCat.Cab.Lzx21.cab`,
`FileCat.Cab.Names.cab`, `FileCat.Cab.Reserve.cab`, `FileCat.CabSet.Mszip.1.cab` (alone, so the damaged copy is a set
member without its neighbours).

`InspectorFuzzTests` gains the rows "cab" (`M:Mszip`) and "cab-signed" (`S:structural`), 200 rounds each (WP-R6).
`ArchiveFormatTests.Damaged_archives_of_every_format_report_damage_never_other_errors` gains `M:Mszip` and `M:Lzx18`
(WP-R3). Host files are not reachable by name; their rounds are in `EmbeddedCabinetHostReaderTests` (§2.13).

### 3.4 Quantum fixtures

Removed by the owner's decision of 1 December 2026 (plan §10.2, OQ-1): FileCat does not decode Quantum. No Quantum fixture is made or committed.

### 3.5 Machine-local lanes

Nothing of these lanes is committed or copied into the repository; each test deletes what it wrote. The IExpress
lane belongs to WP-E2, the signed-cabinet lane to WP-R6 (digest) and WP-S1 (states).

| Lane | Test | What runs | Expected |
|---|---|---|---|
| IExpress package | `CabLocalLaneTests.An_IExpress_package_lists_its_cabinet_and_reads_its_files` (W, `FILECAT_CAB_IEXPRESS=1`) | Writes two files and the directive file of EX8 into a temporary folder, runs `iexpress.exe /N /Q <file>.sed`, opens the package through `EmbeddedCabinetHostReader` | One member `RCDATA-CABINET-1033.cab`; entering it lists the two files with their bytes |
| Windows' own signed cabinets | `CabAuthenticodeDigestTests.Windows_own_signed_cabinets_match_their_signed_digest`, `CabinetTrustTests.Windows_own_cabinets_give_the_states_of_EX7` (W, `FILECAT_CAB_SYSTEM_SIGNED=1`) | Every file `*.cab` under the Windows directory outside its `Temp` folder, opened read-only where it lies with sharing for readers, writers and deletion | §2.8 and §2.14 |

### 3.6 Signed fixtures

| Route | How | Used by |
|---|---|---|
| Structural (`S:structural`; WP-F1) | `CabTestBuilder.Sign(cabinet)` takes an unsigned cabinet without a reserve (the base is `B0`) and gives it the layout of `FORMAT.md` A.9: flag 0x0004 and the sizes (20, 0, 0) with the 20 reserve bytes; `cbCabinet`, `coffFiles` and every `coffCabStart` raised by 24; the signature of `CabSignedFixture.Build` appended and padded with zero bytes to a multiple of 8; the reserve's offset set to `cbCabinet` and its length to the padded length. The signature's layout is the table below this one | Every test that names `S:structural`. On Windows the expected results are an untrusted root and, after a change, a bad digest (EX16-4) |
| Variants (WP-R6) | The same fixture with one difference each. `S:nested`: a second `signedData` in the unauthenticated attribute 1.3.6.1.4.1.311.2.4.1. `S:sha1`, `S:sha384`, `S:sha512`, `S:md5`: the indirect data names that algorithm (OID 1.3.14.3.2.26, 2.16.840.1.101.3.4.2.2, 2.16.840.1.101.3.4.2.3 or 1.2.840.113549.2.5) and holds the cabinet digest and the link hash in it, with the lengths of its elements following; the signer's digest algorithm, the message digest and the RSA signature stay SHA-256. `S:link`: the link hash is the SHA-256 of the four bytes of the number `cbCabinet` + 1 (EX16-4). No test expects a Windows result of a variant other than `S:link`. `S:in-set`: `iCabinet` 1; flag 0x0002 with next strings (two rows). `S:extra-reserve`: `R:ro14c`. `S:broken`: `R:ro20`. `S:not-pkcs7`: the layout of A.9 with 64 `Random` bytes as its signature area. `S:huge`: a generated content source whose `cbCabinet` is 134,217,729 (one byte above C-SIG-DIGEST-MAX), and one of exactly 134,217,728 whose signed digest is right | `CabInspectorTests` (§4.5), `AuthenticodeSignatureTests`, `CabAuthenticodeDigestTests` (§2.8) |
| Windows' own cabinets | Read in place (§3.5) | The only route to a signature that Windows accepts |
| `signtool` digest flow (EX7-8) | `CabSigntoolLaneTests` (Core; W; `FILECAT_CAB_SIGNTOOL`): writes `B0` and the public certificate (`probe.cer`) to a temporary folder; `signtool sign /fd SHA256 /f probe.cer /dg <folder> file.cab`; signs the digest file with the in-memory key; `signtool sign /di <folder> file.cab` | Its three methods: `signtool_signs_a_cabinet_without_a_reserve_and_FileCat_reads_the_result` (WP-R6: the layout of EX7-8; CAB-S-20; the strict catalog admits it with the signature bit from WP-W3 on); `A_change_with_consent_gives_a_cabinet_that_signtool_signs_again` (WP-W7); `A_changed_bit_gives_bad_digest_in_Windows_and_CAB_S_21_in_FileCat` (WP-S1) |

**Layout of the structural signature** (`CabSignedFixture.Build(ReadOnlySpan<byte> cabinet)`, where `cabinet` already has
the reserve; written in DER with `AsnWriter`; EX16-1 to EX16-4):

| Part | Content |
|---|---|
| Key and certificate | `RSA.Create(2048)`, once per test run, held in memory. A `CertificateRequest` for the subject `CN=FileCat CAB test signature (untrusted)` with SHA-256 and PKCS #1 v1.5 padding; extensions: basic constraints (critical, not a certificate authority), key usage `DigitalSignature` (critical), enhanced key usage 1.3.6.1.5.5.7.3.3 (not critical); `CreateSelfSigned` from one day before the current time to 30 days after it. Nothing is written to a certificate store or to disk |
| Outer element | SEQUENCE { OID 1.2.840.113549.1.7.2, `[0]` { the signed data } } |
| Signed data | SEQUENCE { INTEGER 1; SET { SEQUENCE { OID 2.16.840.1.101.3.4.2.1, NULL } }; SEQUENCE { OID 1.3.6.1.4.1.311.2.1.4, `[0]` { the indirect data } }; `[0]` { the certificate's `RawData` }; SET { the signer } } |
| Indirect data | The 142 bytes that `EXPERIMENTS.md` EX16 gives, with the link hash and the cabinet digest in their places. The link hash is the SHA-256 of the four bytes of `cbCabinet` as the header of `cabinet` holds them. The cabinet digest is the digest of `FORMAT.md` A.9, which the fixture computes with its own code and not with `CabAuthenticodeDigest` |
| Signer | SEQUENCE { INTEGER 1; SEQUENCE { the certificate's `IssuerName.RawData`, INTEGER: its serial number, unsigned and big-endian }; SEQUENCE { OID 2.16.840.1.101.3.4.2.1, NULL }; the authenticated attributes; SEQUENCE { OID 1.2.840.113549.1.1.1, NULL }; OCTET STRING: the signature } |
| Authenticated attributes | The 126 bytes that EX16 gives, with the message digest in its place. The message digest is the SHA-256 of the 139 content bytes of the indirect data: its first three bytes, the tag and the length, are not hashed (EX16-2) |
| Signature | `RSA.SignData` with SHA-256 and PKCS #1 v1.5 over the 126 bytes of the authenticated attributes with the first byte `a0` replaced by `31` (EX16-2) |

### 3.7 Program-file and installer fixtures

`PeTestBuilder` and `CompoundFileTestWriter` are created by WP-E1. A fixture marked "generated" is a source whose
bytes are computed when read. Every fixture of this section is a byte array or a generated source: a locator test
reads it as an `ICabSource`, a test of the host reader puts it into `CabMemoryFiles` together with the files beside
it, and a test that goes through the provider writes it to a temporary folder (§2.13).

| Fixture | Built by | Content |
|---|---|---|
| `H:pe-rcdata` | `PeTestBuilder` (test-only; from `FORMAT.md` B.1): a DOS header, PE signature, COFF header, PE32+ optional header with 16 data directories and one section `.rsrc`; no code | A resource of type 10, name `CABINET`, language 1033 holding `B1` |
| `H:pe-overlay` | `PeTestBuilder` | After the section: `B0`; 100 bytes that include `MSCF` with version 1.2 and a cabinet cut after 40 bytes; `S:structural` |
| `H:pe-both`, `H:pe-many`, `H:pe-none` | `PeTestBuilder` | A resource and an overlay cabinet; 65 resources that are cabinets; resources that are not cabinets |
| `H:pe-repeat` | `PeTestBuilder` | 100 resource data entries with the same `DataRVA` and `Size`, which hold `B0` |
| `H:pe-candidates` | `PeTestBuilder` | An overlay of 4,097 decoys of 36 bytes (`MSCF`, version 1.3, `coffFiles` 0) followed by `B0` |
| `H:pe-read-budget` | `PeTestBuilder` | A file of about 1.2 MiB: one cabinet image whose file table of 60,000 entries fills 1 MiB and whose last entry has no NUL, 100 resource data entries that start at that image with sizes that differ by one byte, and a later resource with `B0` |
| `H:cfb-v3`, `H:cfb-v4`, `H:cfb-mini`, `H:cfb-fragmented` | `CompoundFileTestWriter` (test-only; from `FORMAT.md` B.2 and B.3): writes headers, FAT, DIFAT, mini FAT, a flat directory with the installer's root class, streams with encoded names | A cabinet stream of more than 4,096 bytes (`B1`) in 512-byte and in 4,096-byte sectors; a cabinet of 1,000 bytes (built) in the mini stream; a stream whose sectors alternate with another stream's |
| `H:cfb-shared-chain` | `CompoundFileTestWriter` | 1,000 root streams that all start at the sector of one cabinet stream |
| `H:cfb-chain-steps` | `CompoundFileTestWriter` | 8,000 root streams over one chain of 8,000 sectors of 512 bytes: stream i starts at sector i and has the size (8,000 − i) × 512; every sector begins with 36 bytes that pass `LooksLikeCabinet` and whose `coffFiles` is 0, so that the header does not parse |
| `H:msi-built` | `CompoundFileTestWriter` | As `H:cfb-v4` with `_StringPool`, `_StringData`, `_Tables`, `_Columns` and a `Media` table written by the test (two-byte and four-byte `LastSequence`, two-byte and three-byte string references), and variants of the `Media.Cabinet` values that a test states |
| `H:msi` | `CabInterop make-msi --work <empty folder outside the repository>` on the Windows test machine: `WindowsInstaller.Installer`, `OpenDatabase(path, 3)`; `CREATE TABLE` for `Media` and `File` with the documented columns; `INSERT` of the `Media` rows `1, 2, '#sample.cab'` and `2, 3, 'FCEXT1.CAB'` and three `File` rows; a `_Streams` record `sample.cab` with `SetStream` of a cabinet built by `CabTestBuilder` (files `FileKeyAlpha`, `filekeybeta`); `Commit` (EX9). The generator then clears the root storage creation and modification FILETIME fields, which Windows Installer stamped during Commit, to make the package bytes reproducible. | Committed as `FileCat.Cab.Installer.msi` with `FCEXT1.CAB` (built by `CabTestBuilder`: `FileKeyGamma`, `FileKeyDelta`) beside it, only after the command's stream inventory shows exactly the seven streams of EX9-2 and nothing else; the inventory, normalization, `msi.dll`'s version and both SHA-256 values go into `FileCat.Cab.json` |

## 4. Read behavior

### 4.1 Consumers of the archive read API

`CabConsumerTests` is in Core and drives the provider (`ArchiveProvider`, `ZipProvider`, `JobManager`) as
`ArchiveFormatTests` does; `CabBrowsingUiTests` is in App and drives the main window. WP-R3 writes both. D-R12: no
consumer needs CAB-specific code beyond the rows of plan §2.4.

| Consumer | Class and method | Asserts | Fixture |
|---|---|---|---|
| Panel listing; Enter by name | `CabConsumerTests.The_panel_lists_directories_implied_by_names_with_sizes_times_and_details` | Root and `deep/d1/d2/d3` enumerate; directories have no time and no details; a file has size, time and the Details text CAB-D-10 with {method} MSZIP, {n} 1 or 2, {count} 2 and the word for the archive attribute; `props/P-none.txt`, which has no attribute, has the text without the attribute part and its separator; the local provider flags `x.cab` as a container | `M:Mszip`, `M:Names` |
| Panel, control characters in names | `CabBrowsingUiTests.A_control_character_in_a_name_is_shown_as_an_escape` | The two rows of `B:control-names` show their names through the existing safe-name formatting (`Formatters.SafeName`), each control character as an escape; the rows are available, and F3 shows their content (`FORMAT.md` A.6) | `B:control-names` |
| Viewer (F3) | `CabConsumerTests.A_member_opens_as_content_and_reads_at_any_offset`; `CabBrowsingUiTests.F3_on_a_member_shows_its_text` | Reads at offset 0, in the middle and at the end equal the input; the viewer shows the first line of `text.txt` | `M:Lzx18` |
| Quick view | `CabBrowsingUiTests.Quick_view_shows_the_focused_member` | The pane shows `small.txt` | `M:Mszip` |
| Copy out (F5) | `CabConsumerTests.Copying_members_out_gives_bytes_and_times_and_applies_no_attribute` | Files equal; `LastWriteTimeUtc` is the member's time; the copies of `props/P-ha.txt`, `P-sa.txt`, `P-rhs.txt` are not hidden, system or read-only; an entry with `_A_EXEC` is only copied, never run (D-R11) | `M:Names`, built |
| Move out (F6) | `CabBrowsingUiTests.F6_out_of_a_cabinet_is_refused_with_the_existing_text` | "Moving members out of this archive is not supported here. Copy (extract) them with F5." with the existing suffix | `M:Mszip` |
| Change commands before WP-W7 | `CabConsumerTests.Before_writing_exists_a_cabinet_is_read_only_with_the_existing_text` | While `ArchiveProvider.WriteProfiles` has no entry for `Cab` (every build before WP-W7): `GetCapabilities` of a plain cabinet's root has none of `Delete`, `TransferTarget`, `Rename`, `CreateDirectory` or the edit capability, and `ExplainUnavailable` answers for each of them, `CreateDirectory` (F7) included, with the existing "FileCat cannot write this archive format." followed by the existing sentence about copying members out with F5 (plan §5.2.5). WP-W7 removes the method; from then on §5.4 and §5.6 test the reasons with and without a listed route | `M:Mszip` |
| Unpack | `CabBrowsingUiTests.Unpack_extracts_the_cabinet_under_the_cursor`; `…Unpack_asks_before_extracting_a_cabinet_with_a_listing_warning` | An `Extract` job with every file; for a cut file table the existing "Archive warnings" question shows CAB-N-07 | `M:Mszip`, `B:table-cut` |
| Find inside archives | `CabConsumerTests.Find_inside_archives_finds_member_names_of_a_cabinet` | The mask `*.bin` finds `bin/code.bin` and `bin/random.bin`; contents are not searched; an archive inside the cabinet is reported as a file and not opened; a cabinet without files yields no member and no issue | `M:Mszip`, built, `B:empty36` |
| Search within results | `CabConsumerTests.Narrowing_a_result_set_keeps_matching_members_of_a_cabinet` | `SearchSession.Narrow` keeps members whose names match | `M:Mszip` |
| Nested, cabinet inside | `CabConsumerTests.A_cabinet_inside_a_ZIP_and_inside_a_7z_opens_through_the_spool` | Listing and bytes equal the direct ones; the reason for changes is "Archives inside other archives are read-only."; Find does not look into it | `M:Mszip` packed by the tests |
| Nested, archive inside a cabinet | `CabConsumerTests.A_ZIP_and_a_cabinet_inside_a_cabinet_open_through_the_spool` | Both inner archives list and read; the depth limit and its text are the existing ones | built |
| Drag-out | `CabConsumerTests.Members_are_staged_for_dragging_with_time_and_download_mark` | `DragStaging.Stage` gives read-only copies with the member's time and the outer file's mark | `M:Mszip` |
| File-list export | `CabConsumerTests.The_file_list_of_a_cabinet_exports_names_sizes_and_times` | `FileListExport` rows for a recursive selection inside the cabinet | `M:Mszip` |
| Comparisons | `CabConsumerTests.A_cabinet_s_tree_compares_equal_to_its_extracted_copy`; `CabBrowsingUiTests.Compare_directories_runs_between_a_cabinet_and_a_folder` | `TreeCompare` of the cabinet's root with an extracted copy: `Complete` is true, no entry reports a folder that could not be read, and no entry differs in name or size; the command "Compare directories" runs and marks nothing | `M:Mszip` |
| Ctrl+PgDn by signature | `CabBrowsingUiTests.Ctrl_PgDn_opens_a_cabinet_under_another_extension` | The tab's location is `ArchiveProvider.ForFile(path, ArchiveKind.Cab)` with the session "Cab" | `M:Mszip` copied to `x.bin` |
| History and restored tabs | `CabConsumerTests.A_location_with_the_session_Cab_survives_JSON_and_reopens`; `CabBrowsingUiTests.A_restored_tab_and_a_history_entry_inside_a_cabinet_reopen_it` | The JSON holds `"v":"Cab"`; after a save and load the tab lists the same directory | `x.bin` as above |
| Disk-space analysis | `CabConsumerTests.Analysis_counts_cab_files_in_the_archive_family` | `AnalysisClassification` gives the family `archive` for the extension `cab` | — |
| Hidden-file filter | `CabConsumerTests.Hidden_and_system_attributes_neither_hide_nor_flag_rows` | Rows of `props/` have none of `EntryFlags.Hidden`, `System`, `ReadOnly` and `Attributes` 0; with `ShowHidden` false they stay visible | `M:Names` |
| Mark-of-the-Web | `CabConsumerTests.Extracting_from_a_marked_cabinet_marks_every_file` | With the `MarkingOps` double of `NestedArchiveTests`: each extracted file gets the cabinet's mark, also from a cabinet inside a marked ZIP | `M:Mszip` |
| EFS refusal (W, on the EFS fixture of `ArchiveEfsSpoolTests`) | `CabEfsTests.An_EFS_protected_cabinet_reads_forward_and_refuses_extraction_drag_and_a_disk_spool`; from WP-R4 `…An_EFS_protected_later_cabinet_of_a_set_refuses_the_same` | The existing texts of `ArchiveOuterEfs`; no disk cache is created | `M:Mszip`, `M:SetMszip` |
| Elevated refusal | `CabConsumerTests.An_elevated_FileCat_refuses_a_nested_cabinet_with_the_existing_text` | Under `ProcessAuthorityScopes.ElevatedOrRoot(true)`: "Nested archives cannot be opened while FileCat runs … because they require a user-local spool." with `ProcessAuthorityScopes.RunningAs` | cabinet inside a ZIP |

**A note reaches the panel, and Unpack only to say why an archive has no members** (D-R12, D-R16). Two sinks
implement `ReportNote`, the panel's and Unpack's `CollectSink` (plan §5.2.4); for every other consumer a note does
not exist. Each row runs on `B:notes-all` in WP-R3, a signed cabinet with legacy names whose notes are CAB-N-03,
CAB-N-05 and CAB-N-06, and from WP-R4 also on `B:set-notes`, a signed complete set with the same names, whose notes
begin with CAB-N-01. Neither fixture has a warning. Unpack's use of a note for an archive without members is tested
in §2.6 (`CabSetUiTests`).

| Consumer | Class and method | Asserts |
|---|---|---|
| Panel | `CabBrowsingUiTests.Notes_show_in_the_banner_and_leave_the_listing_complete` | The banner and the real file-list peer's ItemStatus/HelpText contain CAB-N-01 (the set only), CAB-N-03, CAB-N-05 and CAB-N-06 in order on the populated root. The list reports the actual visible row count. The focused row's description contains none of these notes. An empty later volume exposes CAB-N-08 on the list peer from WP-R4. `Listing.Issues` is empty and the listing remains complete. After entering `d`, the banner and list peer have no root notes |
| Find | `CabConsumerTests.Notes_do_not_reach_Find` | `ProviderArchiveMembers.List` reports every file once and never calls `reportIssue`; the search's result set is complete |
| Unpack | `CabBrowsingUiTests.Unpack_of_a_cabinet_with_notes_asks_nothing` | No "Archive warnings" question and no notice that shows a note, because the cabinet has members; one `Extract` job with every file; its state is `Completed` and it has no issue |
| F5 of a directory | `CabConsumerTests.Copying_a_directory_out_of_a_cabinet_with_notes_completes_without_an_issue` | F5 of `d` and of the whole root: job state `Completed`, no issue, every file copied |
| File-list export | `CabConsumerTests.Notes_do_not_reach_the_file_list_export` | `FileListExport` of a recursive selection is not refused, records no issue and has every row |
| Comparison of trees | `CabConsumerTests.Notes_do_not_reach_the_tree_comparison` | `TreeCompare` with the extracted copy: `Complete` is true and no entry reports a folder that could not be read |
| Compare directories | `CabBrowsingUiTests.Compare_directories_accepts_a_listing_with_notes` | The notice "Compare needs two complete listings without read errors. Reread both folders first." is not shown; the comparison runs |

### 4.2 Single cabinets, damage and partial listings (`CabReaderTests`, Core, WP-R3)

**One row for every row of plan §3.2.** The methods without a class are in `CabReaderTests` (specified in the second
table); Find methods are in `CabConsumerTests`; Test methods are in `CabTestCommandTests` (§4.4).

| Condition of plan §3.2 | Listing, view, copy out, Unpack | Find | Test |
|---|---|---|---|
| Sound cabinet | `Every_makecab_fixture_lists_its_members_and_reads_their_bytes` | `Find_inside_archives_finds_member_names_of_a_cabinet` | `A_sound_cabinet_reports_every_file_passed_and_the_job_completes` |
| Blocks without a checksum | `Blocks_without_a_checksum_read_normally_and_say_nothing` | `Find_reports_the_names_of_a_damaged_cabinet_without_an_issue` | `Files_in_blocks_without_a_checksum_are_decoded_only_and_the_job_warns` |
| Checksum mismatch, decoder error or missing data in block k | `Damage_in_a_block_fails_the_files_it_reaches_and_no_others` | The same Find method | `Damaged_files_are_named_and_their_root_fails` |
| A CAB folder whose block run cannot fit | `A_CAB_folder_whose_run_cannot_fit_fails_its_files_with_CAB_E_RUN` | The same Find method | `A_CAB_folder_whose_run_cannot_fit_is_reported_file_by_file` |
| File table cut short, an entry that does not fit, has no NUL within 256 bytes or has an empty name | `A_cut_file_table_lists_the_earlier_entries_with_warning_CAB_N_07` | `Find_reports_the_listed_names_of_a_cut_file_table_with_its_warning` | `A_damaged_file_list_is_reported_and_the_listed_files_are_tested` |
| Header damage | `A_file_that_does_not_open_as_a_cabinet_fails_the_listing_with_its_reason` | `Find_does_not_search_a_file_that_does_not_open_as_a_cabinet` | `A_file_that_does_not_open_as_a_cabinet_gives_its_reading_error` |
| A file that starts with `ISc(` under the name `.cab` | The same listing method (CAB-E-ISCAB) | The same Find method | The same Test method |
| File range outside its CAB folder, CAB folder index out of range, continuation marker without the set flag | `A_bad_range_index_or_marker_fails_that_file_only` | `Find_reports_the_names_of_a_damaged_cabinet_without_an_issue` | `Damaged_files_are_named_and_their_root_fails` |
| Unknown method, LZX window outside 15 to 21, Quantum memory outside 10 to 21 | `Unsupported_methods_list_and_refuse_content` | The same Find method | `Unsupported_compression_is_reported_as_not_checked` |
| Quantum CAB folder | `A_Quantum_CAB_folder_follows_the_decoder_s_presence` | `Find_reports_the_names_of_a_damaged_cabinet_without_an_issue` | `Unsupported_compression_is_reported_as_not_checked` |
| Block with `cbData` above the FDI limit of its method but at most 65,535 | `Blocks_up_to_65535_payload_bytes_are_decoded` | The same Find method | `Oversized_blocks_are_noted` |
| Block with `cbUncomp` above 32,768, or 0 where no continuation is allowed | `A_block_that_claims_an_impossible_size_is_damage_from_there_on` | The same Find method | `Damaged_files_are_named_and_their_root_fails` |
| Data that does not decode in a cabinet with reserve fields | `Undecodable_data_in_a_cabinet_with_reserves_adds_the_encryption_hint` | The same Find method | `Undecodable_data_in_a_cabinet_with_reserves_adds_the_hint_to_its_line` |
| Unsafe name | `Unsafe_names_are_listed_unavailable_by_the_existing_rules` | The same Find method | `Unsafe_and_duplicate_names_are_tested_for_content` |
| Name with a byte above 0x7F and no UTF-8 flag | `Unflagged_high_bytes_show_the_1252_reading_with_note_CAB_N_03` | The same Find method (by the shown name) | `A_sound_cabinet_reports_every_file_passed_and_the_job_completes` on `M:Names1252` |
| Flagged name that is not valid UTF-8 | `A_flagged_name_that_is_not_UTF_8_shows_the_1252_reading_with_note_CAB_N_05` | The same Find method | The same Test method on `B:bad-utf8` |
| Two entries with the same name | `Duplicate_names_are_both_listed_and_read_by_occurrence` | `Find_reports_both_entries_of_a_duplicate_name` | `Unsafe_and_duplicate_names_are_tested_for_content` |
| Overlapping file ranges, gaps between ranges, unknown flag or attribute bits, data after the cabinet | `Overlaps_gaps_unknown_bits_and_trailing_bytes_read_each_file_from_its_own_range`; the Info view: `CabInspectorTests` (§4.5) | `Find_reports_the_names_of_a_damaged_cabinet_without_an_issue` | `A_sound_cabinet_reports_every_file_passed_and_the_job_completes` on `B:overlap-gap` |
| More than 1,000,000 entries | `CabSetTests.A_set_stops_at_its_entry_and_table_budgets` (§4.3) | `CabSetTests.A_set_at_its_entry_budget_is_listed_found_and_tested_as_far_as_it_was_read` (the files listed) | The same method (the files listed) |
| First reachable cabinet of a complete set | `CabSetTests.The_first_reachable_cabinet_lists_every_file_of_the_set_once` (§4.3) | `CabSetTests.Find_over_a_directory_with_a_whole_set_reports_each_file_once` | `A_set_is_tested_through_its_first_reachable_cabinet` |
| Any other cabinet of a set | `CabSetTests.Any_other_cabinet_of_a_set_lists_nothing_and_names_the_first`; Unpack: `CabSetUiTests.Unpack_of_a_later_cabinet_shows_its_note_and_extracts_nothing` (§2.6) | `CabSetTests.Find_over_a_directory_with_a_whole_set_reports_each_file_once` (nothing from a later cabinet) | `A_later_cabinet_tested_with_its_first_cabinet_is_covered`; `A_later_cabinet_tested_alone_warns_that_nothing_was_tested` |
| First reachable cabinet of an incomplete set | `CabSetTests.A_missing_later_cabinet_gives_warning_CAB_N_02_and_fails_only_the_files_that_need_it` and the other incomplete-set methods of §4.3 | `CabSetTests.Find_over_an_incomplete_set_reports_the_listed_names_with_its_warning` | `An_incomplete_set_gives_one_line_with_the_set_s_reason` |
| Signed cabinet | `A_signed_cabinet_lists_completely_with_note_CAB_N_06`; CAB-N-06w: `CabProviderNotesTests` (§2.26) | `CabConsumerTests.Notes_do_not_reach_Find` (§4.1) | `A_signed_cabinet_is_tested_and_adds_CAB_T_13` |
| Zero files (36-byte cabinet) | `Empty_files_and_a_cabinet_without_files_read_as_empty` | `Find_inside_archives_finds_member_names_of_a_cabinet` (no member) | `A_cabinet_without_files_says_so` |
| `versionMajor.versionMinor` other than 1.3 | `A_file_that_does_not_open_as_a_cabinet_fails_the_listing_with_its_reason` (CAB-E-VERSION); by signature: `ArchiveFormatTests.A_cabinet_is_known_by_its_suffix_and_by_its_signature` (§2.5) | `Find_does_not_search_a_file_that_does_not_open_as_a_cabinet` | `A_file_that_does_not_open_as_a_cabinet_gives_its_reading_error` |
| Extraction metadata (D-R11) | `CabConsumerTests.Copying_members_out_gives_bytes_and_times_and_applies_no_attribute`; `…Extracting_from_a_marked_cabinet_marks_every_file` (§4.1) | — | — |

**The methods of `CabReaderTests`.** The reader is opened through `CabReader.Open(path, ICabFileAccess, ct)` with
`CabMemoryFiles`, or through the provider where the row says so.

| Subject | Method | Asserts | Fixture |
|---|---|---|---|
| Sound cabinet | `Every_makecab_fixture_lists_its_members_and_reads_their_bytes` | Names in entry order, sizes, SHA-256 of each member equal the pins; no warning, and no note except CAB-N-03 for `M:Names1252` (its own row below) | Every single `M:` cabinet |
| D-R04 | `Members_carry_path_size_packed_size_time_and_details` | Raw path with `/`; `Kind` File; `Size` = `cbFile`; not encrypted; no link; `Details` CAB-D-10. `CompressedSize` is −1 except for the only file entry of its CAB folder with `cbFile` > 0 in a cabinet outside a set; there it is the next CAB folder's `coffCabStart`, or for the last CAB folder `cbCabinet`, minus `coffCabStart`, minus `cCFData` × (8 + `cbCFData`), which equals the pinned payload bytes; with `cbCabinet` 0 or larger than the file the file length takes its place; a result outside 1 to the file length is −1. The variant with a data block reserve gives the payload bytes without the reserves | `M:Lzx21` (`ladder.bin`), `M:Names`, `M:Reserve`, `B:single-file-folders` |
| Plan §7.1 | `The_listing_reads_no_block_header` | A counting source serves no byte at or after the first `coffCabStart` while the cabinet is listed | `M:Lzx21` |
| `Format`, cursor | `Format_is_CAB_D_20_and_the_reader_shares_one_cursor` | `Format` is CAB-D-20; `SharesCursor` true | `M:Mszip` |
| Times | `Times_are_local_clock_times_and_invalid_fields_give_none` | `date` 0x5C2F with `time` 0x6C5D is 2026-01-15 13:34:58 local, converted with `TimeZoneInfo.Local`; month 13, 31 February, hour 24, minute 60, seconds field 30, and `date` 0: no time | built |
| Times | `Local_times_that_do_not_exist_or_occur_twice_use_the_standard_offset` | For every hour of 2026 in the local zone: an invalid or ambiguous time converts with the base offset, every other with the zone's offset | built |
| D-R05, cursor | `Reading_in_archive_order_decodes_each_CAB_folder_once` | A counting source reads each record once | `M:Lzx21` |
| C-CAB-FOLDER-CACHE | `A_small_CAB_folder_is_decoded_once_whatever_the_order_of_its_files` | The files of the first CAB folder read in reverse entry order, and 1,000 files whose entries lie in descending offset order read in listing order: each record is read once | `M:Mszip`, `B:cache-reverse` |
| C-CAB-FOLDER-CACHE | `A_CAB_folder_whose_files_need_more_than_16_MiB_uses_the_cursor` | `last.bin`, then `first.bin`: with `needed` = 16,777,217 the first record is read twice; with `needed` = 16,777,216 once | `B:cache-over`, `B:cache-at` |
| Plan §5.2.3 | `The_cache_holds_what_the_files_need_and_grows_with_the_bytes_decoded` | A CAB folder whose files cover its first 40,000 bytes: the third record is never read. An entry that claims an end near 16 MiB in a CAB folder of 40,005 bytes: under 1 MiB is allocated; `a.txt` reads; the claiming file fails with CAB-E-RANGE | `B:cache-short`, `B:cache-claim` |
| Plan §5.2.3 | `Opening_a_file_of_another_CAB_folder_drops_the_cache` | A file of CAB folder 0, one of CAB folder 1, then another of CAB folder 0: the records of CAB folder 0 are read a second time | `M:Mszip` |
| D-R07, cache | `Damage_in_a_cached_CAB_folder_keeps_the_earlier_files_readable` | The cache keeps the bytes decoded before the damaged block together with the damage. The file that ends before the damaged block reads before and after a failing request for a later file; the later files fail with the block's error each time. A counting source shows that the CAB folder is decoded once: after the first request no record is read again, neither for the earlier file, which is served from the cache, nor for a later file, which fails without another decoding; no record after the damaged block is ever read | `B:mszip-bad-2`, `B:lzx-bad-2` |
| D-R07, cursor | `Damage_under_the_cursor_discards_it_and_an_earlier_file_decodes_again_from_the_start` | A CAB folder above the cache limit: `first.bin` reads; `last.bin` fails with CAB-E-DATA for block 300 of CAB folder 1; `first.bin` then reads again, and the counting source shows the first record read once more, because the cursor was discarded and the decoder started anew; a second request for `last.bin` fails with the same error | `B:cache-over-bad` |
| Plan §5.2.3 | `Open_returns_at_once_and_the_first_Read_positions_the_reader` | No record is read before the first `Read`; the stream has exactly `cbFile` bytes and is not seekable | `M:Lzx21` |
| Plan §5.2.3 | `A_second_Open_ends_the_stream_handed_out_before` | Its next `Read` throws `ObjectDisposedException` | `M:Mszip` |
| Plan §7.1 | `Cancellation_and_disposal_are_seen_before_every_block` | While the cache is filled, while earlier files are skipped and while a file is read: `OperationCanceledException` for the token given to `Open`, `ObjectDisposedException` after `Dispose` from another thread, within one block | `M:Lzx21`, `B:cache-over` |

| Zero files; empty files | `Empty_files_and_a_cabinet_without_files_read_as_empty` | Empty streams; the listing is complete and, for the 36-byte cabinet, empty | `B:empty36`, `M:OnlyEmpty`, `M:EmptyFolder` |
| No checksum | `Blocks_without_a_checksum_read_normally_and_say_nothing` | Bytes equal; no warning and no note | `B:zero-csum` |
| Damage in block k | `Damage_in_a_block_fails_the_files_it_reaches_and_no_others` | Rows stored, MSZIP, LZX, with one rule for all three: the files that end before the block are read, and every other file of the CAB folder fails with CAB-E-DATA and its block and CAB folder numbers. In `B:stored-4-bad-2` `one.txt` is read and `two.txt`, `three.txt` and `four.txt` fail, although `four.txt` lies wholly behind the block; in `B:bad-csum-2` both files fail. A decoder error gives the decoder's own text (CAB-E-MSZIP-DATA for `R:ro05k`); the listing stays complete | `B:bad-csum-2`, `B:stored-4-bad-2`, `B:mszip-bad-2`, `B:lzx-bad-2`, `R:ro05k` |
| Run check | `A_CAB_folder_whose_run_cannot_fit_fails_its_files_with_CAB_E_RUN` | Each of the 4,096 files fails with CAB-E-RUN and no block of their CAB folders is read; `ok.txt` reads; the listing is complete | `B:run-shared`, `B:run-overlap`, `B:run-past-end` |
| File table cut | `A_cut_file_table_lists_the_earlier_entries_with_warning_CAB_N_07` | Three rows with their details; the warning arrives through `warn`; the listing is incomplete; the listed files read | `B:table-cut`, `B:name-256`, `B:name-empty` |
| Not a cabinet | `A_file_that_does_not_open_as_a_cabinet_fails_the_listing_with_its_reason` | Named `x.cab`: 64 zero bytes, the first 35 bytes of `B0`, a header that points outside the file and a neighbour name without an end (one of 256 bytes without a NUL, and one of 10 bytes that reaches the end of the file) give CAB-E-NOTCAB with the matching detail; `B:isc` gives CAB-E-ISCAB; version 1.2 gives CAB-E-VERSION | built, `B:isc` |
| Bad range, index, marker | `A_bad_range_index_or_marker_fails_that_file_only` | CAB-E-RANGE for `b.txt`; `a.txt` reads; both are listed | `B:range-past`, `B:folder-index`, `B:marker-no-flag` |
| Unknown method, bad window | `Unsupported_methods_list_and_refuse_content` | CAB-E-METHOD with the {method} form of CAB-D-09. The zero-length entry of the variant of `B:method-4` opens as an empty stream: a file without bytes is served before any check of its CAB folder (plan §5.2.3) | `B:method-4`, `B:method-15`, `B:lzx-w14`, `B:lzx-w22` |
| Quantum | `A_Quantum_CAB_folder_follows_the_decoder_s_presence` | `q.bin` is listed and opening it throws CAB-E-QTM-NONE, while `s.txt` reads (FileCat has no Quantum decoder, OQ-1) | `B:quantum-q` |
| Oversized block | `Blocks_up_to_65535_payload_bytes_are_decoded` | Bytes equal | `B:oversized-lzx`, `B:oversized-mszip` |
| Impossible block size | `A_block_that_claims_an_impossible_size_is_damage_from_there_on` | `cbUncomp` 40,000, and `cbUncomp` 0 in a cabinet without set flags: CAB-E-BLOCK with its block and CAB folder numbers | `B:block-40000`, `B:block-zero` |
| Trailing payload bytes | `Bytes_a_block_s_decoder_does_not_need_are_ignored` | Bytes equal for MSZIP blocks with bytes after their deflate stream and for an LZX frame with bytes after it | `B:mszip-trailing`, `R:ro17a`, `R:ro17n` |
| Padding byte | `An_odd_uncompressed_block_that_ends_a_frame_reads_with_its_byte_in_the_next_payload` | `a.bin` and `b.bin` equal the input; with the byte at the end of the first payload or absent, `a.bin` reads and `b.bin` fails with CAB-E-LZX-BLOCK | `B:lzx-odd-at-frame-end` and its variants |
| Reserve and undecodable data | `Undecodable_data_in_a_cabinet_with_reserves_adds_the_encryption_hint` | CAB-E-MSZIP-DATA, and CAB-E-DATA for the variant with a kept checksum, each followed by a space and CAB-E-RESERVE; not added for a signature reserve, and not to a text outside the list of `UI_TEXT.md` §8.2 (CAB-E-RANGE for a file whose range passes the CAB folder, CAB-E-BLOCK for a block of 40,000 bytes, both in a cabinet with the same reserves) | `B:reserve-garbage`, `S:structural` with a flipped payload byte |
| Unsafe name | `Unsafe_names_are_listed_unavailable_by_the_existing_rules` | Eight rows, by the index's existing rule (`SafeNames.Validate`). `\abs.txt`, `..\escape.txt`, `C:\abs.txt` and `a.txt:stream` are `EntryFlags.Unavailable` on every platform. The name with the byte 01, `CON`, `dot.` and the name that ends in a space are unavailable on Windows, and listed and readable on Linux and macOS, where the rule lets them pass (`FORMAT.md` A.6). Opening an unavailable member throws the existing text for a member with an unsafe name; the safe name reads | `B:unsafe-names` |
| High bytes, no flag | `Unflagged_high_bytes_show_the_1252_reading_with_note_CAB_N_03` | "café.txt", "žena.txt"; the note once, among the notes and not among the warnings | `M:Names1252` |
| Flagged, not UTF-8 | `A_flagged_name_that_is_not_UTF_8_shows_the_1252_reading_with_note_CAB_N_05` | The note; the file reads under the shown name | `B:bad-utf8` |
| Control characters (`FORMAT.md` A.6) | `A_control_character_that_the_index_lets_pass_is_listed_and_readable` | The files named with U+007F and with U+0081 are listed without `EntryFlags.Unavailable` on every platform, under names that hold those characters, and read their bytes; the name with the byte 81 also gives note CAB-N-03. The panel shows each character as an escape (`CabBrowsingUiTests.A_control_character_in_a_name_is_shown_as_an_escape`, §4.1). The strict rule refuses the same names (`R:ro12`, §3.2) | `B:control-names` |
| Duplicate names | `Duplicate_names_are_both_listed_and_read_by_occurrence` | Two rows `dup.txt` with the existing duplicate-names warning. The two members have different indices. Opening each gives the independently generated bytes of I10 (45) and I6 (32,768), respectively. Reversing their occurrences fails the test | `M:Names` |
| Signed | `A_signed_cabinet_lists_completely_with_note_CAB_N_06` | The note; no warning; all files read | `S:structural` |
| Notes | `Notes_keep_their_order_and_only_two_conditions_warn` | `Notes` is CAB-N-03, CAB-N-05, CAB-N-06 in this order; `warn` is called for no fixture of this table except the cut file tables | `B:notes-all`, every fixture of this table |
| Overlap, gap, unknown bits, trailing bytes, `/` | `Overlaps_gaps_unknown_bits_and_trailing_bytes_read_each_file_from_its_own_range` | Each file's bytes are those of its own range; unknown flag and attribute bits change nothing; `dir/a.txt` lies under `dir`; the four rows with bytes after the cabinet or a wrong `cbCabinet` read | `B:overlap-gap`, `B:slash`, `B:trailing-16`, `B:cbcabinet` |
| Reserves | `A_cabinet_with_reserves_reads_like_any_other` | Bytes equal | `M:Reserve` |
| Short frames | `Frames_shorter_than_32768_before_the_last_are_read` | Bytes equal | `B:short-frames` |
| Memory | `Reading_a_whole_cabinet_allocates_tables_buffers_one_decoder_at_a_time_and_the_cache` | The reading thread allocates under 32 MiB | `M:Lzx21` |
| Memory kept (plan §5.2.1) | `CabLayoutMemoryTests.A_reader_keeps_at_most_its_estimate_and_the_archive_index_counts_it` (collection `AllocationMeasured`) | A cabinet of 65,535 CAB folders without data and one empty file: the layout has 65,535 logical CAB folders and runs; what the whole heap keeps while the reader is open is at most `CabReader.RetainedBytes` plus 1 MiB; the estimate is at most the tables as stored plus 112 bytes for each CAB folder entry (24 for the entry, 48 + 8 for the logical CAB folder, 32 for its run) plus 64 KiB; `CabPhysicalRun` is 32 bytes and `CabLogicalMember` 56; after the same cabinet is listed through `ArchiveProvider`, `RetainedIndexBytes` is at least the reader's estimate | built |
| Through the provider | `The_provider_opens_a_cabinet_by_name_with_CabDiskFiles` | A listing through `ArchiveProvider` of the file on disk equals the in-memory one; the cabinet's handle is among the listing's volume witnesses, and a change to the file rebuilds the listing | `M:Mszip` on disk |

`CabConsumerTests` also exercise these bounds through the real provider and its consumer (WP-R3):

- `Cancel_or_close_interrupts_a_small_late_member_in_the_real_provider`: open a one-byte member late in a large solid folder. Opening returns before the prefix is decoded. Hold a block at a test barrier, cancel its extraction token or release its `ProgressiveContent` concurrently, and allow the block to finish. The next block is never decoded. The operation completes without a lock cycle, yields no completed stage, and a fresh request can read the archive. Exercise a cache fill and a cursor skip. Check the unchanged protected-output EFS observation and a non-CAB provider's existing open path.
- `A_read_operation_bounds_reverse_and_alternating_folder_access`: repeatedly seek backward through 1,000 tiny members of two folders above 16 MiB, through extraction, search and nested-spool dispatch. Count physical record bytes and decoded bytes. Each total is at most twice its first-traversal bytes plus C-CAB-REPLAY-SLACK, including failed or abandoned opens. The next charged record gives CAB-E-REPLAY before it is decoded. Reading a cached member costs zero. A fresh forward operation and an independent concurrent operation succeed. A reduced test key limit exercises saturation without allocating a million objects.
- `Without_a_file_identity_the_read_operation_still_bounds_reverse_access`: the same alternating reads of `last.bin` and `first.bin` with the provider's source and opened-source identities giving none, as on FAT32 and exFAT: the reads of one operation reuse the listing its first read built (`ArchiveReadOperation.ScopeKey`), the replay account is keyed by each cabinet's path, length and last-write time, and the reads end with CAB-E-REPLAY as with identities (CABR-Q1).
- `Without_a_file_identity_a_copy_job_keeps_its_listing_between_its_folder_listings` (V2-02): an 8 MiB stored CAB folder of 12 files in 12 folders, without identities: a copy job extracts them all, and a lasting operation's reads with a folder listing and another operation's read between them build one listing, the others one each; a listing no longer releases one that a lasting read operation that has not ended uses for the same file.
- `Without_a_file_identity_only_a_lasting_operation_that_has_not_ended_keeps_its_listing` (R-03): eight one-read operations (as previews read) leave one listing, not eight; a lasting operation's listing stays across another operation's read and is reused, and goes with the next listing once the operation ended.
- `Without_a_file_identity_the_copy_job_and_the_tree_comparison_keep_their_listing_while_they_read_and_end_it` (F-6 of the follow-up to the focused verification): a cabinet of three folders with a 4 KiB file each, without identities and change tokens. After a copy job extracted it, a one-read operation's listing leaves only its own (the job's operation ended). A tree comparison by size and content against the extracted copy finds the three files the same and builds five listings: the root's and the three folders', which it lists depth first between its reads, and one that its three reads share (the comparison's operation is lasting); afterwards a one-read operation's listing leaves only its own (it ended).
- `Without_a_file_identity_drag_staging_keeps_its_listing_while_it_reads_and_ends_it` (F-6): the same cabinet; drag staging of the three files, with a listing of the archive's root made from the identity check of the read after the staging's listing was built: two listings in all (the staging's three reads share one), and afterwards a one-read operation's listing leaves only its own. Skipped when elevated or root, where staging is refused.
- `Within_an_operation_a_cabinet_rewritten_in_place_with_its_length_and_time_gets_a_new_listing` (V2-10): without identities and change tokens, a cabinet rewritten in place with the same length and its last-write time restored gets a new listing at the operation's next read (`VerifyHeld` compares the archive file's first and last 4 KiB), and its bytes are the new cabinet's; a same-length, same-time file put at the path in place of the held one (renamed away) leaves the operation reading the held file.
- `A_volume_with_an_identity_and_no_change_token_is_compared_by_its_identity_before_its_rows_are_published` (V2-09): with change tokens off and identities on, a path whose identity changes from a note's callback, before the rows are published, makes the listing fail with "An archive volume changed since its catalog was built." and publish nothing.
- `Without_a_file_identity_one_operation_reads_many_files_in_reverse_from_one_listing`: corpus R's R-19 cache-reverse (1,000 members of 100 bytes, listed in the reverse of their order in one stored CAB folder) with no identities: one operation reads every member in listing order, each with its bytes, from one retained listing whose decode cache serves the reverse order within the replay slack; a later operation and a read outside any operation build their own, which replaces it. The same without change tokens either, as the FAT sandbox measured FAT32 and exFAT (GN-6: a token-less volume was refused, so no cabinet there could be listed). Before, every read built a listing and decoded from the folder's start, and the shared replay account (CABR-Q1) refused the reads.
- `A_cabinet_that_vanishes_before_its_replay_key_is_taken_releases_its_reader` (Linux): without a file identity, a cabinet deleted after it was opened makes the replay key's stat fail; the listing fails, and no descriptor of the deleted file stays open (RF-03).

Find rows (`CabConsumerTests`): `Find_reports_the_names_of_a_damaged_cabinet_without_an_issue` is a theory over
`B:zero-csum`, `B:bad-csum-2`, `B:run-shared`, `B:range-past`, `B:method-4`, `B:quantum-q`, `B:oversized-lzx`,
`B:block-40000`, `B:reserve-garbage`, `B:unsafe-names`, `M:Names1252`, `B:bad-utf8` and `B:overlap-gap`: every listed
name is reported and `reportIssue` is never called. `Find_reports_both_entries_of_a_duplicate_name`: both `dup.txt`
entries, with the existing duplicate-names warning as the one issue.
`Find_reports_the_listed_names_of_a_cut_file_table_with_its_warning`: the two listed names, and CAB-N-07 as the issue.
`Find_does_not_search_a_file_that_does_not_open_as_a_cabinet`: for 64 zero bytes, `B:isc` and a version-1.2 cabinet
named `x.cab`, `ProviderArchiveMembers.List` yields no member and throws the reading error.

### 4.3 Sets (`CabSetTests`, Core, WP-R4)

Sets are opened through `CabMemoryFiles` unless a row says "on disk". A reason in a row is one of the eight reasons of
CAB-N-02 (`UI_TEXT.md` §8.1), named here by its situation, with {name} = the neighbour's name as the header gives it,
decoded by `CabNames` rule 2. A set has one reason, chosen by `FORMAT.md` A.8 ("Reason of an incomplete set"): that
of the confirmation when it failed; otherwise that of the backward walk when the first reachable cabinet still has
flag 0x0001; otherwise that of the forward walk. A step of a walk has the reason of the first row of that table
that applies. With one cabinet found, CAB-N-02 and CAB-D-21 use the singular form of `UI_TEXT.md` §1.

| Rule of `FORMAT.md` A.8 | Method | Asserts | Fixture |
|---|---|---|---|
| D-R09; rules 1, 5, 6 | `The_first_reachable_cabinet_lists_every_file_of_the_set_once` | Each set opened through its first cabinet: `f00.txt` to `f09.txt` once, in set order, sizes and SHA-256 by the pins; `Format` CAB-D-21 with {count} = the number of cabinets; note CAB-N-01 with the same {count}; no warning; in CAB-D-10 the CAB folders are counted over the whole set | `M:SetStored`, `M:SetMszip`, `M:SetLzx` |
| D-R09 | `Any_other_cabinet_of_a_set_lists_nothing_and_names_the_first` | Each later cabinet: no rows; note CAB-N-08 with {name} = the first cabinet's file name; no warning. `VolumePaths` is the opened cabinet first, then the cabinets of the walk back, nearest first; where a previous name skips cabinets, the skipped ones are not among them. `Rediscover` returns the same paths in the same order and opens no file; `ArchiveLength` is the opened cabinet's length. The reader keeps those cabinets open and closes every other stream the resolution opened: when `Open` returns, `CabMemoryFiles` records as closed every stream of a cabinet that is neither the opened one nor one of the walk back | the three sets |
| Rule 2 | `The_walk_back_follows_szCabinetPrev_also_where_it_skips_cabinets` | From the last cabinet of the stored set, and from the third cabinet of `B:set-three`, whose previous names skip a cabinet, CAB-N-08 names the set's first cabinet | `M:SetStored`, `B:set-three` |
| "Which cabinet lists the set", step 3 | `An_earlier_cabinet_that_does_not_lead_back_makes_the_opened_cabinet_its_own_first` | `y.cab` lists `own.txt`, `z.txt` and, once each, its continuation entries; warning CAB-N-02 with the reason for earlier parts that do not lead back; no note CAB-N-01 or CAB-N-08; `own.txt` reads and the files of the continued CAB folder fail with CAB-E-SET. `x.cab` opened by itself lists its files with the warning for `w.cab` that was not found, and they fail with CAB-E-SET | `B:set-no-lead-back` |
| D-R09 | `A_cabinet_whose_previous_cabinet_is_missing_is_the_first_reachable_one` | Without the first cabinet, the second lists the files that start in the remaining cabinets and, once each, its own continuation entries; warning CAB-N-02 with {count} = the cabinets found and the reason of the backward walk, a name that was not found, with the first cabinet's name; the continuation entries and every other file of the CAB folder they continue fail with CAB-E-SET; files of later CAB folders read. With the last cabinet removed as well, both walks fail and the reason is still that of the backward walk | `M:SetMszip` |
| Rules 3, 4 | `Files_that_cross_cabinets_read_whole_and_split_blocks_are_joined` | Every file's bytes; decoder state carries across the boundary; each physical record's checksum is checked on its own: a split block with one part's checksum 0 reads and counts as a block without a checksum; with one part's checksum wrong it fails with CAB-E-DATA | the three sets; `B:set-two`, `B:set-split-zero`, `B:set-split-bad` |
| Rule 4, C-CAB-BLOCK-READ | `A_joined_payload_above_65535_bytes_is_damage` | The files from that block on fail with CAB-E-BLOCK; earlier files read | `B:set-join-big` |
| Rules 2–4 | `Three_fragments_form_one_block_and_counts_are_per_cabinet` | The stored, MSZIP and LZX sets reproduce the fixed input. All three fragment checks cover their own headers/payloads. The middle-zero variant is decoded only, a mismatch is damage at the logical block, and removing the middle cabinet leaves the file unavailable (CAB-E-SET). The oversized MSZIP control gives CAB-T-06 once. The 65,536-frame folder reads entirely; neither the 16-bit physical count nor the writer's size limit applies across parts. | `B:set-fragments`, `B:set-many-blocks` |
| Missing cabinet | `A_missing_later_cabinet_gives_warning_CAB_N_02_and_fails_only_the_files_that_need_it` | Each later cabinet removed in turn, the set opened through its first: the reason of the forward walk, a name that was not found, with the missing cabinet's name; {count} = the cabinets found; no note CAB-N-01; `Format` is CAB-D-21 with the cabinets found. With the second cabinet removed one cabinet is found, and both texts use their singular form; files whose CAB folder is present from its first block to their end read; the others throw CAB-E-SET; the files of cabinets after the gap are not listed; the listing is incomplete | `M:SetMszip`, `M:SetStored` |
| Missing cabinet, order | `Entries_that_continue_into_a_missing_part_are_unavailable_before_any_read` | `SplitSet` without its second cabinet: the continuation entry of the last cabinet found is set-unavailable in the layout, `Open` throws CAB-E-SET before any read, the CAB folder's `Needed` is 32,768 (the first file's end only), and Test gives (2, 1, 0, 0, 1) with no CAB-T-15. The physical set whose second cabinet continues another file (`secondEntry` "other"), complete: the same layout, `Open` and `Needed` results; Test gives (2, 1, 0, 1, 0), no archive error and no CAB-T-15 | built (`SplitSet`) |
| Missing end, found files | `Files_that_end_in_a_found_cabinet_read_although_their_CAB_folder_s_end_is_missing` | One stored CAB folder over three cabinets: without the third, and with a third whose boundary does not match, `x.txt` (continued from the first, ending in the second) and `b.txt` read and pass Test, `y.txt` (continuing into the third) is set-unavailable (CAB-E-SET; Test: CAB-T-07 or damaged); the intact set reads all four. A file that passes through a middle cabinet (0xFFFF) and ends in the third reads while the fourth is missing (RF-01) | `SpanSet`, built; a four-cabinet chain, built |
| Entries across one boundary | `Entries_that_cross_one_boundary_pair_in_order_with_the_next_cabinet_s` | Two files cross the end of the first cabinet in one split stored block; the second cabinet ends the first (0xFFFD) and passes the second on (0xFFFF): without the third cabinet only `x.txt` is set-unavailable (CAB-E-SET at `Open`) and `a.txt` reads, Test (2, 1, 0, 0, 1); with it both read, Test (2, 2, 0, 0, 0). Pairing the entries in reverse, or every outgoing entry with the first incoming one, fails it (CABS V-03) | a three-cabinet set, built |
| "Which cabinet lists the set" | `Every_cabinet_between_two_parts_of_a_file_is_needed` | The stored set without the cabinet that `f07.txt` crosses whole: `f07.txt` fails with CAB-E-SET although its first and last parts are present | `M:SetStored` |
| Rule 6 | `Continued_entries_are_confirmed_by_position_and_a_mismatch_is_damage` | Rows: the k-th continued entry differs in name bytes, `cbFile`, `uoffFolderStart`, `date`, `time`, `attribs`; the counts differ; the same entries in another order. The set has one logical CAB folder, broken at the boundary: `x.txt`, `y.txt` and `z.txt` all need the part after it and fail with CAB-E-SET. The listing is complete with note CAB-N-01 and no warning | `B:set-other-entry`, `B:set-count`, `B:set-order` |
| Continuity | `A_continuation_with_another_method_is_damage` | The three files fail with CAB-E-SET, as in the row above; the listing is complete | `B:set-other-method` |
| Name | `A_neighbour_name_must_be_one_safe_path_segment` | For each name of the fixture, as next name and as previous name: `CabMemoryFiles` records no request for it or for `x.cab`; the set is incomplete with the reason for a name FileCat does not follow | `B:set-names` |
| Location | `Neighbours_are_looked_up_in_the_naming_cabinet_s_directory_only` | Every recorded `OpenRead` is a plain name of that directory, with `followFinalLink` false; the opened cabinet itself was opened with `followFinalLink` true | `B:set-two` |
| Case | `A_single_case_insensitive_match_is_taken_and_two_are_ambiguous` | With a case-sensitive directory the name is looked up among the names `ListNames` gives: an exact name is taken; without an exact name one differently cased name is opened; two give the reason for more than one match; a name that is not listed is never opened and gives the reason for a name that was not found. `ListNames` is called exactly once while a set of four cabinets is resolved. When `ListNames` throws an `IOException` or an `UnauthorizedAccessException`, no sibling is opened, the set is incomplete with the directory-check reason, and `ListNames` is not called a second time. On the Linux test machine the first three cases on disk | `B:set-two`, `M:SetMszip` renamed |
| File type | `Links_directories_and_special_files_are_not_neighbours` (on disk; U for the link and FIFO rows) | A symbolic link to the real second cabinet, a directory and a FIFO with the neighbour's name: the set is incomplete with the one reason for a name that could not be opened as a regular file; the link's target is not read | `B:set-two` |
| Files opened (plan §7.1) | `A_neighbour_that_cannot_be_opened_makes_the_set_incomplete_and_never_fails_the_listing` | The directory holds the neighbour's name and `OpenRead` throws for it, in one row an `IOException` and in one an `UnauthorizedAccessException`: both give the same reason as the row above, because the resolver does not tell the causes of a failed open apart; the listing does not fail, and the files of the cabinets already read stay listed. A name the directory does not hold gives the reason for a name that was not found instead | `B:set-two` |
| Coherence | `A_neighbour_with_another_setID_index_or_flag_is_not_the_expected_cabinet` | Four rows, the text file included (its header throws `InvalidDataException`, which ends the walk and does not fail the listing): the reason for a cabinet the set does not expect | `B:set-other-id`, `B:set-skip-index`, `B:set-no-flag`, `B:set-not-cabinet` |
| Cycles, C-CAB-SET-MAX | `A_cycle_ends_at_the_repeated_file_and_a_chain_of_1025_is_incomplete` | The cycle: the listing ends; the set is incomplete with the reason for a cabinet the set does not expect, because the first cabinet, which the resolution holds and reuses, does not have the next index; `CabMemoryFiles` records one `OpenRead` for each of the two cabinets and no second one. The chain: 1,024 cabinets are listed, the 1,025th is never opened, and the reason is the one for more than 1,024 cabinets | `B:set-cycle`, `B:set-1025` |
| C-CAB-SET-FOLDERS, C-CAB-SET-TABLES, the index limit | `A_set_stops_at_its_entry_and_table_budgets` | Three rows: 1,048,576 CAB folder entries, 1,000,000 file entries, 128 MiB of table bytes. The reason is the one for more entries than FileCat lists; the cabinet that would pass the budget is not kept and none after it is opened; the entries of the cabinets kept stay listed | `B:set-folders-budget`, `B:set-files-budget`, `B:set-tables-budget` |
| Plan §3.2, more than 1,000,000 entries | `A_set_at_its_entry_budget_is_listed_found_and_tested_as_far_as_it_was_read` (`FILECAT_ARCHIVE_SCALE=1`) | Through the provider: the set stops at its file-entry budget, so the listing holds the 983,025 files of the 15 cabinets kept and carries CAB-N-02 with the reason for more entries than FileCat lists; `ProviderArchiveMembers` reports each of those files once. WP-R5 adds the last assertion to this method: the Test report's `Files` is 983,025 | `B:set-files-budget` |
| `IArchiveLength` | `ArchiveLength_is_the_sum_of_the_cabinets_and_bounds_the_expansion_of_a_member` | For the reader that lists the set, `ArchiveLength` is the sum of the two cabinets' lengths; for a reader of the second cabinet, which lists no file, it is that cabinet's length. Through the provider `big.bin` (70 MiB, about 3,700 times the first cabinet and under 700 times the set) reads completely | `B:set-length` |
| Stability | `A_cabinet_replaced_or_added_after_listing_refuses_reuse_of_the_listing` | `CanReuse` is false after a member is replaced, removed or a missing one appears; `Rediscover` returns the paths in set order and opens no file | `M:SetMszip` on disk |
| Volumes | `Every_cabinet_of_a_listed_set_stays_open_and_is_reported_as_a_volume` | `VolumePaths` has one path per cabinet in set order; on disk `VolumeStreams` has one `FileStream` per cabinet | `M:SetLzx` on disk |
| Volumes without 128-bit file IDs | `A_set_resolves_with_the_fallbacks_of_volumes_without_128_bit_file_IDs` | `M:SetMszip` copied to a temporary folder, opened through its first cabinet with `volumeFallbacks` (the 64-bit file index, the listing with 64-bit IDs and the last-write time, as FileCat uses on FAT32, exFAT and UDF): no warning, no reason, the same volumes, names and bytes as the ordinary lookup | `M:SetMszip` on disk |
| FAT32 and exFAT | `CabFatVolumeTests.A_set_on_a_FAT_volume_resolves_and_every_file_reads` (`FILECAT_TEST_FAT_DRIVE`; W) | `M:SetMszip` copied to a folder of that drive: no warning, no incomplete reason, four volumes, CAB-D-21 with 4, and every file's bytes equal those read from the committed set | `M:SetMszip` on a FAT32 or exFAT drive |
| FAT32 and exFAT | `CabFatVolumeTests.A_7z_and_a_single_and_multipart_RAR_read_from_a_FAT_volume_through_the_provider` (`FILECAT_TEST_FAT_DRIVE`; W) | `7Zip.LZMA2.7z`, `Rar5.rar` and `Rar5.multi.part01.rar` (with its parts) on that drive, listed and their `jpg/test.jpg` and `exe/test.exe` read through `ArchiveProvider` in one operation with FileCat's Windows identity (none there): the bytes equal those read from the test's own volume (V2-09: before GN-6 the volume-token rule refused these too) | `TestData/Archives` |
| FAT32 and exFAT | `CabFatVolumeTests.Corpus_R_reads_from_a_FAT_volume_through_the_provider_as_FileCat_opens_it` (`FILECAT_TEST_FAT_DRIVE`; W) | Corpus R's committed and generated cabinets and sets on that drive, listed and read through `ArchiveProvider` with FileCat's Windows source identity (FILE_ID_INFO, none where the volume lacks 128-bit file IDs) and the volume's own change token, each cabinet's members in one operation: every case passes; the identity and change token the volume gives are written to the test output (GN-5) | corpus R on a FAT32 or exFAT drive; the FAT sandbox (`eng/validation/cab-archive/fat-sandbox`) makes both |
| Plan §7.1 | `Cancellation_is_seen_before_every_neighbour_is_opened` | A token cancelled at the first neighbour request: `OperationCanceledException`; no further `OpenRead` | `M:SetMszip` |
| D-R09, consumers | `Find_over_a_directory_with_a_whole_set_reports_each_file_once` | `ProviderArchiveMembers` over the directory reports each of the ten names once, from the first cabinet, and nothing from the later cabinets; `reportIssue` is not called | `M:SetMszip` on disk |
| Plan §3.2 | `Find_over_an_incomplete_set_reports_the_listed_names_with_its_warning` | The names listed; CAB-N-02 as the issue | `M:SetMszip` without its third cabinet, on disk |
| OD-4 (WP-W7) | §5.4, CAB-RO-01 | — | — |

The consumer rows of §4.1 for notes gain `B:set-notes` in this package, and `CabSetUiTests` (§2.6) covers Unpack.

### 4.4 The Test command (`CabTestCommandTests` and `ProviderArchiveTestExecutorTests`, Core; `CabTestUiTests`, App; WP-R5)

`CabTestCommandTests` runs `CabTester.Run` for the report and a Test job through `JobManager` for the job's lines,
counters, roots, summary and state. The state of a finished job follows the existing rule of `JobManager`: `Failed`
when an item failed or an Error line exists and no item was done or skipped; otherwise `CompletedWithIssues` when an
item failed, an item was skipped, or a Warning or Error line exists; otherwise `Completed`. Lines come in the order
of `UI_TEXT.md` §8.3. A line's `Member` is the file's path for CAB-T-03 and CAB-T-05, the lines that are one per
file, and null for every other line; the job issue's `Path` is the source's path and its `ArchiveMemberPath` is the
line's `Member` (plan §5.2.8), so that a member name is drawn and spoken only through the escaping of the issue list. "A block without a checksum" is a block whose
stored `csum` is 0 (`CabBlockCheck.NotSupplied`), for every computed value.

| Subject | Method | Asserts | Fixture |
|---|---|---|---|
| Sound cabinet | `A_sound_cabinet_reports_every_file_passed_and_the_job_completes` | `Files` = `Checked`; one line CAB-T-01 (Info) with {passed} = {total}; `CoveredBy` null. Job: totals of `Files` items, one `ItemDone` for each file, the root completed, summary CAB-T-20 with its first portion only, state `Completed`. A cabinet with one file uses the singular form. Rows `M:Names1252`, `B:bad-utf8` and `B:overlap-gap` pass the same way | `M:Lzx18`, built |
| No checksum | `Files_in_blocks_without_a_checksum_are_decoded_only_and_the_job_warns` | `DecodedOnly` = 2; one line CAB-T-02 (Warning) with {count} 2; no line CAB-T-01, because none passed; two skipped items; the root completed; summary CAB-T-20 with the first portion at 0 and the second at 2; state `CompletedWithIssues` | `B:zero-csum` |
| Levels of `CODECS.md` §8 | `Each_file_takes_the_level_of_the_blocks_that_hold_it` | Only block 2 without a checksum: `one.txt` and `four.txt`, which lie in blocks 1 and 3, are checked; `two.txt` and `three.txt`, which have bytes in block 2, are decoded only. With a valid folder reference and an in-range offset, a zero-length file is checked, also when its CAB folder cannot be read (`B:method-4` with a zero-length third entry). A file in a stored-zero block is decoded only even when the computed field is zero (plan §5.2.2). Repeat with two MSZIP frames: make the second frame copy 258 bytes at distance 32,768 into a new member, and clear only the first frame’s checksum. Both members are decoded only. Repeat the prefix assertion for LZX and, once qualified, Quantum. A zero-length member at the exact known end is checked; placing it one byte farther gives CAB-E-RANGE in Test and fails strict admission. Browsing can return its empty stream without data I/O | `B:stored-4-zero-2`, `M:EmptyFolder`, `B:method-4`, `B:csum-computes-zero` |
| Damage | `Damaged_files_are_named_and_their_root_fails` | One line CAB-T-03 (Error) for each failing file, with {name} and `Member` = the file's path and {detail} = the reading error's complete text; the issue's `Path` is the cabinet's path and its `ArchiveMemberPath` the file's path; a writable build adds CAB-T-11 with the fixed damage sentence, because the strict rules refuse a damaged cabinet. Stored (`B:bad-csum-2`): both files have bytes in the block, two failed items, state `Failed`. Stored with four files, MSZIP and LZX: the file that ends before the block is checked and every other file fails, `four.txt` included, state `CompletedWithIssues`. Bad range, index and marker: CAB-E-RANGE for `b.txt`. An impossible block size: CAB-E-BLOCK. The root is failed in every row | `B:bad-csum-2`, `B:stored-4-bad-2`, `B:mszip-bad-2`, `B:lzx-bad-2`, `B:range-past`, `B:folder-index`, `B:marker-no-flag`, `B:block-40000` |
| Run check | `A_CAB_folder_whose_run_cannot_fit_is_reported_file_by_file` | `Damaged` is 4,096 and `Checked` is 1 (`ok.txt`). The report holds 200 lines CAB-T-03 with CAB-E-RUN, for the first 200 files in file-entry order, and one line CAB-T-09 with {count} 3,896 | `B:run-shared` |
| Reserve | `Undecodable_data_in_a_cabinet_with_reserves_adds_the_hint_to_its_line` | The {detail} of CAB-T-03 ends with CAB-E-RESERVE | `B:reserve-garbage` |
| File table cut | `A_damaged_file_list_is_reported_and_the_listed_files_are_tested` | One line CAB-T-04 (Error) with the {detail} of CAB-N-07; the two listed files are checked; state `CompletedWithIssues` | `B:table-cut` |
| Not a cabinet | `A_file_that_does_not_open_as_a_cabinet_gives_its_reading_error` | 64 zero bytes, `B:isc` and a version-1.2 cabinet, each named `x.cab` and tested in one job together with `M:Mszip`. `Test` throws `InvalidDataException` for `x.cab`; the job records one archive error and no member for that source, has one Error issue whose path is `x.cab` and whose text is CAB-T-03 with {name} = `x.cab` and {detail} = the exception's text (CAB-E-NOTCAB with its detail, CAB-E-ISCAB or CAB-E-VERSION), and fails that root; `M:Mszip` is still tested, its files pass and its root is completed; state `CompletedWithIssues`. A job whose only source is such a file ends as `Failed`. `CabTester.Run` over `CabMemoryFiles` lets the `IOException` or `UnauthorizedAccessException` of an `OpenRead` that fails for the source pass unchanged; the executor reports it in the same way (`ProviderArchiveTestExecutorTests`, below) | built, `B:isc`, `M:Mszip` |
| Unsupported method | `Unsupported_compression_is_reported_as_not_checked` | One line CAB-T-05 (Warning) per file with the {method} form of CAB-D-09; `NotChecked`; skipped items; state `CompletedWithIssues`. `B:quantum-q` while the decoder is absent: CAB-T-05 for `q.bin`, `s.txt` checked | `B:method-4`, `B:lzx-w22`, `B:quantum-q` |
| Unsupported folder walk | `An_unsupported_CAB_folder_is_walked_for_damage_and_file_ranges` | D-R13 for a CAB folder FileCat does not decode: its records are walked without decoding. Three stored blocks under method 4 whose second block no longer matches its checksum: `one.txt` (block 1) gets CAB-T-05, the empty `zero.txt` at offset 10 is checked, `two.txt` (bytes in block 2) and `three.txt` (block 3) get CAB-T-03 with CAB-E-DATA for block 2 of CAB folder 1; counts (4, 1, 0, 2, 1). `B0` under method 4 has the extent 40,005: an empty file at 40,006 and a file from 40,000 of 10 bytes get CAB-T-03 with CAB-E-RANGE, `a.txt` and `b.txt` CAB-T-05. A method-4 record of 40,000 uncompressed bytes gives CAB-E-BLOCK for block 1 of CAB folder 1. Walking reports no progress. Each writable report ends with CAB-T-11 naming CAB-RO-09 | built, `B0` |
| Set member with a damaged table | `A_set_member_whose_file_table_is_damaged_reports_its_continuation_entries_as_damage` | The first cabinet of `SplitSet` with `cFiles` one above its entries, tested alone: (2, 1, 0, 1, 0), an archive error, CAB-T-03 for `joined` with CAB-E-SET, a CAB-T-04 line, and no set note (plan §5.2.8, CABR-Q3) | built (`SplitSet`) |
| Decoder state | `Many_small_CAB_folders_share_one_decoder_state` | 2,000 LZX CAB folders with a 2 MiB window, then 2,000 MSZIP CAB folders, each with one 40-byte file: Test counts (2000, 2000, 0, 0, 0), and Test and reading every file each allocate under 32 MiB on the reading thread (one decoder state for every CAB folder, `CODECS.md` §4.1) | built |
| Oversized blocks | `Oversized_blocks_are_noted` | One line CAB-T-06 (Info) with the count; the files are checked; state `Completed`. The one such block of `B:oversized-lzx` gives the singular form; a built cabinet that holds the CAB folders of both fixtures, with two such blocks, gives the plural | `B:oversized-lzx`, `B:oversized-mszip`, built |
| Unsafe and duplicate names | `Unsafe_and_duplicate_names_are_tested_for_content` | Every entry is counted and checked, the eight unsafe names and both `dup.txt` entries included | `B:unsafe-names`, `M:Names` |
| Signed | `A_signed_cabinet_is_tested_and_adds_CAB_T_13` | The files are checked; one line CAB-T-13 (Info); state `Completed` | `S:structural` |
| Set | `A_set_is_tested_through_its_first_reachable_cabinet` | The first cabinet's report has the ten files and one CAB-T-01; `CoveredBy` null | `M:SetLzx` |
| Later cabinet, covered | `A_later_cabinet_tested_with_its_first_cabinet_is_covered` | The report of a later cabinet has no file and `CoveredBy` = the first cabinet's path. A job with a successful direct test of the same unchanged set through its first cabinet, in either source order: line CAB-T-12 (Info) naming the first; the later cabinet's root is completed and adds no item; state `Completed` | `M:SetLzx` |
| Later cabinet, alone | `A_later_cabinet_tested_alone_warns_that_nothing_was_tested` | Line CAB-T-12w (Warning); one skipped item; the root failed; summary CAB-T-21; state `CompletedWithIssues` | `M:SetLzx` cabinet 3 |
| Incomplete set | `An_incomplete_set_gives_one_line_with_the_set_s_reason` | Tested through its first cabinet: exactly one line CAB-T-07 (Error) with {archive} = the tested cabinet's file name, {reason} = the one reason of the set's CAB-N-02 (`FORMAT.md` A.8) and {count} = the listed files that fail with CAB-E-SET (with one such file, the singular form). Those files get no line of their own: no CAB-T-03 names them, and the report counts them in `NotChecked`, not in `Damaged`, so the job skips them. The files that are complete in the cabinets found are checked and counted in CAB-T-01. The root fails for the incomplete set and the job is `CompletedWithIssues` when another member was checked or skipped. The member counts exclude unseen files, and CAB-T-22 reports one affected archive | `M:SetMszip` without its third cabinet |
| Complete set, broken CAB folder | `A_CAB_folder_broken_at_a_boundary_of_a_complete_set_fails_its_files` | One line CAB-T-03 (Error) with CAB-E-SET for each of the three files; they count in `Damaged`; no line CAB-T-07; the root is failed; state `Failed` | `B:set-other-entry` (the row for `cbFile`), `B:set-other-method` |
| Damage in data of no file | `Damage_in_blocks_that_hold_no_file_gets_one_line_for_its_CAB_folder` | The stored CAB folder of three blocks whose files cover the first 40,000 bytes, with one payload byte of block 3 inverted and its checksum kept: both files are checked; one line CAB-T-15 (Error) with {folder} 1 and {detail} = CAB-E-DATA for block 3; the root fails, `Damaged` is zero, `ArchiveError` is true, both known files stay checked, summary CAB-T-20 plus CAB-T-22, state `CompletedWithIssues`. The sound fixture gives no such line | `B:cache-short`, changed |
| No files | `A_cabinet_without_files_says_so` | Line CAB-T-08 (Info); summary CAB-T-21; state `Completed` | `B:empty36` |
| C-CAB-TEST-LINES | `More_than_200_lines_end_in_a_count` | Keep CAB-T-03 for the first 200 files in file-entry order and end with a single CAB-T-09 for 50 omitted details. On the signed variant CAB-T-13 is still present before CAB-T-09 | `B:damaged-250` |
| Folder details share the limit | `Unowned_folder_damage_is_bounded_and_still_fails_its_archive` | Build 250 distinct stored folders with one nonempty block each and no file entries. Invert one payload byte per folder after writing a matching nonzero checksum. Retain CAB-T-15 for logical folders 1–200 and one CAB-T-09 for 50. There are zero member outcomes, no CAB-T-08, one failed root, `ArchiveError` is true, the summary is CAB-T-22 for one archive and the job is `Failed` | built with `CabTestBuilder` |
| Mixed details at the cutoff | `Member_and_unowned_folder_details_use_one_budget` | Put 197 nonempty members in a bad-checksum stored block, two nonempty members in an unsupported-method folder, then four damaged unowned stored folders as above. Retain 197 CAB-T-03, two CAB-T-05 and only the first unowned folder's CAB-T-15. One final CAB-T-09 counts three. Assert 197 damaged and two not checked, zero invented members, one structurally affected archive and a failed root. Fixed lines follow §8.3 of `UI_TEXT.md` | built with `CabTestBuilder` |
| Order | `The_lines_come_in_the_order_of_UI_TEXT` | A cabinet that earns CAB-T-01, CAB-T-02, CAB-T-03, CAB-T-05, CAB-T-06 and CAB-T-13 has them in that order | built |
| CAB-T-11 (WP-W7) | `A_cabinet_FileCat_would_not_change_gets_the_note_for_changes` | With a `WriteProfiles` entry for `Cab`: line CAB-T-11 (Info) whose {text} is the CAB-RO text without a suffix (CAB-RO-04 for `R:ro04`, CAB-RO-17 for `R:ro17m`); for `InvalidHeader` and `InvalidArchive` the fixed sentence of `UI_TEXT.md` §8.3; none for a set member and none for a cabinet without a finding | `R:ro04`, `R:ro17m`, `R:ro05b`, `M:SetMszip`, `M:Mszip` |
| CAB-T-11 absent | `Without_a_write_profile_for_Cab_no_note_for_changes_is_given` | In the reading release `R:ro04` tests without a CAB-T-11 line | `R:ro04` |
| `CanTest` | `CanTest_follows_the_name_only_and_reads_no_file` | True for "x.cab" (also when no such file exists); false for a cabinet named "x.bin" and for a ZIP | — |
| Executor choice | `Cabinets_get_the_provider_executor_and_ZIPs_keep_theirs` | Named `Schemes.Archive` reaches the provider for an opened `x.bin`, including if subsequently replaced or removed. No dispatcher probe occurs. Legacy ZIP selects ZIP. Direct mixed requests are refused. Two homogeneous UI jobs use their own provider and independent outcomes, including if the first source fails. | built |
| Progress, cancellation | `Progress_reports_the_bytes_decoded_and_cancellation_ends_the_job_as_canceled` | `progress` rises to the cabinet's uncompressed size; after a cancellation between blocks no report line follows and the state is `Canceled` | `M:Lzx21` |

| Class | Method | Asserts |
|---|---|---|
| `ProviderArchiveTestExecutorTests` | `Each_report_becomes_totals_items_lines_and_a_root_outcome` | A fake tester returns four disjoint member counts per report. Assert their sum is `Files`, the matching item events, ordered issues, and a failed root for damaged/unread members or `ArchiveError`. Structural errors add no member. Exercise a complete empty cabinet, zero visible entries after a truncated table, and zero known unavailable files in an incomplete set. Only the complete empty cabinet gets CAB-T-08. |
| | `A_source_whose_test_throws_fails_its_root_and_the_next_source_is_tested` | For each of InvalidDataException, IOException and UnauthorizedAccessException on the middle source, the root fails, CAB-T-03 names the source, CAB-T-22 counts one archive, no fictitious member is counted and the last source still runs. Cancellation ends the job as Canceled. |
| | `Final_state_counts_an_archive_error_after_the_issue_retention_limit` | In-memory tester and ordinary Test job: 10,000 complete empty sources each yield one Info line, then a source-open failure yields one Error and zero member failures. `Issues` retains 10,000 Info records and `IssueTotals.Error` is 1. The last root fails, the summary is CAB-T-22 for one archive, and the job is `Failed`. Repeat with one earlier checked member: CAB-T-20 plus CAB-T-22 and `CompletedWithIssues`. Existing ZIP Test final states below the retention limit are unchanged. |
| | `The_summary_is_CAB_T_20_over_all_reports_or_CAB_T_21` | CAB-T-20 sums known member counters. An archive-only error gives CAB-T-22, or appends it when members were also tested. Zero member outcomes with no archive error give CAB-T-21, including a proven empty cabinet and later volumes alone. |
| | `A_covered_report_depends_on_the_job_s_sources` | Both orders of later/first volume with unchanged opened witnesses yield one direct test plus CAB-T-12. A missing first source, direct open or structural error, damaged/unsupported member causing a failed direct root, same-path replacement, case-alias to a different identity, or unavailable identity gives CAB-T-12w and a failed redirected root. A completed direct root with only decoded-only warnings can establish coverage. The warning makes no claim about bytes tested elsewhere. |
| | `The_executor_holds_no_ZIP_code_and_no_CAB_code` | `ProviderArchiveTestExecutor.cs` names neither `ZipArchive` nor a type of `FileCat.Core.Archives.Cab`; `ZipTestExecutor`'s tests pass unchanged |

| Class | Method | Asserts | Fixture |
|---|---|---|---|
| `CabTestUiTests` (App) | `Testing_selected_cabinets_submits_one_job_and_shows_its_result` | One `ArchiveTest` job; the finish notice carries the summary CAB-T-20 | `M:Mszip` |
| | `A_control_character_in_a_report_line_is_shown_as_an_escape` | A cabinet whose one damaged file has the byte 01 in its name: the job's issue list shows the line CAB-T-03 with the same complete escape in the Core-composed text, drawn issue and spoken description (`UI_TEXT.md` §1) | built from `B:unsafe-names` with a wrong checksum |
| | `A_mixed_selection_gives_one_job_for_ZIPs_and_one_for_cabinets` | Two jobs with disjoint sources | `M:Mszip` and a ZIP |
| | `Inside_a_cabinet_the_command_tests_that_cabinet` | The job's one source is the cabinet file, also for a cabinet opened by signature under the name "x.bin" | `M:Mszip` |
| | `Inside_a_nested_cabinet_the_notice_is_CAB_T_14` | The notice is CAB-T-14; no job is submitted | `M:Mszip` inside a ZIP |
| | `Only_a_cabinet_in_an_archive_or_a_host_listing_counts_as_nested` | `MainViewModel.IsNestedCabinet`: a cabinet member of an archive or of a host listing, and a stream named `x.cab` in a file's hidden data, is nested (CAB-T-14; CABS question 5); a cabinet on an SFTP, FTP, MTP, Recycle Bin or recovery panel is not (CAB-T-10), nor a non-cabinet, a directory, a file on disk, or any file without a tester (CABE EF-02) | locations, built |
| | `Test_sorts_a_selection_by_where_its_cabinets_are` | `MainViewModel.TestSelection`, which `TestArchives` runs: a cabinet on an SFTP panel leaves nothing to test and no nested cabinet (CAB-T-10); with a stream named `x.cab` in hidden data the empty result is nested (CAB-T-14); a cabinet with a file-system path is tested and a folder is not (CABS V-04) | locations, built |
| | `With_nothing_testable_selected_the_notice_is_CAB_T_10` | The notice is CAB-T-10, in place of the ZIP-only text | `a.txt` |

### 4.5 The Info view (`CabInspectorTests`, Core; `CabInfoViewUiTests`, App; WP-R6)

The report has the shape of every inspector's report (`UI_TEXT.md` §4): `Format` is CAB-D-01; then the sections
"Cabinet" (fields), "CAB folders" (lines) and "Signature". A field's name is the text before the first colon of its
row in `UI_TEXT.md`, its value the rest.

| Subject | Method | Asserts | Fixture |
|---|---|---|---|
| Shape | `The_report_has_the_format_line_and_the_three_sections_in_order` | `Format` CAB-D-01 with 1 and 3; the sections "Cabinet", "CAB folders", "Signature"; the fields CAB-D-02 (both sizes), CAB-D-03, CAB-D-05 without its unknown part, CAB-D-12; one line CAB-D-09 per CAB folder with the {method} forms "MSZIP" and "LZX" with its window, the block count and the offset. A cabinet of one file in one CAB folder uses the singular forms | `M:Lzx18`, `M:OnlyEmpty` |
| Set, flags, reserves | `Set_fields_flags_reserved_fields_and_reserves_have_their_fields` | CAB-D-04 with {n} = `iCabinet` + 1 and both neighbours, and with a missing neighbour left out; CAB-D-05 with its unknown part for flag 0x0008; CAB-D-06; CAB-D-07; CAB-D-08 with at most 64 bytes of a reserve of 100 bytes, and absent for a signature reference; the reserve part of CAB-D-09 when `cbCFFolder` > 0 | `B:set-middle-reserve`, `R:ro01a`, `R:ro02`, `R:ro03`, `M:Reserve`, `S:structural`, built |
| C-CAB-DETAILS-FOLDERS | `Sixty_four_CAB_folders_are_listed_and_the_rest_counted` | 64 lines CAB-D-09, then CAB-D-09a with 6; with exactly 64 CAB folders no CAB-D-09a | `B:folders-70`, built |
| Methods | `Every_method_has_its_form` | "stored"; "MSZIP"; "LZX" with each window; the Quantum form with level and memory; "unknown method" with its number; reserved `typeCompress` bits appended | `B1`, `B:quantum-q`, `B:method-4`, `R:ro08` |
| Names, attributes, trailing data, list damage | `Names_attributes_trailing_data_and_list_damage_have_their_fields` | CAB-D-11 with both counts; CAB-D-12 with the words of the attributes in use, with "none", and with reserved bits; CAB-D-13 with the size; CAB-D-14 with the count and the {detail} | `M:Names`, `M:Names1252`, `R:ro10`, `R:ro04`, `B:table-cut` |
| Data blocks | `Data_blocks_are_never_decoded` | The report of a cabinet with garbage in its blocks equals the report of the sound cabinet; for an unsigned cabinet the source serves no byte at or after the first block | `B:reserve-garbage`, `M:Mszip` |
| Damage | `A_header_that_cannot_be_read_gives_a_warning_and_no_sections` | Content that passes `LooksLikeCabinet` and whose header points outside the file: `Warnings` holds the CAB-E-NOTCAB text; no section | built |
| Damage, short reads | `Content_shorter_than_its_length_gives_the_catalog_detail` | Content whose reads end after 40 of its stated bytes (a damaged nested member, a file shortened while it is read): no section, and the one warning CAB-E-NOTCAB with "its header points outside the file" (CABR R-07) | `B0`, reads cut at 40 bytes |
| Selection | `It_applies_to_cabinet_content_under_any_name_and_to_nothing_else` | Chosen for "x.bin" with cabinet content; null for fewer than 26 bytes, for `ISc(` and for a ZIP; an APK keeps the APK inspector and a media file the media inspector | built |
| Robustness | `Damaged_cabinets_give_a_report_with_warnings` | No exception for 200 damaged copies (the damage function of `InspectorFuzzTests`) | `M:Mszip` |
| Signature section | `A_signed_cabinet_shows_what_the_file_says` | In this order: the field "Status"; "Kind" and "Size" with the area's length; the reader's fields; "Signed hash matches the file" with CAB-S-20; the child section "Certificates (1)"; the lines CAB-S-10 and CAB-S-23. No line CAB-S-24 | `S:structural` |
| Status without a Windows result | `The_status_without_a_Windows_result_follows_the_table` | The rows of `EMBEDDED_AND_SIGNATURES.md` §3.5 that need no verifier. On Linux and macOS (U): CAB-S-30 signed, CAB-S-34 unsigned. On Windows (W): a nested cabinet and a UNC path string: CAB-S-33 signed, CAB-S-34 unsigned; a local file with `Inspectors.TrustVerifier` null: CAB-S-35 signed, CAB-S-36 unsigned. On every platform a broken signature reference: CAB-S-32, with no "Kind", no "Size" and no reader's field | `S:structural`, `B0`, `R:ro20` |
| Digest | `A_changed_signed_cabinet_shows_that_its_content_changed` | CAB-S-21 | `S:structural` with one data bit flipped |
| Digest, C-SIG-DIGEST-MAX | `Cases_FileCat_does_not_compare_say_why` | CAB-S-22 with each of its four reasons: `iCabinet` 1 and a set flag; a reserve that is not exactly the signature layout; an MD5 digest; `cbCabinet` one byte above 128 MiB, for which no byte of the data is read. At exactly 128 MiB the digest is compared: CAB-S-20. SHA-1, SHA-384 and SHA-512 are compared | `S:in-set`, `S:extra-reserve`, `S:md5`, `S:huge`, `S:sha1`, `S:sha384`, `S:sha512` |
| Reader failure | `A_signature_that_cannot_be_read_adds_the_PE_inspector_s_warning` | The warning "The signature could not be read: " and the reader's message; "Kind" and "Size" are shown; no hash field | `S:not-pkcs7` |
| Two signatures | `Two_signatures_add_the_Signatures_field_and_the_nested_prefix` | The field "Signatures" with 2; the nested signer's fields with their prefix | `S:nested` |
| Area limit | `The_signature_area_is_read_up_to_4_MiB` | An area of 4 MiB is read and given to the reader; the SHA-256 of the area's bytes is the value WP-S1 passes to the verifier | built |

| Class | Method | Asserts | Fixture |
|---|---|---|---|
| `CabInfoViewUiTests` (App) | `F3_on_a_cabinet_file_opens_the_Info_view_by_itself` | For `x.cab` and for cabinet content named `x.bin` the viewer opens in Info mode, as for a program; for a text file it does not | `M:Mszip` |
| | `The_Info_view_of_a_nested_cabinet_has_the_signature_section` | F3 on a signed cabinet inside a ZIP shows the section with a status of the table above | `S:structural` inside a ZIP |
| | `The_member_details_are_read_out_with_the_row` (it needs the reader of WP-R3 and nothing of WP-R6; it is listed here because the class is) | The spoken description of a file row of a cabinet contains CAB-D-10 | `M:Mszip` |

The states after a Windows check, the reasons of CAB-S-31 and CAB-S-37, and the line CAB-S-24 are WP-S1's
(`CabInspectorTrustTests`, §2.14).

## 5. Write tests

Fixture names are those of §3; the planner sources named `P:…` are defined in §5.3. A test that names a text ID
compares the complete string with `UI_TEXT.md` (§1.1). The rows that needed the Quantum decoder were removed with
OQ-1 (1 December 2026).

Each write package adds the constants it declares to `CabConstantsTests.Constants_have_the_planned_values`; the table
of §2.3 says which package adds which row and names each constant's member (plan §6). The behavior test of each
constant is the one that plan §6 names; those of this section are in §5.1 (C-CAB-MIN-OUTPUT), §5.2
(C-CAB-FOLDERS-WRITE, the four block limits, C-CAB-READ-BUFFER, C-CAB-PASSES-ASSESS), §5.3 and §5.5 (C-CAB-MAX,
C-CAB-FOLDER-MAX, C-CAB-FILES, C-CAB-STAGE-MIN, C-CAB-BOUND-LZX, the two processor constants) and §5.6
(C-CAB-CPU-NOTICE).

The rows of plan §3.3 and where they are tested (the engine's side of each operation is
`CabRewriteEngineTests.Each_operation_of_plan_3_3_gives_the_planned_cabinet`, §2.25):

| Row of plan §3.3 | Tests |
|---|---|
| Pack to a new cabinet | §5.3 rule 4 (`Pack_takes_typeCompress_from_the_profile`); `CabNativeJobTests`, `CabCreationDialogTests` (§5.6) |
| F5 or F6 into the cabinet, new names | §5.3 rules 4 and 7; `CabNativeJobTests` (the add and move rows) |
| F5 or F6 that replaces an existing file | §5.3 rule 3 and the attribute table |
| F8 delete | §5.3 rules 1, 3, 7 and 8 |
| F2 rename of a file or directory | §5.3 rule 6 and the rename table |
| F4 commit; Save copy | `CabEditSessionTests`, `CabSignedChangeUiTests` (§5.6) |
| F7 | CAB-OP-08 (§5.5) |
| Unsigned, no reserve fields, any mix of methods | `B1` throughout §5.3 |
| Header reserve only | `P:reserve-header` in §5.3 (rules 8 and 9) and in §5.5 |
| Signed with the reserve sizes (20, 0, 0) | `CabSignedChangeTests` (§5.6); §5.3 rule 9 |
| Signed with any other reserve sizes; a broken signature reference | CAB-RO-14 and CAB-RO-20 (§5.4) |
| `cbCFFolder` > 0 or `cbCFData` > 0 | CAB-OP-06 (§5.5) |
| Quantum CAB folder | CAB-RO-18: the cabinet is read-only (§5.4) |
| Set member; any strict-catalog refusal | §5.4 |
| Blocks without a checksum | §5.2; CAB-RV-04 (§5.6) |
| Duplicate names, names without a UTF-8 flag, names in UTF-8 | §5.3 (`Namespace_rules_are_the_existing_ones`, rule 6) |
| No files (the 36-byte cabinet) | §5.3 rules 4 and 7 on `B:empty36` |
| Signed only through a Windows catalog | `CabSignedChangeTests.An_unsigned_cabinet_is_not_asked` (§5.6) |

### 5.1 Profile (`ArchiveCabProfileTests`, Core, WP-W1)

The CAB profiles are the 19 valid combinations of plan §5.5.1, in this order; the number is their export index:

| Index | Profile | 13 values |
|---|---|---|
| 60 | `ForCab(Stored)` | `[10, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]` |
| 61, 62, 63 | `ForCab(Mszip, 0, 1)`, `(Mszip, 0, 2)`, `(Mszip, 0, 3)` | `[10, 2, level, 0, 1, 0, …]` |
| 64 to 77 | `ForCab(Lzx, e, 2)` then `ForCab(Lzx, e, 3)` for e = 15, 16, … 21 (index 64 + 2 × (e − 15) + (level − 2)) | `[10, 2, level, 1 << e, 3, 0, …]` |
| 78 | `ForCab(Preserve, 0, 3)` | `[10, 2, 3, 0, 255, 0, …]` |

| Method | Asserts |
|---|---|
| `The_four_vectors_of_the_plan_are_the_encoding` | `ForCab(Lzx, 21, 2)` = `[10, 2, 2, 2097152, 3, 0, 0, 0, 0, 0, 0, 0, 0]`; `ForCab(Mszip, 0, 2)` = `[10, 2, 2, 0, 1, 0, …]`; `ForCab(Stored)` = `[10, 2, 0, 0, 0, …]`; `ForCab(Preserve, 0, 3)` = `[10, 2, 3, 0, 255, 0, …]`; each is 52 bytes of little-endian `int32` and decodes to an equal profile; the journal's JSON form has the 13 existing field names with these values |
| `Every_cab_profile_round_trips_all_public_contracts` | Theory over the 19 indexes, with the nonce, manifest and creation helpers of `ArchiveWriteProfileV2Tests`: encoded length 52; `Decode`; `FromJson(ToJson)`; `JsonSerializer`; assessment request of 94 bytes; catalog and `VerifyComplete`; manifest sidecar; origin evidence of 88 bytes; `ArchiveTransactionFacts` JSON; the profile at offset 28 of creation metadata; export into the folder named by the index |
| `Only_the_combinations_of_the_validation_table_are_profiles` | Refused with `InvalidRequest`: Stored with level 1 or a dictionary; MSZIP with level 0 or 4 or a dictionary; LZX with level 1 or 4, exponent 14 or 22, or dictionary 98,304; Preserve with level 0 or 2 or a dictionary; `new ArchiveCabOptions((ArchiveCabMethod)2)` and `(…)4`; CAB with 7z or RAR5 options or with encryption; version 2 without `cab`; version 1 with and without `cab`; any other format with `cab` |
| `Reserved_slots_must_be_zero_when_decoding` | Each of slots 5 to 12 set to 1; slot 4 set to 2; slot 3 set to 1 for MSZIP: refused |
| `ForCab_maps_the_exponent_to_bytes_and_0_to_0` | 15 → 32,768 … 21 → 2,097,152; `ForCab(Stored)` and `ForCab(Mszip, 0, 2)` have `DictionaryBytes` 0; every result has version 2. LZX exponents 47, 53 and −17 and a nonzero exponent for each other method are refused before any shift |
| `A_changed_option_changes_digests_and_is_not_accepted_by_readers_of_the_other` | For three pairs that differ in method, window and level: unequal profiles, unequal request bytes, and the sidecar reader of one refuses the other's file with `NeedsReview`. `ForCab(Mszip, 0, 3)` and `ForCab(Preserve, 0, 3)`, which differ in `Cab` alone, are unequal records |
| `The_reflection_JSON_of_a_profile_keeps_the_persisted_names` | The profile serialized as the edit-session record serializes its `ArchiveProfile` holds `"Format":"Cab"` and `"Cab":{"Method":"Lzx"}` for `ForCab(Lzx, 21, 2)`; the four methods give `"Stored"`, `"Mszip"`, `"Lzx"`, `"Preserve"`; each text reads back to an equal profile (plan §5.10). Profiles of the other ten formats preserve their old serialized JSON with no `Cab` property, and records written before this change remain readable |
| `The_smallest_output_of_a_cabinet_transform_is_36_bytes` | `ArchiveTransformWire.MinimumOutputLength(ArchiveWriteFormat.Cab)` is 36 (C-CAB-MIN-OUTPUT); the ten existing values are unchanged |

`verify_profile_contracts.py` changes with them: it requires 79 folders, checks the indexes 60 to 78 against the
table above, and prints 79 (§9).

The field-by-field copy of a saved edit profile (plan §2.4 row P15) is changed by WP-W1 and has no caller with a CAB
profile before WP-W7. `CabProfileCopyTests` (§2.15) asserts the copy itself. Its path through
`PrepareNativeArchiveCommandAsync` is asserted by
`CabMemberCommandUiTests.F5_F6_F2_F8_inside_a_cabinet_reach_the_backend_with_the_Preserve_profile` (§5.6): the
submitted plan's profile equals `ForCab(Preserve, level: 3)`, which a copy that drops `Cab` cannot produce, because
the profile constructor refuses it.

### 5.2 Strict catalog (`StrictCabCatalogTests`, Core, WP-W3)

The class calls `StrictCabCatalog.Read(source, revision, ct)` and `StrictCabCatalog.Manifest` in the test process.
`Read` never hashes the file: the test passes the SHA-256 of the fixture as `revision`, as the assessment worker
passes its physical digest (plan §5.7.1 step 1). Each refusal row of plan §4.5 has its fixture in the table of §5.4;
`CabRefusalWordingTests` (catalog half) asserts the wire reason of every one of them, and the methods below assert
the steps of plan §5.7.1. A stored zero always denotes an unsupplied checksum (`CabBlockCheck.NotSupplied`).
The fresh encoded-field check compares the stored and computed values independently (plan §5.6).

| Method | Asserts | Fixture |
|---|---|---|
| `Every_makecab_single_cabinet_is_admitted_with_its_members_features_and_witnesses` | Members in file-entry order: raw path, `File`, occurrence (0 and 1 for the two entries `dup.txt`), `cbFile`, the pinned SHA-256, the metadata record of plan §5.6; the features of plan §5.6; one witness per CAB folder, each with the count 0 and with the `RunBytes` of its records; `Revision` is the `revision` argument, returned unchanged also when it is not the file's hash, and `Length` is the stream's length | Every single `M:` cabinet |
| `Every_cabinet_of_a_set_is_refused` | `UnsupportedFeature`, from each cabinet of the three sets, alone and with its neighbours beside it | `M:SetStored`, `M:SetMszip`, `M:SetLzx` |
| `An_admitted_cabinet_accounts_for_every_byte_of_its_file` | Header, tables and records end at `cbCabinet`; the file ends there or after the exact signature area; each CAB folder's decoded length equals the sum of its blocks' `cbUncomp` | All admitted fixtures |
| `A_signed_cabinet_is_admitted_with_the_signature_bit` | Features byte 1 is 1; `ArchiveCabFeatures.CarriesSignature` is true; for `B0` both are 0 and false | `S:structural`, `B0` |
| `The_strict_catalog_admits_only_a_cabinet_that_is_the_whole_file` | The catalog's part of D-E02. `Read` takes the stream alone, without an offset or a length, and parses it from its first byte to its end. `B0` behind 512 bytes that begin with `4D 5A` (a cabinet inside another file): `InvalidArchive`. `B0` followed by other bytes: `UnsupportedFeature` (`TrailingData`). `S:structural`, which ends at the end of its signature area: admitted. `S:structural` followed by 8 more bytes: `UnsupportedFeature`. `B0` alone: admitted | built from `B0`, `R:ro04`, `S:structural`, `B0` |
| `Blocks_without_checksums_unflagged_high_bytes_and_invalid_dates_are_admitted_and_kept` | The metadata holds the exact name bytes, `date` and `time`; the witness counts are 2 for `B:zero-csum` and 1 for `B:zero-csum-2` | `B:zero-csum`, `B:zero-csum-2`, `M:Names1252`, built with `date` 0 and `time` 0xFFFF |
| `The_witness_is_the_hash_the_run_length_and_the_count_of_blocks_without_a_checksum` | `Sha256` equals the test's own hash of `FCCABW1`, `typeCompress`, `cCFData`, the CAB folder reserve and every record with its data block reserve; `RunBytes` equals the test's own sum of the records' bytes (headers, data block reserves and payloads) and is 0 for the CAB folder without data of `M:EmptyFolder`; for every admitted fixture the header and table bytes plus the sum of `RunBytes` equal `cbCabinet`; `BlocksWithoutChecksum` equals the test's own count | `M:Reserve`, `M:EmptyFolder`, `B1`, `B:zero-csum` |
| `A_stored_zero_counts_as_unsupplied_even_when_it_is_the_correct_field` | The one block of the fixture stores the `csum` 0 that it computes to (`CabBlockCheck.NotSupplied`): strict admission succeeds, and the witness counts are (1,0) | `B:csum-computes-zero` |
| `The_catalog_reports_the_requested_profile` | `Manifest` carries `ForCab(Preserve, level: 3)` when that is requested and `ForCab(Lzx, 21, 2)` when that is, for the same cabinet with its three methods in the features | `M:Lzx21` |
| `The_levels_are_decided_in_the_order_H_B_D` | A cabinet with a reserved attribute bit (level H, `UnsupportedFeature`) and a stored block with `cbUncomp` 0 (level B, `InvalidArchive`) is refused with `UnsupportedFeature`. A cabinet with an LZX block of `cbData` 38,913 (level B, `UnsupportedFeature`) and a checksum mismatch in an earlier block (level D, `InvalidArchive`) is refused with `UnsupportedFeature` | built from `B0`; built from `R:ro15a` |
| `The_limits_of_a_cabinet_FileCat_changes_are_the_constants` | 1,024 CAB folders are admitted and 1,025 refused (C-CAB-FOLDERS-WRITE). A stored block of 32,768 bytes is admitted and one of 32,769 is `InvalidArchive` (C-CAB-BLOCK-STORED). An MSZIP block with `cbData` 32,780 (`CK` and two stored deflate blocks, EX5-1) is admitted and one with 32,781 refused (C-CAB-BLOCK-MSZIP). An LZX block of 38,912 payload bytes that its decoder uses completely (long complete codes, EX5-3) is admitted and one of 38,913 refused (C-CAB-BLOCK-LZX). For a Quantum block followed by zero bytes to 43,008 bytes `ClassifyBlocks` has no finding, and for 43,009 bytes it names `OversizedBlock` (C-CAB-BLOCK-QTM); this part calls the classifier, because the catalog refuses both cabinets with the same wire reason | `P:folders-1024`, `R:ro07`, `R:ro15b`, `R:ro15a`, built with `LzxTestStream`, `R:ro15q` |
| `A_parser_failure_and_file_table_damage_are_InvalidArchive_and_other_exceptions_pass_unchanged` | `R:ro05a`, `R:ro05n` and `R:ro05d`: `InvalidArchive`. A stream that throws `IOException` on its third read: that `IOException` leaves `Read`. A cancelled token: `OperationCanceledException` | `R:ro05a`, `R:ro05n`, `R:ro05d`, `B1` |
| `Logical_size_is_charged_before_anything_is_decoded` | 33 MSZIP CAB folders, each with 65,535 records of one payload byte and `cbUncomp` 32,768 and with one file of 0x7FFF8000 bytes (the uncompressed sizes sum to more than `ArchiveWritePolicy.MaxLogicalBytes`): `BudgetExceeded` within 10 seconds; the source served fewer bytes than one and a half times its length, so the decoding pass was not started | built in memory |
| `Unused_payload_bytes_are_refused_for_every_method_and_the_padding_byte_is_not` | `R:ro17a` and `R:ro17n`: `UnsupportedFeature`; vector 2 of `CODECS.md` §4.6 alone (`cbData` 20) is admitted. `R:ro17m`: `UnsupportedFeature`, while `CabReader` reads its 50,000 bytes. One LZX CAB folder (window 15) whose block is vector 1 of `CODECS.md` §4.6: admitted with its 66 bytes (the last is the padding byte); with `cbData` 65: admitted; with one zero byte appended (`cbData` 67): `UnsupportedFeature`. `B:lzx-odd-at-frame-end`, whose second payload begins with the padding byte: admitted; its variant `-early`, whose padding byte ends the first payload: `UnsupportedFeature`, because that block is not the CAB folder's last | `R:ro17a`, `R:ro17n`, `R:ro17m`, `B:lzx-odd-at-frame-end`, built with `LzxTestStream` |
| `The_expansion_rule_is_BudgetExceeded_in_the_strict_catalog` | `B:bomb-lzx`: `BudgetExceeded`; its control of exactly 64 MiB is admitted | `B:bomb-lzx` |
| `Cancellation_is_seen_between_blocks` | A token cancelled after the first decoded block: `OperationCanceledException` before the third block is decoded | `M:Lzx21` |
| `Read_takes_at_most_two_passes_through_reads_of_65524_bytes_and_an_assessment_at_most_three` | Over a counting stream: `StrictCabCatalog.Read` is served at most twice the stream's length (one pass for the tables and the block headers, one for the decoding); while it runs, no read of the stream asks for more than 65,524 bytes (C-CAB-READ-BUFFER, the value of `ArchiveIoAuthority.MaximumReadBytes`), and the stream is read at most 2 × (length / 65,524) + 16 times. `ArchiveAssessmentWorker.PhysicalDigest` followed by `StrictCabCatalog.Read` on the same stream, which is what an assessment does, is served at most three times its length, under the four passes that C-CAB-PASSES-ASSESS budgets (the constant's member and value are asserted by `CabConstantsTests`, §2.3, and the budget itself by `CabBudgetTests`, §2.15) | `M:Stored`, `M:Lzx21` |

### 5.3 Planner rules (`ArchiveCabTransformPlanTests`, Core, WP-W5)

`CabPlanFixtures` (test-only, Core) supplies the sources:

- `Assess(bytes)` runs `StrictCabCatalog.Read`, with the SHA-256 of the bytes as its revision, and
  `StrictCabCatalog.Manifest` with `ForCab(Preserve, level: 3)` in the test process and returns the
  `ArchiveAssessment` that plan §5.7.3 step 2 builds, with its witnesses.
- `Forged(…)` builds an assessment without a cabinet, for sources too large to build: the caller declares the header
  fields, the source length, each CAB folder's `typeCompress`, block count, uncompressed size, run length in bytes
  and count of blocks without a checksum, and each file's name bytes, size, attributes, date, time and SHA-256. It
  uses `ArchiveCabMetadata.Encode`, `ArchiveCabFeatures.Encode` and one `ArchiveCabFolderWitness` per CAB folder
  whose hash is the SHA-256 of the CAB folder's index and whose `RunBytes` is the declared run length.
- The fixtures of §3 (`B0`, `B1`, `B:empties`, `B:data-and-empty`, `B:zero-csum-2`, `B:empty36`, `B:files-65535`,
  `S:structural` and the `M:` cabinets), each passed through `Assess`.
- The planner sources below, each written by `CabTestBuilder` and passed through `Assess`. WP-W5 adds them to
  `CabFixtures`; `P:folders-1024` comes with WP-W3, whose tests of §5.2 use it first.

| Source | Content |
|---|---|
| `P:names` | One stored CAB folder with eight files of 5 bytes, stored names (flag): `63 61 66 E9 5C 61 2E 74 78 74` (clear; `café/a.txt`), `63 61 66 E9 5C 9E 2E 74 78 74` (clear; `café/ž.txt`), `74 68 C3 A9 5C 61 2E 74 78 74` (set; `thé/a.txt`), `C3 A9 2E 74 78 74` (set; `é.txt`), `61 2E 74 78 74` (clear; `a.txt`), `64 69 72 2F 61 2E 74 78 74` (clear; `dir/a.txt`, stored with `/`), `70 6C 61 69 6E 2E 74 78 74` (clear; `plain.txt`), `74 E9 2E 74 78 74` (clear; `té.txt`) |
| `P:attributes` | One stored CAB folder with five files of 5 bytes: `old-ro.txt` (`attribs` 0x01), `old-all.txt` (0xE7), `old-exec.txt` (0x40), `old-c6.txt` (0xC6), `old-none.txt` (0x00, `date` 0, `time` 0xFFFF) |
| `P:reserve-header` | `B0` with the reserve sizes (40, 0, 0) and 40 reserve bytes of `Random` |
| `P:set-fields` | `B0` with `setID` 0x1234 and `iCabinet` 7 and no set flag |
| `P:folders-1024` | 1,024 stored CAB folders: CAB folder 0 with two files of one byte, every other with one file of one byte |
| `P:last-empty` | CAB folder 0, LZX window 18, written with `LzxRaw`: one file of 100 bytes. CAB folder 1 without data: one empty file |

Inputs are declared (`ArchiveTransformInput` with a length and a hash); no data is read while planning. Each test
asserts on `Folders`, `Header`, `FolderEntries`, `Entries`, `Expected`, `RequiredWitnesses`, `EncodedFolders` and
`Facts` as its row says.

| Rule of plan §4.6, or other source | Method | Asserts | Source |
|---|---|---|---|
| 1 | `CAB_folders_are_unchanged_emptied_or_touched_by_what_happens_to_their_data` | `B1`: no edit and no addition gives a valid plan with three raw CAB folders; delete `m/two.txt`: CAB folder 0 touched; replace `m/two.txt` by empty content: 0 touched, because other data remains in it; delete both `l/` files: 1 emptied; rename `s/one.txt`: all unchanged. `B:empties`: delete `e/zero1.txt`, or replace it by empty content: all unchanged; replace `e/zero1.txt` by one byte: 3 touched; delete `e/data.txt`, or replace it by empty content: 3 emptied; delete `e/data.txt` and replace `e/zero1.txt` by one byte: 3 touched. `M:OnlyEmpty` with `empty.txt` deleted: its CAB folder, which then has no file, is unchanged. The class shows as `Raw`, as an encoded entry, or as absence in `Folders`, and in `Facts.RawFolders`, `ReencodedFolders`, `RemovedFolders` | `B1`, `B:empties`, `M:OnlyEmpty` |
| 2 | `Reserves_in_CAB_folders_or_blocks_allow_only_what_keeps_every_CAB_folder` | The row CAB-OP-06 of §5.5, and its place before every limit in the order table there | `M:Reserve`, `P:reserve-header` |
| 3 | `Unchanged_CAB_folders_are_raw_touched_ones_encoded_with_their_typeCompress_and_emptied_ones_dropped` | Delete `m/two.txt` and both `l/` files: `Folders` is [encoded, `TypeCompress` 0x0001, `SourceFolder` 0, `UncompressedBytes` 70,000, files `m/one.txt`, `m/three.txt`; raw, 0x0000, `SourceFolder` 2]; `EncodedFolders` is [0]; `RequiredWitnesses` is [(1, the witness of source CAB folder 2)] | `B1` |
| 3 | `A_replacement_takes_the_replaced_file_s_position` | Replace `m/two.txt` by 1,000 bytes: CAB folder 0 is encoded with the order one, two, three and the offsets 0, 50,000 and 51,000; the entry of `m/two.txt` has `InputId` set and `SourceMember` −1, the two others the reverse | `B1` |
| 3 | `An_unchanged_CAB_folder_without_data_stays_raw_with_its_files` | After a rename of `text.txt`: three raw CAB folders; `only-empty/e1.txt` and `only-empty/e2.txt` stay entries of CAB folder 1 at offset 0; `FolderEntries[1].PlannedBlocks` is 0; `RequiredWitnesses` names all three | `M:EmptyFolder` |
| 4 | `New_files_sorted_by_encoded_name_bytes_form_one_CAB_folder_after_the_others` | `zeta.txt`, `Alpha.txt`, `é.txt`, `a/b.txt`, `a.txt` and the empty `m.txt` are the files of one encoded CAB folder with the index 3 and `SourceFolder` −1, in the order `Alpha.txt`, `a.txt`, `a/b.txt`, `m.txt`, `zeta.txt`, `é.txt`; `m.txt` stands at the running offset. No plan holds a second new CAB folder: new files whose sum passes 0x7FFF8000 bytes are refused with CAB-OP-04 (§5.5) | `B1` |
| 4 | `The_new_CAB_folder_takes_the_method_of_the_last_source_CAB_folder_with_blocks_that_FileCat_writes` | `B1`: 0x0000, also when the same request deletes every file of CAB folder 2; `B:empties`: 0x0001, also when the same request deletes `e/data.txt`, so that the deciding CAB folder is dropped; `M:Lzx16`: 0x1003; `M:EmptyFolder`: 0x0001; `P:last-empty`: 0x1203; `M:OnlyEmpty` and `B:empty36`: 0x1503. | as named |
| 4 | `Pack_takes_typeCompress_from_the_profile` | 0x0000 for `Stored`; 0x0001 for `Mszip` at levels 1 to 3; 0x0F03 to 0x1503 for `Lzx` with the exponents 15 to 21; the one CAB folder holds every file in sorted order | no source |
| 5 | `Output_CAB_folders_are_numbered_from_0_in_rule_order` | The indexes in `Folders`, the `IFolder` of `Entries` and the records per CAB folder in the expected features follow the surviving source CAB folders in source order, then the new one | `B1` |
| 6 | `Entries_follow_their_CAB_folders_with_running_offsets_and_unchanged_files_keep_every_field` | `Entries` are grouped by ascending `IFolder`; each `UoffFolderStart` is the sum of the sizes before it in its CAB folder; the metadata of every file that is neither renamed nor replaced is byte-identical to the source's, the invalid date and time of `old-none.txt` included | `M:Names1252`, `P:attributes` |
| 6; `FORMAT.md` A.6 | `A_renamed_file_gets_the_name_of_TryRename_and_keeps_everything_else` | The rename table below: name bytes, name flag and `Facts.ReencodedNames`; attributes other than 0x80, date and time are those of the source; every CAB folder is raw | `P:names` |
| 7 | `Zero_length_files_without_a_CAB_folder_are_attached_to_the_last_output_CAB_folder` | The seven rows of the attachment table below | `B:empties`, `B1`, `M:OnlyEmpty` |
| 7 | `With_no_CAB_folder_left_one_CAB_folder_without_data_is_created` | Delete `d.txt` of `B:data-and-empty`: one CAB folder with `TypeCompress` 0, `PlannedBlocks` 0 and `SourceFolder` −1 holds `z.txt` at offset 0. Delete the eight data files of `B:empties`: the same shape holds `e/zero1.txt` and `e/zero2.txt` in that order. A creation from empty files only with `ForCab(Lzx, 21, 2)`: the same shape with `TypeCompress` 0 and the files in sorted order. `B:empty36` with one empty file added: the same | `B:data-and-empty`, `B:empties`, no source, `B:empty36` |
| 8 | `With_no_file_left_the_raw_CAB_folders_stay_and_without_them_the_header_alone` | Delete every file of `B1`: no CAB folder, no file entry, `OutputBound` 1,024. The same on `P:reserve-header`: `Header` keeps the flag 0x0004, the sizes (40, 0, 0) and the independently computed digest of the 40 bytes. Compare the emitted bytes in WP-W6. Delete `empty.txt` of `M:OnlyEmpty`: one raw CAB folder and no file entry | `B1`, `P:reserve-header`, `M:OnlyEmpty` |
| 9 | `The_header_keeps_set_fields_and_reserves_and_a_signed_source_loses_signature_and_reserve` | `P:set-fields`: `SetId` 0x1234, `ICabinet` 7. `P:reserve-header`: the planner keeps flag, sizes and the declared reserve digest. Check physical reserve bytes on the writer path. A source whose flag 0x0004 is set with three zero sizes keeps the flag and the sizes. `S:structural`: `Flags` 0, empty reserve digest, clear signature bit, `RemovesSignature` true. `B1` and a creation: `RemovesSignature` false | as named, built |
| 9; `FORMAT.md` A.2 | `A_created_cabinet_has_flags_0_iCabinet_0_and_the_setID_of_its_content` | `Header.Flags` 0, `ICabinet` 0, and `SetId` equal to the test's own function of `Expected.ContentDigest`: the SHA-256 over its 32 raw bytes, bytes 0 and 1 read little-endian. The same function gives 0x6866 for 32 zero bytes | no source |
| 10 | `Refusals_are_reported_in_the_order_07_06_01_02_03_11_05_04_10` and the methods of the seven limits | The order table, the limits table and the rows CAB-OP-01 to CAB-OP-05, CAB-OP-10a, CAB-OP-10b and CAB-OP-11 of §5.5 | as named there |
| Plan §5.5.2 step 1 | `The_profile_rules_hold` | `InvalidRequest` for: creation with `Preserve`; a source with any other method; a source assessed with another profile; `FolderWitnesses` null or of another count than the features' CAB folder count; a profile of another format | no source, `B1` |
| Plan §5.5.2 step 2 | `Namespace_rules_are_the_existing_ones` | Refused: a stale revision, an unknown occurrence, an unused input, a new name that `ValidateName` refuses. Duplicates are addressed by occurrence. A rename onto an existing name, a file under a file and two names that differ only in case end as the same requests end in `ArchiveZipTransformPlan` | `M:Names` |
| Plan §5.5.2 step 6 | `The_expected_manifest_and_witness_list_are_complete_before_any_work` | `cCFData` of an encoded CAB folder in the expected features is `ceil(size / 32768)`; `RequiredWitnesses` names exactly the raw CAB folders by output index with the source's witness hashes; `EncodedFolders` names exactly the others; the member order and the features' file counts place every member in its CAB folder | `B1` |
| `FORMAT.md` A.6; plan §5.5.2 step 5 | `Metadata_of_new_and_replaced_files_follows_the_attribute_and_time_table` | The attribute table and the time table below; a replaced file keeps its name bytes and its place among its CAB folder's entries. `Facts.AdjustedTimes` is the number of added and replaced files whose row of the time table says "counted": 2 for a request that adds one file for each row; a renamed or unchanged file with an invalid date is never counted | no source, `P:attributes` |
| D-W09; plan §5.5.2 step 3 | `Directories_with_files_are_implicit_and_empty_ones_are_omitted` | A creation from a directory `full` with `full/a.txt`, an empty directory `e1`, and a directory `e2` that holds only the empty directory `e2/inner`: no member is a directory; the plan is created with every directory addition present, so the existing rule that every capture is used holds; `OmittedDirectoryIds` holds exactly the capture IDs of `e1`, `e2` and `e2/inner`; `Facts.OmittedDirectories` is 3 and `Facts.OmittedDirectorySamples` is `e1`, `e2`, `e2/inner`. On `B1`: a directory addition `s` without any file addition is not omitted, because the output holds `s/one.txt`; the same addition in a request that deletes both files of `s/` is omitted; a directory addition `n` with the file addition `n/x.txt` is not omitted. 130 empty directories give `OmittedDirectories` 130 and the first 128 names in ordinal order as samples | no source, `B1` |
| Plan §5.5.2 step 7 | `OutputBound_follows_its_formula` | A creation of one input named `a` with 100,000 bytes: 131,166 for stored, 131,194 for MSZIP, 147,550 for LZX (62 bytes of header and tables, four blocks of 8 + 32,768, 8 + 32,775 and 8 + 36,864). The `DataBytesBound` of a raw CAB folder is its witness's `RunBytes`: a rename in `B1` to a name of the same length has the bound of `B1`'s own length, and a `Forged` source whose one witness declares 12,345 run bytes, renamed, has the bound of its header and tables plus 12,345. A source with reserve fields adds `4 + cbCFHeader` and `cbCFFolder` per CAB folder. A result under 1,024 gives 1,024 (C-CAB-STAGE-MIN) | no source, `B1`, `Forged`, `P:reserve-header` |
| Plan §7.2 | `ExtraCpu_counts_only_LZX_encoding` | A creation of 3 MiB with `ForCab(Lzx, 21, 3)`: 12 seconds; with `ForCab(Lzx, 15, 2)`: 3 seconds; stored and MSZIP creations: zero. A change that re-encodes an LZX CAB folder of 3 MiB, or that adds 3 MiB to `M:Lzx16`: 12 seconds (C-LZX-CPU-BEST). A change that re-encodes an MSZIP CAB folder, and a rename: zero. `Facts.ExtraCpu` equals the plan's `ExtraCpu`, and `Facts.LzxEncodedBytes` is 3 MiB in each of the LZX cases and 0 in the others | no source, `Forged`, `M:Lzx16` |
| Plan §7.2 | `A_job_that_encodes_no_LZX_data_is_never_refused_for_processor_time` | A `Forged` stored source of 2,097,664,068 bytes whose one CAB folder holds `big.bin` (2,097,152,000 bytes, 64,000 blocks, 2,097,664,000 run bytes), with `big.bin` replaced by an input of the same size: the sum `30 + 2 × MiB(original + inputs) + 0.005 × members` is above 8,000 seconds, `ExtraCpu` is zero, and the plan is returned | `Forged` |
| Plan §5.5.2 step 8 | `Facts_count_what_the_review_states` | `B1` with `m/two.txt` deleted, both `l/` files deleted, `s/one.txt` renamed and `n.bin` (1,000 bytes) added: `RawFolders` 1, `ReencodedFolders` 1, `ReencodedBytes` 70,000, `RemovedFolders` 1, `NewFolderBytes` 1,000, `NewFolderType` 0x0000, `LzxEncodedBytes` 0, `ExtraCpu` zero, `Blocks` 8, `BlocksWithoutChecksum` 0, `ReencodesBlocksWithoutChecksum` false, `OmittedDirectories` 0, `AdjustedTimes` 0, `ReencodedNames` 0, `RemovesSignature` false. `VanishedDirectories` is 0 and `VanishedDirectorySamples` is empty although the directory `l` is gone: the planner leaves both to the review (§5.6). `B:zero-csum-2` with `b.txt` deleted: `ReencodesBlocksWithoutChecksum` true, `BlocksWithoutChecksum` 1, `Blocks` 2; with a rename alone: false. Without an addition `NewFolderBytes` is −1 | `B1`, `B:zero-csum-2` |
| Plan §5.8.1 | `VanishedDirectories_reports_the_source_directories_without_a_file_that_the_request_did_not_name` | The static function, with source names `a/b/x.txt`, `a/y.txt`, `c/z.txt`, `d/e/f/g.txt`. Output without `a/b/x.txt`, no named folder: 1, `a/b`. Output without `d/e/f/g.txt`: 3, `d`, `d/e`, `d/e/f` in ordinal order. Output without `c/z.txt` and the named folder `c`: 0. Output without `d/e/f/g.txt` and the named folder `d`: 0, because `d/e` and `d/e/f` lie below it. Output in which `c/z.txt` is `a/z.txt`: 1, `c`. Output in which `c/z.txt` is `c2/z.txt` and the named folder `c` (a folder rename): 0. Equal lists: 0. An output that holds `a/bc.txt` in place of `a/b/x.txt`: 1, `a/b`, because a name that only begins like the directory does not keep it. 200 vanished directories with `maxSamples` 128: the count 200 and the first 128 names in ordinal order | — |
| D-W12 | `Planning_is_a_pure_function_of_its_inputs` | Two calls give equal `Folders`, `Header`, `Entries` and `Expected.Digest`; `Create` equals the plan of `CreateCaptured` for the same data | `B1` |

**Rename table** (`CabNames.TryRename`, `FORMAT.md` A.6). Each row is one request on `P:names`. Two rows rename onto a name that `P:names` already holds (`café/ž.txt` and `é.txt`), which the namespace rule refuses; for those rows the same request first moves the existing file to an ASCII name, which keeps its bytes and is not counted.

| Stored name bytes (flag) | Request | Name bytes in the plan (flag) | Counted in `ReencodedNames` |
|---|---|---|---|
| `63 61 66 E9 5C 61 2E 74 78 74` (clear) | Rename the file to `b.txt` | `63 61 66 E9 5C 62 2E 74 78 74` (clear) | No |
| `63 61 66 E9 5C 61 2E 74 78 74` (clear) | Rename the file to `ž.txt` | `63 61 66 C3 A9 5C C5 BE 2E 74 78 74` (set) | Yes |
| `74 68 C3 A9 5C 61 2E 74 78 74` (set) | Rename the file to `b.txt` | `74 68 C3 A9 5C 62 2E 74 78 74` (set) | No |
| `C3 A9 2E 74 78 74` (set) | Rename to `e.txt` | `65 2E 74 78 74` (clear) | No |
| `61 2E 74 78 74` (clear) | Rename to `é.txt` | `C3 A9 2E 74 78 74` (set) | No |
| `64 69 72 2F 61 2E 74 78 74` (clear) | Rename the file to `b.txt` | `64 69 72 2F 62 2E 74 78 74` (clear): the separator byte `2F` is kept | No |
| `63 61 66 E9 5C 61 2E 74 78 74` and `63 61 66 E9 5C 9E 2E 74 78 74` (clear) | Rename the directory `café` to `bar` | `62 61 72 5C 61 2E 74 78 74` (clear) and `62 61 72 5C 9E 2E 74 78 74` (clear) | No |
| `74 E9 2E 74 78 74` (clear) | An edit to the raw path `x/té.txt` (the segment counts differ) | `78 5C 74 C3 A9 2E 74 78 74` (set) | Yes |
| `70 6C 61 69 6E 2E 74 78 74` (clear) | An edit to the raw path `x/plain.txt` | `78 5C 70 6C 61 69 6E 2E 74 78 74` (clear) | No |

A rename whose result is longer than 255 bytes is CAB-OP-02 (§5.5).

**Attachment table** (rule 7).

| Source | Request | Asserts |
|---|---|---|
| `B:empties` | Delete `e/data.txt` | `Folders` is [raw from 0, raw from 1, raw from 2]; `e/zero1.txt` and `e/zero2.txt` are the last entries of output CAB folder 2, after `s/two.txt`, each with `UoffFolderStart` 40,005; `RequiredWitnesses` holds the witnesses of source CAB folders 0, 1 and 2 |
| `B:empties` | Delete `e/data.txt`, `s/one.txt` and `s/two.txt` | `Folders` is [raw from 0, raw from 1]; the two empty files follow `l/two.bin` with `UoffFolderStart` 70,005 |
| `B:empties` | Replace `e/data.txt` by empty content | The files left over follow `s/two.txt` in source order, `e/data.txt`, `e/zero1.txt`, `e/zero2.txt`, each with `UoffFolderStart` 40,005 |
| `B1` | Add the empty files `n/z.txt` and `n/a.txt` | Three raw CAB folders with their three witnesses; `n/a.txt` then `n/z.txt` follow `s/two.txt` with `UoffFolderStart` 40,005; `Facts.NewFolderBytes` is −1 |
| `B:empties` | Delete `e/data.txt` and add the empty `q.txt` | After `s/two.txt`: `e/zero1.txt` and `e/zero2.txt` (left over, source order), then `q.txt` (new, sorted order) |
| `B:empties` | Delete `e/data.txt` and add `n.bin` of 10 bytes | The new CAB folder, with `TypeCompress` 0x0001, is the last output CAB folder; `e/zero1.txt` and `e/zero2.txt` follow `n.bin` in it with `UoffFolderStart` 10 |
| `M:OnlyEmpty` | Add the empty `z.txt` | One raw CAB folder without data; `empty.txt` and `z.txt` at offset 0 |

**Attribute table** (`FORMAT.md` A.6, the four columns). "Old" is the entry's `attribs` in `P:attributes`.

| Case | `DosAttributes` of the input | Old | `attribs` in the plan |
|---|---|---|---|
| Added file | 0x23 | — | 0x23 |
| Added file | 0x00 | — | 0x00 |
| Added file | 0x27 | — | 0x27 |
| Added file named `é.txt` | 0x21 | — | 0xA1 |
| Added file, Unix mode 0444 | null | — | 0x20 (the mode is not consulted) |
| Added file, Unix mode 0644 | null | — | 0x20 |
| Replaced file | 0x20 | 0x01 | 0x20 |
| Replaced file | 0x00 | 0xE7 | 0xC0 |
| Replaced file | 0x23 | 0x40 | 0x63 |
| Replaced file | 0x27 | 0x00 | 0x27 |
| Replaced file, input without attributes (edit commit) | null | 0x01 | 0x21 |
| Replaced file, input without attributes | null | 0xE7 | 0xE7 |
| Replaced file, input without attributes | null | 0xC6 | 0xE6 |
| Replaced file, input without attributes | null | 0x40 | 0x60 |
| Replaced file, input without attributes | null | 0x00 | 0x20 |
| Renamed file (`old-all.txt` to `new-all.txt`) | — | 0xE7 | 0x67 (the name flag follows `TryRename`; the other bits are unchanged) |
| Unchanged file | — | each | The old value |

**Time table.** `date` and `time` of an added or replaced file are `ArchiveZipMetadata.DosDateTime` of the
modification instant plus the input's `LocalOffsetMinutes`:

| Modification instant (UTC) | Offset in minutes | `date`, `time` | Counted in `Facts.AdjustedTimes` |
|---|---|---|---|
| 2026-01-15 12:34:57 | +60 | 0x5C2F, 0x6C5C (13:34:56) | No |
| 2026-01-15 12:34:57 | −300 | 0x5C2F, 0x3C5C (07:34:56) | No |
| 1979-12-31 23:59:59 | 0 | 0x0021, 0x0000 (clamped to 1980-01-01 00:00:00) | Yes |
| 1980-01-01 00:00:00 | 0 | 0x0021, 0x0000 | No |
| 1979-12-31 23:30:00 | +60 | 0x0021, 0x03C0 (1980-01-01 00:30:00 on the local clock) | No |
| 2107-12-31 23:59:59 | 0 | 0xFF9F, 0xBF7D (23:59:58) | No |
| 2108-01-01 00:00:00 | 0 | 0xFF9F, 0xBF7D (clamped to 2107-12-31 23:59:58) | Yes |

A renamed or unchanged file keeps both fields exactly, valid or not. A time is counted when the clamp changes it:
the local time is before 1980-01-01 00:00:00 or at or after 2108-01-01 00:00:00 (plan §5.8.1). Rounding down to an
even second is not counted. The count is the planner's; the review asks about it (CAB-RV-05, §5.6).

### 5.4 Read-only reasons (`CabRefusalWordingTests`, Core)

The class has one row source: the table below, one row per row of plan §4.5 in the plan's order, each with the
fixtures of §3.2 that trigger that row and no earlier one. A fixture name under which §3.2 gives several variants
stands for each of them.

| Text ID | `CabRefusal` | Level | Wire reason | Fixtures |
|---|---|---|---|---|
| CAB-RO-05 | `InvalidHeader` | H | `InvalidArchive` | `R:ro05a` and `R:ro05n` (the parser refuses), `R:ro05b`, `R:ro05c`, `R:ro05d` (file-table damage) |
| CAB-RO-01 | `SetMember` | H | `UnsupportedFeature` | `R:ro01a`, `R:ro01b`, `R:ro01c`; each cabinet of `M:SetMszip`, alone and with its neighbours |
| CAB-RO-03 | `UnknownHeaderFlags` | H | `UnsupportedFeature` | `R:ro03` |
| CAB-RO-02 | `ReservedFieldInUse` | H | `UnsupportedFeature` | `R:ro02` |
| CAB-RO-20 | `BrokenSignatureReference` | H | `UnsupportedFeature` | `R:ro20` |
| CAB-RO-14 | `SignedWithExtraReserve` | H | `UnsupportedFeature` | `R:ro14a`, `R:ro14b`, `R:ro14c` |
| CAB-RO-04 | `TrailingData` | H | `UnsupportedFeature` | `R:ro04` |
| CAB-RO-07 | `TooManyCabFolders` | H | `UnsupportedFeature` | `R:ro07` |
| CAB-RO-09 | `UnknownCompressionMethod` | H | `UnsupportedFeature` | `R:ro09` |
| CAB-RO-08 | `UnknownCompressionBits` | H | `UnsupportedFeature` | `R:ro08` |
| CAB-RO-18 | `QuantumUnavailable` | H | `UnsupportedFeature` | `R:ro18` |
| CAB-RO-06 | `NonStandardLayout` | H | `UnsupportedFeature` | `R:ro06a`, `R:ro06b`, `R:ro06c`, `R:ro06d` |
| CAB-RO-05 | `InvalidArchive` | H | `InvalidArchive` | `R:ro05m` |
| CAB-RO-10 | `UnknownAttributes` | H | `UnsupportedFeature` | `R:ro10` |
| CAB-RO-11 | `NameNotUtf8` | H | `UnsupportedFeature` | `R:ro11` |
| CAB-RO-12 | `UnsafeName` | H | `UnsupportedFeature` | `R:ro12` |
| CAB-RO-19 | `NameClash` | H | `UnsupportedFeature` | `R:ro19` |
| CAB-RO-13 | `OverlappingFiles` | H | `UnsupportedFeature` | `R:ro13` |
| CAB-RO-16 | `UnownedBytes` | H | `UnsupportedFeature` | `R:ro16a`, `R:ro16c` |
| CAB-RO-05 | `InvalidArchive` | B | `InvalidArchive` | `R:ro05r` (a run that cannot fit), `R:ro05e`, `R:ro05f`, `R:ro05g`, `R:ro05h`, `R:ro05i` |
| CAB-RO-06 | `NonStandardLayout` | B | `UnsupportedFeature` | `R:ro06e`, `R:ro06f`, `R:ro06s` |
| CAB-RO-15 | `OversizedBlock` | B | `UnsupportedFeature` | `R:ro15a`, `R:ro15b` |
| CAB-RO-16 | `UnownedBytes` | B | `UnsupportedFeature` | `R:ro16b` |
| CAB-RO-05 | `InvalidArchive` | D | `InvalidArchive` | `R:ro05j`, `R:ro05k` |
| CAB-RO-17 | `UnusedBlockBytes` | D | `UnsupportedFeature` | `R:ro17a`, `R:ro17n`, `R:ro17m` |

**Catalog half (WP-W3).**

| Method | Asserts |
|---|---|
| `The_strict_catalog_refuses_each_fixture_with_its_wire_reason` | `StrictCabCatalog.Read` throws `ArchiveWriteException` with the row's reason |
| `The_classifiers_name_the_rule_of_each_fixture` | For a level-H row `ClassifyHeader` returns the row's rule. For a level-B row `ClassifyHeader` returns null and `ClassifyBlocks` returns the row's rule. For a level-D row both return null. For `R:ro05a` and `R:ro05n` `CabHeader.Read` throws, and for `R:ro05d` the header carries `FileTableDamage`. The place each finding names is asserted by `CabRulesTests` (§2.3, §2.4) |

`CabRules.Text` and `CabRules.WireReason` are asserted for every member of `CabRefusal` by `CabRulesTests` (§2.3).

**Parent half (WP-W7).**

| Method | Asserts |
|---|---|
| `ExplainRefusal_words_each_fixture_with_its_text` | For every fixture, `CabRules.ExplainRefusal(open, the row's wire reason, ct)` returns a `CabRefusalExplanation` whose `Rule` is the row's rule and whose `Text` is the text of the row's ID followed by CAB-RO-NEXT. For a row of level H or B, `Folder` and `File` are those of the classifier's finding; for a file the parser refuses and for a row of level D both are −1 |
| `ExplainRefusal_follows_its_four_steps` | A file the parser refuses gives the rule `InvalidHeader` (CAB-RO-05) for either reason. A cabinet without a finding (`B1`) gives the rule `InvalidArchive` (CAB-RO-05) for the reason `InvalidArchive` and `UnusedBlockBytes` (CAB-RO-17) for `UnsupportedFeature`, each with `Folder` and `File` −1 and with CAB-RO-NEXT after its text. For `BudgetExceeded`, `SourceChanged` and `ProtocolViolation` the result is null and the read view is never opened. A cancelled token ends the walk of block headers with `OperationCanceledException` |
| `ExplainCabRefusal_attaches_the_text_only_to_a_refused_cabinet_assessment` | `ArchiveWriteMessages.ExplainCabRefusal(error, profile, openReadView, ct)` over the bytes of `R:ro04`: for a CAB profile and the reason `UnsupportedFeature` it sets `error.Data[ArchiveWriteMessages.UserMessageKey]` to CAB-RO-04 followed by CAB-RO-NEXT and writes one log line. It does nothing, and never opens the read view, when the profile is a ZIP profile, when the reason is `BudgetExceeded`, and when a text is already attached, which it leaves as it is. A read view that throws `IOException` or `UnauthorizedAccessException` leaves the error without a text and without a log line, so that the existing `ArchiveWriteMessages.ForUser` text is shown; a cancelled token leaves the call as `OperationCanceledException` |
| `The_target_review_words_a_refused_assessment` | `ArchiveTargetReview.ReviewAsync` on a target, with a real assessment child (`ArchiveAssessmentClientTests.Child`), for `R:ro04`, `R:ro16b`, `R:ro17a` and `R:ro05j`: the thrown `ArchiveWriteException` keeps its reason, and `ArchiveWriteMessages.Attached` returns the row's text followed by CAB-RO-NEXT. The two other source assessments are asserted by `CabNativeJobTests` (§5.6): `A_refused_source_ends_the_job_with_its_reason_and_starts_no_transform` for `ArchiveNativeJobBackend.ExecuteCore` and `A_refused_retained_snapshot_is_worded_and_reserves_nothing` for `ArchiveJournaledSnapshotPreparation.PrepareAsync` |
| `Only_a_refused_source_assessment_gets_the_text` | The reason `BudgetExceeded` from a real assessment child (the 33-CAB-folder cabinet of §5.2) attaches nothing and keeps the existing `ArchiveWriteMessages.ForUser` text. A refused ZIP assessment attaches nothing. A cabinet job whose transform worker refuses with `UnsupportedFeature` (a scripted worker) shows the existing `ForUser` text and no CAB-RO text. A verification that fails keeps its own text (§5.7) and gets no CAB-RO text |
| `Attached_returns_the_attached_text_and_null_without_one` | `ArchiveWriteMessages.Attached` for an exception with and without `Data[ArchiveWriteMessages.UserMessageKey]`; for `ArchiveWriteMessages.HardLinked` it returns that refusal's text |
| `A_header_level_reason_is_known_to_the_reader_without_a_worker` | `CabReader.WriteRefusal` is `CabRules.Text` of the row's rule for every level-H fixture that opens, CAB-RO-01 for each cabinet of `M:SetMszip` whether or not its neighbours are present, and null for the level-B and level-D fixtures and for `B1` |
| `The_log_line_names_rule_and_place_and_never_a_file_name` | `ArchiveWriteMessages.ExplainCabRefusal` writes one `AppLog.Warn` line per refused assessment: "CAB refusal: " + the rule's name + " at " + the location. The location is `file n` when the explanation's `File` is not −1, else `folder n` when its `Folder` is not −1, with n the index in the cabinet's table counted from 0; else `header` for a rule of level H or B (a file the parser refuses included); and `data` for a fixture of level D. Rows: `R:ro10` gives `UnknownAttributes at file 1`; `R:ro09` gives `UnknownCompressionMethod at folder 0`; `R:ro04` gives `TrailingData at header`; `R:ro17a` gives `UnusedBlockBytes at data`; `R:ro05j` gives `InvalidArchive at data`. No line holds the cabinet's file name or a member name (the fixtures' names are searched for) |

**Where the reason is shown** (`CabProviderWritingTests`, Core, WP-W7; plan §5.2.5 and the suffix table of
`UI_TEXT.md` §2.1). The provider has a backend composed for `Cab`.

| Method | Asserts |
|---|---|
| `A_listed_cabinet_with_a_header_level_refusal_withholds_and_explains_each_capability` | For `R:ro01a` and `R:ro04`, once listed and their revision read: `GetCapabilities` grants none of `TransferTarget`, `Delete`, `Rename`, `ExternalEdit` and `CreateDirectory`. `ExplainUnavailable` returns, for `TransferTarget`, the text followed by CAB-RO-NEXT; for `Delete`, `Rename` and `ExternalEdit`, the text followed by CAB-RO-NEXT; for `CreateDirectory`, CAB-OP-08 |
| `The_refusal_comes_before_the_volume_and_incomplete_listing_reasons` | `M:SetMszip` listed through its first cabinet: the reason for `Delete` is CAB-RO-01 followed by CAB-RO-NEXT, not the existing text for an archive of several volumes. While no revision is read, the reason is the existing "Refresh this archive before changing its members." |
| `A_cabinet_that_was_never_listed_keeps_the_capabilities_of_its_route` | For the location of `R:ro04` before any listing: `TransferTarget`, `Delete`, `Rename` and `ExternalEdit` are granted and `CreateDirectory` is not; the answers are the same after the file is deleted, so no file is read for them |
| `A_level_B_or_D_refusal_is_not_known_until_a_job_s_assessment` | `R:ro16b` and `R:ro17a` listed: `TransferTarget`, `Delete`, `Rename` and `ExternalEdit` are granted, because the reader's `WriteRefusal` is null. Their wording at job time is asserted by `CabNativeJobTests` (§5.6) |
| `Without_a_route_a_cabinet_is_read_only_with_the_route_reason` | With no backend composed for `Cab`, which is every build from WP-W7 until a route is listed and every system without a listed route: `B1` and `R:ro01a`, listed, answer `ExplainUnavailable` with the existing "Writing this archive format is not available here yet: its worker and safe-save support are not qualified on this system." and the existing suffix for `TransferTarget`, `Delete`, `Rename` and `ExternalEdit`, never with a CAB-RO text. A cabinet inside another archive and, on Windows, one on a network share give their two existing reasons. Before WP-W7 there is no `WriteProfiles` entry for `Cab`, and a cabinet answers like every kind without one, with the existing "FileCat cannot write this archive format." (plan §5.2.5); `CabConsumerTests.Before_writing_exists_a_cabinet_is_read_only_with_the_existing_text` (§4.1) asserts that phase, and WP-W7 removes that method (§9) |

The Test report's line CAB-T-11 carries the text without a suffix;
`CabTestCommandTests.A_cabinet_FileCat_would_not_change_gets_the_note_for_changes` asserts it (§4.4).

### 5.5 Operation refusals

Each refusal of the planner is an `ArchiveWriteException` that carries, from where it is thrown, the complete text
of `UI_TEXT.md` §2.2 with its placeholders filled as `Data[ArchiveWriteMessages.UserMessageKey]`, and its text ID as
`Data[CabTexts.RefusalIdKey]` (plan §4.5). Each test asserts the `ArchiveWriteReason`, `ArchiveWriteMessages.Attached`,
the ID under `CabTexts.RefusalIdKey`, that no worker was started and that the planner wrote no log line. The
placeholders are those that `UI_TEXT.md` §2.2 defines; where several names qualify, a text names the first of them
in the order of the output's file entries. The methods are in `ArchiveCabTransformPlanTests` (WP-W5) unless the row
names another class.

| Text ID | Detected by (plan §4.5) | Method | Request | Reason |
|---|---|---|---|---|
| CAB-OP-01 | Planner, §4.6 rule 10 | `More_than_65535_files_are_refused` | A creation with 65,536 one-byte inputs ({count} 65,536); 65,535 are planned. One addition to `B:files-65535` ({count} 65,536) | `InvalidRequest` |
| CAB-OP-02 | Planner | `A_new_name_longer_than_255_bytes_is_refused` | Additions and renames to 256 ASCII bytes and to 128 times `é` ({count} 256; {name} the new name, shortened to 80 characters); 255 bytes are planned. Two additions with names of 256 and 300 bytes: {name} and {count} are those of the one that comes first among the output's file entries. A directory rename that makes one descendant 256 bytes long is refused as a whole; {name} is that descendant's new path and {count} is 256 | `InvalidRequest` |
| CAB-OP-03 | Planner | `An_input_larger_than_a_CAB_folder_is_refused` | An input declared with 0x7FFF8001 bytes, as an addition and as a replacement ({name} the name the file would get in the cabinet); 0x7FFF8000 bytes pass this limit | `InvalidRequest` |
| CAB-OP-11 | Planner | `A_replacement_that_makes_a_CAB_folder_too_large_is_refused` | Replace `s/one.txt` of `B1` with an input of 0x7FFF8000 bytes ({name} `s/one.txt`). Replace `s/one.txt` and `s/two.txt` with such inputs: {name} is `s/one.txt`, the first replaced file of that CAB folder | `InvalidRequest` |
| CAB-OP-05 | Planner | `More_than_1024_CAB_folders_are_refused` | One addition of one byte to `P:folders-1024`; the addition of an empty file is planned, because it is attached by rule 7 | `InvalidRequest` |
| CAB-OP-04 | Planner; D-W15 | `A_cabinet_whose_worst_case_passes_the_format_limit_is_refused` | The limits table below. Two stored inputs of 0x40000000 bytes each, whose sum is above 0x7FFF8000. A `Forged` stored source whose one CAB folder holds 1,500 MiB (48,000 blocks, 1,573,248,000 run bytes), with 600 MiB added. {size} is the uncompressed size of all data the result would hold: the sum of the inputs' lengths for a creation, and 2,100 MiB for the change | `InvalidRequest` |
| CAB-OP-06 | Planner, §4.6 rule 2 | `Reserves_in_CAB_folders_or_blocks_allow_only_what_keeps_every_CAB_folder` | On `M:Reserve`, refused: delete `a.txt` alone; delete `a.txt` and `b.txt` together; delete every file; replace `one.txt`; add a file of one byte. Planned: a rename of a file and of a directory (`M:Reserve` has no directory, so the directory rename runs on `B1` built with the same reserves); the addition of an empty file. On `P:reserve-header`, built from `B0`, the same five requests are planned, with `b.txt` replaced in place of `one.txt` | `UnsupportedFeature` |
| CAB-OP-10a | Planner; plan §7.2 | `Packing_beyond_the_processing_ceiling_is_refused_before_it_starts` | The two LZX level 3 rows of the limits table; {size} is the number of bytes the job would encode as LZX, here the sum of the inputs' lengths | `BudgetExceeded` |
| CAB-OP-10b | Planner; plan §7.2 | `A_change_beyond_the_processing_ceiling_is_refused_before_it_starts` | A `Forged` source of 104,857,600 bytes whose one LZX CAB folder (window 21) holds `big.bin` and `small.bin` (5 bytes); the request deletes `small.bin`. With `big.bin` of 1,750 MiB: refused ({size} 1,750 MiB as bytes in the existing size format), because `2 × 100 + 4 × 1,750` is above 7,170. With 1,700 MiB: planned. One input of 1,195 MiB added to `M:Lzx16`: refused ({size} 1,195 MiB, the new CAB folder alone); 1,180 MiB added: planned | `BudgetExceeded` |
| CAB-OP-09 | `ArchiveWorkflowReview.Prepare` | `CabReviewTests.A_selection_of_directories_without_files_is_refused_before_any_question` (WP-W7; §5.6) | Two captured directories without files and no edit | `InvalidRequest` |
| CAB-OP-08 | Provider: the capability is not granted | `CabProviderWritingTests.Create_directory_is_never_granted_and_explains_CAB_OP_08` (WP-W7); `CabMemberCommandUiTests.F7_inside_a_cabinet_is_unavailable_and_says_why` (WP-W8; §5.6); at admission (plan §5.5.2 step 3), `ArchiveCapturedInputsTests.A_folder_creation_in_a_cabinet_is_refused_at_admission_with_CAB_OP_08` (WP-W7; CABW W-05) | A direct `CreateFolderEntry` for a cabinet | `InvalidRequest` with CAB-OP-08 before any job starts; no directory is added |

**Limits table** (plan §7.2, "What the two refusals mean for a new cabinet"). Each request is a creation. "Tables" is
the number of bytes of the header and the two tables: 36, plus 8 for the one CAB folder, plus 17 and the name's
bytes for each file. With one input named `a` they take 62 bytes. An input of n whole blocks has n × 32,768 bytes.
"Planned" and "Refused" give the length of the one input that has data. In the stored, MSZIP and LZX level 2 rows
the two lengths differ by one byte; in the LZX level 3 rows they lie on either side of the plan's inequality.

| Profile | Inputs | Tables | Planned | Refused | Refusal |
|---|---|---|---|---|---|
| `ForCab(Stored)` | One, named `a` | 62 | 2,146,959,360 bytes: 65,520 blocks of 32,776 bytes, bound 2,147,483,582 | 2,146,959,361 bytes | CAB-OP-04 |
| `ForCab(Stored)` | One, with a name of 66 ASCII bytes | 127 | 2,146,959,360 bytes: the bound is 2,147,483,647, which is C-CAB-MAX itself | 2,146,959,361 bytes | CAB-OP-04 |
| `ForCab(Stored)` | One, with a name of 67 ASCII bytes | 128 | 2,146,926,592 bytes: 65,519 blocks, bound 2,147,450,872 | 2,146,926,593 bytes | CAB-OP-04 |
| `ForCab(Mszip, 0, 2)` | One, named `a` | 62 | 2,146,500,608 bytes: 65,506 blocks of 32,783 bytes, bound 2,147,483,260 | 2,146,500,609 bytes | CAB-OP-04 |
| `ForCab(Mszip, 0, 2)` | Two, with names of 186 and 185 ASCII bytes; the second is empty | 449 | 2,146,500,608 bytes: the bound is 2,147,483,647 | 2,146,500,609 bytes | CAB-OP-04 |
| `ForCab(Mszip, 0, 2)` | Two, with names of 186 ASCII bytes each; the second is empty | 450 | 2,146,467,840 bytes: 65,505 blocks | 2,146,467,841 bytes | CAB-OP-04 |
| `ForCab(Lzx, 21, 2)` | One, named `a` | 62 | 1,908,441,088 bytes: 58,241 blocks of 36,872 bytes, bound 2,147,462,214; the processor sum is under 5,500 seconds | 1,908,441,089 bytes | CAB-OP-04 |
| `ForCab(Lzx, 21, 2)` | 79: one with data and 78 empty; 78 names of 255 ASCII bytes and one of 218 | 21,495 | 1,908,441,088 bytes: the bound is 2,147,483,647 | 1,908,441,089 bytes | CAB-OP-04 |
| `ForCab(Lzx, 21, 2)` | The same with the last name of 219 bytes | 21,496 | 1,908,408,320 bytes: 58,240 blocks | 1,908,408,321 bytes | CAB-OP-04 |
| `ForCab(Lzx, 21, 3)` | One, named `a` | 62 | 1,253,047,296 bytes (1,195 MiB less 1,024 bytes): the processor sum is 7,199.999 seconds | 1,253,048,320 bytes (1,195 MiB): `30 + 6 × 1,195 + 0.005` is 7,200.005 seconds | CAB-OP-10a |
| `ForCab(Lzx, 21, 3)` | 65,535: one with data and 65,534 empty, with names of five ASCII bytes | 1,441,814 | 1,195,376,640 bytes (1,140 MiB): `30 + 6 × 1,140 + 0.005 × 65,535` is 7,197.675 seconds | 1,196,425,216 bytes (1,141 MiB): 7,203.675 seconds | CAB-OP-10a |

The stored, MSZIP and LZX level 2 rows are the worked limits of plan §7.2: 65,520 stored blocks beside at most 127
bytes of header and tables, 65,506 MSZIP blocks beside at most 449, and 58,241 LZX blocks beside at most 21,495;
larger tables cost a block. The LZX level 3 rows are its inequality `6 × I + 0.005 × members ≤ 7,170`, with I in
MiB. CAB-OP-10 is tested only for a job that encodes LZX data: the stored and MSZIP rows are never refused for
processor time, and `A_job_that_encodes_no_LZX_data_is_never_refused_for_processor_time` (§5.3) shows a job whose
sum is above 7,200 seconds and that is planned.

**Order** (plan §4.5 and §4.6 rules 2 and 10). `Refusals_are_reported_in_the_order_07_06_01_02_03_11_05_04_10` gives
each request below, which breaks two rules, and asserts the earlier one:

| Request | Asserts |
|---|---|
| On `M:Reserve`: add a file of one byte whose name has 256 bytes | CAB-OP-06, before CAB-OP-02 |
| On `M:Reserve`: delete `a.txt` and add an input of 0x7FFF8001 bytes | CAB-OP-06, before CAB-OP-03 and CAB-OP-04 |
| A creation of 65,536 inputs, one of them with a name of 256 bytes | CAB-OP-01 |
| One input of 0x7FFF8001 bytes whose name has 256 bytes | CAB-OP-02 |
| Replace `s/one.txt` of `B1` with an input of 0x7FFF8001 bytes | CAB-OP-03 |
| On `P:folders-1024`: replace one of the two files of CAB folder 0 with an input of 0x7FFF8000 bytes and add a file of one byte | CAB-OP-11 |
| On `P:folders-1024`: add one input of 0x7FFF8000 bytes | CAB-OP-05 |
| A creation with `ForCab(Lzx, 21, 3)` of one input of 0x7FF00000 bytes | CAB-OP-04 |

**Log.** The planner writes no line, because the worker runs it too (plan §4.5).
`Each_operation_refusal_is_logged_by_its_ID` (`CabReviewTests`, WP-W7): `ArchiveWorkflowReview.CabFacts` writes one
`AppLog.Warn` line "CAB operation refused: " + the text ID that it reads from `Data[CabTexts.RefusalIdKey]`, for a
job refused with CAB-OP-02, with CAB-OP-06 and with CAB-OP-10b, and lets the refusal pass; `Prepare` writes the line
for CAB-OP-09. No line holds a file name or a member name. CAB-OP-08 is a capability that is not granted and writes
no line.

### 5.6 Jobs, reviews, signed cabinets, edit sessions and the Pack dialog

The order of a cabinet job is that of plan §5.8.1: assessment, capture, conflict review, facts, the signature
question, the combined review, the plan with its consents, preparation, publication, summary. "The revision" in a
decision's `ConfirmClass` is the source's catalog revision, or the job's ID when there is no source, as for the
existing parts. "The existing summary" is the one `ExecuteCore` sets today, or for a move the one that
`ArchiveNativeMoveSources.Remove` puts in its place; a cabinet job appends to it, each after one space, CAB-RV-13 and
then, when the plan omitted directories and the job is not a move, CAB-RV-14.

Tested in §2 and §4, and not repeated here: the command texts CAB-C-01 to CAB-C-07 (`CabCommandTextTests`); the
notes CAB-N-06 and CAB-N-06w of a signed cabinet (`CabProviderNotesTests`, §2.26, and §4.2); the folder that
vanished from an archive, with `ArchiveProvider.NearestExistingFolder` and the banner CAB-N-09
(`ArchiveVanishedFolderTests` and `ArchiveVanishedFolderUiTests`, §2.27); the line CAB-T-11 of the Test report
(§4.4).

**`CabNativeJobTests`** (WP-W7). The Core class skips on Windows and uses `ArchiveNativeJobBackend<UnixArchiveFile>`
with WorkerProbe children as `UnixArchiveStorageTests` does; the Win class needs `FILECAT_ARCHIVE_TXF_NATIVE=1` and
`FILECAT_ARCHIVE_APP_ASSETS` as `ArchiveAppContainerTests` does. The shared cases are in `tests/CabNativeJobCases.cs`.
Evidence runs: the Linux, macOS and Windows test machines; each run is part of that platform's record
`AWQ-<platform>/cab` (plan §9).

| Method | Asserts |
|---|---|
| `Native_jobs_create_a_cabinet_of_each_method_and_publish_it` | Rows Stored, MSZIP level 2, LZX 21 level 2, LZX 15 level 3: the journal's expected manifest equals a fresh assessment; nothing of FileCat's own remains beside the cabinet; no journal recovery; no decision was asked; the summary is the existing summary, one space and CAB-RV-13 with the numbers of the plan's `Facts` |
| `Native_jobs_add_replace_rename_and_delete_in_a_cabinet` | Four rows on `B1`: a fresh assessment with `ForCab(Preserve, level: 3)` equals the expectation; the records of every unchanged CAB folder are byte-identical; no decision was asked; the summary ends with one space and CAB-RV-13 |
| `A_move_into_a_cabinet_removes_the_stored_sources_and_leaves_omitted_directories` | F6 of a file, a directory with two files, an empty directory, and a directory that holds only an empty directory, after the part CAB-RV-02m was accepted: the files and the directory that held files are gone; the three directories without files remain; each of them is counted as skipped and has the Info issue CAB-RV-12 and no warning; every selection root is counted as completed; the summary is CAB-RV-15 with {files} "3 original files", {n} "1 folder" and {count} 3, then one space and CAB-RV-13, and no CAB-RV-14 |
| `A_move_without_omitted_directories_keeps_the_existing_move_summary` | F6 of two files and a directory with one file: every source is gone; the summary is the existing complete-move summary of `ArchiveNativeMoveSources.Remove`, then one space and CAB-RV-13; no issue CAB-RV-12 exists |
| `A_source_kept_for_another_reason_keeps_the_existing_move_summary` | The move with omitted directories, with one source file made undeletable: the existing "… not confirmed removed" summary and its warning, then one space and CAB-RV-13; the omitted directories still get CAB-RV-12 |
| `A_refused_source_ends_the_job_with_its_reason_and_starts_no_transform` | Rows `R:ro04`, `R:ro16b`, `R:ro17a`, `R:ro05j` and the first cabinet of `M:SetMszip`: the job's message is the row's text of §5.4 followed by CAB-RO-NEXT; the assessment child was the only worker started; the file is unchanged; one log line of §5.4 |
| `A_refused_retained_snapshot_is_worded_and_reserves_nothing` | `ArchiveJournaledSnapshotPreparation.PrepareAsync` on this platform's storage, with `B1` as the target and the bytes of `R:ro04`, of `R:ro16b` and of `R:ro17a` as the retained snapshot, with a real assessment child: the thrown `ArchiveWriteException` keeps its reason; `ArchiveWriteMessages.Attached` is the row's text of §5.4 followed by CAB-RO-NEXT; one log line of §5.4; no stage, sidecar or journal record was reserved; the target is unchanged. With `B1` as the snapshot the same call prepares |
| `A_cabinet_replaced_between_review_and_execution_is_not_changed` | `SourceChanged` with the existing text; both files as they were |
| `Packed_files_carry_their_attributes` | Win: source files with the attributes {read-only, archive}, {hidden, archive}, {system, archive}, {archive}, all four, and none give `attribs` 0x21, 0x22, 0x24, 0x20, 0x27 and 0x00. Core: mode 0444 gives 0x21, mode 0644 gives 0x20 |
| `A_job_whose_incoming_files_were_all_skipped_adds_nothing` | An F5 with the conflict policy Skip whose every file exists in the cabinet, together with one empty directory: the summary is the existing "Nothing was added; …" summary alone, without CAB-RV-13; no CAB part and no signature question was asked; the cabinet is unchanged (plan §5.8.1: `CabFacts` returns null because `HasChanges` is false) |
| `A_change_that_recompresses_LZX_for_a_minute_or_more_says_so_first` | A source built with one LZX CAB folder (`LzxRaw`) that holds a file of 16 MiB and a 5-byte file, with the 5-byte file deleted: the job asks the part CAB-RV-11 whose lines are CAB-RV-03 and CAB-RV-06 with {size} 16 MiB (the facts' `LzxEncodedBytes`) and {count} 2 (64 seconds of `ExtraCpu`, rounded up to whole minutes); the handler answers `CancelJob` and nothing is encoded. With a file of 15 MiB (exactly 60 seconds, C-CAB-CPU-NOTICE) the part is asked, and the line is CAB-RV-06 in its form for one minute, "1 minute". With 15 MiB less 32,768 bytes it is not asked; the test cancels that job when it enters `Rebuilding` |
| `Cancellation_before_saving_keeps_the_original_and_leaves_no_stage` | The existing cancellation outcome |

**`CabProviderWritingTests`** (Core, WP-W7), besides its methods of §5.4:

In the preceding native job cases inspect both the selected `CommittedInputs` and `OmittedDirectoryIds` and require
them disjoint on the conflict-policy and direct-plan paths
(`CabNativeJobTests.Committed_inputs_and_omitted_directories_are_disjoint_on_both_plan_paths`). Check a represented
directory with an existing archive descendant (the same method), an intentional omission combined with an
independently excluded or failed child of the same parent
(`CabNativeJobTests.An_omission_beside_an_excluded_or_failed_child_keeps_the_existing_outcome_of_their_parent`),
and an all-excluded job with and without a conflict policy
(`CabNativeJobTests.An_all_excluded_move_changes_nothing_with_and_without_a_conflict_policy`: a selection of links
only ends as a job that adds nothing, with the summary "Nothing was added; 2 unsupported source items excluded. The
cabinet and originals were kept.", no issue and two skipped items; a folder whose only content is links ends with
CAB-OP-09). A failed publication
or cancellation before publication creates no source-delete journal intent
(`CabNativeJobTests.A_failed_publication_records_no_source_delete_intent` and
`CabNativeJobTests.Cancellation_before_saving_keeps_the_original_and_leaves_no_stage`). After a successful mixed move
check every root result, intentional Info, ordinary failure/warning and kept count
(`CabNativeJobTests.A_source_kept_for_another_reason_keeps_the_existing_move_summary`). Replacing the same member from
an ordinary source with attributes zero, a version-2 path-backed F4 copy and a version-3 native sealed F4 copy
exercises the distinct projections in §5.9.1 through the real planner, alias wire and resulting `CFFILE`. The two
edit copies retain the member's three old bits
(`CabNativeJobTests.Replacing_a_member_projects_the_attributes_of_its_source`).

| Method | Asserts |
|---|---|
| `A_cabinet_on_a_composed_route_is_a_write_target_with_the_Preserve_profile` | `TryGetWriteTarget` gives `ForCab(Preserve, level: 3)` |
| `Create_directory_is_never_granted_and_explains_CAB_OP_08` | For `B1` on a composed route (where delete, rename, transfer and edit are granted), the first cabinet of `M:SetMszip`, `B1` inside a ZIP, and `B1` with no backend composed: `GetCapabilities` lacks `CreateDirectory`, and `ExplainUnavailable(CreateDirectory)` is CAB-OP-08 without a suffix |
| `ReaderKind_and_the_session_shape_know_Cab` | `ReaderKind(Cab)` is `ArchiveKind.Cab`; `EditSessionRecord.HasValidShape` accepts the name `Cab` |
| `CarriesSignature_is_true_only_for_a_listed_cabinet_with_a_signature_area` | True for `S:structural` after it was listed; false for `B1`, for a ZIP, and for `S:structural` before any listing (no file is read for the answer) |

**`CabReviewTests`** (Core, WP-W7), through `ArchiveWorkflowReview.Prepare`, `ArchiveWorkflowReview.CabFacts` and the
decisions of `ArchiveNativeJobBackend.ExecuteCore` with a recording decision handler. The numbers a question states
are the planner's facts, taken after conflicts are resolved (plan §5.8.1): `ArchiveWorkflowReview` has no count of
omitted directories or adjusted times of its own, and `Prepare` counts neither.

| ID | Method | Asserts |
|---|---|---|
| CAB-OP-09 | `A_selection_of_directories_without_files_is_refused_before_any_question` | `Prepare` throws `InvalidRequest` with CAB-OP-09 attached when `incoming` is not empty, holds no file addition, and there is no member edit and no folder edit; the handler saw no decision. With one file among the additions it returns |
| Plan §5.8.1 step 4 | `Planner_refusals_surface_before_any_CAB_question` | A job on `S:structural` that adds a file with a name of 256 bytes and an empty directory fails with CAB-OP-02; the handler saw neither CAB-RV-01 nor any part |
| Plan §5.8.1 step 4 | `CabFacts_gives_the_facts_of_the_plan_and_keeps_nothing` | For both values of `selected`, `review.CabFacts(selected, replace, ct)` equals the `Facts` of the plan that `CreateSelectedPlan` or `CreatePlan` returns with `new ArchiveCabConsents(true, true)`, with `VanishedDirectories` and `VanishedDirectorySamples` filled in by the review. It returns null when the selection it created has no change. It releases its temporary selected view, if any. The original captured grants remain usable when the job creates its final plan on both paths |
| CAB-RV-02, CAB-RV-02m, CAB-RV-G2 | `Directories_without_files_are_counted_listed_and_need_their_consent` | The part is asked when `facts.OmittedDirectories` is above 0: an empty directory inside an otherwise empty directory gives {count} 2; a directory that holds one file gives no part. Asked alone, the decision has the title and label of CAB-RV-02, its text with {count}, the names of `facts.OmittedDirectorySamples` as `ArchiveJobReviewText.Samples` formats them, and the `ConfirmClass` `archive-cab-directories-` + the revision; for a move the text is CAB-RV-02m; one directory gives the form for 1. 130 such directories give {count} 130 and 128 names. The guard is in `CreatePlan` and `CreateSelectedPlan`, after the planner returns: with `cab` null, or with `new ArchiveCabConsents(false, true)`, a request whose plan has `Facts.OmittedDirectories` above 0 throws `InvalidRequest` with CAB-RV-G2, and the plan it built is disposed; with `new ArchiveCabConsents(true, false)` the plan is returned; a request without such a directory returns its plan for `cab` null |
| CAB-RV-02; D-W09 | `A_directory_under_whose_name_the_result_holds_a_file_is_not_omitted` | F6 into `B1` of an empty directory `s` together with a file `new.txt`: `facts.OmittedDirectories` is 0, no part is asked, and after publication the source directory `s` is removed by the existing rules, without the issue CAB-RV-12. F5 into `B1` with the conflict policy Skip of a directory `m` whose only file `one.txt` exists in the cabinet, together with `new.txt`: the file is skipped, `facts.OmittedDirectories` is 0 and no part is asked. The control, an empty directory `fresh` copied with `new.txt`: {count} 1 |
| CAB-RV-05, CAB-RV-G3 | `Times_outside_1980_to_2107_are_counted_and_need_their_consent` | The part is asked when `facts.AdjustedTimes` is above 0; the count is the planner's (the time table of §5.3): additions and replacements dated 1979-12-31 23:59:59 and 2108-01-01 00:00:00 are counted; 1980-01-01 00:00:00 and 2107-12-31 23:59:59 are not; an instant of 1979 in UTC that is 1980 with its offset is not. A file dated 1979 that the conflict policy skips is counted nowhere: when it is the only such file, no part is asked. Asked alone, the decision has the title and label of CAB-RV-05, its text with {count}, in the form for 1 when one file is counted, and the `ConfirmClass` `archive-cab-times-` + the revision. `CreatePlan` and `CreateSelectedPlan` with `cab` null, or with `new ArchiveCabConsents(true, false)`, throw `InvalidRequest` with CAB-RV-G3 for a request whose plan has `Facts.AdjustedTimes` above 0, and dispose that plan |
| CAB-RV-11, CAB-RV-03 | `The_change_part_is_asked_only_when_one_of_its_four_lines_applies` | Delete `m/two.txt` of `B1`: no decision. Delete both files of `s/`: one decision with the title and label of CAB-RV-11 and the `ConfirmClass` `archive-cab-change-` + the revision, whose lines are CAB-RV-03 and CAB-RV-07 in the form for one folder, in that order, followed by the sample list with `s` |
| CAB-RV-03 | `The_cost_line_states_copied_recompressed_removed_and_new_CAB_folders` | The numbers and sizes are those of the plan's `Facts`; {method} has the form of CAB-D-09; a portion whose number is zero is left out, and so is the new CAB folder when no file is added; the form for one CAB folder is used for 1 |
| CAB-RV-04 | `Blocks_without_a_checksum_in_a_recompressed_CAB_folder_add_their_line` | `B:zero-csum-2` with `b.txt` deleted: the part is asked with CAB-RV-03 and CAB-RV-04, {affected} 1 of {total} 2. With a rename alone no decision is asked |
| CAB-RV-06; C-CAB-CPU-NOTICE | `A_job_that_encodes_LZX_for_a_minute_or_more_states_the_time` | A Pack with `ForCab(Lzx, 21, 3)` whose handler answers `CancelJob`, so that nothing is encoded. One file of 15 MiB (`ExtraCpu` exactly 60 seconds): the part CAB-RV-11 is asked with CAB-RV-03 and CAB-RV-06, {size} 15 MiB and the form for one minute. One byte more: {count} 2. A file of 15 MiB less 32,768 bytes: no decision. With `ForCab(Lzx, 21, 2)` a file of 15 MiB gives no decision and one of 60 MiB the form for one minute. With `ForCab(Mszip, 0, 3)` a file of 60 MiB gives no decision |
| CAB-RV-07 | `Directories_that_disappear_are_counted_and_named` | `CabFacts` fills `VanishedDirectories` and its samples through `ArchiveCabTransformPlan.VanishedDirectories`, from the member names of the source manifest, those of the plan's `Expected` manifest and the `Path` of every `ArchiveFolderChange` of the request. On `M:Mszip`: deleting `deep/d1/d2/d3/keep.txt`, the only file below `deep`, as a member: the part is asked with CAB-RV-03 and CAB-RV-07, {count} 4, and the sample list names `deep`, `deep/d1`, `deep/d1/d2` and `deep/d1/d2/d3`. Deleting the directory `deep` itself as a folder: the count is 0, and no decision is asked. Deleting the directory `deep/d1` as a folder: {count} 1 with the sample `deep`, which lies above the named folder. Renaming the directory `deep`: 0, no decision. A member rename of `keep.txt` to the raw path `bin/keep.txt`: {count} 4 |
| CAB-RV-10 | `Names_stored_again_as_UTF_8_are_counted` | The second row of the rename table of §5.3: the part is asked with CAB-RV-03 and CAB-RV-10, {count} 1 in the form for one file name. The second and the eighth row in one request: {count} 2 |
| Order | `The_CAB_parts_follow_the_existing_parts_in_one_decision` | A job with a replacement, omitted directories, adjusted times and a line of CAB-RV-11: one decision titled "Review this archive change" whose bullets are, in this order, the existing parts that apply, CAB-RV-02, CAB-RV-05 and the lines of CAB-RV-11; `ConfirmClass` `archive-review-` + the revision; the existing combined label; Cancel is the initial action and cancels the job. With `new ArchiveCabConsents(true, true)` the plan is created after Proceed |
| CAB-RV-13, CAB-RV-14 | `The_summary_gains_the_cost_line_and_the_count_of_directories_left_out` | Every finished cabinet job: the existing summary, one space, then CAB-RV-13 with the numbers of the plan's `Facts`, its portions left out as for CAB-RV-03. A Pack and an F5 whose part CAB-RV-02 was accepted: then one space and CAB-RV-14 with {count}; the form for 1 is used for one directory. A move with omitted directories gets no CAB-RV-14. The lines are appended with `job.SetSummary(job.Summary + " " + text)` after the move's own summary was set, so a move's summary keeps them (`CabNativeJobTests`) |
| Other formats | `The_other_formats_ask_no_CAB_question_and_ignore_the_consents` | For a job of ZIP, TAR, 7z and RAR5 with an empty directory and a file dated 1979 among the additions, and of gzip with that file alone: no decision of a CAB class is asked, the summary gains nothing, and `CreatePlan` returns plans with equal `Expected.Digest` for `cab` null and for `new ArchiveCabConsents(true, true)` |

**`CabSignedChangeTests`** (Core, WP-W7) on `S:structural` written to disk, through the job backend with a recording
decision handler:

| Method | Asserts |
|---|---|
| `Preparation_of_a_signed_cabinet_without_the_consent_is_refused_before_anything_is_created` | On a signed pinned input, a missing grant, a grant for another native identity with identical bytes, and a grant for the old revision all yield `InvalidRequest` with CAB-RV-G1 before any stage, journal record or sidecar. Only a grant for this job's exact signed baseline prepares. A scripted assessment clearing the signed feature on pinned `S:structural` is refused before any question. Test F6 as well as F5, F4, F2, F8 and existing-target Pack through their normal submission paths |
| `Planning_a_signed_cabinet_needs_no_consent` | `CreatePlan`, `CreateSelectedPlan`, `CabFacts` and the dry runs of `ArchiveTargetReview` return for `S:structural`; the plan's `RemovesSignature` and `Facts.RemovesSignature` are true |
| `RemovesSignature_follows_the_signature_bit_of_the_source` | True for a plan on `S:structural`; false for a plan on `B1` and for a creation |
| `With_the_consent_each_operation_gives_an_unsigned_cabinet` | Rows add, replace, rename, delete, edit commit and Pack onto it, with a handler that answers Proceed: the result has `flags` 0, no reserve fields and no byte after `cbCabinet` |
| `The_question_is_CAB_RV_01_a_decision_of_its_own_asked_before_the_combined_review` | One `ConfirmRequest` with the title and text of CAB-RV-01 ({archive} the cabinet's name), `Path` = the archive's path, `ConfirmClass` `archive-cab-signature-` + the source's catalog revision (its SHA-256), the actions `CancelJob` and `Proceed`, `InitialAction` `CancelJob`, `ProceedLabel` the label of CAB-RV-01, `OffersApplyToAll` false. It arrives after the conflict review and before the combined decision; with omitted directories in the same job it stays a decision of its own and is asked first |
| `Declining_cancels_the_job_and_changes_nothing` | Answer `CancelJob`: the job is canceled; the file's bytes are unchanged; no stage, journal record or sidecar remains; the combined decision was not asked |
| `The_question_is_asked_for_the_bytes_just_assessed` | A job queued behind another asks when it runs. A job whose cabinet changed after it was queued stops with the existing "The archive's native identity, content, timestamp or security metadata changed after the queued review." and asks nothing. When the file's bytes are replaced in place by another signed cabinet after the answer, the job does not publish (`SourceChanged`), and a new job asks again with the new revision in its `ConfirmClass`. When another cabinet is renamed over the name instead, the name identifies a different object: the job publishes nothing and keeps both cabinets (`NeedsReview`, the rule of every format). An F4 commit asks at commit |
| `The_answer_is_never_stored` | The journal directory, `session.json` and the settings file contain neither the `ConfirmClass` nor a consent flag; the same plan submitted again on a new `JobManager` over the same journal folder, after the first job was answered `Proceed` and cancelled as it began rebuilding, asks again (FileCat resumes no archive job in place) |
| `An_unsigned_cabinet_is_not_asked` | No request of that class for `B1`, which is also what a cabinet signed only through a Windows catalog is to FileCat |

**`CabSignedChangeUiTests`** (App, WP-W8), with a `RecordingBackend` composed for `Cab` and `S:structural` in the
panel. One method per surface, named `<Surface>_on_a_signed_cabinet_warns_first_and_asks_in_the_job`:

| Surface | Where CAB-RV-08 is shown before the job |
|---|---|
| `F5_into`, `F6_into` | In the destination dialog, as a warning text block of its own |
| `F8` | Appended to the delete confirmation's question |
| `F2` | In the "Rename in archive" confirmation, which is asked for a single file too |
| `Pack_onto` | Appended to the question CAB-P-07 |
| `F4_commit` | As the text of a confirmation whose title is CAB-RV-16 and whose confirming button is CAB-RV-17, asked first; Cancel there submits no job |

Each of these methods then asserts the job's decision: it shows CAB-RV-01; Cancel is the initial action; the Proceed
button has the danger class; pressing Enter on the opened decision does not proceed; after Cancel the file is
unchanged and no job result claims a change. Further methods:

| Method | Asserts |
|---|---|
| `Starting_an_edit_of_a_member_of_a_signed_cabinet_shows_CAB_RV_08e` | The notice CAB-RV-08e when F4 opens the member; no such notice for a member of `B1` |
| `The_hint_is_absent_for_an_unsigned_cabinet` | The same confirmations on `B1` do not contain CAB-RV-08; a rename of a single file and an edit commit ask no confirmation of their own |
| `Save_copy_of_an_edit_session_of_a_cabinet_adds_CAB_RV_09_and_asks_nothing` | Default OQ-5, through the picker and actual platform publisher. A fresh name receives the edited member and CAB-RV-09. Selecting the originating cabinet, a case alias where applicable, a hard-link alias, a second signed cabinet, an unrelated existing file, or a destination created after the picker returned fails without replacement or a success notice. Existing bytes/identities, signed areas and working copy remain; CAB-RV-18 is shown. Inject an unsupported strict rename even for an unused name. Show CAB-RV-19, keep the working copy, and assert that the generic check-then-replace fallback is never called. ZIP's existing overwrite flow still works. The default of OQ-5 is its one implemented choice; another choice would keep these destination tests |

**`CabEditSessionTests`** (Core, WP-W7): `An_edit_session_of_a_cabinet_member_stores_the_format_name_Cab`
(`session.json` has `"ArchiveFormat":"Cab"`);
`Committing_replaces_the_member_in_place_with_its_old_attribute_bits_and_archive_set`
(the commit is one job with one `Replace` change; its input carries no `DosAttributes`; the result has the `attribs`
of the edit-commit rows of §5.3); `Save_copy_saves_the_edited_file_and_writes_no_cabinet` (`CaptureSaveCopy` and
`PublishSaveCopy` write the working file's bytes to the chosen path; no worker is started; the cabinet's bytes are
unchanged); `The_member_digest_does_not_change_when_other_members_do` (`MemberMetadataSha256` before and after a
delete of another file); `A_session_whose_cabinet_changed_is_not_committed` (the existing refusal).

`WindowsArchiveEfsEditTests.A_save_copy_that_replaces_nothing_publishes_into_a_network_folder` (Win, WP-W8; `FILECAT_EDIT_LIVE_SMB`, a folder on a disposable SMB share given as a UNC path): a saved copy of a member is published
into the network folder by a rename relative to the held folder (a leaf name, which a UNC destination needs) and replaces no file (CABW W-02). The Windows lane sets the variable; without it the case skips.

**`CabCreationDialogTests`** (App, WP-W8):

| Method | Asserts |
|---|---|
| `CAB_is_offered_after_RAR5_with_the_extension_cab` | Position in the format box; the entry's text is CAB-D-20; the generated path ends in `.cab` |
| `The_default_is_LZX_with_a_2_MiB_window_at_Normal` | `Selection.Profile` equals `ForCab(Lzx, 21, 2)` |
| `Every_method_window_and_level_gives_its_profile` | LZX with each of the seven windows at both levels; MSZIP at its three levels; Stored: the 18 creation profiles of §5.1 |
| `Choices_follow_UI_TEXT_section_3_with_the_default_first` | The method box holds the entries of CAB-P-08, the window box those of CAB-P-09, and the compression box those of CAB-P-10 for LZX and for MSZIP, each in the order given there, with the first entry selected |
| `Rows_follow_the_method` | The window row is visible for LZX only; the compression row is hidden for Stored; the protection rows are hidden; the text block is CAB-P-03 on Windows and CAB-P-03u on Linux and macOS |
| `The_level_stays_when_the_new_method_offers_it_and_becomes_Normal_otherwise` | The Smaller level of LZX stays level 3 under MSZIP; Fast under MSZIP becomes Normal under LZX |
| `The_window_choice_survives_a_change_of_method_and_back` | 256 KiB chosen, MSZIP, LZX: still 256 KiB |
| `Names_tab_order_and_help_texts_are_those_of_UI_TEXT_section_3` | Labels and accessible names CAB-P-01 and CAB-P-02; Tab order format, method, window, compression, the "What is included" expander, Cancel, Pack (the button order of every FileCat dialog); CAB-P-04 and CAB-P-05 are each the control's tooltip and its `AutomationProperties.HelpText`; Alt+Down and F4 open each box; the focus stays on the method box after a change |
| `Limits_that_the_measured_selection_breaks_show_in_the_problem_line` | After `SetEstimate` with a `PackEstimateResult(Files, Bytes, LargestFile, LargestFileName, Partial, Text)`: `Files` 65,536 shows CAB-OP-01 with {count} = `Files`; `Bytes` of 2,306,867,200 (2,200 MiB) with LZX shows CAB-OP-04 with {size} = `Bytes`, and `Bytes` of 1,992,294,400 (1,900 MiB) shows it for LZX and not for MSZIP or Stored; `LargestFile` 0x7FFF8001 with `LargestFileName` `videos/big.bin` shows CAB-OP-03 with {name} = that name; a `Partial` result above a limit shows that limit; while a line is shown, Pack cannot be confirmed; the same estimate with another format selected shows nothing. `PackEstimate.Measure` over a folder with three files returns their count, their summed bytes, the largest file's length and its path below the selection's folder, and the same `Text` as before; over an empty folder `LargestFileName` is empty |
| `Other_refusals_are_messages_of_the_job` | A selection of empty folders and a name of 256 bytes show nothing in the dialog; the submitted job fails with CAB-OP-09 and with CAB-OP-02 |
| `Pack_onto_an_existing_cabinet_asks_CAB_P_07_and_adds_with_the_Preserve_profile` | The question is CAB-P-07 with {name} the dialog's existing summary of the selection and {archive} the cabinet; the profile given to the review and to the submitted job is `ForCab(Preserve, level: 3)` whatever the dialog chose; the plan has a baseline |
| `A_refused_update_shows_its_text_and_the_dialog_returns_with_CAB_P_06` | Pack onto a cabinet whose target review is refused with CAB-RO-04 and CAB-RO-NEXT attached (the refusal is produced as in `ArchiveTargetUpdateUiTests`): the problem line is "Cannot update this archive: " followed by that text, without the existing password sentence; the dialog shown again has CAB-P-06 in place of CAB-P-03 and its method, window and compression rows disabled |

**`ArchiveDialogViewportTests`** (App, extended in WP-W8): the existing theory
`The_create_dialog_keeps_its_actions_and_last_field_reachable_at_640_by_480` (text sizes 14, 17.5, 21 and 28, that
is 100, 125, 150 and 200 percent) reaches the CAB entry through its loop over the format box. The new theory
`The_CAB_rows_stay_reachable_at_640_by_480`, with the same four sizes, selects CAB and LZX, gives the compression
box focus with the Tab key, and asserts that it is scrolled into the body's viewport, that `AssertChrome` holds, and
that the body does not scroll sideways. Apply the same four scales to the real signature-removal decision, a combined omission decision and expanded action labels. Tab reaches each action, Return and Escape from initial focus both cancel, and the focused button announces the consequence. With `DialogThemeTests`/`ThemeAudit` exercise actual danger foreground/fill and focus in shipped palettes and system high contrast, normally, pointed at and pressed. Include a signed filename with a bidi override and long escaped samples. The literal template keeps its deliberate line breaks and no raw control reaches either the displayed text or accessibility help.

**`CabMemberCommandUiTests`** (App, WP-W8):

| Method | Asserts |
|---|---|
| `F7_inside_a_cabinet_is_unavailable_and_says_why` | The key bar tip, the menu item's tooltip and the help text carry CAB-OP-08 |
| `F5_F6_F2_F8_inside_a_cabinet_reach_the_backend_with_the_Preserve_profile` | Each submitted plan's profile is `ForCab(Preserve, level: 3)` |
| `A_read_only_cabinet_gives_its_reason_on_every_change_command` | For a listed cabinet of `M:SetMszip`: F5 into it, F8 and F2 give CAB-RO-01 followed by CAB-RO-NEXT. A cabinet with only unavailable Quantum data also uses the conditional CAB-RO-NEXT |
| `A_refused_command_shows_the_attached_text` | A command whose review is refused shows "Cannot update this archive: " followed by the attached text; a refusal without one shows the existing `ArchiveWriteMessages.ForUser` text; a ZIP archive that has a second hard link shows the text of `ArchiveWriteMessages.HardLinked` there |

### 5.7 Shared contracts and persisted values

The changes of plan §5.9 to contracts that the ten formats share, and the values of plan §5.10. The capture tests of
`DosAttributes` (the Windows capture, the Unix capture and the working copy of an edit commit) are in §2.16.

**`ArchiveInputAttributesRegressionTests`** (Core, WP-W2; engines are called as in `ArchiveWriterScaleTests`):

| Method | Asserts |
|---|---|
| `Each_engine_of_the_ten_formats_ignores_DosAttributes` | Rows zip-store, zip-deflate, tar, tar-gzip, tar-bzip2, tar-zstd, 7z-copy, 7z-lzma2, rar5-store, rar5-normal, gzip, bzip2, zstd: two rebuilds of the same three inputs, one with `DosAttributes` null and one with 0x27, give identical stage bytes, identical manifests (all three digests) and identical transform receipts |
| `The_five_planners_give_the_same_plan_with_and_without_them` | Equal `Expected.Digest` and output bound |
| `Deterministic_outputs_equal_the_bytes_of_the_baseline` | For zip-store, tar, 7z-copy and rar5-store the stage's SHA-256 equals a value pinned in the test from a run on the baseline commit of plan §2.1 |
| `A_request_prepared_from_a_capture_carries_the_captured_value_to_the_worker` | `ArchiveFileObservation.Input(id)` passes `DosAttributes` on; `ArchiveTransformWire.Prepare` keeps the value of every captured input under its alias; `ReadRequest` in the worker returns it. Two observations that differ only in `DosAttributes` still satisfy `Matches` |

**`ArchiveTransformWireTests`** (Core, extended in WP-W2):

| Method | Asserts |
|---|---|
| `Bad_input_descriptors_refuse_without_exposing_input_or_stage_authority` | New rows: the value 0x28 at offset 66; the value −2 at offset 66; schema byte 3 |
| `The_input_record_is_70_bytes_with_DosAttributes_last` | Schema 4; `i32` at offset 66; −1 for null; 0 and 0x27 round-trip |
| `The_transform_hello_carries_generation_5` | `[1, 0, 5, 0, 2, 0, 0, 0]` and `[2, 0, 5, 0, 2, 0, 0, 0]`; a worker that answers with generation 4 is refused with `ProtocolViolation` |
| `Input_attributes_outside_0x27_are_refused_by_the_constructor` | 0x08, 0x10, 0x40, 0x80, 0x100 and −1 throw; null and every value whose bits lie in 0x27 are accepted |

The processor allowance with the plan's `ExtraCpu` (row N8 of plan §2.4) is asserted by
`CabBudgetTests.The_transform_allowance_adds_ExtraCpu_before_the_cap` (§2.24).

The worker's account (plan §6.3) is asserted by `CabBudgetTests.The_dry_run_charges_the_catalog_figure_the_worker_holds`:
`ArchiveCabBudget.CatalogRetainedBytes` of the assessment equals `StrictCabCatalog.Read(…).RetainedHeapBytes` for `B1`,
`S:structural`, the header-reserve cabinet of `PlanReserveHeader` and `B:files-65535`; an update of `B1` planned with
`MaxWorkerRetainedBytes` minus that figure plus 1 retained bytes is `BudgetExceeded`, and with 1 MiB less than that
room it is planned (W-06).

**`ArchiveWitnessWireTests`** (Core, WP-W3), with scripted workers:

| Method | Asserts |
|---|---|
| `The_record_is_kind_9_with_schema_count_and_44_bytes_per_witness` | `ArchiveControlRecord.FolderWitnesses` is 9. Payload `01 00`, `i32` count, then per witness 32 bytes of SHA-256, an `i64` run length in bytes and two `u16` values for all stored zero fields and incorrect stored zero fields, in that order: 44 bytes per CAB folder. `FolderWitnesses` and `ReadFolderWitnesses` round-trip all four values. Counts 0 and 1,024 are read, the latter in 45,062 bytes. A count of 1,025 or −1, a run length of −1, either witness count outside `0 ≤ incorrect ≤ without ≤ cCFData` on binding to the corresponding features, schema 2, a short payload and a trailing byte are `ProtocolViolation`. In the parent's conversation a run length above the assessed source length, and run lengths that together exceed it, are `ProtocolViolation` too (plan §5.9.2) |
| `A_cabinet_s_assessment_carries_it_exactly_once_after_the_last_member` | The order is `Catalog`, the `Member` records, `FolderWitnesses`, `Completed`. Missing, twice, before the catalog, between two members, and with a count other than the features' CAB folder count: `ProtocolViolation`, and the worker is stopped. A `Refused` frame in its place ends the assessment as it does in place of a member record |
| `Every_other_format_s_conversation_faults_when_it_arrives` | Ten rows, one per format |
| `The_assessment_and_verification_hellos_carry_record_schema_2` | `[1, 0, 2, 0, 0, 0, 0, 0]`, `[1, 0, 2, 0, 3, 0, 0, 0]`, `[2, 0, 2, 0, 1, 0, 0, 0]`, `[2, 0, 2, 0, 3, 0, 0, 0]`; a worker that answers with schema 1 is refused |
| `Witnesses_are_outside_the_manifest_its_digests_the_sidecar_and_the_journal` | Two assessments that differ only in witnesses have equal digests and equal sidecar bytes; the journal text of a CAB job contains no witness |
| `The_ten_formats_are_assessed_and_verified_as_before` | Real children for TAR, ZIP, 7z, RAR5 and gzip: `FolderWitnesses` is null and the existing pipeline assertions hold |
| `Verification_requires_each_required_witness_and_a_checksum_on_every_encoded_block` | A two-folder CAB expectation uses `ForTransform` over the held source, raw output 1 and encoded output 0. A differing raw hash or run length gives CAB-V-01. An encoded `IncorrectZeroChecksums` of 1 gives CAB-V-02. `(BlocksWithoutChecksum, IncorrectZeroChecksums) = (1, 0)` passes when the physical field is the computed zero. The result also requires both independent byte checks. Null proof or either null list, a missing, duplicate or out-of-range index, mismatched raw source map or a raw/encoded overlap gives `InvalidRequest` before worker launch; a zero-folder CAB requires a proof and two empty lists. Each verification failure logs its ID. |
| `The_callers_pass_what_the_plan_requires` (WP-W6; the snapshot row WP-W7) | `ArchiveRetainedTarPipeline` passes the plan's two lists and a scope borrowing the held original and frozen raw source map. All three arguments are null for the other formats. A CAB creation has no original and every output folder is encoded, including the synthesized empty folder. The snapshot caller passes `ForSnapshot` with the retained binding, every witness and an empty encoded list. `B1` prepares. A scripted raw witness mismatch gives CAB-V-01; the held snapshot and stage must also have equal length and whole-file SHA-256. |

The same two failures with real verification workers are asserted by `CabAssessmentPipelineTests` (§2.17):
`Fresh_verification_requires_every_required_witness` (CAB-V-01) and
`Fresh_verification_requires_a_checksum_on_every_block_of_an_encoded_CAB_folder` (CAB-V-02).

**`ArchiveCabCompatibilityTests`** (Core, WP-W7; the first three methods in WP-R3). What a build does with a value it
does not know is tested with a value unknown to this build, since the same code paths serve an older build that
meets `Cab`:

| Method | Asserts |
|---|---|
| `A_location_with_the_session_Cab_or_EmbeddedCabinets_keeps_it_in_JSON` | `"v":"Cab"`, `"v":"EmbeddedCabinets"` survive a round trip |
| `An_unknown_session_name_falls_back_to_the_file_name_and_changes_nothing` | Session "FutureKind" on `x.cab` lists as a cabinet; on `x.bin` the listing fails with "This file is not in an archive format FileCat reads."; the file's bytes and times are unchanged |
| `Locations_written_before_CAB_open_as_before` | Literal JSON of a 7z location with `"v":"SevenZip"` and of a nested location without `"v"` |
| `An_unknown_profile_format_number_is_refused_everywhere_it_is_decoded` | Slot 0 = 11: `InvalidRequest` from `Decode`; a journal line with `"format":11` reads as "Archive transaction facts are unsupported, incomplete or inconsistent; retain all related artifacts for review."; a sidecar with it is not interpreted and not deleted |
| `A_session_record_with_an_unknown_format_name_is_kept_as_unsupported` | `"ArchiveFormat":"Future"`: "This edit-session version or archive profile is not supported. Its working files are kept."; the working files exist afterwards |
| `Numbers_that_must_not_move_have_not_moved` | `ArchiveWriteManifest.Schema` 1; `ArchiveTransactionFacts.SchemaVersion` 5; `EditSessionRecord.CurrentVersion` 2 and `NativeStorageVersion` 3; profile lengths 16 and 52; the worker protocol's versions 1 and 2 and header length 36; `JobKind` has no new member |
| `The_new_values_are_the_planned_ones` | `(int)ArchiveWriteFormat.Cab` 10; `ArchiveControlRecord.FolderWitnesses` 9; the `ArchiveCabMethod` values 0, 1, 3 and 255 with the names `Stored`, `Mszip`, `Lzx`, `Preserve`; schema byte 1 in `ArchiveCabMetadata` and in `ArchiveCabFeatures` |

Each row of plan §5.10 and where it is asserted:

| Row of plan §5.10 | Tests |
|---|---|
| `ArchiveKind` name | The first three methods above; `ArchiveKindCoverageTests` (§2.1); step 1 of the previous-release check |
| `ArchiveWriteFormat` number | `ArchiveWriteFormatCoverageTests` (§2.1); `An_unknown_profile_format_number_is_refused_everywhere_it_is_decoded`; step 2 |
| `ArchiveWriteFormat` name and the profile object | `ArchiveCabProfileTests.The_reflection_JSON_of_a_profile_keeps_the_persisted_names`; `CabEditSessionTests`; `A_session_record_with_an_unknown_format_name_is_kept_as_unsupported`; step 3 |
| Profile version, length and journal fields; `ArchiveCabMethod` | `ArchiveCabProfileTests` (§5.1) |
| Member metadata schema; features schema | `ArchiveCabMetadataTests`, `ArchiveCabFeaturesTests` (§2.17) |
| Manifest, transaction-facts and edit-session versions; `JobKind` | `Numbers_that_must_not_move_have_not_moved` |
| `TransformInput` record schema; transform hello generation | `ArchiveTransformWireTests` |
| Assessment hello record schema; record kind 9 | `ArchiveWitnessWireTests` |
| Trust helper argument and request kind | `CabinetTrustTests` (§2.14) |
| Route evidence IDs | `ArchiveWriteRoutesTests` and `test_manifest_edit_binding.py` (§9) |

**Previous-release check** (a lane, not an xUnit test; run by hand on the three test machines with the newest
published build that has no CAB support, started on a copy of a state folder that the CAB build wrote).
Procedure: the CAB build is started with `--data <folder A>`, where A is a new empty folder; the operator brings
about the state of the step and closes FileCat; A is copied to a new folder B; the older build, unpacked from its
published package into a folder of its own, is started with `--data <folder B>`; the operator reads what the row
names from the screen. The record is one text file for each machine and step, `previous-release-<platform>-step<n>.txt`,
beside the suite records: the two builds' versions and commits, the SHA-256 of every fixture file and of every file
under B's journal and edit-session folders before the older build started and after it closed, and the text that the
older build showed, copied from its window. A step passes when the text is the one of its row and the hashes are
equal. WP-R7 runs step 1,
WP-E2 step 1 for the host listing, WP-W10 all three. The record goes with `CABR-win-x64`, `CABR-linux-x64` and
`CABR-osx-arm64`, with `CABE-tests`, and with `CABW-suites`. It also shows that the downgrade note CAB-REL-02 is
true.

| Step | State written by the CAB build | The older build must |
|---|---|---|
| 1 | A tab and a history entry inside `M:Mszip`, named `x.cab` and named `x.bin` with the session "Cab"; with WP-E2 also a tab inside the host listing of `H:pe-both` (session "EmbeddedCabinets") | Show "This file is not in an archive format FileCat reads." for each; leave every file byte-identical |
| 2 | The journal of a CAB job stopped by ending the worker during "Rebuilding" | List the operation among interrupted operations with the text of plan §5.10; delete no stage, sidecar or journal file |
| 3 | An unfinished F4 edit session of a cabinet member | Show "This edit-session version or archive profile is not supported. Its working files are kept."; keep the working files |

## 6. Fuzzing

### 6.1 Common rules

- **Harness.** The targets are added to `eng/validation/archive-writing/ArchiveFuzzHarness/` in four new files (plan
  §7.4): `CabReadTargets.cs` (`cab-header`, `cab-reader`, `cab-set`, `cab-test`, `cab-inspector`,
  `authenticode-signature`, `cab-trust-answer`), `CabCodecTargets.cs` (`cab-mszip-decoder`, `cab-lzx-decoder`,
  `cab-lzx-tokens`, `cab-lzx-roundtrip`, `cab-mszip-roundtrip`),
  `CabWriteTargets.cs` (`cab-strict-catalog`, `cab-writer`, `cab-plan-assessment`) and `CabHostTargets.cs`
  (`pe-cabinet-locator`, `cfb-msi`, `cab-host-reader`). Each target is a static class with
  `Exercise(ReadOnlySpan<byte>)` returning accepted or refused and `Seeds()`, in the manner of `ZipArchives`; input
  is split with the existing `FuzzReader`. An oracle failure throws `InvalidOperationException` whose text starts
  "CAB oracle: ".
- **Reaching the product's types.** `FileCat.Core` names the harness in `InternalsVisibleTo`, and WP-R7 adds the
  same entry to `FileCat.Archives.csproj` (plan §2.4 row N11, §7.4). A CAB target therefore calls the internal CAB
  types of both assemblies directly. The existing targets keep their binding by reflection. The harness gains no
  project reference.
- **In memory.** Every CAB target runs on files in memory and on memory streams; none writes to disk (plan §7.4).
  The harness compiles the test-side builders of §1.1 as linked source files: `CabMemoryFiles` is its
  `ICabFileAccess` (it serves `OpenRead` and `ListNames` from a virtual directory and records every call),
  `CabTestBlocks` its `ICabBlockSource`, and it implements `ICabSource` over a byte array.
- **Controlled refusals.** Targets of the read, embedded and signature families catch
  `InvalidDataException` and `IOException` from the code under test and return refused. Write-family targets let
  `ArchiveWriteException` reach the harness, which counts it as refused. `authenticode-signature` takes
  `AsnContentException` and `CryptographicException` of `AuthenticodeSignature.Read` as refusals and reports every
  other exception of that call (`EMBEDDED_AND_SIGNATURES.md` §3.1). Every other exception, a hang and a
  memory-limit kill are findings.
- **Limits per input** (archive-writing plan §13.2): at most 1 MiB of input (the harness refuses more); at most
  8 MiB of bytes produced by decoding or generated for encoding, after which a target stops and returns accepted;
  the unit's 1 GiB memory limit and 900 MiB `-rss_limit_mb` as for every target. libFuzzer `-timeout` is 2 seconds
  for `cab-header`, `cab-mszip-decoder`, `cab-lzx-decoder`, `cab-inspector`,
  `authenticode-signature`, `cab-trust-answer`, `pe-cabinet-locator`, `cfb-msi`, `cab-strict-catalog` and
  `cab-plan-assessment`; 10 seconds for `cab-reader`, `cab-set`, `cab-test`, `cab-lzx-tokens`,
  `cab-host-reader` and `cab-mszip-roundtrip`; 60 seconds for `cab-lzx-roundtrip` and `cab-writer`. The 2-second
  limit of the three raw decoder targets is the behavior test of C-CODEC-BLOCK-WORK (plan §6.2).
- **Seeds** are written by the harness command `make-worker-seeds` from the same builders as the unit tests and
  from the committed fixtures, as `.bin` files, at most 256 per target, 1 MiB each and 16 MiB in all. A committed
  cabinet above 1 MiB is not a seed.
- **Dictionaries** are libFuzzer dictionary files written beside the seeds; tokens below are hexadecimal bytes.
- **Names.** No target name ends in `-strict` or `-password`: `StructuredMutation.Run` binds targets with those
  endings by reflection.

Common tokens `T-CAB`: `4D 53 43 46`; `03 01`; `FD FF`, `FE FF`, `FF FF`; flags `01 00`, `02 00`, `03 00`, `04 00`;
`14 00 00 00`; `00 00 10 00`; `typeCompress` `00 00`, `01 00`, `03 0F`, `03 12`, `03 15`, `72 0A`; `attribs`
`20 00`, `80 00`, `A0 00`; block sizes `00 80 00 80`; `43 4B`; `01 00 80 FF 7F`.

### 6.2 Targets

"Blocks as above" is the grammar of `cab-mszip-decoder`. A model is the harness's own code, written from `CODECS.md`
and sharing nothing with the product.

**CAB read family** (gate G-READ; WP-R7)

| Target | Input grammar | Seeds | Extra tokens | Oracle: every property must hold |
|---|---|---|---|---|
| `cab-header` | The bytes of one file | The header and tables (up to the first block) of every single `M:` cabinet; every `B:` and level-H `R:` fixture; `S:structural` | `T-CAB` | `CabHeader.Read` never reads at or beyond its limit (counting source), also when the same bytes sit at offset 512 of a larger buffer, where it gives the same header; kept file entries ≤ `(limit − coffFiles) / 18`; `TableBytes` ≤ the length; `ClassifyHeader` twice gives the same finding; `DamagedRuns` gives one flag per CAB folder, the same twice, and the smallest runs of the CAB folders it does not flag are disjoint and inside the file; `CabNames.Decode` never throws and returns no `\`; when `TryEncode` of a decoded name succeeds, decoding its result gives the same path; for a name that decodes without `invalidUtf8`, `TryRename` to its own decoded path returns the same bytes, `reencoded` false, and a flag under which they decode to that path; a signature area that `CabSignatureLocator.Find` returns lies inside the file and is at most C-SIG-MAX |
| `cab-reader` | The bytes of one cabinet, opened by `CabReader.Open(path, files, ct)` over an in-memory `ICabFileAccess` | Every single `M:` cabinet and every `B:` fixture up to 1 MiB | `T-CAB`; vector 2 of `CODECS.md` §4.6 | Listing twice gives the same rows; each opened member yields exactly `cbFile` bytes or a refusal; reading the first 64 members in entry order and in reverse order gives the same bytes or the same kind of refusal per member; no CAB folder yields more than its block count × 32,768 bytes; the file access is asked for no name that fails `CabNames.IsNeighbourName` |
| `cab-set` | `[count: 2 + b mod 3][start: b mod count][case-sensitive: b mod 2]`, then per file `[name length][name][length u32][bytes]`: a virtual directory behind an in-memory `ICabFileAccess`; the set is opened from file `start` | Sets of two to four cabinets by `CabTestBuilder.BuildSet` (stored, MSZIP, LZX; a split block; all three continuation markers; a previous name that skips a cabinet; a set without its first cabinet) and every `B:set-*` fixture up to 1 MiB | `T-CAB`; `70 61 72 74 32 2E 63 61 62 00` ("part2.cab"); `44 69 73 6B 32 00` | Every name the file access is asked for passes `CabNames.IsNeighbourName`; `ListNames` is called at most once; every neighbour is opened with `followFinalLink` false, each file at most once and at most C-CAB-SET-MAX in all; every file is listed once; when the opened cabinet lists no file although its table has entries, its `Notes` name one file of the directory, and the reader opened on that file names no other; `ArchiveLength` is the sum of the lengths of the cabinets the reader lists, and the opened cabinet's own length for a reader that lists no file; `Rediscover` returns the paths of `VolumePaths` in the same order; the run ends |
| `cab-mszip-decoder` | Blocks `[cbUncomp: 1 + u16 mod 32768][length u16][payload]`, decoded in order by one decoder until the first refusal | The first 20 blocks of CAB folder 0 of `M:Mszip`; the vector of `CODECS.md` §2.4, alone and followed by `00 00`; a stored-fallback block | `43 4B`; `01 00 80 FF 7F`; `03 00` | Output length equals `cbUncomp`; `LastConsumed` is at least 2 and at most the payload length; whenever the decoder accepts a block, the runtime's inflater, given the same history as a stored block followed by the payload bytes 2 to `LastConsumed`, produces the same bytes |
| `cab-lzx-decoder` | `[window: 15 + b mod 7]`, then blocks as above | The first 24 blocks of each CAB folder of `M:Lzx15` to `M:Lzx21`; vectors 1 to 6 of `CODECS.md` §4.6; the hand-built streams of `CabLzxDecoderTests` | `5B 80 80 8D 00 30`; `00 30 30 00`; `01 00 00 00 01 00 00 00 01 00 00 00`; `E8` | Output length; `LastConsumed` ≤ payload length; a second decoder gives the same bytes, the same refusal point and the same `PadPending` |
| `cab-lzx-tokens` | `[window: 15 + b mod 7][header bit][translation size u32]`, then LZX blocks `[type: 1 + b mod 3][size]` whose tokens are `[literal byte]` or `[match: length 2 to 257][R0, R1, R2 or an explicit offset u24]`, with the raw bytes and the three header values for an uncompressed block, and a list of frame sizes `[1 + u16 mod 32768]`. `LzxTestStream` writes the stream with complete codes built from the tokens and cuts it into frames with their checksums | The token lists of vectors 4, 5 and 6 of `CODECS.md` §4.6; one stream per block type; one with an uncompressed block across two frames; one with an odd uncompressed block that ends at a frame's end and is followed by another block; one with `E8` sequences and the header bit set | — | The harness applies the tokens to its model of the window and its own `Untranslate` (`CODECS.md` §3.8). When every token is valid by `CODECS.md` §3.6, the decoder returns the model's bytes frame by frame, and `LastConsumed` equals each payload's length; a padding byte written after an odd uncompressed block at the end of the stream is the one byte not counted. When a token is not valid, the decoder refuses in the frame that holds it |
| `cab-test` | The bytes of one cabinet, given to `CabTester.Run` over an in-memory `ICabFileAccess` | As `cab-reader` | `T-CAB` | `Files` = `Checked` + `DecodedOnly` + `Damaged` + `NotChecked`. Retain at most C-CAB-TEST-LINES member/folder details combined (CAB-T-03, CAB-T-05, CAB-T-15); fixed aggregate/status IDs occur at most once each. For generated cases with known outcomes, CAB-T-09 occurs exactly once when details were dropped and counts them all. A file counted as checked or decoded only reads completely through `CabReader`; two runs give the same report; `CoveredBy` is null for a cabinet without a set flag |
| `cab-inspector` | The bytes of one file, given to `CabInspector.Inspect` as a content source without a local path | The seeds of `cab-header`; `B:set-middle-reserve`; `S:structural` and its variants of `CabInspectorTests` | `T-CAB`; the tokens of `authenticode-signature` | The result is null exactly when the first 26 bytes fail `CabHeader.LooksLikeCabinet`; no exception leaves the call; at most C-CAB-DETAILS-FOLDERS lines for CAB folders and one line that counts the rest; two runs give equal reports; when the field "Signed hash matches the file" holds CAB-S-20 or CAB-S-21, the harness's own hash of the four ranges of `FORMAT.md` A.9 agrees with it; the "Status" value is one of the texts that `EMBEDDED_AND_SIGNATURES.md` §3.5 gives for a source without a local path; `Inspectors.TrustVerifier` stays null |
| `authenticode-signature` | `[mode: b mod 3]`. 0: the rest is a blob for `AuthenticodeSignature.Read`. 1: the rest is a cabinet for `CabHeader.Read`, `CabSignatureLocator.Find`, `Read` on the area and `CabAuthenticodeDigest.Compute`. 2: the rest is a PE certificate table, whose entries reach `Read` as `PeInspector.ReadSignature` passes them | The blob and the cabinet of `S:structural`; `B0`; a certificate table with two entries | `30 82`; `06 09 2A 86 48 86 F7 0D 01 07 02`; `06 0A 2B 06 01 04 01 82 37 02 01 04`; `06 0A 2B 06 01 04 01 82 37 02 01 1C`; `06 09 60 86 48 01 65 03 04 02 01`; `00 00 10 00` | `Read` returns, or throws `AsnContentException` or `CryptographicException`, within the limits; any other exception is a finding; two calls on the same blob leave equal facts; a digest computed in mode 1 equals the harness's own hash of the four ranges; nothing at or after `cbCabinet` is hashed; at most 8 entries of a certificate table are read |

**Embedded family** (gate G-EMB; WP-E2)

| Target | Input grammar | Seeds | Extra tokens | Oracle: every property must hold |
|---|---|---|---|---|
| `pe-cabinet-locator` | The bytes of one file, given to `PeCabinetLocator.Find` with a new `HostBudget` | `H:pe-rcdata`, `H:pe-overlay`, `H:pe-both`, `H:pe-none`, a program file with 65 small cabinets and one with 5,000 places that look like cabinets, each within 1 MiB, and the hostile variants of `PeCabinetLocatorTests` | `4D 5A`; `50 45 00 00`; `0B 02`; `0B 01`; `2E 72 73 72 63`; `0A 00 00 00`; `00 00 00 80`; `4D 53 43 46` | At most C-HOST-CABS entries; each range lies inside the file and begins with a cabinet header that `CabHeader.Read` accepts inside the range without file-table damage; no two entries have the same offset and length; names are unique and end in `.cab`; the source served at most C-HOST-READ bytes; `Cut` is true whenever the budget is exhausted |
| `cfb-msi` | The bytes of one file, given to `CompoundFileReader.Open` with a new `HostBudget`, then `RootStreams`, `OpenStream` and `MsiCabinetIndex.ExternalCabinets` | `H:cfb-v3`, `H:cfb-v4`, `H:cfb-mini`, `H:cfb-fragmented`, `H:msi-built`, `H:msi` | `D0 CF 11 E0 A1 B1 1A E1`; `FE FF`; `FE FF FF FF`; `FF FF FF FF`; `FD FF FF FF`; `84 10 0C 00 00 00 00 00 C0 00 00 00 00 00 00 46`; `40 48`; `23 73 61 6D 70 6C 65 2E 63 61 62` | No read outside the file; each stream reads to exactly its size or refuses, twice with the same result; at most C-CFB-ENTRIES entries are visited; no two streams accepted as cabinets share a starting sector; the chain steps stay within C-HOST-CHAIN-STEPS; `Open` throws `NotAnInstallerPackageException` only for a file that begins with the compound-file signature; `ExternalCabinets` returns null or a list of at most C-MSI-ROWS names, none of which starts with `#` and no two of which are equal without regard to case |
| `cab-host-reader` | `[count: 1 + b mod 3][case-sensitive: b mod 2]`, then per file `[name length][name][length u32][bytes]`: a virtual directory behind the harness's in-memory `ICabFileAccess` (§6.1). The first file is the host; it is opened with `EmbeddedCabinetHostReader.Open(path, files, ct)` | `H:pe-both`; `H:msi` with `FCEXT1.CAB` as its second file; `H:msi-built`; `H:pe-none` | The tokens of the two targets above; `46 43 45 58 54 31 2E 43 41 42` ("FCEXT1.CAB") | `Open` returns or throws `InvalidDataException`; `List` throws `InvalidDataException` exactly when `CabinetCount` is 0 and `Cut` is false, and otherwise yields `CabinetCount` members; at most C-HOST-CABS members; names are unique, end in `.cab` and hold only the characters that `EMBEDDED_AND_SIGNATURES.md` §2.2 and §2.3 allow; `Size` equals `CompressedSize`; each member's stream is seekable and read-only and yields exactly `Size` bytes, the same in sequence and from random offsets; those bytes satisfy `CabHeader.LooksLikeCabinet`, and for every member they begin with a header that `CabHeader.Read` accepts without file-table damage; the file access was asked for the host with `followFinalLink` true and for at most C-MSI-EXTERNAL other names, each with `followFinalLink` false, each a name that passes `CabNames.IsNeighbourName`, and none the host's own name; `ListNames` was called at most once; `VolumePaths` and `Rediscover` begin with the host path |

**Signature check** (gate G-SIG; WP-S1)

| Target | Input grammar | Seeds | Extra tokens | Oracle: every property must hold |
|---|---|---|---|---|
| `cab-trust-answer` | `[situation: b mod 4][outcome: b mod 6][carries a signature: b mod 2][broken reference: b mod 2][line]`; the line is the rest of the input, read as characters | One line for each row of `EMBEDDED_AND_SIGNATURES.md` §3.4, a `notcab` line, and the malformed lines of `CabinetTrustVerifierTests`, each with every situation | `76 31 3B` ("v1;"); `6E 6F 74 63 61 62`; `6E 6F 6E 65`; `38 30 30 42 30 31 30 30`; `3B`; `3A` | `SignatureTrustAnswer.TryParse` never throws. It accepts a line exactly when the harness's own check of the shape of `EMBEDDED_AND_SIGNATURES.md` §3.3 step 5 accepts it: `v1;`, then eight upper-case hexadecimal digits or `notcab`, `;`, eight such digits or `none` (`none` alone after `notcab`), `;`, 16 digits, `:`, 32 digits, and nothing else. For an accepted line, `SignatureTrustAnswer.Format` of the parsed answer is the line itself, and the answer's fields are the harness's own reading of it. `Format` of any answer built from the input's bytes is at most 80 characters and parses back to an equal answer. `CabInspector.TrustStatus` for the situation, for a `SignatureTrustResult` with the outcome and the two results of the parsed answer, and for the two flags equals the harness's own table of §3.4 and §3.5, is one text of `UI_TEXT.md` §5, and for a situation other than `Asked` is the same for every result |

**CAB write family** (gate G-WRITE; WP-W9; `cab-lzx-roundtrip` is written by WP-L4)

| Target | Input grammar | Seeds | Extra tokens | Oracle: every property must hold |
|---|---|---|---|---|
| `cab-strict-catalog` | The bytes of one cabinet | Every single `M:` cabinet up to 1 MiB, `B0`, `B1`, every `R:` fixture, `S:structural` | `T-CAB` | Agreement with `CabRules`: when the header parses without file-table damage, a header finding or a block finding means that `Read` refused with `WireReason` of that rule; without a finding a refusal is `InvalidArchive`, `UnsupportedFeature` or `BudgetExceeded`. On admission: `Revision` is the revision the harness passed and `Length` the input's length; header, tables and records end at `cbCabinet`, and the file ends there or after the signature area; the features are 46 bytes plus 10 for each CAB folder and pass `ArchiveCabFeatures.Validate` with the member count; each witness equals the harness's own hash, run length and count, and the header and table bytes plus the run lengths equal `cbCabinet`; every member's metadata passes `ArchiveCabMetadata.Decode` with its name; `CabReader` lists the same names and sizes in the same order and reads the same SHA-256 per member; the manifest survives the assessment wire's catalog encoding and the witnesses the record of kind 9 |
| `cab-lzx-roundtrip` | `[window: 15 + b mod 7][level: 2 + b mod 2][parser: b mod 3][shape: b mod 6][data]`. The parser is the `CabLzxParse` value `Optimal`, `Greedy` or `Literals`, set through the encoder's `Parse` (`CODECS.md` §5.1). The shape expands the data to at most 1 MiB at level 3 and 2 MiB at level 2: 0 as given; 1 repeated; 2 interleaved with zero runs; 3 with its first part copied again at a distance of the next `u16` × 64; 4 with `E8` and four bytes inserted every 8 to 40 bytes; 5 with the fixed four-frame guard-test configuration (also for the comparison encoder), as units of four frames whose first frame is the data repeated to 32,768 bytes and whose other three frames hold the bytes `61 62` repeated (the layout of the unit test of `CODECS.md` §5.9). One `CabLzxEncoder` serves every input of the process | One per shape and parser, for windows 15, 18, 21 and both levels, from 4 KiB of `Lines`, `Code` and `Random`; the input of the unit test of `CODECS.md` §5.9 with the parser `Literals` | `E8`; `00 00 00 00`; `61 62` | Every frame but the last is 32,768 bytes and their sum is the length; every payload is 1 to C-LZX-FRAME-MAX bytes; the stream begins with the header bit 1 and the size 12,000,000; `CabLzxDecoder` returns the data; `LastConsumed` equals each payload's length, or is one less for the last payload when `PadPending` is true; `FrameGuardCount` is at least 0 and at most the number of units of the input; a second encoding by a new encoder with the same parser is byte-identical and has the same `FrameGuardCount` |
| `cab-mszip-roundtrip` | `[level: 1 + b mod 3][shape: b mod 5, as shapes 0 to 4 above][data]`, expanded to at most 4 MiB | One per shape and level | `43 4B` | Every payload starts with `CK` and is at most C-CAB-BLOCK-MSZIP-W bytes; the runtime's inflater decodes each payload alone to its frame; `CabMszipDecoder` decodes the sequence to the data with `LastConsumed` equal to each payload's length |
| `cab-writer` | `[method][window][level][mode: b mod 5][rest]`. Mode 0: `[count ≤ 8]` members `[name][length u16 mod 2049][payload][attributes: none or a byte within 0x27]` become a new cabinet. Mode 1: `[count ≤ 6]` members and a method byte per CAB folder make a source by `CabTestBuilder`; then `[shape: b mod 14][payload]`: delete one file; rename a file; rename a directory; replace; replace by empty content; add; add an empty file; delete a whole CAB folder; delete a zero-length file; and five requests that must be refused (stale revision, unknown occurrence, unused input, the name `../x`, a name of 256 bytes). Mode 2: a created stage with up to eight byte changes. Mode 3: an update with a raw CAB folder whose stage copy gets one byte changed, with or without a repaired checksum. Mode 4: an update whose encoded CAB folder gets one `csum` set to 0 in the stage | One valid request per mode and shape; sources with a zero-length file in each CAB folder | `T-CAB` | Modes 0 and 1: the real plan, the real transform role and the real fresh verifier in process (`WriterRun.RebuildAndVerify`, extended to pass the plan's `RequiredWitnesses` and `EncodedFolders`); `StrictCabCatalog` of the stage gives the plan's expected manifest; `CabReader` reads exactly the harness's model of names and bytes; the records of every CAB folder that the model leaves unchanged equal the source's; files that are neither renamed nor replaced keep name bytes, attributes, date and time; every encoded block carries its checksum; a request that must be refused and is planned is a finding. Mode 2: whatever the verifier accepts reads as the expected members. Modes 3 and 4: the verifier never accepts |
| `cab-plan-assessment` | `[features length u16][features][member count ≤ 64]`, per member `[name][length u32][SHA-256][metadata length u8][metadata]`, `[witness count]` and per witness `[SHA-256][run length i64][count i32]`, then a request `[shape: b mod 14][payload]` as in `cab-writer` | The assessments of `B1`, `B:empties`, `M:Reserve` and `S:structural` in this form, each with one request per shape | `T-CAB`; `01 00`; `46 43 43 41 42 57 31` | Building the assessment, `ArchiveCabFeatures.Validate`, `ArchiveCabMetadata.Decode` and `ArchiveCabTransformPlan.Create` end in a result or in `ArchiveWriteException`, never in another exception. A forged assessment that `Validate` or `Decode` refuses is refused by `Create`. For a plan: at most C-CAB-FOLDERS-WRITE CAB folders and C-CAB-FILES files; every name at most C-CAB-NAME bytes; a forged run length below 0 or above the source length, and run lengths that together exceed the source length, are refused with `InvalidRequest` (plan §5.5.2 step 1); `OutputBound` between C-CAB-STAGE-MIN and C-CAB-MAX; `RequiredWitnesses` names raw CAB folders only, with the forged hashes; the `DataBytesBound` of a raw CAB folder is its forged run length; the expected manifest survives the sidecar's encoding; a second call gives the same `Expected.Digest` |

**Shared targets.** The shared stateful, protocol and recovery targets (`worker-frames`, `stream-faults`,
`repeated-cancel`, `publication-races`, `journal-state`, `journal-record`, `session-record`, `capture-record`,
`save-copy-intent`, `save-copy-receipt`, `manifest-member`) get no new target. WP-W9 extends their generators (plan
§7.4):

- `worker-frames` builds assessment and verification transcripts with a `FolderWitnesses` record for a CAB profile,
  which the parent must read, and with that record for a TAR profile, which must end in `ProtocolViolation`.
- The transform requests that `worker-frames`, `stream-faults` and `repeated-cancel` build carry `TransformInput`
  records of schema 4. An input's `DosAttributes` is null or a value within 0x27, derived from a byte the generator
  already reads, so that an existing corpus file keeps its meaning.
- `session-record` gains a seed with `"ArchiveFormat":"Cab"` and the profile object of plan §5.10; `manifest-member`
  gains seeds whose metadata is an `ArchiveCabMetadata` record.
- The writer targets of the ten formats (`create-inputs`, `update-changes`, `member-keys`, `verify-output`,
  `standalone-streams`, `sevenzip-writer`, `rar5-writer`, `zip-archives`) set `DosAttributes` on their inputs in the
  same way; their existing oracles then show that the ten engines ignore it.

### 6.3 Registration

| Place | Change | Package |
|---|---|---|
| `Program.cs`: the name lists of `replay-worker` and of the native mode, their `switch` statements, and `make-worker-seeds`; `StructuredMutation.Targets` and its `Exercise` switch | The 18 names. Every `_ =>` arm of those switches and of the type bindings becomes an arm per existing name plus `_ => throw` (plan §2.4 rows E04 to E10) | WP-R7 (the nine read targets), WP-E2 (three), WP-S1 (one), WP-L4 (`cab-lzx-roundtrip`), WP-W9 (the four others). The first of these packages to run on a branch replaces the default arms |
| `Program.cs` `instrument` filter (Core) | Adds the prefixes `FileCat.Core.Inspect.AuthenticodeSignature` and `FileCat.Core.Inspect.CabInspector`; `FileCat.Core.Archives.` already covers `FileCat.Core.Archives.Cab`. Required types gain `FileCat.Core.Archives.Cab.CabHeader`, `…CabRules`, `…CabNames`, `…CabSignatureLocator`, `…CabAuthenticodeDigest`, `FileCat.Core.Inspect.AuthenticodeSignature`, `FileCat.Core.Inspect.CabInspector` (WP-R7); `FileCat.Core.Inspect.SignatureTrustAnswer`, with its prefix (WP-S1); `FileCat.Core.Archives.ArchiveCabTransformPlan`, `…ArchiveCabFeatures`, `…ArchiveCabMetadata` (WP-W9) | as stated |
| `Program.cs` `instrument-tar` filter (Archives) | Adds the prefix `FileCat.Archives.Cab.`. Required types gain `FileCat.Archives.Writing.CabMszipDecoder`, `…CabLzxDecoder`, `…CabFolderDecoder`, `FileCat.Archives.Cab.CabReader`, `…CabSetResolver`, `…CabTester` (WP-R7); `…Cab.PeCabinetLocator`, `…CompoundFileReader`, `…MsiCabinetIndex`, `…EmbeddedCabinetHostReader`, `…HostBudget` (WP-E2); `…Writing.CabLzxEncoder` (WP-L4); `…Writing.StrictCabCatalog`, `…CabMszipEncoder`, `…CabArchiveWriter`, `…CabRewriteEngine` (WP-W9) | as stated |
| `ArchiveFuzzHarness.csproj` | Gains `Compile` items that link the test-side builders of §1.1 from `tests/FileCat.Core.Tests/` (no project reference is added). `cab-trust-answer` exercises `SignatureTrustAnswer` and `CabInspector.TrustStatus`, which are in `FileCat.Core`; nothing of `FileCat.Platform.Windows` is referenced, and the campaign runs on the Linux test machine like every other | — |
| `prepare_fuzz_candidate_guest.py`, `verify_fuzz_candidate_transport.py` `REQUIRED_TYPES` | The same type names | with the rows above |
| `run_fuzz_guest.py`: `--target` choices, the `*.bin` seed class, the timeout lists | The 20 names with the classes of §6.1 | with the target |
| `verify_fuzz_candidate_transport.py` `TARGETS`, `SEED_EXTENSIONS` | One entry per target with its family (`cab-read`, `cab-embedded`, `cab-signature`, `cab-write`) and the production methods its report must name: `cab-header`: `CabHeader::Read(`, `CabRules::ClassifyHeader(`, `CabRules::DamagedRuns(`, `CabNames::Decode(`; `cab-reader`: `CabReader::`, `CabFolderDecoder::ReadBlock(`; `cab-set`: `CabSetResolver::Resolve(`; `cab-mszip-decoder`: `CabMszipDecoder::DecodeBlock(`; `cab-lzx-decoder` and `cab-lzx-tokens`: `CabLzxDecoder::DecodeBlock(`; `cab-test`: `CabTester::Run(`; `cab-inspector`: `CabInspector::Inspect(`, `CabAuthenticodeDigest::Compute(`; `authenticode-signature`: `AuthenticodeSignature::Read(`, `CabAuthenticodeDigest::Compute(`; `pe-cabinet-locator`: `PeCabinetLocator::Find(`; `cfb-msi`: `CompoundFileReader::`, `MsiCabinetIndex::`; `cab-host-reader`: `EmbeddedCabinetHostReader::`; `cab-trust-answer`: `SignatureTrustAnswer::TryParse(`, `SignatureTrustAnswer::Format(`, `CabInspector::TrustStatus(`; `cab-strict-catalog`: `StrictCabCatalog::Read(`, `CabRules::ClassifyBlocks(`; `cab-lzx-roundtrip`: `CabLzxEncoder::Encode(`, `CabLzxDecoder::DecodeBlock(`; `cab-mszip-roundtrip`: `CabMszipEncoder::EncodeFrame(`, `CabMszipDecoder::DecodeBlock(`; `cab-writer`: `ArchiveCabTransformPlan::Create(`, `CabRewriteEngine::Rebuild(`, `StrictCabCatalog::Read(`; `cab-plan-assessment`: `ArchiveCabTransformPlan::Create(`, `ArchiveCabFeatures::Validate(`, `ArchiveCabMetadata::Decode(` | with the target |
| `verify_fuzz_candidate_transport.py` floors | A floor per family replaces the single `FAMILY_FLOOR`: 24 CPU-hours (C-FUZZ-FAMILY) for `cab-read`, `cab-embedded`, `cab-write` and the six existing families; 2 CPU-hours for `cab-signature`, whose one target is `cab-trust-answer` (plan §7.4). `TARGET_FLOOR` stays 2 CPU-hours (C-FUZZ-TARGET). New: every reach counter of the family (§6.5), summed over its sealed runs, is at least 1,000 (C-FUZZ-REACH) | WP-R7 |
| The harness's end-of-run statistics; `run_fuzz_guest.py`; `seal_fuzz_candidate_guest.py` | The statistics gain the object `reach` (counter name to number of inputs); the runner keeps it in the run's result, and the sealer writes it into the run's index, which the verifier reads | WP-R7 |
| `run_fuzz_candidate_campaign_guest.py` `ALLOCATION` (CPU-hours) | `cab-header` 2.5, `cab-reader` 4, `cab-set` 3, `cab-mszip-decoder` 2.5, `cab-lzx-decoder` 3, `cab-lzx-tokens` 4, `cab-test` 2.5, `cab-inspector` 2.5, `authenticode-signature` 2.5 (26.5 for the family); `pe-cabinet-locator` 8.4, `cfb-msi` 8.4, `cab-host-reader` 8.4 (25.2); `cab-trust-answer` 2.3; `cab-strict-catalog` 5, `cab-lzx-roundtrip` 6, `cab-mszip-roundtrip` 2.5, `cab-writer` 8, `cab-plan-assessment` 3.5 (25) | with the target |
| `docs/validation/archive-writing/FUZZ_CAMPAIGN_SETUP.md` | The families and the sentence of plan §8.5 item 13 | WP-R7 |

### 6.4 Campaigns and bookkeeping

Each campaign follows `docs/validation/archive-writing/FUZZ_CAMPAIGN_SETUP.md` on the Linux test machine: a fuzz
image prepared from the exact candidate commit, the canary found and replayed, one short run per target,
`run_fuzz_candidate_campaign_guest.py plan --targets <names> --seed-base <new number>` and `run`, each run sealed by
`seal_fuzz_candidate_guest.py`, the sealed list verified on the host by
`verify_fuzz_candidate_transport.py campaign <commit> <list> <targets>`. The candidate commit is a commit of the
family's stage branch into which `main` was merged (plan §8, conventions); the record names it.

- **CPU-hours** are the sealed units' processor time (`CPUUsageNSec` of the systemd unit, which the sealer writes
  into each run's index and the verifier compares with the floors). Nothing else counts: not wall time, and not a run
  that ended in a finding.
- **Reach.** A campaign meets its floor only when every counter of §6.5 for its family shows at least 1,000 inputs in
  the sealed runs.
- **Record.** Each campaign writes `docs/validation/cab-archive/FUZZ_<evidence ID>.md` with: the candidate commit;
  the image name and seed base; per target the runs, CPU-seconds, executions, final corpus size, slow units and
  findings; per family the total CPU-hours beside its floor and every reach counter beside 1,000; the name and
  SHA-256 of the sealed campaign list and of the final corpus archive; the verifier's output line. The ledger row
  cites that file and its SHA-256.
- **Other platforms** (archive-writing plan §13.6, "Platform release"): the final corpus of each campaign is replayed
  on the macOS and Windows test machines with `run_corpus_replay_unix.sh` and `run_corpus_replay_windows.ps1` and
  checked with `verify_corpus_replay.py`; `run_structured_lanes_unix.sh` and `run_structured_lanes_windows.ps1` run
  the family's targets for 4 CPU-hours on each of the two machines, checked with `verify_structured_lanes.py`. Both
  records go into the same file. The scripts take the new targets without change, because they read the seed and
  corpus folders and `StructuredMutation.Targets`.
- **Findings.** A crash, hang, memory-limit kill or unexpected exception is fixed; its smallest input becomes a seed
  (a file `regression-<short hash>.bin` written by `make-worker-seeds` from a byte array in the target's `Seeds()`)
  and a unit test in the class of the code it reached; the affected target's floor starts again from zero on the
  fixed commit.
- **Later changes.** A change to code that a sealed campaign reached voids that campaign's floor for the targets
  that reach the changed code, until they are repeated on the new commit (plan §7.5; the rule of
  `FUZZ_CAMPAIGN_SETUP.md`); which targets reach a type is read from the campaign's method reports. WP-W9 runs the
  write family's campaign after WP-W6; when WP-W7, WP-W8 or a later package changes code that one of its targets
  reached, that target's floor is repeated (plan §8.4, the stop condition of WP-W9), and gate G-WRITE (a) cites the
  seals of the last such run.

| Evidence | Campaign | Floor |
|---|---|---|
| `CABR-fuzz` (WP-R7) | The nine `cab-read` targets | 24 CPU-hours in the family, at least 2 per target, every `cab-read` counter at least 1,000 |
| `CABE-fuzz` (WP-E2) | The three `cab-embedded` targets | 24 CPU-hours in the family, at least 2 per target, every `cab-embedded` counter at least 1,000 |
| `CABS-fuzz` (WP-S1) | `cab-trust-answer` | 2 CPU-hours |
| WP-L4's ledger row | `cab-lzx-roundtrip` | 2 CPU-hours without a finding |
| `CABW-fuzz` (WP-W9) | The five `cab-write` targets | 24 CPU-hours in the family, at least 2 per target, every `cab-write` counter at least 1,000 |
| `CABW-fuzz-shared` (WP-X1) | The eleven shared targets, with the generators that WP-W9 extended (§6.2), on the commit of WP-X1 | 24 CPU-hours, at least 2 per target, the two shared counters at least 1,000 |
| The fuzz seals of `AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2` and `AWQ-osx-arm64-apfs/r2` (WP-X1) | The families `tar`, `compressed-streams`, `sevenzip`, `rar5`, `zip` and `shared` with their existing allocation, on the integrated behavior-and-tuning candidate (§8 of the main plan) | 24 CPU-hours per family, at least 2 per target |

WP-W9 writes the write-family targets, runs their campaign (`CABW-fuzz`) and extends the generators of the shared
targets; it runs no shared campaign. The campaign of the `shared` family that WP-X1 runs is at once the `shared`
part of the `/r2` records and the seal `CABW-fuzz-shared` of gate G-WRITE (a) (plan §8.4, §9); it shows the two
shared counters.

The in-test mutation suite (`ArchiveFuzzTests`, §3.3) is not part of these floors; gate G-READ (b) needs its CAB rows
to pass on the three platforms, which the suite runs of `CABR-win-x64`, `CABR-linux-x64` and `CABR-osx-arm64` show.

### 6.5 Reach counters

The harness counts, per run, the inputs that reached each condition of plan §7.4. A counter is kept by the harness
from what it built or observed: the tokens and layouts it generated, the results and reports the product returned,
the blocks of an output it parsed. The product has no counting code, with one exception: the encoder's
`FrameGuardCount` (`CODECS.md` §5.1), which the counter `frame-guard` reads.

| Family | Counter | Kept by | An input is counted when |
|---|---|---|---|
| `cab-read` | `lzx-verbatim` | `cab-lzx-tokens` | The stream holds a verbatim block, and every frame up to that block's last frame decoded to the model's bytes |
| `cab-read` | `lzx-aligned` | `cab-lzx-tokens` | The same for an aligned offset block |
| `cab-read` | `lzx-uncompressed-across-frames` | `cab-lzx-tokens` | An uncompressed block whose data crosses a frame boundary decoded to the model's bytes |
| `cab-read` | `lzx-odd-uncompressed-at-frame-end` | `cab-lzx-tokens` | An uncompressed block of odd size ended exactly at a frame's end, another block followed it, and the next frame decoded to the model's bytes |
| `cab-read` | `lzx-e8-changed` | `cab-lzx-tokens` | The decoder returned the model's bytes, and they differ from the model's bytes before its `Untranslate` |
| `cab-read` | `mszip-history` | `cab-mszip-decoder` | The decoder accepted a block that the runtime's inflater refuses when it is given the payload alone, without history |
| `cab-read` | `set-split-joined` | `cab-set` | A member was read to its end whose CAB folder holds a record with `cbUncomp` 0 at the end of one cabinet, by the harness's own walk of the eight-byte record headers |
| `cab-read` | `folder-cache` | `cab-reader` | Two members of one CAB folder were read to their ends in reverse entry order, and the in-memory file served no record of that CAB folder twice |
| `cab-read` | `test-checked`, `test-decoded-only`, `test-damaged` | `cab-test` | The report's `Checked`, `DecodedOnly` or `Damaged` is above 0 |
| `cab-embedded` | `host-resource`, `host-overlay` | `pe-cabinet-locator`, `cab-host-reader` | The list of a program file holds a cabinet whose name does not begin with `overlay-`; one whose name does |
| `cab-embedded` | `host-stream` | `cfb-msi`, `cab-host-reader` | A stream of the package was accepted as a cabinet |
| `cab-embedded` | `host-external` | `cab-host-reader` | A member's bytes equal those of a file that the harness placed beside the host file in its virtual directory |
| `cab-embedded` | `host-budget` | `pe-cabinet-locator`, `cfb-msi` | `HostBudget.Exhausted` is true after the search |
| `cab-write` | `refusal-<member>`, one for each member of `CabRefusal` | `cab-strict-catalog` | `Read` refused and the deciding rule is that member: the first finding of `ClassifyHeader`, else of `ClassifyBlocks`, else `UnusedBlockBytes` for the reason `UnsupportedFeature` and `InvalidArchive` for the reason `InvalidArchive`; a file that the parser refuses counts for `InvalidHeader` |
| `cab-write` | `class-unchanged`, `class-emptied`, `class-touched` | `cab-writer`, `cab-plan-assessment` | A plan was returned whose `Facts` has `RawFolders`, `RemovedFolders` or `ReencodedFolders` above 0 |
| `cab-write` | `rule-7` | `cab-writer`, `cab-plan-assessment` | A plan was returned for a request in which, by the harness's model, a zero-length file is left without its CAB folder: every new file is empty, or a zero-length file survives a CAB folder that the request empties |
| `cab-write` | `frame-guard` | `cab-lzx-roundtrip` | The encoder's `FrameGuardCount` is above 0 after the `Encode` call, and the decoder returned the data |
| `cab-write` | `raw-and-encoded` | `cab-writer` | A stage that the verifier accepted holds at least one raw and one encoded CAB folder |
| `shared` | `record-kind-9` | `worker-frames` | A transcript with a `FolderWitnesses` record was built, and the parent returned an assessment whose `FolderWitnesses` equal what was sent |
| `shared` | `input-schema-4-attributes` | `worker-frames`, `stream-faults` | A request with a `TransformInput` record whose `DosAttributes` is not null was written by `ArchiveTransformWire` and read back by `ReadRequest` with the same value |

`refusal-QuantumUnavailable` is a reach condition of every campaign: FileCat has no Quantum decoder (OQ-1), so every
build can return that rule.

## 7. Interoperability

### 7.1 Corpus R: what FileCat must read

`CabInteropReadTests` (§2.9) and the `read` form of `CabInterop` (§7.4) check the same list; the test runs in every
suite, the runner writes the report `CABR-interop` on each of the three test machines (gate G-READ (c)). Expected
values are the pins. A note and a warning are told apart as plan §5.2.4 does: the report lists them separately.

| Entry | Cabinets | Expected |
|---|---|---|
| R-01 to R-09 | `M:Stored`, `M:Mszip`, `M:Lzx15` to `M:Lzx21` | Every member's name, size and SHA-256; complete listing; no note and no warning |
| R-10, R-11 | `M:Names`, `M:Names1252` | The names of §3.1 as decoded by `FORMAT.md` A.6; note CAB-N-03 for R-11, which contains only two distinct names. R-10 alone has both `dup.txt` entries with the existing duplicate-names warning |
| R-12 to R-14 | `M:EmptyFolder`, `M:OnlyEmpty`, `M:Reserve` | Members and bytes; empty files |
| R-15 to R-17 | `M:SetStored`, `M:SetMszip`, `M:SetLzx`: the first cabinet, and each later cabinet | First cabinet: ten files with their bytes, note CAB-N-01 with the number of cabinets, no warning. Later cabinet: no files, note CAB-N-08 with the first cabinet's name, no warning |
| R-18 | Each set with each later cabinet removed in turn, opened through its first cabinet; each set without its first cabinet, opened through its second | Warning CAB-N-02 whose {reason} is the one for a neighbour that was not found, with the missing cabinet's name, and whose {count} is the number of cabinets found (`FORMAT.md` A.8, "Reason of an incomplete set"). A file whose CAB folder is present from its first block to the file's end reads with its bytes; every other file fails with CAB-E-SET. Without the first cabinet, the second lists the files that start in the cabinets found and its own continuation entries; each file listed from a continuation entry, and every other file of the CAB folder it continues, fails with CAB-E-SET |
| R-19 | The `B:` fixtures of the edge table of §3.2 that a row of §4.2, §4.3 or §4.4 names, as far as their package is merged: at WP-R7 the rows of WP-R1 to WP-R5; `B:rename`, `B:empties`, `B:data-and-empty` and `B:zero-csum-b1` join with WP-W6. A fixture that only the header and classification tests of §2.3 and §2.4 name is not part of the corpus | The outcome that row asserts. `CabFixtures` holds it as data beside the fixture's recipe: for each listed member the SHA-256 of its bytes or the ID of the text its read fails with, and the IDs of the notes and warnings. The row's own test and this entry both read it there, so a fixture's outcome is stated once |
| R-20 | `S:structural` | Members; note CAB-N-06 (the runner composes no write backend, so the note is never CAB-N-06w) |
| R-22 (with G-EMB) | `H:pe-both`, `H:msi` | The cabinets listed; their members and bytes |

`bsdtar` and 7-Zip are run over R-01 to R-14 as a cross-check of the pins (their results are recorded, with the
known differences of EX2-14 and EX5-15, and do not decide the gate): the pins come from `expand.exe`. Under the no-encoder alternative, R-21 and W-16 require replacement, provenance-cleared cases with the same coverage and independent output records (§1.5).

### 7.2 Matrix W: what FileCat writes, against every extractor

The `write` form of `CabInterop` (§7.4) produces the cabinets below on each of the three test machines through the
product's planner and engines and extracts them with every extractor that the machine has. The cabinets of the
Linux and macOS test machines are then extracted on the Windows test machine by the `extract` form, so that every
cabinet meets all five extractors (gate G-WRITE (b)). The runner declares every input with the modification instant
2026-01-15 12:34:56 UTC and the local offset 0, so that no field depends on a machine's time zone. Pass: every member
that the extractor's rules expect is extracted with a SHA-256 equal to FileCat's input, and no other file appears.
The runner compares path names in Unicode NFC after enumerating the extraction folder, because macOS `bsdtar`
can create canonically decomposed names on APFS; it still compares every file's bytes and rejects extra files.

| ID | Cabinet FileCat writes or changes |
|---|---|
| W-01 | Created stored, from the Mix inputs of §3.1 |
| W-02 | Created MSZIP at levels 1, 2, 3 |
| W-03 | Created LZX at each window 15 to 21, level 2 (with `ladder.bin`) |
| W-04 | Created LZX at each window 15 to 21, level 3 |
| W-05 | Created from empty files only (one CAB folder without data) |
| W-06 | Created stored with names: ASCII with directories; `café.txt`, `řeč-日本.txt`, `smile-😀.txt` (flagged UTF-8); a name of 255 bytes |
| W-07 | Created on Windows from files with read-only, hidden, system and archive attributes; on Linux and macOS from a file without write permission |
| W-08 | New files added to `M:Stored`, `M:Mszip`, `M:Lzx16` (one new CAB folder with the method of plan §4.6 rule 4; the others raw) |
| W-09 | A file replaced in an LZX CAB folder of `M:Lzx15`, `M:Lzx18`, `M:Lzx21` (encoded again at the same window, level 3) |
| W-10 | (a) A file deleted from `M:Mszip`; (b) a whole CAB folder deleted; (c) all but one file deleted, which leaves a one-file cabinet; (d) all files deleted, which leaves the 36-byte cabinet |
| W-11 | A file and a directory renamed in `M:Lzx18` (every CAB folder raw) |
| W-12 | `P:reserve-header` (a header reserve of 40 bytes), one file added |
| W-13 | `M:Reserve` with a rename, and with an empty file added (every CAB folder raw) |
| W-14 | `S:structural` with one file added after the consent (the unsigned shape) |
| W-15 | CAB folders without data and files without data: (a) `M:EmptyFolder` with a rename, whose CAB folder without data stays raw between two CAB folders with data; (b) `M:EmptyFolder` with `text.txt` and `after.txt` deleted: one CAB folder without data and two empty files; (c) `B:empties` with `e/data.txt` deleted: the two zero-length files are attached to the last CAB folder (rule 7); (d) `M:OnlyEmpty` with its file deleted: one CAB folder entry and no file, 44 bytes |
| W-17 | The result of an F4 edit commit on `M:Lzx21` (one member replaced by its edited content) |
| W-18 | The largest CAB folders. (a) Created stored from `big.bin` (2,146,959,315 zero bytes) and `marker.txt` (the 45 bytes of I10): 65,520 blocks in a cabinet of 2,147,483,615 bytes, the most that the bound of plan §5.5.2 step 7 admits. (b) A rename in a built cabinet whose MSZIP CAB folder holds one file of 0x7FFF8000 bytes and whose second, stored CAB folder holds `marker.txt`: a CAB folder of the format's largest size is copied raw. Its 65,535 blocks share one payload, hand-assembled by `DeflateTestBits` (a stored deflate block of 2,048 bytes of `Random`, then a fixed-code block that yields 30,720 zero bytes), so that the source is the same on every machine |

| Extractor | Command | Rules the runner applies |
|---|---|---|
| `expand.exe` | `expand.exe -F:* <cabinet> <folder>` | A cabinet with exactly one file: `expand` writes that file under the cabinet's name (EX5-19); the runner requires exactly one file in the folder and compares its bytes with the member's, not its name. A cabinet without files (W-10 (d), W-15 (d)): the expected result is exit code 0 and no file (EX6-2, EX6-3). Of two entries with one name it keeps the first (EX5-15) |
| `extrac32.exe` | `extrac32.exe /Y /A /E /L <folder> <cabinet>` | It ignores the UTF-8 flag (EX5-15): for W-06 only the ASCII-named members are compared by name, and the others are matched by their content hashes. A name whose destination path passes 260 characters is "not applicable" (EX2-14). A cabinet without files: exit code 0 and no file (EX6-2, EX6-3). Of two entries with one name it keeps the last (EX5-15) |
| Explorer's CAB handler | A script host run unelevated: `Shell.Application.NameSpace(<cabinet>)`, then `NameSpace(<folder>).CopyHere(items, 0x614)`; the runner checks that `cabview.dll` is loaded in that process and never uses the `.cab` association | It flattens directories (EX5-15): members are matched by leaf name, and a second file with the same leaf name is expected as `name (1)`. Hidden files are extracted hidden; the runner lists with hidden files included. Expected differences: it shows no item for a cabinet that has a CAB folder without data, alone or beside CAB folders with data (W-05, W-15 (a) and (b); EX5-15, EX2-14). For a cabinet without files it shows no item, which is the expected result (W-10 (d), W-15 (d); EX6-2, EX6-3) |
| `bsdtar` | `tar.exe -xf <cabinet> -C <folder>` (Windows' own `tar.exe`); `bsdtar -xf` on Linux and macOS with a UTF-8 locale | On Windows, names outside the process locale are "not applicable" (EX5-15). Expected differences: a cabinet without files fails with "Truncated CAB header" (W-10 (d); EX6-2) or with "Invalid CAB header" (W-15 (d); EX6-3); a cabinet in which a CAB folder without data is followed by another CAB folder fails with "Invalid CAB header" (W-15 (a); EX5-15, EX2-14). A cabinet whose only CAB folder has no data is extracted (W-05, W-15 (b); EX5-15). Of two entries with one name it keeps the last (EX5-15) |
| 7-Zip | `7z.exe x -y -o<folder> <cabinet>` | Of two entries with one name it keeps the last (EX5-15). A cabinet without files: no file appears (EX6-2 records exit code 0 for the 36-byte cabinet) |

- **Expected differences.** Where a rule above names an expected difference, the cell's result is "expected
  difference" when the extractor does what its experiment recorded, "passed" when it extracts the expected files
  after all, and "failed" when it writes a wrong byte or a file that is not expected. A cell without such a rule is
  "passed" or "failed".
- **Largest CAB folders.** The two cabinets of W-18 are byte-identical on the three machines; the runner compares
  their SHA-256 across the machines, and the Windows test machine's copies are the ones extracted, with a limit of
  60 minutes for each extraction.
- **Across machines.** A cabinet in which FileCat encoded no MSZIP block is byte-identical on the three machines
  (D-W12); for a cabinet with MSZIP blocks that FileCat encoded, the header, the tables and the members' hashes are
  identical. W-07 is compared within each platform only, because its inputs differ by design.
- **Gate G-LZX-3** (`CODECS.md` §7.3) uses the same extractors and rules on the benchmark's corpus cabinets; the
  six cabinets of its per-file layout are one-file cabinets and follow the one-file rule of `expand`. Its cells are
  part of `CABL-G3`.

### 7.3 Oracle lineage

| Oracle | Author | Shares code with | Terms | Version recorded | Use |
|---|---|---|---|---|---|
| `makecab.exe` with `cabinet.dll` (FCI) | Microsoft | The three FDI tools (`cabinet.dll`) | Part of Windows | File version and SHA-256 of both; fixtures and gate runs use the binaries pinned in `CODECS.md` §7.3 and stop with any other | Reference writer: fixtures, size baseline. Black box only |
| `expand.exe`, `extrac32.exe`, Explorer's handler `cabview.dll` (all FDI) | Microsoft | One another and `makecab`: **one** oracle | Part of Windows | File version and SHA-256 of each and of `cabinet.dll` | Reference reader. Black box only |
| `bsdtar` (libarchive) | The libarchive project | Nothing of FileCat's CAB code (`SOURCES.md` §4: its source was not read) | BSD-2-Clause | `tar --version`; SHA-256 of the binary | Independent reader of matrix W; cross-check of corpus R. Black box only |
| 7-Zip | Igor Pavlov | Nothing of FileCat's CAB code (its source was not read) | LGPL with the unRAR restriction | Version line; SHA-256 of the binary | Independent reader of matrix W; cross-check of corpus R. Black box only |
| `WinVerifyTrust` and the catalog functions (`wintrust.dll`) | Microsoft | — | Part of Windows | File version | Reference verdict for signatures. Black box only |
| `signtool.exe` | Microsoft | — | Windows SDK | Kit version | Machine-local signing lane. Black box only |
| Windows Installer automation (`msi.dll`) | Microsoft | — | Part of Windows | File version | Makes the `H:msi` fixture. Black box only |
| The runtime's inflater (`System.IO.Compression`) | The .NET project | Not the vendored inflater that `CabMszipDecoder` drives | MIT | Runtime version | Independent inflate oracle in `CabMszipCodecTests` and two fuzz targets |
| FileCat's `CabReader` | FileCat | The decoders that the strict catalog and the verifier use | MIT | Commit | In writer tests it checks names, order and bytes; it is **not** independent of the decoders, which is why matrix W exists |
| `CabTestBuilder`, `LzxTestStream`, `DeflateTestBits`, and the models of the fuzz targets | FileCat (tests) | No product code | MIT | Commit | Independent writers of fixtures and of fuzz streams |

### 7.4 The runner `eng/validation/cab-archive/CabInterop`

A console project that references `FileCat.Core` and `FileCat.Archives` and links the test builders of §1.1. It never
runs elevated and writes only below the folders given to it. Every form prints its report path and exits non-zero
when a check fails. It deletes an extraction folder as soon as it has compared it. The first three forms are the
commands of plan §8.

| Command | Does |
|---|---|
| `make-fixtures --work <empty folder outside the repository>` | §3.1, on the Windows test machine (WP-F1). It hashes `makecab.exe` and `cabinet.dll` first; when either is not the pinned binary of `CODECS.md` §7.3 it writes no fixture, prints both hashes and exits non-zero |
| `read --work <empty folder outside the repository> --report <report file>` | Corpus R on this machine: takes the committed fixtures from the repository it runs in, builds the `B:`, `S:` and `H:` fixtures into `--work`, lists and reads every entry of §7.1 through `ArchiveProvider`, and compares with the pins |
| `write --work <empty folder outside the repository> --report <report file>` | Matrix W on this machine: writes each cabinet of §7.2 into `--work` through the planner and the engines, each with a folder `<cabinet file name>.expected` that holds the files under their member paths; then extracts each cabinet with every extractor of §7.2 that exists on this machine, each into a new empty folder below `--work` with a 10-minute limit (60 minutes for W-18), and compares by the rules of §7.2. An extractor that is absent is recorded as absent |
| `extract --cabinets <folder of cabinets with their expected-content folders> --work <empty folder outside the repository> --report <report file>` | The extraction half of `write` for W-01 to W-17 cabinets that another machine wrote: the Windows test machine runs it on the cabinets of the Linux and macOS test machines. W-18 is compared across the three write reports by SHA-256 and extracted only from the Windows writer's copies (§7.2) |
| `compare --reports <report files> --report <report file>` | The comparison across machines of §7.2, and the check that every required cell is present |
| `make-msi --work <empty folder outside the repository>` | The installer-package fixture `H:msi` of §3.7, on the Windows test machine (WP-E1) |

Report (JSON, one file per command run): `schema` "filecat-cab-interop/1"; `machine` (the role name only:
"windows-test", "linux-test", "macos-test"); `os` build; `commit`; `tools[]` with `name`, `version`, `sha256`;
`cabinets[]` with `id` (R-… or W-…), `file`, `bytes`, `sha256`, and for a read: `members[]` (`name`, `bytes`,
`sha256`), `notes[]`, `warnings[]`, `result`; for an extraction: `extractions[]` with `tool`, `present`, `applicable`,
`rule` (the experiment ID that explains "not applicable" or an expected difference), `command`, `exitCode`,
`membersExpected`, `membersEqual`, `unexpectedFiles`, `result` ("passed", "failed", "expected difference" or "not
applicable"); and `summary` with the counts of each result. A report with a failed cell, or with a required cell
missing, does not pass its gate. Required cells of matrix W: every row, written on each of the three machines,
extracted by each of the five extractors; the Windows test machine has all five.

## 8. Scripts and probes that change

Rows E11, E12 and E14 of plan §2.4 are complete when WP-W10 has checked this table; the entries that a fuzz campaign
needs are added earlier, by the package that runs the campaign (§6.3).

| Row | Script | Fixed list today | CAB entry |
|---|---|---|---|
| E11 | `eng/validation/archive-writing/macos-vm-worker/Program.cs`, `NativeCapturedDirectories.cs`, `NativeCapturedInputs.cs`, `NativeRecursiveSelection.cs`, `CancellationProbes.cs`; `verify-worker-run.py` | Arrays of the four TAR formats; the verifier requires exactly those four names and 16 workers | None. The probes are an experiment that qualifies no route (their verifier requires `productionBackendQualified` to be false), and CAB adds no VM-worker route. WP-W10 records the row as checked without change |
| E12 | `eng/validation/archive-writing/resume_native_job_oracles.py` | A map from the format names `Tar`, `TarGzip`, `TarBzip2`, `TarZstd`, `SevenZip`, `Rar5` to extensions, applied to every folder `format-*` of an export root; another name ends in a `KeyError` | Before the lookup, a folder whose format name is `Cab` stops the script with "CAB exports are checked by eng/validation/cab-archive/CabInterop". Exported CAB vectors (the folders `format-Cab-mode-0` of the creation and update lanes of `ArchiveCreationWorkflowTests`, and those of `CabNativeJobCases.Export`) need no oracle script: the lanes that write them compare each result with a fresh assessment, and matrix W covers the same kinds of cabinet with the five extractors |
| E12 | `verify-captured-input-oracles.py`, `verify-directory-workflow-oracles.py`, `verify-recursive-selection-oracles.py`, `verify-workflow-tar.py`, `rar5-independent-probe/verify_native_publication.py`, `macos-vm-worker/verify-worker-run.py` | Closed selections: they read only `format-Tar*` or `format-Rar5-*` folders, or assert that a recipe names one of the four TAR formats | None: a CAB export never matches their selection, and a recipe that named `Cab` already fails their assertion |
| E14 | `eng/validation/archive-writing/soak_worker_monitor.sh` | Three shards of test class names | A fourth shard `cab`: `CabWorkerPipelineTests`, `CabAssessmentPipelineTests`, `CabRewriteEngineTests`, `StrictCabCatalogTests` |
| E14 | `prepare_fuzz_candidate_guest.py`, `prepare_fuzz_guest.py` | Required production types per assembly | The types of §6.3 |
| E14 | `run_fuzz_guest.py`, `run_fuzz_candidate_campaign_guest.py`, `seal_fuzz_candidate_guest.py`, `verify_fuzz_candidate_transport.py` | Target names, timeout classes, allocation, one family floor | The targets, families, floors and reach counters of §6.3 |
| E14 | `seal_fuzz_campaign_guest.py`, `verify_fuzz_campaign_transport.py`, `replay_rar5_guest.py`, `replay_sevenzip_guest.py` | The older single-target and single-family scripts | None: CAB campaigns use the candidate scripts and the common corpus replay |
| E13 (WP-W1) | `sevenzip-feasibility/verify_profile_contracts.py` | 60 folders | 79 folders (§5.1) |
| E01, E02 (WP-0A, WP-W1) | `eng/ArchiveReleaseManifest/Program.cs` | A profile for every enum value | WP-0A: `Cab` is skipped. WP-W1: `Cab` is listed with its profile (§9) |
| E16, E17 (WP-X1, WP-X4) | `eng/ArchiveReleaseManifest`, `test_manifest_edit_binding.py` | 9 evidence entries | WP-X1 adds the separate pre-list mode and its fixture. WP-X4 normal generation uses 9 plus one for each approved CAB route, 12 for all three (§9) |
| E15 (WP-R3, reconciled by WP-R7 and WP-X2) | `.github/workflows/ci.yml` | Complementary macOS Core filters and floors | Keep both floors and verify CAB membership per §1.2. |
| Plan §2.3 gap 9 (WP-R7, extended per delivery) | `eng/validation/validate-release-issue-register.py`, `ci.yml`, `release-records.yml` | Both jobs check only 1.0 | Explicit version and candidate gate checks of main §8.5 item 10. Repeat at WP-X2 for writing. |

## 9. Existing tests that pin lists or values

A package changes an existing test only as this table says. Every other test of the ten formats passes unchanged; a
failure outside this table is a stop condition (plan §8).

**Tests that change**

| Test | What it pins today | Package | New expected value |
|---|---|---|---|
| `ArchiveManifestSidecarTests.Scopes` and `Fixture`; `ArchiveOriginEvidenceTests.ProfilesAndFormats` and `Scope` | Every `ArchiveWriteFormat` value, with a version-1 profile except for `Rar5` | WP-0A, WP-W1 | WP-0A: both row sources leave out `Cab`, which has no valid profile yet (10 formats as today). WP-W1: `Cab` is included with `ForCab(Lzx, 21, 2)` (11 formats) |
| `eng/ArchiveReleaseManifest` (the release-manifest tool) | A profile for every enum value: the arm `_ => new(format)` | WP-0A, WP-W1 | WP-0A: the arm `ArchiveWriteFormat.Cab => null`, and a null profile is skipped. The tool runs on every commit between WP-0A and WP-W1, and its `profiles` array holds the ten formats as today. WP-W1: `Cab` gets `ForCab(Lzx, 21, 2)`, the eight version-1 formats are named, and the default arm throws; the array gains the entry of `Cab` with `profileVersion` 2 and `encodedBytes` 52. `test_manifest_edit_binding.py` passes unchanged in both packages |
| `ArchiveWriteProfileV2Tests` | 60 version-2 profiles; helpers private | WP-W1 | `Nonce`, `Manifest`, `Creation` and `Export` become internal for `ArchiveCabProfileTests`. Nothing else changes: `Profiles()` stays `Enumerable.Range(0, 60)`, the three golden vectors and the loop over formats 0 to 8 stay |
| `sevenzip-feasibility/verify_profile_contracts.py` | `len(folders) == 60`; indexes below 42 are 7z, the rest RAR5 | WP-W1 | 79 folders; indexes 60 to 78 are the CAB profiles of §5.1 with the values `[10, 2, level, dictionary, codec, 0, 0, 0, 0, 0, 0, 0, 0]`; the final line says 79 |
| `ArchiveTransformWireTests.Bad_input_descriptors_refuse_without_exposing_input_or_stage_authority` | Eight rows on a 66-byte input record with schema 3 | WP-W2 | The eight rows stay and still refuse (the record is now 70 bytes with schema 4); three rows are added (§5.7). The request header keeps schema 3 and its offsets |
| Tests that write or expect a hello taken from `ArchiveTransformWire.Hello`, `HelloFor`, `ArchiveAssessmentWire.Hello`, `VerificationHello`, `HelloFor` (`ArchiveTransformClientTests`, `ArchiveTransformLifecycleTests`, `ArchiveAssessmentClientTests`, `ArchiveVerificationClientTests`, `ArchiveTargetReviewTests`, `ArchiveTargetUpdateUiTests`, the fuzz harness's `WorkerFrames`) | The constants' bytes | WP-W2, WP-W3 | No source change: they follow the constants, whose bytes become `[1, 0, 5, 0, 2, 0, 0, 0]` and `[2, 0, 5, 0, 2, 0, 0, 0]` (transform, WP-W2) and `[1, 0, 2, 0, 0, 0, 0, 0]`, `[1, 0, 2, 0, 3, 0, 0, 0]`, `[2, 0, 2, 0, 1, 0, 0, 0]`, `[2, 0, 2, 0, 3, 0, 0, 0]` (assessment and verification, WP-W3) |
| `ArchiveFormatTests.Damaged_archives_of_every_format_report_damage_never_other_errors` | Seven fixture names and two generated seeds | WP-R3 | Two more fixtures, `M:Mszip` and `M:Lzx18` (§3.3) |
| `InspectorFuzzTests.Damaged_files_give_reports_with_warnings_never_exceptions` | 17 rows | WP-R6 | 19 rows (§3.3) |
| `ArchiveFuzzTests.Damaged_archives_are_refused_or_listed_never_crashed_on` | 16 rows | WP-R7 | 16 plus the rows of §3.3: 23 after WP-R7 |
| `.github/workflows/ci.yml`, macOS Core jobs | Complementary archive filters, floors 1,000 and 100 | WP-R3, WP-R7, WP-X2 | Add CAB to the complementary filters and require the method membership and applicable outcomes per §1.2. |
| `CabConsumerTests.Before_writing_exists_a_cabinet_is_read_only_with_the_existing_text` (§4.1, written by WP-R3) | A cabinet answers "FileCat cannot write this archive format." while `WriteProfiles` has no entry for `Cab` | WP-W7 | The method is removed with the entry's arrival; `CabProviderWritingTests` asserts the reasons with and without a route (§5.4, §5.6) |
| `ArchiveCreationWorkflowTests.Profiles`, `NativeProfiles` and their theories | Rows from `ArchiveCreationFormat.All`: 14 and 10 | WP-W8 | 15 and 11 rows: `[Cab, 0]` joins by itself. `Create_dialog_dispatches_explicit_formats_and_job_owned_passwords` passes for it unchanged. In the Windows theory `Actual_confined_application_workers_create_from_the_real_format_and_password_dialog`, for `Cab` only: the update plan's profile is `ForCab(Preserve, level: 3)` (the line that expects the creation profile gets this case), and the created cabinet is assessed again with that profile before the update is reviewed and checked. The Linux and macOS theories pass for it unchanged |
| `ArchiveDialogViewportTests.The_create_dialog_keeps_its_actions_and_last_field_reachable_at_640_by_480` | Loops over every format entry | WP-W8 | No source change; the loop reaches CAB. The new theory is in §5.6 |
| `ArchiveEditNativeUiTests`, `ArchiveMemberNativeUiTests`, `ArchiveZipWorkerNativeUiTests` (fixtures that build a platform backend for every entry of `ArchiveCreationFormat.All`) | Nine backends | WP-W8 | Ten backends; no source change, because WP-W7 has added `Cab` to the backend's allowlist before WP-W8 adds the entry |
| `ArchiveWriterScaleTests.Formats`, `Write`, `Read` | Ten engine names; counts `MaxMembers / 10` and `MaxMembers` | WP-W10 | "cab-stored", "cab-mszip", "cab-lzx" (LZX window 15, level 2) are added and measured at 6,553 and 65,535 members; the ten keep 10,000 and 100,000. `Write` and `Read` get a case for each CAB name and for "rar5-normal", and their default arms throw |
| `ArchiveWriteRoutesTests.This_build_lists_exactly_the_owner_s_routes` | 30 routes; one evidence ID per runtime; ten formats composed per runtime | WP-X4, after the owner's recorded decision | Per runtime the ten formats in today's order with the evidence `AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2`, `AWQ-osx-arm64-apfs/r2`, then `Cab` with that runtime's `…/cab` ID on each runtime whose route the decision lists: 33 routes when it lists all three. `Compose` creates the backends in that order, eleven on a runtime with a CAB route. The refusal rows stay, and `Cab` on win-x64 FAT32 is `FileSystemNotQualified` |
| `ArchiveProductionCompositionTests.Ordinary_startup_registers_the_listed_routes_of_this_runtime_and_nothing_else` | The profile of a route is `ForRar5()` or version 1 | WP-X4 | For a `Cab` route the profile is `ForCab(Lzx, 21, 2)` |
| `test_manifest_edit_binding.py` | Three route IDs, one `/full` file each; 9 evidence entries; "3 edit-storage routes listed" | WP-X4 | Require exact validated `…/r2` and each approved `…/cab` bundle and retain three edit-storage routes. This fixture has 9 + approved CAB routes top-level evidence entries. Exercise the content, candidate, package and partial-approval negatives of §2.34; the Windows requalification failure names `AWQ-win-x64-NTFS/r2` |

**Tests that must not change** (each was read for this plan; a need to touch one is a stop condition)

| Test | Why it stays |
|---|---|
| `ArchiveWriteProfileV2Tests.Legacy_profile_bytes_and_json_keys_stay_unchanged_and_cannot_accept_omitted_new_options`, `Independent_fixed_vectors_define_the_complete_v2_option_order`, `Every_truncated_extension_unknown_version_reserved_field_and_json_omission_refuses` | The encodings of the ten formats do not change |
| `ArchiveWriteBoundaryTests.Unknown_profiles_and_ineffective_options_are_refused` | 999 stays undefined |
| `ArchiveTransformWireTests.Bad_header_counts_and_shape_refuse_before_any_following_record_is_read` | The request header is unchanged |
| `ArchiveWorkerSecretTests.Real_worker_pipe_consumes_the_grant_for_its_bound_role_and_exits_without_a_password_receipt` and `tests/FileCat.WorkerProbe/ArchiveSecretProbe.cs` (the literal `[2, 0, 1, 0, role, 0, 0, 0]`) | That hello belongs to the probe's own test protocol; no production hello is compared with it |
| `ArchiveTransactionJournalTests`, `ArchiveSidecarJournalTests`, `ArchiveStageReservationJournalTests`, `ArchiveCreationMetadataTests`, `ArchiveInterruptedRecoveryTests` (schema versions; the literal `"format":1`) | Journals keep their schemas |
| `ArchiveManifestSidecarTests` (the three digests, 160 bytes), `ArchiveOriginEvidenceTests` (the 52-byte vector) | Sidecars keep their bytes |
| `EditSessionRecoveryRecordTests`, `EditSessionVersionTests` | Session records keep their names and versions |
| `ArchiveWriteMessagesTests` | Existing texts and names stay; "cabinet" is asserted in §2.1 |
| `ArchiveNativeJobCases` and its users, `ArchiveJobBackendTests.Profiles`, the `WorkflowProfiles` of `ArchiveCapturedInputsTests`, `ArchiveMemberCommandUiTests.Profiles`, and the fixed lists of TAR formats, standalone formats and password formats in `ArchiveCreationCleanupUiTests`, `ArchiveTargetUpdateUiTests`, `ArchiveStandalonePipelineTests`, `ArchiveStandaloneUiTests`, `ArchiveRetainedCleanupUiTests`, the `UnixArchive…` theories and the `ArchiveAppContainer…` theories | CAB has its own case file and classes; these lists are closed |
| The tests in `ArchiveJobPlanningTests.cs`, a part of the class `ArchiveCapturedInputsTests` (time-precision changes for 7z only); `ArchiveJobPasswordTests` | CAB's time consent is its own part; a cabinet has no password |
| The tests of `ArchiveNativeMoveSources` and of the move lanes of the ten formats | `Remove` with a null `keptByDesign` behaves as today |
| `ArchiveProviderWritingTests.Read_only_archives_explain_the_specific_reason_without_reading_the_archive` | The text for an unwritable kind stays |
| `ArchiveCreationWorkflowTests.Ordinary_composition_only_offers_registered_formats_and_cancel_clears_password_text` (`{ "ZIP" }`), `Every_7z_method_and_filter_maps_to_explicit_effective_options` | Without a composed backend CAB is not offered |
| `ArchiveFormatTests.Every_format_lists_the_same_tree_and_extracts_the_same_bytes`, `Archives_nest_in_both_directions_and_open_by_signature` | Their rows are the SharpCompress fixtures |
| `ArchiveMultipartRarTests`, `ArchiveLegacyRarTests`, `ArchiveDiscoveryWarningTests`, `ArchiveListingRevisionTests` | The `KeepVolumes` change keeps RAR's behavior |
| `InspectorTests`, `InspectorCrossCheckTests` | The moved PKCS #7 reader gives the same PE reports |
| `ShellHostTests` | Kinds 1 to 5 answer as before in the `--serve` mode |
| `ArchiveUpdateTests` (its two `ArchiveTest` jobs), `LiveRateLimitUiTests` | ZIP keeps `ZipTestExecutor` |
| `CommandTests`, `AccessibilityTests.Every_command_is_reachable_from_the_keyboard`, `CommandSearchTests`, `MenuUnavailableReasonTests` | No command and no key is added |
| `ArchiveEfsSpoolTests`, `NestedArchiveTests`, `DragStagingTests`, `FileListExportTests` | The shared read paths are not changed; a note never reaches them |

No existing test pins the Find tooltip, the notice "Select ZIP archives (or open one) to test them.", the command
descriptions and keywords, or the list of selectable columns; the new values are pinned by `FindTooltipTests`,
`CabTestUiTests`, `CabCommandTextTests` and `ListingNotesUiTests` (§2).

## 10. License and provenance records

- **No third-party code or binary enters the repository for CAB.** Every committed CAB fixture is either made by
  FileCat's own test code or made by a Windows tool from FileCat-owned inputs. No file of Windows is committed: not a
  cabinet, not a program, not an installer package that carries vendor code. `THIRD-PARTY-NOTICES.md`, `licenses/`
  and `eng/ArtifactSbom/Program.cs` need no change for FileCat-owned code. `docs/design/cab/SOURCES.md` is the record of the documents used; a package that would need a source
  outside it stops (plan §8).
- **Test-only tools** (`makecab`, `expand`, `extrac32`, Explorer's handler, `bsdtar`, 7-Zip, `signtool`, Windows
  Installer automation) are run as black boxes and never shipped; §7.3 records their lineage. `makecab.exe` and
  `cabinet.dll` are the binaries pinned in `CODECS.md` §7.3, for the fixtures (WP-F1) and for the gate runs (WP-L5);
  with any other binary the package stops and reports the hashes it found.
- **Every fixture has its provenance record** (plan §10.3): `FileCat.Cab.json` for the `makecab` cabinets and the
  installer package, and the README section below. No Quantum fixture enters the repository (OQ-1).
- **`tests/FileCat.Core.Tests/TestData/Archives/README.md`** gains one section, written by the package that commits
  the files (WP-F1 for the single cabinets and the sets, WP-E1 for the installer package, which
  `CabInterop make-msi` builds), with the values of that build filled in:

```text
`FileCat.Cab.*.cab` and `FileCat.CabSet.*.cab` are FileCat-owned cabinet fixtures. Their inputs are generated by
`tests/FileCat.Core.Tests/CabFixtureInputs.cs` (seeded text, x86-like bytes, random bytes, a repeated line, sparse
data and a ladder of repeats; the same bytes on every machine). Windows' `makecab.exe` 5.00, SHA-256
0580E09A7C12F3144FCEF1EEA64067B5BA36A2070D31DB01B697CAC1CA64D369, with `cabinet.dll` 5.00, SHA-256
5A40A149FA96A2788BA281E2E964AC983DE3C6EA931E9DF44B6693F1FAE10EDF, packed them on Windows <build> from the directive
files recorded in `FileCat.Cab.json`, by `eng/validation/cab-archive/CabInterop make-fixtures`. That file pins every
input, every cabinet (length, SHA-256, header and CAB folder fields) and every member (name bytes, size, date,
time, attributes, SHA-256). `expand.exe` <file version> extracted every cabinet to the inputs. The cabinets hold a
local time and are not reproducible byte for byte in another time zone; their pins are what the tests check.

| File | Method | Bytes | SHA-256 |
|---|---|---:|---|
| `FileCat.Cab.Stored.cab` | stored | <n> | <value> |
| … one row per committed cabinet, the sets' cabinets included … |


`FileCat.Cab.Installer.msi` is a Windows Installer database made with Windows' `WindowsInstaller.Installer`
automation (`msi.dll` <file version>) from two tables and one cabinet that FileCat's tests built; `FCEXT1.CAB` is
the cabinet its `Media` table names beside it. The package's stream inventory, recorded in `FileCat.Cab.json`, is
`_Tables`, `_Columns`, `_StringPool`, `_StringData`, `Media`, `File`, `sample.cab`: it contains no vendor code.

Fixtures with signatures, program files and compound files are not committed; the tests build them
(`CabSignedFixture`, `PeTestBuilder`, `CompoundFileTestWriter`).
```

- **`docs/validation/cab-archive/`** holds the ledger, `CORPUS.json`, the route decision record and the run records:
  tool versions and hashes are in each `CabInterop` report and each benchmark report, never only in prose.
- **Sources of test code.** `CabTestBuilder`, `LzxTestStream`, `DeflateTestBits`,
  `PeTestBuilder`, `CompoundFileTestWriter`, `CabSignedFixture` and the models of the fuzz targets are written from
  `FORMAT.md` and `CODECS.md` only. The exclusions of `SOURCES.md` §1 apply to test code as to product code, the two
  RAR 1.5 files of this repository included.

## 11. Requirement tracing

One row per requirement of the planning prompt: its §1 (the owner's decisions OD-1 to OD-8 and the defaults DF-1 to
DF-11, as plan §4.1 and §4.2 record them) and its §8 (the items of plan §4.7, numbered here in its order). The rows
are the requirement rows of the ledger (plan §9): the first column is the row's ID there, and "Status" is the row's
initial status. A row is Passed when its tests pass and its evidence is recorded. "Row WP-…" is that package's
ledger row (commit and test run record). `CABR-<platform>` stands for `CABR-win-x64`, `CABR-linux-x64` and
`CABR-osx-arm64`; "the `…/r2` records" are `AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2` and
`AWQ-osx-arm64-apfs/r2`; "the `…/cab` records" are the same three with `/cab`. Where the last word on a requirement
is a measurement, the fourth column names it. The Quantum rows were removed with OQ-1 on 1 December 2026.

| ID | Requirement | Packages | Tests or measurement | Evidence | Status |
|---|---|---|---|---|---|
| OD-1 | LZX writing with FileCat's own encoder; LZX CAB folders rebuilt as LZX with the same window | WP-L1 to WP-L5, WP-W6, WP-W8 | `CabLzxEncoderTests`, `CabLzxCodeTests`, `CabLzxMatchFinderTests`, `CabRewriteEngineTests.A_touched_CAB_folder_keeps_method_and_window_and_is_decoded_once`, `CabCreationDialogTests` | `CABL-G1` to `CABL-G5`, `CABW-interop` | Planned |
| OD-2 | At least as small as `makecab` at every window on a corpus fixed first | WP-L0, WP-L5 | `CabCorpusTests`; measurement: gates G-LZX-1 and G-LZX-2 of `CabLzxBenchmark` against the pinned reference (payload bytes per window, both layouts, cabinet lengths beside them) | Row WP-L0, `CABL-G1`, `CABL-G2` | Planned |
| OD-3 | Signed cabinets change only after the warning, on every surface; unsigned result; consent bound and never stored | WP-W5 to WP-W8 | `CabSignedChangeTests`, `CabSignedChangeUiTests`, `ArchiveCabTransformPlanTests` (rule 9), `CabRewriteEngineTests.A_signed_source_gives_the_unsigned_shape`, `CabSigntoolLaneTests` | `CABW-suites`, `CABW-interop` (W-14) | Planned |
| OD-4 | Whole sets are read; set members are never changed | WP-R4, WP-W3, WP-W7 | `CabSetTests`, `StrictCabCatalogTests.Every_cabinet_of_a_set_is_refused`, `CabRefusalWordingTests` (CAB-RO-01), `CabNativeJobTests.A_refused_source_ends_the_job_with_its_reason_and_starts_no_transform` | `CABR-interop` (R-15 to R-18), `CABW-suites` | Planned |
| OD-5 | Empty directories: warn and continue; F7 unavailable with its explanation | WP-W5, WP-W7, WP-W8 | `ArchiveCabTransformPlanTests` (D-W09), `CabReviewTests` (CAB-OP-09, CAB-RV-02), `CabNativeJobTests.A_move_into_a_cabinet_removes_the_stored_sources_and_leaves_omitted_directories`, `CabProviderWritingTests`, `CabMemberCommandUiTests` (CAB-OP-08) | `CABW-suites` | Planned |
| OD-6 | Windows attributes kept on Pack; ten formats re-qualified | WP-W2, WP-W5, WP-W7, WP-X1 | `WindowsArchiveAttributeCaptureTests`, `ArchiveTransformWireTests`, `ArchiveInputAttributesRegressionTests`, `CabNativeJobTests.Packed_files_carry_their_attributes` | The `…/r2` records, `AWQ-packages/r2`, `AWQ-manifest/r2`, `CABW-interop` (W-07) | Planned |
| OD-7 | After 1.0; the 1.0 register unchanged | WP-R7, WP-X2 | Version-selected and candidate validator checks of §2.31 on both workflows | Rows WP-R7 and WP-X2 | Planned |
| OD-8 (Quantum) | Quantum decoding from license-clean sources | — | — | The dated decision record | Removed (OQ-1) |
| OD-8 (signatures) | Signature details; Windows verifies, Linux and macOS say "not checked" | WP-R6, WP-S1 | `CabInspectorTests`, `AuthenticodeSignatureTests`, `CabAuthenticodeDigestTests`, `CabInspectorTrustTests`, `CabinetTrustTests`, `CabinetTrustVerifierTests` | `CABR-<platform>`, `CABS-windows`, `CABS-faults`, `CABS-fuzz`, `CABS-review` | Planned |
| OD-8 (embedded) | Cabinets inside `.exe` and `.msi`, read-only | WP-E1, WP-E2 | `PeCabinetLocatorTests`, `CompoundFileReaderTests`, `MsiCabinetIndexTests`, `HostBudgetTests`, `EmbeddedCabinetHostReaderTests` | `CABE-tests`, `CABE-readonly`, `CABE-fuzz`, `CABE-review` | Planned |
| DF-1 | No Quantum reading or writing: a cabinet with a Quantum CAB folder is listed and read-only | WP-R1, WP-R3 | `CabRefusalWordingTests` (CAB-RO-18), `CabReaderTests.A_Quantum_CAB_folder_follows_the_decoder_s_presence` | `CABR-<platform>` | Planned |
| DF-2 | No method conversion | WP-W5, WP-W6, WP-W8 | `ArchiveCabTransformPlanTests` (rules 3 and 4), `CabRewriteEngineTests.A_touched_CAB_folder_keeps_method_and_window_and_is_decoded_once`, `CabCreationDialogTests.Pack_onto_an_existing_cabinet_asks_CAB_P_07_and_adds_with_the_Preserve_profile` | `CABW-suites` | Planned |
| DF-3 | Embedded and nested cabinets never written | WP-E2, WP-W3 | `EmbeddedCabinetWriteRefusalTests`, `EmbeddedCabinetUiTests.Change_commands_are_unavailable_with_CAB_H_08_in_the_host_listing_and_the_nested_reason_inside`, `CabConsumerTests` (nested rows), `StrictCabCatalogTests.The_strict_catalog_admits_only_a_cabinet_that_is_the_whole_file` | `CABE-readonly`, `CABW-suites` | Planned |
| DF-4 | `_A_EXEC` never set, kept where it was | WP-W5, WP-W6 | `ArchiveCabTransformPlanTests.Metadata_of_new_and_replaced_files_follows_the_attribute_and_time_table`, `CabRewriteEngineTests.A_replaced_file_follows_the_attribute_table_of_FORMAT_A_6` | `CABW-suites` | Planned |
| DF-5 | New names as UTF-8 with the flag; 256 bytes refused | WP-R1, WP-W5 | `CabNamesTests`, `ArchiveCabTransformPlanTests` (CAB-OP-02, rule 6 and the rename table) | `CABR-<platform>`, `CABW-suites`, `CABW-interop` (W-06) | Planned |
| DF-6 | No network for signature checks | WP-S1 | `CabinetTrustTests.The_request_carries_the_no_window_no_revocation_and_cache_only_flags`, the root guard rows of `CabinetTrustTests` (§2.14) | `CABS-windows` | Planned |
| DF-7 | Nothing dropped silently | WP-W3, WP-W5, WP-W6 | `StrictCabCatalogTests`, `CabRefusalWordingTests`, `ArchiveCabTransformPlanTests` (CAB-OP-06, rule 9), `CabRewriteEngineTests` (raw CAB folders, header reserve), `cab-writer` | `CABW-suites`, `CABW-fuzz` | Planned |
| DF-8 | Test for CAB without the ZIP executor | WP-R5 | `CabTestCommandTests`, `CabTestUiTests` | `CABR-<platform>` | Planned |
| DF-9 | Reading gate: fuzz floor, corpus, three platforms | WP-R7 | Measurement: the `cab-read` campaign with its reach counters; `CabInteropReadTests`; the suites | `CABR-fuzz`, `CABR-interop`, `CABR-<platform>`, `CABR-review` | Planned |
| DF-10 | MSI member names as they are; no `.msm`, `.msp` | WP-E1, WP-E2 | `MsiCabinetIndexTests`, `EmbeddedCabinetHostReaderTests.An_installer_package_lists_its_streams_and_the_cabinets_beside_it` (note CAB-H-03) | `CABE-tests` | Planned |
| DF-11 | No clean room with copyleft code | Every package | Measurement: the independent review of each stage and extra checks each new file's stated sources against `SOURCES.md` | `CABR-review`, `CABE-review`, `CABS-review`, `CABW-review` | Planned |
| §8-01 | Reading: place of `ArchiveKind.Cab` | WP-0A | `ArchiveKindCoverageTests` | Row WP-0A | Planned |
| §8-02 | Reading: signature rule and extensions | WP-R1, WP-R3 | `CabHeaderTests`, `ArchiveFormatTests.A_cabinet_is_known_by_its_suffix_and_by_its_signature` | `CABR-<platform>` | Planned |
| §8-03 | Reading: names, separators, unsafe names, code pages | WP-R1, WP-R3 | `CabNamesTests`, `CabReaderTests` (unsafe, 1252, UTF-8 rows) | `CABR-<platform>`, `CABR-interop` | Planned |
| §8-04 | Reading: `MemberInfo`, compressed size, implied directories, method and attributes in the listing | WP-R3 | `CabReaderTests.Members_carry_path_size_packed_size_time_and_details`, `ListingNotesTests`, `CabConsumerTests` (panel row) | `CABR-<platform>` | Planned |
| §8-05 | Reading: access model, random access, caching, expansion | WP-R2, WP-R3 | `CabReaderTests` (cursor and cache rows), `CabFolderDecoderTests.The_expansion_rule_stops_a_CAB_folder_after_64_MiB_above_1000_to_1` | `CABR-<platform>` | Planned |
| §8-06 | Reading: damage, partial listings, a cabinet that looks encrypted | WP-R3 | `CabReaderTests` (§4.2) | `CABR-<platform>`, `CABR-fuzz` | Planned |
| §8-07 | Reading: leniency with large blocks | WP-R2, WP-R3 | `CabReaderTests.Blocks_up_to_65535_payload_bytes_are_decoded`, `CabFolderDecoderTests` | `CABR-<platform>` | Planned |
| §8-08 | Reading: sets | WP-R4 | `CabSetTests`, `ArchiveVolumeRediscoveryTests`, `CabSetUiTests` | `CABR-interop`, `CABR-<platform>` | Planned |
| §8-09a | Reading: the text shown while Quantum is not available | WP-R2, WP-R3 | `CabFolderDecoderTests` (CAB-E-QTM-NONE), `CabReaderTests.A_Quantum_CAB_folder_follows_the_decoder_s_presence` | `CABR-<platform>` | Planned |
| §8-09b | Reading: Quantum availability | — | — | The dated decision record | Removed (OQ-1) |
| §8-10 | Reading: extraction metadata | WP-R3 | `CabConsumerTests.Copying_members_out_gives_bytes_and_times_and_applies_no_attribute` | `CABR-<platform>` | Planned |
| §8-11 | Reading: every consumer of the read API | WP-R3 | `CabConsumerTests`, `CabBrowsingUiTests`, `CabEfsTests`, `ListingNotesTests` (§4.1) | `CABR-<platform>` | Planned |
| §8-12 | Reading: Test | WP-R5 | `CabTestCommandTests`, `CabTestUiTests` | `CABR-<platform>` | Planned |
| §8-13 | Reading: details view | WP-R6 | `CabInspectorTests` | `CABR-<platform>` | Planned |
| §8-14 | Reading: release gate and reader bounds | WP-R7 | Measurement: the `cab-read` campaign; `CabHeaderTests` (allocation), `CabReaderTests` (cancellation, memory, cache) | `CABR-fuzz`, `CABR-review` | Planned |
| §8-15 | Embedded: location, session string, persistence, older builds | WP-E2 | `EmbeddedCabinetHostReaderTests`, `EmbeddedCabinetUiTests.A_restored_tab_reopens_the_host_listing_and_a_member`, `ArchiveCabCompatibilityTests`; measurement: step 1 of the previous-release check of §5.7 | `CABE-tests` | Planned |
| §8-16 | Embedded: no write capability | WP-E2, WP-W3 | `EmbeddedCabinetWriteRefusalTests`; the strict catalog's part: `StrictCabCatalogTests.The_strict_catalog_admits_only_a_cabinet_that_is_the_whole_file` | `CABE-readonly`, `CABW-suites` | Planned |
| §8-17 | Embedded: reading the bytes | WP-E1, WP-E2 | `CompoundFileReaderTests`, `EmbeddedCabinetHostReaderTests` (spool and elevated rows) | `CABE-tests` | Planned |
| §8-18 | Embedded: entry points | WP-E2 | `EmbeddedCabinetUiTests` | `CABE-tests` | Planned |
| §8-19 | Embedded: EXE discovery | WP-E1 | `PeCabinetLocatorTests`, `HostBudgetTests`, `CabLocalLaneTests.An_IExpress_package_lists_its_cabinet_and_reads_its_files`; `pe-cabinet-locator` | `CABE-tests`, `CABE-fuzz` | Planned |
| §8-20 | Embedded: MSI discovery | WP-E1, WP-E2 | `CompoundFileReaderTests`, `MsiCabinetIndexTests`; `cfb-msi`, `cab-host-reader` | `CABE-tests`, `CABE-fuzz` | Planned |
| §8-21 | Signatures: detection and parsing | WP-R1, WP-R6 | `CabSignatureLocatorTests`, `AuthenticodeSignatureTests`; `authenticode-signature` | `CABR-<platform>`, `CABR-fuzz` | Planned |
| §8-22 | Signatures: Windows verification | WP-S1 | `CabinetTrustTests`, `CabinetTrustVerifierTests`; `cab-trust-answer` | `CABS-windows`, `CABS-faults`, `CABS-fuzz` | Planned |
| §8-23 | Signatures: which cabinets, when | WP-S1 | `CabInspectorTrustTests.Nested_embedded_and_network_cabinets_ask_nothing` and its other never-asked rows | `CABS-windows`, `CABS-faults` | Planned |
| §8-24 | Signatures: states shown | WP-R6, WP-S1 | `CabInspectorTests`, `CabInspectorTrustTests.Each_row_of_the_table_after_a_Windows_check_gives_its_status` | `CABR-<platform>`, `CABS-windows` | Planned |
| §8-25 | Signatures: FileCat's own digest | WP-R6 | `CabAuthenticodeDigestTests` | `CABR-<platform>` | Planned |
| §8-26 | Signatures: fixtures | WP-R6, WP-S1 | `CabSignedFixture` in the classes above; `CabSigntoolLaneTests` | `CABS-windows` | Planned |
| §8-27 | Writing: format value, profile, options | WP-0A, WP-W1 | `ArchiveWriteFormatCoverageTests`, `ArchiveCabProfileTests` | Row WP-W1 | Planned |
| §8-28 | Writing: `WriteProfiles` entry; mixed methods | WP-W3, WP-W7 | `StrictCabCatalogTests.The_catalog_reports_the_requested_profile`, `CabProviderWritingTests` | `CABW-suites` | Planned |
| §8-29 | Writing: Pack defaults | WP-W8 | `CabCreationDialogTests` | `CABW-suites` | Planned |
| §8-30 | Writing: strict catalog decision table | WP-W3 | `StrictCabCatalogTests`, `CabRefusalWordingTests`; `cab-strict-catalog` | `CABW-suites`, `CABW-fuzz` | Planned |
| §8-31 | Writing: expected manifest and proof of raw copy | WP-W3, WP-W6 | `ArchiveCabMetadataTests`, `ArchiveCabFeaturesTests`, `ArchiveWitnessWireTests`, `CabAssessmentPipelineTests`, `CabRewriteEngineTests.Raw_CAB_folders_are_byte_identical_and_their_witnesses_match` | `CABW-suites` | Planned |
| §8-32 | Writing: transform rules, output header | WP-W4, WP-W5, WP-W6 | `ArchiveCabTransformPlanTests` (§5.3), `CabRewriteEngineTests`, `CabArchiveWriterTests` | `CABW-interop`, `CABW-suites` | Planned |
| §8-33 | Writing: directory inputs and move completion | WP-W5, WP-W7 | `ArchiveCabTransformPlanTests.Directories_with_files_are_implicit_and_empty_ones_are_omitted`, `CabNativeJobTests` (the two move rows), `CabReviewTests` | `CABW-suites` | Planned |
| §8-34 | Writing: refusal words | WP-W3, WP-W7 | `CabRefusalWordingTests` (§5.4), `CabProviderWritingTests` | `CABW-suites` | Planned |
| §8-35 | Writing: limits checked before work | WP-W5, WP-W8 | `ArchiveCabTransformPlanTests` (§5.5), `CabCreationDialogTests.Limits_that_the_measured_selection_breaks_show_in_the_problem_line` | `CABW-suites` | Planned |
| §8-36 | Writing: metadata on Pack and add | WP-W2, WP-W5 | `ArchiveCabTransformPlanTests.Metadata_of_new_and_replaced_files_follows_the_attribute_and_time_table`, `WindowsArchiveAttributeCaptureTests`, `ArchiveInputAttributesCaptureTests` | `CABW-suites`, the `…/r2` records | Planned |
| §8-37 | Writing: budgets, scale test | WP-W1, WP-W5, WP-W10 | `CabBudgetTests`, `ArchiveCabTransformPlanTests.OutputBound_follows_its_formula` and `ExtraCpu_counts_only_LZX_encoding`, `CabBudgetTests.The_transform_allowance_adds_ExtraCpu_before_the_cap`, `ArchiveWriterScaleTests`; measurement WP-W10-M1 | `CABW-budgets`, `CABW-scale` | Planned |
| §8-38 | Writing: determinism | WP-L4, WP-W6, WP-W10 | `CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms`, `CabRewriteEngineTests.Stored_and_LZX_results_are_identical_on_every_platform`; measurement: the comparison across machines of §7.2 | `CABW-interop`, `CABW-suites` | Planned |
| §8-39 | Writing: edit sessions, Save copy | WP-W7, WP-W8 | `CabEditSessionTests`, `CabSignedChangeUiTests` (`F4_commit_on_a_signed_cabinet_warns_first_and_asks_in_the_job`, `Save_copy_of_an_edit_session_of_a_cabinet_adds_CAB_RV_09_and_asks_nothing`) | `CABW-suites`, `CABW-interop` (W-17) | Planned |
| §8-40 | Writing: code placement | WP-W3 | `CabWorkerPlacementTests` | `CABW-suites` | Planned |
| §8-41a | Codecs: MSZIP, LZX, checksum, corpus | WP-R1, WP-R2, WP-W4, WP-L0 to WP-L5 | `CabChecksumTests`, `CabMszipCodecTests`, `CabLzxDecoderTests`, `CabLzxEncoderTests`, `CabCorpusTests` | `CABR-<platform>`, `CABL-G1` to `CABL-G5` | Planned |
| §8-41b | Codecs: Quantum | — | — | The dated decision record | Removed (OQ-1) |
| §8-42 | Compatibility: persisted and wire versions | WP-0A, WP-W1 to WP-W3, WP-W7 | `ArchiveCabCompatibilityTests`, `ArchiveTransformWireTests`, `ArchiveWitnessWireTests`, `ArchiveCabProfileTests`; measurement: the previous-release check of §5.7 | `CABR-<platform>`, `CABW-suites` | Planned |
| §8-43 | Compatibility: shared contracts, re-qualification | WP-W2, WP-W3, WP-X1 | `ArchiveInputAttributesRegressionTests`, `ArchiveWitnessWireTests`, `ArchiveVolumeRediscoveryTests`, `ListingNotesTests`; measurement: the repeated campaigns of §6.4 and the package route lanes | The `…/r2` records, `AWQ-packages/r2`, `AWQ-manifest/r2` | Planned |
| §8-44 | Compatibility: route evidence, release manifest | WP-W10, WP-X1, WP-X4 | `ArchiveWriteRoutesTests`, `ArchiveProductionCompositionTests`, `test_manifest_edit_binding.py` | The `…/cab` records, pre-list `AWQ-manifest/r2`, `ROUTE_DECISION.md` with the owner's line and ROUTE-FINAL with `AWQ-manifest/final` | Planned |
| §8-45 | Compatibility: CI | WP-R3, WP-R7, WP-X2 | Measurement: the archive job's population check on the commits of WP-R7 and of WP-X2 | `CABR-osx-arm64`, row WP-X2 | Planned |
| §8-46 | Compatibility: disable switch | WP-R3, WP-R5, WP-E2, WP-W7 | D-X05 patch rehearsal covers `ArchiveFormats.Open` with forced/persisted, nested and embedded kinds, Test/Info/Viewer/host dispatch and unavailable new writes; confirm ZIP/TAR and recovery still work. Normal builds keep the existing detection and route tests. | `CABR-<platform>`, `CABW-suites` | Planned |
| §8-47 | Compatibility: staging and release | WP-R7, WP-E2, WP-S1, WP-X4 | Measurement: every gate of a stage is Passed in the ledger, with its evidence, before the stage's branch is merged (D-X08) | Every gate's evidence | Planned |
| §8-48 | Compatibility: drafted documents, release-register validator | WP-R7, WP-E2, WP-S1, WP-X2, WP-X3 | Measurement: the reviews compare the committed documents with plan §8.5; the validator runs of §2.31; `FindTooltipTests`, `CabTestUiTests`, `CabCommandTextTests` for the texts | `CABR-review`, `CABE-review`, `CABS-review`, `CABW-review`, row WP-X2 | Planned |
