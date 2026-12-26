# Source-913 CAB header fuzz seal

The authorized Ubuntu `linux-x64` VM completed `cab-header-long-913-1`
against candidate `9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The raw
transport remains local to this isolated worktree at
`.tmp/storage-evidence/ubuntu/cab-fuzz-913-cab-header-long-913-1-evidence.tar.gz`
(6,586,670 bytes, SHA-256
`f6773100b72b0e1e5c8000be0c69ebf6d2c009c106edffafabd4577244cc712f`).
Its committed [sidecar](runs/G-READ-header-fuzz-913-20261130/transport.tar.json)
and independent [transport verification](runs/G-READ-header-fuzz-913-20261130/verification.json)
bind the source packet, instrumented image, clean terminal run, canary,
replay and short qualification. The run earned **12,581.680 CPU seconds**
(3.495 hours) over 132,896,550 executions, with 62,694,767 accepted,
70,201,783 refused, zero crash or slow artifacts, zero oracle skips and 86
recorded production methods.

The [seed parity result](runs/G-READ-header-fuzz-913-20261130/seed-parity.json)
matched all 17 image seeds byte for byte with the independently built
[Windows read seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz),
SHA-256 `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`.
This meets the CAB header target's two-hour floor. The rest of the read
family, final corpus replay, current-candidate input equivalence and
independent review remain open; G-READ (a) is still Planned.
