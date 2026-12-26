# Source-913 CAB LZX token fuzz seal

The Ubuntu `linux-x64` `cab-lzx-tokens` target completed at source
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Its raw transport remains
in the worktree's ignored `.tmp/storage-evidence/ubuntu/` store at SHA-256
`fad4fb239a1a85c36f59d2c85708ca113d13ebc97dec0113f2ac55c043b6f879`.
The [transport sidecar](runs/G-READ-cab-lzx-tokens-fuzz-913-20261201/transport.tar.json)
has SHA-256 `e75503d999a657a197a87e322efb0365c34470824f1fae823fe60d9a18e7b7e2`.
The independent [host verification](runs/G-READ-cab-lzx-tokens-fuzz-913-20261201/verification.json)
has SHA-256 `b123dbb4cf8665db4884da4e177cf671957d878a58bd19ec7d91d629a2319717`.
It checked the source image, canary, short trial, expected production methods,
terminal report and seven seeds. The [seed-parity receipt](runs/G-READ-cab-lzx-tokens-fuzz-913-20261201/seed-parity.json),
SHA-256 `3de612d5edea0e12f26cfa97984b3dc05ecda4431adf67012bf005429e576675`,
matches all seven seeds byte for byte with the independently generated
Windows archive.

The target passed **10,372.315 CPU-seconds** (2.881 CPU-hours) and
**14,472,596 calls** with zero artifacts and zero skipped oracles. All five
required read-family counters exceeded 1,000: `lzx-verbatim` 2,740,875;
`lzx-aligned` 6,883,729; `lzx-uncompressed-across-frames` 588,513;
`lzx-odd-uncompressed-at-frame-end` 1,022,542; and `lzx-e8-changed`
2,853,769.

All nine source-913 read-family targets now have mechanically verified
two-hour runs, and their accumulated CPU exceeds the 24-hour floor. The
signature target's PE table mode was corrected after source 913, so it needs a
new run before the read-family gate can qualify. Mixed-candidate input review,
final-corpus replay and the other G-READ conditions remain open.
