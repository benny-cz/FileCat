#!/usr/bin/env python3
"""Builds FileCat's static website, https://www.filecat.eu, from the repository and its releases' folders.

    python -I eng/website/build_site.py --out OUT --updated-at YYYY-MM-DDTHH:MM:SSZ
                                         [--release VERSION=FOLDER]... [--update-files VERSION]
                                         [--without PAGE]... [--download-counts SNAPSHOT] [--repo ROOT]
    python -I eng/website/build_site.py --pack-sources REF --version VERSION --out OUT [--repo ROOT]

OUT must not exist or must be empty. A site build writes OUT/site/, the web root that upload_site.py publishes, and
OUT/site-manifest.json, which lists every file of OUT/site/ with its size and SHA-256. The same inputs give the same
bytes. --updated-at supplies one explicit UTC time for the small visible header of every page; the uploader
requires a fresh time before an HTML upload.

Pages: / (eng/website/content/home.md), /releases/, one /releases/VERSION/ per --release, /download/, /privacy/ and
/security/ (docs/DOWNLOAD.md, docs/PRIVACY.md, SECURITY.md). --without PAGE leaves one of the last three out; links
to it then become plain text. A release's FOLDER holds exactly the files its three manifests
(FileCat-VERSION-{windows,linux,macos}-assets.json) list, and the manifests; its page also gets the packed sources,
made from tag vVERSION, and SHA256SUMS. --update-files VERSION also writes /update/v1/stable.json and preview.json
(docs/UPDATE_CHANNEL.md): publishing those is the owner's decision.

--pack-sources writes only the two source archives, from any commit, to check that they build.
"""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from datetime import date, datetime, timezone
import gzip
import hashlib
import html
from html.parser import HTMLParser
import io
import json
import os
from pathlib import Path, PurePosixPath
import posixpath
import re
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
from urllib.parse import urlsplit
import zipfile

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
import sitemarkdown as md  # noqa: E402
import download_counts as dc  # noqa: E402

SITE_HOST = "www.filecat.eu"
SITE_ORIGIN = "https://www.filecat.eu"
CONTENT = HERE / "content"
DOC_PAGES = {"docs/DOWNLOAD.md": "download", "docs/PRIVACY.md": "privacy", "SECURITY.md": "security"}
PAGE_TITLES = {"download": "Download", "privacy": "Privacy", "security": "Security"}
PLATFORMS = ("windows", "linux", "macos")
PLATFORM_NAMES = {"windows": "Windows", "linux": "Linux", "macos": "macOS"}
VERSION_RE = re.compile(r"^[0-9]{1,9}(\.[0-9]{1,9}){1,3}(-[0-9A-Za-z][0-9A-Za-z.-]{0,63})?$")
FILE_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._+~-]{0,199}$")
HEX40_RE = re.compile(r"^[0-9a-f]{40}$")
HEX64_RE = re.compile(r"^[0-9a-f]{64}$")
EMAIL_RE = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+")
FORBIDDEN_HOSTS = ("github.com", "githubusercontent.com", "github.io", "gitlab.com")
MARKER_RE = re.compile(r"<!--\s*WORKER", re.IGNORECASE)
PLACEHOLDER_RE = re.compile(r"\[\[[^\]\n]*\]\]")
CONTACT_PAGES = ("index.html", "privacy/index.html", "security/index.html")
TEXT_SUFFIXES = (".html", ".css", ".json", ".txt", ".js", ".php", ".htaccess")
MONTHS = ("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec")


