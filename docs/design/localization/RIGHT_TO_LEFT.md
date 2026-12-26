# FileCat localization: right to left

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. Hebrew is written right to left. This
appendix fixes, for every surface of both front ends, what mirrors, what keeps its direction, how FileCat's own
drawn controls behave, how text of two directions is kept readable and safe, and what the keys do. The decisions
behind it are D-L37 to D-L45 of the main plan; the measurements are experiment EX15 (`EXPERIMENTS.md`), made with
Avalonia 12.1.4 in a headless probe over the real windows.

## 1. Principles

1. **The layout mirrors; content keeps its own direction.** Windows, dialogs, menus and lists are arranged from the
   right. A file name, a path, a number, a line of a file, a hex dump and a chart keep the direction they have.
2. **A side that has a name keeps it.** The left panel is at the left in every language; "Move panel right" moves
   to the right of the screen; F1 is at the left of the key bar, as on the keyboard.
3. **Nothing is ever drawn as a mirror image.** No glyph, no picture, no chart.
4. **Direction formatting is FileCat's, and it is not text.** Isolates are written by the formatter around values
   and never come from a catalog or from user data (`FORMATTING.md` §9.3). The guards that escape bidirectional
   controls in names stay exactly as they are.
5. **The terminal is not mirrored,** and shows Hebrew only where FileCat controls the order of cells.
6. The rules are written for "a right-to-left UI language", not for Hebrew, so that another language of the same
   direction needs no change (the mirrored pseudo-language `qps-plocm` proves each rule).

## 2. What mirrors on the desktop

### 2.1 Mechanism

Avalonia mirrors by one inherited property, `FlowDirection`. A right-to-left top level draws everything below it as
a mirror image, and `TextBlock`, the text of a `TextBox` and `Image` flip themselves back [EX15]. Everything else
that draws itself (shapes, icons made of paths, and every control with its own `Render`) stays a mirror image
unless it, or an element above it, is set to `LeftToRight`, which adds the opposite flip.

- `LocalizedApplication` (new, `src/FileCat.App/Services/LocalizedApplication.cs`):

  ```csharp
  public static class LocalizedApplication
  {
      public static AppBuilder Configure(AppBuilder builder);    // in the builder chain; returns the builder
      public static void Install(Application application);      // last statement of the application's Initialize()
      public static bool IsInstalled(Application application);  // for the test
      internal static void ApplyTo(StyledElement root);         // for tests: this element's own resources
  }
  ```

  `Install` adds, in every language, the application-level style
  `new Style(x => x.Is<TopLevel>()) { Setters = { new Setter(Visual.FlowDirectionProperty, new DynamicResourceExtension("FileCatFlowDirection")) } }`
  and sets the application resource `FileCatFlowDirection` to `UiDirection.Window`. With a fixed
  right-to-left value this style reached, in EX15, the main window, every window FileCat opens (viewer, hex
  editor, comparison, Find, Disk usage, reports) and every popup. The same call sets the Fluent texts
  (`UI_AND_PLATFORMS.md` §4.3), adds FileCat's menu item theme (§3.3 there) and installs `MirroredKeys` (§6). It runs after the application's XAML and theme
  are loaded, so that the theme does not replace what it sets.
- **A test changes the language for one window.** The test applications are installed once, in English, and
  tests run in parallel. A test that needs another language creates its window inside its `Loc.UseForTest`
  scope and calls `LocalizedApplication.ApplyTo(window)`, which puts `FileCatFlowDirection` and the Fluent
  texts of the scope's language into that window's own resources; the window, and the popups that open from
  it, find them there before the application's [assumption: a popup's resource lookup goes through the
  control it belongs to, as Avalonia's logical tree has it; `MirroredWindowTests.Dialogs_popups_menus_and_tooltips_inherit_it`
  is the proof]. `MirroredKeys` reads the direction of the top level an event is in, not a process-wide flag.
- **Every application object calls both members,** not only the product's. Package L-C2 adds the calls; in it
  `Configure` returns the builder unchanged, and package L-C6 puts the font fallbacks into it (one
  `FontManagerOptions` with the existing Linux default family, `UI_AND_PLATFORMS.md` §2.6):

  | Class | File |
  |---|---|
  | `App` | `src/FileCat.App/App.axaml.cs` (`Configure` in `Program.BuildAvaloniaApp`) |
  | `StartupRefusalAlert.RefusalApplication` | `src/FileCat.App/StartupRefusalAlert.cs` (`Configure` in `Show`) |
  | `HeadlessTestApplication` | `tests/FileCat.App.Tests/FileListSmokeTests.cs` |
  | `RenderingTestApplication` | `tests/FileCat.Rendering.Tests/RenderingTestApp.cs` |
  | `ShotApp` | `tests/FileCat.Screenshots/Program.cs` |
  | `ShotApp` | `eng/Screenshots/Program.cs` |

  Otherwise the pictures, the layout report and the tests would show an application that the product is not,
  and the start-up alert would not mirror. The three `HarnessApp` classes under `tests/FileCat.NativeAcceptance/`
  are harnesses for acceptance runs in English and call neither [code: these nine classes are every subclass
  of `Application` in the repository].
