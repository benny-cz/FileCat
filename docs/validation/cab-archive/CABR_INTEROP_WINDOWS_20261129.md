# CAB reader interoperability on Windows

The `read` form of `CabInterop` ran on `win-x64` from source commit `e00b4b48b311e45105ad9e0281ef27260be02f73`. Its [JSON report](runs/WP-R7-interop-win-x64-20261129.json) has SHA-256 `bbdd327b19b9f5271994ab9cadce357affe58f34e7f52c19448f72af8e97f4cb` and records 239 passed cabinet cases, zero failed. The runner was built in Release with .NET SDK 10.0.101.

7-Zip 24.01 cross-checked R-01 through R-14: 13 cells matched. R-10 collapsed duplicate names and is an expected independent-reader difference under `TESTS.md` §7.1. The runner found no `bsdtar.exe` on this Windows machine and recorded it as absent.

G-READ (c) remains pending the Linux corpus R report and review of the combined matrix.
