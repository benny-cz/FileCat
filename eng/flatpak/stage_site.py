#!/usr/bin/env python3
"""Stage FileCat's signed Flatpak repository for eng/website/upload_site.py.

    python -I eng/flatpak/stage_site.py STAGE_ROOT OUTPUT
    python -I eng/website/upload_site.py --site OUTPUT --allow-flatpak-files       # prints the plan
    python -I eng/website/upload_site.py --site OUTPUT --allow-flatpak-files --publish --backup-dir DIR

STAGE_ROOT is the output of stage-signed-repo.sh: the repository repo/, FILECAT-REPOSITORY-MANIFEST.txt with the SHA-256 of
every file to publish, and the public key filecat-archive-keyring.gpg. OUTPUT, a new folder, receives the
site-manifest.json that upload_site.py checks and site/flatpak/:

    repo/objects/, repo/deltas/       the releases' files; upload_site.py never replaces one
    repo/summaries/, repo/summary*    what the repository holds, signed; upload_site.py uploads repo/summary* last,
                                      because they switch clients to the new release
    filecat.flatpakrepo               the repository's address and public key
    filecat.flatpakref                the same for FileCat itself, naming Flathub for its runtime
    filecat.png, index.html           the icon and the landing page

Staging refuses, and writes nothing, when the manifest names another signing key, version or commit than the repository
has; a file is missing, not listed or changed since the repository was signed; the summaries, or the index that lists
them, do not name the commit; its signature is missing; or the public key is not FileCat's archive key.

It checks structure, not signatures: verifying them needs gpg, which the uploader host may not have. stage-signed-repo.sh
verified them with a client that trusts only this key.
"""

from __future__ import annotations

import base64
from datetime import datetime, timezone
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import zlib

HERE = Path(__file__).resolve().parent
ICON = HERE.parents[1] / "src/FileCat.App/Assets/filecat.png"
SITE = "https://www.filecat.eu"
REPOSITORY_URL = SITE + "/flatpak/repo/"
FLATHUB = "https://dl.flathub.org/repo/flathub.flatpakrepo"
APP_ID = "eu.filecat.FileCat"
BRANCH = "stable"
# FileCat's archive key, "FileCat APT Archive", which also signs the APT, DNF and pacman repositories.
ARCHIVE_FINGERPRINT = "72007348715FBBAC82476A5A74DC017E83E60E41"
KEY = "filecat-archive-keyring.gpg"
MANIFEST = "FILECAT-REPOSITORY-MANIFEST.txt"
HEADER_KEYS = ("version", "commit", "bundle_commit", "bundle_sha256", "fingerprint")
VERSION = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?")
# The files of an OSTree repository that a client reads; stage-signed-repo.sh lists these. Branch files, locks and
# temporary files are the publisher's own.
ENTRY_POINTS = ("summary", "summary.sig", "summary.idx", "summary.idx.sig")
PUBLISHED = re.compile(r"config|summary(\.idx)?(\.sig)?|objects/[0-9a-f]{2}/[0-9a-f]{62}\.(commit|commitmeta|dirtree|dirmeta|filez)"
                       r"|(deltas|delta-indexes)/[A-Za-z0-9+_=-]+/[A-Za-z0-9+_./=-]+|summaries/[0-9a-f-]+\.(gz|delta|idx\.sig)")

LANDING_PAGE = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="description" content="Install FileCat as a Flatpak from its signed repository. A preview for x86_64 Linux.">
  <title>FileCat as a Flatpak</title>
  <link rel="canonical" href="https://www.filecat.eu/flatpak/">
  <link rel="stylesheet" href="/site.css">
