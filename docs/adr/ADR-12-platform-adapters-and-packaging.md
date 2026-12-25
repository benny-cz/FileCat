# ADR-12: Platform adapters and packaging

**Status:** Decided (2026-09-28) for Windows x64, Linux x64, and macOS on Apple silicon; Windows ARM64 added by D-48
(2026-09-29, addendum below). TV-10 and TV-13 checks on real machines remain release gates.

## Decision

- **Explicit adapters.** Core is portable and holds no Windows assumptions; `FileCat.Platform.Windows` supplies native
  copies, the Recycle Bin, Shell integration, the Registry, MTP, SMB sign-in, Credential Manager, and the elevation
  broker. The portable platform serves Linux and macOS with their own trash (freedesktop.org, macOS volumes), POSIX
  permissions and ownership, extended-attribute origin marks, the keychain or Secret Service, and their terminals.
  The capability matrix lists what each platform lacks, and the app explains it where users meet it.
- **One application build**, targeting plain .NET, guards every native entry point, so the same assemblies run
  everywhere and platform code cannot leak into Core.
- **Packages per platform, each started in CI:**
  - Windows: a per-machine installer (Inno Setup) plus portable and framework-dependent ZIPs (ADR-15);
  - Linux: a `.tar.gz` with a menu-entry script, a `.deb` with declared dependencies, and an AppImage;
  - macOS: a zipped `.app`, ad-hoc signed (Developer ID signing and notarization are not approved).
