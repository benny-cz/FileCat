# L-B2: Core's commands and small folders

2026-12-23. Branch `l10n/MR-B2-core-texts`. Part a (L-B2a) converts the commands: `src/FileCat.Core/Commands`. Part b (L-B2b) converts
the other small folders of FileCat.Core; its half starts at "[Part b: the result](#part-b-the-result)".

## Part a: the result

Every title, key-bar label, description and search word of a command is a message of the catalog. The desktop app's menus, toolbar,
key bar, command search, keyboard reference and shortcut dialog show them in the language of the window.

| Area | Messages | Texts | What it holds |
|---|---:|---:|---|
| `CommandTitles` | 193 | 197 | The titles. "Hidden data" and "Reveal" have one text for each system |
| `CommandKeyBar` | 36 | 36 | The labels of the function keys |
| `CommandDescriptions` | 65 | 67 | What a command does. The one of "Delete…" has a text for each system's bin |
| `CommandKeywords` | 104 | 104 | The words that find a command, joined with `;` |
| `Commands` | 3 | 3 | What is wrong with a shortcut in the settings |
| `Names` | 2 | 20 | The groups of commands; where a shortcut works |

- **The registry holds messages.** `CommandDefinition.Title` is a `LocalizedText`; `KeyBarLabel`, `Description` and `Keywords` are
  `LocalizedText?`, each present exactly where the baseline has the text. All of them are deferred, so a start renders only the ones
  that it shows. `EnglishTitle` and `EnglishKeywords` give the English of a command in every language.
- **Search words** are one message for each command. `Loc.Keywords` splits it, in the language of the window or in English.
- **A person's own command labels** (L-A5) stand beside the messages, in `OwnTitle` and `OwnKeyBarLabel`; `ShownTitle` and
  `ShownKeyBarLabel` are what a window shows. FileCat's own title stays in `Title`: the command search finds a renamed command by
  either title, and logs and records keep FileCat's English one.
- **Keys inside descriptions are the ones in use.** Six descriptions name another command's key. Both programs now give their live key
  map to the texts (`LiveCommandKeys`), so "Where F5 and F6 copy and move to" names the key that the person has given to "Copy".
  Without a program's key map the defaults are named.

## Changed English texts

| Where | Before | Now | Rule |
|---|---|---|---|
| Description of "Delete…" on Linux and macOS | … to Trash; Shift+Del deletes permanently. | … to the Trash; Shift+Del deletes permanently. | E-04 |
| Description of "Stop search or close Find" | An open dialog handles Escape first. | An open dialog handles Esc first. | E-05 |
| A shortcut in the settings that FileCat cannot read | Invalid binding 'Hyper+F3' for file.view. | Invalid binding “Hyper+F3” for file.view. | E-01 |

Every other text is byte for byte what it was: `CommandTextTests.English_texts_equal_the_baseline` compares the 229 commands with
`Baseline/command-texts.tsv`, which the unconverted program wrote on each system. By hand the fixture was edited in these lines only:
`file.delete` on Linux and macOS (E-04) and `find.stopOrClose` on every system (E-05).

A description that names a command's key can differ from 1.2.0 for a person who has changed that shortcut: it names the new key.

## A slip of L-B1, corrected here

The tooltip of a toolbar button wrote the chord itself. Since L-B1 that is the stored form, so "Go to parent" would have shown
"Ctrl+PageUp" for "Ctrl+PgUp", and "Back" for a person who gave it Backspace. It shows the key's name again
(`ToolbarAvailabilityTests.Tooltips_name_the_keys_as_the_menus_do`). Rule A-17 did not see the call, because it looked at
interpolations, concatenations and joins only. It now also reports an explicit `ToString()` of a key chord; no other call was found.

## The check before and after

| | Before | After |
|---|---:|---:|
| `check --package L-B2a` | 971 findings | 0 |
| FileCat.Core in `ratchet.json` | 13,323 findings, 4 exemptions | 12,352 findings, 10 exemptions |
| `inventory --package L-B2a --text-flow` | 3 joins | 0 |

