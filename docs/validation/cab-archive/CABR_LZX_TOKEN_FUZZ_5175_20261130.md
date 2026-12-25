# Historical CAB LZX-token fuzz seal

The `cab-lzx-tokens-long-5175-1` run on the authorized Ubuntu x64 VM finished
cleanly at candidate `5175ee12762a1aebce0d70a70c4d953827612a05`.
`verify_fuzz_candidate_transport.py` independently accepted its existing raw
transport with a 14,400 CPU-second floor: **18,636.229 CPU seconds** (5.177
hours), 39,977,360 executions, seven synthetic seeds, zero artifacts, zero
slow units and zero oracle skips. The five LZX read reach counters were all
above 1,000. The transport is retained locally in the isolated worktree's
ignored `.tmp/storage-evidence/ubuntu/` directory; its SHA-256 is
`c198b1cfb7e1e7cfd44f3e0e5aea1c57c61b397a4ea2e459e266e7a973f51f2e`.

The committed [transport sidecar](runs/WP-R7-lzx-token-fuzz-5175-20261130/transport.tar.json),
[host verification](runs/WP-R7-lzx-token-fuzz-5175-20261130/verification.json)
and [seed-parity verification](runs/WP-R7-lzx-token-fuzz-5175-20261130/seed-parity.json)
bind it to the original candidate and the seven source-generated seeds. The
seed archive SHA-256 is
`8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`.

The CAB LZX decoder, linked `LzxTestStream` and this target's harness code
have not changed since candidate 5175. Other build inputs did change, so reuse
of these hours on the final candidate still requires the exact input-diff and
blob audit plus an independent target call-graph review. `G-READ (a)` remains
Planned until the nine-target family and reach floors, corpus replays and
platform lanes are complete.
