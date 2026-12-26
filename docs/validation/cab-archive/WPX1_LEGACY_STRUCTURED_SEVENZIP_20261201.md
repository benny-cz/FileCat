# SevenZip structured mutation on Windows and Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

Both platforms completed the `sevenzip-password`, `sevenzip-strict` and
`sevenzip-writer` structured targets with the same
[frozen seeds](runs/WP-X1-legacy-structured-sevenzip-20261201/seeds.tar.gz),
SHA-256 `8b9f722fc637b35f6843dda39958279c6d94ebf171e4e6cd6eed6b09a3ff2279`.
Windows used source `82349a975abdc104ed3213db390bbfe07aef8a52` and source
packet SHA-256 `d7aff24a04cd0a4285a0783e1bdf0de414e6ee402537d36c2ffeec43da437781`.
Apple Silicon used source `1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`
and source packet SHA-256
`a2ef632f525dda93c678adcda4679558a970e7b732e80b9748137113473ee79b`.

| Platform | Process CPU-hours | Calls | Raw report packet SHA-256 | Host verification SHA-256 |
|---|---:|---:|---|---|
| Windows x64 | 4.767 | 75,909,912 | [reports](runs/WP-X1-legacy-structured-sevenzip-20261201/windows-reports.tar.gz) `38e38418c0106d74d6e0ab14735044e44c6e9064285c94e4f08e1e4cc28fc604` | [verification](runs/WP-X1-legacy-structured-sevenzip-20261201/windows-verification.json) `28697cdef06246af63dbef9043f7ac55a53943ef4655c7d4c3f09b2e5b5599ac` |
| macOS arm64 | 5.260 | 161,989,727 | [reports](runs/WP-X1-legacy-structured-sevenzip-20261201/mac-reports.tar.gz) `0352b3c4acab1bd41cf7453dfe8f9df8886239a3024db5b4c9b14d5b72fc05dc` | [verification](runs/WP-X1-legacy-structured-sevenzip-20261201/mac-verification.json) `b057f7dee114fd1fb5e76fb593821c1c2cbd654c98df8b73b11ae24f674349fe` |

The host verifier reopened each packet and checked the three terminal reports,
exact seed inventories, call accounting, unique random seeds, zero failures
and zero skipped oracles. Each platform exceeds the four-hour structured
floor. The Windows scheduler's first archive command referenced a Unix-only
`worker-seeds.log`, so the packet was repacked from the unchanged, completed
reports with its machine record, build log and `done.txt` before independent
verification.

The [source input parity receipts](WPX1_LEGACY_STRUCTURED_SOURCE_PARITY_20261201.md)
find zero changed fuzz build inputs from either tested source to source 4b0d.
The later harness correction changes the CAB signature read target, outside
these SevenZip targets; its target-specific equivalence belongs in the final
mixed-candidate review. Other G-REQUAL family and package conditions remain
open.
