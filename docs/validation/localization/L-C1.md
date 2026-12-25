# L-C1: the language setting, the offer of a Preview, the restart

2026-12-24. Commit `87b6efa8c`, made on `44766fadb` (L-B9). This receipt has two parts: **the desktop program**, and **filecat-tui** (its language page and what its start says about
the language, commit `5fc377444`), which has a section of its own below.

## The desktop program: result

A build with a second language now lets the user choose it. A build without one, which every release is until a translation is enabled, shows nothing of this: no row, no command, no line in About.

- **Settings, Appearance** begins with the row "Language" (`Views/SettingsLanguageRow.cs`). It holds "System default", English, the languages that are included, the test languages of a test build after a line, and a stored
  language that this version does not include. OK stores the choice in `language.json`, Cancel does not. The row cannot be changed in an administrator window, as root, and when a newer FileCat wrote the file; one sentence
  below it says why. When `--ui-language` or `FILECAT_UI_LANGUAGE` decides the language, the sentence names it and no restart is offered.
- **The command** `app.language` ("Language…") opens Settings on that row. It stands in no menu, as `UI_AND_PLATFORMS.md` §1.1 says, and is found by its English name in every language.
- **The restart question** comes after Settings has closed: one paragraph and the buttons in the new language, one paragraph in the current one. `Services/AppRestart.cs` starts the new process as the last step of the exit
  handler, with the profile, the data folder, the scratch folder and the instance as they were given, and with `--restarted-from <process ID>`, for which the new process waits up to ten seconds. A running operation, an
  unsaved hex editor, an unsaved Disk usage analysis or a workspace that cannot be saved refuses the restart and says which it is.
- **The offer** is a card in the main window (`LanguageOfferCard`), shown once when the system's language exists as a Preview and nothing is stored. It takes no focus, survives notifications and Escape, and records the offer
  only when one of its three buttons is pressed.
- **A stored language that this version no longer includes** gives one notification, in English, once per language.
- **About** names the language and who reviewed it, and the diagnostics archive has two lines: the language with the source of the choice, and the regional format.

Until L-C6 exists, every language counts as covered by a font (the plan's row for this package).

## Tests

| Run | Where | Result |
|---|---|---|
| `LanguageSettingTests` 15 methods, `PreviewOfferTests` 13, `RestartFlowTests` 14, with `CommandSearchTests` and `AccessibleNameFallbackTests` | Windows, ordinary rights | 120 passed, 0 failed, 0 skipped |
| `L10N-TESTS` with `LocResolveTests` (new) and the two new methods of `LanguageSelectionTests` | Windows, medium integrity | 2,365 passed, 0 failed, 1 skipped (`Release_form_has_no_test_language`, which needs the release form); the same on the joined commit |
| `FileCat.App.Tests`, both CI shards | Windows, medium integrity | focus 1,553 passed, 0 failed, 156 skipped; remainder 3,076 passed, 2 failed, 204 skipped |
| `FileCat.Rendering.Tests`, `FileCat.Terminal.Tests`, `FileCat.Application.Tests` | Windows, medium integrity | 1,164 / 713 / 24 passed, 0 failed, 11 / 696 / 26 skipped |
| Core's classes `*Command*` | Windows, ordinary rights | 262 passed, 0 failed, 3 skipped (first run: 4 failed) |
| `L10N-TESTS`; the five classes of `FileCat.App.Tests` named above; Core's classes `*Command*` | Ubuntu 24.04 (WSL) | 2,360 passed, 6 skipped; 120 passed, 0 skipped; 278 passed, 23 skipped; 0 failed |
| `BUILD` | Windows | 0 warnings, 0 errors |
| `CHECKS` | Windows | 0 errors; `check --package L-B9a` 0 findings |

**What the tests found, and what was done:**

1. **Enter on a button of the offer card ran the panel's command** (it opened the focused file). The main window's key handler acted before the button. The card now keeps its own keys: Tab, Enter and Space stay in it, Escape
   returns to the panel and leaves the offer open, and only the global shortcuts act. `PreviewOfferTests` presses real keys.
2. **The line before the test languages said "Avalonia.Controls.Separator" to a screen reader** (`AccessibleNameFallbackTests`). It has the name "Test" now. Only a test build has the line.
3. Four methods of `CommandTextTests` compare the commands with the texts from before localization. They ask for the registry without the language command now, and
   `Language_command_is_there_when_there_is_a_choice_and_has_its_texts` holds the new command's four texts.
4. `CommandSearchTests.User_facing_panel_and_global_commands_have_a_menu_route` names the command as its second exception.
5. The restart question's paragraphs stood in the middle of the card (seen in the first pictures). They start at the left edge now, and the focused button says them to a screen reader.

**Pictures** (`artifacts/l10n/shots/L-C1-en` and `L-C1-plocm`, not in git): Settings, Settings opened by the command, the card and the question, in English and in the mirrored test language. All eight were made without an
error; the card, the question and the row were looked at in both languages. The English run offers the mirrored language inside the English window, the other run the accented one.

## Messages and markers

36 messages: `Language` 16, `Settings` 13, `MainWindow` 2, `Dialogs` 1 and `Startup` 1 in `FileCat.App`; the command's title, description and search words in `FileCat.Core`. Four of them are English in every language
(`"english": true`): the English paragraph of the offer, "Keep English" and "Close" on the card, and the sentence that a language is no longer included. A person who cannot read the other language can read them.

`FileCat.App` may have 300 exemptions now instead of 291. The nine are: "(Language)" beside the translated label (row Q-L-C1-3), the product's name as the title of the refusal (Q-L-C1-8), a line of the log after the
application has ended, and six in the diagnostics archive, which support reads.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), numbers 58 to 66, and 80 and 81 for filecat-tui.

