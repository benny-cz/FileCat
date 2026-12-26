# Fedora SELinux denied-label development receipt

15 December 2026. This is an ordinary-account, native policy refusal check for work package I. It covers the held-file TAR update metadata step on a **disposable Fedora 45 Cloud Base x86_64 VM**, not an installed FileCat package or stock Workstation.

| Identity | Observation |
| --- | --- |
| Source | Branch `codex/post-1-1-implementation`, base checkpoint `a8739afc0b802f2790c5a469c58b4c08516809e3`. The VM received a `git archive HEAD` snapshot, SHA-256 `66330042b9ce12d7914874170b6af4f9283d09d73fa9561895a6087100037114`, plus the final focused test source from this branch, SHA-256 `00340d1e4d45ab6ebaa8aeaca90ec5b7eb12b7fd815c2c4bba4506aeb8368aa7`. The archive and overlay hashes were checked on the VM. |
| Build and test binary | Fedora .NET SDK `10.0.115`; the pinned `10.0.101` `global.json` and restore locks were adjusted **only in the disposable source copy**. `dotnet test -r linux-x64 -p:FileCatUpdateDependencyLocks=true` built Core and its tests. Final test DLL SHA-256 `be3efa8454b02297e3846a7c43744415712efc8abd962f9ac602d1cf89187457`. No installed or signed product package was built here. |
| Host and account | Linux kernel `7.2.11-300.fc45.x86_64`, SELinux enforcing (`/sys/fs/selinux/enforce` = `1`); `fcconfined` is a separate ordinary login mapped to `user_u:user_r:user_t:s0`. The VM's administrator account was not the test process. |
| Filesystems | `/home` on `/dev/sda3[/home]` Btrfs subvolume 258, `rw,seclabel`; a task-owned 128 MiB loop image mounted at `/mnt/filecat-selinux-ext4`, ext4 `rw,seclabel`. Both fixtures used a private mode-0700 directory and an owned mode-0600 `original.tar`. |

An initial probe under the VM's ordinary but `unconfined_t` administrator could read and apply all tested labels. A separate `user_t` login supplied a real policy refusal. For both Btrfs and ext4, the administrator prepared a readable `var_t` labeled original containing `old archive`. The confined login read its bytes and raw `security.selinux` value. A direct held-descriptor `fsetxattr` attempt to apply that value to an owned, `user_home_t` staged file returned `EACCES` (errno 13) for both `var_t` and `etc_t` in the Btrfs policy probe. `shadow_t`, `sshd_key_t` and `unlabeled_t` originals could not be opened by this account and therefore do not form readable-archive fixtures.

The opt-in [`Fedora_SELinux_denied_context_correction_keeps_the_original_and_private_stage`](../../tests/FileCat.Core.Tests/UnixArchiveStorageTests.UpdateMetadata.cs) test then used FileCat's actual held archive transaction. With `FILECAT_QUALIFY_FEDORA_SELINUX_DENIED_ROOT` set to each administrator-prepared directory, `ApplyUpdateMetadata` refused the denied label correction with `ArchiveWriteReason.NeedsReview` and a SELinux-context error. The test verified that `original.tar` retained its old bytes and label, the new bytes stayed in a private stage with its distinct label, and `ExchangeRetainedAcrossParents` rejected the unapplied observation. The stage was still present for review after the test. Results:

| Route | Focused result |
| --- | --- |
| Fedora Cloud x86_64, Btrfs home, SELinux enforcing, `user_t` | **1 passed, 0 failed, 0 skipped**, exit 0. |
| Same host, task-owned ext4 loop mount, SELinux enforcing, `user_t` | **2 passed, 0 failed, 0 skipped**, exit 0, same test DLL: denied correction and permitted distinct-label correction. |

An unreadable-label *while the archive itself remains readable* was not established. The tested restrictive labels denied opening the file, and an `LD_PRELOAD` `fgetxattr` fault injector returned `ENODATA` in a Python held-file control but did not intercept the .NET native call in the FileCat test. That attempted injection supplies **no FileCat unreadable-label pass**. The unreadable-label fixture remains open, as do an installed Workstation package, the candidate Btrfs/ext4 archive routes, signed RPM and DNF trust, snapshot cutover, Secure Boot and owner release selection. This receipt does not enable Btrfs writing in the production route table.
