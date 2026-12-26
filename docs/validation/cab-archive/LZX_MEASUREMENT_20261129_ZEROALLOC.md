# LZX final encoder measurement, 29 November 2026

The encoder source at local commit `eeb246fc3` uses the first `CODECS.md` §5.10
tuple and has constructor-owned workspaces. `Encode` allocated zero bytes after
warmup in the ordinary, frame-guard and cost-split tests. The Windows Release
encoder suite passed 43/43 at test commit `b0db5ba0a`; its
[TRX](runs/WP-L5-zeroalloc-20261129/encoder-tests.trx) and
[memory log](runs/WP-L5-zeroalloc-20261129/memory-and-encoder-tests.log) record
83,000,436 retained array bytes against the 83,886,080-byte bound.

The .NET 10.0.101 benchmark DLL SHA-256 is
`33a8d0751173442adfffe3ed19071c2842c9eef6cc22c6b28e2c7c32b4c5304a`;
the `FileCat.Archives.Writing.dll` beside it is
`2141d3abbdbcc126d6aa161013fb240acdee0fc4a433a4ddd277c94f6291eff0`.
The [28 pinned size reports](runs/WP-L5-zeroalloc-20261129/size) and
[eight synthetic speed reports](runs/WP-L5-zeroalloc-20261129/synthetic)
use the frozen six-item [corpus](CORPUS.json). All 98 generated cabinets have
the same SHA-256 values as the earlier `4b2c67311` arena run; this was checked
cabinet by cabinet, not inferred from payload totals.

The [gate receipt](runs/WP-L5-zeroalloc-20261129/gates.json), SHA-256
`d610d99ccdddff8170869b41908c7bda087fbce0537d7a41cab1cd148c87e873`,
reports G-LZX-1 through G-LZX-5 true. The maximum payload ratios against the
pinned `makecab` reference are 0.99714 for Best solid, 0.99644 for Best
per-file sums, and 1.00092 for Normal solid. At window 21 the solid corpus took
33.53125 processor seconds at Best (0.92042 s/MiB) and 16.203125 seconds at
Normal (0.44477 s/MiB). The slowest per-input rates were 1.53125 s/MiB at Best
and 0.74864 s/MiB at Normal. Peak working set was 132,366,336 bytes; the
largest observed idle interval in the 28 size cases was 0.387761 seconds.

The [Windows extractor receipt](runs/WP-L5-zeroalloc-20261129/windows-extractors.json)
records 392/392 successful extractions by `expand`, `extrac32`, Explorer's CAB
handler and 7-Zip. The [Ubuntu receipt](runs/WP-L5-zeroalloc-20261129/ubuntu-bsdtar.json)
records 98/98 successful extractions by bsdtar 3.7.2/libarchive 3.7.2. Every
extracted file was compared with the corpus length and SHA-256. The packet
remains local at `{repo}\.tmp\cab-lzx-eeb-packet.tar`, SHA-256
`7d8643e70f5681f6d796a86f032ea2fec98564dc765d6b4dd1b71ea321b43785`.

The [pinned Windows determinism run](runs/WP-L5-zeroalloc-20261129/determinism-win-x64.trx),
SHA-256 `fd4d96460e3783c223e190bef0802b33f7f99dd9a5d0f76c90c1c7cf567b077e`,
passed after 10 minutes 32 seconds. It encoded each of seven built-in inputs
and each of the six pinned corpus files twice at every window and level,
comparing the concatenated payload SHA-256 against the tables in
`CabLzxEncoderTests.Determinism.cs`.

The numerical gates and extractor conditions pass for this source. WP-L4 and
WP-L5 still require the pinned determinism run on Linux and macOS before their
package rows can be closed. The wider CAB write gate also depends on matrix W,
scale and budget runs, the fuzz floor, and independent review.
