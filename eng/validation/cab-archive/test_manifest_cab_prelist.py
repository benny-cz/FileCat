"""The release manifest's CAB route checks (CAB plan §9; `TESTS.md` §§2.30 and 2.34).

WP-X1's pre-list mode binds six route packets to per-case receipts and package bytes on a build that lists no CAB route;
it runs here on a variant whose route list has no CAB (`cab_route_fixture.Variant`). WP-X4's normal generation
checks a build that lists CAB routes: all three requalification bundles, exactly the approved routes' CAB bundles with
production receipts that name the candidate, the owner's dated decision against the build, and each runtime's payload
against the composition probe and the package lanes that ran it. It runs on this checkout's build as a clean candidate
(three routes) and on variants that list one route, or whose decision disagrees with the build, has no date or is dated
after its commit.

Both CAB modes run here as a release runs them: without --allow-dirty, on clean variant clones whose tools were built
with every output outside the clone. The candidate's binding has cases of its own: a dirty checkout with and without the
flag, a tool whose build recorded a dirty checkout, and a tool or FileCat.Core of another commit. The decision reader and
the route list's shape are driven from tables through `--check-cab-listing`, one change of the candidate's own decision
text or route list per case. The composition probe's own refusals run on a stand-in payload.

Run by hand from the checkout's root:

    python -I -X utf8 -m unittest discover -s eng/validation/cab-archive -p "test_manifest_cab_prelist.py" -v

It builds the manifest tool in seven variant clones and the composition probe once (about seven minutes), so it needs
the .NET SDK.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


def _load_fixture():
    spec = importlib.util.spec_from_file_location("cab_route_fixture", Path(__file__).resolve().parent / "cab_route_fixture.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


fx = _load_fixture()
ROOT = fx.ROOT
INVENTORY = fx.INVENTORY
write, sha = fx.write, fx.sha
# An earlier candidate. Its CAB evidence note and case inventory give the earlier blobs of two non-input changes; as a
# tested commit of its own it now differs from the candidate in product inputs too.
NON_INPUT_COMMIT = "303e72449f617e61dc87f73e648315273b7fa655"
ROUTE_TEST_COMMIT = "11cca275c5a6f38323adf4cb160845b8142a8b21"
FUZZ_COMMIT = NON_INPUT_COMMIT
# The earlier blob of CabPrelist's pinned runner exception: a receipt tested with it may be reused for a candidate that
# holds the later blob, which the candidate still does. The WorkerFrames harness blob is no longer an exception: a
# receipt tested before a harness change is refused.
WORKER_TARGETS = "eng/validation/archive-writing/ArchiveFuzzHarness/WorkerTargets.cs"
WORKER_TARGETS_BEFORE = "a2712a4bfc62982730ef3614750b0baeff74636d"
STRUCTURED_RUNNER = "eng/validation/archive-writing/run_structured_lanes_windows.ps1"
STRUCTURED_RUNNER_BEFORE = "c0a58e55b607026dfc46f262a2cdc3c5d92b98d1"
EVIDENCE_NOTE = "docs/validation/cab-archive/IMPLEMENTATION_STATUS.md"
INVENTORY_PATH = "eng/validation/cab-archive/test-cases.json"
TEST_PLAN = "docs/design/cab/TESTS.md"
# The fix after candidate 2769 that compares tabs shown through a link off the UI thread: two changed files and two new
# ones (None: absent at the earlier commit).
CANDIDATE_2769 = "2769443cd7fe06c8b635e3cc5dac65dd15e19e09"
LINKED_TAB_FIX = {"src/FileCat.App/ViewModels/MainViewModel.Operations.cs": CANDIDATE_2769,
                  "tests/FileCat.App.Tests/CabRecordingBackend.cs": CANDIDATE_2769,
                  "tests/FileCat.App.Tests/ArchiveLinkedTabRefreshTests.cs": None,
                  "tests/FileCat.Core.Tests/ArchiveLocalPathTests.cs": None}
UI_TEXT = "docs/design/cab/UI_TEXT.md"
ZIP_SEED_BASE_COMMIT = "4693358d699c43ec5b9bd63642486112479073bd"
PRODUCT_CHANGE_COMMIT = "17e6440816a9e3a4148b3992008003341c7c3392"
# The pre-list candidate, whose fuzz campaign the final candidate reuses. After it: the main merge's Disk Usage history
# navigation and the Linux package builder's publish modes (with a new test), then WP-X4's README line, route tests and
# the route list with its evidence IDs.
CANDIDATE_8C59 = "8c59e7765e0b6683443ae964ae4805b62946b384"
MAIN_MERGE_PATHS = ["eng/package-linux.sh", "eng/validation/test_package_linux_publish_modes.py",
                    "src/FileCat.App/Views/DiskSpaceWindow.cs", "src/FileCat.App/Views/DiskSpaceWindow.Indexed.cs",
                    "tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Indexed.cs",
                    "tests/FileCat.Rendering.Tests/AnalysisRenderingTests.Navigation.cs"]
LISTING_TEST_PATHS = ["README.md", "tests/FileCat.App.Tests/ArchiveProductionCompositionTests.cs",
                      "tests/FileCat.Core.Tests/ArchiveWriteRoutesTests.cs"]
# The fixes of the review of the first final candidate (3cf3) in files the fuzz build reads (both blobs pinned) and their
# Core test classes, which it does not compile.
WORKER_PROCESS = "src/FileCat.Core/Archives/MacOS/MacArchiveProcess.cs"
REVIEW_FIX_PATHS = [WORKER_PROCESS, "tests/FileCat.Core.Tests/CabSignedFixture.cs",
                    "tests/FileCat.Core.Tests/ArchiveWorkerSessionDiagnosticsTests.cs",
                    "tests/FileCat.Core.Tests/MacArchiveProcessTests.cs",
                    "tests/FileCat.Core.Tests/ArchiveDiscoveryWarningTests.cs"]
# After the fourth final candidate: the multipart RAR tests make their change-time changes two clock ticks later (WP-R4 in
# Windows Sandbox); a Core test class the harness does not compile.
TICK_FIX_PATHS = ["tests/FileCat.Core.Tests/ArchiveMultipartRarTests.cs"]
# After the fifth final candidate: main's merge 7728dc45b, the copy of a directly selected FTP file marked as a link (two
# Core files the fuzz build links, both blobs pinned, and FileCat.Remote with its tests) and the viewer's image copy (App
# and a rendering test), which the harness does not compile.
TRANSFER_EXECUTOR = "src/FileCat.Core/Jobs/StreamTransferExecutor.cs"
COPY_LINK_CORE_PATHS = [TRANSFER_EXECUTOR, "src/FileCat.Core/Resources/ResourceProvider.cs"]
# The final candidate the pre-list fuzz campaign carried over to (ROUTE-FINAL, CAB_ROUTE_FINAL_347B_20261206.md).
ROUTE_FINAL_CANDIDATE = "347b1632e00c63f9ba6ce185e3f6d48234e857e9"
COPY_LINK_OTHER_PATHS = ["src/FileCat.App/Views/ViewerWindow.cs", "src/FileCat.Remote/Sftp/SftpProvider.cs",
                         "tests/FileCat.Remote.Tests/FtpIntegrationTests.cs", "tests/FileCat.Remote.Tests/FtpJobTests.cs",
                         "tests/FileCat.Rendering.Tests/PictureClipboardTests.cs"]
# Record files of the fifth final candidate that are neither Markdown, JSON nor TRX (absent at 8c59): a retained edit check
# report and a replay report packet of its refreshed conditions.
RECORD_3480_PATHS = ["docs/validation/cab-archive/runs/AWQ-final-3480/edit-check-3480-win.txt",
                     "docs/validation/cab-archive/runs/ROUTE-FINAL-conditions-3480/replays/win-x64/"
                     "replay-3480-win-x64-cab-read.tar.gz"]
ROUTE_FILES = [fx.ROUTE_LIST, fx.ROUTE_EVIDENCE]
ROUTE_IDS = {rid: route for rid, fs, route, machine, system in fx.ROUTES}


def _undated(text):
    lines = text.split("\n")
    dated = [line for line in lines if line.startswith("Date: **")]
    if len(dated) != 1:
        raise ValueError("the decision has no single date line")
    return "\n".join(line for line in lines if line not in dated)


def _replace_once(text, old, new):
    if text.count(old) != 1:
        raise ValueError("the text does not hold exactly one " + old)
    return text.replace(old, new)


VARIANTS = {
    # The working tree's build as a clean candidate: CAB listed on the three runtimes, as the owner's decision lists it.
    "listed": lambda: {},
    # No CAB route: the ten formats on three runtimes, citing the bare route IDs, as the pre-list candidate 8c59 listed them.
    "unlisted": lambda: {fx.ROUTE_LIST: fx.unlisted_route_list},
    "one-route": lambda: {fx.ROUTE_LIST: fx.one_route_list,
                          fx.DECISION: lambda text: fx.decision_answers(text, linux_x64="Not listed",
                                                                        osx_arm64="Not listed")},
    "disagreement": lambda: {fx.DECISION: lambda text: fx.decision_answers(text, osx_arm64="Not listed")},
    "undated": lambda: {fx.DECISION: _undated},
    # The variants' commits are dated 5 December 2026 (cab_route_fixture.IDENTITY).
    "future-dated": lambda: {fx.DECISION: lambda text: _replace_once(text, "Date: **2 December 2026**",
                                                                      "Date: **6 December 2026**")},
    # The candidate again, its tool built while the clone held an untracked file.
    "dirty-build": lambda: {},
}
DIRTY_BUILDS = {"dirty-build"}
_built = {}


def variant(name):
    if name not in _built:
        _built[name] = fx.Variant(name, VARIANTS[name](), dirty_build=name in DIRTY_BUILDS)
    return _built[name]


def tearDownModule():
    for built in _built.values():
        built.close()


@unittest.skipIf(shutil.which("dotnet") is None, "the .NET SDK is unavailable")
class RouteCase(unittest.TestCase):
    """One set of route evidence per case, for the tool and candidate of the subclass's variant clone."""
    final = True
    prelist = False
    cab_rids = fx.RIDS
    variant = "listed"

    @classmethod
    def setUpClass(cls):
        cls.clone = variant(cls.variant)
        cls.tool, cls.repo, cls.commit, cls.tree = cls.clone.tool, cls.clone.repo, cls.clone.commit, cls.clone.tree
        cls.inventory = json.loads(INVENTORY.read_text(encoding="utf-8"))

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.built = fx.BundleBuilder(self.folder, self.commit, self.tree, self.inventory, final=self.final,
                                      cab_rids=self.cab_rids, tool=self.tool)
        self.source = self.built.source
        self.packages, self.receipts, self.bundles = self.built.packages, self.built.receipts, self.built.bundles
        self.payloads = self.built.payloads
        self.evidence = self.built.evidence + fx.edit_evidence(self.folder / "edit")

    def run_manifest(self, evidence=None, prelist=None, payloads=None, allow_dirty=False, tool=None, repo=None):
        return fx.run_manifest(tool or self.tool, repo or self.repo, self.folder / "manifest.json",
                               self.evidence if evidence is None else evidence, self.packages,
                               ["--cab-prelist"] if (self.prelist if prelist is None else prelist) else [],
                               payloads=self.payloads if payloads is None else payloads, allow_dirty=allow_dirty)

    def replace_receipt(self, rid, role, case, change):
        self.built.replace_receipt(rid, role, case, change)

    def replace_cross_members(self, source, change):
        self.built.replace_cross_members(source, change)

    def earlier_receipt(self, rid, role, case, changed_paths=None, tested_commit=NON_INPUT_COMMIT):
        self.built.earlier_receipt(rid, role, case, tested_commit, changed_paths)

    def refused(self, *expected, **run):
        code, message, written = self.run_manifest(**run)
        self.assertEqual(2, code, message)
        for text in expected:
            self.assertIn(text, message)
        self.assertIsNone(written)
        return message

    def commit_tested_before(self, *paths):
        """A tested commit whose tree is the candidate's except for `paths`, which hold their earlier blobs: the pinned
        runner blob, an earlier WorkerFrames harness blob, the earlier candidate's case inventory, test plan, UI
        text and CAB evidence note, the paths changed after 8c59 at their 8c59 blobs, and "edited route list" (8c59's
        route list with a line added). The historical commits that once differed from the
        candidate only there now differ in product inputs too, because later work changed the product; this commit
        keeps each case about the non-input change alone. It is written to the object store under no ref."""
        def rev(name):
            return subprocess.check_output(["git", "-C", str(ROOT), "rev-parse", name], text=True).strip()

        def at_8c59(path):
            found = subprocess.run(["git", "-C", str(ROOT), "rev-parse", "--verify", "--quiet",
                                    CANDIDATE_8C59 + ":" + path], capture_output=True, text=True)
            return found.stdout.strip() if found.returncode == 0 else None
        earlier = {WORKER_TARGETS: WORKER_TARGETS_BEFORE, STRUCTURED_RUNNER: STRUCTURED_RUNNER_BEFORE,
                   EVIDENCE_NOTE: rev(NON_INPUT_COMMIT + ":" + EVIDENCE_NOTE),
                   INVENTORY_PATH: rev(NON_INPUT_COMMIT + ":" + INVENTORY_PATH),
                   TEST_PLAN: rev(NON_INPUT_COMMIT + ":" + TEST_PLAN), UI_TEXT: rev(NON_INPUT_COMMIT + ":" + UI_TEXT)}
        earlier.update({path: rev(commit + ":" + path) if commit else None for path, commit in LINKED_TAB_FIX.items()})
        earlier.update({path: at_8c59(path) for path in
                        MAIN_MERGE_PATHS + LISTING_TEST_PATHS + ROUTE_FILES + REVIEW_FIX_PATHS + TICK_FIX_PATHS +
                        COPY_LINK_CORE_PATHS + COPY_LINK_OTHER_PATHS + RECORD_3480_PATHS})
        # A route list of 8c59's blob with one more comment line: a later edit that the pinned exception must not cover.
        earlier["edited route list"] = fx.git("hash-object", "-w", "--stdin", "--no-filters", data=(
            fx.git("cat-file", "-p", CANDIDATE_8C59 + ":" + fx.ROUTE_LIST) + "\n// edited\n").encode("utf-8"))
        # The macOS worker process of 8c59 with one more comment line: another blob the pinned exception must not cover.
        earlier["edited worker process"] = fx.git("hash-object", "-w", "--stdin", "--no-filters", data=(
            fx.git("cat-file", "-p", CANDIDATE_8C59 + ":" + WORKER_PROCESS) + "\n// edited\n").encode("utf-8"))
        # The transfer executor of 8c59 with one more comment line: a blob the merge's pinned exception must not cover.
        earlier["edited transfer executor"] = fx.git("hash-object", "-w", "--stdin", "--no-filters", data=(
            fx.git("cat-file", "-p", CANDIDATE_8C59 + ":" + TRANSFER_EXECUTOR) + "\n// edited\n").encode("utf-8"))
        aliases = {"edited route list": fx.ROUTE_LIST, "edited worker process": WORKER_PROCESS,
                   "edited transfer executor": TRANSFER_EXECUTOR}
        for key in paths:
            self.assertNotEqual(earlier[key], rev(self.commit + ":" + aliases.get(key, key)), key)
        with tempfile.TemporaryDirectory() as folder:
            env = dict(os.environ, GIT_INDEX_FILE=str(Path(folder) / "index"), **fx.IDENTITY)

            def git(*args):
                return subprocess.check_output(["git", "-C", str(ROOT), *args], text=True, env=env).strip()
            git("read-tree", self.commit)
            for key in paths:
                path = aliases.get(key, key)
                if earlier[key] is None:
                    git("update-index", "--force-remove", path)
                else:
                    git("update-index", "--cacheinfo", "100644," + earlier[key] + "," + path)
            return git("commit-tree", git("write-tree"), "-m", "Tested commit of a reused receipt")

    def commit_moved_from(self, source, target):
        """A tested commit whose tree is the candidate's except that `target`'s file is at `source` (which the candidate
        does not hold): between it and the candidate, git's rename detection sees `source` renamed to `target`. It is
        written to the object store under no ref."""
        with tempfile.TemporaryDirectory() as folder:
            env = dict(os.environ, GIT_INDEX_FILE=str(Path(folder) / "index"), **fx.IDENTITY)

            def git(*args):
                return subprocess.check_output(["git", "-C", str(ROOT), *args], text=True, env=env).strip()
            git("read-tree", self.commit)
            blob = git("rev-parse", self.commit + ":" + target)
            git("update-index", "--force-remove", target)
            git("update-index", "--add", "--cacheinfo", "100644," + blob + "," + source)
            return git("commit-tree", git("write-tree"), "-m", "Tested commit of a reused receipt")

    def earlier_suite(self, rid, role, case, inventory_sha256, tested=None):
        """An xUnit receipt of an earlier tested commit, derived under the given inventory."""
        tested = tested or self.commit_tested_before(INVENTORY_PATH, EVIDENCE_NOTE)
        tree = subprocess.check_output(["git", "-C", str(ROOT), "rev-parse", tested + "^{tree}"], text=True).strip()
        self.earlier_receipt(rid, role, case, tested_commit=tested)
        self.replace_receipt(rid, role, case, lambda row: row.update(testedTree=tree, inventorySha256=inventory_sha256))