## The second half: filecat-tui

2026-12-24. Commit `5fc377444`, made on `420bd1372` (L-C6, with L-C7's first half and L-C10).

- **A page for the language.** The list of actions (Ctrl+G) has "Language…" behind "Theme…" when the build has a second language; it has no key of its own. The page lists what the desktop's Settings list: the system's default with the
  language that it means, English, then the enabled languages by their own names, "(Preview)" behind a preview, test languages by their IDs, and a stored language that this version does not have. The cursor starts on the stored choice,
  which has the mark "(chosen)".
- **Enter stores, Escape changes nothing.** The choice goes into the same file as the desktop's. Afterwards the status row says when it counts and which key quits, or, while `--ui-language` or `FILECAT_UI_LANGUAGE` decides this run,
  that it counts without that setting. The stored choice chosen again writes nothing. When the file cannot be written the page stays and says so.
- **Only to look at** in an elevated session and when a newer FileCat has written the choice. The page says why.
- **At the start** filecat-tui offers a preview language once, in that language and in English, and says once that a stored language is not included in this version. The offer is recorded for the terminal only, when it has been
  drawn. A key takes it away.
- `LanguageSetting` (what decides, and what a choice means) stands in `FileCat.Core` now, for both programs.

`LanguagePageTests`: 15 of 15. The test looks at the built rows of the page at 80 × 24 and at a terminal that is too small. Two scenarios wait for what needs `TerminalLanguage` (package L-C8): a terminal that cannot show the language.

| Where | Result |
|---|---|
| Windows, ordinary rights, `FileCat.Terminal.Tests` | 1,444 (748 passed, 0 failed, 696 skipped, which need Linux or macOS) |
| `generate --check`, `sync --check`, `validate`, `docs --check`, `check --all`, `ratchet` | 0 errors each |
| Linux and macOS | `LanguagePageTests` 15 of 15 on each, with the merge request's whole run ([L-B10](L-B10.md)) |

## Open

- filecat-tui in a terminal that cannot show the language (L-C8).
- The restart in a real session on Windows, macOS and Linux belongs to the gates of `TESTS.md` §12.
- Beside the older parts of the Appearance page, which are centered, the new row begins further left. L-C3 and L-C4 lay out the page.
