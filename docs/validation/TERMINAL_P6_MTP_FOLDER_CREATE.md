# Terminal P6: reviewed MTP folder creation

## Implemented route

On Windows, F7 inside a listed writable device storage or folder opens a separate review. The review shows the complete device parent and proposed child name. It accepts one literal name, refuses slashes and controls, and leaves occupied names to the worker's fail-closed collision check. Escape submits no job. The Actions menu and panel footer expose F7 only where the provider offers folder creation; the device list and device root remain read-only.

The provider captures the folder's current object ID by walking its named ancestors afresh, including a fresh storage-access listing. The review keeps its listing generation and mark revision. `JobRequest.ExpectedProviderDestinationIdentity` carries the approved ID to the existing Windows MTP executor. The executor checks the current chain before dispatch and again before every create attempt, and sends the write to that exact ID. A changed folder or revoked write access fails before the first write. The Windows terminal now registers the same `MtpJobs` module as desktop.

The worker records a `device-mkdir` intent and outcome in the job journal, plus one root outcome. The review says explicitly that a device has no Trash or Undo. A device can disconnect or change between a WPD check and the write; that hardware race remains part of live-device qualification.

## Evidence from this checkpoint

- Ubuntu WSL private fixture: `TerminalMtpDownloadTests` 12 passed, 0 failed. The two new cases check the 80×24 and 60×18 review, exact displayed target, invalid name, capability revocation, Escape, and no job or journal on refusal.
- Windows platform offline MTP capability and upload evidence tests: 11 passed, 0 failed.
- Windows terminal device-root refusal regression: 1 passed, 0 failed. Its expected copy hint was updated to include folders, matching the existing download route.
- Desktop transfer destination, background decision and workspace transfer regressions: 35 passed, 1 environment skip, 0 failed.
- `FileCat.Terminal` Release build: 0 warnings, 0 errors after the final storage-access change.

These are offline contract and UI checks. No WPD mutation was performed on a physical device. A live-device test must verify the displayed storage and folder, created object and journal after success, capability refusal, disconnect, cancellation, and a replaced parent. Win11 VMware is unavailable. The mixed-version live-device interlock and signed clean Windows package gates also remain open.

## Interrupted-run cleanup

Seventeen obsolete extract, PTY, probe and build-temp directories under ignored `.tmp/packaging` were removed after path checks. Logs, package artifacts, the latest WSL human-check build, and the Ubuntu Hyper-V VM were retained. No stale `filecat-crosssuite-*` or `filecat-terminal-*` directory was found in WSL `/tmp`.
