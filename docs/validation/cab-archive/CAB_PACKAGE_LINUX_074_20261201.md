# Source-074 Linux package routes

Ubuntu x64 built a deb and AppImage from clean commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`. The pinned source packet
has SHA-256 `468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The deb has SHA-256
`49fe2ed6017db664a0902341e05105ff2af0b9494f736242f920f7c1c0677cf7`
and SPDX SBOM SHA-256
`e946f2f9485ad5ff923e6cf8b0b8cea415898332429c170c160641b36fc119da`.
The AppImage has SHA-256
`a3ea0d6e8138eb934b2df7ce871ff3550888995141b8505bb06d90607be27760`
and SPDX SBOM SHA-256
`d430e6eb74a67487488d6afcb1be440a9e81d721d6288c40ad84548b25be35d3`.

The deb installed under `/opt/filecat`; the installed worker SHA-256 was
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`.
The App test assembly SHA-256 was
`24832ed62a9b9fd811e4b5ff3d54fba0a026e773f7d2fc21235e8dc33cb5898b`.

| Lane | Result | Original TRX SHA-256 |
|---|---:|---|
| Packaged CAB Pack, Add, Delete and Test through the qualification composition | 13 passed, 0 failed | `3dd41b7e5220b56bbdedb0f3c11584a823614a0fde2a2f5cdbd8f8d501b78c76` |
| Installed deb worker location | 1 passed, 0 failed | `9a20ce17bf98e2a38a93f2fd80b00ac4c1efbcdb0704b016efd0a9e8707dbc3a` |
| Mounted AppImage worker-location refusal | 1 passed, 0 failed | `877c485ffaa99c0cc2f7c72c6651e675593ececc3b97b01cee95fffa735cacd5` |

The [package receipt](runs/WP-W10-package-074/linux-package-route-074.json),
SHA-256 `9053e8852bd975db2ac93c444f1036295e27a1091e2d128c372b1b48e745fd83`,
binds the tested source, package hashes, installed worker, test assembly and
role-redacted TRXs. Its 13-case App selection matches the earlier source-105
package selection. The original logs and TRXs are retained in a local scratch
packet, SHA-256
`d315eecee74a998bf52f130f904f96c3e738e59b75ad29b28e1581e8d5f310d4`.
The package build, route and receipt scripts have SHA-256
`7e089814583cb873bd24c505245c75832f52915b91661c1e3ffc51dd33c86cd6`,
`f6e316355359ad947c6c9a4bb6bb7cda5c3ce7e23f18ccb9e8df06f712b7b01c`
and `152efa8af1bbb9b64baef0dd9c34e799899e8ac0ca7e73d7d6f271510bcf6008`.

This establishes the Linux installed and AppImage package route components at
source 074. The complete G-WRITE and G-REQUAL gates remain separate.
