# Fedora SELinux unreadable-label development receipt

16 December 2026. This is a focused, ordinary-account source check for work package I. It is not a stock Fedora Workstation or installed package check.

| Identity | Observation |
| --- | --- |
| Source | Branch `codex/post-1-1-implementation` at `12d8da277f6831cbfbd2f4b7819823fa57c8b784`, plus the focused test in `UnixArchiveStorageTests.UpdateMetadata.cs` (SHA-256 `6451750b922e92b303d0e5dd73463acf5df826501284f99f6fb99febc752be12`). The `git archive HEAD` gzip snapshot was SHA-256 `b0228a4f2896bbad3e93d2263c5bca12d95b906a3ddd85d978e2c977a459d164`; the test file was copied over that snapshot and its hash checked in the VM. |
| Build | Fedora .NET SDK `10.0.115`; the pinned `global.json` SDK version and restore locks were adjusted only in the disposable source copy. Core test DLL SHA-256 `18e5c19053a2d8d7973154c3f86ab4c306ff187991497556b2f36aa8c4dfc6b0`. No signed or installed FileCat artifact was built. |
| Host | Temporary Hyper-V Fedora 45 Cloud Base x86_64 VM, kernel `7.2.11-300.fc45.x86_64`, SELinux enforcing. The [Fedora Cloud image](https://fedoraproject.org/cloud/download/index.html) compressed SHA-256 matched the published `4576d9d26b4351bb38e9fe2e414a9609a1f96b24045670f021850f1deb7e5dae`; the downloaded checksum file's OpenPGP signature was not checked because the workstation GPG executable would not launch. |
| Filesystems and users | `/home` on Btrfs subvolume 258 with `seclabel`; a task-owned 128 MiB ext4 loop mount with `seclabel` for the positive control. The archive refusal ran as ordinary UID 1001, `user_u:user_r:user_t:s0`; the positive control ran as ordinary UID 1000. |

## Native policy probe and FileCat result

A minimal task-only SELinux module defined `filecat_label_probe_t`. With the type carrying `file_type` and an explicit `user_t` grant for `open`, `read`, and `getattr`, the confined account read the file bytes, `fstat`, and the raw `security.selinux` value. After the file was labeled, the module was revised to grant only `open` and `read` and to omit `file_type`. The same confined account read all 21 original bytes (SHA-256 `047a39e6c2aa98c8855dd75c7627a200feeab34891d433c3d869d1f19c0438fa`), while held-descriptor `fstat`, `fgetxattr("security.selinux")`, and `flistxattr` each returned `EACCES` (errno 13). The task policy source was SHA-256 `b832e72c0f412d545c8f5d70af56e93fc30a96e2cba9778198ab144b31d9a4ec`.

The opt-in `Fedora_SELinux_unreadable_label_and_stat_refuse_before_a_stage_exists` test ran against this Btrfs fixture through FileCat's `UnixArchiveDirectory.OpenSource` route: **1 passed, 0 failed, 0 skipped**, exit 0. FileCat returned `PublicationUnavailable` while adopting the original, before it could create a private stage. The directory still contained only `original.tar`, and a separate direct byte-read probe found the same original hash afterward. With the fixture variable absent, the test was skipped in the normal test lane (**1 skipped**, exit 0).

The existing positive `Fedora_SELinux_context_is_corrected_on_the_private_stage_before_exchange` test passed **1/1**, exit 0, on the ext4 control with `TMPDIR` set to that mount. Its first attempt used Fedora's tmpfs `/tmp` and failed the archive volume admission before any label operation; this is outside the test's required ext4 route. The corrected ext4 rerun is the positive result.

This establishes a byte-readable but metadata-denied fail-closed case. It does **not** close the narrower gate for a stat-readable archive whose label alone is unreadable or missing, nor the installed Workstation, signed RPM, DNF repository, stock Secure Boot, and selected-candidate gates. The synthetic module is not stock Fedora policy. The temporary Fedora VM, its checkpoint and disk, the ext4 loop fixture, and the Mac ISO-building folder were removed; `FileCat-FQ-W11` remained running and `FileCat-W10` remained off. The task VM folder on `V:` was absent after cleanup, with `195351683072` bytes free.
