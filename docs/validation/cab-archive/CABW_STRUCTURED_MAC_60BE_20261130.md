# CAB write structured mutation on Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The authorized `osx-arm64` machine completed all five `cab-write` structured
targets on 30 November 2026. Its source packet SHA-256
`729d17fde02e488f28bdf501499ff1c4a0f5b81656c68b5fad4f9f23188a42a0`
matches `git archive --format=tar.gz` of
`60beaa535d717675e7a4e9b6a98fb9d3d296d2e7`. The [seed archive](runs/WP-W9-structured-mac-60be-20261130/seeds.tar.gz)
has SHA-256 `8c20425de22dd67e6e18adfd3910be22f8caa989e1962d13d402b43945fc901e`.
The [raw reports](runs/WP-W9-structured-mac-60be-20261130/structured-osx-arm64.tar.gz)
have SHA-256 `ed01ead48dbb1cbf1f1f73dbf6db460fe80e803e40bf813f33ec21aaee7248ad`.
The [independent verification](runs/WP-W9-structured-mac-60be-20261130/verification.json)
has SHA-256 `fe74f3a9344dfcc055d5438422ad469ac726ed5c2b3b215237423f4e3a08fb4c`.

`verify_structured_lanes.py` matched the exact seed inventory and accepted all
five complete reports at the four-hour macOS floor: **5.863 process CPU-hours**,
276,045,621 calls, zero failures and zero oracle skips. Target CPU seconds were
3,972.2 for `cab-lzx-roundtrip`, 3,986.3 for `cab-mszip-roundtrip`, 3,970.4
for `cab-plan-assessment`, 4,122.8 for `cab-strict-catalog`, and 5,054.6 for
`cab-writer`.

From source 60be through the current branch, Git shows no change to the fuzz
harness, its linked fixtures or any of its product/build inputs. The later
main merges changed App and App tests, and the validation runner and evidence
changes do not enter these targets. The
[source-91f build-input parity receipt](runs/WP-X1-structured-win-60be-20261201/source-parity-91f.json)
checks that complete diff mechanically. This establishes the macOS structured
component of `G-WRITE (a)` for the current input set. The Ubuntu family seal,
Windows structured lane, final-corpus replay and independent implementation
review remain open; `G-WRITE` and `WP-W9` stay Planned.

## Current-source binding

The [source-4b0d parity receipt](runs/WP-X1-structured-win-60be-20261201/source-parity-4b0d.json), SHA-256 `257c1d9de01e2800abe308fc0cb78ab60352a73b8620521472c86b4c716ba2ff`, checks all 106 changed paths from source 60be to current source `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`. No fuzz build input changed, and `independentReviewRequired` is false. The verified Mac structured lane therefore binds to the current fuzz input set.
