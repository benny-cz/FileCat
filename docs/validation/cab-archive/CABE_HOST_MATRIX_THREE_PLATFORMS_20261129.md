# Embedded cabinet host matrix lane

The registered `WP-E2` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`d6a0655204bd339c7cbb39b538d3d015447aa79a` (tree
`5696c65cd37a128a3d437500a447396ce33d7e7a`). Its source-packet SHA-256
was `b72ae3a01926a3c622838bae65dfac7a412fb5d4000eeb42e88c114423179fad`;
the committed case-inventory SHA-256 was
`acdb8756aeab89932c5f714ab015a6cad6176a014a805f1a22f9859594b7c377`.
`check-test-run.py` accepted the original TRX, assemblies, inventory and
source packet for each platform.

| RID | Core | App | Receipt SHA-256 |
|---|---:|---:|---|
| `win-x64` | 25 passed | 7 passed | [receipt](runs/WP-E2-win-x64-d6a-20261129/receipt.json) `ba9fd2ae93e81528282a33f638cc1fde02ece784662ac10778b88ad15eadda46` |
| `linux-x64` | 25 passed | 7 passed | [receipt](runs/WP-E2-linux-x64-d6a-20261129/receipt.json) `28a0f8f510ba3faf5df93a4e5d136ea4a4880e6a252331b8845e7f63d2da93ba` |
| `osx-arm64` | 25 passed | 7 passed | [receipt](runs/WP-E2-osx-arm64-d6a-20261129/receipt.json) `ff66eba86410cf504d770e9fbec93d8b17493e3ada07a55b937bc21856ed76c0` |

The new cases cover MSI stream order, invalid and duplicate chains, safe and
unique member names, the `ContainsCabinets` probe, reopened host locations,
the host candidate budget, distinct external cabinet failure notes, exact-byte
spooling of mini and fragmented streams, and 100 deterministic damaged-input
rounds each for PE and MSI. The write refusal checks now exercise both host
kinds. The App cases add restored host and member tabs and F3 Info views of
signed and unsigned embedded cabinets. Earlier host and UI cases passed in
the same selection. The retained TRX files are beside each receipt.

The Core capability and reason cases and the App command matrix establish the
read-only proof of G-EMB (b) for both host kinds on all three platforms. WP-E2
and G-EMB as a whole remain Planned while the remaining fixture cases,
24 CPU-hour embedded fuzz campaign, and independent review are completed.
