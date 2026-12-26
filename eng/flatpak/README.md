# FileCat's Flatpak

The desktop app `eu.filecat.FileCat` for x86_64 Linux, a preview. It starts only with
[the launch service](../flatpak-bridge/README.md), a system package of its own.
[The plan](../../docs/design/FILECAT_FLATPAK_PLAN.md) says what it does differently from the other packages, and
[ADR-12](../../docs/adr/ADR-12-platform-adapters-and-packaging.md) why.

| File | Use |
|---|---|
| `build.sh` | Builds a release's `FileCat-VERSION-x86_64.flatpak` and its SBOM. The release pipeline runs it |
| `eu.filecat.FileCat.desktop`, `eu.filecat.FileCat.metainfo.xml` | The desktop's menu entry, and what software centers show. `build.sh` fills in the entry's texts and compares those of the other file with the message catalogs (`eng/localization/messages/FileCat.System`) |
| `stage-signed-repo.sh` | Puts that file's content into the signed repository. Needs the archive key |
| `stage_site.py` | Makes the website's `/flatpak/` from the signed repository |

## Build

`build.sh VERSION ARTIFACTS_DIR` compiles FileCat with the Flatpak's route (`-p:FileCatFlatpak=true`) and packs it with
Flatpak's own commands. It needs no Flatpak runtime and no SDK. At the end it takes the file apart again and compares what it
holds with what was built.

The file is unsigned, like the `.deb` and the AppImage, and its hash is in the release's `SHA256SUMS`. It is the source of the
repository, not a way to install FileCat: an installation from it gets no updates.

`build.sh` lists the permissions with their reasons. `--device=dri` is not among them, so FileCat draws without the graphics
card, as Avalonia does wherever it finds none. It is the one to add if drawing proves slow on large screens.

## Publish

Use one folder for all releases, here `/path/to/stage`: it holds the repository, and each release follows the one before it.
Run the first command where the archive key can sign, and publish only on the owner's OK:

```sh
eng/flatpak/stage-signed-repo.sh /path/to/stage 1.3.0 FileCat-1.3.0-x86_64.flatpak SHA256SUMS \
  72007348715FBBAC82476A5A74DC017E83E60E41
python -I eng/flatpak/stage_site.py /path/to/stage /path/to/site-tree
python -I eng/website/upload_site.py --site /path/to/site-tree --allow-flatpak-files
python -I eng/website/upload_site.py --site /path/to/site-tree --allow-flatpak-files --publish --backup-dir /path/to/backup
```

`stage-signed-repo.sh` checks the file against `SHA256SUMS`, commits its content on top of the previous release, signs the
commit and the summary, and pulls the result with a client that trusts only this key. `stage_site.py` needs no gpg: it checks
every file against the list that `stage-signed-repo.sh` wrote, that the summaries name the commit, and that the public key is
FileCat's.

The uploader refuses `/flatpak/` without `--allow-flatpak-files`, and any change to a published object or delta. The files that
tell clients of a new release go up after everything they name, so an interrupted upload leaves clients on the release before.
Objects of earlier releases stay on the server. `flatpak remote-info --log filecat eu.filecat.FileCat` lists those releases, and
`flatpak update --commit=COMMIT eu.filecat.FileCat` goes back to one.

Publish the release's files and the APT, DNF and pacman packages first, because the page names them, and `/flatpak/` before the
pages that link to it: the download page and the channels' own pages.

The download page and FileCat's README describe published releases, so they get this with the release that brings the Flatpak.
Table row, "Other package options" of the Linux x86_64 systems: `[Flatpak (preview)](#install-the-flatpak-on-linux-x86_64)`.
Section, after "Install on Fedora":

```md
### Install the Flatpak on Linux x86_64

A preview of the desktop app, for Linux 6.5 or later. Where FileCat has a package for your system, that package does more.

1. Install the launch service `filecat-flatpak-bridge` from FileCat's [APT](#install-from-the-signed-apt-repository),
   [DNF](#install-on-fedora) or [pacman](#install-on-arch-linux) repository, as you would install FileCat from there. On Arch
   Linux, also run `sudo systemctl enable --now filecat-account-bridge.socket`. On NixOS, set
   `programs.filecat.flatpakBridge.enable = true;` with [FileCat's module](#install-on-nixos).
2. Run `flatpak install https://www.filecat.eu/flatpak/filecat.flatpakref`.

Later releases arrive with `flatpak update`. The Flatpak has a profile of its own and cannot start your system's programs.
[What else is different, and how to remove it](https://www.filecat.eu/flatpak/)
```

## Keep it working

- **The runtime.** Each branch of GNOME's runtime is supported for about a year; `flatpak info` warns users of an outdated one.
  To move on, change `runtime_branch` in `build.sh` and try pages, passwords and a screen reader on the new branch. The page
  view needs `webkit2gtk-4.1` in it. GNOME 51 has it (checked on 23 December 2026).
- **The key.** FileCat's archive key expires on 2 December 2028. A renewed key reaches installed clients with the signed
  summary, so publish once with it before that day, and try it with an older installation first.

## Tests

```sh
python -I -m unittest discover -s eng/flatpak -p "test_*.py"
```

FileCat itself is tested in [a sandbox laid out like Flatpak's](../validation/flatpak-sandbox-journey.py). Only the gate on a
release candidate ([the plan](../../docs/design/FILECAT_FLATPAK_PLAN.md#the-gate-before-it-is-offered-l-flatpak)) shows a real
installation.
