# CAB assessment worker cross-platform lane

The expanded `WP-W3` Core selection passed **34/34** on each of `win-x64`,
`linux-x64` and `osx-arm64`. All three runs used the exact Git archive of
commit `573ae6bce6b69cfd258972ba98ab602bc9d2a5fb` (tree
`c036a39b418f9aca22149742a055b510113429b4`). The source packet SHA-256
is `0a596931f333a2c28aa356c5489686113bb71f7d747a50f2c13f90e98a582a89`;
the case inventory SHA-256 is
`a77b7591a7ea006c4d728fa40d6f184d87e9b5f3ea853b65a04ef7cdf4eaae41`.
`check-test-run.py` accepted all three receipts against that packet and inventory.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W3-win-x64-573ae-20261129/receipt.json) | `3b90ec547d37e3256338d523b803baf3e2bd0813c959d1ceaa3e5f4b0c08acd5` | `f12371e70f41a5f7227506d638f5423c37c262cc1c8ed1cade7f57095427f85e` |
| `linux-x64` | [receipt](runs/WP-W3-linux-x64-573ae-20261129/receipt.json) | `b18aa1ab1094c88db54174f4f2004b752dfe9b2b578bde78e4dd614c33dd7a47` | `da59ec9b4859b17a8611f5a3049f0d2a98c5ffe888915a0fc25795659673646f` |
| `osx-arm64` | [receipt](runs/WP-W3-osx-arm64-573ae-20261129/receipt.json) | `317ec04bb1eaf93c8e71c557352c56de160b9be62809c614584d8b630fc7b330` | `e99551ab3bfa552169570a59796d01e7652c4930f2d1db85761395d29ce9438f` |

The added cases cover the CAB metadata and feature records and the actual
assessment worker. The worker transmitted file entries, features and folder
witnesses for B1, LZX, reserved, empty-folder and zero-checksum fixtures; it
reaped its child before returning. It refused every fixture in the catalog
refusal table with its specified wire reason. The earlier strict-catalog and
fresh-verifier witness cases remain in the same selection.

WP-W3 remains Planned while the parent assessment endpoint's malformed
response and physical source-admission cases from `TESTS.md` §2.17 are added.
Quantum admission remains blocked by `CABQ-source`.

## Later witness-contract selection

At base product source `15c300060834c6ab4943e093877f75f48e15df37`,
with the assessment-worker and witness-test overlays from commits
`142e2eecb2c3461eefbc6c793ac5b467deb03d00` and
`e64126f9b25b598e9bacc49f372dfa89d6a89c4f`, the
`ArchiveWitnessWireTests` selection passed 31/31 on Windows x64, Linux x64
and macOS arm64. The new cases prove that changing only a witness does not
change manifest digests or sidecar bytes, and that real assessment and
verification workers still handle TAR, ZIP, 7z, RAR5 and gzip without CAB
witnesses. The [three-platform receipt](runs/WP-W3-witness-e641-three-platforms.json)
binds the source, overlays, test assemblies, TRXs and logs. Raw results are
retained in the local `.tmp/cab-15c-*-results` directories.
