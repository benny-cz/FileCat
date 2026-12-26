#!/usr/bin/env python3
"""Check retained xUnit results and write a portable, per-case CAB validation receipt."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile
from xml.etree import ElementTree as ET


NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
RIDS = {"win-x64", "linux-x64", "osx-arm64"}
PROJECT = re.compile(r"FileCat\.(?:Core|App|Platform\.Windows|Remote|Rendering)\.Tests")
ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
OBJECT_ID = re.compile(r"[a-f0-9]{40}")
SHA256 = re.compile(r"[a-f0-9]{64}")
INVENTORY = "eng/validation/cab-archive/test-cases.json"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def json_file(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def git(checkout, *args):
    result = subprocess.run(["git", "-C", str(checkout), *args], stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
    return result.stdout


def tar_tree(archive):
    entries = {}
    with tarfile.open(archive, "r:*") as packet:
        for entry in packet:
            path = entry.name.rstrip("/")
            if entry.isdir():
                continue
            require(path not in entries, "Duplicate path in source packet.")
            if entry.isfile():
                with packet.extractfile(entry) as content:
                    entries[path] = (entry.type, entry.mode & 0o111, hashlib.file_digest(content, "sha256").hexdigest())
            else:
                require(entry.issym(), "Unexpected source packet entry type.")
                entries[path] = (entry.type, entry.linkname)
    return entries


def verify_source(args, accepted_digest):
    require(args.commit is None or OBJECT_ID.fullmatch(args.commit), "Invalid tested commit ID.")
    require(args.tree is None or OBJECT_ID.fullmatch(args.tree), "Invalid tested tree ID.")
    commit = git(args.checkout, "rev-parse", "--verify", f"{args.commit or 'HEAD'}^{{commit}}").decode().strip()
    tree = git(args.checkout, "rev-parse", f"{commit}^{{tree}}").decode().strip()
    require(OBJECT_ID.fullmatch(commit) and OBJECT_ID.fullmatch(tree), "Invalid Git identity.")
    require(args.commit is None or args.commit == commit, "Wrong tested commit.")
    require(args.tree is None or args.tree == tree, "Wrong tested tree.")
    require(args.inventory.read_bytes() == git(args.checkout, "show", f"{commit}:{INVENTORY}"),
            "Inventory differs from the tested tree.")
    if args.source_packet is None:
        require(accepted_digest is None and args.packet_sha256 is None, "Missing source packet.")
        require(git(args.checkout, "rev-parse", "HEAD").decode().strip() == commit and
                not git(args.checkout, "status", "--porcelain", "--untracked-files=all"), "CI checkout is not clean at the tested commit.")
    else:
        require(args.commit is not None and args.tree is not None, "A sealed run needs the tested commit and tree.")
        require(accepted_digest and SHA256.fullmatch(accepted_digest) and accepted_digest == args.packet_sha256
                and accepted_digest == digest(args.source_packet), "Wrong source packet digest.")
        with tempfile.TemporaryDirectory() as directory:
            reference = Path(directory) / "reference.tar"
            git(args.checkout, "archive", "--format=tar", "-o", str(reference), commit)
            require(tar_tree(reference) == tar_tree(args.source_packet), "Source packet differs from the tested Git tree.")
    return commit, tree


def select(filter_text):
    """Match the checked-in VSTest FullyQualifiedName filters against TRX method names."""
    if filter_text == "*":
        return lambda _: True
    tokens = [token for token in re.split(r"([&|()])", filter_text) if token]
    index = 0

    def expression(precedence=0):
        nonlocal index
        require(index < len(tokens), "Incomplete VSTest filter.")
        token = tokens[index]
        index += 1
        if token == "(":
            left = expression()
            require(index < len(tokens) and tokens[index] == ")", "Unbalanced VSTest filter.")
            index += 1
        else:
            match = re.fullmatch(r"FullyQualifiedName(!~|!=|~|=)([A-Za-z0-9_.]+)", token, re.IGNORECASE)
            require(match is not None, "Unsupported VSTest filter clause.")
            op, value = match[1], match[2].casefold()
            left = lambda name: ((value in name) if op.endswith("~") else (value == name)) != op.startswith("!")
        priorities = {"|": 1, "&": 2}
        while index < len(tokens) and priorities.get(tokens[index], -1) >= precedence:
            operator = tokens[index]
            index += 1
            right = expression(priorities[operator] + 1)
            if operator == "|":
                left = lambda name, first=left, second=right: first(name) or second(name)
            else:
                left = lambda name, first=left, second=right: first(name) and second(name)
        return left

    matches = expression()
    require(index == len(tokens), "Unexpected VSTest filter token.")
    return lambda name: matches(name.casefold())


def shard(entry, global_filter):
    project_path, separator, spec = entry.partition("#")
    project = Path(project_path.replace("\\", "/")).stem
    require(PROJECT.fullmatch(project) and project_path.replace("\\", "/") == f"tests/{project}/{project}.csproj",
            "Unrecognized project in runner invocation.")
    if not separator:
        return project, project, global_filter
    negated = spec.startswith(("~", "!"))
    terms = (spec[1:] if negated else spec).split("+")
    require(all(re.fullmatch(r"[A-Za-z0-9_.]+", term) for term in terms), "Invalid runner shard.")
    suffix = "-not-" if negated else "-"
    op, joiner = ("!~", "&") if negated else ("~", "|")
    filter_text = "(" + joiner.join(f"FullyQualifiedName{op}{term}" for term in terms) + ")"
    if global_filter != "*":
        filter_text = f"({global_filter})&{filter_text}"
    return project + suffix + "-".join(terms), project, filter_text


def runner_invocation(folder, sealed, rid):
    if not sealed:
        invocation = json_file(folder / "invocation.json")
        require(invocation["rid"] == rid, "Wrong CI runner RID.")
        suites = [(row["name"], row["project"], row["filter"]) for row in invocation["suites"]]
        return suites, None, invocation.get("environment", {})

    if rid == "win-x64":
        machine = json_file(folder / "machine.json")
        accepted, global_filter, entries = machine["Sha256"], machine["Filter"], machine["Projects"]
        lines = (folder / "tests.txt").read_text(encoding="utf-8-sig").splitlines()
        environment = machine.get("Env", "").split(";")
    else:
        lines = (folder / "machine.txt").read_text(encoding="utf-8-sig").splitlines()
        accepted, = [line[7:] for line in lines if line.startswith("packet=")]
        global_filter, = [line[7:] for line in lines if line.startswith("filter=")]
        entries = [line[6:] for line in lines if line.startswith("entry=")]
        environment = [line[4:] for line in lines if line.startswith("env=")]
    suites = [shard(entry, global_filter) for entry in entries if not entry.startswith(
        ("build:", "publish:", "expand:", "env:", "hang:", "parallel:"))]
    launched = sorted(line for line in lines if line.startswith("test "))
    require(launched == sorted(f"test {name}: {filter_text}" for name, _, filter_text in suites),
            "Retained test invocations do not match the runner's requested shards.")
    return suites, accepted, dict(pair.split("=", 1) for pair in environment if pair)


def read_results(trx, project, matches):
    root = ET.parse(trx).getroot()
    definitions = {}
    for definition in root.findall("t:TestDefinitions/t:UnitTest", NS):
        method = definition.find("t:TestMethod", NS)
        test_id = definition.attrib["id"]
        require(method is not None and test_id not in definitions, "Missing or duplicate TRX test definition.")
        # Paths can have either syntax in a retained run. The runner determines the actual assembly location.
        storage = definition.attrib["storage"].replace("\\", "/").rsplit("/", 1)[-1]
        require(storage.casefold() == f"{project}.dll".casefold(), "TRX names a different test assembly.")
        definitions[test_id] = (method.attrib["className"], method.attrib["name"])

    # xUnit may give MemberData variants one definition ID. Each result still has
    # its own display name; the pair is the unique result identity in that case.
    seen = set()
    results = []
    for row in root.findall("t:Results/t:UnitTestResult", NS):
        test_id = row.attrib["testId"]
        require(test_id in definitions, "TRX result has no matching test definition.")
        result_id = (test_id, row.attrib["testName"])
        require(result_id not in seen, "Duplicate TRX result.")
        seen.add(result_id)
        test_class, method = definitions[test_id]
        require(matches(f"{test_class}.{method}"), "A TRX result is outside its runner shard.")
        results.append((test_class, method, row.attrib["testName"], row.attrib["outcome"]))

    total = len(results)
    passed = sum(row[-1] == "Passed" for row in results)
    skipped = sum(row[-1] == "NotExecuted" for row in results)
    failed = total - passed - skipped
    counters = root.find("t:ResultSummary/t:Counters", NS)
    require(counters is not None and total > 0 and
            (int(counters.attrib["total"]), int(counters.attrib["passed"]), int(counters.attrib["failed"])) ==
            (total, passed, failed), "TRX counters do not reconcile with its results.")
    require(failed == 0, "A test failed in the retained TRX.")
    return results, {"total": total, "passed": passed, "skipped": skipped, "failed": failed}


def case_results(cases, results, matches, lane, rid, environment):
    by_method = {}
    for case in cases:
        by_method.setdefault((case["class"], case["method"]), []).append(case)
    outcomes = {}
    for test_class, method, display, outcome in results:
        entries = by_method.get((test_class, method))
        if entries is None:
            continue
        matching = [case for case in entries if case.get("displayName") in (None, display)]
        if not matching:
            require(all(case.get("displayName") is not None for case in entries),
                    "Unexpected TRX theory variant.")
            continue
        require(len(matching) == 1, "Ambiguous TRX theory variant.")
        case_id = matching[0]["id"]
        require(case_id not in outcomes, f"Duplicate result for {case_id}.")
        outcomes[case_id] = outcome

    for case in cases:
        if not matches(f"{case['class']}.{case['method']}"):
            continue
        case_id = case["id"]
        outcome = outcomes.get(case_id)
        applicable = rid in case["rids"]
        kind = case["kind"]
        if kind != "optional" and applicable:
            require(outcome is not None, f"Missing result for {case_id}.")
        if not applicable:
            require(outcome in (None, "NotExecuted"), f"{case_id} ran on an inapplicable RID.")
            continue
        if kind == "ordinary" or kind == "required-opt-in" and lane in case["qualifyingLanes"]:
            require(outcome == "Passed", f"Required case {case_id} did not pass in {lane}.")
            if kind == "required-opt-in":
                name, _, value = case["prerequisite"].partition("=")
                require(environment.get(name) and (not value or environment[name] == value),
                        f"Required case {case_id} is missing its runner prerequisite.")
    return [{"caseId": case_id, "outcome": outcomes[case_id]} for case_id in sorted(outcomes)]


def make_receipt(args):
    inventory = json_file(args.inventory)
    require(inventory["schema"] == "filecat-cab-test-cases/1", "Unknown case inventory schema.")
    require(args.rid in RIDS and ID.fullmatch(args.lane), "Invalid receipt lane or RID.")
    expected = {}
    for suite in inventory["lanes"][args.lane]:
        if args.rid not in suite.get("rids", RIDS):
            continue
        project, selection = suite["project"], suite["selection"]
        require(PROJECT.fullmatch(project) and ID.fullmatch(selection), "Invalid suite identity in inventory.")
        filter_text = "*" if selection == "full" else inventory["selections"][selection]
        key = (project, filter_text)
        require(key not in expected, "Ambiguous suite selection in inventory.")
        expected[key] = selection
    require(expected, "No suites are assigned to this lane and RID.")

    cases = inventory["cases"]
    ids = set()
    for case in cases:
        case_id = case["id"]
        require(ID.fullmatch(case_id) and case_id not in ids and PROJECT.fullmatch(case["project"]) and
                set(case["rids"]) <= RIDS and case["kind"] in {"ordinary", "required-opt-in", "optional"}, "Invalid case inventory row.")
        ids.add(case_id)

    suites, accepted_digest, environment = runner_invocation(args.run, args.source_packet is not None, args.rid)
    commit, tree = verify_source(args, accepted_digest)
    names = {name for name, _, _ in suites}
    actual = {(project, filter_text) for _, project, filter_text in suites}
    require(actual == set(expected) and len(names) == len(suites) == len(actual), "Wrong or missing test shard for this lane.")
    require(all(ID.fullmatch(name) for name in names), "Unexpected TRX suite name.")
    require((args.run / "status.txt").read_text(encoding="utf-8-sig").strip() == "PASS", "The test runner did not pass.")
    summary = json_file(args.run / "summary.json")
    require(summary["ok"] is True and set(summary["suites"]) == set(summary["exit_codes"]) == names,
            "Runner summary is incomplete or unsuccessful.")
    trx_folder = args.run / "results"
    require({file.stem for file in trx_folder.glob("*.trx")} == names, "Unexpected or missing TRX file.")
    source = args.run / "src" if args.source_packet is not None else args.checkout
    receipt_suites, seen_cases = [], set()
    for name, project, filter_text in suites:
        require(type(summary["exit_codes"][name]) is int and summary["exit_codes"][name] == 0, "A test runner exited unsuccessfully.")
        trx = trx_folder / f"{name}.trx"
        matches = select(filter_text)
        results, counts = read_results(trx, project, matches)
        require(summary["suites"][name] == {**counts, "counters_total": counts["total"]}, "Runner summary differs from TRX counters.")
        selected_cases = case_results([case for case in cases if case["project"] == project], results, matches, args.lane, args.rid, environment)
        case_ids = {case["caseId"] for case in selected_cases}
        require(not seen_cases.intersection(case_ids), "A case ran in more than one shard of the lane.")
        seen_cases.update(case_ids)
        assembly = source / "tests" / project / "bin" / "Release" / "net10.0" / f"{project}.dll"
        receipt_suites.append({"project": project, "selection": expected[(project, filter_text)], "assemblySha256": digest(assembly),
                               "trxSha256": digest(trx), "exitCode": 0, **counts, "cases": selected_cases})
    return {"schema": "filecat-cab-test-run/1", "lane": args.lane, "rid": args.rid, "testedCommit": commit, "testedTree": tree,
            "sourcePacketSha256": accepted_digest, "inventorySha256": digest(args.inventory),
            "suites": sorted(receipt_suites, key=lambda suite: (suite["project"], suite["selection"]))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", type=Path, required=True, help="Finished runner folder with the original TRX files")
    parser.add_argument("--inventory", type=Path, required=True)
    parser.add_argument("--checkout", type=Path, required=True, help="Checkout containing the tested commit")
    parser.add_argument("--lane", required=True)
    parser.add_argument("--rid", required=True, choices=sorted(RIDS))
    parser.add_argument("--commit")
    parser.add_argument("--tree")
    parser.add_argument("--source-packet", type=Path)
    parser.add_argument("--packet-sha256")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    try:
        receipt = make_receipt(args)
        args.out.write_bytes((json.dumps(receipt, indent=2) + "\n").encode("utf-8"))
    except (KeyError, TypeError, ValueError, OSError, ET.ParseError, tarfile.TarError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"CAB test receipt refused: {error}\n")


if __name__ == "__main__":
    main()
