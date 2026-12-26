# Compressed-format structured mutation on Mac and Windows

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The compressed-format structured target set includes `bzip2-strict`,
`gzip-strict`, `standalone-streams` and `zstd-strict`. Both platforms used the
same [seed archive](runs/WP-X1-legacy-structured-compressed-20261201/seeds.tar.gz),
SHA-256 `ea3e48ab8b1642b99da43a7dfed31e31041280db80a404d183dd9bed52f36247`.
The Windows source packet SHA-256
`d7aff24a04cd0a4285a0783e1bdf0de414e6ee402537d36c2ffeec43da437781`
binds commit `82349a975abdc104ed3213db390bbfe07aef8a52`; the Mac packet
SHA-256 `a2ef632f525dda93c678adcda4679558a970e7b732e80b9748137113473ee79b`
binds commit `1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`.

| Platform/pass | CPU-hours | Calls | Raw reports SHA-256 | Verification SHA-256 | Four-hour floor |
|---|---:|---:|---|---|---|
| macOS arm64 | 6.524 | 426,330,503 | [reports](runs/WP-X1-legacy-structured-compressed-20261201/mac-reports.tar.gz) `db932890b93b7e3d92b9f8867d3a8b6baccdc562b777663269fa77cce9c98043` | [verification](runs/WP-X1-legacy-structured-compressed-20261201/mac-verification.json) `f6782b389ff90a8f268dc81f9872d79ed74f3079808d3edc9e402efbacaf3e56` | Passed |
| Windows x64, pass 1 | 3.817 | 144,759,286 | [reports](runs/WP-X1-legacy-structured-compressed-20261201/windows-pass1-reports.tar.gz) `56ce02829789b5e68f10f4376addeb0081204fb2430f4dab217c6ad2f14f2c34` | [zero-floor verification](runs/WP-X1-legacy-structured-compressed-20261201/windows-pass1-verification-partial.json) `de3ba65ea373fd41e752758e97e42a49a8f672abced6ba99c72820c70ca49834` | Clean component |
| Windows x64, passes 1 + 2 | 4.611 | 174,944,591 | [pass 2 reports](runs/WP-X1-legacy-structured-compressed-20261201/windows-pass2-reports.tar.gz) `dc678761ee2f23efb3795f01f611761b66854e9e7c3c2ff93b2592e1fe950ce4` | [combined verification](runs/WP-X1-legacy-structured-compressed-20261201/windows-combined-verification.json) `c8b8647e9644266c92fd51d87de07c692e3ed30864f4f1696ea8c040a17949c2` | Passed |

`verify_structured_lanes.py` checked the four complete target reports, exact
seed inventories, unique random seeds, call accounting, zero failures and zero
skipped oracles. Both platforms exceed the per-RID four CPU-hour floor. The
Windows continuation added 0.794 CPU-hours across all four targets. The
Windows scheduler's first archive command referenced a Unix-only
`worker-seeds.log`, so the first packet was repacked from the unchanged
completed reports, machine record, build log and `done.txt` before verification.

The [source parity receipts](WPX1_LEGACY_STRUCTURED_SOURCE_PARITY_20261201.md)
find no changed fuzz build inputs between either tested source and the
source-91f candidate. The Mac and Windows compressed structured components
have passed. Other ten-format qualification work remains open; G-REQUAL stays
Planned.
