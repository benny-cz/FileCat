# CAB reader structured mutation on Windows

The authorized `win-x64` machine completed two independent passes over all
nine CAB reader and signature-parser structured targets on 30 November 2026.
The source packet SHA-256
`1beec96ae868bb2281d769320f69fd6c3f87b11e214047b4a0498051ebc6377f`
is the archived source of commit
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The
[seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz) has
SHA-256 `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`.

| Retained item | SHA-256 |
|---|---|
| [Pass 1](runs/G-READ-structured-win-913-20261130/pass1.tar.gz) | `f4ac062533c644a70240661388e2f588e89676097047da4e8d77550298efffcd` |
| [Pass 2](runs/G-READ-structured-win-913-20261130/pass2.tar.gz) | `daec15d34f2fcf560cee264db4741d8d6af7f8ee7dd9279eb98324eee4bfee16` |
| [Verification](runs/G-READ-structured-win-913-20261130/verification.json) | `90206d87a2ae7ae86cae451359dac5879ea7f201c5ee704f0c50a00e89ed78ca` |

`verify_structured_lanes.py` matched each pass's exact seed inventory,
checked that random seeds differed, and required zero skipped oracles. It
accepted **4.811 process CPU-hours**, 139,454,704 calls, nine targets and no
failures. The retained target totals range from 1,494.7 CPU-seconds for
`cab-header` to 2,447.6 for `cab-inspector`. These passes satisfy the
Windows four-hour structured component at source 913.

The current branch differs from source 913 in Core and linked test-helper
files. A target-specific input-equivalence review must resolve those changes
before these hours count for the final candidate. The Ubuntu 24 CPU-hour
reader family and its per-target floors, reach, final corpus replay and
independent implementation review also remain open. `G-READ (a)` stays
Planned.
