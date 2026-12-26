# Source-1e2 Ubuntu full suites

The four complete `linux-x64` test projects passed from commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`. The Git source packet
SHA-256 was `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.
The sealed Ubuntu evidence packet SHA-256 was
`a701c7f77d3bef6b116d35f11bfa8008e10bc23cf1dabc9245663dfc7ef39cb9`.

The [source and case-inventory receipt](runs/WP-W10-suites-linux-x64-1e2.json),
SHA-256 `74b48af3dc44bc439d479705f25e390002f692cb393d1640dd6dd86352cdb7da`,
reopened the original TRX files, matched their totals and required case
outcomes to the registered `WP-W10-suites` selection, hashed the four compiled
test assemblies, and compared the source packet entry by entry with the tested
Git tree. The original evidence packet and assemblies remain in local
validation scratch storage.

| Suite | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Core | 12,782 | 588 | 0 |
| App | 3,843 | 470 | 0 |
| Remote | 2,746 | 74 | 0 |
| Rendering | 990 | 10 | 0 |

## Scale and budgets

Both opt-in selections passed on the same source with the frozen six-item
corpus. The checker reopened the original TRX files, matched the exact
registered filters and required case outcomes, and bound the compiled Core
test assembly and source packet.

| Lane | Passed | Sealed packet SHA-256 | Checked receipt SHA-256 |
|---|---:|---|---|
| [Scale](runs/WP-W10-scale-linux-x64-1e2.json) | 13 | `c50c798e4a1ddac8ccc3df831785ff47e525d8fe2c9de7d40bf7dc7b186e9820` | `cf1cbb07a3e71b8d5226639cfb4470be4f8a006fe389d4bfbe7e3cb67fc5c52f` |
| [Budgets](runs/WP-W10-budgets-linux-x64-1e2.json) | 20 | `80664a4f4e7aca541219d08b89988d6a2ea60974220e81298159669da570c8a6` | `4fc474edf69abbf71510322095ec1984e1287eb2b0184109e96054f9f3e955ad` |

An initial 13/13 Linux scale run used a semantically equivalent filter without
the registered parentheses. The checker refused it as a lane receipt; the
exact-filter run above replaces it. The original packets and assemblies remain
in local validation scratch storage.

This completes the source-1e2 Linux full-suite, scale and budget selections.
The later LZX optimization commit `e435a187c` changes production encoder code
and needs its own affected qualification before the writing gate can pass.
