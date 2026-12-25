# CAB rewrite encoder and cancellation lane

The registered `WP-W6` Core selection passed **25/25** on `win-x64`,
`linux-x64` and `osx-arm64`. Every platform extracted the exact Git archive of
commit `8850d2e2c428a2325b040e1b470bcb484d8e8f90` (tree
`9dcaea42304e0305c1c3d3a4fbb580e2505c29a4`), packet SHA-256
`598e9b446eb251991d97b2bc89ea04c95207c407d510040019a5226a42ef950f`.
The packet's case inventory SHA-256 was
`8edbd74ed57a676ee29a3a6a5c5f9d65f471c1d0906149c700e021450988f0ae`.
`check-test-run.py` accepted each retained TRX, assembly, inventory and source
packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W6-win-x64-8850-20261129/receipt.json) | `12059a51c3d725618f8acba861d50fe54cf3bd3ac4d013e08ed22379a2f147bd` | `d76f9568fbd775f2fec20b848ea5e7d2fdcaf96b442c124f9b9a0bdad000ec6a` |
| `linux-x64` | [receipt](runs/WP-W6-linux-x64-8850-20261129/receipt.json) | `b3d2ddf528fa2d5a7fc9f543c1bbcefd9af5d7be45206d2808bfef48686fe78e` | `8d09ecf711c8112d071d87ea75f20b37b2db12ea8d89d16801d96e72729eeaa0` |
| `osx-arm64` | [receipt](runs/WP-W6-osx-arm64-8850-20261129/receipt.json) | `b7a00bcbdd2fd65d058ab527b94a7a7d19810adbd565f2437d719fb81015ef06` | `197499434f5b33b0dfaf1efa64e9d6a26dd214919a0fd43e1172d667efa81f39` |

This expands the [22-case worker lane](CABW6_WORKERS_THREE_PLATFORMS_20261129.md)
with checks for a single encoder allocation across two touched LZX CAB
folders, no LZX workspace allocation in stored and MSZIP rebuilds, and
cancellation after a CAB data block while the stage remains owned by the
caller. The shared-encoder test measures allocations for one and two touched
folders in the same call shape; the two-folder result must be within 16 MiB
of the one-folder result. The encoder's own array-bound test separately
checks its retained workspace limit.

WP-W6 remains Planned until the remaining package conditions and its WP-W4,
WP-W5 and WP-L4 prerequisites pass. These receipts qualify this source packet
and selection only.
