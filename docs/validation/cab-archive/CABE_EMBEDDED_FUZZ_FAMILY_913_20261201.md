# Source-913 embedded CAB fuzz family

Four clean Ubuntu `linux-x64` runs at source commit
`9139963aafb1d02eb913b4e3a4c66b12f89d7228` now cover all three embedded
targets. The [campaign list](runs/G-EMB-fuzz-913-20261201/campaign-list.json)
(SHA-256 `b7860bf77d608b04c01d01181eb5a8ff5342520e36be38c13dcab5d1e56d6df6`)
names the PE locator, CFB/MSI and two host-reader runs. Its
[independent transport verification](runs/G-EMB-fuzz-913-20261201/campaign-verification.json)
(SHA-256 `229953410fc2e13f3d938a4885f3ea9a4e9f21f0c5f8a03322456ca2084cf602`)
reopened all four raw transports, checked their clean terminal state, canary,
short trial, instrumented production methods and source image, and reported
**24.441 CPU-hours**, above the 24-hour family floor.

| Target | CPU-hours | Required reach represented |
|---|---:|---|
| PE cabinet locator | 7.938 | Resource, overlay and host budget |
| CFB/MSI | 6.283 | Package stream |
| Embedded host reader, two runs | 10.220 | Resource, overlay, package stream and external cabinet |

All three target floors exceed two CPU-hours. The family campaign has zero
crash or slow artifacts and zero oracle skips. Its combined reach counts are
`host-external` 6,043,183; `host-overlay` 105,510,948;
`host-resource` 8,991,100; `host-budget` 107,194; and
`host-stream` 22,282,022, each above 1,000. The CFB/MSI run's retained
[sidecar](runs/G-EMB-fuzz-913-20261201/cfb-msi-transport.tar.json)
binds its 6,782,250-byte raw transport at SHA-256
`006345a148a70e12c2c06346c036cd031298e2259e2333b032c9e0865cef589a`.
Its [single-run verification](runs/G-EMB-fuzz-913-20261201/cfb-msi-verification.json)
and [seed parity](runs/G-EMB-fuzz-913-20261201/cfb-msi-seed-parity.json)
matched all five source-913 image seeds with the independently built Windows
archive at SHA-256
`7bc3524cf1434e99ecc0b5f276ea68f71b458c4230762a43b5eff829940d92e7`.
The raw transports remain in this worktree's ignored
`.tmp/storage-evidence/ubuntu/` store.

The [source-91f mixed-candidate declaration](runs/G-EMB-fuzz-913-20261201/mixed-candidate-91f-list.json)
(SHA-256 `b383045f7dff1bfc4e371620f66ef58d71db0dbe2009d1bf1cb6df7addef7ccf`)
binds each run to the seven changed fuzz build-input paths and their exact Git
blobs. Its [mechanical verification](runs/G-EMB-fuzz-913-20261201/mixed-candidate-91f-verification.json)
(SHA-256 `9c39daa772e7e4d675342800a08fc631e3c2780c957001d6a56ae585339fd744`)
reports `floors_met: true` and `independentReviewRequired: true`. The source
changes do not enter the embedded read paths according to the declaration;
the new optional MSI fixture branch defaults off, and the image's embedded
seeds match the current generator byte for byte. An independent reviewer must
accept those target-specific call-graph reasons before the historical hours
qualify source 91f or a later candidate.

The [final corpus](runs/G-EMB-fuzz-913-20261201/corpus.tar.gz)
(SHA-256 `450a8e6c1b4f1bd7f53f54122cd8247c52368025d322cc8ebcc805e1fb0a6326`)
contains 5,551 distinct inputs and 68,280,785 input bytes across the three
targets. The [archive verification](runs/G-EMB-fuzz-913-20261201/corpus-verification.json)
checked each content-addressed blob and target manifest. Apple Silicon replay
passed on the source-91f harness: the [Mac packet](runs/G-EMB-fuzz-913-20261201/macos-replay.tar.gz)
(SHA-256 `4a6e6101dc412aab78a1c5f065aaea3ff54607f66882da9b64d03d8751c91ad5`)
and [independent replay verification](runs/G-EMB-fuzz-913-20261201/macos-replay-verification.json)
(SHA-256 `f87f89e684dab1e871fcb6884cc0bbefdb1d74b2d2a733beeb9fa50ae103c8f`)
match all 5,551 inputs and their target digests with zero failures on
`osx-arm64`. The packet binds the source archive, harness binary and corpus
SHA-256 values in `machine.txt`. The [Windows packet](runs/G-EMB-fuzz-913-20261201/windows-replay.tar.gz)
(SHA-256 `90fc7468148c66a95b44ad5187e31d558b786022f7334a6b0aeeae9a6c34bed8`)
and [independent replay verification](runs/G-EMB-fuzz-913-20261201/windows-replay-verification.json)
(SHA-256 `a200d3ed2108f78306bc28ffe3b595976a98c91dc9261114d97fa5e7d4f32c6a`)
likewise match all 5,551 inputs and target digests with zero failures on
`win-x64`. The two replay reports have identical per-target accepted and
refused counts. Independent acceptance of the source-91f input-equivalence
declaration remains; G-EMB (c) stays Planned.

## Current-source binding

The [source-4b0d mixed-candidate declaration](runs/G-EMB-fuzz-913-20261201/mixed-candidate-4b0d-list.json),
SHA-256 `93ac0993218ecc796475483c2bb493fa6789ff16969d8864e39ce05636ee83f9`,
binds the same four source-913 transports to current source
`4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. The
[mechanical verification](runs/G-EMB-fuzz-913-20261201/mixed-candidate-4b0d-verification.json),
SHA-256 `990175ce965bf49b9af44da4fcddadb94e2cbe197b055badc8099d9ebd519c60`,
reopened all four raw transports, rechecked the exact seven changed build
inputs and blob identities, and reports `floors_met: true` at 24.441 CPU-hours.
It also reports `independentReviewRequired: true`; the target-specific
equivalence reasons still need independent acceptance. The
[source-91f-to-4b0d parity receipt](runs/G-EMB-fuzz-913-20261201/replay-source-parity-91f-to-4b0d.json),
SHA-256 `2488f342ffe5a3ef572e947d4eebeddd46ce92c66645c9825eccc401702f2cfa`,
finds no further changed fuzz build input across the 21 later paths, so the
Mac and Windows final-corpus replays exercise the current source's inputs.
G-EMB (c) remains Planned pending the independent review.
