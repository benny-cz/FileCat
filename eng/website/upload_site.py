#!/usr/bin/env python3
"""Publishes FileCat's generated website to its hosting over FTP with explicit TLS, then checks it over HTTPS.

    python -I eng/website/upload_site.py --site OUT                      the plan only (a dry run)
    python -I eng/website/upload_site.py --site OUT --publish --backup-dir DIR
        [--allow-update-files] [--allow-apt-files] [--allow-dnf-files] [--allow-flatpak-files]
        [--allow-release VERSION]...
        [--delete PATH]... [--indexnow-page PATH]...
    python -I eng/website/upload_site.py --site OUT --verify            the HTTPS checks only

OUT is build_site.py's output: OUT/site/ and OUT/site-manifest.json, which must agree byte for byte.

The connection: ftp.filecat.eu:21 as user filecat, AUTH TLS then PROT P, so data connections are encrypted too. The
server's self-signed certificate is pinned by the SHA-256 of its DER bytes, on the control connection and on every
data connection; any other certificate stops the run. The password comes from %USERPROFILE%\\.filecat-website-ftp.dpapi
(Read-Host -AsSecureString | ConvertFrom-SecureString | Set-Content -NoNewline), decrypted in memory with Windows
DPAPI; it is never printed, logged, stored or put on a command line. The server ends a session after about 194 data
connections (folder listings, reads and uploads), so before the next one a session that has used 150 is replaced by a
new one, opened the same way.

The plan lists each file as upload, replace or unchanged, and the remote files the site does not have (extra).
--publish uploads each file to a temporary name and renames it into place, .htaccess last; a replaced file's old
bytes are saved under --backup-dir first. A remote file is deleted only when --delete names it. Update metadata
and release files (/releases/VERSION/) are refused unless --allow-update-files or --allow-release VERSION allows
them, and the signed APT (/apt/), DNF (/fedora/) and Flatpak (/flatpak/) repositories unless --allow-apt-files,
--allow-dnf-files or --allow-flatpak-files does. Their packages, APT's by-hash indexes, DNF's metadata snapshots and
Flatpak's objects and deltas are never replaced, and each repository's entry point (APT's InRelease files, DNF's
mirror list, Flatpak's summary files) goes up after the files it lists. After a publish, every
uploaded file is fetched over HTTPS and compared by SHA-256, and the redirects and the HSTS header are checked. An
HTML upload requires a site build with a fresh --updated-at UTC timestamp in the visible page header; the
timestamp must advance from any existing page.
With a configured IndexNow key, a successful publish notifies Bing of changed pages in the live sitemap.
"""
from __future__ import annotations

import argparse
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
import ftplib
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import posixpath
import re
import secrets
import ssl
import sys
import time
from urllib.parse import urlsplit
import xml.etree.ElementTree as ET

HOST = "ftp.filecat.eu"
PORT = 21
USER = "filecat"
# SHA-256 of the DER certificate the hosting's FTP server presented on 2026-12-10 (self-signed).
PIN_SHA256 = "f7a59969d270fb3e5182d270416f3998185ddea7eeb79544e667196cec2cbb77"
# The web root: the login lands there ("230 OK. Current directory is /public_html", checked read-only 2026-12-10).
WEB_ROOT = "/public_html"
# The hosting's Pure-FTPd ends an FTPS session after about 194 data connections (measured 2026-12-21: each MLSD listing,
# RETR or STOR opens one; SIZE, RNFR/RNTO, MKD and DELE do not), however slowly they come; the next command fails with
# [WinError 10054]. FtpRemote replaces a session that has opened this many, safely short of that, before it opens more.
SESSION_DATA_LIMIT = 150
SITE = "https://www.filecat.eu"
PASSWORD_FILE = Path(os.environ.get("USERPROFILE", "")) / ".filecat-website-ftp.dpapi"
INDEXNOW_KEY_FILE = Path.home() / ".filecat-website-indexnow.key"
INDEXNOW_HOST = "www.bing.com"
COMPARE_LIMIT = 16 * 1024 * 1024
TEMP_PREFIX = "fc-upload-"
USER_AGENT = "filecat-website-check"
REDIRECT_CHECKS = (
    ("http://www.filecat.eu/", "https://www.filecat.eu/"),
    ("http://filecat.eu/", "https://www.filecat.eu/"),
    ("https://filecat.eu/", "https://www.filecat.eu/"),
    ("http://filecat.eu/releases/", "https://www.filecat.eu/releases/"),
    ("https://filecat.eu/security/", "https://www.filecat.eu/security/"),
    ("https://www.filecat.eu/index.html", "https://www.filecat.eu/"),
    ("https://www.filecat.eu/releases/index.html", "https://www.filecat.eu/releases/"),
)


class UploadError(Exception):
    """The run stops; the message says why."""


class PinError(UploadError):
    """The server presented a certificate other than the pinned one."""


# ------------------------------------------------------------------------------------------------- local site


