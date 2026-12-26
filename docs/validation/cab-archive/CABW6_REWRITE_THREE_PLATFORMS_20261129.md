# CAB rewrite engine lane

The `WP-W6` Core selection passed **17/17** on `win-x64`, `linux-x64`, and
`osx-arm64`. Each platform extracted the exact Git archive of commit
`4ca5283d990725200a58f7ff37eba4e22a9dba81` (tree
`a3befdf9c1f41c49b7dc3dca1cdd81064f1a1de5`). Its SHA-256 was
`d1a4e3d56de6fc2612a1494243e017742d287e48027a1165563522bb4dd47fd8`.
The source packet's case inventory SHA-256 was
`dd6d09c9242e9eb9a802dd848528f555ca0d12f16e40ebd64e83fd8e503f647d`.
`check-test-run.py` accepted each retained TRX, test assembly, case inventory,
and source packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W6-win-x64-4ca528-20261129/receipt.json) | `57b4191d29d3b4f13a3470994cf9e34492cbd0517908cfb9d7022463e9f1e9e9` | `10b70a49933cf428e4c1d3eb5c5f40ae618928c3392f531601d307b0c92e4b5b` |
| `linux-x64` | [receipt](runs/WP-W6-linux-x64-4ca528-20261129/receipt.json) | `ef3b452c7267f7fd1f1c5df3e8892c7f5cace650542687977c7d7aa0a5184057` | `86f3c5288ff263c7daa6ae586ede52600d5519bbfb5bbd0bc115399e2840305a` |
| `osx-arm64` | [receipt](runs/WP-W6-osx-arm64-4ca528-20261129/receipt.json) | `1b95db348118c02e521d0cfcfb4417c1afcb5d2395d1e8acdf86e2968fcde2c8` | `80ee3fb8904888f6026fa1a44fb7a154ce7bf59cc1425ea0fb31bfe6561fc411` |

The operation matrix rebuilds cabinets for creation, add, replace, delete,
whole-folder delete, last-file delete, file and directory rename, edit commit,
and empty additions. Each result passes the strict catalog and `CabReader`
byte hashes against the planner's expected manifest. The lane also checks
raw record identity and witnesses, zero-checksum handling, retained header
reserves and set fields, signed-to-unsigned layout, replacement attributes,
source and input changes, LZX windows 15 to 21 at both levels, source-read
overlap and input aliases, and pinned stored and LZX output hashes.

WP-W6 remains Planned. The remaining `TESTS.md` §2.25 cases include mutation
during raw copy, encoder retained-memory measurement, cancellation, and the
separate real-worker matrix. The receipt establishes only the registered
Core selection at the tested commit.
