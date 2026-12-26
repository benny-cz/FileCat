# Preliminary SevenZip input-equivalence audit

The six source-17e SevenZip fuzz transports passed their original-candidate
family floor in [the historical seal](WPX1_LEGACY_FUZZ_17E_20261130.md). A
mechanical mixed-candidate check now compares their tested commit
`17e6440816a9e3a4148b3992008003341c7c3392` with the isolated local
candidate `1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`, which includes the
latest `origin/main` merge. No production SevenZip or target entry-point file
changed between those commits.

The [mixed campaign input](runs/WP-X1-sevenzip-mixed-1f77-20261130/list.json),
SHA-256 `9c7152c6ae8d729e49e55472da401d29bfd03c930f034994841215f8e7654c50`,
declares every one of the **12 changed fuzz build-input paths**, both Git blob
identities and a per-path relevance reason for each of the six runs. The
[host verifier result](runs/WP-X1-sevenzip-mixed-1f77-20261130/verification.json),
SHA-256 `3cb8ce748224265867d288d56a9fe1d4e66782cd6df67b75d8094a13bd4a33cf`,
rechecked the raw transports, exact Git diff and blob identities and reports
29.950 CPU-hours, every target and family floor met, and
`independentReviewRequired: true`. Its mechanical check proves the declaration
is complete; it does not prove each relevance reason.

The [instrumented method-name check](runs/WP-X1-sevenzip-mixed-1f77-20261130/method-reach.json),
SHA-256 `dbd812fb5fb8ab76ec3ce719b8973859d171d5bac2ec5c738eb4106d01217018`,
found no method name matching the changed production type names in any of the
six run reports (257, 282 and 977 instrumented methods per target,
respectively). This supports the stated target reach, but unexecuted paths and
the call graph still require independent review. This is a preliminary audit
for candidate 1f77; a later final candidate needs its own exact diff check.
`G-REQUAL` remains open for that review, other families, platform mutation and
replay, and package bundles.
