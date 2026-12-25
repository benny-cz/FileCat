# CAB writer mixed-source native fuzz campaign

The host verifier joined six sealed Ubuntu native fuzz transports against the
local candidate `285b3697c912b74ca624a54cfaf8bd407453def1`. The
[listing](runs/CABW9-mixed-285-20261201/listing.json) has SHA-256
`b23e84f53a434215756d16340a5237aa21400b88e4fffe1e6da05b5fc82aeafc`.
The [verification report](runs/CABW9-mixed-285-20261201/campaign-report.json)
has SHA-256 `3f9b000770bd3deaedb1bcfe085619c62499518971a1e594dae56b836ab94477`.
The raw, hash-checked transport archives remain in ignored local storage.

| Target | CPU hours |
|---|---:|
| `cab-strict-catalog` | 3.083 |
| `cab-mszip-roundtrip` | 2.978 |
| `cab-lzx-roundtrip` (two runs) | 19.691 |
| `cab-plan-assessment` | 3.390 |
| `cab-writer` | 10.668 |
| **CAB write family** | **39.810** |

All five target floors and the 24 CPU-hour family floor passed. The six runs
executed 103,999,394 inputs with zero skipped oracles. Every required reach
counter passed 1,000, including `frame-guard` at 1,985, `raw-and-encoded` at
1,691, and `rule-7` at 1,125,663. The additional LZX run contributed
56,972.924 CPU-seconds and raised the `frame-guard` counter from 236 to 1,985.

The verifier checked each archive, its canary and replay, short qualification,
seed inventory, production method coverage, instrumented types and CPU time.
Its per-run input-equivalence declarations pin the tested and candidate Git
blobs changed after each sealed run. The report explicitly retains
`independentReviewRequired: true`; an independent implementation and
input-equivalence review remains open. This record establishes the mechanical
fuzz floors and reach counts, without changing the G-WRITE review gate.