- An element that must keep left-to-right arrangement sets `FlowDirection="LeftToRight"` on itself (§2.2, §3).
- `UiDirection` (new, `src/FileCat.App/Services/UiDirection.cs`), a static helper; every member reads
  `Loc.IsRightToLeft` when it is called, so a test's language scope is honored:

  ```csharp
  public static class UiDirection
  {
      public static bool IsRightToLeft { get; }               // Loc.IsRightToLeft
      public static FlowDirection Window { get; }              // RightToLeft when IsRightToLeft, else LeftToRight
      public static TextAlignment StartOfWindow { get; }       // Right when IsRightToLeft, else Left
      public static TextAlignment EndOfWindow { get; }         // the opposite
      public static double MirrorX(double x, double width, double total);   // IsRightToLeft ? total - x - width : x
      public static Rect BoundsIn(Visual element, Visual relativeTo);       // both corners translated, then normalized
      public static void SetContent(Control boxOrOwner, TextContentKind kind);   // §2.4
      public static TextContentKind? GetContent(Control boxOrOwner);        // for the tests and the sweep's report
      public static void FollowFirstStrong(TextBox box);       // §2.4
  }
  ```

  There is no "start" or "end" for `HorizontalAlignment`: Avalonia mirrors that with the tree (§2.3), and
  inside a left-to-right element a drawn control computes positions with `MirrorX`.

### 2.2 Surface by surface

"Avalonia" means the automatic behavior measured in EX15 is the wanted one and nothing is set.

| Surface | Rule | How |
|---|---|---|
| Window frame: menu bar, command search box, toolbar order | Mirrors | Avalonia |
| Menus, submenus, context menus | Mirror; a submenu opens to the left; icon at the right, shortcut at the left | Avalonia (measured: menus open at the mirrored place) |
| Dialogs: title, close button, label and field order, button row, tabs, combo boxes, spinners, check boxes | Mirror; the default button is leftmost | Avalonia |
| Scroll bars | The vertical bar is at the left | Avalonia |
| The panel area | **Keeps its sides.** The left panel is at the left | The container of the panels and their splitters (`WorkspaceHost`) is `LeftToRight`, and so is `DockLayer`, the canvas that shows where a dragged panel or tab would land; each `PanelView` sets `UiDirection.Window` on itself, so that the inside of a panel mirrors |
| Dragging a panel to dock it; dragging a tab | The drop zones are where the eye sees them; a tab is inserted where its marker shows | §2.5 |
| Inside a panel: tabs, header, column order, status row | Mirror: the first tab at the right, the Name column at the right | Avalonia for the tabs and rows; `FileListControl` by §3.1 |
| Function-key bar | **Left to right:** F1 at the left; in a cell the number before the label | The bar's container is `LeftToRight`; a label is a text block and reads in its own direction |
| Path line and breadcrumbs | The path reads left to right and stands at the right end of its row | §3.3 |
| Command line: prompt and input | Left to right, at the left of its row | The row is `LeftToRight`; a typed command or path is not sentence text |
| Quick-search row | Mirrors as a row; the typed text takes the direction of its first strong character | The row is a stack of text blocks (`PanelView.axaml`), not a text box: the block that shows the typed text, and the one that shows text an input method is composing (`UI_AND_PLATFORMS.md` §3.4), get `FlowDirection` from `TextDirection.OfFirstStrong` of their text whenever it changes |
| Text boxes | By what they hold: a path, a mask, a pattern, a command, a host or a number is left to right; a name or free text follows its first strong character | §2.4 |
| Notifications, status texts | Mirror; values inside are isolated | Avalonia; the formatter |
| Report windows | The report's text control has the UI language's direction; values inside lines are isolated; a document recorded in English (main plan §4.12.2, rule R2) is shown left to right. One text control has one base direction, so there is no direction per paragraph | `ReportWindow` sets `FlowDirection.LeftToRight` on its text control when it shows a recorded document, which it knows because it shows the heading line then |
| Operations view | Mirrors; a progress bar fills from the right; the speed graph is left to right | Avalonia; §3.6 |
| Viewer, hex view, hex editor, text and binary comparison, editors | The window's bars mirror; the content area is left to right, with its vertical scroll bar at the left where the bar is a separate control | §3.4 |
| A comparison's two sides | **Keep their sides:** the source the window calls "left" is at the left | The container of the two sources is `LeftToRight` |
| Disk usage | The window, the table and the legend mirror; the charts are left to right | §3.5 |
| Picture view and thumbnails | Never flipped | §3.1, §3.6 |
| Tooltips | Mirror; they extend to the left of the pointer | Avalonia |
| Decorative theme backdrops | Mirror with the window (they hold no text and no direction) | Avalonia |
| Native title bar and its buttons | Follow the operating system (known limitation K-5) | Not set: Avalonia 12.1.4 cannot |
| Native file pickers, shell menus, authentication prompts | The operating system's | |

### 2.3 Alignment words in code

