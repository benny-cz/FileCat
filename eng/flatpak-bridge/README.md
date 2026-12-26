# The host service of FileCat's Flatpak

FileCat starts only once it holds its launch locks. One is the machine's: it keeps a scan of a disk apart from running
FileCats. The other is the account's: it keeps two FileCats from changing the same files at once. They are files in
`/run/lock` and `/run/user/UID`, and before the start FileCat also looks for older FileCats that don't use them.

A Flatpak can do none of this from inside. Its sandbox shows root as nobody (UID 65534), so root's lock files look like
anyone's; it has a `/run` of its own; and it doesn't see the system's processes. This folder holds the small service that
does it from outside. It runs as root, and systemd starts it with the first connection. Of root's rights it keeps two,
`CAP_SETUID` and `CAP_SETGID`: it makes an account's lock file and reads the account's programs as that account. It is a
package of its own, `filecat-flatpak-bridge`. Without it the Flatpak doesn't start: it says what to install, before it
writes a profile.

| File | Installed as |
|---|---|
| `filecat-account-bridge.py` | `/usr/libexec/filecat/filecat-account-bridge.py` |
| `filecat-account-bridge.socket`, `.service` | `/usr/lib/systemd/system/`; the socket is `/run/filecat/bridge-v1.sock`, open to every account |
| `filecat-launch-guard.conf` | `/usr/share/filecat-flatpak-bridge/`, not `tmpfiles.d`: a native FileCat package brings the same rule there |
| `host-readme.txt` | `/usr/share/doc/filecat-flatpak-bridge/README`, for the administrator |

| System | Package | Built by | The socket after a first installation |
|---|---|---|---|
| Debian, Ubuntu, Linux Mint | `.deb`, for every architecture | [package-host.sh](package-host.sh) | on |
| Fedora | RPM (`noarch`) | [filecat.spec](../fedora/filecat.spec), with [a preset](../fedora/filecat-flatpak-bridge.preset) | on, unless the administrator's presets say otherwise |
| Arch Linux | pacman package (`any`), from the `.deb` | [PKGBUILD](../arch/filecat-flatpak-bridge/PKGBUILD) | off, as Arch's packages leave it; pacman shows the command |
| NixOS | `programs.filecat.flatpakBridge.enable` | [flatpak-bridge.nix](../nix/flatpak-bridge.nix), from the `.deb` | on |

The socket unit makes the machine's lock files as it starts, so before anyone signs in: on some systems every account can
create files in `/run/lock`, and could take their names.

An update restarts the socket and leaves one that the administrator turned off alone. No package ever removes a lock file,
because a running FileCat may hold it. Releases after 1.2.0 have the `.deb`, the RPM and an SBOM for each.

FileCat's side is [FlatpakBridgeGuard.cs](../../src/FileCat.Core/State/FlatpakBridgeGuard.cs). It is compiled only into the
Flatpak (`-p:FileCatFlatpak=true`), where the file `/.flatpak-info` selects it.

## A start, step by step (protocol 1)

| FileCat sends | The service |
|---|---|
| `B` and the protocol it speaks | takes the caller's account and process from the kernel (`SO_PEERCRED`, `SO_PEERPIDFD`, and `SCM_CREDENTIALS` with each message); checks the machine's two lock files; takes the admission lock, for which every start queues; sends `F` with a read-only descriptor of the machine's lock |
| `L`, once it holds that lock shared | finds the lock in `/proc/locks` under the caller's process and gives admission back; waits for its turn and looks for a FileCat without the locks; sends `G`, then `F` with a read-only descriptor of the account's lock |
| `A`, once it holds that lock alone | finds that lock in `/proc/locks` too; sends `S`: FileCat may start |

A FileCat that starts at the same moment has no lock yet. So the service goes on looking for three seconds after its first
look before it refuses because of one, as a native FileCat does.

FileCat keeps both descriptors for as long as it runs. It holds the machine's lock throughout, and the account's during its
start and each change of files. Nothing depends on the service after `S`: it can stop, be updated or be removed, and the
locks stay with the FileCats that hold them.

