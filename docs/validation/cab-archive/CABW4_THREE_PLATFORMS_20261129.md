# CAB writer and MSZIP encoder cross-platform lane

The registered `WP-W4` Core selection passed on all three test machines from
the exact Git archive of commit `b2ed9aae1e7dd9c82b12dc61762aa0eaabe7f020`
(tree `31e10e0bb0dfb3cb88d7a41ad75a182506cc8d7b`). The source packet
SHA-256 is `ca0ba8a172d2d990c28094c909cae778305f954afff541bf68564150030706a8`;
the case inventory SHA-256 is
`36fc1a4cb7304f34fc90a3acd666f73c0761d3bdef5cf07eec2cb962f33c7780`.
`check-test-run.py` accepted every receipt against that packet and inventory.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 | Result |
|---|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W4-win-x64-b2ed-20261129/receipt.json) | `4be7998309c22067e86202223ab0455498410c6bdb1149f757fe1a5e0a0e48b4` | `eb76e6277048acd560ded779ce42dc33b2e07d153cbbf958a4af9eb8ff788739` | 18 passed |
| `linux-x64` | [receipt](runs/WP-W4-linux-x64-b2ed-20261129/receipt.json) | `993228c60c2e398ade407cf14cc55a7227a6860f3f91ac03f66327f156740886` | `4fda0fb49830054dd1f9b7746aca05866a4ff3b9488d72cd8b4acb23640b56f0` | 17 passed, Windows control skipped |
| `osx-arm64` | [receipt](runs/WP-W4-osx-arm64-b2ed-20261129/receipt.json) | `e5ab406a668716b7651b3446ab92780c23bd641af291e5f056251efb498971f8` | `3049e649d4db77dd4d53a9fd7717aa315b690b21ffd6d2697cad7eba2acd8bbe` | 17 passed, Windows control skipped |

The selection checks stored and MSZIP output with `StrictCabCatalog` and
`CabReader`, standard offsets, the single header and folder-table rewrite,
raw reserves, empty folders, frame counts, computed zero checksums and the
maximum cabinet length. The MSZIP tests use FileCat's decoder and the .NET
runtime's independent inflater, five deterministic incompressible frames,
levels 1–3 and both frame-size boundaries. The opt-in Windows test verified
that the pinned `cabinet.dll` extractor reads a cabinet containing FileCat's
32,775-byte worst-case MSZIP block and a second file.

WP-W4 remains Planned until its WP-W3 dependency is qualified. This lane does
not establish the later transform and rewrite packages.