@dataclass
class LocalFile:
    path: str
    source: Path
    size: int
    sha256: str


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def load_site(out: Path) -> tuple[dict, dict[str, LocalFile]]:
    """The generated site, checked against its manifest: no file missing, extra or changed since the build."""
    manifest_path = out / "site-manifest.json"
    root = out / "site"
    if not manifest_path.is_file() or not root.is_dir():
        raise UploadError(f"{out} is not build_site.py's output (site/ and site-manifest.json)")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("schema") != "filecat-website/1":
        raise UploadError(f"{manifest_path} is not a website manifest")
    listed = {item["path"]: item for item in manifest["files"]}
    on_disk = {p.relative_to(root).as_posix(): p for p in root.rglob("*") if p.is_file()}
    problems = [f"{p}: not in the manifest" for p in sorted(set(on_disk) - set(listed))]
    problems += [f"{p}: missing" for p in sorted(set(listed) - set(on_disk))]
    files = {}
    for path in sorted(set(listed) & set(on_disk)):
        item, source = listed[path], on_disk[path]
        size = source.stat().st_size
        digest = sha256_file(source)
        if size != item["bytes"] or digest != item["sha256"]:
            problems.append(f"{path}: changed since the build")
            continue
        if not path or path.startswith("/") or ".." in path.split("/"):
            problems.append(f"{path}: not a relative path")
            continue
        files[path] = LocalFile(path, source, size, digest)
    if problems:
        raise UploadError("the site folder does not match its manifest:\n  " + "\n  ".join(problems))
    return manifest, files


def release_of(path: str) -> str | None:
    match = re.match(r"^releases/([^/]+)/[^/]+$", path)
    return match.group(1) if match else None


SCOOP_BUCKET = "scoop/bucket.git/"
SCOOP_REFS = SCOOP_BUCKET + "info/refs"
MISE_VERSIONS = "mise/filecat-tui/versions.json"
MISE_MACOS_VERSIONS = "mise/filecat-tui/macos/versions.json"
# The Flatpak repository's files by content: hundreds for each release, and none ever changes under its name.
FLATPAK_STORE = ("flatpak/repo/objects/", "flatpak/repo/deltas/")


def gate_of(path: str) -> str | None:
    """Return the publication gate for release, update, APT, DNF and Flatpak files."""
    if path.startswith(("update/", "pad/", "mise/filecat-tui/", SCOOP_BUCKET)) or path in (
            "scoop/filecat.json", "nix/filecat-flake.tar.gz"):
        return "update"
    if path.startswith("apt/"):
        return "apt"
    if path.startswith("fedora/"):
        return "dnf"
    if path.startswith("flatpak/"):
        return "flatpak"
    version = release_of(path)
    return f"release:{version}" if version else None


def order_key(path: str):
    """Release downloads first, then pictures and styles, then pages (deepest first, home last), update files and
    .htaccess at the end, so that nothing links to a file that is not there yet. A repository's packages and
    metadata go before its entry points: APT's InRelease files, and DNF's mirror list, last of /fedora/, because it
    switches clients to the new snapshot. Flatpak's summary files switch clients too, each just after its signature;
    the page and the files that name the repository follow them."""
    if path == ".htaccess":
        return (9, 0, path)
    if path in (SCOOP_REFS, MISE_VERSIONS, MISE_MACOS_VERSIONS):
        return (8, 1, path)
    if path.startswith(SCOOP_BUCKET):
        return (1, 0, path)
    if path.startswith(("update/", "pad/")):
        return (8, 0, path)
    if path in ("scoop/filecat.json", "nix/filecat-flake.tar.gz"):
        return (4, 0, path)
    if path.startswith("apt/"):
        if path.startswith("apt/pool/") or "/by-hash/" in path:
            return (0, 0, path)
        if path.endswith(("/Release", "/Release.gpg")):
            return (6, 0, path)
        if path.endswith("/InRelease"):
            return (7, 0, path)
        if path == "apt/index.html":
            return (7, 1, path)
    if path.startswith("fedora/"):
        if path.startswith("fedora/pool/"):
            return (0, 0, path)
        if path.startswith("fedora/snapshots/"):
            if path.endswith("/repodata/repomd.xml.asc"):
                return (0, 2, path)
            if path.endswith("/repodata/repomd.xml"):
                return (0, 3, path)
            return (0, 1, path)
        if path == "fedora/mirrorlist":
            return (7, 3, path)
        return (7, 2, path)
    if path.startswith("flatpak/"):
        if path.startswith(FLATPAK_STORE):
            return (0, 0, path)
        if path.startswith("flatpak/repo/summaries/"):
            return (0, 2, path)
        if path.startswith("flatpak/repo/summary"):
            return (7, 4 if path.endswith(".sig") else 5, path)
        if path.startswith("flatpak/repo/"):
            return (0, 1, path)
        return (7, 7 if path.endswith(".html") else 6, path)
    if release_of(path) and not path.endswith("/index.html"):
        return (0, 0, path)
    if path.endswith(".html"):
        return (5, -path.count("/"), path)
    return (1, 0, path)


# ---------------------------------------------------------------------------------------------------- the remote


def check_pin(sock, where: str, pin: str = PIN_SHA256) -> str:
    der = sock.getpeercert(binary_form=True)
    if not der:
        raise PinError(f"{where}: the server presented no certificate; stopping")
    got = hashlib.sha256(der).hexdigest()
    if got != pin:
        raise PinError(f"{where}: the server's certificate SHA-256 is {got}, not the pinned {pin}; stopping")
    return got


