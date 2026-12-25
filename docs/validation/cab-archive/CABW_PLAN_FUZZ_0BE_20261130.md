# Corrected CAB planner native fuzz seal

The Ubuntu x64 `cab-plan-assessment-long-0be-1` run completed cleanly on
30 November 2026 from corrected source commit
`0be46958ddc9293314582c3b67edd1fbab4a460b`. Its candidate-bound
harness packet has SHA-256
`bd89064f20b24cff0740568dfc987a2ae3e2c377aeb2ccf72161d99b8be0eb3d`.
The [sealed transport sidecar](runs/WP-W9-plan-fuzz-0be-20261130/transport-sidecar.json),
SHA-256 `0d3425eef8a3b658996bf51ba2c9ff8663ac5e8dc8d4861680d5208664028b1f`,
binds the raw local transport at
`.tmp/storage-evidence/ubuntu/cab-fuzz-0be-cab-plan-assessment-long-0be-1-evidence.tar.gz`.
The transport SHA-256 is
`3d9b9aa27f916a73d45a00f37496cfd689e19e2d3f181b26b7c41d76ec3541de`.

The current host's `verify_fuzz_candidate_transport.py` reopened the
6,371,121-byte raw transport, checked its candidate image, instrumented
product and harness hashes, canary, replay, clean short trial, source seeds
and required methods, and accepted its 7,200-second target floor. Its
[verification](runs/WP-W9-plan-fuzz-0be-20261130/verification.json) has
SHA-256 `6b01dfc4396b51e5be609e8e7523f9caf57a92afca593ba03361c54c316ff51a`.
The run used **12,203.426 process CPU-seconds** (3.390 CPU-hours), made
94,251,874 calls, and had no crash artifact, slow unit or skipped oracle.
Reach counters were `class-unchanged` 4,210,149, `class-touched` 314,730,
`class-emptied` 430,356 and `rule-7` 896,900.

Between source 0be and this local branch, the sole changed fuzz build-input
path is `src/FileCat.Core/State/StateModels.cs`, where the change is an XML
documentation comment. The corrected planner implementation, linked test
fixtures and fuzz harness have no changes. The final candidate still needs
its exact input-equivalence record and independent review. The CAB writer and
second LZX long runs, shared campaign, family total, platform lanes and final
corpus replays remain open, so `G-WRITE (a)` and `WP-W9` stay Planned.

## Current-source input audit

The [source-4b0d input-equivalence receipt](runs/WP-W9-plan-fuzz-0be-20261130/input-equivalence-4b0d.json), SHA-256 `1cebf0809afacbd0c21e21adb4dabab7f3c8ee49a07e29af2242faf65ae24649`, checks all 201 changed paths from source 0be to current source `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. Its sole changed fuzz build input is `src/FileCat.Core/State/StateModels.cs`; the exact diff changes one XML documentation summary for `AppSettings.Theme`. The receipt binds both blob identities and records that rationale. It sets `independentReviewRequired: true`, so an independent reviewer must accept the equivalence before this older native seal counts for a current-candidate release gate.
