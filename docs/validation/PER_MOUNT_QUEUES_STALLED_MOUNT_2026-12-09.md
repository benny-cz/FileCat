# Per-mount I/O lanes: a real stalled mount on Linux and macOS (9 December 2026)

Change: [per-mount I/O lanes](../design/FILECAT_PER_MOUNT_QUEUES.md) on `claude/release-1-1-0-mounts`. Commit tested:
`b88ffb764` (implementation `f8a256074` and the harnesses). The later commits add a Linux test and documents; the
product code is the same, and the macOS check below was run again at `94fb673b2`.

## What was run

`PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings` (FileCat.Core.Tests), through
`eng/validation/per-mount-queues/stalled-mount-linux.sh` and `stalled-mount-macos.sh`. Each harness mounts a file
system served by a user-space server, writes three files in a folder there and 50 files in a folder on the startup
disk, stops the server with SIGSTOP and runs the test. The test uses FileCat's default `DeviceIoScheduler` (two
workers per lane; more only after a call is 8 s overdue) and `LocalFileSystemProvider`:

1. three `ListingModel`s load the folder on the stopped mount; after 2 s all three must still be loading, or the run
   shows nothing;
2. a fourth `ListingModel` loads the local folder, timed until it is complete;
3. the harness's resume command lets the server go on, and the stalled listings must then finish.

Per-mount keys must list the local folder within 2 s while the three stalled listings still load.
`FILECAT_TEST_STALLED_KEYING=root` runs the same build with the provider keying every local path `/`, as before 1.1.0,
and then asserts the opposite: the local folder waits at least 5 s (or never lists in the 30 s it is given).
Each harness unmounts, ends its server and removes its folder; after every run no folder, mount or server was left.

## Linux: an ntfs-3g FUSE server stopped

Ubuntu 24.04.5 test VM, kernel 7.0.0-44, a self-contained `linux-x64` Release publish of FileCat.Core.Tests at
`b88ffb764` (.NET 10.0.14). ntfs-3g 2022.10.3 was already installed; nothing was installed. An NTFS image made with
`mkntfs` is mounted by `sudo -n ntfs-3g -o allow_other,uid=…,gid=…`, a FUSE server running as root, which
`sudo -n kill -STOP` stops (a listing of a folder there always asks the server). The VM's CI runner had no job.

```
bash ./stalled-mount-linux.sh ./publish/FileCat.Core.Tests
FILECAT_TEST_STALLED_KEYING=root bash ./stalled-mount-linux.sh ./publish/FileCat.Core.Tests
```

| Keying | Device keys (stalled, local) | Stalled listings after 2 s | Local folder listed | Stalled listings after the server went on | Test |
|---|---|---|---|---|---|
| Per mount | `/var/tmp/filecat-stalled-mount.kZfyty/mnt`, `/` | all 3 loading | in **19 ms** (51 rows), the 3 still loading | finished in 24 ms | passed |
| `/` (before 1.1.0) | `/`, `/` | all 3 loading | in **6,481 ms**, when the watchdog gave up on the two stalled calls holding the lane and added workers | finished at once | passed (waited ≥ 5 s) |

## macOS: a WebDAV server stopped

The test Mac (M1, macOS 27.2.1), a Debug build of a `b88ffb764` snapshot made there with .NET SDK 10.0.101 (runtime
10.0.12). No administrator rights: `readonly_webdav.py` serves a folder on 127.0.0.1 and `mount_webdav -S -o nobrowse`
mounts it in a folder of the account's own (`-S` keeps every system dialog away); `kill -STOP` stops the server. A
probe beforehand showed `ls` of a folder there waiting for the 40 s the server was stopped, the mount staying mounted,
and the listing completing at once after SIGCONT. The Mac's CI runner had no job.

```
bash eng/validation/per-mount-queues/stalled-mount-macos.sh dotnet tests/FileCat.Core.Tests/bin/Debug/net10.0/FileCat.Core.Tests.dll
FILECAT_TEST_STALLED_KEYING=root bash eng/validation/per-mount-queues/stalled-mount-macos.sh dotnet tests/FileCat.Core.Tests/bin/Debug/net10.0/FileCat.Core.Tests.dll
```

| Keying | Device keys (stalled, local) | Stalled listings after 2 s | Local folder listed | Stalled listings after the server went on | Test |
|---|---|---|---|---|---|
| Per mount | `~/filecat-stalled-mount.YqOMjG/mnt`, `/` | all 3 loading | in **17 ms** (51 rows), the 3 still loading | finished in 12 ms | passed |
| `/` (before 1.1.0) | `/`, `/` | all 3 loading | **not within 30 s** | finished in 12 ms | passed (never listed) |
| Per mount, at `94fb673b2` | `~/filecat-stalled-mount.KmGaxm/mnt`, `/` | all 3 loading | in **14 ms** (51 rows), the 3 still loading | finished in 12 ms | passed |

On macOS the shared lane never recovered: a listing of a network volume runs inside
`SystemPrompts.ReadingFolder`, which stops the call's hang clock while macOS may be asking whether FileCat may read
network volumes (I685). A probe showed `statfs` on the stopped mount answering at once with `MNT_LOCAL` clear, so the
folder is taken for a network volume and the read then waits with the clock stopped. Until that question has been
answered once, the watchdog never counts such calls as hung, so before 1.1.0 a stopped network mount could hold every
local listing for as long as it stayed stopped. With per-mount keys it holds only its own lane.

## Platform suites at `b88ffb764`

Debug builds, `dotnet test tests/FileCat.<Project>.Tests -c Debug --no-build --blame-hang-timeout 10m`, one project
after another on each machine.

| Project | Windows 11 (medium integrity, private `TEMP`) | Linux (WSL Ubuntu 24.04, clone of the branch) | macOS 27.2.1 (over ssh, snapshot of the branch) |
|---|---|---|---|
| FileCat.Core.Tests | 12,455 passed, 0 failed, 1,664 skipped | 13,475 passed, 0 failed, 639 skipped | 13,410 passed, 0 failed, 704 skipped |
| FileCat.Terminal.Tests | 386 passed, 0 failed, 608 skipped | 960 passed, 0 failed, 34 skipped | 364 passed, 0 failed, 630 skipped |
| FileCat.App.Tests | 4,108 passed, 0 failed, 343 skipped | 3,967 passed, 0 failed, 484 skipped | 3,949 passed, 0 failed, 502 skipped |

At `94fb673b2`, `MountPointsTests` and `PerMountQueueTests` passed on Windows (15 passed, 3 Unix-only skipped), in WSL
(17 passed, the harness-only case skipped; the `/dev/shm` case ran) and on the Mac (16 passed, 2 skipped).

On the Mac the App suite left 14 test profiles (`profiles/`, `scratch/` and `hex-recovery/` entries named
`recovery-test-…`, `work-…`, `guard-owner-…`, `independent-…`, `ipc-guard-…`, `instance-fifo-…`) in the account's real
FileCat data folder, as earlier runs there had; they were removed, leaving the folder as it was listed before the runs.