class CabPrelistManifest(RouteCase):
    """WP-X1: the pre-list mode on the build that lists no CAB route, with the qualification-only receipts."""
    final = False
    prelist = True
    variant = "unlisted"

    def setUp(self):
        super().setUp()
        # The existing routes' own archive lanes, under the IDs the unlisted build's ten formats cite.
        for rid, fs, route, machine, system in fx.ROUTES:
            full = self.folder / (rid + "-full.zip")
            full.write_bytes(b"existing archive route " + rid.encode())
            self.evidence.append((route + "/full", full))

    def test_accepts_six_complete_bundles(self):
        code, message, written = self.run_manifest()
        self.assertEqual(0, code, message)
        self.assertEqual(self.commit, written["cabPrelist"]["candidateCommit"])
        self.assertIs(True, written["cabPrelist"]["cleanCheckout"])
        self.assertEqual("clean", written["application"]["toolBuildState"])
        self.assertNotIn("cabRoutes", written)

    def test_refuses_a_dirty_checkout_even_with_allow_dirty(self):
        """The pre-list manifest names its candidate as what was qualified, so a dirty tree is refused under the flag."""
        with self.clone.dirty():
            self.refused("The checkout has uncommitted changes, and a CAB route manifest names a clean candidate: "
                         "--allow-dirty does not apply to a build that lists CAB routes or to --cab-prelist.", allow_dirty=True)

    def test_existing_generation_without_the_flag_still_works_on_the_unlisted_build(self):
        evidence = [(name, path) for name, path in self.evidence if not name.endswith(("/r2", "/cab"))]
        code, message, written = self.run_manifest(evidence, prelist=False)
        self.assertEqual(0, code, message)
        self.assertNotIn("cabPrelist", written)
        self.assertNotIn("cabRoutes", written)
        self.assertIn("30 archive routes and 3 edit-storage routes listed", message)

    def test_existing_generation_still_takes_allow_dirty_on_the_unlisted_build(self):
        """Outside the CAB modes --allow-dirty works as before: the manifest is written and says the checkout was not
        clean."""
        evidence = [(name, path) for name, path in self.evidence if not name.endswith(("/r2", "/cab"))]
        with self.clone.dirty():
            refused = self.run_manifest(evidence, prelist=False)
            code, message, written = self.run_manifest(evidence, prelist=False, allow_dirty=True)
        self.assertEqual(2, refused[0], refused[1])
        self.assertIn("The checkout has uncommitted changes; a release manifest names a clean commit.", refused[1])
        self.assertEqual(0, code, message)
        self.assertIs(False, written["application"]["cleanCheckout"])
        self.assertIn("uncommitted.txt", written["application"]["uncommittedStatus"])

    def test_accepts_earlier_native_receipt_with_inventory_and_evidence_changes(self):
        self.earlier_receipt("osx-arm64", "cab", "native-jobs",
                             tested_commit=self.commit_tested_before(INVENTORY_PATH, EVIDENCE_NOTE))
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_accepts_current_source_native_receipt_with_bounded_runner_and_inventory_changes(self):
        self.earlier_receipt("osx-arm64", "r2", "native-ten-formats",
                             tested_commit=self.commit_tested_before(STRUCTURED_RUNNER, INVENTORY_PATH, EVIDENCE_NOTE))
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_accepts_earlier_native_receipt_with_a_test_plan_change(self):
        self.earlier_receipt("win-x64", "cab", "native-jobs",
                             tested_commit=self.commit_tested_before(TEST_PLAN, EVIDENCE_NOTE))
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_earlier_native_receipt_with_a_ui_text_change(self):
        # The CAB text oracle of the tests reads UI_TEXT.md, so a change there is a test input.
        self.earlier_receipt("win-x64", "cab", "native-jobs",
                             tested_commit=self.commit_tested_before(UI_TEXT, EVIDENCE_NOTE))
        self.refused("Input equivalence")

    def test_accepts_earlier_interop_and_fuzz_receipts_across_the_linked_tab_fix(self):
        tested = self.commit_tested_before(*LINKED_TAB_FIX, INVENTORY_PATH, TEST_PLAN, EVIDENCE_NOTE)
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=tested)
        self.replace_receipt("linux-x64", "cab", "interop-write", lambda row: row.update(commit=tested))
        self.earlier_receipt("osx-arm64", "r2", "fuzz-shared", tested_commit=tested)
        self.earlier_receipt("win-x64", "r2", "fuzz-affected", tested_commit=tested)
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_earlier_native_receipt_across_the_linked_tab_fix(self):
        # The native selection runs App tests: the App change is an input to it.
        self.earlier_receipt("osx-arm64", "r2", "native-ten-formats",
                             tested_commit=self.commit_tested_before(*LINKED_TAB_FIX, EVIDENCE_NOTE))
        self.refused("Input equivalence")

    def test_refuses_earlier_native_receipt_with_a_fuzz_harness_change(self):
        self.earlier_receipt("osx-arm64", "cab", "native-jobs",
                             tested_commit=self.commit_tested_before(WORKER_TARGETS, EVIDENCE_NOTE))
        self.refused("Input equivalence")

    def test_accepts_earlier_full_suite_derived_under_the_candidate_inventory(self):
        self.earlier_suite("linux-x64", "r2", "xunit-full", sha(INVENTORY))
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_earlier_full_suite_derived_under_its_own_inventory(self):
        earlier = subprocess.check_output(["git", "-C", str(ROOT), "show", NON_INPUT_COMMIT + ":" + INVENTORY_PATH])
        self.earlier_suite("linux-x64", "r2", "xunit-full", hashlib.sha256(earlier).hexdigest())
        self.refused("inventory")

    def test_refuses_earlier_fuzz_receipt_with_changed_worker_target(self):
        self.earlier_receipt("linux-x64", "r2", "fuzz-shared", tested_commit=FUZZ_COMMIT)
        self.refused("Input equivalence")

    def test_refuses_earlier_fuzz_receipt_with_changed_zip_seed(self):
        self.earlier_receipt("linux-x64", "r2", "fuzz-affected", tested_commit=ZIP_SEED_BASE_COMMIT)
        self.refused("Input equivalence")

    def test_refuses_earlier_fuzz_receipt_before_the_compound_reader_fix(self):
        self.earlier_receipt("linux-x64", "r2", "fuzz-shared",
                             tested_commit="c97ec65089670bab72db616716d3aef70e6d12a1")
        self.refused("Input equivalence")

    def test_accepts_earlier_interop_receipt_with_inventory_change(self):
        tested = self.commit_tested_before(INVENTORY_PATH, EVIDENCE_NOTE)
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=tested)
        self.replace_receipt("linux-x64", "cab", "interop-write", lambda row: row.update(commit=tested))
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_earlier_interop_receipt_before_extractor_selector_changed(self):
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=ROUTE_TEST_COMMIT)
        self.refused("Input equivalence")

    def test_refuses_earlier_interop_receipt_with_app_product_changes(self):
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=PRODUCT_CHANGE_COMMIT)
        self.refused("Input equivalence")

    def test_refuses_earlier_full_suite_with_app_test_changes(self):
        self.earlier_receipt("linux-x64", "r2", "xunit-full", tested_commit=ROUTE_TEST_COMMIT)
        self.refused("Input equivalence")

    def test_refuses_false_input_equivalence(self):
        self.earlier_receipt("osx-arm64", "cab", "native-jobs", ["src/FileCat.Core/changed.cs"])
        self.refused("Input equivalence")

    def test_refuses_missing_r2_even_when_cab_bundle_is_present(self):
        evidence = [(name, path) for name, path in self.evidence if name != "AWQ-linux-x64-ext4/r2"]
        self.refused("AWQ-linux-x64-ext4/r2", evidence=evidence)

    def test_refuses_nested_only_r2_id(self):
        evidence = [(name + "/child" if name == "AWQ-linux-x64-ext4/r2" else name, path)
                    for name, path in self.evidence]
        self.refused("AWQ-linux-x64-ext4/r2", evidence=evidence)

    def test_refuses_focused_receipt_disguised_as_full_suite(self):
        self.replace_receipt("osx-arm64", "cab", "xunit-full",
                             lambda row: row["suites"][0].update(selection="wp-w10-budgets-core"))
        self.refused("focused")

    def test_refuses_skipped_required_case(self):
        self.replace_receipt("win-x64", "r2", "xunit-full",
                             lambda row: row["suites"][0]["cases"][0].update(outcome="NotExecuted"))
        self.refused("skipped")

    def test_refuses_suite_total_smaller_than_its_case_list(self):
        self.replace_receipt("win-x64", "r2", "xunit-full",
                             lambda row: row["suites"][0].update(total=1, passed=1, skipped=0))
        self.refused("focused")

    def test_refuses_package_digest_that_does_not_match_manifest(self):
        self.replace_receipt("linux-x64", "cab", "package-deb",
                             lambda row: row.update(packageSha256="f" * 64))
        self.refused("package lane")

    def test_refuses_package_changed_after_its_lane(self):
        package = next(path for rid, kind, path in self.packages
                       if rid == "osx-arm64" and kind == "app")
        package.write_bytes(package.read_bytes() + b"changed")
        self.refused("package lane")

    def test_refuses_changed_source_under_a_receipt(self):
        self.source.write_bytes(b"different source evidence")
        self.refused("source is missing or changed")

    def test_refuses_missing_case_inside_a_valid_bundle(self):
        self.built.replace_bundle("win-x64", "cab", lambda bundle: bundle.update(receipts=[
            row for row in bundle["receipts"] if row["caseId"] != "xunit-budgets"]))
        self.refused("xunit-budgets")

    def test_refuses_failed_interop_extraction_cell(self):
        self.replace_receipt("linux-x64", "cab", "interop-write",
                             lambda row: row["cabinets"][0]["extractions"][3].update(result="failed"))
        self.refused("matrix W cabinets")

    def test_refuses_comparison_rows_that_disagree_with_source_reports(self):
        self.replace_receipt("osx-arm64", "cab", "interop-cross",
                             lambda row: row["rows"][0].update(sha256="f" * 64))
        self.refused("comparison rows")

    def test_refuses_cross_extraction_with_a_changed_member(self):
        self.replace_cross_members("linux-test", lambda members: members[1].update(sha256="f" * 64))
        self.refused("linux-test/cab-0.cab was not cross-extracted from the writer's bytes")

    def test_refuses_cross_extraction_with_a_missing_member(self):
        self.replace_cross_members("macos-test", lambda members: members.pop())
        self.refused("macos-test/cab-0.cab was not cross-extracted from the writer's bytes")

    def test_refuses_legacy_fuzz_family_below_its_cpu_floor(self):
        self.replace_receipt("win-x64", "r2", "fuzz-affected",
                             lambda row: row["families"][2].update(cpuSeconds=2 * 3600))
        self.refused("24 CPU-hour floor")

    def test_refuses_fuzz_family_total_that_disagrees_with_targets(self):
        self.replace_receipt("linux-x64", "r2", "fuzz-shared",
                             lambda row: row["targets"][0].update(cpuSeconds=2 * 3600))
        self.refused("CPU total disagrees with its targets")

    def test_refuses_arbitrary_text_under_the_right_id(self):
        evidence = [(name, self.source if name == "AWQ-win-x64-NTFS/cab" else path)
                    for name, path in self.evidence]
        self.refused("AWQ-win-x64-NTFS/cab", evidence=evidence)

    def test_refuses_bundle_for_another_runtime(self):
        self.built.replace_bundle("osx-arm64", "r2", lambda bundle: bundle.update(rid="linux-x64"))
        self.refused("wrong schema, route, filesystem or candidate")

    def test_refuses_bundle_for_another_commit(self):
        self.built.replace_bundle("osx-arm64", "cab", lambda bundle: bundle.update(candidateCommit="0" * 40))
        self.refused("wrong schema, route, filesystem or candidate")

    def test_refuses_a_production_composition_in_a_pre_list_bundle(self):
        """The pre-list qualification composes CAB beside an unlisted production route; a production receipt is not it."""
        self.replace_receipt("win-x64", "cab", "qualification-composition",
                             lambda row: row.update(mode="production", productionCabRoute="listed"))
        self.refused("AWQ-win-x64-NTFS/cab", "not isolated from production routes")


