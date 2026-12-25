# FileCat CAB support: user-facing text and layouts

Appendix to `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`. Every string a user can see because of CAB
support is here, with its ID. The main plan and the other appendices cite the IDs; this file is the only place where
the wording is fixed.

## 1. Conventions

- **How strings are stored.** A text of this document that the program shows is a message of a catalog, with its ID from
  this document in the field `ref`: in the area `Cab` of `FileCat.Core`, in the area `Inspect` (the Info view: CAB-D and
  CAB-S), in the areas `CommandDescriptions` and `CommandKeywords` (CAB-C), in the areas `Cab` and `Formats` of
  `FileCat.Archives` (§8.4 and §8.5), or in the areas of `FileCat.App` whose dialogs show it (CAB-F, CAB-N-09, CAB-P and
  some of CAB-RV). The text cells of the tables below are
  written from those catalogs by `filecat-l10n docs` and are not edited by hand: to change a wording, change the catalog,
  run the tool, and record the reason here. `CabTexts` members, and the members of the format-neutral `ArchiveTestTexts`
  (§8.3), call the generated accessors; each carries its ID in a comment on the same line. The tests read the English text
  from the catalog by `ref` and compare the complete text.
- **What the tool writes** stands between two `l10n` comments. A text whose sentences are messages of their own is shown
  with a space between two sentences. A message that chooses between words is shown with its first choice; the tables
  "Messages of …" show every choice and every form, with what the catalog tells its translators. The rows outside those
  comments are this document's own:
  - the whole texts that the program puts together from several messages (CAB-RV-03, CAB-RV-13, CAB-S-08, CAB-S-31,
    CAB-S-37, CAB-E-NOTCAB, CAB-T-20 and the rows of §4), which the tests compare with what the program shows;
  - CAB-S-35, a text of the program inspector;
  - CAB-D-20 and CAB-D-23, two words that stand inside other texts;
  - the lists of choices of the Pack dialog (CAB-P-08 to CAB-P-10), whose words are messages of their own, names of
    methods or sizes, which the tests compare with what the dialog shows;
  - the release texts of §7.
- **Quotes.** A name stands in typographic quotes, U+201C and U+201D (“name”), as the newer texts of the application
  do. No text begins with a quotation mark.
- **Placeholders** are written `{name}`. `{name}` and `{archive}` are file or member names, shortened in the middle
  to at most 80 displayed UTF-16 units (C-UI-NAME). WP-R1 moves the existing `Formatters.SafeName` escape logic, including contextual emoji/script handling, into a Core helper `DisplayNameEscaping`. The App delegates to it. `CabTexts.ShortName` escapes **before** substitution. If the escaped name exceeds 80 units, keep whole displayed scalars or escape tokens fitting within the first 39 and last 40 units around U+2026. Never split a surrogate pair or a `\uXXXX`/`\UXXXXXXXX` escape. Apply this to filenames, disk labels, provider notes, member paths in visible issues, review samples, and user-controlled field values before composing a CAB sentence. Escape untrusted error-detail substitutions separately (cap an OS message at 256 displayed units); preserve deliberate line breaks in templates. Keep raw values for lookups, grants and identities. The same composed message is drawn and spoken. Numbers and sizes are written by the formatting engine
  (`docs/design/localization/FORMATTING.md` §2 and §4): digits are grouped by the regional format; the size wording is
  the application's. A number that counts things starts at 1 (the first CAB folder is "CAB folder 1"). `{size}` is a byte
  count ("1 byte", "976.6 KB", "12.4 MB"). A window or memory size inside `{method}` is 2 to the power of the exponent,
  written as a whole number of KiB below 1 MiB and of MiB from there ("32 KiB", "1 MiB", "2 MiB"), as in CAB-P-09.
  `{limit}` and `{margin}` are limits of the format, whose values stand below the table; `{f3}` and `{f5}` are the keys F3
  and F5. This document's own rows name some numbers `{n}`, `{m}`, `{k}` and `{files}`.
- **Lists of names.** A text that reports several names gives their number; the names follow as the existing sample
  list of job reviews (`ArchiveJobReviewText.Samples`), which the dialogs already format and read aloud.
