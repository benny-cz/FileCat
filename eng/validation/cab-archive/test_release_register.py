#!/usr/bin/env python3
"""Mutation checks for the version-selected CAB release register."""

from pathlib import Path
import importlib.util
import json
import re
import shutil
import tempfile
import unittest


REPOSITORY = Path(__file__).resolve().parents[3]
MODULE_PATH = REPOSITORY / "eng/validation/validate_cab_release_register.py"
SPEC = importlib.util.spec_from_file_location("cab_release_register", MODULE_PATH)
assert SPEC is not None and SPEC.loader is not None
validator = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(validator)


class VersionedReleaseRegisterTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        source = REPOSITORY / "docs/release/1.1.0"
        self.release = root / "docs/release/1.1.0"
        self.release.mkdir(parents=True)
        for name in ("ISSUES", "EVIDENCE_INDEX", "EXECUTION_REPORT", "BLOCKERS"):
            filename = f"FILECAT_1_1_RELEASE_{name}.md"
            shutil.copy2(source / filename, self.release / filename)
        # 1.1.0 ships CAB reading and writing: its inventory pins both gate sets.
        shutil.copy2(source / "RELEASE_GATES.json", self.release / "RELEASE_GATES.json")
        ledger = root / "docs/validation/cab-archive/IMPLEMENTATION_STATUS.md"
        ledger.parent.mkdir(parents=True)
        shutil.copy2(REPOSITORY / "docs/validation/cab-archive/IMPLEMENTATION_STATUS.md", ledger)
        # A writing candidate also needs the owner's per-route decision.
        shutil.copy2(REPOSITORY / "docs/validation/cab-archive/ROUTE_DECISION.md", ledger.parent / "ROUTE_DECISION.md")
        index = source / "FILECAT_1_1_RELEASE_EVIDENCE_INDEX.md"
        for link in re.findall(r"\]\(([^)]+)\)", index.read_text(encoding="utf-8")):
            if not link.startswith("../../validation/cab-archive/"):
                continue
            source_artifact = (source / link).resolve()
            target_artifact = (self.release / link).resolve()
            target_artifact.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source_artifact, target_artifact)
        self.original_root = validator.ROOT
        validator.ROOT = root
        self.addCleanup(lambda: setattr(validator, "ROOT", self.original_root))

    def file(self, suffix: str) -> Path:
        return self.release / f"FILECAT_1_1_RELEASE_{suffix}.md"

    def change(self, suffix: str, old: str, new: str) -> None:
        path = self.file(suffix)
        source = path.read_text(encoding="utf-8")
        self.assertIn(old, source)
        path.write_text(source.replace(old, new), encoding="utf-8")

    def text(self, suffix: str) -> str:
        return self.file(suffix).read_text(encoding="utf-8")

    def issue_line(self, number: int) -> str:
        match = re.search(rf"^\| I{number} \|.*\n", self.text("ISSUES"), re.MULTILINE)
        self.assertIsNotNone(match)
        return match.group(0)

    def summary(self) -> tuple[int, ...]:
        match = re.search(r"(\d+) Accepted, (\d+) Failed, (\d+) Blocked, (\d+) Open; (\d+) total", self.text("ISSUES"))
        self.assertIsNotNone(match)
        return tuple(int(value) for value in match.groups())

    def test_draft_passes_but_candidate_is_refused(self) -> None:
        validator.validate_release("1.1.0")
        with self.assertRaisesRegex(ValueError, "unpassed assigned gates"):
            validator.validate_release("1.1.0", candidate=True)

    def test_missing_middle_issue_fails_with_unchanged_summary(self) -> None:
        self.change("ISSUES", self.issue_line(3), "")
        with self.assertRaisesRegex(ValueError, "contiguous"):
            validator.validate_release("1.1.0")

    def test_bad_totals_fail(self) -> None:
        _accepted, _failed, _blocked, open_count, total = self.summary()
        self.change("ISSUES", f"{open_count} Open; {total} total", f"{open_count + 1} Open; {total} total")
        with self.assertRaisesRegex(ValueError, "summary"):
            validator.validate_release("1.1.0")

    def test_missing_register_fails(self) -> None:
        self.file("BLOCKERS").unlink()
        with self.assertRaisesRegex(ValueError, "blockers register is missing"):
            validator.validate_release("1.1.0")

    def test_mismatched_evidence_count_fails(self) -> None:
        count = int(re.search(r"\*\*(\d+) evidence entries", self.text("EVIDENCE_INDEX")).group(1))
        self.change("EVIDENCE_INDEX", f"**{count} evidence entries", f"**{count + 1} evidence entries")
        with self.assertRaisesRegex(ValueError, "Evidence header"):
            validator.validate_release("1.1.0")

    def test_duplicate_gate_fails(self) -> None:
        self.change("ISSUES", "| I5 | G-READ (e) |", "| I5 | G-READ (d) |")
        with self.assertRaisesRegex(ValueError, "more than one numeric issue"):
            validator.validate_release("1.1.0")

    def test_missing_ledger_gate_fails(self) -> None:
        path = self.file("EXECUTION_REPORT")
        lines = path.read_text(encoding="utf-8").splitlines(keepends=True)
        path.write_text("".join(line for line in lines if not line.startswith("| G-READ (c) |")), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Release ledger is missing"):
            validator.validate_release("1.1.0")

    def test_release_cannot_claim_accepted_while_source_is_planned(self) -> None:
        self.change("ISSUES", "| I1 | G-READ (a) | P0 | Complete the read fuzz floor and reach checks. | Open |",
                    "| I1 | G-READ (a) | P0 | Complete the read fuzz floor and reach checks. | Accepted |")
        self.change("EXECUTION_REPORT", "| G-READ (a) | CAB reading | Read fuzz floor and reach | P0 | Open |",
                    "| G-READ (a) | CAB reading | Read fuzz floor and reach | P0 | Accepted |")
        accepted, failed, blocked, open_count, _total = self.summary()
        old = f"{accepted} Accepted, {failed} Failed, {blocked} Blocked, {open_count} Open"
        new = f"{accepted + 1} Accepted, {failed} Failed, {blocked} Blocked, {open_count - 1} Open"
        self.change("ISSUES", old, new)
        self.change("EXECUTION_REPORT", old, new)
        with self.assertRaisesRegex(ValueError, "implementation gate"):
            validator.validate_release("1.1.0")

    def test_invalid_versions_are_refused(self) -> None:
        for version in ("1.01.0", "v1.1.0", "1.1", "1.1.0-rc.1", "-1.1.0"):
            self.assertIsNone(validator.VERSION.fullmatch(version))

    def test_ci_selection_catches_a_removed_gate(self) -> None:
        validator.validate_release("1.1.0", selection="read,write")
        with self.assertRaisesRegex(ValueError, "gate inventory differs from CI selection"):
            validator.validate_release("1.1.0", selection="read")
        self.change("ISSUES", self.issue_line(5), "")
        with self.assertRaisesRegex(ValueError, "gate inventory differs from CI selection"):
            inventory = self.release / "RELEASE_GATES.json"
            gates = [*validator.READ_GATES[:4], *validator.WRITE_GATES]
            inventory.write_text(json.dumps({"schema": "filecat-cab-release-gates/1", "release": "1.1.0", "gates": gates}),
                                 encoding="utf-8")
            validator.validate_release("1.1.0", selection="read,write")

    def test_writing_candidate_needs_the_route_decision(self) -> None:
        path = self.file("BLOCKERS")
        lines = path.read_text(encoding="utf-8").splitlines(keepends=True)
        path.write_text("".join(line for line in lines if not line.startswith("| ROUTE-DECISION |")), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "per-route decision"):
            validator.validate_release("1.1.0", candidate=True)

    def test_unknown_and_duplicate_ci_selection_fail(self) -> None:
        for selection in ("read,read", "read,other", ""):
            with self.assertRaisesRegex(ValueError, "CI gate selection"):
                validator.validate_release("1.1.0", selection=selection)

    def test_accepted_evidence_hash_must_match_its_artifact(self) -> None:
        accepted_row = next(line for line in self.text("ISSUES").splitlines()
                            if re.match(r"^\| I\d+ \|", line) and "| Accepted |" in line)
        evidence_id = re.findall(r"\bE-[A-Za-z0-9-]+\b", accepted_row)[0]
        index_row = next(line for line in self.text("EVIDENCE_INDEX").splitlines()
                         if line.startswith(f"| {evidence_id} |"))
        link = re.search(r"\]\((\.\./\.\./validation/cab-archive/[^)]+)\)", index_row).group(1)
        artifact = (self.release / link).resolve()
        artifact.write_text(artifact.read_text(encoding="utf-8") + "\nchanged\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "no matching SHA-256"):
            validator.validate_release("1.1.0")


if __name__ == "__main__":
    unittest.main()