class CabRoutesManifest(RouteCase):
    """WP-X4 on this checkout's build as a clean candidate, which lists CAB on all three runtimes as the owner's decision
    does."""

    def test_accepts_three_requalification_and_three_cab_bundles(self):
        code, message, written = self.run_manifest()
        self.assertEqual(0, code, message)
        self.assertIn("33 archive routes and 3 edit-storage routes listed", message)
        # Nine for the three runtimes (each one requalification bundle and its edit archive and check) and one CAB
        # bundle for each approved route; the receipts are the bundles' siblings, not entries of their own.
        self.assertEqual(12, len(written["evidence"]))
        routes = written["cabRoutes"]
        self.assertEqual(self.commit, routes["candidateCommit"])
        self.assertIs(True, routes["cleanCheckout"])
        self.assertEqual(fx.RIDS, routes["listed"])
        self.assertEqual((3, 3), (routes["requalificationBundles"], routes["cabRouteBundles"]))
        self.assertEqual("2 December 2026", routes["decision"]["date"])
        self.assertEqual(fx.git("rev-parse", self.commit + ":" + fx.DECISION), routes["decision"]["blob"])
        self.assertEqual(33, len(written["routes"]["archiveWrite"]))
        self.assertEqual({"AWQ-win-x64-NTFS/r2", "AWQ-win-x64-NTFS/cab", "AWQ-linux-x64-ext4/r2", "AWQ-linux-x64-ext4/cab",
                          "AWQ-osx-arm64-apfs/r2", "AWQ-osx-arm64-apfs/cab"},
                         {route["evidence"] for route in written["routes"]["archiveWrite"]})
        # The candidate's binding: a clean checkout, built clean, by a tool and FileCat.Core of this commit, and the
        # payloads its probe and package lanes ran.
        application = written["application"]
        self.assertIs(True, application["cleanCheckout"])
        self.assertEqual("clean", application["toolBuildState"])
        self.assertTrue(application["toolAssembly"].endswith("+" + self.commit), application["toolAssembly"])
        self.assertTrue(application["coreAssembly"].endswith("+" + self.commit), application["coreAssembly"])
        self.assertEqual([dict(rid=rid, appAssembly="FileCat.dll", appAssemblySha256=sha(folder / "FileCat.dll"),
                               worker=fx.WORKERS[rid], workerSha256=sha(folder / fx.WORKERS[rid]))
                          for rid, folder in self.payloads], routes["payloads"])

    def test_refuses_the_pre_list_mode_on_a_build_that_lists_cab(self):
        self.refused("--cab-prelist requires a build with no listed CAB route.", prelist=True)

    def test_refuses_a_production_composition_of_another_mode_or_without_the_cab_backend(self):
        for change in (dict(mode="qualification"), dict(cabBackend="absent")):
            with self.subTest(**change):
                self.setUp()
                self.replace_receipt("win-x64", "cab", "production-composition", lambda row: row.update(change))
                self.refused("AWQ-win-x64-NTFS/cab", "does not register the listed CAB route")

    def test_refuses_a_final_manifest_without_each_runtime_s_payload(self):
        """Every runtime, whatever the decision lists: each requalification's package lanes ran this build's workers."""
        for rid in fx.RIDS:
            with self.subTest(rid=rid):
                self.refused("A build that lists CAB routes needs the published payload of %s once "
                             "(--payload %s=<folder>), not 0 times." % (rid, rid),
                             payloads=[(other, folder) for other, folder in self.payloads if other != rid])

    def test_refuses_a_payload_given_twice(self):
        self.refused("needs the published payload of win-x64 once (--payload win-x64=<folder>), not 2 times.",
                     payloads=self.payloads + [self.payloads[0]])

    def test_refuses_a_payload_whose_application_names_another_commit(self):
        other = variant("unlisted")
        (self.built.payload_folders["osx-arm64"] / "FileCat.dll").write_bytes(Path(other.tool).read_bytes())
        self.refused("The osx-arm64 payload's FileCat.dll was built from %s, not %s." % (other.commit, self.commit))

    def test_refuses_a_payload_without_its_worker(self):
        (self.built.payload_folders["linux-x64"] / "FileCat").unlink()
        self.refused("The linux-x64 payload has no FileCat.")

    def test_refuses_a_probe_that_loaded_another_application_assembly(self):
        """The probe ran on another build's FileCat.dll: its report describes other bytes than the payload's."""
        self.built.replace_probe("win-x64", lambda report: report.update(appAssemblySha256="e" * 64))
        self.refused("AWQ-win-x64-NTFS/cab", "The production composition's probe loaded another FileCat.dll than the "
                     "win-x64 payload's")

    def test_refuses_a_probe_that_named_another_worker(self):
        self.built.replace_probe("linux-x64", lambda report: report.update(workerSha256="f" * 64))
        self.refused("AWQ-linux-x64-ext4/cab", "The production composition's probe named another worker than the "
                     "linux-x64 payload's FileCat")

    def test_refuses_a_probe_report_of_another_runtime_commit_result_or_composition(self):
        for name, change in (("rid", lambda report: report.update(rid="linux-x64")),
                             ("commit", lambda report: report.update(testedCommit=fx.git("rev-parse", "HEAD~1"))),
                             ("result", lambda report: report.update(result="failed")),
                             ("formats", lambda report: report.update(productionFormats=[
                                 name for name in fx.PRODUCTION_FORMATS if name != "Cab"]))):
            with self.subTest(name):
                self.setUp()
                self.built.replace_probe("osx-arm64", change)
                self.refused("AWQ-osx-arm64-apfs/cab", "is not a passing probe of this route's candidate that composes CAB")

    def test_refuses_a_production_composition_without_its_probe_report(self):
        def unchecked(row):
            # The runtime's passing report beside the receipt under another name, which the receipt does not hash.
            shutil.copyfile(self.built.folder / "win-x64-composition-probe.json", self.built.folder / "elsewhere.json")
            row.update(probeReport="elsewhere.json")
        for name, change, expected in (
                ("absent", lambda row: row.pop("probeReport"), "Missing or invalid probeReport."),
                ("not a checked source", unchecked, "probe report is not one of its checked sources: elsewhere.json")):
            with self.subTest(name):
                self.setUp()
                self.replace_receipt("win-x64", "cab", "production-composition", change)
                self.refused("AWQ-win-x64-NTFS/cab", expected)

    def test_refuses_a_package_lane_that_ran_another_worker(self):
        """A lane bound to its package and to an extracted worker it retained, as consistently as its own would be, but
        whose worker is not the payload's."""
        for rid, role, case, worker in (("linux-x64", "r2", "package-deb", "FileCat"),
                                        ("win-x64", "cab", "package-installed", "FileCat.exe"),
                                        ("osx-arm64", "cab", "package-launcher", "FileCatArchiveWorker")):
            with self.subTest(case=case):
                self.setUp()
                self.built.other_worker(rid, role, case)
                self.refused("%s/%s" % (ROUTE_IDS[rid], role),
                             "The package lane ran another worker than the %s payload's %s" % (rid, worker))

    def test_refuses_a_package_lane_that_ran_another_application_assembly(self):
        """A stale package of an earlier candidate: on Linux and macOS its worker (the .NET apphost, the C launcher) is the
        same bytes in every candidate, so only the FileCat.dll the lane ran, retained and bound as consistently as its
        own would be, tells it from the payload's."""
        for rid, role, case in (("linux-x64", "r2", "package-deb"), ("win-x64", "cab", "package-installed"),
                                ("osx-arm64", "cab", "package-launcher")):
            with self.subTest(case=case):
                self.setUp()
                self.built.other_app(rid, role, case)
                self.refused("%s/%s" % (ROUTE_IDS[rid], role),
                             "The package lane ran another FileCat.dll than the %s payload's" % rid)

    def test_refuses_a_package_lane_without_its_bound_application_assembly(self):
        """The FileCat.dll a package lane ran is named by the receipt and its extraction inventory alike, and retained."""
        def unretained(row):
            app = row["extractionInventory"]["appAssemblyFile"]
            row["sources"] = [source for source in row["sources"] if source["file"] != app]
        for name, change, expected in (
                ("absent", lambda row: row.pop("appAssemblySha256"), "Missing or invalid appAssemblySha256."),
                ("another in the inventory", lambda row: row["extractionInventory"].update(appAssemblySha256="d" * 64),
                 "The package's application assembly is not bound to its verified extraction inventory."),
                ("no path in the inventory", lambda row: row["extractionInventory"].update(appAssemblyPath=" "),
                 "The package's application assembly is not bound to its verified extraction inventory."),
                ("not retained", unretained,
                 "The package's extracted application assembly is not retained as a checked source.")):
            with self.subTest(name):
                self.setUp()
                self.replace_receipt("linux-x64", "cab", "package-appimage-refusal", change)
                self.refused("AWQ-linux-x64-ext4/cab", expected)

    def test_refuses_dot_dot_as_a_file_of_the_packet(self):
        """`..` names the packet's parent folder, never a file in it: each of the four places that read a leaf name
        refuses it as outside the packet (and not only because no file is there)."""
        tested = self.commit_tested_before(INVENTORY_PATH, EVIDENCE_NOTE)

        def equivalence(bundle):
            next(row for row in bundle["receipts"] if row["caseId"] == "xunit-scale")["inputEquivalence"].update(file="..")
        cases = (
            ("receipt", lambda: self.built.replace_bundle(
                "win-x64", "r2", lambda bundle: bundle["receipts"][0].update(file="..")),
             "AWQ-win-x64-NTFS/r2/xunit-full names a receipt outside its packet."),
            ("input equivalence", lambda: (self.earlier_receipt("win-x64", "cab", "xunit-scale", tested_commit=tested),
                                           self.built.replace_bundle("win-x64", "cab", equivalence)),
             "AWQ-win-x64-NTFS/cab: Input equivalence names a file outside the packet."),
            ("matrix report", lambda: self.replace_receipt(
                "osx-arm64", "cab", "interop-cross", lambda row: row["reports"][0].update(file="..")),
             "AWQ-osx-arm64-apfs/cab: A matrix W source report is outside its packet."),
            ("source", lambda: self.replace_receipt(
                "win-x64", "r2", "native-ten-formats", lambda row: row["sources"][0].update(file="..")),
             "AWQ-win-x64-NTFS/r2: The native-ten-formats receipt has an unsafe or duplicate source."),
        )
        for name, change, expected in cases:
            with self.subTest(name):
                self.setUp()
                change()
                self.refused(expected)

    def test_refuses_a_qualification_composition_in_a_final_bundle(self):
        """Pre-list qualification composition stays apart from the final production receipts."""
        self.replace_receipt("win-x64", "cab", "production-composition", lambda row: row.update(
            caseId="qualification-composition", mode="qualification", productionCabRoute="unlisted"))
        self.built.replace_bundle("win-x64", "cab", lambda bundle: next(
            row for row in bundle["receipts"] if row["caseId"] == "production-composition").update(
                caseId="qualification-composition"))
        self.refused("AWQ-win-x64-NTFS/cab", "unexpected or duplicate case: qualification-composition")

    def test_refuses_a_production_composition_without_the_listed_cab_route(self):
        self.replace_receipt("osx-arm64", "cab", "production-composition",
                             lambda row: row.update(productionCabRoute="unlisted"))
        self.refused("AWQ-osx-arm64-apfs/cab", "does not register the listed CAB route")

    def test_refuses_an_earlier_production_receipt_even_with_its_equivalence(self):
        """Production route, package and final suite receipts always name the actual release candidate."""
        tested = self.commit_tested_before(INVENTORY_PATH, EVIDENCE_NOTE)
        for rid, role, case in (("osx-arm64", "cab", "native-jobs"), ("linux-x64", "r2", "xunit-full"),
                                ("win-x64", "r2", "native-ten-formats"), ("linux-x64", "cab", "package-deb"),
                                ("win-x64", "cab", "production-composition"), ("osx-arm64", "r2", "package-launcher")):
            with self.subTest(case=case):
                self.setUp()
                self.earlier_receipt(rid, role, case, tested_commit=tested)
                self.refused(case + " was tested on " + tested, "names the release candidate " + self.commit)

    def test_accepts_earlier_receipts_of_other_conditions_with_their_equivalence(self):
        """Matrix W, scale, budgets and fuzz receipts carry over a non-input change with their input-equivalence record."""
        tested = self.commit_tested_before(INVENTORY_PATH, TEST_PLAN, EVIDENCE_NOTE)
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=tested)
        self.replace_receipt("linux-x64", "cab", "interop-write", lambda row: row.update(commit=tested))
        self.earlier_receipt("osx-arm64", "r2", "fuzz-shared", tested_commit=tested)
        self.earlier_receipt("win-x64", "r2", "fuzz-affected", tested_commit=tested)
        self.earlier_suite("osx-arm64", "cab", "xunit-budgets", sha(INVENTORY), tested=tested)
        self.earlier_suite("win-x64", "cab", "xunit-scale", sha(INVENTORY), tested=tested)
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_an_earlier_condition_across_a_test_input_change(self):
        self.earlier_receipt("win-x64", "cab", "xunit-scale",
                             tested_commit=self.commit_tested_before(UI_TEXT, EVIDENCE_NOTE))
        self.refused("AWQ-win-x64-NTFS/cab", "Input equivalence")

    def test_accepts_the_pre_list_fuzz_campaign_across_the_main_merge_and_the_listing(self):
        """The fuzz receipts of 8c59 carry over to the final candidate: between them lie App-only changes, the Linux
        package builder, tests the harness does not compile, the route list with its evidence IDs, and the review fixes
        in the macOS worker process and the signed fixture, whose blobs the exceptions pin, the multipart RAR tests'
        change-time changes, and main's copy of selected links (two Core files, pinned) with the viewer's image copy.
        (At a later commit that edits a pinned file again, this case fails: its exception no longer applies, and neither
        does the campaign.)"""
        tested = self.commit_tested_before(*MAIN_MERGE_PATHS, *LISTING_TEST_PATHS, *ROUTE_FILES, *REVIEW_FIX_PATHS,
                                           *TICK_FIX_PATHS, *COPY_LINK_CORE_PATHS, *COPY_LINK_OTHER_PATHS,
                                           *RECORD_3480_PATHS, EVIDENCE_NOTE)
        for rid in fx.RIDS:
            self.earlier_receipt(rid, "r2", "fuzz-shared", tested_commit=tested)
            self.earlier_receipt(rid, "r2", "fuzz-affected", tested_commit=tested)
        code, message, _ = self.run_manifest()
        if code != 0 and "Input equivalence does not match the candidate's non-input changes" in message:
            # The expiry the docstring names: a file whose blob an exception pins was edited after the ROUTE-FINAL
            # candidate, so the campaign carries over no further and a newer candidate requalifies its fuzz cases.
            edited = [path for path in (*REVIEW_FIX_PATHS, *COPY_LINK_CORE_PATHS)
                      if subprocess.run(["git", "-C", str(ROOT), "diff", "--quiet", ROUTE_FINAL_CANDIDATE, "HEAD", "--", path]).returncode]
            if edited:
                self.skipTest("the 8c59 fuzz campaign carried over to the ROUTE-FINAL candidate only; pinned files "
                              "changed since: " + ", ".join(edited))
        self.assertEqual(0, code, message)

    def test_refuses_other_conditions_across_the_route_listing(self):
        """The listing changes Core, which the suites, matrix W and the package lanes load: only fuzz receipts carry over
        it, so the scale run, which equivalence covers across a non-input change, does not."""
        self.earlier_receipt("win-x64", "cab", "xunit-scale", tested_commit=self.commit_tested_before(*ROUTE_FILES))
        self.refused("AWQ-win-x64-NTFS/cab", "Input equivalence")

    def test_refuses_the_fuzz_campaign_across_another_edit_of_the_macos_worker_process(self):
        """The review fixes' exception names both blobs of each file: a fuzz receipt tested on another worker process is
        refused."""
        self.earlier_receipt("osx-arm64", "r2", "fuzz-shared",
                             tested_commit=self.commit_tested_before("edited worker process"))
        self.refused("AWQ-osx-arm64-apfs/r2", "Input equivalence")

    def test_refuses_other_conditions_across_the_review_fixes(self):
        """The review fixes change Core and a fixture the suites compile: only fuzz receipts carry over them."""
        self.earlier_receipt("win-x64", "cab", "xunit-scale", tested_commit=self.commit_tested_before(*REVIEW_FIX_PATHS))
        self.refused("AWQ-win-x64-NTFS/cab", "Input equivalence")

    def test_refuses_other_conditions_across_the_change_time_tests(self):
        """The multipart RAR tests are compiled by the suites: only fuzz receipts carry over their change."""
        self.earlier_receipt("linux-x64", "cab", "xunit-budgets", tested_commit=self.commit_tested_before(*TICK_FIX_PATHS))
        self.refused("AWQ-linux-x64-ext4/cab", "Input equivalence")

    def test_refuses_other_conditions_across_the_copy_link_merge(self):
        """Main's copy of selected links changes Core, which the suites, matrix W and the package lanes load: only fuzz
        receipts carry over it."""
        self.earlier_receipt("osx-arm64", "cab", "xunit-scale",
                             tested_commit=self.commit_tested_before(*COPY_LINK_CORE_PATHS))
        self.refused("AWQ-osx-arm64-apfs/cab", "Input equivalence")

    def test_refuses_other_conditions_across_the_merged_remote_and_viewer_changes(self):
        """The merged Remote provider, viewer and their tests are built by the suites: only fuzz receipts carry over
        them."""
        self.earlier_receipt("win-x64", "cab", "xunit-budgets",
                             tested_commit=self.commit_tested_before(*COPY_LINK_OTHER_PATHS))
        self.refused("AWQ-win-x64-NTFS/cab", "Input equivalence")

    def test_refuses_the_fuzz_campaign_across_another_edit_of_the_transfer_executor(self):
        """The merge's exception names both blobs of each Core file: a fuzz receipt tested on another executor is
        refused."""
        self.earlier_receipt("win-x64", "r2", "fuzz-shared",
                             tested_commit=self.commit_tested_before("edited transfer executor"))
        self.refused("AWQ-win-x64-NTFS/r2", "Input equivalence")

    def test_accepts_earlier_receipts_across_the_fifth_candidate_s_record(self):
        """The fifth final candidate's retained edit check reports and replay report packets are records that no build,
        test or lane reads: every case's receipt carries over them with its input-equivalence record."""
        tested = self.commit_tested_before(*RECORD_3480_PATHS, EVIDENCE_NOTE)
        self.earlier_receipt("linux-x64", "cab", "interop-write", tested_commit=tested)
        self.replace_receipt("linux-x64", "cab", "interop-write", lambda row: row.update(commit=tested))
        self.earlier_suite("win-x64", "cab", "xunit-scale", sha(INVENTORY), tested=tested)
        code, message, _ = self.run_manifest()
        self.assertEqual(0, code, message)

    def test_refuses_the_fuzz_campaign_across_another_edit_of_the_route_list(self):
        """The exception names both blobs of each route file: a fuzz receipt tested on another route list is refused."""
        self.earlier_receipt("linux-x64", "r2", "fuzz-affected",
                             tested_commit=self.commit_tested_before("edited route list"))
        self.refused("AWQ-linux-x64-ext4/r2", "Input equivalence")

    def test_refuses_a_fuzz_input_renamed_to_a_permitted_path(self):
        """A Core source of the tested commit that the candidate holds under a permitted path (a validation note) is a
        fuzz input the candidate no longer compiles. Git's rename detection lists it under the new path alone, which is
        permitted; the manifest lists both paths (--no-renames), so the old one is checked, and a record that lists the
        rename as that detection does no longer matches."""
        moved_to = "docs/validation/cab-archive/ROUTE_BUNDLE_FORMAT.md"
        tested = self.commit_moved_from("src/FileCat.Core/Archives/Cab/CabMovedFuzzInput.cs", moved_to)
        for name, recorded in (("as rename detection lists it", [moved_to]), ("under both paths", None)):
            with self.subTest(name):
                self.setUp()
                self.earlier_receipt("linux-x64", "r2", "fuzz-affected", changed_paths=recorded, tested_commit=tested)
                self.refused("AWQ-linux-x64-ext4/r2", "Input equivalence does not match the candidate's non-input changes.")

    def test_refuses_the_main_merge_s_app_change_for_the_budget_run(self):
        """The Disk Usage change is App code, which the App suites load: it is equivalent for the fuzz harness alone."""
        self.earlier_receipt("osx-arm64", "cab", "xunit-budgets",
                             tested_commit=self.commit_tested_before("src/FileCat.App/Views/DiskSpaceWindow.cs"))
        self.refused("AWQ-osx-arm64-apfs/cab", "Input equivalence")

    def test_refuses_an_absent_windows_requalification(self):
        evidence = [(name, path) for name, path in self.evidence if name != "AWQ-win-x64-NTFS/r2"]
        self.refused("AWQ-win-x64-NTFS/r2", evidence=evidence)

    def test_refuses_arbitrary_text_as_the_windows_requalification(self):
        evidence = [(name, self.source if name == "AWQ-win-x64-NTFS/r2" else path) for name, path in self.evidence]
        self.refused("AWQ-win-x64-NTFS/r2", "Invalid evidence JSON", evidence=evidence)

    def test_refuses_a_cab_bundle_carried_only_below_its_id(self):
        evidence = [(name + "/child" if name == "AWQ-osx-arm64-apfs/cab" else name, path) for name, path in self.evidence]
        self.refused("AWQ-osx-arm64-apfs/cab needs exactly one bundle, found 0", evidence=evidence)

    def test_refuses_two_cab_bundles_of_one_route(self):
        evidence = self.evidence + [("AWQ-win-x64-NTFS/cab", self.bundles[("win-x64", "cab")])]
        self.refused("AWQ-win-x64-NTFS/cab needs exactly one bundle, found 2", evidence=evidence)

    def test_refuses_bundles_of_only_one_approved_route(self):
        evidence = [(name, path) for name, path in self.evidence
                    if name not in ("AWQ-linux-x64-ext4/cab", "AWQ-osx-arm64-apfs/cab")]
        self.refused("A listed route names evidence this manifest does not carry: AWQ-linux-x64-ext4/cab", evidence=evidence)

    def test_refuses_a_bundle_of_another_candidate(self):
        self.built.replace_bundle("win-x64", "cab", lambda bundle: bundle.update(
            candidateCommit=fx.git("rev-parse", "HEAD~1")))
        self.refused("AWQ-win-x64-NTFS/cab", "wrong schema, route, filesystem or candidate")

    def test_refuses_a_receipt_of_another_platform(self):
        self.replace_receipt("win-x64", "cab", "native-jobs", lambda row: row.update(rid="linux-x64"))
        self.refused("AWQ-win-x64-NTFS/cab", "native-jobs receipt has wrong identity or result")

    def test_refuses_a_package_lane_of_another_platform_s_package(self):
        portable = next(path for rid, kind, path in self.packages if kind == "portable")
        self.replace_receipt("linux-x64", "cab", "package-deb", lambda row: row.update(packageSha256=sha(portable)))
        self.refused("AWQ-linux-x64-ext4/cab", "package lane")

    def test_refuses_a_skipped_required_case(self):
        self.replace_receipt("osx-arm64", "r2", "xunit-full",
                             lambda row: row["suites"][0]["cases"][0].update(outcome="NotExecuted"))
        self.refused("AWQ-osx-arm64-apfs/r2", "skipped")

    def test_refuses_a_missing_case(self):
        self.built.replace_bundle("linux-x64", "cab", lambda bundle: bundle.update(receipts=[
            row for row in bundle["receipts"] if row["caseId"] != "production-composition"]))
        self.refused("AWQ-linux-x64-ext4/cab", "is missing production-composition")

    def test_refuses_a_duplicate_case(self):
        self.built.replace_bundle("osx-arm64", "cab", lambda bundle: bundle["receipts"].append(dict(bundle["receipts"][0])))
        self.refused("AWQ-osx-arm64-apfs/cab", "unexpected or duplicate case: xunit-full")