- **Singular.** Where a number can be 1, the message is a plural message, and its row shows the plural; for one, the
  noun and its verb stand in the singular ("1 file", "1 folder", "1 CAB folder is", "1 data block", "1 minute", "1 file
  name", "1 cabinet", "1 byte", "1 line"). Where more than the noun and its verb change, the table below gives the
  English text for one; in a text with two numbers each part follows its own number. The tests cover both forms.

  <!-- l10n:begin cab-1-1 -->
  | ID | Text when the number is 1 |
  |---|---|
  | CAB-RV-02 | A cabinet stores files only. {count} folder would hold no file in it and will not be added. Everything else is added as planned. |
  | CAB-RV-02m | A cabinet stores files only. {count} folder would hold no file in it and will not be added; it and the folders above it stay where they are. Everything else is moved as planned. |
  | CAB-RV-05 | A cabinet stores times from 1980 to 2107. {count} of the files has a time outside that range; it will be stored with the nearest time a cabinet can hold. |
  | CAB-RV-04 (`{affected}` is 1) | {affected} of {total} data blocks has no checksum. Files that depend on it could already be damaged. FileCat will calculate new checksums when it recompresses the data. |
  | CAB-RV-07 | {count} folder will no longer exist in the cabinet, because no file remains in it. |
  | CAB-RV-10 | {count} file name that is stored without a UTF-8 mark will be stored as UTF-8, with the characters FileCat shows. Windows' extrac32 does not read UTF-8 names. |
  | CAB-RV-14 | {count} folder that holds no file was not stored. |
  | CAB-RV-15 (`{count}` is 1) | Archive saved; moved {files} and {folders}; {count} folder that holds no file was left where it is. |
  | CAB-N-02 (`{count}` is 1) | This set of cabinets is not complete here ({reason}). The files of the {count} cabinet that was found are shown; files stored in the others are missing from this list or cannot be opened. |
  | CAB-N-10 | There is {count} more listing note. |
  | CAB-T-02 | “{archive}” had {count} file decode successfully using a data block without a checksum. Its integrity could not be verified. |
  | CAB-T-06 | {count} data block of “{archive}” is larger than Windows accepts. Windows' own tools may refuse this cabinet. |
  <!-- l10n:end -->

  CAB-T-01 has two numbers: its first sentence follows `{total}` ("had 1 of 1 file pass"), its second the number of the
  files that passed, which for one begins with "Its data".
- **Max.** The largest length in characters after substitution, with every placeholder at its longest: a name
  (`{name}`, `{archive}`) at 80 characters; a number (`{count}`, `{block}`, `{folder}`, `{passed}` and the others) at 13;
  a limit of the format at its value; a key at its name; `{size}` at 12; `{major}` and `{minor}` at 3; `{hexadecimal}`
  and `{code}` at 10; `{method}` at 59 ("Quantum, level 15, memory exponent 31, reserved bits 0xE000"); `{attributes}` at 56 (all five words); `{bytes}` at 191 (64 bytes); `{type}` at 80
  (a resource type's name of at most 64 characters, C-HOST-NAME-PART, escaped and shortened like a name);
  `{language}` at 64 (a language's name, C-HOST-NAME-PART; a language ID has at most 5 digits); `{text}` at the longest CAB-RO text; a `{reason}`
  or `{detail}` at its longest alternative, which for CAB-T-03 and CAB-T-15 is the longest CAB-E text followed by
  a space and CAB-E-RESERVE. It is computed from the text and is a property test in `TESTS.md`
  (`CabTextTests.Texts_fit_their_maximum`). Texts in dialogs, job
  decisions, the Info view and job reports wrap; a text in the panel banner wraps too (the banner is a wrapping text
  block).
- **Words.** The interface says "cabinet" for a CAB file and "CAB folder" for a compression unit. Every text that
  uses "CAB folder" explains it once ("a group of files compressed together"), except inside the Info view, whose
  header line explains it. "Folder" alone always means a directory. The compression level the Pack dialog calls
  "Smaller" is called "the Smaller level" everywhere.
- **Accessible names.** A control's accessible name is its visible label without the colon, unless this file gives
  another. A text shown as a job issue or in a dialog body is announced by the existing mechanisms. The list's
  accessible status and help include the advisory notes of a completed, issue-free root, whether it has files or
  is empty (main plan §5.2.4). The existing banner shows the full text.
- **Open questions.** Texts that an open question of the main plan (§10.2) would change or remove: CAB-P-03 (OQ-2);
  CAB-RV-09 (OQ-5); CAB-N-03 (OQ-8). OQ-1 was answered on 1 December 2026: FileCat does not decode Quantum (main plan
  §10.2), so CAB-RO-18 and CAB-E-QTM-NONE are the permanent Quantum texts, and the texts that only a Quantum decoder
  would show (CAB-OP-07, CAB-E-QTM-MATCH, CAB-E-QTM-SHORT and CAB-REL-01q) were removed.
- **Keys.** No new command and no new key. Existing keys that reach CAB behavior: Enter, Ctrl+PgDn, F3, F4, F5, F6,
  F7, F8, F2, Alt+F5 (Pack), and the commands Unpack and Test archive integrity.

## 2. Refusals and reviews

### 2.1 Why a cabinet is read-only (CAB-RO)

Shown as the reason when Delete, Rename, Edit, or a copy or move into the cabinet is unavailable, and as the job's
message when the assessment of a cabinet refuses it (main plan §4.5).

<!-- l10n:begin cab-2-1 -->
| ID | Text | Max |
|---|---|---|
| CAB-RO-01 | This cabinet is one part of a set of cabinets. FileCat reads a whole set but does not change its parts. | 103 |
| CAB-RO-02 | This cabinet uses header fields that the format reserves. FileCat does not know what they mean, so it does not change the cabinet. | 130 |
| CAB-RO-03 | This cabinet's header has flags FileCat does not know, so it does not change the cabinet. | 89 |
| CAB-RO-04 | This file has data after the end of the cabinet that is not a digital signature. FileCat does not carry such data over, so it does not change the cabinet. | 154 |
| CAB-RO-05 | This cabinet is damaged, or its structure is inconsistent. FileCat does not change a damaged cabinet. Test archive integrity shows what is wrong. | 145 |
| CAB-RO-06 | This cabinet is not laid out the way Windows' tools write cabinets. FileCat reads it but does not change it. | 108 |
| CAB-RO-07 | This cabinet has more than {limit} CAB folders (groups of files compressed together). FileCat reads it but does not change it. | 124 |
| CAB-RO-08 | A CAB folder of this cabinet (a group of files compressed together) states compression settings outside the documented range. FileCat does not change the cabinet. | 162 |
| CAB-RO-09 | A CAB folder of this cabinet (a group of files compressed together) uses a compression method FileCat does not know. FileCat does not change the cabinet. | 153 |
| CAB-RO-10 | A file in this cabinet has attribute bits that the format reserves. FileCat does not know what they mean, so it does not change the cabinet. | 140 |
| CAB-RO-11 | A file name in this cabinet is marked as UTF-8 but is not valid UTF-8. FileCat does not change the cabinet. | 107 |
| CAB-RO-12 | A file name in this cabinet cannot be used safely: it is an absolute path, or contains "..", a drive, a colon, a control character or a reserved name. FileCat does not change the cabinet. | 187 |
| CAB-RO-13 | Two files in this cabinet share the same stored data. FileCat does not change the cabinet. | 90 |
| CAB-RO-14 | This cabinet is signed and also reserves other space in its header, in its CAB folders (groups of files compressed together) or in its data blocks. FileCat does not rewrite that combination, so it does not change the cabinet. | 225 |
| CAB-RO-15 | A data block of this cabinet is larger than Windows accepts. FileCat reads the cabinet but does not change it. | 110 |
| CAB-RO-16 | This cabinet contains stored data that belongs to no file. FileCat does not carry such data over, so it does not change the cabinet. | 132 |
| CAB-RO-17 | A data block of this cabinet contains bytes that its compression does not use. FileCat does not carry such data over, so it does not change the cabinet. | 152 |
| CAB-RO-18 | This cabinet uses Quantum compression, which this version of FileCat does not read. FileCat does not change the cabinet. | 120 |
| CAB-RO-19 | A file in this cabinet has the same name as a folder that other files of the cabinet lie in. FileCat does not change the cabinet. | 129 |
| CAB-RO-20 | This cabinet's header refers to a digital signature that is not where the header says. FileCat does not change the cabinet. | 123 |
| CAB-RO-NEXT | Use {f5} to copy any files FileCat can read. | 42 |
<!-- l10n:end -->

`{limit}` of CAB-RO-07 is 1,024. CAB-RO-NEXT follows the other CAB-RO texts, after one space:

| Where the text is shown | Suffix |
|---|---|
| A CAB-specific reason for a transfer into the cabinet, Delete, Rename or Edit, a row's problem, a refused command or a job's message | CAB-RO-NEXT |
| The Test report (CAB-T-11) | None |

### 2.2 Why an operation is refused (CAB-OP)

Shown in the dialog or job that asked for the operation; nothing was changed.

<!-- l10n:begin cab-2-2 -->
| ID | Text | Max |
|---|---|---|
| CAB-OP-01 | A cabinet can hold at most {limit} files. This change would make {count}. | 78 |
| CAB-OP-02 | The name “{name}” is too long for a cabinet: a name with its folders can take at most 255 bytes, and this one takes {count}. | 204 |
| CAB-OP-03 | “{name}” is larger than a cabinet can store as one file ({limit} minus {margin}). | 151 |
| CAB-OP-04 | FileCat cannot be sure that this cabinet stays within the format's limit of {limit}: {size} of data can need more in the worst case. Put fewer files into one cabinet. | 170 |
| CAB-OP-05 | This change would give the cabinet more than {limit} CAB folders (groups of files compressed together). Pack the files into a new cabinet instead. | 144 |
| CAB-OP-06 | This cabinet reserves space for another program's data in its CAB folders (groups of files compressed together) or in its data blocks. FileCat can rename files in it, but it cannot add, replace or delete files that have content: it would have to write or drop such data, and it does neither. | 291 |
| CAB-OP-08 | A cabinet cannot hold an empty folder: it stores files only, and a folder exists while a file is inside it. Copy or move files to the path you want instead. | 156 |
| CAB-OP-09 | Only folders without files were selected, and a cabinet stores files only. Nothing was packed. | 94 |
| CAB-OP-10a | Packing {size} with LZX at this level needs more processing time than FileCat allows for one archive job. Pack fewer files into one cabinet, or choose the Normal level or MSZIP. | 183 |
| CAB-OP-10b | This change would compress {size} with LZX, which needs more processing time than FileCat allows for one archive job. A change compresses again every CAB folder (a group of files compressed together) that it touches, and it compresses the files it adds. Add fewer files at once, or copy the files out with {f5} and pack a new cabinet. | 338 |
| CAB-OP-11 | The CAB folder (a group of files compressed together) that holds “{name}” would grow beyond what one CAB folder can store ({limit} minus {margin}). | 217 |
<!-- l10n:end -->

CAB-OP-10a is used when the job creates a cabinet, CAB-OP-10b when it changes one; `{size}` is the number of bytes
the job would encode as LZX.

Placeholders. When several names qualify, a text names the first of them in the order of the output's file entries
(main plan §4.6 rules 6 and 7). CAB-OP-01: `{count}` is the number of files the result would hold. CAB-OP-02:
`{name}` is the new path of the first file whose stored name would be too long (for a folder rename, a file below
the folder) and `{count}` the number of bytes that name would take. CAB-OP-03:
`{name}` is the name the file would get in the cabinet. CAB-OP-04: `{size}` is the uncompressed size of all data the
result would hold. (CAB-OP-07 was removed with Quantum decoding; a cabinet with a Quantum CAB folder is read-only,
CAB-RO-18.) CAB-OP-11: `{name}` is the first replaced file of the first
CAB folder, in the output's order, that would grow beyond the limit. `{limit}` is 65,535 in CAB-OP-01, 1,024 in CAB-OP-05
and 2 GiB in the others; `{margin}` is 32 KiB.

### 2.3 Reviews (CAB-RV)

**Decisions of the job** (main plan §5.8.1). Cancel is the initial action; the Proceed button is danger-styled as for
every job decision; "apply to all" is not offered.

<!-- l10n:begin cab-2-3 -->
| ID | Title | Proceed label | Text | Max |
|---|---|---|---|---|
| CAB-RV-01 | Remove the digital signature? | Remove signature | The cabinet “{archive}” is digitally signed. Changing it removes the signature: the rebuilt cabinet is unsigned, and FileCat does not sign cabinets. Programs that require the signature, Windows among them, will then reject the file; an installer that checks this cabinet will fail. The signed original stays untouched until the rebuilt cabinet has been checked; then it is replaced, and FileCat cannot bring it back. To keep it, cancel and copy the cabinet first. | 534 |
| CAB-RV-02 | Leave out folders without files? | Continue without them | A cabinet stores files only. {count} folders would hold no file in it and will not be added. Everything else is added as planned. | 135 |
| CAB-RV-02m | Leave out folders without files? | Continue without them | A cabinet stores files only. {count} folders would hold no file in it and will not be added; they and the folders above them stay where they are. Everything else is moved as planned. | 188 |
| CAB-RV-05 | Store adjusted times? | Store adjusted times | A cabinet stores times from 1980 to 2107. {count} of the files have a time outside that range; each will be stored with the nearest time a cabinet can hold. | 162 |
| CAB-RV-11 | Review this cabinet change | Continue | The lines of the next two tables that apply, one per line | — |
<!-- l10n:end -->

CAB-RV-01 is always a decision of its own, asked before the others. CAB-RV-02 (CAB-RV-02m for a move), CAB-RV-05 and
CAB-RV-11 are parts of the job's existing combined decision: alone, a part shows its own title and label; together
with other parts, the existing combined title "Review this archive change" and the existing combined label are used,
and each part's text is one bullet. The names of the folders of CAB-RV-02 and CAB-RV-07 follow as the sample list.

**Lines of CAB-RV-11**, in this order when they apply:

| ID | Text | Applies | Max |
|---|---|---|---|
| CAB-RV-03 | Cabinet: {n} CAB folders are copied unchanged, {m} ({size}) are compressed again, {k} are removed, a new one is added ({size}, {method}). A CAB folder is a group of files compressed together. | Always when the part is shown. A portion whose number is zero is left out, and so is the new one when no file with data is added. The words "CAB folders" ("CAB folder" for 1) go with the first portion shown, and the new one shown alone reads "a new CAB folder is added ({size}, {method})". When no portion applies, the line is left out | 284 |

<!-- l10n:begin cab-2-4 -->
| ID | Text | Applies | Max |
|---|---|---|---|
| CAB-RV-04 | {affected} of {total} data blocks have no checksum. Files that depend on these blocks could already be damaged. FileCat will calculate new checksums when it recompresses the data. | A CAB folder that is compressed again has a block without a checksum | 188 |
| CAB-RV-06 | Compressing {size} with LZX can take up to {count} minutes of processing time. | `ExtraCpu` is at least C-CAB-CPU-NOTICE (60 seconds). `{size}` is the facts' `LzxEncodedBytes`; `{count}` is `ExtraCpu` in whole minutes, rounded up | 90 |
| CAB-RV-07 | {count} folders will no longer exist in the cabinet, because no file remains in them. | The facts' `VanishedDirectories` is above 0: a directory of the source has no file below it in the result, and the request named neither it nor a directory above it in a folder delete or a folder rename (main plan §5.8.1) | 91 |
| CAB-RV-10 | {count} file names that are stored without a UTF-8 mark will be stored as UTF-8, with the characters FileCat shows. Windows' extrac32 does not read UTF-8 names. | `CabNames.TryRename` re-encoded a name (`FORMAT.md` A.6) | 166 |
<!-- l10n:end -->

Messages of CAB-RV-03:

<!-- l10n:begin cab-2-5 -->

| ID | Text | Notes |
|---|---|---|
| CAB-RV-03 | Cabinet: {portions}. A CAB folder is a group of files compressed together. | {portions}: a list such as “3 CAB folders are copied unchanged, 2 (1.5 KB) are compressed again, a new one is added (4 KB, LZX 2 MiB)”. |
| CAB-RV-03a#one | {count} CAB folder is copied unchanged | The first part of the list that follows “Cabinet: ”: what a change will do. A CAB folder is a group of files compressed together. |
| CAB-RV-03a#other | {count} CAB folders are copied unchanged | The first part of the list that follows “Cabinet: ”: what a change will do. A CAB folder is a group of files compressed together. |
| CAB-RV-03b[first]#one | {count} CAB folder ({size}) is compressed again | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 2 (1.5 KB) are compressed again”. |
| CAB-RV-03b[first]#other | {count} CAB folders ({size}) are compressed again | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 2 (1.5 KB) are compressed again”. |
| CAB-RV-03b[later]#one | {count} ({size}) is compressed again | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 2 (1.5 KB) are compressed again”. |
| CAB-RV-03b[later]#other | {count} ({size}) are compressed again | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 2 (1.5 KB) are compressed again”. |
| CAB-RV-03c[first]#one | {count} CAB folder is removed | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 1 is removed”. |
| CAB-RV-03c[first]#other | {count} CAB folders are removed | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 1 is removed”. |
| CAB-RV-03c[later]#one | {count} is removed | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 1 is removed”. |
| CAB-RV-03c[later]#other | {count} are removed | A part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders are copied unchanged, 1 is removed”. |
| CAB-RV-03d[first] | a new CAB folder is added ({size}, {method}) | The last part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together). {method}: a compression method, for example “LZX 2 MiB”. |
| CAB-RV-03d[later] | a new one is added ({size}, {method}) | The last part of the list that follows “Cabinet: ”: what a change will do. Only the first part names the CAB folders (groups of files compressed together). {method}: a compression method, for example “LZX 2 MiB”. |

<!-- l10n:end -->

The part CAB-RV-11 is shown when CAB-RV-04, CAB-RV-06, CAB-RV-07 or CAB-RV-10 applies. `{method}` is the form of
CAB-D-09. When no decision is shown, the job proceeds without a question, as it does for the other formats.

**After the job.** CAB-RV-13 and CAB-RV-14 are appended to the job's summary, each after one space and in this
order; CAB-RV-15 replaces a summary of the move (main plan §5.8.1):

| ID | Text | Applies | Max |
|---|---|---|---|
| CAB-RV-13 | Cabinet: {n} CAB folders copied unchanged, {m} ({size}) compressed again, {k} removed, a new one added ({size}, {method}). | Every cabinet job that published its result; portions, and the place of the words "CAB folders", as for CAB-RV-03 ("a new CAB folder added" alone); not appended when no portion applies | 215 |

<!-- l10n:begin cab-2-6 -->
| ID | Text | Applies | Max |
|---|---|---|---|
| CAB-RV-14 | {count} folders that hold no file were not stored. | CAB-RV-02 was accepted and the job was not a move | 56 |
| CAB-RV-15 | Archive saved; moved {files} and {folders}; {count} folders that hold no file were left where they are. | A move whose only kept sources are the omitted folders of CAB-RV-02m and their necessary ancestors. `{count}` includes the omitted folders only; `{files}` and `{folders}` are the counted forms of the existing move summary ("12 original files", "3 folders") | 142 |
| CAB-RV-12 | This folder holds no file, so the cabinet does not store it. It was left where it is. | Info issue for each folder of CAB-RV-02m after a move | 85 |
<!-- l10n:end -->

Messages of CAB-RV-13:

<!-- l10n:begin cab-2-7 -->

| ID | Text | Notes |
|---|---|---|
| CAB-RV-13 | Cabinet: {portions}. | The end of a finished job's summary. {portions}: a list such as “3 CAB folders copied unchanged, 2 (1.5 KB) compressed again, a new one added (4 KB, LZX 2 MiB)”. |
| CAB-RV-13a#one | {count} CAB folder copied unchanged | The first part of the list that follows “Cabinet: ”: what a finished job did. A CAB folder is a group of files compressed together. |
| CAB-RV-13a#other | {count} CAB folders copied unchanged | The first part of the list that follows “Cabinet: ”: what a finished job did. A CAB folder is a group of files compressed together. |
| CAB-RV-13b[first]#one | {count} CAB folder ({size}) compressed again | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 2 (1.5 KB) compressed again”. |
| CAB-RV-13b[first]#other | {count} CAB folders ({size}) compressed again | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 2 (1.5 KB) compressed again”. |
| CAB-RV-13b[later]#one | {count} ({size}) compressed again | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 2 (1.5 KB) compressed again”. |
| CAB-RV-13b[later]#other | {count} ({size}) compressed again | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 2 (1.5 KB) compressed again”. |
| CAB-RV-13c[first]#one | {count} CAB folder removed | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 1 removed”. |
| CAB-RV-13c[first]#other | {count} CAB folders removed | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 1 removed”. |
| CAB-RV-13c[later]#one | {count} removed | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 1 removed”. |
| CAB-RV-13c[later]#other | {count} removed | A part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together): “3 CAB folders copied unchanged, 1 removed”. |
| CAB-RV-13d[first] | a new CAB folder added ({size}, {method}) | The last part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together). {method}: a compression method, for example “LZX 2 MiB”. |
| CAB-RV-13d[later] | a new one added ({size}, {method}) | The last part of the list that follows “Cabinet: ”: what a finished job did. Only the first part names the CAB folders (groups of files compressed together). {method}: a compression method, for example “LZX 2 MiB”. |

<!-- l10n:end -->

**Hints before a job is submitted**, shown when the cabinet carries a signature:

<!-- l10n:begin cab-2-10 -->
| ID | Where | Text | Max |
|---|---|---|---|
| CAB-RV-08 | The delete confirmation, the rename confirmation, the question of Pack onto an existing cabinet, the commit confirmation, and the destination dialog of F5 and F6 | This cabinet is digitally signed. The change removes its signature; the job asks you to confirm that before it rebuilds the cabinet. | 132 |
| CAB-RV-08e | Notice when an edit of a member of a signed cabinet starts (F4) | This cabinet is digitally signed. Committing your edit will remove its signature; FileCat asks before it does. | 110 |
| CAB-RV-09 | Appended to the existing notice after Save copy of an edit session whose archive is a cabinet | The cabinet itself was not changed. | 35 |
| CAB-RV-18 | Save copy of a CAB member selected an occupied destination, including one created while the dialog was open | Choose a new file name for the edited copy. FileCat needs a destination it can create without replacing another file. | 117 |
| CAB-RV-19 | The selected CAB Save copy destination lacks atomic no-replace publication | This location cannot save the edited copy without risking replacement of an existing file. Choose a different location. | 119 |
<!-- l10n:end -->

After review admits the changed edit and any exact-member rebase is accepted, a signed cabinet's commit asks
`ConfirmAsync(CAB-RV-16, CAB-RV-08, CAB-RV-17)` before preparing the commit copy. A member conflict or an unchanged edit keeps its existing outcome.

<!-- l10n:begin cab-2-11 -->
| ID | Where | Text | Max |
|---|---|---|---|
| CAB-RV-16 | Title of the commit confirmation | Commit into a signed cabinet | 28 |
| CAB-RV-17 | Its confirming button | Commit | 6 |
<!-- l10n:end -->

**Guards.** Messages of exceptions that a correct build never shows:

<!-- l10n:begin cab-2-8 -->
| ID | Text | Max |
|---|---|---|
| CAB-RV-G1 | This cabinet is digitally signed. Confirm the loss of its signature before it is changed. | 89 |
| CAB-RV-G2 | Review the folders a cabinet does not store before continuing. | 62 |
| CAB-RV-G3 | Review the times a cabinet cannot store before continuing. | 58 |
<!-- l10n:end -->

**Verification failure**

<!-- l10n:begin cab-2-9 -->
| ID | Text | Max |
|---|---|---|
| CAB-V-01 | The check of the rebuilt cabinet found that a CAB folder (a group of files compressed together) which had to be copied unchanged differs from the original. Nothing was published; the original cabinet is unchanged. | 213 |
| CAB-V-02 | A rebuilt data block has an incorrect checksum field. FileCat stopped before publishing the cabinet. | 100 |
<!-- l10n:end -->

## 3. Pack dialog

The existing archive creation dialog (`ArchiveCreationDialog`) gains the format entry "CAB" and, while it is selected,
these rows between the format row and the existing compression row. Protection rows are hidden for CAB.

| Order | Control | Label (accessible name) | Choices (default first) | Visible |
|---|---|---|---|---|
| 1 | Combo box | "CAB method:" ("CAB method"; CAB-P-01) | CAB-P-08 | Format is CAB |
| 2 | Combo box | "LZX window:" ("LZX window"; CAB-P-02) | CAB-P-09 | Method is LZX |
| 3 | Combo box (the existing compression row) | The existing label | CAB-P-10 | Method is LZX or MSZIP |
| 4 | Text block | CAB-P-03 | — | Format is CAB |

<!-- l10n:begin cab-3-2 -->
| ID | Text | Max |
|---|---|---|
| CAB-P-03 | LZX favors size and takes longer; MSZIP is fast; Stored does not compress. FileCat records the files' read-only, hidden, system and archive attributes in the cabinet. Windows' own tools restore them; FileCat's extraction does not. Times are stored as local clock time in steps of two seconds. Folders without files are not stored. | 330 |
| CAB-P-03u | LZX favors size and takes longer; MSZIP is fast; Stored does not compress. A file without write permission is recorded as read-only. Times are stored as local clock time in steps of two seconds. Folders without files are not stored. | 232 |
| CAB-P-04 | LZX favors size and takes longer. MSZIP is fast. Stored does not compress. Windows reads all three. | 99 |
| CAB-P-05 | A larger window finds repeats that lie further apart. {largest} is the largest a cabinet allows. | 92 |
| CAB-P-06 | This cabinet exists. The files are added to it, compressed the way the cabinet already is; the method and level chosen here are not used. | 137 |
<!-- l10n:end -->

| ID | Text | Max |
|---|---|---|
| CAB-P-08 | LZX; MSZIP; Stored | 18 |
| CAB-P-09 | 2 MiB; 1 MiB; 512 KiB; 256 KiB; 128 KiB; 64 KiB; 32 KiB | 55 |
| CAB-P-10 | For LZX: Normal; Smaller (much slower). For MSZIP: Normal; Fast; Smaller | 72 |

The question of Pack onto an existing cabinet, after the dialog:

<!-- l10n:begin cab-3-1 -->
| ID | Text | Max |
|---|---|---|
| CAB-P-07 | Add to “{archive}”: {name}? The files are compressed the way this cabinet already is; the method and level chosen in the dialog are not used. The complete cabinet is rebuilt and verified before saving. Existing names are reviewed in the job. | 386 |
<!-- l10n:end -->

- CAB-P-08, CAB-P-09 and CAB-P-10 are the choices of the three boxes, each list separated here by semicolons, the
  default first; the format entry itself is CAB-D-20. The window sizes stand for the exponents 21 to 15.
- CAB-P-03 is the text block on Windows, CAB-P-03u on Linux and macOS.
- `{largest}` in CAB-P-05 is the size of the largest window, 2 MiB.
- CAB-P-04 (method box) and CAB-P-05 (window box) are each set as the control's tooltip and, with the same text, as
  its `AutomationProperties.HelpText`, so that keyboard and screen-reader users get them too.
- CAB-P-07 replaces the existing question of Pack onto an existing archive when the format is CAB; `{name}` there is
  the dialog's existing summary of the selection. It stands after a colon, because a counted summary has no form that
  fits inside a sentence of every language (`docs/design/localization/CONVERSION_RULES.md`, C-07); until the
  localization the question began "Add {name} to “{archive}”?". CAB-P-06 replaces CAB-P-03 only when the dialog is
  shown again after the target was found to exist (`MarkExistingTarget`); rows 1 to 3 are then disabled.
- When the method changes, the level stays if the new method offers it and becomes Normal otherwise.
- The window choice is kept while the dialog is open when the user switches method away from LZX and back.
- Keyboard: initial focus is the existing archive path field. From the format box the order is method, window, compression, the existing "What is included" expander, then the
  dialog's buttons ("Pack" and "Cancel"). Each combo box opens with Alt+Down and F4 as the existing ones do.
  Changing the method keeps the focus on the method box.
- Layout at the smallest supported window: the dialog is qualified at 640 × 480 with text scale 100, 125, 150 and 200
  percent. With CAB and LZX selected (all four rows visible) the buttons and the last CAB control stay reachable by
  keyboard and are scrolled into view when focused; the existing viewport test's rule applies to the CAB entry as to
  every entry of the format box. WP-W8 exercises the actual signature and omission decisions at those scales, with long escaped names and expanded action labels. Use the existing wrapping dialog body and responsive button host. Keep Cancel default, focused and bound to Escape. Proceed uses the existing `Button.danger` resources `FcDangerFill` and `FcOnDanger` in normal, pointer and pressed states. The button label and initial spoken help identify the consequence. Apply `ThemeAudit` text/focus contrast checks in the shipped themes and system high contrast.
- The problem line of the dialog shows, for CAB and before the dialog can be confirmed, CAB-OP-01, CAB-OP-03 or
  CAB-OP-04 when the measured selection (main plan §5.8.2) certainly breaks that limit; `{name}` of CAB-OP-03 is then
  the estimate's `LargestFileName`, `{count}` of CAB-OP-01 its `Files` and `{size}` of CAB-OP-04 its `Bytes`. CAB-OP-02, CAB-OP-09 and
  every other refusal are messages of the job.

## 4. Info view of a cabinet

Shown in the viewer's Info mode for a cabinet (`CabInspector`); for a cabinet the viewer opens in Info mode by
itself, as it does for a program. The report has the shape of every inspector's report: a format line, then
sections of fields (a name and a value) and lines. Each row of the tables below is one field: the text before the
first colon is the field's name, the rest its value. A row whose condition is not met is not shown.

Format line (CAB-D-01): `Microsoft cabinet (CAB), version {major}.{minor}`. It is always given: the inspector takes
only content with the cabinet signature and version 1.3. A header that `CabHeader.Read` refuses gives the format
line and the warning with the error's text, and no section.

**Section "Cabinet"**

| ID | Field | Condition | Max |
|---|---|---|---|
| CAB-D-02 | Size: {size} stated in the header; the file has {size} | Always | 66 |
| CAB-D-03 | Contents: {count} files in {n} CAB folders (a CAB folder is a group of files compressed together) | Always | 113 |
| CAB-D-04 | Set: cabinet number {n} of a set (set ID {count}); previous: “{name}” on the disk “{name}”; next: “{name}” on the disk “{name}” | A set flag is set; a missing neighbour is left out; `{n}` is `iCabinet` + 1 | 439 |
| CAB-D-05 | Header flags: {hexadecimal}; unknown flags: {hexadecimal} | Always; the unknown part only when a bit above 0x0004 is set | 51 |
| CAB-D-06 | Reserved header fields in use: {hexadecimal}, {hexadecimal}, {hexadecimal} | Any of the three is not zero | 65 |
| CAB-D-07 | Reserved space: header {count} bytes, each CAB folder {count} bytes, each data block {count} bytes | The reserve flag is set | 116 |
| CAB-D-08 | Header reserve (first 64 bytes): {bytes} | `cbCFHeader` > 0 and the reserve is not a signature reference; `{bytes}` is up to 64 bytes in hexadecimal, separated by spaces | 224 |
| CAB-D-11 | Names: {count} marked as UTF-8, {n} with bytes outside ASCII and no mark (shown as Western European text) | Any file has such a name | 121 |
| CAB-D-12 | Attributes used: {attributes}; reserved attribute bits: {hexadecimal} | Always; the reserved part only when a reserved bit is set | 110 |
| CAB-D-13 | Data after the cabinet: {size} | Bytes after `cbCabinet` that are not a signature | 36 |
| CAB-D-14 | File list: damaged after {count} files ({detail}) | The table is cut short; `{detail}` as in CAB-N-07 | 83 |

`{attributes}` lists, separated by ", ", those of "read-only", "hidden", "system", "archive", "run after extraction"
that at least one file has, or "none". In CAB-D-03 `{count}` is the header's `cFiles` and `{n}` its `cFolders`, also when
the file list is cut short; CAB-D-14 then gives the number of entries read. The neighbour and disk names of CAB-D-04
are the header's strings decoded by `CabNames` rule 2 and shortened by `CabTexts.ShortName`; the Info view shows
every field value through the App's safe-name formatting, as for every inspector.

**Section "CAB folders"** (lines, not fields; the section is left out when the cabinet has no CAB folder)

| ID | Line | Condition | Max |
|---|---|---|---|
| CAB-D-09 | CAB folder {n}: {method}, {count} data blocks, data at offset {m}; reserve: {bytes} | One line per CAB folder, at most 64 (C-CAB-DETAILS-FOLDERS); the reserve part only when `cbCFFolder` > 0 | 344 |
| CAB-D-09a | … and {count} more CAB folders | More than 64 | 36 |

`{method}` is written by `CabTexts.Method(typeCompress)` in every text that has it (CAB-D-09, CAB-D-10, CAB-E-METHOD,
CAB-T-05). It follows the method in bits 0 to 3 of `typeCompress`: 0 is "stored"; 1 is "MSZIP"; 3 with a window
exponent from 15 to 21 is "LZX {size}" ("LZX 2 MiB"), with any other exponent "LZX, window exponent {n}"; 2 with a
memory exponent from 10 to 21 is "Quantum, level {n}, memory {size}", with any other exponent "Quantum, level {n},
memory exponent {n}"; 4 to 15 is "unknown method {n}". When a bit that `FORMAT.md` A.4 leaves undefined for the
method is set (the mask 0xFFF0 for stored, MSZIP and an unknown method, 0xE0F0 for LZX, 0xE000 for Quantum),
", reserved bits {hexadecimal}" follows with those bits. `{hexadecimal}` is, in every text, `0x` and upper-case
hexadecimal digits: four for a 16-bit value (bits of `typeCompress`, header flags, attribute bits) and eight for a
32-bit value (a reserved header field, a Windows result code).

**Member details** in the panel's Details column, which becomes a column the user can choose for any panel (main plan
§5.2.4), and in the row's spoken description:

