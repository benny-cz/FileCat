# Source-074 Linux scale and budget measurements

Ubuntu x64 ran the registered scale and budget selections from commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, and pinned source packet
SHA-256 `468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The runner script SHA-256 was
`fc5c0ea4eb4da6c418a8349a1ae641566f6f929f502c59fe0d6eed1a26ad3f7a`.
It used the exact inventory filters, including the scale filter parentheses.

| Lane | Passed | Failed | Original TRX SHA-256 | Checked receipt SHA-256 |
|---|---:|---:|---|---|
| Scale | 13 | 0 | `be9cabdbaed485aec08eab363bab373f6b498c426d350b14dc15583592d01867` | [Receipt](runs/WP-W10-measurements-linux-x64-074/scale/receipt.json), `e61079f3220c6108285ad274d41c72ee74a4dda51f0165af1e3d375621c97174` |
| Budgets | 20 | 0 | `a52dca32098b9c1fec8907afccfcd08c4d7c630a2327ddcbc27a3c73b0f19d20` | [Receipt](runs/WP-W10-measurements-linux-x64-074/budgets/receipt.json), `7a6efd75c2249b5740eb0afe996529aedbe121c346276374a2915fafe20ec37f` |

The [scale provenance](runs/WP-W10-measurements-linux-x64-074/scale/provenance.json)
and [budget provenance](runs/WP-W10-measurements-linux-x64-074/budgets/provenance.json)
bind the original logs and assembly. The original TRXs and logs are retained
in a local scratch packet with SHA-256
`bdb4bfc84ad8f4aa48335f5641857c2f0a8d79ae0e8cdbee1c97967939dbce61`.
The receipt wrapper script SHA-256 was
`02344f3d3a8f689f0a7cdfc5edd1d0ffef97c0122f2178d9ddb3685ea3f92f2f`.
It copied, but did not change, the TRX bytes before `check-test-run.py` checked
the required cases, source, test assembly and inventory.

The source packet was made by Git for Windows with `core.autocrlf=true`; the
checker used the same setting on Ubuntu for exact packet comparison. This
establishes the Linux scale and budget components at source 074. Other
G-WRITE conditions remain in the status ledger.
