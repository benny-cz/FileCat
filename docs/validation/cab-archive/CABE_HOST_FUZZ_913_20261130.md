# Source-913 embedded host-reader fuzz runs

Two Ubuntu x64 `cab-host-reader` runs finished cleanly on candidate
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The first used
**17,394.071188 CPU seconds** and 125,370,121 calls; the second used
**19,397.311201 CPU seconds** and 205,141,233 calls. Both had zero oracle
skips, crash artifacts and slow reports. Their combined **10.220 CPU-hours**
exceed the target's two-hour floor. Both exercised resource, overlay, package
stream and external-cabinet reach well beyond 1,000. The family's
`host-budget` counter still needs the PE/CFB runs.

The first guest seals used `cab-host-reader-short-913`, which predated
installation of the image's five synthetic host seeds. The independent host
verifier correctly rejected both transports because the short run had no
seed parity. Neither original seal was counted. A new
`cab-host-reader-short-913-seeded` trial ran 120 seconds, finished with
80.966758 CPU seconds and 653,338 calls, and retained all five seeds with
zero artifacts. The original guest transports were preserved on the
disposable VM under `-preseed-short` names. Both long runs were resealed
against the corrected short trial, without rerunning or changing their
long-run results.

The corrected [transport 3 sidecar](runs/WP-E2-host-fuzz-913-20261130/transport-3.tar.json)
binds a 6,879,912-byte tar, SHA-256
`279aa23066ebbc8f888304f6d33ae8e3d0a80451a4802961dd727d55c177fee0`.
The [transport 4 sidecar](runs/WP-E2-host-fuzz-913-20261130/transport-4.tar.json)
binds a 6,808,738-byte tar, SHA-256
`67d2a0c369181825da8328580daaacd7d49b9d944bfd58cd2f2a3d3b48e019af`.
The tar files remain in this isolated worktree's ignored
`.tmp/storage-evidence/ubuntu` directory. The independent
[verification 3](runs/WP-E2-host-fuzz-913-20261130/verification-3.json) and
[verification 4](runs/WP-E2-host-fuzz-913-20261130/verification-4.json)
reopened each corrected tar and checked its candidate, binaries, canary,
replay, seeded short trial, production methods and CPU floor. The
[partial campaign list](runs/WP-E2-host-fuzz-913-20261130/campaign-list.json)
and [campaign check](runs/WP-E2-host-fuzz-913-20261130/campaign-verification.json)
report 10.220 hours and correctly leave `cfb-msi`,
`pe-cabinet-locator`, the 24-hour family floor and `host-budget` reach open.

The host-reader final corpus still needs collection and replay on Windows
and Apple Silicon. A final-candidate input-equivalence audit and independent
implementation review are also pending. `G-EMB (c)` stays Planned.
