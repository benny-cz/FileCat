# CAB native jobs, signed changes and edit sessions

The registered `WP-W7` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`9edf6aa6f520c55f3b85c8a9ab38321249400678` (tree
`6a1bedba007666e0a3f5b5717787df7d7c952107`). The source-packet SHA-256
was `877172d23dbd097bcc19c4f45f1815309f0e6fb2fd19e5d8c564e8455745e18d`;
the committed case-inventory SHA-256 was
`b8ae4975d5e486608a01cc80aced6666f62bb418a5159080655cedcfd5ca78b5`.
`check-test-run.py` accepted each original TRX, test assembly, inventory and
source packet. The Windows native runner used a self-contained application
published from the same source packet with its native opt-in enabled.

| RID | Core | Windows native | Receipt SHA-256 |
|---|---:|---:|---|
| `win-x64` | 13 passed, 17 Unix-only skips | 16 passed | [receipt](runs/WP-W7-win-x64-9ed-20261129/receipt.json) `504243c1147c92d988ea15ff88946bd6d30acfa8c031e1f3791401430207beb5` |
| `linux-x64` | 30 passed | — | [receipt](runs/WP-W7-linux-x64-9ed-20261129/receipt.json) `e6639d9710d29bfc7ddcde98a0402d4d67aa1ca0f26daaa1ea2e1759e7e88661` |
| `osx-arm64` | 30 passed | — | [receipt](runs/WP-W7-osx-arm64-9ed-20261129/receipt.json) `03c1378dd55fe339acebf72268728fb3456559f901227f24b5fe767d7da1df4c` |

The selection exercises stored, MSZIP and LZX creation, updates and source
removal on the production native backends; signed update cancellation and
approved publication; set-member refusal wording; exact signature-grant
binding before preparation; and a CAB edit whose member remains unchanged
across an explicit archive rebase. The retained TRX files are in each linked
run directory. The receipt checker recognizes distinct xUnit `MemberData`
results that share one test definition ID, while its control still rejects a
duplicate result for the same variant.

WP-W7 remains Planned until WP-W6 and WP-R5 and the remaining package
conditions pass. These receipts qualify only the named registered selection
at the tested tree.
