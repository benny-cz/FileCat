#!/usr/bin/env python3
"""Stage FileCat's signed DNF repository for eng/website/upload_site.py.

    python -I eng/fedora/stage_site.py STAGE_ROOT SNAPSHOT_ID OUTPUT
    python -I eng/website/upload_site.py --site OUTPUT --allow-dnf-files       # prints the plan
    python -I eng/website/upload_site.py --site OUTPUT --allow-dnf-files --publish --backup-dir DIR

STAGE_ROOT is the output root of stage-signed-snapshot.sh: the content-addressed package pool
(pool/sha256/<2>/<64>/NAME.rpm) and the signed metadata snapshot snapshots/SNAPSHOT_ID/. OUTPUT, a new folder,
receives the site-manifest.json that upload_site.py checks and site/fedora/:

    pool/sha256/...           the RPMs that the snapshot lists; upload_site.py never replaces them
    snapshots/SNAPSHOT_ID/    repodata/ and FILECAT-SNAPSHOT-MANIFEST.txt; upload_site.py never replaces them
    filecat.repo              filecat.repo.in with the mirror list and key URLs
    index.html                the landing page
    mirrorlist                one line, the snapshot's URL; upload_site.py uploads it last of /fedora/,
                              because it switches clients to the new snapshot

Staging refuses, and writes nothing, when the snapshot ID is not a plain name; the snapshot lacks repomd.xml.asc;
a metadata file is missing, is not listed in repomd.xml, or differs from the checksum or size listed there;
FILECAT-SNAPSHOT-MANIFEST.txt names another snapshot, signing key or package URL, or another SHA-256 for repomd.xml
or repomd.xml.asc; or a pool file that it lists is missing, or its SHA-256 differs from the hash in its path or from
the manifest's.

It checks structure, not signatures: verifying them needs gpg, which the uploader host may not have. The signatures
were verified by stage-signed-snapshot.sh, which checks each RPM with rpm -Kv against the signing fingerprint and
repomd.xml.asc with gpg --verify, and by DNF on the Fedora test VMs, which install from the staged tree.
"""

from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
REPO_TEMPLATE = HERE / "filecat.repo.in"
SITE = "https://www.filecat.eu"
DOWNLOAD_URL = SITE + "/download/"
POOL_URL = SITE + "/fedora/pool/"
MIRRORLIST_URL = SITE + "/fedora/mirrorlist"
KEY_URL = SITE + "/apt/filecat-archive-keyring.asc"
# FileCat's archive key, "FileCat APT Archive", which also signs the APT and pacman repositories.
ARCHIVE_FINGERPRINT = "72007348715FBBAC82476A5A74DC017E83E60E41"
MANIFEST = "FILECAT-SNAPSHOT-MANIFEST.txt"
HEADER_KEYS = ("snapshot", "version_release", "fingerprint", "package_base_url")
SIGNED = ("repodata/repomd.xml", "repodata/repomd.xml.asc")
PLAIN_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
POOL_ENTRY = re.compile(r"sha256/([0-9a-f]{2})/([0-9a-f]{64})/[A-Za-z0-9][A-Za-z0-9._+~^-]*\.rpm")
VERSION_RELEASE = re.compile(r"[A-Za-z0-9._+~^-]+")
REPO = "{http://linux.duke.edu/metadata/repo}"
XML_BASE = "{http://www.w3.org/XML/1998/namespace}base"
CHECKSUMS = ("sha256", "sha384", "sha512")  # the checksum types createrepo_c writes, from SHA-256 up

LANDING_PAGE = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="description" content="Install FileCat on Fedora from its signed DNF repository.">
  <title>FileCat DNF repository</title>
  <link rel="canonical" href="https://www.filecat.eu/fedora/">
  <link rel="stylesheet" href="/site.css">
</head>
<body>
  <main class="inner">
    <h1>FileCat DNF repository</h1>
    <time class="site-updated" datetime="@UPDATED_AT@">Updated @UPDATED_DISPLAY@</time>
    <p>FileCat's signed DNF repository for @FEDORA@ on x86_64. It holds FileCat @VERSION_RELEASE@: the desktop app
    <code>filecat</code>, the terminal app <code>filecat-tui</code>, and <code>filecat-launch-guard</code>, which both
    need and DNF installs with them.</p>
    <h2>Install FileCat</h2>
    <p>Add the repository, then install FileCat.</p>
    <pre><code>sudo curl -fsSL -o /etc/yum.repos.d/filecat.repo https://www.filecat.eu/fedora/filecat.repo
