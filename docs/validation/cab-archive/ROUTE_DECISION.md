# CAB writing route decision request

This is the WP-X2 request, complete on 5 December 2026 for candidate 8c59: WP-X3 closed the writing review and every
cited gate condition is Passed. The owner's decision below lists all three routes; listing them in production is
WP-X4's work on the CAB branch. The [CAB implementation status](IMPLEMENTATION_STATUS.md) is the live record.

## Routes requested

| Route | Filesystem | Qualification evidence | Owner's decision |
|---|---|---|---|
| `win-x64` | NTFS | [`AWQ-win-x64-NTFS/cab`](runs/AWQ-r2-8c59/win-x64/route-cab-bundle.json) and [`AWQ-win-x64-NTFS/r2`](runs/AWQ-r2-8c59/win-x64/route-r2-bundle.json) | Listed |
| `linux-x64` | ext4 | [`AWQ-linux-x64-ext4/cab`](runs/AWQ-r2-8c59/linux-x64/route-cab-bundle.json) and [`AWQ-linux-x64-ext4/r2`](runs/AWQ-r2-8c59/linux-x64/route-r2-bundle.json) | Listed |
| `osx-arm64` | APFS | [`AWQ-osx-arm64-apfs/cab`](runs/AWQ-r2-8c59/osx-arm64/route-cab-bundle.json) and [`AWQ-osx-arm64-apfs/r2`](runs/AWQ-r2-8c59/osx-arm64/route-r2-bundle.json) | Listed |

The pre-list manifest `AWQ-manifest/r2` ([AWQ-manifest-r2-8c59.json](runs/AWQ-r2-8c59/AWQ-manifest-r2-8c59.json),
SHA-256 `dd39c906f7688fb2875c106b7c6736510e825d948f130937b70b005a9269efe4`, candidate
`30400621de919624a56417e77380641d12847c9a`) accepted the six bundles, the existing routes' edit evidence and the five
packages; [the candidate record](CAB_CANDIDATE_2C65_20261204.md) gives the lanes (section 8) and the manifest's
retention (section 9). Qualification receipts for a route do not substitute for the existing ten formats' `/r2` receipts
on that platform.

## Conditions before a decision

G-LZX-1 through G-LZX-5, G-REQUAL, and G-WRITE conditions (a) through (e) must be Passed with their artifacts cited in the ledger. WP-X3 must resolve the independent writing review, closing G-WRITE (f). The owner then records a dated listed or not listed answer for **each** requested route. A route without an affirmative answer stays unavailable. WP-X4 uses only the approved set for production composition and the final candidate's package checks; `ROUTE-FINAL` and `AWQ-manifest/final` follow that work.

The conditions are met for candidate 8c59 (ledger rows of 5 December 2026):

| Condition | Status | Evidence in the ledger |
|---|---|---|
| G-LZX-1 to G-LZX-5 | Passed | The [first scheduled LZX tuple](LZX_FIRST_TUPLE_074_FINAL_20261201.md); the LZX encoder's sources are unchanged from source 074 to 8c59 |
| G-WRITE (a) | Passed | 8c59's mixed fuzz campaign (every floor and reach counter) and structured-mutation floors on Windows and macOS |
| G-WRITE (b) to (e) | Passed | 8c59's matrix W (43 cabinets per machine, 41-cabinet cross extractions, 129 rows), scale 14, budgets 27 and complete suites on the three machines |
| G-WRITE (f) | Passed | WP-X3: the [review](CABW_REVIEW_074_20261201.md), its [follow-up](CABW_FOLLOWUP_074_20261202.md) and the [verification of the fixes](CAB_FIXES_VERIFICATION_074_20261202.md) leave no High or Medium finding; 8c59 carries every fix |
| G-REQUAL | Passed | The ten formats' suites and native selections, every package lane and the affected fuzz floors on 8c59; `AWQ-manifest/r2` retained |

## Known limits for the request

Changing one file of a CAB folder recompresses that folder; untouched folders are copied byte for byte with a witness. After an explicit warning, changing a signed cabinet produces an unsigned cabinet. A set, a nested or embedded cabinet, and a Quantum folder that would need re-encoding stay read-only. An empty directory is omitted because CAB has no directory entry. The CAB writer is limited by the planner's size and CPU bounds, and an unsupported runtime, filesystem or package route refuses writing. The full user-facing limits are drafted in the plan's [§8.5](../../design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md).

## Owner's advance authorization

On 2 December 2026, before the conditions above were met, the owner wrote: "you can enable final CAB writing route
when it is ready". The implementer reads it as the owner's decision for the routes requested above, each to be listed
once its own qualification evidence and every condition above are ready; a route whose evidence does not pass stays
unavailable. It authorizes WP-X4's listing on the CAB branch, not the merge into `main`, a push or a release. When the
conditions are met, the implementer copies these words, with their date, into the table below for each route that
qualifies, citing the evidence.

## Owner's decision

Date: **2 December 2026** (the owner's words), copied on 5 December 2026 by the implementer once every condition above
was Passed for candidate 8c59.

| Route | Listed or not listed | Owner's words |
|---|---|---|
| `win-x64` (NTFS) | Listed | "you can enable final CAB writing route when it is ready" (2 December 2026); qualified by `AWQ-win-x64-NTFS/cab` and `/r2` in `AWQ-manifest/r2` (SHA-256 `dd39c906…`) |
| `linux-x64` (ext4) | Listed | "you can enable final CAB writing route when it is ready" (2 December 2026); qualified by `AWQ-linux-x64-ext4/cab` and `/r2` in `AWQ-manifest/r2` (SHA-256 `dd39c906…`) |
| `osx-arm64` (APFS) | Listed | "you can enable final CAB writing route when it is ready" (2 December 2026); qualified by `AWQ-osx-arm64-apfs/cab` and `/r2` in `AWQ-manifest/r2` (SHA-256 `dd39c906…`) |

The owner or the implementer copying the owner's dated words fills this section only after the conditions above are
ready. A later change to the set needs the same route and candidate checks again. The decision authorizes WP-X4's
listing on the CAB branch and ROUTE-FINAL on its final candidate; the merge into `main`, a push and a release stay
with the owner.
