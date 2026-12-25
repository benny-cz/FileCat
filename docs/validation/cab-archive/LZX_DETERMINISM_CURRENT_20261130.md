# LZX first-tuple determinism, current source

The three machines ran `CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms` at commit `105280f58fc93d79ec5e4a48d7849a4ce9be22e5`, tree `5312b554aa85212b194d0d9103064c0713800165`, from the common source packet SHA-256 `b93953445d487118d996207ad3fe311b8b4e5445e8f6ffd3e862112c11e9b8ed`. `FILECAT_CAB_CORPUS_DIR` was set on all three runners. The frozen [six-item corpus](CORPUS.json), record SHA-256 `91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`, includes the pinned x64 ReadyToRun C3; the test itself verifies every input length and SHA-256 before encoding. It compares two runs of all seven built-in inputs and all six corpus items at every window 15–21 and both levels with the pinned payload hashes.

| Platform | Result | Raw TRX SHA-256 |
|---|---|---|
| Windows x64 | 1 passed, 0 failed; 17 min 33 s | [TRX](runs/WP-L5-determinism-105/lzx-determinism-windows-105.trx), `403b69a5b6a6e9b1bf63c68845cb07b7e9ba699123942883670b80a5ed6bd4b1` |
| Linux x64 | 1 passed, 0 failed; 16 min 18 s | [TRX](runs/WP-L5-determinism-105/lzx-determinism-linux-105.trx), `da4be4fa4ffb99aca4f234fc09ba2185504c9e47869fd0951def04c0a66bed52` |
| macOS arm64 | 1 passed, 0 failed; 7 min 26 s | [TRX](runs/WP-L5-determinism-105/lzx-determinism-macos-105.trx), `b6bd9c2754e79ce938f3c085fc5c208e6d998c9031ab81754742a88c0b8b06ea` |

The retained [Windows](runs/WP-L5-determinism-105/lzx-determinism-windows-105.log), [Linux](runs/WP-L5-determinism-105/lzx-determinism-linux-105.log) and [macOS](runs/WP-L5-determinism-105/lzx-determinism-macos-105.log) logs show the same selected test. The [Linux runner](runs/WP-L5-determinism-105/run-linux-105.sh) and [Mac runner](runs/WP-L5-determinism-105/run-macos-105.sh) record their exact corpus paths and commands. Windows ran the Release Core project from the detached source-105 checkout with `--no-build`, the same test filter and `FILECAT_CAB_CORPUS_DIR={repo}\.tmp\cab-corpus-six`; its raw log and TRX are retained here. Product, benchmark and determinism test source is unchanged between this commit and the first-tuple matrix W commit `c41578ddc`; later commits in the isolated branch contain validation tooling and evidence only.

This closes the current-source three-platform determinism requirement of WP-L4 and WP-L5. The LZX size, speed, memory and extractor gates remain separately measured.

## Later code and match-finder source

The test at source `535a8957e7d89854d4fe4667b03e0ec75a425e46` adds direct
LZX code and match-finder coverage. The six-item determinism test passed on
[macOS arm64](runs/WP-L4-codes-match-osx-arm64-535/receipt.json) and
[Windows x64](runs/WP-L4-determinism-win-x64-535/receipt.json). The Windows
TRX records one pass, zero failures and 25:16.783 duration under concurrent
VM fuzz load. No product or test source changed between that source commit
and the Windows worktree HEAD at the run. A source-535 Linux determinism run
passed on [Linux x64](runs/WP-L4-determinism-linux-x64-c97/receipt.json) as
well. The Linux runner was at `c97ec65089670bab72db616716d3aef70e6d12a1`;
`git diff --name-only 535a8957..c97ec650 -- src tests` was empty. Its raw
TRX records one pass, zero failures and 26:04 duration. This later product
and test revision is now three-platform qualified for the pinned six-item
determinism check. The other LZX gates remain separately measured.
