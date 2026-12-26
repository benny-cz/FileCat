# Source-074 Windows scale and budget measurements

The Windows x64 test machine ran the registered scale and budget selections from commit
`074977cb97318c2879c212808c5a885a37be3ecd`, tree `d1016c5dc723e94a1bb1bacf2a71409e3014998a`, and the pinned
source packet SHA-256 `468d3c94ae1bb8711b6f2c01f5d404acd09a6530245a31fc0c96e93cb174a0d2`. Both passing runs used the
source-074 suite build (`FileCat.Core.Tests.dll` SHA-256
`55c6438d7a6a5b009487668c349f10ab6091d08704bf8aceb2ad382fedc7f993`), ran unelevated at medium integrity with
`xUnit.ParallelizeTestCollections=false`, and confirmed that every `FileCat*.dll` of the test output was unchanged
before and after the run. A host-load sampler recorded total processor use and the busiest processes every five
seconds beside each run.

| Lane | Passed | Failed | Original TRX SHA-256 | Checked receipt SHA-256 |
|---|---:|---:|---|---|
| Scale | 13 | 0 | `3cd00101f5d80148dff3e4db3a55d7be23c2e569456592a8d64e5e0276a3cd26` | [Receipt](runs/WP-W10-measurements-win-x64-074/scale/receipt.json), `9f53406cbd75c233cd3266adf870c2fc3fe725f4b0f0e94bd97a06ea57ca2284` |
| Budgets | 20 | 0 | `20995a2b2df59cba1b11f6dd893e25a185df9903e801aa4c979aa023ffc2d0f3` | [Receipt](runs/WP-W10-measurements-win-x64-074/budgets/receipt.json), `ceb34b1e9d78724b7242509e0d6e259dbb9ba755e115600bef54ca4b0659629a` |

`check-test-run.py` checked both receipts against the inventory, the source packet and the test assembly; the
[scale provenance](runs/WP-W10-measurements-win-x64-074/scale/provenance.json) and
[budget provenance](runs/WP-W10-measurements-win-x64-074/budgets/provenance.json) bind the original logs, the
assembly and the host-load records.

## Measured processor time (budget run)

| Case | Processor seconds | Half allowance | Ratio | Longest gap without output |
|---|---:|---:|---:|---:|
| Strict catalog, window 15 | 0.391 | 12.871 | 0.030 | — |
| Strict catalog, window 21 | 0.609 | 11.177 | 0.055 | — |
| Stored, C1 / C3 | 0.750 / 1.484 | 6.000 / 15.543 | 0.125 / 0.096 | 0.016 / 0.014 s |
| MSZIP level 3, C1 / C3 | 0.984 / 2.219 | 6.000 / 15.543 | 0.164 / 0.143 | 0.015 / 0.022 s |
| LZX level 2, C1 / C3 | 5.078 / 10.672 | 9.000 / 23.314 | 0.564 / 0.458 | 0.922 / 0.250 s |
| LZX level 3, C1 / C3 | 10.984 / 21.656 | 18.000 / 46.629 | 0.610 / 0.464 | 1.565 / 0.565 s |

The two 65,535-member memory cases and the fourteen-setting progress case also passed. During the encoding cases the
host ran at 31–67 % total processor use, with the Ubuntu guest of another worker using about 4.5 logical processors.

## Earlier attempts (retained, not passing evidence)

- **First attempt, 19/20.** The measurement script that followed the full suites ran the budget selection with
  parallel test collections. `lzx3` on C1 used 18.9375 processor seconds against its 18-second half allowance; every
  other case passed. Its TRX (SHA-256 `09789ade2717521fc1d6135159cd49467c7f56e79b8d0b40e3c00c3f79a3a826`) and log
  are in the first-attempt packet, SHA-256 `433cda14675b14d2a29de773be73bfd26b69cbad25c4618f73fa2723a3381d10`. Its
  start and end times show that no other test of the run overlapped that case, so in-process parallelism did not
  cause the excess. The same attempt measured stored, MSZIP and strict-catalog cases, whose code is unchanged since
  source 1e2, at 1.1 to 2.3 times their source-1e2 Windows values, and the same binaries measured 10.984 seconds for
  `lzx3` on C1 in the serialized rerun above. The excess is therefore attributed to processor contention on the
  shared host at that time, not to the encoder. That attribution is a judgment the independent writing review
  (WP-X3) must accept or reject; the failed attempt stays in this record either way.
- **Serialized attempt 1.** Started with the same settings as the passing run and stopped when the owner paused the
  work. Only its first lines of log exist (SHA-256 `0a5fb5eb0de59a80a2675c95a9a93d63b9548f5baf63657bb71de445c6931a3b`);
  it is not evidence.
- **Scale from the elevated script.** The measurement script above also passed the scale selection 13/13 (TRX
  SHA-256 `19603f8214414d3aec830a6b244b4af56d10ff175eb8fb6dd3065f5fe65378d9`). Because the plan runs everything
  unelevated, the scale selection was repeated at medium integrity; the passing receipt above is that repeat.

The original TRXs, logs, host-load records, run scripts and both earlier attempts are retained in a local scratch
packet with SHA-256 `deb522602fffd8534d55d6034c53bba6ec803cc96b9a26d8b158600023d3f50f`. The budget and scale run
scripts had SHA-256 `190a9af324d8ada206b3c71ebfd0f1dea982548558d78970e4a84e4e8158c75e` and
`1ac2e9dc0c71e581ba03bf8ff96ef3d99d10fdb27f9cb7a4ef7238eea549ccb3`; the receipt wrapper had SHA-256
`6ada18b56b9f86af8932ecf52c36fb594a73855c6da71f91f7a99668830a8cda`. It copied, but did not change, the TRX bytes
before `check-test-run.py` checked them.

With the [Mac](CABW10_SOURCE074_MAC_MEASUREMENTS_INTEROP_20261201.md) and
[Linux](CABW10_SOURCE074_LINUX_MEASUREMENTS_20261201.md) source-074 receipts, all three platforms have passed the
scale selection 13/13 and the budget selection 20/20 at source 074.
