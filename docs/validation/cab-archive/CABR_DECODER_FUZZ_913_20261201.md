# Source-913 CAB decoder fuzz seals

The authorized Ubuntu `linux-x64` VM completed `cab-mszip-decoder-long-913-1`
and `cab-lzx-decoder-long-913-1` against candidate
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The raw transports remain
in the isolated worktree's ignored `.tmp/storage-evidence/ubuntu/` store.

| Target | CPU seconds | Executions | Transport bytes | Transport SHA-256 | Required reach |
|---|---:|---:|---:|---|---:|
| `cab-mszip-decoder` | 9,652.143 | 8,269,077 | 15,773,973 | `659a6dd2902552965438244302d20822027481920c851b010ec27eb086fc7508` | `mszip-history`: 18,832 |
| `cab-lzx-decoder` | 9,884.881 | 820,534 | 33,152,815 | `cae95327b9a359e6478ead3e7c3819c77c26bf56b917aa86085ae4af8cab761a` | No target-specific counter |

The retained [MSZIP records](runs/G-READ-mszip-fuzz-913-20261201/) and
[LZX records](runs/G-READ-lzx-decoder-fuzz-913-20261201/) include each
transport's sidecar, independent verification and seed parity result.
`verify_fuzz_candidate_transport.py` reopened the raw transports and checked
the source packet, instrumented image, terminal clean runs, canary, replay,
short qualification and production methods. Both exceeded the two-hour target
floor with zero crash or slow artifacts and zero skipped oracles. The seed
parity checks matched all three MSZIP and eight LZX source seeds byte for byte
with the independently built [Windows read seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz)
(SHA-256 `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`).

These are source-913 target floors. The read family's 24 CPU-hour floor,
the other four target floors and reach, final corpus replay, current-candidate
input-equivalence review and independent implementation review remain open;
G-READ (a) stays Planned.
