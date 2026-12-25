# FileCat as a Flatpak: plan for the next release (work package J)

**Planned for the next release after 1.2.0.** On 21 December 2026 the owner asked to plan the Flatpak for the next
release, and on 22 December accepted every recommendation below, recorded in
[ADR-12](../adr/ADR-12-platform-adapters-and-packaging.md#addendum-2026-12-22-filecats-flatpak-as-a-preview).
[What was built](#what-was-built) says how far it is; the sections after it are the plan as it was decided. 1.2.0 does
not publish the Flatpak or its host service (`docs/release/1.2.0/FILECAT_1_2_0_RELEASE_PLAN.md:19`), and its notes call
both development work (`docs/release/1.2.0/RELEASE_NOTES_1.2.0.md:198`). No 1.2.0 package enables any Flatpak code path
described here.

Short names: **plan J** is `docs/design/FILECAT_POST_1_1_IMPLEMENTATION_PLAN.md`, **ADR-12** its `docs/adr/` file,
**the notes** `RELEASE_NOTES_1.2.0.md`, **Linux stable** `docs/release/1.2.0/FILECAT_1_2_LINUX_STABLE.md`, **the bridge
README** `eng/flatpak-bridge/README.md`. Code paths are under `src/`.

## Purpose and scope

FileCat's desktop app as a Flatpak on the 1.2.0 Linux stable set (Linux stable:20-31): Ubuntu 24.04 and 26.04, Debian
13, Linux Mint 22.x, Fedora 45 Workstation and KDE Plasma, Arch Linux and NixOS 26.11. x86_64 first; Ubuntu 26.04 on
ARM64 is an option. filecat-tui keeps its native packages and its Snap.

Each of these systems already has a native route. A Flatpak adds Flatpak's install and update path and a sandbox. It
also needs a root-installed host service on every machine that runs it, keeps a second profile, and is one more Linux
route to qualify in each release.

## What was built

| Phase | State on 23 December 2026 |
|---|---|
| 1. Decide | Done |
| 2. Admission to release quality | Built and tested: the protocol's version and refusal reasons, limits for each account, FileCat's messages, and the service's packages, of which two were not tried on their own systems (below) |
| 3. FileCat in the sandbox | Built and tested, except on a real Flatpak runtime |
| 4. Package and repository | Built, and tested without Flatpak's own tools (below) |
| 5. The gate | On the release candidate |

**How it was tested.** No Flatpak runtime was at hand. So
[flatpak-sandbox-journey.py](../../eng/validation/flatpak-sandbox-journey.py) makes the sandbox itself, with bubblewrap:
the folders, the marker, the user and process namespaces, the filtered session bus and the seccomp filter that Flatpak
makes. The host service, the portals, the keyring and the accessibility bus are the system's own. All 13 of its steps
pass on Ubuntu 24.04 (23 December 2026). It cannot show what only a real Flatpak has: its repository and updates, the
GNOME runtime, and WebKit's sandbox for pages.

**How long the service looks for other FileCats.** On Ubuntu 24.04's desktop with 121 processes it took 45 ms at most, with
721 processes 0.2 s, and with every processor busy 0.14 s. It gives the machine's admission lock back first, so no other start
waits for that. Where it finds a FileCat without the locks it looks again for up to three seconds, because one that is just
starting has none yet. At most four starts of an account look at a time; the others wait for their turn. Twenty starts at the
same moment all succeeded.

**The service's packages.** The `.deb` and the RPM were installed, updated, switched off and removed under running FileCats
on Ubuntu 24.04, the RPM with stand-ins for Fedora's own scriptlet helpers. Fedora's build of the RPM runs in the release
pipeline only. The APT and DNF snapshots were built with stand-in packages and a throwaway key. The pacman package's recipe
ran by hand, without `makepkg`, and the NixOS module has not run at all: neither system is among the test machines.

**The Flatpak and its repository.** No machine had `flatpak`, `ostree` or `appstreamcli compose`, and installing them was not
part of the task. So [build.sh](../../eng/flatpak/build.sh) and
[stage-signed-repo.sh](../../eng/flatpak/stage-signed-repo.sh) ran with stand-ins for these three, which check the scripts'
options, files and order. The published program, its licenses and the SBOM are real, and the program's files match those of the
`.tar.gz`. `stage_site.py`, the uploader's gate and the server's rules have unit tests. The first run with the real tools is
still to come: on a machine that has them, or in the release pipeline.

What differs from the plan, or was open in it:

- **Recipe:** Flatpak's own build commands instead of a `flatpak-builder` manifest; ADR-12 says why. The pipeline's runner needs
  no runtime and no SDK for it. `flatpak build-export` checks the icons in a small sandbox (bubblewrap), which the runner has to
  allow: Ubuntu's own AppArmor rule for `flatpak` does.
- **Runtime:** GNOME 51, which still has webkit2gtk-4.1 (its build files, 23 December 2026).
- **Graphics card:** not shared with the Flatpak. FileCat draws without it.
- **The download page and README** describe published releases, so they get their text with the release.
  [The Flatpak's README](../../eng/flatpak/README.md#publish) has it ready.
- **Release build:** the property is `FileCatFlatpak`. `FileCat.App.csproj` refuses it from the environment, so no other
  package is built with it by accident.
- **The portal's answer:** a desktop takes nearly every request to open a file and says only afterwards that it could not.
  FileCat waits for that answer and shows it.
- **Opening files:** the desktop asks which program to use the first few times for each kind of file, also for a plain
  Open. Web addresses and folders open at once.
- **Saved passwords:** libsecret keeps them in a file of the Flatpak's own, under a key from the Secret portal, which cannot
  say whether it would ask to unlock the keyring. So a server panel restored at the start waits for its first use, as with a
  locked keyring in the native packages.
- **Page view:** WebKitGTK would show pages without a sandbox where Flatpak gives it none. FileCat runs WebKitGTK's own
  test first, and shows the source and the reason instead.
- **Computer** lists the volume with the home folder and whole volumes. The sandbox mounts single folders of the system's
  volume, and each would have shown as a volume of its own. On image-based systems the home folder is in `/var/home`, and
  `/mnt` is in `/var/mnt`. Drives in `/run/media`, where Fedora and Arch mount removable ones, are listed too; FileCat's other
  packages left them out until now.
- **Trash:** where the sandbox shows only a part of a volume, that volume's trash is out of reach. Delete then asks before
  it deletes for good.
- **Permissions** cannot be changed, and the dialog says why. A file's time can.
- **Shares:** FileCat opens those that the desktop's file manager has open, and says so for others.
- **Git marks** are missing, as on any system without `git`, because the runtime has none.
- **Screen readers** need two permissions that the plan did not have; ADR-12 says why.
- **Two starts at once:** each start has a `/tmp` of its own, so FileCat finds its running window through the folder that
  Flatpak shares between them.

## Where it stood on 21 December

All of it was development work. ADR-12 did not adopt Flatpak (ADR-12:20), and its Flatpak addendum is proposed, not
adopted (ADR-12:47). The architecture plan deferred Flatpak until file access and privileged workflows have a credible
portal and sandbox story (`docs/design/FILECAT_PRODUCT_ARCHITECTURE_AND_IMPLEMENTATION_PLAN.md:1137`).

| Piece | State | Where |
|---|---|---|
| Host broker | A Python service run as root behind a systemd socket, `/run/filecat/bridge-v1.sock`, mode 0666. It runs the host census, then gives an ordinary account's process read-only descriptors for the machine guard and that account's lock. Packaged only as the development `.deb` `filecat-flatpak-bridge` (python3, systemd 252). | bridge README:1-42; `eng/flatpak-bridge/filecat-account-bridge.service:9-14,29-31`; `.socket:5-6`; `package-host-deb.sh:6,66,72` |
| FileCat client | Holds the machine lock shared for the session and takes the account lock for startup and each change; refuses live-device scans. Compiled only with `FileCatFlatpakBridgeQualification=true`; on Linux, `/.flatpak-info` selects it and proves no identity. | `FileCat.Core/State/FlatpakBridgeGuard.cs:8-89`; `FileCat.Core/State/LaunchAdmission.cs:39-42,141-146`; `FileCat.App/FileCat.App.csproj:39-42`; `FileCat.App/Services/DesktopReleaseFeatures.cs:5-13`; `FileCat.App/DesktopAdmission.cs:31-33` |
| Writing archives | No writing backend on the Flatpak route. The older in-process ZIP route is still there, unqualified. | `FileCat.App/Services/AppServices.cs:572-577`; plan J:179 |
| App recipe | Unsigned local repository, x86_64 only, Freedesktop 25.08 runtime, ID `org.filecat.BridgeAppDev`; grants the broker socket, X11, Wayland and IPC only. | `eng/flatpak-bridge/package-app-dev.sh:6,23-36` |
| Release builds | The Linux, macOS and Windows producers refuse the property and build with it off. | `eng/package-linux.sh:76-80,136`; `eng/package-macos.sh:57-61,67`; `eng/publish.ps1:34-37,116,122` |
| Tests | The route's archive composition and page-view sandbox rule. | `tests/FileCat.App.Tests/ArchiveProductionCompositionTests.cs:15-18`; `LinuxPageEngineTests.cs:37` |

Results so far, all in disposable Ubuntu 24.04 WSL2 guests:

- 12 December: a signed local repository installed FileCat 1.1.0 and upgraded it to 1.1.1. FileCat then saw the
  root-owned guard files as UID 65534 and refused to start (`docs/IMPLEMENTATION_STATUS.md:138`).
- The broker's protocol, host census and package lifecycle, dev.3 to dev.10 (`docs/IMPLEMENTATION_STATUS.md:139-140`).
- An unsigned FileCat development Flatpak ran beside a loose native build in both launch orders on Xvfb, refused a
  missing socket grant and a native scan before profile writes, and kept its settings across reinstall
  (`docs/validation/POST_1_1_IMPLEMENTATION_EVIDENCE_2026-12-14.md:116-120`).
- A probe app's wrong-key summary and wrong-key commit were refused
  (`docs/validation/POST_1_1_FLATPAK_SIGNATURE_FIXTURE_2026-12-16.md:13-17`).

Not done: a signed FileCat Flatpak, a release host package, a supported installed native peer, a stock desktop, portal
journeys, and a worker that keeps its locks after the window dies (plan J:168-175;
`docs/validation/POST_1_1_BRANCH_REVIEW_2026-12-17.md:14`).

## Why a Flatpak cannot start on its own

- **Guard files.** Before any write FileCat opens two root-owned lock files in `/run/lock` (the notes:84;
  `FileCat.Core/State/MachineLaunchGuard.cs:44`). The sandbox's user namespace shows root as UID 65534, so the owner
  check fails (`docs/IMPLEMENTATION_STATUS.md:138`; ADR-12:86-88).
- **Account lock.** It lives in `/run/user/UID/filecat-mutation-v1`
  (`FileCat.Core/State/AccountMutationCoordinator.cs:31-46`), which the sandbox does not share.
- **Census.** Refusing an older FileCat that ignores the guard needs the host's `/proc` (bridge README:16-25). A
  Flatpak runs in its own PID namespace.
- **Worker lifetime.** A worker must hold both locks until it ends, also after the window dies. On the tested WSL2
  kernel, `/proc/locks` stopped listing inherited locks that still held (plan J:172).

The broker covers the first three from the host. It cannot tell a Flatpak from any other process of the same account:
such a process can take the descriptors, pass them on or hold them indefinitely (bridge README:68-77). It needs
`SO_PEERPIDFD`, so Linux 6.5 or later (bridge README:78).

## FileCat inside the sandbox

**Works:** shown in development, or expected with the grant named. **Limited:** needs a change or a narrower claim.
**Off:** not offered, and the window says why. FileCat's required libraries (X11, fontconfig, ICU, OpenSSL;
`eng/package-linux.sh:405`) are in every runtime; the recommended WebKitGTK and libsecret (`:406`) decide it (decision 5).

| Capability | In the Flatpak | Needs | Source |
|---|---|---|---|
| Start, launch guard | Works through the broker; refuses before profile writes without it | `--filesystem=/run/filecat/bridge-v1.sock`; the host package | `FlatpakBridgeGuard.cs:15,39-89` |
| Settings, workspaces, history | Works; a separate profile in `~/.var/app/APP-ID/`, not `~/.config/FileCat` | The state writers' mount checks requalified in the sandbox | `FileCat.Core/State/AppPaths.cs:214-215`; the notes:121; plan J:148 |
| Browsing, copy, move, rename | Limited to granted paths; `/usr`, `/etc`, `/app`, `/proc`, `/sys` and `/dev` are the sandbox's own | Decision 6 | ADR-12:56-62; Linux stable:40-51 |
| Trash and Undo | Wrong as built: the home trash follows `XDG_DATA_HOME`, which Flatpak points into the app's own folder | The host's home trash through the file grant; the Trash portal does not say where an item went, which Undo needs | `FileCat.Core/FileSystem/UnixTrash.cs:27-29,63-66` |
| Owner, Group, permissions inspector and editing | Off: root and other accounts show as UID 65534 | — | `docs/IMPLEMENTATION_STATUS.md:138`; `docs/CAPABILITIES.md:51-53` |
| Reading and extracting archives | Expected to work in process; not checked in a packaged Flatpak | The file grant | `docs/validation/POST_1_1_J_FLATPAK_ARCHIVE_REFUSAL_DEV_2026-12-16.md:13` |
| Writing archives | Off for the confined worker; in-process ZIP unqualified | Decision 8; for the worker, plan J item 4, a delegated cgroup and Landlock ABI 8 | `AppServices.cs:572-577`; `FileCat.Core/Archives/Linux/LinuxArchiveCgroup.cs:41-53`; `LinuxArchiveIsolation.cs:15,155-163` |
| Move into a systemd user scope | Skipped inside a Flatpak | — | `FileCat.Core/Archives/Linux/LinuxUserScope.cs:15,31,55` |
| Page view (WebKitGTK) | Limited: needs GTK 3, webkit2gtk-4.1 and X11, as the view is a reparented GtkPlug. WebKit uses Flatpak's sandbox, but FileCat's AppArmor check still runs | Decision 5; `--socket=x11` | `FileCat.App/Controls/LinuxPageEngine.cs:98-102,115-133,141,226,929-937` |
| Picture worker (Landlock, seccomp) | Expected; to check under Flatpak's own seccomp filter | — | `FileCat.App/Services/LinuxPictureSandbox.cs:6-11` |
| Saved passwords | Limited, to check: libsecret's default collection, which in a sandbox is expected to be the Secret portal's per-app store, or Secret Service with a grant. Native and Flatpak passwords are separate | Secret portal, or `--talk-name=org.freedesktop.secrets` | `FileCat.Core/State/UnixSecrets.cs:369-371,455` |
| File dialogs | Works: Avalonia uses the FileChooser portal first; check the paths it returns | — | `LinuxPageEngine.cs:1079`; the notes:178 |
| Open, Reveal, Open with… | Limited: the runtime's `xdg-open` is expected to go to the OpenURI portal; GIO lists only the sandbox's programs | OpenURI portal and its app chooser | `FileCat.Core/Platform/IShellServices.cs:89-105`; `LinuxFileApplications.cs:11-35` |
| Terminal here, Ctrl+G commands, tools, external editors, SSH terminal | Off: host programs are outside the sandbox | Otherwise `flatpak-spawn --host` (decision 7) | `IShellServices.cs:137-198`; `FileCat.Core/Tools/ToolLauncher.cs:65`; `FileCat.App/Services/SystemSshClient.cs:13`; `docs/CAPABILITIES.md:60,80,88` |
| Git badges | Limited: `git` is looked up only in OS folders, which hold the runtime | Bundle `git` under `/app` and look there, or off | `FileCat.App/Services/GitStatusReader.cs:755`; `FileCat.Core/Platform/SystemPrograms.cs:12` |
| SFTP, FTP, FTPS | Expected to work | `--share=network`; `~/.ssh` through the file grant; `--socket=ssh-auth` for the agent | `FileCat.Remote/Sftp/HostKeys.cs:63`; `docs/CAPABILITIES.md:37,88` |
| SMB shares | Limited: through the host's gvfs | `--talk-name=org.gtk.vfs.*` and `--filesystem=xdg-run/gvfs`, or off | `FileCat.Core/Network/SmbTools.cs:20-24,308-309` |
| Theme, icons, user folders | To check: read from XDG folders and `gsettings`, which differ in the sandbox | Settings portal, or the host's files | `FileCat.Core/Platform/FreedesktopIcons.cs:53,74,94,286-287`; `FileCat.Application/Themes/SystemAppearanceReader.cs:62` |
| Update check | To change: it offers the release page, but Flatpak installs the update | — | `docs/UPDATE_CHANNEL.md:9` |
| Recovery from drives and disks | Off: refused on this route; raw devices and the `pkexec` census are outside the sandbox | — | `LaunchAdmission.cs:39-42`; `FileCat.App/RecoveryProcessCensus.cs:100` |
| Recovery from disk images | Expected: file reads | The file grant | `docs/CAPABILITIES.md:38,54` |
| MTP, administrator retry, polkit inspection | Off, as in every Linux package | — | the notes:202 |
| Screen readers | To check: Orca through the accessibility bus | — | Linux stable:60-64 |

## Decisions for the owner

1. **Admission model.** (a) The account-only host broker, J's design: native and Flatpak sessions run together; every
   machine needs a root-installed host package. (b) Run alone, as the filecat-tui Snap does
   (`eng/linux/package-tui-snap.sh:43,66`; `LaunchAdmission.cs:149-150`): only the guard files are needed, but FileCat
   would accept UID 65534 as their owner, which also matches files another account made, and could not run the census.
   (c) No Flatpak until FileCat can start without root-created guard files. **Recommended: (a);** (b) drops two checks.
2. **Channel.** (a) A signed Flatpak repository on www.filecat.eu, with a `.flatpakrepo` and a `.flatpakref`. (b) Also
   a single-file `.flatpak` bundle on the release page that names the repository for updates. (c) Flathub.
   **Recommended: (a), as a preview.** Flathub is not a route now: it prohibits AI-assisted manifests (checked 13
   December 2026), submissions go through GitHub, where the project's account was unreachable on 20 December, FileCat
   is hosted on filecat.eu only, and the app needs a host package. The runtime comes from Flathub's repository anyway.
3. **Host service.** (a) Its own package in FileCat's signed repositories: a `.deb` (APT), an RPM (DNF), a pacman
   package, and an option of the NixOS flake's module. (b) Part of the guard set-up that native packages already do.
   (c) A root script on the release page, like `install-launch-guard.sh`. Also: keep the reviewed Python service, or
   rewrite it. **Recommended: (a), with the Python service.**
4. **App ID**, permanent once published. (a) The AppStream ID the native packages publish (line 3 of the metainfo file
   in `eng/linux/`), an `io.github` ID tied to the project's GitHub account. (b) `eu.filecat.FileCat`, tied to the
   project's domain. Not the development ID, which names filecat.org. **Recommended: (b);** with both packages
   installed, software centers then show two entries.
5. **Runtime.** (a) GNOME: GTK 3, WebKitGTK and libsecret are part of it. (b) Freedesktop, as the development recipe:
   no WebKitGTK, so no page view unless FileCat bundles WebKit. (c) KDE: Qt, which FileCat does not use, and no
   WebKitGTK. **Recommended: (a)**, if its current branch still carries webkit2gtk-4.1, the GTK 3 WebKit that FileCat
   loads (`LinuxPageEngine.cs:931-937`); otherwise (b) with the page view off.
6. **File access.** (a) `--filesystem=host`: every file outside the reserved system folders. (b) `--filesystem=home`
   plus `/media`, `/run/media` and `/mnt`. (c) Portals only, which does not fit panels that browse. **Recommended: (a);**
   the sandbox then no longer protects the user's files, but still keeps FileCat off the system bus and host programs.
7. **Host programs.** (a) Terminal here, Ctrl+G commands, tools and external editors are off; Open and Open with… use
   the OpenURI portal. (b) `flatpak-spawn --host`, which needs `--talk-name=org.freedesktop.Flatpak` and lets FileCat
   run any host program; ADR-12's proposal excludes it (ADR-12:59-60). **Recommended: (a).**
8. **Writing archives.** (a) None. (b) ZIP only, through the in-process route after its own Flatpak check, as on Btrfs
   and Linux ARM64 today (the notes:199-200). (c) The confined worker, after plan J item 4. **Recommended: (b).**
9. **Signing key.** (a) FileCat's archive key, which signs the APT, pacman and DNF repositories (fingerprint in
   `docs/DOWNLOAD.md:152`). (b) A Flatpak-only key. Either way the repository is signed on Linux where the key can sign,
   as the DNF snapshot is (`eng/fedora/README.md:11`). **Recommended: (a):** one fingerprint for users to check.
10. **Architecture and tier.** **Recommended:** x86_64 as a preview in the first release that offers it; ARM64 later,
    with Linux ARM64's limits (the notes:199); stable after a release without findings.

## Work items, in order

**Phase 1: decide.**

1. The decisions above, recorded in an ADR-12 addendum, as plan J asks before publication (plan J:164).

**Phase 2: admission to release quality.**

2. **Release route.** A release build property replaces `FileCatFlatpakBridgeQualification`. Only the Flatpak recipe
   sets it; the other producers keep refusing it. `/.flatpak-info` stays a route switch, not an identity.
3. **Protocol.** A version and a refusal reason in the handshake; the bounded waits stay (`FlatpakBridgeGuard.cs:46-69`).
   A refusal names the host package's step: `StartupRefusalAlert` knows no Flatpak yet
   (`FileCat.App/StartupRefusalAlert.cs:15`).
4. **Host service.** Packages per decision 3: the guard's tmpfiles rule, the socket and service units, resource limits,
   and upgrade and removal that keep held inodes (bridge README:36-42,63-66; ADR-12:56-61). A kernel before 6.5 is
   refused with a reason.
5. **Census and latency** on each system with its supported native package, in both launch orders (bridge
   README:79-80; plan J:167).
6. **Worker lifetime** (plan J:172), only if decision 8 chooses the worker.

**Phase 3: FileCat in the sandbox.**

7. Trash and Undo use the host's home trash, never the app's own folder.
8. Owner, Group and permissions are off on the Flatpak route, with a reason.
9. Page view: on the Flatpak route, skip the AppArmor user-namespace check; WebKit's own sandbox stays on.
10. Host programs per decision 7; Open, Reveal and Open with… through the OpenURI portal.
11. Git badges, SMB, theme, icons and user folders: each works through its grant or is off with a reason.
12. The update check tells a Flatpak user to update through Flatpak or the software center.
13. A short note where a panel shows the sandbox's own `/usr`, `/etc`, `/app`, `/proc`, `/sys` or `/dev`.
14. Writing archives per decision 8.

**Phase 4: package and repository.**

15. **Recipe.** A `flatpak-builder` manifest in `eng/flatpak/`, built from the candidate's source by a release-pipeline
    job on each architecture's native runner (`.github/workflows/ci.yml`, GitLab files regenerated by
    `eng/ci/gitlab/generate.py`, as for item F, plan J:115). Permissions: `--socket=x11` (Avalonia has no Wayland
    backend, Linux stable:15-16), `--share=ipc`, `--share=network`, `--filesystem=/run/filecat/bridge-v1.sock`, the
    file grant of decision 6, `--socket=ssh-auth`; no `org.freedesktop.Flatpak`. The desktop file, metainfo and icons
    carry the app ID. Its own SBOM; the commit and its files in the Linux manifest.
