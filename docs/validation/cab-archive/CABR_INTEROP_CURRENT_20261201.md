# CAB reader corpus R on the current candidate

Corpus R ran from source commit `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`
(tree `a73f7269bf7589ee0211d42f5fa18e6affd3ca91`). The source packet
SHA-256 was `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`;
its hash was checked on all three machines before building. Later commits
through this receipt changed validation notes and the Windows structured-lane
runner, not the CAB reader, its fixtures or `CabInterop`.

| RID | FileCat cabinets | External cross-checks | Raw report SHA-256 | `CabInterop` DLL SHA-256 |
|---|---:|---:|---|---|
| win-x64 | 239/239 passed | 28 recorded | [Windows report](runs/G-READ-interop-1e2-20261201/windows.json) `46c82960c3c84a18eca81e7682e920ed09ad85deedd213e59298743440b4d173` | `b6b40453d18356f131dd6589e6127970f3d3a9668ba59c5e84c60fff88e8a02d` |
| linux-x64 | 239/239 passed | 28 recorded | [Linux report](runs/G-READ-interop-1e2-20261201/linux.json) `56f09b9f319665d8a539f6d102774113665e493d97efb470b7746176a128aca2` | `6545eb83e3caa1ce18d28a3e56c87655d09fb0377b5cf996c7f9509d375a7271` |
| osx-arm64 | 239/239 passed | 28 recorded | [macOS report](runs/G-READ-interop-1e2-20261201/macos.json) `b907a4fa6a1d59431d89b9e7b5ba761d17c2148d51d86c74f24c2642acac92e5` | `45b9837ae13ff44365aa59b74741ea20ea94108517b928885b53d110b0ecc642` |

Every report has zero failed FileCat cases and covers R-01 through R-20. The
individual `R-19` edge fixtures account for 196 of the 239 cases. The reports
record the expected platform-specific refusals in `unsafe-names.cab`; they
do not require identical raw cabinet hashes for generated signed fixtures.
R-21 remains conditional on blocked G-QTM, and R-22 joins with G-EMB.

Both independent readers were present for R-01 through R-14. The `bsdtar`
versions and binary SHA-256 values were Windows 3.8.9 / libarchive 3.8.9
(`9c487865efa06beeef8c3cb8a65ec9d9872c18162aad0498b8a7923b5770951d`),
Linux 3.7.2 / libarchive 3.7.2
(`28f67b5fe23d5592ae3460dabc2ff4960f83ca527f47896d2736ec23e7a05e96`),
and macOS 3.5.3 / libarchive 3.7.4
(`640f174362e1c0bd27450d0cbf77583d1811f8011a6de54de81c3118b7be0863`).
The 7-Zip versions and binary hashes were Windows 24.01
(`cf20cf85335562d6d62ba191614393f8da80664d3d6126c9fbaec9c7caadaaa2`),
Linux 23.01 (`60fc00b4e1ed37668972c51f03426973d8006db3c7224075878f6d66196d7c27`),
and macOS p7zip 17.05
(`983978cf9df7c6a1d7f2a4c0bf7bbb9751c3d7704e0ce38c94929ebd53a4edd7`).
The Unix 7-Zip versions came from their command banners; `CabInterop` reports
`unknown` because those binaries carry no Windows file-version resource.

The cross-check reports retain the known name-encoding differences in R-10
and R-11 and libarchive's R-12 empty-folder refusal. There were four such
nonmatches on Windows and five each on Linux and macOS. As `TESTS.md` §7.1
specifies, these independent cross-checks document the fixture pins and do
not decide G-READ (c). The FileCat result is 239/239 on each RID.
