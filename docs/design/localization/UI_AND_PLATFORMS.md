# FileCat localization: user interface and platform integration

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. Sections 1 to 6 specify the user interface
of both front ends; sections 7 to 9 the installers and the files FileCat gives to Windows, Linux and macOS.
`RIGHT_TO_LEFT.md` has the direction rules and `FORMATTING.md` the text inside messages.

## 1. The language setting

### 1.1 Where it is

- **Desktop.** The first row of Settings → Appearance: a combo box. Its label is the message "Language"; when the
  UI language is not English, the label is followed by "(Language)" in English, so that a person who landed in a
  language they cannot read finds the row. A globe icon stands before the label: the icon of the command
  `app.language`, a new entry of `CommandIcons` made of that file's `Circle` part and one part with the path
  `M8,1.5 C5.2,4 5.2,12 8,14.5 C10.8,12 10.8,4 8,1.5 M1.5,8 L14.5,8` (a meridian and the equator; FileCat's own
  drawing). Like every other value of the dialog, the selection is applied when the dialog is closed with OK
  and dropped with Cancel; `LanguageChoiceFile.Update` is called only when OK is pressed with another item
  selected than the dialog opened with.
- **A build without a second language.** `LanguageRegistry.HasChoice` (new) is true when `All` holds an enabled
  language besides English; a test language counts in a build that contains it. While it is false (a Stage C
  release before any translation is enabled, the English-only build of main plan §7.5.6, a build whose
  languages are all disabled), nothing of this section exists for the user: the Settings row is not created,
  `CommandRegistry.CreateDefault` does not register `app.language` (so the command search, the keyboard
  reference, the shortcut editor and the screenshot sweep do not have it), the terminal's actions list has no
  "Language…", and the About dialog has no language line. `LanguageSettingTests` and `LanguagePageTests` each
  have a method for this state.
- **Command.** `app.language` (`CommandIds.Language`), title "Language…", category Application, no default key,
  no key-bar label, the description "Choose the language of FileCat's interface." and the keywords
  "locale;translation;interface language". It stands in no menu and opens Settings on that row. The command
  search finds it by its English title in every UI language (§6).
- **Terminal.** The action "Language…" in the actions list, directly after "Theme…" and with no key of its
  own, opens the language page (§1.7).
- **Administrator window, elevated terminal session, FileCat run as root.** The row and the page show the
  current language and are read-only. The sentence beside them is, in the Windows administrator window, "The
  administrator window uses the language of the window that opened it."; in a FileCat that was started as root
  on Linux or macOS, "FileCat run as root uses English unless it was started with --ui-language."; in the
  terminal, "An elevated session uses English unless it was started with --ui-language."
- **The terminal's language page** lists a language by its endonym when `TerminalLanguage.CanShow` is true for
  it, and otherwise by its English name with the reason (§5.5): an ASCII terminal would draw the endonym as
  question marks, and one that escapes right-to-left names would draw a Hebrew endonym as an escape. The page
  stays usable there, because the choice it writes is also the desktop's. The notice of §5.5 always uses the
  English name.

### 1.2 The list

| Position | Item | Shown as |
|---|---|---|
| 1 | System default | "System default ({language})", where {language} is the endonym of the language FileCat would run in with that choice now: `Loc.Resolve("System")` (main plan §4.7.6). That is the matched language when it is Reviewed, and "English" when nothing matches or the first match is a Preview language, before and after its offer |
| 2 | English | English |
| 3 … | Every enabled language in the order of `lang/languages.json` (Latin-script languages by endonym, then Cyrillic, then Hebrew, then Chinese) | Its endonym; a Preview language as "{endonym} (Preview)", with the word Preview in the current UI language |

- Each item's tooltip and accessible name add the language's English name: "Deutsch, German, Preview".
- The endonyms (main plan §5.1) are shown in their own script and direction, isolated, in every UI language.
- A language whose font is missing (`FontCoverage.Covers` is false, §2.6) is listed by its English name instead
  of its endonym, which could not be drawn; choosing it shows the font notice with the restart prompt.
- Test languages appear only in a build that contains them, after a separator, with their IDs. In such a build
  a stored test ID is honored at start (main plan §4.7.5), so choosing one works like choosing any language.
- **A stored value that has no item** (an ID this build does not register, which may be a newer FileCat's, or
  a language that is disabled in this version): the list gets one more item at its end, "{name} (not included
  in this version)", with the language's English name when the registry knows the ID and the ID itself
  otherwise. It is the selected item when the dialog opens, so that OK without a change writes nothing and the
  stored value is kept.

### 1.3 The Preview offer

When FileCat starts with "System default", the first language the system list matches is Preview, and
the offer has not been recorded for this front end (main plan §4.7.4 and §4.7.5), the desktop application shows
the **language offer card**:

> **{endonym}**
> (in the offered language) FileCat is available in {endonym}. This translation is a Preview: it was drafted with
> AI assistance and a native speaker has not reviewed it yet.
> (in English, smaller) FileCat is available in {English name} as a Preview translation, drafted with AI assistance
> and not yet reviewed by a native speaker.
> [ Use {endonym} (Preview) ]  [ Keep English ]  [×]

- **It is not a notification.** FileCat's notification area holds one text with fixed buttons, and every later
  notification replaces the one on screen; several are raised at start. The card is its own element:
  `LanguageOfferCard` in `MainWindow.axaml`, in the row of the notification area, aligned to the top and centered
  (`MaxWidth` 640), below `OverlayHost` in the Z order; bound to `MainViewModel.LanguageOffer`
  (`LanguageOfferViewModel?`, new, `src/FileCat.App/ViewModels/LanguageOfferViewModel.cs`: the strings `Endonym`,
  `OfferedText`, `EnglishText`, `UseText`, `KeepEnglishText`, `CloseName` and `Announcement` (the two
  paragraphs joined by a space), `FlowDirection OfferedDirection`, and the commands `Use`, `KeepEnglish`,
  `Close`). The card is a `Border` with the notification area's style class `notification`, in the same grid
  row, with `HorizontalAlignment="Center"`, `VerticalAlignment="Top"`, the margin `24,22,24,0` and `MaxWidth`
  640. Inside it: the endonym as a text block of the class `dialogTitle`; the offered-language paragraph, which
  wraps and binds its `FlowDirection` to `OfferedDirection`; the English paragraph with the classes `small` and
  `muted`, left to right; and a wrap panel with the three buttons. The card's `AutomationProperties.Name` is
  bound to `Announcement` and its `AutomationProperties.LiveSetting` is `Polite`, which is how the notification
  text is announced today [code: `MainWindow.axaml`].
- **When.** `App.axaml.cs` sets `LanguageOffer` from `LanguageDecision.PreviewOffer` in a call posted at
  background priority from the main window's `Opened` event, after the start-up notifications have been raised.
  The card does not take the focus. Its three buttons are tab stops after the notification area, and its
  accessible name is the two paragraphs, announced once (polite). Escape does not close it; `Notify` does not
  touch it; it has no entry in the notification history.
- The first paragraph and the first button are rendered in the offered language (`Loc.LanguageScope`, main plan
  §4.4); the English paragraph, "Keep English" and the close button's name are English.
- **Use …** stores the language as the choice, records the offer, closes the card and opens the restart prompt
  (§1.4).
- **Keep English** stores English as the choice (`"language": "en"`), records the offer and closes the card. The
  person has answered: a later release in which the language is Reviewed does not switch them.
- **When the file cannot be written** (`LanguageChoiceFile.Update` returns false: a read-only or full settings
  folder): after "Use …" or "Keep English" the card stays open and FileCat raises the error notification "FileCat
  could not save the language setting. The setting stays as it was."; after Close the card closes without a
  message and appears again at the next start. The Settings dialog raises the same notification when its OK
  cannot write the choice, and shows no restart prompt then; the terminal's page shows the sentence on its
  status row.
- **Close (×)** records the offer and stores no choice: the language setting stays "System default".
- If FileCat ends while the card is still open and untouched, nothing is recorded, and the card appears at the
  next start.
- filecat-tui shows the offer as a start notice (§5.9), in the offered language followed by English: "FileCat is
  available in {endonym} (Preview). Actions → Language…". The message has two width steps; the second holds the
  offered-language sentence alone, and the row is cut with the cut mark when even that is too wide. It records
  the offer when the row has been drawn. The member that renders it is a third site of `Loc.LanguageScope`
  (`CONVERSION_RULES.md` §9.5). The two front ends record separately (`previewOffered.desktop`, `previewOffered.terminal`), so a start of
  the terminal program does not use up the desktop's offer. If the terminal cannot show the language (§5.5),
  there is no offer.
- An elevated or root process never offers.
- **Fonts and direction of the offered text.** The card shows text in a language that is not the UI language.
  `FontFallbackPlan` therefore registers the Simplified Chinese fallback also when the decision's offer is Chinese
  (§2.6). When `FontCoverage.Covers(offered language)` is false, the card is not shown and nothing is recorded:
  the person would see empty boxes. The paragraph and the button in the offered language get their
  `FlowDirection` from that language, so a Hebrew offer reads from the right inside the English window.

**A stored language that this version does not include** (it was disabled for a release, main plan §7.5.6): the
front end shows once per language, as an ordinary notification on the desktop and as a start notice in the
terminal (§5.9), the message marked `english`: "FileCat uses English: {language} is not included in this
version.", with the language's English name (the text is English), and records the ID in
`disabledNoticeShown` in the same call that raises the notification or draws the row; a failed write means
the notice is shown again at the next start. The stored choice is kept, so a later version that includes the
language uses it again.

### 1.4 Changing the language, and the restart

When the Settings dialog is closed with OK and the Language row's selection differs from the stored choice,
FileCat writes `language.json`. If the language that the new choice selects (`Loc.Resolve(choice)`: resolved as
at start, with the rule for Preview languages) differs from the language FileCat is running in, it then shows
the **restart prompt**, an overlay dialog of its own (`IDialogService.ShowCustomAsync`; its title is the row's
label in the running language, with "(Language)" after it when that language is not English), after the
Settings dialog has closed and its other values are applied:

> (new language) FileCat uses {endonym} after a restart.
> (current language) FileCat uses {endonym} after a restart.
> [ Restart now ]  [ Later ]

- The buttons are in the new language; "Restart now" is the default button, and Escape is "Later". When the two
  languages are the same, nothing is shown. The offer card's "Use …" button opens the same prompt.
- The paragraph and the buttons in the new language are rendered inside `Loc.LanguageScope` and get their
  `FlowDirection` from that language, as on the offer card. They are drawn with the fonts of the running
  process: for Chinese, whose fallback is registered at start only (§2.6), the glyph forms may be those of
  another Han font until the restart, which is accepted for this one paragraph. When
  `FontCoverage.Covers(new language)` is false, the prompt has the running language's paragraph alone and
  its buttons are in the running language.
- **Restart now** asks `AppRestart.CanRestart`, which is the test FileCat's own exit uses
  (`MainViewModel.CanCloseImmediately(reviewAnalyses: true)`). When it is false, FileCat shows an alert with the
  first cause that applies, followed by "The language changes when you start FileCat again.":
  "An operation is still running." (a plural message: "{count} operations are still running."), "A hex editor
  window has unsaved changes.", "Disk usage analyses are open and not saved." Nothing is stopped or discarded for
  a restart.
- Otherwise `AppRestart.Request` closes the main window through the ordinary close path, so that everything an
  exit saves is saved, and the new process is started at the end of the application's exit handler (main plan
  §4.7.7 gives its command line).
- **Later** closes the prompt. The Language row then shows "{endonym} (after restart)".
- **An override decides this run.** While the argument `--ui-language` or the variable `FILECAT_UI_LANGUAGE`
  decides the language (main plan §4.7.7), the row shows under the list "Set by --ui-language for this run."
  (or "Set by FILECAT_UI_LANGUAGE for this run."). A choice is still stored (this is how a person who started
  FileCat with `--ui-language en` to get out of a language they cannot read changes the setting), and instead of
  the restart prompt FileCat shows, after every OK that changed the row, in the running language, "FileCat uses
  {endonym} when it is started without that setting." with one button, OK; {endonym} is that of
  `Loc.Resolve(choice)`, also for "System default".
- **A file from a newer FileCat.** When `language.json` carries a higher `schemaVersion` than this program knows,
  the row is read-only and says "This setting was saved by a newer FileCat. Change it there."
- filecat-tui shows the sentence on its status row with the quit key, in the running language: "FileCat uses
  {language} after you start it again. {quit} quits.", where {language} is the endonym when
  `TerminalLanguage.CanShow` is true for the new language and its English name otherwise.

### 1.5 Finding the way back

A person who cannot read the current language can: use the "(Language)" label; search the commands for "Language";
start FileCat once with `--ui-language en`; or delete `language.json`. `docs/SUPPORT.md` gets these four ways as
a section "FileCat is in a language I cannot read" (main plan §7.5.7 has the text; package L-D6 applies it
with the other documents; Stage W translates that document).

### 1.6 Where the state is shown

- The About dialog: "Language: {endonym}" and, for Preview, "Preview: drafted with AI assistance; not yet reviewed
  by a native speaker." For Reviewed, "Reviewed by {names}." when the language's `reviewers` field is not
  empty: `UiLanguage.Reviewers`, which the registry resource holds (`CATALOG_FORMAT.md` §10.1), joined as a
  list of names.
- The diagnostics archive's `environment.txt` (main plan §4.12.4).

### 1.7 The terminal's language page

`LocalTerminalSession.Language.cs` (new; the page kind `Language`), drawn like the theme picker:

| Row | Content |
|---|---|
| 0 | The heading: the cat mark and "FILECAT / LANGUAGE" (a message; the product name is not translated) |
| 1 | "Now: {language}" with the running language, and after it the sentence of §1.4 when an override decides this run |
| 2 | The read-only sentence of §1.1 in an elevated or root session; the sentence for a file of a newer FileCat; else empty |
| 3 … | The list of §1.2, one item per row, the chosen one marked like the focused row of the theme picker: "System default ({language})", "English", each enabled language ("{endonym} (Preview)" for a Preview one), and the extra item for a stored value without an item. A language that `TerminalLanguage.CanShow` refuses is listed by its English name, followed by the reason of §5.5 |
| Last | The hint row, a `fit` message with two steps: `{up}/{down} Choose   {enter} Use   {esc} Back` and `{enter} Use  {esc} Back` |

