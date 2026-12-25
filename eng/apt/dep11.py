#!/usr/bin/env python3
"""Add an AppStream DEP-11 catalog to an aptly-published FileCat APT snapshot.

Software centers such as GNOME Software and KDE Discover find the applications of an APT repository
through its DEP-11 index: `COMPONENT/dep11/Components-ARCH.yml` and icon tarballs, uncompressed and
gzipped, listed in the suite's signed Release file. aptly does not write that index, so
build-website-snapshot.sh runs this script after `aptly publish` and before the Release files are
signed:

    python3 dep11.py --root EXTRACTED_PACKAGE --package filecat --dists SITE/dists \\
        --media-dir SITE/media --media-url https://www.filecat.eu/apt/media --suite noble --suite resolute

EXTRACTED_PACKAGE holds the package's /usr/share/metainfo, /usr/share/applications and
/usr/share/icons. The script turns the package's AppStream metainfo into one catalog component the
way appstream-generator does: it adds the package name, cached icons in the icon tarballs, a remote
icon under --media-url, the categories and MIME types of the desktop entry the component launches,
and collapses the description's source layout. `appstreamcli convert` (from the `appstream`
package) writes the YAML, so the index has exactly the form libappstream reads. Each new index also
gets by-hash copies and entries in all four hash lists of the suite's Release file.
"""

from __future__ import annotations

import argparse
import gzip
import hashlib
import io
import re
import subprocess
import sys
import tarfile
import tempfile
import xml.etree.ElementTree as ET
from collections.abc import Callable
from copy import deepcopy
from pathlib import Path
from urllib.parse import urljoin, urlsplit

ICON_SIZES = (48, 64, 128)
RELEASE_HASHES = (("MD5Sum", "md5"), ("SHA1", "sha1"), ("SHA256", "sha256"), ("SHA512", "sha512"))
# Desktop-entry categories that name a toolkit or desktop rather than what the application does;
# appstream-generator leaves them out of the catalog.
IGNORED_CATEGORIES = {"Application", "GNOME", "GTK", "GUI", "Java", "KDE", "LXQt", "Motif", "Qt", "XFCE"}
XML_LANG = "{http://www.w3.org/XML/1998/namespace}lang"
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


class Dep11Error(Exception):
    """The package or the snapshot cannot carry a valid DEP-11 catalog."""


class PackageCatalog:
    """The catalog component and icons for one package, shared by every suite."""

    def __init__(self, component: ET.Element, icon_name: str, icons: dict[int, bytes]):
        self.component = component
        self.icon_name = icon_name
        self.icons = icons

    @property
    def id(self) -> str:
        return self.component.findtext("id", "")


# ------------------------------------------------------------------------------------------------ the package


def read_desktop_entry(path: Path) -> dict[str, str]:
    """The keys of a desktop file's [Desktop Entry] group (localized keys keep their [lang] suffix)."""
    keys: dict[str, str] = {}
    group = None
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("[") and line.endswith("]"):
            group = line[1:-1]
        elif group == "Desktop Entry" and "=" in line:
            key, value = line.split("=", 1)
            keys.setdefault(key.strip(), value.strip())
    return keys


def desktop_list(value: str | None) -> list[str]:
    return [item.strip() for item in re.split(r"(?<!\\);", value or "") if item.strip()]


def png_size(data: bytes) -> tuple[int, int]:
    if data[:8] != PNG_SIGNATURE or data[12:16] != b"IHDR":
        raise Dep11Error("an icon is not a PNG image")
    return int.from_bytes(data[16:20], "big"), int.from_bytes(data[20:24], "big")


def _collapse(text: str | None) -> str | None:
    return re.sub(r"\s+", " ", text) if text else text


def _normalize_block(block: ET.Element) -> None:
    """One paragraph or list item on a single line, as AppStream reads metainfo descriptions."""
    for node in block.iter():
        node.text = _collapse(node.text)
        if node is not block:
            node.tail = _collapse(node.tail)
    block.text = (block.text or "").lstrip() or None
    if len(block):
        last = block[-1]
        if last.tail:
            last.tail = last.tail.rstrip() or None
        elif last.text and not len(last):
            last.text = last.text.rstrip() or None
    elif block.text:
        block.text = block.text.rstrip() or None


