# Fedora RPM and DNF development receipt — 16 December 2026

## Scope and host

This is a **development check**, not a selected feature candidate or a publication decision. The owner has not selected a candidate ref or version. `1.2.0-dev.rpm.1` is a private test label. The source checkout was `codex/post-1-1-implementation` at `00117a52d7d9b8f05a152c9d19121630ee7ccf61` with the packaging edits still uncommitted; the desktop and TUI SBOMs recorded respectively `+dirty.9fb1da0df3a70ef050163bab018086f4ac4d0e774541e9b0422d5918ed919259` and `+dirty.858f2ac7304178ee716281793a141bf92abdff33d286994dbc501858cdb31a6e`. Those IDs describe the exact build inputs, not a clean candidate.

The disposable Hyper-V `FileCat-Fedora-RPM-QA-20261216` (ID `b283e6d4-1848-41c4-8bc8-402943141ebc`) ran Fedora Cloud 45 x86_64, kernel `7.2.11-300.fc45.x86_64`, with Secure Boot enabled and SELinux enforcing. Ordinary `fcqa` was UID 1000 in `unconfined_t`; `/home/fcqa` was Btrfs subvolume 258 with `seclabel`. This was a Cloud image, not stock Fedora Workstation. Its downloaded Azure VHD compressed image matched SHA-256 `4576d9d26b4351bb38e9fe2e414a9609a1f96b24045670f021850f1deb7e5dae` in the Fedora 45 signed checksum file; `gpgv` reported a good Fedora signature from key `4F50A6114CD5C6976A7F1179655A4B02F577861E`. The VM used a 24 GiB dynamic disk; 2.4 GiB was used inside the guest at the last measurement. The test signing key `32CD2371721698674268727D2FDB2DF1D6E1E5E5` was generated only in this VM, with a one-day expiry and no release authority.

## Exact inputs and packages

| Artifact | SHA-256 |
| --- | --- |
| Desktop Linux x64 tar, `FileCat-1.2.0-dev.rpm.1-linux-x64.tar.gz` | `74447aa26fe42325f4a5e36ad544b2ed52228ec902c39a6a391613ec7549e0c3` |
| Desktop tar SPDX SBOM | `58a2e9695aea678ab1d0ab472f2f8efc78c2faff2d48d29e13976c0c6f48c22f` |
| TUI Linux x64 tar, `filecat-tui-1.2.0-dev.rpm.1-linux-x64.tar.gz` | `cd4e60821bea9b487a7a36a47a171541e4f46bbe8a295ea460bd194f9fdc2ad9` |
| TUI tar SPDX SBOM | `233a135d7d43020102a5faff7c8c28583acf81bc209f701b0a690ca2119cfdf9` |
| Development [RPM spec](../../eng/fedora/filecat.spec) used in the VM | `1d19703e1648104c7f2f81976f47e30db5f0a25ff933696d265c09be96385cb7` |
| [Signed snapshot staging script](../../eng/fedora/stage-signed-snapshot.sh) finally used in the VM | `cce9b0ea99ea1deca24eae2e78de8770d3a04d787c315c0a8267de8814e17d7d` |

The ordinary Ubuntu 24.04 WSL2 x64 user built both tar payloads with .NET SDK `10.0.101` from the requested worktree. Desktop and TUI packaging exited 0, each produced a verified SPDX 2.3 SBOM, and the private archives had no group- or other-writable header entry. Their `--private-fedora-payload` mode normalizes tar headers when DrvFS reports all staged files as 0777; normal release packaging still checks staged permissions and does not use this private mode.

The Fedora VM's native `rpmbuild -ba` produced desktop, TUI, shared `filecat-launch-guard`, and a source RPM. The first dependency scan made the TUI uninstallable because .NET's optional tracing provider referred to `liblttng-ust.so.0`, absent from Fedora 45. A loose TUI `--version` ran with that library missing. The spec now filters **only** that auto requirement; the rebuilt TUI required no `lttng` package, and DNF installed it. The final package test used these signed RPMs:

| RPM, `1.2.0-0.dev.rpm.1.fc45.x86_64` | SHA-256 |
| --- | --- |
| `filecat` | `bc329fb9328e14868d5d9093da2923b90f84bbf0f79fcd60b08226dffc5d4e82` |
| `filecat-tui` | `cbebe63b024be7144a00a8bb13c6fb9e92155192d048aca98f264a97afaa973a` |
| `filecat-launch-guard` | `b413249094c4b58f926cb17fffd9ceeb4bdad5ea01aae8420c9a485475d38868` |

`rpm -Kv` reported the exact QA fingerprint and good header and payload SHA-256 checks on all three. `createrepo_c` ran only after RPM signing. The detached `repomd.xml.asc` signature verified with GPG. DNF with `gpgcheck=1` and `repo_gpgcheck=1` imported the key separately for repository metadata and the RPM transaction, then installed the packages by name from the local signed repository.

## Installed package and trust checks

