# FileCat localization: catalog format

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It fixes the files that hold FileCat's text, their
schemas, the rules a build applies to them, and how a change to an English text marks its translations for review.
Everything here is normative unless a paragraph says "Reason" or "Example".

Terms: a **component** is one unit that owns messages (an assembly, the native programs, the installers, or the
operating-system files). An **area** is one source file of a component's messages. A **variant** is one text of a
message: its only text, or one text per plural category, per selector value, or per width step.

## 1. The four kinds of file

| Kind | Path | Who edits it | Role |
|---|---|---|---|
| Source catalog | `src/<Project>/Messages/<Area>.messages.json` (for components outside `src/`: `eng/localization/messages/<Component>/<Area>.messages.json`) | Developers, through code review | The single source of English text and of every message's metadata |
| Translation file | `lang/<language>/<Component>/<Area>.po` | Translators and reviewers, with any PO editor; the drafting workflow | One language's text for one area |
| Registration list | `lang/languages.json` | Maintainers | The languages FileCat builds, with their direction, plural rule, state and matching tags. The build compiles it, with the pinned CLDR plural rules (`eng/localization/cldr/plurals.json`), into the resource `FileCat.Languages` of `FileCat.Core.dll` |
| Compiled catalog | `obj/…/<Component>.<language>.fcat`, embedded into the component's assembly as the manifest resource `FileCat.Catalog.<language>` | Nobody: the build writes it | What the running program reads |

Generated C# accessors (`src/<Project>/Messages/<Area>.g.cs`, checked in, and `MessageIndex.g.cs`, which the build
writes into the intermediate folder), native tables,
installer message files and operating-system files are outputs of the same tool; `UI_AND_PLATFORMS.md` and the main
plan §4 describe them.

All text files are UTF-8 without a byte-order mark, with LF line endings, in Unicode Normalization Form C.
The `.gitattributes` patterns that keep them so are listed once, in main plan §4.16.4 (work package L-A1).

## 2. Components

| Component | Source catalogs | Consumer |
|---|---|---|
| `FileCat.Core` | `src/FileCat.Core/Messages/` | `FileCat.Core.dll` |
| `FileCat.Application` | `src/FileCat.Application/Messages/` | `FileCat.Application.dll` |
| `FileCat.Archives` | `src/FileCat.Archives/Messages/` | `FileCat.Archives.dll`; and `FileCat.Archives.Writing.dll`, which links a subset of the same sources for the archive worker and holds the English catalog only (main plan §4.14) |
| `FileCat.Platform.Windows` | `src/FileCat.Platform.Windows/Messages/` | `FileCat.Platform.Windows.dll` |
| `FileCat.Remote` | `src/FileCat.Remote/Messages/` | `FileCat.Remote.dll` |
| `FileCat.Recovery` | `src/FileCat.Recovery/Messages/` | `FileCat.Recovery.dll` |
| `FileCat.App` | `src/FileCat.App/Messages/` | `FileCat.dll` (the desktop application) |
| `FileCat.Terminal` | `src/FileCat.Terminal/Messages/` | `FileCat.Terminal.dll` and its hosts |
| `FileCat.PrivilegedHost` | `src/FileCat.PrivilegedHost/Messages/` | `FileCat.PrivilegedHost.dll` |
| `FileCat.ShellHost` | `src/FileCat.ShellHost/Messages/` | `FileCat.ShellHost.dll` |
| `FileCat.Native` | `eng/localization/messages/FileCat.Native/` | The C and C++ programs, through generated tables (main plan §4.10) |
| `FileCat.Setup` | `eng/localization/messages/FileCat.Setup/` | The two Inno Setup scripts |
| `FileCat.System` | `eng/localization/messages/FileCat.System/` | Desktop entries, AppStream metainfo, the macOS bundle, the polkit policy, winget manifests |

`FileCat.Archives.Rar15` is no component. It stays an independent library under the LGPL that references no other part of
FileCat, its texts are English technical texts, and `FileCat.Archives` words its errors for people (owner's decision,
2026-12-22).

A component's **short name** is its name without the `FileCat.` prefix (`Core`, `App`, `Terminal`, `Platform.Windows`).

An area name is PascalCase ASCII, at most 40 characters, unique in its component. A work package that converts a
surface names the areas it creates (`CONVERSION_RULES.md` §8). An area file holds at most 1,500 messages; a larger area
is split by the conversion tool into `<Area>2`, `<Area>3`.

## 3. Message identity

- A message's **ID** is `<component short name>.<Area>.<Name>`, for example `Core.Jobs.DeletedItem`. `<Name>` is
  PascalCase ASCII (`[A-Z][A-Za-z0-9]*`), at most 48 characters (the conversion tool cuts a longer one,
  `CONVERSION_RULES.md` §2.2), unique in its area.
- A variant's ID is the message ID followed by its variant key (§5.4): `Core.Jobs.MovedToBin[trash]`,
  `Terminal.Viewer.Hints@2`.
- IDs are written once and never reused. A text whose meaning changes gets a new ID; a wording fix keeps its ID.
- IDs do not follow code. Moving or renaming a class does not change an ID. An area or name is renamed only with the
  tool's `rename` verb, which rewrites the source catalog, every translation file and every call site in one commit.
- Names are assigned by the conversion tool from the English text (`CONVERSION_RULES.md` §2.2), not by hand.
- A command's texts live in four areas of `FileCat.Core`, `CommandTitles`, `CommandKeyBar`, `CommandDescriptions`
  and `CommandKeywords`, under the name of the command's constant in `CommandIds`: `Core.CommandTitles.Copy` is the
  title of `file.copy`. Command IDs stay what they are and are never part of a translation file's text.
- A text that a design document cites by its own ID keeps that ID in the field `ref` (`"ref": "CAB-RO-01"`). The
  tool's `docs` verb regenerates the document's tables from the catalog (main plan §4.14).

## 4. Source catalog schema

A source catalog is one JSON object. Comments (`//`) and trailing commas are not allowed, so that any JSON tool reads
it. The schema file is `eng/localization/messages.schema.json` (JSON Schema 2020-12, written in L-A1); the tool
validates against the rules below, not against the schema file, which exists for editors. No schema library is
used anywhere: `SourceSchemaTests.Schema_file_lists_every_field_role_and_type` reads the schema file as plain
JSON and compares its property names and its enumerations of roles and placeholder types with the tool's own
lists, which is the one check that keeps the two in step.

`"messages": {}` is valid: `generate` then writes the class without members. A component may also have no area
file at all (every component but Core until its conversion): `compile` writes a catalog with no message for
each language, an index with the table and no constant, and the component's `…Catalog` class.

```json
{
  "component": "FileCat.Core",
  "area": "Jobs",
  "messages": {
    "DeletedItem": {
      "text": "Deleted “{name}”.",
      "args": { "name": "name" },
      "role": "status",
      "note": "Shown in the status line after one file or folder was deleted."
    }
  }
}
```

### 4.1 Message fields

| Field | Type | Required | Meaning |
|---|---|---|---|
| `text` | string, or object of variants (§5.4) | yes, unless `fit` is given | The English text |
| `fit` | array of 2 to 12 strings, or object of variants (§5.4) whose leaves are such arrays | instead of `text` | Width steps, widest first (§5.5) |
| `args` | object: placeholder name → type name or type object (§5.2) | when the text has placeholders | Types of the placeholders |
| `plural` | placeholder name | for a plural message | The `count` placeholder that selects the plural category |
| `select` | placeholder name | for a selector message | The `enum` placeholder that selects the variant |
| `role` | one of §4.2 | yes | What the text is in the interface |
| `note` | string, at most 400 characters, English | yes when the English text has fewer than four words (placeholders not counted), has a `text`, `msg` or `code` placeholder, starts with a lower-case letter, or is a `typedWord` | What a translator needs to know: where it shows, what a placeholder holds, what a word refers to |
| `max` | integer | no | Largest length in UTF-16 units after substitution with every placeholder at its largest (§8, V-09) |
| `cells` | integer | no | Largest width in terminal cells after substitution (§8, V-09) |
| `safety` | `true` | no | Safety-critical: a destructive confirmation, an elevation or permission warning, a recovery or overwrite warning (`TRANSLATION_GUIDE.md` §6.2 gives the test) |
| `mnemonics` | string, or array of strings | for a text with an access-key marker | The access-key group or groups (a text used in several menus or dialogs belongs to each): texts in one group need distinct access keys (§5.6) |
| `deferred` | `true` | no | The generator also emits the accessor that returns a `LocalizedText` (main plan §4.3). Implied for the roles `error` and `notification` |
| `ref` | string | no | The ID a design document uses for this text. Several messages may carry the same `ref` (a documented text that the conversion split into several messages) |
| `english` | `true` | no | The text is shown in English in every language (§9) |
| `sides` | `true` | no | The text names two things in the order of their places on the screen (the left and the right source of a comparison, joined by "↔"). The formatter keeps the whole text left to right in a right-to-left language, so that the first one stays at the left (`RIGHT_TO_LEFT.md` §5.4) |
| `quotes` | A list of message IDs | no | The text repeats each listed message's text as a name ("If you choose Replace…", "use “Remove from set”"). The converter writes the field with the note. Rule V-17 holds the English texts together; `draft export` gives a batch the quoted entries' present translations and puts a quoted entry into the batch of the first message that quotes it, or an earlier one; rule V-12 (d) holds the translations together |

No other field is allowed. Field order in a file is the order of this table.

### 4.2 Roles

`button`, `menuHeader`, `menuItem`, `commandTitle`, `commandDescription`, `keywords`, `keyBar`, `title`, `label`,
`column`, `choice`, `placeholderText`, `tooltip`, `status`, `notification`, `dialogBody`, `question`, `error`,
`report`, `inspectorLabel`, `inspectorValue`, `accessibleName`, `accessibleHelp`, `announcement`, `help`, `hint`,
`typedWord`, `proposedName`, `consoleHelp`, `installer`, `native`, `system`.

The role decides checks (§8) and conventions (capitalization and final punctuation per language, `TRANSLATION_GUIDE.md`
§4). `keywords` is a list: its text is words separated by `;`, and a translation may hold a different number of words.

## 5. Text syntax

### 5.1 Characters

A text is plain text. It has no markup except the brace forms of this section.

- `{` and `}` are reserved. A literal brace is written `{{` or `}}`.
- A line break is U+000A, written `\n` in JSON and PO. No other control character is allowed.
- No-break space (U+00A0) and narrow no-break space (U+202F) are allowed and are written as themselves.
- The characters of §8 V-07 are forbidden, in source and in translations. In particular **no bidirectional control
  character appears in any file**: direction is expressed with the directive of §5.3, which a reviewer can see.
- A text has no leading or trailing white space and no two consecutive spaces. Alignment is the layout's work.
  The one exception is a row of items for the terminal (role `hint`): its items are separated by runs of two or
  more spaces, kept as the source has them. A translation has the same number of items, and its *i*-th separator
  has as many spaces as the English step's *i*-th separator (V-08).

### 5.2 Placeholders

A placeholder is `{name}`: `name` matches `[a-z][A-Za-z0-9]{0,23}` and is declared in `args`. A text holds no format
specifier: how a value is written follows from its type and from `FORMATTING.md`, so that a translation can reorder
and repeat placeholders but cannot change what they show.