class CabOneRouteManifest(RouteCase):
    """WP-X4 on a build whose decision and route list name CAB on win-x64 only."""
    cab_rids = ["win-x64"]
    variant = "one-route"

    def test_accepts_three_requalification_bundles_and_the_approved_cab_bundle(self):
        code, message, written = self.run_manifest()
        self.assertEqual(0, code, message)
        self.assertIn("31 archive routes and 3 edit-storage routes listed", message)
        self.assertEqual(10, len(written["evidence"]))
        self.assertEqual(["win-x64"], written["cabRoutes"]["listed"])
        self.assertEqual((3, 1), (written["cabRoutes"]["requalificationBundles"], written["cabRoutes"]["cabRouteBundles"]))

    def test_refuses_an_absent_requalification_on_an_unapproved_platform(self):
        evidence = [(name, path) for name, path in self.evidence if name != "AWQ-linux-x64-ext4/r2"]
        self.refused("AWQ-linux-x64-ext4/r2", evidence=evidence)

    def test_refuses_an_invalid_requalification_on_an_unapproved_platform(self):
        evidence = [(name, self.source if name == "AWQ-osx-arm64-apfs/r2" else path) for name, path in self.evidence]
        self.refused("AWQ-osx-arm64-apfs/r2", evidence=evidence)
        self.setUp()
        self.replace_receipt("linux-x64", "r2", "fuzz-affected",
                             lambda row: row["families"][0].update(cpuSeconds=2 * 3600))
        self.refused("AWQ-linux-x64-ext4/r2", "24 CPU-hour floor")

    def test_refuses_cab_evidence_of_a_route_the_decision_leaves_unlisted(self):
        evidence = self.evidence + [("AWQ-linux-x64-ext4/cab", self.bundles[("win-x64", "cab")])]
        self.refused("AWQ-linux-x64-ext4/cab is carried, and the owner's decision of 2 December 2026 leaves linux-x64 unlisted",
                     evidence=evidence)

    def test_refuses_cab_evidence_below_the_id_of_a_route_the_decision_leaves_unlisted(self):
        evidence = self.evidence + [("AWQ-osx-arm64-apfs/cab/notes", self.source)]
        self.refused("AWQ-osx-arm64-apfs/cab is carried, and the owner's decision of 2 December 2026 leaves osx-arm64 unlisted",
                     evidence=evidence)


