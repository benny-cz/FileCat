# Current-source platform suites and measurements

The current qualification source is commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`. Its Git source packet has
SHA-256 `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.
The packet was compared entry by entry with the tested Git tree by
`eng/validation/cab-archive/check-test-run.py`. The Mac suite's production,
test and validation inputs remain identical from that commit to the evidence
commit; the only intervening change under those directories is to the Windows
structured-lane runner.

## Apple Silicon full suites

The four complete suites passed on macOS arm64. The sealed machine packet has
SHA-256 `2cda038cb279847db9f8c787aaf8cf4165e4aecb5bc9c83ca981e53cbaadd495`.
The [source and case-inventory receipt](runs/WP-W10-suites-osx-arm64-1e2.json)
has SHA-256 `95e9a230c1e459d2566cd697c1c99313336b2622e052d4d7ef9811114681e53e`.
The checker reopened the original TRX files, matched their totals and required
case outcomes to the registered `WP-W10-suites` selection, and hashed each
compiled test assembly. The original packet and assemblies are retained in
local validation scratch storage.

| Suite | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Core | 12,768 | 602 | 0 |
| App | 3,842 | 471 | 0 |
| Remote | 2,744 | 76 | 0 |
| Rendering | 990 | 10 | 0 |

## Apple Silicon scale and budgets

Both opt-in selections passed on the same source. The frozen six-item corpus
was supplied for the budget lane and its hashes were checked against
`CORPUS.json`. The receipt checker matched the registered selections, the
required opt-in variables, all case outcomes, the TRX counters, the compiled
assemblies and the source packet.

| Lane | Passed | Sealed packet SHA-256 | Checked receipt SHA-256 |
|---|---:|---|---|
| [Scale](runs/WP-W10-scale-osx-arm64-1e2.json) | 13 | `2b0fbedd2c1fd67292a828b014d9d6003d6976acbe89a984cf0cfa6272bada6a` | `cdb97f26550e5ac73877118c5e9ed5e064b03b60c1b176784aeb28e86b921d93` |
| [Budgets](runs/WP-W10-budgets-osx-arm64-1e2.json) | 20 | `71362830ff03c287dc892c5fba7ce129831e4042f974b0d79a65b0e3b69ecb2e` | `86275a44a9a1edbbd9479f4d3b03aebe06dc9008ad1665fddf2532b6a47253d8` |

An earlier 13/13 Mac scale run used a semantically equivalent filter without
the registered parentheses. The checker refused that run as a lane receipt;
the exact-filter run above replaces it. The original packets and assemblies
are retained in local validation scratch storage.

The current-source Windows and Linux suites and measurements are being
validated separately. These Mac results alone do not pass G-READ (d) or the
three-platform G-WRITE (c), (d) and (e) conditions.