A refusal is `D`, a reason, and the oldest and newest protocol the service speaks. FileCat turns the reason into what to do
([StartupRefusalAlert.cs](../../src/FileCat.App/StartupRefusalAlert.cs)); the details are in the journal
(`journalctl -u filecat-account-bridge`).

| Reason | Meaning |
|---|---|
| 1 | The service doesn't speak this protocol: update the older of the two |
| 2 | A lock file of the machine is missing or not root's |
| 3 | A scan of a disk is running |
| 4 | A FileCat without the locks is running |
| 5 | The other processes could not all be looked at within five seconds, or `/proc` hides them from the service (`hidepid`; [the administrator's README](host-readme.txt) has the setting) |
| 6 | The account's folder in `/run/user` is missing or not its own |
| 7 | More than 32 requests of this account at a time, or 128 in all: FileCat asks again for up to ten seconds. Or no turn within twelve seconds to look at the other processes, or to look again |
| 8 | The kernel is older than Linux 6.5 (`SO_PEERPIDFD`) |
| 9 | Anything else |

Each request has a thread and time limits of its own, so a caller that says nothing keeps only itself waiting. All others
wait only for the step between `F` and `L`, and that has the shortest limit, three seconds.

A descriptor that its caller has not read yet counts against root, also after the service has closed the connection. The
service can send one only while no more than 2048 of them, sent by any of root's programs, are on their way. So a request
that ends with one unread keeps its place, one of its account's 32, until the caller has read it or is gone. Four accounts
could keep all 128 places like that.

Looking at the other processes is the costly part. At most four starts of an account do it at a time, and sixteen in all; the
rest wait for their turn. They hold the machine's lock by then, so none of them is taken for a FileCat without the locks.

## What it can't do

**It trusts the account, not the app.** Any process of an account can ask for these descriptors, sandboxed or not. It can
keep them, pass them on or hold a lock for good. That keeps this account's FileCats from changing files, and everyone's from
scanning a disk; a process that takes the machine's lock alone while no FileCat runs keeps everyone's from starting. No account
needs the service for that, since every account can read the machine's lock files. The service can't tell a Flatpak from another
program either: an ordinary process can show it a forged `/.flatpak-info`. So it asks for no name, path or account, refuses
root, and gives out nothing but read-only descriptors of these fixed files. An account reaches only the lock in its own
`/run/user/UID`.

**A helper process doesn't inherit the locks.** That is why the Flatpak writes archives in its own process, and ZIP only.

**An older FileCat that starts later** is not stopped, as with the native packages. The next start of any FileCat finds it.

## Tests

The service's own rules, without root:

```sh
python3 -B -m unittest discover -s eng/flatpak-bridge -p "test_*.py"
```

The others need root on a Linux machine for tests. The first two run the service with the rights that its unit gives it, use a
private folder in `/run` and leave nothing behind.

```sh
sudo python3 -B eng/validation/flatpak-account-bridge-service-test.py --uid 1000   # protocol, refusals, limits
sudo python3 -B eng/validation/flatpak-bridge-host-census-test.py 1000             # FileCats with and without the locks
sudo python3 -B eng/validation/flatpak-bridge-dotnet-client-test.py 1000           # FileCat's own client; build FlatpakClientProbe first
sudo python3 -B eng/validation/flatpak-bridge-app-startup-test.py 1000             # the desktop app without a display; build it for the Flatpak first
sudo python3 -B eng/validation/flatpak-sandbox-journey.py UID APP WORK HARNESS     # the desktop app in a sandbox like Flatpak's
```

The packages have a test of their own, which installs, updates, switches off and removes the service while FileCats hold its
locks. It takes two versions as `.deb` or RPM; the release pipeline runs it with the `.deb`.

```sh
sudo FILECAT_DISPOSABLE_MACHINE=1 python3 -B eng/validation/flatpak-bridge-package-lifecycle.py --account NAME OLDER NEWER
```

`FlatpakBridgeGuardTests` in `FileCat.Core.Tests` covers the client against a stand-in service, every refusal included.
What was tried during development, from 12 to 17 December 2026, is in
[the implementation evidence](../../docs/validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md#flatpak-admission-prototype)
and [ADR-12](../../docs/adr/ADR-12-platform-adapters-and-packaging.md).
