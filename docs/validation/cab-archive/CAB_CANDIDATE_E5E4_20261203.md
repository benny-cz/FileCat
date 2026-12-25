# CAB candidate e5e4: a worker start-up defect, its fix, and the requalification (3 December 2026)

Candidate `e5e4a4f476d8cf620c65c4773e82c294ecf016a7` (tree `66a39776dda9ec733bd4f275f16c2e20243ed7d9`) supersedes the
xUnit candidate 3103 (`31033975d`) and the fuzz and matrix W candidate 2769 (`2769443cd`). It changes Core and Archives,
which the fuzz harness and CabInterop compile, so nothing of 3103 or 2769 carries to it: every lane runs again, the Linux
fuzz campaign included. The evidence of 3103 and 2769 committed earlier stays as records only.

## 1. The defect

The standard-user installed route of candidate 3103 (Windows Sandbox, the installer's app on an NTFS virtual disk) lost
its first attempt. Its first test, `ArchiveZipWorkerNativeUiTests.Actual_workers_create_change_and_edit_a_ZIP_where_a_ZIP_route_is_composed`,
was the run's first launch of the freshly installed worker. The job failed after 35 seconds with:

> This archive needs more memory or expanded data than FileCat currently allows for writing. It remains read-only (a.zip).

The in-sandbox retry passed 13/13 (that test took 9.9 s the second time). Two defects:

- **D1, the start-up.** `ArchiveWorkerSession` counted the idle allowance (30 s) from the worker's launch. A first start
  on a busy computer, while antivirus software scans the newly installed runtime of about 250 files, took longer than
  that before the worker's hello. The archive writing plan measures the idle rule as "time since protocol progress".
- **D2, the classification.** Running out of time raised `BudgetExceeded`, whose text says the archive needs more memory
  or expanded data and stays read-only. The plan's error table (archive writing plan §11.7) gives a worker timeout the
  text "FileCat stopped processing this archive safely. No replacement was published." (`WorkerUnavailable`).

The installed routes of earlier candidates (074, 105, 1e2) also lost their first attempts, to UI timeouts in the same
first worker-using tests. The routes' second attempts passed, and those runs called them "initial" and "warm".

## 2. The fixes

| Commit | Change |
|---|---|
| `569e6475a` | D1: a start-up allowance of 2 minutes (never shorter than the idle allowance) from launch to the conversation's first progress; the assessment and transform conversations report progress at a valid hello, so the idle allowance governs every phase after it. D2: start-up, idle and wall overruns raise `WorkerUnavailable` with the phase in `archiveWorkerPhase`; CPU, memory and output overruns stay `BudgetExceeded`. Finding 4 of the post-review verification: F4 on a member of an archive listed through a folder link no longer builds a second index (both providers find the open listing through `ArchiveLocalPath.Matches`). Finding 5: the `cab-trust-answer` seeds gain the two CAB-S-37 rows (a cabinet without a signature whose catalog check the helper declined with 0xA0CA0001 or 0xA0CA0002). The plans' time limits are updated. |
| `cc857a776` | The independent review of `569e6475a` (read only) found no High or Medium defect. Its Low findings and nits are fixed: a worker that the kernel's CPU limit stops between two monitor samples is `BudgetExceeded` (a processor time at the allowance counts, on the conversation's failure path as well); a listing's folder is resolved only for a listing of the reviewed archive's file name whose revision is the reviewed bytes, so an unrelated listing on an unreachable network mount is never touched; the timeout text names its phase; a timing window of one test is widened. |
| `e5e4a4f47` | Main `15429b10f` (dropdown dismissal, the creation dialog's compression method row) merged. The CAB rows keep their place and texts (UI_TEXT.md §3); main's method row is hidden for a cabinet; the level box is now named "Compression level". |

Tests: `ArchiveWorkerSessionDiagnosticsTests` (a slow start completes within the start-up allowance; out of time before
and after the first progress is a worker timeout; CPU and memory overruns, and a worker the kernel stopped at its CPU
allowance, are resource refusals), the stalled-assessment theory of `ArchiveAssessmentClientTests` (now
`WorkerUnavailable`, phase `idle`), and `ArchiveLinkedEditIndexTests` (Linux and macOS: a cabinet and a ZIP listed
through a folder link keep one index). Mutants of the old behavior fail them: the idle clock from launch (2 failures),
timeouts as `BudgetExceeded` (3), the old listing lookups (2, on Linux) and the old CPU classification (2). Eleven
inventory rows were added (WP-W8 and WP-W10); the inventory has 1,262 cases.

Before the freeze, on the merged tree or its parent: the Core archive, CAB and ZIP tests on Windows at medium integrity
(4,181 passed, 0 failed) and on Linux (4,697 passed; the 2 failures were a test copy without
`docs/validation/cab-archive/CORPUS.json`), the App archive, CAB, ZIP and edit tests on Windows at medium integrity
(1,069 passed, 0 failed), and the CAB validation scripts' tests (57 passed).

## 3. Other findings of the 3103 lanes

- **The Windows structured lanes of 2769 (test tooling).** The chain started `run_structured_lanes_windows.ps1` with
  Windows PowerShell 5.1. Its `Start-Process -PassThru` loses the targets' exit codes, so a clean cab-read pass (nine
  complete reports, no failure) was called failed. Every earlier passing Windows pass had used PowerShell 7. The nine
  targets, sharing the host with other lanes, also reached 3.911 of 4 CPU-hours at 1.15 times the floor in wall time.
  The candidate's Windows lanes run the runner under PowerShell 7 with 1.35 times the floor (the campaign's margin).
