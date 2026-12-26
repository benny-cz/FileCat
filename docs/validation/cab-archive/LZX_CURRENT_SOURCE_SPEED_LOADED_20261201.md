# Current-source LZX speed run under validation load

The six-item LZX benchmark completed on Windows x64 on 1 December 2026 using
production and benchmark source commit
`4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. No production LZX or
benchmark source changed between that commit and this evidence commit. The
corpus record SHA-256 was
`91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`,
the benchmark DLL SHA-256 was
`bddec4460249f44be527d6afcef7689c9a52cbb904520f494c10a54e23257b9f`,
and the Writing DLL SHA-256 was
`1491f47fc149bc700bdae58d10bfc020830af0f8bc4df8ae5655cb3b3b19020b`.

The [six speed reports](runs/WP-L5-current-c760-20261201/speed-loaded/)
and [eight synthetic reports](runs/WP-L5-current-c760-20261201/synthetic-loaded/)
are retained with a [report-hash manifest](runs/WP-L5-current-c760-20261201/loaded-report-manifest.json),
SHA-256 `a9f01aa5ba5793e2834516345bbfa6558a3425263c33a93a3ecb4b2bc56eeb15`.
The [gate receipt](runs/WP-L5-current-c760-20261201/gates-loaded.json),
SHA-256 `699ccc55ab6aeceffa56ad3fd73aa5b4d940af38e7c11d01e357b0d833d61ef2`,
matched every speed cabinet to the independently retained 28-case size matrix,
checked the synthetic inputs and pinned references, and combined those results
with the Windows and Ubuntu extractor receipts and the retained-memory test.

| Condition | Measured processor time | Limit | Loaded-run result |
|---|---:|---:|---|
| G-LZX-4 Best window-21 solid | 88.359375 seconds; 2.42543 s/MiB | 2 s/MiB | Over |
| G-LZX-4 worst per-file or synthetic input | 3.625 s/MiB, C1 at window 21 | 3 s/MiB | Over |
| G-LZX-5 Normal window-21 solid | 41.625 seconds; 1.14259 s/MiB | 0.5 s/MiB | Over |
| G-LZX-5 worst per-file or synthetic input | 1.90783 s/MiB, C2 at window 21 | 1.5 s/MiB | Over |

The largest measured working set was 132,042,752 bytes against the 192 MiB
bound, the longest idle gap was 1.331427 seconds against the 30-second bound,
and retained arrays were 83,000,436 bytes against the 83,886,080-byte bound.
The size and extractor gates G-LZX-1–3 remain passed. The complete receipt
reports **G-LZX-4 and G-LZX-5 false** for this run.

This run overlapped the Ubuntu VMware fuzz campaign and multiple Windows fuzz
and structured validation jobs. Processor time may be affected by their cache,
memory and scheduling load; this observation does not establish that the
encoder itself exceeds the limits when the host is quiet. A [same-host source
control](LZX_SPEED_SOURCE_CONTROL_20261201.md) found similar Normal solid
processor times with source 105 and the current source. A small isolated
match-finder prototype produced identical cabinet bytes and no speed gain, so
it was discarded. A controlled quiet-host run remains required before changing
the production encoder or making the final gate decision. The generated speed
and synthetic cabinets remain under
`{repo}\.tmp\cab-lzx-current-c760-speed` and
`{repo}\.tmp\cab-lzx-current-c760-synthetic`.
