# Source-074 Unix native CAB job lanes

The Apple Silicon and Ubuntu native Unix backends ran the complete 17-case
`FileCat.Core.Tests.CabNativeJobTests` selection from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`. Both verified the
pinned source packet SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
Apple Silicon passed **17/17**; Ubuntu passed **17/17**. Each result had no
skip or failure. The selections match all 17 names in the previous
current-source native job lane.

| RID | Test assembly SHA-256 | Original TRX SHA-256 | Committed receipt |
|---|---|---|---|
| `osx-arm64` | `dfb7c2df32d9dcb9f68ab8897fda61cabb6fed2b542ed1c41f5c71dbb0676652` | `bb1ba4efc3474945cb3be127c3717af70402d6c6e77e6be230f9c42ce13cba58` | [Mac receipt](runs/WP-W10-native-jobs-074/osx-arm64-native-cab-jobs-074.json), SHA-256 `457dc61a943f1667a664319bc1097bb2af53487b5e111dd6f81649dfa1d80e50` |
| `linux-x64` | `4a0d87a344b07a78569cf97ebee3205b0cc11405ee4dd5ec837773fc37ac3dea` | `7d65ec0e73740275724be2c6278eb5648fe6451b21a83053aabbb126d5038261` | [Linux receipt](runs/WP-W10-native-jobs-074/linux-x64-native-cab-jobs-074.json), SHA-256 `9bc5fe1dec32cf3899b96295b816be83119f08ba2b12ac7e8a6a510d02e9a1d4` |

The Mac and Ubuntu raw evidence packets remain in local scratch with SHA-256
`f37770eb8d477100c401c7cadc8e63e7a32ff24364d8e3d9af2787cfe239c14f`
and `894ccf200e393b2c9f53be0226b6bdd41f8a05b4fcb9e4421556889f81716478`.
The Ubuntu runner script SHA-256 was
`1f122731c7bc0b8231257624e6a88db78011f0c00480c598147379eaa1248a9f`;
the receipt builder script SHA-256 was
`6926ea92f149cd7df7e874149c4b932129022dadd0c0554dc3a70335d9b7d3e3`.
Committed TRX copies replace only machine identity and local path prefixes;
the builder checked that all test names and outcomes remained identical.

The Windows native backend lane and final route bundles remain separate
qualification work.
