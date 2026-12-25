# L-A7: analyzer, rewriter, ratchet and the CI check

2026-12-22 and 2026-12-23. Branch `l10n/MR-A2-language-choice`, commit `0467787eec76332e5adf52a964cd973e95016dfc`.

## Result

The package is done. The conversion can start, and its progress is measured.

- Every build of a project under `src/` writes the compiler's arguments to `obj/<configuration>/<framework>/l10n/csc.rsp`, with the
  generated sources beside them.
- `filecat-l10n check` reads the product with the compiler of the pinned SDK and counts the texts for people that are in no
  catalog: **37,055** today, 36,210 of them literals in C#. `ratchet` compares a count with the record `eng/localization/ratchet.json`:
  a converted file may have none, and no project may have more exemptions than the record.
- `inventory` writes the reports the conversion is planned from, `rewrite` converts texts and applies accepted conversions again
  after a merge, `rename` changes an ID everywhere, `name` prints the name that a text gets.
- `positions.json` has the technical positions and 952 members that show a text; `parts.json` has the area and the part of every
  product file.
- The CI job `localization` runs `check` and `ratchet`, and every job that builds packages waits for it.

No text was converted, and no output of FileCat changes. The record's `converted` list is empty, so nothing stops another branch.

## Commands

| Command | Where | Result |
|---|---|---|
| `BUILD` | Windows 11 x64 | 0 warnings, 0 errors, 106 s |
| Solution build (`FileCat.slnx`, Release) | Linux x64 (WSL, Ubuntu 24.04), 8 lanes | 0 warnings, 0 errors, 113 s |
| `CHECKS`: `generate --check`, `validate`, `check`, `ratchet` | Windows, Linux | exit code 0 each; `check` takes 10 s and 11 s |
| `L10N-TESTS` | Windows, elevated shell | 2,066 passed, 0 failed, 0 skipped, 40 s |
| `L10N-TESTS` | Linux | 2,064 passed, 0 failed, 2 skipped, 31 s. The two skipped ones set the preferred languages of a Windows process (`LocStartTests`) |
| `TOOL inventory --summary --units --sinks --text-flow --plural-nouns --keys --tests` | Windows | 1,901 files, 0 findings, 38 s |
| `python eng/ci/gitlab/generate.py --check` and its unit tests | Windows | files match; 36 tests, 3 of them skipped |

**A second build of an unchanged project** costs nothing measurable: five pairs of `FileCat.Core` take 1,982 to 2,356 ms with the target and
1,983 to 2,164 ms without it. A build that skips the compiler keeps the arguments of the last one; when the file is missing, the
compiler runs again and writes the same bytes.

## The counts

**Equal on both systems.** `counts.json` from Windows and from Linux is byte for byte the same
(SHA-256 `16aca096ff2fad5e8379d2b9d735385af1b05b760a7cc721ff9405751645d760`). macOS wrote the same bytes on L-A8's state,
whose counts are the same ([L-A8](L-A8.md)).

**Beside the planning scan (EX1).** EX1's number is the sum of the three columns of `INVENTORY.md` §2.1. The analyzer's is rule A-01,
the literals in C#. Every row adds up: EX1, plus the three columns that follow the difference, less the last two.

| Project | EX1 | Analyzer | Difference | Shaped like an identifier, or one word | Other texts that EX1 had left out | New code | Counted once, with the text around it | At a technical position |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `FileCat.Core` | 10,959 | 13,165 | +2,206 (+20.1 %) | 2,307 | 56 | 153 | 249 | 61 |
| `FileCat.App` | 11,588 | 11,601 | +13 (+0.1 %) | 975 | 51 | 0 | 968 | 45 |
| `FileCat.Terminal` | 5,583 | 5,647 | +64 (+1.1 %) | 481 | 30 | 0 | 419 | 28 |
| `FileCat.Platform.Windows` | 3,326 | 3,585 | +259 (+7.8 %) | 334 | 7 | 0 | 56 | 26 |
| `FileCat.Archives` | 928 | 981 | +53 (+5.7 %) | 58 | 0 | 0 | 1 | 4 |
| `FileCat.Recovery` | 375 | 469 | +94 (+25.1 %) | 98 | 2 | 0 | 6 | 0 |
| `FileCat.Remote` | 384 | 398 | +14 (+3.6 %) | 29 | 1 | 0 | 8 | 8 |
| `FileCat.Application` | 109 | 279 | +170 (+156.0 %) | 172 | 0 | 0 | 2 | 0 |
| `FileCat.PrivilegedHost` | 32 | 43 | +11 (+34.4 %) | 13 | 0 | 0 | 2 | 0 |
| `FileCat.ShellHost` | 29 | 36 | +7 (+24.1 %) | 7 | 0 | 0 | 0 | 0 |
| `FileCat.Terminal.WindowsHost` | 1 | 6 | +5 | 6 | 0 | 0 | 0 | 1 |
| `FileCat.Archives.Rar15` | 19 | 0 | −19 | 0 | 0 | 0 | 0 | 19 |
| **All** | 33,333 | 36,210 | +2,877 (+8.6 %) | 4,480 | 147 | 153 | 1,711 | 192 |