class CabDecisionDisagreement(RouteCase):
    """A build that lists CAB on three runtimes while the owner's decision lists two."""
    variant = "disagreement"

    def test_refuses_a_build_that_lists_a_route_the_decision_does_not(self):
        self.refused("The owner's decision of 2 December 2026 lists CAB on win-x64, linux-x64, and this build lists it on "
                     "win-x64, linux-x64, osx-arm64")


class CabUndatedDecision(RouteCase):
    """A decision without its date is no dated approval."""
    variant = "undated"

    def test_refuses_an_undated_decision(self):
        self.refused("The owner's decision is not dated.")


class CabFutureDatedDecision(RouteCase):
    """A decision dated after the commit that holds it: the tool reads that commit's own date, not a date it is given."""
    variant = "future-dated"

    def test_refuses_a_decision_dated_after_its_commit(self):
        self.refused("The owner's decision is dated 6 December 2026, after the commit that holds it (2026-12-05).")


class CabCandidateBinding(RouteCase):
    """A manifest of a build that lists CAB names a clean candidate, built clean, by a tool whose own assembly and
    FileCat.Core both come from that commit. Each case starts from evidence the manifest accepts (CabRoutesManifest)."""

    def test_refuses_a_dirty_checkout_without_allow_dirty(self):
        with self.clone.dirty():
            self.refused("The checkout has uncommitted changes; a release manifest names a clean commit.")

    def test_refuses_an_uncommitted_route_list_even_with_allow_dirty(self):
        """An uncommitted edit of the route list, with the flag a copied command line carries: the manifest would name
        the candidate for the working tree's routes. Put back, the same evidence is accepted."""
        route_list = self.clone.repo / fx.ROUTE_LIST
        with self.clone.dirty(fx.ROUTE_LIST, route_list.read_bytes().decode("utf-8") + "// an uncommitted edit\n"):
            self.refused("The checkout has uncommitted changes, and a CAB route manifest names a clean candidate: "
                         "--allow-dirty does not apply to a build that lists CAB routes or to --cab-prelist.", allow_dirty=True)
        code, message, written = self.run_manifest(allow_dirty=True)
        self.assertEqual(0, code, message)
        self.assertIs(True, written["cabRoutes"]["cleanCheckout"])

    def test_refuses_a_tool_built_from_a_dirty_checkout(self):
        """Its version names the bare commit whatever the tree held; the state its build recorded says otherwise."""
        built = variant("dirty-build")
        self.refused("This tool's build recorded the checkout as dirty, not clean: a CAB route manifest is written by a "
                     "tool built from the clean candidate.", tool=built.tool, repo=built.repo, payloads=[])

    def test_refuses_a_tool_whose_core_names_another_commit(self):
        other = variant("unlisted")
        tool = fx.hybrid_tool(self.folder / "hybrid", self.tool, other.tool)
        self.refused("This tool's FileCat.Core was built from %s, not %s." % (other.commit, self.commit), tool=tool)

    def test_refuses_a_tool_built_from_another_commit(self):
        """The rules that read the evidence are the tool's own code: its FileCat.Core naming the candidate is not enough."""
        other = variant("unlisted")
        tool = fx.hybrid_tool(self.folder / "hybrid", other.tool, self.tool)
        self.refused("This tool was built from %s, not %s." % (other.commit, self.commit), tool=tool)


