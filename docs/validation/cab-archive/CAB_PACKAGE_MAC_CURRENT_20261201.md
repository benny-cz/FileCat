# Current-source macOS package route

The macOS arm64 app was built from the clean Git tree at commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, using
`eng/package-macos.sh` and .NET SDK 10.0.101. The package source and inputs
remain unchanged on the evidence commit. The app ZIP has SHA-256
`1099f481fb46783b8fef70bc70fa65d262ca10a0e84b8bba772683ba351d35be`;
its SPDX SBOM has SHA-256
`5f4f587c4c23aaab85051a776e584513faaf2494d0001ef0405726c3e7780f14`.
The app passed `codesign --verify --deep --strict` after unpacking. The
packaged `FileCatArchiveWorker` has SHA-256
`3b73d46b4cf21ad988576f7065ac0b8069dc23d58ae19909631c1140b3a5ca83`,
equal to both the ZIP entry and the SBOM's file record.

| Lane | Result | Original TRX SHA-256 |
|---|---:|---|
| App package route, including CAB Pack, Add, Delete and Test through the qualification composition | 13 passed, 0 skipped or failed | `f31688ab9c39f23ab682c67c625884c79f14cc3c6e22c92e88d30c0904be0e26` |
| Packaged sandbox launcher and worker boundary | 14 passed, 0 skipped or failed | `8df14b3f1edcd7270bad8d937848fb799d4236a7c66453ff1c52c40539a90bcc` |

The original package ZIP, SBOM, extracted worker, both TRXs and two
`filecat-cab-evidence/1` package receipts are retained together in a local
evidence packet, SHA-256
`506476211a5193883871c9401c75dba53d4e12ead3be188aed98fc2431c5abfa`.
The `package-app.json` receipt has SHA-256
`0bab311ef581ad89fb84e0ccc5321169c33f56e80191fbb885f879573feb41ee`;
`package-launcher.json` has SHA-256
`045233846d2311002cd9755d8c010f2941121960b3edcaeea06d64bcac0f756b`.
The packet was reopened to check that each receipt's source hashes match its
seven archived files, and the worker bytes were read directly from the ZIP.

This is the current pre-list package component of WP-X1. The ten-format fuzz
seals, three `/r2` bundles and `AWQ-manifest/r2` remain open. No production
CAB route is listed or approved by this result.
