#!/usr/bin/env python3
"""Family floors of the shared and cab-read families for the 1.1.0 source (CAB fuzz runs of 10 December 2026).

Uses only the committed verifier's functions (eng/validation/archive-writing/verify_fuzz_candidate_transport.py at
b4469c440): `verify` re-derives every check of each sealed transport at the commit its image was built from, and
`summarize_campaign` holds both families to their floors over all rows. The carried runs (candidate 8c59's campaign,
image e5e4) stand for the 1.1.0 source by the independent input-equivalence review
(CAB_FUZZ_INPUT_EQUIVALENCE_1_1_0_20261210.md); `campaign-mixed` cannot bind them mechanically, because 78 of the 175
fuzz build inputs that changed from e5e4 were added and 1 was deleted, and its blob lookup needs both sides.

Usage: family-floors.py CARRIED_LIST.json NEW_LIST.json   (both filecat-fuzz-mixed-candidate/1 shaped lists;
the carried list's rows keep their testedCommit, the new list's rows are tested at the candidate)
"""
import json
from pathlib import Path
import sys

REPO = Path(__file__).resolve().parents[6]
sys.path.insert(0, str(REPO / "eng/validation/archive-writing"))
import verify_fuzz_candidate_transport as verifier  # noqa: E402

CANDIDATE = "b4469c440f13378f8738658e2f747c9bdcf8acb2"


def rows_of(listing):
    packet = json.loads(Path(listing).read_text())
    assert packet["schema"] == "filecat-fuzz-mixed-candidate/1" and packet["candidate"] == CANDIDATE
    rows = []
    for item in packet["runs"]:
        row = verifier.verify(item["image"], item["run"], item["target"], item["minimum_cpu_seconds"], item["testedCommit"])
        rows.append({**row, "testedCommit": item["testedCommit"]})
    return rows


def main():
    carried, new = rows_of(sys.argv[1]), rows_of(sys.argv[2])
    targets = sorted({row["target"] for row in carried + new})
    result = verifier.summarize_campaign(CANDIDATE, carried + new, targets)
    result["carried"] = [row["run"] for row in carried]
    result["new"] = [row["run"] for row in new]
    result["carriedBasis"] = ("independent review CAB_FUZZ_INPUT_EQUIVALENCE_1_1_0_20261210.md, sections 8.1 and 8.4: "
                              "EQUIVALENT for the ten shared targets and cab-header, cab-set, cab-mszip-decoder, "
                              "cab-lzx-decoder")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
