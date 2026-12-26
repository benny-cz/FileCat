# Source-074 Windows portable package route

Windows x64 built an unsigned portable ZIP from clean commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`. The pinned source packet
has SHA-256 `468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The ZIP SHA-256 is
`eeee18228224fcd61a3da0a114ce4c7c22b96bb87422772f14f30fd1fd4f7f76`;
its SPDX SBOM SHA-256 is
`2ffb4b44aaa5ff2921652fe42526497d42297dbb2057b2115104ec512f5f135a`.
The ZIP entry and extracted worker both have SHA-256
`798973d064c4fa4ceafa08c4141e2603f5db3b8d317460869a8c9329a616fea0`.

The packaged worker passed the 13-case CAB Pack, Add, Delete and Test route
selection with no skips or failures. The original TRX SHA-256 is
`70bf4ceb1c12d588b0d83c1c654ca7a6f83101aff3750dccfcf8cb1d6af018c1`;
the test assembly SHA-256 is
`00c1835afd38acbc58a0833a060dd72cea5b781dd93a50316e0cdb9ed6e443e7`.
The [portable receipt](runs/WP-W10-package-074/windows-portable-package-route-074.json),
SHA-256 `da9c04025d330026d03b30853732a44ce596d4b7010efd1fa43f84f998a91971`,
binds the source, ZIP, SBOM, worker, assembly, original and role-redacted TRX,
and checks the exact 13-case selection against source 105. The original
package, SBOM, worker, log and TRX remain in local scratch.

The publish, route and receipt scripts have SHA-256
`47a26b9c6cd978f844c26c4a55d6ebd8dbf9d62ec237de44b6b8d68c19f3603a`,
`eaf68c36c2b336ed60a16101e3fd0642deb1b5e0acbfa75f1f447cf9c0c8fc37`
and `02d3cbc2cad6a45d6424e873a4b85cd901d79f7a9173d2695131018118e6826a`.

This establishes the source-074 Windows portable package route. The installed
Sandbox route and remaining G-REQUAL work are separate.
