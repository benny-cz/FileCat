# FileCat 1.2.0 — Linux as a stable platform

**Owner's decision, 18 December 2026.** After being told that Linux was still labelled a preview only by the 1.0.0
support-tier decision (DEC-02, kept by 1.1.0 and 1.1.1) and that signing is not part of it, the owner asked to "add the
workaround and do other needed steps to prepare linux stable 1.2.0 for all distros that we support". FileCat 1.2.0
therefore claims Linux as **stable** on every Linux system it supports today, once the candidate passes the evidence
below on that system. A system whose evidence fails is reported to the owner and stays a preview, or its claim is
narrowed; nothing else about the release changes. Tags, signing, publication and channel updates keep their own OKs
([release plan](FILECAT_1_2_0_RELEASE_PLAN.md)).

**Owner's scope decision, later on 18 December 2026.** Asked which systems that were not claimed should be added, the
owner chose Fedora 45 Workstation (GNOME) and the Fedora 45 KDE Plasma edition, installed from RPMs **and** FileCat's
signed DNF repository (staged and gated now; publishing it is a new channel that needs the owner's OK at release),
Ubuntu 26.04 on ARM64 (a VM on the Mac), KDE Plasma (on XWayland) and the filecat-tui Snap (qualified like the other
routes; moving it to the stable channel is the owner's step). Native Wayland stays out: Avalonia 12.1 has no Wayland
backend.

## Systems and routes

| System | Desktop | Routes qualified |
|---|---|---|
| Ubuntu 24.04 LTS, x64 | GNOME (Wayland; FileCat through XWayland) | `.deb` (apt; APT suite `noble`), AppImage, tarball; filecat-tui `.deb` and tarball |
| Ubuntu 26.04 LTS, x64 | GNOME | as 24.04, APT suite `resolute` |
| Debian 13, amd64 | GNOME | `.deb` from the release page, AppImage, tarball; filecat-tui `.deb` |
| Linux Mint 22.x, amd64 | Cinnamon | `.deb` (APT suite `noble`); filecat-tui `.deb` |
| Arch Linux, x86_64 | GNOME | `filecat-bin` from the signed pacman repository |
| NixOS 26.11, x86_64 | GNOME | the FileCat.eu flake (`programs.filecat`); the AppImage with FUSE and nix-ld |
| Fedora 45 Workstation, x86_64 | GNOME (Wayland; FileCat through XWayland) | RPMs `filecat`, `filecat-tui`, `filecat-launch-guard` from the release page or FileCat's signed DNF repository |
| Fedora 45 KDE Plasma, x86_64 | KDE Plasma 6 (Wayland; FileCat through XWayland) | as Fedora 45 Workstation |
| Ubuntu 26.04 LTS, ARM64 | GNOME | arm64 `.deb`, AppImage and tarball; filecat-tui arm64 `.deb` and tarball |
| Ubuntu 26.04 LTS, amd64 | any terminal | the filecat-tui Snap (core24, strict, signed; downloaded from FileCat.eu), a preview in 1.2.0 as in 1.1.1 until the owner moves it to the stable channel |

Not claimed: other distributions and desktops, native Wayland, Fedora on ARM64 and ARM64 systems other than Ubuntu
26.04. The ARM64 AppImage's runtime is FileCat's own build of the runtime's published sources, as upstream's build log of
its aarch64 runtime is not public (owner, 18 December 2026); the build's log and package list ship in the runtime's
corresponding-source bundle beside the AppImage.

## Capability limits by route (owner's decision of 18 December 2026)

Guarded replacement of an existing file and writing archives other than ZIP are qualified for Linux x64 on ext4 (with
FileCat's own bundle allowed on ext4 or Btrfs). On Fedora's default Btrfs, and on Linux ARM64 whatever the filesystem,
a copy conflict offers Skip, Keep both and Rename existing but not Replace; FileCat's Pack offers ZIP only, saying why
the other formats are left out, and filecat-tui cannot pack there, as it writes archives only through the qualified
worker. F4 edit copies there use FileCat's earlier edit store (native edit storage is qualified for Linux x64 on ext4).
File → Inspect → Permissions and ownership and its mode and access-list changes read ext4 on Linux x64 only, so they
show nothing for items on Btrfs or on Linux ARM64, where the Owner and Group columns are not offered either; on Linux
ARM64 filecat-tui does not offer to remove an interrupted copy's unfinished file (the recovery report names it; on x64
it does, on ext4 and Btrfs). The native linux-arm64 test runs confirm each of these refusals. Qualifying Btrfs and
ARM64 would mean the full route requalification on the candidate (the xUnit, native, package and fuzzing receipts of
the archive route bundles). The owner decided on 18 December 2026 that Fedora 45 and Ubuntu
26.04 ARM64 are stable in 1.2.0 with these limits listed in the release notes.

## Evidence on the candidate's packages

The packages are the same self-contained build on every system, so the evidence follows what differs between them.

- **Ubuntu 24.04 and 26.04** (the PSD-LNX row since 1.0.0): package identity; install, upgrade from 1.1.1 and removal of
  every package; the applicable core workflows in the real window; Orca; the desktop keyring (store, use after restart,
  forget, refusal); safety invariants (private state, archive-worker confinement prerequisites).
- **Debian 13, Mint 22.x, Arch, NixOS**: package identity; the system's own route (install, first start from the
  desktop's menu, launch guard, removal or upgrade); a core-workflow pass (copy with conflict review, move, rename,
  Trash and Undo, Find, the Markdown page view, Pack and Extract through the confined archive worker, a file dialog
  through the desktop's portal, Open terminal); Orca on the main window and a review; the desktop keyring; the safety
  invariants; filecat-tui where the system has a route for it.
- **Fedora 45 Workstation and KDE Plasma**: the RPM route through a staged, signed DNF snapshot (cold and warm cache, a
  move of the mirror-list pointer to a newer snapshot, a missing snapshot failing hard, `rpm -V`); the core-workflow
  pass; Orca on GNOME and on KDE; the desktop keyring (oo7 on Workstation, ksecretd on KDE, including a locked or absent
  keyring); SELinux denials; and, in the release pipeline, a minimal Fedora 45 that installs the RPMs without weak
  dependencies and starts both clients (`eng/fedora/build-rpms.sh`).
- **Ubuntu 26.04 ARM64**: the arm64 `.deb`, AppImage and tarball, built and checked natively by the release pipeline's
  arm64 runner (install, version, launch guard and a start without a display, as for x64), installed and used on an
  ARM64 machine as on the x64 systems, including the capability limits above and the AppImage's runtime bytes. The
  pipeline also runs the portable, Core and App suites natively on arm64.
- **filecat-tui Snap**: the candidate's Snap installed, started, updated and removed on Ubuntu 26.04.
- On each system, the page view's accessibility-bridge check (release finding F12) with a page open.

Results are recorded with the candidate (hosts, packages and hashes, expected and actual, evidence paths).

## At release

When the release pages switch to 1.2.0 (plan step 15), README, Downloads, the capability table, the website and the
APT, pacman and Nix pages call Linux stable on the systems above, and the 1.2.0 notes list Linux's limits as the limits
of a stable platform. Until then they describe the published 1.1.1, where Linux is a preview. The RPMs are signed with
the release's key before they are published, and the signed DNF snapshot is staged with
`eng/fedora/stage-signed-snapshot.sh`; publishing the DNF repository and moving the Snap to its stable channel each need
the owner's OK.
