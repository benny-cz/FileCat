"""Dry-run every job of the real GitHub workflows (workflows.json) under GitLab pipeline situations.

Fails when a job's condition, a step's condition, an `${{ }}` expression or an action cannot be handled by
run_github_job.py, so a change to a GitHub workflow that the GitLab side cannot run shows up before any runner does.
python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py"
"""
import json
import os
import subprocess
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
RUNNER = os.path.join(HERE, "run_github_job.py")
WORKFLOWS = json.load(open(os.path.join(HERE, "workflows.json"), encoding="utf-8"))

SCENARIOS = {
    "push-main": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_BRANCH": "main", "CI_COMMIT_REF_NAME": "main"},
    "rc-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.1.0-rc.1", "CI_COMMIT_REF_NAME": "v1.1.0-rc.1",
               "CI_COMMIT_REF_PROTECTED": "true"},
    "selected-rc-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.2.0-rc.1", "CI_COMMIT_REF_NAME": "v1.2.0-rc.1",
                        "CI_COMMIT_REF_PROTECTED": "true"},
    "selected-branch": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_BRANCH": "release/1.2.0", "CI_COMMIT_REF_NAME": "release/1.2.0"},
    "selected-stable-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.2.0", "CI_COMMIT_REF_NAME": "v1.2.0",
                            "CI_COMMIT_REF_PROTECTED": "true"},
    "feature-rc-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.3.0-rc.1", "CI_COMMIT_REF_NAME": "v1.3.0-rc.1",
                       "CI_COMMIT_REF_PROTECTED": "true"},
    "feature-work-branch": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_BRANCH": "codex/post-1-1-implementation",
                            "CI_COMMIT_REF_NAME": "codex/post-1-1-implementation"},
    "feature-stable-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.3.0", "CI_COMMIT_REF_NAME": "v1.3.0",
                           "CI_COMMIT_REF_PROTECTED": "true"},
    "preview-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.1.0-preview.1", "CI_COMMIT_REF_NAME": "v1.1.0-preview.1"},
    "stable-tag": {"CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": "v1.1.0", "CI_COMMIT_REF_NAME": "v1.1.0",
                   "CI_COMMIT_REF_PROTECTED": "true"},
    "merge-request": {"CI_PIPELINE_SOURCE": "merge_request_event", "CI_MERGE_REQUEST_IID": "3",
                      "CI_MERGE_REQUEST_SOURCE_BRANCH_NAME": "fix/x", "CI_MERGE_REQUEST_TARGET_BRANCH_NAME": "main",
                      "CI_MERGE_REQUEST_LABELS": "full-ci", "CI_COMMIT_REF_NAME": "fix/x"},
    "manual-main": {"CI_PIPELINE_SOURCE": "web", "CI_COMMIT_BRANCH": "main", "CI_COMMIT_REF_NAME": "main"},
}


def upstream_vars(wid):
    """Successful results and plausible outputs for every job, as the dotenv reports would give them."""
    out = {}
    for jid, insts in WORKFLOWS[wid]["expansions"].items():
        for inst in insts:
            key = "".join(c if c.isalnum() or c == "_" else "_" for c in inst["slug"])
            out[f"FCGH_RESULT__{key}"] = "success"
            for name in (WORKFLOWS[wid]["jobs"][jid].get("outputs") or {}):
                val = "true" if name == "full" else "0" * 64
                out[f"FCGH_OUT__{key}__{name}"] = val
    return out


class DryRun(unittest.TestCase):
    def test_every_job(self):
        failures = []
        for scenario, gitlab in SCENARIOS.items():
            for wid, wf in WORKFLOWS.items():
                up = upstream_vars(wid)
                for jid, insts in wf["expansions"].items():
                    for inst in insts:
                        env = {k: v for k, v in os.environ.items() if not k.startswith(("CI_", "FCGH_", "GITHUB_"))}
                        env.update(up)
                        env.update({"CI_PROJECT_DIR": os.path.normpath(os.path.join(HERE, "..", "..", "..")),
                                    "CI_COMMIT_SHA": "0" * 40, "CI_PROJECT_PATH": "o/p", "CI_PIPELINE_ID": "1",
                                    "FCGH_WORKFLOW": wid, "FCGH_JOB": jid, "FCGH_MATRIX": json.dumps(inst["matrix"]),
                                    "FCGH_SLUG": inst["slug"], "FCGH_RUNS_ON": "", "FILECAT_GITLAB_RUNNERS":
                                    "linux-x64,linux-arm64,windows-x64,windows-arm64,macos-arm64"})
                        env.update(gitlab)
                        p = subprocess.run([sys.executable, RUNNER, "--dry-run"], env=env, capture_output=True, text=True)
                        text = p.stdout + p.stderr
                        if p.returncode != 0 or "ERROR" in text or "Traceback" in text:
                            failures.append(f"{scenario} {wid}:{jid} {inst['matrix']}: rc={p.returncode}\n{text[-1500:]}")
                        if jid == "sign-candidate" and (scenario.startswith("feature-") or scenario in ("selected-branch", "selected-stable-tag")):
                            # The next feature candidate version/ref has not been selected by the owner; a branch or a
                            # stable tag of the selected line is no candidate either.
                            if "Job result: skipped" not in text:
                                failures.append(f"{scenario} {wid}:{jid}: only a selected RC tag reaches signing\n{text[-1500:]}")
                        if jid == "sign-candidate" and scenario == "selected-rc-tag":
                            # Reached (GitLab keeps it manual in the protected signing environment: the owner starts it).
                            if ("Job result: success" not in text or
                                    "-- success (0s): Sign the win-x64 and win-arm64 payloads" not in text):
                                failures.append(f"{scenario} {wid}:{jid}: the selected 1.2.0 candidate must reach signing\n{text[-1500:]}")
                        if jid == "package" and scenario == "selected-rc-tag":
                            # 1.2.0 is the owner-selected feature line: its RC tags take the candidate payload path.
                            if ("-- success (0s): Publish the unsigned candidate payload" not in text or
                                    "-- success (0s): Select exact Windows release assets" in text):
                                failures.append(f"{scenario} {wid}:{jid}: the selected 1.2.0 candidate must publish its payload\n{text[-1500:]}")
                        if jid == "package" and scenario == "selected-stable-tag":
                            if ("-- success (0s): Publish the unsigned candidate payload" in text or
                                    "-- success (0s): Select exact Windows release assets" not in text):
                                failures.append(f"{scenario} {wid}:{jid}: a stable tag must use the ordinary package path\n{text[-1500:]}")
                        if jid == "package" and scenario == "feature-rc-tag":
                            if ("-- skipped: Publish the unsigned candidate payload" not in text or
                                    "-- success (0s): Select exact Windows release assets" not in text):
                                failures.append(f"{scenario} {wid}:{jid}: unselected feature version must use the ordinary package path\n{text[-1500:]}")
        self.assertEqual(failures, [], "\n\n".join(failures))


if __name__ == "__main__":
    unittest.main()
