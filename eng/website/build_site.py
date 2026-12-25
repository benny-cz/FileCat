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

Pages: / (eng/website/content/home.md), /filecat-tui/, /releases/, one /releases/VERSION/ per --release, /download/, /privacy/ and
/security/ (docs/DOWNLOAD.md, docs/PRIVACY.md, SECURITY.md). --without PAGE leaves one of the last three out; links
to it then become plain text. A release's FOLDER holds exactly the files its three manifests
(FileCat-VERSION-{windows,linux,macos}-assets.json) list, and the manifests; its page also gets the packed sources,
made from tag vVERSION, and SHA256SUMS. --update-files VERSION also writes the app update channels,
the Scoop bucket, the filecat-tui mise feed, the Freshcode feed, and the shared Windows x64 PAD.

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
import xml.etree.ElementTree as ET
import zipfile

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
import sitemarkdown as md  # noqa: E402
import download_counts as dc  # noqa: E402

SITE_HOST = "www.filecat.eu"
SITE_ORIGIN = "https://www.filecat.eu"
FRESHCODE_FEED = "update/v1/freshcode/release.json"
SCOOP_BUCKET = "scoop/bucket.git"
PACKAGE_CHANNEL_FIRST_VERSION = "1.1.0"
MISE_TUI = "mise/filecat-tui"
WINDOWS_X64_PAD = "pad/filecat-win-x64.xml"
SOFT112_FEED = "update/v1/soft112/filecat.xml"
WINDOWS_X64_PAD_PATHS = (WINDOWS_X64_PAD, SOFT112_FEED)
CONTENT = HERE / "content"
DOC_PAGES = {
    "docs/DOWNLOAD.md": "download",
    "docs/SUPPORT.md": "support",
    "docs/PRIVACY.md": "privacy",
    "SECURITY.md": "security",
}
PAGE_TITLES = {"download": "Download", "support": "Support", "privacy": "Privacy", "security": "Security"}
DOC_DESCRIPTIONS = {
    "download": "Download the latest FileCat for Windows, Linux or macOS. Find the signed Windows installer, "
                "portable ZIP, Linux packages and filecat-tui.",
    "privacy": "How FileCat handles local files, network connections and update checks, and what FileCat.eu records.",
    "support": "Get help installing or running FileCat, and find out what to include when reporting a problem.",
    "security": "How to verify FileCat downloads, check their signatures and report a security issue privately.",
}
WINDOWS_PREVIEW_IMAGE = ("/screenshots/windows/WorkspaceSelected-20261030.png",
                         "FileCat on Windows with four folder panels and tabs")
SOCIAL_PREVIEW_IMAGES = {
    "home": WINDOWS_PREVIEW_IMAGE,
    "download": WINDOWS_PREVIEW_IMAGE,
    "terminal": ("/screenshots/terminal/filecat-tui-panels.png",
                 "filecat-tui with two file panels in a terminal"),
    "video1": ("/videos/video1-poster.jpg", "FileCat Source and Backup panels on Windows"),
    "video2": ("/videos/video2-poster.jpg", "FileCat with four panels on Windows"),
    "video3": ("/videos/video3-poster.jpg", "filecat-tui in a Mac terminal"),
}
VIDEO_INFO = {
    "video1": {"slug": "everyday-file-work", "label": "Everyday file work on Windows", "runtime": "1:29",
               "duration": "PT1M29S", "title": "FileCat basics: panels, tabs, copy and undo",
               "description": "Watch FileCat organize files on Windows with two panels and tabs. See a reviewed copy, "
                              "a move, Trash and Undo in a 1 minute 29 second screen recording."},
    "video2": {"slug": "advanced-file-workflows", "label": "Advanced FileCat workflows", "runtime": "5:09",
               "duration": "PT5M9S", "title": "FileCat advanced workflows: archives, SFTP and sync",
               "description": "See FileCat use four panels and tabs, inspect an executable, unpack an archive, "
                              "copy over SFTP, analyze disk usage, and review Update and Mirror on Windows, Ubuntu and macOS."},
    "video3": {"slug": "filecat-tui-macos", "label": "filecat-tui on a Mac terminal", "runtime": "2:16",
               "duration": "PT2M16S", "title": "filecat-tui on macOS: keyboard file management",
               "description": "Watch filecat-tui manage files in a Mac terminal with two panels, tabs, copy and move "
                              "reviews, archive browsing, Trash and Undo, and all eight themes."},
}
VIDEO_FIRST_PUBLISHED = "2026-12-13T22:16:29Z"
CHANNEL_PAGES = {"/apt/", "/arch/", "/fedora/", "/flatpak/", "/nix/", "/snap/"}
DOWNLOAD_RELEASE_RE = re.compile(r"^<!-- filecat-download-release: ([0-9]+(?:\.[0-9]+){2}) -->$", re.MULTILINE)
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
CONTACT_PAGES = ("index.html", "privacy/index.html", "security/index.html", "support/index.html")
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
SOURCE_DIRS = ("src/", "lang/", "licenses/", "eng/")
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


