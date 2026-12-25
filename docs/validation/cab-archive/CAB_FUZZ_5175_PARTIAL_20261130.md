# CAB candidate 5175 partial fuzz seals

Four runs on the authorized Ubuntu x64 machine completed naturally against
candidate `5175ee12762a1aebce0d70a70c4d953827612a05`. The guest sealed each
run with its short-run, canary and replay proof. The sealed transports are kept
locally in this isolated worktree under `.tmp/storage-evidence/ubuntu/`. The
committed `verify_fuzz_candidate_transport.py` independently accepted each
transport, including its sidecar SHA-256, image and candidate binding, terminal
CPU usage, seed inventory, production-method reach and absence of crashes.

| Target and run | CPU seconds | Executions | Transport SHA-256 | Retained verification |
|---|---:|---:|---|---|
| `cab-host-reader-long-5175-1` | 24,371.179 | 292,012,940 | `9e067b48ec8144bdaa9f32c65ed90c73dbf641a6379a6f4244d9cfef85ea5c50` | [result](runs/WP-FUZZ-5175-partial-20261130/cab-host-reader-long-5175-1-verification.json), [sidecar](runs/WP-FUZZ-5175-partial-20261130/cab-host-reader-long-5175-1-transport.tar.json) |
| `cfb-msi-long-5175-1` | 19,115.818 | 131,294,572 | `85d390d38991c2ae1bc58c18d9fcc876f80110e56f6d55efa073bdfded0cdbd3` | [result](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-1-verification.json), [sidecar](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-1-transport.tar.json) |
| `cfb-msi-long-5175-2` | 19,769.252 | 139,975,626 | `82327a5dc5f3053d1ac2589748da860eaa717bb04271af6d0a087066c60abb0b` | [result](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-2-verification.json), [sidecar](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-2-transport.tar.json) |
| `cab-set-long-5175-1` | 19,606.112 | 41,534,349 | `663ad583778da9f2807ca409b7b42133559cd4b4badd974121e3cf9c6643c9b7` | [result](runs/WP-FUZZ-5175-partial-20261130/cab-set-long-5175-1-verification.json), [sidecar](runs/WP-FUZZ-5175-partial-20261130/cab-set-long-5175-1-transport.tar.json) |

All four runs report zero oracle skips and zero slow units. The read family's
`set-split-joined` reach is 34,005. The embedded runs record more than 1,000
reaches each for `host-resource`, `host-overlay`, `host-stream` and
`host-external`. These are contributions to their families, not complete
campaign seals. The second `cab-host-reader` run failed to earn its requested
clean CPU floor and was **not** sealed or counted; a replacement is running.

The additional `verify_fuzz_seed_parity.py` check compared each sealed image's
seed folder byte for byte with the source-generated 5175 seed archive. All four
matched, with five seeds each: [cab-set](runs/WP-FUZZ-5175-partial-20261130/cab-set-long-5175-1-seed-parity.json),
[host reader](runs/WP-FUZZ-5175-partial-20261130/cab-host-reader-long-5175-1-seed-parity.json),
and [CFB/MSI run 1](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-1-seed-parity.json)
and [run 2](runs/WP-FUZZ-5175-partial-20261130/cfb-msi-long-5175-2-seed-parity.json).
The read seed archive SHA-256 is
`8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`;
the embedded seed archive SHA-256 is
`7bc3524cf1434e99ecc0b5f276ea68f71b458c4230762a43b5eff829940d92e7`.
Both archives remain local to the isolated worktree.

The later `cab-host-reader-long-5175-2` ended with a
[retained timeout finding](CAB_FUZZ_HOST_READER_TIMEOUT_20261130.md) and is not
one of the clean seals above. The validation runner had used a 2-second input
limit for that target, although `TESTS.md` §6.3 requires 10 seconds. The saved
input did not reproduce a stall in eleven replays. The runner timeout classes
are corrected at `c97ec6508`; clean replacements and review of the already
started runs are still required. The four clean runs above remain retained
evidence, not a completed campaign gate.

From candidate 5175 to the current branch, the changed production source files
are `FileListControl.cs`, `GitStatusReader.cs` and `CabLzxEncoder.cs`. None is
the reader or embedded parser exercised by these four targets. Full G-READ
and G-EMB qualification still requires every target's floor, each family's
24 CPU-hour floor and reach counters, candidate equivalence and the remaining
platform corpus and review conditions.
