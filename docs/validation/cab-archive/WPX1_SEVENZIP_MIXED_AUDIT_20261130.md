# SevenZip historical fuzz input audit at candidate 5c108

The six sealed Ubuntu `linux-x64` SevenZip transports tested commit
`17e6440816a9e3a4148b3992008003341c7c3392`. The
[mixed-candidate declaration](runs/WP-X1-legacy-fuzz-17e-20261130/sevenzip-mixed-candidate-5c108-list.json)
(SHA-256 `59db6770d1bb7735687acf2be65d8e70e19ce8df612a3dc1e5c79ebca55e7044`)
compares that source to local candidate
`5c1081ac7f8c58a92f8388eb2fb94d4d4256a742`. For every run, it records
the exact 12 changed fuzz build-input paths, their before/after Git blob IDs
and a target-specific reason that the change does not enter the SevenZip
strict, password or writer call graph. The changed code is CAB embedded and
LZX logic, the CAB transform plan, UI command/listing behavior, a theme XML
comment and the embedded MSI fixture helper. The SevenZip writer target calls
`ArchiveSevenZipTransformPlan` and its own format reader; the three SevenZip
target dispatch arms do not call the changed CAB or UI paths.

The [mixed-campaign verification](runs/WP-X1-legacy-fuzz-17e-20261130/sevenzip-mixed-candidate-5c108-verification.json)
(SHA-256 `798ab88c1b18753f1a44be06a7f51e93881b0d158d5460771f5c08b5dbf0397a`)
rechecked all six raw transports and the exact Git diff. It reports
`floors_met: true`: **29.950 CPU-hours** for the family, with 10.861 for
`sevenzip-strict`, 10.252 for `sevenzip-password` and 8.837 for
`sevenzip-writer`. It also reports `independentReviewRequired: true`. The
verifier checks declaration identity and completeness, not the truth of each
call-graph rationale. An independent implementation reviewer must accept the
target-specific equivalence before these hours qualify the final candidate.

The [source-91f declaration](runs/WP-X1-legacy-fuzz-17e-20261130/sevenzip-mixed-candidate-91f-list.json)
(SHA-256 `1b8a1caeaae931a901c49b85ddd36f5a88e9aca2aec8caf17a01f0a10f734f95`)
updates all six runs to the source used by the final-corpus replay. Its
[mechanical verification](runs/WP-X1-legacy-fuzz-17e-20261130/sevenzip-mixed-candidate-91f-verification.json)
(SHA-256 `5e05a9f6d3b7c767ee9e6a461504b4f7fb3e764f5651722ee415b61b3398666f`)
rechecked the six raw transports and all 12 changed build-input blob pairs per
run. It again reports 29.950 CPU-hours and `floors_met: true`, with
`independentReviewRequired: true`. Subsequent source changes require another
exact-diff audit. G-REQUAL remains Planned.

The [source-17e final corpus](runs/WP-X1-legacy-fuzz-17e-20261130/corpus.tar.gz)
(SHA-256 `3cec0985a298e34c515ea9cb4dfdf42adedd70cb1e3cabe4b3dc0d4a9146f76f`)
was collected from all terminal clean runs and source-generated seeds of the
three SevenZip targets. The independent [archive verification](runs/WP-X1-legacy-fuzz-17e-20261130/corpus-verification.json)
checked each blob against its content-addressed name and each target against
the manifest: 42,841 files and 6,372,664 input bytes in total.

The [Apple Silicon replay packet](runs/WP-X1-legacy-fuzz-17e-20261130/macos-replay.tar.gz)
(SHA-256 `7a2b4fe700c1e7c61f343bfc9b220e07d094125f0a9ea0b37bb8de8d4940c77f`)
contains the terminal reports and runner details for the source-91f harness on
`osx-arm64`. The [independent replay verification](runs/WP-X1-legacy-fuzz-17e-20261130/macos-replay-verification.json)
matched the sorted-name and content digest of every target to the retained
corpus: 196 password, 178 strict and 42,467 writer inputs; 42,841 total,
zero failures. The source archive and harness SHA-256 values are in the packet's
`machine.txt`.

The [Windows replay packet](runs/WP-X1-legacy-fuzz-17e-20261130/windows-replay.tar.gz)
(SHA-256 `2c28b139f1f41173824530ff96e8760696db15b0bd97339315d20c22f69ff7cf`)
and [independent verification](runs/WP-X1-legacy-fuzz-17e-20261130/windows-replay-verification.json)
(SHA-256 `c3564d64c279e817cd306f285edf3cef89137388607281197ba8e8e99bfd2f48`)
also matched all 42,841 target inputs and digests with zero failures on
`win-x64`. Every target's accepted and refused counts equal the Apple Silicon
replay. The packet binds the source-91f harness binary and corpus SHA-256 in
`machine.txt`. The independent source-equivalence review and other G-REQUAL
conditions remain open; the two replays alone do not complete G-REQUAL.
