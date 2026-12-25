"""Promote a qualified FileCat release candidate to a GitLab Release (the GitLab side of eng/Promote-StableRelease.ps1).

GitLab Releases have no draft state: creating one shows it to every project member at once. So this script checks
everything first and creates the Release only with --create, which is given on the release owner's word after the GO.
The Release links the candidate's own files in the generic package filecat-drafts/<candidate tag>, the exact bytes the
signing job uploaded and qualification checked; nothing is uploaded again. Never delete that package version: the
Release's links point into it.

Checks, in order (any failure stops the run before anything is created):
  1. the release notes file has the SHA-256 the GO names;
  2. the candidate tag and the release tag both point at the source commit, and no Release exists for the release tag;
  3. filecat-drafts/<candidate> holds each file name once; every file is downloaded again and its size and SHA-256
     equal GitLab's own record of it;
  4. the three platform manifests (FileCat-<version>-<platform>-assets.json) have the SHA-256 values the GO names, and
     pin the release version, the candidate reference and the source commit;
  5. the package holds exactly the files the three manifests list, with their sizes and SHA-256s, plus the manifests.

Usage (dry run; add --create only on the owner's word):
  python -I eng/ci/gitlab/promote_release.py --candidate v1.1.0-rc.3 --source <40 hex> \
      --manifest-sha256 windows=<64 hex> --manifest-sha256 linux=<64 hex> --manifest-sha256 macos=<64 hex> \
      --notes docs/release/1.1.0/RELEASE_NOTES_1.1.0.md --notes-sha256 <64 hex> [--receipt out.json]
After creation, --verify-existing checks the existing Release instead: every link is downloaded again and compared.

The GitLab token comes from GITLAB_TOKEN, or from a DPAPI file on Windows (--token-file, default
%USERPROFILE%\\.filecat-gitlab-backup.token.dpapi, written with Read-Host -AsSecureString | ConvertFrom-SecureString). It is
sent only to the API host, never to the storage a download redirects to, and never printed.
"""
import argparse
import hashlib
import http.client
import json
import os
import re
import sys
import tempfile
import urllib.parse

DRAFTS = "filecat-drafts"
PLATFORMS = ("windows", "linux", "macos")
RELEASE = r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"
HEX64 = re.compile(r"^[0-9a-f]{64}$")


class Refused(Exception):
    """A check failed; nothing was created."""


def dpapi_token(path):
    import ctypes
    import ctypes.wintypes as wt

    class Blob(ctypes.Structure):
        _fields_ = [("cbData", wt.DWORD), ("pbData", ctypes.POINTER(ctypes.c_char))]

    data = bytes.fromhex(open(path, encoding="ascii").read().strip())
    blob_in = Blob(len(data), ctypes.cast(ctypes.create_string_buffer(data, len(data)), ctypes.POINTER(ctypes.c_char)))
    blob_out = Blob()
    if not ctypes.windll.crypt32.CryptUnprotectData(ctypes.byref(blob_in), None, None, None, None, 0, ctypes.byref(blob_out)):
        raise SystemExit("DPAPI could not decrypt the token file (another user's file, or damaged).")
    try:
        return ctypes.string_at(blob_out.pbData, blob_out.cbData).decode("utf-16-le").strip()
    finally:
        ctypes.windll.kernel32.LocalFree(blob_out.pbData)


def read_token(token_file):
    if token_file:
        return dpapi_token(token_file)
    if os.environ.get("GITLAB_TOKEN", "").strip():
        return os.environ["GITLAB_TOKEN"].strip()
    default = os.path.join(os.environ.get("USERPROFILE", ""), ".filecat-gitlab-backup.token.dpapi")
    if os.name == "nt" and os.path.isfile(default):
        return dpapi_token(default)
    raise SystemExit("A GitLab token is needed: GITLAB_TOKEN, or --token-file with a DPAPI file (Windows).")


