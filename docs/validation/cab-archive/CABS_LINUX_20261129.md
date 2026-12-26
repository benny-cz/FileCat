# CAB signature portable lane on Linux

The registered `WP-S1` Linux selection passed from the exact Git archive of
commit `50888a72855f37cf8274552ff63c9c54688d9ad4` (tree
`d6619bd6728112141fa28689df6e0f281cbf7199`). The source packet SHA-256
was `a2c734d3aa108d201cc921f9aeb2e69472da96634e30d7c95d7ffaf22aeb3ab5`;
the committed case-inventory SHA-256 was
`34d5749bdeea2c164ace6638643f81cc5721d9bbc181304ea7405c211744b007`.
`check-test-run.py` accepted the original TRX, assemblies, inventory and
source packet. The retained [receipt](runs/WP-S1-linux-x64-508-20261129/receipt.json)
has SHA-256 `ba3ccc39faa69df4993812a4c51da18d37d2c1c2ccab024481782895ce686a8f`.

Core passed four portable cases with four Windows-only skips. App passed its
one trust-wiring case. The TRX files are in the linked run directory. This
completes the Linux selection missing from the earlier WP-S1 platform record;
the Windows trust states, fault, campaign and review gate conditions are
tracked separately.