16. **Signed repository.** Commits and summary signed with the key of decision 9. No pruning, so that
    `flatpak update --commit` can go back; old objects stay, as DNF's pool does (`eng/fedora/README.md:30`).
17. **Website.** `eng/flatpak/stage_site.py` builds `site/flatpak/` as `eng/fedora/stage_site.py` builds
    `site/fedora/`: the repository, `filecat.flatpakrepo` with the public key, the app's `.flatpakref` naming the
    runtime's repository, a landing page; it refuses a repository whose summary does not name the staged commit.
    `eng/website/upload_site.py` gets an `--allow-flatpak-files` gate: objects and deltas are never replaced, and the
    summary files go last, like DNF's mirror list (`upload_site.py:143-153,180-191,419-428`). The site's `.htaccess`
    (`eng/website/build_site.py`) gets the Flatpak MIME types and short caching for the summary files.
18. **Pages.** The download page, README, Help and release notes: the host package's root step, the separate profile,
    what is off, and removal (`flatpak uninstall` keeps `~/.var/app/APP-ID` unless `--delete-data`).

**Phase 5:** pass the gate below, then publish with the owner's OK.

## The gate before it is offered (L-FLATPAK)

On each system of the Linux stable set, x86_64, with Flatpak installed the system's own way and the default kernel
recorded (6.5 or later), using the candidate's signed Flatpak and release host package:

