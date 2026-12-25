# Ten-format structured source parity

The legacy structured lanes use the source packet from commit
`1f77ea36f9e925b9dc57da8e1e80f4b5b404e76a`. The
[exact Git diff check](runs/WP-X1-legacy-structured-1f77-20261201/source-parity-91f.json)
(SHA-256 `4157b132347813480f88551a377ed2a57cc245dda0c49e019ca74bfb17d5cb37`)
compares it with the source-91f harness used for current corpus replays. It
reports 65 changed paths, **zero changed fuzz build inputs** and
`independentReviewRequired: false`. Production libraries, linked fixtures,
fuzz harness and the Unix structured runner are unchanged across that diff.
The later Windows runner edit rejects an already occupied work directory; the
strengthened verifier also rejects skipped oracles. Neither changes the
structured target behavior.

This check can bind source-1f77 Mac structured reports to the
source-91f production and harness inputs when each lane's raw report packet
passes its own verification. It does not qualify older native fuzz campaigns
or a future commit that changes build inputs. G-REQUAL remains Planned until
the required family floors, platform lanes, package bundles and independent
reviews are complete.

The Windows legacy lanes use an earlier source packet at
`82349a975abdc104ed3213db390bbfe07aef8a52`. Its separate
[exact Git diff check](runs/WP-X1-legacy-structured-1f77-20261201/source-parity-win-823-to-91f.json)
(SHA-256 `222ed4c3d34fb920f8789048273d85d4612140a5137d5a33cfb7a8e8bd4078f5`)
compares source 823 with source 91f across 56 changed paths. It also finds
zero changed fuzz build inputs and requires no independent input-equivalence
review. The completed [TAR structured lanes](WPX1_LEGACY_STRUCTURED_TAR_20261201.md)
retain both platform report packets and independent verification.

## Current source check

The exact diff check was repeated against current production source
`4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. The
[Mac source parity receipt](runs/WP-X1-legacy-structured-1f77-20261201/source-parity-4b0d.json),
SHA-256 `38545a09359e97e5487c2de05f0c914a7af7c6952da6fa2b3400fa5133e7173b`,
finds 83 changed paths from source `1f77ea36f` and zero changed fuzz build
inputs. The [Windows source parity receipt](runs/WP-X1-legacy-structured-1f77-20261201/source-parity-win-823-to-4b0d.json),
SHA-256 `b6385bfd8fd3d9d4d74f5802a693bec9ea1c02ffa2d00a1efe95c2d97ebec258`,
finds 74 changed paths from source `82349a975` and zero changed fuzz build
inputs. Both receipts have empty declarations and
`independentReviewRequired: false`. They bind the existing structured target
reports to unchanged fuzz build inputs on the current source, subject to each
family's report and floor verification. This does not substitute for the
remaining G-REQUAL platform, package and review conditions.
