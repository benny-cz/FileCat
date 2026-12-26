# Current-source embedded structured mutation on Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The authorized `osx-arm64` machine completed the three `cab-embedded` targets on
30 November 2026. Its source packet SHA-256
`1beec96ae868bb2281d769320f69fd6c3f87b11e214047b4a0498051ebc6377f`
matches `git archive --format=tar.gz` of
`9139963aafb1d02eb913b4e3a4c66b12f89d7228` byte for byte. The runner's
`done.txt` was dated `2026-11-30T19:07:00Z`.

The retained [raw reports](runs/WP-E2-structured-mac-913-20261130/structured-osx-arm64.tar.gz)
have SHA-256 `6b5297511c66df9893521559cf475fc67e1902e6ea07a47cb5ab404187fdead4`.
The [source-generated seed archive](runs/WP-E2-structured-mac-913-20261130/seeds.tar.gz)
has SHA-256 `7bc3524cf1434e99ecc0b5f276ea68f71b458c4230762a43b5eff829940d92e7`.
The [independent verification](runs/WP-E2-structured-mac-913-20261130/verification.json)
has SHA-256 `d0343e93c17d08e53df084989fef5d1a092352b43950038a5362d88384b4edd2`.
`verify_structured_lanes.py` accepted the exact seed inventory and all complete
reports at the four-hour macOS floor: **4.963 process CPU-hours**, 1,342,557,522
calls, zero failures and zero oracle skips. The target CPU seconds were 5,959.1
for `cab-host-reader`, 5,928.9 for `cfb-msi`, and 5,979.3 for
`pe-cabinet-locator`. The latter reached `host-budget` 336,119 times; the
resource, overlay, package-stream and external-cabinet reach counters also
exceeded 1,000.

From source 913 to the current branch, the only changed linked MSI fixture
builder adds a default-false `duplicateMediaColumnNumber` option. The CAB
planner and main-branch command/listing changes do not enter these three
targets. This is a proposed input-equivalence judgment for review, not a
completed `G-EMB (c)` campaign. The current Ubuntu family seal, Windows
structured lane, final-corpus replays and independent implementation review
remain outstanding.
