# FileCat 1.1.0 — CAB reading and writing dependencies

This draft tracks the CAB gate work for 1.1.0. All five reading conditions passed, including G-READ (a)'s [fuzz record](../../validation/cab-archive/CAB_FUZZ_RUNS_1_1_0_20261210.md). Every writing condition passed for the writing candidates, tracked in the 1.2.0 register until 10 December 2026. The 1.1.0 candidate runs the cases its changes affect again. No gate is classified Blocked in the implementation ledger. A campaign or test failure is recorded as Failed when observed, with its specific evidence; an unrun condition remains Open.

| Gate | Current state | Resume condition |
|---|---|---|
| G-READ | Passed | All five conditions passed on the release branch; review any new fuzz build-input change after `5724715ba` before the candidate. The `publication-races` run met the 7,200-second release floor but missed its 8,280-second scheduler plan. |
| G-LZX-1–5 | Passed | Source-074 gate receipts and three-platform determinism are retained; a change to the encoder repeats them. |
| G-WRITE | Passed | Candidate 8c59's receipts and the closed writing review (WP-X3) are retained; a change to the writer, a fuzz build input or a platform lane repeats the conditions it affects. |
| G-REQUAL | Passed | `AWQ-manifest/r2` (SHA-256 `dd39c906f7688fb2875c106b7c6736510e825d948f130937b70b005a9269efe4`) and its six bundles are retained; the final candidate repeats the production package and suite lanes under ROUTE-FINAL. |
| ROUTE-DECISION | Approved | The owner's words of 2 December 2026, copied per route on 5 December 2026 into [the route decision](../../validation/cab-archive/ROUTE_DECISION.md): `win-x64`, `linux-x64` and `osx-arm64` listed. |
| ROUTE-FINAL | Passed | `AWQ-manifest/final` (SHA-256 `b1023b05539096339a0e957bb1104910b1e4f1fc3082fd0f5b90237fa52409ae`) binds the final candidate `347b1632e`, its receipts, packages and payloads ([record](../../validation/cab-archive/CAB_ROUTE_FINAL_347B_20261206.md)); a change to the product, a package or a lane input runs the cases it affects again on a new candidate; the 1.1.0 candidate is one. |
