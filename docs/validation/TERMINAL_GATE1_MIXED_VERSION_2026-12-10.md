# Terminal gate 1: mixed-version live-disk scans, FileCat 1.0.0 against 1.1.0 — 10 December 2026

**Status: code, tests, stand-in trace and physical USB stick qualification passed.** The owner's decision of
9 December 2026 was "Qualify and re-enable". This record qualifies Linux live-disk scans of the 1.1.0 desktop and the
1.1.0 terminal (`filecat-tui`) against the real FileCat 1.0.0 Linux build, by the plan's mixed-version gate
([implementation plan](../design/FILECAT_TERMINAL_FRONTEND_IMPLEMENTATION_PLAN.md), "Mixed-version gate", "Trace both
launch orders", package 1) and the [gate ledger](TERMINAL_GATE_LEDGER_2026-12-05.md) (gate 1). Branch
`claude/release-1-1-0-gate1`, base `f3331c28e`, code commits `24bef4ae7`, `e20f6afe4` and `1c883a73a`.

## What FileCat 1.0.0 does

Read from tag `v1.0.0` (`fa6678c58`), and run from its released Linux payload below.

- **Its census** (`SingleInstance.OtherFileCatRunning`, `src/FileCat.App/SingleInstance.cs:49`): every `/proc` process
  other than itself; zombies and kernel threads skipped. A process named `FileCat` or `dotnet` (and its own process
  name) is FileCat; any other process's image (`/proc/PID/exe`) is FileCat when it holds the apphost binding
  `FileCat.dll\0` (`:229`); an image it cannot read, or a `/proc` that hides processes (hidepid, a PID namespace), makes
  the answer unknown. The first FileCat found answers "running" at once.
- **Its scanner** (`MainViewModel.FindDeletedOnUnixDeviceAsync`, `src/FileCat.App/ViewModels/MainViewModel.Recovery.cs:646`):
  `CheckDiskSafety` (own folders not on the disk; `RecoveryProcessCensus.OtherFileCatRunning`, `:518`) before the
  question; after consent the same check again (`:688`); only then `ForDevice` (`:691`), whose tab opens the device.
  `RecoveryProcessCensus.OtherFileCatRunning` (`src/FileCat.App/RecoveryProcessCensus.cs:25`) takes the census above up
  to three times and, when it stays unknown, the root census: `pkexec FileCat --filecat-recovery-process-census PID NONCE`
  (`:98`), which takes the same census as root, leaving out the FileCat that asked. Anything but "clear" refuses
  ("other FileCat processes may still write to this disk").
- **Its device access**: read-only, never exclusive: `File.OpenHandle(Read, ReadWrite share)` or UDisks2
  `Block.OpenDevice("r", {})` (`src/FileCat.Recovery/Unix/UnixDevices.cs:100`, `:198`). 1.0.0 makes no other UDisks2 call
  (no Mount, Format or LoopSetup) and mounts only network shares (`gio mount`). It writes to disks only through mounted
  file systems.
- **It takes no machine guard.** Started while 1.1.0 runs, it starts and writes its own profile; nothing in 1.0.0 can be
  made to refuse that. Only in the same profile does it stop: it keeps one instance per profile, so it hands its launch
  to the instance running there (the 1.1.0 desktop) and exits.

## The conditions and how each is enforced

| # | Condition | Enforcement in 1.1.0 (desktop and terminal) |
|---|---|---|
| C1 | A running 1.0.0 (or an uncertain census) refuses a 1.1.0 start before any FileCat write | Unchanged launch admission: installed `/run/lock` machine permit, then the paired census (`LinuxLegacyProcessCensus.LegacyFileCatRunning`): a FileCat that holds no guard lock, or an unreadable `/proc`, refuses before the account root or profile is written. |
| C2 | No other 1.1.0 window or session runs or starts during a scan | `LaunchAdmission.TryEnterScan` before the question: exclusive machine scan (refused while a peer runs or this host has file changes in progress), held until the review is declined or, once a disk was scanned, until the host exits; a later 1.1.0 start is refused before it writes. A Linux desktop without the machine guard refuses live scans. |
| C3 | A running 1.0.0, or a census that cannot tell, refuses the scan before any raw read | The strict census before the question, taken before anything opens the device (the check whether reading needs approval, an open and a close with no read, comes after it), and again after consent. On Linux the device is opened (held, unread) right after consent and this second census runs while it is held; a FileCat found, or an unknown answer, closes the reader before any byte is read. In the terminal the held reader stays the flow's own (Esc closes it unread) until the loop confirms the review is still open; only then does the scan take it. Where this account cannot see every process, root decides: desktop `pkexec FileCat --filecat-recovery-process-census` (as 1.0.0), terminal `pkexec filecat-tui --filecat-recovery-process-census` (new, `LinuxRecoveryCensus`, run with the terminal screen closed so that pkexec can ask on the terminal). |
| C4 | A dormant 1.0.0 that starts later cannot write to the scanned disk | The Linux reader opens the device with `O_EXCL` (directly, or by UDisks2 with `flags = O_EXCL\|O_CLOEXEC`, passed to `open()` since OpenDevice first appeared in 2.7.3): the kernel's exclusive claim. It fails (`DeviceInUseException`, nothing read) while a file system on the device, or on any partition of a whole disk, is mounted, or swap, device-mapper or RAID holds it; while the reader is open no file system on it can be mounted, by anyone. 1.0.0 writes to disks only through mounted file systems and cannot mount block devices, so it cannot write to the held disk. A device in use is refused before the question, with the way to free it. |
| C5 | 1.1.0's own writes stay off the scanned disk | Unchanged: own write folders on another physical disk (`SharesDisk`); file changes during the scan admitted only to other disks (`DeviceScanWrites`, shared now by both hosts); recovered files only to another disk (`CheckTransferDestination`). The terminal's reviewed F5 recovers a live disk's item only while its scan still holds the disk. |
| C6 | A 1.0.0 scanner started while 1.1.0 runs or scans refuses before any raw read | 1.0.0's own behavior, verified: it finds the 1.1.0 desktop by name (`FileCat`) and the terminal, renamed copies and `filecat-tui` by the `FileCat.dll` binding both 1.1.0 apphosts keep. Its census runs before the question and after consent, before its device opens. |

Release-test-only checkpoints (`FILECAT_TEST_HOOKS`, built with `-p:FileCatTestHooks=true`; ordinary builds contain no
call to them, a Core test checks that the members do nothing there) pause both hosts at `startup-before-write` (admitted,
before the first profile write), `before-consent`, `after-consent`, `before-open` and `after-open` (claim held, nothing
read yet), so that 1.0.0 can be started at that moment. The hooks build also runs the root census through `sudo -n`
instead of pkexec (`FILECAT_TRACE_ROOT_CENSUS=sudo`): the test VM has no polkit agent, and no password is typed.

## Builds

| Build | File | SHA-256 |
|---|---|---|
| 1.0.0 release (GitLab project 89882212, Release v1.0.0, generic package `filecat-release-1.0.0/2026.1207.1626`) | `FileCat-1.0.0-linux-assets.json` | `9cfeb52cc425f68837e42b1ef79d13ffa45af7d320c11e0c0bc6aa4c996f6f93` |
| | `FileCat-1.0.0-linux-x64.tar.gz` (manifest: 84,033,357 bytes, matched) | `6a44158aac0897d8d4badcce5786ac72763146db7b24a2a438558cf8d978ef18` |
| | `filecat_1.0.0_amd64.deb` (manifest: 68,829,898 bytes, matched) | `1b38ebe3ab9a3c5bf144fe53e0423816ee1d50c4cd4094b20b2c74091f8669d3` |
| | `FileCat-1.0.0/FileCat` (apphost) | `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927` |
| | `FileCat-1.0.0/FileCat.dll` | `3bde1fb7b6c86d4a6d9b5af808d7947d7d7100b16b65ca1a5ae094f98f6da449` |
| 1.1.0 candidate `1c883a73a`, self-contained linux-x64 (WSL Ubuntu 24.04, SDK 10.0.101) | desktop `FileCat` and terminal `filecat-tui` apphosts (byte-identical to 1.0.0's: same template, same `FileCat.dll` binding) | `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927` |
| | desktop `FileCat.dll`, hooks / ordinary | `cea0003165923112316f478176f9553ae4dbe02bde0258928fba2235d0c30df9` / `388ed0dd64c69a51b301aaf9d272a214868388e2d0956cf42d603082b13f77ad` |
| | terminal `FileCat.dll` (its entry assembly), hooks / ordinary | `b6796daeb701a8d74116564334589f2005f0468496757aa3428a0273cb68006e` / `f1f0bfb3d77e44c429bbb54cef133cfb00ae3435ad0d43d1ef042cd6e2a0a72a` |
| | terminal `FileCat.Terminal.dll`, hooks / ordinary | `33f6238b863c270df525f453671dc8857adb0cdf6a7921fcee4da8951aa575ee` / `ad30f6594cd704fc1701980574ab16eaca4eb76c04f8bb55ee7a3df92d922019` |
| | `FileCat.Core.dll`, hooks / ordinary | `598dc866bad3046daa8870fe28614c1837edc39a6b17d046d4dd752a04790dee` / `9a189eed769170c917c7ddf8f1e9f8838fb4f87ba221a5812a918c165125017d` |
| | `FileCat.Recovery.dll`, hooks / ordinary | `92007a70ccf4a8ac9559f9cc53c38079c8a794497b4273985b482e1a3ce0da93` / `f6177db4b280a9878bd3484e4e417a76309cbbec2f654daf1df390c288c1cc1d` |
| | `candidate-1c883a73a.tar.gz` (the four payloads, as copied to the VM) | `6ce10d13c2f2e203ef36b9639cee4eb6f43a412b33efed9dbfe28c6c059f1157` |
| | `core-tests-1c883a73a.tar.gz` (Core tests for the root-only claim test; `FileCat.Core.Tests.dll` `9c17378aade39a6d5594eae2063bc1cffc9c9dd5306be6aca1558c7471c6c39d`) | `6d4b3c71bdf614abcdeccfc2fd7309415e68af15ae6e78082332598d59d2e9ed` |

The ordinary builds hold no trace hook: none of their assemblies names `FILECAT_TRACE` (the hooks builds' do).

The 1.0.0 census code runs from 1.0.0's own `FileCat.dll` through `legacy-census`
([`eng/validation/terminal-gate1/LegacyCensus`](../../eng/validation/terminal-gate1/LegacyCensus/Program.cs), which
loads that assembly beside its own framework and calls `SingleInstance.OtherFileCatRunning`,
`RecoveryProcessCensus.Decide` and `IsFileCatAppHost`); the 1.0.0 root census is the 1.0.0 apphost itself, run as root
for a stand-in parent process, exactly as 1.0.0's pkexec runs it. The trace driver, the stand-in disk and the claim probe
are beside it ([`gate1_trace.py`](../../eng/validation/terminal-gate1/gate1_trace.py),
[`standin_media.sh`](../../eng/validation/terminal-gate1/standin_media.sh),
[`claim_semantics.py`](../../eng/validation/terminal-gate1/claim_semantics.py)), with the table maker
[`summarize_trace.py`](../../eng/validation/terminal-gate1/summarize_trace.py), the VM wrappers `start-trace.sh` and
`stop-trace.sh`, and [`fetch_legacy.py`](../../eng/validation/terminal-gate1/fetch_legacy.py), which fetched and checked
the 1.0.0 assets ([log](evidence/terminal-gate1/legacy-1.0.0-fetch.log)). The logs cited here are in
[`evidence/terminal-gate1`](evidence/terminal-gate1/); the rest stay in `.tmp/release-1.1.0/agent-gate1/` (ignored).

## Machine and device

Ubuntu 24.04.5, kernel 7.0.0-44-generic, udisks2 2.10.1-6ubuntu1.5, polkit 124 (the VM `192.168.58.129`, also the GitLab
Linux runner: every run first waits until no job, no `dotnet` process and no FileCat the trace did not start runs, and a
run during which one appears is void and repeated). The earlier stand-in was `/dev/loop11`, a 256 MiB image under
`~/fc-gate1/media` with an MBR, one FAT32 partition `GATE1` holding two files and two deleted ones (`standin_media.sh`),
readable by the trace account through an ACL (as CI chowns its loop device). Before every raw read the trace checks the
device: for the loop device, that its backing file is that image; for the physical stick, `lsblk`/`udevadm` USB serial
`220191330237F00268148C7D586`, USB transport and a size under 64 GiB, refusing anything else. Windows identifies
the same stick with its Get-Disk serial `2F2000129618`. The device's SHA-256 is taken before the
trace and after every run.

## Kernel claim semantics (as root, a probe disk of its own)

`claim_semantics.py`, as root on the VM, makes its own 64 MiB image (`claim-probe.img`, an MBR and one FAT partition),
attaches it as a loop device, checks the claim and detaches it again
([log](evidence/terminal-gate1/claim-semantics-20261210T031457.jsonl)):

| Step | Result |
|---|---|
| `open(O_RDONLY\|O_EXCL)` on the unmounted whole disk | succeeds |
| mount of its partition while held | `already mounted or mount point busy` (EBUSY) |
| `O_EXCL` on the partition while the disk is held | EBUSY |
| plain open while held | succeeds (reading is not blocked) |
| after release: mount | succeeds |
| `O_EXCL` on the disk, or the partition, while the partition is mounted | EBUSY, EBUSY |
| lazy unmount with a file still open, then `O_EXCL` | EBUSY until the file closes |
| UDisks2 `OpenDevice("r", {flags: O_EXCL\|O_CLOEXEC})`, fd held: `mount`, `udisksctl mount`, a second exclusive OpenDevice | all refused (busy) |
| after the UDisks2 fd closes: mount | succeeds |
| UDisks2 exclusive OpenDevice while mounted | `Error opening device: Device or resource busy` |

The root-only test `LiveDeviceAdmissionTests.A_held_loop_disk_cannot_be_mounted_and_a_mounted_one_cannot_be_held`
(the final build's published Core tests, run as root on the VM with `FILECAT_TEST_LOOP_CLAIM=1`, its own image on a
loop device of its own) passed: FileCat's own reader, directly and through `UDisks.Open(exclusive: true)`, holds the
claim, a mount fails while it is held, a plain reader still reads, and a mounted disk is refused with
`DeviceInUseException` ([log](evidence/terminal-gate1/root-claim-test-1c883a73a.log)).

## Launch-order traces (stand-in device)

`gate1_trace.py` drives each run on the VM with fresh private profiles (each host's `HOME`, `TMPDIR`, data folder):
the 1.1.0 desktop on its own Xvfb display, the terminal on a pseudo-terminal, FileCat 1.0.0 (its real payload) on
another display. The hooks builds stop at each checkpoint until the driver lets them go on, so 1.0.0 starts at exactly
that point. At chosen moments the driver runs 1.0.0's own census and root census (its code, as its scanner would) and
tries to mount the device read-only, as root, both with `mount` and through UDisks2 (`udisksctl`), the way a 1.0.0 user
would get a file system to write to. Order A starts 1.0.0 first; order B starts 1.1.0 first and 1.0.0 at one checkpoint.

The traces below ran on the final build (`1c883a73a`), the desktop at 07:10-07:15 and the terminal at 07:03-07:10 on
10 December. Another session was using the VM at the same time: it had installed a debug `filecat-tui` package
system-wide and ran it in a loop. So the driver samples the VM four times a second during every run: a GitLab job, a
`dotnet` process, or a FileCat that the trace did not start, seen at any moment of a run, makes the run void, and the
run starts again once the VM is quiet (the terminal's first positive run was void once, for that reason; its log names
the process). Earlier traces of `24bef4ae7` and `e20f6afe4`, and a first one of `1c883a73a` that ran before the watch
existed, are superseded. The device's SHA-256 was the same after every run:
`db03f60b2f024ab36804dc2af5c42e7ff159a5b3065f9668fafbba8673df009e`.

In short, for both hosts:

- **Order A, 1.0.0 first:** 1.1.0 refused at startup, before its first write (none of its own files existed after),
  also when 1.0.0 ran as root under its own name. Renamed and running as root, 1.0.0 did not stop 1.1.0 from starting:
  the paired launch census cannot read root's program images and does not count a process it cannot identify (launch
  admission as it was, unchanged here). The scan was refused before the question: the strict census could not tell,
  and root's census found 1.0.0.
- **Order B, 1.1.0 first, 1.0.0 started at a checkpoint:** started before the first write at startup, the scan was
  refused before the question, the device never opened; started before or after consent, or before or after the device
  opened, the scan was refused after consent with the device held and unread: the census taken under the claim found
  1.0.0, and the reader closed. At every checkpoint 1.0.0's own census, run just before 1.0.0 started, answered
  "running": a 1.0.0 scanner started at that moment refuses (the second direction).
- **No 1.0.0:** the scan ran. While it held the device, 1.0.0's census and its root census answered "running"; a
  1.0.0 started during the scan (a dormant writer starting later) ran and wrote its own profile, but neither `mount` nor
  `udisksctl mount`, as root, could mount the device; after both exited, both mounted it again.
- **Uncertain census:** refused before the question (the desktop: pkexec unavailable; the terminal: pkexec asked on
  the terminal, nobody answered).
- **The other 1.1.0 host** started during a scan was refused at startup, before writing.
- **Renamed 1.1.0 copies** (`nerd-gui`, `nerd-tool`) running: 1.0.0's census found them by their `FileCat.dll` binding.
- **Same profile (1.0.0 given 1.1.0's own HOME, TMPDIR and XDG folders):** 1.0.0 first, 1.1.0 refused at startup.
  The desktop: 1.0.0 started while it ran handed its launch to the running instance and exited at once (1.0.0 keeps
  one instance per profile), so it never ran beside it, and the scan went on. The terminal keeps its own data folder:
  1.0.0 ran there, and the scan was refused with the device held; one started during a scan could not mount the device.
- **Syscalls (desktop under strace, run by root):** before the question one plain read-only open and close of the
  device (the check whether reading needs approval; no read), then after consent one `O_RDONLY|O_EXCL|O_NOCTTY|O_CLOEXEC`
  open. With no 1.0.0 the first of its reads came after the after-open checkpoint was released (after the census under
  the claim); with 1.0.0 started at that checkpoint the exclusive descriptor was closed with no read at all.

Each run's own log, with every checkpoint and status line of the 1.1.0 host, is in the trace logs
([desktop](evidence/terminal-gate1/trace-desktop.jsonl), [terminal](evidence/terminal-gate1/trace-terminal.jsonl);
one JSON object per line, and each `result` carries the run's last events).

FileCat 1.0.0's own apphost classifier (`IsFileCatAppHost`, from its `FileCat.dll`) on the 1.1.0 payloads: the desktop
`FileCat`, the terminal `filecat-tui`, renamed copies of both (`nerd-gui`, `nerd-tool`) and both payloads' `FileCat.dll`
are FileCat; the terminal's `FileCat.Terminal.dll` and `/usr/bin/ls` are not. 1.0.0's census also counts any process
named `dotnet`, so a 1.1.0 started as `dotnet FileCat.dll` is a FileCat to it by name.

In the tables, A is the order with 1.0.0 first and B the order with 1.1.0 first. "Its census at X" is 1.0.0's own
census, run just before 1.0.0 was started at checkpoint X: what a 1.0.0 scanner started at that moment would see.

### Desktop

| Host | Run | 1.1.0 | 1.0.0 and the device |
|---|---|---|---|
| desktop | No 1.0.0; then 1.0.0 started during the scan | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (FileCat); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |
| desktop | A: 1.0.0 running first | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| desktop | B: 1.0.0 started at startup-before-write | refused before the device opened | its census at startup-before-write: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at before-consent | refused with the device held, before any read | its census at before-consent: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at after-consent | refused with the device held, before any read | its census at after-consent: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at before-open | refused with the device held, before any read | its census at before-open: running (FileCat); device unchanged |
| desktop | B: 1.0.0 started at after-open | refused with the device held, before any read | its census at after-open: running (FileCat); device unchanged |
| desktop | Census uncertain, no root census | refused before the question | device unchanged |
| desktop | The other 1.1.0 host started during the scan | second host refused before writing | the tui host: refused at startup, no files; device unchanged |
| desktop | A renamed 1.1.0 copy running | 1.0.0 sees the renamed copy | its census renamed 1.1 desktop running: running (nerd-gui); device unchanged |
| desktop | A: 1.0.0 running first, as root | refused at startup | device unchanged |
| desktop | A: 1.0.0 running first, as root and renamed | started; scan refused before the question | device unchanged |
| desktop | No 1.0.0, under strace | scanned | strace: 2 opens, 15 reads, the first after the after-open release; device unchanged |
| desktop | B: 1.0.0 started at after-open, under strace | refused with the device held, before any read | strace: 2 opens, 0 reads, the exclusive descriptor closed unread; device unchanged |
| desktop | A: 1.0.0 running first (1.0.0 in 1.1.0's own profile) | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| desktop | B: 1.0.0 started at after-open (1.0.0 in 1.1.0's own profile) | scanned: 1.0.0 had exited at once (one instance per profile) | its census at after-open: running (FileCat); 1.0.0 exited at once (one instance per profile); device unchanged |
| desktop | No 1.0.0; then 1.0.0 started during the scan (1.0.0 in 1.1.0's own profile) | scanned; 1.0.0 started later exited at once (one instance per profile) | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (FileCat); its root census (1.1 scan open): running; 1.0.0 exited at once (one instance per profile); mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan exited at once; mount and udisksctl, after both exited: mounted; device unchanged |

### Terminal

| Host | Run | 1.1.0 | 1.0.0 and the device |
|---|---|---|---|
| tui | No 1.0.0; then 1.0.0 started during the scan | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (filecat-tui); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |
| tui | A: 1.0.0 running first | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| tui | B: 1.0.0 started at startup-before-write | refused before the device opened | its census at startup-before-write: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at before-consent | refused with the device held, before any read | its census at before-consent: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at after-consent | refused with the device held, before any read | its census at after-consent: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at before-open | refused with the device held, before any read | its census at before-open: running (filecat-tui); device unchanged |
| tui | B: 1.0.0 started at after-open | refused with the device held, before any read | its census at after-open: running (filecat-tui); device unchanged |
| tui | Census uncertain, no root census | refused before the question | device unchanged |
| tui | The other 1.1.0 host started during the scan | second host refused before writing | the desktop host: refused at startup, no files; device unchanged |
| tui | A renamed 1.1.0 copy running | 1.0.0 sees the renamed copy | its census renamed 1.1 tui running: running (nerd-tool); device unchanged |
| tui | A: 1.0.0 running first, as root | refused at startup | device unchanged |
| tui | A: 1.0.0 running first, as root and renamed | started; scan refused before the question | device unchanged |
| tui | A: 1.0.0 running first (1.0.0 in 1.1.0's own profile) | refused at startup | 1.1.0 files after the refusal: none; device unchanged |
| tui | B: 1.0.0 started at after-open (1.0.0 in 1.1.0's own profile) | refused with the device held, before any read | its census at after-open: running (filecat-tui); device unchanged |
| tui | No 1.0.0; then 1.0.0 started during the scan (1.0.0 in 1.1.0's own profile) | scanned; 1.0.0 started later could not mount the device | mount and udisksctl, 1.1 scan open, device held: refused; its census 1.1 scan open: running (filecat-tui); its root census (1.1 scan open): running; mount and udisksctl, 1.0.0 started during the 1.1 scan: refused; 1.0.0 started during the scan ran; mount and udisksctl, after both exited: mounted; device unchanged |

The strace logs ([no 1.0.0](evidence/terminal-gate1/strace-desktop-no-legacy.txt),
[1.0.0 at after-open](evidence/terminal-gate1/strace-desktop-legacy-at-after-open.txt)) hold every open, read and close
of the device by the 1.1.0 desktop and its children. With no 1.0.0: `openat(O_RDONLY|O_CLOEXEC)` and `close` at
07:13:18.76 (the approval check), `openat(O_RDONLY|O_EXCL|O_NOCTTY|O_CLOEXEC) = 190` at 07:13:20.50, the after-open
release at 07:13:20.54, the first `pread64(190, …, 512, 0)` at 07:13:39.89 (after the census under the claim and its
root census), 15 reads in all. With 1.0.0 started at after-open: the approval check at 07:14:07.99, the exclusive open
at 07:14:10.00, the release at 07:14:16.15, `close(189)` at 07:14:20.54, and no read.

## Tests

Full suites at the final source `1c883a73a`, each in one run (Windows at medium integrity, below-normal priority,
`TEMP`/`TMP` = `%LOCALAPPDATA%\Temp`; Linux in WSL Ubuntu 24.04, ext4 home, `-parallel collections`):

| Suite | Windows: total / failed / skipped | Linux (WSL): total / failed / skipped |
|---|---|---|
| `FileCat.Core.Tests` | 14,137 / 0 / 1,673 | 14,132 / 0 / 642 |
| `FileCat.App.Tests` | 4,489 / 0 / 357 | 4,489 / 0 / 488 |
| `FileCat.Terminal.Tests` | 1,044 / 0 / 649 | 1,044 / 0 / 35 |

The gate's own tests:

- `FileCat.Core.Tests.LiveDeviceAdmissionTests`: UDisks2's `flags` option and its wire bytes; errno and UDisks2 failure
  mapping (EBUSY, also in the daemon's own language, is a device in use; refused access asks the system); the reader's
  claim until it closes; what uses a disk (mounts of the disk or its partitions, holders, swap); the strict census taken
  again when unknown and root deciding; the root census answering only as root for a live parent; the pkexec command and
  its nonce; the scan owner's writes only to other disks; a held disk's items matching their review only while the claim
  is held; a disk chosen again closing its earlier reader first, a released choice never opened afresh, a dropped one
  leaving a newer choice; the approval check without opening the disk; ordinary builds never waiting at a checkpoint; and,
  as root with `FILECAT_TEST_LOOP_CLAIM=1` on the VM, the claim on a real loop disk (passed with the root census test,
  2 of 2: [log](evidence/terminal-gate1/root-claim-test-1c883a73a.log)).
- `FileCat.App.Tests`: `DesktopAdmissionTests` (the installed owner reads Linux live devices only through the exclusive
  claim; a scan hold keeps every cooperating start out until it ends), `RecoverySafetyTests` (a Linux device scan needs
  the guard's exclusive scan; a mounted device is refused before its question with the way to free it; the question says
  the device is held; a device mounted after its question is refused when it opens, nothing read; the scan hold from
  before the question, and the same disk chosen again), `RecoveryWriteTraceTests`.
- `FileCat.Terminal.Tests.TerminalLiveDiskTests` (12 tests, 14 cases): the review under the exclusive scan and Esc ending it; Enter's
  checks then the tab whose reader holds the disk; a deleted file recovered from a held disk through the reviewed F5; a
  FileCat found by the recheck under the claim refusing with the disk closed unread; the same disk scanned again; a disk
  in use, another FileCat or the session's own folders refusing before the review; root's census through pkexec, only a
  clear answer admitting; the root census entry refusing an ordinary account; a review never replacing a page opened
  during the checks (and root's census not asked over it); a page Operations opened during Enter's checks staying, the
  review closing in its own place; eight open tabs leaving the disk and the hold released unread; Enter never waiting on
  the loop for a scan running in another tab.

Mutation checks (each change made alone in a scratch copy, then undone): without the earlier reader's release, the
desktop's and the terminal's rescan tests fail (a second exclusive open of a held disk is refused, as the kernel refuses
it); without the panels check, the review-over-another-page test fails; closing the working page instead of the review's
own entry fails the Operations test; releasing the earlier reader on the loop fails the test that a scan in another tab
never blocks Enter; without the tab check and its release, the eight-tab test fails; the approval check before the census
fails the census-order assertion; and a release that keeps the pending choice fails the Core test of released choices.

## Against the plan's trace list

- **Profiles and data roots:** separate (every run) and shared (the same-profile runs).
- **Account and elevation boundaries:** 1.0.0 running as root, under its own name and renamed. An ordinary second account
  was not created on the VM (accounts are the owner's to add); its processes are as unreadable to the 1.1.0 account as
  root's, which is the case the renamed root run exercises: the root census decides.
- **Missing or inaccessible census:** the uncertain-census runs (no administrator answer to the root census).
- **Network-home locks:** none on the VM; not traced.
- **Previous releases and renamed apphosts:** 1.0.0, the one released version, from its own payload; renamed 1.1.0
  copies seen by 1.0.0's census, and a renamed 1.0.0 found by 1.1.0's root census. A framework-dependent
  `dotnet FileCat.dll` launch was not run: 1.0.0's census counts every `dotnet` process by name.
- **Simultaneous starts, idle browsing that spills, orphaned helpers and late cleanup:** properties of the launch guard,
  which this gate does not change; not traced here.
- **"An unprovable case must fail ... before the scan reader opens":** before the question, an uncertain census refuses
  before anything opens the device. After consent the census is taken under the claim, so an uncertain answer there
  refuses with the reader open: held exclusively, unread, then closed. The order is deliberate: a census taken before
  the claim leaves a moment in which a 1.0.0 started between the census and the open would run during the read.

## Residual risks

- A program that writes to the raw device itself (dd, a disk-group member's own tool) is not excluded by the claim; that
  is "writes from the mounted OS or unrelated applications under existing FileCat policy". 1.0.0 never writes raw.
- A FileCat 1.0.0 that starts after the census under the claim runs alongside the scan; it cannot write to the held
  disk, and its own scan refuses (C6).
- A userspace file system that opens the device without `O_EXCL` (exfat-fuse) could still be mounted; Ubuntu 24.04 mounts
  exFAT, FAT and NTFS (ntfs3, or ntfs-3g's fuseblk) through kernel block claims.
- Mounted partitions are no longer scanned on Linux (1.0.0 scanned them): the scan now needs the disk unmounted, and says
  so with the way to unmount. The release notes' Linux line needs this.
- Without a polkit agent and an administrator's answer, an ordinary account's census stays unknown and the scan is
  refused (both hosts); root runs the census itself, and the terminal refuses root by design.
- A 1.0.0 running renamed under another account (root in the trace) does not stop a 1.1.0 launch: the paired launch
  census does not count a process it cannot identify. Live scans still refuse (root's census finds it); its startup
  writes go to its own profile, on another disk than any it scans.
- Any process named `dotnet` counts as a FileCat in the census, as in 1.0.0's (a FileCat run through dotnet cannot be
  told apart by name): a leftover build server refuses the scan, failing safe.
- R in a scan tab rescans through the held reader without a new census: the claim has been held since the census under
  it, so nothing could mount the disk meanwhile.

## Physical USB stick qualification

The owner connected the Silicon-Power 8 GB stick to the Ubuntu VM through VMware Removable Devices. On the guest it is
`/dev/sdb`, 7,796,162,560 bytes, USB serial `220191330237F00268148C7D586`, with one NTFS `FCTEST` partition.
The owner allowed overwriting it, but its existing filesystem sufficed: no overwrite was done. `/dev/sdb1` was
unmounted before the trace. The real 1.0.0 payload, release-test-only 1.1.0 hooks build and 1.0.0 census harness
were staged under `~/fc-gate1` and checked against their recorded SHA-256 values.

A source review from the Gate 1 hooks commit `1c883a73a` to the green main head `ec0805c64` found no change to
the Linux live-device admission, census, claim or reader path. `MainViewModel.Recovery.cs` changed only its Windows
drive and PnP-disk tab opens to run off the UI thread (`044b723df`); subsequent terminal changes concern home
navigation, mouse keys and Disk usage, not the live-device scan. The physical run therefore exercises the same
Linux Gate 1 product path as the current head; the final candidate CI still tests the exact tagged source.

The first physical run, `stick-20261210-physical-8h`, completed one positive desktop case with the whole-device
SHA-256 unchanged. It was paused during GitLab pipeline 3181084703 so the runner's FileCat processes would not
disturb the census. Its per-hash 3,600-second wall timeout elapsed during that pause; the driver exited on resume,
and the exact orphan hash was stopped. This folder is incomplete and is **not** the physical matrix evidence.
The run also exposed a validation-driver cleanup gap: after the positive case, an immediate `umount` of its own
read-only NTFS probe mount failed, and the script did not check the result. The driver now retries and verifies
cleanup; the leftover read-only mount was unmounted and verified absent before the restart.

After the full current-head pipeline passed 23/23 jobs, the stick's serial, size, transport and unmounted state were
reverified. A fresh full matrix, `stick-20261210-physical-restart`, started at about 18:06 CET with the corrected
driver. Its first positive desktop case kept the device SHA-256 unchanged; the probe needed two unmount attempts
for `mount` and one for `udisksctl`, and `/dev/sdb1` was unmounted afterward. The second case also kept the device
hash unchanged. The configured 36 host/run slots produced 32 case results: 17 desktop and 15 terminal. The desktop
classifier slot logged a diagnostic but no result; terminal classifier and both terminal strace slots were no-ops.
The matrix ran on a quiet VM and hashed the whole stick after each case. All 32 cases reported the expected
behavioral verdict and the unchanged baseline SHA-256
`797c80734c2291d6a0228abe6f4b9abeede29f0c5e4bd04b29632c3e96909313`. The final whole-device hash at
22:33 CET was the same. The 1.0.0 apphost classifier returned all eight expected answers; there were no void cases.
The [retained trace](evidence/terminal-gate1/trace-physical-stick.jsonl) has SHA-256
`712e874c4a1a8d91908718188666e611e9791d59ec608e3a488c617f95932a62`; its
[32-row table](evidence/terminal-gate1/table-physical-stick.md) records each case. The separate trace audit checked
the device identity, exact case IDs and verdicts, classifier, per-case/final hashes, launch-order census, mount
refusals and recovery, refused-start writes, renamed/root hosts and both strace read/close paths, with no error.
After the run, `lsblk` still reported the exact USB serial and size, and both `/dev/sdb` and `/dev/sdb1` were
unmounted. No USB overwrite was needed.