def _route_rows(cab_rids=fx.RIDS):
    """A route list as the build lists it: the ten formats of each runtime citing `<route>/r2`, and CAB on `cab_rids`."""
    rows = [dict(format=name, rid=rid, fileSystem=fs, evidence=route + "/r2")
            for rid, fs, route, machine, system in fx.ROUTES for name in fx.FORMATS]
    return rows + [dict(format="Cab", rid=rid, fileSystem=fs, evidence=route + "/cab")
                   for rid, fs, route, machine, system in fx.ROUTES if rid in cab_rids]


def _in_decision(change):
    """A change of the owner's decision section alone (the record's other sections hold tables of their own)."""
    def apply(text):
        head, heading, section = text.partition("\n## Owner's decision\n")
        if not heading:
            raise ValueError("the record has no decision section")
        return head + heading + change(section)
    return apply


def _row(text, rid):
    """The decision's own row for `rid`."""
    rows = [line for line in text.split("\n") if line.startswith("| `%s` (" % rid)]
    if len(rows) != 1:
        raise ValueError("the decision has no single row for " + rid)
    return rows[0]


WORDS = '"you can enable final CAB writing route when it is ready"'
# A later decision's table: it marks osx-arm64 "Not listed".
LATER_TABLE = ("| Route | Listed or not listed | Owner's words |\n|---|---|---|\n| `win-x64` (NTFS) | Listed | %s |\n"
               "| `linux-x64` (ext4) | Listed | %s |\n| `osx-arm64` (APFS) | Not listed | \"not on macOS after all\" |\n"
               % (WORDS, WORDS))
