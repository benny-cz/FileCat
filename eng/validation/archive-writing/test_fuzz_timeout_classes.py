"""Pin the CAB per-input deadlines from docs/design/cab/TESTS.md §6.3."""

import importlib.util
from pathlib import Path
import unittest


SPEC = importlib.util.spec_from_file_location("run_fuzz_guest", Path(__file__).with_name("run_fuzz_guest.py"))
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class FuzzTimeoutClassesTests(unittest.TestCase):
    def test_cab_targets_have_the_planned_deadlines(self):
        expected = {
            "cab-header": 2, "cab-mszip-decoder": 2, "cab-lzx-decoder": 2,
            "cab-quantum-decoder": 2, "cab-inspector": 2, "authenticode-signature": 2,
            "cab-trust-answer": 2, "pe-cabinet-locator": 2, "cfb-msi": 2,
            "cab-strict-catalog": 2, "cab-plan-assessment": 2,
            "cab-reader": 10, "cab-set": 10, "cab-test": 10,
            "cab-lzx-tokens": 10, "cab-quantum-tokens": 10,
            "cab-host-reader": 10, "cab-mszip-roundtrip": 10,
            "cab-lzx-roundtrip": 60, "cab-writer": 60,
        }
        self.assertEqual(expected, runner.CAB_TIMEOUT_SECONDS)
        for target, seconds in expected.items():
            with self.subTest(target=target):
                self.assertEqual(seconds, runner.timeout_seconds(target))

    def test_existing_non_cab_deadlines_are_preserved(self):
        for target, seconds in {
            "digest": 2, "sevenzip-password": 10, "worker-frames": 10,
            "repeated-cancel": 60, "publication-races": 60,
        }.items():
            with self.subTest(target=target):
                self.assertEqual(seconds, runner.timeout_seconds(target))


if __name__ == "__main__":
    unittest.main()