sudo dnf install filecat</code></pre>
    <p>For the terminal app, run <code>sudo dnf install filecat-tui</code>.</p>@FLATPAK@
    <p>DNF asks twice to import FileCat's archive key, "FileCat APT Archive": once for the repository's metadata and
    once for its packages. Answer <code>y</code> only if it shows the fingerprint
    <code>72007348715FBBAC82476A5A74DC017E83E60E41</code>. The same key signs FileCat's APT and pacman
    repositories.</p>
    <p>Later releases arrive with <code>sudo dnf upgrade</code>.</p>
    <p><a href="https://www.filecat.eu/download/">FileCat downloads</a></p>
  </main>
</body>
</html>
"""
FLATPAK_SERVICE = "filecat-flatpak-bridge"
FLATPAK_TEXT = """
    <p>FileCat's <a href="/flatpak/">Flatpak</a> needs only one package from this repository, its launch service:
    <code>sudo dnf install filecat-flatpak-bridge</code>. The packages above do not need it.</p>"""


class StageError(Exception):
    """The staged repository is not ready to publish."""


def file_digest(path: Path, algorithm: str = "sha256") -> str:
    digest = hashlib.new(algorithm)
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def regular_file(path: Path) -> bool:
    return path.is_file() and not path.is_symlink()


def check_metadata(snapshot: Path) -> dict[str, str]:
    """Check repomd.xml against the files it lists; return every file of the snapshot with its SHA-256."""
    where = f"snapshots/{snapshot.name}"
    signature = snapshot / "repodata/repomd.xml.asc"
    if not regular_file(signature):
        raise StageError(f"{where} lacks repodata/repomd.xml.asc; DNF refuses unsigned metadata (repo_gpgcheck=1)")
    armor = signature.read_bytes()
    if not armor.startswith(b"-----BEGIN PGP SIGNATURE-----") or b"-----END PGP SIGNATURE-----" not in armor:
        raise StageError(f"{where}/repodata/repomd.xml.asc is not an ASCII-armored signature")
    if not regular_file(snapshot / "repodata/repomd.xml"):
        raise StageError(f"{where} lacks repodata/repomd.xml")
    try:
        root = ET.parse(snapshot / "repodata/repomd.xml").getroot()
    except ET.ParseError as error:
        raise StageError(f"{where}/repodata/repomd.xml is not XML ({error})") from None
    if root.tag != REPO + "repomd":
        raise StageError(f"{where}/repodata/repomd.xml is not repository metadata")
    listed: dict[str, str] = {}
    for data in root.findall(REPO + "data"):
        kind = data.get("type", "?")
        location = data.find(REPO + "location")
        href = "" if location is None else location.get("href", "")
        name = href.removeprefix("repodata/")
        if (location is None or XML_BASE in location.attrib or not href.startswith("repodata/")
                or not PLAIN_NAME.fullmatch(name) or name in listed or f"repodata/{name}" in SIGNED):
            raise StageError(f"{where}/repodata/repomd.xml: the {kind} entry's location {href!r} is not a file "
                             "of its own in repodata/")
        checksum = data.find(REPO + "checksum")
        algorithm = "" if checksum is None else checksum.get("type", "")
        expected = "" if checksum is None else (checksum.text or "").strip()
        if algorithm not in CHECKSUMS or not re.fullmatch(r"[0-9a-f]+", expected):
            raise StageError(f"{where}/repodata/repomd.xml: the {kind} entry has no SHA-256 or stronger checksum")
        target = snapshot / "repodata" / name
        if not regular_file(target):
            raise StageError(f"{where}/repodata/{name} is listed in repomd.xml but missing")
        size = data.find(REPO + "size")
        if size is not None and (size.text or "").strip() != str(target.stat().st_size):
            raise StageError(f"{where}/repodata/{name} differs from its size in repomd.xml")
        if file_digest(target, algorithm) != expected:
            raise StageError(f"{where}/repodata/{name} differs from its checksum in repomd.xml")
        listed[name] = kind
    if "primary" not in listed.values():
        raise StageError(f"{where}/repodata/repomd.xml lists no primary metadata")
    expected_files = {MANIFEST, *SIGNED, *(f"repodata/{name}" for name in listed)}
    files = {}
    for path in sorted(snapshot.rglob("*")):
        if path.is_dir() and not path.is_symlink():
            continue
        name = path.relative_to(snapshot).as_posix()
        if name not in expected_files:
            reason = "not listed in repomd.xml" if name.startswith("repodata/") else "not part of a signed snapshot"
            raise StageError(f"{where}/{name}: {reason}")
        files[name] = file_digest(path)
    return files


def read_manifest(snapshot: Path, snapshot_id: str, files: dict[str, str]) -> tuple[str, dict[str, str]]:
    """Check FILECAT-SNAPSHOT-MANIFEST.txt; return the version-release and the pool files it lists, with SHA-256."""
    where = f"snapshots/{snapshot_id}/{MANIFEST}"
    if not regular_file(snapshot / MANIFEST):
        raise StageError(f"{where} is missing; stage-signed-snapshot.sh writes it")
    try:
        lines = (snapshot / MANIFEST).read_bytes().decode("utf-8").splitlines()
    except UnicodeDecodeError:
        raise StageError(f"{where} is not UTF-8 text") from None
    # stage-signed-snapshot.sh hashes repomd.xml and its signature by their names in its work folder.
    signed_name = re.compile(r"(?:/(?:.*/)?snapshots/\.building-" + re.escape(snapshot_id)
                             + r"-[0-9]+/)?(repodata/repomd\.xml(?:\.asc)?)")
    header: dict[str, str] = {}
    pool: dict[str, str] = {}
    signed: dict[str, str] = {}
    for number, line in enumerate(lines, 1):
        field = re.fullmatch(r"([a-z_]+)=(.*)", line)
        entry = re.fullmatch(r"([0-9a-f]{64})  (.+)", line)
        name = signed_name.fullmatch(entry[2]) if entry else None
        if field and field[1] in HEADER_KEYS and field[1] not in header:
            header[field[1]] = field[2]
        elif entry and POOL_ENTRY.fullmatch(entry[2]) and entry[2] not in pool:
            pool[entry[2]] = entry[1]
        elif name and name[1] not in signed:
            signed[name[1]] = entry[1]
        else:
            raise StageError(f"{where}, line {number}: not a line that stage-signed-snapshot.sh writes: {line[:80]!r}")
    for key in HEADER_KEYS:
        if key not in header:
            raise StageError(f"{where} has no {key}= line")
    if header["snapshot"] != snapshot_id:
        raise StageError(f"{where} describes snapshot {header['snapshot']!r}, not {snapshot_id!r}")
    if header["fingerprint"].upper() != ARCHIVE_FINGERPRINT:
        raise StageError(f"{where}: the snapshot was signed with {header['fingerprint']}, not FileCat's archive key "
                         f"{ARCHIVE_FINGERPRINT}")
    if header["package_base_url"] != POOL_URL:
        raise StageError(f"{where}: its packages are at {header['package_base_url']}, not {POOL_URL}; stage the "
                         "snapshot again with that URL")
    if not VERSION_RELEASE.fullmatch(header["version_release"]):
        raise StageError(f"{where}: {header['version_release']!r} is not an RPM version-release")
    for name in SIGNED:
        if name not in signed:
            raise StageError(f"{where} does not list {name}")
        if files.get(name) != signed[name]:
            raise StageError(f"snapshots/{snapshot_id}/{name} differs from its SHA-256 in {MANIFEST}: the signed "
                             "metadata changed after staging")
    if not pool:
        raise StageError(f"{where} lists no packages")
    return header["version_release"], pool


def check_pool(pool_root: Path, pool: dict[str, str]) -> None:
    """Every pool file that the snapshot lists is there, under the SHA-256 of its bytes."""
    for relative, listed in sorted(pool.items()):
        prefix, path_hash = POOL_ENTRY.fullmatch(relative).groups()
        if prefix != path_hash[:2]:
            raise StageError(f"pool/{relative}: its folder does not match its hash")
        source = pool_root / relative
        if not regular_file(source):
            raise StageError(f"pool/{relative} is listed in {MANIFEST} but missing")
        actual = file_digest(source)
        if actual != path_hash:
            raise StageError(f"pool/{relative}: its SHA-256 differs from the hash in its path")
        if actual != listed:
            raise StageError(f"pool/{relative}: its SHA-256 differs from {MANIFEST}")


def render_repo_file(template: str) -> bytes:
    """filecat.repo.in with the site's URLs; one line naming the download page replaces its instruction comments."""
    lines = [line for line in template.replace("\r\n", "\n").split("\n") if not line.startswith("#")]
    text = "\n".join(lines).strip("\n") + "\n"
    text = text.replace("@MIRRORLIST_HTTPS_URL@", MIRRORLIST_URL).replace("@PUBLIC_KEY_HTTPS_URL@", KEY_URL)
    if "@" in text:
        raise StageError(f"{REPO_TEMPLATE.name} has a placeholder that stage_site.py does not fill")
    return f"# FileCat's signed DNF repository for Fedora: {DOWNLOAD_URL}\n{text}".encode("utf-8")