`part:L-B2a` is under `converted`. The three joins were the log line of the label file (P-02), the bin's name in the description of
"Delete…" (now a selector over `BinKind`) and the message of a conflict (now a message with the key as a placeholder).

**The six new exemptions of FileCat.Core**

| Where | Reason |
|---|---|
| `[Tokens]` on `CommandIds` | 229 command IDs, which files store |
| `[Technical]` on `CommandLabelFile.FolderName` and `KeyBarEnding` | A folder's name; the ending of a JSON property |
| `KeyChord.cs`, table of stored names | Stored names of keys and other ways to write them. The tool links this file, so it cannot use the attributes |
| `KeyChord.cs`, `Parse` | A fault of the program, whose own constants alone are parsed there |
| `KeyChord.cs`, `ToInvariantString` | The stored form is the same in every language |

**Helpers:** `CommandContextNames.Display` became the extension `DisplayName` of `CommandContextText` (C-16); `K` lost its list of words;
`CommandLabelFile` throws no exception of its own any more for a file that holds no JSON object: a log line says it.

## Two rules of the tool

- **V-12:** "Cmd" by itself in the role `keyBar` is a word. "Cmd hist" is the label of "Command history…", and a label of the key bar
  says what its key does. In every other role "Cmd" is still the macOS key and needs a placeholder.
- **A-17:** as above.

## The language "qps-ploc" on the screen

| | Texts shown | In brackets | Listed by `-Check Unconverted` |
|---|---:|---:|---:|
| Desktop sweep, 1280×720 | 57,835 | 3,661 (209 different) | 3,314 places |
| Terminal frames | 5,563 | 0 | 148 places, 2 texts |

Of the 54,174 desktop texts without brackets 35,254 are data (names of files, dates, sizes) and 18,920 are messages of later parts.

No listed text belongs to this part. They are the same words from code that later parts convert: the captions Copy, Move, Delete and Find
of the toolbar, "Working sets" of the place buttons, the column headers Name, Ext and Size, and the terminal's own "Name" and "Theme…".
"Insert" and "Space" in the Mark menu are Avalonia's names of the keys (L-C9). The terminal shows no text of a command before L-B12
converts its pages.

## Tests of part a

Runs on Windows. The App and Rendering tests ran at medium integrity, as the package asks.

| What | Result |
|---|---|
| `CommandTextTests`, `CommandTests`, `CommandCategoryTests`, `CommandLabelFileTests`, `KeyChordStoredFormTests` | 69: 67 passed, 2 skipped (they need pipes of Unix) |
| Desktop classes that touch the commands (20 filters) | 381: 379 passed, 2 skipped. Three failed first: two expected a string where a text stands now, one found the tooltip's chord above |
| `AnalysisRenderingTests` | 1,129: 231 passed, 898 skipped. Three need medium integrity and passed there |
| Terminal project | 1,164: 488 passed, 676 skipped |
| `ValidatorTests`, `AnalyzerTests` (the two changed rules) | 195 passed |
| `L10N-TESTS` | 2,329: 2,328 passed, 1 skipped (`Release_form_has_no_test_language`; it needs a release build) |
| `check --package L-B2a`, `check`, `ratchet`, `generate --check`, `sync --check`, `validate`, `docs --check` | 0 errors |
| Solution build; the projects outside the solution | 0 warnings, 0 errors |
| The fixture on Linux and macOS | Written there by the unconverted program (229 lines on each system); compared by the run on Windows |

- The plan names `CommandRegistryTests`; there is no such class. The registry's tests are `CommandTests`.
- `CommandDefinition.KeyBarLabel` keeps its name; the plan calls it `KeyBar`.
- 102 terminal tests waited only for a file's name before they went on. They wait for the complete listing now
  (`Make more tests wait for what their next step needs`). With one processor for each process, eight whole runs on Linux pass.
- The whole-solution runs and `STARTUP` belong to the merge request and are recorded with its last package.

## Part b: the result

Every text for people in the other folders of FileCat.Core that this part owns is a message: 1,221 messages with 1,492 texts, beside the
two new names of enums in `Names`.

