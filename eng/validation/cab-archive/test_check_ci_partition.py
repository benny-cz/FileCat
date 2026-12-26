#!/usr/bin/env python3
"""The CI pin catches a lost method and a lost theory row at fixed TRX totals."""

import importlib.util
from pathlib import Path
import tempfile
import unittest
from xml.etree import ElementTree as ET


HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("cab_ci_partition", HERE / "check-ci-partition.py")
assert spec and spec.loader
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)

NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
ET.register_namespace("", NS)


def document(path, *, changed_method=False, changed_variant=False):
    root = ET.Element(f"{{{NS}}}TestRun")
    definitions = ET.SubElement(root, f"{{{NS}}}TestDefinitions")
    results = ET.SubElement(root, f"{{{NS}}}Results")
    for index in range(100):
        test_id = str(index)
        case = index == 0
        method = "Other" if case and changed_method else "Required" if case else "Filler"
        display = ("FileCat.Core.Tests.CabCiFixture.Required(variant: 2)" if changed_variant else
                   "FileCat.Core.Tests.CabCiFixture.Required(variant: 1)") if case else \
                  f"FileCat.Core.Tests.CabCiFixture.Filler(index: {index})"
        definition = ET.SubElement(definitions, f"{{{NS}}}UnitTest", id=test_id,
                                   storage="FileCat.Core.Tests.dll")
        ET.SubElement(definition, f"{{{NS}}}TestMethod", className="FileCat.Core.Tests.CabCiFixture", name=method)
        ET.SubElement(results, f"{{{NS}}}UnitTestResult", testId=test_id, testName=display, outcome="Passed")
    summary = ET.SubElement(root, f"{{{NS}}}ResultSummary")
    ET.SubElement(summary, f"{{{NS}}}Counters", total="100", passed="100", failed="0")
    ET.ElementTree(root).write(path, encoding="utf-8", xml_declaration=True)


class CiPartitionTests(unittest.TestCase):
    def test_missing_method_and_theory_variant_fail_at_unchanged_population(self):
        inventory = {"schema": "filecat-cab-test-cases/1", "cases": [{
            "id": "CAB-CI-PIN", "project": "FileCat.Core.Tests", "class": "FileCat.Core.Tests.CabCiFixture",
            "method": "Required", "displayName": "FileCat.Core.Tests.CabCiFixture.Required(variant: 1)",
            "rids": ["osx-arm64"], "kind": "ordinary"}]}
        with tempfile.TemporaryDirectory() as directory:
            trx = Path(directory) / "archive.trx"
            document(trx)
            self.assertEqual(100, module.check(inventory, trx, "archive")["tests"])
            document(trx, changed_method=True)
            with self.assertRaises(ValueError):
                module.check(inventory, trx, "archive")
            document(trx, changed_variant=True)
            with self.assertRaises(ValueError):
                module.check(inventory, trx, "archive")


if __name__ == "__main__":
    unittest.main()