The cursor starts on the stored choice, which has the mark "(chosen)" behind it. Up and Down move, Home and End
jump, Enter stores the focused item with `LanguageChoiceFile.Update` (nothing
is written when it is the stored one) and returns to the panels with the sentence of §1.4 on the status row
when the resolved language differs from the running one, or always while an override decides this run; when the
file cannot be written the page stays, with the sentence of §1.3 on the row above the hints. Escape returns
without a change. In a read-only
state Enter does nothing and the hint row is `{esc} Back` alone. The page has one scenario per state in
`TerminalScenarios.cs` (the list, the read-only session).

## 2. Layout

### 2.1 Sizes every layout must hold

| Window | Scaling | Font size setting | Languages |
|---|---|---|---|
| 640 × 420 (the minimum) | 100 % | default (Compact density) | `qps-ploc`, `qps-ploca`, `qps-plocm`, every enabled language on Windows |
| 1280 × 720 | 100 % | default | `qps-ploc`, `qps-ploca`, `qps-plocm`, every enabled language on each system |
| 853 × 480 | 150 % (the logical window a 1280 × 720 screen leaves) | default | `qps-ploc`, `qps-ploca`, `qps-plocm` |
| 1280 × 720 | 100 % | Comfortable density, list font 24, content font 32 | `qps-ploc` |
| 1280 × 720 in the theme DOS Commander, one of the three themes whose interface font has a fixed width, about 1.4 times the width of the proportional one [estimate from the font metrics; not measured] | 100 % | default | `qps-ploc`, every enabled language (the per-language runs on Windows only, `TESTS.md` §14) |
| Every other window at its own `MinWidth` × `MinHeight` (Disk usage 360 × 360, a report window 240 × 280, the hex editor 620 × 360, the comparison windows 600 to 640 × 300 to 320 [source]) | 100 % | default | `qps-ploc`, `qps-ploca`, `qps-plocm`, every enabled language (the per-language runs on Windows only) |

