# L-C7: search, order, isolates, accessible names

2026-12-24. **First half: the search**, commits `ccbfe5be6` (what the search found before) and `a411b0c25`, made on `8b138f26d` (L-C6). **Second half: copied texts, accessible names, the
isolates that are left, the sweep checks `Names`, `AccessKeys` and `Isolates`, the clipboard half of rule A-18**, made when the windows of L-B10, L-B11 and L-B15 were converted; it is the last package of its merge request.

## Result of the first half

- **The command search looks in two languages.** What a person types is compared with the titles and search words in the language of the windows and with the English ones, and the better match counts. Of two equally good results the one
  in the own language comes first, then the order of the language (`Loc.Collation`).
- **A command that only English has found shows its English title** in parentheses behind its own ("Kopírovat (Copy)"), so that a person who knows the English name sees why it is there. A title that is the same in both languages stands
  alone. The same holds for the action list of filecat-tui (Ctrl+G).
- **Accents, apostrophes and case are ignored** (`CommandSearchMatcher.Fold`): "mazani" finds "mazání", "imya" does not find "ім'я", "імя" does. Chinese and Hebrew words match anywhere in a word, not only at its start: neither
  language puts spaces between the parts of a compound.
- **In English nothing changes.** `Baseline/command-search.tsv` holds what the search of the commit before found for 119 queries on each of the three systems (the first word of every command's title and twenty fixed queries, each with its
  first twenty results), written by that commit's own code. The test compares every line.

## Where the plan's text did not hold

1. **119 queries, not forty.** `UI_AND_PLATFORMS.md` §6 speaks of forty queries; row Q-L-C7-4 of the implementation plan wins, and with every command's own first word the list finds a change in any title.
2. **A command with a person's own label** (`lang/<culture>.json`) shows no English title: the label is not a translation of it. The English title still finds the command.

## Tests

| Where | Result |
|---|---|
| `CommandSearchMatcherTests` (`FileCat.Core.Tests`) on Windows | 29 of 29 |
| `CommandSearchLanguageTests`: the lines of each system, compared with the search of `8b138f26d` | the 119 lines of Windows, of Linux and of macOS are the same as before |
| Windows, ordinary rights, tree of `8d1c2a19c` | `FileCat.App.Tests` 5,057 (4,697 passed, 0 failed, 360 skipped), `FileCat.Rendering.Tests` 1,176 (1,165/0/11), `FileCat.Terminal.Tests` 1,429 (733/0/696), `FileCat.Localization.Tests` 2,402 (2,401/0/1), `FileCat.Application.Tests` 50 (24/0/26) |
| Linux (Ubuntu 24.04 in WSL), tree of `420bd1372` | `FileCat.Localization.Tests` 2,402 (2,396/0/6), `FileCat.Terminal.Tests` 1,429 (1,388/0/41), the changed classes of `FileCat.App.Tests` 192 (189/0/3), `FontCoverageRenderingTests` 1 of 1 |
| macOS 27.2.1 on ARM64, tree of `8d1c2a19c` | `FileCat.Localization.Tests` 2,402 (2,396/0/6), `FileCat.Terminal.Tests` 1,429 (712/0/717), the changed classes of `FileCat.App.Tests` 185 (177/0/8) |
| `generate --check`, `sync --check`, `validate`, `docs --check`, `check --all`, `ratchet` | 0 errors each |

`CommandSearchMatcherTests` passes on Linux and macOS too, 29 of 29 on each, in the merge request's whole run ([L-B10](L-B10.md)).

## Result of the second half

- **Marks that keep a value in its place are on in the desktop app** (`Loc.IsolationEnabled`, set in FileCat, in its elevated helper, in the two picture tools and in the two test projects with windows). A right-to-left name inside an English
  sentence no longer turns the words around it. An English user with such names sees that; nothing else changes on the screen.
