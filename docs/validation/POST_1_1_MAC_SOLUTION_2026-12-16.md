# Post-1.1.0 macOS arm64 solution and affected closeout

**Date:** 16 December 2026. **Branch:** `codex/post-1-1-implementation`. This is development-source evidence. No protected next-feature candidate ref or version has been selected, and these checks do not qualify a signed or installed package.

## Original seven-project run

Source commit `a939bc1767200679644cb231d55f62b7072ea4f2` was archived from the requested worktree. The 197,124,978-byte archive had SHA-256 `9cd816e2af6d4265691d1f5241ff64c520e953efacc14db3946d50ad667c11a9`, verified after transfer to `Mareks-MacBook-Pro.local`, macOS 27.2.1 arm64. Ordinary `benny` UID 501 used .NET SDK 10.0.101 and an isolated home and temporary directory. Restore succeeded. The preexisting `fc-winarm64` QEMU VM was left running and was not used for this Mac-host test.

The solution command was `dotnet test FileCat.slnx --no-restore -m:2 -p:RuntimeIdentifiers=osx-arm64 -p:RestoreLockedMode=false -p:NuGetAudit=false -p:UseSharedCompilation=false --logger 'trx;LogFilePrefix=current-a939bc176' --results-directory <task>/results --verbosity minimal`. It began at 08:37:50 UTC, finished at 10:37:32 UTC and exited **1**. All seven TRXs were produced; App ran unelevated.

| Project | Passed | Skipped | Failed | Interpretation |
| --- | ---: | ---: | ---: | --- |
| Application | 25 | 22 | 0 | Complete |
| Remote | 2,643 | 195 | 0 | Complete |
| Platform.Windows | 433 | 2,484 | 0 | Complete on Mac with Windows-only cases skipped |
| Terminal | 399 | 681 | 0 | Complete |
| Rendering | 1,139 | 17 | 1 | One timing-sensitive fixture; closed below |
| App | 2,930 | 460 | 0 | **Incomplete**: its child was stopped before the suite finished |
| Core | 13,440 | 724 | 3 | Three APFS mode-assumption cases; closed below |

The App child was stopped after a long quiet interval. Retrospective log output showed that the child had still been progressing; the stop was premature. xUnit logged a fatal test-process exit code 143, then reported the completed 3,390 cases as “Passed.” This is **partial App evidence**, not a passing App project or a passing full solution. Earlier complete ordinary-user Windows, Linux and Mac App receipts retain only the unchanged checks allowed by the owner's carry-over rule. At this checkpoint, a full current-source Mac App run remained open; its later closeout is below.

The untouched run was packaged before any source overlay. Its copied evidence archive SHA-256 is `30a7f5a08a1604b7e3e626777746b47331f7a90dd00fa3e58ca16effc9c3ad72`. The [local receipt](../../.tmp/post-1-1-tests/mac-solution-current-20261216/receipt.json) verifies the archive, all seven TRXs, seven original test assemblies, logs, source hash, host and exit code.

## Rendering and Core review correction

`PrivateIoNonresponseRequestsCancellationButRetainsItsActualWork` held its native request for at most 25 seconds while waiting for an eight-second health threshold and a status callback. On a loaded host the timeout can release the request before the assertion observes cancellation. Its `finally` assertion also masked an earlier status failure. The test now holds the request for up to two minutes, releases it on every exit, uses monotonic elapsed time for the status deadline and preserves the original assertion if the status does not arrive. No product I/O policy changed. The overlaid test source SHA-256 is `cd7bc50ffa9d41eeab461b094c2bf6d06426c31e4af7f9ef4e4db07ddc18ee7a`.

`New_member_mode_omits_special_bits_but_native_review_still_detects_their_change` expected every requested Unix special bit to survive `File.SetUnixFileMode`. On this APFS host the native mode retained the set-user-ID and sticky bits but cleared set-group-ID; the three expected modes exceeded the observed modes by `0x400`. The test now compares FileCat's captured native mode with the mode the filesystem actually retained, requires ordinary permission bits and at least one special bit, and still verifies that changing those bits triggers `SourceChanged`. No archive implementation changed. The overlaid Core test source SHA-256 is `870dc1e75b4c837d066d4519f6c0a03c725d5ba379ff4b4448fe219cac7ef6c1`.

Both source overlays were hash-checked in the same isolated Mac tree **after** the original evidence archive was copied. The corrected Rendering case passed **1/1**, then the full Rendering project passed **1,140**, skipped **17**, failed **0**, exit 0. The three corrected Core cases passed **3/3**, exit 0. The rebuilt Rendering and Core test assembly SHA-256 values were `9dc3388b3fc8a920341306008c92d0828a6e3f7c04807ae132d5bef123207ead` and `cfb933c3572868a2b81363226b186caa342cd4ee9f5ca6c08daf1079c160f438`. The [closeout receipt](../../.tmp/post-1-1-tests/mac-solution-current-20261216/closeout-receipt.json) verifies all three TRXs and these source and assembly hashes. Its copied evidence archive SHA-256 is `302556c0828dba7f3673b54157e1e43b2ab74406c9a99ed3ff723193c6396466`.