- **WP-S1-SANDBOX.** With the sandbox's networking off, its SMB server bound no transport, so `\\localhost` refused
  every connection (a loopback probe confirmed it; with networking on, the administrator and a medium-integrity standard
  user both reached the share). With networking on, the lane's two required opt-in cases passed 2/2 at 3103 (receipt
  `WP-S1-SANDBOX-win-x64-3103.json`), the first lane run of both. W-02's live-SMB save-copy case then failed with error
  6832, because the sandbox's container C: refuses transactional opens of the test's capture. The lane's sandbox now
  puts the user's temporary folder and the share on an NTFS virtual disk (T:), and maps the SDK and the build read-only
  instead of copying them. A validation run at 3103 passed the lane 2/2 and W-02 1/1, and took about a minute in the
  sandbox instead of 25.

## 4. The requalification

| Platform | Lanes |
|---|---|
| Windows | matrix W's writer; the five suites; scale; budgets; the portable package and its route; the ten formats' native selection; the CAB native job lane; the installer and its standard-user route in Windows Sandbox; the composition probe; WP-S1; WP-S1-SANDBOX with W-02; the structured-mutation floors; the cross extraction of the macOS and Linux writers' cabinets and matrix W's comparison |
| Linux | the fuzz image, its seeds and canary, the short runs, the long campaign (at two slots during the other lanes, then five); the four suites; scale; budgets; matrix W's writer; the .deb and AppImage and the package route; the ten formats' native selection; the CAB native job backend; the composition probe |
| macOS | the four suites; scale; budgets; matrix W's writer; the app package, its route and launcher; the ten formats' native selection; the CAB native job backend; the composition probe; the structured-mutation floors |

The 2769 campaign was stopped (9.35 sealed CPU-hours, five runs in progress not credited); the other worker's campaign
on the same guest was not touched. The 2769 structured lanes on the Mac (six of ten groups passed) and on Windows were
stopped. Two findings of the post-review verification that had been listed as known limits (4 and 5) are fixed in this
candidate, so the route has no known limit from it. Nit 3 (a probe queued without a token) stays as the verification
recorded: harmless.

## 5. Results so far (3 December 2026, 19:10 UTC)

**Matrix W.** The three 43-cabinet writers (Windows, Linux, macOS) and Windows' cross extraction of the other two
writers' cabinets (41 each) passed, and the five-report comparison passed (43 cabinets per machine, 41 cross-extracted,
129 rows, every required extractor cell passed or matched a named expected difference). The committed reports in
[runs/WP-W10-interop-e5e4](runs/WP-W10-interop-e5e4/) are role-only copies (paths of the validation folders become
`{validation}`; cabinet and extractor results unchanged), and [cabw-interop.json](runs/WP-W10-interop-e5e4/cabw-interop.json)
(SHA-256 `3654e124c0296cf0b085e36d6e617a9744b26ce32f298035bdd6f7693079da65`, LF) is the comparison run again over
those copies; it is identical to the comparison over the raw reports apart from the report names and hashes.

