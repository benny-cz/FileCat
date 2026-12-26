# CAB reader interoperability on Apple Silicon

The `read` form of `CabInterop` ran on the authorized `osx-arm64` machine from source commit `ff598e80fcdb1165441a36f9c04e0fc18a649060`. Its [JSON report](runs/WP-R7-interop-osx-arm64-20261129.json) has SHA-256 `bb6d42535b17af3fa33d06fba88586ddce7793af6c08847b54bccd33008c9b13` and records 239 passed cabinet cases, zero failed. It includes the committed `M:`, `B:`, `S:` and `H:` fixtures available at that commit.

The independent bsdtar 3.5.3 cross-check ran on R-01 through R-14. Eleven cells matched the pinned results. R-10 differed in duplicate-name collapse and Unicode normalization; R-11 differed in unmarked name decoding; R-12 rejected the cabinet containing a folder without data. These are cross-check differences of `TESTS.md` §7.1 and do not decide G-READ. The Mac had no `7z` executable in PATH, which the report records as absent.

G-READ (c) remains pending the Windows and Linux corpus R reports and review of the combined matrix.