The difference is above 5 % in several projects, and each is explained, so the stop condition does not apply:

- **Shaped like an identifier, or one word** (4,480): EX1 judged a string by its shape; the plan allows a place only (`CONVERSION_RULES.md`
  §9.3). These are state names, table labels, option names and command IDs. Two thirds stand in `FileCat.Core`: the inspectors of
  program files (676), the command registry (200) and the routes of archive writing (55) lead.
- **Counted once** (1,711): a noun in a choice inside a sentence ("item" and "items") is part of that sentence's text. EX1 had counted
  sentence and noun.
- **At a technical position** (192): one letter or no word (86), JSON and XML names (32), paths and process arguments (22), the RAR
  library under its file marker (19), comparisons (15), log messages (14), and four others.

**Texts that EX1 had called technical by their shape, by place:**

| Project | Literals | Argument of a constructor | Argument of a method | Assigned to a member | Returned by a member | Part of an expression, a list or a local |
|---|---:|---:|---:|---:|---:|---:|
| `FileCat.Core` | 2,307 | 169 | 503 | 1,094 | 469 | 72 |
| `FileCat.App` | 975 | 220 | 283 | 369 | 82 | 21 |
| `FileCat.Terminal` | 481 | 28 | 169 | 234 | 45 | 5 |
| `FileCat.Platform.Windows` | 334 | 24 | 101 | 165 | 43 | 1 |
| `FileCat.Application` | 172 | 156 | 2 | 14 | 0 | 0 |
| `FileCat.Recovery` | 98 | 9 | 56 | 27 | 6 | 0 |
| `FileCat.Archives` | 58 | 6 | 2 | 43 | 7 | 0 |
| `FileCat.Remote` | 29 | 4 | 15 | 6 | 4 | 0 |
| `FileCat.PrivilegedHost` | 13 | 0 | 11 | 2 | 0 | 0 |
| `FileCat.ShellHost` | 7 | 0 | 0 | 6 | 1 | 0 |
| `FileCat.Terminal.WindowsHost` | 6 | 0 | 0 | 6 | 0 | 0 |
| **All** | 4,480 | 616 | 1,142 | 1,966 | 657 | 99 |

Most of them need no marker: a class of values gets `[Tokens]`, a table of names from a file format `[FormatIdentifiers]`, a member
that carries identifiers `[Technical]` (§9.4 there), and a state name becomes a typed value in L-B1 or a message.