SECOND_DECISION = "\n## Owner's decision\n\nDate: **4 December 2026**\n\n" + LATER_TABLE


def _later(heading, date="Date: **4 December 2026**\n\n"):
    """A later decision appended after the candidate's own, under `heading`."""
    return lambda text: text + "\n" + heading + "\n\n" + date + LATER_TABLE


def _before_decision(insert):
    """Lines inserted at the end of the section before the decision's heading."""
    return lambda text: _replace_once(text, "\n## Owner's decision\n", "\n" + insert + "\n## Owner's decision\n")


def _without_decision_column(text):
    """The record with the request table's last column, its "Owner's decision", taken away."""
    lines = text.split("\n")
    index = lines.index("| Route | Filesystem | Qualification evidence | Owner's decision |")
    while lines[index].startswith("|"):
        lines[index] = lines[index].rsplit("|", 2)[0] + "|"
        index += 1
    return "\n".join(lines)


def _after_date(insert):
    """Lines inserted in the decision after its date line's paragraph."""
    return _in_decision(lambda section: _replace_once(section, "was Passed for candidate 8c59.\n",
                                                      "was Passed for candidate 8c59.\n" + insert))


LAST_SECTION = "The owner's decision is not the last section of the record: \"%s\" follows it"
# Each case: its name, a change of the candidate's own decision text, and the refusal it must meet, which names the check.
DECISION_CASES = [
    ("no decision section", lambda text: _replace_once(text, "\n## Owner's decision\n", "\n## The owner's choice\n"),
     "The route decision record holds no owner's decision."),
    ("a second decision section", lambda text: text + SECOND_DECISION,
     "The route decision record holds 2 owner's decisions (## Owner's decision; ## Owner's decision)"),
    ("a revised decision under a heading of its own",
     lambda text: text + SECOND_DECISION.replace("## Owner's decision", "## Owner’s Decision (revised)"),
     "The route decision record holds 2 owner's decisions"),
    ("a revised decision with a typographic apostrophe and a no-break space",
     _later("## Owner" + chr(0x2019) + "s" + chr(0xA0) + "decision (revised)"),
     "The route decision record holds 2 owner's decisions (## Owner's decision; ## Owner"),
    # A later decision under a title that does not begin "Owner's decision": the decision is the record's last section.
    *[("a later decision headed " + heading, _later(heading), LAST_SECTION % heading)
      for heading in ("## Revised owner's decision", "## Owner's revised decision", "## Updated decision of the owner",
                      "#### Later", "<h2>Revised decision</h2>")],
    ("a later decision in bold under a heading of notes", _later("## Notes", "**Owner's decision of 4 December 2026**\n\n"),
     LAST_SECTION % "## Notes"),
    ("a later decision under a setext heading",
     lambda text: text + "\nRevised decision\n----------------\n\nDate: **4 December 2026**\n\n" + LATER_TABLE,
     LAST_SECTION % "Revised decision"),
    # Before the decision, no part of one: its table's header or a route's row, or a date line.
    ("a later decision's table before the decision",
     _before_decision("**Owner's decision of 4 December 2026**\n\n" + LATER_TABLE),
     "The owner's decision's table header stands outside its section: | Route | Listed or not listed | Owner's words |"),
    ("a route's answer before the decision",
     _before_decision("| osx-arm64 (APFS) | Not listed | \"not on macOS after all\" |\n"),
     "A route's answer stands outside the owner's decision: | osx-arm64 (APFS) | Not listed |"),
    ("a decision date before the decision", _before_decision("Decision date: 4 December 2026\n"),
     "A date line stands outside the owner's decision: Decision date: 4 December 2026"),
    ("a revision date before the decision", _before_decision("Revised on 4 December 2026: osx-arm64 is not listed.\n"),
     "A date line stands outside the owner's decision: Revised on 4 December 2026"),
    ("the decision one level down", lambda text: _replace_once(text, "\n## Owner's decision\n", "\n### Owner's decision\n"),
     "The owner's decision is headed \"### Owner's decision\", not \"## Owner's decision\"."),
    ("a second date line", _after_date("Date: **4 December 2026**\n"), "The owner's decision has more than one date line"),
    ("a second date line in another shape", _after_date("\n**Date:** 4 December 2026\n"),
     "The owner's decision has more than one date line"),
    ("a decision date in the decision", _after_date("\nDecision date: 4 December 2026\n"),
     "The owner's decision has more than one date line"),
    ("a revision date in the decision", _after_date("\nRevised on 4 December 2026: osx-arm64 is not listed.\n"),
     "The owner's decision has more than one date line"),
    ("a line that opens with a date in the decision", _after_date("\n4 December 2026: osx-arm64 is not listed.\n"),
     "The owner's decision has more than one date line"),
    ("no date line", _undated, "The owner's decision is not dated."),
    ("a date line not in the record's form", lambda text: _replace_once(
        text, "Date: **2 December 2026**", "Date: 2 December 2026"), "The owner's decision is not dated."),
    ("a date that does not exist", lambda text: _replace_once(
        text, "Date: **2 December 2026**", "Date: **31 November 2026**"), "The owner's decision is not dated."),
    ("a date after the commit", lambda text: _replace_once(
        text, "Date: **2 December 2026**", "Date: **6 December 2026**"),
     "The owner's decision is dated 6 December 2026, after the commit that holds it (2026-12-05)."),
    ("a route answered twice", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n",
        _row(section, "osx-arm64") + "\n| `win-x64` (NTFS) | Not listed | \"not yet\" |\n")),
     "The owner's decision answers twice for `win-x64` (NTFS)."),
    ("a contradicting row written without spaces", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n",
        _row(section, "osx-arm64") + "\n|`osx-arm64` (APFS)|Not listed|\"not on macOS after all\"|\n")),
     "The owner's decision answers twice for `osx-arm64` (APFS)."),
    ("an unrequested route", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n", _row(section, "osx-arm64") + "\n| `win-arm64` (NTFS) | Listed | %s |\n" % WORDS)),
     "The owner's decision answers for a route that was not requested: `win-arm64` (NTFS)"),
    ("another answer", lambda text: _replace_once(text, "| `linux-x64` (ext4) | Listed |", "| `linux-x64` (ext4) | Yes |"),
     "The owner's decision for `linux-x64` (ext4) is neither \"Listed\" nor \"Not listed\": Yes"),
    ("no words of the owner", _in_decision(lambda section: _replace_once(
        section, _row(section, "linux-x64"), "| `linux-x64` (ext4) | Listed | approved in person |")),
     "The owner's decision for `linux-x64` (ext4) quotes no words of the owner."),
    ("an unanswered route", _in_decision(lambda section: _replace_once(section, _row(section, "osx-arm64") + "\n", "")),
     "The owner's decision does not answer for every requested route: osx-arm64 unanswered."),
    ("a row of two cells", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n", _row(section, "osx-arm64") + "\n| `osx-arm64` (APFS) | Not listed |\n")),
     "A row of the owner's decision is not a route, an answer and the owner's words: | `osx-arm64` (APFS) | Not listed |"),
    ("a note in the table", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n", _row(section, "osx-arm64") + "\n| osx-arm64 not on macOS after all |\n")),
     "A row of the owner's decision is not a route, an answer and the owner's words: | osx-arm64 not on macOS after all |"),
    ("a withdrawal noted in the table", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n", _row(section, "osx-arm64") + "\n| osx-arm64 withdrawn on 4 December |\n")),
     "The owner's decision has more than one date line"),
    ("a second table", _in_decision(lambda section: _replace_once(
        section, _row(section, "osx-arm64") + "\n", _row(section, "osx-arm64") + "\n\n| Route | Listed or not listed | "
        "Owner's words |\n|---|---|---|\n| `osx-arm64` (APFS) | Not listed | \"not on macOS after all\" |\n")),
     "The owner's decision holds more than one table"),
    ("another header", _in_decision(lambda section: _replace_once(
        section, "| Route | Listed or not listed | Owner's words |", "| Route | Answer | Words |")),
     "The owner's decision's table does not open with its header"),
    ("no separator", _in_decision(lambda section: _replace_once(section, "|---|---|---|\n", "")),
     "The header of the owner's decision's table is not followed by its separator."),
    # The request table's "Owner's decision" column says what the decision says, for each requested route once.
    ("the request table withdrawing a route the decision lists",
     lambda text: fx.request_answer(text, "osx-arm64", "Not listed"),
     "The routes requested table records \"Not listed\" for osx-arm64, and the owner's decision says \"Listed\""),
    ("the decision withdrawing a route the request table lists", _in_decision(lambda section: _replace_once(
        section, "| `linux-x64` (ext4) | Listed |", "| `linux-x64` (ext4) | Not listed |")),
     "The routes requested table records \"Listed\" for linux-x64, and the owner's decision says \"Not listed\""),
    ("a route missing from the request table", lambda text: _replace_once(text, fx.request_row(text, "osx-arm64") + "\n", ""),
     "The routes requested table does not name every requested route: osx-arm64 missing."),
    ("a route twice in the request table", lambda text: _replace_once(
        text, fx.request_row(text, "win-x64") + "\n", (fx.request_row(text, "win-x64") + "\n") * 2),
     "The routes requested table names win-x64 twice."),
    ("the request table without its decision column", lambda text: _without_decision_column(text),
     "The routes requested table has no \"Route\" or no \"Owner's decision\" column: "
     "| Route | Filesystem | Qualification evidence |"),
]
# Each case: its name, a change of the build's own route list, and the refusal it must meet.
ROUTE_CASES = [
    ("a CAB route on an unrequested runtime", lambda rows: rows + [dict(
        format="Cab", rid="win-arm64", fileSystem="NTFS", evidence="AWQ-win-arm64-NTFS/cab")],
     "A listed CAB route is not a requested route with its own evidence: win-arm64 on NTFS, cited by AWQ-win-arm64-NTFS/cab."),
    ("a CAB route on another file system", lambda rows: [dict(row, fileSystem="btrfs") if row["format"] == "Cab" and
                                                        row["rid"] == "linux-x64" else row for row in rows],
     "A listed CAB route is not a requested route with its own evidence: linux-x64 on btrfs, cited by AWQ-linux-x64-ext4/cab."),
    ("a CAB route citing another ID", lambda rows: [dict(row, evidence="AWQ-osx-arm64-apfs/r2") if row["format"] == "Cab" and
                                                   row["rid"] == "osx-arm64" else row for row in rows],
     "A listed CAB route is not a requested route with its own evidence: osx-arm64 on apfs, cited by AWQ-osx-arm64-apfs/r2."),
    ("a CAB route listed twice", lambda rows: rows + [dict(
        format="Cab", rid="win-x64", fileSystem="NTFS", evidence="AWQ-win-x64-NTFS/cab")],
     "A listed CAB route is not a requested route with its own evidence: win-x64 on NTFS, cited by AWQ-win-x64-NTFS/cab."),
    ("a format citing the bare route", lambda rows: [dict(row, evidence="AWQ-linux-x64-ext4") if row["format"] == "Zip" and
                                                    row["rid"] == "linux-x64" else row for row in rows],
     "The ten formats' routes of linux-x64 do not cite their requalification AWQ-linux-x64-ext4/r2."),
    ("a format missing", lambda rows: [row for row in rows if (row["format"], row["rid"]) != ("Rar5", "osx-arm64")],
     "The ten formats' routes of osx-arm64 do not cite their requalification AWQ-osx-arm64-apfs/r2."),
    ("a format on another file system", lambda rows: [dict(row, fileSystem="ReFS") if row["format"] == "Tar" and
                                                     row["rid"] == "win-x64" else row for row in rows],
     "The ten formats' routes of win-x64 do not cite their requalification AWQ-win-x64-NTFS/r2."),
    ("an unexpected route", lambda rows: rows + [dict(
        format="Zip", rid="linux-arm64", fileSystem="ext4", evidence="AWQ-linux-arm64-ext4/r2")],
     "The build lists an unexpected archive route."),
    ("no CAB route", lambda rows: [row for row in rows if row["format"] != "Cab"],
     "The route list lists no CAB route"),
    ("a format the build does not know", lambda rows: rows + [dict(
        format="Cabinet", rid="win-x64", fileSystem="NTFS", evidence="AWQ-win-x64-NTFS/cab")],
     "A route row names no archive format: Cabinet"),
]


