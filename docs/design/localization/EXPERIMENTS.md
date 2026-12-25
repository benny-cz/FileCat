# FileCat localization: experiments

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It records every experiment the planning prompt
asked for (EX1 to EX15), and one that the review added (EX16): the question, how it was run, the tool versions, the inputs, what was observed and what the
plan takes from it. An experiment that could not be run under the planning rules is a **gate**: it has an ID, a default
that the implementer applies, the evidence that would change the default, and what changes in that case.

Evidence labels used in the plan and its appendices:

| Label | Meaning |
|---|---|
| [source] | Read in the repository at the baseline commit; the path and symbol are given. |
| [spec] | A primary specification or official documentation; `SOURCES.md` has the entry. |
| [EXn] | Observed in experiment n of this file, in this planning session. |
| [prompt §n] | A fact the planning prompt reports and this session did not re-measure. |
| [doc] | Another project's documentation, or its source code read for facts. |
| [decision] | A decision of this plan; the decision register has its ID. |
| [assumption] | Not verified; the text says what would verify it. |

## 0. Environment and method

- **Baseline.** Branch `main`, commit `2ba513f3a9a69a9e2e2d46c9a433c622a6394031`, 21 December 2026. The working tree held two
  untracked items at the start: the planning prompt and an empty file named `dotnet` (not part of this work).
- **No production code was changed.** Every probe lives in a scratch folder outside the repository and is never
  committed. A probe that needs FileCat's code uses an export of the baseline commit (`git archive`) in that folder,
  built there, so that no build wrote into the shared checkout.
- **Unelevated runs.** The planning session's own shell was elevated. Every build and every probe therefore ran
  through a launcher that starts a hidden PowerShell 7 at medium integrity through Explorer (the method the project
  already uses for App tests), with `TEMP` set to the account's private temporary folder. The launcher's self-test
  reported `Environment.IsPrivilegedProcess = False` and "Medium Mandatory Level". The session's own text tools (the scripts
  that edit, count and assemble these documents, and small scripts that read result files) ran in the session's
  shell; no build, no probe and no program of FileCat did.
- **Machines, by role.**

  | Role | System | Used for |
  |---|---|---|
  | Owner's Windows workstation | Windows 11 (build 26320), display language English (United States), regional format Czech, .NET SDK 10.0.101, shared runtime 10.0.16 | EX1, EX2, EX3, EX3b, EX4, EX7, EX9, EX10, EX11 (compile only), EX14, EX15, EX16, builds |
  | WSL distribution on the workstation | Ubuntu 24.04.4, libicu 74, only the `C`, `C.utf8` and `POSIX` locales generated, AppStream 1.0.2, podman 4.9.3 | EX2, EX4, EX13 |
  | Throwaway container (podman `--rm`) | Fedora 45, glibc 2.44, libicu 78.3, AppStream 1.1.3, desktop-file-utils 0.28 | EX2, EX4, EX10, EX13 |
  | macOS test machine | macOS 27.2.1 (Apple silicon), reached over SSH, no GUI session used | EX2, EX4, EX10, EX12 |

  Per-process language overrides only were used (environment variables, the `-AppleLanguages` and `-AppleLocale`
  arguments, `SetProcessPreferredUILanguages` inside the probe's own process). No system setting, language pack, font
  or keyboard layout was changed on any machine. Packages were installed only inside the throwaway container. The
  macOS CI runner was idle when the macOS probes ran, and their temporary folders were removed afterwards.
- **Probes.** `probes/inventory` (EX1), `probes/ex3` (EX3), `probes/msbuild-embed` (EX3b), `probes/envprobe` (EX2,
  EX10, EX12), `probes/ex4` (the font runs on Linux and macOS), `probes/ex11`, `probes/ex12`, `probes/ex13`, a
  scratch copy of the screenshot tool with a pseudo-language and right-to-left mode (EX4, EX9, EX15), a scratch
  copy of the terminal front end and its tests with the same pseudo-languages (EX9), and the sample catalogs and
  Python tools of the translation pilot (EX14). The Roslyn
  probe references the compiler assemblies that SDK 10.0.101 ships (`Roslyn/bincore`), so it restores no NuGet
  package. No probe restored a package that FileCat does not already lock.

## EX1. Inventory

**Question.** Where is user-visible text produced, how much is there, how is it built, and which logic depends on it?

**How.** A Roslyn console program (`probes/inventory/Program.cs`, about 600 lines) builds one `CSharpCompilation` per
project of `src/` (15 projects, `ThirdParty` excluded) from the exported baseline, with the references of the Debug
build, and visits every string literal, interpolated string and `+` concatenation. A *unit* is the outermost string
expression: a literal, an interpolated string, or a concatenation that has at least one string operand. For each unit
the probe records the text with numbered placeholders, the word count, the placeholders' types and expressions, the
sink (the parameter, property, field, return or comparison the unit flows into, resolved through the semantic model:
`IArgumentOperation.Parameter`, `GetSymbolInfo`), flags for conditional arms, switch arms, plural helpers and nesting,
and the enclosing member. A second pass (`inv_classify.py`) assigns classes and surfaces. The same probe scanned
`tests/` (17 projects). AXAML, C, C++ and Inno Setup files were scanned by `inv_other.py`.

**Inputs.** 62,726 string units in `src/` (FileCat.App 18,210; FileCat.Core 20,808; FileCat.Terminal 14,937;
FileCat.Platform.Windows 5,501; the rest 3,270) and 122,738 in `tests/`. Semantic errors in the compilations come from
source-generator output that the probe does not run (`LibraryImport`, JSON and regular-expression generators, the
MVVM toolkit); the sinks still resolved (fewer than 1 % of argument sinks were unresolved).

**Classification rules** (first match wins): generated files (`*.g.cs`), attribute arguments and UTF-8 literals are
technical; arguments of `AppLog`, `TraceCheckpoints`, `Debug` and `Trace` are logs; comparisons, patterns, indexers,
dictionary keys and `string`/span operations are logic; arguments of exception constructors and of methods that
return an exception are exception messages; anything else that reads as prose (two or more words with a space between
letter runs) is UI text; a single word or short phrase is UI text only where it flows into a sink that also receives
prose ("learned text sinks": a sink with at least three prose units that make up at least 20 % of what it receives),
and is otherwise *ambiguous*.

**Result.** `INVENTORY.md` holds the tables. In short:

| | Units | Words | Distinct texts | Words in distinct texts |
|---|---:|---:|---:|---:|
| UI text (prose, labels, templates, nested parts) | 21,404 | 148,605 | 18,000 | 136,902 |
| Exception messages | 6,938 | 59,749 | 6,226 | 54,842 |
| Ambiguous single words and short phrases | 4,991 | 5,739 | 2,635 | 3,304 |
| AXAML attribute texts | 134 | 740 | | |
| C and C++ literals that read as prose | 88 | 635 | | |
| Inno Setup texts (both scripts, `[Code]` included) | about 40 | about 260 | | |

The prompt's rough census (20,400 UI-like literals with 146,000 words, and 6,550 exception messages with 53,000 words)
agrees within 5 % for UI text; the syntax-aware count finds 6 % more exception messages, because it also counts
messages passed to the 150 or so helper methods that build exceptions (`RarData.Corrupt`, `StrictZipCatalog.Invalid`
and the like). 213 distinct exception types and factories receive message text; `IOException` alone receives 2,374.

**Differences from the prompt's map and facts.**

- Native text exists in more places than the map lists: the Linux permissions broker
  (`src/FileCat.Permissions.Linux/consent.c`, `broker.c`, with the polkit policy `org.filecat.permissions.policy`), the
  two terminal administrator launchers (`src/FileCat.Terminal.UnixHost/TerminalAdministratorLauncher.c`,
  `src/FileCat.Terminal.WindowsHost/Windows/TerminalAdministratorLauncher.cpp`) and the macOS archive worker launcher
  (`src/FileCat.App/MacOS/archive-worker-launcher.c`).
- Tests: no test sets `CurrentUICulture` (confirmed); 20 test files set `CurrentCulture`. A syntactic count finds about
  8,900 assertions and comparisons that hold an English sentence, in about 1,500 files. This is an upper bound: it
  includes fixture text. The prompt's count (2,190 in 554 files) was a lower bound.
- `FormattedText` direction, the padding calls and the other facts of prompt §6 were confirmed as stated, except where
  `INVENTORY.md` §8 says otherwise.

**Reproduce.** Export the baseline, build `tests/FileCat.Screenshots`, `src/FileCat.Terminal.WindowsHost`,
`src/FileCat.PrivilegedHost` and `src/FileCat.ArchiveWorker` in Debug, then run
`dotnet Inventory.dll <export> <out>` and `dotnet Inventory.dll <export> <out> --tests` (65 s and 85 s here), then
`python -I -X utf8 inv_classify.py`. The production form of this tool is specified in `CONVERSION_RULES.md` §9.

## EX2. Culture detection

**Question.** What do `CultureInfo.CurrentUICulture` and `CurrentCulture` report under .NET 10, and what does each
operating system's ordered language list hold?

**How.** `probes/envprobe` prints both cultures with their parent chains, number and date samples, code pages, the
relevant environment variables, 45 culture-name lookups, the operating system's language lists (Win32 calls and the
user-profile registry value on Windows, CoreFoundation calls on macOS), and sample messages from .NET and from the
operating system. It was published framework-dependent for Windows and self-contained single-file for `linux-x64`
and `osx-arm64` (.NET 10.0.1 runtime packs).

### EX2-W. Windows 11

| Observation | Value |
|---|---|
| `CurrentUICulture` | `en-US` (parent `en`) |
| `CurrentCulture` | `cs-CZ` (group separator U+00A0, decimal comma, ANSI code page 1250, OEM 852) |
| `GetUserPreferredUILanguages` | `en-US` only |
| `GetUserDefaultLocaleName` | `cs-CZ` |
| User language list, `HKCU\Control Panel\International\User Profile`, value `Languages` | `en-US`, `cs` |
| `CultureInfo.InstalledUICulture` | `cs-CZ` |
| Globalization mode | ICU (`System.Globalization.UseNls` not set) |
| Console output encoding when standard output is redirected | code page 437 |

.NET sees one UI language. The second entry of the Windows user language list never reaches `CurrentUICulture`.

Culture lookups under ICU on Windows: `iw` stays `iw` (it is not turned into `he`); `zh-CN` and `zh-SG` have the parent
`zh-Hans`; `zh-TW`, `zh-HK` and `zh-MO` have the parent `zh-Hant`; `zh-Hans` and `zh-Hant` have the parent `zh`; `pt-PT`
and `pt-BR` have the parent `pt`; `"C"` gives the invariant culture; `"POSIX"` throws `CultureNotFoundException`; an
unknown name such as `xx-YY` is accepted as a custom culture and never throws.

### EX2-L. Linux

36 cases, each a set of locale variables given to one process (all others unset), run in the WSL distribution and
again in the Fedora container. Both gave the same results.

| Case | `CurrentUICulture` | `CurrentCulture` |
|---|---|---|
| No locale variable, `LANG=C`, `LANG=C.UTF-8`, `LANG=POSIX`, only `LC_CTYPE` set | invariant | invariant |
| `LANG=de_DE.UTF-8` (also without charset, or with `.ISO-8859-1`) | `de-DE` | `de-DE` |
| `LANG=en_US.UTF-8`, `LANGUAGE=de:fr` | `en-US` | `en-US` |
| `LANG=en_US.UTF-8`, `LANGUAGE=zh_TW:zh_CN:en` | `en-US` | `en-US` |
| `LANG=en_US.UTF-8`, `LC_MESSAGES=cs_CZ.UTF-8` | `cs-CZ` | `cs-CZ` |
| `LANG=en_US.UTF-8`, `LC_ALL=pl_PL.UTF-8`, `LC_MESSAGES=cs_CZ.UTF-8` | `pl-PL` | `pl-PL` |
| `LANG=en_US.UTF-8`, `LC_TIME`, `LC_NUMERIC`, `LC_MONETARY`, `LC_MEASUREMENT` all `de_DE.UTF-8` | `en-US` | `en-US` |
| `LANG=de_DE.UTF-8`, `LC_MESSAGES=C` | invariant | invariant |
| `LANG=de_DE.UTF-8@euro` | `de-DE-EURO` | `de-DE-EURO` |
| `LANG=sr_RS.UTF-8@latin` | `sr-RS-LATIN` | `sr-RS-LATIN` |
| `LANG=he_IL.UTF-8` / `LANG=iw_IL.UTF-8` | `he-IL` / `iw-IL` | same |
| `LANG=zh_CN.UTF-8`, `zh_SG`, `zh_TW`, `zh_HK` | `zh-CN`, `zh-SG`, `zh-TW`, `zh-HK` | same |

So, on Linux under .NET 10: both cultures come from `LC_ALL`, then `LC_MESSAGES`, then `LANG`; GNU `LANGUAGE` is
ignored; `LC_TIME` and `LC_NUMERIC` are ignored (GNOME's separate Formats setting never reaches .NET); `C`, `POSIX`
and an empty environment give the invariant culture, whose name is empty; a locale modifier becomes a third subtag
that is not a valid BCP 47 variant. The results did not depend on whether glibc had generated the locale: .NET and
ICU read the variables themselves. A locale with a non-UTF-8 charset also sets `Console.OutputEncoding` to that
charset.

### EX2-M. macOS

The account's settings, read and not changed: preferred languages `en-US`, `cs-CZ`; locale `en_US@rg=czzzzz`.

| Case (process started from a shell over SSH) | `CurrentUICulture` and `CurrentCulture` |
|---|---|
| Unbundled executable, no override | `en-CZ` (both) |
| Unbundled, `-AppleLanguages "(de)"` | `en-CZ` (no effect) |
| Unbundled, `-AppleLocale de_DE` | `de-DE` |
| Unbundled, `LANG=de_DE.UTF-8` (also with `-AppleLanguages "(fr)"`) | `de-DE` |
| Unbundled, `LC_ALL=cs_CZ.UTF-8` | `cs-CZ` |
| Unbundled, `LANG=C` or no locale variable | `en-CZ` |
| Executable inside a bundle that declares localizations (EX12), `-AppleLanguages "(de)"` | `de-CZ` |
| Same bundle, `-AppleLanguages "(zh-Hans)"` or `"(zh-CN)"` | `zh-CZ` (the script is lost) |

On macOS .NET takes both cultures from one locale. `CFLocaleCopyPreferredLanguages`, called from the probe, returns
the ordered list (`en-US`, `cs-CZ`, or the list given with `-AppleLanguages`), and turns `iw` into `he`.

### What the plan takes from EX2

1. FileCat reads the operating system's ordered language list itself on all three systems; `CurrentUICulture` is not
   a sufficient input (it is one culture, it misses `LANGUAGE`, it loses the Chinese script on macOS and it is
   invariant in `C` and `POSIX` sessions).
2. The mapping from a system tag to a catalog must accept `iw`, non-standard third subtags, POSIX modifiers and the
   empty name.
3. The Linux gap of prompt §6.25 is real: `LC_TIME` and `LC_NUMERIC` never reach .NET.

**Not run (gates).** G-EX2-ELEV: which variables survive UAC, `pkexec` and `sudo` (needs elevation). G-EX2-GUI: what a
GNOME or KDE session, the Snap, the AppImage and a Finder launch put into the environment (needs a desktop session).
The plan's design does not depend on either: elevated processes ignore the environment (main plan §4.9), and the
language list is read with the same calls in every package type. The gates' checks are in `TESTS.md` §12.

## EX3. Mechanism

**Question.** Which catalog mechanism costs what at start-up, in memory, in payload and in files to sign?

**How.** `probes/ex3`. The generator `gen_catalogs.py` takes 15,000 distinct texts from the EX1 inventory (the 15,000
with the smallest SHA-256, so the choice is stable; 119,269 English words; 1,200 of them made plural messages with
each language's integer plural categories) and writes them for twelve languages as `.resx` files, as JSON objects and
as a compact binary table (a header, one 32-bit slot index per message, one 32-bit offset per text, then UTF-8).
The eleven other languages are pseudo-translations whose byte sizes resemble their scripts: Latin with diacritics
and 20 % expansion, Cyrillic and Hebrew letters (two bytes each), and one or two Han characters per word. Four
console programs share one harness and differ in the mechanism: `.resx` with satellite assemblies through
`ResourceManager`; the binary table as an embedded manifest resource; the binary table as a loose file beside the
executable; JSON parsed with `Utf8JsonReader` into a dictionary. Each was published for `win-x64` twice, as
`eng/publish.ps1` does: framework-dependent ReadyToRun and self-contained ReadyToRun. Each published program ran 16
times per language (English, German, Russian, Chinese, Hebrew); the first run was discarded and the median of 15 is
reported. The file cache was warm.

**Definition of the measurements.** *Load*: from before the catalog is opened until it can answer a lookup. *First
frame*: the first lookup of 600 distinct messages (more than FileCat's main window shows). *Repaint*: the average of
400,000 lookups over 300 messages that were already looked up. *All*: one lookup of every message. Times come from
`Stopwatch`.

**Result** (framework-dependent and self-contained builds agreed within noise, so one row per mechanism):

| Mechanism | Load, ms | First frame (600 texts), ms | Repaint, ns per lookup | All 15,000, ms | New PE files per assembly | Catalog bytes, 12 languages |
|---|---:|---:|---:|---:|---:|---:|
| `.resx`, satellite assemblies | 2.6 to 2.9 | 1.6 to 2.6 | 87 to 94 | 6.4 to 10.5 | 11 | 18.4 MB (11 satellites of 1.0 to 2.2 MB) plus English in the main assembly |
| Binary table, embedded resource | 0.8 to 1.4 | 0.23 to 0.46 | 13 to 15 | 1.8 to 4.7 | 0 | 14.0 MB |
| Binary table, loose file | 0.5 to 0.8 | 0.22 to 0.45 | 13 to 14 | 1.8 to 5.0 | 0 (12 data files) | 14.0 MB |
| JSON parsed at start | 18 to 27 | 0.2 | 34 to 40 | 0.7 to 0.9 | 0 (12 data files) | 15.1 MB |

Other observations:

- The time from process start to `Main` was 59 to 63 ms (framework-dependent) and 64 to 69 ms (self-contained) for
  every mechanism; private bytes were 12 to 17 MB for every mechanism. The embedded probe copied its resource into an
  array (2 to 3 MB allocated); reading through the resource stream's pointer avoids the copy.
- `SatelliteResourceLanguages=en` on the project that owns the `.resx` files did **not** remove that project's own
  eleven satellite assemblies. The property filters satellite assemblies that come from packages.
- Output is deterministic: the eleven satellite assemblies and the main assembly were byte-identical after a clean
  rebuild, and the binary tables were byte-identical across generator runs.
- `.resx` is XML 1.0 and cannot hold C0 control characters: the first build failed on two texts that contain U+0000.
- Signing: satellite assemblies are PE files. With text in eight FileCat assemblies and eleven languages they would
  add 88 files to sign per Windows package. The binary table adds none when embedded, and none that need an
  Authenticode signature when loose.

**What the plan takes from EX3.** The binary table embedded in each assembly (decision D-L03). Budgets and the gate
that enforces them are in the main plan §4.13.

**Independent review calculation.** The 14.0 MB figure includes English. Linear scaling to 27,000 gives
25.2 MB of all synthetic catalogs, without real native tables, installers or bundle data. Compare actual
packages to same-commit English-only builds under main plan §7.5.5.

**Not measured.** Cold-cache start (first start after a reboot) and the time to the first frame of the real
application with catalogs; the product cannot swap its text yet. Package L-A6 adds the start-up measurement that the
release gate uses (`TESTS.md` §13).

## EX3b. Embedding catalogs at build time

**Question.** Can a build step compile catalogs and embed them as manifest resources incrementally and
deterministically, without satellite folders?

**How.** `probes/msbuild-embed`: a console project with two targets. `FileCatCompileCatalogs` (inputs: the source
catalogs; output: a stamp file) runs the compile step into the intermediate folder; `FileCatEmbedCatalogs`
(`BeforeTargets="AssignTargetPaths"`, depending on the first) adds the compiled files as `EmbeddedResource` items.
SDK 10.0.101, built unelevated.

**Result.**

- The form that works: first `<_FileCatCatalog Include="$(CatalogDir)*.fcat" />`, then
  `<EmbeddedResource Include="@(_FileCatCatalog)" LogicalName="FileCat.Catalog.%(_FileCatCatalog.Filename)"
  WithCulture="false" Type="Non-Resx" />`.
- A trap: writing the wildcard and `%(Filename)` in one `EmbeddedResource` element inside a target gives an empty
  file name for every item, and the compiler stops with a duplicate resource identifier (CS1508).
- The assembly then holds the resources `FileCat.Catalog.de`, `.en`, `.he`, `.pt-BR`, `.zh-Hans`; no culture folder
  is created (`WithCulture="false"` matters for names such as `de` and `pt-BR`, which the SDK would otherwise take
  for cultures).
- `Assembly.GetManifestResourceStream` returns an unmanaged memory stream; its `PositionPointer` gives the bytes
  without a copy.
- A second build does not rerun the compile step and produces an identical assembly; a clean rebuild is identical
  too; `dotnet publish` adds no file.

**What the plan takes.** The targets of main plan §4.14 and the reader of §4.4.

**Independent review erratum.** The unchanged-build result covered a stable input list. An unelevated Windows
SDK 10.0.101 fixture using the baseline build files retained the test catalog after the fixture PO was deleted.
Deleting the generated index with the stamp still present led to CS2001. The fixture with a portable host
project reference passed all ten synthetic RID/ReadyToRun form combinations. Both DLL and `dotnet run`
invocations reached Roslyn and parsed a fixture. The review did not publish FileCat itself. The revised targets
check effective input membership and generated output existence.

## EX4. Fonts and shaping

**Question.** Which fonts draw the first-wave languages in FileCat's font stacks on each system, with which glyph
forms, line metrics and trimming, and what does FileCat's own cell text do?

**How.** A scratch copy of `tests/FileCat.Screenshots` (the only changed project; `src/` untouched) got a mode
`fonts`. For each shipped theme it reads the three font resources the theme sets (interface, list, content) and,
for every distinct stack, the sizes 11, 12, 13 and 16 px and twelve sample lines (Latin; German and French with
long words; Czech, Slovak and Polish pangrams; Ukrainian; Russian; Hebrew without and with points; Simplified
Chinese UI words; ten Han characters whose forms differ between Chinese and Japanese fonts), it records: the font
family of every shaped run of a text layout, glyphs with index 0, line height and baseline against a Latin line of
the same stack, the text in a 120 px layout with a character ellipsis, the same text through FileCat's own cell
text (`CellText`), and the answer of `FontManager.TryMatchCharacter` for no culture, `zh-CN`, `ja-JP` and `he-IL`.
Avalonia 12.1.4, headless platform with Skia drawing, SkiaSharp 3.119.4, HarfBuzzSharp 8.3.1.3; all runs unelevated.

**Where.** The Windows workstation (83 font families). The WSL distribution as it is (Ubuntu 24.04.4; 21 families:
DejaVu, Ubuntu, Noto Mono, Droid Sans Fallback). A throwaway Fedora 45 container, first minimal (Cantarell and Noto
Sans only), then with `google-noto-sans-cjk-vf-fonts` and `google-noto-sans-hebrew-vf-fonts` installed inside the
container. The macOS test machine over SSH, headless (179 families; the CI runner was idle; the private temporary
folder was removed afterwards and nothing was written to the account's own FileCat folder). No font was installed
on any machine outside the container.

**Result at 13 px.**

| System | Hebrew drawn by | Chinese drawn by | Missing glyphs | Han line against a Latin line |
|---|---|---|---|---|
| Windows 11 | The stack's first font (Segoe UI; Cascadia Mono) | **Yu Gothic UI** (a Japanese font), and **Microsoft JhengHei UI** (Traditional Chinese) for the characters Yu Gothic lacks, inside one word | none | +0.04 px (Segoe UI), +2.2 px (Cascadia Mono) |
| Ubuntu in WSL, no Noto CJK | DejaVu Sans, also in the fixed-width stacks | Droid Sans Fallback | none | +1.4 px, +1.9 px |
| Fedora 45, minimal | nothing: 18 of 21 glyphs missing | nothing: 11 of 14 glyphs missing | as stated | |
| Fedora 45 with the Noto packages | Noto Sans Hebrew (reported under its "Light" family name) | **Noto Sans CJK KR** (the Korean variant) | none | +1.2 px |
| macOS 27.2.1 | Lucida Grande | PingFang SC | none | +5.2 px over the headless default font (Helvetica), +3.1 px over Menlo |

Other observations:

1. Latin with diacritics and Cyrillic come from the stack's first font everywhere, with unchanged line metrics.
2. On Windows the UI culture does not steer the fallback: with `CurrentCulture` and `CurrentUICulture` set to
   `zh-CN` the layout still took Yu Gothic UI; `TryMatchCharacter` with `zh-CN` answered Microsoft JhengHei UI.
   Microsoft YaHei UI is installed and was never chosen. On Fedora `TryMatchCharacter` with `zh-CN` answered Noto
   Sans CJK SC, but the text layout, which passes no culture, took the Korean variant.
3. **A family named later in a font list is not a fallback.** "Segoe UI, Microsoft YaHei UI" and "Cascadia Mono,
   Microsoft YaHei UI" changed nothing.
4. **A registered fallback is used.** With `FontManagerOptions.FontFallbacks` set at application start to Microsoft
   YaHei UI (Windows) or to Noto Sans CJK SC and Noto Sans Hebrew (Fedora container), every Han character came from
   the Simplified family in every stack (Windows: the Han line in Cascadia Mono was then +1.4 px instead of +2.2).
5. FileCat's cell text has two paths: Latin and Cyrillic names use an unshaped glyph run from the first font;
   Hebrew and Han names use `FormattedText` with a left-to-right paragraph, so a Hebrew name is laid out
   left-aligned today. In the fixed-width stacks such a row's text is 1.2 to 1.7 px taller than the row's line
   height; at 11 to 16 px nothing was cut visibly.
6. Trimming with a character ellipsis cuts Hebrew at its logical end and puts the ellipsis at the left of the
   text.
7. Fedora 45: `default-fonts-cjk-sans` requires `google-noto-sans-cjk-vf-fonts`; `default-fonts-he` requires
   `google-noto-sans-hebrew-vf-fonts`; `langpacks-fonts-zh_CN` and `langpacks-fonts-he` require those defaults.

**What the plan takes.** Decision D-L51 and `UI_AND_PLATFORMS.md` §2.6: a registered fallback for Han characters
when the UI language is Chinese (and for Hebrew on Linux), not longer font lists and not the culture; the
missing-font notice for systems like the minimal Fedora; the package recommendations of §8.4 there.

**Gate G-EX4-FONTS.** Legibility at FileCat's compact sizes judged on real screens by readers of Chinese and
Hebrew; the macOS application's real interface font (the headless platform used Helvetica); Ubuntu with Noto CJK
installed; KDE; whether the Hebrew face on Fedora has the interface font's weight.

## EX5. Terminal UI

**Question.** How do Chinese, Cyrillic and Hebrew UI text behave in each terminal, and how does localized console
text behave on Windows?

**Run in this session.**

- Console encoding (part of the EX2 probe): with standard output redirected, .NET on Windows encoded with the
  console's OEM code page (437 here). .NET's source at `v10.0.0` shows the same for a console window: output goes
  through the wide console API only when `Console.OutputEncoding` is UTF-16 and the stream is not redirected, and
  setting the encoding changes the console's code page for every later program in that window
  (`SOURCES.md` §2).
- A probe that wrote to a real console from the hidden unelevated launcher hung (a child process writing to the
  console device blocked) and was stopped; no result.
- Terminal.Gui 2.6.0 and its width library were read: width comes from Wcwidth 5.0.2 (East Asian Wide and Fullwidth
  2 cells, Ambiguous 1, a grapheme cluster at most 2); it has no bidirectional support (its right-to-left text
  directions reverse the characters).
- The frame-writer probe over filecat-tui with the pseudo-languages is part of EX9.

**Read, not run** (`SOURCES.md` §6): the terminal working group's recommendation on bidirectional text (implicit
mode by default, explicit mode with `CSI 8 l`); VTE and mintty honor the explicit mode; Windows Terminal and
Alacritty do no reordering; macOS Terminal and iTerm2 reorder and have no documented switch; ambiguous width is
narrow by default wherever a default is documented and can be set to wide in VTE, mintty, macOS Terminal, WezTerm
and xterm.

**What the plan takes.** Decision D-L43 and `UI_AND_PLATFORMS.md` §5.5 and §5.8 (Hebrew only where FileCat already
orders right-to-left names itself); decision D-L55 and §5.7 there (the wide console call or UTF-8, never a code
page change).

**Gates.** G-EX5-TERMINALS: each terminal of `UI_AND_PLATFORMS.md` §5.8 with Chinese, Cyrillic and Hebrew pages, and
with ambiguous-width characters set to wide. G-EX5-CONSOLE: localized `--help` in a Windows console with an OEM code
page. Defaults and consequences are in `TESTS.md` §12.

## EX6. Keyboard

**Not run.** Every case needs a keyboard layout or an input method added to a session, which the planning rules
allow only on a checkpointed virtual machine; the session did not use one. This experiment is gate G-EX6-KEYS.

**Read** (`SOURCES.md` §2):

- Avalonia's `Key` is the layout's key for Latin layouts and falls back to the US position for a non-Latin layout;
  `KeyGesture` matches on `Key`. So `Ctrl+C` works under Russian, Ukrainian and Hebrew layouts by position, and a
  letter shortcut moves with AZERTY and QWERTZ.
- Access keys are matched against the typed character (`KeySymbol`), so an access key works only under a layout
  that types it; on macOS they do not fire (an open Avalonia issue).
- Typed text reaches a custom control as a text-input event; an input method composes only for a control that
  offers a text-input client.
- Terminal.Gui delivers the typed character; a layout-independent key code exists only with the kitty keyboard
  protocol.
- In the repository: `Ctrl+Alt+M` and `Ctrl+Alt+Enter` are default shortcuts (`CommandRegistry.CreateDefault`,
  lines 336 and 371); `Ctrl+Shift+M` is unused.

**What the plan takes.** Decisions D-L48 (access keys per language), D-L53 (layout twins), D-L57 (the changed
default); the text-input client for quick search (`UI_AND_PLATFORMS.md` §3.4).

**Gate G-EX6-KEYS** checks, on each system: the default shortcuts under Ukrainian, Russian, Hebrew, Czech, Slovak,
Polish programmer's, German, French, Spanish, Portuguese and Brazilian layouts and the macOS Option layers; `~`
through a dead key; quick search and the command search with the Chinese Pinyin input method; access keys under
the matching layout and under an English one; the terminal's letter commands and digits under each layout of
`UI_AND_PLATFORMS.md` §5.4.

## EX7. Text FileCat does not own

**Run.** The string resources of the Fluent theme were read from the assembly of the locked package
(`Avalonia.Themes.Fluent` 12.1.4): 33 keys (6 for the date and time pickers, 3 for the text box menu, 11 for the
managed file chooser, 13 for the scroll bar menu). `UI_AND_PLATFORMS.md` §4.3 lists them.

**Read** (`SOURCES.md` §2): the theme refers to these keys as dynamic resources, so a resource with the same key
in the application replaces the value (inferred from the mechanism; Avalonia's documentation does not state it as
a supported way, and `FluentTextOverrideTests` proves it in package L-C2). Hard-coded English in Avalonia 12.1.4:
automation names of scroll-bar parts and of drawn window buttons, control-type words, and the macOS application
menu's items ("About Avalonia", Services, Hide, Hide Others, Show All, Quit), whose helpers are internal.
Terminal.Gui 2.6.0 has 90 resource strings with `fr-FR`, `ja-JP`, `pt-PT` and `zh-Hans` satellites, used by its
dialogs, message boxes, file dialogs, wizard and default menus. Native file pickers, shell menus and
authentication prompts are the operating system's.

**What the plan takes.** Decision D-L50; known limitations K-2 and K-6.

**Gate G-EX7-MAC.** What a signed bundle with localizations shows in the application menu and the panels.

## EX8. Screen readers

**Not run** (needs screen readers in desktop sessions). Gate G-EX8.

**Read** (`SOURCES.md` §2 and §4): Avalonia 12.1.4 has no per-element language. For UI Automation it answers the
culture property of every element with the LCID of `CultureInfo.CurrentCulture`, the regional format; for AT-SPI
it gives the UI culture; for macOS nothing. NVDA switches voice only when text specifies its language; Narrator
selects a voice for text in another language when one is installed. Which field each reads for a control's name
is not documented.

**What the plan takes.** Decision D-L49 and known limitation K-6: the supported setup is a screen reader whose
voice language equals FileCat's UI language. The gate records what each reader does when the UI language and the
regional format differ.

## EX9. Expansion, clipping and mirroring

**Question.** Which layouts of the desktop app and of filecat-tui cut, overlap or wrap badly when their texts
become longer, wider or right-to-left?

### EX9-D. Desktop

**How.** The product cannot swap its texts yet, so a scratch copy of `tests/FileCat.Screenshots` (the only changed
project: one changed file, six new) rewrites every visible text and automation name before layout and measures
every text control after layout: the room it has, the width its text needs on one line, its lines, and the flags
*trimmed* (an ellipsis is shown), *clipped* (cut without an ellipsis: a line wider than its block, a layout higher
than its block, or an ancestor's clip), *broken inside a word* (in a wrapping block, a word wider than the line),
*off window* (cut by the window's edge) and *overlap* (two children of one panel that intersect where they do not
in English); also every fixed `Width`, reached `MaxWidth`, pixel grid column or uniform cell between the control and
its window. Three pseudo-languages:

- `ploc`: accented look-alike letters, expansion by length tier (texts of up to 10 characters ×2.5, 11 to 20 ×2.0,
  21 to 30 ×1.8, 31 to 50 ×1.6, 51 to 70 ×1.4, longer ×1.3), a long unbreakable word in longer texts, the whole in
  brackets;
- `ploca`: every word replaced by one or two Han characters, full-width punctuation, full-width brackets;
- `plocm`: Hebrew letters, with `FlowDirection.RightToLeft` on every top level.

File names, paths and key chords shown alone stay as they are. The sweep takes all 229 command IDs of
`CommandRegistry.CreateDefault()`: 211 were executed, each in a fresh main window with a fresh throwaway profile
against fixture folders; 18 were not, because they open another program's or the system's window, use the real
clipboard, need the network or end the run (`file.open`, `file.openWith`, `file.openWithSystem`, `file.edit`,
`file.properties`, `file.reveal`, `terminal.open`, `net.connect`, `net.disconnect`, the six clipboard commands,
`nav.home`, `app.checkUpdates`, `app.exit`). Dangerous commands were pictured at their first dialog and never
confirmed. In English 48 commands opened a dialog, 7 a window of their own, 4 a popup, 95 answered with a
notification and 57 changed only the main window. Also pictured: the 8 menus and their 5 submenus, three further
menus, 13 tooltips, the command search popup, an open combo box and the 7 pages of Settings: 233 pictures per run.

Runs: 1400 × 900; 640 × 420 (the minimum window size); 150 % and 200 % render scaling on the logical window a
1280 × 720 screen leaves (853 × 480 and 640 × 420); and the largest list and content font sizes (24 and 32) with
the Comfortable density. Windows workstation, headless platform with Skia drawing, theme ClassicDark, unelevated;
4,259 pictures with measurements. One command takes about 5 s when a run is alone; with eight runs at a time one
run of 224 commands took 33 minutes. Every number below is the **difference from the English run** of the same
picture, control by control (matched by a hash of the control's path in the visual tree).

**Limits.** The rewrite lengthens the whole displayed string, values included (a count, a size, a file name inside
a sentence); a translation lengthens only the words. 78 % of the text controls showed a rewritten text (about
1,000 distinct English texts). One theme. The largest-font runs of the three pseudo-languages were stopped before
their end (146, 143 and 81 pictures compared) and are left out of the table. The hex editor window is missing
from seven runs (two parallel runs opened the same fixture file).

**Result: totals** (text controls newly flagged against English; nothing overlaps in any run).

| Size | Language | Pictures with a new flag | Trimmed | Clipped | Broken inside a word | Off window | More lines than English |
|---|---|---:|---:|---:|---:|---:|---:|
| 1400 × 900 | English itself | | 6 | 8 | 4 | 0 | |
| 1400 × 900 | `ploc` | 41 of 232 | +73 | +111 | +2 | 0 | +118 |
| 1400 × 900 | `ploca` | 0 of 233 | 0 | 0 | 0 | 0 | 0 |
| 1400 × 900 | `plocm` | 13 of 232 | +4 | +16 | 0 | 0 | +33 |
| 640 × 420 | English itself | | 43 | 16 | 6 | 1 | |
| 640 × 420 | `ploc` | 62 of 233 | +63 | +141 | +23 | +12 | +186 |
| 640 × 420 | `ploca` | 4 of 233 | +10 | 0 | 0 | 0 | +2 |
| 640 × 420 | `plocm` | 20 of 233 | +20 | +19 | 0 | 0 | +58 |
| 150 % (853 × 480) | `ploc` | 33 of 187 | +72 | +110 | +2 | +3 | +122 |
| 150 % | `ploca` | 5 of 188 | +10 | 0 | +1 | 0 | 0 |
| 150 % | `plocm` | 17 of 187 | +12 | +19 | 0 | 0 | +36 |
| 200 % (640 × 420) | `ploc` | 55 of 187 | +56 | +140 | +23 | +12 | +183 |
| 200 % | `ploca` | 4 of 187 | +10 | 0 | 0 | 0 | +2 |
| 200 % | `plocm` | 16 of 187 | +16 | +18 | 0 | 0 | +57 |

- **Nothing overlaps**: the layouts are built from panels that give way. The defects are cut texts, and at the
  minimum width a menu bar that leaves the window.
- **Render scaling does not change a layout; the logical size does**: 200 % gives the numbers of 640 × 420.
- **Chinese-like text is not a layout problem**: its texts are narrower than English (median ×0.87) except the
  shortest (×1.25 for texts of up to 10 characters, because of the brackets).
- **Right-to-left text of similar length** (median ×1.19) adds few flags, and they are in the same fixed places;
  mirroring itself breaks no layout.
- **Width growth** under `ploc`, same control, median: ×2.73 for texts of up to 10 characters (+77 px), ×2.15 for
  11 to 20, ×1.93 for 21 to 30, ×1.92 for 31 to 50, ×1.55 for 51 to 70, ×1.36 above 70 (+210 px); ×2.07 over all.
- 79 of the 233 pictures have a new flag in at least one run; 154 have none in any run.

**Result: where the flags are.** Of the 1,109 flag instances over all runs, 761 have a fixed size between the
control and its window (a control can have several):

| Fixed size | Flag instances | What it is |
|---|---:|---|
| `MaxWidth` 456 on a menu's popup border (434) or on a context menu (44) | 478 | The Fluent theme's cap on menus (its resource `FlyoutThemeMaxWidth`), not FileCat's code. A longer item is cut without an ellipsis: 95 of the 111 texts clipped at 1400 × 900 are menu items |
| Uniform grid cell | 120 | The function-key bar's twelve equal cells |
| Dialog card with a fixed `Width` (592, 860, 805, 700) | 130 | Dialogs built at one width |
| Dialog card with a `MaxWidth` (760, 720, 560, 680, 840) | 58 | One-line descriptions that trim instead of wrapping |
| `StackPanel` with `MaxWidth` 600 or 620 | 15 | The pages of Settings |
| Grid column given in pixels (145, 200) | 17 | Label columns |
| `TextBlock` with its own `MaxWidth` (130, 520, 80 and five more) | 27 | The free-space label, the command prompt, the role label, the status text at the right |

348 instances have no fixed size above them: the status lines of the panels and viewers (texts composed from
counts and sizes that share one row: at 640 width the first keeps 37 px of the 268 it needs under `ploc`), rows of
check boxes at the minimum window width (in the Find window each of nine captions is left 3 px and breaks inside
words), a row of four buttons on the Appearance page of Settings that does not wrap (the fourth is cut off under
`ploc` even at 1400 × 900), and seven text boxes whose placeholder text is wider than the box and is cut at its
edge. FileCat's sources hold 281 numeric `Width`, `MinWidth` or `MaxWidth` assignments and 19 pixel grid columns.

**The menu bar** does not wrap and has no overflow: it needs 391 px in English, 907 under `ploc`, 617 under
`ploca`, 488 under `plocm`. At 640 width under `ploc`, View is cut by the window's edge and Tools and Help are
outside the window, out of the pointer's reach; at 853 width Help is cut. The command search box gives way first
(it shrinks from 300 px, then disappears, and the command search opens as a dialog), which is the existing
design. The toolbar scrolls, so its buttons stay reachable.

**The function-key bar.** At 1400 width a label has 83 to 91 px: English, `ploca` and `plocm` fit all twelve
labels, `ploc` seven. At 640 width a label has 20 to 28 px: English fits two of twelve today, the pseudo-languages
none; the labels trim with an ellipsis.

**Dialogs** take the growth by wrapping and by their scrolling body: body height grows by a median of ×1.04
(`ploc`, 1400 × 900) and ×1.13 (640 × 420), at most ×2.0. At the minimum size 33 of 64 dialog bodies are taller
than their viewport in English already and scroll; the pseudo-languages add none. Tooltips are capped at 420 px by
FileCat and wrap.

**Pictures with a new flag** (79 of 233). Each cell: trimmed / clipped / broken inside a word / off window, new
against English; `·` none; `-` not pictured in that run. The last column marks a picture flagged only at 150 %,
200 % or the largest fonts. The names are the probe's: a command ID (`file-copy` is the command `file.copy`),
`menu-…` a menu, `app-settings-tabN` a page of Settings, `…-window1` a window the command opens, `main~…` the main
window with other panel contents, `tip-…` a tooltip, `probe-…` a popup the probe opened.

| Window or dialog | `ploc` 1400 × 900 | `plocm` 1400 × 900 | `ploc` 640 × 420 | `ploca` 640 × 420 | `plocm` 640 × 420 | Only in another run |
|---|---|---|---|---|---|---|
| `file-permissionsOwnership` | 13 / 0 / 1 / 0 | · | 18 / 0 / 2 / 0 | 4 / 0 / 0 / 0 | 7 / 1 / 0 / 0 |  |
| `menu-Panels-Arrange` | 0 / 17 / 0 / 0 | 0 / 5 / 0 / 0 | 0 / 17 / 0 / 0 | · | 0 / 5 / 0 / 0 |  |
| `main` | 10 / 0 / 0 / 0 | · | 9 / 0 / 0 / 3 | 2 / 0 / 0 / 0 | 3 / 0 / 0 / 0 |  |
| `main~dirs` | 10 / 0 / 0 / 0 | · | 8 / 0 / 0 / 3 | 2 / 0 / 0 / 0 | 2 / 0 / 0 / 0 |  |
| `main~thispc` | 11 / 0 / 0 / 0 | · | 6 / 1 / 0 / 3 | 2 / 0 / 0 / 0 | 2 / 1 / 0 / 0 |  |
| `menu-Panels` | 0 / 13 / 0 / 0 | 0 / 3 / 0 / 0 | 0 / 13 / 0 / 0 | · | 0 / 3 / 0 / 0 |  |
| `file-contextMenu` | 0 / 8 / 0 / 0 | · | 0 / 8 / 0 / 0 | · | · |  |
| `menu-File-Registry` | 0 / 10 / 0 / 0 | · | 0 / 10 / 0 / 0 | · | · |  |
| `menu-Commands` | 0 / 8 / 0 / 0 | 0 / 1 / 0 / 0 | 0 / 8 / 0 / 0 | · | 0 / 1 / 0 / 0 |  |
| `search-find-window1` | · | · | 0 / 8 / 9 / 0 | · | · |  |
| `menu-File-Inspect` | 0 / 8 / 0 / 0 | · | 0 / 8 / 0 / 0 | · | · |  |
| `view-analyze` | 4 / 0 / 0 / 0 | · | 2 / 0 / 0 / 0 | · | 2 / 0 / 0 / 0 |  |
| `app-menu` | 0 / 4 / 0 / 0 | · | 0 / 4 / 0 / 0 | · | · |  |
| `menu-File-Working_sets` | 0 / 5 / 0 / 0 | · | 0 / 5 / 0 / 0 | · | · |  |
| `menu-Mark` | 0 / 5 / 0 / 0 | · | 0 / 5 / 0 / 0 | · | · |  |
| `menu-Tools` | 0 / 5 / 0 / 0 | · | 0 / 5 / 0 / 0 | · | · |  |
| `panel-maximize` | 5 / 0 / 0 / 0 | · | 3 / 1 / 0 / 0 | · | · |  |
| `panel-add` | 4 / 0 / 0 / 0 | 1 / 0 / 0 / 0 | · | · | 0 / 1 / 0 / 0 |  |
| `menu-Navigate` | 0 / 4 / 0 / 0 | · | 0 / 4 / 0 / 0 | · | · |  |
| `app-settings` | 0 / 1 / 0 / 0 | · | 0 / 5 / 0 / 0 | · | · |  |
| `menu-File` | 0 / 4 / 0 / 0 | · | 0 / 4 / 0 / 0 | · | · |  |
| `menu-File-Archives` | 0 / 4 / 0 / 0 | · | 0 / 4 / 0 / 0 | · | · |  |
| `panel-addBelow` | 6 / 0 / 0 / 0 | 1 / 0 / 0 / 0 | · | · | 0 / 1 / 0 / 0 |  |
| `file-createList` | 0 / 3 / 0 / 0 | · | 0 / 3 / 0 / 0 | · | · |  |
| `app-settings-tab2` | 0 / 3 / 0 / 0 | 0 / 1 / 0 / 0 | 0 / 1 / 0 / 0 | · | · |  |
| `probe-settings-combo0` | 0 / 1 / 0 / 0 | · | 0 / 5 / 0 / 0 | · | · |  |
| `app-settings-tab5` | 0 / 1 / 0 / 0 | 0 / 2 / 0 / 0 | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 |  |
| `panel-moveDown` | 1 / 0 / 0 / 0 | · | 2 / 0 / 0 / 0 | · | · |  |
| `panel-moveRight` | 1 / 0 / 0 / 0 | · | 2 / 0 / 0 / 0 | · | · |  |
| `panel-swapPlaces` | 1 / 0 / 0 / 0 | · | 2 / 0 / 0 / 0 | · | · |  |
| `file-pack` | · | · | 0 / 0 / 2 / 0 | · | 0 / 1 / 0 / 0 |  |
| `app-settings-tab1` | · | · | 0 / 3 / 0 / 0 | · | · |  |
| `compare-files-window1` | · | · | 0 / 0 / 0 / 3 | · | · |  |
| `file-pack~dir` | · | · | 0 / 0 / 2 / 0 | · | 0 / 1 / 0 / 0 |  |
| `app-settings-tab6` | · | · | 0 / 2 / 0 / 0 | · | · |  |
| `file-unpack` | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 | · | · |  |
| `app-diagnostics` | · | 0 / 1 / 0 / 0 | 0 / 1 / 0 / 0 | · | · |  |
| `app-help` | · | 0 / 1 / 0 / 0 | 1 / 0 / 0 / 0 | · | · |  |
| `app-settings-tab4` | · | · | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 |  |
| `app-themePick` | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-copy` | · | · | 0 / 0 / 2 / 0 | · | · |  |
| `file-copy~dir` | · | · | 0 / 0 / 2 / 0 | · | · |  |
| `file-hiddenData` | · | · | 0 / 2 / 0 / 0 | · | · |  |
| `file-move` | · | · | 0 / 0 / 2 / 0 | · | · |  |
| `file-move~dir` | · | · | 0 / 0 / 2 / 0 | · | · |  |
| `nav-findFolder` | · | · | 1 / 1 / 0 / 0 | · | · |  |
| `navigate-workingSets` | · | · | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 |  |
| `probe-ctx-background` | 0 / 1 / 0 / 0 | · | 0 / 1 / 0 / 0 | · | · |  |
| `tip-toolbar-search-find` | · | 0 / 1 / 0 / 0 | · | · | 0 / 1 / 0 / 0 |  |
| `app-changeShortcut` | · | · | 1 / 0 / 0 / 0 | · | · |  |
| `tools-diskSpace-window1` | 0 / 0 / 1 / 0 | · | · | · | · |  |
| `app-clearHistory` | · | 0 / 1 / 0 / 0 | · | · | · |  |
| `app-settings-tab3` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `cmdline-history` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-attributes` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-efsProtection` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-removeFromSet` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-storageAttributes` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `file-testarchive` | · | · | 1 / 0 / 0 / 0 | · | · |  |
| `file-viewAlternate-window1` | · | · | 0 / 1 / 0 / 0 | · | · |  |
| `mark-all` | 1 / 1 / 0 / 0 | · | · | · | · |  |
| `mark-allComplete` | 1 / 1 / 0 / 0 | · | · | · | · |  |
| `mark-invert` | · | · | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 |  |
| `mark-invertAll` | 1 / 1 / 0 / 0 | · | · | · | · |  |
| `mark-sameExt` | · | · | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 |  |
| `mark-sameName` | · | · | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 |  |
| `mark-toggleDown` | · | · | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 |  |
| `nav-locationLeft` | 1 / 0 / 0 / 0 | 1 / 0 / 0 / 0 | · | · | · |  |
| `nav-locationRight` | 1 / 0 / 0 / 0 | 1 / 0 / 0 / 0 | · | · | · |  |
| `panel-switch` | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 | · | · |  |
| `panel-switchBack` | 1 / 0 / 0 / 0 | · | 1 / 0 / 0 / 0 | · | · |  |
| `app-operations` | · | · | · | · | · | yes |
| `app-saveWorkspace` | · | · | · | · | · | yes |
| `file-efsFileBackup` | 0 / 1 / 0 / 0 | · | · | · | · |  |
| `hex-edit-window1` | - | - | · | · | · | yes |
| `mark-toggle` | · | · | 1 / 0 / 0 / 0 | · | · |  |
| `probe-search-popup` | · | · | · | · | · | yes |
| `tab-rename` | · | · | · | · | · | yes |
| `view-flat` | · | · | · | · | · | yes |

**What the plan takes.** The rules by kind of control and the causes of `UI_AND_PLATFORMS.md` §2.2 and §2.3
(packages L-C3 and L-C4): the menu cap, the menu bar, dialog widths, wrapping of descriptions, rows of buttons and
check boxes, placeholder texts; the limits for key-bar labels (nine cells, the width of the longest English label of the command registry) and command titles (`max` 80). The layout report of the
converted product (`TESTS.md` §5.1 and §7) replaces this list; its acceptance is "no flag that the English
picture lacks" outside the places that trim by design.

**Not covered** (gate G-EX9-NATIVE and the release-gate runs of `TESTS.md` §14): the three fixed-width themes;
windows that open only from other windows (the dialogs of Find, of the viewers and of Disk usage); the 18
commands above; real monitors at fractional scaling; Linux and macOS (the probe was packaged for both and not run
there); real languages (the layout report runs on each catalog once it exists).

### EX9-T. Terminal

**How.** A scratch copy of `src/FileCat.Terminal` and of its test project (nine files: seven changed, two new; no
package added) got a hook in `TerminalFrame.Put`, the one method through which every row text enters a frame:
after the control guard and before the row is fitted, the text is rewritten in one of the three pseudo-languages
of EX9-D. File names, paths, numbers and the key names of key rows stay; in a key row only the labels are
rewritten. Counters in the cell-fitting members of `TerminalText` (`Cell`, `NameCell`, `Wrap`, `WordWrap`) and in
`FitKeys` record what a page fits or wraps itself before the frame sees it. A test harness drives a session in
memory, as the product's own tests do (no console is written to): 62 scenarios that end on 35 of the 103 page
kinds, each at 60 × 18 (the minimum), 80 × 24, 120 × 40 and 200 × 60, in English and the three pseudo-languages:
992 frames, and 2,008 more in 15 what-if runs. One run of all scenarios takes 70 to 73 seconds. Windows
workstation, unelevated.

**Limits.** The hook sees finished rows, so values inside sentences are lengthened too, and lines that a page had
already wrapped are counted again (60 of the 246 rows below). 68 page kinds were not reached (the Quit page, job
pages, archive editing, the Registry's change forms, synchronization, remote, device and recovery pages). No real
terminal was involved.

**Result.**

- **Rows newly cut by the frame** (English itself cuts 10, 1, 0, 0):

  | Language | 60 × 18 (846 rows) | 80 × 24 (913) | 120 × 40 (1,044) | 200 × 60 (1,202) |
  |---|---:|---:|---:|---:|
  | `ploc` | 296 | 246 | 152 | 117 |
  | `ploca` | 67 | 65 | 42 | 42 |
  | `plocm` | 115 | 77 | 49 | 48 |

  Of `ploc`'s 246 at 80 × 24: 26 are key rows, 65 are panel rows with `<DIR>` or `<UP>`, 92 are other one-row
  texts. The 42 rows that `ploca` and `plocm` still cut at 200 × 60 are all folder rows: the panel fits each row
  exactly, so any growth of the Size column's tag cuts the date beside it.
- **Texts that pages fit themselves.** Of 760 interface texts that fit their cell in English, 504 (`ploc`), 355
  (`ploca`) and 395 (`plocm`) would be cut by the page's own cell; of 3,346 wrapped texts, 1,279 need more lines
  under `ploc` (11 under `ploca`, 106 under `plocm`).
- **Width steps.** Under `ploc` no variant of a `FitKeys` call fits in 64 of 83 calls at 60 × 18 and in 44 of 82
  at 80 × 24 (`ploca` 24 and 0; `plocm` 28 and 0; English 0). At 120 × 40 a variant always fits, and `ploc` takes
  a later one in 48 of 78 calls.
- **The way out.** The existing fitter kept the item with Esc on every row but one (a search form whose shortest
  variant separates its items by single spaces, so that no item is found). The panels' key row has no Esc, ends
  with `F10 Quit` and is cut from the end: `F10` was lost on 23 of 67 rows at 60 × 18 and on 22 of 68 at 80 × 24
  under `ploc` (21 and 0 under `ploca`; 20 and 0 under `plocm`).
- **If key names were translated today.** A what-if wrote Esc as another word: no row then reaches the fitter,
  because `TerminalFrame.Put` looks for the letters "Esc", and with longer labels the way out is lost on 23 of 44
  rows at 60 × 18. Read from the code: the key row's painter finds keys by a pattern of English key names
  (`TerminalFrameComposition.cs` lines 277 to 315), line wrapping keeps a key with its verb by a list of twelve
  English key names (`TerminalText.cs` lines 706 and 707), and one row is changed by replacing "Esc Cancel" with
  "Esc List".
- **The panels' function-key row** is one text with four variants (12, 9, 7 and 6 items; 94, 74, 62 and 54
  cells). English shows the 6-item variant at 60 columns, the 9-item one at 80 and all twelve from 120.
- **Cell widths.** Cyrillic and Hebrew letters take 1 cell, Hebrew points 0, Han characters and full-width
  punctuation 2. FileCat's mode for terminals that draw ambiguous-width characters wide doubles basic Cyrillic
  ("Копировать": 10 to 20 cells), though not the Ukrainian letters і, ї, є, ґ, and also the ellipsis, arrows, box
  lines, the middle dot, dashes, typographic quotation marks and é, ß, ł; the no-break spaces stay 1 cell.
- **Right to left.** The frame holds Hebrew-letter rows in logical order; only file names are reordered today.
  `TerminalUnicode.VisualOrder` applied to a whole row at a left-to-right base reverses each Hebrew run in place
  and keeps the columns in order. The control guard turns the twelve directional controls (marks, embeddings,
  overrides, isolates) into visible escapes of six or seven cells each.
- **ASCII mode.** `AsciiSymbols` maps FileCat's own symbols and turns every other character outside ASCII into
  "?": the no-break spaces inside numbers ("1?234?567"), typographic and angle quotation marks, and every
  Cyrillic, Hebrew, Han and accented letter. Numbers are safe today only because the terminal formats them
  invariant.
- **Padding.** Of the 13 `PadLeft` and `PadRight` lines, 8 pad digits or hexadecimal text; a what-if with one Han
  character in a padded label made its row one cell too wide.
- **Date columns.** `MMM dd` in 6 cells and `MMM dd HH:mm` in 12, written with the invariant culture. With a
  culture's own abbreviated month names, 11 of 12 Russian months, all 12 Ukrainian, 10 Hebrew and 3 Chinese ones
  exceed the six cells.
- **`--help`.** Its lines exceed 80 columns in English already: 7 of 11 lines on Windows (the longest has 103).

**What the plan takes.** Hint rows are messages with typed key placeholders, fitted by item, with the way out
found by its key and, in a row without Escape, kept as the last item (`UI_AND_PLATFORMS.md` §5.2; decision D-L52;
dependency T-32 of `CONVERSION_RULES.md` §5.1, which now names the painter's pattern too). The last width step of
a translation is bound to 59 cells or the English width (`CATALOG_FORMAT.md` §5.5), which is what keeps a row
whole at 60 columns. The Size column's kind tags and the month abbreviations of the two date columns stay as they
are in every language (main plan §4.15; known limitation K-9). ASCII terminals show English, and the frame writer
maps the no-break spaces of regional numbers to spaces (`FORMATTING.md` §2.3). In a terminal that draws
ambiguous-width characters wide, a Cyrillic language keeps half as much text per row; the language is not
switched, because the terminal's answer arrives after the language is fixed, and a notice says so once
(`UI_AND_PLATFORMS.md` §5.5; known limitation K-10). The 13 padding calls count
cells (`CONVERSION_RULES.md` §3.14). The terminal layout report and `TerminalPseudoLayoutTests` (package L-C8)
are this probe made permanent.

**Not measurable this way** (gate G-EX5-TERMINALS): real terminals and their fonts, how each emulator orders
right-to-left text, keyboard layouts.

## EX10. Messages from the operating system and the runtime

**Question.** In which language do .NET, Win32 and the C library word their messages?

**Result.**

| Source | Observation |
|---|---|
| .NET 10.0.16 on Windows, 10.0.1 on Linux and macOS | English in every case, also with `CurrentUICulture` set to `cs-CZ` and under German, Czech, Hebrew and Chinese locales. The shared runtime folder has no satellite folders. |
| `Win32Exception(5).Message`, `Marshal.GetPInvokeErrorMessage(5)` on Windows | "Access is denied." with `CurrentUICulture = cs-CZ`: .NET's culture does not change Win32 text. |
| The same after `SetProcessPreferredUILanguages("cs-CZ", "en-US")` in the process | "Přístup byl odepřen." The Czech language resources are present on this machine. |
| The same after `SetProcessPreferredUILanguages("de-DE", "en-US")` | "Access is denied." `FormatMessage` with the German language ID fails with error 15100: that language pack is not installed. |
| `strerror` through `Marshal.GetPInvokeErrorMessage` on Linux | "Permission denied" in all 36 locale cases, in the WSL distribution and in the Fedora container. |
| `strerror` on macOS | "Permission denied" under `LANG=de_DE.UTF-8` and under every `-AppleLanguages` value. |

Win32 text therefore follows the process's preferred UI languages, not .NET's culture, and only as far as Windows has
that language installed. .NET's own messages are English only.

**Gate G-EX10-STRERROR.** The Fedora container image does not install glibc's own message catalog (`libc.mo` is listed
in the language pack but absent on disk; Python's `os.strerror` was English there too after `setlocale`), so this
session did not see whether `strerror` under .NET follows the locale where the catalog is installed. *Default:* the
plan treats operating-system text as foreign text in an unknown language on every system (main plan §4.8); nothing in
the design depends on its language. *Evidence that would change a detail:* none changes the design; if `strerror`
turns out localized, the check in `TESTS.md` §12 records the observed language, and the rule stays.

## EX11. Installers and manifests

**Question.** Do the installer and the package manifests take the eleven languages in the way the plan specifies?

**Compiled, not run.** A throwaway script with the constructs of `UI_AND_PLATFORMS.md` §7 was compiled with the
pinned Inno Setup 6.7.1 command-line compiler (the copy whose hashes equal `eng/toolchains/inno-setup.json`),
unelevated: twelve `[Languages]` entries named `en`, `es`, `pt_BR`, `de`, `fr`, `cs`, `pl`, `sk`, `uk`, `ru`,
`zh_Hans`, `he`, each with the compiler's message file (for Chinese the official file of Inno Setup 7.1.1,
fetched from the tag `is-7_1_1`; its header says "Inno Setup version 6.5.0+") plus a second file holding a
per-language `[Messages]` override of `WinVersionTooLowError` and `[CustomMessages]` in that language's script;
a fixed `AppVerName`; `ShowLanguageDialog=auto`; `{cm:…}` in `[Tasks]`, `[Icons]` (inside a shortcut's name) and
`[Run]`; `[InstallDelete]` entries with translated shortcut names; `[Code]` with `CustomMessage`, `FmtMessage`
with two arguments and a literal `%%`, and `FlipAndCenterIfNeeded` on a custom form.

- The script compiled in 1.8 s with exit code 0 and **no warning** (133 output lines; none about missing or
  unrecognized messages).
- Half of the second files were written with a byte order mark and half without; the compiler accepted both.
  The plan's generator writes the mark, so that the encoding never depends on a default.
- The same script with the language name `pt-BR` stops: "Parameter "Name" includes invalid characters. It may
  only include alphanumeric characters and/or underscores".
- The installer was not started: starting it would show a window in the owner's session or install a program.

**Read** (`SOURCES.md` §7). The pinned Inno Setup 6.7.1 package, its help and its source:

- It ships official translations for ten of the eleven languages (Spanish, Brazilian Portuguese, German, French,
  Czech, Polish, Slovak, Ukrainian, Russian, Hebrew; Hebrew with `RightToLeft=yes`). Simplified Chinese is an
  unofficial file in 6.7.1 and official from 7.0.2; the official file of 7.1.1 has the same 296 message keys as
  6.7.1's `Default.isl`; its upstream translation project is MIT-licensed.
- Language choice: `/LANG`, then the exact language ID of the installing account's display language, then the
  primary language (with an exception that keeps Simplified and Traditional Chinese apart), then the first
  language. A silent install shows no dialog. The uninstaller uses the install-time language.
- A language name may hold letters, digits and underscores only.
- The default `AppVerName` is localized by each language's `NameAndVersion` message; an unprefixed `[Messages]`
  entry in a script overrides that message in every language.
- Right to left: forms get right-to-left reading and flipped controls, path edit boxes stay left to right, the
  title bar is not mirrored; a custom form calls `FlipAndCenterIfNeeded`.
- Inno Setup's license allows any use; a commercial license is requested from commercial users above a revenue
  threshold.

winget: schema 1.28.0; optional `locale` manifests with `ShortDescription`, `Description`, `Tags`; the client
shows the locale closest to the user's Windows language list; `InstallerLocale` would restrict `--locale` installs
and is left out. Microsoft Store (unpackaged installer type): package languages are declared in Partner Center; a
listing is needed in at least one language; policy 10.7 asks for a localized description in each declared
language. Scoop and Chocolatey have one description; Chocolatey requires English.

**What the plan takes.** Decisions D-L58 and D-L59; `UI_AND_PLATFORMS.md` §7.

**Gate G-EX11-COMPILE.** Compile FileCat's two real installer scripts with the language files; run each with
`/LANG=<name>`, silently and interactively, on the Windows virtual machine; check the detected language, the Hebrew
pages, the uninstaller's language, the per-language Windows-version message and the name in the installed-apps
list.

## EX12. macOS bundle

**Question.** What do `CFBundleDevelopmentRegion`, `CFBundleLocalizations` and `.lproj` folders do, and how are they
sealed?

**How.** Over SSH, a throwaway bundle `L10nProbe.app` in a private temporary folder: `Info.plist` with
`CFBundleDevelopmentRegion` `en` and `CFBundleLocalizations` listing `en`, `es`, `pt-BR`, `de`, `fr`, `cs`, `pl`, `sk`,
`uk`, `ru`, `zh-Hans`, `he`; one `.lproj` folder per language under `Contents/Resources` (German and Hebrew with a UTF-8
`InfoPlist.strings`, Czech with a UTF-16 one, the others empty); the executable is the .NET probe. The bundle was
signed ad hoc for the experiment (`codesign --force --deep --sign - --timestamp=none`) and verified with
`codesign --verify --deep --strict`. The executable was started from the shell with different `-AppleLanguages`
arguments. No window was opened.

**Result.**

- `plutil -lint` accepts `InfoPlist.strings` in UTF-8 and in UTF-16 with a byte-order mark.
- Signing and strict verification pass with the `.lproj` folders present.
- After the seal: removing a whole `.lproj` folder (an empty one, and one that held `InfoPlist.strings`) leaves the
  signature valid; changing a file inside an `.lproj` folder, or adding a new `.lproj` folder, makes verification fail
  ("a sealed resource is missing or invalid"). Localization folders are sealed, and their removal is tolerated.
- `CFBundleCopyBundleLocalizations` lists the `Info.plist` entries and every `.lproj` folder, empty ones included.
- Matching by `CFBundleCopyPreferredLocalizationsFromArray` for a given preference list:

  | Preference list | Chosen localization |
  |---|---|
  | `de-AT` / `fr-CA` / `es-MX` / `es-419` | `de` / `fr` / `es` / `es` |
  | `pt-PT`, `pt` | `pt-BR` |
  | `zh-CN` | `zh-Hans` |
  | `zh-Hant-TW`, `zh-HK` | `en` |
  | `zh-Hant-TW`, `zh-Hans-CN`, `en` | `zh-Hans` |
  | `iw` | `he` |
  | `ja`, `ru`, `en` | `ru` |
  | `sk-SK`, `cs-CZ` | `sk` |
  | `uk-UA`, `ru-RU` | `uk` |
  | `it`, `nb` | `en` (the development region) |

  These are the outcomes the prompt's default rules ask for. The plan's matching table (main plan §5.2) gives the same
  results on every system.
- A per-process `-AppleLanguages` argument works for an executable inside a bundle that is started from a shell, which
  gives macOS a test hook that changes no setting.

**Gate G-EX12-GUI.** The language and direction of the open and save panels, the application menu, the name Finder and
the Dock show, and the per-application language entry in System Settings need a desktop session. *Default:* the
bundle declares, in `CFBundleLocalizations`, English, every enabled left-to-right language and a right-to-left
language only when it is Reviewed, and carries one `.lproj` folder with `InfoPlist.strings` per declared
language (`UI_AND_PLATFORMS.md` §9.1). *Evidence that would change it:* a panel that stays
English with this bundle; the change would be limited to the bundle's declarations and is described there.

## EX13. Linux desktop files

**How.** A desktop entry with `GenericName`, `Comment` and `Keywords` in the eleven languages (suffixes `[cs]`, `[de]`,
`[es]`, `[fr]`, `[he]`, `[pl]`, `[pt_BR]`, `[ru]`, `[sk]`, `[uk]`, `[zh_CN]`) and a metainfo file with `xml:lang`
translations of `<summary>`, of `<p>` elements in `<description>` and of a `<keyword>` were validated with
`appstreamcli validate --no-net --pedantic` (AppStream 1.0.2 and 1.1.3) and `desktop-file-validate` (0.28). A second
pair of files used `zh-Hans` and `pt-BR` instead of `zh_CN` and `pt_BR`.

**Result.** All four files validate. `appstreamcli` reports only the pedantic note `cid-contains-uppercase-letter`,
which FileCat's existing component ID also gets; `desktop-file-validate` reports only the existing hint about two
main categories. Neither tool checks the form of the language tag, so the build's own check enforces it
(`UI_AND_PLATFORMS.md` §8).

**Gate G-EX13-GUI.** What GNOME Shell, GNOME Software, KDE Plasma and Discover display for each language, and what
each package type installs on a running system, need desktop sessions. *Default:* POSIX locale suffixes in the
desktop entry and inline `xml:lang` translations in the metainfo file. The check is in `TESTS.md` §12.

## EX14. Translation pilot

**Question.** What do the planned drafting workflow and its checks produce on real texts in the eleven languages,
and what do they cost?

**The sample.** 313 messages (451 English variants, 419 translation entries per language, 2,291 source words)
taken from the product's source at the baseline and written in the catalog format: 30 command titles, 10 key-bar
labels, 10 command descriptions and 6 keyword lists; 15 menu texts with access keys; the 31 messages of the Copy
and Move dialog; 30 destructive confirmations with their buttons, titles and typed words; 48 progress, status,
notification and error messages with the unit messages; 30 inspector labels and values; 30 lines of the
disk-space report; 30 terminal hint rows with all their width steps; 22 installer, system and native texts; 5 CAB
texts, 10 accessible names and announcements and 5 console help texts. 28 are plural messages, 24 selector
messages, 33 have width steps, 58 are marked safety-critical. 26 English texts differ from the source by a
conversion rule (`CONVERSION_RULES.md` §6); every other text is the source's wording. The annex at the end of this
file holds the sample and every draft.

**The tools** (Python, standard library; scratch, not product code): an exporter that writes batch files with
everything `TRANSLATION_GUIDE.md` §7.2 lists (role conventions, placeholders with types and examples, notes,
limits, safety marks, access-key groups, the glossary terms of each message with their approved forms, the
language's style guide and plural categories); an importer that writes PO files in the form of
`CATALOG_FORMAT.md` §6 and applies the normalizations of `FORMATTING.md` §10; a validator for the rules V-01 to
V-12, V-14, V-16, V-17, V-18 and V-20, proven by a self-test of 94 checks (28 deliberately wrong translations, 8
file defects and 22 broken source catalogs are each reported by their rule, and the `Plural-Forms` expressions of
all twelve languages agree with the CLDR rules for 0 to 1,000,100). The tools follow the appendices as they stood
when the tools were built; the 57 questions that building them raised were then resolved in the appendices (§9.6
of the main plan), so the appendices are in places stricter or more precise than these tools.

**The workflow under test** (`TRANSLATION_GUIDE.md` §7). For each language one fresh agent of the planning
session's model received only the translator's format description and its three batch files (150, 150 and 13
messages), drafted every message, imported the result, ran the validator, kept that first report, then redrafted
what the validator refused (at most three attempts per message) and ran the validator again. Each agent worked
alone on its language and saw no other language. Then, for the 58 safety-critical messages, two further agents with fresh contexts read the translations alone (one six languages, the other five) and wrote back-translations with what is asked, what is affected, whether it can be undone and what each choice does; two more compared those with the English texts on the four points of §7.5 there.

**What was measured.** Every validation finding by rule, at the first validation and at the end; the redrafts; the
time from the agent's first read to its last validation; the tokens the agent used (as the session's harness
reports them for the whole agent run: reading the batches, drafting, validating, writing notes); each
translator's notes on terms it had to choose and on English texts it could not carry over as written.

**Results by language.** No language had an error at either validation.

| Language | Errors at the first validation | Warnings at the first validation | Errors at the end | Warnings at the end |
|---|---|---|---|---|
| es | 0 | 23 (V-09 1, V-12 7, V-16 15) | 0 | 19 (V-09 1, V-12 3, V-16 15) |
| pt-BR | 0 | 40 (V-12 20, V-16 20) | 0 | 21 (V-12 1, V-16 20) |
| de | 0 | 12 (V-09 1, V-16 11) | 0 | 12 (V-09 1, V-16 11) |
| fr | 0 | 20 (V-09 1, V-12 3, V-16 16) | 0 | 18 (V-09 1, V-12 1, V-16 16) |
| cs | 0 | 23 (V-09 1, V-12 19, V-16 3) | 0 | 4 (V-09 1, V-16 3) |
| pl | 0 | 10 (V-09 1, V-16 9) | 0 | 10 (V-09 1, V-16 9) |
| sk | 0 | 8 (V-09 1, V-16 7) | 0 | 8 (V-09 1, V-16 7) |
| uk | 0 | 32 (V-09 1, V-12 10, V-14 20, V-16 1) | 0 | 22 (V-09 1, V-14 20, V-16 1) |
| ru | 0 | 20 (V-09 1, V-14 18, V-16 1) | 0 | 20 (V-09 1, V-14 18, V-16 1) |
| zh-Hans | 0 | 47 (V-11 6, V-12 20, V-14 18, V-16 3) | 0 | 26 (V-11 6, V-14 17, V-16 3) |
| he | 0 | 88 (V-12 65, V-14 20, V-16 3) | 0 | 53 (V-12 44, V-14 7, V-16 2) |

The prompt's fault classes map to the rules like this: placeholders V-04 and V-05 (none); length V-09 (the one
row discussed below, in most languages); glossary V-12; typography V-11 (none: the import normalizes the spacing
rules, and the drafting agents wrote the marks of their style guide); direction V-07 (none: no draft held a
bidirectional control character); V-14 is text in another script than the catalog's (in Russian: Latin unit
symbols and identifiers that are right as they are); V-16 is a translation that equals the English text (units,
international words; each explained in a draft note. The plan now lets a draft mark such an entry as intended,
`TRANSLATION_GUIDE.md` §7.3, so that the warning is left for the entries nobody looked at).

Read these numbers with two things in mind. The drafting agents checked their own results with small scripts
(shapes, placeholders, row widths) before the first import, so the first validation shows what leaves a careful
drafting step, not a raw first draft. And most glossary warnings were the validator's, not the text's: the
pilot's tools asked for the noun and the verb form of a word such as "copy" at once, and matched glossary words in
another sense ("back" in "Back up", "tab" as a character, "preview" of a theme). The appendices now say that any entry of the same English word satisfies the check and give entries roles and excluded senses (`GLOSSARY.md` §1). Hebrew kept 44 glossary warnings to the end: 31 are present-tense and passive forms of approved verbs, which change inside the word and so escape a stem, and 2 are names without their article. The glossary's rule for Hebrew forms answers both (`GLOSSARY.md` §1). Measured with the longest key names instead of the keys shown, four Hebrew rows are one or two cells over their limit; the limit's exception is made for such rows.

**Terminal rows.** Measured with the key names that filecat-tui shows (the English names of the named keys, arrow
symbols outside English), against the limit of `CATALOG_FORMAT.md` §5.5:

| Language | Rows | Last step within max(59, English) | Over that limit | Over 79 cells | Widest |
|---|---:|---:|---:|---:|---:|
| en | 33 | 32 | 1 | 0 | 60 |
| es | 33 | 32 | 1 | 0 | 72 |
| pt-BR | 33 | 33 | 0 | 0 | 60 |
| de | 33 | 32 | 1 | 0 | 74 |
| fr | 33 | 32 | 1 | 1 | 85 |
| cs | 33 | 32 | 1 | 0 | 66 |
| pl | 33 | 32 | 1 | 0 | 70 |
| sk | 33 | 32 | 1 | 0 | 74 |
| uk | 33 | 32 | 1 | 0 | 65 |
| ru | 33 | 32 | 1 | 0 | 74 |
| zh-Hans | 33 | 33 | 0 | 0 | 59 |
| he | 33 | 33 | 0 | 0 | 59 |

The row that exceeds the limit is the same in every language that has one: the hex editor's row of six key-and-label pairs,
which is 60 cells wide in English with labels of four or five letters.

**Second pass on the safety-critical messages.** Two reading agents, each with a fresh context and without the English texts, back-translated the 87
entries of the 58 safety-critical messages in every language (one agent six languages, the other five) and
wrote for each entry what is asked, what is affected, whether it can be undone and what each choice does. Two
comparing agents then judged every entry against the English text on those four points, and read the
translation itself before they failed anything.

| Language | Entries | Pass | Fail | Action | Object | Reversibility | Choices | Reader errors | Unverified |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| es | 87 | 86 | 1 | 1 | 0 | 0 | 0 | 0 | 0 |
| pt-BR | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| de | 87 | 86 | 1 | 0 | 0 | 0 | 1 | 0 | 0 |
| fr | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| cs | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| pl | 87 | 86 | 1 | 0 | 0 | 0 | 1 | 0 | 0 |
| sk | 87 | 85 | 2 | 0 | 0 | 0 | 2 | 0 | 0 |
| uk | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| ru | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| zh-Hans | 87 | 87 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| he | 87 | 86 | 1 | 0 | 0 | 0 | 1 | 0 | 0 |
| All | 957 | 951 | 6 | 1 | 0 | 0 | 5 | 0 | 0 |

951 of the 957 entries passed. The six that failed:

| Language | Message | Point | What the translation says |
|---|---|---|---|
| es | `Setup.Desktop.EndFileCat` | action | "Finalizar FileCat": the verb is also the Finish button of a Spanish installer, so the button that stops the running program can be read as finishing the setup |
| de | `Terminal.Archives.EnterEditReviewCommitF4Editor`, second step | choices | "{esc} Halten" means "hold", not "keep"; the wider step says "Behalten" |
| pl | The same message, first step | choices | "{esc} Zostaw edycję" can be read as giving up the edit, the opposite of "Keep edit" |
| sk | `Terminal.Viewers.FFinishSaveBRollBack`, both steps | choices | "Obnoviť" is also the word for Refresh, so the key that rolls back an unfinished save reads as harmless |
| he | The same message, second step | choices | Without vowel points the label also reads as "going back", the Back of other rows |

No translation named another object or another reversibility than the English text, every typed word had the
right meaning, and the comparers found no entry where the reader had misread a correct translation. All six
fails are labels of one or two words for a choice ("End", "Keep", "Roll back") whose source entry had no note:
the context in the batch was not enough to choose the verb. The plan's answer is in `CONVERSION_RULES.md` §2.5:
such a label gets a note that says what the choice does and what its opposite is.

Three limits of this result. The two readers drew the line for a remark differently (19 to 30 entries with a
remark per language for the one, 51 to 60 for the other), and the comparers kept as a remark what is just as open
in English. Several English texts were hard for the reader in every language: a status sentence about an
item's place in the Recycle Bin, "Replace if newer" without a subject, and narrow rows that drop the verb
("{enter} Recycle Bin"). These are findings on the English source, which the workflow sends back as a change of
the text or of its note (`TRANSLATION_GUIDE.md` §7.4). And a model read what a model wrote: the pass finds a
translation that says something else than the English, and it replaces no native reader (§8 there).

**Language review of the sample.** One more fresh agent, the second language reviewer of the main plan's §9.6.3, read all 313 messages in
every language, with every plural form, selector value and width step, against the style guides, the glossary,
the CLDR plural rules and the second pass's verdicts. It counted an error only when a native reviewer would
insist on the fix and a new draft under today's appendices would make the error again.

| Language | Messages read | Counted errors | Safety-critical | Other | How far the reviewer could judge |
|---|---:|---:|---:|---:|---|
| es | 313 | 1 | 0 | 1 | with confidence |
| pt-BR | 313 | 2 | 0 | 2 | with confidence |
| de | 313 | 2 | 1 | 1 | with confidence |
| fr | 313 | 2 | 1 | 1 | with confidence |
| cs | 313 | 0 | 0 | 0 | with confidence |
| pl | 313 | 1 | 1 | 0 | grammar with confidence, usage partly |
| sk | 313 | 2 | 1 | 1 | grammar with confidence, usage partly |
| uk | 313 | 1 | 0 | 1 | grammar with confidence, idiom partly |
| ru | 313 | 1 | 0 | 1 | with confidence |
| zh-Hans | 313 | 0 | 0 | 0 | grammar and punctuation with confidence, system terms partly |
| he | 313 | 3 | 1 | 2 | partly: plural forms, numerals, prefixes and direction, not idiom |
| All | 3,443 | 15 | 5 | 10 | |

That is 0.4 % of the drafted messages and 0.8 % of the safety-critical ones, and eight of the fifteen change the
meaning. The numbers for Ukrainian and Hebrew, and for usage in Polish and Slovak, are lower bounds: a native
reviewer will find more. About 250 further messages of the sample are wrong for causes that the appendices have
removed since the pilot ran, and are not counted, because a draft made today would not repeat them. The largest
groups are the form for whole millions without "de" in Spanish, Brazilian Portuguese and French (25, 25 and 26
messages), 71 Chinese messages with a space beside a placeholder, and the bin's names for macOS and Linux.

What the errors have in common: all five safety-critical errors are key labels of one or two words, as all six
fails of the second pass are; a rule of the guides or the glossary, not the drafter, produced most of the wrong
texts; and both French errors are redrafts made to silence a glossary warning. Of the second pass's six fails
the reviewer upheld five and not the Spanish one, found one pass that should have failed (a French key row), and
found that the pass had caught four of the five safety-critical errors it counted. The review's twenty findings
on the plan, with what was done about each, are in the main plan's §9.6.3.

**Cost.**

| Language | Drafting (min) | To the final validation (min) | Agent run (min) | Tokens | Tokens per 1,000 source words | Minutes per 1,000 source words |
|---|---:|---:|---:|---:|---:|---:|
| es | 31 | 35 | 38 | 457,570 | 199,725 | 16.5 |
| pt-BR | 42 | 45 | 47 | 417,626 | 182,290 | 20.7 |
| de | 46 | 49 | 51 | 419,742 | 183,213 | 22.1 |
| fr | 45 | 47 | 49 | 406,735 | 177,536 | 21.4 |
| cs | 61 | 65 | 67 | 404,809 | 176,695 | 29.1 |
| pl | 47 | 50 | 53 | 449,857 | 196,358 | 22.9 |
| sk | 63 | 65 | 67 | 416,610 | 181,846 | 29.2 |
| uk | 44 | 48 | 50 | 421,176 | 183,839 | 21.9 |
| ru | 50 | 53 | 54 | 451,635 | 197,134 | 23.8 |
| zh-Hans | 41 | 45 | 47 | 398,771 | 174,060 | 20.4 |
| he | 46 | 52 | 55 | 495,180 | 216,141 | 23.9 |
| Mean of 11 | | | 52 | 430,883 | 188,076 | 22.9 |

**Estimate for the product.** The plan sizes the catalog at 27,000 messages and 200,000 source words
(`INVENTORY.md` §2.1). At the measured mean, drafting one language takes about 38 million tokens and
76 hours of agent time, and all eleven about 414 million tokens and 840 agent
hours, which is 18 days when two agents run at a time, day and night. The second pass adds a
back-translation and a comparison for every safety-critical message: for the sample 1.63 million tokens and 127 agent minutes for 58 messages in eleven languages (the two readers 0.67 million tokens, the two comparers 0.96 million), which is about 2,600 tokens and 12 seconds for one message in one language. How many messages of the product are safety-critical is known only when Stage B has marked them; for every 1,000 of them the second pass costs about 2.6 million tokens for one language. These are the
workflow's own costs; they do not contain the native-speaking review, which is people's time
(`TRANSLATION_GUIDE.md` §8: tier A and the safety-critical messages, about 25,000 source words per language, and
two samples of 300 messages).

How far the estimate can be off, and in which direction:

- The sample is small (2,291 source words, 1.1 % of the product) and richer than the product in hard cases: 58 of
  its 313 messages are safety-critical and 33 are terminal rows with width steps. Long explanatory texts, which
  make up much of the product's words, cost fewer tokens per word.
- Each agent also wrote notes on terms and on the English texts, which production batches do not need in that
  length.
- A production batch carries the same fixed load as a pilot batch (the style guide, the role conventions, the
  glossary terms of its messages), so the fixed share does not shrink with scale.
- Redrafting after a human review is not in the number.

The estimate is therefore an upper figure for drafting, good to about a factor of two. Package L-D2 records the
real cost of its first batches per language, and L-D3 is sized from that.

**What the pilot changed in the plan.** The design changes that came out of the drafting runs are listed in the
main plan, §9.6.5.

**Independent review calculation.** At 188,076 tokens and 22.9 minutes per thousand source words,
200,000 words times eleven languages gives about 413.77 million drafting tokens and 839.7 agent-hours.
The second pass is separate. The inventory estimates about 55,000 distinct exception words and counts
12,127 inspector, record and report words before deduplication. No comparable batch-size runs support a
factor-of-two confidence range or a specific savings figure. Use the first two L-D2 batches to measure
repeated context, accepted words and retries separately from the safety pass. Preserve the actual pilot results.

**Limits.** The drafts are a pilot sample and are not product catalogs. The planning session's model drafted,
back-translated and compared; no native speaker read anything, and the language review of the sample was done by
a model as well. The pilot's tools implement the appendices as they stood before the corrections of §9.6. Three results rest on rules that the plan has changed since: the key-bar labels were drafted to 12 characters, where the limit is 9 cells now (25 of the 110 labels are wider); the rows of German, Spanish and French were drafted with those languages' own key names, which the terminal no longer shows, so their abbreviations ("Prüf.", "Revis.") were not needed; and one agent drafted all steps of its language, where the plan gives each step a fresh agent, so the pilot could not show whether a sentence that quotes a label stays in step with the label (the field `quotes` answers that, `CATALOG_FORMAT.md` §4.1). None of the drafts is a seed for the product: package L-D2 drafts anew.

## EX15. Right-to-left desktop

**Question.** What does Avalonia mirror by itself when the windows are right to left, and what happens to FileCat's
own drawn controls, popups, keys, trimming and mixed text?

**How.** The same scratch copy of the screenshot tool sets `FlowDirection.RightToLeft` on the main window and adds
an application-level style that sets it on every top level. Runs: English left to right, English right to left,
and the Hebrew-letter pseudo-language right to left, 43 surfaces each (main window, menus and submenus, dialogs,
Settings, the viewers, hex editor, comparison windows, Find, Disk usage, tooltips, context menus, a copy under way),
with a JSON record of every control's place after layout; three themes; popups as overlay and as top levels; two
small probe windows for mixed-direction text and for keys and clicks (Avalonia.Headless key and pointer events).
Windows workstation, headless, unelevated; Avalonia 12.1.4.

**Result.**

- Of 9,787 controls compared between the two English runs, 9,520 are at the mirrored place, 190 are symmetric, and
  the rest are items of pointer-placed popups and of submenus (which open on the other side, 8 px off the exact
  mirror). The application-level style reached every window and every popup.
- Avalonia draws a right-to-left top level as a mirror image and flips `TextBlock`, the text of `TextBox` and
  `Image` back. `Path` and `PathIcon` stay mirrored unless set left to right (the Fluent check mark is).
- **Every control of FileCat that draws its own content is drawn as a mirror image**: the file list (glyphs
  backwards, column order reversed, icons mirrored), picture tiles (thumbnails flipped), the path line, the text
  viewer, the hex views, both comparison views, the picture view (the picture flipped), the Disk usage charts
  (labels backwards) and the speed graph. Clicks land on what is drawn: hit-testing follows the transform.
- Toolbar icons are images and are not mirrored: Back and Forward keep pointing left and right.
- Menus, dialogs, tabs, combo boxes, check boxes, scroll bars (at the left), tooltips (extending to the left of the
  pointer) and popups mirror correctly. Default text alignment is `Start`: 1,215 text blocks and 124 text boxes
  that were left-aligned are right-aligned; 36 text blocks with an explicit right alignment stay right-aligned.
- Keys are logical today: in picture tiles the Right key moves the focus to the left on the screen; "Move panel
  right" moves the panel to the left and reports "moved right"; "Move tab right" moves the tab to the left.
  `Alt+Left` and `Alt+Right` stay Back and Forward. Tab buttons take no focus, so there is no arrow navigation in
  the tab strip.
- Mixed text in a right-to-left paragraph: a path with a Hebrew folder is reordered and unreadable; inside a
  left-to-right or first-strong isolate it stays in order as one unit (**Avalonia's text layout honors isolates**);
  directional marks did not help. English sentences that start with a number are reordered ("3 folders, 12 files"
  shows as "folders, 12 files 3"). An ASCII path passed through FileCat's `Formatters.WrappablePath` (zero-width
  break opportunities after separators) comes out with its parts in reverse order. A `TextBlock` keeps a final
  neutral character with the run before it, while `SelectableTextBlock` and `TextBox` move it to the paragraph's
  end. A path with Hebrew folders is also reordered in today's left-to-right English UI.
- Trimming in a right-to-left paragraph: the character ellipsis cuts the end and stands at the left; the leading
  ellipsis of the command prompt stands after the tail, at the right end; the path-segment ellipsis swaps the two
  halves of the path.
- Text objects: 20 creations in 10 files (`FormattedText`, `TextLayout`, one `GlyphRun`); eleven files override
  `Render`. All but one pass or default to left to right; `CompareTextView` passes the control's own flow
  direction. `RIGHT_TO_LEFT.md` §3.7 lists each with its rule.

**What the plan takes.** Decisions D-L37 to D-L40 and D-L42, and `RIGHT_TO_LEFT.md`: drawn controls opt out of the
flip and arrange themselves; the panel area, the key bar, paths and the command line keep their direction;
directional icons are flipped by FileCat; keys and side-naming commands act visually; every placeholder is
isolated; a path that stands alone is a left-to-right paragraph.

**Not measurable headless** (gates G-RTL-TITLEBAR, G-EX9-NATIVE, G-EX6-KEYS, G-EX8, G-EX7-MAC): the native title bar
and its buttons; wheel and touchpad direction; dragging panels and tabs with the docking preview; popups at screen
edges and on several monitors; input-method composition; screen readers; the macOS menu bar; windows that open
only from other windows (the dialogs of Find, of the viewers and of Disk usage).

**Independent review erratum.** An unelevated Windows ICU bidi probe with logical `C:\אב\גד.txt` found
that a single outer LRI can swap the adjacent Hebrew components, even with the value in a left-to-right run.
A separate LRI per component kept root-to-leaf order and retained the extension at the end. The probe also
verified that a clipping mark outside the path segment is at the left of the RTL sentence. It exercised the
Unicode ordering mechanism. Avalonia and each terminal still need the rendering checks in `TESTS.md` §8.

## EX16. `{x:Static}` and the visibility of an accessor (added during the review)

**Question.** The planning prompt did not ask for this experiment. The second implementer dry run of Stage B
asked for the evidence behind one sentence of the plan: that compiled AXAML can read a generated accessor that
is `internal`. 134 attribute texts depend on the answer (`CONVERSION_RULES.md` §3.13).

**How.** A scratch copy of the product at the baseline, outside the repository; Avalonia 12.1.4, .NET SDK
10.0.101; Debug build of `src/FileCat.App`, unelevated, on the Windows workstation. One class was added to the
project, `internal static class ProbeInternalMsg`, with an `internal static string` property and a
`public static string` property. One attribute of `Views/OperationsView.axaml`, which reads a public constant
of a public class with `{x:Static}` at the baseline, was pointed at each property in turn, and the project was
built. The two files were restored afterwards.

**Result.**

| The attribute reads | Build |
|---|---|
| An `internal` static property of the `internal` class | Fails: `Avalonia error AVLN2000: Unable to resolve "ProbeInternalMsg.EmptyHistory" as static field, property, constant or enum value` |
| A `public` static property of the same `internal` class | Succeeds, 0 warnings, 0 errors |

**Consequence.** The generated accessor classes stay `internal`, and their members are `public` (main plan
§4.2). A public member of an internal class is not visible outside its assembly, so rule A-15 and decision
D-L05 hold as before. The plan's first form (internal members) would have failed at the first AXAML text of
package L-B11.

**Not run.** The window was not opened: the build is the evidence. What the attribute shows at run time
follows the path of the `{x:Static}` texts the product has today [code: `OperationsView.axaml`].

## Annex to EX14: the pilot sample and every draft

313 messages in 35 areas, 451 English texts. Generated by `tools\annex.py`; do not edit by hand.

Every text is shown character for character: a no-break space is a no-break space, `{name}` is a placeholder, an underscore marks an access key. Terminal rows are set as code so that their double and triple spaces show.

### 1. English source texts

Variant keys: `[value]` a selector value, `#one` and `#other` the English plural forms, `@1`, `@2`, … the width steps of a terminal row (widest first).

#### FileCat.App — Counts

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.Counts.CountFiles#one` | label | plural | {count} file |
| `App.Counts.CountFiles#other` |  |  | {count} files |
| `App.Counts.CountFolders#one` | label | plural | {count} folder |
| `App.Counts.CountFolders#other` |  |  | {count} folders |

#### FileCat.App — Find

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.Find.Files` | menuItem | mnemonics | \_Files |
| `App.Find.Find` | menuItem | mnemonics | F\_ind |

#### FileCat.App — MainMenuModel

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.MainMenuModel.File` | menuHeader | mnemonics | \_File |
| `App.MainMenuModel.Mark` | menuHeader | mnemonics | \_Mark |
| `App.MainMenuModel.Navigate` | menuHeader | mnemonics | \_Navigate |
| `App.MainMenuModel.Commands` | menuHeader | mnemonics | \_Commands |
| `App.MainMenuModel.Panels` | menuHeader | mnemonics | \_Panels |
| `App.MainMenuModel.View` | menuHeader | mnemonics | \_View |
| `App.MainMenuModel.Tools` | menuHeader | mnemonics | \_Tools |
| `App.MainMenuModel.Help` | menuHeader | mnemonics | \_Help |
| `App.MainMenuModel.Archives` | menuHeader | mnemonics | \_Archives |
| `App.MainMenuModel.Inspect` | menuHeader | mnemonics | \_Inspect |
| `App.MainMenuModel.WorkingSets` | menuHeader | mnemonics | \_Working sets |
| `App.MainMenuModel.Registry` | menuHeader | mnemonics | \_Registry |
| `App.MainMenuModel.Arrange` | menuHeader | mnemonics | \_Arrange |

#### FileCat.App — MainWindow

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.MainWindow.PanelNumberPathKey` | tooltip |  | To panel {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | accessibleName |  | To panel {number}: {path} |
| `App.MainWindow.CurrentDestination` | accessibleHelp |  | The current destination. |
| `App.MainWindow.BackHistory` | accessibleName |  | Back history |
| `App.MainWindow.ForwardHistory` | accessibleName |  | Forward history |
| `App.MainWindow.FocusReturnedItem` | announcement |  | Focus returned to {item} |

#### FileCat.App — OperationCenter

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | tooltip |  | Stops at the next safe step; completed steps are kept |
| `App.OperationCenter.Preparing[preparing]` | label | select | Preparing |
| `App.OperationCenter.Preparing[readingArchive]` |  |  | Reading archive |
| `App.OperationCenter.Preparing[rebuilding]` |  |  | Rebuilding |
| `App.OperationCenter.Preparing[checking]` |  |  | Checking |
| `App.OperationCenter.Preparing[saving]` |  |  | Saving |
| `App.OperationCenter.Preparing[finishingSafely]` |  |  | Finishing safely |
| `App.OperationCenter.DoneTotalItems#one` | label | plural | {done} of {total} items |
| `App.OperationCenter.DoneTotalItems#other` |  |  | {done} of {total} items |
| `App.OperationCenter.EstimatingTimeLeft` | label |  | estimating the time left… |
| `App.OperationCenter.CountNotProcessed#one` | label | plural | {count} not processed |
| `App.OperationCenter.CountNotProcessed#other` |  |  | {count} not processed |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | label | select | Moving to the Recycle Bin |
| `App.OperationCenter.MovingRecycleBin[trash]` |  |  | Moving to the Trash |
| `App.OperationCenter.VerifyingPercent` | label |  | verifying, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | announcement |  | Recovery status is available when an action starts. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | announcement |  | Recovery action status is unavailable. Review the operation and journal. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | announcement | plural | New issue; {total} total. Latest: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` |  |  | {count} new issues; {total} total. Latest: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | announcement |  | Latest details exceed the retention limit; see the issue count. |
| `App.OperationCenter.IssueDetailsUnavailable` | announcement |  | Issue details are unavailable. |

#### FileCat.App — OperationDialogs

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.OperationDialogs.Copy[copy]` | title | select | Copy |
| `App.OperationDialogs.Copy[move]` |  |  | Move |
| `App.OperationDialogs.Copy2[copy]` | button | select | Copy |
| `App.OperationDialogs.Copy2[move]` |  |  | Move |
| `App.OperationDialogs.CopyNameSize[copy]` | dialogBody | select | Copy “{name}” ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` |  |  | Move “{name}” ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | dialogBody | plural, select | Copy {count} item |
| `App.OperationDialogs.CopyCountItems[copy]#other` |  |  | Copy {count} items |
| `App.OperationDialogs.CopyCountItems[move]#one` |  |  | Move {count} item |
| `App.OperationDialogs.CopyCountItems[move]#other` |  |  | Move {count} items |
| `App.OperationDialogs.To` | label |  | To: |
| `App.OperationDialogs.PanelNumber` | label |  | To (panel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | dialogBody | select | There is no target panel. Type the folder to copy to. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` |  |  | There is no target panel. Type the folder to move to. |
| `App.OperationDialogs.EnterDestinationFolder` | dialogBody |  | Enter a destination folder. |
| `App.OperationDialogs.Destination` | accessibleName |  | Destination |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | dialogBody | safety | This cabinet is digitally signed. The change removes its signature; the job asks you to confirm that before it rebuilds the cabinet. |
| `App.OperationDialogs.AskEachTime` | choice |  | Ask each time |
| `App.OperationDialogs.SkipExisting` | choice |  | Skip existing |
| `App.OperationDialogs.Replace` | choice | safety | Replace |
| `App.OperationDialogs.ReplaceIfNewer` | choice | safety | Replace if newer |
| `App.OperationDialogs.KeepBothRenameCopy` | choice |  | Keep both: rename the copy |
| `App.OperationDialogs.SizeMetadataFast` | choice |  | Size and metadata (fast) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | placeholderText |  | all files (mask, e.g. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | placeholderText |  | unlimited |
| `App.OperationDialogs.IfItemAlreadyExists` | label |  | If an item already exists: |
| `App.OperationDialogs.Verification` | label |  | Verification: |
| `App.OperationDialogs.SpeedLimitMBS` | label |  | Speed limit (MB/s): |
| `App.OperationDialogs.Options` | title |  | Options |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | choice | plural | Include {count} marked item hidden by the filter |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` |  |  | Include {count} marked items hidden by the filter |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | dialogBody |  | {enter} starts now · Queue waits for other operations on the same drive · the destination is fixed once started |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | dialogBody | safety | Another app can change this remote file after FileCat's final check. If you choose Replace, that newer change could be lost. Choose Keep both: rename the copy to keep this destination. |
| `App.OperationDialogs.Cancel` | button | safety | Cancel |
| `App.OperationDialogs.Queue` | button |  | Queue |
| `App.OperationDialogs.CheckingDestination` | status |  | Checking destination… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | dialogBody | safety | Delete “{name}” permanently? This cannot be undone. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | question | select, safety | Move “{name}” to the Recycle Bin? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` |  |  | Move “{name}” to the Trash? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | dialogBody | safety | These are the original items at their locations, not just entries of the result set. To only drop them from the set, use "Remove from result set". |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | choice | plural, safety | Also delete {count} marked item currently hidden by the filter |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` |  |  | Also delete {count} marked items currently hidden by the filter |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | dialogBody | plural, select, safety | {count} item cannot go to the Recycle Bin: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` |  |  | {count} items cannot go to the Recycle Bin: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` |  |  | {count} item cannot go to the Trash: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` |  |  | {count} items cannot go to the Trash: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | choice | safety | Leave those items untouched |
| `App.OperationDialogs.DeletePermanently` | title | safety | Delete permanently |
| `App.OperationDialogs.DeletePermanently2` | button | safety | Delete permanently |
| `App.OperationDialogs.Delete` | button | safety | Delete |
| `App.OperationDialogs.NameAlreadyExistsFolder` | dialogBody | safety | “{name}” already exists in {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | dialogBody | safety | The existing item will be kept in this folder as “{name}”. |
| `App.OperationDialogs.Replace2` | button | safety | Replace |
| `App.OperationDialogs.ShowSpeedHistory` | accessibleName |  | Show speed history |
| `App.OperationDialogs.HideSpeedHistory` | accessibleName |  | Hide speed history |

#### FileCat.App — Operations

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | dialogBody | plural, safety | This item cannot be recycled. |
| `App.Operations.TheseItemsCannotRecycled#other` |  |  | These items cannot be recycled. |
| `App.Operations.DeleteSummaryPermanently` | question | safety | Delete {summary} permanently? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | notification |  | {device} is not responding. Other drives keep working; its operations continue when it responds again. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | notification | plural | {count} marked item hidden from this panel is excluded. Clear quick search to include it. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` |  |  | {count} marked items hidden from this panel are excluded. Clear quick search to include them. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | notification | plural, safety | Removed {count} item from the result set. Nothing was deleted. |
| `App.Operations.RemovedCountItemsFromResultSet#other` |  |  | Removed {count} items from the result set. Nothing was deleted. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | notification | plural | Copied {count} UNC path to the clipboard. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` |  |  | Copied {count} UNC paths to the clipboard. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | status | plural | FileCat is running {count} file operation; signing out interrupts them and FileCat reviews them at the next start. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` |  |  | FileCat is running {count} file operations; signing out interrupts them and FileCat reviews them at the next start. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | status | plural | {count} hex editor has unsaved changes. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` |  |  | {count} hex editors have unsaved changes. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | notification |  | {title}: failed — {summary} ({operations} shows details) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | notification | plural, select | Checking {count} items for the Recycle Bin… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` |  |  | Checking {count} items for the Recycle Bin… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` |  |  | Checking {count} items for the Trash… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` |  |  | Checking {count} items for the Trash… |
| `App.Operations.DriveLetter` | proposedName |  | Drive {letter} |

#### FileCat.App — Services

| ID | Role | Flags | English text |
|---|---|---|---|
| `App.Services.LeftLeft` | label |  | {left} left |

#### FileCat.Core — Analysis

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | report |  | FileCat disk space report |
| `Core.Analysis.CapturedFilteredView[filteredView]` | report | select | Captured filtered view |
| `Core.Analysis.CapturedFilteredView[selectedRows]` |  |  | Captured selected rows |
| `Core.Analysis.CapturedFilteredView[entireResult]` |  |  | Entire unfiltered result |
| `Core.Analysis.CapturedScope` | report |  | Captured scope |
| `Core.Analysis.ObservedUTC` | report |  | Observed UTC |
| `Core.Analysis.MetricMetric` | report |  | Metric: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | report | select | File size |
| `Core.Analysis.FileSize[uniqueFileSize]` |  |  | Unique file size |
| `Core.Analysis.FileSize[onDisk]` |  |  | On disk — reported |
| `Core.Analysis.FileSize[files]` |  |  | Files |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | report | select | Logical bytes per observed file path; aliases can count repeatedly. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` |  |  | Verified file identity is counted once within scope; unverified identity is separate. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` |  |  | Provider-reported allocation on compatible bases; this is not exclusive or guaranteed reclaimable space. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` |  |  | Observed file paths; unknown namespace coverage is separate. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | report |  | Traversal complete under captured policy |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | report |  | PARTIAL OBSERVATIONS — not a complete inventory |
| `Core.Analysis.Freshness` | report |  | Freshness |
| `Core.Analysis.Observed[observed]` | report | select | Observed |
| `Core.Analysis.Observed[possiblyStale]` |  |  | Possibly stale |
| `Core.Analysis.Observed[sourceUnavailable]` |  |  | Source unavailable |
| `Core.Analysis.Observed[identityMismatch]` |  |  | Identity mismatch |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | report |  | Names, locators and source identifiers omitted. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | report |  | Sensitive displayed locations included; raw identities and names are available only in a full .fcdsa inventory. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | report |  | Includes privileged-derived observations. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | report |  | Folder rollups overlap: do not sum parent and child rows. Shared allocations and charges elsewhere are not exclusive reclaimable space. Unknown measurements are not zero. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | report |  | The summary describes the captured source scope; selected rows are not added together. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | report |  | Display text is escaped and may be abbreviated. Reports contain observations, not authenticated provenance or permission to access recorded sources. |
| `Core.Analysis.CapturedReportRowsCount` | report |  | Captured report rows: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | report |  | Insights: no separate insight results were captured for this report. |
| `Core.Analysis.CapturedItems` | report |  | Captured items |
| `Core.Analysis.Item` | report |  | Item |
| `Core.Analysis.DisplayedLocation` | report |  | Displayed location |
| `Core.Analysis.MissingStates` | report |  | Missing states |
| `Core.Analysis.Caveats` | report |  | Caveats |
| `Core.Analysis.ItemNumber` | report |  | Item {number} |
| `Core.Analysis.NotCounted` | report |  | Not counted |
| `Core.Analysis.NotMeasured` | report |  | Not measured |
| `Core.Analysis.NamespaceIncomplete` | report |  | Namespace incomplete |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | report |  | Unmeasured evidence remains; known values are subtotals. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | error |  | The captured report exceeds its format or detail limits. Choose fewer human-report rows or a full CSV export. |

#### FileCat.Core — Cab

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | error |  | This cabinet is one part of a set of cabinets. FileCat reads a whole set but does not change its parts. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | error |  | A cabinet can hold at most {limit} files. This change would make {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | report | plural | “{name}” had {passed} of {total} file pass. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` |  |  | “{name}” had {passed} of {total} files pass. |
| `Core.Cab.CountMoreLinesNotShown#one` | report | plural | {count} more line is not shown. |
| `Core.Cab.CountMoreLinesNotShown#other` |  |  | {count} more lines are not shown. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | error | safety | This cabinet is digitally signed. Confirm the loss of its signature before it is changed. |

#### FileCat.Core — CommandDescriptions

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.CommandDescriptions.ChangeJournal` | commandDescription |  | Lists what the drive's change journal records, newest first: each item made, changed, renamed, or deleted, when, and in which folder. {enter} goes to an item, {view} shows the whole entry. Needs administrator rights (NTFS and ReFS). |
| `Core.CommandDescriptions.FindDeleted` | commandDescription |  | Choose a drive or a disk image: its deleted files open in a new tab, to copy ({copy}) to another drive. |
| `Core.CommandDescriptions.ChooseTarget` | commandDescription |  | Where {copy} and {move} copy and move to, with three or more panels; “Set as target” on a panel's header does the same. |
| `Core.CommandDescriptions.Parent` | commandDescription |  | Goes up to the folder that holds this one ({backspace} too). |
| `Core.CommandDescriptions.Copy` | commandDescription |  | Copies the marked items (or the one under the cursor) to the target panel's folder, or to a place you choose. |
| `Core.CommandDescriptions.Delete[recycleBin]` | commandDescription | select, safety | Moves the marked items (or the one under the cursor) to the Recycle Bin; {permanent} deletes permanently. |
| `Core.CommandDescriptions.Delete[trash]` |  |  | Moves the marked items (or the one under the cursor) to the Trash; {permanent} deletes permanently. |
| `Core.CommandDescriptions.HiddenData` | commandDescription |  | Lists supplementary-data names, categories and available lengths. {view} reads a selected value, {copy} exports an allowed selection, and {delete} requests deletion. Windows extended attribute inventory requires explicit approval. |
| `Core.CommandDescriptions.ToggleDriveButtons` | commandDescription |  | Shows or hides the buttons above each panel that open a drive, This PC, a special folder, a bookmark, or a saved server with one click: everything {locationMenuSource} and {locationMenuTarget} offer. |
| `Core.CommandDescriptions.Help` | commandDescription |  | Browse commands and their current keys; press {f2} on a selected row to assign a key. |
| `Core.CommandDescriptions.CountFolderSizes` | commandDescription |  | Counts the sizes of the marked folders (or of the folder under the cursor) in the background; the status line adds them up. {esc} stops it. |

#### FileCat.Core — CommandKeyBar

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.CommandKeyBar.View` | keyBar |  | View |
| `Core.CommandKeyBar.ViewAlternate` | keyBar |  | Hex |
| `Core.CommandKeyBar.Edit` | keyBar |  | Edit |
| `Core.CommandKeyBar.EditNew` | keyBar |  | New file |
| `Core.CommandKeyBar.Copy` | keyBar |  | Copy |
| `Core.CommandKeyBar.Move` | keyBar |  | Move |
| `Core.CommandKeyBar.MakeDirectory` | keyBar |  | MkDir |
| `Core.CommandKeyBar.Delete` | keyBar |  | Delete |
| `Core.CommandKeyBar.DeletePermanent` | keyBar |  | Delete! |
| `Core.CommandKeyBar.Exit` | keyBar |  | Quit |

#### FileCat.Core — CommandKeywords

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | keywords |  | admin;elevate;UAC;run as |
| `Core.CommandKeywords.FindDeleted` | keywords |  | recover;recovery;undelete;unerase;restore deleted;lost files;deleted files;find deleted files;disk image;scan drive |
| `Core.CommandKeywords.Settings` | keywords |  | options;preferences;configuration;configure;setup;columns |
| `Core.CommandKeywords.Pack` | keywords |  | zip;cab;compress;create archive |
| `Core.CommandKeywords.Delete` | keywords |  | remove;erase;trash;recycle bin |
| `Core.CommandKeywords.DeletePermanent` | keywords |  | remove permanently;erase permanently;wipe |

#### FileCat.Core — CommandTitles

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.CommandTitles.View` | commandTitle |  | View |
| `Core.CommandTitles.ViewAlternate` | commandTitle |  | View as hex / alternate viewer |
| `Core.CommandTitles.Edit` | commandTitle |  | Edit |
| `Core.CommandTitles.EditNew` | commandTitle |  | Edit new file… |
| `Core.CommandTitles.Copy` | commandTitle |  | Copy… |
| `Core.CommandTitles.Duplicate` | commandTitle |  | Duplicate here… |
| `Core.CommandTitles.Move` | commandTitle |  | Move / rename… |
| `Core.CommandTitles.Rename` | commandTitle |  | Rename in place |
| `Core.CommandTitles.MakeDirectory` | commandTitle |  | Create folder… |
| `Core.CommandTitles.Delete` | commandTitle |  | Delete… |
| `Core.CommandTitles.DeletePermanent` | commandTitle | safety | Delete permanently… |
| `Core.CommandTitles.Open` | commandTitle |  | Open |
| `Core.CommandTitles.Properties` | commandTitle |  | Properties |
| `Core.CommandTitles.PermissionsOwnership` | commandTitle |  | Permissions and ownership… |
| `Core.CommandTitles.HiddenData[windows]` | commandTitle | select | Streams and attributes |
| `Core.CommandTitles.HiddenData[macOS]` |  |  | Extended attributes and resource fork |
| `Core.CommandTitles.HiddenData[linux]` |  |  | Extended attributes |
| `Core.CommandTitles.FileRecord` | commandTitle |  | File-system details… |
| `Core.CommandTitles.Reveal[windows]` | commandTitle | select | Reveal in Explorer |
| `Core.CommandTitles.Reveal[macOS]` |  |  | Reveal in file manager |
| `Core.CommandTitles.Reveal[linux]` |  |  | Reveal in file manager |
| `Core.CommandTitles.Checksum` | commandTitle |  | Calculate checksums… |
| `Core.CommandTitles.Pack` | commandTitle |  | Pack into archive… |
| `Core.CommandTitles.Unpack` | commandTitle |  | Unpack… |
| `Core.CommandTitles.TestArchive` | commandTitle |  | Test archive integrity |
| `Core.CommandTitles.Undo` | commandTitle |  | Undo last operation… |
| `Core.CommandTitles.StorageAttributes` | commandTitle |  | NTFS compression… |
| `Core.CommandTitles.EfsFileBackup` | commandTitle |  | Back up EFS key… |
| `Core.CommandTitles.BulkRename` | commandTitle |  | Bulk rename… |
| `Core.CommandTitles.RemoveFromSet` | commandTitle | safety | Remove from set (keeps the items) |
| `Core.CommandTitles.DiskSpace` | commandTitle |  | Disk usage… |
| `Core.CommandTitles.FindDeleted` | commandTitle |  | Recover deleted files… |
| `Core.CommandTitles.OpenAdministratorWindow` | commandTitle |  | Open FileCat as administrator… |
| `Core.CommandTitles.Exit` | commandTitle |  | Exit |

#### FileCat.Core — Counts

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Counts.CountWarnings#one` | label | plural | {count} warning |
| `Core.Counts.CountWarnings#other` |  |  | {count} warnings |

#### FileCat.Core — Inspect

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Inspect.Image` | inspectorLabel |  | Image |
| `Core.Inspect.Format` | inspectorLabel |  | Format |
| `Core.Inspect.Dimensions` | inspectorLabel |  | Dimensions |
| `Core.Inspect.WidthHeightPixels` | inspectorValue |  | {width} × {height} pixels |
| `Core.Inspect.Pixels` | inspectorLabel |  | Pixels |
| `Core.Inspect.CountPixels#one` | inspectorValue | plural | {count} pixel |
| `Core.Inspect.CountPixels#other` |  |  | {count} pixels |
| `Core.Inspect.ValueMegapixels` | inspectorValue |  | {value} megapixels |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | status |  | The dimensions could not be read from the header. |
| `Core.Inspect.Color` | inspectorLabel |  | Color |
| `Core.Inspect.Grayscale` | inspectorValue |  | grayscale |
| `Core.Inspect.GrayscaleWithAlpha` | inspectorValue |  | grayscale with alpha |
| `Core.Inspect.RGBWithAlpha` | inspectorValue |  | RGB with alpha |
| `Core.Inspect.Interlaced` | inspectorLabel |  | Interlaced |
| `Core.Inspect.YesAdam7` | inspectorValue |  | yes (Adam7) |
| `Core.Inspect.No` | inspectorValue |  | no |
| `Core.Inspect.Animation` | inspectorLabel |  | Animation |
| `Core.Inspect.CountFramesAPNG#one` | inspectorValue | plural | {count} frames (APNG) |
| `Core.Inspect.CountFramesAPNG#other` |  |  | {count} frames (APNG) |
| `Core.Inspect.ColorProfile` | inspectorLabel |  | Color profile |
| `Core.Inspect.EmbeddedICCProfileName` | inspectorValue |  | embedded ICC profile “{name}” |
| `Core.Inspect.EmbeddedICCProfile` | inspectorValue |  | embedded ICC profile |
| `Core.Inspect.Resolution` | inspectorLabel |  | Resolution |
| `Core.Inspect.HorizontalVerticalDpi` | inspectorValue |  | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | inspectorLabel |  | Encoding |
| `Core.Inspect.Baseline` | inspectorValue |  | baseline |
| `Core.Inspect.Lossless` | inspectorValue |  | lossless |
| `Core.Inspect.Orientation` | inspectorLabel |  | Orientation |
| `Core.Inspect.Normal` | inspectorValue |  | normal |
| `Core.Inspect.MirroredHorizontally` | inspectorValue |  | mirrored horizontally |
| `Core.Inspect.Rotated90Clockwise` | inspectorValue |  | rotated 90° clockwise |
| `Core.Inspect.EXIFBlockCouldNotRead` | status |  | The EXIF block could not be read. |

#### FileCat.Core — JobTitles

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.JobTitles.CopyNameDestination` | title |  | Copy “{name}” to {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | title | plural | Copy {count} item to {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` |  |  | Copy {count} items to {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | title | select, safety | Move “{name}” to the Recycle Bin |
| `Core.JobTitles.MoveNameRecycleBin[trash]` |  |  | Move “{name}” to the Trash |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | title | plural, select, safety | Move {count} item to the Recycle Bin |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` |  |  | Move {count} items to the Recycle Bin |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` |  |  | Move {count} item to the Trash |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` |  |  | Move {count} items to the Trash |
| `Core.JobTitles.DeleteNamePermanently` | title | safety | Delete “{name}” permanently |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | title | plural, safety | Delete {count} item permanently |
| `Core.JobTitles.DeleteCountItemsPermanently#other` |  |  | Delete {count} items permanently |

#### FileCat.Core — Jobs

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | error |  | The item is in use by another program or window (for example an open viewer or editor, or an antivirus scan). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | error |  | Access is denied. If the destination is a protected folder, Windows Controlled Folder Access may be blocking FileCat. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | error |  | The cloud storage provider (for example OneDrive) is unavailable, so this online-only file cannot be read. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | error |  | The file is encrypted (EFS) and the destination cannot keep it encrypted. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | status | select, safety | Not deleted: this location has no Recycle Bin (network shares and most removable drives). Nothing was changed. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` |  |  | Not deleted: this location has no usable Trash (some network and removable locations have none). Nothing was changed. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | report | select, safety | Restored “{path}” from the Recycle Bin. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` |  |  | Restored “{path}” from the Trash. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | status | select, safety | The item was moved to the Recycle Bin, but its place there is unknown. Review it in the Recycle Bin. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` |  |  | The item was moved to the Trash, but its place there is unknown. Review it in the Trash. |

#### FileCat.Core — Lists

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Lists.ListAndTwo` | label |  | {a} and {b} |
| `Core.Lists.ListAndEnd` | label |  | {a}, and {b} |
| `Core.Lists.AndCountMore#one` | label | plural | and {count} more |
| `Core.Lists.AndCountMore#other` |  |  | and {count} more |
| `Core.Lists.Parts` | label |  | {a} · {b} |
| `Core.Lists.LabelValue` | label |  | {label}: {value} |

#### FileCat.Core — Names

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Names.JobStateName[planning]` | label | select | Planning |
| `Core.Names.JobStateName[queued]` |  |  | Queued |
| `Core.Names.JobStateName[running]` |  |  | Running |
| `Core.Names.JobStateName[awaitingDecision]` |  |  | Waiting for your decision |
| `Core.Names.JobStateName[pausing]` |  |  | Pausing |
| `Core.Names.JobStateName[paused]` |  |  | Paused |
| `Core.Names.JobStateName[stopping]` |  |  | Stopping |
| `Core.Names.JobStateName[canceled]` |  |  | Canceled |
| `Core.Names.JobStateName[interrupted]` |  |  | Interrupted |
| `Core.Names.JobStateName[reconciliation]` |  |  | Reconciliation |
| `Core.Names.JobStateName[completed]` |  |  | Completed |
| `Core.Names.JobStateName[completedWithIssues]` |  |  | Completed with issues |
| `Core.Names.JobStateName[failed]` |  |  | Failed |

#### FileCat.Core — Units

| ID | Role | Flags | English text |
|---|---|---|---|
| `Core.Units.SizeKB` | label |  | {value} KB |
| `Core.Units.SizeKiB` | label |  | {value} KiB |
| `Core.Units.Bytes#one` | label | plural | {count} byte |
| `Core.Units.Bytes#other` |  |  | {count} bytes |
| `Core.Units.UnknownSize` | label |  | unknown size |
| `Core.Units.RateBelowOne` | label |  | \<1 byte/s |
| `Core.Units.RateBytes` | label |  | {value} bytes/s |
| `Core.Units.Rate` | label |  | {size}/s |
| `Core.Units.DurationMinS` | label |  | {m} min {s} s |
| `Core.Units.DurationHMin` | label |  | {h} h {m} min |
| `Core.Units.Seconds#one` | label | plural | {count} second |
| `Core.Units.Seconds#other` |  |  | {count} seconds |
| `Core.Units.TimeAFewSeconds` | label |  | a few seconds |
| `Core.Units.TimeAbout` | label |  | about {duration} |
| `Core.Units.TimeRangeMin` | label |  | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Role | Flags | English text |
|---|---|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | native |  | FileCat — administrator window |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | native | safety | FileCat could not limit where its administrator launcher loads code from. Nothing was started. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | native | safety | FileCat's administrator launcher could not find its own folder. Nothing was started. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | native | safety | FileCat's administrator launcher could not remove the .NET runtime settings from its environment. Nothing was started. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | native | safety | FileCat could not start {path} as administrator (Windows error {code}). Reinstall FileCat if the file is missing. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | native | safety | FileCat's administrator launcher could not start FileCat. Nothing was run. |

#### FileCat.Setup — Desktop

| ID | Role | Flags | English text |
|---|---|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | installer |  | Create a desktop shortcut |
| `Setup.Desktop.Shortcuts` | installer |  | Shortcuts: |
| `Setup.Desktop.StartFileCat` | installer |  | Start FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | installer |  | FileCat Setup for ARM64 requires Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | installer |  | FileCat Setup requires Windows 10 version 1607 or later, or Windows Server 2016 or later. |
| `Setup.Desktop.ClosingFileCat` | installer |  | Closing FileCat… |
| `Setup.Desktop.FileCatStillRunning` | installer |  | FileCat is still running |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | installer |  | It may be asking about running operations or unsaved changes. Answer it in FileCat, then choose Check again. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | installer | safety | End FileCat stops its running operations at once, and unsaved changes are lost. |
| `Setup.Desktop.CheckAgain` | installer |  | Check again |
| `Setup.Desktop.EndFileCat` | installer | safety | End FileCat |

#### FileCat.Setup — Terminal

| ID | Role | Flags | English text |
|---|---|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | installer |  | Add filecat-tui to {variable} for new terminals |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | installer |  | Choose a local installation directory without links or junctions. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | installer |  | Close the installed FileCat Terminal and its archive worker, then retry Setup. |

#### FileCat.System — DesktopEntry

| ID | Role | Flags | English text |
|---|---|---|---|
| `System.DesktopEntry.FileManager` | system |  | File Manager |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | system |  | Multi-panel file manager with built-in viewers and recovery |

#### FileCat.Terminal — Archives

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | hint | fit, safety | `{enter} Edit/Review Commit   {f4} Editor   {f5} Save copy   {f8} Discard   {esc} Keep edit` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` |  |  | `{enter} Review  {f4} Edit  {f5} Copy  {f8} Discard  {esc} Keep` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | hint | fit | `{enter} Unlock   {backspace} Erase   {ctrlU} Clear   {esc} Keep edit` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` |  |  | `{enter} Unlock  {backspace} Erase  {ctrlU} Clear  {esc} Keep` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | hint | fit | `{enter} Pack  {f2} Format  {f3} Paths  {pgUp}/{pgDn} Detail  {ctrlU} Clear  {esc} Cancel` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` |  |  | `{enter} Pack  {f2} Format  {f3} Paths  {esc} Cancel` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | hint | fit, safety | `{f4} Hidden marks   {pgUp}/{pgDn} Roots   Type {word}, then {enter}   {esc} Keep archive unchanged` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` |  |  | `{f4} Hidden marks   Type {word}, then {enter}   {esc} Keep archive unchanged` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` |  |  | `{f4} Hidden  Type {word}, then {enter}  {esc} Keep` |

#### FileCat.Terminal — Display

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | hint | fit | `{enter} Apply filter   {up}/{down} History   {ctrlU} Clear text   {esc} Cancel` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` |  |  | `{enter} Apply  {up}/{down} History  {ctrlU} Clear  {esc} Cancel` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | hint | fit | `{enter} Stay here   {ctrlU} Clear   {esc} Back to where it was` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` |  |  | `{enter} Stay  {ctrlU} Clear  {esc} Back` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | hint | fit | `{enter} Open  {backspace} Up  {f3} View  {tab} Panel  {f1} Help  {f10} Quit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` |  |  | `{enter} Open  {backspace} Up  {f3} View  {tab} Panel  {f10} Quit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` |  |  | `{enter} Open  {backspace} Up  {f3} View  {f10} Quit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` |  |  | `{enter} Open  {backspace} Up  {f10} Quit` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | hint | fit | `{left}/{right} Sections  {up}/{down} Rows  {pgUp}/{pgDn} Pages  {slash} Find  {question} Backward  {n}/{shiftN} Matches  {k} Keys  {t} Theme  {esc} Back` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` |  |  | `{left}/{right} Sections  {pgUp}/{pgDn} Pages  {slash}{question} Find  {n}/{shiftN}  {k} Keys  {t} Theme  {esc} Back` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` |  |  | `{left}/{right} Sections  {slash}{question} Find  {k} Keys  {t} Theme  {esc} Back` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` |  |  | `{left}/{right} Sections  {slash}{question} Find  {k} Keys  {esc} Back` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | hint | fit | `{up}/{down} {pgUp}/{pgDn} Scroll  {home}/{end}  {slash} Find  {n}/{shiftN} Hits  {colon} Go to` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` |  |  | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Find  {n}/{shiftN} Hits  {colon} Go to` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` |  |  | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Find  {n}/{shiftN} Hits  {colon} Go` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` |  |  | `{up}/{down} {pgUp}/{pgDn}  {slash} Find  {n}/{shiftN} Hits` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` |  |  | `{up}/{down} {pgUp}/{pgDn}  {slash} Find` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | hint | fit, safety | `{left}/{right} Job  {c} Review exact archive cleanup  {pgUp}/{pgDn} Evidence  {esc} Back` |
| `Terminal.Display.LeftRightJobCReviewExact@2` |  |  | `{left}/{right} Job  {c} Cleanup review  {pgUp}/{pgDn} Evidence  {esc} Back` |
| `Terminal.Display.LeftRightJobCReviewExact@3` |  |  | `{left}/{right} Job  {c} Cleanup  {pgUp}/{pgDn} Evidence  {esc} Back` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | hint | fit | `{left}/{right} Job  {up}/{down} Source  {r} Inspect current  {pgUp}/{pgDn} Details  {esc} Back` |
| `Terminal.Display.LeftRightJobUpDownSource@2` |  |  | `{left}/{right} Job  {up}/{down} Source  {r} Inspect  {pgUp}/{pgDn} Details  {esc} Back` |
| `Terminal.Display.LeftRightJobUpDownSource@3` |  |  | `{left}/{right} Job  {up}/{down} Source  {r} Inspect  {esc} Back` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | hint | fit, safety | `Type {word}, then {enter}   {pgUp}/{pgDn} Scroll   {esc} Keep it` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` |  |  | `Type {word}, then {enter}   {esc} Keep it` |

#### FileCat.Terminal — Entry

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | consoleHelp |  | filecat-tui requires an interactive terminal. For SSH, allocate a PTY with {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | consoleHelp |  | filecat-tui: {variable} is not set to a usable terminal type; set it for your terminal (for example {example}) and start again. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | consoleHelp |  | filecat-tui: {elevated} starts with defaults and refuses {profile}, {data}, {choosedir} and {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | consoleHelp |  | filecat-tui: another FileCat session is changing files for this account; waiting up to {wait} ({ctrlC} cancels). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | consoleHelp |  | In the panels {f1} lists every key and {f10} quits. |

#### FileCat.Terminal — Lists

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | hint | fit | `{enter} Go  1-9 Go  {a} Add this folder  {d} Remove  {esc} Back` |
| `Terminal.Lists.EnterGo19GoAdd@2` |  |  | `{enter} Go  {a} Add  {d} Remove  {esc} Back` |

#### FileCat.Terminal — Mtp

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | hint | fit | `{enter} Create on device   {ctrlU} Clear   {esc} Cancel` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` |  |  | `{enter} Create   {esc} Cancel` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | hint | fit, safety | `{enter} Delete permanently  {f3} Complete path  {esc} Cancel` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` |  |  | `{enter} Delete  {f3} Path  {esc} Cancel` |

#### FileCat.Terminal — Operations

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | title | safety | DELETE PERMANENTLY |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | title | select, safety | MOVE TO RECYCLE BIN |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` |  |  | MOVE TO TRASH |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | status | safety | Type {word}, then press {enter}, to delete permanently. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | hint | fit, safety | Deletes exactly what was reviewed; no copy is kept. Links go as links, never followed. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` |  |  | No copy is kept. Links go as links, never followed. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | hint | fit, safety | It goes to the Recycle Bin on its own file system. Nothing is deleted. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` |  |  | It goes to the Recycle Bin; nothing is deleted. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | hint | fit, safety | It goes to the Trash on its own file system. Nothing is deleted. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` |  |  | It goes to the Trash; nothing is deleted. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | status | plural | Counted {count} item inside so far; reading |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` |  |  | Counted {count} items inside so far; reading |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | status |  | The folder or selection changed since this review: {esc}, then {review} reviews it again. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | hint | fit, safety | `{enter} Delete permanently   {f4} Hidden marks   {up}/{down} {pgUp}/{pgDn} Scroll   {esc} Cancel` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` |  |  | `{enter} Delete permanently  {f4} Hidden marks  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` |  |  | `{enter} Delete permanently  {f4} Hidden  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` |  |  | `{enter} Delete  {f4} Hidden  {up}/{down} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | hint | fit, safety | `{enter} Move to Recycle Bin   {f4} Hidden marks   {up}/{down} {pgUp}/{pgDn} Scroll   {esc} Cancel` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` |  |  | `{enter} Move to Recycle Bin  {f4} Hidden  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` |  |  | `{enter} Recycle Bin  {f4} Hidden  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` |  |  | `{enter} Recycle Bin  {f4} Hidden  {up}/{down} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | hint | fit, safety | `{enter} Move to Trash   {f4} Hidden marks   {up}/{down} {pgUp}/{pgDn} Scroll   {esc} Cancel` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` |  |  | `{enter} Move to Trash  {f4} Hidden  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` |  |  | `{enter} Trash  {f4} Hidden  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` |  |  | `{enter} Trash  {f4} Hidden  {up}/{down} Scroll  {esc} Cancel` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | hint | fit | `{enter} Rename  {up}/{down}/{tab} Field  {space} Toggle  {esc} Cancel` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` |  |  | `{enter} Rename  {tab} Field  {space} Toggle  {esc} Cancel` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` |  |  | `{enter} Rename  {tab} Field  {esc} Cancel` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | hint | fit | `{tab}/{altA} All kinds or SHA-256  {up}/{down} Pick  {f5} Copy hash  {ctrlU} Clear  {esc} Back` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` |  |  | `{tab}/{altA} Hashes  {up}/{down} Pick  {f5} Copy hash  {ctrlU} Clear  {esc} Back` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` |  |  | `{tab}/{altA} Hashes  {up}/{down} Pick  {f5} Copy  {esc} Back` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` |  |  | `{tab} Hashes  {f5} Copy  {esc} Back` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | hint | fit | `{enter} Create  {f2} Kind  {f3} Relative  {pgUp}/{pgDn} List  {esc} Cancel` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` |  |  | `{enter} Create  {f2} Kind  {f3} Relative  {esc} Cancel` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` |  |  | `{enter} Create  {f2} Kind  {esc} Cancel` |

#### FileCat.Terminal — Permissions

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | hint | fit | `{r} Read again   {up}/{down} & {pgUp}/{pgDn} Scroll   {esc} Properties` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` |  |  | `{r} Again  {up}/{down} {pgUp}/{pgDn} Scroll  {esc} Properties` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` |  |  | `{r} Again  {up}/{down} Scroll  {esc} Properties` |

#### FileCat.Terminal — Recovery

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | hint | fit | `{up}/{down} {pgUp}/{pgDn} Choose  {enter} Inspect  {r} Rescan  {esc} Panels` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` |  |  | `{up}/{down} Choose  {enter} Inspect  {r} Rescan  {esc} Panels` |

#### FileCat.Terminal — Session

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | status | safety | This cannot be undone: type {word}, then press {enter}. |
| `Terminal.Session.TypeWord` | label | safety | Type {word} \> |
| `Terminal.Session.Delete` | typedWord | safety | delete |
| `Terminal.Session.Replace` | typedWord | safety | replace |
| `Terminal.Session.Discard` | typedWord | safety | discard |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | hint | fit | `Type Filter   {enter} Run selected   {up}/{down} Choose   {pgUp}/{pgDn} Scroll   {esc} Panels` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` |  |  | `{enter} Run  {up}/{down} Choose  {pgUp}/{pgDn} Scroll  {esc} Panels` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` |  |  | `{enter} Run  {up}/{down} Choose  {esc} Panels` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | hint | fit | `{up}/{down} Preview  {enter} Keep and save  {esc} Cancel` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` |  |  | `{up}/{down} Preview  {enter} Save  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | hint | fit | `{h} Extra data   {m} Mode   {l} ACLs   {r} Read again   {up}/{down} Scroll   {esc} Panels` |
| `Terminal.Session.HExtraDataMModeL@2` |  |  | `{h} Extra  {m} Mode  {l} ACL  {r} Again  {up}/{down} Scroll  {esc} Panels` |

#### FileCat.Terminal — Viewers

| ID | Role | Flags | English text |
|---|---|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | hint | fit | `{up}/{down}/{n}/{shiftN} Run  {pgUp}/{pgDn} Lines  {tab} Text/Hex  {p} Paths  {esc} Back` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` |  |  | `{up}/{down} Run  {pgUp}/{pgDn} Lines  {tab} Text/Hex  {p} Paths  {esc} Back` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` |  |  | `{up}/{down} Run  {pgUp}/{pgDn} Lines  {tab} Mode  {p} Paths  {esc} Back` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` |  |  | `{up}/{down} Run  {tab} Mode  {p} Paths  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | hint | fit | `{tab} Mode  {c} Tabs  {p} Paths  {esc} Back` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` |  |  | `{tab} Mode  {p} Paths  {esc} Back` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` |  |  | `{tab} Mode  {p} Paths  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | hint | fit, safety | `{f} Finish save  {b} Roll back bytes  {esc} Leave and retain journal` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` |  |  | `{f} Finish  {b} Roll back  {esc} Leave with journal` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | hint | fit | `Arrows/HJKL Move  {pgUp}/{pgDn} Page  {g} Go to  {e} Edit  {u} Undo  {y} Redo` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` |  |  | `Arrows Move  {pgUp}/{pgDn} Page  {g} Go to  {e} Edit  {u} Undo  {y} Redo` |

### 2. Spanish (es)

Plural categories of the language: `#one`, `#many`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} archivo |
| `App.Counts.CountFiles#many` | {count} archivos |
| `App.Counts.CountFiles#other` | {count} archivos |
| `App.Counts.CountFolders#one` | {count} carpeta |
| `App.Counts.CountFolders#many` | {count} carpetas |
| `App.Counts.CountFolders#other` | {count} carpetas |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Archivos |
| `App.Find.Find` | \_Buscar |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Archivo |
| `App.MainMenuModel.Mark` | \_Marcar |
| `App.MainMenuModel.Navigate` | \_Navegar |
| `App.MainMenuModel.Commands` | \_Comandos |
| `App.MainMenuModel.Panels` | \_Paneles |
| `App.MainMenuModel.View` | \_Vista |
| `App.MainMenuModel.Tools` | \_Herramientas |
| `App.MainMenuModel.Help` | Ay\_uda |
| `App.MainMenuModel.Archives` | \_Archivos comprimidos |
| `App.MainMenuModel.Inspect` | \_Inspeccionar |
| `App.MainMenuModel.WorkingSets` | \_Conjuntos de trabajo |
| `App.MainMenuModel.Registry` | \_Registro |
| `App.MainMenuModel.Arrange` | \_Organizar |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Al panel {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Al panel {number}: {path} |
| `App.MainWindow.CurrentDestination` | El destino actual. |
| `App.MainWindow.BackHistory` | Historial hacia atrás |
| `App.MainWindow.ForwardHistory` | Historial hacia adelante |
| `App.MainWindow.FocusReturnedItem` | El foco volvió a {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Se detiene en el siguiente paso seguro; los pasos completados se conservan |
| `App.OperationCenter.Preparing[preparing]` | Preparando |
| `App.OperationCenter.Preparing[readingArchive]` | Leyendo el archivo comprimido |
| `App.OperationCenter.Preparing[rebuilding]` | Reconstruyendo |
| `App.OperationCenter.Preparing[checking]` | Comprobando |
| `App.OperationCenter.Preparing[saving]` | Guardando |
| `App.OperationCenter.Preparing[finishingSafely]` | Finalizando de forma segura |
| `App.OperationCenter.DoneTotalItems#one` | {done} de {total} elemento |
| `App.OperationCenter.DoneTotalItems#many` | {done} de {total} elementos |
| `App.OperationCenter.DoneTotalItems#other` | {done} de {total} elementos |
| `App.OperationCenter.EstimatingTimeLeft` | estimando el tiempo restante… |
| `App.OperationCenter.CountNotProcessed#one` | {count} sin procesar |
| `App.OperationCenter.CountNotProcessed#many` | {count} sin procesar |
| `App.OperationCenter.CountNotProcessed#other` | {count} sin procesar |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Moviendo a la Papelera de reciclaje |
| `App.OperationCenter.MovingRecycleBin[trash]` | Moviendo a la Papelera |
| `App.OperationCenter.VerifyingPercent` | verificando, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | El estado de la recuperación está disponible cuando se inicia una acción. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | El estado de la acción de recuperación no está disponible. Revisa la operación y el diario. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | Un problema nuevo; {total} en total. Último: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} problemas nuevos; {total} en total. Último: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} problemas nuevos; {total} en total. Último: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Los detalles más recientes superan el límite de retención; consulta el recuento de problemas. |
| `App.OperationCenter.IssueDetailsUnavailable` | Los detalles del problema no están disponibles. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Copiar |
| `App.OperationDialogs.Copy[move]` | Mover |
| `App.OperationDialogs.Copy2[copy]` | Copiar |
| `App.OperationDialogs.Copy2[move]` | Mover |
| `App.OperationDialogs.CopyNameSize[copy]` | Copiar “{name}” ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Mover “{name}” ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Copiar {count} elemento |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Copiar {count} elementos |
| `App.OperationDialogs.CopyCountItems[copy]#other` | Copiar {count} elementos |
| `App.OperationDialogs.CopyCountItems[move]#one` | Mover {count} elemento |
| `App.OperationDialogs.CopyCountItems[move]#many` | Mover {count} elementos |
| `App.OperationDialogs.CopyCountItems[move]#other` | Mover {count} elementos |
| `App.OperationDialogs.To` | Destino: |
| `App.OperationDialogs.PanelNumber` | Destino (panel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | No hay panel de destino. Escribe la carpeta a la que copiar. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | No hay panel de destino. Escribe la carpeta a la que mover. |
| `App.OperationDialogs.EnterDestinationFolder` | Escribe una carpeta de destino. |
| `App.OperationDialogs.Destination` | Destino |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Este archivo .cab está firmado digitalmente. El cambio quita su firma digital; el trabajo pide confirmarlo antes de reconstruir el archivo .cab. |
| `App.OperationDialogs.AskEachTime` | Preguntar cada vez |
| `App.OperationDialogs.SkipExisting` | Omitir los existentes |
| `App.OperationDialogs.Replace` | Reemplazar |
| `App.OperationDialogs.ReplaceIfNewer` | Reemplazar si es más reciente |
| `App.OperationDialogs.KeepBothRenameCopy` | Conservar ambos: cambiar el nombre de la copia |
| `App.OperationDialogs.SizeMetadataFast` | Tamaño y metadatos (rápida) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | todos los archivos (máscara, p. ej. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | sin límite |
| `App.OperationDialogs.IfItemAlreadyExists` | Si un elemento ya existe: |
| `App.OperationDialogs.Verification` | Verificación: |
| `App.OperationDialogs.SpeedLimitMBS` | Límite de velocidad (MB/s): |
| `App.OperationDialogs.Options` | Opciones |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Incluir {count} elemento marcado que el filtro oculta |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Incluir {count} elementos marcados que el filtro oculta |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | Incluir {count} elementos marcados que el filtro oculta |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} inicia ahora · Poner en cola espera a otras operaciones de la misma unidad · el destino queda fijo una vez iniciada la operación |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Otra aplicación puede cambiar este archivo remoto después de la comprobación final de FileCat. Si eliges Reemplazar, ese cambio más reciente podría perderse. Elige Conservar ambos: cambiar el nombre de la copia para conservar este destino. |
| `App.OperationDialogs.Cancel` | Cancelar |
| `App.OperationDialogs.Queue` | Poner en cola |
| `App.OperationDialogs.CheckingDestination` | Comprobando el destino… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | ¿Eliminar “{name}” permanentemente? Esta acción no se puede deshacer. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | ¿Mover “{name}” a la Papelera de reciclaje? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | ¿Mover “{name}” a la Papelera? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Estos son los elementos originales en sus ubicaciones, no solo entradas del conjunto de resultados. Para quitarlos solo del conjunto, usa “Quitar del conjunto de resultados”. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Eliminar también {count} elemento marcado que el filtro oculta actualmente |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Eliminar también {count} elementos marcados que el filtro oculta actualmente |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Eliminar también {count} elementos marcados que el filtro oculta actualmente |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} elemento no puede ir a la Papelera de reciclaje: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | {count} elementos no pueden ir a la Papelera de reciclaje: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} elementos no pueden ir a la Papelera de reciclaje: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} elemento no puede ir a la Papelera: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | {count} elementos no pueden ir a la Papelera: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} elementos no pueden ir a la Papelera: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Dejar esos elementos intactos |
| `App.OperationDialogs.DeletePermanently` | Eliminar permanentemente |
| `App.OperationDialogs.DeletePermanently2` | Eliminar permanentemente |
| `App.OperationDialogs.Delete` | Eliminar |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Ya existe “{name}” en {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | El elemento existente se conservará en esta carpeta como “{name}”. |
| `App.OperationDialogs.Replace2` | Reemplazar |
| `App.OperationDialogs.ShowSpeedHistory` | Mostrar historial de velocidad |
| `App.OperationDialogs.HideSpeedHistory` | Ocultar historial de velocidad |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Este elemento no se puede mover a la papelera. |
| `App.Operations.TheseItemsCannotRecycled#many` | Estos elementos no se pueden mover a la papelera. |
| `App.Operations.TheseItemsCannotRecycled#other` | Estos elementos no se pueden mover a la papelera. |
| `App.Operations.DeleteSummaryPermanently` | ¿Eliminar {summary} permanentemente? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | La unidad {device} no responde. Las demás unidades siguen funcionando; las operaciones de esta unidad continuarán cuando vuelva a responder. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | Se excluye {count} elemento marcado que está oculto en este panel. Borra la búsqueda rápida para incluirlo. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | Se excluyen {count} elementos marcados que están ocultos en este panel. Borra la búsqueda rápida para incluirlos. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | Se excluyen {count} elementos marcados que están ocultos en este panel. Borra la búsqueda rápida para incluirlos. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | Se quitó {count} elemento del conjunto de resultados. No se eliminó nada. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | Se quitaron {count} elementos del conjunto de resultados. No se eliminó nada. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | Se quitaron {count} elementos del conjunto de resultados. No se eliminó nada. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | Se copió {count} ruta UNC al Portapapeles. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | Se copiaron {count} rutas UNC al Portapapeles. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | Se copiaron {count} rutas UNC al Portapapeles. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat está ejecutando {count} operación de archivos; cerrar sesión la interrumpe y FileCat la revisa en el próximo inicio. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | FileCat está ejecutando {count} operaciones de archivos; cerrar sesión las interrumpe y FileCat las revisa en el próximo inicio. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat está ejecutando {count} operaciones de archivos; cerrar sesión las interrumpe y FileCat las revisa en el próximo inicio. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} editor hexadecimal tiene cambios sin guardar. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | {count} editores hexadecimales tienen cambios sin guardar. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} editores hexadecimales tienen cambios sin guardar. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: error; {summary} ({operations} muestra los detalles) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Comprobando {count} elemento para la Papelera de reciclaje… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | Comprobando {count} elementos para la Papelera de reciclaje… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | Comprobando {count} elementos para la Papelera de reciclaje… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Comprobando {count} elemento para la Papelera… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | Comprobando {count} elementos para la Papelera… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | Comprobando {count} elementos para la Papelera… |
| `App.Operations.DriveLetter` | Unidad {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | tiempo restante: {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Informe de espacio en disco de FileCat |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Vista filtrada capturada |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Filas seleccionadas capturadas |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Resultado completo sin filtrar |
| `Core.Analysis.CapturedScope` | Ámbito capturado |
| `Core.Analysis.ObservedUTC` | Observado (UTC) |
| `Core.Analysis.MetricMetric` | Métrica: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Tamaño de archivo |
| `Core.Analysis.FileSize[uniqueFileSize]` | Tamaño de archivos únicos |
| `Core.Analysis.FileSize[onDisk]` | En disco (informado) |
| `Core.Analysis.FileSize[files]` | Archivos |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Bytes lógicos por cada ruta de archivo observada; los alias pueden contarse varias veces. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | La identidad de archivo verificada se cuenta una vez dentro del ámbito; la identidad no verificada se indica por separado. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Asignación informada por el proveedor sobre bases compatibles; no es espacio exclusivo ni espacio recuperable garantizado. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Rutas de archivo observadas; la cobertura desconocida del espacio de nombres se indica por separado. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Recorrido completo según la directiva capturada |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | OBSERVACIONES PARCIALES: no es un inventario completo |
| `Core.Analysis.Freshness` | Actualidad |
| `Core.Analysis.Observed[observed]` | Observado |
| `Core.Analysis.Observed[possiblyStale]` | Posiblemente obsoleto |
| `Core.Analysis.Observed[sourceUnavailable]` | Origen no disponible |
| `Core.Analysis.Observed[identityMismatch]` | Discrepancia de identidad |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Se omitieron nombres, localizadores e identificadores de origen. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Se incluyen ubicaciones mostradas confidenciales; las identidades y los nombres sin procesar solo están disponibles en un inventario .fcdsa completo. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Incluye observaciones obtenidas con privilegios. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Los totales acumulados de las carpetas se superponen: no se deben sumar las filas principales y secundarias. Las asignaciones compartidas y los cargos en otros lugares no son espacio recuperable exclusivo. Las mediciones desconocidas no son cero. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | El resumen describe el ámbito de origen capturado; las filas seleccionadas no se suman entre sí. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | El texto mostrado usa secuencias de escape y puede estar abreviado. Los informes contienen observaciones, no una procedencia autenticada ni permiso para acceder a los orígenes registrados. |
| `Core.Analysis.CapturedReportRowsCount` | Filas del informe capturadas: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Conclusiones: no se capturaron resultados de conclusiones independientes para este informe. |
| `Core.Analysis.CapturedItems` | Elementos capturados |
| `Core.Analysis.Item` | Elemento |
| `Core.Analysis.DisplayedLocation` | Ubicación mostrada |
| `Core.Analysis.MissingStates` | Estados de ausencia |
| `Core.Analysis.Caveats` | Salvedades |
| `Core.Analysis.ItemNumber` | Elemento {number} |
| `Core.Analysis.NotCounted` | No se cuenta |
| `Core.Analysis.NotMeasured` | No se mide |
| `Core.Analysis.NamespaceIncomplete` | Espacio de nombres incompleto |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Queda evidencia sin medir; los valores conocidos son subtotales. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | El informe capturado supera sus límites de formato o de detalle. Elige menos filas del informe legible por personas o una exportación CSV completa. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Este archivo .cab es una parte de un conjunto de archivos .cab. FileCat lee un conjunto completo, pero no cambia sus partes. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Un archivo .cab puede contener como máximo {limit} archivos. Con este cambio habría {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | Archivos de “{name}” que superaron la prueba: {passed} de {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | Archivos de “{name}” que superaron la prueba: {passed} de {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | Archivos de “{name}” que superaron la prueba: {passed} de {total}. |
| `Core.Cab.CountMoreLinesNotShown#one` | No se muestra {count} línea más. |
| `Core.Cab.CountMoreLinesNotShown#many` | No se muestran {count} líneas más. |
| `Core.Cab.CountMoreLinesNotShown#other` | No se muestran {count} líneas más. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Este archivo .cab está firmado digitalmente. Confirma la pérdida de su firma digital antes de que se modifique. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Enumera lo que registra el diario de cambios de la unidad, empezando por lo más reciente: cada elemento que se creó, se modificó, cambió de nombre o se eliminó, cuándo y en qué carpeta. {enter} va a un elemento y {view} muestra la entrada completa. Requiere derechos de administrador (NTFS y ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Elige una unidad o una imagen de disco: sus archivos eliminados se abren en una pestaña nueva, para copiarlos ({copy}) a otra unidad. |
| `Core.CommandDescriptions.ChooseTarget` | Adónde copian y mueven {copy} y {move} cuando hay tres o más paneles; “Establecer como destino” en el encabezado de un panel hace lo mismo. |
| `Core.CommandDescriptions.Parent` | Sube a la carpeta que contiene esta ({backspace} también). |
| `Core.CommandDescriptions.Copy` | Copia los elementos marcados (o el que está bajo el cursor) a la carpeta del panel de destino o a un lugar que elijas. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Mueve los elementos marcados (o el que está bajo el cursor) a la Papelera de reciclaje; {permanent} los elimina permanentemente. |
| `Core.CommandDescriptions.Delete[trash]` | Mueve los elementos marcados (o el que está bajo el cursor) a la Papelera; {permanent} los elimina permanentemente. |
| `Core.CommandDescriptions.HiddenData` | Enumera los nombres, las categorías y las longitudes disponibles de los datos complementarios. {view} lee un valor seleccionado, {copy} exporta una selección permitida y {delete} solicita la eliminación. El inventario de atributos extendidos de Windows requiere aprobación explícita. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Muestra u oculta los botones situados sobre cada panel que abren con un clic una unidad, Este equipo, una carpeta especial, un marcador o un servidor guardado: todo lo que ofrecen {locationMenuSource} y {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Explora los comandos y sus teclas actuales; presiona {f2} en una fila seleccionada para asignar una tecla. |
| `Core.CommandDescriptions.CountFolderSizes` | Calcula en segundo plano los tamaños de las carpetas marcadas (o de la carpeta bajo el cursor); la línea de estado los suma. {esc} lo detiene. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Ver |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Editar |
| `Core.CommandKeyBar.EditNew` | Nuevo arch. |
| `Core.CommandKeyBar.Copy` | Copiar |
| `Core.CommandKeyBar.Move` | Mover |
| `Core.CommandKeyBar.MakeDirectory` | Nueva carp. |
| `Core.CommandKeyBar.Delete` | Eliminar |
| `Core.CommandKeyBar.DeletePermanent` | ¡Eliminar! |
| `Core.CommandKeyBar.Exit` | Salir |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;administrador;elevar;elevación;UAC;control de cuentas de usuario;ejecutar como;privilegios |
| `Core.CommandKeywords.FindDeleted` | recuperar;recuperación;restaurar eliminados;archivos perdidos;archivos eliminados;archivos borrados;buscar archivos eliminados;imagen de disco;analizar unidad;undelete |
| `Core.CommandKeywords.Settings` | opciones;preferencias;ajustes;configurar;personalizar;columnas;settings |
| `Core.CommandKeywords.Pack` | zip;cab;comprimir;empaquetar;crear archivo comprimido |
| `Core.CommandKeywords.Delete` | borrar;quitar;suprimir;papelera;papelera de reciclaje;basurero |
| `Core.CommandKeywords.DeletePermanent` | borrar permanentemente;quitar permanentemente;borrar definitivamente;eliminar definitivamente;sin papelera |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Ver |
| `Core.CommandTitles.ViewAlternate` | Ver en hexadecimal / visor alternativo |
| `Core.CommandTitles.Edit` | Editar |
| `Core.CommandTitles.EditNew` | Editar archivo nuevo… |
| `Core.CommandTitles.Copy` | Copiar… |
| `Core.CommandTitles.Duplicate` | Duplicar aquí… |
| `Core.CommandTitles.Move` | Mover / cambiar nombre… |
| `Core.CommandTitles.Rename` | Cambiar nombre en la lista |
| `Core.CommandTitles.MakeDirectory` | Crear carpeta… |
| `Core.CommandTitles.Delete` | Eliminar… |
| `Core.CommandTitles.DeletePermanent` | Eliminar permanentemente… |
| `Core.CommandTitles.Open` | Abrir |
| `Core.CommandTitles.Properties` | Propiedades |
| `Core.CommandTitles.PermissionsOwnership` | Permisos y propietario… |
| `Core.CommandTitles.HiddenData[windows]` | Secuencias y atributos |
| `Core.CommandTitles.HiddenData[macOS]` | Atributos extendidos y bifurcación de recursos |
| `Core.CommandTitles.HiddenData[linux]` | Atributos extendidos |
| `Core.CommandTitles.FileRecord` | Detalles del sistema de archivos… |
| `Core.CommandTitles.Reveal[windows]` | Mostrar en el Explorador de archivos |
| `Core.CommandTitles.Reveal[macOS]` | Mostrar en el gestor de archivos |
| `Core.CommandTitles.Reveal[linux]` | Mostrar en el gestor de archivos |
| `Core.CommandTitles.Checksum` | Calcular sumas de comprobación… |
| `Core.CommandTitles.Pack` | Comprimir en archivo comprimido… |
| `Core.CommandTitles.Unpack` | Extraer… |
| `Core.CommandTitles.TestArchive` | Comprobar integridad del archivo comprimido |
| `Core.CommandTitles.Undo` | Deshacer la última operación… |
| `Core.CommandTitles.StorageAttributes` | Compresión NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Hacer copia de seguridad de la clave EFS… |
| `Core.CommandTitles.BulkRename` | Cambiar nombre por lotes… |
| `Core.CommandTitles.RemoveFromSet` | Quitar del conjunto (conserva los elementos) |
| `Core.CommandTitles.DiskSpace` | Uso del disco… |
| `Core.CommandTitles.FindDeleted` | Recuperar archivos eliminados… |
| `Core.CommandTitles.OpenAdministratorWindow` | Abrir FileCat como administrador… |
| `Core.CommandTitles.Exit` | Salir |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} advertencia |
| `Core.Counts.CountWarnings#many` | {count} advertencias |
| `Core.Counts.CountWarnings#other` | {count} advertencias |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Imagen |
| `Core.Inspect.Format` | Formato |
| `Core.Inspect.Dimensions` | Dimensiones |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} píxeles |
| `Core.Inspect.Pixels` | Píxeles |
| `Core.Inspect.CountPixels#one` | {count} píxel |
| `Core.Inspect.CountPixels#many` | {count} píxeles |
| `Core.Inspect.CountPixels#other` | {count} píxeles |
| `Core.Inspect.ValueMegapixels` | {value} MP |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | No se pueden leer las dimensiones desde el encabezado. |
| `Core.Inspect.Color` | Color |
| `Core.Inspect.Grayscale` | escala de grises |
| `Core.Inspect.GrayscaleWithAlpha` | escala de grises con alfa |
| `Core.Inspect.RGBWithAlpha` | RGB con alfa |
| `Core.Inspect.Interlaced` | Entrelazado |
| `Core.Inspect.YesAdam7` | sí (Adam7) |
| `Core.Inspect.No` | no |
| `Core.Inspect.Animation` | Animación |
| `Core.Inspect.CountFramesAPNG#one` | {count} fotograma (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} fotogramas (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} fotogramas (APNG) |
| `Core.Inspect.ColorProfile` | Perfil de color |
| `Core.Inspect.EmbeddedICCProfileName` | perfil ICC incrustado “{name}” |
| `Core.Inspect.EmbeddedICCProfile` | perfil ICC incrustado |
| `Core.Inspect.Resolution` | Resolución |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} ppp |
| `Core.Inspect.Encoding` | Codificación |
| `Core.Inspect.Baseline` | línea de base |
| `Core.Inspect.Lossless` | sin pérdida |
| `Core.Inspect.Orientation` | Orientación |
| `Core.Inspect.Normal` | normal |
| `Core.Inspect.MirroredHorizontally` | reflejo horizontal |
| `Core.Inspect.Rotated90Clockwise` | rotación de 90° en sentido horario |
| `Core.Inspect.EXIFBlockCouldNotRead` | No se puede leer el bloque EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Copiar “{name}” a {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Copiar {count} elemento a {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Copiar {count} elementos a {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | Copiar {count} elementos a {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Mover “{name}” a la Papelera de reciclaje |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Mover “{name}” a la Papelera |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Mover {count} elemento a la Papelera de reciclaje |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Mover {count} elementos a la Papelera de reciclaje |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | Mover {count} elementos a la Papelera de reciclaje |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Mover {count} elemento a la Papelera |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Mover {count} elementos a la Papelera |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | Mover {count} elementos a la Papelera |
| `Core.JobTitles.DeleteNamePermanently` | Eliminar “{name}” permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Eliminar {count} elemento permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Eliminar {count} elementos permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | Eliminar {count} elementos permanentemente |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Otro programa u otra ventana está usando el elemento (por ejemplo, un visor o un editor abiertos, o un análisis antivirus). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Acceso denegado. Si el destino es una carpeta protegida, es posible que la característica Acceso controlado a carpetas de Windows esté bloqueando FileCat. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | El proveedor de almacenamiento en la nube (por ejemplo, OneDrive) no está disponible, por lo que este archivo solo en línea no se puede leer. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | El archivo está cifrado (EFS) y el destino no puede mantenerlo cifrado. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | No se eliminó: esta ubicación no tiene Papelera de reciclaje (recursos compartidos de red y la mayoría de las unidades extraíbles). No se cambió nada. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | No se eliminó: esta ubicación no tiene una Papelera utilizable (algunas ubicaciones de red y extraíbles no tienen ninguna). No se cambió nada. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Se restauró “{path}” desde la Papelera de reciclaje. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Se restauró “{path}” desde la Papelera. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | El elemento se movió a la Papelera de reciclaje, pero su ubicación allí es desconocida. Revísalo en la Papelera de reciclaje. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | El elemento se movió a la Papelera, pero su ubicación allí es desconocida. Revísalo en la Papelera. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} y {b} |
| `Core.Lists.ListAndEnd` | {a} y {b} |
| `Core.Lists.AndCountMore#one` | y {count} más |
| `Core.Lists.AndCountMore#many` | y {count} más |
| `Core.Lists.AndCountMore#other` | y {count} más |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Planificando |
| `Core.Names.JobStateName[queued]` | En cola |
| `Core.Names.JobStateName[running]` | En ejecución |
| `Core.Names.JobStateName[awaitingDecision]` | Esperando tu decisión |
| `Core.Names.JobStateName[pausing]` | Pausando |
| `Core.Names.JobStateName[paused]` | En pausa |
| `Core.Names.JobStateName[stopping]` | Deteniendo |
| `Core.Names.JobStateName[canceled]` | Cancelada |
| `Core.Names.JobStateName[interrupted]` | Interrumpida |
| `Core.Names.JobStateName[reconciliation]` | Conciliación |
| `Core.Names.JobStateName[completed]` | Completada |
| `Core.Names.JobStateName[completedWithIssues]` | Completada con problemas |
| `Core.Names.JobStateName[failed]` | Error |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} byte |
| `Core.Units.Bytes#many` | {count} bytes |
| `Core.Units.Bytes#other` | {count} bytes |
| `Core.Units.UnknownSize` | tamaño desconocido |
| `Core.Units.RateBelowOne` | \<1 byte/s |
| `Core.Units.RateBytes` | {value} bytes/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} segundo |
| `Core.Units.Seconds#many` | {count} segundos |
| `Core.Units.Seconds#other` | {count} segundos |
| `Core.Units.TimeAFewSeconds` | unos segundos |
| `Core.Units.TimeAbout` | aproximadamente {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat: ventana de administrador |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | FileCat no pudo limitar las ubicaciones desde las que su iniciador de administrador carga código. No se inició nada. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | El iniciador de administrador de FileCat no pudo encontrar su propia carpeta. No se inició nada. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | El iniciador de administrador de FileCat no pudo quitar de su entorno la configuración del runtime de .NET. No se inició nada. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | FileCat no pudo iniciar {path} como administrador (error de Windows {code}). Si falta el archivo, reinstala FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | El iniciador de administrador de FileCat no pudo iniciar FileCat. No se ejecutó nada. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Crear un acceso directo en el escritorio |
| `Setup.Desktop.Shortcuts` | Accesos directos: |
| `Setup.Desktop.StartFileCat` | Iniciar FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | El programa de instalación de FileCat para ARM64 requiere Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | El programa de instalación de FileCat requiere Windows 10, versión 1607 o posterior, o Windows Server 2016 o posterior. |
| `Setup.Desktop.ClosingFileCat` | Cerrando FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat sigue en ejecución |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Es posible que esté preguntando sobre operaciones en ejecución o cambios sin guardar. Responde en FileCat y luego elige Volver a comprobar. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Finalizar FileCat detiene de inmediato sus operaciones en ejecución, y los cambios sin guardar se pierden. |
| `Setup.Desktop.CheckAgain` | Volver a comprobar |
| `Setup.Desktop.EndFileCat` | Finalizar FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Agregar filecat-tui a {variable} para las nuevas sesiones de terminal |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Elige una carpeta de instalación local sin vínculos ni puntos de unión. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Cierra la versión instalada de FileCat Terminal y su proceso auxiliar de archivos comprimidos, y luego reintenta la instalación. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Gestor de archivos |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Gestor de archivos multipanel con visores y recuperación integrados |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Editar/Revisar confirmación   {f4} Editor   {f5} Guardar copia   {f8} Descartar   {esc} Mantener edición` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Revis.  {f4} Ed.  {f5} Copia  {f8} Descartar  {esc} Mantener` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Desbloquear   {backspace} Borrar   {ctrlU} Vaciar   {esc} Mantener edición` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Abrir  {backspace} Borrar  {ctrlU} Vaciar  {esc} Mantener` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Comprimir  {f2} Formato  {f3} Rutas  {pgUp}/{pgDn} Detalle  {ctrlU} Vaciar  {esc} Cancelar` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Comprimir  {f2} Formato  {f3} Rutas  {esc} Cancelar` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Marcas ocultas   {pgUp}/{pgDn} Raíces   Escribe {word}, luego {enter}   {esc} Mantener archivo comprimido sin cambios` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Marcas ocultas   Escribe {word}, luego {enter}   {esc} Mantener archivo comprimido sin cambios` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Ocultas  Escribe {word}, luego {enter}  {esc} Mantener` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Aplicar filtro   {up}/{down} Historial   {ctrlU} Vaciar campo   {esc} Cancelar` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Aplicar  {up}/{down} Historial  {ctrlU} Vaciar  {esc} Cancelar` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Quedarse aquí   {ctrlU} Vaciar   {esc} Volver adonde estaba` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Quedarse  {ctrlU} Vaciar  {esc} Volver` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {tab} Panel  {f1} Ayuda  {f10} Salir` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {tab} Panel  {f10} Salir` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {f10} Salir` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Abrir  {backspace} Subir  {f10} Salir` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Secciones  {up}/{down} Filas  {pgUp}/{pgDn} Páginas  {slash} Buscar  {question} Hacia atrás  {n}/{shiftN} Coincidencias  {k} Teclas  {t} Tema  {esc} Atrás` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Secciones  {pgUp}/{pgDn} Páginas  {slash}{question} Buscar  {n}/{shiftN}  {k} Teclas  {t} Tema  {esc} Atrás` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Secciones  {slash}{question} Buscar  {k} Teclas  {t} Tema  {esc} Atrás` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Secciones  {slash}{question} Buscar  {k} Teclas  {esc} Atrás` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Desplazar  {home}/{end}  {slash} Buscar  {n}/{shiftN} Coincidencias  {colon} Ir a` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Buscar  {n}/{shiftN} Coincidencias  {colon} Ir a` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Buscar  {n}/{shiftN} Coincidencias  {colon} Ir` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Buscar  {n}/{shiftN} Coincidencias` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Buscar` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Trabajo  {c} Revisar limpieza exacta del archivo comprimido  {pgUp}/{pgDn} Evidencia  {esc} Atrás` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Trabajo  {c} Revisar limpieza  {pgUp}/{pgDn} Evidencia  {esc} Atrás` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Trabajo  {c} Limpieza  {pgUp}/{pgDn} Evidencia  {esc} Atrás` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Trabajo  {up}/{down} Origen  {r} Inspeccionar actual  {pgUp}/{pgDn} Detalles  {esc} Atrás` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Trabajo  {up}/{down} Origen  {r} Inspeccionar  {pgUp}/{pgDn} Detalles  {esc} Atrás` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Trabajo  {up}/{down} Origen  {r} Inspeccionar  {esc} Atrás` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Escribe {word}, luego {enter}   {pgUp}/{pgDn} Desplazar   {esc} Mantenerlo` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Escribe {word}, luego {enter}   {esc} Mantenerlo` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | filecat-tui requiere una sesión de terminal interactiva. Para SSH, asigna un PTY con {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: la variable {variable} no está establecida en un tipo de terminal utilizable; establécela para tu terminal (por ejemplo, {example}) y vuelve a iniciarlo. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: {elevated} inicia con los valores predeterminados y rechaza {profile}, {data}, {choosedir} y {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: otra sesión de FileCat está cambiando archivos de esta cuenta; esperando hasta {wait} ({ctrlC} cancela). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | En los paneles, {f1} enumera todas las teclas y {f10} sale. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Ir  1-9 Ir  {a} Agregar esta carpeta  {d} Quitar  {esc} Atrás` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Ir  {a} Agregar  {d} Quitar  {esc} Atrás` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Crear en el dispositivo   {ctrlU} Vaciar   {esc} Cancelar` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Crear   {esc} Cancelar` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Eliminar permanentemente  {f3} Ruta completa  {esc} Cancelar` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Eliminar  {f3} Ruta  {esc} Cancelar` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | ELIMINAR PERMANENTEMENTE |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | MOVER A LA PAPELERA DE RECICLAJE |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | MOVER A LA PAPELERA |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Escribe {word} y presiona {enter} para eliminar permanentemente. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Se elimina exactamente lo revisado; no queda copia. Los vínculos se eliminan como vínculos, sin seguirlos. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | No queda copia. Los vínculos se eliminan sin seguirlos. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Va a la Papelera de reciclaje en su propio sistema de archivos. No se elimina nada. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Va a la Papelera de reciclaje; no se elimina nada. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Va a la Papelera en su propio sistema de archivos. No se elimina nada. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Va a la Papelera; no se elimina nada. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Hasta ahora se contó {count} elemento dentro; leyendo |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | Hasta ahora se contaron {count} elementos dentro; leyendo |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | Hasta ahora se contaron {count} elementos dentro; leyendo |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Desde esta revisión cambió la carpeta o la selección: {esc}, luego {review} vuelve a revisar. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Eliminar permanentemente   {f4} Marcas ocultas   {up}/{down} {pgUp}/{pgDn} Desplazar   {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Eliminar permanentemente  {f4} Marcas ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Eliminar permanentemente  {f4} Ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Eliminar  {f4} Ocultas  {up}/{down} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Mover a la Papelera de reciclaje   {f4} Marcas ocultas   {up}/{down} {pgUp}/{pgDn} Desplazar   {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Mover a la Papelera de reciclaje  {f4} Ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Papelera  {f4} Ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Papelera  {f4} Ocultas  {up}/{down} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Mover a la Papelera   {f4} Marcas ocultas   {up}/{down} {pgUp}/{pgDn} Desplazar   {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Mover a la Papelera  {f4} Ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Papelera  {f4} Ocultas  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Papelera  {f4} Ocultas  {up}/{down} Desplazar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Cambiar nombre  {up}/{down}/{tab} Campo  {space} Alternar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Cambiar nombre  {tab} Campo  {space} Alternar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Cambiar nombre  {tab} Campo  {esc} Cancelar` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Todos los tipos o SHA-256  {up}/{down} Elegir  {f5} Copiar hash  {ctrlU} Vaciar  {esc} Atrás` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hashes  {up}/{down} Elegir  {f5} Copiar hash  {ctrlU} Vaciar  {esc} Atrás` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hashes  {up}/{down} Elegir  {f5} Copiar  {esc} Atrás` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hashes  {f5} Copiar  {esc} Atrás` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Crear  {f2} Tipo  {f3} Relativo  {pgUp}/{pgDn} Lista  {esc} Cancelar` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Crear  {f2} Tipo  {f3} Relativo  {esc} Cancelar` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Crear  {f2} Tipo  {esc} Cancelar` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Leer de nuevo   {up}/{down} y {pgUp}/{pgDn} Desplazar   {esc} Propiedades` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Releer  {up}/{down} {pgUp}/{pgDn} Desplazar  {esc} Propiedades` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Releer  {up}/{down} Desplazar  {esc} Propiedades` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Elegir  {enter} Inspeccionar  {r} Reanalizar  {esc} Paneles` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Elegir  {enter} Inspeccionar  {r} Reanalizar  {esc} Paneles` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Esta acción no se puede deshacer: escribe {word} y presiona {enter}. |
| `Terminal.Session.TypeWord` | Escribe {word} \> |
| `Terminal.Session.Delete` | eliminar |
| `Terminal.Session.Replace` | reemplazar |
| `Terminal.Session.Discard` | descartar |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Escribir Filtrar   {enter} Ejecutar seleccionado   {up}/{down} Elegir   {pgUp}/{pgDn} Desplazar   {esc} Paneles` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Ejecutar  {up}/{down} Elegir  {pgUp}/{pgDn} Desplazar  {esc} Paneles` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Ejecutar  {up}/{down} Elegir  {esc} Paneles` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Vista previa  {enter} Mantener y guardar  {esc} Cancelar` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Vista previa  {enter} Guardar  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Datos extra   {m} Modo   {l} ACL   {r} Leer de nuevo   {up}/{down} Desplazar   {esc} Paneles` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Extra  {m} Modo  {l} ACL  {r} Releer  {up}/{down} Desplaz.  {esc} Paneles` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Tramo  {pgUp}/{pgDn} Líneas  {tab} Texto/Hex  {p} Rutas  {esc} Atrás` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Tramo  {pgUp}/{pgDn} Líneas  {tab} Texto/Hex  {p} Rutas  {esc} Atrás` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Tramo  {pgUp}/{pgDn} Líneas  {tab} Modo  {p} Rutas  {esc} Atrás` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Tramo  {tab} Modo  {p} Rutas  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Modo  {c} Tabulaciones  {p} Rutas  {esc} Atrás` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Modo  {p} Rutas  {esc} Atrás` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Modo  {p} Rutas  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Finalizar guardado  {b} Revertir bytes  {esc} Salir y conservar diario` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Finalizar  {b} Revertir  {esc} Salir y conservar diario` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Flechas/HJKL Mover  {pgUp}/{pgDn} Página  {g} Ir a  {e} Editar  {u} Deshacer  {y} Rehacer` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Flechas Mover  {pgUp}/{pgDn} Página  {g} Ir a  {e} Editar  {u} Deshacer  {y} Rehacer` |

### 3. Portuguese (Brazil) (pt-BR)

Plural categories of the language: `#one`, `#many`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} arquivo |
| `App.Counts.CountFiles#many` | {count} arquivos |
| `App.Counts.CountFiles#other` | {count} arquivos |
| `App.Counts.CountFolders#one` | {count} pasta |
| `App.Counts.CountFolders#many` | {count} pastas |
| `App.Counts.CountFolders#other` | {count} pastas |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Arquivos |
| `App.Find.Find` | \_Localizar |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Arquivo |
| `App.MainMenuModel.Mark` | \_Marcar |
| `App.MainMenuModel.Navigate` | \_Navegar |
| `App.MainMenuModel.Commands` | \_Comandos |
| `App.MainMenuModel.Panels` | \_Painéis |
| `App.MainMenuModel.View` | \_Exibição |
| `App.MainMenuModel.Tools` | \_Ferramentas |
| `App.MainMenuModel.Help` | Aj\_uda |
| `App.MainMenuModel.Archives` | \_Arquivos compactados |
| `App.MainMenuModel.Inspect` | \_Inspecionar |
| `App.MainMenuModel.WorkingSets` | \_Conjuntos de trabalho |
| `App.MainMenuModel.Registry` | \_Registro |
| `App.MainMenuModel.Arrange` | \_Organizar |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Para o painel {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Para o painel {number}: {path} |
| `App.MainWindow.CurrentDestination` | O destino atual. |
| `App.MainWindow.BackHistory` | Histórico para voltar |
| `App.MainWindow.ForwardHistory` | Histórico para avançar |
| `App.MainWindow.FocusReturnedItem` | O foco voltou para {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | A operação para na próxima etapa segura; as etapas concluídas são mantidas |
| `App.OperationCenter.Preparing[preparing]` | Preparando |
| `App.OperationCenter.Preparing[readingArchive]` | Lendo o arquivo compactado |
| `App.OperationCenter.Preparing[rebuilding]` | Reconstruindo |
| `App.OperationCenter.Preparing[checking]` | Verificando |
| `App.OperationCenter.Preparing[saving]` | Salvando |
| `App.OperationCenter.Preparing[finishingSafely]` | Concluindo com segurança |
| `App.OperationCenter.DoneTotalItems#one` | {done} de {total} item |
| `App.OperationCenter.DoneTotalItems#many` | {done} de {total} itens |
| `App.OperationCenter.DoneTotalItems#other` | {done} de {total} itens |
| `App.OperationCenter.EstimatingTimeLeft` | estimando o tempo restante… |
| `App.OperationCenter.CountNotProcessed#one` | {count} não processado |
| `App.OperationCenter.CountNotProcessed#many` | {count} não processados |
| `App.OperationCenter.CountNotProcessed#other` | {count} não processados |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Movendo para a Lixeira |
| `App.OperationCenter.MovingRecycleBin[trash]` | Movendo para a Lixeira |
| `App.OperationCenter.VerifyingPercent` | verificando, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | O status da recuperação fica disponível quando uma ação é iniciada. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Status da ação de recuperação não disponível. Revise a operação e o diário. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | {count} novo problema; {total} no total. Mais recente: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} novos problemas; {total} no total. Mais recente: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} novos problemas; {total} no total. Mais recente: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Os detalhes mais recentes excedem o limite de retenção; consulte a contagem de problemas. |
| `App.OperationCenter.IssueDetailsUnavailable` | Detalhes do problema não disponíveis. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Copiar |
| `App.OperationDialogs.Copy[move]` | Mover |
| `App.OperationDialogs.Copy2[copy]` | Copiar |
| `App.OperationDialogs.Copy2[move]` | Mover |
| `App.OperationDialogs.CopyNameSize[copy]` | Copiar “{name}” ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Mover “{name}” ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Copiar {count} item |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Copiar {count} itens |
| `App.OperationDialogs.CopyCountItems[copy]#other` | Copiar {count} itens |
| `App.OperationDialogs.CopyCountItems[move]#one` | Mover {count} item |
| `App.OperationDialogs.CopyCountItems[move]#many` | Mover {count} itens |
| `App.OperationDialogs.CopyCountItems[move]#other` | Mover {count} itens |
| `App.OperationDialogs.To` | Para: |
| `App.OperationDialogs.PanelNumber` | Para (painel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Não há painel de destino. Digite a pasta para onde copiar. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Não há painel de destino. Digite a pasta para onde mover. |
| `App.OperationDialogs.EnterDestinationFolder` | Digite uma pasta de destino. |
| `App.OperationDialogs.Destination` | Destino |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Este arquivo .cab está assinado digitalmente. A alteração remove a assinatura digital dele; a operação pede a confirmação disso antes de reconstruir o arquivo .cab. |
| `App.OperationDialogs.AskEachTime` | Perguntar a cada vez |
| `App.OperationDialogs.SkipExisting` | Ignorar existentes |
| `App.OperationDialogs.Replace` | Substituir |
| `App.OperationDialogs.ReplaceIfNewer` | Substituir se for mais recente |
| `App.OperationDialogs.KeepBothRenameCopy` | Manter ambos: renomear a cópia |
| `App.OperationDialogs.SizeMetadataFast` | Tamanho e metadados (rápida) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | todos os arquivos (máscara, p. ex. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | sem limite |
| `App.OperationDialogs.IfItemAlreadyExists` | Se um item já existir: |
| `App.OperationDialogs.Verification` | Verificação: |
| `App.OperationDialogs.SpeedLimitMBS` | Limite de velocidade (MB/s): |
| `App.OperationDialogs.Options` | Opções |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Incluir {count} item marcado oculto pelo filtro |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Incluir {count} itens marcados ocultos pelo filtro |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | Incluir {count} itens marcados ocultos pelo filtro |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} inicia agora · Adicionar à fila aguarda outras operações na mesma unidade · o destino fica fixo após o início |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Outro aplicativo pode alterar este arquivo remoto depois da verificação final do FileCat. Se escolher Substituir, essa alteração mais recente poderá ser perdida. Escolha Manter ambos: renomear a cópia para manter este destino. |
| `App.OperationDialogs.Cancel` | Cancelar |
| `App.OperationDialogs.Queue` | Adicionar à fila |
| `App.OperationDialogs.CheckingDestination` | Verificando o destino… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Excluir “{name}” permanentemente? Não é possível desfazer esta ação. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Mover “{name}” para a Lixeira? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Mover “{name}” para a Lixeira? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Estes são os itens originais em seus locais, não apenas entradas do conjunto de resultados. Para apenas retirá-los do conjunto, use “Remover do conjunto de resultados”. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Excluir também {count} item marcado atualmente oculto pelo filtro |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Excluir também {count} itens marcados atualmente ocultos pelo filtro |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Excluir também {count} itens marcados atualmente ocultos pelo filtro |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} item não pode ir para a Lixeira: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | {count} itens não podem ir para a Lixeira: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} itens não podem ir para a Lixeira: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} item não pode ir para a Lixeira: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | {count} itens não podem ir para a Lixeira: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} itens não podem ir para a Lixeira: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Deixar esses itens intactos |
| `App.OperationDialogs.DeletePermanently` | Excluir permanentemente |
| `App.OperationDialogs.DeletePermanently2` | Excluir permanentemente |
| `App.OperationDialogs.Delete` | Excluir |
| `App.OperationDialogs.NameAlreadyExistsFolder` | O item “{name}” já existe na pasta {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | O item existente será mantido nesta pasta com o nome “{name}”. |
| `App.OperationDialogs.Replace2` | Substituir |
| `App.OperationDialogs.ShowSpeedHistory` | Mostrar histórico de velocidade |
| `App.OperationDialogs.HideSpeedHistory` | Ocultar histórico de velocidade |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Este item não pode ser movido para a Lixeira. |
| `App.Operations.TheseItemsCannotRecycled#many` | Estes itens não podem ser movidos para a Lixeira. |
| `App.Operations.TheseItemsCannotRecycled#other` | Estes itens não podem ser movidos para a Lixeira. |
| `App.Operations.DeleteSummaryPermanently` | Excluir {summary} permanentemente? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | A unidade {device} não está respondendo. As outras unidades continuam funcionando; as operações dela prosseguem quando ela voltar a responder. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} item marcado oculto neste painel não está incluído. Limpe a pesquisa rápida para incluí-lo. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | {count} itens marcados ocultos neste painel não estão incluídos. Limpe a pesquisa rápida para incluí-los. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} itens marcados ocultos neste painel não estão incluídos. Limpe a pesquisa rápida para incluí-los. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | {count} item removido do conjunto de resultados. Nada foi excluído. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | {count} itens removidos do conjunto de resultados. Nada foi excluído. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | {count} itens removidos do conjunto de resultados. Nada foi excluído. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | {count} caminho UNC copiado para a área de transferência. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | {count} caminhos UNC copiados para a área de transferência. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | {count} caminhos UNC copiados para a área de transferência. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | O FileCat está executando {count} operação de arquivo; sair da conta a interrompe e o FileCat a revisa na próxima inicialização. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | O FileCat está executando {count} operações de arquivo; sair da conta as interrompe e o FileCat as revisa na próxima inicialização. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | O FileCat está executando {count} operações de arquivo; sair da conta as interrompe e o FileCat as revisa na próxima inicialização. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} editor hexadecimal tem alterações não salvas. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | {count} editores hexadecimais têm alterações não salvas. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} editores hexadecimais têm alterações não salvas. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: falhou — {summary} ({operations} mostra os detalhes) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Verificando {count} item para a Lixeira… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | Verificando {count} itens para a Lixeira… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | Verificando {count} itens para a Lixeira… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Verificando {count} item para a Lixeira… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | Verificando {count} itens para a Lixeira… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | Verificando {count} itens para a Lixeira… |
| `App.Operations.DriveLetter` | Unidade {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | tempo restante: {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Relatório de espaço em disco do FileCat |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Exibição filtrada capturada |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Linhas selecionadas capturadas |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Resultado completo não filtrado |
| `Core.Analysis.CapturedScope` | Escopo capturado |
| `Core.Analysis.ObservedUTC` | Observado em UTC |
| `Core.Analysis.MetricMetric` | Métrica: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Tamanho do arquivo |
| `Core.Analysis.FileSize[uniqueFileSize]` | Tamanho de arquivos únicos |
| `Core.Analysis.FileSize[onDisk]` | Em disco — informado |
| `Core.Analysis.FileSize[files]` | Arquivos |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Bytes lógicos por caminho de arquivo observado; aliases podem ser contados mais de uma vez. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Cada identidade de arquivo verificada é contada uma vez no escopo; identidades não verificadas ficam separadas. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Alocação informada pelo provedor em bases compatíveis; não é espaço exclusivo nem espaço recuperável garantido. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Caminhos de arquivo observados; a cobertura desconhecida do namespace fica separada. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Percurso concluído conforme a política capturada |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | OBSERVAÇÕES PARCIAIS — não é um inventário completo |
| `Core.Analysis.Freshness` | Atualidade |
| `Core.Analysis.Observed[observed]` | Observado |
| `Core.Analysis.Observed[possiblyStale]` | Possivelmente desatualizado |
| `Core.Analysis.Observed[sourceUnavailable]` | Origem não disponível |
| `Core.Analysis.Observed[identityMismatch]` | Identidade divergente |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Nomes, localizadores e identificadores de origem omitidos. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Inclui locais exibidos confidenciais; identidades brutas e nomes estão disponíveis somente em um inventário .fcdsa completo. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Inclui observações obtidas com privilégios. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Os totais acumulados das pastas se sobrepõem: não some linhas pai e linhas filhas. Alocações compartilhadas e espaço contabilizado em outro lugar não são espaço recuperável exclusivo. Medições desconhecidas não são zero. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | O resumo descreve o escopo de origem capturado; as linhas selecionadas não são somadas. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | O texto exibido usa caracteres de escape e pode estar abreviado. Os relatórios contêm observações, não procedência autenticada nem permissão para acessar as origens registradas. |
| `Core.Analysis.CapturedReportRowsCount` | Linhas do relatório capturadas: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Insights: nenhum resultado de insight separado foi capturado para este relatório. |
| `Core.Analysis.CapturedItems` | Itens capturados |
| `Core.Analysis.Item` | Item |
| `Core.Analysis.DisplayedLocation` | Local exibido |
| `Core.Analysis.MissingStates` | Estados de ausência |
| `Core.Analysis.Caveats` | Ressalvas |
| `Core.Analysis.ItemNumber` | Item {number} |
| `Core.Analysis.NotCounted` | Não contado |
| `Core.Analysis.NotMeasured` | Não medido |
| `Core.Analysis.NamespaceIncomplete` | Namespace incompleto |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Restam evidências não medidas; os valores conhecidos são subtotais. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | O relatório capturado excede os limites de formato ou de detalhes. Escolha menos linhas do relatório legível por pessoas ou uma exportação CSV completa. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Este arquivo .cab é uma parte de um conjunto de arquivos .cab. O FileCat lê um conjunto inteiro, mas não altera as partes dele. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Um arquivo .cab pode conter no máximo {limit} arquivos. Com esta alteração, seriam {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | No arquivo .cab “{name}”, o teste aprovou {passed} de {total} arquivo. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | No arquivo .cab “{name}”, o teste aprovou {passed} de {total} arquivos. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | No arquivo .cab “{name}”, o teste aprovou {passed} de {total} arquivos. |
| `Core.Cab.CountMoreLinesNotShown#one` | Mais {count} linha não é exibida. |
| `Core.Cab.CountMoreLinesNotShown#many` | Mais {count} linhas não são exibidas. |
| `Core.Cab.CountMoreLinesNotShown#other` | Mais {count} linhas não são exibidas. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Este arquivo .cab está assinado digitalmente. Confirme a perda da assinatura digital antes que o arquivo seja alterado. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Lista o que o diário de alterações da unidade registra, primeiro os mais recentes: cada item criado, alterado, renomeado ou excluído, quando e em qual pasta. {enter} vai para um item, {view} mostra a entrada inteira. Requer direitos de administrador (NTFS e ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Escolha uma unidade ou uma imagem de disco: os arquivos excluídos dela são abertos em uma nova guia, para copiar ({copy}) para outra unidade. |
| `Core.CommandDescriptions.ChooseTarget` | Para onde {copy} e {move} copiam e movem quando há três ou mais painéis; “Definir como destino” no cabeçalho de um painel faz o mesmo. |
| `Core.CommandDescriptions.Parent` | Sobe para a pasta que contém esta ({backspace} também). |
| `Core.CommandDescriptions.Copy` | Copia os itens marcados (ou o item sob o cursor) para a pasta do painel de destino ou para um local à sua escolha. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Move os itens marcados (ou o item sob o cursor) para a Lixeira; {permanent} exclui permanentemente. |
| `Core.CommandDescriptions.Delete[trash]` | Move os itens marcados (ou o item sob o cursor) para a Lixeira; {permanent} exclui permanentemente. |
| `Core.CommandDescriptions.HiddenData` | Lista os nomes, as categorias e os tamanhos disponíveis dos dados suplementares. {view} lê um valor selecionado, {copy} exporta uma seleção permitida e {delete} solicita a exclusão. No Windows, o inventário de atributos estendidos requer aprovação explícita. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Mostra ou oculta os botões acima de cada painel que abrem, com um clique, uma unidade, Este Computador, uma pasta especial, um favorito ou um servidor salvo: tudo o que {locationMenuSource} e {locationMenuTarget} oferecem. |
| `Core.CommandDescriptions.Help` | Consulte os comandos e as teclas atuais de cada um; pressione {f2} em uma linha selecionada para atribuir uma tecla. |
| `Core.CommandDescriptions.CountFolderSizes` | Calcula em segundo plano os tamanhos das pastas marcadas (ou da pasta sob o cursor); a linha de status soma esses tamanhos. {esc} interrompe o cálculo. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Ver |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Editar |
| `Core.CommandKeyBar.EditNew` | Novo arquivo |
| `Core.CommandKeyBar.Copy` | Copiar |
| `Core.CommandKeyBar.Move` | Mover |
| `Core.CommandKeyBar.MakeDirectory` | Nova pasta |
| `Core.CommandKeyBar.Delete` | Excluir |
| `Core.CommandKeyBar.DeletePermanent` | Excluir! |
| `Core.CommandKeyBar.Exit` | Sair |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;administrador;elevar;elevação;UAC;executar como |
| `Core.CommandKeywords.FindDeleted` | recuperar;recuperação;desfazer exclusão;restaurar excluídos;arquivos perdidos;arquivos excluídos;arquivos apagados;localizar arquivos excluídos;imagem de disco;examinar unidade;undelete |
| `Core.CommandKeywords.Settings` | opções;preferências;configuração;configurações;configurar;ajustes;colunas |
| `Core.CommandKeywords.Pack` | zip;cab;compactar;comprimir;criar arquivo compactado;zipar |
| `Core.CommandKeywords.Delete` | remover;apagar;deletar;lixeira;lixo |
| `Core.CommandKeywords.DeletePermanent` | remover permanentemente;apagar permanentemente;excluir definitivamente;eliminar |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Ver |
| `Core.CommandTitles.ViewAlternate` | Ver como hexadecimal / visualizador alternativo |
| `Core.CommandTitles.Edit` | Editar |
| `Core.CommandTitles.EditNew` | Editar novo arquivo… |
| `Core.CommandTitles.Copy` | Copiar… |
| `Core.CommandTitles.Duplicate` | Duplicar aqui… |
| `Core.CommandTitles.Move` | Mover / renomear… |
| `Core.CommandTitles.Rename` | Renomear no próprio local |
| `Core.CommandTitles.MakeDirectory` | Criar pasta… |
| `Core.CommandTitles.Delete` | Excluir… |
| `Core.CommandTitles.DeletePermanent` | Excluir permanentemente… |
| `Core.CommandTitles.Open` | Abrir |
| `Core.CommandTitles.Properties` | Propriedades |
| `Core.CommandTitles.PermissionsOwnership` | Permissões e proprietário… |
| `Core.CommandTitles.HiddenData[windows]` | Fluxos e atributos |
| `Core.CommandTitles.HiddenData[macOS]` | Atributos estendidos e bifurcação de recursos |
| `Core.CommandTitles.HiddenData[linux]` | Atributos estendidos |
| `Core.CommandTitles.FileRecord` | Detalhes do sistema de arquivos… |
| `Core.CommandTitles.Reveal[windows]` | Mostrar no Explorador de Arquivos |
| `Core.CommandTitles.Reveal[macOS]` | Mostrar no gerenciador de arquivos |
| `Core.CommandTitles.Reveal[linux]` | Mostrar no gerenciador de arquivos |
| `Core.CommandTitles.Checksum` | Calcular somas de verificação… |
| `Core.CommandTitles.Pack` | Compactar em arquivo compactado… |
| `Core.CommandTitles.Unpack` | Extrair… |
| `Core.CommandTitles.TestArchive` | Testar a integridade do arquivo compactado |
| `Core.CommandTitles.Undo` | Desfazer a última operação… |
| `Core.CommandTitles.StorageAttributes` | Compactação NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Fazer backup da chave EFS… |
| `Core.CommandTitles.BulkRename` | Renomear em massa… |
| `Core.CommandTitles.RemoveFromSet` | Remover do conjunto (mantém os itens) |
| `Core.CommandTitles.DiskSpace` | Uso do disco… |
| `Core.CommandTitles.FindDeleted` | Recuperar arquivos excluídos… |
| `Core.CommandTitles.OpenAdministratorWindow` | Abrir o FileCat como administrador… |
| `Core.CommandTitles.Exit` | Sair |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} aviso |
| `Core.Counts.CountWarnings#many` | {count} avisos |
| `Core.Counts.CountWarnings#other` | {count} avisos |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Imagem |
| `Core.Inspect.Format` | Formato |
| `Core.Inspect.Dimensions` | Dimensões |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} pixels |
| `Core.Inspect.Pixels` | Pixels |
| `Core.Inspect.CountPixels#one` | {count} pixel |
| `Core.Inspect.CountPixels#many` | {count} pixels |
| `Core.Inspect.CountPixels#other` | {count} pixels |
| `Core.Inspect.ValueMegapixels` | {value} MP |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Não é possível ler as dimensões a partir do cabeçalho. |
| `Core.Inspect.Color` | Cor |
| `Core.Inspect.Grayscale` | escala de cinza |
| `Core.Inspect.GrayscaleWithAlpha` | escala de cinza com alfa |
| `Core.Inspect.RGBWithAlpha` | RGB com alfa |
| `Core.Inspect.Interlaced` | Entrelaçamento |
| `Core.Inspect.YesAdam7` | sim (Adam7) |
| `Core.Inspect.No` | não |
| `Core.Inspect.Animation` | Animação |
| `Core.Inspect.CountFramesAPNG#one` | {count} quadro (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} quadros (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} quadros (APNG) |
| `Core.Inspect.ColorProfile` | Perfil de cores |
| `Core.Inspect.EmbeddedICCProfileName` | perfil ICC incorporado “{name}” |
| `Core.Inspect.EmbeddedICCProfile` | perfil ICC incorporado |
| `Core.Inspect.Resolution` | Resolução |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Codificação |
| `Core.Inspect.Baseline` | linha de base |
| `Core.Inspect.Lossless` | sem perdas |
| `Core.Inspect.Orientation` | Orientação |
| `Core.Inspect.Normal` | normal |
| `Core.Inspect.MirroredHorizontally` | espelhada horizontalmente |
| `Core.Inspect.Rotated90Clockwise` | girada 90° no sentido horário |
| `Core.Inspect.EXIFBlockCouldNotRead` | Não é possível ler o bloco EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Copiar “{name}” para {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Copiar {count} item para {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Copiar {count} itens para {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | Copiar {count} itens para {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Mover “{name}” para a Lixeira |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Mover “{name}” para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Mover {count} item para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Mover {count} itens para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | Mover {count} itens para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Mover {count} item para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Mover {count} itens para a Lixeira |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | Mover {count} itens para a Lixeira |
| `Core.JobTitles.DeleteNamePermanently` | Excluir “{name}” permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Excluir {count} item permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Excluir {count} itens permanentemente |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | Excluir {count} itens permanentemente |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | O item está em uso por outro programa ou outra janela (por exemplo, um visualizador ou editor aberto ou uma verificação de antivírus). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Acesso negado. Se o destino for uma pasta protegida, o Acesso controlado a pastas do Windows pode estar bloqueando o FileCat. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Não é possível ler este arquivo somente online porque o provedor de armazenamento em nuvem (por exemplo, o OneDrive) não está disponível. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | O arquivo está criptografado (EFS) e o destino não pode mantê-lo criptografado. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Não excluído: este local não tem Lixeira (compartilhamentos de rede e a maioria das unidades removíveis). Nada foi alterado. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Não excluído: este local não tem uma Lixeira utilizável (alguns locais de rede e removíveis não têm nenhuma). Nada foi alterado. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | O item “{path}” foi restaurado da Lixeira. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | O item “{path}” foi restaurado da Lixeira. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | O item foi movido para a Lixeira, mas o local dele lá é desconhecido. Examine-o na Lixeira. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | O item foi movido para a Lixeira, mas o local dele lá é desconhecido. Examine-o na Lixeira. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} e {b} |
| `Core.Lists.ListAndEnd` | {a} e {b} |
| `Core.Lists.AndCountMore#one` | e mais {count} |
| `Core.Lists.AndCountMore#many` | e mais {count} |
| `Core.Lists.AndCountMore#other` | e mais {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Planejando |
| `Core.Names.JobStateName[queued]` | Na fila |
| `Core.Names.JobStateName[running]` | Em execução |
| `Core.Names.JobStateName[awaitingDecision]` | Aguardando sua decisão |
| `Core.Names.JobStateName[pausing]` | Pausando |
| `Core.Names.JobStateName[paused]` | Pausada |
| `Core.Names.JobStateName[stopping]` | Parando |
| `Core.Names.JobStateName[canceled]` | Cancelada |
| `Core.Names.JobStateName[interrupted]` | Interrompida |
| `Core.Names.JobStateName[reconciliation]` | Reconciliação |
| `Core.Names.JobStateName[completed]` | Concluída |
| `Core.Names.JobStateName[completedWithIssues]` | Concluída com problemas |
| `Core.Names.JobStateName[failed]` | Falhou |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} byte |
| `Core.Units.Bytes#many` | {count} bytes |
| `Core.Units.Bytes#other` | {count} bytes |
| `Core.Units.UnknownSize` | tamanho desconhecido |
| `Core.Units.RateBelowOne` | \<1 byte/s |
| `Core.Units.RateBytes` | {value} B/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} segundo |
| `Core.Units.Seconds#many` | {count} segundos |
| `Core.Units.Seconds#other` | {count} segundos |
| `Core.Units.TimeAFewSeconds` | alguns segundos |
| `Core.Units.TimeAbout` | cerca de {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat — janela de administrador |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | O FileCat não conseguiu restringir os locais de onde seu inicializador de administrador carrega código. Nada foi iniciado. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | O inicializador de administrador do FileCat não conseguiu localizar a própria pasta. Nada foi iniciado. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | O inicializador de administrador do FileCat não conseguiu remover do próprio ambiente as configurações do runtime do .NET. Nada foi iniciado. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | O FileCat não conseguiu iniciar {path} como administrador (erro {code} do Windows). Reinstale o FileCat se o arquivo estiver ausente. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | O inicializador de administrador do FileCat não conseguiu iniciar o FileCat. Nada foi executado. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Criar um atalho na Área de Trabalho |
| `Setup.Desktop.Shortcuts` | Atalhos: |
| `Setup.Desktop.StartFileCat` | Iniciar o FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | O instalador do FileCat para ARM64 requer o Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | O instalador do FileCat requer o Windows 10 versão 1607 ou posterior, ou o Windows Server 2016 ou posterior. |
| `Setup.Desktop.ClosingFileCat` | Fechando o FileCat… |
| `Setup.Desktop.FileCatStillRunning` | O FileCat ainda está em execução |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Ele pode estar perguntando sobre operações em execução ou alterações não salvas. Responda no FileCat e depois escolha Verificar novamente. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Encerrar o FileCat interrompe imediatamente as operações em execução; as alterações não salvas são perdidas. |
| `Setup.Desktop.CheckAgain` | Verificar novamente |
| `Setup.Desktop.EndFileCat` | Encerrar o FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Adicionar o filecat-tui à variável {variable} para novos terminais |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Escolha uma pasta de instalação local sem links nem junções. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Feche o FileCat Terminal instalado e o processo auxiliar de arquivos compactados dele; em seguida, tente novamente a instalação. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Gerenciador de arquivos |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Gerenciador de arquivos multipainel com visualizadores integrados e recuperação de arquivos |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Editar/Revisar gravação   {f4} Editor   {f5} Salvar cópia   {f8} Descartar   {esc} Manter edição` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Rever  {f4} Editar  {f5} Cópia  {f8} Descartar  {esc} Manter` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Desbloquear   {backspace} Apagar   {ctrlU} Limpar   {esc} Manter edição` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Desbloq.  {backspace} Apagar  {ctrlU} Limpar  {esc} Manter` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Compactar  {f2} Formato  {f3} Caminhos  {pgUp}/{pgDn} Detalhe  {ctrlU} Limpar  {esc} Cancelar` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Compactar  {f2} Formato  {f3} Caminhos  {esc} Cancelar` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Marcados ocultos   {pgUp}/{pgDn} Raízes   Digite {word} e {enter}   {esc} Manter arquivo compactado inalterado` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Marcados ocultos   Digite {word} e {enter}   {esc} Manter arquivo compactado inalterado` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Ocultos  Digite {word} e {enter}  {esc} Manter` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Aplicar filtro   {up}/{down} Histórico   {ctrlU} Limpar texto   {esc} Cancelar` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Aplicar  {up}/{down} Histórico  {ctrlU} Limpar  {esc} Cancelar` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Ficar aqui   {ctrlU} Limpar   {esc} Voltar para onde estava` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Ficar  {ctrlU} Limpar  {esc} Voltar` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {tab} Painel  {f1} Ajuda  {f10} Sair` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {tab} Painel  {f10} Sair` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Abrir  {backspace} Subir  {f3} Ver  {f10} Sair` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Abrir  {backspace} Subir  {f10} Sair` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Seções  {up}/{down} Linhas  {pgUp}/{pgDn} Páginas  {slash} Localizar  {question} Para trás  {n}/{shiftN} Ocorrências  {k} Teclas  {t} Tema  {esc} Voltar` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Seções  {pgUp}/{pgDn} Páginas  {slash}{question} Localizar  {n}/{shiftN}  {k} Teclas  {t} Tema  {esc} Voltar` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Seções  {slash}{question} Localizar  {k} Teclas  {t} Tema  {esc} Voltar` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Seções  {slash}{question} Localizar  {k} Teclas  {esc} Voltar` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Rolar  {home}/{end}  {slash} Localizar  {n}/{shiftN} Ocorrências  {colon} Ir para` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Localizar  {n}/{shiftN} Ocorrências  {colon} Ir para` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Localizar  {n}/{shiftN} Ocorrências  {colon} Ir` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Localizar  {n}/{shiftN} Ocorrências` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Localizar` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Operação  {c} Revisar limpeza exata do arquivo compactado  {pgUp}/{pgDn} Evidências  {esc} Voltar` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Operação  {c} Revisar limpeza  {pgUp}/{pgDn} Evidências  {esc} Voltar` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Operação  {c} Limpeza  {pgUp}/{pgDn} Evidências  {esc} Voltar` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Operação  {up}/{down} Origem  {r} Inspecionar atual  {pgUp}/{pgDn} Detalhes  {esc} Voltar` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Operação  {up}/{down} Origem  {r} Inspecionar  {pgUp}/{pgDn} Detalhes  {esc} Voltar` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Operação  {up}/{down} Origem  {r} Inspecionar  {esc} Voltar` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Digite {word} e {enter}   {pgUp}/{pgDn} Rolar   {esc} Manter` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Digite {word} e {enter}   {esc} Manter` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | O filecat-tui requer um terminal interativo. Para SSH, aloque um PTY com {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: a variável {variable} não está definida com um tipo de terminal utilizável; defina-a para o seu terminal (por exemplo, {example}) e inicie novamente. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: {elevated} inicia com os padrões e recusa {profile}, {data}, {choosedir} e {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: outra sessão do FileCat está alterando arquivos desta conta; aguardando até {wait} ({ctrlC} cancela). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | Nos painéis, {f1} lista todas as teclas e {f10} sai. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Ir  1-9 Ir  {a} Adicionar esta pasta  {d} Remover  {esc} Voltar` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Ir  {a} Adicionar  {d} Remover  {esc} Voltar` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Criar no dispositivo   {ctrlU} Limpar   {esc} Cancelar` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Criar   {esc} Cancelar` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Excluir permanentemente  {f3} Caminho completo  {esc} Cancelar` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Excluir  {f3} Caminho  {esc} Cancelar` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | EXCLUIR PERMANENTEMENTE |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | MOVER PARA A LIXEIRA |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | MOVER PARA A LIXEIRA |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Digite {word} e depois pressione {enter} para excluir permanentemente. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Exclui exatamente o que foi revisado; nenhuma cópia é mantida. Links são excluídos como links, nunca seguidos. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Sem cópia. Links são excluídos como links, nunca seguidos. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Vai para a Lixeira do próprio sistema de arquivos. Nada é excluído. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Vai para a Lixeira; nada é excluído. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Vai para a Lixeira do próprio sistema de arquivos. Nada é excluído. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Vai para a Lixeira; nada é excluído. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | {count} item contado no interior até agora; lendo |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | {count} itens contados no interior até agora; lendo |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | {count} itens contados no interior até agora; lendo |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | A pasta ou a seleção mudou desde esta revisão: {esc} e depois {review} revisa novamente. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Excluir permanentemente   {f4} Marcados ocultos   {up}/{down} {pgUp}/{pgDn} Rolar   {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Excluir permanentemente  {f4} Marcados ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Excluir permanentemente  {f4} Ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Excluir  {f4} Ocultos  {up}/{down} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Mover para a Lixeira   {f4} Marcados ocultos   {up}/{down} {pgUp}/{pgDn} Rolar   {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Mover para a Lixeira  {f4} Ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Lixeira  {f4} Ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Lixeira  {f4} Ocultos  {up}/{down} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Mover para a Lixeira   {f4} Marcados ocultos   {up}/{down} {pgUp}/{pgDn} Rolar   {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Mover para a Lixeira  {f4} Ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Lixeira  {f4} Ocultos  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Lixeira  {f4} Ocultos  {up}/{down} Rolar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Renomear  {up}/{down}/{tab} Campo  {space} Alternar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Renomear  {tab} Campo  {space} Alternar  {esc} Cancelar` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Renomear  {tab} Campo  {esc} Cancelar` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Todos os tipos ou SHA-256  {up}/{down} Escolher  {f5} Copiar hash  {ctrlU} Limpar  {esc} Voltar` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hashes  {up}/{down} Escolher  {f5} Copiar hash  {ctrlU} Limpar  {esc} Voltar` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hashes  {up}/{down} Escolher  {f5} Copiar  {esc} Voltar` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hashes  {f5} Copiar  {esc} Voltar` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Criar  {f2} Tipo  {f3} Relativo  {pgUp}/{pgDn} Lista  {esc} Cancelar` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Criar  {f2} Tipo  {f3} Relativo  {esc} Cancelar` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Criar  {f2} Tipo  {esc} Cancelar` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Ler novamente   {up}/{down} & {pgUp}/{pgDn} Rolar   {esc} Propriedades` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Reler  {up}/{down} {pgUp}/{pgDn} Rolar  {esc} Propriedades` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Reler  {up}/{down} Rolar  {esc} Propriedades` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Escolher  {enter} Inspecionar  {r} Reexaminar  {esc} Painéis` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Escolher  {enter} Inspecionar  {r} Reexaminar  {esc} Painéis` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Não é possível desfazer esta ação: digite {word} e depois pressione {enter}. |
| `Terminal.Session.TypeWord` | Digite {word} \> |
| `Terminal.Session.Delete` | excluir |
| `Terminal.Session.Replace` | substituir |
| `Terminal.Session.Discard` | descartar |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Digitar Filtrar   {enter} Executar selecionado   {up}/{down} Escolher   {pgUp}/{pgDn} Rolar   {esc} Painéis` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Executar  {up}/{down} Escolher  {pgUp}/{pgDn} Rolar  {esc} Painéis` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Executar  {up}/{down} Escolher  {esc} Painéis` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Prévia  {enter} Manter e salvar  {esc} Cancelar` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Prévia  {enter} Salvar  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Dados extras   {m} Modo   {l} ACLs   {r} Ler novamente   {up}/{down} Rolar   {esc} Painéis` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Extra  {m} Modo  {l} ACL  {r} Reler  {up}/{down} Rolar  {esc} Painéis` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Trecho  {pgUp}/{pgDn} Linhas  {tab} Texto/Hex  {p} Caminhos  {esc} Voltar` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Trecho  {pgUp}/{pgDn} Linhas  {tab} Texto/Hex  {p} Caminhos  {esc} Voltar` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Trecho  {pgUp}/{pgDn} Linhas  {tab} Modo  {p} Caminhos  {esc} Voltar` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Trecho  {tab} Modo  {p} Caminhos  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Modo  {c} Tabulações  {p} Caminhos  {esc} Voltar` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Modo  {p} Caminhos  {esc} Voltar` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Modo  {p} Caminhos  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Concluir salvamento  {b} Reverter bytes  {esc} Sair e manter o diário` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Concluir  {b} Reverter  {esc} Sair com diário` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Setas/HJKL Mover  {pgUp}/{pgDn} Página  {g} Ir para  {e} Editar  {u} Desfazer  {y} Refazer` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Setas Move  {pgUp}/{pgDn} Pág.  {g} Ir  {e} Edita  {u} Desfaz  {y} Refaz` |

### 4. German (de)

Plural categories of the language: `#one`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} Datei |
| `App.Counts.CountFiles#other` | {count} Dateien |
| `App.Counts.CountFolders#one` | {count} Ordner |
| `App.Counts.CountFolders#other` | {count} Ordner |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Dateien |
| `App.Find.Find` | \_Suchen |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Datei |
| `App.MainMenuModel.Mark` | \_Markieren |
| `App.MainMenuModel.Navigate` | \_Navigieren |
| `App.MainMenuModel.Commands` | \_Befehle |
| `App.MainMenuModel.Panels` | Be\_reiche |
| `App.MainMenuModel.View` | \_Ansicht |
| `App.MainMenuModel.Tools` | \_Extras |
| `App.MainMenuModel.Help` | \_Hilfe |
| `App.MainMenuModel.Archives` | \_Archive |
| `App.MainMenuModel.Inspect` | \_Untersuchen |
| `App.MainMenuModel.WorkingSets` | Arbeits\_sätze |
| `App.MainMenuModel.Registry` | \_Registrierung |
| `App.MainMenuModel.Arrange` | \_Anordnen |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Nach Bereich {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Nach Bereich {number}: {path} |
| `App.MainWindow.CurrentDestination` | Das aktuelle Ziel. |
| `App.MainWindow.BackHistory` | Verlauf für „Zurück“ |
| `App.MainWindow.ForwardHistory` | Verlauf für „Vorwärts“ |
| `App.MainWindow.FocusReturnedItem` | Fokus wieder auf {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Stoppt beim nächsten sicheren Schritt; abgeschlossene Schritte bleiben erhalten. |
| `App.OperationCenter.Preparing[preparing]` | Wird vorbereitet |
| `App.OperationCenter.Preparing[readingArchive]` | Archiv wird gelesen |
| `App.OperationCenter.Preparing[rebuilding]` | Wird neu erstellt |
| `App.OperationCenter.Preparing[checking]` | Wird geprüft |
| `App.OperationCenter.Preparing[saving]` | Wird gespeichert |
| `App.OperationCenter.Preparing[finishingSafely]` | Wird sicher abgeschlossen |
| `App.OperationCenter.DoneTotalItems#one` | {done} von {total} Element |
| `App.OperationCenter.DoneTotalItems#other` | {done} von {total} Elementen |
| `App.OperationCenter.EstimatingTimeLeft` | verbleibende Zeit wird geschätzt… |
| `App.OperationCenter.CountNotProcessed#one` | {count} nicht verarbeitet |
| `App.OperationCenter.CountNotProcessed#other` | {count} nicht verarbeitet |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Wird in den Papierkorb verschoben |
| `App.OperationCenter.MovingRecycleBin[trash]` | Wird in den Papierkorb verschoben |
| `App.OperationCenter.VerifyingPercent` | wird überprüft, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Der Wiederherstellungsstatus ist verfügbar, sobald eine Aktion startet. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Der Status der Wiederherstellungsaktion ist nicht verfügbar. Prüfen Sie den Vorgang und das Journal. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | Neues Problem; {total} insgesamt. Zuletzt: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} neue Probleme; {total} insgesamt. Zuletzt: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Die neuesten Details überschreiten die Aufbewahrungsgrenze; siehe Anzahl der Probleme. |
| `App.OperationCenter.IssueDetailsUnavailable` | Details zum Problem sind nicht verfügbar. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Kopieren |
| `App.OperationDialogs.Copy[move]` | Verschieben |
| `App.OperationDialogs.Copy2[copy]` | Kopieren |
| `App.OperationDialogs.Copy2[move]` | Verschieben |
| `App.OperationDialogs.CopyNameSize[copy]` | „{name}“ ({size}) kopieren |
| `App.OperationDialogs.CopyNameSize[move]` | „{name}“ ({size}) verschieben |
| `App.OperationDialogs.CopyCountItems[copy]#one` | {count} Element kopieren |
| `App.OperationDialogs.CopyCountItems[copy]#other` | {count} Elemente kopieren |
| `App.OperationDialogs.CopyCountItems[move]#one` | {count} Element verschieben |
| `App.OperationDialogs.CopyCountItems[move]#other` | {count} Elemente verschieben |
| `App.OperationDialogs.To` | Nach: |
| `App.OperationDialogs.PanelNumber` | Nach (Bereich {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Es gibt keinen Zielbereich. Geben Sie den Ordner ein, in den kopiert werden soll. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Es gibt keinen Zielbereich. Geben Sie den Ordner ein, in den verschoben werden soll. |
| `App.OperationDialogs.EnterDestinationFolder` | Geben Sie einen Zielordner ein. |
| `App.OperationDialogs.Destination` | Ziel |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Diese CAB-Datei ist digital signiert. Durch die Änderung wird ihre digitale Signatur entfernt; der Vorgang verlangt dafür eine Bestätigung, bevor er die CAB-Datei neu erstellt. |
| `App.OperationDialogs.AskEachTime` | Jedes Mal fragen |
| `App.OperationDialogs.SkipExisting` | Vorhandene überspringen |
| `App.OperationDialogs.Replace` | Ersetzen |
| `App.OperationDialogs.ReplaceIfNewer` | Ersetzen, wenn neuer |
| `App.OperationDialogs.KeepBothRenameCopy` | Beide behalten: Kopie umbenennen |
| `App.OperationDialogs.SizeMetadataFast` | Größe und Metadaten (schnell) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | alle Dateien (Maske, z. B. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | unbegrenzt |
| `App.OperationDialogs.IfItemAlreadyExists` | Wenn ein Element bereits vorhanden ist: |
| `App.OperationDialogs.Verification` | Überprüfung: |
| `App.OperationDialogs.SpeedLimitMBS` | Geschwindigkeitsbegrenzung (MB/s): |
| `App.OperationDialogs.Options` | Optionen |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | {count} markiertes Element einbeziehen, das der Filter ausblendet |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | {count} markierte Elemente einbeziehen, die der Filter ausblendet |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} startet sofort · „In Warteschlange stellen“ wartet auf andere Vorgänge auf demselben Laufwerk · das Ziel ist nach dem Start festgelegt |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Eine andere App kann diese Remotedatei nach der abschließenden Prüfung durch FileCat ändern. Mit „Ersetzen“ könnte diese neuere Änderung verloren gehen. Mit „Beide behalten: Kopie umbenennen“ bleibt dieses Ziel erhalten. |
| `App.OperationDialogs.Cancel` | Abbrechen |
| `App.OperationDialogs.Queue` | In Warteschlange stellen |
| `App.OperationDialogs.CheckingDestination` | Ziel wird geprüft… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | „{name}“ endgültig löschen? Dies kann nicht rückgängig gemacht werden. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | „{name}“ in den Papierkorb verschieben? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | „{name}“ in den Papierkorb verschieben? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Dies sind die Originalelemente an ihren Speicherorten, nicht nur Einträge der Ergebnismenge. Mit „Aus Ergebnismenge entfernen“ werden sie nur aus der Menge entfernt. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Auch {count} markiertes Element löschen, das der Filter derzeit ausblendet |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Auch {count} markierte Elemente löschen, die der Filter derzeit ausblendet |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} Element kann nicht in den Papierkorb verschoben werden: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} Elemente können nicht in den Papierkorb verschoben werden: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} Element kann nicht in den Papierkorb verschoben werden: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} Elemente können nicht in den Papierkorb verschoben werden: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Diese Elemente unangetastet lassen |
| `App.OperationDialogs.DeletePermanently` | Endgültig löschen |
| `App.OperationDialogs.DeletePermanently2` | Endgültig löschen |
| `App.OperationDialogs.Delete` | Löschen |
| `App.OperationDialogs.NameAlreadyExistsFolder` | In {folder} ist „{name}“ bereits vorhanden. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Das vorhandene Element bleibt in diesem Ordner als „{name}“ erhalten. |
| `App.OperationDialogs.Replace2` | Ersetzen |
| `App.OperationDialogs.ShowSpeedHistory` | Geschwindigkeitsverlauf anzeigen |
| `App.OperationDialogs.HideSpeedHistory` | Geschwindigkeitsverlauf ausblenden |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Dieses Element kann nicht in den Papierkorb verschoben werden. |
| `App.Operations.TheseItemsCannotRecycled#other` | Diese Elemente können nicht in den Papierkorb verschoben werden. |
| `App.Operations.DeleteSummaryPermanently` | {summary} endgültig löschen? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Das Laufwerk {device} reagiert nicht. Andere Laufwerke arbeiten weiter; seine Vorgänge werden fortgesetzt, sobald es wieder reagiert. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} markiertes Element, das in diesem Bereich ausgeblendet ist, wird nicht einbezogen. Nach dem Leeren der Schnellsuche wird es einbezogen. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} markierte Elemente, die in diesem Bereich ausgeblendet sind, werden nicht einbezogen. Nach dem Leeren der Schnellsuche werden sie einbezogen. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | {count} Element wurde aus der Ergebnismenge entfernt. Es wurde nichts gelöscht. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | {count} Elemente wurden aus der Ergebnismenge entfernt. Es wurde nichts gelöscht. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | {count} UNC-Pfad wurde in die Zwischenablage kopiert. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | {count} UNC-Pfade wurden in die Zwischenablage kopiert. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat führt {count} Dateivorgang aus; das Abmelden unterbricht ihn, und FileCat prüft ihn beim nächsten Start. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat führt {count} Dateivorgänge aus; das Abmelden unterbricht sie, und FileCat prüft sie beim nächsten Start. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} Hex-Editor enthält nicht gespeicherte Änderungen. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} Hex-Editoren enthalten nicht gespeicherte Änderungen. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: fehlgeschlagen – {summary} ({operations} zeigt Details) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | {count} Element wird für den Papierkorb geprüft… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | {count} Elemente werden für den Papierkorb geprüft… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | {count} Element wird für den Papierkorb geprüft… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | {count} Elemente werden für den Papierkorb geprüft… |
| `App.Operations.DriveLetter` | Laufwerk {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | noch {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | FileCat-Speicherplatzbericht |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Erfasste gefilterte Ansicht |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Erfasste ausgewählte Zeilen |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Gesamtes ungefiltertes Ergebnis |
| `Core.Analysis.CapturedScope` | Erfasster Umfang |
| `Core.Analysis.ObservedUTC` | Beobachtet (UTC) |
| `Core.Analysis.MetricMetric` | Messgröße: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Dateigröße |
| `Core.Analysis.FileSize[uniqueFileSize]` | Eindeutige Dateigröße |
| `Core.Analysis.FileSize[onDisk]` | Auf dem Datenträger – gemeldet |
| `Core.Analysis.FileSize[files]` | Dateien |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Logische Bytes für jeden beobachteten Dateipfad; Aliase können mehrfach zählen. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Eine überprüfte Dateiidentität wird innerhalb des Umfangs einmal gezählt; nicht überprüfte Identitäten werden getrennt ausgewiesen. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Vom Anbieter gemeldete Belegung auf kompatiblen Grundlagen; dies ist kein exklusiver oder garantiert freigebbarer Speicherplatz. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Beobachtete Dateipfade; eine unbekannte Namespace-Abdeckung wird getrennt ausgewiesen. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Durchlauf gemäß erfasster Richtlinie vollständig |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | TEILBEOBACHTUNGEN – kein vollständiges Inventar |
| `Core.Analysis.Freshness` | Aktualität |
| `Core.Analysis.Observed[observed]` | Beobachtet |
| `Core.Analysis.Observed[possiblyStale]` | Möglicherweise veraltet |
| `Core.Analysis.Observed[sourceUnavailable]` | Quelle nicht verfügbar |
| `Core.Analysis.Observed[identityMismatch]` | Identitätsabweichung |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Namen, Ortsangaben und Quellenkennungen wurden weggelassen. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Sensible angezeigte Speicherorte sind enthalten; Rohidentitäten und Namen sind nur in einem vollständigen .fcdsa-Inventar verfügbar. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Enthält Beobachtungen, die mit erhöhten Rechten gewonnen wurden. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Ordnersummen überlappen sich: über- und untergeordnete Zeilen nicht addieren. Gemeinsam genutzte Belegungen und Anrechnungen an anderer Stelle sind kein exklusiv freigebbarer Speicherplatz. Unbekannte Messwerte sind nicht null. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Die Zusammenfassung beschreibt den erfassten Umfang der Quelle; ausgewählte Zeilen werden nicht addiert. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Anzeigetext ist maskiert und möglicherweise gekürzt. Berichte enthalten Beobachtungen, keine authentifizierte Herkunft und keine Berechtigung zum Zugriff auf aufgezeichnete Quellen. |
| `Core.Analysis.CapturedReportRowsCount` | Erfasste Berichtszeilen: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Erkenntnisse: Für diesen Bericht wurden keine separaten Erkenntnisergebnisse erfasst. |
| `Core.Analysis.CapturedItems` | Erfasste Elemente |
| `Core.Analysis.Item` | Element |
| `Core.Analysis.DisplayedLocation` | Angezeigter Speicherort |
| `Core.Analysis.MissingStates` | Fehlzustände |
| `Core.Analysis.Caveats` | Vorbehalte |
| `Core.Analysis.ItemNumber` | Element {number} |
| `Core.Analysis.NotCounted` | Nicht gezählt |
| `Core.Analysis.NotMeasured` | Nicht gemessen |
| `Core.Analysis.NamespaceIncomplete` | Namespace unvollständig |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Es verbleiben nicht gemessene Belege; bekannte Werte sind Teilsummen. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Der erfasste Bericht überschreitet seine Format- oder Detailgrenzen. Wählen Sie weniger Zeilen für den lesbaren Bericht oder einen vollständigen CSV-Export. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Diese CAB-Datei ist ein Teil eines Satzes von CAB-Dateien. FileCat liest einen ganzen Satz, ändert aber dessen Teile nicht. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Eine CAB-Datei kann höchstens {limit} Dateien enthalten. Mit dieser Änderung wären es {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | In „{name}“ wurde der Test bei {passed} von {total} Datei bestanden. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | In „{name}“ wurde der Test bei {passed} von {total} Dateien bestanden. |
| `Core.Cab.CountMoreLinesNotShown#one` | {count} weitere Zeile wird nicht angezeigt. |
| `Core.Cab.CountMoreLinesNotShown#other` | {count} weitere Zeilen werden nicht angezeigt. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Diese CAB-Datei ist digital signiert. Der Verlust ihrer digitalen Signatur muss bestätigt werden, bevor sie geändert wird. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Listet auf, was das Änderungsjournal des Laufwerks aufzeichnet, das Neueste zuerst: jedes erstellte, geänderte, umbenannte oder gelöschte Element, wann und in welchem Ordner. {enter} wechselt zu einem Element, {view} zeigt den ganzen Eintrag. Dafür sind Administratorrechte erforderlich (NTFS und ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Nach Auswahl eines Laufwerks oder eines Datenträgerabbilds werden dessen gelöschte Dateien in einem neuen Tab geöffnet und können auf ein anderes Laufwerk kopiert werden ({copy}). |
| `Core.CommandDescriptions.ChooseTarget` | Legt fest, wohin {copy} und {move} bei drei oder mehr Bereichen kopieren und verschieben; „Als Ziel festlegen“ in der Kopfzeile eines Bereichs bewirkt dasselbe. |
| `Core.CommandDescriptions.Parent` | Wechselt nach oben in den Ordner, der diesen enthält (auch mit {backspace}). |
| `Core.CommandDescriptions.Copy` | Kopiert die markierten Elemente (oder das Element unter dem Cursor) in den Ordner des Zielbereichs oder an einen frei wählbaren Ort. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Verschiebt die markierten Elemente (oder das Element unter dem Cursor) in den Papierkorb; {permanent} löscht endgültig. |
| `Core.CommandDescriptions.Delete[trash]` | Verschiebt die markierten Elemente (oder das Element unter dem Cursor) in den Papierkorb; {permanent} löscht endgültig. |
| `Core.CommandDescriptions.HiddenData` | Listet Namen, Kategorien und verfügbare Längen der Zusatzdaten auf. {view} liest einen ausgewählten Wert, {copy} exportiert eine zulässige Auswahl, und {delete} fordert das Löschen an. Die Inventarisierung erweiterter Attribute unter Windows erfordert eine ausdrückliche Genehmigung. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Blendet die Schaltflächen über jedem Bereich ein oder aus, die mit einem Klick ein Laufwerk, „Dieser PC“, einen Spezialordner, ein Lesezeichen oder einen gespeicherten Server öffnen: alles, was {locationMenuSource} und {locationMenuTarget} anbieten. |
| `Core.CommandDescriptions.Help` | Befehle und ihre aktuellen Tasten durchsehen; mit {f2} auf einer ausgewählten Zeile eine Taste zuweisen. |
| `Core.CommandDescriptions.CountFolderSizes` | Berechnet im Hintergrund die Größen der markierten Ordner (oder des Ordners unter dem Cursor); die Statuszeile summiert sie. {esc} stoppt die Berechnung. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Anzeigen |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Bearbeiten |
| `Core.CommandKeyBar.EditNew` | Neue Datei |
| `Core.CommandKeyBar.Copy` | Kopieren |
| `Core.CommandKeyBar.Move` | Verschieben |
| `Core.CommandKeyBar.MakeDirectory` | Neuer Ordner |
| `Core.CommandKeyBar.Delete` | Löschen |
| `Core.CommandKeyBar.DeletePermanent` | Löschen! |
| `Core.CommandKeyBar.Exit` | Beenden |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;administrator;erhöhte rechte;erhöhen;UAC;benutzerkontensteuerung;ausführen als;als administrator ausführen;elevate;run as |
| `Core.CommandKeywords.FindDeleted` | wiederherstellen;wiederherstellung;gelöschte dateien;gelöschte dateien suchen;gelöschtes wiederherstellen;verlorene dateien;datenrettung;retten;datenträgerabbild;image;laufwerk scannen;laufwerk durchsuchen;undelete;recover;recovery |
| `Core.CommandKeywords.Settings` | optionen;voreinstellungen;konfiguration;konfigurieren;einrichten;anpassen;spalten;settings;options;setup |
| `Core.CommandKeywords.Pack` | zip;cab;komprimieren;archiv erstellen;archivieren;zippen;compress |
| `Core.CommandKeywords.Delete` | entfernen;papierkorb;wegwerfen;remove;delete;erase;trash |
| `Core.CommandKeywords.DeletePermanent` | endgültig entfernen;dauerhaft löschen;unwiderruflich löschen;permanent löschen;vernichten;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Anzeigen |
| `Core.CommandTitles.ViewAlternate` | Als Hex anzeigen / alternativer Betrachter |
| `Core.CommandTitles.Edit` | Bearbeiten |
| `Core.CommandTitles.EditNew` | Neue Datei bearbeiten… |
| `Core.CommandTitles.Copy` | Kopieren… |
| `Core.CommandTitles.Duplicate` | Hier duplizieren… |
| `Core.CommandTitles.Move` | Verschieben / umbenennen… |
| `Core.CommandTitles.Rename` | Direkt umbenennen |
| `Core.CommandTitles.MakeDirectory` | Ordner erstellen… |
| `Core.CommandTitles.Delete` | Löschen… |
| `Core.CommandTitles.DeletePermanent` | Endgültig löschen… |
| `Core.CommandTitles.Open` | Öffnen |
| `Core.CommandTitles.Properties` | Eigenschaften |
| `Core.CommandTitles.PermissionsOwnership` | Berechtigungen und Besitz… |
| `Core.CommandTitles.HiddenData[windows]` | Datenströme und Attribute |
| `Core.CommandTitles.HiddenData[macOS]` | Erweiterte Attribute und Ressourcenzweig |
| `Core.CommandTitles.HiddenData[linux]` | Erweiterte Attribute |
| `Core.CommandTitles.FileRecord` | Dateisystemdetails… |
| `Core.CommandTitles.Reveal[windows]` | Im Datei-Explorer anzeigen |
| `Core.CommandTitles.Reveal[macOS]` | Im Dateimanager anzeigen |
| `Core.CommandTitles.Reveal[linux]` | Im Dateimanager anzeigen |
| `Core.CommandTitles.Checksum` | Prüfsummen berechnen… |
| `Core.CommandTitles.Pack` | In Archiv packen… |
| `Core.CommandTitles.Unpack` | Entpacken… |
| `Core.CommandTitles.TestArchive` | Archivintegrität testen |
| `Core.CommandTitles.Undo` | Letzten Vorgang rückgängig machen… |
| `Core.CommandTitles.StorageAttributes` | NTFS-Komprimierung… |
| `Core.CommandTitles.EfsFileBackup` | EFS-Schlüssel sichern… |
| `Core.CommandTitles.BulkRename` | Mehrfach umbenennen… |
| `Core.CommandTitles.RemoveFromSet` | Aus Menge entfernen (Elemente bleiben erhalten) |
| `Core.CommandTitles.DiskSpace` | Speicherbelegung… |
| `Core.CommandTitles.FindDeleted` | Gelöschte Dateien wiederherstellen… |
| `Core.CommandTitles.OpenAdministratorWindow` | FileCat als Administrator öffnen… |
| `Core.CommandTitles.Exit` | Beenden |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} Warnung |
| `Core.Counts.CountWarnings#other` | {count} Warnungen |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Bild |
| `Core.Inspect.Format` | Format |
| `Core.Inspect.Dimensions` | Abmessungen |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} Pixel |
| `Core.Inspect.Pixels` | Pixel |
| `Core.Inspect.CountPixels#one` | {count} Pixel |
| `Core.Inspect.CountPixels#other` | {count} Pixel |
| `Core.Inspect.ValueMegapixels` | {value} Megapixel |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Die Abmessungen konnten nicht aus dem Header gelesen werden. |
| `Core.Inspect.Color` | Farbe |
| `Core.Inspect.Grayscale` | Graustufen |
| `Core.Inspect.GrayscaleWithAlpha` | Graustufen mit Alphakanal |
| `Core.Inspect.RGBWithAlpha` | RGB mit Alphakanal |
| `Core.Inspect.Interlaced` | Interlacing |
| `Core.Inspect.YesAdam7` | ja (Adam7) |
| `Core.Inspect.No` | nein |
| `Core.Inspect.Animation` | Animation |
| `Core.Inspect.CountFramesAPNG#one` | {count} Einzelbild (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} Einzelbilder (APNG) |
| `Core.Inspect.ColorProfile` | Farbprofil |
| `Core.Inspect.EmbeddedICCProfileName` | eingebettetes ICC-Profil „{name}“ |
| `Core.Inspect.EmbeddedICCProfile` | eingebettetes ICC-Profil |
| `Core.Inspect.Resolution` | Auflösung |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Codierung |
| `Core.Inspect.Baseline` | Baseline |
| `Core.Inspect.Lossless` | verlustfrei |
| `Core.Inspect.Orientation` | Ausrichtung |
| `Core.Inspect.Normal` | normal |
| `Core.Inspect.MirroredHorizontally` | horizontal gespiegelt |
| `Core.Inspect.Rotated90Clockwise` | um 90° im Uhrzeigersinn gedreht |
| `Core.Inspect.EXIFBlockCouldNotRead` | Der EXIF-Block konnte nicht gelesen werden. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | „{name}“ nach {destination} kopieren |
| `Core.JobTitles.CopyCountItemsDestination#one` | {count} Element nach {destination} kopieren |
| `Core.JobTitles.CopyCountItemsDestination#other` | {count} Elemente nach {destination} kopieren |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | „{name}“ in den Papierkorb verschieben |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | „{name}“ in den Papierkorb verschieben |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | {count} Element in den Papierkorb verschieben |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | {count} Elemente in den Papierkorb verschieben |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | {count} Element in den Papierkorb verschieben |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | {count} Elemente in den Papierkorb verschieben |
| `Core.JobTitles.DeleteNamePermanently` | „{name}“ endgültig löschen |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | {count} Element endgültig löschen |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | {count} Elemente endgültig löschen |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Das Element wird von einem anderen Programm oder Fenster verwendet (zum Beispiel von einem geöffneten Betrachter oder Editor oder von einem Virenscan). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Der Zugriff wurde verweigert. Wenn das Ziel ein geschützter Ordner ist, wird FileCat möglicherweise von der Windows-Funktion „Überwachter Ordnerzugriff“ blockiert. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Der Cloudspeicheranbieter (zum Beispiel OneDrive) ist nicht verfügbar, daher kann diese nur online verfügbare Datei nicht gelesen werden. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Die Datei ist verschlüsselt (EFS), und das Ziel kann die Verschlüsselung nicht beibehalten. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Nicht gelöscht: Dieser Speicherort hat keinen Papierkorb (Netzwerkfreigaben und die meisten Wechsellaufwerke). Es wurde nichts geändert. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Nicht gelöscht: Dieser Speicherort hat keinen nutzbaren Papierkorb (manche Netzwerkspeicherorte und Wechseldatenträger haben keinen). Es wurde nichts geändert. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Aus dem Papierkorb wurde „{path}“ wiederhergestellt. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Aus dem Papierkorb wurde „{path}“ wiederhergestellt. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Das Element wurde in den Papierkorb verschoben, aber sein Platz dort ist unbekannt. Prüfen Sie es im Papierkorb. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Das Element wurde in den Papierkorb verschoben, aber sein Platz dort ist unbekannt. Prüfen Sie es im Papierkorb. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} und {b} |
| `Core.Lists.ListAndEnd` | {a} und {b} |
| `Core.Lists.AndCountMore#one` | und {count} weiteres |
| `Core.Lists.AndCountMore#other` | und {count} weitere |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Wird geplant |
| `Core.Names.JobStateName[queued]` | In Warteschlange |
| `Core.Names.JobStateName[running]` | Wird ausgeführt |
| `Core.Names.JobStateName[awaitingDecision]` | Wartet auf Entscheidung |
| `Core.Names.JobStateName[pausing]` | Wird angehalten |
| `Core.Names.JobStateName[paused]` | Angehalten |
| `Core.Names.JobStateName[stopping]` | Wird gestoppt |
| `Core.Names.JobStateName[canceled]` | Abgebrochen |
| `Core.Names.JobStateName[interrupted]` | Unterbrochen |
| `Core.Names.JobStateName[reconciliation]` | Abgleich |
| `Core.Names.JobStateName[completed]` | Abgeschlossen |
| `Core.Names.JobStateName[completedWithIssues]` | Abgeschlossen mit Problemen |
| `Core.Names.JobStateName[failed]` | Fehlgeschlagen |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} Byte |
| `Core.Units.Bytes#other` | {count} Bytes |
| `Core.Units.UnknownSize` | unbekannte Größe |
| `Core.Units.RateBelowOne` | \<1 Byte/s |
| `Core.Units.RateBytes` | {value} B/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} Sekunde |
| `Core.Units.Seconds#other` | {count} Sekunden |
| `Core.Units.TimeAFewSeconds` | wenige Sekunden |
| `Core.Units.TimeAbout` | etwa {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – Administratorfenster |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | FileCat konnte nicht einschränken, woher sein Administratorstartprogramm Code lädt. Es wurde nichts gestartet. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Das Administratorstartprogramm von FileCat hat den eigenen Ordner nicht gefunden. Es wurde nichts gestartet. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Das Administratorstartprogramm von FileCat konnte die .NET-Laufzeiteinstellungen nicht aus seiner Umgebung entfernen. Es wurde nichts gestartet. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | FileCat konnte {path} nicht als Administrator starten (Windows-Fehler {code}). Installieren Sie FileCat neu, falls die Datei fehlt. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Das Administratorstartprogramm von FileCat konnte FileCat nicht starten. Es wurde nichts ausgeführt. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Desktopverknüpfung erstellen |
| `Setup.Desktop.Shortcuts` | Verknüpfungen: |
| `Setup.Desktop.StartFileCat` | FileCat starten |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Das FileCat-Setup für ARM64 erfordert Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Das FileCat-Setup erfordert mindestens Windows 10 Version 1607 oder Windows Server 2016. |
| `Setup.Desktop.ClosingFileCat` | FileCat wird geschlossen… |
| `Setup.Desktop.FileCatStillRunning` | FileCat wird noch ausgeführt |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Möglicherweise fragt das Programm nach laufenden Vorgängen oder nicht gespeicherten Änderungen. Beantworten Sie die Frage in FileCat und wählen Sie dann „Erneut prüfen“. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Mit „FileCat beenden“ werden die laufenden Vorgänge sofort gestoppt, und nicht gespeicherte Änderungen gehen verloren. |
| `Setup.Desktop.CheckAgain` | Erneut prüfen |
| `Setup.Desktop.EndFileCat` | FileCat beenden |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | filecat-tui für neue Terminals zu {variable} hinzufügen |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Wählen Sie einen lokalen Installationsordner ohne Links oder Junctions aus. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Schließen Sie das installierte FileCat Terminal und sein Archivhilfsprogramm und versuchen Sie dann erneut, das Setup auszuführen. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Dateimanager |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Dateimanager mit mehreren Bereichen, integrierten Betrachtern und Dateiwiederherstellung |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Bearbeiten/Übernahme prüfen   {f4} Editor   {f5} Kopie speichern   {f8} Verwerfen   {esc} Bearbeitung behalten` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Prüf.  {f4} Edit.  {f5} Kopie  {f8} Verwerfen  {esc} Halten` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Entsperren   {backspace} Löschen   {ctrlU} Leeren   {esc} Bearbeitung behalten` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Entsp.  {backspace} Lösch.  {ctrlU} Leeren  {esc} Halten` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Packen  {f2} Format  {f3} Pfade  {pgUp}/{pgDn} Details  {ctrlU} Leeren  {esc} Abbrechen` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Packen  {f2} Format  {f3} Pfade  {esc} Abbrechen` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Ausgeblendete Markierungen   {pgUp}/{pgDn} Auswahl   {word} tippen, dann {enter}   {esc} Archiv unverändert lassen` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Ausgebl. Markierungen   {word} tippen, dann {enter}   {esc} Archiv unverändert lassen` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Ausgebl.  {word} tippen, dann {enter}  {esc} Behalten` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Filter anwenden   {up}/{down} Verlauf   {ctrlU} Text leeren   {esc} Abbrechen` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Anwenden  {up}/{down} Verlauf  {ctrlU} Leeren  {esc} Abbrechen` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Hier bleiben   {ctrlU} Leeren   {esc} Zurück zur Ausgangsposition` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Bleiben  {ctrlU} Leeren  {esc} Zurück` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Öffnen  {backspace} Hoch  {f3} Anzeigen  {tab} Bereich  {f1} Hilfe  {f10} Beenden` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Öffnen  {backspace} Hoch  {f3} Anzeigen  {tab} Bereich  {f10} Beenden` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Öffnen  {backspace} Hoch  {f3} Anzeigen  {f10} Beenden` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Öffnen  {backspace} Hoch  {f10} Beenden` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Abschnitte  {up}/{down} Zeilen  {pgUp}/{pgDn} Seiten  {slash} Suchen  {question} Rückwärts  {n}/{shiftN} Treffer  {k} Tasten  {t} Design  {esc} Zurück` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Abschnitte  {pgUp}/{pgDn} Seiten  {slash}{question} Suchen  {n}/{shiftN}  {k} Tasten  {t} Design  {esc} Zurück` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Abschnitte  {slash}{question} Suchen  {k} Tasten  {t} Design  {esc} Zurück` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Abschnitte  {slash}{question} Suchen  {k} Tasten  {esc} Zurück` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Scrollen  {home}/{end}  {slash} Suchen  {n}/{shiftN} Treffer  {colon} Zur Zeile` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Suchen  {n}/{shiftN} Treffer  {colon} Zur Zeile` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Suchen  {n}/{shiftN} Treffer  {colon} Zeile` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Suchen  {n}/{shiftN} Treffer` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Suchen` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Vorgang  {c} Genaue Archivbereinigung prüfen  {pgUp}/{pgDn} Belege  {esc} Zurück` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Vorgang  {c} Bereinigung prüfen  {pgUp}/{pgDn} Belege  {esc} Zurück` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Vorgang  {c} Berein.  {pgUp}/{pgDn} Belege  {esc} Zurück` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Vorgang  {up}/{down} Quelle  {r} Aktuelle untersuchen  {pgUp}/{pgDn} Details  {esc} Zurück` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Vorgang  {up}/{down} Quelle  {r} Untersuchen  {pgUp}/{pgDn} Details  {esc} Zurück` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Vorgang  {up}/{down} Quelle  {r} Untersuchen  {esc} Zurück` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `{word} tippen, dann {enter}   {pgUp}/{pgDn} Scrollen   {esc} Behalten` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `{word} tippen, dann {enter}   {esc} Behalten` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | filecat-tui erfordert ein interaktives Terminal. Bei SSH lässt sich mit {ssh} ein PTY anfordern. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: {variable} ist auf keinen verwendbaren Terminaltyp gesetzt; die Variable passend zum Terminal setzen (zum Beispiel {example}) und erneut starten. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: {elevated} startet mit Standardeinstellungen und lehnt {profile}, {data}, {choosedir} und {theme} ab. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: Eine andere FileCat-Sitzung ändert gerade Dateien für dieses Konto; es wird bis zu {wait} gewartet ({ctrlC} zum Abbrechen). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | In den Bereichen listet {f1} alle Tasten auf, und {f10} beendet das Programm. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Wechseln  1–9 Wechseln  {a} Diesen Ordner hinzufügen  {d} Entfernen  {esc} Zurück` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Wechseln  {a} Hinzufügen  {d} Entfernen  {esc} Zurück` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Auf Gerät erstellen   {ctrlU} Leeren   {esc} Abbrechen` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Erstellen   {esc} Abbrechen` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Endgültig löschen  {f3} Vollständiger Pfad  {esc} Abbrechen` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Löschen  {f3} Pfad  {esc} Abbrechen` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | ENDGÜLTIG LÖSCHEN |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | IN DEN PAPIERKORB VERSCHIEBEN |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | IN DEN PAPIERKORB VERSCHIEBEN |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Zum endgültigen Löschen {word} tippen, dann {enter} drücken. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Gelöscht wird genau das Geprüfte; es bleibt keine Kopie. Links werden als Links gelöscht, nie verfolgt. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Es bleibt keine Kopie. Links werden gelöscht, nie verfolgt. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Es kommt in den Papierkorb auf seinem eigenen Dateisystem. Nichts wird gelöscht. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Es kommt in den Papierkorb; nichts wird gelöscht. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Es kommt in den Papierkorb auf seinem eigenen Dateisystem. Nichts wird gelöscht. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Es kommt in den Papierkorb; nichts wird gelöscht. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Bisher {count} Element darin gezählt; gelesen wird |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | Bisher {count} Elemente darin gezählt; gelesen wird |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Der Ordner oder die Auswahl hat sich seit dieser Prüfung geändert: Mit {esc} und dann {review} wird erneut geprüft. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Endgültig löschen   {f4} Ausgeblendete Markierungen   {up}/{down} {pgUp}/{pgDn} Scrollen   {esc} Abbrechen` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Endgültig löschen  {f4} Ausgebl. Markierungen  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Endgültig löschen  {f4} Ausgebl.  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Löschen  {f4} Ausgebl.  {up}/{down} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} In den Papierkorb verschieben   {f4} Ausgeblendete Markierungen   {up}/{down} {pgUp}/{pgDn} Scrollen   {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} In den Papierkorb verschieben  {f4} Ausgebl.  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Papierkorb  {f4} Ausgebl.  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Papierkorb  {f4} Ausgebl.  {up}/{down} Scroll.  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} In den Papierkorb verschieben   {f4} Ausgeblendete Markierungen   {up}/{down} {pgUp}/{pgDn} Scrollen   {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} In den Papierkorb verschieben  {f4} Ausgebl.  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Papierkorb  {f4} Ausgebl.  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Abbrechen` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Papierkorb  {f4} Ausgebl.  {up}/{down} Scroll.  {esc} Abbrechen` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Umbenennen  {up}/{down}/{tab} Feld  {space} Ein/Aus  {esc} Abbrechen` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Umbenennen  {tab} Feld  {space} Ein/Aus  {esc} Abbrechen` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Umbenennen  {tab} Feld  {esc} Abbrechen` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Alle Arten oder SHA-256  {up}/{down} Wählen  {f5} Hash kopieren  {ctrlU} Leeren  {esc} Zurück` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hashwerte  {up}/{down} Wählen  {f5} Hash kopieren  {ctrlU} Leeren  {esc} Zurück` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hashwerte  {up}/{down} Wählen  {f5} Kopieren  {esc} Zurück` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hashwerte  {f5} Kopieren  {esc} Zurück` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Erstellen  {f2} Art  {f3} Relativ  {pgUp}/{pgDn} Liste  {esc} Abbrechen` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Erstellen  {f2} Art  {f3} Relativ  {esc} Abbrechen` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Erstellen  {f2} Art  {esc} Abbrechen` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Neu lesen   {up}/{down} & {pgUp}/{pgDn} Scrollen   {esc} Eigenschaften` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Neu lesen  {up}/{down} {pgUp}/{pgDn} Scrollen  {esc} Eigenschaften` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Neu lesen  {up}/{down} Scrollen  {esc} Eigenschaften` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Wählen  {enter} Untersuchen  {r} Neu suchen  {esc} Bereiche` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Wählen  {enter} Untersuchen  {r} Neu suchen  {esc} Bereiche` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Dies kann nicht rückgängig gemacht werden: {word} tippen, dann {enter} drücken. |
| `Terminal.Session.TypeWord` | {word} tippen \> |
| `Terminal.Session.Delete` | löschen |
| `Terminal.Session.Replace` | ersetzen |
| `Terminal.Session.Discard` | verwerfen |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Tippen filtert   {enter} Auswahl ausführen   {up}/{down} Wählen   {pgUp}/{pgDn} Scrollen   {esc} Bereiche` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Ausführen  {up}/{down} Wählen  {pgUp}/{pgDn} Scrollen  {esc} Bereiche` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Ausführen  {up}/{down} Wählen  {esc} Bereiche` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Vorschau  {enter} Behalten und speichern  {esc} Abbrechen` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Vorschau  {enter} Speichern  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Zusatzdaten   {m} Modus   {l} ACLs   {r} Neu lesen   {up}/{down} Scrollen   {esc} Bereiche` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Zusatz  {m} Modus  {l} ACL  {r} Neu  {up}/{down} Scrollen  {esc} Bereiche` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Differenz  {pgUp}/{pgDn} Zeilen  {tab} Text/Hex  {p} Pfade  {esc} Zurück` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Differenz  {pgUp}/{pgDn} Zeilen  {tab} Text/Hex  {p} Pfade  {esc} Zurück` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Differenz  {pgUp}/{pgDn} Zeilen  {tab} Modus  {p} Pfade  {esc} Zurück` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Differenz  {tab} Modus  {p} Pfade  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Modus  {c} Tabulatoren  {p} Pfade  {esc} Zurück` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Modus  {p} Pfade  {esc} Zurück` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Modus  {p} Pfade  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Speichern abschließen  {b} Bytes zurücksetzen  {esc} Verlassen und Journal behalten` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Abschließen  {b} Zurücksetzen  {esc} Verlassen mit Journal` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Pfeile/HJKL Bewegen  {pgUp}/{pgDn} Seite  {g} Gehe zu  {e} Bearb.  {u} Rückgängig  {y} Wdh.` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Pfeile Bewegen  {pgUp}/{pgDn} Seite  {g} Gehe zu  {e} Bearb.  {u} Rückgängig  {y} Wdh.` |

### 5. French (fr)

Plural categories of the language: `#one`, `#many`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} fichier |
| `App.Counts.CountFiles#many` | {count} fichiers |
| `App.Counts.CountFiles#other` | {count} fichiers |
| `App.Counts.CountFolders#one` | {count} dossier |
| `App.Counts.CountFolders#many` | {count} dossiers |
| `App.Counts.CountFolders#other` | {count} dossiers |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Fichiers |
| `App.Find.Find` | \_Rechercher |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Fichier |
| `App.MainMenuModel.Mark` | \_Marquage |
| `App.MainMenuModel.Navigate` | \_Navigation |
| `App.MainMenuModel.Commands` | \_Commandes |
| `App.MainMenuModel.Panels` | \_Volets |
| `App.MainMenuModel.View` | \_Affichage |
| `App.MainMenuModel.Tools` | \_Outils |
| `App.MainMenuModel.Help` | Ai\_de |
| `App.MainMenuModel.Archives` | \_Archives |
| `App.MainMenuModel.Inspect` | \_Inspection |
| `App.MainMenuModel.WorkingSets` | \_Ensembles de travail |
| `App.MainMenuModel.Registry` | \_Registre |
| `App.MainMenuModel.Arrange` | \_Disposition |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Vers le volet {number} : {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Vers le volet {number} : {path} |
| `App.MainWindow.CurrentDestination` | Il s’agit de la destination actuelle. |
| `App.MainWindow.BackHistory` | Historique de la commande Retour |
| `App.MainWindow.ForwardHistory` | Historique de la commande Suivant |
| `App.MainWindow.FocusReturnedItem` | Focus revenu sur {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | S’arrête à la prochaine étape sûre. Les étapes terminées sont conservées. |
| `App.OperationCenter.Preparing[preparing]` | Préparation en cours |
| `App.OperationCenter.Preparing[readingArchive]` | Lecture de l’archive en cours |
| `App.OperationCenter.Preparing[rebuilding]` | Reconstruction en cours |
| `App.OperationCenter.Preparing[checking]` | Vérification en cours |
| `App.OperationCenter.Preparing[saving]` | Enregistrement en cours |
| `App.OperationCenter.Preparing[finishingSafely]` | Finalisation sécurisée en cours |
| `App.OperationCenter.DoneTotalItems#one` | {done} sur {total} élément |
| `App.OperationCenter.DoneTotalItems#many` | {done} sur {total} éléments |
| `App.OperationCenter.DoneTotalItems#other` | {done} sur {total} éléments |
| `App.OperationCenter.EstimatingTimeLeft` | estimation du temps restant en cours… |
| `App.OperationCenter.CountNotProcessed#one` | {count} non traité |
| `App.OperationCenter.CountNotProcessed#many` | {count} non traités |
| `App.OperationCenter.CountNotProcessed#other` | {count} non traités |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Déplacement vers la Corbeille en cours |
| `App.OperationCenter.MovingRecycleBin[trash]` | Déplacement vers la Corbeille en cours |
| `App.OperationCenter.VerifyingPercent` | vérification en cours, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | L’état de la récupération est disponible lorsqu’une action démarre. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | État de l’action de récupération non disponible. Examinez l’opération et le journal des opérations. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | {count} nouveau problème, {total} au total. Dernier : {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} nouveaux problèmes, {total} au total. Dernier : {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} nouveaux problèmes, {total} au total. Dernier : {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Les derniers détails dépassent la limite de conservation. Consultez le nombre de problèmes. |
| `App.OperationCenter.IssueDetailsUnavailable` | Détails du problème non disponibles. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Copier |
| `App.OperationDialogs.Copy[move]` | Déplacer |
| `App.OperationDialogs.Copy2[copy]` | Copier |
| `App.OperationDialogs.Copy2[move]` | Déplacer |
| `App.OperationDialogs.CopyNameSize[copy]` | Copier « {name} » ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Déplacer « {name} » ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Copier {count} élément |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Copier {count} éléments |
| `App.OperationDialogs.CopyCountItems[copy]#other` | Copier {count} éléments |
| `App.OperationDialogs.CopyCountItems[move]#one` | Déplacer {count} élément |
| `App.OperationDialogs.CopyCountItems[move]#many` | Déplacer {count} éléments |
| `App.OperationDialogs.CopyCountItems[move]#other` | Déplacer {count} éléments |
| `App.OperationDialogs.To` | Vers : |
| `App.OperationDialogs.PanelNumber` | Vers (volet {number}) : |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Aucun volet cible. Tapez le dossier vers lequel copier. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Aucun volet cible. Tapez le dossier vers lequel déplacer. |
| `App.OperationDialogs.EnterDestinationFolder` | Saisissez un dossier de destination. |
| `App.OperationDialogs.Destination` | Destination |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Ce fichier CAB est signé numériquement. La modification retire sa signature numérique. L’opération vous demande de le confirmer avant de reconstruire le fichier CAB. |
| `App.OperationDialogs.AskEachTime` | Demander à chaque fois |
| `App.OperationDialogs.SkipExisting` | Ignorer les éléments existants |
| `App.OperationDialogs.Replace` | Remplacer |
| `App.OperationDialogs.ReplaceIfNewer` | Remplacer si plus récent |
| `App.OperationDialogs.KeepBothRenameCopy` | Conserver les deux : renommer la copie |
| `App.OperationDialogs.SizeMetadataFast` | Taille et métadonnées (rapide) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | tous les fichiers (masque, par exemple \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | sans limite |
| `App.OperationDialogs.IfItemAlreadyExists` | Si un élément existe déjà : |
| `App.OperationDialogs.Verification` | Vérification : |
| `App.OperationDialogs.SpeedLimitMBS` | Limite de vitesse (Mo/s) : |
| `App.OperationDialogs.Options` | Options |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Inclure {count} élément marqué masqué par le filtre |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Inclure {count} éléments marqués masqués par le filtre |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | Inclure {count} éléments marqués masqués par le filtre |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} démarre immédiatement · Mettre en file d’attente attend les autres opérations sur le même lecteur · la destination est figée après le démarrage |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Une autre application peut modifier ce fichier distant après la vérification finale de FileCat. Si vous choisissez Remplacer, cette modification plus récente pourrait être perdue. Choisissez Conserver les deux : renommer la copie pour conserver cette destination. |
| `App.OperationDialogs.Cancel` | Annuler |
| `App.OperationDialogs.Queue` | Mettre en file d’attente |
| `App.OperationDialogs.CheckingDestination` | Vérification de la destination en cours… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Supprimer définitivement « {name} » ? Cette action ne peut pas être annulée. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Déplacer « {name} » vers la Corbeille ? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Déplacer « {name} » vers la Corbeille ? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Il s’agit des éléments d’origine à leur emplacement, et non de simples entrées de l’ensemble de résultats. Pour seulement les retirer de l’ensemble, utilisez la commande Retirer de l’ensemble de résultats. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Supprimer aussi {count} élément marqué actuellement masqué par le filtre |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Supprimer aussi {count} éléments marqués actuellement masqués par le filtre |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Supprimer aussi {count} éléments marqués actuellement masqués par le filtre |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} élément ne peut pas être déplacé vers la Corbeille : |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | {count} éléments ne peuvent pas être déplacés vers la Corbeille : |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} éléments ne peuvent pas être déplacés vers la Corbeille : |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} élément ne peut pas être déplacé vers la Corbeille : |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | {count} éléments ne peuvent pas être déplacés vers la Corbeille : |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} éléments ne peuvent pas être déplacés vers la Corbeille : |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Laisser ces éléments intacts |
| `App.OperationDialogs.DeletePermanently` | Supprimer définitivement |
| `App.OperationDialogs.DeletePermanently2` | Supprimer définitivement |
| `App.OperationDialogs.Delete` | Supprimer |
| `App.OperationDialogs.NameAlreadyExistsFolder` | L’élément « {name} » existe déjà dans le dossier {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | L’élément existant sera conservé dans ce dossier sous le nom « {name} ». |
| `App.OperationDialogs.Replace2` | Remplacer |
| `App.OperationDialogs.ShowSpeedHistory` | Afficher l’historique de vitesse |
| `App.OperationDialogs.HideSpeedHistory` | Masquer l’historique de vitesse |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Cet élément ne peut pas être déplacé vers la Corbeille. |
| `App.Operations.TheseItemsCannotRecycled#many` | Ces éléments ne peuvent pas être déplacés vers la Corbeille. |
| `App.Operations.TheseItemsCannotRecycled#other` | Ces éléments ne peuvent pas être déplacés vers la Corbeille. |
| `App.Operations.DeleteSummaryPermanently` | Supprimer définitivement {summary} ? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Le lecteur {device} ne répond pas. Les autres lecteurs continuent de fonctionner. Ses opérations reprennent lorsqu’il répond de nouveau. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} élément marqué masqué dans ce volet est exclu. Effacez la recherche rapide pour l’inclure. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | {count} éléments marqués masqués dans ce volet sont exclus. Effacez la recherche rapide pour les inclure. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} éléments marqués masqués dans ce volet sont exclus. Effacez la recherche rapide pour les inclure. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | {count} élément retiré de l’ensemble de résultats. Rien n’a été supprimé. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | {count} éléments retirés de l’ensemble de résultats. Rien n’a été supprimé. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | {count} éléments retirés de l’ensemble de résultats. Rien n’a été supprimé. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | {count} chemin d’accès UNC copié dans le Presse-papiers. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | {count} chemins d’accès UNC copiés dans le Presse-papiers. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | {count} chemins d’accès UNC copiés dans le Presse-papiers. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat exécute {count} opération sur des fichiers. La déconnexion l’interrompt et FileCat l’examine au prochain démarrage. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | FileCat exécute {count} opérations sur des fichiers. La déconnexion les interrompt et FileCat les examine au prochain démarrage. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat exécute {count} opérations sur des fichiers. La déconnexion les interrompt et FileCat les examine au prochain démarrage. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} éditeur hexadécimal contient des modifications non enregistrées. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | {count} éditeurs hexadécimaux contiennent des modifications non enregistrées. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} éditeurs hexadécimaux contiennent des modifications non enregistrées. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title} : échec – {summary} ({operations} affiche les détails) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | {count} élément en cours de vérification pour la Corbeille… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | {count} éléments en cours de vérification pour la Corbeille… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | {count} éléments en cours de vérification pour la Corbeille… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | {count} élément en cours de vérification pour la Corbeille… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | {count} éléments en cours de vérification pour la Corbeille… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | {count} éléments en cours de vérification pour la Corbeille… |
| `App.Operations.DriveLetter` | Lecteur {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | temps restant : {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Rapport FileCat sur l’espace disque |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Vue filtrée capturée |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Lignes sélectionnées capturées |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Résultat complet non filtré |
| `Core.Analysis.CapturedScope` | Étendue capturée |
| `Core.Analysis.ObservedUTC` | Observation (UTC) |
| `Core.Analysis.MetricMetric` | Mesure : {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Taille des fichiers |
| `Core.Analysis.FileSize[uniqueFileSize]` | Taille des fichiers uniques |
| `Core.Analysis.FileSize[onDisk]` | Sur le disque – déclaré |
| `Core.Analysis.FileSize[files]` | Fichiers |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Octets logiques par chemin d’accès de fichier observé. Les alias peuvent être comptés plusieurs fois. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Une identité de fichier vérifiée est comptée une seule fois dans l’étendue. Les identités non vérifiées figurent à part. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Allocation déclarée par le fournisseur sur des bases compatibles. Il ne s’agit pas d’un espace exclusif ni d’un espace récupérable garanti. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Chemins d’accès de fichiers observés. La couverture inconnue de l’espace de noms figure à part. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Parcours complet selon la stratégie capturée |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | OBSERVATIONS PARTIELLES – il ne s’agit pas d’un inventaire complet |
| `Core.Analysis.Freshness` | Fraîcheur |
| `Core.Analysis.Observed[observed]` | Données observées |
| `Core.Analysis.Observed[possiblyStale]` | Données peut-être obsolètes |
| `Core.Analysis.Observed[sourceUnavailable]` | Source non disponible |
| `Core.Analysis.Observed[identityMismatch]` | Identité non concordante |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Noms, localisateurs et identifiants de source omis. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Emplacements affichés sensibles inclus. Les identités et les noms bruts ne sont disponibles que dans un inventaire .fcdsa complet. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Inclut des observations obtenues avec des privilèges. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Les cumuls des dossiers se chevauchent : n’additionnez pas les lignes parentes et enfants. Les allocations partagées et les imputations effectuées ailleurs ne sont pas un espace récupérable exclusif. Les mesures inconnues ne valent pas zéro. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Le résumé décrit l’étendue capturée de la source. Les lignes sélectionnées ne sont pas additionnées. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Le texte affiché est échappé et peut être abrégé. Les rapports contiennent des observations, et non une provenance authentifiée ni une autorisation d’accès aux sources consignées. |
| `Core.Analysis.CapturedReportRowsCount` | Lignes de rapport capturées : {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Analyses : aucun résultat d’analyse distinct n’a été capturé pour ce rapport. |
| `Core.Analysis.CapturedItems` | Éléments capturés |
| `Core.Analysis.Item` | Élément |
| `Core.Analysis.DisplayedLocation` | Emplacement affiché |
| `Core.Analysis.MissingStates` | États de valeur manquante |
| `Core.Analysis.Caveats` | Réserves |
| `Core.Analysis.ItemNumber` | Élément {number} |
| `Core.Analysis.NotCounted` | Non compté |
| `Core.Analysis.NotMeasured` | Non mesuré |
| `Core.Analysis.NamespaceIncomplete` | Espace de noms incomplet |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Il reste des données non mesurées. Les valeurs connues sont des sous-totaux. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Le rapport capturé dépasse ses limites de format ou de détail. Choisissez moins de lignes pour le rapport destiné à la lecture ou une exportation CSV complète. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Ce fichier CAB est une partie d’un ensemble de fichiers CAB. FileCat lit un ensemble complet, mais ne modifie pas ses parties. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Un fichier CAB peut contenir au maximum {limit} fichiers. Cette modification porterait ce nombre à {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | Archive « {name} » : test réussi pour {passed} sur {total} fichier. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | Archive « {name} » : test réussi pour {passed} sur {total} fichiers. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | Archive « {name} » : test réussi pour {passed} sur {total} fichiers. |
| `Core.Cab.CountMoreLinesNotShown#one` | {count} autre ligne n’est pas affichée. |
| `Core.Cab.CountMoreLinesNotShown#many` | {count} autres lignes ne sont pas affichées. |
| `Core.Cab.CountMoreLinesNotShown#other` | {count} autres lignes ne sont pas affichées. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Ce fichier CAB est signé numériquement. Confirmez la perte de sa signature numérique avant sa modification. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Répertorie ce qu’enregistre le journal des modifications du lecteur, du plus récent au plus ancien : chaque élément créé, modifié, renommé ou supprimé, à quel moment et dans quel dossier. {enter} accède à un élément, {view} affiche l’entrée complète. Nécessite des droits d’administrateur (NTFS et ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Choisissez un lecteur ou une image disque : ses fichiers supprimés s’ouvrent dans un nouvel onglet, pour les copier ({copy}) vers un autre lecteur. |
| `Core.CommandDescriptions.ChooseTarget` | Emplacement vers lequel {copy} et {move} copient et déplacent, avec trois volets ou plus. La commande Définir comme cible, dans l’en-tête d’un volet, a le même effet. |
| `Core.CommandDescriptions.Parent` | Remonte au dossier qui contient celui-ci ({backspace} également). |
| `Core.CommandDescriptions.Copy` | Copie les éléments marqués (ou celui sous le curseur) vers le dossier du volet cible ou vers un emplacement au choix. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Déplace les éléments marqués (ou celui sous le curseur) vers la Corbeille. {permanent} supprime définitivement. |
| `Core.CommandDescriptions.Delete[trash]` | Déplace les éléments marqués (ou celui sous le curseur) vers la Corbeille. {permanent} supprime définitivement. |
| `Core.CommandDescriptions.HiddenData` | Répertorie les noms, les catégories et les longueurs disponibles des données supplémentaires. {view} lit une valeur sélectionnée, {copy} exporte une sélection autorisée et {delete} demande la suppression. Sous Windows, l’inventaire des attributs étendus nécessite une approbation explicite. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Affiche ou masque les boutons situés au-dessus de chaque volet, qui ouvrent en un clic un lecteur, Ce PC, un dossier spécial, un signet ou un serveur enregistré : tout ce que proposent {locationMenuSource} et {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Parcourez les commandes et leurs touches actuelles. Appuyez sur {f2} dans une ligne sélectionnée pour attribuer une touche. |
| `Core.CommandDescriptions.CountFolderSizes` | Calcule en arrière-plan la taille des dossiers marqués (ou du dossier sous le curseur). La ligne d’état les additionne. {esc} arrête le calcul. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Afficher |
| `Core.CommandKeyBar.ViewAlternate` | Hexa |
| `Core.CommandKeyBar.Edit` | Éditer |
| `Core.CommandKeyBar.EditNew` | Nouveau |
| `Core.CommandKeyBar.Copy` | Copier |
| `Core.CommandKeyBar.Move` | Déplacer |
| `Core.CommandKeyBar.MakeDirectory` | Dossier |
| `Core.CommandKeyBar.Delete` | Supprimer |
| `Core.CommandKeyBar.DeletePermanent` | Supprimer ! |
| `Core.CommandKeyBar.Exit` | Quitter |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;administrateur;élévation;élever;UAC;contrôle de compte d’utilisateur;exécuter en tant que;run as |
| `Core.CommandKeywords.FindDeleted` | récupérer;récupération;annuler la suppression;restaurer des fichiers supprimés;fichiers perdus;fichiers supprimés;rechercher des fichiers supprimés;image disque;analyser un lecteur;undelete |
| `Core.CommandKeywords.Settings` | options;préférences;configuration;configurer;réglages;colonnes |
| `Core.CommandKeywords.Pack` | zip;cab;zipper;archiver;empaqueter;créer une archive |
| `Core.CommandKeywords.Delete` | retirer;effacer;enlever;jeter;corbeille;poubelle |
| `Core.CommandKeywords.DeletePermanent` | retirer définitivement;effacer définitivement;détruire;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Afficher |
| `Core.CommandTitles.ViewAlternate` | Afficher en hexadécimal / autre visionneuse |
| `Core.CommandTitles.Edit` | Éditer |
| `Core.CommandTitles.EditNew` | Éditer un nouveau fichier… |
| `Core.CommandTitles.Copy` | Copier… |
| `Core.CommandTitles.Duplicate` | Dupliquer ici… |
| `Core.CommandTitles.Move` | Déplacer / renommer… |
| `Core.CommandTitles.Rename` | Renommer sur place |
| `Core.CommandTitles.MakeDirectory` | Créer un dossier… |
| `Core.CommandTitles.Delete` | Supprimer… |
| `Core.CommandTitles.DeletePermanent` | Supprimer définitivement… |
| `Core.CommandTitles.Open` | Ouvrir |
| `Core.CommandTitles.Properties` | Propriétés |
| `Core.CommandTitles.PermissionsOwnership` | Autorisations et propriétaire… |
| `Core.CommandTitles.HiddenData[windows]` | Flux et attributs |
| `Core.CommandTitles.HiddenData[macOS]` | Attributs étendus et branche de ressources |
| `Core.CommandTitles.HiddenData[linux]` | Attributs étendus |
| `Core.CommandTitles.FileRecord` | Détails du système de fichiers… |
| `Core.CommandTitles.Reveal[windows]` | Afficher dans l’Explorateur de fichiers |
| `Core.CommandTitles.Reveal[macOS]` | Afficher dans le gestionnaire de fichiers |
| `Core.CommandTitles.Reveal[linux]` | Afficher dans le gestionnaire de fichiers |
| `Core.CommandTitles.Checksum` | Calculer les sommes de contrôle… |
| `Core.CommandTitles.Pack` | Compresser dans une archive… |
| `Core.CommandTitles.Unpack` | Extraire… |
| `Core.CommandTitles.TestArchive` | Tester l’intégrité de l’archive |
| `Core.CommandTitles.Undo` | Annuler la dernière opération… |
| `Core.CommandTitles.StorageAttributes` | Compression NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Sauvegarder la clé EFS… |
| `Core.CommandTitles.BulkRename` | Renommer en masse… |
| `Core.CommandTitles.RemoveFromSet` | Retirer de l’ensemble (conserve les éléments) |
| `Core.CommandTitles.DiskSpace` | Utilisation du disque… |
| `Core.CommandTitles.FindDeleted` | Récupérer des fichiers supprimés… |
| `Core.CommandTitles.OpenAdministratorWindow` | Ouvrir FileCat en tant qu’administrateur… |
| `Core.CommandTitles.Exit` | Quitter |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} avertissement |
| `Core.Counts.CountWarnings#many` | {count} avertissements |
| `Core.Counts.CountWarnings#other` | {count} avertissements |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Image |
| `Core.Inspect.Format` | Format |
| `Core.Inspect.Dimensions` | Dimensions |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} pixels |
| `Core.Inspect.Pixels` | Pixels |
| `Core.Inspect.CountPixels#one` | {count} pixel |
| `Core.Inspect.CountPixels#many` | {count} pixels |
| `Core.Inspect.CountPixels#other` | {count} pixels |
| `Core.Inspect.ValueMegapixels` | {value} Mpx |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Impossible de lire les dimensions dans l’en-tête. |
| `Core.Inspect.Color` | Couleur |
| `Core.Inspect.Grayscale` | niveaux de gris |
| `Core.Inspect.GrayscaleWithAlpha` | niveaux de gris avec alpha |
| `Core.Inspect.RGBWithAlpha` | RGB avec alpha |
| `Core.Inspect.Interlaced` | Entrelacement |
| `Core.Inspect.YesAdam7` | oui (Adam7) |
| `Core.Inspect.No` | non |
| `Core.Inspect.Animation` | Animation |
| `Core.Inspect.CountFramesAPNG#one` | {count} image (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} images (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} images (APNG) |
| `Core.Inspect.ColorProfile` | Profil colorimétrique |
| `Core.Inspect.EmbeddedICCProfileName` | profil ICC incorporé « {name} » |
| `Core.Inspect.EmbeddedICCProfile` | profil ICC incorporé |
| `Core.Inspect.Resolution` | Résolution |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} ppp |
| `Core.Inspect.Encoding` | Encodage |
| `Core.Inspect.Baseline` | de base |
| `Core.Inspect.Lossless` | sans perte |
| `Core.Inspect.Orientation` | Orientation |
| `Core.Inspect.Normal` | normale |
| `Core.Inspect.MirroredHorizontally` | miroir horizontal |
| `Core.Inspect.Rotated90Clockwise` | rotation de 90° dans le sens horaire |
| `Core.Inspect.EXIFBlockCouldNotRead` | Impossible de lire le bloc EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Copier « {name} » vers {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Copier {count} élément vers {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Copier {count} éléments vers {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | Copier {count} éléments vers {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Déplacer « {name} » vers la Corbeille |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Déplacer « {name} » vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Déplacer {count} élément vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Déplacer {count} éléments vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | Déplacer {count} éléments vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Déplacer {count} élément vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Déplacer {count} éléments vers la Corbeille |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | Déplacer {count} éléments vers la Corbeille |
| `Core.JobTitles.DeleteNamePermanently` | Supprimer définitivement « {name} » |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Supprimer définitivement {count} élément |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Supprimer définitivement {count} éléments |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | Supprimer définitivement {count} éléments |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | L’élément est utilisé par un autre programme ou une autre fenêtre (par exemple une visionneuse ou un éditeur ouverts ou une analyse antivirus). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Accès refusé. Si la destination est un dossier protégé, le Dispositif d’accès contrôlé aux dossiers de Windows bloque peut-être FileCat. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Fournisseur de stockage cloud (par exemple OneDrive) non disponible : impossible de lire ce fichier en ligne uniquement. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Le fichier est chiffré (EFS) et la destination ne peut pas le conserver chiffré. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Non supprimé : cet emplacement n’a pas de Corbeille (partages réseau et la plupart des lecteurs amovibles). Rien n’a été modifié. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Non supprimé : cet emplacement n’a pas de Corbeille utilisable (certains emplacements réseau et amovibles n’en ont pas). Rien n’a été modifié. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Élément « {path} » restauré depuis la Corbeille. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Élément « {path} » restauré depuis la Corbeille. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | L’élément a été déplacé vers la Corbeille, mais son emplacement dans celle-ci est inconnu. Examinez-le dans la Corbeille. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | L’élément a été déplacé vers la Corbeille, mais son emplacement dans celle-ci est inconnu. Examinez-le dans la Corbeille. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} et {b} |
| `Core.Lists.ListAndEnd` | {a} et {b} |
| `Core.Lists.AndCountMore#one` | et {count} autre |
| `Core.Lists.AndCountMore#many` | et {count} autres |
| `Core.Lists.AndCountMore#other` | et {count} autres |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label} : {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Planification en cours |
| `Core.Names.JobStateName[queued]` | En file d’attente |
| `Core.Names.JobStateName[running]` | En cours d’exécution |
| `Core.Names.JobStateName[awaitingDecision]` | En attente d’une décision |
| `Core.Names.JobStateName[pausing]` | Suspension en cours |
| `Core.Names.JobStateName[paused]` | Suspendue |
| `Core.Names.JobStateName[stopping]` | Arrêt en cours |
| `Core.Names.JobStateName[canceled]` | Annulée |
| `Core.Names.JobStateName[interrupted]` | Interrompue |
| `Core.Names.JobStateName[reconciliation]` | Rapprochement |
| `Core.Names.JobStateName[completed]` | Terminée |
| `Core.Names.JobStateName[completedWithIssues]` | Terminée avec des problèmes |
| `Core.Names.JobStateName[failed]` | Échec |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} Ko |
| `Core.Units.SizeKiB` | {value} Kio |
| `Core.Units.Bytes#one` | {count} octet |
| `Core.Units.Bytes#many` | {count} octets |
| `Core.Units.Bytes#other` | {count} octets |
| `Core.Units.UnknownSize` | taille inconnue |
| `Core.Units.RateBelowOne` | \< 1 o/s |
| `Core.Units.RateBytes` | {value} o/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} seconde |
| `Core.Units.Seconds#many` | {count} secondes |
| `Core.Units.Seconds#other` | {count} secondes |
| `Core.Units.TimeAFewSeconds` | quelques secondes |
| `Core.Units.TimeAbout` | environ {duration} |
| `Core.Units.TimeRangeMin` | {low} à {high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – fenêtre administrateur |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | FileCat n’a pas pu limiter les emplacements à partir desquels son lanceur administrateur charge du code. Rien n’a été démarré. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Le lanceur administrateur de FileCat n’a pas trouvé son propre dossier. Rien n’a été démarré. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Le lanceur administrateur de FileCat n’a pas pu retirer de son environnement les paramètres du runtime .NET. Rien n’a été démarré. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | FileCat n’a pas pu démarrer {path} en tant qu’administrateur (erreur Windows {code}). Réinstallez FileCat si le fichier est manquant. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Le lanceur administrateur de FileCat n’a pas pu démarrer FileCat. Rien n’a été exécuté. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Créer un raccourci sur le Bureau |
| `Setup.Desktop.Shortcuts` | Raccourcis : |
| `Setup.Desktop.StartFileCat` | Démarrer FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Le programme d’installation de FileCat pour ARM64 nécessite Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Le programme d’installation de FileCat nécessite Windows 10 version 1607 ou ultérieure, ou Windows Server 2016 ou version ultérieure. |
| `Setup.Desktop.ClosingFileCat` | Fermeture de FileCat en cours… |
| `Setup.Desktop.FileCatStillRunning` | FileCat toujours en cours d’exécution |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | L’application pose peut-être une question sur des opérations en cours ou des modifications non enregistrées. Répondez-y dans FileCat, puis choisissez Vérifier à nouveau. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Arrêter FileCat met immédiatement fin à ses opérations en cours et les modifications non enregistrées sont perdues. |
| `Setup.Desktop.CheckAgain` | Vérifier à nouveau |
| `Setup.Desktop.EndFileCat` | Arrêter FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Ajouter filecat-tui à la variable {variable} pour les nouveaux terminaux |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Choisissez un dossier d’installation local sans lien ni jonction. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Fermez l’application FileCat Terminal installée et son processus auxiliaire d’archives, puis réessayez l’installation. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Gestionnaire de fichiers |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Gestionnaire de fichiers à plusieurs volets avec visionneuses intégrées et récupération de fichiers |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Éditer/Passer en revue la validation   {f4} Éditeur   {f5} Enregistrer une copie   {f8} Abandonner   {esc} Garder la modification` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Revue  {f4} Éditer  {f5} Copie  {f8} Abandon  {esc} Garder` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Déverrouiller   {backspace} Effacer   {ctrlU} Vider   {esc} Garder la modification` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} OK  {backspace} Effacer  {ctrlU} Vider  {esc} Garder` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Compresser  {f2} Format  {f3} Chemins  {pgUp}/{pgDn} Détail  {ctrlU} Vider  {esc} Annuler` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Compresser  {f2} Format  {f3} Chemins  {esc} Annuler` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Marques masquées   {pgUp}/{pgDn} Racines   Tapez {word}, puis {enter}   {esc} Garder l’archive inchangée` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Marques masquées   Tapez {word}, puis {enter}   {esc} Garder l’archive inchangée` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Masquées  Tapez {word}, puis {enter}  {esc} Garder` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Appliquer le filtre   {up}/{down} Historique   {ctrlU} Vider le champ   {esc} Annuler` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Filtrer  {up}/{down} Historique  {ctrlU} Vider  {esc} Annuler` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Rester ici   {ctrlU} Vider   {esc} Retour à la position d’origine` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Rester  {ctrlU} Vider  {esc} Retour` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Ouvrir  {backspace} Remonter  {f3} Afficher  {tab} Volet  {f1} Aide  {f10} Quitter` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Ouvrir  {backspace} Remonter  {f3} Afficher  {tab} Volet  {f10} Quitter` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Ouvrir  {backspace} Remonter  {f3} Afficher  {f10} Quitter` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Ouvrir  {backspace} Remonter  {f10} Quitter` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Sections  {up}/{down} Lignes  {pgUp}/{pgDn} Pages  {slash} Rechercher  {question} Vers le début  {n}/{shiftN} Occurrences  {k} Touches  {t} Thème  {esc} Retour` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Sections  {pgUp}/{pgDn} Pages  {slash}{question} Rechercher  {n}/{shiftN}  {k} Touches  {t} Thème  {esc} Retour` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Sections  {slash}{question} Rechercher  {k} Touches  {t} Thème  {esc} Retour` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Sections  {slash}{question} Rechercher  {k} Touches  {esc} Retour` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Défiler  {home}/{end}  {slash} Rechercher  {n}/{shiftN} Occurrences  {colon} Aller à` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Rechercher  {n}/{shiftN} Occurrences  {colon} Aller à` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Rechercher  {n}/{shiftN} Occurrences  {colon} Aller` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Rechercher  {n}/{shiftN} Occurrences` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Rechercher` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Tâche  {c} Passer en revue le nettoyage exact de l’archive  {pgUp}/{pgDn} Traces  {esc} Retour` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Tâche  {c} Revue du nettoyage  {pgUp}/{pgDn} Traces  {esc} Retour` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Tâche  {c} Nettoyage  {pgUp}/{pgDn} Trace  {esc} Retour` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Tâche  {up}/{down} Source  {r} Inspecter l’état actuel  {pgUp}/{pgDn} Détails  {esc} Retour` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Tâche  {up}/{down} Source  {r} Inspecter  {pgUp}/{pgDn} Détails  {esc} Retour` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Tâche  {up}/{down} Source  {r} Inspecter  {esc} Retour` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Tapez {word}, puis {enter}   {pgUp}/{pgDn} Défiler   {esc} Tout garder` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Tapez {word}, puis {enter}   {esc} Tout garder` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | filecat-tui nécessite un terminal interactif. Pour SSH, allouez un PTY avec {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui : la variable {variable} n’indique pas un type de terminal utilisable. Définissez-la pour le terminal utilisé (par exemple {example}), puis recommencez. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui : l’option {elevated} démarre avec les valeurs par défaut et refuse {profile}, {data}, {choosedir} et {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui : une autre session FileCat modifie des fichiers pour ce compte. Attente pendant {wait} au maximum ({ctrlC} annule). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | Dans les volets, {f1} répertorie toutes les touches et {f10} quitte. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Aller  1-9 Aller  {a} Ajouter ce dossier  {d} Retirer  {esc} Retour` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Aller  {a} Ajouter  {d} Retirer  {esc} Retour` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Créer sur le périphérique   {ctrlU} Vider   {esc} Annuler` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Créer   {esc} Annuler` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Supprimer définitivement  {f3} Chemin d’accès complet  {esc} Annuler` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Supprimer  {f3} Chemin  {esc} Annuler` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | SUPPRIMER DÉFINITIVEMENT |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | DÉPLACER VERS LA CORBEILLE |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | DÉPLACER VERS LA CORBEILLE |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Tapez {word}, puis appuyez sur {enter} pour supprimer définitivement. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Supprime exactement ce qui a été passé en revue. Aucune copie n’est conservée. Les liens sont supprimés tels quels, jamais suivis. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Aucune copie. Liens supprimés tels quels, jamais suivis. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | L’élément va dans la Corbeille de son propre système de fichiers. Rien n’est supprimé. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | L’élément va dans la Corbeille. Rien n’est supprimé. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | L’élément va dans la Corbeille de son propre système de fichiers. Rien n’est supprimé. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | L’élément va dans la Corbeille. Rien n’est supprimé. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | {count} élément compté à l’intérieur jusqu’ici. Lecture en cours |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | {count} éléments comptés à l’intérieur jusqu’ici. Lecture en cours |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | {count} éléments comptés à l’intérieur jusqu’ici. Lecture en cours |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Le dossier ou la sélection a changé depuis cette revue : {esc}, puis {review} la relance. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Supprimer définitivement   {f4} Marques masquées   {up}/{down} {pgUp}/{pgDn} Défiler   {esc} Annuler` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Supprimer définitivement  {f4} Marques masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Supprimer définitivement  {f4} Masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Supprimer  {f4} Masquées  {up}/{down} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Déplacer vers la Corbeille   {f4} Marques masquées   {up}/{down} {pgUp}/{pgDn} Défiler   {esc} Annuler` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Déplacer vers la Corbeille  {f4} Masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Corbeille  {f4} Masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Corbeille  {f4} Masquées  {up}/{down} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Déplacer vers la Corbeille   {f4} Marques masquées   {up}/{down} {pgUp}/{pgDn} Défiler   {esc} Annuler` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Déplacer vers la Corbeille  {f4} Masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Corbeille  {f4} Masquées  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Corbeille  {f4} Masquées  {up}/{down} Défiler  {esc} Annuler` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Renommer  {up}/{down}/{tab} Champ  {space} Basculer  {esc} Annuler` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Renommer  {tab} Champ  {space} Basculer  {esc} Annuler` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Renommer  {tab} Champ  {esc} Annuler` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Tous les types ou SHA-256  {up}/{down} Choisir  {f5} Copier le hachage  {ctrlU} Vider  {esc} Retour` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hachages  {up}/{down} Choisir  {f5} Copier le hachage  {ctrlU} Vider  {esc} Retour` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hachages  {up}/{down} Choisir  {f5} Copier  {esc} Retour` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hachages  {f5} Copier  {esc} Retour` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Créer  {f2} Type  {f3} Relatif  {pgUp}/{pgDn} Liste  {esc} Annuler` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Créer  {f2} Type  {f3} Relatif  {esc} Annuler` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Créer  {f2} Type  {esc} Annuler` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Lire à nouveau   {up}/{down} et {pgUp}/{pgDn} Défiler   {esc} Propriétés` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Relire  {up}/{down} {pgUp}/{pgDn} Défiler  {esc} Propriétés` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Relire  {up}/{down} Défiler  {esc} Propriétés` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Choisir  {enter} Inspecter  {r} Réanalyser  {esc} Volets` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Choisir  {enter} Inspecter  {r} Réanalyser  {esc} Volets` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Cette action ne peut pas être annulée : tapez {word}, puis appuyez sur {enter}. |
| `Terminal.Session.TypeWord` | Tapez {word} \> |
| `Terminal.Session.Delete` | supprimer |
| `Terminal.Session.Replace` | remplacer |
| `Terminal.Session.Discard` | abandonner |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Saisie Filtrer   {enter} Exécuter la sélection   {up}/{down} Choisir   {pgUp}/{pgDn} Défiler   {esc} Volets` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Exécuter  {up}/{down} Choisir  {pgUp}/{pgDn} Défiler  {esc} Volets` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Exécuter  {up}/{down} Choisir  {esc} Volets` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Aperçu  {enter} Garder et enregistrer  {esc} Annuler` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Aperçu  {enter} Enregistrer  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Données supplémentaires   {m} Mode   {l} ACL   {r} Lire à nouveau   {up}/{down} Défiler   {esc} Volets` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Extra  {m} Mode  {l} ACL  {r} Relire  {up}/{down} Défiler  {esc} Volets` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Plage  {pgUp}/{pgDn} Lignes  {tab} Texte/Hexa  {p} Chemins  {esc} Retour` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Plage  {pgUp}/{pgDn} Lignes  {tab} Texte/Hexa  {p} Chemins  {esc} Retour` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Plage  {pgUp}/{pgDn} Lignes  {tab} Mode  {p} Chemins  {esc} Retour` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Plage  {tab} Mode  {p} Chemins  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Mode  {c} Tabulations  {p} Chemins  {esc} Retour` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Mode  {p} Chemins  {esc} Retour` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Mode  {p} Chemins  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Finir l’enregistrement  {b} Restaurer les octets  {esc} Quitter et garder le journal des opérations` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Finir  {b} Restaurer  {esc} Quitter, journal des opérations` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Flèches/HJKL Déplacer  {pgUp}/{pgDn} Page  {g} Aller à  {e} Éditer  {u} Annuler l’action  {y} Rétablir` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Flèches Déplacer  {pgUp}/{pgDn} Page  {g} Aller à  {e} Éditer  {u} Annuler l’action  {y} Rétablir` |

### 6. Czech (cs)

Plural categories of the language: `#one`, `#few`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} soubor |
| `App.Counts.CountFiles#few` | {count} soubory |
| `App.Counts.CountFiles#other` | {count} souborů |
| `App.Counts.CountFolders#one` | {count} složka |
| `App.Counts.CountFolders#few` | {count} složky |
| `App.Counts.CountFolders#other` | {count} složek |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Soubory |
| `App.Find.Find` | \_Najít |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Soubor |
| `App.MainMenuModel.Mark` | \_Označit |
| `App.MainMenuModel.Navigate` | Pře\_jít |
| `App.MainMenuModel.Commands` | Pří\_kazy |
| `App.MainMenuModel.Panels` | \_Panely |
| `App.MainMenuModel.View` | \_Zobrazení |
| `App.MainMenuModel.Tools` | \_Nástroje |
| `App.MainMenuModel.Help` | Nápo\_věda |
| `App.MainMenuModel.Archives` | \_Archivy |
| `App.MainMenuModel.Inspect` | \_Prozkoumat |
| `App.MainMenuModel.WorkingSets` | Pracovní \_sady |
| `App.MainMenuModel.Registry` | \_Registr |
| `App.MainMenuModel.Arrange` | \_Uspořádat |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Do panelu {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Do panelu {number}: {path} |
| `App.MainWindow.CurrentDestination` | Aktuální cíl. |
| `App.MainWindow.BackHistory` | Historie zpět |
| `App.MainWindow.ForwardHistory` | Historie vpřed |
| `App.MainWindow.FocusReturnedItem` | Fokus se vrátil na položku {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Zastaví se v nejbližším bezpečném kroku, dokončené kroky zůstanou zachovány |
| `App.OperationCenter.Preparing[preparing]` | Příprava |
| `App.OperationCenter.Preparing[readingArchive]` | Čte se archiv |
| `App.OperationCenter.Preparing[rebuilding]` | Opětovné sestavování |
| `App.OperationCenter.Preparing[checking]` | Kontrola |
| `App.OperationCenter.Preparing[saving]` | Ukládání |
| `App.OperationCenter.Preparing[finishingSafely]` | Bezpečné dokončování |
| `App.OperationCenter.DoneTotalItems#one` | {done} z celkem {total} položky |
| `App.OperationCenter.DoneTotalItems#few` | {done} z celkem {total} položek |
| `App.OperationCenter.DoneTotalItems#other` | {done} z celkem {total} položek |
| `App.OperationCenter.EstimatingTimeLeft` | odhaduje se zbývající čas… |
| `App.OperationCenter.CountNotProcessed#one` | nezpracováno: {count} |
| `App.OperationCenter.CountNotProcessed#few` | nezpracováno: {count} |
| `App.OperationCenter.CountNotProcessed#other` | nezpracováno: {count} |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Přesouvání do koše |
| `App.OperationCenter.MovingRecycleBin[trash]` | Přesouvání do koše |
| `App.OperationCenter.VerifyingPercent` | ověřování, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Stav obnovení je k dispozici, jakmile se spustí akce. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Stav akce obnovení je nedostupný. Zkontrolujte operaci a žurnál. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | Nový problém, celkem {total}. Poslední: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#few` | {count} nové problémy, celkem {total}. Poslední: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} nových problémů, celkem {total}. Poslední: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Poslední podrobnosti přesahují limit uchovávání – viz počet problémů. |
| `App.OperationCenter.IssueDetailsUnavailable` | Podrobnosti o problému jsou nedostupné. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Kopírovat |
| `App.OperationDialogs.Copy[move]` | Přesunout |
| `App.OperationDialogs.Copy2[copy]` | Kopírovat |
| `App.OperationDialogs.Copy2[move]` | Přesunout |
| `App.OperationDialogs.CopyNameSize[copy]` | Kopírovat soubor „{name}“ ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Přesunout soubor „{name}“ ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Kopírovat {count} položku |
| `App.OperationDialogs.CopyCountItems[copy]#few` | Kopírovat {count} položky |
| `App.OperationDialogs.CopyCountItems[copy]#other` | Kopírovat {count} položek |
| `App.OperationDialogs.CopyCountItems[move]#one` | Přesunout {count} položku |
| `App.OperationDialogs.CopyCountItems[move]#few` | Přesunout {count} položky |
| `App.OperationDialogs.CopyCountItems[move]#other` | Přesunout {count} položek |
| `App.OperationDialogs.To` | Kam: |
| `App.OperationDialogs.PanelNumber` | Kam (panel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Cílový panel není k dispozici. Zadejte složku, do které se má kopírovat. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Cílový panel není k dispozici. Zadejte složku, do které se má přesouvat. |
| `App.OperationDialogs.EnterDestinationFolder` | Zadejte cílovou složku. |
| `App.OperationDialogs.Destination` | Cíl |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Tento soubor CAB je digitálně podepsaný. Změna jeho digitální podpis odebere – operace si to nechá potvrdit, než soubor CAB znovu sestaví. |
| `App.OperationDialogs.AskEachTime` | Pokaždé se zeptat |
| `App.OperationDialogs.SkipExisting` | Přeskočit existující |
| `App.OperationDialogs.Replace` | Nahradit |
| `App.OperationDialogs.ReplaceIfNewer` | Nahradit, pokud je novější |
| `App.OperationDialogs.KeepBothRenameCopy` | Ponechat oba: přejmenovat kopii |
| `App.OperationDialogs.SizeMetadataFast` | Velikost a metadata (rychlé) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | všechny soubory (maska, např. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | bez omezení |
| `App.OperationDialogs.IfItemAlreadyExists` | Pokud položka už existuje: |
| `App.OperationDialogs.Verification` | Ověření: |
| `App.OperationDialogs.SpeedLimitMBS` | Omezení rychlosti (MB/s): |
| `App.OperationDialogs.Options` | Možnosti |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Zahrnout {count} označenou položku skrytou filtrem |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#few` | Zahrnout {count} označené položky skryté filtrem |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | Zahrnout {count} označených položek skrytých filtrem |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} spustí hned · tlačítko Zařadit do fronty počká na ostatní operace na stejné jednotce · po spuštění už cíl nelze změnit |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Jiná aplikace může tento vzdálený soubor změnit po závěrečné kontrole aplikace FileCat. Zvolíte-li Nahradit, mohla by se tato novější změna ztratit. Chcete-li tento cíl zachovat, zvolte Ponechat oba: přejmenovat kopii. |
| `App.OperationDialogs.Cancel` | Zrušit |
| `App.OperationDialogs.Queue` | Zařadit do fronty |
| `App.OperationDialogs.CheckingDestination` | Kontroluje se cíl… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Trvale smazat položku „{name}“? Tuto akci nelze vrátit zpět. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Přesunout položku „{name}“ do koše? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Přesunout položku „{name}“ do koše? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Jde o původní položky v jejich umístěních, ne jen o záznamy v sadě výsledků. Chcete-li je ze sady pouze odebrat, použijte příkaz Odebrat ze sady výsledků. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Smazat i {count} označenou položku teď skrytou filtrem |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#few` | Smazat i {count} označené položky teď skryté filtrem |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Smazat i {count} označených položek teď skrytých filtrem |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} položku nelze přesunout do koše: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#few` | {count} položky nelze přesunout do koše: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} položek nelze přesunout do koše: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} položku nelze přesunout do koše: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#few` | {count} položky nelze přesunout do koše: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} položek nelze přesunout do koše: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Ponechat tyto položky beze změny |
| `App.OperationDialogs.DeletePermanently` | Trvale smazat |
| `App.OperationDialogs.DeletePermanently2` | Trvale smazat |
| `App.OperationDialogs.Delete` | Smazat |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Ve složce {folder} už existuje položka „{name}“. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Stávající položka zůstane v této složce zachována pod názvem „{name}“. |
| `App.OperationDialogs.Replace2` | Nahradit |
| `App.OperationDialogs.ShowSpeedHistory` | Zobrazit historii rychlosti |
| `App.OperationDialogs.HideSpeedHistory` | Skrýt historii rychlosti |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Tuto položku nelze přesunout do koše. |
| `App.Operations.TheseItemsCannotRecycled#few` | Tyto položky nelze přesunout do koše. |
| `App.Operations.TheseItemsCannotRecycled#other` | Tyto položky nelze přesunout do koše. |
| `App.Operations.DeleteSummaryPermanently` | Trvale smazat: {summary}? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Jednotka {device} neodpovídá. Ostatní jednotky pracují dál. Její operace budou pokračovat, až začne znovu odpovídat. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} označená položka skrytá v tomto panelu je vynechána. Chcete-li ji zahrnout, zrušte rychlé hledání. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#few` | {count} označené položky skryté v tomto panelu jsou vynechány. Chcete-li je zahrnout, zrušte rychlé hledání. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} označených položek skrytých v tomto panelu je vynecháno. Chcete-li je zahrnout, zrušte rychlé hledání. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | Ze sady výsledků se odebrala {count} položka. Nic se nesmazalo. |
| `App.Operations.RemovedCountItemsFromResultSet#few` | Ze sady výsledků se odebraly {count} položky. Nic se nesmazalo. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | Ze sady výsledků se odebralo {count} položek. Nic se nesmazalo. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | Do schránky se zkopírovala {count} cesta UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#few` | Do schránky se zkopírovaly {count} cesty UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | Do schránky se zkopírovalo {count} cest UNC. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat provádí {count} operaci se soubory. Odhlášení ji přeruší a FileCat ji při příštím spuštění zkontroluje. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#few` | FileCat provádí {count} operace se soubory. Odhlášení je přeruší a FileCat je při příštím spuštění zkontroluje. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat provádí {count} operací se soubory. Odhlášení je přeruší a FileCat je při příštím spuštění zkontroluje. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} hexadecimální editor má neuložené změny. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#few` | {count} hexadecimální editory mají neuložené změny. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} hexadecimálních editorů má neuložené změny. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: selhalo – {summary} (podrobnosti zobrazí {operations}) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Kontroluje se, zda lze {count} položku přesunout do koše… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#few` | Kontroluje se, zda lze {count} položky přesunout do koše… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | Kontroluje se, zda lze {count} položek přesunout do koše… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Kontroluje se, zda lze {count} položku přesunout do koše… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#few` | Kontroluje se, zda lze {count} položky přesunout do koše… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | Kontroluje se, zda lze {count} položek přesunout do koše… |
| `App.Operations.DriveLetter` | Jednotka {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | zbývá {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Sestava aplikace FileCat o místě na disku |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Zachycené filtrované zobrazení |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Zachycené vybrané řádky |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Celý nefiltrovaný výsledek |
| `Core.Analysis.CapturedScope` | Zachycený rozsah |
| `Core.Analysis.ObservedUTC` | Zjištěno (UTC) |
| `Core.Analysis.MetricMetric` | Metrika: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Velikost souborů |
| `Core.Analysis.FileSize[uniqueFileSize]` | Velikost jedinečných souborů |
| `Core.Analysis.FileSize[onDisk]` | Na disku – hlášeno |
| `Core.Analysis.FileSize[files]` | Soubory |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Logické bajty za každou zjištěnou cestu k souboru. Aliasy se mohou započítat opakovaně. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Ověřená identita souboru se v rámci rozsahu počítá jednou, neověřená identita se vede zvlášť. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Alokace hlášená poskytovatelem na kompatibilních základech. Nejde o výhradní ani zaručeně uvolnitelné místo. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Zjištěné cesty k souborům. Neznámé pokrytí oboru názvů se vede zvlášť. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Procházení dokončeno podle zachycených zásad |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | ČÁSTEČNÁ ZJIŠTĚNÍ – nejde o úplný soupis |
| `Core.Analysis.Freshness` | Aktuálnost |
| `Core.Analysis.Observed[observed]` | Zjištěno |
| `Core.Analysis.Observed[possiblyStale]` | Možná zastaralé |
| `Core.Analysis.Observed[sourceUnavailable]` | Zdroj nedostupný |
| `Core.Analysis.Observed[identityMismatch]` | Neshoda identity |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Názvy, lokátory a identifikátory zdrojů jsou vynechány. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Citlivá zobrazená umístění jsou zahrnuta. Nezpracované identity a názvy jsou dostupné jen v úplném soupisu .fcdsa. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Obsahuje zjištění získaná se zvýšenými oprávněními. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Souhrny složek se překrývají: nesčítejte nadřazené a podřízené řádky. Sdílené alokace a místo účtované jinde nepředstavují výhradní uvolnitelné místo. Neznámá měření nejsou nulová. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Souhrn popisuje zachycený rozsah zdroje. Vybrané řádky se nesčítají. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Zobrazovaný text je escapovaný a může být zkrácený. Sestavy obsahují zjištění, nikoli ověřený původ ani oprávnění k přístupu k zaznamenaným zdrojům. |
| `Core.Analysis.CapturedReportRowsCount` | Zachycené řádky sestavy: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Poznatky: pro tuto sestavu nebyly zachyceny žádné samostatné výsledky poznatků. |
| `Core.Analysis.CapturedItems` | Zachycené položky |
| `Core.Analysis.Item` | Položka |
| `Core.Analysis.DisplayedLocation` | Zobrazené umístění |
| `Core.Analysis.MissingStates` | Stavy chybějících hodnot |
| `Core.Analysis.Caveats` | Výhrady |
| `Core.Analysis.ItemNumber` | Položka {number} |
| `Core.Analysis.NotCounted` | Nepočítá se |
| `Core.Analysis.NotMeasured` | Neměří se |
| `Core.Analysis.NamespaceIncomplete` | Neúplný obor názvů |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Zbývají nezměřené údaje. Známé hodnoty jsou mezisoučty. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Zachycená sestava překračuje limity svého formátu nebo podrobností. Zvolte méně řádků sestavy určené ke čtení, nebo úplný export do formátu CSV. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Tento soubor CAB je jednou částí sady souborů CAB. FileCat čte celou sadu, ale její části nemění. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Soubor CAB může obsahovat nejvýše {limit} souborů. Po této změně by jich bylo {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | Archiv „{name}“: test úspěšný u {passed} z celkem {total} souboru. |
| `Core.Cab.NameHadPassedTotalFilesPass#few` | Archiv „{name}“: test úspěšný u {passed} z celkem {total} souborů. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | Archiv „{name}“: test úspěšný u {passed} z celkem {total} souborů. |
| `Core.Cab.CountMoreLinesNotShown#one` | {count} další řádek není zobrazen. |
| `Core.Cab.CountMoreLinesNotShown#few` | {count} další řádky nejsou zobrazeny. |
| `Core.Cab.CountMoreLinesNotShown#other` | {count} dalších řádků není zobrazeno. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Tento soubor CAB je digitálně podepsaný. Před změnou potvrďte ztrátu jeho digitálního podpisu. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Vypíše, co zaznamenává žurnál změn jednotky, od nejnovějšího: každou vytvořenou, změněnou, přejmenovanou nebo smazanou položku, kdy a ve které složce. {enter} přejde na položku, {view} zobrazí celý záznam. Vyžaduje oprávnění správce (NTFS a ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Po zvolení jednotky nebo obrazu disku se smazané soubory otevřou na nové kartě, odkud je lze zkopírovat ({copy}) na jinou jednotku. |
| `Core.CommandDescriptions.ChooseTarget` | Kam {copy} a {move} kopírují a přesouvají při třech nebo více panelech. Totéž udělá položka Nastavit jako cíl v záhlaví panelu. |
| `Core.CommandDescriptions.Parent` | Přejde o úroveň výš do složky, která obsahuje tuto složku (také {backspace}). |
| `Core.CommandDescriptions.Copy` | Zkopíruje označené položky (nebo položku pod kurzorem) do složky cílového panelu nebo na zvolené místo. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Přesune označené položky (nebo položku pod kurzorem) do koše. Trvale je smaže {permanent}. |
| `Core.CommandDescriptions.Delete[trash]` | Přesune označené položky (nebo položku pod kurzorem) do koše. Trvale je smaže {permanent}. |
| `Core.CommandDescriptions.HiddenData` | Vypíše názvy, kategorie a dostupné délky doplňkových dat. {view} přečte vybranou hodnotu, {copy} exportuje povolený výběr a {delete} požádá o smazání. Soupis rozšířených atributů systému Windows vyžaduje výslovný souhlas. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Zobrazí nebo skryje tlačítka nad každým panelem, která jedním kliknutím otevřou jednotku, Tento počítač, zvláštní složku, záložku nebo uložený server: vše, co nabízejí {locationMenuSource} a {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Umožňuje procházet příkazy a jejich aktuální klávesy. {f2} na vybraném řádku přiřadí klávesu. |
| `Core.CommandDescriptions.CountFolderSizes` | Na pozadí spočítá velikosti označených složek (nebo složky pod kurzorem) a stavový řádek je sečte. {esc} výpočet zastaví. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Zobrazit |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Upravit |
| `Core.CommandKeyBar.EditNew` | Nový soubor |
| `Core.CommandKeyBar.Copy` | Kopírovat |
| `Core.CommandKeyBar.Move` | Přesunout |
| `Core.CommandKeyBar.MakeDirectory` | Nová složka |
| `Core.CommandKeyBar.Delete` | Smazat |
| `Core.CommandKeyBar.DeletePermanent` | Smazat! |
| `Core.CommandKeyBar.Exit` | Ukončit |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | správce;admin;administrátor;zvýšení oprávnění;UAC;spustit jako |
| `Core.CommandKeywords.FindDeleted` | obnovit;obnovení;obnova;obnovit smazané;smazané soubory;ztracené soubory;najít smazané soubory;obraz disku;prohledat jednotku;undelete;recovery |
| `Core.CommandKeywords.Settings` | možnosti;předvolby;volby;konfigurace;konfigurovat;nastavit;sloupce;options;preferences |
| `Core.CommandKeywords.Pack` | zip;cab;komprimovat;zkomprimovat;vytvořit archiv;archivovat;compress |
| `Core.CommandKeywords.Delete` | odstranit;odebrat;vymazat;vyhodit;koš;do koše;delete;remove |
| `Core.CommandKeywords.DeletePermanent` | trvale odstranit;trvale odebrat;trvale vymazat;natrvalo smazat;nevratně smazat;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Zobrazit |
| `Core.CommandTitles.ViewAlternate` | Zobrazit hexadecimálně / alternativní prohlížeč |
| `Core.CommandTitles.Edit` | Upravit |
| `Core.CommandTitles.EditNew` | Upravit nový soubor… |
| `Core.CommandTitles.Copy` | Kopírovat… |
| `Core.CommandTitles.Duplicate` | Duplikovat zde… |
| `Core.CommandTitles.Move` | Přesunout/přejmenovat… |
| `Core.CommandTitles.Rename` | Přejmenovat na místě |
| `Core.CommandTitles.MakeDirectory` | Vytvořit složku… |
| `Core.CommandTitles.Delete` | Smazat… |
| `Core.CommandTitles.DeletePermanent` | Trvale smazat… |
| `Core.CommandTitles.Open` | Otevřít |
| `Core.CommandTitles.Properties` | Vlastnosti |
| `Core.CommandTitles.PermissionsOwnership` | Oprávnění a vlastnictví… |
| `Core.CommandTitles.HiddenData[windows]` | Datové proudy a atributy |
| `Core.CommandTitles.HiddenData[macOS]` | Rozšířené atributy a větev prostředků |
| `Core.CommandTitles.HiddenData[linux]` | Rozšířené atributy |
| `Core.CommandTitles.FileRecord` | Podrobnosti systému souborů… |
| `Core.CommandTitles.Reveal[windows]` | Zobrazit v Průzkumníku souborů |
| `Core.CommandTitles.Reveal[macOS]` | Zobrazit ve správci souborů |
| `Core.CommandTitles.Reveal[linux]` | Zobrazit ve správci souborů |
| `Core.CommandTitles.Checksum` | Vypočítat kontrolní součty… |
| `Core.CommandTitles.Pack` | Zabalit do archivu… |
| `Core.CommandTitles.Unpack` | Rozbalit archiv… |
| `Core.CommandTitles.TestArchive` | Otestovat integritu archivu |
| `Core.CommandTitles.Undo` | Vrátit zpět poslední operaci… |
| `Core.CommandTitles.StorageAttributes` | Komprese NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Zálohovat klíč EFS… |
| `Core.CommandTitles.BulkRename` | Hromadně přejmenovat… |
| `Core.CommandTitles.RemoveFromSet` | Odebrat ze sady (položky zůstanou zachovány) |
| `Core.CommandTitles.DiskSpace` | Využití disku… |
| `Core.CommandTitles.FindDeleted` | Obnovit smazané soubory… |
| `Core.CommandTitles.OpenAdministratorWindow` | Otevřít FileCat jako správce… |
| `Core.CommandTitles.Exit` | Ukončit |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} upozornění |
| `Core.Counts.CountWarnings#few` | {count} upozornění |
| `Core.Counts.CountWarnings#other` | {count} upozornění |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Obrázek |
| `Core.Inspect.Format` | Formát |
| `Core.Inspect.Dimensions` | Rozměry |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} px |
| `Core.Inspect.Pixels` | Pixely |
| `Core.Inspect.CountPixels#one` | {count} pixel |
| `Core.Inspect.CountPixels#few` | {count} pixely |
| `Core.Inspect.CountPixels#other` | {count} pixelů |
| `Core.Inspect.ValueMegapixels` | {value} Mpx |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Rozměry se nepodařilo přečíst z hlavičky. |
| `Core.Inspect.Color` | Barva |
| `Core.Inspect.Grayscale` | stupně šedi |
| `Core.Inspect.GrayscaleWithAlpha` | stupně šedi s alfa kanálem |
| `Core.Inspect.RGBWithAlpha` | RGB s alfa kanálem |
| `Core.Inspect.Interlaced` | Prokládání |
| `Core.Inspect.YesAdam7` | ano (Adam7) |
| `Core.Inspect.No` | ne |
| `Core.Inspect.Animation` | Animace |
| `Core.Inspect.CountFramesAPNG#one` | {count} snímek (APNG) |
| `Core.Inspect.CountFramesAPNG#few` | {count} snímky (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} snímků (APNG) |
| `Core.Inspect.ColorProfile` | Barevný profil |
| `Core.Inspect.EmbeddedICCProfileName` | vložený profil ICC „{name}“ |
| `Core.Inspect.EmbeddedICCProfile` | vložený profil ICC |
| `Core.Inspect.Resolution` | Rozlišení |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Kódování |
| `Core.Inspect.Baseline` | základní |
| `Core.Inspect.Lossless` | bezztrátové |
| `Core.Inspect.Orientation` | Orientace |
| `Core.Inspect.Normal` | normální |
| `Core.Inspect.MirroredHorizontally` | zrcadleno vodorovně |
| `Core.Inspect.Rotated90Clockwise` | otočeno o 90° po směru hodinových ručiček |
| `Core.Inspect.EXIFBlockCouldNotRead` | Blok EXIF se nepodařilo přečíst. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Kopírovat položku „{name}“ do složky {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Kopírovat {count} položku do složky {destination} |
| `Core.JobTitles.CopyCountItemsDestination#few` | Kopírovat {count} položky do složky {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | Kopírovat {count} položek do složky {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Přesunout položku „{name}“ do koše |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Přesunout položku „{name}“ do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Přesunout {count} položku do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#few` | Přesunout {count} položky do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | Přesunout {count} položek do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Přesunout {count} položku do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#few` | Přesunout {count} položky do koše |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | Přesunout {count} položek do koše |
| `Core.JobTitles.DeleteNamePermanently` | Trvale smazat položku „{name}“ |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Trvale smazat {count} položku |
| `Core.JobTitles.DeleteCountItemsPermanently#few` | Trvale smazat {count} položky |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | Trvale smazat {count} položek |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Položku používá jiný program nebo okno (například otevřený prohlížeč nebo editor, případně antivirová kontrola). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Přístup byl odepřen. Pokud je cílem chráněná složka, může aplikaci FileCat blokovat funkce Řízený přístup ke složkám systému Windows. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Poskytovatel cloudového úložiště (například OneDrive) je nedostupný, takže tento soubor dostupný jen online nelze přečíst. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Soubor je zašifrovaný (EFS) a cíl ho nedokáže zachovat zašifrovaný. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Nesmazáno: toto umístění nemá koš (síťové sdílené složky a většina vyměnitelných jednotek). Nic se nezměnilo. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Nesmazáno: toto umístění nemá použitelný koš (některá síťová a vyměnitelná umístění žádný nemají). Nic se nezměnilo. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Z koše byla obnovena položka „{path}“. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Z koše byla obnovena položka „{path}“. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Položka byla přesunuta do koše, ale její umístění v něm je neznámé. Zkontrolujte ji v koši. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Položka byla přesunuta do koše, ale její umístění v něm je neznámé. Zkontrolujte ji v koši. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} a {b} |
| `Core.Lists.ListAndEnd` | {a} a {b} |
| `Core.Lists.AndCountMore#one` | a {count} další |
| `Core.Lists.AndCountMore#few` | a {count} další |
| `Core.Lists.AndCountMore#other` | a {count} dalších |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Plánování |
| `Core.Names.JobStateName[queued]` | Ve frontě |
| `Core.Names.JobStateName[running]` | Probíhá |
| `Core.Names.JobStateName[awaitingDecision]` | Čeká na rozhodnutí |
| `Core.Names.JobStateName[pausing]` | Pozastavování |
| `Core.Names.JobStateName[paused]` | Pozastaveno |
| `Core.Names.JobStateName[stopping]` | Zastavování |
| `Core.Names.JobStateName[canceled]` | Zrušeno |
| `Core.Names.JobStateName[interrupted]` | Přerušeno |
| `Core.Names.JobStateName[reconciliation]` | Zjišťování stavu |
| `Core.Names.JobStateName[completed]` | Dokončeno |
| `Core.Names.JobStateName[completedWithIssues]` | Dokončeno s problémy |
| `Core.Names.JobStateName[failed]` | Selhalo |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} kB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} bajt |
| `Core.Units.Bytes#few` | {count} bajty |
| `Core.Units.Bytes#other` | {count} bajtů |
| `Core.Units.UnknownSize` | neznámá velikost |
| `Core.Units.RateBelowOne` | \<1 B/s |
| `Core.Units.RateBytes` | {value} B/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} sekunda |
| `Core.Units.Seconds#few` | {count} sekundy |
| `Core.Units.Seconds#other` | {count} sekund |
| `Core.Units.TimeAFewSeconds` | několik sekund |
| `Core.Units.TimeAbout` | asi {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – okno správce |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | Aplikaci FileCat se nepodařilo omezit, odkud její spouštěč okna správce načítá kód. Nic se nespustilo. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Spouštěči okna správce aplikace FileCat se nepodařilo najít vlastní složku. Nic se nespustilo. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Spouštěči okna správce aplikace FileCat se nepodařilo odebrat ze svého prostředí nastavení modulu runtime .NET. Nic se nespustilo. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | Aplikaci FileCat se nepodařilo spustit soubor {path} jako správce (chyba systému Windows {code}). Pokud soubor chybí, nainstalujte FileCat znovu. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Spouštěči okna správce aplikace FileCat se nepodařilo spustit FileCat. Nic se nespustilo. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Vytvořit zástupce na ploše |
| `Setup.Desktop.Shortcuts` | Zástupci: |
| `Setup.Desktop.StartFileCat` | Spustit FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Instalační program FileCat pro ARM64 vyžaduje systém Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Instalační program FileCat vyžaduje systém Windows 10 verze 1607 nebo novější, případně Windows Server 2016 nebo novější. |
| `Setup.Desktop.ClosingFileCat` | Zavírá se aplikace FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat stále běží |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Možná se ptá na probíhající operace nebo neuložené změny. Odpovězte na dotaz v aplikaci FileCat a pak zvolte Zkontrolovat znovu. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Tlačítko Ukončit FileCat okamžitě zastaví probíhající operace a neuložené změny se ztratí. |
| `Setup.Desktop.CheckAgain` | Zkontrolovat znovu |
| `Setup.Desktop.EndFileCat` | Ukončit FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Přidat filecat-tui do proměnné {variable} pro nové terminály |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Zvolte místní instalační složku bez odkazů a spojovacích bodů. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Zavřete nainstalovanou aplikaci FileCat Terminal i její pomocný proces pro archivy a potom instalaci zkuste znovu. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Správce souborů |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Vícepanelový správce souborů s vestavěnými prohlížeči a obnovením smazaných souborů |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Upravit / zkontrolovat zápis   {f4} Editor   {f5} Uložit kopii   {f8} Zahodit   {esc} Ponechat úpravu` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Kontrola  {f4} Editor  {f5} Kopie  {f8} Zahodit  {esc} Nechat` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Odemknout   {backspace} Smazat znak   {ctrlU} Vyčistit   {esc} Ponechat úpravu` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Odemknout  {backspace} Smazat  {ctrlU} Vše  {esc} Nechat` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Zabalit  {f2} Formát  {f3} Cesty  {pgUp}/{pgDn} Podrobnosti  {ctrlU} Vyčistit  {esc} Zrušit` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Zabalit  {f2} Formát  {f3} Cesty  {esc} Zrušit` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Skryté označené   {pgUp}/{pgDn} Položky   Napište {word}, pak {enter}   {esc} Ponechat archiv beze změny` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Skryté označené   Napište {word}, pak {enter}   {esc} Ponechat archiv beze změny` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Skryté  Napište {word}, pak {enter}  {esc} Nechat` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Použít filtr   {up}/{down} Historie   {ctrlU} Vyčistit text   {esc} Zrušit` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Použít  {up}/{down} Historie  {ctrlU} Vyčistit  {esc} Zrušit` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Zůstat zde   {ctrlU} Vyčistit   {esc} Zpět na původní místo` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Zůstat  {ctrlU} Vyčistit  {esc} Zpět` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Otevřít  {backspace} Nahoru  {f3} Zobrazit  {tab} Panel  {f1} Nápověda  {f10} Ukončit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Otevřít  {backspace} Nahoru  {f3} Zobrazit  {tab} Panel  {f10} Ukončit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Otevřít  {backspace} Nahoru  {f3} Zobrazit  {f10} Ukončit` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Otevřít  {backspace} Nahoru  {f10} Ukončit` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Oddíly  {up}/{down} Řádky  {pgUp}/{pgDn} Stránky  {slash} Najít  {question} Dozadu  {n}/{shiftN} Shody  {k} Klávesy  {t} Motiv  {esc} Zpět` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Oddíly  {pgUp}/{pgDn} Stránky  {slash}{question} Najít  {n}/{shiftN}  {k} Klávesy  {t} Motiv  {esc} Zpět` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Oddíly  {slash}{question} Najít  {k} Klávesy  {t} Motiv  {esc} Zpět` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Oddíly  {slash}{question} Najít  {k} Klávesy  {esc} Zpět` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Posun  {home}/{end}  {slash} Najít  {n}/{shiftN} Shody  {colon} Přejít na` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Najít  {n}/{shiftN} Shody  {colon} Přejít na` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Najít  {n}/{shiftN} Shody  {colon} Přejít` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Najít  {n}/{shiftN} Shody` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Najít` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Operace  {c} Zkontrolovat přesný úklid archivu  {pgUp}/{pgDn} Záznam  {esc} Zpět` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Operace  {c} Kontrola úklidu  {pgUp}/{pgDn} Záznam  {esc} Zpět` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Operace  {c} Úklid  {pgUp}/{pgDn} Záznam  {esc} Zpět` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Operace  {up}/{down} Zdroj  {r} Prozkoumat aktuální stav  {pgUp}/{pgDn} Podrobnosti  {esc} Zpět` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Operace  {up}/{down} Zdroj  {r} Prozkoumat  {pgUp}/{pgDn} Podrobnosti  {esc} Zpět` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Operace  {up}/{down} Zdroj  {r} Prozkoumat  {esc} Zpět` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Napište {word}, pak {enter}   {pgUp}/{pgDn} Posun   {esc} Nechat` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Napište {word}, pak {enter}   {esc} Nechat` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | Program filecat-tui vyžaduje interaktivní terminál. Při použití SSH přidělte PTY příkazem {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: proměnná {variable} není nastavena na použitelný typ terminálu. Nastavte ji pro svůj terminál (například {example}) a spusťte program znovu. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: přepínač {elevated} spouští program s výchozím nastavením a odmítá přepínače {profile}, {data}, {choosedir} a {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: jiná relace FileCat mění soubory tohoto účtu. Čeká se na ni, maximální doba čekání: {wait} ({ctrlC} čekání zruší). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | V panelech {f1} vypíše všechny klávesy a {f10} program ukončí. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Přejít  1-9 Přejít  {a} Přidat tuto složku  {d} Odebrat  {esc} Zpět` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Přejít  {a} Přidat  {d} Odebrat  {esc} Zpět` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Vytvořit v zařízení   {ctrlU} Vyčistit   {esc} Zrušit` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Vytvořit   {esc} Zrušit` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Trvale smazat  {f3} Úplná cesta  {esc} Zrušit` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Smazat  {f3} Cesta  {esc} Zrušit` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | TRVALE SMAZAT |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | PŘESUNOUT DO KOŠE |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | PŘESUNOUT DO KOŠE |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Chcete-li trvale smazat, napište {word} a pak stiskněte {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Smaže se přesně to, co bylo zkontrolováno. Kopie nezůstane. Odkaz se maže jako odkaz, nikdy se nenásleduje. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Kopie nezůstane. Odkaz se maže jako odkaz, nenásleduje se. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Položka se přesune do koše ve svém systému souborů. Nic se nesmaže. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Položka se přesune do koše, nic se nesmaže. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Položka se přesune do koše ve svém systému souborů. Nic se nesmaže. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Položka se přesune do koše, nic se nesmaže. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Uvnitř zatím napočítána {count} položka, čte se |
| `Terminal.Operations.CountedCountItemsInsideSoFar#few` | Uvnitř zatím napočítány {count} položky, čte se |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | Uvnitř zatím napočítáno {count} položek, čte se |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Od této kontroly se změnila složka nebo výběr: {esc}, pak {review} provede kontrolu znovu. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Trvale smazat   {f4} Skryté označené   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušit` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Trvale smazat  {f4} Skryté označené  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Trvale smazat  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Smazat  {f4} Skryté  {up}/{down} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Přesunout do koše   {f4} Skryté označené   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušit` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Přesunout do koše  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Do koše  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Koš  {f4} Skryté  {up}/{down} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Přesunout do koše   {f4} Skryté označené   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušit` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Přesunout do koše  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Do koše  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Koš  {f4} Skryté  {up}/{down} Posun  {esc} Zrušit` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Přejmenovat  {up}/{down}/{tab} Pole  {space} Přepnout  {esc} Zrušit` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Přejmenovat  {tab} Pole  {space} Přepnout  {esc} Zrušit` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Přejmenovat  {tab} Pole  {esc} Zrušit` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Všechny druhy nebo SHA-256  {up}/{down} Vybrat  {f5} Kopírovat hash  {ctrlU} Vyčistit  {esc} Zpět` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hashe  {up}/{down} Vybrat  {f5} Kopírovat hash  {ctrlU} Vyčistit  {esc} Zpět` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hashe  {up}/{down} Vybrat  {f5} Kopírovat  {esc} Zpět` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hashe  {f5} Kopírovat  {esc} Zpět` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Vytvořit  {f2} Druh  {f3} Relativní  {pgUp}/{pgDn} Seznam  {esc} Zrušit` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Vytvořit  {f2} Druh  {f3} Relativní  {esc} Zrušit` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Vytvořit  {f2} Druh  {esc} Zrušit` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Načíst znovu   {up}/{down} a {pgUp}/{pgDn} Posun   {esc} Vlastnosti` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Znovu  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Vlastnosti` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Znovu  {up}/{down} Posun  {esc} Vlastnosti` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Vybrat  {enter} Prozkoumat  {r} Znovu prohledat  {esc} Panely` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Vybrat  {enter} Prozkoumat  {r} Znovu prohledat  {esc} Panely` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Tuto akci nelze vrátit zpět: napište {word} a pak stiskněte {enter}. |
| `Terminal.Session.TypeWord` | Napište {word} \> |
| `Terminal.Session.Delete` | smazat |
| `Terminal.Session.Replace` | nahradit |
| `Terminal.Session.Discard` | zahodit |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Psaní Filtr   {enter} Spustit vybraný   {up}/{down} Vybrat   {pgUp}/{pgDn} Posun   {esc} Panely` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Spustit  {up}/{down} Vybrat  {pgUp}/{pgDn} Posun  {esc} Panely` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Spustit  {up}/{down} Vybrat  {esc} Panely` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Náhled  {enter} Ponechat a uložit  {esc} Zrušit` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Náhled  {enter} Uložit  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Doplňková data   {m} Režim   {l} Seznamy ACL   {r} Načíst znovu   {up}/{down} Posun   {esc} Panely` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Doplňková  {m} Režim  {l} ACL  {r} Znovu  {up}/{down} Posun  {esc} Panely` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Úsek  {pgUp}/{pgDn} Řádky  {tab} Text/Hex  {p} Cesty  {esc} Zpět` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Úsek  {pgUp}/{pgDn} Řádky  {tab} Text/Hex  {p} Cesty  {esc} Zpět` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Úsek  {pgUp}/{pgDn} Řádky  {tab} Režim  {p} Cesty  {esc} Zpět` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Úsek  {tab} Režim  {p} Cesty  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Režim  {c} Tabulátory  {p} Cesty  {esc} Zpět` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Režim  {p} Cesty  {esc} Zpět` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Režim  {p} Cesty  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Dokončit uložení  {b} Vrátit bajty zpět  {esc} Odejít a ponechat žurnál` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Dokončit  {b} Vrátit  {esc} Odejít se žurnálem` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Šipky/HJKL Pohyb  {pgUp}/{pgDn} Stránka  {g} Přejít na  {e} Upravit  {u} Vrátit zpět  {y} Znovu` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Šipky Pohyb  {pgUp}/{pgDn} Strana  {g} Skok  {e} Úprava  {u} Vrátit  {y} Znovu` |

### 7. Polish (pl)

Plural categories of the language: `#one`, `#few`, `#many`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} plik |
| `App.Counts.CountFiles#few` | {count} pliki |
| `App.Counts.CountFiles#many` | {count} plików |
| `App.Counts.CountFolders#one` | {count} folder |
| `App.Counts.CountFolders#few` | {count} foldery |
| `App.Counts.CountFolders#many` | {count} folderów |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Pliki |
| `App.Find.Find` | \_Znajdź |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Plik |
| `App.MainMenuModel.Mark` | \_Oznacz |
| `App.MainMenuModel.Navigate` | Pr\_zejdź |
| `App.MainMenuModel.Commands` | Pol\_ecenia |
| `App.MainMenuModel.Panels` | P\_anele |
| `App.MainMenuModel.View` | \_Widok |
| `App.MainMenuModel.Tools` | \_Narzędzia |
| `App.MainMenuModel.Help` | Pomo\_c |
| `App.MainMenuModel.Archives` | \_Archiwa |
| `App.MainMenuModel.Inspect` | \_Zbadaj |
| `App.MainMenuModel.WorkingSets` | Ze\_stawy robocze |
| `App.MainMenuModel.Registry` | R\_ejestr |
| `App.MainMenuModel.Arrange` | R\_ozmieść |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Do panelu {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Do panelu {number}: {path} |
| `App.MainWindow.CurrentDestination` | Bieżąca lokalizacja docelowa. |
| `App.MainWindow.BackHistory` | Historia wstecz |
| `App.MainWindow.ForwardHistory` | Historia dalej |
| `App.MainWindow.FocusReturnedItem` | Fokus wrócił do elementu: {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Zatrzymanie przy następnym bezpiecznym kroku; ukończone kroki zostają zachowane |
| `App.OperationCenter.Preparing[preparing]` | Przygotowywanie |
| `App.OperationCenter.Preparing[readingArchive]` | Odczytywanie archiwum |
| `App.OperationCenter.Preparing[rebuilding]` | Przebudowywanie |
| `App.OperationCenter.Preparing[checking]` | Sprawdzanie |
| `App.OperationCenter.Preparing[saving]` | Zapisywanie |
| `App.OperationCenter.Preparing[finishingSafely]` | Bezpieczne kończenie |
| `App.OperationCenter.DoneTotalItems#one` | {done} z {total} elementu |
| `App.OperationCenter.DoneTotalItems#few` | {done} z {total} elementów |
| `App.OperationCenter.DoneTotalItems#many` | {done} z {total} elementów |
| `App.OperationCenter.EstimatingTimeLeft` | szacowanie pozostałego czasu… |
| `App.OperationCenter.CountNotProcessed#one` | {count} nieprzetworzony |
| `App.OperationCenter.CountNotProcessed#few` | {count} nieprzetworzone |
| `App.OperationCenter.CountNotProcessed#many` | {count} nieprzetworzonych |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Przenoszenie do Kosza |
| `App.OperationCenter.MovingRecycleBin[trash]` | Przenoszenie do Kosza |
| `App.OperationCenter.VerifyingPercent` | weryfikacja, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Stan odzyskiwania jest dostępny, gdy rozpocznie się działanie. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Stan działania odzyskiwania jest niedostępny. Przejrzyj operację i dziennik operacji. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | Nowy problem; łącznie {total}. Najnowszy: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#few` | {count} nowe problemy; łącznie {total}. Najnowszy: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} nowych problemów; łącznie {total}. Najnowszy: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Najnowsze szczegóły przekraczają limit przechowywania; zobacz liczbę problemów. |
| `App.OperationCenter.IssueDetailsUnavailable` | Szczegóły problemu są niedostępne. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Kopiuj |
| `App.OperationDialogs.Copy[move]` | Przenieś |
| `App.OperationDialogs.Copy2[copy]` | Kopiuj |
| `App.OperationDialogs.Copy2[move]` | Przenieś |
| `App.OperationDialogs.CopyNameSize[copy]` | Kopiuj plik „{name}” ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Przenieś plik „{name}” ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Kopiuj {count} element |
| `App.OperationDialogs.CopyCountItems[copy]#few` | Kopiuj {count} elementy |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Kopiuj {count} elementów |
| `App.OperationDialogs.CopyCountItems[move]#one` | Przenieś {count} element |
| `App.OperationDialogs.CopyCountItems[move]#few` | Przenieś {count} elementy |
| `App.OperationDialogs.CopyCountItems[move]#many` | Przenieś {count} elementów |
| `App.OperationDialogs.To` | Do: |
| `App.OperationDialogs.PanelNumber` | Do (panel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Brak panelu docelowego. Wpisz folder, do którego chcesz skopiować elementy. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Brak panelu docelowego. Wpisz folder, do którego chcesz przenieść elementy. |
| `App.OperationDialogs.EnterDestinationFolder` | Wprowadź folder docelowy. |
| `App.OperationDialogs.Destination` | Lokalizacja docelowa |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Ten plik CAB jest podpisany cyfrowo. Zmiana usuwa jego podpis cyfrowy; operacja prosi o potwierdzenie tego, zanim przebuduje plik CAB. |
| `App.OperationDialogs.AskEachTime` | Pytaj za każdym razem |
| `App.OperationDialogs.SkipExisting` | Pomiń istniejące |
| `App.OperationDialogs.Replace` | Zastąp |
| `App.OperationDialogs.ReplaceIfNewer` | Zastąp, jeśli nowszy |
| `App.OperationDialogs.KeepBothRenameCopy` | Zachowaj oba: zmień nazwę kopii |
| `App.OperationDialogs.SizeMetadataFast` | Rozmiar i metadane (szybko) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | wszystkie pliki (maska, np. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | bez limitu |
| `App.OperationDialogs.IfItemAlreadyExists` | Jeśli element już istnieje: |
| `App.OperationDialogs.Verification` | Weryfikacja: |
| `App.OperationDialogs.SpeedLimitMBS` | Limit szybkości (MB/s): |
| `App.OperationDialogs.Options` | Opcje |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Uwzględnij {count} oznaczony element ukryty przez filtr |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#few` | Uwzględnij {count} oznaczone elementy ukryte przez filtr |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Uwzględnij {count} oznaczonych elementów ukrytych przez filtr |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} rozpoczyna od razu · przycisk Dodaj do kolejki czeka na inne operacje na tym samym dysku · po rozpoczęciu lokalizacji docelowej nie można zmienić |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Inna aplikacja może zmienić ten plik zdalny po końcowym sprawdzeniu wykonanym przez aplikację FileCat. Jeśli wybierzesz opcję Zastąp, ta nowsza zmiana może zostać utracona. Aby zachować plik w lokalizacji docelowej, wybierz opcję Zachowaj oba: zmień nazwę kopii. |
| `App.OperationDialogs.Cancel` | Anuluj |
| `App.OperationDialogs.Queue` | Dodaj do kolejki |
| `App.OperationDialogs.CheckingDestination` | Sprawdzanie lokalizacji docelowej… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Trwale usunąć element „{name}”? Tego nie można cofnąć. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Przenieść element „{name}” do Kosza? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Przenieść element „{name}” do Kosza? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | To są oryginalne elementy w swoich lokalizacjach, a nie tylko wpisy zestawu wyników. Aby jedynie wykluczyć je z zestawu, użyj polecenia Wyklucz z zestawu wyników. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Usuń także {count} oznaczony element obecnie ukryty przez filtr |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#few` | Usuń także {count} oznaczone elementy obecnie ukryte przez filtr |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Usuń także {count} oznaczonych elementów obecnie ukrytych przez filtr |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} element nie może trafić do Kosza: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#few` | {count} elementy nie mogą trafić do Kosza: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | {count} elementów nie może trafić do Kosza: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} element nie może trafić do Kosza: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#few` | {count} elementy nie mogą trafić do Kosza: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | {count} elementów nie może trafić do Kosza: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Pozostaw te elementy nietknięte |
| `App.OperationDialogs.DeletePermanently` | Usuń trwale |
| `App.OperationDialogs.DeletePermanently2` | Usuń trwale |
| `App.OperationDialogs.Delete` | Usuń |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Element „{name}” już istnieje w folderze {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Istniejący element zostanie zachowany w tym folderze pod nazwą „{name}”. |
| `App.OperationDialogs.Replace2` | Zastąp |
| `App.OperationDialogs.ShowSpeedHistory` | Pokaż historię szybkości |
| `App.OperationDialogs.HideSpeedHistory` | Ukryj historię szybkości |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Tego elementu nie można przenieść do Kosza. |
| `App.Operations.TheseItemsCannotRecycled#few` | Tych elementów nie można przenieść do Kosza. |
| `App.Operations.TheseItemsCannotRecycled#many` | Tych elementów nie można przenieść do Kosza. |
| `App.Operations.DeleteSummaryPermanently` | Trwale usunąć {summary}? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Dysk {device} nie odpowiada. Pozostałe dyski działają dalej; jego operacje będą kontynuowane, gdy znów zacznie odpowiadać. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} oznaczony element ukryty w tym panelu nie jest uwzględniony. Aby go uwzględnić, wyczyść szybkie wyszukiwanie. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#few` | {count} oznaczone elementy ukryte w tym panelu nie są uwzględnione. Aby je uwzględnić, wyczyść szybkie wyszukiwanie. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | {count} oznaczonych elementów ukrytych w tym panelu nie jest uwzględnionych. Aby je uwzględnić, wyczyść szybkie wyszukiwanie. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | Wykluczono {count} element z zestawu wyników. Niczego nie usunięto. |
| `App.Operations.RemovedCountItemsFromResultSet#few` | Wykluczono {count} elementy z zestawu wyników. Niczego nie usunięto. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | Wykluczono {count} elementów z zestawu wyników. Niczego nie usunięto. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | Skopiowano {count} ścieżkę UNC do schowka. |
| `App.Operations.CopiedCountUNCPathsClipboard#few` | Skopiowano {count} ścieżki UNC do schowka. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | Skopiowano {count} ścieżek UNC do schowka. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | Aplikacja FileCat wykonuje {count} operację na plikach; wylogowanie ją przerwie, a FileCat przejrzy ją przy następnym uruchomieniu. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#few` | Aplikacja FileCat wykonuje {count} operacje na plikach; wylogowanie je przerwie, a FileCat przejrzy je przy następnym uruchomieniu. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | Aplikacja FileCat wykonuje {count} operacji na plikach; wylogowanie je przerwie, a FileCat przejrzy je przy następnym uruchomieniu. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} edytor szesnastkowy ma niezapisane zmiany. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#few` | {count} edytory szesnastkowe mają niezapisane zmiany. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | {count} edytorów szesnastkowych ma niezapisane zmiany. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: niepowodzenie — {summary} ({operations} pokazuje szczegóły) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Sprawdzanie, czy {count} element może trafić do Kosza… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#few` | Sprawdzanie, czy {count} elementy mogą trafić do Kosza… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | Sprawdzanie, czy {count} elementów może trafić do Kosza… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Sprawdzanie, czy {count} element może trafić do Kosza… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#few` | Sprawdzanie, czy {count} elementy mogą trafić do Kosza… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | Sprawdzanie, czy {count} elementów może trafić do Kosza… |
| `App.Operations.DriveLetter` | Dysk {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | pozostało {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Raport aplikacji FileCat o miejscu na dysku |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Zarejestrowany widok filtrowany |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Zarejestrowane zaznaczone wiersze |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Cały niefiltrowany wynik |
| `Core.Analysis.CapturedScope` | Zarejestrowany zakres |
| `Core.Analysis.ObservedUTC` | Zaobserwowano (UTC) |
| `Core.Analysis.MetricMetric` | Miara: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Rozmiar plików |
| `Core.Analysis.FileSize[uniqueFileSize]` | Rozmiar unikatowych plików |
| `Core.Analysis.FileSize[onDisk]` | Na dysku — zgłoszone |
| `Core.Analysis.FileSize[files]` | Pliki |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Bajty logiczne na zaobserwowaną ścieżkę pliku; aliasy mogą być liczone wielokrotnie. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Zweryfikowana tożsamość pliku jest liczona raz w obrębie zakresu; tożsamość niezweryfikowana jest wykazywana osobno. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Alokacja zgłoszona przez dostawcę na zgodnych podstawach; nie jest to miejsce wyłączne ani takie, którego odzyskanie jest gwarantowane. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Zaobserwowane ścieżki plików; nieznane pokrycie przestrzeni nazw jest wykazywane osobno. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Przechodzenie ukończone zgodnie z zarejestrowanymi zasadami |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | CZĘŚCIOWE OBSERWACJE — to nie jest pełny spis |
| `Core.Analysis.Freshness` | Aktualność |
| `Core.Analysis.Observed[observed]` | Zaobserwowane |
| `Core.Analysis.Observed[possiblyStale]` | Być może nieaktualne |
| `Core.Analysis.Observed[sourceUnavailable]` | Źródło niedostępne |
| `Core.Analysis.Observed[identityMismatch]` | Niezgodność tożsamości |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Pominięto nazwy, lokalizatory i identyfikatory źródła. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Uwzględniono poufne wyświetlane lokalizacje; nieprzetworzone tożsamości i nazwy są dostępne tylko w pełnym spisie .fcdsa. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Zawiera obserwacje uzyskane dzięki dostępowi uprzywilejowanemu. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Sumy zbiorcze folderów nakładają się: nie sumuj wierszy nadrzędnych i podrzędnych. Współdzielone alokacje i obciążenia przypisane gdzie indziej nie są wyłącznym miejscem możliwym do odzyskania. Nieznane pomiary nie oznaczają zera. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Podsumowanie opisuje zarejestrowany zakres źródła; zaznaczone wiersze nie są sumowane. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Wyświetlany tekst zawiera sekwencje ucieczki i może być skrócony. Raporty zawierają obserwacje, a nie uwierzytelnione pochodzenie ani uprawnienia dostępu do zapisanych źródeł. |
| `Core.Analysis.CapturedReportRowsCount` | Zarejestrowane wiersze raportu: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Analizy: dla tego raportu nie zarejestrowano osobnych wyników analiz. |
| `Core.Analysis.CapturedItems` | Zarejestrowane elementy |
| `Core.Analysis.Item` | Element |
| `Core.Analysis.DisplayedLocation` | Wyświetlana lokalizacja |
| `Core.Analysis.MissingStates` | Stany braku danych |
| `Core.Analysis.Caveats` | Zastrzeżenia |
| `Core.Analysis.ItemNumber` | Element {number} |
| `Core.Analysis.NotCounted` | Nie liczono |
| `Core.Analysis.NotMeasured` | Nie mierzono |
| `Core.Analysis.NamespaceIncomplete` | Niepełna przestrzeń nazw |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Pozostają niezmierzone dowody; znane wartości są sumami częściowymi. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Zarejestrowany raport przekracza limity swojego formatu lub szczegółowości. Wybierz mniej wierszy raportu czytelnego dla człowieka albo pełny eksport CSV. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Ten plik CAB jest jedną z części zestawu plików CAB. Aplikacja FileCat odczytuje cały zestaw, ale nie zmienia jego części. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Plik CAB może zawierać najwyżej {limit} plików. Po tej zmianie byłoby ich {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | W archiwum „{name}” pomyślnie przetestowano {passed} z {total} pliku. |
| `Core.Cab.NameHadPassedTotalFilesPass#few` | W archiwum „{name}” pomyślnie przetestowano {passed} z {total} plików. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | W archiwum „{name}” pomyślnie przetestowano {passed} z {total} plików. |
| `Core.Cab.CountMoreLinesNotShown#one` | {count} kolejny wiersz nie jest pokazany. |
| `Core.Cab.CountMoreLinesNotShown#few` | {count} kolejne wiersze nie są pokazane. |
| `Core.Cab.CountMoreLinesNotShown#many` | {count} kolejnych wierszy nie jest pokazanych. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Ten plik CAB jest podpisany cyfrowo. Przed jego zmianą potwierdź utratę podpisu cyfrowego. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Wyświetlenie zapisów dziennika zmian dysku, od najnowszych: które elementy utworzono, zmieniono lub usunięto albo którym zmieniono nazwę, kiedy i w którym folderze. {enter} przechodzi do elementu, {view} pokazuje cały wpis. Wymaga uprawnień administratora (NTFS i ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Wybór dysku lub obrazu dysku: jego usunięte pliki otwierają się na nowej karcie, skąd można je skopiować ({copy}) na inny dysk. |
| `Core.CommandDescriptions.ChooseTarget` | Miejsce, do którego {copy} i {move} kopiują i przenoszą przy trzech lub więcej panelach; to samo robi polecenie Ustaw jako cel w nagłówku panelu. |
| `Core.CommandDescriptions.Parent` | Przejście w górę, do folderu zawierającego bieżący folder (także {backspace}). |
| `Core.CommandDescriptions.Copy` | Skopiowanie oznaczonych elementów (lub elementu pod kursorem) do folderu panelu docelowego albo do wybranego miejsca. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Przeniesienie oznaczonych elementów (lub elementu pod kursorem) do Kosza; {permanent} usuwa trwale. |
| `Core.CommandDescriptions.Delete[trash]` | Przeniesienie oznaczonych elementów (lub elementu pod kursorem) do Kosza; {permanent} usuwa trwale. |
| `Core.CommandDescriptions.HiddenData` | Wyświetlenie nazw, kategorii i dostępnych długości danych dodatkowych. {view} odczytuje zaznaczoną wartość, {copy} eksportuje dozwolone zaznaczenie, a {delete} żąda usunięcia. Spis atrybutów rozszerzonych systemu Windows wymaga wyraźnej zgody. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Pokazanie lub ukrycie przycisków nad każdym panelem, które jednym kliknięciem otwierają dysk, lokalizację Ten komputer, folder specjalny, zakładkę lub zapisany serwer: wszystko, co oferują {locationMenuSource} i {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Przeglądanie poleceń i ich bieżących klawiszy; aby przypisać klawisz, naciśnij {f2} w zaznaczonym wierszu. |
| `Core.CommandDescriptions.CountFolderSizes` | Obliczenie w tle rozmiarów oznaczonych folderów (lub folderu pod kursorem); wiersz stanu je sumuje. {esc} zatrzymuje obliczanie. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Wyświetl |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Edytuj |
| `Core.CommandKeyBar.EditNew` | Nowy plik |
| `Core.CommandKeyBar.Copy` | Kopiuj |
| `Core.CommandKeyBar.Move` | Przenieś |
| `Core.CommandKeyBar.MakeDirectory` | Nowy folder |
| `Core.CommandKeyBar.Delete` | Usuń |
| `Core.CommandKeyBar.DeletePermanent` | Usuń! |
| `Core.CommandKeyBar.Exit` | Zakończ |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;administrator;podniesienie uprawnień;podnieś uprawnienia;UAC;uruchom jako;uruchom jako administrator;elevate;run as |
| `Core.CommandKeywords.FindDeleted` | odzyskaj;odzyskać;odzyskiwanie;cofnij usunięcie;przywróć usunięte;utracone pliki;usunięte pliki;znajdź usunięte pliki;obraz dysku;skanuj dysk;recover;undelete |
| `Core.CommandKeywords.Settings` | opcje;preferencje;konfiguracja;konfiguruj;skonfiguruj;dostosuj;kolumny;options;preferences;setup;config |
| `Core.CommandKeywords.Pack` | zip;cab;kompresuj;skompresuj;kompresja;utwórz archiwum;archiwizuj;compress |
| `Core.CommandKeywords.Delete` | skasuj;kasuj;wymaż;wyrzuć;kosz;do kosza;delete;remove |
| `Core.CommandKeywords.DeletePermanent` | skasuj trwale;wymaż trwale;usuń na stałe;usuń na zawsze;usuń bezpowrotnie;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Wyświetl |
| `Core.CommandTitles.ViewAlternate` | Wyświetl jako hex / alternatywna przeglądarka |
| `Core.CommandTitles.Edit` | Edytuj |
| `Core.CommandTitles.EditNew` | Edytuj nowy plik… |
| `Core.CommandTitles.Copy` | Kopiuj… |
| `Core.CommandTitles.Duplicate` | Duplikuj tutaj… |
| `Core.CommandTitles.Move` | Przenieś / zmień nazwę… |
| `Core.CommandTitles.Rename` | Zmień nazwę w miejscu |
| `Core.CommandTitles.MakeDirectory` | Utwórz folder… |
| `Core.CommandTitles.Delete` | Usuń… |
| `Core.CommandTitles.DeletePermanent` | Usuń trwale… |
| `Core.CommandTitles.Open` | Otwórz |
| `Core.CommandTitles.Properties` | Właściwości |
| `Core.CommandTitles.PermissionsOwnership` | Uprawnienia i własność… |
| `Core.CommandTitles.HiddenData[windows]` | Strumienie i atrybuty |
| `Core.CommandTitles.HiddenData[macOS]` | Atrybuty rozszerzone i rozwidlenie zasobów |
| `Core.CommandTitles.HiddenData[linux]` | Atrybuty rozszerzone |
| `Core.CommandTitles.FileRecord` | Szczegóły systemu plików… |
| `Core.CommandTitles.Reveal[windows]` | Pokaż w Eksploratorze plików |
| `Core.CommandTitles.Reveal[macOS]` | Pokaż w menedżerze plików |
| `Core.CommandTitles.Reveal[linux]` | Pokaż w menedżerze plików |
| `Core.CommandTitles.Checksum` | Oblicz sumy kontrolne… |
| `Core.CommandTitles.Pack` | Spakuj do archiwum… |
| `Core.CommandTitles.Unpack` | Rozpakuj… |
| `Core.CommandTitles.TestArchive` | Testuj integralność archiwum |
| `Core.CommandTitles.Undo` | Cofnij ostatnią operację… |
| `Core.CommandTitles.StorageAttributes` | Kompresja NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Utwórz kopię zapasową klucza EFS… |
| `Core.CommandTitles.BulkRename` | Zmień nazwy zbiorczo… |
| `Core.CommandTitles.RemoveFromSet` | Wyklucz z zestawu (zachowuje elementy) |
| `Core.CommandTitles.DiskSpace` | Użycie dysku… |
| `Core.CommandTitles.FindDeleted` | Odzyskaj usunięte pliki… |
| `Core.CommandTitles.OpenAdministratorWindow` | Otwórz aplikację FileCat jako administrator… |
| `Core.CommandTitles.Exit` | Zakończ |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} ostrzeżenie |
| `Core.Counts.CountWarnings#few` | {count} ostrzeżenia |
| `Core.Counts.CountWarnings#many` | {count} ostrzeżeń |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Obraz |
| `Core.Inspect.Format` | Format |
| `Core.Inspect.Dimensions` | Wymiary |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} px |
| `Core.Inspect.Pixels` | Piksele |
| `Core.Inspect.CountPixels#one` | {count} piksel |
| `Core.Inspect.CountPixels#few` | {count} piksele |
| `Core.Inspect.CountPixels#many` | {count} pikseli |
| `Core.Inspect.ValueMegapixels` | {value} Mpx |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Nie można odczytać wymiarów z nagłówka. |
| `Core.Inspect.Color` | Kolor |
| `Core.Inspect.Grayscale` | skala szarości |
| `Core.Inspect.GrayscaleWithAlpha` | skala szarości z kanałem alfa |
| `Core.Inspect.RGBWithAlpha` | RGB z kanałem alfa |
| `Core.Inspect.Interlaced` | Przeplot |
| `Core.Inspect.YesAdam7` | tak (Adam7) |
| `Core.Inspect.No` | nie |
| `Core.Inspect.Animation` | Animacja |
| `Core.Inspect.CountFramesAPNG#one` | {count} klatka (APNG) |
| `Core.Inspect.CountFramesAPNG#few` | {count} klatki (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} klatek (APNG) |
| `Core.Inspect.ColorProfile` | Profil kolorów |
| `Core.Inspect.EmbeddedICCProfileName` | osadzony profil ICC „{name}” |
| `Core.Inspect.EmbeddedICCProfile` | osadzony profil ICC |
| `Core.Inspect.Resolution` | Rozdzielczość |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Kodowanie |
| `Core.Inspect.Baseline` | podstawowe |
| `Core.Inspect.Lossless` | bezstratne |
| `Core.Inspect.Orientation` | Orientacja |
| `Core.Inspect.Normal` | normalna |
| `Core.Inspect.MirroredHorizontally` | odbicie lustrzane w poziomie |
| `Core.Inspect.Rotated90Clockwise` | obrót o 90° w prawo |
| `Core.Inspect.EXIFBlockCouldNotRead` | Nie można odczytać bloku EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Kopiuj element „{name}” do folderu {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Kopiuj {count} element do folderu {destination} |
| `Core.JobTitles.CopyCountItemsDestination#few` | Kopiuj {count} elementy do folderu {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Kopiuj {count} elementów do folderu {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Przenieś element „{name}” do Kosza |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Przenieś element „{name}” do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Przenieś {count} element do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#few` | Przenieś {count} elementy do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Przenieś {count} elementów do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Przenieś {count} element do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#few` | Przenieś {count} elementy do Kosza |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Przenieś {count} elementów do Kosza |
| `Core.JobTitles.DeleteNamePermanently` | Usuń trwale element „{name}” |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Usuń trwale {count} element |
| `Core.JobTitles.DeleteCountItemsPermanently#few` | Usuń trwale {count} elementy |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Usuń trwale {count} elementów |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Element jest używany przez inny program lub inne okno (na przykład otwartą przeglądarkę lub edytor albo skanowanie antywirusowe). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Odmowa dostępu. Jeśli lokalizacja docelowa jest folderem chronionym, aplikację FileCat może blokować funkcja systemu Windows Kontrolowany dostęp do folderu. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Dostawca magazynu w chmurze (na przykład OneDrive) jest niedostępny, więc nie można odczytać tego pliku dostępnego tylko w trybie online. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Plik jest zaszyfrowany (EFS), a lokalizacja docelowa nie pozwala zachować szyfrowania. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Nie usunięto: ta lokalizacja nie ma Kosza (udziały sieciowe i większość dysków wymiennych). Niczego nie zmieniono. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Nie usunięto: ta lokalizacja nie ma Kosza, którego można użyć (niektóre lokalizacje sieciowe i wymienne nie mają żadnego). Niczego nie zmieniono. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Przywrócono element „{path}” z Kosza. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Przywrócono element „{path}” z Kosza. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Element przeniesiono do Kosza, ale jego miejsce w Koszu jest nieznane. Sprawdź go w Koszu. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Element przeniesiono do Kosza, ale jego miejsce w Koszu jest nieznane. Sprawdź go w Koszu. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} i {b} |
| `Core.Lists.ListAndEnd` | {a} i {b} |
| `Core.Lists.AndCountMore#one` | i jeszcze {count} |
| `Core.Lists.AndCountMore#few` | i jeszcze {count} |
| `Core.Lists.AndCountMore#many` | i jeszcze {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Planowanie |
| `Core.Names.JobStateName[queued]` | W kolejce |
| `Core.Names.JobStateName[running]` | W toku |
| `Core.Names.JobStateName[awaitingDecision]` | Oczekiwanie na Twoją decyzję |
| `Core.Names.JobStateName[pausing]` | Wstrzymywanie |
| `Core.Names.JobStateName[paused]` | Wstrzymano |
| `Core.Names.JobStateName[stopping]` | Zatrzymywanie |
| `Core.Names.JobStateName[canceled]` | Anulowano |
| `Core.Names.JobStateName[interrupted]` | Przerwano |
| `Core.Names.JobStateName[reconciliation]` | Uzgadnianie |
| `Core.Names.JobStateName[completed]` | Ukończono |
| `Core.Names.JobStateName[completedWithIssues]` | Ukończono z problemami |
| `Core.Names.JobStateName[failed]` | Niepowodzenie |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} bajt |
| `Core.Units.Bytes#few` | {count} bajty |
| `Core.Units.Bytes#many` | {count} bajtów |
| `Core.Units.UnknownSize` | nieznany rozmiar |
| `Core.Units.RateBelowOne` | \<1 B/s |
| `Core.Units.RateBytes` | {value} B/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} godz. {m} min |
| `Core.Units.Seconds#one` | {count} sekunda |
| `Core.Units.Seconds#few` | {count} sekundy |
| `Core.Units.Seconds#many` | {count} sekund |
| `Core.Units.TimeAFewSeconds` | kilka sekund |
| `Core.Units.TimeAbout` | około {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat — okno administratora |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | Aplikacja FileCat nie może ograniczyć lokalizacji, z których jej program uruchamiający okno administratora ładuje kod. Niczego nie uruchomiono. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Program uruchamiający okno administratora aplikacji FileCat nie może znaleźć własnego folderu. Niczego nie uruchomiono. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Program uruchamiający okno administratora aplikacji FileCat nie może usunąć ustawień środowiska uruchomieniowego .NET ze swojego środowiska. Niczego nie uruchomiono. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | Aplikacja FileCat nie może uruchomić pliku {path} jako administrator (błąd systemu Windows {code}). Jeśli brakuje tego pliku, zainstaluj ponownie aplikację FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Program uruchamiający okno administratora aplikacji FileCat nie może uruchomić aplikacji FileCat. Niczego nie uruchomiono. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Utwórz skrót na pulpicie |
| `Setup.Desktop.Shortcuts` | Skróty: |
| `Setup.Desktop.StartFileCat` | Uruchom aplikację FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Instalator aplikacji FileCat dla procesorów ARM64 wymaga systemu Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Instalator aplikacji FileCat wymaga systemu Windows 10 w wersji 1607 lub nowszej albo systemu Windows Server 2016 lub nowszego. |
| `Setup.Desktop.ClosingFileCat` | Zamykanie aplikacji FileCat… |
| `Setup.Desktop.FileCatStillRunning` | Aplikacja FileCat nadal działa |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Być może pyta ona o trwające operacje lub niezapisane zmiany. Odpowiedz na pytanie w aplikacji FileCat, a następnie wybierz przycisk Sprawdź ponownie. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Przycisk Zakończ aplikację FileCat natychmiast zatrzymuje jej trwające operacje, a niezapisane zmiany zostają utracone. |
| `Setup.Desktop.CheckAgain` | Sprawdź ponownie |
| `Setup.Desktop.EndFileCat` | Zakończ aplikację FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Dodaj filecat-tui do zmiennej {variable} dla nowych terminali |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Wybierz lokalny folder instalacji bez linków ani punktów połączenia. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Zamknij zainstalowaną aplikację FileCat Terminal i jej proces roboczy archiwów, a następnie spróbuj ponownie uruchomić instalator. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Menedżer plików |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Wielopanelowy menedżer plików z wbudowanymi przeglądarkami i odzyskiwaniem usuniętych plików |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Edytuj/Przejrzyj zatwierdzenie   {f4} Edytor   {f5} Zapisz kopię   {f8} Odrzuć   {esc} Zostaw edycję` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Przejrzyj  {f4} Edytuj  {f5} Kopia  {f8} Odrzuć  {esc} Zostaw` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Odblokuj   {backspace} Zmaż znak   {ctrlU} Wyczyść   {esc} Zostaw edycję` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Odblokuj  {backspace} Zmaż  {ctrlU} Wyczyść  {esc} Zostaw` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Spakuj  {f2} Format  {f3} Ścieżki  {pgUp}/{pgDn} Szczegóły  {ctrlU} Wyczyść  {esc} Anuluj` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Spakuj  {f2} Format  {f3} Ścieżki  {esc} Anuluj` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Ukryte oznaczenia   {pgUp}/{pgDn} Elementy   Wpisz {word}, potem {enter}   {esc} Zostaw archiwum bez zmian` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Ukryte oznaczenia   Wpisz {word}, potem {enter}   {esc} Zostaw archiwum bez zmian` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Ukryte  Wpisz {word}, potem {enter}  {esc} Zostaw` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Zastosuj filtr   {up}/{down} Historia   {ctrlU} Wyczyść tekst   {esc} Anuluj` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Zastosuj  {up}/{down} Historia  {ctrlU} Wyczyść  {esc} Anuluj` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Zostań tutaj   {ctrlU} Wyczyść   {esc} Wróć do poprzedniego miejsca` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Zostań  {ctrlU} Wyczyść  {esc} Wróć` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Otwórz  {backspace} W górę  {f3} Wyświetl  {tab} Panel  {f1} Pomoc  {f10} Zakończ` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Otwórz  {backspace} W górę  {f3} Wyświetl  {tab} Panel  {f10} Zakończ` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Otwórz  {backspace} W górę  {f3} Wyświetl  {f10} Zakończ` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Otwórz  {backspace} W górę  {f10} Zakończ` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Sekcje  {up}/{down} Wiersze  {pgUp}/{pgDn} Strony  {slash} Znajdź  {question} Wstecz  {n}/{shiftN} Trafienia  {k} Klawisze  {t} Motyw  {esc} Wróć` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Sekcje  {pgUp}/{pgDn} Strony  {slash}{question} Znajdź  {n}/{shiftN}  {k} Klawisze  {t} Motyw  {esc} Wróć` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Sekcje  {slash}{question} Znajdź  {k} Klawisze  {t} Motyw  {esc} Wróć` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Sekcje  {slash}{question} Znajdź  {k} Klawisze  {esc} Wróć` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Przewiń  {home}/{end}  {slash} Znajdź  {n}/{shiftN} Trafienia  {colon} Idź do` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Znajdź  {n}/{shiftN} Trafienia  {colon} Idź do` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Znajdź  {n}/{shiftN} Trafienia  {colon} Idź` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Znajdź  {n}/{shiftN} Trafienia` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Znajdź` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Operacja  {c} Przejrzyj dokładne czyszczenie archiwum  {pgUp}/{pgDn} Dowody  {esc} Wróć` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Operacja  {c} Przegląd czyszczenia  {pgUp}/{pgDn} Dowody  {esc} Wróć` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Operacja  {c} Czyszczenie  {pgUp}/{pgDn} Dowody  {esc} Wróć` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Operacja  {up}/{down} Źródło  {r} Zbadaj bieżące  {pgUp}/{pgDn} Szczegóły  {esc} Wróć` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Operacja  {up}/{down} Źródło  {r} Zbadaj  {pgUp}/{pgDn} Szczegóły  {esc} Wróć` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Operacja  {up}/{down} Źródło  {r} Zbadaj  {esc} Wróć` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Wpisz {word}, potem {enter}   {pgUp}/{pgDn} Przewiń   {esc} Zostaw` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Wpisz {word}, potem {enter}   {esc} Zostaw` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | filecat-tui wymaga terminala interaktywnego. W przypadku SSH przydziel PTY poleceniem {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: zmienna {variable} nie jest ustawiona na typ terminala, którego można użyć; ustaw ją odpowiednio do swojego terminala (na przykład {example}) i uruchom ponownie. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: opcja {elevated} uruchamia program z ustawieniami domyślnymi i odrzuca opcje {profile}, {data}, {choosedir} i {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: inna sesja aplikacji FileCat zmienia pliki dla tego konta; czas oczekiwania: najwyżej {wait} ({ctrlC} anuluje). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | W panelach {f1} wyświetla listę wszystkich klawiszy, a {f10} kończy pracę. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Przejdź  1-9 Przejdź  {a} Dodaj ten folder  {d} Wyklucz  {esc} Wróć` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Przejdź  {a} Dodaj  {d} Wyklucz  {esc} Wróć` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Utwórz na urządzeniu   {ctrlU} Wyczyść   {esc} Anuluj` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Utwórz   {esc} Anuluj` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Usuń trwale  {f3} Pełna ścieżka  {esc} Anuluj` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Usuń  {f3} Ścieżka  {esc} Anuluj` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | USUŃ TRWALE |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | PRZENIEŚ DO KOSZA |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | PRZENIEŚ DO KOSZA |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Aby trwale usunąć, wpisz słowo {word}, a następnie naciśnij {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Usuwa dokładnie to, co przejrzano; kopia nie zostaje. Usuwane są same linki, nigdy ich cele. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Kopia nie zostaje. Usuwane są same linki, nigdy ich cele. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Element trafia do Kosza w swoim systemie plików. Nic nie jest usuwane. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Element trafia do Kosza; nic nie jest usuwane. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Element trafia do Kosza w swoim systemie plików. Nic nie jest usuwane. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Element trafia do Kosza; nic nie jest usuwane. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Policzono dotąd {count} element w środku; odczytywanie |
| `Terminal.Operations.CountedCountItemsInsideSoFar#few` | Policzono dotąd {count} elementy w środku; odczytywanie |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | Policzono dotąd {count} elementów w środku; odczytywanie |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Folder lub zaznaczenie zmieniło się od czasu tego przeglądu: naciśnij {esc}, a potem {review}, aby przejrzeć ponownie. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Usuń trwale   {f4} Ukryte oznaczenia   {up}/{down} {pgUp}/{pgDn} Przewiń   {esc} Anuluj` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Usuń trwale  {f4} Ukryte oznaczenia  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Usuń trwale  {f4} Ukryte  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Usuń  {f4} Ukryte  {up}/{down} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Przenieś do Kosza   {f4} Ukryte oznaczenia   {up}/{down} {pgUp}/{pgDn} Przewiń   {esc} Anuluj` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Przenieś do Kosza  {f4} Ukryte  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Kosz  {f4} Ukryte  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Kosz  {f4} Ukryte  {up}/{down} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Przenieś do Kosza   {f4} Ukryte oznaczenia   {up}/{down} {pgUp}/{pgDn} Przewiń   {esc} Anuluj` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Przenieś do Kosza  {f4} Ukryte  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Kosz  {f4} Ukryte  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Kosz  {f4} Ukryte  {up}/{down} Przewiń  {esc} Anuluj` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Zmień nazwę  {up}/{down}/{tab} Pole  {space} Przełącz  {esc} Anuluj` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Zmień nazwę  {tab} Pole  {space} Przełącz  {esc} Anuluj` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Zmień nazwę  {tab} Pole  {esc} Anuluj` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Wszystkie typy lub SHA-256  {up}/{down} Wybierz  {f5} Kopiuj sumę  {ctrlU} Wyczyść  {esc} Wróć` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Sumy  {up}/{down} Wybierz  {f5} Kopiuj sumę  {ctrlU} Wyczyść  {esc} Wróć` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Sumy  {up}/{down} Wybierz  {f5} Kopiuj  {esc} Wróć` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Sumy  {f5} Kopiuj  {esc} Wróć` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Utwórz  {f2} Typ  {f3} Względny  {pgUp}/{pgDn} Lista  {esc} Anuluj` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Utwórz  {f2} Typ  {f3} Względny  {esc} Anuluj` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Utwórz  {f2} Typ  {esc} Anuluj` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Odczytaj ponownie   {up}/{down} & {pgUp}/{pgDn} Przewiń   {esc} Właściwości` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Ponów  {up}/{down} {pgUp}/{pgDn} Przewiń  {esc} Właściwości` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Ponów  {up}/{down} Przewiń  {esc} Właściwości` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Wybierz  {enter} Zbadaj  {r} Skanuj ponownie  {esc} Panele` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Wybierz  {enter} Zbadaj  {r} Skanuj ponownie  {esc} Panele` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Tego nie można cofnąć: wpisz słowo {word}, a następnie naciśnij {enter}. |
| `Terminal.Session.TypeWord` | Wpisz {word} \> |
| `Terminal.Session.Delete` | usuń |
| `Terminal.Session.Replace` | zastąp |
| `Terminal.Session.Discard` | odrzuć |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Pisanie Filtruj   {enter} Uruchom zaznaczone   {up}/{down} Wybierz   {pgUp}/{pgDn} Przewiń   {esc} Panele` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Uruchom  {up}/{down} Wybierz  {pgUp}/{pgDn} Przewiń  {esc} Panele` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Uruchom  {up}/{down} Wybierz  {esc} Panele` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Podgląd  {enter} Zachowaj i zapisz  {esc} Anuluj` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Podgląd  {enter} Zapisz  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Dane dodatkowe   {m} Tryb   {l} Listy ACL   {r} Odczytaj ponownie   {up}/{down} Przewiń   {esc} Panele` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Dodatki  {m} Tryb  {l} ACL  {r} Ponów  {up}/{down} Przewiń  {esc} Panele` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Seria  {pgUp}/{pgDn} Wiersze  {tab} Tekst/Hex  {p} Ścieżki  {esc} Wróć` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Seria  {pgUp}/{pgDn} Wiersze  {tab} Tekst/Hex  {p} Ścieżki  {esc} Wróć` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Seria  {pgUp}/{pgDn} Wiersze  {tab} Tryb  {p} Ścieżki  {esc} Wróć` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Seria  {tab} Tryb  {p} Ścieżki  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Tryb  {c} Tabulatory  {p} Ścieżki  {esc} Wróć` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Tryb  {p} Ścieżki  {esc} Wróć` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Tryb  {p} Ścieżki  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Dokończ zapis  {b} Wycofaj bajty  {esc} Wyjdź i zostaw dziennik operacji` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Dokończ  {b} Wycofaj  {esc} Wyjdź i zostaw dziennik operacji` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Strzałki/HJKL Ruch  {pgUp}/{pgDn} Strona  {g} Idź do  {e} Edytuj  {u} Cofnij  {y} Ponów` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Strzałki Ruch  {pgUp}/{pgDn} Strona  {g} Idź do  {e} Edytuj  {u} Cofnij  {y} Ponów` |

### 8. Slovak (sk)

Plural categories of the language: `#one`, `#few`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} súbor |
| `App.Counts.CountFiles#few` | {count} súbory |
| `App.Counts.CountFiles#other` | {count} súborov |
| `App.Counts.CountFolders#one` | {count} priečinok |
| `App.Counts.CountFolders#few` | {count} priečinky |
| `App.Counts.CountFolders#other` | {count} priečinkov |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Súbory |
| `App.Find.Find` | \_Nájsť |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Súbor |
| `App.MainMenuModel.Mark` | \_Označiť |
| `App.MainMenuModel.Navigate` | P\_rejsť |
| `App.MainMenuModel.Commands` | Prí\_kazy |
| `App.MainMenuModel.Panels` | P\_anely |
| `App.MainMenuModel.View` | \_Zobrazenie |
| `App.MainMenuModel.Tools` | \_Nástroje |
| `App.MainMenuModel.Help` | \_Pomocník |
| `App.MainMenuModel.Archives` | \_Archívy |
| `App.MainMenuModel.Inspect` | \_Preskúmať |
| `App.MainMenuModel.WorkingSets` | Pracovné \_sady |
| `App.MainMenuModel.Registry` | Databáza \_Registry |
| `App.MainMenuModel.Arrange` | \_Usporiadať |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | Do panela {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | Do panela {number}: {path} |
| `App.MainWindow.CurrentDestination` | Aktuálny cieľ. |
| `App.MainWindow.BackHistory` | História navigácie späť |
| `App.MainWindow.ForwardHistory` | História navigácie dopredu |
| `App.MainWindow.FocusReturnedItem` | Zameranie sa vrátilo na položku {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Zastaví operáciu pri najbližšom bezpečnom kroku; dokončené kroky sa zachovajú |
| `App.OperationCenter.Preparing[preparing]` | Pripravuje sa |
| `App.OperationCenter.Preparing[readingArchive]` | Číta sa archív |
| `App.OperationCenter.Preparing[rebuilding]` | Zostavuje sa znova |
| `App.OperationCenter.Preparing[checking]` | Kontroluje sa |
| `App.OperationCenter.Preparing[saving]` | Ukladá sa |
| `App.OperationCenter.Preparing[finishingSafely]` | Bezpečne sa dokončuje |
| `App.OperationCenter.DoneTotalItems#one` | {done} z {total} položky |
| `App.OperationCenter.DoneTotalItems#few` | {done} z {total} položiek |
| `App.OperationCenter.DoneTotalItems#other` | {done} z {total} položiek |
| `App.OperationCenter.EstimatingTimeLeft` | odhaduje sa zostávajúci čas… |
| `App.OperationCenter.CountNotProcessed#one` | {count} nespracovaná |
| `App.OperationCenter.CountNotProcessed#few` | {count} nespracované |
| `App.OperationCenter.CountNotProcessed#other` | {count} nespracovaných |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Presúva sa do Koša |
| `App.OperationCenter.MovingRecycleBin[trash]` | Presúva sa do Koša |
| `App.OperationCenter.VerifyingPercent` | overuje sa, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Stav obnovenia je k dispozícii, keď sa spustí akcia. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Stav akcie obnovenia je nedostupný. Skontrolujte operáciu a žurnál. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | Nový problém; spolu {total}. Najnovší: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#few` | {count} nové problémy; spolu {total}. Najnovší: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} nových problémov; spolu {total}. Najnovší: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Najnovšie podrobnosti presahujú limit uchovávania; pozrite si počet problémov. |
| `App.OperationCenter.IssueDetailsUnavailable` | Podrobnosti o probléme sú nedostupné. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Kopírovanie |
| `App.OperationDialogs.Copy[move]` | Presun |
| `App.OperationDialogs.Copy2[copy]` | Kopírovať |
| `App.OperationDialogs.Copy2[move]` | Presunúť |
| `App.OperationDialogs.CopyNameSize[copy]` | Kopírovať súbor „{name}“ ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Presunúť súbor „{name}“ ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Kopírovať {count} položku |
| `App.OperationDialogs.CopyCountItems[copy]#few` | Kopírovať {count} položky |
| `App.OperationDialogs.CopyCountItems[copy]#other` | Kopírovať {count} položiek |
| `App.OperationDialogs.CopyCountItems[move]#one` | Presunúť {count} položku |
| `App.OperationDialogs.CopyCountItems[move]#few` | Presunúť {count} položky |
| `App.OperationDialogs.CopyCountItems[move]#other` | Presunúť {count} položiek |
| `App.OperationDialogs.To` | Kam: |
| `App.OperationDialogs.PanelNumber` | Kam (panel {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Nie je k dispozícii žiadny cieľový panel. Zadajte priečinok, do ktorého sa má kopírovať. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Nie je k dispozícii žiadny cieľový panel. Zadajte priečinok, do ktorého sa má presúvať. |
| `App.OperationDialogs.EnterDestinationFolder` | Zadajte cieľový priečinok. |
| `App.OperationDialogs.Destination` | Cieľ |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Tento súbor CAB je digitálne podpísaný. Zmena odoberie jeho digitálny podpis; pred opätovným zostavením súboru CAB vás operácia požiada, aby ste to potvrdili. |
| `App.OperationDialogs.AskEachTime` | Vždy sa opýtať |
| `App.OperationDialogs.SkipExisting` | Preskočiť existujúce |
| `App.OperationDialogs.Replace` | Nahradiť |
| `App.OperationDialogs.ReplaceIfNewer` | Nahradiť, ak je zdrojová položka novšia |
| `App.OperationDialogs.KeepBothRenameCopy` | Ponechať oba: premenovať kópiu |
| `App.OperationDialogs.SizeMetadataFast` | Veľkosť a metaúdaje (rýchle) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | všetky súbory (maska, napr. \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | bez obmedzenia |
| `App.OperationDialogs.IfItemAlreadyExists` | Ak položka už existuje: |
| `App.OperationDialogs.Verification` | Overenie: |
| `App.OperationDialogs.SpeedLimitMBS` | Obmedzenie rýchlosti (MB/s): |
| `App.OperationDialogs.Options` | Možnosti |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Zahrnúť {count} označenú položku skrytú filtrom |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#few` | Zahrnúť {count} označené položky skryté filtrom |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | Zahrnúť {count} označených položiek skrytých filtrom |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} spustí operáciu ihneď · tlačidlo Zaradiť do frontu počká na ostatné operácie na tej istej jednotke · po spustení sa cieľ už nedá zmeniť |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Iná aplikácia môže tento vzdialený súbor zmeniť po záverečnej kontrole, ktorú vykoná FileCat. Ak vyberiete možnosť Nahradiť, táto novšia zmena by sa mohla stratiť. Ak chcete tento cieľ zachovať, vyberte možnosť Ponechať oba: premenovať kópiu. |
| `App.OperationDialogs.Cancel` | Zrušiť |
| `App.OperationDialogs.Queue` | Zaradiť do frontu |
| `App.OperationDialogs.CheckingDestination` | Kontroluje sa cieľ… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Natrvalo odstrániť položku „{name}“? Táto akcia sa nedá vrátiť späť. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Presunúť položku „{name}“ do Koša? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Presunúť položku „{name}“ do Koša? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Toto sú pôvodné položky na svojich miestach, nielen záznamy v sade výsledkov. Ak ich chcete zo sady iba odobrať, použite príkaz Odobrať zo sady výsledkov. |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Odstrániť aj {count} označenú položku, ktorá je momentálne skrytá filtrom |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#few` | Odstrániť aj {count} označené položky, ktoré sú momentálne skryté filtrom |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | Odstrániť aj {count} označených položiek, ktoré sú momentálne skryté filtrom |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} položka sa nedá presunúť do Koša: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#few` | {count} položky sa nedajú presunúť do Koša: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | {count} položiek sa nedá presunúť do Koša: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} položka sa nedá presunúť do Koša: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#few` | {count} položky sa nedajú presunúť do Koša: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | {count} položiek sa nedá presunúť do Koša: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Ponechať tieto položky bez zmeny |
| `App.OperationDialogs.DeletePermanently` | Trvalé odstránenie |
| `App.OperationDialogs.DeletePermanently2` | Natrvalo odstrániť |
| `App.OperationDialogs.Delete` | Odstrániť |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Položka „{name}“ v priečinku {folder} už existuje. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Existujúca položka sa v tomto priečinku zachová pod názvom „{name}“. |
| `App.OperationDialogs.Replace2` | Nahradiť |
| `App.OperationDialogs.ShowSpeedHistory` | Zobraziť históriu rýchlosti |
| `App.OperationDialogs.HideSpeedHistory` | Skryť históriu rýchlosti |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Táto položka sa nedá presunúť do Koša. |
| `App.Operations.TheseItemsCannotRecycled#few` | Tieto položky sa nedajú presunúť do Koša. |
| `App.Operations.TheseItemsCannotRecycled#other` | Tieto položky sa nedajú presunúť do Koša. |
| `App.Operations.DeleteSummaryPermanently` | Natrvalo odstrániť {summary}? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Jednotka {device} neodpovedá. Ostatné jednotky pracujú ďalej; jej operácie budú pokračovať, keď začne znova odpovedať. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} označená položka skrytá v tomto paneli je vynechaná. Ak ju chcete zahrnúť, vymažte rýchle vyhľadávanie. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#few` | {count} označené položky skryté v tomto paneli sú vynechané. Ak ich chcete zahrnúť, vymažte rýchle vyhľadávanie. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} označených položiek skrytých v tomto paneli je vynechaných. Ak ich chcete zahrnúť, vymažte rýchle vyhľadávanie. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | Zo sady výsledkov sa odobrala {count} položka. Nič sa neodstránilo. |
| `App.Operations.RemovedCountItemsFromResultSet#few` | Zo sady výsledkov sa odobrali {count} položky. Nič sa neodstránilo. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | Zo sady výsledkov sa odobralo {count} položiek. Nič sa neodstránilo. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | Do Schránky sa skopírovala {count} cesta UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#few` | Do Schránky sa skopírovali {count} cesty UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | Do Schránky sa skopírovalo {count} ciest UNC. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat vykonáva {count} operáciu so súbormi; odhlásenie ju preruší a FileCat ju pri ďalšom spustení skontroluje. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#few` | FileCat vykonáva {count} operácie so súbormi; odhlásenie ich preruší a FileCat ich pri ďalšom spustení skontroluje. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat vykonáva {count} operácií so súbormi; odhlásenie ich preruší a FileCat ich pri ďalšom spustení skontroluje. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} hexadecimálny editor má neuložené zmeny. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#few` | {count} hexadecimálne editory majú neuložené zmeny. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | {count} hexadecimálnych editorov má neuložené zmeny. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: operácia zlyhala – {summary} (podrobnosti zobrazí {operations}) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Pred presunom do Koša sa kontroluje {count} položka… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#few` | Pred presunom do Koša sa kontrolujú {count} položky… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | Pred presunom do Koša sa kontroluje {count} položiek… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Pred presunom do Koša sa kontroluje {count} položka… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#few` | Pred presunom do Koša sa kontrolujú {count} položky… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | Pred presunom do Koša sa kontroluje {count} položiek… |
| `App.Operations.DriveLetter` | Jednotka {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | zostáva {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Zostava aplikácie FileCat o mieste na disku |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Zachytené filtrované zobrazenie |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Zachytené vybraté riadky |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Celý nefiltrovaný výsledok |
| `Core.Analysis.CapturedScope` | Zachytený rozsah |
| `Core.Analysis.ObservedUTC` | Pozorované (UTC) |
| `Core.Analysis.MetricMetric` | Metrika: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Veľkosť súborov |
| `Core.Analysis.FileSize[uniqueFileSize]` | Veľkosť jedinečných súborov |
| `Core.Analysis.FileSize[onDisk]` | Na disku – nahlásené |
| `Core.Analysis.FileSize[files]` | Súbory |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Logické bajty na každú pozorovanú cestu k súboru; aliasy sa môžu započítať opakovane. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Overená identita súboru sa v rámci rozsahu započíta raz; neoverená identita sa uvádza osobitne. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Alokácia nahlásená poskytovateľom na kompatibilných základoch; nejde o výhradné ani zaručene uvoľniteľné miesto. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Pozorované cesty k súborom; neznáme pokrytie priestoru názvov sa uvádza osobitne. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Prechádzanie je v rámci zachytenej politiky úplné |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | ČIASTOČNÉ POZOROVANIA – nejde o úplný súpis |
| `Core.Analysis.Freshness` | Aktuálnosť |
| `Core.Analysis.Observed[observed]` | Pozorované |
| `Core.Analysis.Observed[possiblyStale]` | Možno neaktuálne |
| `Core.Analysis.Observed[sourceUnavailable]` | Zdroj nedostupný |
| `Core.Analysis.Observed[identityMismatch]` | Nezhoda identity |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Názvy, lokátory a identifikátory zdrojov sú vynechané. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Citlivé zobrazené umiestnenia sú zahrnuté; nespracované identity a názvy sú k dispozícii iba v úplnom súpise .fcdsa. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Obsahuje pozorovania získané so zvýšenými oprávneniami. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Súhrny priečinkov sa prekrývajú: nesčítavajte nadradené a podradené riadky. Zdieľané alokácie a miesto započítané inde nepredstavujú výhradné uvoľniteľné miesto. Neznáme merania nie sú nulové. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Súhrn opisuje zachytený rozsah zdroja; vybraté riadky sa nesčítavajú. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | V zobrazenom texte sú špeciálne znaky nahradené únikovými sekvenciami a text môže byť skrátený. Zostavy obsahujú pozorovania, nie overený pôvod ani povolenie na prístup k zaznamenaným zdrojom. |
| `Core.Analysis.CapturedReportRowsCount` | Zachytené riadky zostavy: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Poznatky: pre túto zostavu sa nezachytili žiadne samostatné výsledky poznatkov. |
| `Core.Analysis.CapturedItems` | Zachytené položky |
| `Core.Analysis.Item` | Položka |
| `Core.Analysis.DisplayedLocation` | Zobrazené umiestnenie |
| `Core.Analysis.MissingStates` | Chýbajúce stavy |
| `Core.Analysis.Caveats` | Výhrady |
| `Core.Analysis.ItemNumber` | Položka {number} |
| `Core.Analysis.NotCounted` | Nepočíta sa |
| `Core.Analysis.NotMeasured` | Nemeria sa |
| `Core.Analysis.NamespaceIncomplete` | Neúplný priestor názvov |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Zostávajú nezmerané údaje; známe hodnoty sú medzisúčty. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Zachytená zostava presahuje limity svojho formátu alebo podrobností. Vyberte menej riadkov čitateľnej zostavy alebo úplný export do formátu CSV. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Tento súbor CAB je jednou časťou sady súborov CAB. FileCat číta celú sadu, ale jej časti nemení. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Maximálny počet súborov v súbore CAB je {limit}. Po tejto zmene by ich počet bol {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | Počet súborov v archíve „{name}“, ktoré prešli testom: {passed} z {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#few` | Počet súborov v archíve „{name}“, ktoré prešli testom: {passed} z {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | Počet súborov v archíve „{name}“, ktoré prešli testom: {passed} z {total}. |
| `Core.Cab.CountMoreLinesNotShown#one` | {count} ďalší riadok nie je zobrazený. |
| `Core.Cab.CountMoreLinesNotShown#few` | {count} ďalšie riadky nie sú zobrazené. |
| `Core.Cab.CountMoreLinesNotShown#other` | {count} ďalších riadkov nie je zobrazených. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Tento súbor CAB je digitálne podpísaný. Pred zmenou súboru potvrďte stratu jeho digitálneho podpisu. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Vypíše, čo zaznamenáva žurnál zmien jednotky, od najnovšieho: každú vytvorenú, zmenenú, premenovanú alebo odstránenú položku, kedy a v ktorom priečinku. {enter} prejde na položku, {view} zobrazí celý záznam. Vyžaduje oprávnenia správcu (NTFS a ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Vyberte jednotku alebo obraz disku: odstránené súbory, ktoré obsahuje, sa otvoria na novej karte, odkiaľ ich možno skopírovať ({copy}) na inú jednotku. |
| `Core.CommandDescriptions.ChooseTarget` | Určuje, kam budú {copy} a {move} kopírovať a presúvať, ak sú zobrazené tri panely alebo viac; to isté urobí položka Nastaviť ako cieľ v hlavičke panela. |
| `Core.CommandDescriptions.Parent` | Prejde o úroveň vyššie do priečinka, ktorý obsahuje tento priečinok (aj {backspace}). |
| `Core.CommandDescriptions.Copy` | Skopíruje označené položky (alebo položku pod kurzorom) do priečinka cieľového panela alebo na miesto, ktoré vyberiete. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Presunie označené položky (alebo položku pod kurzorom) do Koša; {permanent} ich natrvalo odstráni. |
| `Core.CommandDescriptions.Delete[trash]` | Presunie označené položky (alebo položku pod kurzorom) do Koša; {permanent} ich natrvalo odstráni. |
| `Core.CommandDescriptions.HiddenData` | Vypíše názvy, kategórie a dostupné dĺžky doplnkových údajov. {view} prečíta vybratú hodnotu, {copy} exportuje povolený výber a {delete} požiada o odstránenie. Súpis rozšírených atribútov v systéme Windows vyžaduje výslovné schválenie. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Zobrazí alebo skryje tlačidlá nad každým panelom, ktoré jedným kliknutím otvoria jednotku, Tento počítač, špeciálny priečinok, záložku alebo uložený server: všetko, čo ponúkajú {locationMenuSource} a {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Prezrite si príkazy a ich aktuálne klávesy; ak chcete priradiť kláves, stlačte na vybratom riadku {f2}. |
| `Core.CommandDescriptions.CountFolderSizes` | Na pozadí spočíta veľkosti označených priečinkov (alebo priečinka pod kurzorom); stavový riadok ich sčíta. {esc} počítanie zastaví. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Zobraziť |
| `Core.CommandKeyBar.ViewAlternate` | Hex |
| `Core.CommandKeyBar.Edit` | Upraviť |
| `Core.CommandKeyBar.EditNew` | Nový súbor |
| `Core.CommandKeyBar.Copy` | Kopírovať |
| `Core.CommandKeyBar.Move` | Presunúť |
| `Core.CommandKeyBar.MakeDirectory` | Priečinok |
| `Core.CommandKeyBar.Delete` | Odstrániť |
| `Core.CommandKeyBar.DeletePermanent` | Odstrániť! |
| `Core.CommandKeyBar.Exit` | Ukončiť |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | admin;správca;administrátor;zvýšenie oprávnení;zvýšiť oprávnenia;UAC;spustiť ako;spustiť ako správca |
| `Core.CommandKeywords.FindDeleted` | obnoviť;obnovenie;obnoviť odstránené;stratené súbory;odstránené súbory;zmazané súbory;vymazané súbory;nájsť odstránené súbory;obraz disku;prehľadať jednotku;undelete;recovery |
| `Core.CommandKeywords.Settings` | možnosti;predvoľby;konfigurácia;konfigurovať;nastaviť;stĺpce;options;preferences;setup |
| `Core.CommandKeywords.Pack` | zip;cab;komprimovať;skomprimovať;zabaliť;vytvoriť archív;archivovať;compress |
| `Core.CommandKeywords.Delete` | odobrať;zmazať;vymazať;kôš;do koša;delete;remove |
| `Core.CommandKeywords.DeletePermanent` | natrvalo odobrať;natrvalo zmazať;natrvalo vymazať;trvalo odstrániť;zničiť;bez koša;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Zobraziť |
| `Core.CommandTitles.ViewAlternate` | Zobraziť hexadecimálne / alternatívny zobrazovač |
| `Core.CommandTitles.Edit` | Upraviť |
| `Core.CommandTitles.EditNew` | Upraviť nový súbor… |
| `Core.CommandTitles.Copy` | Kopírovať… |
| `Core.CommandTitles.Duplicate` | Duplikovať tu… |
| `Core.CommandTitles.Move` | Presunúť / premenovať… |
| `Core.CommandTitles.Rename` | Premenovať na mieste |
| `Core.CommandTitles.MakeDirectory` | Vytvoriť priečinok… |
| `Core.CommandTitles.Delete` | Odstrániť… |
| `Core.CommandTitles.DeletePermanent` | Natrvalo odstrániť… |
| `Core.CommandTitles.Open` | Otvoriť |
| `Core.CommandTitles.Properties` | Vlastnosti |
| `Core.CommandTitles.PermissionsOwnership` | Povolenia a vlastníctvo… |
| `Core.CommandTitles.HiddenData[windows]` | Prúdy a atribúty |
| `Core.CommandTitles.HiddenData[macOS]` | Rozšírené atribúty a vetva prostriedkov |
| `Core.CommandTitles.HiddenData[linux]` | Rozšírené atribúty |
| `Core.CommandTitles.FileRecord` | Podrobnosti súborového systému… |
| `Core.CommandTitles.Reveal[windows]` | Zobraziť v Prieskumníkovi |
| `Core.CommandTitles.Reveal[macOS]` | Zobraziť v správcovi súborov |
| `Core.CommandTitles.Reveal[linux]` | Zobraziť v správcovi súborov |
| `Core.CommandTitles.Checksum` | Vypočítať kontrolné súčty… |
| `Core.CommandTitles.Pack` | Zbaliť do archívu… |
| `Core.CommandTitles.Unpack` | Rozbaliť… |
| `Core.CommandTitles.TestArchive` | Otestovať integritu archívu |
| `Core.CommandTitles.Undo` | Vrátiť späť poslednú operáciu… |
| `Core.CommandTitles.StorageAttributes` | Kompresia NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Zálohovať kľúč EFS… |
| `Core.CommandTitles.BulkRename` | Hromadne premenovať… |
| `Core.CommandTitles.RemoveFromSet` | Odobrať zo sady (položky sa zachovajú) |
| `Core.CommandTitles.DiskSpace` | Využitie disku… |
| `Core.CommandTitles.FindDeleted` | Obnoviť odstránené súbory… |
| `Core.CommandTitles.OpenAdministratorWindow` | Otvoriť FileCat ako správca… |
| `Core.CommandTitles.Exit` | Ukončiť |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} upozornenie |
| `Core.Counts.CountWarnings#few` | {count} upozornenia |
| `Core.Counts.CountWarnings#other` | {count} upozornení |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Obrázok |
| `Core.Inspect.Format` | Formát |
| `Core.Inspect.Dimensions` | Rozmery |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} px |
| `Core.Inspect.Pixels` | Pixely |
| `Core.Inspect.CountPixels#one` | {count} pixel |
| `Core.Inspect.CountPixels#few` | {count} pixely |
| `Core.Inspect.CountPixels#other` | {count} pixelov |
| `Core.Inspect.ValueMegapixels` | {value} Mpx |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Rozmery sa nepodarilo prečítať z hlavičky. |
| `Core.Inspect.Color` | Farba |
| `Core.Inspect.Grayscale` | odtiene sivej |
| `Core.Inspect.GrayscaleWithAlpha` | odtiene sivej s kanálom alfa |
| `Core.Inspect.RGBWithAlpha` | RGB s kanálom alfa |
| `Core.Inspect.Interlaced` | Prekladanie |
| `Core.Inspect.YesAdam7` | áno (Adam7) |
| `Core.Inspect.No` | nie |
| `Core.Inspect.Animation` | Animácia |
| `Core.Inspect.CountFramesAPNG#one` | {count} snímka (APNG) |
| `Core.Inspect.CountFramesAPNG#few` | {count} snímky (APNG) |
| `Core.Inspect.CountFramesAPNG#other` | {count} snímok (APNG) |
| `Core.Inspect.ColorProfile` | Farebný profil |
| `Core.Inspect.EmbeddedICCProfileName` | vložený profil ICC „{name}“ |
| `Core.Inspect.EmbeddedICCProfile` | vložený profil ICC |
| `Core.Inspect.Resolution` | Rozlíšenie |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Kódovanie |
| `Core.Inspect.Baseline` | základné |
| `Core.Inspect.Lossless` | bezstratové |
| `Core.Inspect.Orientation` | Orientácia |
| `Core.Inspect.Normal` | normálna |
| `Core.Inspect.MirroredHorizontally` | vodorovne zrkadlená |
| `Core.Inspect.Rotated90Clockwise` | otočená o 90° v smere hodinových ručičiek |
| `Core.Inspect.EXIFBlockCouldNotRead` | Blok EXIF sa nepodarilo prečítať. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Kopírovanie položky „{name}“ do priečinka {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Kopírovanie {count} položky do priečinka {destination} |
| `Core.JobTitles.CopyCountItemsDestination#few` | Kopírovanie {count} položiek do priečinka {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | Kopírovanie {count} položiek do priečinka {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Presun položky „{name}“ do Koša |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Presun položky „{name}“ do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Presun {count} položky do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#few` | Presun {count} položiek do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | Presun {count} položiek do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Presun {count} položky do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#few` | Presun {count} položiek do Koša |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | Presun {count} položiek do Koša |
| `Core.JobTitles.DeleteNamePermanently` | Trvalé odstránenie položky „{name}“ |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Trvalé odstránenie {count} položky |
| `Core.JobTitles.DeleteCountItemsPermanently#few` | Trvalé odstránenie {count} položiek |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | Trvalé odstránenie {count} položiek |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Položku používa iný program alebo okno (napríklad otvorený zobrazovač alebo editor, prípadne antivírusová kontrola). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Prístup bol odmietnutý. Ak je cieľom chránený priečinok, aplikáciu FileCat možno blokuje funkcia Riadený prístup k priečinkom systému Windows. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Poskytovateľ cloudového úložiska (napríklad OneDrive) je nedostupný, takže tento súbor dostupný iba online sa nedá prečítať. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Súbor je šifrovaný (EFS) a cieľ ho nedokáže zachovať šifrovaný. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Neodstránené: toto umiestnenie nemá Kôš (zdieľané sieťové priečinky a väčšina vymeniteľných jednotiek). Nič sa nezmenilo. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Neodstránené: toto umiestnenie nemá použiteľný Kôš (niektoré sieťové a vymeniteľné umiestnenia ho nemajú). Nič sa nezmenilo. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Položka „{path}“ bola obnovená z Koša. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Položka „{path}“ bola obnovená z Koša. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Položka bola presunutá do Koša, ale jej miesto v ňom je neznáme. Skontrolujte ju v Koši. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Položka bola presunutá do Koša, ale jej miesto v ňom je neznáme. Skontrolujte ju v Koši. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} a {b} |
| `Core.Lists.ListAndEnd` | {a} a {b} |
| `Core.Lists.AndCountMore#one` | a ešte {count} |
| `Core.Lists.AndCountMore#few` | a ešte {count} |
| `Core.Lists.AndCountMore#other` | a ešte {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Plánuje sa |
| `Core.Names.JobStateName[queued]` | Vo fronte |
| `Core.Names.JobStateName[running]` | Vykonáva sa |
| `Core.Names.JobStateName[awaitingDecision]` | Čaká na vaše rozhodnutie |
| `Core.Names.JobStateName[pausing]` | Pozastavuje sa |
| `Core.Names.JobStateName[paused]` | Pozastavené |
| `Core.Names.JobStateName[stopping]` | Zastavuje sa |
| `Core.Names.JobStateName[canceled]` | Zrušené |
| `Core.Names.JobStateName[interrupted]` | Prerušené |
| `Core.Names.JobStateName[reconciliation]` | Zosúlaďuje sa |
| `Core.Names.JobStateName[completed]` | Dokončené |
| `Core.Names.JobStateName[completedWithIssues]` | Dokončené s problémami |
| `Core.Names.JobStateName[failed]` | Zlyhalo |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} kB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | {count} bajt |
| `Core.Units.Bytes#few` | {count} bajty |
| `Core.Units.Bytes#other` | {count} bajtov |
| `Core.Units.UnknownSize` | neznáma veľkosť |
| `Core.Units.RateBelowOne` | \<1 B/s |
| `Core.Units.RateBytes` | {value} B/s |
| `Core.Units.Rate` | {size}/s |
| `Core.Units.DurationMinS` | {m} min {s} s |
| `Core.Units.DurationHMin` | {h} h {m} min |
| `Core.Units.Seconds#one` | {count} sekunda |
| `Core.Units.Seconds#few` | {count} sekundy |
| `Core.Units.Seconds#other` | {count} sekúnd |
| `Core.Units.TimeAFewSeconds` | niekoľko sekúnd |
| `Core.Units.TimeAbout` | približne {duration} |
| `Core.Units.TimeRangeMin` | {low} – {high} min |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – okno správcu |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | Aplikácii FileCat sa nepodarilo obmedziť, odkiaľ jej spúšťač okna správcu načítava kód. Nič sa nespustilo. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Spúšťaču okna správcu aplikácie FileCat sa nepodarilo nájsť vlastný priečinok. Nič sa nespustilo. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Spúšťaču okna správcu aplikácie FileCat sa nepodarilo odobrať nastavenia modulu runtime .NET zo svojho prostredia. Nič sa nespustilo. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | Aplikácii FileCat sa nepodarilo spustiť súbor {path} ako správca (chyba systému Windows {code}). Ak súbor chýba, znova nainštalujte aplikáciu FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Spúšťaču okna správcu aplikácie FileCat sa nepodarilo spustiť FileCat. Nič sa nespustilo. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Vytvoriť odkaz na pracovnej ploche |
| `Setup.Desktop.Shortcuts` | Odkazy: |
| `Setup.Desktop.StartFileCat` | Spustiť FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Inštalátor aplikácie FileCat pre ARM64 vyžaduje systém Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Inštalátor aplikácie FileCat vyžaduje systém Windows 10 verzie 1607 alebo novšej, prípadne systém Windows Server 2016 alebo novší. |
| `Setup.Desktop.ClosingFileCat` | Zatvára sa aplikácia FileCat… |
| `Setup.Desktop.FileCatStillRunning` | Aplikácia FileCat je stále spustená |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Možno sa pýta na prebiehajúce operácie alebo neuložené zmeny. Odpovedzte na otázku v aplikácii FileCat a potom vyberte tlačidlo Skontrolovať znova. |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Tlačidlo Ukončiť FileCat okamžite zastaví operácie prebiehajúce v tejto aplikácii a neuložené zmeny sa stratia. |
| `Setup.Desktop.CheckAgain` | Skontrolovať znova |
| `Setup.Desktop.EndFileCat` | Ukončiť FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Pridať filecat-tui do premennej {variable} pre nové terminály |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Vyberte lokálny inštalačný priečinok bez prepojení a spojovacích bodov. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Zatvorte nainštalovanú aplikáciu FileCat Terminal aj jej pomocný proces pre archívy a potom skúste znova spustiť inštalátor. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Správca súborov |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Viacpanelový správca súborov so vstavanými zobrazovačmi a obnovením odstránených súborov |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Upraviť/skontrolovať zápis   {f4} Editor   {f5} Uložiť kópiu   {f8} Zahodiť   {esc} Ponechať úpravu` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Kontrola  {f4} Editor  {f5} Kópia  {f8} Zahodiť  {esc} Nechať` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Odomknúť   {backspace} Mazať   {ctrlU} Vymazať   {esc} Ponechať úpravu` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Odomknúť  {backspace} Mazať  {ctrlU} Vymazať  {esc} Nechať` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Zbaliť  {f2} Formát  {f3} Cesty  {pgUp}/{pgDn} Detail  {ctrlU} Vymazať  {esc} Zrušiť` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Zbaliť  {f2} Formát  {f3} Cesty  {esc} Zrušiť` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Skryté označenia   {pgUp}/{pgDn} Výber   Napíšte {word}, potom {enter}   {esc} Ponechať archív bez zmeny` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Skryté označenia   Napíšte {word}, potom {enter}   {esc} Ponechať archív bez zmeny` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Skryté  Napíšte {word}, potom {enter}  {esc} Nechať` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Použiť filter   {up}/{down} História   {ctrlU} Vymazať text   {esc} Zrušiť` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Použiť  {up}/{down} História  {ctrlU} Vymazať  {esc} Zrušiť` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Zostať tu   {ctrlU} Vymazať   {esc} Späť na pôvodné miesto` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Zostať  {ctrlU} Vymazať  {esc} Späť` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Otvoriť  {backspace} Nahor  {f3} Zobraziť  {tab} Panel  {f1} Pomocník  {f10} Ukončiť` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Otvoriť  {backspace} Nahor  {f3} Zobraziť  {tab} Panel  {f10} Ukončiť` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Otvoriť  {backspace} Nahor  {f3} Zobraziť  {f10} Ukončiť` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Otvoriť  {backspace} Nahor  {f10} Ukončiť` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Sekcie  {up}/{down} Riadky  {pgUp}/{pgDn} Strany  {slash} Nájsť  {question} Dozadu  {n}/{shiftN} Zhody  {k} Klávesy  {t} Motív  {esc} Späť` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Sekcie  {pgUp}/{pgDn} Strany  {slash}{question} Nájsť  {n}/{shiftN}  {k} Klávesy  {t} Motív  {esc} Späť` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Sekcie  {slash}{question} Nájsť  {k} Klávesy  {t} Motív  {esc} Späť` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Sekcie  {slash}{question} Nájsť  {k} Klávesy  {esc} Späť` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Posun  {home}/{end}  {slash} Nájsť  {n}/{shiftN} Zhody  {colon} Prejsť na` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Nájsť  {n}/{shiftN} Zhody  {colon} Prejsť na` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Nájsť  {n}/{shiftN} Zhody  {colon} Prejsť` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Nájsť  {n}/{shiftN} Zhody` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Nájsť` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Operácia  {c} Kontrola presného vyčistenia archívu  {pgUp}/{pgDn} Záznamy  {esc} Späť` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Operácia  {c} Kontrola vyčistenia  {pgUp}/{pgDn} Záznamy  {esc} Späť` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Operácia  {c} Vyčistenie  {pgUp}/{pgDn} Záznamy  {esc} Späť` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Operácia  {up}/{down} Zdroj  {r} Preskúmať aktuálny stav  {pgUp}/{pgDn} Podrobnosti  {esc} Späť` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Operácia  {up}/{down} Zdroj  {r} Preskúmať  {pgUp}/{pgDn} Podrobnosti  {esc} Späť` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Operácia  {up}/{down} Zdroj  {r} Preskúmať  {esc} Späť` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Napíšte {word}, potom {enter}   {pgUp}/{pgDn} Posun   {esc} Ponechať` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Napíšte {word}, potom {enter}   {esc} Ponechať` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | Príkaz filecat-tui vyžaduje interaktívny terminál. Pri pripojení cez SSH prideľte PTY príkazom {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: premenná {variable} nie je nastavená na použiteľný typ terminálu; nastavte ju pre svoj terminál (napríklad {example}) a spustite program znova. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: voľba {elevated} spúšťa program s predvolenými nastaveniami a odmieta voľby {profile}, {data}, {choosedir} a {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: iná relácia aplikácie FileCat mení súbory pre toto konto; čaká sa, maximálny čas čakania: {wait} ({ctrlC} čakanie zruší). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | V paneloch {f1} vypíše všetky klávesy a {f10} ukončí program. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Prejsť  1-9 Prejsť  {a} Pridať tento priečinok  {d} Odobrať  {esc} Späť` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Prejsť  {a} Pridať  {d} Odobrať  {esc} Späť` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Vytvoriť v zariadení   {ctrlU} Vymazať   {esc} Zrušiť` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Vytvoriť   {esc} Zrušiť` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Natrvalo odstrániť  {f3} Celá cesta  {esc} Zrušiť` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Odstrániť  {f3} Cesta  {esc} Zrušiť` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | TRVALÉ ODSTRÁNENIE |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | PRESUN DO KOŠA |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | PRESUN DO KOŠA |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Na trvalé odstránenie napíšte {word} a potom stlačte {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Odstráni sa presne to, čo bolo skontrolované; kópia sa neponechá. Odstránia sa samotné prepojenia, nikdy ich ciele. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Bez kópie. Odstránia sa samotné prepojenia, nie ich ciele. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Položka sa presunie do Koša vo svojom súborovom systéme. Nič sa neodstráni. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Položka sa presunie do Koša; nič sa neodstráni. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Položka sa presunie do Koša vo svojom súborovom systéme. Nič sa neodstráni. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Položka sa presunie do Koša; nič sa neodstráni. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Zatiaľ sa vnútri spočítala {count} položka; číta sa |
| `Terminal.Operations.CountedCountItemsInsideSoFar#few` | Zatiaľ sa vnútri spočítali {count} položky; číta sa |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | Zatiaľ sa vnútri spočítalo {count} položiek; číta sa |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Priečinok alebo výber sa od tejto kontroly zmenil: {esc}, potom {review} spustí kontrolu znova. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Natrvalo odstrániť   {f4} Skryté označenia   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušiť` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Natrvalo odstrániť  {f4} Skryté označenia  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Natrvalo odstrániť  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Odstrániť  {f4} Skryté  {up}/{down} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Presunúť do Koša   {f4} Skryté označenia   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Presunúť do Koša  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} Do Koša  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} Do Koša  {f4} Skryté  {up}/{down} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Presunúť do Koša   {f4} Skryté označenia   {up}/{down} {pgUp}/{pgDn} Posun   {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Presunúť do Koša  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} Do Koša  {f4} Skryté  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} Do Koša  {f4} Skryté  {up}/{down} Posun  {esc} Zrušiť` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Premenovať  {up}/{down}/{tab} Pole  {space} Prepnúť  {esc} Zrušiť` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Premenovať  {tab} Pole  {space} Prepnúť  {esc} Zrušiť` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Premenovať  {tab} Pole  {esc} Zrušiť` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Všetky druhy alebo SHA-256  {up}/{down} Vybrať  {f5} Kopírovať hash  {ctrlU} Vymazať  {esc} Späť` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Hodnoty hash  {up}/{down} Vybrať  {f5} Kopírovať hash  {ctrlU} Vymazať  {esc} Späť` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Hodnoty hash  {up}/{down} Vybrať  {f5} Kopírovať  {esc} Späť` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Hodnoty hash  {f5} Kopírovať  {esc} Späť` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Vytvoriť  {f2} Druh  {f3} Relatívne  {pgUp}/{pgDn} Zoznam  {esc} Zrušiť` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Vytvoriť  {f2} Druh  {f3} Relatívne  {esc} Zrušiť` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Vytvoriť  {f2} Druh  {esc} Zrušiť` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Znova načítať   {up}/{down} & {pgUp}/{pgDn} Posun   {esc} Vlastnosti` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Znova  {up}/{down} {pgUp}/{pgDn} Posun  {esc} Vlastnosti` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Znova  {up}/{down} Posun  {esc} Vlastnosti` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Vybrať  {enter} Preskúmať  {r} Znova hľadať  {esc} Panely` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Vybrať  {enter} Preskúmať  {r} Znova hľadať  {esc} Panely` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Táto akcia sa nedá vrátiť späť: napíšte {word} a potom stlačte {enter}. |
| `Terminal.Session.TypeWord` | Napíšte {word} \> |
| `Terminal.Session.Delete` | odstrániť |
| `Terminal.Session.Replace` | nahradiť |
| `Terminal.Session.Discard` | zahodiť |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Písaním filtrovať   {enter} Spustiť vybratý   {up}/{down} Vybrať   {pgUp}/{pgDn} Posun   {esc} Panely` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Spustiť  {up}/{down} Vybrať  {pgUp}/{pgDn} Posun  {esc} Panely` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Spustiť  {up}/{down} Vybrať  {esc} Panely` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Ukážka  {enter} Ponechať a uložiť  {esc} Zrušiť` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Ukážka  {enter} Uložiť  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Doplnkové údaje   {m} Režim   {l} Zoznamy ACL   {r} Znova načítať   {up}/{down} Posun   {esc} Panely` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Doplnkové  {m} Režim  {l} ACL  {r} Znova  {up}/{down} Posun  {esc} Panely` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Úsek  {pgUp}/{pgDn} Riadky  {tab} Text/Hex  {p} Cesty  {esc} Späť` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Úsek  {pgUp}/{pgDn} Riadky  {tab} Text/Hex  {p} Cesty  {esc} Späť` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Úsek  {pgUp}/{pgDn} Riadky  {tab} Režim  {p} Cesty  {esc} Späť` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Úsek  {tab} Režim  {p} Cesty  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Režim  {c} Tabulátory  {p} Cesty  {esc} Späť` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Režim  {p} Cesty  {esc} Späť` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Režim  {p} Cesty  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Dokončiť uloženie  {b} Obnoviť bajty  {esc} Odísť a ponechať žurnál` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Dokončiť  {b} Obnoviť  {esc} Odísť, žurnál zostane` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Šípky/HJKL Pohyb  {pgUp}/{pgDn} Strana  {g} Prejsť  {e} Upraviť  {u} Vrátiť späť  {y} Znova` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Šípky Pohyb  {pgUp}/{pgDn} Strana  {g} Prejsť  {e} Upraviť  {u} Vrátiť späť  {y} Znova` |

### 9. Ukrainian (uk)

Plural categories of the language: `#one`, `#few`, `#many`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} файл |
| `App.Counts.CountFiles#few` | {count} файли |
| `App.Counts.CountFiles#many` | {count} файлів |
| `App.Counts.CountFolders#one` | {count} папка |
| `App.Counts.CountFolders#few` | {count} папки |
| `App.Counts.CountFolders#many` | {count} папок |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Файли |
| `App.Find.Find` | \_Знайти |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Файл |
| `App.MainMenuModel.Mark` | \_Позначення |
| `App.MainMenuModel.Navigate` | \_Навігація |
| `App.MainMenuModel.Commands` | \_Команди |
| `App.MainMenuModel.Panels` | Пане\_лі |
| `App.MainMenuModel.View` | \_Вигляд |
| `App.MainMenuModel.Tools` | \_Інструменти |
| `App.MainMenuModel.Help` | \_Довідка |
| `App.MainMenuModel.Archives` | \_Архіви |
| `App.MainMenuModel.Inspect` | \_Дослідження |
| `App.MainMenuModel.WorkingSets` | Ро\_бочі набори |
| `App.MainMenuModel.Registry` | \_Реєстр |
| `App.MainMenuModel.Arrange` | \_Упорядкування |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | До панелі {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | До панелі {number}: {path} |
| `App.MainWindow.CurrentDestination` | Поточне місце призначення. |
| `App.MainWindow.BackHistory` | Історія переходів назад |
| `App.MainWindow.ForwardHistory` | Історія переходів уперед |
| `App.MainWindow.FocusReturnedItem` | Фокус повернуто: {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Зупиняє операцію на наступному безпечному кроці; виконані кроки зберігаються |
| `App.OperationCenter.Preparing[preparing]` | Підготовка |
| `App.OperationCenter.Preparing[readingArchive]` | Читання архіву |
| `App.OperationCenter.Preparing[rebuilding]` | Перебудова |
| `App.OperationCenter.Preparing[checking]` | Перевірка |
| `App.OperationCenter.Preparing[saving]` | Збереження |
| `App.OperationCenter.Preparing[finishingSafely]` | Безпечне завершення |
| `App.OperationCenter.DoneTotalItems#one` | {done} з {total} елемента |
| `App.OperationCenter.DoneTotalItems#few` | {done} з {total} елементів |
| `App.OperationCenter.DoneTotalItems#many` | {done} з {total} елементів |
| `App.OperationCenter.EstimatingTimeLeft` | оцінювання часу, що залишився… |
| `App.OperationCenter.CountNotProcessed#one` | {count} не оброблено |
| `App.OperationCenter.CountNotProcessed#few` | {count} не оброблено |
| `App.OperationCenter.CountNotProcessed#many` | {count} не оброблено |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Переміщення до Кошика |
| `App.OperationCenter.MovingRecycleBin[trash]` | Переміщення до Смітника |
| `App.OperationCenter.VerifyingPercent` | перевірка, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Стан відновлення стає доступним, коли починається дія. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Стан дії відновлення недоступний. Перевірте операцію та журнал операцій. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | {count} нова проблема; усього {total}. Остання: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#few` | {count} нові проблеми; усього {total}. Остання: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} нових проблем; усього {total}. Остання: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Останні відомості перевищують обмеження зберігання; дивіться кількість проблем. |
| `App.OperationCenter.IssueDetailsUnavailable` | Відомості про проблему недоступні. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Копіювання |
| `App.OperationDialogs.Copy[move]` | Переміщення |
| `App.OperationDialogs.Copy2[copy]` | Копіювати |
| `App.OperationDialogs.Copy2[move]` | Перемістити |
| `App.OperationDialogs.CopyNameSize[copy]` | Копіювати файл «{name}» ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Перемістити файл «{name}» ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Копіювати {count} елемент |
| `App.OperationDialogs.CopyCountItems[copy]#few` | Копіювати {count} елементи |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Копіювати {count} елементів |
| `App.OperationDialogs.CopyCountItems[move]#one` | Перемістити {count} елемент |
| `App.OperationDialogs.CopyCountItems[move]#few` | Перемістити {count} елементи |
| `App.OperationDialogs.CopyCountItems[move]#many` | Перемістити {count} елементів |
| `App.OperationDialogs.To` | Куди: |
| `App.OperationDialogs.PanelNumber` | Куди (панель {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Панелі призначення немає. Введіть папку, до якої слід скопіювати. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Панелі призначення немає. Введіть папку, до якої слід перемістити. |
| `App.OperationDialogs.EnterDestinationFolder` | Введіть папку призначення. |
| `App.OperationDialogs.Destination` | Місце призначення |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Цей CAB-файл має цифровий підпис. Зміна вилучає його підпис; перш ніж перебудувати CAB-файл, операція попросить це підтвердити. |
| `App.OperationDialogs.AskEachTime` | Запитувати щоразу |
| `App.OperationDialogs.SkipExisting` | Пропустити наявні |
| `App.OperationDialogs.Replace` | Замінити |
| `App.OperationDialogs.ReplaceIfNewer` | Замінити, якщо новіший |
| `App.OperationDialogs.KeepBothRenameCopy` | Зберегти обидва: перейменувати копію |
| `App.OperationDialogs.SizeMetadataFast` | Розмір і метадані (швидко) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | усі файли (маска, наприклад \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | без обмеження |
| `App.OperationDialogs.IfItemAlreadyExists` | Якщо елемент уже існує: |
| `App.OperationDialogs.Verification` | Перевірка: |
| `App.OperationDialogs.SpeedLimitMBS` | Обмеження швидкості (МБ/с): |
| `App.OperationDialogs.Options` | Параметри |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Включити {count} позначений елемент, прихований фільтром |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#few` | Включити {count} позначені елементи, приховані фільтром |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Включити {count} позначених елементів, прихованих фільтром |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} запускає відразу · «Поставити в чергу» чекає на інші операції на тому самому диску · після запуску місце призначення змінити не можна |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Інша програма може змінити цей віддалений файл після остаточної перевірки, яку виконує FileCat. Якщо вибрати «Замінити», цю новішу зміну може бути втрачено. Щоб зберегти файл у місці призначення, виберіть «Зберегти обидва: перейменувати копію». |
| `App.OperationDialogs.Cancel` | Скасувати |
| `App.OperationDialogs.Queue` | Поставити в чергу |
| `App.OperationDialogs.CheckingDestination` | Перевірка місця призначення… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Остаточно видалити елемент «{name}»? Цю дію не можна скасувати. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Перемістити елемент «{name}» до Кошика? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Перемістити елемент «{name}» до Смітника? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Це оригінальні елементи у своїх розташуваннях, а не просто записи набору результатів. Щоб лише вилучити їх із набору, скористайтеся командою «Вилучити з набору результатів». |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Також видалити {count} позначений елемент, зараз прихований фільтром |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#few` | Також видалити {count} позначені елементи, зараз приховані фільтром |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Також видалити {count} позначених елементів, зараз прихованих фільтром |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | {count} елемент не можна перемістити до Кошика: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#few` | {count} елементи не можна перемістити до Кошика: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | {count} елементів не можна перемістити до Кошика: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | {count} елемент не можна перемістити до Смітника: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#few` | {count} елементи не можна перемістити до Смітника: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | {count} елементів не можна перемістити до Смітника: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Залишити ці елементи недоторканими |
| `App.OperationDialogs.DeletePermanently` | Остаточне видалення |
| `App.OperationDialogs.DeletePermanently2` | Остаточно видалити |
| `App.OperationDialogs.Delete` | Видалити |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Елемент «{name}» уже існує в папці {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Наявний елемент буде збережено в цій папці під іменем «{name}». |
| `App.OperationDialogs.Replace2` | Замінити |
| `App.OperationDialogs.ShowSpeedHistory` | Показати історію швидкості |
| `App.OperationDialogs.HideSpeedHistory` | Приховати історію швидкості |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Вибране не можна видалити з можливістю відновлення. |
| `App.Operations.TheseItemsCannotRecycled#few` | Ці елементи не можна видалити з можливістю відновлення. |
| `App.Operations.TheseItemsCannotRecycled#many` | Ці елементи не можна видалити з можливістю відновлення. |
| `App.Operations.DeleteSummaryPermanently` | Остаточно видалити: {summary}? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Диск {device} не відповідає. Інші диски працюють далі; його операції продовжаться, коли він знову відповість. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} позначений елемент, прихований у цій панелі, не включено. Щоб включити приховане, очистьте швидкий пошук. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#few` | {count} позначені елементи, приховані в цій панелі, не включено. Щоб включити їх, очистьте швидкий пошук. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | {count} позначених елементів, прихованих у цій панелі, не включено. Щоб включити їх, очистьте швидкий пошук. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | З набору результатів вилучено {count} елемент. Нічого не видалено. |
| `App.Operations.RemovedCountItemsFromResultSet#few` | З набору результатів вилучено {count} елементи. Нічого не видалено. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | З набору результатів вилучено {count} елементів. Нічого не видалено. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | До буфера обміну скопійовано {count} шлях UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#few` | До буфера обміну скопійовано {count} шляхи UNC. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | До буфера обміну скопійовано {count} шляхів UNC. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat виконує {count} файлову операцію; вихід із системи перерве цю роботу, а під час наступного запуску FileCat її перевірить. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#few` | FileCat виконує {count} файлові операції; вихід із системи перерве їх, а під час наступного запуску FileCat їх перевірить. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | FileCat виконує {count} файлових операцій; вихід із системи перерве їх, а під час наступного запуску FileCat їх перевірить. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | {count} шістнадцятковий редактор має незбережені зміни. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#few` | {count} шістнадцяткові редактори мають незбережені зміни. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | {count} шістнадцяткових редакторів мають незбережені зміни. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: не вдалося – {summary} ({operations} показує відомості) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Перевірка {count} елемента для Кошика… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#few` | Перевірка {count} елементів для Кошика… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | Перевірка {count} елементів для Кошика… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Перевірка {count} елемента для Смітника… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#few` | Перевірка {count} елементів для Смітника… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | Перевірка {count} елементів для Смітника… |
| `App.Operations.DriveLetter` | Диск {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | залишилося {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Звіт FileCat про дисковий простір |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Зафіксоване відфільтроване подання |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Зафіксовані вибрані рядки |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Увесь невідфільтрований результат |
| `Core.Analysis.CapturedScope` | Зафіксована область |
| `Core.Analysis.ObservedUTC` | Час спостереження (UTC) |
| `Core.Analysis.MetricMetric` | Показник: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Розмір файлів |
| `Core.Analysis.FileSize[uniqueFileSize]` | Розмір унікальних файлів |
| `Core.Analysis.FileSize[onDisk]` | На диску – заявлено |
| `Core.Analysis.FileSize[files]` | Файли |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Логічні байти на кожен спостережений шлях до файлу; псевдоніми можуть ураховуватися повторно. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Перевірена ідентичність файлу враховується один раз у межах області; неперевірена ідентичність – окремо. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Виділений простір за даними постачальника на сумісних основах; це не монопольний простір і не простір, який гарантовано можна звільнити. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Спостережені шляхи до файлів; невідоме покриття простору імен – окремо. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Обхід завершено відповідно до зафіксованої політики |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | ЧАСТКОВІ СПОСТЕРЕЖЕННЯ – це не повний перелік |
| `Core.Analysis.Freshness` | Актуальність |
| `Core.Analysis.Observed[observed]` | Спостережено |
| `Core.Analysis.Observed[possiblyStale]` | Можливо, застаріло |
| `Core.Analysis.Observed[sourceUnavailable]` | Джерело недоступне |
| `Core.Analysis.Observed[identityMismatch]` | Невідповідність ідентичності |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Імена, локатори та ідентифікатори джерел не наведено. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Конфіденційні показані розташування включено; необроблені ідентичності та імена доступні лише в повному переліку .fcdsa. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Містить спостереження, отримані з підвищеними правами. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Підсумки папок перекриваються: не додавайте батьківські й дочірні рядки. Спільно виділений простір і простір, зарахований в інших місцях, – це не монопольний простір, який можна звільнити. Невідомі вимірювання не дорівнюють нулю. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Зведення описує зафіксовану область джерела; вибрані рядки не підсумовуються. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Показаний текст екрановано, і його може бути скорочено. Звіти містять спостереження, а не засвідчене походження чи дозволи на доступ до записаних джерел. |
| `Core.Analysis.CapturedReportRowsCount` | Зафіксовано рядків звіту: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Аналітика: для цього звіту не зафіксовано окремих результатів аналітики. |
| `Core.Analysis.CapturedItems` | Зафіксовані елементи |
| `Core.Analysis.Item` | Елемент |
| `Core.Analysis.DisplayedLocation` | Показане розташування |
| `Core.Analysis.MissingStates` | Стани відсутності даних |
| `Core.Analysis.Caveats` | Застереження |
| `Core.Analysis.ItemNumber` | Елемент {number} |
| `Core.Analysis.NotCounted` | Не підраховано |
| `Core.Analysis.NotMeasured` | Не виміряно |
| `Core.Analysis.NamespaceIncomplete` | Простір імен неповний |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Залишаються невиміряні дані; відомі значення – це проміжні підсумки. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Зафіксований звіт перевищує обмеження свого формату або рівня деталізації. Виберіть менше рядків для звіту, призначеного для читання, або повний експорт у форматі CSV. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Цей CAB-файл – одна з частин набору CAB-файлів. FileCat читає набір цілком, але не змінює його частин. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | Кількість файлів у CAB-файлі не може перевищувати {limit}. Після цієї зміни їх стало б {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | В архіві «{name}» успішно перевірено {passed} з {total} файлу. |
| `Core.Cab.NameHadPassedTotalFilesPass#few` | В архіві «{name}» успішно перевірено {passed} з {total} файлів. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | В архіві «{name}» успішно перевірено {passed} з {total} файлів. |
| `Core.Cab.CountMoreLinesNotShown#one` | Ще {count} рядок не показано. |
| `Core.Cab.CountMoreLinesNotShown#few` | Ще {count} рядки не показано. |
| `Core.Cab.CountMoreLinesNotShown#many` | Ще {count} рядків не показано. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Цей CAB-файл має цифровий підпис. Підтвердьте втрату цього підпису, перш ніж файл буде змінено. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Перелічує те, що записано в журналі змін диска, починаючи з найновішого: кожен створений, змінений, перейменований або видалений елемент, коли це сталося та в якій папці. {enter} переходить до елемента, {view} показує запис повністю. Потрібні права адміністратора (NTFS і ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Виберіть диск або образ диска: його видалені файли відкриються в новій вкладці, звідки їх можна скопіювати ({copy}) на інший диск. |
| `Core.CommandDescriptions.ChooseTarget` | Визначає, куди {copy} та {move} копіюють і переміщують, якщо панелей три або більше; команда «Установити як ціль» у заголовку панелі робить те саме. |
| `Core.CommandDescriptions.Parent` | Переходить угору до папки, яка містить цю ({backspace} також). |
| `Core.CommandDescriptions.Copy` | Копіює позначені елементи (або елемент під курсором) до папки панелі призначення або до вибраного місця. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Переміщує позначені елементи (або елемент під курсором) до Кошика; {permanent} видаляє остаточно. |
| `Core.CommandDescriptions.Delete[trash]` | Переміщує позначені елементи (або елемент під курсором) до Смітника; {permanent} видаляє остаточно. |
| `Core.CommandDescriptions.HiddenData` | Перелічує імена, категорії та доступні довжини додаткових даних. {view} читає вибране значення, {copy} експортує дозволене виділення, а {delete} подає запит на видалення. Перелік розширених атрибутів Windows потребує явного схвалення. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Показує або приховує кнопки над кожною панеллю, які одним клацанням відкривають диск, «Цей ПК», спеціальну папку, закладку або збережений сервер: усе, що пропонують {locationMenuSource} та {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Перегляньте команди та їхні поточні клавіші; щоб призначити клавішу, натисніть {f2} на вибраному рядку. |
| `Core.CommandDescriptions.CountFolderSizes` | Підраховує розміри позначених папок (або папки під курсором) у фоновому режимі; рядок стану підсумовує їх. {esc} зупиняє підрахунок. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Переглянути |
| `Core.CommandKeyBar.ViewAlternate` | 16-ковий |
| `Core.CommandKeyBar.Edit` | Редагувати |
| `Core.CommandKeyBar.EditNew` | Новий файл |
| `Core.CommandKeyBar.Copy` | Копіювати |
| `Core.CommandKeyBar.Move` | Перемістити |
| `Core.CommandKeyBar.MakeDirectory` | Нова папка |
| `Core.CommandKeyBar.Delete` | Видалити |
| `Core.CommandKeyBar.DeletePermanent` | Видалити! |
| `Core.CommandKeyBar.Exit` | Вихід |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | адмін;адміністратор;підвищення прав;підвищити права;UAC;запуск від імені;запустити як;admin |
| `Core.CommandKeywords.FindDeleted` | відновити;відновлення;відновити видалені;скасувати видалення;втрачені файли;видалені файли;знайти видалені файли;образ диска;сканувати диск;undelete;recover |
| `Core.CommandKeywords.Settings` | налаштування;налаштувати;конфігурація;конфігурувати;стовпці;колонки;settings;options |
| `Core.CommandKeywords.Pack` | zip;cab;стиснути;стискання;створити архів;архівувати;запакувати |
| `Core.CommandKeywords.Delete` | вилучити;стерти;прибрати;кошик;смітник;delete |
| `Core.CommandKeywords.DeletePermanent` | вилучити остаточно;стерти остаточно;видалити назавжди;стерти назавжди;знищити;затерти |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Переглянути |
| `Core.CommandTitles.ViewAlternate` | Переглянути в шістнадцятковому вигляді або в іншому засобі перегляду |
| `Core.CommandTitles.Edit` | Редагувати |
| `Core.CommandTitles.EditNew` | Редагувати новий файл… |
| `Core.CommandTitles.Copy` | Копіювати… |
| `Core.CommandTitles.Duplicate` | Дублювати тут… |
| `Core.CommandTitles.Move` | Перемістити або перейменувати… |
| `Core.CommandTitles.Rename` | Перейменувати на місці |
| `Core.CommandTitles.MakeDirectory` | Створити папку… |
| `Core.CommandTitles.Delete` | Видалити… |
| `Core.CommandTitles.DeletePermanent` | Остаточно видалити… |
| `Core.CommandTitles.Open` | Відкрити |
| `Core.CommandTitles.Properties` | Властивості |
| `Core.CommandTitles.PermissionsOwnership` | Дозволи та власник… |
| `Core.CommandTitles.HiddenData[windows]` | Потоки та атрибути |
| `Core.CommandTitles.HiddenData[macOS]` | Розширені атрибути та гілка ресурсів |
| `Core.CommandTitles.HiddenData[linux]` | Розширені атрибути |
| `Core.CommandTitles.FileRecord` | Відомості файлової системи… |
| `Core.CommandTitles.Reveal[windows]` | Показати у Файловому провіднику |
| `Core.CommandTitles.Reveal[macOS]` | Показати у файловому менеджері |
| `Core.CommandTitles.Reveal[linux]` | Показати у файловому менеджері |
| `Core.CommandTitles.Checksum` | Обчислити контрольні суми… |
| `Core.CommandTitles.Pack` | Запакувати в архів… |
| `Core.CommandTitles.Unpack` | Розпакувати… |
| `Core.CommandTitles.TestArchive` | Перевірити цілісність архіву |
| `Core.CommandTitles.Undo` | Скасувати останню операцію… |
| `Core.CommandTitles.StorageAttributes` | Стискання NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Створити резервну копію ключа EFS… |
| `Core.CommandTitles.BulkRename` | Масово перейменувати… |
| `Core.CommandTitles.RemoveFromSet` | Вилучити з набору (елементи залишаються) |
| `Core.CommandTitles.DiskSpace` | Використання диска… |
| `Core.CommandTitles.FindDeleted` | Відновити видалені файли… |
| `Core.CommandTitles.OpenAdministratorWindow` | Відкрити FileCat від імені адміністратора… |
| `Core.CommandTitles.Exit` | Вихід |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} попередження |
| `Core.Counts.CountWarnings#few` | {count} попередження |
| `Core.Counts.CountWarnings#many` | {count} попереджень |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Зображення |
| `Core.Inspect.Format` | Формат |
| `Core.Inspect.Dimensions` | Розміри |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} пкс |
| `Core.Inspect.Pixels` | Пікселі |
| `Core.Inspect.CountPixels#one` | {count} піксель |
| `Core.Inspect.CountPixels#few` | {count} пікселі |
| `Core.Inspect.CountPixels#many` | {count} пікселів |
| `Core.Inspect.ValueMegapixels` | {value} Мп |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Не вдалося прочитати розміри із заголовка. |
| `Core.Inspect.Color` | Колір |
| `Core.Inspect.Grayscale` | відтінки сірого |
| `Core.Inspect.GrayscaleWithAlpha` | відтінки сірого з альфа-каналом |
| `Core.Inspect.RGBWithAlpha` | RGB з альфа-каналом |
| `Core.Inspect.Interlaced` | Черезрядковість |
| `Core.Inspect.YesAdam7` | так (Adam7) |
| `Core.Inspect.No` | ні |
| `Core.Inspect.Animation` | Анімація |
| `Core.Inspect.CountFramesAPNG#one` | {count} кадр (APNG) |
| `Core.Inspect.CountFramesAPNG#few` | {count} кадри (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} кадрів (APNG) |
| `Core.Inspect.ColorProfile` | Колірний профіль |
| `Core.Inspect.EmbeddedICCProfileName` | вбудований профіль ICC «{name}» |
| `Core.Inspect.EmbeddedICCProfile` | вбудований профіль ICC |
| `Core.Inspect.Resolution` | Роздільна здатність |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Кодування |
| `Core.Inspect.Baseline` | базове |
| `Core.Inspect.Lossless` | без втрат |
| `Core.Inspect.Orientation` | Орієнтація |
| `Core.Inspect.Normal` | звичайна |
| `Core.Inspect.MirroredHorizontally` | віддзеркалено по горизонталі |
| `Core.Inspect.Rotated90Clockwise` | повернуто на 90° за годинниковою стрілкою |
| `Core.Inspect.EXIFBlockCouldNotRead` | Не вдалося прочитати блок EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Копіювати елемент «{name}» до папки {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Копіювати {count} елемент до папки {destination} |
| `Core.JobTitles.CopyCountItemsDestination#few` | Копіювати {count} елементи до папки {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Копіювати {count} елементів до папки {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Перемістити елемент «{name}» до Кошика |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Перемістити елемент «{name}» до Смітника |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Перемістити {count} елемент до Кошика |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#few` | Перемістити {count} елементи до Кошика |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Перемістити {count} елементів до Кошика |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Перемістити {count} елемент до Смітника |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#few` | Перемістити {count} елементи до Смітника |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Перемістити {count} елементів до Смітника |
| `Core.JobTitles.DeleteNamePermanently` | Остаточно видалити елемент «{name}» |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Остаточно видалити {count} елемент |
| `Core.JobTitles.DeleteCountItemsPermanently#few` | Остаточно видалити {count} елементи |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Остаточно видалити {count} елементів |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Елемент використовує інша програма або інше вікно (наприклад, відкритий засіб перегляду чи редактор або антивірусна перевірка). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Відмовлено в доступі. Якщо місце призначення – захищена папка, програму FileCat, можливо, блокує функція Windows «Контрольований доступ до папок». |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Постачальник хмарного сховища (наприклад, OneDrive) недоступний, тому цей файл, доступний лише онлайн, не можна прочитати. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Файл зашифровано (EFS), а місце призначення не може зберегти його зашифрованим. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Не видалено: у цьому розташуванні немає Кошика (спільні мережеві ресурси та більшість знімних дисків). Нічого не змінено. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Не видалено: у цьому розташуванні немає придатного для використання Смітника (у деяких мережевих і знімних розташуваннях його немає). Нічого не змінено. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Елемент «{path}» відновлено з Кошика. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Елемент «{path}» відновлено зі Смітника. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Елемент переміщено до Кошика, але його місце там невідоме. Перевірте його в Кошику. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Елемент переміщено до Смітника, але його місце там невідоме. Перевірте його в Смітнику. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} та {b} |
| `Core.Lists.ListAndEnd` | {a} та {b} |
| `Core.Lists.AndCountMore#one` | та ще {count} |
| `Core.Lists.AndCountMore#few` | та ще {count} |
| `Core.Lists.AndCountMore#many` | та ще {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Планування |
| `Core.Names.JobStateName[queued]` | У черзі |
| `Core.Names.JobStateName[running]` | Виконується |
| `Core.Names.JobStateName[awaitingDecision]` | Очікує рішення |
| `Core.Names.JobStateName[pausing]` | Призупинення |
| `Core.Names.JobStateName[paused]` | Призупинено |
| `Core.Names.JobStateName[stopping]` | Зупинення |
| `Core.Names.JobStateName[canceled]` | Скасовано |
| `Core.Names.JobStateName[interrupted]` | Перервано |
| `Core.Names.JobStateName[reconciliation]` | Звіряння |
| `Core.Names.JobStateName[completed]` | Завершено |
| `Core.Names.JobStateName[completedWithIssues]` | Завершено з проблемами |
| `Core.Names.JobStateName[failed]` | Не вдалося |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} КБ |
| `Core.Units.SizeKiB` | {value} КіБ |
| `Core.Units.Bytes#one` | {count} байт |
| `Core.Units.Bytes#few` | {count} байти |
| `Core.Units.Bytes#many` | {count} байтів |
| `Core.Units.UnknownSize` | невідомий розмір |
| `Core.Units.RateBelowOne` | \<1 Б/с |
| `Core.Units.RateBytes` | {value} Б/с |
| `Core.Units.Rate` | {size}/с |
| `Core.Units.DurationMinS` | {m} хв {s} с |
| `Core.Units.DurationHMin` | {h} год {m} хв |
| `Core.Units.Seconds#one` | {count} секунда |
| `Core.Units.Seconds#few` | {count} секунди |
| `Core.Units.Seconds#many` | {count} секунд |
| `Core.Units.TimeAFewSeconds` | кілька секунд |
| `Core.Units.TimeAbout` | приблизно {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} хв |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – вікно адміністратора |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | Програмі FileCat не вдалося обмежити, звідки її засіб запуску від імені адміністратора завантажує код. Нічого не запущено. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Засобу запуску FileCat від імені адміністратора не вдалося знайти власну папку. Нічого не запущено. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Засобу запуску FileCat від імені адміністратора не вдалося вилучити параметри середовища виконання .NET зі свого середовища. Нічого не запущено. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | Програмі FileCat не вдалося запустити файл {path} від імені адміністратора (помилка Windows {code}). Якщо цього файлу немає, повторно інсталюйте FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Засобу запуску FileCat від імені адміністратора не вдалося запустити FileCat. Нічого не запущено. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Створити ярлик на робочому столі |
| `Setup.Desktop.Shortcuts` | Ярлики: |
| `Setup.Desktop.StartFileCat` | Запустити FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Програма інсталяції FileCat для ARM64 потребує Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Програма інсталяції FileCat потребує Windows 10 версії 1607 чи новішої або Windows Server 2016 чи новішої. |
| `Setup.Desktop.ClosingFileCat` | Закриття FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat досі працює |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Можливо, програма запитує про операції, що виконуються, або про незбережені зміни. Дайте відповідь у FileCat, а потім виберіть «Перевірити ще раз». |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Кнопка «Завершити FileCat» негайно зупиняє операції, які виконує програма, а незбережені зміни втрачаються. |
| `Setup.Desktop.CheckAgain` | Перевірити ще раз |
| `Setup.Desktop.EndFileCat` | Завершити FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Додати filecat-tui до змінної {variable} для нових терміналів |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Виберіть локальну папку для інсталяції, у шляху до якої немає посилань і точок з’єднання. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Закрийте інстальовану програму FileCat Terminal та її обробник архівів, а потім спробуйте ще раз запустити програму інсталяції. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Файловий менеджер |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Багатопанельний файловий менеджер із вбудованими засобами перегляду та відновлення |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Змінити/перевірити запис   {f4} Редактор   {f5} Зберегти копію   {f8} Відхилити   {esc} Лишити зміни` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Перевір.  {f4} Ред.  {f5} Копія  {f8} Відхилити  {esc} Лишити` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Розблокувати   {backspace} Стерти   {ctrlU} Очистити   {esc} Лишити зміни` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Розблок.  {backspace} Стерти  {ctrlU} Очист.  {esc} Лишити` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Запакувати  {f2} Формат  {f3} Шляхи  {pgUp}/{pgDn} Відомості  {ctrlU} Очистити  {esc} Скасувати` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Запакувати  {f2} Формат  {f3} Шляхи  {esc} Скасувати` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Приховані позначки   {pgUp}/{pgDn} Корені   Введіть {word}, потім {enter}   {esc} Не змінювати архів` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Приховані позначки   Введіть {word}, потім {enter}   {esc} Не змінювати архів` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Приховані  Введіть {word}, потім {enter}  {esc} Залишити` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Застосувати фільтр   {up}/{down} Історія   {ctrlU} Очистити текст   {esc} Скасувати` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Застос.  {up}/{down} Історія  {ctrlU} Очистити  {esc} Скасувати` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Залишитися тут   {ctrlU} Очистити   {esc} Назад на попереднє місце` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Залишитися  {ctrlU} Очистити  {esc} Назад` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Відкрити  {backspace} Вгору  {f3} Перегляд  {tab} Панель  {f1} Довідка  {f10} Вихід` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Відкрити  {backspace} Вгору  {f3} Перегляд  {tab} Панель  {f10} Вихід` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Відкрити  {backspace} Вгору  {f3} Перегляд  {f10} Вихід` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Відкрити  {backspace} Вгору  {f10} Вихід` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Розділи  {up}/{down} Рядки  {pgUp}/{pgDn} Сторінки  {slash} Знайти  {question} До початку  {n}/{shiftN} Збіги  {k} Клавіші  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Розділи  {pgUp}/{pgDn} Сторінки  {slash}{question} Знайти  {n}/{shiftN}  {k} Клавіші  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Розділи  {slash}{question} Знайти  {k} Клавіші  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Розділи  {slash}{question} Знайти  {k} Клавіші  {esc} Назад` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Гортати  {home}/{end}  {slash} Знайти  {n}/{shiftN} Збіги  {colon} Перейти до рядка` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Знайти  {n}/{shiftN} Збіги  {colon} Перейти до рядка` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Знайти  {n}/{shiftN} Збіги  {colon} Перейти` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Знайти  {n}/{shiftN} Збіги` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Знайти` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Операція  {c} Перевірити точне очищення архіву  {pgUp}/{pgDn} Докази  {esc} Назад` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Операція  {c} Перевірка очищення  {pgUp}/{pgDn} Докази  {esc} Назад` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Операція  {c} Очищення  {pgUp}/{pgDn} Докази  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Операція  {up}/{down} Джерело  {r} Дослідити поточний стан  {pgUp}/{pgDn} Відомості  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Операція  {up}/{down} Джерело  {r} Дослідити  {pgUp}/{pgDn} Відомості  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Операція  {up}/{down} Джерело  {r} Дослідити  {esc} Назад` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Введіть {word}, потім {enter}   {pgUp}/{pgDn} Гортати   {esc} Залишити` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Введіть {word}, потім {enter}   {esc} Залишити` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | Програмі filecat-tui потрібен інтерактивний термінал. Для SSH виділіть псевдотермінал за допомогою {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: у змінній {variable} не задано придатного типу термінала; задайте її для свого термінала (наприклад, {example}) і запустіть програму знову. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: параметр {elevated} запускає програму з типовими значеннями й відхиляє {profile}, {data}, {choosedir} та {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: інший сеанс FileCat змінює файли цього облікового запису; очікування триватиме не довше ніж {wait} ({ctrlC} – скасувати). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | У панелях {f1} показує всі клавіші, а {f10} завершує роботу. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Перейти  1-9 Перейти  {a} Додати цю папку  {d} Вилучити  {esc} Назад` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Перейти  {a} Додати  {d} Вилучити  {esc} Назад` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Створити на пристрої   {ctrlU} Очистити   {esc} Скасувати` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Створити   {esc} Скасувати` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Остаточно видалити  {f3} Повний шлях  {esc} Скасувати` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Видалити  {f3} Шлях  {esc} Скасувати` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | ОСТАТОЧНЕ ВИДАЛЕННЯ |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | ПЕРЕМІЩЕННЯ ДО КОШИКА |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | ПЕРЕМІЩЕННЯ ДО СМІТНИКА |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Щоб остаточно видалити, введіть {word}, а потім натисніть {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Видаляється саме те, що перевірено; копій не лишається. Посилання видаляються самі, без цілей. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Копій не лишається. Посилання видаляються самі, без цілей. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Елемент потрапить до Кошика у своїй файловій системі. Нічого не видаляється. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Елемент потрапить до Кошика; нічого не видаляється. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Елемент потрапить до Смітника у своїй файловій системі. Нічого не видаляється. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Елемент потрапить до Смітника; нічого не видаляється. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Усередині вже підраховано {count} елемент; триває читання |
| `Terminal.Operations.CountedCountItemsInsideSoFar#few` | Усередині вже підраховано {count} елементи; триває читання |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | Усередині вже підраховано {count} елементів; триває читання |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Папка або виділення змінилися після цієї перевірки: {esc}, а потім {review} запускає перевірку знову. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Остаточно видалити   {f4} Приховані позначки   {up}/{down} {pgUp}/{pgDn} Гортати   {esc} Скасувати` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Остаточно видалити  {f4} Приховані позначки  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Остаточно видалити  {f4} Приховані  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Видалити  {f4} Приховані  {up}/{down} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Перемістити до Кошика   {f4} Приховані позначки   {up}/{down} {pgUp}/{pgDn} Гортати   {esc} Скасувати` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Перемістити до Кошика  {f4} Приховані  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} До Кошика  {f4} Приховані  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} До Кошика  {f4} Приховані  {up}/{down} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Перемістити до Смітника   {f4} Приховані позначки   {up}/{down} {pgUp}/{pgDn} Гортати   {esc} Скасувати` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Перемістити до Смітника  {f4} Приховані  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} До Смітника  {f4} Приховані  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} До Смітника  {f4} Приховані  {up}/{down} Гортати  {esc} Скасувати` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Перейменувати  {up}/{down}/{tab} Поле  {space} Перемкнути  {esc} Скасувати` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Перейменувати  {tab} Поле  {space} Перемкнути  {esc} Скасувати` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Перейменувати  {tab} Поле  {esc} Скасувати` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Усі типи або SHA-256  {up}/{down} Вибрати  {f5} Копіювати геш  {ctrlU} Очистити  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Геші  {up}/{down} Вибрати  {f5} Копіювати геш  {ctrlU} Очистити  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Геші  {up}/{down} Вибрати  {f5} Копіювати  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Геші  {f5} Копіювати  {esc} Назад` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Створити  {f2} Тип  {f3} Відносний шлях  {pgUp}/{pgDn} Список  {esc} Скасувати` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Створити  {f2} Тип  {f3} Відносний шлях  {esc} Скасувати` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Створити  {f2} Тип  {esc} Скасувати` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Перечитати   {up}/{down} & {pgUp}/{pgDn} Гортати   {esc} Властивості` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Знову  {up}/{down} {pgUp}/{pgDn} Гортати  {esc} Властивості` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Знову  {up}/{down} Гортати  {esc} Властивості` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Вибрати  {enter} Дослідити  {r} Пересканувати  {esc} Панелі` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Вибрати  {enter} Дослідити  {r} Пересканувати  {esc} Панелі` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Цю дію не можна скасувати: введіть {word}, а потім натисніть {enter}. |
| `Terminal.Session.TypeWord` | Введіть {word} \> |
| `Terminal.Session.Delete` | видалити |
| `Terminal.Session.Replace` | замінити |
| `Terminal.Session.Discard` | відхилити |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Введення Фільтр   {enter} Виконати вибране   {up}/{down} Вибрати   {pgUp}/{pgDn} Гортати   {esc} Панелі` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Виконати  {up}/{down} Вибрати  {pgUp}/{pgDn} Гортати  {esc} Панелі` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Виконати  {up}/{down} Вибрати  {esc} Панелі` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Попередній перегляд  {enter} Залишити й зберегти  {esc} Скасувати` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Перегляд  {enter} Зберегти  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Додаткові дані   {m} Режим   {l} ACL   {r} Перечитати   {up}/{down} Гортати   {esc} Панелі` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Додатк.  {m} Режим  {l} ACL  {r} Знову  {up}/{down} Гортати  {esc} Панелі` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Ділянка  {pgUp}/{pgDn} Рядки  {tab} Текст/16-ковий  {p} Шляхи  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Ділянка  {pgUp}/{pgDn} Рядки  {tab} Текст/16-ковий  {p} Шляхи  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Ділянка  {pgUp}/{pgDn} Рядки  {tab} Режим  {p} Шляхи  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Ділянка  {tab} Режим  {p} Шляхи  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Режим  {c} Табуляції  {p} Шляхи  {esc} Назад` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Режим  {p} Шляхи  {esc} Назад` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Режим  {p} Шляхи  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Завершити збереження  {b} Відкотити байти  {esc} Вийти, зберігши журнал операцій` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Завершити  {b} Відкотити  {esc} Вийти з журналом операцій` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Стрілки/HJKL Рух  {pgUp}/{pgDn} Сторінка  {g} Перейти  {e} Редагувати  {u} Скасувати дію  {y} Повторити` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Стрілки Рух  {pgUp}/{pgDn} Стор.  {g} Перейти  {e} Ред.  {u} Скас.  {y} Повт.` |

### 10. Russian (ru)

Plural categories of the language: `#one`, `#few`, `#many`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | {count} файл |
| `App.Counts.CountFiles#few` | {count} файла |
| `App.Counts.CountFiles#many` | {count} файлов |
| `App.Counts.CountFolders#one` | {count} папка |
| `App.Counts.CountFolders#few` | {count} папки |
| `App.Counts.CountFolders#many` | {count} папок |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_Файлы |
| `App.Find.Find` | \_Найти |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_Файл |
| `App.MainMenuModel.Mark` | \_Отметить |
| `App.MainMenuModel.Navigate` | \_Переход |
| `App.MainMenuModel.Commands` | \_Команды |
| `App.MainMenuModel.Panels` | П\_анели |
| `App.MainMenuModel.View` | \_Вид |
| `App.MainMenuModel.Tools` | \_Инструменты |
| `App.MainMenuModel.Help` | \_Справка |
| `App.MainMenuModel.Archives` | \_Архивы |
| `App.MainMenuModel.Inspect` | \_Исследовать |
| `App.MainMenuModel.WorkingSets` | Рабочие \_наборы |
| `App.MainMenuModel.Registry` | Р\_еестр |
| `App.MainMenuModel.Arrange` | Ра\_сположить |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | В панель {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | В панель {number}: {path} |
| `App.MainWindow.CurrentDestination` | Текущее назначение. |
| `App.MainWindow.BackHistory` | История переходов назад |
| `App.MainWindow.ForwardHistory` | История переходов вперед |
| `App.MainWindow.FocusReturnedItem` | Фокус возвращен: {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | Останавливает операцию на следующем безопасном шаге, выполненные шаги сохраняются |
| `App.OperationCenter.Preparing[preparing]` | Подготовка |
| `App.OperationCenter.Preparing[readingArchive]` | Чтение архива |
| `App.OperationCenter.Preparing[rebuilding]` | Пересборка |
| `App.OperationCenter.Preparing[checking]` | Проверка |
| `App.OperationCenter.Preparing[saving]` | Сохранение |
| `App.OperationCenter.Preparing[finishingSafely]` | Безопасное завершение |
| `App.OperationCenter.DoneTotalItems#one` | {done} из {total} элемента |
| `App.OperationCenter.DoneTotalItems#few` | {done} из {total} элементов |
| `App.OperationCenter.DoneTotalItems#many` | {done} из {total} элементов |
| `App.OperationCenter.EstimatingTimeLeft` | оценка оставшегося времени… |
| `App.OperationCenter.CountNotProcessed#one` | {count} не обработан |
| `App.OperationCenter.CountNotProcessed#few` | {count} не обработано |
| `App.OperationCenter.CountNotProcessed#many` | {count} не обработано |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | Перемещение в Корзину |
| `App.OperationCenter.MovingRecycleBin[trash]` | Перемещение в Корзину |
| `App.OperationCenter.VerifyingPercent` | проверка, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | Состояние восстановления будет доступно, когда начнется действие. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | Состояние действия восстановления недоступно. Проверьте операцию и журнал операций. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | {count} новая проблема, всего {total}. Последняя: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#few` | {count} новые проблемы, всего {total}. Последняя: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#many` | {count} новых проблем, всего {total}. Последняя: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | Последние подробности превышают предел хранения. Смотрите число проблем. |
| `App.OperationCenter.IssueDetailsUnavailable` | Подробности проблемы недоступны. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | Копировать |
| `App.OperationDialogs.Copy[move]` | Переместить |
| `App.OperationDialogs.Copy2[copy]` | Копировать |
| `App.OperationDialogs.Copy2[move]` | Переместить |
| `App.OperationDialogs.CopyNameSize[copy]` | Копировать файл «{name}» ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | Переместить файл «{name}» ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | Копировать {count} элемент |
| `App.OperationDialogs.CopyCountItems[copy]#few` | Копировать {count} элемента |
| `App.OperationDialogs.CopyCountItems[copy]#many` | Копировать {count} элементов |
| `App.OperationDialogs.CopyCountItems[move]#one` | Переместить {count} элемент |
| `App.OperationDialogs.CopyCountItems[move]#few` | Переместить {count} элемента |
| `App.OperationDialogs.CopyCountItems[move]#many` | Переместить {count} элементов |
| `App.OperationDialogs.To` | Куда: |
| `App.OperationDialogs.PanelNumber` | Куда (панель {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | Целевой панели нет. Введите папку, в которую нужно копировать. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | Целевой панели нет. Введите папку, в которую нужно переместить. |
| `App.OperationDialogs.EnterDestinationFolder` | Введите папку назначения. |
| `App.OperationDialogs.Destination` | Назначение |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | Этот CAB-файл подписан цифровой подписью. Изменение убирает его подпись, и перед пересборкой CAB-файла операция попросит подтвердить это. |
| `App.OperationDialogs.AskEachTime` | Спрашивать каждый раз |
| `App.OperationDialogs.SkipExisting` | Пропустить существующие |
| `App.OperationDialogs.Replace` | Заменить |
| `App.OperationDialogs.ReplaceIfNewer` | Заменить, если новее |
| `App.OperationDialogs.KeepBothRenameCopy` | Сохранить оба: переименовать копию |
| `App.OperationDialogs.SizeMetadataFast` | Размер и метаданные (быстро) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | все файлы (маска, например \*.cs;\*.axaml\|\*Test\*) |
| `App.OperationDialogs.Unlimited` | без ограничений |
| `App.OperationDialogs.IfItemAlreadyExists` | Если элемент уже существует: |
| `App.OperationDialogs.Verification` | Проверка: |
| `App.OperationDialogs.SpeedLimitMBS` | Ограничение скорости (МБ/с): |
| `App.OperationDialogs.Options` | Параметры |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | Включить {count} отмеченный элемент, скрытый фильтром |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#few` | Включить {count} отмеченных элемента, скрытых фильтром |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#many` | Включить {count} отмеченных элементов, скрытых фильтром |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} запускает сразу · «В очередь» ждет завершения других операций на том же диске · назначение фиксируется при запуске |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | Другое приложение может изменить этот файл на удаленном сервере после того, как FileCat выполнит заключительную проверку. Если выбрать «Заменить», это более новое изменение может быть потеряно. Чтобы сохранить существующий файл в месте назначения, выберите «Сохранить оба: переименовать копию». |
| `App.OperationDialogs.Cancel` | Отмена |
| `App.OperationDialogs.Queue` | В очередь |
| `App.OperationDialogs.CheckingDestination` | Проверка назначения… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | Окончательно удалить элемент «{name}»? Это действие невозможно отменить. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | Переместить элемент «{name}» в Корзину? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | Переместить элемент «{name}» в Корзину? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | Это сами исходные элементы в их расположениях, а не просто записи набора результатов. Чтобы только убрать их из набора, используйте команду «Убрать из набора результатов». |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | Также удалить {count} отмеченный элемент, сейчас скрытый фильтром |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#few` | Также удалить {count} отмеченных элемента, сейчас скрытых фильтром |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#many` | Также удалить {count} отмеченных элементов, сейчас скрытых фильтром |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | Невозможно переместить в Корзину {count} элемент: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#few` | Невозможно переместить в Корзину {count} элемента: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#many` | Невозможно переместить в Корзину {count} элементов: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | Невозможно переместить в Корзину {count} элемент: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#few` | Невозможно переместить в Корзину {count} элемента: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#many` | Невозможно переместить в Корзину {count} элементов: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | Оставить эти элементы нетронутыми |
| `App.OperationDialogs.DeletePermanently` | Окончательно удалить |
| `App.OperationDialogs.DeletePermanently2` | Окончательно удалить |
| `App.OperationDialogs.Delete` | Удалить |
| `App.OperationDialogs.NameAlreadyExistsFolder` | Элемент «{name}» уже существует в папке {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | Существующий элемент останется в этой папке под именем «{name}». |
| `App.OperationDialogs.Replace2` | Заменить |
| `App.OperationDialogs.ShowSpeedHistory` | Показать историю скорости |
| `App.OperationDialogs.HideSpeedHistory` | Скрыть историю скорости |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | Выбранное невозможно переместить в Корзину. |
| `App.Operations.TheseItemsCannotRecycled#few` | Эти элементы невозможно переместить в Корзину. |
| `App.Operations.TheseItemsCannotRecycled#many` | Эти элементы невозможно переместить в Корзину. |
| `App.Operations.DeleteSummaryPermanently` | Окончательно удалить выбранное ({summary})? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | Диск {device} не отвечает. Другие диски продолжают работать. Операции на этом диске продолжатся, когда он снова начнет отвечать. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | {count} отмеченный элемент, скрытый в этой панели, исключен. Чтобы включить скрытое, очистите быстрый поиск. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#few` | {count} отмеченных элемента, скрытых в этой панели, исключены. Чтобы включить их, очистите быстрый поиск. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#many` | {count} отмеченных элементов, скрытых в этой панели, исключены. Чтобы включить их, очистите быстрый поиск. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | Из набора результатов убран {count} элемент. Ничего не удалено. |
| `App.Operations.RemovedCountItemsFromResultSet#few` | Из набора результатов убрано {count} элемента. Ничего не удалено. |
| `App.Operations.RemovedCountItemsFromResultSet#many` | Из набора результатов убрано {count} элементов. Ничего не удалено. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | В буфер обмена скопирован {count} UNC-путь. |
| `App.Operations.CopiedCountUNCPathsClipboard#few` | В буфер обмена скопировано {count} UNC-пути. |
| `App.Operations.CopiedCountUNCPathsClipboard#many` | В буфер обмена скопировано {count} UNC-путей. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat выполняет {count} файловую операцию. Выход из системы прервет выполнение, а при следующем запуске FileCat проверит прерванное. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#few` | FileCat выполняет {count} файловые операции. Выход из системы прервет выполнение, а при следующем запуске FileCat проверит прерванное. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#many` | FileCat выполняет {count} файловых операций. Выход из системы прервет выполнение, а при следующем запуске FileCat проверит прерванное. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | В {count} шестнадцатеричном редакторе есть несохраненные изменения. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#few` | В {count} шестнадцатеричных редакторах есть несохраненные изменения. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#many` | В {count} шестнадцатеричных редакторах есть несохраненные изменения. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: сбой — {summary} (подробности: {operations}) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | Проверка {count} элемента для перемещения в Корзину… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#few` | Проверка {count} элементов для перемещения в Корзину… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#many` | Проверка {count} элементов для перемещения в Корзину… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | Проверка {count} элемента для перемещения в Корзину… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#few` | Проверка {count} элементов для перемещения в Корзину… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#many` | Проверка {count} элементов для перемещения в Корзину… |
| `App.Operations.DriveLetter` | Диск {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | осталось {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | Отчет FileCat о дисковом пространстве |
| `Core.Analysis.CapturedFilteredView[filteredView]` | Зафиксированное отфильтрованное представление |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | Зафиксированные выделенные строки |
| `Core.Analysis.CapturedFilteredView[entireResult]` | Весь неотфильтрованный результат |
| `Core.Analysis.CapturedScope` | Зафиксированная область |
| `Core.Analysis.ObservedUTC` | Время наблюдения (UTC) |
| `Core.Analysis.MetricMetric` | Показатель: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | Размер файлов |
| `Core.Analysis.FileSize[uniqueFileSize]` | Размер уникальных файлов |
| `Core.Analysis.FileSize[onDisk]` | На диске — заявленный объем |
| `Core.Analysis.FileSize[files]` | Файлы |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | Логические байты для каждого наблюдаемого пути к файлу. Псевдонимы могут учитываться несколько раз. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | Проверенная идентичность файла учитывается в пределах области один раз. Непроверенная идентичность учитывается отдельно. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | Выделенный объем по данным поставщика на совместимых основаниях. Это не монопольное и не гарантированно освобождаемое пространство. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | Наблюдаемые пути к файлам. Неизвестный охват пространства имен учитывается отдельно. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | Обход завершен в рамках зафиксированной политики |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | ЧАСТИЧНЫЕ НАБЛЮДЕНИЯ — не полная опись |
| `Core.Analysis.Freshness` | Актуальность |
| `Core.Analysis.Observed[observed]` | Наблюдалось |
| `Core.Analysis.Observed[possiblyStale]` | Возможно, устарело |
| `Core.Analysis.Observed[sourceUnavailable]` | Источник недоступен |
| `Core.Analysis.Observed[identityMismatch]` | Несоответствие идентичности |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | Имена, указатели расположения и идентификаторы источников опущены. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | Включены конфиденциальные отображаемые расположения. Исходные сведения об идентичности и имена доступны только в полной описи .fcdsa. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | Включает наблюдения, полученные с привилегированным доступом. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | Итоги по папкам перекрываются: не суммируйте родительские и дочерние строки. Совместно выделенное пространство и объемы, учтенные в других местах, не являются монопольным освобождаемым пространством. Неизвестные измерения не равны нулю. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | Сводка описывает зафиксированную область источника. Выделенные строки не суммируются. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | Отображаемый текст экранирован и может быть сокращен. Отчеты содержат наблюдения, а не удостоверенные сведения о происхождении и не разрешение на доступ к записанным источникам. |
| `Core.Analysis.CapturedReportRowsCount` | Зафиксировано строк отчета: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | Аналитика: отдельные результаты аналитики для этого отчета не зафиксированы. |
| `Core.Analysis.CapturedItems` | Зафиксированные элементы |
| `Core.Analysis.Item` | Элемент |
| `Core.Analysis.DisplayedLocation` | Отображаемое расположение |
| `Core.Analysis.MissingStates` | Состояния отсутствия данных |
| `Core.Analysis.Caveats` | Оговорки |
| `Core.Analysis.ItemNumber` | Элемент {number} |
| `Core.Analysis.NotCounted` | Не подсчитывается |
| `Core.Analysis.NotMeasured` | Не измеряется |
| `Core.Analysis.NamespaceIncomplete` | Неполное пространство имен |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | Остаются неизмеренные данные. Известные значения — промежуточные итоги. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | Зафиксированный отчет превышает ограничения формата или детализации. Выберите меньше строк отчета для чтения или полный экспорт в формате CSV. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | Этот CAB-файл — одна из частей набора CAB-файлов. FileCat читает весь набор, но не изменяет его части. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | CAB-файл может содержать не более {limit} файлов. После этого изменения их стало бы {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | В архиве «{name}» проверку прошло файлов: {passed} из {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#few` | В архиве «{name}» проверку прошло файлов: {passed} из {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#many` | В архиве «{name}» проверку прошло файлов: {passed} из {total}. |
| `Core.Cab.CountMoreLinesNotShown#one` | Еще {count} строка не показана. |
| `Core.Cab.CountMoreLinesNotShown#few` | Еще {count} строки не показаны. |
| `Core.Cab.CountMoreLinesNotShown#many` | Еще {count} строк не показано. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | Этот CAB-файл подписан цифровой подписью. Перед его изменением подтвердите потерю этой подписи. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | Перечисляет то, что записано в журнале изменений диска, начиная с самого нового: каждый созданный, измененный, переименованный или удаленный элемент, когда и в какой папке. {enter} переходит к элементу, {view} показывает запись целиком. Нужны права администратора (NTFS и ReFS). |
| `Core.CommandDescriptions.FindDeleted` | Выберите диск или образ диска: его удаленные файлы откроются в новой вкладке, откуда их можно скопировать ({copy}) на другой диск. |
| `Core.CommandDescriptions.ChooseTarget` | Куда копируют и перемещают {copy} и {move}, если панелей три или больше. То же делает пункт «Назначить целью» в заголовке панели. |
| `Core.CommandDescriptions.Parent` | Переходит вверх, в папку, которая содержит эту (также {backspace}). |
| `Core.CommandDescriptions.Copy` | Копирует отмеченные элементы (или элемент под курсором) в папку целевой панели или в выбранное вами место. |
| `Core.CommandDescriptions.Delete[recycleBin]` | Перемещает отмеченные элементы (или элемент под курсором) в Корзину, а {permanent} окончательно удаляет их. |
| `Core.CommandDescriptions.Delete[trash]` | Перемещает отмеченные элементы (или элемент под курсором) в Корзину, а {permanent} окончательно удаляет их. |
| `Core.CommandDescriptions.HiddenData` | Перечисляет имена, категории и доступные длины дополнительных данных. {view} читает выделенное значение, {copy} экспортирует разрешенное выделение, а {delete} запрашивает удаление. Для составления описи расширенных атрибутов Windows требуется явное одобрение. |
| `Core.CommandDescriptions.ToggleDriveButtons` | Показывает или скрывает кнопки над каждой панелью, которые одним щелчком открывают диск, «Этот компьютер», специальную папку, закладку или сохраненный сервер: всё, что предлагают {locationMenuSource} и {locationMenuTarget}. |
| `Core.CommandDescriptions.Help` | Просмотр команд и их текущих клавиш. Чтобы назначить клавишу, нажмите {f2} на выделенной строке. |
| `Core.CommandDescriptions.CountFolderSizes` | Подсчитывает размеры отмеченных папок (или папки под курсором) в фоновом режиме, а строка состояния суммирует их. {esc} останавливает подсчет. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | Просмотр |
| `Core.CommandKeyBar.ViewAlternate` | 16-ричный |
| `Core.CommandKeyBar.Edit` | Правка |
| `Core.CommandKeyBar.EditNew` | Новый файл |
| `Core.CommandKeyBar.Copy` | Копировать |
| `Core.CommandKeyBar.Move` | Переместить |
| `Core.CommandKeyBar.MakeDirectory` | Папка |
| `Core.CommandKeyBar.Delete` | Удалить |
| `Core.CommandKeyBar.DeletePermanent` | Удалить! |
| `Core.CommandKeyBar.Exit` | Выход |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | админ;администратор;от имени администратора;запуск от имени;повышение прав;права администратора;admin;UAC |
| `Core.CommandKeywords.FindDeleted` | восстановить;восстановление;восстановить удаленные;вернуть удаленное;потерянные файлы;удаленные файлы;найти удаленные файлы;образ диска;сканировать диск;undelete;recover |
| `Core.CommandKeywords.Settings` | параметры;опции;конфигурация;настроить;настройка;установки;столбцы;колонки |
| `Core.CommandKeywords.Pack` | zip;cab;сжать;сжатие;создать архив;архивировать;запаковать |
| `Core.CommandKeywords.Delete` | убрать;стереть;уничтожить;корзина;в корзину |
| `Core.CommandKeywords.DeletePermanent` | убрать навсегда;стереть навсегда;удалить навсегда;удалить безвозвратно;уничтожить;мимо корзины |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | Просмотреть |
| `Core.CommandTitles.ViewAlternate` | Просмотреть в шестнадцатеричном виде / альтернативное средство просмотра |
| `Core.CommandTitles.Edit` | Редактировать |
| `Core.CommandTitles.EditNew` | Редактировать новый файл… |
| `Core.CommandTitles.Copy` | Копировать… |
| `Core.CommandTitles.Duplicate` | Дублировать здесь… |
| `Core.CommandTitles.Move` | Переместить / переименовать… |
| `Core.CommandTitles.Rename` | Переименовать на месте |
| `Core.CommandTitles.MakeDirectory` | Создать папку… |
| `Core.CommandTitles.Delete` | Удалить… |
| `Core.CommandTitles.DeletePermanent` | Окончательно удалить… |
| `Core.CommandTitles.Open` | Открыть |
| `Core.CommandTitles.Properties` | Свойства |
| `Core.CommandTitles.PermissionsOwnership` | Разрешения и владелец… |
| `Core.CommandTitles.HiddenData[windows]` | Потоки и атрибуты |
| `Core.CommandTitles.HiddenData[macOS]` | Расширенные атрибуты и ветвь ресурсов |
| `Core.CommandTitles.HiddenData[linux]` | Расширенные атрибуты |
| `Core.CommandTitles.FileRecord` | Подробности файловой системы… |
| `Core.CommandTitles.Reveal[windows]` | Показать в Проводнике |
| `Core.CommandTitles.Reveal[macOS]` | Показать в файловом менеджере |
| `Core.CommandTitles.Reveal[linux]` | Показать в файловом менеджере |
| `Core.CommandTitles.Checksum` | Вычислить контрольные суммы… |
| `Core.CommandTitles.Pack` | Упаковать в архив… |
| `Core.CommandTitles.Unpack` | Распаковать… |
| `Core.CommandTitles.TestArchive` | Проверить целостность архива |
| `Core.CommandTitles.Undo` | Отменить последнюю операцию… |
| `Core.CommandTitles.StorageAttributes` | Сжатие NTFS… |
| `Core.CommandTitles.EfsFileBackup` | Создать резервную копию ключа EFS… |
| `Core.CommandTitles.BulkRename` | Массово переименовать… |
| `Core.CommandTitles.RemoveFromSet` | Убрать из набора (элементы сохраняются) |
| `Core.CommandTitles.DiskSpace` | Использование диска… |
| `Core.CommandTitles.FindDeleted` | Восстановить удаленные файлы… |
| `Core.CommandTitles.OpenAdministratorWindow` | Открыть FileCat от имени администратора… |
| `Core.CommandTitles.Exit` | Выход |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | {count} предупреждение |
| `Core.Counts.CountWarnings#few` | {count} предупреждения |
| `Core.Counts.CountWarnings#many` | {count} предупреждений |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | Изображение |
| `Core.Inspect.Format` | Формат |
| `Core.Inspect.Dimensions` | Размеры |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} пикс. |
| `Core.Inspect.Pixels` | Пиксели |
| `Core.Inspect.CountPixels#one` | {count} пиксель |
| `Core.Inspect.CountPixels#few` | {count} пикселя |
| `Core.Inspect.CountPixels#many` | {count} пикселей |
| `Core.Inspect.ValueMegapixels` | {value} Мп |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | Не удалось прочитать размеры из заголовка. |
| `Core.Inspect.Color` | Цвет |
| `Core.Inspect.Grayscale` | оттенки серого |
| `Core.Inspect.GrayscaleWithAlpha` | оттенки серого с альфа-каналом |
| `Core.Inspect.RGBWithAlpha` | RGB с альфа-каналом |
| `Core.Inspect.Interlaced` | Чересстрочная развертка |
| `Core.Inspect.YesAdam7` | да (Adam7) |
| `Core.Inspect.No` | нет |
| `Core.Inspect.Animation` | Анимация |
| `Core.Inspect.CountFramesAPNG#one` | {count} кадр (APNG) |
| `Core.Inspect.CountFramesAPNG#few` | {count} кадра (APNG) |
| `Core.Inspect.CountFramesAPNG#many` | {count} кадров (APNG) |
| `Core.Inspect.ColorProfile` | Цветовой профиль |
| `Core.Inspect.EmbeddedICCProfileName` | встроенный профиль ICC «{name}» |
| `Core.Inspect.EmbeddedICCProfile` | встроенный профиль ICC |
| `Core.Inspect.Resolution` | Разрешение |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | Кодирование |
| `Core.Inspect.Baseline` | базовое |
| `Core.Inspect.Lossless` | без потерь |
| `Core.Inspect.Orientation` | Ориентация |
| `Core.Inspect.Normal` | обычная |
| `Core.Inspect.MirroredHorizontally` | отражение по горизонтали |
| `Core.Inspect.Rotated90Clockwise` | поворот на 90° по часовой стрелке |
| `Core.Inspect.EXIFBlockCouldNotRead` | Не удалось прочитать блок EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | Копировать элемент «{name}» в папку {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | Копировать {count} элемент в папку {destination} |
| `Core.JobTitles.CopyCountItemsDestination#few` | Копировать {count} элемента в папку {destination} |
| `Core.JobTitles.CopyCountItemsDestination#many` | Копировать {count} элементов в папку {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | Переместить элемент «{name}» в Корзину |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | Переместить элемент «{name}» в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | Переместить {count} элемент в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#few` | Переместить {count} элемента в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#many` | Переместить {count} элементов в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | Переместить {count} элемент в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#few` | Переместить {count} элемента в Корзину |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#many` | Переместить {count} элементов в Корзину |
| `Core.JobTitles.DeleteNamePermanently` | Окончательно удалить элемент «{name}» |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | Окончательно удалить {count} элемент |
| `Core.JobTitles.DeleteCountItemsPermanently#few` | Окончательно удалить {count} элемента |
| `Core.JobTitles.DeleteCountItemsPermanently#many` | Окончательно удалить {count} элементов |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | Элемент используется другой программой или окном (например, открытым средством просмотра или редактором либо антивирусной проверкой). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | Отказано в доступе. Если назначение — защищенная папка, возможно, FileCat блокируется функцией Windows «Контролируемый доступ к папкам». |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | Поставщик облачного хранилища (например, OneDrive) недоступен, поэтому не удается прочитать этот файл, доступный только в сети. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | Файл зашифрован (EFS), а назначение не может сохранить его зашифрованным. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | Не удалено: в этом расположении нет Корзины (общие сетевые папки и большинство съемных дисков). Ничего не изменено. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | Не удалено: в этом расположении нет пригодной для использования Корзины (в некоторых сетевых и съемных расположениях ее нет). Ничего не изменено. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | Элемент «{path}» восстановлен из Корзины. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | Элемент «{path}» восстановлен из Корзины. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | Элемент перемещен в Корзину, но его место в ней неизвестно. Проверьте его в Корзине. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | Элемент перемещен в Корзину, но его место в ней неизвестно. Проверьте его в Корзине. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} и {b} |
| `Core.Lists.ListAndEnd` | {a} и {b} |
| `Core.Lists.AndCountMore#one` | и еще {count} |
| `Core.Lists.AndCountMore#few` | и еще {count} |
| `Core.Lists.AndCountMore#many` | и еще {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | Планирование |
| `Core.Names.JobStateName[queued]` | В очереди |
| `Core.Names.JobStateName[running]` | Выполнение |
| `Core.Names.JobStateName[awaitingDecision]` | Ожидание вашего решения |
| `Core.Names.JobStateName[pausing]` | Приостановка |
| `Core.Names.JobStateName[paused]` | Приостановлено |
| `Core.Names.JobStateName[stopping]` | Остановка |
| `Core.Names.JobStateName[canceled]` | Отменено |
| `Core.Names.JobStateName[interrupted]` | Прервано |
| `Core.Names.JobStateName[reconciliation]` | Сверка |
| `Core.Names.JobStateName[completed]` | Завершено |
| `Core.Names.JobStateName[completedWithIssues]` | Завершено с проблемами |
| `Core.Names.JobStateName[failed]` | Сбой |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} КБ |
| `Core.Units.SizeKiB` | {value} КиБ |
| `Core.Units.Bytes#one` | {count} байт |
| `Core.Units.Bytes#few` | {count} байта |
| `Core.Units.Bytes#many` | {count} байт |
| `Core.Units.UnknownSize` | неизвестный размер |
| `Core.Units.RateBelowOne` | \<1 байт/с |
| `Core.Units.RateBytes` | {value} байт/с |
| `Core.Units.Rate` | {size}/с |
| `Core.Units.DurationMinS` | {m} мин {s} с |
| `Core.Units.DurationHMin` | {h} ч {m} мин |
| `Core.Units.Seconds#one` | {count} секунда |
| `Core.Units.Seconds#few` | {count} секунды |
| `Core.Units.Seconds#many` | {count} секунд |
| `Core.Units.TimeAFewSeconds` | несколько секунд |
| `Core.Units.TimeAbout` | примерно {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} мин |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat — окно администратора |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | Программе FileCat не удалось ограничить места, из которых ее средство запуска от имени администратора загружает код. Ничего не запущено. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | Средству запуска FileCat от имени администратора не удалось найти собственную папку. Ничего не запущено. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | Средству запуска FileCat от имени администратора не удалось убрать настройки среды выполнения .NET из своего окружения. Ничего не запущено. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | Программе FileCat не удалось запустить файл {path} от имени администратора (ошибка Windows {code}). Если этот файл отсутствует, переустановите FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | Средству запуска FileCat от имени администратора не удалось запустить FileCat. Ничего не выполнено. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | Создать ярлык на Рабочем столе |
| `Setup.Desktop.Shortcuts` | Ярлыки: |
| `Setup.Desktop.StartFileCat` | Запустить FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | Программе установки FileCat для ARM64 требуется Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | Программе установки FileCat требуется Windows 10 версии 1607 или более поздней либо Windows Server 2016 или более поздней версии. |
| `Setup.Desktop.ClosingFileCat` | Закрытие FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat еще работает |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | Возможно, программа спрашивает о выполняющихся операциях или несохраненных изменениях. Ответьте на вопрос в FileCat, затем нажмите кнопку «Проверить еще раз». |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | Кнопка «Завершить FileCat» немедленно останавливает выполняющиеся в программе операции, а несохраненные изменения теряются. |
| `Setup.Desktop.CheckAgain` | Проверить еще раз |
| `Setup.Desktop.EndFileCat` | Завершить FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | Добавить filecat-tui в переменную {variable} для новых терминалов |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | Выберите для установки локальную папку без ссылок и точек соединения. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | Закройте установленную программу FileCat Terminal и ее обработчик архивов, затем повторите попытку установки. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | Файловый менеджер |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | Многопанельный файловый менеджер со встроенными средствами просмотра и восстановления файлов |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} Правка/проверка записи   {f4} Редактор   {f5} Сохранить копию   {f8} Отбросить   {esc} Оставить` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} Проверка  {f4} Правка  {f5} Копия  {f8} Отброс.  {esc} Остав.` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} Разблокировать   {backspace} Стереть   {ctrlU} Очистить   {esc} Оставить` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} Открыть  {backspace} Стереть  {ctrlU} Очист.  {esc} Остав.` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} Упаковать  {f2} Формат  {f3} Пути  {pgUp}/{pgDn} Подробности  {ctrlU} Очистить  {esc} Отмена` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} Упаковать  {f2} Формат  {f3} Пути  {esc} Отмена` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} Скрытые отметки   {pgUp}/{pgDn} Корни   Введите {word}, затем {enter}   {esc} Не менять архив` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} Скрытые отметки   Введите {word}, затем {enter}   {esc} Не менять архив` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} Скрытые  Введите {word}, затем {enter}  {esc} Не менять` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} Применить фильтр   {up}/{down} История   {ctrlU} Очистить текст   {esc} Отмена` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} Применить  {up}/{down} История  {ctrlU} Очистить  {esc} Отмена` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} Остаться здесь   {ctrlU} Очистить   {esc} Вернуться на прежнее место` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} Остаться  {ctrlU} Очистить  {esc} Назад` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} Открыть  {backspace} Вверх  {f3} Просмотр  {tab} Панель  {f1} Справка  {f10} Выход` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} Открыть  {backspace} Вверх  {f3} Просмотр  {tab} Панель  {f10} Выход` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} Открыть  {backspace} Вверх  {f3} Просмотр  {f10} Выход` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} Открыть  {backspace} Вверх  {f10} Выход` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} Разделы  {up}/{down} Строки  {pgUp}/{pgDn} Страницы  {slash} Найти  {question} Обратно  {n}/{shiftN} Совпадения  {k} Клавиши  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} Разделы  {pgUp}/{pgDn} Стр.  {slash}{question} Найти  {n}/{shiftN}  {k} Клавиши  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} Разделы  {slash}{question} Найти  {k} Клавиши  {t} Тема  {esc} Назад` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} Разделы  {slash}{question} Найти  {k} Клавиши  {esc} Назад` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} Прокрутка  {home}/{end}  {slash} Найти  {n}/{shiftN} Совпадения  {colon} Перейти к строке` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Найти  {n}/{shiftN} Совпадения  {colon} Перейти к строке` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} Найти  {n}/{shiftN} Совпадения  {colon} Перейти` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} Найти  {n}/{shiftN} Совпадения` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} Найти` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} Операция  {c} Проверка точной очистки архива  {pgUp}/{pgDn} Данные  {esc} Назад` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} Операция  {c} Проверка очистки  {pgUp}/{pgDn} Данные  {esc} Назад` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} Операция  {c} Очистка  {pgUp}/{pgDn} Данные  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} Операция  {up}/{down} Источник  {r} Исследовать текущий  {pgUp}/{pgDn} Подробности  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} Операция  {up}/{down} Источник  {r} Исследовать  {pgUp}/{pgDn} Подробности  {esc} Назад` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} Операция  {up}/{down} Источник  {r} Исследовать  {esc} Назад` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `Введите {word}, затем {enter}   {pgUp}/{pgDn} Прокрутка   {esc} Оставить` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `Введите {word}, затем {enter}   {esc} Оставить` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | Программе filecat-tui требуется интерактивный терминал. Для SSH выделите псевдотерминал с помощью {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: в переменной {variable} не задан пригодный тип терминала. Задайте ее для своего терминала (например, {example}) и запустите программу снова. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: параметр {elevated} запускает программу с настройками по умолчанию и не принимает параметры {profile}, {data}, {choosedir} и {theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: другой сеанс FileCat изменяет файлы этой учетной записи. Ожидание продлится не более чем {wait} ({ctrlC} отменяет его). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | В панелях {f1} выводит список всех клавиш, а {f10} завершает работу. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} Перейти  1-9 Перейти  {a} Добавить эту папку  {d} Убрать  {esc} Назад` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} Перейти  {a} Добавить  {d} Убрать  {esc} Назад` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} Создать на устройстве   {ctrlU} Очистить   {esc} Отмена` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} Создать   {esc} Отмена` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} Окончательно удалить  {f3} Полный путь  {esc} Отмена` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} Удалить  {f3} Путь  {esc} Отмена` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | ОКОНЧАТЕЛЬНО УДАЛИТЬ |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | ПЕРЕМЕСТИТЬ В КОРЗИНУ |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | ПЕРЕМЕСТИТЬ В КОРЗИНУ |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | Чтобы окончательно удалить, введите слово {word}, затем нажмите {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | Удаляется именно то, что проверено. Копия не сохраняется. Ссылки удаляются как ссылки, без перехода по ним. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | Копия не сохраняется. Ссылки удаляются сами, без перехода. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | Элемент перемещается в Корзину своей файловой системы. Ничего не удаляется. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | Элемент перемещается в Корзину. Ничего не удаляется. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | Элемент перемещается в Корзину своей файловой системы. Ничего не удаляется. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | Элемент перемещается в Корзину. Ничего не удаляется. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | Пока внутри подсчитан {count} элемент, идет чтение папки |
| `Terminal.Operations.CountedCountItemsInsideSoFar#few` | Пока внутри подсчитано {count} элемента, идет чтение папки |
| `Terminal.Operations.CountedCountItemsInsideSoFar#many` | Пока внутри подсчитано {count} элементов, идет чтение папки |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | Папка или выделение изменились после этой проверки: нажмите {esc}, затем {review}, чтобы проверить заново. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} Окончательно удалить   {f4} Скрытые отметки   {up}/{down} {pgUp}/{pgDn} Прокрутка   {esc} Отмена` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} Окончательно удалить  {f4} Скрытые отметки  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} Окончательно удалить  {f4} Скрытые  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} Удалить  {f4} Скрытые  {up}/{down} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} Переместить в Корзину   {f4} Скрытые отметки   {up}/{down} {pgUp}/{pgDn} Прокрутка   {esc} Отмена` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} Переместить в Корзину  {f4} Скрытые  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} В Корзину  {f4} Скрытые  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} В Корзину  {f4} Скрытые  {up}/{down} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} Переместить в Корзину   {f4} Скрытые отметки   {up}/{down} {pgUp}/{pgDn} Прокрутка   {esc} Отмена` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} Переместить в Корзину  {f4} Скрытые  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} В Корзину  {f4} Скрытые  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} В Корзину  {f4} Скрытые  {up}/{down} Прокрутка  {esc} Отмена` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} Переименовать  {up}/{down}/{tab} Поле  {space} Переключить  {esc} Отмена` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} Переименовать  {tab} Поле  {space} Переключить  {esc} Отмена` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} Переименовать  {tab} Поле  {esc} Отмена` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} Все виды или SHA-256  {up}/{down} Выбор  {f5} Копировать хеш  {ctrlU} Очистить  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} Хеши  {up}/{down} Выбор  {f5} Копировать хеш  {ctrlU} Очистить  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} Хеши  {up}/{down} Выбор  {f5} Копировать  {esc} Назад` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} Хеши  {f5} Копировать  {esc} Назад` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} Создать  {f2} Тип  {f3} Относительная  {pgUp}/{pgDn} Список  {esc} Отмена` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} Создать  {f2} Тип  {f3} Относительная  {esc} Отмена` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} Создать  {f2} Тип  {esc} Отмена` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} Перечитать   {up}/{down} и {pgUp}/{pgDn} Прокрутка   {esc} Свойства` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} Заново  {up}/{down} {pgUp}/{pgDn} Прокрутка  {esc} Свойства` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} Заново  {up}/{down} Прокрутка  {esc} Свойства` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} Выбор  {enter} Исследовать  {r} Пересканировать  {esc} Панели` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} Выбор  {enter} Исследовать  {r} Пересканировать  {esc} Панели` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | Это действие невозможно отменить: введите слово {word}, затем нажмите {enter}. |
| `Terminal.Session.TypeWord` | Введите слово {word} \> |
| `Terminal.Session.Delete` | удалить |
| `Terminal.Session.Replace` | заменить |
| `Terminal.Session.Discard` | отбросить |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `Текст Фильтр   {enter} Выполнить выделенную   {up}/{down} Выбор   {pgUp}/{pgDn} Прокрутка   {esc} Панели` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} Выполнить  {up}/{down} Выбор  {pgUp}/{pgDn} Прокрутка  {esc} Панели` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} Выполнить  {up}/{down} Выбор  {esc} Панели` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} Предпросмотр  {enter} Оставить и сохранить  {esc} Отмена` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} Предпросмотр  {enter} Сохранить  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} Доп. данные   {m} Режим   {l} ACL   {r} Перечитать   {up}/{down} Прокрутка   {esc} Панели` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} Доп.  {m} Режим  {l} ACL  {r} Заново  {up}/{down} Прокрутка  {esc} Панели` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} Блок  {pgUp}/{pgDn} Строки  {tab} Текст/16-ричный  {p} Пути  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} Блок  {pgUp}/{pgDn} Строки  {tab} Текст/16-ричный  {p} Пути  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} Блок  {pgUp}/{pgDn} Строки  {tab} Режим  {p} Пути  {esc} Назад` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} Блок  {tab} Режим  {p} Пути  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} Режим  {c} Табуляция  {p} Пути  {esc} Назад` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} Режим  {p} Пути  {esc} Назад` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} Режим  {p} Пути  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} Завершить сохранение  {b} Откатить байты  {esc} Выйти и оставить журнал операций` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} Завершить  {b} Откатить  {esc} Выйти с журналом операций` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `Стрелки/HJKL Курсор  {pgUp}/{pgDn} Страница  {g} Перейти  {e} Правка  {u} Отменить действие  {y} Вернуть` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `Стрелки Курсор  {pgUp}/{pgDn} Стр.  {g} Переход  {e} Правка  {u} Отменить  {y} Вернуть` |

### 11. Chinese (Simplified) (zh-Hans)

Plural categories of the language: `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#other` | {count} 个文件 |
| `App.Counts.CountFolders#other` | {count} 个文件夹 |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | 文件(\_F) |
| `App.Find.Find` | 查找(\_I) |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | 文件(\_F) |
| `App.MainMenuModel.Mark` | 标记(\_M) |
| `App.MainMenuModel.Navigate` | 导航(\_N) |
| `App.MainMenuModel.Commands` | 命令(\_C) |
| `App.MainMenuModel.Panels` | 面板(\_P) |
| `App.MainMenuModel.View` | 视图(\_V) |
| `App.MainMenuModel.Tools` | 工具(\_T) |
| `App.MainMenuModel.Help` | 帮助(\_H) |
| `App.MainMenuModel.Archives` | 压缩文件(\_A) |
| `App.MainMenuModel.Inspect` | 检查(\_I) |
| `App.MainMenuModel.WorkingSets` | 工作集(\_W) |
| `App.MainMenuModel.Registry` | 注册表(\_R) |
| `App.MainMenuModel.Arrange` | 排列(\_A) |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | 到面板 {number}：{path}（{key}） |
| `App.MainWindow.PanelNumberPath` | 到面板 {number}：{path} |
| `App.MainWindow.CurrentDestination` | 当前目标。 |
| `App.MainWindow.BackHistory` | 可返回的历史记录 |
| `App.MainWindow.ForwardHistory` | 可前进的历史记录 |
| `App.MainWindow.FocusReturnedItem` | 焦点已回到：{item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | 在下一个安全步骤处停止；已完成的步骤将保留 |
| `App.OperationCenter.Preparing[preparing]` | 正在准备 |
| `App.OperationCenter.Preparing[readingArchive]` | 正在读取压缩文件 |
| `App.OperationCenter.Preparing[rebuilding]` | 正在重建 |
| `App.OperationCenter.Preparing[checking]` | 正在检查 |
| `App.OperationCenter.Preparing[saving]` | 正在保存 |
| `App.OperationCenter.Preparing[finishingSafely]` | 正在安全完成 |
| `App.OperationCenter.DoneTotalItems#other` | {done}/{total} 个项目 |
| `App.OperationCenter.EstimatingTimeLeft` | 正在估算剩余时间… |
| `App.OperationCenter.CountNotProcessed#other` | {count} 个未处理 |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | 正在移动到回收站 |
| `App.OperationCenter.MovingRecycleBin[trash]` | 正在移动到废纸篓 |
| `App.OperationCenter.VerifyingPercent` | 正在验证，{percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | 恢复状态在动作开始时可用。 |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | 恢复动作的状态不可用。查看该操作和操作日志。 |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} 个新问题；共 {total} 个。最新：{detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | 最新的详细信息超出了保留限制；参见问题数量。 |
| `App.OperationCenter.IssueDetailsUnavailable` | 问题的详细信息不可用。 |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | 复制 |
| `App.OperationDialogs.Copy[move]` | 移动 |
| `App.OperationDialogs.Copy2[copy]` | 复制 |
| `App.OperationDialogs.Copy2[move]` | 移动 |
| `App.OperationDialogs.CopyNameSize[copy]` | 复制“{name}”（{size}） |
| `App.OperationDialogs.CopyNameSize[move]` | 移动“{name}”（{size}） |
| `App.OperationDialogs.CopyCountItems[copy]#other` | 复制 {count} 个项目 |
| `App.OperationDialogs.CopyCountItems[move]#other` | 移动 {count} 个项目 |
| `App.OperationDialogs.To` | 目标： |
| `App.OperationDialogs.PanelNumber` | 目标（面板 {number}）： |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | 没有目标面板。输入要复制到的文件夹。 |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | 没有目标面板。输入要移动到的文件夹。 |
| `App.OperationDialogs.EnterDestinationFolder` | 输入目标文件夹。 |
| `App.OperationDialogs.Destination` | 目标 |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | 此 CAB 文件带有数字签名。此更改会移除其数字签名；操作在重建此 CAB 文件之前会要求确认这一点。 |
| `App.OperationDialogs.AskEachTime` | 每次都询问 |
| `App.OperationDialogs.SkipExisting` | 跳过已存在的项目 |
| `App.OperationDialogs.Replace` | 替换 |
| `App.OperationDialogs.ReplaceIfNewer` | 如果较新则替换 |
| `App.OperationDialogs.KeepBothRenameCopy` | 保留两者：重命名副本 |
| `App.OperationDialogs.SizeMetadataFast` | 大小和元数据（快速） |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | 所有文件（掩码，例如 \*.cs;\*.axaml\|\*Test\*） |
| `App.OperationDialogs.Unlimited` | 无限制 |
| `App.OperationDialogs.IfItemAlreadyExists` | 如果项目已存在： |
| `App.OperationDialogs.Verification` | 验证： |
| `App.OperationDialogs.SpeedLimitMBS` | 速度限制（MB/秒）： |
| `App.OperationDialogs.Options` | 选项 |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | 包括被筛选器隐藏的 {count} 个已标记的项目 |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} 立即开始 · 选择“加入队列”则等待同一驱动器上的其他操作 · 开始后目标即固定不变 |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | 其他应用可以在 FileCat 最终检查之后更改此远程文件。如果选择“替换”，该较新的更改可能会丢失。要保留此目标，选择“保留两者：重命名副本”。 |
| `App.OperationDialogs.Cancel` | 取消 |
| `App.OperationDialogs.Queue` | 加入队列 |
| `App.OperationDialogs.CheckingDestination` | 正在检查目标… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | 要永久删除“{name}”吗？此操作无法撤销。 |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | 要将“{name}”移动到回收站吗？ |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | 要将“{name}”移动到废纸篓吗？ |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | 这些是原位置上的原始项目，而不只是结果集中的条目。若只想将其从结果集中移出，使用“从结果集中移除”。 |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | 同时删除当前被筛选器隐藏的 {count} 个已标记的项目 |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | 有 {count} 个项目无法移动到回收站： |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | 有 {count} 个项目无法移动到废纸篓： |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | 保持这些项目不变 |
| `App.OperationDialogs.DeletePermanently` | 永久删除 |
| `App.OperationDialogs.DeletePermanently2` | 永久删除 |
| `App.OperationDialogs.Delete` | 删除 |
| `App.OperationDialogs.NameAlreadyExistsFolder` | 文件夹 {folder} 中已存在“{name}”。 |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | 现有项目将保留在此文件夹中，名称为“{name}”。 |
| `App.OperationDialogs.Replace2` | 替换 |
| `App.OperationDialogs.ShowSpeedHistory` | 显示速度历史记录 |
| `App.OperationDialogs.HideSpeedHistory` | 隐藏速度历史记录 |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#other` | 所选项目无法回收。 |
| `App.Operations.DeleteSummaryPermanently` | 要永久删除 {summary}吗？ |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | 驱动器 {device} 未响应。其他驱动器继续工作；该驱动器再次响应后，其操作会继续进行。 |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | 在此面板中隐藏的 {count} 个已标记的项目已被排除。清除快速搜索即可将其包括在内。 |
| `App.Operations.RemovedCountItemsFromResultSet#other` | 已从结果集中移除 {count} 个项目。未删除任何内容。 |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | 已将 {count} 个 UNC 路径复制到剪贴板。 |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat 正在运行 {count} 个文件操作；注销会将其中断，FileCat 会在下次启动时对其进行检查。 |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | 有 {count} 个十六进制编辑器包含未保存的更改。 |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}：失败 - {summary}（{operations} 显示详细信息） |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | 正在检查 {count} 个项目能否移动到回收站… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | 正在检查 {count} 个项目能否移动到废纸篓… |
| `App.Operations.DriveLetter` | 驱动器 {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | 剩余时间：{left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | FileCat 磁盘空间报告 |
| `Core.Analysis.CapturedFilteredView[filteredView]` | 已捕获的筛选视图 |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | 已捕获的所选行 |
| `Core.Analysis.CapturedFilteredView[entireResult]` | 未经筛选的完整结果 |
| `Core.Analysis.CapturedScope` | 已捕获的范围 |
| `Core.Analysis.ObservedUTC` | 观测时间（协调世界时） |
| `Core.Analysis.MetricMetric` | 指标：{metric}。 |
| `Core.Analysis.FileSize[fileSize]` | 文件大小 |
| `Core.Analysis.FileSize[uniqueFileSize]` | 去重后的文件大小 |
| `Core.Analysis.FileSize[onDisk]` | 占用空间（报告值） |
| `Core.Analysis.FileSize[files]` | 文件数 |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | 按观测到的每个文件路径计算的逻辑字节数；别名可能被重复计数。 |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | 已验证的文件标识在范围内只计一次；未验证的标识单独统计。 |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | 提供程序按兼容基准报告的分配空间；这并非独占空间，也不保证是可回收空间。 |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | 观测到的文件路径；未知的命名空间覆盖范围单独统计。 |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | 已按所捕获的策略完成遍历 |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | 部分观测结果 - 并非完整清单 |
| `Core.Analysis.Freshness` | 新鲜度 |
| `Core.Analysis.Observed[observed]` | 已观测 |
| `Core.Analysis.Observed[possiblyStale]` | 可能已过时 |
| `Core.Analysis.Observed[sourceUnavailable]` | 源不可用 |
| `Core.Analysis.Observed[identityMismatch]` | 标识不匹配 |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | 已省略名称、定位符和源标识符。 |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | 包含敏感的显示位置；原始标识和名称仅在完整的 .fcdsa 清单中提供。 |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | 包含通过特权获取的观测结果。 |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | 文件夹汇总值相互重叠：不要将父行与子行相加。共享的分配空间和计入别处的用量不是独占的可回收空间。未知的测量值不等于零。 |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | 摘要描述的是已捕获的源范围；所选行不会相加。 |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | 显示文本已转义，并可能被缩略。报告包含的是观测结果，并非经过认证的来源证明，也不是访问所记录的源的权限。 |
| `Core.Analysis.CapturedReportRowsCount` | 已捕获的报告行数：{count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | 见解：此报告未捕获单独的见解结果。 |
| `Core.Analysis.CapturedItems` | 已捕获的项目 |
| `Core.Analysis.Item` | 项目 |
| `Core.Analysis.DisplayedLocation` | 显示位置 |
| `Core.Analysis.MissingStates` | 缺失状态 |
| `Core.Analysis.Caveats` | 注意事项 |
| `Core.Analysis.ItemNumber` | 项目 {number} |
| `Core.Analysis.NotCounted` | 未计数 |
| `Core.Analysis.NotMeasured` | 未测量 |
| `Core.Analysis.NamespaceIncomplete` | 命名空间不完整 |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | 仍有未测量的证据；已知值为小计。 |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | 已捕获的报告超出了其格式或详细程度的限制。减少供人阅读的报告行数，或选择完整的 CSV 导出。 |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | 此 CAB 文件是一组 CAB 文件中的一个部分。FileCat 会读取整组文件，但不更改其中的各个部分。 |
| `Core.Cab.CabinetCanHoldAtMostLimit` | 一个 CAB 文件最多可容纳 {limit} 个文件。此更改会使文件数达到 {count} 个。 |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | CAB 文件“{name}”的 {total} 个文件中有 {passed} 个通过。 |
| `Core.Cab.CountMoreLinesNotShown#other` | 另有 {count} 行未显示。 |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | 此 CAB 文件带有数字签名。更改之前，先确认将失去其数字签名。 |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | 列出驱动器的更改日志所记录的内容，最新的在前：每个被创建、更改、重命名或删除的项目，以及发生的时间和所在的文件夹。{enter} 转到项目，{view} 显示完整条目。需要管理员权限（NTFS 和 ReFS）。 |
| `Core.CommandDescriptions.FindDeleted` | 选择一个驱动器或磁盘映像：其中已删除的文件会在新标签页中打开，可复制（{copy}）到其他驱动器。 |
| `Core.CommandDescriptions.ChooseTarget` | 有三个或更多面板时，{copy} 和 {move} 复制和移动到的位置；面板标题栏上的“设为目标”作用相同。 |
| `Core.CommandDescriptions.Parent` | 转到包含此文件夹的上级文件夹（{backspace} 也可以）。 |
| `Core.CommandDescriptions.Copy` | 将已标记的项目（或光标下的项目）复制到目标面板的文件夹，或复制到指定的位置。 |
| `Core.CommandDescriptions.Delete[recycleBin]` | 将已标记的项目（或光标下的项目）移动到回收站；{permanent} 会永久删除。 |
| `Core.CommandDescriptions.Delete[trash]` | 将已标记的项目（或光标下的项目）移动到废纸篓；{permanent} 会永久删除。 |
| `Core.CommandDescriptions.HiddenData` | 列出附加数据的名称、类别和可用长度。{view} 读取所选的值，{copy} 导出允许的选择，{delete} 请求删除。Windows 扩展属性清单需要明确批准。 |
| `Core.CommandDescriptions.ToggleDriveButtons` | 显示或隐藏每个面板上方的按钮，这些按钮可一键打开驱动器、“此电脑”、特殊文件夹、书签或已保存的服务器：{locationMenuSource} 和 {locationMenuTarget} 提供的所有内容。 |
| `Core.CommandDescriptions.Help` | 浏览命令及其当前按键；在选中的行上按 {f2} 可分配按键。 |
| `Core.CommandDescriptions.CountFolderSizes` | 在后台计算已标记文件夹（或光标下的文件夹）的大小；状态行会将其累加。{esc} 停止计算。 |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | 查看 |
| `Core.CommandKeyBar.ViewAlternate` | 十六进制 |
| `Core.CommandKeyBar.Edit` | 编辑 |
| `Core.CommandKeyBar.EditNew` | 新建文件 |
| `Core.CommandKeyBar.Copy` | 复制 |
| `Core.CommandKeyBar.Move` | 移动 |
| `Core.CommandKeyBar.MakeDirectory` | 新建文件夹 |
| `Core.CommandKeyBar.Delete` | 删除 |
| `Core.CommandKeyBar.DeletePermanent` | 永久删除 |
| `Core.CommandKeyBar.Exit` | 退出 |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | 管理员;提升;提权;UAC;以管理员身份运行;admin |
| `Core.CommandKeywords.FindDeleted` | 恢复;数据恢复;反删除;误删;找回文件;还原已删除的文件;丢失的文件;已删除的文件;查找已删除的文件;磁盘映像;扫描驱动器;undelete;recover |
| `Core.CommandKeywords.Settings` | 选项;首选项;偏好设置;配置;设定;列;options;preferences;config |
| `Core.CommandKeywords.Pack` | zip;cab;压缩;打包;创建压缩文件;压缩包 |
| `Core.CommandKeywords.Delete` | 移除;删掉;擦除;清除;回收站;废纸篓;垃圾桶;remove;erase;trash |
| `Core.CommandKeywords.DeletePermanent` | 永久移除;永久擦除;彻底删除;擦除;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | 查看 |
| `Core.CommandTitles.ViewAlternate` | 以十六进制查看/备用查看器 |
| `Core.CommandTitles.Edit` | 编辑 |
| `Core.CommandTitles.EditNew` | 编辑新文件… |
| `Core.CommandTitles.Copy` | 复制… |
| `Core.CommandTitles.Duplicate` | 在此处创建副本… |
| `Core.CommandTitles.Move` | 移动/重命名… |
| `Core.CommandTitles.Rename` | 就地重命名 |
| `Core.CommandTitles.MakeDirectory` | 新建文件夹… |
| `Core.CommandTitles.Delete` | 删除… |
| `Core.CommandTitles.DeletePermanent` | 永久删除… |
| `Core.CommandTitles.Open` | 打开 |
| `Core.CommandTitles.Properties` | 属性 |
| `Core.CommandTitles.PermissionsOwnership` | 权限和所有权… |
| `Core.CommandTitles.HiddenData[windows]` | 数据流和文件属性 |
| `Core.CommandTitles.HiddenData[macOS]` | 扩展属性和资源分支 |
| `Core.CommandTitles.HiddenData[linux]` | 扩展属性 |
| `Core.CommandTitles.FileRecord` | 文件系统详细信息… |
| `Core.CommandTitles.Reveal[windows]` | 在文件资源管理器中显示 |
| `Core.CommandTitles.Reveal[macOS]` | 在文件管理器中显示 |
| `Core.CommandTitles.Reveal[linux]` | 在文件管理器中显示 |
| `Core.CommandTitles.Checksum` | 计算校验和… |
| `Core.CommandTitles.Pack` | 压缩为压缩文件… |
| `Core.CommandTitles.Unpack` | 解压缩… |
| `Core.CommandTitles.TestArchive` | 测试压缩文件的完整性 |
| `Core.CommandTitles.Undo` | 撤销上次操作… |
| `Core.CommandTitles.StorageAttributes` | NTFS 压缩… |
| `Core.CommandTitles.EfsFileBackup` | 备份 EFS 密钥… |
| `Core.CommandTitles.BulkRename` | 批量重命名… |
| `Core.CommandTitles.RemoveFromSet` | 从集合中移除（保留项目） |
| `Core.CommandTitles.DiskSpace` | 磁盘使用情况… |
| `Core.CommandTitles.FindDeleted` | 恢复已删除的文件… |
| `Core.CommandTitles.OpenAdministratorWindow` | 以管理员身份打开 FileCat… |
| `Core.CommandTitles.Exit` | 退出 |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#other` | {count} 个警告 |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | 图像 |
| `Core.Inspect.Format` | 格式 |
| `Core.Inspect.Dimensions` | 尺寸 |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} 像素 |
| `Core.Inspect.Pixels` | 像素数 |
| `Core.Inspect.CountPixels#other` | {count} 像素 |
| `Core.Inspect.ValueMegapixels` | {value} 百万像素 |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | 无法从文件头读取尺寸。 |
| `Core.Inspect.Color` | 颜色 |
| `Core.Inspect.Grayscale` | 灰度 |
| `Core.Inspect.GrayscaleWithAlpha` | 带透明通道的灰度 |
| `Core.Inspect.RGBWithAlpha` | 带透明通道的 RGB |
| `Core.Inspect.Interlaced` | 隔行扫描 |
| `Core.Inspect.YesAdam7` | 是（Adam7） |
| `Core.Inspect.No` | 否 |
| `Core.Inspect.Animation` | 动画 |
| `Core.Inspect.CountFramesAPNG#other` | {count} 帧（APNG） |
| `Core.Inspect.ColorProfile` | 颜色配置文件 |
| `Core.Inspect.EmbeddedICCProfileName` | 嵌入的 ICC 配置文件“{name}” |
| `Core.Inspect.EmbeddedICCProfile` | 嵌入的 ICC 配置文件 |
| `Core.Inspect.Resolution` | 分辨率 |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} dpi |
| `Core.Inspect.Encoding` | 编码 |
| `Core.Inspect.Baseline` | 基线 |
| `Core.Inspect.Lossless` | 无损 |
| `Core.Inspect.Orientation` | 方向 |
| `Core.Inspect.Normal` | 正常 |
| `Core.Inspect.MirroredHorizontally` | 水平镜像 |
| `Core.Inspect.Rotated90Clockwise` | 顺时针旋转 90° |
| `Core.Inspect.EXIFBlockCouldNotRead` | 无法读取 EXIF 数据块。 |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | 将“{name}”复制到 {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | 将 {count} 个项目复制到 {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | 将“{name}”移动到回收站 |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | 将“{name}”移动到废纸篓 |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | 将 {count} 个项目移动到回收站 |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | 将 {count} 个项目移动到废纸篓 |
| `Core.JobTitles.DeleteNamePermanently` | 永久删除“{name}” |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | 永久删除 {count} 个项目 |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | 该项目正由其他程序或窗口使用（例如打开的查看器或编辑器，或防病毒扫描）。 |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | 拒绝访问。如果目标是受保护的文件夹，Windows 的“文件夹限制访问”功能可能正在阻止 FileCat。 |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | 云存储提供商（例如 OneDrive）不可用，因此无法读取这个仅联机可用的文件。 |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | 该文件已加密（EFS），而目标无法保持其加密状态。 |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | 未删除：此位置没有回收站（网络共享和大多数可移动驱动器均如此）。未更改任何内容。 |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | 未删除：此位置没有可用的废纸篓（某些网络位置和可移动位置没有废纸篓）。未更改任何内容。 |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | 已从回收站还原“{path}”。 |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | 已从废纸篓还原“{path}”。 |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | 该项目已移动到回收站，但其在回收站中的位置未知。在回收站中查看该项目。 |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | 该项目已移动到废纸篓，但其在废纸篓中的位置未知。在废纸篓中查看该项目。 |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a}和 {b} |
| `Core.Lists.ListAndEnd` | {a}和 {b} |
| `Core.Lists.AndCountMore#other` | 另有 {count} 个 |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}：{value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | 正在规划 |
| `Core.Names.JobStateName[queued]` | 已排队 |
| `Core.Names.JobStateName[running]` | 正在运行 |
| `Core.Names.JobStateName[awaitingDecision]` | 正在等待决定 |
| `Core.Names.JobStateName[pausing]` | 正在暂停 |
| `Core.Names.JobStateName[paused]` | 已暂停 |
| `Core.Names.JobStateName[stopping]` | 正在停止 |
| `Core.Names.JobStateName[canceled]` | 已取消 |
| `Core.Names.JobStateName[interrupted]` | 已中断 |
| `Core.Names.JobStateName[reconciliation]` | 正在核对 |
| `Core.Names.JobStateName[completed]` | 已完成 |
| `Core.Names.JobStateName[completedWithIssues]` | 已完成，但有问题 |
| `Core.Names.JobStateName[failed]` | 失败 |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#other` | {count} 字节 |
| `Core.Units.UnknownSize` | 未知大小 |
| `Core.Units.RateBelowOne` | \<1 字节/秒 |
| `Core.Units.RateBytes` | {value} 字节/秒 |
| `Core.Units.Rate` | {size}/秒 |
| `Core.Units.DurationMinS` | {m} 分钟 {s} 秒 |
| `Core.Units.DurationHMin` | {h} 小时 {m} 分钟 |
| `Core.Units.Seconds#other` | {count} 秒 |
| `Core.Units.TimeAFewSeconds` | 几秒钟 |
| `Core.Units.TimeAbout` | 约 {duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} 分钟 |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat - 管理员窗口 |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | FileCat 无法限制其管理员启动器从何处加载代码。未启动任何程序。 |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | FileCat 的管理员启动器无法找到其自身所在的文件夹。未启动任何程序。 |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | FileCat 的管理员启动器无法从其环境中移除 .NET 运行时设置。未启动任何程序。 |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | FileCat 无法以管理员身份启动 {path}（Windows 错误 {code}）。如果该文件缺失，重新安装 FileCat。 |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | FileCat 的管理员启动器无法启动 FileCat。未运行任何程序。 |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | 创建桌面快捷方式 |
| `Setup.Desktop.Shortcuts` | 快捷方式： |
| `Setup.Desktop.StartFileCat` | 启动 FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | 适用于 ARM64 的 FileCat 安装程序需要 Windows 11。 |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | FileCat 安装程序需要 Windows 10 版本 1607 或更高版本，或者 Windows Server 2016 或更高版本。 |
| `Setup.Desktop.ClosingFileCat` | 正在关闭 FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat 仍在运行 |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | 它可能正在询问有关正在运行的操作或未保存的更改的问题。在 FileCat 中作答，然后选择“再次检查”。 |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | “结束 FileCat”会立即停止其正在运行的操作，未保存的更改将丢失。 |
| `Setup.Desktop.CheckAgain` | 再次检查 |
| `Setup.Desktop.EndFileCat` | 结束 FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | 为新打开的终端将 filecat-tui 添加到 {variable} |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | 选择不涉及链接或目录联接的本地安装文件夹。 |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | 关闭已安装的 FileCat Terminal 及其压缩文件工作进程，然后重试安装。 |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | 文件管理器 |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | 内置查看器和文件恢复功能的多面板文件管理器 |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} 编辑/审阅提交   {f4} 编辑器   {f5} 保存副本   {f8} 放弃   {esc} 保留编辑` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} 审阅  {f4} 编辑  {f5} 存副本  {f8} 放弃  {esc} 保留` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} 解锁   {backspace} 删除字符   {ctrlU} 清空   {esc} 保留编辑` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} 解锁  {backspace} 删除字符  {ctrlU} 清空  {esc} 保留` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} 压缩  {f2} 格式  {f3} 路径  {pgUp}/{pgDn} 详细信息  {ctrlU} 清空  {esc} 取消` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} 压缩  {f2} 格式  {f3} 路径  {esc} 取消` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} 隐藏的标记项   {pgUp}/{pgDn} 所选项目   输入 {word} 后按 {enter}   {esc} 保持压缩文件不变` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} 隐藏的标记项   输入 {word} 后按 {enter}   {esc} 保持压缩文件不变` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} 隐藏项  输入 {word} 后按 {enter}  {esc} 保留` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} 应用筛选器   {up}/{down} 历史记录   {ctrlU} 清空文本   {esc} 取消` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} 应用  {up}/{down} 历史记录  {ctrlU} 清空  {esc} 取消` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} 停在此处   {ctrlU} 清空   {esc} 返回原位置` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} 停留  {ctrlU} 清空  {esc} 返回` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} 打开  {backspace} 上级  {f3} 查看  {tab} 面板  {f1} 帮助  {f10} 退出` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} 打开  {backspace} 上级  {f3} 查看  {tab} 面板  {f10} 退出` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} 打开  {backspace} 上级  {f3} 查看  {f10} 退出` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} 打开  {backspace} 上  {f10} 退出` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} 章节  {up}/{down} 行  {pgUp}/{pgDn} 页  {slash} 查找  {question} 反向查找  {n}/{shiftN} 匹配项  {k} 按键  {t} 主题  {esc} 返回` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} 章节  {pgUp}/{pgDn} 页  {slash}{question} 查找  {n}/{shiftN}  {k} 按键  {t} 主题  {esc} 返回` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} 章节  {slash}{question} 查找  {k} 按键  {t} 主题  {esc} 返回` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} 章节  {slash}{question} 查找  {k} 按键  {esc} 返回` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} 滚动  {home}/{end}  {slash} 查找  {n}/{shiftN} 匹配项  {colon} 转到行` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} 查找  {n}/{shiftN} 匹配项  {colon} 转到行` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} 查找  {n}/{shiftN} 匹配项  {colon} 转到` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} 查找  {n}/{shiftN} 匹配项` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} 查找` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} 操作  {c} 审阅压缩文件的确切清理内容  {pgUp}/{pgDn} 证据  {esc} 返回` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} 操作  {c} 审阅清理  {pgUp}/{pgDn} 证据  {esc} 返回` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} 操作  {c} 清理  {pgUp}/{pgDn} 证据  {esc} 返回` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} 操作  {up}/{down} 源项目  {r} 检查当前状态  {pgUp}/{pgDn} 详细信息  {esc} 返回` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} 操作  {up}/{down} 源项目  {r} 检查  {pgUp}/{pgDn} 详细信息  {esc} 返回` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} 操作  {up}/{down} 源项目  {r} 检查  {esc} 返回` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `输入 {word} 后按 {enter}   {pgUp}/{pgDn} 滚动   {esc} 保留` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `输入 {word} 后按 {enter}   {esc} 保留` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | filecat-tui 需要交互式终端。通过 SSH 使用时，用 {ssh} 分配伪终端。 |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui：{variable} 未设置为可用的终端类型；根据所用终端设置该变量（例如 {example}），然后重新启动。 |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui：{elevated} 以默认设置启动，并拒绝 {profile}、{data}、{choosedir} 和 {theme}。 |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui：另一个 FileCat 会话正在为此帐户更改文件；最多等待 {wait}（{ctrlC} 可取消）。 |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | 在面板中，{f1} 列出所有按键，{f10} 退出。 |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} 转到  1-9 转到  {a} 添加此文件夹  {d} 移除  {esc} 返回` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} 去  {a} 添加  {d} 移除  {esc} 返回` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} 在设备上创建   {ctrlU} 清空   {esc} 取消` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} 创建   {esc} 取消` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} 永久删除  {f3} 完整路径  {esc} 取消` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} 删除  {f3} 路径  {esc} 取消` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | 永久删除 |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | 移动到回收站 |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | 移动到废纸篓 |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | 要永久删除，输入 {word}，然后按 {enter}。 |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | 严格按已审阅的内容删除；不保留副本。链接只删除其本身，绝不跟随。 |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | 不保留副本。链接只删除其本身，绝不跟随。 |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | 该项目将移动到其所在文件系统的回收站。不会删除任何内容。 |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | 该项目将移动到回收站；不会删除任何内容。 |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | 该项目将移动到其所在文件系统的废纸篓。不会删除任何内容。 |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | 该项目将移动到废纸篓；不会删除任何内容。 |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | 目前已统计其中 {count} 个项目；正在读取 |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | 自本次审阅以来，文件夹或选择已发生变化：先按 {esc}，再按 {review} 重新审阅。 |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} 永久删除   {f4} 隐藏的标记项   {up}/{down} {pgUp}/{pgDn} 滚动   {esc} 取消` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} 永久删除  {f4} 隐藏的标记项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} 永久删除  {f4} 隐藏项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} 删除  {f4} 隐藏项  {up}/{down} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} 移动到回收站   {f4} 隐藏的标记项   {up}/{down} {pgUp}/{pgDn} 滚动   {esc} 取消` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} 移动到回收站  {f4} 隐藏项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} 回收站  {f4} 隐藏项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} 回收站  {f4} 隐藏项  {up}/{down} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} 移动到废纸篓   {f4} 隐藏的标记项   {up}/{down} {pgUp}/{pgDn} 滚动   {esc} 取消` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} 移动到废纸篓  {f4} 隐藏项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} 废纸篓  {f4} 隐藏项  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} 废纸篓  {f4} 隐藏项  {up}/{down} 滚动  {esc} 取消` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} 重命名  {up}/{down}/{tab} 字段  {space} 切换  {esc} 取消` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} 重命名  {tab} 字段  {space} 切换  {esc} 取消` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} 重命名  {tab} 字段  {esc} 取消` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} 所有类型或 SHA-256  {up}/{down} 选择  {f5} 复制哈希  {ctrlU} 清空  {esc} 返回` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} 哈希  {up}/{down} 选择  {f5} 复制哈希  {ctrlU} 清空  {esc} 返回` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} 哈希  {up}/{down} 选择  {f5} 复制  {esc} 返回` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} 哈希  {f5} 复制  {esc} 返回` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} 创建  {f2} 类型  {f3} 相对路径  {pgUp}/{pgDn} 列表  {esc} 取消` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} 创建  {f2} 类型  {f3} 相对路径  {esc} 取消` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} 创建  {f2} 类型  {esc} 取消` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} 重新读取   {up}/{down} & {pgUp}/{pgDn} 滚动   {esc} 属性` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} 重读  {up}/{down} {pgUp}/{pgDn} 滚动  {esc} 属性` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} 重读  {up}/{down} 滚动  {esc} 属性` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} 选择  {enter} 检查  {r} 重新扫描  {esc} 面板` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} 选择  {enter} 检查  {r} 重新扫描  {esc} 面板` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | 此操作无法撤销：输入 {word}，然后按 {enter}。 |
| `Terminal.Session.TypeWord` | 输入 {word} \> |
| `Terminal.Session.Delete` | delete |
| `Terminal.Session.Replace` | replace |
| `Terminal.Session.Discard` | discard |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `输入 筛选   {enter} 运行所选项   {up}/{down} 选择   {pgUp}/{pgDn} 滚动   {esc} 面板` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} 运行  {up}/{down} 选择  {pgUp}/{pgDn} 滚动  {esc} 面板` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} 运行  {up}/{down} 选择  {esc} 面板` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} 预览  {enter} 保留并保存  {esc} 取消` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} 预览  {enter} 保存  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} 附加数据   {m} 模式   {l} ACL   {r} 重新读取   {up}/{down} 滚动   {esc} 面板` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} 附加  {m} 模式  {l} ACL  {r} 重读  {up}/{down} 滚动  {esc} 面板` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} 差异  {pgUp}/{pgDn} 行  {tab} 文本/十六进制  {p} 路径  {esc} 返回` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} 差异  {pgUp}/{pgDn} 行  {tab} 文本/十六进制  {p} 路径  {esc} 返回` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} 差异  {pgUp}/{pgDn} 行  {tab} 模式  {p} 路径  {esc} 返回` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} 差异  {tab} 模式  {p} 路径  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} 模式  {c} 制表符  {p} 路径  {esc} 返回` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} 模式  {p} 路径  {esc} 返回` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} 模式  {p} 路径  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} 完成保存  {b} 回滚字节  {esc} 离开并保留操作日志` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} 完成  {b} 回滚  {esc} 离开并保留操作日志` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `方向键/HJKL 移动  {pgUp}/{pgDn} 翻页  {g} 转到  {e} 编辑  {u} 撤销  {y} 重做` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `方向键 移动  {pgUp}/{pgDn} 翻页  {g} 转到  {e} 编辑  {u} 撤销  {y} 重做` |

### 12. Hebrew (he)

Plural categories of the language: `#one`, `#two`, `#other`. An entry without a translation is marked —.

#### FileCat.App — Counts

| ID | Translation |
|---|---|
| `App.Counts.CountFiles#one` | קובץ אחד |
| `App.Counts.CountFiles#two` | שני קבצים |
| `App.Counts.CountFiles#other` | {count} קבצים |
| `App.Counts.CountFolders#one` | תיקיה אחת |
| `App.Counts.CountFolders#two` | שתי תיקיות |
| `App.Counts.CountFolders#other` | {count} תיקיות |

#### FileCat.App — Find

| ID | Translation |
|---|---|
| `App.Find.Files` | \_קבצים |
| `App.Find.Find` | \_חיפוש |

#### FileCat.App — MainMenuModel

| ID | Translation |
|---|---|
| `App.MainMenuModel.File` | \_קובץ |
| `App.MainMenuModel.Mark` | \_סימון |
| `App.MainMenuModel.Navigate` | \_ניווט |
| `App.MainMenuModel.Commands` | \_פקודות |
| `App.MainMenuModel.Panels` | \_חלוניות |
| `App.MainMenuModel.View` | \_תצוגה |
| `App.MainMenuModel.Tools` | \_כלים |
| `App.MainMenuModel.Help` | \_עזרה |
| `App.MainMenuModel.Archives` | \_ארכיונים |
| `App.MainMenuModel.Inspect` | \_בחינה |
| `App.MainMenuModel.WorkingSets` | \_ערכות עבודה |
| `App.MainMenuModel.Registry` | \_רישום המערכת |
| `App.MainMenuModel.Arrange` | \_סידור |

#### FileCat.App — MainWindow

| ID | Translation |
|---|---|
| `App.MainWindow.PanelNumberPathKey` | אל חלונית {number}: {path} ({key}) |
| `App.MainWindow.PanelNumberPath` | אל חלונית {number}: {path} |
| `App.MainWindow.CurrentDestination` | היעד הנוכחי. |
| `App.MainWindow.BackHistory` | היסטוריית התיקיות הקודמות |
| `App.MainWindow.ForwardHistory` | היסטוריית התיקיות הבאות |
| `App.MainWindow.FocusReturnedItem` | המוקד חזר אל {item} |

#### FileCat.App — OperationCenter

| ID | Translation |
|---|---|
| `App.OperationCenter.StopsAtNextSafeStepCompleted` | עוצר בשלב הבטוח הבא; שלבים שהושלמו נשמרים |
| `App.OperationCenter.Preparing[preparing]` | מכין |
| `App.OperationCenter.Preparing[readingArchive]` | קורא את הארכיון |
| `App.OperationCenter.Preparing[rebuilding]` | בונה מחדש |
| `App.OperationCenter.Preparing[checking]` | בודק |
| `App.OperationCenter.Preparing[saving]` | שומר |
| `App.OperationCenter.Preparing[finishingSafely]` | מסיים בבטחה |
| `App.OperationCenter.DoneTotalItems#one` | {done} מתוך פריט אחד |
| `App.OperationCenter.DoneTotalItems#two` | {done} מתוך שני פריטים |
| `App.OperationCenter.DoneTotalItems#other` | {done} מתוך {total} פריטים |
| `App.OperationCenter.EstimatingTimeLeft` | מעריך את הזמן שנותר… |
| `App.OperationCenter.CountNotProcessed#one` | {count} לא טופל |
| `App.OperationCenter.CountNotProcessed#two` | {count} לא טופלו |
| `App.OperationCenter.CountNotProcessed#other` | {count} לא טופלו |
| `App.OperationCenter.MovingRecycleBin[recycleBin]` | מעביר לסל המיחזור |
| `App.OperationCenter.MovingRecycleBin[trash]` | מעביר לפח האשפה |
| `App.OperationCenter.VerifyingPercent` | מאמת, {percent} |
| `App.OperationCenter.RecoveryStatusAvailableWhenActionStarts` | מצב השחזור זמין כאשר פעולה מתחילה. |
| `App.OperationCenter.RecoveryActionStatusUnavailableReviewOperation` | מצב פעולת השחזור לא זמין. יש לבדוק את הפעולה ואת היומן. |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#one` | בעיה חדשה; {total} בסך הכול. האחרונה: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#two` | שתי בעיות חדשות; {total} בסך הכול. האחרונה: {detail} |
| `App.OperationCenter.CountNewIssuesTotalTotalLatest#other` | {count} בעיות חדשות; {total} בסך הכול. האחרונה: {detail} |
| `App.OperationCenter.LatestDetailsExceedRetentionLimitSee` | הפרטים האחרונים חורגים ממגבלת השמירה; ראו את מספר הבעיות. |
| `App.OperationCenter.IssueDetailsUnavailable` | פרטי הבעיה לא זמינים. |

#### FileCat.App — OperationDialogs

| ID | Translation |
|---|---|
| `App.OperationDialogs.Copy[copy]` | העתקה |
| `App.OperationDialogs.Copy[move]` | העברה |
| `App.OperationDialogs.Copy2[copy]` | העתקה |
| `App.OperationDialogs.Copy2[move]` | העברה |
| `App.OperationDialogs.CopyNameSize[copy]` | העתקת הקובץ "{name}" ({size}) |
| `App.OperationDialogs.CopyNameSize[move]` | העברת הקובץ "{name}" ({size}) |
| `App.OperationDialogs.CopyCountItems[copy]#one` | העתקת פריט אחד |
| `App.OperationDialogs.CopyCountItems[copy]#two` | העתקת שני פריטים |
| `App.OperationDialogs.CopyCountItems[copy]#other` | העתקת {count} פריטים |
| `App.OperationDialogs.CopyCountItems[move]#one` | העברת פריט אחד |
| `App.OperationDialogs.CopyCountItems[move]#two` | העברת שני פריטים |
| `App.OperationDialogs.CopyCountItems[move]#other` | העברת {count} פריטים |
| `App.OperationDialogs.To` | אל: |
| `App.OperationDialogs.PanelNumber` | אל (חלונית {number}): |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[copy]` | אין חלונית יעד. יש להקליד את התיקיה שאליה להעתיק. |
| `App.OperationDialogs.ThereNoTargetPanelTypeFolder[move]` | אין חלונית יעד. יש להקליד את התיקיה שאליה להעביר. |
| `App.OperationDialogs.EnterDestinationFolder` | יש להזין תיקיית יעד. |
| `App.OperationDialogs.Destination` | יעד |
| `App.OperationDialogs.CabinetDigitallySignedChangeRemovesSignature` | קובץ CAB זה חתום דיגיטלית. השינוי מסיר את החתימה הדיגיטלית שלו; הפעולה מבקשת אישור לכך לפני שהיא בונה מחדש את קובץ ה-CAB. |
| `App.OperationDialogs.AskEachTime` | שאלה בכל פעם |
| `App.OperationDialogs.SkipExisting` | דילוג על פריטים קיימים |
| `App.OperationDialogs.Replace` | החלפה |
| `App.OperationDialogs.ReplaceIfNewer` | החלפה אם חדש יותר |
| `App.OperationDialogs.KeepBothRenameCopy` | שמירת שניהם: שינוי שם העותק |
| `App.OperationDialogs.SizeMetadataFast` | גודל ומטא-נתונים (מהיר) |
| `App.OperationDialogs.AllFilesMaskEgCsaxamlTest` | כל הקבצים (מסכה, לדוגמה {ltr:\*.cs;\*.axaml\|\*Test\*}) |
| `App.OperationDialogs.Unlimited` | ללא הגבלה |
| `App.OperationDialogs.IfItemAlreadyExists` | אם פריט כבר קיים: |
| `App.OperationDialogs.Verification` | אימות: |
| `App.OperationDialogs.SpeedLimitMBS` | מגבלת מהירות (MB/שנ׳): |
| `App.OperationDialogs.Options` | אפשרויות |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#one` | הכללת פריט מסומן אחד המוסתר על ידי המסנן |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#two` | הכללת שני פריטים מסומנים המוסתרים על ידי המסנן |
| `App.OperationDialogs.IncludeCountMarkedItemsHiddenBy#other` | הכללת {count} פריטים מסומנים המוסתרים על ידי המסנן |
| `App.OperationDialogs.EnterStartsNowQueueWaitsOther` | {enter} מתחיל מיד · "הוספה לתור" ממתינה לפעולות אחרות באותו כונן · היעד קבוע מרגע ההתחלה |
| `App.OperationDialogs.AnotherAppCanChangeRemoteFile` | יישום אחר יכול לשנות את הקובץ המרוחק הזה לאחר הבדיקה הסופית של FileCat. אם תבחרו באפשרות "החלפה", אותו שינוי חדש יותר עלול לאבוד. כדי לשמור על היעד הזה, בחרו באפשרות "שמירת שניהם: שינוי שם העותק". |
| `App.OperationDialogs.Cancel` | ביטול |
| `App.OperationDialogs.Queue` | הוספה לתור |
| `App.OperationDialogs.CheckingDestination` | בודק את היעד… |
| `App.OperationDialogs.DeleteNamePermanentlyCannotUndone` | האם למחוק את "{name}" לצמיתות? אין אפשרות לביטול הפעולה. |
| `App.OperationDialogs.MoveNameRecycleBin[recycleBin]` | האם להעביר את "{name}" לסל המיחזור? |
| `App.OperationDialogs.MoveNameRecycleBin[trash]` | האם להעביר את "{name}" לפח האשפה? |
| `App.OperationDialogs.TheseOriginalItemsAtTheirLocations` | אלה הפריטים המקוריים במיקומיהם ולא רק רשומות בערכת התוצאות. כדי להוציא אותם מהערכה בלבד, יש להשתמש בפקודה "הסרה מערכת התוצאות". |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#one` | מחיקה גם של פריט מסומן אחד המוסתר כעת על ידי המסנן |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#two` | מחיקה גם של שני פריטים מסומנים המוסתרים כעת על ידי המסנן |
| `App.OperationDialogs.AlsoDeleteCountMarkedItemsCurrently#other` | מחיקה גם של {count} פריטים מסומנים המוסתרים כעת על ידי המסנן |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#one` | לא ניתן להעביר פריט אחד לסל המיחזור: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#two` | לא ניתן להעביר שני פריטים לסל המיחזור: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[recycleBin]#other` | לא ניתן להעביר {count} פריטים לסל המיחזור: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#one` | לא ניתן להעביר פריט אחד לפח האשפה: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#two` | לא ניתן להעביר שני פריטים לפח האשפה: |
| `App.OperationDialogs.CountItemsCannotGoRecycleBin[trash]#other` | לא ניתן להעביר {count} פריטים לפח האשפה: |
| `App.OperationDialogs.LeaveThoseItemsUntouched` | השארת פריטים אלה ללא שינוי |
| `App.OperationDialogs.DeletePermanently` | מחיקה לצמיתות |
| `App.OperationDialogs.DeletePermanently2` | מחיקה לצמיתות |
| `App.OperationDialogs.Delete` | מחיקה |
| `App.OperationDialogs.NameAlreadyExistsFolder` | הפריט "{name}" כבר קיים בתיקיה {folder}. |
| `App.OperationDialogs.ExistingItemWillKeptFolderAs` | הפריט הקיים יישמר בתיקיה זו בשם "{name}". |
| `App.OperationDialogs.Replace2` | החלפה |
| `App.OperationDialogs.ShowSpeedHistory` | הצגת היסטוריית המהירות |
| `App.OperationDialogs.HideSpeedHistory` | הסתרת היסטוריית המהירות |

#### FileCat.App — Operations

| ID | Translation |
|---|---|
| `App.Operations.TheseItemsCannotRecycled#one` | לא ניתן למחזר פריט זה. |
| `App.Operations.TheseItemsCannotRecycled#two` | לא ניתן למחזר פריטים אלה. |
| `App.Operations.TheseItemsCannotRecycled#other` | לא ניתן למחזר פריטים אלה. |
| `App.Operations.DeleteSummaryPermanently` | האם למחוק {summary} לצמיתות? |
| `App.Operations.DeviceNotRespondingOtherDrivesKeep` | הכונן {device} אינו מגיב. כוננים אחרים ממשיכים לפעול; הפעולות שלו יימשכו כשישוב להגיב. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#one` | פריט מסומן אחד המוסתר מחלונית זו אינו נכלל. כדי לכלול אותו, יש לנקות את החיפוש המהיר. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#two` | שני פריטים מסומנים המוסתרים מחלונית זו אינם נכללים. כדי לכלול אותם, יש לנקות את החיפוש המהיר. |
| `App.Operations.CountMarkedItemsHiddenFromPanel#other` | {count} פריטים מסומנים המוסתרים מחלונית זו אינם נכללים. כדי לכלול אותם, יש לנקות את החיפוש המהיר. |
| `App.Operations.RemovedCountItemsFromResultSet#one` | הוסר פריט אחד מערכת התוצאות. דבר לא נמחק. |
| `App.Operations.RemovedCountItemsFromResultSet#two` | הוסרו שני פריטים מערכת התוצאות. דבר לא נמחק. |
| `App.Operations.RemovedCountItemsFromResultSet#other` | הוסרו {count} פריטים מערכת התוצאות. דבר לא נמחק. |
| `App.Operations.CopiedCountUNCPathsClipboard#one` | הועתק נתיב UNC אחד אל הלוח. |
| `App.Operations.CopiedCountUNCPathsClipboard#two` | הועתקו שני נתיבי UNC אל הלוח. |
| `App.Operations.CopiedCountUNCPathsClipboard#other` | הועתקו {count} נתיבי UNC אל הלוח. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#one` | FileCat מבצע פעולת קבצים אחת; יציאה מהחשבון תקטע אותה ו-FileCat יבדוק אותה בהפעלה הבאה. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#two` | FileCat מבצע שתי פעולות קבצים; יציאה מהחשבון תקטע אותן ו-FileCat יבדוק אותן בהפעלה הבאה. |
| `App.Operations.FileCatRunningCountFileOperationsSigning#other` | FileCat מבצע {count} פעולות קבצים; יציאה מהחשבון תקטע אותן ו-FileCat יבדוק אותן בהפעלה הבאה. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#one` | בעורך הקס אחד יש שינויים שלא נשמרו. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#two` | בשני עורכי הקס יש שינויים שלא נשמרו. |
| `App.Operations.CountHexEditorsHaveUnsavedChanges#other` | ב-{count} עורכי הקס יש שינויים שלא נשמרו. |
| `App.Operations.TitleFailedSummaryOperationsShowsDetails` | {title}: הפעולה נכשלה – {summary} (לפרטים: {operations}) |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#one` | בודק פריט אחד עבור סל המיחזור… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#two` | בודק שני פריטים עבור סל המיחזור… |
| `App.Operations.CheckingCountItemsRecycleBin[recycleBin]#other` | בודק {count} פריטים עבור סל המיחזור… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#one` | בודק פריט אחד עבור פח האשפה… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#two` | בודק שני פריטים עבור פח האשפה… |
| `App.Operations.CheckingCountItemsRecycleBin[trash]#other` | בודק {count} פריטים עבור פח האשפה… |
| `App.Operations.DriveLetter` | כונן {letter} |

#### FileCat.App — Services

| ID | Translation |
|---|---|
| `App.Services.LeftLeft` | עוד {left} |

#### FileCat.Core — Analysis

| ID | Translation |
|---|---|
| `Core.Analysis.FileCatDiskSpaceReport` | דוח שטח דיסק של FileCat |
| `Core.Analysis.CapturedFilteredView[filteredView]` | תצוגה מסוננת שנלכדה |
| `Core.Analysis.CapturedFilteredView[selectedRows]` | שורות נבחרות שנלכדו |
| `Core.Analysis.CapturedFilteredView[entireResult]` | התוצאה המלאה ללא סינון |
| `Core.Analysis.CapturedScope` | ההיקף שנלכד |
| `Core.Analysis.ObservedUTC` | זמן התצפית ({ltr:UTC}) |
| `Core.Analysis.MetricMetric` | מדד: {metric}. |
| `Core.Analysis.FileSize[fileSize]` | גודל קובץ |
| `Core.Analysis.FileSize[uniqueFileSize]` | גודל קבצים ייחודיים |
| `Core.Analysis.FileSize[onDisk]` | בדיסק – מדווח |
| `Core.Analysis.FileSize[files]` | קבצים |
| `Core.Analysis.LogicalBytesPerObservedFilePath[fileSize]` | בייטים לוגיים לכל נתיב קובץ שנצפה; כינויים עשויים להיספר יותר מפעם אחת. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[uniqueFileSize]` | זהות קובץ מאומתת נספרת פעם אחת בתוך ההיקף; זהות לא מאומתת מופיעה בנפרד. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[onDisk]` | הקצאה שדווחה על ידי הספק, על בסיסים תואמים; אין זה שטח בלעדי או שטח שמובטח כי ניתן לפנותו. |
| `Core.Analysis.LogicalBytesPerObservedFilePath[files]` | נתיבי קבצים שנצפו; כיסוי לא ידוע של מרחב השמות מופיע בנפרד. |
| `Core.Analysis.TraversalCompleteUnderCapturedPolicy` | המעבר הושלם לפי המדיניות שנלכדה |
| `Core.Analysis.PARTIALOBSERVATIONSNotCompleteInventory` | תצפיות חלקיות – אין זה מצאי מלא |
| `Core.Analysis.Freshness` | עדכניות |
| `Core.Analysis.Observed[observed]` | נצפה |
| `Core.Analysis.Observed[possiblyStale]` | ייתכן שאינו עדכני |
| `Core.Analysis.Observed[sourceUnavailable]` | המקור לא זמין |
| `Core.Analysis.Observed[identityMismatch]` | אי-התאמה בזהות |
| `Core.Analysis.NamesLocatorsSourceIdentifiersOmitted` | שמות, מאתרים ומזהי מקור הושמטו. |
| `Core.Analysis.SensitiveDisplayedLocationsIncludedRawIdentities` | מיקומים מוצגים רגישים נכללים; זהויות ושמות גולמיים זמינים רק במצאי {ltr:.fcdsa} מלא. |
| `Core.Analysis.IncludesPrivilegedDerivedObservations` | כולל תצפיות שהתקבלו בהרשאות מוגברות. |
| `Core.Analysis.FolderRollupsOverlapDoNotSum` | סיכומי התיקיות חופפים: אין לסכם שורות אב ושורות צאצא. הקצאות משותפות וחיובים במקום אחר אינם שטח בלעדי שניתן לפנותו. מדידות לא ידועות אינן אפס. |
| `Core.Analysis.SummaryDescribesCapturedSourceScopeSelected` | הסיכום מתאר את היקף המקור שנלכד; שורות נבחרות אינן מסוכמות יחד. |
| `Core.Analysis.DisplayTextEscapedMayAbbreviatedReports` | טקסט התצוגה מקודד ברצפי בריחה ועשוי להיות מקוצר. דוחות מכילים תצפיות ולא מוצא מאומת או הרשאה לגשת למקורות המתועדים. |
| `Core.Analysis.CapturedReportRowsCount` | שורות הדוח שנלכדו: {count} |
| `Core.Analysis.InsightsNoSeparateInsightResultsCaptured` | תובנות: לא נלכדו תוצאות תובנה נפרדות עבור דוח זה. |
| `Core.Analysis.CapturedItems` | פריטים שנלכדו |
| `Core.Analysis.Item` | פריט |
| `Core.Analysis.DisplayedLocation` | מיקום מוצג |
| `Core.Analysis.MissingStates` | מצבי חוסר |
| `Core.Analysis.Caveats` | הסתייגויות |
| `Core.Analysis.ItemNumber` | פריט {number} |
| `Core.Analysis.NotCounted` | לא נספר |
| `Core.Analysis.NotMeasured` | לא נמדד |
| `Core.Analysis.NamespaceIncomplete` | מרחב השמות אינו שלם |
| `Core.Analysis.UnmeasuredEvidenceRemainsKnownValuesSubtotals` | נותרו ראיות שלא נמדדו; הערכים הידועים הם סכומי ביניים. |
| `Core.Analysis.CapturedReportExceedsFormatDetailLimits` | הדוח שנלכד חורג ממגבלות הפורמט או הפירוט שלו. יש לבחור פחות שורות לדוח המיועד לקריאה או ייצוא CSV מלא. |

#### FileCat.Core — Cab

| ID | Translation |
|---|---|
| `Core.Cab.CabinetOnePartSetCabinetsFileCat` | קובץ CAB זה הוא חלק אחד מתוך ערכה של קובצי CAB. FileCat קורא ערכה שלמה אך אינו משנה את חלקיה. |
| `Core.Cab.CabinetCanHoldAtMostLimit` | קובץ CAB יכול להכיל {limit} קבצים לכל היותר. לאחר שינוי זה יהיו בו {count}. |
| `Core.Cab.NameHadPassedTotalFilesPass#one` | בארכיון "{name}", מספר הקבצים שעברו את הבדיקה: {passed} מתוך {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#two` | בארכיון "{name}", מספר הקבצים שעברו את הבדיקה: {passed} מתוך {total}. |
| `Core.Cab.NameHadPassedTotalFilesPass#other` | בארכיון "{name}", מספר הקבצים שעברו את הבדיקה: {passed} מתוך {total}. |
| `Core.Cab.CountMoreLinesNotShown#one` | שורה אחת נוספת אינה מוצגת. |
| `Core.Cab.CountMoreLinesNotShown#two` | שתי שורות נוספות אינן מוצגות. |
| `Core.Cab.CountMoreLinesNotShown#other` | {count} שורות נוספות אינן מוצגות. |
| `Core.Cab.CabinetDigitallySignedConfirmLossSignature` | קובץ CAB זה חתום דיגיטלית. יש לאשר את אובדן החתימה הדיגיטלית שלו לפני שינויו. |

#### FileCat.Core — CommandDescriptions

| ID | Translation |
|---|---|
| `Core.CommandDescriptions.ChangeJournal` | מציג את מה שרשום ביומן השינויים של הכונן, מהחדש לישן: כל פריט שנוצר, שונה, עבר שינוי שם או נמחק, מתי ובאיזו תיקיה. {enter} עובר אל הפריט, {view} מציג את הרשומה המלאה. נדרשות הרשאות מנהל מערכת (NTFS ו-ReFS). |
| `Core.CommandDescriptions.FindDeleted` | יש לבחור כונן או תמונת דיסק: הקבצים שנמחקו שם נפתחים בכרטיסיה חדשה, להעתקה ({copy}) אל כונן אחר. |
| `Core.CommandDescriptions.ChooseTarget` | היעד של העתקה ({copy}) ושל העברה ({move}) כשיש שלוש חלוניות או יותר; גם "הגדרה כיעד" בכותרת של חלונית עושה זאת. |
| `Core.CommandDescriptions.Parent` | עולה אל התיקיה שמכילה את התיקיה הנוכחית (גם {backspace}). |
| `Core.CommandDescriptions.Copy` | מעתיק את הפריטים המסומנים (או את הפריט שתחת הסמן) אל התיקיה של חלונית היעד או אל מקום לבחירתך. |
| `Core.CommandDescriptions.Delete[recycleBin]` | מעביר את הפריטים המסומנים (או את הפריט שתחת הסמן) לסל המיחזור; למחיקה לצמיתות: {permanent}. |
| `Core.CommandDescriptions.Delete[trash]` | מעביר את הפריטים המסומנים (או את הפריט שתחת הסמן) לפח האשפה; למחיקה לצמיתות: {permanent}. |
| `Core.CommandDescriptions.HiddenData` | מציג שמות, קטגוריות ואורכים זמינים של נתונים משלימים. {view} קורא ערך שנבחר, {copy} מייצא בחירה מותרת ו-{delete} מבקש מחיקה. מצאי תכונות מורחבות ב-Windows דורש אישור מפורש. |
| `Core.CommandDescriptions.ToggleDriveButtons` | מציג או מסתיר את הלחצנים שמעל כל חלונית, הפותחים בלחיצה אחת כונן, את "מחשב זה", תיקיה מיוחדת, סימניה או שרת שמור: כל מה ש-{locationMenuSource} ו-{locationMenuTarget} מציעים. |
| `Core.CommandDescriptions.Help` | עיון בפקודות ובמקשים הנוכחיים שלהן; כדי להקצות מקש, יש להקיש {f2} בשורה שנבחרה. |
| `Core.CommandDescriptions.CountFolderSizes` | מחשב ברקע את הגדלים של התיקיות המסומנות (או של התיקיה שתחת הסמן); שורת המצב מסכמת אותם. {esc} עוצר את החישוב. |

#### FileCat.Core — CommandKeyBar

| ID | Translation |
|---|---|
| `Core.CommandKeyBar.View` | הצגה |
| `Core.CommandKeyBar.ViewAlternate` | הקס |
| `Core.CommandKeyBar.Edit` | עריכה |
| `Core.CommandKeyBar.EditNew` | קובץ חדש |
| `Core.CommandKeyBar.Copy` | העתקה |
| `Core.CommandKeyBar.Move` | העברה |
| `Core.CommandKeyBar.MakeDirectory` | תיקיה חדשה |
| `Core.CommandKeyBar.Delete` | מחיקה |
| `Core.CommandKeyBar.DeletePermanent` | מחיקה! |
| `Core.CommandKeyBar.Exit` | יציאה |

#### FileCat.Core — CommandKeywords

| ID | Translation |
|---|---|
| `Core.CommandKeywords.OpenAdministratorWindow` | מנהל מערכת;מנהל;אדמין;העלאת רמת הרשאה;הרשאות מנהל;הפעלה כמנהל;UAC;admin;elevate;run as |
| `Core.CommandKeywords.FindDeleted` | שחזור;לשחזר;שחזור קבצים;ביטול מחיקה;שחזור קבצים שנמחקו;קבצים אבודים;קבצים שנמחקו;חיפוש קבצים שנמחקו;תמונת דיסק;סריקת כונן;recover;undelete;restore |
| `Core.CommandKeywords.Settings` | הגדרות;אפשרויות;העדפות;תצורה;קביעת תצורה;עמודות;settings;options;preferences;config |
| `Core.CommandKeywords.Pack` | zip;cab;דחיסה;לדחוס;כיווץ;יצירת ארכיון;ארכיון;compress |
| `Core.CommandKeywords.Delete` | מחיקה;למחוק;הסרה;אשפה;פח האשפה;סל המיחזור;delete;remove |
| `Core.CommandKeywords.DeletePermanent` | מחיקה לצמיתות;למחוק לצמיתות;הסרה לצמיתות;מחיקה סופית;wipe |

#### FileCat.Core — CommandTitles

| ID | Translation |
|---|---|
| `Core.CommandTitles.View` | הצגה |
| `Core.CommandTitles.ViewAlternate` | הצגה בהקס / מציג חלופי |
| `Core.CommandTitles.Edit` | עריכה |
| `Core.CommandTitles.EditNew` | עריכת קובץ חדש… |
| `Core.CommandTitles.Copy` | העתקה… |
| `Core.CommandTitles.Duplicate` | שכפול כאן… |
| `Core.CommandTitles.Move` | העברה / שינוי שם… |
| `Core.CommandTitles.Rename` | שינוי שם במקום |
| `Core.CommandTitles.MakeDirectory` | יצירת תיקיה… |
| `Core.CommandTitles.Delete` | מחיקה… |
| `Core.CommandTitles.DeletePermanent` | מחיקה לצמיתות… |
| `Core.CommandTitles.Open` | פתיחה |
| `Core.CommandTitles.Properties` | מאפיינים |
| `Core.CommandTitles.PermissionsOwnership` | הרשאות ובעלות… |
| `Core.CommandTitles.HiddenData[windows]` | זרמים ותכונות |
| `Core.CommandTitles.HiddenData[macOS]` | תכונות מורחבות והסתעפות משאבים |
| `Core.CommandTitles.HiddenData[linux]` | תכונות מורחבות |
| `Core.CommandTitles.FileRecord` | פרטי מערכת הקבצים… |
| `Core.CommandTitles.Reveal[windows]` | הצגה בסייר הקבצים |
| `Core.CommandTitles.Reveal[macOS]` | הצגה במנהל הקבצים |
| `Core.CommandTitles.Reveal[linux]` | הצגה במנהל הקבצים |
| `Core.CommandTitles.Checksum` | חישוב בדיקות סיכום… |
| `Core.CommandTitles.Pack` | דחיסה לארכיון… |
| `Core.CommandTitles.Unpack` | חילוץ… |
| `Core.CommandTitles.TestArchive` | בדיקת תקינות הארכיון |
| `Core.CommandTitles.Undo` | ביטול הפעולה האחרונה… |
| `Core.CommandTitles.StorageAttributes` | דחיסת NTFS… |
| `Core.CommandTitles.EfsFileBackup` | גיבוי מפתח EFS… |
| `Core.CommandTitles.BulkRename` | שינוי שם קבוצתי… |
| `Core.CommandTitles.RemoveFromSet` | הסרה מהערכה (הפריטים נשארים) |
| `Core.CommandTitles.DiskSpace` | שימוש בדיסק… |
| `Core.CommandTitles.FindDeleted` | שחזור קבצים שנמחקו… |
| `Core.CommandTitles.OpenAdministratorWindow` | פתיחת FileCat כמנהל מערכת… |
| `Core.CommandTitles.Exit` | יציאה |

#### FileCat.Core — Counts

| ID | Translation |
|---|---|
| `Core.Counts.CountWarnings#one` | אזהרה אחת |
| `Core.Counts.CountWarnings#two` | שתי אזהרות |
| `Core.Counts.CountWarnings#other` | {count} אזהרות |

#### FileCat.Core — Inspect

| ID | Translation |
|---|---|
| `Core.Inspect.Image` | תמונה |
| `Core.Inspect.Format` | פורמט |
| `Core.Inspect.Dimensions` | ממדים |
| `Core.Inspect.WidthHeightPixels` | {width} × {height} פיקסלים |
| `Core.Inspect.Pixels` | פיקסלים |
| `Core.Inspect.CountPixels#one` | פיקסל אחד |
| `Core.Inspect.CountPixels#two` | שני פיקסלים |
| `Core.Inspect.CountPixels#other` | {count} פיקסלים |
| `Core.Inspect.ValueMegapixels` | {value} מגה-פיקסל |
| `Core.Inspect.DimensionsCouldNotReadFromHeader` | לא ניתן היה לקרוא את הממדים מהכותרת. |
| `Core.Inspect.Color` | צבע |
| `Core.Inspect.Grayscale` | גוני אפור |
| `Core.Inspect.GrayscaleWithAlpha` | גוני אפור עם אלפא |
| `Core.Inspect.RGBWithAlpha` | {ltr:RGB} עם אלפא |
| `Core.Inspect.Interlaced` | שזירה |
| `Core.Inspect.YesAdam7` | כן ({ltr:Adam7}) |
| `Core.Inspect.No` | לא |
| `Core.Inspect.Animation` | הנפשה |
| `Core.Inspect.CountFramesAPNG#one` | פריים אחד ({ltr:APNG}) |
| `Core.Inspect.CountFramesAPNG#two` | שני פריימים ({ltr:APNG}) |
| `Core.Inspect.CountFramesAPNG#other` | {count} פריימים ({ltr:APNG}) |
| `Core.Inspect.ColorProfile` | פרופיל צבע |
| `Core.Inspect.EmbeddedICCProfileName` | פרופיל {ltr:ICC} מוטמע "{name}" |
| `Core.Inspect.EmbeddedICCProfile` | פרופיל {ltr:ICC} מוטמע |
| `Core.Inspect.Resolution` | רזולוציה |
| `Core.Inspect.HorizontalVerticalDpi` | {horizontal} × {vertical} {ltr:dpi} |
| `Core.Inspect.Encoding` | קידוד |
| `Core.Inspect.Baseline` | בסיסי |
| `Core.Inspect.Lossless` | ללא אובדן |
| `Core.Inspect.Orientation` | כיוון |
| `Core.Inspect.Normal` | רגיל |
| `Core.Inspect.MirroredHorizontally` | משוקף אופקית |
| `Core.Inspect.Rotated90Clockwise` | מסובב 90° בכיוון השעון |
| `Core.Inspect.EXIFBlockCouldNotRead` | לא ניתן היה לקרוא את בלוק ה-EXIF. |

#### FileCat.Core — JobTitles

| ID | Translation |
|---|---|
| `Core.JobTitles.CopyNameDestination` | העתקת הפריט "{name}" אל {destination} |
| `Core.JobTitles.CopyCountItemsDestination#one` | העתקת פריט אחד אל {destination} |
| `Core.JobTitles.CopyCountItemsDestination#two` | העתקת שני פריטים אל {destination} |
| `Core.JobTitles.CopyCountItemsDestination#other` | העתקת {count} פריטים אל {destination} |
| `Core.JobTitles.MoveNameRecycleBin[recycleBin]` | העברת הפריט "{name}" לסל המיחזור |
| `Core.JobTitles.MoveNameRecycleBin[trash]` | העברת הפריט "{name}" לפח האשפה |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#one` | העברת פריט אחד לסל המיחזור |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#two` | העברת שני פריטים לסל המיחזור |
| `Core.JobTitles.MoveCountItemsRecycleBin[recycleBin]#other` | העברת {count} פריטים לסל המיחזור |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#one` | העברת פריט אחד לפח האשפה |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#two` | העברת שני פריטים לפח האשפה |
| `Core.JobTitles.MoveCountItemsRecycleBin[trash]#other` | העברת {count} פריטים לפח האשפה |
| `Core.JobTitles.DeleteNamePermanently` | מחיקת הפריט "{name}" לצמיתות |
| `Core.JobTitles.DeleteCountItemsPermanently#one` | מחיקת פריט אחד לצמיתות |
| `Core.JobTitles.DeleteCountItemsPermanently#two` | מחיקת שני פריטים לצמיתות |
| `Core.JobTitles.DeleteCountItemsPermanently#other` | מחיקת {count} פריטים לצמיתות |

#### FileCat.Core — Jobs

| ID | Translation |
|---|---|
| `Core.Jobs.ItemUseByAnotherProgramWindow` | הפריט נמצא בשימוש על ידי תוכנית אחרת או חלון אחר (לדוגמה מציג או עורך פתוח, או סריקת אנטי-וירוס). |
| `Core.Jobs.AccessDeniedIfDestinationProtectedFolder` | הגישה נדחתה. אם היעד הוא תיקיה מוגנת, ייתכן שהתכונה "גישה מבוקרת לתיקיות" של Windows חוסמת את FileCat. |
| `Core.Jobs.CloudStorageProviderExampleOneDriveUnavailable` | ספק האחסון בענן (לדוגמה OneDrive) לא זמין ולכן לא ניתן לקרוא קובץ זה, שזמין באופן מקוון בלבד. |
| `Core.Jobs.FileEncryptedEFSDestinationCannotKeep` | הקובץ מוצפן (EFS) והיעד אינו יכול להשאיר אותו מוצפן. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[recycleBin]` | לא נמחק: במיקום זה אין סל מיחזור (שיתופי רשת ורוב הכוננים הנשלפים). דבר לא שונה. |
| `Core.Jobs.NotDeletedLocationHasNoRecycle[trash]` | לא נמחק: במיקום זה אין פח אשפה שמיש (בחלק ממיקומי הרשת והמיקומים הנשלפים אין כזה). דבר לא שונה. |
| `Core.Jobs.RestoredPathFromRecycleBin[recycleBin]` | הפריט "{path}" שוחזר מסל המיחזור. |
| `Core.Jobs.RestoredPathFromRecycleBin[trash]` | הפריט "{path}" שוחזר מפח האשפה. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[recycleBin]` | הפריט הועבר לסל המיחזור, אך מיקומו שם לא ידוע. יש לבדוק אותו בסל המיחזור. |
| `Core.Jobs.ItemMovedRecycleBinButPlace[trash]` | הפריט הועבר לפח האשפה, אך מיקומו שם לא ידוע. יש לבדוק אותו בפח האשפה. |

#### FileCat.Core — Lists

| ID | Translation |
|---|---|
| `Core.Lists.ListAndTwo` | {a} וגם {b} |
| `Core.Lists.ListAndEnd` | {a} וגם {b} |
| `Core.Lists.AndCountMore#one` | ועוד {count} |
| `Core.Lists.AndCountMore#two` | ועוד {count} |
| `Core.Lists.AndCountMore#other` | ועוד {count} |
| `Core.Lists.Parts` | {a} · {b} |
| `Core.Lists.LabelValue` | {label}: {value} |

#### FileCat.Core — Names

| ID | Translation |
|---|---|
| `Core.Names.JobStateName[planning]` | בתכנון |
| `Core.Names.JobStateName[queued]` | ממתינה בתור |
| `Core.Names.JobStateName[running]` | מתבצעת |
| `Core.Names.JobStateName[awaitingDecision]` | ממתינה להחלטה שלך |
| `Core.Names.JobStateName[pausing]` | עוברת להשהיה |
| `Core.Names.JobStateName[paused]` | בהשהיה |
| `Core.Names.JobStateName[stopping]` | נעצרת |
| `Core.Names.JobStateName[canceled]` | בוטלה |
| `Core.Names.JobStateName[interrupted]` | נקטעה |
| `Core.Names.JobStateName[reconciliation]` | בדיקת התאמה |
| `Core.Names.JobStateName[completed]` | הושלמה |
| `Core.Names.JobStateName[completedWithIssues]` | הושלמה עם בעיות |
| `Core.Names.JobStateName[failed]` | נכשלה |

#### FileCat.Core — Units

| ID | Translation |
|---|---|
| `Core.Units.SizeKB` | {value} KB |
| `Core.Units.SizeKiB` | {value} KiB |
| `Core.Units.Bytes#one` | בייט אחד |
| `Core.Units.Bytes#two` | {count} בייטים |
| `Core.Units.Bytes#other` | {count} בייטים |
| `Core.Units.UnknownSize` | גודל לא ידוע |
| `Core.Units.RateBelowOne` | פחות מבייט אחד/שנ׳ |
| `Core.Units.RateBytes` | {value} בייטים/שנ׳ |
| `Core.Units.Rate` | {size}/שנ׳ |
| `Core.Units.DurationMinS` | {m} דק׳ {s} שנ׳ |
| `Core.Units.DurationHMin` | {h} שע׳ {m} דק׳ |
| `Core.Units.Seconds#one` | שניה אחת |
| `Core.Units.Seconds#two` | שתי שניות |
| `Core.Units.Seconds#other` | {count} שניות |
| `Core.Units.TimeAFewSeconds` | כמה שניות |
| `Core.Units.TimeAbout` | כ-{duration} |
| `Core.Units.TimeRangeMin` | {low}–{high} דק׳ |

#### FileCat.Native — AdminLauncher

| ID | Translation |
|---|---|
| `Native.AdminLauncher.FileCatAdministratorWindow` | FileCat – חלון מנהל מערכת |
| `Native.AdminLauncher.FileCatCouldNotLimitWhereAdministrator` | FileCat לא הצליח להגביל את המיקומים שמהם תוכנית ההפעלה שלו כמנהל מערכת טוענת קוד. דבר לא הופעל. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotFind` | תוכנית ההפעלה כמנהל מערכת של FileCat לא הצליחה למצוא את התיקיה שלה. דבר לא הופעל. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotRemove` | תוכנית ההפעלה כמנהל מערכת של FileCat לא הצליחה להסיר מהסביבה שלה את הגדרות זמן הריצה של {ltr:.NET}. דבר לא הופעל. |
| `Native.AdminLauncher.FileCatCouldNotStartPathAs` | FileCat לא הצליח להפעיל את {path} כמנהל מערכת (שגיאת Windows {code}). אם הקובץ חסר, יש להתקין מחדש את FileCat. |
| `Native.AdminLauncher.FileCatsAdministratorLauncherCouldNotStart` | תוכנית ההפעלה כמנהל מערכת של FileCat לא הצליחה להפעיל את FileCat. דבר לא הורץ. |

#### FileCat.Setup — Desktop

| ID | Translation |
|---|---|
| `Setup.Desktop.CreateDesktopShortcut` | יצירת קיצור דרך בשולחן העבודה |
| `Setup.Desktop.Shortcuts` | קיצורי דרך: |
| `Setup.Desktop.StartFileCat` | הפעלת FileCat |
| `Setup.Desktop.FileCatSetupARM64RequiresWindows11` | תוכנית ההתקנה של FileCat עבור {ltr:ARM64} דורשת את Windows 11. |
| `Setup.Desktop.FileCatSetupRequiresWindows10Version` | תוכנית ההתקנה של FileCat דורשת את Windows 10 גרסה 1607 ואילך, או את {ltr:Windows Server 2016} ואילך. |
| `Setup.Desktop.ClosingFileCat` | סוגר את FileCat… |
| `Setup.Desktop.FileCatStillRunning` | FileCat עדיין פועל |
| `Setup.Desktop.MayAskingAboutRunningOperationsUnsaved` | ייתכן שהוא שואל על פעולות מתבצעות או על שינויים שלא נשמרו. יש להשיב לו ב-FileCat ואז לבחור "בדיקה חוזרת". |
| `Setup.Desktop.EndFileCatStopsRunningOperationsAt` | "סיום FileCat" עוצר מיד את הפעולות המתבצעות שלו ושינויים שלא נשמרו יאבדו. |
| `Setup.Desktop.CheckAgain` | בדיקה חוזרת |
| `Setup.Desktop.EndFileCat` | סיום FileCat |

#### FileCat.Setup — Terminal

| ID | Translation |
|---|---|
| `Setup.Terminal.AddFilecatTuiVariableNewTerminals` | הוספת filecat-tui אל {variable} עבור מסופים חדשים |
| `Setup.Terminal.ChooseLocalInstallationDirectoryWithoutLinks` | יש לבחור תיקיית התקנה מקומית ללא קישורים או נקודות צומת. |
| `Setup.Terminal.CloseInstalledFileCatTerminalArchiveWorker` | יש לסגור את FileCat Terminal המותקן ואת תהליך העזר שלו לארכיונים ואז לנסות שוב את ההתקנה. |

#### FileCat.System — DesktopEntry

| ID | Translation |
|---|---|
| `System.DesktopEntry.FileManager` | מנהל קבצים |
| `System.DesktopEntry.MultiPanelFileManagerWithBuilt` | מנהל קבצים מרובה חלוניות עם מציגים מובנים ושחזור קבצים |

#### FileCat.Terminal — Archives

| ID | Translation |
|---|---|
| `Terminal.Archives.EnterEditReviewCommitF4Editor@1` | `{enter} עריכה/סקירת הכתיבה   {f4} עורך   {f5} שמירת עותק   {f8} ויתור   {esc} השארת העריכה` |
| `Terminal.Archives.EnterEditReviewCommitF4Editor@2` | `{enter} סקירה  {f4} עריכה  {f5} עותק  {f8} ויתור  {esc} השארה` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@1` | `{enter} ביטול נעילה   {backspace} מחיקה   {ctrlU} ניקוי   {esc} השארה` |
| `Terminal.Archives.EnterUnlockBackspaceEraseCtrlUClear@2` | `{enter} פתיחה  {backspace} מחיקה  {ctrlU} ניקוי  {esc} השארה` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@1` | `{enter} דחיסה  {f2} פורמט  {f3} נתיבים  {pgUp}/{pgDn} פירוט  {ctrlU} ניקוי  {esc} ביטול` |
| `Terminal.Archives.EnterPackF2FormatF3Paths@2` | `{enter} דחיסה  {f2} פורמט  {f3} נתיבים  {esc} ביטול` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@1` | `{f4} סימונים מוסתרים   {pgUp}/{pgDn} שורשים   הקלדת {word} ואז {enter}   {esc} הארכיון ללא שינוי` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@2` | `{f4} סימונים מוסתרים   הקלדת {word} ואז {enter}   {esc} הארכיון ללא שינוי` |
| `Terminal.Archives.F4HiddenMarksPgUpPgDnRoots@3` | `{f4} מוסתרים  הקלדת {word} ו-{enter}  {esc} השארה` |

#### FileCat.Terminal — Display

| ID | Translation |
|---|---|
| `Terminal.Display.EnterApplyFilterUpDownHistory@1` | `{enter} החלת המסנן   {up}/{down} היסטוריה   {ctrlU} ניקוי הטקסט   {esc} ביטול` |
| `Terminal.Display.EnterApplyFilterUpDownHistory@2` | `{enter} החלה  {up}/{down} היסטוריה  {ctrlU} ניקוי  {esc} ביטול` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@1` | `{enter} הישארות כאן   {ctrlU} ניקוי   {esc} חזרה למקום הקודם` |
| `Terminal.Display.EnterStayHereCtrlUClearEsc@2` | `{enter} כאן  {ctrlU} ניקוי  {esc} חזרה` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@1` | `{enter} פתיחה  {backspace} למעלה  {f3} הצגה  {tab} חלונית  {f1} עזרה  {f10} יציאה` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@2` | `{enter} פתיחה  {backspace} למעלה  {f3} הצגה  {tab} חלונית  {f10} יציאה` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@3` | `{enter} פתיחה  {backspace} למעלה  {f3} הצגה  {f10} יציאה` |
| `Terminal.Display.EnterOpenBackspaceUpF3View@4` | `{enter} פתיחה  {backspace} אב  {f10} יציאה` |
| `Terminal.Display.LeftRightSectionsUpDownRows@1` | `{left}/{right} מקטעים  {up}/{down} שורות  {pgUp}/{pgDn} עמודים  {slash} חיפוש  {question} אחורה  {n}/{shiftN} התאמות  {k} מקשים  {t} ערכת נושא  {esc} חזרה` |
| `Terminal.Display.LeftRightSectionsUpDownRows@2` | `{left}/{right} מקטעים  {pgUp}/{pgDn} עמודים  {slash}{question} חיפוש  {n}/{shiftN}  {k} מקשים  {t} ערכת נושא  {esc} חזרה` |
| `Terminal.Display.LeftRightSectionsUpDownRows@3` | `{left}/{right} מקטעים  {slash}{question} חיפוש  {k} מקשים  {t} ערכת נושא  {esc} חזרה` |
| `Terminal.Display.LeftRightSectionsUpDownRows@4` | `{left}/{right} מקטעים  {slash}{question} חיפוש  {k} מקשים  {esc} חזרה` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@1` | `{up}/{down} {pgUp}/{pgDn} גלילה  {home}/{end}  {slash} חיפוש  {n}/{shiftN} התאמות  {colon} מעבר אל` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@2` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} חיפוש  {n}/{shiftN} התאמות  {colon} מעבר אל` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@3` | `{up}/{down} {pgUp}/{pgDn} {home}/{end}  {slash} חיפוש  {n}/{shiftN} התאמות  {colon} מעבר` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@4` | `{up}/{down} {pgUp}/{pgDn}  {slash} חיפוש  {n}/{shiftN} התאמות` |
| `Terminal.Display.UpDownPgUpPgDnScrollHome@5` | `{up}/{down} {pgUp}/{pgDn}  {slash} חיפוש` |
| `Terminal.Display.LeftRightJobCReviewExact@1` | `{left}/{right} פעולה  {c} סקירת ניקוי הארכיון המדויק  {pgUp}/{pgDn} ראיות  {esc} חזרה` |
| `Terminal.Display.LeftRightJobCReviewExact@2` | `{left}/{right} פעולה  {c} סקירת הניקוי  {pgUp}/{pgDn} ראיות  {esc} חזרה` |
| `Terminal.Display.LeftRightJobCReviewExact@3` | `{left}/{right} פעולה  {c} ניקוי  {pgUp}/{pgDn} ראיות  {esc} חזרה` |
| `Terminal.Display.LeftRightJobUpDownSource@1` | `{left}/{right} פעולה  {up}/{down} מקור  {r} בחינת המצב הנוכחי  {pgUp}/{pgDn} פרטים  {esc} חזרה` |
| `Terminal.Display.LeftRightJobUpDownSource@2` | `{left}/{right} פעולה  {up}/{down} מקור  {r} בחינה  {pgUp}/{pgDn} פרטים  {esc} חזרה` |
| `Terminal.Display.LeftRightJobUpDownSource@3` | `{left}/{right} פעולה  {up}/{down} מקור  {r} בחינה  {esc} חזרה` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@1` | `הקלדת {word} ואז {enter}   {pgUp}/{pgDn} גלילה   {esc} השארה` |
| `Terminal.Display.TypeWordThenEnterPgUpPgDn@2` | `הקלדת {word} ואז {enter}   {esc} השארה` |

#### FileCat.Terminal — Entry

| ID | Translation |
|---|---|
| `Terminal.Entry.FilecatTuiRequiresInteractiveTerminalSSH` | התוכנית filecat-tui דורשת מסוף אינטראקטיבי. עבור SSH יש להקצות {ltr:PTY} באמצעות {ssh}. |
| `Terminal.Entry.FilecatTuiVariableNotSetUsable` | filecat-tui: המשתנה {variable} אינו מוגדר לסוג מסוף שמיש; יש להגדיר אותו בהתאם למסוף שלך (לדוגמה {example}) ולהפעיל שוב. |
| `Terminal.Entry.FilecatTuiElevatedStartsWithDefaults` | filecat-tui: האפשרות {elevated} מפעילה עם ברירות המחדל ודוחה את {profile}, {data}, {choosedir} ו-{theme}. |
| `Terminal.Entry.FilecatTuiAnotherFileCatSessionChanging` | filecat-tui: הפעלה אחרת של FileCat משנה קבצים עבור חשבון זה; ממתין עד {wait} (לביטול: {ctrlC}). |
| `Terminal.Entry.PanelsF1ListsEveryKeyF10` | בחלוניות, {f1} מציג את רשימת כל המקשים ו-{f10} יוצא. |

#### FileCat.Terminal — Lists

| ID | Translation |
|---|---|
| `Terminal.Lists.EnterGo19GoAdd@1` | `{enter} מעבר  1-9 מעבר  {a} הוספת התיקיה  {d} הסרה  {esc} חזרה` |
| `Terminal.Lists.EnterGo19GoAdd@2` | `{enter} מעבר  {a} הוספה  {d} הסרה  {esc} חזרה` |

#### FileCat.Terminal — Mtp

| ID | Translation |
|---|---|
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@1` | `{enter} יצירה בהתקן   {ctrlU} ניקוי   {esc} ביטול` |
| `Terminal.Mtp.EnterCreateDeviceCtrlUClearEsc@2` | `{enter} יצירה   {esc} ביטול` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@1` | `{enter} מחיקה לצמיתות  {f3} נתיב מלא  {esc} ביטול` |
| `Terminal.Mtp.EnterDeletePermanentlyF3CompletePath@2` | `{enter} מחיקה  {f3} נתיב  {esc} ביטול` |

#### FileCat.Terminal — Operations

| ID | Translation |
|---|---|
| `Terminal.Operations.DELETEPERMANENTLY` | מחיקה לצמיתות |
| `Terminal.Operations.MOVERECYCLEBIN[recycleBin]` | העברה לסל המיחזור |
| `Terminal.Operations.MOVERECYCLEBIN[trash]` | העברה לפח האשפה |
| `Terminal.Operations.TypeWordThenPressEnterDelete` | למחיקה לצמיתות, יש להקליד {word} ואז להקיש {enter}. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@1` | מוחק בדיוק את מה שנסקר; לא נשמר עותק. קישור נמחק כקישור, לעולם ללא מעקב אחריו. |
| `Terminal.Operations.DeletesExactlyWhatReviewedNoCopy@2` | לא נשמר עותק. קישור נמחק כקישור, לעולם ללא מעקב אחריו. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@1` | הפריט עובר לסל המיחזור במערכת הקבצים שלו. דבר לא נמחק. |
| `Terminal.Operations.GoesRecycleBinOwnFileSystem@2` | הפריט עובר לסל המיחזור; דבר לא נמחק. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@1` | הפריט עובר לפח האשפה במערכת הקבצים שלו. דבר לא נמחק. |
| `Terminal.Operations.GoesTrashOwnFileSystemNothing@2` | הפריט עובר לפח האשפה; דבר לא נמחק. |
| `Terminal.Operations.CountedCountItemsInsideSoFar#one` | עד כה נספר פריט אחד בפנים; קורא |
| `Terminal.Operations.CountedCountItemsInsideSoFar#two` | עד כה נספרו שני פריטים בפנים; קורא |
| `Terminal.Operations.CountedCountItemsInsideSoFar#other` | עד כה נספרו {count} פריטים בפנים; קורא |
| `Terminal.Operations.FolderSelectionChangedSinceReviewEsc` | התיקיה או הבחירה השתנו מאז סקירה זו: {esc} ואז {review} לסקירה חוזרת. |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@1` | `{enter} מחיקה לצמיתות   {f4} סימונים מוסתרים   {up}/{down} {pgUp}/{pgDn} גלילה   {esc} ביטול` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@2` | `{enter} מחיקה לצמיתות  {f4} סימונים מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@3` | `{enter} מחיקה לצמיתות  {f4} מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterDeletePermanentlyF4HiddenMarks@4` | `{enter} מחיקה  {f4} מוסתרים  {up}/{down} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@1` | `{enter} העברה לסל המיחזור   {f4} סימונים מוסתרים   {up}/{down} {pgUp}/{pgDn} גלילה   {esc} ביטול` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@2` | `{enter} העברה לסל המיחזור  {f4} מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@3` | `{enter} לסל המיחזור  {f4} מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveRecycleBinF4Hidden@4` | `{enter} לסל המיחזור  {f4} מוסתרים  {up}/{down} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@1` | `{enter} העברה לאשפה   {f4} סימונים מוסתרים   {up}/{down} {pgUp}/{pgDn} גלילה   {esc} ביטול` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@2` | `{enter} העברה לאשפה  {f4} מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@3` | `{enter} לאשפה  {f4} מוסתרים  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterMoveTrashF4HiddenMarks@4` | `{enter} לאשפה  {f4} מוסתרים  {up}/{down} גלילה  {esc} ביטול` |
| `Terminal.Operations.EnterRenameUpDownTabField@1` | `{enter} שינוי שם  {up}/{down}/{tab} שדה  {space} החלפת מצב  {esc} ביטול` |
| `Terminal.Operations.EnterRenameUpDownTabField@2` | `{enter} שינוי שם  {tab} שדה  {space} החלפת מצב  {esc} ביטול` |
| `Terminal.Operations.EnterRenameUpDownTabField@3` | `{enter} שינוי שם  {tab} שדה  {esc} ביטול` |
| `Terminal.Operations.TabAltAAllKindsSHA256@1` | `{tab}/{altA} כל הסוגים או SHA-256  {up}/{down} בחירה  {f5} העתקת גיבוב  {ctrlU} ניקוי  {esc} חזרה` |
| `Terminal.Operations.TabAltAAllKindsSHA256@2` | `{tab}/{altA} גיבוב  {up}/{down} בחירה  {f5} העתקת גיבוב  {ctrlU} ניקוי  {esc} חזרה` |
| `Terminal.Operations.TabAltAAllKindsSHA256@3` | `{tab}/{altA} גיבוב  {up}/{down} בחירה  {f5} העתקה  {esc} חזרה` |
| `Terminal.Operations.TabAltAAllKindsSHA256@4` | `{tab} גיבוב  {f5} העתקה  {esc} חזרה` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@1` | `{enter} יצירה  {f2} סוג  {f3} יחסי  {pgUp}/{pgDn} רשימה  {esc} ביטול` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@2` | `{enter} יצירה  {f2} סוג  {f3} יחסי  {esc} ביטול` |
| `Terminal.Operations.EnterCreateF2KindF3Relative@3` | `{enter} יצירה  {f2} סוג  {esc} ביטול` |

#### FileCat.Terminal — Permissions

| ID | Translation |
|---|---|
| `Terminal.Permissions.RReadAgainUpDownPgUp@1` | `{r} קריאה חוזרת   {up}/{down} & {pgUp}/{pgDn} גלילה   {esc} מאפיינים` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@2` | `{r} שוב  {up}/{down} {pgUp}/{pgDn} גלילה  {esc} מאפיינים` |
| `Terminal.Permissions.RReadAgainUpDownPgUp@3` | `{r} שוב  {up}/{down} גלילה  {esc} מאפיינים` |

#### FileCat.Terminal — Recovery

| ID | Translation |
|---|---|
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@1` | `{up}/{down} {pgUp}/{pgDn} בחירה  {enter} בחינה  {r} סריקה חוזרת  {esc} חלוניות` |
| `Terminal.Recovery.UpDownPgUpPgDnChooseEnter@2` | `{up}/{down} בחירה  {enter} בחינה  {r} סריקה  {esc} חלוניות` |

#### FileCat.Terminal — Session

| ID | Translation |
|---|---|
| `Terminal.Session.CannotUndoneTypeWordThenPress` | אין אפשרות לביטול הפעולה: יש להקליד {word} ואז להקיש {enter}. |
| `Terminal.Session.TypeWord` | יש להקליד {word} \> |
| `Terminal.Session.Delete` | מחיקה |
| `Terminal.Session.Replace` | החלפה |
| `Terminal.Session.Discard` | ויתור |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@1` | `הקלדה לסינון   {enter} הרצת הנבחרת   {up}/{down} בחירה   {pgUp}/{pgDn} גלילה   {esc} חלוניות` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@2` | `{enter} הרצה  {up}/{down} בחירה  {pgUp}/{pgDn} גלילה  {esc} חלוניות` |
| `Terminal.Session.TypeFilterEnterRunSelectedUp@3` | `{enter} הרצה  {up}/{down} בחירה  {esc} חלוניות` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@1` | `{up}/{down} תצוגה מקדימה  {enter} השארה ושמירה  {esc} ביטול` |
| `Terminal.Session.UpDownPreviewEnterKeepSave@2` | `{up}/{down} תצוגה  {enter} שמירה  {esc}` |
| `Terminal.Session.HExtraDataMModeL@1` | `{h} נתונים נוספים   {m} מצב   {l} ACL   {r} קריאה חוזרת   {up}/{down} גלילה   {esc} חלוניות` |
| `Terminal.Session.HExtraDataMModeL@2` | `{h} נוספים  {m} מצב  {l} ACL  {r} שוב  {up}/{down} גלילה  {esc} חלוניות` |

#### FileCat.Terminal — Viewers

| ID | Translation |
|---|---|
| `Terminal.Viewers.UpDownNShiftNRunPgUp@1` | `{up}/{down}/{n}/{shiftN} רצף  {pgUp}/{pgDn} שורות  {tab} טקסט/הקס  {p} נתיבים  {esc} חזרה` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@2` | `{up}/{down} רצף  {pgUp}/{pgDn} שורות  {tab} טקסט/הקס  {p} נתיבים  {esc} חזרה` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@3` | `{up}/{down} רצף  {pgUp}/{pgDn} שורות  {tab} מצב  {p} נתיבים  {esc} חזרה` |
| `Terminal.Viewers.UpDownNShiftNRunPgUp@4` | `{up}/{down} רצף  {tab} מצב  {p} נתיבים  {esc}` |
| `Terminal.Viewers.TabModeCTabsPPaths@1` | `{tab} מצב  {c} תווי טאב  {p} נתיבים  {esc} חזרה` |
| `Terminal.Viewers.TabModeCTabsPPaths@2` | `{tab} מצב  {p} נתיבים  {esc} חזרה` |
| `Terminal.Viewers.TabModeCTabsPPaths@3` | `{tab} מצב  {p} נתיבים  {esc}` |
| `Terminal.Viewers.FFinishSaveBRollBack@1` | `{f} השלמת השמירה  {b} החזרת הבייטים לאחור  {esc} יציאה והשארת היומן` |
| `Terminal.Viewers.FFinishSaveBRollBack@2` | `{f} השלמה  {b} החזרה לאחור  {esc} יציאה עם היומן` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@1` | `חצים/{ltr:HJKL} תזוזה  {pgUp}/{pgDn} עמוד  {g} מעבר  {e} עריכה  {u} ביטול  {y} שוב` |
| `Terminal.Viewers.ArrowsHJKLMovePgUpPgDnPage@2` | `חצים תזוזה  {pgUp}/{pgDn} עמוד  {g} מעבר  {e} עריכה  {u} ביטול  {y} שוב` |
