# Source-913 CAB reader and set fuzz seals

The authorized Ubuntu `linux-x64` VM completed `cab-reader-long-913-1b` and
`cab-set-long-913-1` against candidate
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Their raw transports remain
in this isolated worktree's ignored `.tmp/storage-evidence/ubuntu/` store.

| Target | CPU seconds | Executions | Transport bytes | Transport SHA-256 | Required reach |
|---|---:|---:|---:|---|---:|
| `cab-reader` | 14,415.511 | 1,183,857 | 131,161,017 | `38ea0ac322c52d1c23dea8a2bfa342a68fa0cd30ab737f583d67e37e6e599060` | `folder-cache`: 2,168 |
| `cab-set` | 9,794.566 | 42,842,702 | 14,149,950 | `6d52d47b6dd0a7762f3489aaae7cd85371bd1cf8226f42044af8ed6a2420a400` | `set-split-joined`: 24,401 |

The [retained records](runs/G-READ-reader-set-fuzz-913-20261201/) include each
transport's sidecar, independent verification and seed parity result. The
verifier checked the source packet, instrumented image, terminal clean run,
canary, replay, short qualification, production methods and two-hour target
floor. Both runs had zero crash or slow artifacts and zero oracle skips. The
seed parity checks matched all 17 reader and five set seeds byte for byte with
the independently built [Windows read seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz)
(SHA-256 `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`).

These two target floors are met at source 913. The read family's 24 CPU-hour
floor, its other target floors and reach, final corpus replay, current-candidate
input-equivalence review and independent implementation review remain open;
G-READ (a) remains Planned.
