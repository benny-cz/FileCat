# The final candidate's review: 3cf34ba85, the follow-up and two verifications (5 December 2026)

WP-X4 lists CAB writing on the three approved routes. Its first final candidate, `3cf34ba85`, was read by an independent
reviewer before its lanes could count. The review found one Medium finding, five Low findings and two Nits, so that
candidate was set aside and every finding was fixed. A second reviewer read the first three fix commits and a third read
all the fixes at `f7debcc13`; the last verification, at `a11a40d05`, found every finding of that round fixed and one
remaining Low gap, which `f011b76be` closed. Each reviewer worked read-only, was given the code and the question rather
than the conclusion, and wrote the report below; this record keeps the reports as written (their headings one level
down) and names no machine path, account or host.

Every fix is in the final candidate `347b1632e00c63f9ba6ce185e3f6d48234e857e9`
([ROUTE-FINAL record](CAB_ROUTE_FINAL_347B_20261206.md)), which merges `main` into the branch after ROUTE-FINAL had
passed for `3480f11ba` ([its record](CAB_ROUTE_FINAL_3480_20261206.md)). The review of the input equivalence that lets
that candidate carry candidate 8c59's fuzz receipts is retained with the final manifest
([runs/AWQ-final-347b](runs/AWQ-final-347b/fuzz-input-equivalence-review.md)).

## Findings and fixes

