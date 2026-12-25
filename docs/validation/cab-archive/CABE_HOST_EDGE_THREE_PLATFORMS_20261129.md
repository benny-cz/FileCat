# Embedded cabinet host edge lane

The expanded `WP-E2` selection passed on `win-x64`, `linux-x64` and
`osx-arm64` from the exact Git archive of commit
`acde5a0e2c0d69159140fccb59b140bd10882dff` (tree
`1f14d9cef15c553868421163db8861c9e5eab58a`). Its source-packet SHA-256
was `30373fb9a1a0bde1d44fb56b25c8afb98a06ec6e7d166deb616a8ae8a6873035`;
the committed case-inventory SHA-256 was
`24d930de193d4d81be1aab42f9ae342255f11ead223b7a0e4a883c5d0dff8d87`.
`check-test-run.py` accepted the original TRX, assemblies, inventory and
source packet for every platform.

| RID | Core | App | Receipt SHA-256 |
|---|---:|---:|---|
| `win-x64` | 17 passed | 5 passed | [receipt](runs/WP-E2-win-x64-acd-20261129/receipt.json) `b3eb6fde759ef0f194852ae847e951e8ed7c81d54468b0314e540635d38fa383` |
| `linux-x64` | 17 passed | 5 passed | [receipt](runs/WP-E2-linux-x64-acd-20261129/receipt.json) `ce057db9fa6f66f3db809320e6df23192680cf34ba0fa3ffe24eadd905d25097` |
| `osx-arm64` | 17 passed | 5 passed | [receipt](runs/WP-E2-osx-arm64-acd-20261129/receipt.json) `5d0edb48cb12b37362a7323d421ca42e6dd3c0d6d5eb107f5c618d76ff1cbddd` |

Four new Core cases check that two external cabinet cursors retain independent
offsets when one closes; a damaged candidate with a valid CAB prefix is
rejected and a later arriving neighbor changes the listing; an elevated host
warns and refuses nested open while allowing a cabinet copy; and a cabinet
copied out of its host opens as an ordinary cabinet. The previously registered
host and read-only cases passed in the same selection. The retained TRX files
are beside each receipt.

This qualifies the registered selection at this tree. WP-E2 and G-EMB remain
Planned while the complete fixture matrix, fuzz campaign and independent
review are completed.
