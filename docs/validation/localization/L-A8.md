# L-A8: translation files, their rules, and the test languages

2026-12-23. Branch `l10n/MR-A2-language-choice`. Two commits, of which the second is the package's state:

| Commit | Holds |
|---|---|
| `99151a8802bd3eea2b57d3c2e06f1ad36dda93f8` | The tool's verbs for translations, `CatalogForTests`, the packaging scripts, the CI steps |
| `4394cd63142c1476013c0cf2aa0df26d2c4a61b3` | The registration of the three pseudo-languages: `lang/languages.json` and nothing else |

The builds and the runs on Linux and macOS were made on a working commit before the last correction. The package's state differs from it by
one condition of the verb `language add` with its test, and by 11 lines in two documents. The localization tests ran again on the final
commit on Windows; the whole-solution run at the end of Stage A covers all three systems again.

## Result

The package is done. A language can be added with files under `lang/` alone, and test builds have three languages that no person
speaks but that show what a translation does to the interface.

- **Translation files.** `sync` brings the PO files into step with the English catalogs, `validate` applies the rules of
  `CATALOG_FORMAT.md` §8 to them, `compile` embeds the languages that the build is to have.
- **The work on a language.** `draft`, `secondpass`, `review` and `stats` carry it: what was drafted and by which model, what a second
  reader found, what a person approved, which sample is read.
- **Documents.** `docs` fills the tables of documents from the catalogs (`eng/localization/docs.json` is empty until L-B4).
- **Packages.** Every packaging script builds without test languages and lets `payload` read the staged folder. A package with a
  test language, or without the catalog of an enabled one, is not made.
- **Test languages.** `qps-ploc` (accents, 1.3 to 2.5 times as long), `qps-ploca` (Han characters) and `qps-plocm` (Hebrew letters, right to
  left) are in every build with `FileCatTestLanguages=true`: those of the CI and of `BUILD`.

FileCat still has no text in a catalog except the units and lists of `FileCat.Core`, so no output changes.

## Commands

| Command | Where | Result |
|---|---|---|
| `BUILD` | Windows 11 x64 | 0 warnings, 0 errors, 125 s |
| `BUILD -p:FileCatTestLanguages=false` | Windows, in a second worktree | 0 warnings, 0 errors, 134 s |
| Solution build | Linux x64 (WSL, Ubuntu 24.04), 8 lanes / macOS 27.2 arm64, 4 lanes | 0 warnings, 0 errors, 106 s / 69 s |
| `CHECKS`, all six: `generate --check`, `sync --check`, `validate`, `docs --check`, `check`, `ratchet` | Windows, Linux, macOS | exit code 0 each, 0 errors, 0 warnings, 0 notes |
| `L10N-TESTS` with `FILECAT_RELEASE_FORM` set, as the CI job runs them, on the final commit | Windows, elevated shell | 2,307 passed, 0 failed, 0 skipped, 62 s |
| `L10N-TESTS` | Linux / macOS | 2,304 passed, 0 failed, 3 skipped each, 42 s / 26 s |
| `tests/FileCat.Terminal.Tests`, whole, over the moved `CellWidth.cs` | Windows / Linux | 448 passed, 0 failed, 673 skipped / 1,084 passed, 0 failed, 37 skipped |
| `python eng/ci/gitlab/generate.py --check` and its unit tests | Windows | files match; 36 tests, 3 of them skipped |
| `test_manifest_cab_prelist` (106 tests, 1 skipped), `test_mixed_fuzz_campaign` (3), `validate-dependency-notice-manifest.py` (77 controls) | Windows | all pass |
| `test_package_linux_publish_modes.py` | Linux | 2 passed |

- **The skips** on Linux and macOS are the two tests about the languages that Windows keeps for each process, and the test of the release
  form, which needs the build that the CI job makes before it. On Windows that build was there, and the test ran.
- **The counts did not move.** `check --counts` writes the same bytes on all three systems as after L-A7 (SHA-256
  `16aca096ff2fad5e8379d2b9d735385af1b05b760a7cc721ff9405751645d760`).

## Packages

