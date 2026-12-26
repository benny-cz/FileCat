# Native macOS archive recovery package, 5 December 2026

This `.35` checkpoint is followed by the exact-source [`.36` warning-visibility package](TERMINAL_ARCHIVE_BACKUP_WARNING_UX.md).

Runtime source: `1a179c4165b238219d3c8d423ffd583c129870a2` on `codex/filecat-terminal-frontend`. Local `main` (`a875b4633b65af5e6e56a4fc5e292dc4184690fe`) was already an ancestor before this slice. A private, clean Mac checkout was assembled from read-only local Git object stores and a verified 2.3 MB bundle, leaving the existing Mac checkouts untouched. The pinned .NET 10.0.101 SDK and Command Line Tools compiler built `eng/package-terminal-macos.sh 1.1.0-dev.terminal.35` at low priority on macOS 27.2.1 arm64.

The self-contained console tarball is ad hoc signed, including its native `FileCatArchiveWorker`; it is not Developer ID signed or notarized. The package checksum file passed on the Mac and after copying into ignored `.tmp/packaging/mac35-artifacts/` in the implementation worktree. The tarball and SBOM are retained there for review.

| Artifact | SHA-256 |
|---|---|
| macOS arm64 tar | `24512c9dd98655b8fdc983f0ca7ab9f08a1fbb45ea486d35bcfcf9817e6ccb3b` |
| Tar SPDX SBOM | `db65640609b22ddf4e03f81e64a4d5aa2634a95958555e10992e032fb79537be` |

The SBOM enumerates 305 exact files, 38 reviewed packages and 223 serviced runtime files; notice verification passed. The extracted apphost reported the full source commit with Terminal.Gui 2.6.0/ANSI. Both the apphost and archive worker passed `codesign --verify --strict`. The private fixture lived on local APFS (`/System/Volumes/Data`). The pre-provisioned root-owned 0644 machine guard endpoints stayed at inodes 94049429 and 94049430.

## Real PTY and filesystem receipts

The final exact-package logs are in ignored `.tmp/packaging/mac35-logs/`. Each driver created and removed only its own owner-only `/private/tmp` fixture.

| Lane | Result | Physical and journal witness |
|---|---:|---|
| Pack with native worker | 12/12 | The Mac launcher and worker roles ran; the ZIP member matched the 32 MiB source SHA-256, one journal ended `Completed`, the source stayed unchanged, and no private stage remained. |
| Kill during TAR rebuild; restart, Esc, then D | 26/26 | The driver killed only its fixture app after a private stage held at least 1 MiB. The unpublished public archive stayed absent, the 192 MiB source SHA-256 stayed unchanged, and one journal remained open. F12 → I → C disclosed the public and private paths. Esc kept all bytes; reopening and D removed the stage and creator directory, kept the source and public state, and closed the journal as `Canceled`. |
| Stop a real exchange after durable `Exchanged`; D, Esc, then B and D | 25/25 | An exact-source crash harness published a new TAR and retained the previous TAR at its private stage name. The terminal review disclosed `ExchangeCleanup` and the B gate. D alone and Esc preserved both version hashes and the open journal. B alone still changed nothing. B followed by D removed only the previous version and private folder, preserved the published TAR hash and original input bytes, and wrote a `Completed` exchange record and journal end. |

The exchange driver is `eng/TerminalHostComparison/test-mac-archive-exchange-recovery.py`; the retained rebuild driver is `test-mac-archive-recovery.py`; the existing worker driver is `test-installed-mac-archive-worker.py`. The first exchange run had two test assertion failures: the durable checkpoint includes a cleaned-count suffix and the compact screen wraps the caution below the initial viewport. The product behavior and all mutation checks passed in that run. The corrected final run passed 25/25; both logs are preserved. An initial WSL cross-built human-check archive omitted the Mac-only native worker launcher, so the exact native package was built and tested instead. That incomplete local cross-build was removed.

After the final run, no test fixture or FileCat process remained. The owner-only Mac test checkout, extracted payload, Python helpers and source bundle were removed after copying the package and logs. Existing checkouts and the pre-provisioned guard were left intact. The separate Ubuntu `.34` installed package receipt is [here](TERMINAL_ARCHIVE_RETENTION_INSTALLED_UBUNTU.md).

These receipts qualify the observed native macOS arm64/APFS archive worker, retained unpublished-stage cleanup and retained previous-version acknowledgment on this exact tarball. Clean quarantine-marked launch from a downloaded package and Developer ID signing/notarization remain open: `security find-identity -v -p codesigning` found zero Developer ID Application identities on this test Mac. The physical mixed-version live-device interlock and other crash phases and filesystems also remain open. The Win11 VMware VM is unavailable. No main merge or publication is implied.
