# CAB writer interoperability matrix W

Tested source: `452bab9804c36e01fd9ca872c54bbc10d8c1531f` on Windows x64, Linux x64 and macOS arm64. The [comparison receipt](runs/WP-W10-matrix-20261129/cabw-interop-final.json) passed, SHA-256 `7d37f74d6d695e46e0d7e48863384dd8b30823583d68c6ba5fd1a50ab128c44f`. It verifies the SHA-256 and complete rows of all five input reports.

| Report | Cabinets passed | Extractor passes | Expected differences | Failures | SHA-256 |
|---|---:|---:|---:|---:|---|
| [Windows writer](runs/WP-W10-matrix-20261129/windows-write-final.json) | 43 | 208 | 7 | 0 | `561044e74cd9a2ae1914cc1a40ad02d1ae5272d54b8e0252f81c8861a2dcbf40` |
| [Linux writer](runs/WP-W10-matrix-20261129/linux-write-final.json) | 43 | 38 | 3 | 0 | `f8b171f34e4404801cd1c39722f75de9500fd39b5395ac7e7a78bfcfea7372ec` |
| [macOS writer](runs/WP-W10-matrix-20261129/macos-write-final.json) | 43 | 38 | 3 | 0 | `5ae56bd8724aa1b79fbcf5cdedab12d7ed177d45796c74616e0010d2a05277e9` |
| [Linux cabinets on Windows](runs/WP-W10-matrix-20261129/linux-cross-final-clean.json) | 41 | 198 | 7 | 0 | `f1f6811b6c0145f254506497f22f7d659f422f584b38dadc0ba4126d431356a3` |
| [macOS cabinets on Windows](runs/WP-W10-matrix-20261129/macos-cross-final.json) | 41 | 198 | 7 | 0 | `c4480c4a67603b4a881350adb254011bfcd74092d8e85e428a54ac6f1a31a5c6` |

The three writers produced identical CAB bytes for every common recipe; W-07 uses platform-specific attribute inputs. Both W-18 cabinets were byte-identical across the three machines. The largest stored cabinet is exactly 2,147,483,615 bytes. Windows extracted both W-18 cases with all five tools. The two Windows cross-extraction runs used transferred Unix cabinets whose SHA-256 values the comparison receipt matched against the final-source writer reports for all 41 files. The expected-content folders were staged with Unicode-preserving extraction; the first Linux transfer attempt was discarded because Windows `tar.exe` created extra garbled Unicode filenames.

macOS `bsdtar` created decomposed Unicode names for two W-06 members. The final runner compares names in NFC and still requires every member's length and SHA-256, with no extras. All W-06 cells passed on the final source.
