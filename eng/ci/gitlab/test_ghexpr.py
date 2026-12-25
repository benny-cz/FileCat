"""Tests for ghexpr.py: python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py" """
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ghexpr as gx  # noqa: E402


def ctx(**over):
    c = {
        "github": {"event_name": "push", "ref": "refs/heads/main", "ref_name": "main", "run_id": "42", "workflow": "CI",
                   "base_ref": "", "head_ref": "",
                   "event": {"action": "", "label": {"name": ""},
                             "pull_request": {"number": 7, "labels": [{"name": "bug"}, {"name": "full-ci"}]}}},
        "needs": {"producer-policy": {"result": "success", "outputs": {"full": "true"}}},
        "steps": {"sign-payload": {"outcome": "success", "conclusion": "success", "outputs": {}},
                  "verify": {"outcome": "failure", "conclusion": "failure", "outputs": {}}},
        "runner": {"os": "Linux", "arch": "X64", "temp": "/tmp/rt"},
        "matrix": {"shard": 2, "os": "ubuntu-24.04"},
        "secrets": {}, "env": {}, "vars": {}, "inputs": {}, "job": {"status": "success"}, "strategy": {},
    }
    for k, v in over.items():
        c[k] = v
    return c


class Expressions(unittest.TestCase):
    def test_literals_and_coercion(self):
        c = ctx()
        self.assertTrue(gx.evaluate("'ABC' == 'abc'", c))
        self.assertTrue(gx.evaluate("null == 0", c))
        self.assertTrue(gx.evaluate("'1' == 1", c))
        self.assertFalse(gx.evaluate("'a' == 1", c))
        self.assertEqual(gx.evaluate("0x10", c), 16)
        self.assertEqual(gx.evaluate("'it''s'", c), "it's")
        self.assertFalse(gx.truthy(gx.evaluate("''", c)))

    def test_contexts(self):
        c = ctx()
        self.assertTrue(gx.evaluate("needs.producer-policy.outputs.full == 'true'", c))
        self.assertEqual(gx.evaluate("runner.OS", c), "Linux")
        self.assertEqual(gx.evaluate("github['ref_name']", c), "main")
        self.assertIsNone(gx.evaluate("needs.missing.outputs.x", c))
        self.assertEqual(gx.evaluate("join(github.event.pull_request.labels.*.name, ',')", c), "bug,full-ci")

    def test_functions(self):
        c = ctx()
        self.assertTrue(gx.evaluate("startsWith(github.ref, 'REFS/heads/')", c))
        self.assertFalse(gx.evaluate("!startsWith(github.ref, 'refs/heads/')", c))
        self.assertEqual(gx.evaluate("format('pr-{0}-{{x}}', github.event.pull_request.number)", c), "pr-7-{x}")
        self.assertTrue(gx.evaluate("contains('Hello', 'ELL')", c))
        self.assertTrue(gx.evaluate("contains(fromJSON('[\"a\",\"b\"]'), 'b')", c))

    def test_and_or_return_values(self):
        c = ctx()
        expr = ("github.event_name == 'push' && github.ref == 'refs/heads/main' && 'main' || github.event_name == "
                "'pull_request' && (github.event.action != 'labeled' || github.event.label.name == 'full-ci') && "
                "format('pr-{0}', github.event.pull_request.number) || github.run_id")
        self.assertEqual(gx.evaluate(expr, c), "main")
        c["github"]["event_name"] = "pull_request"
        c["github"]["ref"] = "refs/pull/7/merge"
        self.assertEqual(gx.evaluate(expr, c), "pr-7")
        c["github"]["event_name"] = "workflow_dispatch"
        self.assertEqual(gx.evaluate(expr, c), "42")

    def test_if_and_status(self):
        c = ctx()
        ok = {"success": True, "failure": False, "cancelled": False}
        bad = {"success": False, "failure": True, "cancelled": False}
        self.assertTrue(gx.evaluate_if("runner.os == 'Linux'", c, ok))
        self.assertFalse(gx.evaluate_if("runner.os == 'Linux'", c, bad))
        self.assertTrue(gx.evaluate_if("always() && steps.sign-payload.outcome == 'success'", c, bad))
        self.assertTrue(gx.evaluate_if("${{ always() && !startsWith(github.ref, 'refs/tags/v1.0.0-rc.') }}", c, bad))
        self.assertFalse(gx.evaluate_if("${{ !startsWith(github.ref, 'refs/heads/') }}", c, ok))
        self.assertTrue(gx.evaluate_if(None, c, ok))

    def test_interpolate(self):
        c = ctx()
        self.assertEqual(gx.interpolate("${{ runner.temp }}/x", c), "/tmp/rt/x")
        self.assertEqual(gx.interpolate("FileCat ${{ github.ref_name }} (signed)", c), "FileCat main (signed)")
        self.assertEqual(gx.interpolate("${{ matrix.shard }}", c), "2")
        self.assertEqual(gx.interpolate(False, c), "false")
        self.assertEqual(gx.interpolate({"a": ["${{ runner.arch }}"]}, c), {"a": ["X64"]})


class GitLabRules(unittest.TestCase):
    def test_translations(self):
        self.assertEqual(gx.gitlab_rule("startsWith(github.ref, 'refs/tags/v')"), "$CI_COMMIT_TAG =~ /^v/")
        self.assertEqual(gx.gitlab_rule("startsWith(github.ref, 'refs/tags/v1.0.0-rc.')"), "$CI_COMMIT_TAG =~ /^v1\\.0\\.0-rc\\./")
        self.assertEqual(gx.gitlab_rule("startsWith(github.ref, 'refs/tags/v') || github.event_name == 'workflow_dispatch'"),
                         "($CI_COMMIT_TAG =~ /^v/ || $CI_PIPELINE_SOURCE =~ /^(web|api|trigger)$/)")
        self.assertEqual(gx.gitlab_rule("github.ref == 'refs/heads/main'"), '$CI_COMMIT_BRANCH == "main"')
        self.assertEqual(gx.gitlab_rule("!(github.ref == 'refs/heads/main' && github.event_name == 'push')"),
                         '($CI_COMMIT_BRANCH != "main" || $CI_PIPELINE_SOURCE != "push")')
        self.assertIsNone(gx.gitlab_rule("needs.producer-policy.outputs.full == 'true'"))
        self.assertIsNone(gx.gitlab_rule("startsWith(github.ref, 'refs/tags/v') && needs.x.outputs.y == 'z'"))


if __name__ == "__main__":
    unittest.main()
