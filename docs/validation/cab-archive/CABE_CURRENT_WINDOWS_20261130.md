# Current-source embedded cabinet Windows and macOS lanes

The registered `WP-E1` and `WP-E2` selections passed on Windows and macOS from
commit `10f42a77a5ed1e06f399aa9d550c2e87882ae028`
(tree `29c036c033cc2e1e5ae0d3997ef8a1dc3c57c372`). The inventory SHA-256
was `ca5fe39d1d460211a0b418fd3da5682d065bc771d57f86a2bb98f320852da5e1`.
Windows used a clean detached checkout. macOS used the source packet whose
SHA-256 is `036eac9016d8cd8931d58c976ccb7a6ed607219f4c4c86d7cc985e3bc1afc6a7`.
`check-test-run.py` accepted the original TRX files, the test assemblies, the
inventory, the clean checkout and, for macOS, the packet-tree equivalence for
both lanes. The retained receipts bind each case outcome to that source and
its assembly.

| Lane | RID | Core | App | Receipt SHA-256 |
|---|---|---:|---:|---|
| `WP-E1` | `win-x64` | 49 passed | — | [receipt](runs/WP-E1-win-x64-10f-20261130/receipt.json) `a6330314bbc1e6672493a903331ffe47e55c05d2cd7247a79de0e15e06a8f42e` |
| `WP-E2` | `win-x64` | 27 passed | 9 passed | [receipt](runs/WP-E2-win-x64-10f-20261130/receipt.json) `516ae8c0fb44ba0b9fc93741c033580e4569dbdd2eec81fa67dd3dfab9e0a841` |
| `WP-E1` | `osx-arm64` | 49 passed | — | [receipt](runs/WP-E1-osx-arm64-10f-20261130/receipt.json) `f6d44046301ee91bbe36553ea625702e3929951710ce18efee3580df3ecf040c` |
| `WP-E2` | `osx-arm64` | 27 passed | 9 passed | [receipt](runs/WP-E2-osx-arm64-10f-20261130/receipt.json) `688d2a4535a12d6cd8c7bf80c887fa14b315736f3e6517bdd7812befdaca753b` |

The added PE case checks cancellation at a resource-table read, the first
64 KiB overlay scan and a candidate header read. The host cases cover the
combined 64-member limit across package streams and external neighbors,
distinct bad Media-table notes, and embedded-host signature precedence after
the existing archive formats. The App cases exercise ordinary Open on `.exe`
and `.msi`, refusal of Unpack for an `.exe` containing a CAB, and omission of
that CAB from Find inside archives. The retained TRX files are beside each
receipt.

The matching `linux-x64` selections at this source are pending while the Ubuntu
fuzz campaigns occupy that machine. The macOS evidence packets and exact test
assemblies remain in `{repo}\.tmp\cab-e1-10f-mac-verify` and
`{repo}\.tmp\cab-e2-10f-mac-verify`; the original TRX files are beside
the receipts in this branch.
The earlier three-platform host lanes and read-only proof remain recorded in
the linked status ledger. `G-EMB (a)` stays Planned until its complete fixture
matrix is bound across all three platforms; the fuzz and independent-review
conditions are separate open conditions.
