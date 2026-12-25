# Installed Ubuntu archive recovery, 5 December 2026

Runtime source: `b99d457e49e72eb53d7ab3a0192c19fee232c23f` on `codex/filecat-terminal-frontend`. Local `main` (`a875b4633b65af5e6e56a4fc5e292dc4184690fe`) was already an ancestor before this package. The package was built from a clean private WSL source copy inside the implementation worktree, version `1.1.0-dev.terminal.34`, for Linux x64. All four entries in its `SHA256SUMS` file passed locally and after transfer to the disposable Ubuntu 24.04 x64/ext4 Hyper-V VM.

| Artifact | SHA-256 |
|---|---|
| Server tar | `7e8b7e618522a2f302f20da0d192d6269e0e5866d949d73e2b50873ac2ff9173` |
| Debian package | `109db04298a689d73dbf457ae059fb29d5e5311f406c0ab05c1ce8048f9dd165` |
| Tar SPDX SBOM | `aa28392691b44c7c3a718f6627bd60fa350d21d1a64cbc60dcb22ebb51619280` |
| Deb SPDX SBOM | `cf38101201de9cedd33cfdd0077fde52413c84f3a3657b29233a49183f39e7d2` |

The tar/deb SBOMs enumerate 306/308 payload files, 38 reviewed packages and 224 serviced runtime files; their notice checks passed. The `.33` deb was already installed and verified before upgrading to `.34`. After upgrade, `/usr/bin/filecat-tui --version` reported the full source commit with Terminal.Gui 2.6.0/ANSI, and `dpkg -V filecat-tui` was clean.

## Installed PTY receipts

All runs used owner-only disposable `/tmp` fixtures, an ordinary `qa` account, and the installed executable. The tracked drivers are `eng/TerminalHostComparison/test-installed-archive-recovery.py` and `test-installed-archive-worker.py`. Their full captured results are in ignored `.tmp/packaging/vm34-logs/` in this worktree.

| Lane | Result | Filesystem and journal witness |
|---|---:|---|
| Kill during delegated TAR rebuild; restart, Esc, then D | 26/26 | The driver killed only the fixture-owned app after a private stage held at least 1 MiB. The unpublished public archive stayed absent, the 192 MiB source SHA-256 stayed unchanged, and one journal had no end record. On restart F12 → I → C disclosed the public path and private removal. Esc preserved the stage and open journal. Reopening and D removed the stage and its creator directory, left the public archive absent and source unchanged, and appended a `Canceled` journal end. |
| Direct SSH PTY outside user-service delegation | 8/8 | Pack refused before archive, stage or journal creation; source unchanged. |
| Delegated `systemd-run --user --pty` | 13/13 | ZIP member bytes matched the 32 MiB source and one `Completed` journal. The worker occupied its own bounded cgroup with swap disabled, `NoNewPrivs: 1` and seccomp 2. |
| Private tmux PTY through delegated service | 13/13 | Same physical ZIP and journal result, bounded worker cgroup and seccomp evidence; controller removed on exit. |
| Independent user-service Landlock syscall denial | 11/11 | Pack refused with the missing ABI message before archive, stage or journal creation. |

These five final logs contain 71 PASS lines, no FAIL lines and five `RESULT PASS` lines. Afterward, `dpkg -V` remained clean, there were no test fixtures, FileCat processes or archive worker cgroups, and both root-owned 0644 machine guard endpoints retained inodes 5 and 6. The owner-only VM package/library/log staging directory was removed after its logs were copied. The installed deb and disposable VM remain available for review until the user approves VM cleanup.

This qualifies the observed installed Ubuntu x64/ext4 retained-stage recovery and worker admission/refusal paths on this artifact. It does not qualify every crash phase, filesystem, kernel, architecture or desktop session. The macOS native cleanup and backup-acknowledgment PTY receipts are recorded [separately](TERMINAL_ARCHIVE_RETENTION_MAC_PACKAGE.md). The physical mixed-version live-device interlock, signed Windows install and Developer ID/notarized Mac clean launch remain release gates. The Win11 VMware VM is unavailable. No main merge or publication is implied.
