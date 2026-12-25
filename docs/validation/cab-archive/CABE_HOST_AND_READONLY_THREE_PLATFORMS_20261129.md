# Embedded cabinet host and read-only lane

The registered `WP-E2` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`50888a72855f37cf8274552ff63c9c54688d9ad4` (tree
`d6619bd6728112141fa28689df6e0f281cbf7199`). Its source-packet SHA-256
was `a2c734d3aa108d201cc921f9aeb2e69472da96634e30d7c95d7ffaf22aeb3ab5`;
the committed case-inventory SHA-256 was
`34d5749bdeea2c164ace6638643f81cc5721d9bbc181304ea7405c211744b007`.
`check-test-run.py` accepted the original TRX, assemblies, inventory and
source packet for every platform.

| RID | Core | App | Receipt SHA-256 |
|---|---:|---:|---|
| `win-x64` | 13 passed | 4 passed | [receipt](runs/WP-E2-win-x64-508-20261129/receipt.json) `557cab2c80f96030be81a04163fc61a39e98b4cae3af008cf0320f43c89e527a` |
| `linux-x64` | 13 passed | 4 passed | [receipt](runs/WP-E2-linux-x64-508-20261129/receipt.json) `114e188d3fe0f9b91c2f8e9f289dfc26ee58f9f962e5afed2557aa70bceb0fc3` |
| `osx-arm64` | 13 passed | 4 passed | [receipt](runs/WP-E2-osx-arm64-508-20261129/receipt.json) `114c76f24da0b44bbbf5429f37c4e0a085aa61bb55a5438410cab8a60714abd7` |

The selected Core cases exercise PE and MSI cabinet host listings, nested
content reads, external cabinet names, bounds and read-only capabilities.
The selected App cases exercise host navigation, refusal and Test feedback.
The retained TRX files are in each linked run directory.

This qualifies the registered selection at this tree. WP-E2 and G-EMB remain
Planned while the remaining fixtures, fuzz campaign, read-only UI matrix and
independent review are completed.
