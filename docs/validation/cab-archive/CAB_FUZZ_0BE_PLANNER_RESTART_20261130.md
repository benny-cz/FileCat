# CAB planner and writer fuzz rerun after refusal fixes

The CAB planner request-matrix review found differences in
`ArchiveCabTransformPlan`: the first overlong output name, the data-size value
in CAB-OP-04, the first replaced file named by CAB-OP-11, bounded names in
refusal text, and the order of omitted-directory samples. The fixes are in local commit
`0be46958ddc9293314582c3b67edd1fbab4a460b` (tree
`0cf5b4b2df48761b5e3fc81d630f90f8a7ae5657`). The planner test class
passes 34/34 on Windows x64 and Apple Silicon macOS. The same class passed
34/34 on Linux x64 from the clean candidate checkout, with [raw TRX](runs/WP-W5-plan-0be-linux-x64.trx),
SHA-256 `572ef1af08aa661486172b94e3c404c791369931070f7681c94af0f54959fca0`.
This is not a WP-W5 gate receipt.

The in-progress source-`9139963aafb1d02eb913b4e3a4c66b12f89d7228`
`cab-plan-assessment-long-913-1` and `cab-writer-long-913-1b` services were
stopped intentionally on 30 November after their exact test-user-owned process
IDs were checked. They used approximately 7,464.895 and 7,573.717 CPU
seconds respectively and had no crash artifacts. Their terminal status is
72, not a passing fuzz seal; neither run contributes gate credit. The other
seven source-913 services continued.

The corrected candidate was transferred to the disposable Ubuntu x64 VM by
a local Git bundle, with no push. A separate clean checkout at the commit
above built the product and harness. `prepare_fuzz_candidate_guest.py` made
image `cab-fuzz-0be` from the harness packet with SHA-256
`bd89064f20b24cff0740568dfc987a2ae3e2c377aeb2ccf72161d99b8be0eb3d`;
its product `FileCat.Core.dll` SHA-256 is
`9bc35de7a6de15ba64a0d5b8b2665bcf67990bef022aae028549a55d7f4abb97`.
The intentional `digest-canary-0be` was found and its saved two-byte input
replayed in `digest-replay-0be`.

Both clean 120-second short trials completed with exit status 0 and no crash
artifacts. `cab-plan-assessment-short-0be` used 102.714 CPU seconds; its
`class-touched`, `class-unchanged`, `class-emptied` and `rule-7` reach counts
were 3,057, 9,049, 1,166 and 1,718. `cab-writer-short-0be` used 134.070 CPU
seconds; its corresponding counts were 27, 1,984, 1,666 and 1,683, with
`raw-and-encoded` at 80. The short writer corpus has 1,740 files, above the
runner's 1,024-file reuse bound, so its long run starts from the verified
synthetic seeds. The planner long run reuses its 240-file short corpus.

`cab-plan-assessment-long-0be-1` and `cab-writer-long-0be-1` launched
with requested durations of 14,500 and 34,000 seconds. They share the VM with
seven other source-913 services, for nine libFuzzer drivers at launch. The
source-913 trust and MSZIP round-trip runs have since completed cleanly.
At launch the corrected image had no clean-run crash artifact. These runs
still need to finish, be sealed and pass the reach and CPU floors. Any
source-913 result carried forward to a later candidate needs the plan's
method-level change audit and final-corpus replay; this note grants no such
equivalence.
