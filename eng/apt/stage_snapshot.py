#!/usr/bin/env python3
"""Stage a signed FileCat APT snapshot for eng/website/upload_site.py.

    python3 eng/apt/stage_snapshot.py SNAPSHOT OUTPUT
    python3 eng/website/upload_site.py --site OUTPUT --allow-apt-files             # prints the plan
    python3 eng/website/upload_site.py --site OUTPUT --allow-apt-files --publish

SNAPSHOT is the output of build-website-snapshot.sh after sign-website-snapshot.ps1 signed it.
OUTPUT receives site/apt/ and the site-manifest.json that upload_site.py checks. Staging refuses a
suite whose InRelease does not sign its current Release, and a Release entry whose file is missing
or differs from its listed size and hashes. aptly's by-hash convenience aliases
(by-hash/ALGORITHM/Packages and the like) stay behind: APT requests the digest names that the
signed Release lists, and every by-hash copy staged must match its name.
"""

from __future__ import annotations

import hashlib
import json
import re
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import dep11  # noqa: E402

TOP_LEVEL = {"dists", "pool", "media", "index.html", "filecat-archive-keyring.gpg", "filecat-archive-keyring.asc"}
KEYRINGS = ("filecat-archive-keyring.gpg", "filecat-archive-keyring.asc")


class StageError(Exception):
    """The snapshot is not ready to publish."""


def signed_text(inrelease: str) -> str:
    """The cleartext of a clearsigned InRelease, with dash-escaping undone."""
    lines = inrelease.splitlines()
    try:
        start = lines.index("-----BEGIN PGP SIGNED MESSAGE-----")
        body = lines.index("", start) + 1
        end = lines.index("-----BEGIN PGP SIGNATURE-----", body)
    except ValueError:
        raise StageError("an InRelease file is not clearsigned") from None
    return "\n".join(line[2:] if line.startswith("- ") else line for line in lines[body:end])


def check_suite(suite_dir: Path) -> None:
    for name in ("Release", "InRelease", "Release.gpg"):
        if not (suite_dir / name).is_file():
            raise StageError(f"{suite_dir.name}: {name} is missing; build and sign the snapshot first")
    release = (suite_dir / "Release").read_text(encoding="utf-8")
    if signed_text((suite_dir / "InRelease").read_text(encoding="utf-8")).rstrip("\n") != release.rstrip("\n"):
        raise StageError(f"{suite_dir.name}: InRelease does not sign the current Release; sign the snapshot again")
    fields = dep11.parse_release(release)
    for name, algorithm in dep11.RELEASE_HASHES:
        field = next((field for field in fields if field[0].partition(":")[0] == name), None)
        if field is None:
            raise StageError(f"{suite_dir.name}: Release has no {name} list")
        for line in field[1:]:
            hash_value, size, path = line.split()
            target = suite_dir / path
            if not target.is_file():
                raise StageError(f"{suite_dir.name}: {path} is listed in Release but missing")
            data = target.read_bytes()
            if len(data) != int(size) or dep11.digest(algorithm, data) != hash_value:
                raise StageError(f"{suite_dir.name}: {path} differs from its {name} entry in Release")


def stage(snapshot: Path, output: Path) -> list[dict]:
    if output.exists():
        raise StageError(f"{output} already exists")
    index = (snapshot / "index.html").read_text(encoding="utf-8")
    stamp = re.search(r'<time class="site-updated" datetime="(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ)"', index)
    if not stamp:
        raise StageError("index.html has no update time")
    names = sorted(p.relative_to(snapshot).as_posix() for p in snapshot.rglob("*") if p.is_file())
    for name in names:
        if name.split("/", 1)[0] not in TOP_LEVEL:
            raise StageError(f"{name}: not part of an APT snapshot")
    for keyring in KEYRINGS:
        if keyring not in names:
            raise StageError(f"{keyring} is missing; sign-website-snapshot.ps1 exports it")
    suites = sorted(p for p in (snapshot / "dists").iterdir() if p.is_dir()) if (snapshot / "dists").is_dir() else []
    if not suites:
        raise StageError("the snapshot has no suites")
    for suite_dir in suites:
        check_suite(suite_dir)

    algorithms = dict(dep11.RELEASE_HASHES)
    files = []
    for name in names:
        source = snapshot / name
        if "/by-hash/" in name:
            algorithm_name, _, filename = name.split("/by-hash/", 1)[1].partition("/")
            if algorithm_name not in algorithms or "/" in filename:
                raise StageError(f"{name}: not a by-hash file APT reads")
            if not re.fullmatch(r"[0-9a-f]+", filename):
                continue
            if dep11.digest(algorithms[algorithm_name], source.read_bytes()) != filename:
                raise StageError(f"{name}: its content does not match its name")
        target = output / "site" / "apt" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target)
        data = target.read_bytes()
        files.append({"path": f"apt/{name}", "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    manifest = {"schema": "filecat-website/1", "files": files, "page_updated_at": stamp[1],
                "releases": [], "update_files": None}
    (output / "site-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return files


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    if len(args) != 2:
        print("usage: stage_snapshot.py SNAPSHOT OUTPUT", file=sys.stderr)
        return 64
    try:
        files = stage(Path(args[0]), Path(args[1]))
    except StageError as error:
        print(f"stage_snapshot.py: {error}", file=sys.stderr)
        return 1
    print(f"Staged {len(files)} files of the signed APT snapshot in {Path(args[1]) / 'site' / 'apt'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
