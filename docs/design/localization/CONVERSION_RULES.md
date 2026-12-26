# FileCat localization: conversion rules and tooling

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It says how every existing English text becomes a
catalog message, which helpers disappear, how each place where logic reads display text is replaced, and how the
tools that do and guard the work behave. The person or agent who converts a surface applies these rules and decides
nothing.

Counts come from the EX1 inventory at the baseline (`INVENTORY.md`). "UI" and "exception" give the number of texts of
each kind that a rule applies to.

## 1. Principles

1. **One message is one complete thought**: a sentence, a question, a phrase that stands alone (a title, a label, a
   button), or a list item. Never a piece that code glues to another piece.
2. **English stays as it is**, character for character, unless a rule of §6 changes it. A conversion that changes
   wording for any other reason is wrong.
3. **Values go in through typed placeholders.** A call site never formats, quotes, escapes, shortens, lower-cases or
   pads a value for a sentence; the placeholder's type does it (`FORMATTING.md`).
4. **What varies with a count is a plural message; what varies with a kind is a selector message.** Each variant is a
   whole text.
5. **The catalog is the only place a text exists.** After conversion no English text remains in code, tests excepted
   (§8.5).
6. **Logic never reads text.** A decision uses a typed value, a code or a key (§5).

## 2. From a literal to a message

### 2.1 Which area

The area is decided by the source file, with the table of §8.4 (one row per work package). Files of one window or
page share an area; a file not in the table takes the area of its folder's row.

### 2.2 Which name

The tool derives `<Name>` deterministically:

0. When the text is the whole result of a member that does nothing but return it (an expression-bodied method or
   property, or a body of one `return` statement, such as `CabTexts.TooManyFiles`), the name is the member's
   name, and steps 1 to 4 are skipped. When that text is split into several messages (C-03, C-06), the first in
   the order of the text takes the member's name and the others the name with `2`, `3`, … after it
   (`TestPassed`, `TestPassed2`, `TestPassed3`). Otherwise the name comes from the English text:
1. Take the `other` text for a plural message, the first selector value's text for a selector message, the first
   step for a `fit` message.
2. Replace each placeholder by its name with an upper-case first letter (`{count}` → `Count`); drop quotation marks
   and punctuation; split into words at spaces, hyphens and slashes.
3. Drop the words `a`, `an`, `the`, `of`, `is`, `are`, `was`, `were`, `be`, `been`, `in`, `on`, `for`, `and`, `or`,
   compared without regard to case, unless fewer than two words would remain.
   A word that came from a placeholder is never dropped.
4. A word written in capitals only is first put in lower case ("DELETE PERMANENTLY" gives `DeletePermanently`).
   Upper-case the first letter of each remaining word, keep the rest as written, remove every character outside
   `[A-Za-z0-9]`, drop a word that is then empty, and join the first six words. While the name is longer than 48
   characters (the limit of `CATALOG_FORMAT.md` §3) its last word is dropped; a single word that is longer is cut
   to 48 characters. A name that would start with a
   digit gets the prefix `N`. When no word remains (a text of punctuation only), the name is `Text`.
5. If the area already has that name for another message, append the seventh word, then the eighth, as long as
   the name stays within 48 characters; if it is still taken, append `2`, `3`, … (cutting the name so that the
   number fits).

"Removed {count} items from the result set. Nothing was deleted." → `RemovedCountItemsFromResultSet`.
"There is no target panel. Type the folder to copy to." → `ThereNoTargetPanelTypeFolder`.
"Move “{name}” to the Recycle Bin" (the first selector value) → `MoveNameToRecycleBin`.
The message names in the examples of §3 follow this algorithm; `RewriterTests` has fixtures of its own
(`TESTS.md` §4.3), whose expected names follow it too.

Reuse an existing message in the same area only when the full source entry agrees after NFC and canonicalization
under `CATALOG_FORMAT.md` §§4–5. Compare the whole entry except its assigned name. In particular compare every
variant and step, ordered argument names, types and options, selector and plural binding, fixed chords,
`mnemonics` and its group, `safety`, width and length, `deferred`, `ref`, `quotes` and translator context. A
proposal without complete metadata stays a proposal until review. It cannot inherit an existing entry's review.