def normalize_description(description: ET.Element) -> None:
    for node in description.iter():
        if XML_LANG in node.attrib:
            raise Dep11Error("translated descriptions are not converted yet; extend dep11.py first")
    description.text = None
    for block in description:
        block.tail = None
        if block.tag == "p":
            _normalize_block(block)
        elif block.tag in ("ul", "ol"):
            block.text = None
            for item in block:
                if item.tag != "li":
                    raise Dep11Error(f"a description list holds <{item.tag}> instead of <li>")
                item.tail = None
                _normalize_block(item)
        else:
            raise Dep11Error(f"a description holds <{block.tag}>, which AppStream does not allow there")


def _child(parent: ET.Element, tag: str) -> ET.Element:
    found = parent.find(tag)
    if found is None:
        found = ET.SubElement(parent, tag)
    return found


def read_package(root: Path, package: str) -> PackageCatalog:
    """Build the catalog component for the application in an extracted package tree."""
    metainfo_dir = root / "usr/share/metainfo"
    found = sorted(metainfo_dir.glob("*.metainfo.xml")) + sorted(metainfo_dir.glob("*.appdata.xml"))
    if len(found) != 1:
        raise Dep11Error(f"expected one AppStream metainfo file in /usr/share/metainfo, found {len(found)}")
    component = ET.parse(found[0]).getroot()
    if component.tag != "component" or component.get("type") not in ("desktop-application", "desktop"):
        raise Dep11Error(f"{found[0].name} does not describe a desktop application")
    component.set("type", "desktop-application")
    component.tail = None
    for tag in ("id", "name", "summary", "description"):
        if not (component.find(tag) is not None and "".join(component.find(tag).itertext()).strip()):
            raise Dep11Error(f"{found[0].name} has no <{tag}>")
    existing = component.findtext("pkgname")
    if existing is not None and existing.strip() != package:
        raise Dep11Error(f"{found[0].name} names package {existing.strip()!r}, not {package!r}")

    launchables = [node.text.strip() for node in component.findall("launchable")
                   if node.get("type") == "desktop-id" and node.text and node.text.strip()]
    if len(launchables) != 1:
        raise Dep11Error(f"{found[0].name} needs exactly one desktop-id launchable")
    desktop_path = root / "usr/share/applications" / launchables[0]
    if not desktop_path.is_file():
        raise Dep11Error(f"the package has no /usr/share/applications/{launchables[0]}")
    desktop = read_desktop_entry(desktop_path)
    if desktop.get("Type") != "Application":
        raise Dep11Error(f"{launchables[0]} is not an application entry")
    if desktop.get("NoDisplay", "").lower() == "true" or desktop.get("Hidden", "").lower() == "true":
        raise Dep11Error(f"{launchables[0]} is hidden, so software centers would not show it")
    icon_name = desktop.get("Icon", "")
    if not re.fullmatch(r"[A-Za-z0-9._-]+", icon_name):
        raise Dep11Error(f"{launchables[0]} needs a theme icon name, not {icon_name!r}")

    normalize_description(component.find("description"))

    for node in component.findall("pkgname") + component.findall("icon"):
        component.remove(node)
    if component.find("categories") is None:
        categories = [name for name in desktop_list(desktop.get("Categories"))
                      if name not in IGNORED_CATEGORIES and not name.startswith("X-")]
        if categories:
            element = ET.SubElement(component, "categories")
            for name in categories:
                ET.SubElement(element, "category").text = name
    if component.find("keywords") is None and desktop_list(desktop.get("Keywords")):
        element = ET.SubElement(component, "keywords")
        for word in desktop_list(desktop.get("Keywords")):
            ET.SubElement(element, "keyword").text = word
    mime_types = desktop_list(desktop.get("MimeType"))
    if mime_types:
        provides = _child(component, "provides")
        present = {node.text for node in provides.findall("mediatype")}
        for mime_type in mime_types:
            if mime_type not in present:
                ET.SubElement(provides, "mediatype").text = mime_type

    icons: dict[int, bytes] = {}
    cached_name = f"{package}_{icon_name}.png"
    ET.SubElement(component, "icon", type="stock").text = icon_name
    for size in ICON_SIZES:
        path = root / f"usr/share/icons/hicolor/{size}x{size}/apps/{icon_name}.png"
        if not path.is_file():
            raise Dep11Error(f"the package has no {size}x{size} hicolor icon {icon_name}.png")
        data = path.read_bytes()
        if png_size(data) != (size, size):
            raise Dep11Error(f"{path.relative_to(root).as_posix()} is {png_size(data)}, not {size}x{size}")
        icons[size] = data
        ET.SubElement(component, "icon", type="cached", width=str(size), height=str(size)).text = cached_name
    ET.SubElement(component, "pkgname").text = package
    return PackageCatalog(component, cached_name, icons)


