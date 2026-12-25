# CAB host-reader fuzz timeout, 30 November 2026

Candidate `5175ee12762a1aebce0d70a70c4d953827612a05` ran
`cab-host-reader-long-5175-2` on the authorized Ubuntu x64 machine. After
7,469.518365 processor seconds and 60,116,992 inputs, libFuzzer saved a
20,496-byte timeout input and exited 70. This is a finding, so none of this
run's CPU time counts toward the campaign floor. The [original result](runs/CAB-FUZZ-host-reader-timeout-5175-2/result.json.gz)
is a deterministic gzip copy of the 4,689,113-byte JSON (uncompressed SHA-256
`918f3675fac7bf6b2f850a6152e5b1951ed09057aa85714e82e13f7603b25f7e`;
compressed SHA-256 `931cc61b4a2ad3f6b72b2a8b61451142a461a08e7b1f0413ad732cd925a151e6`).
The [driver log](runs/CAB-FUZZ-host-reader-timeout-5175-2/driver.log.gz) has
compressed SHA-256 `7ddaac8f9d0eef4067107b0736ac514ce1658e2199f75c60b1a300eaea4081b4`.

The [saved input](runs/CAB-FUZZ-host-reader-timeout-5175-2/input.bin) has SHA-256
`e7bf9522012d9366f63a585f9b95615345b396940d33d46d6bdd4a0879b3fc53`.
It [replayed once](runs/CAB-FUZZ-host-reader-timeout-5175-2/replay-10s.log)
under a 10-second limit in 126 ms, then [replayed ten times](runs/CAB-FUZZ-host-reader-timeout-5175-2/repeat-2s.log)
under the original 2-second limit in 141 ms total. Both replay commands exited
zero with no new artifact. This does not erase the failed long run; it shows no
repeatable reader stall from the retained input under these replay conditions.

The long run's command used `-timeout=2`. `TESTS.md` §6.3 requires 10 seconds
for `cab-host-reader`. The source runner omitted it from the 10-second class.
The same table assigned `cab-strict-catalog` and `cab-plan-assessment` 10 seconds
although the plan requires 2. Commit `c97ec6508` corrects all three classes
and pins every CAB timeout in `test_fuzz_timeout_classes.py` (2/2 passing).
Future runs must use the corrected runner. A clean replacement and source/input
equivalence review are required before this target or its family can pass.
