"""Shared fixtures of the release manifest's CAB route checks (CAB plan §9; `TESTS.md` §§2.30 and 2.34).

`BundleBuilder` writes one internally consistent set of route evidence for a candidate commit: per-case receipts, the
`/r2` and `/cab` bundles that bind them, matrix W reports, package files and each runtime's payload (`--payload`). Every
receipt passes the manifest's checks as written, so a test changes one thing and sees that refusal alone. `final=True`
writes the receipts of a build that lists CAB routes (WP-X4: the production composition, with the composition probe's
report on the payload's application assembly and worker); `final=False` those of the pre-list qualification (WP-X1).

`Variant` builds the manifest tool from a commit that differs from the working tree's build inputs only in files a test
names: none (the working tree's build as a clean candidate), a route list with one CAB route, an owner's decision that
disagrees with the build, a route list without CAB. The tool describes only the commit its own build
comes from, and a manifest of a build that lists CAB routes, or a pre-list one, only a clean checkout built clean, so
each such commit is written under no ref, checked out sparsely in a clone that shares this repository's objects, and
built there with every output outside the clone, which stays clean.
"""
from __future__ import annotations

import contextlib
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest.mock

ROOT = Path(__file__).resolve().parents[3]
PROJECT = ROOT / "eng/ArchiveReleaseManifest/ArchiveReleaseManifest.csproj"
INVENTORY = ROOT / "eng/validation/cab-archive/test-cases.json"
ARCHIVE_VALIDATION = ROOT / "eng/validation/archive-writing"
TOOL = "bin/Release/net10.0/FileCat.ArchiveReleaseManifest.dll"
# Where the tool lands in an artifacts folder (`dotnet build --artifacts-path`).
ARTIFACT_TOOL = "bin/ArchiveReleaseManifest/release/FileCat.ArchiveReleaseManifest.dll"
ROUTES = [
    ("win-x64", "NTFS", "AWQ-win-x64-NTFS", "windows-test", "Windows 11 x64"),
    ("linux-x64", "ext4", "AWQ-linux-x64-ext4", "linux-test", "Linux host x86_64"),
    ("osx-arm64", "apfs", "AWQ-osx-arm64-apfs", "macos-test", "Darwin host arm64"),
]
RIDS = [route[0] for route in ROUTES]
TOOLS = ["expand", "extrac32", "explorer", "bsdtar", "7z"]
FORMATS = ["Zip", "Tar", "TarGzip", "TarBzip2", "TarZstd", "SevenZip",
           "Gzip", "Bzip2", "Zstd", "Rar5"]
FUZZ_FAMILIES = [
    ("tar", ["tar-strict", "member-keys", "create-inputs", "update-changes", "verify-output"]),
    ("compressed-streams", ["gzip-strict", "bzip2-strict", "zstd-strict", "standalone-streams"]),
    ("sevenzip", ["sevenzip-strict", "sevenzip-password", "sevenzip-writer"]),
    ("rar5", ["rar5-strict", "rar5-password", "rar5-writer"]),
    ("zip", ["zip-archives"]),
]
SHARED_TARGETS = ["worker-frames", "stream-faults", "repeated-cancel", "publication-races",
                  "journal-state", "journal-record", "session-record", "capture-record",
                  "save-copy-intent", "save-copy-receipt", "manifest-member"]
# Each runtime's worker in its payload, and the formats the composition probe reports.
WORKERS = {"win-x64": "FileCat.exe", "linux-x64": "FileCat", "osx-arm64": "FileCatArchiveWorker"}
QUALIFICATION_FORMATS = ["Bzip2", "Cab", "Gzip", "Rar5", "SevenZip", "Tar", "TarBzip2", "TarGzip", "TarZstd", "Zstd"]
PRODUCTION_FORMATS = ["Bzip2", "Cab", "Gzip", "Rar5", "SevenZip", "Tar", "TarBzip2", "TarGzip", "TarZstd", "Zip", "Zstd"]
DECISION = "docs/validation/cab-archive/ROUTE_DECISION.md"
ROUTE_LIST = "src/FileCat.Core/Archives/ArchiveWriteRoutes.cs"
ROUTE_EVIDENCE = "src/FileCat.Core/Archives/ArchiveRouteEvidence.cs"
# The build inputs of the manifest tool and the files it reads from its checkout. A variant commit takes these from the
# working tree (so a variant also exercises uncommitted changes of the tool) and everything else from HEAD.
BUILD_PATHS = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "NuGet.Config",
               "global.json", ".editorconfig", ".gitattributes", "src/FileCat.Core", "src/FileCat.App/Messages", "eng/localization", "lang",
               "src/FileCat.Terminal/CellWidth.cs",
               "eng/ArchiveReleaseManifest", "eng/validation/cab-archive/test-cases.json"]
