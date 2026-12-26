"""Publish the current stable FileCat release to the Arch x86_64 pacman repository.

After 1.2.0 the repository also holds filecat-flatpak-bridge, the launch service of FileCat's Flatpak, for every
architecture."""

import argparse
from contextlib import closing
from datetime import datetime, timezone
import json
import msvcrt
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
from urllib.error import HTTPError
from urllib.request import Request, urlopen


HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "website"))
import upload_site as website

ARCH = "arch/x86_64"
POINTER = f"{ARCH}/.htaccess"
FINGERPRINT = "72007348715FBBAC82476A5A74DC017E83E60E41"
VERSION = r"[0-9]+\.[0-9]+\.[0-9]+"
INDEXES = ("filecat.db", "filecat.files")
INDEX_FILES = (*INDEXES, *(name + ".sig" for name in INDEXES))


def version_key(version):
    return tuple(map(int, version.split(".")))


def archive_names(version):
    """The repository's packages for a release, and their files."""
    names = {"filecat-bin": f"filecat-bin-{version}-1-x86_64.pkg.tar.zst"}
    if version_key(version) > (1, 2, 0):
        names["filecat-flatpak-bridge"] = f"filecat-flatpak-bridge-{version}-1-any.pkg.tar.zst"
    return names


def snapshot(version):
    return f"{ARCH}/snapshots/{version}-1"


def routing(version, *, legacy_cache=False):
    cache_header = 'Header always set Cache-Control "no-store"'
    if legacy_cache:
        cache_header += ' "expr=%{REQUEST_URI} =~ m#^/arch/x86_64/filecat\\.(db|files)(\\.sig)?$#"'
    service = ""
    if "filecat-flatpak-bridge" in archive_names(version):
        service = ("RewriteRule ^(filecat-flatpak-bridge-[0-9.]+-[0-9]+-any\\.pkg\\.tar\\.zst(?:\\.sig)?)$ "
                   "/arch/$1 [END]\n")
    return (
        f"# FileCat pacman repository {version}\n"
        "RewriteEngine On\n"
        f"RewriteRule ^(filecat\\.(?:db|files)(?:\\.sig)?)$ snapshots/{version}-1/$1 [END]\n"
        "RewriteRule ^(filecat-bin-[0-9.]+-[0-9]+-x86_64\\.pkg\\.tar\\.zst(?:\\.sig)?)$ /arch/$1 [END]\n"
        f"{service}{cache_header}\n"
    ).encode("ascii")


def public_file(path, destination, optional=False):
    url = f"{website.SITE}/{path}"
    try:
        response = urlopen(Request(url, headers={"Cache-Control": "no-cache"}), timeout=120)
    except HTTPError as error:
        if optional and error.code == 404:
            return False
        raise
    with response:
        if response.status != 200 or response.url != url:
            raise website.UploadError(f"Unexpected response for {url}.")
        with destination.open("wb") as stream:
            shutil.copyfileobj(response, stream)
    return True


def current_release(work):
    feed = work / "stable.json"
    public_file("update/v1/stable.json", feed)
    data = json.loads(feed.read_bytes())
    version = data.get("version", "")
    if data.get("schema") != "filecat-update/1" or not re.fullmatch(VERSION, version):
        raise website.UploadError("The public stable update feed did not contain a stable release version.")
    if data.get("page") != f"{website.SITE}/releases/{version}/":
        raise website.UploadError("The stable release page is outside the expected FileCat path.")
    return version


def run_arch(distro, user, *arguments, capture=False):
    return subprocess.run(
        ["wsl.exe", "--distribution", distro, "--user", user, "--exec", *arguments],
        check=True, text=True, stdout=subprocess.PIPE if capture else None,
    ).stdout


def linux_path(args, path):
    return run_arch(args.distro, args.build_user, "wslpath", "-a", str(path), capture=True).strip()


def verify_signature(args, key, file):
    signature = file.with_name(file.name + ".sig")
    output = run_arch(args.distro, args.build_user, "gpgv", "--status-fd", "1", "--keyring",
                      linux_path(args, key), linux_path(args, signature), linux_path(args, file), capture=True)
    if f"[GNUPG:] VALIDSIG {FINGERPRINT} " not in output:
        raise website.UploadError(f"{file.name} does not have a valid FileCat archive signature.")