def git(repo: Path, *args: str, binary: bool = False, env: dict | None = None,
        input_bytes: bytes | None = None) -> str | bytes:
    full_env = dict(os.environ)
    full_env["GIT_TERMINAL_PROMPT"] = "0"
    if env:
        full_env.update(env)
    result = subprocess.run(["git", "-C", str(repo), *args], capture_output=True, env=full_env, input=input_bytes)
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
        "Included: lang/, the data of the languages of FileCat's interface, which the build compiles in.",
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


def freshcode_release(release: Release) -> dict[str, str]:
    """Use the introduction from the same public notes as the release page."""
    notes = md.render(release.notes, resolve_link=lambda _: None,
                      resolve_image=lambda _src, _alt: {"src": "", "alt": ""}).html
    paragraph = re.search(r"<p>(.*?)</p>", notes, re.DOTALL)
    changes = " ".join(html.unescape(re.sub(r"<[^>]*>", "", paragraph[1])).split()) if paragraph else ""
    return {
        "version": release.version,
        "state": "stable",
        "changes": changes or f"See the FileCat {release.version} release notes for changes and downloads.",
        "download": f"{SITE_ORIGIN}/releases/{release.version}/",
    }


def windows_x64_pad(release: Release, contact: str) -> bytes | None:
    """Describe the Windows x64 installer published with the stable release."""
    name = f"FileCat-{release.version}-win-x64-setup.exe"
    asset = next((file for file in release.files if file.name == name and file.group == "windows"), None)
    if asset is None:
        return None

    year, month, day = release.date.split("-")
    fields = {
        "MASTER_PAD_VERSION_INFO/MASTER_PAD_VERSION": "3.11",
        "Company_Info/Company_Name": "FileCat",
        "Company_Info/Company_Country": "Czech Republic",
        "Company_Info/Company_WebSite_URL": SITE_ORIGIN + "/",
        "Company_Info/Contact_Info/Author_First_Name": "Marek",
        "Company_Info/Contact_Info/Author_Last_Name": "Střihavka",
        "Company_Info/Contact_Info/Author_Email": contact,
        "Company_Info/Contact_Info/Contact_First_Name": "Marek",
        "Company_Info/Contact_Info/Contact_Last_Name": "Střihavka",
        "Company_Info/Contact_Info/Contact_Email": contact,
        "Company_Info/Support_Info/Support_Email": contact,
        "Program_Info/Program_Name": "FileCat",
        "Program_Info/Program_Version": release.version,
        "Program_Info/Program_Release_Month": month,
        "Program_Info/Program_Release_Day": day,
        "Program_Info/Program_Release_Year": year,
        "Program_Info/Program_Cost_Dollars": "0.00",
        "Program_Info/Program_Type": "Freeware",
        "Program_Info/Program_Release_Status": "New Release",
        "Program_Info/Program_Install_Support": "Install and Uninstall",
        "Program_Info/Program_OS_Support": "Win10x64,Win11",
        "Program_Info/Program_Language": "English",
        "Program_Info/Program_Category_Class": "System & Desktop Utilities::File & Disk Management",
        "Program_Info/Program_System_Requirements": "Windows 11 x64 or Windows 10 x64 version 1607 or later.",
        "Program_Info/File_Info/File_Size_Bytes": str(asset.size),
        "Program_Info/File_Info/File_Size_K": str(round(asset.size / 1024)),
        "Program_Info/File_Info/File_Size_MB": f"{asset.size / 1048576:.2f}",
        "Program_Info/Expire_Info/Has_Expire_Info": "N",
        "Program_Descriptions/English/Keywords": "file manager, multi-panel, tabs, file preview, archives, SFTP",
        "Program_Descriptions/English/Char_Desc_45": "Free multi-panel file manager for Windows",
        "Program_Descriptions/English/Char_Desc_80": "A free Windows file manager with panels, tabs, archives and file previews.",
        "Program_Descriptions/English/Char_Desc_250":
            "FileCat is a free, MIT-licensed file manager for Windows x64. Open folders side by side with panels "
            "and tabs, save workspaces, browse archives, preview files and review the destination before copying.",
        "Program_Descriptions/English/Char_Desc_450":
            "FileCat is a free, MIT-licensed file manager for Windows x64. Open folders side by side with panels "
            "and tabs, save workspaces, browse archives and preview files. Review each copy or move before "
            "starting it, then follow progress in the operations list. FileCat also supports SFTP, directory "
            "comparison, checksums and bulk renaming. The interface is in English.",
        "Program_Descriptions/English/Char_Desc_2000":
            "FileCat is a free, MIT-licensed file manager for Windows x64. Use side-by-side panels, tabs and "
            "saved workspaces to keep several folders in view. Browse archives and preview text, images and PDF "
            "pages from the file manager. Before copying or moving files, review the source and destination, "
            "then follow individual results in the operations list. FileCat also supports SFTP, directory "
            "comparison, checksum verification and bulk renaming. This listing is for the signed Windows x64 "
            "installer. The interface is in English.",
        "Program_Descriptions/German/Keywords": "Dateimanager, Ordneransichten, Tabs, Dateivorschau, Archive, SFTP",
        "Program_Descriptions/German/Char_Desc_45": "Kostenloser Dateimanager mit mehreren Panels",
        "Program_Descriptions/German/Char_Desc_80":
            "Dateimanager für Windows mit Tabs, Archivansicht und Dateivorschau.",
        "Program_Descriptions/German/Char_Desc_250":
            "FileCat ist ein kostenloser Dateimanager für Windows x64 unter der MIT-Lizenz. Zeigen Sie mehrere "
            "Ordner nebeneinander an, speichern Sie Arbeitsbereiche und durchsuchen Sie Archive. Die Oberfläche "
            "ist auf Englisch.",
        "Program_Descriptions/German/Char_Desc_450":
            "FileCat ist ein kostenloser Dateimanager für Windows x64 unter der MIT-Lizenz. Öffnen Sie mehrere "
            "Ordner nebeneinander oder in Tabs und speichern Sie die Anordnung als Arbeitsbereich. Durchsuchen "
            "Sie Archive, nutzen Sie die Dateivorschau und prüfen Sie vor dem Kopieren oder Verschieben, welche "
            "Dateien am Ziel ankommen. Die Oberfläche ist auf Englisch.",
        "Program_Descriptions/German/Char_Desc_2000":
            "FileCat ist ein kostenloser Dateimanager für Windows x64 unter der MIT-Lizenz. Öffnen Sie mehrere "
            "Ordner nebeneinander oder in Tabs und speichern Sie die Anordnung als Arbeitsbereich. Durchsuchen "
            "Sie Archive und sehen Sie sich Texte, Bilder und PDF-Seiten direkt im Dateimanager an. Prüfen Sie "
            "vor dem Kopieren oder Verschieben Quelle und Ziel und verfolgen Sie den Fortschritt in der "
            "Vorgangsliste. FileCat unterstützt außerdem SFTP, Ordnervergleiche, die Prüfung von Prüfsummen "
            "und das Umbenennen mehrerer Dateien auf einmal. Dieser Eintrag verweist auf den signierten "
            "Installer für Windows x64. Die Oberfläche ist auf Englisch.",
        "Web_Info/Application_URLs/Application_Info_URL": SITE_ORIGIN + "/",
        "Web_Info/Application_URLs/Application_Screenshot_URL": SITE_ORIGIN + WINDOWS_PREVIEW_IMAGE[0],
        "Web_Info/Application_URLs/Application_Icon_URL": SITE_ORIGIN + "/filecat-icon-72.png",
        "Web_Info/Application_URLs/Application_XML_File_URL": f"{SITE_ORIGIN}/{WINDOWS_X64_PAD}",
        "Web_Info/Download_URLs/Primary_Download_URL": f"{SITE_ORIGIN}/releases/{release.version}/{asset.name}",
        "Permissions/Distribution_Permissions":
            "For this catalog entry, link directly to the primary download URL on FileCat.eu. "
            "Please keep the installer on the publisher's server and leave all mirror links empty.",
        "Permissions/EULA": "FileCat is licensed under the MIT license.",
    }
    pad = ET.Element("XML_DIZ_INFO")
    for path, value in fields.items():
        parent = pad
        *sections, field = path.split("/")
        for section in sections:
            child = parent.find(section)
            parent = ET.SubElement(parent, section) if child is None else child
        ET.SubElement(parent, field).text = value
    ET.indent(pad, space="  ")
    return ET.tostring(pad, encoding="utf-8", xml_declaration=True) + b"\n"