Each script ran once with `FileCatTestLanguages=true` in its environment, as the CI's jobs have it.

| Script | Where | Result | Catalogs in the staged folder |
|---|---|---|---|
| `eng/publish.ps1` (application, self-contained and framework-dependent) | Windows | exit code 0, 191 s | 9 and 8, English alone |
| `eng/publish.ps1 -EnglishOnly` | Windows | exit code 0, 110 s | 9 and 8 |
| `eng/package-terminal-windows.ps1` | Windows | exit code 0, 157 s | 7 |
| `eng/package-linux.sh` | WSL | exit code 0, 147 s | 7 |
| `eng/package-terminal-linux.sh` | WSL | exit code 0, 100 s | 7 |
| `eng/fedora/build-rpms.sh` | WSL, Fedora 45 container | exit code 0, 133 s; three packages built and installed | 7 and 7 |
| `eng/package-terminal-macos.sh` | macOS arm64 | exit code 0, 64 s | 7 |
| The macOS script for the desktop application | not run | It has the same two lines as its Linux sister; the first release build or CI job that calls it shows it | |

- `payload` over the win-x64 folder: 9 catalogs, 1,881 bytes, 967 of them when compressed. With `--baseline` and the folder of the
  English-only build: `installed: +0.0 MB (budget 30 MB): pass`.
- `payload --english-only` accepts the English-only folder; without the option the same folder gives 8 errors, one per component that
  ought to have more than English.
- Of the build with `-p:FileCatTestLanguages=false`, the application's folder has 8 catalogs (1,821 bytes) and the terminal's 7 (1,761
  bytes), English alone.

## The test languages, by the checklist

The registration followed `TRANSLATION_GUIDE.md` §10.1 as far as it applies to a language that nobody speaks:

| Step | What it said |
|---|---|
| 1 Script | `Latn`, `Hans` and `Hebr` are among the supported scripts |
| 3 Layout twins | None: they are typed on the English layout |
| 4 Key names | The English ones |
| 6 Installer | No entry, so no installer offers them |

`language add` prints an entry for each of the three, with the plural rule from the registry and no CLDR samples. The commit changes
`lang/languages.json` only; before it, four tests that ask for these languages failed, after it they pass.

## What the package's own checks found

- **`payload` refused the first terminal package**: "FileCat.dll(1,1): error L10N-PAYLOAD: it has no catalog of the language en". The
  terminal starts from a small program with the application's file name. `payload` now looks at the namespace of the types, and five test
  cases hold it.
- **`test_manifest_cab_prelist` failed in its set-up.** It builds `FileCat.Core` from part of the repository, which had neither the file
  that the tool shares with the terminal nor the test folder of the benchmark's catalog. Two scripts that list such files name
  `src/FileCat.Terminal/CellWidth.cs` now, a test compares their lists with the tool's project file, and `compile` asks for an extra
  component's folder only when it compiles that component.
- **`language add qps-ploc` was refused** because of its spelling: a part of four letters is a script and gets a capital. The registered
  IDs have the spelling of Windows, so an ID of the list is now right as it is.

## Tests

| Class | Methods | Cases | What it shows |
|---|---:|---:|---|
| `ValidatorTests` | 91 | 137 | Every rule of `CATALOG_FORMAT.md` §8; 53 of the methods are about translations and are new |
| `PoFileTests` | 13 | 29 | Every construct of a PO file, a round trip without a changed byte, and what is refused |
| `SyncTests` | 15 | 22 | The five cases of §6.5 and what stays of an entry that a person wrote |
| `PseudoTests` | 11 | 23 | The three transformations; placeholders, directives and access keys survive them |
| `ReviewLedgerTests` | 11 | 11 | Approvals, their fingerprints, and `review carry` |
| `StatsTests` | 15 | 15 | The tables, the samples and rule V-15 |
| `DraftTests` | 21 | 21 | Batches, what an import accepts and what it refuses |
| `SecondPassTests` | 8 | 8 | The reader without the English, the comparison and the ledger |
| `DocsTests` | 7 | 12 | The tables of documents and the notes about missing members |
| `LanguageAddTests` | 5 | 18 | The printed entry for Italian, Welsh and others, and the refusals |
| `PayloadTests` | 10 | 14 | What a package must and must not hold |
| `EnglishOnlyTests` | 2 | 2 | The marker of a component in English alone |
| `TestLanguageTests` | 3 | 5 | A message in each test language; none in the release form |
| `CatalogCompletenessTests` | 7 | 2 | Two run on fixtures; five are for the release gate (`Gate=release`) |
| `CatalogForTestsTests` | 3 | 4 | The reader for tests agrees with the tool's own |
| `RenameTests`, `CompilerTests`, `ToolLinkedSourcesTests` | 24 | 40 | Extended: translations follow a new ID, the languages of a build, the files that builds from part of the repository need |

