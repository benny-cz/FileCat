# FileCat CAB archive support: implementation planning prompt

You are working in the live FileCat repository. FileCat is the owner's cross-platform file manager for Windows, Linux
and macOS, built on .NET and Avalonia. The owner is a security-minded power user who wants FileCat to be the best file
manager for technical users on all three platforms. Correctness, depth and safety matter more to the owner than speed
of delivery.

FileCat already reads ZIP (through its own provider), the TAR family, 7z, RAR, single compressed streams and ISO/UDF
images. It writes ten archive formats through a hardened pipeline: strict admission of existing archives, rebuilds in
confined workers, fresh verification in a separate process, transactional publication with crash recovery,
coverage-guided fuzzing, and a per-platform list of qualified routes. The owner now asks for Microsoft Cabinet (CAB)
support that works like those formats and stays MIT-compatible.

Your job is an **implementation-ready plan** for that request. Implementation-ready means: the engineer or agent who
implements it makes no design decisions, does no format research and does not hunt for integration points. They
build, test and record evidence, package by package, following the plan. Section 2 defines that standard, and how to
report a part that cannot meet it yet. This is a planning task: do not implement the feature.

Three words need care, in this prompt and in the plan. A **cabinet** is a CAB file. A **CAB folder** is CAB's
compression unit: a group of files compressed together as one stream. A **directory** is a path segment in a file
name. Always write "CAB folder" for the second, because FileCat also has ordinary folders and a Create folder command
(F7).

## 1. The request and the owner's decisions

The request, as the owner wrote it:

> CAB archives read/write support - similar to existing implementation of other archives MIT license compatible

On 23 November 2026 the owner settled the following questions. Treat them as decided, record each in the plan with its
date, and don't ask again. If one of them turns out to be impossible or unsafe, say so in your report instead of
working around it.

1. **LZX writing ships in the first writing release.** CAB writing is released only together with a new FileCat-owned
   (MIT) LZX encoder. FileCat creates stored, MSZIP and LZX cabinets. When a change touches an LZX CAB folder, FileCat
   rebuilds that CAB folder as LZX with the same window size. Plan the encoder as a first-class work package with its
   own qualification. The independent RAR5 encoder is the precedent for the process, not for the quality bar.
2. **The LZX encoder matches or beats `makecab`.** At its best compression level, FileCat's LZX output is at least as
   small as the output of Windows' `makecab` with LZX at the same window size. The plan defines a FileCat-owned corpus
   (text, x86 code built from this repository, already-compressed data, highly repetitive data, and sparse data),
   measures the corpus total at every window size from 15 to 21, and reports the per-file results as well. Faster
   levels may exist, each with its own measured targets for size, speed and memory. The plan names the techniques that
   reach the bar. To keep the comparison fair, fix the corpus recipes, hashes and weighting before the encoder is
   tuned, with inputs that span several frames at every window size. Hold the input bytes, file order, CAB folder
   boundaries, metadata, checksum and reserve policies identical on both sides, and pin the `makecab` version and every
   directive. Each window size must pass on its own. Report compressed payload bytes separately from the complete
   cabinet length, so that packaging differences cannot count as encoder improvement. Define how per-file results are
   measured for a solid corpus; don't invent a per-file compressed size inside a shared CAB folder.
3. **A signed cabinet may be changed after a warning.** A change to an Authenticode-signed cabinet is allowed only
   after an explicit, danger-styled warning in the job's review, and without that consent nothing changes. This covers
   every operation whose result replaces a signed cabinet or derives from one: F5, F6, F2 and F8 inside it, an F4 edit
   commit, and Save copy. The plan lists every such surface and where the warning appears on each. The rebuilt cabinet
   has no signature at all, not a stale or broken one; by default it has the unsigned shape that Windows' own unsigned
   cabinets have (no reserve, the reserve flag clear, the stated size equal to the file length), unless EX7 shows that
   signing tools need something else. Write the warning so that the user knows what they will notice: programs that
   require the signature, Windows among them, reject the changed file. Consent binds to the reviewed baseline and its
   signature state: a queued job, a rebase or an F4 commit against a cabinet whose signature state has changed asks
   again, and consent is never stored as a standing permission. This is a deliberate exception to "nothing is dropped
   silently": it is allowed because it is not silent.
4. **Multi-cabinet sets: read whole sets, write single cabinets.** FileCat browses and extracts whole sets, including
   files that continue from one cabinet into the next. It writes only single-cabinet files. A cabinet with either set
   flag is a member of a set, whether or not its other cabinets are present, and FileCat refuses any change to it,
   with a reason.
5. **Empty directories: warn, then continue.** A CAB file cannot store an empty directory. When Pack or an add would
   leave empty directories out, the review lists them and says that they will not be stored, and the job continues
   after the user confirms. F7 inside a cabinet is unavailable, and its explanation says that a CAB file can't hold an
   empty folder.
6. **Windows attributes are kept.** When FileCat packs files on Windows, the cabinet records their read-only, hidden,
   system and archive attributes. The captured inputs and the transform wire carry no attributes today
   (`ArchiveTransformInput` holds Unix permission bits, a modification time and a local clock offset), so this changes a
   contract that every format shares, and the plan includes re-qualifying the ten shipped formats (§8).
7. **Release target: after 1.0.** CAB support is a feature for a release after 1.0. The 1.0 release register stays as
   it is.
8. **Three extras are in scope:**
   - **Quantum decoding**, through a decoder whose sources are license-clean (§7).
   - **Signature details**: who signed a cabinet and whether the signature is valid. Windows checks this natively; on
     Linux and macOS FileCat shows the signature as "not checked".
   - **Cabinets inside other files**: cabinets embedded in self-extracting `.exe` files and in `.msi` installers,
     opened read-only.

**Defaults for questions the owner has not answered.** These are the prompt author's choices, not the owner's. Apply
them unless the evidence shows that one is impossible or harmful. If you depart from one, record the reason in the
decision register and put the question to the owner at the end of your report. Either way, write the plan for the
default as §2 requires.

- **Quantum.** FileCat writes no Quantum data. A change that would re-encode a Quantum CAB folder is refused with a
  reason. Changes that leave every surviving Quantum CAB folder byte for byte as it is (renaming files, or deleting a
  whole Quantum CAB folder together with its files and data) are allowed only when the Quantum decoder is qualified,
  because strict admission decodes every payload. Without a qualified decoder, a cabinet that contains Quantum CAB
  folders is read-only, with a reason.
- **No method conversion.** An existing CAB folder keeps its method and parameters.
- **Never written:** cabinets inside `.exe` and `.msi` files, and cabinets nested in other archives. This holds by
  construction, not by a check that could be bypassed (§8).
- **No network** for signature checks, unless the user explicitly asks for an online check and the plan offers one.
- **Nothing dropped silently.** Reserve data, data after the cabinet, bytes that belong to no file, unknown flags and
  unknown attributes are each preserved exactly, or the change is refused with a reason. The exceptions are the
  signature (decision 3) and empty directories (decision 5), and both are shown to the user first.
- **`_A_EXEC`.** FileCat never sets this attribute on a new file. A file that a change leaves untouched keeps it
  exactly. A replaced file takes the new file's attributes and keeps the old entry's `_A_EXEC` bit.
- **New names.** FileCat writes a non-ASCII name as standard UTF-8 with the `_A_NAME_IS_UTF` flag set, and refuses a
  name whose encoded form is 256 bytes or longer (§6).
- **Test.** CAB gets the Test command through a path that does not depend on ZIP. TAR, 7z and RAR do not gain Test in
  this work, but the path must allow them to join later.
- **Reading release gate.** CAB reading ships only after the reader and every decoder reach a coverage-guided fuzzing
  floor equal to one family floor of the archive-writing plan (§13.6), together with the interoperability corpus and
  runs on all three platforms.
- **MSI member names** are the File-table keys on every platform, unless a license-clean source for reading the MSI
  tables is pinned (§7). `.msm` and `.msp` files are out of scope.
- **No clean room that involves copyleft code.** A clean-room route in which someone reads GPL or LGPL code needs the
  owner's decision (§7).

## 2. The standard: what an implementation-ready plan contains