def render_page(version_release: str, now: datetime, *, flatpak: bool = False) -> bytes:
    fedora = re.search(r"\.fc([0-9]+)$", version_release)
    values = {
        "UPDATED_AT": now.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "UPDATED_DISPLAY": f"{now.day} {now:%b %Y, %H:%M:%S} UTC",
        "FEDORA": f"Fedora {fedora[1]}" if fedora else "Fedora",
        "VERSION_RELEASE": version_release,
        "FLATPAK": FLATPAK_TEXT if flatpak else "",
    }
    return re.sub(r"@([A-Z_]+)@", lambda match: values[match[1]], LANDING_PAGE).encode("utf-8")


def write_site(output: Path, copies: dict[str, tuple[Path, str]], generated: dict[str, bytes],
               stamp: str) -> list[dict]:
    output.mkdir(parents=True)
    try:
        files = []
        for path in sorted({*copies, *generated}):
            target = output / "site" / path
            target.parent.mkdir(parents=True, exist_ok=True)
            if path in generated:
                target.write_bytes(generated[path])
            else:
                shutil.copyfile(copies[path][0], target)
            digest = file_digest(target)
            if path in copies and digest != copies[path][1]:
                raise StageError(f"{path}: its source changed while it was staged")
            files.append({"path": path, "bytes": target.stat().st_size, "sha256": digest})
        manifest = {"schema": "filecat-website/1", "files": files, "page_updated_at": stamp,
                    "releases": [], "update_files": None}
        (output / "site-manifest.json").write_bytes((json.dumps(manifest, indent=2) + "\n").encode("utf-8"))
    except BaseException:
        shutil.rmtree(output, ignore_errors=True)  # the folder this run created
        raise
    return files


