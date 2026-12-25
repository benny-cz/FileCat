# FileCat APT repository

The signed APT repository at [www.filecat.eu/apt](https://www.filecat.eu/apt/) serves the amd64 desktop
app in the suites `trixie` (Debian 13), `noble` (Ubuntu 24.04 and Linux Mint 22.x) and `resolute`
(Ubuntu 26.04). One release is published per snapshot: the app's `.deb` and, after 1.2.0, the launch service of
FileCat's Flatpak, `filecat-flatpak-bridge` (`eng/flatpak-bridge`). `build-snapshot.sh` belongs to the retired GitHub Pages
repository.

## Build

On a Debian or Ubuntu host with `aptly`, `jq`, `dpkg-deb`, `curl`, `python3` and `appstreamcli` (package
`appstream`), build a snapshot of a version already published on the website:

```sh
eng/apt/build-website-snapshot.sh 1.1.1 /path/to/new/snapshot
```

The script downloads the release's packages, `SHA256SUMS` and Linux asset manifest from
`https://www.filecat.eu/releases/VERSION/` and checks them against each other. It publishes all three suites
with aptly, unsigned, and writes the landing page. Then it adds the AppStream catalog described below.

## AppStream catalog (DEP-11)

GNOME Software, KDE Discover and other software centers find the applications in an APT repository
through its DEP-11 catalog. Both read it through libappstream. aptly writes no catalog, so
`dep11.py` adds one per suite:

- `main/dep11/Components-amd64.yml` with FileCat's component: the package's AppStream metainfo plus the
  package name, the desktop entry's categories and MIME types, and its icons;
- `main/dep11/icons-48x48.tar`, `icons-64x64.tar` and `icons-128x128.tar`, which AppStream unpacks into
  its icon cache for the catalog's origin, `filecat-SUITE-main`;
- a gzipped copy of each, by-hash copies, and entries in all four hash lists of the suite's `Release`.

APT fetches an index only when `Release` lists its uncompressed name, then downloads the gzipped
variant by hash. `media/io.github.benny_cz.FileCat/DIGEST/icons/128x128/` holds the remote icon at
`https://www.filecat.eu/apt/media/…`. Ubuntu's APT configuration downloads no icon tarballs by default,
so clients there show the remote icon, as with Ubuntu's own catalog.

`appstreamcli convert` writes the YAML and reads it back, so the catalog has the form libappstream
reads. `dep11.py` refuses metainfo it cannot convert faithfully, such as translated descriptions,
hidden desktop entries or missing icon sizes.

## Sign

On the Windows release host, sign every suite with the archive key
`7200 7348 715F BBAC 8247 6A5A 74DC 017E 83E6 0E41`. The script also exports the public keyring:

```powershell
eng/apt/sign-website-snapshot.ps1 -SnapshotPath C:\path\to\snapshot
```

## Publish

Stage the signed snapshot, check the upload plan, then publish:

```sh
python3 eng/apt/stage_snapshot.py /path/to/snapshot /path/to/staged
python3 eng/website/upload_site.py --site /path/to/staged --allow-apt-files
python3 eng/website/upload_site.py --site /path/to/staged --allow-apt-files --publish
```

`stage_snapshot.py` refuses a suite whose `InRelease` does not sign its current `Release`, and any listed
index that is missing or differs from its entry. The uploader sends pool files and by-hash indexes
first and the `InRelease` files after everything they list, so clients never see an index before its
files. It refuses an HTML page built more than six hours earlier, so publish a fresh build.

## Tests

```sh
python3 -m unittest discover -s eng/apt -p "test_*.py"
```

The libappstream round trip runs only where `appstreamcli` is installed.
