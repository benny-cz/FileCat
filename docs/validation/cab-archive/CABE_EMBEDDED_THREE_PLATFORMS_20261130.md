# Current embedded cabinet fixture matrix on three platforms

The built PE and MSI fixture selection passed on `win-x64`, `osx-arm64`, and
`linux-x64`. Each run used the committed case inventory (SHA-256
`0cb5f630b5770f4af35129ddec03ff0b5dd5978d9a583cbf4e71bb399af52602`).
The [receipt](runs/G-EMB-a-three-platforms-546.json) records the nine original
TRX hashes, test assembly hashes, and every registered case ID. Its SHA-256 is
`56732b86924f2de974d46fe02dd1c7c5fac194c7a5b4801224b707a3991ade0d`.
The original TRX files are retained in the [run directory](runs/G-EMB-a-three-platforms-546/).

| RID | WP-E1 Core | WP-E2 Core | WP-E2 App |
|---|---:|---:|---:|
| `win-x64` | 49 passed | 29 passed | 9 passed |
| `osx-arm64` | 49 passed | 29 passed | 9 passed |
| `linux-x64` | 49 passed | 29 passed | 9 passed |

There were no failed or skipped tests. All 49 registered WP-E1 cases, all 27
registered WP-E2 Core cases, and all 9 registered WP-E2 App cases passed on each
platform. The WP-E2 Core selection also ran two CFB short-chain regression cases
added after the inventory was frozen. The fixture builders exercise PE resources
and overlays, CFB versions 3 and 4, mini and fragmented streams, the committed
MSI package, external cabinets, bounds, navigation, and read-only behavior.
The separate [IExpress lane](CABE_IEXPRESS_CURRENT_20261130.md) passed on the
Windows test machine.

Windows ran candidate commit `546b1aaa7c87148b9a07f37d2b2ea8c6001215a1`
(tree `e8cdfc78e1715d3f21247530236a6c072c9c3f53`). The two Unix machines
ran the source packet of commit `15c300060834c6ab4943e093877f75f48e15df37`
(SHA-256 `803dbaeb933cd826f583ed16b185ec1ab2db1fb193d21c6a04b0a8517463e450`),
with the test-only overlays recorded in
[`WP-W3-W6-callers-22d-three-platforms.json`](runs/WP-W3-W6-callers-22d-three-platforms.json)
and `ArchiveCabWorkflowTests.cs` from commit `661c43afd`. The WP-E1 and WP-E2
test sources are identical between that base and the candidate. `git diff`
confirmed that `src/FileCat.Core/Archives`, `src/FileCat.Archives/Cab`,
`src/FileCat.Archives/Writing`, and `src/FileCat.App` are identical. The receipt
names the exact source packet and overlay hashes so this equivalence is explicit.

The nine retained TRX hashes and outcome counters were checked against the
receipt; its inventory hash matches the committed inventory. This qualifies the
registered fixture selection. The additional edge recipes in `TESTS.md` §2.12
and §2.13 still need explicit verification before G-EMB (a) closes. G-EMB (c)
also requires the embedded fuzz campaign and G-EMB (d) independent review, so
WP-E2 and G-EMB remain Planned.