def utc_stamp(value: str) -> datetime:
    """An explicit UTC input keeps the built bytes reproducible and the displayed time unambiguous."""
    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z", value):
        raise argparse.ArgumentTypeError("use YYYY-MM-DDTHH:MM:SSZ in UTC")
    try:
        return datetime.strptime(value, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError as error:
        raise argparse.ArgumentTypeError(str(error)) from error

# The packed sources: a selection from the tag's tree (the owner, 2026-12-10: sources and the files around them that
# a build needs, not docs/ and not the development notes).
SOURCE_DIRS = ("src/", "licenses/", "eng/")
SOURCE_LEFT_OUT_DIRS = ("eng/validation/", "eng/ci/")
SOURCE_TOP_FILES = ("LICENSE", "THIRD-PARTY-NOTICES.md", "README.md", "SECURITY.md", "Directory.Build.props",
                    "Directory.Build.targets", "Directory.Packages.props", "global.json", "NuGet.Config",
                    "FileCat.slnx", ".editorconfig")
SOURCE_MD_KEPT_UNDER = ("licenses/", "eng/TerminalNotices/", "src/ThirdParty/")
# Left-out files that a build needs (found by building from the extracted archives, 2026-12-10): on Windows the desktop
# app's build runs eng/Build-PrivilegedBootstrap.ps1, which loads these two helpers.
SOURCE_NEEDED_FILES = ("eng/validation/Remove-BootstrapTemporary.ps1", "eng/validation/Stop-BootstrapCompiler.ps1")


class BuildError(Exception):
    """The site cannot be built as asked; nothing in the output may be published."""


# ------------------------------------------------------------------------------------------------------------ git


def git(repo: Path, *args: str, binary: bool = False, env: dict | None = None) -> str | bytes:
    full_env = dict(os.environ)
    full_env["GIT_TERMINAL_PROMPT"] = "0"
    if env:
        full_env.update(env)
    result = subprocess.run(["git", "-C", str(repo), *args], capture_output=True, env=full_env)
    if result.returncode != 0:
        message = result.stderr.decode("utf-8", "replace").strip()
        raise BuildError(f"git {' '.join(args[:3])} failed: {message}")
    return result.stdout if binary else result.stdout.decode("utf-8").strip()


def resolve_commit(repo: Path, ref: str) -> str:
    commit = git(repo, "rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}")
    if not HEX40_RE.match(commit):
        raise BuildError(f"{ref} does not name a commit")
    return commit


def tag_commit_and_time(repo: Path, tag: str) -> tuple[str, int]:
    """The tagged commit and the tag's own time (the tagger's for an annotated tag, else the commit's)."""
    found = git(repo, "for-each-ref", "--format=%(creatordate:unix)", f"refs/tags/{tag}")
    if not found:
        raise BuildError(f"tag {tag} does not exist: a release page is built only for a tagged release")
    return resolve_commit(repo, f"refs/tags/{tag}"), int(found.splitlines()[0])


# ------------------------------------------------------------------------------------------------------- versions


def version_key(version: str):
    """ReleaseVersion's order (src/FileCat.Core/State/ReleaseVersion.cs): numbers, then a release after its prereleases."""
    core, _, pre = version.partition("-")
    numbers = [int(x) for x in core.split(".")] + [0] * (4 - len(core.split(".")))
    if not pre:
        return (numbers, 1, [])
    parts = []
    for part in pre.split("."):
        if part.isdigit():
            parts.append((0, int(part), ""))
        else:
            parts.append((1, 0, part))
    return (numbers, 0, parts)


def is_prerelease(version: str) -> bool:
    return "-" in version


# ------------------------------------------------------------------------------------------------------- hashing


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def esc(text: str) -> str:
    return html.escape(text, quote=True)


def lf_text(path: Path) -> str:
    return path.read_text(encoding="utf-8").replace("\r\n", "\n")


def mib(size: int) -> str:
    value = f"{size / 1048576:,.2f}"
    return "< 0.01" if value == "0.00" else value


# ------------------------------------------------------------------------------------------------- packed sources


def source_selected(path: str) -> bool:
    if path in SOURCE_NEEDED_FILES:
        return True
    if "/" not in path:
        return path in SOURCE_TOP_FILES
    if not path.startswith(SOURCE_DIRS) or path.startswith(SOURCE_LEFT_OUT_DIRS):
        return False
    if path.lower().endswith(".md") and not path.startswith(SOURCE_MD_KEPT_UNDER):
        return False
    return True


def source_text(version: str, ref_label: str, commit: str, commit_time: int) -> str:
    when = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(commit_time))
    return "\n".join([
        f"FileCat {version}: packed sources",
        "",
        f"Version: {version}",
        f"Source: {ref_label}, commit {commit} ({when})",
        "",
        "This archive holds a selection of that commit's files, unchanged, under FileCat-" + version + "/:",
        "Included: src/, FileCat's applications and libraries.",
        "Included: licenses/, the license texts and notices of FileCat's dependencies.",
        "Included: eng/, the build, packaging and notice tools, without eng/validation/ and eng/ci/.",
        "Included: eng/validation/Remove-BootstrapTemporary.ps1 and eng/validation/Stop-BootstrapCompiler.ps1, which "
        "eng/Build-PrivilegedBootstrap.ps1 loads when a Windows build compiles FileCat's native programs.",
        "Included: LICENSE, THIRD-PARTY-NOTICES.md, README.md, SECURITY.md, Directory.Build.props, "
        "Directory.Build.targets, Directory.Packages.props, global.json, NuGet.Config, FileCat.slnx, .editorconfig.",
        "Left out: docs/, the documentation, release records and evidence.",
        "Left out: tests/ and tools/, the test projects and developer tools.",
        "Left out: eng/validation/ and eng/ci/, the release checks and the CI configuration.",
        "Left out: .github/, .gitlab-ci.yml, Zip-GitFiles.ps1, .gitignore and .gitattributes.",
        "Left out: Markdown files other than README.md, SECURITY.md and THIRD-PARTY-NOTICES.md and those under "
        "licenses/, eng/TerminalNotices/ and src/ThirdParty/.",
        "",
        "How to build: install the .NET SDK that global.json names, then, in this folder:",
        "  dotnet build src/FileCat.App/FileCat.App.csproj -c Release",
        "      the desktop app (on Linux add -r linux-x64, on macOS -r osx-arm64)",
        "  dotnet build src/FileCat.Terminal.WindowsHost/FileCat.Terminal.WindowsHost.csproj -c Release",
        "      the terminal UI on Windows",
        "  dotnet build src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj -c Release",
        "      the terminal UI on Linux and macOS",
        "Restore downloads the NuGet packages that the lock files pin. On Windows, the desktop app's build also",
        "compiles its administrator launcher with the Visual C++ build tools. FileCat.slnx also names the test",
        "projects, which this archive leaves out: build the projects above, not the solution.",
        "",
    ])


def _git_archive_files(repo: Path, commit: str, tops: list[str]) -> dict[str, tuple[bytes, bool]]:
    """The selected files' bytes as `git archive` writes them on Linux: .gitattributes conversions only."""
    common = Path(git(repo, "rev-parse", "--path-format=absolute", "--git-common-dir"))
    local_attributes = common / "info" / "attributes"
    if local_attributes.is_file() and local_attributes.read_bytes().strip():
        raise BuildError(f"{local_attributes} would change the packed sources on this machine only; empty it first")
    with tempfile.TemporaryDirectory() as temp:
        empty = Path(temp) / "attributes"
        empty.write_bytes(b"")
        data = git(repo, "-c", "core.autocrlf=false", "-c", "core.eol=lf", "-c", f"core.attributesFile={empty}",
                   "archive", "--format=tar", commit, "--", *tops, binary=True, env={"GIT_ATTR_NOSYSTEM": "1"})
    files = {}
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:") as archive:
        for member in archive:
            if member.isdir() or member.type in (tarfile.XGLTYPE, tarfile.XHDTYPE):
                continue
            if not member.isfile():
                raise BuildError(f"the packed sources would hold a link or special file: {member.name}")
            if source_selected(member.name):
                files[member.name] = (archive.extractfile(member).read(), bool(member.mode & 0o100))
    return files


def pack_sources(repo: Path, ref: str, version: str, out_dir: Path) -> list[Path]:
    """Writes FileCat-VERSION-source.tar.gz and .zip from REF's tree; returns their paths."""
    commit = resolve_commit(repo, ref)
    commit_time = int(git(repo, "show", "-s", "--format=%ct", commit))
    tags = git(repo, "tag", "--points-at", commit).split()
    tag_name = ref[len("refs/tags/"):] if ref.startswith("refs/tags/") else ref
    ref_label = f"tag {tag_name}" if tag_name in tags else "no tag"
    listing = git(repo, "ls-tree", "-r", "-z", "--full-tree", commit, binary=True).decode("utf-8")
    expected = {}
    for entry in filter(None, listing.split("\0")):
        meta, path = entry.split("\t", 1)
        mode, kind, _ = meta.split(" ")
        if not source_selected(path):
            continue
        if kind != "blob" or mode not in ("100644", "100755"):
            raise BuildError(f"the packed sources would hold {path} with mode {mode} ({kind})")
        expected[path] = mode == "100755"
    if not expected:
        raise BuildError(f"{ref} holds none of the packed sources' files")
    tops = sorted({path.split("/", 1)[0] for path in expected})
    files = _git_archive_files(repo, commit, tops)
    if set(files) != set(expected):
        raise BuildError("git archive and git ls-tree disagree about the packed sources: "
                         + ", ".join(sorted(set(files) ^ set(expected))[:10]))
    for path, executable in expected.items():
        if files[path][1] != executable:
            raise BuildError(f"{path}: the executable bit differs between git archive and git ls-tree")
    top = f"FileCat-{version}"
    entries = {f"{top}/{path}": data for path, data in files.items()}
    executables = {f"{top}/{path}" for path, (_, x) in files.items() if x}
    entries[f"{top}/SOURCE.txt"] = (source_text(version, ref_label, commit, commit_time).encode("utf-8"), False)
    dirs = {top}
    for name in entries:
        parent = posixpath.dirname(name)
        while parent and parent not in dirs:
            dirs.add(parent)
            parent = posixpath.dirname(parent)
    out_dir.mkdir(parents=True, exist_ok=True)
    tar_path = out_dir / f"FileCat-{version}-source.tar.gz"
    zip_path = out_dir / f"FileCat-{version}-source.zip"
    names = sorted([d + "/" for d in dirs] + list(entries))
    _write_tar(tar_path, names, entries, executables, commit_time)
    _write_zip(zip_path, names, entries, executables, commit_time)
    return [tar_path, zip_path]