class Api:
    def __init__(self, base, project, token):
        u = urllib.parse.urlsplit(base)
        if u.scheme != "https" and u.hostname not in ("127.0.0.1", "localhost"):
            raise SystemExit("The GitLab API address must be https.")
        self.base, self.project, self.token = base.rstrip("/"), project, token
        self.scheme, self.host, self.port, self.prefix = u.scheme, u.hostname, u.port, u.path.rstrip("/")

    def _connect(self, scheme, host, port, timeout=600):
        cls = http.client.HTTPSConnection if scheme == "https" else http.client.HTTPConnection
        return cls(host, port, timeout=timeout)

    def request(self, method, path, body=None, headers=None):
        h = {"PRIVATE-TOKEN": self.token, "User-Agent": "filecat-release-promotion"}
        h.update(headers or {})
        c = self._connect(self.scheme, self.host, self.port)
        try:
            c.request(method, self.prefix + path, body=body, headers=h)
            r = c.getresponse()
            return r.status, {k.lower(): v for k, v in r.getheaders()}, r.read()
        finally:
            c.close()

    def get_json(self, path):
        st, hd, data = self.request("GET", path)
        return st, (json.loads(data) if data[:1] in (b"{", b"[") else None), hd

    def get_all(self, path):
        out, page = [], 1
        while True:
            sep = "&" if "?" in path else "?"
            st, js, hd = self.get_json(f"{path}{sep}per_page=100&page={page}")
            if st != 200 or not isinstance(js, list):
                raise Refused(f"GitLab answered {st} for {path}.")
            out.extend(js)
            nxt = hd.get("x-next-page")
            if not nxt:
                return out
            page = int(nxt)

    def download(self, path, dest):
        """GET an API path into dest. A redirect (to object storage) is followed without the token."""
        scheme, host, port, target, token = self.scheme, self.host, self.port, self.prefix + path, True
        for _ in range(5):
            c = self._connect(scheme, host, port)
            try:
                headers = {"User-Agent": "filecat-release-promotion"}
                if token:
                    headers["PRIVATE-TOKEN"] = self.token
                c.request("GET", target, headers=headers)
                r = c.getresponse()
                if r.status in (301, 302, 303, 307, 308):
                    loc = urllib.parse.urljoin(f"{scheme}://{host}" + (f":{port}" if port else "") + target, r.getheader("Location") or "")
                    r.read()
                    u = urllib.parse.urlsplit(loc)
                    if u.scheme != "https" and u.hostname not in ("127.0.0.1", "localhost"):
                        raise Refused(f"A download redirected to a non-https address for {path}.")
                    scheme, host, port, token = u.scheme, u.hostname, u.port, False
                    target = u.path + ("?" + u.query if u.query else "")
                    continue
                if r.status != 200:
                    raise Refused(f"GitLab answered {r.status} when downloading {path}.")
                h, n = hashlib.sha256(), 0
                with open(dest, "xb") as f:
                    while True:
                        b = r.read(1 << 20)
                        if not b:
                            break
                        f.write(b)
                        h.update(b)
                        n += len(b)
                return n, h.hexdigest()
            finally:
                c.close()
        raise Refused(f"Too many redirects for {path}.")


def link_type(name):
    if name.endswith(("-appimage-runtime-source.tar.gz",)) or name.endswith((".spdx.json", "-assets.json")) or name.startswith("SHA256SUMS"):
        return "other"
    return "package" if name.endswith((".exe", ".zip", ".deb", ".AppImage", ".tar.gz")) else "other"


def tag_commit(api, tag):
    st, js, _ = api.get_json(f"/projects/{api.project}/repository/tags/{urllib.parse.quote(tag, safe='')}")
    if st != 200 or not isinstance(js, dict):
        raise Refused(f"The tag {tag} does not exist (GitLab answered {st}).")
    return (js.get("commit") or {}).get("id")


def drafts_files(api, candidate):
    q = urllib.parse.urlencode({"package_type": "generic", "package_name": DRAFTS, "package_version": candidate})
    packages = [p for p in api.get_all(f"/projects/{api.project}/packages?{q}")
                if p.get("name") == DRAFTS and p.get("version") == candidate]
    if len(packages) != 1:
        raise Refused(f"Expected one package {DRAFTS}/{candidate}, found {len(packages)}.")
    files = api.get_all(f"/projects/{api.project}/packages/{packages[0]['id']}/package_files")
    names = [f.get("file_name") for f in files]
    dupes = sorted({n for n in names if names.count(n) > 1})
    if dupes:
        raise Refused(f"{DRAFTS}/{candidate} holds more than one file named {', '.join(dupes)}.")
    return packages[0]["id"], {f["file_name"]: f for f in files}


def file_url(api, candidate, name):
    return f"{api.base}/projects/{api.project}/packages/generic/{DRAFTS}/{urllib.parse.quote(candidate, safe='')}/{urllib.parse.quote(name, safe='')}"