class PinnedFTP(ftplib.FTP_TLS):
    """FTP_TLS that accepts only the pinned certificate, on the control and on every data connection, and counts its
    data connections, so that FtpRemote can start a new session before the server's limit."""

    pin = PIN_SHA256
    data_connections = 0

    def auth(self):
        reply = super().auth()
        check_pin(self.sock, "control connection", self.pin)
        return reply

    def ntransfercmd(self, cmd, rest=None):
        if not self._prot_p:
            raise UploadError("refusing a data connection without PROT P")
        self.data_connections += 1  # counted when tried, so one that fails still counts
        conn, size = ftplib.FTP.ntransfercmd(self, cmd, rest)
        try:
            conn = self.context.wrap_socket(conn, server_hostname=self.host, session=self.sock.session)
            check_pin(conn, "data connection", self.pin)
        except BaseException:
            conn.close()
            raise
        return conn, size


def read_password(path: Path = PASSWORD_FILE) -> str:
    """The FTP password from the owner's DPAPI file, decrypted in memory for the current Windows user."""
    if not path.is_file():
        raise UploadError(f"the password file {path} does not exist yet: the owner writes it with "
                          "Read-Host -AsSecureString | ConvertFrom-SecureString | Set-Content -NoNewline; stopping")
    if os.name != "nt":
        raise UploadError("the password file is a Windows DPAPI blob: publish from Windows")
    import ctypes
    import ctypes.wintypes as wt

    class Blob(ctypes.Structure):
        _fields_ = [("cbData", wt.DWORD), ("pbData", ctypes.POINTER(ctypes.c_char))]

    try:
        data = bytes.fromhex(path.read_text(encoding="ascii").strip())
    except ValueError:
        raise UploadError(f"{path} is not the hex text that ConvertFrom-SecureString writes") from None
    buffer = ctypes.create_string_buffer(data, len(data))
    blob_in = Blob(len(data), ctypes.cast(buffer, ctypes.POINTER(ctypes.c_char)))
    blob_out = Blob()
    crypt32 = ctypes.windll.crypt32
    kernel32 = ctypes.windll.kernel32
    kernel32.LocalFree.argtypes = [ctypes.c_void_p]
    if not crypt32.CryptUnprotectData(ctypes.byref(blob_in), None, None, None, None, 0, ctypes.byref(blob_out)):
        raise UploadError(f"Windows could not decrypt {path} for this user")
    try:
        text = ctypes.string_at(blob_out.pbData, blob_out.cbData).decode("utf-16-le")
    finally:
        kernel32.LocalFree(ctypes.cast(blob_out.pbData, ctypes.c_void_p))
    if not text:
        raise UploadError(f"{path} holds an empty password")
    return text


