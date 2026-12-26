# Source-074 three-platform CAB writer comparison

Matrix W used the same source commit,
`074977cb97318c2879c212808c5a885a37be3ecd`, on Windows x64, Linux x64
and macOS arm64. The [comparison report](runs/WP-W10-interop-074/comparison.json),
SHA-256 `e861b6b20cdc44cd45b9fee7580e8285bbf04d28c6e956fe7ae60301a0d28709`,
passed all 43 cabinet recipes per writer and bound both 41-cabinet Windows
cross-extraction reports to their originating writer bytes.

| Source | Writer report SHA-256 | Local extraction | Windows cross extraction |
|---|---|---:|---:|
| Windows x64 | [Report](runs/WP-W10-interop-074/windows-write.json), `50db637cb3ad798d76eac4b7d1fb3326fec34edef523acd22cd13d2ed89efd4d` | 43/43 cabinets, 209 passed cells, six expected differences, zero failed | Writer ran on Windows |
| Linux x64 | [Report](runs/WP-W10-interop-074/linux-write.json), `d6798f1e8e831e1b8d425bdeba6ebf27db5586531a4f8b85628c1e4d115f58e4` | 43/43 cabinets, 79 passed cells, three expected differences, zero failed | 41/41 cabinets, 199 passed cells, six expected differences, zero failed |
| macOS arm64 | [Report](runs/WP-W10-interop-074/macos-write.json), `83e19f11702e9134a6b026e2b4014f72defc595178584912263fe6509180a59e` | 43/43 cabinets, 79 passed cells, three expected differences, zero failed | 41/41 cabinets, 199 passed cells, six expected differences, zero failed |

The comparison produced 129 writer rows: 111 identical-byte comparisons,
15 MSZIP table-and-member comparisons, and three platform-specific attribute
comparisons, all accepted by the matrix rules. The two W-18 cabinets passed
on each writer's own machine; cross extraction used the other 41 cabinets.
The comparison checked five source-bound reports with no failed cabinet or
extractor cell. The [Linux transfer and Windows extraction](CABW10_SOURCE074_LINUX_INTEROP_20261201.md)
and [Mac transfer and Windows extraction](CABW10_SOURCE074_MAC_MEASUREMENTS_INTEROP_20261201.md)
records retain the packet and tool hashes.

The source-074 `CabInterop` assembly SHA-256 was
`e4edc4a6bd586c2ab0a2d591d5705d6206e43c115ce4ca86e56a7354f70954e8`.
The Windows writer and three-platform comparison runner scripts have SHA-256
`b80a7982058e5054629a79b0713680b3e43913dc06493786bf1803783e53ff2f`
and `37027a43e96c0b5cb7f4f21cf6e75d4ec2566a7677e278712131507723ff8c18`.
The original Windows writer report and generated cabinets remain in local
scratch; the report copied here has the identical hash.

This passes G-WRITE (b) at source 074. Other G-WRITE conditions remain in the
status ledger.
