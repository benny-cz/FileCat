"""Which refs start a pipeline, read from the generated .gitlab-ci.yml.

python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py"
"""
import json
import os
import re
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
GITLAB_CI = os.path.join(HERE, "..", "..", "..", ".gitlab-ci.yml")
RUNNERS = "linux-x64,linux-arm64,windows-x64,windows-arm64,macos-arm64"
TERM = re.compile(r'\$(\w+) (=~ /((?:\\.|[^/\\])*)/|(==|!=) "([^"]*)")')


def matches(rule, variables):
    """A GitLab rule of the forms generate.py writes: =~ and == terms joined by && and ||, with parentheses."""
    def term(m):
        value = variables.get(m.group(1), "")
        if m.group(3) is not None:
            return str(re.search(m.group(3), value) is not None)
        return str((value == m.group(5)) == (m.group(4) == "=="))
    expression = TERM.sub(term, rule).replace("&&", " and ").replace("||", " or ")
    if re.sub(r"True|False|and|or|[() ]", "", expression):
        raise ValueError(f"The test does not know this rule: {rule}")
    return eval(expression)  # only True, False, and, or and parentheses are left


def jobs(**variables):
    """The jobs a pipeline with these variables gets."""
    started, job = [], None
    with open(GITLAB_CI, encoding="utf-8") as text:
        for line in text:
            if m := re.match(r'^("[^"]+"):$', line):
                job = json.loads(m.group(1))
            elif job and (m := re.match(r"^    - if: (\".*\")$", line)):
                if matches(json.loads(m.group(1)), {"FILECAT_GITLAB_RUNNERS": RUNNERS, "FILECAT_WORKFLOW": "ci", **variables}):
                    started.append(job)
    return started


class Triggers(unittest.TestCase):
    def test_a_candidate_or_preview_tag_starts_the_pipeline(self):
        for tag in ("v1.3.0-rc.1", "v1.3.0-preview.2", "v2.0.0-rc.10"):
            started = jobs(CI_PIPELINE_SOURCE="push", CI_COMMIT_TAG=tag)
            self.assertIn("ci:producer-policy", started, tag)
            self.assertIn("ci:windows", started, tag)

    def test_a_stable_tag_starts_none(self):
        # GitLab makes no pipeline when no job is left for it. It made one that failed when v1.2.0 was tagged.
        for tag in ("v1.2.0", "v1.3.0", "v10.0.0"):
            self.assertEqual(jobs(CI_PIPELINE_SOURCE="push", CI_COMMIT_TAG=tag), [], tag)

    def test_main_merge_requests_and_manual_runs_still_start_it(self):
        for variables in ({"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_BRANCH": "main"}, {"CI_PIPELINE_SOURCE": "merge_request_event"},
                          {"CI_PIPELINE_SOURCE": "web", "CI_COMMIT_BRANCH": "next/work"},
                          # Started by hand on a stable tag, the policy job still refuses to build it.
                          {"CI_PIPELINE_SOURCE": "web", "CI_COMMIT_TAG": "v1.2.0"}):
            self.assertIn("ci:producer-policy", jobs(**variables), variables)
        self.assertEqual(jobs(CI_PIPELINE_SOURCE="push", CI_COMMIT_BRANCH="next/work"), [])


if __name__ == "__main__":
    unittest.main()
