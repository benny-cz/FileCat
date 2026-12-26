# FileCat localization: test catalog

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. Every test of the localization work is here
with its project, class, methods, inputs and assertions, the platforms it runs on, the work package that adds it and
what it costs in CI. Checks that need a person, a screen reader, elevation or a machine the planning session could
not use are **gates** (§12): each has a default that the implementation applies until the gate has run.

A test that exists is not evidence. The ledger (`docs/validation/localization/IMPLEMENTATION_STATUS.md`) records a
test as Passed only with the run that passed.

## 1. Conventions

**Projects.**

| Project | Holds |
|---|---|
| `tests/FileCat.Localization.Tests` (new) | The tool, the runtime in `FileCat.Core.Localization`, the formatting engine, catalog checks. Namespace `FileCat.Localization.Tests`. Runs in the CI job `localization` (Linux) and, like the next two projects, in the jobs of main plan §4.14 on Windows, Linux and macOS |
| `tests/FileCat.Core.Tests` | Core behavior that changes with the conversion (typed values, stored records, command texts) |
| `tests/FileCat.App.Tests` | Desktop behavior, headless. Its headless platform draws nothing and gives text no real width: its tests assert structure (flow direction, order, focus, names, values) |
| `tests/FileCat.Rendering.Tests` | Every test that measures text or reads pixels: drawn with Skia. It runs in the jobs that run the small test projects on each system (main plan §4.14) |
| `tests/FileCat.Terminal.Tests` | Terminal behavior, through the frame writer. In no CI job at the baseline; package L-A2 adds it |
| `tests/FileCat.Application.Tests` | The archive application services (typed problems). In no CI job at the baseline; package L-A2 adds it |
| `tests/FileCat.Platform.Windows.Tests` | The Windows library and the elevated helper's managed code |
| `tests/FileCat.Screenshots` (a tool) | Pictures, drawn with Skia, and the layout report of the main window, every menu and every command that opens something inside the process (its `sweep` mode, package L-A9). `eng/Screenshots` is a second tool, for pictures of the main window with icons and themes |

**Names and CI partitions.** The App test jobs split the suite by eight words in a test's full name (`Find`,
`Compare`, `Edit`, `Archive`, `Analysis`, `QuickView`, `Icon`, `Metadata`: `eng/validation/Get-AppCiShardFilter.ps1`);
the macOS Core job leaves out names that contain `SevenZip`, `Rar`, `ArchivePassword` or `Cab`, without regard to
case. Every class name below is chosen so that the App classes fall into the remainder partition and the Core
classes run on macOS: none contains one of those words, also not inside another word (no "Library", "Arbitrary",
"Vocabulary"). A new test class of this work follows the same rule. The App and Core partitions do not change.
What changes is that three test projects join CI in package L-A2: the terminal and the application test projects,
which no job ran before, and the new localization test project (main plan §4.14 names the jobs and scripts).

**Kinds of check.**

| Kind | Meaning | Runs |
|---|---|---|
| U | Unit test, no window | Localization unit tests in the `localization` job. Other projects run in their whole-matrix lanes. |
| H | Headless UI test (Avalonia's headless platform, or the terminal frame writer) | Project's whole-matrix lane unless its package explicitly runs it locally. |
| R | Release-gate run: heavier, per language or per size | Before a release, on Windows, Linux and macOS (§14) |
| N | Native check on a real desktop, terminal or installer | A gate (§12) |
| M | A person looks or listens | A gate (§12) |

**Platforms.** W, L, M for Windows, Linux, macOS; "all" where the test is independent of the system.

**Rules for the tests themselves.**

- A test never depends on the machine's language, regional format, fonts or keyboard layout. It sets what it needs
  (`Loc.UseForTest("de", regional: RegionalFormat.ForTest("de-DE"))`, an injected environment) and restores it.
- A test that needs a facility a machine lacks fails with a message that says what to install or where to run it. It
  does not skip silently; a skip is recorded in the ledger as Not applicable for that platform, with the reason.
- UI tests follow the repository's rules for headless tests (a frame after a new items source before reading rows,
  no blank line in a wrapped text block, time limits on their own thread).

**How the tests reach the tool, and where fixtures come from** (`tests/FileCat.Localization.Tests`).

- The project references `FileCat.Core` and, with `Aliases="tool"`, the tool's project (the tool grants it
  `InternalsVisibleTo`). A test of the tool starts with `extern alias tool;` and calls the tool's classes in
  the test process: `tool::FileCat.Localization.Tool.ToolMain.Run(string[] args, TextWriter output, TextWriter
  error)` returns the exit code of a verb. The alias keeps the types that the tool compiles from Core's sources
  apart from Core's own. Only `Build_time_verbs_load_no_compiler_assembly` starts the tool as a process.
- Fixtures are files under `Fixtures/`: source catalogs, PO files, a fixture `languages.json` and `keynames.json`.
  `FixtureCatalogs` (in `Support/`) runs the tool's compiler on them in the test process and hands the bytes to
  the runtime's test seams (main plan §4.4): `MessageTable.ForTest` for a table over catalogs in memory, also
  damaged ones; `LanguageRegistry.Parse` for the languages of a fixture registry; the internal
  `Loc.UseForTest(UiLanguage, …)` to render in one of them; `Loc.AddCatalogsForTest` so that a stored reference
  resolves. No fixture assembly is built.
- The other test projects have no reference to the tool. `tests/Shared/FixtureCatalogs.cs` gives them the first-wave
  languages and a few menu texts in German, Russian and Chinese from the compiled files in `tests/Shared/Catalogs`
  (row Q-X-3). `SharedFixtureTests` holds the source and fails when a file is out of date;
  `eng/localization/Update-TestFixtures.ps1` writes the files again.
- The fixture registry holds `en` and the eleven first-wave languages with their real registry data, and the
  fixture catalogs hold the areas `Units` and `Lists` with the seed texts of `FORMATTING.md` for each of them.
  The per-language rows of §3.2 run on these from package L-A3 on, long before a product catalog has the
  language. They are test data and stay as they are when a real translation later words a unit differently;
  `CatalogCompletenessTests` (§7) is what checks the real catalogs.
- The child program of the process tests is `tests/FileCat.Localization.Probe` (package L-A4): a console
  program that takes the language prefix and calls `Loc.Start(argumentLanguage, <the kind given with --kind>, CoreCatalog.Table)`, then
  `Loc.OpenProfile(<the folder given with --settings>)` when that option is present or `Loc.Freeze()` when
  `--freeze` is, and prints one JSON object: the decision's members (`language`, `source`, `previewOffer`,
  `matchedSystemTag`, `suppressed`, `disabledChoice`), `currentUICulture`, `currentCulture`,
  `defaultThreadCurrentUICulture`, on Windows the process's preferred UI languages, `pendingDiagnostics`, and
  `cachedAfterFreeze` (whether two renderings of one text are the same instance). With the mode `console
  <language>` in place of those options (package L-C10) it calls `Loc.Start` with `--ui-language <language>`
  and writes one fixed message of `FileCat.Core` through `ConsoleText.WriteLine` to standard output, and
  nothing else. A program that is started without a window has a console all the same on Windows, with its code
  page: with `detached` as one more argument the probe leaves it first, and with a number it sets this code page.
  It is not a test host. The
  test project references it as the existing test projects reference `tests/FileCat.WorkerProbe`
  (`ReferenceOutputAssembly="false"`), finds its assembly in its own output folder with a copy of
  `ProjectOutput.Resolve` [code: `tests/FileCat.Core.Tests/ProjectOutput.cs`], and starts it the way those
  tests start the worker probe.
- `tests/TestHost.cs` reaches every test project through `tests/Directory.Build.targets`, a new file (the folder
  has none at the baseline [code]). MSBuild imports only the nearest file of that name, so its first line imports
  the repository's own: `<Import Project="$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets',
  '$(MSBuildThisFileDirectory)../'))" />`. After it comes a `Compile` item with
  the condition `'$(IsTestProject)' == 'true'`. The project files of the test projects set that property [code],
  and the new one sets it too: `FileCat.App.Tests`, `FileCat.Application.Tests`, `FileCat.Core.Tests`,
  `FileCat.Localization.Tests`, `FileCat.Platform.Windows.Tests`, `FileCat.Remote.Tests`,
  `FileCat.Rendering.Tests` and `FileCat.Terminal.Tests`; the tools and harnesses beside them do not. Each of
  the eight reaches
  `FileCat.Core` directly or through the projects it references, so `Loc` is visible in all of them;
  `TestHostTests.Every_test_assembly_sets_the_flag`, one method linked into each project with the file, fails
  when the flag is not set. `tests/PinUiLanguage.cs` is added by the same file to every project under `tests/`.

**Baseline files.** A fixture that a package writes from the unconverted code (under a folder `Baseline/` or
`Fixtures/baseline/`) has one form: UTF-8 without a byte order mark, line feeds, no header line, columns
separated by one tab, lines in ordinal order of their first columns; inside a cell a tab is written `\t`, a
line break `\n` and a backslash `\\`; an absent text is an empty cell. Where a file has lines for the three
systems, the writer mode (`FILECAT_WRITE_BASELINE=1`) rewrites only the lines whose system column names the
system it runs on and leaves the others as they are. A fixture is edited by hand afterwards only for the
English changes that `CONVERSION_RULES.md` §6 lists, and the receipt names each edited line with its rule.

## 2. Infrastructure: how tests stay in English, and how they change language

- `tests/PinUiLanguage.cs` (L-A5) is compiled into every test project and into the screenshot and smoke tools. Its module initializer sets `FILECAT_UI_LANGUAGE=en` in the process, so that a process the test or the tool starts
  chooses English, whatever the machine's language list says. It also sets `CultureInfo.DefaultThreadCurrentCulture`
  and `CultureInfo.CurrentCulture` to `en-US` when invariant globalization is off. Invariant harnesses
  such as `FileCat.WorkerProbe` only set the environment variable. A test host formats numbers and dates alike on every
  machine once rule E-09 lets them follow the regional format; a test of another format passes it to
  `Loc.UseForTest`. A tool's own `--ui-language` argument still decides
  for the tool itself.
- `tests/TestHost.cs` (L-A4) is compiled into every test project and into no tool. Its module initializer sets
  `Loc.TestHost`. In a test host `Loc.Start`, `OpenProfile` and `Freeze` apply nothing, never freeze and never
  throw (main plan §4.4): the existing tests that call entry points in-process, some with worker arguments and in parallel, leave
  `Loc` as it was. The test process is English, the value before `Start`.
- A test that asserts what `Start` does to a process (cultures, the Windows preferred languages, freezing, the
  log lines) runs it in a child process that is not a test host.
- The workflows set `FILECAT_UI_LANGUAGE: en` as well (L-A5), for the scripts and harnesses that start a published
  FileCat and are not .NET test hosts; a harness that needs another language passes `--ui-language`.
- A test changes language with `using var _ = Loc.UseForTest("qps-ploc");`. The override is per asynchronous flow,
  so parallel tests do not disturb each other. Its optional arguments switch isolation and the key-name use for
  that flow. The two process defaults that an entry point would set are set per test project, for the front end
  it tests: `tests/FileCat.Terminal.Tests` sets the terminal key names, `tests/FileCat.App.Tests` sets isolation
  from package L-C7 on (main plan §4.4).
- Test builds contain the three pseudo-languages: `FileCatTestLanguages` is `false` by default, the short form
  `BUILD` passes `true`, and the CI workflows set it in their environment (main plan §4.14). A test that needs
  one and finds none fails with "build with -p:FileCatTestLanguages=true".