</head>
<body>
  <main class="inner">
    <h1>FileCat as a Flatpak</h1>
    <time class="site-updated" datetime="@UPDATED_AT@">Updated @UPDATED_DISPLAY@</time>
    <p>FileCat @VERSION@ for x86_64 Linux, from FileCat's signed repository. This is a preview. Where FileCat has a package
    for your system, <a href="/download/">that package</a> does more.</p>
    <h2>Install FileCat</h2>
    <p>FileCat needs Linux 6.5 or later and a small service on the system itself. The service keeps two FileCats from
    changing the same files at once. Without it FileCat does not start.</p>
    <p>1. Add FileCat's repository for your system, then install the service from it:</p>
    <ul>
      <li>Ubuntu, Debian and Linux Mint, with <a href="/apt/">FileCat's APT repository</a>:
        <pre><code>sudo apt install filecat-flatpak-bridge</code></pre></li>
      <li>Fedora, with <a href="/fedora/">FileCat's DNF repository</a>:
        <pre><code>sudo dnf install filecat-flatpak-bridge</code></pre></li>
      <li>Arch Linux, with <a href="/arch/">FileCat's pacman repository</a>:
        <pre><code>sudo pacman -S filecat-flatpak-bridge
sudo systemctl enable --now filecat-account-bridge.socket</code></pre></li>
      <li>NixOS, with <a href="/nix/">FileCat's module</a>: <code>programs.filecat.flatpakBridge.enable = true;</code></li>
    </ul>
    <p>2. Install FileCat:</p>
    <pre><code>flatpak install https://www.filecat.eu/flatpak/filecat.flatpakref</code></pre>
    <p>Flatpak asks before it adds FileCat's repository, and Flathub for the GNOME runtime. FileCat's archive key signs this
    repository, as it signs the APT, DNF and pacman ones. Its fingerprint is
    <code>72007348715FBBAC82476A5A74DC017E83E60E41</code>.</p>
    <p>Later releases arrive with <code>flatpak update</code>, and those of the service with your system's updates.</p>
    <h2>What is different</h2>
    <ul>
      <li>It has a profile of its own in <code>~/.var/app/eu.filecat.FileCat</code>, with its own settings, history and
      saved passwords.</li>
      <li>It shows all your files, disks and open shares. <code>/usr</code>, <code>/etc</code> and a few other folders are
      the Flatpak's own, and FileCat says so there.</li>
      <li>It cannot start programs of your system: terminals, the command line, your own tools and external editors are off.
      Open, Open with… and Reveal go through your desktop.</li>
      <li>It writes ZIP archives only, and reads the same archives as the other packages.</li>
      <li>It cannot change owners, groups or permissions, or recover files from drives and disks. Recovery from disk
      images works.</li>
    </ul>
    <h2>Remove FileCat</h2>
    <pre><code>flatpak uninstall eu.filecat.FileCat</code></pre>
    <p>This keeps its settings; with <code>--delete-data</code> they go too. Then remove
    <code>filecat-flatpak-bridge</code> as you installed it.</p>
    <p><a href="https://www.filecat.eu/download/">FileCat downloads</a></p>
  </main>
