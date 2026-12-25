# Terminal P6: reviewed local-file upload to MTP

## Implemented route

When a Windows device storage folder is the TARGET, F5 from an ordinary local ACTIVE folder opens a separate upload review for one to 256 files. It shows the local source folder, device destination, selected names and listed byte total. F3 displays complete source and proposed device paths, wrapped inside an 80×24 or 60×18 terminal. Enter starts and F9 queues. Escape creates no job. The Actions menu and panel footer expose this route only for a provider that offers uploads.

This checkpoint first accepted ordinary files only. A later bounded folder-tree route is recorded in [TERMINAL_P6_MTP_TREE_UPLOAD.md](TERMINAL_P6_MTP_TREE_UPLOAD.md). Existing device files are skipped and local sources remain. F6 moves are refused. The current device list/root cannot receive an upload.

The review captures each local file's metadata, native identity and resolved path with `SourcePathReview`, plus a fresh named walk to the device target's object ID and storage access. The shared `JobRequest` carries both forms of evidence. The existing Windows MTP executor rechecks the target when the job starts and each root begins, checks the local source before upload, and compares the opened file handle's identity and size before sending bytes. A queued or replaced source fails without writing to the device. Per-file upload journal and root outcomes remain in the shared job engine.

## Evidence from this checkpoint

- Ubuntu WSL private terminal fixture: `TerminalMtpDownloadTests` 14 passed, 0 failed. New cases cover the 60×18 skip rule, full wrapped source and target evidence, Escape with unchanged source bytes and no journal, and refusal at the device list.
- Windows platform offline MTP capability, upload-evidence and source-identity tests: 12 passed, 0 failed. The new NTFS test replaces a source with identical bytes and timestamp; its different file ID makes the upload review guard refuse. It also checks the opened-handle ID against the reviewed ID.
- Windows terminal device-root refusal regression: 1 passed, 0 failed.
- Desktop MTP move-journal regression: 3 passed, 0 failed. Earlier desktop destination, decision and workspace regressions for the shared request change passed 35 with one environment skip.

No physical WPD upload was performed. A live-device run must compare device bytes and object IDs, selected source and target paths, skipped collisions, cancellation and disconnect outcomes, and the journal with actual device state. Replacement choices and F6 moves remain unavailable. Folder-tree upload, rename and delete each have separate review records but still need physical qualification. Win11 VMware is unavailable. The mixed-version live-device interlock, Windows package signing and clean install gates remain open; this slice is not a Windows release claim.