## What differs from the plan's text

The appendices have these points as paragraphs "As built by package L-A8" (`CATALOG_FORMAT.md` §6.5, §8 and §11, `CONVERSION_RULES.md` §8.2,
`TESTS.md` §4.1). Three of them change what a reader of the plan would expect:

- A message that is renamed after a review sample was drawn counts as one added after the review. The frozen sample follows from the
  names, so it cannot follow the new one.
- `payload` also refuses a catalog that a component should not have, not only a missing one.
- The Windows script checks the payload before it signs. Signing changes no resource.

## The Nix builds, 2026-12-23

`eng/nix/nixpkgs/desktop-deps.json` has the entry of `Wcwidth` 5.0.2, whose hash equals the package's in the NuGet cache. Both recipes
were then built from one source archive (plan §7.5.5) in an Ubuntu 24.04 machine made for it: Nix 2.18.1 with its sandbox on, Nixpkgs
`46f08df550251a3c0ba75ddf2e75eef73ca147de` (SDK 10.0.405, runtime 10.0.16). The build has no network there.

The first tries failed, and rightly: two steps of a Nix build are like no other build of FileCat.

| What failed | Why | Corrected in |
|---|---|---|
| The restore: NU1403, the hash of `Wcwidth` 5.0.2 is not the lock's | Nix repacks each package. The recipes pass `FileCatUpdateDependencyLocks=true`, and NuGet then writes a new lock where the old one no longer fits. The product's locks name five systems and never fit a build for one; the tool's lock names none, so NuGet kept it | `Directory.Build.props`: the switch also sets `RestoreForceEvaluate`, as `docs/BUILDING.md` already asks of a person who updates the locks |
| The installation: NETSDK1085, a build although `NoBuild` is set | Nix publishes with `--no-build` after its build. The catalogs' targets asked for the tool, and so for its build, in every referenced project | `FileCat.Localization.targets`: with `NoBuild` the targets use what the build compiled, as an editor's design-time build does. `BuildTargetsTests` runs the case; without the correction its command ends with the same error |

With both corrections (source archive of tree `7f3467ef45b0c5baf18cba20d3299aa2737ff299`, SHA-256 `4ac9b2e8451bb75b00ba72f18247183acb37c7d999c0960da2227b956d82fca1`):

| Recipe | Result |
|---|---|
| `default.nix`, `filecat-tui` | Built in 206 s. `filecat-tui --version` and `--help` print; `payload`: 7 catalogs, English only, 0 errors; `share/licenses/filecat-tui/cldr` holds the licence and the notice |
| `desktop.nix`, `filecat` | Built in 94 s after it. `FileCat --version` prints; `payload`: the same; `share/licenses/filecat/cldr` holds both files |

## Open

- **The macOS script for the desktop application** was not run, as the table above says.

## For later packages

- `CatalogForTests.Sample` counts steps from 1 and cannot render `FileCat.Native`, `FileCat.Setup` and `FileCat.System`, which have no
  accessors. L-B4 links the file into the CAB test project, L-B12 uses it for the hint rows.
- A build with `-p:FileCatLocalizedCatalogs=true` on the command line would overrule the two projects that are English only. Pass the
  property only as `false`.
- A new file that the tool shares with the product has to be in the two scripts that `ToolLinkedSourcesTests` compares.
