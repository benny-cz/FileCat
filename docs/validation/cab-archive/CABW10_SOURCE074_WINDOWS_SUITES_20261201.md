# Source-074 Windows full suites

Windows x64 tested source commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree
`d1016c5dc723e94a1bb1bacf2a71409e3014998a`, with the pinned source
packet SHA-256
`468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`.
All five complete suites passed with zero failures:

| Suite | Passed | Skipped | Original passing TRX SHA-256 |
|---|---:|---:|---|
| Core | 11,881 | 1,494 | `d849f35392f836a361c94946efdd01dc776a1c7c2fa8157e93cb46876e00e37b` |
| App | 3,986 | 330 | `31a8a289f95c490b1c50be2d3a7c7545022daaa7830581ee7da36bb518b8393c` |
| Platform.Windows | 1,610 | 1,078 | `2076c75e3ef50abe591ae728b14228fb499728b0baad9f4f3167806da7ce0fde` |
| Remote | 2,600 | 220 | `1970749573f4917997bc3704f0717d5db397ff155a7982e0308d4a4e16226545` |
| Rendering | 989 | 11 | `a7475a7ca26973ee9a2a477ea738fa3e84b74da8ed91eab1719830a36df37b86` |

The [inventory-checked five-suite receipt](runs/WP-W10-suites-win-x64-074/receipt.json),
SHA-256 `2da49ae54defadb5f8bf6ce45b2322be23d4eadf5f83d1ce9e6cef398edb2e4b`,
binds each complete selection, original passing TRX hash, test assembly,
required cases, source packet, commit and tree. Its
[provenance](runs/WP-W10-suites-win-x64-074/provenance.json), SHA-256
`25aeb0bc404018779c51a23316fc20415c1eb561b07b8934ea695cedb853152e`,
and [summary](runs/WP-W10-suites-win-x64-074/summary.json) record the direct
runner results. The receipt wrapper copied the TRXs without changing their
bytes; its script SHA-256 was
`6b3fc5ae1b6706523523b5bba8f8f459968c633c51c9eb636fd057f45f7f5373`.

The first restricted Core run had 42 filesystem-permission failures, so Core
and App were rerun outside that sandbox. The first elevated Platform.Windows
run used `C:\Windows\Temp` and had 94 failures, mostly from protected-tree
and private-ACL checks. A workspace temp with inherited broad ACLs reduced
that to 74. With a private user temp, all those checks passed; three then two
registry export cases failed under parallel collection execution but passed a
focused three-case retry. The complete Platform.Windows suite passed with the
private temp and `xUnit.ParallelizeTestCollections=false`, a supported
[xUnit VSTest run setting](https://xunit.net/docs/config-runsettings). No
product or test source changed between attempts. The passing Remote and
Rendering suites used the same private temp.

The [attempt hash record](runs/WP-W10-suites-win-x64-074/attempts.json),
SHA-256 `ea210d07ea9f92ecad76965a48066d9edd48a4d85c930c89045fe4df091c79d4`,
identifies every passing and failed complete TRX and log. All ten original
TRXs and logs are retained in a local scratch packet with SHA-256
`505eefe06cdd1c3de7a22da843489c17e2d2ea3c1441c3ac5819749ef8d4cb24`.
The passing packet assembler script SHA-256 was
`891aad7efe552051ef862f06576f16ac3af22591aec62151a4488875d00a9d81`.

This establishes the Windows full-suite component on source 074. The
three-platform full-suite condition is now satisfied; other G-WRITE
conditions remain separate.
