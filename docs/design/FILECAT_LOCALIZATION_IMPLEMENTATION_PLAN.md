# FileCat localization: implementation plan

Status: reviewed implementation plan, written on 21 and 22 December 2026 against `main` at `2ba513f3a`.
Stage A through D have an implementation path in dependency order (§9.5). The implementation and acceptance runs are pending. It answers
`docs/design/FILECAT_LOCALIZATION_PLANNING_PROMPT.md`; section numbers written "prompt §n" refer to that document.

Appendices, in `docs/design/localization/`:

| File | Content |
|---|---|
| `INVENTORY.md` | Where text is produced, how much, how it is built, what depends on it |
| `CATALOG_FORMAT.md` | Source catalogs, translation files, registration list, compiled catalogs, validation |
| `CONVERSION_RULES.md` | The rule for every construction pattern, the conversion tool, the analyzer and the ratchet |
| `FORMATTING.md` | Numbers, plurals, sizes, durations, dates, lists, quotation marks, typography, key names, isolation |
| `RIGHT_TO_LEFT.md` | Mirroring, direction and bidirectional text for every surface |
| `UI_AND_PLATFORMS.md` | The language setting, layouts, access keys, terminal rules, installers, Linux and macOS integration |
| [DIALOG_COVERAGE.md](localization/DIALOG_COVERAGE.md) | Desktop dialog and tool window fixtures, branch assertions, native checks and coverage evidence |
| `TRANSLATION_GUIDE.md` | Translator's guide, style guides, review checklist, contribution terms, next-language checklist |
| `GLOSSARY.md` | Seed glossary and the do-not-translate list |
| `TESTS.md` | The test catalog |
| `EXPERIMENTS.md` | The experiments EX1 to EX15 and EX16, which the review added, their results and the gates |
| `SOURCES.md` | Every source, its terms and what it contributed |

Words used with a fixed meaning: **UI language**, **regional format**, **message**, **catalog**, **source text**,
**pseudo-language**, **right to left (RTL)**, **mirroring** and **bidirectional text** as the prompt defines them;
**component**, **area** and **variant** as `CATALOG_FORMAT.md` defines them; **Preview** and **Reviewed** as §1.3 defines
them. "Decision D-Lnn" refers to the register in §3. Evidence labels ([source], [spec], [EXn], [prompt §n], [doc],
[decision], [assumption]) are defined in `EXPERIMENTS.md`.

## 1. Recommendation and staged delivery

### 1.1 Recommendation

Build one FileCat-owned localization system, in four stages, and ship the eleven languages as Preview in the first
feature release after 1.2.0.

1. **English text moves into source catalogs** (JSON files beside the code), each message with a stable ID, typed
   placeholders, a role and a translator's note. Code calls generated, typed accessors (`JobsMsg.DeletedItem(name)`).
   The catalog is the single source of English text.
2. **Translations are gettext PO files**, one folder per language under `lang/`. PO editors and translation servers read
   them (`SOURCES.md` §5). A draft is marked `fuzzy`; a reviewer's approval clears the mark and is recorded in a ledger.
3. **The build compiles catalogs into a compact binary table and embeds it in each assembly.** No satellite
   assemblies, no new files to sign, no new runtime package, and catalogs carried within the trusted installation. Loading one
   costs about a millisecond [EX3].
4. **FileCat chooses its language itself**, from the operating system's ordered language list, a stored choice shared
   by both front ends, or an override for tests; .NET's `CurrentUICulture` alone is not enough on any of the three
   systems [EX2]. The regional format stays the operating system's.
5. **Plurals follow CLDR; inserted words become whole sentences.** A message has one text per plural category of
   its language, and a word that the code used to insert into a sentence becomes a set of complete sentences. There is
   no message-format interpreter at run time.
6. **Right to left is designed in, not added**: the desktop window mirrors for Hebrew, FileCat's own drawn controls
   opt out of the automatic flip and place their content themselves, every placeholder is isolated, and no
   bidirectional control character is ever stored in a catalog.
7. **A conversion tool does the mechanical work and a ratchet keeps it done.** A rewriter moves literals into
   catalogs and can be run again after a merge; an analyzer counts what is left, and a file that has been
   converted must stay at zero.

The reasons, the alternatives that were measured or read, and what each decision binds are in §3.

### 1.2 Stages

| Stage | Work packages | What it leaves working | Visible change |
|---|---|---|---|
| **A. Infrastructure** | L-A1 to L-A9 | The tool, the catalog format, the runtime (`Loc`, plural and formatting engines), the language registry, the analyzer with its ratchet, tests pinned to English, the start-up measurement; the terminal and application test projects run in CI for the first time | English only. The terminal documents the new language prefix, and the notes say where a person's own command labels stand from L-A5 on (Q5). |
| **B. Conversion** | L-B1 to L-B16 | Every user-visible text of both front ends, the libraries, the native programs, the installers and the operating-system files comes from a catalog; every display-text dependency has its typed replacement; stored values have separate stored and displayed forms | English only. English texts are unchanged except the listed, reasoned changes (`CONVERSION_RULES.md` §6) |
| **C. Language features** | L-C1 to L-C12 | The language setting and restart flow, the Preview offer, mirroring and the drawn controls' right-to-left behavior, the terminal's rules, key names, fonts, the bilingual command search, platform integration files; all proven with the three pseudo-languages and the dry-run language | Until Stage D enables a language: none from the setting (the Language row and its command are hidden while the build holds English only), the changed default shortcut of decision D-L57, and FileCat's own key names in menus (rule E-11). A test build shows the row with the test languages |
| **D. Translations** | L-D1 to L-D6 | Eleven catalogs drafted, validated and second-pass checked; the review workflow proven on the first reviewed language; release documents | Eleven languages, each labelled Preview or Reviewed |
| **W. Website and documents** (later) | L-W1 to L-W4: scope, order and rules in §7.6; the packages are Blocked until a language is Reviewed and the stage has had its own planning step | Translated website, README, selected documents, man pages, store listing texts | Outside the application. No application package waits for it |

Stages A and B may ship before any translation exists. The help option and the new place of a person's command labels are listed
in Stage A. The conversion changes only the English behaviors listed in `CONVERSION_RULES.md` §6. Stage B starts only after the last 1.2.0 fix branch has merged back into `main` (decision D-L27). Stage C
can start as soon as Stage A is merged; its packages that need converted surfaces name them as dependencies. Stage D
needs Stage B, and of Stage C what its own packages name in §7.2: the registry entries and the drafts need
the key-name tables of L-C9, a review needs the layout and terminal packages, and enabling a language needs
all of Stage C.

### 1.3 When each language ships

- A language is in a release package when its entry in `lang/languages.json` is `enabled` and it meets the ship
  criteria of §7.5.3: every message has a text (a draft counts), validation reports no error, every safety-critical
  message has a current second pass, and the required per-language layout and terminal checks pass. The platform
  gates apply their safe defaults until passed (§7.5.3).
- **Preview**: the texts are AI drafts that passed every automated check; no native-speaking reviewer has approved the
  language. FileCat never selects a Preview language by itself: it offers it once, in that language, and the user
  opts in (§4.7.5).
- **Reviewed**: a native-speaking reviewer has completed the review checklist of `TRANSLATION_GUIDE.md` §8 for that
  language. "System default" selects a Reviewed language without asking.
- The first localized release targets all eleven languages. Enable each one that meets §7.5.3 at release. Those
  whose review is complete by the English text freeze can ship as Reviewed (§7.5.2). The plan asks the owner who can review which language (§9.2, Q1). The language
  with the earliest reviewer is reviewed first, in package L-D4, and proves the workflow before the others start.
- Hebrew ships as Preview only when the automated right-to-left checks of `TESTS.md` §8.1 to §8.3 have passed; they
  run on the mirrored pseudo-language and need no reader of Hebrew. In filecat-tui a Hebrew user gets Hebrew only
  in a terminal whose check has passed, and English with a notice elsewhere, so no terminal check holds Hebrew
  back. If they have not, Hebrew is set to
  `enabled: false` for that release and the other ten ship. The checks that need a person who reads Hebrew
  (`TESTS.md` §8.4) belong to its review: Hebrew becomes Reviewed only after them.
- The installers, desktop entry, AppStream, polkit and winget files carry a language only
  when that language's `FileCat.Setup` and `FileCat.System` components are Reviewed (decision D-L41): text that people
  meet before they could opt in is never an unreviewed draft. The installers and the Linux consent prompt carry it
  only after their own check on a real system has passed for that language (gates G-EX11-COMPILE and G-POLKIT).
  The macOS declaration of existing product names follows D-L61.

## 2. Baseline

### 2.1 Commit and state

Branch `main`, commit `2ba513f3a9a69a9e2e2d46c9a433c622a6394031` ("Notify Bing IndexNow after verified website publishes"),
21 December 2026. The working tree was clean except for the planning prompt and an empty untracked file named `dotnet`.
Branches in flight at that time: `release/1.2.0` and its fix branch `fix/1.2.0-r4`, and four unrelated work branches.
Localization work touches none of them (decision D-L27).

Toolchain at the baseline [source]: `global.json` pins SDK 10.0.101 without roll-forward; `Directory.Build.props` sets
`net10.0`, five runtime identifiers, `Deterministic`, `NeutralLanguage` `en`, `SatelliteResourceLanguages` `en`, locked
restores; `Directory.Build.targets` raises self-contained builds to runtime 10.0.16; `Directory.Packages.props` pins
Avalonia 12.1.4, Terminal.Gui 2.6.0 and Wcwidth 5.0.2. Every shipped dependency must carry an OSI-approved license.

### 2.2 What the prompt's map and facts say, re-checked

Every row was checked in the source at the baseline, by the EX1 probe or by direct reading.

| Prompt fact | Result |
|---|---|
| §5 translation hook: `CommandTranslations.Load` walks culture → parent 1 MiB cap, used only by `AppServices`. The Windows open follows links. The Unix open refuses links. | Confirmed (`src/FileCat.Core/Commands/CommandTranslations.cs`; the only caller is `src/FileCat.App/Services/AppServices.cs` line 101). No package ships a `lang` folder |
| §5 desktop UI: five AXAML files; `Views` 150 files (70 disk space), `ViewModels` 102, `Services` 118 | Confirmed: 5 AXAML files with 134 texts; 147 C# files in `Views` (70 of them `DiskSpaceWindow*`), 102, 118, and 49 in `Controls` |
| §5 terminal: 75 `LocalTerminalSession*.cs` files | Confirmed |
| §6.2 scale | Confirmed within 6 % by a syntax-aware count (`INVENTORY.md` §2): 21,404 UI text units with 148,605 words and 6,938 exception messages with 59,749 words; about 2,250 more UI texts among 4,991 ambiguous short strings |
| §6.3 plural helpers: about 150 `Formatters.Plural`, about 130 `Many` | 145 and 132 call sites; plus 113 count ternaries inside placeholders and 309 texts that are an arm of one |
| §6.7 display-text dependencies | All eight confirmed; EX1 and a second reading of the persistence and process-boundary code found 57 more families of sites (`CONVERSION_RULES.md` §5 lists all 65) |
| §6.9 key bindings saved as `ToDisplayString()` | Confirmed (`MainViewModel.Shortcuts.cs`; `KeyChord.ToString()` returns `ToDisplayString()`) |
| §6.10 Fluent and macOS menu literals | Confirmed by reading Avalonia 12.1.4's source: 33 overridable string keys (counted in the package's assembly, EX7); the application-menu items are literals in managed code [doc] |
| §6.11 Terminal.Gui satellites | Confirmed: `fr-FR`, `ja-JP`, `pt-PT`, `zh-Hans` in the 2.6.0 package [doc]. `SatelliteResourceLanguages=en` removes them from FileCat's builds; it would not remove a FileCat project's own satellites [EX3] |
| §6.13 fixed widths (about 250); key bar; 13 padding lines in the terminal | 281 numeric `Width`, `MinWidth` and `MaxWidth` assignments in `src/FileCat.App` by the syntax-aware count of EX9 (a text search finds 248), and 19 grid columns given in pixels; 13 `PadLeft` or `PadRight` calls on strings in `src/FileCat.Terminal` |
| §6.16 tests assert English | No test sets `CurrentUICulture`; 20 files set `CurrentCulture`. Syntactic upper bound: about 8,900 assertions on English sentences in about 1,500 of the 2,125 test files (the prompt's 2,190 in 554 files was a lower bound) |
| §6.22 sixteen `FormattedText` calls in nine files | Sixteen calls, in **eight** files: `CellText.cs` (3), `AnalysisChartControl.cs` (1) and `.Export.cs` (1), `FileListControl.cs` (2), `HexCompareView.cs` (4), `HexView.cs` (2), `TextViewer.cs` (2), `Services/ContentFontPolicy.cs` (1); every one passes `FlowDirection.LeftToRight`. Three `TextLayout` constructions besides (`PathLine.cs`, `TextViewer.cs`, `CompareTextView.cs`). Nothing sets `FlowDirection.RightToLeft` |
| §6.23 code pages from `CurrentCulture` | Confirmed. In addition filecat-tui already replaces `CurrentCulture` with a clone that has invariant numbers (`TerminalText.UseInvariantNumbers`), which keeps the culture's name and `TextInfo` |
| §6.24 native text | Confirmed, and **more native programs carry text than the map lists**: the Linux permissions broker (`src/FileCat.Permissions.Linux`, a root D-Bus service whose consent text polkit shows), the two terminal administrator launchers, and the macOS archive worker launcher |
| §6.25 language lists | Confirmed by experiment on all three systems [EX2] |
| §6.26 signing | Confirmed by reading `eng/signing/Sign-WindowsPayload.ps1` and `eng/package-macos.sh`; the macOS seal tolerates the removal of an `.lproj` folder and rejects an added or changed one [EX12] |
| D-60 is the last decision | Confirmed: the new decision-log entry is **D-61** |

### 2.3 Seams that the design reuses

| Existing part | Where | Reused for |
|---|---|---|
| Stable command IDs, one registry for both front ends | `CommandIds`, `CommandRegistry.CreateDefault` | A command's title, key-bar label, description and keywords become four messages named after its constant; IDs stay |
| ID-based text with placeholders, maximum lengths and whole-text tests | `CabTexts`, `docs/design/cab/UI_TEXT.md`, `tests/CabUiText.cs` | The model for every catalog message; `ref` keeps the CAB IDs |
| Stable error classes from exceptions and system codes | `ErrorText.Classify`, `ClassifyErrno` (`src/FileCat.Core/Jobs/Executors.cs`) | FileCat's own sentence for a foreign error (§4.8) |
| Escaping of untrusted names, and the last guard before the terminal | `DisplayNameEscaping`, `Formatters.SafeName`, `TerminalFrame.GuardControls` | Unchanged. The formatter escapes at substitution; the guards stay as they are |
| Cell-width measurement, ASCII mode, ambiguous-width probe, name reordering | `TerminalText.Width`, `Cell`, `PadCell`, `AsciiOnly`, `AmbiguousWide`, `TerminalUnicode.VisualOrder`, `TerminalModes.DetectRightToLeft` | Terminal layout of translated text; Hebrew UI text only where names are reordered |
| Width variants for hint rows | `LocalTerminalSession.FitKeys` (267 symbol-name occurrences under `src/`, declarations included, at the baseline) | `fit` messages |
| One settings folder for both front ends; option → environment → file precedence | `AppPaths.SettingsDirectory`, `TerminalThemes` | The language choice file and its precedence |
| A validated transfer from the ordinary window to the administrator window | `AdministratorTransferPreferences`, `AppearanceTransfer.TryParse(text, ThemeManager.Names, …)` | The pattern for passing a language ID to an elevated process: an ID checked against a compiled-in list |
| Codes, not text, across the archive worker's boundary | `FileCat.ArchiveWorker` and its parent | Workers keep returning codes; the parent words them |
| Generators under `eng/` whose output is checked in | `eng/unicode`, `TerminalUnicode.g.cs` | Generated accessors and registry are checked in the same way |
| Build properties that switch a feature off for a release | `FileCatDestinationPanelReview` and its siblings in `FileCat.App.csproj` | The rollback switch (§7.5.6) |
| Headless pictures of every window | `tests/FileCat.Screenshots` | Pseudo-language and per-language layout checks |

### 2.4 Gaps

1. No catalog, no message IDs, no resource files; text is literals in 1,443 source files (881 hold UI text, 1,018 hold exception messages).
2. No formatting layer: plural, size, rate, duration and list wording is English code in more than forty helpers (`CONVERSION_RULES.md` §4).
3. Program logic reads display text in 65 families of sites, and rendered English is stored in job journals and other records (`INVENTORY.md` §6 and §7).
4. Nothing chooses a UI language; the one hook reads `CurrentUICulture`, which is not the user's language list.
5. No right-to-left support: no `FlowDirection`, drawn controls fix left-to-right, no isolation of inserted names.
6. No test pins the UI language; a non-English machine would change results once FileCat follows the system.
7. Native programs, both installers and every operating-system file are English literals without IDs.
8. The repository has no contribution rules, no glossary and no style guide.

## 3. Decision register

Each decision has one answer. "Binds" names what depends on it. The owner's three decisions of 21 December 2026 come
first; the prompt author's defaults (prompt §1) are applied unchanged unless a row says "departs from the default".
§3.9 maps every item of prompt §8 to its decisions.

### 3.1 The owner's decisions (21 December 2026)

| ID | Decision | Source |
|---|---|---|
| O-1 | The first wave is eleven languages besides English: Spanish, Portuguese, German, French, Czech, Polish, Slovak, Ukrainian, Russian, Chinese and Hebrew | The owner's four messages of 21 December 2026, quoted in prompt §1 |
| O-2 | Further languages must be cheap: new catalog files, one registration entry, that language's review, no change to product code | Same ("we need to make it easy to translate to another languages in a future"); proven by §7.3 package L-C12 and `TRANSLATION_GUIDE.md` §10 |
| O-3 | Right-to-left support is part of this work, because Hebrew is in the first wave | Same ("also add Hebrew among the supported languages") |

### 3.2 Architecture

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L01 | **Mechanism.** English lives in FileCat-owned JSON source catalogs; translations are gettext PO files; the build compiles both into FileCat's own binary catalog; a small runtime in `FileCat.Core` reads it. No `.resx`, no satellite assemblies, no ICU MessageFormat or Fluent library, no new package | Judged on the prompt's criteria. CLDR plurals: `.resx` has none; PO has plural forms that PO editors and translation servers edit natively. Typed, named placeholders and compile-time checks: only a FileCat-owned source schema gives types such as `name`, `size` or `command`. Notes, context, review state, change tracking: PO has them (`#.`, `msgctxt`, `fuzzy`, `#|`). Tool support: PO is the one format Poedit, Weblate and Crowdin all read and write. Start-up: binary 1 ms against 20 to 27 ms for parsed JSON and 3 to 5 ms for `.resx`. Files to sign: none against 88 satellites per Windows package. New dependencies: none | [EX3]; [doc] tool documentation in `SOURCES.md` §5; [source] `Directory.Packages.props` | Everything |
| D-L02 | **Message syntax.** A text is plain text with `{name}` placeholders. A message that depends on a count has one whole text per plural category; a message that depends on a kind has one whole text per value (a selector); a terminal hint row has width steps. There is no expression language inside a text, and a translation cannot change how a value is formatted | A reviewer reads whole sentences in every PO editor and never has to read or write message-format syntax. Nothing has to be parsed at run time, so a translation cannot fail there. The only thing ICU MessageFormat would add, nested plural and select in one string, is covered by variants, and sentences with two counts are split (`CONVERSION_RULES.md` §3.6) | [decision]; [EX1] 113 count ternaries, 597 conditional phrases and 425 inserted words must become variants either way | `CATALOG_FORMAT.md` §5; the formatter; the validator |
| D-L03 | **Carrier.** One compiled catalog per component and language, embedded as a manifest resource in that component's assembly. English is one more catalog, read the same way | No new file to sign, to list in the SBOM, to seal on macOS or to protect from an ordinary account: the assembly's own signature and the installation's protection cover it. Elevated processes read nothing they did not already trust. Start-up cost equals the loose-file variant within 0.6 ms | [EX3]; [prompt §6.18, §6.26] | D-L08, §4.4, §4.13, §7.5.5 |
| D-L04 | **Identity.** A message ID is `<Component>.<Area>.<Name>`, assigned once by the conversion tool from the English text and never derived from code positions afterwards. The same English text in two roles is two messages; a message is reused within an area only when its full rendering and review contract agrees (`CONVERSION_RULES.md` §2.2). CAB texts keep their document IDs in `ref`. A command's title, key-bar label, description and keywords are four messages named after the command's constant in `CommandIds`; command IDs are unchanged. An ID is renamed only by the tool's `rename` verb | 25,000 IDs cannot be named by hand; names built from the text stay readable at the call site. Role in the identity keeps a verb and a noun apart. IDs that do not follow code survive refactoring | [EX1]; [source] `CabTexts.cs` (IDs in comments today), `CommandIds` | `CATALOG_FORMAT.md` §3; `CONVERSION_RULES.md` §2 |
| D-L05 | **Ownership.** Each assembly owns the catalog of the text it words. `FileCat.Core` words its own text and returns it; both front ends show it. A text that each front end words for itself stays two messages, also where the English is equal. The conversion merges nothing across assemblies, and no assembly calls another's accessors (analyzer rule A-15; `internal` alone would not ensure it, because `FileCat.Core` shows its internals to six assemblies) | Packages differ (the terminal ships without the desktop assembly); a catalog travels with its code. The two front ends word things differently on purpose (the terminal is terse), and equal English often needs different translations by role | [source] project references in `FileCat.Terminal.csproj`, `FileCat.App.csproj` | `CATALOG_FORMAT.md` §2 |
| D-L06 | **What code returns.** Generated accessors return the text rendered in the process's UI language. Where text is stored, logged, carried by an exception or sent to another process, code uses `LocalizedText` (a message reference plus arguments), which renders in the UI language for people and in English for logs. `LocalizedText` converts implicitly to `string`, so a member whose sentence may be stored, logged, thrown or passed on returns it without a change at most call sites. Exceptions keep their types; their message is the rendered text, and the `LocalizedText` rides in `Exception.Data` (helper `Fault`). Every sentence FileCat puts into an exception is a catalog message | The language is fixed for a process (D-L13), so a rendered string cannot go stale except in the cases named. Logs and the diagnostics export stay English (prompt §1). A sample of FileCat's `ArgumentException` and `InvalidOperationException` messages shows sentences written for users ("Split the permissions review into smaller batches."): the exception type does not tell developer text from user text, so none is exempt but the failure texts of the localization runtime itself (§4.7.6: the catalog may be what failed, so the literals of `src/FileCat.Core/Localization/**` in exceptions carry the marker `technical`) | [EX1] 6,938 exception messages, 213 types and factories; [source] `CabTexts.RefusalIdKey` already uses `Exception.Data` | §4.2, §4.3, D-L22, D-L31 |
| D-L07 | **Language at start.** The first statement of every entry point calls `Loc.Start`, which fixes the UI language before any text exists: override, else stored choice, else the operating system's ordered language list (D-L28). It sets `CultureInfo.CurrentUICulture` and `DefaultThreadCurrentUICulture` to the language's culture and never touches `CurrentCulture`; a worker, and any process that runs with invariant globalization, creates no culture at all. On Windows it also calls `SetProcessPreferredUILanguages`, so that Windows' own text inside FileCat's process follows where Windows has that language. The choice itself is a pure function of its inputs, and in a test host `Start` applies nothing | `Loc` is process-wide and immutable after start, so threads and tasks need no flow. Avalonia's font fallback and AT-SPI locale read `CurrentUICulture` [doc]. Win32 message text follows the process's preferred UI languages, not .NET's culture | [EX2]; [EX10]; [doc] Avalonia 12.1.4 `FontManagerImpl`, `AtSpiConstants` | §4.7 |
| D-L08 | **Elevated and root processes** ignore the override variable and every user-writable file, take a language only as an ID given by their parent on the command line, check it against the compiled-in registration list (it is never used as a path), read catalogs only from their own assemblies, and otherwise use English. They do not walk the operating system's list. The administrator window gets the ordinary window's language as the argument `--ui-language <id>`, passed through the launcher | The prompt's rule (§8, §6.18): the ordinary account controls the elevated process's environment and its own registry. With catalogs embedded and IDs validated, the most an ordinary account can do is choose among FileCat's own shipped translations | [prompt §6.18]; [source] `AdministratorLauncher.cpp` (passes its arguments unchanged), `AppearanceTransfer.TryParse` (the same validate-against-a-list pattern) | §4.9 |
| D-L09 | **Native and pre-.NET text** comes from tables compiled into each native program, generated from the `FileCat.Native` catalog by the same tool, one table per language. The program picks the table from a validated `--ui-language` argument and otherwise uses English. One native program is excepted: the detail lines of the Linux permissions broker's consent stay in their fixed English form, because they are sealed and compared byte for byte (§4.15); the sentence above them is a policy message of at most 100 UTF-8 bytes, admitted per language by gate G-POLKIT | A guard that runs elevated before .NET may read no file. Generation from the catalog keeps the tables in step, and a build check compares them | [prompt §6.24]; [source] `NativeBootstrap.cpp`, `AdministratorLauncher.cpp`, the two terminal launchers, `src/FileCat.Permissions.Linux/consent.c` | §4.10 |
| D-L10 | **Formatting.** One formatting engine writes every number, count, size, rate, duration, date and list inside a message, from the placeholder's type. Numbers and dates follow the regional format in both front ends and in every language; words and units follow the UI language. Logs, journals and machine-readable outputs stay invariant. **Departs from today's behavior:** filecat-tui stops forcing invariant numbers, and the CAB texts and operation reports stop using the invariant `N0`. In a terminal without UTF-8 a no-break group separator is written as a space | "1,048,576" reads as a decimal number in German, Czech, Polish, French, Russian and Ukrainian regional formats; a size that can be misread is a correctness defect. The terminal's reason for invariant numbers (a no-break space drawn as "?" in a `LANG=C` terminal, and mixed formats between Core and terminal text) ends when one engine formats every number and maps the separator in ASCII mode. English output changes only for regional formats that do not group with a comma | [prompt §6.4]; [source] `TerminalText.UseInvariantNumbers`, `CabTexts`, `UI_TEXT.md` §1; [EX2] group separators | `FORMATTING.md`; open question Q3 |
| D-L11 | **Direction.** The formatter isolates every placeholder that can hold text of another direction (first-strong isolate for names and outside text, left-to-right isolate for paths, codes, keys and numbers) and escapes untrusted values before it isolates them. A composed message is never passed through `DisplayNameEscaping` again. The terminal never receives a bidirectional control: FileCat lays its rows out in visual order itself. `GuardControls`, `DisplayNameEscaping` and `SafeName` stay as they are for user data | Isolation needs the control characters that the guards escape; keeping "FileCat's own formatting" in the formatter's output, and "untrusted text" in its inputs, lets both exist. Avalonia's text layout implements isolates [doc]; no terminal can be trusted to | [prompt §6.22]; [doc] Avalonia `BiDiAlgorithm.cs`; [source] `TerminalFrame.GuardControls` | §4.5, `RIGHT_TO_LEFT.md` §5 |
| D-L12 | **Failure.** A missing message shows English. A catalog that fails its checks at load is not used: that component speaks English, one diagnostic line is kept until the log exists and written then, nothing is shown to the user. A registry that fails its checks means English alone. Formatting never throws: a value that cannot be formatted is written with the invariant fallback of its type. No raw ID ever reaches the screen | A translation defect must never stop a file manager or hide a warning. Mismatched arguments cannot occur at run time: the accessor's signature fixes them at compile time and the build formats every variant of every language once (`CATALOG_FORMAT.md` V-19) | [decision] | §4.4, `TESTS.md` §2 |
| D-L13 | **A language change applies after a restart.** FileCat offers "Restart now" and "Later". Restart is refused in the cases in which FileCat's own exit would have to ask first (an operation that runs, unsaved changes in a hex editor, unsaved analyses); FileCat then says which, and the change applies at the next start. A restart saves what an ordinary exit saves and starts FileCat again with the profile, data and instance arguments it was started with; one-time arguments (locations, a layout reset, a language override) are not repeated | Prompt default. Live switching would have to rebuild every open window, dialog and drawn control and re-render stored strings; the restart reuses the existing save-at-exit and restore-at-start path | [prompt §1] | §4.7.6, `UI_AND_PLATFORMS.md` §1 |
| D-L14 | **Where the choice is stored.** `language.json` in the profile's settings folder, read and written by both front ends, holds `"language"` (`"System"` or a catalog ID) and, per front end, the Preview languages already offered. A writer keeps every member and value it does not know and does not write a file of a newer schema version, because the two front ends are released separately. Precedence: `--ui-language` (tests, support and parent processes), then the environment variable `FILECAT_UI_LANGUAGE` (ordinary processes only), then the file, then the system list. Text shown before a profile is open uses the same order without the file | filecat-tui never writes the desktop's `settings.json` and also runs where the desktop is not installed, so the shared choice needs its own file. The precedence mirrors `--theme`, `FILECAT_THEME`, theme file | [source] `TerminalThemes` (precedence), `InstalledTerminalPaths` (same settings folder) | §4.7 |
| D-L15 | **Process boundaries.** A worker or helper that words text for people gets the parent's language ID as an argument and validates it; a worker that returns codes keeps returning codes, and the parent words them. No rendered text is compared after it crossed a boundary | Keeps today's code-based protocols; one rule for every child process | [source] `FileCat.ArchiveWorker` (invariant globalization, four-byte reasons) | §4.11 |

### 3.3 Conversion and enforcement

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L16 | **Order.** Infrastructure first; then conversion bottom-up by assembly and, inside the two front ends, by surface: Core areas, platform libraries, the desktop's shared services and view models, its windows, the terminal's pages, then native programs, installers and operating-system files (§7.2). Each conversion package ends with its files at zero in the analyzer | A surface is coherent to test and to review; bottom-up means a front end never calls an unconverted helper for a converted sentence | [EX1] surface table | §7 |
| D-L17 | **Tooling.** One command-line tool, `filecat-l10n` (`eng/localization/tool`), does everything: inventory, rewriting, accessor generation, synchronization of PO files, validation, compilation, pseudo-languages, native and platform files, the ratchet. Its Roslyn work uses the compiler assemblies of the pinned SDK by path; it adds no package. Generated C# is checked in, as the Unicode tables are. There is no in-compiler analyzer and no source generator | A tool that CI and a person run the same way; no analyzer package to license and lock; a rewriter can be run again after a merge, which a code fix inside an IDE cannot guarantee. Checked-in output keeps builds free of a new build-time code path | [EX1] the probe already works this way; [source] `eng/unicode`, `TerminalUnicode.g.cs` | §4.14, `CONVERSION_RULES.md` §8 to §10 |
| D-L18 | **Allowlist.** A string literal in product code is allowed only in a position the analyzer's rules name as technical (attribute arguments, logging calls, comparisons with tokens, format specifiers, keys, paths, protocol and format identifiers, and the rest of `CONVERSION_RULES.md` §9.3), or when the statement carries the marker comment `// l10n: technical (<reason>)`. The rules are positions and patterns, not a list of strings. Every marker is counted and listed by the ratchet | Rules by position are reviewable and stable; per-string lists rot. A visible, counted marker makes an exception a decision somebody can question | [EX1] classification rules | `CONVERSION_RULES.md` §9 |
| D-L19 | **Ratchet.** `eng/localization/ratchet.json` lists the file globs of every converted part; for those files the analyzer's count must be zero, and CI fails otherwise. For files that are not converted yet the count is printed and recorded per project, and never fails a build. The number of exemptions (markers and the three exempting attributes) per project may only rise by a reviewed hand edit. Stage B ends with the list `src/**` | A converted file can never get a literal back, and work on other branches is not stopped by a count over files nobody has converted yet; progress shows per package | [decision] | `CONVERSION_RULES.md` §10, `TESTS.md` §4 |
| D-L20 | **Display-text dependencies** are replaced before their text is converted: each of the 65 families of sites gets the typed value, error code or field key that `CONVERSION_RULES.md` §5 names. The analyzer then forbids comparing, searching or cutting a value that came from an accessor | A translated text that logic still reads fails silently in every language but English | [prompt §6.7]; [EX1] | L-B1, `CONVERSION_RULES.md` §5 |
| D-L21 | **Stored and displayed forms are separate.** A key binding is stored in an invariant syntax (`KeyChord.ToInvariantString`, English ASCII names) and shown in the UI language's key names (`KeyNames.Display`). `KeyChord.TryParse` keeps reading every form FileCat has ever written, so saved bindings need no migration; `ToString` returns the invariant form. Settings tokens stay tokens and get display messages. Stored records keep English plus the message reference (D-L31) | Bindings saved as "Strg+C" could not be read back; English display text happens to be parseable today, which hides the defect | [prompt §6.9]; [source] `KeyChord.cs`, `MainViewModel.Shortcuts.cs` | L-B1, `CONVERSION_RULES.md` §5.3 |
| D-L22 | **Exceptions, reports, inspector labels.** All are converted. Three kinds of string stay English by rule, and only these: (1) identifiers that a format, protocol, API or standard defines (`PROGBITS`, `LC_SEGMENT`, `IO_REPARSE_TAG_MOUNT_POINT`, attribute letters, hash names); (2) text FileCat quotes from another program or system; (3) logs, journals' stored forms and machine-readable outputs. A label that is a word of a language ("Entry point", "Subsystem") is translated even beside such identifiers | Prompt §1 excludes technical identifiers and machine-readable output, nothing else. A rule by kind lets the converter decide without judgement | [prompt §1]; [EX1] inspector sinks | §4.15, `CONVERSION_RULES.md` §3.9 |
| D-L23 | **Single source of English.** The source catalogs. Documents that fix wording cite message IDs or `ref` IDs, and their text tables are regenerated from the catalog (`filecat-l10n docs`); CI fails when a table is stale. Tests that compare a complete text read it through the accessor or from the catalog by ID, never from a document | One place to change a sentence. `UI_TEXT.md` stays the record of why a text says what it says | [prompt §6.20]; [source] `tests/CabUiText.cs` reads the document today | §4.14, L-B4 |
| D-L24 | **Style of English source text.** New and converted texts follow `CONVERSION_RULES.md` §7: a whole sentence, phrase or label per message; one term per concept; no sentence built from parts; no `(s)`. Existing texts are **not** simplified or rewritten before translation, except where a conversion rule forces a change (D-L25) | Rewording 200,000 words would change behavior the owner accepted and tests assert, and would delay everything; the glossary handles terminology across what exists | [prompt §8] | `CONVERSION_RULES.md` §7 |
| D-L25 | **English texts that change on purpose** are exactly those a rule requires: fragments joined into one sentence, a phrase moved so that a variant is a whole sentence, straight quotation marks around names replaced by “ ” (238 UI texts and 81 exception messages), the regional number format of D-L10, and the listed wording of key references (D-L26). Each conversion package lists its changed texts in its merge request; nothing else changes | The prompt allows changes that are listed with their reason | [prompt §1 Release]; [EX1] quotation counts | `CONVERSION_RULES.md` §6 |
| D-L26 | **Keys inside sentences** are placeholders. A key that a command owns is a `command` placeholder and shows the chord bound in the active key map; a fixed key is a `key` placeholder; both are written in the UI language's key names on the desktop. filecat-tui writes the named keys with their English names in every language and the arrow keys as symbols outside English: a 60-column row has no room for "Eingabe" or "Rücktaste" [EX14]. The conversion tool decides which placeholder a key becomes by the rule of `CONVERSION_RULES.md` §3.8; an ambiguous case becomes a fixed key | 1,529 UI texts name keys. Hard-coded names would be wrong after a user rebinds a key (they are wrong today) and could not follow per-language key names | [prompt §2 item 5]; [EX1]; [EX14] | `FORMATTING.md` §11, L-B packages |
| D-L27 | **Coexistence.** Stage B starts after the last 1.2.0 fix branch has merged into `main`. A conversion branch lives at most two working days and holds the packages of one merge request (§7.4). Before it merges, `main` is merged in, and each conflicted source file is resolved by taking `main`'s version and running the rewriter on that file again: the mechanical rules apply by themselves, and the conversions that a person accepted or wrote are applied again from the part's checked-in record (`eng/localization/accepted/<part>.json`) when the rewriter finds a unique unchanged declaration and statement context (`CONVERSION_RULES.md` §8.6). The ratchet file's list merges by taking both sides' lines. The message index is generated at build time and cannot conflict. Sessions working on other branches run `filecat-l10n rewrite --changed` before they merge once their surface is converted; until then the ratchet does not stop them | Other sessions commit to this checkout and to fix branches; a long-lived branch over 1,443 files cannot merge | [prompt §8]; baseline §2.1 | §7.1, §7.4 |

### 3.4 Languages and formatting

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L28 | **IDs, fallback, matching.** Catalog IDs: `en`, `es`, `pt-BR`, `de`, `fr`, `cs`, `pl`, `sk`, `uk`, `ru`, `zh-Hans`, `he`. Every language falls back to English and to nothing else: Slovak does not fall back to Czech, Ukrainian and Russian never to each other. "System default" walks the operating system's list and takes the first entry that matches a shipped catalog by the table of §5.2 (`iw` is Hebrew; `pt` and `pt-PT` are `pt-BR`; `zh`, `zh-CN`, `zh-SG` and `zh-Hans-*` are `zh-Hans`; a Traditional Chinese preference matches nothing) | Prompt defaults. A second language inside a UI reads as a defect, Czech and Slovak have false friends that matter in warnings, and a complete catalog is a ship criterion, so a fallback is only ever a late English change. The matching outcomes equal Apple's own for the same lists | [prompt §1]; [EX12] matching table; [EX2] | §5, `CATALOG_FORMAT.md` §7 |
| D-L29 | **System default and Preview.** A Reviewed language is selected automatically. A Preview language is not: FileCat stays in English and offers it once, in that language, with its Preview label. "Keep English" stores English as the choice, so a later Reviewed state does not switch the person; closing the offer leaves "System default". §4.7.5 gives the outcome of every later change of a language's state | Prompt default, kept. The alternative (automatic Preview with safety-critical messages in English) mixes languages inside one dialog and weakens exactly the warnings | [prompt §1] | §4.7.5; alternative in §9.2 Q2 |
| D-L30 | **Per-language conventions** (form of address, gender-neutral wording, quotation marks, punctuation, capitalization, units, key names, access keys, platform terms) are fixed in `TRANSLATION_GUIDE.md` §5 and `FORMATTING.md`, from the operating-system vendors' published style guides | One place per language that a translator and the validator both use | [doc] `SOURCES.md` §3 | `TRANSLATION_GUIDE.md`, `FORMATTING.md` |
| D-L31 | **Persisted text.** A record that FileCat stores and shows again keeps two things: the text rendered in English (the stored form: what an older FileCat reads, what logic may compare, what a log quotes) and the message reference with its arguments. A newer FileCat shows the reference in the current UI language and falls back to the stored English text when it cannot. A document captured as evidence (a retained storage review, the report of a reviewed recovery) is stored in English and shown as recorded, because its bytes are bound by a hash. Names that FileCat proposes and the user then owns (a workspace named "Default", a column profile named "Details") are stored once as rendered and are user data afterwards | An older version, or another language later, must still show something true; a comparison must not depend on the language of the day | [prompt §6.9]; [source] `JobJournal.cs` (`"title"`, `"summary"`, `"msg"`), `JournalRecovery.Claims.cs` line 43 | §4.12, L-B1, L-B5 |
| D-L32 | **Exports.** Machine-readable outputs (checksum files, `.reg` files, CSV, JSON, file lists made with a format rule, saved analysis catalogs) are invariant and English. A report made for a person (an operation report, a recovery report, a disk-usage text report) is in the UI language and states its language in its header line. The diagnostics export is English and records the UI language and the regional format | Prompt default; a script must not break when the user changes language, and a person reads a report | [prompt §1] | §4.12, `INVENTORY.md` §7 |
| D-L33 | **Mixed-language error text.** A foreign message (from .NET, the operating system or a library) is never the sentence. FileCat shows its own sentence for the error's class in the UI language, then the foreign text as an isolated detail, then the code: "The file could not be opened: access was denied. System message: “Access is denied.” (Windows error 5)". FileCat's own exceptions show their own message | .NET's text is English only; Win32 text follows Windows; `strerror` text was English in every case tried. Without the rule a German UI on an English Windows mixes languages in one sentence | [EX10]; [source] `ErrorText.Classify` | §4.8, `FORMATTING.md` §13 |
| D-L34 | **Linux `LC_TIME` and `LC_NUMERIC` are honored** by the formatting engine: its regional format for dates comes from `LC_ALL`, else `LC_TIME`, else `LANG`, and for numbers from `LC_ALL`, else `LC_NUMERIC`, else `LANG`. `CurrentCulture` is not changed, so sorting and legacy code pages stay as they are | .NET ignores both variables [EX2], so a GNOME user who set Formats sees the wrong dates today. Because one engine now formats every displayed number and date, honoring them costs one lookup and touches nothing else | [EX2]; [prompt §6.25] | `FORMATTING.md` §1 |
| D-L35 | **Sorting of translated lists.** Command search results: by match rank, then by the translated title with the UI language's collation, case-insensitive. Categories, settings choices and menu items: their fixed logical order. The language list: the order of `lang/languages.json` (English, then Latin, Cyrillic, Hebrew, Chinese endonyms). File names: unchanged (the regional format's collation) | A person looks for a translated title in their language's order, and for their language's own name in a stable place | [decision] | `UI_AND_PLATFORMS.md` §1, §6 |
| D-L36 | **Plural rules** come from Unicode CLDR 49, compiled into FileCat by the tool; the engine selects by the CLDR operands of the number as displayed. A `count` is an integer, so a translation holds the language's integer categories; the engine and its tests cover all six categories and fractions | CLDR is the reference every translation tool uses; .NET has no plural API. Integer-only catalogs match what FileCat counts and what PO editors show | [spec] CLDR 49 `plurals.json` (`SOURCES.md` §1); [EX1] | `FORMATTING.md` §2.4, `CATALOG_FORMAT.md` §7.3 |

### 3.5 Right to left

`RIGHT_TO_LEFT.md` has the rule for every surface; these are the decisions behind it.

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L37 | **What mirrors.** In a right-to-left language every desktop window sets `FlowDirection.RightToLeft` at its root: menus, toolbars, dialogs and their button rows, settings pages, tabs, scroll bars and popups mirror. These keep left-to-right arrangement inside the mirrored window: the order of the panels (the left panel stays at the left, because commands, options and habit name panels by their side), the function-key bar (F1 at the left, as on the keyboard), the path line and the command line, the text, hex and comparison views and the editors, the charts of Disk usage, and the speed graph. The file list mirrors its columns and aligns names to the right, and each cell's content keeps its own direction | Prompt default: the layout mirrors, content keeps its direction. A key bar follows the keyboard, a path reads from its root, and file contents are out of scope (prompt §9). A Hebrew reader expects the name column at the right, as their operating system's file manager shows it | [prompt §1, §9]; [doc] Avalonia mirrors by one inherited property; [EX15] | `RIGHT_TO_LEFT.md` §2 |
| D-L38 | **Drawn controls.** Each control that draws its own text sets `FlowDirection.LeftToRight` on itself, so that Avalonia's flip never reaches it, and reads the window's direction from the static helper `UiDirection`. Controls that mirror (the file list, the picture tiles) compute mirrored geometry themselves; the others ignore it. Every `FormattedText` and `TextLayout` they create keeps a left-to-right paragraph direction for cells that hold paths, numbers, dates and hex, and uses first-strong direction for names | Avalonia flips a custom `Render` as a picture, which draws text backwards [doc]; opting out is the only way to keep it readable. Sixteen `FormattedText` calls in eight files are involved | [doc] Avalonia `Visual.InvalidateMirrorTransform`, bypass list; [source] §2.2; [EX15] | L-C5, `RIGHT_TO_LEFT.md` §3 |
| D-L39 | **Icons** do not mirror unless marked. Toolbar and menu icons are images, which Avalonia does not flip; an icon that shows movement in reading order (Back, Forward, next and previous tab, next and previous theme, restore previous workspace, and the expander arrows FileCat draws) is in the set `MirrorInRightToLeft` and is flipped when its image is built. Icons of commands that name or go to a side of the screen (move panel or tab left or right, switch panel back) do not flip, because the panels keep their sides. Paths and shapes that FileCat places directly in a window stand in a left-to-right host | An image is not flipped by the mirrored tree [EX15], but a path geometry is, which would turn check marks, question marks and logos around | [EX15]; [doc] Fluent `CheckBox` template sets `FlowDirection="LeftToRight"` on its glyph for the same reason | `RIGHT_TO_LEFT.md` §4, L-C5 |
| D-L40 | **Keys under right to left.** No default shortcut changes with the language: Back stays `Alt+Left`. A command that names a side acts on that visual side in every language. In lists, tiles and tabs that mirror, Left and Right move visually left and right; FileCat implements this in its own controls and wraps Avalonia's list and tab navigation, because Avalonia 12.1.4 does not mirror arrow keys | Prompt §9 excludes per-language shortcuts. "Left" on the keyboard meaning "right" on the screen would be a defect in any language | [doc] Avalonia issue 23198 (open); [EX15] | `RIGHT_TO_LEFT.md` §6, L-C5 |
| D-L42 | **Paths and names inside right-to-left text.** A name is isolated with first-strong direction, so a Hebrew name reads right to left and a Latin name left to right wherever it stands. A path is isolated left to right, always, and is shortened by dropping middle segments, so both its root and its last name stay visible; a name is shortened in the middle | A path is a sequence from root to leaf in every language; a reordered path is a spoofing risk | [prompt §8]; `UI_TEXT.md` §1 (middle shortening of names) | `FORMATTING.md` §9, `RIGHT_TO_LEFT.md` §5 |
| D-L43 | **Terminal.** filecat-tui never mirrors its layout. It shows right-to-left UI text only in a terminal that is on an allow-list: recognized by its own variable, not reached through SSH or a multiplexer, and entered in the list after its row of gate G-EX5-TERMINALS has passed (Windows Terminal and VTE terminals are the two prepared entries; the list starts empty). There the text is laid out in visual order by FileCat's own bidi code. Elsewhere filecat-tui uses English and says why once; `FILECAT_RTL` lets a person assert what their terminal does. It never emits a bidirectional control | Prompt default: never show Hebrew reversed. The rule for file names (reorder wherever the terminal is not known to reorder itself) lets an unknown terminal through, which was acceptable for one name and is not for a whole interface with its warnings; the variables that identify a terminal do not cross SSH. Terminal.Gui has no bidi [doc] | [prompt §1, §6.22]; [doc] terminal table in `SOURCES.md` §6 | `RIGHT_TO_LEFT.md` §7, L-C8 |
| D-L44 | **Installers and system files in Hebrew.** The installers use Inno Setup's Hebrew translation, which sets `RightToLeft=yes`; FileCat's existing uninstall dialogs take catalog messages and their real reading order is checked by G-EX11-COMPILE. The macOS bundle gets `he.lproj` for enabled Reviewed Hebrew under D-L61. Desktop entries and AppStream data get `[he]` and `xml:lang="he"` | The platform mechanisms exist; FileCat only has to stop bypassing them with literals | [doc] Inno Setup 6.7.1 help and source; [EX12]; [EX13] | `UI_AND_PLATFORMS.md` §7 to §9 |
| D-L45 | **Testing without a Hebrew reader.** The mirrored pseudo-language `qps-plocm` carries every automated right-to-left check: mirroring, isolation, no escaped controls in rendered text, drawn controls, key handling. A short list of checks needs a person who reads Hebrew (`TESTS.md` §8.4); they are part of Hebrew's review, not of the code's acceptance | Mirroring and bidi defects are structural and show with any right-to-left script; wording and typography do not | [prompt §8] | `TESTS.md` §8 |

### 3.6 Front ends

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L46 | **Desktop language setting.** A "Language" row is the first row of the Settings dialog's Appearance page, and the command `app.language` ("Language…") opens Settings there. The list holds "System default" and every shipped language by its own name, Preview ones marked. The selection is applied with the dialog's OK, like its other values, and the restart prompt is a dialog of its own after that. The one-time Preview offer is a card of its own in the main window (not a notification, which the next notification would replace) with "Use <language> (Preview)", "Keep English" and a close button, written in the offered language with the English text below it | A setting people look for on the first page; a command so that the command search finds it in any language | [prompt §1]; [source] `SettingsDialog.cs` | `UI_AND_PLATFORMS.md` §1, L-C1 |
| D-L47 | **Layouts** use the rules of `UI_AND_PLATFORMS.md` §2 for findings in EX9 and in the fixture sweep in DIALOG_COVERAGE.md. A fixed width that holds text becomes a minimum width with the text's natural width above it. Button rows wrap. Where §2.4 permits trimming, keep the full text in the tooltip and accessible name. Translations use the message's defined length limits. | Layout needs to accommodate the same controls in every target language. | [EX9] | L-C3, L-C4 |
| D-L48 | **Access keys** are per language and unique within a menu level or dialog (validated). Latin-script languages mark a letter of the word; Ukrainian and Russian mark a Cyrillic letter; Hebrew marks a Hebrew letter; Chinese appends a Latin letter in parentheses. Access keys work under the keyboard layout that types the marked character | The conventions of each language's operating system. Avalonia matches the typed character, so a layout-independent access key is not available | [doc] Avalonia `AccessKeyHandler` (matches `KeySymbol`); `SOURCES.md` §3 | `UI_AND_PLATFORMS.md` §3 |
| D-L49 | **Accessible names and announcements** are catalog messages like any text, and what is drawn and what is spoken stay the same string. FileCat does not report a per-element language, because Avalonia 12.1.4 has no way to. On Windows Avalonia reports the regional format's language for every element, so a screen reader that switches voices by that report can use the wrong voice when the UI language differs from the regional format; the documented setup is a voice that matches the UI language with automatic language switching off (known limitation K-6) | [doc] Avalonia sends UIA `Culture` from `CurrentCulture` and has no per-element language | [doc] `SOURCES.md` §4; gate G-EX8 | `UI_AND_PLATFORMS.md` §4, `TESTS.md` §10 |
| D-L50 | **Texts FileCat does not own.** The 33 string resources of Avalonia's Fluent theme are overridden from the catalog. On macOS FileCat sets its own application menu with a translated "About FileCat" and "Settings…"; the standard items that Avalonia creates (Services, Hide, Hide Others, Show All, Quit) stay English in every language until Avalonia offers a public way to replace them. Terminal.Gui's own dialogs are not used with their default texts: every button, title and menu item FileCat shows gets explicit catalog text | The Fluent keys are dynamic resources [doc]. The macOS helpers behind the standard items are internal, and a menu without Hide and Services would lose functions for the sake of wording | [doc] Avalonia `InvariantResources.xaml`, `AvaloniaNativeMenuExporter.cs`, issue 17548; Terminal.Gui `Strings.resx` | `UI_AND_PLATFORMS.md` §4.3, L-C2, known limitation K-2 |
| D-L51 | **Fonts.** FileCat ships no font. When the UI language is Chinese it registers the platform's Simplified Chinese family as Avalonia's font fallback for Han characters (`FontManagerOptions.FontFallbacks`), and it does the same for Hebrew characters on Linux in every language. The fallback is also registered for a Chinese Preview offer. The Linux packages name the font packages as suggested, not recommended: APT and DNF install recommended packages by default, which would give every user the fonts. Where no installed font covers the UI language, FileCat says so once and names the package; a language that cannot be drawn is not offered and is listed by its English name | A CJK family is 16 MB or more per weight; every supported desktop has system fonts for these scripts or a package for them. Measured on Windows: without a registered fallback Chinese text is drawn with a Japanese font and, for the characters that font lacks, a Traditional Chinese one, whatever the UI culture is; a family named later in a font list is not used for fallback; a registered fallback is | [EX4]; [doc] packaging research in `SOURCES.md` §7 | `UI_AND_PLATFORMS.md` §2.6 and §8.4, L-C6 |
| D-L52 | **Terminal hint rows.** A hint row is a `fit` message with width steps; the letters and keys in it are placeholders, so a translation changes labels only. A row's items are separated by runs of two or more spaces, and the rule that keeps the way out visible in a narrow terminal works on the item that holds the Escape key's placeholder, not on the word "Esc"; a row without Escape keeps its last item. The Size column's kind tags (`<DIR>`, `<UP>`) and the month abbreviations of the two date columns stay as they are in every language | The baseline contains 266 call-shaped `FitKeys` matches after excluding its one declaration. EX1 counted the width variants separately.; the terminal's own code reads "Esc" and two spaces out of them today | [source] `LocalTerminalSession.FitKeys`, `TerminalText.FitHints`, `TerminalFrame.Put`; [EX9] | `UI_AND_PLATFORMS.md` §5.2, L-B12 to L-B14 |
| D-L53 | **Terminal letter commands under other layouts.** On a page whose letters are commands and that takes no typed text, filecat-tui also accepts the letter that the same physical key types under the standard layouts of the shipped languages (the "layout twins" of `lang/languages.json`: Cyrillic and Hebrew letters). The UI language's twins are tried first, then the other languages' in list order. Digits and punctuation have no twins (known limitation K-12). Command letters stay the English ones on screen | A terminal reports characters, not keys, so "R" pressed under a Russian layout arrives as "к". The twin table is data per language, so a new language brings its own | [prompt §6.12]; [doc] Terminal.Gui `Key` carries the produced rune | `UI_AND_PLATFORMS.md` §5.4, L-C9 |
| D-L54 | **Terminal width and character sets.** Every row is measured in cells (`TerminalText.Width`, `Cell`, `PadCell`); the 13 padding calls that count UTF-16 units are replaced. Where the terminal cannot show the UI language (a session that draws ASCII only: a locale that is not UTF-8, the ASCII character set or glyph tier; a right-to-left language outside the allow-list of D-L43), filecat-tui uses English and says why once, in English; the decision uses only what is known before the session starts (`UI_AND_PLATFORMS.md` §5.5). In a terminal that draws ambiguous-width characters at double width, a Cyrillic language stays, rows stay aligned and a notice says once that less text fits (known limitation K-10) | Chinese is two cells per character and combining marks none; `LANG=C` sessions exist on every server | [prompt §6.13]; [source] `TerminalText.AsciiOnly`, `LocaleIsUtf8` | `UI_AND_PLATFORMS.md` §5, L-B12, L-C8 |
| D-L55 | **Console text before the screen starts** (`--help`, `--version`, refusals): on Windows FileCat writes it with the wide console call when standard output is a console; when it is redirected and a console is attached, in the console's output code page if the text survives that unchanged and otherwise in English, because the usual consumers of a pipe decode with that code page; as UTF-8 only when the code page is UTF-8 or no console is attached. It never changes the console's code page. `--version` output stays invariant. For a right-to-left UI language, and on Unix in a locale that is not UTF-8, this text is English, because line output cannot control the terminal's bidirectional mode or character set | .NET would encode it in the console's OEM code page, also when redirected, and lose Cyrillic, Hebrew and Chinese; setting the code page changes the user's console | [EX2] redirected output used code page 437; [doc] .NET `ConsolePal.Windows.cs` | `UI_AND_PLATFORMS.md` §5.7, L-C10; gate G-EX5-CONSOLE |
| D-L56 | **Command search** matches a command's translated title and keywords and its English title and keywords, ignoring case and diacritics; Chinese and Hebrew match by substring. Results show the translated title | English documentation and habits keep working in every language; pinyin and stemming are out of scope (prompt §9) | [prompt §8] | `UI_AND_PLATFORMS.md` §6, L-C7 |
| D-L57 | **Default shortcuts and AltGr.** "Review marked items…" moves from `Ctrl+Alt+M` to `Ctrl+Shift+M` in the desktop panel and Find contexts, with the corresponding Command alias on macOS: `AltGr+M` types "µ" on German, Czech and other layouts and Windows reports it as `Ctrl+Alt+M`. "File-system details…" keeps `Ctrl+Alt+Enter`, which no layout uses for a character. `~` keeps its handling by produced character | The registry's own rule says such chords are avoided; one default breaks it for a printable character | [prompt §6.12]; [source] `CommandRegistry.CreateDefault` | L-C9; listed in release notes |
| D-L71 | **Typed confirmations** (including archive, remote, Sync and hex-recovery actions) are messages of the role `typedWord`. Every confirmation is typeable on its standard layout without an input method. The terminal keeps the exact English aliases and two invariant tokens. V-18 rejects ambiguity across actions | Deliberate friction must not become a barrier, and must not depend on the keyboard layout of the moment | [EX1] `LocalTerminalSession.Delete.cs`; `CATALOG_FORMAT.md` V-18 | `UI_AND_PLATFORMS.md` §5.6 |

### 3.7 Platform integration

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L41 | **Text people meet before they can opt in is never a draft.** The installers, the uninstaller, the desktop entry, the AppStream data, the bundle's names and the package-manager manifests carry a language only when that language's `FileCat.Setup` and `FileCat.System` components are in state Reviewed, and each kind of file only after a person has entered it under the language's `admit` field, which happens after the gate that shows the file on a real system has passed for that language (the installers: G-EX11-COMPILE; the polkit policy: G-POLKIT; the desktop entry and the AppStream data: G-EX13-GUI; the winget manifests need none). The macOS bundle's folders hold copies of names and follow their own rule (D-L61). Both components together are about 70 messages | An installer has no Preview offer; a wrong sentence there cannot be declined. The two components are small enough to review in an hour | [decision]; `INVENTORY.md` §3 | §1.3, D-L58 to D-L61 |
| D-L58 | **Installers.** One multilingual installer per product, not one per language. `[Languages]` lists English first, then each language that D-L41 admits, under the names `es`, `pt_BR`, `de`, `fr`, `cs`, `pl`, `sk`, `uk`, `ru`, `zh_Hans`, `he`. Detection stays Inno Setup's default (the installing account's UI language); `ShowLanguageDialog=auto`. FileCat's own texts in `[Tasks]`, `[Run]`, `[Icons]`, `[Messages]` and `[Code]` become generated `[CustomMessages]` and per-language `[Messages]`, made by `eng/publish.ps1` in its payload phase into `artifacts/`, never inside the step that signs. `AppVerName` is set to the fixed text "FileCat version <version>". Simplified Chinese uses Inno Setup's official translation file from release 7.1.1, vendored with its license until the pinned compiler is 7.0.2 or later | One artifact to sign and publish. Without a fixed `AppVerName` the Apps & Features name, which winget and the Store record, would change with the install language. The pinned 6.7.1 ships ten of the eleven languages; the Chinese file is MIT-licensed upstream and has the same 296 message keys | [doc] Inno Setup 6.7.1 package, help and source (`SOURCES.md` §7); [source] `eng/toolchains/inno-setup.json` | `UI_AND_PLATFORMS.md` §7, L-B16; gate G-EX11-COMPILE |
| D-L59 | **Windows integration.** Shortcut names stay "FileCat" and "FileCat Terminal" (a product name is not translated); the administrator shortcut's qualifier is a catalog message (the shortcuts have no comments at the baseline [code], and none is added). winget gets locale manifests for the languages D-L41 admits, generated from `FileCat.System`. The Microsoft Store submission keeps declaring `en-US` only until Stage W provides listings | The Store's policy says a description must be localized in each declared language; declaring languages without listings risks certification | [doc] winget manifest schema 1.28.0; Store policy 10.7 (`SOURCES.md` §7); [source] `docs/store/README.md` | `UI_AND_PLATFORMS.md` §7.5 |
| D-L60 | **Linux integration.** Desktop entries get `GenericName[xx]`, `Comment[xx]` and `Keywords[xx]` with POSIX locale suffixes (`pt_BR`, `zh_CN`, `he`); `Name` stays "FileCat". AppStream metainfo gets inline `xml:lang` translations of the summary and each description paragraph. Both are generated at package time into the packaging script's staging folder; the checked-in English files stay as templates, and the RPM takes both from the tarball. `eng/apt/dep11.py`, which rejects translated descriptions today, is extended. Deb, RPM and Arch packages suggest, and neither require nor recommend, a CJK and a Hebrew font package | The specifications' own mechanisms; validators accept them [EX13]. A dependency on 60 MB of fonts, hard or recommended (APT and DNF install recommended packages by default), would punish users who do not read those languages | [spec] Desktop Entry Specification, AppStream (`SOURCES.md` §7); [EX13] | `UI_AND_PLATFORMS.md` §8, L-C11 |
| D-L61 | **macOS integration.** `Info.plist` gets `CFBundleDevelopmentRegion` `en` and `CFBundleLocalizations` with every enabled left-to-right language and every Reviewed right-to-left one (a declared right-to-left language lets macOS lay out its own parts of the window from the right while FileCat is still English); the bundle gets one `<language>.lproj/InfoPlist.strings` (UTF-8) per declared language, written before `codesign`, with English strings until the language's `FileCat.System` component is Reviewed. FileCat reads the preferred languages with `CFLocaleCopyPreferredLanguages` | Without declared localizations macOS runs the application as English and keeps its own panels English [doc]; localization folders are sealed, so they must exist before signing [EX12] | [EX12]; [doc] Apple bundle documentation (`SOURCES.md` §7) | `UI_AND_PLATFORMS.md` §9, L-C11; gate G-EX12-GUI |

### 3.8 Translation and release

| ID | Decision | Reason | Evidence | Binds |
|---|---|---|---|---|
| D-L62 | **Workflow.** A Claude session drafts each catalog from the source catalogs inside the repository's workflow, area by area, with the glossary, the language's style guide and every message's note and role as context; the tool validates each batch; safety-critical messages get a second pass by back-translation (`TRANSLATION_GUIDE.md` §7). No product text goes to any other service. Review states are the four of `CATALOG_FORMAT.md` §6.3, recorded per message | Prompt default. The states map onto what every PO editor already shows | [prompt §1, §7]; [EX14] | `TRANSLATION_GUIDE.md` §7, §8, L-D1 to L-D4 |
| D-L63 | **Ship criteria and review tiers.** A language ships as Preview with complete drafts and zero validation errors. It becomes Reviewed when a native-speaking reviewer has (a) reviewed every message of tier A (buttons, menus, command titles, key bar, titles, labels, columns, choices, questions, typed words, installer, system and native text) and every safety-critical message, and (b) accepted a random sample of 300 messages each from tier B (descriptions, tooltips, status, notifications, dialog bodies, help, hints, accessible text) and tier C (errors, reports, inspector text) with at most 2 % of them needing a change of meaning; a tier that fails is reviewed in full. Partial coverage does not ship: a language without a text for every message is not enabled | Tier A is about 25,000 words, a volunteer's evening work for a week; the whole catalog is about 195,000 words, which no volunteer reviews. Sampling with an acceptance threshold is the localization industry's own practice for large volumes, and the per-message state stays honest about which texts a person has read | [EX1] word counts by sink; [EX14] | §7.5.3, `TRANSLATION_GUIDE.md` §8; open question Q4 |
| D-L64 | **How Preview is shown.** In the language list ("Deutsch (Preview)"), in the one-time offer, in the About dialog's language line ("drafted with AI assistance; not yet reviewed by a native speaker"), and in the release notes' language table. A Reviewed language names its reviewers in About when they agreed to be named | Prompt default: the list and the release notes show each language's state and say how Preview text was made | [prompt §1] | `UI_AND_PLATFORMS.md` §1; §7.5.4 of this plan |
| D-L65 | **User-supplied catalogs are not supported** in the first localized release. The existing `lang/<culture>.json` hook, which gives commands a person's own titles and key-bar labels, stays as a setting of the desktop application: the file moves from beside the executable to the settings folder (owner's answer to Q5, 2026-12-22). A translator tests a language with a build from the repository (`TRANSLATION_GUIDE.md` §9.4) | Build-time validation covers shipped catalogs. The label file is no catalog: it names two texts of a command, FileCat's own text stays the fallback, and no elevated, terminal or worker process reads it | [prompt §6.15, §5]; [source] `CommandTranslations.cs`, `CommandLabelFile.cs`; Q5 | L-A5, L-B2; what user-supplied catalogs would need is in §9.1 R-9 |
| D-L66 | **Test languages.** Three pseudo-languages (`qps-ploc`, `qps-ploca`, `qps-plocm`) are registered with the state `test` and are built only with `-p:FileCatTestLanguages=true`. In such a build they are chosen with `--ui-language`, with `FILECAT_UI_LANGUAGE` or in the Language row; they never appear in a release package or in the language list of one. The dry-run language Welsh (`cy`, all six plural categories) is registered in the same way on the proof branch of package L-C12 only, never on `main` | Windows' own pseudo-locale names are familiar to localization engineers; a build property keeps them out of releases by construction | [prompt §8, §2 item 13] | `CATALOG_FORMAT.md` §11, `TESTS.md` §5, L-C12 |
| D-L67 | **Stage W** (website, README, selected documents, man pages, store listing texts) comes after the first localized release and blocks nothing. Its pages, documents and listings exist only for a Reviewed language, because people meet them before they install. English is the binding language of the license, the privacy policy and every legal text. The stage translates none of them; a courtesy translation that the owner later asks for says in its first line that the English text is binding. Every publication is the owner's decision | Prompt default | [prompt §1] | §7.6 |
| D-L68 | **Budgets.** On the reference machine, with published builds run interleaved. The mechanism (English UI): the sum, over the merge requests of Stages A to C, of each one's median difference in time to the first frame against its merge base is at most 25 ms, or 5 % of the reference commit's time if that is more; private bytes after the first frame grow by at most 8 MB, counted the same way. A language: the time to the first frame in German, Russian, Chinese and Hebrew is at most 10 ms above English on the same build. A cached lookup costs at most 50 ns and a format with two placeholders at most 1 µs in a published program. Each package's installed size grows by at most 30 MB and its download by at most 9 MB against the English-only build; no new file is signed. `TESTS.md` §13 measures them and the release gate enforces them | EX3 measured about 1 ms per catalog and 14 ns per lookup, which leaves a wide margin for time; for size the margin is small (about 25 MB estimated for 27,000 messages in twelve languages), so every candidate reports it. A merge request differs from its merge base by this work alone, so the sum measures the mechanism and nothing else | [EX3]; the size for 27,000 messages is an estimate scaled from EX3's 15,000 | §4.13 |
| D-L69 | **Contributions.** Translations are accepted under the MIT license with a Developer Certificate of Origin sign-off on each commit. `CONTRIBUTING.md` (new, drafted in `TRANSLATION_GUIDE.md` §9) says so and says that machine-translated text from an online service is not accepted | Prompt default; a sign-off is the lightest record of the right to contribute | [prompt §1] | L-D5 |
| D-L70 | **Freeze and rollback.** English text freezes when the release branch is cut; a later English change needs the release owner's agreement and makes its translations Needs review, which a Reviewed language tolerates for at most 20 outstanding tier B/C messages against the frozen review snapshot and none in tier A or safety. Rollback: setting `"enabled": false` for a language in `lang/languages.json`, or building with `-p:FileCatLocalizedCatalogs=false` for every language, and rebuilding the packages | A late defect in one catalog must not hold a release, and must not need a code change | [source] the existing feature properties in `FileCat.App.csproj` | §7.5.2, §7.5.6 |
| D-L72 | **Other scripts.** Not in this wave: Arabic-script languages (need joining and shaping checks in drawn controls and a terminal decision), Indic scripts (shaping, taller lines), Thai (dictionary line breaking, which Avalonia does not have), Japanese and Korean (fonts, input methods, and for Japanese the choice between Chinese and Japanese glyph forms). `TRANSLATION_GUIDE.md` §10.4 says what each needs beyond the next-language checklist | "Cheap" must be an honest claim: it holds for languages in Latin, Cyrillic, Greek, Hebrew and Simplified Chinese script | [prompt §1, §9]; [doc] Avalonia line breaking | `TRANSLATION_GUIDE.md` §10.4 |

### 3.9 Where each item of prompt §8 is decided

| Prompt §8 item | Decisions |
|---|---|
| Catalog mechanism and runtime | D-L01, D-L02, D-L03 |
| Message identity | D-L04 |
| Catalog ownership | D-L05 |
| How Core and the libraries return text; exceptions | D-L06, D-L33 |
| Culture flow | D-L07, D-L14 |
| Elevated and root processes | D-L08 |
| Native and pre-.NET text | D-L09 |
| Formatting API; invariant or regional numbers; plural selection | D-L10, D-L36 |
| Direction formatting | D-L11 |
| Failure behavior and logging | D-L12 |
| Restart flow | D-L13 |
| Conversion order, tooling, analyzer rules, allowlist, ratchet | D-L16, D-L17, D-L18, D-L19 |
| Coexistence with concurrent work | D-L27 |
| Rule for each construction pattern; English changed on purpose | D-L24, D-L25, D-L26; `CONVERSION_RULES.md` §3 |
| Typed replacements; stored and displayed values; binding migration | D-L20, D-L21 |
| Exceptions, reports, inspector labels; labels that stay English | D-L22 |
| Single source of English | D-L23 |
| Style rule; simplification | D-L24 |
| Locale IDs, fallback, endonyms, mapping | D-L28 |
| "System default" and Preview | D-L29 |
| Per-language conventions | D-L30 |
| Persisted text | D-L31 |
| Exports | D-L32 |
| Mixed-language error text | D-L33 |
| Linux `LC_TIME` and `LC_NUMERIC` | D-L34 |
| Sorting of translated lists | D-L35 |
| What mirrors | D-L37 |
| Drawn controls and `FormattedText` | D-L38 |
| Icons | D-L39 |
| Keys under right to left | D-L40 |
| Paths and names in Hebrew text | D-L42 |
| filecat-tui right to left | D-L43 |
| Installers and system integration in Hebrew | D-L44 |
| Testing without a Hebrew reader | D-L45 |
| Desktop: setting, offer, layouts, access keys, tooltips, accessible names, macOS menu, Fluent texts, fonts | D-L46, D-L47, D-L48, D-L49, D-L50, D-L51 |
| Terminal: hint lines, letter commands, width, ambiguous width, undisplayable language, `--help` encoding | D-L52, D-L53, D-L54, D-L55, D-L71 |
| Command search | D-L56 |
| Default shortcuts that break the Ctrl+Alt rule | D-L57 |
| Installers | D-L41, D-L58 |
| Windows integration | D-L59 |
| Linux integration | D-L60 |
| macOS integration | D-L61 |
| Workflow, review states, change tracking, ship criteria | D-L62, D-L63, D-L70 |
| How Preview is shown | D-L64 |
| User-supplied catalogs | D-L65 |
| Pseudo-languages | D-L66 |
| Stage W | D-L67 |
| Performance budgets | D-L68 |

## 4. Architecture and contracts

Signatures are given so that the implementer writes them as they stand; bodies are described, not written. New C#
files use file-scoped namespaces, `Nullable` enabled, and the repository's existing style.

### 4.1 Overview

```
 developers                translators / drafting workflow
     │                                  │
 src/<Project>/Messages/         lang/<language>/<Component>/
   <Area>.messages.json   ──sync──►   <Area>.po        lang/languages.json
     │      │                           │                    │
     │      └──────────┬────────────────┘                    │
 generate              │ validate + compile (every build)     │ compile
     ▼                 ▼                                      ▼
 <Area>.g.cs      obj/…/l10n/<language>.fcat          FileCat.Languages
 (checked in)     obj/…/l10n/MessageIndex.g.cs        (resource of FileCat.Core.dll)
                       │ embedded as FileCat.Catalog.<language>      │
     └────────►  the component's assembly  ◄──────────────────┘
                       │
        Loc (FileCat.Core.Localization): language choice, catalog reader,
        plural rules, formatter, LocalizedText  ──►  both front ends, helpers
```

One tool, `filecat-l10n` (`eng/localization/tool`), performs every arrow. It references no product project: the
build of every component, `FileCat.Core` first, runs it (§4.14). Section 4.14 lists its verbs and the build
integration; §4.16 lists every file and member that changes.

### 4.2 The message API

**Generated accessors.** For every area the tool writes `src/<Project>/Messages/<Area>.g.cs`, which is checked in:

- namespace `<Component>.Messages`, the component being the project's `FileCatComponent` (for example
  `FileCat.Core.Messages`, `FileCat.App.Messages`);
- one `internal static partial class <Area>Msg`, whose members are `public` (the class bounds their visibility;
  the reason is given below);
- for a message without placeholders, a property: `public static string SearchCommands { get; }`;
- for a message with placeholders, a method whose parameters are the placeholders in `args` order, with the
  parameter types of `CATALOG_FORMAT.md` §5.2: `public static string DeletedItem(string name)`,
  `public static string RemovedFromResultSet(long count)`,
  `public static string DeleteDescription(BinKind bin)`. `key` and `command` placeholders whose value is fixed in
  the catalog are not parameters;
- for a **deferred** message, a second member with the suffix `Text` that returns `LocalizedText`
  (`DeletedItemText(string name)`; for a property, `SearchCommandsText`). A message is deferred when its catalog
  entry says so, when its role is `error` or `notification`, and always in the component `FileCat.Terminal` (see
  "The terminal" below). The rewriter sets `deferred` when the sink of the text takes or returns `LocalizedText`;
- for a message with width steps (`fit`), one member that returns the steps, widest first:
  `public static IReadOnlyList<LocalizedText> StayClearBack()` (with the selector and plural parameters, if the
  message has them);
- an XML documentation summary holding the English text as the catalog writes it, placeholders in braces (a
  fixed key too): the `other` text for a plural message, the first variant of a selector and the widest step
  of a message with width steps, with `&`, `<` and `>` escaped for XML and a line break written as a space, so
  that the text shows where the accessor is used;
- a fixed first line, `// <auto-generated/> filecat-l10n 1. Do not edit: change the catalog and run "filecat-l10n generate".`,
  then `#nullable enable`. The file holds no hash and no date: the build compares the whole file with what
  `generate` would write (§4.14).

**What an accessor file looks like.** For an area `Jobs` of `FileCat.Core` with a message of each kind (the
generator writes nothing else; members stand in the catalog's order):

```csharp
// <auto-generated/> filecat-l10n 1. Do not edit: change the catalog and run "filecat-l10n generate".
#nullable enable
namespace FileCat.Core.Messages;

internal static partial class JobsMsg
{
    /// <summary>Search commands</summary>
    public static string SearchCommands => Loc.Text(MessageIndex.Table, MessageIndex.Jobs_SearchCommands);

    /// <summary>Deleted “{name}”.</summary>
    public static string DeletedItem(string name) =>
        Loc.Format(MessageIndex.Table, MessageIndex.Jobs_DeletedItem, 0, 0, false, MessageArg.Name(name));
    /// <summary>Deleted “{name}”.</summary>
    public static LocalizedText DeletedItemText(string name) =>
        Loc.Defer(MessageIndex.Table, MessageIndex.Jobs_DeletedItem, 0, 0, false, 0, MessageArg.Name(name));

    /// <summary>Removed {count} items from the result set. Nothing was deleted.</summary>
    public static string RemovedFromResultSet(long count) =>
        Loc.Format(MessageIndex.Table, MessageIndex.Jobs_RemovedFromResultSet, 0, count, true, MessageArg.Count(count));

    /// <summary>Moves the marked items (or the one under the cursor) to the Recycle Bin; {permanent} deletes permanently.</summary>
    public static string DeleteDescription(BinKind bin) =>
        Loc.Format(MessageIndex.Table, MessageIndex.Jobs_DeleteDescription,
            bin switch { BinKind.RecycleBin => 0, BinKind.MacTrash => 1, BinKind.Trash => 2, _ => Loc.MissingVariant(MessageIndex.Table, MessageIndex.Jobs_DeleteDescription) }, 0, false,
            MessageArg.None, MessageArg.Key(Key0));

    /// <summary>Copied {size} of “{name}” ({percent}).</summary>
    public static string CopiedPart(long size, string name, double percent) =>
        Loc.Format(MessageIndex.Table, MessageIndex.Jobs_CopiedPart, 0, 0, false,
            MessageArg.Size(size, SizeStyle.Exact), MessageArg.Name(name, 40), MessageArg.Percent(percent));

    /// <summary>{key} Back</summary>
    public static IReadOnlyList<LocalizedText> StayClearBack() =>
    [
        Loc.Defer(MessageIndex.Table, MessageIndex.Jobs_StayClearBack, 0, 0, false, 0, MessageArg.Key(Key1)),
        Loc.Defer(MessageIndex.Table, MessageIndex.Jobs_StayClearBack, 0, 0, false, 1, MessageArg.Key(Key1)),
    ];

    private static readonly KeyChord Key0 = KeyNames.Chord("Shift+Delete");
    private static readonly KeyChord Key1 = KeyNames.Chord("F7");
}
```

- **Arguments.** The `args` span holds one `MessageArg` per entry of the message's `args`, in that order; a
  template's marker is the entry's position. The selector's entry is passed as `MessageArg.None` (a text never
  shows it; its value travels as `variant`). A placeholder whose value the catalog fixes (a `key` with a `chord`,
  a `command` with an `id`) is passed by the generated code and is not a parameter.
- **Options travel with the argument.** A type object's options (`max`, `style`) are written into the factory
  call, so the formatter needs no table for a message that is not deferred. The descriptor of a deferred message
  repeats them for `FromStored` (§4.12.1).
- **`MessageArg`'s factories**, one per placeholder type of `CATALOG_FORMAT.md` §5.2 (all `public static`,
  returning `MessageArg`; a `null` string is the empty string):
  `Name(string? value, int max = 80)`, `Path(PathValue value, int max = 160, bool quoted = false)`, `Text(string? value, int max = 256)`,
  `Code(string? value)`, `Msg(LocalizedText? value)`,
  `Count(long value, bool invariant = false)`, `Number(long value, NumberStyle style = NumberStyle.Integer)`,
  `Number(double value, NumberStyle style)`, `Ordinal(long value)`, `Percent(double fraction, bool decimal1 = false)`,
  `Size(long bytes, SizeStyle style = SizeStyle.Unit)`, `Rate(double bytesPerSecond, bool average = false)`,
  `Duration(TimeSpan value, DurationStyle style = DurationStyle.Default)`, `TimeLeft(TimeEstimate value)`,
  `DateAndTime(DateTime local, DateStyle style = DateStyle.Regional)`,
  `Date(DateTime local, DateStyle style = DateStyle.Regional)`,
  `Time(DateTime local, DateStyle style = DateStyle.Regional)`, `Key(KeyChord chord)`, `Keys(params ReadOnlySpan<KeyChord> chords)` (alternatives, `CATALOG_FORMAT.md` §5.2),
  `Command(string commandId)`,
  and the field `None`. A `path` accessor argument is a `PathValue`. A `string` parameter of an accessor is typed by the catalog (`name`, `text`,
  `code`). A `msg` parameter is a `LocalizedText`: the caller passes the `…Text` form of an accessor, the result
  of a `Fmt` joiner or list (`FORMATTING.md` §15: they take and return `LocalizedText`), or
  `LocalizedText.Rendered(text)` for a `string` that a member marked `[DisplayText]` returned. A message whose
  text is passed on as a `msg` value or to a joiner is therefore deferred; the rewriter sets that. The implicit
  conversions of §4.16.1 exist for hand-written calls in tests.
- **Fixed keys and commands.** `KeyNames.Chord(string invariant)` parses a chord with `KeyChord.TryParse` and
  throws `FormatException` for a text it does not accept; the tool has validated every chord of a catalog (V-02),
  so generated code never throws. A `command` placeholder is passed as `MessageArg.Command("file.copy")`, the
  ID as the catalog holds it. That every such ID names a registered command is asserted by
  `CatalogCommandIdsTests.Every_command_placeholder_names_a_registered_command` (`TESTS.md` §3.1), which reads
  the source catalogs and `CommandRegistry.CreateDefault()`; at run time an unknown ID is written as nothing
  and gives one diagnostic line.

**The index.** `MessageIndex.g.cs` is written by the build into the project's intermediate folder and compiled
from there; it is not checked in, so two branches that add messages to one project never conflict in it. It holds
`internal static class MessageIndex`: one `const int` per message (`Jobs_DeletedItem`); the project's
`internal static readonly MessageTable Table`; four bytes per message that no language changes (the number of
selector members, the plural flag, the number of width steps, and the flags `sides`, `english` and "key names
are spoken": `CATALOG_FORMAT.md` §10); and, for every deferred message, a descriptor (its ID, the
placeholder types and their options in `args` order, the selector's member names, the plural placeholder, the
number of width steps; `CATALOG_FORMAT.md` §10.2 gives the encoding), which is what `LocalizedText.FromStored`
needs to find and render a stored reference (§4.12.1). It also declares
the one public type of the component's messages, `public static class <Name>Catalog` with
`public static MessageTable Table => MessageIndex.Table;` (`CoreCatalog`, `AppCatalog`, `TerminalCatalog`,
`PlatformWindowsCatalog`, `ArchivesCatalog`, `RemoteCatalog`, `RecoveryCatalog`,
`ApplicationCatalog`, `PrivilegedHostCatalog`, `ShellHostCatalog`; the name is the component's short name
without dots, plus `Catalog`). An entry point passes the catalogs of the
components its process contains to `Loc.Start` (§4.7.6), so that a stored reference resolves whatever ran before.

A wrong number or type of arguments is a compile error, because the accessor's signature is the message's `args`.
A checked-in accessor file that no longer matches its catalog is a build error (§4.14).

A project that uses accessors has one line in a hand-written file `Messages/GlobalUsings.cs`:
`global using <Component>.Messages;`. `Avalonia` XAML refers to a property with
`{x:Static m:MainWindowMsg.SearchCommands}` and `xmlns:m="using:FileCat.App.Messages"`. The members are `public`
for this reason: the XAML compiler of Avalonia 12.1.4 resolves `{x:Static}` on a public member of an internal
class of the same assembly and refuses an internal member (error AVLN2000) [EX16].

The accessor classes are `internal`, so no accessor is visible outside its assembly: an assembly words its own
text (D-L05). `FileCat.Core` grants `InternalsVisibleTo` to
other product assemblies for other reasons, so the analyzer enforces the rule: a type of another assembly's
`*.Messages` namespace is not used (rule A-15), with the one exception of the `…Catalog` classes in entry points.
A front end obtains Core's text from the Core member that returns it, as today.

**What generated code calls** (`FileCat.Core.Localization.Loc`, public because every assembly's generated code calls
it):

```csharp
public static string Text(MessageTable table, int message);
public static string Format(MessageTable table, int message, int variant, long count, bool plural,
                            params ReadOnlySpan<MessageArg> args);
public static LocalizedText Defer(MessageTable table, int message, int variant, long count, bool plural, int step,
                                  params ReadOnlySpan<MessageArg> args);
```

`variant` is the selector value's position (0 when the message has no selector; the generated code maps the enum to
it with a `switch`), `count` and `plural` drive the plural category, `step` is the width step (0 when the message
has none). `MessageArg` is a readonly struct holding the placeholder's type and its value (`string`, `long`,
`double`, `DateTime`, `TimeSpan`, `KeyChord`, `LocalizedText`). `Defer` copies the arguments into the
`LocalizedText` it returns.

**The terminal.** `TerminalFrame.Put` takes a `string` today and guards it as data. Translated text needs more:
a key row must know which of its parts are keys in every language, and a Hebrew row must be laid out by FileCat's
own ordering code without any control character (§4.5). So in `FileCat.Terminal` text travels as `LocalizedText`
from the accessor to the frame:

- every message of the component is deferred, and the conversion writes the `…Text` accessor at every sink:
  `TerminalFrame.Put(int y, int x, LocalizedText text, …)` (new overload), the status and notice members, and
  `FitKeys(int width, IReadOnlyList<LocalizedText> steps)`;
- `Put(…, string)` stays for data (names, paths, numbers the terminal formats itself): the text is guarded as
  today and laid out as one first-strong run;
- `Put(…, LocalizedText)` renders `text.ToString()` in a left-to-right language (no isolates exist in a terminal
  process, so the guard changes nothing) and `text.ToSegments()` in a right-to-left one (`RIGHT_TO_LEFT.md` §7);
- widths are measured on `text.ToString()`; a text built from several messages is one `LocalizedText` made with
  the joiners of `Fmt` (`Fmt.Sentences`, `Parts`, `LabelValue`, `Gap`, which take and return `LocalizedText`:
  `FORMATTING.md` §15), never a concatenation of rendered strings;
- a Core or library member whose text the terminal shows in a row returns `LocalizedText` (the implicit conversion
  keeps the desktop's call sites as they are). The analyzer reports a string accessor's result, or a `string` that
  came from one, at a terminal text sink (rule A-14), which is how the conversion finds those members.

### 4.3 `LocalizedText`, exceptions and deferred text

`src/FileCat.Core/Localization/LocalizedText.cs`:

```csharp
public sealed class LocalizedText : IEquatable<LocalizedText>
{
    public string? MessageId { get; }             // "Core.Jobs.DeletedItem", with the variant key when it has one
    public override string ToString();            // the process's UI language; cached once Loc is frozen
    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator string?(LocalizedText? text);   // text?.ToString()
    public TextSegments ToSegments();             // the same rendering as segments (§4.5)
    public string ToEnglish();                    // the English catalog, invariant numbers and dates, no isolate
    public string ToStored(bool withRendering = false);           // the stored form of §4.12.1
    public static LocalizedText FromStored(string? stored, string? english = null);   // never throws
    public static LocalizedText Of(MessageArg value);             // a text that is one typed value (a name, a size, a date)
    public static LocalizedText Foreign(string text);             // outside text: Of(MessageArg.Text(text))
    public static LocalizedText Rendered(string text);            // a [DisplayText] string this process rendered earlier: inserted as it is
    public static LocalizedText? Of(Exception exception);         // what Fault attached, or null
    public bool Equals(LocalizedText? other);
    public static bool operator ==(LocalizedText? left, LocalizedText? right);
    public static bool operator !=(LocalizedText? left, LocalizedText? right);
}
```

**Equality.** Two texts are equal when they have the same message ID with the same variant and their arguments are
equal (strings ordinally, numbers and dates by value, nested texts by this rule); two value texts when their
types, options and values are equal; two rendered texts when their strings are equal; a text read from an older record (English only) equals another such text with the same English.
`GetHashCode` agrees. This keeps today's meaning where code compares, groups or deduplicates two texts that have
become `LocalizedText` (`JobIssue.Summarize`, record equality), without rendering them. Searching inside a text or
cutting it stays forbidden (rule A-02 names `LocalizedText` operands too).

`src/FileCat.Core/Localization/Fault.cs`:

```csharp
public static class Fault
{
    public const string DataKey = "FileCat.Text";
    public static TException New<TException>(LocalizedText text) where TException : Exception;
    public static TException New<TException>(LocalizedText text, Exception? inner) where TException : Exception;
    public static TException Attach<TException>(TException exception, LocalizedText text) where TException : Exception;
    public static string English(Exception exception);          // Of(exception)?.ToEnglish() ?? exception.Message
    public static string EnglishDetails(Exception exception);   // type, English message, stack; inner exceptions the same way
}
```

- `New<T>` creates the exception through its `(string)` or `(string, Exception)` constructor (a cached delegate per
  type), with `text.ToString()` as the message, and stores `text` in `Exception.Data[DataKey]`. A type without such
  a constructor is created by its own `new` expression and passed to `Attach`. Calling `New<T>` for such a type
  is a programming error: the analyzer reports the call (rule A-07 covers it: the tool sees the type's
  constructors), and at run time the call throws `MissingMethodException`.
- `EnglishDetails(exception)` has the layout of `Exception.ToString()` with English messages: the type's full
  name, `": "`, `Fault.English(exception)`; then, for the inner exception, a line that starts with `" ---> "`
  and holds its own `EnglishDetails`, followed by the line `"   --- End of inner exception stack trace ---"`
  (an `AggregateException` writes each of its `InnerExceptions` so, with `(Inner Exception #<n>)` and a number
  from 0 before the type); then the exception's `StackTrace` when it has one. Lines end with
  `Environment.NewLine`.
- **Rule for code:** an exception that carries a FileCat sentence is created with `Fault.New` or `Fault.Attach` and a
  `LocalizedText`. `new IOException(JobsMsg.X())` compiles but loses the reference; the analyzer forbids it. Rule
  A-07 reports a string accessor as an exception's message argument, and rule A-12 reports every other exception
  construction in product code whose message argument is not a parameter name (position P-03) and that does not
  go through `Fault`: a message taken from another exception or from a variable (`CONVERSION_RULES.md` §3.10).
- `AppLog` and every diagnostic writer log `Fault.English(exception)`; the two crash-log writers
  (`App.axaml.cs`) write `Fault.EnglishDetails(exception)` instead of `exception.ToString()`. Logs and crash logs
  therefore stay English in every UI language. Rule A-08 also reports an exception object that is interpolated or
  passed whole into a log, trace or crash text.
- `LocalizedText` is also what a job title, a job issue, a notification that is stored, and a report line hold
  where §4.12 says the record keeps a reference.
- `LocalizedText.Of(value)` renders like a placeholder of the value's type: escaped, shortened and isolated by
  that type, in the regional format; `ToEnglish()` gives the invariant form. It is how a single value becomes a
  list item, a part of a joiner or a `msg` argument (`FORMATTING.md` §15).
- `LocalizedText.Rendered(text)` is the bridge for a `string` that a member marked `[DisplayText]` still returns
  (`CONVERSION_RULES.md` §9.2). Its `ToString()`, `ToEnglish()` and stored `en` are the same text, so it must not
  reach a place where English is required: rule A-08 reports it there, and the conversion of that member to
  `LocalizedText` (package L-B5 for the stored titles) removes the bridge.
- A `LocalizedText` is never a member that a serializer writes: records hold its stored form as a string
  (§4.12.1).

### 4.4 The runtime: tables, catalogs, fallback, failure

Files in `src/FileCat.Core/Localization/`:

| File | Type | Role |
|---|---|---|
| `Loc.cs` | `public static class Loc` | Language state, the three calls of §4.2, start-up of §4.7 |
| `UiLanguage.cs` | `public sealed class UiLanguage`, `public enum LanguageState { Source, Preview, Reviewed, Test }` | One registered language. Public, read-only: `string Id`, `string EnglishName`, `string Endonym`, `bool IsRightToLeft`, `LanguageState State`, `bool Enabled`, `string Script` (the ISO 15924 code), `string Sample` (empty for Latin), `string? WindowsName`, `CultureInfo Culture`, `IReadOnlyList<string> Reviewers`. Internal: `IReadOnlyList<string> Match`, `Exclude`; `bool HanSpacing`, `ApostropheBreaks`, `LatinAccessKeys` (the `accessKeys` convention is `latinInParentheses`); `string TypedLetters`; `IReadOnlyList<string> Abbreviations`; `PluralCategory[] Categories`; `PluralRule Plural`; `KeyNameTable KeyNames`; `(char Typed, char Latin)[] LayoutTwins` (arrays, because a list of a value type is compiled at every start, which costs more than reading the registry). `Culture` is made from `Id` at its first use (`CultureInfo.GetCultureInfo("pt-BR")`), and is `CultureInfo.InvariantCulture` for a `test` language and when the runtime cannot create the culture (a process with invariant globalization) |
| `RegistryFormat.cs` | `internal static class RegistryFormat`, `internal sealed record RegistryEntry` | The constants and the pure reader of the resource `FileCat.Languages` (`CATALOG_FORMAT.md` §10.1): `static IReadOnlyList<RegistryEntry>? Read(ReadOnlySpan<byte> resource, out string? problem)`. It uses the base class library alone and is one of the files the tool links (§4.14) |
| `LanguageRegistry.cs` | `public static class LanguageRegistry` | Reads the resource once through `RegistryFormat`. `UiLanguage English`; `IReadOnlyList<UiLanguage> All` (every language the build registers, in list order: disabled ones and, in a test build, test ones included); `IReadOnlyList<UiLanguage> Shipped` (the languages a person can choose: `Enabled`, not `Test`, in list order; the Language setting and the matching of §5.2 use it); `bool HasChoice` (`All` holds an enabled language besides English, a test language included in a build that contains it: while it is false the language setting does not exist for the user, `UI_AND_PLATFORMS.md` §1.1); `bool TryGet(string? id, out UiLanguage? language)` (exact, ordinal, over `All`). A language that is registered but not `Enabled` has no catalog in the build; `CATALOG_FORMAT.md` §7.4 says what each kind of build registers and embeds. Internal, for tests: `static IReadOnlyList<UiLanguage> Parse(ReadOnlySpan<byte> resource)` |
| `MessageTable.cs` | `public sealed class MessageTable` | One per assembly: `MessageTable(Assembly assembly, string component, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> slotLayout, StaticBytes descriptors)`; opens catalogs lazily. `slotLayout` and `descriptors` are the encoded tables of §4.2 and `CATALOG_FORMAT.md` §10 and §10.2, written by the tool as byte data in properties of the form `private static ReadOnlySpan<byte> Descriptors => new byte[] { … };`, which the compiler keeps in the assembly's data without an allocation. `descriptors` is a function that hands them out (`static () => Descriptors`), so that a start copies none of its bytes: they are the largest part of the index (nearly a megabyte for the libraries), and only a stored reference needs them. They are not UTF-8 string literals: the tables hold bytes that are no valid UTF-8. Internal, for tests: `static MessageTable ForTest(string component, IReadOnlyDictionary<string, byte[]> catalogsByLanguage, ReadOnlySpan<byte> shapeHash, ReadOnlySpan<byte> slotLayout, ReadOnlySpan<byte> descriptors)`, a table over catalogs held in memory |
| `CatalogReader.cs` | `internal sealed unsafe class CatalogReader` | Reads one compiled catalog through the resource stream's pointer, without a copy |
| `MessageFormatter.cs` | `internal static class MessageFormatter`; `public readonly struct TextSegments` (a rendered text as a list of `TextSegment`: its text, its kind (`Literal`, `LeftToRight`, `RightToLeft` for a `{rtl:…}` of a catalog, `FirstStrong`, `Path`, `OrderedTerminalEvidence`), its placeholder's type and, for a key, its chord; and `bool LeftToRightBase`, true when the whole text is a left-to-right paragraph although the UI language is right to left: a message served from the English catalog, and a message with the field `sides`, `RIGHT_TO_LEFT.md` §5.2 and §5.4); `public readonly record struct TextSegment(string Text, SegmentKind Kind, string? PlaceholderType, KeyChord? Key, IReadOnlyList<TextSegment>? Parts = null)`. A `Path` carries escaped components as left-to-right parts and delimiters as literal parts, with `Text` their logical concatenation. `OrderedTerminalEvidence` carries the terminal helper's already ordered, escaped text. | Substitution, escaping and isolation (§4.5) |
| `PluralRules.cs` | `internal readonly struct PluralOperands`, `internal sealed class PluralRule`, `public enum PluralCategory { Zero, One, Two, Few, Many, Other }` | §4.6 |
| `LocalizedText.cs`, `Fault.cs` | §4.3 | |
| `Fmt.cs`, `Fmt.Numbers.cs`, `Fmt.Sizes.cs`, `Fmt.Time.cs`, `Fmt.Lists.cs` | `public static partial class Fmt` | The formatting functions of `FORMATTING.md` |
| `RegionalFormat.cs` | `public sealed class RegionalFormat` | The number and date cultures of the operating system (D-L34): `CultureInfo Numbers`, `CultureInfo Dates`, `static RegionalFormat Invariant`. Internal: `static RegionalFormat Detect(Func<string, string?> environment, CultureInfo current, bool unix)` (the pure rule of `FORMATTING.md` §1; `Loc.Start` calls it with the process environment and `CultureInfo.CurrentCulture`), `static RegionalFormat ForTest(string numbers, string? dates = null)` (culture names; `dates` defaults to `numbers`) |
| `KeyNames.cs` | `public static class KeyNames`; `public enum KeyNameUse { Display, Terminal, Spoken }` | `string Display(KeyChord chord)` (the use is `KeyNames.DefaultUse`), `string Display(KeyChord chord, KeyNameUse use)`, `string Display(KeyChord chord, UiLanguage language, KeyNameUse use)`. `KeyNames.DefaultUse` is `Display`; `Loc.Start` sets it to `Terminal` for `StartKind.Terminal`, and `Loc.Freeze` fixes it, so the terminal's messages need no extra argument (`FORMATTING.md` §11.1) |
| `TextDirection.cs` | `public static class TextDirection`; `public enum FirstStrong { None, LeftToRight, RightToLeft }` | `bool HasRightToLeft(ReadOnlySpan<char> text)` (a character of class R or AL); `FirstStrong OfFirstStrong(ReadOnlySpan<char> text)` (rules P2 and P3 of UAX #9); `string IsolateLeftToRight(string text)`, `string IsolateFirstStrong(string text)` (wrap in U+2066 or U+2068 and U+2069); `string StripIsolates(string text)` (§4.5). The class tests use the same Unicode 15.1.0 bidi class ranges as baseline `TerminalUnicode.ClassOf`. In L-A3 extend `eng/unicode/generate_terminal_unicode.py` to also emit the class table for Core, with the same version check and lookup default as the terminal generator. `TextDirection` walks scalars and tests classes R, AL and L in that table. `Scripts.Of` remains the separate script test. |
| `SystemLanguages.cs`, `.Windows.cs`, `.Unix.cs`, `.MacOS.cs` | `internal static partial class SystemLanguages` | The operating system's ordered language list (§4.7.2) |
| `LanguageMatcher.cs` | `internal static class LanguageMatcher` | §5.2 |
| `LanguageChoiceFile.cs` | `public static class LanguageChoiceFile` | `language.json` (§4.7.4) |

**Loading.** A `MessageTable` opens the catalog `FileCat.Catalog.<id>` of its assembly at the first lookup, and the
English catalog when it first needs it (a fallback, `ToEnglish`, or English as the UI language). `CatalogReader`
accepts a catalog only if: the magic and version match; the shape hash equals the table's; the message and slot
counts equal the table's layout for that language; every offset is ascending and inside the resource. Otherwise the
table marks that language unavailable for this component, records one diagnostic line ("Localization: catalog
<component>/<language> was not used: <reason>", English, once per component) and serves English. Every
diagnostic line of `Loc`, of the registry or of a table begins with "Localization: ", so that a check can find
them, and is written with `AppLog.Warn` when the log has a file; until then
it is kept in `Loc.PendingDiagnostics` (at most 32 lines), which the entry point writes after
`AppLog.Initialize`. A process that never has a log file (an elevated one) drops them.

**Lookup.** `Text` returns the cached string of a message without placeholders (decoded from UTF-8 on first use;
the same instance afterwards). `Format` decodes and parses the template once per slot into literal and placeholder
segments, then formats.

**Fallback.** A slot whose state is Missing already holds the English text (the compiler copied it). There is no
other fallback chain: language → English.

**Failure.** These calls never throw and never return an ID:

| Condition | Result |
|---|---|
| Catalog of the UI language missing or rejected | English for that component |
| English catalog missing or rejected (a damaged installation) | Every message of that component is the fixed text "FileCat cannot read its own text (<component>). Reinstall FileCat." This one literal is compiled into `MessageTable.cs` and carries the marker `// l10n: technical (shown when no catalog can be read)`; it is not a catalog message. The log names the reason. A catalog that the build itself made cannot be in this state: the index is generated from the same catalogs in the same build (§4.14) |
| The registry resource is missing or fails its checks | The registry holds English alone; one diagnostic line |
| A template names an argument that the call did not pass, or holds a lone marker byte (a damaged text block behind an intact header) | The placeholder is written as nothing |
| A value cannot be formatted (an out-of-range date, NaN) | The type's invariant fallback from `FORMATTING.md` §14 |
| `variant` or the plural category has no slot (cannot happen with generated code) | The message's first slot |

**Threads.** `Loc`'s state is written once before any other thread reads it (§4.7.6). Catalog and template caches
are arrays of references filled by idempotent decoding; a race stores the same value twice.

**Test hosts.** A test process calls entry points and `Loc.Start` many times, in parallel. `tests/TestHost.cs`
(`TESTS.md` §2), a file compiled into every test project and into nothing else, sets `Loc.TestHost = true` in a
module initializer. While it is set, `Start`, `OpenProfile` and
`Freeze` compute and return their decision but apply nothing: the process stays English, nothing freezes and no
call throws. One thing a `Start` in a test host does keep: the catalogs it was given are added to the process's
list (a set; adding is idempotent, because a component has one table), so that a stored reference resolves in a
test as in the product. A test that calls no entry point adds them with `Loc.AddCatalogsForTest(params
ReadOnlySpan<MessageTable> catalogs)` (internal). `Loc.Regional` of a test host is not fixed either: it is made
from `CultureInfo.CurrentCulture` at each use, so that the existing tests that steer formats by setting that
culture (twenty files at the baseline, `INVENTORY.md` §9) keep steering them after the conversion; an override
of `UseForTest` comes first. Tests change the language with `UseForTest`. The few tests that assert process-wide effects (the
cultures, the Windows preferred UI languages) start a child process. Because an entry point applies nothing in
a test host, the two process defaults that an entry point would set are set by the test project of that front
end, in its own module initializer: `tests/FileCat.Terminal.Tests` sets `KeyNames.DefaultUse` to `Terminal`,
and `tests/FileCat.App.Tests` sets `Loc.IsolationEnabled` from package L-C7 on. A test of another project that
needs either passes it to `UseForTest`.

**Overrides.** `Loc.UseForTest(string languageId, bool? isolation = null, KeyNameUse? keyNames = null,
RegionalFormat? regional = null)` returns an `IDisposable` that overrides the language, and optionally the two
process defaults and the regional format, for the current asynchronous flow (an `AsyncLocal`, consulted only
while at least one override is active), so that parallel tests can run in different languages. An internal
overload takes a `UiLanguage` in place of the ID, for a fixture language that `LanguageRegistry.Parse` made from
a fixture registry (`TESTS.md` §1 describes the fixtures). It exists in every build but accepts a `test` language only when the registry
was built with test languages. `Loc.EnglishScope()` uses the same mechanism to render English with invariant
formats for stored documents (§4.12.2), and `Loc.LanguageScope(UiLanguage language)` to render the Preview offer and
the restart prompt in the language they are about (`UI_AND_PLATFORMS.md` §1.3 and §1.4). Product code uses no other
override, and the analyzer reports any other call of the three (rule A-06).

### 4.5 Formatting, escaping and isolation

`MessageFormatter` writes each placeholder by its type, through `Fmt` (`FORMATTING.md` gives every rule). Two
properties matter for the architecture.

**Untrusted values are escaped where they enter.** `name`, `path` and `text` values pass through
`DisplayNameEscaping.Escape` and the shortening rule of their type inside the formatter. No call site escapes a value
that it passes to an accessor, and no call site escapes the accessor's result: the 109 places that pass an
exception's message through `Formatters.SafeName` change to pass the exception (or its `LocalizedText`) as a `msg` or
`text` value (`CONVERSION_RULES.md` §3.10).

**Isolation depends on the front end and the direction.**

| Output | UI language left to right | UI language right to left |
|---|---|---|
| Desktop string (`Loc.IsolationEnabled` is true). The table of `FORMATTING.md` §9.3 gives the isolate of every placeholder type and is the test data; this row states its principle | A value that contains a character of bidirectional class R or AL is wrapped, in the isolate that the right column names for its type. A value without such a character is not wrapped | Every placeholder is wrapped. In U+2068 … U+2069 (first-strong isolate): `name` and `text`, and the values that hold words of the UI language, which are `size`, `rate`, `duration`, `timeLeft`, `date`, `time`, `dateTime`, `key` and `command` (a Hebrew unit or month name must stand at the left of its number; a value that begins with a Latin letter stays left to right). In U+2066 … U+2069 (left-to-right isolate): `path`, `code`, `count`, `number`, `ordinal` and `percent`. A `msg` value is not wrapped (it is text of the UI language). A text that is served from the English catalog (a missing translation, or a message marked `english`) is wrapped as a whole in U+2066 … U+2069, and so is a message marked `sides` (the two sources of a comparison in the order of their places, `RIGHT_TO_LEFT.md` §5.4) |
| Terminal, workers, helpers without a window (`Loc.IsolationEnabled` is false) | No control character, ever. A string is the plain text. `LocalizedText.ToSegments()` gives the same text as segments with their kinds, and the frame writer orders them (`RIGHT_TO_LEFT.md` §7) | Same |
| English for records and logs (`ToEnglish()`, the `en` of a stored form, `Fault.English`, everything rendered inside `Loc.EnglishScope()`) | No isolate | No isolate |

`Loc.IsolationEnabled` is false until a front end sets it before `Loc.Freeze`. The desktop application sets it in
package L-C7, in the commit that adds the places where isolates are removed; filecat-tui and the processes
without a window never set it. Until L-C7, and in every English-only build before it, no rendered text holds an
isolate, so Stages A and B change nothing that leaves the screen.

`TextDirection.StripIsolates(string)` removes U+2066 to U+2069. It is applied to text that leaves the screen: the
clipboard, saved reports and exports, logs, and accessible names and announcements. It is safe because user data
never holds these characters unescaped.

The isolates are produced only by the formatter and by the compiler's `{ltr:…}` and `{rtl:…}` directive (which a
process without isolation renders as its plain content, and `ToSegments` as a segment of that direction). The
existing guards are unchanged and still escape such a character anywhere in user data. `TESTS.md` §8.2 asserts that
no rendered text of a mirrored-pseudo-language run contains the escape sequences `\u2066` to `\u2069`, which would
mean that composed text was escaped a second time.

### 4.6 Plural rules

- `eng/localization/cldr/plurals.json` is the cardinal section of CLDR 49's `plurals.json`, copied unchanged, with
  its license notice in `THIRD-PARTY-NOTICES.md` (Unicode License v3). The tool compiles the rule set of each
  registered language (`pluralRule` in `lang/languages.json`) into a rule program inside `FileCat.Languages`.
- `PluralOperands` holds the operands of UTS #35: `n`, `i`, `v`, `w`, `f`, `t`, `e` (and `c` as a synonym of `e`).
  `PluralOperands.From(long value)` and `PluralOperands.From(decimal value, int visibleFractionDigits)` build them
  from the number **as it is displayed**. FileCat never writes a number in compact notation, so `e` is always 0;
  a rule that tests `e` or `c` is compiled and evaluates with 0.
- `PluralRule.Select(PluralOperands operands)` returns the first category whose condition holds, else `Other`. The
  rule language has `and`, `or`, `=`, `!=`, `%`, value lists and ranges; the tool rejects anything else.
- A translation holds integer categories (`CATALOG_FORMAT.md` §7.3). When a message is formatted with a category
  that the catalog has no slot for, which only a fraction can cause, the slot of `Other` is used, or the last slot
  where the language's integer list has no `Other` (Polish, Russian, Ukrainian: `many`).

### 4.7 Choosing the language

#### 4.7.1 Inputs, in order

| Order | Input | Used by |
|---|---|---|
| 1 | The optional argument `--ui-language <id>` or `--ui-language=<id>` in the slot below | Interactive entry points, the privileged helper and the Windows context-menu host |
| 2 | The environment variable `FILECAT_UI_LANGUAGE` | Ordinary processes only. An elevated or root process ignores it |
| 3 | `language.json` in the profile's settings folder (§4.7.4) | Ordinary processes, once the profile is known |
| 4 | The operating system's ordered language list (§4.7.2), matched by §5.2 | Ordinary processes |
| 5 | English | Everything else |

L-A4 adds `LanguageArguments.cs` to `FileCat.Core.Localization`. Its public
`LanguageArguments.Take(ReadOnlySpan<string> args, int slot)` returns
`(string? Id, string[] Remaining, bool Invalid)`. Indices exclude the executable name.

| Entry | Slot and consumption |
|---|---|
| Desktop, terminal, administrator relaunch and screenshot or process probe | Index 0. Remove the one prefix before option parsing or forwarding. The existing dispatch still decides the launch role. An exact-argument protocol worker rejects a language prefix and keeps its existing grammar. |
| `FileCat --native-context-menu` | Index 1 after the verb. Remove the language option before reading coordinates and paths. |
| Privileged helper | Index 4 after the complete `--plan <path> --sha256 <digest>` prefix. Remove the language suffix before validating the remaining argument count. |

`Take` inspects only its slot. A token of the exact option name consumes the next token as its value if present,
nonempty and without a leading `--`. The equals spelling requires a nonempty value. A malformed occurrence or a
second adjacent language option makes the language option invalid. Managed interactive parsers then use their
existing usage-error path. For a malformed privileged suffix consisting solely of language-option tokens and their
values, the helper uses English and checks the original operation grammar. Other extra arguments remain usage
errors. An out-of-slot language token stays with the existing parser as ordinary input. A location, option value,
quoted argument or token after `--` cannot be rescanned for a language. The managed entry point gives `Loc.Start`
only the selected candidate, then passes `Remaining` to its downstream parser. Textless workers pass null.

An ID is accepted only if `LanguageRegistry.TryGet` finds it by exact, ordinal comparison among the languages the
build contains. An ID that is not found is ignored, the next input applies, and one English diagnostic line is
recorded (§4.4). An ID is never used to build a path or a resource name before that check.

#### 4.7.2 The operating system's list

`SystemLanguages.Read()` returns BCP 47 tags, most preferred first, and never throws (a failure gives an empty list).

| System | Source | Notes |
|---|---|---|
| Windows | The value `Languages` (`REG_MULTI_SZ`) of `HKEY_CURRENT_USER\Control Panel\International\User Profile`; then the tags of `GetUserPreferredUILanguages(MUI_LANGUAGE_NAME)` that are not yet in the list | The registry value is the user language list that Settings shows; the API alone returned only the display language [EX2-W] |
| macOS | `CFLocaleCopyPreferredLanguages` (CoreFoundation) | Honors the per-application language of System Settings and the `-AppleLanguages` argument; returns `he` for `iw` [EX12] |
| Linux and other Unix | If the messages locale (`LC_ALL`, else `LC_MESSAGES`, else `LANG`) is unset, `C`, `POSIX` or starts with `C.`: an empty list. Otherwise the entries of `LANGUAGE` (split at `:`), then the messages locale | GNU's own rule: `LANGUAGE` is ignored in the C locale. .NET reads none of this list [EX2-L] |

A POSIX locale name becomes a tag by dropping the charset (`.UTF-8`) and turning `_` into `-`; a modifier
`@latin` becomes the script subtag `Latn`, `@cyrillic` becomes `Cyrl`, any other modifier is dropped.

#### 4.7.3 Matching

§5.2 has the table. `LanguageMatcher.Match(IReadOnlyList<string> tags, IReadOnlyList<UiLanguage> shipped)` returns
the first shipped language that a tag selects, walking the tags in order. It does not use `CultureInfo`.

#### 4.7.4 The stored choice

`language.json`, in `AppPaths.SettingsDirectory`, beside `settings.json` and `terminal-theme.json`:

```json
{ "schemaVersion": 1, "language": "System",
  "previewOffered": { "desktop": ["de"], "terminal": [] },
  "disabledNoticeShown": [], "fontNoticeShown": [] }
```

- `language` is `"System"` or a catalog ID. A value that is not an ID this build registers reads as
  `"System"` for this process and is **kept in the file**: it may be a language of a newer FileCat or of the other
  front end, which is released separately. A value that this build registers but does not enable (`UiLanguage.Enabled`
  is false: the rollback of §7.5.6) gives English and the notice of §4.7.5; the two cases differ because the
  registry lists a disabled language (`CATALOG_FORMAT.md` §7.4).
- `previewOffered` lists, per front end, the Preview languages whose one-time offer was answered or closed there
  (`UI_AND_PLATFORMS.md` §1.3). `disabledNoticeShown` lists the stored languages for which the notice "not
  included in this version" was shown, and `fontNoticeShown` the languages for which the desktop showed the
  missing-font notice (§2.6 there).
- The types (`src/FileCat.Core/Localization/LanguageChoiceFile.cs`, all public):

  ```csharp
  public enum FrontEnd { Desktop, Terminal }
  public sealed record LanguageChoice(string Language, IReadOnlyList<string> OfferedDesktop,
      IReadOnlyList<string> OfferedTerminal, IReadOnlyList<string> DisabledNoticeShown,
      IReadOnlyList<string> FontNoticeShown, bool ReadOnly)
  {
      public static LanguageChoice Default { get; }   // "System", empty lists, not read-only
  }
  public sealed class LanguageChoiceEdit
  {
      public string? Language { get; set; }             // null: unchanged; else "System" or an ID
      public void AddOffered(FrontEnd frontEnd, string id);
      public void AddDisabledNotice(string id);
      public void AddFontNotice(string id);
  }
  public static class LanguageChoiceFile
  {
      public const string FileName = "language.json";
      public static LanguageChoice Read(string settingsDirectory);
      public static bool Update(string settingsDirectory, Action<LanguageChoiceEdit> edit);
  }
  ```

- `Read` returns `LanguageChoice.Default` when the file is missing, larger than 4 KiB, not a regular file, or
  does not parse; it never throws. It uses the bounded regular-file check of `SharedStateFile.ReadPrimary` for both read and update. On Linux and
  macOS use `UnixFiles.OpenRegularFileForRead`. On Windows reject `Directory` and `ReparsePoint` attributes
  before opening with `FileMode.Open`, `FileAccess.Read` and `FileShare.Read`.
  `Language` is the stored string as it stands, also when this build does not know it. `ReadOnly` is true when
  the file's `schemaVersion` is higher than 1; the front ends then show the Language row read-only.
- `Update` is the only writer. Check authority before touching the directory. Use
  `WorkspaceAutosaveSlot.WithShortWriterLock(path, verify => …)` from `FileCat.Core.State` for the whole
  read/edit/write operation. It verifies the local private directory, holds `language.json.writer.lock` and
  bounds contention to its existing 500 ms wait. Inside the claim reread the primary, using the no-link regular
  file checks of `SharedStateFile.ReadPrimary` and a 4 KiB bound. A genuinely missing primary starts with the
  default object. A present but invalid, unreadable, linked, oversized or newer-schema primary fails the edit.
  Apply only the specified field changes and union the per-front-end and notice sets with the current values.
  Keep unknown fields and entries. A successful explicit choice replaces the current language under the same
  claim. Reject an edited JSON object larger than 4 KiB before publishing it.
  Use `JsonFileStore.SaveSettingsBytes` with `mayReplace` checking the held claim and that the primary still has
  the bytes just read or is still absent. A pre-publication claim or I/O failure returns false with one diagnostic and leaves the primary intact.
  If the final claim check fails after replacement, return false with that outcome in the diagnostic and reread
  on retry. Edits are idempotent. The UI shows the save-failed message.
- An elevated or root process neither reads nor writes it.

#### 4.7.5 Preview languages, and what happens when a language's state changes

- The stored choice may name a Preview language: the user chose it.
- When the choice is `"System"` and the first matching language is Preview, FileCat starts in English and
  `LanguageDecision.PreviewOffer` names that language, unless `previewOffered` already lists it for this front
  end. The front end shows the offer (`UI_AND_PLATFORMS.md` §1.3) and records the answer: "Use" stores the
  language, "Keep English" stores `en`, closing the offer stores nothing.
- When the first matching language is Reviewed, FileCat uses it.
- A `test` language exists only in a build that contains it. There it is selected by input 1 or 2 and by the
  stored choice (the Language row of such a build lists the test languages, `UI_AND_PLATFORMS.md` §1.2); the
  system's list never selects it. In a release build its ID is an unknown ID like any other.

Between two releases a language's state can change. The outcome follows from the rules above; it is stated here
so that nobody has to derive it, and `LanguageSelectionTests` has one method per cell:

| Change | The stored choice names that language | The stored choice is "System" | The stored choice is another language or `en` |
|---|---|---|---|
| Preview becomes Reviewed | It stays in use | "System" now selects it without asking. A person who answered the offer with "Keep English" has `en` stored and stays in English | Nothing changes |
| Reviewed becomes Preview (the tolerance of §7.5.2 was exceeded) | It stays in use: the person chose it | FileCat starts in English and shows the offer, once, in the first release where this is so | Nothing changes |
| Enabled becomes disabled (§7.5.6) | English; `LanguageDecision.DisabledChoice` names the language until its ID is in `disabledNoticeShown`, and the front end shows the notice "not included in this version" once (it then records the ID in `disabledNoticeShown`); the ID stays in the file, and a later release that includes the language uses it again | "System" skips the language: the next match, or English; no notice | Nothing changes |
| A language is added | Not possible | "System" selects it when it is the first match and Reviewed, or offers it when it is Preview | Nothing changes |

#### 4.7.6 Start-up order and freezing

```csharp
public static LanguageDecision Start(string? argumentLanguage, StartKind kind, params ReadOnlySpan<MessageTable> catalogs);  // inputs 1, 2, 4, 5
public static LanguageDecision OpenProfile(string? settingsDirectory, Func<UiLanguage, bool>? canShow = null);  // adds input 3, then freezes
public static void Freeze();                                           // for processes without a profile
public enum StartKind { Application, Terminal, Worker }
public sealed record LanguageDecision(UiLanguage Language, LanguageSource Source, UiLanguage? PreviewOffer, string? MatchedSystemTag,
    UiLanguage? Suppressed, UiLanguage? DisabledChoice, string StoredChoice, bool ChoiceIsReadOnly);
public enum LanguageSource { English, Argument, Environment, Stored, System }

public static LanguageDecision Decision { get; }                       // of the last of Start and OpenProfile
public static UiLanguage Resolve(string choice, Func<UiLanguage, bool>? canShow = null);   // what a start would run in

internal static class LanguageSelection   // pure: no process state is read or written
{
    internal static LanguageDecision Decide(in LanguageInputs inputs);
}
internal readonly record struct LanguageInputs(string? Argument, string? EnvironmentValue, LanguageChoice? Stored,
    IReadOnlyList<string> SystemTags, bool ElevatedOrRoot, StartKind Kind, IReadOnlyList<UiLanguage> All,
    FrontEnd FrontEnd, Func<UiLanguage, bool>? CanShow);
```

- **The choice is a pure function.** `LanguageSelection.Decide` applies §4.7.1 to §4.7.5 and §4.9 to the inputs it
  is given; every rule of this section is tested on it (`TESTS.md` §3.3). `Start` and `OpenProfile` gather the
  inputs, call it and apply the result. `Source` is the input that has decided, or the one asked last when none has
  (`English` for an elevated process or a worker without a usable argument). `PreviewOffer` is set only when the system's
  list decides, and `DisabledChoice` only when the stored choice does: a person who asks for a language today is not
  told about an older choice. `canShow` is asked for the selected language and for an offered one, never for English.
- Each managed entry point determines its role and takes the language slot before it calls `Start` and before
  any text is rendered (§4.16.2). Whether the process is
  elevated or root comes from the existing `FileCat.Core.State.ProcessAuthority.IsElevatedOrRoot` [code]; the
  caller cannot say otherwise. A test sets it for its own asynchronous flow with the existing internal
  `ProcessAuthority.Assume(bool)`, which is how the tests of `LanguageChoiceFile` and of `Start` cover the
  elevated case. `All` is `LanguageRegistry.All`: `Decide` accepts an argument or an environment value only for
  a language that is `Enabled` (a `test` language from these two inputs and, in a test build, from the stored choice, §4.7.5), treats a stored ID that is
  registered but not enabled as the row "Enabled becomes disabled" of §4.7.5, and matches the system's list
  against the enabled languages that are not `test`. `FrontEnd` is `Terminal` for `StartKind.Terminal` and
  `Desktop` otherwise; it selects the list of `previewOffered`. `catalogs` are
  the `…Catalog.Table` values of the components the process contains (§4.2).
- `StartKind.Terminal` is passed by filecat-tui's session entry points: such a process shows key names in their
  terminal form (`FORMATTING.md` §11.1) and never isolates (§4.5). Until the last commit of package L-B14 it
  also gets `RegionalFormat.Invariant` as `Loc.Regional` (package L-A4 writes that line of `Loc.Start`, and
  `LocStartTests.Terminal_start_uses_invariant_numbers` holds it until L-B14 deletes that method and adds
  `TerminalNumberTests`): the terminal forces invariant numbers today, and the
  texts of the libraries, which are converted first, must not bring regional separators to a terminal whose
  frame writer cannot map them yet. `StartKind.Worker` is a process that words
  nothing for people: it uses the argument or English, reads nothing else (some workers run in a sandbox that
  must not open the registry or a file) and freezes at once.
- **Cultures.** `Start` sets `CultureInfo.CurrentUICulture` and `CultureInfo.DefaultThreadCurrentUICulture` to the
  language's culture (English for a `test` language) and leaves `CurrentCulture` alone. It does neither for
  `StartKind.Worker`, nor in a process that runs with invariant globalization (the archive workers do, and
  creating a culture there can throw). Detect invariant mode in .NET 10 order. Use
  `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT` when it is `1` or `0`, or case-insensitive `true` or `false`.
  Otherwise use `AppContext.TryGetSwitch("System.Globalization.Invariant", out value)`, defaulting to false.
  This check creates no culture. `Start` never throws.
  [.NET runtime configuration precedence](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/#environment-variables).
- **Windows.** Apply the selected explicit or matched language to the process MUI list, using the matched
  system tag or the registered `windows` tag and a double-NUL-terminated buffer. Explicit English is a choice.
  English due to fallback, a Preview offer, suppression or a test language supplies no MUI override. If an
  earlier phase applied an override and the final decision supplies none, clear it with a null buffer.
  On failure or zero accepted languages, use Windows' normal fallback. The context-menu host is the one worker
  that applies MUI, from its validated argument. Other workers and worker protocols keep their current state.
  MUI controls the process preference for Windows resources and does not change the regional format.
  [Microsoft Win32 API](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-setprocesspreferreduilanguages).
- Text shown before the profile is open (a start-up refusal, `--help`, the "no display" message) uses the decision of
  `Start`.
- `OpenProfile` is called once, after the settings folder is known and before the first window, frame or dialog of
  the session is created. The desktop application calls it in `Program.Main`, before Avalonia is configured,
  because the font fallback of decision D-L51 depends on the UI language and is fixed when Avalonia starts. If the
  stored choice selects another language than `Start` did, `Loc` switches; nothing was rendered from the profile
  yet.
- **Who freezes.** A desktop or terminal process freezes in `OpenProfile`. A worker freezes inside `Start`. The
  elevated helper (`FileCat.PrivilegedHost`) calls `Loc.Freeze()` as the statement after `Loc.Start`. The two
  screenshot tools call `Loc.OpenProfile(null)`.
- **Calling again.** A second `Start` in one process returns the first decision and changes nothing. After
  `OpenProfile` or `Freeze`, a call of `OpenProfile` or `Freeze` throws `InvalidOperationException` (a programming
  error; its message is not a catalog message). In a test host none of the three applies or throws (§4.4).
- When `canShow` returns false for the language that the inputs select, `Loc` uses English and `Suppressed` holds
  that language. Only filecat-tui passes it. `UI_AND_PLATFORMS.md` §5.5 gives its rules and the order of the calls in
  `RunSession`: everything it reads is fixed before the session starts.
- Text written to a console before the screen starts is English when the UI language is right to left, and on
  Unix when the locale is not UTF-8 (`UI_AND_PLATFORMS.md` §5.7): `ConsoleText` writes the English rendering then (`text.ToEnglish()`), and no entry point opens a scope for it. Until package L-C10 adds `ConsoleText`, the entry points write their console messages with `Console.Out` and `Console.Error` as today; that is English, because no other language is enabled before Stage D.
- `Loc.Language` before `Start` is English.
- **The decision stays readable.** `Loc.Decision` returns the decision of the last of `Start` and `OpenProfile`
  (before `Start`: English with the source `English`). Everything that needs it after the start reads it there:
  `App.axaml.cs` for the offer, the Language row for the source of an override, `environment.txt`,
  `LocalizedApplication.Configure` and `FontFallbackPlan.For`, and the terminal session for `Suppressed`,
  `DisabledChoice` and `PreviewOffer`. In a test host it is the decision of English, and inside a
  `Loc.UseForTest` scope a decision of that scope's language with the source `Argument`.
- **What a choice would select.** `Loc.Resolve(choice)` answers "which language would FileCat run in if it
  were started now with this stored choice" (`"System"` or an ID): it calls `Decide` with no argument and no
  environment value, the system's list read again, the file's recorded offers, this process's front end and
  authority, and `canShow`, and returns the decision's language. It changes nothing. The Language row's first
  item, the condition of the restart prompt and the terminal's page use it
  (`UI_AND_PLATFORMS.md` §1.2, §1.4 and §1.7).

#### 4.7.7 Restart

A changed choice applies at the next start. filecat-tui says so with the key that quits and does not start itself
again, because a terminal program that replaces itself would break the shell's job control and the hosts'
hand-over. The desktop application offers **Restart now** and **Later** (`UI_AND_PLATFORMS.md` §1.4).

`AppRestart` (new, `src/FileCat.App/Services/AppRestart.cs`):

```csharp
internal static class AppRestart
{
    internal static bool CanRestart(MainViewModel vm, out LocalizedText reason);
    internal static void Request(Window mainWindow);      // sets Requested, then mainWindow.Close()
    internal static void Cancel();                        // clears Requested
    internal static bool Requested { get; }
    internal static void StartIfRequested();              // called last in the application's Exit handler
    internal static ProcessStartInfo BuildStartInfo(RestartInputs inputs);   // pure
    internal static IDisposable UseStarterForTest(Func<ProcessStartInfo, bool> starter);   // for this asynchronous flow
}
internal sealed record RestartInputs(string? AppImage, string? ProcessPath, string EntryAssembly, string? Profile,
    string? DataRoot, string? AnalysisScratch, bool NewInstance, string? NamedWorkspace, int ProcessId);
```

- **When it is allowed.** `CanRestart` returns what `vm.CanCloseImmediately(reviewAnalyses: true)` returns, the
  test that the window's own closing uses. That member is the conjunction of three conditions [code:
  `MainViewModel.Operations.cs`], and `CanRestart` reads the same three in the same order to name the first
  cause: `Services.Jobs.HasActiveWork` (the count for the plural sentence is the number of jobs whose state is
  not finished), then `UnsavedHexEditors().Count > 0`, then `Services.HasTemporaryAnalyses`. A restart never
  stops or discards anything. `RestartFlowTests.CanRestart_is_the_exit_test` asserts in each case that the two
  members agree, so that they cannot drift apart.
- **How it closes.** `Request` closes the main window through the ordinary path. In the restart case
  `MainWindow.OnClosing` cancels the close and calls `AppRestart.Cancel()` if the fresh workspace save fails.
  Extract `MainViewModel.TrySaveWorkspace(WindowPlacement? placement, out string? namedWorkspace)` from
  `SaveWorkspace`, preserving the existing callers' logging, settings and history saves. It returns true after
  a successful layout publication and returns the actual non-primary slot's filename without its extension,
  or null for a primary save. Use that result for the restart, including when a previously paused slot moved.
  On refused close show the already planned restart-refused alert with the detail "FileCat couldn't save the
  current workspace." The language choice has already been saved and applies at the next start. `StartIfRequested` runs as the
  last statement of that handler, after the services are disposed and the workspace slot is released, so the new
  process never meets the old one's locks. A close that was refused after all (a job started in between) calls
  `Cancel`: `MainWindow.OnClosing` does so where it sets `e.Cancel`. When there is nothing to start
  (`Environment.ProcessPath` is null) or the start throws, `StartIfRequested` writes one line to the log and
  returns: the application has ended, and the language applies at the next start by hand. The start goes
  through one replaceable delegate, which `UseStarterForTest` sets for a test's own flow.
- **What is started.** The value of `APPIMAGE` when it is set and not empty (an AppImage runs from a folder that
  is gone once it ends); otherwise `Environment.ProcessPath`; when that file is `dotnet` or `dotnet.exe`, with the
  entry assembly's path as the first argument (as `Program.StartStorageCloudQuery` does).
- **The command line** carries `--profile`, `--data`, `--analysis-scratch` and `--restarted-from <process ID>`.
  Pass `--new-instance` when the running process had it or the save returned a named slot, so a restart from a
  secondary session cannot forward the workspace to another open window. Add `--workspace <name>` only for
  that fresh named save. A primary save uses the normal workspace load. Startup locations, lists, startup
  workspace name, reset, administrator options and the one-run language override are consumed by the old
  process. `MainViewModel.OpenArgumentsInWorkspaceAsync` opens the fresh named save after startup.
- The new process waits up to 10 seconds for the process named by `--restarted-from` to end before it checks for
  a running instance (`Program.Main` consumes the option; it is not forwarded and not listed in the help: it is
  FileCat's own hand-over, like the administrator options). The value must be a positive whole number; any
  other value is ignored with its option. FileCat waits only when a process with that ID exists and has this
  process's own name; an ID that names nothing, or another program (a reused ID), means no wait. When the old
  process is still there after 10 seconds, the start goes on as any second start does: the instance check
  finds the running FileCat and treats this start as it treats every other.
- The administrator window offers no restart: its Language row is read-only (§4.9).

While the argument `--ui-language` or the variable `FILECAT_UI_LANGUAGE` decides the language of the running
process, the Language row says so, still stores a new choice, and offers no restart, because the override would
decide again (`UI_AND_PLATFORMS.md` §1.4).

### 4.8 Text that FileCat does not write

**Rule (D-L33).** A foreign message is never used as FileCat's sentence. `ErrorText.ForPeople(Exception exception)`
(new, in `src/FileCat.Core/Jobs/Executors.cs` beside `Classify`) returns a `LocalizedText`:

1. If `LocalizedText.Of(exception)` is not null: that text (FileCat's own exception).
2. Otherwise the message `Core.Errors.Foreign`, a selector message over the new enum `ErrorClass` (one member per
   class that `Classify` returns today: `Access`, `NotFound`, `Sharing`, `DiskFull`, `Quota`, `TooLong`,
   `Privilege`, `WriteProtect`, `BadName`, `Blocked`, `Policy`, `Device`, `Offline`, `Hardware`, `Cloud`,
   `Unsupported`, `Exists`, `Encryption`, `CrossDevice`, `Io`), with the placeholders `detail` (type `text`: the
   foreign message, escaped and isolated) and `code` (type `msg`: the message `Core.Errors.WindowsError`,
   "Windows error {number}", or `Core.Errors.Errno`, "errno {number}", each with a `number` placeholder of the
   style `plain`; or, when there is no code, the exception type's name as a value text of the type `code`).

   English, for `Access`: `Access was denied. System message: “{detail}” ({code}).` `FORMATTING.md` §13 has the
   sentence of every class, the form without a foreign text, and the code texts. They are new English texts (rule
   E-12 of `CONVERSION_RULES.md` §6). `ErrorText.Describe`, which the copy, move and delete operations use, keeps
   its own nineteen sentences and calls `ForPeople` only in its last arm.

Two details keep FileCat's own sentences out of that frame. `ForPeople` looks through wrappers first: for an
`AggregateException` with one inner exception and for a `TargetInvocationException` it answers for the inner one.
And the frame of rule 2 is switched on last: until package L-B16, `ForPeople` returns the foreign message as it
is, escaped and whole (`LocalizedText.Of(MessageArg.Text(exception.Message, max: ushort.MaxValue))`; the shorter
`LocalizedText.Foreign` would cut FileCat's own longer messages at 256 characters), because until every component makes its exceptions with `Fault`,
an exception of a not yet converted component would be framed as a system message. There is no switch to set:
L-B1 writes `ForPeople` without the frame, and the last commit of L-B16 changes its body, with the tests that
the change makes fail and their new texts (the test of the frame, `ErrorTextTests.Foreign_exception_shows_class_sentence_system_message_and_code`,
is added by that commit).

`Classify` and `ClassifyErrno` return `ErrorClass` instead of strings, and always a member: `Io` is what they
return when nothing else fits, as "io" is today [code]. A member's old token is its name in lower case
("notfound" is `NotFound`, "diskfull" is `DiskFull`). The tokens are compared where the two members are called;
a search of `src/` for `Classify(` and `ClassifyErrno(` finds those sites, and they change to the enum. A place that shows `exception.Message` directly
changes to `ErrorText.ForPeople(exception)` (`CONVERSION_RULES.md` §3.10).

Other foreign text:

| Text | Language it arrives in | What FileCat does |
|---|---|---|
| .NET's exception messages | English [EX10] | Detail of `Core.Errors.Foreign` |
| Win32 messages (`FormatMessage`) | The process's preferred UI language where Windows has it, else Windows' display language [EX10] | Detail. Because `Start` sets the process's preferred UI languages, it matches the UI language where it can |
| `strerror` text | English in every case observed [EX10]; gate G-EX10-STRERROR | Detail. `TerminalText.Reason`, which appends it today, is replaced by `ErrorText.ForPeople` (`CONVERSION_RULES.md` §4) |
| Messages from servers (SFTP, FTP), tools (`git`, `smbclient`) and libraries | The other side's | Detail, as `text` |
| Avalonia's Fluent strings | English resources | Overridden from the catalog (`UI_AND_PLATFORMS.md` §4.3) |
| Native file and folder pickers, shell context menus, UAC, polkit and macOS authentication prompts | The operating system's | Left as they are |
| Page views (WebView2, WebKitGTK, WKWebView) error pages, the PDF view | The engine's | Left as they are; FileCat's own surrounding text is translated |

### 4.9 Elevated and root processes

Rules (D-L08), enforced in `Loc.Start` and tested in `TESTS.md` §11:

1. `ProcessAuthority.IsElevatedOrRoot` is true: inputs 2, 3 and 4 of §4.7.1 are skipped. The language is the
   validated `--ui-language` argument, else English.
2. Catalogs are manifest resources of the process's own assemblies, which are inside the protected installation
   that the existing guards already verify before they load them (`NativeBootstrap.cpp`, the launch guard). No
   language file is read from anywhere else, by any process.
3. A Preview language is allowed: the unelevated FileCat that passes it has already applied the opt-in rule.

How each elevated process gets the argument. A FileCat that starts another one passes the pair only when its own language
is a choice or a match. When it runs in English because nothing else fits, it passes none (`LanguageArguments.ForChild()`):
the other process ends in English as well, and Windows' own texts stay in the person's language there, which an explicit `en`
would change (§4.7.6, "Windows"). The context-menu host gets its argument by the same rule.

| Process | Started by | Change |
|---|---|---|
| The administrator window (`FileCat.exe`, through `FileCat.AdminLauncher.exe`) | The ordinary window (`AdministratorWindow.CreateStartInfo`); Setup creates no shortcut for it | `CreateStartInfo` puts the pair `--ui-language <id>` before `--new-instance` and the one typed request. The launcher passes its arguments unchanged, as today. The window's Language row in Settings is read-only and says that the administrator window uses the language of the window that opened it |
| The elevated helper (`FileCat.PrivilegedHost`, through its native bootstrap) | The ordinary FileCat, through UAC (`ElevationBroker.Launch`) | `Launch` appends ` --ui-language <id>` to `--plan … --sha256 …`. The native bootstrap reads it for its own refusals (§4.10) and passes its command line on; `Program.TryParse` accepts the pair |
| filecat-tui `--elevated`, started by a person (`sudo`, the administrator shortcut) | A shell | English, unless the person prefixes `--ui-language <id>` (allowed with `--elevated`, unlike `--theme` and `--profile`, because the value is one of a compiled-in list). The shortcut that Setup creates passes none: it is one shortcut for every administrator of the machine |
| The terminal administrator launchers | A shell or the shortcut | Pass their arguments unchanged, as today; their own refusals follow §4.10 |
| The Linux permissions broker (a root D-Bus service) | D-Bus activation, on a request from the ordinary FileCat | No change: the request stays typed data without a language, and the consent's detail lines stay English (§4.15). The sentence above them comes from the translated polkit policy (§4.10) |
| The recovery census helper (`FileCat` with the census argument: through `pkexec` on Linux, and started by the elevated helper on Windows) | The ordinary FileCat; the elevated helper | No language argument is passed (the helper accepts exactly its three arguments). It starts with `StartKind.Worker` and prints tokens only, as today |

### 4.10 Native programs and text before .NET

The component `FileCat.Native` (`eng/localization/messages/FileCat.Native/`) holds the texts of:

| Program | Source | Texts |
|---|---|---|
| Administrator window launcher | `src/FileCat.App/Windows/AdministratorLauncher.cpp` | 1 title, 7 refusals (one built from three fragments today) |
| Elevated helper's bootstrap | `src/FileCat.PrivilegedHost/NativeBootstrap.cpp` | 1 title, 8 refusals |
| Terminal administrator launcher, Windows | `src/FileCat.Terminal.WindowsHost/Windows/TerminalAdministratorLauncher.cpp` | 7 console messages |
| Terminal administrator launcher, Unix | `src/FileCat.Terminal.UnixHost/TerminalAdministratorLauncher.c` | 8 console messages. It uses a translated table only when the `LANG` value it already sanitizes contains `UTF-8` or `utf8`; otherwise English |
| Linux permissions broker | `src/FileCat.Permissions.Linux/consent.c`, `broker.c` | Stays English (§4.15). The two `<message>` and two `<description>` elements of `org.filecat.permissions.policy` are messages of `FileCat.System` |
| macOS archive worker launcher | `src/FileCat.App/MacOS/archive-worker-launcher.c` | Stays English (a diagnostic on standard error that only the parent reads; the parent words what the user sees) |

**Generation.** `filecat-l10n native` writes, into each program's intermediate folder at build time, one header
`filecat_text.h` with: the list of language IDs (ASCII, in registry order, English first); an enum of the program's
message IDs; and one array of UTF-8 (or, for the Windows programs, UTF-16) string literals per language. A language
whose `FileCat.Native` entry is missing or not valid falls back to the English literal at generation time. The
header is not checked in. The build files that compile these programs (`AdministratorLauncher.targets`,
`eng/Build-PrivilegedBootstrap.ps1`, the terminal hosts' native build steps) run the tool first and add the folder
to the include path. The Windows terminal launcher writes through `fc_write_error_w` using the Windows console table of
`UI_AND_PLATFORMS.md` §5.7. For a redirected stream with an attached console, use its output code page and
require an exact round trip through `WideCharToMultiByte` and `MultiByteToWideChar`. On failure use the English
rendering with the specified ASCII substitutions. Use `WriteConsoleW` on a console and UTF-8 with no console.
The Unix launcher uses the Unix rows of the same table. These choices do not set a code page.

**Selection at run time.** The header receives parsed argument elements and the slot from §4.7.1, with one added
to the index for the executable. It compares the selected value with its compiled ASCII IDs. A malformed,
missing or unknown value selects English. The bootstrap moves its existing `CommandLineToArgvW` call ahead of the
first refusal, keeps the parsed vector for the existing hostfxr call and releases it on every exit. If decoding
fails, its refusal is English. `AdministratorLauncher.cpp` uses the wide CRT argument vector in `wWinMain`
and the terminal's Windows launcher takes `argc, wchar_t **argv` in `wmain`. Their language inspection and the
managed apphost use the CRT argument grammar. Both forward the original tail as they do today. The Unix launcher
uses `main`'s vector and computes its already-sanitized `LANG` before its first refusal. That value only decides
whether the console can display an otherwise selected translation. The three launchers all use the public slot
including the elevated terminal launchers, which still add their required `--elevated` argument as today.
No language file is opened. [Win32 argument API](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-commandlinetoargvw),
[MSVC argument grammar](https://learn.microsoft.com/en-us/cpp/c-language/parsing-c-command-line-arguments?view=msvc-170).
Placeholders in native texts are positional (`{0}`), filled by a 30-line substitution function in the same header;
native texts have no plural and no selector (V-02 enforces this for the component).

**The header's interface.** The Windows programs get the wide forms, the Unix launcher the narrow ones; nothing
allocates, and every function is `static` in the header:

```c
#define FC_LANGUAGE_COUNT 12                      /* the languages of this build, English first */
typedef enum { FC_MSG_<Name>, …, FC_MSG_COUNT } fc_message;   /* the program's messages, in catalog order */
static const char *const fc_language_ids[FC_LANGUAGE_COUNT];   /* ASCII IDs: "en", "de", … */
static const unsigned char fc_language_rtl[FC_LANGUAGE_COUNT]; /* 1 for a right-to-left language */
static int fc_language;                           /* index of the selected language; 0 until selected */

void fc_select_language_w(int argc, wchar_t **argv, int slot);
void fc_select_language(int argc, char **argv, int slot, const char *lang);
int  fc_is_rtl(void);                             /* fc_language_rtl[fc_language] */

const wchar_t *fc_text_w(fc_message message);     /* the text in the selected language, never NULL */
const char    *fc_text(fc_message message);
/* Writes the text with {0}, {1}, … replaced into buffer (capacity in characters, the terminator included);
   returns the length written, cut at a character boundary when the buffer is too small; never fails. */
size_t fc_format_w(wchar_t *buffer, size_t capacity, fc_message message, size_t count, const wchar_t *const *args);
size_t fc_format(char *buffer, size_t capacity, fc_message message, size_t count, const char *const *args);
void fc_write_error_w(const wchar_t *text, const wchar_t *english); /* §5.7 */
```

`fc_select_language*` set `fc_language` and return nothing; a program that never calls them shows English.
**Which languages a header holds** follows the build like the catalogs do (`CATALOG_FORMAT.md` §7.4): `native`
takes `--test-languages` and `--english-only`, and the native build files pass them from the properties `FileCatTestLanguages` and `FileCatLocalizedCatalogs`, from package L-B16 on and without a later change (a header holds a language as soon as the registry enables it and its `FileCat.Native` entry is valid); when both are given, `--english-only` wins; `--program` takes the name of the header's area (`CONVERSION_RULES.md` §8.4); a language also needs a valid `FileCat.Native` entry, else
its strings are the English ones.
**Right to left.** A program that shows a message box adds `MB_RTLREADING | MB_RIGHT` to its flags when
`fc_is_rtl()`; the two console launchers call `fc_text` for English (language 0) when `fc_is_rtl()`, because a
console does not order right-to-left text. `NativeTextTests` covers both with `qps-plocm`.

**The polkit policy.** The tool writes the policy file with one `<description xml:lang="…">` and one
`<message xml:lang="…">` per language that D-L41 admits, each message in a single text node (the existing comment in
the file explains why). Each English `<message>` ends in four polkit variables,
`$(filecat.requester)$(filecat.target)$(filecat.scope)$(filecat.changes)`, which are the only place where the
prompt says who asks and what changes. They are not part of any catalog text: the `FileCat.System` messages hold
the question alone ("Allow FileCat to inspect this object's security?"), the tool appends the fixed tail to every
language's text node, rule V-07 forbids the sequence `$(` in every text, and `SystemFilesTests` asserts that each
`<message>` of each language ends with exactly that tail. polkit chooses among the languages by the
authentication agent's locale; the detail lines that the variables bring come from the broker and stay English
(§4.15). The broker's code requires that the graphical agent be qualified with the largest prompt it can
produce, and caps the sum of the four detail strings at 1,024 bytes using `strlen` [source: `consent.c`]. A longer sentence
above them makes that prompt larger than what was qualified, and what an agent cuts first is the end: the lines
that say what will change. The two messages have `max` 100 and a UTF-8 byte limit of 100 enforced under V-09, and
a language's elements enter the policy file only after gate G-POLKIT has shown, for that language, the full combined 1,024-byte detail fixture under each translated question in the GNOME and KDE agents (`TESTS.md` §12); until then the policy stays English for it.

**In step.** The texts exist only in the catalog. `TESTS.md` §11.3 compiles each program with a test catalog and
checks every message in two languages.

### 4.11 Other process boundaries

| Process | Words text for people? | Rule |
|---|---|---|
| `FileCat.ArchiveWorker` and the archive worker modes of `FileCat.exe` and `filecat-tui` | No: reason codes | Unchanged. `InvariantGlobalization` stays. The parent words each code with a selector message |
| Picture worker | Today: English reason text to its parent | It sends a reason code with at most one argument, and `PictureDecoder` words it (`CONVERSION_RULES.md` §5, T-59) |
| Linux picture sandbox, storage-cloud query worker, `FileCat.ShellHost`, the recovery census helpers | No | Unchanged. A failure text from `FileCat.ShellHost` is shown as a foreign detail (§4.8); the helper's own exception messages are catalog messages of an English-only catalog (package L-B7) |
| The Windows context-menu host (`FileCat.exe --native-context-menu`) | One menu item of its own inside the Windows menu | Its parent passes `--ui-language` (§4.16.2) |
| A second start that forwards to the running instance | No text crosses | The running instance words everything in its own language |
| Terminal hosts (`WindowsHost`, `UnixHost`, `CompatHost`, `PrivateHost`) | They run the terminal front end | `Loc.Start` first, like any entry point |
| The elevated helper (`FileCat.PrivilegedHost`) | Yes: its consent window, its refusals, each step's message | Gets `--ui-language` (§4.9). Its headline for an ordinary plan is the requester's own text (`plan.Title`, shown escaped, as today); for the three fixed plan kinds it shows its own message. Its refusal and step messages return as stored forms with their rendering (§4.12.3), and the token "declined" becomes a kind (T-48) |

No process compares text that another process rendered. Where one does today (`ConsentDialog.AskFileSecurity`
compares `instruction` with `ElevationPlanCodec.FileSecurityChangeTitle`; the requester compares `Refused` with
"declined"), a typed value decides instead (`CONVERSION_RULES.md` §5, T-41 and T-48).

### 4.12 Persisted and exported text

FileCat stores text in journals, records, caches and reports, and shows some of it again later, possibly in another
language or in another version of FileCat. This section fixes what is stored for every such record (decisions D-L31
and D-L32). `INVENTORY.md` §7 lists the records with their fields and the code that writes and reads them.

#### 4.12.1 The stored form of a `LocalizedText`

One JSON object:

```json
{ "en": "Copy “report.txt” to D:\\Backup",
  "m": "Core.JobTitles.CopyNameToDestination",
  "sig": "<descriptor fingerprint>",
  "a": ["report.txt", {"text":"D:\\Backup","syntax":"windows"}] }
```

| Field | Content |
|---|---|
| `en` | The English text, rendered with invariant numbers, dates in ISO 8601 and English key names, without any isolate. Always present |
| `m` | The message ID with its variant key (`Core.JobTitles.MoveNameToRecycleBin[trash]`). Absent for a value text, a rendered text and text read from an older record |
| `sig` | Required with `m`. The catalog compiler records the version-1 per-message argument fingerprint from `CATALOG_FORMAT.md` §10.2. |
| `v` | Only for a value text (`LocalizedText.Of`): an object with `t` (the type's name: `name`, `size`, …), `a` (the value, in the form the next row gives for that type) and, when they are not the defaults, `s` (the style's name) and `x` (`max`) |
| `a` | Arguments in descriptor order. Strings for `name`, `text`, `code`, an enum member name, an invariant key chord, a command ID and UTC date/time with seven fractional digits in ISO 8601. A `path` is an object with raw `text` and `syntax` (`windows` or `slash`, `FORMATTING.md` §9). Numbers keep their declared integer or finite floating-point type. Durations use integer ticks. `timeLeft` is `[likelyTicks,pessimisticTicks]`. A `msg` is a nested stored form. Omit a fixed key argument or the array when it has no slots. |
| `lang`, `ui` | Only when the form crosses to another FileCat process: the writer's UI language ID and the text rendered in it |

`LocalizedText.ToStored(bool withRendering = false)` writes compact JSON at most 16,384 UTF-8 bytes including
escaping and the enclosing object. Count stored-form objects along `msg` edges, beginning at one. At level four,
if a child would be required, write that level as `{"en":"…"}` only. If the total would exceed the byte limit,
write the root as `en` only, using the longest scalar-boundary prefix whose serialized object fits.
A `key` argument is written with `KeyChord.ToInvariantString()`,
which package L-A3 adds beside the existing members (§4.16.3). `FromStored` treats a form that is nested deeper
than four levels, or longer than 16 KiB, as an object that does not parse (rule 5 below).
`LocalizedText.FromStored(string? stored, string? english = null)` reads it and never throws. The text it returns
renders, in this order:

1. from `m` and `a`, when one of the process's catalogs (those that the entry point gave to `Loc.Start`; in a
   test host also those added with `Loc.AddCatalogsForTest`, §4.4) has a descriptor for the
   message ID (§4.2), `sig` matches, the variant and count agree with the descriptor, and each argument parses
   under its exact type and bounds. Nested objects each follow these same resolution rules. A missing or
   mismatched `sig` skips the descriptor and takes the saved rendering or English below;
2. otherwise from `v`, when its type, style, bounds and encoded value are valid for that placeholder type;
3. otherwise `ui`, when `lang` equals the process's UI language;
4. otherwise `en`;
5. otherwise (no object, or an object that does not parse) the `english` argument, or an empty text.

`ToEnglish()` of such a text returns `en`. Untrusted values inside `a` are escaped and isolated when they are
rendered, as for any message.

A record holds a stored form as a JSON **string** member (the object above, serialized into the string), so that
the source-generated JSON contexts need no converter and an older reader sees an unknown string member at most.
No serialized type has a `LocalizedText` member.

#### 4.12.2 Rules by kind of record

| Rule | Kind of record | What is stored | What is shown |
|---|---|---|---|
| R1 | A record that FileCat reads back and shows (a job journal's title, a recovery record's title) | The field it has today keeps holding **English** (`ToEnglish()`); a new sibling field, named after it with the suffix `Text`, holds the stored form | The sibling field, rendered by §4.12.1; without it, the English field |
| R2 | A document captured as evidence (the retained storage review, the report of a reviewed recovery) | English, rendered inside `Loc.EnglishScope()`; its hash and size checks work on that text, as today | The text as recorded, under one heading line in the UI language, which an English UI does not show: "Recorded in English on {date}." (known limitation K-3, §9.1). The line is a message in the area of the file that shows such a document (the desktop's report window; filecat-tui shows none, as L-B5 found in the code), with `date` of the type `date`: the day the document was captured, in local time. Package L-B5 writes it |
| R3 | Text nobody reads back in FileCat: journal notes and step messages (`note.msg`, `done.msg`), logs, crash logs, trace checkpoints | English | Not shown |
| R4 | A cache of rendered results | The stored form, under a new cache key version | Rendered by §4.12.1 |
| R5 | A report a person asks for (copied, saved or shown in a report window) | Nothing, or the file the person saves: in the UI language, with the header line "Language: {endonym} ({id})" after its title | As rendered. The line is `Fmt.LanguageLine()`, the message `Core.Lists.LanguageLine` with the UI language's endonym (type `text`) and ID (type `code`). It is the line after the report's title line, or the first line of a report without one, in the window and in what is copied or saved alike. A report rendered in English has no such line, so that English output does not change: `Fmt.LanguageLine()` returns `null` when the rendering language is English (an English UI, or inside `Loc.EnglishScope()`), and a builder writes no line then. The package that converts a report's builder adds it; `ReportLanguageLineTests` lists the builders |
| R6 | Machine-readable output | Unchanged: English identifiers, invariant numbers and dates | |
| R7 | A name FileCat proposes | Shown in an editable field first: a message of the role `proposedName`, rendered in the UI language; what the person accepts is their data. Generated without being shown: invariant English | The stored name |
| R8 | A token (settings values, enum names, operation codes) | Unchanged | A message per token |

`Loc.EnglishScope()` returns an `IDisposable`; inside it, on the current asynchronous flow, every accessor, `Fmt`
function and `LocalizedText.ToString()` renders English with invariant formats and without isolates. It uses the
mechanism of `Loc.UseForTest` (§4.4). It is how a report builder that normally renders for the screen produces
the English document of R2 without a second code path.

**Rule R2a.** A scope changes only what is rendered inside it. So every value that can enter a builder of an R2
or R6 output is a `LocalizedText` or a typed value, never a `string` that was rendered earlier:
`StorageReviewStatus.Issues` becomes a list of `LocalizedText`, and so does every other list of worded problems
that `StorageHistoryReport`, the recovery report and the CSV writer print. The analyzer enforces it: a builder
listed in `eng/localization/positions.json` under `englishDocuments` takes no parameter and reads no member that
is marked `[DisplayText]` (rule A-16); rule A-06 allows `Loc.EnglishScope()` at exactly those builders' call
sites.

#### 4.12.3 Record by record

| Record (writer) | Field | Rule | Change |
|---|---|---|---|
| Job journal, `begin` (`JobJournal.Create`) | `title` | R1 | `Job.TitleText` (new, `LocalizedText`) is the source; `Job.Title` returns `TitleText.ToString()` and is marked `[DisplayText]`. The journal writes `title` = `TitleText.ToEnglish()` and `titleText`. `JobRequest.Description` becomes `LocalizedText?`. `InterruptedJob` keeps `Title` (the stored English, used by the three comparisons of T-45) and gains `TitleText`, which every display site uses. A journal without `title` shows the message `Core.Jobs.UntitledOperation` ("Operation"); the stored fallback literal `"Operation"` stays (`// l10n: stored-form`) |
| | `transferIntentProblem` | R1 | `transferIntentProblemText` beside it. `JournalRecovery.Scan` no longer appends an English sentence to the stored one: `InterruptedJob.TransferIntentProblem` becomes `LocalizedText?`, built as the message `Core.Jobs.IntentProblemSelectSourcesAgain(problem)`; `InterruptedJob.AdvisesNewTransfer` (new, `bool`) replaces the text search of T-08 |
| Job journal, `end` (`JobJournal.Finish`) | `summary` | R1 | `Job.SummaryText` (new) is the source; `Job.Summary` returns its rendering. The journal writes `summary` = `SummaryText.ToEnglish()`, `summaryText`, and the token `summaryState` when the summary is a state's name (T-39). The recovery closures that pass a sentence (`OrdinaryRecoveryClaim.TryClose`, the archive cleanup and discard reviews, `ContinuationClaim.Complete`) pass a `LocalizedText` |
| Job journal, `done` and `note` | `msg` | R3 | `JobJournal.Done(…, string? message)` and `Note(string message)` keep `string` parameters, marked `[Technical]`; callers pass English: a literal, `Fault.English(exception)` or `text.ToEnglish()` (analyzer rule A-08) |
| Permissions journal (`JobJournal.CreatePermissions`) | `title` | R3 | The stored literal "Permissions and ownership" is never read; it stays (`// l10n: stored-form`). `PermissionJournalRecovery.Read` uses the message `Core.Permissions.JournalTitle` for the `InterruptedJob` it builds |
| Storage journal (`StorageTransformJournalWriter`) | `StorageProblem.Message` | R2 | Stays English: `StorageProblem` is created with `text.ToEnglish()`, and the live job's issue shows the `LocalizedText` it came from. Reports quote the recorded message, as they do today |
| Retained storage review (`JournalRecovery.AcknowledgeStorageReview`) | `ReviewText` | R2 | The caller (`MainViewModel.StorageHistory.cs:41, 149`) renders `StorageHistoryReport.Format` twice: for the screen, and inside `Loc.EnglishScope()` for `reviewText`. The hash test of `JournalRecovery.StorageReview.cs:93` is unchanged and no longer depends on the language or the regional format |
| Recovery review record (`RecoveryReviewStore.Save`) | `Title` | R1 | `TitleText` (the stored form, `string?`) beside it |
| | `Action` | R8 | `ActionKind` (new, the enum's name) beside it (T-58); `Action` keeps the English phrase |
| | `Report` | R2 | Rendered inside `Loc.EnglishScope()` |
| Verification cache (`VerificationCache`) | `Text`, `Details` | R4 | `VerificationResult.Text` and `Details` become `LocalizedText`; the cache line keeps its members, and those two hold stored forms (§4.12.1) in place of plain text; the key version in `KeyOf` changes from `6\|` to `7\|`, so entries of earlier versions are not used, and an earlier FileCat, which looks up `6\|` keys, finds no entry of the new one: both directions are a cache miss, not a wrong text |
| Edit session record (`EditSessionStore`) | none | | `DisplayName`, `DisplayContainer` and `DisplayTarget` get `[JsonIgnore]` (they are computed for display; `DisplayContainer` holds the English word "in") and are rendered through messages |
| Elevation plan (`ElevationPlanCodec`) | `Title` | R8 for the three fixed titles; otherwise the requester's text | T-41 |
| Elevation result (`result.json`) | `Refused`; each step's `Message` | crossing | `RefusedText` and `MessageText` hold the stored form with its rendering; `Kind` holds the refusal kind (T-48). `Refused` and `Message` keep English for the journal (`done.msg`). The requester and the helper are always of one installation (`ElevationBroker.CheckRequester`), and the reader rejects unknown members on purpose, so both sides change together and no other version ever reads this record |
| Notifications | in memory | | `Notify(LocalizedText message, bool isError = false, …)` (the other parameters as today) logs `message.ToEnglish()` for an error. `Notify(string message)`, without `isError`, remains for a notice whose text a member marked `[DisplayText]` returned; notices are not logged. A converted call always passes the `…Text` form of an accessor to the first overload (rule A-08 reports an accessor's `string` at either) |
| Workspace (`WorkspaceState.Name`) | "Default" | R8 | "Default" is the token of the profile's main workspace; where it is shown, a message of the showing file's area is shown instead |
| Column profiles (`ColumnProfile.Name`) | "Details", "Brief", "Full", "Media", "Links" | R8 until edited | Built-in profiles keep their English names as stored tokens and get a message each; `ColumnProfile.DisplayName` returns the message while `Name` equals a built-in token and the columns are the built-in's, otherwise `Name` |
| Working sets, bookmarks, named themes, duplicated profiles | proposed names | R7 | `WorkingSets.SuggestName`, "Copy of {name}", "{name} copy" and the location's display name become `proposedName` messages |
| Proposed file names in save dialogs ("Analysis {stamp}.fcdsa", "Pinned analysis {stamp}.fcdsa", "filecat-usage-{stamp}.md") | | R7 | `proposedName` messages; the time stamp stays invariant |
| Generated file names (diagnostics archive, Registry backups, journals, corrupt-file copies) | | R7 | Unchanged |
| File-list rules (`FileListRule.BuiltIns`) | rule names | R8 | T-57 |
| Key bindings, settings tokens, chart names, panel-rule tokens | | R8 | `CONVERSION_RULES.md` §5.3 |

**Packages.** L-B5 does every row of this table, with three kinds of exception. The members `Job.TitleText`,
`Job.SummaryText` and the `LocalizedText` of an issue exist since L-B3, which converts `JobManager`; L-B5 adds
the stored fields. The notifications are L-B9's and the elevation plan is L-B7's (T-41). And a row whose change
is only what is shown (the workspace's name, the column profiles, the proposed names of working sets, bookmarks
and files, the file-list rules, the key bindings and tokens) is done by the package that converts the file that
shows it, with messages in that file's area, named by the tool; `ColumnProfile.DisplayName` and the
`[JsonIgnore]` attributes of the edit session record are L-B5's, because they are logic; the five built-in profile names are messages of `FileCat.Core`, where `ColumnProfile` lives [code], in the area of its file, and L-B5 creates them with the member.

A record type that this table does not name stores no display text at the baseline (`INVENTORY.md` §7 lists the
types that were read and found to hold tokens and user data only). The records that were not read to the end
(`INVENTORY.md` §7.4: the `.fcdsa` and `.fcdsc` inventory formats, the terminal's bookmark, history and command
files, `WindowsPermissionJournalRecovery`) are checked by package L-B5 with `inventory --text-flow`; a display text
found there is treated by the rule of its kind, and a record that fits no rule is a stop condition.

#### 4.12.4 Exports

| Output | Rule | After the change |
|---|---|---|
| Operation report, undo report, verification report, permission report, storage call details (copied or saved) | R5 | UI language; the header line; counts and sizes by the formatting engine; time stamps stay ISO 8601 in UTC; paths stay whole and JSON-quoted: a `path` placeholder with the style `quoted` (`FORMATTING.md` §9.1) |
| Interrupted-operation report and storage history report in their windows | R5 | UI language. Their captured copies follow R2 |
| Disk usage report, Markdown and HTML (`AnalysisHumanReport`) | R5 | UI language; the HTML root element gets `lang="<id>"` and `dir="rtl"` for a right-to-left language; numbers stay invariant, as today, because the tables are meant to be pasted and compared: `count` and `number` placeholders with the style `invariant` (`FORMATTING.md` §2.1). The HTML writer renders each message with `TextSegments.ToHtml()` (new): HTML-escape all text. Use `<bdi dir="ltr">` for left-to-right segments, `<bdi>` for first-strong segments, and nested `<bdi dir="ltr">` elements for a path and each of its components. Separators remain plain between components. Emit no isolation code points. |
| Disk usage report, CSV | R6 | Unchanged, English (rendered inside `Loc.EnglishScope()`) |
| Checksum files, `.reg` files, file lists, saved analysis catalogs, inventories, settings and workspace files, transfer texts | R6 | Unchanged. The `{Type}` words "File" and "Folder" of a file list and the comment "; Generated by FileCat" stay English |
| Diagnostics archive (`DiagnosticsBundle`) | R3 | English. `environment.txt` gains two lines. `UI language: <id> (<source>)`, with the ID of `Loc.Language` and the name of `Loc.Decision.Source` in lower case (`english`, `argument`, `environment`, `stored`, `system`), followed by `; suppressed: <id>`, `; disabled choice: <id>` and `; offered: <id>` for each of those members of the decision that is set. `Regional format: numbers <culture>, dates <culture>`, with the cultures' names and `invariant` for the invariant culture |
| `--version` | R6 | Unchanged |

#### 4.12.5 Other versions of FileCat

| Case | Result |
|---|---|
| An earlier FileCat reads a record written by this one | It finds the English fields it knows and ignores the new ones. `TESTS.md` §6 proves it with frozen copies of the baseline's record types and readers, for the job journal, the recovery review record and the workspace file. The verification cache is the one record where an earlier FileCat finds nothing: its key version changed, so it misses the entry and verifies again (§4.12.3). The elevation result is not such a record: it never leaves one installation (§4.12.3) |
| This FileCat reads a record written by an earlier one | No `…Text` field: the English field is shown (rule 4 of §4.12.1) |
| A later FileCat no longer has a message, or changed its arguments | Rule 1 fails, the English text is shown |
| The user changes the language | Records render in the new language; R2 documents and names the user owns stay as they are |

### 4.13 Performance budgets

Budgets (decision D-L68). Two different costs are measured, each by a comparison that can show it.

| Quantity | Compared | Budget | Measured in EX3 (15,000 messages, 12 languages) |
|---|---|---|---|
| **The mechanism**: time from process start to the first rendered frame of the desktop application, English UI | For each merge request of Stages A to C: its head against its merge base with `main`, both published on the same day with the same options. The mechanism's cost is the sum of the median paired differences of those merge requests | The sum is at most +25 ms, or +5 % of the reference commit's median if that is more | +0.8 to 1.4 ms to open one catalog; 0.23 to 0.46 ms for the first 600 texts |
| **A language**: the same time with `--ui-language de`, `ru`, `zh-Hans` and `he` | Each against English, on the same published build | at most +10 ms | as above |
| The terminal localization mechanism: `Loc.Start`, `OpenProfile` and the first 600 lookups in the published ReadyToRun benchmark. Full application startup is outside this microbenchmark. | The numbers themselves | at most 5 ms | as above |
| Private bytes after the first frame | As the mechanism row | at most +8 MB | 2 to 3 MB when the probe copied the resource; the design reads it in place |
| One lookup of a cached text; one format with two placeholders (published ReadyToRun program) | The numbers themselves | at most 50 ns; at most 1 µs | 13 to 15 ns per lookup; formatting was not measured in EX3 |
| Installed size per package; compressed download per package | The release candidate against the English-only build (`-p:FileCatLocalizedCatalogs=false`) | at most +30 MB; at most +9 MB | 14.0 MB for 15,000 messages in 12 synthetic catalogs. Linear scaling gives 25.2 MB for 27,000 messages including English. The same-commit measurements in §7.5.5 give actual added payload bytes. |
| New files to sign per release | Counted | 0 | 0 new PE files (11 per assembly with satellite assemblies) |
| Build time of a component whose catalogs did not change | Two builds in a row | at most +1 s | incremental build did not rerun the compile step |

How they are measured:

- `--benchmark-startup` (new, `StartupOptions.BenchmarkStartup`; it implies `--new-instance` and `--reset-layout`
  as `--benchmark` does, and needs the existing `--benchmark-out <file>`). FileCat starts in the profile that
  `--data` names, writes one JSON object to the file when the first frame after the main window's `Opened` event
  has been drawn, and ends through the application lifetime's `Shutdown(0)` (`Shutdown(1)` when the file cannot
  be written), as the existing benchmark does [code: `NativeBenchmark.RunAsync`]. The object:

  ```json
  { "kind": "startup", "version": 1, "language": "en", "processStartUtc": "2026-12-22T06:00:00.0000000Z",
    "mainMs": 41.2, "locStartMs": 41.9, "servicesMs": 180.4, "openedMs": 402.7, "firstFrameMs": 431.5,
    "privateBytes": 148234240 }
  ```

  The five times are milliseconds since the process start (`Process.GetCurrentProcess().StartTime`), taken with
  `DateTime.UtcNow` at: the first statement of `Main`; the return of `Loc.Start`; the end of `AppServices`'
  constructor; the `Opened` event; the first `RequestAnimationFrame` callback after it. `privateBytes` is
  `Process.PrivateMemorySize64` after `Refresh()` at that frame. Package L-A6 writes `"locStartMs": null` (the
  call does not exist yet); package L-A4 adds the stamp. New members (`src/FileCat.App/Services/NativeBenchmark.cs`):
  `internal sealed class StartupStamps { public DateTime MainUtc, LocStartUtc, ServicesUtc, OpenedUtc; }` (one
  static instance, written by `Program.Main`, `AppServices` and the window),
  `internal static void RunStartup(MainWindow window, StartupOptions options, StartupStamps stamps)` (subscribes
  to the first frame, then writes and shuts down) and the pure
  `internal static string StartupJson(StartupStamps stamps, DateTime processStartUtc, DateTime firstFrameUtc, long privateBytes, string language)`,
  which the unit test asserts.
- `eng/validation/Measure-Startup.ps1` (new; PowerShell 7, all three systems):
  `-A <published folder> [-B <published folder>] [-LanguageA <id>] [-LanguageB <id>] [-Pairs 40] [-Out <file>]`.
  `-B` defaults to `-A` (one build and two languages, or a build against itself). In each folder it starts the
  program `FileCat.exe` on Windows and `FileCat` elsewhere (the application host that `dotnet publish` writes),
  with `[--ui-language <id>] --benchmark-startup --benchmark-out <file> --data <a new empty folder under the system's temporary
  folder>`; it makes that folder before each run and removes it after. Runs are
  **interleaved** (A, B, A, B, …; `-Pairs` pairs after two warm-up pairs that are not counted). A run that has
  not ended after 60 seconds is stopped by its process ID and the script ends with exit code 2; exit code 1 is a
  wrong parameter or a missing program; 0 means that every run was measured. It prints, and writes as JSON to
  `-Out` (default `artifacts/l10n/startup.json`), for `firstFrameMs` and for `privateBytes` alike: the median
  and the 90th percentile of A and of B, and the median and the 90th percentile of the paired differences B − A.
  The script judges nothing: budgets and the criterion below are compared by the package that ran it. One mode
  does judge: with `-A <folder> -StartCheck <ids>` it starts the program once per language and checks that
  the written object's `language` is that ID and that the profile's `filecat.log` holds no line whose message begins with "Localization: " (the text after the log's own time stamp and level; the script reads the log before it removes the folder); exit code 0 when every language passes, 3 when one does not. With `-Expect <id>` every
  run must report that language instead of the one it asked for, which is how the rollback builds are checked
  (§7.5.6). Package L-A6 writes the mode; the release gate uses it (`TESTS.md` §7).
- **The reference machine.** Package L-A6 is done when the script, given the same build twice, reports a median
  paired difference of `firstFrameMs` below 3 ms in absolute value on two runs. If the workstation does not
  reach that, the runs are repeated with `-Pairs 80` while nothing else runs on it; if it still does not, L-A6
  stops and asks the owner for another reference machine (a stop condition of that package), because a budget
  of 25 ms cannot be judged through a noise of more than 3 ms.
- **Why per merge request.** A comparison of a release candidate with an old commit also measures everything
  else that was merged in between. A merge request of this work differs from its merge base by this work alone,
  so its difference is the mechanism's and nothing else's. The last package of each merge request of Stages A to
  C publishes the merge base from a temporary `git worktree` (removed afterwards) and the head, runs the script,
  and writes the median paired difference into its receipt; the ledger row of decision D-L68 keeps the running
  sum. The first merge request (MR-A1) compares its head with the commit of L-A6 on its own branch, because its
  merge base has no measuring option yet. At the Stage B close-out and for each release candidate the build is also compared directly with the
  reference commit of L-A6 (the last commit whose texts are literals); that number is reported with the sum and
  is not gated, because it includes other work.
- `eng/validation/Measure-Lookups.ps1` (new) publishes the small program `tests/FileCat.Localization.Benchmark`
  ReadyToRun, runs it and prints its output. The program is a component of its own
  (`FileCatComponent` `FileCat.Localization.Benchmark`, so the build's own targets compile its catalog) with one
  hand-written area `Bench` of 603 messages: `Plain` ("Benchmark text"), `TwoValues` ("Copied {count} items to
  “{name}”.", a plural message with a `count` and a `name`), `Deferred` (the same text, deferred) and
  `M000` to `M599` ("Benchmark text 000" and so on; the file is written once by a loop and checked in). It
  prints one JSON object: `lookupNs` (the mean of 10 million calls of the `Plain` accessor after one call),
  `formatNs` (the mean of 1 million calls of `TwoValues`), `deferredNs` (the same for `Deferred`: `Loc.Defer` and one
  `ToString()`), `first600Ms` (the first call of each of `M000` to
  `M599`, in a fresh process) and, from package L-A4 on, `startMs` (`Loc.Start` and `OpenProfile(null)`, taken
  before anything else in `Main` of the same fresh process, so that the two add up to the terminal's number). The unit tests assert no time: a test host
  compiles just in time on shared runners, and a time limit there fails for reasons that are not the code's.
- Sizes come from `filecat-l10n payload <published folder> [--baseline <published folder of the English-only
  build>]`. It reads the manifest resources of every `FileCat*.dll` in the folder with
  `System.Reflection.PortableExecutable` and `System.Reflection.Metadata` (both in the shared framework) and
  prints, per language, the bytes of its catalogs and their size after Deflate (`CompressionLevel.SmallestSize`),
  and the totals. With `--baseline` it also prints the difference of the two folders' total file sizes, which
  is the installed-size number of the budget. The download number of the budget is the difference of the two
  **package files** of a channel, which the release check of §7.5.5 takes from the candidate and from the
  English-only build of the same commit; the Deflate total is the estimate that every merge request can see. The
  verb also fails when the registry of the folder holds a `test` language or when an enabled language has no
  catalog in a component.

A budget that fails stops the release gate, not a merge request. If the first-frame budget fails, the first measure
is to check that no component opens a catalog it does not need before the first frame (`MessageTable` opens
lazily); the plan needs no other design for the measured numbers.

### 4.14 Tooling and build integration

`CONVERSION_RULES.md` §8 to §10 specify the tool `filecat-l10n`, its verbs, the analyzer and the ratchet. This
section fixes how the build and CI use it.

**Files.**

| Path | Content |
|---|---|
| `eng/localization/tool/` | The tool's project (`FileCat.Localization.Tool.csproj`), its sources and its `packages.lock.json` |
| `eng/localization/FileCat.Localization.targets` | The MSBuild targets below |
| `eng/localization/cldr/plurals.json` | CLDR 49 cardinal plural rules: the file `supplemental/plurals.json` of the package `cldr-core` 49.0.0 of the `cldr-json` distribution, byte for byte (76,770 bytes, LF line ends, SHA-256 `166cc4c4d7f45a3888c781e4e48974aab40f50bd42e592eacdcc79419f280353` [tool: computed in this session on the fetched copy]); `ToolDataTests.Cldr_file_has_the_recorded_hash` asserts the hash. Its license text (Unicode License v3) is `licenses/cldr/LICENSE`, with `licenses/cldr/README.md` naming the source and the hash |
| `eng/localization/messages/FileCat.Native/`, `FileCat.Setup/`, `FileCat.System/` | Source catalogs of the three components without a C# project |
| `eng/localization/messages.schema.json`, `glossary.schema.json`, `positions.json`, `parts.json`, `docs.json`, `ratchet.json` | The editor schemas for source catalogs and for the glossary (the second arrives with the glossary's terms in L-D1); the analyzer's data (the recognizers of the technical positions, the English-document builders, the allowed sites of the language scopes: `CONVERSION_RULES.md` §9.5); the file-to-area table and the parts of `CONVERSION_RULES.md` §8.4 as data (§8.6 there); the documents `docs` regenerates; the ratchet record |
| `eng/localization/accepted/<part>.json` | The conversions of a part that a person accepted or wrote (`CONVERSION_RULES.md` §8.3), so that a rerun applies them again |
| `lang/languages.json`, `lang/keynames.json`, `lang/glossary.json`, `lang/<language>/…` | The registration list (created by L-A1 with the entry `en`), the key-name tables (`FORMATTING.md` §11; created by L-A2 with the English table), the glossary (L-A1 creates the empty version-1 object of `GLOSSARY.md` §1, and L-D1 adds the terms and lists), translation files and review ledgers |
| `tests/FileCat.Localization.Tests/`, `tests/FileCat.Localization.Probe/`, `tests/FileCat.Localization.Benchmark/` | Tests of the tool, the runtime and the formatting engine (`TESTS.md` §2 to §5); the child program of the process tests (`TESTS.md` §1); the measuring program of §4.13. Each has a `packages.lock.json` |

**What the build runs needs no compiler assembly.** The verbs that the build targets and the packaging scripts
call (`compile` with its validation, `native`, `setup`, `system`, `payload`) load nothing but the shared
framework and, from L-A8 on, the `Wcwidth` assembly beside the tool, so they run under any .NET 10 SDK that
builds the solution: also the SDK that a distribution's recipe
puts in place of the pinned one. No rule of `validate` reads product source either. Whether an enum member
that a catalog names exists is checked in every build by the C# compiler, on the checked-in accessor code that
names it; whether a command ID exists is checked by a unit test (§4.2). The verbs that read product
source (`check`, `inventory`, `rewrite`, `rename`) load the compiler assemblies of the pinned SDK
(`CONVERSION_RULES.md` §8.1 says how they find them) and run in the job `localization` and on developers'
machines only.

**The tool depends on no product project.** `FileCat.Core` needs the tool to build, so the tool cannot reference
`FileCat.Core`. What both need is compiled into the tool from Core's source files with `Compile Include … Link`:
the catalog format's constants and reader (`CatalogFormat.cs`, `CatalogReader.cs`), the plural engine
(`PluralRules.cs`), the registry format and its reader (`RegistryFormat.cs`), `KeyChord.cs`, the tag check of `LanguageTag.cs` from L-A1, from package L-A3
on `Scripts.cs`, and from package L-A8 on `src/FileCat.Terminal/CellWidth.cs` (the terminal's width of a text in
cells, which that package moves out of `TerminalText` into a file of its own, so that rule V-09 and the terminal
measure with the same code). That is the whole list. The Core files use nothing outside the base class library
and no other file of `FileCat.Core`; `CellWidth.cs` uses the package `Wcwidth`, which the terminal's width code
already calls and `Directory.Packages.props` pins [code: `TerminalText.cs`, `Directory.Packages.props`], and the
tool gets a reference to that package with it: its one package reference. `ToolLinkedSourcesTests` (a test that compiles the linked
files alone, with that one package) keeps it so. `generate`, `compile` and `validate` need nothing else from product
code: a catalog's `enum` placeholder names its type and its members, and a `command` placeholder holds the ID.
The analyzer's verbs read product source with the compiler's syntax and semantic model, never from a compiled
product assembly.

**Build properties** (`Directory.Build.props`):

| Property | Default | Meaning |
|---|---|---|
| `FileCatComponent` | empty; set in each component's project file to its component name | The project owns catalogs |
| `FileCatTestLanguages` | `false` | `true` adds the languages of state `test` to the registry and the catalogs. The default is the release form, so that a build nobody of this project scripted (a distribution's recipe, the repository's own Nix recipes) never holds a pseudo-language. The short form `BUILD` passes `-p:FileCatTestLanguages=true`; the CI workflows set the environment variable `FileCatTestLanguages=true`, which MSBuild reads as the property (`Directory.Build.props` gives the default only where the property is empty, `Condition="'$(FileCatTestLanguages)' == ''"`, so that the environment's value stands) [doc: MSBuild exposes environment variables as properties]; the packaging scripts pass `false` on the command line, which wins over the environment; the release payload check fails if a test language is present |
| `FileCatLocalizedCatalogs` | `true` | `false` builds English only: the registry holds English alone and only English catalogs are embedded (the rollback switch, §7.5.6; also set by the one project whose assembly only a worker loads) |
| `FileCatCatalogClass` | The component's short name without dots, plus `Catalog` (`CoreCatalog`, `PlatformWindowsCatalog`) | The name of the component's public catalog class (§4.2) |

**Targets** (`eng/localization/FileCat.Localization.targets`, imported at the end of `Directory.Build.targets` for
every project; targets 1 to 3 have the condition that `FileCatComponent` is not empty, target 4 that the
project's folder is under `src/` and not under `src/ThirdParty/`, so that the analyzer sees every product
project, also one without a catalog):

1. A `ProjectReference` to the tool's project with `ReferenceOutputAssembly="false"`, `Private="false"`,
   `SkipGetTargetFrameworkProperties="true"`, `SetConfiguration="Configuration=Release"` and
   `GlobalPropertiesToRemove="RuntimeIdentifier;RuntimeIdentifiers;RuntimeFrameworkVersion;SelfContained;PublishSelfContained;UseAppHost;PublishReadyToRun;PublishReadyToRunComposite;TargetFramework;FileCatFrameworkDependentRelease;OutputPath;OutDir"`
   (the last two since L-A2: a build with `-o <folder>` would otherwise put the tool into the product's output),
   so that the tool is built once, in Release, for the build machine, before any component, whatever
   configuration the component is built in. Because the tool references no product project, this is not a
   cycle. The tool's assembly is `$(MSBuildThisFileDirectory)tool/bin/Release/net10.0/filecat-l10n.dll` in both
   forms of this target (this one and the fallback of package L-A2's stop condition); the targets take the path
   from the reference (`OutputItemType="_FileCatTool"`), so a build with `--artifacts-path`, as
   `eng/validation/cab-archive/cab_route_fixture.py` makes it, finds the tool below that folder. In L-A1 the tool project
   builds a portable host DLL with empty `RuntimeIdentifier` and `RuntimeIdentifiers`, `UseAppHost=false`,
   `SelfContained=false` and `PublishReadyToRun=false`. Give these properties and `RuntimeFrameworkVersion`
   local precedence in this project with `TreatAsLocalProperty`. Apply the same exclusions to restore so the
   tool never adds a target runtime pack or apphost to the product restore. Keep the existing serviced-runtime
   property and targets on the product projects.
2. `FileCatCompileCatalogs` runs before `AssignTargetPaths` and before compilation. Its input root is
   `FileCatMessagesDirectory`, defaulting to `$(MSBuildProjectDirectory)/Messages`. The archive writing project
   uses `../FileCat.Archives/Messages` with the explicit area filter `Writing`. Until L-B4 that selection is
   empty. Pass the same effective directory and area filter to input collection and `compile`.
   The input set is the effective `*.messages.json` and `*.g.cs` files, `lang/languages.json`, `lang/keynames.json`,
   `lang/glossary.json`, the component's PO files, the review ledgers, `parts.json`, the pinned CLDR file and the
   host tool's DLL, runtime config, dependency manifest and adjacent dependency assemblies. Inputs introduced
   in L-A8 join the list when their rules land. The output folder is
   `$(IntermediateOutputPath)l10n/<flavor>/`, where `<flavor>` is `test`, `release` or `english`.

   Before the incremental target, write an input manifest. Normalize input identities to repository-relative
   paths with slash separators and order them (L-A2: in the order of the item lists, and in each list as MSBuild
   expands a wildcard, by name without regard to case on every system; MSBuild has no sorting task). Record their content hashes and the effective component,
   class, area filter and flavor. Write the manifest only when its bytes change. Retain the output list from the
   last successful compile. Include the manifest in `Inputs` and the stamp plus every listed output in
   `Outputs`. A missing or unreadable output list invalidates the stamp. Accepted output names are only
   `MessageIndex.g.cs`, the catalog resources, the registry resource for Core and the English-only marker where
   applicable. If an input disappears, the manifest changes. On a rebuild remove the old stamp, compile into
   a temporary sibling directory, replace the prior generated set with the new set, then publish its output list
   and stamp last. Failed compilation fails the build. Only files on the successful output list are embedded.
   The compiler command is
   `dotnet "<tool assembly>" compile --component $(FileCatComponent) --out <that folder> [--messages <folder>] [--catalog-class <name>] [--test-languages] [--english-only]`
   (`--messages` takes `FileCatMessagesDirectory`. `--catalog-class` takes `FileCatCatalogClass` when set.)
   (with `--area Writing` when the writing project sets the filter). It applies every rule of level error to
   that project's catalogs, writes the compiled catalogs and
   `MessageIndex.g.cs` into that folder, and compares each checked-in `<Area>.g.cs` with the text that `generate`
   would write for its catalog (line ends are compared as LF, so a checkout with CRLF passes). A finding, or an
   accessor file that differs, fails the build with a line in the form of `CONVERSION_RULES.md` §8.1
   (`<file>(<line>,<column>): error <rule>: <text>`; "run filecat-l10n generate" for a stale file, rule `L10N-GEN`),
   which MSBuild shows as its own error. `compile` prints no warning and no note. The
   following item-registration target adds `MessageIndex.g.cs` to `Compile` on both fresh and skipped compiles.
3. `FileCatEmbedCatalogs`, before `AssignTargetPaths`, depending on 2. It reads the successful output list and
   adds those catalog paths to `@(_FileCatCatalog)`, then uses the per-item logical names of EX3b
   `<EmbeddedResource Include="@(_FileCatCatalog)" LogicalName="FileCat.Catalog.%(_FileCatCatalog.Filename)" WithCulture="false" Type="Non-Resx" />`;
   for `FileCat.Core` also `FileCat.Languages.bin` as the resource `FileCat.Languages`. Register the marker from
   that list when present. Keep the marker and all tool files out of the publish file list except for the marker
   embedded in a product assembly.
4. `FileCatWriteCompilerArguments`, after `CoreCompile`: writes the project's compiler command line (references,
   defines, sources, analyzer-generated files with `EmitCompilerGeneratedFiles`) to
   `$(IntermediateOutputPath)l10n/csc.rsp`. The verbs `check`, `inventory` and `rewrite` build each project's
   compilation from that file, so they see what the compiler saw on that machine.

`FileCat.Archives.Writing` links a subset of the sources of `FileCat.Archives` (its `Writing` folder without
three hosts, and thirteen other files) and is referenced by `FileCat.ArchiveWorker` alone [source: the project
files]. Its project file sets `FileCatComponent` to `FileCat.Archives`, `FileCatCatalogClass` to
`ArchivesWritingCatalog` (two public classes of one name in two assemblies would collide wherever both are
referenced) and `FileCatLocalizedCatalogs` to `false`: the worker words nothing for people (§4.11), so its
assembly holds the English catalog only, for its exceptions' English text. It links
`../FileCat.Archives/Messages/GlobalUsings.cs` and the accessor file of the area `Writing`. The areas of
`FileCat.Archives` are cut so that every message of a linked file is in the area `Writing` and no message of that area names an enum that the project does not compile; `generate` reads the project's `Compile` items
and fails when a linked file uses another area. Accessors and index keep the namespace
`FileCat.Archives.Messages` in both assemblies: the namespace follows the component, not the project.

**Generated files never land in a tracked folder.** The seven packaging scripts refuse, in CI, a checkout whose
build inputs hold a changed or an untracked file, and they name the source of every SBOM by that state. Two
things follow:

- `lang` becomes a build input. Package L-A1 adds it to the list in each of the seven scripts
  (`eng/publish.ps1`, `eng/package-terminal-windows.ps1`, `eng/package-linux.sh`, `eng/package-macos.sh`,
  `eng/package-terminal-linux.sh`, `eng/package-terminal-macos.sh`, `eng/fedora/build-rpms.sh`): a package must
  not be built from translation files that are not committed.
- Everything the tool generates at build or package time goes to an intermediate folder or under `artifacts/`,
  never under `src/` or `eng/`. The checked-in generated files are the accessor files alone.

| Output | Made by | Where |
|---|---|---|
| Compiled catalogs, the registry resource, `MessageIndex.g.cs`, `csc.rsp` | The build targets above | `$(IntermediateOutputPath)l10n/` |
| `filecat_text.h` | `native`, from each native program's build step | That program's intermediate folder (§4.10) |
| `Languages.iss`, `Messages.<name>.isl`, `DesktopMessages.iss` | `setup`, in the payload phase of `eng/publish.ps1` (desktop) and of `eng/package-terminal-windows.ps1` (terminal) | `artifacts/publish/setup-text-desktop/` and `artifacts/publish/setup-text-terminal/`: payload folders, so that the signing run's manifest covers them (`UI_AND_PLATFORMS.md` §7.6) |
| Desktop-entry lines, the metainfo file, the polkit policy | `system`, from `eng/package-linux.sh` | The script's staging folder; the checked-in English files stay as templates (`UI_AND_PLATFORMS.md` §8) |
| `<name>.lproj/InfoPlist.strings` | `system`, from `eng/package-macos.sh` | The bundle being built, before the first `codesign` (`UI_AND_PLATFORMS.md` §9) |
| winget locale manifests | `system`, from `eng/winget/New-FileCatManifest.ps1` | That script's output folder, beside the default-locale manifest |
| Reports of `inventory`, `check`, `rewrite`, `stats` | The verbs | `artifacts/l10n/` |

**CI.** `.github/workflows/ci.yml` gains the job `localization` (Linux runner). It has no `full` condition: it
runs on every pull request and every push, because it is the ratchet.

```
dotnet build FileCat.slnx -c Release
dotnet eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll generate --check
dotnet …/filecat-l10n.dll sync --check
dotnet …/filecat-l10n.dll validate
dotnet …/filecat-l10n.dll docs --check
dotnet …/filecat-l10n.dll check --counts artifacts/l10n/counts.json
dotnet …/filecat-l10n.dll ratchet --counts artifacts/l10n/counts.json
dotnet test tests/FileCat.Localization.Tests -c Release --no-build
```

The solution build comes first because the analyzer needs every project's compiler arguments (target 4). The job
also builds `src/FileCat.Core` a second time in the release form
(`dotnet build src/FileCat.Core -c Release -p:FileCatTestLanguages=false -o artifacts/l10n/release-form`) and gives
that folder to the tests in the variable `FILECAT_RELEASE_FORM`, for the one test that must see an assembly
without test languages. The jobs that build packages add `localization` to their `needs`. The
job's time is that build plus about four minutes [estimate: the build of the solution on the Linux runner is
measured in package L-A7 and written into `TESTS.md` §14].

**Test partitions change.** At the baseline no CI job runs `tests/FileCat.Terminal.Tests` or
`tests/FileCat.Application.Tests`: the workflow and the scripts under `eng/` name five test projects (Core, App,
Platform.Windows, Remote, Rendering) [source: a search of `.github/workflows` and `eng/` finds neither name]. The
new terminal and application tests would never run. Package L-A2 therefore adds the two projects and
`tests/FileCat.Localization.Tests` to the jobs that already run the small test projects on each system:

| System | Job | Change |
|---|---|---|
| Linux x64 and ARM64 | `portable` (it builds the solution) | Three `dotnet test tests/<project> -c Release --no-build` steps with `if: runner.os == 'Linux'`, beside the Remote and Rendering steps, with the same hang options |
| macOS, Windows ARM64 | `remote-rendering` | Three more `dotnet build tests/<project> -c Release -p:RestoreLockedMode=true` lines; on macOS three `dotnet test` steps; on Windows three `run-medium-integrity-test.ps1 -Project …` steps. The job keeps its name, because required checks are configured by name |
| Windows x64 | `windows` | `eng/validation/run-windows-ci-tests.ps1`: the three projects join `$projects`; `eng/validation/assert-windows-ci-tests.ps1`: three more rows in `$expected` and its closing sentence |

Measured at the baseline on the Windows workstation, Release, unelevated: the terminal test project builds in 37 s
and runs in 8 s (1,108 tests, of which 667 are for other systems and are skipped there); the application test
project runs in 3 s (47 tests, 24 skipped there). How long the Linux and macOS halves take is not measured: those
tests have never run in CI. L-A2 runs both projects on each system before it adds the steps; an existing test that
fails there for a reason that is not this work is a stop condition of that package, with a default (§7.3).

Which package adds which step of the job: L-A2 creates the job with the solution build, `generate --check`,
`validate` and the test step; L-A7 adds `check` and `ratchet` and puts `localization` into the `needs` of the
jobs that build packages; L-A8 adds `sync --check`, `docs --check` and the second build of `src/FileCat.Core`
with `FILECAT_RELEASE_FORM`.

`.gitlab-ci.yml` and `eng/ci/gitlab/workflows.json` are regenerated with `eng/ci/gitlab/generate.py`, never
edited. Tests run in English by default (`TESTS.md` §2), and package L-A5 adds `FILECAT_UI_LANGUAGE: en` to the
`env` block of every workflow, so that the scripts and harnesses that start a published FileCat (the instance
validators, the terminal capture) are pinned too; a harness that needs another language passes `--ui-language`.
`TESTS.md` §14 lists the release-gate runs that are not part of a merge request.

**Documents.** `eng/localization/docs.json` lists each document table that shows catalog text: the file, a marker
name and the area or `ref` prefix (`CONVERSION_RULES.md` §8.6 gives the schema and the table's layout). In the
document the table stands between `<!-- l10n:begin <name> -->` and `<!-- l10n:end -->`; `docs` rewrites what is
between them. Package L-A8 creates the file with an empty list; the first entries are the text tables of
`docs/design/cab/UI_TEXT.md` (decision D-L23), added by package L-B4 when the CAB texts are in the catalog.

### 4.15 Texts that stay English

The list is closed. Everything else FileCat shows is translated.

| Text | Why | How the code holds it |
|---|---|---|
| Identifiers that a format, protocol, API or standard defines, shown as they are | They are not words of a language (decision D-L22) | Tables marked `[FormatIdentifiers]`; `code` placeholders |
| Foreign messages (from .NET, the operating system, servers, tools, libraries) | FileCat does not own them | `text` placeholders; §4.8 |
| Logs, crash logs, trace checkpoints, the diagnostics archive, journals' stored English, journal notes | Prompt §1; support reads them | Positions P-02 and P-17; `ToEnglish`; `Loc.EnglishScope` |
| Machine-readable output (§4.12.4, R6) and `--version` | Scripts read them | Literals at technical positions |
| What a worker writes to its parent: reason codes, standard error diagnostics of the archive workers, the picture worker, the shell picture helper, the context-menu host and the macOS archive worker launcher | The parent words what the person sees | Position P-02: the projects of `workerFiles`, and inside the two front ends the members of `workerMembers` (`CONVERSION_RULES.md` §9.5), which hold the worker roles of `Program.cs` and of the terminal's Windows host; the three C files carry the file marker |
| The detail lines of the Linux permissions broker's consent ("Owner UID 1000 → 0", "Mode 0644 → 4755", "Target …") and its D-Bus error texts | They are part of a sealed digest, are compared byte for byte after authorization, and are held in buffers whose sizes were qualified against the graphical authentication agents (`consent.c`). The sentence above them comes from the polkit policy and is translated; FileCat's own review of the change, shown before the request, is translated | Unchanged C literals, marked; known limitation K-4 (§9.1) |
| The three fixed titles of elevation plans | Tokens of a byte-exact format (T-41) | Constants, marked `stored-form` |
| The scripts an administrator runs by hand, developer and CI tooling, the benchmark and human-check entry points (`NativeBenchmark`, `HumanCheckEntry`, `PrototypeEntry`) | Prompt §1 and §9 | A file-scope marker `// l10n-file: technical (<reason>)` in the first ten lines of the file, counted as one marker. Such a file belongs to no area and converts nothing; the package of its folder writes the marker |
| Messages marked `"english": true` | A text that must be readable when the UI language cannot be shown, or that speaks to a person who has not chosen the language | Exactly these: the terminal's start notice that it uses English and why (`UI_AND_PLATFORMS.md` §5.5, §5.9); the notice that a stored language is not included in this version, in both front ends (§1.3 there); the two missing-font notices (§2.6 there); and the English half of the Preview offer with "Keep English" and the close button's name (§1.3 there). The fixed text for an unreadable English catalog (§4.4) is a marked literal, because no catalog can serve it |
| The `(Language)` suffix on the Settings row in a non-English UI | A fixed way back to language selection | The marked literal of `UI_AND_PLATFORMS.md` §1.1 and Q-L-C1-3. |
| Product and feature names of `GLOSSARY.md` §2 ("FileCat", "FileCat Terminal") | Names | Do-not-translate terms inside translated messages (V-12) |
| The kind tags of the Size column, in both front ends: `<UP>`, `<DIR>`, `<LINK>`, `<SHARE>`, `<KEY>` | Signs of the two-panel tradition, not words; the terminal's panel fits each row exactly, so a longer tag cuts the date beside it [EX9] | Position P-18; their tooltips and accessible names ("folder", "parent folder") are messages |
| The month abbreviations in filecat-tui's two date columns ("Dec 21 14:05", "Dec 21") | The columns are 12 and 6 cells wide, and the abbreviated month names of 11 of 12 Russian months, of all Ukrainian and of 10 Hebrew ones do not fit them [EX9]. The Properties page and every sentence show dates in the regional format (known limitation K-9) | The existing invariant format, position P-19 |

### 4.16 Code changes at file and member level

Stage A and the cross-cutting changes of Stages B and C. The conversion of a surface changes many more members,
all by the rules of `CONVERSION_RULES.md`; they are not listed one by one.

#### 4.16.1 New files

| File | Namespace | Types |
|---|---|---|
| `src/FileCat.Core/Localization/Loc.cs`, `LanguageSelection.cs` | `FileCat.Core.Localization` | `public static class Loc` (below); `public enum StartKind { Application, Terminal, Worker }`; `public sealed record LanguageDecision`; `public enum LanguageSource`; `internal static class LanguageSelection` and `LanguageInputs` (§4.7.6) |
| `…/UiLanguage.cs`, `RegistryFormat.cs`, `LanguageRegistry.cs`, `MessageTable.cs`, `CatalogFormat.cs` (the constants of `CATALOG_FORMAT.md` §10, shared with the tool), `CatalogReader.cs`, `MessageFormatter.cs`, `PluralRules.cs`, `LocalizedText.cs`, `Fault.cs`, `RegionalFormat.cs`, `KeyNames.cs`, `TextDirection.cs`, `LanguageMatcher.cs`, `LanguageChoiceFile.cs` | same | As §4.3 to §4.7 give them |
| `…/Fmt.cs`, `Fmt.Numbers.cs`, `Fmt.Sizes.cs`, `Fmt.Time.cs`, `Fmt.Lists.cs` | same | `public static partial class Fmt`; `public enum NumberStyle`, `SizeStyle`, `DurationStyle`, `DateStyle`, `ListKind`, `ListNext { OwnScript, Other }` (the selector of the "and" patterns, `FORMATTING.md` §8.3); `public readonly record struct TimeEstimate`; `public interface ICommandKeySource`. `FORMATTING.md` §15 gives every member with its signature |
| `…/Scripts.cs` | same | `internal static class Scripts`: `Script Of(Rune)` with `enum Script { Latin, Greek, Cyrillic, Hebrew, Han, Digit, Other }` by the fixed ranges of `FORMATTING.md` §8.3; used by `Fmt.List` and by the Chinese spacing of `FORMATTING.md` §10 |
| `…/LanguageTag.cs` (L-A1) | same | `internal static class LanguageTag` with `bool IsWellFormed(string? tag)`, used by registry validation and by `LanguageMatcher` in L-A4. Its supported syntax is in `CATALOG_FORMAT.md` §7.1. |
| `…/SystemLanguages.cs`, `.Windows.cs`, `.Unix.cs`, `.MacOS.cs` | same | `internal static partial class SystemLanguages` |
| `…/OneOrMany.cs` | same | `public enum OneOrMany { One, Many }` and `public static class Count` with `OneOrMany OneOrMany(long n)` (`One` for exactly 1): the selector of a text that depends on a number without showing it (`CATALOG_FORMAT.md` §5.4) |
| `…/HostSystem.cs` | same | `public enum HostSystem { Windows, MacOS, Linux }`: the system the process runs on, for selector messages whose text differs by system (`CONVERSION_RULES.md` §3.4); `Loc.Host` returns it |
| `…/CatalogNames.cs`, `TypedWords.cs` | same | `public static class CatalogNames`: `bool Matches(string? typed, LocalizedText name)` (`CONVERSION_RULES.md` §5.1; package L-B1). `public static class TypedWords`: `bool Matches(string? typed, LocalizedText word)` (`UI_AND_PLATFORMS.md` §5.6; package L-B12). The two places where typed input is compared with a catalog word |
| `…/AccessKeys.cs` | same | `public static class AccessKeys`: `string Strip(string text)`, `char? KeyOf(string text)`, `string ForAvalonia(string text)` (`UI_AND_PLATFORMS.md` §3) |
| `…/Attributes.cs` | same | `DisplayTextAttribute`, `TechnicalAttribute`, `TokensAttribute`, `FormatIdentifiersAttribute` (markers for the analyzer; no behavior) |
| `…/MessageArg.cs` | same | `public readonly struct MessageArg` with the factory methods of §4.2 (one per placeholder type) and implicit conversions from `long`, `int`, `KeyChord`, `LocalizedText`, `TimeSpan` and `TimeEstimate` (to `Count`, `Count`, `Key`, `Msg`, `Duration` and `TimeLeft`). There is no conversion from `string` or `DateTime`: the type of such a value must be said |
| `src/FileCat.Core/Jobs/ErrorClass.cs` | `FileCat.Core.Jobs` | `public enum ErrorClass` (§4.8); `BinKind` goes into `JobModel.cs` beside `RecycleText` |
| `src/<Project>/Messages/GlobalUsings.cs`, `<Area>.messages.json`, `<Area>.g.cs` | `<Component>.Messages` | §4.2; `<Area>.g.cs` is written by `generate` and checked in; `MessageIndex.g.cs` is written by the build into the intermediate folder |
| `src/FileCat.Terminal/HintRow.cs` | `FileCat.Terminal` | `internal readonly record struct HintItem(KeyChord? Key, TextSegments Segments)`; `internal static class HintRow`: `IReadOnlyList<HintItem> Split(TextSegments row)`, `TextSegments Fit(IReadOnlyList<HintItem> items, int width)` (`UI_AND_PLATFORMS.md` §5.2) |
| `eng/localization/**`, `lang/**`, `tests/FileCat.Localization.Tests/**` | | §4.14 |
| `eng/validation/Measure-Startup.ps1` | | §4.13 |
| The files of the Stage C features (`LocalizedApplication`, `UiDirection`, `MirroredKeys`, `FontFallbackPlan`, `FontCoverage`, `MenuKeyText`, `Themes/MenuItemTheme.axaml`, `Placeholder`, `AppRestart`, `LanguageOfferViewModel`, `TextClipboard`, `AccessibleText`, `IsolateFreeNames`, `QuickSearchInputClient`, `TerminalLanguage`, `TerminalLayoutReport`, `ConsoleText`, `CommandSearchMatcher`) and the screenshot tool's `LayoutReport` (Stage A, package L-A9) | | Each is specified, with its path and members, in the package that creates it (§7.3) and in the appendix section that package names: `UI_AND_PLATFORMS.md` §1.3, §1.7, §2.2, §2.6, §3.3, §3.4, §5.5, §5.7, §5.10 and §6; `RIGHT_TO_LEFT.md` §2.1 and §6; main plan §4.7.7 |

Which package creates what: L-A2 creates `Loc` with `Text`, `Format`, `Language`, `Host`, `TestHost` and
`PendingDiagnostics`, `FlushDiagnostics` and the first test-scope signatures below, and `UiLanguage`, `RegistryFormat`, `LanguageRegistry`, `MessageTable`, `CatalogFormat`,
`CatalogReader`, `MessageFormatter` (text, `name`, `count` and `enum` values; the other types in L-A3),
`PluralRules`, `MessageArg`, `HostSystem`, `OneOrMany` and `Attributes`. L-A3 creates `Fmt`, `Scripts`,
`RegionalFormat`, `KeyNames`, `TextDirection`, `LocalizedText`, `Fault` and `AccessKeys`, and adds to `Loc`:
`Regional`, `IsRightToLeft`, `IsolationEnabled`, `CommandKeys`, `Defer`, `EnglishScope`, `LanguageScope`,
the expanded `UseForTest` overloads. L-A2 supplies `UseForTest(string languageId)`, the internal fixture-language overload without optional parameters, and `AddCatalogsForTest`. L-A3 expands the two overloads to the signatures below. L-A4 creates `LanguageSelection`, `SystemLanguages`, `LanguageMatcher`
and `LanguageChoiceFile`, and adds `Start`, `OpenProfile`, `Freeze` and `Decision`. `ErrorClass` and `BinKind` come with
L-B1, `HintRow` with L-B12.

`Loc`'s public members:

```csharp
public static UiLanguage Language { get; }
public static RegionalFormat Regional { get; }
public static bool IsRightToLeft { get; }
public static HostSystem Host { get; }
public static bool IsolationEnabled { get; set; }      // set before Freeze; §4.5
public static bool TestHost { get; set; }              // set by tests/TestHost.cs; §4.4
public static ICommandKeySource? CommandKeys { get; set; }   // set by a front end once its key map exists; FORMATTING.md §15
public static IReadOnlyList<string> PendingDiagnostics { get; }   // §4.4
public static void FlushDiagnostics(Action<string> write);
public static LanguageDecision Start(string? argumentLanguage, StartKind kind, params ReadOnlySpan<MessageTable> catalogs);
public static LanguageDecision OpenProfile(string? settingsDirectory, Func<UiLanguage, bool>? canShow = null);
public static void Freeze();
public static string Text(MessageTable table, int message);
public static string Format(MessageTable table, int message, int variant, long count, bool plural,
                            params ReadOnlySpan<MessageArg> args);
public static LocalizedText Defer(MessageTable table, int message, int variant, long count, bool plural, int step,
                                  params ReadOnlySpan<MessageArg> args);
public static IDisposable EnglishScope();
public static IDisposable LanguageScope(UiLanguage language);
public static IDisposable UseForTest(string languageId, bool? isolation = null, KeyNameUse? keyNames = null,
                                     RegionalFormat? regional = null);
// internal, for tests (§4.4):
internal static IDisposable UseForTest(UiLanguage language, bool? isolation = null, KeyNameUse? keyNames = null,
                                       RegionalFormat? regional = null);
internal static void AddCatalogsForTest(params ReadOnlySpan<MessageTable> catalogs);
```

`StartKind.Worker` uses inputs 1 and 5 of §4.7.1 only, creates no culture and freezes at once. `OpenProfile(null)`
freezes without reading a file. `StartKind.Terminal` sets `KeyNames.DefaultUse` to `Terminal`.

#### 4.16.2 Entry points

Every row names its package. Each managed executable that passes catalogs declares them once, in
`Messages/ProcessCatalogs.cs`: `internal static class ProcessCatalogs { internal static readonly MessageTable[]
All = [CoreCatalog.Table, AppCatalog.Table, …]; }`, the catalog of every component the process contains. The
test `ProcessCatalogsTests.Lists_every_component` of that executable's test project (`FileCat.App.Tests`,
`FileCat.Terminal.Tests`; for the elevated helper `FileCat.Platform.Windows.Tests`, which references the helper's
project for this) compares `All` with the `…Catalog` classes found by reflection in the executable's assembly
and in every `FileCat.*` assembly it references, directly or through another.

| Entry point | Change |
|---|---|
| `src/FileCat.App/Program.cs`, `Main` (L-A4) | Classify the role, extract its language slot (§4.7.1) and call `Loc.Start(argumentLanguage, kind, ProcessCatalogs.All)` before ordinary startup. `WorkerRoles.Is` (new, same file) holds the role tests that `Main` makes today (storage-cloud query, archive workers, picture sandbox, picture worker, context-menu host, recovery census). `--version` output is unchanged. After `SingleInstance.TryForward` has returned false and before `BuildAvaloniaApp()`: `Loc.OpenProfile(settingsDirectory)`, where `settingsDirectory` is `AppPaths.Resolve(options.Profile, dataRoot: options.DataRoot).SettingsDirectory` (the call `TryForward` makes too), or `null` for a benchmark run. `BuildAvaloniaApp` then calls `LocalizedApplication.Configure` (package L-C6; `UI_AND_PLATFORMS.md` §2.6) |
| `src/FileCat.App/Services/AppServices.cs` | No call of `Loc`: the language is fixed before `AppServices` exists. Tests that construct `AppServices` stay in English and may construct it many times |
| `src/FileCat.App/StartupOptions.cs`, `Parse` | In L-A4 `Program.Main` removes the language option before `Parse` and `ToForwardArgs`. Accepts `--benchmark-startup`: L-A6 |
| `src/FileCat.App/Services/AdministratorWindow.cs`, `CreateStartInfo` (L-A4) | Puts what `LanguageArguments.ForChild()` returns (the pair, or nothing; §4.9) before `--new-instance` |
| `src/FileCat.App/Services/WindowsContextMenu.cs` | The parent puts the pair of `LanguageArguments.ForChild()` (§4.9) directly after `--native-context-menu`, before coordinates and paths. In L-A4 `Program.Main` takes that slot before dispatch and passes the original role arguments to `RunHost`. The host's one menu item becomes a message with its surface (L-B9) |
| `src/FileCat.Terminal/Program.cs`, `TerminalEntry.RunPaired`, `RunPrivate`, `RunPairedWindows` | The producing managed entry point takes its language slot once (§4.7.1) and calls `Loc.Start(argumentLanguage, kind, ProcessCatalogs.All)` before help, refusals or dispatch. The Windows and Unix paired entry points pass the already consumed vector to shared session entry. Census and archive worker modes pass null without altering their protocol arguments. `RunSession` sets `TerminalText.AsciiOnly`, starts `TerminalLookHost` as it does today, and then calls `Loc.OpenProfile(paths.SettingsDirectory)`, directly before the first frame is drawn: the place that `UI_AND_PLATFORMS.md` §5.5 gives, so that L-C8 only adds the second argument, `TerminalLanguage.CanShow`; `ITerminalSessionPaths` gains `string? SettingsDirectory` (the folder of `KeyOverridesPath`; `null` for `ElevatedReadOnlyPaths`). All of this is L-A4. `TerminalText.UseInvariantNumbers()` is removed with its call (decision D-L10) in L-B14, the last terminal part, when every number the terminal writes comes from `Fmt` and the frame writer maps the regional separators for ASCII terminals; not before |
| `src/FileCat.Terminal/InstalledTerminalEntry.cs`, `WindowsTerminalEntry.cs` (L-A4) | `--ui-language` is allowed with `--elevated`. Two changes of English help text, listed in the package's receipt: `Usage` places `[--ui-language ID]` immediately after the executable and its last line becomes `"                   [--charset utf-8|ascii] [--elevated]"`, and each of the three variants of `Help` gains, before its line "In the panels F1 lists every key…", the line `"--ui-language ID starts in that interface language; en is always available.\n"` |
| `src/FileCat.PrivilegedHost/Program.cs`, `Main`, `TryParse` (L-A4) | Take the privileged suffix of §4.7.1, then call `Loc.Start(argumentLanguage, StartKind.Application, ProcessCatalogs.All)` (Core, Platform.Windows, Recovery, which Platform.Windows refers to, and the helper's own) and `Loc.Freeze()`. `TryParse` retains the exact original operation grammar and validates the remaining arguments. |
| `src/FileCat.Platform.Windows/Elevation/ElevationBroker.cs`, `Launch` (L-A4) | The argument string ends with the pair of `LanguageArguments.ForChild()` (§4.9) |
| `src/FileCat.ShellHost/Program.cs`, `src/FileCat.ArchiveWorker/Program.cs` (L-A4) | `Loc.Start(null, StartKind.Worker)` (no catalog list: a worker renders no stored reference) |
| `tests/FileCat.Screenshots` (pictures of every window, dialog and menu, command by command) and `eng/Screenshots` (the main window, for icons and themes) | L-A4: Take the public prefix, call `Loc.Start(argumentLanguage, StartKind.Application, FileCat.App's ProcessCatalogs.All)` and `Loc.OpenProfile(null)`, and parse the remaining tool arguments. Their application classes call `LocalizedApplication` (packages L-C2, L-C5, L-C6) |
| Native programs (L-B16) | §4.10 |

A text that is made before `OpenProfile` and shown after it must be a `LocalizedText`, so that it renders in the
language of the stored choice. One exists: `StartupOptions.LinkDraftProblem`, which is captured in `Main` before the
profile is known; it holds `ErrorText.ForPeople(exception)`. `LocalizedText.ToString()` caches its rendering only
once `Loc` is frozen.

#### 4.16.3 Changed members outside the conversion rules

| Member | Change | Package |
|---|---|---|
| `KeyChord` (`src/FileCat.Core/Commands/KeyChord.cs`) | New `ToInvariantString()`, added already by L-A3 beside the existing members (the stored form of a `key` needs it; nothing else changes there, and until L-B1 the test `KeyNamesTests.English_table_equals_KeyChord_DisplayNames` keeps the key-name table and the old names equal). In L-B1: `ToString()` returns it; `ToDisplayString()` and `DisplayNames` are removed (their English names move to the key-name table of `FORMATTING.md` §11); `TryParse` unchanged. A chord that a text shows implicitly (`$"{chord} is bound to both …"` in `CommandRegistry.cs`, a concatenation, a `string.Join`) would silently change from "Ctrl+PgUp" to "Ctrl+PageUp": the analyzer reports a `KeyChord` in an interpolation, a concatenation or a join (rule A-17), and L-B1 changes each such site to `KeyNames.Display(chord)` in the same package | L-B1 |
| `CommandRegistry.CreateDefault` | Loses its `translations` parameter (L-A5); a person's own labels are applied afterwards with `ShowLabels(labels)`, by the desktop application only. `CommandDefinition` gains `CommandCategory Category` (T-55; L-B1). In L-B2 its texts come from accessors: `Title` becomes `LocalizedText`, `KeyBar`, `Description` and `Keywords` become `LocalizedText?`; `EnglishTitle` is `Title.ToEnglish()` and `EnglishKeywords` is `Loc.Keywords(Keywords, english: true)`, for the command search. `ShowLabels` then sets what is displayed as title and key-bar label and leaves the catalog's title for the search and for every record | L-A5, L-B1, L-B2 |
| `Loc.Keywords` (new) | `public static IReadOnlyList<string> Keywords(LocalizedText? keywords, bool english = false)`: the words of a text of the role `keywords`, split at `;` and trimmed (empty for `null`) | L-B2 |
| `LocalizedText.NamesPath` (new) | `internal bool NamesPath(string path)`: compare the raw `PathValue.Text` or `name`, including nested text, with the path or its last component. For a `PathValue`, find the last component using its declared syntax (T-63). | L-B3 |
| `TextSegments.ToHtml` (new) | `public string ToHtml()` (§4.12.4) | L-B6 |
| `KeyNames.TryParseDisplay` (new) | `public static bool TryParseDisplay(string? text, out KeyChord chord)` (`CONVERSION_RULES.md` §5.3) | L-B1 |
| `CommandTranslations` (`CommandTranslations.cs`) and its tests in `tests/FileCat.Core.Tests/CommandTests.cs` | Replaced by `CommandLabelFile` with `CommandRegistry.ShowLabels` and `Loc.SystemUICulture`, and by `CommandLabelFileTests` | L-A5 |
| `Keymap.GetGestureText` | Returns `KeyNames.Display` of the first chord | L-B1 |
| `ErrorText.Classify`, `ClassifyErrno` (`Executors.cs`) | Return `ErrorClass`; new `ForPeople(Exception)`, without the frame of §4.8 rule 2 until the last commit of L-B16 | L-B1; the frame: L-B16 |
| `AppLog.Record` (`Diagnostics.cs`) | Writes `Fault.English(ex)` instead of `ex.Message` | L-A3 |
| `MainViewModel.Notify` | The overloads of §4.12.3 | L-B9 |
| `Job`, `JobRequest`, `InterruptedJob`, `JobJournal`, `RecoveryReviewRecord`, `VerificationResult`, `VerificationCache`, `ElevationResult`, `EditSessionRecord` | §4.12.3 | L-B5 |
| `Formatters` (`src/FileCat.App/Services/Formatters.cs`), `SizeText`, the terminal's `TerminalText.Bytes`, `UiCount`, `Many` and the other helpers of `CONVERSION_RULES.md` §4 | Replaced by `Fmt` | The package that converts their last use |
| `TerminalText.PadCell`; new `PadCellStart` | The 13 padding calls | L-B12 |
| `TerminalFrame.Put`; `TerminalText.FitHints`, `GluedSpaces`; `LocalTerminalSession.FitKeys` | Work on `HintRow` and `TextSegments` (T-32) | L-B12 |
| `Program.BuildAvaloniaApp`, and the builders of the screenshot tools, the test applications and the start-up alert | Call `LocalizedApplication.Configure` (the six classes of `RIGHT_TO_LEFT.md` §2.1). From L-C6 on it registers the font fallbacks of `FontFallbackPlan` in one `FontManagerOptions` with the existing Linux default family (`UI_AND_PLATFORMS.md` §2.6). The font stacks of `ThemeManager` and `ContentFontPolicy` do not change | The calls: L-C2; the fonts: L-C6 |
| `PictureWorker.Fail`, `PictureDecoder.Read` | T-59 | L-B9 |

#### 4.16.4 Project and repository files

| File | Change |
|---|---|
| `Directory.Build.props` | The four public build properties of §4.14 (L-A2). The tool project clears the inherited target runtime list in L-A1. `FileCat.Localization.targets` supplies the messages-directory and area-filter inputs. |
| `Directory.Build.targets` | Imports `eng/localization/FileCat.Localization.targets`; excludes the tool's project from the self-contained runtime raise |
| `eng/localization/tool/packages.lock.json`, `tests/FileCat.Localization.Tests/packages.lock.json` (L-A1); `tests/FileCat.Localization.Benchmark/packages.lock.json` (L-A3); `tests/FileCat.Localization.Probe/packages.lock.json` (L-A4) | New lock files, each made with `-p:FileCatUpdateDependencyLocks=true` by the package that adds the project: the target `FileCatRequireDependencyLock` fails a project without one |
| `src/FileCat.Core/FileCat.Core.csproj` | `InternalsVisibleTo Include="FileCat.Localization.Tests"` beside the existing entries |
| `src/FileCat.Archives.Writing/FileCat.Archives.Writing.csproj` | `FileCatComponent`, `FileCatCatalogClass`, `FileCatLocalizedCatalogs`, `FileCatMessagesDirectory` and the `Writing` area filter (L-A2); the links of `../FileCat.Archives/Messages/GlobalUsings.cs` and of the accessor file of the area `Writing` (§4.14) are added by L-B4, when those files exist |
| `src/FileCat.ShellHost/FileCat.ShellHost.csproj` | `FileCatLocalizedCatalogs` is `false` (L-A2): the helper words nothing for people (§4.11), so its catalog holds English alone |
| Each component's `.csproj` (`FileCat.Core`, `FileCat.Application`, `FileCat.Archives`, `FileCat.Archives.Writing`, `FileCat.Platform.Windows`, `FileCat.Remote`, `FileCat.Recovery`, `FileCat.App`, `FileCat.Terminal`, `FileCat.PrivilegedHost`, `FileCat.ShellHost`) | `<FileCatComponent>`, set in all eleven by L-A2. `FileCat.Archives.Rar15` has none: it stays an independent library under the LGPL with English technical texts (§9.2.1). A component without an area file gets an empty catalog and its `…Catalog` class from the build (`CATALOG_FORMAT.md` §4), so that the entry points of L-A4 can name every catalog before any text is converted |
| `FileCat.slnx` | Adds the tool's project and `tests/FileCat.Localization.Tests` (L-A1), `tests/FileCat.Localization.Benchmark` (L-A3) and `tests/FileCat.Localization.Probe` (L-A4) |
| `.gitattributes` (L-A1; the one list, which `CATALOG_FORMAT.md` §1 refers to) | `lang/** text eol=lf`, `**/Messages/*.messages.json text eol=lf`, `**/Messages/*.g.cs text eol=lf`, `eng/localization/messages/** text eol=lf`, `eng/localization/cldr/** text eol=lf`, `eng/localization/*.json text eol=lf`. The tool's own sources and the targets file follow the repository's default |
| `.github/workflows/ci.yml`, `eng/validation/run-windows-ci-tests.ps1`, `eng/validation/assert-windows-ci-tests.ps1`; `.gitlab-ci.yml` and `eng/ci/gitlab/workflows.json` (both generated) | §4.14 |
| `THIRD-PARTY-NOTICES.md`, `licenses/` | L-A1: the row `\| Unicode CLDR plural rules (cldr-core, supplemental/plurals.json) \| 49.0.0 \| Unicode-3.0 \| Build input: compiled into FileCat's language registry; the file is eng/localization/cldr/plurals.json \|` and the folder `licenses/cldr/` (§4.14). L-D1: a row and the license text for the vendored Inno Setup translation file of Simplified Chinese, which that package adds with the language's registry entry (`UI_AND_PLATFORMS.md` §7.2) |
| `eng/publish.ps1` and the packaging scripts | Pass `-p:FileCatTestLanguages=false`; run `filecat-l10n payload` on the published folder; list `lang` among their build inputs (§4.14). `publish.ps1` and `package-terminal-windows.ps1` also run `filecat-l10n setup` in their payload phase and require their text folder under `artifacts/publish/` in a `-FromPayload` run |
| `eng/signing/Invoke-WindowsSigningRun.ps1` | `Get-PayloadFolders` lists the two installer text folders; the payload manifest gets the next schema number (`UI_AND_PLATFORMS.md` §7.6) |
| `eng/Compile-WindowsInstaller.ps1`, `eng/toolchains/inno-setup.json` | `/DTextDir`; the generated text files and the vendored language file in the input inventory; the manifest's new member `VendoredLanguageFiles` (`UI_AND_PLATFORMS.md` §7.2, §7.6) |
| `eng/fedora/filecat.spec`, `eng/fedora/build-rpms.sh`, `eng/aur/filecat-bin/PKGBUILD` and `.SRCINFO`, `eng/apt/dep11.py`, `eng/apt/test_dep11.py`, `eng/winget/New-FileCatManifest.ps1`, `eng/winget/Test-FileCatManifest.ps1` | `UI_AND_PLATFORMS.md` §7.5, §8.2 to §8.4 |
| `src/FileCat.App/Windows/AdministratorLauncher.targets`, `eng/Build-PrivilegedBootstrap.ps1`, the terminal hosts' native build steps | Run `filecat-l10n native` and add its output folder to the include path (§4.10) |

No package reference is added to a product project (the tool gains `Wcwidth`, §4.14, which no payload holds
because of it), and no file is added to a published payload except through `UI_AND_PLATFORMS.md`
§7 to §9 (installer language files inside the installer, `.lproj` folders, translated lines inside existing Linux
files).

## 5. Language matrix

### 5.1 Identity

The rows are the entries of `lang/languages.json`, in its order, which is also the order of the language list
(decision D-L35): English, the Latin-script languages by their own names, the Cyrillic ones, Hebrew, Chinese.

| Language | Catalog ID | Name in the list (endonym) | Script, direction | Integer plural categories (CLDR 49) | Rule set | Falls back to |
|---|---|---|---|---|---|---|
| English (source) | `en` | English | Latin, left to right | one, other | `en` | (none) |
| Czech | `cs` | Čeština | Latin, left to right | one, few, other | `cs` | English |
| German | `de` | Deutsch | Latin, left to right | one, other | `de` | English |
| Spanish (international) | `es` | Español | Latin, left to right | one, many, other | `es` | English |
| French | `fr` | Français | Latin, left to right | one, many, other | `fr` | English |
| Polish | `pl` | Polski | Latin, left to right | one, few, many | `pl` | English |
| Brazilian Portuguese | `pt-BR` | Português (Brasil) | Latin, left to right | one, many, other | `pt` | English |
| Slovak | `sk` | Slovenčina | Latin, left to right | one, few, other | `sk` | English |
| Russian | `ru` | Русский | Cyrillic, left to right | one, few, many | `ru` | English |
| Ukrainian | `uk` | Українська | Cyrillic, left to right | one, few, many | `uk` | English |
| Hebrew | `he` | עברית | Hebrew, right to left | one, two, other | `he` | English |
| Simplified Chinese | `zh-Hans` | 简体中文 | Han (Simplified), left to right | other | `zh` | English |

Names of each language as the platforms write them (the registry fields of `CATALOG_FORMAT.md` §7.1):

| Catalog ID | `match` | `exclude` | `windows` | `posix` | `apple` | `inno` name and file |
|---|---|---|---|---|---|---|
| `en` | `en` | | `en-US` | `en` | `en` | `en`, `compiler:Default.isl` |
| `cs` | `cs` | | `cs-CZ` | `cs` | `cs` | `cs`, `Czech.isl` |
| `de` | `de` | | `de-DE` | `de` | `de` | `de`, `German.isl` |
| `es` | `es` | | `es-ES` | `es` | `es` | `es`, `Spanish.isl` |
| `fr` | `fr` | | `fr-FR` | `fr` | `fr` | `fr`, `French.isl` |
| `pl` | `pl` | | `pl-PL` | `pl` | `pl` | `pl`, `Polish.isl` |
| `pt-BR` | `pt` | | `pt-BR` | `pt_BR`, `pt` | `pt-BR` | `pt_BR`, `BrazilianPortuguese.isl` |
| `sk` | `sk` | | `sk-SK` | `sk` | `sk` | `sk`, `Slovak.isl` |
| `ru` | `ru` | | `ru-RU` | `ru` | `ru` | `ru`, `Russian.isl` |
| `uk` | `uk` | | `uk-UA` | `uk` | `uk` | `uk`, `Ukrainian.isl` |
| `he` | `he`, `iw` | | `he-IL` | `he` | `he` | `he`, `Hebrew.isl` |
| `zh-Hans` | `zh` | `zh-Hant`, `zh-TW`, `zh-HK`, `zh-MO` | `zh-CN` | `zh_CN`, `zh_SG` | `zh-Hans` | `zh_Hans`, the vendored `ChineseSimplified.isl` |

The test languages `qps-ploc`, `qps-ploca`, `qps-plocm` (and `cy` on the proof branch) have `match` empty: only an
explicit ID selects them.

### 5.2 From a system preference to a catalog

`LanguageMatcher.Match(tags, shipped)`:

```
for each tag in the system's list, in order:
    t := normalize(tag)                      # see below; an empty or unusable tag is skipped
    for each shipped language L, in registry order:
        if t equals an entry of L.exclude, or starts with one followed by "-": continue with the next L
        if t equals an entry of L.match, or starts with one followed by "-": return L
return none                                   # the caller uses English
```

`normalize`: split at `-` and `_`; drop a charset (`.UTF-8`) and a POSIX modifier that §4.7.2 did not turn into a
script; lower-case the language, title-case a four-letter script, upper-case a two-letter or three-digit region;
keep language, script and region and drop every other subtag (variants, extensions, the non-standard third subtags
that .NET makes from POSIX modifiers); a tag whose first subtag is not two or three letters is unusable.

The first tag that selects any shipped language ends the walk, **English included**: a list "English, Czech"
selects English. What the selected language's state then means (use it, or stay in English and offer it) is
§4.7.5.

Every preference observed in EX2 and EX12, and the cases the prompt names, with the result. These rows are the test
data of `LanguageMatcherTests`.

| System's list (most preferred first) | Result | Why |
|---|---|---|
| `en-US` | `en` | |
| `en-US`, `cs` (the planning workstation's Windows list) | `en` | The first entry matches a shipped language |
| `cs-CZ`, `en-US` | `cs` | |
| `de-AT`; `de-CH`, `fr-CH` | `de`; `de` | A region does not matter for German and French |
| `fr-CA`; `fr-BE` | `fr` | |
| `es-MX`; `es-419`; `es-ES`; `es-US` | `es` | One Spanish catalog |
| `pt-BR`; `pt-PT`; `pt`; `pt-AO` | `pt-BR` | European Portuguese gets the Brazilian catalog until a `pt-PT` catalog exists (prompt §1) |
| `zh-CN`; `zh-SG`; `zh`; `zh-Hans`; `zh-Hans-HK`; `zh-MY` | `zh-Hans` | |
| `zh-TW`; `zh-HK`; `zh-MO`; `zh-Hant`; `zh-Hant-CN` | none: English | A Traditional Chinese preference does not select Simplified |
| `zh-TW`, `zh-CN`, `en` | `zh-Hans` | The walk continues past an entry that matches nothing |
| `iw-IL`; `iw`; `he-IL`; `he` | `he` | The legacy code |
| `sk-SK`, `cs-CZ` | `sk` | No fallback between Slovak and Czech, but each is selected in its own right |
| `uk-UA`, `ru-RU`; `ru-UA` | `uk`; `ru` | The language decides, not the region |
| `ja`, `ru`, `en` | `ru` | |
| `it`, `nb` | none: English | |
| `de-DE-EURO` (from `de_DE.UTF-8@euro`) | `de` | The third subtag is dropped |
| `sr-RS-LATIN`; `xx-YY` | none: English | |
| (empty list: a `C` or `POSIX` session, no variable set) | none: English | |
| `en-CZ` (what .NET reports on a Mac with an English language and a Czech region) | `en` | |
| `LANGUAGE=de:fr` with `LANG=en_US.UTF-8` | `de` | `LANGUAGE` comes first on Linux |
| `LANGUAGE=zh_TW:zh_CN:en` with `LANG=en_US.UTF-8` | `zh-Hans` | |
| `LANG=en_US.UTF-8`, `LC_MESSAGES=cs_CZ.UTF-8` | `cs` | `LC_MESSAGES` before `LANG` |
| `LANG=de_DE.UTF-8`, `LC_MESSAGES=C` | none: English | The messages locale is `C` |

The same table holds for every package type: the Snap, the AppImage and the installed packages read the same
variables, and the macOS bundle the same system call (gate G-EX2-GUI checks the sessions).

### 5.3 Conventions by language

The binding text of each language's conventions is its style guide (`TRANSLATION_GUIDE.md` §5.1 to §5.11, copied
into `lang/<id>/STYLE.md` by package L-D1); this table is their summary (decision D-L30). The rules that hold for
every language (one catalog for both front ends and all systems, sentence case, no address where a neutral form
exists, the ellipsis character, placeholders, whole sentences for plural forms) are in §5.0 there. Number
formats are not in this table, because they follow the system's regional format, not the UI language
(`FORMATTING.md` §1 and §2).

| Language | Address, where it cannot be avoided | Commands, buttons, menu items | Questions; errors | Quotation marks around a name | Byte word; units | Key names that differ from English | Access keys |
|---|---|---|---|---|---|---|---|
| es | tú; plural "ustedes" | Infinitive ("Abrir", "Guardar como…") | "¿Eliminar 3 elementos?"; "No se puede" + infinitive | “name” | byte, bytes; KB, MB, GB | Mayús, Entrar, Espacio, Retroceso, Supr, Inicio, Fin, Re Pág, Av Pág | A letter without an accent or ñ |
| pt-BR | você, mostly implicit | Infinitive ("Abrir", "Salvar como…") | "Excluir 3 itens?"; "Não é possível" + infinitive | “name” | byte, bytes; KB, MB, GB | Espaço | A letter without an accent or cedilla |
| de | Sie | Infinitive, object first ("Datei öffnen", "Speichern unter…") | "3 Elemente löschen?"; a full passive sentence ("Die Datei kann nicht geöffnet werden.") | „name“ | Byte, Bytes; KB, MB, GB | Strg, Umschalt, Eingabe, Leertaste, Rücktaste, Entf, Einfg, Pos1, Ende, Bild-auf, Bild-ab | Any letter; ä, ö, ü, ß last |
| fr | vous | Infinitive ("Ouvrir", "Enregistrer sous…"); Undo always with its object ("Annuler la copie") | "Supprimer ce fichier ?"; "Impossible de" + infinitive | « name » with no-break spaces | octet, octets; Ko, Mo, Go | Maj, Entrée, Échap, Espace, Retour arrière, Suppr, Inser, Origine, Fin, Pg préc, Pg suiv | A letter without an accent |
| cs | vy, lower case | Infinitive ("Otevřít", "Uložit jako…") | "Smazat 3 položky?"; "nelze" + infinitive | „name“ | bajt, bajty, bajtů; kB, MB, GB | Mezerník | A letter without a diacritic |
| pl | Second person singular, pronoun omitted | Imperative ("Zapisz", "Usuń", "Zmień nazwę") | "Usunąć 3 elementy?"; "Nie można" + infinitive | „name” | bajt, bajty, bajtów; KB, MB, GB | Spacja | A letter without a diacritic |
| sk | vy, lower case | Infinitive on buttons and menus; third person in tooltips; verbal noun in dialog titles | "Odstrániť 3 položky?"; "Nepodarilo sa" + infinitive | „name“ | bajt, bajty, bajtov; kB, MB, GB | Medzerník | A letter without a diacritic |
| uk | ви, lower case, mostly omitted | Infinitive ("Відкрити", "Зберегти як…"); Undo "Скасувати дію" | "Справді видалити файл?"; "Не вдалося" + infinitive | «name» | байт, байти, байтів; КБ, МБ, ГБ | Пробіл | A Cyrillic letter |
| ru | вы, lower case | Infinitive, with the nouns "Отмена" and "Печать"; Undo "Отменить действие" | "Удалить файл?"; "Не удалось" + infinitive | «name» | байт, байта, байт; КБ, МБ, ГБ | Пробел | A Cyrillic letter |
| zh-Hans | 你, rarely needed | A bare verb or verb and object ("打开", "另存为…") | "要删除这 3 个项目吗？"; "无法" + verb | “name” | 字节; KB, MB, GB | 空格 | A Latin capital in parentheses after the text: "文件(_F)" |
| he | Second person plural, or "יש ל…" with the infinitive; never the gendered singular | Verbal noun ("שמירה", "מחיקה"); Undo "ביטול הפעולה" | "האם למחוק 3 פריטים?"; "לא ניתן ל…" | "name" (U+0022) | בייט, בייטים; KB, MB, GB as Latin text | רווח | A Hebrew letter |

- Arrow keys are shown as ↑ ↓ ← → in every language except English; every other key name is the English one
  unless the table lists it (`FORMATTING.md` §11 has the complete tables, with the names a screen reader speaks).
- The words a user types to confirm in the terminal app are in `UI_AND_PLATFORMS.md` §5.6; the English word is
  accepted in every language.
- Plural categories are in §5.1; the forms of a counted noun for each language are in its style guide, row
  "Numbers with words".
- Terms come from the glossary (`GLOSSARY.md` §3); names of the systems' own things, such as the bin, differ by
  system (`GLOSSARY.md` §4).

### 5.4 Fonts

FileCat ships no font and changes no font stack (decision D-L51). What draws each language was measured in EX4;
`UI_AND_PLATFORMS.md` §2.6 has the mechanism and the table of registered fallbacks.

| Languages | Windows 11 | macOS | Linux | Registered by FileCat | When nothing can draw it |
|---|---|---|---|---|---|
| es, pt-BR, de, fr, cs, pl, sk | The first font of every stack; no missing glyph, row heights unchanged [EX4] | The same [EX4, headless; the application's real interface font is part of gate G-EX4-FONTS] | The same (DejaVu, Ubuntu and Cantarell tried) [EX4] | Nothing | Cannot happen with the shipped stacks |
| uk, ru | As above [EX4] | As above | As above | Nothing | Cannot happen with the shipped stacks |
| he | The first font of every stack (Segoe UI, Cascadia Mono) [EX4] | The system's fallback, Lucida Grande in the probe [EX4] | DejaVu Sans on Ubuntu, Noto Sans Hebrew on Fedora with the font package [EX4] | Linux only, in every UI language: Noto Sans Hebrew, DejaVu Sans, Liberation Sans, FreeSans (the first installed) | Minimal Fedora: 18 of 21 sample glyphs missing [EX4]. One notice per profile names the font package; the packages suggest it (`UI_AND_PLATFORMS.md` §8.4) |
| zh-Hans | Without a registered fallback: Yu Gothic UI and Microsoft JhengHei UI, a Japanese and a Traditional Chinese font [EX4]. With it: Microsoft YaHei UI | PingFang SC [EX4] | Without: the Korean variant of Noto Sans CJK on Fedora, Droid Sans Fallback on Ubuntu [EX4]. With: Noto Sans CJK SC | When the UI language, or the language of a Preview offer, is Chinese: Windows Microsoft YaHei UI, Microsoft YaHei, SimSun; macOS PingFang SC, Hiragino Sans GB, STHeiti; Linux Noto Sans CJK SC, Noto Sans SC, Source Han Sans SC, WenQuanYi Micro Hei, Droid Sans Fallback | Minimal Fedora: 11 of 14 sample glyphs missing [EX4]. The same notice and package suggestion. Until the font is there, the language is listed by its English name and is not offered |

In the terminal app the terminal's own font draws everything; FileCat only decides whether the terminal can show
the language (`UI_AND_PLATFORMS.md` §5.5).

### 5.5 Reviewer, state and ship criteria

| Language | Reviewer of record | State in the first localized release | Becomes Reviewed when | Particular to this language |
|---|---|---|---|---|
| es | None yet (question Q1) | Preview | The criteria of §7.5.3: every tier A and every safety-critical message reviewed, the samples of tiers B and C accepted, no validation warning in reviewed entries | One catalog for Spain and Latin America; the reviewer checks it reads naturally in both. Where Apple's Spanish names a macOS thing differently in the two (the Trash: "Papelera" in Spain, "Basurero" in Latin America), the catalog has the Spain form, which Windows and the Linux desktops also use |
| pt-BR | None yet | Preview | As above | Also given to systems set to European Portuguese until a `pt-PT` catalog exists; the release notes say so |
| de | None yet | Preview | As above | Long compounds: the layout report at 640 × 420 is part of its Preview criteria, as for every language |
| fr | None yet | Preview | As above | Spacing before punctuation is normalized by the tool and confirmed by the reviewer |
| cs | None yet | Preview | As above | No fallback to or from Slovak |
| pl | None yet | Preview | As above | Command descriptions and tooltips are sentences in the third person, and the typed confirmation words hold Polish letters ("usuń"), so the English word is shown beside them: the reviewer confirms both conventions (`TRANSLATION_GUIDE.md` §5.6; `UI_AND_PLATFORMS.md` §5.6) |
| sk | None yet | Preview | As above | Reviewed against the list of Czech–Slovak false friends of `TRANSLATION_GUIDE.md` §5.7 |
| uk | None yet | Preview | As above | Reviewed against the list of Russian calques of `TRANSLATION_GUIDE.md` §5.8; never derived from the Russian catalog |
| ru | None yet | Preview | As above | Never derived from the Ukrainian catalog |
| zh-Hans | None yet | Preview | As above, and gate G-EX4-FONTS passed with a reader of Chinese | Never selected by a Traditional Chinese system setting |
| he | None yet | Preview | As above, and the Hebrew-reader checks of `TESTS.md` §8.4 (gate G-RTL-HE) | The desktop window is mirrored; the terminal app shows Hebrew only where it can order it (`UI_AND_PLATFORMS.md` §5.5) |

For every language:

- **Preview** needs no reviewer: complete coverage, no validation error, the second pass for every safety-critical
  message and the required layout and terminal evidence of §7.5.3. Unrun platform gates apply their defaults.
  A language that fails a Preview criterion has
  `"enabled": false` in that release and does not appear in the language list.
- **A Preview language is offered once and never selected by the system's language list** (§4.7.5; question Q2).
- **The installers and the operating-system files** carry a language only when its `FileCat.Setup` and
  `FileCat.System` components are Reviewed (decision D-L41), which is the first thing a reviewer does (about 70 messages and 730 words, `INVENTORY.md` §3).
- The reviewer's handle goes into the language's `reviewers` field and is shown in the About dialog's language
  credits; the release notes list each language with its state (§7.5.4).

## 6. Surface matrix

Every surface on which FileCat shows or speaks text, with where its text comes from, the package that converts it,
its direction rule in a right-to-left language (`RIGHT_TO_LEFT.md` has the detail) and the packages that add its
language features. "Mirrors" means the surface takes the window's right-to-left flow; "LTR" means it keeps
left-to-right arrangement inside a mirrored window.

### 6.1 Desktop application (Windows, Linux, macOS)

| Surface | Text from (component: areas) | Converted by | Direction rule | Features by |
|---|---|---|---|---|
| Main menu, context menus | Core: `CommandTitles`; App: `MainWindow` | L-B2, L-B11 | Mirrors; submenus open to the left; access keys per language | L-C5, L-C7 |
| Toolbar, drive buttons, places | App: `MainWindow`; Core: `Names` | L-B9, L-B11 | Mirrors; icons flip only where marked | L-C3, L-C5 |
| Function-key bar | Core: `CommandKeyBar` | L-B2 | LTR: F1 at the left, as on the keyboard; labels translated | L-C3 |
| Panels: file list (drawn) | Core: `Names`, `Counts`; App: `Controls` | L-B9 | The panels keep their sides; inside a panel the columns mirror, the name column at the right; a name reads in its own direction; sizes, dates and attributes LTR | L-C5 |
| Path line, breadcrumbs | App: `Controls` | L-B9 | LTR, aligned to the right edge; a long path loses middle segments | L-C5 |
| Tabs | App: view models | L-B10 | Mirror: first tab at the right; a tab's name reads in its own direction | L-C5 |
| Command line | App: `MainWindow` | L-B11 | LTR input; in a right-to-left language the placeholder is one first-strong unit at the box's left (`RIGHT_TO_LEFT.md` §2.4) | L-C5 |
| Quick search | App: `Controls` | L-B9 | The row mirrors; the typed text and the text an input method is composing read in their own direction | L-C5, L-C9 |
| Text boxes (location, destination, masks, commands, names) | With their window or dialog | With their window or dialog | By what they hold: paths, masks, patterns, commands, hosts and numbers LTR; names and free text by their first strong character (`RIGHT_TO_LEFT.md` §2.4) | L-C5 |
| Dragging: docking a panel, moving a tab | No text | Nothing to convert | Drop zones and markers where the eye sees them (`RIGHT_TO_LEFT.md` §2.5) | L-C5 |
| Language offer card; restart prompt | App: `Language` | L-C1 (new texts, written as messages from the start) | Mirror with the window; the paragraph and button in the offered language take that language's direction | L-C1 |
| Notifications, status line | App: view model areas; Core | L-B10 | Mirrors; every placeholder isolated | L-C5 |
| Operations view: job rows, progress, issue list | Core: `JobTitles`, `Jobs`; App: `OperationDialogs` | L-B3, L-B5, L-B10, L-B11 | Mirrors; progress bars fill from the right; the speed graph stays LTR (time runs to the right) | L-C3, L-C5 |
| Dialogs: prompts, confirmations, reviews | App: `Dialogs`, `OperationDialogs`, view model areas | L-B10, L-B11 | Mirror; the button row reverses | L-C4, L-C5 |
| Settings and editors | App: `Settings` | L-B11 | Mirror; lists of tokens show messages | L-C1, L-C4 |
| Viewer: text, hex, picture, page view | App: `Viewer` | L-B11 | The window's bars mirror; the content area is LTR and unchanged (file contents are out of scope) | L-C5 |
| Hex editor, compare windows, directory comparison | App: `HexEditor`, `Compare` | L-B11 | As the viewer; a comparison keeps left and right as labelled sides | L-C5 |
| Find window | App: `Find` | L-B11 | Mirrors; the result list as a panel | L-C4, L-C5 |
| Disk usage window | App: `DiskUsage*`; Core: `Analysis` | L-B6, L-B15 | The window mirrors; the charts are LTR; table columns mirror | L-C4, L-C5 |
| Permissions windows | App: `PermissionsUi`; Core: `Permissions`; Platform.Windows: `Permissions` | L-B3, L-B7, L-B11 | Mirror; account names and identifiers LTR | L-C4 |
| Inspector and file-record views | Core: `Inspect`, `Records` | L-B6 | Labels mirror; identifier and hexadecimal values LTR | L-C4 |
| Report windows | App: `Reports`, `ReportText` | L-B9, L-B11 | The UI language's direction for the whole report; values inside lines isolated; a recorded English document is LTR (`RIGHT_TO_LEFT.md` §2.2) | L-C5 |
| Tooltips, rich tips | With their control | With their control (L-B9 to L-B11, L-B15) | Mirror | L-C5 |
| Accessible names, help texts, announcements | With their control | With their control (L-B9 to L-B11, L-B15) | No direction; isolates removed | L-C7 |
| Keyboard reference (Help) | Core: `CommandTitles`, `CommandDescriptions`; `KeyNames` | L-B2 | Mirrors; key names LTR | L-C9 |
| About dialog | App: `MainWindow` | L-B11 | Mirrors; version and paths LTR | L-C1 |
| Start-up refusal alert; "no display" message | App: `Startup` | L-B9 | The alert window mirrors (its application object calls `LocalizedApplication`); its message box gets the right-to-left flags; console text is English for a right-to-left language | L-C5, L-C10 |
| Fluent control texts (date picker, managed file chooser, text box menu) | App: `Fluent` | L-C2 | Avalonia mirrors them | L-C2 |
| macOS application menu | App: `MainWindow`; Avalonia's own items | L-C2 | The system mirrors it; five items stay English (K-2) | L-C2 |
| Native file pickers, shell context menus, authentication prompts | The operating system | Not FileCat's text: nothing to convert | The system's | None; gates G-EX7-MAC and G-EX12-GUI record what macOS shows with the bundle's localizations |
| The item FileCat adds to the Windows shell menu | App: `Services` | L-B9 | The system's menu direction | L-A4 |
| Administrator window (Windows) | As the desktop | As the desktop (L-B9 to L-B11, L-B15) | As the desktop; language from the argument | L-A4 |

### 6.2 Elevated helper and native programs (Windows unless noted)

| Surface | Text from | Converted by | Direction rule | Features by |
|---|---|---|---|---|
| Consent window of the elevated helper (a task dialog) | PrivilegedHost: `Consent`; Platform.Windows: `Elevation` | L-B7 | The task dialog's right-to-left flag is set for a right-to-left language; paths isolated LTR | L-B7 (the flags and the helper's isolation); the language argument: L-A4 |
| Message boxes of the helper's bootstrap and of the administrator launcher | Native: `HelperBootstrap`, `AdminLauncher` | L-B16 | `MB_RTLREADING` and `MB_RIGHT` for a right-to-left language | L-B16 |
| Console messages of the terminal administrator launchers (Windows, Unix) | Native: `TerminalAdminWindows`, `TerminalAdminUnix` | L-B16 | English for a right-to-left language | L-B16 |
| Consent prompt of the Linux permissions broker | System: `Policy` (the sentence); the broker's own lines stay English | L-B16, L-C11 | The agent's | L-C11 (the policy file's translated description and message) |

### 6.3 Terminal application (Windows, Linux, macOS)

| Surface | Text from | Converted by | Direction rule | Features by |
|---|---|---|---|---|
| Panels, status rows, the main screen | Terminal: `Display`, `Session`; Core | L-B12 | No mirroring. Right-to-left text in visual order where the terminal is on the allow-list (`UI_AND_PLATFORMS.md` §5.5); elsewhere English | L-C8 |
| Function-key row and hint rows | Terminal: every area (role `hint`); Core: `CommandKeyBar` | L-B12 to L-B14 | Item order as in English (keys first); the Escape item is always kept | L-C8, L-C9 |
| Pages: delete, archives, compare, search, viewers | Terminal: `Operations`, `Archives`, `Viewers`, `Lists` | L-B13 | As the main screen | L-C8 |
| Pages: Registry, devices, servers, recovery, disk usage, permissions | Terminal: `Registry`, `Mtp`, `Remote`, `Recovery`, `DiskUsage`, `Permissions` | L-B14 | As the main screen | L-C8 |
| Help tables, keyboard help | Terminal: role `help`; `KeyNames` | L-B12 | Key column LTR | L-C9 |
| Typed confirmation words | Terminal: role `typedWord` | L-B12 | The word reads in its own direction; the English word is accepted too | L-C9 |
| Text before the screen: `--help`, usage, refusals | Terminal: `Entry` | L-B12 | English for a right-to-left language and for a locale that is not UTF-8 | L-C10 |
| Elevated read-only session | As the terminal | As the terminal (L-B12 to L-B14) | As the terminal; language from the argument only | L-A4 |

### 6.4 Operating-system integration and output

| Surface | Platform | Text from | Converted by | Direction rule | Features by |
|---|---|---|---|---|---|
| Installer pages, tasks, messages, the uninstaller | Windows | Setup: `Desktop`, `Terminal`, `Common`; Inno Setup's own language files | L-B16 | Inno Setup's right-to-left layout for Hebrew | L-C11 |
| Start menu and desktop shortcuts | Windows | Setup | L-B16 | The shell's | L-C11 |
| winget manifests | Windows | System: `Winget` | L-B16 (the default manifest's texts, generated in English) | None | L-C11 (the locale manifests) |
| Desktop entry | Linux | System: `DesktopEntry` | L-B16 | The desktop's | L-C11 |
| AppStream metainfo | Linux | System: `AppStream` | L-B16 | The software center's | L-C11 |
| Bundle names, `InfoPlist.strings` | macOS | None: the three strings are copied, not messages (`UI_AND_PLATFORMS.md` §9.1) | No conversion | The system's | L-C11 (the `.lproj` folders) |
| Reports and exports saved to files | all | The report's component | With its component (L-B3, L-B6, L-B8, L-B15) | Plain text: logical order, isolates removed; HTML: `dir="rtl"` on the root, and each isolated value in a `<bdi>` element (`TextSegments.ToHtml`, §4.12.4) | L-B5, L-B6 |
| Logs, journals, diagnostics archive, machine-readable output | all | English by rule (§4.15) | Not converted; L-B5 gives the stored forms, L-B1 the tokens | LTR | None |
| Website, documents, man pages, store listings | all | Stage W | L-W1 to L-W4 | Per page | L-W1 to L-W4 |

## 7. Work packages

### 7.1 Conventions for every package

**Branches and commits.**

- Work happens on a branch `l10n/<merge request ID>-<short name>` cut from `main` (§7.4 names the merge requests).
  Never on `main`, never on a `release/*` or `fix/*` branch, and never in another session's worktree.
- Other sessions commit to the same checkout. Stage files by path (`git add <path> …`); never `git add -A` or
  `git commit -a`. Leave every change you did not make alone, also when it looks like a leftover.
- One commit per package or per part of a package, with the package ID first in the subject
  ("L-B3a: convert Core/Jobs to catalog messages"). Generated files (`*.g.cs`, translation files after `sync`, the
  ratchet record) are in the same commit as the change that made them.
- Nothing is pushed, merged or published without the owner's recorded OK for that action. A push to `main` starts a
  pipeline; a merge request runs the full CI matrix only when it carries the label the repository's CI generator
  defines for that; follow `docs/BUILDING.md` and the CI files, and ask when they do not answer.
- A conversion branch lives at most two working days (decision D-L27), counted from its first commit that
  converts a file to its merge. A merge request that cannot be finished in that time is divided at a package
  boundary, and the finished packages are merged first. Before its merge request is opened, `main`
  is merged in, conflicts are resolved by the rule of `CONVERSION_RULES.md` §8.3, and `filecat-l10n rewrite --changed`,
  `generate`, `sync` and `ratchet --update` are run again.

**Machines and processes.**

- Everything runs unelevated. App tests and every program that shows a window run at medium integrity; from an
  elevated shell they are started through the repository's `eng/validation/Enter-MediumIntegrityTestProcess.ps1`.
  A step that needs elevation is a gate of `TESTS.md` §12, not something to run.
- GUI tests and screenshot runs are headless or use the repository's screenshot tooling with a throwaway profile
  (`--data <temporary folder>`). Never touch the owner's interactive sessions, settings or language lists; set a
  language per process only (`--ui-language`, `FILECAT_UI_LANGUAGE`, `LANG`, `LANGUAGE`, `LC_*`).
- Stop only processes you started, by their process ID. Never stop a process by name.
- Do not edit or build in a worktree while a whole-solution test run uses it.
- Test machines are named by role in `TESTS.md` §12. Machines that are CI runners are checked for a running job
  before any use and are never paused, reconfigured or loaded. Fonts, language packs and keyboard layouts are
  installed only in a checkpointed virtual machine that is not a runner, or in a throwaway container.

**Commands.** In the package tables:

| Short form | Command |
|---|---|
| `BUILD` | `dotnet build FileCat.slnx -c Release -p:RestoreLockedMode=true -p:FileCatTestLanguages=true` (the property exists from L-A2 on; without it a build is the release form, with no test language) |
| `TOOL <verb> …` | `dotnet run --project eng/localization/tool -c Release -- <verb> …` |
| `TEST <project> <name>` | `dotnet test tests/<project> -c Release --no-build --filter "FullyQualifiedName~<name>&Gate!=release"` |
| `L10N-TESTS` | `dotnet test tests/FileCat.Localization.Tests -c Release --no-build --filter "Gate!=release"` |
| `CHECKS` | `TOOL generate --check`, `TOOL sync --check`, `TOOL validate`, `TOOL docs --check`, `TOOL check --counts artifacts/l10n/counts.json`, `TOOL ratchet --counts artifacts/l10n/counts.json`. In Stage A the short form means the steps whose verbs exist: none in L-A6; `validate` in L-A1; `generate --check` and `validate` from L-A2; with `check` and `ratchet` from L-A7; all six from L-A8 |
| `SHOTS <language> <out>` | After `BUILD`, `dotnet run --project tests/FileCat.Screenshots -c Release --no-build -- --ui-language <language> <out> sweep sample: Classic --size 1280x720 --layout-report <out>/layout.json`. Additional sweep options follow the defaults. The sweep writes the pictures, `texts.tsv` and the report of `TESTS.md` §5.1. |
| `FRAMES <language> <out>` | `dotnet test tests/FileCat.Terminal.Tests -c Release --no-build --filter "FullyQualifiedName~TerminalScenarioCapture" -e FILECAT_FRAMES_LANGUAGE=<language> -e FILECAT_FRAMES_OUT=<out>`: the cell grids and the list of texts of every terminal scenario at 60 × 18, 80 × 24, 120 × 40 and 200 × 60 (the harness is added by L-A9) |
| `STARTUP` | `eng/validation/Measure-Startup.ps1 -A <published merge base> -B <published head> -Pairs 40` (§4.13); the merge base is published from a temporary `git worktree`, which is removed afterwards. For MR-A1 the reference is the commit of L-A6 on the branch |

A whole-solution run (`dotnet test FileCat.slnx -c Release --no-build --filter "Gate!=release"` after `BUILD`, App tests unelevated) is made once per merge request,
after its last package, and its totals (passed, skipped, failed, by project) are recorded. The two drafting
merge request MR-D2 (and MR-D3 only if used) is the exception. It changes language data and receipts. `L10N-TESTS` with
`CHECKS` is their run. A skipped test is not
evidence: each skip is reconciled against the platform it needs. `STARTUP` is run once per merge request of
Stages A to C, after its last package, on the reference machine; its median paired difference goes into that
package's receipt and into the running sum of the ledger row for decision D-L68.

**Evidence and the ledger.** The first package, L-A6, creates `docs/validation/localization/IMPLEMENTATION_STATUS.md`
with the rows of §8. Each package writes its receipt to `docs/validation/localization/<package ID>.md`:
the commit, the commands run with their exit codes, the counts the package's exit names, the list of changed
English texts and added markers where the package has them, and what was not run with the reason. It then sets its
rows in `docs/validation/localization/IMPLEMENTATION_STATUS.md` (§8). Evidence that passed is kept when later work
does not touch what it covers; a later change to a covered file sets the row back to Planned.

**What an English user will notice goes into the release notes at once.** A package that changes what an
English user sees (a listed English change, a changed default, a removed switch) adds its sentence to
`docs/release/UNRELEASED.md` under the heading "Changed" in its own merge request; §7.5.4 has the sentences
and names the package of each.

**Definition of done for every package.** Its checklist is complete; `BUILD` succeeds without new warnings;
`CHECKS` pass; its named tests pass; its receipt and ledger rows are written; the stop conditions did not occur.

**Stop conditions for every package** (stop, record what was found, and ask the owner):

- A design question that this plan does not answer, or a gate whose result contradicts a default of the plan. The
  implementer does not choose another design and does not weaken a check.
- A test outside the package's surface fails and the cause is not a text change listed under
  `CONVERSION_RULES.md` §6.
- A change would touch a `release/*` or `fix/*` branch, a published artifact, the website, a store listing or a
  package channel.
- The merge request's own start-up difference (`STARTUP`) is more than 10 ms: one merge request must not use
  that much of the mechanism's 25 ms. The sum over the merge requests is judged at the release gate (§4.13), not
  by a package.

**Answers of the second dry run.** Read the package's rows (`Q-<package>-…`) and the cross-package rows
(`Q-X-…`) under its stage heading in §9.2.2. The stage heading qualifies the cross-package IDs. The rows bind.
An unresolved conflict after this review is a stop under §7.1. Consult the review report and reconcile the
conflict in the affected package and its contract before editing code.

### 7.2 Packages and dependencies

| ID | Package | Depends on | Size |
|---|---|---|---|
| L-A6 | Start-up and size measurement | none (done first) | small |
| L-A1 | Catalog format, repository layout, tool skeleton | none | medium |
| L-A2 | Runtime, compiler, generator, build integration | L-A1, L-A6 | large |
| L-A3 | Formatting engine, direction, `LocalizedText`, `Fault` | L-A2 | large |
| L-A4 | Language choice and entry points | L-A3 | medium |
| L-A5 | Old translation hook becomes a desktop setting; tests pinned to English | L-A4 | small |
| L-A7 | Analyzer, rewriter, ratchet, CI job | L-A2 | large |
| L-A8 | Translation-file tooling and test languages | L-A3, L-A7 | large |
| L-A9 | Measuring tools: the screenshot sweep and the terminal scenario harness | L-A4, L-A8 | medium |
| L-B1 | Typed replacements; stored and displayed forms | Stage A; the last 1.2.0 fix branch merged into `main` | large (three parts) |
| L-B2 | Core: commands and the small folders | L-B1 | 1,980 texts |
| L-B3 | Core: jobs, file system, permissions, edit sessions | L-B1 | 2,491 |
| L-B4 | Archives: `Core/Archives`, CAB, `FileCat.Archives`, `FileCat.Application` | L-B1 | 2,199 |
| L-B5 | Stored text: journals, records, caches, reports (§4.12) | L-B3 | medium |
| L-B6 | Core: disk usage analysis, file records, inspectors | L-B1 | 3,146 |
| L-B7 | `FileCat.Platform.Windows`, the elevated helper, the shell picture helper | L-B3 | 3,067 |
| L-B8 | `FileCat.Remote`, `FileCat.Recovery` | L-B1 | 626 |
| L-B9 | Desktop: services, controls, start-up | L-B2 to L-B8 | 1,099 |
| L-B10 | Desktop: view models | L-B9 | 2,728 |
| L-B11 | Desktop: windows and dialogs except Disk usage, AXAML | L-B9 | 2,950, and 134 AXAML attribute texts |
| L-B12 | Terminal: main screen, entry, infrastructure, hint rows and typed confirmations | L-B2 to L-B8 | 1,614 |
| L-B13 | Terminal: archives, operations, viewers, lists | L-B12 | 1,296 |
| L-B14 | Terminal: Registry, devices, servers, recovery, disk usage, permissions | L-B12 | 1,505 |
| L-B15 | Desktop: Disk usage (windows, view models, chart, services) | L-B9 | 2,545 |
| L-B16 | Native programs, installers, operating-system files; Stage B close-out | L-B1; the close-out after every other L-B package | 160 |
| L-C1 | Language setting, Preview offer, restart | Stage A; L-B9, L-B12 | medium |
| L-C2 | Texts FileCat does not own: Fluent, the macOS menu, Terminal.Gui | L-B9 | small |
| L-C3 | Desktop layout: main window, key bar, menus, panels | L-B9 to L-B11, L-B15; L-C9 (the menu item theme) | medium |
| L-C4 | Desktop layout: dialogs and tool windows | L-C3 | large (fixtures in [DIALOG_COVERAGE.md](localization/DIALOG_COVERAGE.md)) |
| L-C5 | Right to left on the desktop | L-C2, L-C3, L-C4, L-C7 | large |
| L-C6 | Fonts | L-A4; L-C1, L-C2 | small |
| L-C7 | Command search, sorting, access keys, accessible names | L-B2, L-B9; L-C2 | medium |
| L-C8 | Terminal: widths, undisplayable languages, Hebrew | L-B12 to L-B14; L-C1 | medium |
| L-C9 | Keyboard: key names, layout twins, the changed default shortcut | L-B1, L-B9 to L-B12, L-C2 | medium |
| L-C10 | Console text before the screen | L-B12 | small |
| L-C11 | Platform integration: installers, Linux files, macOS bundle, winget | L-B16 | medium |
| L-C12 | Next-language proof | L-B16 (the Stage B close-out); L-C1 to L-C11 | small |
| L-D1 | Glossary and style guides in the repository | L-A8, Stage B, L-C9 | small |
| L-D2 | Drafts: tier A and safety-critical messages, eleven languages | Stage B, L-D1 | large |
| L-D3 | Drafts: tiers B and C, eleven languages | L-D2; L-C3, L-C4 and L-C8 for its layout and terminal runs (for Hebrew also L-C5) | very large (one part per language and component group) |
| L-D4 | First reviewed language | L-D3 for that language; L-C3, L-C4 and L-C8 (for Hebrew also L-C5); a reviewer | depends on the reviewer |
| L-D5 | Contribution rules | L-D1 | small |
| L-D6 | Release documents; languages enabled | L-C1 to L-C12, L-D3 | small |
| L-W1 to L-W4 | Stage W (§7.6) | Blocked: a Reviewed language (L-D4), the owner's scheduling, the stage's own planning step | not sized |

The number is the count of literals that EX1 classed as UI text or exception message in the package's files; the
short strings that EX1 could not classify come on top (`CONVERSION_RULES.md` §8.4 gives both numbers for every
part, recounted for the parts as they are now).

### 7.3 The packages

Every package is bound by §7.1: its branch and commit rules, the merge-request and CI rules, unelevated work, the
test-machine rules and the process-cleanup rule. The tables below do not repeat them.

**Reading for one package.** Start with §7.1, the package's §7.2 row and §7.3 checklist, its merge-request row
in §7.4, and its matching rows in §§8, 9.2.2 and 9.5. Read the sections below that apply to the package and
the decision and gate rows they cite. Open a cross-reference when its contract is used. Read an experiment
where its result is a package input, a fixture or a stop condition. Consult the EX14 annex for the wording or
review issue at hand.

| Package | Main plan sections | Appendix sections |
|---|---|---|
| L-A6 | §§4.13, 7.5.5 | TESTS §§1, 13–14. EXPERIMENTS EX3 and EX3b. |
| L-A1 | §§4.14, 4.16.4, 7.5.7 | CATALOG_FORMAT §§1–7.2, 8 (source rules). CONVERSION_RULES §§8.1–8.2, 8.6 (`parts.json`). GLOSSARY §§1–2. TESTS §§1, 4.1. SOURCES §2 (CLDR terms). |
| L-A2 | §§4.1–4.2, 4.4, 4.6, 4.13–4.14, 4.16.1, 4.16.4 | CATALOG_FORMAT §§2–5, 7–8, 10. CONVERSION_RULES §§8.1–8.2, 8.6 (`parts.json`). FORMATTING §§2.4, 11.5, 12. TESTS §§1, 3.1, 4.1, 14. EXPERIMENTS EX3b. |
| L-A3 | §§4.2–4.6, 4.12.1, 4.13, 4.16.1, 4.16.3 | CATALOG_FORMAT §§5, 10. FORMATTING §§1–16 by placeholder type. RIGHT_TO_LEFT §§5.1–5.4. CONVERSION_RULES §8.6 (`parts.json`). TESTS §§1, 3.1–3.2, 6, 8.2, 13. |
| L-A4 | §§4.4, 4.7.1–4.7.6, 4.9–4.11, 4.13, 4.16.1–4.16.2, 5.2 | CATALOG_FORMAT §§7, 10.1. FORMATTING §§1, 11.1. UI_AND_PLATFORMS §§1.2, 5.5. TESTS §§1–2, 3.3, 11–12. EXPERIMENTS EX2 and EX10. |
| L-A5 | §§2.2, 4.14, 4.16.3, 7.5.4, 7.5.7, 9.2.1 Q5 | TESTS §§1–2, 14. |
| L-A7 | §§4.14, 4.15, 4.16.3 | CONVERSION_RULES §§1–3, 5.2, 8–10. INVENTORY §§1–2, 4, 6, 10. TESTS §§1, 4.3, 14. |
| L-A8 | §§4.13–4.14, 4.16.4, 7.5.5–7.5.6 | CATALOG_FORMAT §§5–11. CONVERSION_RULES §§8.1–8.2, 8.6. FORMATTING §§10–12. GLOSSARY §§1–2. TRANSLATION_GUIDE §§6–10.1. TESTS §§2, 4.2, 7, 13–14. |
| L-A9 | §§6.1, 6.3, 7.3 Stage B common checklist | TESTS §§1–2, 5.1, 9–10, 14. UI_AND_PLATFORMS §§2.1–2.4, 5.10. EXPERIMENTS EX9. |
| L-B1 | §§4.8, 4.12, 4.16.3 | CONVERSION_RULES §§5, 9.2, 9.4. INVENTORY §§6–7. FORMATTING §§11, 13. TESTS §§1, 4.5–4.6, 6. |
| L-B2 through L-B15, every part | §§4.2–4.6, 4.12.2–4.12.4, 4.15, 6 (own rows), 7.3 Stage B common checklist | INVENTORY §§2–7 (own files and surfaces). CATALOG_FORMAT §§2–5, 8. CONVERSION_RULES §§1–7, 8.3–8.6, 9–10 (own rules and part rows). FORMATTING §§2–14 for the affected placeholders. TESTS §4.6 and either §5.1 or §9 for the captures the part runs. |
| L-B2 | §§4.5, 4.16.3 | CONVERSION_RULES §§2, 8.4 (commands). FORMATTING §11. |
| L-B3 | §§4.3, 4.8, 4.12.3 | FORMATTING §13. TESTS §6. |
| L-B4 | §§4.12.3, 4.14 (archive-writing project and docs) | CONVERSION_RULES §§3.10, 8.5–8.6 (docs). TESTS §§4.6, 6. |
| L-B5 | §§4.3, 4.11–4.12 | INVENTORY §7. TESTS §6. |
| L-B6 | §§4.12.3–4.12.4, 4.16.3 | FORMATTING §§9, 14. TESTS §§4.6, 6. |
| L-B7 | §§4.8–4.10, 4.12.3 | UI_AND_PLATFORMS §§1.5, 5.7. TESTS §11. |
| L-B8 | §§4.8, 4.12.3 | FORMATTING §13. TESTS §§4.6, 6. |
| L-B9 | §§4.5, 4.7, 4.11, 4.16.3 | CONVERSION_RULES §§5.1, 8.4. TESTS §§4.6, 5.1. |
| L-B10 | §§4.12.3, 6.1 | UI_AND_PLATFORMS §§3–4. TESTS §§4.6, 5.1. |
| L-B11 | §§4.2, 6.1 | CONVERSION_RULES §3.13. TESTS §§4.6, 5.1. EXPERIMENTS EX16. |
| L-B12 | §§4.2–4.5, 4.16.2–4.16.3 | CATALOG_FORMAT §§5.5–5.6. CONVERSION_RULES §§3.15, 5.1 (T-32, T-37, T-43). UI_AND_PLATFORMS §§5.1–5.3, 5.6–5.7. TESTS §§4.6, 9. |
| L-B13 | §§4.8, 6.3 | UI_AND_PLATFORMS §§5.2, 5.6. TESTS §§4.6, 9. |
| L-B14 | §§4.7.6, 4.16.2, 6.3 | FORMATTING §§1–2.3. UI_AND_PLATFORMS §5. TESTS §§4.6, 9. |
| L-B15 | §§4.12.3–4.12.4, 6.1 | UI_AND_PLATFORMS §§2.3–2.4. TESTS §§4.6, 5.1, 6. |
| L-B16 | §§4.8–4.11, 4.14–4.16, 7.5.5, 7.5.7 | INVENTORY §§5, 7.3. CONVERSION_RULES §§3.18, 8.2, 8.4, 8.6, 9.5–10. UI_AND_PLATFORMS §§7–9 (English generation). TESTS §§4.4, 5.1, 9, 11.3, 13–14. |
| L-C1 | §§4.7, 4.9, 5, 7.5.4, 7.5.7 | CATALOG_FORMAT §§7, 10.1. UI_AND_PLATFORMS §§1, 5.9. TESTS §§3.3, 5.1–5.2, 9. |
| L-C2 | §§4.8, 4.16.3 | RIGHT_TO_LEFT §2.1. UI_AND_PLATFORMS §4.3. TESTS §§5.2, 9, 12. EXPERIMENTS EX7. |
| L-C3 | §§6.1, 7.5.4 | UI_AND_PLATFORMS §§2.1–2.4, 3.3. RIGHT_TO_LEFT §§2.1–2.3. TESTS §§5.1, 12. EXPERIMENTS EX9-D. |
| L-C4 | §§6.1, 7.5.4 | DIALOG_COVERAGE §§1–6. UI_AND_PLATFORMS §§2.1–2.4. RIGHT_TO_LEFT §§2.2, 2.4. TESTS §§5.1, 12. EXPERIMENTS EX9-D. |
| L-C5 | §§4.5, 6.1–6.2 | RIGHT_TO_LEFT §§1–6. FORMATTING §9. UI_AND_PLATFORMS §§1.5, 2.2–2.4. TESTS §§5.1, 8, 12. EXPERIMENTS EX15. |
| L-C6 | §§4.7.4, 5.4, 7.5.4 | UI_AND_PLATFORMS §§1.2–1.3, 2.6, 8.4. TESTS §§5.2, 12–13. EXPERIMENTS EX4. |
| L-C7 | §§4.5, 4.12.4, 4.16.3, 6.1 | CATALOG_FORMAT §§5.6, 10. RIGHT_TO_LEFT §§5–6. UI_AND_PLATFORMS §§3–4, 6. TESTS §§5.1–5.2, 8.2, 10, 12. |
| L-C8 | §§4.5, 4.7.6, 6.3, 9.1 (K-8 to K-10) | RIGHT_TO_LEFT §7. UI_AND_PLATFORMS §§5.1–5.2, 5.5, 5.8–5.10. FORMATTING §§2.3, 9, 11. TESTS §§8–9, 12. EXPERIMENTS EX5 and EX9-T. |
| L-C9 | §§3.6 (D-L53, D-L57), 4.16.3, 7.5.4 | FORMATTING §11. UI_AND_PLATFORMS §§3.3–3.4, 5.4. TESTS §§3.2, 5.1–5.2, 9, 12. EXPERIMENTS EX6. |
| L-C10 | §§4.7.6, 4.10, 6.3 | UI_AND_PLATFORMS §5.7. CONVERSION_RULES §9.2 (A-18). TESTS §§1, 9, 12. |
| L-C11 | §§4.10, 4.14, 6.4, 7.5.5–7.5.6 | CATALOG_FORMAT §7.1. CONVERSION_RULES §§3.18, 8.2. UI_AND_PLATFORMS §§7–9. TESTS §§4.4, 11.3, 12–14. EXPERIMENTS EX11–EX13. |
| L-C12 | §§3.1 (O-2), 5, 7.5.5 | CATALOG_FORMAT §§7, 11. TRANSLATION_GUIDE §10. TESTS §§5, 7, 9. UI_AND_PLATFORMS §§7–9 for generated outputs. |
| L-D1 | §§5, 7.5.5 | GLOSSARY §§1–4. CATALOG_FORMAT §7.5. FORMATTING §11. TRANSLATION_GUIDE §§5–7.3. UI_AND_PLATFORMS §7.2. TESTS §7. SOURCES §§2–3, 7. |
| L-D2 | §§1.3, 5, 7.5.3, 9.2.1 | CATALOG_FORMAT §§5–8. CONVERSION_RULES §8.6 (batch and second-pass files). TRANSLATION_GUIDE §§5 (target language), 6–7. GLOSSARY §§1–4. FORMATTING §§2–14 for the batch. TESTS §7. EXPERIMENTS EX14 through its results and estimates. |
| L-D3 | §§1.3, 5, 7.5.3 | L-D2 reading for the target language and group. TESTS §§5.1, 7, 9, 14. UI_AND_PLATFORMS §§2, 5.10. |
| L-D4 | §§1.3, 5.5, 7.5.2–7.5.5, 9.2.1 | CATALOG_FORMAT §§6.3–6.5, 7.1, 8. TRANSLATION_GUIDE §§5 (target language), 6, 8–9. TESTS §§7–8, 12. |
| L-D5 | §§3.8 (D-L69), 7.5.7 | TRANSLATION_GUIDE §9. TESTS §7. SOURCES §8. |
| L-D6 | §§1.3, 4.13, 7.5, 9.1, 9.3 | CATALOG_FORMAT §§6.3–6.5, 7.4, 8. TRANSLATION_GUIDE §§7–9.5. TESTS §§7–8, 12–14. UI_AND_PLATFORMS §§7–9 for release packages. |
| L-W1, L-W2, L-W3, L-W4 | §§3.8 (D-L67), 7.6, 9.5 | TRANSLATION_GUIDE §§5 (target language), 8–9. SOURCES §§7–8. The separate Stage W planning step supplies the work instructions. |

#### Stage A: infrastructure

**L-A6 Start-up and size measurement**

| | |
|---|---|
| Goal | The harness of §4.13 exists before the runtime does, so that "before" and "after" are measured the same way |
| Changes | `StartupOptions`: `BenchmarkStartup` (`--benchmark-startup`; the existing `--benchmark-out <file>` names its file). `NativeBenchmark`: `StartupStamps`, `RunStartup`, `StartupJson`, and the three places that write a stamp (§4.13 gives the members and the file's format; `locStartMs` is `null` until L-A4). `eng/validation/Measure-Startup.ps1` (§4.13 gives its parameters, what it starts, its output and its exit codes, and its mode `-StartCheck`). `eng/validation/Compare-PackageSize.ps1 -A <file> -B <file> -BudgetMB <n>` follows §7.5.5, including the zero-difference fixture and exit codes. `docs/validation/localization/IMPLEMENTATION_STATUS.md` with the rows of §8, all Planned |
| Tests | App.Tests `StartupBenchmarkOptionTests` (`TESTS.md` §13: the option parses; it implies a new instance and a reset layout, as `--benchmark` does; the JSON holds every member) |
| Commands | `BUILD` (here still without the test-language property's effect); `TEST FileCat.App.Tests StartupBenchmarkOption`; `eng/publish.ps1` for the workstation's runtime; `Measure-Startup.ps1 -A <published folder> -Pairs 40`, twice. Compare one produced package file to itself with `Compare-PackageSize.ps1 -A <file> -B <same file> -BudgetMB 9`. |
| Evidence | This package's commit ID (the reference commit of §4.13: the last one whose texts are literals); the medians and 90th percentiles of `firstFrameMs` and of `privateBytes` on the reference machine; the median paired difference of the build against itself, for both runs |
| Done | Both runs of the build against itself report a median paired difference of `firstFrameMs` below 3 ms in absolute value |
| Stop | The two runs do not reach that, also not with `-Pairs 80` on the idle workstation: the owner names another reference machine (§4.13) |

**L-A1 Catalog format, repository layout, tool skeleton**

| | |
|---|---|
| Goal | The files of `CATALOG_FORMAT.md` exist and are validated; the tool builds on all three systems |
| Changes | `.gitattributes` (§4.16.4). `lang` in the build-input lists of the seven packaging scripts (§4.14; `eng` is in every list already [code], so `eng/localization` needs no entry). `eng/localization/tool/` with the verb dispatcher (`ToolMain.Run`), `--version`, the source-catalog reader and `validate` for the rules that `CATALOG_FORMAT.md` §8 gives to this package (the source half of V-01, V-02, V-05 to V-09, V-17, V-18, V-20, and the rules of the registration list). `eng/localization/messages.schema.json`. `eng/localization/cldr/plurals.json`, `licenses/cldr/` and the row in `THIRD-PARTY-NOTICES.md` (§4.14, §4.16.4). `lang/languages.json` with the entry `en` (`CATALOG_FORMAT.md` §7). `lang/glossary.json` with the empty version-1 object in `GLOSSARY.md` §1. `eng/localization/parts.json` with the initial fields of `CONVERSION_RULES.md` §8.6. `LanguageTag.cs` in `FileCat.Core/Localization` linked into the tool (§4.16.1). `tests/FileCat.Localization.Tests` (same test framework and package versions as `tests/FileCat.Core.Tests`; `TESTS.md` §1 says how it references the tool); both projects in `FileCat.slnx`, each with its `packages.lock.json`. In `docs/design/FILECAT_PRODUCT_ARCHITECTURE_AND_IMPLEMENTATION_PLAN.md`: the new decision-log entry D-61 and the new status of D-25 (§7.5.7) |
| Tests | `SourceSchemaTests`, `ValidatorTests` (the methods of this package's rules, named `V01_…` to `V20_…`), `ToolDataTests`, with fixtures under `tests/FileCat.Localization.Tests/Fixtures/` |
| Commands | `BUILD`; `L10N-TESTS`; `TOOL validate` |
| Evidence | Test totals; the tool's `--version` output on the workstation. That the tool runs on Linux and macOS is shown by the first pipeline of MR-A1, whose builds run `compile` on all three systems (L-A2) |

**L-A2 Runtime, compiler, generator, build integration**

| | |
|---|---|
| Goal | A message declared in a source catalog can be called from C#, in English |
| Changes | `src/FileCat.Core/Localization/`: the types that §4.16.1 gives to this package (`Loc` with `Text`, `Format`, `Language`, `Host`, `TestHost`, `PendingDiagnostics`, `FlushDiagnostics` and the test scopes in §4.16.1; `UiLanguage`, `RegistryFormat`, `LanguageRegistry`, `MessageTable` with the slot layout and the descriptors of §4.2, `CatalogFormat`, `CatalogReader`, `MessageFormatter` for text, `name`, `count` and `enum` values, `PluralRules`, `MessageArg`, `HostSystem`, `OneOrMany`, `Attributes`), with the test seams of §4.4. Tool: `compile` (English, the registry resource of `CATALOG_FORMAT.md` §10.1, `MessageIndex.g.cs` into the intermediate folder, the comparison of the checked-in accessor files, rule V-19), `generate`, the checks of `lang/keynames.json`; the tool links its shared sources from Core (§4.14) and references no product project. `lang/keynames.json` with the table `en` (`FORMATTING.md` §11.5). `eng/localization/FileCat.Localization.targets` (targets 1 to 3; target 4 comes with L-A7); `Directory.Build.props` and `.targets`; `FileCatComponent` in all twelve component projects (§4.16.4: a component without an area file gets an empty catalog and its `…Catalog` class), and `InternalsVisibleTo` for the new test project in `FileCat.Core.csproj`. The area `Localization` of `FileCat.Core` (empty in the committed tree). The build probe of `TESTS.md` §3.1 verifies one accessor backed by an actual embedded resource in a scratch copy. The CLDR notice staging and receipt of §7.5.5. CI: the job `localization` with its first steps (the solution build, `generate --check`, `validate`, the test project), without a `full` condition; the three test projects in the jobs of §4.14 ("Test partitions change"); `.gitlab-ci.yml` and `eng/ci/gitlab/workflows.json` regenerated |
| Tests | `CatalogReaderTests` (accepts a valid catalog; rejects wrong magic, version, shape hash, counts, descending or out-of-range offsets, a truncated file; never throws), `RegistryReaderTests` (the checks and limits of `CATALOG_FORMAT.md` §10.1; a damaged registry gives English alone and one diagnostic line), `MessageTableTests` (lazy opening; caching returns the same instance), `LocFallbackTests` (missing language catalog gives English; missing English catalog gives the fixed text; no result ever equals a message ID), `ToolLinkedSourcesTests` (the tool's project references no project under `src/`; the linked files compile alone), `PluralOperandsTests`, `PluralRuleTests` (all six categories: the sample numbers of CLDR 49 for the eleven languages, English, Welsh and Arabic, integers and fractions), `CompilerTests` (same input gives the same bytes; the slot formula; placeholder markers; the English catalog of a fixture; a stale accessor file fails; the index of a component is equal for registries with different plural categories), `GeneratorTests` (signatures by `args`; property against method; `Text` accessors; `fit` accessors; the file of §4.2; the `--check` mode), `CatalogCommandIdsTests`, `ToolDataTests` for the key-name file. `TESTS.md` §3.1 has every method, and §1 there the fixtures |
| Commands | `BUILD` from a clean tree (this proves that the build order has no cycle), then `BUILD` again (the second build must not run the compile step). Run the output-deletion, input-deletion and flavor-switch checks and the publish qualification of `TESTS.md` §3.1; `dotnet build tests/FileCat.App.Tests -c Release -p:RestoreLockedMode=true` from a clean tree (several CI jobs build one test project, not the solution); `L10N-TESTS`; `CHECKS` (the steps of this stage, §7.1); `dotnet test tests/FileCat.Terminal.Tests -c Release --no-build` and the same for `tests/FileCat.Application.Tests`, on Windows, Linux and macOS, before the CI steps are added |
| Evidence | The manifest resource names of `FileCat.Core.dll`, the embedded-accessor probe and the restore/build/publish logs specified in `TESTS.md` §3.1. The SHA-256 of the assembly after two clean builds (equal); the totals of the two existing test projects on each system (passed, skipped, failed), which are their first CI numbers; the measured minutes that the three projects add to each job, written into `TESTS.md` §14 |
| Stop | (1) The tool cannot be built as a referenced project inside a runtime-specific publish. Then the targets build it with an `MSBuild` task instead (`Projects` = the tool's project, `Properties="Configuration=Release"`, with the complete property-removal list from §4.14. Restore and build the portable tool in separate MSBuild calls with those same properties) in a target `FileCatBuildLocalizationTool` that `FileCatCompileCatalogs` depends on; record which form is in use. Neither form is a cycle, because the tool references no product project; if neither works, stop. (2) An existing test of `tests/FileCat.Terminal.Tests` or `tests/FileCat.Application.Tests` fails on a CI system for a reason that is not this work (these projects have never run in CI). Reproduce it on the baseline and the package head with the same OS, RID, architecture and runner conditions. Record the exact fully qualified name, failure and results in the receipt. Keep the existing failure visible in the ledger. Only after the owner accepts an exact temporary exception may the affected lane exclude it with `FullyQualifiedName!=<complete escaped name>`, combined with the lane's other filters. A new failure, or one affecting a localization requirement, stops the package. |

**L-A3 Formatting engine, direction, `LocalizedText`, `Fault`**

| | |
|---|---|
| Goal | Every placeholder type formats as `FORMATTING.md` says; text can be stored, logged and thrown |
| Changes | The types that §4.16.1 gives to this package: `Fmt` (all files; `FORMATTING.md` §15 has every member), `Scripts`, `RegionalFormat`, `KeyNames` over the table of `lang/keynames.json`, `TextDirection`, `PathValue` and `PathSyntax`, the culture-output filter of `FORMATTING.md` §2.1, and isolation in `MessageFormatter` behind `Loc.IsolationEnabled` (off until L-C7 sets it for the desktop; §4.5), the spacing of a language with `hanSpacing` (`FORMATTING.md` §10), `TextSegments`, `LocalizedText` with equality, value texts, `ToSegments`, `Loc.Defer` and the stored form, `Fault` with `EnglishDetails`, `AccessKeys`, and in `Loc`: `Regional`, `IsRightToLeft`, `IsolationEnabled`, `CommandKeys`, `EnglishScope`, `LanguageScope`, `UseForTest`, `AddCatalogsForTest`. The hand-written catalogs `src/FileCat.Core/Messages/Units.messages.json` and `Lists.messages.json` with their accessor files (`FORMATTING.md` §16 has every entry). `KeyChord.ToInvariantString()`, added beside the existing members (§4.16.3). `AppLog.Record` writes `Fault.English(ex)`, and the two crash writers of `App.axaml.cs` write `Fault.EnglishDetails(ex)`. `tests/FileCat.Localization.Benchmark` (its catalog and output: §4.13) with its entry in `FileCat.slnx` and its lock file. This package registers its `Bench` directory through `extraComponents` in the L-A1 `parts.json` and adds `eng/validation/Measure-Lookups.ps1` |
| Tests | `FmtNumberTests`, `FmtPercentTests`, `FmtSizeTests`, `FmtRateTests`, `FmtTimeTests`, `FmtDateTests`, `FmtListTests`, `FmtJoinerTests`, `HanSpacingTests` (the tables of `FORMATTING.md` are the test data, one theory row per table row; the rows of the eleven languages run on the fixture registry and the fixture catalogs of `TESTS.md` §1, which hold the seed texts of those tables), `RegionalFormatTests` (the Linux variable matrix of `FORMATTING.md` §1 through `RegionalFormat.Detect`), `MessageFormatterTests` (every placeholder type; an unformattable value gives the invariant fallback; no exception for any input; mutated templates: a marker beyond the arguments and a lone U+E000 are written as nothing), `IsolationTests` (the table of §4.5 with isolation on; nothing is wrapped while it is off; English forms never hold an isolate; `StripIsolates`), `LocalizedTextTests` (rendering, `ToEnglish`, the nullable implicit conversion, equality and hash for messages, arguments, value texts and rendered text, `ToSegments`), `StoredFormTests` (round trip of every argument kind; value texts; nested forms; the five resolution rules of §4.12.1, with catalogs added by `Loc.AddCatalogsForTest`; the size and depth limits; malformed input), `FaultTests`, `KeyNamesTests`, `AccessKeysTests`, `EnglishScopeTests` |
| Commands | `BUILD`; `L10N-TESTS`; `TEST FileCat.Core.Tests Diagnostics`; `Measure-Lookups.ps1` |
| Evidence | Test totals; the lookup and format numbers against §4.13 (the terminal's start number needs `Loc.Start` and is L-A4's evidence) |

**L-A4 Language choice and entry points**

| | |
|---|---|
| Goal | Every process fixes its UI language first, by the rules of §4.7 to §4.9. English is the only registered language, so nothing visible changes |
| Changes | `SystemLanguages` (three platform files), `LanguageMatcher`, `LanguageChoiceFile` with `LanguageChoice`, `LanguageChoiceEdit` and `FrontEnd` (§4.7.4), `LanguageSelection.Decide`, `LanguageArguments.Take`, `Loc.Start`, `OpenProfile`, `Freeze`; `Messages/ProcessCatalogs.cs` in each managed executable; the rows of §4.16.2 that name this package (not the native programs, not the removal of `UseInvariantNumbers`, not the context-menu item's text), with the two changes of help text given there; the `locStartMs` stamp of the start-up benchmark and the benchmark program's `startMs` (§4.13); `tests/FileCat.Localization.Probe` with its entry in `FileCat.slnx` and its lock file; entry points with a log call `Loc.FlushDiagnostics` once `AppLog.Initialize` has run (§4.4); `--ui-language` in both screenshot tools (`tests/FileCat.Screenshots` and `eng/Screenshots`). New shared file `tests/TestHost.cs` (a module initializer that sets `Loc.TestHost`), compiled into the eight test projects through `tests/Directory.Build.targets` and into no tool (`TESTS.md` §1), in the same commit that puts `Loc.Start` into the entry points: existing tests call those entry points in-process |
| Tests | `LanguageMatcherTests` (every row of §5.2), `SystemLanguagesTests` (the Windows multi-string, the macOS array and the Linux variables through injected readers; one live read per system that only checks that the call returns), `LanguageChoiceFileTests` (missing, larger than 4 KiB, a link, not JSON, unknown ID, a newer schema, atomic write; the elevated case with `ProcessAuthority.Assume`), `LanguageSelectionTests` (the pure function: the order of §4.7.1; the admitted slots, both spellings and unchanged remaining arguments of §4.7.1; an unknown ID is ignored and reported; a disabled language; `StartKind.Worker` reads the argument only; an elevated process ignores environment, file and system list; Preview and Reviewed first matches; `CanShow`), `LocStartTests` (through the child program `tests/FileCat.Localization.Probe`: cultures set as §4.7.6 says and `CurrentCulture` untouched; a worker or desktop under invariant globalization does not throw and creates no culture; a second `Start` returns the first decision; a second `OpenProfile` throws; rendering is cached only after the freeze; pending diagnostics reach the log after `AppLog.Initialize`; in the test process itself: in a test host none of the three applies or throws), `ProcessCatalogsTests` in the test projects of the executables (§4.16.2), App.Tests `AdministratorWindowArgumentsTests`, Platform.Windows.Tests `ElevationBrokerArgumentsTests`, Terminal.Tests `TerminalEntryLanguageTests` (`--ui-language` is accepted with `--elevated` and removed before the second parse) |
| Commands | `BUILD`; `L10N-TESTS`; `TEST FileCat.App.Tests AdministratorWindowArguments`; `TEST FileCat.App.Tests ProcessCatalogs`; `TEST FileCat.Platform.Windows.Tests ElevationBrokerArguments`; `TEST FileCat.Terminal.Tests TerminalEntryLanguage`; `TEST FileCat.Terminal.Tests ProcessCatalogs`; `Measure-Lookups.ps1` |
| Evidence | Test totals; the terminal's start number (`startMs` and `first600Ms`) against §4.13 |
| Gates opened | G-EX2-ELEV (what an elevated process really receives) and G-EX2-GUI (the language list a graphical session gives FileCat), `TESTS.md` §12 |

**L-A5 Old translation hook becomes a desktop setting; tests pinned to English**

| | |
|---|---|
| Goal | One mechanism for FileCat's own texts, and a person's own command labels as a setting of the desktop application (decision D-L65). No test or harness depends on the machine's language |
| Changes | Replace `src/FileCat.Core/Commands/CommandTranslations.cs` by `CommandLabelFile.cs`: `Read(settingsDirectory, culture)` reads `lang/<culture>.json` in the settings folder with the keys `<command-id>` and `<command-id>#bar`, from the culture to its parents; a regular file of at most 1 MiB that is no link; no text with a line break, another control character or a directional control, and none that is only white space; nothing in an elevated or root process. `CommandRegistry.CreateDefault()` loses its parameter; the new `ShowLabels(labels)` changes title and key-bar label of registered commands only. `AppServices.cs` alone calls both, with the new `Loc.SystemUICulture`, the managed UI culture from before `Loc.Start` set FileCat's own. Menus double the underscores of a title. New shared file `tests/PinUiLanguage.cs` (a module initializer that sets `FILECAT_UI_LANGUAGE=en` for the process and its children and the process's default culture to `en-US` when invariant mode is off, `TESTS.md` §2; a tool's own `--ui-language` argument still decides for that tool, because the argument comes first), compiled into every project under `tests/` through `tests/Directory.Build.targets`, apart from the two programs that tests start with an environment of their own (`FileCat.Localization.Probe` and `FileCat.Localization.Benchmark`, which opt out with the property `FileCatPinUiLanguage` set to `false`), and, by a `Compile` item of their own, into `eng/Screenshots` and `tools/FileCat.InstanceSmoke`. Every script under `eng/` that starts FileCat or filecat-tui and reads its text sets the variable at its top (a search for the two program names in the shell, PowerShell and Python scripts of `eng/` gives the list, which goes into the receipt; `eng/TerminalHostComparison` and `eng/validation` hold most of them: they match phrases such as "requires an interactive terminal"). `FILECAT_UI_LANGUAGE: en` in the `env` block of every workflow under `.github/workflows/` (the scripts and harnesses that start a published FileCat are not .NET test hosts), with the generated GitLab files regenerated. The documents' sentences about `lang/<culture>.json` change as §7.5.7 drafts (`docs/CAPABILITIES.md`, `docs/IMPLEMENTATION_STATUS.md`), and the sentences for the next release's notes, which say how a person copies the file, go into `docs/release/UNRELEASED.md` under the heading "Changed" (§7.5.7) |
| Tests | Core.Tests `CommandTests` (existing; still green) and `CommandLabelFileTests` (the retained reader tests; a file of the old place copied to the new one; what is no label; a link, a pipe, a file above the limit; an elevated process); App.Tests `OwnCommandLabelsTests` (menus, key bar, an elevated window); `L10N-TESTS` `OwnLabelsTests` (only the desktop application reads the file), `LocStartTests.The_systems_language_stays_known`, `PinnedLanguageTests` (the variable is set; a child process that is not a test host and not elevated returns English with the source `Environment`); the test-host methods of `LocStartTests` come with L-A4 |
| Commands | `BUILD`; `TEST FileCat.Core.Tests Command`; `TEST FileCat.App.Tests OwnCommandLabels`; `L10N-TESTS` |
| Evidence | A search of `src/` for `CommandTranslations` returns nothing, and nothing reads a file beside the executable for a label. The list of scripts that got the variable, which is the whole evidence for scripts: CI is covered by the workflows' `env` block |

**L-A7 Analyzer, rewriter, ratchet, CI job**

| | |
|---|---|
| Goal | The conversion can start, and its progress is measured |
| Changes | Tool: `inventory`, `check`, `ratchet`, `rewrite` with the accepted-conversion files, `rename` (`CONVERSION_RULES.md` §8 to §10; §8.6 there has the files' schemas and the reports). Target 4 of the targets file, for every project under `src/` (§4.14). `eng/localization/positions.json` with the content of `CONVERSION_RULES.md` §9.5, its `sinks` written with the report `inventory --sinks`; the area and part rows of the two tables of §8.4 in the existing `eng/localization/parts.json`, keeping `extraComponents`; `eng/localization/ratchet.json` with the first record (an empty `converted` list, and per project the findings and the exemptions that `check --counts` reports on that commit, which include the markers that Stage A's own files carry; nothing is enforced yet and no other branch is stopped; this package writes no marker into product code); the CI job's `check` and `ratchet` steps and the `needs` entries of the jobs that build packages; `.gitlab-ci.yml` and `eng/ci/gitlab/workflows.json` regenerated |
| Tests | `AnalyzerTests` (one fixture per rule A-01 to A-17, per position P-01 to P-19 and per marker kind; the counting rule for a letter with a placeholder; counts from a `csc.rsp` equal on Windows and Linux for the fixture project), `RewriterTests` (one before-and-after fixture per rule C-01 to C-18 and C-01a; the name algorithm; reuse; idempotence; the report; an accepted conversion is applied again after the file is taken from the other side, and a statement whose text changed comes back as a proposal), `RatchetTests` (a finding in a converted glob fails; a finding elsewhere does not; `exemptions` above the record fail; `--update` never raises; a `csc.rsp` of another configuration is refused; the merge rule), `InventoryTests`, `PartsTests` (`TESTS.md` §4.3 has every method) |
| Commands | `BUILD`; `L10N-TESTS`; `TOOL inventory --summary`; `CHECKS` |
| Evidence | The analyzer's counts per project beside the EX1 totals, with each difference explained; the `counts.json` of the workstation beside the one of the Linux job (equal); the sinks that fit no row of `CONVERSION_RULES.md` §2.3; the number of literals outside the technical positions that EX1 had classed as technical by their shape, per project and position; one pipeline in which a deliberately added literal in a file of a `converted` glob fails the job and one in which a literal elsewhere does not (on a throwaway branch with a fixture glob) |
| Stop | The analyzer's total differs from EX1's (UI and exception texts plus unclassified strings) by more than 5 % without an explanation; or more than 500 literals would need a marker (`CONVERSION_RULES.md` §10): the positions of §9.3 there are then revised in the plan before any marker is written; or the two `counts.json` files differ; or the compiler assemblies of the pinned SDK cannot be found and loaded by the rule of `CONVERSION_RULES.md` §8.1 on one of the three systems (the verbs of this package are the first that need them) |

**L-A8 Translation-file tooling and test languages**

| | |
|---|---|
| Goal | A language can be added with files only; the three pseudo-languages exist in test builds |
| Changes | Tool: the reader and writer of translation files; `sync`; the rules that `CATALOG_FORMAT.md` §8 gives to this package (the translation half of every rule that applies to all files, V-03, V-04, V-10 to V-16, and the rest of V-09); `compile` for every built language by the table of `CATALOG_FORMAT.md` §7.4; the pseudo-languages by the rules of §11 there, and `pseudo`; `review record`, `review carry`, `docs`, `stats` with its options, `draft export`, `draft import`, `secondpass export`, `secondpass record`, `payload`, `language add` (`CONVERSION_RULES.md` §8.2 and §8.6 have each verb's options, files and outputs); all of rule V-12, for the do-not-translate list and for approved forms, tested on a fixture glossary; the two lists of English-only components and assemblies in `eng/localization/parts.json` and the marker resource that `compile --english-only` embeds. `src/FileCat.Terminal/CellWidth.cs` (`internal static class CellWidth`: `Graphemes`, `ElementWidth` and `Width`, moved out of `TerminalText`, which forwards to it); the tool links the file and references `Wcwidth` (§4.14). Update `eng/nix/nixpkgs/desktop-deps.json` with the pinned `Wcwidth` entry already in `deps.json` and verify both source derivations offline (§7.5.5). `eng/localization/docs.json` with an empty list. `FileCatTestLanguages=true` in the `env` block of the CI workflows; the job `localization` gains `sync --check`, `docs --check` and the second build with `FILECAT_RELEASE_FORM` (§4.14). `lang/languages.json`: the entries `qps-ploc`, `qps-ploca`, `qps-plocm` as `CATALOG_FORMAT.md` §11 writes them, added by following `TRANSLATION_GUIDE.md` §10 step by step (the first proof of that checklist). `eng/publish.ps1` and the packaging scripts pass `-p:FileCatTestLanguages=false` and run `payload` |
| Tests | `PoFileTests` (reading and writing every construct of `CATALOG_FORMAT.md` §6; round trip is byte-identical), `SyncTests` (the five cases of §6.5 there), `ValidatorTests` (translation rules), `PseudoTests` (the three transformations; placeholders, directives and access-key markers kept), `ReviewLedgerTests`, `StatsTests`, `DraftTests`, `SecondPassTests`, `EnglishOnlyTests`, `CatalogCompletenessTests` (on fixtures), `DocsTests`, `PayloadTests`, `LanguageAddTests`, Terminal.Tests: the existing width tests, unchanged, now over the moved code, `TestLanguageTests` (a test build renders a fixture message in each pseudo-language through `Loc.UseForTest`; the release form has no test language) |
| Commands | `BUILD`; `BUILD -p:FileCatTestLanguages=false` into a separate output; `L10N-TESTS`; `CHECKS` |
| Evidence | The commit that added the pseudo-languages touches `lang/languages.json` only |

**L-A9 Measuring tools: the screenshot sweep and the terminal scenario harness**

| | |
|---|---|
| Goal | The two tools that the exit check of every front-end conversion package and the layout work of Stage C measure with exist before the first text is converted |
| Changes | `tests/FileCat.Screenshots` (`TESTS.md` §5.1 specifies all of it): the mode `sweep` with what it pictures, the sample location `sample:` with its listed entries, the options `--size`, `--min-size`, `--density`, `--list-font`, `--content-font`, `--commands`, `--layout-report` and `--compare-layout`, the five scenes, the files `sweep-skip.txt` and `sweep-data.txt` with their first content, the files a sweep writes; new file `LayoutReport.cs`. `src/FileCat.App/Controls/ILayoutReportText.cs` (the interface and `LayoutReportedText`), implemented by the controls that `TESTS.md` §5.1 lists. `tests/FileCat.Terminal.Tests` (`TESTS.md` §9): `TerminalScenarios.cs` with the 62 scenarios and the fixture listed there, and `TerminalScenarioCapture`; in `src/FileCat.Terminal/TerminalFrame.cs` the observer `PutObserver` (§9 there). `eng/validation/Invoke-LayoutSweep.ps1` with the layout comparison and the `Unconverted` check (its parameters and exit codes: `TESTS.md` §5.1). From the English sweep the package also writes `tests/FileCat.App.Tests/Baseline/automation-names.txt`, the accessible names of the unconverted product, which a test of Stage C compares with (`TESTS.md` §10 has its form) |
| Tests | Rendering.Tests `LayoutReportTests` (a small window with one control of each flag kind; the report flags exactly those; it lists every visible text); App.Tests `SweepListTests`; Terminal.Tests `TerminalScenarioCapture` (every scenario draws at every size) |
| Commands | `BUILD`; `SHOTS en artifacts/l10n/shots/en`; `SHOTS qps-ploc artifacts/l10n/shots/ploc --compare-layout artifacts/l10n/shots/en/layout.json`; `FRAMES en artifacts/l10n/frames/en`; `FRAMES qps-ploc artifacts/l10n/frames/ploc` |
| Evidence | The number of pictures and scenarios, the commands skipped with their reasons, the two totals of texts without brackets (desktop and terminal), and the time of one sweep run and one frames run on the workstation, written into `TESTS.md` §14 |
| Done | All four runs complete. Under the pseudo-language almost every text is still without brackets, because nothing is converted yet: the two totals are the starting numbers that Stage B brings down, and the Stage B close-out (L-B16) requires that no interface text without brackets is left |


#### Stage B: conversion

Every conversion package (L-B2 to L-B15) follows this checklist for each of its parts
(`CONVERSION_RULES.md` §8.4); the tables below give only what is particular to a package.

1. `TOOL inventory --package <part> --text-flow --units`: read the text-flow report; every finding of it must fit
   a row of `CONVERSION_RULES.md` §5. Keep the units report for step 9.
2. `TOOL rewrite --package <part> --report artifacts/l10n/<part>.md`.
3. Work through the report: accept or hand-write every proposal by its rule (C-03, C-04, C-06, C-07, C-14, C-16,
   C-17); decide the listed key words by the rule of §8.3 there; read every generated note and correct it; set the fields that need judgement (`safety`; a missing `max`, which is the replaced helper's own limit where it had one; the role `proposedName` for a text that becomes the initial text of a name box or a proposed file name; a wrong access-key group: step 4 of §8.3 there); give a text that this plan names by its full ID that name in place of the proposal;
   treat every finding of the text-flow report by `CONVERSION_RULES.md` §5.2.
4. Delete each helper of `CONVERSION_RULES.md` §4 whose last use is gone.
5. `TOOL generate`; `TOOL sync`; `TOOL validate`.
6. Update tests by `CONVERSION_RULES.md` §8.5.
7. `BUILD`, then `TOOL check --package <part>`: zero findings (the check reads the compiler's response file,
   which only a build after steps 2 to 6 brings up to date). Add `part:<ID>` to `converted` in
   `eng/localization/ratchet.json`; `TOOL ratchet --update`.
8. The test projects of the surface (named in the table); `L10N-TESTS`.
9. For a desktop package: `SHOTS qps-ploc artifacts/l10n/shots/<part>`; for a terminal package:
   `FRAMES qps-ploc artifacts/l10n/frames/<part>`; for a library package (L-B2 to L-B8), whose texts show in
   both front ends: both. Each writes, beside the pictures or grids, `texts.tsv` (one form for both tools,
   `TESTS.md` §5.1): every text shown, marked when it lacks the pseudo-language's brackets. Then, for each
   `texts.tsv`,
   `eng/validation/Invoke-LayoutSweep.ps1 -Check Unconverted -Texts <that file> -Units artifacts/l10n/inventory/<part>/units.tsv`,
   with the units report that step 1 wrote before the conversion (`TOOL inventory --package <part> --units` is
   run in step 1 beside `--text-flow`). It lists every shown text without brackets that equals a literal of the units report whose class is A-01, or fits
   one of its interpolated A-01 literals that has at least three letters outside its holes (a literal at a
   technical position takes no part). A listed text is the part's own and is still shown unconverted, unless
   the same words are data on that screen (a sample folder named like a word of the interface): the converter
   reads each line, converts what is unconverted, and names every line that remains with its reason in the
   receipt, where the merge request's reviewer reads it. A text without brackets that belongs to another part
   is not judged here. The number of texts without brackets of each run goes into the receipt; it is reported
   and not compared, because parts merge in any order.
10. Write the receipt: the counts before and after, the changed English texts with their rule, the markers added
    with their reasons, the helpers deleted.

Stop conditions of every conversion package, in addition to §7.1: a text-flow finding that fits no row; a text
that cannot reach zero without a new technical position (the table of positions changes only by a plan revision);
a record that stores display text and fits no rule of §4.12.2.

**A row of §4.12.3 in a file that an earlier package converts.** L-B2, L-B3 and L-B4 meet literals of §4.12.3
before L-B5 runs. The converting package does the part of the row that is text, so that its files reach zero:
a literal that the row keeps as the stored form gets the marker `// l10n: stored-form (<the row's record>)`;
a sentence that the row turns into a message is converted like any text, under the name the row gives; an
`exception.Message` that goes into a journal note (rule A-08) becomes
`ErrorText.ForPeople(exception).ToEnglish()`. L-B5 then changes the stored fields and their readers and adds
the tests of `TESTS.md` §6.

§7.1 says where the answers to a second reader's questions about this stage stand.

**L-B1 Typed replacements; stored and displayed forms**

| | |
|---|---|
| Goal | No logic reads display text; no stored value is a display string. English text is unchanged |
| Changes | The rows of `CONVERSION_RULES.md` §5.1 whose last column names L-B1: the typed value and the logic that uses it, by the principle and the naming rule of §5 there (this package changes logic, not text; a row's message half belongs to the package of the text's file). New in `FileCat.Core.Localization`: `CatalogNames` (`Matches`), and in `KeyNames`: `TryParseDisplay`. `ErrorClass`, `ErrorText.Classify` and `ClassifyErrno` returning it (their twenty tokens are compared at the call sites of those two members, which change to the enum; the token of a member is its name in lower case), `ErrorText.ForPeople` (§4.8), and the area `Errors` of `FileCat.Core`, written by hand from `FORMATTING.md` §13. `BinKind`, `StateFileKind`, `StateSaveProblem`, `CommandCategory` and the other enums and keys the rows name. Key chords: the chords that texts show implicitly (rule A-17: an interpolated `KeyChord`) change to `KeyNames.Display`; `KeyChord.ToString()` returns the invariant form, and `ToDisplayString()` and `DisplayNames` are removed (`ToInvariantString()` exists since L-A3); `MainViewModel.Shortcuts.cs` shows chords through `KeyNames.Display` and stores the invariant form (T-31); the Settings text box accepts both forms of `CONVERSION_RULES.md` §5.3; `Keymap.GetGestureText` and every display site use `KeyNames.Display`. Before the removal, the package's first commit writes four baseline fixtures from the code that is about to go, each by a throwaway test that the same commit deletes, all on the workstation: `tests/FileCat.Core.Tests/Baseline/key-display-names.tsv` (for every key of `KeyChord.DisplayNames` and every chord of the default key map: the canonical form, a tab, the display string on Windows and Linux, a tab, the one on macOS; the baseline's `ToDisplayString` differs between the systems in one thing only, the modifier `Meta+`, which macOS shows as `Cmd+` [code], so the third column is the second with that replacement); `tests/FileCat.Terminal.Tests/Baseline/terminal-keys.json` and `tests/FileCat.App.Tests/Baseline/settings-keybindings.json` (the key file of filecat-tui and the settings file of the desktop as the baseline writes them after one binding was changed: the command `app.settings` on `Ctrl+Alt+PageDown`); and the folder `tests/FileCat.App.Tests/Baseline/profile-tokens/` (the profile the baseline writes after every list of `TokenChoiceTests` got its second choice). `TESTS.md` §1 has the form of a baseline file. Three commits, which are not parts of `parts.json` (the package runs no `rewrite`): a, the rows in `FileCat.Core` and the libraries; b, those in `FileCat.App`; c, those in `FileCat.Terminal`. A typed value is added in the commit of its producer. A text member that is still shown (`DriveTag.DriveType`) stays and gets `[DisplayText]`: its logic readers change to the typed value here, and the package that converts its file makes it a message. A site's commit follows its project, which the text-flow report gives with the site's path (`FileCat.App` is commit b, `FileCat.Terminal` commit c, every other project commit a), so every commit builds |
| Tests | The classes of `TESTS.md` §4.5, each in the test project it names, with the methods named there. Core.Tests `KeyChordStoredFormTests` against the fixture; Localization.Tests `KeyNamesTests`, which reads the same file through a linked content item of its project (`Include="..\FileCat.Core.Tests\Baseline\key-display-names.tsv"`, copied to the output folder); App.Tests `KeyBindingStorageTests`; Terminal.Tests `TerminalKeyFileTests` |
| Commands | `BUILD`; `TOOL inventory --text-flow` before the first and after the last commit; `TEST` for each test class; a whole-solution run at the end of the merge request |
| Evidence | The list of rows with the commit that closed each; the two text-flow reports: the second holds only rows whose package is another one (`CONVERSION_RULES.md` §5.2 says why rule A-02 cannot be the proof yet) |
| Gates opened | G-EX10-STRERROR (whether `strerror` text is localized on a system with message catalogs; nothing in the design depends on the answer) |
| Done | Every row of this package is closed |

**L-B2 Core: commands and the small folders**

| | |
|---|---|
| Particular | Part a converts `CommandRegistry.CreateDefault`. `CommandDefinition.Title` becomes a `LocalizedText`; `KeyBar`, `Description` and `Keywords` become `LocalizedText?`, each present exactly where the baseline has the text (at the baseline 35 commands have a key-bar label, and not every command has a description or keywords [code]); a person's own labels (L-A5) stay in `ShowLabels`, which then sets what is displayed as title and key-bar label and leaves the message, its English form, the ID and the keywords as they are: the command search finds a command by either title, and every record keeps the message; `Add`, `Describe` and `K` take the `…Text` forms of the accessors, so the four areas' messages are deferred. A member that returns `string` today keeps doing so through the implicit conversion where its callers need one. The keywords of a command, which `K(id, params string[] words)` takes as several strings today, are one message of the role `keywords`: the words joined with `;` in their order; `Loc.Keywords(LocalizedText? keywords, bool english = false)` (new, in `FileCat.Core.Localization`; §4.16.3) splits a keywords text at `;` and trims the words, of the UI language's rendering or, with `english`, of `ToEnglish()`; the command search uses both. `CommandDefinition.EnglishTitle` is `Title.ToEnglish()` and `EnglishKeywords` is `Loc.Keywords(Keywords, english: true)`. A title or description that differs by operating system (the rewriter lists them; "Hidden data" and "Reveal" are two) becomes a selector message over the enum `HostSystem` (`Windows`, `MacOS`, `Linux`; it exists since L-A2); a text that is used on one system only stays one message. The limits of the two areas hold for every baseline text: the longest title has 48 characters against `max` 80, and the longest key-bar label 9 cells ("Duplicate", "File hist") against `cells` 9 [code] |
| Tests | Core.Tests `CommandRegistryTests`, `CommandTextTests` (new; `TESTS.md` §4.6). Before part a, the package writes `tests/FileCat.Core.Tests/Baseline/command-texts.tsv` from the unconverted registry (command ID, system, title, key-bar label, description, keywords joined with `;`) by running the test class's writer mode (`FILECAT_WRITE_BASELINE=1`) on the workstation and, for the Linux and macOS sections, on a Linux and a macOS test machine that is not running a CI job. Part b: the whole project `tests/FileCat.Core.Tests` |
| Commands | Checklist; `TEST FileCat.Core.Tests Command`; for part b `dotnet test tests/FileCat.Core.Tests -c Release --no-build` |

**L-B3 Core: jobs, file system, permissions, edit sessions**

| | |
|---|---|
| Particular | `JobManager.Describe` by C-04 (the area `JobTitles`); `RecycleText` by the selector over `BinKind`, its three members staying as bridges (`CONVERSION_RULES.md` §4). `Job.TitleText` and `Job.SummaryText` (new, `LocalizedText`) are added here, because `Describe` now makes them: `Job.Title` and `Job.Summary` return their renderings and are marked `[DisplayText]`. `JobIssue.Message` becomes `LocalizedText` (it is stored in reports and logged), `JobIssue.Summarize` groups by its equality, and `MessageNamesPath` is computed (T-63); `StorageReviewStatus.Issues` becomes a list of `LocalizedText` (§4.12.2, rule R2a). Exceptions shown to people go through `ErrorText.ForPeople`, which L-B1 made. The stored fields of journals are L-B5's: this package leaves `JobJournal`'s parameters as they are and passes `TitleText.ToEnglish()` and `SummaryText.ToEnglish()`. `JobRequest.Description` stays a `string` until L-B5 |
| Tests | Core.Tests classes whose names contain `Job`, `Executor`, `Permission`, `EditSession`, `FileSystem` (existing); `JobTitleTextTests` (new; `TESTS.md` §4.6), with the fixture `tests/FileCat.Core.Tests/Baseline/job-titles.tsv`, written from the unconverted `Describe` before part a (as L-B2 writes its fixture) and then changed by the two listed rules that touch titles: E-01 (the quotation marks around a name) and E-04 ("the Trash") |

**L-B4 Archives**

| | |
|---|---|
| Particular | `CabTexts`: each member keeps its signature and calls an accessor of the area `Cab` (a member whose text is split names its messages by rule 0 of `CONVERSION_RULES.md` §2.2); every message carries its document ID in `ref`, with the column's name after a slash where the document's table has more than one text column (`CAB-RV-01/Title`). Sizes keep their form: `CabTexts.Size` is the style `unit` and `WindowSize` the style `binaryWhole` (`FORMATTING.md` §4.1). `docs/design/cab/UI_TEXT.md`: every table that holds text gets the marker pair of §4.14 (`cab-<section>-<n>`) and an entry in `eng/localization/docs.json` that names its ID column and its text columns (`CONVERSION_RULES.md` §8.6); `docs` writes those cells from the catalog and leaves every other column and row as it is; the conventions section changes as §7.5.7 drafts. Where a cell showed a value and the catalog text has a placeholder ("65,535" against `{limit}`), the cell shows the placeholder; that is a change of the document, not of an English text of the product, and the receipt lists such cells. `tests/CabUiText.cs` reads the catalog (`CONVERSION_RULES.md` §8.5). `ArchiveWriteMessages.ForUser` becomes a selector message over `ArchiveWriteReason`. `UserMessageKey` goes: the nine places that set `error.Data[UserMessageKey]` call `Fault.Attach(error, text)`, `ArchiveWriteMessages.Attached(error)` becomes `LocalizedText.Of(error)`, and its two readers in `FileCat.App` (`MainViewModel.ArchiveMemberCommands.cs`, `MainViewModel.Archives.cs`) take the `LocalizedText`; the archive worker still sends reason codes only (§4.11). Part b adds to `FileCat.Archives.Writing.csproj` the links of §4.16.4; `FileCat.Archives.Rar15` keeps its English technical texts under the file marker `l10n-file: technical` (L-A7), and where one of its errors can reach a person, `FileCat.Archives` catches it and words it in its area `Rar` (§9.2.1); the thirteen linked files outside `Writing/` have the area `Writing` (`CONVERSION_RULES.md` §8.4); a selector in a linked file may use an enum that the project compiles, and where it needs another (`HostSystem`, `OneOrMany`), the enum's file is linked too. The field `ref` is written by hand, from the document: a member of `CabTexts` gets the ID of the row whose text cell holds its English text (the document's sample values standing for the placeholders); a member without a row and a row without a member are listed in the receipt. In a marker's name, `<section>` is the number of the document's second-level section and `<n>` counts that section's tables from 1 |
| Tests | Core.Tests and Application.Tests classes whose names contain `Cab`, `Archive`, `Rar`, `SevenZip` (existing; they run in the archive partitions of CI, which is where their names put them); `CabDocumentTableTests` in `L10N-TESTS` (`docs --check` passes; every `CAB-` ID of the document has at least one message) |
| Stop | A CAB text whose English output would change. `UI_TEXT.md` is the owner's accepted wording: only E-09 (regional numbers) applies, and open question Q3 decides it |

**L-B5 Stored text**

| | |
|---|---|
| Goal | §4.12.3: every record stores what its row says |
| Changes | Every row of §4.12.3 that its paragraph "Packages" does not give to another package (in short: the journals, the retained storage review, the recovery review record, the verification cache, the edit session record, the elevation result), with T-39, T-48 and T-58. `JobRequest.Description` becomes `LocalizedText?`: the about 25 call sites of `FileCat.App` and `FileCat.Terminal` that pass a rendered description, and the helper's refusal texts of T-48, get `LocalizedText.Rendered(…)` until their own package converts them (`CONVERSION_RULES.md` §3.10, item 9). `Loc.EnglishScope()` at the capture sites of rule R2 (the two renderings in `MainViewModel.StorageHistory.cs`; the six places of T-58 that save a recovery review's report), with their members in `englishScopeSites` and the builders in `englishDocuments` (`CONVERSION_RULES.md` §9.5); the heading line of R2; the cache key version. The package has no part: it runs `TOOL inventory --files <the files of the records of INVENTORY.md §7.4> --text-flow` for step 1 and adds nothing to `converted` |
| Tests | `TESTS.md` §6, each class in the projects it names there: `StoredRecordCompatibilityTests` (Core, App), `JournalTitleTextTests` (Core), `JournalSummaryStateTests` (Core, Terminal), `VerificationCacheVersionTests` (Core), `ElevationResultKindTests` (Platform.Windows), `RecoveryReviewRecordTextTests`, `CapturedDocumentTests` and `SessionRecordTextTests` (App) |
| Commands | Checklist steps 1, 5, 6, 8 and 10; `TEST` for each class |
| Stop | A record type of `INVENTORY.md` §7.4 turns out to store display text and fits no rule |

**L-B6 to L-B8 Core analysis, records and inspectors; Windows library and helpers; servers and recovery**

| | |
|---|---|
| Particular, L-B6 | Inspector field keys (T-22, T-38, T-54) exist from L-B1; this package marks the identifier tables `[FormatIdentifiers]` (`CONVERSION_RULES.md` §9.4 says what the attribute may mark and how a mixed table is divided) and converts labels and values by C-09; enum names shown as words by rule E-08. `AnalysisHumanReport` (§4.12.4): Markdown and HTML by R5, with the header line of R5, numbers in the style `invariant`, names and locations whole in cells of their own, escaped by the report's own `Markdown` and `Html` helpers as today (the style `quoted` belongs to the operation reports of §4.12.4, which write JSON-quoted paths today; this report does not [code]), and for HTML the root's `lang` and `dir` and `TextSegments.ToHtml` for every message; CSV by R6, rendered inside `Loc.EnglishScope()`, whose site this package adds to `englishScopeSites`. T-65 |
| Particular, L-B7 | `ElevationPlanBuilder` titles by C-04; `ElevationConsent` and `ConsentDialog` by T-41, with the helper's three headline messages; `ElevationPlanCodec.Describe` (step texts) is worded in the helper's language. The helper's catalog is the component `FileCat.PrivilegedHost`. The helper has a window; its isolation is switched on by L-C7 together with the desktop application's (§4.5), so that no text of an English build changes in Stage B. Its task dialog gets `TDF_RTL_LAYOUT` (its fallback message box `MB_RTLREADING` and `MB_RIGHT`) when `Loc.IsRightToLeft` (`RIGHT_TO_LEFT.md` §8). `FileCat.ShellHost` words nothing for people (§4.11): its exception messages are converted like any others into the area `ShellHost`, its console output is worker output (`workerFiles`), and its project sets `FileCatLocalizedCatalogs` to `false`, so its catalog holds English alone |
| Particular, L-B8 | `DBusException.PermissionsRefusal` (`src/FileCat.Recovery/Unix/DBus.cs`): one message per arm of its `switch` over the D-Bus error name; the broker's own message is a `text` detail |
| Tests | The existing test classes of each project (`TEST FileCat.Core.Tests Analysis`, `… Inspect`, `… Record`; `dotnet test tests/FileCat.Platform.Windows.Tests -c Release --no-build`; `dotnet test tests/FileCat.Remote.Tests -c Release --no-build`; for `FileCat.Recovery`: `TEST FileCat.Core.Tests Recovery` and `TEST FileCat.App.Tests Recovery`, the classes that exercise it). New: Core.Tests `AnalysisReportLanguageTests` (L-B6), Platform.Windows.Tests `ConsentDialogDirectionTests` and `ConsentRequestKindTests` (L-B7); `TESTS.md` §4.6 has their methods |

**L-B9 Desktop: services, controls, start-up**

| | |
|---|---|
| Particular | `MainViewModel.Notify` overloads (§4.12.3): the rewriter writes the `LocalizedText` overload with the `…Text` accessor for every notification. `Formatters` members move to `Fmt` as their uses convert; a member that outlives this package carries the marker `pending` (`CONVERSION_RULES.md` §4). The picture worker's reason codes (T-59). The texts of `Program.cs`, `StartupRefusalAlert.cs` and `DesktopAdmission.cs` (the area `Startup`); the worker roles of `Program.cs` are named in `workerMembers` (`CONVERSION_RULES.md` §9.5); the marker and the test of T-30. The three AXAML files are not here: they and their code-behind are part L-B11b |
| Tests | `dotnet test tests/FileCat.App.Tests -c Release --no-build` in the two partitions of `eng/validation/Get-AppCiShardFilter.ps1`; `PictureWorkerReasonTests` and `StartupDisplayFailureTests` (T-30), both new |

**L-B10, L-B11, L-B15 Desktop: view models, windows and dialogs, Disk usage**

| | |
|---|---|
| Particular | Each `ComboBox` whose items are stored tokens gets (token, message) pairs (T-46, T-13). L-B10b: the marker and the test of T-60 (`NotificationMergeTests`). L-B11b: the three AXAML files by C-13, with the texts that move into their code-behind. L-B15 has three parts; part c is the Disk usage view models, chart controls and services. Fixed widths are **not** changed here: layout is L-C3 and L-C4 |
| Tests | As L-B9; the screenshot run of checklist step 9 covers every window and dialog the tooling opens |

**L-B12 to L-B14 Terminal**

| | |
|---|---|
| Particular, L-B12 | The terminal's text path of §4.2 comes first, before any text is converted: `TerminalFrame.Put(…, LocalizedText)`, `FitKeys(int, IReadOnlyList<LocalizedText>)`, `HintRow`, and a `LocalizedText` parameter or overload for every status and notice member of `LocalTerminalSession`, whose names the package writes into `terminalSinks` (`CONVERSION_RULES.md` §9.5); the status field `_statusText` becomes `LocalizedText?`, and a status that is data is passed as `LocalizedText.Of(MessageArg.…)`. `Put(…, string)` and the old string path of hint rows (`FitHints`, `GluedSpaces`, the key pattern, the "Esc" test) stay beside the new one for the pages of L-B13 and L-B14, and so do `LocalTerminalSession.Many`, `Plural` and `UiCount` and `TerminalText.Bytes`, each with the marker `pending`; L-B14 removes them with their last use. Every message of `FileCat.Terminal` is `deferred`, and the conversion writes `…Text` accessors at those sinks (rule A-14). `tests/FileCat.Terminal.Tests` gets a module initializer that sets `KeyNames.DefaultUse` to `Terminal` (§4.4). T-32, T-37, T-43, T-61 as their rows say. The typed confirmation words (`UI_AND_PLATFORMS.md` §5.6: `LocalTerminalSession.Words.cs`, the thirteen confirmation messages and the sentences around them, in the area `Session`; `TypedWords.Matches` in `FileCat.Core.Localization`). Add the `TerminalEvidence` factories and the `LocalizedText.OfTerminalEvidence` entry of `CONVERSION_RULES.md` §4 and `TerminalEvidenceParityTests` of `TESTS.md` §8. The 13 padding calls use `PadCell` and `PadCellStart`. The texts of `InstalledTerminalEntry` and `WindowsTerminalEntry` (the area `Entry`, role `consoleHelp`): `Usage` is command-line syntax and stays a literal with the marker `technical`, and so does the line "filecat-tui --version \| --help"; each other line of the three variants of `Help` is one message, a line that differs between the systems a selector message over `HostSystem`, and the lines are joined with `Fmt.Lines`. A technical line enters `Fmt.Lines` as `LocalizedText.Of(MessageArg.Code(line))`, one value per line (`Usage` becomes the array `UsageLines`): a `code` value is neither cut nor re-wrapped. `Loc.Start` has set `Loc.Regional` to the invariant format for `StartKind.Terminal` since L-A4 (§4.7.6), so no regional separator reaches the terminal before L-B14. Until L-C8, `Put(…, LocalizedText)` writes the text's rendering in logical order in every language. The worker roles of the terminal's `Program.cs` are named in `workerMembers` |
| Particular, L-B14 | Its last commit removes `TerminalText.UseInvariantNumbers()` and its call and the invariant `Loc.Regional` of `StartKind.Terminal` with its test method `LocStartTests.Terminal_start_uses_invariant_numbers` (decision D-L10): from then on every number the terminal writes comes from `Fmt` in the regional format, and the frame writer maps the separators for ASCII terminals (`FORMATTING.md` §2.3). The same commit removes the old string path and the count helpers that L-B12 kept. `TerminalNumberTests` (new; `TESTS.md` §9) |
| Scenarios | Each of the three packages adds to `TerminalScenarios.cs` a scenario for every page of its part that the list does not reach yet and that a fixture session can open (`TESTS.md` §9). A page that needs a device, a server, the Registry on another system or elevation gets no scenario; the receipt lists these pages, and the analyzer's zero for their files is their proof |
| Tests | `dotnet test tests/FileCat.Terminal.Tests -c Release --no-build`; `HintRowTests`, `TypedWordTests`, `TerminalHostRouteTests`, `ReviewKeysTests` and the method `WideTextTests.Pad_helpers_count_cells` (new, L-B12; `TESTS.md` §9); `ScenarioCoverageTests.Every_page_kind_has_a_scenario_or_a_skip_line` (new, with the last commit of L-B14: every member of `LocalTerminalSession.Page` was reached by a scenario or has a line in `scenario-skip.txt`) |
| Recorded, not a stop | A hint row whose English last step is wider than 59 cells and is cut today keeps its width (the limit of `CATALOG_FORMAT.md` §5.5 allows it); the receipt lists such rows |

**L-B16 Native programs, installers, operating-system files; Stage B close-out**

| | |
|---|---|
| Goal | The texts outside C# come from the catalog too, in English only at this stage, and what each program, installer and file shows is what it shows today |
| Changes | Tool: `native`, `setup`, `system`, each with `--english-only` and, for `native`, `--test-languages` (`CONVERSION_RULES.md` §8.2). **By hand, not by `rewrite`** (the rewriter converts C# and AXAML): for each text that the scanners of `CONVERSION_RULES.md` §9.5 count in the native sources, the two installer scripts and the operating-system files, write the message into `eng/localization/messages/FileCat.Native`, `FileCat.Setup` or `FileCat.System` (the areas of §8.4 there; the name is the one this plan gives where it gives one (every message of `FileCat.System`, `CONVERSION_RULES.md` §9.5; the installer messages named in `UI_AND_PLATFORMS.md` §7.3) and otherwise the one that `TOOL name "<text>"` prints; the note and the role as for any message; these components allow only what `CATALOG_FORMAT.md` §8, rule V-02, lists for them) and replace the literal by its reference. Native programs: they call `fc_select_language_w` or `fc_select_language` as their first statement and then `fc_text` and `fc_format` (§4.10 has the header's interface); their build steps run `native`; the message boxes add `MB_RTLREADING` and `MB_RIGHT` when the selected language is right to left, and the console launchers print English then (§4.10); `consent.c`, `broker.c` and `archive-worker-launcher.c` get the file marker (`CONVERSION_RULES.md` §9.4). Installers: `FileCat.iss` and `FileCatTerminal.iss` include `Languages.iss` from the folder given as `TextDir` (it holds the English entry alone at this stage), set the four `[Setup]` lines of `UI_AND_PLATFORMS.md` §7.1, and use `{cm:…}` and `CustomMessage` for their own texts (§7.3 there); the desktop script includes `DesktopMessages.iss`, which holds the two English lines of the Windows version message at this stage; the scripts that build the two payloads make the text files in their payload phase, as payload folders under `artifacts/publish/`; `eng/signing/Invoke-WindowsSigningRun.ps1` lists those folders in `Get-PayloadFolders` and the payload manifest gets the next schema number; the installer compile script takes them as inputs; the installer step of the CI job `windows` also builds the terminal payload and compiles the terminal script (§7.6 there). Operating-system files: `system` writes the desktop entry's lines, the AppStream metainfo file, the polkit policy and the winget fragment `winget.en-US.yaml` in English from `FileCat.System`, and the scripts that use them call it from this package on: `eng/package-linux.sh` (whose `desktop_entry()` loses its own `GenericName` and `Comment` lines and writes the generated ones) and `eng/winget/New-FileCatManifest.ps1` (which fills the default locale manifest from the fragment). The bundle has no message (`UI_AND_PLATFORMS.md` §9.1), so nothing is generated for it here. The polkit messages hold the question only (the tool appends the fixed variable tail, §4.10); the checked-in files stay as templates and are listed in `templates` (`CONVERSION_RULES.md` §9.5). What L-C11 adds later is everything that is more than English: further `[Languages]` entries and historical `[InstallDelete]` lines, Hebrew installer and uninstaller evidence, the options `--admit` with `TEST-ONLY.txt`, the localized lines and elements of the Linux files, the desktop entry's new `Keywords` key, the `.lproj` folders, the winget locale manifests. Last commit of the stage: the body of `ErrorText.ForPeople` gets the frame of §4.8 rule 2. Rule E-12 changes no catalog text of a caller, so the tests that hold an old text are found by a whole-solution run before and after that commit; the receipt lists them with their new texts |
| Tests | `NativeHeaderTests`, `NativeTextTests`, `SetupFilesTests`, `SystemFilesTests` in `L10N-TESTS` (`TESTS.md` §4.4 and §11.3 say which methods this package adds; the generated English files equal the fixtures written from the baseline's files, with the differences listed there); the native programs' existing checks (`eng/validation/broker-startup`, the launcher tests of the App and Terminal test projects) |
| Commands | `BUILD`; `L10N-TESTS`; `TOOL validate`; `TOOL check --package L-B16a` (zero findings); `eng/publish.ps1` and `eng/package-terminal-windows.ps1` with `-PayloadOnly` on the workstation, then `eng/Compile-WindowsInstaller.ps1` for both products without signing; the Linux and macOS packaging scripts run in CI |
| Close-out | `ratchet.json` shows `findings` 0 for every project and its `converted` list becomes the three entries of `CONVERSION_RULES.md` §10; the files under `eng/localization/accepted/` are deleted; no `pending` marker is left, and no `LocalizedText.Rendered` whose argument is not the result of a `[DisplayText]` member (`CONVERSION_RULES.md` §4 and §3.10; `TOOL inventory --summary` counts the `Rendered` calls of both kinds, and the second count is 0); `TOOL check` reports no A-12 finding (every exception with a message is made by `Fault`); every helper of `CONVERSION_RULES.md` §4 whose row says that it goes is deleted; `TOOL inventory --summary` reports no UI or exception text outside catalogs; `BUILD` and `dotnet test FileCat.slnx -c Release --no-build --filter "Gate!=release"` on Windows, Linux and macOS, with a receipt per OS. Record CI shard totals separately. The existing CI partitions intentionally exclude some tests and are not the three whole-solution runs.; `Measure-Startup.ps1` with this commit against the reference commit of L-A6, both published the same day (reported; §4.13 says what is gated); `SHOTS qps-ploc` and `FRAMES qps-ploc` with no interface text without brackets: every line of the two `texts.tsv` files whose kind is `message` has its brackets, apart from the messages marked `english`, the texts of §4.15 and the messages of the roles `typedWord`, `proposedName` and `keywords`, which the pseudo-language does not bracket (`CATALOG_FORMAT.md` §11); the receipt lists each exception. In the same commit the assumption A-04 of the architecture plan gets its new text (§7.5.7) |
| Gates opened | None by this package: that the two scripts compile is proven by the CI jobs that compile them in every whole-matrix run. Running the installers and the installed native programs is gate G-EX11-COMPILE, opened by L-C11 |

#### Stage C: language features

Until Stage D adds real languages, every package of this stage is proven with the three pseudo-languages in a test
build. A release build shows nothing of the language setting until it holds an enabled language: the Language
row, its command and the terminal's action do not exist while `LanguageRegistry.HasChoice` is false
(`UI_AND_PLATFORMS.md` §1.1).

**New messages of this stage** never stood in the code as literals, so no rewriter names them. Each is written
by hand into the catalog of its component, in the area of the file that uses it (`CONVERSION_RULES.md` §8.4 has
the rows of the new files), with the name this plan gives where it gives one and otherwise the name that
`TOOL name "<English text>"` prints, and with its role, note and limits like any message. The English texts
are the ones this plan and its appendices quote; where a text is not quoted, the package's table says so and
the implementer does not invent one. **Where evidence is kept:** a receipt is a Markdown file under
`docs/validation/localization/`; pictures, layout reports and frame grids are build output under `artifacts/`
and are not committed: the receipt names each such file with its SHA-256 and the commit it was made from, and
the run that made it (the command line), so that it can be made again.

**L-C1 Language setting, Preview offer, restart**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §1 |
| Changes | `LanguageRegistry.HasChoice` and `Loc.Resolve`. `Loc.Decision` has existed since L-A4 (§4.4, §4.7.6); the first UI readers of `UiLanguage.Reviewers`. L-A2 supplies the registry field and property (`CATALOG_FORMAT.md` §10.1). Desktop: the Language row in `SettingsDialog` (Appearance page, first row; a combo box applied with OK), with its icon, its extra item for a stored value without an item and its read-only states (`UI_AND_PLATFORMS.md` §1.1, §1.2, §1.4); the command `app.language` with the four texts given there, registered only when `HasChoice`; `LanguageChoiceFile.Update` (§4.7.4) when OK is pressed with another selection, and the notification when it fails; the restart prompt as an overlay dialog after Settings has closed; `AppRestart` (§4.7.7) with its call at the end of the `Exit` handler of `App.axaml.cs`; the option `--restarted-from <process ID>` in `StartupOptions` (consumed by `Program.Main`, which waits up to 10 seconds for that process to exit before the single-instance check; not forwarded); the language offer card (`LanguageOfferCard` in `MainWindow.axaml`, `LanguageOfferViewModel`, `MainViewModel.LanguageOffer`; `UI_AND_PLATFORMS.md` §1.3); the notice for a stored language that this version does not include; the language line in `AboutDialog`; the two lines in `DiagnosticsBundle`'s `environment.txt`. Terminal: the action "Language…" beside "Theme…" in `LocalTerminalSession.Actions.cs` and its page (new, `LocalTerminalSession.Language.cs`; `UI_AND_PLATFORMS.md` §1.7), which updates `language.json` and shows the restart sentence; the start notices for the offer and for a disabled stored language (§5.9 there) and their records. Until L-C6 and L-C8 exist, the two questions this package asks of them have their answers built in: the list and the card treat every language as covered by a font, and the terminal's page and offer treat every language as one the terminal can show; L-C6 and L-C8 replace those two calls and add the test methods that depend on them (`TESTS.md` §5.2, §9). The screenshot tool gets the scenes `scene:language-offer` and `scene:restart-prompt` (`TESTS.md` §5.1) |
| Tests | App.Tests `LanguageSettingTests` (the list's content and order; Preview mark; the row is read-only when elevated; choosing writes the file and nothing else; with an override in force the row names it and offers no restart), `PreviewOfferTests` (the card survives a later notification and Escape; "Use" stores the language, "Keep English" stores `en`, the close button stores no choice, and each records the offer for the desktop only; nothing is recorded when FileCat ends with the card open; never for a Reviewed or a stored language), `RestartFlowTests` (refused with a running job and with an unsaved editor, naming which; the new process gets `--profile`, `--data`, `--analysis-scratch` and `--new-instance` as given, plus `--restarted-from`, and no location, `--reset-layout` or `--ui-language`; the workspace is saved first); Terminal.Tests `LanguagePageTests`; `L10N-TESTS` `LocResolveTests` (new) and one renamed method of `LanguageSelectionTests`, `Test_language_is_selected_by_an_explicit_input_or_the_stored_choice_and_never_by_the_system_list`; the other methods of `LanguageChoiceFileTests` and `LanguageSelectionTests` are L-A4's and are only run again |
| Commands | `BUILD`; the `TEST` lines for these classes; `SHOTS en artifacts/l10n/shots/L-C1-en` and `SHOTS qps-plocm artifacts/l10n/shots/L-C1-plocm`, each with `--commands` naming `app.settings` and `app.language` and with the two scenes |
| Evidence | From those two runs: the pictures of the Settings page with the row, of the offer card and of the restart prompt (in the English run the card offers `qps-plocm`, a right-to-left language inside the English window; in the `qps-plocm` run it offers `qps-ploc`) |

**L-C2 Texts FileCat does not own**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §4.3 |
| Changes | `LocalizedApplication` with its members, and the calls of `Install` and `Configure` in the six application classes (`RIGHT_TO_LEFT.md` §2.1 has the declarations, the table of classes and the place of each call). In this package `Install` sets the 33 Fluent string resources from the area `Fluent` of `FileCat.App` (names, roles and where the English texts come from: `UI_AND_PLATFORMS.md` §4.3) and `ApplyTo` does the same for one element; `Configure` returns the builder unchanged. L-C5 adds the direction style, its resource and `MirroredKeys` to `Install`, and L-C6 the font fallbacks to `Configure`. macOS: `App.BuildMacMenu` and its attachment (§4.3 there); the items Avalonia adds itself stay (known limitation K-2). Terminal: nothing to change if the audit test passes |
| Tests | App.Tests `FluentTextOverrideTests`, `LocalizedApplicationTests`, `MacMenuTests` (`TESTS.md` §5.2); Terminal.Tests `TerminalGuiTextAuditTests` (§9 there) |
| Commands | `BUILD`; the `TEST` lines for these classes |
| Gates opened | G-EX7-MAC (what the macOS menu and panels show in a signed bundle with localizations), `TESTS.md` §12 |

**L-C3 Desktop layout: main window, key bar, menus, panels**

| | |
|---|---|
| Goal | No text of the main window's chrome or its menus and other non-dialog popups is cut or overlaps, in any pseudo-language, at the sizes of `UI_AND_PLATFORMS.md` §2.1 |
| Changes | Package L-A9 supplies the layout report (`TESTS.md` §5.1). Apply the rules of `UI_AND_PLATFORMS.md` §2.2 to the scope of `-Scope Main`. This covers `MainWindow`, `PanelView`, the key bar (R-L9), menus (the application resource `FlyoutThemeMaxWidth` = 720, R-L10), the menu bar (R-L13 and `MainWindow.FitCommandSearch`), toolbars, tabs, the file list's column minimums (R-L8), the Operations view's action buttons, the quick-search row and the notification's button row (R-L2). Write `tests/FileCat.Screenshots/trim-places.txt`, add `place` to the layout report and `LayoutReportedText`, and give each viewer's status row an `x:Name` (§2.4 there). Assign overlay cards and their popups to L-C4 even on the main window. |
| Tests | Text has no real width in `tests/FileCat.App.Tests`, whose headless platform draws nothing; every test that measures text is in `tests/FileCat.Rendering.Tests`, which draws with Skia: `LayoutReportTests` (from L-A9, with one new method for `place`), `MenuBarTests`, `MenuWidthTests.Menu_popup_is_capped_at_720`, `MenuWidthTests.Header_trims_with_an_ellipsis_at_the_menu_width_limit`, `ColumnWidthTests`, `OperationsStripTests`, `WrapRowTests`, `KeyBarLabelTests`, `TrimmedTextTests` (`TESTS.md` §5.1). Rule R-L1 has no test of its own: the sweep is its check |
| Commands | `BUILD`; the `TEST` lines; and, with `-Scope Main -Out artifacts/l10n/layout/L-C3`, the four calls of `eng/validation/Invoke-LayoutSweep.ps1` that make the rows of §2.1 there: `-Languages qps-ploc,qps-ploca,qps-plocm -Sizes 640x420,1280x720,853x480`; `-Languages qps-ploc -Sizes 1280x720 -LargestFonts`; `-Languages qps-ploc -Sizes 1280x720 -Theme "DOS Commander"`; `-Languages qps-ploc,qps-ploca,qps-plocm -MinSize`. Each exits with 0 when the scope has no finding |
| Evidence | From those calls before the package's first change and after its last: the number of flags per picture (`findings.tsv`) |
| Gates opened | G-EX9-NATIVE (the report's findings confirmed on real windows at 150 % and 200 % scaling) |
| Stop | A layout that cannot hold its text by any rule of §2.2 at 640 × 420 (the answer is then a product decision: a larger minimum size, or a shorter text limit for that message) |

**L-C4 Desktop layout: dialogs and tool windows**

| | |
|---|---|
| Goal | Every FileCat dialog, including main-window overlays, and every tool window holds its text at the sizes in `UI_AND_PLATFORMS.md` §2.1, including its owner's minimum. |
| Changes | Apply `UI_AND_PLATFORMS.md` §2.2 to the builders in [DIALOG_COVERAGE.md](localization/DIALOG_COVERAGE.md). Add `Placeholder` and its attached property (R-L12), the option wrap panels (R-L6), the fixture scenes and branch assertions, `TOOL inventory --dialogs`, and the required manifest and report fields. |
| Tests | App.Tests `PlaceholderTests`, Rendering.Tests `DialogLayoutTests` and the manifest/census reconciliation of `-Check DialogCoverage` (`TESTS.md` §5.1). |
| Commands | Run `BUILD` and the `TEST` lines. Run `TOOL inventory --dialogs`, then the four L-C3 sweep calls with `-Scope Other -Check DialogCoverage` and distinct output folders under `artifacts/l10n/layout/L-C4` for standard, largest fonts, fixed-width theme and minimum size. Run the same fixture presets before and after the layout changes. |
| Evidence | Record before/after flags per picture and the source census. The final coverage report includes an owner, checkpoint, assertion result and matching English picture for each required app-owned branch/preset. Link the native rows to their specified test and disposition. Record scene counts and runtime. |
| Gates opened | G-EX9-NATIVE runs the native checks in DIALOG_COVERAGE §5. |
| Stop | As L-C3 |

The release gate, not a merge request, runs `PseudoLayoutTests`: the sweep for English, `qps-ploc`, `qps-ploca` and
`qps-plocm` in both scopes at the sizes of §2.1 there; it fails on any flag that the English report lacks, outside
the places of §2.4 there.

**L-C5 Right to left on the desktop**

| | |
|---|---|
| Goal | `RIGHT_TO_LEFT.md` §2 to §6 |
| Changes | `LocalizedApplication.Install` adds the application-level direction style with its resource and installs `MirroredKeys` (`RIGHT_TO_LEFT.md` §2.1, §6: every application object that calls it mirrors, the start-up alert's included); `UiDirection` as declared there. Each drawn control of §3 there sets `FlowDirection.LeftToRight` on itself; `FileListControl`, the picture tiles and `PathLine` implement the mirrored geometry of §3; every text box gets its content kind (§2.4 there, with the work list by search pattern and the placeholder rule in `Placeholder.Set`); the dragging code uses `UiDirection.BoundsIn` and the strip's logical axis, and `DockLayer` is left to right (§2.5 there); the physical `TextAlignment` values become `Start` or `End`, and inside an element that is set left to right `UiDirection.StartOfWindow` or `EndOfWindow` (§2.3 there); `CommandIcons` gets `MirrorInRightToLeft` and the shapes of §4 get their hosts; `ReportWindow` shows a recorded document left to right (§2.2 there); the message box of `DesktopAdmission.ShowRefusal` gets the right-to-left flags. The layout report gains the member `contentKind` for a text box, and `Invoke-LayoutSweep.ps1` the check `-Check ContentKinds` (`TESTS.md` §5.1) |
| Tests | App.Tests (structure): `MirroredWindowTests`, `MirroredDragTests`, `MirroredKeyTests`, `MirroredIconTests`. Rendering.Tests (pixels): `DrawnControlDirectionTests`, `IsolationRenderTests` (`TESTS.md` §8.1 has the methods and the table of controls) |
| Commands | `BUILD`; the `TEST` lines; `Invoke-LayoutSweep.ps1 -Languages qps-plocm -Sizes 1280x720 -Check ContentKinds -Out artifacts/l10n/layout/L-C5` |
| Evidence | The test results; from that run the pictures of the main window, Settings, the Copy dialog, the viewer, the hex editor, a comparison window and Disk usage, with these six points checked by eye and noted in the receipt: the panels are at their sides; the Name column is at the right; no glyph, picture or chart is a mirror image (the Latin sample names are readable); F1 is at the left of the key bar; the path line reads left to right at the right end of its row; the vertical scroll bars are at the left |
| Gates opened | G-RTL-HE (the checks that need a Hebrew reader, `TESTS.md` §8.4), G-RTL-TITLEBAR (the native title bar's direction on each system) |
| Stop | A drawn control whose mirrored geometry cannot be made correct by the rules of §3 there |

**L-C6 Fonts**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §2.6 and §8.4 |
| Changes | `FontFallbackPlan` and `FontCoverage` as declared in §2.6 there; the plan's use in `LocalizedApplication.Configure`, which merges it with the existing Linux default family into one `FontManagerOptions`; the two calls of `FontCoverage.Covers` that L-C1 left with a built-in answer (the Language list and the offer card), the missing-font notice with its two messages, its three cases and the member `fontNoticeShown` of `language.json` (`LanguageChoice.FontNoticeShown`, `LanguageChoiceEdit.AddFontNotice`, both reserved in L-A4); the font lines of §8.4 there in all three recipes: the Debian `Suggests` in `eng/package-linux.sh`, the two `Suggests` lines in `eng/fedora/filecat.spec`, and `optdepends` in `eng/aur/filecat-bin/PKGBUILD` with its `.SRCINFO` |
| Tests | App.Tests `FontFallbackPlanTests`, `FontCoverageTests`, and the two methods that this package adds to `LanguageSettingTests` and `PreviewOfferTests`; `L10N-TESTS` `PackagingFontLinesTests` (`TESTS.md` §5.2) |
| Commands | `BUILD`; the `TEST` lines; `STARTUP` before and after, for the cost of the installed-family question |
| Gates opened | G-EX4-FONTS (rendering on each system with and without the font packages), `TESTS.md` §12 |

**L-C7 Command search, sorting, access keys, accessible names**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §3, §4 and §6 |
| Changes | `CommandSearchMatcher` (new, in `src/FileCat.Core/Commands/`) and its use by the desktop's `CommandSearch.Rank` and the terminal's `TerminalFuzzy.Filter`, each of which keeps its own rule (§6 there: both languages searched, folding, scripts without word beginnings, the order of results, the result line with `Core.Lists.TitleWithEnglish`); the baseline fixture of §6 is written in the package's first commit. Access keys: nothing at call sites; the formatter's rule for messages with `mnemonics` exists since Stage A (§3.1 there), and this package adds the macOS rule's test and the pseudo-language checks. **Isolates and the places that remove them, in one commit:** `Program.Main` of the desktop sets `Loc.IsolationEnabled` before `Loc.OpenProfile`, and so do the elevated helper's entry point (its consent dialog is a window; every text it writes into its result file passes `TextDirection.StripIsolates`, because a requester without a window may show it), the two screenshot tools and the module initializers of `tests/FileCat.App.Tests` and `tests/FileCat.Rendering.Tests`; in the same commit: (1) `TextClipboard.SetTextAsync(IClipboard clipboard, string text)` (new, `src/FileCat.App/Services/TextClipboard.cs`), which strips isolates and is the only caller of `IClipboard.SetTextAsync` (about 30 calls in 20 files change to it [code]; analyzer rule A-18 keeps it so); (2) every writer of a report or export that sends rendered text to a file or a stream passes each line through `TextDirection.StripIsolates` at its one line-writing function (the Core writers of §4.12.4, and of the nine text-file writes of `src/FileCat.App` [code] those that write rendered text: the report window's save, the operation report, the two of `OperationDialogs.cs` and the bulk-rename list); HTML writers use `TextSegments.ToHtml`; (3) accessible text: the formatter renders the three accessibility roles without isolates (a flag of the message, `CATALOG_FORMAT.md` §10), a name that repeats a visible text is set through `AccessibleText.From(text)` (new, `src/FileCat.App/Controls/AccessibleText.cs`: `AccessKeys.Strip` and `TextDirection.StripIsolates`), and `IsolateFreeNames` (new, `src/FileCat.App/Services/IsolateFreeNames.cs`, installed by `LocalizedApplication.Install`) covers the names Avalonia derives from a control's own text: class handlers for the changes of `TextBlock.TextProperty`, `ContentControl.ContentProperty` and the `Header` properties of `HeaderedContentControl`, `HeaderedItemsControl` and `HeaderedSelectingItemsControl` set `AutomationProperties.Name` to the stripped text when the new text holds one of U+2066 to U+2069 and the control has no name of its own, and clear it again when a later text holds none. Logs need no such place: English text is rendered without isolates (§4.5). `Invoke-LayoutSweep.ps1` gains the checks `-Check Names`, `-Check AccessKeys` and `-Check Isolates` (`TESTS.md` §5.1, §8.2, §10) |
| Tests | Core.Tests `CommandSearchMatcherTests`; App.Tests `CommandSearchLanguageTests`, `AccessKeyTests`, `AccessibleNameTests`, `BoundaryIsolateTests`; Terminal.Tests `ActionFilterLanguageTests`; Rendering.Tests `AccessKeyRenderTests`; `L10N-TESTS` `AccessKeysTests` (the macOS method) and `AnalyzerTests` (rule A-18) (`TESTS.md` §5.2, §8.2, §10) |
| Commands | `BUILD`; the `TEST` lines; `Invoke-LayoutSweep.ps1 -Languages qps-ploc -Sizes 1280x720 -Check Names,AccessKeys -Out artifacts/l10n/layout/L-C7` and the same with `-Languages qps-plocm -Check Names,Isolates` |
| Gates opened | G-EX8 (screen readers), G-EX6-KEYS (access keys under each layout) |

**L-C8 Terminal: widths, undisplayable languages, Hebrew**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §5 and `RIGHT_TO_LEFT.md` §7 |
| Changes | `TerminalLanguage` and the new members of `TerminalModes` as declared in `UI_AND_PLATFORMS.md` §5.5, with the variable `FILECAT_RTL`, which `DetectRightToLeft` reads first, and the Help page's sentence about it. `RunSession` calls `Loc.OpenProfile(settingsDirectory, TerminalLanguage.CanShow)` after `TerminalLookHost.Start` and before it creates the session; the session shows the start notices of §5.9 there, and the language page and the offer use `TerminalLanguage` in place of the built-in answer that L-C1 left. Row output goes through `TextSegments` and `TerminalUnicode.VisualOrder` for a right-to-left language, by the rules and worked rows of `RIGHT_TO_LEFT.md` §7. The layout rules of §5.10 there: label columns sized by their widest label, `cells` on the headers of fixed columns, `WordWrap` for the texts of rule T-L4. The terminal's layout report (§5.10 there). The scenarios are those of `TerminalScenarios.cs` as Stage B left them; this package adds none |
| Tests | Terminal.Tests `TerminalLanguageTests`, `HebrewRowTests`, `WideTextTests`, `TerminalLayoutReportTests`, the two methods this package adds to `LanguagePageTests`, and `HintRowTests` of L-B12 again with `qps-ploca` and `qps-plocm` added to its languages; `TerminalPseudoLayoutTests` (`TESTS.md` §8.1, §9: with the pseudo-languages in every merge request, with the enabled languages in the release gate) |
| Commands | `BUILD`; the `TEST` lines; `FRAMES qps-ploca artifacts/l10n/frames/L-C8-ploca` and `FRAMES qps-plocm artifacts/l10n/frames/L-C8-plocm`, each with the layout report |
| Evidence | The two reports' counts: no T-L1 or T-L4 finding, no cut without the cut mark, and the number of T-L5 cuts |
| Gates opened | G-EX5-TERMINALS (the rows of `UI_AND_PLATFORMS.md` §5.8; this package runs the Windows Terminal row on the Windows virtual machine and the VTE row on the Linux one by the procedure of `TESTS.md` §12, and enters in `CheckedForRightToLeft` each terminal whose row passed; the package is done with either result, and a row that failed or could not be run stays open), G-EX5-CONSOLE |
| Stop | A page with no free row for a text of rule T-L4 at 80 × 24 (§5.10 there) |

**L-C9 Keyboard**

| | |
|---|---|
| Goal | `FORMATTING.md` §11, `UI_AND_PLATFORMS.md` §3.3, §3.4 and §5.4, decision D-L57 |
| Changes | `lang/keynames.json` tables for the eleven languages (drafted in `FORMATTING.md` §11.3, with the spoken names and their fallback; a table is data and needs no registered language), with the `terminal` names of §11.1 there; `MenuKeyText` with its two attached properties and `Themes/MenuItemTheme.axaml`, the copy of the Fluent menu item theme with its three changes, its first-line comment and its notice row, merged in `App.axaml` (`UI_AND_PLATFORMS.md` §3.3); `QuickSearchInputClient` with pre-edit text and `TabViewModel.QuickSearchPreedit` (§3.4 there); the use of layout twins in `LocalTerminalSession.OnKeyCore` under `LettersIgnoreCase` (§5.4 there; the twin data of `ru`, `uk` and `he` goes into their registry entries with package L-D1, which creates them, so until then the product has no twin and the tests use the fixture registry); the default gesture of `CommandIds.ReviewMarks` changes from `Ctrl+Alt+M` to `Ctrl+Shift+M` in `CommandRegistry.CreateDefault`. The layout report gains the member `acceleratorKey` for a menu item, and `Invoke-LayoutSweep.ps1` the check `-Check MenuKeys` |
| Tests | `L10N-TESTS` `KeyNamesTests`; App.Tests `MenuKeyTextTests`, `MenuItemThemeTests`, `QuickSearchCompositionTests`; Terminal.Tests `LayoutTwinTests`; Core.Tests `DefaultGestureTests`; App.Tests updates `FileListAutomationTests` from the old chord and asserts the main and Find resolvers and macOS alias (`TESTS.md` §3.2, §5.1, §5.2, §9) |
| Commands | `BUILD`; the `TEST` lines; `Invoke-LayoutSweep.ps1 -Languages qps-ploc -Sizes 1280x720 -Check MenuKeys -Out artifacts/l10n/layout/L-C9` |
| Gates opened | G-EX6-KEYS |
| Note | The changed default is listed in the release notes (§7.5.4). A saved key map holds only the commands a person rebound [code: `Keymap` takes a command's default gestures when the settings have no entry for it], so a person who rebound the command keeps their binding and everyone else gets the new default |

**L-C10 Console text before the screen**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §5.7, decision D-L55 |
| Changes | `ConsoleText` as declared in §5.7 there, with the language and the encoding by that section's table. Every text for people that an entry point of the desktop or of filecat-tui writes to the console goes through it: the calls of `Console.Out`, `Console.Error`, `Console.Write` and `Console.WriteLine` in the files of the areas `Entry` and `Startup`, outside the worker members (`CONVERSION_RULES.md` §9.5). `--version` is unchanged. The elevated helper writes no console text for people. Analyzer rule A-18 reports a console write of a catalog text anywhere else. The probe program of `TESTS.md` §1 gets the mode `console` |
| Tests | `L10N-TESTS` `ConsoleTextTests` (the methods of `TESTS.md` §9) and `AnalyzerTests` (rule A-18) |
| Commands | `BUILD`; the `TEST` lines |
| Gates opened | G-EX5-CONSOLE (a real console window with an OEM code page) |

**L-C11 Platform integration**

| | |
|---|---|
| Goal | `UI_AND_PLATFORMS.md` §7 to §9: the generated installer and system files carry every language that is admitted for the file's kind (decision D-L41; `CATALOG_FORMAT.md` §7.1, field `admit`). None is admitted until a language's `FileCat.Setup` and `FileCat.System` components are Reviewed and its gate row has passed; the tests run on the fixture registry, in which German and Hebrew are admitted for every kind. The bundle's declaration has its own rule (§9.1 there) |
| Changes | What L-B16 left for this package: everything that is more than English. `setup`: `Languages.iss` with one `[Languages]` entry per admitted language and its message files; the `[InstallDelete]` lines for the qualified shortcut in every admitted language (§7.3 there, including its historical names and the English baseline); the option `--admit` with the marker file `TEST-ONLY.txt` (§7.6 there); per-language `WinVersionTooLowError`; the verification of existing uninstall dialogs and standard Hebrew pages in §7.4 there; the check of the manifest member `VendoredLanguageFiles` in `eng/Compile-WindowsInstaller.ps1` (an empty list checks nothing; the vendored Chinese file itself arrives with its language, in L-D1). The installed native programs get the enabled languages without a change of their build files: a header holds every language that the registry enables (§4.10). `system` (§7.5, §8 and §9.1 there say what each kind writes and how the scripts use it): the new desktop-entry key `Keywords` with its English value, a new English text, and the `GenericName[xx]`, `Comment[xx]`, `Keywords[xx]` lines; AppStream `xml:lang` elements; `eng/apt/dep11.py` accepts and emits translated texts, and `eng/apt/test_dep11.py` follows it; the kinds `bundle-languages` and `infoplist`, with which `eng/package-macos.sh` writes `CFBundleDevelopmentRegion`, `CFBundleLocalizations` and the `.lproj` folders before `codesign`; the winget fragments, from which `eng/winget/New-FileCatManifest.ps1` writes the locale manifests beside the default one and `Test-FileCatManifest.ps1` checks them; the polkit policy with `xml:lang` elements. The Linux files are generated into the staging folder of `eng/package-linux.sh`, which also puts the metainfo file into the tarball; `eng/fedora/filecat.spec` installs both files from the tarball and `eng/fedora/build-rpms.sh` stops copying the repository's metainfo file (§8.2 there) |
| Tests | `L10N-TESTS` `SetupFilesTests` and `SystemFilesTests`: the methods that `TESTS.md` §4.4 gives to this package; `python3 -m unittest eng/apt/test_dep11.py`; the packaging scripts' own checks (§7.5.5) |
| Commands | `BUILD`; `L10N-TESTS`; the packaging scripts run in CI |
| Gates opened | G-EX11-COMPILE (the installers run: language detection, `/LANG`, the uninstaller, a silent install, the Hebrew pages; the installed native programs show their refusals in an installed language), G-EX12-GUI, G-EX13-GUI, G-POLKIT (the largest consent prompt per language). G-STORE (the Store's language declaration) is opened by package L-W4 in Stage W; this package leaves `en-US` the one declared package language |
| Note | This package generates files and submits nothing to any distribution channel. Submitting is the owner's act, and each channel's policy on AI-drafted text is checked then (prompt §6.21; `SOURCES.md` §8) |

**L-C12 Next-language proof**

| | |
|---|---|
| Goal | Decision O-2 is shown to hold |
| Changes | In MR-C4, as this package's one commit: the scenes `scene:counts-<n>` of the screenshot tool for n = 0, 1, 2, 3, 6 and 10 and the terminal scenarios `counts-<n>` for n = 0, 1, 2, 3, 4 and 6 (`TESTS.md` §5.1, §9), which mark that many files and so show the status row's count message in every plural category of any language; they are tooling and run for every language from then on. Add `scene:file-menu` and generic `CatalogProofTests` for the supplied category fixture (`TRANSLATION_GUIDE.md` §§10.5–10.6). Then, on a throwaway branch `l10n/proof-cy`, cut from that commit (never merged, deleted afterwards): follow `TRANSLATION_GUIDE.md` §10 to add Welsh (`cy`, state `test`): the registry entry with its six plural categories, `lang/cy/STYLE.md`, the Welsh forms of the glossary terms that the proof set's texts hold, `sync`, and hand-written Welsh texts for the proof set (§10.5 there, which names the messages by rule). Welsh is registered on that branch only |
| Tests | On the branch: `BUILD` as a test build; `TOOL validate --language cy` reports no error (an entry without a translation is not an error for a `test` language, and the glossary has no term for it); `L10N-TESTS` (`TestLanguageTests` asks for the three pseudo-languages, not for a count); `SHOTS cy artifacts/l10n/shots/proof-cy --scenes counts-0,counts-1,counts-2,counts-3,counts-6,counts-10`; `FRAMES cy artifacts/l10n/frames/proof-cy`; `SHOTS cy artifacts/l10n/shots/proof-cy-menu --scenes file-menu --access-keys`; `TEST FileCat.Localization.Tests CatalogProofTests` with `FILECAT_PROOF_LANGUAGE=cy` and the proof TSV, and the platform generator fixture runs in `TRANSLATION_GUIDE.md` §10.5. |
| Evidence | `git diff --stat <the commit the branch was cut from>...l10n/proof-cy` shows changes under `lang/` only; the independently expected six forms from `CatalogProofTests`, the actual desktop and terminal count captures including the desktop's unchanged empty-zero state and the terminal's zero count, the File menu access keys and the fixture generator outputs; the same `git diff --stat` for the commit of L-A8 that added the pseudo-languages |
| Stop | Any file outside `lang/` has to change on the branch |

#### Stage D: translations

A merge request of this stage holds files under `lang/` (translation files, ledgers, second-pass records, sample
files, the glossary, the registration list, style guides), its receipts and ledger rows under
`docs/validation/localization/`, and what its package's table names beside that. Every commit of the stage is
made with a sign-off line (`TRANSLATION_GUIDE.md` §9.5). A package that lands in several merge requests has
one receipt file, to which each merge request adds its sections, and its ledger rows are In progress until
its last part (§8).

**L-D1 Glossary and style guides in the repository**

| | |
|---|---|
| Goal | The glossary's terms, the style guides and the eleven languages are in the repository, with nothing translated yet |
| Changes | Data, no tool code (the code of rule V-12 is L-A8's). The terms of `GLOSSARY.md` §3 and §4 in `lang/glossary.json` by the rules of its §1: the IDs by the stated rule, `stemCut`, no explicit stems, the seed `enNot` values; the seed terms of its §2 that no English text of the catalogs holds are taken out of the do-not-translate list, and the receipt lists them. `eng/localization/glossary.schema.json`. `lang/STYLE.md` and one `lang/<language>/STYLE.md` per language, with the content that `TRANSLATION_GUIDE.md` §5 states. The eleven entries of `CATALOG_FORMAT.md` §7.5 in `lang/languages.json`, with their layout twins and typography data. `lang/zh-Hans/inno/ChineseSimplified.isl` with its row in `THIRD-PARTY-NOTICES.md` and its entry under `VendoredLanguageFiles` (`UI_AND_PLATFORMS.md` §7.2). `sync` then creates the empty translation files |
| Tests | `L10N-TESTS` `GlossaryTests` and `StyleGuideTests` (`TESTS.md` §7) |
| Commands | `BUILD`; `L10N-TESTS`; `CHECKS` |
| Done | `CHECKS` pass with eleven empty languages (every message Missing, no error) |

**L-D2 Drafts: tier A and safety-critical messages** and **L-D3 Drafts: tiers B and C**

| | |
|---|---|
| Goal | Every message has a draft in every language, by the workflow of `TRANSLATION_GUIDE.md` §7 |
| Changes | Translation files, second-pass records, and the glossary entries that the drafts add (§7.3 there, rule 1). L-D2, one part per language (`L-D2-<language>`): steps 0 to 3 of §7.1 there, which are the seeds, the components `FileCat.Setup`, `FileCat.System` and `FileCat.Native`, every `safety` message with its second pass, and tier A (about 25,000 source words per language). L-D3, one part per language and component group (`L-D3-<language>-<group>`; 44 parts, each its own commit, in the default single drafting merge request of §7.4): step 4 for the group. The groups are `core` (`FileCat.Core`), `app` (`FileCat.App`), `terminal` (`FileCat.Terminal`) and `libs` (`FileCat.Application`, `FileCat.Archives`, `FileCat.Platform.Windows`, `FileCat.PrivilegedHost`, `FileCat.Remote`, `FileCat.Recovery`). The English-only component `FileCat.ShellHost` has no translation files and is not drafted (`CONVERSION_RULES.md` §8.6) |
| Tests | After every batch `TOOL validate --language <id>`: no error. For each `safety` entry a valid line in `lang/<language>/SECOND_PASS.tsv`. After each step `TOOL stats --language <id> --consistency`. **Exit of L-D2 for a language:** `TOOL stats` shows no Missing message in the three system components, among the `safety` messages and in tier A, apart from individually recorded undraftable entries. **Exit of L-D3 for a language:** `TOOL stats` shows no Missing message apart from recorded undraftable entries, and these two runs have completed, with their findings listed in the receipt: `eng/validation/Invoke-LayoutSweep.ps1 -Languages <id> -Sizes 640x420,1280x720 -Out artifacts/l10n/layout/<id>` on Windows, and `FRAMES <id> artifacts/l10n/frames/<id>` with the report plus the targeted release-trait terminal checks of `TESTS.md` §§7, 9. A finding of these runs does not hold L-D3 back and is not answered by a shorter translation (decision D-L47): it shows a case that the layout rules of Stage C missed, is fixed by a change of that kind in an ordinary merge request with the whole matrix, and keeps the language from being enabled until then (§7.5.3) |
| Evidence | Per language: messages and words by state and tier, validation warnings by rule, the consistency list's size before and after, the findings of the two runs, the messages that could not be drafted, and the time and tokens used beside the estimate of EX14 |
| Stop | More than one message in a hundred of a language cannot be drafted without an error in three attempts (the cause is then systematic); or a `safety` message fails its second pass three times: the package asks the owner, with the message and its back-translations, and goes on with the rest |
| Note | MR-D2 changes only language data and receipts and runs `producer-policy` and `localization`. Its merge starts one whole-matrix run on `main` (§7.4). MR-D3 is reserved for a requested split. |

**L-D4 First reviewed language**

| | |
|---|---|
| Goal | The review workflow of `TRANSLATION_GUIDE.md` §8 works end to end on one language (the one whose reviewer is available first; open question Q1) |
| Changes | The two sample files and their frozen population snapshots, drawn and committed when the review begins (§8.2 there); the reviewer's edits to the language's translation files, with the verdicts in the sample files; the ledger commit (`TOOL review record`, §8.4 there); then, in the same merge request, the language's `state` becomes `reviewed`, its `reviewers` are named, and the kinds of platform file whose gate has passed for it are entered under `admit` (`CATALOG_FORMAT.md` §7.1) |
| Conditions for `reviewed` | All of these, each with its proof: (1) no Missing message, and the three system components, every `safety` message and tier A fully Reviewed (`TOOL stats --language <id>`); (2) both samples accepted (`TOOL stats --language <id> --samples`); (3) no finding in a Reviewed entry (`TOOL validate --language <id> --reviewed-only` prints the count 0) and no open review note on a `safety` or tier A message (`TOOL stats --notes`); (4) the two runs of L-D3's exit without a finding for the language; (5) `TOOL validate --promotion --language <id>`: no error (rule V-15 and zero pending review drift); (6) `CatalogCompletenessTests.Safety_entries_have_a_valid_second_pass_line` selected as a release test for this language after all human edits. (7) for Chinese gate G-EX4-FONTS, passed with a reader of Chinese, and for Hebrew gate G-RTL-HE (`TESTS.md` §8.4) |
| Tests | The seven proofs above, in the receipt; `L10N-TESTS`; the whole matrix on the merge request, because the language enters the generated installers and system files as soon as it is enabled (package L-D6, or at once for a language that already is) |
| Stop | The sample of a tier fails its threshold or its exact recorded draw is missing: the full tier is reviewed before promotion. Maintain the snapshot of what passed. |

**L-D5 Contribution rules**

| | |
|---|---|
| Changes | `CONTRIBUTING.md` from the draft in `TRANSLATION_GUIDE.md` §9.1, and `docs/TRANSLATING.md` by the outline and the reference rule of its §9.2 |
| Tests | `L10N-TESTS` `DocsLinkTests` (`TESTS.md` §7) |
| Done | Both documents exist and the test passes |

**L-D6 Release documents; languages enabled**

| | |
|---|---|
| Goal | The languages that meet their criteria are enabled, and the documents say what ships |
| Sequence | (0) Upkeep first, on the branch of MR-D-F: `sync`, then the steps of `TRANSLATION_GUIDE.md` §9.5 for every language (a draft for each entry that English changes since the language's drafting left Missing or Needs review, and the second pass for each changed `safety` text), so that every language meets §7.5.3 on the commit that is released. (1) On the branch of MR-D-F, with the languages still disabled, in a test build (which embeds them): the release-gate runs of `TESTS.md` §14 that need no enabled language: the layout sweeps and terminal runs for the pseudo-languages and for every drafted language, the scans of §8.2 there, and `CatalogCompletenessTests` with `Gate=release` and `FILECAT_COMPLETENESS_ALL=1`. (2) Each language that meets §7.5.3 gets `"enabled": true`, in one commit. (3) With the release form of that commit: `Measure-Startup.ps1` for the languages of `TESTS.md` §13, `Measure-Lookups.ps1`, the per-language start checks, the per-form installed/download comparisons and the count of files to sign (§7.5.5), and both rollback builds (§7.5.6). (4) A language that fails its own start or layout check is disabled with the reason and the language checks are repeated for the enabled set. A shared rollback, size, signature-inventory or mechanism-budget failure stops MR-D-F. Record the differences by package form and language and obtain a plan revision or owner allocation decision before resuming. (5) The documents of §7.5.7 and the release notes' sections (§7.5.4), written from the registry as it then stands |
| Tests | Every row of the release gate in `TESTS.md` §14, run on the head of MR-D-F: on the workstation and the test machines for the sweeps, measurements and start checks, and in the merge request's whole matrix for the packages that CI builds (unsigned). The release process repeats the release gate for each candidate; that is the candidate's own check and no part of this package |
| Done | The ledger shows Passed for every requirement of the enabled languages, and every open gate is listed with its default |

### 7.4 Merge requests

| Merge request | Packages | CI |
|---|---|---|
| MR-A1 | L-A6, L-A1, L-A2, L-A3 | full, together with MR-A2 |
| MR-A2 | L-A4, L-A5, L-A7, L-A8, L-A9 | full, together with MR-A1 |
| MR-B1 | L-B1 | full |
| MR-B2 | L-B2, L-B3 | full |
| MR-B3 | L-B4, L-B5 | full |
| MR-B4 | L-B6, L-B8 | full |
| MR-B5 | L-B7 | full |
| MR-B6 | L-B9, L-B10 | full |
| MR-B7 | L-B11, L-B15 | full |
| MR-B8 | L-B12, L-B13, L-B14 | full |
| MR-B9 | L-B16 | full |
| MR-C1 | L-C1, L-C2, L-C6, L-C7, L-C9, L-C10 | full |
| MR-C2 | L-C3, L-C4 | full |
| MR-C3 | L-C5 | full |
| MR-C4 | L-C8, L-C11, L-C12 (its tooling commit and its evidence), in that order | full |
| MR-D1 | L-D1, L-D2, L-D5 | full (it adds test classes and documents and registers eleven languages in every test build) |
| MR-D2 | L-D3 for all eleven languages, retaining its individual part commits and receipts | `producer-policy` and `localization` |
| MR-D3 | Reserved if the owner elects to merge a completed portion of L-D3 separately. Outside the default total. | `producer-policy` and `localization` |
| MR-D-R | L-D4, one per reviewed language | full (the language enters the generated installers and system files) |
| MR-D-F | L-D6 | full, and the release-gate runs |

**Bundling.** The owner asked on 2026-12-22 for as little work on GitLab's runners as possible (§9.2.1). The rows above are
the smallest units. Finished units go into one merge request as far as the two-day limit of D-L27 allows, and MR-A1 and
MR-A2 go together. `STARTUP` is still measured for each unit, and the ledger names the units that a merge request held.

**What CI really runs.** "full" means the merge request carries the label `full-ci`, which the workflow's scope
step reads [source: `.github/workflows/ci.yml`, job `producer-policy`]. Without it a merge request runs the job `producer-policy` and, from L-A2 on, the
job `localization` (which has no `full` condition, §4.14); no smaller build scope exists, and the plan adds
none. Every merge into `main` starts the whole matrix once more on `main`, whatever the merge request ran.

| | Merge requests | Whole-matrix runs |
|---|---|---|
| Stages A to C | 15, each labelled for the whole matrix | 15 on the merge requests and 15 on `main` |
| Stage D | MR-D1, MR-D2, MR-D-F, and one MR-D-R per reviewed language | 2 on MR-D1 and MR-D-F and one per MR-D-R. Three default merges into `main` and one per reviewed language. |
| Total | 18, plus one per reviewed language | 35, plus two per reviewed language |

MR-C4's L-C8 and L-C11 work can have local receipts before L-C12 is eligible. The default opens MR-C4 when
L-C12's dependencies have landed and its evidence is ready.

L-D3's default merge request changes only `lang/` and its receipts. The languages remain disabled until L-D6.
Use the immutable batches and revision checks of `TRANSLATION_GUIDE.md` §7.4 when updating from `main`.
This grouping saves one whole-matrix run on `main` and keeps the translation work divided into individually
verifiable parts. The Stage B groups are provisional because their conversion rates have yet to be measured.
Use the actual completed duration in each receipt to keep the later groups within the two-day limit. A conversion
merge request (MR-B2 to MR-B8) is opened when its
packages are complete and merged within the two working days of decision D-L27; if it cannot be, it is split at a
package boundary, which every package's own exit allows; each split adds two whole-matrix runs.

### 7.5 Release mechanics

#### 7.5.1 Staging

The target is the first feature release after 1.2.0. Stages A and B can ship an English-only build with the changes listed in §1.2 and the release notes. A language is enabled in the release whose text freeze finds Stage D complete for it, and otherwise in the next one. A release may contain Stage C before any language is enabled: the Language row and
its command are hidden while the build holds English only (`UI_AND_PLATFORMS.md` §1.1). What such a release does
show of Stage C is the changed default shortcut and FileCat's own key names in menus; its notes list both
(§7.5.4, "Changed").

#### 7.5.2 English text freeze

- English text freezes when the release branch is cut. From then on a change to a source catalog on that branch
  is the release owner's: they make it, or it is made on their word, with the checks of the release process.
  No localization package works on a release branch (§7.1).
- **Before the freeze** the translations are brought up to date for every enabled language: the upkeep of
  `TRANSLATION_GUIDE.md` §9.5, one merge request per release. Between releases a new or changed English
  message needs no translation in its own merge request: it is Missing or Needs review, and FileCat shows
  English, or the earlier translation, for it.
- A late English change turns the translations of its message to Needs review (`CATALOG_FORMAT.md` §6.5), and the
  translations are redrafted in the same change: `draft export --state needs-review --ids <file>`, the
  drafting, for a `safety` message its second pass, and `draft import`, which makes the entries Drafts of the
  new English text.
- At release, a Reviewed language may have at most 20 distinct tier B/C message IDs with an addition or source
  or translation change against the accepted review population and no current approval. Count them even if a
  redraft has changed their state from Needs review to Draft. Unchanged Drafts in the accepted population
  retain their status by sample. Tier A and safety entries always require current approval and the safety entries
  also require the current second pass. At promotion the allowance is zero. When the rule fails, finish the approvals
  or set `state` to `preview` for this release and report that state in the release notes.
- A typo fix that does not change the meaning may be carried (`review carry`).

#### 7.5.3 Ship criteria per language

| Criterion | Preview | Reviewed |
|---|---|---|
| Coverage | Every message has a text; no Missing entry | Same |
| Validation | No error; warnings allowed in Draft entries | No error and no unaccepted warning in Reviewed entries |
| Safety-critical messages | A current second pass for every one | A current second pass and current Reviewed evidence for every one |
| Review | None | Tier A 100 % Reviewed; tiers B and C: a random sample of 300 messages each, drawn once when the review begins (`TRANSLATION_GUIDE.md` §8.2), with at most 6 of each sample judged a change of meaning; the tolerance of §7.5.2 |
| Layout | The per-language runs of `TESTS.md` §7 show no finding: the layout sweep on Windows at 640 × 420 and 1280 × 720, at the windows' minimum sizes and in the fixed-width theme, and on Linux and macOS at 1280 × 720; the terminal run at its four sizes | Same |
| Gates | None has to have passed: every gate of `TESTS.md` §12 applies its default until its run (for a right-to-left language that means English in the terminal) | For Chinese gate G-EX4-FONTS with a reader of Chinese; for Hebrew gate G-RTL-HE. No other gate is a condition of the state |
| Platform files | Per-kind admission uses the fully Reviewed Setup or System component and its passed gate. An enabled Preview UI can therefore have separately Reviewed platform text. The macOS declaration has its own D-L61 rule. | Same admission rule (`CATALOG_FORMAT.md` §7.1 and D-L41). |
| Right to left (Hebrew) | The automated checks of `TESTS.md` §8 pass | And the Hebrew-reader checks of §8.4 there |

Partial coverage does not ship: a language that fails a Preview criterion has `"enabled": false` in that release.

#### 7.5.4 Release notes

The notes are written into `docs/release/UNRELEASED.md`, the file that the next release's notes are made from.
**Each sentence of "Changed" is written by the package that makes the change, in its own merge request**, so
that a release cut before Stage D has them: L-A5 the sentence of §7.5.7, L-B14 the one on numbers in the
terminal, L-B16 the one on reworded messages, L-C9 the two on the shortcut and on key names. Package L-D6
writes "Languages" and "Known limits". The sentences name the languages that are enabled when L-D6 runs, by
their English names in the order of the registration list, and the table is what `TOOL stats
--release-table` prints. The section, as it reads when all eleven are enabled:

> **Languages.** FileCat now speaks Spanish, Brazilian Portuguese, German, French, Czech, Polish, Slovak,
> Ukrainian, Russian, Simplified Chinese and Hebrew, besides English. Choose one in Settings → Appearance →
> Language; a change applies after a restart.
>
> | Language | State | Reviewed by |
> |---|---|---|
> | Deutsch | Preview | |
>
> A **Preview** translation was drafted with AI assistance and has not been reviewed by a native speaker yet.
> FileCat does not switch to a Preview language by itself: it offers it once, and you decide. A **Reviewed**
> translation was checked by the named reviewers and is used automatically when it is your system's language.
> Numbers, dates and sorting keep following your system's regional format. Logs, exported data and technical
> identifiers stay English. To report a wrong translation, or to help review one, see `docs/TRANSLATING.md`.
>
> Portuguese is Brazilian Portuguese; a system set to European Portuguese is offered it too, until a European
> Portuguese translation exists.
>
> **Changed.** "Review marked items…" is now `Ctrl+Shift+M` (it was `Ctrl+Alt+M`, which types a character on
> several keyboard layouts). Menus and messages show FileCat's own key names, and the key you bound. In the
> terminal, numbers follow your regional format. Some messages were reworded where a sentence had been put
> together from parts, and a message of the system or of a tool is now shown after FileCat's own sentence,
> with its code.
>
> **Known limits.**
>
> - A menu's access key works only while the keyboard layout types the underlined character, and not on macOS.
> - On macOS the items Services, Hide, Hide Others, Show All and Quit of the application menu stay English.
> - A retained storage review and the report of a reviewed recovery are shown as they were recorded, in
>   English.
> - The detail lines of the Linux permissions prompt stay English.
> - In Hebrew the window's title bar follows the operating system and is not mirrored.
> - A screen reader reads FileCat with its own voice language. Set that voice to FileCat's language, and turn
>   automatic language switching off if the reader chooses a wrong voice.
> - The contents of files (viewers, hex views, comparisons, editors) are not shown right to left.
> - Problem messages recorded in storage journals are quoted in English inside translated reports.
> - The two date columns of filecat-tui show English month abbreviations in every language.
> - In a terminal that draws some characters at double width, Russian and Ukrainian text takes twice the room;
>   filecat-tui says so once.
> - In a text box with Hebrew text the Left and Right keys move the caret in the order of the text.
> - In filecat-tui a digit command needs Shift on Czech, Slovak and French keyboards, and on a Hebrew keyboard
>   the commands on q and w need the Latin layout.
> - Four default shortcuts are named after punctuation keys of the US keyboard (`Ctrl+\`, `` Ctrl+` ``,
>   `Ctrl+.`, `Ctrl+Comma`); on other keyboards those keys carry other characters.
> - In a narrow terminal a translated key row may name fewer keys than the English one; the keys still work,
>   and Help lists them.
> - Dialogs that open only from inside another window were laid out by rule and not all measured; please
>   report a text that is cut.
> - Hebrew is shown in filecat-tui only in terminals where FileCat has been checked to control the order of
>   the text; elsewhere it uses English and says why.
>
> (L-D6 leaves out a limit that concerns no enabled language, and one that a gate has lifted by then.)

#### 7.5.5 Payload, inventory, SBOM, signing

| Item | Change |
|---|---|
| Managed assemblies | Same files, larger: the catalogs are manifest resources. No new file, no satellite folder. The number of files signed with Authenticode per release is unchanged |
| Windows installers | Inno Setup's language files are compiled into `Setup.exe`; the vendored Chinese file is a build input with its license in `licenses/` and a row in `THIRD-PARTY-NOTICES.md`. `Assert-SetupPayloadMatchesSbom.ps1` sees the same file set |
| macOS bundle | One `<language>.lproj/InfoPlist.strings` per declared language (`UI_AND_PLATFORMS.md` §9.1), written before nested and outer signing. The producer's final verification uses `codesign --verify --deep --strict`. `eng/Write-PackageInventory.ps1` and the SBOM list them as data files |
| Linux packages | The desktop entry and the metainfo file are the same files with more lines; the Debian, RPM and Arch recipes gain suggested font packages |
| SBOM and notices | CLDR plural rules 49 (Unicode License v3) and the Inno Setup Chinese translation appear as build inputs in `THIRD-PARTY-NOTICES.md`; `eng/DependencyNotices` gets no new package because none is added |
| CLDR distribution notice | From L-A2, every producer that stages `FileCat.Core` includes `licenses/cldr/LICENSE` and the identifying CLDR notice before generating the inventory and SBOM. The three terminal package scripts copy the license and their `eng/TerminalNotices/make-terminal-notice-snapshot.py` adds the entry to both generated snapshots. The Nix `postInstall` steps copy the same license beneath their product license directories. The desktop and installer producers include the staged notice. Nix and binary repackaging checks inspect the resulting license tree. This also applies to English-only builds. |
| After publication | A maintainer runs `filecat-l10n sync --drop-obsolete` on `main` once after each feature release is published; the instruction is in the maintainers' section of `docs/TRANSLATING.md` (`TRANSLATION_GUIDE.md` §9.5), which package L-D5 writes |
| Sizes | For every candidate artifact form and RID in the release inventory, compare the localized and English-only package built from the same commit, source inputs and packaging options. Use `payload --baseline` on managed payload roots to record resource membership and the managed delta. Record full installed-tree bytes for each pair, including native files, package metadata and bundle resources, by summing regular file lengths without following symbolic links. Reject growth above 30 MiB. Compare each actual package file with `Compare-PackageSize.ps1 -A <candidate> -B <English-only> -BudgetMB 9`. Use the same signed or unsigned form on both sides. A packaging channel without a separately produced download records its installed result and marks the download comparison Not applicable. |
| Release check | Each packaging script runs `filecat-l10n payload` on its published folder before it archives it: no test language, and every enabled language's catalog present in every component that is built with localized catalogs (the components whose project sets `FileCatLocalizedCatalogs` to `false`, §4.16.4, hold English alone by design); with `--baseline`, the sizes within §4.13. The marker `TEST-ONLY.txt` is not `payload`'s matter: the packaging scripts and the installer compile script refuse a folder that holds it (`UI_AND_PLATFORMS.md` §7.6) |
| Nix source recipes | `desktop.nix` and `default.nix` substitute their SDK version in their exported `global.json` before restore. They build the release form from the source archive including `lang/`. L-A8 copies the exact `Wcwidth` 5.0.2 entry from `deps.json` to `desktop-deps.json` and qualifies both sandboxed, offline restores and builds against the same source archive. The other named distribution recipes (APT, RPM, Arch, AUR and the Flatpak development shim) consume prebuilt FileCat payloads at the baseline. |

`Compare-PackageSize.ps1` compares file length A minus B in units of 1,048,576 bytes, against the unrounded
budget. Print the two sizes, the difference to one decimal place and `PASS` or `FAIL`. Return 0 in budget, 1
above budget and 2 for missing or invalid input. L-A6 records one same-file comparison with a zero difference.

#### 7.5.6 Rollback

| Situation | Action |
|---|---|
| One language has a defect | Set its `"enabled": false` in `lang/languages.json` on the release branch and rebuild the packages. A user whose stored choice names it gets English, and a notice says why once |
| The mechanism has a defect | Build with `-p:FileCatLocalizedCatalogs=false`: English only; the Language row and its command do not exist (`LanguageRegistry.HasChoice` is false) |
| A wrong translation in a shipped release | Fix the translation file; it ships with the next release. No hot update of catalogs exists, by design |

Both switches are exercised in the release gate (`TESTS.md` §14), on the workstation, with the Windows desktop
payload (`eng/publish.ps1 -PayloadOnly`) built from a scratch branch that is never pushed (the packaging
scripts want committed inputs):

1. With one language, German, set to `"enabled": false`: `TOOL payload <folder>` ends with exit code 0 and
   lists no German catalog, and `Measure-Startup.ps1 -A <folder> -StartCheck de -Expect en` passes: asked for
   German, FileCat runs in English. (The notice for a stored choice is a unit test's matter,
   `PreviewOfferTests`.)
2. With `-p:FileCatLocalizedCatalogs=false`: `TOOL payload <folder> --english-only` ends with exit code 0,
   and the same start check passes.

The switch is one MSBuild property and one line of the registration list, the same on every system; the
other systems' packaging scripts pass the property through, which `SetupFilesTests` and `SystemFilesTests`
cover for the generated files.

#### 7.5.7 Drafted changes to existing documents

The implementing packages apply these texts; this plan changes no document itself. Each change names the place
it goes by a heading or by the words that stand there at the baseline [code], and the ledger's row for
decision D-L70 is Passed when every one of them is applied as drafted. **Texts that name languages are
written from the registry as it stands when L-D6 runs:** where a draft below lists the eleven languages, the
document lists the enabled ones, by their English names in the registry's order, with their number in place
of "eleven"; "Reviewed: (the list)" names the languages whose state is `reviewed`, or reads "None is
Reviewed yet" when there is none.

**`docs/CAPABILITIES.md`, the "Translations" row** of the table under the heading "Known gaps in v1 (planned
later)". In L-A5:

> | Translations | English only. Your own command titles and key-bar labels can stand in `lang/<culture>.json` in the settings folder; the desktop window shows them, an administrator window and filecat-tui do not. | Eleven languages are in work: [localization plan](design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md) |

The file `lang/<culture>.json` beside the executable, which could word command titles and key-bar labels, is no
longer read from that package on; the same file in the settings folder is. The release that first contains L-A5,
which may come before any language ships, says so in its notes. L-A5 writes the paragraph into
`docs/release/UNRELEASED.md`, the file that the next release's notes are made from, under a heading "Changed":
"FileCat reads your own command titles and key-bar labels, `lang/<culture>.json`, from its settings folder and no
longer from beside the executable. If you use such a file, copy its `lang` folder there: to `%APPDATA%\FileCat` on
Windows, `~/.config/FileCat` on Linux, `~/Library/Application Support/FileCat` on macOS, or `Data` in a portable
copy. An administrator window shows FileCat's own labels."

In L-D6:

> | Translations | English and eleven more: Spanish, Brazilian Portuguese, German, French, Czech, Polish, Slovak, Ukrainian, Russian, Simplified Chinese and Hebrew. Settings → Appearance → Language chooses one or follows the system's language list; a change applies after a restart. A language marked Preview was drafted with AI assistance and is not yet reviewed by a native speaker: FileCat offers it once and uses it only when you choose it. Numbers, dates and sorting keep following the system's regional format. In Hebrew the desktop window is mirrored; filecat-tui shows Hebrew only in terminals where it can draw it correctly, and English elsewhere. File names, file contents, technical identifiers, logs and exported data are not translated | Reviewed: (the list). The website and the documents are English |

**`docs/IMPLEMENTATION_STATUS.md`, the list item "Environment switches:".** In L-A5 its sub-item about
`lang/<culture>.json` becomes a list item of its own before it, which names the settings folder, the two keys and
the processes that do not read the file. In L-D6 these sub-items are added to "Environment switches:":

> - `--ui-language <id>` or `FILECAT_UI_LANGUAGE=<id>` sets the UI language for one process (`en`, `de`, `pt-BR`, …).
>   Elevated and root processes accept only the argument.
> - `FILECAT_RTL=reorder` or `escape` tells filecat-tui what the terminal does with right-to-left text: `reorder`
>   (the terminal draws cells in the order sent, so FileCat orders names and interface text itself) or `escape`
>   (it does not: names are shown escaped and the interface is English).

**Architecture plan (`docs/design/FILECAT_PRODUCT_ARCHITECTURE_AND_IMPLEMENTATION_PLAN.md`), §18.3 "Unicode and
accessibility", third paragraph,** which begins "Localize strings and formatting through resource keys".
Its first three sentences are replaced in L-D6 by the text below. Its
last sentence, which is about testing FileCat's own controls for accessibility and carries the document's
reference link, stays as it is, after the new text:

> User-visible text comes from catalogs: each message has a stable ID, typed placeholders, and plural or selector
> variants by the Unicode CLDR rules. No sentence is assembled from parts, and command IDs, settings tokens, stored
> key bindings and machine-readable output are never localized. English is the source language and the fallback.
> FileCat chooses its language from the system's ordered language list or the user's choice, and keeps the
> system's regional format for numbers, dates and sorting. Layouts hold text of other lengths and mirror for
> right-to-left languages. A translation ships as Preview until a native speaker has reviewed it. The
> [localization plan](FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md) is the specification.

**Decision log (§27 of the same document), D-25.** In L-A1, with the next entry: status "Provisional" becomes
"Superseded by D-61".

**Decision log, new entry D-61**, added in L-A1 (the decision exists from the first package on):

> | D-61 / product owner | FileCat is localized into eleven languages besides English: Spanish, Brazilian Portuguese, German, French, Czech, Polish, Slovak, Ukrainian, Russian, Simplified Chinese and Hebrew (2026-12-21). Text comes from FileCat-owned catalogs compiled into each assembly. The UI language follows the system's ordered language list or the user's choice and applies after a restart; the regional format stays the system's. Hebrew mirrors the desktop window. Elevated and root processes take a language only as a validated ID from their parent. A language ships as Preview (drafted with AI assistance, offered once, never selected automatically) until a native-speaking reviewer has completed the review checklist. A further language needs catalog files, one registration entry and a review, and no change to product code | The owner's request of 21 December 2026, with the conditions that further languages be cheap and that right-to-left support be part of the work | Confirmed | Localization plan; §18.3; assumption A-04; supersedes D-25 |

**Assumptions (§28 of the same document), A-04.** In the Stage B close-out (L-B16), when the sentence becomes
true. This is the assumption A-04 of the architecture plan, not the analyzer's rule A-04
(`CONVERSION_RULES.md` §9.2); where this plan cites the assumption, it says "assumption A-04".

> | A-04 | English is the source language and the last fallback | Every user-visible text is a catalog message. A language ships as Preview until a native-speaking reviewer has completed the review checklist for it; from then on it is Reviewed. |

**`docs/design/cab/UI_TEXT.md`, §1 Conventions** (in L-B4). The first bullet becomes:

> - **How strings are stored.** Every text of this document is a message of the area `Cab` in the catalogs of
>   `FileCat.Core` and `FileCat.Archives`, with its ID from this document in the field `ref`. The text cells of
>   the tables below are written from those catalogs by `filecat-l10n docs` and are not edited by hand: to change a wording, change the
>   catalog, run the tool, and record the reason here. `CabTexts` members call the generated accessors. The tests
>   read the English text from the catalog by `ref` and compare the complete text.

The **Placeholders** bullet keeps its rules for names and paths and replaces its sentences on numbers and sizes
by: "Numbers and sizes are written by the formatting engine (`docs/design/localization/FORMATTING.md` §2 and §4):
digits are grouped by the regional format; the size wording is the application's." The **Singular** bullet
becomes: "Where a number can be 1, the message is a plural message; the table below gives its English text for
one." The table stays; its text cells are generated, and its entry in `docs.json` has `"form": "one"`, so that a plural message shows its text for one there.

**`docs/SUPPORT.md`.** In L-D6, a new section after the section "Ask for help or report a problem" (Stage W
translates the document):

> ## FileCat is in a language I cannot read
>
> - In Settings → Appearance the first row has a globe icon and the word "(Language)" in English. Choose
>   "English" there and restart FileCat.
> - Or type "Language" into the command search: the command is found by its English name in every language.
> - Or start FileCat once with `--ui-language en` and change the setting then.
> - Or delete the file `language.json` in FileCat's settings folder: FileCat follows the system's language
>   list again.

**`README.md`.** In L-D6, a new section directly before the section "Platforms":

> ## Languages
>
> FileCat speaks English, Spanish, Brazilian Portuguese, German, French, Czech, Polish, Slovak, Ukrainian, Russian,
> Simplified Chinese and Hebrew. Translations marked Preview were drafted with AI assistance and await review by
> native speakers; see [docs/TRANSLATING.md](docs/TRANSLATING.md) to help.

**`eng/apt/README.md`.** In L-C11 the sentence that says what `dep11.py` refuses loses its example "such as
translated descriptions" [code] (`UI_AND_PLATFORMS.md` §8.2).

**`CONTRIBUTING.md` and `docs/TRANSLATING.md`** are new; their drafts are `TRANSLATION_GUIDE.md` §9.

### 7.6 Stage W: website, documents, man pages, store listings

Stage W comes after the first localized release, and nothing in Stages A to D waits for it (decision D-L67).
This section fixes its scope, its order and its rules. **Its four packages are not ready to implement, and
the plan marks them Blocked.** Each waits for three things: a first Reviewed language (rule W-1 below), the
owner's decision to schedule the stage, and a planning step of its own, because the website builder writes
much of its English in code (about 1,500 lines of Python that produce the navigation, the footer and the
download and release pages [code: `eng/website/build_site.py`]) and those texts were counted in this planning but not read one by one. The count [tool: this session; words of letters in the files at the baseline, rough]: the website's five content files hold about 2,200 words, and the builder's code about 210 prose-like string constants with about 2,000 words; `README.md` has about 4,200 words, `docs/DOWNLOAD.md` 2,500, `docs/SUPPORT.md` 170, `docs/CAPABILITIES.md` 8,700, the store listing 2,400, and the two man pages 1,800 and 1,400. That is about 25,000 words for one language, an eighth of the application's catalog.

| Package | Scope | Mechanism | Depends on |
|---|---|---|---|
| L-W1 | The website: the pages built by `eng/website/build_site.py` from `eng/website/content/*.md` and from its own code | The builder's own English texts move into one file per language beside the content (first step: the built English site is byte for byte the same before and after, which the builder's existing tests can hold). Translated content as `eng/website/content/<language>/*.md`. The builder writes `/<language>/…` pages with `<html lang dir>`, `hreflang` links and a language switch; English stays at the root. A page without a translation is not generated for that language | L-D4 for the language; the owner's scheduling |
| L-W2 | `README.md` (as `docs/readme/README.<language>.md`), `docs/DOWNLOAD.md`, `docs/SUPPORT.md`, `docs/CAPABILITIES.md` (as `docs/<language>/<NAME>.md`) | Markdown copies. Legal texts (`LICENSE`, `docs/PRIVACY.md`, `THIRD-PARTY-NOTICES.md`) are not translated; if the owner later wants a courtesy translation of the privacy policy, its first line says that the English text is binding | As L-W1 |
| L-W3 | The man pages `eng/linux/filecat-tui.1` and `eng/macos/filecat-tui.1` | Translated pages beside each source, `eng/linux/man/<locale>/filecat-tui.1` and `eng/macos/man/<locale>/filecat-tui.1`, in UTF-8, installed as `share/man/<locale>/man1/filecat-tui.1` by the scripts and recipes that install the English page today (`eng/package-terminal-linux.sh`, `eng/package-terminal-macos.sh`, `eng/fedora/filecat.spec`, `eng/nix/nixpkgs/default.nix` [code]). `<locale>` is the first of the language's `posix` names. Hebrew gets no page: a pager does not order right-to-left text | As L-W1 |
| L-W4 | The Microsoft Store listing and the Snap store page | One Markdown file per language, `docs/store/<language>/README.md`, beside the English `docs/store/README.md`. The winget and AppStream descriptions are not part of this package: they are catalog messages of `FileCat.System` and stay the one source of those texts (package L-C11). No listing text is written for a channel whose policy excludes AI-assisted text (`SOURCES.md` §8) | As L-W1; gate G-STORE |

**Rules of the stage.**

- **W-1. Only a Reviewed language gets pages, documents and listings.** They are what people meet before they
  install anything, so the rule of decision D-L41 holds for them: no draft is published.
- **W-2. The language in an address** is the catalog ID in lower case (`/de/`, `/pt-br/`, `/zh-hans/`, `/he/`);
  `hreflang` and `lang` carry the ID as it is (`pt-BR`, `zh-Hans`), with `x-default` for the English page.
- **W-3. A translated document names its source.** Its first line is an HTML comment, `<!-- Translation of
  <path> at <commit>; state: draft|reviewed; reviewer: <handle> -->`, and a check of the stage compares that commit with the last commit that changed the English file, so a stale copy is found. A man page carries the same line as a roff comment (`.\" Translation of …`), and the builder's text file in that file's own comment form. A file whose state is `draft` may be committed while its review runs; the builder and the packaging scripts leave it out, so nothing that is a draft is published (rule W-1).
- **W-4. The same glossary and style guides apply;** a document is drafted whole, by the workflow's agent, and
  reviewed whole by the language's reviewer before it is published.
- **W-5. English is the binding language** of the license, the privacy policy and every legal text.
- **W-6. Every publication is the owner's act,** and each channel's policy on AI-assisted text is read on the
  day and recorded in the package's receipt.

Order: L-W1 and L-W4 first (they are what people see before installing), then L-W2, then L-W3. The stage has
no merge requests in §7.4 and no rows in the ledger until its planning step writes them; its definition of
done is that step's to give, within the rules above.

## 8. Validation ledger

The ledger is the file `docs/validation/localization/IMPLEMENTATION_STATUS.md`, created by package L-A6, the first
one, from the table below. Each package's receipt is `docs/validation/localization/<package ID>.md` (§7.1).

**Rows that several packages share.** A row whose package is a range ("L-B2 to L-B15", "every L-B package") is
In progress from the first of them, with the packages done so far in its evidence cell, and Passed after the
last. **When a row goes back to Planned.** When a later change makes one of the row's named tests fail or
changes that test; a mechanical conversion that rewrites a covered file and leaves the row's tests unchanged
and green keeps the row as it is.

**Columns.**

| Column | Content |
|---|---|
| Requirement | The ID of a decision (D-Lnn, O-n), a gate (G-…) or a budget, with a few words |
| Package | The work package that implements it |
| Tests | Test classes of `TESTS.md`, or the named check |
| Evidence | The receipt and what in it proves the row (a test total, a count, a screenshot set, a hash) |
| Status | **Planned**, **In progress** (a row that several packages share, from the first of them to the last), **Passed**, **Failed**, **Blocked** or **Not applicable** |
| Commit, date | Of the run that set the status |
| Note | For Blocked: what it waits for. For Not applicable: why. For a gate: the default applied meanwhile |

**Rules.** A row is Passed only by a recorded run of its tests on the commit named. A gate is Passed only by its own
run; nothing passes by implication. A row returns to Planned when a later change touches what it covers. Failed and
Blocked rows stop the packages that depend on them.

**Initial rows.** Every row starts as Planned.

| Requirement | Package | Tests | Evidence |
|---|---|---|---|
| O-1 Eleven languages ship | L-D2, L-D3, L-D6 | `CatalogCompletenessTests`; per-language runs (`TESTS.md` §7) | `stats` table; release-gate receipt |
| O-2 A further language needs files only | L-A8, L-C12 | The proof of L-C12 and the independent platform generator fixtures of `TRANSLATION_GUIDE.md` §10.5 | Both proof diffs, six count outputs, the File menu capture and generated platform membership. |
| O-3 Right-to-left support | L-C5, L-C8 | `TESTS.md` §8 | Test totals; `qps-plocm` screenshots |
| D-L01, D-L03 Catalogs compiled and embedded | L-A2 | `CatalogReaderTests`, `RegistryReaderTests`, `CompilerTests`, `ToolLinkedSourcesTests`; a clean build of the solution and of one test project | Resource names; determinism hashes; the two build logs |
| D-L02 Variants, no expression language | L-A1, L-A2 | `ValidatorTests`, `MessageFormatterTests` | Test totals |
| D-L04 Identity | L-A7 | `RewriterTests.Name_algorithm`, `GeneratorTests` | Test totals |
| D-L05 Ownership per assembly | L-A7; L-B2 to L-B16 | Analyzer rule A-15 (`AnalyzerTests.A15_…`) | `check` reports no A-15 finding |
| D-L06 `LocalizedText`, `Fault`, exceptions | L-A3, L-B3, L-B16 | `LocalizedTextTests`, `FaultTests`, analyzer rules A-07, A-12, A-13 | Test totals; A-07, A-12 and A-13 counts 0 at the Stage B close-out |
| D-L07, D-L14 Language fixed at start; stored choice | L-A4, L-A5 | `LanguageSelectionTests`, `LocStartTests`, `LanguageChoiceFileTests`, `PinnedLanguageTests` | Test totals, including cross-process preference updates and the early-versus-final MUI decision. |
| D-L08 Elevated and root processes | L-A4 | `LanguageSelectionTests`, `LocStartTests`, `AdministratorWindowArgumentsTests`, `ElevationBrokerArgumentsTests`; G-EX2-ELEV | Test totals; the gate's receipt |
| D-L09 Native text | L-B16 | `NativeHeaderTests`; `SystemFilesTests.Policy_messages_end_with_the_four_variables_in_every_language`; `TESTS.md` §11.3 | Test totals |
| D-L10, D-L34 Formatting engine; Linux regional variables | L-A3; L-B14 for the terminal's numbers | `Fmt…Tests`, `RegionalFormatTests`, `TerminalNumberTests` | Test totals |
| D-L11 Isolation without weakening the guards | L-A3, L-C5, L-C7 | `IsolationTests`; `TESTS.md` §8.2 | Test totals; scan result; the commit of L-C7 that sets `Loc.IsolationEnabled` holds the strip points |
| D-L12 Failure behavior | L-A2, L-A3 | `LocFallbackTests`, `RegistryReaderTests`, `MessageFormatterTests.Never_throws` and `Mutated_templates_never_throw`, V-19 | Test totals |
| D-L13 Restart flow | L-C1 | `RestartFlowTests` | Test totals |
| D-L15 Process boundaries | L-B5, L-B9 | `ElevationResultKindTests`, `PictureWorkerReasonTests` | Test totals |
| D-L16 to D-L19 Conversion, tool, allowlist, ratchet | L-A7; every L-B package | `AnalyzerTests`, `RewriterTests`, `RatchetTests` | `ratchet.json`: each part's globs in `converted` with zero findings; at the close-out `src/**` and `findings` 0 |
| D-L20 Typed replacements | L-B1 | `TESTS.md` §4.5 | The list of closed rows |
| D-L21 Stored and displayed forms | L-B1 | `KeyChordStoredFormTests`, `KeyBindingStorageTests` | Test totals |
| D-L22 Texts that stay English | L-B6, L-B12, L-B16 | `AnalyzerTests` (P-14 to P-19); marker list | `check --markers` output |
| D-L23 Single source of English | L-B4 | `CabDocumentTableTests`, `DocsTests` | `docs --check` |
| D-L24, D-L25 Style; listed English changes | Every L-B package | V-17; each receipt's list | The lists |
| D-L26 Keys in sentences | L-B2 to L-B15, L-C9 | `RewriterTests.Key_token_rule`, `KeyNamesTests` | Test totals |
| D-L27 Coexistence | L-A7; every merge request | `RewriterTests.Accepted_conversion_is_applied_again_after_the_file_is_replaced`; the merge procedure of §7.1 | Each receipt |
| D-L28, D-L29 Matching; Preview | L-A4, L-C1 | `LanguageMatcherTests`, `PreviewOfferTests` | Test totals |
| D-L30 Per-language conventions | L-D1 | `GlossaryTests`; V-10, V-11 | Validation report |
| D-L31, D-L32 Stored text; exports | L-B3, L-B5, L-B6 | `StoredFormTests`, `TESTS.md` §6 and analyzer rule A-16 | Old/new reader fixtures, including same-kind argument changes. A-16 count 0. |
| D-L33 Mixed-language errors | L-B1, L-B3 | `ErrorClassTests`, `ErrorTextTests` | Test totals; the list of English texts changed by rule E-12 |
| D-L35 Sorting | L-C7 | `CommandSearchMatcherTests` | Test totals |
| D-L36 Plural rules | L-A2 | `PluralRuleTests` | Test totals |
| D-L37 to D-L40, D-L42 Mirroring, drawn controls, icons, keys, paths | L-C5 | `MirroredWindowTests`, `DrawnControlDirectionTests`, `MirroredKeyTests`, `IsolationRenderTests` | Test totals; screenshots |
| D-L43, D-L54 Terminal direction, widths | L-B12, L-C8 | `HebrewRowTests`, `TerminalLanguageTests`, `WideTextTests`; analyzer rule A-14 | Test totals; A-14 count 0 |
| D-L44, D-L58 to D-L61 Installers and system files | L-B16, L-C11 | `SetupFilesTests`, `SystemFilesTests`; G-EX11-COMPILE, G-EX12-GUI, G-EX13-GUI | Test totals; gate receipts |
| D-L41 No draft text before opt-in | L-C11 | `SetupFilesTests.Languages_section_lists_admitted_languages_only`, `SystemFilesTests` | Test totals |
| D-L45 Right to left without a reader | L-C5 | `TESTS.md` §8.1 | Test totals |
| D-L46 Language setting | L-C1 | `LanguageSettingTests`, `LanguagePageTests` | Test totals; screenshots |
| D-L47 Layouts | L-A9 (the measuring tools), L-C3, L-C4 | `LayoutReportTests`, `SweepListTests`, `DialogLayoutTests`, `-Check DialogCoverage`, `PseudoLayoutTests` | Layout report counts and branch evidence from DIALOG_COVERAGE §6 |
| D-L48, D-L49 Access keys; accessible names | L-C7 | `AccessKeyTests`, `AccessibleNameTests`; G-EX8 | Test totals; gate receipt |
| D-L50 Fluent texts, macOS menu, Terminal.Gui | L-C2 | `FluentTextOverrideTests`, `MacMenuTests`, `TerminalGuiTextAuditTests`; G-EX7-MAC | Test totals |
| D-L51 Fonts | L-C6 | `FontFallbackPlanTests`, `FontCoverageTests`; G-EX4-FONTS | Test totals; gate receipt |
| D-L52 Hint rows | L-B12 | `HintRowTests` | Test totals |
| D-L53, D-L57 Layout twins; changed default | L-C9 | `LayoutTwinTests`, `DefaultGestureTests`; G-EX6-KEYS | Test totals |
| D-L55 Console text | L-C10 | `ConsoleTextTests`; G-EX5-CONSOLE | Test totals |
| D-L56 Command search | L-C7 | `CommandSearchMatcherTests` | Test totals |
| D-L62, D-L63 Drafting, review, ship criteria | L-D2 to L-D4 | `CatalogCompletenessTests`; `stats`; second-pass records | The tables |
| D-L64 Preview shown | L-C1, L-D6 | `LanguageSettingTests`; release notes | Screenshot; the notes |
| D-L65 No user catalogs; a person's own command labels in the settings folder | L-A5, L-B2 | `CommandLabelFileTests`, `OwnCommandLabelsTests`, `OwnLabelsTests`; search result of L-A5 | Test totals; the receipt |
| D-L66 Test languages | L-A8 | `TestLanguageTests`, `PayloadTests` | Test totals |
| D-L68 Budgets | L-A6; the last package of each merge request of Stages A to C; L-D6 | `TESTS.md` §13 | The running sum of the merge requests' median paired differences (time and private bytes), kept in this row's note; `Measure-Lookups.ps1` output; `payload` output |
| D-L69 Contributions | L-D5 | The two documents exist | The receipt |
| D-L70 Freeze and rollback | L-D6 | Both rollback builds start (`TESTS.md` §14) | The receipt |
| D-L67 Stage W | L-W1 to L-W4 (Blocked, §7.6) | The rules W-1 to W-6 of §7.6; the stage's own planning step writes its checks | The receipts; the owner's recorded OK for each publication |
| D-L71 Typed words | L-B12 to L-B14, L-D2 | V-18; `TypedWordTests`; `CatalogCompletenessTests.Typed_words_are_typeable` | Validation report |
| D-L72 Other scripts are refused | L-A8 | `ValidatorTests.V02_script_outside_the_supported_list_is_refused` (the registration list's `script` field accepts only the scripts of `TRANSLATION_GUIDE.md` §10.4 that are supported) | Test totals |
| Each gate of `TESTS.md` §12 | As listed there | The gate's check | The gate's receipt |

## 9. Risks, open questions, definition of done, launcher

### 9.1 Risks and known limitations

| ID | Risk | What the plan does about it |
|---|---|---|
| R-1 | The conversion changes behavior somewhere among 30,000 edits | English text stays the same, so every existing test keeps asserting it; the rewriter is mechanical and idempotent; every part ends with the analyzer at zero for its files and a pseudo-language screenshot run; typed replacements land first, in their own package |
| R-2 | Concurrent work conflicts with conversion branches | Short branches, one merge request per group of packages, conflicts resolved by rerunning the rewriter with the recorded conversions of the part, a ratchet that enforces converted files only and so never stops a branch that touches unconverted ones (decisions D-L19, D-L27) |
| R-3 | A draft translation is wrong where it matters | Preview languages are never selected automatically; safety-critical messages get a second pass and are reviewed first; validation catches lost placeholders, wrong plurals and direction controls; the label says how the text was made |
| R-4 | No reviewer is found for a language | It stays Preview, and its installer and system files stay English (decision D-L41). The plan asks who can review (Q1) |
| R-5 | Avalonia's right-to-left support has defects (open issues on arrow keys, the title bar, the text box caret) | FileCat's drawn controls opt out of the automatic flip; FileCat implements arrow keys itself; the gates of `TESTS.md` §12 check each system; Hebrew ships only after them |
| R-6 | Layout work is larger than the experiment suggests | The layout report gives a measurable exit; a layout that no rule can fix at the minimum size is a stop condition with a product question |
| R-7 | Start-up or size regress | Budgets with a release gate (§4.13); catalogs open lazily; the measured time cost is a small part of the budget. Size has little margin (about 25 MB estimated against 30 MB): `payload` records the resource contribution to every candidate. A shared package budget failure stops L-D6 under §7.3. Catalog compression would require a separate format and startup-budget revision |
| R-8 | An elevated process takes a language from an input the ordinary account controls | One rule in one function (`Loc.Start`), tests with injected authority, a native gate; catalogs are embedded, so the worst case is another shipped translation |
| R-9 | Users ask for their own catalogs later | Not in this work (decision D-L65); a person's own titles and key-bar labels of commands are a setting and no catalog. A later design would need: a location under the user's profile and never beside the program; no use in elevated processes; the same validation at load as at build (V-01 to V-20), with a size cap and no links; a visible mark on every text of a language FileCat did not ship, and English for every safety-critical message |
| R-10 | Hebrew in terminals cannot be verified everywhere | Right-to-left interface text is shown only in a terminal that is recognized and whose check has passed; everywhere else filecat-tui is English with one notice, and `FILECAT_RTL` lets a person decide for their terminal |
| R-11 | A minimal Linux system has no font for Chinese or Hebrew | FileCat says so once and names the package; packages suggest the fonts; a language that cannot be drawn is not offered |
| R-12 | A distribution channel restricts AI-drafted text | Nothing is submitted by this work; system-facing texts ship only when Reviewed; each channel's policy is checked on the day (prompt §6.21); the findings of December 2026 are in `SOURCES.md` §8 |
| R-13 | A stored record written by the new version breaks an older one, or the reverse | English stays in the fields older versions read; compatibility tests with frozen copies of the baseline's readers (`TESTS.md` §6) |
| R-14 | Each later release needs translation upkeep | The English freeze, the tolerance for a Reviewed language, and the drafting workflow whose cost EX14 measured |
| R-15 | The tool's source-reading verbs depend on the compiler assemblies of the SDK | Only `check`, `inventory`, `rewrite` and `rename` load them, in the job `localization` and on developers' machines; the verbs that a build or a packaging script runs need none, so a distribution's build with another SDK is not affected. The repository's SDK is pinned without roll-forward; an SDK update reruns the tool's tests; L-A7 stops if the assemblies cannot be loaded |

Known limitations of the first localized release (they go into the release notes):

| ID | Limitation | Reason |
|---|---|---|
| K-1 | A menu access key works only under a keyboard layout that types the marked character; on macOS access keys do not work | Avalonia matches the typed character, and does not handle access keys on macOS |
| K-2 | On macOS the application menu's Services, Hide, Hide Others, Show All and Quit stay English | Avalonia creates them from literals and offers no public way to replace them |
| K-3 | A retained storage review and the report of a reviewed recovery are shown as recorded, in English | They are evidence whose bytes are bound by a hash (§4.12) |
| K-4 | The detail lines of the Linux permissions prompt stay English | They are sealed and compared byte for byte by a root service (§4.15) |
| K-5 | In Hebrew the native title bar follows the operating system, not FileCat's mirrored window | Avalonia does not set the window's right-to-left style |
| K-6 | A screen reader reads FileCat's text with its own voice language. FileCat cannot tell it the language of an element, and on Windows what it does report for every element is the regional format's language: where that differs from the UI language, a reader that switches voices automatically may use the wrong one, and the user turns that switching off | Avalonia exposes no per-element language and reports the regional format's culture on Windows |
| K-7 | File contents (the viewers, the hex views, the comparison, the editors) are not rendered right to left | Out of scope (prompt §9) |
| K-8 | Problem messages recorded in storage journals are quoted in English inside translated reports | They are part of the recorded evidence (§4.12) |
| K-9 | filecat-tui's two date columns show English month abbreviations in every language | The columns have 6 and 12 cells, which the abbreviated month names of several languages exceed [EX9]; full dates elsewhere follow the regional format |
| K-10 | In a terminal that is set to draw ambiguous-width characters at double width, Russian and Ukrainian text takes twice the room, so less of it fits; filecat-tui says so once and keeps the language | The terminal answers the width question only after the language is fixed for the process (`UI_AND_PLATFORMS.md` §5.5); the Language page offers English |
| K-11 | In a text box the arrow keys move the caret in the order of the text, so in Hebrew text Left moves it to the right | Avalonia's text box moves the caret logically in every direction; FileCat does not replace its editing |
| K-12 | In filecat-tui, a digit command needs Shift on Czech, Slovak and French keyboard layouts, and on a Hebrew layout the commands on q and w need the Latin layout | Only letters have layout twins: the keys in question type punctuation or accented letters that can be commands or text of their own (`UI_AND_PLATFORMS.md` §5.4) |
| K-13 | Four default shortcuts are bound to punctuation keys of the US layout (`Ctrl+\`, `` Ctrl+` ``, `Ctrl+.`, `Ctrl+Comma`); on other keyboard layouts those keys carry other characters than the name FileCat shows | The keys are fixed virtual keys today; G-EX6-KEYS records which character each physical key produces. The defaults remain physical (`FORMATTING.md` §11.4) |
| K-14 | In a terminal that is narrower than a translated key row, the row names fewer keys than the English one; the keys still work and Help lists them | A reviewer may allow a row that is wider than the English one where shorter words would be worse (`CATALOG_FORMAT.md` §5.5). In the EX14 sample this concerned 1 row of 33, at 60 columns in every language drafted and at 80 columns in French |
| K-15 | Native pickers, authorization prompts and other system-owned surfaces depend on the desktop and its scaling. | DIALOG_COVERAGE §5 records the exact native checks and their defaults while open. All FileCat-owned dialog branches require headless fixture evidence under DIALOG_COVERAGE §6. |

### 9.2 Open questions

#### 9.2.1 For the owner

The plan was written for the default of each. The owner answered on 2026-12-22, and the answer stands at the end of
each question. Where it is not the default, the packages it names were changed with it.

The owner also gave these words for the implementation. Each is a recorded OK for what it names and for nothing else:

- **Merge requests.** The `l10n/*` branches may be pushed, opened as merge requests into `main` with the label
  `full-ci`, and merged once their pipeline is green. Every merge is reported. Tags, releases, the website, store
  listings and package channels still need an OK of their own.
- **Little work for GitLab's runners.** Finished packages are bundled into few pipelines, and before each push every
  job artifact older than 8 hours is deleted.
- **While the owner is away.** At a stop condition the implementer takes the most careful choice that can still be
  undone, writes it into the ledger (`docs/validation/localization/IMPLEMENTATION_STATUS.md`, "Decided without the
  owner") and goes on. Nothing red is merged, and no check gets weaker.
- **Plan documents.** This plan, its review and `docs/design/localization/` are committed with the first merge request.
- **Unrar code.** `src/FileCat.Archives.Rar15` stays an independent library with English technical texts;
  `FileCat.Archives` turns its errors into translated messages (L-B4). It has no catalog.
- **Three older racing tests** (receipt `L-A2.md`) are corrected in the first merge request.
- **Runners and test machines.** Programs left by cancelled jobs on the project's runners may be ended when they run from
  the CI build folder and belong to no running job. Checks that need a graphical session, elevation or installed
  packages run in virtual machines made for them, one at a time, which are deleted afterwards.

**Q1. Who can review each language?** Until a reviewer is available, a qualifying language ships as Preview.
A reviewer activates L-D4 for that language. The Setup and System components are reviewed first (about
70 messages, 730 words). Their platform outputs follow the per-kind admission and gates in D-L41.
*Answer:* not asked; the default stands. Every language ships as Preview until a person has reviewed it.

**Q2. May "System default" select a Preview language by itself?** Default (the prompt's): no. FileCat stays in
English and offers the language once. Alternative: yes, with safety-critical messages shown in English until they
are reviewed. Its complete delta: §4.7.5, the first rule becomes "the first matching language is used"; the Preview
offer and `previewOffered` are removed (L-C1, `PreviewOfferTests` deleted,
`LocStartTests.Preview_first_match_stays_English_and_offers` inverted); the compiler writes a `safety` message's slot
as English (state 3) when the language's state is `preview` (`CompilerTests`, one new method); the Language row and
the About dialog say "Preview: warnings are shown in English" (two messages); decision D-L41 is unchanged. The plan
does not recommend it: one dialog then mixes two languages exactly where a warning stands.
*Answer:* the default. FileCat stays in English and offers the language once.

**Q3. Numbers in the regional format everywhere?** Default: yes (decision D-L10): the terminal, the CAB texts and
the reports on screen stop forcing "1,024" and group digits as the system's regional format does, in every UI
language. On a workstation with a Czech regional format, English FileCat then shows "1 024" where the terminal and
the CAB texts show "1,024" today. Alternative: keep invariant numbers in those three places while the UI language
is English. Its complete delta: `Fmt` takes the number format from the invariant culture when `Loc.Language` is
English and the message's area is `Cab` or its component is `FileCat.Terminal`, or the call is inside a report
builder (`FmtNumberTests`, three methods); rule E-09 of `CONVERSION_RULES.md` §6 is dropped; the sentence on
numbers in the draft for `UI_TEXT.md` (§7.5.7) is not applied.
*Answer:* the default. Numbers follow the regional format everywhere.

**Q4. What does "Reviewed" require?** The default in D-L63 requires complete tier A and safety review and
accepted samples of 300 messages each in tiers B and C. Full review is the alternative. In that case L-D4 draws
no samples and records a frozen population after every entry has current approval. V-15 requires 100 % current
approval both at promotion and on release, and the 20-message allowance of §7.5.2 is removed. Update the Review
row of §7.5.3 and the promotion and release fixtures to match. The estimated burden rises from about 25,000
words to about 200,000 words per language.
*Answer:* not asked; the default stands.

**Q5. May the documented command-label override be removed?** The plan proposed removal in L-A5 and named it
in the next release notes. The build could then verify the source of every FileCat label. Usage of the old hook
is unknown. If existing users need a migration, retain the two override keys (`<command-id>`, `<command-id>#bar`)
as an ordinary desktop profile feature. In L-A5 move the compatible reader to
`<settings directory>/lang/<culture>.json` and document manual copying from the former location. Use the
pre-`Loc.Start` managed UI culture captured in memory, culture-to-parent lookup, a 1 MiB regular no-link
limit and plain text escaped at display. Recognize registered command IDs only. L-B2 applies the optional
text to displayed title and bar after the catalog has supplied the built-in values, with invariant IDs,
English search metadata and the compiled catalog still available as fallback. Reject directional controls,
line breaks and whitespace-only labels. The override is never read by terminal, elevated, root or worker
processes and never enters a payload or record. Retain the reader tests, add profile migration and elevated
absence cases in L-A5, use a display-only call in L-B2, and replace the deletion receipt, R-9, capability
paragraph and release-note sentence with the migration behavior.
*Answer:* the alternative. The labels stay as a setting of the desktop application, and the packages and documents
named here are written for it.

**Q6. What drafting budget is available?** The planning default retains the eleven languages and every
automated and safety check. Use the first two L-D2 batches as the first actual cost checkpoint and record
per-step totals and the remaining estimate before planning the L-D3 staffing. EX14's 414 million tokens and
840 agent-hours extrapolate drafting alone, with second-pass work billed separately. A smaller allocation
affects drafting capacity and the release schedule, with the established ship criteria deciding which
completed languages can be enabled. It leaves the eleven-language goal in place.
*Answer:* all eleven languages are drafted, without another question. The cost of the first two batches is reported
when it is known, and the work does not wait for a reply.

#### 9.2.2 Questions that the second dry run still produced, with the default an implementer takes

The implementer dry run was repeated once (§9.6.6). What its readers still asked stands here, one row per
question, with the answer the plan takes. A row binds like the text it refers to and wins where an older
sentence differs. "Corrected" means that the plan's text was changed and now says what the row says; a row
without that word is a default that the plan's text does not repeat. A package's implementer reads the rows
of the package (`Q-<package>-…`) and the cross-package rows of its stage (`Q-X-…`) first. What would change
a default is the evidence its row names, or the owner's word; the change is then confined to the place the
row names.

**Stage A: 110 questions** (51 decisions, 33 contradictions, 9 lookups, 17 test gaps), from a reader of the
plan as it stood before the second-round answers for Stage B were worked in.

| Question | Default |
|---|---|
| Q-L-A6-1 A start-up run without a valid object | The run is repeated once. If the repeat gives no valid object either, `Measure-Startup.ps1` ends with exit code 2 and prints that run's output |
| Q-L-A6-2 The `-Out` file and the percentile | One object: `version` 1; `pairs`; `a` and `b` with `folder` and `language`; `firstFrameMs` and `privateBytes`, each with `a`, `b` and `difference`, each of those with `median` and `p90`; `samples`, the written objects of every counted pair. The median of an even number of values is the mean of the two middle ones; the 90th percentile is the value at position ⌈0.9 n⌉ of the sorted list |
| Q-L-A6-3 Null stamp, language and rounding | A stamp that is `default(DateTime)` is written as `null`. L-A6 passes `"en"` as the language. Times are rounded to one decimal and written with the invariant culture |
| Q-L-A6-4 The log line of the start check | Corrected: the line's message begins with "Localization: "; the script reads `filecat.log` in the run's data folder before it removes the folder |
| Q-L-A6-5 First run of `-StartCheck` | L-A6 checks only that the modes refuse wrong parameters. L-A4 runs `-StartCheck en` on its published build as its last command and records it |
| Q-L-A6-6 Publishing for the measurement | `pwsh eng/publish.ps1 -Version 0.0.0-l10n -Runtime win-x64 -PayloadOnly -ArtifactDirectory artifacts/l10n/startup/a` (and `b`); the program is `publish/win-x64/FileCat.exe` under that folder [code: the script's parameters]. The merge base is published the same way from its temporary worktree. Without `-Sign` nothing is signed, and `-PayloadOnly` compiles no installer |
| Q-L-A6-7 `Compare-PackageSize.ps1` | Corrected: §7.5.5 defines the one-pair file comparison and L-A6 records a zero-difference self-comparison. Installed-tree size is separately measured. |
| Q-L-A1-1 Rules that need a later package's input | A rule whose input file or engine does not exist yet is not run; `validate` prints `note: <rule> skipped (<what is missing>)`. The key-name and plural rules therefore start with L-A2 and L-A3 |
| Q-L-A1-2 The tool and the serviced runtime | Corrected: L-A1 gives the host tool its portable settings and clears the inherited target runtime list (§4.14) |
| Q-L-A1-3 Samples of rule V-09 | A sample is defined by its length: the tool writes the letter `m` for every unit that `FORMATTING.md` §12 does not spell. In L-A1 the rule checks messages whose placeholders need no key-name table and no `Units` text; the others are checked from L-A3 on |
| Q-L-A1-4 "Fewer than four words" in rule V-17 | Words are the runs of letters and digits of the English text, placeholders not counted; for a plural or selector message the longest variant counts |
| Q-L-A1-5 Registry checks | `validate` checks every tag of the registry with `LanguageTag.IsWellFormed` (a file of `FileCat.Core/Localization` that the tool links from L-A1 on) and fails when one tag stands in two languages' lists. Both are part of rule V-02 for `lang/languages.json` |
| Q-L-A1-6 The first glossary file | Corrected: L-A1 uses the empty object and L-D1 supplies the content (§4.14 and `GLOSSARY.md` §1). L-A8 tests V-12 with a populated fixture |
| Q-L-A1-7 `messages.schema.json` | A JSON Schema (draft 2020-12) that states the table of `CATALOG_FORMAT.md` §4.1: the members, their types, the required ones, `additionalProperties` false. A catalog may begin with `"$schema"` pointing at it; the tool ignores that member |
| Q-L-A1-8 Field order | Not a rule of `validate`. `generate` and `sync` rewrite a catalog file in the table's order, and CI's check that they leave no difference enforces it |
| Q-L-A1-9 The `script` rule | L-A1 adds `ValidatorTests.V02_sample_is_written_in_the_declared_script` with the rule; the ledger row of D-L72 names L-A1 and L-A8 |
| Q-L-A1-10 Test of the dispatcher | L-A1 adds `ToolMainTests`: `Unknown_verb_is_usage_error_2`; `Version_prints_the_tool_and_format_versions`; `Root_is_the_nearest_parent_with_the_solution_file`; `Summary_line_counts_errors_and_warnings` |
| Q-L-A1-11 `KeyChord.cs` and unsafe code | `KeyChord.cs` uses the base class library alone and declares `KeyMods` itself [code]. `FileCat.Core` allows unsafe code [code]; the tool's project sets `AllowUnsafeBlocks` too, in L-A2, when it links `CatalogReader.cs` |
| Q-L-A2-1 The tables as literals | Corrected: byte arrays in `ReadOnlySpan<byte>` properties, not UTF-8 literals (§4.4) |
| Q-L-A2-2 Usings of a generated file | After `#nullable enable` the file has `using FileCat.Core.Localization;` and one `using` per further namespace that its signatures name, in ordinal order (the catalog gives an enum by its full name). `MessageIndex` and the `…Catalog` class are in `<Component>.Messages` |
| Q-L-A2-3 The example's summaries | Corrected: a summary shows the catalog's text with every placeholder in braces; the bullet states the rule. Fields `Key0`, `Key1`, … are numbered in the catalog's order of fixed chords within the area. The example's source catalog is the fixture `tests/FileCat.Localization.Tests/Fixtures/Jobs.messages.json`, which L-A2 writes so that `generate` gives the example |
| Q-L-A2-4 A member that the message does not list | Corrected: the generated default arm calls `Loc.MissingVariant` |
| Q-L-A2-5 Options of `compile` | Corrected: `--messages`, `--area`, `--catalog-class` and the effective input set of §4.14 |
| Q-L-A2-6 Types that L-A2 needs from L-A3 | L-A2 creates `MessageArg` with `Text`, `Name`, `Count`, `Enum` and `None`; L-A3 adds the other factories with their types. `UiLanguage.KeyNames` and `KeyNameTable` arrive with `KeyNames.cs` in L-A3. In L-A2 a `count` is written with invariant digits and no grouping |
| Q-L-A2-7 Details of the compiled form | The message index is in the order of the areas' file names, then of the messages in each file. A message without steps has no `k:` value. The four boolean options are bits 0 to 3 of the style byte, in the order `CATALOG_FORMAT.md` §10.2 lists them. A key with `chords` has one descriptor with the chord count and the chords after it |
| Q-L-A2-8 A damaged registry | The built-in entry is English, left to right, plural rule `one`/`other`, and the key names are the canonical key names of `KeyChord`. That holds after L-B1 too, because the canonical names do not depend on `DisplayNames` |
| Q-L-A2-9 `long` or `double` | `integer`, `plain`, `twoDigits`, `hex` and `invariant` take `long`; `decimal1`, `decimal2`, `fixed1` and `fixed2` take `double` |
| Q-L-A2-10 The pending diagnostics | Corrected in §§4.4 and 4.16.1. `Loc` keeps at most 32 pending lines until the entry point calls `Loc.FlushDiagnostics(Action<string> write)` after its log is open; the call writes them in order and clears the list, and later lines go to the same writer at once. An entry point without a log never calls it |
| Q-L-A2-11 The fraction path | Tested on `PluralRule` alone (`PluralRuleTests`): no public call formats a fraction |
| Q-L-A2-12 Formatter tests of L-A2 | L-A2 adds to `MessageFormatterTests`: `Substitutes_text_name_count_and_enum`; `Marker_is_the_entrys_position`; `Selector_picks_the_variant`; `Plural_slot_follows_the_count`. L-A3 adds the rest |
| Q-L-A2-13 The publish stop condition | Corrected: L-A2 runs the clean RID and publish-form qualification of `TESTS.md` §3.1 |
| Q-L-A2-14 The CI job's frame | Corrected: reuse the existing Linux SDK and hang setup, run the locked Release build and exclude release-trait methods from routine test steps. Enable test languages in that job from L-A8. |
| Q-L-A3-1 `decimal1` | Corrected: it does not group; the rows of `FORMATTING.md` §2.2 show it |
| Q-L-A3-2 Numbers inside the unit messages | A unit message takes its number as a `msg` value that `Fmt` has formatted (`LocalizedText.Of(MessageArg.Number(value, style))`), so one message serves every form; the `args` of the `Units` entries are as `FORMATTING.md` §16 lists them |
| Q-L-A3-3 Deferred entries | Every entry of `Units` and `Lists` is `deferred`. A selector entry's `args` begin with the selector |
| Q-L-A3-4 The list selector | A list is stored as its items and the list message; the value of `next` is computed when the text is rendered, for the language it is rendered in. `Loc.Defer` fixes no variant for a list |
| Q-L-A3-5 Encodings of the stored form | Corrected: §4.12.1 gives the units, argument fingerprint, path syntax and bounded envelope. A fixed key and fit step are derived from the descriptor and requested width. A chord list uses invariant chord strings. |
| Q-L-A3-6 Equality | Two texts are equal when they hold the same message of the same component with equal arguments, the plural count included and the step not; a stored text that did not resolve equals only a text with the same stored form; `Rendered`, `Foreign` and a value text are equal only to their own kind with an equal value |
| Q-L-A3-7 English forms | `date` is `yyyy-MM-dd`, `time` is `HH:mm:ss`, the minute styles drop the seconds, percent is the invariant `P0` pattern; no English form holds a no-break space |
| Q-L-A3-8 No-break spaces in English | Corrected: English output keeps its ordinary space in sizes and percentages |
| Q-L-A3-9 The `long` duration style | The two largest non-zero units of days, hours, minutes and seconds, the smaller one rounded half up; below one minute, seconds alone. The default style's edges are those of the helper that each call site uses today (`CONVERSION_RULES.md` §4 names the helper per style) |
| Q-L-A3-10 Rows and seeds of the format tests | The rows are the tables of `FORMATTING.md` §2.2 and §4 to §7 as written; a fixture language without a seed for a message uses the English text, and the test asserts the number's form alone. Corrected: fixed expected text and code points are fixture data. Use literal fixtures for injected formats and record any OS-specific system data as a separate expected row. The formatter itself never supplies the expected result |
| Q-L-A3-11 Escaping and shortening | L-A3 adds `ValueShorteningTests`: a name cut at a surrogate pair and at an escape token; a path on each kind of root. Separators are `\` and `/`; the root is the drive with its separator, `\\server\share\`, or the first `/`; when root, "…" and last segment exceed `max`, the last segment is shortened as a name to what remains after the root and "…" |
| Q-L-A3-12 Right-to-left detection | Corrected: reuse the pinned Unicode classification from `TerminalUnicode` through the Core table (§4.4). Class R or AL is strong RTL and class L is strong LTR. |
| Q-L-A3-13 Access keys in the formatter | L-C7 switches it on (slot flag `mnemonics`). A desktop process is one whose entry point set `Loc.AccessKeysForAvalonia`. An underscore in a placeholder value is doubled there |
| Q-L-A3-14 `Loc.Regional` before `Start` | The invariant format, also in a worker and in the benchmark program |
| Q-L-A3-15 The benchmark's catalog | Corrected in L-A3 and `CONVERSION_RULES.md` §8.6. Its file is `tests/FileCat.Localization.Benchmark/Messages/Bench.messages.json`; `parts.json` lists the component under `extraComponents` with that folder, so `validate` and `generate` see it; `sync` skips it (it is English-only). Every entry has the role `label` and the note "Benchmark text; never shown." |
| Q-L-A3-16 The benchmark program | No arguments; each number is the best of five repetitions; `Deferred` measures `Loc.Defer` and one `ToString()`. `Measure-Lookups.ps1` takes no parameters, prints the program's object and exits with its code |
| Q-L-A3-17 `EnglishDetails` | For an `AggregateException`, the details of each inner exception in order, separated by a line feed; no final line end; an empty message gives the exception type's name |
| Q-L-A3-18 Command titles before L-B2 | The default command source returns `LocalizedText.Rendered(title)` of the registry's string |
| Q-L-A3-19 Empty parts and `moreCount` | A part is empty when it is `null` or a value text of an empty string; a message is never empty. `moreCount` is the number of items that the list leaves out. `Bullets` joins its lines with a line feed |
| Q-L-A3-20 `DisplayNameEscaping` | `src/FileCat.Core/Resources/DisplayNameEscaping.cs`, internal, in `FileCat.Core` [code]: the formatter calls it where it is |
| Q-L-A4-1 The reported unknown ID | `LanguageDecision.Diagnostics` (a list of strings, empty when nothing is reported) carries it; the text is "Localization: unknown language <id> in <source>; using <result>." |
| Q-L-A4-2 The argument walk | Corrected: `LanguageArguments.Take` reads only the entry point's defined slot and returns the selection and remaining vector together (§4.7.1) |
| Q-L-A4-3 Decisions that end in English | `Source` is the source that was tried last; `MatchedSystemTag` is `null`. `Match` returns the language and the tag as a pair. `canShow` is asked for the offer's language too |
| Q-L-A4-4 Reading and updating the choice file | `Update` creates a missing file; an oversized, linked or unreadable file is left as it is and the update reports failure (the Language row then says that the choice could not be saved). `Read` treats a member of the wrong type as absent. An elevated process never reads the file |
| Q-L-A4-5 Cultures | Corrected: apply the final MUI policy of §4.7.6, including a null reset where required. `Start` checks the invariant setting without creating a named culture. A test language uses the English managed UI culture when it is available |
| Q-L-A4-6 Entry points of the terminal | Corrected: the producing entry point selects once before rendering and passes the consumed vector to its paired entry (§4.16.2). The worker roles are covered by `LocStartTests.Worker_roles_start_in_English` |
| Q-L-A4-7 The native bootstrap and the extra arguments | `NativeBootstrap.cpp` forwards its whole command line to the managed helper without checking its form [code], so the pair passes from L-A4 on |
| Q-L-A4-8 Child-process tests with one language | The Probe takes `--registry <fixture file>` and `--system-languages <list>`; the tests give it a fixture registry with `en`, `de` and `qps-ploc` and a fixed system list |
| Q-L-A4-9 Pending diagnostics in the Probe | The Probe takes `--log <file>` and flushes into it (Q-L-A2-10) |
| Q-L-A4-10 The second screenshot tool | `eng/Screenshots` builds the assembly `Screenshots`, which `FileCat.App` does not name in `InternalsVisibleTo` [code]; L-A4 adds the entry |
| Q-L-A4-11 `--ui-language` in each parser | Corrected: the prefix or suffix, both spellings and malformed or repeated-option behavior are in §4.7.1 |
| Q-L-A5-1 The pin and the Probe | Corrected: the Probe and the benchmark opt out. The initializer sets the variable unconditionally; a test that needs another value gives it to the child's environment |
| Q-L-A5-2 Proof of the pin | `PinnedLanguageTests.Every_test_project_and_tool_compiles_the_pin` reads the project files under `tests/`, `eng/Screenshots` and `tools/FileCat.InstanceSmoke` |
| Q-L-A7-1 The first record's exemptions | Corrected: the counts as found, Stage A's own markers included |
| Q-L-A7-2 `check` over unconverted files | Exit code 0 when no enforced file has a finding; findings of files that are not enforced are counted, not printed (`--all` prints them). The error for an enforced finding is the rule's own ID |
| Q-L-A7-3 Which `csc.rsp` | The file `obj/Release/net10.0/l10n/csc.rsp` of the project (the newest target framework folder when there are several); a file older than the project's newest source file is an error of the tool ("build first") |
| Q-L-A7-4 Writing the response file | With `ProvideCommandLineArgs` set to `true`, a target after `CoreCompile` copies the compiler's command line (`@(CscCommandLineArgs)`) into the file; a skipped compile leaves the file of the last compile; generated sources are in it like any other; the property is set for every project under `src/` |
| Q-L-A7-5 Lists of `positions.json` | L-A7 writes the lists from `TOOL inventory --sinks` and from the EX1 lists, which this plan's scratch area held and which are therefore regenerated: `keyMethods` is every method whose parameter receives a key name in the baseline, P-09, P-12 and P-13 get their lists the same way, P-06 and P-07 share one list by design, and the three `Header` properties are those of `MenuItem`, `TabItem` and `HeaderedContentControl` |
| Q-L-A7-6 Totals and the 5 % rule | Corrected: the part counts are top-level units (`CONVERSION_RULES.md` §8.4). The 5 % rule compares the analyzer's count per project with the sum of the three columns of `INVENTORY.md` §2.1 for that project |
| Q-L-A7-7 `rename` and translation files | L-A7's `rename` changes source catalogs, accessors and code; L-A8 extends it to PO files and ledgers and adds `PoFileTests.Rename_moves_the_entry_and_its_ledger_lines` |
| Q-L-A7-8 The verb `name` | L-A7 adds it with `--area`; `RewriterTests.Name_verb_prints_the_algorithms_name` |
| Q-L-A7-9 Reading git | The tool starts `git` with `merge-base HEAD origin/main` and `diff --name-only`; without a `main` on the remote or without `git`, the option that needs it ends with exit code 3 and the message says so |
| Q-L-A7-10 Mechanical rules that need meaning | The rewriter writes the proposal with `"review": true` and the note "Proposed by the rewriter: check the meaning."; the generated note of a message is its sink's role phrase from `CONVERSION_RULES.md` §2.3 followed by one sentence per placeholder, "{name}: <the placeholder type's description of `CATALOG_FORMAT.md` §5.2>." |
| Q-L-A7-11 Project keys of texts outside C# | Corrected: `FileCat.Native` for C and C++ sources, `FileCat.Setup` for the installer scripts, `FileCat.System` for the operating-system files, wherever the files lie |
| Q-L-A7-12 What `ratchet --update` may do | It lowers `findings`, adds a project and raises `exemptions` only when the same change adds as many markers; it never raises `findings`. The union test asserts that two branches' `converted` lists merge to their union |
| Q-L-A7-13 Globs of `parts.json` | The patterns of `Microsoft.Extensions.FileSystemGlobbing` (`*`, `**`, `?`), with character classes written out as several patterns and exclusions as a second list `exclude`; the three `CommandRegistry` rows name the parameters `title`, `description` and `words` |
| Q-L-A7-14 Evidence from CI | The job uploads `artifacts/l10n/` as an artifact. The pushes of L-A7's two throwaway branches need the owner's OK, like every push; the package asks for it once |
| Q-L-A7-15 "Technical by their shape" | Not computed. The stop condition counts the statements that got a marker of the kind `technical` in the package's own trial conversion of one part (L-B2a); more than 25 there stops the package |
| Q-L-A7-16 The SDK in a test process | The tests read `DOTNET_ROOT`, and when it is not set, the folder of the `dotnet` on `PATH`; `BUILD` and `L10N-TESTS` need one of the two |
| Q-L-A8-1 PO comments | The comment of a placeholder is "{name}: " followed by the type's description of `CATALOG_FORMAT.md` §5.2. Flags stand in ordinal order; obsolete entries stand last, in their old order. A batch takes role and type texts from the same table |
| Q-L-A8-2 A Draft whose English changes | It keeps its translation, gets `#\| msgid` with the old English and the flag `fuzzy`, and counts as "Needs review" in `stats`; an empty entry gets nothing; a plural entry gets `#\| msgid_plural` too; a second change replaces the previous text |
| Q-L-A8-3 Count of demoted entries | Corrected: `validate` prints it; the build prints nothing |
| Q-L-A8-4 The pseudo-language's steps | Vowels are doubled once more only while the text is below its target length; the 30-character test looks at the English text; the final punctuation mark is the last character when it is one of `. : ! ? …`; `(_X)` stands before the closing bracket |
| Q-L-A8-5 `Language` of a PO header | The language's ID when it has no `posix` name |
| Q-L-A8-6 The English-only marker | An empty manifest resource with that logical name, added by the embedding target; the reader takes a resource for a language only when its name begins with `FileCat.Catalog.` and ends in a registered language ID |
| Q-L-A8-7 `payload` in the packaging scripts | Each of the seven scripts calls it once on its staged application folder after staging, with the tool's built assembly, and ends when it returns 1; none passes `--baseline` (the release check does) |
| Q-L-A8-8 Workflow files | `FileCatTestLanguages=true` goes into `.github/workflows/ci.yml` and into the generated GitLab baseline; the release workflows do not set it |
| Q-L-A8-9 The steps for a pseudo-language | Steps 1, 3, 4 and 6 of `TRANSLATION_GUIDE.md` §10.1; `language add` takes a pseudo-language's plural rule from its registry entry and prints no CLDR set. The receipt records the four steps |
| Q-L-A8-10 Normalizations of `draft import` | Exactly those of `FORMATTING.md` §10 marked "normalized", applied when the language's entry asks for them; nothing else is changed |
| Q-L-A8-11 Words and plural samples of a batch | Words are counted as in Q-L-A1-4. A batch's plural samples are the sample numbers of the language's categories from the CLDR file |
| Q-L-A8-12 The release-form test | Corrected: skipped locally when the variable is not set. The separate output is made by building the one project `src/FileCat.Core` with `-p:FileCatTestLanguages=false -o artifacts/l10n/release-form` |
| Q-L-A8-13 What `CellWidth.cs` depends on | The three members use the package `Wcwidth` and the ambiguous-width setting, which L-A8 passes to them as a parameter so that the file needs nothing else of the terminal |
| Q-L-A8-14 `CatalogForTests` | Corrected by the Stage B answer (Q-L-B4-1), with one change: L-A8 creates it, because `CatalogCompletenessTests` uses it first |
| Q-L-A9-1 The terminal's count before conversion | An unconverted terminal text is a `string` and so of the kind `data`; the count of bracketless `message` texts cannot show it. The terminal's proof is the Unconverted check (it matches `data` texts too) and the analyzer's zero; the Stage B close-out runs the check over both `texts.tsv` files with the units report of all parts |
| Q-L-A9-2 The bracket predicate | A text has its brackets when it begins with `[` and ends with `]` after trimming, access-key marker and trailing "…" or ":" aside. The texts that never get them are those of `CATALOG_FORMAT.md` §11 |
| Q-L-A9-3 The expressions of `sweep-data.txt` | A number with group separators; a size (number, space, unit); a date; a time; a key chord in display form; one regular expression each, one per line, after the sample's names and paths |
| Q-L-A9-4 Details of the sweep | The cursor stands on the sample's first file and nothing is marked unless the command needs a mark, then the first two files; the second panel shows the sample's second folder; the picture is taken after the second idle frame; the sample lives in the run's temporary folder; a command that would use the recycle bin runs against the tool's fake bin |
| Q-L-A9-5 `--compare-layout` before L-C3 | It reports and exits with 0. The exit code by the accepted places starts with L-C3 |
| Q-L-A9-6 The fixture session | `TerminalScenarioSession`, a `LocalTerminalSession` over the fixture folder with a recording frame; it is idle when its work queue is empty; paste is sent as the bracketed-paste sequence; the fixture's files are those `TESTS.md` §9 lists, and each recorded frame carries the page kind |
| Q-L-A9-7 Relative output paths | Relative to the repository's root |
| Q-L-A9-8 Tests of the Unconverted check | L-A9 adds fixture files under `tests/FileCat.Localization.Tests/Fixtures/sweep/` and `LayoutSweepScriptTests`: `Unconverted_lists_a_literal_and_a_fitting_interpolation`; `Data_and_other_parts_are_not_listed`; `Texts_file_has_six_columns_with_escapes` |
| Q-L-A9-9 The layout report's details | `overlap` and `clipped` are judged within the picture itself, not against English; `what` is one of `clipped`, `overlap`, `truncated`, `outside`; `bounds` are in the window's device-independent pixels; `control` hashes the control's type name and its path of names from the window |
| Q-L-A9-10 `ILayoutReportText` | Corrected: L-A9 adds the interface and the drawn-control support of `TESTS.md` §5.1. L-C3 adds `Place` with the report field and trim allowlist |
| Q-L-A9-11 Options of the sweep | L-A9 writes every option of `TESTS.md` §5.1. `-Sizes` defaults to `1280x720` |
| Q-L-A9-12 The names baseline | L-A9 writes it; L-B1 refreshes it in its first commit, which is the commit before Stage B's first text change |
| Q-X-1 Other languages in the tests of L-A2 and L-A3 | L-A2 adds `Loc.UseForTest(string languageId)` and `Loc.AddCatalogsForTest`; L-A3 adds the optional parameters. The tests take their languages from fixture catalogs that they compile in memory with `CatalogWriter` from texts in their own fixture files; reading PO files stays L-A8's |
| Q-X-2 Evidence that arrives with a push | A branch is pushed when its merge request is opened, with the owner's OK. Until that pipeline has run, the ledger rows of the packages in it say "local" and name the workstation's run |
| Q-X-3 Markers of Stage A's own literals | Each Stage A package writes the marker for its own literal (the runtime's failure texts are `technical`); L-A7's first record counts them |

**Stage B: 100 questions** (33 decisions, 44 contradictions, 6 lookups, 17 test gaps), from a reader of the plan
as it stood before the Stage C and Stage D answers of the first round were worked in.

| Question | Default |
|---|---|
| Q-L-B1-1 Baseline fixtures of L-B1 | Corrected: §7.3, L-B1 names the four fixtures, their paths and what each holds |
| Q-L-B1-2 The macOS column of the key fixture | Corrected: written on the workstation; the third column is the second with `Meta+` replaced by `Cmd+`, the baseline's one difference between the systems [code]. Order: `TESTS.md` §1 |
| Q-L-B1-3 Project of `KeyNamesTests` | Corrected: Localization.Tests; it reads the Core.Tests fixture as a linked content item |
| Q-L-B1-4 Area `Errors` | Corrected: written by hand by L-B1; 42 texts, in every place |
| Q-L-B1-5 The four `Errors` entries | Role `error`. The selector placeholder of `Foreign` and `ForeignNoDetail` is `kind` (enum `ErrorClass`). Notes: for those two, "A sentence for a kind of failure. The system's own message follows in quotation marks and stays in the system's language."; for `WindowsError` and `Errno`, "The operating system's number for the error." `safety` is absent |
| Q-L-B1-6 Names and files of new typed values | Corrected: `CONVERSION_RULES.md` §5.1 names the type and member of T-08, T-11, T-12, T-14, T-18, T-19, T-25, T-26, T-27, T-29, T-33 and T-35; §5 gives the rule for the file and the visibility. T-53: `OperationRowAction` for the Operations view; for the Disk usage menu, the enum `DiskSpaceMenuItem` with one member, the item that is looked for |
| Q-L-B1-7 `DriveTag.DriveType` | Corrected: it stays, marked `[DisplayText]`, until the package of its file makes it a message |
| Q-L-B1-8 T-26 | Corrected: `BrokerPurpose`, two literals per reason in L-B1, the selector message in L-B7 |
| Q-L-B1-9 T-08 | Corrected: `InterruptedJob.AdvisesNewTransfer`, added by L-B1; §4.12.3 names the same member |
| Q-L-B1-10 T-36 | Corrected: replaced by the error class; `INVENTORY.md` §6 and the marker list say so |
| Q-L-B1-11 The holder of `StateSaveProblem`'s key | Corrected: no key constant; `Fault.SetReason` and `Fault.Reason<T>` (`CONVERSION_RULES.md` §5) |
| Q-L-B1-12 How an exception carries a reason | Corrected: a property on FileCat's own exception types (T-18, T-19), `Fault.SetReason` on others (T-20). T-49 uses the property of T-18 |
| Q-L-B1-13 Grammar of `KeyNames.TryParseDisplay` | Modifiers and key joined by `+`, modifiers in any order, without regard to case, spaces around `+` ignored. A name is accepted when it is the `name`, `windows`, `linux`, `macos` or `terminal` name of a key or modifier in the UI language's table or in the English table (not the spoken names). The Settings box tries `TryParseDisplay` alone, which looks for a shown name first and falls back to `KeyChord.TryParse`: `TryParse` takes any word for the name of a key, so asked first it would store a translated name as a key that no keyboard has. A modifier alone ("Ctrl+") is refused. A name that two keys share in one table is a validation error of the table (rule V-02 of `lang/keynames.json`), so it cannot occur |
| Q-L-B1-14 `KeyNames.Display` without a use | Corrected: an overload without the parameter uses `KeyNames.DefaultUse`. L-B1c writes `KeyNames.Display(chord, KeyNameUse.Terminal)` in `FileCat.Terminal`; L-B12 may drop the argument once the initializer exists |
| Q-L-B1-15 Test project of three classes | Corrected: `TESTS.md` §4.5 states the rule that the table follows |
| Q-L-B1-16 Seam of the per-row methods | Corrected: where a branch needs a window or a page, the decision moves into an `internal static` member that the test calls |
| Q-L-B1-17 Markers of T-44 and T-45 | Corrected: both `stored-form`; T-44 by L-B12, T-45 by L-B3 |
| Q-L-B1-18 Project of a site | Corrected: the text-flow report gives each site's path; the commit follows the project |
| Q-L-B2-1 Search between L-B2 and L-C7 | `CommandSearch.Rank` and `TerminalFuzzy.Filter` read the rendering of `Title` and `Loc.Keywords(Keywords)`, the UI language alone, which in an English build is today's behavior. `EnglishTitle` and `EnglishKeywords` exist from L-B2 and get their reader in L-C7. No member of `CommandDefinition` stays a `string` |
| Q-L-B2-2 Fixture and listed changes | `command-texts.tsv` is edited for rules E-04 and E-05 where a description names the bin or spells a key; the receipt lists the lines (`TESTS.md` §1) |
| Q-L-B2-3 `Titles_that_differ_by_system_select_by_HostSystem` | The method does not use the registry: for each title that is a selector over `HostSystem` it calls the accessor with each of the three values and compares with that system's line of the fixture |
| Q-L-B2-4 Exception texts of the runtime | Corrected: decision D-L06 excepts them; they carry the marker `technical` |
| Q-L-B3-1 Rows of §4.12.3 in L-B3's files | Corrected: §7.3, the paragraph after the Stage B checklist |
| Q-L-B3-2 `NamesPath` for foreign and rendered text | True when an argument of the type `path` or `name` equals the path or its file name, and also when a `text` argument or a rendered value contains the path (ordinal). So a summary repeats no path that the words already hold, as today |
| Q-L-B3-3 Test of `ErrorText.Describe` | L-B3 adds `ErrorTextTests.Describe_keeps_its_nineteen_sentences` with the fixture `tests/FileCat.Core.Tests/Baseline/error-advice.tsv` (error class, sentence), written before part a; L-B16 adds only `Describe_falls_back_to_ForPeople` |
| Q-L-B3-4 Requests behind `job-titles.tsv` | The test class holds the list `JobTitleCases`: for every job kind one request with the source `report.txt` and one with `a.txt`, `b.txt`, `c.txt`, from `/fixture/source` to `/fixture/destination`, and one more case for every further branch of `Describe` that yields another title. The file's first column is the case's key (`<kind>-one`, `<kind>-many`, `<kind>-<branch>`); the writer and the test use the same list |
| Q-L-B3-5 The package in a `pending` marker | The words in the parentheses are free text. The package that removes the last use deletes the helper (checklist step 4); the close-out finds what is left |
| Q-L-B4-1 `CatalogForTests` | Corrected: L-A8 creates `tests/Shared/CatalogForTests.cs`. It uses the managed and nonmanaged source catalog roots and `lang/languages.json` (`TESTS.md` §2). L-B4 links it into the CAB test project. |
| Q-L-B4-2 The Singular table | Corrected: its `docs.json` entry has `"form": "one"` |
| Q-L-B4-3 Enums in linked files | Corrected: an enum that the project compiles; `HostSystem` and `OneOrMany` are linked when needed |
| Q-L-B4-4 Who writes `ref` | Corrected: by hand, from the document's rows; `<section>` and `<n>` are defined in §7.3, L-B4 |
| Q-L-B4-5 Test of the linked-file check | L-B4b adds `GeneratorTests.Linked_file_that_uses_another_area_is_refused` (a fixture project with one linked file) |
| Q-L-B5-1 Which rows are L-B5's | Corrected: every row that the paragraph "Packages" of §4.12.3 gives to no other package |
| Q-L-B5-2 `ColumnProfile.DisplayName` | Corrected: `ColumnProfile` is a type of `FileCat.Core` [code], so its five names are messages of that component, in the area of its file: `ColumnProfileDetails`, `ColumnProfileBrief`, `ColumnProfileFull`, `ColumnProfileMedia`, `ColumnProfileLinks`. L-B5 creates them with the member, which returns `LocalizedText`; the showing files read the member |
| Q-L-B5-3 The heading line of rule R2 | The date is the record's own capture time: the retained review's time stamp and the recovery review record's time of saving; a record without one shows the file's last write time. Message: `App.Reports.RecordedInEnglish`, created by L-B5 in the file that shows the documents; L-B11 finds it converted. An English UI shows no line. (Corrected with L-B5: filecat-tui opens no reviewed record and no retained review, so it has no such message) |
| Q-L-B5-4 The CSV method | Corrected: it belongs to `AnalysisReportLanguageTests` (L-B6) alone |
| Q-L-B5-5 Projects of two classes | Corrected: §7.3 names the projects of `TESTS.md` §6 |
| Q-L-B5-6 Name of the edit session class | Corrected: `SessionRecordTextTests` |
| Q-L-B5-7 Files for the text-flow run | The files that declare the record types of `INVENTORY.md` §7.4 and the files that read or write them, found with `git grep -l` for each type name under `src/`; the receipt lists them. The two questions of §7.4: a `Problem` text that is made from words is converted by rule R3 (logged and stored in English); a parent that shows a worker's standard error shows it as a foreign text (`MessageArg.Text`) |
| Q-L-B5-8 Missing methods | Added to the classes of `TESTS.md` §6 by L-B5: `JournalTitleTextTests.Permissions_journal_title_is_a_reference`; `JournalTitleTextTests.Intent_problem_is_stored_in_English_and_shown_in_the_UI_language`. `Nested_undo_title` asserts that the title of an undo of an undo renders with both parts in the UI language |
| Q-L-B5-9 Hand-written messages of L-B5 | Names come from `TOOL name` where the plan gives none; role and note as for any message. `Core.Jobs.IntentProblemSelectSourcesAgain` is the baseline's sentence: "Select the sources again to review a new transfer." [code] |
| Q-L-B5-10 Capture sites of the terminal | None: no file of `src/FileCat.Terminal` writes a text file at the baseline [code]. The terminal neither shows nor saves a captured document (corrected with L-B5) |
| Q-L-B6-1 Paths in the Disk usage report | Corrected: whole, in cells of their own, escaped by the report's helpers as today; not `quoted` |
| Q-L-B6-2 Column names and worded values of the CSV | Constants of a class marked `[Tokens]`: a program reads the file. The scope is there for the numbers and dates |
| Q-L-B6-3 `kind` of a do-not-translate entry | A standard is `format`; an architecture is `technology`; a command-line option is `identifier` |
| Q-L-B7-1 Isolation in the helper | Corrected: switched on by L-C7, with the desktop's |
| Q-L-B7-2 Isolates in the result file | Corrected: every text the helper writes there passes `TextDirection.StripIsolates` |
| Q-L-B7-3 Proof of an English-only catalog | Answered by the first round's Stage D answers: `parts.json` lists the English-only assemblies, they carry the marker resource, and `payload` checks it (`CONVERSION_RULES.md` §8.6) |
| Q-L-B9-1 Search over shown text | A comparison of shown text with words a person typed is not a text-flow finding. The statement carries `// l10n: same-process (search over shown text)`, and the searched members keep `[DisplayText]`. L-C7 leaves the comparisons where they are (each front end keeps its rule, `UI_AND_PLATFORMS.md` §6) and uses `CommandSearchMatcher` for folding and word splitting; the markers stay |
| Q-L-B9-2 Console text and the English scope | Corrected: no scope; `ConsoleText` from L-C10, plain console writes until then |
| Q-L-B9-3 `StartupOptions.LinkDraftProblem` | L-B9 |
| Q-L-B9-4 Log of an error notification | L-B9 adds `NotificationLogTests.Error_notification_is_logged_in_English` (App): under `qps-ploc` the log line holds the English text |
| Q-L-B9-5 Picture worker codes | The converter reads each site: a site's code is the one whose meaning in T-59 matches the site's condition; the receipt lists site and code, and `PictureWorkerReasonTests` covers every code |
| Q-L-B10-1 Role `proposedName` | Checklist step 3 includes it: the converter gives the role to a message whose text becomes the initial text of a name box or a proposed file name. A name that is generated without being shown is a literal with the marker `stored-form` |
| Q-L-B11-1 Messages for stored tokens | One message per token, named `<Subject><Token>` in PascalCase (`PanelRuleAttributeSize`, `ChartNameTreemap`); a `switch` over the token picks it. No enum is added |
| Q-L-B11-2 `{x:Static}` and internal accessors | Corrected after a probe [EX16]: an internal member is refused; the accessor members are `public` in their `internal` class |
| Q-L-B12-1 Example of rule C-01 | Corrected |
| Q-L-B12-2 Technical lines in the help text | Corrected: `LocalizedText.Of(MessageArg.Code(line))`, one per line |
| Q-L-B12-3 The terminal's invariant format | Corrected: L-A4 sets it; L-B14 removes it and its test method |
| Q-L-B12-4 Test classes of L-B12 | Corrected: the four classes and the padding method |
| Q-L-B12-5 Texts in files of later parts | L-B12 converts them where they stand. A message takes the area of its file; the typed-word sentences are in `Session`, because their code moves to `LocalTerminalSession.Words.cs`. The receipt of L-B12 lists them; the later part's `rewrite` finds them converted |
| Q-L-B12-6 `Put` in a right-to-left language before L-C8 | Corrected: logical order in every language until L-C8 |
| Q-L-B12-7 Scenario coverage | Corrected: `ScenarioCoverageTests`, with the last commit of L-B14 |
| Q-L-B12-8 Test of the padding helpers | Corrected: the method arrives with L-B12 |
| Q-L-B15-1 Proposed file names of Disk usage | Corrected: L-B15 is in the package list of `StoredNameDisplayTests`; it adds `Proposed_analysis_names_keep_their_stamp` |
| Q-L-B16-1 Bundle strings | Corrected: nothing is generated for the bundle in L-B16 |
| Q-L-B16-2 Names of the messages | Corrected: plan-given names first, `TOOL name` otherwise |
| Q-L-B16-3 AppStream keywords | Corrected: one message, `AppStream.Keywords`, split at `;` |
| Q-L-B16-4 The winget output | Corrected: the fragment `winget.en-US.yaml`; the script change is L-B16's |
| Q-L-B16-5 Desktop entry and scripts | Corrected: `eng/package-linux.sh` calls `system` from L-B16 on and keeps no text line of its own |
| Q-L-B16-6 Options of the native build steps | Corrected: §4.10 |
| Q-L-B16-7 Details of `setup` and `system` | A message name is unique within the component `FileCat.Setup` (rule V-02 for that component). In an `.isl` file a line break is `%n` and a percent sign `%%`. Winget's tags are one message of the role `keywords`, `Winget.Tags`, split at `;` |
| Q-L-B16-8 "Closing FileCat..." | The fixture `installer-texts.tsv` is edited for rule E-07 (that line); a line that the script builds in `[Code]` is compared after its `%1` is replaced by the baseline's value |
| Q-L-B16-9 The signing run | The receipt shows what `Get-PayloadFolders` returns for both products, obtained by loading that function in an unelevated PowerShell on the workstation: the two text folders are in it. The signed run itself is the owner's, at the next release; this plan adds no gate for it |
| Q-L-B16-10 How `NativeTextTests` builds | It compiles the program's source file directly with the pinned compiler that the product's build file uses (the same executable and flags, read from that file), with `FILECAT_TEXT_TEST` defined and the fixture header on the include path. Q-L-B16-20 names the files |
| Q-L-B16-11 The unprobed include | Stop condition of L-B16: the first CI compile fails on `#include AddBackslash(TextDir) + "Languages.iss"` or on `/DTextDir`. Fallback: the compile script copies the text files into `eng/installer/generated/` (ignored by git) and the scripts include them by that fixed relative path |
| Q-L-B16-12 The code of the frame | The number is the one that `ErrorText.Classify` and `ClassifyErrno` classify by today, taken by the same expressions; where `Classify` decides by the exception's type alone, the code is `exception.GetType().Name` |
| Q-L-B16-13 Helpers at the close-out | Corrected: those whose row says that they go |
| Q-L-B16-14 `Rendered` at the close-out | Corrected: one condition, counted by `TOOL inventory --summary` |
| Q-L-B16-15 The third entry of `converted` | Corrected: `"scanned"` |
| Q-L-B16-16 A value text in `texts.tsv` | Corrected: kind `data` |
| Q-L-B16-17 Growth of `sweep-data.txt` | A package may add an entry for a text that a value produces (a sample's name, a version, a volume label, a path of the throwaway profile, another program's message). The receipt lists each new entry with the place that shows it; the merge request's reviewer reads them; `-Check Unconverted` refuses an entry that matches an A-01 literal of the units report |
| Q-L-B16-18 The three whole-solution runs | Corrected: record explicit whole-solution runs on all three systems and the separate shard evidence from the whole matrix |
| Q-L-B16-19 The policy tail | Corrected: compared without the tail |
| Q-L-B16-20 Build files of the terminal launchers | `eng/package-terminal-windows.ps1`, `eng/package-terminal-linux.sh` and `eng/package-terminal-macos.sh` compile them [code]; `eng/Build-PrivilegedBootstrap.ps1` names the launcher too |
| Q-X-1 Order of check and build | Corrected: the build comes first |
| Q-X-2 False matches of the Unconverted check | Corrected: A-01 literals only; each remaining line is explained in the receipt |
| Q-X-3 The number "before the part" | Corrected: reported, not compared |
| Q-X-4 The two new lines in English | Corrected: neither exists in an English UI or inside an English scope |
| Q-X-5 Default shortening | A name over 80 displayed units, a path over 160 or a foreign text over 256 inside a sentence is shortened where today it stands whole. Corrected: this is rule E-15 of `CONVERSION_RULES.md` §6 now. Where the replaced helper had its own limit, the converter writes that limit as the placeholder's `max` (checklist step 3). A value that stands alone is never shortened |
| Q-X-6 Invariant stamps | A stamp formatted with `CultureInfo.InvariantCulture` and a constant pattern is an identifier: it is passed as a `code` value, and rule A-05 does not report such a call. `DiskSpaceViewModel.FileStamp` stays as it is |
| Q-X-7 Who converts a report builder | Corrected in `TESTS.md` §4.6: the package whose part holds the builder's file; the lists of §6.1 and §6.4 are summaries |
| Q-X-8 Builders of rule R5 | Every builder whose result a person copies, saves or sees in a report window; `SpokenReport` is none (it is accessible text), `StorageCallEvidenceText` and `PermissionOperationReport` are. `Fmt.LanguageLine()` is `null` inside an English scope |
| Q-X-9 Tests and the regional format | L-A5's `tests/PinUiLanguage.cs` also sets `CultureInfo.DefaultThreadCurrentCulture` and `CurrentCulture` to `en-US` in its module initializer, so a test host formats alike on every machine; a test of another format uses `Loc.UseForTest` |
| Q-X-10 Part counts and inventory totals | Corrected: the parts count top-level units; the 1,096 and 135 are nested units and 43 exception texts that EX1 classed apart [tool] |
| Q-X-11 Plan-given names | Any full message ID that this plan writes in code font is plan-given. In step 3 the converter replaces the rewriter's proposal for such a text by the plan's name. The areas `Names` and `Counts` exist in every component that has such messages |
| Q-X-12 A name selector over more than 24 members | One message per member, named `<Enum><Member>`, and a `switch` in the `DisplayName()` extension |
| Q-X-13 Projects without a part | The managed terminal hosts belong to part L-B12a, `FileCat.ArchiveWorker` and the project folder of `FileCat.Archives.Writing` to L-B4b; L-A7 writes these globs into `parts.json` |
| Q-X-14 Ledger rows | The rows of D-L31, D-L32, D-L15 and D-L33 count the classes of `TESTS.md` §4.6 and §6 that their packages add; L-B16 is the last package of D-L33 |
| Q-X-15 Form of a baseline file | Corrected: `TESTS.md` §1 |

**Stage C: 94 questions** (37 decisions, 23 contradictions, 12 lookups, 22 test gaps), from a reader of the
plan with the second-round answers for Stage B in it.

| Question | Default |
|---|---|
| Q-L-C1-1 A stored test language | Corrected: §4.7.6 says what §4.7.5 says, that a test build honors a stored test language. The renamed method is `LanguageSelectionTests.Stored_test_language_is_ignored_in_a_release_build`, which L-C1 adds beside `Stored_test_language_is_used_in_a_test_build`; L-C1 changes `Decide` for it |
| Q-L-C1-2 What the front ends read after the start | Corrected: the final decision is the source for the stored choice, read-only state and notices (§4.7.6). On showing a disabled-language notice, add its ID to `disabledNoticeShown` and keep the stored language (§4.7.5). |
| Q-L-C1-3 The English "(Language)" suffix | Corrected in §4.15. The row's label is the message `App.Settings.LanguageRowLabel` followed, in a UI that is not English, by the fixed word `(Language)`, a literal with the marker `technical (shown so that the row can be found in any language)`; §4.15 lists it |
| Q-L-C1-4 The text of `CloseName` | "Close" |
| Q-L-C1-5 Tooltip and accessible name of a list item | The endonym, the English name and the state word, joined with `Fmt.List`, for every kind of item; the item "System default" has its own text alone; a test language shows its ID as both names and the state word "Test" |
| Q-L-C1-6 Where "(after restart)" shows | After the chosen item's text in the closed list. Below the row at most two sentences stand, in this order: the reason why the row is read-only (elevated, or a newer file), else the override's source; then the after-restart sentence |
| Q-L-C1-7 The desktop's notice for a disabled language | Shown as a notification by `App.axaml.cs` after the start-up notifications, from `Loc.Decision.Notices`; its message is `App.Startup.LanguageNoLongerIncluded` |
| Q-L-C1-8 The alert for a refused restart | In the UI language; the title is the product's name and the one button is the message `App.Dialogs.Ok` |
| Q-L-C1-9 The terminal's offer | One `fit` message whose text is the offered language's sentence; the English sentence follows it as a second line, the message `Terminal.Session.OfferEnglish` rendered with `ToEnglish()`; the two are joined by `Fmt.Lines` |
| Q-L-C1-10 Cursor and stored choice on the terminal's page | The cursor starts on the stored choice, which is marked with the page's selection mark; moving the cursor stores nothing until Enter |
| Q-L-C1-11 Another list of languages in a test | `LanguageRegistry.UseForTest(IReadOnlyList<UiLanguage> languages)` (internal, returns a scope); a list with English alone makes `HasChoice` false |
| Q-L-C1-12 Inputs of `LocResolveTests` | The internal overload `Loc.Resolve(string? choice, Func<UiLanguage, bool>? canShow, IReadOnlyList<string> systemLanguages, IReadOnlyList<UiLanguage> registry)`. `Decision_is_the_last_of_Start_and_OpenProfile` runs in the Probe |
| Q-L-C1-13 The member behind the card | `LanguageOfferPresenter.Present(LanguageDecision decision, MainViewModel model)` (internal static, in `FileCat.App`), which `App.axaml.cs` posts and the tests call |
| Q-L-C1-14 `--workspace` at a restart | Corrected: the fresh non-primary autosave slot supplies the name and requires `--new-instance` (§4.7.7). A failed save cancels the restart. |
| Q-L-C1-15 The scenario "language" | The harness's helper `OpenAction(messageId)` moves the cursor of the actions list to the row of that action and presses Enter |
| Q-L-C2-1 The target of `NativeMenu.SetMenu` | The application object (`NativeMenu.SetMenu(Application.Current, menu)`), so that the menu exists without a window |
| Q-L-C2-2 A failed Terminal.Gui audit | A text of Terminal.Gui that filecat-tui shows and cannot replace is a stop condition of L-C2 |
| Q-L-C2-3 Who adds the `Configure` call | Corrected by this row: L-C2 adds `LocalizedApplication` and its calls; L-C6 adds the fonts to it |
| Q-L-C3-1 A control with its own tooltip | Its own tooltip wins; the full text of a trimmed label is then in the accessible name alone. A drawn place gets the name through its automation peer, which `TrimmedTextTests` asserts |
| Q-L-C3-2 Viewer status rows | Every status row that a viewer builds in code gets `AutomationProperties.Name` with its full text, set where the row's text is set |
| Q-L-C3-3 Lines of `trim-places.txt` | A package of Stage C may add a line in its merge request with the rule (R-L…) that makes the place trim by design; the receipt lists it and the reviewer reads it |
| Q-L-C3-4 A finding at another size | A finding that no rule of §2.2 removes at any size of §2.1 is a stop condition of the package that meets it |
| Q-L-C3-5 The new `LayoutReportTests` method | `Report_names_the_place_of_a_trimmed_text`: a fixture window with one trimmed label gives a record whose `place` is the label's name |
| Q-L-C3-6 The column profile fixture | `tests/FileCat.App.Tests/Baseline/column-profile.json`: the `columnProfiles` part of the settings file that the baseline writes, produced like L-B1's fixtures by a throwaway test in the package's first commit |
| Q-L-C3-7 The "before" run | L-C3's first commit adds the tooling (the option `-Scope`, the member `place`, an empty `trim-places.txt`); the "before" run follows it, then the layout changes |
| Q-L-C4-1 The two width limits | The internal static `OverlayDialogService.MaxDialogWidth(Window owner)` caps the dialog against the available client area. `MaxTextWidth(Window owner)` accounts for card padding. Builders use those limits or the tighter bounds of their actual container. Tool windows use their own client and content bounds. |
| Q-L-C4-2 Identity for `-Check DialogCoverage` | Reconcile `TOOL inventory --dialogs`, the manifest and observations by builder/member/call anchor and branch, including owner, checkpoint, preset and language as specified in DIALOG_COVERAGE §6. Record titles as descriptive text. |
| Q-L-C4-3 Native checks | Each declared system-owned surface has an exact test and default in DIALOG_COVERAGE §5. Replay native results in the FileCat-owned branches and require their headless scene assertions. |
| Q-L-C5-1 Alignment words | Corrected: `Start` and `End`; inside an element set left to right, `UiDirection.StartOfWindow` and `EndOfWindow` |
| Q-L-C5-2 A text block that shows a name alone | It is set to `FlowDirection.LeftToRight` when `TextDirection.OfFirstStrong(name)` is not right to left, and right to left otherwise, by `UiDirection.ForName(string)`; tab headers, name rows and titles use it |
| Q-L-C5-3 `SetContent` after `Placeholder.Set` | `Placeholder.Set` subscribes to the text property and applies the isolate again after each change |
| Q-L-C5-4 `TextContentKind` | `src/FileCat.App/Controls/TextContentKind.cs`, namespace `FileCat.App.Controls`, internal. Quick-search text without a strong character takes the window's direction |
| Q-L-C5-5 Rows of the file list without an assertion | L-C5 adds to `DrawnControlDirectionTests` one method per row of the table of `RIGHT_TO_LEFT.md` §3.1 that `Geometry_follows_UiDirection` does not cover, named after the row |
| Q-L-C5-6 Sites to find | The 36 text blocks are found by searching the AXAML and C# of `FileCat.App` for `TextAlignment.Right` and `TextAlignment="Right"`. The tree is drawn by the controls with a `Render` override. Corrected: `DesktopAdmission.ShowRefusal` directly calls `MessageBoxW`. L-C5 extracts `internal static uint RefusalMessageBoxFlags(bool rtl)` with baseline flags `0x30 | 0x10000` plus `MB_RTLREADING | MB_RIGHT` when RTL. The headless test checks the flags and the native gate checks the box. |
| Q-L-C6-1 The start-up comparison of L-C6 | `Measure-Startup.ps1 -A <build> -LanguageA en -LanguageB zh-Hans` on a test build of the package's head, which is where the installed-family question is asked; reported, not gated |
| Q-L-C6-2 Notice rows for Cyrillic | None: every supported system ships fonts for Cyrillic, so no row and no notice; `sample` is for the Language list alone |
| Q-L-C6-3 The member that raises the notice | `FontCoverage.NoticeFor(LanguageDecision decision)` returns the notice or `null`; `LanguageOfferPresenter` shows it. `os-release` is read as `KEY=value` lines; quotes around a value are removed; `ID` and `ID_LIKE` are used; an unreadable file gives the general text |
| Q-L-C6-4 The name in the font notice | The endonym, followed by the English name in parentheses, because the endonym may be what cannot be shown. Under an override the notice is a start notice like any other |
| Q-L-C6-5 The options object in a test | `LocalizedApplication.FontOptions(LanguageDecision decision, HostSystem system)` (internal) returns the one `FontManagerOptions` |
| Q-L-C6-6 What the builders set today | Only `Program.BuildAvaloniaApp` passes a `FontManagerOptions` (the default family) [code]; the other five pass none. `Configure` builds the one object for all six and keeps that default family |
| Q-L-C6-7 `FontFallback` | Avalonia's `FontFallback` (family and Unicode range); one entry per range |
| Q-L-C7-1 The Stage B answer on search | Corrected: Q-L-B9-1 no longer says that the comparisons move |
| Q-L-C7-2 `Core.Lists.TitleWithEnglish` | "{title} ({english})", both placeholders `msg`, role `label`, note "A command's title in the interface language with its English title after it."; `Fmt.TitleWithEnglish(LocalizedText title)` returns it |
| Q-L-C7-3 "Matched only by English text" | It concerns titles and keywords. The ID, the shortcut, the menu path and the category have one form and are matched as before |
| Q-L-C7-4 The search baseline fixture | No recent list; the default key map; the system the test runs on; columns: the typed text, then the first five command IDs in order. Queries: every command's first title word and twenty fixed misspellings listed in the test |
| Q-L-C7-5 Isolates in English strings | Corrected: rule E-16 of `CONVERSION_RULES.md` §6 lists the change |
| Q-L-C7-6 Where isolates are removed | The writers are the members that write a file or the clipboard: `TextClipboard.SetTextAsync`, the line writers of §4.12.4 and the export members that call `File.WriteAllText` or a stream writer (rule A-18 finds a missed one). An accessible name is stripped in `AccessibleText.From`, which every site that sets a name from shown text calls |
| Q-L-C7-7 Data for `-Check AccessKeys` | L-C7 adds to a report record the members `accessKey` (the marked character) and `accessKeyGroup` (the parent menu's or dialog's name) |
| Q-L-C7-8 Missing methods | L-C7 runs `FRAMES qps-plocm` once and adds `TerminalScenarioCapture.No_frame_holds_an_isolate_or_an_escaped_one` to its tests. `Saved_report_holds_no_isolate` calls each report's save member with a right-to-left name in the data. `Announcements_come_from_the_catalog` covers the announcements of `TESTS.md` §10 |
| Q-L-C8-1 `TerminalPseudoLayoutTests` | Corrected: every merge request with the pseudo-languages, the release gate with the enabled languages |
| Q-L-C8-2 How the helpers hand over cut, step and rows | They return `LaidOutText(TextSegments Segments, bool Cut, int Step, int Rows)` (internal record struct), which `Put` takes |
| Q-L-C8-3 The comparison behind the evidence | The package also runs `FRAMES en`; `TerminalPseudoLayoutTests` compares each language's `terminal-layout.json` with the English one and gives the counts |
| Q-L-C8-4 A wrapped right-to-left text | The text is wrapped in logical order at segment borders, and inside a segment at a space; each line is then ordered by itself with the base direction of the whole text |
| Q-L-C8-5 The two gate rows | The scenarios `main` and `help` at 80 × 24, on a test build of filecat-tui made on the virtual machine from the branch with `BUILD`; rows that hold a path of the fixture are left out of the comparison |
| Q-L-C8-6 Two reasons at once | Corrected: `NotUtf8` before `RightToLeftNotChecked` (`UI_AND_PLATFORMS.md` §5.5). Ambiguous-width Cyrillic keeps its language and has its own notice |
| Q-L-C8-7 Columns and tables that the rules change | Every table whose header is a message: L-C8 lists them with `TOOL inventory --sinks` for the terminal's header sinks. A header that is cut in English today gets `cells` equal to its column and the role's cut mark, and the receipt lists it |
| Q-L-C8-8 Types taken for granted | `RightToLeftNames` exists [code]. `TerminalUnicode.VisualOrder` takes the units alone today [code]. Corrected: L-C8 adds the overload with `bool rightToLeftBase` and the base-dependent behavior in `RIGHT_TO_LEFT.md` §7 |
| Q-L-C9-1 The key text's direction | Corrected: it is the copy's third change |
| Q-L-C9-2 A key without an entry | A language's table falls back to the English table key by key, and the English table is complete (`KeyNamesTests.English_table_has_every_key`), so the canonical name never shows |
| Q-L-C9-3 The ten gesture sites | Six hold a `KeyGesture`, four a text [code]; a `KeyGesture` is converted by `KeyChordConversion.FromGesture`, which L-C9 adds. The five keys of `FORMATTING.md` §11.3 have canonical names only where `KeyChord` knows them; a key it does not know has no entry |
| Q-L-C9-4 "The other enabled languages" | `LanguageRegistry.Shipped` |
| Q-L-C10-1 The number of methods | Corrected: the methods that `TESTS.md` §9 lists |
| Q-L-C10-2 The redirected row | Corrected: English for a right-to-left language there too |
| Q-L-C10-3 English characters the code page lacks | Corrected: the substitutions of an ASCII session |
| Q-L-C10-4 Missing methods; `Encode` for a console | L-C10 adds `Console_target_is_wide`, `Stream_is_flushed_before_the_write` and `Closed_stream_is_ignored`. With `wide` true the returned bytes are UTF-16LE |
| Q-L-C10-5 The piped child | The test starts the child with `CreateNoWindow` and redirected streams, so no console is attached; the row with a console is gate G-EX5-CONSOLE |
| Q-L-C10-6 The catalog side | The console messages of the area `Startup` become `deferred`, and L-C10 regenerates the accessor file. The Probe prints `Core.Units.UnknownSize` |
| Q-L-C11-1 The vendored Chinese file | Corrected: L-D1 adds it with its notice row; the two license texts (the translation's and the Inno Setup License) go into the new folder `licenses/inno-setup-languages/` |
| Q-L-C11-2 The verb table | `system` has the kinds of `UI_AND_PLATFORMS.md` §7.5 to §9.1, `bundle-languages` included, and the options `--plist <file>`, `--admit <ids>` and `--english-only`; `infoplist` writes `<out>/<name>.lproj/InfoPlist.strings`; a key the plist lacks is an error of the verb |
| Q-L-C11-3 `bundle-languages` | Corrected: `bundle-languages` and `infoplist` share the iterator of `UI_AND_PLATFORMS.md` §9.1. The script writes the complete list with English once. |
| Q-L-C11-4 The policy template | Corrected: `src/FileCat.Permissions.Linux/` [code]. The script that installs the policy today installs the generated file instead |
| Q-L-C11-5 The Nix recipes | Corrected: qualify their source restores and install the CLDR notice (§7.5.5). Their existing installed file sets have no desktop-entry, metainfo or policy template. No new system integration is added to those recipes by this plan |
| Q-L-C11-6 Gate builds and `--admit` | The two payload scripts take `-AdmitForTest <ids>` and pass `--admit`; the tool writes `TEST-ONLY.txt` into the payload. The compile script accepts such a payload and names the installer `…-TEST-ONLY`; the signing run refuses it |
| Q-L-C11-7 `[InstallDelete]` | Corrected: the terminal installer generates exact historical and current shortcut names from §7.3 of `UI_AND_PLATFORMS.md`, including the English baseline and retired translations |
| Q-L-C11-8 The tool on a fixture registry | `setup` and `system` take `--registry <file>` and `--lang <folder>` for tests; `translated.metainfo.xml` is made by `TOOL system --kind appstream --registry <fixture> --lang <fixture folder> --out <temporary folder>` |
| Q-L-C11-9 Missing methods | L-C11 adds `SetupFilesTests.Admitted_language_gets_its_version_message`, `SystemFilesTests.Policy_has_one_element_per_admitted_language` and `SetupFilesTests.Compile_script_checks_the_vendored_files`, each on the fixture registry; the branches for a second language run there |
| Q-L-C11-10 The winget locale manifest | `<PackageIdentifier>.locale.<locale>.yaml` with `PackageIdentifier`, `PackageVersion`, `PackageLocale`, the three text fields, `ManifestType: locale` and `ManifestVersion`; the schema is the one the script uses for the default locale manifest |
| Q-L-C11-11 Custom forms; validators | Corrected: the two scripts use standard Inno wizard pages and the uninstall dialog calls listed in `UI_AND_PLATFORMS.md` §7.4. The CI steps that install `appstream` also install `desktop-file-utils`. |
| Q-L-C12-1 The tooling commit | Corrected: it is L-C12's commit in MR-C4, and the proof branch is cut from it |
| Q-L-C12-2 The dependency | Corrected: the Stage B close-out and L-C1 to L-C11 |
| Q-L-C12-3 Zero marked files | Corrected: `TabViewModel.StatusMarked` is empty with zero marks. The desktop scene checks that state, the terminal shows the `Marks` zero count, and `CatalogProofTests` supplies an independent assertion of the Welsh zero category. |
| Q-L-C12-4 Glossary forms and style guide for Welsh | Corrected: both are on the proof branch |
| Q-L-C12-5 `--scenes` in a full sweep | It limits the scenes to the named ones; a name is written without the prefix `scene:` |
| Q-L-C12-6 Access keys in the menu's picture | The sweep presses Alt before it pictures a menu when `--access-keys` is given, which L-C7 adds; the report's `accessKey` member shows them too |
| Q-X-1 Dependencies | Corrected: §7.2 names every package whose files a package changes; within a merge request the packages run in the order §7.4 lists them |
| Q-X-2 Members declared early and used late | The registry format has `reviewers` and the text options from L-A2 on, and `LanguageChoice` has the §4.7.4 shape from L-A4 including the reserved `FontNoticeShown` list. L-C6 starts writing the font notice. `Loc.Decision` is L-A4's; `Loc.Resolve`, `HasChoice` and the readers of `Reviewers` are L-C1's |
| Q-X-3 Fixture catalogs outside the localization tests | `tests/Shared/FixtureCatalogs.cs` holds compiled fixture catalogs as checked-in `.fcat` files with a script that regenerates them (`eng/localization/Update-TestFixtures.ps1`); the other test projects link the file and need no reference to the tool |
| Q-X-4 The other application classes | Corrected: L-C2's `ApplyTo` installs only the Fluent strings. L-C9 extends it with its menu theme, and L-C3 adds the R-L10 width resource and tests the capped menu in these applications. |
| Q-X-5 Several sweeps with one output folder | Each call writes into `<out>/<language>-<size>/`; `findings.tsv` there |
| Q-X-6 Report members and options | L-C9 adds one member, `keyText`. L-A9 writes every option of `TESTS.md` §5.1, `--scenes` included |
| Q-X-7 The short last steps | Each is the short form of its quoted full sentence: `UsesEnglishHere`, for every reason, "FileCat uses English here."; `NotIncluded`, "{language} is not included in this version."; `WideCyrillic`, "Cyrillic letters are drawn at double width." |
| Q-X-8 Ledger rows of Stage C | The row of each decision counts every class that its package tables name; §8 names the classes by their package |
| Q-X-9 Release notes for English-visible changes | Each of L-C3, L-C4, L-C6 and L-C11 writes its own sentence into `docs/release/UNRELEASED.md` under "Changed" in its merge request, by the rule of §7.1; L-D6 only orders them |
| Q-X-10 The last package of MR-C4 | L-C12 |

**Stage D and Stage W: 66 questions** (16 decisions, 36 contradictions, 3 lookups, 11 test gaps), from a
reader of the plan with the second-round answers for Stages A, B and C in it.

| Question | Default |
|---|---|
| Q-L-D1-1 The glossary file that L-A1 leaves | Corrected: Q-L-A1-6 gives the file with its four members; L-D1 writes `stemCut`, the do-not-translate list and the terms |
| Q-L-D1-2 English in "every registered language" | Corrected: English needs no stem cut, no forms and no style guide |
| Q-L-D1-3 IDs of the seed | The IDs that the tables of `GLOSSARY.md` §3 and §4 print win over the rule. Two entries collide when their English terms are equal without regard to case. The `enAlso` of `select-marked` is the seed's one such value |
| Q-L-D1-4 What is normative in the glossary's examples | The JSON block of `GLOSSARY.md` §1 is normative for `stemCut` and for the `roles` of `back` and `forward`. A note cell's sentence that begins with "Added:" is a planning remark and does not go into the file |
| Q-L-D1-5 License files of the vendored translation | `licenses/inno-setup-languages/ChineseSimplified-LICENSE.txt` and `InnoSetup-LICENSE.txt`; the notice row reads "Inno Setup Simplified Chinese translation; MIT and the Inno Setup License; lang/zh-Hans/inno/ChineseSimplified.isl" |
| Q-L-D1-6 Line ends of the pinned file | `.gitattributes` gets `lang/**/inno/*.isl -text` before the rule for `lang/**`, so the file's bytes are the pinned ones |
| Q-L-D1-7 The glossary's schema file | JSON Schema draft 2020-12, with `additionalProperties` false; `GlossaryTests.Schema_file_lists_every_member` compares its members with the reader's |
| Q-L-D1-8 References in the copied style guides | A reference to an appendix of this plan becomes the path of the file under `lang/` or `docs/` that holds the content after L-D1 and L-D5; where none does, the sentence is dropped. The template of `TRANSLATION_GUIDE.md` §5.0 is copied as `lang/STYLE-TEMPLATE.md` |
| Q-L-D1-9 `Each_guide_has_every_row_of_the_template` | The row names come from `lang/STYLE-TEMPLATE.md`; the test asserts that the first table of each guide has those rows in that order; further tables are free |
| Q-L-D1-10 The ledger row of D-L30 | Its tests at L-D1 are `GlossaryTests` and `StyleGuideTests`; rules V-10 and V-11 count from L-D2 on |
| Q-L-D1-11 Names that the data must match | A key-name table is named by its catalog ID. An entry of `VendoredLanguageFiles` has `path`, `bytes` and `sha256` |
| Q-L-D2-1 The seeds | Corrected: `TRANSLATION_GUIDE.md` §7.7 imports complete seeds against their own exports and supplies partial seed forms as context |
| Q-L-D2-2 The patterns named for the seeds | Corrected: the rate and duration messages; percentages have no message |
| Q-L-D2-3 Chinese units and `hanSpacing` | The rule removes a space only between a Han character and a placeholder or Latin text. A unit message has no Han character, so its space stays and rule V-11 does not report it |
| Q-L-D2-4 Folders and names of batches | Each export writes into `artifacts/l10n/draft/<language>/<step>-<component>/`; a result file has its batch's name with `.result.json` |
| Q-L-D2-5 A new term during drafting | A drafter proposes it in the result member `newTerms` (objects with `en`, `form` and `note`); the import collects them into `new-terms.json` of the language's draft folder; the maintainer adds them to the glossary after the step, before the next step's export |
| Q-L-D2-6 A term with one language's form | `Every_term_has_a_form_…` asks for the seed terms, listed in `tests/FileCat.Localization.Tests/Fixtures/seed-terms.txt`, which L-D1 writes. A later term needs a form only in the languages whose drafts met it |
| Q-L-D2-7 Redrafting | Corrected: compare the immutable batch and proposed result to the current source contract and PO entry (`CONVERSION_RULES.md` §8.6). Invalid and stale results leave the current entry intact |
| Q-L-D2-8 Messages that cannot be drafted | Corrected: the drafting exits read "no Missing message other than those the receipt lists as undraftable"; such a message shows English. More than one in a hundred is the stop condition (Q-L-D2-9) |
| Q-L-D2-9 "One message in a hundred" | Of the step's exported messages, counted at the end of the step |
| Q-L-D2-10 Outputs for the exits | `stats --by-component` prints a line per component. `SecondPassTests.Every_safety_entry_of_a_drafted_language_has_a_valid_line` runs in `L10N-TESTS` for each language that has a `SECOND_PASS.tsv`. The consistency step comes before the second pass |
| Q-L-D2-11 The drafting agent | One fresh agent per 300 messages (two batch files of 150), as in EX14. Its instruction is `lang/DRAFTING.md`, which L-D1 writes from `TRANSLATION_GUIDE.md` §7.2 and §7.3. Nothing passes between agents but the glossary and the translation files |
| Q-L-D2-12 Two languages at once | Allowed: an agent writes its own language's files alone, and the glossary changes only between steps, by the maintainer |
| Q-L-D2-13 The annex | It is part of `EXPERIMENTS.md` as delivered |
| Q-L-D3-1 `FileCat.Archives.Rar15` | It has no catalog and is in no group (owner's decision, 2026-12-22, §9.2.1) |
| Q-L-D3-2 Dependencies of L-D3 | Corrected: §7.2 names L-C3, L-C4 and L-C8, and L-C5 for Hebrew |
| Q-L-D3-3 The terminal run for one drafted language | Corrected: use `TerminalPseudoLayoutTests` with `Gate=release`, `FILECAT_GATE_LANGUAGES=<id>` and the width exceptions file (`TESTS.md` §§7, 9), in a test build. Record the report and failed assertion lines. |
| Q-L-D3-4 Order of drafting merge requests | Corrected: L-D3 uses MR-D2 by default. If MR-D3 is used for a split, it rebases after MR-D2 (§7.4). |
| Q-L-D4-1 Drafts of a language reviewed by samples | Corrected: rule V-15 limits Needs review to 20 outside tier A and allows the Drafts of tiers B and C. A sampled entry with the verdict `ok` or `style` becomes Reviewed when the reviewer approves it |
| Q-L-D4-2 L-D4 without a reviewer | Corrected: §9.3 and §9.5; its ledger rows are Not applicable for a language without one |
| Q-L-D4-3 One package or one run per language | One run per language, each with its own merge request (`MR-D-R-<language>`) and its own line in the ledger row's evidence |
| Q-L-D4-4 The two small components first | Allowed: a first merge request may hold the review of `FileCat.Setup` and `FileCat.System` with their `admit` kinds; the language stays Preview until conditions (1) to (5) hold |
| Q-L-D4-5 A gate "passed for that language" | The gate's recorded run lists the languages it covered. A person adds the kind to `admit` in the merge request that records the run; the agent does not |
| Q-L-D4-6 A tier that was reviewed in full | Corrected: current ledger evidence for every entry plus the tier population snapshot replaces sample acceptance (`CONVERSION_RULES.md` §8.6) |
| Q-L-D4-7 An open review note | A `# Review note:` is open until a line `# Review note answered:` follows it; `stats --notes --open` prints the open ones with tier and safety mark |
| Q-L-D4-8 A justified warning in a Reviewed entry | The entry carries `# Reviewed warning: <rule> <reason>`; `validate` counts it as accepted, and condition (3) counts the warnings without it |
| Q-L-D4-9 Conflicts on a reviewer's branch | A reviewer edits the translation files directly. `draft import` skips an entry in the state Reviewed, so the reviewer's text stands |
| Q-L-D4-10 A reviewer's glossary or style change | In the review's merge request, as a commit of its own before the entries that use it |
| Q-L-D4-11 "For the reviewer to confirm" | Each point is answered in the row of `lang/<id>/STYLE.md` it stands in. A point whose answer needs a new validator rule is recorded there as open and becomes a change of the tool outside L-D4 |
| Q-L-D5-1 The contribution document | `docs/TRANSLATING.md`, titled "Translating FileCat", is made from the sections that `TRANSLATION_GUIDE.md` §9.2 lists; §5 goes to the files under `lang/`. After the copy that document is the source |
| Q-L-D5-2 References to superseded sections | They become references to `lang/glossary.json` and `lang/keynames.json` |
| Q-L-D5-3 `DocsLinkTests` | It checks files and anchors; the ledger row of D-L69 names it |
| Q-L-D6-1 Who writes the "Changed" sentences | Each package writes its own, in its merge request (§7.1); the Stage C row Q-X-9 says the same now |
| Q-L-D6-2 Order of the languages in the documents | The registry's order; L-D6 reorders the drafted texts when it applies them |
| Q-L-D6-3 Known-limit sentences | A sentence about a language is written when that language is enabled, and a sentence about a gate while the gate is open; §9.1 names the language or the gate of each limit |
| Q-L-D6-4 Sentences on languages that are not enabled | Left out |
| Q-L-D6-5 Languages of the release runs | The start-up runs use `de`, `ru`, `zh-Hans` and `he` in a test build when one of them is not enabled; the rollback exercise uses the first enabled language in the registry's order |
| Q-L-D6-6 The download-size check | Corrected: step 3 uses `-A <candidate> -B <English-only> -BudgetMB 9` on each package pair (§7.5.5) |
| Q-L-D6-7 The English-only payload | `eng/publish.ps1` gets the switch `-EnglishOnly` (package L-A8), which passes `-p:FileCatLocalizedCatalogs=false`; the command is that of Q-L-A6-6 with the switch |
| Q-L-D6-8 The count of files to sign | The number of PE files in the candidate's payload equals that of the English-only payload of the same commit |
| Q-L-D6-9 A check for the documents | L-D6 adds `DocsTests.Documents_hold_the_drafted_sections`, which looks for the headings of §7.5.7 in each changed document; the row of D-L70 keeps the rollback exercise |
| Q-L-D6-10 The row O-1 | Passed when every language that meets §7.5.3 is enabled; a disabled language stands in the row's evidence with its reason |
| Q-L-D6-11 The form of the release notes file | "Changed", "Languages" and "Known limits" are second-level headings at the end of `docs/release/UNRELEASED.md`; a package appends its sentence as a list item under "Changed" |
| Q-L-D6-12 Upkeep before enabling | Corrected: step 0 of L-D6's sequence |
| Q-L-W1-1 A draft among the translated documents | Corrected: a draft may be committed, and is never built or installed |
| Q-L-W2-1 Legal texts | Corrected: the stage translates none; decision D-L67 says the same |
| Q-L-W3-1 The source line in a man page | Corrected: a roff comment |
| Q-L-W4-1 Who opens G-STORE | Corrected: package L-W4 |
| Q-X-1 Admitted and Reviewed, not enabled | Corrected: the tool writes a language into installers and system files only when it is enabled |
| Q-X-2 Documents after a later L-D4 | The language lists of the README and of `docs/CAPABILITIES.md` are generated by `TOOL docs` from the registry; L-D4's merge request runs it and adds the line "Reviewed: <language>" to the release notes |
| Q-X-3 Stages C and D in a release | Corrected: Stage C may ship before any language is enabled |
| Q-X-4 Follow-up merge requests | `MR-D-U<n>` on a branch `l10n/upkeep-<n>`; the whole matrix when code changes and the job `localization` alone otherwise; a receipt like any package's; no ledger row of its own |
| Q-X-5 The ledger row of Stage W | One row, for decision D-L67, with the status Blocked; §9.3 excepts it |
| Q-X-6 The start conditions of Stage W | The three of §7.6: a Reviewed language, the owner's scheduling, the stage's own planning step |
| Q-X-7 Choosing the release-gate methods | A method of kind R carries `[Trait("Gate", "release")]`; `L10N-TESTS` and the project runs leave that trait out, and the gate's runs select it with `FILECAT_GATE_LANGUAGES=<ids>` |
| Q-X-8 "In progress" | Corrected: it is a status of the ledger |

### 9.3 Definition of done

The request is done when all of these hold:

1. Every package of Stages A to D is done by its own definition, apart from L-D4, which runs once for each
   language when it has a reviewer (open question Q1) and is no condition of the first localized release, and `ratchet.json` shows zero findings with the
   whole of `src/` in its `converted` list.
2. Every language that meets §7.5.3 is enabled; a language that does not is disabled with its reason recorded.
3. Every ledger row is Passed, or is a gate that is listed as open with the default it applies, or is Not
   applicable with its reason (the rows of L-D4 for a language without a reviewer are Not applicable with that
   reason; the row of Stage W is Blocked, as its packages are). No row is Passed by implication.
4. The release-gate runs of `TESTS.md` §14 have passed on Windows, Linux and macOS for the release candidate.
5. The documents of §7.5.7 are changed as drafted.
6. One independent implementation review has run, its actionable findings are resolved, and the fixes are verified
   in one follow-up limited to those findings and the changes they required. A High or Medium finding that remains
   is recorded as a stop condition.

Stage W is not part of this definition: its packages are Blocked, and the planning step they wait for gives
them theirs (§7.6).

### 9.4 Launcher prompt for the implementing agent

> You are implementing FileCat's localization in the FileCat repository.
>
> 1. Open `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md` at §§7.1–7.3 and 9.5. Read the repository
>    instructions (`README.md`, `docs/BUILDING.md` and the CI files) and the project's notes on test machines and
>    runners. If the plan leaves a required decision open or a gate contradicts a default, stop that package.
> 2. Record the branch, the commit and the state of the working tree. Compare the commit with the plan's baseline
>    (`2ba513f3a`): check that the files and members the next package names still exist as the plan describes
>    them, and record every difference in the package's receipt before you change anything. Line numbers in the
>    plan are the baseline's and move with every merge: find a site by the member or the code the plan quotes
>    beside the number. Other sessions
>    commit to this checkout: leave their changes alone.
> 3. Take the next eligible package (§§7.2, 9.5). Read its bounded list in §7.3 and the rows of §9.2.2 for that
>    package and stage. Follow its checklist,
>    the conventions of §7.1 and the rules of the appendices. Work on a branch, stage only your own files, and group
>    packages into merge requests as §7.4 says.
> 4. Work unelevated. Run programs that show windows at medium integrity and headless, with a throwaway profile.
>    Set languages per process only. Stop only processes you started, by their ID. Do not change settings of the
>    workstation or of any account the owner uses. A step that needs elevation, a font or language installation, or
>    a person, is a gate: apply its default and leave the gate open.
> 5. Keep the evidence that passed. Write the package's receipt and update
>    `docs/validation/localization/IMPLEMENTATION_STATUS.md`. A test that exists is not evidence until it has run.
> 6. Never push, merge, tag, publish, or change the website, a store listing or a package channel without the
>    owner's recorded OK for that action.
> 7. Before a release candidate: run the release-gate runs of `TESTS.md` §14 on Windows, Linux and macOS, and list
>    every gate that is still open with the default it applies.
> 8. When the scope is done, run one independent review of the implementation against the plan, resolve its
>    actionable findings, and verify the fixes in one follow-up limited to those findings and the changes they
>    required. Record any remaining High or Medium finding as a stop condition. Do not start further review rounds.
> 9. Stop at a stop condition, or when the definition of done (plan §9.3) holds. Report what is done, what is
>    Blocked and why, which gates are open, and what you need from the owner.

### 9.5 Readiness

The independent review report is `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN_REVIEW.md`.
Start with L-A6. Readiness below concerns the design and package entry conditions. Every implementation test
and platform gate starts without a passing result from this review.

| Stage | Package readiness after the independent review and L-C4 follow-up | Gates and external inputs |
|---|---|---|
| A | L-A1 through L-A9 have an implementation path in dependency order. L-A2's product publish and offline builds still need their specified qualification. | G-EX2-ELEV and G-EX2-GUI after L-A4. Q5 is answered: L-A5 keeps the command labels as a desktop setting. |
| B | L-B1 through L-B16 can proceed in the specified order after the last 1.2.0 fix branch lands and Stage A is complete. | G-EX10-STRERROR remains open. The close-out requires actual three-system evidence. |
| C | L-C1 through L-C12 have an implementation path in dependency order. L-C4 is ready after L-C3. L-C5 and L-C12 retain their dependencies on the layout work in §7.2. | Each platform gate retains its stated default. |
| D | L-D1 through L-D6 have an implementation path when their dependencies land. | Q1 determines reviewers. G-RTL-HE and G-EX4-FONTS apply to promotion where specified. Q6 is answered: all eleven languages are drafted. |
| W | L-W1 through L-W4 remain Blocked under §7.6. | A first Reviewed language, owner scheduling and Stage W planning, including G-STORE. |

The [dialog coverage specification](localization/DIALOG_COVERAGE.md) supplies the fixtures and assertions
for L-C4 and closes the design blocker in review finding L10N-R08. L-C4 will implement the fixture scenes,
reconcile the current source inventory and produce the coverage receipt. Dependent Stage C and D packages
can proceed as their package prerequisites land. Native qualification remains open.

The two original dry runs and their dispositions remain in §9.6. The binding answers are in §9.2.2 with
incorporated corrections marked. A specified platform check stays open until it has run, with its documented
default in effect.

| Gate | Opened by | Needs | Default applied meanwhile |
|---|---|---|---|
| G-EX2-ELEV | L-A4 | An elevated run on the Windows and Linux virtual machines | Elevated and root processes take a language only from the validated argument, else English |
| G-EX2-GUI | L-A4 | Graphical sessions on macOS, GNOME and KDE; the Snap and the AppImage | The language sources of §4.7.2 |
| G-EX10-STRERROR | L-B1 | A Linux system with message catalogs installed | Foreign text may be in any language; it is always a quoted detail |
| G-EX11-COMPILE | L-C11 | The Windows virtual machine, to run the installers | The scripts of `UI_AND_PLATFORMS.md` §7 (CI compiles them from L-B16 on) |
| G-EX7-MAC, G-EX12-GUI | L-C2, L-C11 | An interactive macOS session of a test account | Known limitation K-2; declared localizations |
| G-EX9-NATIVE | L-C3, L-C4 | Real windows at 150 % and 200 % scaling and the native routes in DIALOG_COVERAGE §5 | The headless layout report decides app-owned layout. System-owned routes use the individual defaults in DIALOG_COVERAGE §5. |
| G-RTL-TITLEBAR | L-C5 | A mirrored window on each system | Known limitation K-5 |
| G-RTL-HE | L-C5, L-D4 | A person who reads Hebrew | Hebrew ships as Preview on the automated checks and is not Reviewed before this gate |
| G-EX4-FONTS | L-C6 | Real screens; readers of Chinese and Hebrew | The fallback table of `UI_AND_PLATFORMS.md` §2.6 |
| G-EX8 | L-C7 | Screen readers on the three systems | Known limitation K-6 |
| G-EX6-KEYS | L-C7, L-C9 | Keyboard layouts and input methods on checkpointed virtual machines | The rules of `UI_AND_PLATFORMS.md` §3 and §5.4 |
| G-EX5-TERMINALS, G-EX5-CONSOLE | L-C8, L-C10 | Each terminal of `UI_AND_PLATFORMS.md` §5.8; a Windows console with an OEM code page | filecat-tui is English for a right-to-left language in every terminal whose row has not passed; `WriteConsoleW` or UTF-8 |
| G-EX13-GUI | L-C11 | GNOME Software and KDE Discover | The generated files, validated by the tools |
| G-POLKIT | L-C11 | The GNOME and KDE authentication agents on the Fedora virtual machines, per language | The polkit policy stays English for a language until its row has passed |
| G-STORE | L-W4 | The owner, in Stage W | `en-US` stays the only declared package language |

`TESTS.md` §12 gives each gate's check, place and the consequence of another result.

### 9.6 Reviews and how their findings were resolved

#### 9.6.1 What was reviewed, and by whom

The draft was reviewed in the two ways the planning prompt asks for, by fresh agents that had not written it.
Each got the plan, the code at the baseline and the ground rules, not the author's conclusions; never more than
two worked at a time; each wrote only into a folder of its own.

| Review | Read | Findings |
|---|---|---|
| Independent review, architecture, runtime and security (§9.6.2) | The plan, its appendices and the code | 36 |
| Independent review, language correctness: the rules (§9.6.3) | The plan's language rules, CLDR 49, UAX #9, the vendors' guides in the session's cache | 27 |
| Independent review, language correctness: the EX14 sample (§9.6.3) | The drafted sample of the eleven languages | 20 |
| Independent review, user experience, accessibility, right to left, platforms, packaging and tests (§9.6.4) | The plan, its appendices and the code | 40 |
| The translation pilot's own build (§9.6.5) | The appendices alone, by the agent that built the pilot's tools from them | 57 questions |
| Implementer dry runs, first round (§9.6.6) | The plan and its appendices only, one reader per stage | 455 items: 124 for Stage A, 121 for Stage B, 121 for Stage C, 89 for Stage D and Stage W |
| Implementer dry runs, second round (§9.6.6) | The same, for the packages that had produced questions | 370 questions, each with its answer in §9.2.2 |

One round of each, and one repetition of the dry run, as the prompt sets it; no further round was run. What a
review confirmed is stated with its findings. What no reviewer read after it was changed is stated in §9.6.4 and
§9.6.6.

#### 9.6.2 Architecture, runtime and security review

36 findings: 2 blockers, 18 major, 16 minor. All were accepted; F-10 was solved in another way than the reviewer
proposed. The reviewer also confirmed more than 60 file-and-line statements of the plan against the code.

| Finding | Resolution | Where |
|---|---|---|
| F-1 (blocker) The build was a cycle: `FileCat.Core` needs the tool, and the tool referenced `FileCat.Core` | The tool references no product project: it compiles the shared files from Core's sources and reads product code as source. Lock files and `InternalsVisibleTo` added | §4.1, §4.14, §4.16.4; `CONVERSION_RULES.md` §8.1; `ToolLinkedSourcesTests` |
| F-2 (blocker) How text reaches the terminal was not specified | One model: `StartKind.Terminal`; every terminal message is deferred; `TerminalFrame.Put(…, LocalizedText)`; `fit` accessors return a list of `LocalizedText`; `LocalizedText.ToSegments()`; no isolate ever in a terminal process | §4.2, §4.3, §4.5; rule A-14; L-B12 |
| F-3 `Loc.Start` would create cultures where invariant globalization makes that throw | Workers and invariant-mode processes create no culture; `UiLanguage.Culture` is lazy with an invariant fallback; `Start` never throws | §4.4, §4.7.6; `LocStartTests` |
| F-4 The ratchet would have stopped every other branch from Stage A on | Only converted parts are enforced; other files are counted and never fail | `CONVERSION_RULES.md` §10; D-L19, D-L27 |
| F-5 A translated polkit message could lose the variables that say what is authorized | Catalog texts hold the question only; the tool appends the fixed variable tail; V-07 forbids `$(`; a test asserts the tail in every language | §4.10; `CATALOG_FORMAT.md` V-07; `SystemFilesTests` |
| F-6 Exceptions with a non-literal message would be framed as system messages | Rule C-10 item 7 and analyzer rule A-12; `ForPeople` looks through wrappers; the frame is switched on last, in L-B16 | §4.8; `CONVERSION_RULES.md` §3.10, §9.2; L-B3, L-B16 |
| F-7 `LocalizedText` had no equality contract | `IEquatable`, `==`, `!=`, defined by message, variant and arguments; a nullable-aware conversion | §4.3; `LocalizedTextTests` |
| F-8 No rule for constants, default values and static initializers | Rule C-01a and analyzer rule A-13 | `CONVERSION_RULES.md` §3.1, §9.2 |
| F-9 `Loc` is process-wide, but tests call entry points many times | The choice is a pure function (`LanguageSelection.Decide`); in a test host the entry points apply nothing; process-wide effects are tested in child processes | §4.4, §4.7.6; `TESTS.md` §2, §3.3 |
| F-10 The terminal's language decision needed an answer that arrives later | Solved differently: the decision uses only what is known before the session starts; the Cyrillic double-width case keeps its language and gets a notice (K-10). Probing before the toolkit starts would add a raw terminal read with a time limit to every start on three systems | `UI_AND_PLATFORMS.md` §5.5; D-L54; K-10 |
| F-11 `LocalizedText.FromStored` could not be built from what was specified | Descriptors of deferred messages in the generated index; entry points pass their components' catalogs to `Loc.Start`; a stored form is a JSON string member | §4.2, §4.7.6, §4.12.1 |
| F-12 Isolates would exist in Stages A and B before the places that remove them | `Loc.IsolationEnabled`, set for the desktop in L-C7 with the strip points; English forms never hold an isolate | §4.5; L-A3, L-C7 |
| F-13 `EnglishScope` gives an English document only if every input is deferred | Rule R2a and analyzer rule A-16; `StorageReviewStatus.Issues` becomes a list of `LocalizedText` | §4.12.2; `CapturedDocumentTests` |
| F-14 Six display-text dependencies were missing, one guarding a running save | Rows T-62 to T-65; T-07 and T-21 extended; 65 families | `CONVERSION_RULES.md` §5.1; `INVENTORY.md` §6; `TESTS.md` §4.5 |
| F-15 No CI job runs the terminal or application tests; localization tests would run on Linux only | L-A2 adds the three projects to the jobs of each system, with a default for an existing test that fails there | §4.14; L-A2; `TESTS.md` §1, §14 |
| F-16 The CI cost of translation merge requests was wrong, and the job's gating unspecified | `localization` has no `full` condition; the earlier review proposed two L-D3 merge requests and reported 35 whole-matrix runs. Its table at that time implied 36. The independent review consolidated L-D3, giving a new default of 35. | §4.14, §7.4 |
| F-17 The analyzer's compilation source and its reproducibility were unspecified | A build target writes each project's compiler arguments; counts are defined for the Release configuration; L-A7 reports the literals outside the positions before the first record | §4.14 target 4; `CONVERSION_RULES.md` §10; L-A7 |
| F-18 The start-up budgets could not be measured as stated | Two interleaved comparisons; the mechanism is summed per merge request against its merge base; no unit test asserts a time; the size estimate stands beside its budget | §4.13; D-L68; `TESTS.md` §13 |
| F-19 The registry resource had no format; the slot layout was not fixed | `CATALOG_FORMAT.md` §10 (slot formula, language-independent layout bytes, shape hash input) and its new section on the registry resource (format, limits, checks, failure rule); V-06 | `CATALOG_FORMAT.md` §10, §10.1; `RegistryReaderTests`, `CompilerTests` |
| F-20 Re-running the rewriter lost hand-made conversions; the checked-in index conflicted | Accepted conversions are recorded per part and applied again; the index is generated at build time | `CONVERSION_RULES.md` §8.3; §4.2, §4.14 |
| F-21 to F-23 (census helper argument; elevation result in compatibility tests; the archive writing project) | No argument for the census helper; the elevation result is one installation's record; the writing project's links, catalog class and English-only catalog are specified | §4.9, §4.12.3, §4.12.5, §4.14 |
| F-24, F-25 (early log lines lost; crash log in the UI language) | Pending diagnostics written once the log exists; `Fault.EnglishDetails` for the crash writers; rule A-08 extended | §4.3, §4.4 |
| F-26, F-27 (uncounted texts and exemptions; format limits) | A letter with a placeholder is counted; exempting attributes are counted; V-04, V-05 and V-09 tightened | `CONVERSION_RULES.md` §9.1, §10; `CATALOG_FORMAT.md` §8 |
| F-28 to F-30 (native argument reading; positional arguments; restart arguments) | Two generated selection functions called first; the option is read among the leading options only; a restart passes four named arguments, and an override is shown in the Language row | §4.7.1, §4.7.7, §4.10 |
| F-31 to F-33 (scripted runs not pinned; ledger proof of D-L05; Stage A behavior changes) | `FILECAT_UI_LANGUAGE: en` in the workflows; rule A-15; the three rows carry their packages | L-A5; §4.2; §4.16.2 |
| F-34 to F-36 (`KeyChord` in interpolations; stale generated file; small inconsistencies) | Rule A-17; the build fails on a stale accessor file; the six inconsistencies corrected | §4.16.3; §4.14; `TESTS.md` §4.3; §7.5.4 |

#### 9.6.3 Language correctness

Two reviewers. The first read the plan's rules for the eleven languages against CLDR 49, the Unicode
bidirectional algorithm and the vendors' guides; the second read the EX14 sample itself (its part follows the
first table).

**Rules.** 27 findings: no blocker, 3 major, 24 minor. All were accepted. Two were solved in another form than
proposed (F-2, F-13); the row says how. The reviewer stated what it could judge with confidence: Czech, Slovak,
Russian, German, French, Spanish, Polish and the Unicode side of every language; Ukrainian and Brazilian
Portuguese well but not at a native level; for Simplified Chinese and Hebrew only rules that are wrong whatever
the wording. It also confirmed as sound: the plural tables against CLDR 49, the counted examples of every style
guide, the separators, quotation marks and list words, the layout twins, the key names, the typed confirmation
words, the language matching table, and the worked examples of `RIGHT_TO_LEFT.md` against UAX #9.

| Finding | Resolution | Where |
|---|---|---|
| F-1 (major) In Hebrew a left-to-right isolate put a number at the wrong side of a Hebrew unit and paired the parts of a duration wrongly | Values that hold words of the UI language (sizes, rates, durations, time left, dates, times, key names, command titles) get the first-strong isolate; paths, codes and bare numbers keep the left-to-right one; test rows with the drawn order | `FORMATTING.md` §9.3; §4.5; `RIGHT_TO_LEFT.md` §5.1, §7 |
| F-2 (major) Three rules for the Hebrew "and" of a list contradicted each other, and no fixed pattern can be right | Decided at run time, as proposed, but as one selector message with two variants (`ownScript`, `other`) instead of two more messages: the mechanism for a text that depends on a value already exists | `FORMATTING.md` §8.3, §16 |
| F-3 (major) The Chinese spacing rule made wrong text the normal form | The space beside a placeholder is written by the formatter where a Han character meets a Latin letter or digit (registry field `hanSpacing`); a translation writes none there, and V-11 checks that | `FORMATTING.md` §10; `CATALOG_FORMAT.md` §7.1 |
| F-4 No rule for a one-letter preposition before a number in Czech, Slovak and Polish ("z 5" but "ze 7") | Such a preposition never stands directly before a number placeholder; the wordings to use are given | `FORMATTING.md` §10; `TRANSLATION_GUIDE.md` §5.5 to §5.7, §7.3 |
| F-5 Custom date formats: the genitive month names were not copied | The format object copies both sets of month names; test rows for Czech, Polish and Russian | `FORMATTING.md` §7 |
| F-6 The percent sign's space is an ordinary space in .NET | `Fmt.Percent` replaces it by a no-break space, in every UI language but English, which keeps today's text (a later answer: §9.2.2, Q-L-A3-8) | `FORMATTING.md` §3 |
| F-7 The form for whole millions contradicted CLDR in three style guides | It takes "de" in Spanish, Portuguese and French | `TRANSLATION_GUIDE.md` §5.1, §5.2, §5.4 |
| F-8 The Mark menu's commands say "select" in English; the glossary kept mark and select apart without a rule for them | A glossary entry for those twelve commands with the forms of "mark", an entry for "select" (text, a row), a note on the twelve titles; the German pitfall is corrected | `GLOSSARY.md` §3, §3.1; `CONVERSION_RULES.md` §2.5 |
| F-9 A capped list ended ", and N more" with English's comma in every language | The message is "{count} more" and is joined as the list's last item | `FORMATTING.md` §8.3 |
| F-10 "Time left" needs a verb that agrees with the number in Czech, Slovak and Polish too | They use the label form, like Spanish and French | `FORMATTING.md` §6.2 |
| F-11 "Keep both" had the wrong gender in Czech and Slovak | "ponechat obojí", "ponechať oboje" | `GLOSSARY.md` §3 |
| F-12 German "Bereich" for panel collided with scope | "Dateifenster", "Quellfenster", "Zielfenster" | `GLOSSARY.md` §3, §3.1 |
| F-13 Polish "wykluczyć" for remove is the word that exclude needs | "wyjąć" for remove. In addition to the proposal the glossary got an entry "exclude", because Brazilian Portuguese has the same trap with its word for delete | `GLOSSARY.md` §3, §3.1 |
| F-14 Forward and next are one word in French and Hebrew | A rule in the keep-apart list: the navigation commands are the bare words, next and previous carry their noun | `GLOSSARY.md` §3.1 |
| F-15 "Archive" was "compressed file" in Chinese, where the product also has a compressed file that is no archive | Chinese "压缩包"; forms for the three concepts in Spanish and Portuguese | `GLOSSARY.md` §3, §3.1 |
| F-16 In Hebrew a term or option with a sign at its edge is reordered | The import wraps such a term in the left-to-right directive, and V-11 reports a bare one | `FORMATTING.md` §10; `CATALOG_FORMAT.md` §8 |
| F-17 The Hebrew guide said the first panel is at the right | Corrected: the panels keep their sides | `TRANSLATION_GUIDE.md` §5.11 |
| F-18 The no-break-space rule left out error messages, list patterns and the number before its noun | It applies to every role but four, and also after a number; the Czech and Slovak list seeds carry it | `FORMATTING.md` §8.3, §10 |
| F-19 The test catalog expected a narrow no-break space before the French colon | U+00A0, as the formatting rules say | `TESTS.md` §3.2 |
| F-20 The first-sentence cut ended at "z. B." and at an ordinal's period | A period after a digit, after a single letter or at the end of a listed abbreviation ends no sentence (registry field `abbreviations`) | `FORMATTING.md` §8.4 |
| F-21 The script check flagged correct Latin text and had no way out | It skips the role `keywords` and accepts a Latin token of the English text | `CATALOG_FORMAT.md` §8 (V-14) |
| F-22 The typed-word rule had no data for a keyboard's letters, and the comparison was underspecified | Registry field `typedLetters`; the comparison trims, normalizes and lower-cases | `CATALOG_FORMAT.md` §7.1, §8; `UI_AND_PLATFORMS.md` §5.6 |
| F-23 The terminal did not say where a right-to-left text that is too long is cut | In logical order, before it is ordered for the screen | `RIGHT_TO_LEFT.md` §7 |
| F-24 Capital or small letter for the bin and the desktop in Czech and Russian was unsettled | Settled per language and system | `GLOSSARY.md` §4; `TRANSLATION_GUIDE.md` §5.5, §5.9 |
| F-25 The command search glued a French article to its noun | In French an apostrophe becomes a space (registry field `apostrophe`) | `UI_AND_PLATFORMS.md` §6 |
| F-26 A reference to a file that does not exist | Corrected | `GLOSSARY.md` §3.1 |
| F-27 Spanish "marcador" for bookmark reads as the thing that marks | "favorito", and the pair joined the keep-apart list | `GLOSSARY.md` §3, §3.1 |

One remark outside the findings was taken up as well: the reversal of an ASCII path in a right-to-left paragraph
that EX15 saw is a property of Avalonia's layout, not of the bidirectional algorithm; `RIGHT_TO_LEFT.md` §3.3 now
says so.

**The EX14 sample.** 20 findings: no blocker, 3 major, 17 minor. All were accepted; four were solved in
another form than proposed, and the row says how. The reviewer read all 313 messages in each of the eleven
languages and counted 15 errors that a native reviewer would insist on and that today's appendices would
produce again (`EXPERIMENTS.md`, EX14, has the table by language). It said what it could judge: Spanish,
Brazilian Portuguese, German, French, Czech and Russian with confidence; Polish and Slovak in grammar, usage
only partly; Ukrainian in grammar, idiom partly; Chinese in grammar and punctuation, system terms partly;
Hebrew partly (plural forms, numerals, prefixes and direction, not idiom). It confirmed as sound the plural
forms of every draft against the CLDR categories and the agreement of all 55 pairs of a quoting sentence and
its label in the pilot's drafts. Where a translator's complaint was already answered by the appendices as
they stand, it did not report it.

| Finding | Resolution | Where |
|---|---|---|
| F-1 (major) A sentence that quotes a button, a choice or a command has no link to that label's message; the plan drafts the two in different steps by different agents, and the English source already quotes a command by a name it does not have | The source field `quotes`; rule V-17 holds the English texts together and rule V-12 (d) the translations; `draft export` gives the quoted entries' translations and puts a quoted entry into an earlier batch or the same one. The wrong quotation in the source is corrected under the new rule E-17 | `CATALOG_FORMAT.md` §4.1, §8; `CONVERSION_RULES.md` §6 |
| F-2 (major) The rule against a finished phrase inside a clause was prose only, and the pilot's own source broke it; the Russian and Ukrainian drafts are wrong for 1 and 21 there | Rule V-17 reports a `duration` in the style `long`, and a `msg` placeholder marked as a counted phrase, anywhere but at the start, after a colon or in parentheses | `CATALOG_FORMAT.md` §8 |
| F-3 (major) The second pass had no rule for a second reading: the same doubt failed in one language and passed in four, and one pass was wrong | A failure is an answer that is wrong, missing or hedged where the English text is plain; a second reading that the reader names but did not take is a pass with a remark, written into the entry for its reviewer. A hint row whose key label says what is kept, discarded or rolled back is safety-critical | `TRANSLATION_GUIDE.md` §6.2, §7.5 |
| F-4 The title of an operation was asked for in two forms in Ukrainian and Slovak, and the glossary offered title nouns where titles are commands | One form for the three uses of a title in the two guides, with an operation title as the example. Not as proposed: the glossary's second forms stay, and their note says that they are for a title only in the four languages whose titles are nouns | `TRANSLATION_GUIDE.md` §5.7, §5.8; `GLOSSARY.md` §3 |
| F-5 In three places the pilot tested other rules than the plan has now, and EX14 did not say so | EX14 names the three (the key-bar limit, the key names of three languages, one agent for all steps) and says that no draft of the pilot is a seed | `EXPERIMENTS.md`, EX14 |
| F-6 No rule checked the form for whole millions that three style guides prescribe | Rule V-11 reports a `many` form without "de" in Spanish, Brazilian Portuguese and French, with a comment for the entries that have no noun after the number | `CATALOG_FORMAT.md` §8 |
| F-7 The Hebrew rule for a prefix before a placeholder had no check and missed values that begin with a hyphen | Rule V-11 checks it; the guide names the hyphen | `CATALOG_FORMAT.md` §8; `TRANSLATION_GUIDE.md` §5.11 |
| F-8 In a hint row nothing checked the signs between keys or the keys written as text | Rule V-08 holds the placeholders, the signs and such runs of an item to the English item; the translator's text says that they stay | `CATALOG_FORMAT.md` §8; `TRANSLATION_GUIDE.md` §2 |
| F-9 A glossary exception that nothing needs was never reported; the pilot left 361 | Rule V-12 reports an exception comment that is not needed | `CATALOG_FORMAT.md` §8 |
| F-10 Three rules on what may stand before a placeholder were wider than the languages need | The Czech, Slovak and Polish rule names its letters; the Portuguese and French rules are for names and texts, not for numbers | `FORMATTING.md` §10; `TRANSLATION_GUIDE.md` §5.2, §5.4 |
| F-11 "Pack into archive" came out as "compress into compressed file" in Spanish and Brazilian Portuguese | A pitfall in both guides gives the wording | `TRANSLATION_GUIDE.md` §5.1, §5.2 |
| F-12 The glossary had no terms for the words on which every second-pass fail turned | Eight entries with their meanings and roles (keep, discard, roll back, review, commit, end, hidden in a view, the terminal's Back). Not as proposed: their forms in the eleven languages are drafted by package L-D1 with the first batch that meets them, because this planning has no checked forms for them | `GLOSSARY.md` §3.2 |
| F-13 Five system names that the sample needs were not in the table of terms by operating system | Package L-D1 adds the five rows by that table's method; until then a draft that needs a name carries a review note. Not as proposed in its timing: the names were not looked up in this planning | `GLOSSARY.md` §3.2 |
| F-14 The convention for a tooltip contradicted the English texts and one style guide | A tooltip takes the final punctuation of its English text | `TRANSLATION_GUIDE.md` §4 |
| F-15 The mark of the key-bar label "Delete!" collided with a Spanish rule and with the nine cells | The sentence rules do not apply to a key-bar label; the phrase for the permanent form replaces the mark where it fits | `CATALOG_FORMAT.md` §8; `TRANSLATION_GUIDE.md` §5.0 |
| F-16 Three seeds differed from what careful drafters wrote | The Ukrainian list word is "та", which never changes; the byte symbol in a rate is required in seven languages and free in four. Not as proposed for the French range: the en dash stays the seed, and the guide's row is not changed, because the seed is what the program writes | `FORMATTING.md` §5, §8.3 |
| F-17 In a Hebrew key row an item whose keys are written as text would be turned round, and the prompt mark of the typed-word label would land at the far end | The directive `{key:…}` makes such text a key segment; the code writes the prompt mark after the label | `CATALOG_FORMAT.md` §5.3; `UI_AND_PLATFORMS.md` §5.6 |
| F-18 Six English texts of the sample cannot be translated correctly as written | Rule E-17 rewords them; one of them becomes a selector over the kind of bin | `CONVERSION_RULES.md` §6 |
| F-19 Whether a hint row shows the typed word in both languages was not said, and the length check measured the English word | A hint row shows the UI language's word alone; the check measures the longest typed word of the catalog | `UI_AND_PLATFORMS.md` §5.6; `FORMATTING.md` §12 |
| F-20 Seven complaints of the translators that are right and were still open | The Czech, German, Polish, Slovak and Hebrew guides are corrected in the named rows; French `back` is "précédent"; the Czech form "nalezeno" is taken out of `find`; the terminal's Back has an entry | `TRANSLATION_GUIDE.md` §5.3, §5.5 to §5.7, §5.11; `GLOSSARY.md` §3, §3.2 |

What stays open after this review, and is said where it applies: the forms of the eight new glossary entries
and the five system names (package L-D1); the two worked Hebrew rows for the new directive, which
`HebrewRowTests` gets from package L-C8 with gate G-RTL-HE; and the wording of rule E-17's six texts, which
the owner reads with the plan.

#### 9.6.4 User experience, accessibility, right to left, platforms, packaging and tests

40 findings: 2 blockers, 20 major, 18 minor. All were accepted. Three were solved more strictly or otherwise than
the reviewer proposed (F-3, F-6, F-20) and one in part (F-35); the reason stands in its row. The plan was
corrected while the reviewer was still writing; the reviewer read the changed sections once more, confirmed both
blockers and 16 major findings as met, and reported two new findings in the changes themselves (F-39, F-40),
which are resolved below. The reviewer also confirmed the plan's statements about the menu, the key bar, the
drawn controls, the installer scripts, the packaging scripts and the drafted document changes against the code.
The sections changed after the reviewer's second reading have not had an independent review; the implementer
dry runs of §9.6.6 read them.

| Finding | Resolution | Where |
|---|---|---|
| F-1 (blocker) The Preview offer and the restart prompt had no buildable surface: a notification holds one text and is replaced by the next one | The offer is a card of its own in the main window; the restart prompt is a dialog after Settings has closed with OK; view model, focus, announcement and recording are specified | `UI_AND_PLATFORMS.md` §1.3, §1.4; D-L46; L-C1 |
| F-2 (blocker) The terminal's language decision used state that does not exist at that moment | `CanShow` reads only what is fixed before the session starts, and the call order in `RunSession` is given | `UI_AND_PLATFORMS.md` §5.5; §4.7.6 |
| F-3 Hebrew was allowed in every terminal the code cannot identify, also through SSH | Stricter than proposed: an allow-list of recognized terminals that is empty until a terminal's check has passed; never through SSH or a multiplexer; `FILECAT_RTL` for a person who knows their terminal | `UI_AND_PLATFORMS.md` §5.5, §5.8; D-L43; G-EX5-TERMINALS |
| F-4 No direction rule for text boxes that hold paths, masks, commands and patterns | A content kind per text box; a test fails for a text box without one | `RIGHT_TO_LEFT.md` §2.4 |
| F-5 Arrows that mean "becomes" point the wrong way in right-to-left text; "↔" between the two sides of a comparison puts the left name at the right | The arrow is catalog text (`Fmt.Route`); a right-to-left language writes "←"; V-11 and the mirrored pseudo-language enforce it. A message that names two sides carries the field `sides` and is kept left to right as a whole | `FORMATTING.md` §8.2, §9.3, §10; `RIGHT_TO_LEFT.md` §5.4 |
| F-6 Restart replayed the command line and had its own, narrower preconditions | `AppRestart` uses the exit's own test, starts the new process last in the exit handler, and builds its command line. Not as proposed: under an override the Language row stays usable, because starting once with `--ui-language en` is how a person leaves a language they cannot read | §4.7.7; `UI_AND_PLATFORMS.md` §1.4 |
| F-7 Docking and tab dragging had no right-to-left rule | `UiDirection.BoundsIn`, the dock layer left to right, the strip's logical axis, `MirroredDragTests` | `RIGHT_TO_LEFT.md` §2.5 |
| F-8 Test placement did not match the CI that exists; the release gate's cost was understated | Three test projects join CI; classes that looked at every window keep three windows per merge request and the rest is a release-gate check; the gate's cost is restated from the measured time per run | §4.14; `TESTS.md` §10, §14 |
| F-9 The conversion packages' exit check needed tools that Stage C would build | The screenshot sweep with its text list and the terminal scenario harness are built in Stage A (the new package L-A9); `SHOTS` and `FRAMES` are defined on them | §7.1; L-A9; `TESTS.md` §5.1, §9 |
| F-10 Pixel tests were placed in a test project that draws nothing | Every test that measures text or reads pixels is in `tests/FileCat.Rendering.Tests` | `TESTS.md` §1, §5.1, §8.1 |
| F-11 The language-dependent set-up of the application was specified where the screenshot tools, the tests and the start-up alert do not run | `LocalizedApplication.Install` and `Configure`, called by every application object | `RIGHT_TO_LEFT.md` §2.1; L-C2, L-C5, L-C6 |
| F-12 Generated installer files had no place in CI or in the signing run; one override could not be written as specified | Made by the publishing script in its payload phase into `artifacts/`; inputs of the compile script; the version message as language-prefixed lines in a desktop-only include | `UI_AND_PLATFORMS.md` §7.2, §7.3, §7.6 |
| F-13 Test languages were on by default, so a distribution's build would ship them | Off by default; `BUILD` and the CI environment switch them on; the build-time verbs need no compiler assembly | §4.14; D-L66 |
| F-14 A translated polkit sentence enlarges a prompt that was qualified at its largest size | `max` 100 for the two messages; gate G-POLKIT per language before its elements enter the policy | §4.10; D-L41; `TESTS.md` §12 |
| F-15 Layout twins collided between languages and had no page context | Letters only, the UI language's table first, applied where letter commands are folded today (K-12) | `UI_AND_PLATFORMS.md` §5.4; D-L53 |
| F-16 What happens when a language's state changes between releases was not specified | A table of every change; "Keep English" stores English; the file's writer keeps what it does not know; offers are recorded per front end | §4.7.4, §4.7.5 |
| F-17 Quick search with an input method showed no composition text on Windows | The client supports pre-edit text and the row shows it | `UI_AND_PLATFORMS.md` §3.4 |
| F-18 Removing `InputGesture` removed the shortcut from the accessibility tree; the menu item theme did not exist | `MenuKeyText` also sets the accelerator key; the theme is a recorded copy of Fluent's with a test bound to the Avalonia version | `UI_AND_PLATFORMS.md` §3.3 |
| F-19 The RPM and the Arch package did not take the generated files | The metainfo file travels in the tarball; the spec, the RPM build script and the Arch files are named | `UI_AND_PLATFORMS.md` §8.2, §8.3 |
| F-20 The key bar could not meet the layout acceptance; the column rule did not match the code | Key-bar labels have eight cells and trim by design below 1280 width (the reviewer proposed to exempt them at every size; with the English width as the limit the report can stay strict where English fits); columns get a minimum by language | `UI_AND_PLATFORMS.md` §2.2 (R-L8, R-L9), §2.4 |
| F-21 Layout acceptance covered one window size in one theme | Each window at its own minimum size, a fixed-width theme, five scenes; three more rows wrap | `UI_AND_PLATFORMS.md` §2.1, §2.2 |
| F-22 to F-24 (scroll bars of drawn controls; icon rules; first-strong text boxes and the caret) | The third scroll-bar case; D-L39 now equals the appendix, and "Switch panel back" is not mirrored; `FollowFirstStrong`, known limitation K-11 | `RIGHT_TO_LEFT.md` §2.4, §3, §4 |
| F-25, F-26 (what Windows tells a screen reader; shortcuts on punctuation keys) | K-6 reworded and first in gate G-EX8; known limitation K-13 with its consequence in gate G-EX6-KEYS | §9.1; `FORMATTING.md` §11.4 |
| F-27, F-28 (piped console text on Windows; recommended font packages) | The console's code page when the text survives it, else English; `Suggests` | `UI_AND_PLATFORMS.md` §5.7, §8.4 |
| F-29, F-30 (text in another language than the UI language; endonyms the terminal cannot draw) | Font fallback and direction for the offer; no offer and the English name where the language cannot be drawn | `UI_AND_PLATFORMS.md` §1.1 to §1.3, §2.6 |
| F-31, F-32 (Stage C in a release without a language; the rollback switch and the payload check) | The Language row is hidden while the build holds English only; `--english-only` for the generated platform files; `payload` runs in the packaging scripts | §7.5.1, §7.5.5; `UI_AND_PLATFORMS.md` §7.6 |
| F-33, F-34 (scripts not pinned to English; what the macOS bundle declares) | The scripts under `eng/` set the variable; a right-to-left language is declared only when Reviewed | L-A5; `UI_AND_PLATFORMS.md` §9.1; D-L61 |
| F-35 A translated row may lose key names at 60 columns | In part. The limit is a warning in a draft and an error in a reviewed entry unless the reviewer records a width exception; the case is known limitation K-14, and the glossary may give a term a short form for rows. It is not an unconditional error, because the only cure is abbreviation, which costs readability at every width; measured in the sample, 1 row of 33 exceeds the limit | `CATALOG_FORMAT.md` §5.5, V-09 |
| F-39 (found in the change that answered F-12) The generated installer text was outside the signing run's payload and its manifest; no CI job compiles the terminal installer | The text folders are payload folders under `artifacts/publish/`, listed in the signing run's payload folders with a new manifest schema number; the `windows` job also builds the terminal payload and compiles the terminal script | `UI_AND_PLATFORMS.md` §7.6; §4.14; L-B16 |
| F-40 Leftovers of the changes: two numbers that were not measurements; three places with the replaced terminal rule; two test rows | Corrected in each place | `UI_AND_PLATFORMS.md` §2.2; `RIGHT_TO_LEFT.md` §7; D-L54; §4.7.6; `TESTS.md` §8.1, §9 |
| F-36 to F-38 (three checks that could not run; drafted document changes; six small inconsistencies) | The Fluent keys are enumerated at run time; the release form is built for its test; `--admit` for gate builds; the three drafted texts corrected; the six inconsistencies corrected | `TESTS.md` §2, §5.2; §7.5.7; §2.2, §4.7.6 |

#### 9.6.5 Questions raised by building and running the translation pilot

Building the pilot's exporter, importer and validator from the appendices alone raised 57 questions: 14
contradictions that changed results, 36 things the appendices did not say, and 7 raised by the first corrections.
All were resolved in the appendices; none is open.

| Group | Questions | Resolution | Where |
|---|---|---|---|
| Width limits of terminal rows against the longest key names | 5 | A row is measured with the names the terminal really shows; the terminal shows the English names of the named keys in every language; the last step keeps 59 cells or the English width unless a reviewer records an exception | `CATALOG_FORMAT.md` §5.5, V-09; `FORMATTING.md` §11.1; D-L26 |
| Variants: width steps with a selector or a plural, enum members, which count selects, equal English forms | 10 | Steps may carry selector and plural variants; a catalog lists the enum's members; the selecting count is named; a text that depends on a number without showing it is a selector over `OneOrMany` | `CATALOG_FORMAT.md` §5.2, §5.4, §5.5, V-04, V-06; `CONVERSION_RULES.md` §3.4, §3.6 |
| Names, areas and reuse of messages | 6 | The name algorithm's details; hand-named areas for units, lists and names; no reuse across those | `CONVERSION_RULES.md` §2.2, §8.4 |
| Sinks, roles and placeholder types that real code has and the tables lacked | 8 | More sinks and types; sentence roles defined; enum subsets and `HostSystem` | `CONVERSION_RULES.md` §2.3, §2.4, §3.4; `CATALOG_FORMAT.md` V-17 |
| Listed English changes (E-01, E-02, E-04, E-06, E-07) at their edges; framed system messages | 6 | Each rule's scope sharpened; new rule E-12 with the twenty class sentences | `CONVERSION_RULES.md` §6; `FORMATTING.md` §13 |
| Keys and identifiers inside texts; the do-not-translate list | 6 | Which tokens are keys; identifiers stay literal; options and variables are written literally | `CONVERSION_RULES.md` §3.8, §3.9; `GLOSSARY.md` §2; V-12 |
| Validation details: access keys, quotation marks, identical texts, scripts, typed words, edge spaces | 9 | V-10, V-11, V-14, V-16, V-18 defined to the case; layout spaces at the edges are allowed where the source has them | `CATALOG_FORMAT.md` §5.1, §8 |
| Translation files and the drafting workflow: comments, states, batches, what an import refuses | 7 | PO comment forms; one state per message for statistics; batches across areas; the importer's refusals | `CATALOG_FORMAT.md` §6; `TRANSLATION_GUIDE.md` §7 |

The eleven drafting runs then showed what no document review had. Their findings changed the design in these
places:

| Finding (first reported by) | Change |
|---|---|
| Translated key names make every terminal row wider (German) | filecat-tui shows the English names of the named keys in every language and arrow symbols outside English (`FORMATTING.md` §11.1; decision D-L26) |
| A plural category is not a number: a text that depends on a number without showing it cannot be a plural message (Russian) | The selector over `OneOrMany` (`CATALOG_FORMAT.md` §5.4; `CONVERSION_RULES.md` §3.6) |
| A counted phrase inside a sentence needs a case that the phrase cannot take (Russian) | A counted phrase or a list stands only after a colon, in parentheses or as an item; such sentences are reworded by rule E-03 (`CONVERSION_RULES.md` §3.7) |
| A long duration inside a sentence needs agreement (Russian) | The long duration style stands alone or after a colon; small fixed numbers stay literal (`FORMATTING.md` §6.1) |
| A second number in a sentence cannot make words agree (Russian, Spanish) | Drafting rule 3 and the translator's guide: a nominal form for the second number (`TRANSLATION_GUIDE.md` §2, §7.3) |
| Glossary terms were attached to another sense of the English word (German, Spanish) | Glossary entries carry roles and excluded senses; a justified deviation is a recorded exception (`GLOSSARY.md` §1) |
| The message ID tells the second-pass reader the English text | The reader gets running numbers (`TRANSLATION_GUIDE.md` §7.5) |
| macOS and the Linux desktops name the bin differently in a language where English says "Trash" for both (Brazilian Portuguese) | The selector over the bin has three members, and a selector has a member for every case in which some language needs another text (`CATALOG_FORMAT.md` §5.4) |
| A glossary word does not fit a key-bar label of eight cells (French, Czech) | A glossary form can be marked `short`, offered and accepted only in the roles that count cells (`GLOSSARY.md` §1) |
| Two width rules for the last step of a row disagreed (French) | One limit, and a reviewer's recorded exception for a row that cannot meet it (`CATALOG_FORMAT.md` §5.5, V-09) |
| A unit word after a number with decimals needs a form the plural engine does not choose (Czech, Polish) | After such a number a translation writes the unit's symbol, and the note of the message says that the number has decimals (`FORMATTING.md` §2.4; `CONVERSION_RULES.md` §2.5; `TRANSLATION_GUIDE.md` §7.3) |
| A word that stands alone must agree with a noun the text does not show (Czech) | The note names the noun (`CONVERSION_RULES.md` §2.5; `TRANSLATION_GUIDE.md` §7.3) |
| A verbal noun, which the vendor's guide asks for in command descriptions, cannot carry a second clause (Polish) | Polish command descriptions and tooltips are sentences in the third person (`TRANSLATION_GUIDE.md` §5.6) |
| The notes of ten titles said "verb in the command form", against the language's own form for a title (Slovak) | A note never prescribes the form of a translation; the role and the style guide decide it. "Delete permanently" got a noun form in the glossary for the languages whose titles are nouns (`TRANSLATION_GUIDE.md` §3, §4; `GLOSSARY.md` §3) |
| A note cannot answer the check for a translation that rightly equals the English text (Polish) | A drafted entry can say `sameAsEnglish` and name its `glossaryExceptions`; the import writes the comments the checks read (`CONVERSION_RULES.md` §8.6; `TRANSLATION_GUIDE.md` §7.3) |
| The access-key rule of the two Cyrillic guides excluded the letter of its own example (Ukrainian) | The rule names the lower-case letters with descenders; a word's capital first letter is always allowed (`TRANSLATION_GUIDE.md` §5.8, §5.9) |
| A glossary word was asked for inside a longer glossary term, and for the other part of speech of the same English word (Ukrainian, Chinese) | A longer term takes the occurrence from a shorter one, and a form of any entry of the English word satisfies the check (`GLOSSARY.md` §1) |
| The check for half-width punctuation beside Han characters flagged the separator of keyword lists (Chinese) | The role `keywords` is exempt (`CATALOG_FORMAT.md` §8, V-11) |
| The Chinese guide forbade the em dash without saying what to write, and the rule against added politeness was read against the Chinese 请 (Chinese) | Both rows now say what to write (`TRANSLATION_GUIDE.md` §5.0, §5.10) |
| The glossary check knew a Hebrew verb by its verbal noun and infinitive alone and asked for the article where Hebrew drops it (31 and 2 false warnings); Undo had no verb form (Hebrew) | A Hebrew action term lists further forms, and a Hebrew stem leaves off a leading article; Undo got its verb form (`GLOSSARY.md` §1, §3) |
| Four Hebrew key rows were one or two cells wider than the limit when measured with the longest key names (Hebrew) | The limit's exception covers them: with the keys as shown the rows are 22 to 37 cells wide. A reviewer confirms the exception or shortens the row (`CATALOG_FORMAT.md` §5.5) |
| The second pass failed 6 of 957 entries, all on a label of one or two words without a note ("End" in the installer, "Keep" and "Roll back" in terminal rows: Spanish, German, Polish, Slovak, Hebrew), and its readers could not tell "move to the bin" from "open the bin" in narrow rows that drop the verb in English | The converter writes two kinds of note by hand: what a one-word or two-word choice does and what its opposite is, and what each key of a hint row does in full (`CONVERSION_RULES.md` §2.5). The glossary gets the terms that had none there (keep, commit, end, roll back) through the drafting step's path for new terms (`TRANSLATION_GUIDE.md` §7.3) |
| No readable text fits the last step of one key row, in every language drafted | A drafting result can record a width exception with its reason, which a reviewer confirms or replaces by a shorter row (`CATALOG_FORMAT.md` §5.5; `TRANSLATION_GUIDE.md` §7.3) |

#### 9.6.6 Implementer dry runs

For each stage a fresh reader got the plan and its appendices and nothing else, and listed every decision it
would have to make, every contradiction, every fact it would have to look up at a risk, and every test gap, for
the packages of its stage. The items were resolved in the plan. Then the dry run was repeated once.

**Stage A, first round.** 124 items: 54 decisions left to the implementer, 51 contradictions or ambiguities, 4
facts to look up, 15 test gaps. Every item was resolved in the plan; none was rejected. The table groups items
that one change answers.

| Items | Resolution | Where |
|---|---|---|
| Q-L-A6-1 to 6-6 | The start-up benchmark's file (a JSON object with its members, units and time origin), its stamps and members, what the script starts on each system, its parameters, output, time-out and exit codes; the point that does not exist yet is written as `null` and added by L-A4; the unit test asserts the pure JSON writer | §4.13; `TESTS.md` §13; L-A6, L-A4 |
| Q-L-A6-7 | More pairs on the idle workstation, then a stop condition: the owner names another reference machine | §4.13; L-A6 |
| Q-L-A1-1, Q-L-A1-13, Q-L-A1-14 | The two lock files belong to L-A1; one list of `.gitattributes` patterns; `eng` is already a build input of every packaging script | §4.16.4; `CATALOG_FORMAT.md` §1; L-A1 |
| Q-L-A1-2, Q-L-A5-2, Q-X-7, Q-X-9 | The documents' paths; D-61 and D-25 in L-A1, the assumption in the Stage B close-out; the "Changed" sentence goes into the unreleased notes in L-A5; the ledger is created by L-A6; the assumption is always called "assumption A-04" | §7.1, §7.5.7, §8; L-A1, L-A5, L-A6, L-B16 |
| Q-L-A1-3, Q-L-A1-5, Q-L-A8-7, Q-X-3, Q-X-4 | Which package implements which half of which rule; the samples of the length rule are built by the tool and need no product code; no rule reads product source; V-19 is the tool's own walk over the compiled text; the do-not-translate list exists from L-A1 | `CATALOG_FORMAT.md` §8; `FORMATTING.md` §12; `GLOSSARY.md` §1 |
| Q-L-A1-4, Q-L-A8-5, Q-L-A8-6 | Rules for the registration list; the plural expression and the typography data of a language are registry fields, proved against CLDR or read by the tool alone | `CATALOG_FORMAT.md` §7, §7.1, §7.3 |
| Q-L-A1-6, Q-L-A1-7, Q-L-A1-10 | One form of a finding's line with its level; the options and the exact files of `validate`; what `--version` prints and how the three systems are covered | `CONVERSION_RULES.md` §8.1, §8.2; L-A1 |
| Q-L-A1-8, Q-L-A1-9 | The closed list of the source-style rule; the letters of English; the rule for a typed word in capitals | `CATALOG_FORMAT.md` §7, §8 |
| Q-L-A1-11 | The CLDR file's source, size and SHA-256, a test that asserts it, the one place of its license and the notice row | §4.14, §4.16.4 |
| Q-L-A1-12, Q-L-A2-10, Q-L-A3-11, Q-L-A3-13, Q-L-A4-5, Q-L-A4-12 | How the tests reach the tool (an aliased reference), the fixtures and the runtime's test seams, the fixture registry with the eleven languages, catalogs for stored references in a test host, the child program of the process tests, and how the test-host file reaches the eight test projects | `TESTS.md` §1; §4.4 |
| Q-L-A1-15 | One test compares the schema file with the tool's lists | `CATALOG_FORMAT.md` §4 |
| Q-L-A2-1, Q-L-A2-3 | The registry resource and the descriptor table laid out field by field; the three flags a message needs at run time are a fourth byte of the slot layout | `CATALOG_FORMAT.md` §10, §10.1, §10.2 |
| Q-L-A2-2, Q-L-A2-4 | A complete generated accessor file, the factories of `MessageArg`, how options and fixed keys travel; a command's ID is passed as text and checked by a unit test | §4.2; `TESTS.md` §3.1 |
| Q-L-A2-5, Q-L-A2-13 | The registry's format and reader are a file of their own; the complete list of linked files; the tool's path and configuration; four build properties | §4.4, §4.14, §4.16.4 |
| Q-L-A2-6, Q-L-A2-7, Q-L-A2-8 | One stale-accessor check (the whole file, line ends ignored; no hash line); the glossary is no build input, the key-name file is created by L-A2; the fixed text for an unreadable catalog is a marked literal | §4.2, §4.4, §4.14, §4.15 |
| Q-L-A2-9, Q-L-A4-3, Q-L-A8-4 | `UiLanguage`'s members; what the registry lists and what `Shipped` and `TryGet` hold; a disabled language is registered without a catalog and has its own member in the decision; a table of builds against states | §4.4, §4.7.4 to §4.7.6; `CATALOG_FORMAT.md` §7.4 |
| Q-L-A2-11 | No compact operand exists; the reading rule for CLDR's sample lists | §4.6; `TESTS.md` §3.1 |
| Q-L-A2-12, Q-X-2 | Zero messages and zero areas are valid; L-A2 sets the component property in every component's project | `CATALOG_FORMAT.md` §4; §4.16.4; L-A2 |
| Q-L-A3-1, Q-L-A3-2, Q-L-A3-5 | The member list of `Fmt` with its enums; joiners and lists take and return `LocalizedText`, a single value becomes a text through `LocalizedText.Of`; the key map and the date format setting reach the formatter through two named members | `FORMATTING.md` §15; §4.2, §4.3 |
| Q-L-A3-3, Q-L-A3-4, Q-L-A3-20 | The members of `RegionalFormat` and `TextDirection`; the regional rule is a pure function that gets the current culture as an argument | §4.4; `FORMATTING.md` §1.1 |
| Q-L-A3-6, Q-L-A3-12 | The ASCII separators are the frame writer's (L-B14) and are tested there; the tests and the measurement that need `Start` or `Freeze` moved to L-A4 | `FORMATTING.md` §2.3; `TESTS.md` §3.2, §3.3; L-A3, L-A4 |
| Q-L-A3-7 | One table of date and time styles that keeps today's behavior: the column styles follow the date format setting, the regional ones do not | `FORMATTING.md` §7; `CONVERSION_RULES.md` §2.4 |
| Q-L-A3-8, Q-L-A3-9 | The value of the whole-power-of-two size style; the split of a shortened name as a function of its limit | `FORMATTING.md` §4.1, §9.1 |
| Q-L-A3-10, Q-L-A3-15 | The two hand-written areas entry by entry; the key-name file's schema with the English table and its spoken names | `FORMATTING.md` §11.5, §16 |
| Q-L-A3-14 | The invariant chord text is added in L-A3; one test keeps the old and the new English names equal until L-B1 | §4.16.3 |
| Q-L-A3-16 | One isolation table, in the formatting appendix | §4.5; `FORMATTING.md` §9.3 |
| Q-L-A3-17, Q-L-A3-19 | What `Fault.New` does without a fitting constructor, and the layout of the English details; the depth rule of a stored form on both sides | §4.3, §4.12.1 |
| Q-L-A3-18 | The measuring program's catalog, measurements and output | §4.13 |
| Q-L-A4-1 | One rule for the walk over the arguments that needs no table of options | §4.7.1 |
| Q-L-A4-2, Q-L-A4-13 | The declarations of the stored choice's types; the two members of the settings store by name | §4.7.4 |
| Q-L-A4-4, Q-L-A4-8 | The existing authority type and its test seam; the elevated test is the pure one; the helper never refuses an operation for its language | §4.7.6; `TESTS.md` §11.1 |
| Q-L-A4-6, Q-L-A4-7, Q-L-A4-9, Q-L-A4-11, Q-L-A4-14 | The two lines of help text; a package on every row of the entry points; who freezes and where the profile opens; the catalogs of a process declared once and tested by reflection; a worker sets the Windows languages | §4.7.6, §4.16.2 |
| Q-L-A4-10 | The owner of the four environment rows and the expected tags | `TESTS.md` §3.3 |
| Q-L-A5-1, Q-L-A5-3 | The search pattern that means the old hook; the receipt's list is the evidence for scripts | L-A5 |
| Q-L-A7-1, Q-L-A7-10, Q-L-A7-12 | Every project under `src/` writes its compiler arguments; what makes a count the same on every machine, and the comparison that proves it; how the tool finds the pinned SDK's compiler | §4.14; `CONVERSION_RULES.md` §8.1, §9.1, §10 |
| Q-L-A7-2, Q-L-A7-3, Q-L-A7-9, Q-L-A7-13 | The analyzer's data file with a recognizer for every position, the rule by which sinks are learned and given a role, the scanners for files that are not C#, the allowed sites of the two scopes, and how far a value is followed | `CONVERSION_RULES.md` §9.2, §9.5 |
| Q-L-A7-4, Q-L-A7-5 | The name algorithm keeps short function words, takes a member's name where a member only returns the text, and cuts at 48 characters; the fixtures are files of their own | `CONVERSION_RULES.md` §2.2; `TESTS.md` §4.3 |
| Q-L-A7-6, Q-L-A7-7, Q-L-A7-8, Q-L-A7-11 | The parts and areas as a data file with the part IDs; the schema of an accepted conversion; the counts file and the seven reports; markers are written by the conversion packages, the first record has none | `CONVERSION_RULES.md` §8.3, §8.6, §10 |
| Q-L-A8-1, Q-L-A8-2, Q-L-A8-3 | The three registration entries written out; the letter maps, the character list, the long word and every rule of the three transformations; `pseudo` is an aid for reading | `CATALOG_FORMAT.md` §11 |
| Q-L-A8-8, Q-L-A8-9, Q-L-A8-15 | The review ledger's columns and how its lines are found; obsolete entries stay until the release checklist drops them; translation files are never wrapped | `CATALOG_FORMAT.md` §6.2, §6.4, §6.5 |
| Q-L-A8-10, Q-L-A8-11, Q-L-A8-12, Q-L-A8-13, Q-L-A8-14, Q-L-A8-16 | The two size numbers and the verb's inputs; the documents file and its table layout; the tier of each of the 32 roles and the sampling rule; the draft batches; test classes for the three verbs; one spelling of `language add` | §4.13; `CONVERSION_RULES.md` §8.2, §8.6; `TESTS.md` §4.2 |
| Q-L-A9-1 to 9-14 | The five scenes by name; the 62 scenarios with their keys and fixture; the rule and first content of the skip list; everything a sweep pictures; the files both tools write; which texts count as interface text and who says so; the controls that report their own text; the report's members by package; the options for the largest fonts and the driver script's parameters; the frame observer among L-A9's changes; the sample folder entry by entry. The check per conversion part no longer needs a mapping from parts to commands: it matches the shown texts against the part's literals | `TESTS.md` §5.1, §9; §7.3 (Stage B checklist, L-A9) |
| Q-X-1, Q-X-5, Q-X-6 | The steps of `CHECKS` per package of Stage A; a package for every new type and member, one member order; a package for every step of the CI job | §7.1, §4.14, §4.16.1 |
| Q-X-8 | The section EX14 is part of the experiments appendix | `EXPERIMENTS.md` |

Three resolutions changed a decision of the first draft and are named here for that reason: the accessor files
carry no hash line (the build compares the whole file); the tool has one package reference, `Wcwidth`, which
the terminal already has, because a length rule must measure cells with the terminal's own code; and a date
written inside a sentence keeps following the regional format, where an intermediate draft had made it follow
the date format setting.

**Stage B, first round.** 121 items: 44 decisions left to the implementer, 58 contradictions or ambiguities, 2
facts to look up, 17 test gaps. Every item was resolved in the plan; none was rejected. Several answers needed a
look at the code that the reader did not have, and each such fact is marked [code] where the plan states it.

| Items | Resolution | Where |
|---|---|---|
| Q-L-B1-1, Q-L-B1-2, Q-L-B9-4 | L-B1 changes logic, not text: it adds the typed value and leaves the message half of a row to the package that converts the text's file. The table of typed replacements has a package column for all 65 rows. A marker and its test belong to the package that owns the marked file | `CONVERSION_RULES.md` §5, §5.1; L-B1, L-B9, L-B10 |
| Q-L-B1-3 to Q-L-B1-6, Q-L-B12-11, Q-L-B16-13 | `ErrorText.ForPeople` is made by L-B1 without the frame, and the last commit of L-B16 changes its body; the tests which that commit breaks are found by a whole-solution run before and after it. `Classify` always returns a member, `Io` when nothing else fits. The area `Errors` has four messages with 42 English texts, is written by hand, and its code is a `msg` placeholder. The call sites of the old tokens are found by a search. `TerminalText.Reason` is replaced | §4.8; `FORMATTING.md` §13; `TESTS.md` §4.5; L-B16 |
| Q-L-B1-7, Q-L-B13-2 | Typed input is compared with a catalog word in two members of `FileCat.Core.Localization`, the one namespace where the two analyzer rules do not apply | `CONVERSION_RULES.md` §5, §9.2; §4.16.1 |
| Q-L-B1-8, Q-L-B1-9, Q-L-B1-10 | One public `DisplayName` method per enum that is shown; one naming rule for every enum, member, flag and field key that a row leaves unnamed; a single replacement in each of the three rows that offered two | `CONVERSION_RULES.md` §3.16, §5, §5.1 |
| Q-L-B1-11, Q-L-B1-12, Q-L-B1-18, Q-L-B1-19 | The Settings text box accepts the invariant form, the aliases and the names it shows itself, and saves the invariant form; line 80 only displays; the old key names are written to a fixture before their code is removed; a test class for the terminal's key file | `CONVERSION_RULES.md` §5.3; `TESTS.md` §4.5; L-B1 |
| Q-L-B1-13, Q-L-B7-2 | The consent code tests the verb of a change, so each plan kind keeps its branch; the helper's three headlines have names and a test class | `CONVERSION_RULES.md` §5.1 (T-41); `TESTS.md` §4.6 |
| Q-L-B1-14, Q-L-B1-15, Q-L-B1-16 | L-B1 has three commits, not parts, and a member is removed in the commit of its last reader; 65 families in every place; a site is found by its quoted text, not by its line | L-B1; §2.2; `CONVERSION_RULES.md` §5 |
| Q-L-B1-17, Q-L-B1-20, Q-X-15 | The proof of L-B1 is the text-flow report before and after, because rule A-02 cannot see literals; the test project and the method names for each row; the procedure for a text-flow finding in a later package | `CONVERSION_RULES.md` §5.2; `TESTS.md` §4.5; L-B1 |
| Q-L-B2-1, Q-L-B2-2, Q-L-B2-3 | A command holds a `LocalizedText` for each of its four texts, three of them absent exactly where the baseline has none; the keywords are one message, split at semicolons by a named member | L-B2; §4.16.3; `TESTS.md` §4.6 |
| Q-L-B2-4, Q-L-B9-1, Q-L-B10-1, Q-L-B15-1, Q-X-6, Q-X-7 | The parts were recounted from the inventory data, with both numbers for each. Every Core folder, the three AXAML files with their code-behind and the three Disk usage areas have a part, and L-B15 got a third one. The limit is about 1,700 texts. An area over 1,500 messages is split by a stated rule | `CONVERSION_RULES.md` §8.4, §8.6; §7.2 |
| Q-L-B2-5, Q-L-B2-6, Q-L-B2-7 | The longest baseline title and key-bar label are inside their limits; the key bar's limit is nine cells, which corrects the eight written before [code]. The fixture's columns and how each system's lines are written; the test command of part b | L-B2; `TESTS.md` §4.6; `UI_AND_PLATFORMS.md` §2 |
| Q-L-B3-1 to Q-L-B3-4 | L-B3 adds the title and summary texts of a job; the title test compares with a fixture changed by two listed rules; whether an issue's message names its path is computed from the message's arguments; the three bin members stay as marked bridges until their last use is converted | L-B3; `CONVERSION_RULES.md` §4, §5.1 (T-63); `TESTS.md` §4.6 |
| Q-L-B4-1 to Q-L-B4-7 | At least one message per CAB ID; what a lookup by reference returns for a split, a plural and a selector message; the naming rule for a member that is split; the size style of each CAB helper; the document keeps its own tables and columns and gets only its text cells written; the area of the thirteen linked files, the package of the links and the rule for an enum; what replaces the user-message key at its nine writers and two readers | L-B4; `CONVERSION_RULES.md` §2.2, §8.4, §8.6; `FORMATTING.md` §4.1; `TESTS.md` §2 |
| Q-L-B5-1 to Q-L-B5-10 | A package for every row of the stored-text table; an unconverted caller passes its rendered text through a bridge; the capture sites by name; the verification cache is a miss in both directions; the nine action names; L-B5 has no part and adds nothing to the converted list; the heading line and the language line are messages with their places and a test; tests for the rows of the desktop application; one list of records; what a frozen copy contains and from which commit | §4.12.2 to §4.12.5; L-B5; `TESTS.md` §4.6, §6; `CONVERSION_RULES.md` §5.1 (T-58), §9.5 |
| Q-L-B6-1, Q-L-B6-3, Q-L-B6-6, Q-X-13 | A style for invariant numbers and one for whole, quoted paths, both allowed in reports only; the HTML writer wraps isolated values in `<bdi>` elements; a test class for the report | `FORMATTING.md` §2.1, §9.1; §4.12.4; `TESTS.md` §4.6 |
| Q-L-B6-2, Q-L-B6-4, Q-L-B6-5, Q-X-2 | What the format-identifier attribute may mark, and how a mixed table is divided; the rule that derives an enum member's words; the file that takes a new do-not-translate term; five steps that decide between a message, an attribute and a marker, and when the stop applies | `CONVERSION_RULES.md` §3.9, §6 (E-08), §9.4 |
| Q-L-B7-1, Q-L-B7-3, Q-L-B9-2, Q-L-B12-7, Q-L-B12-8, Q-L-B16-7 | The shell picture helper's catalog is English only; the right-to-left flags and the isolation of the consent window are L-B7's, with a test; a worker role inside a front end's file is a named member; the managed terminal hosts are no components; the human-check entry and three C files carry a file marker each | §4.11, §4.15; `CONVERSION_RULES.md` §8.4, §9.4, §9.5; L-B7 |
| Q-L-B8-1, Q-L-B8-2 | The test filters for the recovery library; the file and the `switch` of the D-Bus refusal [code] | L-B8 |
| Q-L-B9-3, Q-L-B9-5, Q-L-B9-6, Q-L-B9-7 | The two notification overloads and the one the rewriter writes; markers for files that are not C#; one list of eleven AXAML attributes; the grammar of the picture worker's reply line and the test's criterion | §4.12.3; `CONVERSION_RULES.md` §3.13, §5.1 (T-59), §9.4; `TESTS.md` §4.6 |
| Q-L-B12-1, Q-L-B12-2, Q-L-B12-5, Q-L-B12-12 | One declaration of a hint item and one rule for the required items. No text is changed after it is made: the five review rows and the quit sentences are selector messages, and a key that the host takes is routed where the frame is written. A call with one variant, and a limit of twelve steps. The tests' helper, fixture and expected order | `UI_AND_PLATFORMS.md` §5.2; `CONVERSION_RULES.md` §3.15, §5.1 (T-32, T-37, T-43); `CATALOG_FORMAT.md` §4.1, §5.2; `TESTS.md` §2, §9 |
| Q-L-B12-3, Q-L-B12-4, Q-L-B12-6, Q-X-4 | The old string path and the count helpers stay, marked, until L-B14 removes them; one rule for who deletes a helper; the status members and the list that names them; how a terminal sink gets a layout space | L-B12, L-B14; `CONVERSION_RULES.md` §3.3, §4, §9.5 |
| Q-L-B12-9, Q-L-B12-10, Q-L-B12-13 | How the console help splits into messages; the row about wide hint rows is a record, not a stop; scenarios follow the terminal's own list of 103 page kinds [code], with a skip file and its six reasons | L-B12; `TESTS.md` §9 |
| Q-L-B13-1, Q-L-B13-3, Q-L-B13-4 | The typed words are L-B12's, with their message names and a test class; the corrected example of rule C-05 | `UI_AND_PLATFORMS.md` §5.6; §6, §8; `CONVERSION_RULES.md` §3.5; `TESTS.md` §9 |
| Q-L-B14-1, Q-L-B14-2, Q-X-11 | In an ASCII session the three characters are replaced in every text; one search pattern; filecat-tui formats numbers invariantly until the last commit of L-B14, so no regional separator reaches it earlier | `FORMATTING.md` §2.3; §4.4; `TESTS.md` §9; L-B14 |
| Q-L-B16-1, Q-L-B16-8 to Q-L-B16-11 | The split between L-B16, which generates the English files, and L-C11, which adds everything that is more than English, item by item, with the test methods of each. The default winget manifest is L-B16's. The shortcuts get no comments, because they have none today, which corrects decision D-L59 [code]. The desktop entry's keywords key is new and is L-C11's [code]. L-B16 works by hand and has its own procedure | L-B16, L-C11; `UI_AND_PLATFORMS.md` §7, §8.1; `TESTS.md` §4.4; `INVENTORY.md` §5 |
| Q-L-B16-2, Q-L-B16-3, Q-L-B16-15 | What a template holds and how its elements are paired with messages; the three globs of the close-out and the entries of the three components without a project; what the installer scanner skips; what each of those components may hold; the bundle's three strings are copied, not messages | `CONVERSION_RULES.md` §9.5, §10; `CATALOG_FORMAT.md` §8; `UI_AND_PLATFORMS.md` §9.1 |
| Q-L-B16-4, Q-L-B16-5, Q-L-B16-6, Q-L-B16-12 | The header's prototypes, its direction table, the languages of each build, and the two right-to-left rules. The native tests are ordinary tests; what needs an installation is part of gate G-EX11-COMPILE | §4.10; `CONVERSION_RULES.md` §8.2; `TESTS.md` §11.3 |
| Q-L-B16-14, Q-X-3 | One form of the shown-text file for both tools, with a kind column; the run for a library package; the complete list of exceptions at the close-out | `TESTS.md` §5.1, §9; §7.3 |
| Q-X-1, Q-X-14 | The bridge for an unconverted caller, and the close-out check that none is left; the pattern for an exception type that words its own message | `CONVERSION_RULES.md` §3.10; L-B16 |
| Q-X-5, Q-X-16 | The checklist step that sets the judged fields, the names of the access-key groups and the rule for the two length limits; all accepted proposals of a report go into one call | `CONVERSION_RULES.md` §8.3; §7.3 |
| Q-X-8, Q-X-9, Q-X-17 | A merge request stops when its own start-up difference is over 10 ms, and the sum is judged at the release gate; the two working days count from the first converting commit; the rule for a ledger row that several packages share | §7.1, §8 |
| Q-X-10, Q-X-12, Q-X-18, Q-X-19 | A test host's regional format follows the current culture, so the twenty test files that set it keep working; a style for each private size helper, with a listed English change where no style fits exactly; a part enters the converted list by its ID; one listed English change for the Latin abbreviation that seven baseline texts hold [EX1] | §4.4; `CONVERSION_RULES.md` §4, §6 (E-13, E-14), §8.5, §10 |

**Stage C, first round.** 121 items: 49 decisions left to the implementer, 44 contradictions or ambiguities, 9
facts to look up, 19 test gaps. Every item was resolved in the plan; none was rejected. Three answers corrected
statements of the plan about the code: what the command search does today, what the copied menu item theme
holds, and that FileCat sets no macOS menu yet.

| Items | Resolution | Where |
|---|---|---|
| Q-L-C1-1, Q-L-C1-2, Q-L-C1-3 | One rule for a build without a second language (`LanguageRegistry.HasChoice`): the row, the command and the terminal's action do not exist then; the command's four texts and that it stands in no menu | `UI_AND_PLATFORMS.md` §1.1; §7.3 (Stage C), §7.5.6 |
| Q-L-C1-4, Q-L-C1-5, Q-L-C1-6, Q-L-C1-21, Q-X-C-2 | A stored test language is honored in a test build; a stored value without an item gets an item of its own, and OK writes only a changed row; `Loc.Resolve` says what a choice would run in now, and `Loc.Decision` keeps the decision of the start | §4.7.5, §4.7.6; `UI_AND_PLATFORMS.md` §1.2 |
| Q-L-C1-7 to Q-L-C1-11 | The restart prompt's title, languages, directions and fonts; the message under an override; what each caller does when the choice cannot be written; the hand-over option with a bad value and after its time-out; `AppRestart` with a failed start, `Cancel` and a starter for tests; the three members that give the cause, in the exit test's own order [code] | `UI_AND_PLATFORMS.md` §1.3, §1.4; §4.7.7 |
| Q-L-C1-12, Q-L-C1-13, Q-L-C1-14, Q-L-C1-15 | The offer card's members, style classes and announcement, and the globe icon's drawing; the reviewers' names in the registry resource and in `UiLanguage`; the disabled-language notice with the English name and the moment it is recorded; the exact two lines of `environment.txt` | `UI_AND_PLATFORMS.md` §1.1, §1.3, §1.6; `CATALOG_FORMAT.md` §10.1; §4.4, §4.12.4 |
| Q-L-C1-16, Q-L-C1-17, Q-L-C8-9 | The terminal's language page, row by row with its keys and hint row; one table of the terminal's start notices with their messages, marks and records | `UI_AND_PLATFORMS.md` §1.7, §5.9 |
| Q-L-C1-18, Q-L-C1-19, Q-L-C1-20, Q-X-C-1 | Two scenes and a test language as the offered language, so that the card and the prompt can be shown before Stage D; a method for each behavior; the support document's text with its package; L-C1 builds in the two answers it needs from L-C6 and L-C8, which replace them | `TESTS.md` §5.1, §5.2, §9; §7.3 (L-C1), §7.5.7 |
| Q-L-C2-1, Q-L-C2-2, Q-L-C2-3, Q-X-C-3 | One table of the six application classes [code], both calls added by L-C2; the declarations and the place of each call; the test reads the six files; a test changes the language for one window through `ApplyTo`, because the direction style reads a resource | `RIGHT_TO_LEFT.md` §2.1; `TESTS.md` §5.2, §8.1 |
| Q-L-C2-4, Q-L-C2-5, Q-L-C2-6, Q-L-C2-7 | Names and roles of the 33 Fluent messages, with English held equal to the theme's own by a test; the macOS menu is new, built by a member that a test can call on any system [code]; the sentence about recording system panels is dropped; the audit test's assemblies and method, without an exception list | `UI_AND_PLATFORMS.md` §4.3; §6; `TESTS.md` §5.2, §9 |
| Q-L-C3-1, Q-L-C3-2, Q-L-C4-5 | The places that trim by design are one table with their sizes, and the sweep learns a control's place from a file of selectors; no limit is derived from a control's room; a word that is alone wider than its line may break | `UI_AND_PLATFORMS.md` §2.1, §2.2, §2.4; `TESTS.md` §5.1 |
| Q-L-C3-3, Q-L-C3-4, Q-L-C3-5, Q-L-C3-6, Q-L-C3-7 | The Size column's sample texts, the measuring function and the limit of a drag; a popup is its own top level, and each method of the menu test has its package; the four exact script calls; the corrected reference; a test per rule, and the statement that the sweep alone checks one | `UI_AND_PLATFORMS.md` §2.1, §2.2; §7.3 (L-C3); `TESTS.md` §5.1 |
| Q-L-C4-1, Q-L-C4-2, Q-L-C4-3, Q-L-C4-4 | The dry run required a builder inventory, scene coverage and a native check. The L-C4 follow-up supplies the branch fixtures and the coverage receipt contract. The placeholder helper retains its own precedence and attached-property test. Screenshot scope assigns all overlays to L-C4. | `UI_AND_PLATFORMS.md` §2.2, §2.3; DIALOG_COVERAGE §§1–6; §7.3; `TESTS.md` §5.1 |
| Q-L-C5-1, Q-L-C5-2, Q-L-C5-3, Q-L-C5-5 | `UiDirection` declared member by member, as a static helper; the work lists by search pattern with the counts verified in the code, and completeness by test, not by count [code]; content kinds for the cases the table lacked; the placeholder of a left-to-right box | `RIGHT_TO_LEFT.md` §2.1, §2.4, §2.5, §3; decision D-L38 |
| Q-L-C5-4, Q-L-C5-6, Q-L-C5-7 | A report window has one direction, and a recorded English document is left to right; how the key handler swaps a key, where it sits and what each control does; expander arrows mirror by themselves, and other shapes get a left-to-right host | `RIGHT_TO_LEFT.md` §2.2, §4, §6; §6 |
| Q-L-C5-8, Q-L-C5-9, Q-L-C5-10 | A method for each rule that had none; a table of controls against the four theories, and the key test without the tab buttons; the package's commands and its evidence with six points to look at | `TESTS.md` §8.1; §7.3 (L-C5) |
| Q-L-C6-1 to Q-L-C6-7 | Both types declared with pure overloads for the tests; a family is installed when the drawing library finds it; the notice names the English name, has three cases, a record in `language.json` and a table from system and script to its text; the question that `Covers` asks; the three recipes' font lines belong to L-C6, with a test | `UI_AND_PLATFORMS.md` §2.6; §4.7.4; §7.3 (L-C6); `TESTS.md` §5.2 |
| Q-L-C7-1, Q-L-C7-2, Q-L-C7-3 | The two front ends search by different rules today, and each keeps its own [code]; the shared matcher is the folding and the word split, declared; the order of results, the scope of each folding rule and the result line are stated, with a fixture of today's results | `UI_AND_PLATFORMS.md` §6; `TESTS.md` §5.2 |
| Q-L-C7-4, Q-L-C7-5, Q-L-C7-10 | The formatter passes a message with an access key through the right form, so no call site does and none can bypass it; the convention is a bit of the registry; the pseudo-language test compares with English, because English duplicates are left alone | `UI_AND_PLATFORMS.md` §3.1; `CATALOG_FORMAT.md` §10, §10.1; `TESTS.md` §10 |
| Q-L-C7-6, Q-L-C7-7, Q-L-C7-8, Q-L-C7-9 | Isolates are removed at named gates: one clipboard member with an analyzer rule, the line writer of each report, a role flag and two helpers for accessible names; logs need none. A test class proves each kind. The screenshot tools and the rendering tests switch isolation on in the same commit. Package L-A9 writes the baseline list of names | §7.3 (L-C7, L-A9); `CONVERSION_RULES.md` §9.2; `TESTS.md` §8.2, §10 |
| Q-L-C8-1, Q-L-C8-2, Q-L-C8-8, Q-L-C8-11 | The terminal types declared with a pure overload; the multiplexer test's variables [code]; the gate row's procedure, its judge and that the package is done with either result; the Help sentence for the variable | `UI_AND_PLATFORMS.md` §5.5; `TESTS.md` §9, §12 |
| Q-L-C8-3, Q-L-C8-4 | A text says when its base is left to right; a hint item that begins with a key keeps the key at the left; five worked rows with their expected cells | `RIGHT_TO_LEFT.md` §7; §4.4 |
| Q-L-C8-5, Q-L-C8-6, Q-L-C8-7, Q-L-C8-10, Q-L-C8-12 | The scenarios are Stage B's, by the terminal's own page list; the layout report's records, file, matching key and own test; where width exceptions come from; which columns are sized and how; five rules by kind of text, with a stop condition, in place of "nothing is cut" | `UI_AND_PLATFORMS.md` §5.1, §5.10; `TESTS.md` §9 |
| Q-L-C9-1, Q-L-C9-2, Q-L-C9-3, Q-L-C9-4 | The attached property takes the chord and sets the text and the spoken name; the copy is one control theme with its icon theme and four resources, merged into the application's resources; its source is pinned by tag, size and hash [source: read in this planning]; FileCat exports no menu on macOS [code] | `UI_AND_PLATFORMS.md` §3.3; `SOURCES.md` §9 |
| Q-L-C9-5, Q-L-C9-6, Q-L-C9-7, Q-L-C9-8, Q-L-C9-10 | Spoken names of the modifiers and a fallback for the other keys; the twin data goes into the registry entries with L-D1; the Ukrainian table written out; the input client's class and edge cases; the data of the two tests, and that a saved key map holds changed commands only [code] | `FORMATTING.md` §11.3; `UI_AND_PLATFORMS.md` §3.4, §5.4; §7.3 (L-C9); `TESTS.md` §5.2, §9 |
| Q-L-C9-9 | Already answered by the Stage B round: the typed words are L-B12's, with a test class | §6, §8 |
| Q-L-C10-1 to Q-L-C10-6 | One rule in one table; `ConsoleText` takes the message and chooses language and encoding itself, declared with a pure member for the tests; the six methods and the child program; the sites by search and an analyzer rule | `UI_AND_PLATFORMS.md` §5.7; §7.3 (L-C10); `TESTS.md` §1, §9 |
| Q-L-C11-1, Q-L-C11-5, Q-L-C11-13 | Already answered by the Stage B round (the split with L-B16, the new keywords key); the stop condition became a note | §7.3 (L-B16, L-C11) |
| Q-L-C11-2, Q-L-C11-3, Q-L-C11-8 | Admission is a registry field per kind of file, with the meaning of a Reviewed component and the gate behind each kind; the tests run on a fixture registry with two admitted languages; one rule for what the bundle declares | `CATALOG_FORMAT.md` §7.1; `UI_AND_PLATFORMS.md` §9.1; §7.3 (L-C11) |
| Q-L-C11-4, Q-L-C11-6, Q-L-C11-7, Q-L-C11-9 | Where the Linux validators run and what the test does without them; how a template's element finds its message, and the keywords as one message; what each kind of `system` writes and how each script uses it; the catalog script's output keys, fixture and command | `TESTS.md` §4.4, §12; `UI_AND_PLATFORMS.md` §7.5, §8.1, §8.2 |
| Q-L-C11-10, Q-L-C11-11, Q-L-C11-12 | `payload` checks catalogs and sizes, and the scripts refuse the marker; a check for each change, and a rule for POSIX names; the vendored Chinese file arrives with its language, and a language folder without an entry is an error | §7.5.5; `CATALOG_FORMAT.md` §7.1; `TESTS.md` §4.4 |
| Q-L-C12-1 to Q-L-C12-4 | Count scenes and scenarios are added on the main branch before the proof, so the proof changes no tooling; the proof set is named by rule, and the Welsh need not be good; Welsh is registered on the branch only; the checks with their expected results there | §7.3 (L-C12); `TRANSLATION_GUIDE.md` §10.5; decision D-L66; `TESTS.md` §2, §5.1, §9 |
| Q-X-C-4, Q-X-C-6, Q-X-C-7, Q-X-C-8 | Areas for the new files and one rule for messages that never were literals; the complete list of messages that stay English; sites are found by member or quoted code, not by line; where pictures and reports are kept | §7.3 (Stage C); `CONVERSION_RULES.md` §8.4; §4.15; §9.4 |
| Q-X-C-5, Q-X-C-9 | The report members and script checks that three packages add are in their tables and in one table of the script; every test class of the catalog has a package, and the scan for escaped isolates is two checks, not a hook | §7.3; `TESTS.md` §5.1, §8.2 |

**Stage D and Stage W, first round.** 89 items: 36 decisions left to the implementer, 36 contradictions or
ambiguities, 2 facts to look up, 15 test gaps. The 75 items on Stage D and on the release mechanics were
resolved in the plan. The 14 items on Stage W showed that its packages cannot be implemented from this plan:
the stage's rules were decided and its four packages were marked Blocked, with what they wait for.

| Items | Resolution | Where |
|---|---|---|
| Q-L-D1-1, Q-L-D1-2, Q-L-D1-3, Q-L-D1-4, Q-L-D1-16 | A form's stem is computed by one rule, so the seed needs no judgement per word; the term IDs follow a rule; English endings are derived, and a longer term takes an occurrence from a shorter one; `pos` is information only; a term of one system applies wherever its English name stands; the seed `enNot` values, and which packages add more | `GLOSSARY.md` §1, §3 |
| Q-L-D1-5, Q-L-D1-6, Q-L-D1-7, Q-L-D1-8 | The code of rule V-12 is L-A8's, with a test method per feature; L-D1 runs after Stage B and leaves out a seed term that no text holds; one list of test methods; which members the glossary file requires | `GLOSSARY.md` §1; §7.2, §7.3 (L-A8, L-D1); `TESTS.md` §4.1, §7 |
| Q-L-D1-9, Q-L-D1-10, Q-L-D1-11, Q-L-D1-12 | The eleven registry entries written out in full, with their typography data, layout twins, samples and file names; one rule for letters with a diacritic as access keys (only when no other letter is free), made equal in the style guides; L-D1 writes the twins, and depends on L-C9 for the key-name tables | `CATALOG_FORMAT.md` §7.1, §7.5; `TRANSLATION_GUIDE.md` §5; `UI_AND_PLATFORMS.md` §3.1 |
| Q-L-D1-13, Q-L-D1-14, Q-L-D1-15 | What a style-guide file holds, and a file of its own for the rules of every language; the cells with references that would be dead after the copy; a test for the files | `TRANSLATION_GUIDE.md` §5; `TESTS.md` §7 |
| Q-L-D2-1, Q-L-D2-12, Q-L-D6-15 | One rule for cutting batches, with the exact export of each step; the model's name, the folder of the files and one agent per step; an export filter by state and an import rule for an entry whose English changed, which also serve a late English change | `TRANSLATION_GUIDE.md` §7.1; `CONVERSION_RULES.md` §8.6; §7.5.2 |
| Q-L-D2-2, Q-L-D2-3 | The second-pass file's seven columns and the two verbs that make it; what each agent gets and returns, who compares, three attempts, and what a lasting failure means | `TRANSLATION_GUIDE.md` §7.5; `CONVERSION_RULES.md` §8.2 |
| Q-L-D2-4, Q-L-D2-5, Q-X-2 | The completeness tests are written by L-A8 and bind from L-D6 on; one assertion per method; all but one are release-gate tests over the languages enabled in the file, because other work adds English messages every day; a maintainer brings the languages up to date before each text freeze | `TESTS.md` §7; `TRANSLATION_GUIDE.md` §9.5; §7.5.2 |
| Q-L-D2-6, Q-L-D2-7, Q-X-3, Q-X-4 | What a Stage D merge request may hold; a message that cannot be drafted stays English and is listed, and the package stops only at one in a hundred; which merge requests run the whole matrix and a whole-solution run; one receipt per package, extended by each merge request | §7.1, §7.3 (Stage D), §7.4 |
| Q-L-D2-8, Q-L-D2-9, Q-L-D2-10, Q-L-D2-11 | The seed texts are imported as drafts before the first export; the consistency list is an option of `stats`, and no gate; a drafting result can carry a width exception with its reason; the receipt's token number is the harness's, or "not measured" | `TRANSLATION_GUIDE.md` §7.3, §7.4, §7.6, §7.7; `CATALOG_FORMAT.md` §5.5 |
| Q-L-D3-1, Q-L-D3-2, Q-L-D3-3 | A layout finding of one language is recorded, fixed by a layout change elsewhere, and keeps the language from being enabled; the two runs and the exit of each drafting package; part IDs and component groups | §7.3 (L-D2, L-D3) |
| Q-L-D3-4, Q-L-D6-6 | Two lists name what is English only by design, a marker in the assembly lets `payload` tell design from mistake, and such a component has no translation files | `CONVERSION_RULES.md` §8.2, §8.6; §7.5.5; `TESTS.md` §7 |
| Q-L-D3-5 | A conflicted translation file is not merged by hand: the file of the main branch is taken, and the branch's results are imported again | `TRANSLATION_GUIDE.md` §7.4 |
| Q-L-D4-1, Q-L-D4-2, Q-L-D4-3 | A sample of 300 per tier, each a committed file in which the reviewer writes a verdict per message; what counts as a change of meaning; the seed, no second sampling of a Reviewed language, and a mixed sample that matches the check it serves | `CONVERSION_RULES.md` §8.6; `TRANSLATION_GUIDE.md` §8.2, §8.5 |
| Q-L-D4-4, Q-L-D4-5, Q-L-D4-11, Q-L-D4-12 | One spelling of the option, and the ledger commit goes into the reviewer's merge request before it is merged; the verb refuses an entry that would have an error as Reviewed; review notes are listed and answered; how a reviewer's work arrives, and what a handle is | `CATALOG_FORMAT.md` §6.4; `TRANSLATION_GUIDE.md` §8.3 to §8.5, §9.3 |
| Q-L-D4-6 | The state rules of a Reviewed language are a release check, a warning on every other day, so that nobody's change of an English text stops the build | `CATALOG_FORMAT.md` §8 |
| Q-L-D4-7, Q-L-D4-8, Q-L-D6-14 | Admission per kind of platform file is a registry field that a person sets after the kind's gate; the gate of each kind; which gates a language's state reads | `CATALOG_FORMAT.md` §7.1; decision D-L41; §7.5.3 |
| Q-L-D4-9, Q-L-D4-10, Q-L-D4-13 | One list of the conditions of "Reviewed", each with the output that proves it, and the Stage C packages it depends on; the review's merge request runs the whole matrix | §7.2, §7.3 (L-D4), §7.4 |
| Q-L-D5-1 to Q-L-D5-6 | No template exists and none is added: the maintainer checks the sign-off lines [code]; one list of the copied sections, the document's outline and a rule for its references; native texts ship with their language, installer and system texts only when reviewed; the rule for the project's own commits; a test of the links, and the real dependency | `TRANSLATION_GUIDE.md` §4, §9.1 to §9.5; §7.3 (L-D5); `TESTS.md` §7 |
| Q-L-D6-1, Q-L-D6-12, Q-L-D6-13, Q-L-D6-18 | Already answered by the Stage C round (the row does not exist in an English-only build; the bundle's folders); the step after publication has its place; the two document changes have their package and text | §7.5.5, §7.5.6, §7.5.7 |
| Q-L-D6-2, Q-L-D6-3, Q-L-D6-5 | L-D6's runs are made on the head of its merge request, and the candidate's are the release process's; its list of runs is the release gate's; the five steps in order, with the branch for a language that fails after it was enabled | §7.3 (L-D6); `TESTS.md` §14 |
| Q-L-D6-4, Q-L-D6-16 | The layout criterion in terms of the runs that exist per language; the start check is a mode of the start-up script with a stated criterion | §7.5.3; `UI_AND_PLATFORMS.md` §2.1; §4.13; `TESTS.md` §7 |
| Q-L-D6-7, Q-L-D6-8, Q-L-D6-9, Q-L-D6-17 | Texts that name languages are written from the registry; the release notes' file, the option that prints their table, the sentence on Portuguese and every known limit as a sentence; each "Changed" sentence is written by the package that makes the change; the anchor of each document change [code] | §7.1, §7.5.4, §7.5.7 |
| Q-L-D6-10, Q-L-D6-11 | The rollback exercise as two builds with their commands and assertions; the sizes are checked on one named product by two commands that print a verdict | §7.5.5, §7.5.6 |
| Q-X-1, Q-X-6 | The Stage C packages that each Stage D package waits for; a change on a release branch is the release owner's, and no package works there | §1.2, §7.2, §7.5.2 |
| Q-L-W1-1 to Q-L-W1-5, Q-L-W2-1, Q-L-W2-2, Q-L-W3-1 to Q-L-W3-3, Q-L-W4-1 to Q-L-W4-3, Q-X-5 | Not resolved as specifications. Stage W keeps its scope and order and gets six rules (only a Reviewed language; the language in an address; a translated document names its source and is checked for staleness; the same glossary and review; English binds; the owner publishes). Its packages are Blocked: they wait for a Reviewed language, for the owner's scheduling, and for a planning step of their own, because the website builder writes much of its English in code and no inventory of it was made [code] | §7.6, §9.5; decision D-L67 |

**Second round.** The dry run was repeated once for each stage, by a new reader with the same instructions,
on a copy of the plan frozen at the time it started. No third round followed. Where a question showed a
contradiction or a wrong statement, the plan's text was corrected; every question, corrected or not, has its
row with the plan's answer in §9.2.2. "Corrected" counts the rows whose answer is now in the plan's text;
"default only" counts those whose answer stands in §9.2.2 alone.

| Stage | Questions | Decisions | Contradictions | Lookups | Test gaps | Corrected in the text | Default only |
|---|---:|---:|---:|---:|---:|---:|---:|
| Stage A | 110 | 51 | 33 | 9 | 17 | 14 | 96 |
| Stage B | 100 | 33 | 44 | 6 | 17 | 58 | 42 |
| Stage C | 94 | 37 | 23 | 12 | 22 | 16 | 78 |
| Stage D and Stage W | 66 | 16 | 36 | 3 | 11 | 15 | 51 |

**Stage B, second round.** The reader worked on a copy frozen before the first round's answers for Stages C
and D were written in, so one of its questions was already answered when it arrived (Q-L-B7-3). What the
round changed beyond wording:

- **The accessor's visibility.** The reader asked for the evidence behind "AXAML reads an internal accessor
  with `{x:Static}`". There was none. A build probe showed that the XAML compiler refuses an internal member
  and accepts a public member of an internal class; the generated members are now public in their internal
  class (EX16, §4.2). As first written, package L-B11 would have failed at its first AXAML text.
- **The checklist's order.** The analyzer ran before the build whose response file it reads, so its zero
  would have been empty. The build now comes first.
- **English output that would have changed unnoticed.** The Disk usage report does not quote its paths, so the
  style `quoted` was wrong for it; the elevated helper would have switched isolation on in Stage B; the two
  new report lines ("Language: …", "Recorded in English on …") would have appeared in English. All three are
  corrected: the report keeps its own escaping, the helper's isolation arrives with the desktop's in L-C7, and
  neither line exists when the text is English.
- **Typed replacements without a name.** Twelve rows of `CONVERSION_RULES.md` §5.1 named no type or member.
  The code sites were read and each row now names them; a reason on an exception has one carrier.
- **Counts.** The part counts are 1,096 texts lower than the inventory's totals. The inventory's data show why:
  the parts count top-level units and leave out nested ones.

**Stage A, second round.** The reader worked on a copy frozen before the second-round answers for Stage B.
What the round changed beyond wording:

- **Tables that could not be written as specified.** The generated slot layout, descriptors and shape hash
  were to be UTF-8 string literals, which cannot hold their bytes. They are byte arrays behind
  `ReadOnlySpan<byte>` properties now (§4.4).
- **A number style whose test rows contradicted its pattern.** `decimal1` does not group digits; the rows of
  `FORMATTING.md` §2.2 showed a grouped number. The rows are corrected.
- **English output that would have changed unnoticed.** The formatter was to write a no-break space into every
  size and percentage, in English too, which no rule of `CONVERSION_RULES.md` §6 listed. English keeps its
  ordinary space.
- **A check that would have failed on its first run.** The ratchet's first record was to hold zero exemptions,
  while Stage A's own runtime files carry markers. The record now holds the counts as found.
- **Missing options and members.** `compile` could not be told the catalog class and the messages folder of
  the two projects that need them; a generated selector could not report a member that its message does not
  list. Both have their option and member now.
- **Facts read from the code**, which the reader asked for: where `DisplayNameEscaping` lives, that
  `KeyChord.cs` is self-contained, that the native bootstrap forwards its whole command line, and that the
  second screenshot tool does not see the application's internals (package L-A4 adds the entry).

**Stage C, second round.** The reader had the second-round answers for Stage B in its copy. What the round
changed beyond wording:

- **Two English changes that no rule listed.** Shortening a long value inside a sentence, and the isolates
  around a right-to-left value once the desktop switches them on, change English strings. Both are rules of
  `CONVERSION_RULES.md` §6 now (E-15, E-16), so the tests they touch are listed changes and no stop condition.
- **Dependencies.** Five packages changed files of packages that §7.2 did not name as their dependencies, and
  the next-language proof depended on Stage A alone although its proof set needs converted messages. §7.2 is
  corrected, and the proof's tooling commit has a merge request.
- **One rule for alignment.** Two places gave two replacements for the physical alignment values; the rule now
  says which applies where.
- **Facts read from the code**: only the product's own application builder sets font options today; the
  terminal's reordering takes no base direction yet (package L-C8 adds the overload); the CI steps install the
  AppStream validator but not the desktop-entry validator (package L-C11 adds it); the policy template lies in
  the source folder, not under `eng/linux/`.
- **Not verified, and said so**: whether a window without the primary slot can be restarted with its layout
  (the plan no longer relies on it), whether the refusal message box has an injectable native call, and what
  the status row shows for an empty selection.

**Stage D and Stage W, second round.** The reader had the second-round answers for Stages A, B and C in its
copy. What the round changed beyond wording:

- **A release rule that could never pass.** A Reviewed language may keep its tier B and C messages as Drafts,
  because those tiers are accepted by sample; the release rule allowed only twenty Drafts. The rule now limits
  the messages whose English changed after their review, as the decision behind it says.
- **A language in the installer that the program does not contain.** A Reviewed and admitted language entered
  installers and system files whether or not it was enabled. The tool now requires that it is enabled.
- **No step brought the drafts up to date before the languages were enabled**, although English texts keep
  changing between a language's drafting and the release. The release package starts with that upkeep.
- **A component that nobody drafted.** One library component was in no drafting group.
- **A package that cannot run by default.** With no reviewer, which is the plan's default, the review package
  cannot start, and the definition of done required it. It is no condition of the first localized release
  now; a language without a reviewer ships as Preview.
- **Stage W's rules** contradicted each other in four places (a draft among published documents, legal texts,
  the source line of a man page, the gate for the store listing); they are made consistent. The stage's
  packages stay Blocked.
