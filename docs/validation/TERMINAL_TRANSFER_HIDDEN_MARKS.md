# Terminal F5: marked roots outside a filter

## Review contract

For an MTP upload or local-to-server F5, the captured selection places visible marks first and marks hidden by the active filter after them. F5 initially includes every captured mark, as desktop F5 does. The review states the effective root count and hidden-mark policy. F4 switches between all marks and the visible prefix. No unrelated focused row replaces an empty effective scope. Enter and Queue are unavailable for zero effective roots.

MTP F4 cancels the previous asynchronous review and captures the effective local source metadata, folder membership, file hashes, mapped paths and device destination ID again. A late capture cannot replace a newer review. Folder creation capability is required only when the effective scope contains folders; a hidden folder can therefore be excluded. The bounded device review allows 256 effective roots, 1,000 mapped items and 64 MiB of tree-file content; the initial mark capture is capped at 4,096. A pending source filter/sort is refused before review, and a later source view revision retires it.

The server review retains its frozen root list. F4 cancels preparation for the old scope and captures source and destination evidence for only the effective prefix. A link or changed hidden root can be excluded and the visible scope reviewed again. A late preparation cannot overwrite the current scope. A pending or later source filter/sort revision cannot silently change which marks the review represents. Conflict and verification choices remain visible in the review.

## Checked state

- Ubuntu WSL private filesystem and fake MTP provider: all 22 `TerminalMtpDownloadTests` passed. The added cases include all three marked files by default despite a one-name filter, then submit only the one visible file after F4. With only a hidden mark, F4 shows zero roots and leaves the source bytes and journal untouched.
- Ubuntu WSL private filesystem and fake SFTP server: all 40 `TerminalRemoteTransferTests` passed. The added cases verify default two-root submission, F4 one-root submission and exclusion of a hidden link against actual server names and bytes, and check completed journals.
- Ubuntu WSL collected-reference regression: all 18 `TerminalWorkingSetTests` passed after the server review began using the effective root prefix for its multiple-folder checks.
- Windows locked restore and Release build of `FileCat.Terminal.Tests` succeeded. The build reported three existing CA1416 warnings in `TerminalArchiveRecoveryEvidenceTests` for Unix mode calls reachable on Windows; it reported no errors.

The fake MTP provider validates terminal scope and admission, not physical WPD behavior. Physical device bytes, object IDs, mixed-version interlock, cancellation, disconnect and recovery remain the live-device gate in [MTP tree upload validation](TERMINAL_P6_MTP_TREE_UPLOAD.md).
