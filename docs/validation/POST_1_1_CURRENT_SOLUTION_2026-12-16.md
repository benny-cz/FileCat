# Current-source default-off solution after the Mint ecryptfs correction

16 December 2026. Source commit `e757c85c220a424796acc9f22d3e1db2c19ac9f1` on `codex/post-1-1-implementation`, descended from reviewed base `d3ff2373b`. This is a source test receipt, not a selected or installed feature candidate.

## Host, build and test route

The host was Ubuntu 24.04 WSL2 x86_64 on kernel `6.18.58.1-microsoft-standard-WSL2`, .NET SDK `10.0.101`. The build and all seven test projects ran as ordinary UID 1000 (`marek`). The App tests were unelevated. The exact [build command and host record](evidence/current-solution-20261216/build.sh) and [host facts](evidence/current-solution-20261216/build-host.txt) bind the default-off flags `FileCatDestinationPanelReview=false`, `FileCatLinkedArchiveReview=false` and `FileCatEcryptfsStateQualification=false`. `dotnet build FileCat.slnx -m:1` exited [0](evidence/current-solution-20261216/build-exit.txt) with zero errors and 47 CA1416 warnings in Terminal test code; [build log](evidence/current-solution-20261216/build.log).

One `dotnet test FileCat.slnx -m:1 --no-build --no-restore` invocation used the same three flags, a TRX logger and low-priority CPU/I/O scheduling. A private ext4 scratch held a verified copy of Rendering's test output and Core's native test fixtures through bind mounts in the test's private mount namespace; the analysis fixture root was also on that ext4 scratch. The [test script](evidence/current-solution-20261216/solution.sh), [host and assembly hashes](evidence/current-solution-20261216/solution-host.txt), [log](evidence/current-solution-20261216/solution.log), [exit code](evidence/current-solution-20261216/solution-exit.txt) and [per-assembly/TRX hashes](evidence/current-solution-20261216/summary.json) identify this one route. The seven raw TRXs remain in this worktree under `.tmp/post-1-1-tests/current-solution-20261216/results/`; their SHA-256 values are in the tracked summary. The command ran from `2026-12-16T16:15:27Z` to `17:28:58Z` and exited **0**.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,036 | 493 | 0 |
| Application | 45 | 2 | 0 |
| Core | 13,513 | 656 | 0 |
| Platform.Windows | 438 | 2,479 | 0 |
| Remote | 2,496 | 342 | 0 |
| Rendering | 1,143 | 14 | 0 |
| Terminal | 1,043 | 37 | 0 |
| **Total** | **22,714** | **4,023** | **0** |

The totals cover **26,737** cases. The new Linux lower-source resolver test passed in Core. The skips retain their OS and fixture meanings; they do not qualify installed packages, external fixtures or permission routes.

## Cleanup and scope

The test script unmounted both private bind mounts and removed its exact `/tmp/filecat-solution-ext4.C82mMh5b` scratch on exit. A separate post-exit check confirmed that neither bind target remained a mount point and the scratch path was absent. The native [Mint/Cinnamon receipt](POST_1_1_ECRYPTFS_MINT_2026-12-16.md) binds the development-enabled ecryptfs save and restart to its different loose app artifact and mounted guest. This default-off solution proves the ordinary source build still excludes direct ecryptfs admission; it does not close the selected-candidate `.deb`, recovery, latency, remote/FUSE or other state-writer gates. Unchanged Windows and macOS results carry only on their previously recorded routes under the owner's evidence rule.