The plan and its appendices must contain everything below. "Decide" means that the plan states one answer and the
reason for it. Normative text contains no open options, no "TBD", "consider", "for example", "where appropriate",
"should probably" or "the implementer may choose". If something cannot be decided yet (a native fact that needs a
machine you don't have), the plan gives the default the implementer applies, the evidence that would change it, and
exactly what changes in that case.

A gate may postpone running a fully specified acceptance check; it cannot substitute for a missing source, algorithm
or design. If permitted evidence is insufficient to specify a required feature, mark its dependent packages Blocked,
state the unresolved research or design, and do not call the whole request implementation-ready. Independently
complete packages may proceed, with their safe fallback behavior specified in full. Implementation defects are fixed
against the plan. If meeting a gate requires a design change not specified by the plan, stop the affected package for
a plan revision; the implementer does not choose another design or weaken the gate.

For every choice that waits on the owner (a default in §1, or a question you raise), write every work package,
string, test and gate for the default. Mark each item that changes under the alternative, and give the alternative's
complete delta in one place, so that the implementer can start before the owner answers.

1. **Decision register.** Every product and design decision with an ID, the decision, the reason, its source or
   evidence, and what depends on it. It covers at least every item listed in §8.
2. **Byte-level format appendix.** Every structure FileCat reads or writes: the CAB header with its optional fields,
   the CAB folder entries, the file entries, the data blocks, the MSZIP and LZX framing inside data blocks, the
   checksum and the signature area; and the parts of PE resources, PE overlay data, compound files ([MS-CFB]) and MSI
   that FileCat parses. For each field: offset, size, byte order, meaning, legal range, the reader's validation rule,
   the value the writer emits, and the source.
3. **Codec specifications** for MSZIP, LZX and Quantum decoding and for MSZIP and LZX encoding. Each gives the
   bitstream format with citations, the algorithm as precise pseudocode, the state carried across data blocks and
   across CAB folders, the parameters and their legal ranges, memory use, cancellation points, error conditions, the
   worst-case expansion of a data block (derived, and tested against the limits in §6), and test vectors (input, and
   expected output or expected refusal). The LZX encoder specification also gives the match finder, the parsing
   strategy, block splitting, Huffman code construction with its length limits, when aligned-offset blocks and E8
   translation are used, the compression levels, whether output is deterministic, and how it meets decision 2.
4. **Constants table.** Every limit, budget, size, threshold and default, with its value and unit, its source (a
   specification section, a fact from §6, an experiment ID from §4, or a decision ID), the code that enforces it, and
   the test that pins it.
5. **Code changes at file and member level.** Every new file with its path, namespace and types. Every new or changed
   type and member, with its signature. Every project file change, and which project depends on which. Find the seams
   by searching for every member of `ArchiveWriteFormat` and of `ArchiveKind`, for `ForRar5` and `ForSevenZip`, for
   `Enum.GetValues` over either enum, for `Schemes.Archive`, and for format allowlists written as `is (... or ...)`.
   List each hit with its file and symbol at your baseline, and the exact change. Every `switch` or `if` chain over
   either enum that has a default branch gets an explicit CAB branch, because several default branches today would
   silently route CAB to TAR code (§5 names the known ones). Add one test per enum that fails when any value reaches a
   default branch.
6. **Persisted and wire formats.** State every version this work touches, old and new: the profile version and its
   encoding, `ArchiveWriteManifest.Schema`, the transform request and input schemas, the assessment hello, the worker
   protocol and its hello bytes, journal and sidecar record schemas, and the edit-session record; and what the release
   manifest tool will report for profiles and record schemas. Give the exact encodings and the compatibility rules.
   Never change the encoded length of an existing version. Enum member names are persisted (edit sessions store
   `ArchiveWriteFormat` by name, `Location.Session` stores `ArchiveKind` by name, journals store the profile by number),
   so fix the new names now and only append values. Specify, and plan a test for, what the previous release does with
   a CAB journal, edit session or restored tab written by the new build.
7. **Error and refusal catalog.** Every condition that the reader, the strict catalog, the writer, the fresh verifier,
   embedded discovery, the signature service and the parent can report. For each: where it is detected; the exception
   type, the `ArchiveWriteReason` (or the read-side equivalent) and any detail code (§8 says how a worker refusal can
   carry CAB-specific words); the exact text the user sees; the log text; where it appears; and the test that triggers
   it.
8. **User interface specification.** Every new or changed command, menu item, dialog, field, option, default,
   tooltip, review text, warning, Details-column text, inspector field, operation-center line, progress phase and
   screen-reader announcement. Give each user-visible string an ID, its surface, its placeholders and its maximum
   length, and give keyboard access, accessible names, and the layout at the archive-writing plan's minimum window
   size. Reuse existing patterns and name them; the danger-styled button, for one, is `DialogButton(..., IsDanger:
   true)` in `src/FileCat.App/ViewModels/DialogContracts.cs`.
9. **Behavior tables.** For each operation (list, view, extract, Test, Find, drag-out, Pack, F5, F6, F2, F8, F7, F4
   commit, Save copy), against each cabinet condition that matters (stored, MSZIP, LZX and Quantum CAB folders; with
   and without checksums; signed; member of a set; reserve fields; unknown flags or attributes; names with and without
   the UTF-8 flag; duplicate names; bytes that belong to no file; overlapping files; data after the cabinet; zero
   files; embedded; nested), the exact outcome.
10. **Test catalog.** Every test by project, class and method name, with its fixture, inputs, steps, assertions,
    expected result, the requirement it proves, and the platforms it runs on. Name test classes so that the CI
    partitions place them correctly, and state any change to the partition filters (§5). Give fixture recipes with
    the exact commands, directive files, inputs and SHA-256 values, under the provenance rules of §7. Say which tests
    are Windows-only native tests and how they behave elsewhere; a skipped test is not evidence.
11. **Fuzzing specification.** Each new target's name, input shape, seed-generation script, oracle, instrumentation
    filter and required-type entries in the harness, its family and CPU-hour floor, and the replay and structured-lane
    scripts it joins. Include the gate that releases CAB reading (§1 defaults).
12. **Interoperability matrix.** Each cabinet variant FileCat writes, against each external extractor; and each
    variant an external tool writes, against FileCat. Exact commands, and the pass criterion: identical extracted
    bytes. Windows' own engine (FDI, through `expand`, `extrac32` and Explorer's CAB Folder handler) is the reference,
    because other readers accept data blocks that FDI rejects (§6). Record each oracle's implementation lineage.
    Oracles that share code count as one, and an oracle that shares code with a FileCat component is not independent
    for that component (bsdtar, for one, if FileCat ports libarchive's decoder).
13. **Release mechanics.** Staging (what ships first). CAB routes get their own evidence IDs below each platform's
    (in the style of `AWQ-win-x64-NTFS/cab`), the way the edit-storage routes got `.../edit`, so that the release
    manifest refuses a candidate that never ran CAB qualification. The re-qualification of the ten shipped formats that
    CAB's shared changes require (§8). Package route rows for CAB on every payload. A drafted CAB route decision record
    for the owner to sign, modelled on `docs/validation/archive-writing/RELEASE_ROUTE_DECISION.md`. Changes to the
    release manifest tool, CI, and the license records of §7. The disable switch. And drafted text for every document
    that changes (§8).
14. **Work packages.** Ordered, with stable IDs and dependencies. Each has the checklist of code changes (from item 5),
    its tests (from item 10), the commands that build and run them (following the project's test-runner conventions),
    the evidence to record, the definition of done, and the stop conditions that send the implementer back to the
    owner. Each states the checkout's commit rules (a branch, staging only one's own files, the pull-request and CI
    rules) and points to the project's test-machine and process-cleanup rules. Size each package so that one session
    can finish it.
15. **Validation ledger.** Requirement ID, package, tests and evidence, with the statuses Planned, Passed, Failed,
    Blocked and Not applicable, in a file the plan names (default `docs/validation/cab-archive/IMPLEMENTATION_STATUS.md`)
    with its columns defined.

Length is not a constraint: when in doubt, specify. Give algorithms as pseudocode and layouts as tables, and don't
write production code in the plan. Shared mechanisms (the transaction and recovery protocol, the worker boundary, the
fuzzing gates) are defined in the archive-writing plan, `docs/design/FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md`.
Refer to them instead of copying them, but always state exactly how CAB plugs in: which types, which calls, which
values. "Follow §7 of the archive-writing plan" alone is not enough.

Parts of that plan are stale. Its status line still says that no new writer is enabled, and its release staging
predates the route decision. Where it is stale, name the record that governs: `RELEASE_ROUTE_DECISION.md`,
`REMAINING_WORK_LEDGER.md` or `IMPLEMENTATION_STATUS.md` under `docs/validation/archive-writing/`, or the code at your
baseline. List every deliberate CAB departure from an archive-writing invariant or decision, with its reason and its
scope, so that the exception cannot spread to the other ten formats. At least these, all in the archive-writing plan:
INV-06, INV-07 and its §1.3 (signed containers; decision 3 here); its §8.4 and D12 (re-encoding solid CAB folders;
decision 1 here); and its §9.3 (backslash separators; §6 here).

## 3. Ground rules

**Deliverables.** Write the plan files named in §10. Don't commit or push them; the owner reviews the plan first.
Don't edit any other document: draft the changes to existing documents inside the plan.

**You may, without asking:**
- read anything in the repository, build it, and run focused existing tests;
- fetch public documentation, and the source of projects §7 permits;
- read CAB, EXE and MSI files under `C:\Windows` and `C:\Program Files` (read only, in place);
- run Windows' own tools (`makecab`, `expand`, `extrac32`, `iexpress`, `signtool`, `msidb`) on disposable data in a
  scratch folder outside the repository;
- write throwaway probe code in that scratch folder (a checksum routine checked against `makecab` output, a header
  dump of a signed cabinet, a probe that calls `cabinet.dll`). It is never committed; the plan records its results and
  how to reproduce them;
- create MSI test databases in that scratch folder with Windows' own `WindowsInstaller.Installer` automation;
- sign a scratch cabinet with `signtool`'s digest-signing flow (`/dg`, then `/di`), with a key that exists only in
  memory, if EX7 needs a signed cabinet of your own.

**Don't:**
- change production code, install tools or change system settings;
- run anything elevated: this project works unelevated, and nothing here needs administrator rights;
- create or import certificates or keys in any certificate store (`New-SelfSignedCertificate`, `MakeCert -ss`, and
  `signtool /f` with a PFX file, which may persist a key container, are all out);
- look into user profile folders: the plan and its tests contain no machine-specific paths or account names;
- copy into the repository any file you didn't make, Microsoft binaries in particular, because FileCat has no right
  to redistribute them;
- open the source code of the projects §7 excludes;
- reuse or imitate the LGPL code in this repository for CAB. `src/FileCat.Archives.Rar15` and
  `tests/FileCat.Core.Tests/Rar15TestEncoder.cs` are ports of XADMaster, including its prefix-code and bit-reader code,
  which are exactly the building blocks a CAB decoder needs. Reuse permissively licensed FileCat code only.

Record the branch, HEAD and working-tree state when you start. Other sessions commit to this checkout, so leave
changes you didn't make alone. The map in §5 and the facts in §6 were checked on 23 November 2026 at `3069448f8`, on
this machine (Windows 11, build 26320); revalidate them against your checkout.

**Evidence.** Say for each statement whether it comes from the source, a primary specification, your own experiment
(by its §4 ID), a fact this prompt reports (§6), the documentation of another implementation, or whether it is a
decision or an unverified assumption. Cite repository paths and symbols against your baseline commit, and primary
sources beside claims about formats. A test that exists is not evidence that a behavior passes until it has run.

**Decisions.** The design choices inside these constraints are yours. Make every decision and give the reason. Ask
the owner only about a product choice that would change the plan materially and that §1 does not settle; even then,
write the plan for a stated default (§2) and put the question at the end of your report.

**Machines and tests.** Planning needs neither the remote test machines nor a full test run. Write the native checks
as gates in the plan. The project's memory notes, which Claude Code loads automatically in this repository, describe
the test machines, the test-runner conventions and their pitfalls; follow them when you write gates and commands. The
notes also hold credentials, account names, host details and personal paths. Never copy any of those into the plan:
refer to machines by their role, and restate as a plan requirement any rule a gate needs from the notes (for example,
that App tests run at medium integrity).

**Subagents.** Use them where parallel research or review clearly pays, and remember that they cost tokens. Give every
subagent the source rules of §7 and the rules of this section in its brief, because a subagent that opens excluded
source code contaminates the plan's provenance.

## 4. Settle these facts during planning

Some facts can be settled on this Windows machine now; settle them, so that the implementer does not have to. Several
were already observed while this prompt was written (§6); re-run those as confirmation, because the scripts used then
are not kept. Give each experiment its ID, and record its command, tool version, inputs and observed result in the
experiments appendix (§10). Keep binary outputs out of the repository. Spend minutes per experiment, not hours; if one
would take hours, make it a gate with a default and the evidence that would change it.

- **EX1. Tool inventory.** The Windows build, and the versions of `makecab`, `expand`, `extrac32`, `cabinet.dll`,
  `iexpress`, `msiexec`, `signtool`, `msidb`, Python, bsdtar and 7-Zip.
- **EX2. How `makecab` writes cabinets.** Build cabinets from a FileCat-owned corpus (text, binary, incompressible
  data, zero-length files, a CAB folder of only empty files, non-ASCII names, long names, deep paths, and duplicate
  names if `makecab` accepts them) with no compression (`/D Compress=OFF`), MSZIP, and LZX at every window from 15 to
  21. Record the header fields and flags, the `typeCompress` values, how files are split into CAB folders, the order of
  file entries, data block sizes, whether checksums are written, attribute bits, how names are stored, and whether the
  date and time are local or UTC (compare with the source files' times).
- **EX3. The checksum.** Implement the algorithm (§6) from its description in a scratch script, and confirm that it
  reproduces every checksum in the EX2 cabinets, including cabinets whose data block reserve is not a multiple of four
  bytes long.
- **EX4. MSZIP history.** Confirm that `makecab`'s MSZIP output refers back across data blocks, so that a reader needs
  the history. Then build, with a scratch script, a cabinet whose MSZIP blocks are independent, and confirm that
  `expand`, `extrac32` and the CAB Folder handler extract it to identical bytes. This settles whether FileCat's writer
  may emit independent blocks.
- **EX5. Limits not yet settled.** The largest compressed LZX data block that FDI accepts (the SDK says 32,768 plus
  6,144 bytes), and how `makecab` and `expand` behave at the file-count, file-size, CAB folder and cabinet limits, with
  generated or sparse inputs where that keeps the run short.
- **EX6. An empty cabinet.** Build a cabinet with zero files (with a scratch script if `makecab` refuses) and record
  whether `expand`, `extrac32` and the CAB Folder handler accept it. This decides what deleting the last file does.
- **EX7. Signatures.** Confirm the signed-cabinet layout (§6) on Windows' own signed cabinets, read in place and
  checked without network access. Record which of them Windows verifies through the embedded signature and which
  through a catalog. With the digest-signing flow (§3), find out whether `signtool` signs a cabinet that has no
  reserve, and what it writes; this decides the shape of a rebuilt cabinet under decision 3.
- **EX8. IExpress.** Build a small package with `iexpress` from a directive (SED) file in the scratch folder (an
  earlier attempt with `/N /Q` exited with code 1, so find out why), and record where and how the cabinet is stored in
  the `.exe`: the expected answer, still unconfirmed, is an RCDATA resource named `CABINET`.
- **EX9. MSI.** Create an `.msi` with an embedded cabinet in the scratch folder, inspect it, and record the stream
  names, how the Media table refers to the cabinet, how external cabinets are referred to, and what is needed to
  resolve member names. Record which facts come from which source (§7 on MSI internals).
- **EX10. Quantum fixtures.** Look for a license-clean source of Quantum cabinets. No Windows tool writes Quantum
  (§6). If none exists, the plan records the gap and what the Quantum decoder can be tested against.

## 5. Where things are (a map to verify, not a specification)

| Concern | Starting points |
|---|---|
| Read formats | `src/FileCat.Archives/ArchiveFormats.cs` (`ArchiveKind`, `ByName`, `BySignature`, `Open`, `Describe`, `IMemberReader`, `MemberInfo`, `IVolumeStreams`) and `ArchiveProvider.cs`. RAR is the precedent for solid cursors (`Rar/RarReader.cs`); its volumes are found by sibling names (`Rar/RarVolumes.cs`), and `ArchiveIndex` already re-checks each retained volume's token and identity, but its discovery-set re-enumeration is RAR-specific (`KeepVolumes`, `VerifyVolumePaths`). FileCat has no CAB reader today: `.cab` appears only in an icon mapping (`src/FileCat.App/Services/IconProvider.cs`) and a carving signature (`src/FileCat.Recovery/ContentSignature.cs`). |
| Locations and forced formats | `ArchiveProvider.ForFile` puts a forced format's `ArchiveKind` name into `Location.Session`, which is serialized with tabs and journals. It is parsed when the index is built (`ArchiveProvider.cs`), in `TryGetWriteTarget` (`ArchiveProvider.Writing.cs`), in `ArchiveProvider.Passwords.cs` and in `MainViewModel.ArchiveRead.cs`. Ctrl+PgDn opens a file by signature in `MainViewModel.Tools.cs` (`BySignature`, then `ForFile`). `TryGetWriteTarget` makes any local container whose session names a kind in `WriteProfiles` a write target at the container's path, and `GetCapabilities` grants transfer, create-directory, delete, rename and edit capabilities from that. |
| Read integration in the app | `src/FileCat.App/ViewModels/MainViewModel.ArchiveRead.cs`; the read rules of ADR-07 (nested archives, open by signature, damage reports, unsafe names, Mark-of-the-Web). Find every other consumer of `ArchiveFormats.Open`, `IMemberReader`, `ArchiveKind` and `MemberInfo` (Find, quick view, the viewer, drag-out, Unpack and others) and state CAB's behavior in each. |
| Details and data model | `MemberInfo` has no attributes, method or CAB folder. The Details column shows the details text of `ArchiveMemberTag` (`ArchiveProvider.cs`). The inspector chain (`src/FileCat.Core/Inspect/Inspection.cs`) lives in Core, which cannot reference `FileCat.Archives`. |
| Test command | ZIP only: `TestArchives` in `src/FileCat.App/ViewModels/MainViewModel.Archives.cs`, and `ZipTestExecutor`, created by Core's `Executors` for `JobKind.ArchiveTest`. |
| Write contracts | `src/FileCat.Core/Archives/ArchiveWriteContracts.cs` (`ArchiveWriteFormat` with explicit wire values, the next free one being 10; `ArchiveWriteProfile`, which accepts version 2 only for 7z and RAR5; `ArchiveMemberKey`; the `ArchiveWritePolicy` ceilings and `ValidateName`, which calls `ArchivePaths.Problem` and refuses any backslash), `ArchiveWriteOptions.cs`, `ArchiveWriteProfileEncoding.cs` (fixed encoded lengths per version, hashed into requests, sidecars and journals), `ArchiveWriteMessages.cs`, `ArchiveWriteManifest.cs` (member metadata up to 1 MiB each, features up to `ArchiveWritePolicy.MaxDataFrameBytes`), and `ArchiveWriteRoutes.cs` with `ArchiveRouteEvidence.cs`. Adding a route to `Qualified` is a reviewed release decision of the owner; see `docs/validation/archive-writing/RELEASE_ROUTE_DECISION.md`. |
| Worker boundary and budgets | A worker refusal crosses the process boundary as one four-byte `ArchiveWriteReason` (`ArchiveAssessmentClient`, `ArchiveTransformClient`, `ArchiveTransformWorker`), and `ArchiveWriteMessages.ForUser` turns `UnsupportedFeature` into one generic sentence. Budgets are per-format formulas: the source IO multiplier and CPU allowance in `ArchiveAssessmentClient`, the source and input pass counts in `ArchiveTransformClient`, and the output bound and minimum output length in `ArchiveTransformWire`. |
| Per-format seams | Search as §2 item 5 says. Known default branches that would misroute CAB: `ArchiveCapturedInputs` (`_ => ArchiveTarTransformPlan.CreateCaptured`), `ArchiveVerificationClient` (the final `else` calls `ArchiveTarFeatures.Validate`), the pass counts in `ArchiveTransformClient`, `ArchiveFormats.Open` (`_ => new DiscImageReader`) and `Describe`, the names in `ArchiveWriteMessages`, and the profile list in `eng/ArchiveReleaseManifest/Program.cs`. `ArchiveWorkflowReview` reports time-precision changes only for 7z. Other seams include `ArchiveProvider.Writing.cs` (`WriteProfiles`), `ArchiveProvider.Editing.cs`, `ArchiveAssessmentWire.cs`, `ArchiveStandalone.cs`, `ZipProvider.cs`, `ArchiveJobPassword.cs`, `ArchiveJournaledSnapshotPreparation.cs`, `Rar5SemanticCatalog.cs`, `src/FileCat.Core/Edit/EditSessions.cs` (`MemberMetadataSha256`), the fuzz harness and many tests. |
| Worker engines | `src/FileCat.Archives/Writing/`: `ArchiveAssessmentWorker.cs`, `ArchiveTransformWorker.cs`, `ArchiveWriterProfileAdapter.cs`; the strict catalogs (`StrictZipCatalog.cs`, `StrictTarCatalog.cs`, `StrictSevenZipCatalog.cs`, `StrictRar5Catalog.cs`); the rewrite engines (`ZipRewriteEngine.cs` copies unchanged members raw; `SevenZipRewriteEngine.cs`, `Rar5RewriteEngine.cs`); the independent RAR5 encoder (`Rar5Encoder.cs`, `Rar5ArchiveWriter.cs`, `Rar5ArchiveAssembler.cs`); the strict streams (`StrictDeflateStream.cs`, `CompleteDeflateWriteStream.cs`). `src/FileCat.Archives.Writing/FileCat.Archives.Writing.csproj` builds the worker from linked files: its wildcard `Writing/*.cs` pulls every file placed in that folder into the worker, and it references the vendored SharpCompress build (which holds the inflater) as a whole. |
| App write integration | `src/FileCat.App/Views/ArchiveCreationDialog.cs` (formats and method choices), `ViewModels/MainViewModel.ArchiveEdits.cs`, `ViewModels/MainViewModel.ArchiveMemberCommands.cs`, `Services/AppServices.cs` (composition), `Services/ArchiveCleanupReview.cs`. |
| Names and text | `src/FileCat.Core/Content/TextDecoding.cs` picks the ANSI and OEM code pages from the current culture. `ZipProvider` can take a named encoding through `Location.Session`, but nothing in the app passes one today. The ZIP worker profile accepts non-ASCII names only with the UTF-8 flag (`docs/validation/archive-writing/ZIP_WORKER_PROFILE_DESIGN.md`). |
| Inspection and signatures | `src/FileCat.Core/Inspect/PeInspector.cs` and `PeInspector.Extras.cs`: bounded PE parsing, resources (read up to 64 KiB each), overlay data, and a PKCS #7 reader built on `System.Formats.Asn1`. It reports an Authenticode signature as present and not verified, and compares the signed hash with the file's own, but only for files up to 128 MiB. The PKCS #7 reader is private and fed from the PE certificate table, so CAB needs it refactored. FileCat calls no Windows trust API today. |
| Tests, fuzzing and CI | `tests/FileCat.Core.Tests/ArchiveFormatTests.cs`, `ArchiveFuzzTests.cs`, `ArchiveWriteRoutesTests.cs`, `ArchiveWriteProfileV2Tests.cs`, `ArchiveTransformWireTests.cs`, and the tests that iterate every format (`ArchiveManifestSidecarTests.cs`, `ArchiveOriginEvidenceTests.cs`); app tests such as `ArchiveCreationWorkflowTests.cs` (with the package route rows) and `ArchiveProductionCompositionTests.cs`; `ArchiveWriterScaleTests`, which runs every engine at 100,000 members; the fixture provenance rules in `tests/FileCat.Core.Tests/TestData/Archives/README.md`; the fuzz harness in `eng/validation/archive-writing/ArchiveFuzzHarness/` (`Program.cs` lists the instrumented assemblies, the required types and the replay targets) with its seed and oracle scripts beside it; `docs/validation/archive-writing/FUZZ_CAMPAIGN_SETUP.md` (a product change repeats the fuzz families whose code it reaches); `docs/validation/archive-writing/PACKAGE_ROUTE_TESTS.md`; the release manifest tool in `eng/ArchiveReleaseManifest`; `.github/workflows/ci.yml`, which partitions the Core tests by name filters (on macOS, `SevenZip`, `Rar` and `ArchivePassword` run in their own job). |
| License records | `THIRD-PARTY-NOTICES.md`; `licenses/` (for example `licenses/rardecode/README.md`); the per-project license and copyright text in `eng/ArtifactSbom/Program.cs`; `src/ThirdParty/SharpCompress/THIRD-PARTY-CHANGES.md` and `licenses/sharpcompress/COMPONENTS.md`; `licenses/dependencies/index.json`. |
| Build rules | `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props`: the target framework, analyzers, warnings, locked restore and packaging rules that new code must satisfy. |
| Decisions and evidence | ADR-07 (its decided read list and its proposed amendment), ADR-06 (native parsers run outside the FileCat process), ADR-01; the archive-writing plan (§1.3 scope, §4 licensing, §5 invariants, §7 publication, §8 admission, §9 budgets and names, §12.3 migration, §13 fuzzing, §15 work packets, §16 release and rollback, §17 decisions); `docs/validation/archive-writing/IMPLEMENTATION_STATUS.md`, `REMAINING_WORK_LEDGER.md`, `ZIP_WORKER_PROFILE_DESIGN.md`, `RAR5_FEASIBILITY.md`, `RAR5_CSHARP_ENCODER.md` and `SEVENZIP_FEASIBILITY.md` (exact-source pinning); the "Other archive formats" row of `docs/CAPABILITIES.md`. |

## 6. CAB facts and traps

These facts were checked when this prompt was written, on 23 November 2026, against Microsoft's Cabinet SDK document
("Microsoft Cabinet Format", learn.microsoft.com, previous-versions `bb417343`; "the SDK" below), the Windows SDK
headers `fci.h`, `fdi.h` and `fdi_fci_types.h`, [MS-MCI], [MS-PATCH], libarchive's CAB reader, this repository, and
experiments on this machine with Windows' own tools (`cabinet.dll` and `makecab` 5.0.1.1). Verify them against primary
sources and the §4 experiments before you rely on them. They are here so that you don't have to discover them the hard
way.

**Structure**
- **A CAB folder is solid.** All files in one CAB folder are compressed as one stream, and the history is discarded
  at each CAB folder boundary. To change or delete one file in a shared CAB folder, FileCat must re-encode that CAB
  folder. A CAB folder that no change touches can be copied byte for byte, with its method, reserve bytes and
  checksums. A delete must not leave the deleted bytes in the cabinet as data that belongs to no file: data that can
  still be recovered has not been deleted.
- **Data blocks.** Distinguish a complete compressed block from a physical `CFDATA` record. A block split across
  cabinets has nonfinal fragments with `cbUncomp` zero; combine the fragments before decoding, and use the final
  fragment's total uncompressed size. Complete MSZIP and LZX blocks represent 32,768 uncompressed bytes except the
  last block of the CAB folder, which may be shorter. No complete block represents more than 32,768 bytes. For
  stored data the SDK states no such rule; libarchive applies the same 32,768-byte rule to every method within one
  cabinet, and EX2 records what `makecab` writes. State checksum and size validation separately for each physical
  fragment and for the reassembled block (the SDK's CFDATA and codec sections). libarchive's single-cabinet checks do
  not define whole-set reconstruction.
- **Reserve sizes are cabinet-wide.** The header states one reserve size for every CAB folder entry and one for every
  data block. A CAB folder copied raw keeps its reserve bytes, so every new CAB folder and data block in the same
  cabinet needs reserve fields of the same size, with content FileCat would have to invent. Decide what that means for
  writability. The header reserve holds up to 60,000 bytes and the other two up to 255 bytes each; `makecab` accepts
  those sizes, refuses larger ones, and fills reserves with zeros.
- **No encryption, but a hook for it.** CAB defines no cipher, but FDI has a per-block decryption callback. An
  encrypted cabinet looks like a cabinet with reserves whose data does not decode. Decide how FileCat reports one.

**Methods and codecs**
- **`typeCompress`** (Windows SDK `fdi_fci_types.h`): bits 0x000F hold the method (0 none, 1 MSZIP, 2 Quantum, 3 LZX);
  for LZX, bits 0x1F00 hold the window exponent (15 to 21); for Quantum, bits 0x00F0 hold the level (1 to 7) and bits
  0x1F00 the memory exponent (10 to 21); bits 0xE000 are reserved. The LZX window is not stored in the compressed
  stream. `makecab` writes 0x0F03 for window 15, 0x1203 by default (window 18) and 0x1503 for window 21, and refuses
  22. Its "no compression" setting is `/D Compress=OFF`; `CompressionType=NONE` and `CompressionType=QUANTUM` are
  refused as invalid.
- **MSZIP** ([MS-MCI]; the SDK): each data block begins with the bytes `CK` and holds one complete deflate stream. The
  history buffer is kept across the data blocks of a CAB folder ([MS-MCI]: it "MUST be maintained"), so a block can
  refer back up to 32,768 bytes into the previous block's output, and libarchive seeds each block with the previous
  output for this reason. A writer may emit independent blocks (confirm, EX4); a reader must carry the history.
- **FileCat's inflaters can't carry that history as they are.** In the vendored DotNetZip inflater
  (`src/ThirdParty/SharpCompress/Compressors/Deflate/Inflate.cs`), raw mode starts in the `BLOCKS` state and can never
  reach `DICT0`, the only state in which `InflateManager.SetDictionary` accepts a dictionary; and that method keeps at
  most 32,767 bytes, one short of deflate's largest distance, so a valid reference would fail. `System.IO.Compression`
  in .NET 10 offers no preset dictionary for `DeflateStream` or `ZLibStream` (checked in the 10.0.15 reference
  assemblies). A change to the vendored file keeps its MS-PL terms and its JCraft BSD-3-Clause and zlib notices, and
  is recorded (LIC-04).
- **LZX in CAB** (the SDK's LZX section): block types 1 to 3; a header bit for E8 call translation with a translation
  size; E8 translation stops after the 32,768th frame; 0 to 15 bits of padding at the end of each frame; matches never
  cross a 32,768-byte frame boundary; and a data block compresses to at most 32,768 plus 6,144 bytes. Microsoft's
  published LZX description is reported by implementers to contain errors, so decide what you treat as the reference
  and prove interoperability with real decoders. Derive the encoder's output constraints from what Microsoft's encoder
  emits and what FDI accepts.
- **Other LZX variants are not CAB's.** WIM's LZX has no sliding window, always uses E8 translation with a fixed size,
  and uses a 32 KiB window. LZX DELTA ([MS-PATCH], revision 14.1) uses windows from 2^17 to 2^25, reference data, a
  16-bit chunk-size prefix, E8 translation that stops after 1 GB, and an extra length field for matches of 257 bytes or
  more. Code written for either is not a CAB LZX codec as it is.
- **Quantum.** Windows' FCI (and so `makecab`) refuses to create Quantum data, but FDI still decodes it: Windows can
  serve as a decoding oracle for real Quantum cabinets, but no Windows tool makes Quantum fixtures. Random bytes
  labelled Quantum, with a zero checksum, "extracted" through FDI without any error, so Quantum decoding detects little
  damage by itself.
- **Checksums** (settled by experiment on this machine): the routine XORs little-endian 32-bit words. It runs in two
  passes: first over the block's data bytes, then over `cbData`, `cbUncomp` and the data block reserve. A single
  contiguous pass fails when the reserve's length is not a multiple of four. Zero means "not supplied". FDI rejects a
  wrong non-zero checksum and skips a zero one. The SDK prints C code for this routine under "All rights reserved":
  implement it from the description, don't copy the code. CAB has no per-file checksum, so a cabinet without block
  checksums cannot prove its content intact; decide how Test and strict admission report that, given the Quantum
  observation above.

**Names, attributes and times**
- **Names and FileCat's member identity.** Names are NUL-terminated paths with backslash separators. The flag
  `_A_NAME_IS_UTF` (0x80) marks the SDK's own "UTF" scheme: UTF-8 bit patterns of one to three bytes, covering U+0000
  to U+FFFF only. Without the flag, the bytes are "subject to interpretation depending on locale". On Windows,
  `expand` decodes flagged names as standard UTF-8, four-byte sequences included, and shows U+FFFD for CESU-8 pairs;
  `extrac32` ignores the flag; `makecab` never sets it, stores names in the ANSI code page (`café.txt` with the byte
  0xE9), and cannot store a name outside that code page; and bsdtar skips flagged names it cannot convert to its
  locale. FDI lists names up to 255 bytes and fails the whole cabinet when one is 256 bytes or longer.
  FileCat's member identity is a `/`-separated string: `ArchiveWritePolicy.ValidateName` and `ArchivePaths.Problem`
  refuse any backslash, and the browsing index passes the raw path (`ArchiveMemberTag.FullName`) to edit sessions.
  Define one reversible mapping between a CAB name's bytes and FileCat's raw path (separator, flag, accepted bytes),
  use it identically in the browse reader, the strict catalog, the writer and the verifier, record the exact name bytes
  in member metadata, and state it as a CAB-only exception to the archive-writing plan's §9.3. Decide what happens to a
  name that contains `/`, a name that doesn't decode exactly, a name of 256 bytes or more, a flagged name with
  characters outside U+FFFF, and two names that map to the same string. Decoding must not depend on the process
  culture, because the user-interface process and a worker could otherwise decode the same bytes differently. Decide
  whether the user can choose a code page for unflagged names. Decide how names with a drive letter, a UNC prefix,
  `..` with either separator, a colon, control characters, or invalid UTF-8 under the flag are treated, in line with
  ADR-07's unsafe-name rules.
- **Attributes**: read-only 0x01, hidden 0x02, system 0x04, archive 0x20, `_A_EXEC` 0x40 and the name flag 0x80; the
  SDK reserves all other bits. Microsoft describes `_A_EXEC` as "run after extraction". FileCat never runs anything,
  but it shows the attribute. Decide how attributes map to files on extraction and from files on Pack on each platform
  (decision 6 settles Pack on Windows), whether hidden and system attributes affect FileCat's hidden-file filter (ZIP
  members' attributes do not), and how reserved bits are treated.
- **Times** are a DOS date and time in two-second steps, "typically considered the 'last modified' date in local time,
  but the actual definition is application-defined" (the SDK). There is no time zone and no other timestamp. The ZIP
  worker profile is the precedent (`ArchiveZipMetadata.DosDateTime`, which clamps to 1980–2107, and
  `ArchiveLocalClock`). Decide how times before 1980, after 2107 or with odd seconds are handled, refused or reported in
  the review, and give the exact review line.
- **Sizes per file.** A file's compressed size is not defined when its CAB folder holds several files. Decide what
  `MemberInfo.CompressedSize` and the user interface show.
- **There are no directory entries.** Besides F7 and Pack (decision 5), specify renaming and deleting a directory,
  moving files into a directory, and a directory that disappears when its last file leaves.
  `ArchiveProvider.GetCapabilities` grants the create-directory capability to every writable archive today. Deleting
  the last file yields an empty cabinet only if EX6 shows that Windows' tools accept one; otherwise it is refused with a
  reason.

**Limits** (Windows SDK `fci.h` and `fdi_fci_types.h`; experiments)
- For the single-cabinet writer, a CAB folder holds at most 0x7FFF8000 uncompressed bytes, a cabinet at most
  0x7FFFFFFF bytes, and a cabinet at most 65,535 files (below `ArchiveWritePolicy.MaxMembers`). `cCFData` counts
  records in one cabinet's part of a CAB folder; do not infer a whole-set CAB folder limit from that count alone.
  Specify and qualify whole-set read budgets separately.
- FDI, through `expand` and `extrac32`, accepts a compressed MSZIP data block of 32,780 bytes and rejects one of 32,781
  (the SDK: 32 KiB plus 12). For LZX the SDK states 32,768 plus 6,144 bytes; confirm it against FDI (EX5).
- Readers disagree: bsdtar accepted a 38,912-byte MSZIP block that FDI rejects. FileCat writes within FDI's limits,
  and decides how far its reader is lenient.
- `makecab`'s largest blocks on random data were 32,775 bytes for MSZIP, 32,788 for LZX at window 21 and 32,890 for LZX
  at window 15; FileCat's worst-case expansion (§2 item 3) must stay within the limits above.
- Refuse what FileCat cannot write before any work starts, and keep the existing budgets (`ArchiveWritePolicy`, and
  ADR-07's expansion rule, applied per CAB folder as for solid 7z).

**Signatures** (Windows' own signed cabinets read in place; `WinTrust.h`)
- Of 53 cabinets under `C:\Windows` (outside its temporary folder), 29 carry an embedded signature. Each has the
  reserve flag set, a 20-byte header reserve, and no CAB folder or data block reserve. The reserve holds the bytes
  `00 00 10 00`, a 32-bit offset equal to the cabinet's stated size, a 32-bit size that reaches the end of the file,
  and 8 zero bytes. The signature is a DER-encoded PKCS #7 `SignedData`, padded with zeros to a multiple of eight
  bytes, and lies after the cabinet's stated size. The 6,144-byte reserve in the SDK is historical advice for
  `cabarc` and FCI.
- Unsigned Windows cabinets have no reserve, the reserve flag clear, and a stated size equal to the file length.
  `signtool remove /s` refuses cabinets ("Unsupported file type").
- `C:\Windows\appcompat\cloudsdb.cab` verifies as valid; its indirect data uses the SPC link type
  (1.3.6.1.4.1.311.2.1.28), not the CAB data type (…2.1.25), with a SHA-256 digest.
  `C:\Windows\servicing\FodMetadata\FoDMetadata_Client.cab` is signed in the file, yet Windows reports it as
  catalog-signed. Decide whether FileCat verifies the embedded signature, a catalog signature, or both, and how each
  reads.
- Microsoft documents no digest rules for cabinets. jsign and relic (both Apache-2.0) implement them (§7).
- `WINTRUST_DATA` has a flag, `WTD_CACHE_ONLY_URL_RETRIEVAL`, that prevents revocation checks over the network.
- An `.msi` can name, in its `MsiDigitalSignature` table, the certificate (stored in `MsiDigitalCertificate`) that an
  external cabinet must be signed with, and optionally a reference hash. If the cabinet's signature information no
  longer matches, installation fails (Microsoft's "Digital Signatures and External Cabinet Files"; the pages do not
  spell out the case of a removed signature). FileCat cannot infer those downstream requirements from the cabinet
  alone; say so in the documentation.

**Sets** (the SDK; a three-cabinet set made with `makecab`)
- Sets use previous and next flags, a set ID, a cabinet index, the names of the previous and next cabinets and disks
  (up to 255 bytes plus NUL each), continuation markers for files (`iFolder` 0xFFFD, 0xFFFE and 0xFFFF), and data
  blocks split across two cabinets (an uncompressed size of zero in the first part). In the test set the three
  cabinets had the flags 0x0002, 0x0003 and 0x0001, and `extrac32 /A` restored a 1 MiB file that spanned them.
- The previous-cabinet name points to "the most-recently-preceding cabinet file that contains the initial instance of
  a file entry", so it can skip cabinets: in the test set, the third cabinet named the first. FDI checks the set ID
  and the index when it opens the next cabinet. libarchive does not support sets: it lists a set member's files with a
  warning and cannot restore a file that spans cabinets.
- Unlike RAR's discovery by sibling names, CAB discovery is driven by names read from the header. Specify name
  validation (one path segment; no separators, drive, `:` stream or device names), case matching on case-sensitive
  file systems with ambiguity refused, links and non-regular files, cycles, set ID and index coherence, a maximum set
  length, and discovery backwards from a cabinet that is not the first. Every opened volume stays the file it was, and
  a name read from a hostile header never leads out of the directory. Generalize `ArchiveIndex`'s RAR-specific
  discovery-set re-enumeration while retaining its existing per-volume token and identity checks, and refuse set
  members in the listing revision, not only when more than one volume was opened. Decide what Find, Unpack and Test
  do with a folder that holds every cabinet of a set.

**Cabinets in other files**
- **MSI** (Windows Installer documentation: the Media and File tables, "Including a Cabinet File in an Installation";
  experiments): a Media table `Cabinet` value that starts with `#` names a stream inside the database (case-sensitive);
  without `#` it names an external file in the installation source. The `_Streams` name is the cabinet name without
  `#`. Names inside the cabinet are File-table keys (case-sensitive), and the File table's sequence numbers follow the
  cabinet's order. A package with more than 32,767 files needs a changed schema: Microsoft's "Authoring a Large
  Package" changes `File.Sequence`, `Media.LastSequence` and `Patch.Sequence` from `i2` to `i4` columns. Don't apply
  32,767 as a format-wide discovery limit; if the design reads MSI tables, handle both column types and set bounded
  resource limits. In the compound file the stream names are encoded: the stream for `sample.cab` is named with the
  UTF-16 units 4136 44F0 422F 41BE 4164, and table streams begin with U+4840. [MS-CFB] does not document that
  encoding. Windows' `WindowsInstaller.Installer` automation creates a test MSI with an embedded cabinet without any
  other tool.
- **IExpress** is unconfirmed. The stub `wextract.exe` contains the names `CABINET`, `RUNPROGRAM`, `POSTRUNPROGRAM`,
  `FINISHMSG`, `LICENSE` and `FILESIZES` but no RCDATA of its own; EX8 settles where a package keeps its cabinet.
- **Explorer**: the CAB Folder handler (`cabview.dll`) may not be what the `.cab` association opens (on this machine
  `.cab` opens in another archiver), so interoperability tests invoke that handler explicitly.

**Look-alikes and hostile input**
- InstallShield cabinets (signature `ISc(`) are a different format. Some other containers may be CAB files under
  another extension; decide which extensions to register only after you check real samples, and rely on the signature
  first.
- Hostile input includes overlapping or out-of-range file ranges, CAB folder indexes out of range, offsets past the
  end of the file, window values outside the legal range, reserved `typeCompress` or attribute bits, unknown header
  flags or versions, decompression bombs, duplicate names, loops and lies in compound-file structures, and
  embedded-cabinet offsets in `.exe` or `.msi` files that lie. Some structures look hostile but are legitimate: CAB
  folders without data, and data after the cabinet in a signed file. Check what `makecab` writes for zero-length files
  (EX2) and what signed cabinets contain (EX7) before you classify a structure as hostile.

## 7. Licensing and sources

FileCat is MIT-licensed, and the rules LIC-01 to LIC-04 of the archive-writing plan apply unchanged. LIC-02's first
sentence bans new GPL, AGPL and LGPL encoders; its closing words ("not permission to add more copyleft") and the
owner's request for MIT-compatible CAB support extend that to every new component in this work, decoders and parsers
included, even in a separate assembly (the shipped LGPL RAR 1.5 assembly is an old obligation, not a precedent).
Adopt no weak-copyleft source (MPL-2.0 and similar) either; if one is the only route, it becomes a question for the
owner. Third-party code keeps its own terms and notices, and a component of unknown origin is blocked. As in the
archive-writing plan, no claim of patent clearance is made.

- **Excluded sources.** Don't port, derive from, or read the source code of any GPL, AGPL or LGPL implementation of
  CAB, MSZIP, LZX, Quantum, CAB Authenticode, compound files or MSI, at any time during this run. The plan is the
  implementer's source, so an algorithm description, table or constant you take from such code flows into FileCat.
  The ban covers at least: libmspack and cabextract; Wine (cabinet, wintrust, crypt32, msi, mspatcha) and ReactOS;
  7-Zip and p7zip; gcab; msitools, libmsi and libgsf; chmlib; Ms-Compress; wimlib; osslsigncode; XADMaster, including
  this repository's ports of it (§3); and compcol, which is labelled MIT but names libmspack's code as the reference
  for its Quantum and LZX parts. Verify each project's current terms. Manuals, man pages and published test results are
  not source code and may be read. Knowledge you remember from excluded code is not a source.
- **Every algorithmic statement, table and constant** in the plan cites a permitted source: a primary specification,
  a pinned permissive source with its license, a fact this prompt reports (§6), or your own black-box experiment (§4).
  A fact available only in excluded code is a blocked source or design dependency under §2; name the permitted
  evidence that would settle it.
- **Clean room.** If you propose a clean-room route, the plan says who may read the excluded code (a separate person or
  agent, never you or the implementer), what they may hand over (a functional description without code, tables or
  identifiers), and how the hand-over is recorded; and, per §1, the route waits for the owner's decision.
- **Specifications** are documentation, not code. Microsoft's Cabinet SDK document covers the CAB structures, MSZIP,
  LZX and the behavior of FCI, FDI and `makecab`; it is published under "All rights reserved" and prints C code, which
  you implement from the description rather than copy. [MS-CAB] is not published on learn.microsoft.com (checked on 23
  November 2026); don't rely on it. [MS-MCI] (revision 7.3) and [MS-PATCH] (revision 14.1) are under neither the Open
  Specification Promise nor the Community Promise: their notices permit implementing them but grant no patent license.
  [MS-CFB] is under the Open Specification Promise. Also use RFC 1951, the PE/COFF specification, Microsoft's
  Authenticode and Windows Installer documentation, and the Windows SDK headers. Record what each source contributed
  and the terms it is published under.
- **Permissive candidates.** Each needs pinning and review before use, the way rardecode was pinned (the exact
  commit, file hashes, attribution, recorded changes, and a check of the files for notices of other origins):
  - libarchive's CAB reader (`archive_read_support_format_cab.c`, BSD-2-Clause, Copyright Michihiro NAKAJIMA), which
    decodes stored, MSZIP and LZX data but has no Quantum decoder and no multi-cabinet support;
  - lzxd (MIT or Apache-2.0), an LZX decoder written from [MS-PATCH];
  - lzxc (MIT or Apache-2.0), an LZX encoder whose provenance is not stated, so it is blocked until that is
    established;
  - the Rust `cab` crate (MIT);
  - go-winio's `wim/lzx` (MIT, Microsoft), which implements WIM's variant;
  - jsign and relic (Apache-2.0), which implement CAB Authenticode digests;
  - the Rust `msi` crate (MIT), which implements MSI stream-name decoding and table reading.
  Where a project offers MIT or Apache-2.0, take MIT. Apache-2.0 code keeps its NOTICE and marks its changes (LIC-04).
- **Quantum** has no Microsoft specification, the well-known decoders are LGPL, and compcol is excluded. Look for a
  license-clean description and for license-clean fixtures. If neither exists, FileCat lists Quantum files with a
  reason and does not extract them, and the plan records the gap and the evidence that would close it. This safe
  fallback does not complete the required Quantum decoder; its dependent packages remain Blocked under §2.
- **MSI internals.** [MS-CFB] covers only the compound-file container. It does not describe the MSI database: the
  string pool, the table streams, or the encoding of stream names. Microsoft's Windows Installer documentation
  describes the Media and File tables. Identify a permitted source for each part you need (the Rust `msi` crate is a
  candidate), or limit the design to [MS-CFB] plus black-box observation: cabinets found by their content signature,
  and File-table keys shown as names. On Windows, the Windows Installer API is an option, subject to the next bullet.
- **The LZX encoder** is FileCat's own code, written from the specifications and from the observed behavior of
  decoders. A permissive encoder may serve as a reference only after the pinning above.
- **Operating-system components.** Windows' own cabinet engine (`cabinet.dll`, FCI and FDI), the Windows Installer
  API and Authenticode verification are native parsers of untrusted data. Using one in the product needs an argument
  about cross-platform parity, and a decision about the process it runs in that is consistent with ADR-06 and ADR-07.
  As test oracles they are fine.
- **Test-only tools.** bsdtar (libarchive) and 7-Zip are installed on this machine; cabextract and gcab are not. Any of
  them may serve as a test-only oracle, never shipped, with its version recorded. Using a tool as a black box is not
  reading its source.
- **Fixtures.** Fixtures come from FileCat's tests, or from named tool versions applied to FileCat-owned content.
  Each fixture's generator, tool version, inputs and SHA-256 go into
  `tests/FileCat.Core.Tests/TestData/Archives/README.md`. A self-extractor or installer that contains a vendor's code
  (an IExpress package carries Microsoft's extraction program) is never committed: build such fixtures in the tests
  (a minimal PE with a cabinet resource or overlay; a compound file with a cabinet stream), or keep them machine-local.
  An MSI database created solely from FileCat-owned tables and payloads may be a committed fixture after its stream
  inventory confirms that it contains no vendor code.
  Signed fixtures come from three routes, none of which touches a certificate
  store: Windows' own signed cabinets, used in place at test time and never copied (the only route to a "valid"
  result without adding a trusted root); structural fixtures built in the tests, with the 20-byte reserve and a PKCS
  #7 blob signed by a key held in memory (Windows reports them untrusted); and `signtool`'s digest-signing flow. Say
  where Quantum fixtures come from, or record that none exist.
- **License records.** For each component, name every record that changes: `THIRD-PARTY-NOTICES.md`; a folder under
  `licenses/` (pinned commit, file hashes, changes); the per-project license and copyright text in
  `eng/ArtifactSbom/Program.cs`; `src/ThirdParty/SharpCompress/THIRD-PARTY-CHANGES.md` and
  `licenses/sharpcompress/COMPONENTS.md` for a changed vendored file; and, for any new package, the lock files,
  `licenses/dependencies/index.json` and the dependency-notice and SBOM validators. Prefer no new package.

## 8. What the plan has to decide

The decision register covers at least the following. Each item needs one answer and its reason.

**Reading**
- Where `ArchiveKind.Cab` goes in the enum, given that its names are persisted (§2 item 6).
- The signature rule in `BySignature` (which header fields must hold which values) and the extensions `ByName`
  registers.
- The name mapping, separators, unsafe names and code pages (§6).
- The mapping to `MemberInfo`, including the compressed size and directories implied by paths; and how the method,
  CAB folder and attributes reach the listing (a shared change to `MemberInfo` and `ArchiveMemberTag`, or CAB-only
  details).
- The access model: a cursor per CAB folder, the cost of random access, caching, and the expansion budget.
- Damage: a checksum mismatch, a missing checksum, truncation or a decoder error, and which files each affects;
  partial listings; and a cabinet that looks encrypted.
- How lenient the reader is with data blocks larger than FDI accepts.
- Sets (§6).
- Quantum availability, and the text shown when it is not available.
- Extraction: attributes, `_A_EXEC` and times on each platform.
- CAB's behavior in every consumer of the archive read API.
- The Test command: what it checks for a cabinet (data block checksums where present, decoding, sizes), how a cabinet
  or CAB folder without checksums is reported, and the format-neutral path (§1 defaults).
- The details view: header fields, CAB folders, methods, reserves and the signature summary; where it lives, given
  that the inspector chain is in Core and cannot reference `FileCat.Archives`.
- The gate that releases CAB reading (§1 defaults): the fuzzing floor, the interoperability corpus, the platform runs,
  and the bounds of the in-process reader (checks before allocation, cancellation granularity, work per data block).

**Cabinets inside other files**
- The location of an embedded cabinet: the scheme, path, container and the exact session string (the kind plus a
  locator: a PE resource path, an overlay offset and length, or a compound-file stream path); how every parser of
  `Location.Session` handles it; how it persists in tabs, history and journals; and what a restored or downgraded
  build does with it.
- No write capability by construction: `TryGetWriteTarget`, `WriteProfiles`, `GetCapabilities` and `ReadOnlyReason`
  refuse every embedded locator, a test proves that no write capability is offered for any of them, and the strict
  catalog refuses a cabinet that does not start at offset 0 of its file.
- Reading the bytes: a range stream or a private spool (MSI cabinet streams are not contiguous in the file), with the
  limits, the refusal while elevated, and EFS and Mark-of-the-Web behavior of the existing nested-archive route.
- The entry points, given that Enter on an `.exe` or `.msi` keeps its current meaning (find out what it is), that
  Ctrl+PgDn needs a local path, and that Unpack and Find choose archives by file name today; whether Unpack, Find and
  Ctrl+PgDn reach embedded cabinets.
- EXE discovery: resources (the PE inspector reads at most 64 KiB of a resource), overlay data, scan bounds,
  validation of a candidate, several cabinets in one file, and how each appears in the listing.
- MSI discovery: the compound-file reader and its hostile-input rules, stream-name decoding, stream enumeration,
  cabinet recognition, member names (§1 defaults, §7), and external cabinets next to the `.msi`. External cabinet
  names must satisfy the MSI Cabinet data type. Their resolution follows §6's rules for sibling names, case matching,
  links, non-regular files and the identity of opened files. It stays within the MSI's directory; installer source
  properties do not authorize another location.

**Signature details**
- Detection and parsing, using the layout in §6 and the existing PKCS #7 reader once it is refactored out of the PE
  inspector.
- On Windows: the process that calls the verification API; its exact structure and flags (no user interface, the
  cabinet subject rather than detection by content, the revocation and certificate-retrieval policy, embedded or
  catalog verification); binding to the opened file rather than a path; timeout and cancellation; and the argument §7
  asks for operating-system components.
- Which cabinets are checked (on disk only, or nested and embedded ones through a spool) and when (on request, or
  automatically).
- What the user sees in each state: verified valid, verified invalid with its reason, an incomplete chain offline,
  catalog-signed, not checked, no signature, unreadable signature, timestamps and countersignatures, and several
  signatures. A signer name that was not verified is a claim, and the text says so.
- Whether FileCat computes the CAB Authenticode digest itself (to show "content changed since signing" on every
  platform, like the PE inspector), from a pinned permissive source (§7).
- How signed test fixtures are made (§7).

**Writing**
- The `ArchiveWriteFormat` value; the profile version for CAB (reusing version-2 slots, or a new version with its own
  length) with its encoding, JSON field names, validation and the reason; and the options record (method, LZX window,
  CAB folder grouping, compression level).
- The `WriteProfiles` entry for `ArchiveKind.Cab`, and what the strict catalog reports as the profile of a cabinet
  whose CAB folders use different methods, given that the assessment requires the catalog's profile to equal the
  requested one.
- Pack defaults and options.
- The strict catalog: a decision table that makes every cabinet condition writable, read-only (with its reason) or
  refused.
- The expected manifest: the member-metadata schema (bytes, order and version; at least the name bytes, the name flag,
  attributes, DOS date and time) and the features schema, within the existing caps (1 MiB per member, 128 MiB in all,
  `MaxDataFrameBytes` of features). Keep physical placement (CAB folder index, offset) out of member metadata, so that
  an edit's member digest (`MemberMetadataSha256`) survives changes to other members. Say how header, CAB folder and
  data block reserves, checksums, set fields and signature presence are bound, and how the fresh verifier proves that
  an untouched CAB folder was copied byte for byte.
- Transform rules: which CAB folders are copied raw and which are re-encoded; renumbering of CAB folders; where each
  new file goes for F5, F6, Pack into an existing cabinet and an F4 commit (an existing CAB folder, re-encoded, or a
  new one), with which method and why, and the cost line the review shows; rename only; delete; replace; the order of
  file entries; the header fields of the output (set ID, flags, reserves); whether checksums are always written; and
  what the rebuilt header contains under decision 3 (EX7).
- Directory inputs and move completion: specify how captured directories become implicit paths or reviewed omissions,
  and how that mapping reaches the manifest, input grants, committed-input IDs and `ArchiveNativeMoveSources`. An
  omitted empty directory is not a committed input and remains at the source during F6; a directory represented by
  archived descendants is removed only under the existing source-removal rules. Define the outcome when the entire
  selection is omitted, and test mixed selections, skipped descendants, directories left empty by exclusions and the
  final source counts. Confirmation that a directory will not be stored does not authorize deleting its source.
- Refusal words: a worker refusal crosses the process boundary as one four-byte `ArchiveWriteReason`, and `ForUser`
  turns `UnsupportedFeature` into one generic sentence. Choose how each CAB refusal gets its own words: a bounded
  detail code in the refusal frame (a worker-protocol change; name the version, hello bytes, wire tests and the
  regression risk for the ten formats), or checks in the parent that use the browsing listing for wording only, never
  for admission. Give the full table: condition, reason code, detail code, user text, log text.
- Limits checked before any work starts: 65,535 files, names of 256 bytes or more, the sizes in §6, and the EX5
  results.
- Metadata on Pack and add: attributes and times from the source files on each platform (decision 6 needs a new
  attribute field in `ArchiveTransformInput` and the transform wire, a shared change), the name flag and the name
  encoding (§1 defaults).
- Budgets: for assessment, transformation and verification, CAB's source and input pass counts, IO and wire
  allowance, output bound (with the worst-case expansion of a stored, MSZIP and LZX data block) and minimum output
  length; measured CPU per MiB for each method and level against the CPU allowance; memory for the LZX encoder at
  window 21. A change to the shared formulas is a shared-contract change. Say how `ArchiveWriterScaleTests` covers
  CAB's 65,535-file limit.
- Whether output is deterministic.
- Edit sessions and Save copy.
- Where codec and catalog code lives, given that every file in `src/FileCat.Archives/Writing/` is compiled into the
  worker, so that the worker gets only what it needs.

**Codecs**
- The MSZIP decoder (with history: a FileCat inflater, or a change to the vendored one) and encoder (which deflate
  implementation, block independence, the size bound).
- The LZX decoder (ported from a pinned permissive source, or written from the specification) and the LZX encoder
  design (decision 2).
- The Quantum decoder and its source.
- The checksum.
- The corpus and the measured targets.

**Compatibility and release**
- Every persisted and wire version (§2 item 6), and what an older FileCat does with new values.
- The shared contracts CAB changes and the fuzz families its code reaches. The re-qualification package for the ten
  shipped formats: their fuzz families repeated to the archive-writing plan's §13.6 floors where reached; full
  regressions on the three machines; package route lanes on every payload with CAB rows added (Windows installed and
  portable, `.deb`, the AppImage refusal, the macOS app and its launcher); and a new release manifest.
- CAB's route evidence IDs and the release manifest changes (§2 item 13).
- CI changes, including the macOS Core partition filters and their population checks.
- The disable switch.
- Staging: which parts ship before writing, and the release after 1.0 that CAB targets (decision 7).
- The drafted text of every document that changes: ADR-07 (CAB reading changes its decided read list, not only the
  proposed amendment), ADR-01's statement about archive changes, `docs/CAPABILITIES.md`, the archive lines of
  `README.md`, the release text with a downgrade note, the documentation note on MSI-pinned cabinets (§6), the license
  records (§7), the CAB route decision record and ledger rows, the keyboard and help reference for any new command,
  and, if CAB becomes a release item, the chosen post-1.0 release's issue register and the command that validates
  that register. `eng/validation/validate-release-issue-register.py` currently targets only the 1.0 records; plan any
  validator change needed for the later release, and leave the 1.0 records unchanged.

## 9. Out of scope

Don't plan these. If one turns out to be necessary, say why and ask the owner.

- Writing multi-cabinet sets, or splitting a new cabinet into a set.
- Writing into `.exe` or `.msi` files, creating self-extracting `.exe` files, or editing MSI databases; `.msm` and
  `.msp` files.
- Signing or re-signing cabinets, or a Pack option that reserves space for a signature.
- Quantum encoding, LZX DELTA, WIM, and InstallShield cabinets.
- Converting existing CAB folders to another method.
- The Test command for TAR, 7z and RAR.
- Changes to deleted-file recovery or carving.
- Using `cabinet.dll` as the product's CAB engine, unless §7's argument shows it is better and the owner agrees.

## 10. Files and structure

Write the main plan to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md` and the appendices to
`docs/design/cab/`:

- `FORMAT.md`: byte-level layouts (§2 item 2);
- `CODECS.md`: codec specifications (§2 item 3);
- `EMBEDDED_AND_SIGNATURES.md`: EXE, MSI and signature details;
- `UI_TEXT.md`: every user-facing string and the layouts (§2 items 7 and 8);
- `TESTS.md`: the test catalog, fixture recipes, fuzzing and the interoperability matrix (§2 items 10 to 12);
- `EXPERIMENTS.md`: the §4 experiments and their results;
- `SOURCES.md`: every source with its terms, what it contributed, and the pinned identities of any ported code.

The main plan contains, in this order:

1. Recommendation and staged delivery: what ships first, and what gates writing.
2. Baseline: the commit, the verified seams, the reusable parts and the gaps.
3. The capability matrix and the behavior tables (§2 item 9).
4. The decision register, including the CAB departures from the archive-writing plan (§2).
5. Architecture and contracts, with the code changes at file and member level, and the persisted and wire formats.
6. The constants table.
7. Hostile input, budgets and fuzzing.
8. The work packages.
9. The validation ledger, or a link to its file.
10. Risks, open questions for the owner (each with the default the plan uses meanwhile and the delta for the
    alternative), the definition of done, and a launcher prompt for the implementing agent. The launcher tells that
    agent to read the plan and the repository's instructions, revalidate the baseline, take the next eligible
    package, keep the evidence that passed, update the ledger file, follow the commit rules, work unelevated, never
    list a route without the owner's recorded decision, run one final independent implementation review, resolve its
    actionable findings, verify the fixes in one follow-up limited to those findings and the changes they required,
    record any remaining High or Medium finding as a stop condition, and stop at a stop condition or when the scope
    is done.

Write the plan section by section and save as you go, so that a long run cannot lose finished work.

## 11. Review

When the draft is complete, run two kinds of review, with fresh subagents if they are available. Give each reviewer the
plan, the code and the source rules of §7, not your conclusions.

1. **Independent review**, one round, from three angles: format and codec correctness with source provenance;
   hostile input, the worker boundary and publication; user experience, integration and tests.
2. **Implementer dry run.** For each group of work packages, a fresh reviewer reads only the plan and its appendices,
   and lists every question it would have to answer and every decision it would have to make to implement those
   packages. Resolve each one in the plan. Repeat the dry run once, only for the packages that still produced
   questions. Anything left after that goes to the open questions, with its default.

Record how each finding was resolved in one short disposition section. Don't go beyond these rounds: in the
archive-writing work, findings of the kind "a weakening that no test notices" never converged, and the owner stopped
that review loop after 62 rounds.

## 12. Finishing and reporting

Finish and save all planning work that the available evidence supports in this run. Apply §2's distinction between
unrun acceptance checks and unresolved research or design, and report readiness for the full request and each stage
separately. Ordinary obstacles, such as a failed fetch or a slow build, are things to work around, not reasons to stop.

Before you report, check the plan against this list:
- no open options or placeholder words in normative text (§2);
- every §8 item has an entry in the decision register;
- every constant in the text is in the constants table, and every entry in the table is used;
- every requirement maps to a work package, a test and an evidence item;
- every refusal has its text and a test;
- every algorithmic detail cites a permitted source, a fact from §6, or an experiment;
- wire values and IDs are unique and the same everywhere they appear;
- no credentials, account names, host names or personal paths appear;
- every claim is backed by a source or a tool result from this session, or labelled unverified.

The person who reads your final message has not seen your work. Lead with the outcome: the paths of the plan files,
the recommendation, and whether the full request and each stage are implementation-ready. Then give the main
decisions, every package marked Blocked with what it waits for, the gates that remain open (none of them passed by
implication), the number of questions the second dry run still produced, and any question for the owner, each with
the default the plan uses. Write in plain, complete sentences.