def _write_tar(path: Path, names: list[str], entries: dict, executables: set, mtime: int):
    with open(path, "xb") as raw, gzip.GzipFile(filename="", mode="wb", fileobj=raw, compresslevel=9,
                                                 mtime=mtime) as compressed, \
            tarfile.open(fileobj=compressed, mode="w", format=tarfile.PAX_FORMAT) as archive:
        for name in names:
            info = tarfile.TarInfo(name.rstrip("/"))
            info.mtime = mtime
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            if name.endswith("/"):
                info.type = tarfile.DIRTYPE
                info.mode = 0o755
                archive.addfile(info)
            else:
                data = entries[name][0]
                info.size = len(data)
                info.mode = 0o755 if name in executables else 0o644
                archive.addfile(info, io.BytesIO(data))


def _write_zip(path: Path, names: list[str], entries: dict, executables: set, mtime: int):
    stamp = time.gmtime(max(mtime, 315532800))[:6]
    with open(path, "xb") as raw, zipfile.ZipFile(raw, "w") as archive:
        for name in names:
            info = zipfile.ZipInfo(name, date_time=stamp)
            info.create_system = 3
            if name.endswith("/"):
                info.external_attr = (0o40755 << 16) | 0x10
                info.compress_type = zipfile.ZIP_STORED
                archive.writestr(info, b"")
            else:
                mode = 0o100755 if name in executables else 0o100644
                info.external_attr = mode << 16
                info.compress_type = zipfile.ZIP_DEFLATED
                archive.writestr(info, entries[name][0], compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)


# ------------------------------------------------------------------------------------------------------ releases


@dataclass
class ReleaseFile:
    name: str
    size: int
    sha256: str
    group: str


@dataclass
class Release:
    version: str
    folder: Path
    tag: str
    commit: str
    tag_time: int
    files: list[ReleaseFile]
    notes: str

    @property
    def date(self) -> str:
        return time.strftime("%Y-%m-%d", time.gmtime(self.tag_time))

    @property
    def published(self) -> str:
        return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(self.tag_time))


def _strict_json(data: bytes, what: str):
    def pairs(items):
        keys = [k for k, _ in items]
        if len(keys) != len(set(keys)):
            raise BuildError(f"{what} repeats a property")
        return dict(items)

    try:
        return json.loads(data.decode("utf-8-sig"), object_pairs_hook=pairs)
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise BuildError(f"{what} is not valid JSON: {error}") from None


def reserved_names(version: str) -> set[str]:
    return {"index.html", "SHA256SUMS", f"FileCat-{version}-source.tar.gz", f"FileCat-{version}-source.zip"}


def notes_problems(text: str) -> list[str]:
    problems = []
    for number, line in enumerate(text.splitlines(), 1):
        if MARKER_RE.search(line):
            problems.append(f"line {number}: a <!-- WORKER --> marker")
        for found in PLACEHOLDER_RE.findall(line):
            problems.append(f"line {number}: the placeholder {found}")
    return problems


def load_release(repo: Path, version: str, folder: Path) -> Release:
    if not VERSION_RE.match(version):
        raise BuildError(f"{version!r} is not a release version (docs/UPDATE_CHANNEL.md)")
    tag = f"v{version}"
    commit, tag_time = tag_commit_and_time(repo, tag)
    notes_path = repo / "docs" / "release" / version / f"RELEASE_NOTES_{version}.md"
    if not notes_path.is_file():
        raise BuildError(f"{notes_path.relative_to(repo).as_posix()} does not exist")
    notes = notes_path.read_text(encoding="utf-8")
    problems = notes_problems(notes)
    if problems:
        raise BuildError(f"the {version} release notes are not finished, so no release page is built:\n  "
                         + "\n  ".join(problems))
    folder_stat = os.lstat(folder) if os.path.lexists(folder) else None
    if folder_stat is None or not stat.S_ISDIR(folder_stat.st_mode) or _is_link(folder):
        raise BuildError(f"the release folder {folder} is not a folder")
    present = {}
    problems = []
    for entry in os.scandir(folder):
        if entry.is_symlink() or _is_link(Path(entry.path)) or not entry.is_file(follow_symlinks=False):
            problems.append(f"{entry.name}: not a regular file")
        else:
            present[entry.name] = Path(entry.path)
    listed: dict[str, tuple[int, str, str]] = {}
    manifests = {}
    commits = set()
    for platform in PLATFORMS:
        name = f"FileCat-{version}-{platform}-assets.json"
        if name not in present:
            problems.append(f"{name}: missing")
            continue
        manifest = _strict_json(present[name].read_bytes(), name)
        manifests[name] = manifest
        if not isinstance(manifest, dict):
            problems.append(f"{name}: not a JSON object")
            continue
        if manifest.get("Version") != version:
            problems.append(f"{name}: Version is {manifest.get('Version')!r}, not {version!r}")
        if manifest.get("Platform") != platform:
            problems.append(f"{name}: Platform is {manifest.get('Platform')!r}, not {platform!r}")
        source = manifest.get("SourceCommit")
        if not isinstance(source, str) or not HEX40_RE.match(source):
            problems.append(f"{name}: SourceCommit is not a commit")
        else:
            commits.add(source)
        entries = manifest.get("Files")
        if not isinstance(entries, list) or not entries:
            problems.append(f"{name}: Files is not a list of files")
            continue
        for item in entries:
            if not isinstance(item, dict):
                problems.append(f"{name}: a Files entry is not an object")
                continue
            file_name, size, digest = item.get("Name"), item.get("Bytes"), item.get("SHA256")
            if not isinstance(file_name, str) or not FILE_NAME_RE.match(file_name) \
                    or file_name in reserved_names(version) or file_name.endswith("-assets.json"):
                problems.append(f"{name}: {file_name!r} is not a release file name")
                continue
            if type(size) is not int or size <= 0:
                problems.append(f"{name}: {file_name} has no positive size")
                continue
            if not isinstance(digest, str) or not HEX64_RE.match(digest):
                problems.append(f"{name}: {file_name} has no lower-case SHA-256")
                continue
            if file_name in listed:
                problems.append(f"{file_name}: listed twice")
                continue
            listed[file_name] = (size, digest, platform)
    if len(commits) > 1:
        problems.append("the manifests name different source commits: " + ", ".join(sorted(commits)))
    elif commits and commits != {commit}:
        problems.append(f"the manifests' source commit {commits.pop()} is not tag {tag}'s commit {commit}")
    allowed = set(listed) | set(manifests) | {f"FileCat-{version}-{p}-assets.json" for p in PLATFORMS}
    for name in sorted(set(present) - allowed):
        problems.append(f"{name}: not in any manifest")
    for name in sorted(set(listed) - set(present)):
        problems.append(f"{name}: missing")
    files: list[ReleaseFile] = []
    for platform in PLATFORMS:
        for name, (size, digest, group) in listed.items():
            if group != platform or name not in present:
                continue
            actual_size = present[name].stat().st_size
            if actual_size != size:
                problems.append(f"{name}: {actual_size} bytes, the manifest says {size}")
                continue
            actual = sha256_file(present[name])
            if actual != digest:
                problems.append(f"{name}: SHA-256 {actual}, the manifest says {digest}")
                continue
            files.append(ReleaseFile(name, size, digest, platform))
        manifest_name = f"FileCat-{version}-{platform}-assets.json"
        if manifest_name in present:
            path = present[manifest_name]
            files.append(ReleaseFile(manifest_name, path.stat().st_size, sha256_file(path), platform))
    if problems:
        raise BuildError(f"the {version} release folder does not match its manifests:\n  " + "\n  ".join(problems))
    return Release(version, folder, tag, commit, tag_time, files, notes)