After the Mac tree was removed, the Core test comment was corrected to name the cleared bit as set-group-ID. That comment-only edit changed the worktree source hash to `ef4d23a7432139f57bddf133c857c1d7270f2beb831c0163787ed4b237312160`; the executed assertions and assembly are unchanged.

This is an affected-test closeout, not a second exit-0 seven-project solution invocation. At this checkpoint, a full current-source Mac App project and an installed candidate remained open. No new permission route, ecryptfs release admission, Flatpak publication or later-release capability is enabled by these tests.

## Cleanup

The isolated `/private/tmp/filecat-post11-mac-solution-20261216` tree occupied about 3.5 GiB. The first exact-path cleanup removed most of it but stopped at two task-owned directories whose test ACL denied deletion. After verifying their ownership and location, those ACLs were removed; a guarded second pass removed the remaining 69,356 KiB. The tree is absent. Both evidence archives had been copied and hash-checked before cleanup. The preexisting Mac `fc-winarm64` VM remained running at PID 39837.

## Later full App and Core projects

Source `7fd80d91b4637b01732b6b8f5e459d5aa7ac138d` was archived from the requested worktree. Its 197,134,611-byte archive had SHA-256 `7ae1bfe6812394eb2d725a2f2491df4445e156a102fbb194b2dc5d6b993d995f`, verified on `Mareks-MacBook-Pro.local`, macOS 27.2.1 arm64. Ordinary `benny` UID 501 used .NET SDK 10.0.101, an isolated home and temporary directory, and low-priority processes. Restore and build succeeded. The App and Core projects ran separately from that same archive, without changing its source between them. The later planning-only R document commit changed no product or test source.

The complete App project exited **0** at 11:59:46 UTC: **4,010 passed, 519 skipped, 0 failed** across 4,529 cases. Its test assembly SHA-256 was `4eeaeacf3c5428b23de1f8a1a2fcf540b640cfce4aa8fa78ef679b80b6263cba`, and its TRX SHA-256 was `0e419613a866d6aac1df41755d40de3dd2d78d9cbc28588a2ad763ade3928df5`. This closes the earlier partial App project on the recorded development-source Mac route; it is not installed-package or signed-candidate evidence.

The complete Core project exited **1** at 12:58:48 UTC: **13,441 passed, 724 skipped, 2 failed** across 14,167 cases. `ConflictReviewTests.Only_a_destination_that_is_to_be_replaced_is_reviewed(policy: Skip)` failed its 20-second wall-clock deadline after a reported 754 ms test duration. `ListingModelTests.A_refresh_asked_after_partial_rows_swap_waits_for_that_generation_to_finish` failed the shared 10-second wall-clock wait after a reported 833 ms. Those durations are inconsistent with the intended deadlines and support replacing test elapsed-time checks with a monotonic clock; they do not prove an underlying product defect or the exact cause of the clock discontinuity. The original Core test assembly SHA-256 was `4681c31d961a240e4d1108f1d720650cdfcb6eb4816534dd0d8fcfb4d1c305ac`, and its TRX SHA-256 was `ffec344a99ba450b4604236ac01cdeff2f077c984d0e086065dcc10a54d57d92`.

Before any overlay, the original App/Core logs, TRXs, test and product assemblies and run scripts were packaged and copied. The evidence archive SHA-256 is `3d23507343c724d5da5d87ad9e3b5ced2e4f6f786584793ff35f680f02a83713`. The [local original-run receipt](../../.tmp/post-1-1-tests/mac-app-current-20261216/receipt.json) verifies the source archive, host, user, architecture, project exits, both TRXs, both test assemblies and 23 packaged file hashes.

## Monotonic test-clock closeout

The two `ConflictReviewTests` job waits and the shared `TestDispatcher.WaitUntilAsync` now measure elapsed time with `Stopwatch`. This preserves their 20-second and caller-supplied time limits across wall-clock adjustments; no product I/O path changed. The overlaid `ConflictReviewTests.cs` and `TestSupport.cs` source SHA-256 values were `61769f0ebd4f92062aa82377d6cd4df5720531b18dcdb1d471ddecb33eca1ce0` and `8f159f66d4d8c32d859e6b3eb53dd60a0d4d577c5a07223e3924398017fc1750`. The copies were verified in a separate overlay directory while the original Core suite ran, then applied to the same Mac source tree **after** its complete evidence archive had been copied and locally verified.

