# Source-913 LZX round-trip fuzz floor

The authorized Ubuntu x64 `cab-lzx-roundtrip-long-913-1` run ended naturally
on 30 November 2026 against candidate
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Its canary, replay,
short qualification, 108 source-generated seeds, terminal exit 0 and absence
of crash and slow artifacts were sealed in a 6,441,650-byte transport, SHA-256
`fc99834fca5e128d367f4a232982afdc2f481544edcada4a8c38c018305d5142`.
The transport remains only in this worktree's ignored
`.tmp/storage-evidence/ubuntu/` directory. Its
[sidecar](runs/WP-L4-lzx-fuzz-913-20261130/transport.tar.json) and
[independent verification](runs/WP-L4-lzx-fuzz-913-20261130/verification.json)
bind the run to this image and confirm the required production methods.

The run used **13,914.625976 CPU seconds** (3.865 hours) over 25,857
executions: 25,829 accepted, 28 refused and zero oracle skips. It met the
two-hour LZX round-trip target floor. The `frame-guard` reach count was 236;
the CAB write family's required count is 1,000. A second source-913 run,
`cab-lzx-roundtrip-long-913-2`, started from this run's 670-file corpus with
a new random seed and a 60,000-second requested duration. That run and the
complete CAB write family seal remain open.

From source 913 through the local main merge at
`11d170dd43282e9edadeabbd2f1dd54b995b9fa2`, Git shows no changes to
`CabLzxEncoder`, `CabLzxDecoder`, or `CabWriteTargets.Lzx`. The intervening
archive planner change is outside this round-trip target, and the merged
Core state edit is a theme-setting comment. This is target-specific input
equivalence. The final corpus must be replayed on Windows and Apple Silicon
after the follow-up run finishes. `WP-L4` and `G-WRITE (a)` remain Planned.