def latest_download_redirects(releases: list[Release]) -> str:
    """Use published assets from the newest-first release list."""
    redirects = []
    for suffix, stable_only, description in (
        ("x86_64.AppImage", False, "latest published x86_64 AppImage"),
        ("win-x64-setup.exe", True, "latest stable Windows x64 installer"),
    ):
        alias = f"FileCat-{suffix}"
        pattern = alias.replace(".", r"\.")
        for release in releases:
            if stable_only and is_prerelease(release.version):
                continue
            name = f"FileCat-{release.version}-{suffix}"
            if any(item.name == name for item in release.files):
                redirects.append(
                    f"\n# A version-independent URL for the {description}.\n"
                    f"RewriteRule ^download/latest/{pattern}$ /releases/{release.version}/{name} [R=302,L]\n"
                    'Header always set Cache-Control "no-store" '
                    f'"expr=%{{REQUEST_URI}} == \'/download/latest/{alias}\'"\n'
                )
                break
    return "".join(redirects)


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
        self.pages = [page for page in PAGE_TITLES if page not in without]
        self.site: Site | None = None
        self.images: dict[str, Path] = {}
        self.video_files: dict[str, Path] = {}
        self.page_assets = {name: lf_text(CONTENT / name) for name in ("site.css", "heading-links.js")}

    def page_asset_url(self, name: str) -> str:
        version = hashlib.sha256(self.page_assets[name].encode("utf-8")).hexdigest()[:12]
        return f"/{name}?v={version}"

    # navigation and page frame

    def nav(self) -> list[tuple[str, str, str]]:
        items = [("releases", "Releases", "/releases/")]
        items += [(page, PAGE_TITLES[page], f"/{page}/") for page in self.pages]
        return items

    def social_preview(self, current: str, url: str, title: str, description: str) -> str:
        image = SOCIAL_PREVIEW_IMAGES.get(current)
        if image is None:
            return ""
        src, alt = image
        if src.startswith("/videos/"):
            if src.lstrip("/") not in self.video_files:
                raise BuildError(f"{src}: video poster is missing")
            picture = {"src": src, "width": 1280, "height": 720}
            image_type = "image/jpeg"
        else:
            picture = self.resolve_image(src, alt)
            image_type = "image/png"
        properties = {
            "type": "website",
            "site_name": "FileCat",
            "url": url,
            "title": title,
            "description": description,
            "image": SITE_ORIGIN + picture["src"],
            "image:type": image_type,
            "image:width": picture["width"],
            "image:height": picture["height"],
            "image:alt": alt,
        }
        return "".join(f'<meta property="og:{key}" content="{esc(str(value))}">\n'
                       for key, value in properties.items())

    def frame(self, title: str, main: str, current: str, path: str, description: str,
              counter_script: bool = False, head_extra: str = "") -> str:
        links = []
        for key, label, href in self.nav():
            current_attr = ' aria-current="page"' if key == current else ""
            links.append(f'<li><a href="{href}"{current_attr}>{esc(label)}</a></li>')
        footer = ['FileCat is MIT-licensed. This website uses no cookies or resources from other sites.']
        footer_links = [f'<a href="/{page}/">{PAGE_TITLES[page]}</a>' for page in ("privacy", "security")
                        if page in self.pages]
        if footer_links:
            footer.append(" · ".join(footer_links))
        updated = ""
        if self.updated_at is not None:
            at = self.updated_at.astimezone(timezone.utc)
            stamp = at.strftime("%Y-%m-%dT%H:%M:%SZ")
            shown = f"{at.day} {MONTHS[at.month - 1]} {at.year}, {at.hour:02}:{at.minute:02}:{at.second:02} UTC"
            updated = f'<time class="site-updated" datetime="{stamp}">Updated {shown}</time>\n'
        script = '<script src="/download/live-counts.js" defer></script>\n' if counter_script else ''
        url = SITE_ORIGIN + path
        return (
            "<!DOCTYPE html>\n"
            '<html lang="en">\n'
            "<head>\n"
            '<meta charset="utf-8">\n'
            '<meta name="viewport" content="width=device-width, initial-scale=1">\n'
            '<meta name="color-scheme" content="light dark">\n'
            f"<title>{esc(title)}</title>\n"
            f'<meta name="description" content="{esc(description)}">\n'
            f'<link rel="canonical" href="{esc(url)}">\n'
            f"{self.social_preview(current, url, title, description)}"
            '<link rel="icon" href="/favicon.ico">\n'
            f'<link rel="stylesheet" href="{self.page_asset_url("site.css")}">\n'
            f'<script src="{self.page_asset_url("heading-links.js")}" defer></script>\n'
            f"{script}"
            f"{head_extra}"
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
                raise BuildError(f"--without takes one of {', '.join(PAGE_TITLES)} instead of {page!r}")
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
        for name, text in self.page_assets.items():
            site.write(name, text)
        site.write("favicon.ico", favicon(self.repo))
        site.copy("filecat-icon-72.png", self.repo / "docs" / "images" / "filecat-icon-72.png")
        site.write(".htaccess", lf_text(CONTENT / "htaccess") + latest_download_redirects(releases))

        self.terminal_page()
        self.releases_index(releases)
        for release in releases:
            self.release_page(release)
        if self.live_counts:
            template = lf_text(CONTENT / "counter.php")
            allowlist = "\n".join(
                f"    '{id_}' => '/{path}'," for path, id_ in sorted(self.live_count_ids.items()))
            site.write("download/counter.php", template.replace("/* FILECAT_ALLOWLIST */", allowlist))
            site.write("download/live-counts.js", lf_text(CONTENT / "live-counts.js"))
        stable_release = next((release for release in releases if not is_prerelease(release.version)), None)
        self.home(releases, contact, stable_release)
        self.video_pages()
        for doc, page in DOC_PAGES.items():
            if page in self.pages:
                self.document(doc, page, stable_release if page == "download" else None)
        if self.update_version:
            self.update_files(releases)
        self.images.setdefault("screenshots/ubuntu/ClassicDark.png",
                               self.repo / "docs" / "screenshots" / "ubuntu" / "ClassicDark.png")
        for rel, source in sorted(self.images.items()):
            site.copy(rel, source)
        for rel, source in sorted(self.video_files.items()):
            site.copy(rel, source)

        copied = {f"releases/{r.version}/{item.name}" for r in releases for item in r.files}
        self.search_files(site.paths - copied)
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

    def home(self, releases: list[Release], contact: str, stable_release: Release | None):
        downloads = []
        if stable_release is not None:
            version = stable_release.version
            names = {item.name for item in stable_release.files}
            for suffix, label, attributes in (
                ("setup.exe", "Download for Windows x64", ' class="home-download-primary"'),
                ("portable.zip", "Portable ZIP", ' aria-label="Portable ZIP for Windows x64"'),
            ):
                name = f"FileCat-{version}-win-x64-{suffix}"
                if name in names:
                    path = f"/releases/{version}/{name}"
                    href = self._site_link(path, "", path)
                    if href is not None:
                        downloads.append(f'<a href="{esc(href)}"{attributes}>{label}</a>')
        if releases:
            newest = releases[0]
            parts = [f'<strong>Newest release:</strong> <a href="/releases/{esc(newest.version)}/">FileCat '
                     f"{esc(newest.version)}</a>, released {newest.date}. Read its notes and check the files' "
                     "SHA-256 on its page before you install."]
            links = []
            if "download" in self.pages:
                label = "All download options" if downloads else "Download FileCat"
                links.append(f'<a href="/download/">{label}</a>')
                links.append('<a href="/download/#install-with-winget-on-windows-11-x64">WinGet</a>')
            links.append(f'<a href="/releases/{esc(newest.version)}/#packed-sources">Source code (MIT)</a>')
            links.append('<a href="/releases/">All releases</a>')
            release_html = f'<p class="release-line">{parts[0]} {" · ".join(links)}</p>'
        else:
            release_html = ('<p class="release-line"><strong>The first release on this website is being '
                            "prepared.</strong> Every release will have its own page, listed under "
                            '<a href="/releases/">Releases</a>, with its notes, every file with its size and '
                            "SHA-256, and FileCat's packed sources.</p>")
        if downloads:
            release_html = f'<p class="home-downloads">{" ".join(downloads)}</p>\n{release_html}'
        security = ('as the <a href="/security/">security policy</a> describes' if "security" in self.pages
                    else "by email")
        contact_html = (f'<p class="contact"><strong>Contact:</strong> {esc(contact)}, for questions, problems and '
                        f"privacy concerns. FileCat has no public issue tracker. Report a security problem privately, "
                        f"{security}.</p>")
        text = (CONTENT / "home.md").read_text(encoding="utf-8")
        videos = {
            "video1": self.video_embed("video1"),
            "video2": self.video_embed("video2"),
        }
        document = self.render(text, None, {"release": release_html, "contact": contact_html, **videos}, images=True)
        if document.directives_used != {"release", "contact", "video1", "video2"}:
            raise BuildError("eng/website/content/home.md must hold the release, contact and video paragraphs")
        main = document.html.replace("</h1>\n<p>", '</h1>\n<p class="tagline">', 1)
        self.site.write("index.html", self.frame(
            "FileCat – Free multi-panel file manager for Windows, Linux and macOS",
            main, "home", "/",
            "A free, open-source file manager with dockable panels, archive browsing and built-in viewers. "
            "Windows x64 and Linux are stable, with a macOS preview and a terminal edition."))

    def terminal_page(self):
        text = lf_text(CONTENT / "filecat-tui.md")
        document = self.render(text, None,
                               {"video3": self.video_embed("video3")}, images=True)
        self.site.write("filecat-tui/index.html", self.frame(
            "filecat-tui – Two-panel terminal file manager for SSH", document.html, "terminal", "/filecat-tui/",
            "Use FileCat’s keyboard-driven terminal file manager to review copies, inspect files and browse archives "
            "on Windows, Linux, macOS or over SSH."))

    def video_embed(self, name: str, *, watch_page: bool = False) -> str:
        """Use local, captioned video assets when a completed edit is present."""
        files = {f"videos/{name}{suffix}": self.repo / "docs" / "video" / "exports" / f"{name}{suffix}"
                 for suffix in (".mp4", "-poster.jpg", ".vtt")}
        present = [source.is_file() for source in files.values()]
        if not any(present):
            return ""
        if not all(present):
            raise BuildError(f"{name} needs an MP4, poster and WebVTT captions before the site can use it")
        self.video_files.update(files)
        info = VIDEO_INFO[name]
        title = esc(info["label"])
        watch_link = ("" if watch_page else f'<a href="/videos/{info["slug"]}/">Watch with scene guide</a> · ')
        return (f'<figure class="demo-video"><video controls preload="none" playsinline width="1280" height="720" '
                f'poster="/videos/{name}-poster.jpg" aria-label="{title}">'
                f'<source src="/videos/{name}.mp4" type="video/mp4">'
                f'<track src="/videos/{name}.vtt" kind="captions" srclang="en" label="English" default>'
                f'<a href="/videos/{name}.mp4">Watch {title}</a></video>'
                f'<figcaption><strong>{title}</strong> · {info["runtime"]} · Silent recording with English action '
                f'captions. {watch_link}<a href="/videos/{name}.mp4">MP4</a> · '
                f'<a href="/videos/{name}.vtt">Caption file</a></figcaption></figure>')

    def video_pages(self):
        """Give each video a prominent, descriptive watch page and stable search metadata."""
        for name, info in VIDEO_INFO.items():
            if f"videos/{name}.mp4" not in self.video_files:
                continue
            document = self.render(lf_text(CONTENT / f"{name}.md"), None,
                                   {"video": self.video_embed(name, watch_page=True)})
            if document.directives_used != {"video"}:
                raise BuildError(f"eng/website/content/{name}.md must hold the video")
            path = f'/videos/{info["slug"]}/'
            video = {"@context": "https://schema.org", "@type": "VideoObject", "name": info["title"],
                     "description": info["description"], "thumbnailUrl": f"{SITE_ORIGIN}/videos/{name}-poster.jpg",
                     "uploadDate": VIDEO_FIRST_PUBLISHED, "duration": info["duration"],
                     "contentUrl": f"{SITE_ORIGIN}/videos/{name}.mp4", "url": SITE_ORIGIN + path,
                     "inLanguage": "en"}
            payload = json.dumps(video, ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/")
            structured = f'<script type="application/ld+json">{payload}</script>\n'
            self.site.write(f'videos/{info["slug"]}/index.html', self.frame(
                info["title"] + " | FileCat", document.html, name, path, info["description"],
                head_extra=structured))

    def render(self, text: str, doc: str | None, directives=None, images: bool = False) -> md.Document:
        try:
            return md.render(text, resolve_link=self.link_resolver(doc),
                             resolve_image=self.resolve_image if images else None, directives=directives)
        except md.MarkdownError as error:
            raise BuildError(f"{doc or 'eng/website/content/home.md'}: {error}") from None

    def document(self, doc: str, page: str, stable_release: Release | None = None):
        text = (self.repo / doc).read_text(encoding="utf-8")
        if page == "download" and (marker := DOWNLOAD_RELEASE_RE.search(text)):
            if stable_release is None:
                raise BuildError("the download guide needs a stable release in this build")
            baseline = marker[1]
            prefix = f"{SITE_ORIGIN}/releases/{baseline}/"
            current = f"{SITE_ORIGIN}/releases/{stable_release.version}/"
            links = re.compile(re.escape(prefix) + r"([A-Za-z0-9._+~-]*)")
            text = links.sub(lambda match: current + match[1].replace(baseline, stable_release.version), text)
        document = self.render(text, doc)
        title = document.title or PAGE_TITLES[page]
        if "FileCat" not in title:
            title += " · FileCat"
        if page == "download":
            title = "Download FileCat – Windows installer, Linux and macOS"
        self.site.write(f"{page}/index.html", self.frame(title, document.html, page, f"/{page}/",
                                                        DOC_DESCRIPTIONS[page]))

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
        self.site.write("releases/index.html", self.frame(
            "FileCat releases and release notes", "\n".join(lines), "releases", "/releases/",
            "Browse FileCat releases, download desktop and terminal packages, and find source archives and SHA-256 checksums."))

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
        self.site.write(f"{base}/index.html", self.frame(
            f"FileCat {version} – Release notes and downloads", body, "releases", f"/{base}/",
            f"Read the FileCat {version} release notes and download its Windows, Linux and macOS packages, "
            "source archives and SHA-256 checksums.", counter_script=self.live_counts))

    def search_files(self, paths: set[str]):
        pages = {page_url(path) for path in paths if path.endswith(".html")}
        for path in ("index.html", "download/index.html", "filecat-tui/index.html"):
            if path in paths:
                scan = _PageScan()
                scan.feed(lf_text(self.site.root / path))
                pages.update(urlsplit(ref).path for tag, attr, ref in scan.refs
                             if tag == "a" and attr == "href" and urlsplit(ref).path in CHANNEL_PAGES)
        entries = "\n".join(f"  <url><loc>{SITE_ORIGIN}{esc(path)}</loc></url>" for path in sorted(pages))
        self.site.write("sitemap.xml", '<?xml version="1.0" encoding="UTF-8"?>\n'
                        '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n'
                        f"{entries}\n</urlset>\n")
        self.site.write("robots.txt", f"User-agent: *\nDisallow:\n\nSitemap: {SITE_ORIGIN}/sitemap.xml\n")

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
            eligible = sorted((r for r in stable if version_key(r.version) <= version_key(stable_target.version)),
                              key=lambda r: version_key(r.version))
            self.package_manager_files(stable_target, eligible)
            feed = freshcode_release(stable_target)
            self.site.write(FRESHCODE_FEED, json.dumps(feed, indent=2, ensure_ascii=False) + "\n")
            if (pad := windows_x64_pad(stable_target, contact_address(self.repo))) is not None:
                for path in WINDOWS_X64_PAD_PATHS:
                    self.site.write(path, pad)

    @staticmethod
    def scoop_manifest(release: Release) -> str | None:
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
        return json.dumps(body, indent=2) + "\n"

    def package_manager_files(self, target: Release, releases: list[Release]):
        history = [r for r in releases if version_key(r.version) >= version_key(PACKAGE_CHANNEL_FIRST_VERSION)]
        if manifest := self.scoop_manifest(target):
            self.site.write("scoop/filecat.json", manifest)
            self.scoop_bucket([(r, data) for r in history if (data := self.scoop_manifest(r)) is not None])
        self.mise_feed(MISE_TUI, history, (
            ("windows-x64", "win-x64.zip", "filecat-tui.exe"),
            ("linux-x64", "linux-x64.tar.gz", "filecat-tui"),
        ))
        self.mise_feed(f"{MISE_TUI}/macos", history, (
            ("macos-arm64", "osx-arm64.tar.gz", "filecat-tui"),
        ))

    def mise_feed(self, path: str, releases: list[Release], platforms: tuple[tuple[str, str, str], ...]):
        versions = [
            {"version": release.version, "published_at": release.published}
            for release in releases
            if {f"filecat-tui-{release.version}-{suffix}" for _, suffix, _ in platforms}
            .issubset(asset.name for asset in release.files)
        ]
        if not versions:
            return
        config = f'''[tools."http:filecat-tui"]
version = "latest"
version_list_url = "{SITE_ORIGIN}/{path}/versions.json"
version_date_expr = 'map(fromJSON(body).releases, {{ [#.version, #.published_at] }})'
checksum_url = "{SITE_ORIGIN}/releases/{{{{ version }}}}/SHA256SUMS"
'''
        for platform, suffix, binary in platforms:
            config += f'''
[tools."http:filecat-tui".platforms.{platform}]
url = "{SITE_ORIGIN}/releases/{{{{ version }}}}/filecat-tui-{{{{ version }}}}-{suffix}"
bin = "{binary}"
'''
        self.site.write(f"{path}/mise.toml", config)
        self.site.write(f"{path}/versions.json", json.dumps({"releases": versions}, indent=2) + "\n")

    def scoop_bucket(self, history: list[tuple[Release, str]]):
        if not history:
            return
        # Build a separate, deterministic Git history from the public manifests. The web server only needs
        # static files. Uploading the Git database itself could expose configuration or private objects.
        with tempfile.TemporaryDirectory(prefix="filecat-scoop-") as temp:
            bare = Path(temp)
            isolated = {"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": os.devnull}
            git(bare, "init", "--bare", "--initial-branch=main", "--object-format=sha1", "--template=", ".",
                env=isolated)
            git(bare, "config", "core.looseCompression", "0", env=isolated)
            tip = None
            for release, manifest in history:
                blob = git(bare, "hash-object", "-w", "--stdin", input_bytes=manifest.encode("utf-8"), env=isolated)
                bucket = git(bare, "mktree", input_bytes=f"100644 blob {blob}\tfilecat.json\n".encode("ascii"),
                             env=isolated)
                tree = git(bare, "mktree", input_bytes=f"040000 tree {bucket}\tbucket\n".encode("ascii"), env=isolated)
                identity = {f"GIT_{role}_{key}": value for role in ("AUTHOR", "COMMITTER")
                            for key, value in (("NAME", "FileCat Releases"), ("EMAIL", "releases@filecat.eu"),
                                               ("DATE", f"@{release.tag_time} +0000"))}
                parent = ("-p", tip) if tip is not None else ()
                tip = git(bare, "-c", "commit.gpgsign=false", "commit-tree", tree, *parent,
                          "-m", f"FileCat {release.version}", env=isolated | identity)
            git(bare, "update-ref", "refs/heads/main", tip, env=isolated)
            git(bare, "update-server-info", env=isolated)
            for path in ("HEAD", "info/refs", "objects/info/packs", "refs/heads/main"):
                self.site.copy(f"{SCOOP_BUCKET}/{path}", bare / path)
            for obj in sorted((bare / "objects").glob("[0-9a-f][0-9a-f]/*")):
                self.site.copy(f"{SCOOP_BUCKET}/{obj.relative_to(bare).as_posix()}", obj)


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
            if path in CHANNEL_PAGES and tag == "a" and attr == "href" and not parts.fragment:
                # The Linux package channels publish their landing pages independently.
                continue
            if target not in files:
                problems.append(f"{rel}: {attr}={ref!r} points at {target}, which the site does not have")
                continue
            if parts.fragment and target.endswith(".html") and parts.fragment not in scans[target].ids:
                problems.append(f"{rel}: {ref!r}: {target} has no id {parts.fragment!r}")
    allowed = {"index.html"} | {path for path in CONTACT_PAGES if path.partition("/")[0] in pages}
    allowed.update(files.intersection(WINDOWS_X64_PAD_PATHS))
    for rel in sorted(files - set(copied)):
        if rel in WINDOWS_X64_PAD_PATHS or rel.endswith(TEXT_SUFFIXES) or rel.rsplit("/", 1)[-1] in ("SHA256SUMS", ".htaccess"):
            text = (root / rel).read_bytes().decode("utf-8", "replace")
            if contact in text and rel not in allowed:
                problems.append(f"{rel}: shows the contact address outside the home, privacy, security and support pages "
                                "or the Windows x64 PAD feeds")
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
                        help="also write the release update indexes and package manager feeds")
    parser.add_argument("--updated-at", type=utc_stamp, metavar="YYYY-MM-DDTHH:MM:SSZ",
                        help="UTC time shown in each page header; required when publishing HTML")
    parser.add_argument("--download-counts", type=Path, metavar="SNAPSHOT",
                        help="offline aggregate HTTP-log snapshot for per-file release counts")
    parser.add_argument("--live-download-counts", action="store_true",
                        help="route website release links through the private MySQL backed live counter")
    parser.add_argument("--without", action="append", default=[], metavar="PAGE",
                        help="leave out a documentation page")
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
