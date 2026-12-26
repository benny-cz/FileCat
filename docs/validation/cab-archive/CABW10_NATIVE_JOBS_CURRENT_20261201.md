# Current-source native CAB job lanes

The Windows and Apple Silicon native CAB job test classes ran from source
commit `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`. Both machines verified
source packet SHA-256
`d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`
before the run. The product and test inputs are unchanged by the later
branch commits; the later fuzz harness changes are test-only.

| RID | Test project and backend | Passed | Failed | Skipped | Retained TRX SHA-256 |
|---|---|---:|---:|---:|---|
| `win-x64` | `FileCat.Platform.Windows.Tests.CabNativeJobTests`, native Windows backend with `FILECAT_ARCHIVE_TXF_NATIVE=1` and the current packaged `FileCat.exe` | 16 | 0 | 0 | [TRX](runs/WP-W10-native-jobs-1e2/win-x64-native-cab-jobs-1e2.trx) `bd961900d9029d4bd419958620ff6097599a674c4d109be12a8bd4c3e9592357` |
| `osx-arm64` | `FileCat.Core.Tests.CabNativeJobTests`, native Unix backend | 17 | 0 | 0 | [TRX](runs/WP-W10-native-jobs-1e2/osx-arm64-native-cab-jobs-1e2.trx) `2e4b3432b7c2096481194f0ce3704f74d31beed8a1eae0fc98b24e165f8ee8c1` |

The Windows worker SHA-256 was
`993fc64169b87bfbb00c1cbc7916b60439acc4a018f77c3f1001d40135087784`,
matching the current portable package. The 16 Windows cases exercised CAB
creation with Stored, MSZIP and LZX profiles, add, replace, rename, delete,
attributes, move, signed-change and refusal flows. The 17 Mac cases exercised
the corresponding Unix backend flows. The complete current-source suites
also cover the CAB Test command and its application routing.

The retained TRX copies replace only machine, user and absolute checkout
identifiers. The original and retained `testName`/`outcome` pairs are
identical. Original TRX SHA-256 values were
`20b9f82f1ebfb5beb7acf9a0b2be8063d86a2280134652445d42b281dcec03e8`
(Windows) and
`7262e8d516996196577e76b7a3671f58b083d93d4ac3b5736f782246b02d07da`
(macOS). The Ubuntu native job lane and three-platform route packet remain
pending.
