# Second CAB signature structured mutation run on macOS

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The `cab-trust-answer` structured-mutation lane ran on the authorized `osx-arm64` machine on 29 November 2026. Its source packet is byte-identical to `git archive` of commit `5730d2fc010d2f0051b732534f6fe5b9e904e681` (tree `296e85430a904e39ab94e220d9f497496fdbbe4f`); both SHA-256 values are `e529d9105adcbe7b667a8f10c906cdfd8784080882ec327c02d2c9d009a2bc25`. This is the same source packet used by the [Windows structured lane](CABS_STRUCTURED_WINDOWS_20261129.md).

The retained [lane archive](runs/WP-S1-structured-mac-second-20261129/structured-osx-arm64.tar.gz) has SHA-256 `e15f82cd18068754bae50ecadd6155f33804b773b6abbfd2886c8a5869534bd1`. The [seed archive](runs/WP-S1-structured-mac-second-20261129/seeds.tar.gz) has SHA-256 `01f28d6eb35432c9422a7a06cda2116fae2e947cd2a679e5b42068796f875db6`. `verify_structured_lanes.py` accepted the pair at a two CPU-hour floor: **2.493 CPU-hours**, 18,320,064,792 calls, zero failures and zero oracle skips. The raw report records `complete: true`, `failure: null`, 836,419,125 accepted inputs and 17,483,645,667 refused inputs. Process CPU was 8,974.431 seconds.

The [first macOS structured lane](CABS_STRUCTURED_MAC_20261129.md) also passed at 4.995 CPU-hours against an earlier source commit. The Linux candidate seal, final corpus replays and independent implementation review remain necessary for G-SIG.