def publish_remote_icon(catalog: PackageCatalog, media_dir: Path, media_url: str, size: int = 128) -> str:
    """Store the largest icon for download and list it as a remote icon.

    Ubuntu's APT configuration downloads no icon tarballs by default, so its clients show the remote
    icons that Ubuntu's own catalog also carries. The path holds the icon's digest, so a changed icon
    gets a new URL and clients never keep a stale copy."""
    if not media_url.startswith("https://"):
        raise Dep11Error(f"the media URL must use https: {media_url!r}")
    data = catalog.icons[size]
    relative = f"{catalog.id}/{digest('sha256', data)[:16]}/icons/{size}x{size}/{catalog.icon_name}"
    target = media_dir / relative
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(data)
    url = f"{media_url.rstrip('/')}/{relative}"
    ET.SubElement(catalog.component, "icon", type="remote", width=str(size), height=str(size)).text = url
    return url


# ------------------------------------------------------------------------------------------------ the catalog


def catalog_media(component: ET.Element) -> list[ET.Element]:
    return (component.findall("icon[@type='remote']")
            + component.findall("screenshots/screenshot/image")
            + component.findall("screenshots/screenshot/video"))


def catalog_xml(catalog: PackageCatalog, origin: str) -> bytes:
    collection = ET.Element("components", version="1.0", origin=origin)
    component = deepcopy(catalog.component)
    collection.append(component)
    media = catalog_media(component)
    if media:
        first = urlsplit(media[0].text or "")
        if first.scheme in ("http", "https") and first.netloc:
            base = f"{first.scheme}://{first.netloc}/"
            if all(node.text and node.text.startswith(base) for node in media):
                # Set the base explicitly so a reader cannot inherit it from another APT catalog.
                collection.set("media_baseurl", base)
                for node in media:
                    node.text = node.text.removeprefix(base)
    return ET.tostring(collection, encoding="utf-8", xml_declaration=True)


