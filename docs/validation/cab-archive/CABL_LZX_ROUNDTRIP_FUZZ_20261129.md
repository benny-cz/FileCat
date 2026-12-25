# LZX round-trip fuzz floor

The `cab-lzx-roundtrip-long-c5` target finished naturally on the authorized
Ubuntu x64 runner against candidate commit
`1c7adc8ccc79045ee1ec4794b99514f616ab49ca`. Its candidate-bound harness
packet SHA-256 is
`3c6a68cdb317888d5302977cc2586fa12f3664438bc9c2126089f9df1d4fc4de`.
The guest sealer accepted the terminal clean run, `digest-canary-c5`,
`digest-replay-c5` and `cab-lzx-roundtrip-short-c5`. The sealed transport is
held locally at
`.tmp/storage-evidence/ubuntu/cab-fuzz-1c7-cab-lzx-roundtrip-long-c5-evidence.tar.gz`
in this isolated worktree. Its [sidecar](runs/WP-L4-lzx-fuzz-20261129/transport.tar.json)
records 6,253,258 bytes and SHA-256
`4362bdd311ad9d556da27da1df3834ada0e1b9281804ca1673662075653aef90`.

The committed `verify_fuzz_candidate_transport.py` independently accepted
the transport and produced the retained [verification result](runs/WP-L4-lzx-fuzz-20261129/verification.json):

| Measure | Result |
|---|---:|
| Process CPU | 7,987.240 seconds (2.219 CPU-hours) |
| Executions | 24,206 |
| Accepted / refused | 24,169 / 37 |
| Synthetic seeds | 108 |
| Oracle skips / slow units | 0 / 0 |
| `frame-guard` reach | 560 |

The two-hour target floor in WP-L4 is met on this encoder source. The encoder
and decoder source is unchanged from the tested commit to the local branch;
`CabRewriteEngine` and `ArchiveProvider` have since changed. The full
WP-L4 package still needs its other conditions, and G-WRITE requires the
complete current-candidate CAB write family campaign and reach floors.
