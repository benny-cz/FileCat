# Per-mount I/O lanes on Linux and macOS

Status: implemented for 1.1.0 on `claude/release-1-1-0-mounts` (December 2026). Evidence:
[the stalled-mount record](../validation/PER_MOUNT_QUEUES_STALLED_MOUNT_2026-12-09.md).

## The problem

`DeviceIoScheduler` runs I/O per device key: two workers per device, more only after a call is 8 s overdue (at most
six), and a backlog per device. Its point is that a device that stops answering holds only its own work (plan §6.3).
`PathUtil.GetDeviceKey` returned a path's root, so on Linux and macOS every local path had the key `/`. All local
listings, metadata, pictures, quick view, analysis and background work shared one lane, and a mount that stopped
answering (NFS, SMB, FUSE, WebDAV) took that lane's workers: every other local folder waited until the watchdog gave
up on the hung calls, and after six hung calls it waited for good. This was recorded as "Deferred: per-mount keys" in
[the column ownership plan](FILECAT_COLUMN_OWNERSHIP_IMPLEMENTATION_PLAN.md) and as finding 1 of
[the CAB final review](../validation/cab-archive/CAB_FINAL_REVIEW_3CF3_20261205.md).

## The change

On Linux and macOS a path's device key is now **the mount point that holds it**, spelled as the mount table spells it:
`/`, `/home`, `/mnt/nas`, `/Volumes/Backup`. Windows keys are unchanged (`C:`, `\\SERVER`).

- **Found by name, never by touching the path.** `MountPoints` reads the kernel's table: `/proc/self/mountinfo` on
  Linux (procfs answers from memory; no file system is asked), `getfsstat` with `MNT_NOWAIT` on macOS (what the kernel
  holds, a stopped file system included). The path is normalized by name (`.`, `..`, doubled separators), as the kernel
  resolves it; no link is followed.
- **Cheap on hot paths.** `GetDeviceKey` runs per drawn row on the UI thread (`TabViewModel.CaptureMetadataContext`).
  A lookup tries the path and each folder above it against a dictionary of mount points, without making a string
  (`MountPointsTests.A_lookup_makes_no_string`: under 1 KB for 10,000 lookups against 2,002 mounts). The table is read
  on the first lookup; after that, a lookup that finds it two seconds old answers from it and has it read again on the
  thread pool, so no caller but the first waits for a read.