def open_session(password_file: Path = PASSWORD_FILE, timeout: float = 120) -> PinnedFTP:
    """A new FTPS session in the web root: the pinned certificate, AUTH TLS, a login with the password read from its
    DPAPI file now, then PROT P."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE  # the pin replaces chain checking; check_pin runs on every connection
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    ftp = PinnedFTP(context=context, timeout=timeout)
    ftp.connect(HOST, PORT)
    ftp.auth()
    password = read_password(password_file)
    try:
        ftp.login(USER, password)
    finally:
        del password
    ftp.prot_p()
    where = ftp.pwd()
    if where != WEB_ROOT:
        ftp.quit()
        raise UploadError(f"the login landed in {where!r}, not the recorded web root {WEB_ROOT!r}; stopping")
    return ftp


def end_session(ftp: ftplib.FTP):
    """QUIT politely, else just close the connection; a session that is closed already is left alone."""
    if ftp.sock is None:
        return
    try:
        ftp.quit()
    except ftplib.all_errors:
        ftp.close()


class FtpRemote:
    """The web root over FTPS. Paths are relative to WEB_ROOT, with '/' separators.

    With new_session (connect() gives one), a session that has opened SESSION_DATA_LIMIT data connections is ended
    before the next folder listing, read or upload, which goes on in a new session; paths are absolute, so the new
    session needs nothing from the old one. Control commands (size, rename, mkdir, delete) never change the session."""

    def __init__(self, ftp: ftplib.FTP, root: str = WEB_ROOT, *, new_session=None, log=print):
        self.ftp = ftp
        self.root = root
        self.new_session = new_session
        self.sessions = 1
        self.log = log

    @classmethod
    def connect(cls, password_file: Path = PASSWORD_FILE, timeout: float = 120) -> "FtpRemote":
        remote = cls(open_session(password_file, timeout), new_session=lambda: open_session(password_file, timeout))
        remote.tls = f"{remote.ftp.sock.version()}, certificate pin checked"
        return remote

    def abs(self, rel: str) -> str:
        return self.root + "/" + rel if rel else self.root

    def _renew_if_due(self):
        """Before an operation that opens a data connection: a session that has opened SESSION_DATA_LIMIT of them is
        ended, and a new one takes its place."""
        if self.new_session is None or self.ftp.data_connections < SESSION_DATA_LIMIT:
            return
        end_session(self.ftp)
        self.ftp = self.new_session()
        self.sessions += 1
        self.log(f"  (new FTPS session {self.sessions} before the server's limit)")

    def tree(self) -> tuple[dict[str, int], set[str], list[str]]:
        files: dict[str, int] = {}
        dirs: set[str] = set()
        other: list[str] = []
        pending = [""]
        while pending:
            rel = pending.pop()
            self._renew_if_due()
            for name, facts in self.ftp.mlsd(self.abs(rel), facts=["type", "size"]):
                kind = facts.get("type", "").lower()
                if name in (".", "..") or kind in ("cdir", "pdir"):
                    continue
                child = f"{rel}/{name}" if rel else name
                if kind == "dir":
                    dirs.add(child)
                    pending.append(child)
                elif kind == "file":
                    files[child] = int(facts.get("size", -1))
                else:
                    other.append(child)
        return files, dirs, other

    def size(self, rel: str) -> int | None:
        try:
            self.ftp.voidcmd("TYPE I")
            return self.ftp.size(self.abs(rel))
        except ftplib.error_perm:
            return None

    def read(self, rel: str) -> bytes:
        self._renew_if_due()
        buffer = io.BytesIO()
        self.ftp.retrbinary(f"RETR {self.abs(rel)}", buffer.write, blocksize=1 << 20)
        return buffer.getvalue()

    def store(self, rel: str, source: Path):
        self._renew_if_due()
        with open(source, "rb") as stream:
            self.ftp.storbinary(f"STOR {self.abs(rel)}", stream, blocksize=1 << 20)

    def rename(self, old: str, new: str):
        self.ftp.rename(self.abs(old), self.abs(new))

    def mkdir(self, rel: str):
        self.ftp.mkd(self.abs(rel))

    def delete(self, rel: str):
        self.ftp.delete(self.abs(rel))

    def close(self):
        end_session(self.ftp)


# -------------------------------------------------------------------------------------------------------- the plan


@dataclass
class Plan:
    upload: list[str] = field(default_factory=list)
    replace: list[str] = field(default_factory=list)
    unchanged: list[str] = field(default_factory=list)
    unchanged_by_size: list[str] = field(default_factory=list)
    extra: list[str] = field(default_factory=list)
    delete: list[str] = field(default_factory=list)
    mkdirs: list[str] = field(default_factory=list)
    refused: list[str] = field(default_factory=list)
    remote_sizes: dict[str, int] = field(default_factory=dict)
    notes: list[str] = field(default_factory=list)

    @property
    def changes(self) -> list[str]:
        return sorted(self.upload + self.replace, key=order_key)


def make_plan(local: dict[str, LocalFile], remote, allow_update: bool = False, allow_releases: set[str] = frozenset(),
              delete: list[str] = (), *, allow_apt: bool = False, allow_dnf: bool = False, allow_flatpak: bool = False) -> Plan:
    plan = Plan()
    files, dirs, other = remote.tree()
    for path in other:
        plan.notes.append(f"{path}: neither a file nor a folder on the server (left alone)")
    for path in sorted(local, key=order_key):
        item = local[path]
        size = files.get(path)
        if size is None:
            size = remote.size(path)  # a listing can hide dot files such as .htaccess
        if size is None:
            plan.upload.append(path)
            continue
        plan.remote_sizes[path] = size
        if size != item.size:
            plan.replace.append(path)
        elif size <= COMPARE_LIMIT and not path.startswith(FLATPAK_STORE):
            same = hashlib.sha256(remote.read(path)).hexdigest() == item.sha256
            (plan.unchanged if same else plan.replace).append(path)
        else:
            plan.unchanged_by_size.append(path)
    plan.extra = sorted(p for p in files if p not in local)
    if SCOOP_REFS in plan.replace:
        tip = re.fullmatch(rb"([0-9a-f]{40})\trefs/heads/main\n", remote.read(SCOOP_REFS))
        if tip is None:
            plan.refused.append(f"{SCOOP_REFS}: unexpected published Git reference")
        else:
            commit = tip[1].decode("ascii")
            if f"{SCOOP_BUCKET}objects/{commit[:2]}/{commit[2:]}" not in local:
                plan.refused.append(f"{SCOOP_REFS}: would replace the published bucket history; "
                                    "include all previously published Scoop releases in the build")
    for path in (MISE_VERSIONS, MISE_MACOS_VERSIONS):
        if path not in plan.replace:
            continue
        try:
            previous = json.loads(remote.read(path))["releases"]
            upcoming = json.loads(local[path].source.read_bytes())["releases"]
        except (ValueError, KeyError, TypeError) as error:
            raise UploadError(f"{path}: cannot validate the version history") from error
        if not isinstance(previous, list) or not isinstance(upcoming, list) or upcoming[:len(previous)] != previous:
            plan.refused.append(f"{path}: would replace the published version history; "
                                "include all previously published mise releases in the build")
    for path in plan.changes:
        gate = gate_of(path)
        if gate == "update" and not allow_update:
            plan.refused.append(f"{path}: an update file; publishing those needs --allow-update-files")
        elif gate == "apt" and not allow_apt:
            plan.refused.append(f"{path}: an APT file; publishing those needs --allow-apt-files")
        elif gate == "apt" and path in plan.replace and (path.startswith("apt/pool/") or "/by-hash/" in path):
            plan.refused.append(f"{path}: an immutable APT package or by-hash index")
        elif gate == "dnf" and not allow_dnf:
            plan.refused.append(f"{path}: a DNF file; publishing those needs --allow-dnf-files")
        elif gate == "dnf" and path in plan.replace and path.startswith(("fedora/pool/", "fedora/snapshots/")):
            plan.refused.append(f"{path}: an immutable DNF package or metadata snapshot file")
        elif gate == "flatpak" and not allow_flatpak:
            plan.refused.append(f"{path}: a Flatpak file; publishing those needs --allow-flatpak-files")
        elif gate == "flatpak" and path in plan.replace and path.startswith(FLATPAK_STORE):
            plan.refused.append(f"{path}: an immutable Flatpak object or delta; was the stage root of the last release used?")
        elif path in plan.replace and re.fullmatch(r"nix/\d+\.\d+\.\d+/filecat-flake\.tar\.gz", path):
            plan.refused.append(f"{path}: an immutable versioned Nix flake")
        elif gate and gate.startswith("release:") and gate[len("release:"):] not in allow_releases:
            version = gate[len("release:"):]
            plan.refused.append(f"{path}: a file of release {version}; publishing it needs --allow-release {version}")
    for path in delete:
        path = path.strip("/")
        if path in local:
            plan.refused.append(f"--delete {path}: the site has that file")
        elif path not in files:
            plan.refused.append(f"--delete {path}: the server has no such file")
        else:
            plan.delete.append(path)
    needed = set()
    for path in plan.upload:
        parent = posixpath.dirname(path)
        while parent and parent not in dirs:
            needed.add(parent)
            parent = posixpath.dirname(parent)
    plan.mkdirs = sorted(needed, key=lambda d: (d.count("/"), d))
    return plan


def describe(plan: Plan, local: dict[str, LocalFile]) -> str:
    lines = []
    width = max([len(p) for p in local] + [len(p) for p in plan.extra] + [10])
    for verb, paths in (("upload", plan.upload), ("replace", plan.replace), ("unchanged", plan.unchanged),
                        ("same size", plan.unchanged_by_size)):
        for path in sorted(paths, key=order_key):
            detail = f"{local[path].size:>12,} bytes"
            if path in plan.remote_sizes:
                detail += f"  (server: {plan.remote_sizes[path]:,} bytes)"
            lines.append(f"  {verb:<10} {path:<{width}}  {detail}")
    for path in plan.mkdirs:
        lines.append(f"  {'mkdir':<10} {path}/")
    for path in plan.extra:
        verb = "delete" if path in plan.delete else "extra"
        note = "named by --delete" if path in plan.delete else "kept; only --delete removes it"
        lines.append(f"  {verb:<10} {path:<{width}}  ({note})")
    for note in plan.notes:
        lines.append(f"  note       {note}")
    for refusal in plan.refused:
        lines.append(f"  REFUSED    {refusal}")
    counts = (f"{len(plan.upload)} upload, {len(plan.replace)} replace, "
              f"{len(plan.unchanged) + len(plan.unchanged_by_size)} unchanged, {len(plan.extra)} extra on the server, "
              f"{len(plan.delete)} delete")
    return "\n".join(lines + [f"  ({counts})"])


def require_fresh_page_headers(manifest: dict, local: dict[str, LocalFile], plan: Plan, remote,
                               now: datetime | None = None):
    """An HTML upload must carry a newly built, visible UTC update time in its top header."""
    pages = [path for path in plan.changes if path.endswith(".html")]
    if not pages:
        return
    stamp = manifest.get("page_updated_at")
    if not isinstance(stamp, str) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z", stamp):
        raise UploadError("HTML publication needs a fresh --updated-at UTC site build")
    try:
        at = datetime.strptime(stamp, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError as error:
        raise UploadError("the page update time is invalid") from error
    now = now or datetime.now(timezone.utc)
    if at > now + timedelta(minutes=5) or now - at > timedelta(hours=6):
        raise UploadError("the page update time is stale or in the future; rebuild before publishing")
    marker = f'<time class="site-updated" datetime="{stamp}">Updated '
    for path in pages:
        if marker not in local[path].source.read_text(encoding="utf-8"):
            raise UploadError(f"{path}: the visible page update time is missing")
        if path in plan.replace:
            previous = remote.read(path).decode("utf-8", errors="replace")
            found = re.search(r'<time class="site-updated" datetime="([^\"]+)">', previous)
            if found and found.group(1) >= stamp:
                raise UploadError(f"{path}: its update time must advance before another upload")


# ----------------------------------------------------------------------------------------------------- publishing


def upload_file(remote, item: LocalFile, log=print):
    directory = posixpath.dirname(item.path)
    temp_name = f"{TEMP_PREFIX}{secrets.token_hex(8)}.part"
    temp = f"{directory}/{temp_name}" if directory else temp_name
    remote.store(temp, item.source)
    try:
        size = remote.size(temp)
        if size != item.size:
            raise UploadError(f"{item.path}: the server holds {size} bytes of the upload, not {item.size}")
        remote.rename(temp, item.path)
    except BaseException:
        try:
            remote.delete(temp)  # the run's own temporary file
        except (OSError, ftplib.Error):
            log(f"  could not remove the temporary {temp}; remove it by hand")
        raise
    log(f"  published  {item.path}")


def publish(remote, plan: Plan, local: dict[str, LocalFile], backup_dir: Path | None,
            check_home=None, check_counter=None, cutover_receipt: Path | None = None, log=print):
    if plan.refused:
        raise UploadError("the plan has refusals; nothing was changed")
    if plan.replace and backup_dir is None:
        raise UploadError("the plan replaces files: give --backup-dir to keep their old bytes")
    stamp = time.strftime("%Y%m%dT%H%M%SZ", time.gmtime())
    previous_htaccess = None
    for path in plan.replace:
        old = remote.read(path)
        target = backup_dir / stamp / Path(*path.split("/"))
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(old)
        if path == ".htaccess":
            previous_htaccess = target
        log(f"  saved      {path} ({len(old):,} bytes) to {target}")
    for directory in plan.mkdirs:
        remote.mkdir(directory)
        log(f"  mkdir      {directory}/")
    cutover_recorded = False
    for path in plan.changes:
        if path == ".htaccess":
            continue
        if path.endswith(".html") and cutover_receipt is not None and not cutover_recorded:
            at = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            cutover_receipt.write_text(at + "\n", encoding="ascii")
            log(f"  live counter cutover before first page change: {at} ({cutover_receipt})")
            cutover_recorded = True
        upload_file(remote, local[path], log)
        if path == "download/counter.php" and check_counter is not None:
            problem = check_counter()
            if problem:
                raise UploadError(f"counter preflight failed before changing public pages: {problem}")
    for path in plan.delete:
        remote.delete(path)
        log(f"  deleted    {path}")
    if ".htaccess" in plan.changes:
        upload_file(remote, local[".htaccess"], log)
        if check_home is not None:
            problem = check_home()
            if problem:
                log(f"  .htaccess broke the site ({problem}); undoing it")
                rejected = f".htaccess-rejected-{stamp}"
                remote.rename(".htaccess", rejected)
                if previous_htaccess is not None:
                    upload_file(remote, LocalFile(".htaccess", previous_htaccess, previous_htaccess.stat().st_size,
                                                  sha256_file(previous_htaccess)), log)
                raise UploadError(f"the new .htaccess made https://www.filecat.eu/ answer {problem}; it was renamed "
                                  f"to {rejected} and the site runs without it" +
                                  (" (the previous .htaccess is back)" if previous_htaccess else ""))


# ------------------------------------------------------------------------------------------------- HTTPS checking


def http_get(url: str, timeout: float = 60, max_bytes: int | None = None) -> tuple[int, dict, bytes]:
    """One request, no redirects followed; header names in lower case."""
    parts = urlsplit(url)
    if parts.scheme == "https":
        conn = http.client.HTTPSConnection(parts.hostname, parts.port or 443, timeout=timeout,
                                           context=ssl.create_default_context())
    else:
        conn = http.client.HTTPConnection(parts.hostname, parts.port or 80, timeout=timeout)
    try:
        target = (parts.path or "/") + ("?" + parts.query if parts.query else "")
        conn.request("GET", target, headers={"User-Agent": USER_AGENT, "Accept-Encoding": "identity"})
        response = conn.getresponse()
        headers = {}
        for name, value in response.getheaders():
            headers.setdefault(name.lower(), []).append(value)
        body = response.read() if max_bytes is None else response.read(max_bytes)
        return response.status, headers, body
    finally:
        conn.close()


def url_for(path: str) -> str:
    if path == "index.html":
        return SITE + "/"
    if path.endswith("/index.html"):
        return f"{SITE}/{path[:-len('index.html')]}"
    return f"{SITE}/{path}"


def post_indexnow(payload: dict) -> int:
    conn = http.client.HTTPSConnection(INDEXNOW_HOST, timeout=30, context=ssl.create_default_context())
    try:
        conn.request("POST", "/indexnow", body=json.dumps(payload).encode("utf-8"),
                     headers={"Content-Type": "application/json; charset=utf-8", "User-Agent": USER_AGENT})
        with conn.getresponse() as response:
            return response.status
    finally:
        conn.close()


def notify_indexnow(paths: list[str], requested: list[str], key_file: Path, get=http_get, post=post_indexnow,
                    log=print):
    """Notify Bing about verified HTML pages that appear in the site's live sitemap."""
    candidates = sorted({url_for(path) for path in paths if path.endswith(".html")})
    if not candidates:
        return
    try:
        key = key_file.read_text(encoding="ascii").strip()
    except FileNotFoundError:
        if requested:
            raise UploadError("IndexNow is not configured on this publishing machine") from None
        log("  IndexNow: no local key configured; no notification sent")
        return
    except (OSError, UnicodeError) as error:
        raise UploadError("IndexNow could not read the local verification key") from error
    if not re.fullmatch(r"[a-zA-Z0-9-]{8,128}", key):
        raise UploadError("IndexNow verification key has an invalid format")

    try:
        status, _, sitemap = get(f"{SITE}/sitemap.xml", timeout=30, max_bytes=1 << 20)
        if status != 200:
            raise UploadError(f"IndexNow could not read the live sitemap (HTTP {status})")
        root = ET.fromstring(sitemap)
        if root.tag != "{http://www.sitemaps.org/schemas/sitemap/0.9}urlset":
            raise UploadError("IndexNow expected a sitemap URL set")
        listed = {entry.text for entry in root.findall("{*}url/{*}loc")}
        missing = sorted({url_for(path) for path in requested} - listed)
        if missing:
            raise UploadError("IndexNow requested pages are absent from the live sitemap: " + ", ".join(missing))
        urls = [url for url in candidates if url in listed]
        if not urls:
            log("  IndexNow: no changed pages in the live sitemap")
            return
        status, _, body = get(f"{SITE}/{key}.txt", timeout=30, max_bytes=256)
        if status != 200 or body.strip() != key.encode("ascii"):
            raise UploadError(f"IndexNow could not verify the public key file (HTTP {status})")
        for offset in range(0, len(urls), 10_000):
            batch = urls[offset:offset + 10_000]
            log("  IndexNow submitting to Bing: " + ", ".join(batch))
            status = post({"host": urlsplit(SITE).hostname, "key": key, "urlList": batch})
            if status not in (200, 202):
                raise UploadError(f"Bing IndexNow rejected the notification (HTTP {status})")
            outcome = "received" if status == 200 else "received; Bing key validation pending"
            log(f"  Bing IndexNow HTTP {status}: {outcome} ({len(batch)} URL(s))")
    except ET.ParseError as error:
        raise UploadError("IndexNow could not parse the live sitemap") from error
    except (OSError, http.client.HTTPException) as error:
        raise UploadError(f"IndexNow network error ({type(error).__name__})") from error