| ID | Format | Example | Max |
|---|---|---|---|
| CAB-D-10 | {method} · CAB folder {n} of {count} · {attributes} | LZX 2 MiB · CAB folder 2 of 3 · read-only, archive | 162 |
| CAB-D-10x | no valid CAB folder · {attributes} | no valid CAB folder · archive | 78 |

`{method}` as above, without reserved bits. `{n}` counts CAB folders from 1; in a set it counts the CAB folders of the
whole set. `{attributes}` lists the words above for the attributes the file has; when it has none, that part and its
separator are left out. CAB-D-10x is the form for an entry whose CAB folder index is not valid (plan §3.2).

Messages of the rows of this section:

<!-- l10n:begin cab-4-1 -->

| ID | Text | Notes |
|---|---|---|
| CAB-D-01 | Microsoft cabinet (CAB), version {version} | The first line of the report about a cabinet, an archive format of Microsoft. {version}: the version of the format. |
| CAB-D-02 | {stated} stated in the header; the file has {actual} | The value of “Size” in the report about a cabinet. The two sizes differ when a file was cut short or has more data at its end. |
| CAB-D-03#one | {count} file | The first words of the value of “Contents”: “3 files in 2 CAB folders (…)”. |
| CAB-D-03#one | {files} in {count} CAB folder (a CAB folder is a group of files compressed together) | The value of “Contents” of a cabinet. {files}: how many files it holds, “3 files”. |
| CAB-D-03#other | {count} files | The first words of the value of “Contents”: “3 files in 2 CAB folders (…)”. |
| CAB-D-03#other | {files} in {count} CAB folders (a CAB folder is a group of files compressed together) | The value of “Contents” of a cabinet. {files}: how many files it holds, “3 files”. |
| CAB-D-04 | cabinet number {number} of a set (set ID {id}) | The value of “Set”. {id}: the number that all cabinets of the set share. |
| CAB-D-04 | previous: “{cabinet}” on the disk “{disk}” | A part of the value of “Set”, after a semicolon: the cabinet before this one. {cabinet}: its file name. {disk}: the name of the disk that it is on. |
| CAB-D-04 | next: “{cabinet}” on the disk “{disk}” | A part of the value of “Set”, after a semicolon: the cabinet after this one. {cabinet}: its file name. {disk}: the name of the disk that it is on. |
| CAB-D-05 | unknown flags: {flags} | A part of the value of “Header flags”, after a semicolon: the bits that FileCat does not know. |
| CAB-D-07#one | header {count} byte | A part of a list, the value of “Reserved space”: how much room the cabinet's header keeps. |
| CAB-D-07#one | each CAB folder {count} byte | A part of a list, the value of “Reserved space”: how much room each CAB folder keeps. A CAB folder is a group of files compressed together. |
| CAB-D-07#one | each data block {count} byte | A part of a list, the value of “Reserved space”: how much room each block of compressed data keeps. |
| CAB-D-07#other | header {count} bytes | A part of a list, the value of “Reserved space”: how much room the cabinet's header keeps. |
| CAB-D-07#other | each CAB folder {count} bytes | A part of a list, the value of “Reserved space”: how much room each CAB folder keeps. A CAB folder is a group of files compressed together. |
| CAB-D-07#other | each data block {count} bytes | A part of a list, the value of “Reserved space”: how much room each block of compressed data keeps. |
| CAB-D-09 | reserve: {bytes} | A part of a line about a CAB folder, after a semicolon: the bytes in the room that it keeps for other programs. |
| CAB-D-09#one | CAB folder {number}: {method}, {count} data block, data at offset {offset} | A line of the report about a cabinet. A CAB folder is a group of files compressed together. {method}: how it is compressed, for example “LZX 2 MiB”. {offset}: how far from the start of the file the data begins. |
| CAB-D-09#other | CAB folder {number}: {method}, {count} data blocks, data at offset {offset} | A line of the report about a cabinet. A CAB folder is a group of files compressed together. {method}: how it is compressed, for example “LZX 2 MiB”. {offset}: how far from the start of the file the data begins. |
| CAB-D-09a#one | … and {count} more CAB folder | The last line of a list that is not shown whole. A CAB folder is a group of files compressed together. |
| CAB-D-09a#other | … and {count} more CAB folders | The last line of a list that is not shown whole. A CAB folder is a group of files compressed together. |

