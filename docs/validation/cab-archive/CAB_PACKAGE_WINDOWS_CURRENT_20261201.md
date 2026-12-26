# Current-source Windows portable and installed package routes

Windows x64 built the unsigned portable ZIP and setup from the clean Git tree
at commit `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`. The matching source
packet has SHA-256
`d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.

| Route | Package SHA-256 | Packaged worker SHA-256 | Result |
|---|---|---|---|
| Portable ZIP | `4474dcd8837d2264ce68efd614e469356e1f8ca7e48075f5d5fea70e31a0c6ae` | `993fc64169b87bfbb00c1cbc7916b60439acc4a018f77c3f1001d40135087784` | [TRX](runs/WP-W10-package-1e2/windows-portable-package-route-1e2.trx), SHA-256 `5d76f1b5736bc08bcad12c54d7bb9893b99a87758ae5d4a45090327e9a2b6ced`; 13/13 passed |
| Installed setup | `24f1f8c95d5de04510839daf05ef76313955e4074f11a1994c61ea227b761da4` | Same bytes at `C:\Program Files\FileCat\FileCat.exe` | [receipt](runs/WP-W10-package-1e2/windows-installer-package-route-1e2.json), SHA-256 `80f0a1dc3d36bd87ac9c7b98696452a9cdc20f17d7f9384375e997e2fd7a14a8`; [TRX](runs/WP-W10-package-1e2/windows-installer-package-route-1e2.trx), SHA-256 `875570a6bf5a0048d3a4ed444674da82fcf3d2a50c80ef51319dabcba0731e5a`; 13/13 passed |

The portable ZIP's SPDX SBOM has SHA-256
`d4bdec9bdac3aba71e1646965c2bfc2113f784be7032c2bc5e9e1d66f847f0cd`.
The pinned Inno Setup 6.7.1 acquisition verified the installer bytes with
SHA-256 `4d11e8050b6185e0d49bd9e8cc661a7a59f44959a621d31d11033124c4e8a7b0`.
The [compiler receipt](runs/WP-W10-package-1e2/compiler.json), SHA-256
`a3cbfaeacf70a2c3743437fd4865b4ace996a38a76c38bf0ce0a909592a831a4`,
and [installer build receipt](runs/WP-W10-package-1e2/installer-win-x64.json),
SHA-256 `685e3cd93deae3b73c2ae26fb0aee14d1082c2adaa079cc7814ba2f9d3908ce1`,
record the frozen compiler inputs, successful unsigned compile, unchanged
inputs and agreement with the setup payload SBOM. The temporary compiler was
uninstalled after the build.

The setup installed in a disposable Windows Sandbox on a native NTFS VHD.
A medium-integrity standard user ran the same 13-case selection as the
portable route. The initial selection had one TarZstd UI readiness timeout
([TRX](runs/WP-W10-package-1e2/windows-installer-initial-1e2.trx), SHA-256
`14b27b9d66720415b6c24d616a46cec6307baeab95f886aee4a93a59a82065f2`);
the warm selection passed 13/13 with no skips or failures. The
[environment record](runs/WP-W10-package-1e2/windows-installer-environment-1e2.json),
SHA-256 `5555d76ca0e7d0f41dfe41c7c067e82317531ce1a3f61d73846145d33a3a248b`,
binds the standard-user and NTFS observations to the ignored raw logs.
The installed worker SHA-256 equalled the portable worker SHA-256. Original
packages, receipts, logs and TRXs remain under `{repo}\.tmp` in the
current-source package and Sandbox result directories. Committed TRXs and
receipts replace machine identity and local path prefixes with role labels;
TRX test names and outcomes are unchanged.

This completes the current-source Windows portable and installed package
components of WP-X1. Linux's current-source package route, the affected
native fuzz floors, `/r2` bundles and independent review remain open. No
production CAB route is listed or approved by these results.
