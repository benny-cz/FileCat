# FileCat CAB support: implementation plan

Status: design revised on 28 November 2026. The 27 November planning dispositions in §11 are historical.
`FILECAT_CAB_ARCHIVE_ASTRA_REVIEW.md` records the later independent findings, their dispositions and package readiness. This design answers `docs/design/FILECAT_CAB_ARCHIVE_PLANNING_PROMPT.md`. Implementation, release qualification and route approvals remain pending.

Appendices, all in `docs/design/cab/`:

| File | Content |
|---|---|
| `FORMAT.md` | Every byte structure FileCat reads or writes: the cabinet, and the parts of PE images, compound files and MSI databases it parses |
| `CODECS.md` | MSZIP and LZX decoders; MSZIP and LZX encoders; the LZX corpus and size gates |
| `EMBEDDED_AND_SIGNATURES.md` | Cabinets inside `.exe` and `.msi` files; signature detection, digest and verification |
| `UI_TEXT.md` | Every user-facing string with its ID, and the layouts |
| `TESTS.md` | Test catalog, fixture recipes, fuzz targets, interoperability matrix, requirement tracing |
| `EXPERIMENTS.md` | The experiments (EX1 to EX16) and their results |
| `SOURCES.md` | Every source, its terms, and what it contributed |

**Words.** A *cabinet* is a CAB file. A *CAB folder* is a cabinet's compression unit (`CFFOLDER`); a *directory* is a
path segment. A *block* is one `CFDATA` record. *FDI* is Windows' cabinet decoder. *Strict catalog* is the worker-side
reader that decides whether FileCat may change an archive. IDs: OD-n owner decisions, DF-n defaults, D-… decisions,
C-… constants, EX… experiments, S-… sources, WP-… work packages, G-… gates, CAB-… strings and codes, OQ-n open
questions, R-n risks.

**Normative text.** Sections 3 to 8 and the appendices are the specification. Where they say "is", "must" or "never",
the implementer does exactly that. A deviation is a plan revision approved by the owner, not an implementation choice.
"FileCat's rule" marks a rule that is FileCat's own decision where no source and no experiment decides.

## 1. Recommendation and staged delivery

**Recommendation.** Build CAB support in three stages, each releasable on its own, all after 1.0 (OD-7). Start with
the foundations (WP-0A), which also create the ledger. Then, in either order or side by side: the corpus freeze
(WP-L0), because OD-2 requires the corpus to be fixed before any encoder code exists, and the fixtures (WP-F1). Reading proceeds on its own package dependencies even if the corpus freeze stops.

| Stage | Content | Released by | Planned vehicle |
|---|---|---|---|
| 1. Read | `.cab` files: listing, viewing, extraction, Find, nested archives, whole sets, stored, MSZIP and LZX data, the Test command, the cabinet's Info view with signature detection and FileCat's own digest comparison | Gate G-READ (§7.5) | 1.1.0 |
| 2. Extras | Two independent extras: cabinets inside `.exe` and `.msi` files (WP-E1, WP-E2); Windows signature verification (WP-S1). Quantum decoding (WP-Q1, WP-Q2, gate G-QTM) was removed by the owner's decision of 1 December 2026 (§10.2, OQ-1) | Gates G-EMB and G-SIG, one for each | 1.1.0, or the release after it for an extra whose gate is still open at the candidate cut |
| 3. Write | Creating cabinets (stored, MSZIP, LZX) and changing single cabinets: F5, F6, F8, F2, F4 and Pack; Windows attributes on Pack (OD-6); the signed-cabinet warning (OD-3) | G-LZX-1 to G-LZX-5, G-WRITE, G-REQUAL, the owner's route decision and the final production check ROUTE-FINAL (§7.5) | 1.2.0 |

**How a stage reaches a release (D-X05, D-X08).** There is no feature switch. Each stage, and each extra, is built on
its own branch (§8, conventions). That branch is merged into `main` by one pull request, and only when every gate of
the stage is recorded as Passed in the ledger (§9); for stage 3 the owner's route decision must be recorded as well.
Until then `main` contains nothing of the stage that a user can reach. A stage therefore ships in the first release
whose candidate is cut from `main` after its merge. The vehicles are the plan's default; the owner assigns the
release when recording each gate decision (OQ-4).

**What gates writing.**

1. LZX writing ships in the first writing release (OD-1), so stage 3 does not ship without the LZX encoder, and the
   encoder does not ship unless it passes the size gates at every window from 15 to 21 (OD-2; `CODECS.md` §7.3). If
   it fails after WP-L5 has tried the finite candidate schedule, stage 3 stops for a plan revision. Stored and MSZIP
   writing do not ship alone.
2. Stage 3 changes two shared worker contracts (§5.9). The ten shipped formats are re-qualified (WP-X1, gate
   G-REQUAL) before any CAB route is listed.
3. No CAB route is listed without the owner's recorded decision (WP-X4). WP-W10/X1 use the existing qualification-only backend composition and the candidate package's own worker. WP-X4 then exercises actual production composition on the authorized route set. The package's refusal lanes (including mounted AppImage) have their own outcomes. A failing final check withholds merge and release.

**Readiness of this plan.**

| Part | State |
|---|---|
| Foundations and stage 1 (reading) | Begin WP-0A. Stage 1 is ready in package dependency order. WP-F1 must pass its pinned fixture checks. A stop on the separate encoder corpus track does not block reading. |
| Stage 2, embedded cabinets and Windows signature verification | Ready in dependency order. Require G-EMB and G-SIG respectively, on an integration with the released reader. |
| Stage 2, Quantum decoding | **Removed** by the owner's decision of 1 December 2026 (§10.2, OQ-1): a further search found no grant and no admissible specification with vectors (`SOURCES.md` §5). Every stage keeps the unavailable state: Quantum files are listed, their content is refused (CAB-E-QTM-NONE) and their cabinet is read-only (CAB-RO-18) |
| Stage 3 (writing) | Design ready in dependency order. WP-L1 waits for the pre-encoder corpus freeze, including OQ-7's contingency or the owner's interpretation. WP-L5 must pass every size, speed, memory and interop gate. WP-X4 waits for the owner's route decision and validates actual production packages before release. |

No gate is passed by this plan. The open gates are listed in §7.5, the owner's questions in §10.2.

## 2. Baseline

### 2.1 Commit

The plan was written against `main` at `7ba3aa00736afe645adc1a570d5a3a287a88f864` (24 November 2026). The code survey
behind it read the tree of `48d3de08d32692f8a89f4ff686bc9f46666b0865`; those two commits differ only in two files under
`tests/FileCat.Rendering.Tests/`. The working tree held no uncommitted change apart from this plan's own files.

At finalization, on 27 November 2026, `main` is at `1681a5b3a91b44e5ac6f2f299adaa64d60b6d65a` (after the 1.0.0
release; 304 commits later). The facts that the independent review checked against the code were checked again at
its parent, `a6cddafe4b1b022cf8d5c6a6470a3afa0d24cebf`; the last commit changes four release records under
`docs/release/` and no code. In the archive code this plan touches, the 304 commits changed two messages of
`ArchiveProvider.OpenSpool` and its sibling (they now name `ProcessAuthority.RunningAs`), replaced
`WindowsTokenAuthority.IsHighIntegrity` by `ProcessAuthority.IsElevatedOrRoot` in the spool code, added
`ErrorText.WithoutFinalPeriod` and `ResourceProvider.ExplainNoThumbnails`, and moved lines; no seam of §2.4 changed.

The Astra review used `main` at `41ae1fac973852617617371d633e439772b410c4` on 28 November. The plan, its two prompts and `cab/` were untracked. No tracked file was changed at entry. Git confirms the two rendering files, the 304-commit interval and the four release records above. Between finalization and the review HEAD, two commits changed AppStream/WinGet integration. The CI diff adds AppStream validation in Linux packaging. The CAB dispatch, route and worker seams below are proposals against the review HEAD.

Places in the code are named by file and member. Line numbers, where given, are from the survey tree and have moved;
a moved line is not a mismatch. The implementer revalidates the seams first (§10.4, step 3).

### 2.2 What exists and is reused

| Part | Where | Use for CAB |
|---|---|---|
| Read pipeline: `IMemberReader`, `IVolumeStreams`, `MemberInfo`, `ArchiveIndex`, `ArchiveMemberTag`, `ProgressiveContent`, `MemberLimits`, nested spools, origin mark, EFS checks | `src/FileCat.Archives/ArchiveFormats.cs`, `ArchiveProvider*.cs`; `src/FileCat.Core/Content/ProgressiveContent.cs`, which holds `ProgressiveContent` and the public record `MemberLimits` | Unchanged except the additions of §5.2 |
| Solid cursor precedent | `src/FileCat.Archives/Rar/RarReader.cs` (`OpenDecoded`) | Model for the per-CAB-folder cursor |
| Volume witnesses | `ArchiveIndex.KeepVolumes`, `VerifySource`, `VerifyVolumePaths`, `CanReuse` | Reused for sets; discovery re-check generalized (§5.2.6) |
| Vendored inflater | `SharpCompress.Compressors.Deflate.ZlibCodec` in `src/ThirdParty/SharpCompress/`, driven today by `StrictDeflateReadStream` | MSZIP decoding without changing the vendored code (`CODECS.md` §2.2) |
| Write pipeline: profile, manifest, assessment, transform and verification workers, journals, sidecars, publication, edit sessions, reviews | `src/FileCat.Core/Archives/`, `src/FileCat.Archives/Writing/`, platform backends | Unchanged except the additions of §5.5 to §5.9 |
| DOS time rule and local clock | `ArchiveZipMetadata.DosDateTime`, `ArchiveLocalClock` | Times of added and replaced files (`FORMAT.md` A.6) |
| PE inspector with a private PKCS #7 reader | `src/FileCat.Core/Inspect/PeInspector*.cs` | Its signature reader is moved to a shared type (§5.4) |
| Shell helper executable: low integrity, process mitigations, restricted start | `src/FileCat.ShellHost/`, `src/FileCat.Platform.Windows/Shell/` (`RestrictedProcess`, `ShellHostProtocol`) | The same executable, with mandatory low-integrity startup for its trust mode, runs the Windows signature check (§5.4; EX13) |
| Fuzz harness | `eng/validation/archive-writing/ArchiveFuzzHarness/` | New targets (§7.4) |
| Carving signature `MSCF` | `src/FileCat.Recovery/ContentSignature.cs` | Unchanged; recovery is out of scope |
| Icon mapping for `cab` | `src/FileCat.App/Services/IconProvider.cs` | Unchanged |

### 2.3 Gaps

1. No CAB reader, codec, catalog or writer exists (`src/` has no LZX, MSZIP or Quantum code).
2. The Test command is ZIP-only (`JobExecutors.CreateFor` → `ZipTestExecutor`; `MainViewModel.TestArchives`).
3. Extraction applies only the modification time and the origin mark; `MemberInfo` carries no attributes.
4. A reader has no channel for a listing note. `ArchiveProvider.EnumerateAsync` reports every entry of
   `ArchiveIndex.Warnings` to every sink as an issue, and the consumers treat an issue as an incomplete or failed
   listing: file-list export refuses, comparisons refuse, Find marks its result incomplete, Unpack asks, a folder
   copy ends with issues.
5. Captured inputs carry a Unix mode but no Windows attributes (`ArchiveTransformInput`; the Windows capture gives a
   file the fixed mode 0x1A4 although it holds the file's attributes).
6. A worker refusal is one `ArchiveWriteReason`; there is no per-condition wording.
7. The assessment wire has no place for a fact that is not part of the manifest digests.
8. No runtime switch disables a format; `ArchiveWriteRoutes.Qualified` is the only list.
9. `eng/validation/validate-release-issue-register.py` takes no argument and validates only `docs/release/1.0.0`.
10. An archive panel has no column for a member's details text: the Details column exists only in fixed layouts.
11. When the folder a tab shows no longer exists in its archive after a change, the tab keeps its rows and reports a
    failed refresh; leaving a vanished folder exists for folders on disk only.

### 2.4 Verified seams

Every place where a new `ArchiveKind` or `ArchiveWriteFormat` value is routed, defaulted, listed or persisted, and
every other place this plan changes. "Row" is the survey's identifier, kept so that reviews can trace it; a row named
N… was found by the independent review and has no survey identifier. The CAB change of each row belongs to the
package named. A row matches the code when the named member exists and behaves as "Today" says; a moved line is not
a mismatch.

Historical survey identifiers for sites then classified format-agnostic (the working paper's per-ID symbol map is absent from this checkout): C17, C21, C24 to C26, C35, C37, C45, C47, C50, C56, C62, C66
to C69, C71, C73 to C83, C87 to C101, A08, A10, A11, A13, A22, A28, A29, W04, W05, W08 to W13, W15, P03, P04, P06 to
P09, P12, P19, P23, P37 to P52, P54 to P56, P58, O02, O03, E03, E18.

Use named seams and observable callers for the baseline check. `ContentSignature` already carves `MSCF` and `IconProvider.ArchiveExt` already includes `cab`. `ZipProvider` has a separate scheme and `JobExecutors.CreateFor` handles its Test requests. `ArchiveWriteRoutes.Qualified` controls the existing ten formats on three platform/filesystem pairs. The package-specific old-value, route, provider and native job tests in `TESTS.md` §§2.1, 5.7 and 9 pin these outcomes. The old identifiers add no unnamed implementation or release prerequisite.

**Read side**

| Row | Place | Today | CAB change | Package |
|---|---|---|---|---|
| A01 | `ArchiveFormats.cs`, enum `ArchiveKind` | 12 members, implicit values, names persisted in `Location.Session` | Append `Cab`, then `EmbeddedCabinets`, after `DiscImage` (D-R01) | WP-0A |
| A02, A03 | `ArchiveFormats.Suffixes`, `ByName` | 23 suffixes | Add `(".cab", ArchiveKind.Cab)` (D-R02) | WP-R3 |
| A04 | `ArchiveFormats.BySignature` | `return null` for `MSCF` | `MSCF` at 0 with bytes 24, 25 = `03 01` → `Cab`. After every existing test: `4D 5A` at 0, or the compound-file signature at 0 → `EmbeddedCabinets` (D-R02, D-E04) | WP-R3, WP-E2 |
| A05 | `ArchiveFormats.Describe` | `_ => "disc image"` | Explicit arms: `Cab => "CAB"`, `EmbeddedCabinets => "cabinets inside a file"`, `DiscImage => "disc image"`, `_ => throw new ArgumentOutOfRangeException` (CAB-D-20, CAB-D-22) | WP-0A |
| A06 | `ArchiveFormats.Open(path, kind, displayName, verifyOpened)` | `_ => new DiscImageReader` | Gains `CancellationToken ct = default` and, in WP-R4, `bool allowCabSiblings = false` for CAB scopes (§5.2.6). Explicit arms: `Cab => Cab.CabReader.Open(path, verifyOpened, ct, allowCabSiblings)`, `EmbeddedCabinets => Cab.EmbeddedCabinetHostReader.Open(path, verifyOpened, ct, allowCabSiblings)`, `DiscImage => new DiscImageReader(…)`, `_ => throw new InvalidDataException("This file is not in an archive format FileCat reads.")`. Until WP-R3 and WP-E2 land, the two new arms throw that same exception | WP-0A, WP-R3, WP-E2 |
| A07 | `SingleStreamReader.List` allowlist | four kinds | No change (the allowlist already refuses others) | — |
| A09 | `ArchiveProvider.ForFile` | stores the kind name | No change | — |
| A12 | `ArchiveProvider.GetIndex` parse of `Session` | `Enum.TryParse` without `Enum.IsDefined` | All four parse sites call one new method, `ArchiveFormats.KindOf(string? session, string fileName)` (§5.2.7). `GetIndex` passes its token to `ArchiveFormats.Open` | WP-0A |
| A14, A15 | `GetIndex` → `KeepVolumes(…, kind == ArchiveKind.Rar ? path : null)`; `VerifyVolumePaths` | RAR-only re-discovery | Third parameter becomes `Func<IReadOnlyList<string>>? rediscover` (§5.2.6) | WP-R4 |
| A16 | `ArchiveIndex.RequireRevision` | `Problem` from the listing state | `Problem` also takes the reader's write refusal (§5.2.5) | WP-W7 |
| A17, A26 | `GetCapabilities`, `ExplainUnavailable`, `ReadOnlyReason` | generic reasons | §5.2.5: no `CreateDirectory` for a cabinet (CAB-OP-08); `TransferTarget` withheld and the CAB-RO text given when the listed cabinet has a header-level refusal; CAB-H-08 for the host listing | WP-W7 (CAB-H-08: WP-E2) |
| A18 to A20 | `ArchiveProvider.Editing.cs` `ReaderKind` | nine arms, default throws | Add `ArchiveWriteFormat.Cab => ArchiveKind.Cab` | WP-W7 |
| A21, P10, P53 | `HasPasswordPreparation`; `PrepareArchiveReadNavigationAsync` | RAR and 7z; "not RAR means 7z" | No CAB entry (a cabinet has no password). P10's ternary becomes a `switch` with `Rar`, `SevenZip` and `_ => throw new NotSupportedException` | WP-0A |
| A23 | `ArchiveProvider.WriteProfiles` | nine keys | Add `[ArchiveKind.Cab] = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3)` (D-W02) | WP-W7 |
| A24 | `IsStandaloneTarget` | false for others | No change | — |
| A25 | `TryGetWriteTarget` | `Enum.TryParse` + `IsDefined` | Uses `ArchiveFormats.KindOf`; no other change (an embedded cabinet's container is not a file-system location, so the first condition already refuses it) | WP-0A |
| A27 | `PasswordMemberReader.Open` | default throws | No change | — |
| C85, P24 | `JobExecutors.CreateFor` (`JobKind.ArchiveTest`); `MainViewModel.TestArchives` | ZIP only | §5.2.8 | WP-R5 |
| P25 | `OpenCreatedArchiveAsync` | unknown suffix opens as ZIP | No change: `.cab` is known to `ByName` after WP-R3 | — |
| P27 | `MainViewModel.UnpackAsync` | an archive without members: the notice "… has no members to extract.", shown as an error with the warnings appended when the listing gave warnings | Unpack's `CollectSink` implements `ReportNote` and keeps the notes. For an archive without members whose listing gave notes and no warning, the notice is the notes, joined by one space, in place of that sentence (a later cabinet of a set, CAB-N-08) | WP-R4 |
| P26 | `MainViewModel.TryOpenAsArchiveAsync` | by signature | Probes an `EmbeddedCabinets` candidate before navigating (`EMBEDDED_AND_SIGNATURES.md` §2.6) | WP-E2 |
| P57 | Find tooltip | names four formats | Text change (CAB-F-01) | WP-R3 |
| C92 | `AnalysisClassification.Build` | `cab` is "other" | Add `cab` to the `archive` family (the family also feeds the Downloads recipe, `AnalysisRecipes`) | WP-R3 |
| C102 | `CommandRegistry` descriptions and keywords | `TestArchive` and `Enter` have no description; Pack's says "into a new ZIP file" | `UI_TEXT.md` §6: CAB-C-01, CAB-C-02, CAB-C-05 (WP-R5); CAB-C-03, CAB-C-06 (WP-E2); CAB-C-04, CAB-C-07 (WP-W8) | as named |
| N1 | `IEnumerationSink` (`Core/Resources/ResourceProvider.cs`); `ArchiveProvider.EnumerateAsync`; `ListingModel`'s sink; `TabViewModel` where it sets `Banner` from `Listing.Issues`; `FileListControl.DescribeListingState` | Issues only | The notes channel of §5.2.4 | WP-R3 |
| N2 | `ColumnProfileSet.Choices` and `Create` (`App/Controls/Columns.cs`) | Details column only in fixed layouts | A selectable "Details" column (§5.2.4) | WP-R3 |
| N3 | `ArchiveProvider.GetIndex` → `ArchiveIndex.Build(reader, fi.Length, ct)` | The opened file's length is the expansion limit's denominator | The reader's `ArchiveLength` when it implements `IArchiveLength` (§5.2.6) | WP-R4 |
| N4 | `Inspectors.Inspect` (`Core/Inspect/Inspection.cs`); `ViewerWindow` where it opens Info by itself for a program (`IsExecutable`) | Seven inspectors; Info by itself for programs | `CabInspector.Inspect` after `ApkInspector.Inspect`; Info by itself also when `CabHeader.LooksLikeCabinet(prefix)` (§5.2.9) | WP-R6 |
| N5 | `TabViewModel` refresh failure and `ArchiveProvider.EnumerateAsync` | An archive folder that vanished keeps its rows | §5.8.4 returns the nearest confirmed parent through either archive provider's complete index, with CAB-N-09 | WP-W8 |
| N6 | `ArchiveFormats.OpenShared`; `UnixFiles.OpenRegularFileForRead` | Follow a final link | New directory-relative `ArchiveFormats.OpenSharedNoFollow` for implicit siblings (§5.2.6) | WP-R4 |

**Write side**

| Row | Place | Today | CAB change | Package |
|---|---|---|---|---|
| C01 | enum `ArchiveWriteFormat` | 0 to 9 | Add `Cab = 10` (D-W01) | WP-0A |
| C02 to C05 | `ArchiveWriteProfile` constructor | version 2 `_ => false`; version 1 default accepts any new member at level 0 | Version 2: explicit `Cab` arm (§5.5.1), which returns false until WP-W1 gives it its rule. Version 1: `Cab` added to the existing refusal, so `new ArchiveWriteProfile(ArchiveWriteFormat.Cab)` throws `InvalidRequest` | WP-0A (the refusal, and the arm that returns false), WP-W1 (the arm's rule) |
| C06 | profile factories | `ForSevenZip`, `ForRar5` | Add `ForCab` (§5.5.1) | WP-W1 |
| C07 to C10 | `ArchiveWriteProfileEncoding` | 13 slots; the per-format code is in `Write` and in `Decode`, whose version-2 default throws | `Cab` arm in `Write` and in `Decode` (§5.5.1); the JSON form follows from the 13 slots; lengths unchanged | WP-W1 |
| C11 | `ArchiveAssessmentClient` source passes | 7z 5, else 4 | `switch`: `SevenZip => 5`, `Cab => 4`, the nine others named `=> 4`, `_ => throw` | WP-W1 |
| C12 | `ArchiveAssessmentWire.ReadCatalog`; `ArchiveAssessmentClient` member loop | Only TAR requires `CatalogRevision == SourceSha256` here; other checks are generic | Require this equality for CAB and validate the CAB-specific counts, folder/member mapping and witnesses of §5.9.2 before accepting the response | WP-W3 |
| C13 | Assessment hello (`ArchiveAssessmentWire`) | record schema 1 | Record schema 2 (§5.9.2) | WP-W3 |
| C14 | `ArchiveCapturedInputs.CreatePlan` | `_ =>` TAR planner | Add `ArchiveWriteFormat.Cab => ArchiveCabTransformPlan.CreateCaptured(…)`; the TAR arm names its four formats; `_ => throw Invalid()`. Until WP-W5 the `Cab` arm exists and throws `Invalid()` | WP-0A (the default, and the arm that throws), WP-W5 (the arm's body) |
| C15, C16 | `ArchiveJobBackends` | per-format dictionary | No change | — |
| C18 | `ArchiveJobPassword.ValidateEncoding` | default throws "unavailable for this archive format" | No change (correct for CAB) | — |
| C19 | `ArchiveJournaledSnapshotPreparation` allowlist; its assessment of the retained snapshot | ten formats | Add `Cab`; a CAB refusal of that assessment is worded (§5.8.3) | WP-W7 |
| C20 | `ArchiveNativeJobBackend` constructor allowlist | seven container formats | Add `Cab` | WP-W7 |
| C22 | `ArchiveNativeJobBackend.Execute` and `ExecuteCore` | `Execute` words an `ArchiveWriteException` unless a text is attached | `Execute` is unchanged. `ExecuteCore`: wording of a refused source assessment (§5.8.3); the questions and consents of §5.8.1 | WP-W7 |
| C23, C54, C55 | 7z timestamp precision question | 7z only | No change for 7z. CAB's own review parts: §5.8.1 | WP-W7 |
| C27 to C32 | `ArchiveStandalone` | three formats | No change (`Cab` is a container) | — |
| C33, C34, C36 | `ArchiveTarFeatures`, TAR planner guard | default arms refuse | No change | — |
| C38 to C40 | `ArchiveTargetReview` | container path through C14; `ReviewAsync` assesses the target | `ReviewAsync` words a CAB refusal of its first assessment call (§5.8.3; its retry is for RAR5 and 7z only). Nothing else beyond C14 | WP-W7 |
| C41, C42, C43 | `ArchiveTransformClient` pass counts | Tar 3, 7z 6, else 4; RAR5 2, BCJ2 4, else 1 | `switch` with every format named: source passes `Cab => 5`; input passes `Cab => 1`; `_ => throw` (D-W11) | WP-W1 |
| C44, C49 | `MinimumOutputLength` | default throws | Add `ArchiveWriteFormat.Cab => 36` | WP-W1 |
| C46 | `ArchiveTransformWire.OutputBound(plan)` | by planner type, default throws | Add `ArchiveCabTransformPlan cab => ArchiveCabTransformPlan.OutputBound(cab)` | WP-W5 |
| C48 | `ArchiveTransformWire.ReadRequest` allowlist | ten formats | Add `Cab` | WP-W6 |
| C51 | Transform hello and `TransformInput` record (`ArchiveTransformWire`) | generation 4; record schema 3 | Generation 5; record schema 4 (§5.9.1) | WP-W2 |
| C52, C53 | `ArchiveVerificationClient.VerifyAsync` | allowlist, then if-chain ending in TAR | Add `Cab` to the allowlist and an explicit arm `else if (… == Cab) ArchiveCabFeatures.Validate(expected.Features, expected.Members.Count)` with mandatory folder partition and the §5.6 physical checks before publication; the final `else` becomes an explicit TAR-family test followed by `else throw` | WP-0A (final else), WP-W3 (arm) |
| C57, C58 | `ArchiveWriteMessages.ForUser`, `Name(ArchiveWriteFormat?)` | `_ => "archive"` | `Cab => "cabinet"`; every other member named; `null => "archive"`; `_ => throw`. New `ArchiveWriteMessages.Attached` (§5.8.3) | WP-0A (name), WP-W7 |
| C59 to C61 | `ArchiveWriteRoutes.Qualified` | 30 rows | One CAB row per route listed in the owner's decision, at most three, added in WP-X4 | WP-X4 |
| C63 | `ArchiveRouteEvidence` | the ten formats' evidence IDs | The CAB IDs and the `/r2` IDs of D-X03 | WP-X4 |
| C64, C65, O01, P02 | platform backend factories | throw through C20 | No change beyond C20 | — |
| C70, C72 | `EditSessionRecord.HasValidShape` allowlist; `session.json` stores the format name and the profile | seven formats | Add `Cab` (D-W13) | WP-W7 |
| C84, C86 | legacy ZIP writer for plans without a profile | — | No change; a CAB plan always carries a profile | — |
| W01 | `ArchiveAssessmentWorker.Run` allowlist | seven formats + standalone | Add `Cab` | WP-W3 |
| W02, W06 | password frames | 7z, RAR5 | No change | — |
| W03 | `ArchiveAssessmentWorker.Run` dispatch | if-chain ending in TAR + Zstandard | Add an explicit `Cab` branch before the TAR family; the innermost `else` becomes `else if (TarZstd)` followed by `else throw` | WP-0A (default), WP-W3 (branch) |
| W07 | `ArchiveTransformWorker.RunAfterIsolation` | if-chain; outer `else` is the TAR family | Add an explicit `Cab` branch; the TAR branch tests its four formats | WP-0A (default), WP-W6 (branch) |
| W14 | `FileCat.Archives.Writing.csproj` | compiles `../FileCat.Archives/Writing/*.cs` | New files placed per §5.1 | each package |
| P01 | `AppServices.QualificationBackends` | nine formats | Add `Cab` | WP-W7 |
| P05 | `ArchiveCleanupReview.CommonScope` | nine formats | Add `Cab` | WP-W7 |
| P11, P13 | `MainViewModel.ArchiveEdits.cs` | nine-arm switch, default throws | Add `ArchiveWriteFormat.Cab => ArchiveKind.Cab` | WP-W7 |
| P15 | `MainViewModel.PrepareNativeArchiveCommandAsync` | Rebuilds a saved edit profile from six fields (`Format`, `Version`, `CompressionLevel`, `DictionaryBytes`, `SevenZip`, `Rar5`); words a refusal with `ForUser` | The copy also passes `cab: requestedProfile.Cab`; the refusal shows an attached text first (§5.8.3) | WP-W1 (copy), WP-W7 (text) |
| P14, P16 to P18, P22 | other member commands | — | The signature hints of §5.8.1 in the delete, rename and commit confirmations | WP-W8 |
| P21 | `MainViewModel.PackAsync`, branch for an existing target | Reviews and submits with the dialog's profile; question "Add … to …?"; refusal text ends with a password sentence | §5.8.2: for `Cab` the profile is `ForCab(Preserve, level: 3)`, the question is CAB-P-07, and the password sentence is left out | WP-W8 |
| P20, P28 to P36 | `ArchiveCreationFormat.All` and the dialog's switches | ten formats | §5.8.2 | WP-W8 |
| P59 | dialog option labels | 7z only | New CAB rows (`UI_TEXT.md` §3) | WP-W8 |
| N7 | `ArchiveFileObservation` and its `Input(id)`; `ArchiveTransformWire`, where a request's inputs are copied under aliases and where a request is read | Inputs are built field by field | `DosAttributes` is carried at each of them (§5.9.1) | WP-W2 |
| N8 | `ArchiveTransformInvocation`; `ArchiveTransformClient.RebuildAsync` | The processor allowance comes from `ArchiveAssessmentClient.CpuAllowance` alone | `ExtraCpu` (§7.2) | WP-W5 |
| N9 | `ArchiveWorkflowReview.Prepare`, `CreatePlan`, `CreateSelectedPlan`; `ArchiveNativeMoveSources.Remove` | — | §5.8.1 | WP-W7 |
| N12 | `ArchiveIndex.Extract`/`OpenFor`, `ProgressiveContent.Dispose` and the content consumers in §5.2.3 | Small members are extracted eagerly, reader opens receive `CancellationToken.None` and closing the underlying stream takes the shared gate | CAB-only operation token and cumulative replay allowance | WP-R3 |
| N13 | `SaveSessionCopyAsync`, `PublishSaveCopy`, `IEditCopyPublisher` and `WindowsFileOperations.PublishEditCopyCore` | A staged edit copy can replace a chosen existing destination | Propagate and enforce CAB's no-replace publication mode at the final native operation | WP-W8 |
| N10 | `PackEstimate.Measure` (`App/Services`) | Returns a text | Returns the counted numbers as well (§5.8.2) | WP-W8 |
| E01, E02 | `eng/ArchiveReleaseManifest/Program.cs` `Profiles` | `Enum.GetValues`, `_ => new(format)` | WP-0A: `ArchiveWriteFormat.Cab => null`, and a null profile is skipped, so the tool keeps working on every commit. WP-W1: `Cab => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, windowExponent: 21, level: 2)`; the eight version-1 formats named; `_ => throw` | WP-0A, WP-W1 |
| E04 to E10 | fuzz harness registries, defaults and instrumentation filters (`ArchiveFuzzHarness/Program.cs`) | — | New targets (§7.4); every `_ =>` default that binds a type or target by name gets an explicit arm for each existing name and `_ => throw`; the instrumentation filters gain the CAB namespaces | WP-R7, WP-W9 and the extras' packages |
| N11 | `src/FileCat.Archives/FileCat.Archives.csproj`, `InternalsVisibleTo` | `FileCat.Core.Tests`, `FileCat`, `FileCat.App.Tests` | Add `FileCat.ArchiveFuzzHarness`, as `FileCat.Core.csproj` has it, so that the CAB fuzz targets can implement the internal file and block interfaces (§7.4) | WP-R7 |
| E11, E12, E14 | macOS VM probes, oracle scripts, soak and guest scripts | fixed lists | CAB entries per `TESTS.md` §8 | WP-W10 |
| E13 | `verify_profile_contracts.py` | 60 profiles | 60 + the CAB profiles of `TESTS.md` §5.1 | WP-W1 |
| E15 | `.github/workflows/ci.yml`, macOS Core partition | Two filters over `SevenZip`, `Rar`, `ArchivePassword`: one excludes them (`FullyQualifiedName!~…` joined by `&`), one selects them (`FullyQualifiedName~…` joined by `|`) | The excluding filter gains `&FullyQualifiedName!~Cab`; the selecting filter gains `|FullyQualifiedName~Cab`; population floors per §8.5 item 11 | WP-R3 (filters); WP-R7 and WP-X2 (floors) |
| E16, E17 | release manifest evidence list; `test_manifest_edit_binding.py` | 9 evidence entries | WP-X1 adds the pre-list checker of §9. WP-X4 binds final candidate contents, with 9 plus the count of approved CAB routes in the normal pin test (12 if all three) | WP-X1, WP-X4 |

**Tests that pin lists or values** and change with CAB are listed in `TESTS.md` §9, each with its new expected value.

**One test per enum** (WP-0A; `TESTS.md` §2.1): `ArchiveKindCoverageTests.Every_kind_has_an_explicit_arm` and
`ArchiveWriteFormatCoverageTests.Every_format_has_an_explicit_arm` call each switch and chain above with every defined
value and with one undefined value (cast from 999). They fail when a defined value does not give the outcome that
the table of `TESTS.md` §2.1 lists for it at that package, or when the undefined value does not throw. Where a row's
CAB code arrives in a later package, WP-0A adds the explicit `Cab` arm with a throwing or refusing body (rows A06,
C02 to C05 and C14 say so), so that from WP-0A on no defined value is served by a default arm that returns a
result; the later package replaces the body and the table's expected outcome. A default arm that throws may still
serve `Cab` until the package of its row (rows C44, C49 and A18 to A20); the table of `TESTS.md` §2.1 lists that
outcome and decides. The throwing defaults that this plan adds throw as follows: `ArgumentOutOfRangeException`
with the parameter's name in `ArchiveFormats.Describe`, in `ArchiveWriteMessages.Name` and in the release-manifest
tool's `Profiles`; in `ArchiveVerificationClient.VerifyAsync`, `ArchiveAssessmentWorker.Run` and
`ArchiveTransformWorker.RunAfterIsolation` the exception that the same file already throws for a profile it does
not implement (`ArchiveWriteException` with `UnsupportedFeature` and that file's existing text, which ends in
"has not been implemented.").

## 3. Capability matrix and behavior tables

### 3.1 Capabilities by kind of cabinet

"Plain" is a `.cab` file on a local or network file system that is not a member of a set. "Set member" has header
flag 0x0001 or 0x0002. "Embedded" is a cabinet reached through an `.exe` or `.msi` (stage 2). "Nested" is a cabinet
that is a member of another archive.

| Capability | Plain | Set member | Embedded | Nested | Stage |
|---|---|---|---|---|---|
| List, view (F3), copy out (F5), Unpack, drag out | Yes | Yes: the whole set through its first reachable cabinet (§3.2) | Yes | Yes | 1 (embedded: 2) |
| Find inside archives | Yes | Yes; each set once, through its first reachable cabinet (D-R09) | No (D-E04) | No (existing rule) | 1 |
| Open by name (the Enter key on the file) | `.cab` | `.cab` | No: Enter on an `.exe` or `.msi` opens the file through the system, as today | `.cab` member | 1 |
| Open by signature (Ctrl+PgDn) | Yes | Yes | Yes, local files only | No (needs a local path; existing rule) | 1, 2 |
| Test archive | Yes | Yes: the whole set through its first reachable cabinet; a later cabinet reports CAB-T-12 only after confirmed coverage (§5.2.8) | No (CAB-T-14) | No (CAB-T-14) | 1 |
| Info view (viewer, Info mode, on the cabinet) | Yes | Yes | Yes (F3 on the member of the host listing), without Windows verification | Yes, without Windows verification | 1 (embedded: 2) |
| Windows signature verification | Local files on Windows | Same | No | No | 2 |
| Create with Pack | Yes | Never | Never | Never | 3 |
| Change (F5 in, F6 in, F8, F2, F4 commit, Pack onto it) | Yes, on a listed route | Never (CAB-RO-01) | Never (the existing reason "Archives inside other archives are read-only."; for the host listing CAB-H-08) | Never (the same existing reason) | 3 |
| Create directory (F7) | Never (CAB-OP-08) | Never (CAB-OP-08) | Never (CAB-OP-08) | Never (CAB-OP-08) | 3; before it the existing read-only reason |

Writing is offered only on the routes of `ArchiveWriteRoutes.Qualified`; on every other runtime and file system a
cabinet is read-only with the existing route reason.

### 3.2 Reading: operation × condition

"Listed" means the row appears. "Fails" means that opening the file's content throws `InvalidDataException` with the
text named. A *note* is shown in the panel, and Unpack uses it only to say why an archive has no members; a *warning* makes the listing incomplete for every consumer
(§5.2.4). Text IDs are in `UI_TEXT.md`.

| Condition | Listing | View, copy out, Unpack | Find | Test |
|---|---|---|---|---|
| Sound cabinet | Complete | Yes | Yes | CAB-T-01 for its files; the job ends as completed |
| Blocks without a checksum (`csum` 0) | Complete; nothing said | Yes | Yes | CAB-T-02 for files whose required data or compression history includes such a block; the job ends with a warning |
| Checksum mismatch, decoder error or missing data in block *k* of a CAB folder | Complete (the listing does not decode data) | For every method: files that end before block *k* are read; every other file of that CAB folder fails with the block's error (CAB-E-DATA for a checksum, CAB-E-BLOCK for an impossible size, CAB-E-RUN for a record that lies beyond the end of the file, or the decoder's own text) | Names found | CAB-T-03 for each failing file; the cabinet's root fails, and the job's state follows the existing rule (failed when no file passed or was skipped, otherwise completed with issues) |
| A CAB folder whose block run cannot fit before the next CAB folder's data or the end of the file (`FORMAT.md` A.1) | Complete | Files of that CAB folder fail (CAB-E-RUN) | Names found | CAB-T-03 |
| File table cut short, or an entry that does not fit, has no NUL within 256 bytes or has an empty name | Entries before the damage are listed; warning CAB-N-07 | Listed files as above | Listed names | CAB-T-04 |
| Header damage: no cabinet signature, a header cut short, tables outside the file, a neighbour name without an end | The cabinet does not open: CAB-E-NOTCAB with its detail | — | Not searched | One Error line (CAB-T-03) with the same text; that source's root fails and the other sources are still tested (§5.2.8) |
| A file that starts with `ISc(` under the name `.cab` | Does not open: CAB-E-ISCAB | — | Not searched | One Error line (CAB-T-03) with the same text; that source's root fails and the other sources are still tested (§5.2.8) |
| File range outside its CAB folder, CAB folder index out of range, continuation marker without the set flag | Listed | That file fails (CAB-E-RANGE) | Yes | CAB-T-03 |
| Unknown method (4 to 15), LZX window outside 15 to 21, Quantum memory outside 10 to 21 | Listed | Files of that CAB folder fail (CAB-E-METHOD) | Yes | CAB-T-05; warning |
| Quantum CAB folder (never decoded, OQ-1) | Listed | Files of that CAB folder fail (CAB-E-QTM-NONE) | Yes | CAB-T-05; warning |
| Block with `cbData` above the FDI limit of its method but at most 65,535 | Listed | Decoded (D-R08) | Yes | CAB-T-06 |
| Block with `cbUncomp` above 32,768, or 0 where no continuation is allowed | Listed | Damage from that block on (CAB-E-BLOCK) | Yes | CAB-T-03 |
| Data that does not decode in a cabinet with reserve fields (what an encrypted cabinet looks like) | Listed | Fails as damage; CAB-E-RESERVE is appended to the text | Yes | CAB-T-03 with the same addition |
| Unsafe or control-bearing name (`FORMAT.md` A.6) | Listed. The existing index marks rooted/drive paths, traversal and leaf names rejected by `SafeNames.Validate` unavailable. On Windows the leaf checks include U+0001–U+001F, reserved device names and a trailing dot or space. Linux and macOS allow those examples. U+007F–U+009F can be read on all three platforms. The panel escapes control characters. | Available members open under their original names. Unavailable members give the existing refusal. Strict mutation applies its own cross-platform name checks (§4.5). | Listed names | Content is still tested |
| Name with a byte above 0x7F and no UTF-8 flag | Listed with the code page 1252 reading; note CAB-N-03 | Yes, under the name shown | By the shown name | Yes |
| Flagged name that is not valid UTF-8 | Listed with the code page 1252 reading; note CAB-N-05 | Yes | By the shown name | Yes |
| Two entries with the same name | Both listed with occurrence numbers and the existing duplicate warning | Each by its occurrence | Both | Both |
| Overlapping file ranges, gaps between ranges, unknown flag or attribute bits, data after the cabinet | Listed (FDI reads them: EX5-8, EX5-9); the Info view shows flags, attribute bits and trailing data | Each file from its own range | Yes | Yes |
| More than 1,000,000 entries | One cabinet cannot reach the index limit (it holds at most 65,535 files). A set can: the resolver stops opening cabinets before the set's file entries pass the index limit, and the set is listed as incomplete (CAB-N-02 with the reason "the set has more entries than FileCat lists") | The files listed | The files listed | The files listed |
| First reachable cabinet of a complete set | Every file of the set once; note CAB-N-01 | Yes; a CAB folder is decoded across cabinets | Every file once | Whole set |
| Any other cabinet of a set | No files; note CAB-N-08 names the first reachable cabinet | Unpack shows the note and extracts nothing | Nothing | CAB-T-12 only after confirmed coverage in this job (§5.2.8), otherwise CAB-T-12w |
| First reachable cabinet of an incomplete set: a later cabinet is missing, unreadable, ambiguous or not coherent, or the cabinet itself has a "previous" flag whose earlier cabinet cannot be used (`FORMAT.md` A.8) | The files that start in the cabinets found, and the continuation entries of the first reachable cabinet; warning CAB-N-02 | Files whose CAB folder is present from its first block to the file's end: yes. Others fail (CAB-E-SET) | Listed names | CAB-T-07 once, with the set's reason and the number of files that cannot be read; those files get no line of their own and count as not checked |
| Signed cabinet | Complete; note CAB-N-06 (CAB-N-06w where the cabinet can be changed) | Yes | Yes | Tests the content and adds CAB-T-13 |
| Zero files (36-byte cabinet) | Empty listing | — | — | CAB-T-08 |
| `versionMajor.versionMinor` other than 1.3 | Does not open: CAB-E-VERSION; by signature: not recognized | — | — | Same error |

Extraction metadata on every platform (D-R11): the file's modification time is set from the cabinet's date and time
(existing rule for all archives); no attribute is applied; `_A_EXEC` is shown as "run after extraction" and never
acted on; the outermost file's origin mark is propagated (existing rule).

### 3.3 Writing: operation × condition

Every change rebuilds the whole cabinet through the existing staged, verified publication. "Raw" means the CAB
folder's `typeCompress`, folder reserve and `CFDATA` records are copied byte for byte. "Re-encode" means the CAB
folder's surviving content is decoded and compressed again with the same method and, for LZX, the same window, at
level 3 (D-W07). Operation refusals (CAB-OP-…) and read-only reasons (CAB-RO-…) are in §4.5.

| Operation | CAB folders with no change | CAB folder that loses or replaces a file | New files | Notes |
|---|---|---|---|---|
| Pack to a new cabinet | — | — | One CAB folder: the files in the order of their encoded names (§4.6 rule 4) | Method, window and level from the dialog (D-W03) |
| F5 or F6 into the cabinet, new names | Raw | — | One new CAB folder after the existing ones; its method is that of the last existing CAB folder with data whose method FileCat writes, else LZX window 21 (D-W07) | Zero-length files only: §4.6 rule 7 |
| F5 or F6 that replaces an existing file | Raw | Re-encode with the new content in the old file's position | As above for the other files | Attributes: `FORMAT.md` A.6 |
| F8 delete | Raw | Re-encode without the deleted files. A CAB folder left with no content is removed; zero-length files that remain in it follow §4.6 rule 7 | — | Deleting the last file leaves the header and any raw CAB folder without files (§4.6 rule 8); without those, the 36-byte cabinet plus any header reserve (EX6-4) |
| F2 rename of a file or directory | Raw: every CAB folder | — | — | Only `CFFILE` names and name flags change (`FORMAT.md` A.6, `TryRename`). F2 renames within one directory; no command moves a file between directories of an archive |
| F4 commit | Raw | Re-encode | — | Save copy of an edit session writes the edited file to a path outside the cabinet and does not change the cabinet (§5.8.1) |
| F7 | — | — | — | Unavailable, CAB-OP-08 (OD-5) |

| Condition of the existing cabinet | Effect on the operations above |
|---|---|
| Unsigned, no reserve fields, methods stored, MSZIP or LZX in any mix | All allowed |
| Header reserve only (`cbCFHeader` > 0, not a signature reference; `cbCFFolder` = `cbCFData` = 0) | All allowed; the header reserve bytes are copied exactly |
| Signed (signature layout of `FORMAT.md` A.9 with reserve sizes exactly 20, 0, 0) | All allowed after the consent CAB-RV-01 in the job; the result has no signature and no reserve fields (OD-3) |
| Signed with any other reserve sizes | Read-only, CAB-RO-14 |
| A broken signature reference | Read-only, CAB-RO-20 |
| `cbCFFolder` > 0 or `cbCFData` > 0 | Rename: allowed. Any change after which a CAB folder would be re-encoded, removed or created: refused, CAB-OP-06 (§4.6 rule 2), so that no reserved data is created or dropped (DF-7) |
| Quantum CAB folder | Not reached: a cabinet with a Quantum CAB folder is read-only (CAB-RO-18, DF-1) |
| Set member | Read-only, CAB-RO-01 (OD-4) |
| Any strict-catalog refusal of §4.5 | Read-only with that reason |
| Blocks without a checksum | Allowed; review line CAB-RV-04 when such a CAB folder is re-encoded |
| Duplicate names, names without a UTF-8 flag, names in UTF-8 | Allowed; names are kept byte for byte unless renamed (`FORMAT.md` A.6) |
| No files (the 36-byte cabinet) | Additions allowed |
| Signed only through a Windows catalog | Allowed without a question: the file carries no signature (`EMBEDDED_AND_SIGNATURES.md` §3.6) |

### 3.4 Directories

A cabinet has no directory entries; a directory exists while a file's name has it as a prefix.

| Action | Behavior |
|---|---|
| Listing | Directories are implied by names (existing `ArchiveIndex` rule); a directory has no time and no attributes |
| F7 inside a cabinet | Unavailable. `GetCapabilities` never grants `CreateDirectory` for `ArchiveKind.Cab`, and `ExplainUnavailable` returns CAB-OP-08 for every cabinet, whatever else is true of it (§5.2.5) |
| Rename a directory | A rename of every file below it; all CAB folders stay raw; refused as a whole if any new name is longer than 255 bytes (CAB-OP-02) |
| Delete a directory | A delete of every file below it |
| Last file leaves a directory | The directory is gone from the next listing; the job's review says so when it asks anything (CAB-RV-07), and a tab that showed the directory goes to the nearest one that still exists (CAB-N-09, §5.8.4) |
| Pack, F5 or F6 with a directory that contains files | The files are stored with their paths; the directory itself is not an entry and needs no review |
| Pack, F5 or F6 with directories that would hold no file in the cabinet | The job's review counts them (CAB-RV-02): they will not be stored. On consent the job continues without them. After F6 they and the directories above them remain at the source (D-W09) |
| Every input is a directory without files | Refused before any question, CAB-OP-09 |

## 4. Decision register

### 4.1 Owner decisions (recorded 23 November 2026; not reopened)

| ID | Decision |
|---|---|
| OD-1 | LZX writing ships in the first writing release, with a FileCat-owned MIT LZX encoder. FileCat creates stored, MSZIP and LZX cabinets. A change that touches an LZX CAB folder rebuilds it as LZX with the same window |
| OD-2 | At its best level FileCat's LZX output is at least as small as `makecab`'s at every window from 15 to 21, each window on its own, on a corpus fixed before tuning (text, x86 code built from this repository, already-compressed, repetitive and sparse data). Payload bytes are reported separately from the cabinet length. Per-file results are defined without inventing per-file sizes inside a shared CAB folder |
| OD-3 | A signed cabinet may be changed only after an explicit, danger-styled warning in the job's review. This covers every operation whose result replaces a signed cabinet or derives from one: F5, F6, F2 and F8 inside it, an F4 edit commit, and Save copy. The rebuilt cabinet has no signature and the unsigned shape. The consent is bound to the reviewed baseline and signature state and is never stored |
| OD-4 | FileCat reads whole sets and writes single cabinets. A cabinet with a set flag refuses changes, with a reason |
| OD-5 | Empty directories: warn, then continue. F7 is unavailable, with an explanation |
| OD-6 | Windows attributes (read-only, hidden, system, archive) are kept on Pack on Windows. This changes a shared contract, so the ten shipped formats are re-qualified |
| OD-7 | CAB targets a release after 1.0. The 1.0 register is unchanged |
| OD-8 | Extras: signature details (Windows verifies natively; Linux and macOS say "not checked"); cabinets inside `.exe` and `.msi`, read-only. OD-8 also asked for Quantum decoding from license-clean sources; the owner's decision of 1 December 2026 removed it (OQ-1) |

### 4.2 Defaults the planning prompt set for unanswered questions

| ID | Default |
|---|---|
| DF-1 | No Quantum reading or writing. FileCat has no Quantum decoder (OQ-1, 1 December 2026): a Quantum CAB folder is listed, its files fail with CAB-E-QTM-NONE and its cabinet is read-only (CAB-RO-18) |
| DF-2 | No conversion of an existing CAB folder to another method |
| DF-3 | Embedded and nested cabinets are never written, by construction |
| DF-4 | `_A_EXEC` is never set on a new file, kept on an untouched file, and a replaced file keeps the old entry's bit |
| DF-5 | A new name with a character outside ASCII is stored as UTF-8 with the 0x80 flag; a name of 256 bytes or more is refused |
| DF-6 | Signature checks never use the network |
| DF-7 | Nothing is dropped silently: reserve data, trailing data, bytes that belong to no file, unknown flags and unknown attribute bits are preserved exactly or the cabinet is read-only. The two exceptions, each behind a review, are the signature (OD-3) and empty directories (OD-5) |
| DF-8 | The Test command covers CAB through a path that does not depend on the ZIP executor |
| DF-9 | The reading release gate is one family fuzz floor (the archive-writing plan's §13.6), the interoperability corpus, and runs on the three platforms |
| DF-10 | File names inside an MSI's cabinet are shown as they are (File-table keys). `.msm` and `.msp` files are out of scope |
| DF-11 | No clean-room route that involves copyleft code |

### 4.3 Design decisions

"Depends on it" names what would have to change with the decision.

**Reading**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-R01 | `ArchiveKind` gets `Cab` and `EmbeddedCabinets`, appended after `DiscImage`, in that order | Names are persisted in `Location.Session`; values are implicit; appending changes no existing name or value. An older build that meets either name falls back to the file name and reports "This file is not in an archive format FileCat reads." | §5.10; WP-0A |
| D-R02 | `BySignature`: `MSCF` at offset 0 and bytes 24 and 25 equal to `03 01`. `ByName`: `.cab` only | FDI rejects every other version (EX5-8). Of 124 cabinets found on the planning machine, 118 are `.cab`; the others (`.devicemetadata-ms`, `.wixlib`) open with Ctrl+PgDn by signature (EX7-1). Registering more names would also make them nested-archive candidates by name | A02 to A04 |
| D-R03 | One name mapping, `CabNames`, with a fixed table for unflagged bytes (Windows code page 1252, EX14-9), strict UTF-8 for flagged names with fallback, `\` to `/`, and no dependency on culture, code-page providers or the operating system (`FORMAT.md` A.6). The user cannot choose another code page | The UI process and a worker must decode the same bytes identically. A choice of code page would make a member's identity depend on a setting; the bytes are preserved exactly whatever is shown, and note CAB-N-03 says which reading is shown and what it means for names made on a computer set to another language. OQ-8 offers the owner the alternative | `CabNames`; member identity in the manifest; OQ-8 |
| D-R04 | `MemberInfo`: `Path` = the raw path of D-R03; `Kind` = `File`; `Size` = `cbFile`; `CompressedSize` by §5.2.3 (known only for a file that is alone in its CAB folder, else −1); `ModifiedUtc` by `FORMAT.md` A.6; `Encrypted` = false; `LinkTarget` = null. A new optional last parameter `string? Details = null` carries CAB-D-10. `ArchiveMemberTag` gets the init-only property `MemberDetails`, and `DetailsText` returns the link target if there is one, else `MemberDetails`, else empty. The panel's Details column becomes selectable (§5.2.4) | A file's share of a shared CAB folder is not defined (OD-2). `IDisplayDetails` already carries a text to the row description; the addition is optional, so no existing reader changes. Hidden and system attributes do not set `EntryFlags.Hidden` (ZIP's rule) | §5.2.3, §5.2.4 |
| D-R05 | Access: one forward cursor per reader (`SharesCursor` is true). `Open(index)` decodes the member's CAB folder from its first block, or continues from the current position when the cursor is in the same CAB folder at or before the member's offset. In addition the reader keeps the decoded bytes of one CAB folder, the one last read, when everything its files need fits in C-CAB-FOLDER-CACHE (16 MiB); files of that CAB folder are then served from memory in any order | The RAR precedent for the cursor: extraction in archive order decodes each CAB folder once. The cache answers the common cabinet, one small CAB folder with many files, where a selection sorted by name would otherwise restart the decoder for every backward step; it also bounds what a hostile entry order can cost for small CAB folders. The operation's replay budget bounds repeated decoding across CAB folders and member opens of any size | §5.2.3; C-CAB-FOLDER-CACHE |
| D-R06 | Expansion: while a CAB folder is decoded, after every block, `produced > 64 MiB and produced / consumedCompressed > 1000` ends the read with the existing expansion text (`MemberLimits.ExpansionRatioText`); `consumedCompressed` counts payload bytes of this CAB folder so far. The provider's per-member `MemberLimits` apply unchanged; for a set their denominator is the set's total length (§5.2.6). In the strict catalog the same condition is `BudgetExceeded` | ADR-07's rule, applied per CAB folder as for a solid 7z folder. A high ratio is a budget matter, not damage, as in the existing strict streams | §5.2.2; §5.7.1 |
| D-R07 | Damage model of §3.2. A decoder error, a checksum mismatch or missing data marks the CAB folder damaged from that block on. The cursor is discarded, and a later request for a file that ends before the damaged block decodes again from the start and succeeds. A cache that was being filled keeps the bytes decoded before the damaged block together with the damage: files that end before it are served from the cache, the others fail with the block's error without another decoding | Decoder state carries forward in MSZIP and LZX. Stored blocks are independent, but after a damaged record the sizes that place the later ones cannot be trusted, and one rule for every method keeps the reader, the tester and the strict catalog in step | §5.2.3 |
| D-R08 | The reader accepts a block of any `cbData` up to 65,535 and any frame of 1 to 32,768 bytes; it requires `cbUncomp` ≤ 32,768. The strict catalog requires FDI's limits (`FORMAT.md` A.7) | Windows' limits are FDI's implementation limits, not format rules; reading more is harmless and bounded (a block decodes to at most 32,768 bytes). FileCat writes only what FDI accepts | C-CAB-BLOCK-READ |
| D-R09 | Sets: `FORMAT.md` A.8. A set is listed through its **first reachable cabinet**: the earliest cabinet reached by walking back through `szCabinetPrev` whose forward walk through `szCabinetNext` leads back to the opened cabinet. Opened through that cabinet, the listing holds every file of the set once. Opened through any other cabinet of the set, the listing is empty and carries note CAB-N-08, which names the first reachable cabinet. Find, Unpack and Test over a directory that holds a whole set therefore meet each file once, through one cabinet. A set that is not complete is listed with warning CAB-N-02 | Discovery is driven by header names, validated and confined to the directory. Windows' own `expand` refuses a middle cabinet on its own and `extrac32` starts from the first (EX2-15). Listing the whole set under every cabinet would show every file once per cabinet in Find and extract it once per cabinet in Unpack. The forward confirmation keeps a cabinet's own header from hiding it behind a set that does not contain it | `CabSetResolver`; CAB-N-01, CAB-N-02, CAB-N-08; P27 |
| D-R10 | Quantum: not decoded. FileCat lists Quantum files, refuses their content with CAB-E-QTM-NONE (`CabFolderDecoder` refuses method 2), and treats a cabinet that has a Quantum CAB folder as read-only (CAB-RO-18). The owner's decision of 1 December 2026 removed Quantum decoding (OQ-1; `CODECS.md` §6) | OD-8 as amended by OQ-1 | §4.5 |
| D-R11 | Extraction applies no CAB attribute on any platform and never acts on `_A_EXEC`; times as §3.2 | The extraction executor is shared by every provider and carries no attributes today; applying hidden or system attributes would hide extracted files. OQ-2 offers the alternative | OQ-2 |
| D-R12 | Consumers of the read API behave as in `TESTS.md` §4.1 (the table lists the panel, viewer, quick view, F5, Unpack, Find, search within results, nested archives in both directions, drag-out, file-list export, comparisons, Ctrl+PgDn, history and tabs, disk-space analysis). None needs CAB-specific code beyond the rows of §2.4. A note reaches two consumers: the panel, and Unpack, which uses it only to say why an archive has no members (row P27) | The provider contract is format-neutral; D-R16 keeps notes away from it | D-R16 |
| D-R13 | Test reads the header and tables, walks every block, checks each supplied checksum, decodes supported CAB folders and checks every file range. It reports the counts of `CODECS.md` §8, at most C-CAB-TEST-LINES damaged or unchecked member and unowned-folder details (CAB-T-03, CAB-T-05, CAB-T-15), and the applicable summary of `UI_TEXT.md` §8.3. A file that decodes successfully but depends on a block without a checksum yields the decoded-only warning. Test runs through `IArchiveTester` (§5.2.8). | CAB has no per-file checksum; a zero block checksum proves nothing, and Quantum data in particular decodes garbage without error (the planning prompt's observation) | §5.2.8 |
| D-R14 | The Info view is a new inspector, `CabInspector`, in `FileCat.Core`'s inspector chain. The structures it needs (`CabHeader`, `CabSignatureLocator`, `CabNames`) live in `FileCat.Core` (§5.1), so the chain does not reference `FileCat.Archives`. For a cabinet the viewer opens in Info mode by itself, as for a program | The chain is in Core. The header parser is small, bounded and shared by the reader, the strict catalog and the planner | §5.2.9 |
| D-R15 | Gate G-READ (§7.5). The in-process reader's bounds are those of §7.1 | DF-9; ADR-07 ("managed parsing under these limits stays in-process") | §7 |
| D-R16 | A listing note is not a warning. `ArchiveIndex` keeps notes apart from warnings; `IEnumerationSink` gets `ReportNote`, a member with an empty default body; `ArchiveProvider.EnumerateAsync` reports notes for the archive's root folder only; only the panel's sink and Unpack's keep them; the banner shows the last issue when there is one and the notes otherwise (§5.2.4) | Every existing consumer treats a listing issue as an incomplete or failed listing (gap 4): a signed cabinet, a set or a cabinet with legacy names would fail an export, look incomplete to Find and make Unpack ask | §5.2.4; every note text |

**Cabinets inside other files**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-E01 | An `.exe` or `.msi` opens as a read-only host listing of kind `ArchiveKind.EmbeddedCabinets`: `Location(Schemes.Archive, "", Location.FileSystem(path), "EmbeddedCabinets")`. Each cabinet found is a member of that listing with a deterministic name ending in `.cab` (`EMBEDDED_AND_SIGNATURES.md` §2.2 and §2.3). Entering a member is the existing nested-archive route: `Location(Schemes.Archive, "", hostLocation.WithPath(memberName))`, no session. The locator of an embedded cabinet is therefore the member name; no offset is persisted. The session string is exactly the kind name; every parser uses `ArchiveFormats.KindOf` | The nested route already has the spool, its limits, the refusal while elevated, EFS checks and origin-mark propagation, and its container is not a file-system location, so no write path exists. Persisted locations use the existing JSON form. An older build reports "This file is not in an archive format FileCat reads." | §5.3 |
| D-E02 | No write capability by construction: the cabinet's container is not a file-system location, so `TryGetWriteTarget` returns false at its first condition and `ReadOnlyReason` returns the existing nested reason; the host kind has no `WriteProfiles` entry and explains CAB-H-08; the strict catalog admits only a cabinet that starts at offset 0 of its file and ends at the file's end or at its signature. `TESTS.md` EmbeddedCabinetWriteRefusalTests proves that no location of either kind offers any write capability; the catalog's part is proven in stage 3 by `StrictCabCatalogTests` | DF-3 | G-EMB |
| D-E03 | Bytes: a PE resource or overlay cabinet is a range of the file; an MSI stream is read through its sector chain (`FORMAT.md` B.2). The host reader hands out a seekable read-only stream over the range or chain; the nested route then copies it to its private spool | MSI streams are not contiguous (EX9-4). The spool rules are the existing ones (8 GiB, four cached, depth 8, refused while elevated, EFS checks) | §5.3 |
| D-E04 | Entry: the command "Enter folder or archive" (Ctrl+PgDn) on a local file. The Enter key on `.exe` and `.msi` keeps its meaning: it opens the file through the system. Unpack and Find do not look inside `.exe` and `.msi` files. Before navigating, `TryOpenAsArchiveAsync` probes the file and, when it holds no cabinet, shows CAB-H-01 and stays | Unpack and Find choose archives by name; searching every program file would be slow and surprising | P26 |
| D-E05 | EXE discovery: `EMBEDDED_AND_SIGNATURES.md` §2.2 (resources of any type whose data begins with a valid cabinet header; cabinets in the overlay found by a bounded scan), under the budget of its §2.5 and at most C-HOST-CABS cabinets | EX8: IExpress stores its cabinet as `RT_RCDATA` named `CABINET` | WP-E1 |
| D-E06 | MSI discovery: `EMBEDDED_AND_SIGNATURES.md` §2.3 and `FORMAT.md` B.2, B.3 (root-level streams whose content begins with a valid cabinet header; external cabinets named by the `Media` table, resolved beside the package by the neighbour rules of `FORMAT.md` A.8), under the same budget | EX9; S-CFB; S-RMSI | WP-E1 |

**Signatures**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-S01 | Detection by `CabSignatureLocator` (`FORMAT.md` A.9). The PKCS #7 reader moves out of `PeInspector.Extras.cs` into `FileCat.Core.Inspect.AuthenticodeSignature`, used by both inspectors, with unchanged output for PE files (`EMBEDDED_AND_SIGNATURES.md` §3.1) | One reader, already bounded | WP-R6 |
| D-S02 | Windows verification runs in a process of its own: `FileCat.ShellHost.exe --verify-trust`, at low integrity, for one request, then it exits. Structure and flags: `EMBEDDED_AND_SIGNATURES.md` §3.3. FileCat leases the original viewer handle before parsing. It pins a local path to that same object, prevents write/delete sharing, checks the additional area digest and change token, and refuses a medium-integrity fallback or inconsistent reply. Time limit C-SIG-TIMEOUT; on expiry the process is ended and the state is "not checked" | Authenticode verification is a native parser of untrusted data, so it does not run in the FileCat process (ADR-06), and it does not run in the long-lived helper where third-party Shell handlers load. The check works at low integrity (EX13). Parity: trust is a property of the Windows trust store, which other platforms do not have (OD-8) | WP-S1; G-SIG |
| D-S03 | Checked: a cabinet that is a file on a local Windows file system, when its Info view is produced. Not checked: nested and embedded cabinets, network paths, and every cabinet on Linux and macOS | Windows verifies a file; spool copies are private and short-lived. Browsing never triggers a check | §5.4 |
| D-S04 | States and texts: `UI_TEXT.md` §5. No text says more than the check proves: an accepted signature is "accepted by Windows, revocation not checked"; the signer fields are always FileCat's own reading of the file (CAB-S-10); an unsigned cabinet says "no signature" on every platform | The check runs without the network and without revocation (DF-6); FileCat's parser is not the parser Windows verified with | `UI_TEXT.md` §5 |
| D-S05 | FileCat computes the cabinet's Authenticode digest itself (`FORMAT.md` A.9) on every platform, for cabinets up to C-SIG-DIGEST-MAX, and shows CAB-S-20, CAB-S-21 or CAB-S-22 | The rule reproduces all 90 signed cabinets examined (EX7-5) and is stated by two Apache-2.0 implementations (S-JSIGN, S-RELIC); FileCat's code is written from the layout description, not ported | WP-R6 |
| D-S06 | Signed fixtures: `TESTS.md` §3.6 (structural fixtures built in the tests with a key that exists only in memory; Windows' own cabinets read in place at test time; the `signtool` digest flow, machine-local) | No certificate store is touched | G-SIG |

**Writing**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-W01 | `ArchiveWriteFormat.Cab = 10` | Next free number; the number is on the wire, in sidecars and in journals | §5.10 |
| D-W02 | CAB uses profile **version 2** with the existing 52-byte layout and the existing 13 JSON field names. `level` = 0 to 3; `dictionary` = the LZX window in bytes, or 0; `codec` = `ArchiveCabMethod` (0 stored, 1 MSZIP, 3 LZX, 255 preserve); every other slot 0 (§5.5.1). `WriteProfiles[Cab]` is `ForCab(Preserve, level: 3)`: "keep each CAB folder's method". The strict catalog reports the requested profile for every admitted cabinet; a cabinet's methods are in its features, not in the profile | No fixed length, key count or offset in sidecars, origin evidence, creation metadata or journals changes. An older build refuses format 10 when it decodes the profile. A cabinet with mixed methods has no single profile, so the profile of an update says "preserve" | §5.5.1 |
| D-W03 | Pack: format name "CAB", extension `.cab`. Method choices: LZX (default), MSZIP, Stored. LZX window choices 32 KiB to 2 MiB, default 2 MiB. Levels: LZX "Normal" (2, default) and "Smaller (much slower)" (3); MSZIP "Normal" (2, default), "Fast" (1), "Smaller" (3); Stored none. No option for CAB folder grouping, reserves or signature space | LZX is the size-oriented choice; OD-2 compares the pinned corpus independently at each window. Actual sizes vary with the input | §5.8.2 |
| D-W04 | Member metadata holds the physical name, attributes and time. Features bind header facts, folder grouping, method and sizes. A separate witness carries a raw-folder hash, run length and both checksum counts | The parent compares planned structure with retained physical bytes, compares raw source/stage runs directly and checks encoded checksum fields. The fresh worker verifies decoded member digests | §5.6, §5.9.2 |
| D-W05 | CAB folders FileCat writes: at most C-CAB-FOLDERS-WRITE (1,024) per cabinet; the new files of one job form **one** new CAB folder of at most C-CAB-FOLDER-MAX bytes | The format's limits (`fci.h`, EX5-13). 1,024 bounds the features and the witness record; `makecab` cabinets have few CAB folders (EX7-1). A second new CAB folder could only be needed for more data than the output bound of D-W15 admits | §4.6 rule 4 |
| D-W06 | Output header and layout: `FORMAT.md` A.1 to A.4 (standard layout; `setID` and `iCabinet` kept on rebuild; reserve policy; checksums on every block FileCat encodes). FileCat creates a CAB folder without data only as the single CAB folder of a cabinet whose files are all empty | EX2, EX5-15, EX6 | §4.6 |
| D-W07 | Change rules of §4.6. Re-encoding uses the CAB folder's own method and window at level 3 | OD-1 preserves the method and window. The Best default uses the level tested for the OD-2 corpus target. Results for an individual update depend on the input. OQ-3 offers level 2 | §4.6; OQ-3 |
| D-W08 | Refusal words are chosen in the parent, without a change to the refusal frame: `CabRules` in `FileCat.Core` classifies header-level and block-level conditions; the strict catalog uses the same functions for admission; the parent uses them for wording, at listing time for header-level conditions and after a refused assessment of the source for the others (§4.5, §5.8.3). Refusals of the planner carry their own text | The parent never admits on its own reading. Sharing one implementation keeps the words and the admission in step | §5.8.3 |
| D-W09 | Directory inputs: a directory addition never becomes a member. One under whose name the plan's output holds at least one file is implicit; one with none is an omitted directory. The planner alone decides this (`OmittedDirectoryIds`), after conflicts are resolved; the job asks about their number (CAB-RV-02) before the work; on consent the plan is created with every directory addition kept as a used capture, and after a move the omitted directories and the directories above them stay at the source without a warning (§5.8.1). When the incoming items hold no file at all and the job has no edit, the review refuses before any question (CAB-OP-09), whether or not the cabinet holds files below those names: nothing would be stored | OD-5. Existing container planners require every captured directory to be used; an omitted directory must not be removed from the source | §5.8.1 |
| D-W10 | Attributes and times of written files: `FORMAT.md` A.6. The capture passes the bits 0x01, 0x02, 0x04, 0x20 in the new field `DosAttributes` (§5.9.1): on Windows the source file's attributes read through its open handle, on Linux and macOS 0x20 plus 0x01 for a file without the owner's write permission. An added or replaced file takes them. The working copy of an edit commit carries none, and the file then keeps the old entry's read-only, hidden and system bits | OD-6. A replacement by a copied file behaves like a copy over a file; an edited member keeps the attributes it had (OQ-9) | §5.9.1; OQ-9 |
| D-W11 | Budgets of §7.2: assessment 4 source passes; transform 5 source passes and 1 input pass; output bound by `ArchiveCabTransformPlan.OutputBound`; minimum output 36 bytes; a CAB-specific processor-time term for LZX encoding with a refusal before work when it cannot fit the worker's 2-hour ceiling (CAB-OP-10) | The shared formulas keep their values for the ten formats | §7.2 |
| D-W12 | Determinism: for the same profile, source bytes, inputs and edits, the header, tables, stored and LZX data are byte-identical on every platform. MSZIP data is not guaranteed identical across .NET versions. Nothing depends on identical compressed bytes of newly encoded CAB folders | The manifest binds content and metadata; witnesses bind raw CAB folders | `CODECS.md` §5.12 |
| D-W13 | Edit sessions store the format name `Cab`. F4 commits one `Replace` change. Save copy publishes the member under a fresh name with atomic no-replace semantics (§5.8.1). An older build reports an unsupported session and retains its working files | OQ-5 concerns the optional notice for a separate copy | OQ-5 |
| D-W14 | Code placement of §5.1: decoders, encoders, the strict catalog and the writer are in `src/FileCat.Archives/Writing/` (compiled into both assemblies); the browsing reader, set resolution, embedded locators and compound-file code are in `src/FileCat.Archives/Cab/` (browsing assembly only); structures, names, rules, texts, metadata, features and the planner are in `src/FileCat.Core/Archives/` | The worker roles call only `Writing/` and Core code; the `FileCat.Archives.Writing` build, which compiles those files alone, proves that they need no path probing, no PE or MSI parser and no signature code | §5.1 |
| D-W15 | A job is refused before any work when its worst-case output could pass the format's limit: `OutputBound` above C-CAB-MAX gives CAB-OP-04. The writer's own check of the real length stays as a guard | A cabinet that turns out too large after an hour of compression helps nobody; the worst case is known beforehand (stored 32,768, MSZIP 32,775, LZX 36,864 bytes per block). The cost: at most about 1.7 GiB of input into one LZX cabinet, just under 2 GiB into an MSZIP or stored one (§7.2) | §4.6 rule 10; §7.2; `docs/CAPABILITIES.md` |
| D-W16 | A rename keeps the bytes of every path segment the user did not change (`CabNames.TryRename`, `FORMAT.md` A.6). Only where one name would need two encodings is the whole name stored as UTF-8, and the review counts those names (CAB-RV-10) | DF-7: a directory rename must not silently fix the stored reading of names the user did not touch | `FORMAT.md` A.6 |

**Codecs**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-C01 | MSZIP decoder: the history is given to the vendored inflater as a synthetic stored block; the inflater is driven directly, so bytes after a block's deflate stream are tolerated when reading and reported to the strict catalog (`CODECS.md` §2.2). No vendored file changes | RFC 1951 allows a distance to cross block boundaries; Windows ignores such bytes (EX14-4); no licence record changes | WP-R2 |
| D-C02 | MSZIP encoder: independent blocks through `System.IO.Compression.DeflateStream`, with a stored fallback; at most 32,775 bytes per block (`CODECS.md` §2.3) | EX4-2, EX5-1 | WP-W4 |
| D-C03 | LZX decoder: written from S-SDK and S-PATCH as corrected by EX5-14 and EX14, not ported (`CODECS.md` §3, §4) | The one permissive decoder found cites excluded code in its source (`SOURCES.md` §4) | WP-R2 |
| D-C04 | LZX encoder: FileCat's own design (`CODECS.md` §5); levels Normal and Best ("Smaller" in the interface) | OD-1, OD-2 | WP-L1 to WP-L5 |
| D-C05 | Withdrawn with Quantum decoding (OQ-1, 1 December 2026): the S-QTM-derived design, its fixtures and vectors were removed from `CODECS.md` §6, and no FileCat code derives from S-QTM. The Windows probes stay as historical records (`EXPERIMENTS.md` EX10, EX15) | OD-8 | OQ-1 |
| D-C06 | Checksum: `CabChecksum.Compute`, written from the description (`FORMAT.md` A.7) | EX3 | WP-R1 |
| D-C07 | Corpus and gates: `CODECS.md` §7; the reference `makecab` is pinned by file hash | OD-2 | WP-L0, WP-L5 |
| D-C08 | OD-2's "x86 code built from this repository" is corpus item C3: the x64 ReadyToRun image of `FileCat.Core.dll` | FileCat builds no 32-bit code; the machine code it ships is x64. OQ-7 asks the owner to confirm | `CODECS.md` §7.1; OQ-7 |
| D-C09 | The LZX encoder always applies E8 translation with the size 12,000,000, as `makecab` does | EX14-10: a density test cannot tell x64 code from data, and a first-bytes decision would switch translation off for code that follows text; translation leaves text unchanged | `CODECS.md` §5.3 |

**Compatibility and release**

| ID | Decision | Reason and evidence | Depends on it |
|---|---|---|---|
| D-X01 | Persisted and wire values: §5.10, with what a build without CAB does for each | The planning prompt's §2 item 6 | §5.10 |
| D-X02 | Shared contract changes and re-qualification: §5.9, WP-X1 | OD-6 | G-REQUAL |
| D-X03 | Route evidence IDs: `AWQ-win-x64-NTFS/cab`, `AWQ-linux-x64-ext4/cab`, `AWQ-osx-arm64-apfs/cab` for CAB, produced by WP-W10; the ten formats' rows cite the re-qualification records `AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2`, `AWQ-osx-arm64-apfs/r2`, produced by WP-X1 | The earlier evidence predates the shared changes | §9 |
| D-X04 | CI: the two macOS Core partition filters gain `Cab` (§8.5 item 11); test class names of this plan that must run in the archive partition contain `Cab` | `ci.yml` splits by name | E15 |
| D-X05 | No runtime or build switch. Reading and each extra reach `main` after their gates (D-X08). An emergency patch disabling all CAB reading refuses `Cab` and `EmbeddedCabinets` at central `ArchiveFormats.Open` dispatch before constructing a reader, including forced/persisted sessions and nested materializations. Remove suffix/signature detection, host and Info/Viewer dispatch, signature helper and CAB Test entry points for the disabled scope. Forced CAB requests return unavailable without ZIP fallback. For writing withdraw affected route rows and reject new mutation jobs, preserving journal recovery of existing transactions. Test forced, nested, embedded, extensionless and ordinary selections through the actual entry points. | Repository patch and reviewed route decisions | §1, §5.2, §5.10 |
| D-X06 | Staging and vehicles: §1 | OD-7; OQ-4 | §1 |
| D-X07 | Documents that change, with drafted text: §8.5, and `TESTS.md` §10 for the license records | The planning prompt's §8 | §8.5 |
| D-X08 | One branch per stage and per extra; a package is a pull request into its stage's branch; the stage's branch is merged into `main` only with every gate of the stage Passed (§8, conventions) | A gate must release something: without it, `.cab` would be reachable on `main` from WP-R3 on | §8 |

### 4.4 Departures from the archive-writing plan and from the prompt's defaults

`docs/design/FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md` stays in force for CAB except where this table says
otherwise. Each departure is CAB-only. The record that governs where that plan is stale is the route decision record
of the ten formats, `docs/validation/archive-writing/RELEASE_ROUTE_DECISION.md`; the CAB record of §8.5 item 9 is
modelled on it.

| Rule | CAB rule | Why |
|---|---|---|
| INV-06: "All planned names, content and required metadata are verified before publication; no feature or security attribute is silently dropped" | Kept. Two things are dropped, each only after its own review: the signature (CAB-RV-01) and directories that would hold no file (CAB-RV-02). Reserve data is preserved or the change is refused | OD-3, OD-5 |
| INV-07: "Unsupported encryption, multipart sets, nested destinations, signatures requiring preservation, links, sparse layouts or metadata cause an explicit read-only refusal"; §1.3: signed containers that require signature preservation are admitted read-only | **Departure for signatures:** a signed cabinet can be changed after the explicit, danger-styled consent CAB-RV-01; the result is unsigned. Sets, nested and embedded cabinets stay read-only | OD-3 |
| §8.4 and D12 ("No nested/multipart/encrypted/solid-converting updates initially"; a solid unit is refused, never re-encoded: the 7z rule) | A stored, MSZIP or LZX CAB folder that a change touches is decoded and compressed again with the same method, with identical content, name bytes, attributes, date and time of its surviving files. CAB folders that no change touches are copied byte for byte and proven by witness. A cabinet with a Quantum CAB folder is read-only (CAB-RO-18; OQ-1) | OD-1; a CAB folder is one solid stream, and deleting from it without re-encoding would leave the deleted bytes in the cabinet |
| §9.3 (member names are `/`-separated strings validated by `ArchiveWritePolicy.ValidateName`; a backslash is refused) | The raw path is produced from the cabinet's name bytes by `CabNames.Decode`, which turns `\` into `/`; the exact name bytes and the name flag are recorded in member metadata and written back unchanged for files that are not renamed; new names are produced by `CabNames.TryEncode` and `TryRename` | CAB's separator is `\`; the mapping is one function used by the reader, the strict catalog, the writer and the verifier |
| §13.6 (fuzz floors: 24 CPU-hours per new format family, at least 2 in each target) | Unchanged. The CAB read family, the CAB write family and the embedded family each have their own 24-hour floor (the Quantum family was removed with OQ-1). The signature check adds one target with a 2-hour floor, because its parsers are targets of the read family (§7.4) | — |
| Prompt default: a replaced file takes the new file's attributes | Followed for a file replaced by a copied file. An edit commit (F4) keeps the old entry's read-only, hidden and system bits, because the working copy's attributes are FileCat's own (D-W10) | OQ-9 puts it to the owner |
| Prompt default (DF-9): the reading gate is one family fuzz floor | Followed; in addition each campaign must meet the reach conditions of §7.4, so that a floor cannot be met by refusals alone | Review finding |

### 4.5 Refusal and reason catalog

`CabRefusal` (in `FileCat.Core.Archives.Cab`) is the rule identifier. It never crosses the process boundary: the
worker sends the `ArchiveWriteReason` of the row, and the parent chooses the words (D-W08). "Level" says what must be
read to decide the rule: H the header and tables, B a walk of the block headers, D decoding. The user texts are in
`UI_TEXT.md` §2 under the same IDs.

**Cabinet is read-only** (strict catalog; the levels are tested in the order H, B, D, and within a level the first
matching row decides)

| Text ID | `CabRefusal` | Condition | Level | Wire reason |
|---|---|---|---|---|
| CAB-RO-05 | `InvalidHeader` | The header or the tables cannot be read (a structure outside the file, a neighbour name without an end, file-table damage); `cbCabinet` larger than the file; `cbCFHeader` above 60,000 | H | `InvalidArchive` |
| CAB-RO-01 | `SetMember` | Header flag 0x0001 or 0x0002, or a file entry with `iFolder` 0xFFFD, 0xFFFE or 0xFFFF | H | `UnsupportedFeature` |
| CAB-RO-03 | `UnknownHeaderFlags` | A header flag above 0x0004 | H | `UnsupportedFeature` |
| CAB-RO-02 | `ReservedFieldInUse` | `reserved1`, `reserved2` or `reserved3` not zero | H | `UnsupportedFeature` |
| CAB-RO-20 | `BrokenSignatureReference` | The header refers to a signature that is not where it says (`FORMAT.md` A.9) | H | `UnsupportedFeature` |
| CAB-RO-14 | `SignedWithExtraReserve` | The cabinet carries a signature and its reserve sizes are not (20, 0, 0), or the bytes at reserve offset 12 are not zero | H | `UnsupportedFeature` |
| CAB-RO-04 | `TrailingData` | Bytes after `cbCabinet` that are not the signature area | H | `UnsupportedFeature` |
| CAB-RO-07 | `TooManyCabFolders` | More than 1,024 CAB folders | H | `UnsupportedFeature` |
| CAB-RO-09 | `UnknownCompressionMethod` | Method 4 to 15 | H | `UnsupportedFeature` |
| CAB-RO-08 | `UnknownCompressionBits` | Reserved `typeCompress` bits, or a window, memory or level value out of range | H | `UnsupportedFeature` |
| CAB-RO-18 | `QuantumUnavailable` | A Quantum CAB folder (FileCat has no Quantum decoder, OQ-1) | H | `UnsupportedFeature` |
| CAB-RO-06 | `NonStandardLayout` | `FORMAT.md` A.1 rules 2 and 3; file entries not grouped by ascending CAB folder, or not in ascending offset within one | H | `UnsupportedFeature` |
| CAB-RO-05 | `InvalidArchive` | A file entry whose `iFolder` is not below `cFolders` | H | `InvalidArchive` |
| CAB-RO-10 | `UnknownAttributes` | A reserved attribute bit | H | `UnsupportedFeature` |
| CAB-RO-11 | `NameNotUtf8` | A flagged name that is not valid UTF-8 | H | `UnsupportedFeature` |
| CAB-RO-12 | `UnsafeName` | A raw path that `ArchiveWritePolicy.ValidateName` refuses | H | `UnsupportedFeature` |
| CAB-RO-19 | `NameClash` | A file whose raw path is also a directory prefix of another file's raw path | H | `UnsupportedFeature` |
| CAB-RO-13 | `OverlappingFiles` | Two file ranges of one CAB folder overlap | H | `UnsupportedFeature` |
| CAB-RO-16 | `UnownedBytes` | A gap between the file ranges of a CAB folder, or a first file that does not start at 0 | H | `UnsupportedFeature` |
| CAB-RO-05 | `InvalidArchive` | A CAB folder whose block run cannot fit (`FORMAT.md` A.1, reader rule); a record outside the file; `cbUncomp` 0 or above 32,768; a stored block with `cbData` ≠ `cbUncomp`; a file range that ends beyond its CAB folder's uncompressed size | B | `InvalidArchive` |
| CAB-RO-06 | `NonStandardLayout` | `FORMAT.md` A.1 rules 4 and 5 (a gap or overlap between block runs; `cbCabinet` not at the end of the last record); a block other than a CAB folder's last with `cbUncomp` below 32,768 | B | `UnsupportedFeature` |
| CAB-RO-15 | `OversizedBlock` | `cbData` above the method's FDI limit | B | `UnsupportedFeature` |
| CAB-RO-16 | `UnownedBytes` | CAB folder data after the end of its last file | B | `UnsupportedFeature` |
| CAB-RO-05 | `InvalidArchive` | A checksum mismatch or a decoder error | D | `InvalidArchive` |
| CAB-RO-17 | `UnusedBlockBytes` | Payload bytes after the bytes a block's decoder needs (`FORMAT.md` A.7) | D | `UnsupportedFeature` |

**The place a finding names.** `CabFinding.File` is set when the condition is about a file entry: it is the index,
in the `CFFILE` table and counted from 0, of the first entry that breaks the rule. For `OverlappingFiles` and for the
gap of `UnownedBytes` that is the entry whose range starts before, or after, the end of its predecessor in the CAB
folder (or the CAB folder's first entry when it does not start at 0); for `NameClash` it is the file whose path is
the prefix; for `NonStandardLayout` by entry order it is the first entry that is out of order. `Folder` is then
that entry's CAB folder index when it is below `cFolders`, else −1. `Folder` alone is set when the condition is
about a CAB folder or its blocks: the first CAB folder, in table order, that breaks the rule; layout rule 4 names
the CAB folder whose run does not start where the previous one ends, and rule 5 the last CAB folder that has
blocks. Both are −1 when the condition is about the header (file-table damage and `TooManyCabFolders` included),
about rules 2 and 3 of the layout, or about bytes after the cabinet.

**The walk of level B.** `ClassifyBlocks` goes through every CAB folder whose run `DamagedRuns` accepts, in table
order, and does not stop at a finding: the reader and Test call it on cabinets that the strict rules refuse and
need complete facts. For a CAB folder whose run is refused the three values of `facts` are 0; for one whose walk
ends at a record outside the file they count the records before that record. The finding returned is the first
in this order: the level-B rows in table order; within a row its conditions in the order the row gives them;
within a condition the CAB folders in table order, and for the one condition about a file (a range that ends
beyond its CAB folder's data) the file entries in table order. A broken block in CAB folder 1 therefore comes
before a file range in CAB folder 0. A CAB folder that has blocks and no file entry is `UnownedBytes`, with that
CAB folder as its place. A method from 4 to 15 has no FDI limit: `FolderOversizedBlocks` counts no block of such a
CAB folder, and the row `OversizedBlock` does not apply to it. When no CAB folder has a block, layout rule 5
requires `cbCabinet` to equal the end of the file table, and its finding names no CAB folder.

Other outcomes of the strict catalog are not CAB rules and keep the existing texts: the budget limits and the
expansion rule (`BudgetExceeded`), cancellation, and I/O failures.

**Wording after a refused assessment.** `CabRules.ExplainRefusal(Func<Stream> openReadView, ArchiveWriteReason reason, CancellationToken ct)`
reads the cabinet through the same retained read view the assessment used. It returns null when the reason is
neither `UnsupportedFeature` nor `InvalidArchive`, and otherwise a
`CabRefusalExplanation(CabRefusal Rule, int Folder, int File, string Text)` (`Folder` and `File` are −1 where the
rule names none):

1. `CabHeader.Read`; if it throws an `InvalidDataException`, the rule is `InvalidHeader` (CAB-RO-05).
2. `CabRules.ClassifyHeader`; if it returns a finding, that finding.
3. `CabRules.ClassifyBlocks` (a cancellable walk of the block headers); if it returns a finding, that finding.
4. Otherwise the reason decides: `InvalidArchive` → the rule `InvalidArchive` (CAB-RO-05); `UnsupportedFeature` →
   `UnusedBlockBytes` (CAB-RO-17), the only level-D rule with that reason.

`Text` is the rule's CAB-RO text followed by CAB-RO-NEXT. §5.8.3 says where the function is called. It is used only
for a refusal of the source's assessment, never for a planner refusal, a transform failure or a verification
failure.
`TESTS.md` CabRefusalWordingTests proves the mapping for every row with a fixture that triggers exactly that row.

**Operation is refused** (before any work starts; `ArchiveWriteReason.InvalidRequest` unless stated). Each refusal
is an `ArchiveWriteException` whose text of `UI_TEXT.md` §2.2 is attached as `Data[ArchiveWriteMessages.UserMessageKey]`
where it is thrown, as `ArchiveWriteMessages.HardLinked` does today, and whose text ID (for instance `"CAB-OP-04"`)
is attached as `Data[CabTexts.RefusalIdKey]`.

| Text ID | Condition | Detected by |
|---|---|---|
| CAB-OP-01 | The result would have more than 65,535 files (C-CAB-FILES) | Planner (§4.6 rule 10) |
| CAB-OP-02 | A new name is longer than 255 bytes (C-CAB-NAME) | Planner |
| CAB-OP-03 | An input file is larger than 0x7FFF8000 bytes (C-CAB-FOLDER-MAX) | Planner |
| CAB-OP-11 | A CAB folder to re-encode would exceed 0x7FFF8000 bytes after a replacement | Planner |
| CAB-OP-05 | The result would have more than 1,024 CAB folders | Planner |
| CAB-OP-04 | The output bound is above 0x7FFFFFFF bytes (C-CAB-MAX; D-W15), or the new files together exceed 0x7FFF8000 bytes | Planner |
| CAB-OP-06 | The cabinet has CAB folder or data block reserves and the change would re-encode, remove or create a CAB folder (`UnsupportedFeature`) | Planner (§4.6 rule 2) |
| CAB-OP-10a, CAB-OP-10b | The processor-time allowance would pass the worker's ceiling (`BudgetExceeded`; §7.2) | Planner |
| CAB-OP-09 | The incoming items hold no file (they are directories only), and the job has no member edit and no folder edit | `ArchiveWorkflowReview.Prepare` (§5.8.1) |
| CAB-OP-08 | F7 inside a cabinet | Provider: the capability is not granted (§5.2.5) |

The planner tests its refusals in this order and reports the first that applies: CAB-OP-07, CAB-OP-06 (§4.6 rule 2),
then CAB-OP-01, CAB-OP-02, CAB-OP-03, CAB-OP-11, CAB-OP-05, CAB-OP-04, CAB-OP-10 (§4.6 rule 10). CAB-OP-10 is
tested only for a job that encodes LZX data (§7.2). CAB-OP-10 names the rule; its text is CAB-OP-10a when the job
creates a cabinet and CAB-OP-10b when it changes one. Every refusal and read-only reason has a test in `TESTS.md` §5.4 and §5.5.

**Log text.** The parent writes one line with `AppLog.Warn` for each of these events, never with a file name or a
member name:

- `"CAB refusal: " + rule name + " at " + location` for a read-only rule, written by
  `ArchiveWriteMessages.ExplainCabRefusal` (§5.8.3). The location comes from the explanation: `file n` when `File`
  is not −1, else `folder n` when `Folder` is not −1 (n is the index in the cabinet's table, counted from 0), else
  `header` for a rule of level H or B, and `data` for step 4, which knows no place.
- `"CAB operation refused: " + text ID` for an operation refusal, written where the parent first meets it:
  `ArchiveWorkflowReview.CabFacts` for a refusal of the planner (it reads `Data[CabTexts.RefusalIdKey]`),
  `ArchiveWorkflowReview.Prepare` for CAB-OP-09. The planner itself never logs, because the worker runs it too.
- `"CAB verification failed: " + text ID` for CAB-V-01 and CAB-V-02, written by
  `ArchiveVerificationClient.VerifyAsync` where it throws.

CAB-OP-08 is a capability that is not granted and is not logged. Reading errors (CAB-E) and host notes (CAB-H) are
shown to the user where they occur and are not logged; they are found by the reader (`CabReader`, `CabFolderDecoder`,
the decoders) and by `EmbeddedCabinetHostReader`.

### 4.6 Change rules

Input: the source cabinet's assessment (members in file-entry order with metadata; features; witnesses) and the
reviewed edits and additions. Output: the list of output CAB folders, each *raw* (copied from one source CAB folder)
or *encoded*, and the output file entries. `ArchiveCabTransformPlan` computes this; `CabRewriteEngine` executes it;
both follow these rules in order. A plan with a source, no edit and no addition is valid: every CAB folder is raw.

1. **Classify each source CAB folder by what happens to its data.** A *data file* is a file with `cbFile` > 0. The
   classes are tested in this order:
   - *Unchanged*: no data file in it is deleted or replaced, and no zero-length file in it is replaced by content that
     is not empty. A CAB folder without any file is unchanged.
   - *Emptied*: it is not unchanged, and no content remains in it after the change: every data file is deleted or
     replaced by empty content, and no zero-length file of it gets content.
   - *Touched*: anything else.

   A rename never changes a CAB folder's class, and neither does deleting a zero-length file or replacing one by
   empty content.
2. **Refuse** when `cbCFFolder` or `cbCFData` is not zero
   and any CAB folder is touched or emptied, or the output needs a CAB folder that FileCat creates: the new CAB
   folder of rule 4 or the empty one of rule 7 (CAB-OP-06).
3. **Output CAB folders**, in source order:
   - an unchanged CAB folder becomes a raw CAB folder, whether or not it has data;
   - a touched CAB folder becomes an encoded CAB folder with the same `typeCompress`, holding its surviving files in
     their source order, each replaced file in the replaced file's position with its new content;
   - an emptied CAB folder is dropped. Its zero-length files that are not deleted, and its files that were replaced
     by empty content, follow rule 7.
4. **New files** (additions that replace nothing), sorted by their encoded name bytes (unsigned byte order). If at
   least one is not empty, they all form one new encoded CAB folder, appended after the others, in sorted order.
   Its `typeCompress`: for Pack to a new cabinet it comes from the profile, 0x0000 for `Stored`, 0x0001 for `Mszip`,
   `0x0003 | exponent << 8` for `Lzx`; for a change (profile `Preserve`) it is that of the last source CAB folder, in
   source order and whether or not it survives, that has blocks and whose method is stored, MSZIP or LZX, and 0x1503
   (LZX, window 21) when there is none. If every new file is zero-length, they follow rule 7.
5. **Numbering.** Output CAB folders are numbered from 0 in the order of rules 3 and 4.
6. **File entries** are written CAB folder by CAB folder in ascending offset; `uoffFolderStart` is the running sum of
   sizes within the CAB folder. A file that is neither renamed nor replaced keeps its name bytes, flag, attributes,
   date and time exactly. A renamed file gets the name of `CabNames.TryRename` and keeps everything else. A replaced
   file keeps its place among its CAB folder's entries and its name bytes; its other fields follow `FORMAT.md` A.6.
7. **Zero-length files without a CAB folder**: the files rule 3 left over, in source order, then the new files of
   rule 4 when every new file is zero-length, in sorted order. All of them are attached to the last output CAB
   folder, after its other entries, each with `uoffFolderStart` equal to that CAB folder's uncompressed size.
   Attaching an entry changes neither a CAB folder's data nor its witness, so this applies to a raw CAB folder too.
   If the output has no CAB folder, it gets exactly one, created by FileCat, with `cCFData` 0 and `typeCompress` 0,
   that holds these files with `uoffFolderStart` 0.
8. **No file left**: the output holds the raw CAB folders that rule 3 kept, if any, and no file entry; without them
   it is the header alone, with `cFolders` 0 and `cFiles` 0.
9. **Header**: `FORMAT.md` A.2 and A.3. A signed source loses its signature and reserve fields; any other source keeps
   its flag bit 0x0004, its reserve sizes and its header reserve bytes.
10. **Limits** are checked on the result of rules 1 to 9 before any work starts, after the refusals of rule 2, in
    this order: CAB-OP-01, CAB-OP-02, CAB-OP-03, CAB-OP-11, CAB-OP-05, CAB-OP-04, CAB-OP-10 (§4.5; the bound and the
    allowance are in §7.2).

The review's cost line (CAB-RV-03, and CAB-RV-13 after the job) states, from this plan: the number of CAB folders
copied unchanged, the number compressed again with their uncompressed sizes summed, the number removed, and the new
CAB folder with its input size and method.

### 4.7 Coverage of the planning prompt's §8

| Item of the prompt's §8 | Decided in |
|---|---|
| Reading: place of `ArchiveKind.Cab` | D-R01 |
| Reading: signature rule and extensions | D-R02 |
| Reading: names, separators, unsafe names, code pages | D-R03; `FORMAT.md` A.6 |
| Reading: `MemberInfo`, compressed size, implied directories, method and attributes in the listing | D-R04; §3.4 |
| Reading: access model, random access, caching, expansion | D-R05, D-R06 |
| Reading: damage, partial listings, a cabinet that looks encrypted | D-R07; §3.2 |
| Reading: leniency with large blocks | D-R08 |
| Reading: sets | D-R09; `FORMAT.md` A.8 |
| Reading: Quantum availability and text | D-R10 |
| Reading: extraction metadata | D-R11 |
| Reading: every consumer of the read API; notes of a listing | D-R12, D-R16; §5.2.4 |
| Reading: Test | D-R13; §5.2.8 |
| Reading: details view | D-R14; §5.2.9 |
| Reading: release gate and reader bounds | D-R15; §7.1; §7.5 |
| Embedded: location, session string, persistence, older builds | D-E01; `EMBEDDED_AND_SIGNATURES.md` §2.4 |
| Embedded: no write capability | D-E02 |
| Embedded: reading the bytes | D-E03 |
| Embedded: entry points | D-E04 |
| Embedded: EXE discovery | D-E05 |
| Embedded: MSI discovery | D-E06 |
| Signatures: detection and parsing | D-S01 |
| Signatures: Windows verification | D-S02 |
| Signatures: which cabinets, when | D-S03 |
| Signatures: states shown | D-S04 |
| Signatures: FileCat's own digest | D-S05 |
| Signatures: fixtures | D-S06 |
| Writing: format value, profile, options | D-W01, D-W02 |
| Writing: `WriteProfiles` entry; mixed methods | D-W02 |
| Writing: Pack defaults | D-W03 |
| Writing: strict catalog decision table | §4.5; the Strict columns of `FORMAT.md` Part A |
| Writing: expected manifest and proof of raw copy | D-W04; §5.6 |
| Writing: transform rules, output header, names on rename | D-W05, D-W06, D-W07, D-W16; §4.6 |
| Writing: directory inputs and move completion | D-W09 |
| Writing: refusal words | D-W08; §4.5 |
| Writing: limits checked before work | D-W15; §4.5 (CAB-OP); §4.6 rule 10 |
| Writing: metadata on Pack and add | D-W10; §5.9.1 |
| Writing: budgets, scale test | D-W11; §7.2 |
| Writing: determinism | D-W12 |
| Writing: edit sessions, Save copy | D-W13 |
| Writing: code placement | D-W14; §5.1 |
| Codecs: MSZIP, LZX, checksum, corpus (Quantum withdrawn, D-C05) | D-C01, D-C02, D-C03, D-C04, D-C05, D-C06, D-C07, D-C08, D-C09 |
| Compatibility: persisted and wire versions | D-X01; §5.10 |
| Compatibility: shared contracts, re-qualification | D-X02; §5.9; WP-X1 |
| Compatibility: route evidence, release manifest | D-X03; §9 |
| Compatibility: CI | D-X04; §8.5 item 11 |
| Compatibility: disable switch | D-X05 |
| Compatibility: staging, branches and release | D-X06, D-X08; §1; §8 |
| Compatibility: drafted documents, release-register validator | D-X07; §8.5 |

## 5. Architecture and contracts

### 5.1 Projects and files

No new shipped project and no new package. The validation consoles call internal Core and Archives types. WP-F1 grants `InternalsVisibleTo` for `FileCat.CabInterop` in both projects, WP-L5 adds `FileCat.CabLzxBenchmark` in both, and WP-R7 adds the existing harness assembly to Archives. Each tool references the two product projects, never the test binary. Link only helpers whose dependencies are present at that package. `CabCorpus` needs no internals. Build the out-of-solution consoles explicitly on the first and every affected package. Every new file is FileCat's own MIT code.

| Folder (assembly) | New files | Content |
|---|---|---|
| `src/FileCat.Core/Archives/Cab/` (`FileCat.Core`) | `CabFormat.cs`, `CabHeader.cs`, `CabChecksum.cs`, `CabNames.cs`, `CabSignatureLocator.cs`, `CabAuthenticodeDigest.cs`, `CabRules.cs`, `CabPhysicalVerification.cs`, `CabTexts.cs` | Constants; the header, CAB folder and file-entry parser; checksum; names; signature area; digest; the refusal rules; the texts of `UI_TEXT.md` §2 and §8 that Core and the provider share. Namespace `FileCat.Core.Archives.Cab` |
| `src/FileCat.Core/Archives/` (`FileCat.Core`) | `ArchiveCabMetadata.cs`, `ArchiveCabFeatures.cs`, `ArchiveCabTransformPlan.cs`, `ArchiveCabReviewFacts.cs`, `ArchiveCabVerificationProof.cs`, `ArchiveReadOperation.cs` (including `IArchiveOperationContent`), `IArchiveTester.cs`, `ProviderArchiveTestExecutor.cs`; additions to `ArchiveWriteOptions.cs` (`ArchiveCabMethod`, `ArchiveCabOptions`, `ArchiveCabBudget` with the three pass counts and retained-data cap of §6.3) and to `ArchiveWorkflowReview.cs` (`ArchiveCabConsents`) | Member metadata, features, the planner, the review facts, the Test contract and its executor |
| `src/FileCat.Core/Inspect/` (`FileCat.Core`) | `CabInspector.cs`, `AuthenticodeSignature.cs`, `ISignatureTrustVerifier.cs` | Info view; the PKCS #7 reader moved from `PeInspector.Extras.cs`; the verifier interface |
| `src/FileCat.Archives/Writing/` (both `FileCat.Archives` and `FileCat.Archives.Writing`) | `CabBitReader.cs`, `CabMszipDecoder.cs`, `CabLzxDecoder.cs`, `CabFolderDecoder.cs`, `CabMszipEncoder.cs`, `CabLzxEncoder.cs`, `CabLzxEncoder.Matches.cs`, `CabLzxEncoder.Parser.cs`, `CabLzxEncoder.Blocks.cs`, `CabLzxEncoder.Codes.cs`, `StrictCabCatalog.cs`, `CabArchiveWriter.cs`, `CabRewriteEngine.cs` | Codecs, strict catalog, writer, rewrite engine. The files sit directly in the folder, because the worker project compiles `Writing/*.cs` without subfolders |
| `src/FileCat.Archives/Cab/` (`FileCat.Archives` only) | `CabReader.cs`, `CabSetResolver.cs`, `CabFiles.cs`, `CabTester.cs`, `EmbeddedCabinetHostReader.cs`, `PeCabinetLocator.cs`, `CompoundFileReader.cs`, `MsiCabinetIndex.cs`, `HostBudget.cs` | Browsing reader, sets, file access, Test, host listing and its locators |
| `src/FileCat.ShellHost/` | `CabinetTrust.cs` | The one-shot trust check: `Serve` and `Check` |
| `src/FileCat.Platform.Windows/Shell/` | additions to `ShellHostProtocol.cs` (`TrustArgument`, `TrustRequest`); new `CabinetTrustVerifier.cs` | The `ISignatureTrustVerifier` implementation |
| `eng/validation/cab-archive/` | `CabCorpus/`, `CabLzxBenchmark/`, `CabInterop/` | Three console tools: corpus builder, size and speed measurement, fixture builder and interoperability runner. Never shipped. Like the existing fuzz harness they are not part of `FileCat.slnx`; each is built by its own `dotnet run --project`, references `FileCat.Core` and `FileCat.Archives` by project reference, and has its `packages.lock.json` |
| `docs/validation/cab-archive/` | `IMPLEMENTATION_STATUS.md`, `CORPUS.json`, evidence records | Ledger and evidence |

The worker roles are run by the application executable and call only code of `Writing/` and of `FileCat.Core`. That
the `Writing/` files need nothing else is proven by the `FileCat.Archives.Writing` project, which compiles those files
alone: it gains the new files of `Writing/` and no file of `src/FileCat.Archives/Cab/`, so the worker code has no path
probing, no PE, compound-file or MSI parser, and no signature code.

### 5.2 Read side

#### 5.2.1 Core structures (`FileCat.Core.Archives.Cab`)

```csharp
internal interface ICabSource { long Length { get; } void ReadExactly(long offset, Span<byte> buffer); } // throws EndOfStreamException past Length

internal sealed record CabHeader(
    uint Reserved1, uint CbCabinet, uint Reserved2, uint CoffFiles, uint Reserved3, byte VersionMinor, byte VersionMajor,
    ushort Flags, ushort SetId, ushort ICabinet, ushort CbCFHeader, byte CbCFFolder, byte CbCFData,
    ReadOnlyMemory<byte> HeaderReserve, ReadOnlyMemory<byte>? CabinetPrev, ReadOnlyMemory<byte>? DiskPrev,
    ReadOnlyMemory<byte>? CabinetNext, ReadOnlyMemory<byte>? DiskNext, long HeaderEnd,
    IReadOnlyList<CabFolderEntry> Folders, IReadOnlyList<CabFileEntry> Files, string? FileTableDamage, long TableBytes);
internal readonly record struct CabFolderEntry(uint CoffCabStart, ushort CCFData, ushort TypeCompress, ReadOnlyMemory<byte> Reserve);
internal readonly record struct CabFileEntry(uint CbFile, uint UoffFolderStart, ushort IFolder, ushort Date, ushort Time,
    ushort Attribs, ReadOnlyMemory<byte> NameBytes);

// static members of the record CabHeader:
    internal static CabHeader Read(ICabSource source, long start, long limit, CancellationToken ct);
    internal static bool LooksLikeCabinet(ReadOnlySpan<byte> head);   // MSCF and version 1.3; false for fewer than 26 bytes
```

`Read` parses from `start` and never reads at or beyond `limit` (the file length, or the end of an embedded range).
Offsets inside the cabinet (`CoffFiles`, `CoffCabStart`) count from `start`. Order of work and bounds:

1. Read the first 36 bytes, or as many as lie before `limit`. The tests run in this order, and each failure is an
   `InvalidDataException`: at least four bytes are available and they are `49 53 63 28` (`ISc(`): CAB-E-ISCAB; at
   least four bytes are available and they are not `MSCF`: CAB-E-NOTCAB with the detail "it does not start with
   the cabinet signature"; fewer than 36 bytes are available: CAB-E-NOTCAB with the detail "its header is cut
   short"; a version other than 1.3: CAB-E-VERSION.
2. If `Flags & 4`: read 4 bytes, then `CbCFHeader` bytes. Four bytes that do not lie before `limit` are
   CAB-E-NOTCAB ("its header is cut short"). `CbCFHeader` is at most 65,535 by its type; the reserve is read only
   if it fits before `limit`, otherwise CAB-E-NOTCAB ("its header points outside the file").
3. For each set flag, read the two strings: scan at most 256 bytes for the NUL. No NUL, or `limit` reached before
   one: CAB-E-NOTCAB ("a neighbouring cabinet's name in its header has no end").
4. Folders: `cFolders × (8 + CbCFFolder)` bytes must fit before `limit` (otherwise CAB-E-NOTCAB, "its header points
   outside the file"); this product is at most 65,535 × 263 bytes (17.2 MB) and is checked against `limit` before the
   array is allocated. `CoffFiles` must be at least the end of the folder array and at most `limit − start`
   (otherwise the same error).
5. Files: from `CoffFiles`, read entries one at a time through the read buffer (C-CAB-READ-BUFFER). Freeze the
   exclusive upper bound once: the lowest nonempty CAB folder's data start at or above `CoffFiles`, or the view's
   end if none. A nonempty run starting inside the already read header or tables is damaged. Include `start` when
   converting a relative field to an absolute offset. Every refill and entry stops at that same bound, even when
   the read position equals it; bytes ending exactly at the bound fit. Stop at the first
   entry that does not fit, whose name has no NUL within 256 bytes, or whose name is empty, and record
   `FileTableDamage` with one of the three details of CAB-N-07 (the listing keeps the entries read so far). An
   entry does not fit when its fixed bytes or terminating NUL go beyond the bound. A name that
   meets the bound before a NUL and before its 256th byte has the detail "an entry lies outside the file". The list
   is allocated with capacity `min(cFiles, (bound − (start + CoffFiles)) / 18)`.
6. `ct` is checked every 1,024 entries (C-CAB-CANCEL-ENTRIES). `TableBytes` is the number of bytes of the two tables
   as stored.

The lengths that `DamagedRuns`, `ClassifyHeader` and `CabSignatureLocator.Find` take count from the cabinet's
first byte, as the header's offsets do: each is `limit − start` of the `Read` call, which is the file length for a
cabinet that is a whole file. `Read` and `ClassifyBlocks` each own one buffer of C-CAB-READ-BUFFER bytes for the
call and read the file table and the block headers through it, so a test that counts the reads of the `ICabSource`
it passes counts refills. The first 36 bytes, the four size bytes and the strings are read by calls of their own
size; the header reserve and the CAB folder array are read into their arrays in pieces of at most
C-CAB-READ-BUFFER bytes. Over the worker's buffered source (§5.7.1) this costs one more copy and no more reads.

Retained memory is at most the tables as stored, 17.2 MB for CAB folders and 65,535 × (16 + 256) bytes (17.8 MB) for
files, plus 24 bytes for each CAB folder entry and 40 for each file entry; all of it is bounded by the file's length.
The reader's layout (§5.2.3) adds, on a 64-bit runtime, 48 bytes for each logical CAB folder object and 8 for its
reference, 32 bytes for each physical run (one array for all of them) and 56 bytes for each file entry it lists
(`CabLayout.RetainedBytes`). `CabReader.RetainedBytes` is the sum of the tables' figures and the layout's, and the
archive index adds it to its estimate (`IRetainedMemory`), so the indexes the provider keeps are bounded by it.

```csharp
internal static class CabFormat          // every constant of §6.1 that is declared here, and:
internal static class CabChecksum { static uint Compute(ReadOnlySpan<byte> afterCsum, ReadOnlySpan<byte> payload); } // FORMAT.md A.7
internal static class CabNames           // FORMAT.md A.6
    static string Decode(ReadOnlySpan<byte> name, ushort attribs, out bool invalidUtf8, out bool legacyBytes);
    static bool TryEncode(string rawPath, out byte[] name, out bool utf8Flag);     // false: longer than 255 bytes
    static bool TryRename(ReadOnlySpan<byte> oldName, bool oldFlag, string newRawPath,
        out byte[] name, out bool utf8Flag, out bool reencoded);                    // false: longer than 255 bytes
    static bool IsNeighbourName(ReadOnlySpan<byte> name);                           // the name rule of FORMAT.md A.8, after Decode
    static bool IsNeighbourName(string name);                                       // the same rule for a decoded name (EMBEDDED §2.3)
internal sealed record CabSignatureArea(long Offset, int Length);
internal static class CabSignatureLocator { static CabSignatureArea? Find(CabHeader header, long fileLength, out bool unreadable); }
internal static class CabAuthenticodeDigest
    static byte[] Compute(ICabSource source, CabHeader header, System.Security.Cryptography.HashAlgorithmName algorithm, CancellationToken ct);

internal enum CabRefusal { InvalidHeader, SetMember, UnknownHeaderFlags, ReservedFieldInUse, BrokenSignatureReference,
    SignedWithExtraReserve, TrailingData, TooManyCabFolders, UnknownCompressionMethod, UnknownCompressionBits, QuantumUnavailable,
    NonStandardLayout, InvalidArchive, UnknownAttributes, NameNotUtf8, UnsafeName, NameClash, OverlappingFiles, UnownedBytes,
    OversizedBlock, UnusedBlockBytes }
internal readonly record struct CabFinding(CabRefusal Rule, int Folder, int File);   // −1 where not applicable
internal sealed record CabBlockFacts(IReadOnlyList<long> FolderUncompressed, IReadOnlyList<long> FolderDataBytes,
    IReadOnlyList<int> FolderOversizedBlocks);
    // per CAB folder: the sum of cbUncomp; the bytes of its CFDATA records (headers, reserves and payloads); the number of
    // blocks above the method's FDI limit. The walk reads no payload, so it does not judge checksums (§5.2.2 does).
internal static class CabRules
    static bool[] DamagedRuns(CabHeader header, long limit);                         // FORMAT.md A.1, reader rule; one flag per CAB folder
    static CabFinding? ClassifyHeader(CabHeader header, long fileLength);
    static CabFinding? ClassifyBlocks(ICabSource source, CabHeader header, CancellationToken ct, out CabBlockFacts facts);
    static ArchiveWriteReason WireReason(CabRefusal rule);                            // §4.5
    static LocalizedText Text(CabRefusal rule);                                       // the CAB-RO text of the rule's row
    static CabRefusalExplanation? ExplainRefusal(Func<Stream> openReadView, ArchiveWriteReason reason, CancellationToken ct);   // §4.5
internal readonly record struct CabRefusalExplanation(CabRefusal Rule, int Folder, int File, LocalizedText Text);
internal static class CabTexts           // texts of the area Cab of FileCat.Core's message catalogs: CAB-RO-01 to CAB-RO-20,
                                         // CAB-RO-NEXT, every CAB-OP-…, CAB-RV-G1 to CAB-RV-G3, CAB-V-01, CAB-V-02, every CAB-E-…,
                                         // CAB-N-06, CAB-N-06w and CAB-H-01 (TESTS.md §2.3 names the package that adds each). Every
                                         // other text is read from its catalog where it is built (UI_TEXT.md §1). Created by WP-R1 with:
    internal static string ShortName(string name);   // safe display, at most 80 UTF-16 units, whole escapes (UI_TEXT §1)
    internal static LocalizedText Method(ushort typeCompress);   // the {method} form of UI_TEXT.md §4
    internal const string RefusalIdKey = "FileCat.CabRefusalId";   // the Data key under which a planner refusal carries its text ID
```

`ClassifyHeader` applies the level-H rows of §4.5 in table order and returns the first match. `ClassifyBlocks` reads
the `CFDATA` headers (8 bytes each, through the read buffer) of each CAB folder whose run `DamagedRuns` accepts, in
order, checks `ct` every 4,096 records (C-CAB-CANCEL-RECORDS), applies the level-B rows in table order and fills
`CabBlockFacts`. Both are pure functions of their inputs and are the only implementation of those rules. Because
`DamagedRuns` refuses every run that cannot fit, all walks of one cabinet together read at most `Length / 8`
record headers.

#### 5.2.2 `CabFolderDecoder` (`FileCat.Archives.Writing`, in both assemblies)

```csharp
internal interface ICabBlockSource       // the blocks of one logical CAB folder, in order
    bool TryNext(Span<byte> payload, out int cbData, out int cbUncomp, out CabBlockCheck check);   // payload buffer: 65,535 bytes
internal enum CabBlockCheck { Matches, NotSupplied, Mismatch }
internal sealed class CabFolderDecoder : IDisposable
    CabFolderDecoder(ushort typeCompress, ICabBlockSource blocks, int folderNumber);   // folderNumber: {folder} of the error texts, from 1
                                               // throws InvalidDataException(CAB-E-METHOD or CAB-E-QTM-NONE) for a method it cannot decode
    int ReadBlock(Span<byte> output);          // at confirmed logical EOF first finalize LZX, then return 0; otherwise block bytes or error
    long Produced { get; }  long Consumed { get; }  int LastConsumed { get; }  int LastPayloadLength { get; }
    bool PadPending { get; }  int BlocksWithoutChecksum { get; }  int Blocks { get; }
```

It owns one decoder (`CabMszipDecoder` or `CabLzxDecoder`; none for stored data, where
`LastConsumed` equals the payload length). It requires `check != Mismatch` (CAB-E-DATA), `cbUncomp` in 1 to 32,768
and, for stored data, `cbData == cbUncomp` (CAB-E-BLOCK), accepts a payload of up to C-CAB-BLOCK-READ bytes, and
applies D-R06 after each block with the text `MemberLimits.ExpansionRatioText`. `MemberLimits` is the public record
in `src/FileCat.Core/Content/ProgressiveContent.cs`; WP-R2 adds the constant there with the words of the literal
that the record's own check throws today, and that check then uses the constant. `FileCat.Core` already grants its
internals to `FileCat.Archives`, `FileCat.Archives.Writing`, the worker, the fuzz harness and the test projects
(`FileCat.Core.csproj`), so the internal CAB types of Core need no new grant. `{block}` of its texts is the number of
the block within the logical CAB folder, from 1, with a block split across any number of physical records counted once; `{folder}` is
`folderNumber`, which in a set is the logical CAB folder's number across the set (`FORMAT.md` A.8 rule 3). After
`ReadBlock` has thrown, the decoder is finished for every method, stored data included: each later call throws the
same exception (D-R07). `PadPending` passes the LZX decoder's
property through (false for the other methods). A block source for a single cabinet reads one record per call and
computes the checksum: stored zero always means `NotSupplied`; otherwise equality with the computed value gives
`Matches`, and inequality gives `Mismatch`. `BlocksWithoutChecksum` and Test count all unsupplied checksums even if
the computation also gives zero. The strict source separately counts stored zeros whose computation is nonzero for
encoded-output verification (§5.6). The set source checks each physical record's own fields, reserve and payload
before joining any number of fragments (FORMAT A.8). The logical block is `Mismatch` if any fragment mismatches,
else `NotSupplied` if any fragment lacks a checksum, else `Matches`. If appending a fragment would exceed 65,535 bytes, the source stops before copying it and returns that over-limit size in `cbData`. The decoder checks the size first, before using the buffer or checksum result, and throws CAB-E-BLOCK as
for any `cbData` above C-CAB-BLOCK-READ (`FORMAT.md` A.8 rule 4). A source ends, and the CAB folder
is damaged with CAB-E-SET, where a set's next cabinet is missing.

#### 5.2.3 `CabReader` (`FileCat.Archives.Cab`)

```csharp
internal interface ICabFileAccess        // CabFiles.cs; the only way the reader, the resolver, the tester and the host reader reach files
    Stream OpenRead(string path, bool followFinalLink);       // a seekable read-only stream of a regular file; IOException or
                                                              // UnauthorizedAccessException otherwise
    IReadOnlyList<string> ListNames(string directory);        // bounded names from the held parent, never the spool directory
    CabLeafState ObserveLeaf(string leaf);                    // no-follow outcome, native identity, kind, length and change token
    // Missing or unavailable leaves carry null identity/token. An unidentifiable file cannot supply a sibling.
internal readonly record struct CabLeafState(string? ExactName, bool IsRegular, string? Identity, long Length, string? ChangeToken);
internal sealed class CabDiskFiles(Action<string, SafeFileHandle>? verifyOpened, bool allowCabSiblings = false) : ICabFileAccess
    // OpenRead: ArchiveFormats.OpenShared(path, verifyOpened), or ArchiveFormats.OpenSharedNoFollow(heldParent, leaf, verifyOpened)
    // WP-R4 binds this instance to the originally selected parent and its handle, for the reader lifetime (§5.2.6).

internal sealed class CabReader : IMemberReader, IVolumeStreams, IVolumeRediscovery, IArchiveLength, IListingNotes, IWriteRefusalSource
    static CabReader Open(string path, Action<string, SafeFileHandle>? verifyOpened, CancellationToken ct, bool allowCabSiblings = false);   // new CabDiskFiles(verifyOpened, allowCabSiblings)
    static CabReader Open(string path, ICabFileAccess files, CancellationToken ct);                           // tests and fuzz targets
    string Format { get; }             // CAB-D-20; CAB-D-21 for a reader that lists a set
    bool SharesCursor => true;
    IEnumerable<MemberInfo> List(Action<string> warn, CancellationToken ct);
    Stream Open(int index, CancellationToken ct);
    IReadOnlyList<FileStream> VolumeStreams { get; }  IReadOnlyList<string> VolumePaths { get; }   // the opened cabinets; VolumeStreams holds those that are FileStreams
    long ArchiveLength { get; }        // the sum of the lengths of the cabinets this reader lists; for a later cabinet, its own length
```

- The class gets its interfaces package by package: `IMemberReader`, `IVolumeStreams` and `IListingNotes` with
  WP-R3; `IVolumeRediscovery` and `IArchiveLength` with WP-R4; `IWriteRefusalSource` with WP-W7. WP-R3 builds the
  reader for a cabinet without set flags; until WP-R4 adds the resolver, `Open` refuses a cabinet whose header has
  flag 0x0001 or 0x0002 with `InvalidDataException` (CAB-E-SET), and `CabDiskFiles.OpenRead` is asked only with
  `followFinalLink` true. This state exists on the stage branch only.
- `Open(path, …)` opens the file (following a final link, as for every archive the user names), parses it with
  `CabHeader.Read`, and, when a set flag is set, resolves the set with `CabSetResolver` (§5.2.6). If the opened
  cabinet is not the set's first reachable cabinet (D-R09), the reader lists no files, reports note CAB-N-08, and
  keeps open only the cabinets it walked back through. Every file it opens stays open for the reader's lifetime and
  is reported through `IVolumeStreams`, so the existing witness checks rebuild the listing when one of them changes.
- `List` yields, for each file entry in entry order (in a set: for each file once, by `FORMAT.md` A.8 rule 6, cabinet
  after cabinet), `new MemberInfo(index, rawPath, MemberKind.File, cbFile, compressedSize, modifiedUtc, false, null, details)`.
  It calls `warn` only for file-table damage (CAB-N-07) and an incomplete set (CAB-N-02). Everything else is a note
  (§5.2.4).
- `compressedSize` (D-R04) is −1 except for a file that is the only file entry of its CAB folder, has `cbFile` > 0
  and lies in a cabinet that is not part of a set. For such a file it is `end − coffCabStart − cCFData × (8 + cbCFData)`,
  where `end` is the next CAB folder's `coffCabStart`, or for the last CAB folder `cbCabinet` when that is greater
  than `coffCabStart` and at most the file length, and the file length otherwise; when the result is not between 1
  and the file length it is −1. The value is shown and is the denominator of the provider's expansion check, which
  falls back to the archive length for −1; it is never used to size a buffer, and no block header is read for it.
- `Open(index, ct)`: the entry's CAB folder index must be valid (below `cFolders`, or a set marker in a cabinet with
  the matching set flag); otherwise `InvalidDataException` with the text of §3.2. A zero-length file with a valid
  index then returns an empty stream without walking the CAB folder. This establishes the empty content. Test and strict admission separately validate the declared zero-width range against the known complete extent (`CODECS.md` §8). For any other
  file the CAB folder's run must not be refused by `CabRules.DamagedRuns` (CAB-E-RUN) and its method must be
  decodable. `Open` returns at once a forward-only, non-seekable member stream of exactly `cbFile` bytes.
  Its own `Dispose` interrupts this member's read and leaves the shared reader open. The existing
  `BorrowedStream` does not forward disposal. The member stream's first `Read` positions the reader:
  - **Cache.** `needed` is the largest `uoffFolderStart + cbFile` over the file entries of the CAB folder. If
    `needed` is at most C-CAB-FOLDER-CACHE and the cache does not hold this CAB folder, the reader decodes the CAB
    folder from its first block into a buffer that grows with the bytes decoded (never sized from `needed` in
    advance) until `needed` bytes are there or the CAB folder ends, and keeps it; the stream is then served from the
    buffer. Opening a file of another CAB folder drops the cache.
  - **Cursor** (a CAB folder above the cache limit): if the cursor's CAB folder differs, or its position is beyond
    the file's `uoffFolderStart`, or it is marked damaged, a new `CabFolderDecoder` starts at the CAB folder's first
    block; then blocks are decoded and discarded until the file's offset (D-R05).
  - Before every block, while filling the cache, skipping and reading, the stream checks the `ct` given to `Open`
    and its own disposed flag (a volatile field set by `Dispose` from any thread) and throws
    `OperationCanceledException` or `ObjectDisposedException`.
  - A second `Open` on the reader invalidates the stream handed out before: its next `Read` throws
    `ObjectDisposedException` (the index abandons that content first, as for every reader that shares a cursor).
- A CAB folder that ends before a file's range ends is damage (CAB-E-RANGE). A record crossing the run's exclusive upper bound (the next nonempty CAB folder's data start or the view's end) is damage at that record (CAB-E-RUN), also when the minimum-size pre-check passed. Damage found
  while the cache is filled is kept with the cache: files that end before the damaged block are served, the others
  fail with the block's error.
- Memory per reader: the tables and the layout (§5.2.1), one 65,535-byte payload buffer, one 32,768-byte output
  buffer, one decoder (C-LZX-DEC-MEM) and at most C-CAB-FOLDER-CACHE bytes of decoded data.

**Cancellable real reads and solid-folder replay (WP-R3).** Add an optional `ArchiveReadOperation` in Core with a
`CancellationToken` and a bounded replay account. The optional interface `IArchiveOperationContent.OpenForOperation`
returns `IContentSource?` and takes `ItemRef`, the operation, `ContentOutputKind?` and `out OutputEfsObservation? provenance`. `ArchiveProvider`
implements it. A common dispatch helper uses the existing protected-output or normal open when the provider does not
implement it. Preserve all existing identity, EFS, spool and volume checks. Forward the operation through an archive
result-set item to its real provider. The provider threads it through `GetIndex`, `ArchiveIndex.Extract` and `OpenFor`.
Only CAB readers use the new per-open operation. For CAB, return lazily readable content even for a tiny member of
a large solid folder. Its linked per-content cancellation signal is set **before** `ProgressiveContent.Dispose` waits
for the index gate; token checks inside the CAB decoder can therefore interrupt a first-read skip holding that gate.
Check per-content disposal before operation cancellation to preserve `ObjectDisposedException` for close and
`OperationCanceledException` for a cancelled request. Both retire the current decoder without marking bytes damaged.
Release per-open registrations on disposal.
Keep the existing open overloads for other formats and for callers without an operation; a single ordinary CAB open
creates its own scope, and its content's disposal can still stop it.

One scope spans all CAB member opens and retries for an extraction/copy job (`StreamTransferExecutor.OpenExtractionSource`),
drag (`DragStaging`), byte comparison (`TreeCompare`), archive-content Find, and nested spool creation (`ArchiveProvider.OpenSpool`).
Quick View, Viewer, and F4 `OpenReviewedMember` use their request/lifetime token. Test uses its cancellable sequential
folder walk. The scope charges all decoding, including cache fills, discarded prefixes and abandoned reads. Keep one
pair of high-water marks for each touched logical folder keyed by the held archive/set revision and folder ordinal.
Track both decoded bytes and bytes of physical records traversed, including a split frame's fragments.
Before each record, split each interval into previously traversed bytes and first-traversal bytes. For each of the
two checked 64-bit accounts allow repeated bytes up to `C-CAB-REPLAY-SLACK + first-traversal bytes` per operation.
Limit the number of recorded folder keys to C-CAB-SET-FOLDERS before allocating another. Exceeding a limit
throws an `IOException` with CAB-E-REPLAY. Abandon any interrupted cursor or incomplete cache fill without
storing it as archive damage. Count attempted work before decoding it. Direct cache hits cost zero; a fresh operation
starts with a fresh account and can read forward normally after cancellation or exhaustion. This bounds aggregate
prefix work in reverse/alternating access while allowing one complete pass even through a large continuing folder.

#### 5.2.4 Listing notes and member details (shared, additive)

**Notes** (D-R16).

- New interface in `ArchiveFormats.cs`: `public interface IListingNotes { IReadOnlyList<string> Notes { get; } }`. The
  list is complete once `List` has been enumerated.
- `ArchiveIndex` gains `IReadOnlyList<string> Notes`. `ArchiveIndex.Build` fills it from the reader after the
  listing: `Notes = reader is IListingNotes notes ? notes.Notes.ToArray() : []`. Notes are not added to `Warnings`
  and do not affect `CompleteListing`.
- `IEnumerationSink` (`src/FileCat.Core/Resources/ResourceProvider.cs`) gains `void ReportNote(string message) { }`,
  a member with an empty default body like `ReportProgress`. Two sinks implement it: the panel's and Unpack's
  `CollectSink`. No other sink changes.
- `ArchiveProvider.EnumerateAsync`, after it reports the warnings: `if (location.Path.Length == 0) foreach (var note in index.Notes) sink.ReportNote(note);`.
  Notes are reported for the archive's root folder only.
- The panel's sink in `ListingModel` implements `ReportNote` and keeps the texts in `Listing.Notes` (cleared and
  filled like `Issues`). `TabViewModel`, where it sets `Banner` from `Listing.Issues` today, sets
  `Banner = Listing.Issues.Count > 0 ? Listing.Issues[^1] : Listing.Notes.Count > 0 ? string.Join(" ", Listing.Notes) : Banner`.
  The tab remembers that it set the banner from notes; when a later listing of the tab has neither an issue nor a
  note (a directory inside the cabinet, or another location), it clears a banner it had set from notes.
- For a completed root listing with notes and no issue, `FileListControl.DescribeListingState` appends notes to
  the ordinary status for both populated and empty listings. `FileListAutomationPeer` already exposes this through
  ItemStatus and list HelpText. Keep the usual failed, partial, loading and refresh statuses first. Append up to
  four complete escaped notes in their original order, separated by spaces, with at most 1,024 UTF-16 units of
  added text including spaces and CAB-N-10 for any remaining notes. The panel banner retains the full note text.
  The ordinary CAB root has at most four notes and these all fit. Keep this at list level so moving between rows
  does not repeat the advice. A subsequent listing uses its own status and notes.
- `MainViewModel.UnpackAsync` (row P27): its `CollectSink` keeps the notes it is given. For an archive without
  members whose listing gave notes and no issue, Unpack shows the notes, joined by one space, as an ordinary notice
  in place of the sentence "… has no members to extract." A note changes nothing else in Unpack.
- `CabReader.Notes` holds, when they apply and in this order: CAB-N-08, or else CAB-N-01; CAB-N-03; CAB-N-05; CAB-N-06.
  `ArchiveProvider.EnumerateAsync` reports CAB-N-06w in place of CAB-N-06 (it compares the note with the constant
  of `CabTexts`) when `GetCapabilities(location)` grants `TransferTarget`; WP-W7 adds this substitution and the
  constant CAB-N-06w, with the capabilities of §5.2.5.
  `EmbeddedCabinetHostReader.Notes`: `EMBEDDED_AND_SIGNATURES.md` §2.1.

**Member details.**

- `MemberInfo` gains the optional last parameter `string? Details = null`; `ArchiveIndex.Build` passes it as
  `tag with { MemberDetails = m.Details }`; `ArchiveMemberTag.DetailsText` becomes
  `LinkTarget is { Length: > 0 } target ? "→ " + target : MemberDetails ?? string.Empty`. `MemberDetails` is
  `[JsonIgnore(Condition = WhenWritingNull)]` like the tag's other init-only properties.
- The panel's Details column becomes selectable for every panel: `ColumnProfileSet.Choices` gains
  `new("details", "Details", false, 180)` after `"attr"`; the key-to-field switch of `Create` gains
  `"details" => ColumnField.Details`, and the field-to-key mapping beside it `ColumnField.Details => "details"`. The
  column shows `TabViewModel.GetDetailsText`, which already returns an entry's `IDisplayDetails.DetailsText`. It is
  not part of any default column set.

#### 5.2.5 Capabilities and the write refusal known to the reader (shared, additive)

- New interface: `public interface IWriteRefusalSource { string? WriteRefusal { get; } }`. `CabReader.WriteRefusal` is
  `CabRules.Text` of `CabRules.ClassifyHeader(header, length)`, or null. For a set member that is CAB-RO-01, whether or
  not other cabinets were opened. The text is shown only where the provider would otherwise allow a change: the
  arms below that use it test `MutationState(location).Available` first. Until WP-W7 adds the `WriteProfiles` entry,
  every cabinet answers with the existing "FileCat cannot write this archive format."; from then until a route is
  listed (WP-X4), and on a system without a listed route, it answers with the existing "Writing this archive format
  is not available here yet: …".
- `ArchiveIndex.RequireRevision` computes `Problem` in this order: no stable listing (existing text); the reader's
  `WriteRefusal` followed by CAB-RO-NEXT, when the reader implements the interface and the value is not null; more
  than one volume (existing text); incomplete listing (existing text). `MemberMutationProblem` therefore returns the
  CAB-RO text for Delete, Rename and Edit, through the existing arms.
- `ArchiveProvider` gains the private helper `CachedWriteRefusal(Location)`, written like the existing
  `MemberMutationProblem`: it finds the cached index of the location's container path and session and returns its
  reader's `WriteRefusal`, or null when no index is cached.
- `GetCapabilities`, in its last arm (an available, non-standalone target): `TransferTarget` is granted only when
  `CachedWriteRefusal(location)` is null; `CreateDirectory` is granted only when the kind is not `Cab`; `Delete`,
  `Rename` and `ExternalEdit` as today. The kind is `ArchiveFormats.KindOf(location.Session, name)`.
- `ExplainUnavailable` gains a first arm: `LocationCapabilities.CreateDirectory` when the kind is `Cab` returns
  CAB-OP-08, for every cabinet (plain, set member, nested, read-only for any other reason). Before WP-W7 the existing
  arms answer.
- `ReadOnlyReason`: where it returns "This archive can't be changed right now." for an available target, it returns
  `CachedWriteRefusal(location)` when present and uses CAB-RO-NEXT for this CAB-specific reason, including transfer targets. Keep the existing generic suffix for the existing format reasons.
  When the kind is `EmbeddedCabinets`, it returns CAB-H-08 in place of "FileCat cannot write this archive format."
- No file is read for any of this; a cabinet that was never listed keeps the capabilities of its route until a job's
  assessment refuses it. This is wording and early refusal only. Admission is the worker's strict catalog.

#### 5.2.6 Sets, file access and volume re-discovery

```csharp
internal static class CabSetResolver
    static CabSet Resolve(string path, Stream opened, CabHeader header, ICabFileAccess files, CancellationToken ct);
internal sealed record CabSet(IReadOnlyList<CabSetVolume> Volumes, int OpenedIndex, bool Complete, string? IncompleteReason,
    IReadOnlyList<CabSetVolume> WalkedBack);
    // Volumes: the set in forward order from the first reachable cabinet (for a later cabinet: up to and including the opened one).
    // OpenedIndex: the opened cabinet's place in it. The budgets of A.8 count every cabinet Resolve holds, over all its walks.
    // IncompleteReason: one of the reasons of CAB-N-02, with the neighbour's name filled in; null when Complete.
    // WalkedBack: the cabinets of the backward walk, nearest first. A reader that lists the set keeps Volumes open; a reader
    // of a later cabinet keeps the opened cabinet and WalkedBack open; the reader closes every other stream Resolve opened.
internal sealed record CabSetVolume(string Path, Stream Stream, CabHeader Header);
```

- `Resolve` implements `FORMAT.md` A.8, "Which cabinet lists the set": the walk back, the walk forward and the
  confirmation. It opens neighbours with `files.OpenRead(path, followFinalLink: false)` relative to its pinned parent, calls `files.ListNames` at
  most once per directory, checks `ct` before every open, and stops at the budgets of A.8 (C-CAB-SET-MAX,
  C-CAB-SET-FOLDERS, C-CAB-SET-TABLES and the index limit), counted over the headers it keeps. An `IOException` or
  `UnauthorizedAccessException` of an open, and an `InvalidDataException` of a neighbour's header, end that walk
  with the reason A.8 gives ("Reason of an incomplete set"); neither fails the listing.
- WP-R4 adds the sibling-access context to `ArchiveFormats.Open` and `CabDiskFiles`. `GetIndex` supplies `allowCabSiblings: root.Container?.IsFileSystem == true`. Direct ordinary disk reader/test calls explicitly opt in. `ArchiveFormats.ContainsCabinets` opts in only for the explicit local host selected by Ctrl+PgDn. Disk readers own and dispose their access context with their streams; a supplied in-memory context remains caller-owned. Other source routes, including a spool passed as a local path, default to false. In that mode open the selected bytes only and return the incomplete-directory reason for a set. Do not enumerate or inspect a spool's directory. WP-E2 passes the same context to external MSI discovery. All non-CAB arms ignore it.
- For a disk set or MSI external lookup, first hold the selected path's parent directory. Open its user-selected leaf relative to it with the ordinary final-link policy and compare against the already-open selected object (volume/file ID on Windows, device/inode on Unix). If the parent, selected leaf or identity cannot be established, keep only the selected bytes. `OpenSharedNoFollow` for every sibling takes this held parent and one validated leaf. Unix uses `openat` with read, no-follow, nonblocking and close-on-exec flags, then `fstat` for a regular file. Windows uses the directory-relative `NtCreateFile` pattern of `WindowsAnalysisBackend.Content.cs`, exact leaf, FILE_OPEN, FILE_NON_DIRECTORY_FILE and FILE_OPEN_REPARSE_POINT, read/full sharing. Reject non-disk handles, directory and reparse attributes. Compare the selected entry with the opened handle before parsing, and call `verifyOpened` on that handle. Capture identity and change token **before** reading a neighbor header. Dispose every rejected stream. A sibling with no usable identity or comparable change evidence is unavailable.
- `ListNames` uses the A.8 limits on each scan. On Unix enumerate the pinned descriptor (a separately opened directory descriptor relative to it for an independent cursor), and use `UnixFiles.StatChild` for the selected exact leaf. On Windows restart the held directory's `FileIdExtdDirectoryInfo` scan and read name, file ID, reparse attributes, change time and size. A partial scan or access error refuses all implicit lookups. Bind every lookup to its result (absent/ambiguous/unavailable or exact spelling, no-follow kind, identity, length, change time). A single scan serves all walks. Keep only the observations of attempted lookups after resolution.
- New `IVolumeRediscovery.Rediscover()` returns the paths of **successfully held** volumes in their original order. CAB set/host implementations first compare the current parent identity and all attempted lookup observations using one new bounded enumeration; no file contents are opened. A changed observation throws `IOException`, including a same-name new inode, replacement by a link to the same target, and a previously absent or ambiguous candidate becoming available. A persistently absent or rejected candidate contributes no path, so it causes no refresh loop. Compare handle change tokens from before candidate parsing to those at first publication and reuse (`SourceChangeToken.Holds`); a stable unavailable directory can yield a partial listing. An unobservable failed open is retried on explicit refresh. Existing RAR rediscovery is unchanged.
- `ArchiveIndex.KeepVolumes(VolumeWitness[] volumes, Func<string, string?> pathIdentity, Func<IReadOnlyList<string>>? rediscover)`
  replaces the `string? rarEntryPath` parameter. `GetIndex` passes
  `kind == ArchiveKind.Rar ? () => Rar.RarVolumes.Of(path) : (reader as IVolumeRediscovery) is { } r ? r.Rediscover : null`.
  `VerifyVolumePaths` compares `rediscover()` with the stored paths by `PathUtil.SafetyComparer`; the per-volume token
  and identity checks are unchanged. RAR's behavior is unchanged (`TESTS.md` ArchiveVolumeRediscoveryTests).
- New interface: `internal interface IArchiveLength { long ArchiveLength { get; } }`. `GetIndex` passes
  `reader is IArchiveLength length ? length.ArchiveLength : fi.Length` to `ArchiveIndex.Build`, so that the per-member
  expansion limit of a set is measured against the whole set, not against the one cabinet the user opened. A reader
  of a later cabinet, which lists no file, returns the opened cabinet's length. No other reader implements it.

#### 5.2.7 `ArchiveFormats`

- `public static ArchiveKind? KindOf(string? session, string fileName)`: when `session` is not empty and equals,
  ordinally, one of `Enum.GetNames<ArchiveKind>()`, the result is that member; otherwise `ByName(fileName)`. White
  space, numbers, another case and comma lists therefore fall back to the name. Used by `ArchiveProvider.GetIndex`,
  `TryGetWriteTarget`, `HasPasswordPreparation` and `MainViewModel.PrepareArchiveReadNavigationAsync`.
- `Suffixes`, `BySignature`, `Describe`, `Open`: §2.4. `BySignature(Stream)` reads what it needs from the stream it
  is given; its `MSCF` test reads the 26 bytes at offset 0 and is false when fewer are there.
- `public static bool ContainsCabinets(string path, CancellationToken ct)`: opens the host reader of §5.3, returns
  `CabinetCount > 0 || Cut` and disposes the reader without listing; an `InvalidDataException` of the reader's `Open`
  (CAB-H-01 or CAB-H-02) passes through.

#### 5.2.8 Test command

```csharp
// src/FileCat.Core/Archives/IArchiveTester.cs
public interface IArchiveTester
{
    bool CanTest(string path);                                   // by name only; reads no file
    ArchiveTestReport Test(string path, IProgress<long>? progress, CancellationToken ct);
}
public sealed record ArchiveTestReport(int Files, int Checked, int DecodedOnly, int Damaged, int NotChecked,
    string? CoveredBy, IReadOnlyList<ArchiveTestLine> Lines, bool ArchiveError = false);
// ArchiveError covers damage outside any member, an incomplete set, or a partial file table.
public sealed record ArchiveTestLine(IssueSeverity Severity, string? Member, string Text);
// Additional init-only property on ArchiveTestReport: IReadOnlyList<ArchiveTestVolume> Volumes = [].
public sealed record ArchiveTestVolume(string Path, string? Identity, string? ChangeToken);
```

- `ArchiveProvider` implements `IArchiveTester`. `CanTest` is true when `ArchiveFormats.ByName(Path.GetFileName(path))`
  is `Cab`. `Test` runs `CabTester.Run(string path, ICabFileAccess files, IProgress<long>? progress, CancellationToken ct)`,
  which opens a `CabReader`, walks every CAB folder with `CabFolderDecoder`, and builds the report by D-R13:
  `progress` receives the bytes decoded so far; `CoveredBy` is the first reachable cabinet's path when the cabinet is
  a later part of a set (the report then has no file and no line; the executor adds CAB-T-12 or CAB-T-12w), null
  otherwise. A file that fails with CAB-E-SET in an incomplete set counts as not checked and gets no line of its
  own (CAB-T-07 counts it); in a complete set it is damaged and qualifies for CAB-T-03. A cabinet whose own file table is damaged resolves no set (`FORMAT.md` A.8): it has no set reason, so its continuation entries, which fail with CAB-E-SET, are damage of that cabinet and qualify for CAB-T-03, beside its CAB-T-04. Damage confined to bytes of no member qualifies its CAB folder for CAB-T-15 and sets `ArchiveError`. A truncated table or incomplete set also sets `ArchiveError`, even if no member is visible. `Files` equals `Checked + DecodedOnly + Damaged + NotChecked`. Only a complete, directly tested cabinet with no files and no archive error earns CAB-T-08.
  CAB-T-06 counts oversized joined logical blocks once. When the
  provider has a `WriteProfiles` entry for `Cab` and the cabinet is not a set member, it also runs
  `CabRules.ClassifyHeader` and `ClassifyBlocks` and, when either names a rule, adds CAB-T-11. Otherwise the
  decoding level of the strict catalog decides it: unused bytes in a block met before any damage name
  `UnusedBlockBytes` (CAB-RO-17), and damage found while decoding names `InvalidArchive`, whose note is the fixed
  sentence of `UI_TEXT.md` §8.3. The limit
  C-CAB-TEST-LINES is one 200-detail budget per directly tested source. Give member details (CAB-T-03 and
  CAB-T-05 together) priority in file-entry order, then fill remaining slots with CAB-T-15 in logical folder order.
  Count every eligible detail once. Keep at most 200 member candidates and 200 folder candidates during traversal and
  format only the selected details. Emit them in the report order in `UI_TEXT.md` §8.3, with CAB-T-09 once at
  the end when any were omitted. Fixed aggregate/status lines have their own slots. Count every member outcome
  and set `ArchiveError` independently of which details fit.
- WP-R5 adds the nullable, in-memory `string? ArchiveTestProviderScheme { get; init; }` to `JobRequest` in `Jobs/JobModel.cs`. `MainViewModel.TestArchives` sets it to `Schemes.Archive` for the CAB group and for the already open disk cabinet, including one opened by signature. The ZIP group keeps the default null. Release the captured selection after materializing both groups. A nested/embedded cabinet shows CAB-T-14. An empty selection of eligible files shows CAB-T-10. Archive Test has no replayable transfer intent or new journal field.
- `JobExecutors.CreateFor` performs no disk I/O. For a named provider, require regular file item references with filesystem parents and a registered `IArchiveTester` for that exact scheme. Use its `ProviderArchiveTestExecutor`, otherwise refuse the unsupported request. With a null scheme, use that executor for an all-`CanTest` selection, keep the existing ZIP executor for legacy ZIP requests, and refuse a direct mixed request containing both claimed and unclaimed files. The UI submits two homogeneous jobs. A missing, replaced or unreadable CAB is diagnosed by its requested tester on the job thread. It cannot reroute the job to ZIP.
- `ProviderArchiveTestExecutor` calls `Test` per source. Before each source it sets the current path and checks cancellation. Progress adds the positive delta in decoded bytes. Map the four disjoint member counts to done, skipped, failed and skipped respectively. The reported total is the actual number of known members. Each line becomes an issue with its severity, the source path, and the member path where available. `InvalidDataException`, `IOException` and `UnauthorizedAccessException` opening a source produce an Error CAB-T-03, one archive error and a failed root. Continue with the next source. Cancellation propagates.
- A root fails on any archive error, damaged member or unsupported/unreadable member. Decoded-only members give a warning and a skipped item. A complete empty cabinet completes. For `JobKind.ArchiveTest`, `JobManager.FinalState` uses the existing item-count and severity rules with `job.IssueTotals.Error` and `.Warning`. These counts include issues after the first 10,000 retained records, so a late source-open error still determines the final state when it has no member to count. Preserve `Damaged` for damaged members. Count roots with structural/open errors separately (once per root). The format-neutral `ArchiveTestTexts` in `IArchiveTester.cs` supplies `SourceFailed`, `CoveredHere`, `CoveredElsewhere` and `Summary(checked, decodedOnly, damaged, notChecked, archiveErrors)`. Sum member counts in checked 64-bit arithmetic and append CAB-T-22 for archive errors, including when zero members were listed. With no members and no archive error use CAB-T-21.
- Resolve covered reports **after** the direct reports. A later cabinet qualifies for CAB-T-12 only if its first reachable cabinet actually completed a direct test in this job with `ArchiveError` false, `Damaged == 0`, `NotChecked == 0` and a completed root, and both observations identify the same tested set. A decoded-only warning does not fail the covering root. On-disk set reports carry the ordered (full path, opened file identity, change token) witnesses of their confirmed forward chain. Compare the overlapping parts, including both requested and first cabinet, and revalidate the held witnesses before accepting a direct report. An unavailable identity, changed file or matching path alone cannot establish coverage. Otherwise use CAB-T-12w, one skipped source and a failed root. Item/issue paths retain the raw identity internally and follow the display rule in `UI_TEXT.md` §1 when shown. Tests exercise both source orders.

#### 5.2.9 Info view

`internal static InspectionReport? CabInspector.Inspect(IContentSource source, CancellationToken ct)` is added to
`Inspectors.Inspect` after `ApkInspector.Inspect` and before `MediaInspector.Inspect`. It returns null unless the
first 26 bytes satisfy `LooksLikeCabinet`. It reads through an `ICabSource` over `source`, with `limit` = the content
length, and builds the report of `UI_TEXT.md` §4 and §5: the format line; the section "Cabinet" (fields); the section
"CAB folders" (one line per CAB folder up to C-CAB-DETAILS-FOLDERS, then a count); the section "Signature". Damage
that `CabHeader.Read` reports as an exception becomes the report's warning with that text and a report without
sections. It never decodes data blocks.

For a recognized cabinet on Windows, an unmodified local `FileContentSource` may acquire `ICabTrustLease` before any report fields are parsed. The lease of §5.4 binds its held handle and the local pathname required by Windows. Repeat the CAB probe under that lease. Read the complete bounded signature area, compute its SHA-256, parse the signer claims and compare the applicable content digest. A broken reference never starts the helper. On a leased source call `lease.Verify(signatureAreaSha256, ct)`, disposing it on every completion or failure. If the source is a wrapper, nested, modified, remote or cannot acquire the lease, provide its structural details with the unchecked status. The lexical path alone cannot establish eligibility.
For the digest the inspector first asks
`CabAuthenticodeDigest.NotComparedReason(CabHeader header, HashAlgorithmName? algorithm)`, which tests in this order
and returns the reason of CAB-S-22 or null: the cabinet is part of a set (`iCabinet` is not 0, or a set flag);
the reserve is not exactly the signature layout (the sizes (20, 0, 0) and the eight zero bytes at reserve offset
12); the algorithm is none of the four; `cbCabinet` is above C-SIG-DIGEST-MAX. Only for null does it call
`Compute`, which requires such a header and throws `ArgumentException` for any other. The states and texts are in
`EMBEDDED_AND_SIGNATURES.md` §3.4 and §3.5.

`ViewerWindow` opens Info mode by itself for a program today (`IsExecutable(prefix)`); the same rule also applies
when `CabHeader.LooksLikeCabinet(prefix)`.

### 5.3 Cabinets inside other files

Specified in `EMBEDDED_AND_SIGNATURES.md` §2. Summary of the contracts:

1. `EmbeddedCabinetHostReader : IMemberReader, IVolumeStreams, IVolumeRediscovery, IListingNotes` lists the cabinets
   found in one PE image or one Windows Installer package. `Open(path, verifyOpened, ct, allowCabSiblings)` calls
   `Open(path, new CabDiskFiles(verifyOpened, allowCabSiblings), ct)`; the overload with an `ICabFileAccess` serves the tests and the
   fuzz target. `Open` reads the first 8 bytes: `4D 5A` selects `PeCabinetLocator`; the compound-file signature
   selects `CompoundFileReader` and `MsiCabinetIndex`; anything else is `InvalidDataException` (CAB-H-01). It runs
   the search once and exposes `CabinetCount` and `Cut`.
2. Each member is a file whose name ends in `.cab`, whose `Size` and `CompressedSize` are the cabinet's length, and
   whose `Details` says where it lies (CAB-H-10 to CAB-H-12x). `SharesCursor` is false; `Open(index)` returns a
   seekable read-only stream over the range or sector chain.
3. A member name ends in `.cab`, so `ArchiveProvider.EnumerateAsync` flags it as a container and `GetChildLocation`
   opens it through `OpenSpool`. No other code path creates a location for an embedded cabinet.
4. `ArchiveFormats.ContainsCabinets` (§5.2.7) runs the same reader; `TryOpenAsArchiveAsync` calls it on the device
   I/O thread.
5. External cabinets of an MSI are opened through the file-access seam without following a final link, at
   construction; at most C-MSI-EXTERNAL names are tried. The opened ones are part of `VolumeStreams`, so the existing
   witness checks cover them; `Rediscover` notices one that appears later.
6. One `HostBudget` per host file bounds the search (C-HOST-READ, C-HOST-CANDIDATES, C-HOST-CHAIN-STEPS), and at
   most C-HOST-CABS cabinets are listed.

### 5.4 Signatures

Specified in `EMBEDDED_AND_SIGNATURES.md` §3. Summary of the contracts:

1. `AuthenticodeSignature.ReadCab` is the CAB-only bounded envelope reader. Its shared `Read(ReadOnlyMemory<byte> blob, AuthenticodeSignatureFacts into)` is the existing private
   reader of `PeInspector.Extras.cs` (the method `Pkcs7` and its helpers), moved without behavior change;
   `PeInspector.ReadSignature` keeps its loop, its limit, its warning and its "Signatures" field and calls it for
   each entry of the certificate table.
2. `ISignatureTrustVerifier.TryAcquire(FileContentSource, CancellationToken, out SignatureTrustOutcome)` and `ICabTrustLease.Verify(ReadOnlyMemory<byte> signatureAreaSha256, CancellationToken)`,
   `SignatureTrustOutcome`, `SignatureTrustResult` and `SignatureTrustAnswer` (the helper's answer line: `Format` and
   `TryParse`) in `FileCat.Core.Inspect`; `Inspectors.TrustVerifier` is a static property that `AppServices` sets on
   Windows. `CabInspector.TrustStatus` is the pure mapping from a result to the status text. WP-R6 creates both lease/verifier
   interfaces, `SignatureTrustOutcome`, `SignatureTrustResult`, `Inspectors.TrustVerifier` (null in the product until
   WP-S1), `CabTrustSituation`, and `TrustStatus` with the rows that need no Windows result
   (`EMBEDDED_AND_SIGNATURES.md` §3.5; its tests set a scripted verifier where a row needs an outcome). WP-S1 adds
   `SignatureTrustAnswer`, the rows of §3.4, the verifier and the helper mode.
3. `ShellHostProtocol` gains `TrustArgument = "--verify-trust"` and `TrustRequest = 6`. `Program.Main` of the helper
   starts `CabinetTrust.Serve()` for that argument: one request, one answer line, exit. The `--serve` loop is
   unchanged.
4. `CabinetTrustVerifier` (Platform.Windows) acquires the lease, including the checked local path and original held file. Before G-SIG can pass, verify strict low-integrity start, guarded name and object, cancellation, deadline, a bounded complete transcript and normal exit. Display the result as the helper's report; only structural evidence determines review or refusal.

### 5.5 Write contracts

#### 5.5.1 Profile

```csharp
public enum ArchiveCabMethod { Stored = 0, Mszip = 1, Lzx = 3, Preserve = 255 }
public sealed record ArchiveCabOptions(ArchiveCabMethod Method);      // constructor refuses undefined values

// ArchiveWriteProfile: new property and constructor parameter, appended; the parameter is named `cab`
[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
public ArchiveCabOptions? Cab { get; }
public ArchiveWriteProfile(ArchiveWriteFormat format, int version = 1, int compressionLevel = 0, int dictionaryBytes = 8 * 1024 * 1024,
    ArchiveSevenZipOptions? sevenZip = null, ArchiveRar5Options? rar5 = null, ArchiveEncryptionOptions? encryption = null,
    ArchiveCabOptions? cab = null)
public static ArchiveWriteProfile ForCab(ArchiveCabMethod method, int windowExponent = 0, int level = 0);
```

Validation, version 2, `ArchiveWriteFormat.Cab`: `cab` not null; `sevenZip` and `rar5` null; encryption `None`; and

| `Method` | `compressionLevel` | `dictionaryBytes` |
|---|---|---|
| `Stored` | 0 | 0 |
| `Mszip` | 1, 2 or 3 | 0 |
| `Lzx` | 2 or 3 | `1 << e` with e from 15 to 21 |
| `Preserve` | 3 | 0 |

For every other format the constructor requires `cab` to be null. Version 1 with `ArchiveWriteFormat.Cab` throws
`ArchiveEncryptionOptions.Invalid()`. Before shifting, `ForCab` requires the supplied LZX exponent to be 15–21 and
every other method's exponent to be zero. It maps that zero to zero and builds version 2. Validating only after
the shift would accept exponents such as 53 as 21 because the C# shift count is masked. Record equality includes
`Cab`. Omit the null property from edit-session reflection JSON to preserve the existing profile shape.
Every place that copies a profile field by field carries `Cab` (row P15).

Encoding (`ArchiveWriteProfileEncoding`, in `Write` and `Decode`), version 2, 13 little-endian `int32`:

| Slot | JSON field | Value for CAB |
|---|---|---|
| 0 | `format` | 10 |
| 1 | `version` | 2 |
| 2 | `level` | `CompressionLevel` |
| 3 | `dictionary` | `DictionaryBytes` |
| 4 | `codec` | `(int)Cab.Method` |
| 5 to 12 | `filter`, `modelOrder`, `modelMemory`, `deltaDistance`, `header`, `encryption`, `countPower`, `algorithm` | 0; any other value is refused on decode |

Vectors (pinned in `TESTS.md` ArchiveCabProfileTests): `ForCab(Lzx, 21, 2)` = `[10, 2, 2, 2097152, 3, 0, 0, 0, 0, 0, 0, 0, 0]`;
`ForCab(Mszip, 0, 2)` = `[10, 2, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0]`; `ForCab(Stored)` = `[10, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]`;
`ForCab(Preserve, 0, 3)` = `[10, 2, 3, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0]`. Each is 52 bytes: the thirteen numbers as
little-endian `int32`.

`ArchiveCabMethod.Preserve` is valid only for a plan with a source. A creation plan (no source) with `Preserve`, and a
plan with a source and any other method, are refused by the planner with `InvalidRequest`.

#### 5.5.2 Planner (`ArchiveCabTransformPlan : ArchiveContainerTransformPlan`)

```csharp
public static ArchiveCabTransformPlan Create(ArchiveWriteProfile profile, ArchiveAssessment? source,
    IReadOnlyList<ArchiveTransformInput> inputs, IReadOnlyList<ArchiveTransformEdit> edits,
    IReadOnlyList<ArchiveTransformAddition> additions, CancellationToken ct = default);          // tests, the fuzz harness and the worker
internal static ArchiveCabTransformPlan CreateCaptured(ArchiveWriteProfile profile, ArchiveAssessment? source,
    IReadOnlyList<ArchiveTransformInput> inputs, IReadOnlyList<ArchiveTransformEdit> edits,
    IReadOnlyList<ArchiveTransformAddition> additions, ArchiveCapturedInputCost captureCost, CancellationToken ct,
    ArchiveCapturedInputs? captureOwner = null, IReadOnlyList<ArchiveCapturedDirectoryMerge>? directoryMerges = null,
    long retainedHeapBytes = 0);                                                                 // the shape of ArchiveZipTransformPlan.CreateCaptured
internal static long OutputBound(ArchiveCabTransformPlan plan);
internal IReadOnlyList<CabOutputFolder> Folders { get; }       // §4.6 result
internal CabOutputHeader Header { get; }                       // §5.7.2
internal IReadOnlyList<CabOutputFolderEntry> FolderEntries { get; }
internal IReadOnlyList<CabOutputEntry> Entries { get; }
internal IReadOnlyList<(int Output, string Witness)> RequiredWitnesses { get; }   // raw CAB folders: output index, source witness hash
internal IReadOnlyList<int> EncodedFolders { get; }            // output indexes of the encoded CAB folders
internal IReadOnlySet<int> OmittedDirectoryIds { get; }        // D-W09: captured directory IDs
internal bool RemovesSignature { get; }                        // the source's features carry the signature bit
internal TimeSpan ExtraCpu { get; }                            // §7.2
internal ArchiveCabReviewFacts Facts { get; }                  // §5.8.1
internal sealed record CabOutputFolder(ushort TypeCompress, int SourceFolder, bool Raw, long UncompressedBytes,
    long DataBytesBound, IReadOnlyList<CabOutputFile> Files);
    // SourceFolder: the source CAB folder a raw or re-encoded CAB folder comes from; −1 for a CAB folder FileCat creates.
    // DataBytesBound: for a raw CAB folder its exact CFDATA run length, the source witness's RunBytes; otherwise blocks × (8 + methodMax).
internal sealed record CabOutputFile(int OutputMember, int SourceMember, int InputId);
    // OutputMember: index into Expected.Members. SourceMember: index into the source manifest's members, or −1.
    // InputId: the captured input that supplies the content, or 0. Exactly one of SourceMember and InputId is set.
internal sealed record ArchiveCabReviewFacts(int RawFolders, int ReencodedFolders, long ReencodedBytes, int RemovedFolders,
    long NewFolderBytes, ushort NewFolderType, long LzxEncodedBytes, bool ReencodesBlocksWithoutChecksum,
    int BlocksWithoutChecksum, int Blocks, TimeSpan ExtraCpu, int OmittedDirectories,
    IReadOnlyList<string> OmittedDirectorySamples, int AdjustedTimes, int VanishedDirectories,
    IReadOnlyList<string> VanishedDirectorySamples, int ReencodedNames, bool RemovesSignature)
{
    internal const int CpuNoticeSeconds = 60;            // C-CAB-CPU-NOTICE
}
    // NewFolderBytes is −1 when no CAB folder is added. LzxEncodedBytes: the uncompressed bytes of every encoded LZX CAB folder.
    // BlocksWithoutChecksum and Blocks: summed over the source's CAB folders (from the witnesses and the features).
    // Each sample list holds at most ArchiveCapturedSelection.MaximumExclusionSamples names, in ordinal order.
    // The planner leaves VanishedDirectories at 0 and its samples empty; ArchiveWorkflowReview.CabFacts fills them (§5.8.1).
```

The planner:

1. Requires `profile.Format == Cab`, `Version == 2`, the `Preserve` rule of §5.5.1, and, with a source,
   `source.Manifest.Profile == profile` and a non-null `source.FolderWitnesses` whose count equals the features'
   CAB folder count, each with `RunBytes` from 0 to `source.SourceLength` and all together at most
   `source.SourceLength`; anything else is `InvalidRequest`. Every sum of sizes in the planner is checked
   arithmetic over these bounded values.
2. Decodes the source features and member metadata (§5.6) and applies the namespace rules of the existing container
   planners to edits and additions, in the same order and with the same texts as `ArchiveZipTransformPlan`: names are
   validated by `ArchiveWritePolicy.ValidateName`; duplicates are told apart by occurrence; a rename onto an existing
   name, a file under a file, and names that differ only in case behave as for ZIP. Conflicts are resolved before
   planning, by the workflow layer, as for every format: the edits and additions the planner receives are final, and
   they are exactly what the transform request carries.
3. Treats directory additions by D-W09: none becomes a member; each counts as a used capture; `OmittedDirectoryIds`
   lists those with no file member below their name in the plan's output (a file the cabinet already holds below
   that name counts). Determine this on final file paths with a separator-delimited ordinal prefix lookup into sorted
   names. Count/sample omitted additions by name on both sides; only the parent's `CapturedDirectory` supplies a
   native ID. The wire sends directory metadata/name, never this ID or a read grant. The worker produces the same
   manifest and an empty native-ID set. Refuse a direct uncaptured `CreateFolderEntry` (CAB-OP-08) at job admission.
4. Applies §4.6 and its refusals, each with its text attached (§4.5).
5. Computes every output member: name (raw path), type `File`, occurrence, length and SHA-256 (from the source member
   or the input), and metadata (`ArchiveCabMetadata` from the source member; for a renamed file with the name of
   `CabNames.TryRename`; for an added or replaced file built from the input by `FORMAT.md` A.6). It counts the added
   and replaced files whose time A.6 had to move into the range a cabinet stores (`AdjustedTimes`).
6. Builds the output header. For a creation, `setID` is computed from the members first (`FORMAT.md` A.2): the
   manifest's `ContentDigest` covers the members and not the features, so it is known before the features are built.
   Then builds the features (§5.6), `Expected`, `RequiredWitnesses` and `EncodedFolders`.
7. `OutputBound` = `max(C-CAB-STAGE-MIN, headerBytes + tableBytes + Σ DataBytesBound)`, where
   `headerBytes` = 36, plus `4 + cbCFHeader` when the output has reserve fields; `tableBytes` =
   `folders × (8 + cbCFFolder) + Σ over files (16 + name bytes + 1)`; for an encoded CAB folder
   `blocks = ceil(UncompressedBytes / 32768)` and `methodMax` = C-CAB-BLOCK-STORED, C-CAB-BLOCK-MSZIP-W or
   C-LZX-FRAME-MAX by its method. A bound above C-CAB-MAX is refused with CAB-OP-04 (D-W15).
8. Computes `ExtraCpu` (§7.2) and `Facts`: the counts of raw, re-encoded and removed source CAB folders, the sizes,
   the omitted directories of step 3 with their names, `AdjustedTimes`, the names `TryRename` re-encoded, and
   whether a re-encoded CAB folder has a block without a checksum (from the source witnesses). The directories that
   vanish are not the planner's to count, because the planner does not see which folders the user named: §5.8.1.

`ArchiveCapturedInputs.CreatePlan` gains the `Cab` arm (§2.4, C14).

### 5.6 Manifest

**Member** (one per file entry, in file-entry order): `Name` = raw path; `Type` = `File`; `Occurrence` by the existing
rule; `Length` = `cbFile`; `Sha256` of the content; `Metadata` = `ArchiveCabMetadata`:

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | Schema, 1 |
| 1 | 2 | `attribs`, little-endian, all 16 bits |
| 3 | 2 | `date` |
| 5 | 2 | `time` |
| 7 | 2 | Name length n, 1 to 255 |
| 9 | n | Name bytes exactly as in the `CFFILE`, without the NUL |

Total 9 + n bytes, at most 264. It holds no CAB folder index and no offset, so `MemberMetadataSha256` of a file is
stable when other files change.

```csharp
public static class ArchiveCabMetadata
    public static byte[] Encode(ushort attribs, ushort date, ushort time, ReadOnlySpan<byte> nameBytes);
    public static (ushort Attribs, ushort Date, ushort Time, byte[] NameBytes) Decode(ReadOnlySpan<byte> metadata, string memberName);
```

`Decode` refuses, with `ArchiveManifestMember.Invalid()`, any other schema or length, and a name that
`CabNames.Decode` maps to a different raw path than `memberName`.

**Features** (`ArchiveCabFeatures`), 46 + 10 × folders bytes, at most 10,286:

| Offset | Size | Field |
|---|---|---|
| 0 | 1 | Schema, 1 |
| 1 | 1 | Bit 0: the cabinet carries a signature (`FORMAT.md` A.9). Other bits 0 |
| 2 | 2 | Header `flags` |
| 4 | 2 | `setID` |
| 6 | 2 | `iCabinet` |
| 8 | 2 | `cbCFHeader` |
| 10 | 1 | `cbCFFolder` |
| 11 | 1 | `cbCFData` |
| 12 | 32 | SHA-256 of the header reserve bytes (of the empty string when there are none) |
| 44 | 2 | CAB folder count f, 0 to 1,024 |
| 46 + 10 i | 2 | `typeCompress` of CAB folder i |
| 48 + 10 i | 2 | `cCFData` |
| 50 + 10 i | 4 | Uncompressed size |
| 54 + 10 i | 2 | Number of file entries that belong to CAB folder i |

```csharp
public static class ArchiveCabFeatures
    public static byte[] Encode(bool carriesSignature, ushort flags, ushort setId, ushort iCabinet, ushort cbCFHeader, byte cbCFFolder,
        byte cbCFData, ReadOnlySpan<byte> headerReserve, IReadOnlyList<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)> folders);
    internal static byte[] EncodeWithReserveDigest(bool carriesSignature, ushort flags, ushort setId, ushort iCabinet,
        ushort cbCFHeader, byte cbCFFolder, byte cbCFData, ReadOnlySpan<byte> headerReserveSha256,
        IReadOnlyList<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)> folders);
    // Require 32 digest bytes. Encode hashes the physical reserve bytes once and calls this method.
    public static void Validate(ReadOnlySpan<byte> features, int? memberCount = null);
    public static bool CarriesSignature(ReadOnlySpan<byte> features);
    public static int FolderCount(ReadOnlySpan<byte> features);
```

The file counts, in order, map the manifest's members to CAB folders; their sum equals the member count. The features
of an output are fully predictable by the planner: for an encoded CAB folder `cCFData` is `ceil(size / 32768)`.
`Validate` refuses any other schema or length, a count sum that differs from `memberCount` when that is given, and
values §4.5 would refuse.

**Parent byte checks (WP-W3).** `CabPhysicalVerification` in `FileCat.Core/Archives/Cab/` observes the held,
admitted source and the sealed stage. It has no codec, writer or worker-witness implementation. From the retained
views it reads the fixed header, bounded reserve sizes, folder table and contiguous CFDATA runs with checked offsets
and counts (FORMAT A.1–A.5, A.7). It also reads the bounded `CFFILE` rows in order and checks raw name, flag, size,
attributes, time, folder and offset against the manifest's grouped member lengths. It verifies table/run endpoints,
physical reserve sizes and header reserve digest. On a source assessment `ArchiveAssessmentClient` checks this
physical table, each measured run length, raw witness and both checksum counts against the worker response on
the same retained source view, before returning the catalog to review/planning. A disagreement with an admitted
worker response on the matching held object is `ProtocolViolation`; a failed native rereview is `SourceChanged`.
A worker cannot relabel two
equal-size source entries or substitute folder membership by making its own digests agree. This admission scan
is separate from the later stage comparison. In the verification role `ArchiveVerificationClient` performs the
stage check with the complete plan. For each raw output index it compares the source and stage
`typeCompress`, `cCFData`, folder reserve and the entire physical record run byte for byte through fixed buffers, with
the source ordinal selected by the parent plan. Only the relocated `coffCabStart` is allowed to differ in a raw folder
entry. For each encoded index it checks every stored checksum against the checksum computed directly from the record
by FORMAT A.7, including a computed zero. It uses physical lengths bounded by the retained object, checks cancellation
at every record and buffer refill and refuses malformed/mismatched bytes before publication (CAB-V-01 for preserved
bytes or structural expectations, CAB-V-02 for an encoded checksum). These comparisons run in addition to the fresh
worker's strict decompression and manifest comparisons. A whole-file SHA-256 and length match against the retained
snapshot, as already required by `ArchiveJournaledSnapshotPreparation`, supplies the independent byte comparison on
exact restoration. The snapshot path also runs the fresh strict verifier with every folder classified as raw.

**What is bound, and by what**

| Fact | Bound by |
|---|---|
| File content | Member `Sha256` (decoded by the assessor and by the fresh verifier) |
| Name bytes, name flag, attributes, date, time | Member metadata |
| File order and membership in CAB folders | Member order and the features' file counts |
| Header flags, set fields, reserve sizes, header reserve bytes, signature presence | Features |
| Method, block count and size of every CAB folder | Features |
| CAB folder reserve, every block's checksum field, data block reserve and payload, of a raw CAB folder | The witness hash and the parent's byte-for-byte comparison of the two grants |
| That each newly encoded checksum field equals the recomputed value, including zero | The fresh checksum calculation, witness count and the parent's physical check |

**Witness.** `public sealed record ArchiveCabFolderWitness(string Sha256, long RunBytes, int BlocksWithoutChecksum, int IncorrectZeroChecksums)`.
For CAB folder i: `Sha256` = `SHA-256( "FCCABW1" ‖ u16 typeCompress ‖ u16 cCFData ‖ CFFOLDER.abReserve ‖ every CFDATA record of the CAB folder, complete, in order )`;
`RunBytes` = the number of bytes of those `CFDATA` records (headers, reserves and payloads; 0 for a CAB folder
without data); `BlocksWithoutChecksum` counts all stored zero fields, `IncorrectZeroChecksums` counts the subset
whose recomputed value is nonzero. Nonzero incorrect fields have already failed strict admission. `RunBytes` is what lets the planner, a pure function of the assessment, compute the exact size of
a raw CAB folder (§5.5.2 step 7); the features cannot carry it, because for an encoded CAB folder it is not known
before the encoding.
The assessment worker and the verification worker send all witnesses in the record of §5.9.2.
`ArchiveAssessment` gains `IReadOnlyList<ArchiveCabFolderWitness>? FolderWitnesses` (null for every other format).

**Proof that an untouched CAB folder was copied byte for byte, and that encoded blocks have checksums.** The assessor
(one worker process) reports the source's witnesses. The transform worker copies the records. The fresh verifier
(another worker process, which sees only the sealed stage) reports the output's witnesses.
`ArchiveVerificationClient.VerifyAsync` gains the optional parameters
`IReadOnlyList<(int Output, string Witness)>? requiredWitnesses = null`, `IReadOnlyList<int>? encodedFolders = null`,
and `ArchiveCabVerificationProof? cabProof = null`. WP-W3 supplies this public sealed type with internal factories
`ForTransform(ArchiveRetainedBinding? original, IReadOnlyList<(int Output, int Source)> rawMap)` and
`ForSnapshot(ArchiveRetainedBinding snapshot)`. It freezes the map and borrows the retained binding for this call.
The transform caller derives the map from raw `plan.Folders` with their output ordinal and `SourceFolder`.
The verifier opens the parent's sealed-stage view and the retained source view itself. The snapshot variant compares
the sealed-stage length and SHA-256 with the held snapshot. For CAB the proof and both lists are mandatory, even
when the lists are empty. For the ten other formats they must all be null. Before launching the verifier require distinct,
in-range output indexes that partition `[0, FolderCount)`, distinct in-range raw source ordinals, a valid SHA-256 for every raw folder and exactly the parent
plan's source ordinal for each physical comparison. A missing, duplicate or uncovered index is `InvalidRequest`.
For a creation all folders, including a synthesized empty folder, are encoded. An exact snapshot uses all raw indexes.
After its three-digest comparison it requires, for each pair, `observed.FolderWitnesses[Output].Sha256 == Witness`
(the reported run length must also match the independently measured physical length),
and otherwise throws `ArchiveWriteException(VerificationFailed, …)` with CAB-V-01 attached; and for each index of
`encodedFolders` it requires `observed.FolderWitnesses[index].IncorrectZeroChecksums == 0`, and otherwise throws the
same with CAB-V-02. The caller in `ArchiveRetainedTarPipeline` passes the plan's `RequiredWitnesses` and
`EncodedFolders` when the plan is an `ArchiveCabTransformPlan`; the caller in `ArchiveJournaledSnapshotPreparation`
passes every source witness with its own index and no encoded index, because a retained snapshot is a byte copy. In
addition the transform worker compares the SHA-256 of the records it wrote for each raw CAB folder with the witness
from its own strict read of the pinned source and fails with `SourceChanged` on a difference, as the RAR5 and 7z
engines do for copied packed data.

### 5.7 Worker engines

#### 5.7.1 `StrictCabCatalog`

```csharp
internal static CabWriteCatalog Read(Stream source, string revision, CancellationToken ct);   // revision: the SHA-256 of the whole file, computed by the caller
internal static ArchiveWriteManifest Manifest(ArchiveWriteProfile profile, CabWriteCatalog catalog, CancellationToken ct);
internal sealed record CabWriteCatalog(string Revision, long Length, CabHeader Header, IReadOnlyList<CabCatalogFile> Files,
    byte[] Features, IReadOnlyList<ArchiveCabFolderWitness> Witnesses);
internal sealed record CabCatalogFile(string Name, long Length, string Sha256, byte[] Metadata);   // one per file entry, in entry order
```

`Read`:

1. `Revision` = `revision`; `Length` = `source.Length`. The catalog never hashes the file itself: the assessment
   worker has computed `PhysicalDigest(source, ct)` before its format branch, and the rewrite engine computes it to
   check the source (§5.7.3).
2. Wrap `source` as an `ICabSource` that reads forward through one buffer of C-CAB-READ-BUFFER bytes (65,524, the
   most one proxied read returns, so a refill is one frame); `CabHeader.Read(source, 0, Length, ct)`. An
   `InvalidDataException` or `EndOfStreamException` of the parser, and a non-null `FileTableDamage`, is
   `InvalidArchive`. Every other exception (cancellation, an I/O failure of the proxy) passes unchanged.
3. `CabRules.ClassifyHeader`; a finding throws `ArchiveWriteException(CabRules.WireReason(rule), …)`.
4. `CabRules.ClassifyBlocks`; the same. Its facts give every CAB folder's uncompressed size and run length.
5. Budget, before anything is decoded: the existing `ArchiveWriteBudget` is charged with the member count, the name
   and metadata bytes, and the logical bytes, as `StrictZipCatalog` does. The sum of the CAB folders' uncompressed
   sizes above `MaxLogicalBytes`, a file above `MaxPayloadBytes`, or more than `MaxMembers` members is
   `BudgetExceeded`.
6. For each CAB folder in order: create a `CabFolderDecoder` over a block source that also feeds every record's bytes
   to the witness hash, counts those bytes (`RunBytes`) and computes both checksum counts in §5.6; decode block by
   block; feed the output to the
   SHA-256 of each file whose range covers it (ranges are contiguous by the rules `UnownedBytes` and
   `OverlappingFiles`); after each block require `LastConsumed == LastPayloadLength` (`UnusedBlockBytes`), except
   that for the CAB folder's last block one byte more is allowed when `PadPending` is true (`CODECS.md` §3.7); `ct`
   per block. A decoder error or checksum mismatch is `InvalidArchive`; the expansion rule of D-R06 is
   `BudgetExceeded`. Read through confirmed EOF even after the last member byte. At the end `Produced` must
   equal the CAB folder's uncompressed size and an LZX decoder must pass `FinishFolder` (CODECS §4.2).
7. Build the features and the catalog.

Source passes of an assessment: one for the worker's digest; at most one for the tables and the walk of the block
headers, which reads forward through the buffer and so can touch every byte once; one for the decoding. That is at
most three of the four budgeted (C-CAB-PASSES-ASSESS).

For the admitted contiguous layout, the accounting unit is the bytes **requested** by the proxy. Keep one
forward cache per phase across every CAB folder and member, with no read-ahead beyond the phase's end. The table
and block-header walk share that cache, including bytes already fetched beyond a variable-length name. Block
payload visits in strict decode and in the rebuild each use a single monotonic cursor, also across folder
boundaries. Retain the small parsed reserve arrays for the later table writes. A fresh buffered stream per file
or per folder can re-request the same following 65,524 bytes and does not satisfy these bounds. Fill a short
native read inside the same parent `ArchiveIoAuthority` CAB read request (cancellable, stop on unexpected EOF),
so a short OS read does not spend the grant a second time. Noncanonical input stops on its existing bounds or
worker allowance. Parent-held physical checks and native rereviews are additional local I/O, outside this wire
allowance. Bound each admission's parent source scan by one monotonic traversal. The later raw comparisons add
at most one traversal of the held source and one of the sealed stage, plus fixed header reads for consent.
Charge/test native rereviews, snapshot copying and sealing separately.

`Manifest` builds the members of §5.6. `ArchiveAssessmentWorker.Run` gains the branch
`if (Format == Cab) { var catalog = StrictCabCatalog.Read(source, physicalDigest, ct); manifest = StrictCabCatalog.Manifest(request.Profile, catalog, ct); witnesses = catalog.Witnesses; }`
and sends the witness record after the last member record (§5.9.2). The catalog revision is `catalog.Revision`.

A cabinet that the strict catalog admits has, by construction: the standard layout, no set field in use, no unknown
bit, every byte of the file accounted for (header, tables, records, and either nothing or the exact signature area
after `cbCabinet`), and every payload byte consumed by its decoder.

#### 5.7.2 `CabArchiveWriter`

```csharp
internal sealed class CabArchiveWriter
    CabArchiveWriter(Stream stage, CabOutputHeader header, IReadOnlyList<CabOutputFolderEntry> folders, IReadOnlyList<CabOutputEntry> files, CabHeader? pinnedSourceHeader, CancellationToken ct);
    void WriteTables();                                   // header, CFFOLDER array with zero offsets and counts, CFFILE array
    void BeginFolder(int index);
    void WriteRawRecord(ReadOnlySpan<byte> record);       // a complete CFDATA record of a raw CAB folder
    void WriteBlock(ReadOnlySpan<byte> payload, int cbUncomp);   // computes the checksum; requires cbCFData == 0
    void EndFolder();
    long Complete();                                      // rewrites the header and the CFFOLDER array; returns the length
internal sealed record CabOutputHeader(ushort Flags, ushort SetId, ushort ICabinet, ushort CbCFHeader, byte CbCFFolder, byte CbCFData,
    string HeaderReserveSha256);                          // Flags is 0 or 0x0004. Length and digest describe the expected bytes.
internal sealed record CabOutputFolderEntry(ushort TypeCompress, int ReserveSourceFolder, int PlannedBlocks); // −1 when no folder reserve is needed
internal sealed record CabOutputEntry(uint CbFile, uint UoffFolderStart, ushort IFolder, ushort Date, ushort Time, ushort Attribs,
    ReadOnlyMemory<byte> NameBytes);                      // in output order: CAB folder by CAB folder, ascending offset
```

The three records are computed by `ArchiveCabTransformPlan` (`Header`, `FolderEntries`, `Entries`) from §4.6. Its
assessment supplies digests, lengths and source folder ordinals. For an unsigned rebuild it retains the source header
reserve digest from feature bytes 12–43. For a creation or signature removal it uses SHA-256 of empty bytes. A raw
folder with a nonzero reserve selects its source folder ordinal. Each other entry uses −1. `WriteTables` copies the
named reserve bytes from `pinnedSourceHeader`, obtained by strict reading of the worker's retained source. It checks
the header length and SHA-256 and every selected folder reserve length before writing. Backpatching uses those same
bytes. A missing source or mismatch fails before publication.

Offsets are fixed before any data is written, because the header and tables do not depend on compression: the header
size, `cFolders × (8 + cbCFFolder)` and the file entries are known from the plan. Data follows in CAB folder order.
`EndFolder` requires the number of blocks written to equal `PlannedBlocks`, which is 0 only for a raw CAB folder
without data and for the single empty CAB folder of §4.6 rule 7; any other difference is an
`InvalidOperationException`, a defect. `Complete` sets `cbCabinet`, each `coffCabStart` and each `cCFData`, and
refuses a length above C-CAB-MAX with `BudgetExceeded` (a guard: the plan's bound already excludes it). The stage is
written once in order plus one rewrite of the header and CAB folder array, within the stage proxy's allowance of four
times the bound.

#### 5.7.3 `CabRewriteEngine`

```csharp
internal static ArchiveWriteManifest Rebuild(Stream? original, string? expectedRevision, ArchiveWriteProfile profile, Stream stage,
    IReadOnlyList<ArchiveTransformEdit> edits, IReadOnlyList<ArchiveTransformAddition> additions,
    ArchiveTransformInput[] inputs, Func<int, Stream> open, CancellationToken ct);
```

1. With a source: `ArchiveAssessmentWorker.PhysicalDigest(original, ct)` must equal `expectedRevision`
   (`SourceChanged` otherwise), as in the TAR engines; then `StrictCabCatalog.Read(original, expectedRevision, ct)`.
2. Recompute the output by the same pure function the planner uses: `ArchiveCabTransformPlan.Create(profile,
   assessment, inputs, edits, additions, ct)`, where `assessment` is built from step 1's catalog
   (`new ArchiveAssessment(manifest, catalog.Revision, catalog.Length, catalog.Revision) { FolderWitnesses = catalog.Witnesses }`).
   The worker therefore derives the CAB folder plan from the request alone and never receives it. Without a source
   the assessment is null.
3. `CabArchiveWriter.WriteTables()`.
4. For each output CAB folder: raw → read the source CAB folder's `CFDATA` records in order and copy each with
   `WriteRawRecord`, feeding the witness hash of §5.6, then compare the result with the catalog's witness of that
   source CAB folder (`SourceChanged` on a difference); encoded → build the CAB folder's input as a forward-only
   concatenation stream of its files in order (a surviving source file is read from one `CabFolderDecoder` pass over
   its source CAB folder, in which the bytes of deleted and replaced files are decoded and discarded; a new or
   replacing file from `open(inputId)`), hash each file's bytes while they pass, and feed the stream to the method's
   encoder (`CabLzxEncoder.Encode`, or per-frame `CabMszipEncoder.EncodeFrame`, or stored frames of 32,768 bytes),
   whose blocks go to `WriteBlock`. One `CabLzxEncoder` instance serves every LZX CAB folder of the call; its level
   is the profile's `CompressionLevel`.
5. Every input must yield exactly its declared length and SHA-256 (`SourceChanged` otherwise); every surviving source
   file's SHA-256 must equal the catalog's.
6. `Complete()`; build and return the manifest of the output from the plan's members and features (the values the
   parent expects), using the hashes observed in step 4.

A touched source CAB folder is decoded exactly once in step 4, in order, because its surviving files appear in the
output CAB folder in source order (§4.6 rule 3). Source passes of a transform: one for the digest, at most one for
the tables and block headers, one for the strict decoding of step 1, and at most one for step 4 (each source CAB
folder is either copied or decoded again there): at most four of the five budgeted (C-CAB-PASSES-SOURCE). `ArchiveTransformWorker.RunAfterIsolation` gains the branch
`else if (Format == Cab) manifest = CabRewriteEngine.Rebuild(source, request.Source?.SourceSha256, request.Profile, stage, request.Edits, request.Additions, request.Inputs.Values.ToArray(), Open, ct);`.

### 5.8 Provider, jobs and user interface

#### 5.8.1 Reviews and consents

Every change to an archive runs as a job through `ArchiveNativeJobBackend.ExecuteCore`: it assesses the current bytes
of the archive in a worker, captures the inputs, builds the review (`ArchiveJobPlanning.Review` →
`ArchiveWorkflowReview`), asks the job's decisions (`ReviewAdditionConflicts`, then `ConfirmTogether`), creates the
plan (`CreateSelectedPlan` when a conflict policy is set, else `CreatePlan`) and calls
`ArchiveJournaledContainerPreparation.PrepareAsync`, which runs the transform and the fresh verification; publication
follows it. `ExecuteCore` is the only caller of `PrepareAsync`. For
`ArchiveWriteFormat.Cab` the order becomes (new steps in bold; texts in `UI_TEXT.md` §2.3):

1. Assess the source (a refusal is worded by §5.8.3). For a CAB source the parent reads the fixed header and
   signature-reserve fields itself from the same native observation using `CabSignatureLocator` (FORMAT A.9).
   The signature classification must agree with the returned features. A broken reference or disagreement stops
   the job before any question or stage; the worker cannot suppress consent by clearing its reported flag.
2. Capture the inputs; `planning.Review`. **`ArchiveWorkflowReview.Prepare` refuses with CAB-OP-09** when `incoming`
   is not empty, holds no file addition, and there is no member edit and no folder edit.
3. `ReviewAdditionConflicts` (unchanged), which gives `replace`.
4. **Facts.** `var facts = review.CabFacts(request.AddConflictPolicy is not null, replace, ct);`
   `internal ArchiveCabReviewFacts? CabFacts(bool selected, bool replaceExisting, CancellationToken ct)` creates the
   plan exactly as step 7 will, with every consent set (`CreateSelectedPlan` when `selected`, else `CreatePlan`),
   takes its `Facts`, fills in the vanished directories (below), and disposes the borrowed input view only when it
   created an `ArchiveWorkflowSelection`. The ordinary plan is a value held by the review; the review's captured
   inputs stay open. It returns null when
   the selection it created has no change (`HasChanges` is false: every incoming file was skipped); steps 5 and 6
   then ask no CAB question. In execution, calculate `HasChanges` for **both** plan paths from effective file
   additions and member edits. With none, end before signature/omission consent, staging, publication or source
   removal, even when no conflict policy was set, inputs were excluded, or the target is new. Report the skipped
   and excluded counts separately, indicate whether an existing archive was kept or no archive was created, and
   leave every original. A review-only empty plan remains valid. Every refusal of the
   planner (§4.5) therefore surfaces here, before any CAB question is asked; `CabFacts` writes the log line of
   §4.5 for it and lets it pass.
5. **Signature removal (OD-3)**, when `facts` is not null and `facts.RemovesSignature`:

```csharp
var answer = job.Ask(new ConfirmRequest(/* CAB-RV-01 title */, /* CAB-RV-01 text */, request.ArchivePath,
    "archive-cab-signature-" + source.CatalogRevision, [DecisionAction.CancelJob, DecisionAction.Proceed])
    { InitialAction = DecisionAction.CancelJob, ProceedLabel = "Remove signature", OffersApplyToAll = false });
if (answer.Action != DecisionAction.Proceed) { job.Cancel(); job.Checkpoint(); }
signatureGrant = new ArchiveCabSignatureGrant(native.Original!.Reviewed, source.CatalogRevision);
```

6. `ConfirmTogether`, with the **CAB parts** below added after the existing ones.
7. Create the plan, passing `new ArchiveCabConsents(true, true)` (proceeding accepted every listed item, as for the
   existing `exclude` and `precision`); `PrepareAsync(…, signatureGrant)`.
8. After publication: **the summary additions** CAB-RV-13 and CAB-RV-14, and for a move `Remove` with `keptByDesign`.

**The signature question.**

- It is a decision of its own, never a part of `ConfirmTogether`, so its title and its danger-styled Proceed button
  always name the loss.
- It is asked for the bytes just assessed: the request ID carries the catalog revision (the cabinet's SHA-256). A
  queued job asks when it runs; a job whose cabinet changed after it was queued stops with the existing "changed
  after the queued review" refusal before it could ask; an edit commit asks at commit. The answer is a local variable
  of this execution. It is not written to the journal, the session or any setting, and "apply to all" is not offered.
- Enforcement uses the internal job-local record `ArchiveCabSignatureGrant(ArchiveFileObservation Original, string Revision)`.
  `ArchiveJournaledContainerPreparation.PrepareAsync` gains `ArchiveCabSignatureGrant? signatureGrant = null`. It
  rechecks the held original's native observation and signature classification against `plan.Source` before creating
  anything. A signed input requires the grant's exact native observation (`Matches`) and revision equal to both the
  plan's source SHA-256 and the held original's SHA-256; missing/stale consent throws `InvalidRequest` with CAB-RV-G1.
  Unsigned inputs cannot consume a signed grant. `ExecuteCore` passes its local variable. The two review-time dry runs in
  `ArchiveTargetReview` and `CabFacts` create a plan and discard it, and never reach preparation.
- Hints. Each surface's own confirmation shows CAB-RV-08 beforehand, when
  `ArchiveCabFeatures.CarriesSignature(command.Target.Assessment.Manifest.Features)` is true for the reviewed target:
  appended to the question of `MainViewModel.DeleteNativeArchiveMembersAsync`; in
  `RenameNativeArchiveMemberAsync`, whose "Rename in archive" confirmation is then asked for a single file too; in
  the CAB-P-07 question of `PackAsync`; and in `CommitNativeArchiveSessionAsync`, which asks
  `Dialogs.ConfirmAsync("Commit into a signed cabinet", CAB-RV-08, "Commit")` after the archive review (and any
  valid exact-member rebase) admits a changed edit, before creating its commit copy. A missing, conflicting or
  unchanged edit stops with its own review outcome. For F5 and F6 the destination
  dialog shows CAB-RV-08 as a warning text block of its own, as it shows the existing remote-replacement warning,
  when `ArchiveProvider.CarriesSignature(Location)` is true (the cached index's reader is a `CabReader` whose header
  carries a signature; no file is read). `PrepareNativeArchiveEditAsync` shows the notice CAB-RV-08e when an edit of
  a member of a signed cabinet starts.
- **Save copy of a CAB member** saves the edited file to a fresh destination name. Today the picker only excludes
  the working file itself and `PublishSaveCopy` can replace an existing destination. `SaveSessionCopyAsync` passes
  `replaceExisting: false` for CAB sessions through `EditSessionStore.PublishSaveCopy` and `IEditCopyPublisher`.
  Windows' `PublishEditCopyCore` refuses an existing reviewed destination before replacement and always uses
  `NtFile.Rename(..., replace: false)` on the held output in this mode. The Unix publisher uses a strict
  capability that calls `UnixRename.NoReplace` on the verified same-directory stage (Linux `RENAME_NOREPLACE`,
  macOS `RENAME_EXCL`). Return an error when those flags are unsupported. Generic
  `UnixFileOperations.Move(false)` can fall through `NoReplaceWithoutFlags` to a check followed by replacing
  rename, so it cannot implement this capability. A missing capability or occupied/racing name keeps the edit.
  CAB-RV-18 asks for a fresh name when occupied. CAB-RV-19 asks for a different location when atomic no-replace
  is unavailable. These rules cover the originating archive, aliases and other existing files regardless of extension;
  an existing unrelated destination also requires a new name. All other edit formats retain the existing publication
  default. Successful CAB Save copy appends CAB-RV-09; only an independently published file can reach that notice.
  OQ-5 concerns an additional informational prompt for this separate copy.
- Exact recovery copies a retained snapshot whose identity, length and SHA-256 must survive the existing native
  rereview and sealing. The restoration lease observes the **current target** afresh, and that observation must equal
  the output the change published, as the journal records it (identity, length, SHA-256, metadata and origin
  digests; `WindowsArchiveRestorationLease`), for every format. For CAB that output was unsigned, so a current target
  that is signed, broken or anything but the recovery baseline never matches: both files are kept and the result is
  `NeedsReview` before staging. Restoring the
  exact original signed bytes over the verified unsigned output preserves the original signature bytes. Recovery
  never transfers a signature-loss grant from a previous job.

**The CAB parts of `ConfirmTogether`** (each a `(Title, Text, Kind, Label)` like the existing parts):

| Part | Kind | When | Counted by | Enforced by |
|---|---|---|---|---|
| CAB-RV-02, or CAB-RV-02m for a move | `archive-cab-directories` | `facts.OmittedDirectories > 0` | The planner (§5.5.2 step 3): the directory additions under whose name the plan's output holds no file; `facts.OmittedDirectorySamples` are added to the decision's sample list | `CreatePlan` and `CreateSelectedPlan`: new parameter `ArchiveCabConsents? cab = null`; after the planner returns, `plan.Facts.OmittedDirectories != 0 && cab?.OmittedDirectories != true` releases any owned selection view and throws `Invalid(CAB-RV-G2)` |
| CAB-RV-05 | `archive-cab-times` | `facts.AdjustedTimes > 0` | The planner (§5.5.2 step 5): the added and replaced files whose local time (`ModifiedTimestamp` plus the input's `LocalOffsetMinutes`) is before 1980-01-01 00:00:00 or at or after 2108-01-01 00:00:00 | Same parameter: `plan.Facts.AdjustedTimes != 0 && cab?.AdjustedTimes != true` releases any owned selection view and throws `Invalid(CAB-RV-G3)` |
| CAB-RV-11 | `archive-cab-change` | A line CAB-RV-04, CAB-RV-06, CAB-RV-07 or CAB-RV-10 applies to `facts` | `facts` (step 4) | Nothing to enforce: it informs |

`internal sealed record ArchiveCabConsents(bool OmittedDirectories, bool AdjustedTimes)`. The two dry runs in
`ArchiveTargetReview` pass nothing; they run without inputs, so both counts are zero there. The counts are the
planner's, taken after conflicts are resolved, so a file that the user skips is counted nowhere, and what the
question says is what the plan of step 7 does.

**Directories that vanish (CAB-RV-07).** `CabFacts` computes them, because only the review knows the request's
folder changes:
`internal static (int Count, IReadOnlyList<string> Samples) ArchiveCabTransformPlan.VanishedDirectories(IReadOnlyList<string> sourceFileNames, IReadOnlyList<string> outputFileNames, IReadOnlyList<string> namedFolders, int maxSamples)`.
A directory of a list of file names is every proper prefix of a name that ends before a separator. A directory of
the source vanishes when it is not a directory of the output and is neither equal to nor below one of
`namedFolders`. `CabFacts` passes the member names of the source manifest, the member names of the plan's
`Expected` manifest, and the `Path` of every `ArchiveFolderChange` of the request (a folder the user deleted or
renamed is gone by intent and is not reported). The function sorts copies of the two name lists ordinally and walks
them once, comparing each name with its predecessor, so it never holds the set of all directories; the samples are
the first `maxSamples` vanished directories in ordinal order, with `maxSamples` =
`ArchiveCapturedSelection.MaximumExclusionSamples`.

**Directories without files and source removal (D-W09).** Directory additions stay in the plan's additions, so every
captured directory is used and the existing count rule holds. `ArchiveCabTransformPlan` emits no member for a
directory addition and exposes `OmittedDirectoryIds`. In `CreateSelectedPlan` the value of `hasChanges` for `Cab`
counts file additions and edits only, so a job in which every incoming file was skipped ends with the existing
"Nothing was added" summary. For CAB, `ArchiveWorkflowSelection.CommittedInputs` consists of the selected file
IDs and represented captured directory IDs minus `OmittedDirectoryIds`. On the path without a conflict policy
derive the same explicit set from `plan.Inputs` and the represented `plan.Directories` (including the empty set).
The two sets are disjoint; excluded and conflict-skipped source IDs belong to neither. Keep captured omissions
available for review/identity checks, without treating them as committed inputs. After publication, for a move, `ExecuteCore` calls
`ArchiveNativeMoveSources.Remove(…, committedInputs, keptByDesign: plan.OmittedDirectoryIds)`. `Remove` gains the
optional parameter `IReadOnlySet<int>? keptByDesign = null`:

- Test the deliberate-omission reason before the generic `!committedInputs.Contains(id)` branch. For a clean member
  in the omission set, count one skipped, report Info CAB-RV-12 and propagate intentional retention to its ancestors.
  Keep a second independent ancestor set for exclusions, ordinary skips, failed rechecks/removals and cancellation.
  A node with both reasons retains the existing warning/failure outcome. No retained node gets a delete intent;
- a directory that contains such a member (directly or below) is not removed either and gets no warning, unless it
  is also blocked for an existing reason;
- a selection root that stays only for this reason is counted as completed; an interrupted, excluded or failed root
  cannot become completed merely because it also contains an omitted directory. Count every captured item once in
  its source-removal phase, and count CAB-RV-15's `{count}` as omitted directories, excluding retained ancestors;
- when the only sources kept are of these two kinds, the summary is CAB-RV-15 in place of the existing "… were not
  confirmed removed".

With a null set `Remove` behaves as today.

**After the job.** `ExecuteCore` sets its existing summary, and for a move `ArchiveNativeMoveSources.Remove` then
replaces it with its own. After both, for a cabinet job that has published its result, `ExecuteCore` appends with
`job.SetSummary(job.Summary + " " + text)`: first CAB-RV-13; then CAB-RV-14, when the plan omitted directories and
the job is not a move. A job that ends earlier with "Nothing was added" publishes nothing and keeps that summary
alone. When no decision was asked (the usual case for F8, F2 and
a small F5), the lines appear nowhere before the job runs: the job proceeds without a question, as it does for the
other formats.

#### 5.8.2 Pack dialog (`ArchiveCreationDialog.cs`) and Pack onto an existing cabinet

- `ArchiveCreationFormat.All` gains `new(ArchiveWriteFormat.Cab, "CAB", ".cab")` after RAR5.
- `DefaultProfile`: `ArchiveWriteFormat.Cab => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2)`.
- `ChangeFormat`: for `Cab` the dialog shows the rows of `UI_TEXT.md` §3: "CAB method:", "LZX window:" (visible only
  for LZX), and the compression row with the levels of D-W03 for the chosen method (hidden for Stored). Protection
  rows are hidden (existing rule for formats outside RAR5 and 7z).
- `Validate`: builds `ForCab(method, window, level)`.
- **Early limits.** `PackEstimate.Measure` returns
  `PackEstimateResult(long Files, long Bytes, long LargestFile, string LargestFileName, bool Partial, string Text)`
  instead of the text alone (`LargestFileName` is the largest file's path below the selection's folder, empty when
  no file was counted);
  `ShowPackEstimateAsync` shows `Text` as today and passes the result to the dialog (`SetEstimate`). For `Cab` the
  dialog's `Validate` then shows CAB-OP-01 when `Files` is above 65,535, CAB-OP-03 when `LargestFile` is above
  0x7FFF8000, and CAB-OP-04 when the bound of §7.2 for `Bytes` and the chosen method is above C-CAB-MAX. A partial
  count ("At least …") can only show a limit that is already broken. This check is a convenience: it saves reading
  inputs that the planner would refuse afterwards, and the planner remains the authority.
- **Pack onto an existing cabinet.** The dialog learns that the target exists only after Pack was pressed. In the
  branch of `MainViewModel.PackAsync` for an existing target, when the chosen format is `Cab`: the profile given to
  `CanReviewArchive`, to `ReviewArchiveTargetAsync` and to the submitted job is
  `ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3)` in place of the dialog's; the question is
  CAB-P-07 (with CAB-RV-08 appended for a signed cabinet); and a refusal is shown as
  `"Cannot update this archive: " + (ArchiveWriteMessages.Attached(error) ?? Formatters.SafeName(error.Message))`
  without the existing password sentence. The new CAB folder then follows §4.6 rule 4. No method is converted (DF-2).
  When the dialog is shown again after such a refusal, it shows CAB-P-06 with the method, window and compression
  rows disabled.
- Layout, keyboard order, accessible names and the 640 × 480 check: `UI_TEXT.md` §3.

#### 5.8.3 Messages

- `ArchiveWriteMessages.Name`: `Cab => "cabinet"` (CAB-D-23).
- `public static string? ArchiveWriteMessages.Attached(Exception error) => error.Data[UserMessageKey] as string;`.
- **A refused assessment of the source.** `FileCat.Core` cannot reference `FileCat.Archives`, so the wording runs in
  Core, over the read view the assessment itself used:
  `internal static void ArchiveWriteMessages.ExplainCabRefusal(ArchiveWriteException error, ArchiveWriteProfile profile, Func<Stream> openReadView, CancellationToken ct)`.
  When the profile's format is `Cab`, the reason is `UnsupportedFeature` or `InvalidArchive` and no text is attached,
  it calls `CabRules.ExplainRefusal(openReadView, error.Reason, ct)`, sets
  `error.Data[ArchiveWriteMessages.UserMessageKey]` to the explanation's `Text` and writes the log line of §4.5;
  otherwise it does nothing. An `IOException` or `UnauthorizedAccessException` while it reads is swallowed, and the
  error then keeps the existing generic text; cancellation passes. Three Core call sites of `assessor.AssessAsync`
  assess a source, and each calls it in a `catch (ArchiveWriteException error)` that rethrows, with the same
  factory it passed to `AssessAsync`: `ArchiveNativeJobBackend.ExecuteCore`; `ArchiveTargetReview.ReviewAsync`,
  around its first assessment (its retry is for RAR5 and 7z only); and
  `ArchiveJournaledSnapshotPreparation.PrepareAsync`, for the retained snapshot. The fourth call of `AssessAsync`,
  in `ArchiveVerificationClient`, checks a stage and is not a source assessment.
  `ArchiveNativeJobBackend.Execute` already keeps an attached text.
- **Planner refusals and verification failures** attach their text where they are thrown (§4.5, §5.6).
- **The App** shows an attached text where it words a refusal itself: in
  `MainViewModel.PrepareNativeArchiveCommandAsync`,
  `"Cannot update this archive: " + (ArchiveWriteMessages.Attached(error) ?? ArchiveWriteMessages.ForUser(error, profile.Format, null))`;
  in `PackAsync` as §5.8.2 says.
- Every other failure of a cabinet job (a transform failure, a budget limit of the worker, an I/O failure) keeps the
  existing `ForUser` text.

#### 5.8.4 Other integration points

- `ReaderKind`, `WriteProfiles`, `HasValidShape`, `CommitNativeArchiveSessionAsync`, `QualificationBackends`,
  `CommonScope`, `ArchiveNativeJobBackend`'s allowlist, `ArchiveJournaledSnapshotPreparation`'s allowlist: §2.4.
- **A folder that vanished.** WP-W8 adds `IArchiveFolderRecovery.TryNearestExistingFolder(Location location, CancellationToken ct)` returning `Location?` in Core. Both `ArchiveProvider` and `ZipProvider` obtain their current index once, require a complete listing and use its ordinal `Children` keys to find the closest surviving slash-delimited ancestor, including the root. A missing container, incomplete/newly inaccessible index, or original folder still present gives null and leaves the ordinary refresh warning. The tab handles both archive schemes on the device I/O thread using the cancellation and navigation-generation checks of `LeaveVanishedFolder`. It navigates only if it still owns the same location and puts CAB-N-09 on that navigation. The message describes the observed absence. A rename and removal of the last file look alike to the reader.
- **Progress.** CAB adds no progress text of its own. The phases, the current-item line and cancellation of a cabinet
  job are those of the other native formats; the Test job reports the bytes decoded through `IProgress<long>` and
  names the cabinet it is reading.

### 5.9 Shared contract changes

The new hello generations and transform-input encoding affect every writer endpoint. Matched binaries must
agree on the new generation; a mixed pair refuses at the hello. WP-X1 compares the existing formats' persisted
records, output bytes, semantic manifests and receipts and qualifies the new wire on the three platforms.

#### 5.9.1 Attributes of captured inputs (OD-6)

- `ArchiveTransformInput(int id, long length, string sha256, ArchiveTimestamp modified, int mode = 0x1a4, int? localOffsetMinutes = null, int? dosAttributes = null)`;
  property `int? DosAttributes`; allowed values null or 0 to 0x27 with no bit outside 0x27.
- `ArchiveFileObservation` (the capture's record of a file) gains `internal int? DosAttributes { get; init; }` beside
  `HasSparseMainStream`; `Matches` is unchanged (the metadata digest already binds the attributes).
  `ArchiveFileObservation.Input(id)` passes it on.
- On Windows, the capture (`WindowsArchiveFile.Retained.cs`) reads `FileBasicInfo.FileAttributes` from the handle it
  already holds and stores `attributes & 0x27` (read-only 0x01, hidden 0x02, system 0x04, archive 0x20; the same bit
  values as the CAB attribute bits). The Unix capture stores `0x20 | ((mode & 0x80) == 0 ? 0x01 : 0)`.
- An F4 commit projects `DosAttributes = null` for both supported edit stores. `EditSessionStore.CommitArchivePlan`
  sets a parent-only CAB edit descriptor (the source `ArchiveMemberKey`, copy length and SHA-256) from the
  reviewed `EditCommitCopy`. Use a `[JsonIgnore]` internal property on `ArchivePlan`, like its existing `EditInput`.
  This includes `copy.Native == null`, the path-backed capture of a version-2 session. `ArchiveJobPlanning` requires
  exactly that one replacement, a retained target baseline and no move or add policy. Carry that descriptor through
  `CaptureInputs`/`ArchiveSelectionForest` to `ArchiveCapturedInputs.Capture` for the sole input. Require the captured
  length/digest to match. Before deriving `Input(id)` and retaining the binding, project only its `DosAttributes` to
  null on the immutable observation. Keep its `MetadataDigest` and all native rereviews intact. Both the parent plan
  and wire aliases then see the same value, as does `ArchiveRetainedTarPipeline`'s descriptor comparison. No pathname
  convention identifies an F4 input. An ordinary captured replacement retains its four observed bits, including
  the explicit value zero. A native-storage `IArchiveOwnedEditInput` still enforces its existing scoped request.
- `ArchiveTransformWire`: where a request's inputs are copied under aliases, the copy carries `DosAttributes`; the
  `TransformInput` record's schema number becomes 4 and the record ends with one more field, `i32 DosAttributes`,
  −1 for null; the reader of a request reads it. The transform hello's record-schema generation becomes 5:
  `[1, 0, 5, 0, 2, 0, 0, 0]` and `[2, 0, 5, 0, 2, 0, 0, 0]`. `ReadRequest` refuses schema 3.
- The nine non-CAB container and standalone engines and the ZIP engine ignore the field; `TESTS.md`
  ArchiveInputAttributesRegressionTests asserts that each of the ten formats produces byte-identical output, manifest
  and receipt for inputs that differ only in `DosAttributes`, and that a request prepared from a capture carries the
  captured value to the worker.

#### 5.9.2 Witness record (assessment and verification wire)

For CAB the parent validates the catalog envelope before allocating its member array. `CatalogRevision` and
`SourceSha256` must equal the held grant's SHA-256. `Members` is at most 65,535. Features have the exact schema,
length and reserved-bit rules of §5.6, and their per-folder file counts sum to `Members`. Every wire member is a
file with a valid §5.6 metadata record, raw name matching the decoded bytes, valid occurrence, and a length within
the folder limit. The checked sum of each consecutive folder's member lengths equals that folder's declared size.
Its block count equals `ceil(size/32768)` under strict admission. A zero-block run has zero bytes and counters. For
each other folder the run length covers at least `cCFData × (8 + cbCFData)` and cannot exceed the corresponding
method's accepted physical record bound times `cCFData`. Check `0 ≤ IncorrectZeroChecksums ≤ BlocksWithoutChecksum
≤ cCFData`, all checked run sums against the actual source length, and charge frozen witness storage to the shared
metadata/heap budget. Disagreement in any worker-supplied field is `ProtocolViolation`, including responses with
internally consistent manifest digests. The retained physical comparisons of §5.6 bind these facts to the bytes.

- `ArchiveControlRecord.FolderWitnesses = 9`. Payload: `u16 schema (1)` ‖ `i32 count` ‖ `count` × (32 bytes of
  SHA-256 ‖ `i64` run bytes ‖ `u16` blocks without a checksum ‖ `u16` incorrect zero checksums); count 0 to 1,024; 44 bytes per CAB folder, at most
  45,062 bytes, within the control frame limit of 1 MiB (`ArchiveWritePolicy.MaxControlFrameBytes`).
- Sent by `ArchiveAssessmentWorker` only for `ArchiveWriteFormat.Cab`, exactly once, after the last `Member` record
  and before the `Completed` frame (the order on the wire is `Catalog`, the `Member` records, `FolderWitnesses`,
  `Completed`). `ArchiveAssessmentWire` gains `FolderWitnesses(IReadOnlyList<ArchiveCabFolderWitness>)` and
  `ReadFolderWitnesses(ReadOnlySpan<byte>, int expectedCount)`; the parent reads the record after its member loop
  when `catalog.Profile.Format == Cab`, with the same `Refused` handling as for a member record, and stores the
  result in `ArchiveAssessment.FolderWitnesses`. For every other format the parent reads no such record, so one that
  arrives is met by the existing check that the next frame is `Completed`. The parent faults (`ProtocolViolation`)
  when the record is missing for a CAB profile, when its schema is not 1, when a count or a run length is negative,
  when a run length or the sum of the run lengths is above the assessed source length, or when its count differs
  from the features' CAB folder count. Against the corresponding validated feature require
  `IncorrectZeroChecksums ≤ BlocksWithoutChecksum ≤ cCFData`, also when `cCFData` is zero.
- The assessment hello's record-schema number becomes 2: `[1, 0, 2, 0, 0, 0, 0, 0]`, verification
  `[1, 0, 2, 0, 3, 0, 0, 0]`, and for protocol 2 `[2, 0, 2, 0, 1, 0, 0, 0]` and `[2, 0, 2, 0, 3, 0, 0, 0]`.
- The witnesses are not part of the manifest, its digests, the sidecars or the journal.

#### 5.9.3 Smaller shared additions

| Change | Where | Effect on other formats |
|---|---|---|
| `IListingNotes`; `ArchiveIndex.Notes`; `IEnumerationSink.ReportNote`; the panel's notes and banner rule; bounded notes in the spoken status of completed root listings; Unpack's notice for an archive without members | §5.2.4 | None: no other reader has notes |
| `MemberInfo.Details`; `ArchiveMemberTag.MemberDetails`; the selectable Details column | §5.2.4 | The column is available for every panel and shows what `IDisplayDetails` already gives (a link target for other archives) |
| `IWriteRefusalSource`; `CachedWriteRefusal`; the `GetCapabilities`, `ExplainUnavailable` and `ReadOnlyReason` arms | §5.2.5 | None: no other reader implements the interface |
| `IVolumeRediscovery`; `KeepVolumes` third parameter | §5.2.6 | RAR passes a delegate that calls the same function as before |
| `IArchiveLength` | §5.2.6 | None: no other reader implements it |
| `ArchiveFormats.OpenSharedNoFollow(heldParent, leaf, …)`; descriptor-relative sibling access | §5.2.6 | The existing overload keeps following links |
| `ArchiveFormats.Open(…, CancellationToken ct = default, bool allowCabSiblings = false)` | §2.4, A06 | The other arms ignore the token |
| `ArchiveReadOperation`, `IArchiveOperationContent`, CAB lazy `Extract` and interruptible `ProgressiveContent.Dispose` | §5.2.3 | Legacy providers use their existing open and EFS paths |
| `FileCat.Archives.csproj`: `InternalsVisibleTo` for the fuzz harness | §7.4, row N11 | None: the existing targets keep their reflection |
| `ArchiveFormats.KindOf` | §5.2.7 | A session string that is not exactly a kind's name now falls back to the file name at every site (three sites accepted more before) |
| `IArchiveTester`, `ProviderArchiveTestExecutor` | §5.2.8 | ZIP keeps `ZipTestExecutor` |
| `Inspectors.TrustVerifier`; `AuthenticodeSignature`; `PeInspector.Printable` becomes internal; Info by itself for cabinets | §5.2.9, §5.4 | PE output unchanged |
| `MemberLimits.ExpansionRatioText` | `UI_TEXT.md` §8.2 | The existing literal becomes a constant with the same words |
| `ArchiveTransformInvocation.ExtraCpu` (set by `ArchiveTransformWire.Prepare` from the plan; zero for the other planners); `ArchiveTransformClient.RebuildAsync` adds it to `CpuAllowance` before the 7,200-second cap | §7.2 | Zero for the other planners |
| `ArchiveVerificationClient.VerifyAsync(…, requiredWitnesses = null, encodedFolders = null, cabProof = null)`; `ArchiveAssessment.FolderWitnesses` | §5.6 | Null for the other formats |
| `ArchiveWorkflowReview`: `CabFacts`, the `ArchiveCabConsents` parameter of `CreatePlan` and `CreateSelectedPlan`, the CAB-OP-09 refusal and the `hasChanges` rule; `ArchiveJournaledContainerPreparation.PrepareAsync(…, signatureGrant = null)`; `ArchiveWriteMessages.ExplainCabRefusal` at the three source assessments; CAB Save copy's `replaceExisting` parameter | §5.8.1, §5.8.3 | The other formats retain their existing defaults |
| `ArchiveNativeMoveSources.Remove(…, keptByDesign = null)` | §5.8.1 | Null for the other formats |
| `ArchiveWriteMessages.Attached`; the attached text shown by `PrepareNativeArchiveCommandAsync` and `PackAsync` | §5.8.3 | A text attached by an existing refusal (a hard-linked file) is now shown there too, instead of the generic sentence |
| `PackEstimate.Measure` returns its numbers | §5.8.2 | The text shown is unchanged |
| `ArchiveProvider.NearestExistingFolder`; the tab leaves a vanished archive folder | §5.8.4 | An improvement for every archive format |
| `ShellHostProtocol.TrustArgument`, `TrustRequest`; `Program.Main`'s new first test | §5.4 | The `--serve` mode is unchanged |
| Explicit arms and throwing defaults | §2.4 | A defined value never reached those defaults before; the tests of WP-0A prove no behavior changed |

### 5.10 Persisted and wire formats

| Item | Where it is stored or sent | New value | A build without CAB |
|---|---|---|---|
| `ArchiveKind` name | `Location.Session` (`"v"` in location JSON: tabs, history, job journals) | `Cab`, `EmbeddedCabinets` | Parses the session as unknown, falls back to the file name: a `.cab` is not an archive there, so the tab or history entry shows "This file is not in an archive format FileCat reads." Nothing is modified |
| `ArchiveWriteFormat` number | Profile slot 0: assessment and transform requests, manifest sidecars, origin evidence (offset 28), creation metadata, journal `"profile"` | 10 | `ArchiveWriteProfileEncoding.Decode` throws `InvalidRequest` at its default arm. A journal with it reads as "Archive transaction facts are unsupported, incomplete or inconsistent; retain all related artifacts for review."; sidecars are kept and not interpreted |
| `ArchiveWriteFormat` name; the profile object | `session.json` (`ArchiveFormat`; `ArchiveProfile`, serialized by reflection with enum names), release manifest, recovery report | `"Cab"`; in the profile `"Format":"Cab"` and `"Cab":{"Method":"Stored" \| "Mszip" \| "Lzx" \| "Preserve"}`. The property names `Cab` and `Method` and the four member names are persisted and must not be renamed | The session loads as unsupported: "This edit-session version or archive profile is not supported. Its working files are kept." |
| Profile version and length | As above | 2 and 52 bytes (unchanged) | — |
| Profile JSON fields of the journal | Journal | The existing 13 names | — |
| `ArchiveCabMethod` | Profile slot 4 (`codec`) | 0, 1, 3, 255 | Not reached |
| Member metadata schema | Manifest sidecars; edit-session digests | `ArchiveCabMetadata` schema 1 | Not reached |
| Features schema | Manifest sidecars | `ArchiveCabFeatures` schema 1 | Not reached |
| `ArchiveWriteManifest.Schema` | — | 1 (unchanged) | — |
| `ArchiveTransactionFacts.SchemaVersion` | Journals | 5 (unchanged) | — |
| Edit-session record versions | `session.json` | `EditSessionRecord.CurrentVersion` 2 and `NativeStorageVersion` 3 (both unchanged) | — |
| `TransformInput` record schema | Worker wire only | 4 | Not persisted; parent and worker are the same executable |
| Transform hello generation | Worker wire only | 5 | Same |
| Assessment hello record schema; record kind 9 | Worker wire only | 2; `FolderWitnesses` | Same |
| Trust helper argument and request kind | The helper's command line and standard input | `--verify-trust`; 6 | Same |
| Route evidence IDs | `ArchiveWriteRoutes.Qualified`, release manifest | D-X03 | The release manifest of each build lists its own routes |
| `JobKind` | Journals | No new value (`ArchiveTest` is reused) | — |
| Column key | Settings (column profiles) | `details` | `ColumnProfileSet.Create` returns null for a key it does not know, so the column is left out; nothing else changes |
| `ArchiveMemberTag.MemberDetails` | Not persisted: an item reference copies the ordinal, the flags and the revision from the tag (`ArchiveProvider.GetItemRef`), never the tag; the attribute keeps the property out of any JSON form of the tag while it is null | — | — |

Downgrade note for the release text (`UI_TEXT.md` §7, CAB-REL-02): an older FileCat does not open cabinets, shows
restored cabinet tabs as unreadable, keeps interrupted CAB jobs' files for review and keeps CAB edit sessions'
working files; it changes none of them.

## 6. Constants

Every constant is declared once, in the member named, with the ID in a comment. "Used in" names where the text relies
on it. Every constant that has a "Declared in" member is asserted, by ID, in
`CabConstantsTests.Constants_have_the_planned_values` (`TESTS.md` §2, created by WP-R1; each later package adds
its constants); the column "Behavior test" names the test
that exercises the limit itself. A row marked "documented bound" is a number that follows from the others; the column
then names what measures it.

### 6.1 Format and structure limits

| ID | Value | Declared in | Source | Used in | Behavior test |
|---|---|---|---|---|---|
| C-CAB-HEADER | 36 bytes | `CabFormat.HeaderBytes` | S-SDK | `FORMAT.md` A.2; minimum output | `CabHeaderTests` |
| C-CAB-MAX | 0x7FFFFFFF bytes, the largest cabinet written | `CabFormat.MaxCabinetBytes` | `fci.h` | CAB-OP-04; §5.7.2 | `ArchiveCabTransformPlanTests` |
| C-CAB-FOLDER-MAX | 0x7FFF8000 bytes of uncompressed data in one CAB folder | `CabFormat.MaxFolderBytes` | `fci.h`; EX5-13 | CAB-OP-03, CAB-OP-11; D-W05 | `ArchiveCabTransformPlanTests` |
| C-CAB-FILES | 65,535 files | `CabFormat.MaxFiles` | S-SDK; EX5-11 | CAB-OP-01 | `ArchiveCabTransformPlanTests` |
| C-CAB-FOLDERS-WRITE | 1,024 CAB folders in a cabinet FileCat changes or writes | `CabFormat.MaxWritableFolders` | D-W05 | CAB-RO-07, CAB-OP-05; §5.6; §5.9.2 | `StrictCabCatalogTests` |
| C-CAB-NAME | 255 bytes | `CabFormat.MaxNameBytes` | S-SDK; EX2-8, EX5-10 | CAB-OP-02; `FORMAT.md` A.6 | `CabNamesTests` |
| C-CAB-FRAME | 32,768 bytes | `CabFormat.FrameBytes` | S-SDK; EX2-5 | `CODECS.md` §1 | `CabFolderDecoderTests` |
| C-CAB-BLOCK-STORED | 32,768 | `CabFormat.MaxStoredBlock` | EX5-2 | `FORMAT.md` A.7; §5.5.2 | `StrictCabCatalogTests` |
| C-CAB-BLOCK-MSZIP | 32,780, FDI's limit | `CabFormat.MaxMszipBlock` | S-MCI; EX5-1 | `FORMAT.md` A.7 (strict) | `StrictCabCatalogTests` |
| C-CAB-BLOCK-MSZIP-W | 32,775, the largest FileCat writes | `CabMszipEncoder.MaxBlock` | `CODECS.md` §2.3 | §5.5.2 | `CabMszipCodecTests` |
| C-CAB-BLOCK-LZX | 38,912, FDI's limit | `CabFormat.MaxLzxBlock` | S-SDK; EX5-3 | `FORMAT.md` A.7 (strict) | `StrictCabCatalogTests` |
| C-CAB-BLOCK-QTM | 43,008, FDI's limit | `CabFormat.MaxQuantumBlock` | EX10-8 | `FORMAT.md` A.7 (strict) | `StrictCabCatalogTests` |
| C-CAB-BLOCK-READ | 65,535, the largest payload the reader accepts, joined blocks included | `CabFormat.MaxReadBlock` | D-R08 | §5.2.2; `FORMAT.md` A.8 | `CabFolderDecoderTests`, `CabSetTests` |
| C-CAB-CSUM | The checksum of `FORMAT.md` A.7 | `CabChecksum.Compute` | EX3 | Reader, strict catalog, writer | `CabChecksumTests` |
| C-CAB-RESERVE-MAX | 60,000 header, 255 CAB folder, 255 data block | `CabFormat.MaxHeaderReserve`, `MaxFolderReserve`, `MaxDataReserve` | S-SDK; EX2-12 | `FORMAT.md` A.3 | `CabHeaderTests` |
| C-CAB-RESERVE-SHOWN | 64 bytes | `CabInspector.ReserveBytesShown` | D-R14 | §5.2.9 | `CabInspectorTests` |
| C-CAB-DETAILS-FOLDERS | 64 CAB folders listed one by one in the Info view | `CabInspector.FoldersShown` | D-R14 | §5.2.9 | `CabInspectorTests` |
| C-CAB-READ-BUFFER | 65,524 bytes: the most one proxied read of a worker returns (`ArchiveIoAuthority.MaximumReadBytes`) | `CabFormat.ReadBufferBytes` | The worker's read frame | §5.2.1, §5.7.1 | `StrictCabCatalogTests` (read count) |
| C-CAB-CANCEL-ENTRIES | A token check every 1,024 table entries | `CabHeader.CancelEveryEntries` | FileCat's choice | §5.2.1 | `CabHeaderTests` |
| C-CAB-CANCEL-RECORDS | A token check every 4,096 block headers | `CabRules.CancelEveryRecords` | FileCat's choice | §5.2.1 | `CabRulesTests` |
| C-CAB-FOLDER-CACHE | 16 MiB of decoded data kept per reader | `CabReader.MaxCachedFolderBytes` | D-R05 | §5.2.3; §7.1 | `CabReaderTests` |
| C-CAB-REPLAY-SLACK | 64 MiB beyond first-traversal bytes in each replay account | `ArchiveReadOperation.CabReplaySlackBytes` | D-R05 | §5.2.3; §7.1 | `CabConsumerTests` |
| C-CAB-SET-MAX | 1,024 cabinets in a set | `CabSetResolver.MaxCabinets` | D-R09 | `FORMAT.md` A.8; §7.1 | `CabSetTests` |
| C-CAB-SET-FOLDERS | 1,048,576 CAB folder entries across a set or folder keys in a read operation | `ArchiveReadOperation.MaxCabFolderKeys` (WP-R3); `CabSetResolver.MaxFolderEntries` uses the same value in WP-R4 | D-R05, D-R09 | §5.2.3; §7.1; `FORMAT.md` A.8 | `CabSetTests`, `CabConsumerTests` |
| C-CAB-SET-TABLES | 128 MiB of table bytes across a set | `CabSetResolver.MaxTableBytes` | D-R09 | §7.1; `FORMAT.md` A.8 | `CabSetTests` |
| C-CAB-TEST-LINES | 200 member and folder details combined per directly tested source | `CabTester.MaxLines` | D-R13 | §5.2.8 | `CabTestCommandTests` |
| C-SIG-MAX | 4 MiB signature area | `CabSignatureLocator.MaxBytes` | The PE inspector's limit | `FORMAT.md` A.9 | `CabSignatureLocatorTests` |
| C-SIG-DIGEST-MAX | 128 MiB: the largest cabinet whose digest FileCat computes | `CabAuthenticodeDigest.MaxBytes` | The PE inspector's limit | `FORMAT.md` A.9 | `CabInspectorTests` |
| C-SIG-TIMEOUT | 10 seconds plus 1 second per 50 MiB of the file, at most 120 seconds | `CabinetTrustVerifier.BaseTimeout`, `BytesPerExtraSecond`, `MaxTimeout` | EX7-6, EX13 (3 to 325 ms observed for small cabinets) | D-S02 | `CabinetTrustVerifierTests` |
| C-PE-HEADER | 1 MiB | `PeCabinetLocator.MaxHeaderOffset` | D-E05 | `FORMAT.md` B.1 | `PeCabinetLocatorTests` |
| C-PE-SECTIONS | 96 | `PeCabinetLocator.MaxSections` | `PeInspector.MaxSections` | `FORMAT.md` B.1 | `PeCabinetLocatorTests` |
| C-PE-RES-ENTRIES | 25,000 | `PeCabinetLocator.MaxResourceEntries` | `PeInspector.MaxResourceEntries` | `FORMAT.md` B.1 | `PeCabinetLocatorTests` |
| C-PE-OVERLAY-SCAN | 16 MiB of overlay scanned for cabinet signatures | `PeCabinetLocator.MaxOverlayScan` | D-E05 | `EMBEDDED_AND_SIGNATURES.md` §2.2 | `PeCabinetLocatorTests` |
| C-HOST-CABS | 64 cabinets listed per host file | `HostBudget.MaxCabinets` | D-E05 | `EMBEDDED_AND_SIGNATURES.md` §2 | `PeCabinetLocatorTests`, `EmbeddedCabinetHostReaderTests` |
| C-HOST-READ | Bytes read while searching one host file: at most min(256 MiB, max(64 MiB, 2 × its length)), saturating before multiplication | `HostBudget.MaxReadBytes` | D-E05 | `EMBEDDED_AND_SIGNATURES.md` §2.5 | `HostBudgetTests` |
| C-HOST-CANDIDATES | 4,096 candidates validated per host file | `HostBudget.MaxCandidates` | D-E05 | `EMBEDDED_AND_SIGNATURES.md` §2.5 | `HostBudgetTests` |
| C-HOST-CHAIN-STEPS | 16,777,216 chain steps per host file | `HostBudget.MaxChainSteps` | D-E06 | `EMBEDDED_AND_SIGNATURES.md` §2.5 | `HostBudgetTests` |
| C-HOST-SCAN-BUFFER | 64 KiB | `PeCabinetLocator.ScanBufferBytes` | FileCat's choice | `EMBEDDED_AND_SIGNATURES.md` §2.2 | `PeCabinetLocatorTests` |
| C-HOST-NAME-PART | 64 characters of a resource type or name in a member name | `HostBudget.NamePartChars` | FileCat's choice | `EMBEDDED_AND_SIGNATURES.md` §2.2 | `PeCabinetLocatorTests` |
| C-CFB-ENTRIES | 16,384 directory entries | `CompoundFileReader.MaxEntries` | D-E06 | `FORMAT.md` B.2 | `CompoundFileReaderTests` |
| C-CFB-FAT-SECTORS | 65,536 FAT sectors | `CompoundFileReader.MaxFatSectors` | D-E06 | `FORMAT.md` B.2 | `CompoundFileReaderTests` |
| C-CFB-FAT-CACHE | 64 FAT sectors kept in memory | `CompoundFileReader.FatCacheSectors` | D-E06 | `FORMAT.md` B.2 | `CompoundFileReaderTests` |
| C-CFB-CHAIN | 4,194,304 sectors per chain and 4,194,304 retained 32-bit chain indices across one host | `CompoundFileReader.MaxChainSectors` | D-E06 | `EMBEDDED_AND_SIGNATURES.md` §2.3 | `CompoundFileReaderTests` |
| C-MSI-POOL | 16 MiB string pool | `MsiCabinetIndex.MaxPoolBytes` | D-E06 | `FORMAT.md` B.3 | `MsiCabinetIndexTests` |
| C-MSI-TABLES | 1 MiB for each of `_Tables` and `_Columns` | `MsiCabinetIndex.MaxTableStreamBytes` | D-E06 | `FORMAT.md` B.3 | `MsiCabinetIndexTests` |
| C-MSI-ROWS | 65,536 `Media` rows | `MsiCabinetIndex.MaxRows` | D-E06 | `FORMAT.md` B.3 | `MsiCabinetIndexTests` |
| C-MSI-EXTERNAL | 64 names of cabinets beside a package that are tried, whether or not they open | `EmbeddedCabinetHostReader.MaxExternalNames` | D-E06 | §5.3; `EMBEDDED_AND_SIGNATURES.md` §2.3 | `EmbeddedCabinetHostReaderTests` |
| C-UI-NAME | 80 characters: a name in a text is shortened to this | `CabTexts.MaxNameChars` | `UI_TEXT.md` §1 | Every text with a name | `CabTextTests` |

### 6.2 Codec constants

| ID | Value | Declared in | Source | Used in | Behavior test |
|---|---|---|---|---|---|
| C-MSZIP-SCRATCH | 98,306 bytes | `CabMszipDecoder.ScratchBytes` | `CODECS.md` §2.2 | Decoder buffer | `CabMszipCodecTests` |
| C-MSZIP-LEVELS | 1 `Fastest`, 2 `Optimal`, 3 `SmallestSize` | `CabMszipEncoder.Level(int)` | D-C02 | D-W03 | `CabMszipCodecTests` |
| C-LZX-UNIT-FRAMES | 4 | `CabLzxEncoder.UnitFrames` | `CODECS.md` §5.2 | Encoder | `CabLzxEncoderTests.Parameters_have_the_recorded_values` |
| C-LZX-BLOCK-UNITS | 16 | `CabLzxEncoder.BlockUnits` | `CODECS.md` §5.6 | Encoder | same |
| C-LZX-CACHE | 32 | `CabLzxEncoder.CacheEntries` | `CODECS.md` §5.4 | Encoder | same |
| C-LZX-HASH-BITS | 18 | `CabLzxEncoder.HashBits` | `CODECS.md` §5.4 | Encoder | same |
| C-LZX-DEPTH | 48 (Normal), 1,024 (Best) | `CabLzxEncoder.Depth(CabLzxLevel)` | `CODECS.md` §5.10 | Encoder | same |
| C-LZX-PASSES | 2 (Normal), 4 (Best) | `CabLzxEncoder.Passes(CabLzxLevel)` | `CODECS.md` §5.10 | Encoder | same |
| C-LZX-EXTENDED | Steps C and E: off (Normal), on (Best) | `CabLzxEncoder.Extended(CabLzxLevel)` | `CODECS.md` §5.10 | Encoder | same |
| C-LZX-PRICE-DEFAULTS | 8 bits for a literal, 10 for a match element, 7 for a length element | `CabLzxEncoder.DefaultLiteralBits`, `DefaultMatchBits`, `DefaultLengthBits` | `CODECS.md` §5.5 | Encoder | same |
| C-LZX-CANCEL-CALLS | A token check every 4,096 bounded inner work items | `CabLzxEncoder.CancelEveryCalls` | `CODECS.md` §5.11 | Encoder | `CabLzxEncoderTests` (cancellation) |
| C-LZX-E8-SIZE | 12,000,000 | `CabLzxEncoder.E8Size` | EX2-11 | Encoder | `CabLzxEncoderTests` |
| C-LZX-FRAME-MAX | 36,864 bytes, the largest LZX payload FileCat writes | `CabLzxEncoder.MaxFramePayload` | `CODECS.md` §5.6; EX5-3 | §5.5.2; `FORMAT.md` A.7 | `CabLzxEncoderTests` (frame guard, `CODECS.md` §5.9) |
| C-CAB-BOUND-LZX | `blocks × (8 + 36,864)` | `ArchiveCabTransformPlan.OutputBound` | `CODECS.md` §5.9 | §5.5.2 | `ArchiveCabTransformPlanTests` |
| C-LZX-HEADERS-PER-FRAME | 64 | `CabLzxDecoder.MaxHeadersPerFrame` | `CODECS.md` §4.5 | Decoder | `CabLzxDecoderTests` |
| C-LZX-DEC-MEM | 2.4 MiB at window 21 | Documented bound | `CODECS.md` §4.1 | §5.2.3; §7.1 | `CabLzxDecoderTests` sums the arrays |
| C-LZX-ENC-MEM | 80 MiB | `CabLzxEncoder.MaxMemoryBytes` | `CODECS.md` §5.11 | §7.2; G-LZX-4 | `CabLzxEncoderTests.Memory_is_within_the_constant` |
| C-LZX-SPEED-BEST | 0.5 MiB/s | Gate G-LZX-4 | `CODECS.md` §7.3 | §7.2 | `CabLzxBenchmark` |
| C-LZX-SPEED-NORMAL | 2.0 MiB/s | Gate G-LZX-5 | `CODECS.md` §7.3 | §7.2 | `CabLzxBenchmark` |
| C-LZX-NORMAL-SIZE | 1.05: the Normal level's payload against `makecab`'s | Gate G-LZX-5 | `CODECS.md` §7.3 | OQ-3 | `CabLzxBenchmark` |
| C-CODEC-BLOCK-WORK | The work of one decoder call: MSZIP one inflater pass over at most 98,306 input bytes; LZX at most 64 header builds of at most 229,504 table writes plus 32,768 tokens | Documented bound | `CODECS.md` §2.2, §4.5 | §7.1 | The decoder fuzz targets' time limit |

WP-L5 may change the six encoder parameters (C-LZX-UNIT-FRAMES, C-LZX-BLOCK-UNITS, C-LZX-CACHE, C-LZX-DEPTH,
C-LZX-PASSES, C-LZX-EXTENDED) only as part of one scheduled tuple in `CODECS.md` §5.10; it then updates this table in
the same commit.

### 6.3 Budgets

| ID | Value | Declared in | Source | Used in | Behavior test |
|---|---|---|---|---|---|
| C-CAB-PASSES-ASSESS | 4 passes over the source | `ArchiveCabBudget.AssessmentSourcePasses` (a static class WP-W1 adds to `ArchiveWriteOptions.cs`), used by the `Cab` arm of `ArchiveAssessmentClient` | §5.7.1 (at most three are used) | §7.2 | `StrictCabCatalogTests` (pass count) |
| C-CAB-PASSES-SOURCE | 5 passes over the source | `ArchiveCabBudget.TransformSourcePasses`, used by the `Cab` arm of `ArchiveTransformClient` | §5.7.3 (at most four are used) | §7.2 | `CabRewriteEngineTests` (pass count) |
| C-CAB-PASSES-INPUT | 1 pass per file-reference alias | `ArchiveCabBudget.InputPasses`, used by the `Cab` arm of `ArchiveTransformClient` | §5.7.3 | §7.2 | `CabRewriteEngineTests` |
| C-CAB-MIN-OUTPUT | 36 bytes | `ArchiveTransformWire.MinimumOutputLength` | EX6-2 | §7.2 | `ArchiveCabProfileTests` |
| C-CAB-STAGE-MIN | 1,024 bytes, the smallest stage bound the space review accepts | `ArchiveCabTransformPlan.OutputBound` | The existing stage bound floor | §5.5.2 | `ArchiveCabTransformPlanTests` |
| C-LZX-CPU-BEST | 4 seconds of processor time per MiB encoded at level 3 | `ArchiveCabTransformPlan.ExtraCpu` | Half the speed of G-LZX-4 (a) | §7.2 | `ArchiveCabTransformPlanTests`; WP-W10-M1 |
| C-LZX-CPU-NORMAL | 1 second per MiB encoded at level 2 | same | Half the speed of G-LZX-5 (b) | §7.2 | same |
| C-CAB-CPU-NOTICE | 60 seconds of `ExtraCpu`: from here the review shows CAB-RV-06 | `ArchiveCabReviewFacts.CpuNoticeSeconds` | FileCat's choice | §5.8.1 | `CabNativeJobTests` |
| C-FUZZ-FAMILY | 24 CPU-hours of fuzzing per family | The campaign's seal | The archive-writing plan's §13.6 | §7.4 | The seal |
| C-FUZZ-TARGET | At least 2 CPU-hours in each target of a family | The campaign's seal | The archive-writing plan's §13.6 | §7.4 | The seal |
| C-FUZZ-REACH | 1,000 inputs for each reach condition | The campaign's seal | Review finding | §7.4 | The seal |
| Existing | Worker idle limit 30 s from the worker's valid hello (from launch to it, a start-up limit of 2 min; a timeout is a stopped worker, `WorkerUnavailable`, since 3 December 2026), wall limit 12 h, processor ceiling 7,200 s, memory 1 GiB (Windows) and 768 MiB (Linux, macOS), `CpuAllowance = min(7200, 30 + 2 × MiB + 0.005 × members)`; control frame 1 MiB; at most 8,000,000 frames | `ArchiveTransformClient`, `ArchiveAssessmentClient`, `ArchiveWritePolicy`, `ArchiveWorkerProtocol`, platform launchers | — | §7.2; `CODECS.md` §5.11 | Existing tests |
| Existing | Expansion 1000:1 after 64 MiB; nested spool 8 GiB, four cached, depth 8; index limits | `ArchiveProvider`, `MemberLimits` | — | D-R06; D-E03 | Existing tests |

For the CAB worker, reserve a 256 MiB ceiling (`ArchiveCabBudget.MaxWorkerRetainedBytes`, WP-W1) on **concurrently retained managed data** before allocation,
in addition to each existing serialized metadata, logical, frame and platform limit. Use the existing
`ArchiveWriteBudget` heap charges for captured records, manifests, strings, arrays and planner collections,
adding the actual codec-array bytes of CODECS §5.11, header/reserve storage, witnesses, both live manifests,
read buffers and alias/request maps in every phase where they coexist. Release a phase's charge only when its
storage can be reused or released. A prospective overrun is `BudgetExceeded`. The remaining space in the 384 MiB
worker heap is headroom for the runtime and short-lived allocations. The existing `ArchiveWriteBudget` counters
are monotonic and per pass. A separate CAB-operation account owns the lifetime charges across passes. Reserve
before growing backing capacity, including both old and new buffers during a resize. Refund only a released
phase's reservations. The shared per-pass limits still apply. The strict catalog's charge for a source cabinet
(its tables as stored, 128 bytes for each file entry, 4 MiB, each file's name, metadata and 512 bytes, and the encoded
features) is computed once from the assessment by `ArchiveCabBudget.CatalogRetainedBytes`: the planner charges it in
the parent's dry run and in the worker, so the review refuses whatever the worker would, and each source member adds
only the plan's own 640 bytes (W-06). Peak live heap and process footprint at
65,535 entries are measured on each platform in WP-W10, with both short and maximum-length names. Total bytes
allocated over the life of a streaming job are a separate quantity.

## 7. Hostile input, budgets and fuzzing

### 7.1 The in-process reader

CAB reading is managed code in the FileCat process, like every other reader (ADR-07). Its bounds:

| Bound | Rule |
|---|---|
| Checks before allocation | Every count and length read from the file is compared with the bytes actually available before an array, list or buffer is sized from it (§5.2.1 steps 2 to 5). Decoder state is sized from `typeCompress` only after its window or memory exponent is in range: at most 2 MiB (LZX window 21), under 200 KiB (MSZIP). No buffer is sized from `cbFile`, `cbCabinet` or `cCFData`; the decoded-folder cache grows with the bytes actually decoded, up to C-CAB-FOLDER-CACHE |
| Arithmetic | Offsets and sizes are computed in 64-bit signed integers from the unsigned 16- and 32-bit fields; every sum is compared with `limit` before use |
| Work per block | One block yields at most 32,768 bytes and costs at most C-CODEC-BLOCK-WORK; a block that makes no progress cannot occur, because every block must produce `cbUncomp` ≥ 1 bytes or fail |
| Work per listing | One pass over the tables: at most 65,535 CAB folder entries and 65,535 file entries per cabinet, at most C-CAB-SET-MAX cabinets. The listing reads no block header |
| Work per walk of block headers | `CabRules.DamagedRuns` bounds each nonempty physical run by the next start or the view end. Every walk checks also the actual header, reserve and declared payload before advancing, so runs are disjoint, so Test, `ClassifyBlocks` and reading together read at most `Length / 8` record headers of a cabinet in one pass |
| Cancellation | Listing checks every 1,024 entries and before each volume open. Block walks check every 4,096 records. `ArchiveIndex.OpenFor` supplies the CAB operation's token, including during first-read skips and cache fills. The decoder checks before every physical part and logical block. Content disposal signals it before acquiring the shared gate (§5.2.3) |
| Repeated decoding | Before each physical record, the CAB operation charges bytes of the encoded records and decoded output separately (§5.2.3). Each account allows first-traversal bytes plus C-CAB-REPLAY-SLACK for repeated reads. This includes restarts in large folders and evictions from the one-folder cache. |
| Expansion | D-R06 per CAB folder; the provider's `MemberLimits` per member, measured for a set against the set's whole length |
| Recursion | None: every loop is iterative; path depth is bounded by the index (256 segments) |
| Exceptions | Decoders and parsers throw only `InvalidDataException` (damage), `EndOfStreamException` inside the parser (converted to damage), `IOException` and `OperationCanceledException`. An index out of range, overflow or null reference found by fuzzing is a defect to fix, not a way to refuse input |
| Files opened | Only the opened cabinet and, for a set, files in the same directory whose names come from validated header strings (`FORMAT.md` A.8); each neighbour is a regular file opened without following a final link (`ArchiveFormats.OpenSharedNoFollow`); at most C-CAB-SET-MAX. WP-R4 sets `CabDiskFiles.MaxDirectoryEntries = 65_536` and `MaxDirectoryNameUnits = 8_388_608` across a lookup scan, used identically by WP-E2. A neighbour that cannot be opened for any reason, the process's handle limit included, makes the set incomplete; it never fails the listing of the cabinets already read |
| Whole-set budgets | Cabinets: C-CAB-SET-MAX. CAB folder entries across the set: C-CAB-SET-FOLDERS; file entries across the set: the index limit of 1,000,000 (`ArchiveProvider.MaxEntries`); table bytes across the set: C-CAB-SET-TABLES. When a limit is reached the resolver opens no further cabinet and the set is incomplete with that reason (CAB-N-02). Tables retained for a set are therefore at most 128 MiB as stored, plus 24 bytes for each of at most 1,048,576 CAB folder entries and 40 bytes for each of at most 1,000,000 file entries; the layout adds at most 88 bytes for each of those CAB folder entries (a logical CAB folder, its reference and a run) and 56 for each file entry, about 148 MB, and the archive index's estimate counts all of it (§5.2.1). One decoder and one cache exist at a time, whatever the number of cabinets |

Hostile structures and the rule that answers each:

| Input | Rule | Where |
|---|---|---|
| Offsets or counts past the end of the file | Damage; partial listing where entries were read | §5.2.1 |
| CAB folder index out of range; continuation markers without set flags | The file is unavailable | §3.2 |
| File ranges that overlap, leave gaps or pass the end of the CAB folder | Read: each file is read from its own range, a range past the end is damage. Strict: refused | §3.2; §4.5 |
| Thousands of CAB folders that point at one run of blocks | The run check: all but the CAB folders whose smallest run fits are damaged and not walked | `FORMAT.md` A.1; §5.2.1 |
| File entries in descending offset order or alternating between CAB folders | One cache plus the operation's cumulative replay allowance. A forward pass can read an entire logical folder | §5.2.3 |
| Window or memory exponent out of range; unknown method | CAB folder unavailable; no allocation | §5.2.2 |
| Reserved `typeCompress`, attribute or flag bits; unknown versions | Read: ignored as FDI does, shown in the Info view; version: not a cabinet. Strict: refused | `FORMAT.md` A.2 to A.5 |
| Decompression bomb | D-R06; at most 32,768:1 per block and 1000:1 per CAB folder after 64 MiB | §5.2.2 |
| LZX match before the start of the CAB folder; an offset of 0 or a huge offset from an uncompressed block's header; incomplete code sets; block headers without progress | Decoder errors (`CODECS.md` §4.4, §4.5) | `CabLzxDecoder` |
| Duplicate names; unsafe names | Existing index rules | `ArchiveIndex.Build` |
| Set names with separators, drives, streams, device names; cycles; a neighbour with another set ID or index; links and special files; an earlier cabinet named by a header that does not lead back | `FORMAT.md` A.8 | `CabSetResolver` |
| A cabinet whose `cbCabinet` lies, with data after it | Read: ignored. Strict: `TrailingData` unless it is exactly a signature | §4.5 |
| Legitimate look-alikes: a CAB folder without data; data after the cabinet in a signed file; zero checksums; unused bytes at the end of a block | Read normally | EX2-3, EX7-2, EX3-4, EX14-4 |
| InstallShield cabinets (`ISc(`) | Not recognized: the signature differs; under the name `.cab` the text CAB-E-ISCAB | D-R02 |

### 7.2 Worker budgets

| Item | Value for CAB | Basis |
|---|---|---|
| Assessment and verification: source I/O | `4 × SourceLength` (C-CAB-PASSES-ASSESS) | The worker reads the file once for the physical digest (shared code); the strict catalog then reads the tables and block headers in at most one pass and the data in one: at most three passes (§5.7.1). It reads forward through a buffer of C-CAB-READ-BUFFER bytes, one proxied read per refill, so a pass takes about `Length / 65,524` frames, far below the protocol's limit of 8,000,000 frames |
| Assessment and verification: processor time | Existing `CpuAllowance(SourceLength, members)`: 2 s per MiB of **compressed** input | Decoding yields more bytes than it reads. Acceptance check WP-W10-M1 measures strict-catalog time on the corpus cabinets at windows 15 and 21, on the three machines, and requires at most half the allowance (the Quantum fixture set was removed with OQ-1). A cabinet that expands so far that the allowance does not cover its decoding ends the assessment with `BudgetExceeded` and stays read-only with the existing budget text; that is the designed outcome, not a defect |
| Transform: source I/O | `5 × originalLength + sum of wire input-alias lengths` (C-CAB-PASSES-SOURCE, C-CAB-PASSES-INPUT) | The digest, the strict read (at most two passes) and one more read of each source CAB folder, which is copied or decoded again: at most four passes (§5.7.3), so one pass is spare. Each referenced alias is read once |
| Transform: wire | Existing: `sourceIo + 4 × OutputLengthBound + MaxMetadataBytes` | §5.7.2: the stage is written once plus a table rewrite |
| Transform: processor time | `min(7200 s, 30 + 2 × MiB(original + inputs) + ExtraCpu + 0.005 × members)`, with `ExtraCpu = C-LZX-CPU-BEST × MiB(bytes encoded as LZX at level 3) + C-LZX-CPU-NORMAL × MiB(bytes encoded as LZX at level 2)`. `MiB(x)` is `x / 1,048,576` as a real number, and `members` is the number of output members plus the number of edits, as the client counts them today. `ArchiveTransformWire.Prepare` copies the plan's `ExtraCpu` into `ArchiveTransformInvocation.ExtraCpu`, and `ArchiveTransformClient.RebuildAsync` passes it to the new optional third parameter of `ArchiveAssessmentClient.CpuAllowance(long actualInputBytes, int knownMembers = 0, TimeSpan extra = default)`, whose seconds are added inside the existing `Math.Min(7200, …)` | Gates G-LZX-4 and G-LZX-5 require twice the speed these allowances assume, for the whole corpus and for each kind of input |
| Refusal before work: processor time | If `ExtraCpu` is greater than zero and `30 + 2 × MiB(original + inputs) + ExtraCpu + 0.005 × members > 7200`, the planner refuses with CAB-OP-10. A job that encodes no LZX data is never refused for processor time: it runs under the capped allowance, as a job of the other formats does. The planner computes the sum with the numbers and the arithmetic of the row above | The platform launchers cap processor time at 2 hours; an LZX job that a computer at half the gate speed could not finish must not start. Copying, storing and deflating run far faster than the 2 s per MiB the shared formula allows |
| Output bound and refusal before work: size | §5.5.2 step 7. Worst case per block: stored 32,768; MSZIP 32,775; LZX 36,864; each plus 8 header bytes. A bound above C-CAB-MAX is refused with CAB-OP-04 (D-W15) | The format's limit of 0x7FFFFFFF bytes |
| What the two refusals mean for a new cabinet | LZX at level 3: just under 1,195 MiB of input (`6 × I + 0.005 × members ≤ 7,170`: 1,194.999 MiB for one file, 1,140.3875 MiB for 65,535 files; processor time decides). LZX at level 2: 1,820 MiB (58,241 blocks of 36,872 bytes beside at most 21,495 bytes of header and tables; the size bound decides, processor time would allow about 2,390 MiB). MSZIP: 2,047 MiB (65,506 blocks of 32,783 bytes beside at most 449 bytes of header and tables). Stored: 2,047 MiB (65,520 blocks of 32,776 bytes beside at most 127 bytes of header and tables). Larger tables lower each figure by one block for every block's worth of table bytes. An update also charges incoming references and all output members and edits as specified below | `docs/CAPABILITIES.md` states the limits (§8.5 item 4) |
| Minimum output | 36 bytes (C-CAB-MIN-OUTPUT); the stage bound is at least 1,024 (C-CAB-STAGE-MIN) | An empty cabinet is 36 bytes; the space review refuses bounds under 1,024 |
| Memory | §6.3 counts complete concurrently retained state, including source and expected manifests, name strings, maps and temporary snapshots. Reuse one encoder across all LZX CAB folders; measure peak live heap/process size in the full worker | Worker limits are 768 MiB and 1 GiB; the Linux and macOS managed-heap limit is 384 MiB (`DOTNET_GCHeapHardLimit`) |
| Idle rule | Every legal encoder setting must make actual monitored protocol progress within 30 seconds on the qualification machines, including its slowest full unit. Record the maximum observed gap in WP-W10-M1 | The watchdog measures time since protocol progress |
| Scale | `ArchiveWriterScaleTests.Formats()` gains `"cab-stored"`, `"cab-mszip"` and `"cab-lzx"`, each run with 65,535 members (CAB's limit, below `MaxMembers`) | The test's bounded-stack and linear-time assertions apply unchanged |

For the formulas above, `inputs` sums **each file reference** in the final edits and additions, matching the
separate bounded alias that `ArchiveTransformWire.Prepare` creates on every use. The same captured file used under
two output names contributes its length twice. Use the same capped physical byte input as the existing client
when deriving its base allowance. With a source O, incoming aliases I and re-encoded grade-3 LZX output E (all MiB),
the uncapped admission inequality is `2 × (O + I) + 4 × E + 0.005 × (output members + edits) ≤ 7,170` (under the
base physical ceiling). The O,E-only example is the special case of no incoming bytes, before member charges.
Strict decode can exceed its compressed-byte CPU allowance on any input: current receipts measure the corpus,
and only measured process CPU establishes whether a particular cabinet fits. The 1,000:1 expansion threshold is
a separate byte limit. Monitor the actual 30-second maximum between worker protocol progress events during the
slowest full unit at each permitted encoder setting; an input-refill size alone is no elapsed-time proof.

Measured processor time per MiB for each method and level is an acceptance check (WP-W10-M1), recorded in the ledger
beside these allowances; a measured value above half its allowance on any of the three machines is a stop condition.

### 7.3 Hostile input in other files

PE images, compound files and MSI tables are parsed only by the host reader of §5.3, in the FileCat process, under the
rules of `FORMAT.md` Part B and `EMBEDDED_AND_SIGNATURES.md` §2.5: every offset checked against the file; a flat,
count-bounded directory read whose sibling links are walked with an explicit stack and a visited set; chains bounded
by the stream size; one budget per host file for bytes read, candidates and chain steps; no recursion; no allocation
sized from a field before the field is checked against the file length. An offset that lies is damage for that
candidate only; the other cabinets of the file stay listed. Signature blobs are parsed by the existing bounded reader
(D-S01); the Windows trust API runs only in its own helper process (D-S02), whose one answer line is parsed as
untrusted text.

### 7.4 Fuzzing

Targets are added to `eng/validation/archive-writing/ArchiveFuzzHarness/` (new files `CabReadTargets.cs`,
`CabCodecTargets.cs`, `CabWriteTargets.cs`, `CabHostTargets.cs`) and registered by name in `Program.cs`. Each accepts
only bounded completion or a controlled refusal (the archive-writing plan's §13.1); input limits are that plan's
§13.2. Seeds, dictionaries and the exact oracle of each target are in `TESTS.md` §6. The harness references
`FileCat.Core`, which grants it its internals, and `FileCat.Archives`, which today does not (the existing targets
bind its internal types by name through reflection). The CAB targets need to implement internal interfaces of
`FileCat.Archives` (`ICabFileAccess`, `ICabBlockSource`), so `FileCat.Archives.csproj` gains
`<InternalsVisibleTo Include="FileCat.ArchiveFuzzHarness" />`, the entry `FileCat.Core.csproj` already has (row
N11 of §2.4). The CAB targets then use the CAB types directly, and the test-side builders of `TESTS.md` §1.1 are
compiled into the harness as linked source files. The existing targets keep their reflection. Every CAB target
runs on files in memory (`ICabSource`, `ICabFileAccess`); none writes to disk.

| Family | Target | Exercises |
|---|---|---|
| CAB read (gate G-READ) | `cab-header` | `CabHeader.Read`, `CabRules.ClassifyHeader`, `CabRules.DamagedRuns`, `CabNames`, `CabSignatureLocator` |
| | `cab-reader` | `CabReader` over an in-memory file: list, then read every member, in entry order and in reverse |
| | `cab-set` | `CabSetResolver` and the set reader over two to four in-memory cabinets in a virtual directory |
| | `cab-mszip-decoder` | `CabMszipDecoder` block sequences |
| | `cab-lzx-decoder` | `CabLzxDecoder` at a fuzzed window, over raw fuzzed payloads |
| | `cab-lzx-tokens` | `CabLzxDecoder` over streams that the harness builds from fuzzed tokens, block layouts and frame sizes with valid codes and checksums (the test stream writer of `TESTS.md` §1.1), so that inputs pass the code checks and reach the token paths |
| | `cab-test` | `CabTester.Run` |
| | `cab-inspector` | `CabInspector.Inspect`, `CabAuthenticodeDigest` |
| | `authenticode-signature` | `AuthenticodeSignature.Read` on cabinet signature areas and on PE certificate tables |
| Embedded (gate G-EMB) | `pe-cabinet-locator` | `PeCabinetLocator` |
| | `cfb-msi` | `CompoundFileReader`, `MsiCabinetIndex` |
| | `cab-host-reader` | `EmbeddedCabinetHostReader` over an in-memory `ICabFileAccess`: names, budgets, the range and chain streams, cabinets beside a package |
| Signature check (gate G-SIG) | `cab-trust-answer` | `SignatureTrustAnswer.TryParse` and `Format` (a parsed line formats back to itself) and `CabInspector.TrustStatus`; all three are in `FileCat.Core` |
| CAB write (gate G-WRITE) | `cab-strict-catalog` | `StrictCabCatalog.Read` and `Manifest`; agreement with `CabRules` |
| | `cab-lzx-roundtrip` | `CabLzxEncoder` at a fuzzed window, level and parser (`CabLzxParse`), then `CabLzxDecoder`; equality; frame bound |
| | `cab-mszip-roundtrip` | `CabMszipEncoder`, then `CabMszipDecoder`; equality; block bound |
| | `cab-writer` | `ArchiveCabTransformPlan.Create` and `CabRewriteEngine.Rebuild` on fuzzed sources, edits and inputs; the output passes `StrictCabCatalog` and equals the plan's expected manifest |
| | `cab-plan-assessment` | `ArchiveCabMetadata.Decode`, `ArchiveCabFeatures.Validate` and `ArchiveCabTransformPlan.Create` on forged assessments: what a hostile worker could send to the parent |
| Shared | The existing worker-frame, protocol, publication and recovery targets | Their generators are extended to produce record kind 9 and the `TransformInput` schema 4 (§5.9) |

Floors (C-FUZZ-FAMILY, C-FUZZ-TARGET):

| Gate | Floor |
|---|---|
| G-READ | 24 CPU-hours across the CAB read family, at least 2 in each of its nine targets |
| G-EMB | 24 CPU-hours across the embedded family, at least 2 in each of its three targets |
| G-SIG | 2 CPU-hours in `cab-trust-answer`. The signature check adds no format parser of its own: the signature reader is in the read family |
| G-WRITE | 24 CPU-hours across the CAB write family, at least 2 in each of its five targets; and 24 CPU-hours across the shared stateful, protocol and recovery targets |
| G-REQUAL | Each fuzz family of the ten formats that the shared changes reach (the transform-request and worker-frame targets, and every writer target that reads `ArchiveTransformInput`), repeated to its §13.6 floor |

**Reach conditions.** Hours alone can be spent on refusals. The harness counts, per campaign, how many inputs reached
each of the following, and a campaign's seal must show at least C-FUZZ-REACH (1,000) for each. A counter is kept by
the harness from what it built or observed (the tokens and layouts it generated, the results and reports the
product returned, the blocks of an output it parsed); the product has no counting code except the encoder's
`FrameGuardCount` (`CODECS.md` §5.1). `TESTS.md` §6.5 says for each counter which target keeps it and what makes an
input count.

| Family | Reach conditions |
|---|---|
| CAB read | An LZX verbatim block decoded; an aligned offset block; an uncompressed block whose data crosses a frame boundary; an odd uncompressed block that ends at a frame's end; E8 translation changed a byte; an MSZIP block that used its history; a split block of a set joined; a CAB folder served from the cache; each of the three levels of `CODECS.md` §8 reported by `cab-test` |
| Embedded | A cabinet found in a resource, in an overlay, in a package stream, as an external cabinet; a budget of `HostBudget` exhausted |
| CAB write | Each value of `CabRefusal` that the build's strict catalog can return (`QuantumUnavailable` included); each class of §4.6 rule 1 planned; rule 7 applied; the frame guard applied by the encoder (`FrameGuardCount` above 0); a raw and an encoded CAB folder written in one cabinet |
| Shared | A record of kind 9 produced and read; a `TransformInput` record of schema 4 with a non-null `DosAttributes` |

A crash, hang, memory-limit kill or unexpected exception found by a campaign is fixed, gets a regression seed and a
unit test, and the affected target's floor starts again. `ArchiveFuzzTests` (the in-test mutation suite) gains the
CAB fixtures of `TESTS.md` §3.3 with the default 100 rounds each.

### 7.5 Gates

A gate is passed only when its ledger row cites the evidence. No gate is passed by this plan. Evidence names the
commit it was produced on. A later change to code that a gate's condition exercised voids that condition until it
is repeated on the new commit; the complete test suites of G-READ (d) and G-WRITE (e) are repeated on every release
candidate in any case. The evidence-to-merge rules in §8 apply to each stage and extra (D-X08).

| Gate | Conditions | Releases |
|---|---|---|
| G-READ | (a) The G-READ fuzz floor and reach conditions with no open finding. (b) `ArchiveFuzzTests` CAB fixtures pass on the three platforms. (c) Interoperability corpus R of `TESTS.md` §7.1: FileCat reads every cabinet of the corpus (every `makecab` variant of EX2, sets, the hand-built edge cases) to bytes identical to the recorded expectation, on the three platforms. (d) The complete Core, App and platform test suites pass on win-x64, linux-x64 and osx-arm64. (e) The independent review of WP-R7 has no open High or Medium finding | Stage 1 |
| G-QTM | Removed by the owner's decision of 1 December 2026 (§10.2, OQ-1): FileCat does not decode Quantum, so the gate has no conditions | Quantum decoding (removed) |
| G-EMB | (a) Host listing tests on the built PE and MSI fixtures on the three platforms. (b) The write-refusal proof. (c) The embedded fuzz floor and reach conditions. (d) The independent review of WP-E2 has no open High or Medium finding | Embedded cabinets |
| G-SIG | (a) On the Windows test machine: Windows' own cabinets, read in place, give the states of EX7-6 and EX7-7 through the product path; structural fixtures give "untrusted root" and "content changed". (b) The fault tests pass: a helper that does not answer, ends early, answers a malformed line or answers for another file; a file whose signature area changed between FileCat's read and the check; a cancelled check ends the process; no check touches the Shell picture helper's state. (c) The `cab-trust-answer` floor. (d) The independent review of WP-S1 has no open High or Medium finding | Windows verification |
| G-LZX-1 to G-LZX-5 | `CODECS.md` §7.3 | LZX encoder |
| G-WRITE | (a) The G-WRITE fuzz floors and reach conditions. (b) Interoperability matrix W of `TESTS.md` §7.2 on the three platforms: every cabinet FileCat writes or changes is extracted to identical bytes by `expand`, `extrac32`, Explorer's CAB handler, bsdtar and 7-Zip, by the rules of that section (which say how a one-file cabinet is given to `expand`, and which results of Explorer and bsdtar on a cabinet without files or without data are expected differences), versions recorded. (c) The scale tests. (d) WP-W10-M1 within its limits. (e) The complete suites on the three machines. (f) The independent review of WP-X3 has no open High or Medium finding | Stage 3 implementation review |
| G-REQUAL | WP-X1 passes on the integrated build before route approval. Run the affected fuzz floors, the ten formats' full regressions on all three machines and every package lane (Windows installed and portable, `.deb`, mounted AppImage refusal, macOS app and its launcher) with the outcomes of `TESTS.md` §2.30. Record this build's manifest as `AWQ-manifest/r2`. | Stage 3 qualification before the route decision |
| Route decision | The owner's recorded decision for each CAB route (the record of §8.5 item 9, requested by WP-X2 and recorded before WP-X4) | Listing a CAB route |
| ROUTE-FINAL | WP-X4 checks the production route list, every approved package and the refusals on unlisted configurations on the final clean candidate. Repeat affected qualification conditions under §8, collect the candidate suite receipts and record its validated manifest as `AWQ-manifest/final`. | Merge of `cab/write` and the writing release |

## 8. Work packages

**Conventions.** Each package is sized for one working session. "Depends" lists packages that must be Passed first.
Tests are in `TESTS.md` under the package's ID.

- **Branches and ancestry (D-X08).** WP-0A, WP-L0 and WP-F1 are separate foundation PRs into `main`. Start a stage or extra from `main`; for early work that needs reading code, branch from the dependency-bearing `cab/read` commit. Before starting a package, prove its named predecessor commits are contained in its stage branch (Git ancestry, or the corresponding merged implementation tree after a squash). Bring missing read prerequisites forward from `cab/read`, and merged foundations or extras from `main`. Do not merge one unqualified extra into another. Give parallel packages isolated branches and reconcile after the dependency has actually landed. A partial `cab/read` base is never sufficient to merge an extra or writing into `main`: G-READ and the reading-stage merge precede every such merge. An extra merged later must recheck the surfaces it changes in the already shipped stages (Quantum was removed with OQ-1).
- **Evidence and merge.** Use the actual integration candidate with the target base incorporated. Record its commit, relevant production, harness, fixture, build-input and package identities for each condition, command, counters, outcome and artifact SHA-256. On a fix, base advance, merge or new candidate, compare those inputs with the previously tested version. Repeat the affected checks, retain earlier evidence with that comparison for identical inputs, and rerun the full suites required for the release candidate. Evaluate build inputs and packaging as well as source. A ledger-only commit can refer to the preceding tested commit. Store the release manifest after testing the clean candidate, outside the input it hashes. The record need never contain its own Git commit or its own hash. If merging would change tested inputs, refresh the PR and evidence before merge. The final `full-ci` PR for each stage may merge when its implementation gate conditions and owner requirements hold. Record the actual merge afterwards, separately from those prerequisites.
- **CI.** The PR trigger runs for all bases, but an ordinary `cab/*` PR can receive only producer-policy. Apply `full-ci` to each package that changes shipped code, tests, validation tools, package inputs, CI or a worker contract, and to each stage or extra integration. Require the Windows, Linux and macOS jobs to have executed successfully on the current candidate. A skipped job or a green producer-policy job alone does not qualify a package.
- **Commits.** One commit per package, plus fix-ups before the merge. Other sessions work in the same checkout:
  stage only the package's own files, by path; never stage everything; never revert, stash or reformat a file the
  package did not change. Never commit a file the package did not make (Microsoft's binaries in particular). No
  machine path, account name, host name or secret appears in code, tests, documents or evidence.
- **Processes and machines.** Everything runs unelevated; App tests run unelevated; if a step needs elevation, stop
  and say so. End only processes that the package itself started and whose executable lies in this repository's
  tree; never end a test host, a compiler server or `dotnet` by name. The Windows, Linux and macOS test machines and
  the CI lanes are used by the owner's current instructions for them; evidence names a machine by its role, never by
  host or account. Two packages need particular software: WP-L0 needs the .NET SDK 10.0.101 on Windows x64; WP-F1
  and WP-L5 need a Windows machine whose `makecab.exe` and `cabinet.dll` have the two pinned hashes of
  `CODECS.md` §7.3, which are the files of Windows build 10.0.26320.10022, the planning machine's build. Each of
  these packages hashes the two files before anything else; other hashes are its stop condition, and the owner
  then provides such a machine or has the reference pinned anew by a plan revision.
- **Every package ends with:** the solution builds without warnings in Release
  (`dotnet build FileCat.slnx -c Release -nodeReuse:false`); the tests named pass (a test class is run by building
  its project and starting the built test assembly with `-class <full class name>`); the package's run record is
  made and committed as `TESTS.md` §1.3 says ("Records"), and the package's ledger rows are updated with the
  evidence file and its SHA-256.
- **Fuzz:** `eng/validation/archive-writing/ArchiveFuzzHarness` with the target name, by
  `docs/validation/archive-writing/FUZZ_CAMPAIGN_SETUP.md`.

Commands of the three .NET tools this plan adds (each prints its report path and exits non-zero on any failed check;
`TESTS.md` §7.4 lists every form of `CabInterop`):

```
dotnet run --project eng/validation/cab-archive/CabCorpus -c Release -- --repository <repository root> --output <empty folder outside the repository> --record docs/validation/cab-archive/CORPUS.json
dotnet run --project eng/validation/cab-archive/CabLzxBenchmark -c Release -- --corpus <corpus folder> --work <empty folder outside the repository> --report <report file>
dotnet run --project eng/validation/cab-archive/CabInterop -c Release -- make-fixtures --work <empty folder outside the repository>
dotnet run --project eng/validation/cab-archive/CabInterop -c Release -- read --work <empty folder outside the repository> --report <report file>
dotnet run --project eng/validation/cab-archive/CabInterop -c Release -- write --work <empty folder outside the repository> --report <report file>
```

`CabCorpus` without `--record` only verifies the hashes; `--output` then names either an empty folder, into which
the six files are built, or a folder that already holds them. `CabLzxBenchmark` and `CabInterop make-fixtures` run
`makecab.exe` from the Windows system folder and therefore run on the Windows test machine; `CabInterop` uses the
extractors present on the machine it runs on and records which were absent.

**Stop conditions for every package:** a test of another format fails and the cause is not a test that pinned a list
this plan changes (`TESTS.md` §9); a seam differs from §2.4 after accounting for its already merged package changes (a moved line is immaterial); a rule of this plan cannot be implemented as written; a
source outside `SOURCES.md` would be needed. On a stop, record it in the ledger (status Failed, with the reason) and
end.

### 8.1 Foundations

| ID | Depends | Scope | Done when | Extra stop condition |
|---|---|---|---|---|
| WP-0A | — | Create the ledger from §9, the case inventory and the xUnit receipt checker of `TESTS.md` §1.3. Add `ArchiveKind.Cab`, `ArchiveKind.EmbeddedCabinets`, `ArchiveWriteFormat.Cab`; every "WP-0A" row of §2.4 (explicit arms, throwing defaults, `KindOf`, the `ct` parameter of `ArchiveFormats.Open`, the version-1 refusal, `Name`, the release-manifest tool's skip of `Cab`); the two coverage tests. No `.cab` suffix or signature yet, so no user-visible change | The coverage tests and receipt controls pass; every existing test passes unchanged except those `TESTS.md` §9 lists for WP-0A; the release-manifest tool runs | A defined value reaches a default arm that this plan did not list |
| WP-L0 | WP-0A (the ledger) | `eng/validation/cab-archive/CabCorpus`; `CORPUS.json`; `CabCorpusTests` | The tool reproduces the six §7.1 hashes and records the pre-encoder OQ-7 disposition or the separately pinned 32-bit contingency (§7.2); `CORPUS.json` is frozen | If the required scope cannot be frozen, stop the encoder track. Reading and independent extras can proceed |
| WP-F1 | WP-0A | Create test tool `CabInterop` with the explicit assembly name `FileCat.CabInterop`. The test-side cabinet builder and stream writers of `TESTS.md` §1.1 and the fixture inputs; `eng/validation/cab-archive/CabInterop` with its `make-fixtures` form; the `makecab` fixtures of `TESTS.md` §3.1 (single cabinets and sets), built on the Windows test machine with the pinned `makecab`, committed with their provenance record | The fixtures and their record are committed; the builder's own tests pass | `makecab` or `cabinet.dll` on the test machine is not the pinned one (`CODECS.md` §7.3): stop and report the hashes |

### 8.2 Stage 1: reading (branch `cab/read`)

| ID | Depends | Scope | Done when | Extra stop condition |
|---|---|---|---|---|
| WP-R1 | WP-F1 | `FileCat.Core.Archives.Cab`: `CabFormat`, `CabHeader`, `CabChecksum`, `CabNames`, `CabSignatureLocator`, `CabRules.ClassifyHeader` and `DamagedRuns`, `CabTexts`, the shared Core display-name escaping of `UI_TEXT.md` §1 and the App delegation; `CabConstantsTests` | Unit tests with the vectors of `FORMAT.md` and EX12 pass | — |
| WP-R2 | WP-R1 | `CabBitReader`, `CabMszipDecoder`, `CabLzxDecoder`, `CabFolderDecoder`, `CabRules.ClassifyBlocks`; `MemberLimits.ExpansionRatioText` | The vectors of `CODECS.md` §2.4 and §4.6 pass; the `makecab` fixtures decode to their inputs at every window | A fixture does not decode and the cause is a rule of `CODECS.md` §3 |
| WP-R3 | WP-R2 | `CabReader` for single cabinets with `ICabFileAccess`, the cursor, the cache, the cancellable CAB operation and replay budget of §5.2.3 (a cabinet with a set flag is refused with CAB-E-SET until WP-R4); `.cab` suffix and `MSCF` signature; the notes channel (N1); `MemberInfo.Details` and the Details column (N2); Find tooltip; analysis family; CI filters | `CabReaderTests`, `CabConsumerTests`, `ListingNotesTests` and the extended `ArchiveFormatTests` pass on the three platforms | A consumer of listings treats a note as an issue |
| WP-R4 | WP-R3 | `CabSetResolver`; set block source; `IVolumeRediscovery`; `KeepVolumes` change; `IArchiveLength`; `OpenSharedNoFollow`; the first-reachable-cabinet rule of D-R09; the Unpack notice (P27) | `CabSetTests`, `ArchiveVolumeRediscoveryTests` pass; RAR's volume tests pass unchanged | — |
| WP-R5 | WP-R4 | `IArchiveTester`, `ProviderArchiveTestExecutor`, `CabTester`, `TestArchives`, command text CAB-C-01, CAB-C-02, CAB-C-05 | `CabTestCommandTests`, `CabTestUiTests` pass; `ZipTestExecutor` tests pass unchanged | — |
| WP-R6 | WP-R1 | `AuthenticodeSignature` (moved reader), `CabAuthenticodeDigest`, `CabInspector` without Windows verification, with `ISignatureTrustVerifier`, its result types and the states of `EMBEDDED_AND_SIGNATURES.md` §3.5 (§5.4 item 2); Info by itself for cabinets (N4) | `PeInspector` tests pass unchanged; `CabInspectorTests` pass | The moved reader changes any PE inspector output |
| WP-R7 | WP-R3 to WP-R6 | Read-family fuzz targets and campaign with its reach conditions; `ArchiveFuzzTests` fixtures; interoperability corpus R; platform runs; the CI floor (§8.5 item 11); the stage-1 documents of §8.5; one independent implementation review of stage 1 with one follow-up limited to its findings; then the merge of `cab/read` into `main` | Gate G-READ's evidence is in the ledger and the gate is Passed; the branch is merged | A High or Medium review finding remains |

### 8.3 Stage 2: extras (branches `cab/embedded`, `cab/signature`)

Each extra's last package also carries the extra's documents of §8.5, one independent implementation review of the
extra with one follow-up limited to its findings, and the merge of its branch into `main` once its gate is Passed.

| ID | Depends | Scope | Done when | Extra stop condition |
|---|---|---|---|---|
| WP-Q1 | — | **Removed** by the owner's decision of 1 December 2026 (§10.2, OQ-1): FileCat has no Quantum decoder | — | — |
| WP-Q2 | — | **Removed** by the owner's decision of 1 December 2026 (§10.2, OQ-1): FileCat has no Quantum decoder | — | — |
| WP-E1 | WP-R1 | `PeCabinetLocator`, `CompoundFileReader`, `MsiCabinetIndex`, `HostBudget` with their unit tests, the fixtures built in the tests, and the installer-package fixture of `TESTS.md` §3, built with `CabInterop make-msi` on the Windows test machine and committed with its provenance record | `PeCabinetLocatorTests`, `CompoundFileReaderTests`, `MsiCabinetIndexTests`, `HostBudgetTests` pass | — |
| WP-E2 | WP-E1, WP-R4, WP-R7 (harness registration) | `EmbeddedCabinetHostReader`; `BySignature` and `Open` arms; `ContainsCabinets`; `TryOpenAsArchiveAsync`; CAB-H-08; command text CAB-C-03, CAB-C-06; the write-refusal proof; the embedded fuzz family and campaign | Gate G-EMB's evidence is in the ledger and the gate is Passed | A location of either new kind reports any write capability |
| WP-S1 | WP-R6, WP-R7 (read fuzz harness and base integration) | `CabinetTrust` (`Serve`, `Check`), `ShellHostProtocol.TrustArgument` and `TrustRequest`, `CabinetTrustVerifier`, `ISignatureTrustVerifier` wiring, the Windows states in `CabInspector`; the `cab-trust-answer` target | Gate G-SIG's evidence is in the ledger and the gate is Passed | The check needs a certificate store change, network access or elevation |

### 8.4 Stage 3: writing (branch `cab/write`)

| ID | Depends | Scope | Done when | Extra stop condition |
|---|---|---|---|---|
| WP-W1 | WP-0A | Profile (`ArchiveCabOptions`, `ForCab`, validation, encoding); `ArchiveCabBudget` and the pass-count switches; `MinimumOutputLength`; the release-manifest tool's CAB profile; `verify_profile_contracts.py`; the profile copy of row P15 | `ArchiveCabProfileTests` pass; the pinned vectors of the ten formats are unchanged | — |
| WP-W2 | WP-0A | §5.9.1: `DosAttributes` in the captures, `ArchiveFileObservation`, `ArchiveTransformInput`, the wire and the hello; the regression test | `ArchiveInputAttributesRegressionTests` and the wire tests pass | Any of the ten formats' outputs changes |
| WP-W3 | WP-R2, WP-W1 | `ArchiveCabMetadata`, `ArchiveCabFeatures`, `StrictCabCatalog`, the bounded `CabPhysicalVerification` over retained views of §5.6, assessment-worker branch, §5.9.2 witness record, verification arm with `requiredWitnesses` and `encodedFolders` | `StrictCabCatalogTests`, `CabRefusalWordingTests` (catalog half), `ArchiveWitnessWireTests` pass | — |
| WP-W4 | WP-W3, WP-R3 (reader oracle) | Supply `CabOutputHeader`, `CabOutputFolderEntry` and `CabOutputEntry` in `FileCat.Core/Archives/ArchiveCabOutput.cs` (one definition, worker and pure planner both reference Core). `CabMszipEncoder`, `CabArchiveWriter`; creation of stored and MSZIP cabinets through a test-only driver | `CabArchiveWriterTests`, `CabMszipCodecTests` pass; the outputs pass `StrictCabCatalog` | — |
| WP-L1 | WP-R2, WP-L0 | `CabLzxEncoder` skeleton: bit writer, code construction (`Lengths`), tree sending, emission, frame guard, uncompressed blocks; a literal-only parser | Round trips through `CabLzxDecoder` for the corpus at every window; the worked examples of `CODECS.md` §5.7 pass as unit vectors | — |
| WP-L2 | WP-L1 | Match finder (`CODECS.md` §5.4); a greedy parser for testing | Round trips; match-finder unit tests | — |
| WP-L3 | WP-L2 | Parser and passes (`CODECS.md` §5.5), step F included | Round trips; determinism test on one platform; the emitted histograms equal the parser's | — |
| WP-L4 | WP-L3, WP-W4, WP-R7 (harness) | Blocks, aligned offsets, levels, memory bound, cancellation (`CODECS.md` §5.6, §5.10 to §5.12); the encoder's cabinets through `CabArchiveWriter` | Round trips; the cabinets pass `StrictCabCatalog` and Windows' extractors; determinism test on the three platforms; `cab-lzx-roundtrip` runs 2 CPU-hours clean | — |
| WP-L5 | WP-L4 | `CabLzxBenchmark` with the explicit assembly name `FileCat.CabLzxBenchmark`; the ordered finite parameter schedule of `CODECS.md` §5.10; gates G-LZX-1 to G-LZX-5 | The five gates' evidence is in the ledger and the gates are Passed; the final parameter values are in §6.2 | No scheduled tuple meets every gate: stop for a plan revision; do not weaken a gate. The reference binaries are not the pinned ones: stop and report |
| WP-W5 | WP-W3, WP-W2, WP-W4 (Core output records) | `ArchiveCabTransformPlan`; `ArchiveCabReviewFacts`; `CreatePlan` arm; `OutputBound`; `ExtraCpu` and row N8; D-W09 | `ArchiveCabTransformPlanTests` (every rule of §4.6, every planner refusal) pass | — |
| WP-W6 | WP-W4, WP-W5, WP-L4 | `CabRewriteEngine`; transform-worker branch; `ReadRequest` allowlist | `CabRewriteEngineTests` pass: every operation of §3.3 on fixtures, verified by `StrictCabCatalog` and witnesses | — |
| WP-W7 | WP-W6, WP-R5 (Test dispatch and write-note tests) | Provider and job integration (every "WP-W7" row of §2.4); §5.2.5; §5.8.1 questions, consents and source removal; §5.8.3 wording | `CabNativeJobTests` (three platforms' backends), `CabSignedChangeTests`, `CabRefusalWordingTests`, `CabEditSessionTests` pass | — |
| WP-W8 | WP-W7 | Pack dialog and Pack onto an existing cabinet (§5.8.2); the signed hints and atomic CAB-session Save copy of §5.8.1; the vanished-folder handling (N5); command text CAB-C-04, CAB-C-07; viewport tests | `CabCreationDialogTests`, `CabSignedChangeUiTests`, the extended `ArchiveDialogViewportTests` pass | — |
| WP-W9 | WP-W6 | Write-family fuzz targets and their campaign; the shared targets' generators for record kind 9 and input schema 4 | The CAB write family's floor and reach conditions are in the ledger (`CABW-fuzz`) | A later package changes code a target exercises: that target's floor is repeated (§7.5) |
| WP-W10 | WP-W8, WP-L5 | Interoperability matrix W; scale tests; WP-W10-M1 measurements; oracle and probe scripts (E11, E12, E14); the route qualification records `AWQ-<platform>/cab` (§9) | Gate G-WRITE's conditions (b) to (e) are in the ledger | A measurement above half its allowance |
| WP-X1 | WP-W8, WP-W9, WP-W10 | Re-qualification of the ten formats (G-REQUAL), on the integrated candidate containing all proposed behavior and tuned parameters; `ArchiveReleaseManifest --cab-prelist`, its bundle checks and the records `AWQ-<platform>/r2`; the campaign of the shared stateful, protocol and recovery targets with the extended generators, whose seal is also G-WRITE's `CABW-fuzz-shared` | The candidate's pre-list evidence is in the ledger and G-REQUAL is Passed for that candidate | A regression in any of the ten formats |
| WP-X2 | WP-W10, WP-X1 | The stage-3 documents of §8.5; license records; CI population pins and the writing release register (the validator already exists from WP-R7); the route decision record with its request, evidence and gates, the owner's line still empty | The documents are committed | — |
| WP-X3 | WP-X2, WP-W9 | One independent implementation review of stage 3; resolve its actionable findings; one follow-up review limited to those findings and the changes they required | No High or Medium finding remains; gate G-WRITE is Passed | A High or Medium finding remains: it is recorded and the package is Failed |
| WP-X4 | WP-X3 and the owner's recorded route decision | For each route the decision lists: the row in `ArchiveWriteRoutes.Qualified`, the evidence IDs in `ArchiveRouteEvidence`, the release manifest and their pin tests; then the merge of `cab/write` into `main` | Pass ROUTE-FINAL on the exact clean candidate with the approved rows and record `AWQ-manifest/final`. Then merge against the verified tree | The owner's decision is absent or lists no route: stop before listing anything |

### 8.5 Drafted document changes

The implementer applies these texts; nothing else in the named documents changes. The 1.0 release records are retained as issued. Each item names the package that applies it.

1. **`docs/adr/ADR-07-archive-engines.md`.** WP-R7: in the status line, after "ISO 9660, and UDF." add "CAB reading was
   decided on the date of gate G-READ's ledger row (stored, MSZIP and LZX data, whole sets)."; in the decided format
   table add the row "`.cab` | FileCat's own reader and decoders (MIT), written from Microsoft's published
   descriptions; no third-party code | Forward cursor per CAB folder, and a small CAB folder kept decoded". Each
   extra's package adds its clause after that sentence: "Cabinets inside `.exe` and `.msi` files were decided on the date of G-EMB's row.", "Windows signature checks were
   decided on the date of G-SIG's row." WP-X2: in the proposed amendment's "Typed profiles" bullet add "CAB (stored,
   MSZIP, LZX; update profile `Preserve`)"; under "Limits that stay" add "A change to one file of a CAB folder
   compresses that CAB folder again; untouched CAB folders are copied byte for byte and proven by witness. A signed
   cabinet loses its signature when changed, after an explicit warning. Sets, cabinets with Quantum CAB folders,
   and embedded or nested cabinets are never written."
2. **`docs/adr/ADR-01-resources-and-capabilities.md`.** WP-X2: at the end of "Clarification: archive mutation
   (2026-11-10)" add "CAB follows the same rule. It grants no create-directory capability, because the format has no
   directory entries."
3. **`docs/adr/ADR-06-worker-isolation-shell-host.md`.** WP-S1: at the end of "Decision" add the paragraph "The helper
   executable has a second mode. Started with `--verify-trust`, it answers one request by calling Windows' signature
   verification for one cabinet file (no user interface, no network) and exits. That API is a native parser of
   untrusted data, so it stays out of FileCat's process; and its answer must not come from a process that has loaded
   Shell handlers, so it does not run in the picture helper."
4. **`docs/CAPABILITIES.md`.** In the row "Other archive formats":
   - WP-R7: in the list of formats read, after "RAR from 1.5 to 7 with FileCat's own reader (solid and multi-volume
     sets)," add "Microsoft cabinets (`.cab`: stored, MSZIP and LZX; a set of cabinets is listed whole through its
     first cabinet),"; at the end of the cell add "A cabinet's file names without a UTF-8 mark are read as Western
     European; attributes stored in a cabinet are shown, not applied to extracted files. Test archive integrity covers
     ZIP and CAB."
   - WP-E2: add "Ctrl+PgDn on a Windows program or installer package lists the cabinets inside it, read-only."
   - WP-X2 (it takes effect with the routes of WP-X4): in the sentence that lists what Pack creates, add "and
     cabinets (LZX, MSZIP or stored)"; after "F4 edits inside them" add "(a cabinet has no folders of its own, so F7
     is not available in one)"; at the end add "In a cabinet, a change compresses again every group of files that it
     touches; a signed cabinet loses its signature when changed, after a warning (a cabinet signed only through a
     Windows catalog gets no warning: its file carries no signature); a set of cabinets and a cabinet inside another
     file stay read-only. One job puts at most about 1.1 GiB into an LZX cabinet at the Smaller level, 1.7 GiB at the
     Normal level, and just under 2 GiB into an MSZIP or stored one. Names outside ASCII are stored as UTF-8, which
     `expand` and Explorer read and `extrac32` does not."
   - In the row "Inspecting files", WP-R7: add "Microsoft cabinets: structure, reserved areas, the set a cabinet
     belongs to, and whether it carries a signature and still matches that signature's hash." WP-S1: add "On Windows
     the Info view of a cabinet also says whether Windows accepts its signature; the check does not use the network
     and so does not detect a revoked certificate."
5. **`README.md`**, archive lines. WP-R7: add "CAB" to the formats read. WP-X4: add "CAB" to the formats written.
6. **Release text** (`UI_TEXT.md` §7). The texts go into the notes of the release that carries them,
   `docs/release/<version>/RELEASE_NOTES_<version>.md` (the path of the 1.0.0 notes; by OQ-4's default 1.1.0 for
   stage 1 and the extras, 1.2.0 for stage 3), under a heading "Cabinets (CAB)". The package that adds the first
   text creates the file with that heading if it does not exist; it is a draft until the release's own process
   publishes it. WP-R7 adds CAB-REL-01r and CAB-REL-02 (the downgrade note of §5.10); WP-E2 and WP-S1 add
   CAB-REL-01e and CAB-REL-01s; WP-X2 adds CAB-REL-01w and CAB-REL-03.
7. **License records** (WP-R7): `THIRD-PARTY-NOTICES.md` gains no component (all CAB code is FileCat's own).
   `docs/design/cab/SOURCES.md` is the record of the documents used. `licenses/` and `eng/ArtifactSbom/Program.cs`
   do not change. A later grant with attribution obligations changes the notices specified by that grant before adoption.
8. **Keyboard and help reference**: generated from the command registry; the changed descriptions and keywords are
   in `UI_TEXT.md` §6 with their packages. No new command and no new key.
9. **Route decision record** `docs/validation/cab-archive/ROUTE_DECISION.md` (WP-X2), modelled on
   `docs/validation/archive-writing/RELEASE_ROUTE_DECISION.md`: "Decision requested: list CAB writing on win-x64
   (NTFS), linux-x64 (ext4), osx-arm64 (APFS). Evidence: `AWQ-win-x64-NTFS/cab`, `AWQ-linux-x64-ext4/cab`,
   `AWQ-osx-arm64-apfs/cab` and the re-qualification records `…/r2`. Gates: G-LZX-1 to G-LZX-5 and G-REQUAL passed;
   G-WRITE conditions (a) to (e) passed, (f) follows with the review of WP-X3 (ledger rows cited). Known limits: the
   list of ADR-07 above. Owner's decision: (date, per route: listed or not listed)." The decision line is written by
   the owner, or copied from the owner's words with their date, after WP-X3. The request cites the pre-list manifest
   `AWQ-manifest/r2`. The owner's decision starts WP-X4, which produces `AWQ-manifest/final` for ROUTE-FINAL.
10. **Post-1.0 release register.** WP-R7 supplies `eng/validation/validate-release-issue-register.py --release <major.minor.patch>` before the first reading release. Accept only a canonical numeric three-component version. No argument and explicit `1.0.0` run the existing validation, including its historical exceptions, with identical results. Later versions use `docs/release/<version>/FILECAT_<major>_<minor>_RELEASE_{ISSUES,EVIDENCE_INDEX,EXECUTION_REPORT,BLOCKERS}.md`. Use the same table, summary, evidence and dependency checks, require an exact contiguous issue inventory and reconciled totals, and apply the obsolete-case list, historic omitted rows, ARM64 acknowledgement and retired 1.0 headings only to 1.0. For each delivery in this vehicle record its gate IDs (stable acceptance case IDs), one numeric issue per gate, its actual status, and evidence linked to the CAB implementation ledger. Map Planned to Open, Failed/Blocked literally, and Passed to Accepted only with every required condition and cited artifact. Omit unassigned stages. For writing include the owner's per-route decision. A candidate cannot pass with a missing, duplicate, unpassed or unevidenced assigned gate. Preserve the original validator output and all four files for 1.0.
    The first stage assigned to a version creates its four files and adds an **explicit** `--release <version>` invocation beside the default in both `.github/workflows/ci.yml` (producer-policy) and `release-records.yml`. Each later included extra updates that vehicle at its gate. WP-X2 does the same for writing. Retain explicit version invocations so deleting an entire register cannot silently remove its check. During development the register may record Open/Blocked cases. Pin the selected stages/extras for the post-1.0 candidate in its workflow. Verify that gate IDs exactly cover that selection and their hashes refer to the evidence. WP-X1 builds and tests pre-list qualification packages on its stage branch before the route decision. For the final **post-approval distribution packages**, `--release <version> --prepackage` requires all selected implementation gates and the writing route decision if applicable. The writing register also has a ROUTE-FINAL row, which may still be Open in this mode. After package qualification, `--release <version> --candidate` requires every selected row, including ROUTE-FINAL for writing, with the final manifest and receipts bound to the actual candidate and its packages. Run this check before publication, consuming the retained tested artifacts or verifying byte identity with them. A new build with changed tested inputs requires the affected checks. The no-argument check still validates 1.0.
11. **CI and test membership.** WP-R3 adds `&FullyQualifiedName!~Cab` to the macOS excluding filter and `|FullyQualifiedName~Cab` to its selecting complement. Linux's full Core run stays intact. Keep the archive and ordinary population floors of 100 and 1,000. Each macOS job checks its own TRX against the §1.3 inventory in `TESTS.md`, using the complementary, case-insensitive name filters and the full class, method and expected theory variant. Require each case in its assigned partition and reject a CAB-selected case in the complementary job. Each package adds its cases, and WP-R7 and WP-X2 reconcile the inventory. Required ordinary cases must pass on their applicable CI systems. Required opt-in cases must pass in their designated native qualification lanes; optional observations confer no gate credit. Check a missing method and a missing theory row at unchanged aggregate counts.
12. **`docs/validation/archive-writing/PACKAGE_ROUTE_TESTS.md`** (WP-X1): add the section "CAB" with the sentence
    "On each approved route the installed or unpacked package creates a cabinet with Pack, adds and deletes a file, then tests it. The mounted AppImage refuses with the existing route reason. Any unlisted CAB route refuses. The macOS launcher records its own results." Add one result row per package and lane; §9 binds them to the tested payloads.
13. **`docs/validation/archive-writing/FUZZ_CAMPAIGN_SETUP.md`**: each family is added to the list of families with
    its targets (§7.4) by the package that runs its campaign: "CAB read" by WP-R7, "embedded
    cabinets" by WP-E2, "signature check" by WP-S1, "CAB write" by WP-W9. WP-R7 also adds the sentence "A CAB campaign's seal
    also records the reach counters of the CAB plan's §7.4; a seal with a counter below 1,000 does not meet its
    floor."

## 9. Validation ledger

The ledger is `docs/validation/cab-archive/IMPLEMENTATION_STATUS.md`. WP-0A creates it with the rows below, and its
own baseline check (§10.4 step 3) is the first entry: a seam of §2.4 that differs is written into the `Note` of
WP-0A's row. A row's status is set only by its package or gate owner. Where a requirement row names several packages, the owner is
the last of them in the order of §8; an earlier package adds its test classes and evidence to the row and leaves
the status alone. The session that receives an answer of the owner to an open question writes the answer and its
date into the question's row. Unblock dependent rows only after their technical and provenance prerequisites are documented. Only an explicit change of scope can remove a required feature. In particular an answer to OQ-1 cannot clear CABQ-source; the owner's decision of 1 December 2026 is such a change of scope: it removed Quantum decoding.

**Release evidence binding (WP-X1/X4).** The existing release tool's longest-prefix test in `ArchiveReleaseManifest/Program.cs` establishes that a file was supplied under a route ID. Validate exactly one `AWQ-<platform>/r2` JSON bundle for **each of the three existing runtime/filesystem routes** carrying the ten shipped formats. At WP-X4 also validate exactly one `AWQ-<platform>/cab` bundle for each CAB route the owner approved. Approval only on Windows still requires all three requalification bundles plus the Windows CAB bundle. Keep the edit-storage checks.

Each bundle supplies `schema` (`filecat-cab-route/1` or `filecat-archive-requal/1`), `id`, `rid`, `fileSystem`, `candidateCommit`, and `receipts[]` with a unique `caseId`, `testedCommit`, `file` (sibling basename), `sha256` and `result`. Reject missing, duplicate or wrong route, filesystem, case, revision or hash. Pass the bundle as the manifest evidence file. Store the receipts as siblings with it in the archived evidence packet; its hash binds all their content hashes. The pin test's top-level count excludes these siblings. Open each receipt, verify its bytes and parse its results. For the route require the native job suite, platform interop, scale and budget results of WP-W10, plus production composition, package/refusal lanes and payload identities for that platform. For requalification require the ten format suites, shared/affected fuzz seals and package lanes of WP-X1. The xUnit evidence is the role-specific `filecat-cab-test-run/1` receipt of `TESTS.md` §1.3, checked against its inventory and required selection. A renamed package summary or a focused run cannot establish a full suite. Verify the expected cases of `TESTS.md` §§2.29–2.30 and §7, each fuzz seal's hours and reach, and every required extraction cell. Match a final package receipt to the candidate package entry by RID, kind and package SHA-256, and its worker to the digest of the worker in those packaged bytes (or a verified extraction inventory bound to that package digest). Compare the dated approval's complete route set with the build. The release manifest is an output of these checks.

WP-X1 supplies the bundle checker and retains the pre-list manifest under `AWQ-manifest/r2`. For this run, `ArchiveReleaseManifest --cab-prelist` accepts only a build with zero listed CAB routes. It applies the existing route/edit checks and separately checks the three `/r2` bundles and the three proposed `/cab` bundles against the qualification-only lanes. Receipt IDs for these proposed routes cannot stand in for the existing routes' own evidence. The original no-flag behavior continues on an unlisted build. WP-X4 integrates the same checker into normal manifest generation for a build with any approved CAB routes, using production receipts and the dated approval. Its candidate wrapper names the final clean commit. Earlier receipts are reusable only with the §8 input-equivalence check recorded per condition. Production route, package and final suite receipts always name the actual release candidate. WP-X4 records `AWQ-manifest/final` and its SHA-256 in ROUTE-FINAL. Neither manifest is an input to itself. An extra branch or a later release repeating an affected check attaches the successor receipt before shipping. Tests include an arbitrary file under the correct ID, a nested-only ID, a receipt for another platform or commit, a changed payload, a missing/skipped required case, and approval of one of three routes with a missing or invalid `/r2` for an unapproved CAB platform.

**Row IDs.** A requirement row has the ID of its row in `TESTS.md` §11. A package row has the package's ID. A gate
has one row for each of its conditions, with the gate's ID and the condition's letter (`G-READ (a)`); the LZX gates
and G-REQUAL have one row each. The route rows are `ROUTE-win-x64`, `ROUTE-linux-x64` and `ROUTE-osx-arm64`, one
for each platform's evidence, `ROUTE-DECISION` for the owner and `ROUTE-FINAL` for the post-approval production check. The question rows are `OQ-1` to `OQ-9`.

**Columns:** `ID` | `Kind` (requirement, package, gate condition, route, question) | `Package` (the owner of the row) |
`Tests` (the test classes or the measurement) | `Evidence` (the evidence ID, the file and its SHA-256, the commit) |
`Status` | `Note`.

**Status values:** Planned (not yet shown); Passed (shown by the evidence cited); Failed (attempted and not met, or
stopped; the note says why); Blocked (cannot start; the note names what it waits for); Not applicable (removed by an
owner decision; the note cites it). A package row is Passed when its "Done when" holds. A gate is Passed when every
one of its condition rows is Passed.

| Rows | Owner | Initial status | Evidence expected |
|---|---|---|---|
| One row per requirement of `TESTS.md` §11, with the package, tests and evidence ID listed there | The package named | Planned; the Quantum requirements Removed (OQ-1, 1 December 2026) | As listed in `TESTS.md` §11 |
| WP-0A to WP-X4, one row each (34 rows, in the order of §8) | The package | Planned; WP-Q1 and WP-Q2 Removed (OQ-1, 1 December 2026) | Commit, test run record with its SHA-256 |
| G-READ (a) to (e) | WP-R7 | Planned | `CABR-fuzz` (campaign seal with reach counters), `CABR-win-x64`, `CABR-linux-x64`, `CABR-osx-arm64` (fixture and suite runs), `CABR-interop` (corpus R report), `CABR-review` |
| G-QTM (a) to (d) | The owner | Removed (OQ-1, 1 December 2026) | The dated decision record |
| G-EMB (a) to (d) | WP-E2 | Planned | `CABE-tests`, `CABE-readonly`, `CABE-fuzz`, `CABE-review` |
| G-SIG (a) to (d) | WP-S1 | Planned | `CABS-windows`, `CABS-faults`, `CABS-fuzz`, `CABS-review` |
| G-LZX-1 to G-LZX-5 | WP-L5 | Planned | `CABL-G1` to `CABL-G5`: the benchmark's report with both sides' payload bytes per window and per file, the cabinet lengths, the speeds and memory, the tool versions and hashes |
| G-WRITE (a) to (f) | WP-W9, WP-W10, WP-X1 (the shared campaign), WP-X3 | Planned | `CABW-fuzz`, `CABW-fuzz-shared`, `CABW-interop`, `CABW-scale`, `CABW-budgets`, `CABW-suites`, `CABW-review` |
| G-REQUAL | WP-X1 | Planned | `AWQ-win-x64-NTFS/r2`, `AWQ-linux-x64-ext4/r2`, `AWQ-osx-arm64-apfs/r2` (each: the commit, the ten formats' regression runs and fuzz seals for that platform), `AWQ-packages/r2` (the package-lane records), `AWQ-manifest/r2` (the retained manifest of the integrated pre-list build) |
| Route qualification | WP-W10 | Planned | `AWQ-win-x64-NTFS/cab`, `AWQ-linux-x64-ext4/cab`, `AWQ-osx-arm64-apfs/cab`: for each platform the commit, the run of `CabNativeJobTests` on that platform's backend, the rows of matrix W run on it, and the scale and budget measurements, each with its SHA-256 |
| Route decision | The owner, recorded by WP-X4 | Planned | `ROUTE_DECISION.md` with the owner's line |
| ROUTE-FINAL | WP-X4 | Planned | Final route and refusal checks, role-specific package and full-suite receipts, refreshed affected conditions, and `AWQ-manifest/final` with the final candidate commit and SHA-256 |
| OQ-1 to OQ-9 | The owner | Planned, except OQ-6 selected on 28 November 2026 by the owner's delegated planning choice and OQ-1 answered on 1 December 2026 (Quantum dropped) | The answer and its date |

The Quantum gate and its `CABQ-*` receipts were removed with OQ-1 on 1 December 2026.

Requirement tracing (each requirement of the planning prompt's §1 and §8 to its package, test class and evidence) is
the table in `TESTS.md` §11; its rows are the requirement rows of the ledger.

## 10. Risks, open questions, definition of done, launcher

### 10.1 Risks

| ID | Risk | Handling |
|---|---|---|
| R-1 | The LZX size gates leave a small margin: a cost-based prototype is within a fraction of a percent of `makecab` in either direction (EX11-3, EX11-4), and it was not run on the code, compressed, repetitive and sparse corpus items | The production design goes further than the prototype in every direction that the measurements favor (`CODECS.md` §5.13). WP-L5 tries the exact production configurations in the ordered schedule of `CODECS.md` §5.10. Failure is a stop for a plan revision; writing does not ship without LZX (OD-1) |
| R-2 | The encoder's speed in managed code is unmeasured | Gates G-LZX-4 and G-LZX-5, for the whole corpus and for each kind of input; the processor allowance assumes half the gate speed; CAB-OP-10 refuses work that cannot fit |
| R-3 | The corpus item C3 was reproduced on one machine only | The hash is pinned and checked; a mismatch stops WP-L0 before any encoder code exists |
| R-4 | S-QTM, the only found CAB Quantum decoder description, states no terms, and the decoder's arithmetic restates its listing | Closed: the owner's decision of 1 December 2026 dropped Quantum decoding (OQ-1); no FileCat code or test uses S-QTM |
| R-5 | Two shared wire contracts change (§5.9) | The changes are additive and inert for the ten formats; WP-X1 re-qualifies them before any CAB route is listed |
| R-6 | Real Quantum cabinets from the original compressor were not available; fixtures come from FileCat's own test encoder, confirmed by Windows' decoder | Closed with OQ-1 (1 December 2026): FileCat decodes no Quantum, so no such fixtures are needed |
| R-7 | Windows' trust API may behave differently on other Windows versions, and FileCat relies on its answer | G-SIG runs on the Windows test machine; every failure path ends in "not checked"; the check runs in a one-shot process that never loads Shell handlers; no text claims more than "accepted by Windows, revocation not checked". If the file itself subverts Windows' own verifier, FileCat reports what that verifier says, as every other program does |
| R-8 | A cabinet that an `.msi` pins by signature or hash stops installing after a change | Disclosed in the signed-cabinet warning and in the release text (CAB-REL-03); FileCat cannot detect the dependency from the cabinet |
| R-9 | Re-encoding at level 3 is slow for large LZX CAB folders | The job's review states the size and the time allowance before the work starts whenever the allowance is a minute or more (CAB-RV-06); jobs are cancellable; CAB-OP-10 |
| R-10 | File names stored without a UTF-8 mark by a Windows set to another language are shown, and extracted, with wrong characters | Note CAB-N-03 says so; the stored bytes are never changed unless the user renames; OQ-8 offers a per-cabinet choice of reading |
| R-11 | A stage branch drifts from `main` while the project moves on | `main` is merged into the stage branch before each package and before gate evidence; the merge of a stage runs the whole CI matrix |

### 10.2 Open questions for the owner

The plan is written for each default. Each alternative's complete delta is given here.

| ID | Question | Default in this plan | Alternative and its delta |
|---|---|---|---|
| OQ-1 | Which rights-cleared grant or independently derived specification can be documented for Quantum? | **Answered on 1 December 2026.** The owner: "I do not have any better sources, you do the research and adjust youself. if quantum compression method cannot be done even after deeper research, drop it". The further research (`docs/validation/cab-archive/QUANTUM_SCOPE_DECISION_20261201.md`) found no grant and no admissible specification with vectors, so Quantum decoding is removed: WP-Q1, WP-Q2 and G-QTM are out of scope, OD-8 no longer includes Quantum, and listing, CAB-E-QTM-NONE and CAB-RO-18 stay | A later version could add Quantum only with a new source record that meets `SOURCES.md` §5 and a new plan revision |
| OQ-2 | Should extraction on Windows apply a cabinet's read-only, hidden and system attributes to the extracted files? | No (D-R11) | Yes: `MemberInfo` gains `int? DosAttributes`; `ArchiveIndex` passes it into `EntryData.Attributes`; `StreamTransferExecutor.CopyItem` applies bits 0x01, 0x02, 0x04 through the open handle after the time is set, on Windows only, for sources whose provider reports them; the extraction confirmation gains the line "{count} of the files are marked hidden or system in the cabinet and will be hidden after extraction." when such files are among the sources; CAB-P-03 loses its sentence "Windows' own tools restore them; FileCat's extraction does not."; one test class `CabExtractionAttributesTests`. This is a change to the shared extraction executor and adds its regression tests to WP-R3 |
| OQ-3 | At which level should a change re-encode an LZX CAB folder? | Level 3 (D-W07) | Level 2: `WriteProfiles[Cab]` becomes `ForCab(Preserve, level: 2)`; the validation table of §5.5.1 allows `Preserve` with level 2 instead of 3; `ExtraCpu` uses C-LZX-CPU-NORMAL for re-encoded bytes; the texts stay as they are (none names the level of a re-encode); G-LZX-5 still applies to the Normal solid-corpus aggregate at each window. It gives no upper bound on growth of a particular changed cabinet or folder |
| OQ-4 | Which releases carry the stages? | 1.1.0 for stage 1 and for each extra whose gate is passed by its candidate cut, 1.2.0 for stage 3 (§1) | Update the release folder, the selected stage/gate and version pins in both validators' CI invocations, and the release text together (§8.5 items 6 and 10) |
| OQ-5 | Should saving the edited member to a new, separate file also show an informational confirmation when its originating cabinet carries a signature? | Recommend CAB-RV-09 after successful no-replace publication. §5.8.1 protects existing destinations on either answer. The choice is still open. | Before `CaptureSaveCopy`, if `CabSignatureLocator` finds a signature on the originating cabinet's held header, show `Dialogs.ConfirmAsync("Save a copy from a signed cabinet?", "This saves your edited file on its own. The saved file is not covered by the cabinet's signature.", "Save copy")`. Cancel ends the save. When the source is unavailable its signature state is unknown. Saving the separate file still requires a fresh destination. No answer changes OD-3 for jobs that change a signed cabinet. |
| OQ-6 | May FileCat use a test-only Quantum encoder after source clearance? **Moot since OQ-1 removed Quantum (1 December 2026).** **Selected yes on 28 November 2026 under the owner's request to decide what can be settled during planning.** | Build a FileCat-owned encoder in tests only, from a source-cleared specification. It never enters the product. Its fixtures need known input bytes, pinned independent FDI outputs and the match, reorder, cross-block and window coverage of `TESTS.md` §3.4. This policy resolves the fixture-route choice, not CABQ-source or the fixture evidence | A later explicit change to no test encoder would require owner-controlled or permission-cleared, redistributable seeds with known plain bytes and independent FDI records covering the same events and windows. Keep the four reach floors and full 24 CPU-hours; six vectors or an optional machine-local lane alone cannot pass G-QTM |
| OQ-7 | OD-2 names "x86 code built from this repository" for the corpus. FileCat builds no 32-bit code; the plan uses the x64 ReadyToRun image of `FileCat.Core.dll` (C3, D-C08). Is that the intended item? | Yes | If 32-bit code is required, use the separately frozen C7 `code-x86.bin` per `CODECS.md` §7.2 and the seven-item measurements of §7.3. While the answer is outstanding, WP-L0 freezes C7 as a contingency without changing the six-item default. If C7 cannot be pinned, record the owner's interpretation before any encoder work starts. The ledger distinguishes the active scope and the frozen contingency; no subsequent answer can retroactively freeze an input after tuning |
| OQ-8 | Should the user be able to choose how file names without a UTF-8 mark are read (a cabinet made on a Windows set to Czech stores them in code page 1250, and FileCat's fixed Western European reading shows and extracts them with wrong characters)? | No (D-R03): one fixed reading; note CAB-N-03 explains it | Yes, for reading only. The session text of a cabinet becomes `Cab` or `Cab;names=<n>` with n one of 874 and 1250 to 1258; `ArchiveFormats.KindOf` accepts that suffix for `Cab` alone, and `CabReader.Open` gets the number. `CabNames.Decode` gains a parameter with the 128 characters for bytes 0x80 to 0xFF; Core carries the ten tables as constants, each captured from Windows' own conversion as in EX14-9 and pinned by a test. A new command "Cabinet name encoding…" (no key; available when the panel shows a cabinet) lists the choices and navigates the tab to the same path with the chosen session text. A cabinet opened with a reading other than 1252 is read-only, with the new text "This cabinet is shown with another reading of its file names. Open it with the Western European reading to change it.", because the strict catalog and the workers identify files by the 1252 reading. CAB-N-03 gains the sentence "Use the command “Cabinet name encoding…” to read them in another encoding." Tests: `CabNamesCodePageTests`, `CabNameEncodingCommandTests`. Carry that exact choice in persisted locations, parent navigation and every cache key that identifies a listing, capability or refusal. Reject malformed or unsupported `Cab;names=` in a restored session without falling back to default write access; use a fresh session to change readings. Test two tabs on the same cabinet with byte 0xD8 (Ř in 1250, Ø in 1252), reopening, write refusal including direct jobs, and UTF-8-flagged names unaffected. The proposed choices cover only the named single-byte pages. The work is one more package in stage 1 after WP-R3 |
| OQ-9 | The prompt's default says that a replaced file takes the new file's attributes. For an edit commit (F4) the new file is FileCat's own working copy. Which attributes should the edited file get? | The old entry's read-only, hidden and system bits, with the archive bit set (D-W10) | The working copy's, like any replacement: the CAB edit projection in §5.9.1 passes the observed `DosAttributes` on both supported edit stores; the column "Replaced file whose input has none" of `FORMAT.md` A.6 and its test are removed |

### 10.3 Definition of done

Stage 1 is done when gate G-READ is Passed in the ledger, the stage-1 documents of §8.5 are committed and `cab/read`
is merged. Each extra is done when its gate is Passed and its branch is merged. Stage 3 is done when G-LZX-1 to
G-LZX-5, G-WRITE and G-REQUAL are Passed, the owner's route decision is recorded, the routes that the decision lists
are in `ArchiveWriteRoutes.Qualified`, ROUTE-FINAL is Passed with `AWQ-manifest/final`, and `cab/write` is merged. At every
point: no test of the ten shipped formats is weakened, removed or skipped; no route is listed without the owner's
recorded decision; no file that FileCat did not make is in the repository; every fixture has its provenance record;
`main` holds no part of a stage whose gate is not Passed.

### 10.4 Launcher prompt for the implementing agent

> You are implementing FileCat's CAB support. Work in the FileCat repository, unelevated; if a step needs elevation,
> stop and say so.
>
> 1. Read `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md` and every file in `docs/design/cab/` completely.
>    Read the repository's own instructions for building and testing and the conventions at the start of the plan's
>    §8 (branches, pull requests, commits, processes, machines). The plan is the specification: where it says how
>    something works, build exactly that. If it cannot be built as written, that is a stop condition, not a design
>    choice for you.
> 2. Sources: use only the sources listed in `docs/design/cab/SOURCES.md`. Never open the source code of libmspack,
>    cabextract, Wine, ReactOS, 7-Zip, p7zip, gcab, msitools, libmsi, libgsf, chmlib, Ms-Compress, wimlib,
>    osslsigncode, XADMaster or compcol, and never reuse or imitate the code in `src/FileCat.Archives.Rar15` or
>    `tests/FileCat.Core.Tests/Rar15TestEncoder.cs`. Tools such as bsdtar and 7-Zip are test oracles only, run as
>    black boxes.
> 3. Revalidate the baseline: start from the current `main`, and confirm each row of the plan's §2.4 against the
>    code: the named member exists and behaves as "Today" says. A moved line is not a difference. Record real
>    differences in the ledger. A row that no longer matches is a stop condition for the packages that depend on it.
> 4. Take the next eligible package of §8: the first one in the order of §8 whose dependencies are Passed in the
>    ledger and whose own status is Planned. Never start a package whose status is Blocked or Removed: WP-Q1 and
>    WP-Q2 were removed with OQ-1 on 1 December 2026. WP-0A, WP-L0 and WP-F1 come first in §8 dependency order. Do one package per session.
>    Packages that do not depend on one another can run in separate sessions at the same time, each on its own
>    branch (the stage-1 packages, the LZX packages and WP-W1 to WP-W3 do not depend on one another beyond §8's
>    columns); use the machines and CI lanes the owner allows for that.
> 5. For each package, use the foundation or stage base with the dependencies and CI required by §8; implement its scope; write the tests `TESTS.md`
>    lists under its ID; run them and the suites the package names; keep the evidence that passed (the run record
>    and its SHA-256) under `docs/validation/cab-archive/`; update the package's ledger rows; commit only your own
>    files; open the pull request into the stage branch and merge it when CI is green. Do not change a gate, a
>    constant outside its stated range, a refusal, or a text ID.
> 6. Never copy a file you did not make into the repository. Build fixtures by the recipes in `TESTS.md` §3 and record
>    each one as that section says.
> 7. Never add a row to `ArchiveWriteRoutes.Qualified` without the owner's decision recorded in
>    `docs/validation/cab-archive/ROUTE_DECISION.md` and cited in the ledger.
> 8. The last package of a stage or extra runs one independent implementation review of it with a reviewer that has
>    not seen your reasoning; resolve its actionable findings; verify the fixes in one follow-up review limited to
>    those findings and the changes they required. Record any remaining High or Medium finding and stop.
> 9. The merge requires the stage's qualifying conditions, CI and owner decisions as detailed in §8. Merge the reader before an extra or writing, and `cab/write` only after WP-X4's production checks. Record the resulting merge separately. Refresh affected evidence when the tested tree or package inputs change.
> 10. Stop at a stop condition, or when the scope is done. Report: the packages Passed, the gates Passed with their
>     evidence, anything Failed or Blocked and why, and the questions that need the owner.

## 11. Review dispositions

The following are historical planning dispositions. The later Astra review and its corrections in §§1–10 and the appendices supersede conflicting conclusions here, including the decoder-restart, checksum, set, trust and validation dispositions. See `FILECAT_CAB_ARCHIVE_ASTRA_REVIEW.md`.

The two kinds of review that the planning prompt asks for were run once each, with fresh reviewers, and not repeated
beyond its rounds. A finding is named here by its review and its subject; the reviewers' reports were working papers
and are not part of the repository.

### 11.1 Independent review (one round)

Five reviewers read the complete draft. Each was given the plan, the appendices, the repository's code and the source
rules of `SOURCES.md` §1, and none of the planning conclusions. The first three angles are the ones the planning
prompt names; the last two were added.

| Review | Angle | Findings | High | Medium | Low |
|---|---|---|---|---|---|
| R1 | Format and codec correctness, with source provenance | 27 | 3 | 17 | 7 |
| R2 | Hostile input, the worker boundary and publication | 26 | 5 | 13 | 8 |
| R3 | User experience, integration and tests | 32 | 6 | 19 | 7 |
| R4 | Every statement of the plan about the code, checked against the code | 45 | 9 | 22 | 14 |
| R5 | Consistency of identifiers, numbers and rules that are stated in more than one place | 61 | 14 | 37 | 10 |

All 191 findings were resolved in the documents: 181 as the reviewer asked or by a redesign that removes the cause,
and ten differently or in part (second table). Where a finding questioned how Windows' own decoder behaves, a
black-box probe settled it; the fifteen probes are EX14-1 to EX14-15 in `EXPERIMENTS.md`.

| Subject | What the reviews found | Resolution |
|---|---|---|
| Signed-cabinet warning | The planned guard missed F5 and F6 and had to run before a job existed (R2, R3, R4) | A question of the job itself, asked after the cabinet's facts are read and bound to the reviewed catalog revision (§5.8.1); Save copy became OQ-5 |
| Notes of a listing | Notes reached every consumer as read problems, and the banner showed one of them (R3, R4) | The notes channel of D-R16 (§5.2.4): notes for the cabinet's root only, kept by the panel alone; three texts stay warnings |
| Sets | "The whole set" was claimed with cabinets missing; the walk had no bound, no cancellation and no stated way to open a neighbour; Find and Unpack skipped a cabinet on its own header's word (R2, R3, R4) | D-R09 and `FORMAT.md` A.8: the walk back, forward and the confirmation, the three set budgets, the positional check of continued entries (EX14-15), `OpenSharedNoFollow` |
| Work without a bound | The listing walked block headers without a limit; files in descending order restarted the decoder each time; embedded discovery was bounded per candidate only (R2) | The run pre-check `CabRules.DamagedRuns` (CAB-E-RUN), the decoded-folder cache (C-CAB-FOLDER-CACHE), `HostBudget` with three totals (§7.1) |
| LZX encoder | The parser could choose a repeat offset that the emitter would not write; the repeat offsets in an uncompressed block's header were undefined; that block's bytes were gone when it was written; the frame guard, the parser's length limit, the largest offset and the tunable ranges each left an invalid stream possible (R1) | `CODECS.md` §5 rewritten: tokens store the parser's choice, the parse-state chain, step F, the data buffer H, offsets up to W − 4, the range constraints, the package-merge pseudocode with worked examples (EX14-11) |
| Decoder rules | A wrong reading of one vector; incomplete offset checks; "word boundary" without an origin; block size 0; statements about Windows' decoder that no experiment contained (R1, R2) | `CODECS.md` §3 and §4 with EX14-1 to EX14-8, EX14-13 and EX14-14; eight vectors recomputed |
| Change rules | A CAB folder without data could be published beside others; reserve bytes were invented; the header flags contradicted the reserve policy (R1, R2) | §4.6 rewritten: three classes, one new CAB folder per job, rules 7 and 8, renames only where a reserve exists (CAB-OP-06) |
| `setID` | Defined in a circle, so the expected manifest could not be computed (R1, R2) | Taken from the output manifest's content digest (`FORMAT.md` A.2) |
| Empty directories | No mechanism: every captured directory is a committed input; the result of a move was worded as a failure (R2, R3, R4) | `OmittedDirectoryIds`, `keptByDesign` in the source removal, CAB-RV-02 and CAB-RV-02m before the work, CAB-RV-13 and CAB-RV-14 after it (§5.8.1) |
| Attributes | An edit commit could not be told apart from an overwrite; four call sites were not listed (R2, R4) | `DosAttributes` captured on every platform, `IArchiveOwnedEditInput` without them (§5.9.1, `FORMAT.md` A.6); OQ-9 |
| Verification | It did not prove that the blocks FileCat encoded carry checksums (R2) | The witness also counts blocks without a checksum (§5.6); CAB-V-01, CAB-V-02 |
| Wording of refusals | Wording "by elimination" named the wrong cause; three refusals of the planner got another refusal's text; the hook was placed at call sites that do not exist (R2, R3, R4) | §5.8.3: `CabRules.ExplainRefusal` at the two assessment call sites, the planner's texts attached to its exceptions |
| Budgets of writing | The processor and size allowances did not match the encoder's worst case, and the limits appeared only after every input was read (R2, R3) | D-W15 and §7.2; per-input speed gates G-LZX-4 and G-LZX-5; one reusable encoder; the facts preview refuses before the question |
| Fuzzing | The CPU-hour floors could be met without reaching a decoder's inner loops (R2) | Reach counters with C-FUZZ-REACH and generating targets (§7.4) |
| Signature display | "Valid" said more than the check proves; the answer came from the process that loads Shell handlers; a slow check turned Shell pictures off; states were missing or contradicted one another (R2, R3, R4) | D-S02, D-S04 and `EMBEDDED_AND_SIGNATURES.md` §3.3 to §3.5: a one-shot process, the signature area bound by its hash, a text for every state, none of which says "valid" |
| Lines of the review | The cost, checksum and directory lines could not appear before the job proceeds (R3, R4) | `review.CabFacts` runs before the question; the part CAB-RV-11 (§5.8.1) |
| Test results | A Test could end as "Completed" although nothing was tested (R3) | The executor counts files and cabinets and sets a summary (CAB-T-20, CAB-T-21); a later cabinet tested alone ends with a warning (§5.2.8, D-R13) |
| Member details | Method, CAB folder and attributes had no visible place in an archive panel (R3) | A selectable Details column for every panel (§5.2.4, seam N2); the text uses words |
| Quantum provenance | The only found CAB Quantum decoder description states no terms, and the decoder restates its listing (R1) | OQ-1; the earlier owner-only disposition was superseded by the grant or independent-source requirement in `SOURCES.md` §5. Closed on 1 December 2026: the owner dropped Quantum |
| Statements about the code | 45 statements were wrong, incomplete or named a seam as needing no change (R4) | §2.4 rewritten with one row per seam; ten seams added (N1 to N10); checked again at the finalization commit (§2.1) |
| Consistency | Identifiers used twice or never defined, numbers that differed between documents, rules stated twice in different words (R5) | One definition per identifier and constant; every constant of the text is in §6 and used; identifiers and constants were checked by script across the eight documents |

Findings resolved differently, or in part:

| Finding | What the reviewer asked for | What the plan does, and why |
|---|---|---|
| R2, Windows' answer is not bound to the fields shown | The helper returns the hash of the signer certificate from Windows' verified state | The verifier holds the file without write sharing, hashes the signature area again and compares it with the hash of the bytes the details view parsed, and no text says that Windows verified the fields shown (`EMBEDDED_AND_SIGNATURES.md` §3.3, §3.4). Astra review supersedes this argument: a signature-area hash alone does not bind the content; use the original-source lease in §5.4 |
| R2, decoder restarts | A restart budget per CAB folder and a cancellation token through `OpenFor` | A decoded-folder cache of 16 MiB serves any order without a restart; a larger CAB folder keeps a forward cursor and the limits that every solid format already has. A token through `OpenFor` is a change to all formats' read path and is not part of this plan |
| R2, the size refusal | Refuse only on the real length | CAB-OP-04 stays a refusal on the worst-case bound, before any input is read, and its text says so (D-W15). The real length exists only after the encoding, when hours of work can already be lost |
| R3, attributes in the Attr column and a spoken variant | Fill the shared Attr column for archives; a second, spoken text | The Details text carries the attributes as words, and one text serves sight and speech. `EntryData.Attributes` stays empty for a cabinet's rows, because it is the channel through which an extraction would apply them (D-R11, OQ-2) |
| R3, lines before F8 and F2 | Show the cost lines inside the delete and rename confirmations | One question of the job (CAB-RV-11) serves every operation and is bound to the catalog revision the job then works on. Lines inside the two confirmations would be a second mechanism, computed before the job exists |
| R3, a later cabinet of a set | Redirect the navigation to the first cabinet | The panel stays at the cabinet the user opened; a later cabinet lists nothing, and its note CAB-N-08 names the cabinet that lists the set (D-R09). One rule then holds for the panel, Find, Unpack and Test, and each of them meets every file once. The rest of the finding was adopted: the note's wording, and Unpack shows it as a notice |
| R3, an `.exe` inside an archive | Add a hint to the shared "cannot be entered" message | Not changed: the message is shared by every kind of file inside an archive, and the search inside programs and packages is limited to files on disk (D-E04). The other four parts of the finding were adopted (CAB-H-01, CAB-H-02, CAB-H-03, CAB-H-07, CAB-H-08) |
| R3, the banner is not announced | Make the banner a live region | Notes join the spoken description of an empty listing, which is where a user would otherwise hear "Empty location" (§5.2.4). The banner's own announcement is shared by all providers and is left to a change of its own |
| R3, the check blocks other programs | Full sharing during the check and a "checking" placeholder | Sharing without writers is kept for the length of the check, because it is what binds the answer to the bytes (D-S02); the report appears once, complete, within C-SIG-TIMEOUT. The other part of the finding was adopted: the viewer opens the details by itself for a cabinet |
| R5, one text for two rule names | A text per rule name | CAB-RO-05 stays one text: the user's situation and next step are the same (§4.5) |

### 11.2 Reconciling the test appendix

`TESTS.md` was written against the draft that the independent review then changed. Two editors, each with one half
of the appendix and without the planning conclusions, brought it in line with the finalized plan in two passes. They
changed only the appendix and reported what they could not test as written: 70 items about the plan and the other
appendices (two places that disagreed, a member or a value that was missing, a statement no test could check). All
70 were resolved in the documents; none was left open. The ones that changed the design:

| Subject | What the editors found | Resolution |
|---|---|---|
| Size of a raw CAB folder | The planner, a pure function of the assessment, had no source for the length of a CAB folder it copies | The witness carries `RunBytes`, bounded by the source length (§5.6, §5.9.2) |
| Source passes | The worker and the strict catalog would each have hashed the file, which used the read budget exactly | The catalog takes the hash from its caller; the transform budget is five passes; reads go through one buffer of the proxy's frame size (§5.7, §7.2) |
| Directories that are not stored | Two definitions, which differed when the cabinet already held a file below the name, and a count taken before conflicts were resolved | The planner's definition is the only one; the question takes its numbers from the planner's facts (§5.5.2, §5.8.1) |
| Directories that vanish | Every folder rename would have counted | The review computes them and leaves out the folders the request names (§5.8.1) |
| Refusals of the planner | Two orders; a processor-time refusal that could meet a stored or MSZIP job; a text that promised a delete the rules refuse | One order, rule 2 first; CAB-OP-10 only for jobs that encode LZX; CAB-OP-06 reworded (§4.5, §4.6, §7.2) |
| Worked limits | Two block counts were one too low, and the level-3 limit ignored the member term | §7.2 gives the limits with the bytes of header and tables they allow |
| Testability | The host reader and the trust check could be tested only with real files and processes; the frame guard had no input that triggers it with the final parser; the fuzz harness could not implement two internal interfaces | The file seam for the host reader; `ITrustHelper`, `SignatureTrustAnswer` and `CabInspector.TrustStatus`; the encoder's test parsers and `FrameGuardCount`; row N11 (§5.3, §5.4, §7.4; `CODECS.md` §5.1, §5.9) |
| Reasons of an incomplete set | Ten texts without a rule; two that the resolver cannot tell apart | Eight reasons with one lookup rule and a priority (`FORMAT.md` A.8); five reasons of their own for a cabinet beside a package |
| Wording and logs | The function that words a refused cabinet was called at two of three places and returned no place for the log line | `ArchiveWriteMessages.ExplainCabRefusal` at the three source assessments; "the place a finding names" (§4.5, §5.8.3) |
| Quantum vectors | The refusal for a match that passes its block and the model constants could be tested only with the test encoder | EX15: vectors 4 to 6 and a refusal vector, each checked against Windows. Withdrawn with Quantum decoding on 1 December 2026 (OQ-1) |
| Names and sizes in texts | The formatters the texts named live in the App, which Core and the provider cannot call | `CabTexts.ShortName`, and the placeholders of the type `size` in the catalogs; names are escaped where the App shows the text (`UI_TEXT.md` §1) |