def stage(stage_root: Path, snapshot_id: str, output: Path, now: datetime | None = None) -> list[dict]:
    if not PLAIN_NAME.fullmatch(snapshot_id):
        raise StageError(f"{snapshot_id!r} is not a plain snapshot name (a letter or digit, then letters, digits, "
                         "'.', '_' or '-')")
    if os.path.lexists(output):
        raise StageError(f"{output} already exists")
    snapshot = stage_root / "snapshots" / snapshot_id
    if not snapshot.is_dir() or snapshot.is_symlink():
        raise StageError(f"{stage_root} has no snapshot {snapshot_id}; stage-signed-snapshot.sh writes "
                         f"snapshots/{snapshot_id}/")
    snapshot_files = check_metadata(snapshot)
    version_release, pool = read_manifest(snapshot, snapshot_id, snapshot_files)
    check_pool(stage_root / "pool", pool)
    now = (now or datetime.now(timezone.utc)).astimezone(timezone.utc)
    copies = {f"fedora/snapshots/{snapshot_id}/{name}": (snapshot / name, digest)
              for name, digest in snapshot_files.items()}
    copies.update({f"fedora/pool/{relative}": (stage_root / "pool" / relative, digest)
                   for relative, digest in pool.items()})
    flatpak = any(relative.rpartition("/")[2].startswith(FLATPAK_SERVICE + "-") for relative in pool)
    generated = {
        "fedora/filecat.repo": render_repo_file(REPO_TEMPLATE.read_text(encoding="utf-8")),
        "fedora/index.html": render_page(version_release, now, flatpak=flatpak),
        "fedora/mirrorlist": f"{SITE}/fedora/snapshots/{snapshot_id}/\n".encode("ascii"),
    }
    return write_site(output, copies, generated, now.strftime("%Y-%m-%dT%H:%M:%SZ"))


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    if len(args) != 3:
        print("usage: stage_site.py STAGE_ROOT SNAPSHOT_ID OUTPUT", file=sys.stderr)
        return 64
    try:
        files = stage(Path(args[0]), args[1], Path(args[2]))
    except StageError as error:
        print(f"stage_site.py: {error}", file=sys.stderr)
        return 1
    print(f"Staged {len(files)} files of DNF snapshot {args[1]} in {Path(args[2]) / 'site' / 'fedora'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
