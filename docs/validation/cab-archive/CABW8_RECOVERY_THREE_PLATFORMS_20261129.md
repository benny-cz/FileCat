# CAB and ZIP folder recovery lane

The expanded `WP-W8` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`50888a72855f37cf8274552ff63c9c54688d9ad4` (tree
`d6619bd6728112141fa28689df6e0f281cbf7199`). The source-packet SHA-256
was `a2c734d3aa108d201cc921f9aeb2e69472da96634e30d7c95d7ffaf22aeb3ab5`;
the committed case-inventory SHA-256 was
`34d5749bdeea2c164ace6638643f81cc5721d9bbc181304ea7405c211744b007`.
`check-test-run.py` accepted each original TRX, test assembly, inventory and
source packet.

| RID | App | Core | Windows native | Receipt SHA-256 |
|---|---:|---:|---:|---|
| `win-x64` | 18 passed | 3 Unix-only skips | 2 passed | [receipt](runs/WP-W8-win-x64-508-20261129/receipt.json) `437077902a178c7cd1dc634be799d15a0d6eb7481d920d22af2bd6a42535cbf5` |
| `linux-x64` | 18 passed | 3 passed | — | [receipt](runs/WP-W8-linux-x64-508-20261129/receipt.json) `1ac1d6c78b29fd58b24f96451473791525caf4ea141048f955faf388a1f3f6a0` |
| `osx-arm64` | 18 passed | 3 passed | — | [receipt](runs/WP-W8-osx-arm64-508-20261129/receipt.json) `fa02ec4a430ca66426bfa17fea73cf43b1562304499b8a9f1ba816d8cacdd668` |

The new App cases refresh a removed nested folder in a CAB and a ZIP and
confirm navigation to the nearest surviving ancestor with the explanatory
banner. The rest of the selection covers CAB Pack paths, signed-target
refusal, signed change hints, full viewport cases and Save copy publication.
The retained TRX files are in each linked run directory.

WP-W8 remains Planned until WP-W7 and the remaining package conditions pass.
These receipts qualify the registered selection at the tested tree.
