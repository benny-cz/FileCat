# Embedded CAB structured mutation on Windows

The authorized `win-x64` machine completed two independent passes over all
three embedded-CAB targets on 30 November 2026. The source packet SHA-256
`1beec96ae868bb2281d769320f69fd6c3f87b11e214047b4a0498051ebc6377f`
is the archived source of commit
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The
[seed archive](runs/G-EMB-structured-win-913-20261130/seeds.tar.gz) has
SHA-256 `7bc3524cf1434e99ecc0b5f276ea68f71b458c4230762a43b5eff829940d92e7`.

| Retained item | SHA-256 |
|---|---|
| [Pass 1](runs/G-EMB-structured-win-913-20261130/pass1.tar.gz) | `22d964041e49aa5d6d4a74b9c5f85896f6efef9b17f888342e7a672e10d3ed8c` |
| [Pass 2](runs/G-EMB-structured-win-913-20261130/pass2.tar.gz) | `168d968ef4899a25d03c4b2f1b866924f948ee1542c03a9384ef68f68aed6e4b` |
| [Verification](runs/G-EMB-structured-win-913-20261130/verification.json) | `d3721a6ac67e165255b5d26bc0a1fee3a01c00b3b4aaad7de74169aadb1767d5` |

`verify_structured_lanes.py` matched each pass's exact seed inventory,
checked that random seeds differed, and required zero skipped oracles. It
accepted **4.474 process CPU-hours**, 539,685,438 calls, three targets and
no failures. This satisfies the Windows four-hour structured component at
source 913.

The current branch differs from source 913 in Core and linked test-helper
files. A target-specific input-equivalence review must resolve those changes
before these hours count for the final candidate. The Ubuntu embedded family
floor, final corpus replay and independent implementation review also remain
open. `G-EMB (c)` stays Planned.