- **What leaves a window holds no mark**, and that is one rule with few places:
  - the clipboard goes through `TextClipboard`: `SetTextAsync` for what a window shows, `SetExactAsync` for a person's own data (a path, a name, a command, a part of a file), which is copied as it is. The 23 calls name one or the other. What
    somebody selects in a report or a notice and copies with Avalonia's own command is caught as well;
  - saved reports, their HTML and Markdown forms and the report of an operation; the CSV forms hold data and were exact already;
  - logs, records and the messages between FileCat and its helpers, which never had marks;
  - names, help texts and states for screen readers, and window titles (`IsolateFreeNames`): the property takes the marks out itself, so no view can forget it. A row of a list, which Avalonia names after the text that its template
    drew or after what its item says of itself, gets a name without marks in the same order;
  - the names of places (a results list, the hidden data of a file, the change journal, the registry, a recovery image): they stand in titles, tabs and other sentences, which set marks of their own around them;
  - proposed names, words that a person types and the search words of a command are made without marks: a new bit in the catalogs (`CATALOG_FORMAT.md` §10, bit 6). Without it a name such as “Copy of …” would have carried them into a file name.
- **Access keys are the formatter's business.** `UI_AND_PLATFORMS.md` §3.1 said so, but nothing did it: a marked text inside another text would have shown its underscore. A marker is now left only in a text that a window shows as a whole; on
  macOS the Chinese letter in parentheses goes too.
- **The command palette** shows the English title of a command that only English has found, as the search line does since the first half.
- **Rule A-18 has its clipboard half**: a call of Avalonia's clipboard outside `TextClipboard` is an error of `check`.
- **The sweep has the checks `Names`, `AccessKeys` and `Isolates`.**
- **Fixture catalogs for the test projects without the tool** (`tests/Shared/FixtureCatalogs.cs`, `tests/Shared/Catalogs`, `Update-TestFixtures.ps1`): the menu texts of the tests in German, Russian and Chinese.

## What the new tests found

1. **"Increase" and "Decrease"**, the names of the arrows in every number box, stood in a style (`Themes/Styles.axaml`), where rule A-10 did not look. They are messages now, and the rule reads the setters of styles.
2. **The formatter ignored the bit for access keys** (above).
3. **A palette row could not change its title** while a person typed: the list keeps the rows that it has. A search hands the title over with the row now (`ChoiceMatch`).

## What the sweep found

The first sweep (279 pictures each in `qps-ploc` and `qps-plocm`, 1280×720) had 326 findings. After the corrections the same sweep has eleven, those of number 4.

1. **Rows of lists were named with marks** (32 findings: drives, disks, folder history, Operations). Avalonia reads the name of a row from the drawn text or from the item, and neither is a name that somebody set.
2. **Titles of results lists and of a file's hidden data showed the marks written out** (10 findings, “[\u2068sample\u2069]”). A place's name went into another sentence as a name from outside, whose marks are escaped so that no name can change
   the words around it. In English this would have happened to a right-to-left folder name.
3. **File and Panels had the same access key in `qps-plocm`** (273 findings, all the same pair): the test language wrote f and p with one Hebrew letter. f has a letter of its own now (`CATALOG_FORMAT.md` §11).
4. **Eleven names are English in `qps-ploc`, and rightly so**: the eight placeholders that a person types into a file list's pattern (`{Name}`, `{Ext}` …), the two buttons in the English half of the offer of a language, and the name of the
   language English.

## Where the plan's text did not hold (second half)

1. **Names are cleaned in one place, not at 87.** Row Q-L-C7-6 wants every site that names a control from a shown text to call `AccessibleText.From`. The names are coerced where they are set. The sites that call it still do.
2. **A static text keeps the marks in its name**, and the value of a closed drop-down list does too when the chosen item holds a name. Avalonia's automation peers read both from the text itself and ask no property, so there is no place to
   take them out short of a private field of Avalonia. A screen reader passes over these characters by the Unicode standard; gate G-EX8 listens to it.
3. **`accessKeyGroup` is an ID and no name** (row Q-L-C7-7): the names differ between the two reports that the check compares.
4. **“in a desktop process” became “where a window shows the whole text”** for the marker of an access key.
5. **`Every_baseline_name_still_exists` runs on Windows only**: the list was made there, and the places of Linux and macOS have other names.

