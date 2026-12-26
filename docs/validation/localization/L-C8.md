# L-C8: filecat-tui: languages that a terminal cannot show, rows from right to left, room for every text

2026-12-24. Commit `c4af8e7b2`, made on the branch of merge request !17.

## Result

**A terminal that cannot show a language gets English and says why.** `TerminalLanguage` decides it before the first frame, from what is known then: the encoding, and for a right-to-left language the terminal's own variable. The sentence stands once at the start, beside the language on the language page, and as the answer when a person chooses such a language. An elevated session has a sentence of its own, because it does not read `FILECAT_RTL`. A Cyrillic language in a terminal that draws its letters two cells wide keeps its language and shows a note once per session.

**`FILECAT_RTL=reorder` and `=escape`** say what a terminal does with right-to-left letters. They count for names and for the interface. Help explains them.

**Rows from right to left.** The screen is not mirrored: panels, columns, key rows and marks keep their places. Each text is put in the order of its cells by itself (`RightToLeftRow`), with its paths, names, numbers and keys as units that keep their own order. filecat-tui writes no direction marks. A row is cut before it is put in order, so the mark of a cut stands where the reader's text ends.

**Every page finds room for what a person has to read before acting** (rule T-L4 of `UI_AND_PLATFORMS.md` §5.10): warnings, questions, texts marked `safety`, and titles. `TerminalFrameRoom` does it once for all pages and in every language, English too. A long text takes the empty rows below it; a full page takes them from its scrolling part, which keeps three. Rows of a list stay one row, because the page shows the focused one whole.

**GNOME Terminal showed right-to-left names backwards**, in FileCat 1.2.0 too. See the gate.

## Gate G-EX5-TERMINALS

| Row | Result |
|---|---|
| GNOME Terminal 3.52.0 with VTE 0.76.0, Ubuntu 24.04 (a virtual machine of my own, X server Xvfb), 2026-12-24 | **Passed.** `Vte` is entered in `TerminalModes.CheckedForRightToLeft` |
| Windows Terminal | Open: it needs a Windows machine of its own, which the other Windows gates need too. Until then a right-to-left language is English there |

`eng/validation/terminal-cells` photographs the terminal and compares the character in every cell with the one that filecat-tui wrote there. The program was the self-contained build with the test languages. It recognized the terminal by itself, without `FILECAT_RTL`. The scripts as they stand here were run again as their README says, on the same machine with the same program: 14 pictures with no wrong cell, and 772 in the two control pictures.

| Run | Pictures | Cells with another character |
|---|---|---|
| Mirrored test language: panels, Help, Help scrolled, 100 x 30, the review of a copy with a path and numbers | 7 | 0 |
| Wide test language: panels, Help, Help scrolled | 4 | 0 |
| English, with names in Hebrew, Cyrillic and Chinese | 3 | 0 |
| Control: the terminal is told to put the letters in order itself | 2 | 772 |

**The first run failed.** `CSI 8 l` asks VTE to leave the cells as they are. VTE keeps this with each row as it was when the row was made, and all rows of the screen existed already: only the first one obeyed. FileCat clears the screen right after the request now, which makes new rows. The program from before the localization (`52f172d05`) has the same fault: in its panels and in its review of a copy the Hebrew names had 16 wrong cells, the present one has none. The release notes say it.

Hebrew itself is tried with the same scripts once its catalog exists (L-D3).

## Tests

| Run | Where | Result (total: passed / failed / skipped) |
|---|---|---|
| `FileCat.Terminal.Tests`, with the release gate `Shipped_languages_lose_nothing_that_a_person_has_to_read` | Windows, ordinary rights | 1,539: 843 / 0 / 696 |
| The same | Ubuntu 24.04 (WSL) | 1,539: 1,498 / 0 / 41 |
| The same | macOS 27.2.1 on ARM64 | 1,539: 822 / 0 / 717 |
| `L10N-TESTS`, in the order of the CI's job, with the release form | Windows | 2,409: 2,404 / 0 / 5 |
| `BUILD`; the two special forms of filecat-tui (`FileCatHumanCheck`, `FileCatTestHooks`) | Windows | 0 warnings, 0 errors |
| `CHECKS`; `check --package` L-B12a, L-B13a, L-B14a | Windows | 0 errors, 0 findings |
| The order of the cells (`TerminalUnicode.VisualIndexes`) against Avalonia's `BidiAlgorithm`, 1,200,000 random strings | Windows, a program of its own, not in git | 0 differences |

The English pages are the same as before the last corrections, apart from times, free space and generated names (564 pictures on Windows compared).

## What the layout report says

`TerminalPseudoLayoutTests` draws the 156 scenarios (the ones that a system has) at four sizes and judges the texts by the rules of `UI_AND_PLATFORMS.md` §5.10. On Windows:

| Language | Texts | T-L1 (way out missing) | T-L4 (cut or missing) | Cut without the mark | One-row texts cut that English shows whole (T-L5) |
|---|---|---|---|---|---|
| `qps-ploca`, wide | 9,663 | 0 | 0 | 0 | 246, and 94 that the test language makes wider than the rules allow |
| `qps-plocm`, mirrored | 9,473 | 0 | 0 | 0 | 139, and 195 |
| `qps-ploc`, a third longer (release gate) | 9,109 | not judged | 0 | 0 | 629 |

- **T-L2, T-L3.** Every heading of a fixed column has a limit `cells` equal to the column's width: the panels 7, 5, 12, 6, 10 and 8, hidden data 10 and 6, disk usage 10, 10, 7, 9 and 10, the hexadecimal view 9. None is cut in English. In the test languages only `Terminal.Session.SizeColumnNarrow` (5 cells) is, at 80 x 24, by the brackets that these languages put around every text; rule V-09 refuses such a translation. No label column is cut.
- The accented language is part of the release gate for what has to be read. Its letters and brackets break the limits of width that V-09 and V-10 set for a translation, so the rules on key rows leave it out.

## What an English user notices

- A warning, a question, a job's title or a safety note that was cut at the end of its row goes on in the rows below: the destination of a copy, titles with long paths (Undo, the details of an operation), both sentences of the review of a move at 60 x 18, the jobs that still run when a person quits. A safety message under the panels may take up to a quarter of the screen.
- A note that finds no more rows ends with "..." and no longer stops without a sign, for example on the page Key capture at 60 columns, where the explanation of a color takes up to seven rows.
- The title of the synchronize page is never shortened; "(no replacements)" takes a second row where it has to.
- On the page with full names, the "/" of a server's folder stands directly behind its name and no longer behind the "looks like …" of a suspicious one.
- Help has one sentence more, on `FILECAT_RTL`.

## Exemptions

`FileCat.Terminal` may have 195 now instead of 190. The five are `[Technical]` parameters for signs that are no text: `HintRow.Sign(sign)`, `FullNameLine(marker)`, `RightToLeftRow.Marked(mark)`, `RightToLeftRow.Tail(mark)` and `TerminalLine.Changed(mark)`.

## Decided here

The list for the owner is in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md), numbers 91 to 106.

## Open

- The Windows Terminal row of the gate, and Hebrew itself.
- A range such as "52-69" whose two numbers are separate placeholders reads "69-52" in a right-to-left row, because each number stands by itself. It is a matter of the Hebrew text, or of a placeholder for a range (L-D3).
