# Current-source LZX size and extractor gates

The frozen six-item corpus was measured on Windows x64 at source commit
`4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. No production LZX or
benchmark source changed between that commit and this evidence commit. The
corpus record SHA-256 is
`91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`.
The benchmark DLL SHA-256 is
`bddec4460249f44be527d6afcef7689c9a52cbb904520f494c10a54e23257b9f`;
its Writing DLL SHA-256 is
`1491f47fc149bc700bdae58d10bfc020830af0f8bc4df8ae5655cb3b3b19020b`.

All [28 size reports](runs/WP-L5-current-c760-20261201/size/) are retained.
The 98 generated cabinets remain in the local packet
`{repo}\.tmp\cab-lzx-current-c760-packet.tar`, SHA-256
`98405063c20993b31bdc42f5640138b7f8bb25079cdc1bf76d65409c411d6e42`.
The [verification receipt](runs/WP-L5-current-c760-20261201/size-extractor-verification.json)
(SHA-256 `be216937f8484885ca0edf708824e3420e50c8008500235001bda9609dd1455e`)
rehashed every cabinet in that packet, matched each to its report and to the
two extractor receipts, and checked all 28 cases against the pinned `makecab`
and `cabinet.dll` references.

| Condition | Current-source result | Maximum FileCat/reference payload ratio |
|---|---|---:|
| G-LZX-1, Best solid payload | Passed | 0.99713954 |
| G-LZX-2, Best per-file payload sum | Passed | 0.99643861 |
| Normal solid size component of G-LZX-5 | Passed | 1.00091784 against the 1.05 limit |

The [Windows extractor receipt](runs/WP-L5-current-c760-20261201/windows-extractors.json)
(SHA-256 `14d896ca4b58393b6b33dd43d8bee50344f7739eafd9ed94f54e7aa694df9c3a`)
records **392/392** byte-identical extractions by `expand`, `extrac32`,
Explorer's CAB handler and 7-Zip. The [Ubuntu receipt](runs/WP-L5-current-c760-20261201/ubuntu-bsdtar.json)
(SHA-256 `d0fc81fe6da050f0990d6c1218eb5434165f1e3070c32b071efe7d5d02496ce8`)
records **98/98** byte-identical extractions by `bsdtar` 3.7.2/libarchive
3.7.2. Each output matched the frozen corpus length and SHA-256; G-LZX-3
passes. Windows' bundled `bsdtar` 3.8.9 is excluded under the separately
recorded W-04 regression.

The [current-source retained-memory measurement](LZX_CURRENT_SOURCE_MEMORY_20261201.md)
also passed. G-LZX-4 and G-LZX-5 still need the separate speed and synthetic
matrix, its process peaks, and the complete gate receipt; they remain Planned.