| Area | Messages | Texts | What it holds |
|---|---:|---:|---|
| `Compare` | 92 | 104 | Text, binary and folder comparison, synchronization |
| `Content` | 43 | 50 | The page of a Markdown file, the hex editor's refusals, members of archives |
| `HiddenData` | 194 | 249 | Streams and attributes in words |
| `Listing` | 21 | 21 | What a listing says about itself |
| `Metadata` | 62 | 74 | The metadata columns and their details |
| `Network` | 27 | 27 | Finding computers and shares |
| `Operations` | 120 | 142 | Bulk rename, links, checksum files, file lists, dragging out |
| `Platform` | 30 | 33 | Openers, associations, window titles |
| `Resources` | 27 | 37 | Refusals of a location, hidden characters in names |
| `Search` | 118 | 190 | Find's criteria, its log, working sets |
| `Selection` | 16 | 16 | Masks |
| `State` | 238 | 290 | Settings files, saved passwords, the review of copied appearance |
| `Tools` | 127 | 132 | Associations, user commands, "Run a command" |
| `Verification` | 106 | 127 | Checksums and signatures |

`Lists` got one joiner, `Fmt.Clauses` ("; "), because 44 places join clauses that way.

**How it was made.** Strings that are no texts were marked first (stage 1 below). `rewrite` then converted 649 statements (745 texts) by the
rules and proposed 286 (422 texts, 4 refused); 113 proposals were accepted; the rest and the 23 left by hand were written by hand. Findings of
the part: 2,392 → 1,258 → 392 → 0. `eng/localization/accepted/L-B2a.json` and `L-B2b.json` hold the result, so that a
rerun after a merge applies it again.

### What the callers of later parts see

- Reasons, details, notes and refusals are `LocalizedText` instead of `string`: the three messages of `IEnumerationSink`,
  `VerificationResult`, `SignatureResult`, `VerifiedFile`, `SyncItem.Reason`, `TreeDiffEntry`, `LinkPlanner.Check`, `Mask.TryParse` and its
  siblings, `BulkRenameRunner.Outcome.Error`, `ApplyInvocation.Problem` and others. Code that a later part converts wraps its strings in
  `LocalizedText.Rendered`.
- Decisions stand on values: `MetadataValue.Expired`, `SecretStoreKind`, `SecretAction`, `HexInPlaceKind`, `CommandReaderKind`,
  `ElevatedAccount`, `DownloadZone`, `SearchTimeKind`.
- `ExplainUnavailable` keeps returning a string; three providers of later parts override it.

### Rows that this part closes

| Row | How |
|---|---|
| T-56, the kind of a state file | Every sentence about a state file is a selector over `StateFileKind`; the desktop's settings file uses the same messages |
| T-21, a place typed by its name, in `UnixNetworkProvider` | `CatalogNames.Matches`: the shown name and the English one both open it. The providers of later parts follow with them |
| Verification cache (§4.12.3) | It keeps the stored form of each text, with key version 7. The plan names L-B5; the fields change type here, and an older record is worked out again |
| T-46, tokens shown in the review of copied appearance | "System", "Culture", "Compact" and "Comfortable" have messages; theme names, IDs, rule kinds and attributes stay as stored |

**Text-flow findings** (`inventory --package L-B2b --text-flow` before the conversion): 234. 141 are joins, which rule C-03 converts. The other 93
compare, search, parse or cut identifiers, format markers, another program's output or stored tokens; two compared shown texts
(`AppearanceTransferV2`) and compare texts by content now, as T-65 does. None needed a new row.

## Changed English texts of part b

A script compared the 1,492 texts and the shared ones with every text of the old code, with quotation marks and placeholders made equal;
it lists the texts that no old one equals. Those are the ones below and the texts whose parts the old code joined.