`HorizontalAlignment.Left` and `Right`, `Dock`, margins and grid columns are mirrored by Avalonia with the tree:
"left" in code means "start". `TextAlignment.Left` and `Right` on a text block are physical and are not mirrored:
package L-C5 replaces each by `Start` or `End` (EX15 found 36 text blocks that are right-aligned by an explicit
value; all other text blocks use the default `Start`). Inside an element that is set `LeftToRight`, everything is
physical again: a text block there takes `UiDirection.StartOfWindow` or `EndOfWindow` instead of `Start` or `End`,
so that its alignment still follows the window (a number cell stands at the right in a left-to-right window and
at the left in a right-to-left one).

### 2.4 Text boxes, by what they hold

A text box inherits the window's direction, and Avalonia lays its content out as a paragraph of that direction. In
a right-to-left window a typed path "C:\Work\" would be drawn with its last separator at the other end, and a
mask "*.txt;*.log" reordered [EX15]. Isolates cannot help, because the user edits the text. The destination of a
copy that reads wrongly is a safety matter. So the direction of a text box follows its content kind:

| `TextContentKind` | Examples | Direction and alignment |
|---|---|---|
| `Path` | The panel's location box, the destination of Copy and Move, Find's folder field, pack and unpack targets, a file to save | `FlowDirection.LeftToRight`, text aligned to the physical left |
| `Mask`, `Pattern` | The filter box, Find's mask fields, bulk-rename patterns, regular expressions | The same |
| `Command` | The command line, editor and tool command lines, arguments | The same |
| `Host` | Server, port, user name, a Registry path, a URL | The same |
| `Number`, `Hex` | Sizes, counts, offsets, hex fields | The same |
| `Secret` | A password or a passphrase | The same |
| `Name` | A new folder's name, a rename, a bookmark's or workspace's name | First strong: `UiDirection.FollowFirstStrong(box)` sets the box's `FlowDirection` from `TextDirection.OfFirstStrong(text)` each time the text changes; an empty box, and one whose text has no strong character (digits alone), takes the window's direction |
| `FreeText` | A comment, a search for text inside files; a read-only text box that shows a message for selecting and copying | The same as `Name` |

- `UiDirection.SetContent(box, kind)` applies the row. Avalonia's `TextAlignment.DetectFromContent` is not used: it
  chooses the alignment only and leaves the paragraph's direction as the window's.
- **Cases the examples do not name.** A date or time field, an attribute field and a permission-mode field are
  `Number`; a hash is `Hex`. For a text box that Avalonia builds inside another control (an editable combo
  box, a numeric field, an auto-complete box) `SetContent` is called on that owner, whose `FlowDirection` the
  inner box inherits. A box whose kind changes while it is open (free text or a regular expression by a check
  box; hex or text) gets `SetContent` again from the code that handles the switch. A read-only box that shows
  a path, a command or bytes has that kind.
- **The placeholder of a left-to-right box.** In a right-to-left UI language such a box still shows a
  placeholder that is a sentence of that language. `Placeholder.Set` (`UI_AND_PLATFORMS.md` §2.2, R-L12) then
  wraps the placeholder in a first-strong isolate (`TextDirection.IsolateFirstStrong`, when
  `Loc.IsolationEnabled`), so that the sentence is ordered as one right-to-left unit; it stays at the box's
  physical left, where typing starts. The tooltip and the help text get the plain text.
- Package L-C5 classifies every text box FileCat constructs. In code these are `new TextBox`, a target-typed
  `new()` of a `TextBox` field, and the subclass `PanelAddressTextBox`; in AXAML the two `TextBox` elements of
  `MainWindow.axaml` (`CommandSearchBox`, `CommandLine`) and the two `PanelAddressTextBox` elements of
  `PanelView.axaml` (`PathBox`, `FilterBox`) [code]. An earlier search counted 79 constructions in 47 files;
  the number is for orientation, because completeness is proved, not counted: a text box without a content
  kind fails `MirroredWindowTests.Every_text_box_has_a_content_kind` in the three windows it opens, and the
  sweep's check `-Check ContentKinds` in every window the sweep reaches, so a new one cannot be forgotten.
- Inside a text box the arrow keys move the caret in logical order, whatever the direction: in Hebrew text Left
  moves the caret to the right. Avalonia does this; FileCat does not change it (known limitation K-11).

### 2.5 Dragging

The code that docks a panel and reorders tabs by dragging computes rectangles from `TranslatePoint(default, …)`
plus `Bounds.Size` and compares physical X positions: the calls of `TranslatePoint(` in `src/FileCat.App` (16
calls in 8 files [code]) and the comparisons of a pointer's X with a control's bounds beside them, among them
`MainWindow.Layout.cs` `ShowDropTarget` and `DropAt`, and `PanelView.axaml.cs` `TabDropAt` and
`ScrollTabsToward` (an earlier, wider search counted 53 uses in 19 files; that number is for orientation). In a mirrored
`PanelView` the translated origin is the panel's right edge, so a rectangle built that way lies one panel width
off.

