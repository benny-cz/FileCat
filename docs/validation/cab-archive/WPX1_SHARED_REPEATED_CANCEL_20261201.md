# Shared repeated-cancel fuzz floor

The Ubuntu `linux-x64` source-913 image (`9139963aafb1d02eb913b4e3a4c66b12f89d7228`) completed three clean `repeated-cancel` runs. The guest sealed each run with the same instrumented image, intentional canary discovery and replay, short qualification run, and all three prepared synthetic seeds. The host verifier independently reopened the sealed transports, checked the production methods, source and binary identities, seed inventories, terminal systemd results, and zero crash or slow-unit artifacts.

| Run | Processor seconds | Calls | Sealed transport SHA-256 | Host verification |
|---|---:|---:|---|---|
| `repeated-cancel-long-913-1` | 6,449.826655 | 135,340 | `7b51d2cf5cdf2e58ce58f103191eb754f43859a85c7e84a6058ceae380644720` | [receipt](runs/WP-X1-shared-repeated-cancel-913-20261201/repeated-cancel-long-913-1.json), SHA-256 `d9999dde963eeee6f88b09b6dcbc0f25a4c0733775aa9d314f4d9333a9459cb2` |
| `repeated-cancel-topup-913-3` | 730.336521 | 16,889 | `63e453bc14de9d2a6faca8c7a7dc391211068c78f1b250935fe6b50a4ba0e067` | [receipt](runs/WP-X1-shared-repeated-cancel-913-20261201/repeated-cancel-topup-913-3.json), SHA-256 `e33f83ecdb9139d9db7e18b7e2b3abd161b891653894d50ac3c4da6270793121` |
| `repeated-cancel-topup-913-4` | 492.392018 | 16,625 | `461ed7a48362b72476ff974e9eb2a22e64ffdd83266b67370060d660d35931f7` | [receipt](runs/WP-X1-shared-repeated-cancel-913-20261201/repeated-cancel-topup-913-4.json), SHA-256 `09af336d0482bb261455be9a01a505fc432342e3ecfddff81284cec05672a6f6` |

The three runs total **7,672.555194 processor seconds (2.131 CPU-hours)** and 168,854 calls. They meet this target's two-hour floor. The first attempted top-up, `repeated-cancel-topup-913-2`, stopped before fuzzing when its copied corpus exceeded the harness limit and contributes no time. The shared family's other ten targets, 24-hour floor, reach counters, current-candidate input-equivalence review, and cross-platform records remain open. The raw transports and sidecars remain in the ignored local evidence store; this note and its receipts contain only platform roles.
