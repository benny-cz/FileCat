# Pinned LZX measurement, 29 November 2026

The owner selected the six pinned corpus items in `CORPUS.json`, including the
`win-x64` ReadyToRun C3 binary. The unsuccessful `win-x86` rebuild is recorded as
the null contingency in that record. The benchmark used the first tuple of
`CODECS.md` §5.10: four frames per unit, 16 units per block, 32 cached matches
per position, depths 48/1,024 and two/four parse passes for Normal/Best.

The numerical checks in [WP-L5-gates.json](runs/WP-L5-gates.json) returned true
for G-LZX-1 through G-LZX-5. The 28 size reports, six corpus speed reports and
eight synthetic speed reports are in [WP-L5-benchmarks](runs/WP-L5-benchmarks).
The verifier compared every speed-run cabinet SHA-256 with the corresponding
size-run cabinet, so the later parser micro-optimization produced identical
cabinet bytes. Maximum payload ratios against the pinned `makecab` reference
were 0.99855 for Best solid, 0.99755 for Best per-file sums and 1.00157 for
Normal solid, over windows 15 through 21.

On the Windows test machine, the window-21 solid corpus took 37.390625 seconds
of processor time at Best (1.02636 s/MiB) and 17.75 seconds at Normal
(0.48723 s/MiB). The maximum per-file time was 1.48698 s/MiB at Best and
0.72450 s/MiB at Normal. These timings include writer setup, input reads,
cabinet writes and completion. The measured maximum idle interval was
0.355403 seconds; peak working set was 195,768,320 bytes, below 192 MiB. The
[memory test](runs/WP-L5-memory-test.log) counted 36,449,977 bytes of arrays
retained by an encoder with 15 pending units, below 80 MiB.

[Windows extractor receipt](runs/WP-L5-windows-extractors.json) records 392/392
successful CAB extractions with `expand`, `extrac32`, Explorer's CAB handler and
7-Zip. [Ubuntu bsdtar receipt](runs/WP-L5-ubuntu-bsdtar.json) records 98/98
successful CAB extractions with libarchive 3.7.2. The Windows libarchive 3.8.9
binary failed on one of those 98 cabinets; `SOURCES.md` records the exact case
and upstream issue. Each receipt checked extracted lengths and SHA-256 hashes
against the frozen six-item corpus. The CAB packet used for the Ubuntu check is
retained locally as `.tmp/lzx-cabinets.tar`; its SHA-256 is
`a231c6367ca3892f6dfa7174095e2382ca36e3c633b52bb3d7a0fa77142457d8`.

This measurement does not finish WP-L5. The encoder still allocates temporary
arrays during `Encode` and parses each frame independently. `CODECS.md` §§5.5
and 5.11 require unit-level parsing and constructor allocation of all arrays;
the current memory test counts retained arrays but not transient arrays.
After this measurement, the frame guard was corrected to keep the full block's
codes when emitting a prefix. `CabLzxEncoderTests.Frame_guard_keeps_the_full_block_codes_for_the_prefix`
exercises that path and its strict-catalog output. Because the encoder changed,
the numerical gate reports above apply to the measured revision only and must
be repeated on the final candidate. The remaining architecture and
cross-platform qualification must be resolved before the package or stage-3
gate is marked Passed in `IMPLEMENTATION_STATUS.md`.