def home_problem(get=http_get) -> str | None:
    try:
        status, headers, _ = get(SITE + "/")
    except (OSError, http.client.HTTPException) as error:
        return f"no answer ({error})"
    if status != 200:
        location = headers.get("location", [""])[0]
        return f"status {status}" + (f" to {location}" if location else "")
    return None


def verify(local: dict[str, LocalFile], paths: list[str], get=http_get, log=print, remote=None,
           check_live_redirect: bool = False) -> list[str]:
    problems = []
    for path in sorted(paths, key=order_key):
        if path == ".htaccess":
            continue
        item = local[path]
        if path.endswith(".php"):
            if remote is None:
                problems.append(f"{path}: FTPS source verification needs a remote connection")
                continue
            try:
                digest = hashlib.sha256(remote.read(path)).hexdigest()
            except (OSError, ftplib.Error) as error:
                problems.append(f"{path}: cannot read PHP source over FTPS ({error})")
                continue
            if digest != item.sha256:
                problems.append(f"{path}: FTPS source SHA-256 {digest}, expected {item.sha256}")
            else:
                log(f"  FTPS SHA-256 matches  {path}")
            continue
        url = url_for(path)
        try:
            status, _, body = get(url)
        except (OSError, http.client.HTTPException) as error:
            problems.append(f"{url}: no answer ({error})")
            continue
        digest = hashlib.sha256(body).hexdigest()
        if status != 200:
            problems.append(f"{url}: status {status}")
        elif digest != item.sha256:
            problems.append(f"{url}: SHA-256 {digest}, the site's file has {item.sha256}")
        else:
            log(f"  200  SHA-256 matches  {url}")
    if "download/counter.php" in local:
        url = SITE + "/download/counter.php"
        source = local["download/counter.php"].source.read_text(encoding="utf-8")
        destinations = dict(re.findall(r"^\s*'([0-9a-f]{24})' => '(/releases/[^']+)',", source, re.MULTILINE))
        try:
            status, headers, body = get(url)
            counts = json.loads(body) if status == 200 else None
            if status != 200 or not isinstance(counts, dict) or any(
                    not re.fullmatch(r"[0-9a-f]{24}", key) or type(value) is not int or value < 0
                    for key, value in counts.items()) or set(counts) != set(destinations):
                problems.append(f"{url}: count read is unavailable or malformed (status {status})")
            else:
                log(f"  200  valid live count JSON  {url}")
            bad_status, _, _ = get(url + "?id=not-allowed")
            if bad_status != 404:
                problems.append(f"{url}: unknown ID answered {bad_status}, expected 404")
            if check_live_redirect:
                check_id, destination = next((id_, path) for id_, path in destinations.items()
                                             if path.endswith("/SHA256SUMS"))
                start_status, start_headers, _ = get(url + "?id=" + check_id)
                if start_status != 302 or start_headers.get("location") != [destination]:
                    problems.append(f"{url}: test download did not redirect to its fixed static file")
                else:
                    log(f"  302  test download -> {destination} (one count added)")
        except (OSError, http.client.HTTPException, ValueError, TypeError) as error:
            problems.append(f"{url}: live counter check failed ({error})")
    for start, expected in REDIRECT_CHECKS:
        try:
            status, headers, _ = get(start)
        except (OSError, http.client.HTTPException) as error:
            problems.append(f"{start}: no answer ({error})")
            continue
        location = headers.get("location", [""])[0]
        if status != 301 or location != expected:
            problems.append(f"{start}: {status} to {location!r}, expected 301 to {expected}")
        else:
            log(f"  301  {start} -> {location}")
        if start.startswith("http:") and "strict-transport-security" in headers:
            problems.append(f"{start}: sends HSTS over plain HTTP")
    try:
        status, headers, _ = get(SITE + "/")
        hsts = headers.get("strict-transport-security", [])
        if status != 200:
            problems.append(f"{SITE}/: status {status}")
        if hsts != ["max-age=31536000"]:
            problems.append(f"{SITE}/: Strict-Transport-Security is {hsts}, expected ['max-age=31536000']")
        else:
            log(f"  200  {SITE}/ with Strict-Transport-Security: max-age=31536000")
        for name, expected in (("x-content-type-options", "nosniff"), ("referrer-policy", "no-referrer")):
            if headers.get(name) != [expected]:
                problems.append(f"{SITE}/: {name} is {headers.get(name)}, expected {expected}")
        csp = headers.get("content-security-policy", [])
        if len(csp) != 1 or "default-src 'self'" not in csp[0]:
            problems.append(f"{SITE}/: Content-Security-Policy is {csp}")
    except (OSError, http.client.HTTPException) as error:
        problems.append(f"{SITE}/: no answer ({error})")
    folders = sorted({posixpath.dirname(p) for p in local if "/" in p and not (posixpath.dirname(p) + "/index.html")
                      in local})
    for folder in folders[:3]:
        url = f"{SITE}/{folder}/"
        try:
            status, _, body = get(url, max_bytes=65536)
        except (OSError, http.client.HTTPException) as error:
            problems.append(f"{url}: no answer ({error})")
            continue
        if status == 200:
            problems.append(f"{url}: answers 200; directory listings must be off")
        else:
            log(f"  {status}  {url} (no listing)")
    return problems


