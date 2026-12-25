# Source-074 Linux ten-format native selection

Ubuntu `linux-x64` tested commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, after the
[source-074 installed deb route](CAB_PACKAGE_LINUX_074_20261201.md) passed.
Core passed 51/51. App passed 46, skipped 46 other-platform cases, and failed
none. The runner script SHA-256 was
`a5c0c5374d5bb59225f1c4c179a441d191b175e4f30d569b0fb223c92d19a8e2`.

The [native ten-format receipt](runs/WP-X1-native-074/linux-x64-native-ten-formats-074.json),
SHA-256 `beec1e20b9f6519a4b7be114046b16368d28aa78e0a2bcf26720a42d12134e2b`,
binds a passing App result for each of Zip, Tar, TarGzip, TarBzip2, TarZstd,
SevenZip, Gzip, Bzip2, Zstd and Rar5, plus the 13/13 installed package route.
The original Core and App TRXs have SHA-256
`a7a2dac7aaaa301070c3a6914c7a85d90efa9f73e77dfaee8ba1bf9056df6c86`
and `1a199a4b7a186b642ad1608f3e1ee66d6c6dd0ac9ae487977c6eb88eb977a45d`.
They are retained in a local scratch packet with SHA-256
`6be28acf36874048d3078f33e5f589daf1e4c3763466727cd4faeae7ad57f60a`.
The three committed TRX copies replace only host identity and local path
prefixes; the receipt builder verified unchanged test names and outcomes. Its
script SHA-256 was
`df5f655195511064e940856f8f0b974f0957a7badac28cfdc1667eb356c6bd35`.

This establishes the source-074 Linux ten-format native selection. Affected
fuzz floors, the `/r2` bundles, pre-list manifest and independent review
remain separate G-REQUAL work.
