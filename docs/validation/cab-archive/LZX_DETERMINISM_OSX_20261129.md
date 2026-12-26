# LZX encoder determinism on Apple Silicon

The `osx-arm64` test machine ran `CabLzxEncoderTests` from the Git archive of commit `ff598e80f` using .NET SDK 10.0.101. The copied source packet SHA-256 was `0f27fe2a1a18d41bfe66fb6e938cb0aac0934f3de80107d1daaaf004640f373c`. The six frozen corpus files were copied independently and matched the hashes in `CORPUS.json` before the run. The [retained command](runs/WP-L4-determinism-osx-20261129/run.sh) set `FILECAT_CAB_CORPUS_DIR` to that copy.

The [TRX](runs/WP-L4-determinism-osx-20261129/cab-lzx-mac-ff598.trx) has SHA-256 `b521952014e6bf0926057efcaa4846151be76778cb45aec3a7f600d1cc9944be` and records 44 passed, zero failed or skipped. `Output_is_identical_across_runs_and_platforms` passed its built-in and six-item corpus pins at windows 15–21 and levels 2–3, with two encodes per configuration. The [log](runs/WP-L4-determinism-osx-20261129/encoder-test.log) records a 7 minute 28 second test duration. The Core test assembly SHA-256 was `7c5e0eb82516550677eef72c5a81805001e2d26630f65ab410fe0aaaa9b7cd03`.

WP-L4 still needs the Linux pinned run and the clean two CPU-hour `cab-lzx-roundtrip` campaign. The source commits after `ff598e80f` changed tests, validation helpers and evidence, not the product encoder.
