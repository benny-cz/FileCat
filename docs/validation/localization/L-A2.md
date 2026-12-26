# L-A2: runtime, compiler, generator, build integration

2026-12-22. Branch `l10n/MR-A1-infrastructure`. Three commits, of which the last is the package's state:

| Commit | Holds |
|---|---|
| `9ba1194abbf5f2bbc2114f3b28498604d7ffadfe` | The runtime, the verbs `compile` and `generate`, the build integration, the CI steps |
| `ab43e2e546d9f47c98a664323e596ae75d53be8f` | The compile step names the repository's root (a defect that the cabinet check found, see below) |
| `ed098f13b171e9811ffaaf8d0bc991a7c8ccdeac` | Two evidence tools count the message catalogs and their compiler as build inputs |

## Result

The package is done. A message that is declared in a source catalog can be called from C#, in English. Every full build
compiles eleven catalogs, embeds them, and fails when a checked-in accessor file is not what its catalog gives. No text of
FileCat has moved into a catalog yet, so nothing that a person sees changes.

Three existing tests of FileCat fail now and then on Linux or macOS, with this work and without it. They are named below and
in the ledger, and they need a decision of the owner, because their projects join CI with this package.

One component of the plan's list has no catalog: `FileCat.Archives.Rar15`. That is a question for the owner too (see "What
differs from the plan's text").

## Commands

All on `ed098f13b` unless a row names another commit.

| Command | Exit | Result |
|---|---|---|
| `BUILD` from a clean worktree | 0 | 0 warnings, 0 errors, 136 s; eleven catalog compiles |
| `BUILD` again | 0 | 0 warnings, 19 s; no compile, eleven skipped; the same `FileCat.Core.dll` |
| `dotnet build tests/FileCat.App.Tests -c Release -p:RestoreLockedMode=true` from a clean worktree | 0 | 0 warnings, 0 errors, 85 s |
| Debug build of the solution | 0 | 0 warnings, 116 s; the tool is built as Release alone |
| `L10N-TESTS` on Windows, Linux and macOS | 0 | 308 passed, 0 failed, 0 skipped on each |
| `CHECKS`: `generate --check`, `validate`, on Windows, Linux and macOS | 0 | 0 errors, 0 warnings, 0 notes |
| `python -B eng/ci/gitlab/generate.py --check` | 0 | The GitLab files match the workflows |
| `python -B eng/website/test_build_site.py` | 0 | 50 tests |
| `python -B -m unittest test_mixed_fuzz_campaign` | 0 | 3 tests |

**The two existing test projects**, with the filter `Gate!=release` (their first numbers on a CI system):

| System | `FileCat.Terminal.Tests` (1,108) | `FileCat.Application.Tests` (47) |
|---|---|---|
| Windows 11 x64, the session shell's unelevated token | 441 passed, 667 skipped, 0 failed, 15 s | 23 passed, 24 skipped, 0 failed, 8 s |
| Linux x64 (WSL, Ubuntu 24.04, kernel 6.18) | 1,071 passed, 37 skipped, 0 failed, 256 s | 45 passed, 2 skipped, 0 failed, 10 s |
| macOS 27.2 arm64 | 420 passed, 687 skipped, **1 failed**, 31 s | 25 passed, 22 skipped, 0 failed, 4 s |

The same runs on `9ba1194ab` gave the same totals but for the failures: none on macOS, and one in each project on Linux.

## Existing tests that fail now and then

Stop rule 2 of the package asks for each failure's reproduction on the baseline (`552eea29a`, before any localization code) and
on the package under the same conditions. In all three the baseline fails as often as the package, so the package goes on.

