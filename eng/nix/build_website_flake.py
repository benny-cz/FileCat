#!/usr/bin/env python3
"""Build the FileCat.eu Nix preview from an already verified release directory."""

import argparse
import base64
from datetime import datetime, timezone
import gzip
import hashlib
import io
import json
from pathlib import Path
import re
import tarfile


HERE = Path(__file__).resolve().parent
GUARD_RULE = HERE.parent / "TerminalHostComparison/filecat-launch-guard.tmpfiles.conf"
FLAKE_FILES = ("appimage.nix", "flake.lock", "flake.nix", "flatpak-bridge.nix", "module.nix", "test-flatpak-bridge.nix",
               "test.nix")


def sha256_file(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def verified_hash(release: Path, version: str, name: str) -> str:
    """The Nix hash of a file of the release, checked against the release's manifests."""
    manifest_path = release / f"FileCat-{version}-linux-assets.json"
    file_path = release / name
    manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    if manifest["Version"] != version or manifest["Platform"] != "linux":
        raise ValueError(f"{manifest_path.name} does not describe FileCat {version} for Linux")

    checksums = {}
    for line in (release / "SHA256SUMS").read_text(encoding="utf-8").splitlines():
        listed, file = line.split("  ", 1)
        if file in checksums or not re.fullmatch(r"[0-9a-f]{64}", listed):
            raise ValueError(f"Invalid or duplicate SHA256SUMS entry for {file}")
        checksums[file] = listed
    entries = [entry for entry in manifest["Files"] if entry["Name"] == name]
    if len(entries) != 1:
        raise ValueError(f"Expected exactly one entry for {name}")
    entry = entries[0]
    digest = sha256_file(file_path)
    if (
        checksums.get(manifest_path.name) != sha256_file(manifest_path)
        or checksums.get(name) != digest
        or entry["SHA256"].lower() != digest
        or entry["Bytes"] != file_path.stat().st_size
    ):
        raise ValueError(f"{name} does not match the published release manifests")
    return "sha256-" + base64.b64encode(bytes.fromhex(digest)).decode("ascii")


def flake_archive(release_info: dict[str, str]) -> bytes:
    contents = {name: (HERE / name).read_bytes() for name in FLAKE_FILES}
    contents["release.json"] = (json.dumps(release_info, indent=2) + "\n").encode("utf-8")

    output = io.BytesIO()
    with gzip.GzipFile(fileobj=output, mode="wb", mtime=0) as compressed:
        with tarfile.open(fileobj=compressed, mode="w") as archive:
            for name, data in sorted(contents.items()):
                # Normalize line endings for byte-identical archives on Linux and Windows.
                data = data.replace(b"\r\n", b"\n")
                entry = tarfile.TarInfo(f"filecat-nix/{name}")
                entry.size = len(data)
                archive.addfile(entry, io.BytesIO(data))
    return output.getvalue()


def build(release: Path, version: str, output: Path, stamp: datetime) -> None:
    image = f"FileCat-{version}-x86_64.AppImage"
    release_info = {"version": version, "appImageHash": verified_hash(release, version, image)}
    # After 1.2.0 a release also has the launch service of FileCat's Flatpak.
    has_flatpak_bridge = tuple(map(int, version.split("."))) > (1, 2, 0)
    if has_flatpak_bridge:
        release_info["flatpakBridgeHash"] = verified_hash(release, version, f"filecat-flatpak-bridge_{version}_all.deb")
    archive = flake_archive(release_info)
    versioned_path = f"nix/{version}/filecat-flake.tar.gz"
    guard = GUARD_RULE.read_bytes().replace(b"\r\n", b"\n")
    release_url = f"/releases/{version}"
    updated_at = stamp.isoformat(timespec="seconds").replace("+00:00", "Z")
    substitutions = {
        "APPIMAGE": image,
        "APPIMAGE_URL": f"{release_url}/{image}",
        "CHECKSUM_URL": f"{release_url}/SHA256SUMS",
        "GUARD_SHA256": hashlib.sha256(guard).hexdigest(),
        "UPDATED_AT": updated_at,
        "UPDATED_DISPLAY": stamp.strftime("%Y-%m-%d"),
        "VERSION": version,
        "VERSIONED_FLAKE": f"/{versioned_path}",
    }
    index = re.sub(
        r"@([A-Z0-9_]+)@", lambda match: substitutions[match[1]],
        "".join(line for line in (HERE / "index.html").read_text(encoding="utf-8").splitlines(keepends=True)
                if has_flatpak_bridge or "flatpakBridge" not in line),
    )
    contents = {
        "nix/filecat-flake.tar.gz": archive,
        "nix/filecat-launch-guard.conf": guard,
        "nix/index.html": index.encode("utf-8"),
        versioned_path: archive,
    }
    output.mkdir(parents=True, exist_ok=False)
    files = []
    for name, data in sorted(contents.items()):
        target = output / "site" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        files.append({"path": name, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    manifest = {
        "schema": "filecat-website/1",
        "page_updated_at": updated_at,
        "files": files,
        "releases": [],
        "update_files": None,
    }
    (output / "site-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", required=True, type=Path, help="directory containing the release's SHA256SUMS")
    parser.add_argument("--version", required=True)
    parser.add_argument("--out", required=True, type=Path, help="new upload_site.py deployment directory")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version):
        parser.error("--version must be a stable release version, such as 1.1.1")
    try:
        build(args.release, args.version, args.out, datetime.now(timezone.utc))
    except (OSError, ValueError, KeyError) as error:
        parser.exit(1, f"Nix preview build failed: {error}\n")


if __name__ == "__main__":
    main()
