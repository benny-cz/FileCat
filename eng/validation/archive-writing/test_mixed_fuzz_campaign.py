#!/usr/bin/env python3
"""Regression checks for exact per-target source-equivalence attestations."""

import subprocess
import tempfile
import unittest
from pathlib import Path

import verify_fuzz_candidate_transport as verifier


class MixedCampaignEquivalenceTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.repo = Path(self.folder.name)
        self.original_root = verifier.ROOT
        verifier.ROOT = self.repo
        self.addCleanup(setattr, verifier, "ROOT", self.original_root)
        self.git("init", "-q")
        self.git("config", "user.name", "Fuzz audit test")
        self.git("config", "user.email", "fuzz-audit@example.invalid")
        source = self.repo / "src/FileCat.Core/Archives/Cab/CabRules.cs"
        source.parent.mkdir(parents=True)
        source.write_text("first\n")
        doc = self.repo / "docs/validation/cab-archive/status.md"
        doc.parent.mkdir(parents=True)
        doc.write_text("first\n")
        self.git("add", ".")
        self.git("commit", "-qm", "First")
        self.first = self.git("rev-parse", "HEAD")
        source.write_text("second\n")
        doc.write_text("second\n")
        unrelated = self.repo / "tests/FileCat.Core.Tests/UnlinkedTest.cs"
        unrelated.parent.mkdir(parents=True)
        unrelated.write_text("unlinked\n")
        self.git("add", ".")
        self.git("commit", "-qm", "Second")
        self.second = self.git("rev-parse", "HEAD")
        self.path = "src/FileCat.Core/Archives/Cab/CabRules.cs"

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.repo), *args], text=True).strip()

    def declaration(self):
        return [{"path": self.path, "testedBlob": self.git("rev-parse", self.first + ":" + self.path),
                 "candidateBlob": self.git("rev-parse", self.second + ":" + self.path),
                 "reason": "This fixture target does not call CabRules."}]

    def test_exact_build_input_and_blobs_are_required(self):
        with self.assertRaises(AssertionError):
            verifier.input_equivalence(self.first, self.second, [])
        record = verifier.input_equivalence(self.first, self.second, self.declaration())
        self.assertEqual(record["changedBuildInputs"], [self.path])
        self.assertTrue(record["independentReviewRequired"])
        self.assertIn("docs/validation/cab-archive/status.md", record["changedPaths"])
        altered = self.declaration()
        altered[0]["candidateBlob"] = "0" * 40
        with self.assertRaises(AssertionError):
            verifier.input_equivalence(self.first, self.second, altered)

    def test_message_catalogs_and_their_compiler_are_build_inputs(self):
        for path in ("lang/languages.json", "lang/cs/FileCat.Archives/Cab.po", "eng/localization/tool/CatalogWriter.cs",
                     "eng/localization/FileCat.Localization.targets", "src/FileCat.Terminal/CellWidth.cs"):
            self.assertTrue(verifier.fuzz_build_input(path), path)
        self.assertFalse(verifier.fuzz_build_input("eng/linux/README.md"))
        self.assertFalse(verifier.fuzz_build_input("src/FileCat.Terminal/TerminalText.cs"))

    def test_duplicate_and_unrelated_declarations_fail(self):
        with self.assertRaises(AssertionError):
            verifier.input_equivalence(self.first, self.second, self.declaration() * 2)
        unrelated = self.declaration()
        unrelated[0]["path"] = "tests/FileCat.Core.Tests/UnlinkedTest.cs"
        with self.assertRaises(AssertionError):
            verifier.input_equivalence(self.first, self.second, unrelated)


if __name__ == "__main__":
    unittest.main()
