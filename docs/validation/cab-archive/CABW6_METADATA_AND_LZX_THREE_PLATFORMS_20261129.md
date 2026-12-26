# CAB rewrite metadata and LZX lane

The registered `WP-W6` Core selection passed **30/30** on `win-x64`,
`linux-x64` and `osx-arm64`. Each runner extracted the exact Git archive of
commit `a72ba5284b2d204a59fa92ba398a9fb568a9797f` (tree
`c8f5f8c4b57e5350efc642ac0839c22c25e2c0c5`), source-packet SHA-256
`18513b4220ef78d935319cfb739dc1ec0764d5092c11383e41e6e201f759ec84`.
The case-inventory SHA-256 was
`d574b2fa6449a015922bb5649076b88aa57bbc441e808878b4865b3d8ae71249`.
`check-test-run.py` accepted the three retained TRX files, compiled assemblies,
case inventory and source packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W6-win-x64-a72-20261129/receipt.json) | `548b58aea0cf3717704e20a312e97d355cf0d060508ab2852ea2e7d33a631767` | `da8112efe2c6b8bd610048047d646a341ba94fa507fa5c68adb0023699d57ce7` |
| `linux-x64` | [receipt](runs/WP-W6-linux-x64-a72-20261129/receipt.json) | `86d4d8d2a2bea29541cf8e73e377d8058f17027cac2d2079ea965f2a409fb4cc` | `bc9a9c5d8baeeec2abe4352827ab882162f98e76d96ca645b7c2fbbf009a9138` |
| `osx-arm64` | [receipt](runs/WP-W6-osx-arm64-a72-20261129/receipt.json) | `dfc099287bb2e57130aababff2fb09baa3bce48fe21cfe5076a123e7cdc7c8c1` | `35850a26387ddec0838edff48423bf1c7ab06aae9a2ab2d32c02ccf8d34a7836` |

The three added cases verify that untouched `CFFILE` records keep their name
bytes, flags, attributes and DOS time; that `TryRename` changes only the
required name bytes and UTF-8 flag; and that a touched LZX folder keeps its
method and window while its payload equals one level-3 encoding of the
replacement content. The resulting cabinets pass strict catalog and manifest
verification. The previous [27-case lane](CABW6_EMPTY_FOLDERS_THREE_PLATFORMS_20261129.md)
remains in the history.

WP-W6 remains Planned until its remaining cases and WP-W4, WP-W5 and WP-L4
prerequisites pass. The receipts qualify this registered selection at the
named source packet.
