# CAB signature structured mutation on Windows

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The `cab-trust-answer` structured-mutation run completed on `win-x64` on
29 November 2026. Its source packet is byte-identical to `git archive` of
commit `5730d2fc010d2f0051b732534f6fe5b9e904e681` (tree
`296e85430a904e39ab94e220d9f497496fdbbe4f`); both SHA-256 values are
`e529d9105adcbe7b667a8f10c906cdfd8784080882ec327c02d2c9d009a2bc25`.

The retained [lane archive](runs/WP-S1-structured-win-20261129/structured-win-x64.tar.gz)
has SHA-256 `a8cbd8670419b7f5593cad3b26c8170375ea2cdd0e4a0389bc939b4eec3645be`.
The [seed archive](runs/WP-S1-structured-win-20261129/seeds.tar.gz) has
SHA-256 `aee61d15b3c262cdd68136183fbb9ca766933eecc2c1ba6f66824c698e3369e9`.
`verify_structured_lanes.py` accepted the two archives at a two CPU-hour
floor: **2.446 CPU-hours**, 11,564,161,752 calls, zero failures and zero
oracle skips. The raw report records `complete: true`, `failure: null`,
527,953,650 accepted inputs and 11,036,208,102 refused inputs. Process CPU
was 8,804.891 seconds over 9,000.013 wall seconds.

This is the Windows structured lane of `CABS-fuzz`. The Linux candidate
campaign seal, final corpus replays, and the independent WP-S1 review remain
necessary before G-SIG can pass. The target code has not changed since this
source packet in the current branch.
