# L-C2: the texts that FileCat does not own

2026-12-24. Commit `6839bc38f`, made on `13c0c9cbe` (L-C1).

## Result

- **Avalonia's own texts.** The Fluent theme brings 33 texts, all in English: the menu of a text box (Cut, Copy, Paste), the menu of a scroll bar, the date and time pickers, and the file dialog that Avalonia draws itself on a
  Linux without a portal. FileCat has a message for each of them now (area `Fluent` of `FileCat.App`), and `Services/LocalizedApplication.cs` puts them into the resources of the application, where they come before the theme's.
- **Every application object calls it**: the product, the alert before a refused start, the applications of the two test projects with windows, and both picture tools. `LocalizedApplicationTests` holds each of them to it.
- **The macOS application menu** has FileCat's items "About FileCat" and "Settings…" at its top, from the titles of the two commands. Until now it said "About Avalonia", which showed Avalonia's own window. The items below them
  (Services, Hide, Hide Others, Show All, Quit) are Avalonia's and stay in English (known limitation K-2).
- **filecat-tui** needs no change: `TerminalGuiTextAuditTests` reads the three terminal programs and finds no dialog, wizard, file dialog or message box of Terminal.Gui, the types that bring texts of their own.

An English user on macOS sees the two items; [UNRELEASED.md](../../release/UNRELEASED.md) says so. On Windows and Linux nothing changes in English: the 33 English messages are the theme's own words, which
`FluentTextOverrideTests.English_catalog_equals_the_themes_own_texts` compares with the theme at run time.

## Where the plan's text did not hold

1. **The menu has to exist earlier.** The plan attaches the menu when the window has been made. Avalonia looks for the application's menu before that, between `Initialize` and the end of the start, makes one with "About Avalonia"
   when there is none, and does not notice another one that is set later (read in the source of `Avalonia.Native` 12.1.4). FileCat gives the application an empty menu in `Initialize` and puts its items at the start of it when the
   window exists. `UI_AND_PLATFORMS.md` §4.3 says it this way now.
2. **One message has a shorter name than its key.** `ManagedFileChooserOverwritePromptFileAlreadyExistsText` has 54 characters and rule V-02 allows 48. The message is `ManagedFileChooserOverwritePromptQuestionText`; the test names
   this one exception.
3. **"Page Up" and "Page Down" are items of a menu here**, not keys. Rule V-12 took them for names of keys, which a translation has to leave to the placeholder of a key. The rule does not report a `menuItem` whose whole text is one
   of the two; every other text is judged as before (`ValidatorTests`, `CATALOG_FORMAT.md`).

## Tests

| Run | Where | Result |
|---|---|---|
| `FluentTextOverrideTests`, `LocalizedApplicationTests`, `MacMenuTests` | Windows, ordinary rights | 12 passed, 0 failed, 0 skipped |
| `TerminalGuiTextAuditTests` | Windows, ordinary rights | 1 passed |
| `FileCat.App.Tests`, both CI shards | Windows, medium integrity | focus 1,553 passed, 0 failed, 156 skipped; remainder 3,090 passed, 0 failed, 204 skipped |
| `FileCat.Rendering.Tests`, `FileCat.Terminal.Tests`, `FileCat.Application.Tests` | Windows, medium integrity | 1,164 / 714 / 24 passed, 0 failed, 11 / 696 / 26 skipped |
| `L10N-TESTS` | Windows, medium integrity | 2,365 passed, 0 failed, 1 skipped (`Release_form_has_no_test_language`, which needs the release form) |
| `L10N-TESTS`; the three classes of `FileCat.App.Tests`; `TerminalGuiTextAuditTests` | Ubuntu 24.04 (WSL) | 2,360 passed, 6 skipped; 12 passed; 1 passed; 0 failed |
| `BUILD`; the picture tool outside the solution (`eng/Screenshots`) | Windows | 0 warnings, 0 errors |
| `CHECKS` | Windows | 0 errors; `check --package L-B9a` 0 findings |

`MacMenuTests` runs on every system: it presses the two items of the menu that FileCat builds. What macOS shows in its menu bar is gate G-EX7-MAC.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), numbers 68 to 71.

## Open

- Gates G-EX7-MAC and G-EX12-GUI need a session of a test account on a Mac. Their default holds meanwhile: limitation K-2.
- The alert before a refused start on macOS still shows "About Avalonia" in its menu: it has no commands that an item could run.
- Idea for later: Avalonia's own items in the application menu could get FileCat's texts, because their menu is FileCat's now. That would end limitation K-2 for them.