The algorithm names the messages that the rewriter makes from code. The messages that this plan defines by name
keep the names it gives them: the areas `Units` and `Lists` of `FileCat.Core` (written by hand in package L-A3;
`FORMATTING.md` §16 has every entry), the four messages of the area `Errors`, which have 42 English texts (`FORMATTING.md` §13, package L-B1),
the command areas (named by the command's ID constant), and `Session.TypedWord…`.
The rewriter never adds to the areas `Units` and `Lists` and never reuses from them, so list patterns whose
English texts are equal (`ListAndStart`, `ListAndMiddle`: both "{a}, {b}") stay separate messages.

### 2.3 Which role

From the sink of the literal (the EX1 sink categories), by the first row that matches:

| Sink | Role |
|---|---|
| Argument of an exception constructor, of `Fault`, or of a method that returns an exception | `error` |
| `CommandRegistry` `Add` title / key-bar label / `Describe` / keywords | `commandTitle` / `keyBar` / `commandDescription` / `keywords` |
| `AutomationProperties.SetName` or `.Name` / `SetHelpText` / a live-region announcement call | `accessibleName` / `accessibleHelp` / `announcement` |
| `ToolTip.SetTip`, `RichTip`, `HeaderHelp` | `tooltip` |
| `DialogButton`, a `Button`'s `Content`, a confirm-text parameter | `button` |
| `MenuItem.Header`, a `MainMenuModel` header | `menuItem`, `menuHeader` |
| A dialog's title parameter, `Window.Title`, a section title | `title` |
| `PromptOptions.Message`, `ConfirmAsync` message, a dialog body paragraph | `dialogBody`; `question` when the text ends with `?` |
| `TextBox.PlaceholderText` | `placeholderText` |
| `ColumnSpec` header, `InspectionTable` column | `column` |
| `InspectionSection` title or field name / field value | `inspectorLabel` / `inspectorValue` |
| `ComboBox` items, `ChoiceItem`, radio and check box captions | `choice` |
| `MainViewModel.Notify`, `Offer`, a notification call | `notification` |
| A job's title, summary or issue (`JobRequest.Description`, `Job.TitleText`, `Job.SummaryText`, `JobIssue.Message`, `Job.Issue(…)`) | `title` for a title, `status` for a summary, `error` for an issue; the message is `deferred` |
| A status-line assignment (`SetStatus`, `_status`, `Status(…)`) | `status` |
| `LocalTerminalSession.FitKeys` | `hint` when the variants are rows of keys and labels (every item of the first variant starts with a key token of §8.3, or the row has two or more items); otherwise the role of the row's place, `status` |
| `Job.Issue(…)`, an arm of `ErrorText.Describe`, an inspection warning | `error` |
| `Expander.Header`, a group box title | `title` |
| A caption, button or page text in an Inno Setup script | `installer` |
| A text of a native launcher or helper | `native` |
| A text written into a desktop entry, AppStream file, bundle file or policy file | `system` |
| A unit, list or joiner message of `FORMATTING.md` | `label` |
| `HelpTable`, help pages | `help` |
| A report or export line for people (`*Report.Line`, `SpokenReport`) | `report` |
| `Console.Out` or `Console.Error` text of an entry point | `consoleHelp` |
| A `TextBlock.Text` or `ContentControl.Content` not matched above | `label` |
| Anything else that reads as a sentence | `status` |

The role of a text that is returned by a member and used at several sinks is the role of the first sink in this
table that any use matches. The rewriter sets `deferred` on a message whenever the sink it writes to takes a
`LocalizedText` or the member it is in returns one.

### 2.4 Which placeholder types

From the type of each inserted expression and how it is written:

| Inserted expression | Placeholder type | Name |
|---|---|---|
| A `string` that is an item's name (`.Name`, a parameter called `name`, `fileName`, `archive`, `member`), or already wrapped in `SafeName(…)` or `ShortName(…)` | `name` | `name`, or the parameter's name |
| A `string` that is a path (`.Path`, `GetDisplayPath(…)`, `FullName`, a parameter called `path`, `folder`, `destination`) | `path` | `path`, `destination`, … |
| `exception.Message`, `Reason(exception)`, a server's or tool's reply | `text` (via `ErrorText.ForPeople` where the value is an exception, §3.10) | `detail` |
| The result of an accessor or of a text-producing member that returns a whole sentence or list item | `msg` | by meaning: `reason`, `detail` |
| The result of a text-producing member that returns a word or phrase used inside the sentence | no placeholder: a selector (§3.4) | |
| An integer that counts things, with or without `:N0` | `count` | `count`, or the variable's name |
| An integer that is a position, an ID or a number of a thing ("block 3", "line 12") | `ordinal` | `block`, `line` |
| Another number | `number` (with `style` from the format clause: `0.#` → `decimal1`, `0.00` → `decimal2`, `X` → `hex`) | by meaning |
| `Formatters.SizeWithUnit`, `CabTexts.Size` of a value / `Formatters.Size`, `SizeText.Compact` / `ExactSize` / `TerminalText.Bytes` and the other terminal and Core helpers that write KiB | `size` with the style `unit` (default) / `compact` / `exact` / `binary` | `size` |
| `Formatters.Rate`, `AverageDataRate` | `rate` | `rate` |
| `Formatters.Date`, `DateWithSeconds`; a `DateTime` written with `:G`, `:g`, `:d`, `:T`, `:t` or with the same format in `ToString` | `dateTime` with the `style` `column`, `columnSeconds`; `dateTime`, `dateTime` with `regionalMinutes`, `date`, `time`, `time` with `regionalMinutes`. Each keeps what it shows today: the helpers follow the date format setting, the standard formats the regional format (`FORMATTING.md` §7 has the table) | `time`, `modified` |
| `Formatters.TimeLeft`, `TimeSpanRange` | `timeLeft` | `left` |
| A `TimeSpan` | `duration` | `elapsed` |
| A percentage (`:P0`, `:P1`, or a number followed by `%`) | `percent` | `percent` |
| `KeyNames.Display(chord)` (`chord.ToDisplayString()` until L-B1), `GetGestureText(id)` | `key`, `command` (§3.8) | `key` |
| A hexadecimal or technical token (`0x…`, a hash, an errno, a format name) | `code` | by meaning |
| An enum value written with `ToString()` | a selector (§3.16) | |
| A drive letter, a device path, an extension, an option name supplied by code | `code` | by meaning |
| A device, volume, server or account name | `name` | `device`, `server`, … |
| A stored title or summary inserted into another text | `msg` (it is a `LocalizedText` after package L-B5) | `title`, `summary` |
| A typed confirmation word inserted into a sentence | `msg` (`UI_AND_PLATFORMS.md` §5.6) | `word` |
| A count that stands after a label and a colon, with no word that agrees with it ("Captured report rows: {count}") | `count`, and the message is not a plural message | `count` |

A unit or word that the English text writes after a value (" bytes", " KB", "/s", " s", " min") is part of the
value's type, not of the text: "Preview: {0} · {1} bytes · {2}" becomes "Preview: {name} · {size} · {kind}" with
`size` of style `exact`.

### 2.5 The note

The tool writes a first note for every message that `CATALOG_FORMAT.md` §4.1 requires one for:
"<Role phrase> in <window or page>" (from the area's row in §8.4), then one sentence per placeholder ("{name}: the
file or folder.") from the table of §2.4. For a `number` placeholder with a decimal style the sentence is
"{value}: a number with decimals; no plural form is chosen for it." (`FORMATTING.md` §2.4). For an adjective or
participle that stands alone ("Observed", "Interlaced", a state's name) the note names the noun it describes,
because other languages make the word agree with it. For an English word that names two of FileCat's concepts
the note says which one is meant; the known case is "select": the titles and descriptions of the twelve commands
of the Mark menu that say "select", "unselect" or "selection" get the sentence "Acts on the marked items."
(`GLOSSARY.md` §3, the entry `select-marked`), and a command that selects text or a row gets "Selects text." or
"Selects a row." The converter of the package reads each generated note and corrects it
where it is wrong or too thin; a note is never left empty. `TRANSLATION_GUIDE.md` §3 says what a good note holds.

Two kinds of note the converter always writes by hand, because the pilot's second pass failed only where they were missing [EX14]. The label of a button, a choice or a hint-row item that is one or two words long gets a note that says what choosing it does and, where it has one, names its opposite ("Keep: the pending edit stays in the archive session; the opposite of Discard"; "End: stops the running FileCat at once, as End task does; not the wizard's Finish"). And the note of a hint row says in full what each key does, so that a narrower step that drops a verb in English ("{enter} Recycle Bin" for "{enter} Move to Recycle Bin") keeps its meaning in a translation.

## 3. Rules by construction pattern

Each rule has an ID (C-nn), the pattern as the inventory finds it, the conversion, and an example from the
repository at the baseline.

### 3.1 C-01 A literal without placeholders (UI 16,369; exception 6,384)

The literal moves to the catalog; the code names the accessor.

```csharp
// before: src/FileCat.App/ViewModels/MainViewModel.Shortcuts.cs
status.Text = "Already this command's shortcut.";
// after
status.Text = ShortcutsMsg.AlreadyThisCommandsShortcut;
```

**C-01a: where a literal cannot become an accessor call.** An accessor is not a constant, and it must not be
called before the language is final.

| Today | After |
|---|---|
| `const string X = "…";` in a type (about 335 hold two or more words, for example `CabTexts.TrailingData`) | `static string X => AreaMsg.X;` (a property; every use keeps compiling) |
| A local `const string` | A local variable |
| A default parameter value (`confirmText = "OK"`, `cancelText = "Cancel"` in `OverlayDialogService`) | `string? confirmText = null`, and `confirmText ??= DialogsMsg.Ok;` as the first statement |
| A `static readonly` field or static collection that holds text | A property, or a method that builds the collection when it is asked |
| A text used in an attribute argument or a `switch` case label | It was not display text: the position is technical (P-01, P-04) |

Rule A-13 of §9.2 reports an accessor in a static initializer, a constant or a default value, so the rewriter's
output cannot regress.

### 3.2 C-02 An interpolated string or `string.Format` whose holes are values (UI 2,628; exception 360)

Each hole becomes a placeholder typed by §2.4. Format clauses disappear into the type.

```csharp
// before: src/FileCat.Core/Archives/Cab/CabTexts.cs
internal static string TooManyFiles(long count) =>
    FormattableString.Invariant($"A cabinet can hold at most 65,535 files. This change would make {count:N0}.");
// after: catalog  "A cabinet can hold at most {limit} files. This change would make {count}."
//        args     limit: count, count: count;   plural: none (neither count changes the wording)
internal static string TooManyFiles(long count) => CabMsg.TooManyFiles(limit: 65_535, count);
```

A number written as digits inside the English text becomes a placeholder when it is a count of four or more
digits or a size ("65,535", "1,024", "2 GiB", "2 GiB minus 32 KiB" as two sizes), so that each language groups
and names it in its own way. It stays literal in every other case: a small fixed number with its noun ("30
seconds", "3 attempts": the translator writes the form that number needs), part of a name or version ("RAR
1.5", "SHA-256", "Windows 10 version 1607", "Windows Server 2016"), a dimension ("60 x 18"), a value with a unit
symbol ("90 s"), or a unit named in a label ("Speed limit (MB/s):"). A translator writes a literal's digits
unchanged and the unit symbol of the language.

### 3.3 C-03 Pieces joined with `+`, `+=`, `StringBuilder` or `string.Concat` (UI 2,407 concatenations, 149 `+=`, 797 texts with an edge space)

The pieces are joined **in the catalog** into whole texts. Where a piece is conditional, each combination that can
occur is one message (C-04). Where the pieces are independent sentences, they become separate messages and the
code joins the finished sentences with the `Fmt.Sentences` helper (a space in most languages; no space in Chinese).

```csharp
// before: src/FileCat.App/Services/SettingsImport.cs:196
review.Note("Could not read " + fileName + ". Check the profile folder or select the file separately.");
// after: catalog  "Could not read {name}. Check the profile folder or select the file separately."
review.Note(SettingsImportMsg.CouldNotReadNameCheckProfile(fileName));
```

```csharp
// before: src/FileCat.App/ViewModels/MainViewModel.Shortcuts.cs:73-77  (a sentence, then an optional second sentence)
status.Text = now.Contains(chord) ? "Already this command's shortcut." : …;
if (otherContexts.Length > 0)
    status.Text += " It also runs " + string.Join(" and ", otherContexts) + "; those contextual bindings remain.";
// after: two messages; the list is a `msg` list value (C-07); the sentences are joined by Fmt.Sentences
// (both messages are deferred, because their text is passed on; the joiner takes and returns LocalizedText,
//  which converts to string at the assignment; otherContexts holds the contexts' names as LocalizedText)
LocalizedText first = now.Contains(chord) ? ShortcutsMsg.AlreadyThisCommandsShortcutText : …;
status.Text = otherContexts.Length == 0 ? first
    : Fmt.Sentences(first, ShortcutsMsg.ItAlsoRunsCommandsThoseContextualText(Fmt.List(otherContexts, ListKind.And)));
```

A piece that is only punctuation or spacing (": ", " · ", " — ", two spaces, "\n") between two finished texts is
not a message: the code uses the `Fmt` joiner that the meaning calls for (`Fmt.LabelValue(label, value)`,
`Fmt.Sentences`, `Fmt.Lines`, `Fmt.Parts` for " · ", `Fmt.Gap` for two spaces), each defined per language in
`FORMATTING.md` §8. Outside the role `hint` no message holds two consecutive spaces (894 UI texts hold them today,
most of them hint rows). A text that today starts with
such punctuation (", and other hidden characters", " (portable)") is rebuilt with its sentence.

A space at either end of a literal that is layout ("Type delete > ", "  ETA ", " (verifying)") leaves the text:
the message is the text without it ("Type {word} >"), and the code that places it adds the same spaces, so the
screen shows what it showed. On the desktop that is a literal `" "` joined to the string (a space holds no
letter, so rule A-04 allows it) or `Fmt.Gap`. At a terminal sink, where the text travels as `LocalizedText`
(rule A-14), nothing is joined to it: leading spaces become the column of `Put` (`x` plus their number), one
space between two texts becomes two `Put` calls at the columns that `TerminalText.Width` gives, two spaces
become `Fmt.Gap`, and trailing spaces are dropped, because the frame clears the rest of the row. A piece with a leading space that continues another text
(" (verifying)") is a case of the paragraph above and is rebuilt with its sentence.

### 3.4 C-04 A phrase or word chosen by a condition and inserted into a sentence (UI 597 conditional placeholders, 4,766 conditional arms, 1,647 switch arms, 425 inserted results of text-producing members)

The sentence is multiplied out: one whole text per value.

- If the choice is between two or three fixed phrases, the code keeps its condition and names one accessor per
  outcome.
- If the choice follows an enum, or a `bool` that the same member uses for several sentences, the message is a
  selector over that enum (for a `bool`, a new two-member enum named for what it means). Where only some members
  of a large enum can reach the sentence (the Copy and Move dialog switches on `JobKind`, and only `Copy` and
  `Move` occur), the placeholder's `members` lists those (`CATALOG_FORMAT.md` §5.2); no new enum is made.
- A text that differs by operating system (a command title, a description that names the system's own thing) is
  a selector over `HostSystem` (`Windows`, `MacOS`, `Linux`; new, `src/FileCat.Core/Localization/HostSystem.cs`,
  with `Loc.Host` returning the system the process runs on); a text that names the bin, also by a verb
  ("These items cannot be recycled."), is a selector over `BinKind` (`RecycleBin` on Windows, `MacTrash` on
  macOS, `Trash` on Linux and other Unix). The two trash members have the same English text and exist because
  other languages name the two bins differently (`CATALOG_FORMAT.md` §5.4).
- If a member returns a word or phrase that other sentences insert (980 such members; the tool lists every use), each
  inserting sentence becomes a selector over the value the member switched on, and the member is deleted once no use
  remains. A member that returns a whole sentence stays, returns `LocalizedText`, and is inserted as `msg`.
- **Limit.** A message has at most 24 variants in English (selector values times plural categories). A sentence that
  would exceed it is split at its clause boundary into a lead message and a detail message, each a whole sentence,
  joined with `Fmt.Sentences`. Where no boundary exists, the sentence is reworded as "<lead>: <detail>" under §6,
  rule E-03.

```csharp
// before: src/FileCat.App/ViewModels/MainViewModel.Operations.cs:837
Notify($"Removed {Formatters.Plural(n, "item", "items")} from {(set is { IsWorkingSet: true } w
    ? $"the working set \"{w.Title}\"" : "the result set")}. Nothing was deleted.");
// after: two plural messages
//   RemovedCountItemsFromWorkingSet  one "Removed {count} item from the working set “{name}”. Nothing was deleted."
//                                    other "Removed {count} items from the working set “{name}”. Nothing was deleted."
//   RemovedCountItemsFromResultSet   one "Removed {count} item from the result set. Nothing was deleted."  other "…items…"
Notify(set is { IsWorkingSet: true } w
    ? OperationsMsg.RemovedCountItemsFromWorkingSet(n, w.Title)
    : OperationsMsg.RemovedCountItemsFromResultSet(n));
```

```csharp
// before: src/FileCat.Core/Jobs/JobManager.cs:849, 908, 913, 919, 923
string What() => r.Sources.Count == 1 ? $"\"{r.Sources[0].Name}\"" : $"{r.Sources.Count:N0} items";
title = $"{(r.Kind == JobKind.Copy ? "Copy" : "Extract")} {What()} to {Dest()}";
title = $"Move {What()} to {RecycleText.Destination}";
// after: What() is gone. Each job kind has a message for one named item and a plural message for several;
//        the bin is a selector over BinKind.
//   CopyNameToDestination        "Copy “{name}” to {destination}"
//   CopyCountItemsToDestination  one "Copy {count} item to {destination}"  other "Copy {count} items to {destination}"
//   MoveNameToRecycleBin[recycleBin]  "Move “{name}” to the Recycle Bin"   MoveNameToRecycleBin[macTrash] and [trash]  "Move “{name}” to the Trash"
// For a local copy destination, pass the path with its native syntax.
var destination = PathValue.Local(rawDestination);
title = one ? JobTitlesMsg.CopyNameToDestinationText(name, destination)
            : JobTitlesMsg.CopyCountItemsToDestinationText(count, destination);
```

(`"Trash"` without "the" in today's non-Windows title becomes "the Trash" in the whole sentence: §6, rule E-04.)

### 3.5 C-05 English plural helpers (145 `Formatters.Plural` calls, 132 `Many` calls, 113 count ternaries in placeholders, 309 arms of count ternaries, nouns with `"s"` appended)

The sentence that holds the count becomes a plural message whose `count` placeholder is the number; the helper call
and the noun literals disappear. English keeps "1 item" and "5 items" exactly: `one` holds the singular wording and
`other` the plural wording, each with `{count}` where the number stood.

```csharp
// before: src/FileCat.Terminal/LocalTerminalSession.Delete.cs:256
frame.Put(listTop + 1, 0, $"Counted {Many(scan.Entries, "item")} inside so far; reading", tone: FrameTone.Muted);
// after: catalog  one "Counted {count} item inside so far; reading"   other "Counted {count} items inside so far; reading"
// (the file belongs to the area Operations, §8.4; a terminal sink takes the …Text form, rule A-14)
frame.Put(listTop + 1, 0, OperationsMsg.CountedCountItemsInsideSoFarText(scan.Entries), tone: FrameTone.Muted);
```

A count that stands alone with its noun as a list item or a cell ("5 items", "1 folder") is its own plural message
(`CountItems`, `CountFolders`), used as a `msg` value where a sentence lists several of them (C-07). The 60 or so
distinct nouns counted this way are listed by the tool's `inventory --plural-nouns` report; each becomes one message
in the area `Counts` of its component.

### 3.6 C-06 Two counts in one sentence

A message has one plural placeholder. For a sentence with two numbers:

- If only one of them changes the wording, the other is an `ordinal` or a `number` placeholder, or a `count` that is
  not the plural placeholder ("{passed} of {total} files": `total` selects).
- If both change the wording, the sentence is split into two sentences, one per count, each a plural message.
- A text that depends on a number without showing it (a pronoun or a verb that agrees: "This item cannot be
  recycled." against "These items …") is a selector over `OneOrMany`, not a plural message (`CATALOG_FORMAT.md`
  §5.4).
- A list of counted states without nouns ("{done} done, {skipped} skipped, {failed} failed") is one plural
  message per state (`CountDone`, `CountSkipped`, `CountFailed`: "{count} done"), joined with
  `Fmt.List(…, ListKind.Plain)`; the English result is unchanged.
- Where the source has one wording because the count is never 1 ("Checking {count} items for the Recycle Bin…",
  shown above 10,000 items), the message is still a plural message and its English `one` and `other` texts are
  equal; no new English singular is written.

```csharp
// before: src/FileCat.Core/Archives/Cab/CabTexts.cs, the member TestPassed  (CAB-T-01)
string subject = checkedFiles == 1 ? "Its" : "Their";
string files = total == 1 ? "file" : "files";
return FormattableString.Invariant($"“{archive}” had {checkedFiles:N0} of {total:N0} {files} pass. {subject} data decoded successfully and every required block had a matching checksum. Cabinet checksums detect accidental damage.");
// after: three messages
//   TestPassed (plural total)         one "“{name}” had {passed} of {total} file pass."  other "“{name}” had {passed} of {total} files pass."
//   TestPassed2 (selector over OneOrMany: the text depends on a number that it does not show)
//                                     one "Its data decoded successfully and every required block had a matching checksum."
//                                     many "Their data decoded successfully and every required block had a matching checksum."
//   TestPassed3                       "Cabinet checksums detect accidental damage."
// (the names follow rule 0 of §2.2 for a member whose text is split; all three carry the ref CAB-T-01)
return Fmt.Sentences(CabMsg.TestPassedText(archive, checkedFiles, total),
    CabMsg.TestPassed2Text(Count.OneOrMany(checkedFiles)), CabMsg.TestPassed3Text);   // LocalizedText converts to string
```

The English result is unchanged.

### 3.7 C-07 Lists (74 `string.Join` in UI placeholders, 5 in exceptions, and joins with ", " and " and ")

- A list of names or values inside a sentence is one `msg` placeholder filled by
  `Fmt.List(items, ListKind.And | Or | Plain)`, which uses the language's list pattern (`FORMATTING.md` §8.3) and
  isolates each item. The items are `LocalizedText`: `Fmt.ListOfNames(names, kind)` for file names, the `…Text`
  form of an accessor for a phrase, `LocalizedText.Of(MessageArg.…)` for any other value (`FORMATTING.md` §15).
- **Where a list of counted things may stand.** A counted phrase ("3 folders", a `Counts` message) or a list of
  them ("3 folders and 12 files") is a finished phrase in the nominative; a language with cases cannot bend it.
  It stands only where nothing has to agree with it: after a colon, in parentheses, as a list item or as a line
  of its own. A sentence that has it as its object or after a preposition is reworded by rule E-03: "Delete
  {summary} permanently?" becomes "Delete permanently: {summary}?". The rewriter lists every sentence that takes
  a `Counts` message or a list of them inside a clause; a sentence with a single counted noun needs no rewording,
  because it becomes a plural message itself ("Delete {count} items permanently?").
- A list with a cap ("…, and other hidden characters") passes the cap to `Fmt.List(items, kind, max, moreCount)`,
  which adds the plural message `Core.Lists.CountMore` ("{count} more") as the list's last item and joins it like
  any last item, so that each language's own "and" pattern applies (`FORMATTING.md` §8.3).
- Lines of a report or a dialog body are separate messages joined with `Fmt.Lines`; a bullet is added by
  `Fmt.Bullets`.

### 3.8 C-08 Key names inside a sentence (UI 1,529; exception 56)

The tool finds key tokens with the pattern of `KeyChord.TryParse`'s vocabulary (function keys, modifier chords,
`Enter`, `Esc`, `Tab`, `Space`, `Backspace`, `Del`, `Ins`, `Home`, `End`, `PgUp`, `PgDn`, arrow names, and a single
capital letter followed by a lower-case word in a terminal hint).

For each token, in this order:

1. **In `FileCat.Terminal`**, a token that the code writes from a variable (the text of a `TerminalKeyOverrides`
   or panel-action key, or a key that the code chooses between at run time) becomes a `key` placeholder without a
   `chord`: the call site passes the chord it already holds. A token that is a literal in the row becomes a `key`
   placeholder with that fixed chord.
2. A token that equals, in the `CommandContext` of the area (§8.4 gives each area's context), the **first** default
   gesture of exactly one command of `CommandRegistry.CreateDefault` becomes a `command` placeholder bound to that
   command's ID, and the tool writes the command's title into the note ("{view}: the key of the command View").
   The converter of the package reads each such note against its sentence: where the sentence speaks about a key
   of the window it describes and not about that command ("Enter goes to an item" in the description of the change
   journal window), the placeholder is changed to a `key` with the fixed chord. The receipt lists these changes.
3. Any other token becomes a `key` placeholder with the fixed chord. This includes a token that equals a command's
   second or later gesture ("Shift+Del deletes permanently": the first gesture of that command is Shift+F8), so that
   the English text keeps naming the key it names today.

The placeholder is named after the key (`f5`, `esc`, `ctrlJ`) or the command (`copy`). The English text is
unchanged, because the default key map and English key names give the same characters; the two exceptions (a key the
user has rebound now shows the real key; `Del` and `PgDn` style names follow `FORMATTING.md` §11) are rule E-05 of §6.

```csharp
// before: src/FileCat.Core/Commands/CommandRegistry.cs:550  (a command description; step 2 proposes file.open for
//         Enter, and the converter changes it to a key, because the sentence is about the journal window)
"Lists what the drive's change journal records, newest first: … Enter goes to an item, F3 shows the whole entry. Needs administrator rights (NTFS and ReFS)."
// after: catalog  "… {enter} goes to an item, {view} shows the whole entry. Needs administrator rights (NTFS and ReFS)."
//        args     enter: { "type": "key", "chord": "Enter" },  view: { "type": "command", "id": "file.view" }
```

### 3.9 C-09 Inspector labels, report rows and identifiers

- A label or value that is a word or sentence is a message (`inspectorLabel`, `inspectorValue`, `report`).
- A string that is an identifier defined outside FileCat stays a literal in code and is never a message: names from
  a file format or protocol specification (`PROGBITS`, `LC_SEGMENT`, `IO_REPARSE_TAG_MOUNT_POINT`, `MSZIP`, `LZX`,
  ELF machine and note names, Mach-O load-command names, PE directory names), attribute letters (`RHSACELPO`), hash
  and algorithm names, protocol names, well-known Windows account names as Windows spells them, MIME types and
  file-system names. The analyzer allows them in the positions of §9.3, rows P-14 to P-16.
- A label that mixes both keeps the identifier as a `code` placeholder when code supplies it: "Minimum SDK
  {level}". An identifier that is written in the English text itself stays literal text and is added to the
  do-not-translate list in the same commit (the list is `doNotTranslate` of `lang/glossary.json` from package
  L-A1 on, with the `kind` of `GLOSSARY.md` §1 that fits; the appendix `GLOSSARY.md` is the seed and is not
  edited again): "RGB with alpha", "yes (Adam7)", "{count} frames
  (APNG)", "embedded ICC profile “{name}”"; so do the names of command-line options and environment variables
  in console help ("--elevated", "TERM"). The rewriter lists, per package, every token of the converted English
  texts that is written in capitals (three or more letters or digits), mixes letters with digits, or starts with a
  period or two hyphens; the converter marks each as a name (a format, protocol, standard, architecture, option:
  do-not-translate) or as an English word written in capitals (translated), and the receipt holds the list.
- A report line that code builds from a label, a value and a sentence is split where its parts are independent:
  the label with its value is one message ("Metric: {metric}."), a following definition is its own message, and
  each column header of a table is its own message. All have the role `report`.
- Logic that finds a field by its label is replaced by a field key (§5, T-22, T-23, T-38).

### 3.10 C-10 Exceptions (6,938 messages) and exception text on screen (528 texts insert an exception's message)

1. `new X("sentence")` → `Fault.New<X>(AreaMsg.SentenceText(…))`. With an inner exception:
   `Fault.New<X>(…Text(…), inner)`. A constructor with other parameters: `Fault.Attach(new X(…, text.ToString(), …), text)`.
2. A helper that builds an exception from a message parameter (`RarData.Corrupt(what)`, `StrictZipCatalog.Invalid(message)`,
   150 or so such members) changes its parameter to `LocalizedText` and uses `Fault`.
3. A place that shows `exception.Message` inside its own sentence passes `ErrorText.ForPeople(exception)` as a `msg`
   placeholder; the `SafeName(exception.Message)` wrapper is removed (the formatter escapes foreign text).
4. A place that shows `exception.Message` alone shows `ErrorText.ForPeople(exception).ToString()`.
5. A message that is only a parameter name (`nameof(x)`) or an identifier stays a literal: it is the `paramName` of
   an argument exception, not a sentence.
6. `AppLog` calls log `Fault.English(exception)`; a log line's own template stays an English literal (position P-02).
7. An exception whose message is not a literal: `new X(other.Message, other)` (33 constructions re-wrap another
   exception's or a problem record's message) becomes `Fault.New<X>(ErrorText.ForPeople(other), other)`; a message
   that comes from a variable or a member (about 300 constructions) makes that member return `LocalizedText`
   (C-04), and the construction becomes `Fault.New<X>(text)`. Rule A-12 of §9.2 reports every construction that
   is left. One kind stays as it is: an exception whose whole message is the system's or another program's own
   (`Marshal.GetPInvokeErrorMessage`, `Win32Exception.Message`, what a started tool wrote to its error output)
   gets no attached text, because only then does `ErrorText.ForPeople` frame it as a foreign message (main plan
   §4.8). Its statement carries `// l10n: technical (the system's own message)`, or the name of the program.
8. An exception type that words its own message. A type whose constructor passes a literal or a built text to
   `base(…)` gets a constructor that takes a `LocalizedText`, calls `base(text.ToString())` and, in its body,
   `Fault.Attach(this, text)`; its other constructors build the `LocalizedText` and call that one. A type that
   overrides `Message` returns `LocalizedText.Of(this)?.ToString() ?? base.Message`.
9. **A caller that is not converted yet.** When a member's parameter becomes `LocalizedText` (items 2 and 7; a
   job's description; an issue's message) while a caller in a later package still passes a literal or a built
   string, the package that changes the member wraps the argument at that call site in
   `LocalizedText.Rendered(…)` and changes nothing else there. The caller's file is not in `converted` yet, so
   the literal inside stays a counted finding of that file and nothing fails. When the caller's own package
   runs, the rewriter treats a literal inside `LocalizedText.Rendered(…)` like any literal at a `LocalizedText`
   sink: it writes the `…Text` accessor and removes the wrapper. The Stage B close-out requires that no
   `LocalizedText.Rendered` is left whose argument is not the result of a member marked `[DisplayText]`.
10. **The system's error code.** Making a text leaves `Marshal.GetLastPInvokeError()` as it was (`KeptSystemError`), so a
   statement may word a failure before it reads the code.

```csharp
// before: src/FileCat.Core/Jobs/Executors.cs
return new PermissionExecutor(job, journal, job.PermissionOperation ??
    throw new InvalidOperationException("Permissions require live reviewed bindings."));
// after
    throw Fault.New<InvalidOperationException>(JobsMsg.PermissionsRequireLiveReviewedBindingsText));
```

### 3.11 C-11 Names in quotation marks (UI 325; exception 88)

The quotation marks stay in the text, around the placeholder, and each language uses its own (`FORMATTING.md` §8.1).
English uses “ and ” everywhere: the 238 UI texts and 81 exception messages that use `\"…\"` or `'…'` around a
placeholder change to typographic marks (§6, rule E-01). The value is a `name`, `path` or `text` placeholder; the
call site passes the raw value.

### 3.12 C-12 Sizes, rates, durations, dates, percentages

The value is passed raw; the text holds a typed placeholder; unit words leave the text (§2.4). Where today's text
states a unit that the type would not write (TUI's "KiB" style against the desktop's "KB"), the placeholder's `style`
keeps the surface's unit system: `{ "type": "size", "style": "binary" }` for the terminal's IEC units,
`"unit"` (the default) for the desktop's sentences, `"compact"` for cells (`FORMATTING.md` §4).

For a terminal evidence substitution in C-11 or C-12 apply the §4 terminal evidence rule. A path placeholder
takes `PathValue.Local(raw)` for local filesystem data and slash syntax for POSIX provider paths. See
`FORMATTING.md` §9.1 for archive members and the required component boundaries.

### 3.13 C-13 AXAML attribute texts (134)

`Text="…"`, `Content="…"`, `Header="…"`, `Watermark="…"`, `PlaceholderText="…"`, `ToolTip.Tip="…"`,
`AutomationProperties.Name="…"`, `AutomationProperties.HelpText="…"`, `Title="…"`, `Label="…"` and
`Description="…"` with a literal (the eleven attributes that the scanner of §9.5 counts) become
`{x:Static m:<Area>Msg.<Name>}` (the accessor's member is public in its internal class, which the XAML compiler needs [EX16]). A literal that is
only a glyph or punctuation (`⟳`, `✕`, `▾`, ` · `, `: `) stays. A text that code completes at run time
("Quick search: " followed by a bound value) becomes one message with a placeholder, set from code-behind.

### 3.14 C-14 Transformations of display text

| Transformation today | Sites | Replacement |
|---|---|---|
| Lower-casing a word to put it inside a sentence (`verb.ToLowerInvariant()`, `job.State.Describe().ToLowerInvariant()`, `label.ToLowerInvariant()`) | 19 | A selector message for the sentence (C-04). No text is case-changed after it left the catalog |
| Upper-casing a word for a heading (`RecycleText.BareDestination.ToUpperInvariant()`, an enum's name in capitals) | 6 in `FileCat.Terminal` | The heading is its own message, written in the case it shows; a language without case (Chinese, Hebrew) writes it plain |
| Removing the access-key underscore (`MainMenuModel.Plain`) | 1 member | `AccessKeys.Strip(text)` in `FileCat.Core.Localization`, which understands `__`, the parenthesized form "文件(_F)" (it removes the parentheses with the letter) and returns the plain text |
| Cutting a text to a width (`Cell`, `NameCell`, `Substring`, a range) | terminal layout | Unchanged for values. A message that must fit has `cells` or `max` in the catalog (V-09) and, for rows, `fit` steps; code never cuts a translated sentence in the middle without the cut mark |
| Padding with `PadRight` and `PadLeft` | 13 in `FileCat.Terminal` | `TerminalText.PadCell` and a new `TerminalText.PadCellStart`, which count cells |
| Replacing part of a finished text (`Replace("Esc Cancel", "Esc List")`, `DeviceAccess.cs:596`, `TerminalHost.cs:208-217`, `QuickViewPane.cs:418`) | 8 | Two messages, or a hint item changed before the row is built (§5, T-26, T-28, T-37, T-43) |
| Trimming a final period to continue a sentence (`TrimEnd('.')` at 17 sites, `ErrorText.WithoutFinalPeriod` at 3) | 20 | The detail is a `msg` or `text` placeholder after a colon or in its own sentence; nothing is trimmed |

### 3.15 C-15 Terminal hint rows and help tables

The independent baseline count found 267 `FitKeys(` occurrences under `src/`, including its declaration.
The earlier variant measurements of 633 and 636 count textual units under the planning probes' categories.
Use the part's regenerated inventory for the conversion receipt.

A `FitKeys(width, a, b, c)` call becomes one `fit` message with the same steps, in the same order (a `fit`
message has 2 to 12 steps, `CATALOG_FORMAT.md` §4.1; a call with more is a stop condition of its part). A call
with one variant becomes an ordinary message, and the call site passes a list of that one text:
`FitKeys(width, [XMsg.FooText])`. Inside each step,
every key token is a placeholder by C-08, and the gaps between hints stay as written (two or three spaces are part
of a hint row's text; V-08 allows them in the role `hint`).

```csharp
// before: src/FileCat.Terminal/LocalTerminalSession.ArchiveEdit.cs:852
"Enter Edit/Review Commit   F4 Editor   F5 Save copy   F8 Discard   Esc Keep edit",
// after: catalog, role hint, step 1
"{enter} Edit/Review Commit   {f4} Editor   {f5} Save copy   {f8} Discard   {esc} Keep edit"
```

`HelpTable(("Tab", "switch which panel you use"), …)` rows keep their shape: the key column is a `KeyChord` (or a
list of them) written by `KeyNames.Display`, the action column is a message.

### 3.16 C-16 An enum value written as a word (53 placeholders)

`kind.ToString()`, with or without lower-casing, inside a text becomes a selector message over that enum whose
variants are whole texts. An enum that is shown alone (a cell, a choice) gets a selector message `<Enum>Name` in the
area `Names` of its component. Accessors are internal, so the component that owns the enum also gets the one
public member through which other components read the name: the extension method `public static LocalizedText
DisplayName(this <Enum> value)` in a static class `<Enum>Text`, in the enum's file, which returns
`NamesMsg.<Enum>NameText(value)`. A front end writes `kind.DisplayName()`; rule A-15 keeps `NamesMsg` itself
inside its component. The package that converts the text writes the message and the method.

### 3.17 C-17 Tables of words (`switch` expressions and arrays that map values to labels; 1,573 collection elements)

Each label is a message. A `switch` expression that returns labels becomes a call of a selector accessor when all
arms are covered by one enum, and stays a `switch` over accessors otherwise. An array used as `ItemsSource` whose
strings are also compared or stored becomes an array of (token, accessor) pairs (§5, T-13, T-46).

### 3.18 C-18 Text outside C#

| Where | Conversion |
|---|---|
| C and C++ (`MessageBoxW`, `fprintf`, the broker's `append`) | The literal becomes a message of `FileCat.Native`; the code calls `fc_text(FC_MSG_…)` or `fc_format(FC_MSG_…, args…)` from the generated header (main plan §4.10). A sentence built from pieces (`AdministratorLauncher.cpp:113-114`, `consent.c`) is joined first by C-03 |
| Inno Setup `[Tasks]`, `[Run]`, `[Icons]`, `[Messages]`, `[Code]` | A message of `FileCat.Setup`; the script uses `{cm:Name}` or `CustomMessage('Name')` / `FmtMessage(CustomMessage('Name'), [args])` (`UI_AND_PLATFORMS.md` §7) |
| Desktop entry, AppStream metainfo, `Info.plist`, polkit policy, winget manifests | A message of `FileCat.System`; the packaging script writes the file from the tool's output (`UI_AND_PLATFORMS.md` §7 to §9) |
| Shell scripts an administrator runs by hand (the launch-guard setup), developer and CI scripts | Not converted (prompt §1). The application text that points to them is converted like any text |

## 4. Helpers that are replaced

Every helper below is deleted by the package that converts its last use, whichever package owns the helper's
file. A helper whose own file is converted before its last caller keeps its body until then and carries, on its
declaration, the marker `// l10n: pending (removed by <package>)` (§9.4): the analyzer skips the declaration and
counts the marker, and the Stage B close-out requires that no such marker is left. "Uses" is
the number of texts that insert the helper's result today.

| Helper (file) | Uses | Replaced by |
|---|---:|---|
| `Formatters.Plural(n, singular, plural)` (`src/FileCat.App/Services/Formatters.cs`) | 138 | Plural messages (C-05) |
| `LocalTerminalSession.Many(count, noun)`, `LocalTerminalSession.Plural` (`LocalTerminalSession.Display.cs`) | 125, 12 | Plural messages |
| `LocalTerminalSession.UiCount(value)` | 341 | A `count`, `ordinal` or `number` placeholder; outside a message, `Fmt.Count(value)` |
| The " → " joiners of `Formatters` and `TerminalText.Arrow` (a source and its destination, an old and a new value, a path through menus) | not counted by EX1 | `Fmt.Route(from, to)`, a joiner message (`FORMATTING.md` §8.2): the arrow is text of the catalog, because a right-to-left language writes it the other way |
| `OperationReport.Count`, `InterruptedRecoveryReport.Count`, `SettingsImportDialog.Count`, `CabInspector.Count`, `ArchiveNativeMoveSources.Count`, `DiskSpaceViewModel.Count`, `JobViewModel.Count`, `DiskSpaceWindow.IndexedSessionView.Count`, `WindowsFileRecords.Reader.Count`, `ElevationPlanBuilder.Count`, `FindFeedback.Plural`, `Markdown.Renderer.Counted`, `TabViewModel.DescribeNames`, `UnixFileRecords.Row(noun)` and `Time(noun)` | 26, 9, 9, 8, 7, 3, 3, 3, 4, 3, 2, 3, 2, 9, 3 | Plural messages; a count formatted alone uses `Fmt.Count` |
| `Formatters.Size`, `SizeWithUnit`, `ExactSize`, `SizeCell` (the size part), `SizeText.Compact`, `TerminalText.Bytes`, `DiskSpaceViewModel.Bytes`, `HiddenDataDecoder.Bytes`, `RecoveryItem.Bytes`, `CabTexts.Size`, `CompareWindow.Bytes`, `RecordText.Bytes`, `HexCompareView.Size`, `EntryData.Size` (text form) | 4, 46, 15, cells, cells, 39, 31, 15, 12, 7, 6, 5, 4, 3 | A `size` placeholder with the style of `FORMATTING.md` §4; a size shown alone (a column cell) uses `Fmt.Size(bytes, SizeStyle)`. The style of each helper: `Formatters.SizeWithUnit` and `CabTexts.Size`: `unit`; `Formatters.Size`, `SizeText.Compact`, `SizeCell`, `EntryData.Size`: `compact`; `Formatters.ExactSize`, `HexCompareView.Size`: `exact`; `TerminalText.Bytes`: `binary`. The other helpers of this row, and every private size helper that a package meets (`ChecksumManifest.Size`, `ContentSource.Size`, `VerificationService.Size` are three), write forms of their own: one that writes IEC units (KiB, MiB, GiB) takes `binary`, one that writes KB, MB or GB takes `unit`, one that writes bytes only takes `exact`. Where the style's output differs from the helper's (a decimal more or fewer), the text changes under rule E-13 and is listed. `SizeText.Compact` and `Formatters.Size` remain as thin calls of `Fmt.Size(bytes, SizeStyle.Compact)` for the list's hot path, with the caching of `FORMATTING.md` §4.4 |
| `Formatters.Rate`, `AverageDataRate` | 5 | `rate` placeholder; `Fmt.Rate` |
| `Formatters.TimeLeft`, `TimeSpanRange`, `Formatters.Duration`, `LocalTerminalSession.Duration` | 4, 3 | `timeLeft` and `duration` placeholders; `Fmt.TimeLeft`, `Fmt.Duration` |
| `Formatters.Date`, `DateWithSeconds`, `RecordText.Time` | 5, 17 | `date`, `time`, `dateTime` placeholders with the styles of `FORMATTING.md` §7 (`column`, `columnSeconds` for these helpers); `Fmt.DateAndTime`, `Fmt.Date`. `Formatters.Date(in EntryData, bool)` remains for the date columns and calls `Fmt` with the style it chose |
| `Formatters.SafeName(text)` and `CabTexts.ShortName` around a sentence value | 321, 10 | Use the `name`, `path` or `text` placeholder. |
| `TerminalText.Evidence`, `NameEvidence`, `PathEvidence` at sentence sinks | 169, 41, 160 | Use a `msg` placeholder carrying terminal evidence as defined below. Keep the helper and all flags of the original call. |
| `ErrorText.Describe(exception)` | 34 | Stays and returns `LocalizedText`: the selector message `Core.Jobs.ErrorAdvice` over `ErrorClass` with today's nineteen sentences, unchanged; its last arm returns `ErrorText.ForPeople(exception)` (`FORMATTING.md` §13) |
| `RemoteErrorText.Reason`, `TerminalText.Reason`, `ErrorText.WithoutFinalPeriod` | 8, 3, 3 | `ErrorText.ForPeople(exception)` as a `msg` value (main plan §4.8) |
| `RecycleText.Destination`, `BareDestination`, `FromDestination`, `TerminalText.TheBin`, `BinKey` | 15, 3, 13, 8 | Selector messages over `BinKind` (`RecycleBin`, `MacTrash`, `Trash`), a new enum in `FileCat.Core.Jobs`; `RecycleText.Kind` returns it (Windows, macOS, every other system). Between L-B3, which converts `Core/Jobs`, and the conversion of their last caller, `Destination`, `BareDestination` and `FromDestination` stay: each returns the `string` of a selector message of the area `Jobs` with today's wording (without the article of rule E-04, which a caller's sentence gets when it is converted) and is marked `[DisplayText]` and `pending` |
| `RecycleText.Explain(classification)` (clauses that continue a sentence) | | Whole sentences: a selector message per caller |
| `CommandContextNames.Display(context)` | | A selector message `Core.Names.CommandContextName`, and selector variants of the sentences that insert it |
| `JobStateExtensions.Describe(state)` | 5 | A selector message `Core.Names.JobStateName`; sentences that lower-case it become selectors (C-14) |
| `AnalysisNames.Display`, `MainViewModel.Describe`, the 40 or so other `Describe`, `KindText`, `KindName`, `Title`, `Label` members that return a word or phrase | 11, 10, … | C-04: per-sentence selectors; a member that returns a whole sentence returns `LocalizedText` |
| `InterruptedJobText.Bullets`, `ArchiveJobReviewText.Samples` | 10 | `Fmt.Bullets`, `Fmt.List` |
| `KeyChord.ToDisplayString()` (removed by L-B1) | 9 call sites | `KeyNames.Display(chord)` for people; `KeyChord.ToInvariantString()` for storage (§5.3) |
| `MainMenuModel.Plain(header)` | | `AccessKeys.Strip` |
| `DisplayNameEscaping.DescribeHiddenNameCharacters` (builds a sentence with a list and a count) | | A plural message with a `msg` list; the 12 character labels are messages |
| `TerminalText.FitHints`, `GluedSpaces`, the "Esc" test in `TerminalFrame.Put` | | Hint items (§5, T-32) |
| `CommandTranslations` (`src/FileCat.Core/Commands/CommandTranslations.cs`) | 1 caller | Replaced by `CommandLabelFile`: a person's own labels, no helper of FileCat's texts (D-L65) |

**Terminal evidence (L-B12).** In `FileCat.Terminal`, add typed `TerminalEvidence` factories `Name`, `Path`,
`MemberPath` and `OutsideText` alongside `TerminalText`. Match the signatures and flags of the corresponding
`NameEvidence`, `PathEvidence`, `MemberPathEvidence` and `Evidence` overloads, including explicit path style,
member delimiter, `twin` and `readable`. Each factory calls the existing producer once and returns the
`LocalizedText.OfTerminalEvidence(string)` value, with one atomic, already ordered segment. It is an ephemeral
`msg` for display. Storage and operations take the original raw value. In L-B12 to L-B14 substitute these
factories at converted sentence sites. The `TerminalFrame` guard continues to validate the final cell text.
A-09 permits only the new factories to construct this kind of value. The rest of the formatter still escapes
raw values once. Tests cover a normalization twin, a trailing space, a literal ellipsis and a backslash.

## 5. Logic that reads display text

Every row has a package in the table's last column. Most are L-B1's, which replaces the logic before the text it
reads is converted. After L-B1 the analyzer rule A-02 forbids the pattern.

**L-B1 changes logic, not text.** It adds the typed value beside the text and makes the logic use it; English
text is unchanged, and L-B1 creates no message except the area `Errors` (`FORMATTING.md` §13), which it writes by
hand. Where a row says that a text "becomes a selector message" or that a member returns a `LocalizedText`,
that half is done by the package that converts the file of the text (rules C-04 and C-16); until then the
member keeps returning its `string`. A row marked "display" in the last column has no logic half: the package
of the file does all of it.

**Names.** Where a row names no type or member, the name is fixed here by one rule, so that nobody chooses:
an enum that replaces display strings is named in the row or, where the row says only "an enum", `<Subject>Kind`
with the subject the row names; it has one member per distinct English text that the code assigns or compares
today, in the order of first use in the file, named with the text's words in PascalCase ("Not responding" is
`NotResponding`, "SD card" is `SdCard`); a text that today stands for "no value" (an empty string, "Unknown")
is the member `Unknown`, placed first. A `bool` is named `Is<What>` or `Has<What>` after the row's wording. A key
for a field is a `const string` in a nested class `Keys` of the type that holds the field, with the field's
English label in PascalCase as its name and its value. A new enum or record is declared in a file of its own, named after the type, in the folder and namespace of the file that produces its values, and is `internal` unless a consumer in another assembly reads it; a new field or property is added to the type that holds the text today.

**A reason on an exception.** An exception type that FileCat declares gets a property (T-18, T-19). Any other exception type carries the reason in `Exception.Data`, through two members that L-B1 adds to `Fault`: `void SetReason<T>(Exception error, T reason)` and `T Reason<T>(Exception error)`, `T` being an enum. The key is `"FileCat.Reason."` followed by the enum's name; `Reason` looks at the exception and then at its inner exceptions, and returns the enum's default value when none carries one (T-20).

**Sites** are file names with the baseline's line numbers (the commit of main plan §2.1); a row's file is in the
project its package part names, and a site is found by the quoted text, not by the line, because Stage B starts
after later merges.

**Input compared with a catalog name.** Two rows (T-21, T-57) and the typed confirmation words
(`UI_AND_PLATFORMS.md` §5.6) compare what a person typed with a word of the catalog. That comparison lives in
`FileCat.Core.Localization`, where rules A-02 and A-03 do not apply (§9.2): `CatalogNames.Matches(string typed,
LocalizedText name)` is true when the trimmed input equals the name's rendering or its `ToEnglish()`, without
regard to case (`OrdinalIgnoreCase` after NFC), and `TypedWords.Matches` is the stricter form of
`UI_AND_PLATFORMS.md` §5.6. No call site compares such input itself.

### 5.1 Typed replacements

| ID | What reads text today | Sites | Replacement | Package |
|---|---|---|---|---|
| T-01 | `DriveTag.DriveType` is a display string that code compares ("Not responding", "Unavailable", "Fixed", "Removable", "Network") | `Formatters.cs:185`; `MainViewModel.Lists.cs:226`; `IconProvider.cs:113`; `NativeIconSource.cs:175-177`; `FreedesktopIconSource.cs:58-60`; `MainViewModel.Recovery.cs:25, 155, 321` | New enum `DriveKind` on `DriveTag` (`Kind`), set where `DriveType` is set today; comparisons use it; the shown text is the selector message `Core.Names.DriveKindName`, which the package of the file makes; until then `DriveType` keeps returning its text | L-B1 |
| T-02 | A disk's `Bus` text compared ("SD card", "Storage Spaces", "Disk Image") | `MainViewModel.Recovery.cs:136`; `DeviceAccess.cs:943`; `UnixDevices.cs:847` | New enum `DiskBus` beside the text; the text becomes a selector message | L-B1 |
| T-03 | Disk usage measurement state compared as text ("Observed", "Unknown") | `DiskSpaceViewModel.Table.cs:37`; `DiskSpaceViewModel.cs:427`; `DiskSpaceWindow.IndexedTable.cs:162`; `DiskSpaceWindow.cs:1127` | The existing state value is passed instead of its text; the text is rendered at the cell | L-B1 |
| T-04 | A column found by its title "Measure" | `DiskSpaceWindow.IndexedTable.cs:115`; `DiskSpaceWindow.Toolbar.cs:59` | A column key (the field name the column already has) | L-B1 |
| T-05 | `_status.Text == "Loading captured entries…"` | `DiskSpaceWindow.Indexed.cs:835` | The text that the progress wrote is kept in the field `_progressStatus`; `DiskSpaceWindow.StatusAfterProgress(shown, progress)` clears the status only while it still shows that text. (A flag would have to be cleared at the about 80 places that write the status) | L-B1 |
| T-06 | Chart names "Treemap", "Sunburst", "Table" stored in saved views and compared | `DiskSpaceWindow.Indexed.cs:265`; `DiskSpaceWindow.cs:547`; `AnalysisSavedCatalog.cs:184` | They stay stored tokens (invariant). Shown text comes from the selector message `App.DiskUsage.ChartName` | display: L-B15 |
| T-07 | Edit-session messages matched by their English beginning | `MainViewModel.EditSessions.cs:924, 1053, 1054` | Lines 1053 and 1054: the producer returns a result kind (new enum `EditSaveProblem`) beside its text; the caller switches on the kind. Line 924 tests a job's description for the prefix `Commit "`: `JobRequest.IsEditSessionCommit` (new, `bool`, set where the request is made) replaces the test | L-B1 |
| T-08 | A row's text searched for "Review a new transfer" | `OperationCenterViewModel.cs:429` | `InterruptedJob.AdvisesNewTransfer` (new, `bool`), set where the journal reader appends the sentence about a new transfer to the stored problem; the row's view model reads it | L-B1 |
| T-09 | An About fact found by its label "Theme" | `AboutDialog.cs:65, 68` | A key on the fact (`AboutFactKey.Theme`) | L-B1 |
| T-10 | Transfer kind compared and lower-cased as text ("appearance and workspace") | `AppearanceTransferDialog.cs:78, 297` | An enum for the kind; sentences are selectors | L-B1 |
| T-11 | A validation message recognized by "Enter a positive" | `CompareWindow.cs:607` | The validator returns the field at fault beside its text: the enum `CompareInputField` (`Count`, `Offset`) | L-B1 |
| T-12 | Dialog rows recognized by their labels ("Existing items:", "Source → target name:", "All categories") | `OverlayDialogService.cs:690, 780, 1160` | The line model carries the enum `OverlayLineKind` (`Plain`, `ExistingItems`, `SourceToTargetName`); the "all" choice is a `null` category, not a text | L-B1 |
| T-13 | Panel-rule attribute and kind names are stored tokens, shown as themselves in a list and compared; two messages recognized by "icon color" and "name color" | `PanelRulesEditor.cs:91, 129-133, 293, 295`; `AppearanceCustomization.cs:174-175`; `PanelHighlightMatcher.cs:46-47, 65-70` | Tokens stay stored and compared. The list shows (token, message) pairs from `App.Names.PanelRuleAttribute`. The two messages get an issue kind | L-B1 (with T-51); the list: L-B11 |
| T-14 | Filter-definition errors recognized by "expected name", "defined twice" | `SavedFiltersEditor.cs:120` | The parser returns the field at fault beside its error: the enum `FilterDefinitionField` (`Name`, `Mask`) | L-B1 |
| T-15 | A plan summary compared with "nothing to do" | `SyncWindow.cs:285, 288, 289` | The plan exposes `IsEmpty` | L-B1 |
| T-16 | Verification findings recognized by their text ("a folder, not a file", "not there any more") | `VerificationResultsDialog.cs:352, 353, 440` | A kind on the finding (new enum `VerificationFindingKind`: `None` for any other text, `OutcomeOnly` for a text that only repeats the outcome, `FolderNotFile`, `NotThereAnyMore`) | L-B1 |
| T-17 | A draft's failure text searched for "permission denied" | `LocalCopyDraft.cs:328` | `ErrorText.Classify(exception) == ErrorClass.Access` | L-B1 |
| T-18 | An archive problem recognized by "existing password" | `ArchiveEditHost.cs:166`; `ArchiveMemberHost.cs:163` | `ArchiveWriteException.PasswordProblem` (new property; the enum `ArchivePasswordProblem` with `None` and `ExistingPasswordNeeded`), set where the message with those words is made | L-B1 |
| T-19 | A refusal recognized by "Archive writing needs" | `UnixArchiveJobBackend.cs:42` | `ArchiveWriteException.IsRequirementRefusal` (new property, `bool`), set where a message that begins with those words is made | L-B1 |
| T-20 | State-save failures recognized by text ("window layout", "needs a verified local state volume") | `AppServices.cs:689, 707`; `StateVolumeSaveRetryGate.cs:39` | The `what` argument becomes the enum `StateFileKind` (T-56); the exception carries the reason `StateSaveProblem.UnverifiedVolume` (a new enum beside `ErrorClass`, with the members `None` and `UnverifiedVolume`), set with `Fault.SetReason` and read with `Fault.Reason<StateSaveProblem>` (§5, "Names"), and the two sites test that value | L-B1 |
| T-21 | Location names typed by the user compared with English names ("This PC", "Recycle Bin", "Network") | `ComputerProvider.cs:48`; `RecycleBinProvider.cs:160`; `UnixNetworkProvider.cs:79`; `WindowsNetwork.cs:53` | `CatalogNames.Matches(typed, name)` (above): the English name and the UI language's name are accepted, without regard to case. Until the provider's file is converted the name is still a literal and the comparison is as today; the package that converts the file writes the call. Stored locations keep their scheme, never the name | L-B1 (the names stay literals); the call: the package of each file |
| T-22 | Inspector fields found by their English label or value | `CabInspector.cs:164, 173, 174`; `MachOInspector.cs:401`; `PeInspector.cs:328, 331, 690, 952` | Fields get a key (a constant per field) beside the label; lookups use the key | L-B1 |
| T-23 | Log fields recognized by "Created", "Modified" | `WindowsFileRecords.Log.cs:254, 255` | A field key | L-B1 |
| T-24 | "Unavailable" and "Unknown" used as values that code tests | `UnixFileRecords.Fiemap.cs:140`; `RecoveryProvider.cs:499, 510`; `MainViewModel.Lists.cs:226` | `null` for the state (the member's type becomes nullable); the word is rendered at the cell | L-B1 |
| T-25 | Trust words compared ("ultimately trusted", "fully trusted") | `Signatures.cs:458` | The parsed trust level as the enum `KeyTrust` (`Unknown`, then one member per trust word that the parser yields today) | L-B1 |
| T-26 | Parts of a finished message replaced to make another | `DeviceAccess.cs:596` | `ElevationBroker.Locate` takes the purpose it is asked for, the new enum `BrokerPurpose` (`AdministratorOperations`, `DirectDriveReading`), and words its reason for that purpose: two literals per reason in L-B1, one selector message over the enum when L-B7 converts the file | L-B1; the message: L-B7 |
| T-27 | An automation kind compared as text ("parent navigation") | `FileListAutomation.cs:420` | The enum `AutomationRowKind`, its members by the naming rule of §5 | L-B1 |
| T-28 | A suffix removed from a finished text (" · binary, shown as hex") | `QuickViewPane.cs:418` | The parts are kept separately and joined once | L-B1 |
| T-29 | A tooltip line recognized by "Tag 0x" | `RichTip.cs:94` | The tooltip's lines become `TipLine(string Text, TipLineKind Kind)` (new record in `FileCat.Core.Metadata`; the kinds are `Text`, `Code` and `Source`), and every producer of a tooltip hands over a list of lines: the line of the tag is `Code`, the line that names where a value was read is `Source` | L-B1 |
| T-30 | Avalonia's own exception text compared ("XOpenDisplay failed") | `Program.cs:109` | Stays: it is another program's literal, not FileCat's text. Marked `// l10n: technical (Avalonia's exception text)` | L-B9 (the marker and its test) |
| T-31 | Key chords saved in display form | `MainViewModel.Shortcuts.cs:80, 104, 106`; `KeyChord.ToString` | §5.3: line 80 shows the current chords and uses `KeyNames.Display`; lines 104 and 106 store bindings and use `ToInvariantString()` | L-B1 |
| T-32 | The terminal reads "Esc", two-space gaps, unit words and key names out of finished hint rows, and paints a word as a key when it matches a pattern of English key names | `TerminalFrame.Put` (`TerminalFrame.cs:68`); `TerminalText.FitHints`, `GluedSpaces`, `KeyNames`, `Units`, the key list of `WordWrap` (`TerminalText.cs:706-707`); `TerminalFrame.KeySpans` and `KeyPattern` (`TerminalFrameComposition.cs:277-315`) | A hint row is one text of the catalog whose keys are `key` placeholders. `HintRow.Split` cuts its rendered segments into `HintItem(KeyChord? Key, TextSegments Segments)` values (main plan §4.16.1), and the fitter keeps the required items of `UI_AND_PLATFORMS.md` §5.2: the last item that holds the Escape key's segment anywhere, and every item after it. Wrapping glues a number to its unit and a key to its label because the formatter marks them (a no-break space inside a formatted value; a hint item is never broken). The old string path (`FitHints`, `GluedSpaces`, the key pattern, the "Esc" test) stays for rows that are still strings and is removed by L-B14 with the last of them | L-B12 |
| T-33 | A status recognized by "Press Ctrl+Q" | `LocalTerminalSession.ArchiveRead.cs:241` | Nothing: no code sets such a status any more (the prompt stands on the key row while `QuitPending`), so the test was dead and is removed | L-B1 |
| T-34 | A group recognized by its name "Shared hard-linked files" | `LocalTerminalSession.DiskUsage.cs:652` | The row's family, which the shared analysis sets: `Family == "shared"` (`LocalTerminalSession.SharedMembers`) | L-B1 |
| T-35 | The status line compared with a sentence | `LocalTerminalSession.Display.cs:383` | The field `_statusIsDeviceReread` (`bool`), set right after that status and cleared by the setter of every status | L-B1 |
| T-36 | .NET's message recognized by "Access to the path" … "is denied." | `LocalTerminalSession.Display.cs:1238` | The listing's exception decides (`LocalTerminalSession.IsPlainDenial`): `ErrorText.Classify(exception) == ErrorClass.Access`, and the exception comes from the runtime itself. A refusal that FileCat words says more than "permission denied" (how to sign in, where a link leads) and keeps its text | L-B1 |
| T-37 | "Esc Cancel" replaced by "Esc List" in a finished row | `LocalTerminalSession.Display.cs:1611` | No text is changed after it is made. Each of the five rows that pass through `DetailsKeys` becomes a selector message over the new enum `ReviewKeys { Review, Details }` (`src/FileCat.Terminal/HintRow.cs`); the texts of `Details` have the label "List" at the Escape key where those of `Review` have "Cancel". `DetailsKeys` is deleted | L-B12 |
| T-38 | Inspector rows recognized by "Minimum SDK", "Target SDK", "Android 1–3" | `LocalTerminalSession.ViewerInspect.cs:268-270` | Field keys (as T-22) on `InspectionLine.Key`, for all seven labels that the console's ASCII replacements look for. Of an SDK level every "–" is replaced where the value starts with a digit: only the inspector's own range does | L-B1 |
| T-39 | A journal's stored summary compared with "Stopping" (the text of the state a canceled job was in) | `LocalTerminalSession.cs:3302, 3338` | The `end` record gains the token field `summaryState` (the name of the `JobState` that the summary describes, written only when the summary is the state's name). The two sites test `summaryState == nameof(JobState.Stopping)`; for a journal written before this change, which has no such field, they test the stored English summary as today (main plan §4.12.3) | L-B5 |
| T-40 | Theme role names used as dictionary keys and shown ("cursor bar", "search hit") | `PaintedTheme.cs:86-241` | The `TerminalRole` enum as key; names from a selector message | L-B1 |
| T-41 | The elevated helper recognizes a request by its title text | `ConsentDialog.cs:58` (`instruction == ElevationPlanCodec.FileSecurityChangeTitle`) | `AskFileSecurity` receives the step's verb, and its `change` is `verb == ElevatedVerb.ChangeFileSecurity` (today: the title equals `FileSecurityChangeTitle`); both branches keep what they do. The three fixed titles (`FileSecurityInspectTitle`, `FileSecurityChangeTitle`, `MetadataTitle`) stay English constants: they are tokens of a plan format that must be byte-identical (`ElevationPlanCodec.cs:45-49, 102`; `ElevationPlanCodec.FileSecurity.cs:29`). For these three plan kinds the helper shows its own catalog headline instead of `plan.Title` (main plan §4.11): it tells the kind by the verb of the plan's first step (`InspectFileSecurity`, `ChangeFileSecurity`, `EnumerateNtfsMetadata` [code: the three titles are set for exactly these verbs]) and shows `PrivilegedHost.Consent.FileSecurityInspectHeadline`, `FileSecurityChangeHeadline` or `MetadataHeadline`, whose English texts are the three titles | L-B7 |
| T-42 | An encoding guess compared with "plain ASCII" | `TerminalContentViewer.cs:105` | The guess's enum | L-B1 |
| T-43 | Host-specific wording made by replacing parts of finished hints | `TerminalHost.cs:208-217` | `TerminalHost.Advertise` no longer rewrites finished text. (1) Keys: where the frame writer lays out a key segment whose chord the host takes, it shows the key name of the chord's route (`TerminalHost.Route(KeyChord)`, from today's `Routes` table), or the message `Terminal.Terminal.TheCMenu` ("the C menu") when the chord has no route. (2) The texts that hold one of today's four replaced phrases ("Ctrl+Q twice", " (Ctrl+Q too, pressed twice)", " (F10 quits at once).", "; F10 quits at once."; found by searching the terminal's sources for them) become selector messages over the new enum `QuitRoutes { Both, F10Taken, CtrlQTaken, BothTaken }` (`TerminalHost.QuitRoutes`), each variant a whole sentence with the wording `Advertise` produces today. (3) Where an English text offers two keys for one action with "or" between them, the message has one `key` placeholder with `chords` (`CATALOG_FORMAT.md` §5.2), shown as an "or" list of the distinct names after routing; that replaces `Tidy`. `TakenChordsIn` works on segments | L-B12 |
| T-44 | A theme's display name accepted as its ID ("System (light or dark)") | `TerminalThemes.cs:67, 176` | The English display name stays accepted as an alias of the ID (it may be in users' files); the UI language's name is display only | display: L-B12 (the alias stays a literal; the statement that compares it carries `// l10n: stored-form (a theme ID's old alias)`) |
| T-45 | A journal's stored title compared with the job's title | `JournalRecovery.Claims.cs:43`; `JournalRecovery.Continuation.cs:105`; `JournalRecovery.CopyScope.cs:12` | The comparison stays: both sides are the stored form (`InterruptedJob.Title`, read from the same record, and the fallback `"Operation"`, which stays a literal of the stored form). Display uses `InterruptedJob.TitleText` (main plan §4.12.3); the comparison never sees a translated title | stays; L-B3, which converts the three files, writes `// l10n: stored-form (both sides are the record's stored title)` on each comparison; its test: L-B5 |
| T-46 | Settings tokens shown as themselves ("System", "Culture", "Compact", "Comfortable", "Native", "ReadBack", "Rows", "Columns") | `SettingsDialog.cs:99, 582, 583, 600`; `WorkspaceViewModel.cs:308, 345`; `SettingsImportDialog.cs:280`; `ThemeManager.cs:245, 249`; `AppearanceEditor.cs:298, 323, 330`; `OperationDialogs.cs:164`; the shell list (`SettingsDialog.cs:242, 605, 711`: `auto`, `cmd`, `powershell`, `pwsh`, `wt`, `posix`); the association intent (`AssociationsEditor.cs:172, 249`: `view`, `edit`, `open`) | Tokens stay stored and compared; every list that shows them shows (token, message) pairs. Date format patterns and program names (`pwsh`) are shown as themselves; `Culture`, `auto` and the intents get messages | display: the package of each file |
| T-47 | Enum names written as words | `MainViewModel.Operations.cs:359, 382`; `AnalysisComparisonQuery.cs:129`; `AnalysisIndexedComparison.QueryWork.cs:150`; `HiddenInventory.cs:55`; `SearchCriteria.cs:78`; `Executors.cs` (`Unsupported`) | C-16 | display: the package of each file |
| T-48 | A refusal and the token "declined" share one text field | `ElevatedJobExecutor.cs:59, 108-111`; `AdministratorFileRetryReview.cs:40, 70`; `DeviceAccess.cs:627`; written at `src/FileCat.PrivilegedHost/Program.cs:183` | `ElevationResult` gains `RefusalKind Kind` (`None`, `Declined`, `Refused`) and `RefusedText` (the stored form of §4.12.1 with its rendering). The sites test `Kind`; `ElevationMessages.Declined` is removed | L-B5 |
| T-49 | FileCat's own archive exceptions recognized by the word "password" | `src/FileCat.Archives/ArchiveFormats.cs:761` | FileCat's exceptions carry the typed reason of T-18. The text test stays only for the archive library's own exceptions and is marked `// l10n: technical (the library's exception text)` | L-B1 |
| T-50 | A problem recognized by "was not found" | `UnixFileRecords.MacVolumes.cs:89` | The producer returns a `bool notFound` beside its text | L-B1 |
| T-51 | A validation text parsed for the field it concerns ("glob", "extension", "attribute", "kind", "background") | `PanelRulesEditor.cs:287-297`, reading `AppearanceCustomizationPolicy.ValidRule` (`AppearanceCustomization.cs:172-182`) | `ValidRule` returns `(PanelRuleField Field, string Problem)`, with `PanelRuleField { None, Glob, Extension, Attribute, Kind, Background, IconColor, NameColor }`; `FieldFor` switches on the field. Replaces the two text tests of T-13 as well. `Problem` becomes a `LocalizedText` when the file is converted | L-B1 |
| T-52 | A settings page chosen by its tab header "Columns" | `SettingsDialog.cs:27, 264, 463`; `PanelView.axaml.cs:1233` | New enum `SettingsPage`; each tab carries it in `Tag`; `ColumnsPage` becomes `SettingsPage.Columns` | L-B1 |
| T-53 | Controls recognized by their shown text | `DiskSpaceWindow.cs:363` (a menu item's header); `OperationsView.axaml.cs:692, 703` (a button's content) | First site (the header of a tab, not of a menu item): the tab keeps its own name, `AnalysisTabItem.BaseName`. Second site: the buttons carry the style classes `reviewCleanup` and `reviewReport`, by which the view finds them, because `Tag` holds the row's item already | L-B1 |
| T-54 | An inspector section found by its title "EXIF" | `ImageInspector.cs:195` | A section key (as T-22); "EXIF" as a title stays, being an identifier | L-B1 |
| T-55 | Command categories are English words used for grouping, filtering and display ("File", "Mark", "Navigate", "Panels", "Tabs", "View", "Commands", "Application", "Find", "Disk usage") | `CommandRegistry.cs:317`; `OverlayDialogService.cs:1083, 1158-1160` | New enum `CommandCategory` on `CommandDefinition` (`Category`); the shown name is the selector message `Core.Names.CommandCategoryName`; the "all" choice is `null` (T-12) | L-B1 |
| T-56 | A state file's label ("settings", "history") inserted into sentences | `SharedStateFile.cs:42, 59, 66, 79, 83, 111, 113, 115, 118`; `AppServices.cs:689, 702` | New enum `StateFileKind` (`Settings`, `History`, `WindowLayout`, `WorkingSets`); each sentence is a selector over it (replaces the `what` text of T-20) | L-B1 |
| T-57 | Built-in file-list rules are known by their English names | `FileListExport.cs:11-17`; `FileListDialog.cs:21-23, 83` | Each built-in rule gets a token `Id` (`names`, `all`, `files`, `paths`) and a message for its name. A saved rule is hidden when its name equals a built-in's English name (the stored form of earlier versions); a new rule may take neither a built-in's English name nor its name in the UI language (`CatalogNames.Matches`) | L-B1 (the tokens); the names: L-B11 |
| T-58 | The action of a reviewed recovery is stored as a phrase | `RecoveryReviewStore.cs:10`; `MainViewModel.Interrupted.cs:61, 308, 460, 611`; `MainViewModel.ArchiveRecovery.cs:63, 81` | `RecoveryReviewRecord` gains `ActionKind` (enum `RecoveryReviewAction`, stored as its name). `Action` keeps the English phrase for earlier versions; display uses `ActionKind` when present (main plan §4.12.3). The nine members, with the phrase each replaces [code]: `StoppedCleanupEffectsRetained` ("Stopped cleanup; committed effects retained"), `StoppedBeforeChanges` ("Stopped before changes"), `ReviewedNewTransfer` ("Reviewed new transfer"), `ContinuedRecordedTransfer` ("Continued recorded transfer"), `CleanupAttemptedRecoveryOpen` ("Cleanup attempted; recovery remains open"), `ReviewedCleanup` ("Reviewed cleanup"), `MarkedReviewedNoChanges` ("Marked reviewed without file changes"), `ArchiveCleanupCompleted` ("Archive cleanup completed"), `ArchiveCleanupStoppedReviewOpen` ("Archive cleanup stopped; review remains open") | L-B5 |
| T-59 | A failure reason crosses from the picture worker as English text | `PictureWorker.cs:51, 59, 66, 87, 92, 96, 130-140`; `PictureDecoder.cs:174-182` | The worker's reply line is `<code>` or `<code>:<argument>`, in ASCII for the code, at most 512 bytes of UTF-8 in all, without a line break: `too-large:<whole MiB, invariant digits>`, `no-pdf-header`, `page-unavailable`, `page-size`, `rights`, `unsupported-kind`, `damaged`, `no-size`, `too-many-pixels:<width>x<height>`, `undecodable:<result>`, `decoder:<the decoder's own message, cut to fit>`, and `failed` for every line that is none of these. `PictureDecoder` words each code with a message of its own and shows the argument of `decoder` as a foreign detail (main plan §4.8, §4.11) | L-B9 |
| T-60 | Repeated notifications are merged when their rendered text is equal | `MainViewModel.cs:256` | Stays: both texts were rendered in this process, in one language. Marked `// l10n: same-process (merging equal notifications)` and counted by the ratchet as a marker | L-B10 (the marker and its test) |
| T-61 | A note is cut at its first ". " to show its first sentence on one row | `LocalTerminalSession.Display.cs:1677-1685` (`FitNote`) | `Fmt.FirstSentence(text)`, which ends the sentence at the UI language's sentence marks (`FORMATTING.md` §8.4); the "(D shows all)" suffix is a message with a `key` placeholder | L-B12 |
| T-62 | A phrase shown in the list of unsaved windows decides whether a save is running | `MainViewModel.Hex.cs:38` (`UnsavedSummary == "saving"`); `HexEditorWindow.cs:303` | `HexEditorWindow.IsSaving` (new, `bool`) decides; the phrase is a message. Without this, a translated FileCat would discard a hex editor while its save runs | L-B1 |
| T-63 | Job issues are grouped by equal message text, and the message is searched for the path | `JobModel.cs:321, 324` (`JobIssue.Summarize`) | Grouping uses `LocalizedText` equality (main plan §4.3). `JobIssue.MessageNamesPath` (new, `bool`) is computed where the issue is made, not passed by each of the 250 call sites: it is `message.NamesPath(path)`, a new internal member of `LocalizedText` that is true when an argument of the type `path` or `name`, also in a nested text, equals the issue's path or its last segment | L-B3 |
| T-64 | A shown label used as a flag | `WindowsFileRecords.Log.cs:70` (`parts.Contains("DACL entries")`) | A `bool` set where the part is added | L-B1 |
| T-65 | Two reason texts compared to drop a repeated line | `UnixFileRecords.Btrfs.cs:100` | The reasons are `LocalizedText` and are compared as such | L-B6 |

### 5.2 How the list was made, and what else to look for

The rows come from the EX1 report of string literals in comparison, pattern, indexer and string-operation positions
whose text reads as display text (741 candidates, read by hand), from the transformation report, and from a second
reading of the persistence and process-boundary code (`INVENTORY.md` §6 and §7). The scan sees a
literal; it does not see two variables that both hold display text being compared. Package L-B1 therefore also runs
`filecat-l10n inventory --text-flow`, which reports every comparison, `switch`, dictionary lookup and string
operation whose operand is the result of a text-producing member (the 980 members of §3.4) or a literal that
reads as display text, and resolves each finding by the pattern of the nearest row above. A finding that fits
no row is a stop condition of L-B1. The report leaves out a statement that carries a marker (T-30, T-45, T-60)
and a call of `CatalogNames` or `TypedWords`.

The same report is step 1 of every conversion part (main plan §7.3). A finding there is treated like a row:
the converter replaces the logic with a typed value by the pattern of the row it fits, names it by the rule
of §5.1, adds the three test methods of `TESTS.md` §4.5 to the class of that pattern, and lists the finding
with its row in the receipt under "typed replacements". It fits a row when the row's first column describes
the same operation on the same kind of text (a text compared, searched, cut, re-cased or used as a key); a
finding for which no row does that is the stop condition of the part.

**Proof.** Before the texts are messages, rule A-02 cannot see them, so the evidence of L-B1 is the text-flow
report before and after the package: afterwards it holds only the rows whose package is another one. The test
classes of `TESTS.md` §4.5 run in every later package; a row's method `Consumer_decides_by_the_value` proves
its point from the package on that converts the text the row was about.

### 5.2.1 What L-B1 built

The rows above say what replaces each comparison. A converting package finds the values under these names; where
the third column of a row and this table differ in detail, this table is the code.

| Rows | Where | What it is |
|---|---|---|
| T-01 | `DriveKind`, `DriveTag.Kind` (`FileCat.Core`) | `DriveTag.DriveType` keeps its text (`[DisplayText]`) until the provider's file is converted |
| T-02 | `DiskBus`, `DiskBuses` (`FileCat.Recovery`) | A bus that FileCat has no name for keeps the system's own word (`SystemBusName`) |
| T-03 to T-06 | `DiskSpaceViewModel.IsPlainlyObserved`, `.IsAmountUnknown`; `AnalysisTableColumn`; `DiskSpaceWindow.StatusAfterProgress`; `AnalysisSavedCatalog.DecodeEntry` | T-03's state is made of several properties, so two predicates replace the two words |
| T-07, T-08 | `EditSaveProblem` with `EditSaveRefusal`, read by `MainViewModel.SaysHowToSave`; `JobRequest.IsEditSessionCommit`; `EditUnsupportedKind`; `InterruptedJob.AdvisesNewTransfer` | The reason travels with the exception (`Fault.SetReason`) |
| T-09 to T-12, T-14 | `AboutFact`; `AppearanceTransferKind`; `CompareInputField`; `OverlayLine`, `OverlayLineKind`; `SavedFilterProblem`, `FilterDefinitionField` | A review's line converts from a text; only a line with a meaning names its kind |
| T-13, T-51 | `PanelRuleField`, returned by `AppearanceCustomizationPolicy.ValidRule` | An empty problem means a valid rule |
| T-16, T-25 | `VerificationFindingKind`; `KeyTrust`; `Verifier.Words` | The mark before a signature's words comes from its state and is no part of `SignatureResult.Short` |
| T-18, T-19, T-49 | `ArchivePasswordProblem`, `ArchiveWriteException.IsRequirementRefusal`, `.IsEfsRefusal` | |
| T-20, T-56 | `StateFileKind`, `StateSaveProblem` with `StateSaveRefusal` | |
| T-22, T-23, T-38, T-54 | `InspectionField.Key` with the names in `InspectionSection.Keys`; `InspectionSection.Key`; `InspectionLine.Key`; `NtfsLog.Keys` | |
| T-24, T-26, T-50, T-64 | `RecoveryVolume.FileSystem` (nullable) with `FileSystemText`; `BrokerPurpose`; `notFound` of `FatEntries.Describe`; `entriesDiffer` | |
| T-27 to T-29 | `AutomationRowKind`; `QuickViewPane._facts`; `TipLine` | `ProviderItem` stands for a row that its provider words itself |
| T-31 | `KeyNames.Display`, `.DisplayList`, `.TryParseDisplay`; `KeyChord.ToInvariantString` | §5.3 |
| T-34 to T-36, T-40, T-42 | `LocalTerminalSession.SharedMembers`, `._statusIsDeviceReread`, `.IsPlainDenial`; `PaintedTheme.Resolution` by `TerminalRole`; `EncodingGuess.Kind` | |
| T-52, T-53, T-57, T-62 | `SettingsPage` in the tab's `Tag`; `AnalysisTabItem.BaseName`; `FileListRule.Id`, `.BuiltInId`; `HexEditorWindow.IsSaving` | |
| T-55 | `CommandCategory` with ten members | |

Findings of the text-flow report that no row names, settled by the pattern of the nearest row: `HelpSection` (a
page of Help found by its heading; pattern of T-52), `WindowsAccessKind` (the terminal's names of basic rights;
T-02), `CabReadProblem`, `MemberLimitProblem`, `ArchiveFileProblem`, `LaunchSetupProblem` (an exception
recognized by its words; T-18), `TerminalHandoff.Resolve`'s `notFound` (T-50), `TerminalGlyphs.Chosen` (T-64),
`LocalTerminalSession.RecoveryInsideCounts` (T-28), `RemoteProtocols.ShortName` (T-04), the sign-in that
`MainViewModel.DeniedShare` offers (T-36). Two texts that this process made itself, in one language, and then
compares follow T-65: the converting package compares the two `LocalizedText`s.

### 5.3 Values that are both shown and stored

| Value | Stored form (invariant) | Shown form | Reading old data |
|---|---|---|---|
| Key bindings (`AppSettings.KeyBindings`, `terminal-keys.json`) | `KeyChord.ToInvariantString()`: `Ctrl+`, `Alt+`, `Shift+`, `Meta+` in that order, then the canonical key name (`PageDown`, `Delete`, `D1`, `Add`, `OemPeriod`) | `KeyNames.Display(chord)` in the UI language's key names (`FORMATTING.md` §11) | `KeyChord.TryParse` is unchanged and still accepts every alias (`PgDn`, `Del`, `Num+`, `Cmd`, `Win`, `Super`, `1`); a file written by any earlier version parses. `KeyChord.ToString()` returns the invariant form; `ToDisplayString()` is removed. The Settings text box for a binding accepts two forms: whatever `TryParse` accepts, and the key names it shows itself (`KeyNames.TryParseDisplay(string text, out KeyChord chord)`, new: the modifiers and key names of the UI language's table and of the English table, without regard to case). The shown names are tried first: `TryParse` takes any word for the name of a key, so it would never leave a translated name to the second attempt. It saves the invariant form of the parsed chord and shows `KeyNames.Display` of it |
| Settings tokens (T-46), chart names (T-06), panel-rule tokens (T-13) | The token, unchanged | A message per token | Nothing to migrate |
| Names FileCat proposes and the user then owns ("Default" workspace, "Details" column profile, a proposed working-set or bookmark name) | The name as rendered when it was proposed | The stored name | Nothing to migrate; a profile keeps its English names after a language change, as it keeps any name the user typed |
| Job titles, journal notes and summaries, stored reports | Main plan §4.12 | | |

## 6. English texts that change on purpose

Nothing else changes (decision D-L25). Each conversion package lists, in its merge request, every text that changed
under one of these rules, with the old and the new text; the tool writes that list (`rewrite --report`).

| Rule | Change | Reason | Extent at the baseline |
|---|---|---|---|
| E-01 | Straight quotation marks around a name (a placeholder) become “ and ”. Straight marks around literal words ("use "Remove from result set"") stay as they are in English; a translation writes its own language's marks in both cases (V-11 applies to translations) | One convention, the one `docs/design/cab/UI_TEXT.md` already requires; each language then uses its own marks | 238 UI texts, 81 exception messages |
| E-02 | Where joined fragments leave a doubled space, a missing space or doubled punctuation, the whole sentence is written correctly. A doubled space inside a sentence is such a defect ("…{summary}  (Ctrl+J shows details)" gets one space); the separators of a hint row are not | The defect only shows when the pieces are seen together | Listed by the tool when it joins (`rewrite` flags each case) |
| E-03 | A sentence that would need more than 24 variants, or that has a list of counted things inside a clause ("Delete 3 folders and 12 files permanently?"), is reworded as "<lead>: <detail>" ("Delete permanently: 3 folders and 12 files?") | The limit of `CATALOG_FORMAT.md` §5.4; a finished phrase cannot take a case ending (§3.7) | Listed by the rewriter; the Delete, Copy and Move confirmations that summarize folders and files are the known cases |
| E-04 | "Trash" inside a sentence becomes "the Trash" ("Move “a.txt” to the Trash"). A text that has "Trash" as its own literal keeps its wording ("Trash keeps items restorable.", the key label "Enter Trash") | `RecycleText.Destination` returns "the Recycle Bin" on Windows and "Trash" elsewhere; a whole sentence needs the article in both | Every text that inserts `Destination` or `FromDestination` on Linux and macOS (28 uses) |
| E-05 | A key written in prose ("Escape", "Page Up/Down", "Insert") is shown by its key name ("Esc", "PgUp", "PgDn", "Ins"); a sentence that names a command's key shows the key the user has bound | Keys are placeholders (C-08) | 10 UI texts spell a key out; every `command` placeholder changes only for users who rebound that key |
| E-06 | "(s)" plurals become real plurals, each form a correct sentence: "{n} folder(s) could not be read" becomes "1 folder could not be read" and "5 folders could not be read"; "{count} marked item(s) hidden from this panel are excluded. Clear quick search to include them." becomes "{count} marked item hidden from this panel is excluded. Clear quick search to include it." and "{count} marked items hidden from this panel are excluded. Clear quick search to include them." | A plural message has no "(s)" (V-17) | 4 UI texts: `MainViewModel.Commands.cs:1082`, `MainViewModel.Interrupted.cs:474`, `MainViewModel.Operations.cs:182`, `Ntfs.cs:177` |
| E-07 | Three periods used as an ellipsis become "…" | One character for the cut mark and the "more follows" mark; an ASCII terminal still shows three periods (`UI_AND_PLATFORMS.md` §5.5) | 6 terminal texts (`LocalTerminalSession.Actions.cs:271`, `.DiskUsage.cs:920`, `.Display.cs:1216, 1410`, `.RecoveryDevice.cs:577`) and the installer's "Closing FileCat..." (`eng/installer/FileCat.iss` line 171); the rewriter applies the rule to every text that ends in three periods |
| E-08 | An enum member's name shown as text becomes words: "PartiallyApplied" becomes "Partially applied", "ReadBack" becomes "Read back". The rule: the name is cut before each capital that follows a lower-case letter or a digit, and before the last capital of a run of capitals that a lower-case letter follows (`NTFSVolume` is "NTFS", "Volume"); the first word keeps its capital, a word that is all capitals or holds a digit stays as written, every other word is put in lower case; the words are joined with spaces. Where those words would say something false or unclear, the converter writes the text by hand and the receipt lists it beside the derived one | C-16; an identifier is not a text | The 53 placeholders of C-16 and the report lines that print `Severity`, `Outcome`, `Phase`, `Freshness` and `Completeness` |
| E-09 | Numbers follow the regional format where they were invariant: the terminal's counts and sizes, the CAB texts, the operation and recovery reports shown on screen | Decision D-L10 | No change for a regional format that groups with a comma and uses a period as the decimal mark |
| E-10 | The fixed text for a missing English catalog (main plan §4.4) | New | 1 text |
| E-12 | A message that the operating system, .NET or a library wrote is framed where FileCat shows it: FileCat's sentence for the kind of error, then `System message: “…”`, then the code ("Access was denied. System message: “Access to the path is denied.” (Windows error 5)."). Today such a message stands alone or directly after FileCat's sentence | Decision D-L33: a foreign text may be in another language than the UI, in English too (an English FileCat on a Windows without English resources) | The 528 texts that insert an exception's message and the places that show one alone, in the cases where the exception is not FileCat's own; the last arm of `ErrorText.Describe`. The 42 texts are in `FORMATTING.md` §13 |
| E-11 | A menu item's shortcut is written with FileCat's key names ("Alt+Enter", "Ctrl+Left") instead of Avalonia's ("Alt+Return", "Ctrl+Left Arrow") | One set of key names in menus, tooltips, help and messages, and one table per language (`UI_AND_PLATFORMS.md` §3.3) | Every menu item with a shortcut whose key Avalonia names differently: Enter, the arrow keys, Page Up and Page Down, Delete, Insert, Escape, Backspace |
| E-13 | A size that a private helper wrote in its own form is written in the style of the formatting engine that §4 assigns to the helper (`binary`, `unit` or `exact`) | One formatting engine (decision D-L10); a helper that prints whole mebibytes or one more decimal has no style of its own | The uses of `DiskSpaceViewModel.Bytes`, `HiddenDataDecoder.Bytes`, `RecoveryItem.Bytes`, `CompareWindow.Bytes`, `RecordText.Bytes` and of the private size helpers each package meets, where the helper's output differs from the style's; none for a helper whose output equals a style |
| E-15 | Inside a sentence, a name longer than 80 displayed units, a path longer than 160 or a foreign text longer than 256 is shortened with "…" (`FORMATTING.md` §9.1), where today it stands whole. A value that stands alone (a cell, a path line, a report's row) is written whole, as today | A sentence keeps its layout whatever the value, by one rule for every language | Texts with values of that length only. The tests of the baseline were not searched for one [unverified]; a package that meets one lists it in its receipt |
| E-16 | In the desktop application, a value that holds a right-to-left character is wrapped in directional isolates inside a sentence, from package L-C7 on (main plan §4.5). The characters are invisible, and text that leaves the screen has them removed | A file name in Hebrew or Arabic no longer reorders the English sentence around it | Texts with such a value. The tests that assert one are found by the whole-solution run of L-C7 and listed in its receipt |
| E-17 | Six texts that the pilot's drafters could not carry over as written say what they mean [EX14]: "{enter} Edit/Review Commit" becomes "{enter} Edit or review the write"; "Replace if newer" becomes "Replace if the incoming item is newer"; "Type Filter" in the terminal's row becomes "Typing filters"; the sentence about a remote file names its two choices between quotation marks; the sentence that quotes "Remove from result set" quotes the command as it reads today, "Remove from set" [code]; and "These items cannot be recycled" becomes a selector over the kind of bin, like its neighbour ("This item cannot go to the Recycle Bin.") | A text that eleven careful drafters read in several ways is read in several ways by users too, and a sentence that quotes a label must quote the label | Six texts |
| E-14 | "e.g." becomes "for example" | Rule V-17 rejects the abbreviation, and a translator meets it without knowing whether it may stay | 7 UI texts at the baseline (`MainViewModel.Commands.cs`, `MainViewModel.Registry.cs`, `DiskSpaceWindow.Comparison.cs`, `OperationDialogs.cs` are four of the files) [tool: a search of the EX1 inventory; it found no "i.e.", no "etc.", no "and/or" and no tab in a UI or exception text] |

Not changed, although a style guide would: straight apostrophes (1,023 texts use `'`, 19 use `’`), the spaced
hyphen used as a dash in terminal texts, sentence fragments that are labels by design, capitalization. They stay as
written, and translations follow their own language's typography.

Tests change with these rules only where a test asserts the old text. `rewrite --report` lists the tests that hold
the old text of a changed message (it searches the test projects for the old literal), and the package updates them.

## 7. Style of new English text

For every message written or changed after the conversion (decision D-L24); the validator's rule V-17 enforces the
mechanical parts.

1. One message is a whole sentence, question, phrase or label. It is never continued by another message, and it
   never starts or ends with a space or with punctuation that belongs to a neighbor.
2. One term per concept, the term of `GLOSSARY.md`. "Folder", never "directory", in text for people; "delete
   permanently", never "erase" or "remove" for the same act.
3. No word is inserted into a sentence from a variable. What varies is a typed placeholder (a name, a number, a
   size) or a variant (plural, selector).
4. Counts use a plural message. No "(s)", no "item/items", no "1 or more".
5. Names are in “ ” and are placeholders of type `name`, `path` or `text`.
6. Keys are placeholders (`key`, `command`), never typed out.
7. A sentence ends with its punctuation. A title, label, button, column or choice has none. A text that opens a
   dialog ends with "…" without a space before it.
8. No "and/or", no "e.g.", "i.e." or "etc." (write "for example", "that is", or the list), no idiom, no joke, no
   abbreviation that the glossary does not hold.
9. The subject is named: "FileCat could not read the folder", not "Could not be read". A sentence does not depend on
   the one before it for its subject, because translators see one message at a time.
10. A safety-critical text says what will happen, to what, and whether it can be undone, in that order, and is
    marked `safety`.
11. Every message has a note where `CATALOG_FORMAT.md` §4.1 requires one, and a `max` or `cells` limit where the
    layout has a fixed size.

## 8. The tool

### 8.1 Project and invocation

- Project: `eng/localization/tool/FileCat.Localization.Tool.csproj`, a `net10.0` console program with the assembly
  name `filecat-l10n`. It references **no product project** (`FileCat.Core` needs the tool to build, main plan
  §4.14): it compiles the files it shares with the runtime from Core's sources (`Compile Include … Link`; main
  plan §4.14 has the list). It references the C# compiler assemblies of the pinned SDK by path
  (`$(RoslynTargetsPath)\bincore\Microsoft.CodeAnalysis.dll` and `Microsoft.CodeAnalysis.CSharp.dll`, `Private`
  `false`) and loads them at run time with an `AssemblyLoadContext` resolver. Only the verbs that read
  product source use them (`check`, `inventory`, `rewrite`, `rename`); their code is in classes of its own, so
  that every other verb (`compile`, `generate`, `validate`, `sync`, `pseudo`, `native`, `setup`, `system`,
  `payload`, `stats` and the rest) never causes those assemblies to load and works under any .NET 10 SDK (main
  plan §4.14).
- **Where the running tool finds the compiler.** The folder of the `dotnet` host that runs it
  (`Path.GetDirectoryName(Environment.ProcessPath)` when that file is `dotnet` or `dotnet.exe`, else the value of
  `DOTNET_ROOT`), then `sdk/<version>/Roslyn/bincore/`, where `<version>` is what `dotnet --version` prints when
  it is run in the repository root: the SDK that `global.json` selects, which is the pinned one. A folder that
  does not exist ends the verb with exit code 3 and the line `L10N-SDK: <the path that was tried>`. Its one package reference, from package L-A8 on, is `Wcwidth` at the centrally pinned version (main plan
  §4.14); it has a
  `packages.lock.json` like every project.
- It is listed in `FileCat.slnx` under the folder `eng`. `Directory.Build.targets` does not apply the
  self-contained runtime raise to it (it is never published).
- People and CI run it as `dotnet run --project eng/localization/tool -c Release -- <verb> <options>`. The build runs
  the built assembly (main plan §4.14).
- Exit codes: 0 success; 1 a check failed; 2 wrong usage; 3 an internal error.
- **A finding is one line** on standard output: `<file>(<line>,<column>): <level> <rule>: <message>`, with the
  path relative to the repository root and written with `/`, the level `error`, `warning` or `note`, and the
  rule's ID (`V-04`, `A-02`, `L10N-GEN`). This is MSBuild's canonical form, so the lines that `compile` prints
  inside a build (errors only) become the build's own errors. A verb that prints findings ends with one summary
  line, `<n> errors, <n> warnings, <n> notes`.
- `--version` prints `filecat-l10n 1` (the number is the format version that the PO header also carries), a
  space, and the runtime's description (`RuntimeInformation.FrameworkDescription`).
- Every verb takes `--root <repository root>` (default: the nearest parent folder that holds `FileCat.slnx`).
- Output is deterministic: files are written with LF, UTF-8 without BOM, entries in ordinal order, and a verb that
  changes nothing writes nothing.

### 8.2 Verbs

| Verb | Reads | Writes | Use |
|---|---|---|---|
| `inventory` | Product source, AXAML, native sources, installer scripts, packaging metadata; `--package <part>` narrows it to a part, `--files <globs>` to the files given; `--areas` computes the area splits of §8.4 into `parts.json` | Reports under `artifacts/l10n/inventory/` (`--summary`, `--units`, `--text-flow`, `--plural-nouns`, `--keys`, `--tests`, `--sinks`; §8.6 names each file and its columns). L-C4 adds `--dialogs` and `dialog-sources.tsv` as specified in [DIALOG_COVERAGE.md §6](DIALOG_COVERAGE.md#6-coverage-gate-and-receipts). | The EX1 scan, reproducible; planning a package; L-C4 dialog coverage reconciliation |
| `rewrite` | The files given with `--files`, `--package <ID>` (the globs of §8.4) or `--changed` (files that differ from the merge base with `main`) | Source catalogs, the rewritten source files, `--report <file>` | Conversion (§8.3) |
| `generate` | Source catalogs | `<Area>.g.cs` (checked in); with `--check` nothing, and exit code 1 if a file would change | After any catalog change; CI |
| `sync` | Source catalogs, `lang/languages.json` | `lang/<language>/<Component>/<Area>.po`; `--check`; `--drop-obsolete` removes the obsolete entries (`CATALOG_FORMAT.md` §6.2) | After any catalog change; CI |
| `validate` | Every source catalog (`src/*/Messages/*.messages.json`, `eng/localization/messages/*/*.messages.json`), `lang/languages.json`, `lang/keynames.json`, `lang/glossary.json`, every `lang/<language>/<Component>/*.po` and `lang/<language>/REVIEW.tsv`, and the pinned CLDR file. `--component <name>` and `--language <id>` (each may be repeated) narrow the catalogs and the languages; `--source-only` skips the translation files; `--release` makes the rules of the level `release` errors. `--promotion` applies those rules with zero review drift under V-15 and is the L-D4 command; `--reviewed-only` prints only the findings in Reviewed entries, with their count; `--width-exceptions <file>` writes the entries that carry a width exception (the entry, its width and the reason, separated by tabs). It does not read `docs.json` or `ratchet.json`, which their own verbs check, and of `parts.json` only `extraComponents` and the two English-only lists (§8.6) | Findings of every rule and level (`CATALOG_FORMAT.md` §8) | CI; a developer's machine. The build itself runs the rules of level error inside `compile` |
| `compile` | One component's source catalogs, accessor files and translation files (`--component`, `--out <folder>`, `--messages <folder>`, `--area <name>`, `--catalog-class <name>`, `--test-languages`, `--english-only`) | `<language>.fcat` per built language and `MessageIndex.g.cs` into the intermediate folder; for `FileCat.Core` also `FileCat.Languages.bin`. Fails when a checked-in accessor file is stale | Every build |
| `pseudo` | Source catalogs (`--out <folder>`, `--language <id>`) | The texts that `compile` generates for a pseudo-language, as PO files in that folder | A person who wants to read them; no build and no job runs it (`CATALOG_FORMAT.md` §11) |
| `check` | Product source, through each project's `obj/…/l10n/csc.rsp` (main plan §4.14) | Findings; `--counts <file>` | The analyzer (§9) |
| `ratchet` | `check`'s counts, `eng/localization/ratchet.json` | With `--update`, the lowered record | CI (§10) |
| `rename` | `--from <ID> --to <ID>` (a message or an area) | Source catalog, translation files, review ledgers, call sites | Renaming |
| `docs` | Source catalogs, the documents listed in `eng/localization/docs.json` | The marked tables in those documents; `--check` | The CAB text tables (main plan §4.14; §8.6 has the file's schema) |
| `review record`, `review carry` | Translation files, ledgers; the options of `CATALOG_FORMAT.md` §6.4 and §6.5 | `lang/<language>/REVIEW.tsv` | Review |
| `stats` | Translation files, ledgers, sample files | A table per language: messages and words by state and by review tier, with one line for the `safety` messages; `--sample <n> --seed <text> --tier B\|C` draws a review sample of one tier; `--sample-mixed <n> --seed <text>` draws the sample for the direction checks; `--samples` prints the verdicts of the sample files; `--consistency` lists equal English texts with different translations and terms translated in more than one way; `--notes` lists the draft and review notes; `--release-table` prints the release notes' language table (§8.6 has each output) | Ship criteria, release notes, review |
| `secondpass export`, `secondpass record` | The `safety` messages of a language's translation files | Numbered items without IDs for the second agent, with a key file; the lines of `lang/<language>/SECOND_PASS.tsv` for the items that passed (`TRANSLATION_GUIDE.md` §7.5) | The second pass |
| `name <text>` | An English text; `--area <component>.<Area>` to see collisions | Prints the message name that §2.2 gives the text | Naming a message that is written by hand (package L-B16, later new texts) |
| `language add <id>` | The CLDR plural rules, the registration list | Prints a first registration entry for a new language (`CATALOG_FORMAT.md` §7.1) | `TRANSLATION_GUIDE.md` §10 |
| `draft export`, `draft import` | Source catalogs, the glossary, a language | Batches for the drafting workflow; drafted entries with their `# Machine draft` comment | `TRANSLATION_GUIDE.md` §7 |
| `payload <published folder>` | The assemblies of that folder; `eng/localization/parts.json` for the list of assemblies that are English only by design; `--baseline <folder>`; `--english-only` for the rollback build | Sizes per language and in total, and with `--baseline` the difference and the line `installed: +<n> MB (budget 30 MB): pass` or `fail`. Findings (exit code 1): a test language in the registry; a missing catalog of an enabled language in an assembly that is built with localized catalogs; an assembly that carries the marker resource `FileCat.Catalog.EnglishOnly` without being on the list, or that is on the list without it (with `--english-only` every assembly must carry it); with `--baseline`, a size over the budget of main plan §4.13 | Publishing |
| `native` | `FileCat.Native`, the registration list | `filecat_text.h` for one program (`--program`, `--out`); the header holds the enabled languages whose `FileCat.Native` component is valid, with `--test-languages` also the three pseudo-languages, with `--english-only` English alone | Building a native program (main plan §4.10) |
| `setup` | `FileCat.Setup`, the registration list (`--product desktop\|terminal`, `--out <folder>`) | `Languages.iss`, `Messages.<name>.isl` and, for the desktop, `DesktopMessages.iss` in the output folder | The publishing script, in its payload phase (`UI_AND_PLATFORMS.md` §7.6) |
| `system` | `FileCat.System`, the registration list, and for the metainfo file and the polkit policy the checked-in English file as the template (`--kind desktop-entry\|appstream\|polkit\|infoplist\|winget`, `--out <folder>`) | Desktop-entry lines, the AppStream metainfo, `InfoPlist.strings`, the polkit policy, winget fragments (`winget.<locale>.yaml`, which `New-FileCatManifest.ps1` turns into manifests; `UI_AND_PLATFORMS.md` §7.5), in the output folder | The packaging scripts (`UI_AND_PLATFORMS.md` §7 to §9; main plan §4.14) |

**As built by package L-A7.** These points complete the table:

- `--files` takes several globs after one option. `--all` of `check` prints the findings of files that are not
  enforced, as notes; `--markers` lists the markers.
- `rewrite` takes `--dry-run`, which writes the report and nothing else, and has two more forms:
  `rewrite --accept <report> <number or range>… [--base <commit>]` and
  `rewrite --record (--package <part> | <glob>…) [--base <commit>]`. `--base` names the version that the
  conversion began with, when it is not the merge base with `main`.
- The merge base with `main` is the newest one among the `main` branches of all remotes, because one remote may
  be a mirror that is behind.
- `ratchet --merge <ratchet.json of the other branch>` writes the union of two records (§10).
- `rename` stays within one component. It changes the source catalog (the entry keeps its place; a message that
  moves to another area is appended there), IDs named in notes and in other catalogs, the accessor files,
  `parts.json` for an area, the accepted conversions, the product's code and its documentation comments by what
  the compiler binds, AXAML files and the C# files under `tests/`, `tools/` and `eng/` by name. Where two
  components have an accessor of that name, the second group is not changed and a warning names each file. It
  refuses a name that is taken and the areas `Units` and `Lists` of `FileCat.Core`, whose messages the code
  knows by name. The next build judges the result.
- A verb that writes code compiles with the null analysis on, and the compiler judges every converted statement
  before it is written. `check` and `inventory` leave the null analysis out: no rule needs it, and it takes time.

**As built by package L-A8.** A verb that reads translation files or ledgers reads all of them before it writes one,
and writes nothing after an error. An option with an unknown language, component, area, tier, state or ID is wrong
usage (exit code 2), and so is an export folder that holds an earlier export.

- `docs`: the document's prefix is what its IDs begin with up to the first hyphen. In a table with `"form": "one"`
  a row whose bare ID has no message takes the plural message of the column. In a table with several text columns
  a column without a message is a note and its cell stays; a row without any message is an error. A line break is
  written `<br>`. A marker without an entry in `docs.json` is an error, and so are an entry without its marker, a
  marker that stands twice and one without its other half.
- `draft export`: a quoted message stands in the batch of the one that quotes it, directly before it. An area that
  fits into one batch, but not into the rest of the current one, begins a new one. `terms` also have
  `vendorForms` and `shortForms`, `pos` and the systems of a platform's own term; an entry of a width step has
  `step`; `quotes` gives the ID, the English and the present translation of a quoted text.
- `draft import`: a file that belongs to another export, language or batch stops all of them. An entry without a
  translation, with a wrong shape or with an error of §8 of `CATALOG_FORMAT.md` is refused by itself, and the
  others are written (exit code 1). An entry that was reviewed or changed since the export is passed over with a
  warning. The comments of the drafting workflow replace older ones; a person's comments stay. New terms are
  collected in `artifacts/l10n/draft/<language>/new-terms.json`.
- `language add`: prints the entry with `enabled` false and the state `preview`, CLDR's whole-number samples for
  each plural category, and a hint when no registered language has the same rules. A tag in another spelling is
  refused with the right one.
- `payload` reads every `FileCat*.dll` in the folder and below it, without running one. An assembly has to have
  messages when it is a component of the tool's list, when it has a catalog, or when it is listed as English
  only; such an assembly needs English and every enabled language, and a catalog of any other language is an
  error too. A file `FileCat.dll` is the desktop application only when it has types in the namespace
  `FileCat.App`: the terminal starts from a small program of the same name, which holds no message. 1 MB is
  1,048,576 bytes. A wrong or missing folder is wrong usage.
- `compile` asks for the folder of an extra component only when it compiles that component. A product component is
  also built from sources that come without `tests/`.
- `rename` renames the entries of all languages (the obsolete ones too), moves them with their area, and changes
  the fingerprints of the contracts that name the ID, in the comments and in both ledgers. The frozen files of a
  review sample stay as they are, because the draw follows from the names; a warning says that the message counts
  as one that was added after the review.
- `secondpass record` checks every document before it writes, prints each failed item with its points, and reports
  an item whose text changed since the export as an error while it records the others.
- `stats --sample 0 --seed <text> --tier B|C` records the population of a tier that was read in full. The sample's
  rows stand in the order of their IDs, so that a reviewer reads one area together. A draw is refused when the
  catalogs, the translation files or the ledger differ from the last commit, and when there is one already.

### 8.3 The rewriter

`rewrite` converts every text of its input files that the analyzer counts (§9.1). For each one it:

1. Classifies it (sink, role, pattern) with the rules of §2 and §3.
2. Applies the pattern's rule mechanically where the rule needs no judgement: C-01, C-02, C-05 (the helper calls and
   the `n == 1 ? a : b` ternaries whose arms differ only in a noun's number), C-10 items 1, 5 and 6, C-11, C-12,
   C-13, C-15, and the key tokens of C-08 that its rule decides.
3. For the others (C-03, C-04, C-06, C-07, C-14, C-16, C-17, and the key tokens it marks ambiguous) it writes a
   **proposal** into the report: the texts it would create and the code it would write, with the statement left
   unchanged and counted. The converter accepts a proposal by its number (`rewrite --accept <report> <numbers>`),
   or edits the catalog and the code by hand following the rule and records the result with
   `rewrite --record <files>`. Either way the conversion is written to `eng/localization/accepted/<part>.json`,
   which is checked in: for each statement the hash of its original text, the messages it became and the code
   that replaced it (§8.6 has the schema). No text is left half converted: a statement is either as it was, or
   fully converted. A proposal's number is its position in the report it stands in; `--accept` takes the report
   file and every number to accept in one call (it applies them file by file, from the last statement of a file
   to its first, so that positions hold), and refuses the report when a source file that it names has changed
   since the report was written (the report records each file's SHA-256). After an acceptance the next call
   needs a new report.
4. Assigns the area (§8.4), the name (§2.2), the role (§2.3), the placeholder types (§2.4) and the first note (§2.5).
   It also writes four fields where it can decide them: `max` and `cells` from the area's row of `parts.json`,
   and `cells` for a hint row by `CATALOG_FORMAT.md` §5.5; `sides` for a text that holds "↔"; and `mnemonics` for
   a text with an access-key marker, as the group that the sink gives: `mainMenu` for a top-level menu header,
   `mainMenu.<menu>` for an item of that menu (the menu's English header without its marker, in lower case),
   `context.<member>` for an item of a context menu (the member that builds the menu), `dialog.<Class>` for a
   control of a dialog or window class. The converter sets what needs judgement while it reads the report (step
   3 of the checklist of main plan §7.3): `safety` by the test of `TRANSLATION_GUIDE.md` §6.2, a `max` for a
   text whose place has a fixed size that the area's row does not give, and a group that the rule got wrong.
   The report lists every message with an access key and its group, and every message it gave `max`, `cells`
   or `sides`.
5. Reuses a message by the rule of §2.2.
6. Writes the report: per file the converted statements, the proposals, the changed English texts with their rule
   (§6), the ambiguous key tokens, the generated notes that need reading (every note; those for messages with fewer
   than four words first), and the tests that hold a changed text.

**Running it again.** The rewriter is idempotent: a file without counted literals is left untouched. After a merge
that brought new literals into a converted file, `rewrite --changed` converts them; a literal whose English text,
role and full contract match an entry under §2.2 reuses that entry. A conflict in a source file is
resolved by taking the other side's version of the file and running the rewriter on it (decision D-L27): the
mechanical rules apply again by themselves, and the accepted and hand-written conversions are applied again from
`eng/localization/accepted/<part>.json` only on a unique match for the declaration, statement and binding context
of §8.6. A changed or ambiguous site comes back as a proposal. A conflict in a source catalog is
resolved by taking both sides' messages (they are keyed by name) and running `generate` and `sync`; the index is
not a checked-in file, so it cannot conflict. The accepted files are deleted in the Stage B close-out.

**Key tokens.** A token is a key reference when it is: a function key; a chord written with `+`; one of `Esc`,
`PgUp`, `PgDn`, `Del`, `Ins`, `Backspace`, `NumLock`, `Num+`, `Num-`, `Num*`, `Num/`; or one of the words `Enter`,
`Tab`, `Space`, `Home`, `End`, `Delete`, `Insert`, `Escape`, `Up`, `Down`, `Left`, `Right`, `Return`, or a single
capital letter, **and** one of these holds: the text has the role `hint`; the word directly follows "press",
"pressing", "hold", "holding", "use", "with" or "type"; it is directly followed by "key" or "keys"; or it stands in
a list with another key token ("Enter or F3", "Up/Down", "Home/End"). Any other occurrence of those words is a
word, and so is "I/O". The report lists every occurrence of those words that the rule left as a word, and the converter reads that
list: an occurrence that tells the reader to press the key is converted by hand, any other stays.
`Page Up` and `Page Down` are tokens of the first group. A token of the second group is **ambiguous**, and its
text a proposal, when it stands in a row of keys without being the start of an item, when it is in a list with
other words of that group only ("Left, Right"), when it is the whole text ("Tab"), and when `A` or `I` starts an
item of a row before a lower-case word ("A folder").

**What is a proposal, as built by package L-A7.** Beside the rules that step 3 lists, a person decides on:

- a text that is shaped like an identifier, a single lower-case word, and one word in capitals ("MSZIP"), which
  may be a name from outside FileCat (C-01, C-09);
- a text whose exception only passes on another one's message, `new X(other.Message, other)` (C-10 item 7): the
  proposal is `Fault.New<X>(ErrorText.ForPeople(other), other)` and has no message;
- a list of short items (C-17), a string whose meaning neither its type nor its name shows ("version"), a duration;
- a statement that the compiler or a catalog rule refuses; the report shows the reason.

A conversion that cannot be written at all is listed under "By hand" with its reason. Proposals are numbered
by rule, then by file and place, so that a range names the proposals of one rule. The report names the review
note once, at the head of "Proposals"; `"review": true` stands with each proposal in the data block at the
report's end, which also holds the exact edits that `--accept` applies and the SHA-256 of each file's text.

**How the rewriter writes a text**, where §2 and §3 leave it open:

- A string that may be missing is passed as `value ?? ""`. An error number is a `number` of style `plain`.
- A text with line breaks and no choice in it stays one message; with a choice, its lines are joined by
  `Fmt.Lines`. `Fmt.Gap` takes a side that is missing, and `Fault.New` an inner exception that is missing.
- "1 MB", "2 GiB" and the like inside a sentence become a `size` value only when they come from a number in the
  code (C-02); a size written in a literal stays part of the text.
- A hint row gets `cells`: 59, or the width of the English last step where that is wider (`CATALOG_FORMAT.md` §5.5).
- A name that every class has from `object` (`Equals`, `GetType`, `ToString`, …) is not given to a message.
- The role of a text that a member returns is looked for at the member's uses, over at most four steps. A role
  that is found only for a longer text around the text counts second.
- An AXAML text is converted when its attribute is one of §9.5; `Text`, `Content` and `Label` get the role
  `label`. A key marker's group is `dialog.<Class>` of the file. What needs more than an accessor is listed "By
  hand", and nothing in an AXAML file is a proposal or is recorded: a merge converts it again by the rules.

**Accepted conversions, as built.** They are applied once, at the start of every `rewrite`, before the rules.
When the compiler refuses one, a warning gives the reason and the statement is a proposal again. `--accept` and
`--record` write all entries of a changed file anew: they compare the file at the base, what the rules make of
that version, and the present file. A statement that cannot be recorded (it has no unique key) gives a warning.

### 8.4 Areas, contexts and parts per package

The area of a text follows from its file, by the first rule that matches. "Context" is the `CommandContext` used by
C-08, step 2. "Where" is the phrase the first note uses.

| Files | Area | Context | Where |
|---|---|---|---|
| `src/FileCat.Core/Commands/CommandRegistry.cs`: `Add` titles / key-bar labels / `Describe` texts / `K` keywords | `CommandTitles` (every message `max` 80) / `CommandKeyBar` (every message `cells` 9, the width of the longest label of the baseline: "Duplicate", "File hist" [code]) / `CommandDescriptions` / `CommandKeywords` | the command's own | the command list, menus and the command search |
| `src/FileCat.Core/Commands/**` (other texts) | `Commands` | `Global` | key map and command messages |
| `src/FileCat.Core/Jobs/JobManager.cs`, method `Describe` | `JobTitles` | `Panel` | the title of an operation |
| `src/FileCat.Core/Archives/Cab/**`, `src/FileCat.Archives/Cab/**` | `Cab` | `Panel` | cabinet archive messages |
| `src/FileCat.Core/<Folder>/**` | `<Folder>` (`Jobs`, `Archives`, `Analysis`, `Records`, `Inspect`, `Edit`, `Permissions`, `FileSystem`, `State`, `Search`, `Operations`, `Compare`, `Verification`, `Metadata`, `Tools`, `HiddenData`, `Content`, `Network`, `Platform`, `Listing`, `Resources`, `Selection`, `Localization`, `Diagnostics`, and any other folder by its name); the project's root files: `Core` | `Panel` | messages of that part of FileCat |
| New in `FileCat.Core`, made by the rules: enum and token names / counted nouns / list and joiner words / error classes | `Names` / `Counts` / `Lists` / `Errors` | | |
| `src/FileCat.Platform.Windows/<Folder>/**`; root files | `<Folder>` (`Permissions`, `Archives`, `Elevation`, `Mtp`, `Shell`, `Html`, `Analysis`, `Recovery`); `Windows` | `Panel` | Windows-specific messages |
| The thirteen files outside `Writing/` that `FileCat.Archives.Writing` links [code: its project file]: `TarHeaderGuard.cs`, `SevenZipReadPasswordSession.cs`, and in `Rar/`: `RarHeaderReader.cs`, `RarData.cs`, `Rar5ReadPasswordSession.cs`, `Rar5MemberDecryption.cs`, `Rar5Decoder.cs`, `RarDecoder.cs`, `RarBitReader.cs`, `RarHuffman.cs`, `RarWindow.cs`, `RarFilters.cs`, `Blake2sp.cs` | `Writing` (main plan §4.14: every message of a linked file is in that area) | `Panel` | archive messages |
| `src/FileCat.Archives/Writing/**`, `Rar/**`; root files | `Writing`, `Rar`; `Formats` | `Panel` | archive messages |
| `src/FileCat.Archives.Rar15/**` | none: the library stays in English, and each of its files carries the marker `l10n-file: technical` | | |
| `src/FileCat.Remote/Sftp/**`, `Ftp/**`; root files | `Sftp`, `Ftp`; `Remote` | `Panel` | server connections |
| `src/FileCat.Recovery/Unix/**`; other files | `Unix`; `Recovery` | `Panel` | recovery of deleted files |
| `src/FileCat.Application/**` | `Drafts` | `Panel` | reviewed copy, move and delete drafts |
| `src/FileCat.PrivilegedHost/**` | `Consent` | none | the administrator helper's consent window |
| `src/FileCat.ShellHost/**` | `ShellHost` | none | the shell picture helper |
| `src/FileCat.App/ViewModels/MainViewModel.<Segment>.cs` | `<Segment>`; `Main` for `MainViewModel.cs` | `Panel` | the main window |
| `src/FileCat.App/ViewModels/DiskSpace*`, `Analysis*`; `Views/DiskSpaceWindow*`; `Views/Analysis*`, `Views/SavedAnalysis*`, `Views/SavedComparison*`; `Controls/DiskSpace/**`, `Controls/Analysis*`; `Services/Analysis*` | `DiskUsage`; `DiskUsageWindow`; `DiskUsageDialogs`; `DiskUsageChart`; `DiskUsageServices` | `DiskSpace` | the Disk usage window |
| `src/FileCat.App/ViewModels/**` (other files) | The file name's first segment without the suffix `ViewModel` or `Model` (`MainMenuModel.cs` gives `MainMenu`) | `Panel` | |
| `src/FileCat.App/Views/ViewerWindow*`, `ViewerSearchFeedback*`, `CompareTextView*`; `HexEditorWindow*` | `Viewer`; `HexEditor` | `Viewer` | the viewer; the hex editor |
| `src/FileCat.App/Views/Find*`, `RegistrySearchDialog*` | `Find` | `Find` | the Find window |
| `src/FileCat.App/Views/Compare*`, `DirectoryDiffWindow*`, `SyncWindow*` | `Compare` | `Viewer` | the compare and synchronize windows |
| `src/FileCat.App/Views/Permission*`, `*AccessEditor*`, `*AuditEditor*`, `UnixPermissionModeEditor*`, `PosixAccessEstimateView*` | `PermissionsUi` | `Panel` | the permissions windows |
| `src/FileCat.App/Views/*.axaml` and their code-behind files (`MainWindow.axaml.cs`, `PanelView.axaml.cs`, `OperationsView.axaml.cs`) | `MainWindow` | `Panel` | the main window |
| `src/FileCat.App/Views/Operation*`, `Storage*Dialog*`, `UndoReviewDialog*`, `MarkedItemsReview*`, `BulkRenameReview*`, `EfsFileBackupDialog*`, `PanelDestinationChoices*` (the destination choices of the Copy and Move dialog) | `OperationDialogs` | `Panel` | operation dialogs and the Operations view |
| `src/FileCat.App/Views/Settings*`, `Appearance*`, `PanelRulesEditor*`, `SavedFiltersEditor*`, `ColumnProfilesEditor*`, `AssociationsEditor*`, `UserCommandsEditor*`, `ToolInvocationPreview*` | `Settings` | `Global` | Settings |
| `src/FileCat.App/Views/ReportWindow*`, `VerificationResultsDialog*` | `Reports` | `Viewer` | report windows |
| `src/FileCat.App/Views/MainWindow*`, `PanelView*`, `OverlayDialogService*`, `ContextMenuFactory*`, `CommandSearchBar*`, `AboutDialog*` | `MainWindow` | `Panel` | the main window |
| `src/FileCat.App/Views/**` (other files) | `Dialogs` | `Panel` | dialogs |
| `src/FileCat.App/Services/LocalizedApplication.cs` (new in Stage C) | `Fluent` | none | the toolkit's own texts |
| `src/FileCat.App/ViewModels/LanguageOfferViewModel.cs`, `Services/AppRestart.cs`, `Services/FontCoverage.cs`, `Services/FontFallbackPlan.cs` (new in Stage C) | `Language` | `Global` | the Preview offer, the restart prompt, the font notice |
| `src/FileCat.App/Services/*Report*`, `StorageCallEvidenceText*`, `StorageOperationText*` | `ReportText` | none | reports |
| `src/FileCat.App/Services/SettingsImport*` | `SettingsImport` | none | the settings import |
| `src/FileCat.App/Services/**` (other files); `Controls/**` (other files); root files | `Services`; `Controls`; `Startup` | `Panel`; `Panel`; none | |
| `src/FileCat.Terminal/LocalTerminalSession.<Segment>.cs`, by `<Segment>`: `Display` / `Registry*` / `Mtp*` / `Archive*`, `Pack`, `Extract` / `Remote*` / `Recovery*`, `HexRecovery`, `PermissionRecovery` / `DiskUsage*` / `LinuxAcl`, `DarwinAcl`, `WindowsGrant`, `WindowsPermissions`, `PermissionMode` / `Delete`, `AskFirst`, `BulkRename`, `Sync`, `Undo`, `Checksums`, `Links`, `ReviewNames`, `Handoff` / `Hex`, `Vi`, `FileDiff`, `Compare`, `Search`, `QuickView`, `ViewerInspect` / `WorkingSets`, `Hotlist` | `Display` / `Registry` / `Mtp` / `Archives` / `Remote` / `Recovery` / `DiskUsage` / `Permissions` / `Operations` / `Viewers` / `Lists` | `Panel` (`Viewer` for `Viewers`, `DiskSpace` for `DiskUsage`) | the terminal's pages of that name |
| `src/FileCat.Terminal/LocalTerminalSession.Language.cs`, `TerminalLanguage.cs` (new in Stage C) | `Language` | `Global` | the language page and the start notices |
| `src/FileCat.Terminal/LocalTerminalSession*.cs` (other files) | `Session` | `Panel` | the terminal's main screen |
| `src/FileCat.Terminal/Program.cs`, `*TerminalEntry.cs`, `*TerminalPaths.cs`, `ElevatedReadOnlyPaths.cs` (not `HumanCheckEntry.cs`, which carries the file marker of main plan §4.15) | `Entry` | none | text printed before the screen starts |
| `src/FileCat.Terminal/**` (other files) | `Terminal` | `Panel` | |
| The managed terminal host projects (`FileCat.Terminal.WindowsHost`, `FileCat.Terminal.CompatHost`, `FileCat.Terminal.PrivateHost`) | none: they are not components and hold no text for people [EX1: one literal, in `WindowsArchiveWorkerEntry.cs`, which is worker output and is listed in `workerFiles`, §9.5]. A text that a host needs later is a member of `FileCat.Terminal` that returns it | | |
| C and C++ sources | `FileCat.Native`: one area per program (`AdminLauncher`, `HelperBootstrap`, `TerminalAdminWindows`, `TerminalAdminUnix`) | | |
| `eng/installer/FileCat.iss`, `FileCatTerminal.iss` | `FileCat.Setup`: `Desktop`, `Terminal`, and `Common` for a text both use | | |
| Desktop entry, AppStream metainfo, polkit policy, winget manifests | `FileCat.System`: `DesktopEntry`, `AppStream`, `Policy`, `Winget` (the bundle's three strings are copied, not messages: `UI_AND_PLATFORMS.md` §9.1) | | |

A conversion package is done in **parts** of at most about 1,700 texts. A part is a list of file globs, has its
own exit (the analyzer's count for its files is zero, the build and the listed tests pass) and is one commit. The
counts are the literals that EX1 classed as UI or exception text in the part's files, and in brackets the short
strings it could not classify; they were counted again with these globs [tool: this session, from the EX1
inventory], and they add up to 27,246 texts and 4,856 short strings: the totals of `INVENTORY.md` §2.1 (28,342 and 4,991) less the units that are converted with another unit, namely the 1,053 literals nested in a hole or an argument of a counted text (1,028 UI, 25 exception), 43 exception texts that EX1 classed apart from the constructor arguments, and the 135 nested short strings. A receipt's "counts before" are what `TOOL inventory --package <part>` reports when the part starts; the numbers here size the parts. `PartsTests` is what guarantees that every
file is in exactly one part.

| Package | Parts (files; texts [short strings]) |
|---|---|
| L-B2 | a: `Core/Commands` (699 [70]). b: every folder of `FileCat.Core` that no other part names (`State`, `Search`, `Operations`, `Compare`, `Verification`, `Metadata`, `Tools`, `HiddenData`, `Content`, `Network`, `Platform`, `Listing`, `Resources`, `Selection`, `Localization`, `Diagnostics`) and its root files (1,281 [479]) |
| L-B3 | a: `Core/Jobs` (1,089 [108]). b: `Core/FileSystem`, `Permissions`, `Edit` (1,402 [156]) |
| L-B4 | a: `Core/Archives` (1,193 [217]). b: `FileCat.Archives`, `FileCat.Archives.Rar15`, `FileCat.Application` (1,006 [46]) |
| L-B6 | a: `Core/Analysis` (1,364 [191]). b: `Core/Records` (907 [286]). c: `Core/Inspect` (875 [416]) |
| L-B7 | a: `Platform.Windows` root files (1,668 [167]). b: its folders, `FileCat.PrivilegedHost`, `FileCat.ShellHost` (1,399 [80]) |
| L-B8 | a: `FileCat.Remote`, `FileCat.Recovery` (626 [123]) |
| L-B9 | a: `App/Services`, `App/Controls` and the App's root files, without the Disk usage files of L-B15c (1,099 [525]) |
| L-B10 | a: `MainViewModel.Operations`, `.Interrupted`, `.Archives`, `.ArchiveMemberCommands`, `.ArchiveEdits`, `.ArchiveRecovery`, `.EditSessions`, `.Undo`, `.Apply`, `.Storage*`, `.Recovery`, `.Elevation`, `.AdministratorTasks`, `.Checksums`, `.BulkRename`, `.Links`, `InterruptedJobText`, `OperationCenterViewModel` (1,227 [118]). b: the other view models, without `DiskSpace*` and `Analysis*` (1,501 [185]) |
| L-B11 | a: the areas `Viewer`, `HexEditor`, `Find`, `Compare`, `PermissionsUi`, `Reports` (1,628 [253]). b: the areas `OperationDialogs`, `Settings`, `MainWindow`, `Dialogs`, with the three AXAML files and their code-behind (1,322 [274], and the 134 AXAML attribute texts) |
| L-B12 | a: the terminal areas `Display`, `Session`, `Entry`, `Terminal` (1,614 [589]) |
| L-B13 | a: the terminal areas `Archives`, `Operations`, `Viewers`, `Lists` (1,296 [129]) |
| L-B14 | a: the terminal areas `Registry`, `Mtp`, `Remote`, `Recovery`, `DiskUsage`, `Permissions` (1,505 [172]) |
| L-B15 | a: `Views/DiskSpaceWindow.cs`, `Views/DiskSpaceWindow.[A-I]*.cs` (1,342 [119]). b: `Views/DiskSpaceWindow.[J-Z]*.cs`, the other files of the area `DiskUsageWindow`, and the area `DiskUsageDialogs` (670 [58]). c: the areas `DiskUsage` (`ViewModels/DiskSpace*`, `Analysis*`), `DiskUsageChart` (`Controls/DiskSpace/**`, `Controls/Analysis*`) and `DiskUsageServices` (`Services/Analysis*`) (533 [95]) |
| L-B16 | a: native programs (88), installers (about 40), operating-system files (about 30) |

**An area of more than 1,500 texts** (`CATALOG_FORMAT.md` §2) is split by files, once, as data. An `areas` row of
`parts.json` may carry `"split": 1500`; `filecat-l10n inventory --areas` then assigns the row's files, in
ordinal order of their paths and never dividing a file, to `<Area>`, `<Area>2`, `<Area>3`, … so that each holds
at most that many counted texts (UI, exception and short strings), and writes the result into `parts.json` as
explicit rows with their files. Every later run reads those rows, so a message never moves. Reuse and name
collisions are judged within one area file, and the accessor class of `<Area>2` is `<Area>2Msg`. At the baseline
three areas are over the limit [tool]: `Windows` (the root files of `FileCat.Platform.Windows`: 1,835 with the
short strings), `DiskUsageWindow` (1,878) and `Analysis` (1,555); package L-A7 writes their split rows.
Counted by the analyzer, five areas are over it: `Analysis`, `Archives` and `Inspect` of `FileCat.Core`,
`Windows`, and `DiskUsageWindow`. The two areas of a divided one belong to the same part.
The folder of `FileCat.Archives.Rar15` is in part L-B4b and has no area: the library stays independent and words
nothing for people, so its three files carry the marker `l10n-file: technical` (decision of the owner, main plan
§9.4), written by L-A7. `FileCat.Archives` words its errors.

### 8.5 Tests

- A test that asserts a complete English text keeps its literal. Tests run with English as the UI language
  (`TESTS.md` §2), so an unchanged text still matches, and a literal in a test is the independent statement of what
  the text must be. Test projects are outside the analyzer.
- A test of a text changed under §6 gets the new literal.
- A test that calls a deleted helper is rewritten against what replaced it, or deleted when it tested only the
  helper's English wording (`FormattersTests.Plural…`); the formatting engine's own tests replace it (`TESTS.md` §3).
- `tests/CabUiText.cs` stops reading `UI_TEXT.md` and reads each text from the catalog by its `ref`
  (`CatalogForTests.EnglishByRef("CAB-RO-01")`), so the document, the catalog and the tests cannot disagree: the document's
  tables are generated from the catalog (decision D-L23).
- A test that steers a number or a date by setting `CultureInfo.CurrentCulture` (twenty files at the baseline,
  `INVENTORY.md` §9) stays as it is: in a test host `Loc.Regional` follows that culture at each use (main plan
  §4.4), so the converted code formats as the old code did.
- New tests never compare a translated text with a literal; they compare with the accessor's result, or check
  properties (placeholders present, no clipping, direction).

### 8.6 Files the tool reads and writes

All are UTF-8 without a byte-order mark, with LF; JSON files have two-space indentation and members in the
order shown; lists are in ordinal order unless the text says otherwise.

**`eng/localization/parts.json`.** L-A1 creates `version: 1` with empty arrays for `areas`, `parts`,
`extraComponents`, `englishOnlyComponents` and `englishOnlyAssemblies`. L-A3 sets `extraComponents` to
`[{ "component": "FileCat.Localization.Benchmark", "messages": "tests/FileCat.Localization.Benchmark/Messages" }]`.
`generate` and `validate` enumerate these extra source directories and the regular component directories.
`sync` skips the benchmark. L-A7 fills `areas` and `parts` from §8.4 as globs and L-A8 fills the two English-only
lists. Each writer keeps the fields it does not own.

```json
{ "version": 1,
  "englishOnlyComponents": ["FileCat.ShellHost"],
  "englishOnlyAssemblies": ["FileCat.ShellHost", "FileCat.Archives.Writing"],
  "areas": [
    { "files": ["src/FileCat.Core/Commands/CommandRegistry.cs"], "member": "Add", "parameter": "title",
      "component": "FileCat.Core", "area": "CommandTitles", "context": "command", "max": 80,
      "where": "the command list, menus and the command search" },
    { "files": ["src/FileCat.Core/Commands/**"], "component": "FileCat.Core", "area": "Commands",
      "context": "Global", "where": "key map and command messages" } ],
  "parts": [
    { "id": "L-B2a", "files": ["src/FileCat.Core/Commands/**"] },
    { "id": "L-B11a", "component": "FileCat.App", "areas": ["Viewer", "HexEditor", "Find", "Compare", "PermissionsUi", "Reports"] } ] }
```

- `englishOnlyComponents` are the components whose every assembly is built English only (main plan §4.11,
  §4.16.4): `sync` writes no translation files for them, they are not drafted, and `stats`, rule V-03 and the
  completeness tests leave them out. `englishOnlyAssemblies` are the assemblies whose project sets
  `FileCatLocalizedCatalogs` to `false`; `compile --english-only` embeds the empty marker resource
  `FileCat.Catalog.EnglishOnly` into such an assembly, which is how `payload` tells a design decision from a
  mistake. `EnglishOnlyTests` holds the two lists equal to the project files.
- An `areas` row applies to a text when one of its `files` globs matches the text's file and, where the row has
  `member` (and `parameter`), the text is an argument of that member (for that parameter). Rows are tried in
  file order; the first match decides. `context` is a `CommandContext` member, `command` (the command's own) or
  `none`. `max` and `cells` are optional and are written into every message the row creates. `<Folder>` and
  `<Segment>` rows of §8.4 are written as one row per folder or segment.
- A part has an `id` and either `files` (globs) or `component` and `areas` (the files of those areas by the
  `areas` rows). The IDs are the package ID and the part's letter, `a` for a package with one part: `L-B2a`,
  `L-B2b`, `L-B3a`, `L-B3b`, `L-B4a`, `L-B4b`, `L-B6a`, `L-B6b`, `L-B6c`, `L-B7a`, `L-B7b`, `L-B8a`, `L-B9a`,
  `L-B10a`, `L-B10b`, `L-B11a`, `L-B11b`, `L-B12a`, `L-B13a`, `L-B14a`, `L-B15a`, `L-B15b`, `L-B15c`, `L-B16a`.
  Packages L-B1 and L-B5 have no part: they convert no surface, run no `rewrite` and add nothing to `converted`
  (their commits "a", "b", "c" are commits, not parts).
  A part may have `files` and also `component` with `areas`, and an `exclude` list of globs like a row of `areas`.
  `member` is the simple name, or the end of the full name, of the member that takes the text; without a
  `parameter` it also fits a text that stands inside the member.
  `--package <part>` of `inventory`, `rewrite` and `check` takes such an ID, and
  `eng/localization/accepted/<part>.json` is named by it. `PartsTests` (L-A7) asserts that every file under
  `src/` outside `src/ThirdParty/` belongs to exactly one part and gets an area.

**`eng/localization/accepted/<part>.json`.**

```json
{ "version": 1, "part": "L-B2a",
  "conversions": [
    { "file": "src/FileCat.Core/Commands/KeymapText.cs", "declaration": "<Roslyn documentation ID>",
      "statement": "<normalized token digest>", "context": "<context digest>",
      "messages": ["Core.Commands.AlreadyThisCommandsShortcut"],
      "replacement": "status.Text = ShortcutsMsg.AlreadyThisCommandsShortcut;" } ] }
```

`declaration` is the containing member's Roslyn documentation ID with accessor kind where applicable.
`statement` is a SHA-256 of the original ordered syntax-token texts, encoded as a compact JSON array of strings.
`context` hashes the enclosing block kind, immediate sibling statement token digests (or start/end), and the
statement's resolved invocation and member symbol IDs and argument types in token order. Skip replay when the
original or current declaration has more than one candidate with those fields, a required binding is unavailable,
or the containing member is anonymous and lacks an unambiguous declaration key. A missing match, changed
binding or nonunique match comes back as a proposal, with no automatic edit. `replacement` is the text that stands in the
statement's place (one or more statements). `rewrite --accept` records a proposal from the report, which holds
the original statement. `rewrite --record <files>` records a hand-written conversion: it takes the original
statements from the file's version in the merge base with `main` (`--base <commit>` names another one) and
records each uniquely identified analyzer finding removed from that declaration, with the statements now between
its unchanged neighbors as the replacement. Multi-site entries record each site under its declaration and replay
as a group only when every original site matches.

As built by package L-A7: an entry may have a sixth field, `"group"`: entries of one file with the same value are
applied together or not at all. For a statement with others inside it, the key and the replacement are its head,
in which `/*…*/` stands for each list of inner statements; the inner statements have entries of their own.
`context` is computed on the version of the file at the base, and leaves out whether a type may be null, which
the code around a statement can change. The token array is hashed as `System.Text.Json` writes it.

**`artifacts/l10n/counts.json`** (written by `check --counts`, read by `ratchet`).

```json
{ "version": 1, "configuration": "Release",
  "projects": { "FileCat.Core": { "findings": 10959, "exemptions": 0 } },
  "files": { "src/FileCat.Core/Jobs/JobManager.cs": { "A-01": 212, "A-02": 3 } },
  "markers": [ { "file": "src/FileCat.Core/Localization/MessageTable.cs", "line": 88, "kind": "technical",
                 "reason": "shown when no catalog can be read" } ] }
```

`files` lists every file with at least one finding, by rule; `ratchet` matches the paths against `converted`.

**The reports of `inventory`** (`artifacts/l10n/inventory/`, or `…/<part>/` with `--package`; tab-separated,
one header line, sorted by file and line unless noted).

| Option | File | Columns |
|---|---|---|
| `--summary` | `summary.md` | The tables of `INVENTORY.md` §1 to §3 for the scanned files: texts and words by project, by class and by pattern |
| `--units` | `units.tsv` | file, line, column, class (the analyzer's: `A-01` or the position ID that excludes it), kind (`literal`, `interpolated`, `concatenation`, `builder`), sink, the text with each hole written as `{0}`, `{1}`, … |
| `--text-flow` | `text-flow.tsv` | file, line, the operation (`compare`, `search`, `cut`, `case`, `pad`, `join`, `parse`), the member whose text is read, the expression |
| `--plural-nouns` | `plural-nouns.tsv` | file, line, the helper or ternary, the noun forms |
| `--keys` | `keys.tsv` | file, line, the token, the decision of §8.3 (`key`, `word`, `ambiguous`) |
| `--tests` | `tests.tsv` | the product text, the test file and line that holds it as a literal |
| `--sinks` | `sinks.tsv` | the sink (member and parameter, or assigned property), its literals, those of them that are prose, the role of §2.3 that `positions.json` gives it; sorted by the number of prose literals, largest first |

**`eng/localization/docs.json`** (package L-A8 creates it with an empty list).

```json
{ "version": 1,
  "tables": [ { "file": "docs/design/cab/UI_TEXT.md", "marker": "cab-readonly", "refPrefix": "CAB-RO-" } ] }
```

An entry has one of two forms. **A generated table** names its messages by `refPrefix` (every message whose
`ref` starts with it) or by `component` and `area`: `docs` writes, between the document's two marker comments, a
Markdown table with the columns "ID" (the `ref`, or the message name where there is none), "Text" (the English
text; one row per variant, with the variant key after the ID) and "Notes" (the `note`), sorted by the first
column. **A table the document owns** has `"idColumn"` and `"textColumns"` instead:

```json
{ "file": "docs/design/cab/UI_TEXT.md", "marker": "cab-review-1", "idColumn": "ID", "textColumns": ["Title", "Proceed label", "Text"] }
```

Between the markers stands the document's own table, whose rows, order and other columns stay as they are.
For each row, `docs` reads the ID cell and writes each text column's cell: the English text of the messages
whose `ref` is that ID (with one text column) or that ID, a slash and the column's title (with several). Several
messages with one `ref` are joined with one space in catalog order; a plural message shows its `other` text (its `one` text in a table whose entry has `"form": "one"`) and
a selector message its first member's, which is what `CatalogForTests.EnglishByRef` returns; `|` is written as
`\|`. A row whose ID has no message, and a message with a `ref` of the document's prefix that has no row, are
errors. This is the form of the CAB text document, whose tables have different columns [code: about twenty
tables]. In both forms nothing outside the markers is touched.

**`stats`.** Without options it prints, per language, one line per tier and one total: messages and source
words in the states Reviewed, Draft, Needs review and Missing. The tier of a message follows from its role
(decision D-L63), and every one of the 32 roles has its tier: tier A is `button`, `choice`, `menuHeader`,
`menuItem`, `commandTitle`, `keyBar`, `title`, `label`, `column`, `question`, `typedWord`, `placeholderText`,
`proposedName`, `installer`, `system`, `native`, and every message marked `safety` whatever its role; tier B is
`commandDescription`, `tooltip`, `status`, `notification`, `dialogBody`, `help`, `hint`, `accessibleName`,
`accessibleHelp`, `announcement`, `keywords`, `consoleHelp`; tier C is `error`, `report`, `inspectorLabel`,
`inspectorValue`. `--sample <n> --seed <text> --tier B|C` writes
`lang/<language>/SAMPLE-<tier>.tsv`: the messages of that tier of that language (`--language`) are sorted
by the SHA-256 of the seed, U+000A and the message ID, with ordinal ID order for a tie, and the first n are
taken. If the population is smaller than n, require a full review of that tier. The verb also writes immutable
`SAMPLE-<tier>.population.tsv` beside the sample. Its comment records version 1, the full source commit, tier,
seed and requested size. Its rows in ordinal ID order hold the message ID and the version-1 fingerprints of
the source contract and translated forms at the draw, for each variant at that message ID. Use the same
fingerprints as `draft export` and `secondpass export`. A message row with several variants uses the digest of
their ordered fingerprint arrays. The selected ID set is recomputed from that snapshot. The sample has no
header and four columns separated by tabs: the message ID; the verdict
(empty until the reviewer judges, then `ok`, `style` or `meaning`); the reviewer's handle; the date
(`YYYY-MM-DD`). Its first line is a comment, `# seed <text>, drawn at <commit>`. The maintainer draws both
samples once, when a language's review begins, and commits them; the reviewer fills the verdicts in the
review's merge request; a message that is added later never joins a sample, and one that is removed keeps
its line. `--sample-mixed <n> --seed <text>` writes `artifacts/l10n/sample-mixed-<language>.tsv` in the same
way from three groups, half of n from messages that have a `name` or `path` placeholder and a `count`,
`number` or `size` placeholder, a quarter from messages with a `size`, `rate`, `duration` or `timeLeft`
placeholder, and a quarter from messages with a `key` or `command` placeholder (the sentences of
`TESTS.md` §8.4, check 1). **Other outputs.** `--samples` prints, per language and tier: sampled, judged, the
number of `meaning` verdicts, and `accepted` only when the sample rows have exactly the selected distinct
IDs, every row has a well-formed verdict, and at most six verdicts are `meaning`. At promotion every selected message still present
must also have current Reviewed ledger records for all of its entries, including the corrected
`style` and `meaning` cases. A tier with a failed or undersized sample can qualify through full current review.
During promotion, any current tier B/C entry that differs from the frozen population (including an addition)
must have current Reviewed evidence. Retain removed IDs as historical rows after promotion. At release, V-15
checks the frozen sample structure and the current approvals of all changed, added or sampled entries,
subject to the bounded upkeep tolerance in main plan §7.5.2. A language qualifying by full review without sampling
records the same population snapshot when it qualifies. A snapshot belongs to the language and tier, and is
renewed only by another complete review.
`--consistency` writes `artifacts/l10n/consistency-<language>.tsv`: a line per group of entries of one role
whose English texts are equal and whose translations differ, and a line per glossary term for which the
language's translations use more than one approved form, each with the entries' IDs. `--notes` writes
`artifacts/l10n/notes-<language>.tsv`: the entry, `draft` or `review`, and the note's text.
`--release-table` prints the Markdown table "Language, State, Reviewed by" for the enabled languages, from
the registry (endonym, state, `reviewers`).

**`draft export` and `draft import`.** `draft export --language <id> --out <folder> [--component <name>]
[--area <area>] [--tier A|B|C] [--safety] [--state <states>] [--ids <file>] [--batch 150] [--words 6000]`
writes `batch-0001.json`, …. It takes the entries that the filters select: `--safety` only messages marked
`safety`; `--state` a list of `missing`, `needs-review` and `draft` (default `missing,needs-review`: what has
no text, and what lost its review because its English changed; never a Reviewed entry); `--ids` the message
IDs of a file, one per line. The entries are written in catalog order (component, area file, message), and a
batch is closed before the message that would take it over `--batch` messages or `--words` English words, so
that an area is split only when it alone is over a limit. A batch holds what `TRANSLATION_GUIDE.md` §7.2
lists, under these names:

```json
{ "version": 1, "batchId": "<export fingerprint>", "language": "de", "glossary": "3f9a1c22b0d4",
  "guide": "<the text of lang/de/STYLE.md>",
  "plural": { "categories": ["one", "other"], "samples": { "one": "1", "other": "0, 2, 5, 21" } },
  "roles": { "status": "<the convention of TRANSLATION_GUIDE.md §4 for the role>" },
  "placeholderTypes": { "name": "a file or folder name, for example “report.pdf”" },
  "areas": { "Core.Jobs": "messages of that part of FileCat" },
  "terms": [ { "id": "folder", "en": "folder", "forms": ["Ordner"], "platform": null, "note": "…" } ],
  "doNotTranslate": ["NTFS", "FileCat"],
  "entries": [
    { "id": "Core.Jobs.DeletedItem", "role": "status", "note": "…",
      "placeholders": { "name": { "type": "name", "example": "report.pdf" } }, "pluralBy": null,
      "max": null, "cells": null, "safety": false, "mnemonics": null, "usedAccessKeys": [],
      "english": "Deleted “{name}”.", "forms": ["other"], "translation": null,
      "sourceFingerprint": "<source contract>", "priorFingerprint": "<current PO entry and state>" } ] }
```

`terms` and `doNotTranslate` hold the glossary entries whose English term occurs in the batch; `roles`,
`placeholderTypes` and `areas` those that the batch's entries use. An entry is one variant of a message (its
`id` is the variant's ID). For a plural entry `english` is an object with the keys `one` and `other`, `pluralBy`
names the placeholder, and `forms` lists the language's categories; the drafter fills `translation` with a
string, or with an object keyed by the categories. `usedAccessKeys` are the access keys that the entries of
the same `mnemonics` group already have in the language. An entry that is exported in the state Needs
review has its present text in `translation` and the English text it was made for in `previousEnglish`.
`guide` is the text of `lang/STYLE.md`, the rules for every language, followed by that of
`lang/<language>/STYLE.md`; a file that does not exist contributes nothing, and the verb prints a warning
line for it (before package L-D1 writes them, `guide` is empty).

Keep the original `batch-NNNN.json` immutable. Its `batchId` is the lowercase SHA-256 of the UTF-8 compact
JSON object excluding `batchId`, with object keys sorted ordinally and array order preserved. The source
fingerprint uses the same canonical encoding for the entire source entry and resolved variant/form contract.
The prior fingerprint covers state, current translation forms, prior English and per-entry PO comments.
The result is the sibling `batch-NNNN.result.json`, with `version`, `batchId`, `language`, and an `entries`
array of IDs and proposed `translation` values. It may also carry `newTerms` under the guide's §7.3. Entries can have
`"draftNote"` (a text), `"sameAsEnglish": true` (the right translation equals the English text),
`"glossaryExceptions"` (a list of term IDs from which the entry departs on purpose) and
`"widthException"` (the reason why a row's last step is wider than its limit, `CATALOG_FORMAT.md` §5.5). `draft import --language <id> --model <name> [--date <YYYY-MM-DD>] <files>` writes each filled entry
into its PO file as a Draft (`fuzzy`), with the comment `# Machine draft: <model>, <date>, glossary <revision>`
(the date defaults to the day of the run), `# Draft note: <text>`, `# Same as English`,
`# Glossary exception: <term id>` and `# Width exception: <reason>` where the entry has them (the comments
that V-16, V-12 and V-09 read), and applies the normalizations of `FORMATTING.md` §10. `--model` is the
model's identifier exactly as the service that ran it names it. Load the original by removing `.result` from the
result filename. A missing original, mismatched language or batch ID, invalid original fingerprint, duplicate ID
or ID absent from the batch is an input error before any PO is changed. Under one writer for the language,
compare the effective current source and PO prior fingerprints to the original. Skip a Reviewed entry. An
identical result already recorded as Draft is a no-op when the source still matches. Other mismatches are
reported and skipped. Use the export's glossary revision in the provenance. Write only complete results that
pass the applicable error rules. Stage each changed PO and replace after checking its read revision. A
language has one writer per checkout, including PO editor changes. An entry that was Needs review becomes a Draft. Its
`#| msgid` line goes, because the new text was made for the present English. A result may be imported again
at any time: an entry that already holds the result's text is left as it is. Before package L-D1 the glossary holds no terms, so
`terms` is empty; the verbs work on fixture catalogs from L-A8 on (`DraftTests`).

## 9. The analyzer

`filecat-l10n check` reads product code with the C# compiler's syntax and semantic model, the AXAML files as XML, and
native sources, installer scripts and packaging metadata with the line scanners of the inventory.

### 9.1 What is counted

Product code is every file under `src/` except `src/ThirdParty/` and generated files (`*.g.cs`, `obj/`). Every
project there writes its compiler arguments, whether it owns a catalog or not (main plan §4.14, target 4), and
`check` fails with a named error for a project under `src/` that has no `csc.rsp`. In product code,
one **unconverted text** is counted for each
outermost expression that is a string literal, an interpolated string, a concatenation or a `StringBuilder` chain
within one statement, when:

1. it contains a word (two or more consecutive letters), or a letter together with an interpolated value or a
   format item (`$"{seconds:0} s"`, `… {bytes:N0} B`), and
2. it does not stand at a technical position (§9.3), and
3. its statement does not carry a marker (§9.4).

A text is counted whatever the inventory's classifier thinks it is: the 4,991 short strings that EX1 could not
classify are counted until a package converts them or shows that their position is technical.

### 9.2 Rules

A finding of any rule is one count, reported with its rule ID. The rules A-02 to A-05 do not apply inside the
namespace `FileCat.Core.Localization`: that is where text is formatted, and where the two sanctioned
comparisons of typed input with a catalog word live (`CatalogNames.Matches`, `TypedWords.Matches`; §5.1).

| Rule | Forbidden | Why |
|---|---|---|
| A-01 | An unconverted text (§9.1) | The catalog is the only source of text |
| A-02 | Comparing, searching or cutting a value that is the result of an accessor, of `LocalizedText.ToString`, of a `Fmt` function or of a member marked `[DisplayText]`, or a `LocalizedText` itself (equality between two `LocalizedText` values is allowed: main plan §4.3): `==`, `!=`, `Equals`, `is` and `switch` patterns, `Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `Replace`, `Split`, `Substring`, ranges, `Trim` with arguments, regular expressions | Logic never reads text (§5) |
| A-03 | Changing the case of such a value, or padding it with `PadLeft` or `PadRight` | C-14 |
| A-04 | Joining such a value with another one or with a literal that holds a letter, by `+`, interpolation, `Concat`, `Join` or `Append`, outside the `Fmt` joiners | No sentence from parts (§3.3) |
| A-05 | Formatting a number, date or time span for people outside `Fmt` and placeholders: `ToString` with a format or provider, or an interpolation format clause, whose result reaches a text sink or an accessor argument of type `text`, `name` or `code`. Not reported: a stamp, that is a date or number formatted with `CultureInfo.InvariantCulture` and a constant pattern, which is an identifier and is passed as a `code` value (a proposed file name's time stamp, an ISO 8601 time in a report) | One formatting engine (decision D-L10) |
| A-06 | Assigning `CultureInfo.CurrentCulture`, `CurrentUICulture` or their `DefaultThread…` forms outside `FileCat.Core.Localization` and test code; reading `CurrentUICulture` outside it; calling `Loc.UseForTest` in product code; calling `Loc.LanguageScope` or `Loc.EnglishScope` in a member that the lists `languageScopeSites` and `englishScopeSites` of `positions.json` do not name (§9.5) | Decision D-L07; the language is fixed for a process |
| A-07 | A string accessor, or any `string` that came from one, as the message argument of an exception's constructor; and `Fault.New<T>` for a type `T` that has no accessible constructor taking `(string)` or `(string, Exception)` | The exception would lose its message reference (main plan §4.3); use `Fault` |
| A-12 | Any other exception construction in product code with a message argument that is not built by `Fault` and is not a position P-03 argument: a message taken from another exception (`new X(other.Message, other)`), from a problem record or from a variable | The same; rule C-10 item 7 |
| A-13 | An accessor call, a `Fmt` call or `LocalizedText.ToString` in a `static` field initializer, a static constructor, a `const` or a default parameter value, also inside a function that such a place hands to LINQ or to a method of a collection | The text would be rendered once, before the language is final and outside every test override (rule C-01a) |
| A-14 | In `FileCat.Terminal`: the `string` result of an accessor, or a `string` that came from one, as an argument of `TerminalFrame.Put`, a status or notice member, or `FitKeys` | The terminal needs the `LocalizedText` (main plan §4.2) |
| A-15 | Using a type of another assembly's `*.Messages` namespace, except a `…Catalog` class in an entry point | An assembly words its own text (decision D-L05) |
| A-16 | A builder of an English document (the list `englishDocuments` of `positions.json`) with a parameter, or reading a member, marked `[DisplayText]` | Main plan §4.12.2, rule R2a |
| A-17 | A `KeyChord` in an interpolation, a concatenation or a `string.Join`, and a call of its `ToString()` | Its `ToString` is the stored form (main plan §4.16.3); use `KeyNames.Display`, and `ToInvariantString()` where the stored form is meant |
| A-18 | Text that leaves the screen past its one gate (added by packages L-C7 and L-C10): a call of `IClipboard.SetTextAsync` outside `src/FileCat.App/Services/TextClipboard.cs`; and a call of a write member of `Console`, `Console.Out` or `Console.Error` whose argument is an accessor's result or the rendering of a `LocalizedText`, outside `ConsoleText` and the worker members of §9.5 | Isolates must not reach the clipboard (`RIGHT_TO_LEFT.md` §5.6), and console text needs the language and encoding rules of `UI_AND_PLATFORMS.md` §5.7 |
| A-08 | A rendered string where English is required: an argument of `AppLog`, `TraceCheckpoints.Record`, `JobJournal.Note`, the message of `JobJournal.Done`, or `Notify`, that is an accessor's `string` result, a `LocalizedText.Rendered` value or `exception.Message` (a notification takes the `…Text` form of an accessor; main plan §4.12.3); and an exception object that is passed whole or interpolated into a log, trace or crash text (use `Fault.EnglishDetails`) | Logs and stored forms are English (main plan §4.12) |
| A-09 | Escaping twice: an accessor result passed to `Formatters.SafeName`, `DisplayNameEscaping.Escape`, `TerminalText.Evidence`, `NameEvidence` or `PathEvidence`; or one of these applied to a value that is then passed to a `name`, `path` or `text` placeholder | The formatter escapes (main plan §4.5) |
| A-10 | A literal text in the AXAML attributes of C-13 | C-13 |
| A-11 | Prose literals in native sources (`MessageBoxW`, `fwprintf`, `fprintf`, `Refuse(`, `refuse(` arguments), in the installer scripts' `[Tasks]`, `[Run]`, `[Icons]`, `[Messages]` and `[Code]` sections, and in the packaging files that `system` generates | C-18 |

**How far a value is followed.** Where a rule speaks of a value that "came from" an accessor or "reaches" a
sink (A-02, A-05, A-07, A-08, A-09, A-14), the analyzer follows it inside one method only: through the local
variables it is assigned to, and through conditional (`?:`), null-coalescing, parenthesized and `await`
expressions and `switch` expressions whose arms produce it. It does not follow a value into a field, a
property, a parameter of another method or a return value; a member that hands display text on is marked
`[DisplayText]`, and that mark is what the rules see on the other side. `AnalyzerTests` has one fixture per
rule for the direct use and one for the use through a local variable.

As built by package L-A7: a finding of A-05 or A-08 stands at the line where the value reaches the sink. A-08
looks at notifications only where a method named `Notify` takes the text; a log call that takes the exception
object itself, as `AppLog.Error(message, exception)` does, writes the English message and is no finding. `nameof(…)` as an exception's message is position P-03, not a finding of A-12.

`[DisplayText]` (`FileCat.Core.Localization.DisplayTextAttribute`, on a method, property, field or parameter) marks
a `string` that holds rendered text but does not come straight from an accessor, for example `Job.Title`. The
conversion adds it where a text-producing member keeps returning `string`.

### 9.3 Technical positions

A literal at one of these positions is not counted. The list is closed: a new kind of position is added by changing
this table and the tool together, in a reviewed change.

| ID | Position |
|---|---|
| P-01 | An attribute argument |
| P-02 | The message template of a logging or diagnostic call: `AppLog.*`, `TraceCheckpoints.Record`, `Debug.*`, `Trace.*`, an `EventSource` method, `JobJournal.Note`, the message of `JobJournal.Done`, `Console.Error` in a worker role (the worker entry points listed in main plan §4.16) |
| P-03 | `nameof`, the `paramName` argument of an argument exception, the argument of `ObjectDisposedException`, `ArgumentNullException.ThrowIfNull` and its relatives |
| P-04 | An operand of a comparison, a `case` label, a pattern or a dictionary or indexer key, when the other operand is not display text (A-02 decides that) |
| P-05 | A format, picture or pattern argument: `ToString(format)`, `ParseExact`, `string.Format`'s first argument when it holds no letter outside format items, a `[StringSyntax]` parameter |
| P-06 | A path, file name, extension, glob, Registry path, URI, environment variable name, command-line option or shell command: a `string` parameter whose name is in the list `technicalParameters` of `positions.json`, and any argument of a member of a type in its list `technicalApis` (§9.5 has both lists), or of a call that adds to a collection which such a member holds (`ProcessStartInfo.ArgumentList`) |
| P-07 | A JSON, XML, INI or HTTP name: property names, element and attribute names, header names, MIME types |
| P-08 | A resource key, style class, control name, property name or binding path of Avalonia or Terminal.Gui |
| P-09 | A regular expression |
| P-10 | A text without a word (symbols, punctuation, glyphs, digits), unless it is joined to display text (A-04) |
| P-11 | The initializer of a `const` or `static readonly` field of a class marked `[Tokens]` (`CommandIds`, the token classes the conversion creates for settings tokens and field keys) |
| P-12 | P/Invoke and COM: library and entry-point names, GUIDs, ProgIDs, window class names |
| P-13 | An encoding, culture, time-zone, algorithm or provider name passed to an API that takes one |
| P-14 | An entry of a table marked `[FormatIdentifiers]`: names that a file format, protocol or operating-system API defines and that FileCat shows as they are (section, flag, machine, load-command and tag names) |
| P-15 | Attribute letters and permission letters of a standard notation (`RHSACELPO`, `rwx`, `drwxr-xr-x`) |
| P-16 | A parameter, field, property or return value marked `[Technical]` (`FileCat.Core.Localization.TechnicalAttribute`): a token, key or identifier by declaration |
| P-17 | The stored form of a record: the literal carries the marker `// l10n: stored-form (<reason>)` (§9.4) |
| P-18 | The kind tags of the Size column (`<UP>`, `<DIR>`, `<LINK>`, `<SHARE>`, `<KEY>`) in `Formatters.SizeCell` and the terminal's listing code |
| P-19 | The format strings of filecat-tui's two date columns (`"MMM dd HH:mm"`, `"MMM dd  yyyy"`, `"MMM dd"`, `"HH:mm"`, `"yyyy"` in `LocalTerminalSession.Listing.cs` and `Facts.cs`), written with the invariant culture |

### 9.4 Markers

A statement that holds a text which is technical for a reason no position expresses carries a comment on its own
line directly above it, or at the end of its line:

- `// l10n: technical (<reason>)`: an identifier, another program's literal (T-30, T-49), the system's or another program's own message as the whole message of an exception (§3.10 item 7), or a failure text of the localization runtime itself (main plan §4.7.6).
- `// l10n: stored-form (<reason>)`: English kept on purpose in a stored record (main plan §4.12).
- `// l10n: same-process (<reason>)`: two rendered texts compared inside one process (T-60), or a shown text searched for the words a person typed (the command search, the terminal's filter, the help search).
- `// l10n-file: technical (<reason>)`, in the first ten lines of a file: the whole file is tooling that users
  never see (main plan §4.15). It counts as one marker.

- `// l10n: pending (removed by <package>)` on the declaration of a helper of §4 that outlives the conversion of
  its own file: the declaration is skipped. None may be left at the Stage B close-out.

The reason is at least three words. `check` counts markers per project and kind and lists them with `--markers`.

In a file that is not C# the marker has the comment form of the file and stands on the line before the element
or statement: `<!-- l10n: technical (<reason>) -->` in AXAML and in XML files (the metainfo file, the policy),
`; l10n: technical (<reason>)` in an Inno Setup script, `# l10n: technical (<reason>)` in a desktop entry or a
shell script, `// l10n: …` or `/* l10n: … */` in C and C++ sources. The file marker `l10n-file` is allowed in
C and C++ sources too: the three native files that stay English by main plan §4.15 (`consent.c`, `broker.c`,
`archive-worker-launcher.c`) carry it, one marker each.

**Which way out for a string that is not a text.** A string is a text when it reaches a text sink (§9.5) and a
person reads it as words of English; otherwise it is technical, and exactly one of these applies, tried in
this order: (1) it stands at a position of §9.3: nothing to do; (2) it is one of a closed set of values that
code stores or compares (a settings value, an operation code): a `const` of a class marked `[Tokens]`; (3) it
is a name that a format, protocol or operating-system API defines and FileCat shows as it is: an entry of a
field, property or `switch`-holding member marked `[FormatIdentifiers]` (a table that mixes such names with
English words is divided: the words become messages); (4) a parameter, field, property or return value carries
such strings by its meaning: `[Technical]` on the declaration; (5) none of these: a marker on the statement.
The stop condition "a text cannot reach zero without a new technical position" (main plan §7.3) is for the
case where more than twenty statements of one part would need the marker of (5) for one and the same reason:
that reason is then a missing position, and the table of §9.3 changes by a plan revision, not by twenty markers.

### 9.5 `positions.json`: how the positions and sinks are recognized

`eng/localization/positions.json` (package L-A7) holds every list that the analyzer and the rewriter decide
with. A member pattern is a fully qualified name with `*` for any member of a type or any type of a namespace
(`System.IO.Path.*`, `System.Text.Json.*`); `#<parameter>` narrows it to one parameter. The first content is
what the EX1 scan used [EX1: the classifier's lists], so that the analyzer's first counts can be compared with
EX1's.

```json
{ "version": 1,
  "logging": [ "FileCat.Core.Diagnostics.AppLog.*", "FileCat.Core.Diagnostics.TraceCheckpoints.*",
               "System.Diagnostics.Debug.*", "System.Diagnostics.Trace.*", "System.Diagnostics.Debugger.*",
               "System.Diagnostics.Activity.*", "FileCat.Core.Jobs.JobJournal.Note", "FileCat.Core.Jobs.JobJournal.Done#message" ],
  "workerFiles": [ "src/FileCat.ArchiveWorker/**", "src/FileCat.ShellHost/**",
                   "src/FileCat.Terminal.WindowsHost/WindowsArchiveWorkerEntry.cs" ],
  "workerMembers": [ ],
  "terminalSinks": [ ],
  "templates": [ ],
  "formatParameters": [ "format", "formats" ],
  "technicalParameters": [ "paramName", "propertyName", "variable", "utf8PropertyName", "selector", "cultureName", … ],
  "technicalApis": [ "System.IO.Path.*", "System.IO.File.*", "System.IO.Directory.*", … ],
  "keyMethods": [ "ContainsKey", "TryGetValue", … ],
  "uiKeyProperties": [ "Classes", "Name", "SizeKey", "Tag", "FontFamily", "Background", "Foreground", "Data", "Fill", "Stroke" ],
  "sinks": [ { "member": "Avalonia.Controls.ToolTip.SetTip#value", "role": "tooltip" } ],
  "englishDocuments": [ ],
  "englishScopeSites": [ ],
  "languageScopeSites": [ ] }
```

| Position | Recognized as |
|---|---|
| P-02 | An argument of a member that a `logging` pattern matches, or of a method of a type derived from `System.Diagnostics.Tracing.EventSource`; an argument of `System.Console.Error.*` or `System.Console.Out.*` in a file that a `workerFiles` glob matches or inside a member that `workerMembers` names. A worker role that lives in a front end's file (the picture worker, the context-menu host and the archive worker modes of `FileCat.exe` and `filecat-tui`: the members that `WorkerRoles.Is` dispatches to) is named in `workerMembers` by the package that owns the file, L-B9 or L-B12 |
| P-04 | By syntax: an operand of `==`, `!=`, `is`; a `case` label; a pattern; the governing expression's counterpart in a `switch`; the key of an indexer or of a collection initializer; and an argument of a method whose name is in `keyMethods` for a parameter named `key`, `propertyName`, `name`, `variable`, `utf8PropertyName`, `op`, `names`, `fields`, `selector` or `localName` |
| P-05 | An argument for a parameter whose name is in `formatParameters` of `ToString`, `TryFormat`, `string.Format`, `System.Text.CompositeFormat.Parse` and of any member of `System.Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` and the numeric types; an argument of `ParseExact` and `TryParseExact`; an argument for a parameter with `[StringSyntax]`. `string.Format`'s first argument counts only when it holds no letter outside its format items |
| P-06 | A `string` argument for a parameter whose name is in `technicalParameters`: `paramName`, `propertyName`, `variable`, `utf8PropertyName`, `selector`, `cultureName`, `encodingName`, `dllName`, `libraryName`, `typeName`, `methodName`, `pattern`, `oldValue`, `fileName`, `extension`, `extensions`, `uriString`, `scheme`, `contentType`, `mediaType`, `key`, `code`, `id`, `Id`, `commandId`, `op`, `gestures`, `chord`, `Key`, `KeyText`, `Result`, `Color`, `Path`, `path`, `ValueLong`, `LongFlags`, `Values`, `colors`, `s`, `cls`, `edge`, `deviceKey`, `Family`, `Flags`, `arguments`, `arg`, `argument`, `option`, `verb`, `names`, `fields`; and any argument of a member that a `technicalApis` pattern matches: `System.IO.Path.*`, `System.IO.File.*`, `System.IO.Directory.*`, `System.IO.FileInfo.*`, `System.IO.DirectoryInfo.*`, `System.Environment.*`, `System.Diagnostics.Process.*`, `System.Diagnostics.ProcessStartInfo.*`, `Microsoft.Win32.Registry.*`, `Microsoft.Win32.RegistryKey.*`, `System.Uri.*`, `System.Reflection.*`, `System.Type.*` |
| P-07 | Any argument of a member of `System.Text.Json.*`, `System.Xml.*`, `System.Net.Http.Headers.*`, `System.Net.Mime.*` (these four patterns are part of `technicalApis`), and the `keyMethods` rule of P-04 |
| P-08 | A value assigned to a property whose name is in `uiKeyProperties`; an argument of `SetAutomationId`, of a static `Parse` method of a type in `Avalonia.*`, of `FindResource`, `TryFindResource`, `GetResourceObservable`, of a constructor of `Avalonia.Data.Binding`, and the name argument of an Avalonia property registration (`Register`, `RegisterAttached`, `RegisterDirect`) |
| P-09 | Any argument of a member of `System.Text.RegularExpressions.*` (a `[GeneratedRegex]` argument is P-01) |
| P-12 | Any argument of a member of `System.Runtime.InteropServices.*`, and the argument of a constructor of `System.Guid` (attribute arguments are P-01) |
| P-13 | Any argument of a member of `System.Text.Encoding.*`, `System.Globalization.*`, `System.TimeZoneInfo.*`, `System.Security.Cryptography.*` |

As built by package L-A7: `technicalParameters` leaves out `verb`, `names` and `s`, whose arguments are words for
people in several places of the product (211 texts), and `technicalApis` also has `Avalonia.Controls.ColumnDefinitions.*`
and `RowDefinitions.*`. In a member pattern `#return` stands for the value that a member returns.
The parameter of an accessor for a placeholder of type `code` carries `[Technical]`, so that an argument is at
position P-16.

The positions P-01, P-03, P-10, P-11 and P-14 to P-19 are recognized by syntax, by attribute or by marker, as
§9.3 states them, and need no list.

**Sinks** give a text its role (§2.3). Each row of the table of §2.3 is one or more entries of `sinks`: a member
pattern (with `#<parameter>` where only one parameter takes text) and the role. An exception's constructor, a
member that returns an exception and the two `Fault` factories are recognized by type, not by an entry. Package
L-A7 writes the entries with the report `inventory --sinks`: a member is a text sink when at least 3 literals
with prose (two words or more) go to it and they are at least 20 % of its literals, which is the rule EX1
learned its sinks by; assignments to the Avalonia text properties (`TextBlock.Text`, `ContentControl.Content`,
`TextBox.PlaceholderText`, the three `Header` properties, `Window.Title`, `MenuItem.Header`,
`NativeMenuItem.Header`, `PickerOptions.Title`) are sinks by definition. The package gives each sink that the
report finds the role of the row of §2.3 it belongs to; a sink that fits no row gets the role of the last two
rows, and the receipt lists those sinks. A text at a sink that no entry matches is still counted (rule A-01);
the rewriter gives it the role of the last two rows of §2.3 and lists it under "role by default" in its report.

**Terminal sinks** (rule A-14) are the members of `FileCat.Terminal` that put text on the screen: `TerminalFrame.Put`,
`FitKeys`, and the status and notice members of `LocalTerminalSession`. Package L-B12 writes their full names
into `terminalSinks`, taking them from the report `inventory --sinks` for the terminal's project, and gives each
a `LocalizedText` parameter or overload (main plan §4.2).

**Templates.** The checked-in English files that `system` reads as templates (the metainfo file in `eng/linux/` and the policy file `src/FileCat.Permissions.Linux/org.filecat.permissions.policy`) keep their English text: it is the
structure that the generated file is made from. Package L-B16 lists them in `templates`, and the scanner then
counts nothing in them. In return `SystemFilesTests.Template_text_equals_the_catalog` asserts that every
translated field of a template holds exactly the English text of its message, paired like this (for a policy `message`, the text before the fixed variable tail of main plan §4.10): in the metainfo file `summary` with `AppStream.Summary`, and the `p`, `li`, `keyword` and
`caption` elements, in document order, with `AppStream.Paragraph1`, `Paragraph2`, …, `Item1`, …, `Caption1`, …, and all `keyword` elements with the one message `AppStream.Keywords`, whose words are split at `;` (`UI_AND_PLATFORMS.md` §8.2); in the policy file the `description` and `message` of an action with `Policy.<Action>Description`
and `Policy.<Action>Message`, `<Action>` being the last part of the action's ID in PascalCase. The desktop entry is no template: its keys have the messages of their names in the area `DesktopEntry` (`GenericName`, `Comment`, `Keywords`; `Name` is no message), the script holds none of these lines from L-B16 on, and `SystemFilesTests` compares the generated English lines with the baseline's.

**Call sites of the two scopes** (rule A-06). `englishScopeSites` and `languageScopeSites` list members by full
name; a call of the scope in any other member is a finding. All three lists start empty, and whichever package
writes a call adds the member in the same commit, as a line of its receipt. The calls this plan foresees:
package L-B5, the capture sites of main plan §4.12.3 (the two calls in `MainViewModel.StorageHistory.cs` that
render the retained storage review, and the six places that save the report of a reviewed recovery) and their
builders in `englishDocuments` (main plan §4.12.2, rule R2a); package L-B6, the CSV writer of the Disk usage
report; package L-C1, the three members that render text of another language than the running one: the offer
card's view model, the restart prompt, and the terminal's offer notice (`languageScopeSites`). Console text
needs no scope: `ConsoleText` writes the English rendering itself where its table says English
(`UI_AND_PLATFORMS.md` §5.7).

**Files that are not C#** are read by line scanners, the same in `inventory` and in `check`:

| Files | What counts as a text (rules A-10 and A-11) |
|---|---|
| `*.axaml` under `src/` | The value of an attribute named `Text`, `Content`, `Header`, `Watermark`, `PlaceholderText`, `ToolTip.Tip`, `AutomationProperties.Name`, `AutomationProperties.HelpText`, `Title`, `Label` or `Description` (with any XML prefix), and the `Value` of a `Setter` whose `Property` has one of these names (package L-C7), that is not empty, does not start with `{` and holds a letter |
| `*.c`, `*.cpp`, `*.h`, `*.m`, `*.mm` under `src/` outside `src/ThirdParty/` | A string literal (plain, `L`, `u8` or `u`) with two words or more that is an argument of `MessageBoxW`, `MessageBoxA`, `fwprintf`, `fprintf`, `wprintf`, `printf`, `Refuse` or `refuse`, also when the call spans several lines; adjacent literals are one text. Lines of `#include` and comments are skipped |
| `eng/installer/*.iss` | In `[Tasks]`, `[Run]`, `[Icons]`, `[Components]` and `[Types]`: the values of `Description`, `GroupDescription`, `StatusMsg`, `Comment` and, in `[Icons]`, `Name`. In `[Messages]` and `[CustomMessages]`: every value. In `[Code]`: a single-quoted literal with two words or more. A value counts only for what is left of it when its `{cm:…}` references, its constants (`{app}`, `{autoprograms}`, `{#…}` and the like), its path separators and the do-not-translate terms are taken away: if a letter is left, it is a text. The `[Setup]` section is not scanned: its values are product names, versions and URLs |
| The Linux desktop entry, the AppStream metainfo file, the polkit policy, `Info.plist` and the winget manifests, where a script under `eng/` writes them or a file there holds them | The fields that `UI_AND_PLATFORMS.md` §8 and §9 list as translated (`GenericName`, `Comment`, `Keywords`; `summary`, `description`, `keyword`, `caption`; `description`, `message`; `ShortDescription`, `Description`, `Tags`). `Name`, `name`, the bundle's names and `PackageName` are product names and are not counted. A file listed in `templates` is skipped |

## 10. The ratchet

`eng/localization/ratchet.json`:

```json
{ "schema": 1,
  "converted": [ "part:L-B2a", "part:L-B2b" ],
  "projects": {
    "FileCat.Core": { "findings": 10959, "exemptions": 0 },
    "FileCat.App":  { "findings": 11588, "exemptions": 0 }
  } }
```

- **Only converted parts are enforced.** `converted` lists every part that a conversion package has finished: an
  entry is `part:<ID>`, which the tool resolves to the part's files through `parts.json` (a part of "the other
  files" of a folder is exactly the files that the `areas` rows give it, so its entry never reaches the files of
  a part that is not converted yet), or a file glob. For files that match, the number of findings must be zero, and CI fails
  otherwise. For every other file the job prints the count and never fails: a fix branch that adds an English
  literal to a file nobody has converted yet merges as before, and the literal is converted with its file. This
  is what lets the ratchet land in Stage A without stopping other work (decision D-L27).
- `findings` per project is a record for people (how much is left), written by `ratchet --update`; it is not a
  limit. The numbers above only show the shape.
- `exemptions` is the number of markers (§9.4) plus the uses of `[Technical]`, `[Tokens]` and `[FormatIdentifiers]`
  in the project. This number is a limit: CI fails when it is above the record. Raising it is a hand edit of the
  file in a merge request that names each new marker or attribute and its reason; that is the review of the
  exception. The tool never raises it.
- A conversion package adds its parts' globs to `converted` and runs `ratchet --update`, in the commit that brings
  those files to zero. Markers and attributes for technical literals are written by the conversion package
  that owns the file, never by L-A7: L-A7's first record has the exemptions that `check --counts` finds on its commit (the markers in Stage A's own files, such as the runtime's failure texts), and each package raises the number by hand for the markers and attributes that its receipt lists.
- CI runs `filecat-l10n ratchet` in the job `localization` of every pull request and of every push.
- **One configuration.** Counts are defined for the Release configuration, from the compiler arguments that the
  build wrote (main plan §4.14, target 4). The first line of a `csc.rsp` is a comment that the target writes,
  `# Configuration=<value>`; `check` and `ratchet --update` refuse a file whose value is not `Release`. Nothing
  else in a build changes a count: test languages and the English-only switch change embedded resources, not
  source files, and FileCat's projects compile the same files on every system: no project file under `src/` has
  a conditional `Compile` item, and the one conditional property group (`FileCatFastNtfsQualification`) is off
  unless a build sets it [code: the project files at the baseline]. `AnalyzerTests` asserts equal counts on Windows and Linux for its fixture
  project, and package L-A7's receipt compares the whole repository's `counts.json` from the workstation with
  the one of the Linux job; a difference is a stop condition of that package.
- `ratchet --update` lowers `findings` and adds a project that the record does not know; it raises neither number.
- Merging: `converted` is a list with one glob per line; a conflict is resolved by taking both sides' lines
  (`ratchet --merge <file>` does it for a record written to a file). If
  the merged tree then has a finding in a converted file (the other branch brought a new literal into it),
  `rewrite --changed` converts it before the merge request can pass.
- The Stage B close-out replaces the list by three entries: `"src/**"`, `"eng/installer/**"` and `"scanned"`, which stands for every file outside `src/` that a line scanner of §9.5 reads. From then on any new literal fails CI at once. The texts outside C# and AXAML are counted under three entries of `projects` that are not .NET projects: `FileCat.Native`, `FileCat.Setup` and
  `FileCat.System`, the components their messages belong to.
- A new project under `src/` is counted from its first build; after the close-out it is covered by `src/**`.
- Before package L-A7 commits the first record, it reports how many literals the analyzer counts that EX1 had
  classed as technical by their shape (EX1 found 23,635 technical strings, and the analyzer allows positions, not
  shapes). The package's receipt holds the number per project and position; if more than 500 literals need a
  marker, L-A7 stops for a plan revision of §9.3 instead of writing markers.
