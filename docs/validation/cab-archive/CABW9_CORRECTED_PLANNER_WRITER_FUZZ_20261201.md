# Corrected CAB planner and writer fuzz seals

The corrected CAB refusal and writer candidate was built from commit
`0be46958ddc9293314582c3b67edd1fbab4a460b`. Its clean Ubuntu x64 fuzz
image used harness packet SHA-256
`bd89064f20b24cff0740568dfc987a2ae3e2c377aeb2ccf72161d99b8be0eb3d`.
The intentional canary, its saved-input replay, and both 120-second target
short runs were present in each sealed transport. The host verifier reopened
the packets and checked the candidate and harness identities, production
method inventory, seeds, absence of crashes and slow units, and the 7,200
CPU-second per-target minimum.

| Target | CPU hours | Executions | Key reach | Retained transport SHA-256 |
|---|---:|---:|---|---|
| `cab-plan-assessment` | 3.390 | 94,251,874 | `class-touched` 314,730; `class-emptied` 430,356; `rule-7` 896,900 | `3d9b9aa27f916a73d45a00f37496cfd689e19e2d3f181b26b7c41d76ec3541de` |
| `cab-writer` | 10.668 | 1,170,446 | `class-touched` 1,329; `raw-and-encoded` 1,691; `rule-7` 228,763 | `423442c158a9dbf0dadf661420187314ca657c2a5626d3d9972c7ef946465c98` |

The [planner verification](runs/WP-W9-corrected-0be-20261201/cab-plan-assessment-verification.json),
SHA-256 `6b01dfc4396b51e5be609e8e7523f9caf57a92afca593ba03361c54c316ff51a`,
and [writer verification](runs/WP-W9-corrected-0be-20261201/cab-writer-verification.json),
SHA-256 `da51846bb261151d55a151ad2725683beceae5c0c2f08b15a6384784817c54de`,
record the other reach counters and packet identities. The raw transports
remain under the isolated worktree's ignored `.tmp/storage-evidence/ubuntu`.

The [current-source input declaration](runs/WP-W9-corrected-0be-20261201/listing.json),
SHA-256 `bf6241711ab85aca9eb026231a1e2a6b7e383cbba930de3079f7937603071fd8`,
lists the three fuzz-image build inputs changed between source `0be46958d`
and current candidate `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, with
both Git blob IDs and a target-specific rationale. The
[mechanical mixed-candidate report](runs/WP-W9-corrected-0be-20261201/mixed-report.json),
SHA-256 `7012a51a005cddfdd65ae3869dab5e8f16ae303ca173e181a03f65288019060f`,
accepted the exact change set and both transports. It reports **14.058 CPU
hours** for this pair and requires independent review of the proposed input
equivalence. The earlier strict-catalog, MSZIP and LZX round-trip transports
are [a separate partial audit](CABW9_MIXED_CANDIDATE_AUDIT_20261130.md).
The active second LZX round-trip run and a joined final-candidate audit remain
necessary for the 24-hour family and `frame-guard` reach floors. G-WRITE (a)
remains Planned.