@unittest.skipIf(shutil.which("dotnet") is None, "the .NET SDK is unavailable")
class CabListingTable(unittest.TestCase):
    """What the final mode reads before any bundle, case by case (`--check-cab-listing`): the owner's decision, the route
    list's shape and their agreement, on the candidate's own decision text and route list with one change per case. The
    reader refuses what it would otherwise pass over, so each case either names its own check or would be accepted."""
    COMMITTED = "2026-12-05T00:00:00+00:00"  # the variants' commit date (cab_route_fixture.IDENTITY)

    @classmethod
    def setUpClass(cls):
        built = variant("listed")
        cls.tool = built.tool
        cls.decision = fx.git("show", built.commit + ":" + fx.DECISION) + "\n"

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)

    def check(self, decision=None, routes=None, committed=COMMITTED):
        path = self.folder / "ROUTE_DECISION.md"
        path.write_text(self.decision if decision is None else decision, encoding="utf-8", newline="\n")
        args = ["dotnet", str(self.tool), "--check-cab-listing", "--decision", str(path), "--committed", committed]
        if routes is not None:
            args += ["--routes", str(write(self.folder / "routes.json", routes))]
        # A refusal quotes the decision's line, which may hold characters the console's code page writes as other bytes.
        run = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")
        return run.returncode, run.stdout + run.stderr

    def assertRefused(self, expected, **check):
        code, said = self.check(**check)
        self.assertEqual(2, code, said)
        self.assertIn("Release manifest refused: " + expected, said)

    def test_accepts_the_candidate_s_decision_and_route_list(self):
        for name, routes in (("its own list", None), ("the same list as JSON", _route_rows())):
            with self.subTest(name):
                code, said = self.check(routes=routes)
                self.assertEqual(0, code, said)
                self.assertIn("the owner's decision of 2 December 2026 and the route list both list CAB on win-x64, "
                              "linux-x64, osx-arm64.", said)

    def test_accepts_one_approved_route_listed_alone(self):
        code, said = self.check(fx.decision_answers(self.decision, linux_x64="Not listed", osx_arm64="Not listed"),
                                _route_rows(["win-x64"]))
        self.assertEqual(0, code, said)
        self.assertIn("both list CAB on win-x64.", said)

    def test_accepts_a_decision_dated_on_its_commit_s_day(self):
        code, said = self.check(_replace_once(self.decision, "Date: **2 December 2026**", "Date: **5 December 2026**"))
        self.assertEqual(0, code, said)

    def test_refuses_each_decision_it_cannot_read_whole(self):
        for name, change, expected in DECISION_CASES:
            with self.subTest(name):
                self.assertRefused(expected, decision=change(self.decision))

    def test_refuses_each_route_list_of_another_shape(self):
        for name, change, expected in ROUTE_CASES:
            with self.subTest(name):
                self.assertRefused(expected, routes=change(_route_rows()))

    def test_refuses_a_decision_that_lists_a_route_the_build_does_not(self):
        """The other direction of CabDecisionDisagreement: the decision approves three routes, the build lists one."""
        self.assertRefused("The owner's decision of 2 December 2026 lists CAB on win-x64, linux-x64, osx-arm64, and this "
                           "build lists it on win-x64: the build lists exactly the approved routes.",
                           routes=_route_rows(["win-x64"]))


PROBE = "eng/validation/cab-archive/CabCompositionProbe/CabCompositionProbe.csproj"
# This platform's worker file, as the probe requires it beside the app.
PROBE_WORKER = {"win32": "FileCat.exe", "darwin": "FileCatArchiveWorker"}.get(sys.platform, "FileCat")


@unittest.skipIf(shutil.which("dotnet") is None, "the .NET SDK is unavailable")
class CabCompositionProbeRefusals(unittest.TestCase):
    """The composition probe's refusals, which come before it composes anything: its report describes one payload at
    one commit. An assembly built from a variant's commit (the manifest tool's own) stands in for the payload's
    FileCat.dll, so the composition itself, which needs the App, is not reached here: the real payloads run it."""

    @classmethod
    def setUpClass(cls):
        cls.build = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.build.cleanup)
        artifacts = Path(cls.build.name) / "artifacts"
        built = subprocess.run(["dotnet", "build", str(ROOT / PROBE), "-c", "Release", "--nologo", "-v", "q",
                                "-nodeReuse:false", "-p:UseSharedCompilation=false", "--artifacts-path", str(artifacts)],
                               capture_output=True, text=True)
        if built.returncode:
            raise RuntimeError("the composition probe does not build: " + (built.stdout + built.stderr)[-600:])
        cls.probe = artifacts / "bin/CabCompositionProbe/release/FileCat.CabCompositionProbe.dll"
        cls.listed, cls.other = variant("listed"), variant("unlisted")

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)

    def payload(self, core_of=None):
        """A payload of the listed variant's commit: its FileCat.dll, a FileCat.Core (of `core_of`'s build if given) and
        this platform's worker."""
        folder = self.folder / "payload"
        folder.mkdir()
        shutil.copyfile(self.listed.tool, folder / "FileCat.dll")
        shutil.copyfile(Path(core_of or self.listed.tool).parent / "FileCat.Core.dll", folder / "FileCat.Core.dll")
        (folder / PROBE_WORKER).write_bytes(b"the payload's worker")
        return folder

    def assertRefused(self, expected, app, worker, commit):
        run = subprocess.run(["dotnet", str(self.probe), "--app", str(app), "--worker", str(worker), commit],
                             capture_output=True, text=True)
        self.assertEqual(2, run.returncode, run.stdout + run.stderr)
        self.assertIn("Composition probe refused: " + expected, run.stderr)
        self.assertEqual("", run.stdout)

    def test_refuses_an_app_built_from_another_commit(self):
        folder = self.payload()
        self.assertRefused("The app was built from %s, not %s." % (self.listed.commit, self.other.commit),
                           folder / "FileCat.dll", folder / PROBE_WORKER, self.other.commit)

    def test_refuses_a_core_built_from_another_commit(self):
        folder = self.payload(core_of=self.other.tool)
        self.assertRefused("The app's FileCat.Core was built from %s, not %s." % (self.other.commit, self.listed.commit),
                           folder / "FileCat.dll", folder / PROBE_WORKER, self.listed.commit)

    def test_refuses_a_worker_from_outside_the_payload(self):
        folder = self.payload()
        elsewhere = self.folder / "elsewhere"
        elsewhere.mkdir()
        shutil.copyfile(folder / PROBE_WORKER, elsewhere / PROBE_WORKER)
        self.assertRefused("The worker is not the payload's own", folder / "FileCat.dll", elsewhere / PROBE_WORKER,
                           self.listed.commit)

    def test_refuses_a_commit_it_cannot_compare(self):
        folder = self.payload()
        self.assertRefused("The app or worker is missing, or the tested commit is not 40 lowercase hexadecimal digits.",
                           folder / "FileCat.dll", folder / PROBE_WORKER, self.listed.commit.upper())


if __name__ == "__main__":
    unittest.main()
