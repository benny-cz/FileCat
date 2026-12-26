# L-A6: start-up and size measurement

2026-12-22. Branch `l10n/MR-A1-infrastructure`, cut from `main` at `e29843b62`.

**Reference commit of the localization plan §4.13: `552eea29a88ecb093282153b48b39a83cfbb792b`**, the last commit whose texts
are literals and the first that can be measured. The code of the package is that commit; this receipt and the ledger
row follow it.

## Result

The package is done. Two runs of the published build against itself with `-Pairs 80` report a median paired difference of
`firstFrameMs` of −1.25 ms and +1.1 ms; the limit is 3 ms in absolute value.

The two runs with `-Pairs 40` that came first did not both reach it: −1.5 ms and −5.25 ms. The plan's answer to that is the
repeat with `-Pairs 80`, and this is what decided. All four runs are below. On this workstation 40 pairs are too few, so
every later `STARTUP` run of this work uses 80.

## Machine

AMD Ryzen 9 5900X (12 cores, 24 threads), 64 GB, Windows 11 Pro build 26320, power scheme Balanced, ordinary desktop
programs open (a browser, Visual Studio, a file synchronizer, the owner's own FileCat). No build and no other heavy work
ran during the 80-pair runs. The measured starts ran at medium integrity in throwaway profiles, on a desktop of their own
that nobody sees, so they neither disturb the interactive desktop nor depend on what is in front of it.

## Runs of the build against itself

`Measure-Startup.ps1 -A artifacts/l10n/startup/a/publish/win-x64 -Pairs <n>`, each after two warm-up pairs, every run exit
code 0. Median / 90th percentile; the difference is B − A of one pair.

| Run | Pairs | `firstFrameMs` A | B | Difference | `privateBytes` A | B | Difference |
|---|---|---|---|---|---|---|---|
| 1 | 40 | 1,084.9 / 1,182.1 | 1,073.95 / 1,174.2 | −1.5 / 69.5 | 81,733,632 / 82,579,456 | 81,868,800 / 82,849,792 | 235,520 / 1,855,488 |
| 2 | 40 | 1,034.6 / 1,128.3 | 1,026.55 / 1,052.3 | **−5.25** / 22.5 | 81,768,448 / 123,891,712 | 81,434,624 / 82,100,224 | −483,328 / 942,080 |
| 3 | 80 | 996.25 / 1,255.4 | 989.9 / 1,272.1 | −1.25 / 32.9 | 81,526,784 / 82,239,488 | 81,272,832 / 82,276,352 | −395,264 / 1,093,632 |
| 4 | 80 | 994.85 / 1,233.7 | 995.7 / 1,194.8 | 1.1 / 32.3 | 81,440,768 / 82,407,424 | 81,657,856 / 82,616,320 | 143,360 / 1,679,360 |

How far the numbers carry: single starts differ by tens of milliseconds (standard deviation of the paired differences 49
and 69 ms in the 80-pair runs). A bootstrap of those runs puts the median difference between −4.2 and 2.0 ms and between
−4.7 and 6.3 ms (95 %). A merge request whose true cost is a few milliseconds therefore cannot be told from zero by one
run; the 10 ms stop of §7.1 and the 25 ms budget can be judged.

Where a start's time goes (medians of run 4): `Main` begins after 69 ms, the services exist after 590 ms, the window opens
after 990 ms and its first frame is drawn after 996 ms.

## Commands

| Command | Exit | Result |
|---|---|---|
| `dotnet build FileCat.slnx -c Release -p:RestoreLockedMode=true -p:FileCatTestLanguages=true -nodeReuse:false` | 0 | 0 warnings, 0 errors |
| `TEST FileCat.App.Tests StartupBenchmarkOption`, at medium integrity | 0 | 3 passed, 0 failed, 0 skipped |
| `eng/publish.ps1 -Version 0.0.0-l10n -Runtime win-x64 -PayloadOnly -ArtifactDirectory artifacts/l10n/startup/a` | 0 | The published folder of the reference commit |
| `Measure-Startup.ps1` as above, four times | 0 | The table above |
| `eng/publish.ps1 … -FromPayload -ArtifactDirectory artifacts/l10n/startup/a` | 0 | `FileCat-0.0.0-l10n-win-x64-portable.zip`, 119,441,669 bytes |
| `Compare-PackageSize.ps1 -A <that file> -B <the same file> -BudgetMB 9` | 0 | `0.0 MB, budget 9 MB: PASS` |

The scripts' other exits, each tried once:

- `Measure-Startup.ps1`, ten calls with a wrong or missing parameter, a missing program or modes that exclude each other:
  exit code 1.
- `Measure-Startup.ps1` with a stand-in for `FileCat.exe`: a start that writes nothing, one that writes another object and
  one that ends with code 5 each end the script with exit code 2 after one repeat, with what the program printed; a
  first start that writes nothing and whose repeat is good is measured (exit code 0); a start that never ends is stopped by
  its process after 60 seconds (exit code 2). No stand-in process and no profile folder was left.
- `Compare-PackageSize.ps1`, twelve calls: a difference up to the budget passes (0), one above it fails (1), and a missing
  file, a folder, an empty file or a budget that is no number is invalid input (2).

Files, not committed (made from `552eea29a`):

| File | SHA-256 |
|---|---|
| `artifacts/l10n/startup/run1.json` | `20c2dc7938fc2baea48df0ec3f86320f86747548d7646b461e024c9e3690ba6c` |
| `artifacts/l10n/startup/run2.json` | `acccc0f9ff9a9f3b9ec5c7481c4996ae857ba4f0de7fc0968161e0f319a32713` |
| `artifacts/l10n/startup/run3.json` | `5295b4329b2ab3bad2a1ca9606291ad2f43719f073556703a91aba2bcd740114` |
| `artifacts/l10n/startup/run4.json` | `7e6856de0848f359374b43182a565cfc286ada0ac2bf715bc0b36c64e1c478d5` |
| `…/a/publish/win-x64/FileCat.dll` | `fa4a1bea833fd796e484e862ed4fee2e84d48a1e4797ba691f498d8530579758` |
| `…/a/FileCat-0.0.0-l10n-win-x64-portable.zip` | `8996c1c235937d0e4b9814ac0a11147a8a70f94f92da1bcf62b0d69c3e978665` |

## What differs from the plan's text

- **The update check does not run in a measured start.** `--benchmark-startup` skips FileCat's look for a newer version. It
  would add a network request to some starts and not to others. The plan does not name this.
- **Baseline.** The plan was checked against `2ba513f3a`. The branch starts 28 commits later: the 1.2.0 release's fixes,
  documents, pipelines and packaging. Of 42 changed files one is product code, `src/FileCat.Core/Platform/FreedesktopIcons.cs`
  (a stalled theme helper is stopped apart from start-up), which no package's description names a line of. The tag `v1.2.0`
  exists, so the condition of L-B1 on it holds.

## Not run

- `-StartCheck` on a real start: L-A4 runs it on its published build (Q-L-A6-5). Here only its parameters were tried.
- Linux and macOS: the scripts are written for them and have not run there. No package of Stage A measures there.
- The whole solution's tests: once for the merge request MR-A1, after L-A3.
