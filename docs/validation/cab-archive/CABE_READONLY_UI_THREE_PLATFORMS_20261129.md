# Embedded cabinet read-only UI lane

The expanded `WP-E2` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`29859c40b9636e6f340ee6d610345af1c858cf3d` (tree
`8850ef66ea44dda5b1ae2575d934e556945fca7e`). Its source-packet SHA-256
was `fbd88bc3ad9556b944308f8d769f4f1af2895ec8aef9d406767e526e5dfaf0b0`;
the committed case-inventory SHA-256 was
`f1a635b84909ec6181c8f6835a55264dbfc3f08e00b9ffe59adf16c0b3b5a6a1`.
`check-test-run.py` accepted the original TRX, assemblies, inventory and
source packet for every platform.

| RID | Core | App | Receipt SHA-256 |
|---|---:|---:|---|
| `win-x64` | 13 passed | 5 passed | [receipt](runs/WP-E2-win-x64-298-20261129/receipt.json) `576afca5ca516f55f4c0fb0d59d1ff7059c49697bbbdd06e2993e8820db7bf93` |
| `linux-x64` | 13 passed | 5 passed | [receipt](runs/WP-E2-linux-x64-298-20261129/receipt.json) `daeea5389f110186901fa5a44219535c6bb5152152f47db97d110fe003d21b87` |
| `osx-arm64` | 13 passed | 5 passed | [receipt](runs/WP-E2-osx-arm64-298-20261129/receipt.json) `a7caf91543e4db6b82c4a9c4d8e921a680250a4e27cd6ff7e1ad7d082eb7128e` |

The new App case checks the F5 destination resolver and F6, F7, F8,
permanent delete, F2 and F4 command availability and execution in the host
listing and inside its nested CAB. Each refusal uses the appropriate host or
nested read-only reason and starts no dialog or job. The previous host and read-only cases passed again in the same
selection; their TRX files are retained with each receipt.

This qualifies the registered selection at this tree. WP-E2 and G-EMB remain
Planned while the complete fixture matrix, fuzz campaign and independent
review are completed.