## The whole merge request

L-C7 is the last package of the merge request with L-C8, L-C9, L-B15, L-B11 and the second half of L-C7. What was run for all of them together:

| Where | Tests | Passed | Failed | Skipped |
|---|---|---|---|---|
| Windows 11, ordinary rights, on `69f01dd4b` | 30,918 | 26,762 | 0 | 4,156 |
| Linux (Ubuntu 24.04 in WSL), on the state before the last corrections | 27,910 | 26,332 | 2 | 1,576 |
| macOS 27.2.1 on ARM64, the same state | 27,910 | 25,762 | 1 | 2,147 |

- **The failures on Linux and macOS** were expectations of two tests, not faults: `AnalysisTabNamesKeepTheMarksOfTheirDirectionInsideOtherTexts` (both systems) wanted marks in spoken names too, which have none since this package; and
  `Names_are_translated_under_a_pseudo_language` (Linux) met the mount points of WSL in the strip of places, which are the system's own names. Both are corrected.
- **After the last corrections** the classes that they touch ran again on both systems: all of `FileCat.Localization.Tests` (2,414: 2,408 passed, 6 skipped on each), and 147 tests of the App, Core and Rendering projects on Linux (135 passed, 12 skipped) and on
  macOS (133 and 14).
- **Skipped on all three systems**: 828 test methods, the same number as in the merge request before. They need a prepared account, a device, an elevated process, a release gate or CI. `TestLanguageTests.Release_form_has_no_test_language` is one of
  them; it passed in the order of the CI's job `localization` (2,419 tests: 2,414 passed, 5 skipped).
- **English is what it was before the localization** in the names of controls: `Every_baseline_name_still_exists` finds every name of the list of [L-A9](L-A9.md).
- **Start-up**: the desktop app of this state against the one of the merge request before (`91f8b9466`), 240 pairs on the workstation while two other packages were worked on, on other processors: +9.55 ms to the first frame (95 % interval −3.4 to +21.8), +432,128 bytes of memory.
- **The programs outside the solution** build (25 of 26; `eng/TerminalHostComparison/Consolonia` does not on `main` either).
- `generate --check`, `sync --check`, `validate`, `docs --check`, `check --all` and `ratchet`: 0 errors. **The desktop app has no text outside the catalogs any more**; of the 36,447 texts at the beginning 125 are left, all in the installers, the native helpers and the
  system files (L-B16).

**The first pipeline of the merge request (3245095181) was red**, in `ci:windows` and `ci:windows-arm64`, by one test: `ElevationConsentTextTests.Ordinary_and_international_names_keep_their_exact_spelling` met the direction marks of names, which it did
not expect. The cause was this package: `ElevationBrokerArgumentsTests` starts the administrator helper's texts inside the test process and left the marks switched on there for every test after it, in an order that the workstation's runs had not had. Now that
class runs by itself and puts the switch back, and the consent test asks for the marks itself and compares the names without them (`1829d6954`). With four processors the old state fails here too, and the corrected one passes.

**The second pipeline (3245234716) was red as well**, in `ci:macos-app [remainder]`, by one test of L-C9: `AccessibleNameTests` asks that no name has an access key left in it, and took the underscore in the runner's own temporary folder
(`/var/folders/g_/…`) for one. The names were right. The test leaves the way to its folder out of a name now (`e23c393ec`). With a temporary folder of such a name the old test fails on Windows too, and the corrected one passes; the whole runs use such a folder since then.
Two jobs of that pipeline had to be repeated before: `remote-rendering` on macOS for two races in tests of the terminal (corrected in the same merge request; the list "Existing tests that fail now and then" names them), and `portable` on Ubuntu for a time limit while the
machine was loaded.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), number 76 and numbers 114 to 121.

## Open

- Gate G-EX8: what NVDA, Narrator, Orca and VoiceOver say of a static text with marks.