- MSIX was not adopted: it would need separate validation of the Registry, elevation, and system tools. Neither was
  Flatpak, until [the addendum of 22 December 2026](#addendum-2026-12-22-filecats-flatpak-as-a-preview).

## Consequences

- Promotion is per OS and architecture; a successful compile promises nothing.
- Portable builds never elevate (ADR-14). Linux and macOS read drives through the system's own authorization (D-47), not a helper.

## Addendum (2026-09-29): Windows ARM64 (D-48)

- Release builds publish `win-arm64` beside `win-x64`: installer, portable and framework-dependent ZIPs, with FileCat,
  the administrator helper, and the Shell helper all native ARM64 (every native library in the build checked ARM64).
- The installer script takes the architecture; the ARM64 installer installs only on ARM64 Windows, while the x64 one
  also installs there and runs emulated, which FileCat's About says.
- Every push builds and tests FileCat on a Windows ARM64 runner, starts the ARM64 package, and has it draw its window
  (a screenshot artifact); physical ARM64 devices (TV-13) stay a release gate.
- Shell extensions that exist only as x64 DLLs cannot load into an ARM64 FileCat, as in Explorer on ARM64.

## Addendum (2026-11-22): Linux permissions mechanism

- The qualification `.deb` (built with `FILECAT_LINUX_PERMISSIONS_QUALIFICATION=1`) adds a root-owned native mechanism,
  `/opt/filecat/FileCat.Permissions.Linux`, started by D-Bus system activation through a systemd unit, with its bus
  policy and two polkit actions (inspect and apply, `auth_admin` for active sessions) as dpkg-owned files. The
  maintainer scripts enable activation only after configuration, and stop the mechanism on upgrade and removal.
- The mechanism accepts requests only from the installed FileCat client, checks the caller's process, mount namespace
  and the exact ext4 subject, builds the polkit message itself, and serves one request per authorization.
- The tarball and AppImage carry no mechanism and refuse the authorization entry; installing the `.deb` is the
  prerequisite. The permissions plan records the GNOME journeys on Ubuntu 24.04 and 26.04 and the recorded residuals.

## Proposed addendum (2026-12-14): Flatpak admission bridge, not adopted

**Kept as the record of the development work. [The addendum of 22 December 2026](#addendum-2026-12-22-filecats-flatpak-as-a-preview)
is what applies now.**

The 1.1.1 Flatpak development install refused startup when its user namespace showed the host's root-owned launch
endpoints as UID 65534. A Flatpak package remains unpublished. This proposal supplies a concrete host-side route for
[work package J](../design/FILECAT_POST_1_1_IMPLEMENTATION_PLAN.md#j-flatpak-launch-admission-and-qualification); it
does not authorize a Flatpak capability or change the decided native packages. After the ordinary-process spoof check,
the owner selected an **account-only broker for development** on 14 December. This choice does not approve the host
package, the Flatpak package or publication.

- **Provisioning.** A separate trusted, root-owned host package would install a versioned admission service and the
  existing root-owned guard endpoints on a clean machine. The Flatpak would declare only access to that service's
  pathname Unix socket under `/run/filecat/`, subject to a stock-host check of the exact `--filesystem` grant.
  Missing, outdated or removed provisioning must refuse launch before profile writes. No broad system-bus grant or
  `flatpak-spawn --host` route is proposed. The host package and Flatpak must be versioned and upgraded together;
  removal must not unlink a guard endpoint while any native or Flatpak session still holds its inode. [Flatpak
  permissions](https://docs.flatpak.org/en/latest/sandbox-permissions.html#reserved-paths)
- **Account identity and limits.** The service would open and verify fixed host guard files without following links,
  derive the account UID and peer PID from `SO_PEERCRED`, obtain a kernel peer process descriptor, and check
  per-message kernel credentials through the grant. It would require a private, matching `/run/user/$UID` and refuse
  root, missing endpoints and a dead peer. It would not authenticate a Flatpak app or instance. Host
  `/proc/<pid>/root/.flatpak-info` and environment variables are diagnostic only: an ordinary bubblewrap process
  forged the former and passed the earlier prototype. **Any process of that UID**, including an unconfined one,
  may request the fixed read-only descriptors, pass them onward or hold a lock indefinitely. This can deny that
  account's FileCat mutations or machine scans; the broker cannot claim per-app authorization or prevent a
  cooperative same-UID process from redistributing its descriptors. It must not accept client-chosen paths, grant
  writes or elevated file operations, or expose a general command channel. Record resource limits and failure
  behavior before packaging. [Unix socket credentials and descriptor passing](https://man7.org/linux/man-pages/man7/unix.7.html)
- **Guard lifetime.** The service would hold the short admission claim while the account peer takes a shared lock
  on the transferred active endpoint, then release admission after an acknowledgement. It would then transfer a
  **freshly opened** descriptor for that UID's native account owner, and require the client to acquire its startup
  claim before any profile write. Waiting for an account claim must not keep machine admission locked. Taking the lock in the client
  should let the native paired census recognize that process as a holder of the exact device and inode. A separate
  account descriptor would have to provide the same native account claim for startup writes and each mutation; a
  worker must retain exclusion until it retires even if the UI or service dies. The service must not proxy raw-device
  scans or become the sole holder of a lock whose native census expects the FileCat process or an ancestor. If a
  stock Flatpak process does not appear as a compatible holder, require a paired native upgrade or keep refusing it.
  The existing strict device census and the reader's own exclusive device hold stay in force.

A private Ubuntu 24.04 WSL2 x64 probe passed a root-to-ordinary descriptor transfer, host `SO_PEERCRED` observation,
`/proc/locks` holder attribution, shared-versus-exclusive exclusion, survival after the root process closed its
descriptor, and release after the ordinary process exited. A second receiver in remapped user and PID namespaces saw
the root-owned endpoint as UID 65534, while the host still saw its UID 1000 and named its host PID as lock holder.
A locally installed tiny Flatpak in a second disposable Ubuntu 24.04 WSL2 guest then passed the exact socket grant
and machine-lock primitives. Without the grant it could not connect. An ordinary bubblewrap process forged the same
`/.flatpak-info` view and the earlier prototype admitted it; that result drove the owner-selected account scope. A
separate private two-descriptor broker fixture then passed the machine admission, account claim, mutation claim and
kernel peer checks, including a remapped user and PID namespace. A separately launched development service with
systemd unit recipes passed the same order, root and FIFO refusal, and native-style lock contenders in a private
Ubuntu WSL2 fixture. Its host lock-holder check uses the granted descriptor's inode, since the account-owned name
can change between checks. The exact scripts, results and host identity are in the
[probe receipt](../validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md#flatpak-admission-prototype). A
separate development-only `.deb` then passed installed systemd socket activation, broker stop, versioned upgrade
and removal on a disposable Ubuntu 24.04.5 WSL2 x64 guest while an ordinary client held both lock descriptors.
That installed test caught and corrected a unit rule that hid `/run/user`. A third disposable Ubuntu WSL2 x64 guest
then ran a tiny unsigned Flatpak protocol client against the installed development broker. It passed the exact socket
grant and no-grant refusal, the two guard descriptors, native-style and second-Flatpak account contention, scan
exclusion in both orders, and lock survival after broker stop. The actual native paired census recognized a live
synthetic FileCat-named Flatpak holder and refused an unguarded FileCat-shaped control. A forked sandbox child retained
both locks after parent exit until retirement. On that WSL2 kernel `/proc/locks` omitted the inherited FLOCK records
while the worker still blocked native contenders; a missing record must not be interpreted as released exclusion.
The [development receipt](../validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md#installed-development-broker-with-a-real-flatpak-protocol-client)
binds these results to the tested artifacts. It does not involve the FileCat app, a supported native installed peer,
a stock desktop, a real FileCat worker or a candidate package. Before adoption, demonstrate the approved account-only
peer scope on a stock desktop, both native/Flatpak launch orders, account and machine lock lifetimes, service crash and
candidate upgrade, actual worker retirement after UI death, bad signatures, portals, and confined archive work as the
plan requires. Keep publication and capability enablement closed until those results and the owner decision exist.

A later development broker revision added the host-side paired census while machine admission remains held. A private
Ubuntu fixture refused unguarded named and renamed same-account apphosts, accepted a cooperating holder and rejected
an unrelated holder as proof of cooperation. An installed dev.9 host package on disposable Ubuntu WSL2 x64 refused a
named legacy control and a renamed apphost under the ordinary account's home, then admitted a clean client again.
The service checks other accounts by process name and arguments; it reads the requesting account's executable images
under that account's filesystem credentials with an ambient `CAP_SETUID` in its bounded capability set. It grants no
FileCat file operation. The five-second census budget refuses a slow inventory. This remains a development result:
supported native packages, the FileCat Flatpak process tree on stock desktops and admission timing still determine adoption.

A later FileCat development build contains an account-only bridge client behind the disabled-by-default
`FileCatFlatpakBridgeQualification` property. It receives the fixed socket's read-only machine and account descriptors,
holds the shared machine permit for the session, and reacquires the account claim through the ordinary mutation
coordinator. It refuses live-device scans. A private Ubuntu 24.04.4 WSL2 x64 fixture passed the managed handshake,
two-client exclusion, native-style account wait and an active lease surviving admission-owner disposal until retirement. The headless FileCat desktop reached the broker and
refused a missing socket before an isolated profile write. The temporary `/.flatpak-info` marker selected the
development route and was not treated as app authentication. At that private-fixture checkpoint, no real FileCat
Flatpak package, stock desktop, supported installed native peer or inherited worker lock had been tested.

A disposable Ubuntu Base 24.04.5 WSL2 x64 guest subsequently ran the same self-contained .NET guard client against
the installed dev.10 host package's systemd socket. A managed operation kept both locks and their inode identities
while that package was removed and reinstalled; a second client waited until work retirement. The installed host
census again refused synthetic named and renamed unguarded peers. This closes a development interaction check only.
The guest's account runtime directory was supplied by the fixture; the real Flatpak package, supported native peer,
stock desktop and child-worker lifetime remain open. [Dev.10 receipt](../validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md#development-filecat-net-bridge-client)

An actual unsigned FileCat development Flatpak was later installed locally with the dev.10 host package in a second
disposable Ubuntu Base WSL2 x64 guest. A private Xvfb session proved idle coexistence with a loose native development
build in both launch orders; a live Flatpak kept its guard while the host package was removed and reinstalled. A fresh
account refused a missing socket grant and an exclusive native-style scan before FileCat profile writes. Local app
uninstall and reinstall retained the settings bytes. These observations advance the application prototype, while
the supported installed native peer, actual portal and file operations, child-worker lifetime, stock desktop, signed
candidate and publication gates stay open. The addendum remains proposed. [Actual-app receipt](../validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md#actual-filecat-development-flatpak)

## Addendum (2026-12-22): FileCat's Flatpak, as a preview

On 22 December 2026 the owner accepted the recommendations of [the Flatpak plan](../design/FILECAT_FLATPAK_PLAN.md): the
next release offers the desktop app as a Flatpak too, once it passes
[its gate](../design/FILECAT_FLATPAK_PLAN.md#the-gate-before-it-is-offered-l-flatpak).

- **Launch locks:** the account-only host service proposed on 14 December. It is a package of its own,
  `filecat-flatpak-bridge`, in FileCat's APT, DNF and pacman repositories and as an option of its NixOS module, and it
  stays the reviewed Python program. Without it the Flatpak does not start.
  [Its README](../../eng/flatpak-bridge/README.md) says how it works and what it cannot do: it trusts the account, not the app.
- **Versions:** each request names the protocol it speaks, and each refusal the ones the service speaks. So the two can be
  updated separately, and FileCat can say which of them is too old. This replaces "upgraded together" above.
- **Channel:** a signed Flatpak repository on www.filecat.eu, under FileCat's archive key.
- **App ID:** `eu.filecat.FileCat`, permanent once published.
- **Runtime:** GNOME's while it has webkit2gtk-4.1, which the page view needs. Otherwise Freedesktop's, without the page view.
- **Files:** everything outside the folders Flatpak reserves (`--filesystem=host`). So the sandbox does not protect the
  user's files from FileCat. It keeps FileCat off the system bus and away from the system's programs.
- **Programs:** none outside the sandbox, so neither `org.freedesktop.Flatpak` nor `flatpak-spawn --host`. Open, Reveal
  and Open with… go through the desktop's portals. Terminals, the command line, tools and external editors are off and say so.
- **Archives:** ZIP only, written by FileCat's own process, because a helper process does not inherit the locks.
- **Systems:** x86_64 first, as a preview. ARM64 later.

Building it settled three more points:

- **Saved passwords** are the Flatpak's own. libsecret keeps them in a file of the app, under a key from the desktop's
  Secret portal. The portal cannot say whether handing out that key would bring up the unlock prompt. FileCat therefore
  reads no saved password before the user starts working, and a server panel restored at the start waits for its first use.
- **Web pages** are shown only where Flatpak gives WebKitGTK a sandbox for them. WebKitGTK itself would go on without one.
- **The build** uses Flatpak's own commands (`flatpak build-finish`, `build-export`, `build-bundle`) and not `flatpak-builder`.
  FileCat is compiled outside either way, and `flatpak-builder` would need the GNOME SDK, gigabytes of it, only to copy files.
  The release pipeline builds one unsigned file, which `SHA256SUMS` and the Linux manifest cover like every other package.
- **The repository** gets that file's content as a commit of its own, signed, on top of the previous release's. The commit names
  the pipeline's one. So clients see a history of releases, and can go back.
- **Screen readers** need two more permissions, `--talk-name=org.a11y.Bus` and `--filesystem=xdg-run/at-spi:create`.
  Avalonia asks for the accessibility bus directly and does not know the filtered connection that Flatpak offers
  (`AT_SPI_BUS_ADDRESS`). Drop both once it does.
