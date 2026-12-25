# CAB route evidence packets

`FileCat.ArchiveReleaseManifest --cab-prelist` checks the integrated qualification candidate before any CAB writing route is listed. It requires one `filecat-archive-requal/1` bundle at each existing `AWQ-<platform>/r2` ID and one `filecat-cab-route/1` bundle at each proposed `AWQ-<platform>/cab` ID. All six are required even if a later owner decision lists fewer CAB routes. The ordinary no-flag manifest path remains available on an unlisted build. Like the final generation, the pre-list mode names its candidate as what was qualified, so it runs on a clean checkout, without `--allow-dirty`, with a tool built there clean ([the candidate's binding](#the-candidates-binding)); `cabPrelist.cleanCheckout` records it.

Each bundle is a JSON file passed with `--evidence <id>=<file>`. Its fields are `schema`, `id`, `rid`, `fileSystem`, `candidateCommit`, and `receipts[]`. Each receipt entry has a unique `caseId`, `testedCommit`, `file` (a sibling basename), `sha256`, and `result: "passed"`. A receipt's SHA-256 is checked before it is parsed. A changed or missing sibling fails the manifest.

| Bundle | Required case IDs on every RID |
|---|---|
| `/r2` | `xunit-full`, `native-ten-formats`, `fuzz-shared`, `fuzz-affected`, and the platform's two package cases |
| `/cab` | `xunit-full`, `xunit-scale`, `xunit-budgets`, `native-jobs`, `interop-write`, `interop-cross`, `qualification-composition`, and the platform's two package cases |

The Windows package cases are `package-portable` and `package-installed`; Linux uses `package-deb` and `package-appimage-refusal`; macOS uses `package-app` and `package-launcher`. The launcher case uses the same `app` package as the app route; the refusal case uses the `appimage` package. The package SHA-256 and kind must match a package entry in the manifest. The package receipt names the packaged worker's SHA-256 (`workerSha256`) and that of the package's `FileCat.dll` the lane ran, installed or extracted (`appAssemblySha256`), and a verified extraction inventory bound to the package digest that names both: `packageSha256`, `workerSha256`, `workerPath` and `workerFile`, `appAssemblySha256`, `appAssemblyPath` (where the package holds it) and `appAssemblyFile` (the retained copy's file name), and `verification: "passed"`. The exact package, extracted worker and extracted `FileCat.dll` bytes must all be hash-checked sibling sources. The AppImage case has `routeOutcome: "refused"`; the other package cases have `routeOutcome: "passed"`.

The xUnit cases use `filecat-cab-test-run/1` receipts from `check-test-run.py`. The checker compares the inventory hash and the exact full or opt-in selection, requires all applicable ordinary case IDs and their passing outcomes, and refuses a focused receipt supplied as a full suite. `interop-write` uses the direct `filecat-cab-interop/1` report. `interop-cross` uses the `filecat-cab-interop-comparison/1` report and its five sibling source reports, including the two Windows cross-extractions. The checker recomputes the cabinet and cross-extraction byte comparisons from those source reports. The other cases use `filecat-cab-evidence/1`: `caseId`, `rid`, `testedCommit`, `result`, and `sources[]` with sibling `file` and `sha256`, plus the case-specific facts checked by `CabPrelist.cs`. Every source file is hash-checked.

The fuzz receipts list all eleven shared targets and the five affected legacy families: TAR, compressed streams, 7-Zip, RAR5, and ZIP. Each family must show at least 24 CPU-hours and each target at least two; the shared family must also show both reach counters at 1,000 or more. The route bundle cannot replace these with a single aggregate CPU number.
Each family CPU total must equal the sum of its target CPU totals.

A receipt from an earlier commit needs a per-case `inputEquivalence` reference in its bundle entry. That sibling `filecat-cab-input-equivalence/1` record names the case, tested commit, candidate commit, result, and the exact `git diff --name-only --no-renames` path list: a renamed file is listed under its old path and its new one, so an input moved to a permitted path still counts as changed (git's rename detection would list the new path alone). For every case, the checker permits validation prose, the 1.1.0 and 1.2.0 Markdown release registers, retained JSON and TRX files under `docs/validation/cab-archive/runs/`, the sealed trust replay `.tar.gz` files under the two `WP-S1-trust-replay-*/` directories, the exact seed and report archives under `WP-E2-structured-mac-913-20261130/` and `WP-W9-structured-mac-60be-20261130/`, the exact trust report archive under `WP-S1-structured-mac-913-20261130/`, the retained current-source determinism logs and Unix runner scripts there, the seed-parity evidence verifier, the release-manifest tool, and its own integration and release-register tests to differ. These are not inputs to the CAB test, package, fuzz or interoperability receipts. It also permits the Windows `bsdtar` selector in `CabInterop/Program.Extract.cs` for cases other than `interop-write` and `interop-cross`: that CLI is no input to the suites, packages, budgets or fuzz harnesses, while both interoperability reports must be rerun with the selected extractor. For the two fuzz cases only, it also permits the exact App-only source and test paths changed by the intervening main merge and CAB native-route test extension, plus `docs/CAPABILITIES.md`. The fuzz harness links Core, Archives and SharpCompress and compiles only Core test fixture helpers; none of those permitted App paths is an input to it. For the two interoperability cases, the checker also permits the two App-only native-route test files changed after the 11c matrix; `CabInterop` links Core and Archives and compiles Core test fixture helpers, never App tests. Any other product, test, fixture, package-builder, inventory, or fuzz-harness change requires the affected checks to be rerun. The receipt continues to name the commit and tree that actually ran.

This pre-list packet records qualification only. Production route listing, the dated owner decision, final package identity checks, and the normal-mode CAB binder belong to WP-X4: see [the final generation](#final-generation-wp-x4) below.

The two Windows CAB reader structured passes and their seed archive under
`G-READ-structured-win-913-20261130/` are retained validation evidence and
permitted as exact paths in the input-equivalence diff. The later 27-seed
trust corpus `.tar.gz` files under
`WP-S1-trust-replay-5175-20261130/`, the short-chain fuzz reproducer `.bin`
and focused-run `.log` files under
`WP-E2-host-reader-fuzz-finding-20261130/`, and the Linux determinism `.log`
under `WP-L4-determinism-linux-x64-c97/` are also retained validation
evidence. Their exact directory and suffix combinations are permitted in an
input-equivalence diff. The subsequent main-branch Linux UI font change in
`src/FileCat.App/Program.cs` and
`tests/FileCat.App.Tests/LinuxUiFontTests.cs` is permitted only for the two
fuzz cases, because the fuzz harness does not compile App or App.Tests. The
`CompoundFileReader` fix changes a fuzz input and is never permitted by that
exception; affected fuzz targets need a fresh candidate-bound run.
The subsequent main right-drag change adds
`src/FileCat.App/Controls/FileListControl.RightDrag.cs` and
`tests/FileCat.App.Tests/FileListSelectionTests.cs`; those exact App-only paths
are also permitted only for the two fuzz cases.

Candidate 8c59's structured-mutation lane evidence, the role-only `<group>-evidence.tar.gz` of each group under
`WP-X1-structured-win-x64-8c59/` and `WP-X1-structured-osx-arm64-8c59/` and the Windows second passes
`cab-read-`, `shared-` and `zip-pass2-evidence.tar.gz`, is retained validation evidence permitted as exact paths; the
rest of those records is JSON. So are the pre-list manifest's three edit check reports,
`AWQ-r2-8c59/edit-check-8c59-win.txt`, `-ubuntu.txt` and `-mac.txt`: the committed checker's verdicts on the
existing routes' edit archives, kept with the exact bytes the manifest binds.

Matrix W's cross extraction lists the members it found by ordinal name, while a writer's report keeps its plan's
order. The pre-list therefore compares member records as the matrix's own comparison does: sorted by ordinal name,
each name once in both lists, the same count, and every record (name, bytes, SHA-256) equal.

The mixed-candidate fuzz transport verifier, the structured-lane verifier,
the Windows corpus-replay runner and the transport verifier's regression test
are validation tools, not compiled
fuzz-image inputs. Their 30 November changes are also permitted by the pre-list
input-equivalence check. The structured-lane verifier now refuses a report
with any skipped oracle; its current-source Apple Silicon CAB write report
passed, and a modified report with one skipped oracle was rejected. The
transport verifier still reopens each historical transport and checks its own
tested commit; its separate equivalence declaration binds the exact intervening
Git diff and changed build-input blob IDs for independent review.
The Windows replay runner now requires a fresh scratch path, hides its worker
windows and returns a failing exit code if a target fails. A one-input
`cab-header` smoke replay passed; a replay with a missing harness DLL returned
exit code 1 and named the failed target. A run pointed at the existing smoke
work directory returned exit code 1 and preserved its completed result.

The test-only ZIP assessment seed now pins its two entry timestamps
([source and seed audit](WPX1_LEGACY_ZIP_SEED_FIX_20261201.md)).
`CabPrelist.cs` permits that exact `ZipTargets.cs` blob change only for cases
that do not build the fuzz harness: ordinary suites, native jobs,
interoperability, and package routes. Fuzz and qualification-composition
receipts from before the change need current-candidate evidence.

The [role redaction record](EVIDENCE_ROLE_REDACTION_20261201.md) maps original
and retained hashes for historical CAB evidence. The pre-list equivalence
rule permits the exact retained tar packets, standalone gzip packets, machine
descriptions, logs and invocation recipes named in `CabPrelist.cs`. Their
source inputs, test names, outcomes, seed payloads and report counters were
preserved. Future changes to product, harness, fixture or package inputs
still require the affected validation to run again.

The test-only `CabCompositionProbe` project and its lock file are also permitted
as validation-tool differences. It loads the actual App assembly and compares
qualification and production backend format sets. Its source is not compiled
into the application, fuzz harness, package, or ordinary xUnit suites. A
`qualification-composition` receipt after the WorkerTargets and ZipTargets
changes still needs a current-candidate probe result; those harness changes
are not covered by the earlier-receipt exception for that case. For the final
generation the probe runs on the published payload and refuses an app or
FileCat.Core of another commit ([below](#payloads-the-composition-probe-and-the-package-lanes)).

## Final generation (WP-X4)

A build whose `ArchiveWriteRoutes.Qualified` lists a CAB route refuses `--cab-prelist`; the ordinary generation checks
its route evidence instead. Each runtime's ten formats cite `AWQ-<platform>/r2`, and each listed CAB route cites its own
`AWQ-<platform>/cab`. A CAB row that is not one of the three requested routes, on its file system and with its own ID,
or a requested route listed twice, is refused, and so is a list with any other route.

### The candidate's binding

Both CAB modes (a build that lists a CAB route, and `--cab-prelist`) refuse a dirty checkout whether or not
`--allow-dirty` is given: the route list, decision reader and bundle rules that ran would be the working tree's, under
the candidate's name. `--allow-dirty` keeps its meaning for a build that lists no CAB route outside the pre-list mode,
where the manifest is written with `cleanCheckout: false` and the uncommitted status.

The tool is bound to the commit twice: the informational versions of its own assembly and of the FileCat.Core it was
built with must both name the checkout's HEAD. That version names HEAD whatever the working tree held, so the tool's
build also records the checkout's state: `ArchiveReleaseManifest.csproj` runs `git status --porcelain=v1
--untracked-files=all` before the tool's assembly attributes are written and stamps the assembly metadata
`FileCatSourceState` with `clean`, `dirty`, or `unknown` when git does not answer. Both CAB modes require `clean`. The
stamp describes the tree at that moment, just before the tool's own assembly is compiled, and nothing else: a build
that does not build the project references (`--no-dependencies`, `-p:BuildProjectReferences=false`) or finds them up to
date uses a `FileCat.Core.dll` compiled earlier, perhaps from a dirty tree, whose version still names HEAD. So build the
tool in the clean candidate checkout itself, in a build that compiles FileCat.Core too (as a fresh checkout's first
build does; ignored outputs such as `bin/` and `obj/` do not count as changes), and run it there without
`--allow-dirty`. The manifest records `application.cleanCheckout`, `toolAssembly` and `toolBuildState`, and
`cleanCheckout` again under `cabRoutes` or `cabPrelist`.

### The owner's decision

The manifest reads the owner's decision from `docs/validation/cab-archive/ROUTE_DECISION.md` at the candidate commit.
The record holds exactly one heading whose title begins "Owner's decision" (at any level, in any capitals, with either
apostrophe, any kind of space and any suffix), and that heading is exactly `## Owner's decision`. A later decision
replaces the section, and the record is refused rather than read in part when it holds one anywhere else:

- The decision is the record's last section: any heading after it, of any level and in any syntax (a `#` heading, a
  setext underline, an HTML heading), is refused, so a later decision under another title ("Revised owner's decision",
  "Notes") cannot follow it unread.
- Before the decision, no line is part of one: not its table's header, not a row whose first cell is a requested route
  as the decision names it (`` `osx-arm64` (APFS) ``, with or without backticks), and not a date line.
- A date line is any line that, once its Markdown markers and emphasis are set aside, begins with a date (`4 December
  2026`, `December 4, 2026`, `2026-12-04`) or has a date word among its first four words: `Date`, `Dated`, `Decision
  date:`, `Date of decision`, or a word of change (`Revised`, `Updated`, `Amended`, `Superseded`, `Replaced`,
  `Corrected`, `Withdrawn`, `Effective`). Prose that mentions a date further on is not one; the request sections hold
  such sentences ("On 2 December 2026, before the conditions above were met, the owner wrote").

The section holds one date line, which is `Date: **<d MMMM yyyy>**` with a real date no later than the candidate
commit's own committer date (`%cI`, at its own offset). Every line of the section that begins with `|` belongs to one
table: the header
`| Route | Listed or not listed | Owner's words |`, its separator, and one row for each requested route answering `Listed`
or `Not listed`, with the owner's words in quotation marks. A note in the table, a row of other cells, a second table, a
route answered twice (also when the row is written without spaces), an unrequested or an unanswered route refuses the
manifest.

The request's own table, the one table of the record's single `## Routes requested` section, also records the decision
in its `Owner's decision` column, so it is read too: it names each requested route once, by its RID in the `Route`
column and its file system in the `Filesystem` column (where the table has one), and each route's `Owner's decision`
cell must be the decision's answer for that route, `Listed` or `Not listed` as the decision's own rows write it. A
disagreement either way (a withdrawal written in the request table alone, or in the decision alone), a route missing,
named twice or not requested, a row of other cells, or a table without its `Route` or `Owner's decision` column refuses
the manifest.

The routes the decision lists must be exactly the routes the build lists, and a `/cab` bundle, or any evidence
below its `/cab/` ID, carried for a route the decision leaves unlisted is refused. The manifest records the decision's
path, blob and date with the candidate commit and the listed runtimes under `cabRoutes`.

`FileCat.ArchiveReleaseManifest --check-cab-listing --decision <file> --committed <ISO 8601 date> [--routes <file>]`
runs these listing checks alone (the route list's shape, the decision and their agreement) and writes nothing: on a
decision text and a route list given as JSON rows of `format`, `rid`, `fileSystem` and `evidence` (as a manifest's
`routes.archiveWrite` holds them), or without `--routes` the build's own list. Try a changed decision with it before
committing it; the tests drive each refusal through it.

### Bundles

All three `/r2` bundles are checked whatever the decision lists, and exactly one `/cab` bundle for each listed route.
They have the pre-list's fields and cases, except that the CAB bundle's composition case is `production-composition`:
the probe's receipt says `mode: "production"`, `cabBackend: "present"` and `productionCabRoute: "listed"`, names its
probe report, and a `qualification-composition` receipt is refused in a final bundle. The receipts of `xunit-full`,
`native-ten-formats`, `native-jobs`, `production-composition` and every package case must name the candidate itself:
they are the final suite, production route and package runs, and no input equivalence stands in for them. With all
three routes listed the manifest carries twelve top-level evidence entries: per runtime the `/r2` and `/cab` bundles,
the edit archive and its check.

### Payloads, the composition probe and the package lanes

A package lane names the package digest the operator supplied, and a composition receipt's three words are its own
claims, so the final generation binds both to the payload's bytes, and through its `FileCat.dll` to the candidate. It
needs each of the three runtimes' published payload once, `--payload <rid>=<folder>`, whatever the decision lists
(every requalification's package lanes ran this build's workers). A payload is the folder its packages are made from,
as they ship:

| RID | Payload | Worker |
|---|---|---|
| `win-x64` | `artifacts/publish/win-x64` after `eng/publish.ps1`, which signs it in place, when it signs, before the portable ZIP and the installer are made from it | `FileCat.exe` |
| `linux-x64` | `artifacts/publish/linux-x64` after `eng/package-linux.sh`: the tarball's tree, which the AppImage copies; the .deb carries the same `FileCat` and `FileCat.dll` (its second publish changes only `FileCat.runtimeconfig.json`) | `FileCat` |
| `osx-arm64` | `FileCat.app/Contents/MacOS` from the app ZIP, unpacked with `ditto -x -k`: packaging re-signs the launcher, so the publish folder's is not the one that ships. Move it to the manifest's machine without AppleDouble `._*` files | `FileCatArchiveWorker` |

Every payload's `FileCat.Core.dll` names the candidate, as before. In the final generation each payload must also hold
`FileCat.dll`, built from the candidate, and the runtime's worker, and the manifest compares the SHA-256 it records for
those two files:

- The `production-composition` receipt names its probe report in `probeReport`, one of its hash-checked `sources`. The
  report (`filecat-cab-composition-probe/1`) is for the route's RID and the candidate commit, `result: "passed"`, with
  `Cab` among its `productionFormats`, and its `appAssemblySha256` and `workerSha256` are the payload's `FileCat.dll`
  and worker.
- Every package case's `workerSha256` and `appAssemblySha256`, in the `/r2` and the `/cab` bundles, are the payload's
  worker and `FileCat.dll` (both retained and named by the extraction inventory, as above). The worker alone would not
  bind a lane to this candidate on Linux and macOS: the .NET apphost and the C launcher are the same bytes in every
  candidate, so a stale package of an earlier candidate would pass. `FileCat.dll` names its commit in its informational
  version, so its bytes are this candidate's.

`cabRoutes.payloads` records each runtime's two digests as compared.

The probe runs on the payload itself, on the runtime's own machine:
`FileCat.CabCompositionProbe --app <payload>/FileCat.dll --worker <payload>/<worker> <candidate commit>`. Its standard
output is the probe report. It refuses, with exit code 2 and its reason, a tested commit that is not 40 lowercase
hexadecimal digits, an app that is not a `FileCat.dll`, a worker that is not this platform's worker file in the app's
folder, an app whose informational version names another commit, a missing `FileCat.Core.dll` beside the app or one
naming another commit (it is loaded from the app's folder before the composition runs), a composition that bound
another FileCat.Core, and a qualification or production format set other than the listed one.

The final candidate reruns every case on its own commit except the two fuzz cases, which reuse the fuzz campaign and
structured lanes of candidate 8c59. Between 8c59 and the final candidate lie the main merge (the App's Disk Usage
history navigation with its rendering tests, and the Linux package builder's publish modes with their new test) and
WP-X4 itself (the route list, two evidence ID helpers, the README line, the route tests and validation tools). For the
two fuzz cases only, `CabPrelist.cs` permits those exact App, rendering test, package builder and route test paths and
`README.md`: the fuzz harness is built by its own project, compiles no App, App.Tests, Rendering.Tests or route test,
and is never built by a package builder. It permits the two Core route files (`ArchiveWriteRoutes.cs` and
`ArchiveRouteEvidence.cs`) only between their exact 8c59 and final blobs. They do compile into the `FileCat.Core.dll`
the harness links and instruments, so they are fuzz build inputs; what the exception rests on is that no fuzz target
can run them. Besides the two files, only the App's startup composition, the manifest tool, the edit-storage route
list and tests (the route tests and `ArchiveJobBackendTests`) refer to either type, and that list (whose IDs do not
change) is read only by the App's startup composition, the manifest tool and tests (`NativeEditStorageTests`, the
edit-store composition tests and their helpers; `AppPaths` names it in a comment). The harness compiles no test but
ten named `FileCat.Core.Tests` fixture helpers, none of which refers to either list, so no fuzz target reaches the
changed code.

The fixes of the review of the first final candidate (3cf3) add two more files the fuzz build reads, permitted for the two
fuzz cases only and only between their exact 8c59 and final blobs. `MacOS/MacArchiveProcess.cs` (the macOS worker's CPU
time when the kernel stopped it, and the end of its output and failure of its input) compiles into the same
`FileCat.Core.dll`, but only the App's macOS startup composition (`MacArchiveJobBackend`, in that file) and tests construct
it; every fuzz target runs the worker session with an in-process stand-in. `CabSignedFixture.cs` is one of the ten helpers: the seed builders of the harness's read and
write targets make their signed seeds with `Build(cabinet)`, and the change only makes the extra certificates, which a variant asks for and no harness target
does, without attaching their keys, and none for a fixture that writes none; every seed is built from the same fields. The
fixes' own test classes (`ArchiveWorkerSessionDiagnosticsTests`, `MacArchiveProcessTests`, `ArchiveDiscoveryWarningTests`)
and the App's link comparisons and their test are not compiled by the harness, and neither are the App's real-worker UI
tests whose waits the second final candidate's installed route showed to be shorter than a worker's start-up allowance,
nor the multipart RAR tests (`ArchiveMultipartRarTests`), which now change a volume two clock ticks after it was written,
as WP-R4 in Windows Sandbox showed a TAR test of `ArchiveDiscoveryWarningTests` must.

The owner had `main` merged into the branch after the fifth final candidate (3480) passed. The merge brings two more files
the fuzz build reads, permitted for the two fuzz cases only and only between their exact 8c59 and final blobs.
`Resources/ResourceProvider.cs` gains `CanCopySelectedFileLink`, false unless a provider overrides it, and only
FileCat.Remote's `SftpProvider` does, for FTP profiles. `Jobs/StreamTransferExecutor.cs`, the copy and extract executor for
file-system destinations, asks that method before it skips a selected link. Both compile into the same `FileCat.Core.dll`,
but no fuzz target constructs that executor or runs a copy or extract job; the publication target's job is an archive
update. The rest of the merge is not compiled by the harness, which references Core, Archives and SharpCompress alone:
FileCat.Remote's provider and FTP tests, the App's viewer and a rendering test. The fifth candidate's committed record
adds two kinds of non-input files: its manifest's three edit check reports (`AWQ-final-3480/edit-check-3480-*.txt`) and
the role-only replay report packets of its refreshed conditions (`ROUTE-FINAL-conditions-3480/replays/**/*.tar.gz`). The
manifest tool accepts both for every case.

The final route record carries an
independent review of the whole 8c59 to final diff, which has to find every path equivalent for the two fuzz cases before
their receipts count. The manifest tool's own tests and
their fixture (`cab_route_fixture.py`, `test_manifest_edit_binding.py`) are validation tools for every case.