- Every rectangle that is built from a translated origin uses `UiDirection.BoundsIn(element, relativeTo)` instead.
- `DockLayer` is `LeftToRight` (§2.2), so that the dock preview and the tab-drop marker are placed in the
  coordinates their code computes.
- `TabDropAt` and `ScrollTabsToward` compare along the strip's logical axis: in a mirrored strip a pointer further
  left is a higher index, and the edge that scrolls toward the later tabs is the left one.
- Package L-C5 works through these sites; `MirroredDragTests` (`TESTS.md` §8.1) calls the two test entry points
  (`DropAt` over each quarter of a panel, `TabDropAt` across a strip) in a mirrored window and expects the logical
  results of the left-to-right case.

## 3. Controls that draw themselves

EX15 found eleven files that override `Render` and twenty places that create text objects. Under a right-to-left
window every one of these controls is drawn backwards today: glyphs, pictures and charts are mirror images. Each
control therefore opts out of the automatic flip and, where its content has a reading order, arranges it itself.
The eleven files, found by searching `src/FileCat.App` for `override void Render(` [code]:
`Controls/FileListControl.cs`, `Controls/PathLine.cs`, `Controls/TextViewer.cs`, `Controls/HexView.cs`,
`Controls/HexCompareView.cs`, `Views/CompareTextView.cs`, `Controls/DiskSpace/AnalysisChartControl.cs` and
`AnalysisChartControl.Export.cs`, `Controls/PictureView.cs`, `Controls/SpeedGraph.cs` and
`Controls/ThemeEffects.cs`. The text objects are the table of §3.7, found by searching for `new FormattedText(`,
`new TextLayout(` and `new GlyphRun(`. Line numbers in this appendix are the baseline's: a site is found by
its file and by what the table says it creates.

General rules for all of them:

- The control sets `FlowDirection = FlowDirection.LeftToRight` on itself in its constructor. Its `Render`, its
  pointer coordinates and its text objects are then exactly as today.
- A control that mirrors its arrangement reads `UiDirection.IsRightToLeft` and computes mirrored positions with
  `UiDirection.MirrorX`. Hit-testing, selection rectangles, drag feedback and scroll offsets use the same function,
  so a click lands on what the eye sees.
- Every `FormattedText` and `TextLayout` gets its paragraph direction from the kind of text: **content**
  (paths, numbers, dates, sizes, hex, lines of a file) is `LeftToRight`; a **name** takes the direction of its
  first strong character (`TextDirection.OfFirstStrong(text)`); a **message** (a column title, a notice) takes the
  UI language's direction.
- Scroll bars. One that belongs to an Avalonia control in the mirrored tree appears at the left by itself. The
  file list, the text viewer and the two hex views create `ScrollBar` children and arrange them themselves,
  inside the subtree that this section sets `LeftToRight`: each of these controls arranges its vertical bar at
  the physical left when `UiDirection.IsRightToLeft`. The file list's horizontal bar is set `RightToLeft`, so
  that its thumb starts at the right, where the Name column is; the viewers' horizontal bars stay as they are,
  because their content is left to right.

### 3.1 `FileListControl` (details and picture tiles)

| Aspect | Right-to-left behavior |
|---|---|
| Column order | Mirrored: Name at the right, then the other columns leftwards. Column positions come from one function that maps a column's logical offset and width to a rectangle through `UiDirection.MirrorX` |
| Name cell | The icon at the right end, the name to its left, aligned to the right. The name's paragraph direction is first strong, so a Hebrew name reads right to left and a Latin name left to right; the cut mark is at the logical end of the name |
| Size, date, attribute and other value cells | Text left to right. A cell that is right-aligned in English (sizes) is left-aligned, that is, aligned to the end side; a cell that is left-aligned in English is right-aligned |
| Column titles | Messages: paragraph direction of the UI language; the sort arrow at the title's end side |
| Selection, focus rectangle, marks | Full row, unchanged |
| Tree-like indentation, link and overlay badges | From the right |
| Horizontal scrolling | Offset 0 shows the Name column at the right edge. The Right key scrolls so that content further right appears, the Left key the opposite (§6) |
| Column resize and reorder by pointer | The pointer's visual movement decides; the column's logical width changes by the mirrored amount |
| Picture tiles | Tiles flow from the right; a thumbnail is never flipped; the name under a tile is a name cell |
| In-place rename | The text box is of the kind `Name` (§2.4: first strong) and sits over the name cell |
| Empty-list and error message | A message: UI language direction, centered |
| The fast path of `CellText` (a `GlyphRun` without shaping for characters below U+0590) | Unchanged: such text has no right-to-left character. Any other text goes through `FormattedText` with the direction rules above |

### 3.2 `CellText`

`CellText.Draw` and its measuring functions get a parameter `CellTextKind { Content, Name, Message }` that selects
the paragraph direction by the general rule. The three `FormattedText` creations (lines 55, 64 and 116) use it;
the metrics probe ("Ag") stays `LeftToRight`. Trimming is at the logical end, with the ellipsis after the last
kept character in reading order.

### 3.3 `PathLine` and other places that show a path alone