| Rule | What changed |
|---|---|
| E-01 | “ ” around names, masks, options, folders, types and creators, for example `“@nothing” is not a valid mask: …`, `There is no saved filter named “missing”.` |
| E-02 | "The saved settings are read-only.", "Saved working sets contain duplicate or invalid names. …" (was "is", "contains"; "Reopen this profile to review them."). "… at an earlier check; verify current file" when an old record has no time. The review of copied appearance has two spaces, not three, before a change, and no comma after a theme copy without colors of its own |
| E-03 | "Holds: 12 files …" (was "Holds 12 files …"); "Observed: 2 ordinary attributes and 1 resource fork."; "A table (3 columns, 1,200 rows) is not drawn here: …" |
| E-04 | "This location does not support the Trash." |
| E-06 | Correct singular forms: "1 differs", "1 matches", "1 does not match", "1 line not verified", "1 more result", "1 candidate unexamined", "only its first 1 member was searched", "at least 1 byte". Several checksums "differ" |
| E-08 | Words of a scope: "Scope: main data" |
| E-09 | Counts of hard links and of listed shares with grouping |
| E-13 | Sizes and times by the common formatter: "4.25 MB of text" (was "4 MB"), "3 B of binary data", "1.0 MiB uncompressed", "512 B of …"; "State exceeds the read and write limit of 8 MiB."; "did not answer within 10 s." (was "10 seconds"), "… within 2 min." (was "2 minutes") |
| E-15 | Names inside a sentence are shortened at 80 characters, text from outside at 256. In return a check's result is no longer cut at 512 characters and a file record's "Says" no longer at 100 |
| Joiner | A list of three names has the serial comma: "MD5, SHA-1, and CRC-32" |
| Dates | "Marked on: …" and "Observed …" in tooltips follow the date format setting, like the columns beside them (were year-month-day) |

"Sizes 5 and 11 bytes" and "Capabilities: none" stay as they were. In the diagnostic log only: "The desktop keyring refused Read (…): …".

## Slips of L-B1, corrected here

- **Two question marks.** Since L-B1 the check itself puts the mark of an uncertain signature, but two texts still held it: a row read
  "? ? signed by a key gpg did not vouch for". `VerificationTests.A_row_shows_the_mark_of_an_uncertain_signature_once` holds it now.
- **Two tests that L-B1's selection of classes had missed** (a run of the whole Core project found them): `MetadataTests` read the origin's
  details from the property that L-B1 had replaced by lines, and `MoreInspectorTests` compared whole fields, which have a key since. Both compare what they
  mean now.

## The check before and after, part b

| | Before | After |
|---|---:|---:|
| `check --package L-B2b`, texts (A-01) | 2,392 | 0 |
| FileCat.Core in `ratchet.json` | 12,352 findings, 10 exemptions | 9,912 findings, 273 exemptions |

**The exemptions of FileCat.Core rise from 10 to 273.** Not one of them is a text for people. The part itself holds 264, one of them from
before: 198 attributes and 66 markers.

| Group | What stands there |
|---|---|
| State, 70 `[Technical]` | Names of files, folders, fields and records of the state files; what a process census reports to the diagnostic log |
| Tools, 27 | Parts of a command line, programs' names, options |
| Platform, 21; Network, 12 | Desktop entries, icon names, commands of the system's own tools; service types, addresses |
| Content, 17 | HTML, CSS and character-set names |
| HiddenData, Metadata, Operations, Verification, Search, Compare, others, 39 | Names of attributes and streams, algorithm names, tokens of a file list, digests and keys of a cache |
| 6 `[Tokens]`, 6 `[FormatIdentifiers]` | Classes that hold only stored names; checksum and protocol names (SHA-256, SFTP) |
| 18 markers in `src/FileCat.Core/Localization/` | The localization runtime itself, whose failures go to the log in English (decision D-L06) |
| 37 other markers `technical` | Mostly the system's or another program's own message as the whole message of an exception, commands of the shell, the text form of settings |
| 5 `stored-form` | The built-in file lists, "File" and "Folder" in a file list, "Details", "Default", the label of an item in the password store |
| 6 `pending` | Helpers whose last user is converted later (below) |

**Helpers deleted:** `Markdown.Renderer.Counted`, `HiddenDataDecoder.Bytes`, the `Size` helpers of `VerificationService`, `ChecksumManifest` and
`ContentSource`, `VerificationReport.Cut`, `ResourceProvider.Describe`, `AdvancedSearchCriteria.Unit`, `ApplyCommandPlanner.NetworkFolderWayOut`,
`ShellCommandTemplate.InsideQuotes` and `TouchesQuote`, `KeyTrustText`, `MemberLimits.ExpansionRatioText`, `MetadataService.ExpiredDetail`.
**Pending:** `SizeText.Compact(long, CultureInfo)` (L-B4b), `ProcessAuthority.RunningAs`, `RunningAsOn` and `UsualProcessAdvice` (L-B10b),
`StateFileKindText.DisplayName` (L-B9a), `LinkPlanner.KindName` (L-B13a).

