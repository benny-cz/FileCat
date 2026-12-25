# Windows terminal archive worker checkpoint

## Route and reason

The Windows terminal remains a console program. Its archive jobs now start a paired `filecat-archive-worker.exe` from the same package; that apphost has the Windows GUI subsystem and binds the same `FileCat.dll` worker entry as the console. The worker verifies its AppContainer identity before it reads archive input. A missing, unreadable, malformed or console worker image makes the terminal's archive writer unavailable before staging. The portable runtime inventory grants the confined identity read access to that exact worker image and its declared runtime files.

The earlier repository worker evidence, `docs/release/1.0.0/evidence/E-I493-worker-administrator-authority.md`, records console helpers exiting `0xC0000142` under restricted tokens in sessions without a console logon SID, while windowless helpers started. That evidence explains the paired apphost design. It does not by itself prove the failure mode of the previous terminal binary in every Windows session.

The launch census also recognizes `filecat-archive-worker.exe` by name when another account's image cannot be opened. A worker whose marked parent still holds the guard is a cooperating peer; an orphaned or unmarked worker refuses another launch. The synthetic and live Windows census class passed 7/7 after this change.

## Clean package and tests

Checkpoint `b603e6579a47fed3391053c3dc8a47f83909e673` produced `artifacts/terminal/filecat-tui-1.1.0-dev.terminal.31-win-x64.zip` from a clean source tree. Its SHA-256 is `66ca5a10c7f0b62a0479053501a502c317e939323b8994bd0b889d0be0231889`. The matching SBOM SHA-256 is `f449cec4ecd25bffe649a65cd86cb43cd850502e9908b5a32da1fe0a52019d86`. The package checksums match `SHA256SUMS-terminal-1.1.0-dev.terminal.31-win-x64`. The SBOM enumerated 302 files, 37 reviewed NuGet packages, the serviced .NET runtime pack, and both apphosts; it reported no undeclared payload file.

In a new extraction under `.tmp/packaging/win31-clean-extract`, the console image reported subsystem 3, the worker subsystem 2, and `filecat-tui.exe --version` reported the checkpoint commit. The paired worker refused a malformed worker invocation and a normal `--version` invocation with exit 64 when awaited as a process. `Get-AuthenticodeSignature` reported `NotSigned` for both executables.

`WindowsConsoleArchiveGuardTests` against the extracted package passed 5/5: PE refusals, malformed/missing image, a real TAR assessment inside the AppContainer, and a real TAR archive job. The archive test read the resulting member bytes and unchanged source bytes independently from the filesystem, found one committed transaction in the journal, found no pending recovery, and found no stage residue. The renamed runtime-inventory test also passed (6/6 combined). The Windows runtime-access and guard filter passed 11 with 2 explicit environment skips; the desktop archive composition, ZIP worker route, worker entry and destination-validation filter passed 45/45.

## Guarded terminal and exact path review

The first normal 80×24 ConPTY launch of `.31` refused before any fixture mutation with `Another FileCat process is running or the legacy process census is incomplete.` A separate private human-check build showed the concrete cause at 160 columns: two existing `FileCat.exe` processes (PIDs 101036 and 95300 at observation time) were outside its session-local guard. Neither process was changed. The private check, which isolates its state and treats the census as a notice, passed archive F5 at 80×24: native assessment, old and new ZIP member bytes, unchanged local source, one `Completed` journal and normal exit. Its first unprivileged run was refused during AppContainer profile creation with `E_INVALIDARG`; the same fixture passed with the Windows privileges used by the package worker tests. This is an environment-specific profile-creation refusal, not evidence that the worker was started.

When the external processes had exited, the exact `.31` ZIP extraction passed the normal guarded 80×24 ConPTY F5 archive workflow with the same byte, journal and exit checks. The launch guard thus refused during real coexistence and admitted a later clear run on this host.

Commit `957d924029e97fa150905bfab2437d48e52db69a` adds `F3 Paths` to archive-add review. It shows the full selected local source, outer archive file and exact member name across terminal lines, including a 60×18 layout. Enter returns to the review without submitting; F2 cannot change the conflict rule on that inspection screen. The focused Linux terminal test passed, then its archive edit class passed 11/11. A self-contained WSL human-check build from that commit passed bare launch, real PTY copy/journal and editor/shell handoff. Its tar SHA-256 is `32a37f3dbf5ba69c8c7794797e78ef70064072673a566051ed27cb24d884b571`.

A clean `.32` win-x64 ZIP from the same commit has SHA-256 `a5d59e7519e9d2b4e815a6994d38d70ae0b8efa283c2e1fce911ec61461ee8de`. Its SPDX SBOM has SHA-256 `47c6cc2a82f11ebbc19a052619b8280c92111546efa8f5374670cf79df607988`; all 302 files in a fresh extraction matched their SHA-256 entries, with zero extra files. The console and worker PE subsystems remained 3 and 2, and the console reported the exact commit. The first `.32` package attempt was interrupted by host power loss. A locked restore passed, and the repeat package build completed; the incomplete publish tree and disposable test fixtures were removed or replaced inside the implementation worktree.

The exact `.32` extraction passed a normally guarded 80×24 ConPTY archive-add run. F3 showed the complete source and archive paths and the member name, verified against the fixture's literal paths. Enter from F3 made no journal. Submitting then preserved the old ZIP member, added the exact new bytes, left the source unchanged, produced one `Completed` journal and exited normally. The private check and normal package runs used only disposable worktree folders.

## Release gate still open

Both `.32` executables report `NotSigned`. Authenticode signing, a signed clean install/upgrade in a supported Windows 11 image, supported token/session combinations, and conflict, cancellation and retained-recovery outcomes on the packaged terminal remain required before claiming a Windows release row. The stated Win11 VMware VM is unavailable. The physical mixed-version live-device interlock and Mac Developer ID/notarized quarantine launch remain separate release gates.
