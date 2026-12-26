# Source-074 Windows installed package route

The Windows setup was built from source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, with the pinned Inno
Setup 6.7.1 compiler. The source packet SHA-256 was
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
The setup SHA-256 was
`81dcb9d82bcc0686f7646b26b66dfa66ed93f885479b4683eda26d9b588b6f03`;
its installed worker SHA-256 was
`798973d064c4fa4ceafa08c4141e2603f5db3b8d317460869a8c9329a616fea0`,
matching the portable worker. The pinned compiler installer SHA-256 was
`4d11e8050b6185e0d49bd9e8cc661a7a59f44959a621d31d11033124c4e8a7b0`.
The compiler and setup build receipts verify the frozen 119 input files, an
unchanged payload, the setup SBOM, and the compiler version.

A disposable Windows Sandbox installed the setup to native NTFS and ran the
13-case packaged App route at medium integrity as a standard user. The first
run passed 7 and timed out in 6 UI cases. The bootstrap retried after resetting
the user state; the second run passed **13/13** with no failures. The passing
selection has the same 13 test names as the
[portable ZIP route](CAB_PACKAGE_WINDOWS_PORTABLE_074_20261201.md). The
[installed route receipt](runs/WP-W10-package-074/windows-installer-package-route-074.json),
SHA-256 `8363a85149749ee8f067ca73ac7fc280250bcd00daeb987f8e8dbf40281987f0`,
binds the setup, worker, test assembly, both attempts and the Sandbox
environment. The original first and passing TRXs have SHA-256
`d6198d567db99b002baccdc60dbfc282035f9ba6cd5c26dcfaefbb241abcd4e2`
and `43420e5bcee29b91c15d38e0ecc46449ea6480af6650149febd66fc41a144be7`.
The committed TRX copies replace only host identity and path prefixes; the
receipt builder verified unchanged test names and outcomes. The local raw
evidence packet SHA-256 is
`560d27fea3f98893c73b3508fd73161455ea8b371a503a60e2aa9b2dbc368b`.
The installer runner, Sandbox runner and receipt builder script hashes are
`9bfe5603ae0cd2b2907b0025cb80c61604d8765de04055872aaed5e5a540aa43`,
`afc856d1b77176931f0376a137e1dcb8085e1dbd8a701ccd343d390ba4e5f316`
and `2ffb89d0099fef0ae35baec7b1d76ee335b68aea3705ee519383a1cd1a5323e2`.

The source-074 Windows portable and installed package routes pass. The
Windows budget measurement remains separate WP-W10 work.
