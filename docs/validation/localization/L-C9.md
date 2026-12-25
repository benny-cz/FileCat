# L-C9: keyboard

2026-12-24. Commits `53e999e2f` (key names, letters of other layouts, input methods) and `0c3c57444` (menus), made on `338ae8f04` (L-C8).

## Result

- **Key names in eleven languages.** `lang/keynames.json` has the tables of `FORMATTING.md` §11.3 with display names and spoken names. A key that a table does not name takes the English name, so only the keys that differ are listed: 19 for
  Spanish, German and French, five or six for the others. filecat-tui shows the short English names in every language, and the arrows as signs.
- **Menus name keys as the rest of FileCat does.** Avalonia wrote them itself, in English and in its own way ("Alt+Return", "Ctrl+Left Arrow", on macOS signs). FileCat's items carry a chord now (`MenuKeyText`), which a copy of Avalonia's
  menu item theme shows (`Themes/MenuItemTheme.axaml`), and a screen reader hears the spoken name.
- **Letters under other keyboard layouts.** On a page of filecat-tui whose letters are commands, the letter that the same key types under a Russian, Ukrainian or Hebrew layout works too. The language of the program is asked first, then the
  others. The tables of the letters come with the languages (L-D1), so the program of today has none yet; the tests use the test languages.
- **Input methods in the file list.** An input method, as for Chinese, can compose in the quick search: the text that is being composed stands underlined behind the typed text, the candidate window opens beside it, and only the finished text
  is searched for. Another focus or another tab drops the composition, and Esc drops it first and ends the search afterwards.
- **"Review marked items…" is `Ctrl+Shift+M`.** The old `Ctrl+Alt+M` is AltGr+M on Windows, which types a character on several layouts.

An English user sees the new shortcut, the key names in the menus and the composing; [UNRELEASED.md](../../release/UNRELEASED.md) names all three.

## Where the plan's text did not hold

1. **Avalonia's own menu would have lost its keys.** The menu of a text box (Cut, Copy, Paste) is built by the theme and sets `InputGesture`, which the copied theme does not draw. `MenuKeyText.Install` gives each of these items its gesture as
   a chord.
2. **The theme is merged by `LocalizedApplication`**, not in `App.axaml`: row Q-X-4 wants it in every application object, and one place for all six is enough. The tests and the pictures show the menus of the product that way.
3. **No `KeyChordConversion`.** Row Q-L-C9-3 adds a conversion of a gesture for the six places that hold one. These six had made the gesture from the chord that they hold, so they set the chord. Avalonia's own menu uses the conversion that
   existed (`KeyMapper.ToChord`), and `KeyMapper.ToGesture` had no other user and is gone.
4. **Letters of vi mode.** §5.4 of `UI_AND_PLATFORMS.md` did not say what a twin does where vi mode takes the letter. Under a Russian layout л would have answered a question with the page's own K ("keep both files"), while vi's k answers no
   question. Such a letter has no twin there.
5. **Keys that an input method takes** arrive as `Key.ImeProcessed`, which FileCat took for a key without a meaning; each one ended the quick search. They are no chord now.
6. **The tab menu.** Its items "Move tab left" and "Move tab right" had their default keys written in the code, also after a person had changed them and also on a tab that the keys do not act on; "Close tab" showed no key. The three show the
   bound key now, on the active tab only.

`UI_AND_PLATFORMS.md` §3.3, §3.4 and §5.4, `FORMATTING.md` §11.3, `RIGHT_TO_LEFT.md` §2.1 and `TESTS.md` §5.1 say so now.

## The sweep's check

`Invoke-LayoutSweep.ps1 -Languages qps-ploc -Sizes 1280x720 -Check MenuKeys -Out artifacts/l10n/layout/L-C9`: 279 pictures for each of the two languages. The report lists every menu item with its command, whether that has a key, the key text
and what a screen reader hears. Of 2,601 menu items in English 273 run a command with a key. The first run found one item without its key, "Close tab" in a tab's menu (point 6 above); no item sets `InputGesture`.

## Tests

New: `LayoutTwinTests`, `DefaultGestureTests`, `QuickSearchCompositionTests`, `MenuKeyTextTests`, `MenuItemThemeTests`; more in `KeyNamesTests` (every table that the repository has, and the key names that the desktop app and filecat-tui can
produce). `CommandSearchTests` and `FindWindowTests` read the key text where they read `InputGesture`.

Windows, ordinary rights, commit `0c3c57444`, 2026-12-24, processors 0 to 7 at idle priority:

| Project | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| App, shard focus | 1,716 | 1,560 | 0 | 156 |
| App, shard remainder | 3,369 | 3,166 | 0 | 203 |
| Rendering | 1,176 | 1,165 | 0 | 11 |
| Terminal | 1,546 | 849 | 0 | 697 |
| Localization | 2,408 | 2,407 | 0 | 1 |
| Application | 50 | 24 | 0 | 26 |

The skipped tests need Linux, macOS, administrator rights or a test disk. On Linux and macOS they passed in the whole runs of the merge request ([L-C7](L-C7.md)). The six checks of the tool: 0 errors; `check` has no finding in a converted part and the ratchet's
limits are unchanged.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), numbers 107 to 113.

## Open

- **G-EX6-KEYS**: real keyboard layouts (German, Czech, French, Russian, Hebrew) and the Chinese input method on Windows, on Linux and on macOS, in virtual machines of its own. The gate also records which character the four punctuation
  shortcuts produce on each layout (known limitation K-13).
- The tables of the letters under other layouts come with L-D1; `LayoutTwinTests` reads them from `lang/languages.json` as soon as they are there.
