# Source-074 Windows native CAB job lane

The Windows x64 test machine ran the complete 16-case `FileCat.Platform.Windows.Tests.CabNativeJobTests` selection
from commit `074977cb97318c2879c212808c5a885a37be3ecd`, tree `d1016c5dc723e94a1bb1bacf2a71409e3014998a`, with the
pinned source packet SHA-256 `468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`. The jobs used the
worker of the source-074 Windows portable package (`FileCat.exe` SHA-256
`798973d064c4fa4ceafa08c4141e2603f5db3b8d317460869a8c9329a616fea0`, the package of the
[portable route record](CAB_PACKAGE_WINDOWS_PORTABLE_074_20261201.md)) through `FILECAT_ARCHIVE_APP_ASSETS`, with
`FILECAT_ARCHIVE_TXF_NATIVE=1`. The lane ran unelevated at medium integrity with serialized test collections, after
the Windows budget selection had finished, so the two did not overlap.

It passed **16/16** with no skip or failure. The test names equal those of the earlier
[source-1e2 Windows lane](runs/WP-W10-native-jobs-1e2/win-x64-native-cab-jobs-1e2.trx).

| RID | Test assembly SHA-256 | Original TRX SHA-256 | Committed receipt |
|---|---|---|---|
| `win-x64` | `ac21cd14f4185dcaf38a3805d00e30977027d0c104686f4a3df6035fea86edd0` | `b69e72ab04e294a9797b5dc57fd57d2e8327267af4ca202118546d7422ad7773` | [Windows receipt](runs/WP-W10-native-jobs-074/win-x64-native-cab-jobs-074.json), SHA-256 `c63ec684c5e8df12901eefac5b2536b5dde4e2ce8a39edeceb57cd9040ed81a6` |

The test assembly equals the one of the source-074 Windows full suites. The committed TRX copy replaces only
machine identity; the receipt builder checked that every test name and outcome stayed identical. The raw evidence
(TRX, log, binary hashes, integrity record, runner output and the run scripts) is retained in a local scratch packet
with SHA-256 `f42b350bd897d4c9929342d2c2cefc7576dbf01350c2332b498d9ef7f5ac268c`.

With the [Unix lanes](CABW10_NATIVE_JOBS_074_UNIX_20261201.md), the native CAB job backends of all three platforms
have passed at source 074.