| Type | Accessor parameter | Written as | Treated as |
|---|---|---|---|
| `name` | `string` | A file, folder or member name: escaped by `DisplayNameEscaping`, shortened in the middle to `max` displayed units (default 80), isolated | Untrusted |
| `path` | `PathValue` | Raw path and explicit syntax, escaped and laid out by component under `FORMATTING.md` §9. | Untrusted |
| `text` | `string` | Any other outside text (a volume label, a server's reply, an operating-system message): escaped, shortened to `max` (default 256), isolated | Untrusted |
| `code` | `string` | A technical identifier FileCat itself supplies (an error code, a format name, a hash): verbatim, isolated left to right | Trusted, ASCII checked at run time (a value with a character outside U+0020 to U+007E is treated as `text`) |
| `msg` | `LocalizedText` | Another message, complete in itself (a sentence or a list item), rendered in the same language | Trusted |
| `count` | `long` | An integer count: digits by `FORMATTING.md` §2; selects the plural category when named in `plural` | Trusted |
| `number` | `double` or `long` | A number that is not a count of things (a version part, a ratio): `FORMATTING.md` §2 | Trusted |
| `ordinal` | `long` | A position starting at 1 ("data block 3"): written as a cardinal number, never selects a plural | Trusted |
| `size` | `long` (bytes) | A size with its unit, `FORMATTING.md` §4 | Trusted |
| `rate` | `double` (bytes per second) | A data rate, `FORMATTING.md` §5 | Trusted |
| `percent` | `double` (0 to 1) | A percentage, `FORMATTING.md` §3 | Trusted |
| `duration` | `TimeSpan` | A duration, `FORMATTING.md` §6 | Trusted |
| `timeLeft` | `TimeEstimate` | A range of time left, `FORMATTING.md` §6 | Trusted |
| `date`, `time`, `dateTime` | `DateTime` (local) | `FORMATTING.md` §7 | Trusted |
| `key` | none (the chord is fixed in `args`) or `KeyChord` | A key or chord in the language's key names, `FORMATTING.md` §11 | Trusted |
| `command` | none (the command ID is fixed in `args`) | The first chord bound to that command in the front end's key map (`Loc.CommandKeys`; without one, the command's first default chord), or the command's title when it has no key (`FORMATTING.md` §15) | Trusted |
| `enum` | the enum type named in `args` | Only as the `select` placeholder; never written into the text | Trusted |

A type object adds options: `{ "type": "name", "max": 40 }`, `{ "type": "size", "style": "exact" }`,
`{ "type": "key", "chord": "Escape" }`, `{ "type": "key", "chords": ["F10", "Ctrl+Q"] }`, `{ "type": "command", "id": "file.copy" }`,
`{ "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "macTrash", "trash"] }`,
`{ "type": "number", "style": "decimal1" }`. Every option and
its values are listed in `FORMATTING.md` with the type. `example` (a string) may be added to any type: translators
see it, the pseudo-languages use it, and V-09 measures with it when it is longer than the type's default sample.

A placeholder may occur more than once in a text. Every declared placeholder occurs at least once in the English
text, except the `select` placeholder.

**Enum types.** An `enum` type object names the C# enum (`of`) and lists the members the message has a text for
(`members`, required). A member's key is its C# name with the first character in lower case: `RecycleBin` is
`recycleBin`, `MacOS` is `macOS`. `members` may be a subset of the enum (a dialog that handles only `copy` and
`move` of a larger `JobKind`). A name the enum does not have fails the build: the generated accessor names the
member in C#, and the compiler refuses it. No tool reads a compiled product assembly for this (main plan §4.14).
A call with a member the message does not list is a programming error: a Debug build asserts, and a Release build renders the message's first variant and logs "Localization: l10n-missing-variant" with the message's ID once per message. The generated `switch` ends in `Loc.MissingVariant(table, index)`, which does both and returns 0 (main plan §4.2).

