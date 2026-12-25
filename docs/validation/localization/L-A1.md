# L-A1: catalog format, repository layout, tool skeleton

2026-12-22. Branch `l10n/MR-A1-infrastructure`, commit `2a71b522d96bf700db3c91762d24f23fdfa569bd`.

## Result

The package is done. The tool `filecat-l10n` (`eng/localization/tool`) reads the source catalogs, the registration list, the
glossary, `parts.json` and the pinned CLDR 49 rules, and its verb `validate` applies the rules that `CATALOG_FORMAT.md` §8
gives to this package. The repository holds no catalog yet, so no text and no product code changes; `FileCat.Core` gains one
internal class (`LanguageTag`) that nothing calls before L-A4.

## Commands

| Command | Exit | Result |
|---|---|---|
| `dotnet build FileCat.slnx -c Release -p:RestoreLockedMode=true -p:FileCatTestLanguages=true -nodeReuse:false` | 0 | 0 warnings, 0 errors |
| `dotnet test tests/FileCat.Localization.Tests -c Release --no-build --filter "Gate!=release"` | 0 | 135 passed, 0 failed, 0 skipped |
| The same after the C# files were checked out again with CR LF line ends, as every CI job has them | 0 | 135 passed, 0 failed, 0 skipped |
| `dotnet run --project eng/localization/tool -c Release -- validate` | 0 | 0 errors, 0 warnings, 0 notes, and one line for each rule that waits for a later package |
| `dotnet run --project eng/localization/tool -c Release -- --version` | 0 | `filecat-l10n 1 .NET 10.0.16` |
| `git diff --cached --check` before the commit | 0 | Nothing |

SHA-256 of the two files taken over byte for byte, asserted by `ToolDataTests.Cldr_file_has_the_recorded_hash`:

| File | Bytes | SHA-256 |
|---|---|---|
| `eng/localization/cldr/plurals.json` | 76,770 | `166cc4c4d7f45a3888c781e4e48974aab40f50bd42e592eacdcc79419f280353` |
| `licenses/cldr/LICENSE` | 3,193 | `65eb33419e22a297550a811b5b535f5e532f9a7e0114b516c0ea18afd53c3804` |

The fixture registry of the tests is the real one of L-D1: `en`, the eleven entries of `CATALOG_FORMAT.md` §7.5 and the three
pseudo-languages of its §11, copied from the plan by a script. All of them pass the rules of this package unchanged.

## How rules were read where the plan leaves room

- **V-17, two periods.** `..` is the parent folder's name when each side is the text's edge, white space, a quotation mark or
  a parenthesis. Anything else is a doubled period.
- **V-17, finished phrases.** Such a placeholder stands at the start of the text, after ": ", or anywhere inside an open
  parenthesis.
- **V-17, `quotes`.** Each selector member and plural category has the quoted text in at least one of its width steps. An ID
  that names no message is an error too.
- **V-18.** A `typedWord` outside the action table has 3 to 12 letters of `typedLetters`, and no two messages of one catalog
  share a word.
- **V-20.** A date is tried as 12/31/2026, because some regional formats write "/". A text with a placeholder whose longest
  value comes from a later package (size, rate, duration, key) is not judged yet.
- **The registration list.** `windows`, `apple`, `match` and `exclude` hold well-formed tags. `enabled`, `windows`, `posix`
  and `apple` are required except for a test language. `sample` is absent for a language in Latin letters and required, in
  the declared script, for every other.
- **A text with a brace error** has only that finding (and V-07): the other rules judge the text a person reads, which cannot
  be told before the braces are right.
- **`--component`** drops the findings of the other catalogs; those are still read, because `quotes` may name them. The other
  options of `validate` come with L-A8.
- **V-02, chords.** The rule accepts what `KeyChord.TryParse` accepts, and that method takes any key name: `Ctrl+Nonsense` is
  a chord. Only a wrong modifier or an empty key is refused.

## What differs from the plan's text

- `.gitattributes` has two lines more than the plan's list: `licenses/cldr/LICENSE -text`, because its hash is asserted, and
  LF line ends for `tests/FileCat.Localization.Tests/Fixtures/**`, because rule V-01 refuses CR LF in the fixtures as well.
- `ToolDataTests.Registration_list_rules` is written here, not in L-A2: its rules are this package's.
- `GLOSSARY.md` §1 says that L-A1 writes the do-not-translate list. Q-L-A1-6 corrects that, and the file is the empty object.
- D-61 stands above D-60 in the decision log, which lists its newest entries first.

## Not run

- The tool on Linux and macOS: the first pipeline of MR-A1 shows it (the plan's evidence for this package).
- The whole solution's tests: once for the merge request MR-A1, after L-A3.

## For L-A2

`eng/website/build_site.py` packs the published source archive from `src/`, `licenses/` and `eng/` alone. From L-A2 on the
build of `FileCat.Core` reads `lang/`, so the archive needs that folder to build.
