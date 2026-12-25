# CAB read fuzz oracle rebase

Source `5a12d00f419722797c2a8501df8cd71b93110d29` is the first Ubuntu
candidate with the corrected `CAB read` target oracles. It follows the
historical source-913 runs recorded in the ledger. Those runs remain useful
for paths whose production and oracle inputs did not change, but they do not
qualify the corrected read-family seal by themselves.

The source change bounds PE certificate-table inspection to eight examined
entries, including malformed entries. The signature target now sends mode 0
through the shared signature reader and mode 2 through a PE certificate
table; its two-entry and nine-entry seeds exercise the PE path. The header,
reader, set, Test, inspector and MSZIP targets now check their complete
`TESTS.md` §6.2 oracle contracts. The LZX token target now accepts a bounded
block and token grammar and compares the decoder with an independent window
and translation model. The subsequent verifier-only commit
`0784019fff9398c91aa95e2ce125d2cda6f7d50a` checks the nine-entry seed
when comparing independently generated signature corpora.

The source packet has SHA-256
`3221af6bc60458a049e5b232b315abcedd0aeada91e3aa3c76430d44e56ef831`.
The Ubuntu clean image's instrumented `FileCat.Core.dll` and
`FileCat.Archives.dll` have SHA-256
`f73b9a093ee95d2734ded5b24e39fe016c5c95d2c7885f9990bdfef1a889e5b4`
and `2fbe4a75accdc5230668143beff29e79c3d0c69fdac4074d0931fe78dc2810f`.
Its test-only digest canary exited 77 with one crash artifact; replaying the
same input in the clean image exited 0 with no artifact. The source image and
runs are retained on the authorized disposable Ubuntu VM under
`{linux-home}/FileCatValidation/archive-writing-42829297/cab-fuzz-read-5a12/`.

The first 120-second clean trials are checkpoints, not the two-hour target
floors. All completed with terminal status 0, no artifacts and zero skipped
oracles:

| Target | Calls | CPU seconds | Required reach at this checkpoint |
|---|---:|---:|---|
| `cab-lzx-tokens` | 206,075 | 105.331 | verbatim 85,661; aligned 40,475; raw across frames 4,043; odd raw end 481; E8 changed 9,438 |
| `authenticode-signature` | 214,948 | 106.763 | — |
| `cab-inspector` | 648,054 | 99.062 | — |
| `cab-mszip-decoder` | 124,432 | 100.058 | history 238 |
| `cab-test` | 5,943 | 105.088 | damaged 4,380; checked 1,240; decoded only 60 |
| `cab-set` | 421,666 | 92.779 | split joined 120 |
| `cab-header` | 1,342,672 | 103.902 | — |
| `cab-lzx-decoder` | 6,319 | 91.327 | — |

The first `cab-reader` short trial instead exited 77 after 3,785 calls and
retained a 219-byte input (SHA-256
`384799a8ebe0298b4fd897295b1d2cc43487dfa8ab1405ab48af73a7f3ee812d`).
It found an oracle error: a zero-length member with a large folder offset
yielded no bytes, yet the oracle compared that offset with the folder's
block capacity. Source `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`
limits the capacity check to nonempty members and adds a named regression
seed. The exact crash input and the new seed both replay as accepted with
zero skipped oracles in the rebuilt Windows harness. A separate 20-second
Windows mutation trial completed 2,144 calls with no finding. The source-5a12
reader trial is a finding, not qualifying evidence.

The separate Ubuntu reader image is bound to source `1e2ee6931` and packet
SHA-256 `745053f3836fd87b5315c6f18d55e2868728e053251c63e5dcc3211c73c0aa18`.
Its instrumented clean Core and Archives assemblies have SHA-256
`f006405f751d0ac2689d218e7deb517701211df32ed4d23e5b14e3bd5f996e8d`
and `a440a8c666fbd1a7dcfe97496950d5b680b0870e008866e795d009b0cef7fd65`.
It carries the 18 generated reader seeds plus the exact crash input. Its
test-only canary exited 77 with one two-byte artifact, and clean replay of
that artifact exited 0 with none. The fixed Ubuntu reader short trial passed
4,813 calls and 85.572 CPU-seconds, with terminal status 0, no artifacts,
zero skipped oracles and `folder-cache` reach 18. Its long continuation has
started. The source diff from 5a12 to 1e2 changed only the reader harness
path among fuzz build inputs; final mixed-candidate equivalence still needs
review. The [exact Git input-diff receipt](runs/G-READ-oracle-rebase-20261201/input-equivalence-5a12-to-1e2.json),
SHA-256 `7d15d4169f118124a2f08b2e371d015ce08c346bec5c261b30afcf9781011549`,
binds both source blobs and sets `independentReviewRequired: true`; its
declaration is not that review.

Longer clean runs have been started for all nine targets. The sealed family
receipt, mixed-candidate input review, corpus parity and cross-platform
replay are still in progress. The gate remains **Planned** until its
independent review and the other G-READ conditions are complete.

The first long-run launch attempts for `cab-test` and the corrected
`cab-reader` stopped before the fuzz driver started: their 120-second
mutation corpora exceeded the runner's 16 MiB reuse-copy budget. Their
replacement run IDs end in `-2` and start from the complete pinned synthetic
seed directories. No CPU time from the refused launches is counted.