def convert_with_appstreamcli(xml: bytes, appstreamcli: str = "appstreamcli") -> bytes:
    """Let libappstream write the YAML, then read it back to make sure libappstream accepts it."""
    with tempfile.TemporaryDirectory(prefix="filecat-dep11-") as temp:
        source, target, check = (Path(temp, name) for name in ("catalog.xml", "catalog.yml", "check.xml"))
        source.write_bytes(xml)
        for arguments in (("--format=yaml", source, target), ("--format=xml", target, check)):
            try:
                result = subprocess.run([appstreamcli, "convert", *map(str, arguments)],
                                        capture_output=True, text=True, check=False)
            except FileNotFoundError:
                raise Dep11Error(f"{appstreamcli} is missing; install the appstream package") from None
            if result.returncode != 0 or not arguments[2].is_file():
                message = (result.stderr or result.stdout).strip()
                raise Dep11Error(f"appstreamcli convert {arguments[0]} failed: {message}")
            if arguments[2] == target:
                collection = ET.fromstring(xml)
                media_base = collection.get("media_baseurl", "")
                if not media_base:
                    continue
                # Some libappstream versions serialize remote icons as absolute URLs even when the
                # catalog carries a media base. Other readers then prepend that base a second time.
                data = target.read_bytes()
                base = media_base.encode("utf-8")
                header = data.split(b"\n---\n", 1)[0].splitlines()
                if b"MediaBaseUrl: " + base not in header:
                    raise Dep11Error("the converted DEP-11 catalog lost its media base URL")
                relative = re.sub(rb"(?m)^( +(?:- )?url: ['\"]?)" + re.escape(base), rb"\1", data)
                target.write_bytes(relative)
        checked = ET.parse(check).getroot().find("component")
        expected = collection.find("component")
        if expected is None or checked is None or any(
            checked.findtext(tag) != expected.findtext(tag) for tag in ("id", "pkgname")
        ):
            raise Dep11Error("the converted DEP-11 catalog does not read back as the same component")
        expected_urls = [urljoin(media_base, node.text or "") for node in catalog_media(expected)]
        if [node.text for node in catalog_media(checked)] != expected_urls:
            raise Dep11Error("the converted DEP-11 catalog changed a media URL")
        return target.read_bytes()


def gzip_bytes(data: bytes) -> bytes:
    """Reproducible gzip: no file name and no time stamp in the header."""
    out = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=out, mtime=0, compresslevel=9) as stream:
        stream.write(data)
    return out.getvalue()


def icon_tarball(name: str, data: bytes) -> bytes:
    """One icon at the archive root, which AppStream unpacks into its icon cache for the catalog's origin."""
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.USTAR_FORMAT) as tar:
        info = tarfile.TarInfo(name)
        info.size = len(data)
        info.mode = 0o644
        info.mtime = 0
        tar.addfile(info, io.BytesIO(data))
    return raw.getvalue()


def catalog_files(catalog: PackageCatalog, origin: str, component: str, architecture: str,
                  convert: Callable[[bytes], bytes]) -> dict[str, bytes]:
    """The DEP-11 files of one suite, by their path below dists/SUITE/.

    Each index comes uncompressed and gzipped. APT only fetches an index whose uncompressed name is
    listed in Release (its MetaKey), then downloads the best compressed variant listed there."""
    yaml = convert(catalog_xml(catalog, origin))
    header = yaml.split(b"\n---\n", 1)[0]
    if not yaml.startswith(b"---\nFile: DEP-11\n") or f"\nOrigin: {origin}\n".encode() not in header + b"\n":
        raise Dep11Error("the converted catalog has no DEP-11 header for this origin")
    indexes = {f"{component}/dep11/Components-{architecture}.yml": yaml}
    for size in ICON_SIZES:
        indexes[f"{component}/dep11/icons-{size}x{size}.tar"] = icon_tarball(catalog.icon_name, catalog.icons[size])
    files = {}
    for path, data in indexes.items():
        files[path] = data
        files[f"{path}.gz"] = gzip_bytes(data)
    return files


# ------------------------------------------------------------------------------------------------ the suite


def digest(algorithm: str, data: bytes) -> str:
    return hashlib.new(algorithm, data, usedforsecurity=False).hexdigest()


def parse_release(text: str) -> list[list[str]]:
    """A Release file's single paragraph as fields, each its first line plus continuation lines."""
    fields: list[list[str]] = []
    for line in text.splitlines():
        if not line.strip():
            raise Dep11Error("a Release file has a blank line")
        if line[0] in " \t":
            if not fields:
                raise Dep11Error("a Release file starts with a continuation line")
            fields[-1].append(line)
        elif ":" in line:
            fields.append([line])
        else:
            raise Dep11Error(f"a Release file has an unreadable line: {line!r}")
    return fields


def release_value(fields: list[list[str]], name: str) -> str | None:
    for field in fields:
        key, _, value = field[0].partition(":")
        if key == name:
            return value.strip()
    return None