<!-- l10n:end -->

<!-- l10n:begin cab-4-2 -->

| ID | Text | Notes |
|---|---|---|
| CAB-D-10 | CAB folder {folder} of {count} | A part of a file's details in a cabinet, for example “LZX 2 MiB · CAB folder 2 of 3 · read-only”. A CAB folder is a group of files compressed together. |
| CAB-D-10x | no valid CAB folder | A part of a file's details in a cabinet, for example “no valid CAB folder · archive”: the file does not say in which group of compressed files it lies. |
| CAB-D-11#one | {count} marked as UTF-8 | A part of a list, the value of “Names”: how many file names say that they are in UTF-8. |
| CAB-D-11#one | {count} with bytes outside ASCII and no mark (shown as Western European text) | A part of a list, the value of “Names”: how many file names do not say in which encoding their letters are. |
| CAB-D-11#other | {count} marked as UTF-8 | A part of a list, the value of “Names”: how many file names say that they are in UTF-8. |
| CAB-D-11#other | {count} with bytes outside ASCII and no mark (shown as Western European text) | A part of a list, the value of “Names”: how many file names do not say in which encoding their letters are. |
| CAB-D-12 | reserved attribute bits: {bits} | A part of the value of “Attributes used”, after a semicolon: bits that the format keeps for later. |
| CAB-D-14#one | damaged after {count} file ({problem}) | The value of “File list”. {count}: how many files could be read before the damage. {problem}: what is wrong. |
| CAB-D-14#other | damaged after {count} files ({problem}) | The value of “File list”. {count}: how many files could be read before the damage. {problem}: what is wrong. |

