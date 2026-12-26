# CAB reader native fuzz family at candidate 469

The host verifier reopened ten sealed Ubuntu `linux-x64` transports from the
source-5a12 and source-1e2 images and bound them to local candidate
`4693358d699c43ec5b9bd63642486112479073bd`. It checked each packet and
image identity, intentional canary discovery and replay, short qualification,
synthetic seed inventory, production-method reach, terminal systemd result,
memory bound, and crash artifacts. The
[mixed-candidate listing](runs/CABR-read-family-469-20261201/campaign-mixed-list.json)
has SHA-256 `da2e2611aa19a4905aa5a3efba74d2325958e7653c4308e2ce62410905875689`;
the [full host report](runs/CABR-read-family-469-20261201/campaign-mixed-report.json)
has SHA-256 `66e2989a3e263197d56b449fda73c269c624a0ff0489fe693843644ac79acdd3`.
The raw transports remain in the ignored local evidence store.

The nine targets total **30.111 CPU-hours and 275,110,689 calls**. Each target
exceeds two CPU-hours; the family exceeds 24. All eleven required CAB reader
reach counters exceed 1,000, including `folder-cache` at 4,079,
`test-decoded-only` at 2,488, and
`lzx-odd-uncompressed-at-frame-end` at 23,965. The mechanical verifier reports
no target, family, or reach shortfall and `floors_met: true`.

The exact Git build-input diff from source 5a12 to candidate 469 contains only
`CabReadTargets.cs` and `WorkerTargets.cs`. The first change adds a seed and an
empty-member guard under `cab-reader`, which is represented here by the newer
source-1e2 run; every source-5a12 run in this listing targets another entry
point. The second change is confined to the separate `worker-frames` target.
From source 1e2 to candidate 469, only `WorkerTargets.cs` is a changed fuzz
build input. The listing records each changed blob and a target-specific
rationale. The verifier marks **independent implementation review required**;
its mechanical input check cannot decide that review. The full current-source
Linux suites and the remaining G-READ conditions are separate gates.