def sign(args, file):
    subprocess.run([args.pwsh, "-NoProfile", "-ExecutionPolicy", "RemoteSigned", "-File",
                    str(HERE / "sign-file.ps1"), "-InputFile", str(file)], check=True)


def index_packages(database, version):
    """The SHA-256 of each package that the index lists, which must be exactly the release's."""
    names = archive_names(version)
    digests = {}
    with tarfile.open(database, "r:gz") as archive:
        listed = sorted(member.name.removesuffix("/desc") for member in archive if member.name.endswith("/desc"))
        if listed != sorted(f"{package}-{version}-1" for package in names):
            raise website.UploadError(f"The signed index lists {listed}, not the packages of FileCat {version}.")
        for package, filename in names.items():
            text = archive.extractfile(f"{package}-{version}-1/desc").read().decode()
            values = dict(section.split("%\n", 1) for section in text.strip().split("\n\n"))
            if (values.get("%NAME") != package or values.get("%FILENAME") != filename
                    or values.get("%VERSION") != version + "-1" or not values.get("%PGPSIG")):
                raise website.UploadError(f"The signed index does not describe the expected signed {package} package.")
            digests[filename] = values["%SHA256SUM"]
    return digests


def release_stage(args, version, key):
    final = args.state_dir / version
    def validate_stage(stage):
        digests = {}
        for filename in archive_names(version).values():
            verify_signature(args, key, stage / filename)
            digests[filename] = website.sha256_file(stage / filename)
        for name in INDEXES:
            verify_signature(args, key, stage / name)
            if index_packages(stage / name, version) != digests:
                raise website.UploadError("The signed index package digests differ from the built packages.")

    if not final.exists():
        with tempfile.TemporaryDirectory(prefix="prepare-", dir=args.state_dir) as temporary:
            stage = Path(temporary) / "stage"
            stage.mkdir()
            packages = []
            for name, filename in archive_names(version).items():
                package = stage / filename
                package_sig = package.with_name(package.name + ".sig")
                if public_file(f"arch/{package.name}", package, optional=True):
                    public_file(f"arch/{package_sig.name}", package_sig)
                else:
                    run_arch(args.distro, args.build_user, "bash", linux_path(args, HERE / "build-package.sh"),
                             version, name, linux_path(args, package))
                    sign(args, package)
                packages.append(linux_path(args, package))
            run_arch(args.distro, args.build_user, "bash", linux_path(args, HERE / "build-indexes.sh"),
                     linux_path(args, stage), *packages)
            for name in INDEXES:
                sign(args, stage / name)
            validate_stage(stage)
            stage.rename(final)
    else:
        validate_stage(final)
    return final


def item(path, file):
    return website.LocalFile(path, file, file.stat().st_size, website.sha256_file(file))


def verify_public(path, expected, work):
    target = work / "remote-bytes"
    public_file(path, target)
    if website.sha256_file(target) != expected.sha256:
        raise website.UploadError(f"Published bytes differ at {path}.")


def live_version(remote):
    if remote.size(POINTER) is None:
        return None, None
    content = remote.read(POINTER)
    match = re.match(rb"# FileCat pacman repository ([0-9.]+)\n", content)
    version = match[1].decode() if match else ""
    if not re.fullmatch(VERSION, version) or content not in (routing(version), routing(version, legacy_cache=True)):
        raise website.UploadError("The live repository routing does not match the publisher's format.")
    return version, content


def publish_snapshot(remote, args, version, previous, work):
    stage = release_stage(args, version, work / "archive-key.gpg")
    names = [name + suffix for name in archive_names(version).values() for suffix in ("", ".sig")]
    assets = {f"arch/{name}": item(f"arch/{name}", stage / name) for name in names}
    assets.update({f"{snapshot(version)}/{name}": item(f"{snapshot(version)}/{name}", stage / name)
                   for name in INDEX_FILES})
    plan = website.make_plan(assets, remote)
    if plan.replace:
        raise website.UploadError(f"Refusing to replace existing immutable release files: {plan.replace}")
    website.publish(remote, plan, assets, None)
    for path, file in assets.items():
        verify_public(path, file, work)
    switch_routing(remote, version, previous, assets, work)