<!-- l10n:end -->

The section "Signature" follows (§5).

## 5. Signature section of the Info view

The section "Signature" has the shape of the same section for programs (`EMBEDDED_AND_SIGNATURES.md` §3.2): the field
"Status", the fields "Kind" ("Authenticode (PKCS #7)") and "Size" ("{count} bytes") when the cabinet carries a
signature, the reader's fields with the labels the PE inspector already uses ("Signed by", "Issued by", "Certificate
valid", "Hash", "Program name", "Time stamp", "Signatures", and the same with the prefix "Nested signature: "), the
field "Signed hash matches the file", the child section "Certificates ({count})", and the lines below.

**Values of "Status" after a Windows check** (`EMBEDDED_AND_SIGNATURES.md` §3.4)

<!-- l10n:begin cab-5-1 -->
| ID | Text | Max |
|---|---|---|
| CAB-S-01 | FileCat's Windows verification helper reports that Windows accepted the embedded signature. Revocation was not checked. | 119 |
| CAB-S-02 | FileCat's Windows verification helper reports that Windows accepted the embedded signature and a catalog covering this file. Revocation was not checked. | 152 |
| CAB-S-03 | There is no signature area in the file. FileCat's Windows verification helper reports an accepted catalog covering this file. Revocation was not checked. The catalog signer is not shown. | 186 |
| CAB-S-04 | There is no signature area in the file. FileCat's Windows verification helper found no catalog that Windows accepted in this check. | 131 |
| CAB-S-05 | FileCat's Windows verification helper reports a digest mismatch. | 64 |
| CAB-S-06 | FileCat's Windows verification helper reports that the certificate chain ends in an untrusted root. | 99 |
| CAB-S-07 | FileCat's Windows verification helper could not build the certificate chain with the information available offline. | 115 |
| CAB-S-09 | FileCat's Windows verification helper did not accept the embedded signature (code {code}). | 97 |
| CAB-S-12 | FileCat's Windows verification helper did not accept the embedded signature (code {code}) and reports an accepted catalog covering this file. Revocation was not checked. | 176 |
<!-- l10n:end -->

| ID | Text | Max |
|---|---|---|
| CAB-S-08 | FileCat's Windows verification helper reports {reason} | 150 |

`{reason}` of CAB-S-08: CAB-S-08a "a certificate was outside its validity period at the time Windows used.";
CAB-S-08c "the signing certificate is explicitly distrusted on this computer."; CAB-S-08d "Windows does not trust the
signer for this purpose." (CAB-S-08b is not assigned.) Messages of CAB-S-08:

<!-- l10n:begin cab-5-2 -->

| ID | Text | Notes |
|---|---|---|
| CAB-S-08a | FileCat's Windows verification helper reports a certificate was outside its validity period at the time Windows used. |  |
| CAB-S-08c | FileCat's Windows verification helper reports the signing certificate is explicitly distrusted on this computer. |  |
| CAB-S-08d | FileCat's Windows verification helper reports Windows does not trust the signer for this purpose. |  |

<!-- l10n:end -->

**Values of "Status" without a Windows result** (`EMBEDDED_AND_SIGNATURES.md` §3.5)

