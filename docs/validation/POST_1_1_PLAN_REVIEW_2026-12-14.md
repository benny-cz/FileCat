# Independent review of the post-1.1.0 implementation plan

14 December 2026 · FileCat source `d3ff2373b` · [Reviewed plan](../design/FILECAT_POST_1_1_IMPLEMENTATION_PLAN.md) · [Status](../IMPLEMENTATION_STATUS.md#resume-here-next-slices-in-order)

**Verdict.** The revised plan covers all outstanding status items and the permissions qualification work above the resume list. I found no remaining omission that blocks implementation planning. The version, release approvals and platform results remain open. The most consequential design question is whether a Flatpak process can participate in the native guard across startup, mutations and failures.

I reconstructed the scope from the status file and dated owner records, traced the proposed work through the current code, then checked the combined plan against those sources again. Where an early validation proposal differed from a decided ADR, I used the ADR for product behavior and retained the underlying test objective.

## Findings incorporated in the plan

| Priority and scope | Evidence and correction |
| --- | --- |
| High · Flatpak, J | The [paired census](../../src/FileCat.Core/State/LinuxLegacyProcessCensus.Paired.cs) recognizes a holder or an ancestor within four generations. An unrelated broker might acquire the right lock and still have the app judged a legacy peer. Require a host-observed process tree and lock record, compatible peer startup in both orders, and exclusion during a broker crash with a worker still writing. Check [PID namespace visibility](https://man7.org/linux/man-pages/man5/proc_locks.5.html) and [lock lifetime](https://man7.org/linux/man-pages/man2/flock.2.html) on the host. A WSL install cannot close this gate. |
| High · Fedora, I | [Profile startup](../../src/FileCat.Terminal/InstalledTerminalPaths.cs) and [archive volume admission](../../src/FileCat.Core/Archives/Unix/UnixArchiveVolume.cs) have independent ext4 dependencies. Check subvolume identity and the actual worker. A new ZIP needs its expected label. An updated TAR must retain the original one. An unreadable label can look absent according to the [SELinux API](https://man7.org/linux/man-pages/man3/fgetfilecon.3.html). Verify the stage and report post-publication uncertainty accurately. |
| High · Distribution, F and I | The [workflow](../../.github/workflows/ci.yml) selects one x64 installer by suffix. The example below reproduced a collision. Check each product and architecture separately. For DNF, exercise the [distinct key stores and signature checks](https://dnf5.readthedocs.io/en/latest/dnf5.conf.5.html) using repository transactions. Require evidence for cutover and recovery with cached metadata. |
| High · Permission changes, B and M | [Windows file-security authorization](../../src/FileCat.Platform.Windows/Elevation/ElevationBroker.FileSecurity.cs) requires x64 even though ARM64 Setup has been signed. The [Linux broker packaging switch](../../eng/package-linux.sh) is local-development only. The [permissions ledger](../design/FILECAT_PERMISSIONS_ACL_IMPLEMENTATION_PLAN.md#9-acceptance-ledger-risks-and-decisions) reserves new enablement for the owner and blocks D3 under DEC-03. Record readiness by package, frontend and authority. An elevated TUI session grants no permission-edit capability. |
| High · Command arguments, A | [I-12](DISK_USAGE_AND_TUI_UX_REVIEW_2026-12-07.md) requires the actual shell path and a literal argument for each selected item. Test typed and inserted names through the same parser, including a placeholder-like filename. The Windows probe below confirmed why a generated quote needs context. |
| High · Destination and review, G, H and K | [Pack](../../src/FileCat.App/ViewModels/MainViewModel.Archives.cs) seeds choices and an estimate from the initial target. Invalidate those on edits and recheck the final target, credentials and writer route. Bind same-item decisions by identity. The [existing keyboard test](../../tests/FileCat.App.Tests/BackgroundDecisionTests.cs) exercises drawer Space. Retain four distinct installed cases with destination hashes, separate Skip and Replace outcomes and focus recovery. |
| Medium · Viewer, index and startup, C, D, E and L | Keep valid syntax checkpoints across jumps and cancel obsolete work. Match the [memory view’s file focus](../../src/FileCat.App/ViewModels/DiskSpaceViewModel.Navigation.cs) across index pages. Preserve the refusal if alert presentation fails. The [host table](../../src/FileCat.Terminal/TerminalHost.cs) can rule out Ctrl+G as well as F1. Require an alternative that preserves viewer search. |
| Medium · External gates | [ADR-05](../adr/ADR-05-hex-save-modes.md) defers sibling replacement for hex saves. [ADR-09](../adr/ADR-09-registry-representation.md) selects expected-value checks over transacted writes. TV-04 and TV-05 now exercise those choices. Keep TV-15, the installed P10 read and permission authorization distinct. |

## Baseline checks on Windows

I ran the following existing tests unelevated with the repository’s .NET 10.0.101 SDK. These counts describe the current code. Candidate-specific acceptance remains in the plan.

| Test project | Classes selected | Passed | Skipped |
| --- | --- | ---: | ---: |
| Core | `ApplyCommandShellEndToEndTests`, `ArchiveWriteRoutesTests`, `AnalysisHierarchyNameKeyTests`, `LaunchGuardSetupTests` | 22 | 2 |
| App | `BackgroundDecisionTests`, `DesktopAdmissionTests`, `ArchiveCreationWorkflowTests` | 40 | 40 |
| Terminal | `TerminalHandoffTests`, `TerminalHelpSearchTests`, `TerminalHostKeyTests`, `TerminalHelpTests` | 3 | 17 |
| Platform.Windows | `WindowsPermissionHostTests` | 7 | 0 |
| **Total** | **Final runs had zero failures** | **72** | **59** |

Two Core assertions first differed only in the capitalization of a Windows temporary directory. Repeating the same binaries with `TEMP` and `TMP` set to a fresh directory under the checkout passed both. Preserve exact checks for arguments and compare working-directory identity independently. Skips include Linux and macOS fixtures, packaged archive workers and terminal sessions requiring Linux. The Windows host-policy tests include simulated architecture combinations. They supply no installed ARM64 evidence.

- With the [argument probe](../../tests/FileCat.CoreCrashHarness/ArgvProbe.cs) under System32 cmd.exe, `C:\x\"a b.txt"` arrived as two arguments. `C:\x\\"a b.txt"` arrived as the intended single `C:\x\a b.txt`. A separate probe confirmed shell expansion of `%systemroot%` and preservation of `.\-a b.txt`. This exercises the parser behavior required by [Windows argument rules](https://learn.microsoft.com/en-us/cpp/c-language/parsing-c-command-line-arguments). The TUI placeholder implementation is still pending.
- The current `*-win-x64-setup.exe` predicate matched both synthetic names `FileCat-example-win-x64-setup.exe` and `filecat-tui-example-win-x64-setup.exe`. `python -B eng/ci/gitlab/generate.py --check` and the [workflow dry run](../../eng/ci/gitlab/test_dry_run.py) passed for the existing definitions. No signing job ran.

## Final scope check

- Status 2 maps to the seven TV rows and the installed P10/TV-09 row. The [1.0.0 waiver](../release/1.0.0/evidence/E-DEC-2026-11-24-release-scope.md) stays release-specific. Reuse unchanged evidence under the [9 December rule](../release/1.1.0/FILECAT_1_1_GO_COVER_SHEET.md#carried-over-from-100).
- Status 4–6 map to A–E. [D-59 and D-60](../design/FILECAT_PRODUCT_ARCHITECTURE_AND_IMPLEMENTATION_PLAN.md#27-decision-log) and the [10 December disposition](../release/1.1.0/FILECAT_1_1_GO_COVER_SHEET.md#release-disposition) place commands first. Elevation, highlighting, indexed path entry and the Unix alert stay later.
- Status 7 has a [verified implementation](../website/WEB-01_DOWNLOAD_COUNTS.md). Administrative issue closure is unverified. Status 8–14 map in order to F–L. H’s proposed timing and the new candidate version remain scheduling choices. G and L stay later.
- M covers the earlier permissions notes. Completion of ordinary routes leaves the authorized macOS gate open. [DEC-03](../release/1.0.0/FILECAT_1_0_RELEASE_BLOCKERS.md) still governs it.

This review did not run the full solution, native Linux or macOS fixtures, signed installer lifecycles, Fedora or Flatpak qualification, or human accessibility studies. No package was published.
