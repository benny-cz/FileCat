# Candidate 913 fuzz timeout and replay

On 30 November 2026 at 13:11 CET, four source-`9139963aafb1d02eb913b4e3a4c66b12f89d7228` Ubuntu libFuzzer runs ended with `-timeout=2` artifacts: `cab-trust-answer-long-913-1`, `cfb-msi-long-913-1`, and both `pe-cabinet-locator-long-913` runs. Four older candidate-5175 services also failed in the same second. The 12-vCPU VM had 17 fuzz services running before the event; the load average observed immediately afterward was 24.51. Systemd reported `70/SOFTWARE` for the four candidate-913 runs. None of these interrupted runs is a campaign seal.

The four saved inputs are retained under [the incident bundle](runs/WP-E2-fuzz-913-timeouts-20261130/). The same candidate checkout's **uninstrumented** Release harness replayed them on Linux x64:

| Target | Inputs | Accepted | Refused | Failures | Replay report SHA-256 |
|---|---:|---:|---:|---:|---|
| `cab-trust-answer` | 1 | 0 | 1 | 0 | `97905b98bf9b466b087c1f1486ef1acaaa11554a14f5527f9f40484400643b3c` |
| `cfb-msi` | 1 | 0 | 1 | 0 | `f60bd6489250e1df2e2271e8a915b5a0c0d0df571eec82efd21cdb1844d18bb3` |
| `pe-cabinet-locator` | 2 | 2 | 0 | 0 | `f5712c0b4f7403165d5138a64a9c859b729d0d4747b178e6c0864b3108142066` |

The simultaneous event and VM load point to scheduling contention, but an uninstrumented replay does not establish that the instrumented target always completes within two seconds. The source-913 short trials and canary remain clean. The four failed runs and three short-running source-913 services were stopped. A source-5175 scheduler was still launching further services; it and its four new services were stopped. The two source-17e schedulers were also stopped while their six active runs, with substantial accrued CPU, continue independently. Two fresh host-reader runs (`-913-3`, `-913-4`) and one PE locator run (`-913-3`) then started at lower concurrency; they have no seal yet. Candidate 913 still needs clean target seals, reach counters, and cross-platform corpus replays before G-EMB (c) or G-SIG (c) can pass.