<!-- l10n:begin cab-5-3 -->
| ID | Text | Max |
|---|---|---|
| CAB-S-30 | Signature area present. Windows verification is unavailable on this platform. | 77 |
| CAB-S-32 | The header refers to a signature that is not where it says. FileCat reads no signature from this file. | 102 |
| CAB-S-33 | Signature area present. Windows verification requires the original cabinet as a file on a local NTFS or ReFS volume. | 116 |
| CAB-S-34 | No signature in the file. | 25 |
| CAB-S-36 | No signature in the file (a catalog on this computer may still list it). | 72 |
<!-- l10n:end -->

| ID | Text | Max |
|---|---|---|
| CAB-S-31 | Present, not checked: {reason} | 91 |
| CAB-S-35 | Present, not verified: FileCat does not check signatures or trust here | 70 |
| CAB-S-37 | No signature in the file. Whether a catalog on this computer lists it was not checked: {reason} | 156 |

`{reason}` of CAB-S-31 and CAB-S-37, by the outcome of the check: `TimedOut` "Windows did not answer in time.";
`FileChanged` "the file changed during the check, or another program was writing it."; `Unavailable` "FileCat's helper
for this check is not available."; `NotACabinet` "Windows does not treat this file as a cabinet." Both also have the
reason "Windows might add a root certificate to this computer to check it.", when the helper declined to ask Windows (its code
0xA0CA0001, `EMBEDDED_AND_SIGNATURES.md` §3.3): CAB-S-31 for the embedded signature, CAB-S-37 for a catalog. When it
declined and every chain that needs a root is distrusted (its code 0xA0CA0002), the reason is the distrust: CAB-S-31 "a
certificate of the signature is distrusted on this computer.", CAB-S-37 "a certificate of its signature is distrusted on
this computer." CAB-S-35
is the PE inspector's existing text, reused. Messages of CAB-S-31 and CAB-S-37:

<!-- l10n:begin cab-5-4 -->

| ID | Text | Notes |
|---|---|---|
| CAB-S-31 | Present, not checked: Windows might add a root certificate to this computer to check it. | The value of “Status” in the section “Signature”: the file has a signature, and FileCat did not ask Windows about it. |
| CAB-S-31 | Present, not checked: a certificate of the signature is distrusted on this computer. | The value of “Status” in the section “Signature”: the file has a signature, and FileCat did not ask Windows about it. |
| CAB-S-31[fileChanged] | Present, not checked: the file changed during the check, or another program was writing it. | The value of “Status” in the section “Signature”: the file has a signature, and Windows gave no answer about it. |
| CAB-S-31[notACabinet] | Present, not checked: Windows does not treat this file as a cabinet. | The value of “Status” in the section “Signature”: the file has a signature, and Windows gave no answer about it. |
| CAB-S-31[timedOut] | Present, not checked: Windows did not answer in time. | The value of “Status” in the section “Signature”: the file has a signature, and Windows gave no answer about it. |
| CAB-S-31[unavailable] | Present, not checked: FileCat's helper for this check is not available. | The value of “Status” in the section “Signature”: the file has a signature, and Windows gave no answer about it. |

<!-- l10n:end -->

<!-- l10n:begin cab-5-5 -->

| ID | Text | Notes |
|---|---|---|
| CAB-S-37 | No signature in the file. Whether a catalog on this computer lists it was not checked: Windows might add a root certificate to this computer to check it. |  |
| CAB-S-37 | No signature in the file. Whether a catalog on this computer lists it was not checked: a certificate of its signature is distrusted on this computer. |  |
| CAB-S-37[fileChanged] | No signature in the file. Whether a catalog on this computer lists it was not checked: the file changed during the check, or another program was writing it. | The value of “Status” in the section “Signature”. Catalog: a list of files that Windows trusts. |
| CAB-S-37[notACabinet] | No signature in the file. Whether a catalog on this computer lists it was not checked: Windows does not treat this file as a cabinet. | The value of “Status” in the section “Signature”. Catalog: a list of files that Windows trusts. |
| CAB-S-37[timedOut] | No signature in the file. Whether a catalog on this computer lists it was not checked: Windows did not answer in time. | The value of “Status” in the section “Signature”. Catalog: a list of files that Windows trusts. |
| CAB-S-37[unavailable] | No signature in the file. Whether a catalog on this computer lists it was not checked: FileCat's helper for this check is not available. | The value of “Status” in the section “Signature”. Catalog: a list of files that Windows trusts. |

<!-- l10n:end -->

**Values of "Signed hash matches the file"**

<!-- l10n:begin cab-5-6 -->
| ID | Text | Max |
|---|---|---|
| CAB-S-20 | yes, the recorded digest matches the bytes FileCat covers | 57 |
| CAB-S-21 | no, the recorded digest differs from the bytes FileCat covers | 61 |
| CAB-S-22 | not compared: {reason} | 64 |
<!-- l10n:end -->

`{reason}` of CAB-S-22: "the cabinet is part of a set"; "the header reserves other space as well"; "the signature
uses a hash FileCat does not compute"; "the cabinet is larger than 128 MiB".

**Lines of the section**

<!-- l10n:begin cab-5-7 -->
| ID | Text | Shown | Max |
|---|---|---|---|
| CAB-S-10 | The signer, time stamp and certificate fields are FileCat's own reading of the file. The Windows helper reports its verification result separately. The certificate and nested signature details come from the file. | The reader's fields are shown | 228 |
| CAB-S-23 | This compares only the recorded content digest. FileCat does not verify its signature, the signer, or the separate cabinet-size hash. | The field "Signed hash matches the file" is shown | 136 |
| CAB-S-24 | FileCat's own comparison disagrees with Windows' result; rely on Windows' result. | A Windows result exists and contradicts CAB-S-20 or CAB-S-21 | 81 |
<!-- l10n:end -->

CAB-S-11 is not assigned.

## 6. Commands, Find and capability text

<!-- l10n:begin cab-6-1 -->
| ID | Where | Text | Max |
|---|---|---|---|
| CAB-C-01 | `CommandRegistry`: new description of `CommandIds.TestArchive` | Checks the selected ZIP or CAB archives, or the archive that is open: every file is decoded and checked against the checksums the archive stores; where a cabinet stores none, Test says so. | 188 |
| CAB-C-02 | Keywords of `CommandIds.TestArchive` | verify archive;integrity;check archive;test cab;test zip | — |
| CAB-C-03 | `CommandRegistry`: new description of `CommandIds.Enter` | Enters the folder or archive under the cursor. A file that is not an archive by its name is opened by its content: an archive under another name, or the cabinets inside a Windows program or installer package. | 208 |
| CAB-C-04 | Keywords of `CommandIds.Pack` | zip;cab;compress;create archive | — |
| CAB-C-05 | Keywords of `CommandIds.Unpack` | extract;unzip;decompress;unpack archive;cab | — |
| CAB-C-06 | Keywords of `CommandIds.Enter` | open as archive;look inside;cabinet;installer;msi;exe | — |
| CAB-C-07 | `CommandRegistry`: description of `CommandIds.Pack` (today "… into a new ZIP file.") | Packs the marked items (or the one under the cursor) into a new archive, or adds them to an existing one. | 105 |
<!-- l10n:end -->

<!-- l10n:begin cab-6-2 -->
| ID | Where | Text | Max |
|---|---|---|---|
| CAB-F-01 | Find window, tooltip of "Inside archives" | Also finds names inside ZIP, 7z, RAR, TAR, CAB, and the other archives FileCat opens (not their contents, and not archives inside archives) | 139 |
<!-- l10n:end -->

The words of a command's keywords are separated by semicolons. CAB-C-03 and CAB-C-06 belong to the embedded-cabinet work
(WP-E2); before it, `CommandIds.Enter` keeps having no description. Command titles, keys and menus do not change. The F1 reference is generated from the registry and
follows.

## 7. Release text

| ID | Text |
|---|---|
| CAB-REL-01r (reading release) | FileCat opens Microsoft cabinet files (`.cab`): it lists, views, extracts and tests them, including cabinets that span several files. A set is listed through its first cabinet. Test archive integrity now covers CAB as well as ZIP. The viewer's Info mode shows a cabinet's structure and whether it carries a digital signature. Cabinets compressed with Quantum are listed but not extracted. Names without a UTF-8 mark are read as Western European. Attributes stored in a cabinet are shown, not applied to extracted files. |
| CAB-REL-01e (embedded cabinets) | FileCat opens the cabinets inside Windows programs and installer packages with Ctrl+PgDn (read-only). |
| CAB-REL-01s (Windows signature check) | For a cabinet on a local disk, the Info view shows the result reported by FileCat's Windows verification helper. The check runs offline with certificate revocation checking disabled. |
| CAB-REL-01w (writing release) | FileCat creates cabinets (LZX, MSZIP or stored) and changes existing single cabinets: add, replace, rename, delete and edit. Changing a signed cabinet requires your confirmation. The saved cabinet is unsigned. Cabinets that are part of a set, and cabinets inside other files, stay read-only. A cabinet cannot hold empty folders. |
| CAB-REL-02 (downgrade) | An older FileCat does not open cabinets. It shows a restored cabinet tab as unreadable, keeps the files of an interrupted cabinet job for review, and keeps the working files of an unfinished cabinet edit. It changes none of them. |
| CAB-REL-03 (installer cabinets) | An installer package can require that a cabinet beside it carries a particular signature or hash. FileCat cannot see such a requirement from the cabinet alone. Changing a cabinet that an `.msi` refers to can make the installation fail. |

## 8. Listing, reading, Test and host texts

### 8.1 Listing notes and warnings (CAB-N)

