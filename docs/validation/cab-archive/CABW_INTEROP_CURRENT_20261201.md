# CAB writer matrix W on the current source

Matrix W passed on source commit `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`, tree `496a4b219ea20d360a78ef8fe72ae9e9fd4788ff`. Subsequent branch changes through this record did not change `src`, the CAB interoperability harness, or `tests`. The Git source archive `{repo}\.tmp\cab-source-4b0d-current.tar.gz`, SHA-256 `e1934c33d7e63dd9c753cdc3f87c467e7bf6e05210d4eb7fc85ec2493545de0c`, was hash-checked and built on macOS arm64 and Ubuntu x64. The Windows harness was built from the same commit. Both Unix builds had zero warnings and errors. The [machine records](runs/WP-W10-interop-4b0d/macos-machine.txt) and [Linux machine record](runs/WP-W10-interop-4b0d/linux-machine.txt) identify the source packet and hosts.

| Run | Cabinets passed | Extractions passed | Expected differences | Raw report SHA-256 |
|---|---:|---:|---:|---|
| Windows writer | 43/43 | 209 | 6 | [report](runs/WP-W10-interop-4b0d/windows-write.json), `454533bcb60cccc70604ad6e26d17db234e44b6bdb3dcfbe7616b80a4ec425f0` |
| macOS arm64 writer | 43/43 | 38 | 3 | [report](runs/WP-W10-interop-4b0d/macos-write.json), `1241186b2419a5062b75ec0967b5c9c4d506b3535897fe0f3b4fbb52a314daa9` |
| Ubuntu x64 writer | 43/43 | 38 | 3 | [report](runs/WP-W10-interop-4b0d/linux-write.json), `d7086e19c470cbd3788c9cd3e9c7b3e8d0eb69822a2d9e98888ac558f556012e` |
| Windows extracts macOS cabinets | 41/41 | 199 | 6 | [report](runs/WP-W10-interop-4b0d/windows-cross-macos.json), `afa84cfcc272957edaf854a92f51ddef54aabcd76637e2e810f28415266287f0` |
| Windows extracts Ubuntu cabinets | 41/41 | 199 | 6 | [report](runs/WP-W10-interop-4b0d/windows-cross-linux.json), `3795b6b56096d5cccee1382ddaf90e02e5da0fbe867c64e269b374769f19298f` |

There were zero failed cabinets and zero failed extraction cells. The [comparison receipt](runs/WP-W10-interop-4b0d/cabw-interop.json), SHA-256 `1aa6a734aac3438d1ced7357cea79996b15541b02d3410726fbc93506cb60ad6`, binds the five report hashes, checks all 43 writer cabinets per platform and the 41 cross-extracted cabinets per Unix platform, and passes. It verifies identical CAB bytes across platforms except W-07's platform-specific attributes and the documented MSZIP table/member equivalence cases. All three machines wrote both W-18 largest-cabinet cases. Windows extracted its W-18 cabinets with all five extractors; the Unix W-18 extraction cells are outside the matrix's required scope, and those cabinets were excluded from transfer.

Each Unix transfer included 41 CAB files and 308 expected members. The [macOS transfer verification](runs/WP-W10-interop-4b0d/macos-transfer-verification.json) and [Ubuntu transfer verification](runs/WP-W10-interop-4b0d/linux-transfer-verification.json) checked the archive and each cabinet and member against its writer report before Windows extraction. The local transfer archive SHA-256 values were `ecf844a1ea4d130314be1fe0b4ba34b5c26b6d70acae14348b30156dd2a5e904` and `5d002ade6f01cace5365c2595dbdfc7da6cf22cacfbff585b9d6b26d2dd9810a`, respectively. The source archive, transferred cabinets and larger writer outputs remain local under `{repo}\.tmp`.

Windows used Expand, Extract32, Explorer's CAB handler, 7-Zip 24.01 and bsdtar 3.8.11/libarchive 3.8.11. macOS used bsdtar 3.5.3/libarchive 3.7.4; Ubuntu used bsdtar/libarchive 3.7.2. The reports retain executable hashes and versions. The named expected differences are the empty/no-data and filename cases of `TESTS.md` §7.2.

This passes G-WRITE condition (b) for the current source. The scale, budget, complete-suite, fuzz and independent-review conditions remain separate. WP-W10 as a package still depends on WP-L5.
