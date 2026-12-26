# TAR structured mutation on Windows and Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The ten-format TAR structured target set completed on both platforms. Each
run used the seed archive SHA-256
`67534eea4ef58877fd354cdae6c0cc2cd58465e785e9beed853ebb0ddb2166b1`,
retained [with the reports](runs/WP-X1-legacy-structured-tar-20261201/seeds.tar.gz).
The Windows source packet SHA-256
`d7aff24a04cd0a4285a0783e1bdf0de414e6ee402537d36c2ffeec43da437781`
binds commit `82349a975abdc104ed3213db390bbfe07aef8a52`; the Mac packet
SHA-256 `a2ef632f525dda93c678adcda4679558a970e7b732e80b9748137113473ee79b`
binds commit `1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`.

| Platform | Targets | Process CPU-hours | Calls | Raw reports SHA-256 | Verification SHA-256 |
|---|---:|---:|---:|---|---|
| Windows x64 | 5 | 5.573 | 87,176,400 | [a0801b8b](runs/WP-X1-legacy-structured-tar-20261201/windows-reports.tar.gz) `91cc6708b55328a0953e1a4949ca6fcf04933666d41caf3a7da3cbd92496a4ff` | [4d7a462a](runs/WP-X1-legacy-structured-tar-20261201/windows-verification.json) `ecae014d2537a884ef5bd9d7d5ad7664babb3bd043032785b4a8ecb0d4ead7b5` |
| macOS arm64 | 5 | 9.370 | 193,479,623 | [6eac8e4c](runs/WP-X1-legacy-structured-tar-20261201/mac-reports.tar.gz) `71aeb3c56641f1428182dde1ec463f8b525ab25a0c5b6c5cef26196351ac2e22` | [1914c2f3](runs/WP-X1-legacy-structured-tar-20261201/mac-verification.json) `bd6dadab4cbddf2df483d3dd3f78cfff631e7d765b796bbd8a3c6c3594ee5925` |

`verify_structured_lanes.py` checked the source and seed hashes, all five
targets (`create-inputs`, `member-keys`, `tar-strict`, `update-changes`,
`verify-output`), and each seed inventory. It found zero failures and zero
skipped oracles. Each platform exceeds the four-hour structured floor. The
Windows scheduler initially requested a Unix-only `worker-seeds.log`, so the
first archive command reported an error. The retained Windows packet was
repacked from the unchanged, completed terminal reports with the Windows
machine record, build log and `done.txt`; independent verification passed.

The [source parity receipts](WPX1_LEGACY_STRUCTURED_SOURCE_PARITY_20261201.md)
find no changed fuzz build inputs between either tested source and the
source-91f production/harness candidate. These TAR lanes meet their platform
structured component. Other ten-format structured lanes, native family floors,
package bundles and independent reviews remain open; G-REQUAL stays Planned.
