# The changes after the reviewed source: shakedown findings, their verification and candidate 3103

The CAB writing review cycle ended with the verified fixes of source 074
([verification](CAB_FIXES_VERIFICATION_074_20261202.md)). The guard follow-up of
`c0c81d28d` was verified in [its own record](CABS_GUARD_FOLLOWUP_BB00FFB64_20261202.md).
After that, the first runs of the candidate on all three platforms (the shakedown of
candidates d35e and 73cf) found defects. They were fixed in three commits, which no
reviewer had read. This record lists what the shakedown found, gives the result of an
independent read-only verification of those commits and of the merge of `main` before
them, and records the dispositions. The Medium finding was fixed, which makes
`31033975d9ba2aea687d47a1c9a14b153301e632` (candidate 3103) the candidate for every lane
that the fix reaches.

## What the shakedown found

| Candidate | Platform | Failed | Cause | Fixed in |
|---|---|---|---|---|
| d35e | Windows, macOS | `MetadataPreparationTests.Ended_preparation_retains_active_calls_until_return_and_never_publishes_late_UI`, eight variants | Since review finding E-04 (`56ad651b8`) the archive-open command stopped awaiting its I/O call once its preparation ended | `50897eb03`: only the cabinet search inside the call sees the stop |
| d35e | macOS | Four `CabSignedChangeUiTests` methods (F4 on a member of a cabinet in the temporary folder) | macOS reaches its temporary folder through `/var`, a link: the edit admission compared the resolved review path with the unresolved panel path | `50897eb03` |
| d35e | macOS | `ArchiveVanishedFolderUiTests.A_tab_in_a_folder_that_vanished_goes_to_the_nearest_one_with_CAB_N_09` | The same link: a finished archive job did not refresh the other tabs showing that archive | `50897eb03` |
| d35e | macOS | `CabLayoutMemoryTests.A_reader_keeps_at_most_its_estimate_and_the_archive_index_counts_it`, `AuthenticodeSignatureTests.A_blob_that_is_not_PKCS_7_throws_and_keeps_what_was_appended` | The tests measured macOS differently: `GC.GetTotalMemory` counts free large-object space; the certificate loader throws a subclass of `CryptographicException` | `50897eb03` (tests only) |
| d35e | All (fuzz sweep) | `cab-trust-answer`, `cab-inspector` oracles | They expected the old CAB-S-33 text and knew neither of the trust helper's own codes | `50897eb03` (harness and seeds) |
| d35e | Build | Analyzer warnings CA2014 and CA1416 in the fuzz harness | Stack buffers allocated in loops; Unix folder modes set without a platform guard | `73cf1d3aa` (harness only) |
| 73cf | macOS | `ArchivePasswordReadSessionTests.Reviewed_edit_reader_binds_the_exact_native_identity_and_complete_archive_hash`, four variants | `50897eb03` matched only the resolved spelling of the reviewed path, while callers that build a review by hand record it as given | `2769443cd`: either spelling of the same file matches |

Candidate 2769 then passed every suite on all three platforms.

## The verification

An independent agent read `d35ea1f0f` (the merge of `main`), `50897eb03`, `73cf1d3aa`
and `2769443cd` without building or running anything. It was asked for defects, not
style, with severity and the scenario that triggers each one.

