# CAB profile and input attribute Linux qualification

The missing `linux-x64` package selections passed on the pinned source commits.
`check-test-run.py` accepted both retained TRX files and their assemblies,
inventories, source packets and Git trees. The Windows and macOS receipts for
these same commits are linked from the [status ledger](IMPLEMENTATION_STATUS.md).

| Package | Result | Commit / tree | Linux packet SHA-256 | Inventory SHA-256 | Retained evidence |
|---|---|---|---|---|---|
| WP-W1 | 27/27 | `f00ccbc1ed8d3451a01e698ec3cdc3d526ef5316` / `9c8fb083ffbecc624fbb0311f718b2b1ba26ce4b` | `1552d186211727542e64b0d37eb1cec816d49d564c8a5ea82a4136ba0c0747fa` | `061dd420475ada8877f46da40928d1173881007f0d13df6d41977f47b342ae52` | [receipt](runs/WP-W1-linux-x64-f00-20261129/receipt.json), SHA-256 `d2eb4de9ab8740d509dd5732a0c00d0c477ec430f454b4317134911860a67939`; [TRX](runs/WP-W1-linux-x64-f00-20261129/FileCat.Core.Tests.trx), SHA-256 `5ff0e54b920a5a001a6aa23b505204cd3b28ad4c2fc0701130814400a8b4db2f` |
| WP-W2 | 57/57 | `e48dfd3741cb931963b3a749f877f4dd1b89cfde` / `4c851d1a3caf6b8a41d11b033244e7c1529ed005` | `5e0e7495ef1d42c129b62e42e5d1125c14fe05b13b57d80be872d528b4a11421` | `14321716417d06389bf8ecb4f10ae433f7a64830f1399e474675b3e4a6440724` | [receipt](runs/WP-W2-linux-x64-e48-20261129/receipt.json), SHA-256 `a68da523bf9e42f0ca7f7d46b7873f4314c7051d8051027967728ed9f0af3ae9`; [TRX](runs/WP-W2-linux-x64-e48-20261129/FileCat.Core.Tests.trx), SHA-256 `16c3f8250dd356ec6ab5b5fad7bba90d6874671b2bab14fe53e6c5a0f789ef06` |

The Linux packet hashes differ from the earlier Windows and macOS packets.
The checker compared each packet's entries with the exact named Git tree, so
all three platform receipts qualify the same source for each package.
