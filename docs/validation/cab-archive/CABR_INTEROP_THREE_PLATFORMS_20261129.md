# CAB reader corpus R, three platforms

The `CabInterop read` reports contain the same 239 case identities, cabinet
lengths and result order on `win-x64`, `osx-arm64` and `linux-x64`. FileCat
passed **239/239** on each platform. Member results, notes and warnings agree
except for the expected operating-system policy in `R-19 unsafe-names`.
Three generated signed-cabinet hashes differ because the test signer creates
a fresh key and certificate in each process; the case outcomes and lengths
agree. The reader source directories are unchanged between the earliest tested
commit and this record.

| RID | Tested commit | Report | Report SHA-256 | FileCat cases |
|---|---|---|---|---|
| `win-x64` | `e00b4b48b311e45105ad9e0281ef27260be02f73` | [report](runs/WP-R7-interop-win-x64-20261129.json) | `bbdd327b19b9f5271994ab9cadce357affe58f34e7f52c19448f72af8e97f4cb` | 239 passed, 0 failed |
| `osx-arm64` | `ff598e80fcdb1165441a36f9c04e0fc18a649060` | [report](runs/WP-R7-interop-osx-arm64-20261129.json) | `bb6d42535b17af3fa33d06fba88586ddce7793af6c08847b54bccd33008c9b13` | 239 passed, 0 failed |
| `linux-x64` | `62fe5ab415845ac132d18d336be1011f9ec9e800` | [report](runs/WP-R7-interop-linux-x64-20261129.json) | `b5dd32f12020e500fdc48ec21926bf381c797317e2e01d9f65df60e2e6bc0baf` | 239 passed, 0 failed |

The Linux run used an exact Git archive with SHA-256
`2ae7c9ac53a3dcf89a491824b037ca31489ec1fb809ae1ee16261990920a8766`.
Its report tool records two names that bsdtar 3.7.2 extracted but the .NET
runtime could not reopen after decoding the raw directory-entry bytes. The
independent bsdtar cross-check matched 11 of R-01 through R-14 on Linux and
macOS; the known differences are R-10, R-11 and R-12. Windows matched 13 of
14. These cross-checks are recorded separately from FileCat's pinned results,
as `TESTS.md` §7.1 requires.

This establishes G-READ (c). The other G-READ conditions remain open.
