# Second-tuple LZX validation at source d67

The second scheduled tuple, `(4,8,32; 48/2; 2048/4)`, was measured from the
clean local branch commit `d67d65b9cad82660e51f50d3d1bb4b124507ab87`,
tree `2712898c583f642b1c181806a334ed9724257eea`, on Windows x64. The Git
source packet SHA-256 is
`3449e1b6736240215be3bbbe8d6854f2804b9fe0c113bae12534789606312c40`.
The benchmark DLL SHA-256 was
`4cda91d4c1eac402a1af8d31323579b692d07e687fbd36f8f51cded88865dbc9`;
its Writing DLL SHA-256 was
`89441e7aa34f3c28aaccccb9bb681a76893798a56e06ff2478209d269e537017`.
The input record SHA-256 was
`91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`.

The [28 size reports](runs/WP-L5-tuple2-d67-20261201/size/) cover every window
15–21, both levels and both layouts. The 98 CABs remain in the local matrix
packet, SHA-256
`34f203efbbcc01564e137b6dc96b08e1b6bf4e2ce75e0095135c11773b886dd6`.
The largest Best solid and per-file payload ratios against the pinned makecab
reference were **0.99716531** and **0.99646403**; the largest Normal solid ratio
was **1.00093607** against a 1.05 limit. The benchmark checked the input hashes,
CAB framing, decoded contents, reference binary hashes and metadata for each
case. Its largest process working set was 130,457,600 bytes and longest idle
interval 1.085 seconds.

The [Windows extractor receipt](runs/WP-L5-tuple2-d67-20261201/windows-extractors.json),
SHA-256 `128bcd37f63d53a5352c32e4f19707eb8c157775b611ab343aeb5cb1af932128`,
records 392/392 successful extraction and content-hash checks by `expand`,
`extrac32`, Explorer and 7-Zip. The [Ubuntu bsdtar receipt](runs/WP-L5-tuple2-d67-20261201/ubuntu-bsdtar.json),
SHA-256 `5848c4bec2ad675ae4ce6fe4589b30727d3a84913326e30f3446f302544fa381`,
records 98/98 successes with bsdtar 3.7.2/libarchive 3.7.2. The Ubuntu verifier
checked the transferred packet hash before extraction. All five independent
extractor routes therefore agree with the frozen corpus.

The [separate speed reports](runs/WP-L5-tuple2-d67-20261201/speed/) and
[synthetic reports](runs/WP-L5-tuple2-d67-20261201/synthetic/) passed the Best
solid speed limit (42.96875 processor seconds, 1.1795 s/MiB against 2), and
both levels' per-input speed limits. The worst Best input was 1.8854 s/MiB
against 3; the worst Normal input was 0.6944 s/MiB against 1.5. The memory
test reported **72,198,228** retained array bytes against the 83,886,080-byte
cap. The complete speed matrix's largest process working set was 130,564,096
bytes, and its longest idle interval was 0.378 seconds.

The separate Normal solid run took **20.859375 processor seconds**, above its
**18.215203-second** limit, although the size-matrix run of the identical CAB
had taken **15.84375 seconds**. Three fresh [Normal solid repeats](runs/WP-L5-tuple2-d67-20261201/repeats/)
took 22.609375, 18.453125 and 18.296875 seconds. The CAB SHA-256 was
`e0026c0bccf1c233fbfb7145eb81fd030ef8ebae6b78e8a6ee7b97bbfba51407`
in every attempt. The cause of the timing variation has not been established;
the failed attempts are retained.

A further [repeat with only this task's four Ubuntu fuzz services frozen](runs/WP-L5-tuple2-d67-20261201/repeats/vm-frozen-w21-normal-solid.json),
SHA-256 `1c65f1839ae3719c72b70644b1000d01842154622160488728873ca3b3bf9a62`,
took **21.09375 processor seconds** and again missed the bound. The four services
were thawed immediately after the run. This repeat used the same d67 production
source and corpus but a rebuilt benchmark DLL SHA-256
`7fda7ca3eb11d7340488de95e5b0d851b0047c803662b0b725eb83451a4167e5`
and Writing DLL SHA-256
`e7e826f2530ef9f2578be7f02b7b3f9cc2883efb41106c75a02a6ca9234a7cb5`.
Its CAB payload length was the same 11,763,286 bytes. The separately running
Windows test worker was left untouched, so this is not an exclusive-host result.

The [Windows determinism TRX](runs/WP-L5-tuple2-d67-20261201/windows-determinism.trx),
SHA-256 `9d004de07cf312aea192276c91374996786ca7b6a2b0`, records one pass and zero
failures in 14 minutes 12 seconds. The test re-encoded every built-in and frozen
corpus input twice for both levels and all seven windows against the updated
second-tuple payload pins. This run used the d67 production source with the
test-only pins edited in the worktree; cross-platform runs from the committed
pin revision remain pending.

The [complete gate receipt](runs/WP-L5-tuple2-d67-20261201/gates-attempt1.json),
SHA-256 `29cb482acced940295c5f45c76a2a9f4472f0bf757ad360e5d11e40d353df489`,
reports G-LZX-1 through G-LZX-4 true and **G-LZX-5 false**. The second tuple
is not selected for production on this evidence. A narrow cancellation-counter
trial preserved the cabinet bytes but did not improve a repeat timing run; it
was reverted without a commit.
