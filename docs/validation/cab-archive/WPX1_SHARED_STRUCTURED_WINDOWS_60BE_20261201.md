# Shared structured mutation on Windows

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The authorized `win-x64` workstation completed the ten shared stateful,
protocol and recovery targets applicable to Windows on 30 November 2026.
The source packet SHA-256
`729d17fde02e488f28bdf501499ff1c4a0f5b81656c68b5fad4f9f23188a42a0`
binds commit `60beaa535d717675e7a4e9b6a98fb9d3d296d2e7`; the seed archive
SHA-256 is `ca82dcff42eda844dae0bed7dc4f24defc91803e1f62e609a018fbffa315344e`.
That seed archive is retained in the [Mac shared lane](runs/WP-X1-structured-mac-60be-20261130/seeds.tar.gz).
The Unix-only `publication-races` target is excluded from Windows.

| Retained item | SHA-256 |
|---|---|
| [Raw reports](runs/WP-X1-structured-win-60be-20261201/structured-win-x64.tar.gz) | `37d218dd100899ce1274444b5bfb26bd2ea338d6d194ddc4bd042189111b87f4` |
| [Independent verification](runs/WP-X1-structured-win-60be-20261201/verification.json) | `f1b71c5c4b4c166387e43a017ed7816d8efa916063ea581df70db4678de7a1c3` |

`verify_structured_lanes.py` matched the source and seed hashes, checked all
ten targets and their seed inventories, and found zero failures or skipped
oracles. It accepted **4.229 process CPU-hours** and **823,784,056 calls**.
The report packet includes the terminal `done.txt`, build log and machine
record. This meets the Windows four-hour shared structured component at source
60be. The [Apple Silicon lane](WPX1_SHARED_STRUCTURED_MAC_60BE_20261130.md)
separately passed 6.263 CPU-hours across all 11 shared targets.

The [source-91f build-input parity check](runs/WP-X1-structured-win-60be-20261201/source-parity-91f.json)
(SHA-256 `2cdfd331d2a3842e12e90ece90ee896170238ad6a3bdc4a86af7c3eb6919cfb6`)
checked all 88 changed Git paths since source 60be and found **zero changed
fuzz build inputs**; its `independentReviewRequired` result is false. The
Windows runner's later changes only require a fresh work path and hide the
child window; the strengthened verifier checked zero skipped oracles. The Mac
and Windows structured lanes therefore exercise the source-91f production
and harness inputs. Any later change to those inputs needs a new check.

The Ubuntu native shared family floor, its final corpus replay, remaining
ten-format requalification and independent implementation review remain.
G-WRITE (a) and G-REQUAL stay Planned.

## Current-source binding

The [source-4b0d parity receipt](runs/WP-X1-structured-win-60be-20261201/source-parity-4b0d.json), SHA-256 `257c1d9de01e2800abe308fc0cb78ab60352a73b8620521472c86b4c716ba2ff`, extends the zero-input-change check through current source `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. It finds 106 changed paths and no changed fuzz build input. This Windows structured lane remains applicable to the current input set.
