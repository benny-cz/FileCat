# Reproducible ZIP assessment fuzz seed

Commit `2faa36681d9a55d4d6d366b81bc8b88bf1504ab8` pins the two
`ZipArchive` entry timestamps in the test-only `zip-archives` assessment seed.
The preceding generator used the current time. Comparing its 241-byte Ubuntu
seed with the corrected one found changes only in the four DOS timestamp
fields in the local and central ZIP records (16 bytes total). The target's
exercise path and all product source are unchanged.

Two separate Windows generations produced the same corrected ZIP seed SHA-256,
`dcfad222f0edc0d0fea7c14b9b3ba283f2539f30a0db13c62a7b86640f950892`.
Two separate Ubuntu generations produced
`502bd6542c8fbdf8bb6eb02c0aef9c18974db361f58f7f071edd05b1d620ae79`.
The bytes differ between the operating systems in `ZipArchive`'s producer and
external-attribute fields, but each platform now regenerates its own seed
exactly. A Windows replay of all 12 ZIP seeds passed with seven accepted, five
refused, and zero failures; its corpus digest was
`663600455a3ec2f2f9be3132923b6e57af6dd9b4c848db47bc5606bb8d2c63ab`.

The Ubuntu native fuzz image built from that commit has harness packet SHA-256
`ae7530b87716551da2fc3b603af5e8b748a2a37a0f76ffeffa1535e61cdd398f`.
Its intentional canary was discovered and a one-input replay reproduced it.
The [seed preparation receipt](runs/WP-X1-legacy-2faa-20261201/seed-preparation.json),
SHA-256 `ee0d43d309bbc86d40e6ac4f201fb84e4bf18eb0a6753aceace922fcbca22151`,
binds 228 inputs across 16 legacy targets. Every overlapping generated input
from the prior image matched except the ZIP assessment seed; existing external
format fixtures were carried forward without changing their bytes. The exact
source short and long campaigns have separate results. The
[short status](runs/WP-X1-legacy-2faa-20261201/short-status.json), SHA-256
`1f2cdae34513d6303c12a83adb99014936534802ebc0bfe7ea78961c3114910f`,
records 16/16 target qualifications passed with no failed run. The
[long-run plan](runs/WP-X1-legacy-2faa-20261201/long-plan.json), SHA-256
`42f44b2852f5e8ac6688334c4f6f0a256c90723a664311f290c8c3fc36746382`,
contains 36 runs with 125.4 minimum CPU-hours. At four VM slots its estimated
wall time is 39.188 hours. The long campaign has not started yet; the exact
source-469 worker fuzz run and current-source Linux suites/package lanes are
ahead of it so their resources and speed measurements remain isolated.
