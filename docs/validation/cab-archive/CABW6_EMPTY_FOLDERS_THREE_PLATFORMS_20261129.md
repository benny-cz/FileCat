# CAB rewrite empty-folder lane

The registered `WP-W6` Core selection passed **27/27** on `win-x64`,
`linux-x64` and `osx-arm64`. Each runner extracted the exact Git archive of
commit `551e2a8c9286babe90e8db758ce70c2c7fa2c674` (tree
`886a4be2bca9274f575efe114f5cc77be46cbc54`), source-packet SHA-256
`450243ca25a58c55d1dbc24897433a217296980265a89e8d5f51f949bf384565`.
The case inventory SHA-256 was
`5220fc2d9fcb54906ff40c3da64ebcb178d5175fd85fae381b801d91084faaf8`.
`check-test-run.py` accepted the three TRX files, compiled assemblies, case
inventory and source packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W6-win-x64-551e-20261129/receipt.json) | `5ef076d99c04f08cac532f7bfb659ec069d3b281ff9ae8beaeeb1af41a9b58cc` | `2a7895279719406c7b6738b6d5734a3c30cfb7cd7c3d778a10944655e055ba8b` |
| `linux-x64` | [receipt](runs/WP-W6-linux-x64-551e-20261129/receipt.json) | `dd7088552f4245091acd7408f746167d4f7225df469215e5b5acf82e12f06040` | `027b725cfa8dd2fd453708b62075316b325e03b5cf9d179234e94ce65d9059d4` |
| `osx-arm64` | [receipt](runs/WP-W6-osx-arm64-551e-20261129/receipt.json) | `ab4d675de2c17ad9064baf54a9d9b9c52ed7a9dfac6b1c6fa71416b63d6b5eba` | `aef41e09a7c1710a27d5f9526ea5d97dc8e63350c454c3e8e282067e3b63cd41` |

The added cases verify byte-order sorting of new names into one CAB folder
and attachment of zero-length files when their former CAB folder loses its
only data file. The latter case exposed a null source cursor in
`CabRewriteEngine.Rebuild`: an orphaned empty member was put in a new empty
output folder, so there was no source run to decode. The worker now takes
that member's empty-content digest from the strict source catalog. It still
checks the digest against the planned output member. Newly captured empty
inputs continue through the input-grant path. The selection also includes
the [earlier 25-case memory and cancellation lane](CABW6_MEMORY_THREE_PLATFORMS_20261129.md).

WP-W6 remains Planned until its remaining cases and WP-W4, WP-W5 and WP-L4
prerequisites pass. The receipts qualify the registered selection at this
source packet.
