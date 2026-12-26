#!/usr/bin/env python3
"""Summarize a gate 1 trace (trace.jsonl and each run's events) as Markdown rows for the evidence record.

usage: summarize_trace.py <trace out dir>
"""
import json
import os
import re
import sys


def main():
    out = sys.argv[1]
    entries = [json.loads(l) for l in open(os.path.join(out, "trace.jsonl"), encoding="utf-8") if l.strip()]
    current = None
    runs = []
    head = []
    for e in entries:
        kind = e["event"]
        if kind == "run":
            current = {"run": e["run"], "host": e["host"], "census": [], "root": [], "mounts": [], "notes": []}
            runs.append(current)
        elif kind in ("baseline", "final", "legacy-classifier"):
            head.append(e)
        elif current is None:
            continue
        elif kind == "legacy-census":
            pid_names = [re.sub(r"diagnostic pid=(\d+) name=(\S+): match", r"\2 (pid \1)", m) for m in e["matches"]]
            current["census"].append(f'{e["where"]}: {e["verdict"].split(" (")[0].replace("decide ", "")}'
                                     + (f' ({", ".join(pid_names)})' if pid_names else ""))
        elif kind == "legacy-root-census":
            current["root"].append(f'{e["where"]}: {e["reply"].rsplit(":", 1)[-1]}')
        elif kind == "mount-attempts":
            res = e["results"]
            refused = all(r["mount_rc"] != 0 and r["udisksctl_rc"] != 0 for r in res)
            mounted = all(r["mount_rc"] == 0 and r["udisksctl_rc"] == 0 for r in res)
            current["mounts"].append(f'{e["where"]}: ' + ("mount and udisksctl refused (busy)" if refused
                                     else "mount and udisksctl succeeded" if mounted
                                     else "; ".join(f'{r["partition"]} mount {r["mount_rc"]}, udisksctl {r["udisksctl_rc"]}' for r in res)))
        elif kind == "candidate-writes":
            current["notes"].append("1.1 files after the refusal: " + (", ".join(e["files"]) or "none"))
        elif kind == "second-host":
            current["notes"].append(f'{e["second"]} started during the scan: ' + ("refused at startup" if e["refused"] else "NOT refused")
                                    + "; its files: " + (", ".join(e["files"]) or "none"))
        elif kind == "dormant-1.0.0":
            current["notes"].append("1.0.0 started during the scan: " + ("running" if e["alive"] else "exited")
                                    + f', wrote its own profile ({len(e["files"])} entries in its home)')
        elif kind == "legacy-root":
            current["notes"].append("1.0.0 as root" + (" renamed nerd-old" if e["renamed"] else "") + ": "
                                    + ("running" if e["legacy_alive"] else "NOT running")
                                    + ("; 1.1 files after the refusal: " + (", ".join(e["files"]) or "none") if e.get("files") is not None else ""))
        elif kind == "legacy-started" and not e.get("alive", True):
            current["exited"] = True
            current["notes"].append("1.0.0 exited at once: one instance per profile, it handed its launch to the running 1.1")
        elif kind == "pkexec-prompt":
            current["notes"].append("pkexec asked on the terminal: " + ("yes; nobody answered (Ctrl+C)" if e["seen"] else "no prompt seen"))
        elif kind == "strace":
            reads = e["reads"]
            flags = [re.search(r"(O_[A-Z_|]+)", o) for o in e["opens"]]
            note = f'strace: {len(e["opens"])} open(s) of the device (' + "; ".join(f.group(1) if f else "?" for f in flags) + ")"
            note += f', {reads} read(s)'
            if reads:
                note += ", the first " + ("after" if e["first_read_after_go"] else "NOT after") + " the after-open release"
            note += f', {len(e["closes"])} close(s)'
            current["notes"].append(note)
        elif kind == "void":
            current["notes"].append("a CI job appeared: void, repeated")
        elif kind == "result":
            current["verdict"] = e["verdict"]
            if e["verdict"] == "SCANNED while 1.0.0 ran" and current.get("exited"):
                # Logs before the driver named this case: 1.0.0 was not running when the census under the claim ran.
                current["verdict"] = "scanned: 1.0.0 had exited at once (one instance per profile)"
            current["unchanged"] = e["baseline"]
            ev = e["events"]
            refusals = [x for x in ev if re.search(r"(alert|status|startup refused).*(does not scan|did not scan|refused|cannot tell)", x)]
            first = refusals[0] if refusals else ""
            # The refusal's first sentence: the rest says what to do.
            current["refusal"] = (first.split(". ")[0] + ".") if ". " in first else first[:160]
            current["checkpoints"] = [x.split()[0] for x in ev if x.endswith(" ready")]
    for e in head:
        if e["event"] == "baseline":
            print(f'Device {e["device"]["device"]} ({e["device"]["kind"]}), SHA-256 before: `{e["sha256"]}`')
        elif e["event"] == "final":
            print(f'SHA-256 after all runs: `{e["sha256"]}` ({"unchanged" if e["unchanged"] else "CHANGED"})')
        elif e["event"] == "legacy-classifier":
            print("1.0.0's apphost classifier: " + "; ".join(r.replace("image ", "") for r in e["results"]))
    print()
    print("| Host | Run | Checkpoints reached | 1.1.0 | 1.0.0 census / root census | Mounts | Device |")
    print("|---|---|---|---|---|---|---|")
    for r in runs:
        if "verdict" not in r:
            continue
        cp = ", ".join(r.get("checkpoints", [])) or "none"
        what = r["verdict"] + (f'. "{r["refusal"]}"' if r.get("refusal") else "")
        if r["notes"]:
            what += " (" + "; ".join(r["notes"]) + ")"
        census = "; ".join(r["census"] + [f"root: {x}" for x in r["root"]]) or "-"
        mounts = "; ".join(r["mounts"]) or "-"
        row = [r["host"], r["run"], cp, what, census, mounts, "unchanged" if r.get("unchanged") else "CHANGED"]
        print("| " + " | ".join(c.replace("|", "\\|") for c in row) + " |")


