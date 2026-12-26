"""Controls for the case inventory and TRX receipt binding."""

import gzip
import importlib.util
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from xml.etree import ElementTree as ET


SCRIPT = Path(__file__).with_name("check-test-run.py")
SPEC = importlib.util.spec_from_file_location("cab_test_run", SCRIPT)
CHECK = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(CHECK)

CORE, APP = "FileCat.Core.Tests", "FileCat.App.Tests"
CORE_CLASS, APP_CLASS = f"{CORE}.Example", f"{APP}.Example"
QUALIFY = "CAB-FDI"
FILTER = "FullyQualifiedName~Example"


class TestRunReceiptTests(unittest.TestCase):
    def setUp(self):
        self.dirs = tempfile.TemporaryDirectory()
        self.addCleanup(self.dirs.cleanup)
        self.root = Path(self.dirs.name)
        self.checkout = self.root / "checkout"
        self.checkout.mkdir()
        self.run = self.root / "run"
        (self.run / "results").mkdir(parents=True)
        self.inventory = self.checkout / CHECK.INVENTORY
        self.inventory.parent.mkdir(parents=True)
        self.args = SimpleNamespace(run=self.run, inventory=self.inventory, checkout=self.checkout, lane=QUALIFY,
                                    rid="win-x64", commit=None, tree=None, source_packet=None, packet_sha256=None)

        full = [{"project": project, "selection": "full"} for project in (CORE, APP)]
        focused = [{"project": project, "selection": "foundation"} for project in (CORE, APP)]
        cases = []
        for case_id, project, variant in [("CAB-ONE", CORE, "1"), ("CAB-TWO", CORE, "2"), ("CAB-APP", APP, None)]:
            case = {"id": case_id, "project": project, "class": f"{project}.Example", "method": "SameMethod",
                    "package": "WP-F1", "rids": ["win-x64"], "kind": "ordinary", "qualifyingLanes": []}
            if variant is not None:
                case.update(displayName=f"private-display-{variant}", kind="required-opt-in", qualifyingLanes=[QUALIFY],
                            prerequisite="FILECAT_CAB_FDI=1")
            cases.append(case)
        self.write_json(self.inventory, {"schema": "filecat-cab-test-cases/1", "selections": {"foundation": FILTER},
                                         "lanes": {QUALIFY: focused, "ordinary-ci": focused, "G-READ": full}, "cases": cases})
        (self.checkout / ".gitignore").write_text("bin/\n", encoding="utf-8")
        self.git("init", "--quiet")
        self.git("-c", "core.autocrlf=false", "add", ".gitignore", CHECK.INVENTORY)
        self.git("-c", "user.name=Receipt Test", "-c", "user.email=test@example.test", "-c", "commit.gpgsign=false",
                 "-c", "core.autocrlf=false", "commit", "--quiet", "-m", "Test receipt inputs")
        for project in (CORE, APP):
            assembly = self.assembly(self.checkout, project)
            assembly.parent.mkdir(parents=True)
            assembly.write_bytes(project.encode("ascii"))
        self.suites = [{"name": project, "project": project, "filter": FILTER} for project in (CORE, APP)]
        self.env = {"FILECAT_CAB_FDI": "1"}
        self.core_rows = [("a", "SameMethod", "private-display-1", "Passed"), ("b", "SameMethod", "private-display-2", "Passed"),
                          ("c", "UntrackedMethod", "private-display-other", "NotExecuted")]
        self.app_rows = [("a", "SameMethod", "private-display-app", "Passed")]
        self.save_run()

    @staticmethod
    def write_json(path, value):
        path.write_bytes((json.dumps(value) + "\n").encode("utf-8"))

    @staticmethod
    def assembly(root, project):
        return root / "tests" / project / "bin" / "Release" / "net10.0" / f"{project}.dll"

    def git(self, *args):
        return CHECK.git(self.checkout, *args)

    def trx(self, project, rows, omit_definition=None):
        namespace = CHECK.NS["t"]
        ET.register_namespace("", namespace)
        doc = ET.Element(f"{{{namespace}}}TestRun")

        def add(parent, tag, **attributes):
            return ET.SubElement(parent, f"{{{namespace}}}{tag}", attributes)

        results = add(doc, "Results")
        definitions = add(doc, "TestDefinitions")
        defined = set()
        for test_id, method, display, outcome in rows:
            add(results, "UnitTestResult", testId=test_id, testName=display, outcome=outcome)
            if test_id != omit_definition and test_id not in defined:
                definition = add(definitions, "UnitTest", id=test_id, storage=f"/private/{project}.dll")
                add(definition, "TestMethod", className=f"{project}.Example", name=method)
                defined.add(test_id)
        total = len(rows)
        passed = sum(row[-1] == "Passed" for row in rows)
        skipped = sum(row[-1] == "NotExecuted" for row in rows)
        failed = total - passed - skipped
        add(add(doc, "ResultSummary"), "Counters", total=str(total), passed=str(passed), failed=str(failed))
        ET.ElementTree(doc).write(self.run / "results" / f"{project}.trx", encoding="utf-8")
        return {"total": total, "passed": passed, "skipped": skipped, "failed": failed, "counters_total": total}

    def save_run(self, *, omit_definition=None, core_exit=0):
        self.write_json(self.run / "invocation.json", {"rid": "win-x64", "suites": self.suites, "environment": self.env})
        counts = {CORE: self.trx(CORE, self.core_rows, omit_definition), APP: self.trx(APP, self.app_rows)}
        self.write_json(self.run / "summary.json", {"suites": counts, "ok": True, "exit_codes": {CORE: core_exit, APP: 0}})
        (self.run / "status.txt").write_text("PASS\n", encoding="utf-8")

    def sealed(self, tar_bytes):
        packet = self.root / "source.tar.gz"
        packet.write_bytes(gzip.compress(tar_bytes, mtime=0))
        self.args.source_packet, self.args.packet_sha256 = packet, CHECK.digest(packet)
        self.args.commit = self.git("rev-parse", "HEAD").decode().strip()
        self.args.tree = self.git("rev-parse", "HEAD^{tree}").decode().strip()
        entries = [f"tests/{project}/{project}.csproj" for project in (CORE, APP)]
        self.write_json(self.run / "machine.json", {"Sha256": self.args.packet_sha256, "Filter": FILTER,
                                                    "Projects": entries, "Env": "FILECAT_CAB_FDI=1"})
        invocations = [f"test {project}: {FILTER}\n" for project in (CORE, APP)]
        (self.run / "tests.txt").write_text("".join(invocations), encoding="utf-8")
        for project in (CORE, APP):
            assembly = self.assembly(self.run / "src", project)
            assembly.parent.mkdir(parents=True, exist_ok=True)
            assembly.write_bytes(self.assembly(self.checkout, project).read_bytes())

    def test_receipt_bytes_are_reproducible_and_allowlist_only(self):
        out = self.root / "receipt.json"
        command = [sys.executable, str(SCRIPT), "--run", str(self.run), "--checkout", str(self.checkout),
                   "--inventory", str(self.inventory), "--out", str(out), "--lane", QUALIFY, "--rid", self.args.rid]
        subprocess.run(command, check=True)
        first = out.read_bytes()
        subprocess.run(command, check=True)
        self.assertEqual(first, out.read_bytes())
        receipt = json.loads(first)
        self.assertEqual(set(receipt), {"schema", "lane", "rid", "testedCommit", "testedTree", "sourcePacketSha256", "inventorySha256", "suites"})
        self.assertIsNone(receipt["sourcePacketSha256"])
        self.assertEqual([suite["project"] for suite in receipt["suites"]], [APP, CORE])
        for suite in receipt["suites"]:
            self.assertEqual(set(suite), {"project", "selection", "assemblySha256", "trxSha256", "exitCode",
                                          "total", "passed", "skipped", "failed", "cases"})
            self.assertEqual(suite["assemblySha256"], CHECK.digest(self.assembly(self.checkout, suite["project"])))
            for case in suite["cases"]:
                self.assertEqual(set(case), {"caseId", "outcome"})
        self.assertNotIn(b"private", first)
        self.assertEqual({"CAB-ONE", "CAB-TWO"}, {case["caseId"] for case in receipt["suites"][1]["cases"]})

    def test_theory_substitutions_are_refused_at_unchanged_counts(self):
        base = self.core_rows[:]
        for replacement, third_outcome, detail in [
            (("b", "SameMethod", "private-display-1", "Passed"), "NotExecuted", "Duplicate result"),
            (("b", "SameMethod", "private-display-2", "NotExecuted"), "Passed", "did not pass"),
            (("b", "SameMethod", "private-display-3", "Passed"), "NotExecuted", "Missing result"),
            (("b", "SubstituteMethod", "private-display-2", "Passed"), "NotExecuted", "Missing result"),
        ]:
            with self.subTest(replacement=replacement):
                self.core_rows = [base[0], replacement, (*base[2][:-1], third_outcome)]
                self.save_run()
                with self.assertRaisesRegex(ValueError, detail):
                    CHECK.make_receipt(self.args)

    def test_unregistered_variant_beside_required_theory_rows_is_allowed(self):
        self.core_rows.append(("c", "SameMethod", "private-display-3", "Passed"))
        self.save_run()
        receipt = CHECK.make_receipt(self.args)
        self.assertEqual({"CAB-ONE", "CAB-TWO"},
                         {case["caseId"] for case in receipt["suites"][1]["cases"]})

    def test_member_data_variants_share_a_definition_but_not_a_result(self):
        self.core_rows[1] = ("a", "SameMethod", "private-display-2", "Passed")
        self.save_run()
        receipt = CHECK.make_receipt(self.args)
        self.assertEqual({"CAB-ONE", "CAB-TWO"},
                         {case["caseId"] for case in receipt["suites"][1]["cases"]})
        self.core_rows[1] = ("a", "SameMethod", "private-display-1", "Passed")
        self.save_run()
        with self.assertRaisesRegex(ValueError, "Duplicate TRX result"):
            CHECK.make_receipt(self.args)

    def test_skip_outside_qualification_does_not_satisfy_qualification(self):
        self.core_rows[1] = (*self.core_rows[1][:-1], "NotExecuted")
        self.args.lane = "ordinary-ci"
        self.env.clear()
        self.save_run()
        result = CHECK.make_receipt(self.args)
        self.assertIn({"caseId": "CAB-TWO", "outcome": "NotExecuted"}, result["suites"][1]["cases"])
        self.args.lane = QUALIFY
        with self.assertRaisesRegex(ValueError, "prerequisite|did not pass"):
            CHECK.make_receipt(self.args)

    def test_missing_trx_definition_is_refused(self):
        self.save_run(omit_definition="b")
        with self.assertRaisesRegex(ValueError, "no matching test definition"):
            CHECK.make_receipt(self.args)

    def test_missing_trx_shard_is_refused(self):
        (self.run / "results" / f"{CORE}.trx").unlink()
        with self.assertRaisesRegex(ValueError, "missing TRX"):
            CHECK.make_receipt(self.args)

    def test_failed_runner_exit_is_refused(self):
        self.save_run(core_exit=1)
        with self.assertRaisesRegex(ValueError, "exited unsuccessfully"):
            CHECK.make_receipt(self.args)

    def test_focused_run_cannot_supply_a_full_gate(self):
        self.args.lane = "G-READ"
        with self.assertRaisesRegex(ValueError, "Wrong or missing test shard"):
            CHECK.make_receipt(self.args)

    def test_sealed_run_requires_the_accepted_packet_and_tree(self):
        original = self.git("archive", "--format=tar", "HEAD")
        self.sealed(original)
        self.assertEqual(self.args.packet_sha256, CHECK.make_receipt(self.args)["sourcePacketSha256"])
        self.args.packet_sha256 = "0" * 64
        with self.assertRaisesRegex(ValueError, "Wrong source packet digest"):
            CHECK.make_receipt(self.args)
        self.sealed(original)
        self.args.tree = "0" * 40
        with self.assertRaisesRegex(ValueError, "Wrong tested tree"):
            CHECK.make_receipt(self.args)

        changed = io.BytesIO(original)
        with tarfile.open(fileobj=changed, mode="a") as archive:
            extra = tarfile.TarInfo("extra.txt")
            extra.size = 4
            archive.addfile(extra, io.BytesIO(b"test"))
        self.sealed(changed.getvalue())
        with self.assertRaisesRegex(ValueError, "differs from the tested Git tree"):
            CHECK.make_receipt(self.args)

    def test_complementary_filters_are_case_insensitive(self):
        selected = CHECK.select("(FullyQualifiedName~SevenZip|FullyQualifiedName~Rar|FullyQualifiedName~Cab)")
        rest = CHECK.select("FullyQualifiedName!~SevenZip&FullyQualifiedName!~Rar&FullyQualifiedName!~Cab")
        for name in ("Tests.CAB.Open", "Tests.Read.rar", "Tests.sevenzip.Move", "Tests.Archive.Plain"):
            self.assertNotEqual(selected(name), rest(name))
        self.assertTrue(selected("Tests.CAB.Open"))
