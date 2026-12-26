# Post-1.1.0 macOS arm64 solution regression

**Date:** 2026-12-15. **Source:** `2b7d53dee035e72b784b01a61ca04ca44b3f2399` on `codex/post-1-1-implementation`, based on reviewed `d3ff2373b`. This covers the later ecryptfs save-retry delta as development source evidence. It does not qualify an installed feature candidate.

## Artifact, host and command

An isolated source archive copied from the requested worktree was 207,184,770 bytes, SHA-256 `3a6b43d5b14c41bd424e6ca77f67fb7884df0c681201212be820a30f56c4687e`. The hash matched before extraction on `Mareks-MacBook-Pro.local`, macOS 27.2.1 arm64. Ordinary `benny` UID 501 ran .NET SDK 10.0.101 with the user's NuGet cache and the SDK on `PATH`. Restore succeeded for all 30 projects. No FileCat test process ran as root or as a Windows administrator.

From the isolated source directory, the solution command was `dotnet test FileCat.slnx --no-restore -m:2 -p:RuntimeIdentifiers=osx-arm64 -p:RestoreLockedMode=false -p:NuGetAudit=false -p:UseSharedCompilation=false --logger "trx;LogFilePrefix=full-2b7d53" --results-directory <task>/results --verbosity minimal`. It ran from `2026-12-15T08:36:39Z` to `2026-12-15T09:48:50Z`. Its exit code was **1** because of one Terminal test assertion; all seven project TRXs were produced.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,003 | 519 | 0 |
| Application | 25 | 22 | 0 |
| Core | 13,443 | 721 | 0 |
| Platform.Windows | 433 | 2,482 | 0 |
| Remote | 2,643 | 195 | 0 |
| Rendering | 1,140 | 17 | 0 |
| Terminal | 398 | 681 | 1 |
| **Total** | **22,085** | **4,637** | **1** |

The App test assembly SHA-256 was `db0c78d9ae84350b68eb43a7b535f73e29763a29fdbd2c9f6d585bb8bb80a7ef`; its 4,003 passing tests ran unelevated. The complete [receipt and all nine TRXs](../../.tmp/post-1-1-tests/mac-full-2b7d53/extracted/receipt.json) are retained in the ignored worktree directory. The copied evidence archive SHA-256 is `16594ef5e0a3ebfa3e4498f0568e0c23936858f6e4772522b9372337415b7431`. Every TRX and log hash in `receipt.json` was checked after extraction.

## Terminal finding and affected rerun

`TerminalCommandTests.Actual_command_shell_passes_names_and_uses_the_captured_working_folder` checked the literal working-directory spelling. On macOS, the test created its folder beneath `/tmp`, which resolves to `/private/tmp`; the command shell reported the resolved path. `/tmp` and `/private/tmp` both reported device/inode `16777232:114240488`. The test now compares the directory's filesystem identity, using the Windows volume/file identity on Windows and the Unix device/inode with links followed on Linux and macOS. This preserves the argument checks and verifies that the command actually used the captured directory.

Only this test source was overlaid in the Mac snapshot after the original solution build: SHA-256 `3ae0e3d2c92d5df7a40a4c4b5f6a03807792ef0dd9dc25670f0d9176cccddfe2`. After the solution command exited, the test was rebuilt and the named case passed **1/1**, exit 0. The whole Terminal project then passed **399**, skipped **681**, failed **0**, exit 0, with rebuilt Terminal test assembly SHA-256 `62493ef06ccd005686dba943a15cbbfb29b468ed3eaa14c65eb06047761025a3`. The focused and whole-project TRX hashes are `eebd99753241d005163d74571eb7cbd2a6160cea18c257f27795b2a43adb95aa` and `f7800f0075f09ad6b43ccd1f9d0bfe8f7931a99ebc4f2e83494266c72aa38e35`. This is a per-project closeout, not a single exit-0 solution invocation from the amended test source.

The receipt archive was copied and hash-checked before cleanup. The exact `/private/tmp/filecat-full-solution-2b7d53-20261215` tree (3.3 GB) and the local 207 MB source-transfer copy were removed. The pre-existing Mac `fc-winarm64` VM and Windows `FileCat-FQ-W11` VM remained running. Signed and installed candidate checks, the Linux Mint/Cinnamon ecryptfs route and O's direct ecryptfs admission gate remain open.

## Branch diff review

