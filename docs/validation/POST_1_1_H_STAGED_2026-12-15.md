# H destination-panel staging regression

**Date:** 2026-12-15 (Europe/Prague). **Scope:** current source regression of the opt-in H staging build. H is proposed for the next UX batch; this is not an installed-package or accessibility qualification.

## Artifact, host and route

| Item | Tested value |
| --- | --- |
| Source | Branch `codex/post-1-1-implementation` at `6cc7cfcae075e694a1dde365aeae89e29c5de6f5`, based on `d3ff2373b`. The App project was built with `-p:FileCatDestinationPanelReview=true` in **Release** mode; the default release switch remains off. |
| Built binaries | `FileCat.App.Tests.dll` SHA-256 `bd35f91e7d8a67e91bd4fb3137334885ba4dc4c62a482647c1c90cef98d28a4a`; `FileCat.dll` SHA-256 `2cfcc1159cc1fcdad2e4280fe9516ad038f8376a589c7864dfdb15613ccda12a`. |
| Host | Existing Ubuntu 24.04.4 WSL2 x64 VM, kernel `6.18.58.1-microsoft-standard-WSL2`, ordinary UID 1000, .NET SDK `10.0.101`. Source and build output were in the requested worktree mounted at `/mnt/e` through 9p; test scratch under `/tmp` was on `/dev/sdd` ext4. No workstation UI was opened. |
| Invocation | `dotnet test tests/FileCat.App.Tests/FileCat.App.Tests.csproj -c Release --no-restore -p:FileCatDestinationPanelReview=true --filter 'FullyQualifiedName~TargetPanelTests|FullyQualifiedName~ArchiveCreationWorkflowTests|FullyQualifiedName~TransferDestinationValidationTests' --logger 'trx;LogFileName=post11-h-staged-current.trx' --results-directory .tmp/post-1-1-tests --verbosity quiet` |

The focused [TRX](../../.tmp/post-1-1-tests/post11-h-staged-current.trx) SHA-256 is `8742d5e187da278d75eb96fe9009bce6b77e98aa987a784f8fdaf63f19723b5c`. The command exited **0** with **53 passed, 37 skipped, 0 failed**:

| Test group | Passed | Skipped |
| --- | ---: | ---: |
| `TargetPanelTests` | 3 | 0 |
| `ArchiveCreationWorkflowTests` | 33 | 34 |
| `TransferDestinationValidationTests` | 17 | 3 |

The passed H cases include captured four-panel choices after navigation, keyboard selection and focus return, an ineligible provider, manual-path labeling, Pack panel choices with the edited filename, destination replacement requiring fresh confirmation, late junction refusal, local copy destination review and cancellation of a delayed destination probe. The 37 explicit skips are 11 Windows native-worker UI fixtures, 11 Linux confined-worker UI fixtures, 11 macOS sandboxed-worker UI fixtures, three Windows H case-only move fixtures, and one Windows G linked-path fixture. The explicit Linux worker lane requires separate confinement setup, so its skip is not treated as an H pass.

## Gate

This verifies the current staged source on one headless Ubuntu route. H still needs the installed two- and four-panel target-OS journeys, accessible role/path announcements and keyboard checks, alias and hard-link copies, batch collisions, case-only and cross-volume move decisions, and installed Pack create/add with formats, estimates and linked-path changes. The owner has not selected a feature candidate ref or version. G remains a later-release staged path and has its separate linked-path gate. The default release build does not enable H.
