"""Generate .gitlab-ci.yml and eng/ci/gitlab/workflows.json from FileCat's GitHub workflows.

The GitHub workflows stay the single source of the CI: this script never changes them. Each GitHub job becomes a
GitLab job (one per matrix combination) that runs the job's own steps through eng/ci/gitlab/run_github_job.py.

Usage:
  python3 eng/ci/gitlab/generate.py          write the generated files
  python3 eng/ci/gitlab/generate.py --check  exit 1 if they are not up to date (needs PyYAML)
"""
import hashlib
import itertools
import json
import os
import re
import sys

import yaml

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
sys.path.insert(0, HERE)
import ghexpr  # noqa: E402

GITLAB_CI = os.path.join(ROOT, ".gitlab-ci.yml")
WORKFLOWS_JSON = os.path.join(HERE, "workflows.json")
MANUAL_SOURCES = "/^(web|api|trigger)$/"


def q(s):
    """A YAML double-quoted scalar (JSON string syntax is valid YAML)."""
    return json.dumps(str(s), ensure_ascii=False)


def load_workflow(path):
    with open(path, "rb") as f:
        raw = f.read()
    wf = yaml.safe_load(raw.decode("utf-8"))
    if True in wf:  # PyYAML reads the key `on` as the boolean true
        wf["on"] = wf.pop(True)
    # Hash Git's normalized text (LF), so checkouts with either line ending agree.
    return wf, hashlib.sha256(raw.replace(b"\r\n", b"\n")).hexdigest()


def matrix_combos(job):
    m = (job.get("strategy") or {}).get("matrix")
    if not m:
        return [{}]
    if isinstance(m, str):
        raise SystemExit("dynamic matrices are not supported")
    keys = [k for k in m if k not in ("include", "exclude")]
    combos = [dict(zip(keys, vals)) for vals in itertools.product(*[m[k] for k in keys])] if keys else [{}]
    for ex in m.get("exclude") or []:
        combos = [c for c in combos if not all(c.get(k) == v for k, v in ex.items())]
    for inc in m.get("include") or []:
        matched = False
        for c in combos:
            if all(c.get(k) == v for k, v in inc.items() if k in keys):
                c.update(inc)
                matched = True
        if not matched:
            combos.append(dict(inc))
    return combos


def slug(wid, jid, combo):
    s = f"{wid}_{jid}" + "".join(f"_{k}-{v}" for k, v in combo.items())
    return re.sub(r"[^A-Za-z0-9_.-]", "-", s)


def gl_name(wid, jid, combo):
    return f"{wid}:{jid}" + (" [" + ", ".join(f"{k}={v}" for k, v in combo.items()) + "]" if combo else "")


def runs_on_label(job, combo):
    r = job.get("runs-on")
    if isinstance(r, list):
        r = r[0]
    return ghexpr.interpolate(str(r), {"matrix": combo})


def glob_rx(pattern):
    out = ""
    i = 0
    while i < len(pattern):
        if pattern.startswith("**", i):
            out += ".*"
            i += 2
        elif pattern[i] == "*":
            out += "[^\\/]*"  # '/' must stay escaped inside GitLab's /regex/ literal
            i += 1
        else:
            out += re.sub(r"([.^$+?()\[\]{}|\\/])", r"\\\1", pattern[i])
            i += 1
    return "/^" + out + "$/"


def trigger_condition(wid, on):
    if isinstance(on, str):
        on = {on: None}
    elif isinstance(on, list):
        on = {k: None for k in on}
    parts = []
    for ev, spec in on.items():
        spec = spec or {}
        if ev == "push":
            refs = [f"$CI_COMMIT_BRANCH =~ {glob_rx(b)}" for b in spec.get("branches") or []]
            refs += [f"$CI_COMMIT_TAG =~ {glob_rx(t)}" for t in spec.get("tags") or []]
            cond = '$CI_PIPELINE_SOURCE == "push"'
            if refs:
                cond += " && (" + " || ".join(refs) + ")"
            parts.append(f"({cond})")
        elif ev == "pull_request":
            parts.append('$CI_PIPELINE_SOURCE == "merge_request_event"')
        elif ev == "workflow_dispatch":
            parts.append(f'($CI_PIPELINE_SOURCE =~ {MANUAL_SOURCES} && $FILECAT_WORKFLOW == "{wid}")')
        elif ev == "schedule":
            parts.append(f'($CI_PIPELINE_SOURCE == "schedule" && $FILECAT_WORKFLOW == "{wid}")')
    return "(" + " || ".join(parts) + ")" if parts else None