| Test | System | Failure | Baseline | Package |
|---|---|---|---|---|
| `FileCat.Terminal.Tests.TerminalCommandPtyTests.Reviewed_opener_requires_fresh_approval_and_rechecks_the_rule` | macOS arm64, .NET 10.0.12 | `Assert.True` at line 57: after Escape and Enter the review does not open again within 10 s | 6 of 42 runs fail, three processes at a time | 7 of 42, in the same minutes on the same machine |
| `FileCat.Application.Tests.LocalCopyDraftTests.Linux_nested_folder_merge_uses_both_reviewed_directories_and_preserves_existing_bytes` | Linux x64 | `TaskCanceledException` after 10 s in `Fixture.LoadAsync`: a folder's listing never completes | 19 of 233,235 loads never complete | 17 of 244,826 |
| `FileCat.Terminal.Tests.TerminalWorkingSetTests.Panel_marks_copy_two_local_references_from_different_folders_through_one_review` | Linux x64 | `Assert.Contains` at line 398: "2 item" is not in the frame | 271 of 832 runs on two processors, 87 of 880 on four | 271 of 831, 108 of 886 |

- The macOS row is the exact test, repeated. The two Linux failures happened once each in the first of two runs of the whole
  projects, and the exact tests did not fail again when they were repeated on both builds (21 runs of the first test's class on single
  processors and 88 runs of its method, 85 and 86 runs of the second, with up to eight processes on one or two processors). The
  Linux rows give a program that does what the test does, in a loop.
- **The listing test.** Its dispatcher runs the end of a scan on the scan's own thread. `ListingModel.Load` stores its pipeline
  when `StartPipeline` returns, and `OnPipelineResult` (`src/FileCat.Core/Listing/ListingModel.cs:767`) drops the results of
  any other pipeline, so a scan that ends first leaves the listing loading for ever. The product's dispatchers queue.
- **The working-set test** waits until a file's name is visible, which a listing shows before it is complete, and then asks for
  something that a complete listing allows. A failing frame says "loading 1…".
- **The opener test** presses Escape and then Enter 300 ms later, and in a failing run the second review does not appear.

**Corrected afterwards** in the same merge request, at the owner's word, in `1b020a239` ("Make three older tests wait for what they
need"). No check got weaker; the tests wait for the state that they ask about.

- The listing test has a dispatcher that queues, as the product's have. With the race forced (Windows, one processor, the loading
  thread at the lowest priority) the old one never completed 12 of 13 loads and the corrected one completed all of 12,387. In a loop
  on Linux the old one left 2 of 15,654 loads unfinished, the corrected one none of 15,583.
- The working-set test waits until the listing is complete. In the loop on two processors the old steps missed "2 item" in 339 of
  1,407 runs, the corrected ones in none of 1,613.
- The opener test waits until the review is gone before it presses Enter. On the same Mac, again three processes at a time, none of 42
  runs failed (`c7eea3ec7`, 2026-12-23), where 6 and 7 of 42 had.

## Build qualification (`TESTS.md` §3.1)

On `ed098f13b`, in clean worktrees. The restore before a publish names its runtime by properties
(`-p:RuntimeIdentifier=… -p:SelfContained=…`), because `dotnet restore -r` does not accept the lock files, which hold five
runtimes (NU1004).

| Check | Result |
|---|---|
| Manifest resources of `FileCat.Core.dll` | `FileCat.Catalog.en`, `FileCat.Languages` |
| SHA-256 of `FileCat.Core.dll` after two clean builds | `de5eaba6a89c45cec486442db54bcce11aa322e45f3e583e3bbf712ade5a8173`, twice |
| `MessageIndex.g.cs` deleted and the stamp left; the list of outputs emptied | Each build restores the files: exit 0, one compile, the same assembly |
| Flavors release, English-only and test in one intermediate folder | Each exit 0 with one compile |
| Probe message with the old accessor file | Exit 1: `Localization.g.cs(1,1): error L10N-GEN: the file is not what its catalog gives; run filecat-l10n generate` |
| Probe message after `generate` | Exit 0; `Build_probe_reads_the_embedded_English_accessor` passes; without the probe it fails when it is told to expect one |
| Probe taken away; the area's files taken away and put back | The first build's assembly each time |
| Publish for win-x64, win-arm64, linux-x64, linux-arm64 and osx-arm64, each self-contained and framework-dependent | Ten of ten: exit 0, 0 warnings, 0 errors; no file of the tool in the output and none in a `.deps.json`; the tool at `eng/localization/tool/bin/Release/net10.0`, with no runtime pack or application host among its assets |
| Producers, unsigned, into scratch folders: `eng/publish.ps1` for win-x64 and win-arm64 (on `9ba1194ab`), `eng/package-linux.sh` for linux-x64 (on `ab43e2e54`) | Exit 0; `licenses/cldr` with its two files in every package, the software lists name both and give `FileCat.Core` the license `MIT AND Unicode-3.0` |
| `eng/validation/cab-archive/test_manifest_cab_prelist.py` (on `ab43e2e54`) | 106 tests, 1 skipped. The skipped one accepts a fuzz campaign's receipts for one older candidate only, and four files that it pins had changed before this work |