- **Identity and signatures.** The installed commit and files match the candidate's manifest and SBOM. A wrong-key
  commit, and a wrong-key or unsigned summary, are refused (plan J:173,177; the fixture's remaining gate,
  `POST_1_1_FLATPAK_SIGNATURE_FIXTURE_2026-12-16.md:21-23`).
- **Repository.** A first install from www.filecat.eu, an update to a newer test commit, going back with `--commit`,
  and an interrupted upload that leaves clients on the previous commit.
- **Host service.** Clean install, first start from the desktop's menu, upgrade of both from a previous test version,
  removal in both orders. A missing, outdated or removed service refuses before profile writes, in a window, with a step.
- **Coexistence** (plan J:175): the system's native package and the Flatpak in both launch orders; same-account
  changes raced native against Flatpak and Flatpak against Flatpak; an exclusive native scan in both orders; broker
  stop and restart; the app killed during a disposable write, with the others kept out until it ends.
- **Core workflows,** adapted from the native pass (Linux stable:60-64): copy with conflict review, move, rename, Trash
  and Undo (the item appears in the desktop's trash), Find, the Markdown page view, Extract, Pack ZIP if decision 8
  allows it, a file dialog, Open with…. Each Off row shows its reason.
- **Keyring:** store, use after restart, forget, refusal. **Orca** on the main window and a review; the page view's
  F12 check (Linux stable:75).
- **Profile:** settings kept across update and reinstall; the native profile untouched.

Results are recorded with the candidate, as for the native routes (Linux stable:77). A system that fails is not
claimed for the Flatpak; nothing else changes. When the gate passes, the notes drop the Flatpak from the known
limitations (the notes:198).

## Risks

- **Root before a sandboxed app.** The Flatpak starts only after a root package is installed; a software-center
  install alone fails.
- **Same-account trust.** Any process of the account can take the guard descriptors, pass them on or hold them, and so
  block that account's FileCat changes and scans (bridge README:68-77).
- **Runtime churn.** Each runtime branch is supported for a limited time. FileCat must move with it, and webkit2gtk-4.1
  may leave the GNOME runtime.
- **Two profiles and two keyrings** where both packages are used.
- **Publishing.** Each release uploads hundreds of object files over FTP to the shared host (`upload_site.py:12`). An
  interrupted upload must leave the previous summary in place.
- **Key.** The `.flatpakrepo` file carries the public key. FileCat's archive key expires on 2 December 2028 (its
  GnuPG listing on 21 December 2026); extending or replacing it means clients import it again, so test what an
  installed client does well before then.
