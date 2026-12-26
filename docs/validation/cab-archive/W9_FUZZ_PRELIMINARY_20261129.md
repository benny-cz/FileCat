# CAB writing fuzz harness, preliminary replay

The five `cab-write` targets are registered in the managed harness, native
runner, campaign allocation, and transport verifier. `cab-writer` exercises the
real CAB plan, transform worker, fresh verifier, strict catalog, and reader. Its
source generator includes zero-length files in each CAB folder. The oracle
checks member names and SHA-256, unchanged file metadata, unchanged physical
folder records, encoded checksums, and refusal of forged requests or stages.

The fresh-verifier helper now passes the plan's raw-folder witnesses, encoded
folder indices, and parent-held source proof. Shared generators exercise CAB
assessment and verification `FolderWitnesses` records, reject that record in a
TAR transcript, and round-trip non-null `DosAttributes` through schema 4.
Session and manifest-member seed generation covers the CAB profile and CAB
metadata.

Windows `win-x64` seed replay on this worktree returned no oracle failures:

| Family | Seed files | Accepted | Refused | Receipt |
| --- | ---: | ---: | ---: | --- |
| `cab-strict-catalog` | 42 | 20 | 22 | [JSON](runs/WP-W9-cab-strict-replay.json) |
| `cab-lzx-roundtrip` | 108 | 108 | 0 | [JSON](runs/WP-W9-cab-lzx-replay.json) |
| `cab-mszip-roundtrip` | 15 | 15 | 0 | [JSON](runs/WP-W9-cab-mszip-replay.json) |
| `cab-writer` | 60 | 42 | 18 | [JSON](runs/WP-W9-cab-writer-replay.json) |
| `cab-plan-assessment` | 56 | 30 | 26 | [JSON](runs/WP-W9-cab-plan-replay.json) |
| `worker-frames` | 11 | 9 | 2 | [JSON](runs/WP-W9-worker-frames-replay.json) |

The ten other affected shared and writer targets replayed 111 seed files with
zero oracle failures. Their individual receipts are `runs/WP-W9-*-replay.json`.
The worker-frame replay reached `record-kind-9` and
`input-schema-4-attributes`; `stream-faults` also reached the latter.

A separate 60-second structured mutation run of `cab-writer` completed 22,091
calls, with 18,272 accepted, 3,819 refused, zero oracle failures and no skipped
oracles. Its [receipt](runs/WP-W9-cab-writer-structured.json) records each
classification counter. This is a smoke run. WP-W9 and G-WRITE (a) remain
Planned until the five-target instrumented `cab-write` campaign reaches 24
CPU-hours, each target reaches two CPU-hours, and every required counter
reaches 1,000 on the integrated candidate. The shared campaign is a later
WP-X1 gate.
