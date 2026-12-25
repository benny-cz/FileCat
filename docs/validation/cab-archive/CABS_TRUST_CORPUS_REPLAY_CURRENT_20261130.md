# Current 27-seed CAB trust corpus replay

The [Linux trust campaign](CABS_TRUST_LINUX_FUZZ_CURRENT_20261130.md) passed
its two-hour target floor with all 27 source-generated seeds at candidate
`5175ee12762a1aebce0d70a70c4d953827612a05`. The standard collector
combined the short and long target corpora and the seeds, deduplicated by
content, into [136 inputs](runs/WP-S1-trust-replay-5175-20261130/corpus-5175.tar.gz)
(9,343 bytes, SHA-256
`ecdc54611af73d269c9da8da1633dc75021a14d3bba5a8c966f6554c9a616f9e`).
Its manifest identifies image `cab-fuzz-5175`, target `cab-trust-answer`, and
6,031 total input bytes. The [seed parity receipt](runs/WP-S1-trust-fuzz-5175-20261130/seed-parity.json)
matched all 27 image seeds against the source-generated Windows seed archive.

| Replay RID | Source | Retained replay | Independent verification | Result |
| --- | --- | --- | --- | --- |
| `win-x64` | `105280f58fc93d79ec5e4a48d7849a4ce9be22e5` | [Archive](runs/WP-S1-trust-replay-5175-20261130/windows-replay.tar.gz), SHA-256 `05fc8c426d2562a60f65a7c00cebdfc6b6421e4df82dc23344b35d2e6595735a` | [Receipt](runs/WP-S1-trust-replay-5175-20261130/windows-verification.json), SHA-256 `5ae9a4f4c146a547449c017090bceceb447c553f4ed5c37f5647897e2ccc22d2` | 136/136; 26 accepted, 110 refused, zero failures |
| `osx-arm64` | `535a8957e7d89854d4fe4667b03e0ec75a425e46` | [Archive](runs/WP-S1-trust-replay-5175-20261130/macos-replay.tar.gz), SHA-256 `4a3af98a79e5f303a33622948152cbd754d17bb8956761ac93a7597b9f269874` | [Receipt](runs/WP-S1-trust-replay-5175-20261130/macos-verification.json), SHA-256 `817b080c2e67f93d28d9d4d80b4fd2020548fa482b2607f0dc5da7d257734f80` | 136/136; 26 accepted, 110 refused, zero failures |

`verify_corpus_replay.py` independently recomputed the ordinal corpus-content
digest, checked the target and file count, and required a decision for every
input with no failures. Both reports contain digest
`F013BB60595A6908ABF114E87C1E11F68AE15D88DE72755F90AE195EB4D24E8C`.
The copied macOS report and log match their runner-side SHA-256 values.

The current Linux floor and final-corpus replay portions of G-SIG (c) pass.
The candidate input-equivalence record for the older Windows and macOS source
commits remains to be checked. G-SIG (d) separately requires independent
implementation review and follow-up.