## A defect that the checks found

`compile` ended with exit code 2 in a copy of the sources that has no `FileCat.slnx`, because it looked for the repository's
root by that file. The cabinet check builds from such copies. The targets now pass `--root`. No other build in the repository
works from a partial copy.

## How rules were read where the plan leaves room

- **A plural text served in English** (a missing translation, or a message marked `english`) is chosen by the English plural
  rule from the English catalog: one category of a language can hold numbers that English writes in two ways.
- **`Loc.MissingVariant`** finds a message's ID through the constants of `MessageIndex`; the assembly holds it nowhere else.
- **One diagnostic line per component** says that a catalog was not used, whatever the number of its languages.
- **`compile` before L-A8** writes the catalogs of other languages with every slot Missing, because the PO reader comes with
  L-A8. No build has such a language yet.
- **Design-time builds** skip the compile step.

## What differs from the plan's text

- **`FileCat.Archives.Rar15` is no component.** It is the LGPL-2.1-or-later port of XADMaster. `licenses/xadmaster/README.md`,
  which every package ships, says that its complete corresponding source is that folder and that it builds on its own, and
  names this as how FileCat meets section 6 of the license. A catalog would need a reference to `FileCat.Core`, to the tool
  and to `lang/`. Its texts are two sentences and about twelve technical details, and its only caller, `FileCat.Archives`,
  has the same two sentences already. Recommended: no catalog there, and L-B4 words these texts in `FileCat.Archives`. The
  owner decides; nothing before L-B4 depends on it.
- **The tool's path** comes from the project reference and not from a fixed folder, so a build with `--artifacts-path` works;
  `OutputPath` and `OutDir` are among the properties that the reference removes.
- **`FileCat.slnx`** builds the tool as Release in the Debug configuration too.
- **`KeyChord.ToInvariantString()`** is here and not in L-A3, because the descriptors need it.
- **`Avalonia.Application`** is written in full in the desktop application and in two test projects: the new namespace
  `FileCat.Application.Messages` made the short name ambiguous.
- **`generate` and linked files.** The plan says that `generate` reads the Writing project's `Compile` items and refuses a
  linked file that uses another area. No linked file uses an accessor before L-B4, which adds this.
- **The Nix recipes** copy `licenses/cldr` when it is there, because they also build older tags.
- **The job `localization`** has the provenance step of the other jobs and no `needs`.
- Lists of build inputs in evidence tools (`cab_route_fixture.py`, `Write-LaneStamp.ps1`, `verify_fuzz_candidate_transport.py`)
  gained `eng/localization` and `lang`.

## Not run

- The macOS desktop package and the linux-arm64 package: no run in this session. The first release build shows them, and the
  publishes above cover their restore and their files.
- The checks with a translated catalog and a translated flavor: they repeat from L-A8 on, when a translation can exist.
- The CI jobs themselves: the first pipeline of MR-A1.
- The whole solution's tests: once for the merge request MR-A1, after L-A3.

## For L-A3

- Windows permission tests of the terminal project fail under a token that is elevated and only relabelled to medium
  integrity. Run them from an elevated session with `FILECAT_CI_SESSION_SHELL_TOKEN=1`.
- Only the Terminal, Application and Localization projects have the filter `Gate!=release` in CI. A package that adds a method
  with the trait `Gate=release` to another project adds the filter to that project's steps.
