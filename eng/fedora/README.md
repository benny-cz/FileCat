# Fedora development packaging

`filecat.spec` assembles separate desktop, TUI and shared launch-guard RPMs from the Linux x64 tar payloads, and from `eng/flatpak-bridge` the launch service of FileCat's Flatpak, `filecat-flatpak-bridge` (noarch). Supply `filecat_payload_version`, `filecat_rpm_version` and `filecat_rpm_release` to `rpmbuild`; the four resulting packages must have one version-release. A preset file turns the service's socket on when the package is installed; the other three packages neither need nor recommend it. The package source currently filters only .NET's optional `liblttng-ust.so.0` tracing dependency, absent on Fedora 45; the other RPM dependencies remain automatically detected. Both frontends depend on `filecat-launch-guard`, whose tmpfiles rule creates root-owned machine lock files without replacing a live inode.

The spec is a **development layout**. It does not choose a feature-candidate ref or version, approve COPR licensing, integrate the private GitLab release job, or publish RPMs. Build the final release only from owner-selected, clean, matched payloads and carry their SBOMs and signing evidence into the candidate inventory. Qualify the exact candidate on stock Fedora before offering it.

`stage-signed-snapshot.sh` takes a snapshot ID, an existing output root, a directory containing exactly the release's signed RPMs (three up to 1.2.0; after it also `filecat-flatpak-bridge`), the expected 40-character signing fingerprint, and an HTTPS URL ending in `/` for the package pool. It checks each RPM signature and SHA-256 digest, stores the bytes under `pool/sha256/<prefix>/<hash>/<filename>`, runs `createrepo_c` with that stable URL as `xml:base`, signs `repomd.xml`, and atomically names the metadata snapshot. Existing snapshots are refused. The command stages local files; it does not upload or switch clients. `FILECAT_RPM_LOCAL_QA=1` permits `file://` only when it names that output root's pool, for disposable tests.

## Publish

Sign the release's RPMs with FileCat's archive key, then stage them with `stage-signed-snapshot.sh`, which signs `repomd.xml` with the same key. Run both where rpm 6 is installed and the archive key can sign, such as a Fedora 45 host or container, and give the pool URL that the website serves:

```sh
eng/fedora/stage-signed-snapshot.sh 1.2.0-1 /path/to/stage /path/to/signed-rpms \
  72007348715FBBAC82476A5A74DC017E83E60E41 https://www.filecat.eu/fedora/pool/
```

Then build the website tree from the staged snapshot and check the upload plan. Publish only on the owner's OK:

```sh
python -I eng/fedora/stage_site.py /path/to/stage 1.2.0-1 /path/to/site-tree
python -I eng/website/upload_site.py --site /path/to/site-tree --allow-dnf-files
python -I eng/website/upload_site.py --site /path/to/site-tree --allow-dnf-files --publish --backup-dir /path/to/backup
```

`stage_site.py` writes the `site-manifest.json` that the uploader checks and `site/fedora/`: the pool files that the snapshot lists, `snapshots/ID/`, `filecat.repo` rendered from `filecat.repo.in`, the landing page `index.html`, and `mirrorlist`, whose one line is the snapshot's URL. It checks structure, so it needs no gpg: each pool file's SHA-256 against its path and `FILECAT-SNAPSHOT-MANIFEST.txt`, each metadata file against `repomd.xml`, and the manifest's snapshot, key, pool URL and hashes of `repomd.xml` and `repomd.xml.asc`. `stage-signed-snapshot.sh` verified the signatures, and DNF verified them on the test VMs.

The uploader refuses `/fedora/` without `--allow-dnf-files`, and any change to a published file under `fedora/pool/` or `fedora/snapshots/`. It uploads the pool files, then the snapshot's metadata with `repomd.xml.asc` and `repomd.xml` last, then `filecat.repo` and `index.html`, and the mirror list after all of them, because it switches clients to the new snapshot. It refuses a landing page staged more than six hours earlier, so stage again if the owner's OK comes later. `--backup-dir` keeps the mirror list, repository file and page that a new snapshot replaces.

Publish the repository before the website pages that describe it, such as the download page and the release notes. The mirror list points to an immutable metadata snapshot; its RPM locations stay in the shared content-addressed pool. Never delete old snapshots or pool files: DNF clients with cached metadata still fetch them. Keep the published key available too. A change to the mirror-list pointer alone does not downgrade an installed package. The release gate includes cold and warm caches, concurrent refresh during cutover, rollback, bad signatures, and installation on stock Fedora.