## Corrections of the tool

- A doubled brace of an interpolated string was carried into the message doubled twice. The fixture of rule C-02 has the case now.
- What is added to a collection that a technical member holds (`ProcessStartInfo.ArgumentList.Add(…)`) is position P-06.
- **A-12** (an exception whose message is worded elsewhere) accepts a marker with a reason, as A-02 to A-05 and A-17 do: an exception whose whole
  message is the system's or another program's own gets no attached text, so that L-B16 can frame it. Without a marker the rule reports as before.
- The joiner's test data had the French form in the Polish column.

## The language "qps-ploc" on the screen, part b

| | Texts shown | In brackets | Listed by `-Check Unconverted` |
|---|---:|---:|---:|
| Desktop sweep, 1280×720 | 57,835 | 6,086 (263 different) | 4,535 places, 174 texts |
| Terminal frames | 5,563 | 8 (5 different), beside 147 rows with the terminal's own "[name↑]" | 491 places, 146 texts |

The check compares with the patterns of the old code, and three of those match nearly everything ("{0} and {1}", "{0} {1} files", "{0} items").
A script looked for the code outside this part that writes each listed text: it found it for 169 of the 174 and 142 of the 146. The others are
folders of the sample ("bin", "results", "Local") and rows that a window puts together ("alpha.txt, file"; "F3 View file"). No listed text belongs to this part.

For L-C2 and L-C3: with the long units of "qps-ploc" a size such as "[10.0 MB~~~~~]" needs 99 pixels, and the Size column gives 69: 1,553 places.

## Tests of part b

Windows, at medium integrity and with the temporary folder on an uncompressed drive. Every failure was an expected text that this receipt lists as
changed, or a cache line that a test wrote by hand; the tests are corrected and ran again.

| What | Result |
|---|---|
| FileCat.Core.Tests, whole | 14,390: 12,662 passed, 1,705 skipped, 23 failed. The fourteen classes again: 334, 1 failed (`TreeCompareTests`); that class again: 0 failed |
| FileCat.App.Tests, whole, in CI's two shards | 1,701 and 3,065: 4,405 passed, 355 skipped, 6 failed. The six classes again: 0 failed |
| FileCat.Rendering.Tests | 1,175: 1,164 passed, 11 skipped |
| FileCat.Platform.Windows.Tests | 2,958: 1,862 passed, 1,096 skipped |
| FileCat.Remote.Tests | 2,839: 2,613 passed, 226 skipped |
| FileCat.Terminal.Tests; FileCat.Application.Tests | 1,165: 495 passed, 670 skipped; 50: 24 passed, 26 skipped |
| `L10N-TESTS` | 2,342: 2,341 passed, 1 skipped |
| `generate --check`, `sync --check`, `validate` | 0 errors, 10 warnings: texts that begin with a lower-case name or follow "Line 3: " (V-17) |
| `docs --check`, `check`, `ratchet` | 0 errors, 0 warnings |
| Solution build | 0 warnings, 0 errors |
| The 26 projects outside the solution | 25 build. `eng/TerminalHostComparison/Consolonia` does not; it does not on `main` either, for want of a reference to Terminal.Gui |

Linux and macOS run with the merge request's whole-solution runs.

## For later packages

- **L-B3** removes the wrappers around `ErrorText.Describe`, `SafeNames.Validate`, `PathUtil.ValidateNewName` and `FolderContents.Describe`.
- **L-B10, L-B11:** the messages of `Tools` that name the check box “Run through the shell” get `quotes` to its text when it is a message.
- **L-B11** gives the built-in file lists shown names. **L-B5** gives `ColumnProfile` shown names.
- `positions.json` keeps the row `IEnumerationSink.ReportIssue#message`, because callers of later parts still pass wrapped strings.
