# CAB planner qualification lane

The `WP-W5` Core selection passed **29/29** on `win-x64`, `linux-x64`, and
`osx-arm64`. Each run extracted the exact Git archive of commit
`a59aff773c60077883f7ffcd1c0af7b823bd09b0` (tree
`d4b2aa7ab735123ab485edd7eb5e57a54cb7d884`). Its SHA-256 was
`6414fadb63ff07aaa4921dade61af44cf76db85c95dd0e236b97c8357f5ab635`.
The source packet's case inventory SHA-256 was
`244fdd2756cfc436626b3a5daa4269eda05def4ac64624d9b66eabe5a513fb32`.
`check-test-run.py` accepted each retained TRX, test assembly, case inventory,
and source packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W5-win-x64-a59aff-20261129/receipt.json) | `b05dc96d207261b332009675f5d657219689e5aec0a6e3ce2134e363023e6aeb` | `eb227d79a2f7319182f512f87c150a70d4b1c1f0287e3aa536df5b6255cc5135` |
| `linux-x64` | [receipt](runs/WP-W5-linux-x64-a59aff-20261129/receipt.json) | `41b1bba5bb762cb0dbeaaf6a8d648efce0738e770feb2e5532e4954f5c08bc08` | `381165d0a3eb1eed1968a4181b5d74ef58f83591c1a1b8029f26fdcdb53859e3` |
| `osx-arm64` | [receipt](runs/WP-W5-osx-arm64-a59aff-20261129/receipt.json) | `8f275a8e6a150825fdb98527d70f4922bdeefe04157541abf11d4bb67824d268` | `75a742ae32b006136fa8e6fca1044ceff1035b56a0bd8df4d2d6f268826e5065` |

The lane covers the planner's folder classes, name bytes and UTF-8 flags,
zero-length attachment, raw witnesses, reserve and signature fields, output
bounds, file and folder limits, LZX CPU budgets, attributes and DOS times,
directory omissions, refusal precedence, and review facts. The 65,535-file
and boundary-byte cases use metadata-only inputs, so they do not allocate
gigabyte payloads.

WP-W5 remains Planned: the Quantum planner case requires `CABQ-source`, and
the remaining request and captured-directory matrices of `TESTS.md` §5.3
are not yet fully covered. The receipt establishes only the registered Core
selection at the tested commit.
