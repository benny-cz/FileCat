# Terminal Linux package and archive worker gate, 5 December 2026

Runtime source: `9f407cd9df85ba85ab06465c0c44c7b028e13a9a` on `codex/filecat-terminal-frontend`. The tracked PTY observer correction was committed afterward as `6d8eef59675a5e85fcc6b280c8f84ba6688e1193`; it changes only `eng/TerminalHostComparison/test-installed-archive-worker.py`, not the packaged runtime. Local `main` (`a875b4633b65af5e6e56a4fc5e292dc4184690fe`) was already an ancestor before this slice. No Linux archive native or worker-entry source changed between the `.29` source commit `317f200278f79ffaa9aba13739d27bec4b510508` and the `.33` runtime source.

## Exact artifact

The self-contained `1.1.0-dev.terminal.33` Linux x64 tar and deb were built inside the implementation worktree in a private, metadata-enabled WSL mount namespace. All four entries in `SHA256SUMS-terminal-1.1.0-dev.terminal.33-linux-x64` passed locally and after transfer to the dedicated Ubuntu VM. The tar/deb SPDX SBOMs name the exact runtime commit and enumerate 306/308 payload files, 38 reviewed NuGet packages and 224 serviced runtime files.

| Artifact | SHA-256 |
|---|---|
| Server tar | `dbed3c1c71407eaa082200950aaedda0d5d067e6b92dd08d0f485a0007cdbd19` |
| Debian package | `d59689adacd4b67b55320e1d09f3187b7e7e94e1479f23b09f3b1044e467431b` |
| Tar SBOM | `1a03e008cfb1cb008328724cbd45142dc80efb005c8fabb8bb82c507897c8072` |
| Deb SBOM | `6a0feab51f4c7d371ed12d9240bf3a0d01766670347023bb267a1d55884586a0` |

## Installed Ubuntu 24.04 x64/ext4

The disposable Hyper-V guest ran kernel `7.0.0-1020-azure`; `/tmp` and `/opt/filecat-tui` were on local ext4. The `.29→.33` same-state lifecycle emitted 100 PASS lines and no FAIL lines. It verified pre-unpack conflict with a stand-in old desktop package, an ordinary PTY workflow before and after upgrade, eight retained job journals, unchanged guard inodes, native dependency mapping, removal and tar startup. A separate fresh `.33` deb/tar lifecycle emitted 94 PASS lines and no FAIL lines, including a clean apt installation, no-TTY refusal, reviewed copy and journal, Trash/Undo, search and archive browse/extract, command/manual discovery, removal and tar startup. The old `.29` deb hash matched its recorded `302a78bed866a1a5aec3078ebaf5cd2c1f1c06511e5fc3896f73a988238d9007` before use.

The final `.33` deb was reinstalled for these real installed-terminal lanes:

| Lane | Result | Filesystem and confinement evidence |
|---|---:|---|
| Direct SSH PTY outside user-service delegation | 8/8 | Pack refused before archive, stage or journal creation; source unchanged. |
| Delegated `systemd-run --user --pty` | 13/13 | ZIP member SHA-256 matched the 32 MiB source; one `Completed` journal. Worker PID `3832` occupied its own cgroup with `memory.max=805306368`, swap 0, pids 128, descendant/depth 0, `NoNewPrivs: 1`, then the same PID was observed under seccomp 2. |
| Private tmux PTY through the delegated service | 13/13 | Same byte and journal result; worker PID `3940` was identified before confinement and observed under seccomp 2 with the same limits; controller removed on exit. |
| Independent user-service Landlock syscall denial | 11/11 | Baseline ABI was at least 8; the denied service refused Pack with the missing ABI message and created no archive, stage or journal. |
| Encrypted 7z F4 at 60×18 | 9/9 | Private copy and exact path review left the original unchanged before approval; one `Completed` journal, changed encrypted archive and exact member text read back through F3 after commit. |

## Installed archive decisions after power recovery

After the host power interruption, the branch was clean at `54affecab1946e1659c0defd1322f9cccd79ff78` and local `main` was still `a875b4633b65af5e6e56a4fc5e292dc4184690fe`. The Ubuntu VM was running with the same `.33` deb; `dpkg -V filecat-tui` was clean and no FileCat process, archive cgroup or `/tmp/filecat-*` fixture remained. One empty local `artifacts/terminal/publish` directory was removed. WSL remained stopped and the two current human-check build directories were preserved.

The new `eng/TerminalHostComparison/test-installed-archive-contract.py` ran `/usr/bin/filecat-tui` through a real 80×24 Linux PTY in a delegated `systemd-run --user --pty` service. Each run used a separate owner-only `/tmp` profile and USTAR fixture on ext4. F3 showed the exact local source, archive file and member name. Before approval, Escape left the archive hash and journal count unchanged. The four final scenario logs are in ignored `.tmp/packaging/vm33-logs/`:

| Scenario | Result | Physical and journal witness |
|---|---:|---|
| Skip existing member | 13/13 | `CompletedWithIssues`; the old `notes.txt` bytes survived, the new `fresh.txt` bytes appeared in the TAR, and both local sources were unchanged. |
| Replace existing member | 18/18 | The archive was unchanged at the pending decision. After explicit Proceed, the TAR held the approved new bytes, the local source remained, `archive-transaction` and `archive-exchange-update` records were present, and no private stage remained next to the TAR. |
| Cancel at decision | 15/15 | `Canceled` journal end; old TAR hash and local source bytes unchanged. |
| Kill at decision, then restart | 20/20 | Only the fixture-owned app PID was killed at `AwaitingDecision`. The journal had `begin` without `end`, both sides were unchanged, and the same private profile displayed the interrupted job read-only after restart without writing either side. |

The PTY driver itself initially sent uppercase `P`, which the terminal correctly treated as a modified key; that failed run cleaned its own process and fixture. The corrected driver uses the unmodified lowercase byte already used by the existing PTY contract. Its final four scenarios had 66 PASS lines and no FAIL lines. The private VM harness/library stage was then removed; a final process and fixture scan was empty and `dpkg -V` remained clean.

After the tests, `dpkg -V filecat-tui` returned no differences. The installed executable reported the exact runtime commit and Terminal.Gui 2.6.0/ANSI. The admission and active guard endpoints remained root:root 0644 with inodes 5 and 6. No FileCat process or archive controller remained; the tar guard rule was removed and the deb rule remained. The owner-only VM staging directory was removed after its logs were copied into ignored `.tmp/packaging/vm33-logs/`; the installed `.33` deb and VM remain available for review.

This qualifies the observed Ubuntu x64/ext4 installed archive creation confinement and refusal lanes, plus the archive decision and conflict-death cases above. The existing native parent-death, CPU and memory probes were not rerun on `.33`; their Linux implementation was unchanged from the prior qualified `.29` source. Death during a retained writer stage and its qualified cleanup remain open on the exact package, as do other Linux architectures, filesystems, kernels and desktop session policies, the physical mixed-version live-device interlock, signed Windows install and Developer ID/notarized Mac clean launch.
