# CAB dialog and Save copy lane

The registered `WP-W8` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`9adc418fd0581c7c12a72671aa824874c31dcc14` (tree
`0040aacdfe172cbb2cc032681c252ffcc986f5bb`). The source-packet SHA-256
was `e8cb2da7822a763eadb9952818f5cde3c1453f332f85dc78d4e52a4f366ca39f`;
the committed case-inventory SHA-256 was
`91415d5515290699794c087f2999edb944c61fe75a341c240d0d2f6e0d9068d4`.
`check-test-run.py` accepted each original TRX, test assembly, inventory and
source packet.

| RID | App | Core | Windows native | Receipt SHA-256 |
|---|---:|---:|---:|---|
| `win-x64` | 16 passed | 3 Unix-only skips | 2 passed | [receipt](runs/WP-W8-win-x64-9ad-20261129/receipt.json) `910cfdbdf604d8ce566fdbb83424c19befbcb5821b837725216c55a832de0b4c` |
| `linux-x64` | 16 passed | 3 passed | — | [receipt](runs/WP-W8-linux-x64-9ad-20261129/receipt.json) `6ab7a77c2dcbffede85597523344c7711e6be8276f0f0b5cdc66b626d7fc34a0` |
| `osx-arm64` | 16 passed | 3 passed | — | [receipt](runs/WP-W8-osx-arm64-9ad-20261129/receipt.json) `72fb3b695e1db6ce9c3427826fd31b5a3436dffcf21801fd0fc1b7526bb83159` |

The App selection covers new and existing CAB Pack paths, signed-target
refusal, signed change hints, and the full viewport class at its registered
font sizes and window layouts. The Core selection checks strict no-replace
Save copy publication on Unix, including an occupied destination and a name
taken after staging. The Windows native selection checks the final creation
claim and the same race at the platform boundary. The retained TRX files are
in each linked run directory.

WP-W8 remains Planned until WP-W7 and the remaining package conditions pass.
This receipt qualifies only the named registered selection at the tested tree.
