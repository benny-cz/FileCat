# Current-input CAB structured mutation on macOS

The `cab-read` and `cab-embedded` structured mutation lanes completed on the
authorized `osx-arm64` Mac on 30 November 2026. They ran from source packet
SHA-256 `3d7fcb8a29aed058c67ab76a373a1b484772629e2fab6138b394634d4e553a37`.
The packet's 11,244 entries were compared with `git archive` of commit
`105280f58fc93d79ec5e4a48d7849a4ce9be22e5` and matched. From that commit
to the current tested source `10f42a77a5ed1e06f399aa9d550c2e87882ae028`,
`src/FileCat.Core`, `src/FileCat.Archives` and the fuzz harness have no changes;
the product changes are in the App host and command path.

| Family | Targets | Process CPU | Calls | Failures | Oracle skips | Seed SHA-256 | Evidence SHA-256 |
|---|---:|---:|---:|---:|---:|---|---|
| `cab-read` | 9 | 5.916 hours | 400,043,141 | 0 | 0 | `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308` | `e821af5683a3c922dae63fb05d8dd15ceedd4526f60f0019c8d031472582ff90` |
| `cab-embedded` | 3 | 4.959 hours | 1,136,065,880 | 0 | 0 | `7bc3524cf1434e99ecc0b5f276ea68f71b458c4230762a43b5eff829940d92e7` | `03d85698c269355773cff144ddfa23f726eab3e0127c5cb38ebd1bff2a601947` |

`verify_structured_lanes.py` accepted each family against its original seed
archive at the four CPU-hour macOS floor. Each report is complete and has no
failure; the embedded reach counters for resource, overlay, package stream,
external cabinet and budget events all exceed 1,000. The raw evidence and seed
archives are retained in the local ignored directories
`{repo}\.tmp\cab-structured-mac-read-105` and
`{repo}\.tmp\cab-structured-mac-embedded-105`.

These are the macOS structured lanes of `CABR-fuzz` and `CABE-fuzz`. Conditions
`G-READ (a)` and `G-EMB (c)` remain Planned pending the candidate Ubuntu family
seals, final-corpus replays and Windows structured lanes. The overall gates
also require independent reviews.