- `PathLine`'s `TextLayout` (lines 109 and 110) is `LeftToRight`. Its own shortening (root, "…", last parts) is
  unchanged. In a right-to-left window the line is placed with its end at the right edge of its row.
- `PathTextBlock` and the command prompt (`MainWindow.axaml`, `CommandPrompt`) set `FlowDirection="LeftToRight"`:
  a path that stands alone is a left-to-right paragraph. EX15 showed why: in a right-to-left paragraph the
  zero-width break opportunities that `Formatters.WrappablePath` inserts made even an ASCII path come out with its
  parts in reverse order in Avalonia's layout (the bidirectional algorithm alone does not predict that for an
  ASCII path, so it is a property of that layout; the rule holds either way), `PathSegmentEllipsis` swaps the two halves, and the prompt's leading ellipsis moves to
  the wrong end.
- A displayed path, whether standalone or in a sentence, follows the per-component direction rule of
  `FORMATTING.md` §9.1–§9.3. Apply it in `PathLine` before injecting wrap opportunities or choosing the
  shortened form. Keep path separators and ellipses between components. Editable text and copied raw values
  retain their underlying characters.

### 3.4 `TextViewer`, `HexView`, `HexCompareView`, `CompareTextView`

Content is left to right and is drawn exactly as today (file contents are out of scope, known limitation K-7).
Their notices (the viewer's "Loading…" texts, line 649) are messages and take the UI language's direction.
`CompareTextView` passes the control's own flow direction to its text layouts (line 695); with the control set
`LeftToRight` that is the wanted value. The two sources of a comparison keep their sides (§2.2).

### 3.5 `AnalysisChartControl` and its export

Charts are drawn left to right. A label inside a chart is a name (first strong) or a message (UI language); a
value label is content. The exported picture is the same drawing. The legend and the table beside the chart are
ordinary controls and mirror.

### 3.6 `PictureView`, `SpeedGraph`, `ThemeEffects`

- `PictureView`: `LeftToRight`. A picture is never flipped (EX15: today it is). Its messages are a `TextBlock` and
  need nothing.
- `SpeedGraph`: `LeftToRight`: time runs to the right in every language.
- `ThemeEffects` (the backdrop): no change; it holds no text and mirrors with the window.

### 3.7 Every text object, and its rule

| File | Line | Creates | Rule |
|---|---:|---|---|
| `Controls/CellText.cs` | 55, 64 | `FormattedText`, cell text | By `CellTextKind` |
| `Controls/CellText.cs` | 116 | `FormattedText`, metrics | `LeftToRight` |
| `Controls/CellText.cs` | 158 | `GlyphRun`, fast path | Unchanged |
| `Controls/FileListControl.cs` | 827 | `FormattedText`, text width | By the kind of the text measured |
| `Controls/FileListControl.cs` | 1539 | `FormattedText`, empty-list message | Message |
| `Controls/HexCompareView.cs` | 80, 121, 253, 531 | `FormattedText`, metrics and rows | `LeftToRight` |
| `Controls/HexView.cs` | 300, 475 | `FormattedText`, metrics and rows | `LeftToRight` |
| `Controls/PathLine.cs` | 109 | `TextLayout`, the path | `LeftToRight`, stated explicitly |
| `Controls/TextViewer.cs` | 295 | `FormattedText`, metrics | `LeftToRight` |
| `Controls/TextViewer.cs` | 412 | `TextLayout`, a line of the file | `LeftToRight`, stated explicitly |
| `Controls/TextViewer.cs` | 649 | `FormattedText`, notice | Message |
| `Controls/DiskSpace/AnalysisChartControl.cs` | 668 | `FormattedText`, chart labels | Name or message, by the label |
| `Controls/DiskSpace/AnalysisChartControl.Export.cs` | 219 | `FormattedText`, exported chart | The same |
| `Services/ContentFontPolicy.cs` | 57 | `FormattedText`, font probe | `LeftToRight` |
| `Views/CompareTextView.cs` | 695 | `TextLayout`, a source line | `LeftToRight` |

The culture argument of each creation stays `CultureInfo.CurrentUICulture`, which is the UI language's culture
after `Loc.Start`; it selects font fallback.

## 4. Icons

Toolbar and menu icons are images, which Avalonia does not flip [EX15]. That is right for almost all of them: a
check mark, a magnifier, a question mark and a logo have no direction. An icon that shows **movement in reading
order** is drawn mirrored in a right-to-left window; an icon that shows a **side of the screen** is not.

| Icon (`CommandIcons`) | In a right-to-left window |
|---|---|
| Back, Forward | Mirrored (Back points right) |
| Next tab, Previous tab; Next theme, Previous theme | Mirrored |
| Restore previous workspace | Mirrored |
| Switch panel back | Not mirrored: the panels keep their sides, so its arrow points at the panel the focus goes to |
| Tree and group expander arrows drawn by FileCat | Mirrored (Avalonia mirrors its own) |
| Move panel left, Move panel right; Move tab left, Move tab right | Not mirrored: the command acts on the side it names (§6) |
| Undo, Redo, Refresh and every other icon | Not mirrored |

`CommandIcons` gets a set `MirrorInRightToLeft` of command IDs: those of the first three rows of the table
(`CommandIds.Back`, `Forward`, the next and previous tab, the next and previous theme, and the command that
restores the previous workspace; the package looks up the IDs in `CommandIds`). The function that builds an
icon's image (`Create`) applies a horizontal flip to the drawing of those IDs when
`UiDirection.IsRightToLeft`, and the cache key gains the direction. A new directional icon is added to the
set in the same change that adds the icon.

Expander arrows need no code: they are `Path` shapes in templates, and a path under a mirrored parent stays
a mirror image, which is the wanted result for an arrow that points along the reading order [EX15: `Path` and
`PathIcon` are not flipped back]. A tree drawn inside a control that is set left to right draws its arrow
mirrored itself, with `UiDirection.MirrorX` for the place and a negative horizontal scale for the shape.
Every other path or shape that FileCat places directly in a window (found by searching `src/FileCat.App` for
`<Path `, `new Path` and `PathIcon`) is put inside a `LeftToRight` host unless it is an expander arrow; the
package's receipt lists them.

## 5. Text of two directions

### 5.1 Inside a message

`FORMATTING.md` §9.3 has the table. In a right-to-left UI language every placeholder is isolated. A first-strong
isolate goes around names and outside text, and around every value that holds words of the UI language: sizes,
rates, durations, time left, dates and times with their units and month names, key names and command titles.
Codes and bare numbers take a left-to-right isolate. Paths also use a separate left-to-right isolate for each
right-to-left component, with separators outside those components. The split matters because a Hebrew unit must
stand at the left of its number ("512 בייטים"), which a left-to-right isolate would turn around, while "1.5 MB"
and "Ctrl+C" begin with a Latin letter and stay left to right either way. EX15 confirmed that Avalonia's text layout honors isolates: a path with a Hebrew
folder in a right-to-left paragraph benefited from isolation in the tested sample. The review's adjacent-folder
case requires the component boundaries even with an outer isolate. See `EXPERIMENTS.md` EX15.

In a left-to-right UI language a value is isolated when it holds a right-to-left character. This also repairs a
defect that exists today in English: a path with Hebrew folder names is reordered inside English sentences.

### 5.2 English text in a right-to-left UI

A message that is served from the English catalog while the UI language is right to left (a message marked
`english`, or one whose translation is missing) is wrapped as a whole in a left-to-right isolate by the formatter.
Without it, a sentence that starts with a number or ends with a period is reordered ("3 folders, 12 files" was
drawn as "folders, 12 files 3" in EX15).

### 5.3 What a translator does

Nothing, in almost every message. Where literal Latin text inside a Hebrew sentence would be reordered (a product
name followed by punctuation, "C++"), the translator writes `{ltr:…}` around it (`CATALOG_FORMAT.md` §5.3). The
validator rejects every bidirectional control character in a catalog (V-07).

### 5.4 Two sides shown by their places

A comparison shows its two sources by their places on the screen: the source the window calls "left" is at the
left in every language (§2.2). A text that names both in that order ("{left} ↔ {right}" in the titles of the
comparison windows and in the heading of the folder comparison, "0x… ↔ 0x…" in a difference row) must keep
the first one at the left. In a right-to-left paragraph the first operand would be drawn at the right, over the
right source.

Such a message carries the catalog field `"sides": true` (`CATALOG_FORMAT.md` §4.1). The formatter wraps the
whole text of a message with that field in a left-to-right isolate when the UI language is right to left, as it
does for English text (§5.2); each name inside keeps its own first-strong isolate. In filecat-tui the row is
laid out with a left-to-right base. The character "↔" is allowed only in a message with the field (V-11).

### 5.5 Controls that show the same text differently

EX15 found that a `TextBlock` keeps a final neutral character with the left-to-right run before it, while
`SelectableTextBlock` and `TextBox` put it at the paragraph's end. With §5.1 and §5.2 in place the difference
disappears for FileCat's texts, because no run of another direction is left without an isolate. The test of
`TESTS.md` §8.1 (`IsolationRenderTests`) compares the three controls.

### 5.6 Where isolates are removed

Isolates exist only in the desktop application's rendered strings (`Loc.IsolationEnabled`, main plan §4.5). Text
that leaves its screen has them removed by `TextDirection.StripIsolates`: the clipboard, saved reports and
exports, logs, accessible names and announcements. A person's own data is copied as it is: the path, the name or
the command that a command copies goes through `TextClipboard.SetExactAsync`, everything that a window shows through
`TextClipboard.SetTextAsync`, and the text that somebody selects in a report or a notice is caught when Avalonia copies it.
A name that FileCat proposes for a file, a word that a person types and the search words of a command are rendered without
isolates from the start (`CATALOG_FORMAT.md` §10). The switch and these places arrive in one commit (package
L-C7), so no build has isolates without the places that remove them. filecat-tui, the workers and the helpers
never produce an isolate, so there is nothing to remove: the terminal's frame writer gets a text's parts with
their directions as segments instead (§7). English text for records and logs never holds one.

### 5.7 Spoofing

A name is escaped before it is isolated, so it cannot contain a character that closes the isolate or opens an
override. The visible escape (`\u202E`) stays visible in every language. For paths the isolate of one component
cannot reorder another. See `IsolationTests.A_value_cannot_close_the_isolate` and
`IsolationRenderTests.Adjacent_Hebrew_path_components_keep_root_to_leaf_order`.

## 6. Keys

No default shortcut changes with the language (prompt §9). What each key does in a right-to-left window:

| Key or command | Behavior | Implemented by |
|---|---|---|
| `Alt+Left`, `Alt+Right` (Back, Forward) | Unchanged | Nothing changes |
| Tab (switch panel), `Ctrl+Left` / `Ctrl+Right` (open in the other panel) | Unchanged; the panels keep their sides | Nothing changes |
| Move panel left / right (`Alt+Shift+Left` / `Right`) | To the left / right of the screen | Nothing changes: the panel area is `LeftToRight` |
| Move tab left / right | To the left / right of the screen. The tabs are mirrored, so "left" is the higher index | The two commands swap their index direction when `UiDirection.IsRightToLeft` |
| Next tab, Previous tab (`Ctrl+Tab`, `Ctrl+Shift+Tab`) | Logical: the next tab is to the left | Nothing changes |
| Left, Right in the file list (horizontal scroll) | Scroll toward the side the key points at | `FileListControl`, with its mirrored offsets |
| Left, Right in picture tiles | Move the focus to the tile at that side | `FileListControl` swaps the index step when mirrored |
| Left, Right in a tree drawn by FileCat | The key that points away from the indentation collapses; the key that points toward the children (Left) expands | The control swaps the two |
| Left, Right in Avalonia's menus, tab strips, tree views, horizontal lists and sliders | Visual: in a menu bar Left goes to the menu at the left; in a submenu the key that points to where the submenu opens (Left) opens it and the other closes it; in a tree view Left expands and Right collapses; in a horizontal list and a tab strip the focus moves to the side the key points at; a slider's thumb moves to that side | `MirroredKeys` (new, `src/FileCat.App/Controls/MirroredKeys.cs`), installed by `LocalizedApplication.Install`: a class handler for `InputElement.KeyDownEvent` on `TopLevel` with the tunnelling strategy (a popup is a top level, so menus are reached). For a Left or Right key, with or without Shift, in a top level whose `FlowDirection` is `RightToLeft`, whose source lies inside a `Menu`, `ContextMenu` or `MenuItem`, a `TabStrip`, a `TreeView`, a `Slider`, or a `ListBox` whose items panel is horizontal, and inside neither a `TextBox` nor an element set `LeftToRight`: it marks the event handled and raises a new key event with the other key on the same source, marked so that the handler lets its own event pass. Avalonia 12.1.4 does not mirror these keys (its open issue on arrow keys in right-to-left layouts). `MirroredKeyTests.Handler_is_still_needed` fails when a later Avalonia does it itself, which is the signal to remove the handler |
| Left, Right, Home, End in a text box | Avalonia's own text navigation: the caret moves in logical order, so in right-to-left text Left moves it to the right (known limitation K-11) | Nothing changes |
| Command titles that name a side ("Move panel left") | Translated literally; they act on that side | |

## 7. The terminal

- **No mirroring.** Panels, columns, the function-key row and hint rows are arranged as in English.
- **Where right-to-left text is shown.** Only in a terminal on the allow-list of `UI_AND_PLATFORMS.md` §5.5: one
  that is recognized, is not reached through SSH or a multiplexer, and whose check has passed. There the
  terminal is switched to explicit mode at start (as today) and draws cells in the order FileCat sends them.
  Elsewhere filecat-tui uses English and says why once (§5.5 and §5.8 there).
- **How a row is laid out.** A message arrives at `TerminalFrame.Put` as a `LocalizedText` (main plan §4.2), and
  for a right-to-left language the frame writer asks it for its `TextSegments`: literal text of the UI language,
  and values with their kind (left to right, or first strong). A `string` given to `Put` (a name, a path, a
  number the terminal formats itself) is one first-strong segment. For a right-to-left language the frame writer computes the visual
  order of one text: its base direction is right to left, unless the segments say `LeftToRightBase` (an
  English-served message, a `sides` message: §5.2, §5.4), in which case the segments stand in their logical
  order from the left; each segment is one unit; inside a segment `TerminalUnicode.VisualOrder` orders the
  characters as it does for file names today, with the segment's own direction as its base (left to right for
  a left-to-right segment and for literal text of an English-served message; the direction of its first
  strong character for a first-strong segment; right to left for literal text of the UI language). The result occupies the
  cells that an English text of the same width would occupy: a slot that is left-aligned stays left-aligned, and
  only the order of the cells inside the text is visual. No bidirectional control character is written.
