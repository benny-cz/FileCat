# CAB strict catalog Windows lane, 29 November 2026

The registered `WP-W3` Core selection passed 25/25 on `win-x64` from the exact Git archive of commit `de75bf235c44a1afc40739a899e0abac0c29064b` (tree `557ad1baba6b99d464af52bbcd8e597d42113738`). The source packet SHA-256 is `a38bc9c14c9bc50c41c8706f62a2bbc17fa04abde8c85cc50630801724f1efd8`; the inventory SHA-256 is `ea355db12d55b22fb9811e04efff9eb0739706a9f33f245eb7161160815e563d`. The packet remains in the local validation scratch folder.

`check-test-run.py` accepted the [receipt](runs/WP-W3-win-x64-20261129/receipt.json) (SHA-256 `3b3341d72ef666ff0689fdcc9938189fcad52adaa2488b5843d7514265f3553c`) and retained [TRX](runs/WP-W3-win-x64-20261129/FileCat.Core.Tests.trx) (SHA-256 `a036836a77d27c7412b54e94731a84308965b07df0f92046dcd55d69c56cdf7a`). The selection covers strict single-cabinet admission, physical witnesses and features, refusal ordering, parser and I/O faults, read-pass and logical budgets, payload consumption, LZX expansion and cancellation, the catalog's refusal wire reasons, and witness wire checks.

This is a package slice. The remaining `TESTS.md` §5.2 exact LZX payload limit and §5.4 classifier matrix, plus the Linux and macOS runs, remain before `WP-W3` can pass. Quantum admission remains separately blocked by `CABQ-source`.