| # | Severity | Finding | Disposition |
|---|---|---|---|
| 1 | Medium | `RefreshAffected` runs on the UI thread. After any archive job, `50897eb03` made it call `ArchiveLocalPath.ResolveDirectory` or `ResolveParent` (realpath) for every file-system or archive tab not already matched. On Linux and macOS a tab on a hung NFS, SMB or sshfs folder therefore froze the window until the mount answered. This breaks the application's rule that a hung network drive does not hold the window. Windows is not affected | **Fixed** in `328b7c2d8` and `31033975d`. The UI thread compares only as spelled (`Path.GetFullPath`), exactly as before on Windows. On Unix, a tab that may show the archive or its folder through a link is resolved on its device's I/O queue, and refreshes once it names the archive, if it still shows the same place. `ArchiveLinkedTabRefreshTests` holds every I/O worker of the device, as a hung folder does. While they are held, `RefreshAffected` asks neither linked tab to refresh; once they run, both are refreshed and a tab on another folder is not. The test ran five times on Linux and five on macOS, all passed. A mutant that resolves on the UI thread fails it ("compared on the UI thread"). `CabUi.Handled` waits for these comparisons |
| 2 | Low | The path match of the edit admission had no test for the refusal side | **Fixed**: `ArchiveLocalPathTests`. Another name, another folder, the folder itself, another letter case and a trailing separator never match. On Unix, a folder link matches while it leads to the reviewed folder and never after it is pointed elsewhere. Passed on all three platforms |
| 3 | Nit | `TryOpenAsArchiveAsync` uses `Services.Io.Run` without a token. A probe still queued when its preparation ends is not dropped: it starts and exits at its first check | **Not changed**. The verification found it harmless. This exact call was changed for E-04 and partly reverted for the eight `MetadataPreparationTests` variants. Changing its queued-cancel behavior again would fix no defect |
| 4 | Nit | F4 on a member of an archive in a folder reached through a link builds a second index and hashes the archive again, because `OpenReviewedMember` looks for the open listing by the unresolved path. This costs time only; the identity and SHA-256 checks still apply | **Not changed in this candidate.** The fix touches `ZipProvider.cs` and `ArchiveProvider.Editing.cs`, which are inputs to the fuzz harness. It would require the candidate's fuzz campaign to be run again for a performance nit. It is listed as a known limit for the owner's route decision |
| 5 | Nit | The trust helper's codes 0xA0CA0001 and 0xA0CA0002 are seeded only as the embedded result of a signed answer; the CAB-S-37 branches have no seed | **Not changed in this candidate.** `CabInspectorTrustTests` covers both branches. Seeds are a fuzz-harness input. Listed with item 4 |

The verification also found the following to be correct. The merge brought only
`Executors.cs`, `JobJournal.cs` and their test from `main`. Archive and cabinet member
removal goes through `ArchiveUpdate`, never through the delete and recycle executors
that the merge changed, so there is no semantic conflict. E-04 is still handled: the
cabinet search sees the preparation's stop, and a cancellation ends the call. The
fuzz oracles match `UI_TEXT.md` and the product branch for branch. The test changes
measure the same contracts. `73cf1d3aa` does not change behavior. The path match is no
looser on Windows than before `50897eb03`. On Unix it is looser as a string, but every
match is then checked against the reviewed file's identity, SHA-256 and complete
listing, so no different file is admitted.

## Candidate 3103

The fix changes App source and App and Core tests, and adds three inventory cases.
Candidate 3103 is `31033975d`, tree `df9c0a75e3bd78d516bf9cb1c1c32d0b6d12cbaa`. Its
source packet has SHA-256 `81e3615c41600d370bd20771e8ed6342b1b138e396eb77cffe8f52475a0b38d0`
and its inventory `9fead1543121b615bb99b1e60d5b6530206a9952b371f086ebc424dfde891b87`.
It supersedes the xUnit candidate 94ed of the
[inventory record](CAB_INVENTORY_ROWS_94ED_20261202.md), whose lanes were stopped before
any finished. The Windows host's 94ed suites were stopped during Rendering, the other
platforms' lanes before they started.

The following lanes run on 3103 on every platform: the full suites, scale, budgets,
the ten formats' native selection, the native jobs, the package lanes (with the Windows
installer and its Sandbox route) and the composition probe. WP-S1 and WP-S1-SANDBOX run
on Windows.

The following stay at 2769: matrix W's three writers and Windows' cross extraction,
the Mac and Windows structured-mutation lanes, and the Linux campaign. The pre-list
accepts them across exactly the changed paths, because CabInterop and the fuzz harness
compile neither App nor the new Core test class (`LinkedTabRefreshChange` in
`CabPrelist.cs`). Its manifest tests accept 2769's interop and fuzz receipts across the
fix and refuse a native receipt across it; all 34 pass.

The 2769 receipts already committed for the native selection, the Linux package route
and the native jobs remain records of those runs. The route bundles take these cases
from 3103.