| Round | Finding | Severity | Fixed in |
|---|---|---|---|
| Review of `3cf34ba85` | 1. Link comparisons after archive jobs ran on the one Unix `/` I/O queue without coalescing: a tab on a hung mount reported `/` as not responding and, after a few jobs, stopped all local I/O | Medium | `867310368` (an I/O lane of their own, one comparison per place at a time); `e8bfd0679` |
|  | 2. `ArchiveLinkedTabRefreshTests` did not pin that paths resolve off the UI thread | Low | `867310368`, `e8bfd0679` (every resolution is recorded with its thread) |
|  | 3. macOS: a worker the kernel stopped at its CPU limit was often a worker failure, not a resource refusal | Low | `0105d86a1` (exit 152 reports at least the kernel limit) |
|  | 4. Final generation accepted a dirty checkout and bound the tool to the candidate only weakly | Low | `c416c06d8`, described in `a772a9003` |
|  | 5. The reader of the owner's decision accepted a superseded or contradicted decision in shapes it did not recognize | Low | `c416c06d8`; then `7ffbc65b9` and `f011b76be` (below) |
|  | 6. Final-mode refusals that no test exercised | Low | `c416c06d8` |
|  | 7. `leaf is not "." or ".."` admitted `..` | Nit | `c416c06d8` |
|  | 8. Composition and package receipts were bound to the candidate only by their own claims | Nit | `c416c06d8` (the payloads the packages are made from); `7ffbc65b9` (each package lane's FileCat.dll) |
| Follow-up of `867310368`, `0105d86a1`, `a0ad7aa1a` | 1. The final manifest would refuse candidate 8c59's fuzz receipts for a candidate with these commits | Medium | `f7debcc13`, `2fa8a9f7a`, `a11a40d05`: exceptions for the two fuzz cases with both blobs pinned, reviewed by the independent fuzz input-equivalence review and its addenda |
|  | 2. "No resolution on the UI thread" and the isolation of one hung place were not pinned | Low | `e8bfd0679` |
|  | 3. macOS: a worker the kernel stops mid-conversation could still be a worker failure | Low | `a684c8d78` (a read at the end of the output waits for the exit) |
|  | 4. `FinishLinkComparison` had no try/finally | Nit | `e8bfd0679` |
|  | 5. Archives that waited were compared again for a place no tab shows any more | Nit | `e8bfd0679` |
|  | 6. A test could flake under load | Nit | `e8bfd0679` (the hold gate also holds replacement workers) |
|  | 7. The new CPU unit tests were thin | Nit | `a684c8d78` (a theory of literal cases) |
|  | 8. Every process that signs a fixture made all 256 extra certificates | Nit | `faca09f30` |
| Verification at `f7debcc13` | 1. The decision reader still accepted a superseded decision under a later heading of another shape | Low | `7ffbc65b9` |
|  | 2. The package-lane worker check did not tie the Linux and macOS lanes to the candidate | Low | `7ffbc65b9` (each package receipt binds the FileCat.dll it extracted or installed to the payload's) |
|  | 3. macOS: a failed write to the worker's input raced the same way | Low | `d9ec4a924` |
|  | 4. The exit wait was tested only on the Mac lane, and only probabilistically | Nit | `d9ec4a924` (five deterministic stream tests on Linux and macOS) |
|  | 5. A tab moved away while its place's comparison matched was not pinned | Nit | `cb0997c0c` |
|  | 6. The build-state stamp described only the tool project's own build | Nit | `7ffbc65b9`, `5a82a02c8` |
| Verification at `a11a40d05` | The request table's own "Owner's decision" column was not compared with the decision | Low | `f011b76be`, described in `5ad0862cf` |

## 1. The review of `3cf34ba85`

Scope: 328b7c2d8 + 31033975d (linked-tab refresh off the UI thread), cc857a776 (Low findings of the 569e6475a review), 3cf34ba85 (WP-X4) with `git diff 8c59e7765 3cf34ba85 -- eng/ArchiveReleaseManifest/`, `cab_route_fixture.py` and `test_manifest_cab_prelist.py`. The review was read-only. Nothing was built or run. Line numbers are at F.

### Findings

#### 1. Medium: link comparisons after archive jobs run without coalescing on the one Unix "/" I/O queue, so a tab on a hung mount reports "/" as not responding and, after a few jobs, stops all local I/O

Where:
- `src/FileCat.App/ViewModels/MainViewModel.Operations.cs`: 725 (the call), 822-823, 846, 852-854 and 870. The doc comment at 839-843 claims "each path is resolved on its own device's I/O queue".
- `src/FileCat.Core/FileSystem/LocalFileSystemProvider.cs:86` and `src/FileCat.Core/FileSystem/PathUtil.cs:177-183`.
- `src/FileCat.Core/Threading/DeviceIoScheduler.cs`: 291, 428-429 and 438.

What the code does:
- `RefreshAffected` runs for every finished job except checksum verification (line 725), whatever the job's outcome.
- On Linux and macOS, every job with an `ArchivePlan` queues Background work: one `realpath` for the archive (846) and one for each open file-system tab or archive tab that did not match as spelled (822-823, 852-854). Archive-plan jobs include Pack, copy or move into an archive, delete, rename, new folder in an archive, and edit commit.
- On Unix, `GetDeviceKey` is `Path.GetPathRoot`, which is "/" for every local path, including NFS, SMB and sshfs mounts. So the doc comment does not hold on the only platforms that run this path. All these comparisons share the queue that serves every local listing, metadata read, free-space query and job I/O.
- Nothing coalesces them per tab. `ListingModel.Refresh` and `TabViewModel.RequestFreeSpace` (1092-1111) each keep one request per tab; this code does not.
- The scheduler starts a replacement worker only while `_workers.Count < MaxThreadsPerDevice` (6). Quarantined hung workers still count toward that limit (291, 429).

Scenario (macOS or Linux): one tab, even an inactive one, shows `/Volumes/share` or a hard NFS mount whose server is gone (after laptop sleep or a dropped VPN). In the other panel the user renames members of a local ZIP.
- **Job 1.** The `realpath` of the dead folder blocks a "/" worker. After 8 s the worker is quarantined, which has three effects that last as long as the mount hangs:
  - `MainViewModel.Operations.cs:50-52` shows "/ is not responding. Other drives keep working…".
  - A Disk Usage binding for any local path is cancelled (`DiskSpaceViewModel.Acquisition.cs:117-125`, where `_preparationDevice` is "/").
  - New Disk Usage runs refuse to start (`AnalysisIndexedAcquisition.cs:184`).

  All of this comes from a background comparison the user did not ask for.
- **Concurrent hangs.** If two comparisons hang within 8 s (two jobs close together, or two tabs on the mount), both active workers are blocked. No local I/O runs until the watchdog starts replacements.
- **Every further job** pins one more worker. After about six jobs (about three if two tabs are on the mount), the "/" queue has no active worker left. Every local listing, navigation, refresh and job I/O then waits until the mount answers, which for a hard NFS mount can be forever. Before the fix the window froze once per job. Now the window stays responsive, but local file management stops.
- **Minor.** `LinkedRefreshes` (870) chains each job's comparisons and never completes while any of them hangs. Only tests read it.

Fix:
- (a) Keep at most one link comparison in flight per tab, with a "compare again" mark for jobs that finish meanwhile (as `RequestFreeSpace` does).
- (b) Skip archive tabs whose container file name differs from the archive's. `ResolveParent` keeps the leaf, so such a tab can never match. Also deduplicate tabs that show the same path.
- (c) Do not resolve on the tabs' own I/O lane. Use a dedicated key, or Unix device keys per mount (by `st_dev`, which "Platforms may refine it" in `PathUtil` anticipates). A hang then stays inside the comparisons and stops reporting "/" as not responding.
- (d) Correct the doc comment.

#### 2. Low: `ArchiveLinkedTabRefreshTests` does not pin "resolved off the UI thread, on the device queue"

Where: `tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs:69-84`. Commit 31033975d removed the `Dispatcher.UIThread.RunJobs()` that followed `RefreshAffected`.

The test makes two checks while the queue is held: no refresh was requested synchronously during the call (74-75), and `LinkedRefreshes` is incomplete (76). Both checks also pass for these regressions:
- The archive's own path is resolved on the UI thread (`resolvedArchive = Task.FromResult(ArchiveLocalPath.ResolveParent(archive))`). The per-tab resolutions still wait on the held queue.
- Everything is resolved on the UI thread (or on `Task.Run`), the refresh is posted with `Services.Ui.Post`, and `LinkedRefreshes` is completed from the posted action. No UI job runs between 72 and 76, so neither flag is set and `LinkedRefreshes` is still incomplete.

The test does fail against the pre-fix code, but only because that code called `Refresh` synchronously. Two more gaps:
- The `tab.Location == location` guard (Operations.cs:864) is not tested, and neither is a tab closed or navigated away while its comparison waits.
- The positive asserts (82-83) cannot tell a link refresh from a watcher refresh, which the test itself expects (69-70).

Fix:
- Record where each resolution ran through an internal hook (`DeviceIoScheduler.IsDeviceWorker` plus the device key), and assert that none ran on the UI thread.
- While the queue is held, call `RunJobs()` and assert that no link refresh happened. Count link refreshes through the hook, not through `IsRefreshing`.
- Add cases that navigate the tab away, and that close it, before the gate opens.

#### 3. Low: on macOS, a worker killed by `RLIMIT_CPU` is still often classified as WorkerUnavailable (cc857a776 fixes Linux and Windows only)

Where:
- `src/FileCat.Core/Archives/ArchiveWorkerSession.cs`: 47, 63-65 and 70-74.
- `src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs`: 50, 170, 176-181 and 186-191.
- `src/FileCat.App/MacOS/archive-worker-launcher.c`: 136-138 (soft limit = hard limit = whole seconds; `RLIMIT_CORE` 0) and 167 (`execve`, same pid).
- Test: `tests/FileCat.Core.Tests/ArchiveWorkerSessionDiagnosticsTests.cs:109-123`.

The classification relies on `TotalProcessorTime >= cpu` after the kernel's kill.
- On Linux the value comes from the cgroup and is complete after exit. On Windows it comes from `GetProcessTimes` on the retained handle. Both are correct.
- On macOS it is the monitor's last sample. After the reap, .NET's `Process.TotalProcessorTime` throws and `SampleCpu` swallows the exception, so "the last sample stands" (176). The kernel stops the worker with SIGXCPU at or after `ceil(cpu)`. The last sample is short of that by the CPU used since it was taken: up to about 5 ms per busy thread, plus scheduling delay.

When `cpu` is a whole number of seconds, `ceil(cpu) == cpu` and the stale sample is often below `cpu`. Whole-number allowances happen at the 7200 s cap, which `CpuAllowance` (`ArchiveAssessmentClient.cs:186`) reaches at about 3.5 GiB of input. They also happen for any input that is a multiple of 512 KiB with no member or extra term. In that case:
- `>= cpu` at 47 and 72 is false.
- The monitor's `> cpu` at 113 had only the short window before the kill.
- The user gets "FileCat stopped processing this archive safely" (WorkerUnavailable) instead of the CPU-allowance refusal. This is the case the commit set out to fix, here for large archives on macOS.

The new test models only the Linux shape (exit code 137, CPU exactly at the allowance), so it passes.

Fix: classify by the exit on macOS. The launcher execs the worker, so a SIGXCPU death is exit code 128+24 = 152. Expose it the way `MemoryLimitExceeded` is exposed and check it at 47 and 64, or take the final rusage before the reap. Add a macOS-shaped test case: exit code 152, last sample below the allowance.

#### 4. Low: final CAB generation accepts a dirty checkout and binds the tool to the candidate only weakly; neither refusal is tested

Where:
- `eng/ArchiveReleaseManifest/Program.cs`: 84-92, 112, 139 and 191-194.
- `eng/ArchiveReleaseManifest/CabPrelist.cs:69-108`.
- `eng/validation/cab-archive/cab_route_fixture.py`: 56-60 and 332.
- Plan: `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`, lines 2272, 2379 and 2466 ("on the exact clean candidate").

How the gap opens:
- With `--allow-dirty`, ordinary generation still runs `CheckCabRoutes` and writes `cabRoutes.candidateCommit` = HEAD. The only trace is `application.cleanCheckout: false` plus `uncommittedStatus`, and nothing in eng/ or docs/ reads `cleanCheckout`.
- In a dirty tree, the route list, decision parser and bundle rules that ran are the working tree's build. The tool-commit check (90-92) reads only FileCat.Core's informational version. Plain builds, and `publish.ps1` (62-63), stamp the bare HEAD commit there whatever the tree holds; the `+dirty` identity reaches only the SBOMs.
- The check also does not cover the tool's own `Program.cs` or `CabPrelist.cs`.

Scenario: an uncommitted edit of `ArchiveWriteRoutes.cs` or `CabPrelist.cs`, plus `--allow-dirty`, produces an `AWQ-manifest/final` whose `cabRoutes` names the candidate commit. Every fixture run passes `--allow-dirty`, so a copied command line carries it. No test runs the tool without the flag, so neither the dirty refusal nor the "built from another commit" refusal (92) is pinned for final mode.

Fix:
- In final CAB mode and in `--cab-prelist`, refuse a dirty checkout even when `--allow-dirty` is given, and record `clean` inside `cabRoutes`.
- Run at least one accepting case and one refusal without `--allow-dirty` on a clean variant clone (build outputs outside the clone).
- Add a case whose tool's Core names another commit.

#### 5. Low: the reader of the owner's decision accepts a superseded or contradicted decision written in shapes it does not recognize

Where: `eng/ArchiveReleaseManifest/CabPrelist.cs:122-158`, and `docs/validation/cab-archive/ROUTE_DECISION.md:49-63`, which says "A later change to the set needs the same route and candidate checks again".

`ReadDecision` reads only:
- the first `\n## Owner's decision\n` section,
- the first `Date: **…**` line in that section,
- rows that begin exactly with "| `".

Scenarios:
- The owner later withdraws osx-arm64, and the change is recorded as a second "## Owner's decision" section below the first. The tool reads the first section, accepts a build that still lists three routes, and records the old date together with the new blob.
- A contradicting row written "|`osx-arm64` (APFS)|Not listed|…" (no space after the pipe) is ignored instead of refused. So is a second Date line.
- The date is only parsed, never compared with anything. A date after the candidate commit, or one different from the date in the quoted words, is accepted.

The inverse shapes fail safe: a trailing space after the last "|" makes a valid row refuse.

Fix:
- Refuse a second heading, or any other heading line that starts with "## Owner's decision".
- In the section, refuse any line that starts with "|" and is not the header, the separator or a well-formed route row.
- Refuse more than one Date line.
- Require the date to be no later than the candidate's commit date.

#### 6. Low: final-mode refusals that no test exercises

Where: `eng/validation/cab-archive/test_manifest_cab_prelist.py:425-616` against `eng/ArchiveReleaseManifest/CabPrelist.cs:69-155` and 670-676.

The plan's listed cases are covered:
- an arbitrary file under the right ID;
- a nested-only ID;
- a receipt for another platform or another commit;
- a changed payload;
- a missing or skipped case;
- one of three routes approved, with a missing or invalid `/r2` for an unapproved platform.

No test exercises these refusals in final mode:
- **Decision reader:** every refusal except "not dated":
  - no decision section;
  - a route answered twice;
  - an unrequested route;
  - an answer other than Listed or Not listed;
  - no quoted words;
  - an unanswered route;
  - a malformed row;
  - a decision that lists a route the build does not (only the opposite direction is tested, by `CabDecisionDisagreement`).
- **Route shape (75-84):**
  - a CAB row for an unrequested RID;
  - a CAB row on another file system;
  - a CAB row citing another ID;
  - a duplicate CAB row;
  - ten formats that do not cite `/r2`;
  - an extra route.
- **Unlisted-route evidence below `/cab/`** (92). Only the exact `/cab` is tested (596-600).
- **Production composition with a wrong `mode` or `cabBackend`** (673).
- **The refusals in finding 4.**

Each of these reads correctly in the code, but nothing pins it against a later edit.

Fix: drive the decision reader and the route-shape checks from table tests, for example a `ReadDecision` overload that takes text, plus a variant route list.

#### 7. Nit: `leaf is not "." or ".."` admits ".."

Where: `eng/ArchiveReleaseManifest/CabPrelist.cs`: 227, 249, 584 and 710.

The pattern parses as `(not ".") or ".."`, so ".." passes. It fails safe: `Path.Combine(packet, "..")` names a folder, and the `File.Exists` / `FileInfo.Exists` checks that follow (231, 253, 587, 714) refuse it.

Fix: `leaf is not ("." or "..")`.

#### 8. Nit: composition and package receipts are bound to the candidate only by their own claims

Where:
- `eng/validation/cab-archive/CabCompositionProbe/Program.cs`: 16-19 and 66-76.
- `eng/ArchiveReleaseManifest/CabPrelist.cs`: 670-676 and 677-725.
- `eng/ArchiveReleaseManifest/Program.cs`: no `--payload` is required in final mode.

What is missing:
- The probe takes the tested commit from argv and never compares it with the loaded FileCat.dll's informational version.
- The manifest checks three strings in the production-composition receipt, plus its source hashes. It never relates the probe's `appAssemblySha256` or `workerSha256` to a payload.
- Package lanes are bound to package hashes that the operator supplies, not to bytes built from the candidate.

So a probe run against another build that lists CAB, while naming the candidate, passes.

Fix:
- The probe refuses when the app's source commit differs from the argv commit.
- Final mode requires `--payload` for each CAB RID, and compares the probe's app and worker hashes with the payload. Where packaging does not re-sign the worker, it also compares the package lanes' `workerSha256`.

### Checked and found correct

**Linked-tab refresh**
- `RefreshAffected` (797-826) makes no file-system call on the UI thread. `GetFullPath`, `ItemSources.Parents`, `StorageIncludesFolder` (`MainViewModel.StorageTransforms.cs:34-36`) and `ArchiveContainer` are string operations. Windows is unchanged.
- `RefreshThroughLinks`:
  - `ResolveParent` and `ResolveDirectory` never return null, and both sides are compared in the same canonical form.
  - Faulted or cancelled resolutions are observed (`both.Exception`; `WhenAll` marks inner exceptions handled) and leave the tab to its watcher.
  - The `tab.Location == location` guard prevents refreshing a tab that has navigated away. A closed tab's `Refresh` is a no-op (`TabViewModel.cs:883`). Repeated refreshes coalesce in `ListingModel.Refresh` (544-571). Shutdown cancels queued work.
- `ArchiveLinkedTabRefreshTests` fails against the pre-fix `RefreshAffected` (50897eb03 refreshed synchronously after `realpath`) and holds every worker of the device. `ArchiveLocalPathTests` covers the refusal side of `Matches`. `CabRecordingBackend` waits for `LinkedRefreshes`.

**cc857a776**
- CPU classification is correct on Linux (cgroup `cpu.stat`; SIGKILL at the hard limit) and on Windows (job user-time limit; final `GetProcessTimes` kept at dispose in `ArchiveAppContainer.cs:405`).
- `CpuSpent` runs before `Finish` disposes the process, and catches only the expected exceptions.
- `ZipProvider.OpenReviewedMember` and `ArchiveProvider.Editing` resolve the folder only after the leaf and reviewed-revision checks.
- The `TimedOut` texts name the startup, idle and total phases and set `archiveWorkerPhase`.

**WP-X4 product side**
- `ArchiveWriteRoutes` lists exactly win-x64/NTFS, linux-x64/ext4 and osx-arm64/apfs for CAB, citing `<id>/cab`; the ten formats cite `<id>/r2`. This matches `ROUTE_DECISION.md`, where all three routes are Listed.
- Static initialization order is correct.
- Unlisted runtimes and file systems, including `-emulated` runtimes, refuse through `Check`, `Compose` and `PlatformTargetProblem`.
- The production composition includes Cab, and the probe expects it.

**WP-X4 manifest side**
- `--cab-prelist` is refused on a build that lists CAB.
- `CheckCabRoutes` requires each CAB row to be a requested route on its file system with its own `/cab` ID, and refuses duplicates. It also:
  - requires `/r2` on all three runtimes and no extra rows;
  - requires the listed set to equal the decision's;
  - refuses `/cab` evidence for unlisted routes.
- The decision is read by `git show <commit>:path`, and its blob is recorded.
- Bundles are checked for schema, id, rid, file system and candidate, with exactly one bundle per ID.
- `NamesCandidate` (xunit-full, native-ten-formats, native-jobs, production-composition, package-*) matches `ROUTE_BUNDLE_FORMAT.md`. `qualification-composition` is not an expected final case.
- Input equivalence requires the exact `git diff --name-only` list. `EquivalentRouteListingChange` is limited to the fuzz cases and pins both blobs of both files (checked against 8c59e7765 and F).
- Receipt identity (schema, caseId, rid, testedCommit, result) and source hashes are checked, and package lanes are tied to the manifest's packages.

### Not checked

- Nothing was built or run.
- The macOS behavior in finding 3 is reasoned from the code and platform documentation, not observed: when XNU delivers `RLIMIT_CPU`, and .NET reporting 128 + signal as the exit code.
- No ROUTE-FINAL receipts exist yet for F, and the retained 8c59 bundles were not inspected.
- Fuzz input equivalence and main's changes merged by d7dfb2f76 are out of scope.

## 2. The follow-up of `867310368`, `0105d86a1` and `a0ad7aa1a`

Review of 867310368, 0105d86a1 and a0ad7aa1a (read-only; worktree untouched)

I found no correctness bug in product behaviour. The substantive issues are:
- a release-process blocker that fails closed (finding 1),
- test gaps that leave the fix for the earlier finding 2 incomplete (finding 2),
- a remaining race on macOS in the conversation-failure path (finding 3).

### Findings

**1. Medium: the final manifest will refuse 8c59's fuzz receipts for any candidate that contains these commits.**
- **Where:**
  - `eng/ArchiveReleaseManifest/CabPrelist.cs:262-276` (CheckInputEquivalence), `:487-494` and `:496-525`.
  - `eng/validation/archive-writing/ArchiveFuzzHarness/ArchiveFuzzHarness.csproj:15,29`.
  - `tests/FileCat.Core.Tests/CabSignedFixture.cs:320`.
- **What happens:** the final candidate reuses 8c59's fuzz-shared and fuzz-affected receipts (`test_manifest_cab_prelist.py:67-70`, `CabPrelist.cs:281-285`). `git diff --name-only 8c59e7765 a0ad7aa1a` now adds four paths that no input-equivalence predicate permits:
  - `src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs`. It compiles into the FileCat.Core.dll that the harness links and instruments.
  - `tests/FileCat.Core.Tests/CabSignedFixture.cs`. The harness compiles it, and also runs the changed code: `Extra.Value` is evaluated at line 320 even for `Take(0)`, so every signed seed build creates the 256 extra certificates.
  - `ArchiveWorkerSessionDiagnosticsTests.cs` and `MacArchiveProcessTests.cs`. These are not harness inputs, but they are not permitted either.
- **Coverage today:** only the 867310368 paths are covered, by LinkedTabRefreshChange. A grep of `eng/` finds no reference to the new paths.
- **Related doc:** the uncommitted `ROUTE_BUNDLE_FORMAT.md` edit in that worktree cites a review of "the 8c59 to final diff" that predates these commits.
- **Fix:** either rerun fuzz on the new candidate, or add exceptions limited to the fuzz cases with both blobs pinned (as EquivalentRouteListingChange does), plus prelist tests. Each file needs its own argument:
  - MacArchiveProcess: no fuzz target can reach it. All of them use in-process stand-ins (`WorkerTargets.cs:78,114`, `PublicationTargets.cs:103-106`).
  - CabSignedFixture: its code does run in the harness. The argument is only that its output never enters a seed: `Build(cabinet)` uses `extraCertificates` 0 (`CabReadTargets.cs:122,164`; `CabFixtures.Signed()`).

**2. Low: the tests do not pin "no resolution on the UI thread" or isolation of a single hung place, so the earlier finding 2 is only partly fixed.**
- **Where:**
  - `tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs:187-210`.
  - `MainViewModel.Operations.cs:912-919` and `:934-942`.
- **What the hook covers:** `LinkComparisonStarted` fires only at the start of the lane's work. Neither `ResolveParent(archive)` nor `ResolveDirectory(path)` is observed.
- **Mutation runs:** I built a0ad7aa1a in my own WSL Ubuntu 24.04 copy and ran the class. All four tests pass, three times out of three. Then:

| Mutation | Result |
|---|---|
| Comparisons moved to `PathUtil.GetDeviceKey(path)` | Caught: 3 tests fail |
| `comparison.Comparing.Select(ArchiveLocalPath.ResolveParent)` computed in StartLinkComparison, on the UI thread (the regression the earlier finding 2 named) | All pass |
| `comparison.Waiting.Clear()` removed after a match | All pass |

- **Also not covered:**
  - Every test holds the whole lane. None hangs one place while the others proceed, so a regression that compares all places of a job in one work item would pass.
  - The `Comparing.Contains` shortcut is never exercised. Test 2's only waiting set belongs to a place whose first comparison did not match.
- **Fix:**
  - Route the comparisons' resolutions through an internal resolver hook that records thread and lane per call, and assert that none ran on the UI thread.
  - Add a test where the resolver blocks one place only, and assert that the other places are still compared and refreshed.
  - Add a case where a place matches while archives wait: one comparison, one refresh.

**3. Low, macOS: a worker the kernel stops mid-conversation can still be reported as WorkerUnavailable. The Mac-lane test does not exercise that path.**
- **Where:**
  - `ArchiveWorkerSession.cs:57-65,70-74`: CpuSpent runs before Finish.
  - `MacArchiveProcess.cs:52-62`.
  - `ArchiveWorkerProtocol.cs:41,51`: ReadExactly.
  - `MacArchiveProcessTests.cs:138-150`.
- **Scenario:**
  1. Real conversations throw EndOfStreamException when the SIGXCPU-killed worker's pipes close, so classification happens in the catch path.
  2. The kernel limit is applied only when `process.HasExited` is already true at that moment.
  3. XNU closes descriptors in proc_exit before the process becomes a reapable zombie. If the parent gets to CpuSpent inside that window, waitpid(WNOHANG) does not yet report the exit.
  4. proc_pid_rusage likely fails then too, so the stale sample stands. With a whole-second allowance the result is WorkerUnavailable again.
- **Test gap:** the new Mac test's conversation uses ReadToEnd, which returns normally at EOF. It only exercises the completed path, which waits for the exit.
- **Confidence:** reasoned from XNU's exit order, not observed.
- **Fix:** in MacArchiveProcess, wrap Output so that a read returning 0 first waits up to about 1 s for the process to exit. Make the Mac test's conversation throw on EOF, as the protocol does, and repeat it.

**4. Nit: FinishLinkComparison has no try/finally** (`MainViewModel.Operations.cs:932-952`).
- If a tab's Refresh, or the test hook, throws, the UI crash guard marks the exception handled (`App.axaml.cs:176-189`).
- The place then stays in `_linkComparisons` for the rest of the session: later archives only join Waiting and are never compared, and LinkedRefreshes never completes.
- The code this replaced completed its TaskCompletionSource in a finally.
- Fix: run the bookkeeping in a finally block.

**5. Nit: archives that waited are re-compared for a place no tab shows any more** (`MainViewModel.Operations.cs:943-948`).
- On a dead mount, this re-enters the hung folder once the comparison returns.
- Fix: drop the place when no tab shows it.

**6. Nit: test 3 can flake under load** (`ArchiveLinkedTabRefreshTests.cs:138-145`).
- The hold relies on the default 8 s hang threshold (AppServices uses `new DeviceIoScheduler()`), but it spans an awaited navigation (Navigate waits up to 12 s) on the shared headless dispatcher.
- Past about 8 s, the watchdog quarantines the held workers and starts replacements. The still-open archive tab is then refreshed before CloseTab, and `Assert.Empty(asked)` fails.
- Fix: use a long hang threshold for these tests.

**7. Nit: the new CPU unit tests are thin.**
- The theory at `ArchiveWorkerSessionDiagnosticsTests.cs:164` computes its expected value with the implementation's own formula.
- The macOS-shaped session test feeds Controlled an already-raised CPU figure, so for the session it is identical to the existing exit-137 test.
- The getter's wiring (exit code before and after disposal) runs only on the Mac lane.

**8. Nit: every process that signs any fixture still generates all 256 extra certificates** (`CabSignedFixture.cs:320`, `Extra.Value` evaluated for `Take(0)`).
- Guarding with `extraCertificates > 0` removes the cost and makes "never runs in the harness" true. It is another change to a harness input, so it falls under finding 1.

**Not regressions, for completeness:**
- Six distinct hung places still stop all link comparisons, because MaxThreadsPerDevice (6) counts quarantined workers. Every comparison also re-resolves the archive's own folder. Local I/O is unaffected.
- Tabs showing a nested archive are never refreshed by RefreshAffected, before or after these commits: ArchiveContainer is null when the container is itself an archive.

### Checked and found correct

**Thread affinity**
- `_linkComparisons`, Comparing, Waiting and the TaskCompletionSource are touched only on the UI thread. RefreshAffected runs from the posted OnJobFinished, and FinishLinkComparison runs from Ui.Post, which is always the Avalonia dispatcher.
- The lane lambda captures only an immutable array snapshot, `path` and `folder`. There is no data race.

**Coalescing**
- Dropping waiting archives after a match is correct. The refresh is issued after those jobs' OnJobFinished, and `ListingModel.Refresh` queues a follow-up refresh if one is already running (`_refreshAgain`).
- Skipping an archive already in Comparing is also correct.

**No tab missed relative to the previous code**
- The name filter only drops archive tabs that could never match: ResolveParent keeps the leaf and the comparison is ordinal. On APFS, case-only leaf differences never matched before either.
- Folder places compare realpath outputs, and macOS realpath returns the on-disk case.
- Deeper folders correctly do not match.
- Tabs closed or navigated away are excluded at finish.

**DeviceIoScheduler**
- The lane gets its own queue, its key cannot collide with any provider's device key, and the other HealthChanged and GetHealth users filter by their own keys. "/" is no longer reported for a hung comparison.

**Shutdown and LinkedRefreshes**
- Shutdown cancels queued comparisons and the finish path terminates.
- LinkedRefreshes completes on every path except a hang (documented), a synchronous throw from Io.Run, or finding 4.

**Test runs**
- Core session diagnostics tests: 23 of 23 pass on Linux.

**macOS exit code**
- 152 is what .NET reports: 128 + WTERMSIG. The launcher sets soft and hard RLIMIT_CPU equal and calls execve in place, so the exit status is the worker's. The runtime installs no SIGXCPU handler.
- Other worker exits: 0, 1, 64, 65 and 70 from managed code, 134 for aborts, 137 for kills, 153 for SIGXFSZ. Only a compromised worker could forge 152, and that swaps one refusal for another (BudgetExceeded instead of WorkerUnavailable). Nothing is published either way and no state persists.
- The monitor-kill path and the kernel-kill path where the conversation completed both classify correctly.
- The whole-second premise holds: CpuAllowance is 30 + 2 per MiB, capped at 7200.

**CabSignedFixture**
- I compared 400 certificates made each way on Windows. The structure matches exactly: v3, ecdsa-with-SHA256, issuer equal to subject, identical validity, P-256 key, no extensions. Serials are 8 or 9 bytes with the same distribution.
- The new certificates have a valid self-signature and HasPrivateKey is false. .NET's CreateSelfSigned is the same Create call followed by CopyWithPrivateKey.
- Nothing uses the extra certificates' keys.
- The harness's seeds never contain the extras. ExtraCertificates is used only by the Windows-only `CabinetTrustTests.RootGuard`.

### Not checked

- Nothing was run on macOS: the SIGXCPU stop, the XNU exit ordering in finding 3, the Mac-lane tests, and headless App tests there.
- The App tests ran only on WSL, not on CI.
- I did not run the manifest tool. Finding 1 is derived from its predicates and the actual diff.

My WSL copy, logs and scratch files are deleted. No processes were left running.

## 3. The verification review at `f7debcc13`

Verification review of the fixes after CAB candidate 3cf34ba85. I reviewed tip f7debcc13. `3cf34ba85..codex/cab-archive` holds 10 commits, not 12: 867310368, 0105d86a1, a0ad7aa1a, 538d7c5d2, c416c06d8, a772a9003, e8bfd0679, a684c8d78, faca09f30, f7debcc13. The other branch, codex/cab-f2-manifest, only carries the two manifest commits. Nothing was edited in the shared worktree; my detached worktree is removed.

**Bottom line:** no High or Medium defects. Three Low findings and three Nits. In two of the Lows the docs claim more than the code does.

### Findings

**1. Low: the decision reader still accepts a superseded decision if the later heading does not begin "Owner's decision".**
- Where: `eng/ArchiveReleaseManifest/CabPrelist.cs:178-191` (`ParseDecision`), `:243-248` (`DecisionHeading`) and `:260-261` (`DateLine`). The comment at `:174` and `ROUTE_BUNDLE_FORMAT.md:123` say such a record is "refused rather than read in part".
- Reproduced on the tip's tool with `--check-cab-listing --committed 2026-12-05T18:40:49+01:00`. The input was the committed `ROUTE_DECISION.md` plus an appended section dated 4 December that marks `osx-arm64` "Not listed". The tool exited 0 and said "both list CAB on win-x64, linux-x64, osx-arm64" for each of these:
  - "## Revised owner's decision"
  - "## Owner's revised decision"
  - "## Updated decision of the owner"
  - "## Owner’s<NBSP>decision (revised)"
  - a bold "**Owner's decision of 4 December 2026**" line plus table under "## Notes"
- Only a setext-style heading was refused, and only because it stays inside the section and makes a second date line.
- Also, lines such as "Decision date: …" or "Revised on …" are not counted as date lines.
- Fix: make "## Owner's decision" the record's last section (refuse any heading after it). Outside that section, refuse any line that is the decision table's header or looks like a date line. Add these shapes to `DECISION_CASES`.

**2. Low: the package-lane worker check does not tie the Linux and macOS lanes to the candidate.**
- Where: `CabPrelist.cs:921-928`. The docs claim it does at `ROUTE_BUNDLE_FORMAT.md:153-154` ("binds both to the release's own bytes") and `:172`.
- The Linux worker `FileCat` is the .NET apphost and the macOS `FileCatArchiveWorker` is the C launcher. Neither changes between commits:
  - `4c3eadbe…` appears in the Linux package lanes of 105, 074, 1e2, 2769, 3103, 8c59 and e5e4, in the c0ca probe, and as "apphost-r1280-linux" in `docs/validation/disk-space/source-manifest-r1298-progressive-main.json`.
  - `3b73d46b…` appears for macOS at 11cca275, 105, 074, c0ca and 8c59.
- Scenario: a stale 8c59 .deb, AppImage or app ZIP is left in the transfer folder. The lane runs it on the final checkout, and the same file is passed as `--package`. The receipt names the candidate, its package hash matches, and its worker hash equals the payload's, so the manifest accepts it. Only Windows is actually bound, because its FileCat.exe changes per commit.
- The composition probe is fine: its `appAssemblySha256` does change per commit.
- Fix: have each package lane record the SHA-256 of the FileCat.dll (and FileCat.Core.dll) it extracted or installed, and compare that with the payload's FileCat.dll. Alternatively, hash FileCat.dll inside each `--package`. Otherwise, correct the docs.

**3. Low (macOS): the new exit wait covers only the end of the worker's output; a failed write to its input races the same way.**
- Where: `MacArchiveProcess.cs:49` (`Input` is not wrapped) and `ArchiveWorkerSession.cs:57-66`.
- Scenario:
  1. The kernel's CPU-limit stop lands while the parent is writing a Read response (36 + 65,524 bytes, which can exceed the pipe buffer, so the write can block while the worker reads and spends CPU), or while a worker thread computes.
  2. The write fails with a broken-pipe IOException as soon as XNU closes the pipes. That is before the exit can be collected, which is the commit's own premise.
  3. `CpuSpent` sees `HasExited` false, and `ReportedCpu` keeps the short sample.
  4. With a whole-second allowance the user gets WorkerUnavailable ("conversation") instead of the CPU refusal.
- The window is narrower than on the read side.
- Fix: wrap `Input` the same way. On an IOException from Write, WriteAsync or Flush, wait up to `ExitWait` for the exit, then rethrow.
- Note: any further edit of MacArchiveProcess.cs breaks the blob pin in `EquivalentFuzzHelperFixChange` (`CabPrelist.cs:490-506`). The pin must be updated and re-justified, or the reused fuzz receipts are refused.

**4. Nit: the exit wait and the exit-code-to-`ReportedCpu` path are only tested on the Mac lane, and only probabilistically.**
- Where: `MacArchiveProcessTests.cs:138-158`, and `ArchiveWorkerSessionDiagnosticsTests.cs:135-142`, whose fake gets a precomputed CPU value.
- The session test passes without the wait unless the race happens in one of its three runs. It asserts only "CPU", which also matches the session monitor's "CPU, memory or output allowance" (`ArchiveWorkerSession.cs:114`).
- Fix: make `ExitAwaitingOutput` testable and use a child that closes stdout and then dies of SIGXCPU about 300 ms later (`sh -c 'exec 1>&-; sleep 0.3; kill -XCPU $$'`). Assert that Read returns 0 only once `HasExited` is true and ExitCode is 152.

**5. Nit: "tab navigated away while its place's comparison matches" is not pinned.**
- Where: `ArchiveLinkedTabRefreshTests.cs:189-226`.
- The navigated folder tab's place was being compared for `elsewhere.zip`, which it never shows, so nothing would be refreshed either way. Only the closed tab is really tested.
- A regression that refreshes the tabs captured in `RefreshAffected`, skipping only closed ones, would pass.
- Fix: hold a comparison whose place does show the archive, navigate its tab away, release, and assert it was not asked to refresh.

**6. Nit: the build-state stamp only describes the tool project's own build.**
- Where: `ArchiveReleaseManifest.csproj:9-15`; the comment says "while this tool and its FileCat.Core were built".
- With `-p:BuildProjectReferences=false` or `--no-dependencies`, a tool stamped "clean" copies a FileCat.Core.dll built earlier from a dirty tree. That DLL's version still names HEAD.
- This needs a non-default flag; an ordinary revert rebuilds Core.
- Fix: stamp and check FileCat.Core the same way, or reword the comment.

### Checked and found correct
- **App:**
  - Path resolution runs only on the "link comparisons" lane, through a resolver captured on the UI thread. Bookkeeping stays on the UI thread.
  - One comparison per place. Archives that wait are correctly dropped on a match, because `ListingModel.Refresh` queues a follow-up refresh.
  - The try/finally is right, places no tab shows are not compared again, and shutdown costs at most one extra cancelled round.
  - The lane's health is not announced, and no other health subscriber matches its key.
  - Nested archives use the outermost container, and non-nested ones behave as before. Nested spools are keyed by the outer file's change token, so a refresh re-reads.
  - The tests catch resolving on the UI thread, using the device queue, re-comparing unshown places and the missing nesting. They are not timing-dependent: the hold gate also holds replacement workers, and the lane has two workers.
- **macOS:**
  - The `ReportedCpu` rule is right: 152 is .NET's 128 + SIGXCPU, and the kernel limit is the allowance rounded up. The launcher execs the worker (its own failure exit is 65), and no product code exits with 152.
  - All Read paths go through the wrapper, and zero-length reads do not wait.
  - Cancellation, and reads after disposal, are handled.
  - A worker that closes stdout but keeps running costs one 1-second wait, is then reported unavailable and is killed.
- **Test-only changes:** the CabSignedFixture rewrite builds the same certificate fields as `CreateSelfSigned`, just without attaching the private key. The `> 0` guard stops the lazy list from being built, and the fuzz harness only uses `Build(cabinet)`. `Sleep(40)` covers two 15.6 ms clock ticks.
- **Manifest tool:**
  - Both CAB modes refuse a dirty checkout even with `--allow-dirty`. The tool's own commit, its FileCat.Core's commit and its build state are all checked.
  - The committed `ROUTE_DECISION.md` parses and is accepted.
  - Payloads are required and their FileCat.dll must name the candidate. The probe binding holds. The `..` pattern is fixed.
  - The input-equivalence rules from f7debcc13 apply to the fuzz cases only, name exact paths, and pin the right blob pairs (8c59 = 3cf3; the pinned final blobs are the tip's). Only `AppServices` references `MacArchiveProcess`, and the harness compiles none of the three test classes. Every path in `git diff --name-only 8c59e7765 f7debcc13` (453 paths) is permitted for the fuzz cases.
- **Ran on Windows (elevated shell), tool built with outputs outside the worktree:**
  - The tip's tool passes its clean and build-state checks there.
  - `test_manifest_cab_prelist.py`: 96 tests OK (376 s).
  - `test_manifest_edit_binding.py`: 15 tests OK.

### Not checked
- App tests were not run: the link cases are Linux/macOS only, and this shell is elevated, so the Windows nested case would refuse. The commit's mutation claims were not reproduced.
- Mac-lane tests were not run. XNU's ordering of pipe close against exit collection is taken from the commit's premise.
- The Windows Sandbox and macOS timing behind 538d7c5d2 and a0ad7aa1a was not reproduced.
- The packaging claims (no re-signing of the worker after the payload) were checked only by reading `publish.ps1`. The full final manifest could not be run because no final evidence exists yet.
- The independent fuzz-equivalence review that the docs require is not in the repo.

## 4. The last verification, at `a11a40d05`

All six findings are fixed, and each fix is correct. The fixes introduce no new defect. One Low gap of the same kind as finding 1 remains; it comes from the record's existing layout, not from the fixes.

I reviewed tip a11a40d05 (the six commits since f7debcc13). I built the tool there in my own detached worktree and removed it afterwards. On Windows both manifest suites pass: `test_manifest_cab_prelist.py` 101 tests OK, `test_manifest_edit_binding.py` 15 OK.

**Per finding**
1. **Decision reader: fixed, correct.** All five shapes I reproduced last round are now refused: "## Revised owner's decision", "## Owner's revised decision", "## Updated decision of the owner", the heading with a no-break space, and the bold line under "## Notes". A setext or HTML heading after the decision, or a decision table header, route row or date line before it, is refused too. The committed `ROUTE_DECISION.md` is still accepted.
   - **Remaining gap (Low).** The "Routes requested" table (`ROUTE_DECISION.md:9-13`) has its own "Owner's decision" column. Reproduced: I changed osx-arm64's cell there to "Not listed" and left the decision section at "Listed". `--check-cab-listing` exited 0 and listed CAB on all three routes.
   - Why: the rule at `CabPrelist.cs:204-215` compares a row's first cell with the decision's route name. "`osx-arm64`" does not match "`osx-arm64` (APFS)", so the request table's rows pass unchecked.
   - Scenario: the owner withdraws macOS, the implementer updates only that column, and the manifest still certifies osx-arm64.
   - Fix: require each row's "Owner's decision" cell to agree with the section's answer, or remove the column from the record.
2. **Package lanes: fixed, correct** (`CabPrelist.cs:979-998` and `1022-1025`). The receipt's `appAssemblySha256` must equal the payload's FileCat.dll, and the extraction inventory must name and retain that file. Package receipts must now carry these new fields.
3. **Input-side race: fixed, correct.** `ExitAwaitingInput` (`MacArchiveProcess.cs:321`) covers Write, Write(span), WriteAsync, Flush and FlushAsync; WriteByte and BeginWrite go through them. The fuzz pin now names the tip's blob, 235f0976.
4. **Deterministic stream tests: fixed.** The five tests fail by design without the exit wait.
5. **Tab moved away while its place matched: fixed.** The new test catches a refresh of the tabs as they were when the job finished.
6. **Build-stamp wording: fixed.** The csproj comment and the docs are now accurate.

**`--no-renames`:** correct. No path was renamed between 8c59 and a11a40d05; the diff is still 453 paths, and every one is permitted for the two fuzz cases.
