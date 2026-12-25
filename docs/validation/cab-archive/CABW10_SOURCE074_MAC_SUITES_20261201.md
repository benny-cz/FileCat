# Source-074 Apple Silicon full suites

All four macOS arm64 full suites passed from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`. The pinned source packet
has SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The original four TRXs, logs, environment and success marker are sealed in
local scratch as `cab-full-suites-074-mac.tar.gz`, SHA-256
`e9eccab35bd8bdcf7ea75dc0cb4e5169291b9f6c9a8fa51dc988eabab015f035`.
The Mac ran the sequential full-suite script with SHA-256
`7c7e09c7c9f47d9dad2e585dc84046cb2fc89e728a9d3aa2a757f5cde225e38c`.

| Suite | Passed | Skipped | Failed | Original TRX SHA-256 |
|---|---:|---:|---:|---|
| Core | 12,754 | 616 | 0 | `8e4ee1d89e34e94e2a152c54438602bfdfe66d1ae324f662027e8c57f1a3fd2b` |
| App | 3,832 | 484 | 0 | `a6b7fcdacd7a776a7f9a8651e182fa744fab17bf294bf88ab62808af350bcfef` |
| Remote | 2,744 | 76 | 0 | `5836682634ee47532c840b27e0b5d29c0129034fe0b18aafb5534138f562d93b` |
| Rendering | 990 | 10 | 0 | `c799e26c38744782944cf366de36108e162f510f8ddd4b79ae19b8a3c25336bc` |

The [inventory-checked receipt](runs/WP-W10-suites-osx-arm64-074/receipt.json),
SHA-256 `d192ce58490de2d46737288c2446973319d5e614d00c3ce2ec842c46e3226ef9`,
binds the full selection, exact test assemblies, original TRX hashes, required
case outcomes, inventory SHA-256
`e07a1aea3264ec89c8b060c0d391403d9fa6bdf6b186bdd02c72c3e94bf3d2a8`,
source packet, commit and tree. The direct suite script's results were wrapped
after completion for `check-test-run.py`; the
[wrapper provenance](runs/WP-W10-suites-osx-arm64-074/provenance.json),
SHA-256 `9682ffb846e918480d0ef7d38f7afbae03f2937f0565c533160169e35d89fb95`,
names the original logs and assembly hashes. The wrapper script has SHA-256
`d4d131f2ead4b3f7706b53308192ef60756fc01faefd98af121ab1344536205e`.
Its [invocation](runs/WP-W10-suites-osx-arm64-074/machine.txt) and
[derived summary](runs/WP-W10-suites-osx-arm64-074/summary.json) are retained.
The checker parsed every original TRX result and compared it with the
registered cases; the wrapper did not change TRX bytes.

The source packet was made by Git for Windows with `core.autocrlf=true`.
Running `git archive` on the Mac with that same Git setting reproduced all
12,020 packet entries, including contents and executable bits; with the Mac's
default setting, 4,009 text entries had line-ending differences. The checker
used the reproduced setting for its exact source-packet comparison. This
configuration difference is recorded so that the receipt can be repeated.

This establishes the Mac full-suite component on this source. Windows and
Linux full suites, the Mac scale and budget selections, fuzz conditions and
independent review remain separate qualification work.