A **warning** is reported as a listing issue: the listing is incomplete, and every consumer treats it so (the panel's
banner, Unpack's question, Find's "incomplete" mark, job issues). A **note** goes to the panel (main plan
§5.2.4), where it is shown in the banner when the listing has no issue, and to Unpack, which uses it only as its
notice for an archive without members. It never reaches Find, copies, exports or comparisons. CAB-N-04 is not assigned.

<!-- l10n:begin cab-8-1 -->
| ID | Kind | Text | Max |
|---|---|---|---|
| CAB-N-01 | Note | This is the first cabinet of a set of {count}. The files of the whole set are shown. | 90 |
| CAB-N-02 | Warning | This set of cabinets is not complete here ({reason}). The files of the {count} cabinets that were found are shown; files stored in the others are missing from this list or cannot be opened. | 307 |
| CAB-N-03 | Note | Some file names in this cabinet contain characters outside ASCII without saying how they are encoded. FileCat reads them as Western European (Windows-1252). If the cabinet was made on a computer set to another language, those names show wrong characters here, and files copied out get the names shown. The names stored in the cabinet are not changed. | 350 |
| CAB-N-05 | Note | A file name in this cabinet is marked as UTF-8 but is not valid UTF-8. It is shown as Western European text. | 108 |
| CAB-N-06 | Note | This cabinet is digitally signed. {f3} on the cabinet file shows the signature. | 77 |
| CAB-N-06w | Note | This cabinet is digitally signed. {f3} on the cabinet file shows the signature. Changing the cabinet removes the signature; FileCat asks first. | 141 |
| CAB-N-07 | Warning | The cabinet's file list is damaged after the files shown: {detail}. | 95 |
| CAB-N-08 | Note | This cabinet is a later part of a set. The set's files are listed under “{name}”, the earliest cabinet of the set found here; open that one. | 214 |
| CAB-N-10 | List status and help, when the full list exceeds the spoken limit | There are {count} more listing notes. | 43 |
<!-- l10n:end -->

<!-- l10n:begin cab-8-9 -->
| ID | Kind | Text | Max |
|---|---|---|---|
| CAB-N-09 | Banner | “{name}” is no longer in this archive. This is the nearest folder that still exists. | 189 |
<!-- l10n:end -->

CAB-N-01 is given only for a complete set (`FORMAT.md` A.8); `{count}` is its number of cabinets. In CAB-N-02
`{count}` is the number of cabinets found. CAB-N-06w replaces CAB-N-06 when the provider grants a write capability
for the cabinet (so never in the reading release, for a set member, or for a nested or embedded cabinet). CAB-N-09
is set by the tab, for every archive format (main plan §5.8.4). CAB-N-10 counts the whole notes omitted from the
list's accessible status after the limit in main §5.2.4. Use it in the App where the list status is assembled.

`{reason}` of CAB-N-02 is one of the nine texts below; `FORMAT.md` A.8 ("Reason of an incomplete set") says which
one applies:

| Reason | When |
|---|---|
| “{name}” was not found | No name in the directory matches the neighbour's name |
| more than one file matches “{name}” | Several names match without regard to case, and none exactly |
| the directory of the named cabinet could not be checked | A stable, complete lookup exceeded a limit, failed or has no eligible disk parent |
| “{name}” could not be opened as a regular file | The matching entry is a link, a directory or a special file, or it cannot be opened |
| “{name}” is not the cabinet the set expects | It is not a readable cabinet, it is not coherent with the cabinet that names it, or it was opened before |
| the set names a neighbouring cabinet in a way FileCat does not follow | The neighbour's name fails the name rule |
| the cabinets it names as earlier parts do not lead back to it | The confirmation of the walk failed |
| the set has more than 1,024 cabinets | C-CAB-SET-MAX |
| the set has more entries than FileCat lists | C-CAB-SET-FOLDERS, C-CAB-SET-TABLES or the index limit |

`{detail}` of CAB-N-07 is one of: "an entry lies outside the file"; "a file name is longer than
255 bytes"; "a file name is empty".

### 8.2 Reading errors (CAB-E)

Messages of `InvalidDataException`; the copy job shows them after its existing prefix ("Could not extract: ").

| ID | Text | Max |
|---|---|---|
| CAB-E-NOTCAB | This file is not a readable cabinet: {detail}. | 92 |

<!-- l10n:begin cab-8-2 -->
| ID | Text | Max |
|---|---|---|
| CAB-E-ISCAB | This is an InstallShield cabinet, a different format from Microsoft's cabinet (CAB). FileCat does not read it. | 110 |
| CAB-E-VERSION | This file has a cabinet signature but version {major}.{minor}. FileCat reads version 1.3. | 81 |
| CAB-E-DATA | The cabinet's data is damaged: the checksum of data block {block} in CAB folder {folder} (a group of files compressed together) does not match. | 154 |
| CAB-E-BLOCK | The cabinet's data is damaged: data block {block} in CAB folder {folder} (a group of files compressed together) states an impossible size. | 149 |
| CAB-E-RUN | This file's data blocks do not fit in the cabinet: the cabinet is damaged or cut short. | 87 |
| CAB-E-RANGE | This file's data lies outside the part of the cabinet it belongs to: the cabinet is damaged. | 92 |
| CAB-E-REPLAY | FileCat stopped because these files require too many repeated reads of cabinet data. Try reading a smaller selection. | 117 |
| CAB-E-METHOD | This file is stored with a compression method FileCat does not read ({method}). | 130 |
| CAB-E-RESERVE | This cabinet also has reserved areas, which some programs use to encrypt a cabinet. If it is encrypted, the data is not damaged, but FileCat cannot read it. | 156 |
| CAB-E-SET | This file's data begins or continues in a cabinet of the set that is missing or does not fit the set. | 101 |
| CAB-E-QTM-NONE | This file is compressed with Quantum, which this version of FileCat does not read. | 82 |
| CAB-E-MSZIP-SIG | The cabinet's MSZIP data is damaged: a block does not start with its "CK" mark. | 79 |
| CAB-E-MSZIP-DATA | The cabinet's MSZIP data is damaged. | 36 |
| CAB-E-LZX-BLOCK | The cabinet's LZX data is damaged: a block header is not valid. | 63 |
| CAB-E-LZX-TREE | The cabinet's LZX data is damaged: a code table is not valid. | 61 |
| CAB-E-LZX-MATCH | The cabinet's LZX data is damaged: a reference points outside the data. | 71 |
| CAB-E-LZX-SHORT | The cabinet's LZX data ends early. | 34 |
<!-- l10n:end -->

`{detail}` of CAB-E-NOTCAB: "it does not start with the cabinet signature"; "its header is cut short"; "its header
points outside the file"; "a neighbouring cabinet's name in its header has no end" (its messages stand below). `{block}` and `{folder}` count from 1:
`{folder}` is the CAB folder's number (in a set, the logical CAB folder's number across the set) and `{block}` the block's
number within it, a block split across several cabinets counted once. CAB-E-RUN is given by the pre-check of `FORMAT.md`
A.1 and also for a block whose record lies beyond the end of the file.
`{method}` is the form of CAB-D-09.

Messages of CAB-E-NOTCAB:

<!-- l10n:begin cab-8-3 -->

| ID | Text | Notes |
|---|---|---|
| CAB-E-NOTCAB | This file is not a readable cabinet: {detail}. | {detail}: what is wrong, for example “its header is cut short”. |
| CAB-E-NOTCABa | it does not start with the cabinet signature | Follows “This file is not a readable cabinet: ”. The signature is the first four bytes of such a file. |
| CAB-E-NOTCABb | its header is cut short | Follows “This file is not a readable cabinet: ”. It: the cabinet. |
| CAB-E-NOTCABc | its header points outside the file | Follows “This file is not a readable cabinet: ”. It: the cabinet. |
| CAB-E-NOTCABd | a neighbouring cabinet's name in its header has no end | Follows “This file is not a readable cabinet: ”. A cabinet that is part of a set names the cabinet before or after it. |

<!-- l10n:end -->

