# CAB reader final corpus replay on Windows and Apple Silicon

The Ubuntu collector combined every terminal clean short and long corpus and
the synthetic seeds for the eight source-5a12 CAB read targets into 11,937
distinct inputs (SHA-256
`bbc244f605d5d9a212e6397a58bfee1e9fdf5def59b5f23c9ada6149bbecc53a`).
It separately collected 1,323 inputs for the corrected source-1e2
`cab-reader` target (SHA-256
`36e8e6e91420ee78e947fa27a4497bfb4507f2b8ae24fe807975a8cdee0950ee`).
`verify_collected_corpus.py` checked the hashes, member names, content digests,
and target manifests. Both full archives remain in the ignored local evidence
store.

Windows x64 and Apple Silicon each built the fuzz harness from local candidate
`4693358d699c43ec5b9bd63642486112479073bd` and replayed all 13,260
inputs. `verify_corpus_replay.py` independently recomputed each corpus digest
from the retained archive, matched every target's file count and report
digest, and found zero failures. The four retained report packets have only
role-labeled tar headers.

| RID | Corpus | Retained reports | Host verification | Result |
| --- | --- | --- | --- | --- |
| `win-x64` | source 5a12, eight targets | [packet](runs/CABR-read-family-469-20261201/win-x64-read-5a12-replay.tar.gz) | [receipt](runs/CABR-read-family-469-20261201/win-x64-read-5a12-verification.json) | 11,937/11,937, zero failures |
| `win-x64` | source 1e2, reader | [packet](runs/CABR-read-family-469-20261201/win-x64-reader-1e2-replay.tar.gz) | [receipt](runs/CABR-read-family-469-20261201/win-x64-reader-1e2-verification.json) | 1,323/1,323, zero failures |
| `osx-arm64` | source 5a12, eight targets | [packet](runs/CABR-read-family-469-20261201/osx-arm64-read-5a12-replay.tar.gz) | [receipt](runs/CABR-read-family-469-20261201/osx-arm64-read-5a12-verification.json) | 11,937/11,937, zero failures |
| `osx-arm64` | source 1e2, reader | [packet](runs/CABR-read-family-469-20261201/osx-arm64-reader-1e2-replay.tar.gz) | [receipt](runs/CABR-read-family-469-20261201/osx-arm64-reader-1e2-verification.json) | 1,323/1,323, zero failures |

The [aggregate receipt](runs/CABR-read-family-469-20261201/cross-platform-replay.json),
SHA-256 `2432f785d3bb3f4d1bc00f75bff8164dbd611810e7dbc1406c8001cba1c9f6ff`,
binds both source corpus hashes and every report and verification hash. This
completes the final corpus replay portion of G-READ (a). The
[mixed-candidate fuzz floor audit](CABR_READ_FUZZ_MIXED_469_20261201.md)
still requires the plan's independent input-equivalence review.