# ----------------------------------------------------------------------------------------------------------- main


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--site", required=True, type=Path, help="build_site.py's output folder")
    parser.add_argument("--publish", action="store_true", help="upload; without it the run only prints the plan")
    parser.add_argument("--verify", action="store_true", help="only fetch every file over HTTPS and check it")
    parser.add_argument("--backup-dir", type=Path, help="where replaced files' old bytes are saved first")
    parser.add_argument("--allow-update-files", action="store_true",
                        help="allow uploading the update feeds, PAD, Scoop and mise metadata, and stable Nix flake")
    parser.add_argument("--allow-apt-files", action="store_true", help="allow uploading the signed /apt/ snapshot")
    parser.add_argument("--allow-dnf-files", action="store_true",
                        help="allow uploading the signed /fedora/ DNF repository")
    parser.add_argument("--allow-flatpak-files", action="store_true",
                        help="allow uploading the signed /flatpak/ repository")
    parser.add_argument("--allow-release", action="append", default=[], metavar="VERSION",
                        help="allow uploading /releases/VERSION/")
    parser.add_argument("--delete", action="append", default=[], metavar="PATH",
                        help="delete this extra remote file (relative to the web root)")
    parser.add_argument("--indexnow-page", action="append", default=[], metavar="PATH",
                        help="also notify Bing about this verified HTML path in the site manifest, even if unchanged")
    args = parser.parse_args(argv)
    if args.indexnow_page and (not args.publish or args.verify):
        parser.error("--indexnow-page requires --publish")
    try:
        manifest, local = load_site(args.site)
        if any(path not in local or not path.endswith(".html") for path in args.indexnow_page):
            raise UploadError("--indexnow-page must be an HTML file in the site manifest")
        print(f"Site: {args.site / 'site'}: {len(local)} files; releases {manifest.get('releases') or 'none'}; "
              f"update files {manifest.get('update_files') or 'none'}")
        if args.verify:
            remote = FtpRemote.connect() if "download/counter.php" in local else None
            try:
                problems = verify(local, list(local), remote=remote)
            finally:
                if remote is not None:
                    remote.close()
            for problem in problems:
                print(f"  PROBLEM    {problem}")
            return 1 if problems else 0
        remote = FtpRemote.connect()
        try:
            print(f"Server: ftps://{HOST}{WEB_ROOT} as {USER} ({remote.tls})")
            plan = make_plan(local, remote, args.allow_update_files, set(args.allow_release), args.delete,
                             allow_apt=args.allow_apt_files, allow_dnf=args.allow_dnf_files,
                             allow_flatpak=args.allow_flatpak_files)
            print("Plan:")
            print(describe(plan, local))
            if not args.publish:
                print("Dry run: nothing was changed. --publish uploads." if not plan.refused else
                      "Dry run: the plan has refusals, so --publish would change nothing.")
                return 1 if plan.refused else 0
            changed = plan.changes
            require_fresh_page_headers(manifest, local, plan, remote)
            receipt = (args.site / f"live-counts-cutover-{datetime.now(timezone.utc):%Y%m%dT%H%M%SZ}.txt"
                       if "download/counter.php" in changed and any(p.endswith(".html") for p in changed) else None)
            publish(remote, plan, local, args.backup_dir, check_home=home_problem,
                    check_counter=lambda: next(iter(verify(local, [], log=lambda *_: None)), None),
                    cutover_receipt=receipt)
            print("Checking over HTTPS and FTPS:")
            verified_paths = sorted(set(changed) | set(args.indexnow_page))
            problems = verify(local, verified_paths, remote=remote,
                              check_live_redirect="download/counter.php" in changed)
        finally:
            remote.close()
        for problem in problems:
            print(f"  PROBLEM    {problem}")
        if not problems:
            try:
                notify_indexnow(verified_paths, args.indexnow_page, INDEXNOW_KEY_FILE)
            except UploadError as error:
                raise UploadError(f"site publish verified, but IndexNow notification failed: {error}") from error
        return 1 if problems else 0
    except UploadError as error:
        print(f"upload_site: {error}", file=sys.stderr)
        return 2
    except ftplib.all_errors as error:
        print(f"upload_site: FTP error: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