- **Stable for work already running.** Every holder captures the key when it queues work: a work item stays in its
  lane, `Job.DeviceKey` is fixed at submission, and every permit, turn and lease (details admission, analysis turns
  and scans, metadata backlog counts, the terminal's lanes) releases the key it took. A mount that appears or goes away
  moves only work asked for after the next read. A read that fails keeps the table read before it; with no table ever
  read, every path is on `/`, as before.
- **macOS** matches mount points in any letter case and either Unicode form (APFS compares names that way).
- **gvfs** (`fuse.gvfsd-fuse`, `/run/user/ID/gvfs`) is one FUSE mount for every share the desktop opened, each served
  by its own backend; FileCat opens Linux SMB shares there. Each share's folder (`…/gvfs/smb-share:server=nas,share=x`)
  is a lane of its own.

## Consumers

| Consumer | What the key does there | Per-mount on Unix? |
|---|---|---|
| `DeviceIoScheduler` lanes and health (`Run`, `RunOwned`, `GetHealth`, `HealthChanged`) | Workers, backlog, hang watchdog, "not responding" per key | **Yes**, the point of the change. The window's message now names the mount ("/mnt/nas is not responding. Other drives keep working…"), which was true on Windows only. The key comparer stays ordinal ignoring case: two Linux mounts whose names differ only in case share a lane |
| `ListingModel.StartPipeline` (`provider.GetDeviceKey`, captured per pipeline; supplementary hidden-data listings through `FileObservationRequests`) | Lane of a folder's enumeration | **Yes**: a hung mount's listings no longer hold other folders' listings. A refresh after the table changed goes to the new lane |
| `LocalFileSystemProvider.GetDeviceKey` → `PathUtil.GetDeviceKey` | Key of every local location | **Yes** (this is where it changes). `WindowsFileSystemProvider`'s override (mapped drives share their server's lane) is unchanged |
| Path-based provider keys: `ZipProvider`, `ArchiveProvider` (outermost file), `HiddenDataProvider` (the file), `RecoveryProvider` (an image file; a raw device keeps its device path) | Lane of reads inside the container | **Yes**: an archive's reads go to the mount that holds the archive |
| Other provider keys: SFTP (`sftp://host:port`), Unix network (`net:server`), MTP, Computer, result sets, `SyntheticListingProvider` (inner provider's) | Per server or per provider | Unchanged; not paths |
| `JobManager` device-busy serialization (`Job.DeviceKey`, `QueueMode.Queue`, lines 545 and 1030) | Queued jobs on one device run one at a time | **Yes**: as on Windows, where `C:` and `D:` queue apart even on one disk. A job waiting on a hung mount no longer holds queued jobs for other mounts; two partitions of one disk now run side by side, as two Windows volumes do |
| Hard links (`LinkPlanner.Check`) and `VolumeInfo.DeviceKey` | A hard link must be on its file's device | **Yes**: `link(2)` refuses across mounts (`EXDEV`), on Linux even between two mounts of one file system. On Unix `VolumeInfo.DeviceKey` was already the mount point from `DriveInfo`, chosen by name prefix (so `/mnt/data` held `/mnt/datastore`); it is now the same mount key, matched by whole names, and `VolumeInfo.Unknown` agrees with it. macOS firmlinks (`/Users` on `/` by name, on `/System/Volumes/Data` in fact) are keyed apart, as `DriveInfo` keyed them before |
| `MetadataService`: `Schedule` (lane and `_outstanding` backlog per key) | Visible rows' metadata | **Yes**, with the listing's key as before |
| `MetadataService.Compute` observation admission (`IsAdmittedFor(GetDeviceKey(path))`) | An admitted producer reads only its own device inline | **Yes, widened**: a row that is itself a mount point (in `/mnt`, `/media/u` or `/Volumes`) now has another key than its folder. The check accepts the row's own device or its folder's, so such rows are observed with their folder as the listing read them, as before 1.1.0. On Windows both keys are always the same volume |
| `FileObservationRequests` / `DetailsAdmission` (four reads per device, eight per process) | Bounded native detail reads | **Yes**: a hung mount holds at most its own four; the process-wide eight remain a shared bound |
| Analysis: `IAnalysisBackend.IoDeviceKey`, `AnalysisPrivateRoot.DeviceKey`, `AnalysisStorageOptions.DeviceKey`/`ProfileDeviceKey`, `AnalysisIo` turns, `AnalysisScanDevices` | Lanes, one native call and one traversal per device | **Yes**: scans of two mounts run side by side; a hung mount stops only its own. Private-root containment is decided by native identities, never by keys, so the exclusion of FileCat's own state is unchanged. `AnalysisIoDevices` holds at most two captured devices: an operation that touches three mounts (a private store on one, a profile on another, an export to a third) is now refused on Linux and macOS as one that touches three drives is on Windows |
| `ComparisonIo`, edit sessions, permissions, recovery, storage, pictures, quick view and the other App lanes keyed by `GetDeviceKey` | Lane of their I/O | **Yes**, all through the same keys |
| `SearchEngine.CarriesHiddenData` (its own scheduler, keyed per path) | Hidden-data inventories during a search | **Yes** |
| Terminal (`src/FileCat.Terminal`): listing and background lanes; its own `check:`, `facts:` and `link-target:` lanes | Checks, facts and link targets per mount, apart from the listings | **Yes**. The listing lanes are now per mount as well; the terminal's lanes were already per mount and now use `GetDeviceKey`, normalized by name |
| `TabViewModel.IsSlowLocation`, `SlowMetadataOrigin` | Slow-location gates | Unchanged: they look for UNC keys, which a mount point never is |
| `FileCatEventSource` `QueueDepth`, `DeviceHealth` | Opt-in diagnostics | Now carry the mount's path |

## Limits

- **By name, not through links.** A symbolic link into a stopped mount (`~/nas` pointing at `/mnt/nas`) is keyed by the
  link's own path, since following it would ask the mount. Listing the folder that holds a mount point (`/mnt`) still
  reads that entry's attributes on the folder's lane, and so waits with the stopped mount, as `ls -l` does.
- **New mounts are seen within about two seconds**, when the table is next read.
- **One file system, several lanes**: bind mounts, a mount seen through macOS firmlinks. Never one lane for two mounts.
- **Multiplexing FUSE servers** other than gvfs (kio-fuse, rclone unions) are one lane per mount.

## Tests

- `MountPointsTests` (Core): nested, bind and stacked mounts; mount points with spaces, tabs, backslashes and UTF-8 in
  octal escapes; `/` when the table cannot be read; a failed re-read keeps the last table; a stale table answers while
  one background re-read runs; normalization; macOS case and Unicode forms; gvfs shares; no allocation per lookup;
  `GetDeviceKey` per mount on Linux and macOS and unchanged on Windows; `GetVolumeInfo` by whole names.
- `PerMountQueueTests.Work_blocked_on_one_mount_delays_neither_another_mount_nor_the_root` (Core): twelve calls held on
  one mount's lane, with no replacement workers, while calls on another mount and on `/` answer.
- `PerMountQueueTests.A_folder_on_another_mount_lists_while_the_temp_mounts_workers_are_held` (Core, Linux, every run):
  keys from the real mount table; with both workers of the temporary folder's mount held, a folder in `/dev/shm` lists
  through `ListingModel` while the temporary folder's listing waits.
- `PerMountQueueTests.A_stalled_mount_holds_only_its_own_listings` (Core, run by
  `eng/validation/per-mount-queues/stalled-mount-{linux,macos}.sh`): a real FUSE (Linux) or WebDAV (macOS) server
  stopped with SIGSTOP; three `ListingModel`s of a folder there and one of a local folder, on FileCat's default
  scheduler. `FILECAT_TEST_STALLED_KEYING=root` runs the same build with every local path keyed `/`, as before 1.1.0.
