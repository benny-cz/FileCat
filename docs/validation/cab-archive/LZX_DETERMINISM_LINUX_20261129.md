# LZX encoder determinism on Ubuntu

The `linux-x64` test machine ran `CabLzxEncoderTests` from the Git archive of
commit `ff598e80fcdb1165441a36f9c04e0fc18a649060` with .NET SDK 10.0.101.
The source packet SHA-256 was
`0f27fe2a1a18d41bfe66fb6e938cb0aac0934f3de80107d1daaaf004640f373c`.
`FILECAT_CAB_CORPUS_DIR` pointed at the independent copy of the six frozen
corpus files. The determinism test checked each file's length and SHA-256
against `CORPUS.json` before encoding.

The retained [TRX](runs/WP-L4-determinism-linux-20261129/cab-lzx-linux-ff598.trx)
has SHA-256 `e56f2b5fd50a29bbacf1739d062a0d490ca5b73673f778cbe157aefdbe87cf99`.
It records 44 passed, zero failed or skipped, in 11 minutes 9 seconds. The
Core test assembly SHA-256 was
`2c3fddbfcd59ca2a50b349315d49a4e89fc40f06c36a0d023e502271a129c527`.
`Output_is_identical_across_runs_and_platforms` passed the built-in and
six-item corpus payload pins at windows 15–21 and levels 2–3, with two encodes
per configuration.

Together with the Windows and macOS pinned runs, the three-platform
determinism part of WP-L4 is covered. The clean two CPU-hour
`cab-lzx-roundtrip` campaign and the remaining WP-L4 qualification remain.