def _is_link(path: Path) -> bool:
    try:
        info = os.lstat(path)
    except OSError:
        return False
    if stat.S_ISLNK(info.st_mode):
        return True
    return bool(getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400))


# --------------------------------------------------------------------------------------------------------- pages


class Site:
    """Collects the output files in memory order and refuses to write one path twice."""

    def __init__(self, root: Path):
        self.root = root
        self.paths: set[str] = set()

    def target(self, rel: str) -> Path:
        if rel in self.paths:
            raise BuildError(f"two outputs for {rel}")
        if rel.startswith("/") or ".." in PurePosixPath(rel).parts:
            raise BuildError(f"bad output path {rel}")
        self.paths.add(rel)
        path = self.root.joinpath(*rel.split("/"))
        path.parent.mkdir(parents=True, exist_ok=True)
        return path

    def write(self, rel: str, data: bytes | str):
        if isinstance(data, str):
            data = data.encode("utf-8")
        with open(self.target(rel), "xb") as stream:
            stream.write(data)

    def copy(self, rel: str, source: Path):
        with open(source, "rb") as src, open(self.target(rel), "xb") as dst:
            shutil.copyfileobj(src, dst, 1 << 20)

    def adopt(self, rel: str):
        """Records a file that another step already wrote (the packed sources)."""
        if rel in self.paths:
            raise BuildError(f"two outputs for {rel}")
        self.paths.add(rel)


def page_url(rel: str) -> str:
    """The address a page is linked by: its folder for an index.html."""
    if rel == "index.html":
        return "/"
    if rel.endswith("/index.html"):
        return "/" + rel[: -len("index.html")]
    return "/" + rel


def png_size(path: Path) -> tuple[int, int]:
    data = path.read_bytes()[:24]
    if data[:8] != b"\x89PNG\r\n\x1a\n" or data[12:16] != b"IHDR":
        raise BuildError(f"{path.name} is not a PNG picture")
    return struct.unpack(">II", data[16:24])


def favicon(repo: Path) -> bytes:
    """FileCat's icon (src/FileCat.App/Assets/filecat.ico) with only its 16, 32 and 48 pixel images."""
    data = (repo / "src" / "FileCat.App" / "Assets" / "filecat.ico").read_bytes()
    reserved, kind, count = struct.unpack("<HHH", data[:6])
    if reserved != 0 or kind != 1:
        raise BuildError("src/FileCat.App/Assets/filecat.ico is not an icon")
    images = []
    for index in range(count):
        width, height, colors, res, planes, bits, size, offset = struct.unpack(
            "<BBBBHHII", data[6 + 16 * index: 22 + 16 * index])
        if width in (16, 32, 48) and width == height:
            images.append((width, height, colors, res, planes, bits, data[offset: offset + size]))
    if not images:
        raise BuildError("src/FileCat.App/Assets/filecat.ico has no 16, 32 or 48 pixel image")
    images.sort(key=lambda image: image[0])
    out = bytearray(struct.pack("<HHH", 0, 1, len(images)))
    offset = 6 + 16 * len(images)
    for width, height, colors, res, planes, bits, image in images:
        out += struct.pack("<BBBBHHII", width, height, colors, res, planes, bits, len(image), offset)
        offset += len(image)
    for image in images:
        out += image[6]
    return bytes(out)


def contact_address(repo: Path) -> str:
    """The one address that SECURITY.md and docs/PRIVACY.md give (the owner's choice of 2026-12-10)."""
    found = {}
    for doc in ("SECURITY.md", "docs/PRIVACY.md"):
        text = re.sub(r"<!--.*?-->", "", (repo / doc).read_text(encoding="utf-8"), flags=re.S)
        addresses = set(EMAIL_RE.findall(text))
        if len(addresses) != 1:
            raise BuildError(f"{doc} gives {len(addresses)} contact addresses; the site needs exactly one")
        found[doc] = addresses.pop()
    if len(set(found.values())) != 1:
        raise BuildError("SECURITY.md and docs/PRIVACY.md give different contact addresses")
    return found["SECURITY.md"]


