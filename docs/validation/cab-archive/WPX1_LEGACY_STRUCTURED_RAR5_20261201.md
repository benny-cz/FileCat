# RAR5 structured mutation on Windows and Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The three RAR5 structured targets, `rar5-strict`, `rar5-password` and
`rar5-writer`, ran against the same [frozen seed archive](runs/WP-X1-legacy-structured-rar5-20261201/seeds.tar.gz),
SHA-256 `19d9b312b9d77172c33611b10aa09f2aab20e5c6f2504c43b39f0c2ad7b809e0`.
The Windows source packet at commit
`82349a975abdc104ed3213db390bbfe07aef8a52` has SHA-256
`d7aff24a04cd0a4285a0783e1bdf0de414e6ee402537d36c2ffeec43da437781`.
The Mac source packet at commit `1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`
has SHA-256 `a2ef632f525dda93c678adcda4679558a970e7b732e80b9748137113473ee79b`.

| Platform | CPU-hours | Calls | Raw report packet SHA-256 | Verification SHA-256 |
|---|---:|---:|---|---|
| Windows x64 | 4.825 | 37,156,824 | [packet](runs/WP-X1-legacy-structured-rar5-20261201/windows-reports.tar.gz) `343e081c4a978c54ffdd4177210cbcf1d8574607f66d300afaabd178fca6d92a` | [receipt](runs/WP-X1-legacy-structured-rar5-20261201/windows-verification.json) `3b3361f55299f23f1e255713e9e3a20bc1bbc9edf9c8517350971af5721a006a` |
| macOS arm64 | 5.063 | 119,389,144 | [packet](runs/WP-X1-legacy-structured-rar5-20261201/mac-reports.tar.gz) `b6fc7911ee0be1ad13fd10cf33acbb7c189e23b5d3d38cf6a1b728f1f551b314` | [receipt](runs/WP-X1-legacy-structured-rar5-20261201/mac-verification.json) `0be8b78e7897a0942143fd388fd2b048994cca2349923be4395f46bc7c5b4d40` |

The host verifier reopened both packets and checked the exact seed
inventory, all three complete target reports, unique seeds, call accounting,
zero failures and zero skipped oracles. Each platform exceeds its four-hour
structured floor. The Mac packet matched the SHA-256 printed by its runner.
The Windows scheduler's first packaging command named a Unix-only
`worker-seeds.log`; the separate local packer sealed the already completed
reports, build log, machine record and `done.txt` and verified the result.

The [source parity record](WPX1_LEGACY_STRUCTURED_SOURCE_PARITY_20261201.md)
finds no fuzz build-input change from either tested source to `4b0d34bd4`.
The later CAB read harness edits need their own input-equivalence review
before these historical target hours can be adopted by a newer integrated
candidate. Other G-REQUAL conditions remain open.
