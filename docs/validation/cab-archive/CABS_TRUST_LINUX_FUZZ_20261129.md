# CAB trust-answer Linux fuzz floor

The `cab-trust-answer-long-c5` target finished naturally on the authorized
Ubuntu x64 runner against candidate commit
`1c7adc8ccc79045ee1ec4794b99514f616ab49ca`. Its candidate-bound harness
packet SHA-256 is
`3c6a68cdb317888d5302977cc2586fa12f3664438bc9c2126089f9df1d4fc4de`.
The guest sealer accepted the terminal clean run, `digest-canary-c5`,
`digest-replay-c5` and `cab-trust-answer-short-c5`. The sealed transport is
held locally at
`.tmp/storage-evidence/ubuntu/cab-fuzz-1c7-cab-trust-answer-long-c5-evidence.tar.gz`
in this isolated worktree. Its
[sidecar](runs/WP-S1-trust-fuzz-20261129/transport.tar.json) records
5,985,892 bytes and SHA-256
`d5cd69901280c4066113b3e4fe064383bc8341930424ca4de238e209280c58da`.

The committed `verify_fuzz_candidate_transport.py` independently accepted
the packet and produced the retained
[verification result](runs/WP-S1-trust-fuzz-20261129/verification.json):

| Measure | Result |
|---|---:|
| Process CPU | 8,522.706 seconds (2.367 CPU-hours) |
| Executions | 137,712,937 |
| Accepted / refused | 4,836,303 / 132,876,634 |
| Synthetic seeds / production methods | 26 / 14 |
| Oracle skips / slow units | 0 / 0 |

The two-hour Linux target floor in `CABS-fuzz` is met. The `SignatureTrustAnswer`
and `CabInspector` production source reached by this target is unchanged from
the tested commit to the local branch. The final corpus replays on macOS and
Windows, the candidate input-equivalence record, and the independent WP-S1
review remain before G-SIG (c) and G-SIG as a whole can pass.

**30 November seed-inventory correction.** The [retained parity result](runs/WP-S1-trust-fuzz-20261129/seed-parity.json), SHA-256 `e7ef790f1abdaaab450dc93a5f4b4dcd367651f779d2b2365cf297cad93bc55e`, records that the sealed image contains 26
`cab-trust-answer` `.bin` seeds, while `CabSignatureTargets.Seeds()` at the
recorded candidate includes 27. Comparing the image's seeds byte by byte with
the retained Windows structured-lane seed archive found 26 identical files
and the missing `short-file-id.bin`. The current Ubuntu candidate-5175 image
contains all 27 and matches the Windows archive byte for byte. The transport
verifier correctly proves that this run exercised every seed *in its image*,
but that image does not represent the full source-generated inventory.
Accordingly this seal remains valid evidence for its recorded 26-seed run; it
does **not** close the current G-SIG (c) target floor. A new Linux run using
the 27-seed image and subsequent final-corpus replays are required.

The [current replacement run](CABS_TRUST_LINUX_FUZZ_CURRENT_20261130.md)
subsequently passed the Linux target floor with all 27 seeds. Final-corpus
replays remain open.
