# Current-source Windows full suites

Windows x64 tested source commit `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree `a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, from the exact source packet SHA-256 `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`. The [inventory-checked five-suite receipt](runs/WP-W10-suites-win-x64-1e2.json), SHA-256 `403879287d0c6db3fc87881312c19720fd72e78e8abd3942a0c8a64940e9d490`, binds each test assembly and role-redacted TRX to its full selection and required cases.

| Suite | Passed | Skipped | Failed |
|---|---:|---:|---:|
| Core | 11,881 | 1,494 | 0 |
| App | 3,982 | 331 | 0 |
| Platform.Windows | 1,610 | 1,078 | 0 |
| Remote | 2,600 | 220 | 0 |
| Rendering | 989 | 11 | 0 |

The first full pass completed Core, Platform.Windows and Remote, but had three App failures and one Rendering failure. All three App cases passed an immediate focused retry. A second full App run had one different intermittent Git badge failure; that case passed its focused retry. The third **complete** App run finished 4,313 cases with zero failures. The Rendering failure came from an NTFS-compressed test scratch directory; after removing that compression, its focused case and the **complete** 1,000-case Rendering suite passed. No source or test binary changed between these attempts. The [raw-attempt hash record](runs/WP-W10-suites-win-x64-1e2-raw-hashes.json), SHA-256 `cdc680960f7de8b59d5b7950996a3149a74d4e59de60394e765345baf4f920ab`, retains the failed and passing TRX and log identities in the ignored local run store.

This establishes the Windows full-suite component on the tested source. The current Windows and Apple Silicon [scale and budget selections](CABW10_CURRENT_WINDOWS_MEASUREMENTS_20261201.md) also passed. The current Linux full suites, G-WRITE fuzz family, and independent review remain open; G-WRITE (e) remains Planned until all three platforms qualify.
