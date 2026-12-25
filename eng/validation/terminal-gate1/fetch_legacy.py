"""Fetch FileCat 1.0.0's Linux release assets from the private GitLab project (read-only API) and verify them.

Usage: python -I fetch_legacy.py <gitlab scripts dir> <project id> <dest dir (must not exist)>
Downloads the v1.0.0 Release's Linux manifest, tarball and deb into <dest>, checks each file's size and SHA-256 against
the manifest it lists, and prints one line per file. Exit 0 only when every file matches.
"""
import hashlib
import json
import os
import sys
import urllib.parse


def main():
    scripts, project, dest = sys.argv[1:4]
    sys.path.insert(0, os.path.abspath(scripts))
    import gitlab_api  # noqa: E402  (the backup's read-only REST client; the token is never printed)

    os.makedirs(dest, exist_ok=False)
    gl = gitlab_api.GitLab()
    st, release, _ = gl.get_json(f"/projects/{project}/releases/v1.0.0")
    if st != 200:
        raise SystemExit(f"release lookup failed: HTTP {st}")
    links = {link["name"]: link for link in release.get("assets", {}).get("links", [])}
    print("release", release.get("tag_name"), "commit", release.get("commit", {}).get("id"), "links", len(links))
    wanted = ["FileCat-1.0.0-linux-assets.json", "FileCat-1.0.0-linux-x64.tar.gz", "filecat_1.0.0_amd64.deb"]
    got = {}
    for name in wanted:
        link = links.get(name)
        if link is None:
            raise SystemExit(f"release has no asset {name}")
        url = link["url"]  # the generic package API path; direct_asset_url is the web download
        path = urllib.parse.urlsplit(url).path
        # /api/v4/projects/<id>/packages/generic/<package>/<version>/<file>
        parts = path.split("/packages/generic/", 1)[1].split("/")
        package, version, fname = (urllib.parse.unquote(p) for p in parts[:3])
        target = os.path.join(dest, name)
        st, size, sha = gl.download_generic(project, package, version, fname, target)
        if st != 200:
            raise SystemExit(f"{name}: HTTP {st} {sha}")
        got[name] = (size, sha)
        print(f"downloaded {name} from generic/{package}/{version} {size} bytes sha256 {sha}")
    manifest = json.load(open(os.path.join(dest, wanted[0]), encoding="utf-8"))
    print("manifest", manifest.get("Version"), manifest.get("SourceCommit"), manifest.get("CandidateRef"))
    listed = {f["Name"]: f for f in manifest.get("Files", [])}
    bad = 0
    for name in wanted[1:]:
        entry = listed.get(name)
        size, sha = got[name]
        ok = entry is not None and entry["Bytes"] == size and entry["SHA256"] == sha
        bad += not ok
        print(("ok      " if ok else "MISMATCH"), name, size, sha, "manifest", entry and entry["SHA256"])
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
