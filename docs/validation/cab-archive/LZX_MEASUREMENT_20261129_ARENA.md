# LZX arena measurement, 29 November 2026

This measurement binds the first `CODECS.md` §5.10 tuple to the encoder source
at `4b2c67311` on the local `codex/cab-archive` branch. The subsequent
`80458efaf` commit changes native job tests only. The frozen six-item corpus is
recorded in [CORPUS.json](CORPUS.json). The benchmark was built with .NET SDK
10.0.101. Its DLL SHA-256 is
`95a1b2a824203269497633a67c9fb5e0efc5ac5de32f50e67af5ea3377aab86a`;
the `FileCat.Archives.Writing.dll` copied beside it has SHA-256
`d0db6a1c9d5c7331dbca4b01f5c16cd0bdfd9a7c30eac1ca0b8481d483897155`.

The exact-source run produced 28 [size reports](runs/WP-L5-arena-20261129/size)
and eight [synthetic speed reports](runs/WP-L5-arena-20261129/synthetic).
The [gate receipt](runs/WP-L5-arena-20261129/gates.json), SHA-256
`cc71a59cbe922db87321be96525984c136ed61e20244889a6b63262f8accfb90`,
reports all five numerical checks true. Maximum payload ratios against the
pinned `makecab` reference over windows 15 through 21 are 0.99714 for Best
solid, 0.99644 for Best per-file sums and 1.00092 for Normal solid. The
window-21 solid corpus took 33.9375 processor seconds at Best (0.93157
s/MiB) and 16.84375 seconds at Normal (0.46235 s/MiB). The slowest measured
per-file rate was 1.44531 s/MiB. Maximum idle interval was 0.346041 seconds;
peak working set was 132,206,592 bytes. The
[memory and encoder test log](runs/WP-L5-arena-20261129/memory-and-encoder-tests.log)
counts 79,414,465 bytes of retained arrays, below the 80 MiB bound.

The [Windows receipt](runs/WP-L5-arena-20261129/windows-extractors.json)
records 392/392 successful extractions with `expand`, `extrac32`, Explorer's
CAB handler and 7-Zip. The
[Ubuntu receipt](runs/WP-L5-arena-20261129/ubuntu-bsdtar.json) records 98/98
successful extractions with bsdtar 3.7.2/libarchive 3.7.2. Each output was
compared by length and SHA-256 with the frozen corpus. The packet used on
Ubuntu is retained locally as `{repo}\.tmp\cab-lzx-4b2c-packet.tar`,
SHA-256 `4d00b3e84681707529d6af9c34158abd460258438b6f682da3a430ae9d8ddac9`.

The result is provisional. `CabLzxEncoder.Encode` still allocates temporary
arrays and objects, contrary to `CODECS.md` §5.11. The retained-array test does
not count those transient allocations. The final encoder must satisfy this
architecture rule, then repeat the gates and platform qualification on the
final candidate before WP-L5 or any G-LZX condition is marked Passed.
