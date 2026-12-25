# Source-074 Apple Silicon measurements and CAB interop

Source commit `074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, and the Windows-created
source packet with SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`
were used for the macOS arm64 runs. The packet's Git line-ending treatment was
reproduced with `core.autocrlf=true` for sealed receipt checking, as explained
in [the Mac full-suite record](CABW10_SOURCE074_MAC_SUITES_20261201.md).

| Lane | Result | Receipt SHA-256 | Original TRX SHA-256 |
|---|---:|---|---|
| Scale, `FILECAT_ARCHIVE_SCALE=1` | 13 passed, 0 failed | [Receipt](runs/WP-W10-scale-osx-arm64-074.json), `68001e8bc7381f99b2868280bc30054ce85e1d3cac521c585787fda22c0b2a9d` | `6f2b95978df326aebc7b0470c5af3b4514731df76198e979b17b45f39031751a` |
| Budgets, six-item pinned corpus | 20 passed, 0 failed | [Receipt](runs/WP-W10-budgets-osx-arm64-074.json), `0da649ef17295ecb0edc27904d725e5259c90bc2b65d4ddf49672c48efd3ddb8` | `357b0695a976d82c3e9df4438b513ea7ced9c2a18cd01274719abaac9cede16e` |

The first scale run also passed 13/13, but its runner filter lacked the
parentheses in the registered selection. It is not used as a receipt. A fresh
second run used the exact inventory filter and was accepted by
`check-test-run.py`; its runner script has SHA-256
`3c77090a58b32ffd5917e9bbf2a498471bb864c73c844ea05b709b1a7a489a16`.
The budgets run used the registered filter on its first attempt. Both receipts
bind the original TRXs, test assembly, source packet, inventory, commit and
tree.

The [Mac writer report](runs/WP-W10-interop-074/macos-write.json), SHA-256
`83e19f11702e9134a6b026e2b4014f72defc595178584912263fe6509180a59e`,
records 43/43 cabinets and 79/79 extractor cells passed. Its two large W-18
cases passed locally; their cabinet sizes were 2,147,483,615 and 148,174,799
bytes. The remaining 41 cabinets and 308 expected members were packaged for
cross extraction. The compressed transfer had SHA-256
`d9cea5511918e49ceb504dd9233b13eb1b338fe7a9f573e8235859b34f990cef`.
The [transfer verifier](runs/WP-W10-interop-074/macos-transfer-verification.json)
checked each cabinet and member hash against the original report before
unpacking. The packer and verifier scripts had SHA-256
`986b93e034dd7120da2093c290546f747907d275d8deffbbd1d4b6233c5c521a`
and `10319ae31f555914449529ecf8a0f4d2ec034eec32a468cdb5f9a1521b0f7d3e`.

Windows extracted the Mac cabinets with the source-074 `CabInterop` assembly
(SHA-256 `e4edc4a6bd586c2ab0a2d591d5705d6206e43c115ce4ca86e56a7354f70954e8`)
and pinned bsdtar 3.8.11 (SHA-256
`c94142e5f02024d5ca65cb6f7eebc6be8e609be1ff1b6152c50f45e89fc50a46`).
The [cross-extraction report](runs/WP-W10-interop-074/windows-cross-macos.json),
SHA-256 `647f3f3346b7f183beb15a8ab0bf099a864a01a3cd4fad7f898f22ef06562d70`,
records 41/41 cabinets and 199/199 extraction cells passed, with six expected
tool differences and no failed cells. The script was SHA-256
`e66512a6e0f93ec4ab0068874ca73fbe960c0bf38e80eb07e4438f835b8c7ba4`.

This establishes the Mac scale, budget and writer contributions to G-WRITE at
source 074. The three-platform comparison, Windows and Linux source-074
measurements, and independent review remain separate qualification work.
