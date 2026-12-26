# Source-074 Linux full suites

All four Ubuntu x64 full suites passed from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`. The pinned source packet
has SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The original TRXs, logs, environment and success marker are retained in a
local scratch packet, SHA-256
`9158fca3e8025c5245322007c99641881fbb826c3c16f1237f21be896d1fc1a1`.
The direct suite script has SHA-256
`a590142ee5403a097d1bc2d2315d9cd2be9bb1795f895ffd25d7f07263e06f6e`.

| Suite | Passed | Skipped | Failed | Original TRX SHA-256 |
|---|---:|---:|---:|---|
| Core | 12,782 | 588 | 0 | `93a9ca9cd9b8137d7b4a3ffa9080afad6035f54b996994a48bbd1f0a97e40b2b` |
| App | 3,846 | 470 | 0 | `c9e61743261403e3de123ccfc7e345d3293351ce2cc3dc07b9e2b8debfc3e1a4` |
| Remote | 2,746 | 74 | 0 | `4bb5be1b534a666bc251b9ec0fc8bafcbdb09508c97e790fe7948b79c711817d` |
| Rendering | 990 | 10 | 0 | `0a2efc3ec6ced117168719525fa086e47df08ced99c267a08856a9ebd21ae7c8` |

The [inventory-checked receipt](runs/WP-W10-suites-linux-x64-074/receipt.json),
SHA-256 `16d95dece46a5120d00ae370269830f7f9ce3dd94c9767adc54b9b9dce2abb98`,
binds all full selections, exact test assemblies, original TRX hashes, required
case outcomes, inventory, source packet, commit and tree. The direct script's
results were wrapped after completion for `check-test-run.py`; the
[wrapper provenance](runs/WP-W10-suites-linux-x64-074/provenance.json),
SHA-256 `504a6a110fec839e0cf695f388a33e63256fa5ca3112557dbd65373ad1325f2e`,
names the original logs and assembly hashes. The wrapper script has SHA-256
`c70de906f838ba7aff2d559ea6afe3dc1d345ec45fb63fdcde18ce5bcb7a1509`.
Its [invocation](runs/WP-W10-suites-linux-x64-074/machine.txt) and
[derived summary](runs/WP-W10-suites-linux-x64-074/summary.json) are retained.
The checker parsed every original TRX result and compared it with the
registered cases; the wrapper did not change TRX bytes.

The source packet was made by Git for Windows with `core.autocrlf=true`.
The checker used that setting on Ubuntu for exact source-packet comparison,
consistent with the [Apple Silicon check](CABW10_SOURCE074_MAC_SUITES_20261201.md).

This establishes the Linux full-suite component on this source. Windows full
suites, Linux scale and budget selections, fuzz conditions and independent
review remain separate qualification work.