- **Build.** `flatpak-builder` needs unprivileged user namespaces on the runner; not tried in FileCat's pipeline.

## Not known

- Whether the GNOME runtime's current branch carries webkit2gtk-4.1; the only build used Freedesktop 25.08.
- Whether Landlock, seccomp and the delegated user cgroup work inside the sandbox. On 16 December the worker's
  availability depended on the sandbox's cgroup environment (`POST_1_1_J_FLATPAK_ARCHIVE_REFUSAL_DEV_2026-12-16.md:5`).
- How FileCat's mount and filesystem checks behave when every host path is a bind mount.
- Which paths the FileChooser portal returns when FileCat already has host access.
- Whether the runtime has `git`, `ssh` and the `gio` and gvfs parts FileCat looks for.
- Debian 13's and NixOS 26.11's default kernels against the 6.5 floor (the notes:202 give Ubuntu 24.04's 6.8 only).
- Flathub's current rules: not checked here (no network); the AI rule was checked on 13 December.

## What stays out

- Flathub, unless the owner or a volunteer writes and maintains that manifest.
- filecat-tui as a Flatpak; the Snap stays its confined route.
- Recovery from drives and disks, MTP, administrator retry, polkit inspection, permission editing, elevated sessions.
- `flatpak-spawn --host` and any `org.freedesktop.Flatpak` grant, unless decision 7 says otherwise.
- Native Wayland.
- Direct ecryptfs state (O), as for the native packages.