- **Cutting.** Fit and cut in logical order at a grapheme or complete escaped-evidence token boundary. Place the
  cut mark as a separate outer layout token at the logical end. For a right-to-left sentence it occupies the
  leftmost cell of the resulting run. Keep an already visually ordered evidence segment atomic. If it alone
  exceeds the available cells, use the baseline evidence clipping function before wrapping it.
- **Segments.** A segment's kind follows `FORMATTING.md` §9.3: left to right for paths, codes and bare numbers,
  first strong for names and for values with words of the UI language (sizes, durations, dates, key names).
  A path uses one left-to-right outer segment with per-component layout, or one atomic segment when produced by
  the existing ordered evidence helpers. The frame must never reorder that helper's result again.
- **Base direction in `TerminalUnicode.VisualOrder`.** L-C8 uses level 0 and strong class L for a left-to-right
  paragraph, level 1 and class R for a right-to-left one. Compute the boundary types for W1, W2 and W7 and
  the embedding direction for N0–N2 from that paragraph level. Initialize levels to the paragraph level and
  apply I1 for an even level, I2 for an odd level. Reset trailing whitespace by L1 and reorder and mirror whole
  grapheme units by L2/L4. Take the baseline no-RTL early exit only for a left-to-right base. Keep this as a
  layout calculation on units and segment metadata, with no emitted directional controls.
  [UAX #9](https://www.unicode.org/reports/tr9/tr9-52.html).
- **Cells.** Hebrew letters are one cell; points and marks are zero. Vowel points are not used in the catalog.
- **Hint rows.** The items keep their English order from the left, and the separators between them stay. An item that begins with a key segment (a key and its label, several keys and a label, the pairs of a panel footer; a key that the row writes as text is a key segment through the directive `{key:…}`, `CATALOG_FORMAT.md` §5.3, so that "1-9 Go" is laid out like "Enter Go" beside it) is laid out left to right, segment by segment; each label is ordered inside its own cells, and the
  spaces at its two ends stay where they are, so that the space between a key and its label stays between
  them; any
  other item (a label alone, a short instruction such as "Type {word}, then {enter}") is a text of the UI
  language and is laid out by the rule above. The Escape item is always kept (`UI_AND_PLATFORMS.md` §5.2).
- **Worked rows.** The first column is the text in logical order with its segments in brackets; the second is
  what the cells hold from the left. `HebrewRowTests` (`TESTS.md` §8.1) asserts exactly these.

  | Logical text | Cells, from the left |
  |---|---|
  | [literal `העתקה אל `][path `C:\Work\a.txt`] | `C:\Work\a.txt לא הקתעה` |
  | [literal `גודל: `][size, first strong `512 בייטים`] | `םיטייב 512 :לדוג` |
  | An English-served message, [literal `3 folders, 12 files`] | `3 folders, 12 files` |
  | A hint row, [key `Enter`][literal ` אישור`], two spaces, [key `Esc`][literal ` ביטול`] | `Enter רושיא  Esc לוטיב` |
  | The first row cut to 16 cells: fifteen cells in logical order, then the cut mark | `…C:\Wor לא הקתעה` |

  In the second row the unit stands at the left of its number, because the size is one right-to-left unit
  whose digits keep their own order; in the last row the cut mark is at the left, where the sentence ends.
- **Input fields** in the terminal keep left-to-right editing, as today; typed Hebrew is shown through the same
  ordering.
- **Text before the screen** is English for a right-to-left language (`UI_AND_PLATFORMS.md` §5.7).

## 8. Installers and operating-system files

- Inno Setup's Hebrew translation sets `RightToLeft=yes`; FileCat's own pages and message boxes follow it
  (`UI_AND_PLATFORMS.md` §7.4).
- The elevated helper's consent window is a task dialog: it gets the right-to-left layout flag
  (`TDF_RTL_LAYOUT`) when the helper's language is right to left; paths in it are isolated left to right. The
  message boxes the helper falls back to (`ConsentDialog.cs`) get `MB_RTLREADING` and `MB_RIGHT` in that case.
  Whether the task dialog and the message box honor the isolates around a path is part of gate G-EX2-ELEV.
- The native launchers' message boxes get `MB_RTLREADING` and `MB_RIGHT` in that case, and so does the message
  box of `DesktopAdmission.ShowRefusal`. The start-up alert window mirrors because its application object calls
  `LocalizedApplication.Install` (§2.1).
- macOS: `he.lproj`; the system lays out its own panels. Linux: `[he]` keys and `xml:lang="he"` elements.

## 9. What is not done

- File contents are not rendered right to left: the text viewer, the hex views, the comparison and the editors
  show right-to-left files as they do today (K-7). The gaps: no right-to-left paragraph direction for a Hebrew
  text file, no bidirectional caret movement in FileCat's own editor surfaces.
- The native title bar is not mirrored (K-5).
- The terminal's layout is not mirrored, and filecat-tui is English for a right-to-left language in every
  terminal that is not on the allow-list of `UI_AND_PLATFORMS.md` §5.5.
- No shortcut differs by language.

## 10. Checks

`TESTS.md` §8 lists the automated tests (all with `qps-plocm`), the scan for escaped isolates, and the short list
that needs a Hebrew reader. Gates: G-RTL-HE, G-RTL-TITLEBAR, G-EX5-TERMINALS (`TESTS.md` §12).