class Builder:
    def __init__(self, repo: Path, out: Path, releases: list[tuple[str, Path]], update_version: str | None,
                 without: set[str], updated_at: datetime | None = None, count_snapshot: Path | None = None,
                 live_counts: bool = False):
        self.repo = repo
        self.out = out
        self.release_args = releases
        self.update_version = update_version
        self.without = without
        self.updated_at = updated_at
        self.count_snapshot_path = count_snapshot
        self.count_snapshot: dict | None = None
        self.live_counts = live_counts
        self.live_count_ids: dict[str, str] = {}
        self.pages = [page for page in ("download", "privacy", "security") if page not in without]
        self.site: Site | None = None
        self.images: dict[str, Path] = {}

    # navigation and page frame

    def nav(self) -> list[tuple[str, str, str]]:
        items = [("releases", "Releases", "/releases/")]
        items += [(page, PAGE_TITLES[page], f"/{page}/") for page in self.pages]
        return items

    def frame(self, title: str, main: str, current: str, description: str | None = None,
              counter_script: bool = False) -> str:
        links = []
        for key, label, href in self.nav():
            current_attr = ' aria-current="page"' if key == current else ""
            links.append(f'<li><a href="{href}"{current_attr}>{esc(label)}</a></li>')
        footer = ['FileCat is MIT-licensed. This website uses no cookies or resources from other sites.']
        footer_links = [f'<a href="/{page}/">{PAGE_TITLES[page]}</a>' for page in ("privacy", "security")
                        if page in self.pages]
        if footer_links:
            footer.append(" · ".join(footer_links))
        meta = f'<meta name="description" content="{esc(description)}">\n' if description else ""
        updated = ""
        if self.updated_at is not None:
            at = self.updated_at.astimezone(timezone.utc)
            stamp = at.strftime("%Y-%m-%dT%H:%M:%SZ")
            shown = f"{at.day} {MONTHS[at.month - 1]} {at.year}, {at.hour:02}:{at.minute:02}:{at.second:02} UTC"
            updated = f'<time class="site-updated" datetime="{stamp}">Updated {shown}</time>\n'
        script = '<script src="/download/live-counts.js" defer></script>\n' if counter_script else ''
        return (
            "<!DOCTYPE html>\n"
            '<html lang="en">\n'
            "<head>\n"
            '<meta charset="utf-8">\n'
            '<meta name="viewport" content="width=device-width, initial-scale=1">\n'
            '<meta name="color-scheme" content="light dark">\n'
            f"<title>{esc(title)}</title>\n"
            f"{meta}"
            '<link rel="icon" href="/favicon.ico">\n'
            '<link rel="stylesheet" href="/site.css">\n'
            f"{script}"
            "</head>\n"
            "<body>\n"
            '<header class="site-header">\n<div class="inner">\n'
            '<a class="brand" href="/"><img src="/filecat-icon-72.png" width="36" height="36" alt="">'
            "<span>FileCat</span></a>\n"
            f'<nav aria-label="Site"><ul>{"".join(links)}</ul></nav>\n'
            f"{updated}"
            "</div>\n</header>\n"
            f'<main class="inner">\n{main}\n</main>\n'
            '<footer class="site-footer">\n<div class="inner">\n'
            + "\n".join(f"<p>{line}</p>" for line in footer)
            + "\n</div>\n</footer>\n</body>\n</html>\n"
        )

    # links and pictures

    def link_resolver(self, doc: str | None):
        """Links between the site's documents become site links; other repository files become plain text."""

        def resolve(dest: str) -> str | None:
            parts = urlsplit(dest)
            scheme = parts.scheme.lower()
            if not scheme and not parts.netloc:
                if not parts.path:
                    return dest
                if parts.path.startswith("/"):
                    return self._site_link(parts.path, parts.fragment, dest)
                if doc is None:
                    raise BuildError(f"the home page links {dest!r}: use the site's own addresses")
                target = posixpath.normpath(posixpath.join(posixpath.dirname(doc), parts.path))
                page = DOC_PAGES.get(target)
                if page and page in self.pages:
                    return f"/{page}/" + (f"#{parts.fragment}" if parts.fragment else "")
                return None
            if scheme in ("http", "https"):
                host = (parts.hostname or "").lower()
                if any(host == bad or host.endswith("." + bad) for bad in FORBIDDEN_HOSTS):
                    raise BuildError(f"{doc or 'the home page'} links {host}: FileCat's GitHub and GitLab "
                                     "repositories are not public")
                if host in (SITE_HOST, "filecat.eu"):
                    return self._site_link(parts.path or "/", parts.fragment, SITE_ORIGIN + (parts.path or "/")
                                           + (f"#{parts.fragment}" if parts.fragment else ""))
                return dest
            if scheme == "mailto":
                return dest
            return None

        return resolve

    def _site_link(self, path: str, fragment: str, href: str) -> str | None:
        if self.live_counts and path.lstrip("/") in self.live_count_ids and not fragment:
            return f"/download/counter.php?id={self.live_count_ids[path.lstrip('/')]}"
        first = path.strip("/").split("/")[0]
        if first in self.without:
            return None
        return href

    def resolve_image(self, src: str, alt: str) -> dict:
        parts = urlsplit(src)
        if parts.scheme or parts.netloc or not parts.path.startswith("/screenshots/"):
            raise md.MarkdownError(f"a picture must be a site address under /screenshots/: {src}")
        rel = parts.path[len("/screenshots/"):]
        if ".." in rel.split("/") or not rel.lower().endswith(".png"):
            raise md.MarkdownError(f"not a PNG under /screenshots/: {src}")
        source = self.repo / "docs" / "screenshots" / Path(*rel.split("/"))
        if not source.is_file():
            raise md.MarkdownError(f"{src}: docs/screenshots/{rel} does not exist")
        if not alt.strip():
            raise md.MarkdownError(f"{src}: a picture needs a description")
        self.images[f"screenshots/{rel}"] = source
        width, height = png_size(source)
        return {"src": parts.path, "width": width, "height": height}

    # the build

    def build(self) -> dict:
        if self.live_counts and self.count_snapshot_path is not None:
            raise BuildError("live counts and a static count snapshot are mutually exclusive")
        if self.out.exists() and any(self.out.iterdir()):
            raise BuildError(f"{self.out} is not empty")
        for page in self.without:
            if page not in PAGE_TITLES:
                raise BuildError(f"--without takes download, privacy or security, not {page!r}")
        releases = []
        seen = set()
        for version, folder in self.release_args:
            if version in seen:
                raise BuildError(f"release {version} given twice")
            seen.add(version)
            releases.append(load_release(self.repo, version, folder))
        releases.sort(key=lambda r: version_key(r.version), reverse=True)
        if self.live_counts and not releases:
            raise BuildError("live counts need at least one published release")
        if self.update_version and self.update_version not in seen:
            raise BuildError(f"--update-files {self.update_version}: that release is not part of this build, so "
                             "the update files would offer a page that is not there")
        if self.count_snapshot_path is not None:
            try:
                self.count_snapshot = dc.load_snapshot(self.count_snapshot_path)
            except dc.CountsError as error:
                raise BuildError(str(error)) from error
        contact = contact_address(self.repo)
        self.out.mkdir(parents=True, exist_ok=True)
        site_root = self.out / "site"
        site_root.mkdir()
        self.site = site = Site(site_root)

        # Text inputs are written with LF whatever the checkout's line endings, so every checkout builds the same bytes.
        site.write("site.css", lf_text(CONTENT / "site.css"))
        site.write("favicon.ico", favicon(self.repo))
        site.copy("filecat-icon-72.png", self.repo / "docs" / "images" / "filecat-icon-72.png")
        apache = lf_text(CONTENT / "htaccess")
        for release in releases:
            appimage = f"FileCat-{release.version}-x86_64.AppImage"
            if any(item.name == appimage for item in release.files):
                apache += (
                    "\n# A version-independent URL for the latest published x86_64 AppImage.\n"
                    r"RewriteRule ^download/latest/FileCat-x86_64\.AppImage$ "
                    f"/releases/{release.version}/{appimage} [R=302,L]\n"
                    'Header always set Cache-Control "no-store" '
                    '"expr=%{REQUEST_URI} == \'/download/latest/FileCat-x86_64.AppImage\'"\n'
                )
                break
        site.write(".htaccess", apache)

        self.home(releases, contact)
        self.releases_index(releases)
        for release in releases:
            self.release_page(release)
        if self.live_counts:
            template = lf_text(CONTENT / "counter.php")
            allowlist = "\n".join(
                f"    '{id_}' => '/{path}'," for path, id_ in sorted(self.live_count_ids.items()))
            site.write("download/counter.php", template.replace("/* FILECAT_ALLOWLIST */", allowlist))
            site.write("download/live-counts.js", lf_text(CONTENT / "live-counts.js"))
        for doc, page in DOC_PAGES.items():
            if page in self.pages:
                self.document(doc, page)
        if self.update_version:
            self.update_files(releases)
        self.images.setdefault("screenshots/ubuntu/ClassicDark.png",
                               self.repo / "docs" / "screenshots" / "ubuntu" / "ClassicDark.png")
        for rel, source in sorted(self.images.items()):
            site.copy(rel, source)

        copied = {f"releases/{r.version}/{item.name}" for r in releases for item in r.files}
        validate_site(site_root, contact, self.pages, copied)
        manifest = {
            "schema": "filecat-website/1",
            "site": SITE_ORIGIN + "/",
            "releases": [r.version for r in releases],
            "update_files": self.update_version,
            "without": sorted(self.without),
            "page_updated_at": self.updated_at.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            if self.updated_at else None,
            "files": inventory(site_root),
        }
        if self.count_snapshot_path is not None:
            manifest["download_counts_sha256"] = sha256_file(self.count_snapshot_path)
        if self.live_counts:
            manifest["live_download_counts"] = True
        (self.out / "site-manifest.json").write_bytes(
            (json.dumps(manifest, indent=2, ensure_ascii=False) + "\n").encode("utf-8"))
        return manifest

    def home(self, releases: list[Release], contact: str):
        if releases:
            newest = releases[0]
            parts = [f'<strong>Newest release:</strong> <a href="/releases/{esc(newest.version)}/">FileCat '
                     f"{esc(newest.version)}</a>, released {newest.date}. Read its notes and check the files' "
                     "SHA-256 on its page before you install."]
            links = []
            if "download" in self.pages:
                links.append('<a href="/download/">Download FileCat</a>')
            links.append('<a href="/releases/">All releases</a>')
            release_html = f'<p class="release-line">{parts[0]} {" · ".join(links)}</p>'
        else:
            release_html = ('<p class="release-line"><strong>The first release on this website is being '
                            "prepared.</strong> Every release will have its own page, listed under "
                            '<a href="/releases/">Releases</a>, with its notes, every file with its size and '
                            "SHA-256, and FileCat's packed sources.</p>")
        security = ('as the <a href="/security/">security policy</a> describes' if "security" in self.pages
                    else "by email")
        contact_html = (f'<p class="contact"><strong>Contact:</strong> {esc(contact)}, for questions, problems and '
                        f"privacy concerns. FileCat has no public issue tracker. Report a security problem privately, "
                        f"{security}.</p>")
        text = (CONTENT / "home.md").read_text(encoding="utf-8")
        document = self.render(text, None, {"release": release_html, "contact": contact_html}, images=True)
        if document.directives_used != {"release", "contact"}:
            raise BuildError("eng/website/content/home.md must hold the {{release}} and {{contact}} paragraphs")
        main = document.html.replace('<p><strong>A file manager', '<p class="tagline"><strong>A file manager', 1)
        self.site.write("index.html", self.frame(
            "FileCat: a file manager for everyday work", main, "home",
            "A file manager for everyday work, with serious tools when you need to go deeper. "
            "For Windows, Linux and macOS, with a terminal UI."))

    def render(self, text: str, doc: str | None, directives=None, images: bool = False) -> md.Document:
        try:
            return md.render(text, resolve_link=self.link_resolver(doc),
                             resolve_image=self.resolve_image if images else None, directives=directives)
        except md.MarkdownError as error:
            raise BuildError(f"{doc or 'eng/website/content/home.md'}: {error}") from None

    def document(self, doc: str, page: str):
        document = self.render((self.repo / doc).read_text(encoding="utf-8"), doc)
        title = document.title or PAGE_TITLES[page]
        if "FileCat" not in title:
            title += " · FileCat"
        self.site.write(f"{page}/index.html", self.frame(title, document.html, page))

    def releases_index(self, releases: list[Release]):
        lines = ['<h1 id="releases">Releases</h1>']
        if releases:
            lines.append("<p>Every FileCat release on this website, newest first. Each page has the release notes, "
                         "every file with its size and SHA-256, and FileCat's packed sources.</p>")
            lines.append('<ul class="release-list">')
            for release in releases:
                kind = "preview" if is_prerelease(release.version) else "release"
                lines.append(f'<li><a href="/releases/{esc(release.version)}/">FileCat {esc(release.version)}</a>'
                             f" · {kind} · {release.date}</li>")
            lines.append("</ul>")
        else:
            lines.append("<p>The first release on this website is being prepared. Each release will have its own "
                         "page here, with its notes, every file with its size and SHA-256, and FileCat's packed "
                         "sources.</p>")
        self.site.write("releases/index.html", self.frame("Releases · FileCat", "\n".join(lines), "releases"))

    def release_page(self, release: Release):
        version = release.version
        doc = f"docs/release/{version}/RELEASE_NOTES_{version}.md"
        base = f"releases/{version}"
        for item in release.files:
            self.site.copy(f"{base}/{item.name}", release.folder / item.name)
        archives = pack_sources(self.repo, f"refs/tags/{release.tag}", version, self.site.root / "releases" / version)
        sources = []
        for path in archives:
            self.site.adopt(f"{base}/{path.name}")
            sources.append(ReleaseFile(path.name, path.stat().st_size, sha256_file(path), "sources"))
        listed = release.files + sources
        sums = "".join(f"{item.sha256}  {item.name}\n" for item in sorted(listed, key=lambda i: i.name))
        self.site.write(f"{base}/SHA256SUMS", sums)
        sums_bytes = sums.encode("utf-8")
        checksum = ReleaseFile("SHA256SUMS", len(sums_bytes), hashlib.sha256(sums_bytes).hexdigest(), "checksums")
        if self.live_counts:
            for item in listed + [checksum]:
                path = f"{base}/{item.name}"
                id_ = hashlib.sha256(path.encode("ascii")).hexdigest()[:24]
                if id_ in self.live_count_ids.values():
                    raise BuildError(f"download counter ID collision for {path}")
                self.live_count_ids[path] = id_
        notes = self.render(release.notes, doc)
        if notes.title != f"FileCat {version}":
            raise BuildError(f"{doc}: its first heading must be '# FileCat {version}'")
        for own in ("release-files", "packed-sources", "checksums"):
            if own in notes.ids:
                raise BuildError(f"{doc}: the heading id {own!r} is the release page's own")
        counts = None
        count_through = None
        if self.count_snapshot is not None:
            try:
                counts, count_through = dc.counts_for_release(
                    self.count_snapshot, version, [item.name for item in listed] + [checksum.name])
            except dc.CountsError as error:
                raise BuildError(str(error)) from error

        def rows(items: list[ReleaseFile]) -> str:
            out = []
            for item in items:
                count_cell = ""
                if self.count_snapshot is not None:
                    count_cell = (f'<td class="num">{counts[item.name]:,}</td>' if counts is not None
                                  else '<td class="num">—</td>')
                path = f"{base}/{item.name}"
                href = f"/download/counter.php?id={self.live_count_ids[path]}" if self.live_counts else f"/{path}"
                if self.live_counts:
                    count_cell = f'<td class="num" data-count-id="{self.live_count_ids[path]}">—</td>'
                out.append(f'<tr><td><a href="{href}">{esc(item.name)}</a></td>'
                           f'{count_cell}<td class="num">{item.size:,}</td><td class="num">{mib(item.size)}</td>'
                           f'<td><code class="hash">{item.sha256}</code></td></tr>')
            return "\n".join(out)

        count_head = '<th class="right">Download starts</th>' if self.live_counts else (
            '<th class="right">Downloads</th>' if self.count_snapshot is not None else "")
        head = (f'<thead><tr><th>File</th>{count_head}<th class="right">Bytes</th><th class="right">MiB</th>'
                '<th>SHA-256</th></tr></thead>')
        columns = 5 if self.count_snapshot is not None or self.live_counts else 4
        groups = []
        for platform in PLATFORMS:
            items = [item for item in release.files if item.group == platform]
            if items:
                groups.append(f'<tr class="group"><th colspan="{columns}">{PLATFORM_NAMES[platform]}</th></tr>\n'
                              + rows(items))
        count = len(listed) + 1
        meta = (f'<p class="release-meta">Released {release.date} from tag <code>{esc(release.tag)}</code>, commit '
                f"<code>{release.commit}</code>. {count} files: the {len(release.files)} below, the packed sources "
                "and SHA256SUMS.</p>")
        body = notes.html.replace("</h1>", "</h1>\n" + meta, 1)
        count_note = ""
        if self.live_counts:
            count_note = ('<p class="release-meta">Counts update when this page loads. They measure starts from '
                          'website download links, including retries and bots; direct file URLs are not counted. '
                          'Earlier successful file requests from hosting logs may be included. A dash means counts '
                          'are temporarily unavailable.</p>')
        elif self.count_snapshot is not None:
            if count_through:
                through = date.fromisoformat(count_through)
                shown = f"{through.day} {MONTHS[through.month - 1]} {through.year}"
                count_note = ("<p class=\"release-meta\">Counts are approximate successful file requests "
                              "(GET 200/206), including retries, partial transfers and bots; "
                              f"hosting logs through {shown}.</p>")
            else:
                count_note = ("<p class=\"release-meta\">Counts await the first completed daily "
                              "hosting log archive. A dash means data is pending.</p>")
        selection = ("<p>FileCat's sources at tag <code>{tag}</code>: <code>src/</code>, <code>licenses/</code> and "
                     "<code>eng/</code> (without <code>eng/validation/</code> and <code>eng/ci/</code>), with the "
                     "build files around them, under <code>FileCat-{version}/</code>. The documentation, tests and "
                     "developer tools are left out. <code>SOURCE.txt</code> in the archive lists what it holds and "
                     "how to build it.</p>").format(tag=esc(release.tag), version=esc(version))
        body += "\n".join([
            "",
            '<h2 id="release-files">Files</h2>',
            f"<p>Every file of FileCat {esc(version)}, from its three manifests, with its size and SHA-256. "
            + (f"Each name uses a website link to its static file under <code>{SITE_ORIGIN}/{base}/</code>.</p>"
               if self.live_counts else f"Each name downloads from <code>{SITE_ORIGIN}/{base}/</code>.</p>"),
            count_note,
            f'<div class="table-wrap">\n<table class="files">\n{head}\n<tbody>\n'
            + "\n".join(groups) + "\n</tbody>\n</table>\n</div>",
            '<h2 id="packed-sources">Packed sources</h2>',
            selection,
            f'<div class="table-wrap">\n<table class="files">\n{head}\n<tbody>\n{rows(sources)}\n</tbody>\n'
            "</table>\n</div>",
            '<h2 id="checksums">Checksums</h2>',
            f"<p><code>SHA256SUMS</code> lists the SHA-256 of the {len(listed)} files above. In a folder with the "
            "downloads, <code>sha256sum -c --ignore-missing SHA256SUMS</code> checks them on Linux and "
            "<code>shasum -a 256 -c --ignore-missing SHA256SUMS</code> on macOS.</p>",
            f'<div class="table-wrap">\n<table class="files">\n{head}\n<tbody>\n{rows([checksum])}\n</tbody>\n'
            "</table>\n</div>",
        ])
        self.site.write(f"{base}/index.html", self.frame(f"FileCat {version}", body, "releases",
                                                        counter_script=self.live_counts))

    def update_files(self, releases: list[Release]):
        """docs/UPDATE_CHANNEL.md: stable.json names the newest stable release, preview.json the newest of all."""
        chosen = next(r for r in releases if r.version == self.update_version)
        stable = [r for r in releases if not is_prerelease(r.version)]
        if is_prerelease(chosen.version):
            preview_target = chosen
            stable_target = max(stable, key=lambda r: version_key(r.version)) if stable else None
        else:
            stable_target = chosen
            newer = [r for r in releases if is_prerelease(r.version)
                     and version_key(r.version) > version_key(chosen.version)]
            preview_target = max(newer, key=lambda r: version_key(r.version)) if newer else chosen
        for name, target in (("stable.json", stable_target), ("preview.json", preview_target)):
            if target is None:
                continue
            body = {"schema": "filecat-update/1", "version": target.version,
                    "page": f"{SITE_ORIGIN}/releases/{target.version}/", "published": target.published}
            self.site.write(f"update/v1/{name}", json.dumps(body, indent=2) + "\n")
        if stable_target is not None:
            self.scoop_manifest(stable_target)

    def scoop_manifest(self, release: Release):
        archive = f"FileCat-{release.version}-win-x64-portable.zip"
        asset = next((file for file in release.files if file.name == archive), None)
        if asset is None:
            return
        body = {
            "version": release.version,
            "description": "Keyboard-first, dual-pane file manager",
            "homepage": SITE_ORIGIN + "/",
            "license": "MIT",
            "architecture": {
                "64bit": {"url": f"{SITE_ORIGIN}/releases/{release.version}/{asset.name}",
                          "hash": asset.sha256},
            },
            "bin": "FileCat.exe",
            "shortcuts": [["FileCat.exe", "FileCat"]],
            "persist": "Data",
        }
        self.site.write("scoop/filecat.json", json.dumps(body, indent=2) + "\n")


