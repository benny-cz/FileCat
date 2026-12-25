# Source-074 Apple Silicon ten-format native selection

The Mac ran the native Core and App selection from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, with the pinned source
packet SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
Core passed 51/51; App passed 33 cases, skipped 59 cases for other platforms
or opt-in environments, and failed none. The
[source-074 packaged Mac app route](CAB_PACKAGE_MAC_074_20261201.md) passed
13/13 and binds the packaged worker to SHA-256
`3b73d46b4cf21ad988576f7065ac0b8069dc23d58ae19909631c1140b3a5ca83`.

The [native ten-format receipt](runs/WP-X1-native-074/osx-arm64-native-ten-formats-074.json),
SHA-256 `4e5fa9017a0c416470b7e0b6cbaa43d88c53b57342abfbe387aa5761e4eda3fc`,
binds passing cases for Zip, Tar, TarGzip, TarBzip2, TarZstd, SevenZip,
Gzip, Bzip2, Zstd and Rar5 to three retained TRX copies. Their machine
identity and local path prefixes were replaced with role labels; test names
and outcomes were compared before and after the redaction. The original Core,
App and package-route TRX hashes are
`0ac313bec6724c084927d054f1655f512c2db8157047798c5af993c08967539c`,
`6f1b1d36ef9fe53fe72fb5c9e0c97d4bd2ebe8108bf790e69a2455cfedb4bd41`
and `508f9a600847b6cb1cff3f8beb562edd13a1a25ecb16218c1fdcccad998f41ee`.
The raw Mac native packet remains in local scratch with SHA-256
`23e4b394c7ee8cabdb9e904b419f200f1945185005a53a2b36d5f2d5318969b1`.
Receipt generation and redaction scripts have SHA-256
`3fb82211417d9aa56af1b35fdacc002986e040c0142bd2a94ab83ff1e92040d1`
and `6af1a8d3c143301523ba237c12c4b986bfa3e60a5af2c667abe2f9061a0970b7`.

This establishes the Mac native ten-format selection at source 074. Windows
and Linux source-074 selections, affected fuzz floors, `/r2` bundles and
pre-list manifest remain separate qualification work.
