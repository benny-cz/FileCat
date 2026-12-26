# Terminal P6: bounded reviewed folder-tree upload to MTP

## Route and review

Windows terminal F5 accepts selected ordinary local files and folders when TARGET is an MTP storage folder that can create files and folders. A folder capture is bounded to 1,000 total mapped items and 64 MiB of tree-file content; larger or linked trees are refused before submission. The review pages through every source-to-device path. F3 shows the full escaped local and proposed device path at 80×24 and 60×18. Existing device files are skipped; existing folders merge by device object ID. Local sources stay. The screen says there is no device Trash or Undo. A storage root can be the target, but the device list/root cannot. F6 device moves remain unavailable.

The review captures each root's local metadata, native identity and resolved path. For each folder it captures every descendant's metadata, identity, membership and complete file hash through `FileTreeReview`. It captures the current destination folder ID and storage write access. Selection or listing changes and capability revocation retire the review. Escape and refused reviews create no job or journal.

Marked roots hidden by a filter are included initially, matching desktop F5. The review names the hidden count. F4 excludes or reincludes those marks and starts a fresh bounded source-tree and destination capture for the effective roots. An empty effective scope disables Enter and F9. A changing filter or sort must settle before F5, and a later view revision invalidates the review. The 256-root limit applies to the effective scope; at most 4,096 marks may be captured. See [hidden-mark transfer validation](TERMINAL_TRANSFER_HIDDEN_MARKS.md).

## Worker boundary and outcomes

The bound Windows MTP worker rejects a missing or changed tree and rechecks the target named chain before work. It traverses only the captured descendants. Before writing in each folder, it checks that folder's source version and child membership; before each file it reads the reviewed bytes through an identity-checked local handle into at most 64 MiB of memory and compares the captured hash. It addresses each existing or newly created device folder by its object ID. A new file name is checked again immediately before creating its object. Every uploaded file is read back and hashed from its created ID; a returned ID or a unique new ID since the pre-create listing is required. Each device file and newly created folder has a journal intent and result. A changed source, parent or child fails its root without approving replacement.

If WPD may have created an object but cannot confirm it or prove its exact-ID cleanup, the worker stops retries, marks the journal for recovery and leaves no ordinary end record. The retained journal needs an explicit device inspection; there is no automatic folder-tree rollback. A cancellation whose created object is proved absent records a canceled step. Completed earlier files remain on the device and are reported separately from failed or skipped items.

## Checkpoint evidence and open gate

- WSL private terminal fixture: `TerminalMtpDownloadTests` 22 passed, zero failed. Cases cover a four-item nested mapping, F3 paths, 60×18 skip/merge text, capability revocation, Escape with unchanged source bytes and no job/journal, missing folder-create capability, a linked child refusal, default inclusion of hidden marks, F4 recapture of the effective scope and empty-scope refusal.
- Windows NTFS source guard: `MtpUploadReviewGuardTests` 2 passed. It detects a new child and a same-byte, same-timestamp replacement with a different file ID.
- Windows MTP capability and upload-evidence tests with the guard: 13 passed, zero failed.
- Desktop `MtpMoveJournalTests`: 3 passed, zero failed. Terminal Release build: zero warnings and errors.

No physical WPD upload has been run. The Windows host reported zero present WPD devices, and the Win11 VMware VM is unavailable. A live-device gate must verify destination IDs and actual bytes for a nested tree, existing-folder merge, file skip, cancellation before and after a child commit, disconnect/uncertain creation, retained journal and recovery inspection. The mixed-version live-device interlock, signed Windows package and clean install remain open; this is not a Windows release claim.

## Subsequent physical check

The [2026-12-05 Motorola WPD receipt](TERMINAL_P6_MTP_PHYSICAL_MOTOROLA.md) verifies a nested tree, actual device bytes and IDs, download conflict decisions, reviewed create/rename/delete, cancellation after four committed child files, journal reconciliation and unplugged device-list behavior on the `e70ff0cf` human-check build. In-flight disconnect/uncertain creation and the mixed-version, signing and clean-install gates remain open.
