# Shared structured mutation on Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The authorized `osx-arm64` Mac completed all 11 shared stateful, protocol and
recovery structured targets on 30 November 2026. The archived source packet
SHA-256 `729d17fde02e488f28bdf501499ff1c4a0f5b81656c68b5fad4f9f23188a42a0`
binds commit `60beaa535d717675e7a4e9b6a98fb9d3d296d2e7`. The
[seed archive](runs/WP-X1-structured-mac-60be-20261130/seeds.tar.gz) has
SHA-256 `ca82dcff42eda844dae0bed7dc4f24defc91803e1f62e609a018fbffa315344e`.

| Retained item | SHA-256 |
|---|---|
| [Raw reports](runs/WP-X1-structured-mac-60be-20261130/structured-osx-arm64.tar.gz) | `016c35655999d4c4cd28c9780ce8de821a96b6e28ea5fe8efeccd8a9d0f55d15` |
| [Verification](runs/WP-X1-structured-mac-60be-20261130/verification.json) | `f8761abe33ca62b87b31c816b4f5993ae1971137244ef4d508112f8a5a5c62ed` |

`verify_structured_lanes.py` matched the source and seed hashes, each target's
seed inventory and zero skipped oracles. It accepted **6.263 process
CPU-hours**, 1,647,655,502 calls, 11 targets and no failures. The
`publication-races` and `repeated-cancel` targets contributed 570.3 and 800.4
CPU-seconds; the remaining targets contributed at least 1,788.1 seconds each.
This satisfies the Mac four-hour shared structured component at source 60be.

The [source-91f build-input parity check](runs/WP-X1-structured-win-60be-20261201/source-parity-91f.json)
found no changed production or fuzz harness build input since source 60be, so
this lane also exercises the source-91f inputs. The
[Windows shared lane](WPX1_SHARED_STRUCTURED_WINDOWS_60BE_20261201.md)
passed its applicable ten targets at 4.229 CPU-hours. A later source change
needs a fresh parity check. The Ubuntu native shared 24-hour family seal,
final corpus replay, remaining ten-format requalification and independent
implementation review remain; G-WRITE (a) and G-REQUAL stay Planned.

## Current-source binding

The [source-4b0d parity receipt](runs/WP-X1-structured-win-60be-20261201/source-parity-4b0d.json), SHA-256 `257c1d9de01e2800abe308fc0cb78ab60352a73b8620521472c86b4c716ba2ff`, extends the zero-input-change check through current source `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. It finds 106 changed paths and no changed fuzz build input. This Mac structured lane remains applicable to the current input set.