Pair each preset with an English capture on the same system. Render scaling does not change a layout, only the logical size does [EX9]: 200 % on a 1280 × 720 screen is the
640 × 420 row. The first three rows size the main window; a window that a command opens comes up at its default
size in them, and the last row is the run that resizes each such window to its own minimum (the sweep's
`--min-size` option, `TESTS.md` §5.1). The sweep also pictures scenes that no command opens, five from the start: a copy that is
paused, an operation that waits for a decision, an interrupted operation at start (so that the Operations strip
is measured with its buttons), a quick search without a match, and the notification that offers to restore the
previous workspace (the notification's row with its fourth button).

"Hold" means: the layout report of `TESTS.md` §5.1 (the tool of package L-A9) shows, for every pictured window,
dialog and popup, no text control that is cut without an ellipsis, broken inside a word that would fit on a
line of its own, overlapping another control or outside its own top level, and no trimmed text outside the
places of §2.4, **where the English picture of the same size has none** (the report compares control by
control, as experiment EX9 did). A popup is its own top level: a menu that is wider than the window it belongs
to is not "outside its window".

### 2.2 Rules by kind of control

The implementer applies the rule of the control's kind to every finding of the layout report; no other change is
made for length.

| Rule | Control | Change |
|---|---|---|
| R-L1 | A control with a fixed `Width` that shows text (`src/FileCat.App` holds 281 numeric `Width`, `MinWidth` and `MaxWidth` assignments and 19 pixel grid columns [EX9]; the layout report finds the ones that cut text) | `Width` becomes `MinWidth` with the same value; the control takes its text's natural width up to its container |
| R-L2 | A row of buttons | The buttons keep their natural widths (minimum 72); the row wraps onto a second line, aligned to the end, when it is wider than its container. Order and default button do not change [EX9: the four theme buttons of Settings → Appearance do not wrap today]. The action buttons of an operation's row in the Operations strip (`OperationsView.axaml`: a horizontal stack in an `Auto` column beside the title and the progress bar) are such a row: they become a wrap panel aligned to the end, so that longer labels do not push Pause and Cancel out of a 640-pixel window. The quick-search row of a panel (five text blocks in a horizontal stack, the "no match" warning last) and the button row of the notification area (three buttons and a fourth that appears with some notifications) become wrap panels in the same way |
| R-L3 | A label beside a field | The label column sizes to its widest label, up to 40 % of the dialog's width; a longer label wraps |
| R-L4 | Text in a place that cannot grow: function-key bar cells, tab headers, column headers, toolbar captions, status segments, cells | `TextTrimming` with the character ellipsis; the full text is the tooltip and the accessible name. These places are the list of §2.4, where trimming is by design. No length limit is derived from a control's room: the only limits of this kind are the two this plan fixes, `cells` 9 for key-bar labels (R-L9) and `max` 80 for command titles (R-L10) |
| R-L5 | A dialog with a fixed width | The width becomes a minimum; the dialog grows to its content up to the owner's width minus 40; body text wraps |
| R-L6 | Check boxes and radio buttons | A row of them is a wrap panel: an item moves to the next line before any caption is broken. A caption wraps only when it alone is wider than the row [EX9: the Find window's nine options at 640 width] |
| R-L7 | Every text block that explains (dialog body, description under a field or a list, note) | `TextWrapping.Wrap`, never `WrapWithOverflow` and never trimming, so that the text takes more lines and a word longer than the line (a German compound, the pseudo-language's long word) breaks instead of overflowing [EX9: one-line descriptions inside dialog cards with a `MaxWidth` trim today]. Such a break is not a finding: the report's flag `brokenWord` is set only for a word that is not wider than its control |
| R-L8 | The file list's columns. A column's width is a stored number (`ColumnChoice.DefaultWidth`; `ColumnSetting.Width`, saved per profile), scaled by the width of a digits-only sample; only the date columns follow a formatted sample [source: `FileListControl.cs`, `Columns.cs`]. Translated headers and the Size column's words get no more room from that | A column is drawn at the larger of (a) its stored width times the scale and (b) its minimum for the language: the width of its translated header plus the sort mark and the cell padding (the two constants the control uses today), and for the Size column also the widest of these texts: `Fmt.Size(999_999, SizeStyle.Compact)`; the compact rendering of 99.9 of each unit from MB to EB; and the kind tags `<UP>`, `<DIR>`, `<LINK>`, `<SHARE>`, `<KEY>`. All are measured with the list font at its current size by the function that measures a cell (`CellText`), once per language and font, not per repaint. A saved width below the minimum is raised when drawn and is not rewritten, so a profile shared with an English FileCat keeps its numbers. Dragging a column's border stops at the minimum |
| R-L9 | The function-key bar | Twelve equal cells stay. A label has `cells` 9, the width of the longest English label of the command registry ("Duplicate"), counted as terminal cells so that a Han character counts as two: a label has 83 to 91 px at 1400 width and 20 to 28 px at 640 [EX9], which gives about 73 to 81 px at 1280 and 38 to 46 px at 853 [estimate, interpolated], and a letter of the interface font takes about 6.1 px, more in Cyrillic. A reviewed label therefore fits wherever the English one fits. The style guides allow abbreviations here (`TRANSLATION_GUIDE.md` §5.0). At widths where a label does not fit it trims by R-L4; at 640 width every label trims today, English included. The key number is never trimmed |
| R-L10 | Menus and context menus | The Fluent theme caps a menu's width at 456 (its resource `FlyoutThemeMaxWidth`) and cuts a longer item without an ellipsis [EX9: 473 of 1,497 flag instances]. FileCat's application resources set `FlyoutThemeMaxWidth` to 720. A command title has `max` 80 (the longest English title has 48 characters): a menu spends about 208 px on icon, padding and shortcut, which leaves 512 px of a 720-pixel menu, about 84 letters at the default text size [EX9: 6.1 px per letter]; the menu item theme of §3.3 gives the header `TextTrimming` with the character ellipsis, so that a title that is still too wide (larger text sizes) ends in an ellipsis instead of being cut |
| R-L11 | Tooltips and notifications | No change: they size to content up to their caps (420 and 520) and wrap |
| R-L13 | The menu bar | Today `MenuRow` is a grid with the columns `Auto,*` and the menu in the first: a menu bar wider than the window is cut by the window's edge, and the menus beyond it cannot be reached with the pointer [EX9: 907 px under `ploc` against 391 in English]. `MainMenu` gets a wrap panel as its items panel, and `MenuRow`'s columns become `*,Auto` with the search box in the second. `FitCommandSearch` then decides in this order: `natural` is the sum of the top-level menu items' desired widths; `room = MenuRow.Bounds.Width - natural - the search box's margins`; when `room` is at least 120 and no overlay is open, the search box is visible with the width `min(room, 300)` and the menus stand in one row; otherwise the search box is hidden, as today, and the menu has the whole row and wraps onto a second row when `natural` is wider than it |
| R-L12 | The placeholder text of a text box | A text box cannot wrap or trim its placeholder; a longer one is cut at the box's edge [EX9: seven boxes]. The same text is set as the box's tooltip and accessible help by `Placeholder` (new, `src/FileCat.App/Controls/Placeholder.cs`), so a cut placeholder loses nothing: `Placeholder.Set(TextBox box, string text)` sets `PlaceholderText` and, whether the text fits or not, `ToolTip.Tip` when the box has no tooltip of its own and `AutomationProperties.HelpText` when it has no help text of its own (a box's own tooltip or help text stays). AXAML uses the attached property `Placeholder.Text`, whose change handler calls `Set`. For a box whose content is left to right in a right-to-left language, see `RIGHT_TO_LEFT.md` §2.4. No code sets `PlaceholderText` itself (`PlaceholderTests`), and no placeholder is reworded |

No message is shortened by code to make it fit, and no font is scaled down.

### 2.3 Layouts found by experiment EX9

Experiment EX9 rewrote every visible text of 233 pictures (the main window, 48 dialogs, 7 windows, menus,
popups, tooltips, the pages of Settings) with three pseudo-languages and compared each control with its English
twin. Nothing overlapped; the defects are cut texts and, at the minimum width, a menu bar that leaves the window.
`EXPERIMENTS.md` EX9 has the 79 affected pictures. By cause:

| Cause found | Flag instances (of 1,109 over all runs) | Rule | Package |
|---|---:|---|---|
| Menu and context-menu items cut by the 456-pixel cap | 478 | R-L10 | L-C3 |
| The menu bar wider than the window | 12 off the window at 640 width | R-L13 | L-C3 |
| Function-key labels in their twelve equal cells | 120 | R-L9, R-L4 | L-C3 |
| Dialog cards with a fixed `Width` (592, 860, 805, 700) | 130 | R-L5 | L-C4 |
| One-line descriptions inside cards with a `MaxWidth` (760, 720, 560, 680, 840) | 58 | R-L7 | L-C4 |
| The pages of Settings (`MaxWidth` 600 and 620), with the button row of the Appearance page | 15 | R-L7, R-L2 | L-C4 |
| Label columns given in pixels (145, 200) | 17 | R-L3 | L-C4 |
| Text blocks with their own `MaxWidth` (free space, command prompt, role label, status at the right) | 27 | R-L4 (trimming by design, with tooltip) | L-C3 |
| No fixed size above: status lines of panels and viewers | most of 348 | R-L4 (§2.4) | L-C3 |
| No fixed size above: rows of check boxes at the minimum width; placeholder texts | the rest of 348 | R-L6, R-L12 | L-C4 |

The probe's list is the starting work list of packages L-C3 and L-C4. It overstates sentences that hold values
(the probe lengthened the values too) and it did not reach windows that open only from other windows, so the
layout report on the converted product, run with `qps-ploc`, `qps-ploca` and `qps-plocm`, is what the packages
are accepted by.

**Dialog fixtures.** [DIALOG_COVERAGE.md](DIALOG_COVERAGE.md) maps all 156 baseline application calls to
`ShowCustomAsync` to fixtures and assertions. It also covers shared dialog renderers, tool windows and
system-owned surfaces. The history browser has separate setup for complete unindexed recovery, pending restore,
opaque removal and the refusal for a truncated copy. Apply covers one-item and many-item title arguments.

Apply §2.2 to each presented branch at the sizes in §2.1, including overlays hosted by the main window.
Required evidence is keyed by builder/member, branch, owner and checkpoint. The captured title is descriptive.
Use DIALOG_COVERAGE §5 for system-owned surfaces and their exact native checks. Replayed service results
provide headless fixtures for the FileCat-owned geometry, including privileged, remote and failed states.

### 2.4 Trimming that is by design

These trim with an ellipsis by design, keep their full text as tooltip and accessible name, and are not
findings:

| Place (the report's `place`) | At which sizes |
|---|---|
| `name`: file and folder names in lists, tabs and titles (user data) | Every size |
| `pathLine`: the path line | Every size |
| `cell`: the value cells of FileCat's lists | Every size |
| `status`: the status rows of panels and viewers, with the free-space label, the role label and the status text at the right | Every size |
| `commandPrompt`: the prompt before the command line | Every size |
| `toolbar`: toolbar captions | Every size |
| `keyBar`: function-key bar labels (R-L9) | Widths below 1280 |
| `columnHeader`: the file list's column headers | 640 width (above it rule R-L8 gives a column its header's width) |
| `tabHeader`: tab headers that are not names | 640 width |

The sweep learns a control's place from `tests/FileCat.Screenshots/trim-places.txt` (package L-C3): one line
per selector, `name:<x:Name>`, `class:<style class>` or `type:<control type>`, a tab, and the place; a text
is in the place of the nearest element, itself or an ancestor, that a line matches. Its first content names
the elements of the main window and the panels: `name:StatusBar`, `name:FreeSpaceLabel`, `name:StatusRightText`
and `name:RoleButton` are `status`; `name:CommandPrompt` is `commandPrompt`; `name:Toolbar` is `toolbar`;
`class:fkeylabel` is `keyBar`; `name:TabStrip` is `tabHeader`; `type:PathLine` is `pathLine` [code: the names
are those of `MainWindow.axaml`, `PanelView.axaml` and `Styles.axaml`]. The viewers' status rows get an
`x:Name` in the same package and a line each. Drawn controls say the place of each text they report
(`TESTS.md` §5.1).

### 2.5 Text size settings

The interface's own text has two sizes, set by the row density: 14 px (Compact) and 15 px (Comfortable)
(`ReadabilityPolicy.ApplyDensity`). The list font (9 to 24) and the content font (9 to 32) apply to the controls
that draw themselves. The system's text scaling multiplies every length. The table of §2.1 fixes the combinations that must be clean; outside them the rules of §2.2 still apply
(text wraps or trims with its tooltip), but a clean report is not required.

### 2.6 Fonts

FileCat ships no font (decision D-L51). What it must prevent was measured [EX4]:

- Latin with diacritics and Cyrillic are drawn by the first font of every shipped stack on every system tried,
  with no missing glyph and no change of row height. Hebrew is drawn by the first font on Windows and by a
  fallback font elsewhere.
- **On Windows, Simplified Chinese is drawn with a Japanese font** (Yu Gothic UI) and, for the characters that
  font lacks, with a Traditional Chinese one (Microsoft JhengHei UI), inside one word; the installed Simplified font
  is never chosen. Setting the UI culture to Chinese does not change this.
- **On Fedora with the Noto fonts installed, Chinese is drawn with the Korean variant** (Noto Sans CJK KR) and
  Hebrew with Noto Sans Hebrew, which calls itself "Light" there and is drawn in the normal weight. On Ubuntu without Noto CJK, Chinese comes from Droid Sans
  Fallback and Hebrew from DejaVu Sans. On macOS the system's fallback already gives PingFang SC.
- On a minimal Fedora (Cantarell and Noto Sans only) 18 of 21 Hebrew glyphs and 11 of 14 Chinese glyphs are
  missing: the case of the missing-font notice below.
- A family written later in a font list ("Segoe UI, Microsoft YaHei UI") is **not** used for fallback.
- A fallback registered with Avalonia at start (`FontManagerOptions.FontFallbacks`) is used: all Han characters
  then come from it, in every stack.

**Mechanism.** `LocalizedApplication.Configure(AppBuilder)` (`RIGHT_TO_LEFT.md` §2.1), which
`Program.BuildAvaloniaApp`, the screenshot tools, the test applications and the start-up alert all call, passes
one `FontManagerOptions`: the existing Linux default family, and `FontFallbacks` from
`FontFallbackPlan.For(LanguageDecision)`: a list of (family, Unicode range) pairs, for the UI language and for
the language of a Preview offer (§1.3). The UI language is final at that
point (main plan §4.7.6). For each row below, the plan takes the first family of the list that is installed
and registers it for the row's ranges; a row without an installed family registers nothing. A family is
installed when `SkiaSharp.SKFontManager.Default.MatchFamily(name)` returns a typeface whose `FamilyName`
equals the name without regard to case: that is the drawing library Avalonia draws with, so its answer is the
one that counts, it needs no running Avalonia, and it asks about at most five names instead of listing every
font [assumption: `FileCat.App` reaches SkiaSharp's types through its Avalonia packages; if the compiler
refuses, the project names `SkiaSharp` in the version those packages already pin, which adds no package to
the product]. The question is asked only when a row applies (a Han language, or Linux), and what it costs
at start is part of package L-C6's evidence (`STARTUP`).

```csharp
internal static class FontFallbackPlan     // src/FileCat.App/Services/FontFallbackPlan.cs
{
    internal static IReadOnlyList<FontFallback> For(LanguageDecision decision);   // this system, its installed families
    internal static IReadOnlyList<FontFallback> For(UiLanguage language, UiLanguage? offered, HostSystem system,
        Func<string, bool> isInstalled);                                           // pure: the tests call this
}
internal static class FontCoverage         // src/FileCat.App/Services/FontCoverage.cs
{
    internal static bool Covers(UiLanguage language);                              // asks the running font manager
    internal static bool Covers(UiLanguage language, Func<int, bool> hasGlyph);    // pure: the tests call this
    internal static string NameOf(UiLanguage language);                            // the endonym, or the English name
    internal static LocalizedText? NoticeFor(LanguageDecision decision);           // what to install, or null
}
```

| When | Characters | Families, in order of preference |
|---|---|---|
| The script of the UI language, or of the language of a Preview offer, is Simplified Han | U+2E80 to U+2FDF, U+3000 to U+303F, U+3400 to U+4DBF, U+4E00 to U+9FFF, U+F900 to U+FAFF, U+FE30 to U+FE4F, U+FF00 to U+FFEF, U+20000 to U+2FFFF | Windows: Microsoft YaHei UI, Microsoft YaHei, SimSun. macOS: PingFang SC, Hiragino Sans GB, STHeiti. Linux: Noto Sans CJK SC, Noto Sans SC, Source Han Sans SC, WenQuanYi Micro Hei, Droid Sans Fallback |
| Linux, every UI language | Hebrew: U+0590 to U+05FF, U+FB1D to U+FB4F | Noto Sans Hebrew, DejaVu Sans, Liberation Sans, FreeSans |
| Any other case | | Nothing is registered: the system's own fallback decides, as today |

- With another UI language, Han characters in file names keep today's fallback (on a Japanese user's system,
  Japanese fonts): FileCat changes the fallback only for the user who chose Chinese.
- The font stacks of the themes, the list font and the content font do not change.
- In the fixed-width stacks a Han line is taller than a Latin line (measured: 1.4 px at 13 px with Microsoft YaHei
  UI in Cascadia Mono). Rows keep their fixed height; nothing was cut at 11 to 16 px in EX4. The layout report
  covers it for `qps-ploca`.
- **Missing fonts.** `FontCoverage.Covers(language)` is true for a language with an empty `sample` (every
  Latin-script language) without asking anything. Otherwise it asks, for each character of the sample,
  `FontManager.Current.TryMatchCharacter` with the normal style, weight and stretch, no family, and the
  language's culture (the answer depends on the culture [EX4], and FileCat's text objects pass the UI
  culture); it is true when every character has a face. macOS has a font of last resort for everything else, whose
  glyphs are boxes; it does not count as a face. The answer is kept per language for the process. It
  needs Avalonia's font manager, so it is called from the application's start onwards, never before.
- **The notice.** Two messages marked `english` (the language itself cannot be drawn, so they name it by its
  English name): "No installed font can show {language}. Install the package {package}." on a Linux
  distribution FileCat recognizes, and "No installed font can show {language}. Install the font {family}."
  elsewhere. The distribution is read from `/etc/os-release`: the words of `ID` and `ID_LIKE`.

  | System | Han | Hebrew |
  |---|---|---|
  | Linux, `debian` or `ubuntu` | `fonts-noto-cjk` | `fonts-noto-core` |
  | Linux, `fedora` or `rhel` | `google-noto-sans-cjk-vf-fonts` | `google-noto-sans-hebrew-vf-fonts` |
  | Linux, `arch` | `noto-fonts-cjk` | `noto-fonts` |
  | Linux, any other | the font "Noto Sans CJK SC" | the font "Noto Sans Hebrew" |
  | Windows | the font "Microsoft YaHei UI" | the font "Segoe UI" |
  | macOS | the font "PingFang SC" | the font "Arial Hebrew" |

- **When the notice is shown.** (a) At start, as an ordinary notification after the start-up notifications,
  when the UI language is not covered and `language.json` does not list it under `fontNoticeShown` (a new
  member: a list of language IDs, written through `LanguageChoiceEdit.AddFontNotice`); FileCat then records
  it. (b) In Settings, when a language that is not covered is chosen and OK is pressed: the notice is the
  first paragraph of the restart prompt, every time, and is recorded too. (c) Never for an offer: a Preview
  language that is not covered is simply not offered (§1.3). The Windows and macOS rows name fonts that ship
  with those systems, so a notice there means a damaged installation.
- Gate G-EX4-FONTS runs the EX4 probe on Linux and macOS with these fallbacks; a family that draws the wrong glyph
  forms moves behind a better one in this table. The probe is `FileCat.Screenshots <out> fonts`, with
  `--ui-language` before it (`tests/FileCat.Screenshots/FontReport.cs`).

## 3. Keyboard access

### 3.1 Access keys by language

Avalonia matches an access key against the character the keyboard types (known limitation K-1). Each language
therefore marks characters its own keyboard types.

| Language | Convention | Example |
|---|---|---|
| en, es, pt-BR, de, fr | A letter of the text, the first letter where free; a letter without a diacritic where one is free; in German ä, ö, ü, ß only when no other letter is free | `_Datei`, `_Fichier` |
| cs, sk, pl | A letter of the text without a diacritic (the national keyboards type accented letters on the digit row, and many users switch layouts); one with a diacritic only when no other letter of the text is free | `_Soubor`, `_Plik` |
| uk, ru | A Cyrillic letter of the text | `_Файл` |
| he | A Hebrew letter of the text | `_קובץ` |
| zh-Hans | A Latin capital letter in parentheses after the text and before an ellipsis | `文件(_F)`, `另存为(_A)…` |

- `lang/languages.json` records the convention as `accessKeys`: `letter` or `latinInParentheses`. Rule V-10 checks
  that the marked character fits it, that a translation has a marker exactly where the English text has one, and
  that the access keys of one group differ.
- **No call site handles a marker.** The formatter knows which messages have one (the catalog field
  `mnemonics` is a bit of the message's flags, `CATALOG_FORMAT.md` §10). It returns such a message through
  `AccessKeys.ForAvalonia(text)` where a window shows the whole of it (`Rendering.Isolates`), and through
  `AccessKeys.Strip(text)` everywhere else: inside another text, spoken, in English for a log, and in a process
  without windows. So a text read in AXAML with `{x:Static}`, a menu built from the menu model and a dialog built in
  code all get the right form, and none can bypass it.
- `AccessKeys.ForAvalonia(text)` passes the text on with its single marker. `AccessKeys.Strip(text)` gives the text
  for places that show no access key (tooltips, accessible names, the terminal), removing the parenthesized letter
  of the Chinese form with its parentheses.
- On macOS access keys do not work (known limitation K-1). There `ForAvalonia` returns the stripped text for the
  convention `latinInParentheses`, so that a Chinese menu shows no letter in parentheses that does nothing; for
  the convention `letter` it passes the marker on as on the other systems. It reads the convention from
  `Loc.Language` (`UiLanguage.LatinAccessKeys`, a bit of the registry resource); the internal overload
  `ForAvalonia(string text, bool macOS, bool latinInParentheses)` is what `AccessKeysTests` calls.
- Groups: every menu level is one group (`mainMenu`, `mainMenu.file`, …); every dialog is one group for its
  buttons, check boxes and labelled fields. The conversion assigns groups from the menu model and from each
  dialog's builder; a text used in several dialogs belongs to each of their groups.

### 3.2 Shortcuts

No default shortcut depends on the language (prompt §9). `Ctrl` shortcuts match by key, as today, so they work
under Cyrillic and Hebrew layouts by position; on AZERTY and QWERTZ a letter shortcut is the key that types that
letter. The one changed default is in decision D-L57.

### 3.3 The key bar and key names

Function-key labels are the `keyBar` messages (R-L9). Key names in tooltips and help come from `KeyNames.Display`
(`FORMATTING.md` §11).

**Menus.** Today a menu item's shortcut is drawn by Avalonia from `MenuItem.InputGesture`, with Avalonia's own
English key names ("Ctrl+Left Arrow", "Alt+Return" [EX9]), which no translation can reach. FileCat stops setting
`InputGesture` on its menu items (ten assignments: `ContextMenuFactory.cs` lines 29, 160 and 208,
`FindWindow.cs` lines 584, 594 and 618, `MainWindow.axaml.cs` line 809, `PanelView.axaml.cs` line 948,
`ViewerWindow.cs` line 378, `HexCompareView.cs` line 720, each found by searching `src/FileCat.App` for
`InputGesture`; it never used the property to handle keys: the key map does that) and sets the attached
property `MenuKeyText.Chord` instead (new, `src/FileCat.App/Controls/MenuKeyText.cs`; its type is `KeyChord?`;
a site that has a gesture as text parses it with `KeyChord.TryParse`). The property's change handler sets two
things on the item: the read-only attached property `MenuKeyText.Text` to `KeyNames.Display(chord)`, which the
theme below shows, and `AutomationProperties.AcceleratorKey` to the chord's spoken name (`FORMATTING.md` §11.3;
`KeyNames.Display(chord, KeyNameUse.Spoken)`): Avalonia's menu item peer reports that property and falls back
to `InputGesture`, so without it a screen reader would stop announcing the shortcut [doc:
`MenuItemAutomationPeer`, Avalonia 12.1.4]. A cleared chord clears both, and so does a chord without a key, which is
what a command without a shortcut gives. FileCat's menus are `Menu` and `ContextMenu` controls inside its windows on
every system. The one menu in the macOS menu bar is the application menu of §4.3: its native items show their keys as
macOS does and never used `InputGesture`.

**Avalonia's own menu.** The menu of a text box (Cut, Copy, Paste) is built by the Fluent theme, whose items do set
`InputGesture`. FileCat's menu item theme would show them without their keys. So `MenuKeyText.Install`, called by
`LocalizedApplication`, gives every item that gets a gesture the same key as a chord (`KeyMapper.ToChord`): these items
show the same key names as every other, and a screen reader hears them.

The text is shown by FileCat's own menu item theme. `Themes/Styles.axaml` has only two `Style` blocks for
`MenuItem` today and no control theme, so package L-C9 adds `Themes/MenuItemTheme.axaml`: a copy, from the
Fluent theme of Avalonia 12.1.4, of the control theme for `{x:Type MenuItem}`, of the icon theme
`FluentMenuItemIconTheme` that its template refers to, and of the four resources the two use
(`MenuFlyoutSubItemPopupHorizontalOffset`, `MenuIconPresenterMargin`, `MenuInputGestureTextMargin`,
`MenuItemChevronPathData`). The source is `src/Avalonia.Themes.Fluent/Controls/MenuItem.xaml` at the tag
`12.1.4` of Avalonia's repository (12,349 bytes, SHA-256
`627d67e3aeb2c08d5f90efa3707e90d7c92b64569999f017e049b399feb37e60`; MIT license) [source: read at that tag in
this planning]. In it the template part `PART_InputGestureText` is a text block whose text is bound to the
item's `InputGesture` through a key-gesture converter, and `PART_HeaderPresenter` is a content presenter
without trimming. The copy has three changes: the text of `PART_InputGestureText` is bound to `MenuKeyText.Text` of the templated item; that text block gets `FlowDirection="LeftToRight"`, so that a chord is never reordered; and `PART_HeaderPresenter` gets `TextTrimming="CharacterEllipsis"` (R-L10). The file's other two themes are not copied: `HorizontalMenuItem`, and the top-level item theme
`FluentTopLevelMenuItem`, which another file of the theme defines and which shows no key text. The notice row
in `THIRD-PARTY-NOTICES.md` names the copied file, its source path and tag, and the MIT license that the
Avalonia packages already carry there. `MenuItemThemeTests.Copy_matches_the_pinned_Avalonia_version` holds the version the copy was
made from and fails when the pinned Avalonia package changes, until the copy has been compared with the new
version's file and the test's version updated. English menus then show FileCat's key names (rule E-11 of
`CONVERSION_RULES.md` §6). That text block reads from left to right in every
language, as a `key` value does inside a sentence: "Ctrl+C" keeps its order in a right-to-left menu, and so do the
parts of a chord whose key has a Hebrew name. No isolate character is put into the text. Package L-C9.

How the copy takes effect: `MenuItemTheme` is a resource dictionary (`Themes/MenuItemTheme.axaml` with its class) that
declares the control theme under the key `{x:Type MenuItem}`. `LocalizedApplication` merges it into the resources of
every application object (`RIGHT_TO_LEFT.md` §2.1), so that the tests and the picture tools show the menus of the
product, and with `ApplyTo` into those of one window. Every menu item of every window and context menu then finds it
before the Fluent theme's own. Its first line is the comment
`<!-- Copied from Avalonia.Themes.Fluent 12.1.4: src/Avalonia.Themes.Fluent/Controls/MenuItem.xaml (MIT).
Changes: key text bound to MenuKeyText.Text; header trimming. -->`, from which the test reads the version
with a regular expression and compares it with the version of `Avalonia.Themes.Fluent` in
`Directory.Packages.props`. When the pinned version changes, the implementer fetches the file of the new
tag, compares it with the one of the old tag, carries any difference into the copy, and updates the comment.

### 3.4 Typing with an input method

Quick search in a panel takes its text from the window's text input, which delivers composed text. So that an
input method can compose at all while a file list has the focus, `FileListControl` answers Avalonia's
`TextInputMethodClientRequested` with a client that **supports pre-edit text**. On Windows Avalonia suppresses the
system's composition window and gives the text being composed only to a client that supports it [doc:
`WindowImpl.AppWndProc` and `Imm32InputMethod`, Avalonia 12.1.4]; with a client that did not, a Pinyin reading
would be shown nowhere until a candidate was committed.

- The client is `QuickSearchInputClient` (new, `src/FileCat.App/Controls/QuickSearchInputClient.cs`, a subclass
  of Avalonia's `TextInputMethodClient`), one per `FileListControl`. The list offers it whenever it has the
  focus and no rename box is open.
- The client's `SetPreeditText` sets `TabViewModel.QuickSearchPreedit` (new, `string?`). The quick-search row of
  `PanelView.axaml` (a stack of text blocks) gets one more block after the typed text, bound to it and
  underlined. A pre-edit text makes the row visible like a typed character does.
- The cursor rectangle that the client reports is the end of that block; before the row is visible, the start of
  the status row.
- The client reports no surrounding text. A committed text arrives as text input and is appended, as today.
- The keys that an input method takes for itself arrive as `Key.ImeProcessed`. They are no chord
  (`KeyMapper.ToChord` gives null for them), so they neither run a command nor end the search.
- When the list loses the focus or another tab becomes active, the pre-edit text is dropped
  (`QuickSearchPreedit` becomes null) and nothing is committed. Escape with a pre-edit text clears that text
  and leaves the search; the next Escape clears the search, as today.

The command search and every text box use Avalonia's text box and need no change. `QuickSearchCompositionTests`
(`TESTS.md` §5.2) covers the client headless; gate G-EX6-KEYS checks it with the Chinese Pinyin input method on
each system; package L-C9 implements it.

## 4. Accessibility

### 4.1 Names, help texts, announcements

- Every accessible name, help text and announcement is a catalog message of the role `accessibleName`,
  `accessibleHelp` or `announcement`. A name that repeats a visible text is that text's message, passed through
  `AccessKeys.Strip` and `TextDirection.StripIsolates`.
- **As built by package L-C7.** The properties for the name, the help text and the item status of a control take the
  isolates out by themselves (`IsolateFreeNames`), and so does the title of a window. Where Avalonia reads a name or a
  help text from the control's own text (a button, a header, a tooltip), a text with isolates gives the control a name
  without them. A static text is the exception: Avalonia's peer reads out what the text shows and asks no property
  (gate G-EX8 judges it). Avalonia takes the marker of an access key out of the name of a menu item and not out of a
  button's, so a button with an access key needs a name; no button has one today, and `-Check Names` finds the first.
- What is drawn and what is spoken stay the same words. A control whose visible text is trimmed (R-L4) keeps its
  full text as its name.
- Key names inside spoken text use the spoken forms of the key-name table.
- Announcements keep their present triggers and rates; only their text changes.

### 4.2 The language a screen reader hears

Avalonia gives a screen reader no language for an element. On Windows it reports the regional format's culture for
every element; on Linux the UI culture; on macOS nothing [doc: `SOURCES.md` §2 and §4]. The supported setup is
therefore: the screen reader's voice language equals FileCat's UI language, and its automatic language switching
is off (known limitation K-6). On Windows the second part matters: a reader that honors the reported culture is
told the regional format's language for every text, so with a German UI and an English regional format it is
told "English" for German text. FileCat does
not set the regional culture to the UI language to change what Windows reports, because that would change formats,
sorting and code pages (prompt §1). Gate G-EX8 records what NVDA, Narrator, Orca and VoiceOver do with matching
and differing languages; its result goes into the release notes.

### 4.3 Texts that come from Avalonia and Terminal.Gui

**Fluent theme strings.** Avalonia 12.1.4 holds 33 user-visible strings as dynamic resources.
`LocalizedApplication.Install(application)` (`RIGHT_TO_LEFT.md` §2.1) sets each from the area `Fluent` of
`FileCat.App`, by assigning `application.Resources[key]`; every application object FileCat creates calls it, so
the screenshot tools and the tests show what the product shows:

| Group | Keys |
|---|---|
| Date and time pickers | `StringDatePickerDayText`, `StringDatePickerMonthText`, `StringDatePickerYearText`, `StringTimePickerHourText`, `StringTimePickerMinuteText`, `StringTimePickerSecondText` |
| Text box menu | `StringTextFlyoutCutText`, `StringTextFlyoutCopyText`, `StringTextFlyoutPasteText` |
| Managed file chooser | `StringManagedFileChooserFileNamePlaceholder`, `…ShowHiddenFilesText`, `…OkText`, `…CancelText`, `…NameColumn`, `…DateModifiedColumn`, `…TypeColumn`, `…SizeColumn`, `…OverwritePromptFileAlreadyExistsText` (holds `{0}`), `…OverwritePromptConfirmText`, `…OverwritePromptCancelText` |
| Scroll bar menu | `StringScrollBarScrollHere`, `…Top`, `…Bottom`, `…PageUp`, `…PageDown`, `…ScrollUp`, `…ScrollDown`, `…LeftEdge`, `…RightEdge`, `…PageLeft`, `…PageRight`, `…ScrollLeft`, `…ScrollRight` |

`FluentTextOverrideTests` reads the key list from the pinned Avalonia package, so a new key in a later Avalonia
fails the test until the catalog has it. The message for the overwrite prompt keeps its `{0}` as a literal
(written `{{0}}` in the catalog) because Avalonia fills it.

Each message's name is its key without the prefix `String` (`Fluent.DatePickerDayText`,
`Fluent.TextFlyoutCutText`); the overwrite question's key is longer than a name may be (V-02), so its message is
`Fluent.ManagedFileChooserOverwritePromptQuestionText`. Roles: the picker texts are `label`; the text box menu and the scroll bar menu
are `menuItem`; of the file chooser's texts the placeholder is `placeholderText`, `ShowHiddenFilesText` is
`choice`, the four button texts (`OkText`, `CancelText` and the two of the overwrite prompt) are `button`, the
four columns are `column`, and the overwrite question is `question`. The English texts are Avalonia's own:
the implementer copies each from a `FluentTheme` instance's resource of that key, and
`FluentTextOverrideTests.English_catalog_equals_the_themes_own_texts` holds them equal, so English shows no
change and a later Avalonia that rewords one fails the test.

**English that Avalonia does not let an application replace** (part of K-6): the names of scroll-bar parts and of
drawn window buttons that it gives to screen readers, and the control-type words ("check box", "menu item").

**The macOS application menu.** `Application.Name` is "FileCat" today and FileCat attaches no menu, so the
menu holds Avalonia's own items alone [code]. Package L-C2 adds `App.BuildMacMenu(MainViewModel vm)`
(internal, `App.axaml.cs`), which returns a `NativeMenu` with two items. On macOS `Initialize` gives the
application an empty menu with `NativeMenu.SetMenu`, because Avalonia looks for the menu directly after
`Initialize`, adds its own items to the one it finds and does not notice another one that is set later;
`OnFrameworkInitializationCompleted` then moves the two items to its start (`App.AddToMacMenu`). The items' headers are the
titles of the commands `app.about` ("About FileCat") and `app.settings` ("Settings…") through
`AccessKeys.Strip`; a click runs the command (`vm.Execute`); no gesture is set on them, because the key map
handles keys. The builder runs on every system, which is how `MacMenuTests` checks it. Avalonia then appends Services, Hide FileCat, Hide Others, Show
All and Quit as English literals (K-2). FileCat does not disable them: without them the application would lose
Hide Others, Show All and the Services menu, which the public API cannot recreate.

**Terminal.Gui.** FileCat draws its own frames and uses none of Terminal.Gui's dialogs, message boxes, file
dialogs, wizards, menu bars or status bars; `TerminalGuiTextAuditTests` keeps it so. Terminal.Gui's satellite
assemblies stay excluded (`SatelliteResourceLanguages`).

**Operating-system panels and prompts** (file pickers, the shell's context menu, UAC, polkit, macOS
authentication) appear in the system's language and direction. FileCat sets their titles where the API takes one,
from the catalog.

## 5. The terminal application

### 5.1 Principles

- filecat-tui measures every text in terminal cells (`TerminalText.Width`, `Cell`, `PadCell`, and the new
  `PadCellStart`); no code counts UTF-16 units for layout. The 13 `PadLeft` and `PadRight` calls are replaced
  (package L-B12).
- No width is taken from an English length. A column whose width its content fixes (the panels' size, date
  and attribute columns, known limitation K-9 for the dates) keeps that width, and its header message has
  `cells` equal to it, so rule V-09 makes every translation fit. A label column of a table (help, properties,
  a review's facts) is as wide as its widest rendered label, measured with `TerminalText.Width`, up to half
  the terminal's width; a longer label is cut with the cut mark. §5.10 has the rule for every other kind of
  text.
- The layout is never mirrored (decision D-L43).
- A text that must fit a fixed number of cells has `cells` in the catalog, and validation enforces it. Code may cut
  a value (a name, a path) with the cut mark; it never cuts a translated sentence without the cut mark.

### 5.2 Hint rows

A hint row is a message of the role `hint`, usually with width steps (`fit`). Example, three steps:

```
{enter} Edit/Review Commit   {f4} Editor   {f5} Save copy   {f8} Discard   {esc} Keep edit
{enter} Commit  {f4} Editor  {f5} Copy  {f8} Discard  {esc} Keep
{enter} Commit  {f8} Discard  {esc} Keep
```

**Rules for the text.** A row is a sequence of **items** separated by runs of two or more spaces, written as the
source has them. An item is whatever stands between two separators; the code does not parse inside it. The real
rows have these kinds of item, and a translation keeps each kind as it is:

| Item | Example | In a translation |
|---|---|---|
| A key or several, then a label | `{enter} Commit`, `{i}/{esc} Back`, `{up}/{down} & {pgUp}/{pgDn} Scroll` | The keys and the signs between them stay; the label is translated |
| Keys only | `{home}/{end}`, `{esc}` | Unchanged |
| Several key and label pairs joined by single spaces (the panel footers) | `{f1} Help {f3} View {f5} Copy` | Each label is translated; the pairs keep their order and their single spaces |
| A label without a key | `Pack unavailable`, `TARGET device rejects writes` | Translated |
| A short instruction | `Type {word}, then {enter}` | Translated as a phrase |
| Keys that the key model does not name, written as text | `1-9`, `HJKL`, `/?`, `Arrows` | Digits, letters and signs stay; a word ("Arrows") is translated |

A translation has the items of its step in the same order and with the same separators, and the placeholders of
that step (`CATALOG_FORMAT.md` §5.5, V-08). The keys are written with filecat-tui's key names, which are the
English names of the named keys in every language and the arrow symbols outside English (`FORMATTING.md` §11.1),
so a translated row differs from the English one only by its labels. A literal key that the row writes as text and that the terminal reads
as a character ("HJKL", "n/N") stays the Latin letter in every language; the layout twins of §5.4 make it work
under other keyboard layouts.

**Choosing a step.** `FitKeys(width, steps)` takes the list of steps that the message's accessor returns (main
plan §4.2), renders them in order and takes the first whose width is at most `width`; if none fits, the last.
The width is that of the row as the frame will show it: a key that the terminal host takes is measured with
the key name of its route (`CONVERSION_RULES.md` §5.1, T-43), which the key source of the terminal gives. A
message with `fit` has 2 to 12 steps; a call that has one variant today is an ordinary message without `fit`,
passed as a list of one.

**When even the last step is too wide** (`HintRow.Fit`, replacing `TerminalText.FitHints`):

1. Split the rendered row into items at runs of two or more spaces (`HintRow.Split`, which works on
   `TextSegments`, so a key's segment knows its chord). An item is `HintItem(KeyChord? Key, TextSegments
   Segments)`, the one declaration of main plan §4.16.1: `Key` is the chord of the item's first key segment, or
   null for an item without one; it is what the painter uses for the key chip, and the fitter does not read it.
2. The **required** items are the last item that contains the Escape key's segment, anywhere in the item, and
   every item after it. If no item contains it, the required item is the row's last item (the panels' key rows
   have no Escape and end with the key that quits, which was lost from 23 of 67 such rows at 60 columns under the
   longer pseudo-language [EX9]).
3. If the required items alone do not fit, show them cut at `width`.
4. Otherwise add items from the left, in order, while the row with the required items still fits, joined with two
   spaces.

This is today's algorithm with one change: it finds the way out by the Escape key's placeholder, not by the letters
"Esc".

**Line wrapping of help text** (`TerminalText.GluedSpaces`): a line never breaks between a number and its unit
(the formatter writes a no-break space there) or between a key segment and the word after it. The tables of
English unit words and key names in `TerminalText` are removed.

### 5.3 Help tables and the keyboard help

A help row is a pair: keys and action. The key column is written by `KeyNames.Display` for one or several chords,
joined with "/" or ", " as today; the action column is a message of the role `help`. The key column's width is
the widest rendered key cell of the table.

### 5.4 Letter commands under other keyboard layouts

A terminal delivers characters. On a page whose letters are commands and that takes no typed text, a typed letter
of another script is mapped to the Latin letter of the same physical key, using **layout twins** (`layoutTwins`
in `lang/languages.json`). Command letters on screen stay the English ones.

- **Where.** In `LocalTerminalSession.OnKeyCore`, at the place where a capital letter loses its Shift today, and
  under the same test, `LettersIgnoreCase(VisiblePage)`: the pages that take letter commands and no typed text.
  Key capture, the theme picker and the vi-style keys, which are handled before that place, get the typed
  character unchanged. `TerminalKeyTranslation` does not change.
- **Letters of vi mode.** A letter that vi mode, or a movement in the key file, takes on the page has no twin
  there (`IsViLetter`). On the decision page `K` keeps both files, but vi's `k` answers no question; so under a
  Russian layout the key `л` does nothing there. The other letter commands of the page work.
- **What.** A twin maps one letter that is not ASCII to one ASCII letter. Digits and punctuation have no twins:
  a character such as "/", "'" or "-" may be a command of its own on some page, the pages handle keys in
  hand-written chains that offer no table of bound characters, and the same character sits on different keys in
  different layouts ("é" is the 0 key in Czech and Slovak and the 2 key in French).
- **Order.** The twins of the UI language are tried first, then those of the other enabled languages in the
  order of the registration list; the first table that holds the character decides. So a Russian keyboard works
  in an English FileCat. `validate` reports a character that two languages map to different letters (V-02,
  warning) and a language whose own table maps one character twice (V-02, error).

| Language | Twins (typed character → command character) |
|---|---|
| ru | й→q ц→w у→e к→r е→t н→y г→u ш→i щ→o з→p ф→a ы→s в→d а→f п→g р→h о→j л→k д→l я→z ч→x с→c м→v и→b т→n ь→m, and their capitals |
| uk | й→q ц→w у→e к→r е→t н→y г→u ш→i щ→o з→p ф→a і→s в→d а→f п→g р→h о→j л→k д→l я→z ч→x с→c м→v и→b т→n ь→m, and their capitals. The letters є, ї and ґ sit on punctuation keys or need AltGr and have no twin; the table has no ы |
| he | ק→e ר→r א→t ט→y ו→u ן→i ם→o פ→p ש→a ד→s ג→d כ→f ע→g י→h ח→j ל→k ך→l ז→z ס→x ב→c ה→v נ→b מ→n צ→m |

German QWERTZ, Spanish, Portuguese, Polish, Czech, Slovak and French layouts type Latin letters and need no twins;
on QWERTZ and AZERTY a letter command is the key that types that letter, as everywhere. Two things follow from
"letters only" and are known limitation K-12: on Czech, Slovak and French layouts a digit command needs Shift, as
in every terminal program; on a Hebrew layout the keys Q and W type "/" and "'", so commands on q and w need the
Latin layout. Gate G-EX6-KEYS checks each row on a real layout; a wrong pair is corrected in the data.

`Ctrl` chords: the terminal decides which byte a `Ctrl` chord sends, and it sends the Latin control code under
every layout in the terminals tested so far; this is part of the same gate.

### 5.5 When the terminal cannot show the language

```csharp
internal static class TerminalLanguage      // src/FileCat.Terminal/TerminalLanguage.cs
{
    internal static bool CanShow(UiLanguage language);            // this session: what RunSession passes to OpenProfile
    internal static CannotShowReason? Reason(UiLanguage language);   // null when it can be shown
    internal static CannotShowReason? Reason(UiLanguage language, bool asciiOnly, RightToLeftNames names,
        Func<string, string?> env, bool elevatedOrRoot, RightToLeftTerminals checkedTerminals);   // pure: the tests call this
}
internal enum CannotShowReason { NotUtf8, RightToLeftNotChecked }
[Flags] internal enum RightToLeftTerminals { None = 0, WindowsTerminal = 1, Vte = 2 }
// in TerminalModes:
internal static RightToLeftTerminals CheckedForRightToLeft => RightToLeftTerminals.None;   // until a gate row passes
internal static bool RightToLeftInterface(Func<string, string?> env, RightToLeftNames names, bool elevatedOrRoot,
    RightToLeftTerminals checkedTerminals);
```

`TerminalLanguage.CanShow(language)` is false when:

- the language is not English and the session draws ASCII only: `TerminalText.AsciiOnly` after
  `TerminalLookHost.Start` has run, which is the case for a locale that is not UTF-8, for `--charset ascii` or
  `FILECAT_CHARSET`, and for the ASCII glyph tier (`FILECAT_GLYPHS=ascii`, or the tier that
  `TerminalGlyphs.Detect` chooses); or
- the language is right to left and the terminal is not one where FileCat is known to control the order of the
  cells (the rule below).

**Order in `RunSession`.** `TerminalText.AsciiOnly` is set from the locale, then `TerminalLookHost.Start(paths)`
runs (it fixes the glyph tier, may set `AsciiOnly` and sets `TerminalText.RightToLeft` from the environment), then
`Loc.OpenProfile(paths.SettingsDirectory, TerminalLanguage.CanShow)`, then the session is created. Everything
`CanShow` reads is known at that call; it uses nothing that the terminal answers later, because the language is
fixed for the process there (main plan §4.7.6).

**Right-to-left interface text needs a terminal that passed its check.** For file names FileCat reorders
right-to-left text itself wherever `TerminalModes.DetectRightToLeft` does not say `Escape`, which is every
terminal it does not recognize; a single name drawn in the wrong order was an accepted risk. A whole interface in
the wrong order, safety texts included, is not. So for interface text the rule is an allow-list:

`TerminalModes.RightToLeftInterface` (new) is true when the variable `FILECAT_RTL` is `reorder` and the session
is not elevated or root, or when all of these hold:

1. `TerminalText.RightToLeft` is `Reorder`;
2. the session is not inside SSH (`ColorDepthDetector.InsideSsh`: one of `SSH_CONNECTION`, `SSH_CLIENT`,
   `SSH_TTY` is set) and not inside a multiplexer (`ColorDepthDetector.InsideMultiplexer`: `TMUX` or `STY` is
   set, or `TERM` starts with `screen` or `tmux`; or `ZELLIJ` is set, which the host detection already reads)
   [code: `TerminalColorDepth.cs`, `TerminalHost.cs`];
3. nothing names another terminal: `TERM_PROGRAM`, `KONSOLE_VERSION`, `KITTY_WINDOW_ID`, `ALACRITTY_WINDOW_ID`,
   `WEZTERM_EXECUTABLE` and `XTERM_VERSION` are unset or empty (a terminal started from inside another one
   inherits the outer one's variables) [assumption: the last four names are as those terminals document them and
   were not checked on a running terminal in this planning; a wrong name makes the test weaker, never unsafe on
   its own, because condition 4 must hold too];
4. the terminal is one of the entries of `TerminalModes.CheckedForRightToLeft` and is recognized by its own
   variable: `WindowsTerminal` (`WT_SESSION` is set, as the existing look detection reads it) or `Vte`
   (`VTE_VERSION` is a number of at least 5800: version 0.58, the first with right-to-left support and the
   explicit mode [doc: VTE's bidirectional-text specification; the gate row records the version it ran on]).

`CheckedForRightToLeft` is a set of flags. **A terminal is entered when its row of gate G-EX5-TERMINALS has
passed** (the procedure is in `TESTS.md` §12). `Vte` is entered: its row passed on 2026-12-24 with GNOME
Terminal 3.52.0, VTE 0.76.0 (`docs/validation/localization/L-C8.md`). In every other terminal filecat-tui is
English for a right-to-left UI language, which is the default of that gate. A person who knows their terminal sets `FILECAT_RTL=reorder` (FileCat then orders names and interface text
itself) or `FILECAT_RTL=escape` (names are escaped and the interface is English); `DetectRightToLeft` reads the
variable first, and any other value is treated as not set. Both values are listed in
`docs/IMPLEMENTATION_STATUS.md` (main plan §7.5.7) and in the Help page of filecat-tui, where package L-C8 adds
one sentence to the paragraph about terminals: "FILECAT_RTL=reorder makes FileCat put right-to-left text in
order itself; FILECAT_RTL=escape shows right-to-left names escaped and the interface in English." An
elevated or root session does not read the variable, for names or for the interface: what an ordinary
account's environment says must not change what an elevated program shows (main plan §4.9), so there a
right-to-left language is shown by the allow-list alone.

When `CanShow` is false, filecat-tui uses English and shows this start notice (§5.9), a selector message over
`CannotShowReason`, marked `english`, with the language's English name: "FileCat uses English here because this
terminal does not draw text in UTF-8, which {language} needs." and "FileCat uses English here because it has
not been checked in this terminal for text written from right to left, which {language} needs;
FILECAT_RTL=reorder overrides this." The language page shows the same sentence beside the language.

**Cyrillic at double width.** A terminal that is set to draw East Asian Ambiguous characters two cells wide draws
the basic Cyrillic letters wide too ("Копировать" measures 20 cells instead of 10 [EX9]; the Ukrainian letters
і, ї, є and ґ stay narrow). FileCat learns this from its existing width question, whose answer arrives during the
first screen, after the language is fixed. Rows stay aligned, because `TerminalText.Width` then counts those
letters as two cells, but about half as much text fits. When the answer is "wide" and the UI language's script
is `Cyrl`, the session shows once per session, in the status row, the message
`Terminal.Language.WideCyrillic`: "This terminal draws Cyrillic letters at double width, so less text fits.
Language… offers English." (it follows a start notice that is still showing). This is known limitation K-10
of the main plan.

In an ASCII terminal English text itself is written with the existing substitutions (the ellipsis as three
periods, typographic quotation marks as straight ones, arrows and box characters as ASCII), unchanged.

East Asian Ambiguous characters that FileCat draws (the ellipsis, arrows, box drawing, the middle dot, the en
dash) keep following the existing width probe (`TerminalModes`' ambiguous-width question). Translations bring
more of them: typographic quotation marks, the arrow key symbols of `FORMATTING.md` §11.3 and some accented
letters (é, ß, ł). They are measured the same way, so rows stay aligned; in a terminal that draws them wide a
translated row is a few cells wider than rule V-09 measured (which counts them as one cell), and the fitting of
§5.2 takes the next step or drops items.

### 5.6 Typed confirmation words

The terminal uses the following existing confirmations. L-B12 introduces `TypedWord` in
`LocalTerminalSession.Words.cs` and one `Session.TypedWord<Member>` message of role `typedWord` per row.

| Enum member | English alias |
|---|---|
| Delete | `delete` |
| Replace | `replace` |
| Discard | `discard` |
| Rebase | `rebase` |
| Finish | `finish` |
| Rollback | `rollback` |
| Plain | `PLAIN` |
| Move | `move` |
| MoveAndReplace | `move and replace` |
| Create | `create` |
| Overwrite | `overwrite` |
| Trust | `trust` |
| Change | `CHANGE` |

Use a nullable enum when no confirmation is required. Convert the prompt and comparison as a unit at
`ArchiveAddWord` and its Archive Add paths, the remote edit commit and label, and the remote trust and
certificate-change decisions. Keep each action's existing sequence and physical confirmation key. Use these
same typed values in Sync and `TypedHexOutcome`.

- `Typed(string typed, TypedWord word)` accepts the UI language's word or the English word. It calls
  `TypedWords.Matches(typed, word's message)` of `FileCat.Core.Localization`, the one place that compares typed
  input with a catalog word. Match the baseline English alias exactly with `OrdinalIgnoreCase`, preserving
  whitespace. For a different localized value use NFC plus `OrdinalIgnoreCase`, with whitespace preserved
  as well. A user who cannot type the localized spelling can type the shown English alias.
- `TypeWordLabel` and `TypeWordRule` become the messages `Session.TypeWordLabel` and `Session.TypeWordRule`; the
  word is a `msg` placeholder. `TypeWordRefusal`, which inserts the action as a phrase today, goes: each refusal
  sentence is its own message, named by the tool from its text (`CONVERSION_RULES.md` §2.2) and found at the
  callers of the old member.
- **Both words are shown.** Where the UI language's word differs from the English word, the rule and refusal
  sentences get, in place of the word, the message `Session.TypedWordOr` ("{word} or {english}", for example
  "smazat nebo delete"); where the two are equal (English, Chinese) they get the word alone, and `TypedWordOr` is
  never shown. The short label before the input field (`TypeWordLabel`) shows the UI language's word only, and so does a hint row that names the word ("Type {word}, then {enter}"). The label's message ends with the word: the code writes the prompt mark and the space after the label, so that they stand at the field in a right-to-left session too.
- A translated word is 3 to 12 directly typeable letters. The `MoveAndReplace` phrase may be a single word
  or use one U+0020 between directly typeable words, up to 16 UTF-16 units. `PLAIN` and `CHANGE` keep their
  fixed English values. A language without `typedLetters` uses English. V-18 rejects accepting the same
  normalized value for different actions, including conflicts with English aliases. The English phrases and
  fixed tokens are part of the safety check, including the archive and remote prompts.

| Language | delete | replace | discard |
|---|---|---|---|
| es | eliminar | reemplazar | descartar |
| pt-BR | excluir | substituir | descartar |
| de | löschen | ersetzen | verwerfen |
| fr | supprimer | remplacer | abandonner |
| cs | smazat | nahradit | zahodit |
| pl | usuń | zastąp | odrzuć |
| sk | odstrániť | nahradiť | zahodiť |
| uk | видалити | замінити | відхилити |
| ru | удалить | заменить | отбросить |
| he | מחיקה | החלפה | ויתור |
| zh-Hans | delete | replace | discard |

Other translatable confirmations are drafted with the catalog. The table's words are seeds that the language's
reviewer confirms. Each entry is safety-critical.

### 5.7 Text printed before the screen starts

`--help`, usage, parse problems, refusals and the waiting notice (the area `Entry`; the desktop's `Startup` area
for its console lines) are written through `ConsoleText`, which takes the message and chooses the language
and the encoding itself:

```csharp
public static class ConsoleText            // src/FileCat.Core/Localization/ConsoleText.cs
{
    public enum Target { Out, Error }
    public static void WriteLine(Target target, LocalizedText text);
    public static void Write(Target target, LocalizedText text);          // no line end
    internal static byte[] Encode(LocalizedText text, in ConsoleState state, out bool wide);   // pure: the tests call this
    public static bool UnixLocaleIsUtf8(Func<string, string?> env);       // the terminal's start calls it too
}
internal readonly record struct ConsoleState(bool Windows, bool IsConsole, int? ConsoleOutputCodePage,
    bool UnixUtf8, bool RightToLeft);
```

A text of several lines is one `LocalizedText` (`Fmt.Lines`), and the choice of the table is made once for
the whole of it; its line breaks are written as the system's line end. The isolates and the no-break spaces of a text
are for windows and are left out here, or become spaces, before its characters are looked at. `ConsoleText` flushes `Console.Out` or
`Console.Error` before it writes, so that earlier output keeps its place, and a stream that is closed or
broken is ignored, as the runtime's own console writer ignores it. Where the table says English,
`ConsoleText` writes `text.ToEnglish()`; no entry point renders console text in a scope of its own.
`UnixLocaleIsUtf8` is the test filecat-tui's start makes today (the first that is set of `LC_ALL`, `LC_CTYPE`
and `LANG` names UTF-8); the terminal calls it from then on, so there is one. For a Unix locale that is not
UTF-8 the English text is written in ASCII with the substitutions the terminal uses for an ASCII session (the
ellipsis as three periods, typographic quotation marks as straight ones, dashes as a hyphen, every other
character above U+007E as a question mark).

| Situation | Language | Encoding |
|---|---|---|
| Windows, the stream is a console | The UI language; English if it is right to left | `WriteConsoleW` (UTF-16); the console's code page is not changed |
| Windows, the stream is redirected and a console is attached (`GetConsoleOutputCP` returns a code page; a pipe to `more`, `findstr` or PowerShell; a file) | The UI language if every character of the text can be encoded in the console's output code page and the language is not right to left; otherwise English, and where the English text holds a character the code page lacks (“ ” … ’), with the substitutions the terminal uses for an ASCII session | That code page: the usual consumers of a pipe decode with it, and would show UTF-8 bytes of a Czech or Russian text as wrong characters. UTF-8 when the code page is 65001 |
| Windows, the stream is redirected and no console is attached | The UI language; English if it is right to left | UTF-8 without a byte-order mark |
| Unix, the locale is UTF-8 | The UI language; English if it is right to left | UTF-8 |
| Unix, the locale is not UTF-8 | English | ASCII, with the existing substitutions |

`--version` prints the same line in every language. Option names, the usage line's syntax and exit codes do not
change. The UI language at this point is the decision of `Loc.Start` (argument, environment variable, system
list), because no profile is open.

### 5.8 Terminals

What is known about each terminal, and what FileCat does there. "Verified" means a primary source was read during
planning (`SOURCES.md` §6). The check on a real terminal is gate G-EX5-TERMINALS; so far it ran for the row of
GNOME Terminal.

| Terminal | Reorders right-to-left text itself | Honors the explicit mode FileCat sets | Right-to-left interface text | Chinese, Cyrillic |
|---|---|---|---|---|
| Windows Terminal | No (verified: its issue on right-to-left support is open) | Nothing to switch off | A prepared entry of the allow-list (§5.5): shown, laid out by FileCat, once its gate row has passed; English until then | Shown |
| GNOME Terminal and other VTE terminals from version 0.58 | Yes (verified) | Yes, for rows that were made after the mode was set (checked with VTE 0.76.0) | Shown, in explicit mode: its gate row has passed | Shown |
| Classic console host | Not verified | Not verified | English | Needs a font with the script; gate |
| Konsole | Yes, when its option is on | Not verified | English | Shown |
| mintty | Yes (verified) | Yes (verified) | English; a candidate for the next entry | Shown |
| macOS Terminal | Yes | No switch known | English | Shown |
| iTerm2 | Yes in current versions | Not verified | English | Shown |
| kitty, WezTerm, Alacritty, foot, xterm | No or not verified | Not verified | English | Shown |
| tmux, GNU screen, Zellij (any terminal outside); any terminal reached through SSH | Depends on the outer terminal | The mode is not passed on | English | Shown |

**The explicit mode counts for each row as it was when the row was made.** VTE keeps it with the row, and it has
made all rows of the screen when the toolkit has switched to it. So FileCat clears the screen right after it asks
for the mode, at every start and return (`TerminalModes.ExplicitBidi` = `CSI 8 l`, `CSI 2 J`); that makes new
rows. Without it only the first row obeyed, and VTE put all others in order a second time: also the names in
Hebrew and Arabic that FileCat 1.2.0 shows.

File names in right-to-left scripts keep today's rule in every row (`TerminalModes.DetectRightToLeft`): reordered
by FileCat, or escaped in the terminals that function names. A terminal gets an entry in the allow-list by a
change of `TerminalModes.CheckedForRightToLeft` and of this table, made when its gate row has run. Hebrew
therefore needs no terminal gate to ship: where no row has passed, filecat-tui is English for a Hebrew user and
says why.

### 5.9 Start notices

What filecat-tui says once at its start is shown on the status row of the first frame and stays until the next
key press, like any status text. At most one of the first three can apply in a session (a suppressed language
and a disabled choice are different decisions of the start, and neither offers), so they need no order.

| Notice | When | Message (area `Language` of `FileCat.Terminal`) | `english` | Recorded |
|---|---|---|---|---|
| The terminal cannot show the language | `Loc.Decision.Suppressed` is set (§5.5) | `UsesEnglishHere`, a selector over `CannotShowReason` | Yes | No: once per session |
| The stored language is not in this version | `Loc.Decision.DisabledChoice` is set (§1.3) | `NotIncluded` | Yes | `disabledNoticeShown`, when drawn |
| The Preview offer | `Loc.Decision.PreviewOffer` is set (§1.3) | `Offer`, rendered in the offered language, then English | The English half | `previewOffered.terminal`, when drawn |
| Cyrillic at double width | The width answer is "wide" and the language's script is `Cyrl` (§5.5) | `WideCyrillic` | No | No: once per session; it waits for the key press that clears a start notice |

A notice waits while the start has another message for the row, and comes with the key that takes that message
away. The offer is two lines, the offered language's and the English one; both name the place in English
("Actions → Language…", the message `OfferPlace`), as the screen around them does.

Each of the four is a `fit` message with a short last step, and the row is cut with the cut mark when even
that is too wide. An elevated or root session shows the first one only.

### 5.10 Layout rules by kind of text, and the terminal's layout report

A terminal page is a grid; nothing grows. Experiment EX9 found that of 760 interface texts that fit their cell
in English, between 355 and 504 would be cut under a pseudo-language [EX9]. They cannot all be made to fit, so
the rule says which kinds must and what the others do:

| Rule | Kind of text | What the page does | A finding when |
|---|---|---|---|
| T-L1 | A hint row | Takes the first width step that fits, then drops items by §5.2; its required items stay | A required item is lost (never allowed) |
| T-L2 | A column header over a column of fixed width | The message has `cells` equal to the column's width | Never at run time: rule V-09 refuses the translation |
| T-L3 | A label column of a table | Sized to its widest rendered label, up to half the width (§5.1) | Never |
| T-L4 | Text a person must read before an action: every message marked `safety`, and every message of the roles `question` and `dialogBody` | Drawn with `TerminalText.WordWrap` over the rows the page has; never cut | It is cut at 80 × 24 or 120 × 40 where the English run shows it whole |
| T-L5 | Every other one-row text (a status text, a heading, a notice), and every row of a list that a cursor moves in, also when its message is marked `safety` | Cut at the row's end with the cut mark | It is cut without the cut mark |

Package L-C8 removes a T-L4 finding by wrapping the text over the page's free rows. The frame does it for every
page (`TerminalFrame.MakeRoom`): a page puts each text into the row where English has it, and once it is drawn, a
T-L4 text that its row cuts goes on in the next one, while the rows between it and the nearest rows that the
page leaves empty move by one. What goes on stands under the fact that it belongs to; a fact that begins in the
right half of the row moves to the next row whole. A page without an empty row takes some from the part of it
that scrolls (its details, the lines of a journal, the bytes behind a question): the page is drawn again, and
that part leaves as many rows as are missing but keeps three (`LocalTerminalSession.ScrollRows`). A row of a
list keeps one row (`TerminalLine.InList`), because the page says elsewhere, whole, what the focused row says,
or opens a page that does. **Stop:** a page that has
no free row for a T-L4 text at 80 × 24 (the answer is then a product decision: the page scrolls, or the
message gets a `cells` limit). T-L5 cuts are not removed; the report counts them, and the count is evidence.

**The report** (`tests/FileCat.Terminal.Tests/TerminalLayoutReport.cs`, package L-C8). `TerminalPutRecord`
(`TESTS.md` §9) gains the members `string? MessageId` (with the variant key after a slash), `int Step`,
`int Steps`, `bool Cut`, `bool CutMark`, `int Rows` (the rows a wrapped text took) and `bool KeptRequired`;
`TerminalFrame.Put` fills them for a `LocalizedText`, and the members that fit a text into cells before it is
put (`TerminalText.Cell`, `NameCell`, `Wrap`, `WordWrap`, and `LocalTerminalSession.FitKeys` with `HintRow.Fit`)
hand their result to the frame with the text. The harness writes, per run, `terminal-layout.json`:

```json
{ "version": 1, "language": "qps-ploca",
  "records": [ { "scenario": "copy-review", "size": "80x24", "message": "Terminal.Operations.CopyReviewTitle",
                 "occurrence": 1, "row": 0, "text": "…", "shown": "…", "cut": false, "cutMark": false,
                 "step": 0, "steps": 1, "rows": 1, "keptRequired": true, "rule": "T-L5" } ] }
```

Only interface texts are recorded (a `string` handed to the frame is data), and none that something drawn later
covers. `occurrence` counts the records
of one message in one frame from 1. `rule` is T-L1 for the role `hint`, T-L4 for the kinds of that row, and
T-L5 otherwise (T-L2 and T-L3 texts are never cut and show as T-L5 records with `cut` false).

Two runs are matched by scenario, size, message and occurrence. A page chooses shorter texts and fewer rows by
its width, in English too, so not every record that one run has and the other lacks is a fault. The comparison
fails (`unmatched`) when a scenario ends on another kind of page, and when a T-L4 text that the English page
shows at 80 × 24 or 120 × 40 is missing on a page that does not say that it has more (a mark ▲ or ▼, or a text
with the numbers of the rows it shows); the file's list `pages` names the kind of each page and whether it says
so. All other records that only one run has are counted as evidence.
`TerminalLayoutReportTests` (`TESTS.md` §9) tests the report itself.

## 6. Command search

The two front ends search differently today, and each keeps its own rule, so that English behaves as before
[code]:

- **Desktop** (`src/FileCat.App/Services/CommandSearch.cs`, `Rank`). Every typed word must match a word of the
  command's title, keywords, shortcut, menu path, category or ID: exactly (1.0), as the beginning of a word
  (0.8), or as a close misspelling of four letters or more (0.5), weighted 3 for the title, 2 for a keyword and
  for the shortcut, 1 for the rest. A title or a keyword that begins with the whole query, the share of the
  title's words that were typed, and recent use add to the score. Articles between typed words are ignored.
  Results are ordered by score.
- **Terminal** (`TerminalFuzzy.Filter` over the actions list). The typed characters must appear in the row's
  key text and title in their order, not necessarily together; a match scores higher where its characters
  start words and follow one another. Equal scores keep the list's order.

Localization adds three things to both, through `CommandSearchMatcher`
(`src/FileCat.Core/Commands/CommandSearchMatcher.cs`, package L-C7):

```csharp
public static class CommandSearchMatcher
{
    public static string Fold(string? text);              // the normalization below
    public static List<string> Words(string? text);       // Fold, then runs of letters and digits
    public static bool MatchesAnywhere(string typedWord);  // it holds a Han or Hebrew letter
}
```

**1. Both languages are searched.** The desktop's `Entry` gains `EnglishTitle` and `EnglishKeywords` beside
`Title` and `Keywords` (`CommandDefinition.EnglishTitle`, `EnglishKeywords`; access-key markers removed). A
typed word's score for the title, and for a keyword, is the higher of the UI-language text's and the English
text's. The terminal's filter scores a row's key text and title in the UI language and in English and takes
the higher. In English the two texts are the same and are scored once.

**2. Folding.** `Fold` is applied to the query and to every searched text alike: Unicode NFKD; remove combining
marks (so "soubory" finds "Soubory", and "e" matches "é" and "ё"); lower case by the invariant rules; "ł"
becomes "l" and "ß" becomes "ss" in every language; a no-break space is a space; the apostrophes U+0027,
U+2019 and U+02BC are removed (Ukrainian "об’єкт" is found by "обєкт" and by "об'єкт"), except when the UI
language's registry entry has `"apostrophe": "break"` (French), where an apostrophe becomes a space in every
text and in the query, so that "Annuler l’action" is found by "action" as a word. Han and Hebrew letters are
left as they are. The desktop's `Words` and the terminal's filter work on folded text.

**3. Scripts without word beginnings.** A typed word for which `MatchesAnywhere` is true scores 0.8 on the
desktop for a word that contains it anywhere, not only at its beginning (a Chinese title is one run without
spaces). The terminal's rule already matches anywhere.

**Order of results.** Desktop: by score; among equal scores a command that matched in the UI language before
one that matched only by English text; then by the translated title with the UI language's collation,
ignoring case (decision D-L35; today the last key is the current culture's comparison). Terminal: by score,
then in the list's order. A command "matched only by English text" when, for at least one typed word, every
UI-language text of the command scored 0.

**What a result shows.** The translated title. For a result that matched only by English text, the message
`Core.Lists.TitleWithEnglish`, "{title} ({english})", so that the person sees why it is there; in the terminal
the row is cut like any title.

**The English-only build matches as today.** `tests/FileCat.App.Tests/Baseline/command-search.tsv` holds, for
119 queries on each system (row Q-L-C7-4), the IDs of the first five results of the unchanged `Rank` (package L-C7 writes it in its first
commit, before it changes the code): the first word, in lower case, of each of the first twenty command
titles in registry order, and "copy", "del", "recovry", "new folder", "find files", "open with the system",
"ctrl", "f5", "hex", "zip", "rename", "sync", "perm", "settings", "theme", "disk", "compare", "attr", "undo",
"quit". `CommandSearchLanguageTests.English_matches_as_the_baseline` compares; the one intended difference is
the last sort key, which the fixture's queries do not reach unless two results tie, and a tie is listed in
the receipt.

**Other lists.** Command categories, settings choices and menu items keep their fixed order. The keyboard
reference lists commands by category and, within one, in registry order, as today.

## 7. Windows: installers, shortcuts, package managers

Sources for the behavior of Inno Setup 6.7.1 described here are its help file and source at the pinned version
(`SOURCES.md` §7). A throwaway script with every construct of this section and all twelve languages compiled with
the pinned compiler without a warning [EX11]. CI compiles the desktop script in every whole-matrix run (the jobs
`windows` and `windows-arm64`), in the `package` job and in the signing run. The terminal script is compiled
today only in the signing runs, which are started by hand; package L-B16 adds its compile to the installer step
of the `windows` job (§7.6), so that from then on CI proves that both scripts compile. Running the installers is
gate G-EX11-COMPILE.

### 7.1 One multilingual installer per product

`eng/installer/FileCat.iss` and `FileCatTerminal.iss` each include the generated file `Languages.iss` from the
folder the compiler is given as `TextDir` (`#include AddBackslash(TextDir) + "Languages.iss"`; §7.6 says where
the files are made) and set:

```
[Setup]
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=yes
AppVerName=FileCat version {#AppVersion}          ; FileCatTerminal.iss: FileCat Terminal version {#AppVersion}
```

- `[Languages]` holds English first (`Name: "en"; MessagesFile: "compiler:Default.isl,{#TextDir}\Messages.en.isl"`),
  then one entry per language that is admitted for the kind `installer` (decision D-L41: its `FileCat.Setup`
  component is Reviewed and its registry entry lists the kind under `admit`, `CATALOG_FORMAT.md` §7.1), with the
  name and file of the language's `inno` field and the generated `Messages.<name>.isl`.
- **Detection** (Inno Setup's rules): a valid `/LANG=<name>` wins; else the installing account's Windows display
  language by exact language ID; else by primary language (Portuguese of Portugal gets Brazilian Portuguese; a
  Traditional Chinese system never gets Simplified, by Inno Setup's own exception); else English. With `auto`, the
  language dialog appears only when nothing matched and more than one language exists.
- **Silent installs** (winget, the Store, scripts) show no dialog: `/LANG`, else the previous installation's
  language, else detection.
- **`AppVerName` is fixed.** Its default is built from each language's `NameAndVersion` message, which would make
  the name in Windows' installed-apps list, which winget and the Store record, depend on the install language
  ("FileCat Version 1.3.0", "FileCat версия 1.3.0"). The fixed value keeps today's "FileCat version 1.3.0".
- **The uninstaller** uses the language of the installation (Inno Setup stores its messages with the
  uninstaller); it has no language option. A later install in another language switches it.
- The names `en`, `es`, `pt_BR`, `de`, `fr`, `cs`, `pl`, `sk`, `uk`, `ru`, `zh_Hans`, `he` are the `/LANG` values.
  Inno Setup allows letters, digits and underscores in a name, so the catalog IDs' hyphens become underscores.

### 7.2 Language files

| Language | Inno Setup file | Status in the pinned 6.7.1 |
|---|---|---|
| es, pt-BR, de, fr, cs, pl, sk, uk, ru, he | `compiler:Languages\Spanish.isl`, `BrazilianPortuguese.isl`, `German.isl`, `French.isl`, `Czech.isl`, `Polish.isl`, `Slovak.isl`, `Ukrainian.isl`, `Russian.isl`, `Hebrew.isl` | Official, shipped with the compiler; Hebrew sets `RightToLeft=yes` |
| zh-Hans | `lang/zh-Hans/inno/ChineseSimplified.isl`, a copy of the official file of Inno Setup 7.1.1 (tag `is-7_1_1`, `Files/Languages/ChineseSimplified.isl`) | Not in 6.7.1 (unofficial there). The 7.1.1 file (21,516 bytes, SHA-256 `e0b0b350e2245f3c5e65586dfe43d574f6e7f06f2261149aba284954b3fc9a8d`, header "Inno Setup version 6.5.0+") has the same 296 message keys as 6.7.1's `Default.isl` and compiles under 6.7.1 without a warning [EX11]. Its upstream translation project is MIT-licensed; the copy is recorded in `THIRD-PARTY-NOTICES.md` with that license and the Inno Setup license. When `eng/toolchains/inno-setup.json` pins 7.0.2 or later, the entry changes to `compiler:Languages\ChineseSimplified.isl` and the copy is deleted |

`eng/toolchains/inno-setup.json` pins the compiler's own files by hash, relative to the compiler's folder, and
`eng/Assert-InnoSetupCompiler.ps1` opens each one there; the vendored file is not one of them. Its hash is
recorded in a new member of that manifest, `VendoredLanguageFiles` (path in the repository, bytes, SHA-256), which
`eng/Compile-WindowsInstaller.ps1` verifies before it compiles. The compiler runs with `MissingMessagesWarning`
and `NotRecognizedMessagesWarning` left on, and `Compile-WindowsInstaller.ps1` treats a compiler warning about
messages as an error.

### 7.3 FileCat's own installer texts

Every text of the two scripts is a message of `FileCat.Setup` (about 40 messages). `filecat-l10n setup` writes
them as `[CustomMessages]` into `Messages.<name>.isl`, one file per language, in UTF-8 with a byte order mark and
CRLF line ends, and the scripts refer to them:

| Today | After |
|---|---|
| `[Tasks]` `Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"` (`FileCat.iss` line 67; `FileCatTerminal.iss` line 53) | `Description: "{cm:CreateDesktopShortcut}"; GroupDescription: "{cm:ShortcutsGroup}"` |
| `[Icons]` `Name` (lines 76 and 77; 60 and 61) | The product name stays literal ("FileCat", "FileCat Terminal"); a qualifier is a message: `Name: "{autoprograms}\FileCat Terminal ({cm:ShortcutAdministratorReadOnly})"`. The shortcuts have no `Comment` today and get none |
| `[Run]` `Description: "Start FileCat"` (line 80) | `Description: "{cm:StartFileCat}"`, FileCat's own message, so that the English text stays "Start FileCat" (Inno Setup's predefined message says "Launch") |
| `[Messages] WinVersionTooLowError=…` (`FileCat.iss` lines 90 and 92: two texts chosen by `#if Arch`, in the desktop script only), which today overrides the message for every language | Two messages of `FileCat.Setup`, area `Desktop` (`WindowsTooOldX64`, `WindowsTooOldArm64`). The generator writes them into a second include that only the desktop script loads, `DesktopMessages.iss`, as language-prefixed lines inside the same `#if Arch` block (`[Messages]`, then `en.WinVersionTooLowError=…`, `de.WinVersionTooLowError=…`). They cannot go into `Messages.<name>.isl`: a message file is not preprocessed, and the terminal installer loads the same files |
| `[Code]` string literals (`FileCat.iss` lines 171 and 186 to 189; `FileCatTerminal.iss` lines 253 to 288) | `CustomMessage('Name')`, and `FmtMessage(CustomMessage('Name'), [args])` where the text has arguments (`%1`, `%2`) |

- Catalog placeholders `{name}` are written as `%1`, `%2`, … in argument order by the generator; a literal percent
  sign becomes `%%`.
- A language without a Reviewed `FileCat.Setup` component is not in `[Languages]`, so no fallback inside the
  installer is needed. If a message is nevertheless missing, Inno Setup uses the first language's (English) text.
- Uninstall-time `[Code]` uses `CustomMessage` too; Inno Setup stores the install language's custom messages with
  the uninstall data.
- A shortcut whose file name holds a translated qualifier would be left behind when the same product is installed
  again in another language. In L-C11 initialize `lang/installer-shortcut-history.tsv` with the exact English
  qualifier `administrator, read-only`. Before releasing an installer that can create a new qualified shortcut,
  add that exact qualifier to the history. Preserve historical names when a translation changes, is disabled
  or is removed. Generate ordinal-distinct exact `[InstallDelete]` entries for the history and each current
  qualifier, using `Type: files; Name: "{autoprograms}\FileCat Terminal (…).lnk"`. Validate the qualifier
  against the Windows filename and Inno quoting rules before substitution, including refusal of path
  separators, wildcard characters and installer constants. The English-only build reads the same cleanup
  history. Inno Setup deletes those shortcuts before creating the active one.

### 7.4 Hebrew

`Hebrew.isl` sets `RightToLeft=yes` for standard Inno wizard pages. In L-C11 the existing desktop uninstall
`TaskDialogMsgBox` and terminal `InitializeUninstall` message boxes take their FileCat-owned text from custom
messages. The scripts use the existing dialog APIs and have no custom wizard forms at the baseline.
G-EX11-COMPILE verifies wizard layout, left-to-right editable paths, custom uninstall text and reading order on
the Windows VM with `/LANG=he`. Until it passes, Hebrew stays out of the generated installer language list.

### 7.5 Shortcuts, the uninstall entry, winget, the Store, other channels

| Item | Rule |
|---|---|
| Shortcut names | "FileCat" and "FileCat Terminal" in every language. The qualifier of the administrator shortcut is a message |
| Uninstall entry | The fixed `AppVerName`; publisher and URLs unchanged |
| Shell registration | Neither script has a `[Registry]` section, and FileCat registers no shell verb or file association at install time: nothing to translate |
| The terminal's administrator shortcut | Passes no `--ui-language` (main plan §4.9) |
| winget | `filecat-l10n system --kind winget --out <folder>` writes one text fragment per language, `winget.<windows name>.yaml`, with the three fields `ShortDescription`, `Description` and `Tags`: `winget.en-US.yaml` always, and one per language admitted for the kind `winget`. `eng/winget/New-FileCatManifest.ps1`, which knows the package's identity and version, puts the English fragment's fields into the default locale manifest (from L-B16 on) and writes one `locale` manifest per other fragment beside it (L-C11): `PackageLocale` is the language's `windows` name (`de-DE`, `pt-BR`, `zh-CN`, `he-IL`); it holds the three fields only, and leaves `PackageName` and `Publisher` to the default locale so that matching against the installed-apps entry is unchanged. No `InstallerLocale` is set (one installer serves every language). Schema 1.28.0; `Test-FileCatManifest.ps1` checks each locale manifest against that schema, that its `PackageLocale` is a `windows` name of the registry and that it holds no other text field |
| Microsoft Store | The submission keeps declaring `en-US` as the package language. Store policy 10.7 says a description must be localized in each declared language; declaring more languages therefore waits for the listings of Stage W (gate G-STORE) |
| Scoop, Chocolatey | Their manifests have one description; Chocolatey requires English. No change |
| Console output | §5.7 |

Submitting a manifest to a channel is not part of this work and needs the owner's OK and a check of that channel's
current policy on AI-drafted text (`SOURCES.md` §8 has the policies as read in December 2026).

### 7.6 Where the generated installer files are made

The packaging scripts refuse a checkout whose build inputs hold a changed or untracked file, and the signing run
compiles the installers in a step that holds the signing credentials, where no newly built program may run. So:

- `filecat-l10n setup` runs in the payload phase of the script that builds each product's payload (the phase
  that builds, before any signing): `eng/publish.ps1` for the desktop and `eng/package-terminal-windows.ps1` for
  the terminal. It writes `Languages.iss`, `Messages.<name>.isl` and, for the desktop, `DesktopMessages.iss`.
  Nothing is written under `eng/` or `src/`.
- **The text folders are payload folders:** `artifacts/publish/setup-text-desktop/` and
  `artifacts/publish/setup-text-terminal/`. The signing job receives one artifact (`payload-manifest.json` and
  `artifacts/publish/`) and accepts the payload only if every file of its payload folders equals that manifest.
  Text that is compiled into the signed Setup must be inside that check. So
  `eng/signing/Invoke-WindowsSigningRun.ps1` lists the two folders in `Get-PayloadFolders`, the manifest gets the
  next schema number, and its `Prepare` phase verifies them like the others; they hold text only, so nothing in
  them is signed. A `-FromPayload` run requires them and does not make them.
- `eng/Compile-WindowsInstaller.ps1` passes `/DTextDir=<the product's folder>` to the compiler, adds the folder's
  files and the vendored Chinese file to its input inventory (so its receipt records their hashes and the script
  notices a file that changes while it compiles), and never runs the tool.
- CI: the installer step of the `windows` job already runs `publish.ps1` and compiles the desktop script. Package
  L-B16 adds to that step the terminal payload (`package-terminal-windows.ps1` with `-PayloadOnly`) and
  `Compile-WindowsInstaller.ps1 -Product Terminal`, because no CI job compiles the terminal script today.
- `setup` and `system` take `--english-only`, and the packaging scripts pass it whenever they pass
  `-p:FileCatLocalizedCatalogs=false`, so that the rollback switch of main plan §7.5.6 reaches the installer,
  the desktop entry, the metainfo file, the policy and the bundle too.
- For gate and test builds only, both verbs take `--admit <ids>`, which admits the named languages although
  their components are not Reviewed (gate G-EX11-COMPILE runs the installers in languages that are still drafts).
  A run with it writes the marker file `TEST-ONLY.txt` into the output folder; `Compile-WindowsInstaller.ps1`
  refuses to sign from a folder that holds the marker, and the packaging scripts refuse to package with it.
- The include by expression and the `TextDir` definition were not part of the EX11 probe [doc: Inno Setup's
  preprocessor takes an expression after `#include`]; the first CI run of package L-B16 compiles them.

## 8. Linux

### 8.1 Desktop entry

`filecat-l10n system --kind desktop-entry --out <folder>` writes `desktop-entry.lines` (UTF-8, LF): the lines of
`GenericName`, `Comment` and, from L-C11 on, `Keywords`, each followed by its localized lines in the order of the
registration list. `desktop_entry()` in `eng/package-linux.sh` writes `Name`, then the content of that file, then
its other keys, for the tarball, the Debian package and the AppImage alike.

```
Name=FileCat
GenericName=File Manager
GenericName[de]=Dateimanager
Comment=Multi-panel file manager with built-in viewers and recovery
Comment[de]=…
Keywords=files;folders;commander;archive;
Keywords[de]=…
```

- `Name` is not translated. `GenericName`, `Comment` and `Keywords` are messages of `FileCat.System`, area
  `DesktopEntry`. The entry has no `Keywords` key at the baseline [code: `desktop_entry()` writes `Name`,
  `GenericName`, `Comment` and `Categories`]: package L-C11 adds the key with the English value shown above, a
  new English text, and its translations; L-B16 generates the three existing lines unchanged.
- The suffix is a POSIX locale name: each name of the language's `posix` list gets a line. Brazilian Portuguese is
  written as `[pt_BR]` and `[pt]`, so that a Portuguese session of any country gets it; Simplified Chinese as
  `[zh_CN]` and `[zh_SG]`, never as bare `[zh]`, which a Traditional Chinese session would match. `[zh_Hans]` is
  not a POSIX locale and is never written (snapd would drop the line; no session would match it).
- Only languages admitted for the kind `desktopEntry` get lines.
- The `Keywords` value is one message whose words are separated by `;`; the tool writes the closing `;` that the
  format wants.
- `eng/install-linux-desktop-entry.sh` copies the lines unchanged, as it does today.
- The terminal application has no desktop entry (the Snap has none).

### 8.2 AppStream metainfo

`filecat-l10n system --kind appstream --out <folder>` writes the metainfo file (`*.metainfo.xml`, named after the
application's ID) from the checked-in English file of `eng/linux/`, which stays as it is and serves as the
template, and from `FileCat.System`, area `AppStream`:

- `<summary>`, each `<p>` and `<li>` of `<description>`, each `<keyword>` and each screenshot `<caption>` gets one
  sibling element per language admitted for the kind `appstream` and `posix` name, with `xml:lang` (`de`,
  `pt_BR`, `pt`, `zh_CN`). The tool pairs an element of the template with its message by the rule of
  `CONVERSION_RULES.md` §9.5 ("templates") and fails when a text of the template has no message or differs from
  it. The `<keyword>` elements are the words of the one keywords message, split at `;`: a translation may
  have another number of words, and the tool writes that language's elements from its own words.
  `<description>` and `<keywords>` themselves carry no `xml:lang` (the validator rejects that in a metainfo file).
  `<name>` is not translated.
- No `<languages>` element is written: the specification reserves it for catalog generators that read gettext or
  Qt files, which FileCat does not have. Software centers then make no claim about FileCat's languages.
- `eng/package-linux.sh` calls the tool once, into its staging folder, and uses the result everywhere it uses the
  checked-in file today: the Debian package, the AppImage, and now also the tarball, beside `filecat.desktop`.
  `appstreamcli validate --no-net` runs on the result, as today.
- The RPM takes both files from the tarball: `eng/fedora/filecat.spec` installs the metainfo file from the
  unpacked payload as it already installs `filecat.desktop`, its `Source2` line goes, and
  `eng/fedora/build-rpms.sh` stops copying the repository's file into the sources. Otherwise the RPM would ship
  the English file beside a translated desktop entry. The RPM build is its own check: the spec's file list
  names both files, and the build fails when one is missing from the payload.
- `eng/apt/test_dep11.py` uses the checked-in file as its fixture and asserts today that a translated
  description is refused; its fixture stays, and that assertion changes with `dep11.py` below.
- `eng/apt/dep11.py`, which builds the catalog of FileCat's own APT repository and today refuses `xml:lang` inside
  a description, is extended: it gathers the translated `<p>` and `<li>` elements of each language into one
  `Description` entry per language and the translated summaries into `Summary`, as the DEP-11 format expects, and
  fails if a language has a translation for some paragraphs only. In its output each of `Summary`,
  `Description`, `Keywords` and a screenshot's `caption` is a mapping from a locale to the text: `C` for the
  untranslated text and the `xml:lang` value for each translation. `eng/apt/README.md` loses the words that name
  translated descriptions as something the script refuses (main plan §7.5.7). The test gets a second fixture, `eng/apt/testdata/translated.metainfo.xml`, which package
  L-C11 makes with the tool from the fixture registry (German admitted), and asserts that the German keys hold
  that fixture's texts and that the English-only fixture's output has no key but `C`. It runs as today, with
  `python3 -m unittest eng/apt/test_dep11.py`.

### 8.3 What each package installs

| Package | Change |
|---|---|
| Debian package, RPM | The desktop entry and the metainfo file with translated lines; the font suggestions of §8.4 |
| Arch package (`eng/aur/filecat-bin`) | The desktop entry with translated lines (the recipe installs no metainfo file, today and after); `optdepends` of §8.4, written to both `PKGBUILD` and `.SRCINFO` |
| Tarball, AppImage, Nix | The same two files. The AppImage is still built with `--no-appstream`. The Nix recipe installs what the tarball holds, so it changes only if it names the repository's metainfo file today, in which case it takes the tarball's like the RPM |
| Snap (terminal only) | Nothing: it has no desktop file; its store page text is Stage W |
| The polkit policy of the permissions broker | `filecat-l10n system --kind polkit --out <folder>` writes it, under the template's file name, from the checked-in English file, which stays as the template: `<description>` and `<message>` get one sibling per language admitted for the kind `policy` with `xml:lang`, each message in one text node (the file's own comment explains why) and ending in the fixed variables (main plan §4.10). `package-linux.sh` installs the generated file. The detail lines stay English (main plan §4.15) |

### 8.4 Fonts

| Package | Change |
|---|---|
| Debian package (`eng/package-linux.sh`) | `Suggests: fonts-noto-cjk, fonts-noto-core` |
| RPM (`eng/fedora/filecat.spec`) | `Suggests: google-noto-sans-cjk-vf-fonts` and `Suggests: google-noto-sans-hebrew-vf-fonts` |
| Arch (`eng/aur/filecat-bin/PKGBUILD`) | `optdepends=('noto-fonts-cjk: Chinese text' 'noto-fonts: Hebrew text')` |
| Tarball, AppImage, Nix, Snap | No dependency mechanism for fonts: the missing-font notice of §2.6 covers them |

Suggested, neither required nor recommended: APT and DNF install recommended packages by default, so on a minimal
system a recommendation would add tens of megabytes for users who read neither script, exactly as a dependency
would [spec: Debian Policy §7.2]. A standard Ubuntu desktop already has both families, and where they are
missing the notice of §2.6 names the package. The Debian and Arch package names were read from the distributions' indexes (`SOURCES.md` §7). The Fedora names
were installed and queried in a Fedora 45 container [EX4]: `default-fonts-cjk-sans` requires
`google-noto-sans-cjk-vf-fonts`, and `default-fonts-he` requires `google-noto-sans-hebrew-vf-fonts`.

### 8.5 The session's language

FileCat reads `LANGUAGE`, `LC_ALL`, `LC_MESSAGES` and `LANG` (main plan §4.7.2). GNOME passes the display language
in `LANG` and the formats in `LC_NUMERIC`, `LC_TIME` and their siblings; KDE Plasma exports `LANGUAGE` as a
priority list and the formats per category. `pkexec` and `sudo` keep these variables by their defaults, which is
why an elevated FileCat ignores them by rule and not by accident.

## 9. macOS

### 9.1 The bundle

`eng/package-macos.sh` writes into `Info.plist`:

```
CFBundleDevelopmentRegion = en
CFBundleLocalizations = ( <the complete list that `system --kind bundle-languages` prints> )
```

and, before the first `codesign`, one folder per entry in `Contents/Resources`: `<name>.lproj/InfoPlist.strings`
(UTF-8), written by `filecat-l10n system --kind infoplist --plist <the bundle's Info.plist>`:

```
CFBundleDisplayName = "FileCat";
CFBundleName = "FileCat";
NSHumanReadableCopyright = "…";
```

- None of the three is a message. The two names are the product name, the same in every language, and the
  copyright line is a legal notice, which is not translated (it holds the holder's name and contact): the tool
  reads the three values from the `Info.plist` the script has just written and copies them into every folder.
  The folders exist to declare the localizations. The area `Bundle` of `FileCat.System` therefore has no
  message and no catalog file; a usage-description string, if the bundle ever gains one, is its first message
  and is written into these files in each language.
- **Which languages are declared** (one rule; `system --kind bundle-languages` prints their `apple` names, one
  per line, and `--kind infoplist` uses that same selection to write a folder for each): English once, first,
  followed in registry order by every enabled left-to-right language,
  Preview ones too; and an enabled right-to-left language only when its state in the registry is `reviewed`.
  With `--english-only` English alone; `--admit <ids>` adds the named languages for a gate build. Decision
  D-L41's admission does not apply here, because the folders hold copies and no translation. The reason for
  the right-to-left rule: the declaration tells macOS which of the user's languages the application can run in, and for
  a right-to-left one macOS would lay out its own parts of the window from the right while FileCat, not yet
  accepted by the user, is still English and left to right. Gate G-EX12-GUI records what macOS really does there.
  For a declared language whose `FileCat.System` component is not Reviewed, the file holds the English strings. macOS then shows its own panels and menu items inside FileCat in that
  language, as it does for the operating system's other text. FileCat's own text follows FileCat's rules
  (a Preview language stays English until the user accepts it), so a user of a Preview language sees system panels
  in their language and FileCat in English until they opt in. That equals what Windows and Linux users see.
- Folder names come from the registry's `apple` values (for example `en`, `pt-BR`, `zh-Hans`).

### 9.2 Signing

The seal covers the files of `.lproj` folders: adding or changing one after signing breaks the signature, and
removing a whole folder does not [EX12]. The folders are therefore written before the first `codesign` call of the
script, and the script's final `codesign --verify --deep --strict` stays the check. `plutil -lint` runs on every
`InfoPlist.strings`. The launch guard reads the bundle's code, not its resources; gate G-EX12-GUI starts a signed
bundle with the folders once on the Mac to confirm that the guard accepts it.

### 9.3 Which language macOS runs FileCat in

macOS picks the first of the user's preferred languages that the bundle declares, and a per-application language
set in System Settings wins. FileCat reads the same result with `CFLocaleCopyPreferredLanguages`
(main plan §4.7.2), then applies its own rules. In the dry run [EX12]: a `pt-PT` preference selected `pt-BR`; a
Traditional Chinese preference selected nothing, so English; `iw` arrived as `he`.

### 9.4 The application menu, panels, right to left

The menu is §4.3. Open and save panels, the Services menu and alerts are macOS's own and follow the language of
§9.3. In Hebrew, macOS lays out its own panels right to left; FileCat's windows follow `RIGHT_TO_LEFT.md`. What a
signed bundle really shows is gate G-EX7-MAC.

### 9.5 The terminal application on macOS

It is not a bundle. It reads the preferred languages with the same call (the account's list; there is no
per-application setting for a program without a bundle). `LANG` and `LC_*` do not choose the UI language on macOS;
`--ui-language` and `FILECAT_UI_LANGUAGE` do. The regional format is what .NET reports there, which follows `LANG`
when a shell sets it [EX2].
