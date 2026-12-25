# CAB trust-answer Linux fuzz floor with all 27 seeds

The `cab-trust-answer-long-5175-1` run completed on the authorized Ubuntu
`linux-x64` runner at candidate
`5175ee12762a1aebce0d70a70c4d953827612a05`. The candidate-bound harness
packet SHA-256 was
`e6f91319e722bdf1f2eac115d52248dab340cd69d45fb237305bf32c5bd670af`.
The sealed transport is retained locally at
`.tmp/storage-evidence/ubuntu/cab-fuzz-5175-cab-trust-answer-long-5175-1-evidence.tar.gz`
(5,938,112 bytes, SHA-256
`cb880f3476dfd58b27f2ce94b24ca0af0fbb9c5eb9bf61afc622dc56f39497d9`),
with a committed [sidecar](runs/WP-S1-trust-fuzz-5175-20261130/transport.tar.json).

The independent [transport verification](runs/WP-S1-trust-fuzz-5175-20261130/verification.json)
accepted the clean terminal run, canary, replay and short trial: **9,201.709
CPU seconds** (2.556 hours), 182,024,988 executions, 8,302,443 accepted,
173,722,545 refused, zero crash or slow artifacts, zero oracle skips, and all
14 required production methods. The [seed parity result](runs/WP-S1-trust-fuzz-5175-20261130/seed-parity.json)
matched all 27 image seeds byte for byte with the source-generated
[Windows seed archive](runs/WP-S1-structured-win-105-continuation/cab-trust-answer-seeds.tar.gz);
`CabSignatureTargets.cs` is unchanged between the two source commits. The
[family verifier](runs/WP-S1-trust-fuzz-5175-20261130/campaign-verification.json)
reports `floors_met: true` for `cab-signature` using the retained
[campaign list](runs/WP-S1-trust-fuzz-5175-20261130/campaign-list.json).

This closes the Linux two-hour `CABS-fuzz` target floor with the complete seed
set. The [final 136-input corpus](CABS_TRUST_CORPUS_REPLAY_CURRENT_20261130.md)
replayed on Windows and macOS without failures. Candidate input-equivalence
and the independent WP-S1 review remain before G-SIG can pass.