CAB-E-RESERVE is appended, after a space, to CAB-E-DATA, CAB-E-MSZIP-SIG, CAB-E-MSZIP-DATA, CAB-E-LZX-BLOCK,
CAB-E-LZX-TREE, CAB-E-LZX-MATCH and CAB-E-LZX-SHORT, and to no other text, when
the cabinet's header has the reserve flag and the reserve is not a signature reference. The expansion limit uses the
existing text of `MemberLimits` ("The member exceeds the expansion-ratio limit (possible decompression bomb);
extraction was stopped."), which becomes the constant `MemberLimits.ExpansionRatioText` so that `CabFolderDecoder`
throws the same words.

### 8.3 Test report (CAB-T)

Lines of the Test job, in this order. Each reported member detail uses CAB-T-03 or CAB-T-05.

<!-- l10n:begin cab-8-4 -->
| ID | Severity | Text | Max |
|---|---|---|---|
| CAB-T-08 | Info | “{archive}” contains no files. | 101 |
| CAB-T-01 | Info | “{archive}” had {passed} of {total} files pass. Their data decoded successfully and every required block had a matching checksum. Cabinet checksums detect accidental damage. | 255 |
| CAB-T-02 | Warning | “{archive}” had {count} files decode successfully using data blocks without checksums. Their integrity could not be verified. | 202 |
| CAB-T-03 | Error | “{name}”: {detail} | 395 |
| CAB-T-15 | Error | “{archive}”, CAB folder {folder}, data that belongs to no file: {detail} | 451 |
| CAB-T-04 | Error | The file list of “{archive}” is damaged ({detail}). Only the files listed were tested. | 185 |
| CAB-T-05 | Warning | “{name}” was not checked: unsupported compression ({method}). | 186 |
| CAB-T-06 | Info | {count} data blocks of “{archive}” are larger than Windows accepts. Windows' own tools may refuse this cabinet. | 188 |
| CAB-T-07 | Error | The set of “{archive}” is incomplete ({reason}). Files in missing cabinets are unknown. Listed files unavailable: {count}. | 340 |
| CAB-T-13 | Info | “{archive}” is digitally signed. Test does not check the signature; {f3} on the cabinet file shows it. | 171 |
| CAB-T-11 | Info | Note for changes: {text} | 243 |
| CAB-T-12 | Info | “{archive}” is part of a set that this job tests through “{name}”. | 211 |
| CAB-T-12w | Warning | FileCat could not confirm that “{archive}” was tested. Test the set through “{name}”. | 230 |
| CAB-T-09 | Info | {count} more lines are not shown. | 39 |
<!-- l10n:end -->

- CAB-T-01 is left out when `{passed}` is 0. `{detail}` of CAB-T-03 is the reading error's text of §8.2, complete with its
  final period; `{detail}` of CAB-T-04 as in CAB-N-07; `{reason}` of CAB-T-07 as in CAB-N-02.
- A source that cannot be opened as a cabinet at all (its error is a text of §8.2 such as CAB-E-NOTCAB, or an I/O
  error) gives one line CAB-T-03 with the source's file name as `{name}`.
- A CAB folder whose damage lies only in blocks that hold no file's bytes contributes one candidate CAB-T-15.
  Its `{detail}` follows CAB-T-03. CAB-T-06 counts an oversized logical block once after its fragments are joined.
- Up to 200 detail lines (C-CAB-TEST-LINES) are shown per directly tested cabinet or set. Select CAB-T-03
  and CAB-T-05 together in file-entry order, then use any remaining slots for CAB-T-15 in logical folder order.
  Present the retained details and applicable fixed status lines in the table's order. CAB-T-09 comes last,
  exactly once when any detail was omitted, with the total omitted across all three IDs. Fixed lines and the
  test's counts of members and affected source archives are unaffected by the detail limit.
- CAB-T-07 is given once for an incomplete set, with the set's one reason (`FORMAT.md` A.8). In a complete set a
  file that fails with CAB-E-SET (its CAB folder is broken at a boundary) is a damaged file with its line CAB-T-03. Files that cannot be
  read because a cabinet of the set is missing (CAB-E-SET) get no line of their own: CAB-T-07 counts them in
  `{count}`, and the report counts them as not checked. CAB-T-08 is reserved for a confirmed empty cabinet. A missing volume or truncated list with zero visible files gives its error and no empty-cabinet claim.
- CAB-T-11 is given only in a build whose provider can write cabinets (a `WriteProfiles` entry for `Cab` exists),
  for a cabinet that is not a set member and that the strict rules would refuse. `{text}` is the CAB-RO text, except
  for `InvalidHeader` and `InvalidArchive`, where it is "FileCat does not change this cabinet, because of the damage
  reported above."
- CAB-T-12 requires a successful direct test of the same set in this job, with the file identities confirmed as in the main plan §5.2.8. Otherwise CAB-T-12w counts this later cabinet as untested.

<!-- l10n:begin cab-8-5 -->
| ID | Where | Text | Max |
|---|---|---|---|
| CAB-T-10 | Notification when nothing can be tested | Select ZIP or CAB archives (or open one) to test them. | 54 |
| CAB-T-14 | Notification when the panel shows a cabinet inside another archive or file | A cabinet inside another archive or file cannot be tested in place. Copy it to a folder with {f5} and test the copy. | 114 |
| CAB-T-21 | The job's summary when no file was tested | Nothing was tested | 18 |
| CAB-T-22 | Structural or open errors in the Test summary | {count} archives could not be fully tested | 49 |
<!-- l10n:end -->

| ID | Where | Text | Max |
|---|---|---|---|
| CAB-T-20 | The job's summary | {n} files passed, {m} decoded but without a checksum, {k} damaged, {count} not checked | 122 |

CAB-T-20 uses member counts. Leave out zero portions except the first. When an archive could not be opened, a set or list is incomplete, or damage occurs outside a member, append CAB-T-22 once with the count of affected source archives. Use “1 archive could not be fully tested” for one. With no member outcomes show CAB-T-22 by itself for such errors and CAB-T-21 otherwise. A complete empty cabinet has the additional CAB-T-08 detail. A later cabinet receives CAB-T-12 only after its covering direct test is confirmed as specified in the main plan §5.2.8. The executor uses format-neutral `ArchiveTestTexts` for these summaries and CAB-T-03/12/12w. Messages of CAB-T-20:

<!-- l10n:begin cab-8-6 -->

| ID | Text | Notes |
|---|---|---|
| CAB-T-20a#one | {count} file passed | The first part of an archive test's result, before others such as “2 damaged”: files that are not damaged. |
| CAB-T-20a#other | {count} files passed | The first part of an archive test's result, before others such as “2 damaged”: files that are not damaged. |
| CAB-T-20b#one | {count} decoded but without a checksum | A part of an archive test's result, after “5 files passed”: files that could be read, but the archive has nothing to check them against. |
| CAB-T-20b#other | {count} decoded but without a checksum | A part of an archive test's result, after “5 files passed”: files that could be read, but the archive has nothing to check them against. |
| CAB-T-20c#one | {count} damaged | A part of an archive test's result, after “5 files passed”: damaged files. |
| CAB-T-20c#other | {count} damaged | A part of an archive test's result, after “5 files passed”: damaged files. |
| CAB-T-20d#one | {count} not checked | A part of an archive test's result, after “5 files passed”: files that the test could not check. |
| CAB-T-20d#other | {count} not checked | A part of an archive test's result, after “5 files passed”: files that the test could not check. |

<!-- l10n:end -->

### 8.4 Cabinets inside other files (CAB-H)

<!-- l10n:begin cab-8-7 -->
| ID | Kind | Text | Max |
|---|---|---|---|
| CAB-H-01 | Notification after Ctrl+PgDn; listing error | FileCat found no cabinet (CAB archive) inside “{name}”. | 129 |
| CAB-H-02 | Notification after Ctrl+PgDn; listing error | “{name}” is a compound file, but not a Windows Installer package (.msi). FileCat looks for cabinets only in Windows programs and .msi packages. | 217 |
| CAB-H-03 | Note | The files inside these cabinets are named by the installer's internal keys, not by the names they get when installed. | 117 |
| CAB-H-04 | Warning | This file holds more cabinets, or more places that look like cabinets, than FileCat examines. The list may be incomplete. | 121 |
| CAB-H-05 | Note | This package's tables could not be read, so cabinets stored beside it are not listed. | 85 |
| CAB-H-06 | Note | The package names the cabinet “{name}” beside it, but it cannot be opened: {reason}. | 205 |
| CAB-H-07 | Note | FileCat runs as administrator and cannot open these cabinets in place. Copy one to a folder with {f5} and open the copy. | 118 |
| CAB-H-08 | Read-only reason of the host listing | Cabinets inside a program or installer package are read-only: FileCat never changes those files. | 96 |
| CAB-H-10 | Details | Resource {type}/{name}, language {language} | 245 |
| CAB-H-11 | Details | Appended data at offset {offset} | 43 |
| CAB-H-12 | Details | Stream of the package, {size} | 35 |
| CAB-H-12x | Details | File beside the package, named by its Media table | 49 |
| CAB-H-13 | `Format` of the host reader for a program | Cabinets in a program file | 26 |
| CAB-H-14 | `Format` of the host reader for a package | Cabinets in an installer package | 32 |
<!-- l10n:end -->

`{type}` in CAB-H-10 is "RCDATA", "type " followed by the type's number, or the resource type's name (`EMBEDDED_AND_SIGNATURES.md` §2.2).
The type's number, `{language}` (the resource's language ID, or its name) and `{offset}` (the cabinet's byte offset in
the file) are identifiers and positions, not counts: they are decimal numbers without thousands separators, as Windows'
resource tools and hex viewers show them ("language 1033", "offset 123456"); `{offset}` has at most 19 digits.
`{reason}` of CAB-H-06 is one of: "the directory of the named cabinet could not be checked"; "it was not found"; "more than one file matches its name"; "it could not be
opened as a regular file"; "it is not a cabinet"; "its name is not one FileCat follows" (the name fails the name
rule of `FORMAT.md` A.8, names the package itself, or could not be decoded by `FORMAT.md` B.3). CAB-H-07 names the account
(`ProcessAuthority.Account`): its other form says "as root". `{f5}` is the key F5.

### 8.5 Format names

<!-- l10n:begin cab-8-8 -->
| ID | Where | Text |
|---|---|---|
| CAB-D-21 | `CabReader.Format` for a set | CAB ({count} cabinets) |
| CAB-D-22 | `ArchiveFormats.Describe(EmbeddedCabinets)` | cabinets inside a file |
<!-- l10n:end -->

Two more names are no texts of their own: "CAB" is the format's own name, the same in every language, and "cabinet" is
one of the words that the message `Core.Archives.UnsupportedMetadata` chooses from.

| ID | Where | Text |
|---|---|---|
| CAB-D-20 | `CabReader.Format` for one cabinet; `ArchiveFormats.Describe(Cab)`; the Pack dialog's format entry | CAB |
| CAB-D-23 | `ArchiveWriteMessages` for a refused member | cabinet |