- `CatalogForTests` (L-A8, `tests/Shared/CatalogForTests.cs`, linked into the test projects that use it). Locate the
  root by walking up to `FileCat.slnx` from the assembly location. Read `lang/languages.json`, managed catalogs at
  `src/*/Messages/*.messages.json` and nonmanaged catalogs at `eng/localization/messages/*/*.messages.json`.
  Order by component, area filename and catalog order. The members are `string English(string messageId)`; `IReadOnlyList<MessageInfo> ByRef(string reference)` (every message
  that carries the `ref`, in catalog order) and `string EnglishByRef(string reference)` (their English texts
  joined with one space; of a plural message the `other` text, of a selector message the first member's);
  `IEnumerable<MessageInfo> All(string component)`; `IEnumerable<UiLanguage> Shipped`; and
  `LocalizedText Sample(MessageInfo message, string variantKey, int step, long? count = null)`, the message with one fixed typed
  argument per placeholder, chosen by its type: a `name` "report-2026.txt", a `path` of three segments ending
  in that name, a `text` "sample", a `code` "0x80070005", the supplied `count` or 3 for the plural argument, and 3 for other `count`, `number` and `ordinal` placeholders, 50 for
  `percent`, 1,536 bytes for `size` and `rate`, 90 seconds for `duration` and `timeLeft`, the last second of
  2026 in local time for the date types, Escape for a `key` without a fixed chord, `file.copy` for a `command`,
  and the value text "sample" for a `msg`. (The longest samples of `FORMATTING.md` §12 are the tool's, for its
  length rules; these are for tests that need any valid rendering.) `MessageInfo` is a record of the catalog's facts:
  `Id`, `Component`, `Area`, `Name`, `Role`, `Ref`, `VariantKeys`, `Steps`, `Placeholders` (name and type),
  `Safety`, `Max`, `Cells`.
  As built by package L-A8: the record also has `Plural`, the name of the plural argument, and `Texts`, the English
  texts by variant key. `Find(id)` gives one message, `English` takes an ID with a variant key too, and
  `Read(root)` reads another repository than this one. `Sample` counts steps from 1, its path is
  `/home/reports/report-2026.txt`, and it refuses a message of `FileCat.Native`, `FileCat.Setup` or
  `FileCat.System`, which have no accessors to render it with. `CatalogForTestsTests` compares the reader with
  the tool's own over the product and over the fixture.
- Existing assertions on English text are unchanged (`CONVERSION_RULES.md` §8.5).

| Class (project) | Methods | Input | Assertion | Kind | Package |
|---|---|---|---|---|---|
| `PinnedLanguageTests` (Localization) | `Variable_is_set_for_the_process`; `Child_process_is_English` | The test process; a child `dotnet` process that is not a test host and prints the decision of `Loc.Start` | `en`, also with `LANG=de_DE.UTF-8` and `LANGUAGE=de` set for the child; its source is `Environment` in an ordinary child and `English` in an elevated or root one, which reads neither the variable nor the system list (some CI jobs run tests elevated or as root) | U, all | L-A5 |
| `TestLanguageTests` (Localization) | `Pseudo_languages_are_registered_in_a_test_build` (fails with "build with -p:FileCatTestLanguages=true" when they are missing); `Fixture_message_renders_in_each`; `Release_form_has_no_test_language` | The registry; a fixture catalog; the `FileCat.Core.dll` of the release form in the folder named by `FILECAT_RELEASE_FORM`, which the job `localization` builds (when the variable is not set, the method is skipped with the build command as its reason, so that a local run of `L10N-TESTS` passes; the job sets the variable and checks that it is set before it runs the tests) | The three pseudo-languages are among the languages of state `Test` (the test asks for these three, not for a count, so that a proof branch with a fourth passes); bracketed text; the registry resource of that assembly lists no language of state `Test` | U, all | L-A8 |

## 3. Runtime and formatting engine

All in `tests/FileCat.Localization.Tests`, kind U, all platforms unless noted.

### 3.1 Catalogs and lookup (L-A2)

| Class | Method | Input | Assertion |
|---|---|---|---|
| `CatalogReaderTests` | `Reads_a_compiled_catalog`; `Header_says_what_the_language_is` | A catalog compiled from a fixture with plain, plural, selector and `fit` messages | Every slot's text and state as compiled; the flags of the header |
| | `Rejects_wrong_magic`, `Rejects_unknown_version`, `Rejects_foreign_shape_hash`, `Rejects_count_mismatch`, `Rejects_descending_offsets`, `Rejects_offset_past_end`, `Rejects_truncated_file`, `Rejects_a_language_with_another_number_of_plural_categories` | The valid catalog with one field changed | `TryOpen` returns false with a reason; no exception |
| | `Never_throws_on_random_bytes` | 10,000 random and mutated buffers (fixed seed) | No exception |
| `RegistryReaderTests` | `Reads_every_field`; `Reads_the_key_names`; `Rejects_wrong_magic_version_length_count_or_offset` (theory); `Rejects_more_than_64_languages_or_64_KiB`; `Rejects_an_ID_outside_the_pattern`; `Rejects_a_registry_without_the_source_language`; `Damaged_registry_is_English_alone_with_one_diagnostic_line`; `Never_throws_on_random_bytes` | The registry compiled from a fixture list, with one field changed | The fields; `en` alone; no exception |
| `MessageTableTests` | `Opens_catalogs_on_first_use`; `Returns_the_same_instance_for_a_cached_text`; `Race_stores_equal_values` | A table made with `MessageTable.ForTest` over fixture catalogs; 16 threads | No stream opened before the first lookup; reference equality; equal strings |
| `LocFallbackTests` | `Missing_language_catalog_gives_English`; `Rejected_catalog_gives_English_and_one_log_line`; `Missing_English_catalog_gives_the_fixed_text`; `Missing_slot_state_gives_English_text`; `Message_marked_english_follows_the_English_rule`; `Missing_variant_takes_the_first_text_and_is_reported_once` (a build without DEBUG, whose assertion would stop it); `No_result_is_a_message_ID` | Tables made with `MessageTable.ForTest` over fixture catalogs, one of them removed or damaged | The English text; exactly one diagnostic line per component, pending until a log exists and written then; the fixed text of main plan §4.4; no result matches the ID pattern |
| `PluralOperandsTests` | `Integer_operands`; `Fraction_operands_keep_trailing_zeros`; `Exponent_is_always_zero`; `Largest_and_smallest_values_do_not_overflow` | 0, 1, 2, 11, 21, 1,000,000; 1.0, 1.50, 0.5 with their visible digits | `n`, `i`, `v`, `w`, `f`, `t`, `e` as UTS #35 defines |
| `PluralRuleTests` | `Category_for_integers` (theory) | For `en`, `es`, `pt`, `de`, `fr`, `cs`, `pl`, `sk`, `uk`, `ru`, `zh`, `he`, `cy`, `ar`: every `@integer` sample of CLDR 49's `plurals.json` | The sample's category |
| | `Category_for_fractions` (theory) | Every `@decimal` sample of the same rule sets | The sample's category |
| | `All_six_categories_are_reached` | `cy` and `ar` with 0, 1, 2, 3, 6, 10 and 0, 1, 2, 3, 11, 100 | `Zero`, `One`, `Two`, `Few`, `Many`, `Other` |
| | `Plural_Forms_expression_agrees_with_the_rule` | Each shipped language, integers 0 to 1,000,100 | The index from the PO expression equals the rule's category index |
| | `Fraction_uses_Other_or_the_last_slot` | A message of the fixture language `ru`, formatted with operands of 1.5 | The `many` slot (the last one), no exception |
| | (how the samples are read) | A sample list is split at ", "; "…" is skipped; a sample in compact notation (with `c` or `e`) is skipped; a range `a~b` gives both ends and, for integers, every value between them when there are at most 20, else the two ends and the middle | |
| `CompilerTests` | `Output_is_deterministic`; `Slots_follow_the_formula` (a message with a selector, plural forms and width steps at once, in English and in a six-category language); `Index_is_equal_for_registries_with_other_plural_categories`; `Stale_accessor_file_fails`; `Placeholders_become_markers`; `Directives_become_isolates`; `Missing_entry_is_compiled_as_English_with_state_3`; `Slot_layout_holds_the_flags_sides_english_and_spoken_keys`; `Descriptor_table_follows_the_layout` (`CATALOG_FORMAT.md` §10.2); `Component_without_an_area_file_gets_an_empty_catalog_and_its_Catalog_class`; `V19_marker_beyond_the_arguments_fails`; `Flavor_decides_which_languages_have_a_catalog`; `Broken_catalog_writes_nothing`; `Project_can_take_one_area_and_name_its_Catalog_class`; `Wrong_options_are_a_usage_error` | Fixture catalogs and translation files | Equal bytes for equal input; the layout of `CATALOG_FORMAT.md` §10; exit code 1 with the instruction to run `generate` |
| `ToolLinkedSourcesTests` | `Tool_references_no_project_under_src`; `Linked_files_compile_alone`; `Build_time_verbs_load_no_compiler_assembly` (a child process runs `compile` on a fixture and prints its loaded assemblies) | The tool's project file; a compilation of the linked Core files with the base class library only; the tool run as a process | No `ProjectReference` into `src/`; no error; no assembly whose name starts with `Microsoft.CodeAnalysis` |
| `GeneratorTests` | `Property_for_a_message_without_placeholders`; `Method_parameters_follow_args`; `Fixed_key_and_command_are_not_parameters`; `Text_accessor_for_error_notification_and_deferred`; `Every_terminal_message_is_deferred`; `Fit_accessor_returns_a_list_of_LocalizedText`; `Index_holds_a_descriptor_for_every_deferred_message`; `Selector_maps_enum_to_variant`; `Summary_holds_the_English_text`; `Options_are_written_into_the_factory_call`; `Selector_entry_is_passed_as_None`; `Area_without_messages_gives_an_empty_class`; `Check_mode_fails_on_stale_output`; `Check_ignores_CR_at_line_ends`; `Output_is_deterministic`; `Message_of_each_kind_gives_the_file_of_the_plan`; `Reserved_word_is_escaped`; `Broken_catalog_writes_no_file`; `Linked_file_that_uses_another_area_is_refused` (a fixture project with one area that links two files and leaves one out) | Fixture source catalogs, among them the catalog of the example in main plan §4.2 | The generated source text, compared with expected files (for that catalog: the file shown in main plan §4.2); exit code 1 for stale output |
| `CatalogCommandIdsTests` | `Every_command_placeholder_names_a_registered_command` | Every `*.messages.json` of the repository; `CommandRegistry.CreateDefault()` | Each `id` of a `command` placeholder is a registered command (no such placeholder exists before Stage B, so the method passes on an empty set until then) |
| `ToolDataTests` | `Cldr_file_has_the_recorded_hash`; `Registration_list_rules` (theory: one fixture per rule of `CATALOG_FORMAT.md` §7); `Keynames_file_rules`; `Language_needs_its_key_name_table`; `Plural_forms_agree_with_the_rule` | `eng/localization/cldr/plurals.json`; fixture lists and tables | The SHA-256 of main plan §4.14; the finding of each rule |

#**L-A2 build qualification.** In an isolated copy of the package commit, declare `BuildProbe` in Core's
`Localization` area with role `label`, English `Catalog build probe`, no arguments and a fixture note. Run
`TOOL generate`, `BUILD` and the targeted `CatalogReaderTests.Build_probe_reads_the_embedded_English_accessor`
with `FILECAT_BUILD_PROBE=1` in that copy. The test reflects the generated internal getter in Core and compares
its result to the literal above. On the regular tree the build-probe test checks the empty area and resource.
Run `BUILD` twice and compare hashes of two clean Release assemblies. In the scratch copy remove the fixture
area and its generated accessor, rebuild and verify the getter is gone. Delete `MessageIndex.g.cs` leaving the
stamp in place and verify the next build restores it. From L-A8 repeat with a translated fixture PO removed and
switch `test`, `release`, `english`, `test` in one intermediate root. Assert resource membership and actual
rendered text for each build. Record the compile-target traces and the one-second unchanged-component budget.

For publish qualification run the host-tool reference through self-contained and framework-dependent
ReadyToRun for all five `RuntimeIdentifiers` with same-RID single-project restore and publish. Run the existing
producer for its normal OS/RID (`eng/publish.ps1` for the two Windows RIDs, `eng/package-linux.sh` for the two
Linux RIDs and `eng/package-macos.sh` for osx-arm64) with unsigned scratch payloads. The direct RID/form probe
covers combinations the producers do not ship. Save the tool's runtime-neutral output path, restore results,
resource names and proof that tool assemblies are absent from each publish output. An unavailable platform is
open qualification evidence for the package, with no claim of product-publish parity.

## 3.2 Formatting (L-A3)

The tables of `FORMATTING.md` are the data: each test class reads its rows from
`tests/FileCat.Localization.Tests/Data/formatting/*.tsv`, which package L-A3 writes from those tables, one row per
case (language, regional format, input, expected text).

| Class | Method | Rows from | Assertion |
|---|---|---|---|
| `FmtNumberTests` | `Counts_group_by_the_regional_format`; `Decimals_use_the_regional_mark`; `Hex_two_digit_and_ordinal_styles`; `Hebrew_and_Chinese_use_Western_digits` | `FORMATTING.md` §2 | Exact text, code point for code point |
| `ValueShorteningTests` | `Name_is_cut_at_whole_units` (a surrogate pair and an escape token at the cut); `Path_keeps_root_and_last_segment` (a drive, a share, `/`, and a last segment longer than what remains) | `FORMATTING.md` §9.1 | Exact text |
| `FmtPercentTests` | `Percent_sign_and_spacing_per_language`; `Space_before_the_sign_is_U_00A0_outside_English`; `English_keeps_the_ordinary_space` | §3 | Exact text, code point for code point |
| `FmtSizeTests` | `Compact_sizes_per_language`; `Exact_sizes_use_the_plural_of_byte`; `Binary_style_keeps_IEC_units`; `Unknown_and_negative_sizes`; `Boundaries` (1,023; 1,024; 999,999; 1,000,000; 2^63 − 1) | §4 | Exact text |
| `FmtRateTests` | `Rates_per_language` | §5 | Exact text |
| `FmtTimeTests` | `Durations_per_language`; `Time_left_ranges`; `A_few_seconds`; `Unit_plurals_follow_the_language` | §6 | Exact text |
| `FmtDateTests` | `Regional_styles_follow_the_regional_format_whatever_the_setting_is`; `Column_styles_follow_the_date_format_setting` (every row of the table of §7 with "Culture" and with two custom formats); `Custom_format_month_names_follow_the_UI_language`; `Month_beside_a_day_is_genitive_and_alone_is_nominative` (cs, pl, ru: "d. MMMM yyyy" and "MMMM yyyy"); `Hebrew_calendar_date_is_isolated`; `Out_of_range_date_gives_the_invariant_fallback` | §7 | Exact text |
| `FmtListTests` | `And_or_and_plain_lists_per_language`; `Two_items`; `Capped_list_ends_with_the_more_item_joined_like_a_last_item` (en "a, b, and 5 more"; ru without the comma); `Hebrew_and_takes_a_hyphen_before_a_digit_or_foreign_text_only` ("תיקיה אחת וקובץ אחד", "3 תיקיות ו-12 קבצים", "a.txt ו-b.txt"); `Items_are_isolated_in_a_right_to_left_language` | §8.3 | Exact text |
| `FmtJoinerTests` | `Sentences`; `Lines`; `Parts`; `Clauses`; `Gap`; `LabelValue`; `Bullets`; `Route`; `FirstSentence_per_language`; `FirstSentence_does_not_end_at_an_ordinal_a_single_letter_or_a_listed_abbreviation` ("1. svazek", "z. B.", "напр.") | §8.2, §8.4 | Exact text (Chinese joins sentences without a space; French puts a no-break space, U+00A0, before the colon of a label) |
| `RegionalFormatTests` | `Linux_precedence` (theory: every row of `FORMATTING.md` §1.2) | `RegionalFormat.Detect` with the row's variables and, as the current culture, the invariant culture for the last two rows and the culture of `LANG` otherwise | The number and date cultures of the row |
| | `Windows_and_macOS_use_the_current_culture` | `Detect` with `unix` false and a given current culture | Both cultures are that culture |
| `MessageFormatterTests` | `Substitutes_text_name_count_and_enum`, `Marker_is_the_entrys_position`, `Selector_picks_the_variant`, `Plural_slot_follows_the_count`, `Values_are_escaped` (all five from L-A2); `Every_placeholder_type_formats` (theory over the types of `CATALOG_FORMAT.md` §5.2); `Repeated_and_reordered_placeholders`; `Literal_braces`; `Unformattable_value_gives_the_fallback` (NaN, a date before year 1, a null string); `Never_throws` (random arguments, fixed seed); `Mutated_templates_never_throw` (10,000 text blocks with changed markers, fixed seed: a marker beyond the arguments and a lone U+E000 are written as nothing) | Fixture messages | Text; the fallbacks of `FORMATTING.md` §14; no exception |
| `HanSpacingTests` | `Space_only_where_Han_meets_Latin_or_a_digit_at_a_placeholder_edge` ("将在{duration}后重试" gives "将在 3 分钟后重试"; "已复制{size}" gives "已复制 512 字节" and "已复制 1.5 MB"; the Space key; a path); `No_space_in_a_language_without_the_field` | Fixture messages in a fixture language with `hanSpacing` | Exact text |
| `IsolationTests` | `Nothing_is_wrapped_while_isolation_is_off`; `English_forms_never_hold_an_isolate` (`ToEnglish`, the stored `en`, `Fault.English`, text inside `EnglishScope`); `LTR_language_wraps_only_values_with_a_strong_RTL_character`; `RTL_language_wraps_every_placeholder_by_type` (first strong for names, text and values with words; left to right for paths, codes and bare numbers); `Untrusted_value_is_escaped_before_it_is_isolated`; `A_value_cannot_close_the_isolate` (a name that holds U+2069); `Msg_values_are_not_wrapped`; `StripIsolates_removes_only_U2066_to_U2069`; `Segments_carry_no_control_character`; `Html_puts_each_value_into_an_element_and_holds_no_isolate` (from L-B6: `TextSegments.ToHtml`) | The table of `FORMATTING.md` §9.3, on fixture languages of both directions | The exact code points; the escaped form `\u2069` for a hostile name |
| `LocalizedTextTests` | `Renders_in_the_UI_language`; `ToEnglish_uses_invariant_formats`; `Implicit_conversion_equals_ToString`; `Null_converts_to_null`; `Equal_message_variant_and_arguments_are_equal_with_equal_hashes`; `Foreign_texts_are_equal_by_text`; `Records_with_a_LocalizedText_member_compare_by_value`; `ToSegments_keeps_key_segments_with_their_chords`; `Defer_names_the_width_step`; `Foreign_text_is_escaped_and_never_translated`; `Value_text_renders_like_a_placeholder_of_its_type`; `Rendered_text_is_inserted_as_it_is`; `Nested_msg_arguments_render_in_the_same_language` | Fixture messages in `en` and `qps-ploc` | Text |
| `StoredFormTests` | `Round_trip_of_every_argument_kind`; `Value_text_round_trip`; `Nested_forms`; `Resolution_rule_1_to_5` (five methods; the catalogs are added with `Loc.AddCatalogsForTest`); `Same_JSON_kind_with_incompatible_signature_uses_saved_fallback` (reordered strings, count to size, changed enum and missing signature); `Unknown_message_falls_back`; `Encoded_envelope_stays_within_16_KiB` (quotes, escapes and supplementary scalars); `Fourth_level_with_a_child_is_written_as_English_alone`; `Deeper_form_read_back_gives_the_english_argument`; `Malformed_JSON_never_throws`; `Untrusted_arguments_are_escaped_when_rendered` | The cases of main plan §4.12.1 | Text and JSON |
| `FaultTests` | `New_creates_the_type_with_the_rendered_message`; `New_with_inner`; `Attach_keeps_the_exception`; `Of_returns_the_attached_text`; `English_of_a_foreign_exception_is_its_message`; `EnglishDetails_has_the_layout_of_ToString_with_English_messages` (one inner exception; an `AggregateException` with two); `New_for_a_type_without_a_message_constructor_throws_MissingMethodException`; `Log_record_is_English_under_a_pseudo_language` | `IOException`, `InvalidOperationException`, a FileCat exception type without a `(string)` constructor | Type, message, `Data` entry, the log line |
| `EnglishScopeTests` | `Accessors_render_English_inside_the_scope`; `Fmt_uses_invariant_formats_inside`; `Scope_does_not_leak_to_parallel_flows`; `LocalizedText_cache_is_not_poisoned` | `qps-ploc` as the UI language | Text |
| `KeyNamesTests` | `Every_default_chord_has_a_name_in_every_table`; `No_two_keys_share_a_name`; `English_table_equals_KeyChord_DisplayNames` (from L-A3 until L-B1 removes the old names, then against a fixture written from them); `Modifier_order_and_joiner_per_language`; `macOS_uses_its_own_modifier_names`; `Spoken_name_falls_back_to_the_display_name`; `Chord_parses_the_invariant_form_and_throws_for_anything_else` | `lang/keynames.json`; the default key map | Completeness; uniqueness; the baseline's `KeyChord.DisplayNames` values |
| `AccessKeysTests` | `Strip_removes_the_marker`; `Strip_removes_a_parenthesized_Latin_letter`; `Doubled_underscore_is_literal`; `KeyOf_returns_the_marked_character`; `ForAvalonia_keeps_one_marker` | "_File", "文件(_F)", "A__B" | "File", "文件", "A_B", `F` |

`FmtPercentTests.Trusted_culture_controls_are_removed` uses `ar-SA` P0/P1 and `FmtDateTests` uses both an
Arabic date and an injected format with bidi marks. Assert that U+066A remains and that U+061C and the other
`Bidi_Control` characters are absent. Negative `he-IL` values retain U+002D and no U+200E.
`TerminalNumberTests` and `ConsoleTextTests` run the same fixtures through the frame and console paths and
assert both the absence of the controls and the absence of their visible escape spellings.

### 3.3 Language choice (L-A4, L-C1)

| Class | Method | Input | Assertion | Platforms |
|---|---|---|---|---|
| `LanguageMatcherTests` | `Table_rows` (theory: every row of main plan §5.2 that is a list of tags; its last four rows, which are settings of `LANGUAGE`, `LANG` and `LC_MESSAGES`, are rows of `SystemLanguagesTests.Linux_variables_to_the_matched_language`); `First_match_in_list_order_wins`; `Excluded_tags_do_not_match`; `Unknown_and_malformed_tags_are_ignored` | Tag lists | The catalog ID or none | all |
| `SystemLanguagesTests` | `Windows_registry_list_then_API_list`; `Linux_LANGUAGE_before_the_messages_locale`; `Linux_C_and_POSIX_give_an_empty_list`; `Posix_name_to_tag` (theory: `de_DE.UTF-8` gives `de-DE`, `sr_RS@latin` gives `sr-Latn-RS` (the script subtag stands after the language), `zh_CN.GB18030` gives `zh-CN`, `iw_IL` gives `iw-IL`, which the matcher reads as Hebrew); `Linux_variables_to_the_matched_language` (the four rows of main plan §5.2); `macOS_preferred_languages`; `Live_read_returns` | Injected readers; one live call | The ordered tags; no exception | all; live read on each |
| `LanguageChoiceFileTests` | `Missing_file_is_System`; `Oversized_file_is_ignored`; `Link_is_not_followed`; `Unparsable_file_is_ignored`; `Unknown_ID_is_returned_as_stored`; `Newer_schema_version_reads_as_read_only`; `Update_replaces_atomically_and_keeps_a_bak_file`; `Update_keeps_unknown_members_and_an_unknown_language_value`; `Update_refuses_a_newer_schema_version`; `Offers_are_recorded_per_front_end`; `Concurrent_edit_preserves_both_frontend_notices`; `Second_writer_rereads_schema_under_the_claim`; `Oversize_result_is_refused`; `Elevated_process_neither_reads_nor_writes` | Temporary private local folders; `ProcessAuthority.Assume(true)` for the elevated case | The default; the file's content | all (links: L, M; W where the test account may create one, else Not applicable) |
| `LanguageSelectionTests` | `Argument_beats_environment_beats_file_beats_system`; `Both_argument_forms_parse`; `Uses_only_the_entry_slot_and_preserves_every_other_argument` (prefix, context menu and helper suffix); `Malformed_language_option_has_the_entry_outcome` (empty, missing, next flag, adjacent duplicate and after `--`); `Unknown_stored_ID_decides_as_System`; `Disabled_stored_ID_gives_English_and_DisabledChoice`; `Disabled_language_is_refused_as_an_argument`; `Unknown_ID_is_ignored_and_reported`; `Test_language_is_selected_by_an_explicit_input_or_the_stored_choice_and_never_by_the_system_list`; `Worker_kind_reads_the_argument_only`; `Elevated_ignores_environment_file_and_system_list`; `Preview_first_match_stays_English_and_offers`; `Reviewed_first_match_is_used`; `Stored_Preview_choice_is_used`; `CanShow_false_gives_English_and_Suppressed`; `State_changes_between_releases` (theory: one case per cell of the table of main plan §4.7.5) | `LanguageSelection.Decide` with injected inputs and registries with fixture languages of each state | The decision record | all |
| `LocStartTests` | `Sets_UI_cultures_not_CurrentCulture`; `Programs_for_people_have_the_systems_numbers_and_dates` (the desktop and filecat-tui), `Worker_has_invariant_numbers_and_dates`; `Worker_under_invariant_globalization_does_not_throw` (the child runs with `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` and creates no culture); `Second_Start_returns_the_first_decision`; `Second_OpenProfile_throws`; `Test_host_flag_is_set` and `Test_host_applies_nothing_and_never_throws` (both in the test process: an entry point called there leaves `Loc` unfrozen and English); `Pending_diagnostics_reach_the_log_after_it_is_initialized`; `CurrentCulture_is_never_assigned`; `Rendering_is_cached_only_after_freeze`; `Helper_freezes_after_Start`; `Windows_preferred_UI_languages_only_for_a_chosen_or_matched_language`; `Worker_sets_the_Windows_preferred_languages_from_its_argument` (W) | The child program `tests/FileCat.Localization.Probe` (§1), one start per method, except where noted | The decision; the cultures; the log | all; the two Windows methods W |
| `ProcessCatalogsTests` (App.Tests, Terminal.Tests; Platform.Windows.Tests for the elevated helper) | `Lists_every_component` | The executable's `ProcessCatalogs.All`; reflection over its assembly and the `FileCat.*` assemblies it references | The list holds the `Table` of every `…Catalog` class found, and nothing else | all (the helper: W) |

## 4. The tool

All in `tests/FileCat.Localization.Tests`, kind U, all platforms.

### 4.1 Source catalogs and validation (L-A1, L-A8)

| Class | Methods | Assertion |
|---|---|---|
| `SourceSchemaTests` | `Reads_every_field`; `Rejects_unknown_field`; `Rejects_comments_and_trailing_commas`; `Area_and_name_patterns`; `Area_larger_than_1500_messages_is_reported`; `Empty_messages_object_is_valid`; `Schema_file_lists_every_field_role_and_type` (the schema file read as plain JSON against the tool's lists) | Parsed model or the finding |
| `ToolMainTests` | `Unknown_verb_is_usage_error_2`; `Version_prints_the_tool_and_format_versions`; `Root_is_the_nearest_parent_with_the_solution_file`; `Summary_line_counts_errors_and_warnings` | The dispatcher's exit code and output (package L-A1) |
| `ValidatorTests` | One method per rule and level, `V01_…` to `V20_…`, each with a passing and a failing fixture; in addition `V04_plural_placeholder_may_be_absent_only_for_a_single_integer_form` (German `one` passes, French and Russian `one` fail), `V07_every_forbidden_range`, `V09_measures_with_the_longest_sample`, `V10_duplicate_access_key_in_a_group`, `V11_arrow_against_the_direction_of_the_language`, `V11_space_beside_a_placeholder_with_hanSpacing`, `V11_bare_edge_sign_term_in_a_right_to_left_catalog`, `V14_latin_token_of_the_English_text_and_keywords_are_not_flagged`, `V18_letters_come_from_typedLetters`, `V09_width_exception_comment_allows_a_reviewed_row_over_59_cells`, `V12_do_not_translate_term_changed`, `V12_approved_form_missing_is_a_warning`, `V12_default_stem_is_computed_and_an_explicit_one_wins`, `V12_regular_English_endings_count_as_the_term`, `V12_longer_term_takes_the_occurrence`, `V12_enNot_phrase_does_not_count`, `V12_roles_limit_an_entry`, `V12_platform_entry_applies_to_its_variant_and_to_a_term_of_one_system`, `V12_short_form_only_in_hint_and_keyBar`, `V12_exception_comment_skips_the_term`, `V02_admit_kinds_and_posix_names`, `V02_language_folder_without_an_entry`, `V02_vendored_inno_file_must_exist`, `V13_unfuzzied_entry_without_ledger_line_compiles_as_Draft_and_is_a_note`, `V15_state_rules_are_a_warning_and_an_error_with_release`, `Reviewed_only_prints_the_findings_of_Reviewed_entries`, `Width_exceptions_option_writes_the_list`, `V17_closed_list_of_source_style_checks`, `V18_capital_typed_word_must_be_equal_in_every_language`, `V19_every_variant_formats`, `Finding_line_has_the_level_and_the_canonical_form`, `Compile_applies_errors_only`. Package L-A1 writes the methods of the source half and the registration list; package L-A8 the methods that need a translation file | The finding's rule ID, level, file and line |

### 4.2 Translation files (L-A8)

| Class | Methods | Assertion |
|---|---|---|
| `PoFileTests` | `Header_fields`; `Entry_with_context_comments_and_flags`; `Plural_entry`; `Fuzzy_and_previous_msgid`; `Obsolete_entry`; `Translator_comments_are_kept`; `Lines_are_never_wrapped_and_break_only_after_a_newline_escape`; `A_wrapped_file_is_normalized_by_sync`; `Round_trip_is_byte_identical`; `Escapes` (quote, backslash, line break) | Parsed model; bytes |
| `SyncTests` | `New_message_adds_an_empty_entry`; `Removed_message_becomes_obsolete`; `Changed_English_marks_fuzzy_and_keeps_the_previous_text`; `Changed_placeholders_empty_the_translation`; `Changed_source_contract_without_wording_change_marks_needs_review`; `Check_mode_fails_when_files_would_change`; `Sync_twice_changes_nothing`; `Returned_message_revives_its_obsolete_entry`; `Drop_obsolete_removes_every_obsolete_entry` | The files after `sync` |
| `ReviewLedgerTests` | `Record_writes_a_line_per_unfuzzied_entry`; `Record_takes_only_entries_changed_since_the_base`; `Line_has_the_seven_columns_in_order`; `Fingerprints_cover_the_source_contract_and_ordered_translation_forms`; `Hash_mismatch_demotes_to_Draft`; `Carry_requires_a_matching_base_and_unchanged_review_metadata`; `Record_refuses_an_entry_that_would_have_an_error_as_Reviewed_and_ends_with_code_1`; `Entry_without_fuzzy_and_without_a_line_is_judged_as_a_Draft` | Ledger lines; compiled states |
| `StatsTests` | `Every_role_has_a_tier`; `Counts_by_state_and_tier_with_a_line_for_safety`; `Sample_is_drawn_from_one_tier_and_is_the_same_for_the_same_seed`; `Sample_file_has_the_seed_line_and_four_columns`; `Samples_option_requires_exact_draw_and_current_approvals` (empty, truncated, duplicate, foreign and stale rows plus six versus seven meaning verdicts); `Promotion_needs_current_approval_for_changed_or_added_IDs`; `Release_counts_redrafted_changes_against_the_frozen_population` (20 versus 21); `Mixed_sample_takes_its_three_groups`; `Consistency_lists_equal_English_with_different_translations_and_terms_with_two_forms`; `Notes_lists_draft_and_review_notes`; `Release_table_lists_the_enabled_languages_with_state_and_reviewers`; `English_only_component_is_left_out` | The table; the sample and list files |
| `DraftTests` | `Export_writes_batches_in_catalog_order_with_the_terms_that_occur`; `Batch_closes_at_the_message_or_the_word_limit_and_splits_an_area_only_when_it_alone_is_over`; `Export_filters_by_safety_tier_state_and_ID_file`; `Default_states_are_missing_and_needs_review_and_never_Reviewed`; `Needs_review_entry_carries_its_text_and_previous_English`; `Guide_is_the_common_file_then_the_languages_file`; `Plural_entry_lists_the_language's_categories`; `Import_writes_drafts_with_the_machine_draft_comment`; `Import_writes_the_four_comments_from_the_result_members`; `Import_normalizes_typography`; `Import_skips_a_Reviewed_entry_one_a_person_changed_and_one_whose_English_changed`; `Import_turns_a_Needs_review_entry_into_a_Draft`; `Importing_twice_changes_nothing`; `Rejects_a_missing_or_mismatched_original`; `Imports_a_missing_entry_against_its_empty_prior`; `Rejects_source_metadata_drift_and_concurrent_PO_edits`; `Partial_seed_only_informs_the_complete_result` | The batch files; the PO files |
| `PseudoTests` | `Expansion_tiers` (each tier boundary); `Letter_maps_are_the_tables_of_the_format` (the three maps of `CATALOG_FORMAT.md` §11, letter by letter); `Lengthening_doubles_vowels_in_turn_and_stops_at_max_or_cells`; `Long_word_is_added_above_30_characters_in_wrapping_roles_only`; `Wide_variant_picks_characters_by_the_rule`; `Typed_words_proposed_names_and_keywords_follow_their_rules`; `Wide_variant_uses_full_width_punctuation`; `Mirrored_variant_uses_Hebrew_letters_and_keeps_digits`; `Mirrored_variant_turns_the_arrows`; `Placeholders_directives_and_markers_survive`; `Hint_rows_keep_their_item_count` | Generated text |
| `DocsTests` | `Rewrites_only_between_markers`; `Check_mode_fails_on_a_stale_table`; `Unknown_marker_is_an_error` | The document |
| `CabDocumentTableTests` (L-B4) | `Every_CAB_ID_has_at_least_one_message` (a documented text that the conversion split has several messages with the same `ref`); `Document_tables_are_current` | `docs/design/cab/UI_TEXT.md` against the catalogs |
| `PayloadTests` | `Reports_a_test_language`; `Reports_a_missing_catalog`; `Listed_English_only_assembly_with_its_marker_is_no_finding`; `Marker_without_a_list_entry_and_list_entry_without_a_marker_are_findings`; `English_only_option_wants_the_marker_everywhere`; `Reports_sizes_per_language_raw_and_deflated`; `Baseline_gives_the_difference_and_the_verdict_line` | A published fixture folder (two for the baseline) |
| `LanguageAddTests` | `Prints_the_entry_with_the_CLDR_plural_categories` (Italian, Welsh, Japanese); `Copies_the_plural_expression_of_a_language_with_the_same_rules_or_leaves_it_empty`; `Refuses_a_malformed_tag`; and in `ValidatorTests`: `V02_script_outside_the_supported_list_is_refused` | The printed entry; the finding |

### 4.3 Analyzer, rewriter, ratchet (L-A7)

| Class | Methods | Assertion |
|---|---|---|
| `AnalyzerTests` | `A01_…` to `A18_…`, one per rule, each with code that must and code that must not be reported; `P01_…` to `P19_…`, one per technical position; `Counts_a_letter_with_a_placeholder` (`$"{seconds:0} s"`); `Marker_kinds_are_counted`; `Exempting_attributes_are_counted`; `File_marker_covers_the_file`; `Marker_reason_needs_three_words`; `Value_is_followed_through_locals` (one method per rule that follows a value: A-02, A-05, A-07, A-08, A-09, A-14); `Value_is_not_followed_into_a_field_or_another_method`; `Scope_calls_are_allowed_only_in_the_listed_members` (A-06); `Fault_New_for_a_type_without_a_message_constructor_is_reported` (A-07); `Project_without_compiler_arguments_is_an_error`; `Non_CSharp_scanners` (one fixture per row of `CONVERSION_RULES.md` §9.5); `Equality_of_two_LocalizedText_values_is_allowed` (A-02); `Counts_come_from_the_compiler_arguments_file` (the same `csc.rsp` gives the same counts; a file of another configuration is refused) | Findings by rule, file and line |
| `LayoutSweepScriptTests` | `Unconverted_lists_a_literal_and_a_fitting_interpolation`; `Data_and_other_parts_are_not_listed`; `Texts_file_has_six_columns_with_escapes` | `Invoke-LayoutSweep.ps1 -Check Unconverted` over fixture files under `Fixtures/sweep/` (package L-A9; the test starts `pwsh`) |
| `RewriterTests` | `C01_…` to `C18_…`, one before-and-after fixture per conversion rule, written for the test under `Fixtures/rewrite/` (the examples of `CONVERSION_RULES.md` §3 show the rules; the fixtures are small files of their own, and their expected names follow the algorithm of §2.2 there); `C01a_const_default_value_and_static_field`; `C10_rewrapped_message_uses_ForPeople`; `Accepted_conversion_is_applied_again_after_the_file_is_replaced`; `Changed_statement_comes_back_as_a_proposal`; `Name_algorithm` (theory: the examples of §2.2 there and 40 further texts); `Name_collision_appends_words_then_numbers`; `Name_of_a_text_returning_member_is_the_member's_name`; `Name_longer_than_48_characters_is_cut`; `Accept_refuses_a_report_whose_source_changed`; `Record_takes_the_original_statement_from_the_base`; `Reuse_needs_equal_text_role_and_types`; `No_reuse_across_areas`; `Second_run_changes_nothing`; `Report_lists_changed_English_and_tests_that_hold_it`; `Key_token_rule` (theory: "Enter a name", "Press Enter", "Enter or F3", "Home folder", "Home/End") | The rewritten source, the catalog, the report |
| `RatchetTests` | `Finding_in_a_converted_glob_fails`; `Finding_elsewhere_is_printed_and_does_not_fail`; `Exemptions_above_the_record_fail`; `Update_records_counts_and_never_raises_exemptions`; `Other_configuration_is_refused`; `Converted_lists_merge_by_union`; `All_of_src_after_the_close_out` | Exit codes; the file |
| `InventoryTests` | `Counts_a_fixture_project`; `Text_flow_follows_a_text_producing_member`; `Plural_noun_report`; `Each_report_has_its_file_and_columns` (the seven reports of `CONVERSION_RULES.md` §8.6); `Sinks_report_applies_the_learning_rule` | The reports |
| `PartsTests` | `Every_product_file_belongs_to_exactly_one_part_and_gets_an_area`; `Part_IDs_are_the_listed_ones` | `eng/localization/parts.json` against the files under `src/` |

`RewriterTests` also asserts `Same_English_with_a_different_contract_gets_another_ID` (fixed keys, number
styles, mnemonic groups and safety metadata), `Merge_does_not_replay_on_shifted_duplicate`, and
`Changed_symbol_binding_returns_a_proposal`. The expected IDs and unchanged statements are fixture literals.
As built by package L-A7, the methods about names (`Name_algorithm`, the collision, the length, the verb `name`)
are in the class `MessageNameTests` and `Key_token_rule` in `KeyTokenTests`, because neither needs the fixture
product; `RenameTests` covers the verb `rename`. `C18_…` asserts that a text outside C# and AXAML is counted and
left to a person, since the rewriter does not write such files.

## 4.4 Generated platform files (L-B16, L-C11)

| Class | Methods | Assertion | Platforms |
|---|---|---|---|
| `NativeHeaderTests` (L-B16) | `Header_holds_every_language_and_message`; `Header_declares_the_interface_of_main_plan_4_10`; `Header_holds_the_direction_of_every_language`; `English_only_and_test_language_options_decide_the_languages`; `Windows_tables_are_UTF16_literals`; `Missing_translation_falls_back_to_English_at_generation`; `Substitution_function_handles_every_position`; `Select_language_reads_only_the_specified_argv_slot` (both forms, malformed, missing, unknown, and an opaque argument with spaces); `Select_language_for_Unix_needs_a_UTF8_LANG`; `Compiles_and_prints_two_languages` | The header text; a C program compiled with the system compiler prints each message in `en` and `qps-ploc` | all; the compile step where a C compiler exists (L, M; W with the pinned build tools), else it fails with the instruction |
| `SetupFilesTests` | L-B16: `English_custom_messages_equal_the_baseline_texts` (against `Fixtures/baseline/installer-texts.tsv`, which the package writes from the two scripts before it changes them: the script, the line and the text); `Scripts_set_the_four_Setup_lines` (`AppVerName` among them: the two script files are read); `Desktop_version_messages_are_language_prefixed_inside_the_Arch_block`; `Terminal_product_gets_no_desktop_messages`; `Output_goes_to_the_folder_given_and_nowhere_else`; `English_only_writes_English_alone`. L-C11: `Languages_section_lists_admitted_languages_only`; `Language_names_have_no_hyphen`; `InstallDelete_covers_baseline_current_and_retired_shortcut_names` (including a disabled old language and English rollback); `Uninstall_calls_use_the_generated_Text` (the real task dialog and message boxes from §7.4); `Language_without_the_kind_in_admit_or_with_an_unreviewed_component_is_left_out`; `Admit_option_overrides_both_and_writes_the_test_only_marker` | The generated `.iss` includes and `.isl` files. L-C11's methods run the tool on the fixture registry and fixture translation files, in which German and Hebrew are Reviewed for `FileCat.Setup` and `FileCat.System` and have every kind under `admit`, and Polish is Reviewed without `admit` | all |
| `SystemFilesTests` | L-B16: `English_files_equal_the_baseline` (the desktop entry's lines, the metainfo file and the policy file that `system` writes with `--english-only` equal, byte for byte, the files and lines of the baseline, of which the package keeps copies under `Fixtures/baseline/`, and the three fields of the English winget fragment equal those of the baseline's default manifest; no line differs in this package); `Template_text_equals_the_catalog`; `Templates_in_the_repository_are_not_written`; `Policy_keeps_each_message_in_one_text_node`; `Policy_messages_end_with_the_four_variables_in_every_language`. L-C11: `Desktop_entry_keys_use_POSIX_suffixes`; `Desktop_entry_has_the_new_Keywords_key`; `AppStream_elements_carry_xml_lang`; `AppStream_keywords_are_the_words_of_each_languages_message`; `Bundle_languages_follow_the_rule` (English; enabled left-to-right languages of any state; a right-to-left one only when its state is `reviewed`; `--english-only`; `--admit`); `InfoPlist_strings_copy_the_three_values_of_the_plist` (M adds `plutil -lint`); `Winget_fragments_hold_the_three_fields_for_English_and_each_admitted_language`; `Language_without_the_kind_in_admit_is_left_out_of_that_kind_only`; `Generated_desktop_entry_validates` and `Generated_metainfo_validates` (kind L: `desktop-file-validate` and `appstreamcli validate --no-net`; §12 says what they do on other systems and without the tools) | The generated files, from the fixture registry as for `SetupFilesTests` | all; tool-dependent parts as noted |

### 4.5 Typed replacements (L-B1)

One class per new typed value or group of rows, in the test project the table names: that of the producer's
code for a value that the core makes and several front ends read (the drive kind, the disk bus, the field
keys), and otherwise that of the consumer's code (a row whose
consumer is a file of `FileCat.App` is tested in `tests/FileCat.App.Tests`, one of `FileCat.Terminal` in
`tests/FileCat.Terminal.Tests`, one of `FileCat.Archives` or `FileCat.Application` in
`tests/FileCat.Application.Tests`, every other in `tests/FileCat.Core.Tests` or
`tests/FileCat.Platform.Windows.Tests`); a class named below for several projects exists in each with the rows of that project. Where a consumer's
branch cannot be reached without opening a window or a page, the row's package moves the decision into an
`internal static` member of the consumer's class that takes the typed value and returns the decision, and
`Consumer_decides_by_the_value` calls that member. Each row has three methods, with the row's number first where a class covers several rows
(`T03_Producer_sets_the_value`): `Producer_sets_the_value` and `Consumer_decides_by_the_value` (the consumer's
decision is unchanged under `qps-ploc`, which is what proves that no text is read; before the row's text is a
message the method passes trivially, and it proves its point from the package on that converts that text),
both written by the row's package, and `Every_member_has_a_message` (where the value is shown), written by the
package that converts the text.

As built by L-B1: the rows whose consumer is a file of `FileCat.Archives` are tested in `FileCat.Core.Tests`, which
sees that project's internal members (`FileCat.Application.Tests` does not). T-35 is asked in
`TerminalMtpDownloadTests`, which has the device whose listing fails; the producer of T-42 in
`EncodingGuessKindTests` (Core); the names of basic Windows rights in `WindowsTerminalPermissionReaderTests`
(Platform.Windows). Where a row's condition is one expression over a typed value, one method asks the producer and
the consumer.

| Class (project) | Covers |
|---|---|
| `DriveKindTests`, `DiskBusTests`, `ErrorClassTests`, `BinKindTests`, `CommandCategoryTests`, `StateFileKindTests` (Core) | T-01, T-02, T-17 and §4.8, E-04, T-55, T-20 and T-56 |
| `ErrorTextTests` (Core) | L-B1: `Own_exception_shows_its_own_text_and_nothing_else`; `Foreign_exception_shows_its_message_as_foreign_text`; `Classify_returns_Io_when_nothing_else_fits`; `Every_old_token_is_a_member_name_in_lower_case`. Added by the last commit of L-B16, which also removes the second of those: `Foreign_exception_shows_class_sentence_system_message_and_code` (one case per `ErrorClass`, with a Win32 error, an errno and an exception without a code); `Empty_foreign_text_uses_the_form_without_it`; `Foreign_text_is_escaped_shortened_and_isolated` (a message with control characters, a right-to-left word and 400 characters); `Describe_keeps_its_nineteen_sentences` (English equality with the baseline's texts) and `Describe_falls_back_to_ForPeople`; `Log_text_of_a_foreign_exception_is_its_own_message` |
| `FieldKeyTests` (Core, Platform.Windows) | T-22, T-23, T-38, T-54, T-64: every inspector and log field that code looks up has a key or a flag; lookups by key find the same field as the baseline's lookups by label |
| `TypedProblemTests` (Core, Application, App) | T-07 (both the result kind and `JobRequest.IsEditSessionCommit`), T-14, T-16, T-18, T-19, T-24, T-25, T-26, T-49, T-50, T-51, T-65: each producer returns its kind; the callers' branches are taken under `qps-ploc` |
| `LocationNameTests` (Core, Platform.Windows) | T-21: `English_and_UI_language_names_open_the_location` ("This PC", "Recycle Bin", "Network", typed in English and in `qps-ploc`); `Stored_location_holds_the_scheme_not_the_name` |
| `CatalogNamesTests` (Localization) | `Matches_the_rendering_and_the_English_text_without_regard_to_case`; `Trims_and_normalizes_the_input`; `Does_not_match_another_word` |
| `EnumWordTests` (Core, App) | T-47: `Every_member_has_a_message`; `No_member_name_reaches_a_text` (under `qps-ploc` the rendered texts are bracketed) |
| `ConsentRequestKindTests` (Platform.Windows) | T-41: `File_security_request_is_recognized_by_its_verb_under_a_pseudo_language` |
| `UnsavedWindowTests` (App) | T-62: `Discard_is_refused_while_a_hex_save_runs_under_a_pseudo_language`; `IsSaving_follows_the_save` |
| `JobIssueSummaryTests` (Core) | T-63: `Equal_issues_are_grouped_under_a_pseudo_language`; `Path_is_not_repeated_when_the_message_names_it` |
| `TokenChoiceTests` (App) | T-06, T-13, T-46, T-52, T-53, T-57: each list shows messages and stores tokens; a saved profile from the baseline loads unchanged |
| `RowKindTests` (App) | T-03, T-04, T-05, T-08, T-09, T-10, T-11, T-12, T-15, T-27, T-28, T-29 |
| `TerminalStateTests` (Terminal) | T-33, T-34, T-36, T-38, T-39, T-40, T-42, T-44; the sections of Help |
| `KeyChordStoredFormTests` (Core) | `Every_default_chord_round_trips`; `Every_alias_parses`; `Strings_written_by_1_2_0_parse` (the display forms of every default chord, as each system wrote them: the fixture `Baseline/key-display-names.tsv`, which package L-B1 writes before it removes the old members; `KeyNamesTests.English_table_equals_KeyChord_DisplayNames` reads the same file from then on); `Invariant_form_is_ASCII_and_stable` |
| `TerminalKeyFileTests` (Terminal) | `File_written_by_the_baseline_loads` (a checked-in `terminal-keys.json` of the baseline); `Written_file_holds_invariant_forms`; `Display_uses_the_terminal_key_names` |
| `KeyBindingStorageTests` (App) | `Captured_binding_is_saved_in_invariant_form`; `Displayed_through_KeyNames`; `Settings_text_box_accepts_both_forms` (the invariant form and aliases that `TryParse` reads, and the key names the box itself shows, in English and under a fixture key-name table); `Settings_text_box_saves_the_invariant_form`; `Saved_file_from_the_baseline_loads`; `Binding_conflict_message_shows_the_key_name_not_the_stored_form` (rule A-17) |

The two key-chord classes cover T-31. The rows that this table does not name are tested elsewhere: T-32, T-37 and
T-43 by `HintRowTests` and `TerminalHostRouteTests` (§9); T-45, T-48 and T-58 by the classes of §6; T-59 by
`PictureWorkerReasonTests` (package L-B9); T-61 by `FmtJoinerTests.FirstSentence_per_language` (§3.2). T-30 and
T-60 keep their comparison and carry a marker (`AnalyzerTests.Marker_kinds_are_counted`); each has one test
that the behavior is unchanged under `qps-ploc`, written by the package that writes the marker
(`StartupDisplayFailureTests` in App for T-30, package L-B9; `NotificationMergeTests` in App for T-60, package
L-B10).

### 4.6 Converted surfaces (L-B2 to L-B15)

A conversion package proves its surface with the existing tests of that surface, which keep asserting the
English text (`CONVERSION_RULES.md` §8.5), with the analyzer at zero for its files, and with the pseudo-language
screenshot or frame run of its checklist. It adds a test class only where the conversion replaces logic:

| Class (project) | Methods | Assertion | Kind | Package |
|---|---|---|---|---|
| `CommandTextTests` (Core) | `Every_command_has_a_title`; `Key_bar_label_description_and_keywords_exist_exactly_where_the_baseline_has_them`; `No_text_is_empty`; `English_texts_equal_the_baseline` (title, key-bar label, description, and the keywords joined with `;`, for the system the test runs on, against `tests/FileCat.Core.Tests/Baseline/command-texts.tsv`: one line per command and system with the columns command ID, system (`windows`, `linux`, `macos`), title, key-bar label, description, keywords; an absent text is an empty cell); `Titles_that_differ_by_system_select_by_HostSystem`; `Keywords_split_at_semicolons_in_the_UI_language_and_in_English`; with the environment variable `FILECAT_WRITE_BASELINE=1` the class writes its system's lines of the fixture instead of comparing (used once, before the conversion, on a machine of each system) | The registry built by `CommandRegistry.CreateDefault` | U | L-B2 |
| `CommandRegistryTests` (Core, existing) | Unchanged | Still green without the removed translation parameter | U | L-A5, L-B2 |
| `JobTitleTextTests` (Core) | `Each_job_kind_has_a_title_for_one_item_and_for_several` (theory over the job kinds); `Bin_wording_follows_BinKind`; `English_titles_equal_the_baseline_but_for_the_listed_changes` (against `tests/FileCat.Core.Tests/Baseline/job-titles.tsv`: job kind, system, one item or several, title; written from the unconverted `Describe` before the conversion, then edited by hand for rules E-01 and E-04, the only listed changes that touch a title) | `JobManager.Describe` for fixture requests | U | L-B3 |
| `ReportLanguageLineTests` (Core, App, Terminal) | `Every_report_builder_writes_the_language_line` (theory over the builders of main plan §4.12.4 that the project holds, each added to the theory by the package that converts it); `Line_follows_the_title_or_is_first`; `English_report_has_no_language_line`; `Captured_English_documents_have_no_language_line` | The built reports under `qps-ploc` | U | The package whose part holds the builder's file (`CONVERSION_RULES.md` §8.4) |
| `AnalysisReportLanguageTests` (Core) | `Html_root_has_lang_and_dir` (`en`, `qps-ploc`, `qps-plocm`); `Markdown_and_html_are_in_the_UI_language`; `Numbers_are_invariant_under_a_regional_format_with_other_separators`; `Names_and_locations_are_whole_and_escaped_as_at_the_baseline`; `Html_isolates_paths_with_bdi_and_has_no_isolate_characters`; `Csv_is_English_with_invariant_numbers_under_a_pseudo_language` | `AnalysisHumanReport` and the CSV writer over a fixture analysis | U | L-B6 |
| `ConsentRequestKindTests` (Platform.Windows) | `Helper_headline_follows_the_verb_not_the_title` (the three fixed plan kinds; a plan whose title token was altered is refused as today); `File_security_change_and_inspection_take_their_own_branches`; `Titles_stay_the_byte_exact_tokens` | `ElevationConsent` and `ConsentDialog` with an injected dialog | U | L-B7 |
| `ConsentDialogDirectionTests` (Platform.Windows) | `Task_dialog_gets_the_right_to_left_flag_for_a_right_to_left_language_only`; `Fallback_message_box_gets_both_right_to_left_flags`; `Paths_in_the_consent_text_are_isolated_left_to_right` | The flags and the text handed to the injected dialog under `en` and `qps-plocm` | U | L-B7 |
| `PictureWorkerReasonTests` (App) | `Every_reason_code_has_a_message`; `Code_with_an_argument_round_trips`; `Unknown_code_gives_the_general_message`; `Reply_line_is_a_code_of_the_grammar` (every reply the fixture decodes produce matches the grammar of `CONVERSION_RULES.md` §5.1, T-59; the text after `decoder:` is a foreign message and may be anything); `Worker_writes_no_catalog_text` (under `qps-ploc`, no reply line holds a bracketed text) | The worker's reply lines and what `PictureDecoder` words from them, under `qps-ploc` | U | L-B9 |
| `StoredNameDisplayTests` (App) | `Default_workspace_token_is_stored_and_its_message_is_shown`; `Column_profile_names_are_stored_as_tokens_and_shown_by_messages`; `Proposed_names_are_in_the_UI_language_and_stored_as_typed`; `A_typed_name_equal_to_a_token_stays_the_users_text` | The view models under `qps-ploc`, and the saved files | U | The package of each showing file (L-B10, L-B11, L-B15) |
| `HebrewRowTests` (Terminal; the two cases of the directive `{key:…}`, package L-C8) | `Item_with_a_written_key_is_laid_out_like_a_key_item`; `Prompt_mark_stands_at_the_field` | Under `qps-plocm`: the written key stands at the same side of its label as a key placeholder's name does in the neighbouring item; the prompt mark is the last cell before the input field | U | L-C8 |
| `NotificationLogTests` (App) | `Error_notification_is_logged_in_English` | Under `qps-ploc`, the log line of an error notification holds the English text and no bracketed text | U | L-B9 |
| `ScenarioCoverageTests` (Terminal) | `Every_page_kind_has_a_scenario_or_a_skip_line` | Every member of `LocalTerminalSession.Page` is the page kind of a scenario's recorded frame or has a line in `scenario-skip.txt` (§9) | U | L-B14, its last commit |

## 5. Test languages

| Language | Made by | Used by |
|---|---|---|
| `qps-ploc` | Generated: accents, expansion by length tier, one long unbreakable word, brackets | Clipping, concatenation, untranslated text, encoding: `PseudoLayoutTests`, the conversion packages' screenshot runs, every "…under `qps-ploc`" test |
| `qps-ploca` | Generated: Han characters, full-width punctuation, no spaces | Wide cells in the terminal (`WideTextTests`), line breaking and fonts on the desktop |
| `qps-plocm` | Generated: Hebrew letters, direction `rtl` | Every automated right-to-left check (§8) |
| `cy` (Welsh) | Hand-written for 40 messages on the throwaway branch of L-C12 | The next-language proof; all six plural categories on screen |

None is in a release package (`PayloadTests`, and the release gate's `filecat-l10n payload`).

### 5.1 Desktop layout (L-A9, L-C3, L-C4, L-C9)

**The screenshot tool's sweep** (`tests/FileCat.Screenshots`, package L-A9):
`FileCat.Screenshots [--ui-language <id>] <out> sweep <left>[|right] [theme …] [--size <w>x<h>] [--min-size] [--density Compact|Comfortable] [--list-font <n>] [--content-font <n>] [--commands <file>] [--scenes <name,…>] [--layout-report <file>] [--compare-layout <file>]`.

- **What one sweep pictures**, each from a fresh window and a fresh throwaway profile (the process starts itself
  again every 50 commands), in this order: the main window; each of the 8 top-level menus, open; each of their
  submenus; the context menus of the file list, of a tab and of the path line; the command search with its
  list open; each page of Settings; one open combo box (the theme list of Settings); the tooltip of each button
  of the tool bar and of the key bar (the tool's existing `tip:` modes); then every command of `CommandRegistry.CreateDefault()` that
  `sweep-skip.txt` does not list, pictured after it has run, whatever it did (a dialog, a window of its own, a
  popup, a notification, or a change of the main window: EX9 found 48, 7, 4, 95 and 57 of these); then the
  scenes below. EX9's run, which had fewer menus and tooltips and no scenes, had 233 pictures; the number of
  pictures of the product's sweep is evidence of package L-A9.
- **`tests/FileCat.Screenshots/sweep-skip.txt`** lists the commands that are not run: those that open another
  program's or the system's window, use the real clipboard, need the network or end the run. One line per
  command, `<command ID>`, a tab, and a reason of at least three words; a line that starts with `#` is a
  comment. First content, the 18 commands that EX9 left out: `file.open`, `file.openWith`,
  `file.openWithSystem`, `file.edit`, `file.properties`, `file.reveal`, `terminal.open`, `net.connect`,
  `net.disconnect`, `clipboard.copy`, `clipboard.cut`, `clipboard.paste`, `clipboard.copyNames`,
  `clipboard.copyPaths`, `clipboard.copyUnc`, `nav.home`, `app.checkUpdates`, `app.exit`. A command that
  changes or deletes files is run: the sweep pictures its first dialog and presses nothing in it.
  `--commands <file>` (one command ID per line) limits a run to those commands and leaves out the menus,
  pages, tooltips and scenes; `--scenes <name,…>` adds the named scenes to such a run.
- **The location `sample:`** makes the tool create its fixed sample folder in a temporary folder and remove it
  afterwards. The same sample in every language is what makes two reports comparable. Five folders, each with
  the modified time 2026-03-01 09:30:00 (local): `Archive`, `Documents`, `Проекты`, `מסמכים`, `文档`. Thirty files;
  file n (from 1) has the modified time 2026-01-01 12:00:00 (local) plus n days and n minutes, and the files
  with their sizes in bytes are, in this order: `alpha.txt` 0; `bravo.md` 1; `charlie.cs` 512; `delta.json`
  1,023; `echo.xml` 1,024; `foxtrot.log` 1,025; `golf.csv` 65,536; `hotel.bin` 999,999; `india.dat` 1,000,000;
  `juliett.iso` 1,048,576; `kilo.7z` 10,485,760; `lima.tar` 104,857,600; `mike.img` 1,073,741,824;
  `november.vhd` 3,221,225,472; `oscar` 42; `.papa` 7; `QUEBEC.TXT` 2,048; `romeo and juliet.txt` 300; a name of
  200 characters (`sierra-`, 189 times `x`, `.txt`) 100; `tango (1).txt` 100; `отчёт.txt` 1,234; `Проект
  план.docx` 23,456; `їжак.md` 10; `דוח.txt` 1,500; `קובץ ארוך מאוד.pdf` 120,000; `报告.txt` 2,345; `文件 夹.zip`
  4,096; `café.txt` 99; `naïve façade.md` 77; `emoji 🙂.txt` 5. A file is filled with zero bytes; one of 1 MiB or
  more is created sparse (on Windows the tool marks it sparse before it sets its length), so the sample takes
  little room.
- **Scenes** that no command opens are pictured after the commands. Package L-A9 writes five: `scene:copy-paused`,
  `scene:decision-waiting` and `scene:interrupted` (built on the tool's existing switch that runs a slow copy:
  the copy paused; the copy waiting at a name conflict; the window started with an interrupted operation in
  its journal), `scene:quick-search-no-match` (the text "zzzz" typed into the left panel's quick search over
  the sample) and `scene:workspace-offer` (the window started on a profile into which the tool has written a
  previous workspace, so that the notification with its four buttons shows). Later packages add scenes to
  this list: L-C1 `scene:language-offer` (the window started with `MainViewModel.LanguageOffer` set) and
  `scene:restart-prompt` (the restart prompt opened for a changed choice), in both of which the other language
  is `qps-plocm`, or `qps-ploc` when the run's own language is `qps-plocm`; L-C4 the `scene:dialog-<ID>`
  fixtures and checkpoints in [DIALOG_COVERAGE.md](DIALOG_COVERAGE.md); L-C12 `scene:counts-<n>` for n = 0, 1, 2, 3, 6 and 10 (that many files of the sample
  marked in the left panel, so that the status row shows its count message in each plural category) and
  `scene:file-menu` (the File menu open, for a run with `--access-keys`).
- `--access-keys` holds Alt while a menu of the menu bar opens, so that the pictures show its access keys (L-C12).
- `--min-size` resizes every window the sweep captures to that window's own `MinWidth` × `MinHeight` before the
  picture. `--density`, `--list-font` and `--content-font` write those settings into the throwaway profile
  before the window starts (the largest-font row of `UI_AND_PLATFORMS.md` §2.1 is `--density Comfortable
  --list-font 24 --content-font 32`).
- **Files a sweep writes** into `<out>`: a picture per item, `<nnn>-<kind>-<name>.png` (`main`, `menu-File`,
  `cmd-file.copy`, `scene-copy-paused`, …; nnn counts from 001); `texts.tsv`, and on standard output the line `texts: <n>, interface texts without brackets: <n>`.
  `texts.tsv` has one form for the sweep and for the terminal's frame run (§9), one line per shown text with
  six columns separated by tabs: the picture's or scenario's ID; the size (`1280x720`, `80x24`); the place
  (the control's ID as in the layout report, or `<row>,<column>` of a frame); 1 or 0 for "has the
  pseudo-language's brackets"; the kind, `message` or `data`, as defined for the layout report below (in a frame: `message` for a `LocalizedText` that holds a message, `data` for a `string` and for a `LocalizedText` that holds one value, made by `LocalizedText.Of`); and the text, with tab and line break
  written as `\t` and `\n`. With
  `--layout-report`, the report:

  ```json
  { "version": 1, "language": "qps-ploc", "size": "1280x720",
    "pictures": [ { "id": "cmd-file.copy", "window": "CopyDialog",
      "texts": [ { "control": "9c1f04ab", "type": "TextBlock", "text": "[Çóóþý…]", "kind": "message",
                   "bounds": [24, 60, 310, 18], "needs": 402, "lines": 1, "flags": ["trimmed"],
                   "fullTextInTooltip": false, "name": "…" } ],
      "fixed": [ { "control": "9c1f04ab", "what": "Width", "value": 310 } ] } ] }
  ```

  `control` is the first 8 hexadecimal digits of the SHA-256 of the control's path in the visual tree (type
  names and child positions), which is how two runs are matched control by control. `flags` are `trimmed`,
  `clipped`, `brokenWord`, `offWindow` and `overlap`, as EX9 defined them (`EXPERIMENTS.md` EX9-D), with two
  precisions: `brokenWord` is set only for a word that is not wider than its control (a word that is alone
  wider than its line must break, rule R-L7), and `offWindow` is judged against the control's own top level,
  so a popup that is wider than the window it belongs to is not off its window; `needs` is the
  width the text needs on one line, `lines` the number of lines it has, and `fullTextInTooltip` says, for a
  trimmed text, whether the control's tooltip holds the whole text. `fixed` lists each fixed `Width`, reached
  `MaxWidth`, pixel grid column and uniform cell between the control and its window. `name` is the control's automation
  name. `kind` is `message` or `data`: a control that draws its own text says which (below); for every other
  control a text is `data` when `tests/FileCat.Screenshots/sweep-data.txt` matches it, else `message`.
  `sweep-data.txt` has one entry per line, `=` and an exact text or `~` and a regular expression for the whole
  text; its first content is the names and paths of the sample, and expressions for a number, a size, a date,
  a time and a key chord standing alone. Later packages add members, and the version stays 1, because a
  reader ignores a member it does not know: L-C3 `place` (the place of `UI_AND_PLATFORMS.md` §2.4, from
  `trim-places.txt`, or empty), and picture scope (main chrome, overlay or other window). L-C4 adds branch and checkpoint
  metadata and assertion results to the dialog pictures (§6 of DIALOG_COVERAGE). L-C5 adds `contentKind` (the
  text box's `TextContentKind`, or empty when it has none). L-C9 adds `menuItems` to a picture: for each menu item
  in it `control`, `text`, `command` (the command it runs, by its tag or by its title, else null), `isBound` (whether
  that command has a key), `keyText`, `acceleratorKey` and `hasInputGesture`. L-C7 adds `accessKeys` to a picture: for each
  text with an access key `control`, `text`, `accessKey` (a capital without its accent) and `accessKeyGroup` (the ID of the
  menu, the dialog or the window that the text belongs to; an ID and no name, because names differ between two languages),
  and `isData` to a name.
- **Controls that draw their own text** implement `ILayoutReportText` (`src/FileCat.App/Controls/`):
  `IEnumerable<LayoutReportedText> ReportTexts()` with `readonly record struct LayoutReportedText(string Text,
  Rect Bounds, bool Trimmed, bool IsData, string Place = "")` (`Place` from L-C3 on: `name`, `cell`,
  `columnHeader`, `pathLine` or empty). `FileListControl` reports its column titles and its empty-list
  message as messages and the cells of its visible rows as data; `PathLine` its path as data; `TextViewer`,
  `HexView`, `HexCompareView` and `CompareTextView` their notices as messages and none of the file content;
  `AnalysisChartControl` its legend and axis labels as messages and its item names as data; the key bar and
  every other control of `RIGHT_TO_LEFT.md` §3.6 and §3.7 each text it draws, as a message unless it is a
  name, a path or a number. `CellText` and `ContentFontPolicy` are helpers and report nothing themselves.
- `--compare-layout` lists the flags that the given English report lacks for the same control, and exits with
  code 1 when there is one outside the controls of `UI_AND_PLATFORMS.md` §2.4.
- **`eng/validation/Invoke-LayoutSweep.ps1`** (PowerShell 7): `-Languages <ids> [-Sizes <w>x<h>,…] [-MinSize]
  [-LargestFonts] [-Theme <name>] -Out <folder>` runs the sweep for English and for each language at each size,
  eight runs at a time at most, and compares each report with the English one of the same size; `-Check
  Unconverted -Texts <texts.tsv> -Units <units.tsv>` is the check of the conversion packages (main plan §7.3,
  Stage B checklist, step 9): it lists every shown text without brackets, of either kind, that equals a literal
  of the units file or fits one of its interpolated literals with any text in its holes; it reads the
  `texts.tsv` of a sweep and of a frame run alike. Exit code 0: no finding; 1:
  findings, printed and written to `<out>/findings.tsv`; 2: a run failed. Package L-A9 writes the script with
  the layout comparison and the `Unconverted` check. Later packages add these, each with the same exit codes
  and each reading the reports and `texts.tsv` of the runs the call made; `-Check` takes several names
  separated by commas:

  | Parameter | Package | A finding is |
  |---|---|---|
  | `-Scope Main` or `Other` | L-C3 | Main compares the main window's chrome and its non-dialog popups. Other includes all dialog cards and their popups, regardless of host, and every tool window. Use picture scope to distinguish an overlay hosted by `MainWindow` from its chrome. |
  | `-Check DialogCoverage` | L-C4 | Reconcile `TOOL inventory --dialogs`, the fixture manifest and observed branch/checkpoint/owner/preset/language keys. Include required dialog scenes for the requested runs. Write `<out>/dialog-coverage.tsv` with assertion results and evidence. Exit 1 for missing, duplicate or unknown keys, missing English twins or pictures, failed assertions or findings. Use the named native checks and defaults only for system-owned rows. [DIALOG_COVERAGE.md §6](DIALOG_COVERAGE.md#6-coverage-gate-and-receipts) |
  | `-Check ContentKinds` | L-C5 | A text box whose `contentKind` is empty |
  | `-Check Names` | L-C7 | A control whose automation name holds one of U+2066 to U+2069 or an access-key marker; under `qps-ploc` also a name that is neither bracketed nor data |
  | `-Check AccessKeys` | L-C7 | Under `qps-ploc`: a menu level or dialog whose access keys differ from those of the English run of the same picture, or that has a duplicate key which the English run lacks |
  | `-Check Isolates` | L-C7 | A line of `texts.tsv` whose text holds the six characters of an escaped isolate (`\u2066` to `\u2069`): a composed message that was escaped again |
  | `-Check MenuKeys` | L-C9 | In a run of any language, English included: a menu item of a bound command without `keyText` or `acceleratorKey`, or with `hasInputGesture` |

**As built by package L-A9.** These points complete the description above:

- **IDs of the pictures**, the same in every language: `main`; `menu-<menu>` and `menu-<menu>-<submenu>` by their English names;
  `context-item`, `context-background` and `context-header` (the three menus of the file list), `context-tab`, `context-path`; `search`;
  `settings-1` to `settings-7`; `combo-theme`; `tip-toolbar-<command ID>`, `tip-toolbar-nav.back-history` and `tip-toolbar-nav.forward-history`,
  `tip-toolbar-more`, `tip-key-F1` to `tip-key-F12`; `cmd-<command ID>`; `scene-<name>`. A window of its own that a command opens is a second
  picture, `cmd-<command ID>-window`, and the paused copy has a second one with its details open, `scene-copy-paused-details`.
- **Processes.** The process that is started plans and collects. Child processes draw (`sweep-part`, a mode that only the sweep uses), at most 50 pictures
  each; `--jobs <n>` says how many run at a time (default: a third of the processors, eight at most). A picture that is not there after 120
  seconds counts as failed, and another process goes on with the next. The exit code is 2 when a picture failed.
- **`compare <report> <English report>`** instead of `sweep` compares two reports that exist; `Invoke-LayoutSweep.ps1` uses it.
- **Rights.** The sweep pictures the ordinary window. FileCat refuses some commands in a process with an administrator's rights, storage
  analysis among them, so the runs need a process without them; the tool says so when it has them.
- **The system around the window** is `QuietShell`: the system's own icons and type names, fixed answers to every question, an empty Recycle
  Bin and nothing that opens another program.
- **Popups** are top levels of their own, as on a desktop. Only `search` and `cmd-app.palette` draw them into the window: offscreen, a popup
  window takes the keyboard focus, and the command search closes its list when it loses it.
- **The control's path** is its chain of type names from the window down, each with `#` and the control's name, or, without a name, with its number among
  the siblings of its type.
- **What is a cut.** Less than 0.75 of a unit is rounding. An edge that the window has too gives `offWindow`, another ancestor's edge
  `clipped`. A scroll viewport cuts nothing in the directions in which it scrolls, nor does the edge of a control that draws its own text and has a
  scroll bar of its own. The place bar's children beyond its edge are left out, because its menu shows them.
- **What is a broken word.** A break after a hyphen, a slash or another mark, or beside a Han character, is none.
- **What is an overlap.** More than one unit in both directions, between a text and another text or an input control in different
  children of one panel. Dialogs, notifications and popups lie over the window by design, and so does a strip whose own background covers all
  of the text below it.
- **`fixed`** says `Width`, `MaxWidth`, `column` (a grid column in pixels) or `cell` (one of equal cells). `needs` of a drawn text that is not shortened is its
  width.
- **`names`**, a further member of a picture, lists the accessible names of the controls that show no text of their own. The baseline of §10 comes from it.
- **Data.** What can be typed into a text box is data. What a password box hides is in no file.
- **`findings.tsv`** has the columns `check`, `picture`, `size`, `place`, `what`, `text` and `source`. For the layout, `what` is `truncated`, `clipped`, `broken`,
  `outside` or `overlap`; for `Unconverted`, `source` is the file and the line of the literal. The layout comparison only reports until L-C3 names
  the places where trimming is by design: its exit code is 0.
- **`-Out` of the script** gets one folder per run, `<language>-<size>` with `-min`, `-largest` and the theme's name after it where the call asks for
  them. A `-Check` without `-Out` writes beside its texts file.

| Class (project) | Method | Assertion | Kind |
|---|---|---|---|
| `LayoutReportTests` (Rendering; it links `tests/FileCat.Screenshots/LayoutReport.cs` as a `Compile` item) | `Flags_trimmed_text`; `Flags_text_cut_by_an_ancestor`; `Flags_a_break_inside_a_word`; `Flags_overlapping_text_controls`; `Flags_text_outside_the_window`; `Reports_fixed_sizes_on_the_way_up`; `Comparison_lists_only_flags_English_lacks`; `Lists_every_visible_text` | A small window with one control of each kind, drawn with Skia; the report holds exactly the expected flags | H |
| `SweepListTests` (App) | `Every_skipped_ID_is_a_registered_command_with_a_reason_of_three_words`; `No_ID_is_listed_twice`; `At_most_30_commands_are_skipped`; `Sample_folder_has_the_listed_entries` | `sweep-skip.txt` against the command registry; the sample folder as the tool creates it | U |
| `PlaceholderTests` (App; L-C4) | `Tooltip_and_accessible_help_equal_the_placeholder`; `A_box_keeps_its_own_tooltip_and_help_text`; `Attached_property_calls_Set`; `No_code_sets_PlaceholderText_directly` (a search of `src/FileCat.App` for `PlaceholderText` and `Watermark` in `.cs` and `.axaml` files finds them in `Controls/Placeholder.cs` alone); added by L-C5: `Placeholder_of_a_left_to_right_box_is_isolated_in_a_right_to_left_language` | Text boxes that `Placeholder.Set` served; the sources | H, U |
| `DialogLayoutTests` (Rendering; L-C4) | `Dialog_grows_to_its_content_up_to_the_owner_width_minus_40`; `Body_text_wraps_and_is_never_trimmed`; `Label_column_takes_its_widest_label_up_to_40_percent`; `Row_of_check_boxes_wraps_before_a_caption_breaks`. Include a nested dialog and an overflow body with a reachable footer. | Dialogs built through the production dialog service with pseudo texts, drawn with Skia. The full scene matrix and branch-specific geometry, reachability and state checks run in the sweep under DIALOG_COVERAGE §§1–4. | H |
| `WrapRowTests` (Rendering; L-C3) | `Quick_search_row_wraps_inside_a_narrow_panel`; `Notification_buttons_wrap_inside_a_640_pixel_window` | The two rows under `qps-ploc` | H |
| `KeyBarLabelTests` (Rendering; L-C3) | `Label_trims_with_an_ellipsis_at_640_width`; `Key_number_is_never_trimmed`; `Label_of_nine_cells_fits_at_1280_width` | The key bar under `qps-ploc` | H |
| `TrimmedTextTests` (Rendering; L-C3) | `A_trimmed_text_keeps_its_full_text_as_tooltip_and_name` (theory: one control of each place of `UI_AND_PLATFORMS.md` §2.4 in the main window) | The main window at 640 × 420 under `qps-ploc` | H |
| `MenuBarTests` (Rendering) | `Every_top_level_menu_is_inside_the_window_at_640_under_ploc`; `Search_box_gives_way_before_the_menus_wrap`; `One_row_and_a_300_wide_search_box_at_1280_in_English` | The main window, drawn with Skia | H |
| `MenuKeyTextTests` (App) | `Every_menu_item_with_a_bound_command_shows_the_key_name_of_its_first_chord`; `Accelerator_key_is_exposed_to_automation` (the spoken name of the chord); `No_menu_item_sets_InputGesture` | The main menu and the file list's context menu (the sweep's report checks every other menu, kind R) | H |
| `MenuWidthTests` (Rendering) | `Menu_popup_is_capped_at_720` (the override of the theme's `FlyoutThemeMaxWidth` reaches menus and context menus; package L-C3); `Header_trims_with_an_ellipsis_at_the_menu_width_limit` (package L-C9, with the menu item theme) | Menus drawn with Skia | H |
| `MenuItemThemeTests` (App) | `Copy_matches_the_pinned_Avalonia_version` (the version recorded in `Themes/MenuItemTheme.axaml` equals the version of the referenced `Avalonia.Themes.Fluent` package); `Gesture_text_is_bound_to_MenuKeyText` | The theme file and the package reference | U |
| `ColumnWidthTests` (Rendering; L-C3) | `Column_is_at_least_as_wide_as_its_translated_header`; `Size_column_holds_the_widest_sample_of_the_language`; `Saved_narrower_width_is_raised_when_drawn_and_not_rewritten`; `Dragging_a_border_stops_at_the_minimum` | The file list under `qps-ploc` with `Baseline/column-profile.json`: a column profile that FileCat built from the baseline commit saved in a throwaway profile, in which the package then set the widths of Ext and Size to 20 | H |
| `OperationsStripTests` (Rendering) | `Action_buttons_wrap_and_stay_inside_a_640_pixel_window` | The Operations strip with a paused copy under `qps-ploc` | H |
| `PseudoLayoutTests` (release gate, `eng/validation/Invoke-LayoutSweep.ps1`, PowerShell 7, all three systems) | Run the presets in `UI_AND_PLATFORMS.md` §2.1 with an English twin for each, including minimum sizes and the fixed-width theme. Use both scopes and include `-Check DialogCoverage` from L-C4 onward. | No new layout flag outside §2.4. Every required app-owned branch and checkpoint has matching captures and passing assertions. | R. §14 counts release sweeps per system. L-C4 records the additional fixture cost. |

### 5.2 Language setting, fonts, borrowed texts, search, keys (L-C1, L-C2, L-C6, L-C7, L-C9)

| Class (project) | Methods | Assertion | Kind | Package |
|---|---|---|---|---|
| `LanguageSettingTests` (App) | `List_is_System_default_then_English_then_the_enabled_languages_in_list_order`; `System_default_names_the_language_it_would_run_in` (a Reviewed match, a Preview match, no match); `Preview_language_carries_the_mark`; `Tooltip_and_accessible_name_add_the_English_name`; `Label_gets_the_English_word_in_a_language_other_than_English`; `Row_and_command_are_absent_without_a_second_language`; `Stored_value_without_an_item_gets_its_own_item_and_OK_writes_nothing`; `Row_is_read_only_when_elevated` (with the sentence of the administrator window, and of a FileCat run as root); `OK_writes_the_choice_file_and_Cancel_does_not`; `Failed_write_gives_the_notification_and_no_prompt`; `Restart_prompt_follows_the_closed_dialog_when_the_language_differs`; `Choosing_the_current_language_shows_nothing`; `File_of_a_newer_schema_makes_the_row_read_only`; `Override_in_force_is_named_and_no_restart_is_offered`; `Test_languages_appear_only_in_a_test_build`; `About_dialog_and_environment_file_name_the_language_and_its_source`. Added by L-C6: `Uncovered_language_is_listed_by_its_English_name` | The Settings dialog, headless. The list's content comes from a fixture registry (`LanguageRegistry.Parse`); a language that must have text is one of the test languages, which a test build holds | H | L-C1 |
| `PreviewOfferTests` (App) | `Card_is_shown_for_a_Preview_first_match_after_the_start_up_notifications`; `Card_survives_a_notification_and_Escape`; `Card_does_not_take_the_focus_and_its_buttons_are_tab_stops`; `First_paragraph_and_first_button_are_in_the_offered_language_and_its_direction` (the card made for `qps-plocm` as the offered language); `Announcement_is_the_two_paragraphs_and_polite`; `Use_stores_the_language_and_opens_the_restart_prompt`; `Keep_English_stores_en`; `Close_stores_no_choice`; `Each_of_the_three_records_the_offer_for_the_desktop_only`; `Failed_write_keeps_the_card_and_gives_the_notification`; `Nothing_is_recorded_when_FileCat_ends_with_the_card_open`; `Never_for_a_Reviewed_language`; `Never_when_a_choice_is_stored`; `Never_in_an_elevated_process`; `Disabled_stored_language_gives_the_notice_once_with_its_English_name`. Added by L-C6: `Uncovered_language_is_not_offered_and_nothing_is_recorded` | The card (a `LanguageOfferViewModel` made for a decision the test builds), the notification area and `language.json` | H | L-C1 |
| `RestartFlowTests` (App) | `CanRestart_is_the_exit_test` (refused with a running operation, an unsaved hex editor and an unsaved analysis; each names its cause, in that order when several apply, and says when the language changes; in every case `CanRestart` equals `CanCloseImmediately`); `Start_info_for_an_AppImage_the_host_and_a_plain_executable`; `Command_line_holds_profile_data_scratch_and_instance_as_started`; `Fresh_named_slot_is_passed_with_new_instance`; `Primary_slot_ignores_the_startup_workspace_name`; `Workspace_save_failure_cancels_restart`; `No_location_layout_reset_language_override_or_administrator_option_is_passed`; `New_process_is_started_last_in_the_exit_handler`; `Refused_close_clears_the_request`; `Failed_start_is_logged_and_nothing_else_happens`; `New_process_waits_for_the_old_one_before_the_instance_check`; `Restarted_from_ignores_a_value_that_is_no_process_of_this_program` (not a number; no such process; another program's process); `Later_marks_the_row_after_restart`; `Prompt_paragraph_and_buttons_take_the_new_language_and_its_direction`; `Override_gives_the_one_button_message_instead` | `AppRestart.BuildStartInfo` (pure) and the flow with the starter of `UseStarterForTest` | U, H | L-C1 |
| `LocResolveTests` (Localization) | `Stored_language_resolves_to_itself`; `System_resolves_to_the_first_Reviewed_match`; `System_with_a_Preview_first_match_resolves_to_English`; `Disabled_or_unknown_ID_resolves_as_at_start`; `Resolve_changes_nothing`; `Decision_is_the_last_of_Start_and_OpenProfile` | `Loc.Resolve` and `Loc.Decision` with fixture registries and injected system lists | U | L-C1 |
| `FluentTextOverrideTests` (App) | `Every_listed_key_resolves_to_the_catalog_text_under_a_pseudo_language` (a window with `LocalizedApplication.ApplyTo` under `qps-ploc`); `English_catalog_equals_the_themes_own_texts`; `Message_names_are_the_keys_without_their_prefix`; `List_equals_the_string_keys_of_the_Fluent_theme` (the keys that start with `String` among the resources of a `FluentTheme` instance, enumerated at run time: the package holds compiled assemblies, not a resource file, and an Avalonia update that adds a key then fails the test) | Application resources | H | L-C2 |
| `MacMenuTests` (App) | `About_and_Settings_items_are_the_command_titles` (under `qps-ploc`: bracketed, without an access-key marker); `Click_runs_the_command`; `Items_have_no_gesture` | The menu that `App.BuildMacMenu` returns; the builder runs on every system, and what macOS shows is gate G-EX7-MAC | H | L-C2 |
| `FontFallbackPlanTests` (App) | `Families_and_ranges_per_system_and_language` (theory: every row of `UI_AND_PLATFORMS.md` §2.6); `Family_that_is_not_installed_is_left_out`; `No_Han_fallback_unless_the_UI_language_or_the_offered_language_is_Chinese`; `One_FontManagerOptions_keeps_the_Linux_default_family` | The pure overload of `FontFallbackPlan.For` with a system and an `isInstalled` function | U | L-C6 |
| `FontCoverageTests` (App) | `Covered_when_every_sample_character_has_a_face`; `Empty_sample_is_covered_without_a_question`; `Notice_at_start_once_per_language_and_recorded`; `Notice_is_the_first_paragraph_of_the_restart_prompt`; `Notice_names_the_English_name_and_the_package_or_font_of_the_system` (theory: the table of §2.6 there, with injected `os-release` words) | The pure overload of `FontCoverage.Covers` with a `hasGlyph` function; the notice with `language.json` | U, H | L-C6 |
| `PackagingFontLinesTests` (Localization) | `Debian_control_text_suggests_the_two_font_packages`; `Rpm_spec_suggests_the_two_font_packages`; `Arch_recipe_and_its_SRCINFO_name_the_two_optional_packages` | The three recipe files read as text, against the names of `UI_AND_PLATFORMS.md` §8.4 | U | L-C6 |
| `CommandSearchMatcherTests` (Core) | `Fold_removes_marks_and_case`; `Fold_maps_the_Polish_l_and_the_German_sharp_s`; `Fold_removes_apostrophes_or_breaks_at_them_by_the_UI_language`; `Words_splits_folded_text_at_everything_but_letters_and_digits`; `MatchesAnywhere_is_true_for_Han_and_Hebrew_letters_only` | `CommandSearchMatcher` under fixture languages | U | L-C7 |
| `CommandSearchLanguageTests` (App) | `Translated_and_English_titles_and_keywords_match`; `Han_and_Hebrew_words_match_anywhere_in_a_word`; `A_match_in_the_UI_language_comes_before_an_English_only_match_of_the_same_score`; `Equal_results_sort_by_title_in_the_UI_language_collation`; `English_only_match_shows_the_English_title_in_parentheses`; `English_matches_as_the_baseline` (against `Baseline/command-search.tsv`) | `CommandSearch.Rank` with fixture entries in `en`, `qps-ploc`, `qps-ploca`, `qps-plocm` | U | L-C7 |
| `ActionFilterLanguageTests` (Terminal) | `Row_matches_by_its_translated_and_by_its_English_title`; `Folded_text_is_matched`; `English_filter_results_are_as_before` (the existing `TerminalFuzzy` tests still pass) | `TerminalFuzzy.Filter` with the two text functions | U | L-C7 |
| `QuickSearchCompositionTests` (App) | `Client_supports_preedit`; `Preedit_text_is_shown_after_the_typed_text`; `Commit_appends_and_clears_the_preedit`; `Escape_clears_the_preedit_then_the_search`; `Cursor_rectangle_is_the_end_of_the_preedit_block` | `FileListControl`'s text-input client and `TabViewModel.QuickSearchPreedit` | H | L-C9 |
| `LocalizedApplicationTests` (App) | `Each_of_the_six_application_files_calls_Install_and_Configure` (the six files of `RIGHT_TO_LEFT.md` §2.1, read as text: each holds `LocalizedApplication.Install(` and `LocalizedApplication.Configure(`); `No_other_class_derives_from_Application` (a search of `src/`, `tests/` and `eng/` for a class that derives from `Application` finds those six and the three harness classes named there); `The_test_application_is_installed` (`LocalizedApplication.IsInstalled(Application.Current)`) | Source files; the running test application | U | L-C2 |
| `DefaultGestureTests` (Core) | `No_default_gesture_is_Ctrl_Alt_with_a_printable_key`; `Ctrl_Shift_M_is_bound_once`; `Saved_binding_of_ReviewMarks_wins_over_the_new_default` | The default key map of the system the test runs on (the Core tests run on all three in CI), and a key map with one saved override | U | L-C9 |

## 6. Stored text and other versions (L-B5)

| Class (project) | Method | Input | Assertion |
|---|---|---|---|
| `StoredRecordCompatibilityTests` (Core for the job journal; App for the recovery review record and the workspace file) | `Baseline_reader_reads_new_<record>` for the job journal's `begin` and `end` records, the recovery review record and the workspace file (not the verification cache, whose key version changed: `VerificationCacheVersionTests`; not the elevation result: its two sides are always one installation, and its reader rejects unknown members on purpose) | A record written by the new writer under `qps-ploc`; a frozen copy of the baseline's record type and reader | The baseline reader finds its fields; each holds English text; no field holds a bracketed pseudo text |
| | `New_reader_reads_baseline_<record>` for the same records and for the verification cache | Record files written by the baseline (checked-in fixtures under `Baseline/records/`) | The record loads; display shows the stored English; a cache entry of the old key version is not used |
| `JournalTitleTextTests` (Core) | `Title_is_stored_in_English_and_as_a_reference`; `Title_renders_in_the_current_language_later`; `Claim_comparisons_hold_after_a_language_change`; `Missing_title_shows_the_untitled_message`; `Nested_undo_title` | A job run under `qps-ploc`, its journal scanned under `en` and under `qps-plocm` | Text; the three comparisons of T-45 return a claim |
| `JournalSummaryStateTests` (Core, Terminal) | `Canceled_while_stopping_writes_the_state_token`; `Old_journal_is_recognized_by_its_English_summary`; `Counts_are_stored_with_invariant_digits` | Journals with and without `summaryState` | The terminal's count of canceled work is equal for both |
| `VerificationCacheVersionTests` (Core) | `Version_6_entries_are_not_used`; `Baseline_key_does_not_find_a_new_entry` (the key that the frozen baseline `KeyOf` computes for a file is not a key of the new cache file); `Cached_text_renders_in_the_current_language` | A baseline cache file; a new one | A cache miss in both directions; text |
| `ElevationResultKindTests` (Platform.Windows) | `Declined_is_a_kind`; `Refusal_text_arrives_with_its_rendering`; `Requester_renders_its_own_language_when_it_has_the_message` | Result files | `RefusalKind`; text |
| `RecoveryReviewRecordTextTests` (App) | `Action_is_stored_as_kind_and_English_phrase`; `Title_text_is_optional`; `Baseline_record_shows_its_stored_action` | Records | Text |
| `SessionRecordTextTests` (App; the edit session record) | `Display_members_are_not_written`; `Baseline_record_with_the_three_display_members_loads`; `Display_texts_are_rendered_from_messages` | A record saved under `qps-ploc`; a baseline record | The file holds none of `DisplayName`, `DisplayContainer`, `DisplayTarget`; text |
| `CapturedDocumentTests` (App) | `Retained_review_is_English_under_a_pseudo_language`; `Review_issues_worded_before_the_capture_are_English_too` (rule R2a: the status was read under `qps-ploc` before the document was built); `Repeated_acknowledgment_in_another_language_is_idempotent`; `Recorded_document_is_shown_under_the_heading_line` | The storage review flow with fixture evidence | No bracketed text and no isolate in the retained file; one report pair; the heading |

**The frozen copies.** Package L-B5 copies them, before it changes a record, from the commit it starts from
(the tip of `main` then; the receipt records the commit), into `tests/FileCat.Core.Tests/Baseline/` and
`tests/FileCat.App.Tests/Baseline/`, each file under the namespace `FileCat.Tests.Baseline` with the header
comment `// Frozen copy of <path> at <commit>. Do not edit.` and the marker `// l10n-file: technical (frozen
baseline copy)`. Copied are, per record, the record type and the smallest reader that turns the file's text
into it, with nothing of the code around them:

| Record | Copied | Reader in the copy |
|---|---|---|
| Job journal | The record types of the `begin` and `end` lines | One static method that deserializes a line with the baseline's serializer options (the recovery scan around it is not copied: what is proved is that the line parses and which fields it fills) |
| Recovery review record | `RecoveryReviewRecord` | The store's load method, reduced to the deserialization call and its options |
| Workspace file | `WorkspaceState` and the types it holds | The same |
| Verification cache | `VerificationCache.KeyOf` only | None: the test computes the baseline's key |

The fixtures under `Baseline/records/` are files that the baseline wrote: the package produces each once with a
small program that links the program of the baseline's commit and writes the records through its own classes, and
adds them in the same commit as the copies.

## 7. Catalogs of real languages (L-D1 to L-D4)

After `BUILD`, release-trait checks use
`dotnet test tests/<project> -c Release --no-build --filter "FullyQualifiedName~<class>&Gate=release" -e FILECAT_GATE_LANGUAGES=<ids>`.
The explicit language list takes priority. With no list use the enabled set, except for L-D6's all-drafts
run with `FILECAT_COMPLETENESS_ALL=1`. Terminal layout uses separate release-trait and ordinary
pseudo-language test methods over the same assertions. For L-D3 pass the one drafted ID and the
width-exception file of §9. The routine CI work and the package suite use `Gate!=release`.

| Class (project) | Method | Assertion | Kind |
|---|---|---|---|
| `GlossaryTests` (Localization; L-D1) | `Tool_reader_accepts_the_file` (`TOOL validate` reports no finding of rule V-02 for `lang/glossary.json`; no schema library is used); `Every_do_not_translate_term_occurs_in_an_English_text`; `Every_term_has_a_form_for_each_registered_language_that_is_not_a_test_language`; `Every_explicit_stem_occurs_in_its_own_text`; `Term_ids_are_unique_and_follow_the_pattern`; `Every_platform_entry_names_a_system` | The file and the source catalogs | U |
| `StyleGuideTests` (Localization; L-D1) | `Common_rules_file_exists`; `Every_registered_language_that_is_not_a_test_language_has_a_style_guide`; `Each_guide_has_every_row_of_the_template` (the first cells of the template's rows, `TRANSLATION_GUIDE.md` §5.0) | `lang/STYLE.md`, `lang/<id>/STYLE.md` | U |
| `DocsLinkTests` (Localization; L-D5) | `Every_relative_link_of_the_two_documents_leads_to_a_file`; `Every_style_guide_is_linked_from_the_translating_document` | `CONTRIBUTING.md`, `docs/TRANSLATING.md` | U |
| `EnglishOnlyTests` (Localization; L-A8) | `Lists_equal_the_projects_that_build_English_only` (the project files that set `FileCatLocalizedCatalogs` to `false`, read as text, against the two lists of `eng/localization/parts.json`); `No_translation_file_exists_for_an_English_only_component` | The project files; `lang/` | U |
| `SecondPassTests` (Localization; L-A8) | `Export_numbers_the_items_and_keeps_IDs_and_English_in_the_key_file_only`; `Export_takes_safety_entries_without_a_valid_line`; `Record_writes_a_line_per_passed_item_in_the_seven_columns`; `Changed_source_contract_or_translation_makes_the_line_stale`; `Rejects_a_wrong_export_unknown_or_duplicate_number`; `Human_safety_edit_requires_a_new_pass`; `Repeated_record_is_a_no_op` | The two verbs over fixture catalogs | U |
| `CatalogCompletenessTests` (Localization; written by L-A8 on fixtures, and binding from L-D6 on) | `No_validation_error` (kind U: `TOOL validate` through the tool's entry point reports no error for the enabled languages); and, kind R, run by the release gate for every language with `"enabled": true` in `lang/languages.json`, or with `FILECAT_COMPLETENESS_ALL=1` for every registered language that is neither English nor a test language: `No_missing_entry` (`stats` counts no message in the state Missing); `Every_variant_formats` (each variant of each message renders with the arguments of `CatalogForTests.Sample` without an exception and without an unfilled placeholder); `Safety_entries_have_a_valid_second_pass_line` (a line of `SECOND_PASS.tsv` whose source-contract and translation fingerprints match the current entry); `Reviewed_language_meets_its_state_rules` (`validate --release`: rule V-15); `Typed_words_are_typeable` (rule V-18). They are release-gate tests and not merge-request tests, because other work adds English messages every day and a language is brought up to date before a release (`TRANSLATION_GUIDE.md` §9.5). An English-only component is left out | The registry file, the translation files, the ledgers | U for the first method (about 20 seconds for eleven languages); R for the others |
| Per-language layout run | `SHOTS <language> … --layout-report` with `--compare-layout` against the English report. On Windows: at 640 × 420 and 1280 × 720, with `--min-size`, and at 1280 × 720 in the theme DOS Commander. On Linux and macOS: at 1280 × 720 (the pseudo-languages carry the other sizes there) | No flag that the English report lacks, outside the places of `UI_AND_PLATFORMS.md` §2.4 | R |
| Per-language terminal run | `FRAMES <language>` (§9): every scenario at 60 × 18, 80 × 24, 120 × 40 and 200 × 60 | Every row has the terminal's width; no hint row lost its required item; no half-cut wide character; every row that names fewer keys than its English row at 60 or at 80 columns has a recorded width exception | R |
| Per-language start | `eng/validation/Measure-Startup.ps1 -A <published folder> -StartCheck <ids>` starts the published application once per language with `--benchmark-startup`, `--ui-language <id>` and a throwaway profile. On Windows and on Linux (under a virtual display) for every candidate; on macOS when a session of the test account is open, and otherwise recorded as not run | The benchmark's file names the language in its member `language` (the UI language at the first frame, main plan §4.13), and the profile's `filecat.log` holds no line of the localization runtime (such a line begins with "Localization: ", main plan §4.4) | R |

## 8. Right to left

### 8.1 Automated checks (L-C5, L-C8), with `qps-plocm`

| Class (project) | Method | Assertion | Kind |
|---|---|---|---|
| `MirroredWindowTests` (App) | `Root_direction_follows_the_language`; `Dialogs_popups_menus_and_tooltips_inherit_it`; `Left_to_right_regions_stay` (theory over `RIGHT_TO_LEFT.md` §2: key bar, path line, command line, viewers, hex views, charts, speed graph, the dock layer); `Panels_keep_their_sides`; `Dialog_buttons_reverse_their_order`; `Scroll_bars_move_to_the_left` (theory: an Avalonia list, and the bars that the file list, the text viewer and the two hex views arrange themselves); `File_list_horizontal_bar_starts_at_the_right`; `Every_text_box_has_a_content_kind` (the main window, the Settings dialog and the Copy dialog; the sweep's check `-Check ContentKinds` covers every other window, kind R); `Path_mask_pattern_command_host_number_and_secret_boxes_are_left_to_right`; `Name_boxes_follow_their_first_strong_character_and_an_empty_one_the_window`; `Quick_search_text_follows_its_first_strong_character`; `Recorded_English_document_is_left_to_right`; `No_text_block_sets_a_physical_text_alignment` (a search of `src/FileCat.App` for `TextAlignment.Left`, `TextAlignment.Right` and their AXAML forms finds them only inside the left-to-right hosts the test lists); `Refusal_message_box_gets_the_right_to_left_flags` (the flags handed to the injected native call of `DesktopAdmission.ShowRefusal`); `Start_up_alert_mirrors` | `FlowDirection` of each named element; arranged bounds. Each test makes its window inside `Loc.UseForTest(qps-plocm)` and calls `LocalizedApplication.ApplyTo` on it | H, all |
| `MirroredDragTests` (App) | `Dock_drop_zones_match_the_left_to_right_case` (`DropAt` over each quarter of a panel); `Tab_drop_index_follows_the_visual_position` (`TabDropAt` across a mirrored strip); `Tab_strip_scrolls_toward_the_edge_the_pointer_is_at` | The logical results of the two test entry points in a mirrored window | H, all |
| `DrawnControlDirectionTests` (Rendering) | Four theories over the drawn controls, by the table below: `Content_is_not_flipped` (render a row with the glyphs "bd", or for the picture view and the speed graph an input that is not symmetric, and compare pixel columns with a left-to-right reference), `Geometry_follows_UiDirection` (file list: the name column is at the right edge; the tiles flow from the right; the path line ends at the right edge), `Hit_test_returns_what_is_under_the_pointer` (pointer positions across a mirrored row), `Selection_and_caret_rectangles_match_the_text`; and `Column_resize_follows_the_pointers_visual_movement` for the file list | Rendered bitmaps and hit-test results | H, all |
| `MirroredKeyTests` (App) | `Left_and_Right_move_visually_in_the_file_list_and_the_tiles` (the panels' tab buttons take no focus, so they have no arrow keys); `Left_and_Right_are_visual_in_menus_tree_views_horizontal_lists_and_sliders`; `Handler_is_still_needed` (in a window without `MirroredKeys`, Right in a mirrored menu bar moves to the menu at the left: when a later Avalonia mirrors the keys itself this fails, which is the signal to remove the handler); `Alt_Left_is_Back`; `Next_tab_is_the_tab_at_the_left`; `Move_panel_left_moves_to_the_visual_left`; `Move_tab_left_moves_to_the_visual_left`; `Tree_expands_with_the_key_that_points_at_its_children` | Focus and state after key events | H, all |
| `MirroredIconTests` (App) | `Mirror_set_holds_exactly_the_commands_of_the_table` (`RIGHT_TO_LEFT.md` §4); `Icon_of_the_set_is_flipped_in_a_right_to_left_language_and_no_other_is` (the drawing's bounds mirrored about the icon's middle) | `CommandIcons` under `en` and `qps-plocm` | U, all |
| `IsolationRenderTests` (Rendering) | `TextBlock_SelectableTextBlock_and_TextBox_show_the_same_order` (the three controls with one isolated text: the glyph runs of each control's text layout are in the same visual order); `Latin_path_in_mirrored_text_keeps_its_order`; `Hebrew_name_in_English_text_does_not_reorder_its_neighbors`; `Number_with_unit_stays_together`; `Arrow_points_from_the_first_operand_to_the_second` (the route message under `qps-plocm`); `Left_side_of_a_pair_is_drawn_at_the_left` (a `sides` message with a Hebrew and a Latin name under `qps-plocm`); `Hebrew_unit_stands_at_the_left_of_its_number` (the four samples of `FORMATTING.md` §9.3, with a fixture Hebrew unit table) | The visual order of glyph runs from `TextLayout` | H, all |
| `HebrewRowTests` (Terminal) | `Worked_rows_give_the_expected_cells` (theory: the five rows of `RIGHT_TO_LEFT.md` §7, with a fixture catalog that holds their texts); `Path_and_number_segments_stay_left_to_right`; `Size_and_duration_segments_follow_their_first_strong_character`; `English_served_and_sides_messages_have_a_left_to_right_base`; `Hint_item_that_begins_with_a_key_keeps_the_key_at_the_left`; `A_long_text_is_cut_at_its_logical_end`; `No_bidirectional_control_reaches_the_frame`; `Row_width_is_exact` | Cell strings of written frames | H, all |
| `TerminalLanguageTests` (Terminal) | The right-to-left methods of §9: shown only with an enabled and recognized allow-list entry or `FILECAT_RTL=reorder` | The language decision; the first frame | H, all |


Which theory of `DrawnControlDirectionTests` has a row for which control:

| Control | Content not flipped | Geometry | Hit test | Selection and caret |
|---|---|---|---|---|
| `FileListControl`, details | Yes | Yes | Yes | Yes (the focus rectangle and the rename box) |
| `FileListControl`, picture tiles | Yes | Yes | Yes | No |
| `PathLine` | Yes | Yes | Yes (a segment) | No |
| `TextViewer`, `HexView`, `HexCompareView`, `CompareTextView` | Yes | No: their content is left to right | Yes | Yes |
| `AnalysisChartControl` and its export | Yes (labels) | No | Yes | No |
| `PictureView`, `SpeedGraph` | Yes | No | No | No |
| `ThemeEffects` | No row: it mirrors with the window and holds no text | | | |

Add `IsolationRenderTests.Adjacent_Hebrew_path_components_keep_root_to_leaf_order` and
`HebrewRowTests.Path_evidence_is_an_atomic_visual_run`. For `C:\אב\גד.txt`, assert root, first component
(U+05D1 U+05D0 in visual cell order), separator, second component (U+05D3 U+05D2), and `.txt` in that
order. Test a slash path with a literal backslash, a clipped path, and an English-fallback sentence in Hebrew.
`BoundaryIsolateTests` checks clipboard, accessible and stored forms with the original logical component order.
`TerminalEvidenceParityTests` compares the original helpers to converted sentence substitutions for a
normalization twin, a trailing space, literal ellipsis and backslash. It asserts no double escape or reorder.

### 8.2 No second escape

`IsolationTests.A_value_cannot_close_the_isolate` (package L-A3) and two scans of what is shown (package L-C7;
kind R). They need no hook of their own: the sweep and the frame run already write every shown text to
`texts.tsv`. `Invoke-LayoutSweep.ps1 -Languages qps-plocm -Check Isolates` fails when a text of the sweep holds
the six characters of an escaped isolate (`\u2066` to `\u2069`: a composed message that was escaped again);
`TerminalScenarioCapture.No_frame_holds_an_isolate_or_an_escaped_one` (Terminal.Tests, run with
`FILECAT_FRAMES_LANGUAGE=qps-plocm`) fails when a frame's text holds one of those sequences or one of the
characters U+2066 to U+2069 themselves, which a terminal must never get.
(As built, the sweep's three checks read `layout.json`, which holds the same texts together with the names, by
`check <name> <report> <English report>` of the picture tool; `LayoutReportTests.Checks_find_names_and_access_keys_that_are_wrong`
tests them.)

`BoundaryIsolateTests` (App.Tests; package L-C7) proves the places where isolates are removed, under
`qps-plocm` with isolation on: `Clipboard_text_holds_no_isolate` (a copied notification, a copied report
line, a copied path sentence, through `TextClipboard` with an injected clipboard);
`Saved_report_holds_no_isolate` (theory over the report builders that `ReportLanguageLineTests` lists);
`Html_report_holds_bdi_elements_and_no_isolate`; `Log_line_holds_no_isolate`;
`Name_set_from_a_visible_text_holds_no_isolate_and_no_marker` (`AccessibleText.From`);
`Name_derived_from_a_controls_own_text_holds_no_isolate` (a button and a text block whose text holds an
isolated value: `IsolateFreeNames`); `Accessible_roles_are_rendered_without_isolates`.

### 8.3 What is deliberately not mirrored

`MirroredWindowTests.Left_to_right_regions_stay` is the test of the list in `RIGHT_TO_LEFT.md` §2 and §9 (file
contents keep their rendering).

### 8.4 Checks that need a Hebrew reader (gate G-RTL-HE, kind M)

Part of Hebrew's review (package L-D4 for Hebrew), not of the code's acceptance. The reviewer works through:

1. Sentences with a Latin file name, a path, a number with a unit and a key name read naturally, and punctuation
   sits at the correct end (20 messages of the sample set in `TRANSLATION_GUIDE.md` §8.5).
2. Quotation marks and the abbreviation marks (U+05F3, U+05F4) are the right characters.
3. The mirrored main window, Settings, a copy dialog and the Operations view look like a native Hebrew application:
   alignment, icon sides, the order of buttons.
4. Access keys are usable on a Hebrew keyboard.
5. In a text box with Hebrew text, the caret keys and the selection behave as known limitation K-11 says, and
   the reviewer judges whether that is acceptable for the release notes' wording.
6. In a terminal that passes §12's check: a page of Hebrew text is in the right visual order, and a row that mixes
   Hebrew and a path is readable.

## 9. Terminal

The terminal has no screenshot tool of its own; its pages are captured in memory, through `TerminalFrame`, by a
harness in the terminal test project (package L-A9): `TerminalScenarios.cs` lists the scenarios (a page reached by
keys from a fixture session with fixed sample folders; the 62 scenarios and 35 pages of experiment EX9 to start
with, and every conversion package of the terminal adds the pages of its part), and `TerminalScenarioCapture` runs
them at 60 × 18, 80 × 24, 120 × 40 and 200 × 60. With `FILECAT_FRAMES_OUT` set (the short form `FRAMES` of main
plan §7.1) it writes each scenario's cell grid and the list of texts handed to the frame, with the count of those
without the pseudo-language's brackets; without it, it only asserts that every scenario draws.

**The first scenarios** (`tests/FileCat.Terminal.Tests/TerminalScenarios.cs`, package L-A9) are the 62 of EX9
[EX9-T: the probe's list]. The fixture session has two temporary folders. The left one holds `alpha01.txt` (60 lines),
`bravo02.md` (8 lines), `charlie03.log` (200 lines), `notes07.txt` (3 lines),
`a-very-long-file-name-that-must-be-cut-in-the-middle-of-its-row-0006.txt` (2 lines), `data04.bin` (768 bytes),
`echo05.zip` (the entries `a01.txt`, `b02.txt` and `sub03/c04.txt`), and the folders `dir01` (two files) and `dir02`
(one file); the right one holds changed copies of `alpha01.txt` and `data04.bin`, with `other08.txt` (9 lines) and `dir01` (one file), because
`file-diff`, `file-diff-binary` and `compare-run` need two sides. The files' content is digits and punctuation only, so that file content on
the screen is never taken for interface text. Each scenario starts on the left panel, moves the cursor to the row it
names, presses its keys and is captured when the session is idle. "Type" is a typed character, everything
else a key.

| Scenario | Cursor on | Keys |
|---|---|---|
| `panels`, `panels-folder`, `panels-long-name` | `alpha01.txt`; `dir01`; the long name | none |
| `panels-marked` | `alpha01.txt` | Insert, Insert |
| `panels-long-listing`, `panels-brief-listing` | `alpha01.txt` | Alt+T; Alt+T twice |
| `panels-quick-view`, `panels-quit-pending`, `panels-unmark-message` | `alpha01.txt` | Q; Ctrl+Q; U |
| `help`, `help-page2`, `help-search` | | F1; F1 then PageDown three times; F1 then type `/` |
| `actions` | `alpha01.txt` | C |
| `delete-review`, `delete-permanent-review` | `alpha01.txt` | F8; Shift+F8 |
| `copy-review`, `copy-review-marked` | `alpha01.txt` | F5; Insert three times, then F5 |
| `move-review`, `rename` | `bravo02.md` | F6; F2 |
| `create-folder`, `create-file` | | F7; T |
| `viewer`, `viewer-search`, `viewer-go-to` | `alpha01.txt` | F3; F3 then type `/`; F3 then type `:` |
| `hex-view`, `quick-view-binary`, `file-diff-binary`, `hex-edit` | `data04.bin` | Alt+F3; Q; I; X |
| `search-form`, `search-results` | | F; F then Enter |
| `compare-form`, `compare-run` | | type `=`; type `=` then Enter |
| `file-diff` | `alpha01.txt` | I |
| `disk-usage` | | D |
| `properties`, `properties-folder`, `permissions` | `alpha01.txt`; `dir01`; `alpha01.txt` | A; A; A then M |
| `theme`, `key-capture` | | F1 then T; F1 then K |
| `command-line` | | type `;` |
| `archive-panel`, `archive-extract-review`, `archive-as-file-copy`, `unpack-review` | `echo05.zip` | Enter; Enter, Down, F5; F5; Alt+F9 |
| `pack-review` | `alpha01.txt` | Alt+F5 |
| `registry-panel`, `registry-evidence` (Windows) | | Ctrl+L, Ctrl+U, paste `reg:`, Enter; the same, then Home, A |
| `sort`, `filter`, `location`, `mark-mask`, `panel-find` | | O; type `/`; Ctrl+L; type `+`; S |
| `quit`, `operations`, `hotlist`, `working-sets`, `retained-edits`, `hex-recovery`, `undo` | | F10; F12; type `'`; W; E; Y; Ctrl+Z |
| `checksums`, `link-review` | `alpha01.txt` | H; Alt+F6 |
| `bulk-rename` | `alpha01.txt` | Insert, Insert, M |
| `counts-0`, `counts-1`, `counts-2`, `counts-3`, `counts-4`, `counts-6` (package L-C12) | `alpha01.txt` | Insert pressed that many times |
| `language`, `language-read-only` (package L-C1) | | C, then the row "Language…", Enter; the same in a session that `ProcessAuthority.Assume(true)` makes elevated |

A scenario whose page exists on one system only is skipped elsewhere and recorded as Not applicable there.

**The scenarios the conversion adds.** A page kind is a member of the enumeration `LocalTerminalSession.Page`,
which has 103 members at the baseline [code]; the first scenarios reach 35 of them [EX9]. The harness records,
for each scenario, the page kind the session shows when it is captured. Each of L-B12, L-B13 and L-B14 adds,
for every page kind that a file of its part draws and that no scenario reaches yet, either a scenario or a
line in `tests/FileCat.Terminal.Tests/scenario-skip.txt` (the member's name, a tab, one of the reasons below).
A page kind gets a line, and no scenario, only when a fixture session of two temporary folders cannot open it:

| Reason | Page kinds it covers |
|---|---|
| `device` | Pages that need a portable device or a raw disk (the `Mtp…` members, `DeviceScanReview`, the recovery pages) |
| `server` | Pages that need a server connection (the `Remote…` members) |
| `registry` | Registry pages that would change the machine's Registry or need a key outside the session's own test key (on Windows the review pages are reached with a key that the scenario creates under the current user's `Software\FileCat.Tests` and removes) |
| `elevation` | Pages that only an elevated or root session shows |
| `platform` | A page of another system, on the system the run is on; it needs a scenario on its own system |
| `transient` | A page that is shown only while work runs and that a fixture cannot hold still (`Capturing`, `Comparing`, `HexSaving`, `DiskUsageExporting`, `ArchiveOpening`, `HexRecoveryApplying`) |

For a skipped page the analyzer's zero for its file is the proof that it is converted, and the receipt of the
package lists the lines it added. **Files a run writes** into the folder of `FILECAT_FRAMES_OUT`: per scenario and
size the cell grid, `<scenario>-<width>x<height>.txt` (one line per row, UTF-8); and `texts.tsv`, one line per
text that was handed to the frame, in the form of §5.1. Until a page is converted its texts are strings and
so of the kind `data`; the check of the conversion packages therefore reads the bracket column and the units
file, not the kind. The run prints `texts: <n>, interface texts without brackets: <n>`. The harness sees the texts
through `TerminalFrame.PutObserver` (`internal static Action<TerminalPutRecord>?`, with `readonly record struct
TerminalPutRecord(int Row, int Column, string Text, bool IsLocalizedText)`; it is held in an `AsyncLocal`, so
parallel tests do not see each other's frames, and it is null in the product). Package L-A9 adds it for the
`string` overload of `Put`, the only one at that time; package L-B12 calls it from the new `LocalizedText`
overload with `IsLocalizedText` true.

**As built by package L-A9.** These points complete the description above:

- **A scenario names the page kind it reaches**, and the run fails when another page shows. Two pages differ on Linux and macOS (`permissions`,
  `retained-edits`); `disk-usage` stays on the panels in a process with an administrator's rights, to which FileCat refuses the analysis with a message.
- **When a page is captured.** The panels are listed, no work is left, and the page has not changed for 120 ms. A second passes on the
  session's clock before each key, because a page takes no answer in its first moments; the clock stands still while the four sizes are captured.
- **Two runs can be compared.** Each scenario's session has a temporary folder with the same name in every run, the regional format is
  en-US, for the numbers as well. What the file system assigns still differs: file IDs and the times of `properties` and `permissions`.
- **Cost.** Eight sessions run at a time on threads of the test's own: one run takes 8 to 9 seconds on the workstation.
- **Further files of a run:** `scenarios.tsv` (scenario, `captured`, `failed` or `not applicable`, the page kind, the pages under it, the milliseconds) and
  `summary.txt` with the two totals. The frames hold paths and account names of the computer, so they are never committed.
- **A place in `texts.tsv`** is `<row>,<column>` with numbers from 0. A paste is the session's `OnPaste`, which the terminal host calls for a
  bracketed paste.

| Class (project) | Method | Assertion | Kind | Package |
|---|---|---|---|---|
| `TerminalScenarioCapture` (Terminal) | `Every_scenario_draws_at_every_size` (in English; with `FILECAT_FRAMES_LANGUAGE` and `FILECAT_FRAMES_OUT` it writes the grids and text lists of that language) | No exception; every row has the terminal's width | H | L-A9 |
| `HintRowTests` (Terminal) | `Splits_at_runs_of_two_or_more_spaces`; `Pairs_joined_by_single_spaces_are_one_item`; `Item_key_is_the_chord_of_its_first_key_segment`; `Keeps_the_Escape_item_at_every_width` (every message of the role `hint` in the catalog at the time of the run, every variant and step, rendered with `CatalogForTests.Sample`; widths 20 to 200; `en` and `qps-ploc`); `Escape_is_found_anywhere_in_an_item` (the row `{i}/{esc} Back`); `Keeps_the_last_item_of_a_row_without_Escape`; `Adds_items_from_the_left_while_the_required_items_still_fit` (step 4 of `UI_AND_PLATFORMS.md` §5.2: at a width that holds the required items and two more, the first two items of the row are shown, not the two before the Escape item); `Required_items_alone_are_cut_at_the_width`; `FitKeys_takes_the_first_step_that_fits_and_the_last_when_none_does`; `A_list_of_one_step_is_shown_as_it_is`; `Glues_a_key_to_its_label`; `Key_chips_come_from_key_segments` (in a row under `qps-ploc`, whose labels are bracketed and whose arrow keys are symbols, exactly the key segments are painted as keys; in the fixture row `{end} End` the label "End" is not) | Items; the fitted row; painted roles | H | L-B12 |
| `TerminalHostRouteTests` (Terminal) | `Taken_key_shows_the_key_name_of_its_route`; `Taken_key_without_a_route_shows_the_menu_message`; `Row_width_is_measured_with_routed_key_names`; `Quit_sentences_select_by_QuitRoutes` (the four members; the English texts equal what `TerminalHost.Advertise` made of the same sentences at the baseline, kept as `Baseline/advertised-texts.tsv`, which the package writes before it removes the rewriting); `Two_keys_for_one_action_show_each_distinct_name_once` | Frames and texts of a session with an injected host | H | L-B12 |
| `ReviewKeysTests` (Terminal) | `Each_of_the_five_rows_has_both_members`; `Details_rows_say_List_where_review_rows_say_Cancel` (English, against the baseline's two forms) | The five selector messages of T-37 | U | L-B12 |
| `TypedWordTests` (Terminal) | `UI_language_word_and_English_word_are_accepted`; `Input_is_trimmed_and_normalized_to_NFC` (the word typed with a combining mark); `Word_without_its_diacritics_is_refused`; `Another_word_is_refused`; `Or_form_is_shown_only_when_the_two_words_differ`; `Label_shows_the_UI_language_word_only`; `PLAIN_is_the_same_in_every_language` | `TypedWords.Matches` and the session's word pages under a fixture catalog whose word for `Delete` is "löschen" (`MessageTable.ForTest`) | U, H | L-B12 |
| `WideTextTests` (Terminal) | `Rows_have_the_terminal_width_in_qps_ploca`; `No_half_wide_character_at_a_cut`; `Columns_align_with_wide_headers`; `Pad_helpers_count_cells` | Cell grids | H | L-C8 |
| `TerminalLanguageTests` (Terminal) | `Non_UTF8_terminal_shows_English_with_the_notice`; `Ascii_glyph_tier_shows_English_with_the_notice`; `Right_to_left_needs_an_enabled_entry_that_is_recognized` (theory: Windows Terminal and VTE 0.58, each with its flag passed and not passed; VTE below 0.58); `Right_to_left_is_English_through_SSH_in_a_multiplexer_and_beside_another_terminals_variable` (theory: each variable of conditions 2 and 3 of `UI_AND_PLATFORMS.md` §5.5); `FILECAT_RTL_reorder_shows_and_escape_refuses_and_another_value_is_ignored`; `Elevated_session_does_not_read_FILECAT_RTL`; `Cyrillic_language_in_an_ambiguous_wide_terminal_keeps_its_language_and_shows_the_notice_once`; `Decision_reads_nothing_the_terminal_answers_later`; `OpenProfile_is_called_after_the_look_is_started`; `Start_notice_appears_once_stays_until_a_key_and_is_English`; `At_most_one_start_notice_applies` | The pure overload of `TerminalLanguage.Reason` with an environment function, the two modes and a set of checked terminals; and the first frame of a fixture session | U, H | L-C8 |
| `TerminalLayoutReportTests` (Terminal) | `Records_a_cut_text_with_and_without_the_cut_mark`; `Records_the_step_a_row_took`; `Records_a_wrapped_text_and_its_rows`; `Rule_follows_the_role_and_the_safety_mark`; `Comparison_lists_what_English_shows_whole_and_the_other_language_cuts`; `A_record_without_its_twin_is_unmatched` | The report of fixture pages | H | L-C8 |
| `TerminalPseudoLayoutTests` (Terminal) | `Every_hint_row_keeps_its_required_item` (60 × 18, 80 × 24, 120 × 40); `Every_hint_row_takes_a_step_that_fits_at_80_columns_or_has_a_width_exception` (for a pseudo-language the exceptions are the rows whose English last step is wider than the limit of `CATALOG_FORMAT.md` §5.5, which the test computes from the English catalog; for an enabled language they are the entries with the comment `# Width exception:`, which the gate's run lists first with `TOOL validate --language <id> --width-exceptions <file>` and names to the test in `FILECAT_WIDTH_EXCEPTIONS`); `No_text_of_rule_T_L4_is_cut_that_English_shows_whole` (80 × 24 and 120 × 40); `Every_cut_ends_with_the_cut_mark`; `No_record_is_unmatched`, for `qps-ploca`, `qps-plocm` and every enabled language | The terminal layout report of the scenario pages against the English run (`UI_AND_PLATFORMS.md` §5.10) | H for the two pseudo-languages (measured in EX9: one run of the 62 scenarios at four sizes takes 70 to 73 seconds in memory); R for the enabled languages (about a quarter of an hour for eleven) | L-C8 |
| `TerminalNumberTests` (Terminal) | `No_number_is_formatted_outside_Fmt` (the regular expression `ToString\("N\|:N\d?\}\|UseInvariantNumbers`, searched in `src/FileCat.Terminal/**/*.cs`, finds nothing); `Regional_separator_is_shown_on_UTF8_and_is_a_space_on_ASCII_terminals`; `Ascii_session_maps_the_three_characters_everywhere` (U+00A0 and U+202F become a space and U+2019 an apostrophe in every text of FileCat that the frame writes in an ASCII session); `Ascii_session_escapes_the_three_characters_of_a_name` (a file's name shows what it holds) | Sources; frames under a regional format with a no-break separator | U, H | L-B14 |
| `LayoutTwinTests` (Terminal) | `Twin_triggers_its_command_on_a_page_of_letter_commands` (theory: every pair of the three tables; on the panels page the twin of "c" opens the actions list); `Twin_in_a_text_field_on_key_capture_or_in_vi_keys_is_text`; `UI_language_table_is_tried_first`; `No_character_has_two_twins_in_one_order`; `Twins_are_letters_only` | Key events in a session over the fixture registry, whose `ru`, `uk` and `he` entries hold the twin tables of `UI_AND_PLATFORMS.md` §5.4 | H | L-C9 |
| `LanguagePageTests` (Terminal) | `Page_lists_System_default_English_and_the_enabled_languages`; `Action_is_absent_without_a_second_language`; `Enter_stores_the_focused_item_and_Escape_changes_nothing`; `Stored_item_chosen_again_writes_nothing`; `Shows_the_restart_sentence_with_the_quit_key`; `Failed_write_shows_the_sentence_on_the_status_row`; `Elevated_session_shows_the_page_read_only_with_its_sentence`; `Offer_row_is_shown_once_and_recorded_for_the_terminal_only`; `Disabled_stored_language_gives_its_notice_once`. Added by L-C8: `Lists_a_language_by_its_endonym_where_the_terminal_can_show_it_and_by_its_English_name_with_the_reason_elsewhere`; `No_offer_for_a_language_the_terminal_cannot_show` | Frames; the file | H | L-C1, L-C8 |
| `TerminalEntryLanguageTests` (Terminal) | `Option_is_accepted_with_elevated`; `Option_is_removed_before_the_second_parse`; `Usage_names_the_option` | Parse results | U | L-A4 |
| `TerminalGuiTextAuditTests` (Terminal) | `No_Terminal_Gui_dialog_types_are_referenced` | The type-reference tables (read with `System.Reflection.Metadata`) of `FileCat.Terminal.dll` and of the three managed host assemblies hold no reference to `Terminal.Gui`'s `Dialog`, `MessageBox`, `FileDialog`, `OpenDialog`, `SaveDialog`, `Wizard`, `MenuBar` or `StatusBar` (a base type is a type reference too). The test has no exception list: a reference fails it | U | L-C2 |
| `ConsoleTextTests` (Localization) | `Redirected_output_without_a_console_is_UTF8_without_BOM`; `Redirected_output_with_a_console_uses_its_code_page_when_the_text_survives` (code pages 852 and 1251 with Czech and Russian text); `Redirected_output_with_a_console_is_English_when_it_does_not` (code page 437 with Russian text); `Code_page_65001_gets_UTF8`; `Right_to_left_language_prints_English`; `Non_UTF8_Unix_locale_prints_English_in_ASCII`; `Several_lines_get_one_decision_and_the_systems_line_end`; `Piped_child_output_is_UTF8_without_BOM` (the probe program's mode `console qps-ploc`, read back from a pipe, on Windows without a console and with the code pages 437 and 65001; on Unix also with the locale C); `Console_target_is_wide`; `UTF8_Unix_locale_prints_the_language_of_the_interface`; `What_only_a_window_needs_does_not_reach_the_console`; `Stream_is_flushed_before_the_write`; `Closed_stream_is_ignored`; `Unix_locale_is_the_first_that_is_set` | The pure `ConsoleText.Encode` with a `ConsoleState`, over fixture catalogs; for the last method a child process | U; the child-process method on every system | L-C10 |

L-B12 `TypedWordTests` covers all 13 actions under `UI_AND_PLATFORMS.md` §5.6. Assert the exact English
aliases, preserved whitespace rules, NFC matching of localized letters, invariant tokens and refusal of a
cross-action collision (including a localized form colliding with an English alias). Drive the Archive Add
move and move-and-replace paths, both remote edit commit actions and the remote trust and change prompts.
Verify that wrong verbs and wrong keys leave the pending state unchanged. Include the two Sync prompts in
sequence and the distinct Finish and Rollback routes. The package whose file contains the action retains
these checks when it converts the rest of that file.

## 10. Accessibility

| Class (project) | Method | Assertion | Kind |
|---|---|---|---|
| `AccessibleNameTests` (App; L-C7) | `Names_hold_no_isolate_and_no_access_key_marker`; `Every_baseline_name_still_exists` (against `tests/FileCat.App.Tests/Baseline/automation-names.txt`: one line per distinct name, the picture's ID, a tab and the name, sorted. Package L-A9 writes it from the `name` members of its English sweep at the commit before Stage B; a package that changes an English name by a listed rule changes the line. The test asserts, in English, that each name of the pictures `main`, `cmd-app.settings` and `cmd-file.copy` is still the name of a control in that window); `Names_are_translated_under_a_pseudo_language` (every name is bracketed or is user data); `Announcements_come_from_the_catalog` | The automation tree of the main window, the Settings dialog and the Copy dialog | H |
| The first and the third assertion over every picture of the sweep | `Invoke-LayoutSweep.ps1 -Check Names` (§5.1) | Every window, dialog and menu the sweep reaches | R |
| `AccessKeyTests` (App; L-C7) | `Pseudo_language_keeps_the_English_access_keys_and_adds_no_duplicate` (the main menu, the Settings dialog and the Copy dialog: a duplicate that English has today is left alone, rule V-10, so the test compares with English; `-Check AccessKeys` does the same for every other menu and dialog, kind R; and V-10 checks every group of every translation at build time); `Fixture_translation_shows_its_own_distinct_keys`; `Chinese_form_shows_the_Latin_letter_in_parentheses`; `Text_with_a_marker_reaches_Avalonia_through_the_formatter_alone` (a marked message read in AXAML and one set in code both carry their marker; the same message in a terminal process has none) | Under `qps-ploc` and with fixture catalogs | H |
| `AccessKeysTests` (Localization; the macOS method is L-C7's) | `MacOS_strips_the_Latin_letter_in_parentheses_and_keeps_a_marked_letter` | The internal overload of `AccessKeys.ForAvalonia` | U |
| `AccessKeyRenderTests` (Rendering; L-C7) | `Marked_character_is_underlined` | A menu and a button drawn with Skia after Alt is pressed | H |
| Screen readers (gate G-EX8) | First: on Windows, a German UI with an English regional format and the reader's automatic language switching on and off (FileCat reports the regional format's language, known limitation K-6). Then NVDA and Narrator (W), Orca (L), VoiceOver (M), with German and Hebrew UI text on an English system and the reverse | The checklist of §12 | M |

## 11. Elevated processes and native programs

L-A4 `LanguageSelectionTests` verifies the admission slots of main plan §4.7.1 on already parsed vectors. L-B16
`NativeTextTests.Native_and_managed_slots_agree` uses ordinary quoted values with spaces, quotes and trailing
backslashes, both spellings, empty values, duplicates, the end-of-options marker and the three native entry
roles. The expected language and forwarded arguments come from an independent fixture table. The suite compares
Windows CRT and bootstrap behavior for their respective entry points and requires protocol worker arguments
to remain byte-for-byte unchanged. No elevation is needed for these fixtures.

### 11.1 Rules, with the authority injected (L-A4)

`LanguageSelectionTests.Elevated_ignores_environment_file_and_system_list` (the pure rule; a child process cannot
be made elevated in a test), `LanguageChoiceFileTests.Elevated_process_neither_reads_nor_writes` (with
`ProcessAuthority.Assume(true)`),
`AdministratorWindowArgumentsTests` (App: `Start_info_carries_the_language_ID`; `No_other_option_of_the_ordinary_window_is_passed`),
`ElevationBrokerArgumentsTests` (Platform.Windows: `Arguments_carry_the_language_ID`;
`Helper_parses_the_optional_pair`; `Helper_runs_in_English_for_an_ID_that_is_not_registered`: the pair parses
whatever its value is, `Loc.Start` ignores an unknown ID, and the operation is not refused).

### 11.2 Real elevation (gate G-EX2-ELEV, kind N)

On a checkpointed Windows virtual machine that is not a CI runner, with a test build: the administrator window
opened from a `qps-ploc` window is in `qps-ploc`; `FILECAT_UI_LANGUAGE=qps-plocm` set in the account's environment
does not change the administrator window or the helper's consent window; the helper's consent window opened from a
`qps-ploc` window is in `qps-ploc`; a second administrator account approving the prompt sees the same language. On
the Linux virtual machine: `sudo filecat-tui-admin` is English; with `--ui-language qps-ploc` it is `qps-ploc`;
`LANG`, `LANGUAGE` and `FILECAT_UI_LANGUAGE` do not change it.

### 11.3 Native tables (L-B16)

`NativeHeaderTests` (§4.4), and `NativeTextTests` (`tests/FileCat.Localization.Tests`): for each native program
a test that builds it with a fixture catalog and runs it with a refused start (`--ui-language qps-ploc`,
`--ui-language qps-plocm` and none). The methods are `Refusal_is_in_the_selected_language`,
`Unknown_language_gives_English`, `Placeholders_are_filled_and_a_short_buffer_cuts_at_a_character`,
`Right_to_left_language_adds_the_two_message_box_flags` and `Console_launcher_prints_English_for_a_right_to_left_language`.
The two Windows launchers that show a message box are built for this test with the compile definition
`FILECAT_TEXT_TEST`, under which `Refuse` writes to standard error its flags as a hexadecimal number, a tab and
its text (package L-B16 adds the definition; release builds never set it); the console launchers' text is read
from standard error. Kind U on the system of each program (the test builds the program into a temporary folder
and runs it from there with a start that it refuses, which every one of them does outside its installed
place). What the installed programs show from their installed place, in an installed language, is part of gate
G-EX11-COMPILE (§12), not a test of this package.

## 12. Platform checks and gates

Machines by role: **the workstation** (Windows 11, the owner's: unelevated, per-process settings only); **the
Windows VM** and **the Windows 10 VM** (checkpointed, not runners); **the Linux VM** (Ubuntu) and **Fedora VMs**
(GNOME and KDE); **the Mac** (also a runner: check for a job first; GUI checks need an interactive session of a
test account, never the owner's); **containers and WSL distributions** made for a check and removed afterwards.

Each gate: what is checked, where, the default the implementation applies until the gate has run, and what a
different result changes. A gate is Passed only by its recorded run.

| Gate | Check | Where | Default until then | A different result means |
|---|---|---|---|---|
| G-EX2-ELEV | §11.2, and in the helper's consent window (task dialog and message box) a path with a Hebrew folder keeps its order | Windows VM, Linux VM | The design does not depend on what survives elevation: elevated processes use the argument or English | If the argument does not arrive through UAC or the launcher: stop L-A4 for a plan revision |
| G-EX2-GUI | The language list a GUI session gives FileCat: a Finder start with a per-application language; GNOME and KDE sessions with two languages configured; the Snap and the AppImage | Mac, Fedora VMs, Linux VM | The sources of main plan §4.7.2 | A session that exposes its list elsewhere (for example only through the accounts service) gets one more source in `SystemLanguages.Unix.cs`; no other change |
| G-EX10-STRERROR | Whether `strerror` text is localized inside FileCat on a system with message catalogs | Linux VM with a German locale generated, Mac | Foreign text may be in any language; it is a quoted detail | Nothing changes |
| G-EX4-FONTS | What EX4 could not judge headless: legibility of Chinese and Hebrew at FileCat's compact sizes on real screens, read by people who read them; the macOS application's real interface font; Ubuntu with Noto CJK installed; a KDE session; the weight of the Hebrew face on Fedora (EX4 measured the fallback fonts on Windows, Ubuntu without Noto CJK, Fedora with and without the Noto packages, and macOS) | Each system; a package installs only in a container or a checkpointed VM | The fallback table of `UI_AND_PLATFORMS.md` §2.6 | A family that renders wrong glyph forms for Simplified Chinese is moved behind a better one in that table |
| G-EX5-TERMINALS | One row per terminal of `UI_AND_PLATFORMS.md` §5.8. With a test build, started as `filecat-tui --ui-language qps-plocm` with `FILECAT_RTL=reorder` in its environment (the variable is what lets the language show while the terminal is not in the allow-list), then with Hebrew once its catalog exists: a panel page, a hint row and a row that mixes right-to-left text with a path and a number are in the right visual order, also after scrolling and resizing; Chinese and Cyrillic pages keep their columns. The judge needs no Hebrew: the run uses the scenario pages, and the terminal's screen must show, cell for cell, the grid that `FRAMES qps-plocm` wrote for the same scenario and size (the person compares the two, or a script compares: `eng/validation/terminal-cells` photographs GNOME Terminal and finds in each cell the character that filecat-tui wrote there, on its own pages at two sizes, scrolled and resized). A terminal that reorders the cells itself shows another order and fails | Each system; package L-C8 runs the Windows Terminal row on the Windows VM and the VTE row on the Linux VM | The allow-list `TerminalModes.CheckedForRightToLeft` holds the terminals whose row has passed (`Vte` since L-C8): in every other one filecat-tui is English for a right-to-left UI language | A terminal whose row passes is entered in the allow-list; one whose row fails stays English there |
| G-EX5-CONSOLE | Localized `--help` in a Windows console window with an OEM code page; redirected to a file; piped to `more`, `findstr` and both PowerShell editions, with a code page that holds the language and with one that does not | Windows VM | The rules of `UI_AND_PLATFORMS.md` §5.7 | If `WriteConsoleW` output is wrong in the classic console host for a script: that script's languages print English there. If a consumer decodes a pipe otherwise than by the console's output code page: redirected text is English on Windows |
| G-EX6-KEYS | The layouts and input methods of `EXPERIMENTS.md` EX6: shortcuts, AltGr, dead keys, quick search with composition, access keys, terminal letter commands | Windows VM, Linux VM, Mac, with layouts added in a checkpointed session | The rules of `UI_AND_PLATFORMS.md` §3 and §5.4 | A failed layout twin is corrected in `lang/languages.json`. Record K-13's four physical-key cases and the observed character. A competing printable chord or a failed composition rule stops its package for an explicit design revision. |
| G-EX7-MAC | The application menu, the open and save panels and the displayed name in a signed bundle with localizations | Mac, interactive | Known limitation K-2 | If the panels stay English: recorded as a limitation; no design change |
| G-EX8 | Screen readers read translated names and announcements; voice and order in a mirrored window | Windows VM (NVDA, Narrator), Linux VM (Orca), Mac (VoiceOver) | Known limitation K-6: the screen reader's voice must match the UI language | If a reader switches voice wrongly because of the regional format: recorded in the release notes |
| G-EX9-NATIVE | The real window, picker and system-owned dialog checks of [DIALOG_COVERAGE.md §5](DIALOG_COVERAGE.md#5-native-checks-and-their-defaults) at 150 % and 200 % scaling | Each system, with the supported routes for that OS | The headless reports decide measured FileCat layout. System-owned routes use their listed defaults while open. | Apply the layout rules to native-only FileCat findings. Record system-owned behavior under its native ID. |
| G-EX11-COMPILE | The installers run (that the two scripts compile is proven by CI in every whole-matrix run from package L-B16 on): Hebrew pages are right to left; detection, `/LANG`, the uninstaller's language, a silent install, the name in the installed-apps list, the shortcut of another language removed on a second install | Windows VM | `UI_AND_PLATFORMS.md` §7 | A language whose installer pages are wrong is left out of `[Languages]` until fixed |
| G-EX12-GUI | Finder shows the localized name; the launch guard and the seal accept the bundle with `.lproj` folders; what macOS does with its own parts of the window when the bundle declares a right-to-left language while FileCat is English | Mac | Declared localizations; a right-to-left language is declared only when Reviewed | If the launch guard rejects the bundle: stop L-C11. If macOS leaves its own parts left to right for an English FileCat: a Preview right-to-left language may be declared like the others |
| G-EX13-GUI | GNOME Software and KDE Discover show the translated summary; menus show `GenericName` and `Comment` | Fedora VMs | The generated files | If a store ignores `xml:lang` for our component: recorded; no change |
| G-POLKIT | Per language to be admitted: exercise both messages with a disposable presentation-only fixture. Give it the same four detail keys in broker order and a total of 1,024 UTF-8 bytes, excluding terminators. Every detail is nonempty and within the broker's individual buffer. The GNOME and KDE agents must show all four details under each localized question, including the last line. | Fedora VMs (GNOME and KDE), with the policy generated by `--admit`. Use the fixture in the procedure below. | The polkit policy holds no element of that language: the prompt's sentence is English | A language whose prompt is cut keeps the English sentence; its message gets a lower `max` and is checked again |
| G-RTL-HE | §8.4 | A Hebrew-reading reviewer | Hebrew ships as Preview on the automated checks of §8.1 to §8.3 (in filecat-tui only in terminals whose row of G-EX5-TERMINALS has passed); it becomes Reviewed only after this gate | A defect is fixed by the rules of `RIGHT_TO_LEFT.md`; one that cannot be fixed before a release sets Hebrew to `enabled: false` for that release |
| G-RTL-TITLEBAR | The native title bar and caption buttons in a mirrored window | Windows VM, Linux VM, Mac | Known limitation K-5: the title bar follows the system | Nothing changes |
| G-STORE | The Store accepts declared package languages with listings | Stage W, the owner | `en-US` only | Stage W decides |

Checks that are not gates: `desktop-file-validate` and `appstreamcli validate --no-net` on the generated files
run in two places. The packaging script runs them on what it packages, as today. And two methods of
`SystemFilesTests` run them on the files generated from the fixture registry: these are kind L; on Windows and
macOS they are reported as not applicable, and on Linux they fail, with the two package names in the message,
when a validator is missing, so that a Linux run cannot pass without them (the image of the CI job that runs
`L10N-TESTS` on Linux has both). `plutil -lint` and `codesign --verify --deep --strict` run on the bundle
(macOS), and the installer's `/LANG` list is read from a compiled `Setup.exe` (Windows, part of
G-EX11-COMPILE until that has run once).

The G-POLKIT fixture uses a dummy prompt action in a disposable profile for each agent. It presents only
qualification text and cancels without applying any change. Use leading newline in each detail as in the
broker. Use requester `\nRequester UID 1000`, a `\nTarget ` line padded with ASCII path components to 512
bytes, and `\nScope: Object only` for scope. Use the remaining bytes for newline-separated ASCII change lines
ending with `\nLast detail: MODE 0644`. For the long-line case put the remaining padding in the first change
line. For the multiline case distribute it across eight change lines. Use fixed strings and assert via UTF-8
byte count that all four fields together total exactly 1,024 bytes and fit their buffer capacities (35, 512,
109 and 768 content bytes). Test both templates and record the full last line and screenshots in both agents.
The English policy remains the fallback if a language cannot be qualified.

## 13. Start-up, memory and size (L-A6)

| Check | How | Budget (main plan §4.13) | Kind |
|---|---|---|---|
| The mechanism: time to first frame, desktop, English UI | `eng/validation/Measure-Startup.ps1 -A <merge base> -B <head> -Pairs 40` once per merge request of Stages A to C, on the reference machine, with published ReadyToRun builds; the ledger keeps the sum of the median paired differences | The sum is at most +25 ms, or +5 % of the reference commit's median if that is more | R |
| The same against the reference commit of L-A6 | The same script with the Stage B close-out commit, and with each release candidate, against that commit published the same day | Reported with the sum; not gated, because it includes other work | R |
| A language: time to first frame | The same script with one build and `-LanguageA en -LanguageB <id>` for `de`, `ru`, `zh-Hans`, `he` | +10 ms | R |
| Private bytes at the first frame | The same runs | The sum is at most +8 MB | R |
| Start cost in the terminal; lookup and format cost | `eng/validation/Measure-Lookups.ps1`, which publishes `tests/FileCat.Localization.Benchmark` ReadyToRun and runs it (main plan §4.13 gives the program and its output): `startMs` plus `first600Ms`; `lookupNs`; `formatNs`. The lookup and format numbers exist from L-A3 on, `startMs` from L-A4 on | 5 ms; 50 ns; 1 µs | R |
| Sizes | `filecat-l10n payload <folder> --baseline <the English-only build's folder>` for the installed size; the package files of the candidate against those of the English-only build of the same commit for the download size (main plan §4.13) | +30 MB installed, +9 MB download | R |
| Files to sign | The count of PE files in the Windows payload against the previous release's inventory | No new file | R |
| `StartupBenchmarkOptionTests` (App) | `Option_parses`; `Implies_new_instance_and_reset_layout`; `Json_holds_every_member_with_times_counted_from_the_process_start` (the pure `NativeBenchmark.StartupJson` with given stamps; that the program ends after writing is seen by the script, not by a test) | | U |

No unit test asserts a time: a test host compiles just in time on shared runners, and a time limit there fails for
reasons that are not the code's. The runs are interleaved (A, B, A, B, …), because the budgets are differences
between two builds on one machine. The reference machine is the workstation; it qualifies when the script, given
the same build twice, reports a median paired difference below 3 ms in absolute value on two runs (package L-A6;
main plan §4.13 says what happens when it does not).
A run is repeated once when a difference is within 20 % of its budget.

## 14. CI cost and release-gate runs

The Stage B close-out records actual whole-solution test runs with the common command in main plan §7.1
on all three systems. The producer's matrix is separate evidence. Preserve the existing platform filters,
result receipts and hang limits. A baseline failure is handled by the L-A2 stop rule and remains open in the
ledger until it is fixed and its test runs again.

| Where | What | Added time |
|---|---|---|
| Every pull request and every push, job `localization` (Linux; no `full` condition, because it is the ratchet) | The solution build, the tool's checks and `tests/FileCat.Localization.Tests` | Measured by L-A7 on Linux in WSL on the workstation, with eight build lanes: the solution build 1 minute 53 s, the tool's checks 13 s, the tests 31 s. The runner's own: 3.6 minutes with Stage A, 5.0 with the libraries converted |
| Whole-matrix runs, jobs `portable`, `remote-rendering` and `windows` | `tests/FileCat.Terminal.Tests`, `tests/FileCat.Application.Tests` (both new to CI) and `tests/FileCat.Localization.Tests` | Measured on the Windows workstation at the baseline: 8 s and 3 s to run the first two (1,108 and 47 tests), 37 s to build the terminal test project where the job does not build the solution. Measured by L-A2 (terminal, application, localization tests): Linux in WSL on the workstation 4 minutes 16 s, 10 s and 12 s (1,071 of the 1,108 terminal tests run there; 441 on Windows, 421 on macOS); macOS on the M1 at low priority 31 s, 4 s and 10 s, after 29 s for the three builds; Windows 15 s, 8 s and 18 s, all three at the same time |
| Whole-matrix runs, existing test jobs | The new U and H classes in the Core, App, Rendering and Platform.Windows projects | About 3 minutes over all jobs [estimate] (the classes are small; none runs the sweep: the classes that look at windows open the main window, the Settings dialog and one more dialog; those that start a child process are `PinnedLanguageTests`, `LocStartTests` and `ConsoleTextTests`). The whole pipeline of merge request !15 (Stage A and the libraries) took 484 runner minutes over 24 jobs, without the repeated ones; that of !17 (filecat-tui, half of the desktop app) 555, and 60 more for two repeated jobs |
| Every solution build | `tests/FileCat.Screenshots`, which package L-A9 adds to `FileCat.slnx` | Measured by L-A9: alone, after the projects it needs, 21 s on Linux in WSL with eight build lanes and 33 s on the M1 with four; in a solution build it runs beside others |
| Exit check of a conversion part, on the workstation | One sweep, one run of the terminal's scenarios, the check for unconverted texts | Measured by L-A9: the sweep of 276 pictures 109 s alone, with English beside it 191 s for both; the 62 scenarios at four sizes 8 s, 13 s with the start of `dotnet test`; the check 2 s for each list of texts |
| Every build | The catalog compile step per component, and the tool's own build once | Measured by L-A2 with no message yet: 0.3 s per component, eleven components in a full build, none in a second build of unchanged sources. EX3b gives 1.4 s per compile of 15,000 messages, so under 20 seconds per full build stays the estimate for the finished conversion |
| Drafting merge request MR-D2 | `producer-policy` and `localization`, then one whole-matrix run on `main` | Main plan §7.4 counts 35 default whole-matrix runs, plus two per reviewed language. A separately requested MR-D3 would add one. |
| Release gate, once per candidate | Layout sweeps (`Invoke-LayoutSweep.ps1`). The 20 common runs are English and three pseudo-languages at three sizes (12), English and `qps-ploc` at the largest fonts (2), English and three pseudo-languages with `--min-size` (4), and English and `qps-ploc` in the fixed-width theme (2). **Windows** adds four runs per enabled language (two sizes, minimum size and fixed-width theme), for 64 runs with eleven languages. **Linux** and **macOS** each add one 1280 × 720 run per enabled language, for 31 runs with eleven languages. Beside them run `FRAMES` for eleven languages, the start checks of §7, the scans of §8.2, the measurements and size checks of §13, `CatalogCompletenessTests`, `validate --release` (§7) and the two rollback builds (main plan §7.5.6). | EX9 timed the command sweep at about 19 minutes alone and 33 minutes with eight concurrent runs on the planning workstation. The sweep of L-A9 draws in eight processes: two runs side by side take 191 s, so 64 runs take about 1 hour 45 minutes. L-C4 measures the additional fixture work within those runs before updating the per-system estimate. |
| Gates of §12 | Each once, and again when the code it covers changes | By hand |

Per-language UI runs are not part of a merge request: they multiply by eleven and change only when a layout or a
catalog changes, which the release gate catches.
