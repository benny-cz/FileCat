# Source-074 macOS app package route

The Apple Silicon app was built with `eng/package-macos.sh` from clean commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, using .NET SDK 10.0.101.
The package ZIP has SHA-256
`abfc6c7ba852d83cee8dc81605e9f91cbb8ee3731ce07615378565700cca0e5b`;
its SPDX SBOM has SHA-256
`429cbbeb740678096a68c0990ee8c0a6674074991f6ee84b86209564481fb97e`.
The unpacked app passed `codesign --verify --deep --strict`. The ZIP entry,
unpacked worker and SBOM agree on worker SHA-256
`3b73d46b4cf21ad988576f7065ac0b8069dc23d58ae19909631c1140b3a5ca83`.

| Lane | Result | Original TRX SHA-256 | Receipt |
|---|---:|---|---|
| Packaged CAB Pack, Add, Delete and Test through the qualification composition | 13 passed, 0 skipped or failed | `508f9a600847b6cb1cff3f8beb562edd13a1a25ecb16218c1fdcccad998f41ee` | [App](runs/WP-W10-package-074/macos-package-app.json), SHA-256 `65f7db88995cde6989a6509f6c8dd0a493defe024e92a767e37db50ba75cc046` |
| Packaged sandbox launcher and worker boundary | 14 passed, 0 skipped or failed | `cad66d0757ca9cd0db9913938edd386750a4517e52d5c61a9782c8bd8e149812` | [Launcher](runs/WP-W10-package-074/macos-package-launcher.json), SHA-256 `c5ecfa15ed4f60a28760c8f0c28fda44cce285c817af330a5422d38f61ed06eb` |

The original ZIP, SBOM, extracted worker, both TRXs and two
`filecat-cab-evidence/1` receipts are retained in a local scratch packet,
SHA-256 `3696c28529a590f80c8c046c7159cc5c9222808c4819ebf50d9e169a626b571f`.
The package build, route and receipt scripts have SHA-256
`e68db92d87be9d823120ad721fa615091a95c778019cd5385940e021bd9216b2`,
`e8daead2717040e6a7c79cd6040baab64b7fe780625e8a267b15d45781024444`
and `7fcbbedb668c74837715a0b401fc712c395616e14037932f0d7fee1076a4f4ca`.

This establishes the Mac pre-list package component of WP-X1 at source 074.
The ten-format native selection, affected fuzz floors, three `/r2` bundles and
pre-list manifest remain separate. No production CAB route is listed or
approved by this result.
