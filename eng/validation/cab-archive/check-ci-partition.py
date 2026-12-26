#!/usr/bin/env python3
"""Require the exact CAB case inventory in one macOS Core CI partition."""

import argparse
import importlib.util
import json
from pathlib import Path


HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("cab_test_receipts", HERE / "check-test-run.py")
assert spec and spec.loader
receipts = importlib.util.module_from_spec(spec)
spec.loader.exec_module(receipts)

FILTERS = {
    "ordinary": "FullyQualifiedName!~SevenZip&FullyQualifiedName!~Rar&FullyQualifiedName!~ArchivePassword&FullyQualifiedName!~Cab",
    "archive": "FullyQualifiedName~SevenZip|FullyQualifiedName~Rar|FullyQualifiedName~ArchivePassword|FullyQualifiedName~Cab",
}
FLOORS = {"ordinary": 1000, "archive": 100}


def check(inventory, trx, partition):
    if inventory["schema"] != "filecat-cab-test-cases/1":
        raise ValueError("Wrong CAB case inventory schema.")
    selected = receipts.select(FILTERS[partition])
    other = receipts.select(FILTERS["archive" if partition == "ordinary" else "ordinary"])
    cases = [case for case in inventory["cases"] if case["project"] == "FileCat.Core.Tests"]
    for case in cases:
        name = case["class"] + "." + case["method"]
        if selected(name) == other(name):
            raise ValueError("The macOS Core filters do not partition " + name)
    results, counts = receipts.read_results(trx, "FileCat.Core.Tests", selected)
    if counts["total"] < FLOORS[partition]:
        raise ValueError(f"The macOS {partition} Core population is below its floor.")
    matched = receipts.case_results(cases, results, selected, "CI-macos", "osx-arm64", {})
    expected = {case["id"] for case in cases if "osx-arm64" in case["rids"] and
                case["kind"] != "optional" and selected(case["class"] + "." + case["method"])}
    if not expected.issubset({case["caseId"] for case in matched}):
        raise ValueError("A required CAB case is absent from its macOS partition.")
    return {"partition": partition, "tests": counts["total"], "passed": counts["passed"],
            "cases": len(matched), "requiredCases": len(expected)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inventory", required=True, type=Path)
    parser.add_argument("--trx", required=True, type=Path)
    parser.add_argument("--partition", required=True, choices=sorted(FILTERS))
    args = parser.parse_args()
    try:
        print(json.dumps(check(json.loads(args.inventory.read_text(encoding="utf-8-sig")), args.trx,
                               args.partition)))
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(1, f"macOS Core partition refused: {error}\n")


if __name__ == "__main__":
    main()