def artifact_names(job, which):
    """Static artifact names uploaded (which='upload') or downloaded (which='download') by a job."""
    names = []
    for s in job.get("steps") or []:
        uses = str(s.get("uses", "")).split("@")[0]
        if uses == f"actions/{which}-artifact":
            n = (s.get("with") or {}).get("name")
            names.append(str(n) if n is not None else None)
    return names


def build(config):
    workflows, out_wf = [], {}
    for w in config["workflows"]:
        wf, sha = load_workflow(os.path.join(ROOT, w["file"]))
        workflows.append((w["id"], w["file"], wf))
        out_wf[w["id"]] = {"file": w["file"], "sha256": sha, "name": wf.get("name"), "on": wf.get("on"),
                           "env": wf.get("env") or {}, "jobs": wf["jobs"]}
    runs_on, kinds = config["runs_on"], config["runner_kinds"]
    approval = set(config.get("approval_environments") or [])
    lines = [
        "# GENERATED by eng/ci/gitlab/generate.py from the GitHub workflows in .github/workflows. Do not edit this file:",
        "# change the GitHub workflow, then run `python3 eng/ci/gitlab/generate.py`. Each job below runs the GitHub job's",
        "# own steps through eng/ci/gitlab/run_github_job.py. Set FILECAT_GITLAB_RUNNERS (Settings > CI/CD > Variables) to",
        "# the runner kinds that exist, e.g. linux-x64,windows-x64,macos-arm64; jobs for other kinds are left out.",
        "# See eng/ci/gitlab/README.md.",
        "",
        "workflow:",
        "  rules:",
        "    - if: '$CI_PIPELINE_SOURCE == \"merge_request_event\"'",
        "    - if: '$CI_COMMIT_TAG'",
        "    - if: '$CI_PIPELINE_SOURCE == \"push\" && $CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH'",
        "    - if: '$CI_PIPELINE_SOURCE =~ /^(web|api|trigger|schedule)$/'",
        "",
        "variables:",
        "  FILECAT_WORKFLOW:",
        "    value: \"ci\"",
        "    description: \"The GitHub workflow a manual pipeline runs.\"",
        "    options: [" + ", ".join(q(w[0]) for w in workflows) + "]",
        "  FILECAT_GITLAB_RUNNERS:",
        "    value: \"\"",
        "    description: \"Comma-separated runner kinds that have registered runners: " + ", ".join(kinds) + ".\"",
        "",
        "default:",
        "  interruptible: true",
        "",
        "stages: [github]",
    ]

    def platform(kind):
        return f'$FILECAT_GITLAB_RUNNERS =~ /(^|,){re.escape(kind)}(,|$)/'

    for wid, wfile, wf in workflows:
        trig = trigger_condition(wid, wf.get("on") or {})
        jobs = wf["jobs"]
        expansions = {jid: matrix_combos(j) for jid, j in jobs.items()}
        out_wf[wid]["expansions"] = {
            jid: [{"matrix": c, "slug": slug(wid, jid, c), "kind": runs_on.get(runs_on_label(jobs[jid], c), {}).get("kind", "")}
                  for c in combos] for jid, combos in expansions.items()}
        producers = {}
        for jid, j in jobs.items():
            for n in artifact_names(j, "upload"):
                producers.setdefault(n, set()).add(jid)
        for jid, j in jobs.items():
            needs = j.get("needs") or []
            needs = [needs] if isinstance(needs, str) else list(needs)
            text = json.dumps(j)
            dl = set(artifact_names(j, "download"))
            env_name = j.get("environment")
            env_name = env_name.get("name") if isinstance(env_name, dict) else env_name
            static = ghexpr.gitlab_rule(j.get("if"))
            for combo in expansions[jid]:
                label = runs_on_label(j, combo)
                if label not in runs_on:
                    raise SystemExit(f"{wid}:{jid}: runs-on {label!r} has no entry in eng/ci/gitlab/config.json")
                kind = runs_on[label]["kind"]
                conds = [c for c in (trig, platform(kind), f"({static})" if static else None) if c]
                manual = env_name in approval
                if manual:
                    conds.append('$CI_COMMIT_REF_PROTECTED == "true"')
                s = slug(wid, jid, combo)
                lines += ["", f"{q(gl_name(wid, jid, combo))}:", "  stage: github",
                          f"  tags: [{', '.join(q(t) for t in kinds[kind]['tags'])}]"]
                # GitHub's default job timeout is 360 minutes; without a timeout GitLab applies the project's (60).
                minutes = j.get("timeout-minutes", 360)
                if isinstance(minutes, bool) or not isinstance(minutes, int) or minutes <= 0:
                    raise SystemExit(f"{wid}:{jid}: timeout-minutes {minutes!r} is not a whole number of minutes")
                lines.append(f"  timeout: {q(str(minutes) + 'm')}")
                if manual:
                    lines.append("  interruptible: false")
                    lines.append(f"  environment: {{name: {q(env_name)}}}")
                lines += ["  rules:", f"    - if: {q(' && '.join(conds))}"]
                if manual:
                    lines += ["      when: manual", "      allow_failure: false"]
                if needs:
                    lines.append("  needs:")
                    for n in needs:
                        if n not in jobs:
                            raise SystemExit(f"{wid}:{jid} needs unknown job {n}")
                        unknown_producer = any(a is None or a not in producers for a in dl)
                        wants = (f"needs.{n}." in text) or any(n in producers.get(a, ()) for a in dl) or unknown_producer
                        for c2 in expansions[n]:
                            lines.append(f"    - job: {q(gl_name(wid, n, c2))}")
                            lines.append(f"      artifacts: {'true' if wants else 'false'}")
                            lines.append("      optional: true")
                else:
                    lines.append("  needs: []")
                var = {"FCGH_WORKFLOW": wid, "FCGH_JOB": jid, "FCGH_MATRIX": json.dumps(combo, sort_keys=True),
                       "FCGH_SLUG": s, "FCGH_RUNS_ON": label, "FCGH_RUNNER_KIND": kind}
                lines.append("  variables:")
                lines += [f"    {k}: {q(v)}" for k, v in var.items()]
                if runs_on[label]["os"] == "Windows":
                    cmd = "& $(if ($env:FILECAT_PYTHON) { $env:FILECAT_PYTHON } else { 'python' }) eng/ci/gitlab/run_github_job.py"
                else:
                    cmd = '"${FILECAT_PYTHON:-python3}" eng/ci/gitlab/run_github_job.py'
                lines += ["  script:", f"    - {q(cmd)}",
                          "  artifacts:", "    when: always", f"    expire_in: {q(config['artifacts_expire_in'])}",
                          f"    paths: [{q('.gitlab-ci-artifacts/' + s + '/')}]",
                          "    reports:", f"      dotenv: {q('.gitlab-ci-artifacts/' + s + '/outputs.env')}"]
    ck = config.get("config_check_kind")
    if ck:
        ci_trig = trigger_condition("ci", dict(workflows[0][2].get("on") or {}))
        lines += ["", "\"gitlab:generated-files\":", "  stage: github", f"  tags: [{', '.join(q(t) for t in kinds[ck]['tags'])}]",
                  "  needs: []", "  rules:", f"    - if: {q(ci_trig + ' && ' + platform(ck))}",
                  "  script:", "    - " + q('"${FILECAT_PYTHON:-python3}" eng/ci/gitlab/generate.py --check'),
                  "    - " + q('"${FILECAT_PYTHON:-python3}" -m unittest discover -s eng/ci/gitlab -p "test_*.py"')]
    wf_json = json.dumps(out_wf, indent=1, sort_keys=True, ensure_ascii=False) + "\n"
    return "\n".join(lines) + "\n", wf_json


def main():
    with open(os.path.join(HERE, "config.json"), encoding="utf-8") as f:
        config = json.load(f)
    gitlab_ci, wf_json = build(config)
    if "--check" in sys.argv:
        stale = []
        for path, want in ((GITLAB_CI, gitlab_ci), (WORKFLOWS_JSON, wf_json)):
            have = open(path, encoding="utf-8").read() if os.path.exists(path) else None
            if have != want:
                stale.append(os.path.relpath(path, ROOT))
        if stale:
            print("Generated files are out of date: " + ", ".join(stale) + ". Run: python3 eng/ci/gitlab/generate.py")
            sys.exit(1)
        print("Generated GitLab files match the GitHub workflows.")
        return
    for path, content in ((GITLAB_CI, gitlab_ci), (WORKFLOWS_JSON, wf_json)):
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(content)
    print(f"wrote {os.path.relpath(GITLAB_CI, ROOT)} and {os.path.relpath(WORKFLOWS_JSON, ROOT)}")


if __name__ == "__main__":
    main()