**Windows structured-mutation floors (§13.6, 4 CPU-hours per group).** cab-read 4.797, cab-embedded 4.922, cab-write
5.399, tar 6.306, compressed 5.396, sevenzip 5.206, rar5 4.92, cab-trust 4.797 and zip 6.134 CPU-hours passed. The
shared group's first pass reached 3.975 CPU-hours (73.6 % CPU on the loaded host), and the runner's verification of it
had failed for a tooling reason: in the candidate's own runner script a PowerShell `if` expression turned the one-item
list of skipped targets into a string, and splatting a string passes its characters, so the Unix publication route
(which the Windows lanes skip by design) was not skipped. A second pass (10 targets, 300 seconds each, new random
seeds) ran, and the verifier checked both passes together, as it is built to: 4.671 CPU-hours, passed. Both failed
verifications are kept with the evidence.

**The Linux campaign.** The driver and the .NET harness of a libFuzzer pair hand every input over pipes; spread over
the guest's vCPUs, each handoff woke a halted vCPU through the loaded host, and four runs ran at 0.55 to 0.68 CPU,
below the 0.74 that the campaign's margin (wall time = 1.35 × floor) needs. From 08:43 UTC each pair runs on one
vCPU (CPU affinity only; the fuzzing is unchanged): the same pairs then ran at 1.0 CPU with 3.5 times the executions.
`cab-trust-answer-long-e5e4-1` had lost too much time before that and its seal was refused (7,949 of 9,000
CPU-seconds); its replacement is queued. All 11 runs of the `cab-read` family are sealed, and the candidate's verifier
found the family at 34.558 CPU-hours, every target at 2.955 or more, and all eleven reach counters above 1,000
(`CABR-fuzz`). The campaign continues.

**macOS structured-mutation floors.** cab-read 4.787, cab-embedded 4.578, cab-trust 4.564, zip 10.055, cab-write
5.976, shared 5.871 (all eleven targets), tar 10.336, compressed 6.327, sevenzip 4.805 and rar5 4.658 CPU-hours passed;
the verifier run again on Windows over the copied evidence gave the same figures. Both platforms' lanes are committed
role-only in [runs/WP-X1-structured-win-x64-e5e4](runs/WP-X1-structured-win-x64-e5e4/) and
[runs/WP-X1-structured-osx-arm64-e5e4](runs/WP-X1-structured-osx-arm64-e5e4/): each evidence tarball is repacked with
the same members and bytes except `machine.txt` (host name and account paths made roles), the candidate's verifier ran
again over the repacks with the same targets, calls and CPU as over the raw evidence, and `SHA256SUMS.raw` lists the raw
tarballs, which stay where the lanes wrote them.

**Four campaign runs refused after a VM freeze.** At 18:18:37 UTC four runs (`cab-host-reader-long-e5e4-2` and `-3`,
`pe-cabinet-locator-long-e5e4-1` and `-2`) wrote a libFuzzer timeout unit in the same second, and their seals refused
them (a run with a timeout unit is not clean; the first had 13,887 CPU-seconds). One of them, with a 2-second timeout,
reported a timeout after 15 seconds: the driver's alarm thread itself had not run. The VMware log of the guest shows
USB storage devices reconnecting on the host at 18:16:46 to 18:16:54 and the guest tools' heartbeat silent for 12
seconds at 18:18:27, back at 18:18:34: the host froze the whole guest. Each of the four units, replayed once through
the same sandboxed driver (`run_fuzz_guest.py --replay-file`), ran in 67 to 143 ms with no unit: no finding. The four
runs are not credited; replacements with new seeds are queued (`cab-host-reader-long-e5e4-4` and `-5`,
`pe-cabinet-locator-long-e5e4-4` and `-5`).

**Superseded by candidate 2c65.** On 4 December the `zip-archives` runs stopped on the fuzz oracle, which counted the
ZIP profile's intended refusal of a stage whose member content forms a second possible end record as a writer failure.
The oracle fix and main `83d6c571d` make candidate 2c65; its [record](CAB_CANDIDATE_2C65_20261204.md) describes the
finding and how the other families' e5e4 transports carry over.