The affected-class filter ran `ConflictReviewTests` and every class calling the changed wait helper, including listing, entry-store, hidden-inventory, metadata-order, mount-queue and reparse-policy tests. It exited **0**: **267 passed, 15 skipped, 0 failed** across 282 cases. The rebuilt Core test assembly SHA-256 was `aeb19f59552e544638de6f0e3a7d6c3b4b095593bb9902491f7455e4fcde2acb`; the product `FileCat.Core.dll` remained byte-identical to the original run (`62564aa5374a0e4f462c235a9ea54f28740e0d3388b06473c27c1544f93b1d78`). The focused TRX SHA-256 was `e26887a3ce8bf970bef77835c0e21451f0e80ac38ac869d54078a8e1820bfa40`. The copied closeout archive SHA-256 is `3afc64fa67a209ab7817c775c261dda31db2b18508d0d74e2cfef8648713ce0c`; its [local receipt](../../.tmp/post-1-1-tests/mac-app-current-20261216/core-monotonic-receipt.json) verifies the source overlays, run filter, test and product assemblies, TRX and host.

This is a full App pass and an affected Core correction against a complete original Core run, not an exit-0 seven-project Mac solution invocation from the amended test source. The earlier complete ordinary-user Windows and Linux solution passes retain their recorded scope under the owner's unchanged-evidence rule. The owner-selected candidate, signed and installed routes, and the remaining native gates stay open.

## Later cleanup

The guarded exact-path cleanup removed the isolated `/private/tmp/filecat-post11-mac-app-20261216` tree after both archives were locally hash-checked. It reported 2,439,268 KiB of task data removed; a follow-up check found no tree or task process. The local 197 MB source archive was also removed after receipt verification. The preexisting Mac `fc-winarm64` VM remained running at PID 39837.

## Current-source seven-project solution closeout

Committed source `a20046ac06e7528c4d365f63da0c66e25c8c79db` was archived from the requested worktree. The 197,134,947-byte source archive had SHA-256 `a5603316abf0a9d1e29098cd661a8aec72930de4f62369e0b05ab481151591ac`, verified before extraction on `Mareks-MacBook-Pro.local`, macOS 27.2.1 arm64. Ordinary `benny` UID 501 used .NET SDK 10.0.101, an isolated HOME, XDG paths and short private TMPDIR, and `nice` 10. Restore succeeded. The single `dotnet test FileCat.slnx --no-restore -m:2 -p:RuntimeIdentifiers=osx-arm64 -p:RestoreLockedMode=false -p:NuGetAudit=false -p:UseSharedCompilation=false` invocation started at 14:03:46 UTC and finished at 14:58:06 UTC with **exit 0**. App ran unelevated.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| Application | 25 | 22 | 0 |
| Remote | 2,643 | 195 | 0 |
| Rendering | 1,140 | 17 | 0 |
| Terminal | 399 | 681 | 0 |
| Platform.Windows | 433 | 2,484 | 0 |
| Core | 13,443 | 725 | 0 |
| App | 4,010 | 519 | 0 |
| **Total** | **22,093** | **4,643** | **0** |

The seven TRXs cover 26,736 cases. The evidence archive SHA-256 is `0c9dd8a073d6394fe57c4d8d2e9373c4ca75e3be198c5afeb31a3ccc739f1de3`. The [local receipt](../../.tmp/post-1-1-tests/mac-solution-short-20261216/receipt.json) verifies the archive, source, host, exit code, seven TRX hashes, seven test-assembly hashes and per-project counts. The Mac source transfer archive was removed after hash verification; the copied evidence archive remains in the worktree.

An initial run from the same source used a longer private TMPDIR. Four Rendering fixtures hit the Unix-domain socket pathname limit; this was a **test-environment failure**, not a product result. Its partial logs and two completed TRXs were copied before stopping the run, with archive SHA-256 `d8b11332ccf79a74411974e6f20d6a7e65fd1322d6c9182e7ffb507ae0db0c3d` at [invalid-long-tmp-evidence.tar.gz](../../.tmp/post-1-1-tests/mac-solution-final-20261216/invalid-long-tmp-evidence.tar.gz). The longer task tree was removed. The successful run used `/private/tmp/fc11ms-20261216/tmp/`, whose test socket path was 77 bytes.

After the final evidence archive was copied and hash-checked, the exact 3,465,036 KiB Mac QA tree was removed. Two test-created directories had ACLs denying deletion; their ownership and location inside that tree were verified, those two ACLs were removed, and the final exact-path removal succeeded. A follow-up check found no QA tree or task process. The preexisting `fc-winarm64` QEMU VM remained running at PID 39837; `/private/tmp` had 564 GiB free afterward.

This is a current-source development solution pass. It does not select a feature candidate or qualify signed, notarized or installed packages. The prior ordinary Windows and Linux source receipts carry only for their recorded unchanged routes under the owner's evidence rule. Permissions, Fedora, Flatpak, ecryptfs and publication gates remain separately open as recorded in the branch ledger.
