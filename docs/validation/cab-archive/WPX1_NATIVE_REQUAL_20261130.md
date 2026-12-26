# Ten-format native requalification, current source

The integrated CAB candidate at commit `105280f58fc93d79ec5e4a48d7849a4ce9be22e5`, tree `5312b554aa85212b194d0d9103064c0713800165`, used the pinned source packet SHA-256 `b93953445d487118d996207ad3fe311b8b4e5445e8f6ffd3e862112c11e9b8ed`. Each machine ran the shared input-attribute and witness regressions, the five named App native classes of `TESTS.md` §2.30, and its [installed or packaged worker route](CAB_PACKAGE_ROUTES_20261130.md). The receipts retain the raw TRX files and name a passing real-worker case for each of Zip, Tar, TarGzip, TarBzip2, TarZstd, SevenZip, Gzip, Bzip2, Zstd and Rar5.

| Platform | Core contract cases | App native selection | Package route | Receipt |
|---|---:|---:|---:|---|
| Windows x64 | 25 passed | 67 passed, 25 platform skips | 13 passed | [native ten formats](runs/WP-X1-native-105/win-x64-native-ten-formats-105.json), SHA-256 `a9959739a534ddb2205ef7999e78ee159f4cd7fa133e8cdc7d4e2d22832ec6a6` |
| Linux x64 | 25 passed | 46 passed, 46 platform skips | 13 passed | [native ten formats](runs/WP-X1-native-105/linux-x64-native-ten-formats-105.json), SHA-256 `c18032b9f41988adf78ddc9de0c60f213315a43f52074f4a33b9d80ea788b648` |
| macOS arm64 | 25 passed | 33 passed, 59 platform skips | 13 passed | [native ten formats](runs/WP-X1-native-105/osx-arm64-native-ten-formats-105.json), SHA-256 `e4c8844b128721f4e427544905bf7957538f03ef81528b3bc3484b7eb356e1d5` |

Every selected TRX had zero failures. The skipped cases target other operating systems or explicit native environments. The Mac native selection does not itself run the sandboxed creation cases; its 13-case packaged app route supplies the passing Mac worker evidence. The Windows selection used the pinned portable worker and a standard-user NTFS temporary directory; the separate installed setup route passed under a standard user on a native NTFS virtual disk. Linux used the installed `.deb` worker. The original runner logs remain under `{repo}\.tmp\cab-final-f7755c9-results` in `windows-native-requal-105`, `linux-native-requal-105` and `macos-native-requal-105`.

This completes the named native-format regression selection of WP-X1. G-REQUAL still needs the affected and shared fuzz floors, `/r2` bundles, the pre-list manifest, and final candidate checks. The complete suites and package routes are recorded separately; no production CAB route is listed by this result.

## SevenZip password fuzz pair

Two candidate `17e6440816a9e3a4148b3992008003341c7c3392` `sevenzip-password` runs finished cleanly on the disposable Ubuntu VM. The guest sealer used the packet with SHA-256 `3d9e6f77a32f9b6e1d2368c8ff3850419a8a821f930def19447be7ccbf1131c1`; the host verifier independently accepted both copied transports, including their canary, replay, short run, instrumented binaries, seed corpus, method reach and minimum 15,120 CPU seconds per run. The [pair receipt](runs/WP-X1-sevenzip-password-17e.json) records 18,521.460038 and 18,385.920616 CPU seconds, 17,414,811 combined executions and the transport hashes. This is 10.252 CPU hours for one target; it does not by itself pass the SevenZip family or G-REQUAL floors. The remaining candidate runs and any required replay after later relevant code changes remain open.

## SevenZip writer fuzz pair

Two `sevenzip-writer` runs on the same candidate finished with 15,856.421589 and
15,955.236542 CPU seconds. Their one slow-unit report apiece was retained as a
libFuzzer timing report; no disqualifying artifact appeared. The guest sealer
and the independent host verifier accepted both transports, including the
instrumented method reach, canary, replay, short trial and seed checks. The
[pair receipt](runs/WP-X1-sevenzip-writer-17e.json) records the 429,818
combined executions, hashes and local transport paths. This is 8.837 CPU
hours for one more SevenZip target, with the family and G-REQUAL gates still
open.
