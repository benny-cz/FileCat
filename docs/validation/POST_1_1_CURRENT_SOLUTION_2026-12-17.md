# Post-1.1 development solution check

17 December 2026. Exact source commit `21c71f869aa82acfda2fd709bae3c5b11316b700` on `codex/post-1-1-implementation`, built and tested from `E:\FileCat\.tmp\worktrees\post-1-1-implementation` in Ubuntu 24.04 WSL2 x64, kernel `6.18.58.1-microsoft-standard-WSL2`, .NET SDK `10.0.101`. The ordinary test account was UID 1000 (`marek`); the App tests were not elevated.

Later commit `eebbce7bf` changes only the standard desktop package scripts (`eng/package-linux.sh`, `eng/package-macos.sh`, `eng/publish.ps1`) to keep the development Flatpak bridge out of ordinary payloads. It changes no .NET source, test, build property or solution input, so the build and test assemblies below are unchanged. The package guard was checked separately in all three scripts.

The single `dotnet build FileCat.slnx -m:1 --nologo --verbosity quiet` completed with exit 0, zero warnings and zero errors from 04:02:35 to 04:03:41 UTC. The subsequent solution test used `dotnet test FileCat.slnx -m:1 --no-build --no-restore --logger trx` as that same ordinary account from 04:39:32 to 05:44:32 UTC. A private mount namespace bound only the Core native fixture folder and a byte-compared copy of the Rendering test output to ext4; source, build and test commands used the requested worktree. Its trap unmounted and removed the temporary ext4 scratch.

## Result

The **single seven-project solution invocation exited 0**: **22,796 passed, 4,016 skipped, zero failed** across 26,812 cases. The App project ran unelevated.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,073 | 490 | 0 |
| Application | 45 | 2 | 0 |
| Core | 13,534 | 656 | 0 |
| Platform.Windows | 438 | 2,479 | 0 |
| Remote | 2,496 | 342 | 0 |
| Rendering | 1,145 | 12 | 0 |
| Terminal | 1,065 | 35 | 0 |

The [structured result](evidence/current-solution-20261217/summary.json) names the exact seven raw TRXs, each TRX SHA-256, each test DLL SHA-256, the skip reasons and the ordinary Ubuntu x64 route. The raw TRXs remain under `.tmp/post-1-1-tests/current-solution-20261217-final/results/` in this worktree; their hashes are tracked in the summary. The adjacent [build command](evidence/current-solution-20261217/build.sh), [build host](evidence/current-solution-20261217/build-host.txt), [build log](evidence/current-solution-20261217/build.log), [solution command](evidence/current-solution-20261217/solution.sh), [solution host](evidence/current-solution-20261217/solution-host.txt), and [solution log](evidence/current-solution-20261217/solution.log) preserve the invocation and outputs. The exit-code files both contain `0`. A post-run check found no `filecat-solution-ext4.*` scratch directory and no solution-test process. The 4,016 skips are platform or explicitly absent fixture routes, including Windows-native, macOS-native, archive-worker and external-server cases; they do not close those gates.

This development check does not select or qualify a signed release candidate, installed package, permission route, Fedora repository or Flatpak publication route. The separate [branch review](POST_1_1_BRANCH_REVIEW_2026-12-17.md) applies the owner's unchanged-input carry-over rule to the later package-script-only commit.
