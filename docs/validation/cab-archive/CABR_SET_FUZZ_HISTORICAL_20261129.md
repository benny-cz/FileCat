# Historical Ubuntu CAB set fuzz evidence

The `cab-set-long-c4-2` lane completed on the authorized Ubuntu x64 VM against source commit `bcbfaba4fbf4c56ded5db8c152deedf91f40723a`. Its harness packet SHA-256 is `aaac85a3d70eb5d5b69df9da82395874e09f5d5a295b2120e655fb637c35c9aa`. The image identifier is `cab-fuzz-bcbf`.

The historical candidate's `seal_fuzz_candidate_guest.py` sealed the run with canary `digest-canary-c4`, replay `digest-replay-c4`, and short run `cab-set-short-c4` at a 14,400 CPU-second minimum. The resulting transport is held locally at `.tmp/storage-evidence/ubuntu/cab-fuzz-bcbf-cab-set-long-c4-2-evidence.tar.gz` in this isolated worktree. It is 92,883,940 bytes with SHA-256 `aa9ec8e32ba5261a8768000a3747aea987e072cef1de78cffe211d0bcb88d31e`. The sibling `.tar.json` sidecar is retained there. The historical verifier from that source revision accepted the transport and reported:

| Measure | Result |
| --- | ---: |
| Process CPU | 20,591.585 seconds |
| Executions | 92,504,856 |
| Accepted / refused | 29.1 million / 63.4 million |
| Oracle skips | 0 |
| Seed count | 5 |
| Slow units | 0 |
| `set-split-joined` reach | 111,313 |

This is evidence for the historical `cab-set` target only. The current verifier has additional required instrumented types, so this transport does not establish the current candidate's G-READ (a) campaign. That gate still needs its full 24 CPU-hour family floor, target floors, reach conditions and current candidate seal.