**Keys.** A `key` placeholder with a `chord` and a `command` placeholder with an `id` have no accessor parameter:
the catalog fixes what they show. `chords` (two to four chords) is for keys that are alternatives for one
action where the English text joins them with "or": the value is shown as a list of the key names joined by
the language's "or" pattern (`FORMATTING.md` §8.3), each distinct name once. A `key` placeholder without a `chord` is filled by the caller with a `KeyChord`
(a row whose key the code chooses at run time). A chord is written in its stored form (`KeyChord.ToInvariantString()`: `Ctrl+`, `Alt+`,
`Shift+`, `Meta+` in that order, then the key's stored name, such as `Shift+Meta+OemPeriod`); the tool refuses any other
spelling and names the right one (V-02).

**Examples shown to translators.** Where a placeholder has no `example`, the PO comment shows its type's standard
example: `name` "report.pdf"; `path` `C:\Work\report.pdf` (single backslashes); `text` "Backup"; `code` "0x80070005";
`count` 3; `number` 2.5; `ordinal` 3; `size` "1.5 MB"; `rate` "1.5 MB/s"; `percent` "45%" (the formatter writes
the sign and its spacing in the regional format); `duration` "2 min 30 s";
`timeLeft` "about 2 min"; `date` "2026-03-14"; `time` "14:05"; `dateTime` "2026-03-14 14:05"; `key` and `command`
the display name of their chord in the catalog's language; `msg` no example (its note says what it holds).

### 5.3 Direction directive

`{ltr:…}` and `{rtl:…}` wrap literal text that must keep its own direction inside text of the other direction, for
example `{ltr:C++}` in a Hebrew sentence. The content is literal text without braces. The compiler writes it as an
isolate (U+2066 or U+2067 before, U+2069 after). The directive is the only way direction formatting enters a catalog,
and V-07 rejects the characters themselves. `RIGHT_TO_LEFT.md` §5 says when a translator needs it.

A third directive, `{key:…}`, marks a key that the key model does not name and that a hint row writes as text: `{key:1-9}`, `{key:HJKL}`, `{key:Arrows}`. Its content is literal text, translated where it is a word. The frame writer treats it as a key segment, so an item that begins with it is laid out like its neighbours in a right-to-left row (`RIGHT_TO_LEFT.md` §7); rule V-08 requires it in the translation of its item, and rule V-12 (b) does not report its content.

### 5.4 Variants

A message has variants in three cases.

**Plural.** `"plural": "count"` names a `count` placeholder. In the source catalog `text` is an object with the keys
`one` and `other` (English's two cardinal categories). A translation has one text per integer category of its
language (§7.3).

```json
"RemovedFromResultSet": {
  "plural": "count",
  "text": {
    "one": "Removed {count} item from the result set. Nothing was deleted.",
    "other": "Removed {count} items from the result set. Nothing was deleted."
  },
  "args": { "count": "count" },
  "role": "notification"
}
```

Every message whose text shows a count and depends on it is a plural message, also where English happens to use
one wording for both categories; the two English texts are then equal. A message has at most one plural
placeholder.

A text that depends on a number **without showing it** ("This item cannot be recycled." and "These items cannot be
recycled.") is not a plural message, because a plural category is not a number: the category `one` of Russian
also covers 21, and a text without the number cannot be right for both. Such a message is a selector over
`OneOrMany` (`one`: exactly 1; `many`: any other number; new, `src/FileCat.Core/Localization/OneOrMany.cs`, with
`Count.OneOrMany(long)`), whose two texts mean exactly that in every language. A sentence with
two counts that each need agreement is split into two messages (`CONVERSION_RULES.md` §3.6).

**Selector.** `"select": "<placeholder>"` names an `enum` placeholder. `text` is an object with one key per member
that the placeholder's `members` lists (§5.2). Each value is a whole text. A selector message replaces a word or phrase that the code used to insert into a sentence.

```json
"DeleteDescription": {
  "select": "bin",
  "text": {
    "recycleBin": "Moves the marked items (or the one under the cursor) to the Recycle Bin; {permanent} deletes permanently.",
    "macTrash": "Moves the marked items (or the one under the cursor) to the Trash; {permanent} deletes permanently.",
    "trash": "Moves the marked items (or the one under the cursor) to the Trash; {permanent} deletes permanently."
  },
  "args": { "bin": { "type": "enum", "of": "FileCat.Core.Jobs.BinKind", "members": ["recycleBin", "macTrash", "trash"] },
            "permanent": { "type": "key", "chord": "Shift+Delete" } },
  "role": "commandDescription"
}
```

Two variants may have the same English text and still be two entries: `macTrash` and `trash` both read "the
Trash" in English, but macOS and the Linux desktops name the bin differently in other languages (Brazilian
Portuguese: "Lixo" and "Lixeira" [EX14]). A selector has a member for every case in which **some** language
needs another text, not only for the cases English tells apart.

**Selector and plural together.** `text` is an object by selector value whose values are objects by plural category.
A message has at most one selector and one plural placeholder, and at most 24 selector values times categories in
English; a larger product is split by the rule of `CONVERSION_RULES.md` §3.4.

**Variant keys.** The selector value in square brackets, then the plural category after a `#`:
`Core.Jobs.MovedItems[trash]#few`. A plain message has no key.

### 5.5 Width steps

`fit` gives a text in decreasing widths:

```json
"StayClearBack": {
  "fit": ["{enter} Stay here   {clear} Clear   {esc} Back to where it was", "{enter} Stay  {clear} Clear  {esc} Back"],
  "args": { "enter": { "type": "key", "chord": "Enter" }, "clear": { "type": "key", "chord": "Ctrl+U" },
            "esc": { "type": "key", "chord": "Escape" } },
  "role": "hint"
}
```

The terminal front end shows the first step that fits the row (`UI_AND_PLATFORMS.md` §5.2). A message with steps may
also have a selector and a plural: `fit` is then an object by selector value and plural category, as `text` would
be (§5.4), and each leaf is the array of steps (the deletion review's rows differ by the bin's kind and by a
count). The role is `hint` when the steps are rows of keys and labels, and otherwise the role of the place the
text stands in (a sentence in two widths is a `status` or a `dialogBody` with steps).

A translation has as many steps as the source. Step *k* uses the placeholders of the source's step *k*, and in the
role `hint` it has as many items. Each step is no wider than the one before it.

**The width of the last step.** It is meant to be at most 59 cells, or as wide as the English last step where
that is wider: the row then fits the narrowest terminal that shows pages, which has 60 columns, and names every
key there, as the English row does. A wider last step is a warning in a draft. In a reviewed entry it is an error
unless the entry carries the translator comment `# Width exception: <reason>`: the drafter or the reviewer has
then decided, and says why, that shorter words would be worse than a shorter row (a drafting result sets it
with the member `widthException`, `CONVERSION_RULES.md` §8.6; a reviewer confirms the exception or shortens
the row). In a terminal that is narrower than such a row, filecat-tui
keeps the way out and as many of the row's other items, from the left, as fit (`UI_AND_PLATFORMS.md` §5.2); the
keys it does not name still work and are listed in Help (known limitation K-14 of the main plan). `stats` lists
every exception with the row's width, so a release knows how many rows lose items at 60 and at 80 columns.

Widths are measured as rule V-09 says: a `key` with a fixed chord and a `command` count with the name that
filecat-tui shows for their chord in the catalog's language (`FORMATTING.md` §11.1: the English names of the named
keys in every first-wave language, and the arrow symbols outside English), so key names add nothing to a
translated row. The glossary may give a term a short form for rows (`GLOSSARY.md` §1). The pilot's numbers are in
`EXPERIMENTS.md` EX14: in the languages drafted first, one of the 33 sampled rows, a row of six labels, was wider
than the limit (72 to 85 cells against 60 in English).

The steps' variant keys are `@1`, `@2`, … after the selector and plural parts:
`Terminal.Operations.ReviewRow[trash]#few@2`. In a translation file each step is its own entry
(`msgctxt` `…ReviewRow[trash]@2`), and for a plural message each of those entries is a plural entry.

### 5.6 Access keys

In the roles `menuHeader`, `menuItem`, `button`, `choice` and `label` an underscore marks the access key: `_File`.
A literal underscore is `__`. A text has at most one marker. Texts that share a `mnemonics` group (for example
`mainMenu`, `mainMenu.file`, or a dialog's ID) need distinct access keys within one language (V-10).
`UI_AND_PLATFORMS.md` §3 gives each language's convention (which letters, and the parenthesized Latin letter for
Chinese).

## 6. Translation files (gettext PO)

Reason for PO: Poedit, Weblate and Crowdin all read and write it (`SOURCES.md` §5); it has a context field for the
ID, a place for notes, plural forms, a flag for "needs review" and a field for the previous source text.

### 6.1 Header

```
msgid ""
msgstr ""
"Project-Id-Version: FileCat\n"
"Language: de\n"
"MIME-Version: 1.0\n"
"Content-Type: text/plain; charset=UTF-8\n"
"Content-Transfer-Encoding: 8bit\n"
"Plural-Forms: nplurals=2; plural=(n != 1);\n"
"X-FileCat-Component: FileCat.Core\n"
"X-FileCat-Area: Jobs\n"
"X-Generator: filecat-l10n 1\n"
```

`Language` is the language's `posix` name from the registration list (`de`, `pt_BR`, `zh_CN`, `he`). `Plural-Forms` is the language's
registry field `poPluralForms` (§7.3), written as it stands there. The tool writes the header; a translator's tool may add its own `X-` and `Last-Translator`
fields, and the tool keeps `Last-Translator` and `Language-Team` and drops every other field it does not write
(dates and tool versions make diffs noisy). There is no `POT-Creation-Date` and no `PO-Revision-Date`.

### 6.2 Entries

One entry per variant that has no plural, and one plural entry per (message, selector value) that has one.

```
#. Shown in the status line after one file or folder was deleted.
#. {name}: a file or folder name, for example "report.pdf".
#. Role: status
#, python-brace-format
msgctxt "Core.Jobs.DeletedItem"
msgid "Deleted “{name}”."
msgstr "„{name}“ wurde gelöscht."
```

- `msgctxt` is the variant's ID without the plural suffix. It is the entry's identity.
- `msgid` is the English text of that variant (for a plural entry: the `one` text; `msgid_plural` is the `other`
  text).
- Extracted comments (`#.`), written by the tool in this order, each on one line (comments are not wrapped): the
  `note`; one line per placeholder with its type and example, and on the plural placeholder's line the words
  "selects the plural form"; `Role: <role>`; `Maximum length: <n> characters` or `Maximum width: <n> cells` (for the last
  width step: its limit by §5.5; for a step between the first and the last: `Not wider than step <n-1>`; the first
  step has no limit); `Safety-critical: review first`; `Access keys must be unique in group
  <group>` (once per group); `Shorter text for a narrow row (step n of m)`.
- Flags (`#,`): `python-brace-format` on every entry that has a placeholder (editors then highlight and check the
  braces; FileCat's own V-04 is the rule that binds); `fuzzy` as in §6.3; `max-length:<n>` when `max` is set.
- Translator comments (`# `) belong to the translator and the drafting workflow. The tool keeps them. The drafting
  workflow writes `# Machine draft: <model>, <date>, glossary <revision>` on every entry it drafts
  (`TRANSLATION_GUIDE.md` §7); the glossary revision is the first 12 hexadecimal digits of the SHA-256 of
  `lang/glossary.json`. Four comments are read by the validator: `# Draft note: <text>` (a remark of the drafting
  workflow, shown in `stats`), `# Glossary exception: <term id>` (V-12), `# Same as English` (V-16) and
  `# Width exception: <reason>` (V-09, §5.5). A comment
  on a message with several entries is written on each of them.
- References (`#:`) are not written: IDs are stable and file positions are not.
- Entries are sorted by `msgctxt` (ordinal). **Lines are never wrapped** (the form `msgcat --no-wrap` writes): a
  `msgid`, `msgid_plural` or `msgstr` stands on one line, except that a text with a line break is written as an
  empty first string followed by one string per line of the text, each ending with its `\n`. `sync` rewrites a
  file that an editor wrapped otherwise, so a file in the repository always has this form (Weblate and Poedit
  can be set to it; a contribution in another wrapping is normalized by `sync` before it is merged).
- An entry whose message was removed from the source becomes obsolete (`#~`) at the next `sync`. Obsolete entries
  are never compiled. When a message with the same ID and the same English text returns, `sync` makes its
  obsolete entry current again, with its state. `sync --drop-obsolete` removes every obsolete entry; a maintainer
  runs it once after each feature release is published (the maintainers' section of `docs/TRANSLATING.md`;
  main plan §7.5.5), so an entry survives at least until the release after the one that removed its message.

### 6.3 States

| State | In the file | Compiled as | Meaning |
|---|---|---|---|
| Missing | no entry, or an empty `msgstr` | English (state 3) | Not translated |
| Draft | `msgstr` filled, flag `fuzzy`, no `#|` line | the translation (state 1) | A machine draft, or a human draft, that no reviewer has approved |
| Needs review | `msgstr` filled, flag `fuzzy`, a `#| msgid` line with the previous English text | the translation (state 2) | Was reviewed; the English text changed since |
| Reviewed | `msgstr` filled, no `fuzzy` flag, and a matching row in the review ledger (§6.4) | the translation (state 0) | A native-speaking reviewer approved exactly this text for exactly this English text |

A message with several entries (variants, plural forms, steps) has the lowest state of its entries, in the order
Missing, Needs review, Draft, Reviewed; `stats` and the ship criteria count messages by that state.

Reason: every PO editor shows `fuzzy` entries as "needs work" and clears the flag when the reviewer accepts the
entry, so the reviewer's ordinary action is the approval. gettext's own `msgfmt` would leave fuzzy entries out;
FileCat's compiler includes them, because a Preview language ships drafts.

### 6.4 Review ledger

`lang/<language>/REVIEW.tsv` has one line per reviewed entry of the language's PO files. The file is UTF-8 with
LF, has no header line, and is sorted by its first column (ordinal). The columns, separated by one tab:

| # | Column | Form |
|---|---|---|
| 1 | The entry | Its `msgctxt` |
| 2 | Source fingerprint | The canonical source-contract fingerprint used by `draft export` (`CONVERSION_RULES.md` §8.6), including the role and safety metadata. The entry ID is in field 1. |
| 3 | Translation fingerprint | The same canonical fingerprint of the ordered translated forms used by `secondpass export` (`TRANSLATION_GUIDE.md` §7.5). |
| 4 | Reviewer | The reviewer's handle |
| 5 | Date | `YYYY-MM-DD` (UTC) |
| 6 | Merge request | The reference given with `--mr`, without a tab |
| 7 | Note | Empty, or `carried by <handle> <YYYY-MM-DD>` |

`filecat-l10n review record --language <id> --reviewer <handle> --mr <reference> [--date <YYYY-MM-DD>] [--base
<commit>]` writes the lines; a maintainer runs it when merging a reviewer's change. It takes every entry of the
language that has a non-empty `msgstr` and no `fuzzy` flag, has no ledger line whose two fingerprints match,
and differs from its version in `--base` (default: the merge base with `main`), so that it records exactly what
the change un-fuzzied. A new line replaces the entry's old one. The date defaults to the day of the run. **It
is run on the reviewer's branch before the merge**: the maintainer adds the ledger as one more commit to the
merge request, so the review and its record arrive together (after the merge the default base would equal the
merged state and nothing would be recorded). The verb writes no line for an entry that would have a finding
of level error as a Reviewed entry (V-09 and V-11 are errors only there): it lists each such entry and ends
with exit code 1, and the reviewer corrects them first. V-13 requires
that every entry without `fuzzy` has a ledger line whose two hashes match; an entry that fails is compiled as Draft,
is judged by the levels of a Draft, and is printed by `validate` as a note with the rule's ID, with their count in its summary line (the build prints nothing, main plan §4.14). An entry whose `fuzzy` flag was cleared by accident can therefore never ship as Reviewed.

### 6.5 When English changes

`filecat-l10n sync` runs in every change that touches a source catalog. From L-A8 it writes the current
fingerprint into the extracted comment `#. Source contract: <fingerprint>` for each entry.

1. New message: an entry with an empty `msgstr` is added to every language.
2. Removed message: its entries become obsolete.
3. Changed English text (any difference in the variant's text after NFC): the entry's `msgid` is replaced, the old
   text goes into `#| msgid`, the entry gets `fuzzy`, the `msgstr` stays. Its ledger line stops matching, so it
   compiles as Needs review.
4. Changed `args`, `plural`, `select` or the set of variants: as 3, and if the placeholders no longer match (V-04) the
   `msgstr` is emptied, so the message falls back to English until it is translated again.
5. Changed source contract with unchanged wording, including `note`, `role`, `max`, `cells`, `safety`
   or `mnemonics`: replace the fingerprint comment. A nonempty entry becomes Needs review and keeps its
   translation and previous `msgid` marker. A missing fingerprint on a nonempty entry is handled the same way.

A maintainer who fixes a typo that does not change the meaning may run
`filecat-l10n review carry --maintainer <handle> [--base <commit>] <ID>…`. The base defaults to the merge
base with `main`. Require the existing ledger to match the base source and the current translation, and require
the current source contract to differ only in its English wording. Clear `fuzzy` and `#| msgid` only for those
entries. Write the new source fingerprint, preserve the original reviewer, date and merge request, and append
the carry annotation. A safety entry still needs a current second pass under `TRANSLATION_GUIDE.md` §7.5.

**As built by package L-A8.** These points complete §6:

- The source contract is the canonical JSON (RFC 8785) of the entry's English text or texts, its variant key and
  the message's other keys, `role`, `args` (type, a style or limit that is not the default, example, chords,
  command, enum members, phrase), `plural`, `select`, `note`, `max`, `cells`, `safety`, `mnemonics`, `sides` and
  `quotes`. It leaves out the ID, so a rename keeps the ledger lines valid, and `ref` and `deferred`, which say
  nothing to a translator.
- A placeholder's comment gives its example in straight quotation marks, except for numbers. A key with a fixed
  chord names it as the language does ("here "Esc" or "F10""), and a command names its ID.
- `sync` keeps the comments, the flag, the previous text and the contract comment of an entry that becomes
  obsolete. An empty entry becomes obsolete like any other. A returned message takes its obsolete entry back
  only when the English is the same.
- When a message changes its shape, the translation stays where it can: a plural entry that becomes a single one
  keeps its last form, and new forms begin with the last text there was. Where the placeholders no longer fit, the
  entry is emptied (case 4 of §6.5).
- A file exists exactly when it has an entry. One file that cannot be read stops the verb before anything is
  written. A byte order mark, CR LF and text outside NFC are repaired without a word.
- `review record` compares the texts, the flag, the English and the contract with the base, and not the comments.
  It refuses an entry that is not in step with the English. `review carry` takes the IDs of messages or of
  entries, passes over a language that has not reviewed the entry, reads every language before it writes, and
  refuses an entry that would have an error as a Reviewed one.
- A comment `# Reviewed warning: <rule> <reason>` on a Reviewed entry turns that rule's warning on the entry into
  a note. The release gate wants no warning in Reviewed entries, and a reviewer who decided against the rule
  has to be able to say so.

## 7. Registration list

`lang/languages.json`:

```json
{
  "cldr": "49",
  "source": "en",
  "languages": [
    { "id": "en", "name": "English", "endonym": "English", "direction": "ltr", "script": "Latn",
      "plural": ["one", "other"], "pluralRule": "en", "poPluralForms": "nplurals=2; plural=(n != 1);",
      "state": "source", "match": ["en"], "keyNames": "en", "accessKeys": "letter",
      "typedLetters": "abcdefghijklmnopqrstuvwxyz",
      "typography": { "quotes": ["“", "”"] },
      "windows": "en-US", "posix": ["en"], "apple": "en",
      "inno": { "name": "en", "file": "compiler:Default.isl" }, "enabled": true }
  ]
}
```

### 7.1 Fields of a language

| Field | Meaning |
|---|---|
| `id` | The catalog ID, a BCP 47 tag in canonical case: `de`, `pt-BR`, `zh-Hans`, `he`, `qps-ploc`. It is the folder name under `lang/`, the resource-name suffix, the value stored in the language setting and the value passed between processes |
| `name` | English name, for documents and release notes |
| `endonym` | The language's own name as the language list shows it (main plan §5.1) |
| `direction` | `ltr` or `rtl` |
| `script` | ISO 15924 code of the script the catalog is written in: one of `Latn`, `Cyrl`, `Grek`, `Hebr`, `Hans`. Rule V-02 refuses another value; `TRANSLATION_GUIDE.md` §10.4 says what each further script needs first |
| `plural` | The language's integer plural categories in CLDR order (`zero`, `one`, `two`, `few`, `many`, `other`) |
| `pluralRule` | The CLDR locale whose cardinal rule set the language uses (`pt` for `pt-BR`, `zh` for `zh-Hans`) (§7.3) |
| `poPluralForms` | The `Plural-Forms` value of the language's translation files, written by a person from the table of §7.3 and proved against the CLDR rule by V-02 |
| `state` | `source`, `preview`, `reviewed`, or `test` (a pseudo-language or the dry-run language: never in a release package) |
| `match` | The language subtags and tags that select this catalog, most specific first (main plan §5.2) |
| `exclude` | Tags that must not select it although a `match` entry would (for `zh-Hans`: `zh-Hant`, `zh-TW`, `zh-HK`, `zh-MO`) |
| `keyNames` | The key-name table to use: a table name of `lang/keynames.json`, the file that holds the tables of `FORMATTING.md` §11 (one table may serve several languages) |
| `accessKeys` | How the language marks an access key (`UI_AND_PLATFORMS.md` §3.1): `letter` (a letter of the text itself: every first-wave language except Chinese) or `latinInParentheses` (a Latin capital in half-width parentheses after the text: Chinese). Rule V-10 checks the form |
| `layoutTwins` | Optional: an object that maps each letter which the language's standard keyboard layout types on the key of a Latin letter to that letter, both in lower case (`{ "й": "q", "ц": "w" }`; `UI_AND_PLATFORMS.md` §5.4). The compiler adds the pair of the two capitals where the typed letter has one |
| `enabled` | `false` leaves the language's catalogs out of every release build without removing its files, while the registry still lists the language as disabled (the rollback switch, main plan §7.5.6; §7.4 has the table). Not read for a `test` language |
| `pseudo` | Only for a `test` language: `expand`, `wide` or `mirror`. The tool generates this language's texts from the source catalogs (§11) instead of reading translation files |
| `typography` | Data for rules V-10 and V-11, read by the tool alone (it is not in the registry resource), so that no code names a language. `quotes`: the opening and the closing mark around a name (`FORMATTING.md` §8.1), and `quotesAlso` for a second accepted pair (Hebrew). `asciiApostrophe`: `forbidden` where the language writes U+2019 (French, German, Ukrainian). `invertedMarks`: `true` for Spanish. `clauseDash`: the dash between clauses when V-11 checks it (Russian "—", Ukrainian "–"). `spaceBefore`: the marks that take a no-break space before them (French `:;!?`). `oneLetterWords`: the one-letter prepositions and conjunctions that take a no-break space after them (Czech, Slovak, Polish). `noPoints`: `true` for Hebrew. `accessKeyAvoid`: letters that are never an access key (no first-wave language has any). `accessKeyLast`: letters that are an access key only when no other letter of the text is free in its group; rule V-10 compares them with the marked character as it is written, so a list of lower-case letters does not hold a word's capital first letter. `quotes` and `quotesAlso` are lists of two strings; the letter and mark members are strings; `invertedMarks` and `noPoints` are booleans. Every member is optional; §7.5 has the first-wave values, which follow `FORMATTING.md` §8.1 and §10 and the access-key conventions of `UI_AND_PLATFORMS.md` §3.1 |
| `windows` | The Windows language name: given to `SetProcessPreferredUILanguages` when no system tag matched, and used for winget locale manifests (`de-DE`, `pt-BR`, `zh-CN`, `he-IL`). Absent for a `test` language, like `posix`, `apple` and `inno` |
| `posix` | POSIX locale names, a list: the first is the PO header's `Language`; all of them get a key in desktop entries and an `xml:lang` element in AppStream data (`["pt_BR", "pt"]`, `["zh_CN", "zh_SG"]`, `["he"]`) |
| `apple` | The `.lproj` folder name and `CFBundleLocalizations` entry (`pt-BR`, `zh-Hans`) |
| `inno` | Optional. The Inno Setup language: `name` (letters, digits and underscores: `pt_BR`, `zh_Hans`) and `file` (`compiler:Languages\\German.isl`, or a vendored file under `lang/<id>/inno/`). A language without this field is not offered by the installers |
| `sample` | A few characters of the language's script that a usable font must cover, for the font check of `UI_AND_PLATFORMS.md` §2.6 (`"中文简体"`, `"עברית"`, `"Жщюя"`); absent for Latin |
| `hanSpacing` | Optional, `true` for a language written in Han characters: the formatter writes one space where a Han character and a Latin letter or digit meet at the edge of a placeholder's value, and a translation writes none there (`FORMATTING.md` §10) |
| `typedLetters` | Optional: the letters that the language's standard keyboard layout types directly, with AltGr or with a dead key; the letters a typed confirmation word may hold (V-18). First wave: es a to z and "ñáéíóúü"; pt-BR a to z and "áàâãçéêíóôõú"; de a to z and "äöüß"; fr a to z and "àâçéèêëîïôùûü"; cs a to z and "áčďéěíňóřšťúůýž"; pl a to z and "ąćęłńóśźż"; sk a to z and "áäčďéíĺľňóôŕšťúýž"; uk "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя"; ru "абвгдеёжзийклмнопрстуфхцчшщъыьэюя"; he "אבגדהוזחטיכלמנסעפצקרשת" and the final forms "ךםןףץ"; zh-Hans has none and keeps the English words |
| `abbreviations` | Optional: tokens that end in a period without ending a sentence (`FORMATTING.md` §8.4) |
| `apostrophe` | Optional, `break` for a language that elides an article before a vowel (French): the command search replaces an apostrophe by a space in that language's texts instead of removing it (`UI_AND_PLATFORMS.md` §6) |
| `reviewers` | Handles of the reviewers of record, shown in the About dialog's language credits |
| `admit` | Optional: the kinds of platform file that may carry this language (decision D-L41): any of `installer`, `desktopEntry`, `appstream`, `policy`, `winget`. The tool writes the language into a file of a kind when the language is enabled, the kind is listed here and `FileCat.Setup` and `FileCat.System` are both Reviewed for the language, which means that every entry of the language's translation files for that component is in the state Reviewed (§6.3). A person adds a kind in the commit that records the passed gate row in the ledger: G-EX11-COMPILE for `installer`, G-POLKIT for `policy`, G-EX13-GUI for `desktopEntry` and `appstream`; `winget` needs no gate. `--admit <ids>` of the verbs `setup` and `system` overrides both conditions for a test or gate build and writes the marker file (`UI_AND_PLATFORMS.md` §7.6). Absent for a `test` language |

Adding a language adds one object here and one folder under `lang/`. Nothing else names a language.
`filecat-l10n language add <id>` prints a first entry for a new language: `plural` and `pluralRule` from the CLDR
file, `poPluralForms` copied from a registered language whose CLDR rule texts are the same, or empty when there
is none (a person then writes it, `TRANSLATION_GUIDE.md` §10.1), and the other fields with the values of `en` for
the person to change.

**Rules for this file** (part of V-02, level error, checked from package L-A1 on): the fields of §7.1 with their
types and no other field; an `id` matches `[A-Za-z0-9-]{2,24}` and is unique; exactly one language has the state
`source`, and it is `en`; `cldr` equals the `_cldrVersion` of the pinned file; `pluralRule` names a locale of
that file, and `plural` lists exactly the categories that integers reach under its rules, in CLDR order;
`poPluralForms` agrees with the rule (§7.3); `keyNames` names a table of `lang/keynames.json`; `script` is one of
the five supported codes; every tag of `match` and `exclude` has a 2–8-letter ASCII primary subtag and zero or more hyphen-separated
subtags of 1–8 ASCII letters or digits (`LanguageTag.IsWellFormed`), and match entries are unique across
languages; `typedLetters` holds letters only, each once; every `posix` name matches
`[a-z]{2,3}(_[A-Z]{2})?(@[a-z]+)?`; `admit` holds only the five kinds, each once; a `test` language has a
`pseudo` kind or a folder under `lang/`, an empty `match`, and none of `windows`, `posix`, `apple`, `inno`,
`admit`; and every folder directly under `lang/` is the `id` of an entry (a folder without its entry is an
error, so a language's files arrive with its registration). For `layoutTwins` (`UI_AND_PLATFORMS.md` §5.4): a pair whose first character is ASCII, or whose second is not one
of `a` to `z`, is an error, and so is a table that maps one character twice; a character that two languages
map to different letters is a warning, the one finding of this file that is not an error.

### 7.2 What the tool derives

From this list, `lang/keynames.json` and the pinned CLDR rules the tool compiles the registry resource
`FileCat.Languages`, embedded in `FileCat.Core.dll`: every language's fields, its plural rule as a small rule
program, its key names and its layout twins (§10.1 gives the format). Every managed process validates language IDs against it; the native programs get the same list as a generated
header (main plan §4.10). The tool also writes the `[Languages]` section of the installers, `CFBundleLocalizations`
and the lists in the operating-system files. No C# file names a language: adding one changes `lang/` only.

### 7.3 Plural categories and `Plural-Forms`

The plural engine evaluates CLDR cardinal rules on the operands of the number as it is displayed (`FORMATTING.md`
§2.4). A translation file holds the language's **integer** categories, because a `count` is an integer. The
`Plural-Forms` expression maps an integer to the index of its category in the language's `plural` list:

| Languages | `plural` | `Plural-Forms` |
|---|---|---|
| `en`, `de` | one, other | `nplurals=2; plural=(n != 1);` |
| `es` | one, many, other | `nplurals=3; plural=(n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;` |
| `fr`, `pt-BR` | one, many, other | `nplurals=3; plural=(n == 0 || n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;` |
| `cs`, `sk` | one, few, other | `nplurals=3; plural=(n == 1) ? 0 : (n >= 2 && n <= 4) ? 1 : 2;` |
| `pl` | one, few, many | `nplurals=3; plural=(n == 1) ? 0 : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? 1 : 2;` |
| `ru`, `uk` | one, few, many | `nplurals=3; plural=(n % 10 == 1 && n % 100 != 11) ? 0 : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? 1 : 2;` |
| `he` | one, two, other | `nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;` |
| `zh-Hans` | other | `nplurals=1; plural=0;` |

`FORMATTING.md` §2.4 gives the CLDR rules these expressions are derived from, with the categories that only
fractions reach (`many` in Czech and Slovak, `other` in Polish, Russian and Ukrainian), which no translation file
holds. Each expression is the language's registry field `poPluralForms`. The tool evaluates it with a small
evaluator of its own (integers, `n`, `%`, the comparisons, `&&`, `||`, `!`, `?:` and parentheses; anything else is
an error) and checks that it and the engine's rule agree for every integer from 0 to 1,000,100 (V-02). The tool
writes the field into a PO header unchanged, so the style of this table is the style of the files.

### 7.4 What a build registers and embeds

| Language | Release build (the default) | Test build (`FileCatTestLanguages` is `true`; the tool's `--test-languages`) | English-only build (`FileCatLocalizedCatalogs` is `false`; `--english-only`) |
|---|---|---|---|
| `en` | Registered; catalog embedded | The same | The same |
| State `preview` or `reviewed`, `enabled` is `true` | Registered; catalogs embedded | The same | Not registered |
| State `preview` or `reviewed`, `enabled` is `false` | Registered with the flag `enabled` clear; no catalog | Registered as enabled; catalogs embedded, so that drafts can be looked at before the language is enabled | Not registered |
| State `test` | Not registered | Registered; catalogs embedded (generated in memory for a `pseudo` language, compiled from its files otherwise) | Not registered |

A language that is registered with the flag `enabled` clear can be named by a stored choice (the notice of main
plan §4.7.5) and by nothing else. `payload` fails for a published folder whose registry holds a `test` language.

### 7.5 The eleven first-wave entries

Package L-D1 adds these entries, after `en` and before the three `qps-` entries, in this order (the order of
the language list, main plan §5.1). The fixture registry of the tests (`TESTS.md` §1) holds the same data
from package L-A3 on. `state` is `preview` and `enabled` is `false` until package L-D6; `reviewers` and `admit`
are absent until a review. In the `fr` entry `\u00A0` is a no-break space.

```json
{ "id": "cs", "name": "Czech", "endonym": "Čeština", "direction": "ltr", "script": "Latn",
  "plural": ["one", "few", "other"], "pluralRule": "cs",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n >= 2 && n <= 4) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["cs"], "keyNames": "cs", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzáčďéěíňóřšťúůýž", "abbreviations": ["např.", "tj."],
  "typography": { "quotes": ["„", "“"], "oneLetterWords": "ksvzouai", "accessKeyLast": "áčďéěíňóřšťúůýž" },
  "windows": "cs-CZ", "posix": ["cs"], "apple": "cs",
  "inno": { "name": "cs", "file": "compiler:Languages\\Czech.isl" } },
{ "id": "de", "name": "German", "endonym": "Deutsch", "direction": "ltr", "script": "Latn",
  "plural": ["one", "other"], "pluralRule": "de", "poPluralForms": "nplurals=2; plural=(n != 1);",
  "state": "preview", "enabled": false, "match": ["de"], "keyNames": "de", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzäöüß", "abbreviations": ["bzw.", "ca.", "ggf.", "inkl.", "max."],
  "typography": { "quotes": ["„", "“"], "asciiApostrophe": "forbidden", "accessKeyLast": "äöüß" },
  "windows": "de-DE", "posix": ["de"], "apple": "de",
  "inno": { "name": "de", "file": "compiler:Languages\\German.isl" } },
{ "id": "es", "name": "Spanish", "endonym": "Español", "direction": "ltr", "script": "Latn",
  "plural": ["one", "many", "other"], "pluralRule": "es",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["es"], "keyNames": "es", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzñáéíóúü",
  "typography": { "quotes": ["“", "”"], "invertedMarks": true, "accessKeyLast": "áéíóúñü" },
  "windows": "es-ES", "posix": ["es"], "apple": "es",
  "inno": { "name": "es", "file": "compiler:Languages\\Spanish.isl" } },
{ "id": "fr", "name": "French", "endonym": "Français", "direction": "ltr", "script": "Latn",
  "plural": ["one", "many", "other"], "pluralRule": "fr",
  "poPluralForms": "nplurals=3; plural=(n == 0 || n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["fr"], "keyNames": "fr", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzàâçéèêëîïôùûü", "apostrophe": "break",
  "typography": { "quotes": ["«\u00A0", "\u00A0»"], "asciiApostrophe": "forbidden", "spaceBefore": ":;!?",
                  "accessKeyLast": "àâçéèêëîïôùûü" },
  "windows": "fr-FR", "posix": ["fr"], "apple": "fr",
  "inno": { "name": "fr", "file": "compiler:Languages\\French.isl" } },
{ "id": "pl", "name": "Polish", "endonym": "Polski", "direction": "ltr", "script": "Latn",
  "plural": ["one", "few", "many"], "pluralRule": "pl",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["pl"], "keyNames": "pl", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyząćęłńóśźż", "abbreviations": ["np.", "tzn."],
  "typography": { "quotes": ["„", "”"], "oneLetterWords": "wzouia", "accessKeyLast": "ąćęłńóśźż" },
  "windows": "pl-PL", "posix": ["pl"], "apple": "pl",
  "inno": { "name": "pl", "file": "compiler:Languages\\Polish.isl" } },
{ "id": "pt-BR", "name": "Brazilian Portuguese", "endonym": "Português (Brasil)", "direction": "ltr",
  "script": "Latn", "plural": ["one", "many", "other"], "pluralRule": "pt",
  "poPluralForms": "nplurals=3; plural=(n == 0 || n == 1) ? 0 : (n != 0 && n % 1000000 == 0) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["pt"], "keyNames": "pt-BR", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzáàâãçéêíóôõú",
  "typography": { "quotes": ["“", "”"], "accessKeyLast": "áàâãçéêíóôõú" },
  "windows": "pt-BR", "posix": ["pt_BR", "pt"], "apple": "pt-BR",
  "inno": { "name": "pt_BR", "file": "compiler:Languages\\BrazilianPortuguese.isl" } },
{ "id": "sk", "name": "Slovak", "endonym": "Slovenčina", "direction": "ltr", "script": "Latn",
  "plural": ["one", "few", "other"], "pluralRule": "sk",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n >= 2 && n <= 4) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["sk"], "keyNames": "sk", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyzáäčďéíĺľňóôŕšťúýž", "abbreviations": ["napr.", "t. j."],
  "typography": { "quotes": ["„", "“"], "oneLetterWords": "ksvzouai", "accessKeyLast": "áäčďéíĺľňóôŕšťúýž" },
  "windows": "sk-SK", "posix": ["sk"], "apple": "sk",
  "inno": { "name": "sk", "file": "compiler:Languages\\Slovak.isl" } },
{ "id": "ru", "name": "Russian", "endonym": "Русский", "direction": "ltr", "script": "Cyrl",
  "plural": ["one", "few", "many"], "pluralRule": "ru",
  "poPluralForms": "nplurals=3; plural=(n % 10 == 1 && n % 100 != 11) ? 0 : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["ru"], "keyNames": "ru", "accessKeys": "letter",
  "typedLetters": "абвгдеёжзийклмнопрстуфхцчшщъыьэюя", "abbreviations": ["напр.", "тыс."], "sample": "Жщюя",
  "typography": { "quotes": ["«", "»"], "clauseDash": "—", "accessKeyLast": "друфцщ" },
  "layoutTwins": { "й": "q", "ц": "w", "у": "e", "к": "r", "е": "t", "н": "y", "г": "u", "ш": "i", "щ": "o", "з": "p",
                   "ф": "a", "ы": "s", "в": "d", "а": "f", "п": "g", "р": "h", "о": "j", "л": "k", "д": "l",
                   "я": "z", "ч": "x", "с": "c", "м": "v", "и": "b", "т": "n", "ь": "m" },
  "windows": "ru-RU", "posix": ["ru"], "apple": "ru",
  "inno": { "name": "ru", "file": "compiler:Languages\\Russian.isl" } },
{ "id": "uk", "name": "Ukrainian", "endonym": "Українська", "direction": "ltr", "script": "Cyrl",
  "plural": ["one", "few", "many"], "pluralRule": "uk",
  "poPluralForms": "nplurals=3; plural=(n % 10 == 1 && n % 100 != 11) ? 0 : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["uk"], "keyNames": "uk", "accessKeys": "letter",
  "typedLetters": "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя", "abbreviations": ["напр.", "тис."], "sample": "Їєґщ",
  "typography": { "quotes": ["«", "»"], "asciiApostrophe": "forbidden", "clauseDash": "–", "accessKeyLast": "урдфцщ" },
  "layoutTwins": { "й": "q", "ц": "w", "у": "e", "к": "r", "е": "t", "н": "y", "г": "u", "ш": "i", "щ": "o", "з": "p",
                   "ф": "a", "і": "s", "в": "d", "а": "f", "п": "g", "р": "h", "о": "j", "л": "k", "д": "l",
                   "я": "z", "ч": "x", "с": "c", "м": "v", "и": "b", "т": "n", "ь": "m" },
  "windows": "uk-UA", "posix": ["uk"], "apple": "uk",
  "inno": { "name": "uk", "file": "compiler:Languages\\Ukrainian.isl" } },
{ "id": "he", "name": "Hebrew", "endonym": "עברית", "direction": "rtl", "script": "Hebr",
  "plural": ["one", "two", "other"], "pluralRule": "he",
  "poPluralForms": "nplurals=3; plural=(n == 1) ? 0 : (n == 2) ? 1 : 2;",
  "state": "preview", "enabled": false, "match": ["he", "iw"], "keyNames": "he", "accessKeys": "letter",
  "typedLetters": "אבגדהוזחטיכלמנסעפצקרשתךםןףץ", "sample": "עברית",
  "typography": { "quotes": ["\"", "\""], "quotesAlso": ["”", "”"], "noPoints": true },
  "layoutTwins": { "ק": "e", "ר": "r", "א": "t", "ט": "y", "ו": "u", "ן": "i", "ם": "o", "פ": "p", "ש": "a", "ד": "s",
                   "ג": "d", "כ": "f", "ע": "g", "י": "h", "ח": "j", "ל": "k", "ך": "l", "ז": "z", "ס": "x", "ב": "c",
                   "ה": "v", "נ": "b", "מ": "n", "צ": "m" },
  "windows": "he-IL", "posix": ["he"], "apple": "he",
  "inno": { "name": "he", "file": "compiler:Languages\\Hebrew.isl" } },
{ "id": "zh-Hans", "name": "Simplified Chinese", "endonym": "简体中文", "direction": "ltr", "script": "Hans",
  "plural": ["other"], "pluralRule": "zh", "poPluralForms": "nplurals=1; plural=0;",
  "state": "preview", "enabled": false, "match": ["zh"], "exclude": ["zh-Hant", "zh-TW", "zh-HK", "zh-MO"],
  "keyNames": "zh-Hans", "accessKeys": "latinInParentheses", "hanSpacing": true, "sample": "中文简体",
  "typography": { "quotes": ["“", "”"] },
  "windows": "zh-CN", "posix": ["zh_CN", "zh_SG"], "apple": "zh-Hans",
  "inno": { "name": "zh_Hans", "file": "lang/zh-Hans/inno/ChineseSimplified.isl" } }
```

The Chinese entry names a file of the repository, which package L-D1 adds with the entry (the vendored
translation of `UI_AND_PLATFORMS.md` §7.2); rule V-02 requires that an `inno.file` under `lang/` exists. The
key-name tables these entries name exist since package L-C9, on which L-D1 therefore depends.

## 8. Validation

The rules of level **error** are applied by `compile` in every build of a component, to that component's files,
and all rules by `filecat-l10n validate`, which runs in CI and on developers' machines. An error fails the build
and the verb. A **warning** is printed by `validate` and counted; the release gate of a language requires zero
warnings in its Reviewed entries (`validate --language <id> --reviewed-only` prints that count). A rule of the
level **release** is a warning in a build and in the ordinary run of `validate`, and an error in
`validate --release`, which the release gate runs: it states a condition that must hold when a release is
cut, and that other people's changes to English text may break on any day before. A **note** is printed by `validate`, counted in `stats`, and never part of a
gate. `CONVERSION_RULES.md` §8.1 gives the form of a finding's line and §8.2 the verb's options and the files it
reads. No rule reads product source or runs product code: the samples of V-09 and V-19 are built by the tool
from the catalogs it compiles and from the key-name table (`FORMATTING.md` §12).

Which package implements what: L-A1 the source half of V-01, V-02 (with the registration list, §7), V-05, V-06,
V-07, V-08, V-09 (the `max` limit, with the samples that need no catalog), V-17, V-18 and V-20; L-A2 adds V-19
and the checks of `lang/keynames.json`; L-A8 adds the reader of translation files and with it the translation
half of every rule that applies to all files, the rules V-03, V-04 and V-10 to V-16, and the rest of V-09 (the
`cells` limit through the terminal's own width code, which the tool links (main plan §4.14), and the samples
built from a language's `Units` texts and key names). The do-not-translate list that V-12, V-14, V-16 and V-17 name is the list of `lang/glossary.json`, which
exists from L-A1 on (`GLOSSARY.md` §1).

| ID | Rule | Applies to | Level |
|---|---|---|---|
| V-01 | The file is UTF-8 without BOM, LF, NFC; JSON and PO parse; no duplicate keys or `msgctxt` | all | error |
| V-02 | Schema of §4 (source catalogs), §6 (translation files), §7 (the registration list, with the rules stated there) and `FORMATTING.md` §11.5 (the key-name tables): required fields, allowed values, name patterns, sizes; a `chord` that `KeyChord.TryParse` accepts; the styles `invariant` and `quoted` only in the role `report`; and what the three components without a .NET runtime may hold: `FileCat.Native` only the placeholder types `text`, `path`, `name`, `code` and `number` with the style `plain`, no plural, no selector, no `fit`; `FileCat.Setup` only `text` and `code` (written as `%1`, `%2`), no variants; `FileCat.System` no placeholder and no variant; the PO header's `Language` and `Plural-Forms` match the registration list; the plural expression agrees with the engine | all | error (one warning for layout twins, §7) |
| V-03 | Every variant of every source message has exactly one entry in every enabled language's file, and no entry exists for an unknown ID (obsolete entries excepted). A missing entry is created by `sync`, so this fails only when `sync` was not run | translations | error |
| V-04 | Placeholders: a non-empty translation uses exactly the placeholder names its variant's English text uses (each at least once, none unknown, and none more than once more often than the English text has it). For a plural entry the English text that counts is the `other` form, for every form of the translation. The `plural` placeholder may be absent from a form only where that form covers exactly one integer in the language (German `one`: yes; French `one`: no, it covers 0 and 1; Russian `one`: no). In the source, both English forms show the number (a text that depends on a number without showing it is a selector over `OneOrMany`, §5.4) | translations | error |
| V-05 | Brace syntax: every `{` opens a placeholder or directive or is doubled; directives hold literal text without braces. `{ltr:…}` stands only in a catalog of a right-to-left language and `{rtl:…}` only in one of a left-to-right language; the content is at most 32 characters and has no line break | all | error |
| V-06 | Variants: a plural entry has a non-empty text for every category, or all empty; a `fit` message's steps follow §5.5, and all plural forms and selector values of one message have the same number of steps; the selector keys of a source message are exactly the `members` its `enum` placeholder lists (§5.2) | all | error |
| V-07 | Forbidden characters: U+0000 to U+0009, U+000B to U+001F, U+007F to U+009F; U+00AD; U+061C; U+200B to U+200F; U+2028, U+2029; U+202A to U+202E; U+2060 to U+2064; U+2066 to U+206F; U+FEFF; U+FFF9 to U+FFFB; U+FFFC, U+FFFD; variation selectors and tags; private-use characters; noncharacters; lone surrogates; characters unassigned in the Unicode version of the build's runtime; and the sequence `$(` (the variable syntax of polkit policy files, main plan §4.10) | all | error |
| V-08 | White space: none at either end, no two consecutive spaces (in the role `hint`: runs of two or more spaces separate items; a translation has the item count of its English step, and each separator has the number of spaces of the English step's separator at that position), no tab, no space before a line break; the number of line breaks equals the English text's. In the role `hint`, each item has the placeholders, the `{key:…}` directives and the characters `/` and `&` of its English item in the same order, and a run of digits, capital letters and signs of the English item that is no word ("SHA-256") stands in it unchanged | all | error |
| V-09 | Length: with every placeholder replaced by its type's longest sample for the language (`FORMATTING.md` §12), the text is within `max` UTF-16 units and `cells` terminal cells (measured as `TerminalText.Width` measures, East Asian Wide counted as two, Ambiguous as one). A `key` with a fixed chord is replaced by the name of its chord in the catalog's language, not by the longest sample (in a message of the terminal front end: the terminal name of `FORMATTING.md` §11.1); a `key` without a chord by the longest sample; a `command` by its `example`, or without one by the chord Ctrl+Shift+F12 in the language's key names. A translation of a message without `max` is at most three times the length of its English text plus 40 UTF-16 units. `fit` steps do not grow, and the last step keeps the width limit of §5.5 (an error in the source, a warning in a draft, and in a reviewed entry an error unless the entry carries `# Width exception: <reason>`) | all | error in source; error in Reviewed, warning in Draft |
| V-10 | Access keys: the marker count equals the English text's; the marked character is allowed by the language's convention, or is the digit that the English text marks (a numbered choice keeps its digit); the access keys of one `mnemonics` group are distinct within the language (compared without case) | all | translations: error; source: a duplicate within a group is a warning, listed in the conversion package's receipt and not changed |
| V-11 | Typography of the language (`FORMATTING.md` §8 to §10): a placeholder that the English text quotes is quoted in the translation, with the language's marks; the ellipsis character, never three periods; the spacing rules that the import normalizes; no ASCII quotation mark (every language but Hebrew) or apostrophe (French, German, Ukrainian) where the language has its own; Spanish opening marks by count; no `%` written beside a `percent` placeholder; the clause dash of Russian and Ukrainian; no Hebrew points; no half-width `, . : ; ? !` beside a Han character (the role `keywords` is not checked for this: its `;` separates the words); the arrows "→" and "▸" only in a left-to-right catalog and "←" and "◂" only in a right-to-left one (always an error); "↔" only in a message with the field `sides` (an error in the source too); in a catalog of a language with `hanSpacing`, no space beside a placeholder; in a right-to-left catalog, a do-not-translate term or a `--` option whose first or last character is not a letter or digit stands inside `{ltr:…}`; in a catalog of a language whose integer categories are `one`, `many` and `other` (es, pt-BR, fr), no `many` form in which the plural placeholder is directly followed by a letter and not by "de " or "d’", unless the entry has the comment `# No noun after the number`; in a right-to-left catalog, no Hebrew letter, with or without a hyphen, directly before a placeholder of the type `name`, `text`, `msg`, `command` or `key`, or before a `code` placeholder whose `example` begins with a hyphen. The sentence rules (Spanish opening marks, the French space before "!") do not apply to the role `keyBar`, where "!" is a mark | translations | warning in Draft, error in Reviewed |
| V-12 | Glossary and key names. (a) A do-not-translate term of `GLOSSARY.md` §2 that the English text contains, and every token of the English text that starts with `--` (a command-line option), occurs unchanged in the translation, the same number of times. (b) No text names a key outside a placeholder. Reported anywhere in a text: a chord written with `+`, a function key (F1 to F24), and a key name that is no word of the language (in English and in the catalog's key-name table: Esc, PgUp, PgDn, Ctrl, Strg, Entf, Suppr and their like). Reported only in the key position of a hint item or joined to a key by `/`: a key name that is also a word (Enter, Home, End, Up, Tab, Space, Fin, Ende, a single capital letter), and in English source text also after "press", "hold" or "type" and before "key". (c) A term of `GLOSSARY.md` §3 is translated by one of its approved forms, matched by stem (`GLOSSARY.md` §1); the comment `# Glossary exception: <term id>` skips a term, and a comment that is not needed is reported itself (the English text does not contain the term, or the check passes without the comment), so that an old exception cannot hide a new departure. (d) A message with the field `quotes` (§4.1) holds the present translation of each message it quotes, without that translation's access-key marker and final ellipsis | (a), (c), (d): translations; (b): all | error for (a) and for the first class of (b); warning for the second class of (b) and for (c); for (d) and for an unneeded exception comment, warning in Draft and error in Reviewed |
| V-13 | Review ledger agreement (§6.4) | translations | note; the entry compiles as Draft |
| V-14 | Script: a translation holds letters of the catalog's script, of Latin only inside do-not-translate terms, placeholders, `{ltr:…}`, the unit symbols that `FORMATTING.md` §4.3 gives the language in Latin letters, the access key of the `latinInParentheses` convention, a typed word that keeps its English form (`UI_AND_PLATFORMS.md` §5.6), and a Latin token that stands in the English text of the same variant (a mask such as "*.cs", "dpi", a product name of several words); the role `keywords` is not checked (it asks for the words people type, English ones included); a Hebrew, Cyrillic or Chinese translation without any letter of its own script is flagged unless the English text has no word outside the do-not-translate list | translations | warning |
| V-15 | The state rules of a language whose state is `reviewed`: every `safety` message and every message of tier A is in the state Reviewed, the language has a reviewer, no message is Missing, and the tier B/C sample or full-review evidence meets `CONVERSION_RULES.md` §8.6. `validate --promotion` requires zero outstanding changed or added IDs relative to that evidence. `validate --release` allows at most 20 outstanding B/C IDs across both tiers under main plan §7.5.2, even if redrafted. Missing, truncated or duplicated sample rows fail full-language promotion | translations | release |
| V-16 | Identical-text check: a non-empty translation equal to its English text is flagged, unless every word of the English text is a do-not-translate term or a unit symbol, or the entry has the comment `# Same as English` ("Format", "Version" and "{value} KB" are rightly the same in several languages) | translations | warning |
| V-17 | Source style: the mechanical points of `CONVERSION_RULES.md` §7, and no others. An English text has no `(s)` and no `(es)` (`item(s)`); no `and/or`; none of the three Latin abbreviations that rule 8 of that section names; no doubled punctuation (`,,`, `;;`, `!!`, `??`, and exactly two periods; the name `..` of the parent folder, which stands alone or between quotation marks, is not punctuation, and neither is a run of colons, which technical notations use); no three periods (the ellipsis is "…"); and its `note` is present where §4.1 requires one. A message with `quotes` contains the English text of each message it quotes, without access-key marker and final ellipsis. A placeholder that renders a finished phrase, namely a `duration` in the style `long` or a `msg` placeholder with the option `"phrase": "counted"` (the converter sets it for an argument that is a message of an area `Counts` or a list of such), stands at the start of the text, directly after ": " or inside parentheses, because such a phrase cannot take the case that a verb or a preposition asks for (`FORMATTING.md` §6.1). All of these are errors. A text that starts with a lower-case letter in a sentence role (`commandDescription`, `tooltip`, `accessibleHelp`, `help`, `status`, `notification`, `announcement`, `dialogBody`, `question`, `error`, `consoleHelp`, `installer`, `native`, `system`) is reported as a warning, unless it starts with a placeholder or a do-not-translate term: texts converted from the baseline keep their wording, and a new text is written with a capital | source | error; warning for the lower-case start |
| V-18 | The action table of `UI_AND_PLATFORMS.md` §5.6 defines exact English aliases and the two invariant tokens. Other translations use 3 to 12 lowercase `typedLetters`, with the 16-unit single-space-separated exception for `TypedWordMoveAndReplace`. A language without `typedLetters` takes the English aliases. Check the union of each action's English and localized spellings per language. Compare in NFC with `OrdinalIgnoreCase` and reject an accepted spelling shared by distinct actions. | all | error |
| V-20 | A `proposedName` text, after substitution, is a valid file name on every supported system: none of `\ / : * ? " < > \|`, no control character, no leading or trailing space or period, not a reserved device name, at most 120 UTF-16 units | all | error |

L-B16 extends V-09 for the two polkit questions in `FileCat.System`. More than 100 UTF-8 bytes before the
fixed variable tail is an error at every review state. `SystemFilesTests.Policy_limits_only_the_catalog_question`
checks the boundary with multi-byte text and asserts the exact literal tail after XML parsing.

The compiler also proves, for every message, that its compiled form is sound (V-19, an error, from package L-A2
on): it reads every variant of every language back with the linked `CatalogReader`, walks the text as the
formatter does, requires that every marker names a position below the message's number of arguments, and
substitutes the sample strings of `FORMATTING.md` §12; the result must stay within the 64 KiB limit of a text.
That the product's formatter never throws for any template or value is the business of
`MessageFormatterTests` (`TESTS.md` §3.2), not of this rule.

**As built by package L-A8.** These points complete the table:

- An entry in the state Missing has no other finding. After a finding of V-04 to V-08 the rules about its words
  are left out, and V-19 runs over files without an error.
- V-03 speaks of the languages that people can choose (enabled, and the test languages without `pseudo`). The
  files of a language that is switched off are `sync --check`'s matter.
- V-10: a group's keys are compared within one component. The variants of one message may share a key, because
  only one of them is shown.
- V-11: with `hanSpacing` a space beside a placeholder is reported when a Han character or a full-width mark
  stands on its other side. An arrow against the reading direction is allowed when the English text has the
  corresponding one. The rule about a Hebrew prefix exempts a message that is selected by `ListNext`. A word of
  one consonant (`k`, `s`, `v`, `w`, `z`) directly before a number is reported, because it gets a vowel before
  some numbers (Czech "v 5", but "ve 4"). In French a drive ("C:") takes no space, and neither do the roles `keyBar`, `keywords`,
  `typedWord` and `proposedName`. A placeholder in straight quotation marks in English needs the language's marks
  too. A wrong quotation mark is reported once and not a second time as a placeholder without marks.
- V-12 (a): Han and Hebrew letters may touch a term. (b): Alt, Shift and Meta count as words. So does "Cmd" by itself in the role
  `keyBar`: "Cmd hist" is the command history, and a label of the key bar says what its key does. A `menuItem` whose whole
  text is "Page Up" or "Page Down" is an item of a scroll bar's menu and names no key (area `Fluent`).
- V-14 leaves typed words to V-18, and V-16 does not report one that V-18 fixes to the English word. The access
  key of the `latinInParentheses` convention is compared as it is written, a capital.
- V-13's count stands in the last line of `validate`; a build prints nothing about it.
- V-15 counts as outstanding what was drawn, added or changed since the draw and has no current approval. A tier
  without an accepted sample needs every message approved, and the tolerance of 20 does not cover that. A run
  with `--component` says nothing about a language's state, and `compile` leaves the rule out.

## 9. Texts that stay English

`"english": true` marks a message that FileCat shows in English in every language. It exists so that such a text
still has an ID, a note and one place of definition, and so that the analyzer sees no bare literal. The compiler
copies the English text into every catalog; translation files hold no entry for it. Which texts get the mark is
decided by rule in the main plan §4.15, not by the person who converts a surface.

## 10. Compiled catalog

One file per component and language. All integers are little-endian.

| Offset | Size | Content |
|---|---|---|
| 0 | 4 | Magic `46 43 41 54` ("FCAT") |
| 4 | 2 | Format version, 1 |
| 6 | 2 | Flags: bit 0 the language is right to left; bit 1 the language's state is `reviewed`; bit 2 a test language |
| 8 | 32 | SHA-256 of the component's **shape**: for every message in ordinal order of its ID, the UTF-8 lines (each ended by U+000A) `<ID>`, then `s:<selector member>` for each selector member in `members` order, then `p` when the message is a plural message, then `k:<number of width steps>`, then `a:<placeholder name>:<type>` for each placeholder in `args` order |
| 40 | 4 | Message count N |
| 44 | 4 | Slot count S (a slot is one variant's text) |
| 48 | 2 | Length L of the language ID in bytes, then L bytes of ASCII, then padding to a multiple of 4 |
| … | 4 × (N + 1) | First slot of each message, in the order of the generated message index; the last value is S |
| … | S | State of each slot: 0 Reviewed, 1 Draft, 2 Needs review, 3 Missing (the slot holds the English text) |
| … | padding to a multiple of 4 | |
| … | 4 × (S + 1) | Offset of each slot's text in the text block; the last value is the block's length |
| … | block | The texts, UTF-8, one after another, without terminators |

Rules:

- **Slots.** For message *m* with selector value *v* (0 when it has no selector), plural category position *c* in
  the language's category list (0 when it is not a plural message) and width step *k* (0 when it has none), the
  slot is `first[m] + (v × P + c) × K + k`, where P is the number of the language's plural categories for a plural
  message and 1 otherwise, and K is the number of width steps, or 1. The generated index holds, per message, four
  bytes that do not depend on any language (the `slotLayout` of `MessageTable`): the number of selector members
  (1 when none); 1 for a plural message, else 0; the number of steps (1 when none); and a byte of flags (bit 0:
  the field `sides`; bit 1: the field `english`; bit 2: the role is `accessibleName`, `accessibleHelp` or
  `announcement`, so a `key` or `command` shows its spoken name, `FORMATTING.md` §11.1, and the text is
  rendered without isolates, because it is spoken and not drawn; bit 3: the field `mnemonics` is set, so the
  rendered text passes through `AccessKeys.ForAvalonia` in a desktop process and through `AccessKeys.Strip`
  elsewhere, `UI_AND_PLATFORMS.md` §3.1; bit 4: the role is `hint`, so the items of the row keep their places
  from the left in a right-to-left session of filecat-tui, `RIGHT_TO_LEFT.md` §7; bit 5: the field `safety` is
  set, or the role is `question` or `dialogBody`, so filecat-tui gives the text more rows instead of cutting it,
  `UI_AND_PLATFORMS.md` §5.10; a `hint` never has this bit; bit 6: the role is `proposedName`, `typedWord` or
  `keywords`, so the text is rendered without isolates: it becomes a file name, or it is compared with what a
  person types). The formatter reads the
  flags from there; a compiled catalog does not repeat them. The number of plural categories comes from the
  registry at run time. So adding a language, also one with other plural categories, changes no generated file.
  The loader computes each message's slot count from these and rejects a catalog whose slot table disagrees.
- The plural forms of one message have the same number of width steps (V-06), which the formula and the PO form
  (one plural entry per step) both need.
- A text is stored after the compiler has replaced `{ltr:…}` and `{rtl:…}` by isolates, put the key name of
  `{key:…}` between U+E001 and U+E002, replaced each placeholder by
  U+E000 followed by one character whose code is U+E100 plus the placeholder's position in the message's `args`
  order, written literal braces as themselves, and checked V-19. The formatter therefore parses nothing but these
  marks. What stands between U+E001 and U+E002 is the text that the source or the translation wrote; the formatter
  writes it as it is and isolates it like a `key` value. V-07 keeps the marks out of every source and translation,
  so a mark in a compiled text is always the compiler's.
- The English catalog is compiled the same way and embedded the same way. It is the fallback of every language.
- Output is deterministic: the same inputs give the same bytes (no time stamp, no path, ordinal ordering), which
  `Deterministic=true` builds and the SBOM check rely on.
- The loader (main plan §4.4) maps the resource, checks magic, version, shape hash, counts and that every offset is
  in range and ascending, and otherwise does not use the catalog. It never throws to its caller.
- The formatter trusts no text block: a marker whose position is beyond the arguments of the call, and a U+E000
  that no position character follows, are written as nothing (`MessageFormatterTests` runs mutated templates).
- Limits: a catalog is at most 64 MiB, a text at most 64 KiB, a message has at most 16 placeholders.

### 10.1 The registry resource

`FileCat.Languages`, a resource of `FileCat.Core.dll`, written by `compile` for `FileCat.Core` from
`lang/languages.json`, `lang/keynames.json` and the pinned plural rules. All integers are little-endian; strings
are UTF-8 with a two-byte length.

A string is two bytes of length and that many bytes of UTF-8. A list is one byte of count and that many
items. An offset is four bytes, counted from the start of the resource; 0 means "none".

| Part | Content, in this order |
|---|---|
| Header (12 bytes) | Magic `46 43 4C 47` ("FCLG"); the version, 1 (two bytes); the number of languages (two bytes, 1 to 64); the total length of the resource (four bytes, at most 65,536) |
| One record per language, in list order | The `id`, the `name` and the `endonym` (strings); the `script` (four ASCII bytes); one byte of flags (bit 0: right to left; bits 1 and 2: the state, 0 `source`, 1 `preview`, 2 `reviewed`, 3 `test`; bit 3: enabled); one byte of text options (bit 0: `hanSpacing`; bit 1: `apostrophe` is `break`; bit 2: `accessKeys` is `latinInParentheses`); `match` and `exclude` (lists of strings); `typedLetters` (a string, empty when absent); `abbreviations` (a list of strings); the `windows` name and the `sample` (strings, empty when absent); the `reviewers` (a list of strings); the plural categories (a list of bytes in CLDR order: 0 `zero`, 1 `one`, 2 `two`, 3 `few`, 4 `many`, 5 `other`); the offsets of the language's plural rule program, of its key-name table and of its layout twins |
| Plural rule programs, one per rule set that a language uses | One byte: the number of rules (the categories except `other`, in CLDR order). Per rule: the category code (one byte) and its condition. A condition is one byte with the number of alternatives (joined by `or`); per alternative one byte with the number of relations (joined by `and`); per relation: the operand (one byte: 0 `n`, 1 `i`, 2 `v`, 3 `w`, 4 `f`, 5 `t`, 6 `e` or `c`), the modulus (four bytes, 0 for none), one byte that is 0 for `=` and 1 for `!=`, and a list of ranges, each two four-byte numbers (low and high, equal for a single value) |
| Key-name tables, one per table that a language uses | Two bytes: the number of entries. Per entry: the canonical name of the key or modifier (a string: the names of `KeyChord`, and `Ctrl`, `Alt`, `Shift`, `Meta`), its display name (a string), one byte of presence bits (bit 0 `windows`, 1 `linux`, 2 `macos`, 3 `terminal`, 4 `spoken`, 5 `spokenMacos`) and one string per set bit, in that order |
| Layout twins, per language that has them | Two bytes: the number of pairs. Per pair: the typed character and the Latin letter, each one UTF-16 unit (two bytes) |

The compiler writes the parts in this order, each rule set and key-name table once, and nothing between them.
Output is deterministic.

The loader checks the magic and version, that the stated length equals the resource's, that every count and
offset is inside it, that every ID matches `[A-Za-z0-9-]{2,24}`, that there is exactly one language with the
state `source` and that it is `en`, and that every rule program ends inside its part. If any check fails, the
registry holds English alone with the built-in English plural rule and key names, and one diagnostic line says
so (main plan §4.4). Elevated processes use the same resource; nothing else lists languages.

### 10.2 Descriptors

L-A3 adds a stable version-1 fingerprint to each deferred message's generated descriptor. Hash the compact
UTF-8 JSON array `[1, args, pluralBy, selector]` with SHA-256 and encode it as lowercase hexadecimal. `args`
follows source argument order, using each name, type, canonical options (keys in ordinal order, omitted defaults
expanded), enum type and members where applicable, and each fixed chord in invariant syntax. `pluralBy` is the
argument name or null. `selector` uses the declared enum type and ordered variant keys or null: `[type, members]`.
One entry of `args` is `[name, type, options]`, and `options` is an object: for a `key` `chords`, for a `command`
`id`, for an `enum` `members` and `type`; for every other type `max` with the type's default filled in (left out for a
type without one) and `style`, which is the first style of the type when the source names none, and null for a type
whose one option is true or false. The descriptor holds the hash as its 32 raw bytes, after the number of width steps
and before the arguments; the hexadecimal form is the `sig` of a stored text. A reader also
requires the variant encoded in `m` to exist. Wording and translated slots are outside this array. The compiler
and in-memory fixtures use the same schema and frozen descriptor-byte vectors verify it.

The `descriptors` table of a component's index (main plan §4.2) describes its deferred messages, so that
`LocalizedText.FromStored` can render a stored reference. It is a byte string in the generated index, in the
encoding of §10.1 (strings, lists, little-endian numbers):

| Part | Content |
|---|---|
| Header | Four bytes: the number of descriptors |
| One descriptor per deferred message, in ordinal order of the message ID (the reader searches by ID) | The message ID without a variant key (a string); the message's index (four bytes: the constant of `MessageIndex`); the position of the plural placeholder in `args` (one byte, 255 for none); the number of width steps (one byte, 0 when it has none); the arguments (a list). Per argument: the type (one byte: 0 `name`, 1 `path`, 2 `text`, 3 `code`, 4 `msg`, 5 `count`, 6 `number`, 7 `ordinal`, 8 `size`, 9 `rate`, 10 `percent`, 11 `duration`, 12 `timeLeft`, 13 `date`, 14 `time`, 15 `dateTime`, 16 `key`, 17 `command`, 18 `enum`); the style (one byte: the position of the option's value in the list that `FORMATTING.md` §15 gives for the type's style enum, 0 for the default or none; `time` and `date` use the list of `dateTime`; the four options that are true or false are bits: `quoted` 1, `invariant` 2, `average` 4, `decimal1` 8); `max` (two bytes, 0 for the type's default); and one more field for three types: for an `enum` the list of its member keys in `members` order (the position is the variant number), for a `key` the list of its fixed chords in invariant form, `KeyChord.ToInvariantString` (none when the caller passes the chord, one for `chord`, two to four for `chords`), for a `command` its ID |

`MessageTable` reads the table at its first `FromStored` and rejects it as a whole (no stored reference then
resolves in that component; one diagnostic line) when a length or a count runs past its end.

## 11. Pseudo-languages

Three test languages are generated from the source catalogs. They are registered in `lang/languages.json` with
`"state": "test"` and a `pseudo` kind, have no translation files in the repository (`compile` generates their texts
in memory; `filecat-l10n pseudo --out <folder>` writes the same texts as PO files for a person to read, and is no
step of any build or job), and are built only where
the build property `FileCatTestLanguages` is `true` (never in a release package, `TESTS.md` §5).

| ID | Purpose | Transformation of each English text (placeholders, directives and access-key markers kept) |
|---|---|---|
| `qps-ploc` | Expansion, clipping, concatenation, encoding | Letters replaced by accented look-alikes; text lengthened; one unbreakable word added to a long text; the whole wrapped in `[` and `]` |
| `qps-ploca` | Wide characters, line breaking, fonts | Each word replaced by one or two Han characters, spaces removed, full-width punctuation; wrapped in `［` and `］` |
| `qps-plocm` | Mirroring and bidirectional text | Letters replaced by Hebrew letters, digits kept; the arrows "→" and "▸" replaced by "←" and "◂", as a right-to-left translation writes them (`FORMATTING.md` §10); direction `rtl`; wrapped in `[` and `]` |

The rules below are complete: two implementations write the same text. "The text" is a variant's English text
without its placeholders, directives and access-key markers, which keep their places. The pseudo slots have the
state Reviewed (0). Rule V-09 and the rules of V-10 to V-16 are not applied to a pseudo-language.

**`qps-ploc`.**

1. Letter map (letters not listed stay): a á, c ç, d ď, e é, g ĝ, h ĥ, i í, j ĵ, k ķ, l ĺ, n ñ, o ó, r ŕ, s š, t ť,
   u ú, w ŵ, y ý, z ž, and the capitals A Á, C Ç, D Ď, E É, G Ĝ, H Ĥ, I Í, J Ĵ, K Ķ, L Ĺ, N Ñ, O Ó, R Ŕ, S Š, T Ť,
   U Ú, W Ŵ, Y Ý, Z Ž. All are in Latin-1 Supplement or Latin Extended-A, which every font FileCat uses covers.
2. Lengthening. With n the number of characters of the text, the target is n × f rounded up, where f is 2.5 for
   n up to 10, 2.0 up to 20, 1.8 up to 30, 1.6 up to 50, 1.4 up to 70 and 1.3 above. The vowels of the mapped text
   (á, é, í, ó, ú and their capitals) are doubled one at a time, from the first to the last and then again from
   the first, until the target is reached. A text without a vowel gets `~` characters at its end instead. Where
   the message has `max` or `cells`, the target is at most that limit minus the two brackets.
3. The long word `ĺóñĝŵóŕďťĥáťçáññóťŵŕápáťáĺĺš` (28 letters) is added, after a space, before the final
   punctuation mark of a text of more than 30 characters (at its end when it has none), in the roles that wrap:
   `dialogBody`, `question`, `tooltip`, `notification`, `status`, `help`, `report`, `commandDescription`,
   `accessibleHelp`, `error`, `installer`, `native`, `consoleHelp`; never where the message has `max` or `cells`.
4. In the role `hint` each item's label is mapped and lengthened by itself, and the separators (runs of two or
   more spaces) stay; the row as a whole gets the brackets.
5. A `typedWord` keeps its English text. A `proposedName` is mapped and gets neither lengthening nor brackets.
   In `keywords` each word is mapped; nothing else changes.

**`qps-ploca`.**

1. A word is a run of letters and digits. A word of digits alone stays. Any other word becomes one character of
   the list 文 件 夹 复 制 移 动 删 除 打 开 保 存 设 置 查 看 编 辑 搜 (20 characters) when it has up to four letters, and two
   when it has more: the first is the character at the position (the sum of the word's UTF-16 units modulo 20),
   the second the next one in the list (after the last comes the first).
2. Spaces are removed, except those of a `hint` row's separators. The marks `, . : ; ? !` become ， 。 ： ； ？ ！.
3. An access-key marker moves to the end of the text as a half-width `(_X)` with the marked letter in upper
   case (the convention `latinInParentheses`).
4. A `typedWord` keeps its English text. A `proposedName` and `keywords` are transformed by rule 1 (keywords stay
   separated by `;`) and get no brackets.

**`qps-plocm`.**

1. Letter map, the same for both cases: a א, b ב, c כ, d ד, e ע, f ט, g ג, h ה, i י, j ז, k ק, l ל, m מ, n נ, o ו, p פ,
   q ק, r ר, s ס, t ת, u ו, v ב, w ש, x צ, y י, z ז. Digits and punctuation stay; "→" and "▸" become "←" and "◂".
2. An access-key marker stays before the letter it marked. A `typedWord` is mapped (its letters are the
   language's `typedLetters`); a `proposedName` and `keywords` are mapped and get no brackets.

The three registration entries, as package L-A8 writes them (a `test` language has no `windows`, `posix`, `apple`
or `inno`, and `enabled` is not read for it):

```json
{ "id": "qps-ploc", "name": "Pseudo (accented)", "endonym": "Pseudo (accented)", "direction": "ltr", "script": "Latn",
  "plural": ["one", "other"], "pluralRule": "en", "poPluralForms": "nplurals=2; plural=(n != 1);",
  "state": "test", "pseudo": "expand", "match": [], "keyNames": "en", "accessKeys": "letter",
  "typedLetters": "abcdefghijklmnopqrstuvwxyz", "enabled": true },
{ "id": "qps-ploca", "name": "Pseudo (wide)", "endonym": "Pseudo (wide)", "direction": "ltr", "script": "Hans",
  "plural": ["other"], "pluralRule": "zh", "poPluralForms": "nplurals=1; plural=0;",
  "state": "test", "pseudo": "wide", "match": [], "keyNames": "en", "accessKeys": "latinInParentheses",
  "hanSpacing": true, "sample": "文件夹", "enabled": true },
{ "id": "qps-plocm", "name": "Pseudo (mirrored)", "endonym": "Pseudo (mirrored)", "direction": "rtl", "script": "Hebr",
  "plural": ["one", "other"], "pluralRule": "en", "poPluralForms": "nplurals=2; plural=(n != 1);",
  "state": "test", "pseudo": "mirror", "match": [], "keyNames": "en", "accessKeys": "letter",
  "typedLetters": "אבגדהוזחטיכלמנסעפצקרשת", "sample": "עברית", "enabled": true }
```

**As built by package L-A8.** The limit of a message with `max` or `cells` counts the placeholders at their longest,
as V-09 does. The vowels get one more letter each in turn. A text without a vowel gets its `~` after the last
character, also after a full stop. The room of a `hint` row is shared by its items from left to right.

The brackets show clipping (a missing bracket) and concatenation (brackets in the middle of a sentence). A text shown
without brackets and accents under `qps-ploc` is a text that is not in the catalog.
