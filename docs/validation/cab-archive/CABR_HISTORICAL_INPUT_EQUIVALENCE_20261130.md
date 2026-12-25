# Preliminary CAB read input-equivalence audit

Two completed Ubuntu transports from source commit
`5175ee12762a1aebce0d70a70c4d953827612a05` cover `cab-set` and
`cab-lzx-tokens` for 10.623 CPU-hours. Their original-candidate seals and
source seed parity are in the [set](CABR_SET_FUZZ_5175_20261130.md) and
[LZX-token](CABR_LZX_TOKEN_FUZZ_5175_20261130.md) notes. The target entry
points, CAB set resolver and LZX decoder source have not changed through the
isolated candidate `512b7780adad7534ccceb6f7e9e0acc97e449ce1`.

The [mixed campaign input](runs/WP-R7-read-mixed-512-20261130/list.json),
SHA-256 `1e17d160901fd9a4ae8282e45c6c329e505e01d56a3a5940a5b816ccb8d06f21`,
declares all **12 changed fuzz build-input files** since source 5175, their
Git blob identities and target-specific relevance reasons. The
[host verifier result](runs/WP-R7-read-mixed-512-20261130/verification.json),
SHA-256 `fc1bf106fb4de5591b6366658124ed8481f3ec1a4c9375baa2fab4637baab164`,
rechecked the raw transports and exact diff. It reports 10.623 CPU-hours and
`independentReviewRequired: true`; the full nine-target, 24-hour CAB read
family floor is still unmet by these two runs alone.

The [instrumented method-name check](runs/WP-R7-read-mixed-512-20261130/method-reach.json),
SHA-256 `1d87e8e924f3c67cde81959c4f1d2a51a0e42c749516b255e10783afd97c2dd0`,
found no method name matching the changed production type names in either run
(287 methods for `cab-set`, 30 for `cab-lzx-tokens`). The exact declaration is
mechanically complete, but an independent reviewer must decide the call-graph
reasons, including unexecuted paths. A later final candidate needs its own
exact diff check. `G-READ (a)` remains open while the other target floors,
reach counters, final corpus replay and platform lanes complete.