**All findings by rule:** A-01 36,210; A-12 (an exception with a literal) 465; A-10 (AXAML) 125; A-08 (an exception's message shown or logged) 113;
A-11 (native, installer and system files) 112; A-05 (a displayed text compared or stored) 21; A-06 (`string.Format` with a text) 8; A-17 (a key chord in a
text) 1. The rules A-02 to A-04, A-07, A-09 and A-13 to A-16 find nothing yet: they look at values that come from a
catalog, or at the marks that a conversion sets, and the product has neither.

**Exemptions in the first record:** 4, which are the marker in `MessageTable.cs` (L-A2) and the file markers of the RAR library's three files.

## The CI check fails when it must

The step "Check the texts in the code" was taken from the generated `workflows.json` and run with `bash -e`, as the runner does, in a
clean worktree with a solution build. The fixture glob was `src/FileCat.ArchiveWorker/**`.

| State | Exit code of the step |
|---|---|
| A converted glob without a text | 0 |
| A new text in a file that is not converted (`FileCat.ShellHost`) | 0 |
| A new text in a file of the converted glob | 1: `Program.cs(46,34): error A-01: the text “The file cannot be read.” is in no catalog` |
| The text taken back | 0 |

This replaces the two pipelines on throwaway branches that the plan names. The step is the same; two pipelines would only have
repeated it on the CI machines, which the owner asked to spare.

## The rewriter over the whole product

A dry run over `src/**` (1,811 files, 111 s) with the compiler's judgment of every statement:

| Outcome | Statements | Texts |
|---|---:|---:|
| Converted by rule | 15,492 | 18,605 |
| Proposed to a person | 7,033, of them 1,083 refused by the compiler or by a rule of the catalogs | 14,568 |
| Left to a person | 1,274 | 2,381 |

Most refusals are texts that wait for a helper of a later package: `ErrorText.ForPeople` (560; L-B1), the terminal's evidence and hint
rows (435; L-B12). Left to a person by rule: static objects that hold texts, enums written as words (C-16), texts whose choice no
type explains.

**Trial conversion of one part.** L-B8a (`FileCat.Remote` and `FileCat.Recovery`) was converted in a separate worktree, with its
mechanical statements accepted: the application builds without a warning, `rewrite` a second time writes nothing, and after the
source files were taken back, replay gives the same bytes in every file.

**Statements that would need a `technical` marker** were counted in L-B2a, as the plan asks (limit 25): the command IDs need none
(`[Tokens]` on their class) and the tables and constants of `KeyChord.cs` and `CommandLabelFile.cs` none (`[Technical]` on the fields). Five
statements need one: the four words of a stored key chord in `KeyChord.ToInvariantString` and the file name that
`CommandLabelFile.cs` builds from a language's ID.

**Names that nothing flags.** A name proposed for a new file inside `Path.Combine` stands at a technical position (P-06), so the analyzer
is silent about three texts that people see: `"{0} - link{1}{2}"`, `"FileCat data"` and `"example file.txt"`. The part that converts each
file turns it into a message of the role `proposedName`.

## Tests

Eight new classes, 207 cases; all pass on both systems.

| Class | Methods | Cases | What it shows |
|---|---:|---:|---|
| `AnalyzerTests` | 54 | 58 | The rules A-01 to A-17, the technical positions P-01 to P-19, the markers and the attributes that exempt a text |
| `RewriterTests` | 32 | 32 | The rules C-01 to C-18, each on a file with its code before and after and its catalog; accepting, recording and applying a decision again |
| `RatchetTests` | 10 | 13 | A converted file, the limit of exemptions, `--update`, and the merge of two records |
| `InventoryTests` | 9 | 14 | Each report's file and columns, and the division of a large area |
| `PartsTests` | 3 | 3 | Every product file has one area and one part |
| `MessageNameTests` | 5 | 53 | The name that a text gets |
| `KeyTokenTests` | 2 | 22 | Key names inside a text |
| `RenameTests` | 5 | 12 | A new ID in catalogs, code, tests and accepted conversions |

## What differs from the plan's text

Each point also stands in the appendix it belongs to, as a paragraph "As built by package L-A7".

- **The RAR library** keeps its English texts under a file marker (the owner's decision, plan §9.4), written here and not in L-B4.
- **Five areas are divided**, not three: counted by the analyzer, `Archives` and `Inspect` of `FileCat.Core` are over the limit of an area too.
- **`technicalParameters`** leaves out `verb`, `names` and `s`: 211 arguments under these names are words for people.
- **The parameter of an accessor for a `code` placeholder** carries `[Technical]`, so that an identifier passed there is at position P-16.
- **`Fmt.Gap`** takes a side that is missing and **`Fault.New`** an inner exception that is missing; the converted code needs both.
- **The style of whole sizes** writes a whole number of GiB, TiB, PiB and EiB with that unit. No text of FileCat uses it for such a size today.
- **The merge base** is the newest among the `main` branches of all remotes: here `origin` is a mirror that is behind.
- **The three classes** `MessageNameTests`, `KeyTokenTests` and `RenameTests` hold methods that the plan lists under `RewriterTests`.
- **A-05 and A-08 as found:** 21 sites that compare or store a displayed text, 61 notifications and 52 log lines with an exception's message. Each
  belongs to the part that converts its file.

**Members that fit no row of the role table** (326 of 952) got the role `status`: [L-A7-sinks](L-A7-sinks.md).

## For later packages

- A clean checkout gives `.cs` files CRLF line ends, so a raw string in a test holds them too. `ProductFixture.HasCode` compares without
  regard to line ends; the Linux run found eleven tests that did not.
- After an edit under `src/`, `check` and `rewrite` ask for a build first: the arguments file must be newer than the sources.
- L-B2a writes its four areas by the command's ID constant (`CONVERSION_RULES.md` §2.2), so its catalog comes from a script over the
  registry and not from `rewrite`.
