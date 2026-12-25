# Source-074 Windows ten-format native selection

Windows `win-x64` tested commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, with the pinned source
packet SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
Core passed 51/51. App passed 67 cases, skipped 25 other-platform cases, and
failed none. The [source-074 portable ZIP route](CAB_PACKAGE_WINDOWS_PORTABLE_074_20261201.md)
passed 13/13, and the packaged worker SHA-256 was
`798973d064c4fa4ceafa08c4141e2603f5db3b8d317460869a8c9329a616fea0`.

The [native ten-format receipt](runs/WP-X1-native-074/win-x64-native-ten-formats-074.json),
SHA-256 `ce1ee1dec23fe59eb0cab186901d0a24d294f6c1218d6555fb9be79a2a724971`,
binds passing App results for Zip, Tar, TarGzip, TarBzip2, TarZstd,
SevenZip, Gzip, Bzip2, Zstd and Rar5, plus the 13/13 portable package route.
The original Core, App and portable TRXs have SHA-256
`e90c2a182fcabf74cea6e73fd87df2fdc0a22b7fcf309f200cf16e56e3e5f021`,
`fe54090baa84ed5dc45e0c52091d1e6398edd48dfc9fae4a6391a82888d39bae`
and `70bf4ceb1c12d588b0d83c1c654ca7a6f83101aff3750dccfcf8cb1d6af018c1`.
Their local evidence packet has SHA-256
`0edeaf93804b038129757f82ab7c15832f22734aee39a5ed8f7745b2f29cfd07`.
The committed TRX copies replace only host identity and local path prefixes;
the receipt builder verified unchanged test names and outcomes. The runner
and receipt builder scripts have SHA-256
`1560512278f77dad13efd9ad5433379e5b5966e3850b6614d7bad58c66aa7c82`
and `db9e9b75a84827e8bf4bdee2e0cb0298a3d425fcb7416d34a41afe68b74ce650`.

The source-074 native ten-format selection now passes on Windows, Linux and
Apple Silicon. The Windows installed setup route, affected fuzz floors, the
`/r2` bundles, pre-list manifest and independent review remain separate
G-REQUAL work.