</body>
</html>
"""


class StageError(Exception):
    """The staged repository is not ready to publish."""


def file_digest(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def key_fingerprint(key: bytes) -> str:
    """The fingerprint of the first key in a binary OpenPGP file (RFC 4880, 12.2: a version 4 key)."""
    try:
        tag = key[0]
        if tag & 0xC0 == 0xC0:  # new packet format
            kind, first = tag & 0x3F, key[1]
            if first < 192:
                start, length = 2, first
            elif first < 224:
                start, length = 3, ((first - 192) << 8) + key[2] + 192
            else:
                start, length = 6, int.from_bytes(key[2:6], "big")
        else:
            kind, size = (tag & 0x3C) >> 2, 1 << (tag & 3)
            start, length = 1 + size, int.from_bytes(key[1:1 + size], "big")
        body = key[start:start + length]
        if not tag & 0x80 or kind != 6 or len(body) != length or body[0] != 4:
            raise IndexError
    except IndexError:
        raise StageError(f"{KEY} is not a binary OpenPGP public key") from None
    return hashlib.sha1(b"\x99" + length.to_bytes(2, "big") + body).hexdigest().upper()


def read_manifest(stage_root: Path) -> tuple[dict[str, str], dict[str, str]]:
    """FILECAT-REPOSITORY-MANIFEST.txt: its header, and the repository's files with their SHA-256."""
    if not (stage_root / MANIFEST).is_file():
        raise StageError(f"{stage_root} has no {MANIFEST}; stage-signed-repo.sh writes it")
    header: dict[str, str] = {}
    files: dict[str, str] = {}
    for number, line in enumerate((stage_root / MANIFEST).read_text(encoding="ascii", errors="replace").splitlines(), 1):
        field = re.fullmatch(r"([a-z0-9_]+)=(.*)", line)
        entry = re.fullmatch(r"([0-9a-f]{64})  (.+)", line)
        if field and field[1] in HEADER_KEYS and field[1] not in header:
            header[field[1]] = field[2]
        elif entry and PUBLISHED.fullmatch(entry[2]) and ".." not in entry[2].split("/") and entry[2] not in files:
            files[entry[2]] = entry[1]
        else:
            raise StageError(f"{MANIFEST}, line {number}: not a line that stage-signed-repo.sh writes: {line[:80]!r}")
    for name in HEADER_KEYS:
        if name not in header:
            raise StageError(f"{MANIFEST} has no {name}= line")
    if not VERSION.fullmatch(header["version"]):
        raise StageError(f"{MANIFEST}: {header['version']!r} is not a version")
    for name in ("commit", "bundle_commit", "bundle_sha256"):
        if not re.fullmatch(r"[0-9a-f]{64}", header[name]):
            raise StageError(f"{MANIFEST}: {name} is not a SHA-256")
    if header["fingerprint"].upper() != ARCHIVE_FINGERPRINT:
        raise StageError(f"{MANIFEST}: the repository was signed with {header['fingerprint']}, not FileCat's archive key {ARCHIVE_FINGERPRINT}")
    return header, files


def check_files(repo: Path, files: dict[str, str]) -> None:
    """Every listed file is the one that was signed, every file that clients could read is listed, and none is a link."""
    present = {path.relative_to(repo).as_posix() for part in ("objects", "deltas", "delta-indexes", "summaries")
               for path in (repo / part).rglob("*") if path.is_symlink() or not path.is_dir()}
    present |= {name for name in ("config", *ENTRY_POINTS) if (repo / name).exists()}
    for path in sorted(present - set(files)):
        raise StageError(f"repo/{path} is not in {MANIFEST}: the repository changed after it was signed")
    for path, listed in sorted(files.items()):
        if path not in present or (repo / path).is_symlink():
            raise StageError(f"repo/{path} is listed in {MANIFEST} but is not a file there")
        if file_digest(repo / path) != listed:
            raise StageError(f"repo/{path} differs from its SHA-256 in {MANIFEST}")
        # Commits and folders are named after their own bytes; a file object after its content and mode, which ostree checked.
        _, _, name = path.partition("objects/")
        if name.endswith((".commit", ".dirtree", ".dirmeta")) and name.partition(".")[0].replace("/", "") != listed:
            raise StageError(f"repo/{path}: its bytes are not those that its name promises")


def check_commit(repo: Path, files: dict[str, str], commit: str) -> None:
    """The commit is there with its signature, and both forms of the summary name it."""
    stem = f"objects/{commit[:2]}/{commit[2:]}"
    for name, what in ((stem + ".commit", "its commit"), (stem + ".commitmeta", "its commit's signature"),
                       ("config", "its configuration"), *((name, name) for name in ENTRY_POINTS)):
        if name not in files or not (repo / name).stat().st_size:
            raise StageError(f"the repository lacks {what} (repo/{name})")
    if files[stem + ".commit"] != commit:
        raise StageError(f"repo/{stem}.commit is another commit than {commit}")
    wanted, ref = bytes.fromhex(commit), f"app/{APP_ID}/x86_64/{BRANCH}".encode("ascii")
    # Flatpak before 1.10 reads summary; later versions read summary.idx, which names the summary of each processor.
    summary = (repo / "summary").read_bytes()
    if wanted not in summary or ref not in summary:
        raise StageError(f"repo/summary does not name commit {commit} for {ref.decode()}")
    index = (repo / "summary.idx").read_bytes()
    named = False
    for path in (name for name in files if name.startswith("summaries/") and name.endswith(".gz")):
        digest = path.removeprefix("summaries/").removesuffix(".gz")
        try:
            content = gzip.decompress((repo / path).read_bytes())
        except (OSError, EOFError, zlib.error):
            raise StageError(f"repo/{path} is not a gzip file") from None
        if hashlib.sha256(content).hexdigest() != digest:
            raise StageError(f"repo/{path}: its content is not what its name promises")
        named |= bytes.fromhex(digest) in index and wanted in content and ref in content
    if not named:
        raise StageError(f"repo/summary.idx lists no summary that names commit {commit}")
    signature = f"summaries/{hashlib.sha256(index).hexdigest()}.idx.sig"
    if signature not in files:
        raise StageError(f"the repository lacks the index's signature (repo/{signature})")


