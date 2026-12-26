# CAB trust structured mutation: Windows continuation

Two independent `cab-trust-answer` passes ran on `win-x64` from source commit
`105280f58fc93d79ec5e4a48d7849a4ce9be22e5` (tree
`5312b554aa85212b194d0d9103064c0713800165`). The source packet SHA-256
was `b93953445d487118d996207ad3fe311b8b4e5445e8f6ffd3e862112c11e9b8ed`;
the harness DLL SHA-256 was
`c39642652b5114e5effd91acd05eb159361d318a7e47bb6631af43a2f2116051`.

The retained [receipt](runs/WP-S1-structured-win-105-continuation/receipt.json)
binds the two [lane archives](runs/WP-S1-structured-win-105-continuation)
and the exact 27-seed archive. `verify_structured_lanes.py` accepted both
passes against the four CPU-hour floor: **4.293 CPU-hours**,
12,719,662,368 calls, zero failures and zero oracle skips. Pass 2 used
6,907.266 CPU seconds; pass 3 used 8,548.328 CPU seconds. Both reported
`complete: true` and `failure: null`. Their random seeds differed.

This closes the Windows structured lane floor. The Linux 27-seed campaign,
final corpus replays, candidate input-equivalence and independent WP-S1
review still gate `G-SIG`.