def check(api, args, work):
    """Runs every check; returns (release payload, receipt). Raises Refused on the first failure."""
    m = re.fullmatch(rf"v(?P<release>{RELEASE})-rc\.[1-9][0-9]*", args.candidate)
    if not m:
        raise Refused(f"{args.candidate} is not a release candidate tag vX.Y.Z-rc.N.")
    version = m.group("release")
    tag = f"v{version}"
    if not re.fullmatch(r"[0-9a-f]{40}", args.source):
        raise Refused("--source must be the 40-hex source commit.")
    pins = {}
    for item in args.manifest_sha256:
        platform, _, digest = item.partition("=")
        if platform not in PLATFORMS or not HEX64.match(digest) or platform in pins:
            raise Refused(f"--manifest-sha256 takes windows=, linux= and macos= with a lower-case SHA-256 each: {item}")
        pins[platform] = digest
    if set(pins) != set(PLATFORMS):
        raise Refused("--manifest-sha256 must name the windows, linux and macos manifests.")
    receipt = {"Candidate": args.candidate, "Tag": tag, "Version": version, "SourceCommit": args.source,
               "ManifestSHA256": pins, "Mode": "verify-existing" if args.verify_existing else ("create" if args.create else "dry-run")}

    # 1. The notes.
    if not args.verify_existing:
        if not HEX64.match(args.notes_sha256 or ""):
            raise Refused("--notes-sha256 must be the lower-case SHA-256 the GO names.")
        with open(args.notes, "rb") as f:
            notes = f.read()
        if hashlib.sha256(notes).hexdigest() != args.notes_sha256:
            raise Refused(f"The release notes {args.notes} differ from the SHA-256 the GO names.")
        receipt["NotesSHA256"] = args.notes_sha256

    # 2. The tags, and the Release.
    for t in (args.candidate, tag):
        if tag_commit(api, t) != args.source:
            raise Refused(f"The tag {t} does not point at {args.source}.")
    st, existing, _ = api.get_json(f"/projects/{api.project}/releases/{urllib.parse.quote(tag, safe='')}")
    if args.verify_existing:
        if st != 200 or not isinstance(existing, dict):
            raise Refused(f"There is no Release {tag} to verify (GitLab answered {st}).")
    elif st != 404:
        raise Refused(f"A Release {tag} already exists (GitLab answered {st}); promotion creates it only once.")
    receipt["TagsPointAtSource"] = True

    # 3. Every file of the candidate's drafts, downloaded again.
    package_id, stored = drafts_files(api, args.candidate)
    got = {}
    for name, rec in sorted(stored.items()):
        dest = os.path.join(work, name)
        size, digest = api.download(f"/projects/{api.project}/packages/generic/{DRAFTS}/{urllib.parse.quote(args.candidate, safe='')}/{urllib.parse.quote(name, safe='')}", dest)
        if size != rec.get("size") or digest != str(rec.get("file_sha256", "")).lower():
            raise Refused(f"{name} as downloaded differs from GitLab's own size or SHA-256.")
        got[name] = {"Bytes": size, "SHA256": digest}
    receipt["DraftsPackageId"] = package_id

    # 4. The three manifests and their pins.
    listed = {}
    for platform in PLATFORMS:
        mname = f"FileCat-{version}-{platform}-assets.json"
        if mname not in got:
            raise Refused(f"{DRAFTS}/{args.candidate} has no {mname}.")
        if got[mname]["SHA256"] != pins[platform]:
            raise Refused(f"{mname} differs from the SHA-256 the GO names.")
        with open(os.path.join(work, mname), "rb") as f:
            manifest = json.loads(f.read())
        if (manifest.get("Platform") != platform or manifest.get("Version") != version or
                manifest.get("CandidateRef") != f"refs/tags/{args.candidate}" or manifest.get("SourceCommit") != args.source):
            raise Refused(f"{mname} does not pin version {version}, refs/tags/{args.candidate} and {args.source}.")
        for entry in manifest.get("Files") or []:
            name = entry.get("Name")
            if name in listed or name in (f"FileCat-{version}-{p}-assets.json" for p in PLATFORMS):
                raise Refused(f"{name} is listed more than once across the manifests.")
            listed[name] = {"Bytes": entry.get("Bytes"), "SHA256": str(entry.get("SHA256", "")).lower()}

    # 5. Exactly the manifests' files.
    expected = set(listed) | {f"FileCat-{version}-{p}-assets.json" for p in PLATFORMS}
    if set(got) != expected:
        missing, extra = sorted(expected - set(got)), sorted(set(got) - expected)
        raise Refused(f"{DRAFTS}/{args.candidate} is not the manifests' file set (missing: {missing or 'none'}; extra: {extra or 'none'}).")
    for name, pin in listed.items():
        if got[name] != pin:
            raise Refused(f"{name} differs from its manifest's size or SHA-256.")
    receipt["Files"] = [dict(Name=n, **got[n]) for n in sorted(got)]

    links = [{"name": n, "url": file_url(api, args.candidate, n), "direct_asset_path": "/" + n, "link_type": link_type(n)}
             for n in sorted(got)]
    if args.verify_existing:
        have = sorted(((l.get("name"), l.get("url")) for l in ((existing.get("assets") or {}).get("links") or [])))
        if have != sorted((l["name"], l["url"]) for l in links):
            raise Refused(f"The Release {tag} does not link exactly the candidate's files.")
        receipt["ReleaseLinksVerified"] = len(links)
        return None, receipt
    release = {"name": f"FileCat {version}", "tag_name": tag, "description": notes.decode("utf-8"), "assets": {"links": links}}
    return release, receipt


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--candidate", required=True)
    p.add_argument("--source", required=True)
    p.add_argument("--manifest-sha256", action="append", default=[], metavar="PLATFORM=SHA256")
    p.add_argument("--notes")
    p.add_argument("--notes-sha256")
    p.add_argument("--api", default="https://gitlab.com/api/v4")
    p.add_argument("--project", default="89882212")
    p.add_argument("--token-file")
    p.add_argument("--receipt")
    mode = p.add_mutually_exclusive_group()
    mode.add_argument("--create", action="store_true", help="create the Release (only on the release owner's word)")
    mode.add_argument("--verify-existing", action="store_true", help="check an existing Release's links instead")
    args = p.parse_args(argv)
    if not args.verify_existing and not args.notes:
        p.error("--notes is required unless --verify-existing")
    api = Api(args.api, args.project, read_token(args.token_file))
    work = tempfile.mkdtemp(prefix="filecat-promotion-")
    try:
        release, receipt = check(api, args, work)
        if release is not None:
            print(f"Checked: {len(release['assets']['links'])} files of {DRAFTS}/{args.candidate} match the three manifests; "
                  f"{release['tag_name']} and {args.candidate} point at {args.source}; no Release {release['tag_name']} exists.")
        if args.create:
            st, _, body = api.request("POST", f"/projects/{api.project}/releases", body=json.dumps(release).encode("utf-8"),
                                      headers={"Content-Type": "application/json"})
            if st != 201:
                raise Refused(f"GitLab refused the Release (HTTP {st}): {body[:300].decode('utf-8', 'replace')}")
            st, made, _ = api.get_json(f"/projects/{api.project}/releases/{urllib.parse.quote(release['tag_name'], safe='')}")
            names = sorted(l.get("name") for l in ((made or {}).get("assets") or {}).get("links") or [])
            if st != 200 or names != sorted(l["name"] for l in release["assets"]["links"]):
                raise Refused("The created Release does not read back with the expected links; check it by hand.")
            receipt["ReleaseCreated"] = True
            print(f"Created the Release {release['tag_name']} with {len(names)} links.")
        elif release is not None:
            receipt["ReleaseCreated"] = False
            print(f"Dry run: would create the Release {release['tag_name']} \"{release['name']}\" with "
                  f"{len(release['assets']['links'])} links and {len(release['description'])} characters of notes.")
        else:
            print(f"Verified: the Release {receipt['Tag']} links exactly the {receipt['ReleaseLinksVerified']} files of "
                  f"{DRAFTS}/{args.candidate}, each downloaded again and matching its manifest.")
        if args.receipt:
            with open(args.receipt, "x", encoding="utf-8") as f:
                json.dump(receipt, f, indent=2)
        return 0
    except Refused as e:
        print(f"REFUSED: {e}", file=sys.stderr)
        return 1
    finally:
        for name in os.listdir(work):
            os.remove(os.path.join(work, name))
        os.rmdir(work)


if __name__ == "__main__":
    sys.exit(main())