def switch_routing(remote, version, previous, assets, work):
    if live_version(remote)[1] != previous:
        raise website.UploadError("The live repository changed during publication. Retry with its new state.")
    routing_file = work / "routing"
    routing_file.write_bytes(routing(version))
    website.upload_file(remote, item(POINTER, routing_file))
    try:
        for name in INDEX_FILES:
            verify_public(f"{ARCH}/{name}", assets[f"{snapshot(version)}/{name}"], work)
    except Exception:
        if previous is None:
            remote.delete(POINTER)
        else:
            routing_file.write_bytes(previous)
            website.upload_file(remote, item(POINTER, routing_file))
        raise
    print(f"Published signed pacman snapshot for {version}.")


def render_landing(version, now):
    page = (HERE / "index.html").read_text(encoding="utf-8")
    names = archive_names(version)
    if "filecat-flatpak-bridge" not in names:
        page = "".join(line for line in page.splitlines(keepends=True) if "filecat-flatpak-bridge" not in line)
    for key, value in (("VERSION", version), ("PACKAGE", names["filecat-bin"]),
                       ("UPDATED_AT", now.strftime("%Y-%m-%dT%H:%M:%SZ")),
                       ("UPDATED_DISPLAY", f"{now.day} {now:%b %Y, %H:%M:%S} UTC")):
        page = page.replace(f"@{key}@", value)
    return page


def publish_landing(remote, version, work, backup):
    target = "arch/index.html"
    prior = work / "landing-before.html"
    exists = public_file("arch/", prior, optional=True)
    now = datetime.now(timezone.utc)
    stamp = now.strftime("%Y-%m-%dT%H:%M:%SZ")
    page = render_landing(version, now)
    if exists and re.sub(r"<time [^\n]+", "", page) == re.sub(r"<time [^\n]+", "", prior.read_text(encoding="utf-8")):
        return
    staged = work / "landing.html"
    staged.write_bytes(page.encode("utf-8"))
    local = {target: item(target, staged)}
    plan = website.make_plan(local, remote)
    website.require_fresh_page_headers({"page_updated_at": stamp}, local, plan, remote)
    website.publish(remote, plan, local, backup)
    verify_public("arch/", local[target], work)


def reconcile(args, work):
    version = current_release(work)
    key = work / "archive-key.gpg"
    public_file("apt/filecat-archive-keyring.gpg", key)
    with closing(website.FtpRemote.connect()) as remote:
        current, previous = live_version(remote)
        if current == version:
            public_file(f"{ARCH}/filecat.db", work / "filecat.db")
            public_file(f"{ARCH}/filecat.db.sig", work / "filecat.db.sig")
            verify_signature(args, key, work / "filecat.db")
            index_packages(work / "filecat.db", version)
            if previous != routing(version):
                # Upgrade the initial cache rule without regenerating the signed repository files.
                assets = {}
                for name in INDEX_FILES:
                    path = f"{snapshot(version)}/{name}"
                    public_file(path, work / name)
                    assets[path] = item(path, work / name)
                for name in INDEXES:
                    verify_signature(args, key, work / name)
                switch_routing(remote, version, previous, assets, work)
            print(f"The signed pacman repository already lists {version}.")
        else:
            if current is not None and version_key(current) > version_key(version):
                raise website.UploadError(f"Refusing to downgrade the Arch repository from {current} to {version}.")
            publish_snapshot(remote, args, version, previous, work)
        publish_landing(remote, version, work, args.state_dir / "backups")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state-dir", type=Path, required=True)
    parser.add_argument("--distro", default="FileCat-Arch-QA")
    parser.add_argument("--build-user", default="qa")
    parser.add_argument("--pwsh", default="pwsh.exe")
    args = parser.parse_args()
    args.state_dir = args.state_dir.resolve()
    args.state_dir.mkdir(parents=True, exist_ok=True)
    try:
        with (args.state_dir / "publish.lock").open("a+b") as lock:
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            with tempfile.TemporaryDirectory(prefix="run-", dir=args.state_dir) as temporary:
                reconcile(args, Path(temporary))
    except (OSError, ValueError, KeyError, tarfile.TarError, subprocess.SubprocessError, website.UploadError) as error:
        print(f"Arch repository publication failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