IDENTITY = {"GIT_AUTHOR_NAME": "FileCat tests", "GIT_AUTHOR_EMAIL": "tests@invalid",
            "GIT_COMMITTER_NAME": "FileCat tests", "GIT_COMMITTER_EMAIL": "tests@invalid",
            "GIT_AUTHOR_DATE": "2026-12-05T00:00:00+0000", "GIT_COMMITTER_DATE": "2026-12-05T00:00:00+0000"}


def load(name):
    spec = importlib.util.spec_from_file_location(name, ARCHIVE_VALIDATION / (name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


checker = load("check_edit_storage_evidence")
fixtures = load("test_check_edit_storage_evidence")


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write(path, data):
    Path(path).write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return path


def git(*args, cwd=ROOT, env=None, data=None):
    return subprocess.run(["git", "-C", str(cwd), *args], check=True, capture_output=True, env=env,
                          input=data).stdout.decode("utf-8").strip()


def build_tool(checkout, artifacts=None):
    """Build the manifest tool of one checkout; a build that fails raises rather than skipping every case. With
    `artifacts`, every output (FileCat.Core's too) goes to that folder, so the checkout stays as clean as it was."""
    project = Path(checkout) / "eng/ArchiveReleaseManifest/ArchiveReleaseManifest.csproj"
    command = ["dotnet", "build", str(project), "-c", "Release", "--nologo", "-v", "q",
               "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if artifacts is not None:
        command += ["--artifacts-path", str(artifacts)]
    built = subprocess.run(command, capture_output=True, text=True)
    if built.returncode:
        raise RuntimeError("the manifest tool does not build in %s: %s" % (checkout, (built.stdout + built.stderr)[-600:]))
    tool = project.parent / TOOL if artifacts is None else Path(artifacts) / ARTIFACT_TOOL
    if not tool.is_file():
        raise RuntimeError("the built tool is not where it was looked for: %s" % tool)
    return tool


def _link_or_copy(source, target):
    """`target` as a hard link to `source` where the file system allows one (a payload's 7 MB FileCat.Core, three per
    case), else a copy. Nothing writes to a payload's FileCat.Core, so the build it links to stays as it was."""
    try:
        os.link(source, target)
    except OSError:
        shutil.copyfile(source, target)


def hybrid_tool(folder, tool, core_of):
    """A copy of `tool`'s build with the FileCat.Core of another build (`core_of`, a tool beside its Core): a tool whose
    own assembly and FileCat.Core name different commits."""
    folder = Path(folder)
    shutil.copytree(Path(tool).parent, folder)
    shutil.copyfile(Path(core_of).parent / "FileCat.Core.dll", folder / "FileCat.Core.dll")
    return folder / Path(tool).name


def edit_evidence(folder):
    """The three edit-storage routes' archives and the committed check's report on each, from its own system."""
    evidence = []
    for rid, fs, route, machine, system in ROUTES:
        target = Path(folder) / route
        target.mkdir(parents=True, exist_ok=True)
        archive = fixtures.archive(target, "edit-lane-evidence.zip", fixtures.files(system=system))
        report = archive.with_name(archive.name + ".check.txt")
        with contextlib.redirect_stdout(io.StringIO()):
            with unittest.mock.patch.object(sys, "argv", ["check", str(archive), "--out", str(report)]):
                if checker.main() != 0:
                    raise RuntimeError("the edit-storage check refuses its own fixture")
        evidence.extend([(route + "/edit", archive), (route + "/edit/check", report)])
    return evidence


class BundleBuilder:
    """Route bundles of one candidate: the three `/r2` bundles and the `/cab` bundles of `cab_rids`, and each runtime's
    payload as `tool`'s build (of the candidate) stands in for it.

    A payload holds what the manifest reads in one: the FileCat.Core of `tool`'s build, an application assembly built from
    the candidate (the tool's own assembly, under the name FileCat.dll, with bytes of the runtime's name after its image so
    the three differ) and the runtime's worker. The package lanes extracted the same FileCat.dll and worker, which their
    receipts retain beside them (the packet is one folder, so as `<rid>-FileCat.dll` and `<rid>-worker.bin`)."""

    def __init__(self, folder, commit, tree, inventory, final=True, cab_rids=RIDS, *, tool):
        self.folder = Path(folder)
        self.folder.mkdir(parents=True, exist_ok=True)
        self.commit, self.tree, self.inventory, self.final = commit, tree, inventory, final
        self.source = self.folder / "source.bin"
        self.source.write_bytes(b"retained run evidence")
        self.evidence, self.packages, self.payloads = [], [], []
        self.workers, self.apps, self.payload_folders, self.receipts, self.bundles = {}, {}, {}, {}, {}
        self.matrix_reports()
        for rid, fs, route, machine, system in ROUTES:
            worker = self.folder / (rid + "-worker.bin")
            worker.write_bytes(("packaged worker " + rid).encode())
            self.workers[rid] = worker
            app = self.folder / (rid + "-FileCat.dll")
            app.write_bytes(Path(tool).read_bytes() + ("application " + rid).encode())
            self.apps[rid] = app
            for kind in self.package_artifacts(rid):
                package = self.folder / (rid + "-" + kind + ".package")
                package.write_bytes(("package " + rid + " " + kind).encode())
                self.packages.append((rid, kind, package))
            payload = self.folder / "payload" / rid
            payload.mkdir(parents=True)
            _link_or_copy(Path(tool).parent / "FileCat.Core.dll", payload / "FileCat.Core.dll")
            (payload / "FileCat.dll").write_bytes(app.read_bytes())
            (payload / WORKERS[rid]).write_bytes(worker.read_bytes())
            self.payload_folders[rid] = payload
            self.payloads.append((rid, payload))
            roles = [("r2", "filecat-archive-requal/1")]
            if rid in cab_rids:
                roles.append(("cab", "filecat-cab-route/1"))
            for role, schema in roles:
                rows = []
                for case in self.expected_cases(role, rid):
                    receipt = self.receipt(case, rid, machine)
                    path = write(self.folder / (rid + "-" + role + "-" + case + ".json"), receipt)
                    self.receipts[(rid, role, case)] = path
                    rows.append(dict(caseId=case, testedCommit=self.commit, file=path.name,
                                     sha256=sha(path), result="passed"))
                bundle = write(self.folder / (rid + "-" + role + "-bundle.json"),
                               dict(schema=schema, id=route + "/" + role, rid=rid, fileSystem=fs,
                                    candidateCommit=self.commit, receipts=rows))
                self.bundles[(rid, role)] = bundle
                self.evidence.append((route + "/" + role, bundle))

    @staticmethod
    def package_cases(rid):
        return {"win-x64": ["portable", "installed"],
                "linux-x64": ["deb", "appimage-refusal"],
                "osx-arm64": ["app", "launcher"]}[rid]

    @staticmethod
    def package_artifacts(rid):
        return {"win-x64": ["portable", "installed"],
                "linux-x64": ["deb", "appimage"],
                "osx-arm64": ["app"]}[rid]

    def expected_cases(self, role, rid):
        package = ["package-" + kind for kind in self.package_cases(rid)]
        composition = "production-composition" if self.final else "qualification-composition"
        return (["xunit-full", "native-ten-formats", "fuzz-shared", "fuzz-affected"] + package
                if role == "r2" else
                ["xunit-full", "xunit-scale", "xunit-budgets", "native-jobs", "interop-write",
                 "interop-cross", composition] + package)

    def xunit(self, case, rid):
        lane = {"xunit-full": "WP-W10-suites", "xunit-scale": "WP-W10-scale",
                "xunit-budgets": "WP-W10-budgets"}[case]
        suites = []
        for entry in self.inventory["lanes"][lane]:
            if rid not in entry.get("rids", [rid]):
                continue
            selected = [item for item in self.inventory["cases"] if
                        item["project"] == entry["project"] and rid in item["rids"] and
                        (item["kind"] == "ordinary" if case == "xunit-full" else
                         lane in item["qualifyingLanes"])]
            suites.append(dict(project=entry["project"], selection=entry["selection"],
                               assemblySha256="a" * 64, trxSha256="b" * 64, exitCode=0,
                               total=max(len(selected), 1), passed=max(len(selected), 1), skipped=0, failed=0,
                               cases=[dict(caseId=item["id"], outcome="Passed") for item in selected]))
        return dict(schema="filecat-cab-test-run/1", lane=lane, rid=rid,
                    testedCommit=self.commit, testedTree=self.tree, sourcePacketSha256="c" * 64,
                    inventorySha256=sha(INVENTORY), suites=suites)

    @staticmethod
    def cabinet(index, machine, mode):
        largest = index >= 42
        required = (TOOLS if machine == "windows-test" else
                    [] if largest else ["bsdtar"])
        file = ("W-18-largest-stored.cab" if index == 41 else
                "W-18-largest-raw-mszip.cab" if index == 42 else f"cab-{index}.cab")
        # A writer's report keeps its plan's order; the Windows cross extraction lists the files it found by name.
        members = [dict(name=name, bytes=size, sha256=digest * 64) for name, size, digest in
                   [("text.txt", 200, "1"), ("small.txt", 45, "2"), ("bin/code.bin", 131, "3")]]
        if mode == "extract":
            members.sort(key=lambda member: member["name"])
        return dict(id="W-18" if largest else "W-01", file=file,
                    bytes=1024, sha256="d" * 64, tablesSha256=None, members=members,
                    result="passed", extractions=[
                        dict(tool=tool, present=tool in required, applicable=tool in required,
                             result="passed" if tool in required else "not applicable")
                        for tool in TOOLS])

    def matrix_reports(self):
        reports = []
        comparison_rows = []
        for mode, machine, source in [
            ("write", "windows-test", "windows-test"),
            ("write", "linux-test", "linux-test"),
            ("write", "macos-test", "macos-test"),
            ("extract", "windows-test", "linux-test"),
            ("extract", "windows-test", "macos-test"),
        ]:
            cabinets = [self.cabinet(i, machine, mode) for i in range(43 if mode == "write" else 41)]
            path = write(self.folder / (mode + "-" + source + ".json"),
                         dict(schema="filecat-cab-interop/1", mode=mode, machine=machine,
                              sourceMachine=source, commit=self.commit, cabinets=cabinets))
            reports.append(dict(file=path.name, sha256=sha(path)))
            if mode == "write":
                comparison_rows.extend(dict(sourceMachine=source, file=cabinet["file"],
                                            sha256=cabinet["sha256"], comparison="identical-bytes")
                                       for cabinet in cabinets)
        self.comparison = dict(schema="filecat-cab-interop-comparison/1", commit=self.commit,
                               result="passed", cabinetsPerMachine=43,
                               crossExtractCabinetsPerMachine=41, rows=comparison_rows, reports=reports)

    def receipt(self, case, rid, machine):
        if case.startswith("xunit-"):
            return self.xunit(case, rid)
        if case == "interop-write":
            return json.loads((self.folder / ("write-" + machine + ".json")).read_text())
        if case == "interop-cross":
            return self.comparison
        result = dict(schema="filecat-cab-evidence/1", caseId=case, rid=rid,
                      testedCommit=self.commit, result="passed",
                      sources=[dict(file=self.source.name, sha256=sha(self.source))])
        if case == "native-ten-formats":
            result["formats"] = [dict(format=name, result="passed") for name in FORMATS]
        elif case == "native-jobs":
            result["operations"] = [dict(operation=name, result="passed")
                                    for name in ["Pack", "Add", "Delete", "Test"]]
        elif case.startswith("fuzz-"):
            def family(name, targets):
                return dict(family=name, cpuSeconds=24 * 3600, floorCpuSeconds=24 * 3600,
                            targets=[dict(target=target, cpuSeconds=(24 - 2 * (len(targets) - 1)) * 3600
                                          if index == 0 else 2 * 3600)
                                     for index, target in enumerate(targets)])
            if case == "fuzz-shared":
                result.update(family("shared", SHARED_TARGETS))
                result["reach"] = {"record-kind-9": 1000, "input-schema-4-attributes": 1000}
            else:
                result["families"] = [family(name, targets) for name, targets in FUZZ_FAMILIES]
        elif case == "qualification-composition":
            result.update(mode="qualification", cabBackend="present", productionCabRoute="unlisted")
        elif case == "production-composition":
            # The composition probe's report on the runtime's payload, a checked source the receipt names.
            payload = self.payload_folders[rid]
            probe = write(self.folder / (rid + "-composition-probe.json"),
                          dict(schema="filecat-cab-composition-probe/1", rid=rid, testedCommit=self.commit,
                               appAssemblySha256=sha(payload / "FileCat.dll"),
                               workerSha256=sha(payload / WORKERS[rid]),
                               qualificationFormats=QUALIFICATION_FORMATS, productionFormats=PRODUCTION_FORMATS,
                               result="passed"))
            result["sources"].append(dict(file=probe.name, sha256=sha(probe)))
            result.update(mode="production", cabBackend="present", productionCabRoute="listed", probeReport=probe.name)
        elif case.startswith("package-"):
            kind = {"package-launcher": "app",
                    "package-appimage-refusal": "appimage"}.get(case, case.removeprefix("package-"))
            package = next(path for other_rid, other_kind, path in self.packages
                           if other_rid == rid and other_kind == kind)
            worker, app = self.workers[rid], self.apps[rid]
            result["sources"].extend([dict(file=package.name, sha256=sha(package)),
                                      dict(file=worker.name, sha256=sha(worker)),
                                      dict(file=app.name, sha256=sha(app))])
            result.update(packageKind=kind, packageSha256=sha(package), workerSha256=sha(worker),
                          appAssemblySha256=sha(app),
                          routeOutcome="refused" if case == "package-appimage-refusal" else "passed",
                          extractionInventory=dict(packageSha256=sha(package), workerSha256=sha(worker),
                                                   workerPath="FileCatArchiveWorker", workerFile=worker.name,
                                                   appAssemblySha256=sha(app), appAssemblyPath="FileCat.dll",
                                                   appAssemblyFile=app.name, verification="passed"))
        return result

    def replace_receipt(self, rid, role, case, change):
        path = self.receipts[(rid, role, case)]
        receipt = json.loads(path.read_text(encoding="utf-8"))
        change(receipt)
        write(path, receipt)
        bundle_path = self.bundles[(rid, role)]
        bundle = json.loads(bundle_path.read_text(encoding="utf-8"))
        next(row for row in bundle["receipts"] if row["caseId"] == case)["sha256"] = sha(path)
        write(bundle_path, bundle)

    def replace_bundle(self, rid, role, change):
        path = self.bundles[(rid, role)]
        bundle = json.loads(path.read_text(encoding="utf-8"))
        change(bundle)
        write(path, bundle)

    def replace_probe(self, rid, change):
        """Change one runtime's composition probe report and bind the changed report in its production receipt."""
        path = self.folder / (rid + "-composition-probe.json")
        report = json.loads(path.read_text(encoding="utf-8"))
        change(report)
        write(path, report)
        self.replace_receipt(rid, "cab", "production-composition", lambda row: next(
            source for source in row["sources"] if source["file"] == path.name).update(sha256=sha(path)))

    def other_worker(self, rid, role, case):
        """A package lane that ran another build's worker, retained and bound as consistently as its own would be."""
        other = self.folder / (rid + "-other-worker.bin")
        other.write_bytes(("another build's worker " + rid).encode())

        def change(row):
            row.update(workerSha256=sha(other))
            row["extractionInventory"].update(workerSha256=sha(other), workerFile=other.name)
            row["sources"].append(dict(file=other.name, sha256=sha(other)))
        self.replace_receipt(rid, role, case, change)

    def other_app(self, rid, role, case):
        """A package lane that ran another build's FileCat.dll (an earlier candidate's package, whose worker is the same
        bytes), retained and bound as consistently as its own would be."""
        other = self.folder / (rid + "-other-FileCat.dll")
        other.write_bytes(self.apps[rid].read_bytes() + b" of an earlier candidate")

        def change(row):
            row.update(appAssemblySha256=sha(other))
            row["extractionInventory"].update(appAssemblySha256=sha(other), appAssemblyFile=other.name)
            row["sources"].append(dict(file=other.name, sha256=sha(other)))
        self.replace_receipt(rid, role, case, change)

    def replace_cross_members(self, source, change):
        """Change the first cabinet's members in the Windows cross extraction of `source`'s cabinets and bind the
        changed report in every route's matrix comparison."""
        path = self.folder / ("extract-" + source + ".json")
        report = json.loads(path.read_text(encoding="utf-8"))
        change(report["cabinets"][0]["members"])
        write(path, report)
        for rid, *_ in ROUTES:
            if (rid, "cab") in self.bundles:
                self.replace_receipt(rid, "cab", "interop-cross", lambda row: next(
                    item for item in row["reports"] if item["file"] == path.name).update(sha256=sha(path)))

    def earlier_receipt(self, rid, role, case, tested_commit, changed_paths=None):
        """Name an earlier tested commit for one receipt, with the input-equivalence record of the actual diff (or the
        given paths) from that commit to the candidate."""
        self.replace_receipt(rid, role, case, lambda row: row.update(testedCommit=tested_commit))
        bundle_path = self.bundles[(rid, role)]
        bundle = json.loads(bundle_path.read_text())
        entry = next(row for row in bundle["receipts"] if row["caseId"] == case)
        entry["testedCommit"] = tested_commit
        # As the manifest lists them: a renamed file under its old path and its new one.
        paths = git("diff", "--name-only", "--no-renames", tested_commit, self.commit).splitlines()
        equivalence = write(self.folder / (rid + "-" + role + "-" + case + "-equivalence.json"),
                            dict(schema="filecat-cab-input-equivalence/1", caseId=case,
                                 testedCommit=tested_commit, candidateCommit=self.commit,
                                 result="passed", changedPaths=paths if changed_paths is None else changed_paths))
        entry["inputEquivalence"] = dict(file=equivalence.name, sha256=sha(equivalence))
        write(bundle_path, bundle)


def run_manifest(tool, repo, output, evidence, packages, extra=(), payloads=(), allow_dirty=False):
    """Run one manifest tool over evidence, packages and payloads: its exit code, what it said, and the manifest it wrote.
    Without `allow_dirty` it runs as a release does, on a checkout that must be clean."""
    output = Path(output)
    output.unlink(missing_ok=True)
    args = ["dotnet", str(tool), "--repo", str(repo), "--out", str(output), *(["--allow-dirty"] if allow_dirty else []),
            *extra]
    for name, file in evidence:
        args.extend(["--evidence", name + "=" + str(file)])
    for rid, kind, path in packages:
        args.extend(["--package", rid + ":" + kind + "=" + str(path)])
    for rid, folder in payloads:
        args.extend(["--payload", rid + "=" + str(folder)])
    # A refusal quotes the text it refuses, which may hold characters the console's code page writes as other bytes.
    run = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")
    written = json.loads(output.read_text(encoding="utf-8")) if output.is_file() else None
    return run.returncode, run.stdout + run.stderr, written


def _remove(folder):
    def unlock(function, path, _):
        os.chmod(path, stat.S_IWRITE)
        function(path)
    shutil.rmtree(folder, onerror=unlock)


class Variant:
    """The manifest tool built from a commit that differs from the working tree's build inputs only in `changes`.

    `changes` maps a repository path to its new text, or to a function of its working-tree text. The commit is written
    under no ref (as the reuse cases' tested commits are), so nothing in the repository's refs, index or working tree
    changes; its clone shares this repository's objects and checks out only the build inputs. The tool is built with
    every output outside the clone, which is clean when the build records its state and after it. `dirty_build` builds it
    while the clone holds an untracked file, removed after the build: a tool whose own build recorded a dirty checkout."""

    def __init__(self, name, changes, dirty_build=False):
        self.name = name
        self.folder = Path(tempfile.mkdtemp(prefix="filecat-manifest-" + name + "-"))
        try:
            index = self.folder / "index"
            env = dict(os.environ, GIT_INDEX_FILE=str(index), **IDENTITY)
            git("read-tree", "HEAD", env=env)
            git("add", "-A", "--", *BUILD_PATHS, env=env)
            for path, change in changes.items():
                current = (ROOT / path).read_bytes().decode("utf-8").replace("\r\n", "\n")
                text = change(current) if callable(change) else change
                if text == current and not callable(change):
                    raise ValueError("a variant change leaves " + path + " as it is")
                blob = git("hash-object", "-w", "--stdin", "--no-filters", data=text.replace("\r\n", "\n").encode("utf-8"))
                git("update-index", "--add", "--cacheinfo", "100644," + blob + "," + path, env=env)
            tree = git("write-tree", env=env)
            self.commit = git("commit-tree", tree, "-p", "HEAD", "-m", "Manifest test variant: " + name, env=env)
            self.tree = tree
            self.repo = self.folder / "repo"
            git("clone", "--quiet", "--shared", "--no-checkout", str(ROOT), str(self.repo), cwd=self.folder)
            git("sparse-checkout", "set", "--no-cone", *["/" + path + ("/" if (ROOT / path).is_dir() else "")
                                                         for path in BUILD_PATHS], cwd=self.repo)
            git("checkout", "--quiet", "--detach", self.commit, cwd=self.repo)
            self.require_clean("checked out")
            dirt = self.repo / "uncommitted-while-building.txt"
            if dirty_build:
                dirt.write_text("an untracked file while the tool is built\n", encoding="utf-8")
            try:
                self.tool = build_tool(self.repo, self.folder / "artifacts")
            finally:
                dirt.unlink(missing_ok=True)
            self.require_clean("built")
        except BaseException:
            self.close()
            raise

    def status(self):
        return git("status", "--porcelain=v1", "--untracked-files=all", cwd=self.repo)

    def require_clean(self, when):
        if self.status():
            raise RuntimeError("the variant clone %s is not clean once %s: %s" % (self.repo, when, self.status()))

    @contextlib.contextmanager
    def dirty(self, path="uncommitted.txt", text="an untracked file\n"):
        """The clone with one uncommitted change for the length of the block: `path`'s new text (an untracked file by
        default, or a tracked file's edit), put back afterwards."""
        target = self.repo / path
        before = target.read_bytes() if target.exists() else None
        target.write_bytes(text.encode("utf-8"))
        try:
            if not self.status():
                raise RuntimeError("the change of %s leaves the clone clean" % path)
            yield
        finally:
            if before is None:
                target.unlink()
            else:
                target.write_bytes(before)
            self.require_clean("put back")

    def close(self):
        if self.folder.exists():
            _remove(self.folder)


def unlisted_route_list(text):
    """The working route list as it was before CAB was listed: the ten formats on three runtimes, citing the bare route
    IDs."""
    rows = [line for line in text.split("\n") if line.strip().startswith("new(ArchiveWriteFormat.Cab, ")]
    if len(rows) != len(ROUTES):
        raise ValueError("the route list does not hold one CAB route for each runtime")
    for row in rows:
        text = text.replace(row + "\n", "", 1)
    for name in ("Windows", "Linux", "MacOS"):
        cited = "ArchiveRouteEvidence.Requalification(ArchiveRouteEvidence." + name + ")"
        if text.count(cited) != 1:
            raise ValueError("the route list does not cite the requalification of " + name + " once")
        text = text.replace(cited, "ArchiveRouteEvidence." + name)
    return text


def one_route_list(text):
    """The working route list with CAB listed on win-x64 only."""
    for rid, fs in (("linux-x64", "ext4"), ("osx-arm64", "apfs")):
        row = next(line for line in text.split("\n") if line.strip().startswith('new(ArchiveWriteFormat.Cab, "' + rid + '"'))
        text = text.replace(row + "\n", "", 1)
    return text


def decision_answers(text, **answers):
    """The decision with the named routes' answers changed (`linux_x64="Not listed"`), in the decision's table and in the
    request table's "Owner's decision" column alike, as a changed decision records it."""
    for key, answer in answers.items():
        rid = key.replace("_", "-")
        fs = {"win-x64": "NTFS", "linux-x64": "ext4", "osx-arm64": "APFS"}[rid]
        old = "| `%s` (%s) | Listed |" % (rid, fs)
        if text.count(old) != 1:
            raise ValueError("the decision has no single listed row for " + rid)
        text = text.replace(old, "| `%s` (%s) | %s |" % (rid, fs, answer))
        text = request_answer(text, rid, answer)
    return text


def request_row(text, rid):
    """The request table's row for `rid` ("| `osx-arm64` | APFS | ... | Listed |")."""
    rows = [line for line in text.split("\n") if line.startswith("| `%s` |" % rid)]
    if len(rows) != 1:
        raise ValueError("the request table has no single row for " + rid)
    return rows[0]


def request_answer(text, rid, answer):
    """The record with the request table's "Owner's decision" cell for `rid` changed, and the decision's table as it was."""
    row = request_row(text, rid)
    cells = row.rsplit("|", 2)
    return text.replace(row, cells[0] + "| " + answer + " |", 1)