def add_release_entries(release: Path, files: dict[str, bytes]) -> None:
    """List each file in every hash list, in aptly's layout; files listed before are replaced."""
    fields = parse_release(release.read_text(encoding="utf-8"))
    names = [field[0].partition(":")[0] for field in fields]
    for name, algorithm in RELEASE_HASHES:
        if name not in names:
            raise Dep11Error(f"{release} has no {name} list")
        field = fields[names.index(name)]
        if field[0].partition(":")[2].strip():
            raise Dep11Error(f"{release} has a value on the {name} line itself")
        entries: dict[str, tuple[str, int]] = {}
        for line in field[1:]:
            parts = line.split()
            if len(parts) != 3 or not parts[1].isdigit():
                raise Dep11Error(f"{release} has an unreadable {name} entry: {line!r}")
            entries[parts[2]] = (parts[0], int(parts[1]))
        for path, data in files.items():
            entries[path] = (digest(algorithm, data), len(data))
        field[1:] = [f" {hash_value} {size:>8} {path}" for path, (hash_value, size) in sorted(entries.items())]
    release.write_bytes("".join(line + "\n" for field in fields for line in field).encode("utf-8"))


def add_catalog(dists: Path, suite: str, catalog: PackageCatalog, *, component: str = "main",
                architecture: str = "amd64", origin_prefix: str = "filecat",
                convert: Callable[[bytes], bytes] = convert_with_appstreamcli) -> list[str]:
    """Write one suite's DEP-11 files, their by-hash copies and Release entries. Returns the new paths."""
    suite_dir = dists / suite
    release = suite_dir / "Release"
    if not release.is_file():
        raise Dep11Error(f"{release} is missing")
    fields = parse_release(release.read_text(encoding="utf-8"))
    for name, wanted in (("Components", component), ("Architectures", architecture)):
        if wanted not in (release_value(fields, name) or "").split():
            raise Dep11Error(f"{release} does not list {wanted} in {name}")
    files = catalog_files(catalog, f"{origin_prefix}-{suite}-{component}", component, architecture, convert)
    by_hash = (release_value(fields, "Acquire-By-Hash") or "").lower() == "yes"
    written = []
    for path, data in files.items():
        target = suite_dir / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        written.append(target.relative_to(dists).as_posix())
        if by_hash:
            for name, algorithm in RELEASE_HASHES:
                copy = target.parent / "by-hash" / name / digest(algorithm, data)
                copy.parent.mkdir(parents=True, exist_ok=True)
                copy.write_bytes(data)
    add_release_entries(release, files)
    return written


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--root", type=Path, required=True, help="the extracted package tree")
    parser.add_argument("--package", required=True, help="the Debian package name")
    parser.add_argument("--dists", type=Path, required=True, help="the snapshot's dists directory")
    parser.add_argument("--suite", action="append", required=True, help="a suite to add the catalog to")
    parser.add_argument("--component", default="main")
    parser.add_argument("--architecture", default="amd64")
    parser.add_argument("--origin-prefix", default="filecat",
                        help="the catalog origin is PREFIX-SUITE-COMPONENT, which names its icon cache")
    parser.add_argument("--media-dir", type=Path, help="where to store the remote icon, served at --media-url")
    parser.add_argument("--media-url", help="the https URL of --media-dir")
    parser.add_argument("--appstreamcli", default="appstreamcli")
    args = parser.parse_args(argv)
    if (args.media_dir is None) != (args.media_url is None):
        parser.error("--media-dir and --media-url go together")
    try:
        catalog = read_package(args.root, args.package)
        if args.media_dir is not None:
            print(f"remote icon: {publish_remote_icon(catalog, args.media_dir, args.media_url)}")
        for suite in args.suite:
            written = add_catalog(args.dists, suite, catalog, component=args.component,
                                  architecture=args.architecture, origin_prefix=args.origin_prefix,
                                  convert=lambda xml: convert_with_appstreamcli(xml, args.appstreamcli))
            print(f"{suite}: DEP-11 catalog for {catalog.id} in {len(written)} files, listed in Release")
    except Dep11Error as error:
        print(f"dep11.py: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