def key_file(header: str, values: list[tuple[str, str]]) -> bytes:
    return (f"[{header}]\n" + "".join(f"{name}={value}\n" for name, value in values)).encode("utf-8")


def render_page(version: str, now: datetime) -> bytes:
    values = {"UPDATED_AT": now.strftime("%Y-%m-%dT%H:%M:%SZ"),
              "UPDATED_DISPLAY": f"{now.day} {now:%b %Y, %H:%M:%S} UTC", "VERSION": version}
    return re.sub(r"@([A-Z_]+)@", lambda match: values[match[1]], LANDING_PAGE).encode("utf-8")


def write_site(output: Path, copies: dict[str, tuple[Path, str]], generated: dict[str, bytes], stamp: str) -> list[dict]:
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


def stage(stage_root: Path, output: Path, now: datetime | None = None) -> tuple[dict[str, str], list[dict]]:
    if os.path.lexists(output):
        raise StageError(f"{output} already exists")
    header, files = read_manifest(stage_root)
    repo = stage_root / "repo"
    check_files(repo, files)
    check_commit(repo, files, header["commit"])
    if not (stage_root / KEY).is_file():
        raise StageError(f"{stage_root} has no {KEY}; stage-signed-repo.sh writes it")
    key = (stage_root / KEY).read_bytes()
    if key_fingerprint(key) != ARCHIVE_FINGERPRINT:
        raise StageError(f"{KEY} holds the key {key_fingerprint(key)}, not FileCat's archive key {ARCHIVE_FINGERPRINT}")
    key_text = base64.b64encode(key).decode("ascii")
    now = (now or datetime.now(timezone.utc)).astimezone(timezone.utc)
    comment = "The FileCat file manager, from its own signed repository"
    generated = {
        "flatpak/filecat.flatpakrepo": key_file("Flatpak Repo", [
            ("Title", "FileCat"), ("Url", REPOSITORY_URL), ("Homepage", SITE + "/"), ("Comment", comment),
            ("Description", comment), ("Icon", SITE + "/flatpak/filecat.png"), ("DefaultBranch", BRANCH), ("GPGKey", key_text)]),
        "flatpak/filecat.flatpakref": key_file("Flatpak Ref", [
            ("Title", "FileCat"), ("Name", APP_ID), ("Branch", BRANCH), ("Url", REPOSITORY_URL), ("SuggestRemoteName", "filecat"),
            ("Homepage", SITE + "/"), ("Comment", comment), ("Icon", SITE + "/flatpak/filecat.png"), ("RuntimeRepo", FLATHUB),
            ("IsRuntime", "false"), ("GPGKey", key_text)]),
        "flatpak/index.html": render_page(header["version"], now),
    }
    copies = {f"flatpak/repo/{path}": (repo / path, digest) for path, digest in files.items()}
    copies["flatpak/filecat.png"] = (ICON, file_digest(ICON))
    return header, write_site(output, copies, generated, now.strftime("%Y-%m-%dT%H:%M:%SZ"))


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    if len(args) != 2:
        print("usage: stage_site.py STAGE_ROOT OUTPUT", file=sys.stderr)
        return 64
    try:
        header, files = stage(Path(args[0]), Path(args[1]))
    except StageError as error:
        print(f"stage_site.py: {error}", file=sys.stderr)
        return 1
    print(f"Staged {len(files)} files of FileCat {header['version']}, commit {header['commit']}, in {Path(args[1]) / 'site' / 'flatpak'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
