# Source-913 MSZIP round-trip fuzz floor

The authorized Ubuntu x64 `cab-mszip-roundtrip-long-913-1` run ended naturally
on 30 November 2026 against candidate
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The guest sealer accepted
the image's canary, replay, short trial, 15 source-generated seeds, terminal
exit 0 and zero crash or slow artifacts. It used **10,721.390402 CPU seconds**
(2.978 hours) over 1,515,749 executions, with 1,509,079 accepted, 6,670
refused, and zero oracle skips. The [independent transport verifier](runs/WP-W9-mszip-fuzz-913-20261130/verification.json)
confirmed five required production methods and the two-hour target floor.

The sealed transport is retained only in this worktree's ignored
`.tmp/storage-evidence/ubuntu/` directory as
`cab-fuzz-913-cab-mszip-roundtrip-long-913-1-evidence.tar.gz` (6,106,158
bytes, SHA-256 `d06ede8339077c9c52e29060deacd256d988ff7a7f1f08216b1ea05b24254251`).
The [sidecar](runs/WP-W9-mszip-fuzz-913-20261130/transport.tar.json)
binds its bytes. The retained [partial campaign list](runs/WP-W9-mszip-fuzz-913-20261130/campaign-list.json)
and [campaign check](runs/WP-W9-mszip-fuzz-913-20261130/campaign-verification.json)
show this target's floor but correctly leave the complete CAB write family and
reach floors open.

From source 913 to branch `edd02b6900c131f95258c2ec28589895f75276b4`,
only `ArchiveCabTransformPlan.cs` changed among the archive production and
fuzz-harness sources. `CabWriteTargets.Mszip` does not call that planner, and
the MSZIP encoder, decoder, target oracle and seed generator are unchanged.
This is input equivalence for this target only.

The later local merge of `origin/main` at
`11d170dd43282e9edadeabbd2f1dd54b995b9fa2` adds a Core theme-setting
comment and App, UI test and documentation changes. The merged tree still
has no change to `CabMszipEncoder`, `CabMszipDecoder` or
`CabWriteTargets.Mszip` from source 913; its input-equivalence conclusion
therefore holds through that merge.

The standard corpus collector took the verified transport's long and short
corpora plus its seeds, deduplicated by content, into the retained
[592-input corpus](runs/WP-W9-mszip-fuzz-913-20261130/corpus.tar.gz), SHA-256
`d22e5cff721544ee41f780df07defd209d96df1e8317b679bcfa8561f8c30dcf`.
The [Windows replay archive](runs/WP-W9-mszip-fuzz-913-20261130/win-replay.tar.gz)
and [Apple Silicon replay archive](runs/WP-W9-mszip-fuzz-913-20261130/mac-replay.tar.gz)
contain the uninstrumented source-913 harness reports. The
[Windows verification](runs/WP-W9-mszip-fuzz-913-20261130/win-replay-verification.json)
and [Mac verification](runs/WP-W9-mszip-fuzz-913-20261130/mac-replay-verification.json)
independently matched the corpus digest, target and all 592 inputs. Each
accepted 591, refused one and found zero failures. The raw
[Windows](runs/WP-W9-mszip-fuzz-913-20261130/win-final-corpus-replay.json)
and [Mac](runs/WP-W9-mszip-fuzz-913-20261130/mac-final-corpus-replay.json)
reports are retained separately. `WP-W9` and `G-WRITE (a)` remain Planned
until the complete current-input CAB write family and reach floors pass.
