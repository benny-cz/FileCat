# CAB strict catalog cross-platform lane, 29 November 2026

The registered `WP-W3` strict catalog selection passed **26/26** on each of
`win-x64`, `linux-x64` and `osx-arm64`. All three runs used the exact Git archive
of commit `7ef13cdf7521c517856b9a9e4db57cd1ec244b82` (tree
`2ab53dd23b810c3ad45a001102b54f053b5fa77c`). The source packet SHA-256
is `154eebe5a7816d217540043162852dcb5579ae203dfcf5dba8318eca98e12d59`;
the case inventory SHA-256 is
`69b425e7531ab468e6b032eba5bd7c5c158ee3b09df4f8ade1138337f1368773`.
`check-test-run.py` accepted each receipt against that packet and inventory.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W3-win-x64-7ef13-20261129/receipt.json) | `8986eebdf4d630672e8e18532141d2b41a4179d5859739358c01efe6137eb921` | `ec6f79ad18864cee351ae610218fcdf6b9d4d974f89d2e5843614eb8408e405b` |
| `linux-x64` | [receipt](runs/WP-W3-linux-x64-7ef13-20261129/receipt.json) | `4b7b9c617fa34d0c967a8472315f9e5bef350714e0d7ef94006dc980b0b23c40` | `e8f0f004b46959d16eb1d4f2b12ef789c1f90540f088559070961256d47794cb` |
| `osx-arm64` | [receipt](runs/WP-W3-osx-arm64-7ef13-20261129/receipt.json) | `9be9a78edabe51c4deac466166cd7d2c16e59750d1c17d59d91f3bf824ce7d81` | `c546e87a3f42450cc9532b22f031780b3f720075b9a4012525e3c4d384bdd05e` |

This selection covers strict single-cabinet admission, physical witnesses,
refusal order and wire reasons, I/O faults, read and logical bounds, exact LZX
payload limits, expansion and cancellation, and witness wire checks. It is a
package slice: `ArchiveCabMetadataTests`, `ArchiveCabFeaturesTests`, the real
worker assessment and verification pipeline, and the parent endpoint checks
listed in `TESTS.md` §2.17 still need registered qualification. Quantum
admission remains blocked by `CABQ-source`.