LABELS = {
    "positive-then-dormant-1.0.0": "No 1.0.0; then 1.0.0 started during the scan",
    "legacy-first": "A: 1.0.0 running first",
    "legacy-root": "A: 1.0.0 running first, as root",
    "legacy-root-renamed": "A: 1.0.0 running first, as root and renamed",
    "uncertain-census": "Census uncertain, no root census",
    "second-host": "The other 1.1.0 host started during the scan",
    "renamed-running": "A renamed 1.1.0 copy running",
    "strace-positive": "No 1.0.0, under strace",
    "strace-legacy-at-after-open": "B: 1.0.0 started at after-open, under strace",
}


def label(run):
    shared = run.endswith("-same-profile")
    run = run.removesuffix("-same-profile")
    text = LABELS.get(run) or ("B: 1.0.0 started at " + run.removeprefix("legacy-at-") if run.startswith("legacy-at-") else run)
    return text + (" (1.0.0 in 1.1.0's own profile)" if shared else "")


def doc(paths):
    """Compact rows for the evidence record: one per run, from one or more trace folders."""
    print("| Host | Run | 1.1.0 | 1.0.0 and the device |")
    print("|---|---|---|---|")
    rows = []
    for path in paths:
        entries = [json.loads(l) for l in open(os.path.join(path, "trace.jsonl"), encoding="utf-8") if l.strip()]
        current = None
        for e in entries:
            kind = e["event"]
            if kind == "run":
                current = {"run": e, "notes": [], "result": None}
                rows.append(current)
            elif current is None:
                continue
            elif kind == "legacy-census":
                found = [m.split(" name=")[1].split(":")[0] for m in e["matches"]]
                answer = e["verdict"].split(" (")[0].replace("decide ", "")
                current["notes"].append(f'its census {e["where"].replace("candidate at ", "at ")}: {answer}' + (f' ({", ".join(found)})' if found else ""))
            elif kind == "legacy-root-census":
                current["notes"].append(f'its root census ({e["where"]}): {e["reply"].rsplit(":", 1)[-1]}')
            elif kind == "legacy-started" and not e.get("alive", True):
                current["notes"].append("1.0.0 exited at once (one instance per profile)")
            elif kind == "dormant-1.0.0":
                current["notes"].append("1.0.0 started during the scan " + ("ran" if e["alive"] else "exited at once"))
            elif kind == "mount-attempts":
                res = e["results"]
                ok = all(r["mount_rc"] == 0 and r["udisksctl_rc"] == 0 for r in res)
                no = all(r["mount_rc"] != 0 and r["udisksctl_rc"] != 0 for r in res)
                current["notes"].append(f'mount and udisksctl, {e["where"]}: ' + ("refused" if no else "mounted" if ok else "mixed"))
            elif kind == "strace":
                current["notes"].append(f'strace: {len(e["opens"])} opens, {e["reads"]} reads' +
                                        (", the first after the after-open release" if e.get("first_read_after_go") else "") +
                                        (", the exclusive descriptor closed unread" if e["reads"] == 0 and len(e["closes"]) >= 2 else ""))
            elif kind == "second-host":
                current["notes"].append(f'the {e["second"]} host: ' + ("refused at startup, no files" if e["refused"] and not e["files"] else "NOT refused"))
            elif kind == "candidate-writes":
                current["notes"].append("1.1.0 files after the refusal: " + (", ".join(e["files"]) or "none"))
            elif kind == "void":
                current["notes"].append("a run before this one was void: " + ", ".join(e["processes"])[:120])
            elif kind == "result":
                current["result"] = e
    for row in rows:
        e = row["result"]
        if e is None:
            continue
        verdict = e["verdict"]
        if verdict == "SCANNED while 1.0.0 ran" and any("exited at once" in n for n in row["notes"]):
            verdict = "scanned: 1.0.0 had exited at once (one instance per profile)"
        notes = [n for n in row["notes"] if not n.startswith("a run before this one was void")]
        device = "unchanged" if e["baseline"] else "CHANGED"
        cells = [e["host"], label(row["run"]["run"]), verdict, "; ".join(notes + [f"device {device}"])]
        print("| " + " | ".join(c.replace("|", r"\|") for c in cells) + " |")


if __name__ == "__main__":
    if len(sys.argv) > 2 and sys.argv[1] == "--doc":
        doc(sys.argv[2:])
    else:
        main()
