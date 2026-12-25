# Package route tests

12 November 2026, for the [route decision](RELEASE_ROUTE_DECISION.md) (ledger row 12; plan §16.1). Each package is built
from a clean checkout of one exact commit by the repository's own packaging script. It is then installed or unpacked as a
user would do it, and the real-worker lanes run against that package's own executable: the creation and Add dialogs for
every native profile, and the ZIP lane (create, F5, F7, F2, F8, F4 with commit, and a ZIP the strict catalog refuses).
With `FILECAT_ARCHIVE_PACKAGE_ROUTE=1` the tests grant the worker nothing themselves. No route is listed by this; these are
dry runs of the procedure the release candidate repeats after the independent review.

## The release candidate `3781e7ae`

Every package built by its script from a clean checkout of `3781e7ae`, with the routes listed: the Windows setup payload
copied into Program Files (12 of 12) and the portable zip unpacked by the standard user (12 of 12; its worker grant names
exactly the 247 runtime files); the .deb installed into `/opt/filecat` (12 of 12, and its bundle check) and the AppImage
mounted on FUSE (refused with its reason); the macOS app unpacked with `ditto` (12 of 12, signature verifies, the launcher
carries exactly its entitlements) and its packaged launcher (14 of 14). Hashes in the
[release manifest](release-manifest-3781e7ae.json).

## What the packaging survey changed first

- **Windows, installed copy.** Under Program Files, the installer's folder inherits read access for restricted
  application packages, which the worker's LPAC AppContainer needs. Nothing else is needed.
- **Windows, portable copy.** A user's own folder grants AppContainers nothing, and only tests had granted the worker
  access. Now, at the first worker start, a portable copy (with its marker) in a folder the current user owns grants
  FileCat's worker identity read access to its runtime, and logs it (`68c287bf`). Any other folder the worker cannot read
  makes writing unavailable, with that reason. The independent review found that this first grant covered the whole
  folder (its `Data` state, and anything beside a copy unpacked into Downloads); it now covers exactly the runtime files
  `FileCat.deps.json` names, and the portable lane is repeated with it.
- **Windows, framework-dependent build.** It has no runtime of its own for a confined worker, so writing is unavailable
  and the reason says so (`7bc4944a`).
- **Linux AppImage.** The AppImage mounts its image on squashfs over FUSE, which is not a qualified place for the confined
  worker (the bundle must be on ext4). For this release, writing from the AppImage is unavailable. The reason says to
  install the .deb or to extract the AppImage into an ext4 folder (`e843439e`). On Linux and macOS, availability now
  reports such bundle problems up front, as on Windows, instead of failing at the worker start. After the review, only a
  bundle inside the AppImage's mount (`APPDIR`) is refused for it, not a .deb started from a process an AppImage started.

## macOS app (passed)

Commit `a06260ab`, `eng/package-macos.sh` on the Mac (macOS 27.0.1, M1), from a clean clone of that commit.

| Fact | Result |
|---|---|
| Package | `FileCat-1.0.0-dev-osx-arm64.zip` `74f44e20…daf9`; SBOM `0f1310fb…a425` |
| Bundle signature | `codesign --verify --deep --strict` passes (ad hoc) |
| Launcher after packaging | Identifier `io.github.benny-cz.filecat.archive-worker`, embedded Info.plist (5 entries), App Sandbox entitlement present; `FileCatArchiveWorker` `c34f4243…2317`, the same bytes as the published build |
| Main executable | No App Sandbox entitlement |
| Route lane (`pkgroute-mac`), app unpacked with `ditto` into a user folder | 12 of 12: 10 creation and Add rows, the ZIP lane and the refused ZIP |

## Linux (.deb and AppImage)