| Route | Observed result |
| --- | --- |
| TUI first, then desktop | Both DNF installs passed. `/usr/bin/filecat-tui` resolved to `../../opt/filecat-tui/filecat-tui`; the TUI printed its source identity. The shared guard files were `0644 root:root`. |
| Installed ordinary TUI on Btrfs | A bounded PTY run stayed active for 3 seconds, produced 30,968 output bytes, showed no startup refusal, and created the default FileCat profile directories on Btrfs. The harness terminated the remaining child and found no task process afterward. Its F10 injection was not proven to close the UI. This checks startup, not interactive file jobs. |
| Remove TUI with desktop installed | DNF removed only TUI. Desktop and guard packages remained; guard inodes stayed `2940` active and `2939` admission. |
| Remove desktop with TUI installed | DNF removed only desktop. TUI and guard packages remained; the same guard inodes persisted, and `filecat-tui --version` ran. |
| Reboot with only TUI installed | System tmpfiles recreated `0644 root:root` guard files at new boot inodes `1648` active and `1647` admission. TUI command and the bounded ordinary PTY startup passed again on Btrfs. |
| Desktop first, then TUI, lower test release | Both signed `0.dev.rpm.0.fc45` packages installed separately with the guard. The TUI startup check passed. The lower release used the **same tar payloads**, so this proves RPM transaction ordering, not a historical application migration. |
| Upgrade to `0.dev.rpm.1.fc45` | DNF replaced all three packages from the newer signed snapshot. `rpm -V filecat filecat-tui filecat-launch-guard` printed no differences; TUI startup passed. Both live guard inodes stayed `1648`/`1647`. A task-created file under `~/.config/FileCat` retained SHA-256 `ab1f7be8b3f9fbd146baf5cfdb3e9cbb04706ac249ebba2496087128be8a00a5`; this checks package retention, not actual saved-settings migration. |
| Invalid metadata signature | A copy of `repomd.xml` altered after signing was rejected. With `skip_if_unavailable=false`, DNF exited 1 with `Bad PGP signature` and did not use that metadata. DNF's default optional-repository behavior had printed the error but returned 0 for an empty `repoquery`, so the proposed `.repo` template explicitly sets `skip_if_unavailable=0`. |
| Correctly signed metadata, unsigned TUI RPM | DNF exited 1 at transaction verification: `The package is not signed.` No FileCat package or guard was installed after that negative run. |

## Snapshot pointer finding and correction

A single-entry mirror list pointed first to a signed snapshot containing the lower-release RPMs, then to the newer signed snapshot. With old metadata cached, DNF tried to download `filecat-tui-...rpm.0...` from the **new** snapshot path and failed. This rejects the snapshot-local package layout for publication. Repository rollback did not downgrade the already installed `rpm.1` package, but that alone does not solve a stranded cache.

The revised design keeps signed metadata in immutable snapshots and RPM bytes in a stable content-addressed pool. `createrepo_c --baseurl` placed `xml:base="file:///home/fcqa/rpmqa/pool/"` on the package locations, with each `href` under `sha256/<prefix>/<full-sha256>/<filename>`. Using a single-entry mirror list, DNF downloaded the exact `rpm.0` bytes after moving the pointer to the newer metadata and the exact `rpm.1` bytes after moving it back. The two downloaded TUI RPM hashes matched `f987c898341e69208e63397dbcd66cb182aec72b59317ae00c70e1840bdca121` and `cbebe63b024be7144a00a8bb13c6fb9e92155192d048aca98f264a97afaa973a` respectively. The [staging script](../../eng/fedora/stage-signed-snapshot.sh) then produced a metadata-only signed snapshot from the exact three `rpm.1` files; it reverified the copied pool objects, DNF accepted its signature from a fresh repository cache, and DNF downloaded a byte-identical TUI RPM from the pool. The final script-generated `repomd.xml` and detached signature hashed `a86b504278885e8a499d7f52ef2536e98b83c3f7b2b7f2099be4e7db64ce967f` and `1c5e60bc9d2afff7b98141cf19e971de2852d340f751d55d91dba7655b529d21`. The script refused unsigned RPMs, a non-HTTPS URL without the explicit local QA switch, and an existing snapshot ID; that switch is also blocked in CI.

All repository tests used local `file://` URLs inside this disposable VM. They do **not** close HTTPS upload and hash verification, cold-client and concurrent refresh cutover, public key distribution, stock Workstation GUI launch, native installed archive-write routes, or candidate signing and publication. The release key, owner candidate, private GitLab job, full SBOM inventory, COPR license assessment, and full settings/workspace upgrade remain open. No Btrfs archive route or RPM repository is enabled for publication by this receipt.

## Cleanup

The guest was powered off and the verified Hyper-V VM ID `b283e6d4-1848-41c4-8bc8-402943141ebc` was removed. The exact task directory `E:\FileCat\.tmp\worktrees\post-1-1-implementation\.tmp\post-1-1-tests\fedora-rpm-qa-20261216` was then removed, including its 3,997,171,712-byte dynamic VHDX, 639,339,252-byte compressed source image, generated SSH and GPG keys, RPMs, repositories and temporary build outputs. The pre-existing `FileCat-FQ-W11` remained Running and `FileCat-W10` remained Off; neither was changed by this check. The Mac's pre-existing ARM64 VM was not used for this Fedora route.
