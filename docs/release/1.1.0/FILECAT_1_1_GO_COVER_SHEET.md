# FileCat 1.1.0 — GO/NO-GO cover sheet

**GO approved by the owner on 11 December 2026**, started 2026-12-10 by the release worker. The candidate checks
and physical GA PC result are recorded. The plan's steps 13 to 16
([FILECAT_1_1_RELEASE_PLAN.md](FILECAT_1_1_RELEASE_PLAN.md)) set what GO needs; the
[activity log](FILECAT_1_1_RELEASE_ACTIVITY_LOG.md) has the history.

## The candidate

| | |
|---|---|
| Candidate | `v1.1.0-rc.1`, annotated tag object `081757dc6672f00104825a4fe4bc37269ea02ddc` |
| Source | `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19` on `main` at tag creation |
| Stable tag | Annotated `v1.1.0`, object `3552006c9bc04c179220a86941a0372f6b0e0d88`, pushed to private GitLab and verified there; peels to the candidate source `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`, rather than the later documentation-only `main` head. |
| CI before the tag | Main pipeline 3181084703 at `ec0805c64` passed all 23 jobs on 2026-12-10; tag has the later Gate 1 evidence, website copy and validation edits recorded in the activity log |
| Tagged pipeline | 3182880964: all 23 automatic jobs passed after one Windows Core outlier retry and one Ubuntu VM-outage retry; pipeline ended failed at signing |
| Signing | Jobs 18862640966 and 18872723581 failed at the first Jsign canary with SSL.com `invalid_grant`. After owner credential repair and exact `signing` scope confirmation, job 18873092359 signed both Windows packages, verified signatures, checked manifests and uploaded the complete private draft. Its final uploaded-ID/server-digest recheck timed out connecting to GitLab, so the tagged pipeline remains red. The action-returned ID comparison was not rerun; an independent registry ID/size/SHA-256/download check passed for all 34 files. [Details](FILECAT_1_1_RC1_QUALIFICATION_20261211.md). |
| Packages | Private `filecat-drafts/v1.1.0-rc.1` package ID 80120301; 34 files verified against the three manifests, with a checked local copy under `E:\FileCat\.tmp\release-1.1.0\candidate-assets\v1.1.0-rc.1\`. |
| Producer manifests (SHA-256) | Windows `d0b308cecb1567e6c89119123f2727a3fc4e1db42a77be77b7250d613a92e5ed`; Linux `963a8e16653166a91600d7b0be5a56018bd8dfc5b1ba094a8664048bd5dffd8d`; macOS `7cb5451286a424aefc6c74cc7e5a886864efbdc81f0658b8e07cc5a028341a61`. Linux/macOS draft files matched the producer bytes. |
| Release notes | [RELEASE_NOTES_1.1.0.md](RELEASE_NOTES_1.1.0.md): candidate and physical GA PC facts checked, stable tag text pinned to its source, no WORKER markers; SHA-256 `7e4c1a7b02ced0ae60820e5888fc77a4e8544ce9d620c8a885f0b2a886c88378`. The built site confirms 37 downloads: 34 candidate files, two source archives and `SHA256SUMS`. |
| Publication | The owner separately approved the private Release and public website. Both are live and independently checked; the [publication result](FILECAT_1_1_PUBLICATION_RESULT_20261211.md) records the receipts, site checks and backups. |

## What passed

Each row gets its result and record when its check has run on the candidate.

- **Automatic CI** on the candidate source passed all 23 jobs. Signing and upload passed; the signing job and
  tagged pipeline remain red because the final GitLab network recheck timed out. Independent 34-file registry
  verification passed. The [qualification record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md) preserves the
  exception and exact remaining comparison gap for GO review.
- **Windows 11 x64** (Hyper-V VM FileCat-FQ-W11): signed 1.0.0 Setup was hash-checked and installed as a registered
  upgrade baseline. Signed rc.1 Setup upgraded it silently, exited 0, registered 1.1.0, installed the tagged
  version with a valid signature, and uninstalled cleanly. The uninstaller signature was valid; the runner
  stayed active. A separate install matched all 403 Setup SBOM files by installed hash, with only Inno Setup's
  three uninstaller files added; its second silent uninstall also cleaned up.
- **Windows 10 22H2** (Hyper-V VM FileCat-W10): signed x64 Setup installed silently with exit 0 and a registered
  1.1.0 entry, the terminal ZIP extracted and ran with the exact candidate version, and uninstall exited 0
  with no folder, entry or process left. Installer and executable signatures were valid. This confirms the
  release notes' and DOWNLOAD.md's Windows 10 lines.
- **Windows 11 ARM64** (the ARM64 VM on the test Mac): signed ARM64 Setup and terminal ZIP hashes matched the
  private draft; Setup installed silently with exit 0, registered the exact 1.1.0 candidate, and
  uninstalled cleanly. Installer, installed executable, uninstaller and terminal signatures were valid.
- **Ubuntu 24.04** (VM): the private Linux draft matched the qualified producer bytes exactly. The tarball,
  AppImage, terminal tarball, both `.deb` installs/removals, scoped headless desktop starts and isolated
  launch-guard refusal/install paths passed ([record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md)).
- **macOS 27.2.1, Apple silicon** (test Mac): the private Mac draft matched the qualified producer bytes;
  extraction, architecture, version and ad-hoc signatures passed. The verified desktop ZIP, hash pin and
  reviewed owner helper were staged on the Mac. The owner ran the helper: the missing-guard start refused
  before state write, both guard files were restored as `root:wheel` mode `0644`, and the app opened through
  Launch Services on the owner's desktop. The owner confirmed Help → About showed Version 1.1.0. No
  approval-dialog text was reported; a Gatekeeper prompt is not claimed.
- **Terminal gates:** gate 1, Linux live-disk scans, passed against the real 1.0.0 build on a loop-device stand-in
  and the verified Silicon-Power 8 GB physical USB stick
  ([record](../../validation/TERMINAL_GATE1_MIXED_VERSION_2026-12-10.md)). All 32 physical cases had the expected
  verdict and unchanged whole-device hash; the final hash matched. The trace audit found no error, and the stick
  was unmounted after the run. The owner approved overwriting it, but its NTFS filesystem sufficed; no overwrite was done.
- **CAB:** G-READ (a) passed on the [1.1.0 fuzz record](../../validation/cab-archive/CAB_FUZZ_RUNS_1_1_0_20261210.md):
  six new Linux transports plus fourteen equivalent carried ones meet every target, family and reach floor;
  Windows cab-read passed 5.536 CPU-hours, macOS cab-read 5.425 and shared 5.607 CPU-hours; Windows and Mac
  cab-read each replayed 5,654 corpus files, Mac shared replayed 1,386, all without failures. The
  `publication-races` run reached 7,882.089503 CPU-seconds: above the 7,200-second release floor but below its
  scheduler's 8,280-second plan. The CAB
  lanes are not run again on the candidate, by the owner's decision of 2026-12-10: CAB was qualified through
  ROUTE-FINAL (`347b1632e`; G-REQUAL on candidate 8c59) and fuzzed. The candidate's CI runs the CAB case inventory
  (1,278 pinned cases) in the platform test suites. All 23 tagged automatic jobs passed; the macOS Core
  partition checks additionally require their applicable inventory cases in the TRX. No candidate CAB fuzz
  or full requalification was run.
- **Windows whole suite** at medium integrity on the tagged source passed: 19,711 total, 17,025 passed, 2,686
  skipped, zero failed/errors ([record](FILECAT_1_1_RC1_QUALIFICATION_20261211.md)). Linux/macOS producer-byte
  checks and signed-draft comparisons passed, including the owner's Mac first start and guard check.
- **The owner's [GA PC checklist](FILECAT_1_1_GA_PC_CHECKLIST.md)** on `v1.1.0-rc.1` passed by the owner's
  report. The [result record](FILECAT_1_1_GA_PC_RESULT_20261211.md) separates that report from the saved USB
  preflight: physical Windows 11 Professional 26H2 build 26300.10075, AMD64, Smart App Control policy `1`,
  browser download mark, pinned Setup and manifest hashes, valid signature and timestamp, and script verdict
  `Passed: true`. Microsoft lists this build in the GA channel; newer December updates were available. The owner
  reported the remaining install, program-use, policy-history and uninstall checks passed, with no failure reported.

## Carried over from 1.0.0

The owner's rule of 2026-12-09: checks that passed before are not repeated where nothing they test has changed. What
changed since `v1.0.0` in each area (checked on 2026-12-10):

| Check | What changed since 1.0.0 | Proposed |
|---|---|---|
| W1 to W7, the consent walkthrough (Windows) | `FileCat.PrivilegedHost` and the administrator launcher unchanged; `NtFile.cs` changed (the Windows 10 rename retry) and so did the menus that offer the helper (UX work), not the consent path | Carry over |
| U1 to U5, Linux drive-read consent | **Changed by gate 1:** live scans hold the device exclusively, run the census before the question and again under the hold, and the terminal asks root's census through pkexec | Repeat on the candidate; the stick runs can serve U1 and U5 |
| M1 to M4, macOS Gatekeeper and file access | `eng/package-macos.sh` (+23 lines) and the terminal's new manual page | Carry over, with the first-start check above |
| Gate 4, MTP phone disconnect | `MtpJobs.cs` and `MtpProvider.cs` changed for reviewed terminal MTP operations; `OpenContent` now checks the selected object's identity before reading. The terminal has new MTP pages. This is a changed path, so the 1.0.0 physical disconnect result is historical evidence, not a 1.1.0 pass. | Carry over without a new physical disconnect run by the owner's 2026-12-09 decision. The changed path and this limit are explicit for the GO review. |

## Release disposition

No optional product or cleanup decision remains open. Candidate qualification and the owner GA PC check are
recorded. The owner gave GO, authorized the stable tag, then separately approved the private Release and public
website publication on 11 December 2026. Both publication steps passed their post-publication checks.

Settled by the owner on 2026-12-10: the CAB lanes are not run again on the candidate (so no Windows Sandbox lane
needs the owner's desktop); gate 1's runs may overwrite the USB test stick; I-12 (command-line support:
an inline command line, `!` and Enter-to-open) goes to the next release (D-59), and an explicit option to run
filecat-tui as root or administrator (it refuses both today) to a later one (D-60).
The owner also moved I-14 (syntax highlighting) and the remaining I-09 private-index breadcrumb path entry to a later
release on 2026-12-10. `docs/IMPLEMENTATION_STATUS.md` and the UX implementation notes retain their requirements.
The owner moved a graphical dialog for refused Linux and macOS desktop starts to a later release on 2026-12-10;
1.1.0 prints the reason and setup step to standard error. The implementation resume list retains the dialog's
acceptance requirements.
The owner approved moving the old test profile folders to the Recycle Bin. The worker verified 1,061 matching,
file-free test profiles in each of the PC's Roaming and Local FileCat profile roots, moved all 2,122 folders with a
silent Recycle Bin operation, and checked that both roots retain only their four other profiles and the Recycle Bin
contains the 2,122 matching test folders.

## Unresolved issues: GO disposition

The [1.1.0 CAB issue register](FILECAT_1_1_RELEASE_ISSUES.md) has 18 Accepted, 0 Failed, 0 Blocked and 0 Open
before the candidate. I-14, the remaining I-09 breadcrumb entry, the Linux/macOS refusal dialog, I-12 and an
administrator/root terminal option are explicit later-release decisions with their acceptance requirements in the
implementation resume list. The [1.0.0 issue register](../1.0.0/FILECAT_1_0_RELEASE_ISSUES.md#i677) still carries
I677, the single first-picture-decode timeout with unproved cause; it is disclosed in the 1.1.0 notes' known
limitations. Candidate checks found no new product issue. The tagged pipeline's final network timeout and
the independent 34-file verification are recorded above for the owner's GO decision; the physical GA PC
result has been reviewed. The owner gave **GO** with the red tagged pipeline's final network timeout documented
as an exception on the strength of the independent 34-file registry and download verification. The owner
separately approved the private Release and public website publication; their result is recorded in the
[publication result](FILECAT_1_1_PUBLICATION_RESULT_20261211.md).
