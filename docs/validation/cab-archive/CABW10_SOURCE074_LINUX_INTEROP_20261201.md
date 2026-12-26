# Source-074 Linux CAB writer interop

Ubuntu x64 ran matrix W from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`. Its
[writer report](runs/WP-W10-interop-074/linux-write.json), SHA-256
`d6798f1e8e831e1b8d425bdeba6ebf27db5586531a4f8b85628c1e4d115f58e4`,
records 43/43 cabinets and 79/79 extractor cells passed, with no failed cells.
The host tools and their hashes are in the report. The runner script SHA-256
was `604888f38621ac7b74cba2f4145b4a2dd7c2ce90f181746d23686dfcd2da4c9c`.

Both large W-18 cabinets passed locally. The remaining 41 cabinets and 308
expected members were packed for Windows cross extraction. The packet SHA-256
was `824e08cc4df626654a5b15e2dfe033d8c4260527139215a565d8e689163869ab`.
The [transfer verifier](runs/WP-W10-interop-074/linux-transfer-verification.json),
SHA-256 `21e6eb7c43e4af4d523f5d9a33d690533db87f6e49c5fa3d57e20b20ba5c0003`,
checked each cabinet and member hash against the original writer report before
unpacking. The packer and verifier script SHA-256 values were
`986b93e034dd7120da2093c290546f747907d275d8deffbbd1d4b6233c5c521a`
and `10319ae31f555914449529ecf8a0f4d2ec034eec32a468cdb5f9a1521b0f7d3e`.

Windows used the source-074 `CabInterop` assembly, SHA-256
`e4edc4a6bd586c2ab0a2d591d5705d6206e43c115ce4ca86e56a7354f70954e8`,
and pinned bsdtar 3.8.11, SHA-256
`c94142e5f02024d5ca65cb6f7eebc6be8e609be1ff1b6152c50f45e89fc50a46`.
The [cross-extraction report](runs/WP-W10-interop-074/windows-cross-linux.json),
SHA-256 `114d06f615303433731a9f1e519f2dd4195ebde2030a69ca7a7a359b2aa6c07c`,
records 41/41 cabinets and 199/199 extraction cells passed, with six expected
tool differences and no failed cells. The cross-extraction script SHA-256 was
`1e6abb63915aa9eab4dfb1a4ebb0648dd38c5a2dea6cf744ebd55e8ebc1da705`.

This establishes the Linux writer and Windows cross-extraction portions of
matrix W at source 074. The three-writer comparison remains separate.
