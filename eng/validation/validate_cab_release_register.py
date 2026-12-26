"""Version-selected CAB release registers, with the frozen 1.0 check kept separate."""

from __future__ import annotations

import argparse
from collections import Counter
import hashlib
from pathlib import Path
import json
import re


ROOT = Path(__file__).resolve().parents[2]
VERSION = re.compile(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\Z")
ISSUE = re.compile(r"^\| I([0-9]+) \|")
EVIDENCE_ID = re.compile(r"\bE-[A-Za-z0-9-]+\b")
LINK = re.compile(r"\[([^]]+)\]\(([^)#]+)(?:#[^)]*)?\)")
LEDGER_START = "<!-- RELEASE-LEDGER-BEGIN -->"
LEDGER_END = "<!-- RELEASE-LEDGER-END -->"
STATUSES = ("Accepted", "Failed", "Blocked", "Open")
SOURCE_STATUS = {"Passed": "Accepted", "Failed": "Failed", "Blocked": "Blocked", "Planned": "Open"}
READ_GATES = tuple(f"G-READ ({letter})" for letter in "abcde")
QUANTUM_GATES = tuple(f"G-QTM ({letter})" for letter in "abcd")
EMBEDDED_GATES = tuple(f"G-EMB ({letter})" for letter in "abcd")
SIGNATURE_GATES = tuple(f"G-SIG ({letter})" for letter in "abcd")
WRITE_GATES = (tuple(f"G-LZX-{number}" for number in range(1, 6)) +
               tuple(f"G-WRITE ({letter})" for letter in "abcdef") + ("G-REQUAL", "ROUTE-FINAL"))
DEFAULT_GATES = {"1.1.0": READ_GATES, "1.2.0": WRITE_GATES}
GATE_SETS = {"read": READ_GATES, "quantum": QUANTUM_GATES, "embedded": EMBEDDED_GATES,
             "signature": SIGNATURE_GATES, "write": WRITE_GATES}


def validate_arguments(args: list[str]) -> bool:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", required=True, help="canonical major.minor.patch version")
    parser.add_argument("--selection", help="CI-pinned comma-separated stage/extra selection")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--prepackage", action="store_true")
    mode.add_argument("--candidate", action="store_true")
    options = parser.parse_args(args)
    match = VERSION.fullmatch(options.release)
    if not match:
        parser.error("--release must be a canonical numeric major.minor.patch version")
    if options.release == "1.0.0":
        if options.prepackage or options.candidate or options.selection:
            parser.error("1.0.0 retains its original validation mode")
        return True
    validate_release(options.release, prepackage=options.prepackage, candidate=options.candidate,
                     selection=options.selection)
    return False


def cells(line: str, count: int, name: str) -> list[str]:
    parts = [part.strip() for part in line.strip().strip("|").split("|")]
    if len(parts) != count:
        raise ValueError(f"{name} has {len(parts)} columns instead of {count}")
    return parts


def local_links(text: str, source: Path) -> dict[str, Path]:
    result: dict[str, Path] = {}
    for label, destination in LINK.findall(text):
        if ":" in destination or destination.startswith("/"):
            continue
        path = (source.parent / destination).resolve()
        if not path.is_relative_to(ROOT) or not path.is_file():
            raise ValueError(f"{source.name} links to a missing or external local record: {destination}")
        result[label] = path
    return result


def gate_inventory(version: str, folder: Path) -> tuple[str, ...]:
    manifest = folder / "RELEASE_GATES.json"
    if manifest.is_file():
        value = json.loads(manifest.read_text(encoding="utf-8"))
        if value.get("schema") != "filecat-cab-release-gates/1" or value.get("release") != version or not isinstance(value.get("gates"), list):
            raise ValueError("Release gate inventory has the wrong schema, version or gates")
        gates = tuple(value["gates"])
        if not gates or any(not isinstance(gate, str) or not gate for gate in gates) or len(set(gates)) != len(gates):
            raise ValueError("Release gate inventory is empty or has duplicate/invalid gates")
        return gates
    if version not in DEFAULT_GATES:
        raise ValueError(f"{version} needs RELEASE_GATES.json to pin its assigned gates")
    return DEFAULT_GATES[version]


def validate_release(version: str, *, prepackage: bool = False, candidate: bool = False,
                     selection: str | None = None) -> None:
    match = VERSION.fullmatch(version)
    if match is None or version == "1.0.0":
        raise ValueError("A later release must use a canonical numeric version")
    major, minor, _patch = match.groups()
    folder = ROOT / "docs" / "release" / version
    stem = f"FILECAT_{major}_{minor}_RELEASE_"
    names = {key: folder / (stem + suffix + ".md") for key, suffix in {
        "issues": "ISSUES", "evidence": "EVIDENCE_INDEX", "dashboard": "EXECUTION_REPORT", "blockers": "BLOCKERS"
    }.items()}
    for name, path in names.items():
        if not path.is_file():
            raise ValueError(f"The {version} {name} register is missing: {path}")
    assigned = gate_inventory(version, folder)
    if selection is not None:
        selected_names = selection.split(",")
        if (len(set(selected_names)) != len(selected_names) or
                any(name not in GATE_SETS for name in selected_names) or not selected_names):
            raise ValueError("CI gate selection is empty, duplicated or unknown")
        pinned = tuple(gate for name in selected_names for gate in GATE_SETS[name])
        if assigned != pinned:
            raise ValueError(f"Release gate inventory differs from CI selection {selection!r}")
    lines = names["issues"].read_text(encoding="utf-8-sig").splitlines()
    summary = next((re.search(r"\*\*(\d+) Accepted, (\d+) Failed, (\d+) Blocked, (\d+) Open; (\d+) total\.\*\*", line)
                    for line in lines if " total.**" in line), None)
    if summary is None:
        raise ValueError("Issue-register summary is missing or malformed")
    expected = [int(value) for value in summary.groups()]
    issue_rows: dict[str, tuple[int, str, list[str]]] = {}
    ids: list[int] = []
    for index, line in enumerate(lines):
        match_id = ISSUE.match(line)
        if match_id is None:
            continue
        if index == 0 or not (ISSUE.match(lines[index - 1]) or lines[index - 1].startswith("|---|")):
            raise ValueError(f"Issue row is outside its Markdown table at line {index + 1}")
        row = cells(line, 6, "Issue row")
        number = int(match_id.group(1))
        gate = row[1].strip("`")
        status = row[4]
        if status not in STATUSES:
            raise ValueError(f"I{number} has unsupported status {status!r}")
        if number < 1:
            raise ValueError("Issue IDs must start at I1")
        if gate in issue_rows:
            raise ValueError(f"Gate {gate} has more than one numeric issue")
        ids.append(number)
        issue_rows[gate] = (number, status, row)
    if sorted(ids) != list(range(1, len(ids) + 1)):
        raise ValueError("Issue IDs must be a contiguous, nonduplicated I1..IN inventory")
    if set(issue_rows) != set(assigned):
        raise ValueError(f"Assigned gates differ from issue rows: missing {sorted(set(assigned)-set(issue_rows))}; extra {sorted(set(issue_rows)-set(assigned))}")
    counts = Counter(status for _, status, _ in issue_rows.values())
    actual = [counts[status] for status in STATUSES] + [len(ids)]
    if actual != expected or sum(expected[:4]) != expected[4]:
        raise ValueError(f"Issue summary {expected} disagrees with rows {actual}")

    evidence_lines = names["evidence"].read_text(encoding="utf-8-sig").splitlines()
    evidence_rows: dict[str, list[str]] = {}
    for line in evidence_lines:
        if not line.startswith("| E-"):
            continue
        row = cells(line, 6, "Evidence index row")
        evidence_id = row[0]
        if evidence_id in evidence_rows:
            raise ValueError(f"Evidence index duplicates {evidence_id}")
        evidence_rows[evidence_id] = row
        if not local_links(row[4], names["evidence"]):
            raise ValueError(f"{evidence_id} lacks a linked local record")
    evidence_header = next((re.search(r"\*\*(\d+) evidence entries;", line) for line in evidence_lines if " evidence entries;" in line), None)
    if evidence_header is None or int(evidence_header.group(1)) != len(evidence_rows):
        raise ValueError("Evidence header disagrees with its inventory")

    dashboard = names["dashboard"].read_text(encoding="utf-8-sig")
    dashboard_summary = re.search(r"^\| Issue register \| (\d+) IDs: (\d+) Accepted, (\d+) Failed, (\d+) Blocked, (\d+) Open\.",
                                  dashboard, re.MULTILINE)
    if dashboard_summary is None or [int(value) for value in dashboard_summary.groups()] != [expected[4], *expected[:4]]:
        raise ValueError("Issue dashboard disagrees with the register")
    dashboard_evidence = re.search(r"^\| Evidence catalogue \| (\d+) entries;", dashboard, re.MULTILINE)
    if dashboard_evidence is None or int(dashboard_evidence.group(1)) != len(evidence_rows):
        raise ValueError("Evidence dashboard disagrees with the index")
    if dashboard.count(LEDGER_START) != 1 or dashboard.count(LEDGER_END) != 1:
        raise ValueError("Release ledger markers are missing or duplicated")
    ledger_text = dashboard.split(LEDGER_START, 1)[1].split(LEDGER_END, 1)[0]
    ledger_rows: dict[str, list[str]] = {}
    for line in ledger_text.splitlines():
        if not line.startswith("|") or line.startswith("|---") or line.startswith("| Stable case ID"):
            continue
        row = cells(line, 8, "Release ledger row")
        if row[0] in ledger_rows:
            raise ValueError(f"Release ledger duplicates {row[0]}")
        ledger_rows[row[0]] = row
        if row[4] not in STATUSES or row[3] not in {"P0", "P1", "P2", "P3"} or any(not row[index] for index in (2, 5, 6, 7)):
            raise ValueError(f"Release ledger row {row[0]} has invalid or missing detail")
    if set(ledger_rows) != set(assigned):
        raise ValueError("Release ledger is missing or duplicates an assigned gate")

    cab_ledger = ROOT / "docs/validation/cab-archive/IMPLEMENTATION_STATUS.md"
    source_rows: dict[str, list[str]] = {}
    for line in cab_ledger.read_text(encoding="utf-8-sig").splitlines():
        if line.startswith("| G-") or line.startswith("| ROUTE-FINAL ") or line.startswith("| ROUTE-DECISION "):
            row = [part.strip() for part in line.strip().strip("|").split("|")]
            source_rows[row[0]] = row
    blockers = names["blockers"].read_text(encoding="utf-8-sig")
    dependency_ids = set(re.findall(r"\b(?:DEC|EXT|ENV|PPL)-\d+\b|CABQ-source", blockers))
    for gate in assigned:
        _, status, issue = issue_rows[gate]
        release_row = ledger_rows[gate]
        source = source_rows.get(gate)
        if source is None or len(source) < 7 or source[5] not in SOURCE_STATUS:
            raise ValueError(f"{gate} is absent or malformed in the CAB implementation ledger")
        if status != release_row[4] or status != SOURCE_STATUS[source[5]]:
            raise ValueError(f"{gate} release status differs from its current implementation gate")
        issue_links = local_links(issue[5], names["issues"])
        if cab_ledger.resolve() not in issue_links.values() or not local_links(release_row[6], names["dashboard"]):
            raise ValueError(f"{gate} lacks a link to its CAB implementation record")
        if status == "Blocked":
            references = set(re.findall(r"\b(?:DEC|EXT|ENV|PPL)-\d+\b|CABQ-source", " ".join(issue + release_row)))
            if not references or not references <= dependency_ids:
                raise ValueError(f"{gate} is Blocked without a named dependency in its blocker register")
        if status == "Accepted":
            linked = local_links(source[4], cab_ledger)
            if not linked:
                raise ValueError(f"{gate} is Accepted without linked CAB evidence")
            cited = set(EVIDENCE_ID.findall(issue[5] + release_row[6]))
            if not cited or not cited <= set(evidence_rows):
                raise ValueError(f"{gate} is Accepted without indexed release evidence")
            indexed_paths: set[Path] = set()
            for evidence_id in cited:
                record = evidence_rows[evidence_id][4]
                links = local_links(record, names["evidence"])
                if len(links) != 1:
                    raise ValueError(f"{evidence_id} must name one evidence artifact")
                digest = re.search(r"\bSHA-256 ([0-9a-f]{64})\b", record)
                artifact = next(iter(links.values()))
                if digest is None or hashlib.sha256(artifact.read_bytes()).hexdigest() != digest.group(1):
                    raise ValueError(f"{evidence_id} has no matching SHA-256 for its artifact")
                indexed_paths.add(artifact)
            if not set(linked.values()) <= indexed_paths:
                raise ValueError(f"{gate} lacks indexed release evidence for a required CAB artifact")
    writing = "ROUTE-FINAL" in assigned
    if writing and (prepackage or candidate):
        decision = source_rows.get("ROUTE-DECISION")
        route_record = ROOT / "docs/validation/cab-archive/ROUTE_DECISION.md"
        if (decision is None or len(decision) < 7 or decision[5] != "Passed" or
                not route_record.is_file() or
                not re.search(r"^\| ROUTE-DECISION \| Approved \|", blockers, re.MULTILINE)):
            raise ValueError("Writing package requires the owner's recorded per-route decision")
        decision_text = route_record.read_text(encoding="utf-8-sig")
        if not all(route in decision_text for route in ("win-x64", "linux-x64", "osx-arm64")):
            raise ValueError("Writing decision does not cover every proposed route")
    if prepackage or candidate:
        remaining = [gate for gate in assigned if issue_rows[gate][1] != "Accepted"]
        if not (prepackage and writing and remaining == ["ROUTE-FINAL"]) and remaining:
            raise ValueError(f"Candidate has unpassed assigned gates: {remaining}")
    print(f"Release {version}: {len(ids)} contiguous gate issues, {len(evidence_rows)} evidence entries; statuses {dict(counts)}")


if __name__ == "__main__":
    validate_arguments(__import__("sys").argv[1:])