The branch diff was rechecked against the [A–O plan](../design/FILECAT_POST_1_1_IMPLEMENTATION_PLAN.md), [independent A–M review](POST_1_1_PLAN_REVIEW_2026-12-14.md), [status](../IMPLEMENTATION_STATUS.md), [owner timing and carry-over decisions](../release/1.1.0/FILECAT_1_1_GO_COVER_SHEET.md), relevant [Registry](../adr/ADR-09-registry-representation.md), [platform](../adr/ADR-12-platform-adapters-and-packaging.md) and [privileged-broker](../adr/ADR-14-privileged-broker.md) ADRs, and the [permissions acceptance ledger](../design/FILECAT_PERMISSIONS_ACL_IMPLEMENTATION_PLAN.md#9-acceptance-ledger-risks-and-decisions). The review found and fixed the macOS Terminal test-path assertion above. The default release build still excludes staged later-release capabilities, and the protected signing workflow still selects no unchosen feature line. The ecryptfs volume type is still refused for state writes pending O's lower-store binding and installed-route checks. DEC-03 remains in force; DEC-14 remains scoped to 1.0.0. `git diff d3ff2373b --check` and `python eng/ci/gitlab/generate.py --check` passed after the documentation update.

## Later source checkpoint and affected closeout

The requested worktree at source `fdb8d476bb04b46a99fc5fe189adfb57ff0e0280` was copied as a 207,192,758-byte archive, SHA-256 `e6b7e545b1b75d52ad2c25fbcec331ba0a2becfa70186459b15e89f05fb67795`. The same hash was verified on `Mareks-MacBook-Pro.local`, macOS 27.2.1 arm64. Ordinary `benny` UID 501 used .NET SDK 10.0.101. Restore succeeded for all projects. The isolated source ran `dotnet test FileCat.slnx --no-restore -m:2 -p:RuntimeIdentifiers=osx-arm64 -p:RestoreLockedMode=false -p:NuGetAudit=false -p:UseSharedCompilation=false --logger 'trx;LogFilePrefix=full-fdb8d476' --results-directory <task>/results --verbosity minimal` from 2026-12-15T11:03:04Z to 13:11:25Z. App ran unelevated. The command exited **1**; all seven project TRXs were produced.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,003 | 519 | 0 |
| Application | 25 | 22 | 0 |
| Core | 13,442 | 721 | 1 |
| Platform.Windows | 433 | 2,484 | 0 |
| Remote | 2,756 | 82 | 0 |
| Rendering | 1,140 | 17 | 0 |
| Terminal | 399 | 681 | 0 |
| **Total** | **22,198** | **4,526** | **1** |

The sole failure was `TruthfulOutcomeTests.A_file_in_use_is_retried_automatically_before_asking`: its `DateTime.UtcNow` deadline raised `TimeoutException: Running` in an 888 ms test result. The test wait now uses monotonic `Stopwatch` time. The review also found that the O retry gate could defer an identically worded private state-volume failure on macOS, although O's bounded deferral is Linux-only. Commit `f1609e712d3eb422be14fdcc6aa94acada31295d` scopes that deferral to Linux, preserving immediate retries on macOS and Windows. The two Linux gate models remain platform-independent; a new case checks the non-Linux behavior and host default.

After the full command exited, only those three files were overlaid into the same Mac source tree. Their SHA-256 values were checked against the worktree: retry gate `9401b15b3022443af0caf7166ae000068b3014e91933d1d8f1482ba3464e24f8`, App test `da58bccf3b14e6d7d0a98386bd849b5833926c41909eb7dba42e3b7ac25e73d8`, Core test `8adcda0d7d191e2fd44603466bbfd456b7f46f42e7fc5c30ab3eb288436d8213`. The named Core case passed **1/1**, exit 0. `StateSaveFailureTests` passed **6**, skipped **1** Linux-only case, failed **0**, exit 0. The rebuilt Core and App test assembly hashes were `6c01d311b791caa23d04656d67edf1f9c27c52672fd883a27f309856e667052f` and `2129abe4120bb0faefd2692f7b9f5227ae41ff8a96d936a0570ff068e25021bb`. This is a per-project closeout, not a single exit-0 solution invocation from the amended source.

The [local receipt](../../.tmp/post-1-1-tests/mac-full-fdb8d476/receipt.json) includes the host, source and overlay hashes, exact command, nine TRXs, logs, exit codes and file hashes. Its copied evidence archive SHA-256 is `7876a2f7fdd654a657980e7724446e5e27e208b3d59da96114f84808d7604bb6`; the archive and all nine TRXs were hash-checked after transfer. The 3.1 GB Mac task tree and its exact transfer files, plus the 207 MB local transfer ZIP, were removed. The pre-existing Mac ARM64 VM was left intact and running. This source regression does not qualify a signed or installed candidate, the reported Mint/Cinnamon ecryptfs route, or direct ecryptfs state admission.

The final branch-diff review compared the correction and evidence with the A–O plan, status, independent A–M review, 10 December owner timing, 9 December carry-over rule, relevant ADRs and the permissions acceptance ledger. The two findings above were fixed and their affected checks rerun. The release build still excludes staged later-release capabilities; H remains proposed for the next UX batch, N awaits an owner scope decision, and O remains a next-candidate issue without ecryptfs admission. The protected workflow still selects only the existing 1.1.0/1.1.1 RC lines. DEC-03 remains in force and DEC-14 is limited to 1.0.0. `git diff d3ff2373b --check` and `python -B eng/ci/gitlab/generate.py --check` passed.