# ---------------------------------------------------------------------------------------------------- validation


class _PageScan(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.ids: set[str] = set()
        self.refs: list[tuple[str, str, str]] = []

    def handle_starttag(self, tag, attrs):
        values = dict(attrs)
        if values.get("id"):
            self.ids.add(values["id"])
        for attr in ("href", "src"):
            if values.get(attr) is not None:
                self.refs.append((tag, attr, values[attr]))


def inventory(root: Path) -> list[dict]:
    files = []
    for path in sorted(root.rglob("*")):
        if path.is_file():
            rel = path.relative_to(root).as_posix()
            files.append({"path": rel, "bytes": path.stat().st_size, "sha256": sha256_file(path)})
    files.sort(key=lambda item: item["path"])
    return files


def validate_site(root: Path, contact: str, pages: list[str], copied: set[str] = frozenset()):
    """Refuses a site with a broken internal link, an outside resource, raw Markdown or the contact misplaced.

    copied names the release files taken unchanged from a release folder; the contact rule is about the site's own
    pages, so it does not look into them.
    """
    problems = []
    files = {path.relative_to(root).as_posix() for path in root.rglob("*") if path.is_file()}
    scans = {}
    for rel in sorted(files):
        if rel.endswith(".html"):
            text = (root / rel).read_text(encoding="utf-8")
            scan = _PageScan()
            scan.feed(text)
            scan.close()
            scans[rel] = scan
            for leak in md.find_leaks(text):
                problems.append(f"{rel}: {leak}")
    for rel, scan in scans.items():
        base = page_url(rel)
        for tag, attr, ref in scan.refs:
            parts = urlsplit(ref)
            scheme = parts.scheme.lower()
            if scheme in ("http", "https") and (parts.hostname or "").lower() not in (SITE_HOST, "filecat.eu"):
                host = (parts.hostname or "").lower()
                if attr == "src" or tag == "link":
                    problems.append(f"{rel}: loads {ref} from another site")
                if any(host == bad or host.endswith("." + bad) for bad in FORBIDDEN_HOSTS):
                    problems.append(f"{rel}: links {ref}")
                continue
            if scheme == "mailto":
                continue
            if scheme and scheme not in ("http", "https"):
                problems.append(f"{rel}: {attr}={ref!r} has a scheme the site does not use")
                continue
            path = parts.path
            if not path:
                target = rel
            else:
                absolute = path if path.startswith("/") else posixpath.join(posixpath.dirname(base), path)
                normalized = posixpath.normpath(absolute)
                if absolute.endswith("/") and normalized != "/":
                    normalized += "/"
                target = normalized.lstrip("/")
                if target == "" or target.endswith("/"):
                    target += "index.html"
            if target in {"apt/index.html", "arch/index.html", "snap/index.html"} and tag == "a" and attr == "href" and not parts.fragment:
                # The signed Linux package channels publish their landing pages independently.
                continue
            if target not in files:
                problems.append(f"{rel}: {attr}={ref!r} points at {target}, which the site does not have")
                continue
            if parts.fragment and target.endswith(".html") and parts.fragment not in scans[target].ids:
                problems.append(f"{rel}: {ref!r}: {target} has no id {parts.fragment!r}")
    allowed = {"index.html"} | {f"{page}/index.html" for page in ("privacy", "security") if page in pages}
    for rel in sorted(files - set(copied)):
        if rel.endswith(TEXT_SUFFIXES) or rel.rsplit("/", 1)[-1] in ("SHA256SUMS", ".htaccess"):
            text = (root / rel).read_bytes().decode("utf-8", "replace")
            if contact in text and rel not in allowed:
                problems.append(f"{rel}: shows the contact address, which belongs only on the home, privacy and "
                                "security pages")
            elif rel in allowed and contact not in text:
                problems.append(f"{rel}: lacks the contact address")
    if problems:
        raise BuildError("the generated site is not publishable:\n  " + "\n  ".join(problems))


# ----------------------------------------------------------------------------------------------------------- main


def repository_root() -> Path:
    return HERE.parents[1]


def parse_release(value: str) -> tuple[str, Path]:
    version, sep, folder = value.partition("=")
    if not sep or not version or not folder:
        raise argparse.ArgumentTypeError("use VERSION=FOLDER")
    return version, Path(folder)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--out", required=True, type=Path, help="output folder (must not exist or be empty)")
    parser.add_argument("--repo", type=Path, default=repository_root(), help="repository root (default: this one)")
    parser.add_argument("--release", action="append", default=[], type=parse_release, metavar="VERSION=FOLDER",
                        help="a published release and the folder with its files and manifests")
    parser.add_argument("--update-files", metavar="VERSION",
                        help="also write the release update indexes and stable Scoop manifest")
    parser.add_argument("--updated-at", type=utc_stamp, metavar="YYYY-MM-DDTHH:MM:SSZ",
                        help="UTC time shown in each page header; required when publishing HTML")
    parser.add_argument("--download-counts", type=Path, metavar="SNAPSHOT",
                        help="offline aggregate HTTP-log snapshot for per-file release counts")
    parser.add_argument("--live-download-counts", action="store_true",
                        help="route website release links through the private MySQL backed live counter")
    parser.add_argument("--without", action="append", default=[], metavar="PAGE",
                        help="leave out download, privacy or security")
    parser.add_argument("--pack-sources", metavar="REF", help="only write the packed sources of REF")
    parser.add_argument("--version", help="the version that names the packed sources (with --pack-sources)")
    args = parser.parse_args(argv)
    repo = args.repo.resolve()
    try:
        if args.pack_sources:
            if not args.version or not VERSION_RE.match(args.version):
                raise BuildError("--pack-sources needs --version with a release version")
            if args.out.exists() and any(args.out.iterdir()):
                raise BuildError(f"{args.out} is not empty")
            for path in pack_sources(repo, args.pack_sources, args.version, args.out):
                print(f"{sha256_file(path)}  {path.stat().st_size:>12,}  {path.name}")
            return 0
        manifest = Builder(repo, args.out.resolve(), args.release, args.update_files, set(args.without),
                           args.updated_at, args.download_counts, args.live_download_counts).build()
    except BuildError as error:
        print(f"build_site: {error}", file=sys.stderr)
        return 1
    print(f"Built {len(manifest['files'])} files into {args.out / 'site'}; manifest {args.out / 'site-manifest.json'}")
    for item in manifest["files"]:
        print(f"  {item['sha256']}  {item['bytes']:>12,}  {item['path']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
