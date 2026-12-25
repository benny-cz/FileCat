# Standard desktop package guard for the Flatpak development bridge

17 December 2026. Source commit `eebbce7bf27634c7c7a7ceb3854460ed22130e91` closes a branch-review packaging gap: `FileCatFlatpakBridgeQualification=true` is a development-only build property, but a package producer could inherit it from its environment. The standard desktop producers now reject that request and pass `-p:FileCatFlatpakBridgeQualification=false` to each FileCat App publish. This retains the owner's account-only Flatpak experiment without selecting or publishing that route.

| Source input | SHA-256 | Focused check |
| --- | --- | --- |
| `eng/package-linux.sh` | `d33cfbf312336e2d44aeb4e5ee201da472d038cf165c0545c24f06dd63fcf62b` | `bash -n` passed; inherited true was refused before publish. |
| `eng/package-macos.sh` | `ab50857bac02b427a481667a6cff1aded967afac7554fbf8af4f06ea2921bab0` | `bash -n` passed; inherited true was refused before bundle deletion or publish. This early guard ran under Ubuntu Bash, not on a Mac package artifact. |
| `eng/publish.ps1` | `f4c5122cd011af218c1b8259ed0144fa51bc59d5f5c471721f342813cc53a77c` | PowerShell parsing passed. On the existing `FileCat-FQ-W11` Windows 11 x64 VM, PowerShell 7 returned exit 1 with the expected development-bridge refusal before any package work. |

The Bash guard checks used ordinary UID 1000 on Ubuntu 24.04 WSL2 x64, kernel `6.18.58.1-microsoft-standard-WSL2`. A Windows x64 .NET MSBuild property read with the environment set to true and the command-line property set to false omitted `FILECAT_FLATPAK_BRIDGE_QUALIFICATION` from `DefineConstants`. These are package-entry and property checks, not signed package builds. The VM's task-only script folder was removed, no TUI process remained, and the pre-existing VM stayed running. The selected candidate, installed Flatpak, native coexistence, worker-retirement, portal and publication gates remain open.