**First run, `a06260ab`: failed, and found a packaging defect.** `eng/package-linux.sh` built the tarball, the .deb and the
AppImage (with the VM's existing appimagetool, whose checksum matches the pin; nothing was downloaded). The .deb installed
cleanly into `/opt/filecat` (root-owned, ext4). Every route test then failed: all formats were unavailable from the
installed copy. The payload kept the build user's umask-002 modes, so 192 files and 106 folders were group-writable, and
the confined worker rightly refuses a bundle anyone but its owner can change. Test publishes had passed only because the
test runner removes group and other write. Both packaging scripts now normalize modes (755 folders and executables, 644
files), and the Linux script refuses a payload that is still writable by others (`092f5d9a`). The AppImage check failed
too, but only on wording: a storage check refused the FUSE mount before the AppImage's own reason could be given. The
AppImage reason now comes first.

**Rerun, `092f5d9a`: the AppImage passes; the .deb still failed, on one file.** The AppImage lane passed: with the image
mounted (`fuse.FileCat-1.0.0-dev-x86_64.AppImage`), writing is unavailable and the reason names the .deb and
`--appimage-extract`. The .deb lane failed again for the same cause, now on one file: `filecat.desktop` is written into the
payload after the normalization, with the caller's umask, so it was still group-writable in `/opt/filecat`. Both scripts
now set `umask 022` first, and the Linux script checks each staged payload (tarball, .deb, AppImage) right before it
builds it (`05d7f62c`).

**Second rerun, `05d7f62c`: modes clean, the .deb still refused, and a third defect found.** Every file and folder of
the package now has 644 or 755, yet the .deb lane still failed. A direct check of the installed bundle
(`The_installed_deb_is_a_worker_location`, `22dd2fca`) named the reason: "The Linux archive bundle exceeds its inventory
limit." The packaged dependency notices nest nine folders deep (`licenses/dependencies/upstream/<org>/<repo>/<commit>/…`),
and the bundle walk stopped at eight. Test publishes carry no notices, so only a package could show this. The walk now
allows 16, as on Windows; its 16,384-entry bound still caps it (`2d828d05`). The worker checks its bundle itself as well,
so the package must be rebuilt at the fixed commit.

**Third rerun, `2d828d05`: passed.** The .deb installed into `/opt/filecat`; its route lane passed 12 of 12 (the 10
creation and Add rows, the ZIP lane and the refused ZIP), and its bundle check passed. The AppImage, mounted on
`fuse.FileCat-1.0.0-dev-x86_64.AppImage`, was refused with the AppImage reason. The lanes repeat at the fixed candidate.

## Windows (installed layout and portable)

Two lanes run after the Windows full regression: the setup payload copied into Program Files as the installer copies it
(`7bc4944a`), and the portable zip unpacked by the standard test user (`7bc4944a`). A third lane uses the real installer.

**The real installer.** With the owner's approval, `eng/Acquire-InnoSetup.ps1` downloaded Inno Setup 6.7.1 from its pinned
URL, verified its size and SHA-256 and all 119 frozen compiler files, and installed it per user into an isolated folder.
`eng/Compile-WindowsInstaller.ps1` then built `FileCat-1.0.0-win-x64-setup.exe` (`32d7f5e7…e3c5`, 77,039,703 bytes) from a
clean checkout of `573d093a`. Inno Setup was uninstalled afterwards (no per-user entry or file left on the build machine);
its receipts, the compile log and the three SBOMs are kept with the evidence. On the VM the lane installs it silently into
Program Files (no FileCat installation existed there), runs the route tests against the installed copy, then uninstalls
it and checks that the program folder is gone.

Results, all passed: the installed layout (`7bc4944a`) 12 of 12; the portable copy (`7bc4944a`, the first, whole-folder
grant) 12 of 12; the real installer (`573d093a`): silent install (exit 0, 401 files, the program folder inheriting read and
execute for restricted application packages), route lane 12 of 12, silent uninstall (exit 0, program folder removed). The
Windows full regression ran first on the VM and passed every suite (App 2,925, Core 8,354, Windows platform 1,583, Remote
2,405, Rendering 24). The portable lane repeats with the exact runtime grant.

## CAB

On each approved route the installed or unpacked package creates a cabinet with Pack, adds and deletes a file, then tests it. The mounted AppImage refuses with the existing route reason. Any unlisted CAB route refuses. The macOS launcher records its own results.

The pre-list qualification candidate `11cca275c5a6f38323adf4cb160845b8142a8b21` is kept separate from any later production route decision. The macOS package was built from its clean source tree and unpacked with `ditto`; `codesign --verify --deep --strict` passed on the unpacked app. The package SHA-256 is `9a2c090634020f9c43df60f1a4a66428525986731fc0f4e1b47be8ae4f8f95ce`. Its packaged worker SHA-256 is `3b73d46b4cf21ad988576f7065ac0b8069dc23d58ae19909631c1140b3a5ca83`, matching the package SBOM.

The Linux packages were built from a separate clean checkout of that same commit. The installed .deb SHA-256 is `aca1114885b8a45f21c39e897110c78e351afa9a65da0c0ab61eb0f1bf21c067`; the AppImage SHA-256 is `287c38ef27a1550d5a15fadc38bcd96fd2b43a0a485da1a61f3c31c15a4cff65`. The installed worker executable `FileCat` has SHA-256 `4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`, matching both package SBOMs. The .deb was installed into `/opt/filecat`; the AppImage was tested while mounted and then unmounted.

| Payload and lane | Result | Retained result SHA-256 |
|---|---|---|
| Unpacked macOS app, native creation, Add, ZIP changes and CAB | 13 passed, 0 skipped, 0 failed | TRX `129f88df5881b1238f932223b25006c5247a6394fe6ce9bc64c701c04f87aa7f` |
| Packaged macOS sandbox launcher, native boundary cases | 14 passed, 0 skipped, 0 failed; launcher carries only the App Sandbox entitlement | TRX `2620c7e0e936d40813031020d34a20bae1a4aafd079d8b06fe37bfd703b7bdd9` |
| Installed Linux .deb, native creation, Add, ZIP changes and CAB | 13 passed, 0 skipped, 0 failed | TRX `f5ab8e1429b9402cdc444273bfef20fa6207bfe2e78ed9f206e1e80fff488d1f` |
| Installed Linux .deb, confined worker location | 1 passed, 0 skipped, 0 failed | TRX `191ba8c905d462c0a6d888c07c2a74837424ace192bc434f9d29c5e76a3cf064` |
| Mounted Linux AppImage, route refusal | 1 passed, 0 skipped, 0 failed; reason names the .deb | TRX `6a3504ee869bd7468f65d35785048636ef849d1ba4fb55f4dc3b1d88e4d2f27b` |

The current CAB source `105280f58fc93d79ec5e4a48d7849a4ce9be22e5` repeated the package lanes with Pack, Add, Delete and Test. The [current package route record](../cab-archive/CAB_PACKAGE_ROUTES_20261130.md) retains the seven primary TRXs and hashes of the exact Windows portable ZIP and installed setup, installed Linux `.deb`, mounted AppImage and unpacked macOS app. Both Windows routes, installed Linux and unpacked macOS each passed 13 native cases; the macOS launcher passed 14, and the Linux installed-worker and AppImage-refusal cases passed one each. This is pre-list qualification evidence; production routes still require the owner decision and final candidate checks.
