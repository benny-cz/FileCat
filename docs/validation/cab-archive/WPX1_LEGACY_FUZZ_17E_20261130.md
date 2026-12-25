# Historical SevenZip and RAR5 fuzz seals

Four completed Ubuntu x64 runs from source commit
`17e6440816a9e3a4148b3992008003341c7c3392` were copied into the isolated
worktree's ignored `.tmp/storage-evidence/ubuntu/` store and checked against
their raw sealed transports by the current
`verify_fuzz_candidate_transport.py`. Each transport bound its instrumented
product and harness image, canary, replay, short trial, source seeds, method
reach, and 15,120 CPU-second minimum. The new strict runs had no crash or slow
unit artifacts.

| Target and run | CPU seconds | Executions | Transport SHA-256 |
|---|---:|---:|---|
| `sevenzip-strict-long-17e-1` | 19,607.397 | 126,245,612 | `3c36328ae1c2070d2f658d2a2a8c3e1c326c767bfecee2070f00456c15af4e6a` |
| `sevenzip-strict-long-17e-2` | 19,492.989 | 121,156,532 | `e1d8be0889d9f170de377eabae148dc9f13f7d9077b4327a6694b62f0a3a89aa` |
| `rar5-strict-long-17e-1` | 21,017.820 | 98,055,502 | `882141bcd7929db524df9ed1b511b5129ba627b1bb4e828141d146cba42ffa59` |
| `rar5-strict-long-17e-2` | 20,942.982 | 93,306,048 | `0e1ef21e8c2dbe663fbfc389b1af980d452efc1df5e40216aef4367138f73f8d` |

The [source-17e SevenZip family verification](runs/WP-X1-legacy-fuzz-17e-20261130/sevenzip-campaign.json),
SHA-256 `362f826d0663b068940653824659ab4d2520ad3d1f047a34033cd6af4e63cea2`,
combines these two strict runs with the previously retained
`sevenzip-password` and `sevenzip-writer` pairs. It reports **29.950 CPU-hours**
over six transports and three targets, with every two-hour target floor and
the 24-hour family floor met at that historical source. The writer pair's
timing reports are retained in its original evidence and accepted by the
transport verifier. The [RAR5 partial campaign](runs/WP-X1-legacy-fuzz-17e-20261130/rar5-strict-campaign.json),
SHA-256 `921e69ff21cd80d7f440502601442912a3e29bb83e7ab9f9fd8aec55e4521a06`,
reports 11.656 CPU-hours for `rar5-strict`; `rar5-password` and `rar5-writer`
have no qualifying long run in this image, so its family floor is open.

The [run directory](runs/WP-X1-legacy-fuzz-17e-20261130/) retains both campaign
input lists, four transport sidecars and four host verification results. The
raw transports remain in the ignored local store. These are source-17e facts,
not a current-candidate G-REQUAL decision. Changes to the fuzz build inputs
after source 17e need exact blob and target call-graph review before historical
hours can be used in a current mixed campaign. The other affected families,
platform structured lanes, package bundles and release manifest also remain
open.
