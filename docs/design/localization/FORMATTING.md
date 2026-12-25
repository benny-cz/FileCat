# FileCat localization: formatting

Appendix to `docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md`. It fixes how every value is written inside a
message: numbers, plurals, percentages, sizes, rates, durations, dates, lists, quotation marks, paths, key names, and
the direction of each. One engine (`FileCat.Core.Localization.Fmt`, with `MessageFormatter`) implements it for both
front ends (decision D-L10). The tables are also the test data of `TESTS.md` §3.2.

Two sources decide every format, and this appendix says which one decides what:

- the **regional format**: the operating system's formats for digits, separators, dates and times;
- the **UI language**: FileCat's words, unit names, list words, quotation marks and key names.

| Aspect | Decided by |
|---|---|
| Digits, grouping, decimal mark, percent pattern | Regional format |
| Date and time patterns, calendar, 12 or 24 hours | Regional format (or the user's date format setting) |
| Names of months and days inside a custom date format | UI language |
| Plural category | UI language's rule, applied to the number as displayed |
| Unit words and abbreviations, "per second", time-left phrases | UI language |
| List words ("and", "or"), list separators | UI language |
| Quotation marks, ellipsis, spacing rules | UI language (written in the catalog text) |
| Key names | UI language's key-name table |
| Sort order of file names | Regional format (unchanged) |
| Sort order of translated titles | UI language |

## 1. The regional format

### 1.1 `RegionalFormat`

`Loc.Regional` holds two cultures, fixed at start: `Numbers` and `Dates`. FileCat never assigns
`CultureInfo.CurrentCulture`; sorting and the legacy code pages keep reading it.

| System | `Numbers` | `Dates` |
|---|---|---|
| Windows, macOS | `CultureInfo.CurrentCulture` | `CultureInfo.CurrentCulture` |
| Linux and other Unix | The culture of the first set and usable value among `LC_ALL`, `LC_NUMERIC`, `LANG`; else `CurrentCulture` | The same with `LC_TIME` in place of `LC_NUMERIC` |

Skip an unset or empty variable. An explicit `C`, `POSIX` or `C.*` supplies the invariant culture at its
precedence rank. Otherwise normalize the value as in main plan §4.7.2 and call
`CultureInfo.GetCultureInfo(tag, predefinedOnly: true)`. On `CultureNotFoundException` try the next value.
This keeps a synthetic .NET culture from hiding a lower-priority real setting.
[.NET API](https://learn.microsoft.com/en-us/dotnet/api/system.globalization.cultureinfo.getcultureinfo?view=net-10.0#system-globalization-cultureinfo-getcultureinfo(system-string-system-boolean)),
[Linux locale precedence](https://man7.org/linux/man-pages/man3/setlocale.3.html).

The rule is the pure function `RegionalFormat.Detect(environment, current, unix)` (main plan §4.4): it reads the
variables through the function it is given and takes "`CurrentCulture`" from its second argument. `Loc.Start`
passes the process's environment and `CultureInfo.CurrentCulture`. The test rows of §1.2 pass their variables and,
as the current culture, the culture that .NET itself would have under them: the invariant culture for the last
two rows, the culture of `LANG` for the others.

### 1.2 Linux cases (test rows)

| `LC_ALL` | `LC_NUMERIC` | `LC_TIME` | `LANG` | Numbers | Dates |
|---|---|---|---|---|---|
| | | | `en_US.UTF-8` | en-US | en-US |
| | `de_DE.UTF-8` | `de_DE.UTF-8` | `en_US.UTF-8` | de-DE | de-DE |
| | | `cs_CZ.UTF-8` | `en_US.UTF-8` | en-US | cs-CZ |
| `fr_FR.UTF-8` | `de_DE.UTF-8` | `cs_CZ.UTF-8` | `en_US.UTF-8` | fr-FR | fr-FR |
| | `C` | | `pl_PL.UTF-8` | invariant | pl-PL |
| `C` | `de_DE.UTF-8` | `cs_CZ.UTF-8` | `pl_PL.UTF-8` | invariant | invariant |
| | `xx_YY` (unknown to ICU) | | `de_DE.UTF-8` | de-DE | de-DE |
| | | | `C.UTF-8` | invariant | invariant |
| | | | (unset) | invariant | invariant |

Reason: GNOME writes its Formats setting into `LC_NUMERIC`, `LC_TIME` and their siblings and leaves `LANG` alone,
and .NET reads neither [EX2; `SOURCES.md` §7].

### 1.3 English rendering for stored forms

`ToEnglish()` and `Loc.EnglishScope()` use the invariant culture for numbers (group separator ",", decimal mark
"."), ISO 8601 for dates and times (`yyyy-MM-dd HH:mm:ss`, local time unless the message says UTC), English unit
words and English key names.

## 2. Numbers

### 2.1 Types

| Placeholder type | Written as | .NET equivalent |
|---|---|---|
| `count` | Integer with grouping | `ToString("N0", Numbers)` |
| `ordinal` | Integer with grouping, never a plural selector, never an ordinal word or suffix | `ToString("N0", Numbers)` |
| `number` | By `style`: `integer` (default for `long`) as `count`; `decimal1`: `0.#`; `decimal2`: `0.##`; `fixed1`: `0.0`; `fixed2`: `0.00`; `plain`: no grouping (`0`); `twoDigits`: `00`, never grouped (the minutes and hours of a padded duration, §6.1); `hex`: `X` upper case with the prefix `0x`, never grouped, never regional; `invariant`: grouped as the invariant culture writes it (`N0`: "1,234,567"), whatever the regional format is | `ToString(format, Numbers)` |
| `count` with the `style` `invariant` | The same invariant grouping; the plural category is chosen as for any count | `ToString("N0", CultureInfo.InvariantCulture)` |

- The minus sign is U+002D. The regional format's own sign string is not used, because some hold directional marks.
- Filter the Unicode `Bidi_Control` code points (U+061C, U+200E–U+200F, U+202A–U+202E,
  U+2066–U+2069) from trusted culture-derived numeric, date and time output before segment composition. Keep
  the regional symbols, units and characters outside this set. User data still goes through its escaping rules.
  This applies to percentages, including the localized sign, and to values nested in another message.
- Digits are ASCII digits in every language and regional format (.NET's formatting does not substitute digits, and
  FileCat does not either).
- Text that people copy into tools (identifiers, offsets, exit codes, port numbers, years, version parts) uses the
  style `plain` or `hex`, or the type `code`.
- The style `invariant` is for the tables of a report that is meant to be pasted and compared (main plan
  §4.12.4); rule V-02 allows it only in a message of the role `report`.

### 2.2 Group separators by regional format (as .NET with ICU gives them; test rows)

| Regional format | 1234567 | 1234.5 (`decimal1`, which does not group) | Group separator |
|---|---|---|---|
| en-US, en-GB, he-IL, zh-CN | 1,234,567 | 1234.5 | U+002C |
| de-DE, es-ES, pt-BR | 1.234.567 | 1234,5 | U+002E |
| fr-FR | 1 234 567 | 1234,5 | U+202F |
| cs-CZ, sk-SK, pl-PL, uk-UA, ru-RU | 1 234 567 | 1234,5 | U+00A0 |
| de-CH | 1’234’567 (macOS: 1'234'567) | 1234.5 | U+2019; U+0027 in the data of macOS |
| invariant | 1,234,567 | 1234.5 | U+002C |

Spanish and Polish regional formats do not group four-digit numbers ("1234", "12.345") in CLDR; FileCat writes what
.NET's `N0` gives on the running system and does not correct it.

### 2.3 Terminals without UTF-8

When `TerminalText.AsciiOnly` is true, the terminal's frame writer replaces, in every text it writes, U+00A0
and U+202F by U+0020 and U+2019 by U+0027. It does not ask whether the character stands in a number: in such a
session any of the three would be shown as a question mark, so the replacement is right for a group separator,
for the space before a unit and for an apostrophe in a translation or a file name alike (a name is only shown
so; nothing is renamed). This is the whole fix for the "1?006" defect that made the terminal force
invariant numbers (`TerminalText.UseInvariantNumbers`, which is removed). `Fmt` itself has no ASCII mode: the
replacement is made where the frame is written, by package L-B14, and its test is
`TerminalNumberTests.Regional_separator_is_shown_on_UTF8_and_is_a_space_on_ASCII_terminals` in
`tests/FileCat.Terminal.Tests` (`TESTS.md` §9).

### 2.4 Plural selection

The category of a `count` is chosen by the UI language's CLDR 49 cardinal rule from the operands of the number **as
displayed** (`PluralOperands`). A `count` is an integer, so `v = 0`. The rules, from CLDR 49 `plurals.json`:

| Language | `one` | `two` | `few` | `many` | `other` |
|---|---|---|---|---|---|
| en, de | i = 1 and v = 0 | | | | the rest |
| es | n = 1 | | | e = 0 and i ≠ 0 and i % 1,000,000 = 0 and v = 0, or e ≠ 0..5 | the rest |
| fr, pt-BR (rule set `pt`) | i = 0, 1 | | | as es | the rest |
| cs, sk | i = 1 and v = 0 | | i = 2..4 and v = 0 | v ≠ 0 | the rest |
| pl | i = 1 and v = 0 | | v = 0 and i % 10 = 2..4 and i % 100 ≠ 12..14 | v = 0 and i ≠ 1 and i % 10 = 0..1, or v = 0 and i % 10 = 5..9, or v = 0 and i % 100 = 12..14 | the rest (fractions) |
| ru, uk | v = 0 and i % 10 = 1 and i % 100 ≠ 11 | | v = 0 and i % 10 = 2..4 and i % 100 ≠ 12..14 | v = 0 and i % 10 = 0, or v = 0 and i % 10 = 5..9, or v = 0 and i % 100 = 11..14 | the rest (fractions) |
| he | i = 1 and v = 0, or i = 0 and v ≠ 0 | i = 2 and v = 0 | | | the rest |
| zh-Hans (rule set `zh`) | | | | | all |
| cy (dry run) | n = 1 | n = 2 | n = 3 | n = 6 | the rest; `zero`: n = 0 |

Consequences for translators and for the engine:

- A catalog holds the **integer** categories: `many` for Czech and Slovak and `other` for Polish, Russian and
  Ukrainian are reached only by fractions and have no entry (`CATALOG_FORMAT.md` §7.3).
- A form that covers more than one number must contain the number: French and Portuguese `one` covers 0 and 1,
  Russian and Ukrainian `one` covers 1, 21, 31, … (rule V-04).
- Spanish, French and Portuguese have `many` for whole millions. A translation gives it the wording its language
  uses for "1 000 000 de archivos"; where the wording does not change, it repeats the `other` text.
- A size or duration with a fraction ("1.5 KB") is not a `count`: its unit is an abbreviation that does not
  inflect (§4). The word "bytes" is only ever written after an integer.
- The same holds for every `number` that can have decimals ("{value} megapixels", "{value} bytes/s"): no
  plural form is chosen for it, and in most languages a fraction needs a form of its own (French takes the
  singular below 2; Czech, Polish and Russian a genitive). A translation therefore writes the unit's symbol after
  such a number ("MP", "Mpx", "B/s", "o/s"), or puts the number after a colon. The message's note says that the
  value has decimals. Three translators of EX14 arrived at this independently.
- When a sentence needs agreement with a number that is not its `plural` placeholder, the sentence is split
  (`CONVERSION_RULES.md` §3.6).

## 3. Percentages

Type `percent`: a fraction from 0 to 1, written as `ToString("P0", Numbers)`, or `P1` with `style` `decimal1`. The
sign and its place therefore follow the regional format ("42%" for en-US, "42 %" for de-DE, fr-FR and cs-CZ).
.NET writes an ordinary space (U+0020) in the patterns that have one [doc: `Number.Formatting.Common.cs`, .NET
10; CLDR has a no-break space there]; `Fmt.Percent` replaces it by U+00A0 in every UI language but English, as §4.2 does for sizes, so that a
  percentage never breaks at a line end. English keeps the regional spacing. Every rendering follows the
  bidi-control rule of §2.1. A translation never writes a percent sign next to a `percent`
placeholder.

## 4. Sizes

### 4.1 Styles

A `size` is a count of bytes. All styles use binary multiples (1 KB = 1,024 bytes), as FileCat does today.

| Style | Used for | Rule |
|---|---|---|
| `unit` (default) | Sentences and status lines | Negative: the message `Core.Units.UnknownSize` ("unknown size"). Below 1,024: the plural message `Core.Units.Bytes` ("{count} byte", "{count} bytes"). Below 1,000,000: bytes / 1,024 with the number style `decimal1` and the KB unit. From there: as `compact` |
| `compact` | The Size column and other cells | Negative: empty. Below 1,000,000: the number alone, grouped. From there: bytes / 1,024, divided by 1,024 again while the value is 1,000 or more and a larger unit exists; the number with two decimals below 10 (`0.0#`), one below 100 (`0.0`), none from there; a space; the unit (KB to EB) |
| `exact` | Where every byte counts | Negative: `Core.Units.UnknownSizeShort` ("unknown"). Otherwise `Core.Units.Bytes` |
| `binary` | The terminal (IEC units) | Below 1,024: the number and the byte symbol (`Core.Units.ByteSymbol`, "B"). From there: divided by 1,024 while 1,024 or more; one decimal below 100 (`0.0`), none from there; a space; the unit (KiB to EiB) |
| `binaryWhole` | Window and dictionary sizes of compression methods; a fixed limit that a text writes out ("2 GiB") | The value is a count of bytes like every `size` (the call site passes `1L << exponent`). Below 1 MiB it is written as bytes / 1,024 with the KiB unit, from there as bytes / 1,048,576 with the MiB unit, without decimals. A value that is not a whole number of its unit is written in the style `binary`. Clarified in L-A7: a whole number of GiB, TiB, PiB or EiB is written with that unit ("2 GiB"; 1.5 GiB stays "1536 MiB"), because a size that a text writes out becomes a placeholder (`CONVERSION_RULES.md` §3.2) and its English must not change; no window of a compression method is that large |

These are today's rules: `unit` is `Formatters.SizeWithUnit` and `CabTexts.Size`, `compact` is `SizeText.Compact`,
`exact` is `Formatters.ExactSize`, `binary` is `TerminalText.Bytes`, and `binaryWhole` is `CabTexts.WindowSize`.
English output is unchanged except for the regional digits in the terminal and the CAB texts (rule E-09) and
for the private size helpers that have no style of their own (rule E-13; `CONVERSION_RULES.md` §4 gives each
helper its style).

### 4.2 Unit messages

The units are messages of the area `Units` in `FileCat.Core`, each with a `number` placeholder:
`SizeKB` ("{value} KB"), `SizeMB`, `SizeGB`, `SizeTB`, `SizePB`, `SizeEB`; `SizeKiB` to `SizeEiB`; `ByteSymbol`
("{value} B"); `Bytes` (plural, with a `count` placeholder). Their role is `label`, and their names are fixed here
(the name algorithm of `CONVERSION_RULES.md` §2.2 does not apply to this area). A translation writes the number and the unit in its language's order and puts a
no-break space (U+00A0) between them; the English source has an ordinary space, and English output keeps it, so that an English FileCat writes a size
exactly as it does today. In every other language the formatter turns an ordinary space between the number and
the unit into a no-break space, so that a size never breaks across lines.

### 4.3 Units by language

What each catalog uses. The vendor column says where the choice comes from (`TRANSLATION_GUIDE.md` §5 has each
language's guide; `SOURCES.md` §3 the sources). CLDR's short forms are given where they differ, because FileCat
follows the operating-system vendors' usage, which is what file managers on those systems show.

| Language | "bytes" (forms) | KB … EB | KiB … EiB | Vendor usage; CLDR 49 short form |
|---|---|---|---|---|
| en | 1 byte; 2 bytes | KB, MB, GB, TB, PB, EB | KiB … EiB | Windows: KB; CLDR: kB |
| es | 1 byte; 2 bytes | KB, MB, GB, TB, PB, EB | KiB … | Microsoft terminology: KB; CLDR: kB |
| pt-BR | 1 byte; 2 bytes | KB, MB, GB, TB, PB, EB | KiB … | Microsoft terminology: KB; CLDR: kB |
| de | 1 Byte; 2 Bytes | KB, MB, GB, TB, PB, EB | KiB … | Microsoft style guide: KB, MB, GB; CLDR: kB, "Byte" unchanged after a number |
| fr | 1 octet; 2 octets | Ko, Mo, Go, To, Po, Eo | Kio, Mio, Gio, Tio, Pio, Eio | Microsoft terminology: Ko, Mo, Go; CLDR: ko |
| cs | 1 bajt; 2 bajty; 5 bajtů | kB, MB, GB, TB, PB, EB | KiB … | Microsoft terminology and CLDR agree on kB |
| pl | 1 bajt; 2 bajty; 5 bajtów | KB, MB, GB, TB, PB, EB | KiB … | Microsoft: KB; CLDR: kB |
| sk | 1 bajt; 2 bajty; 5 bajtov | kB, MB, GB, TB, PB, EB | KiB … | Microsoft terminology and CLDR agree on kB |
| uk | 1 байт; 2 байти; 5 байтів | КБ, МБ, ГБ, ТБ, ПБ, ЕБ | КіБ, МіБ, ГіБ, ТіБ, ПіБ, ЕіБ | Microsoft: КБ; CLDR: кБ |
| ru | 1 байт; 2 байта; 5 байт | КБ, МБ, ГБ, ТБ, ПБ, ЭБ | КиБ, МиБ, ГиБ, ТиБ, ПиБ, ЭиБ | Microsoft: КБ; CLDR: кБ |
| zh-Hans | 1 字节 | KB, MB, GB, TB, PB, EB | KiB … | CLDR: kB; long form 字节 |
| he | בייט אחד; 2 בייטים | KB, MB, GB, TB, PB, EB (Latin, left to right) | KiB … | CLDR: kB, בייט |

The rows are the seed of each language's `Units` area; the language's reviewer confirms them
(`TRANSLATION_GUIDE.md` §8). CLDR 49 has no exabyte and no binary units: "EB" and the "KiB" row follow each
language's own pattern (French "Eo", "Kio"; Russian "ЭБ", "КиБ"). The byte symbol alone, where a text needs
it, is "B", French "o", Ukrainian and Russian "Б". In Hebrew a Latin unit with its number forms one left-to-right run, which the
formatter isolates (§9.3).

### 4.4 The Size column

The file list formats a size for every visible row at every repaint. `Fmt.Size(long bytes, SizeStyle.Compact)`
therefore takes the unit texts from a per-language array built once (six strings), formats the number into a
stack buffer and allocates one string per call, as `SizeText.Compact` does today; it does not go through
`Loc.Format`. `TESTS.md` §13 measures it with the lookup budget.

## 5. Rates

Type `rate`: bytes per second.

| Input | Text (English) |
|---|---|
| Not finite, zero or negative | `Core.Units.RateZero`: "0 bytes/s" |
| Below 1 | `Core.Units.RateBelowOne`: "<1 byte/s" |
| With `style` `average`, below 1,024 | The number with `decimal1`, in `Core.Units.RateBytes` ("{value} bytes/s") |
| Otherwise | The size of the rounded value in style `unit`, in `Core.Units.Rate` ("{size}/s") |

`RateZero` and `RateBelowOne` hold their digit as text: the number is fixed, so the translator writes the form
it needs (a number that never varies is not a placeholder, `CONVERSION_RULES.md` §3.2).

A translation writes its own "per second" form ("{size}/s" in every first-wave language; Russian and Ukrainian
"{size}/с"; Chinese "{size}/秒"; Hebrew "{size}/שנ׳"). In `RateBytes` a translation writes the byte symbol ("{value}
B/s", French "{value} o/s", Russian "{value} Б/с"), not the word: after a decimal number the word would need the form for fractions (cs "bajtu", pl "bajta"). The symbol is required in cs, pl, sk, uk, fr, pt-BR and de; a language whose word is right after every number (es, zh-Hans, he, and ru with the unit designation "байт") may write the word.

## 6. Durations and time left

### 6.1 Durations

Type `duration` (a `TimeSpan`).

| Style | Rule (English output) |
|---|---|
| default (desktop) | Below 60 s: "{s} s". Below 1 h: "{m} min", or "{m} min {s} s" when the seconds are not 0. From there: "{h} h", or "{h} h {m} min" |
| `padded` (terminal) | Below 60 s: "{s} s" (rounded up). Below 60 min: "{m} min" (rounded up). Below 48 h: "{h} h {mm} min". From there: "{d} d {hh} h", with two-digit minutes and hours |
| `long` | Whole words with plural agreement: "1 second", "5 minutes", "2 hours" (plural messages `Core.Units.Seconds`, `Minutes`, `Hours`, `Days`). The two largest units that are not 0, the smaller one rounded half up and joined to the larger one with `Core.Lists.ListPlain` ("2 hours, 5 minutes"). Only for a duration that stands alone or after a colon: inside a clause a language needs another case (Russian "до 1 секунды"), so there the number is the sentence's own `count` placeholder and the unit word is part of the sentence ("Retrying in {count} seconds"), or the default style is used |

The messages: `DurationS` ("{s} s"), `DurationMin`, `DurationMinS` ("{m} min {s} s"), `DurationH`, `DurationHMin`,
`DurationDH`. A translation writes its abbreviations; they do not inflect.

| Language | second, minute, hour, day (abbreviations) |
|---|---|
| en, es, pt-BR, fr, cs, sk | s, min, h, d (French: j for day) |
| de | s, min, h, T |
| pl | s, min, godz., d |
| uk | с, хв, год, дн. |
| ru | с, мин, ч, дн. |
| zh-Hans | 秒, 分钟, 小时, 天 (with a space after the number, as in running text) |
| he | שנ׳, דק׳, שע׳, ימ׳ |

### 6.2 Time left

Type `timeLeft` (`TimeEstimate`: a likely and a pessimistic time). The rounding is today's (`Formatters.TimeSpanRange`):
to 5 s below a minute, 10 s below two, 30 s below ten, 1 min below an hour, 5 min below ten hours, 30 min above.

| Case | Message | English |
|---|---|---|
| The high value is below 10 s | `TimeAFewSeconds` | a few seconds |
| High is at most 15 % or 10 s above low | `TimeAbout` | about {duration} |
| Low is below 10 s | `TimeUpTo` | up to {duration} |
| Both below a minute | `TimeRangeS` | {low}–{high} s |
| Both whole minutes below an hour, low at least 2 min | `TimeRangeMin` | {low}–{high} min |
| Otherwise | `TimeRange` | {low} – {high} (two durations) |

The value is a phrase, complete in itself. The word "left" belongs to the sentence that uses it
("{left} left" becomes "noch {left}", "осталось {left}"). Where a verb would have to agree
with the number (Spanish, Portuguese, French, Hebrew, Czech, Slovak, Polish: "zbývá 1 min" but "zbývají 2 min"),
the translation uses a label instead ("tiempo restante: {left}", "temps restant : {left}", cs "zbývající čas:
{left}", sk "zostávajúci čas: {left}", pl "pozostały czas: {left}"). The words for "about" and "up to" are chosen so that they govern no case
(uk "приблизно", ru "примерно", not "близько", "около").

## 7. Dates and times

| Type and `style` | Text | Today's code |
|---|---|---|
| `dateTime` (`regional`, the default) | `ToString("G", Dates)`: the regional short date and long time | A `DateTime` written with `:G` or `ToString("G")` |
| `dateTime`, `regionalMinutes` | `ToString("g", Dates)` | `:g` |
| `dateTime`, `column` | With the date format setting at "Culture": as `regional`. With a custom .NET format F: F as it is | `Formatters.Date` |
| `dateTime`, `columnSeconds` | "Culture": as `regional`. Custom: F, with seconds added after its minutes when it has minutes and no seconds | `Formatters.DateWithSeconds` |
| `dateTime`, `columnMinutes` | "Culture": as `regionalMinutes`. Custom: F without its seconds | `Formatters.WithoutSeconds`, for an item whose listing states its time to the minute |
| `date` (`regional`) | `ToString("d", Dates)` | `:d` |
| `date`, `column` | "Culture": as `regional`. Custom: the date part of F (F up to its first time specifier) | `Formatters.DatePart`, for an item whose listing states its day only |
| `time` (`regional`) | `ToString("T", Dates)` | `:T` |
| `time`, `regionalMinutes` | `ToString("t", Dates)` | `:t` |

- Nothing changes in what a date shows: a date column and the texts that use the column's helpers follow the
  user's date format setting, and a date that a sentence writes with a standard format follows the regional
  format, as today. The second kind includes dates that show a person what to type (the Find dialog's hint
  "Dates such as …"), which the parser reads in the regional format; they must not follow the setting.
- The setting is `Fmt.DateFormat` (a `string`, "Culture" by default). The desktop application assigns it where it
  assigns `Formatters.DateFormat` today; filecat-tui has no such setting and leaves the default.
- `Formatters.Date(in EntryData, bool)`, which chooses between these by what an item's listing states (the day,
  the minute, the second), stays a helper of the desktop application and calls `Fmt` with the style it chose.
- A custom format is applied with a format object that has the invariant culture's patterns and the **UI
  language's** month and day names: a clone of the invariant `DateTimeFormatInfo` into which `MonthNames`,
  `MonthGenitiveNames`, `AbbreviatedMonthNames`, `AbbreviatedMonthGenitiveNames`, `DayNames`,
  `AbbreviatedDayNames`, `ShortestDayNames`, `AMDesignator` and `PMDesignator` are copied from the UI language's
  culture. The genitive sets matter: .NET uses them for a month that stands beside a day number, and without
  them Czech, Polish, Slovak, Ukrainian and Russian would show "21. prosinec 2026" for "21. prosince 2026", or
  an English month [doc: `DateTimeFormatInfo.cs`, `DateTimeFormat.cs`, .NET 10]. English output is unchanged; a
  German user's "dd. MMMM yyyy" shows "21. Dezember 2026", a Czech user's "d. MMMM yyyy" shows "21. prosince
  2026" and "MMMM yyyy" shows "prosinec 2026".
- The calendar is the regional format's. An Israeli regional format with the Hebrew calendar, a Thai one with the
  Buddhist calendar: dates appear as the system formats them. A date that holds a right-to-left character is
  isolated (§9.3).
- A value outside the calendar's range is written with the fallback of §14.
- Time stamps labelled UTC in reports stay ISO 8601 in every language.
- filecat-tui's two date columns keep their present form in every language: `MMM dd HH:mm` or `MMM dd  yyyy` in
  12 cells and `MMM dd`, `HH:mm` or `yyyy` in 6 cells, written with the invariant culture, so the month is the
  English three-letter abbreviation. A culture's own abbreviated month names do not fit these columns (measured in
  EX9: 11 of 12 Russian months, all Ukrainian and 10 Hebrew ones exceed six cells). The Properties page, status
  rows and sentences use the types of this section. Known limitation K-9 of the main plan.

## 8. Quotation marks, lists, joiners

### 8.1 Quotation marks around names

Written in the catalog text around the placeholder; rule V-11 checks them.

| Language | Marks | Code points |
|---|---|---|
| en, es, pt-BR, zh-Hans | “name” | U+201C, U+201D |
| de, cs, sk | „name“ | U+201E, U+201C |
| pl | „name” | U+201E, U+201D |
| fr | « name » with a no-break space inside each mark | U+00AB, U+00A0, U+00A0, U+00BB |
| uk, ru | «name» | U+00AB, U+00BB |
| he | "name" | U+0022, U+0022 (the paragraph after this table gives the reason) |

Hebrew: CLDR 49 gives U+201D for both marks; published Hebrew typography uses the low-high pair „name” or the
straight pair. FileCat's Hebrew catalog uses **"name"** with U+0022 on both sides, the form every Hebrew keyboard
types and every font shows, until the Hebrew reviewer chooses otherwise (`TRANSLATION_GUIDE.md` §5.11); V-11 accepts
U+0022 and U+201D for Hebrew.

A translation does not begin with a quoted name where its sentence can be turned (`docs/design/cab/UI_TEXT.md`
§1 has this rule for new English texts). English texts converted from the baseline keep their wording, also
where they begin with a name ("“{name}” already exists in {folder}."). The validator does not check this; it is
a point of the review checklist (`TRANSLATION_GUIDE.md` §8.3).

### 8.2 Joiners

Code joins finished texts only with these functions. Each takes and returns `LocalizedText` (§15 has the
signatures), and each is a message of the area `Lists` in `FileCat.Core` with the name given in the table and
placeholders of the type `msg` (§16 has the entries), so a language can change the punctuation and a joined text
keeps its English form. A function with more than two arguments applies its message from left to right; a part
that is `null` or empty is left out, and one remaining part is returned as it is.

| Function | English | Notes |
|---|---|---|
| `Fmt.Sentences(a, b, …)` | `Sentences`: "{a} {b}" | Chinese: no space |
| `Fmt.Lines(a, b, …)` | `Lines`: "{a}" U+000A "{b}" | The same in every language |
| `Fmt.Parts(a, b, …)` | `Parts`: "{a} · {b}" | Middle dot with spaces in every language |
| `Fmt.Clauses(a, b, …)` | `Clauses`: "{a}; {b}" | For clauses, notes or reasons in one line, where each may hold commas. French: a no-break space before the semicolon; Chinese: the full-width semicolon without a space |
| `Fmt.Gap(a, b)` | `Gap`: "{a}", two spaces, "{b}" | For a visual gap on one row; the message has the role `hint`, whose rule allows the two spaces (V-08) |
| `Fmt.LabelValue(label, value)` | `LabelValue`: "{label}: {value}" | French: a no-break space before the colon; Chinese: the full-width colon without a space |
| `Fmt.Bullets(items)` | `Bullet`: "• {item}" per line | |
| `Fmt.Route(from, to)` | `Route`: "{from} → {to}" | For a source and its destination, an old and a new value, and a path through menus. The arrow is part of the message, so a right-to-left language writes "←" (§10). The two " → " joiners of `Formatters` and `TerminalText.Arrow` are replaced by it: no arrow is written by code |
| `Fmt.Range(low, high)` | `Range`: "{low}–{high}" | A message like the others: the en dash without spaces in every first-wave language except Slovak, whose translation is "{low} – {high}" |

### 8.3 Lists

`Fmt.List(items, kind)` and `Fmt.List(items, kind, max, moreCount)`. The patterns are messages of the area `Lists`
with the placeholders `{a}` and `{b}` of the type `msg` and the role `label`: `ListAndTwo` (a list of two),
`ListAndStart` (the first item and the rest), `ListAndMiddle` (an item in the middle and the rest), `ListAndEnd`
(the last two items), the same four for `Or`, and `ListPlain` (two items of a list that is not a sentence). In
English `ListAndStart`, `ListAndMiddle`, `ListOrStart`, `ListOrMiddle` and `ListPlain` are all "{a}, {b}"; they are
separate messages because other languages need them apart. Seeded from CLDR 49's list patterns:

| Language | `ListAndTwo` | `ListAndEnd` | `ListOrTwo` | `ListOrEnd` | Start, middle and plain patterns join with |
|---|---|---|---|---|---|
| en | {a} and {b} | {a}, and {b} | {a} or {b} | {a}, or {b} | ", " |
| es | {a} y {b} | {a} y {b} | {a} o {b} | {a} o {b} | ", " |
| pt-BR | {a} e {b} | {a} e {b} | {a} ou {b} | {a} ou {b} | ", " |
| de | {a} und {b} | {a} und {b} | {a} oder {b} | {a} oder {b} | ", " |
| fr | {a} et {b} | {a} et {b} | {a} ou {b} | {a} ou {b} | ", " |
| cs | {a} a {b} | {a} a {b} | {a} nebo {b} | {a} nebo {b} | ", " |
| pl | {a} i {b} | {a} i {b} | {a} lub {b} | {a} lub {b} | ", " |
| sk | {a} a {b} | {a} a {b} | {a} alebo {b} | {a} alebo {b} | ", " |
| uk | {a} та {b} | {a} та {b} | {a} або {b} | {a} або {b} | ", " |
| ru | {a} и {b} | {a} и {b} | {a} или {b} | {a} или {b} | ", " |
| zh-Hans | {a}和{b} | {a}和{b} | {a}或{b} | {a}或{b} | "、" |
| he | {a} ו{b}; before an item that does not begin with a Hebrew letter {a} ו-{b} | the same two | {a} או {b} | {a} או {b} | ", " |

- **The "and" patterns look at the next item.** `ListAndTwo` and `ListAndEnd` are selector messages
  (`CATALOG_FORMAT.md` §5.4) over a placeholder `next` of the new enum `ListNext` (`FileCat.Core.Localization`,
  members `ownScript` and `other`), which `Fmt.List` fills from the rendered item `{b}`: it skips isolate
  controls, quotation marks and white space at the item's start and looks at the first character left;
  `ownScript` when that is a letter of the catalog's script, `other` when it is a digit, a letter of another
  script or a mark. The scripts are told apart by fixed ranges in the new `Scripts` helper (same namespace), which
  the Chinese spacing of §10 uses too: Latin U+0041–U+005A, U+0061–U+007A, U+00C0–U+024F without U+00D7 and
  U+00F7, and U+1E00–U+1EFF; Greek U+0370–U+03FF; Cyrillic U+0400–U+052F; Hebrew U+05D0–U+05EA and
  U+05EF–U+05F2; Han U+3400–U+4DBF, U+4E00–U+9FFF, U+F900–U+FAFF and U+20000–U+323AF; digits U+0030–U+0039. Hebrew needs it: the
  prefix "ו" attaches to a Hebrew word directly ("תיקיה אחת וקובץ אחד") and takes a hyphen before a digit or
  foreign text ("3 תיקיות ו-12 קבצים", "a.txt ו-b.txt"), and a list's items are of both kinds; CLDR's own list
  formatter decides the same way at run time [doc: ICU `listformatter.cpp`]. Every other first-wave language has
  the same text in both variants. The cs and sk seeds have a no-break space after the conjunction
  ("{a} a\u00A0{b}"), as CLDR has.
- Spanish changes "y" to "e" before a word that starts with the sound i, and "o" to "u" before o; names of files
  make this unpredictable, so the Spanish catalog keeps "y" and "o".
- `ListPlain` joins with the separator alone (for lists that are not sentences).
- A capped list gets one more item at its end: the plural message `Core.Lists.CountMore` ("{count} more"; the
  name is fixed here), joined like any last item with `ListAndEnd` (or `ListAndTwo`). English reads "a, b, and 5
  more" as before; Russian reads "a, b и ещё 5", without the comma that only English writes before "and".
- Each item is isolated by its type before it is joined (§9.3).
- Lists that are sorted for display are sorted by the UI language's collation, ignoring case
  (`Loc.Language.Culture.CompareInfo`, `CompareOptions.IgnoreCase`); lists of file names keep the order their
  producer gave them.

### 8.4 Sentence marks

`Fmt.FirstSentence(text)` (rule T-61) ends a sentence at the first of: ". ", "! ", "? ", "… " followed by a
letter; or "。", "！", "？" (no space needed); or the end of the text. A period inside a number, a path, a file
extension or an isolated value does not end a sentence: the function works on `TextSegments` and looks at literal
segments only. Nor does a period that follows a digit (an ordinal: "1. svazek", "2. Datei") or a single letter
("z. B.", "d. h."), or that ends a token of the language's registry list `abbreviations` (optional; seeds: de
"bzw.", "ca.", "ggf.", "inkl.", "max."; ru "напр.", "тыс."; uk "напр.", "тис."; cs "např.", "tj."; sk "napr.",
"t. j."; pl "np.", "tzn.").

## 9. Names, paths and outside text

### 9.1 Escaping and shortening

| Type | Escaping | Shortening |
|---|---|---|
| `name` | `DisplayNameEscaping.Escape` | To `max` displayed units (default 80) in the middle, when the escaped text is longer: "…" stands between a head of at most ⌊(`max` − 1) / 2⌋ units and a tail of at most `max` − 1 − head units (39 and 40 for 80; 19 and 20 for 40). Head and tail hold whole displayed units only: a surrogate pair or an escape token (`\uXXXX`, `\UXXXXXXXX`) that does not fit is left out. This is today's `CabTexts.ShortName` [code], for any `max` |
| `path` | Tokenize the raw `PathValue`, then use `DisplayNameEscaping.Escape` per component. | Apply `max` (default 160) to displayed units before adding controls. Preserve the root and as many last components as fit. A middle omission is one "…" token. Shorten a last component by the `name` rule. If the root and a shortened last component cannot fit together, show an omission token and the shortened last component. |
| `path` with the `style` `quoted` | Written as a JSON string literal, quotation marks included, with JSON's escapes (what the reports write today) | Never shortened. For the lines of a report that show a whole path (main plan §4.12.4); rule V-02 allows the style only in a message of the role `report` |
| `text` | `DisplayNameEscaping.Escape`; line breaks become spaces | To `max` (default 256) at the end, with "…" |
| `code` | None when every character is in U+0020 to U+007E; otherwise treated as `text` | None |

`PathValue(string? Text, PathSyntax Syntax)` and `PathSyntax { Windows, Slash }` live in
`FileCat.Core.Localization` (L-A3). `PathValue.Local(text)` uses the filesystem platform of the call site:
Windows accepts both slash and backslash separators. Slash syntax splits on slash only. Use it for Unix, SFTP
and FTP paths and slash-separated archive names. A caller of `TerminalText.MemberPathEvidence` keeps the member
separator it already passes. Tokenize before escaping, including server and share as separate components.
Delimiters, drive prefixes and omission markers are layout tokens. Never infer syntax from a backslash in a name.
The transient display tokens are independent of stored, editable and copied raw values.

### 9.2 What a call site passes

The raw value with its path syntax where applicable. A-09 still requires raw values. In terminal sentences
whose baseline producer is one of the evidence helpers, pass the typed evidence of
`CONVERSION_RULES.md` §4 and preserve its existing quoting and escape semantics.

### 9.3 Direction

The formatter wraps values in isolates; a catalog never holds one (`CATALOG_FORMAT.md` §5.3 gives translators the
`{ltr:…}` directive for literal text).

| Value | UI language left to right | UI language right to left |
|---|---|---|
| `name`, `text` | Wrapped in U+2068 … U+2069 (first strong) when it holds a character of class R or AL; otherwise not wrapped | Always wrapped in U+2068 … U+2069 |
| `path` | Left-to-right base. Independently wrap each escaped component that contains class R or AL in U+2066 … U+2069. Use an outer left-to-right isolate for the composed value when it contains such a component. | The same component boundaries, plus the outer left-to-right isolate for the whole path. |
| `code` | Wrap left to right when it contains R or AL. | Wrap left to right. |
| `count`, `number`, `ordinal`, `percent` | Not wrapped (digits and signs only) | Always wrapped in U+2066 … U+2069 |
| `size`, `rate`, `duration`, `timeLeft`, `date`, `time`, `dateTime`, `key`, `command`: values that hold words of the UI language (units, month names, a key's or a command's name) | Wrapped in U+2068 … U+2069 (first strong) when the formatted text holds a character of class R or AL (a Hebrew-calendar date); otherwise not wrapped | Always wrapped in U+2068 … U+2069 (first strong), the number together with its unit |
| `msg` | Not wrapped | Not wrapped |
| List items | By the item's type | By the item's type |
| The whole text of a message that is served in English (`english`, or a missing translation) or that is marked `sides` | Not wrapped | Wrapped in U+2066 … U+2069, so that an English sentence is not reordered and the first of two sides stays at the left (`RIGHT_TO_LEFT.md` §5.2, §5.4) |

Why the third row is first strong and not left to right: in Hebrew the units are Hebrew words ("שנ׳", "דק׳",
"בייטים", the month names). Inside a left-to-right isolate the number would stand at the left of its unit and the
parts of a duration would be paired wrongly: "2 דק׳ 30 שנ׳" (2 minutes 30 seconds) would be drawn so that a
reader from the right pairs 30 with minutes. With a first-strong isolate a value that begins with a Latin letter
after its digits ("1.5 MB", "Ctrl+C") stays left to right, a value without any letter ("14:05") is left to right
by the algorithm's default, and a value whose first letter is Hebrew runs from the right, its number at the right
of its unit. Test rows (the drawn order, from the left): "1.5 MB" unchanged; "512 בייטים" as `בייטים 512`;
"2 דק׳ 30 שנ׳" as `שנ׳ 30 דק׳ 2`; "21 בדצמבר 2026" as `2026 בדצמבר 21`; a Hebrew command title with its
ellipsis at the left end.

The component boundaries preserve root-to-leaf order even with adjacent Hebrew folders. In read-only
standalone displays use the same component rule in the left-to-right path run. Reports with `quoted` paths
retain their original JSON encoding at storage and copy boundaries.
[UAX #9, HL4 Example 3](https://www.unicode.org/reports/tr9/tr9-52.html#HL4_Example_3).

A value cannot end its isolate early. U+2066 to U+2069 and every other bidirectional control inside a value are
escaped by `DisplayNameEscaping` before the value is wrapped. Isolates are written only where the front end has
switched them on (`Loc.IsolationEnabled`: the desktop application from package L-C7 on, main plan §4.5). In the
terminal the same information travels as segment kinds, and no control character is written
(`RIGHT_TO_LEFT.md` §7).

## 10. Typography by language

Rules that V-11 checks (warning in a draft, error in a reviewed entry) and that `filecat-l10n draft import` applies
automatically where it says "normalized".

| Language | Rules |
|---|---|
| All | The ellipsis is U+2026, never three periods. No ASCII apostrophe or quotation mark where the language has typographic ones (English source text is exempt: it keeps what it has). A translation keeps " - " where the English text has it (terminal texts written for ASCII). A range of numbers uses the en dash, without spaces in every first-wave language except Slovak, which writes a space on each side ("2 – 5 min") |
| fr | A no-break space (U+00A0) before `:`, `;`, `!`, `?` and inside « and », as the operating-system vendors write it (normalized; V-11 also accepts the narrow no-break space U+202F, which the regional format uses inside numbers). Apostrophe U+2019 |
| de | Apostrophe U+2019. No space before `%` is written by hand (the formatter writes percentages) |
| es | Opening marks ¿ and ¡ for questions and exclamations |
| cs, sk, pl | In every role except `keywords`, `typedWord`, `proposedName` and `hint`: a no-break space after a one-letter preposition or conjunction (cs: k, s, v, z, o, u, a, i; sk: k, s, v, z, o, u, a, i; pl: w, z, o, u, i, a), and between a `count` or `number` placeholder and the word after it (both normalized). A one-letter preposition that changes with the number as it is spoken (cs and sk: k, s, v, z; pl: w, z) never stands directly before a `count`, `number` or `ordinal` placeholder (cs "z 5" but "ze 7"; sk "zo 4"; pl "ze 100"): write cs "z celkem {total}", sk "z celkového počtu {total}", pl "spośród {total}", or a label with a colon |
| ru | The dash between clauses is the em dash (U+2014) with spaces; «…» quotation marks; the abbreviation period stays ("тыс.", "напр."); the letter ё is written only where the word would otherwise be misread ("всё") |
| uk | The dash between clauses is the en dash (U+2013) with spaces, as the operating-system vendors' Ukrainian writes it; «…» quotation marks; the apostrophe inside words is U+2019 ("об’єкт"); the abbreviation period stays ("тис.", "напр.") |
| zh-Hans | Full-width punctuation in sentences: ，。、：；？！ and “ ”. Parentheses are full-width in sentences and half-width around an access key: `文件(_F)`. One space between a Han character and an adjacent Latin letter or digit that the translation itself writes; no space next to full-width punctuation or a quotation mark (normalized). **Beside a placeholder a translation writes no space at all**: the formatter adds one U+0020 between a placeholder's value and the text beside it exactly where a Han character and a Latin letter or digit meet at that edge (the registry field `hanSpacing`, `CATALOG_FORMAT.md` §7.1). A value can begin or end either way ("3 分钟", "512 字节", "1.5 MB", the Space key "空格", a path), so the catalog cannot know: "将在{duration}后重试" renders "将在 3 分钟后重试", "已复制{size}" renders "已复制 512 字节" and "已复制 1.5 MB". V-11 reports a space beside a placeholder in such a catalog. Half-width digits and Latin letters. The ellipsis after a command is "…" |
| he | No vowel points. The abbreviation marks are U+05F3 (geresh) and U+05F4 (gershayim), not the apostrophe and the quotation mark. A do-not-translate term or a command-line option whose first or last character is not a letter or digit (".NET", "HFS+", "--ui-language") stands inside `{ltr:…}`: bare, its sign would be drawn at the other end ("NET."). `draft import` writes the directive, and V-11 reports such a term that stands bare |
| Right-to-left languages | An arrow that means "becomes" or "goes to" points with the reading direction: "←" (U+2190) where the English text has "→" (U+2192), and "◂" where it has "▸" (a disclosure mark). These characters are not mirrored by the text layout, so "{from} → {to}" in a right-to-left paragraph would point from the destination to the source. V-11 reports "→" or "▸" in a right-to-left catalog and "←" or "◂" in a left-to-right one, as an error; `filecat-l10n pseudo` swaps them for `qps-plocm`; an arrow inside a `{ltr:…}` directive keeps the left-to-right form |

Capitalization and final punctuation per role are in `TRANSLATION_GUIDE.md` §4.

## 11. Key names

### 11.1 Mechanism

- `lang/keynames.json` holds one table per name (`en`, `de`, …); a language's `keyNames` field in
  `lang/languages.json` names the table it uses. A table maps each canonical key name of `KeyChord` (`Enter`,
  `Escape`, `PageDown`, `Delete`, `D1`, `Add`, `OemPeriod`, …) and each modifier to its display name, optionally by
  system (`windows`, `linux`, `macos`), and optionally to a spoken name used in accessible text.
- `KeyNames.Display(chord)` writes the modifiers in the order Ctrl, Alt, Shift, Meta, joined with "+", without
  spaces, then the key. A key without an entry shows its canonical name.
- **filecat-tui has its own column.** A table may give a key a `terminal` name, which filecat-tui shows instead of
  the display name (`KeyNames.Display(chord, KeyNameUse.Terminal)`; the terminal's messages are formatted with that
  use). A key without a `terminal` name in the language's table takes the English table's terminal name. The
  English table gives every key its display name there, except Backspace, which is "Bksp" as the terminal's rows
  write it today. The first-wave tables give only the four arrow keys a terminal name, the symbols ↑ ↓ ← →. So
  filecat-tui shows Enter, Esc, Tab, Space, Bksp, Del, Ins, Home, End, PgUp, PgDn, Ctrl, Alt and Shift in every
  language. Reason: its rows must fit 60 columns, and the pilot's German key rows were wider than the English
  ones in every case, by what "Eingabe", "Rücktaste" and "Bild-auf/Bild-ab" add [EX14]; programs in terminals
  show these key names in every locale.
- A `key` or `command` placeholder shows the display name. In the roles `accessibleName`, `accessibleHelp` and
  `announcement` it shows the spoken name where the table has one.
- A translation never writes a key name as text (rule V-12).
- Stored bindings use the invariant form (`CONVERSION_RULES.md` §5.3), never these names.

### 11.2 English (unchanged from today's `KeyChord.DisplayNames`)

Ctrl, Alt, Shift; Meta (Windows, Linux), Cmd (macOS); Enter, Esc, Tab, Space, Backspace, Del, Ins, Home, End, PgUp,
PgDn, Up, Down, Left, Right, F1 to F24, the digits 0 to 9, Num+, Num-, Num*, Num/, and the punctuation keys by
their character.

### 11.3 Other languages (seed tables)

Only the entries that differ from English are listed; every other key shows its English name. Arrow keys are the
symbols ↑ ↓ ← → in every language except English (their spoken names are the language's words). The rows follow
the operating-system vendors' key-name lists where a published list exists (`TRANSLATION_GUIDE.md` §5).

| Language | Modifiers | Enter | Esc | Space | Backspace | Del | Ins | Home | End | PgUp | PgDn |
|---|---|---|---|---|---|---|---|---|---|---|---|
| de | Strg, Alt, Umschalt (macOS: Ctrl, Alt, Umschalt, Cmd) | Eingabe | Esc | Leertaste | Rücktaste | Entf | Einfg | Pos1 | Ende | Bild-auf | Bild-ab |
| fr | Ctrl, Alt, Maj | Entrée | Échap | Espace | Retour arrière | Suppr | Inser | Origine | Fin | Pg préc | Pg suiv |
| es | Ctrl, Alt, Mayús | Entrar | Esc | Espacio | Retroceso | Supr | Ins | Inicio | Fin | Re Pág | Av Pág |
| pt-BR | Ctrl, Alt, Shift | Enter | Esc | Espaço | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| cs | Ctrl, Alt, Shift | Enter | Esc | Mezerník | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| pl | Ctrl, Alt, Shift | Enter | Esc | Spacja | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| sk | Ctrl, Alt, Shift | Enter | Esc | Medzerník | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| uk | Ctrl, Alt, Shift | Enter | Esc | Пробіл | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| ru | Ctrl, Alt, Shift | Enter | Esc | Пробел | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| zh-Hans | Ctrl, Alt, Shift | Enter | Esc | 空格 | Backspace | Del | Ins | Home | End | PgUp | PgDn |
| he | Ctrl, Alt, Shift | Enter | Esc | רווח | Backspace | Del | Ins | Home | End | PgUp | PgDn |

Tab is "Tab" in every table. The Windows key is "Win" on Windows and "Super" on Linux in every table except
English, which keeps "Meta"; the macOS modifiers are "Cmd" and "Alt" in every table. Caps Lock, Num Lock, Print
Screen, Pause and the Menu key are translated in German (Feststelltaste, Num, Druck, Pause, Menütaste), French
(Verr maj, Verr num, Impr. écran, Pause, Menu) and Spanish (Bloq Mayús, Bloq Num, Imp Pant, Pausa, Menú) and keep
their English names elsewhere. The numeric-pad keys are "Num+", "Num-", "Num*", "Num/" everywhere.

Where the names come from: the operating-system vendors' key tables and shortcut lists for each language
(`SOURCES.md` §3), with two deliberate departures. **Display names are short**, because they stand in menus and in
terminal hint rows: the space bar is "Espacio", "Espaço", "空格", "רווח" where the vendors write "Barra
espaciadora", "Barra de espaços", "空格键", "מקש רווח" (those are the spoken names). **Russian uses the names
printed on the keys** (Ctrl, Shift, Enter, Del), as GNOME and KDE do, not Microsoft's translated capitals (CTRL,
ВВОД, ПРОБЕЛ).

Spoken names (used in accessible text; never an abbreviation or a symbol):

| Key | es | pt-BR | de | fr | cs | pl | sk | uk | ru | zh-Hans | he |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Enter | Entrar | Enter | Eingabetaste | Entrée | Enter | Enter | Enter | Enter | Enter | Enter | Enter |
| Esc | Escape | Escape | Esc-Taste | Échap | Escape | Escape | Escape | Escape | Escape | Esc | Escape |
| Tab | Tabulación | Tab | Tabulatortaste | Tabulation | Tabulátor | Tab | Tab | Tab | Tab | Tab | Tab |
| Space | Barra espaciadora | Barra de espaços | Leertaste | Barre d’espace | Mezerník | Spacja | Medzerník | Пробіл | Пробел | 空格键 | מקש רווח |
| Backspace | Retroceso | Backspace | Rücktaste | Retour arrière | Backspace | Backspace | Backspace | Backspace | Backspace | Backspace | Backspace |
| Delete | Suprimir | Delete | Entfernen | Supprimer | Delete | Delete | Delete | Delete | Delete | Delete | Delete |
| Insert | Insertar | Insert | Einfügen | Insérer | Insert | Insert | Insert | Insert | Insert | Insert | Insert |
| Home | Inicio | Home | Pos1 | Origine | Home | Home | Home | Home | Home | Home | Home |
| End | Fin | End | Ende | Fin | End | End | End | End | End | End | End |
| Page Up | Retroceder página | Page Up | Bild auf | Page précédente | Page Up | Page Up | Page Up | Page Up | Page Up | Page Up | Page Up |
| Page Down | Avanzar página | Page Down | Bild ab | Page suivante | Page Down | Page Down | Page Down | Page Down | Page Down | Page Down | Page Down |
| Up | Flecha arriba | Seta para cima | Nach-oben-Taste | Flèche haut | Šipka nahoru | Strzałka w górę | Šípka nahor | Стрілка вгору | Стрелка вверх | 向上键 | חץ למעלה |
| Down | Flecha abajo | Seta para baixo | Nach-unten-Taste | Flèche bas | Šipka dolů | Strzałka w dół | Šípka nadol | Стрілка вниз | Стрелка вниз | 向下键 | חץ למטה |
| Left | Flecha izquierda | Seta para a esquerda | Nach-links-Taste | Flèche gauche | Šipka vlevo | Strzałka w lewo | Šípka doľava | Стрілка вліво | Стрелка влево | 向左键 | חץ שמאלה |
| Right | Flecha derecha | Seta para a direita | Nach-rechts-Taste | Flèche droite | Šipka vpravo | Strzałka w prawo | Šípka doprava | Стрілка вправо | Стрелка вправо | 向右键 | חץ ימינה |

The modifiers' spoken names: Alt is "Alt" in every language; Ctrl is "Control", in German "Steuerung" (on
macOS, whose keyboards say Ctrl, "Control") and in French "Contrôle"; Shift is "Shift", in German "Umschalt", in French "Majuscule" and in Spanish "Mayúsculas";
the Windows key is "Windows" and on macOS the Command key is "Command" in every language (German
"Befehlstaste"). Like every row of these tables they are seeds that the language's reviewer confirms.

**A key without a spoken name in the language's table** takes the language's display name when that name
holds letters, digits and spaces only ("F5", "Feststelltaste"), and otherwise the English table's spoken name
(a punctuation key is "Comma", a numeric-pad key "Numpad Plus"): a sign is never spoken as a sign. The fifteen
keys of the table above and the modifiers have a spoken name in every language, so the fallback reaches only
the punctuation keys and the numeric pad, which four default shortcuts use.

A spoken name is the name alone. Where a sentence needs the word for "key" (cs "klávesa", pl "klawisz", ru
"клавиша", fr "la touche"), the translator writes it before the placeholder, because a word that is declined
cannot be part of a key name.

### 11.4 Layout does not change names

A key is named by what the key map binds, not by the character the current keyboard layout types on it. For a
letter this is what the person expects: a German user sees `Strg+Z` for Undo although the key at that position
types "Y" on a US layout, because the binding is the key that types "Z" on their layout (Avalonia's `Key`, as
today).

**Punctuation keys are different.** Four default shortcuts are bound to keys that are named after the character
of the US layout: `Ctrl+\` (Go to root), `` Ctrl+` `` (Open terminal here; `Num/` is its other default),
`Ctrl+.` (Show hidden files and folders; `Ctrl+H` is its other default) and `Ctrl+Comma` (Settings). They are
fixed virtual keys (`KeyMapper`: `OemPipe`, `OemTilde`, `OemPeriod`, `OemComma`), and on other layouts those keys
carry other characters: on a German keyboard the first two are the keys labelled "^" and "ö" by this plan's
reading of the layouts [assumption: not run], and the backslash itself needs AltGr there. FileCat's key name
would then show a character that the key does not carry. Known limitation K-13 keeps the four physical-key defaults. G-EX6-KEYS records the actual produced character,
modifier state and command reached on each layout. A remapping that would require AltGr for ordinary input
needs a separate shortcut decision and tests.

### 11.5 The file `lang/keynames.json`

Created by package L-A2 with the table `en`; package L-C9 adds the tables of §11.3. Rule V-02 checks it.

```json
{ "version": 1,
  "tables": {
    "en": {
      "modifiers": {
        "Ctrl": { "name": "Ctrl", "spoken": "Control" }, "Alt": { "name": "Alt" }, "Shift": { "name": "Shift" },
        "Meta": { "name": "Meta", "macos": "Cmd", "spoken": "Windows key", "spokenMacos": "Command" } },
      "keys": {
        "Escape": { "name": "Esc", "spoken": "Escape" },
        "Back": { "name": "Backspace", "terminal": "Bksp" },
        "PageUp": { "name": "PgUp", "spoken": "Page Up" },
        "OemPeriod": { "name": ".", "spoken": "Period" } } } } }
```

| Member | Rule |
|---|---|
| `version` | 1 |
| `tables.<name>` | A table; `<name>` is what a language's `keyNames` field holds |
| `modifiers` | Exactly the four members `Ctrl`, `Alt`, `Shift`, `Meta` |
| `keys.<canonical>` | `<canonical>` is a key name as `KeyChord` holds it (`Enter`, `Escape`, `PageDown`, `Back`, `D1`, `Add`, `OemPeriod`, `F5`). A key without an entry shows its canonical name; the function keys and the letters need none |
| An entry | `name` (required: the display name); `windows`, `linux`, `macos` (the display name on that system, where it differs); `terminal` (filecat-tui's name); `spoken` (the name in accessible text) and `spokenMacos` (that name on macOS, where it differs). Every value is 1 to 24 characters without a control character and without "+" except as the whole of a name that ends in it ("Num+") |

The English table holds today's names of `KeyChord.DisplayNames` [code]: PageUp "PgUp", PageDown "PgDn", Delete
"Del", Insert "Ins", Escape "Esc", Back "Backspace" (terminal "Bksp"), Add "Num+", Subtract "Num-", Multiply
"Num*", Divide "Num/", Backslash "\", Backtick "`", Comma ",", OemPeriod ".", Tilde "~", D0 to D9 "0" to "9".
Its spoken names, which today's code does not have, so that a screen reader does not read an abbreviation or
a sign: Ctrl "Control", Meta "Windows key" (macOS "Command"), Escape "Escape", Delete "Delete", Insert
"Insert", PageUp "Page Up", PageDown "Page Down", Up "Up Arrow", Down "Down Arrow", Left "Left Arrow", Right
"Right Arrow", Add "Numpad Plus", Subtract "Numpad Minus", Multiply "Numpad Asterisk", Divide "Numpad Slash",
Backslash "Backslash", Backtick "Backtick", Comma "Comma", OemPeriod "Period", Tilde "Tilde". The spoken name
is `spokenMacos` on macOS when the entry has it, else `spoken` when the entry has it, else what §11.3 says
for a key without one.
Meta is the one key whose spoken name differs by system: "Command" on macOS, "Windows key" elsewhere (the key
carries that logo on the keyboards of Linux machines too).

## 12. Longest samples for length checks

Rule V-09 and V-19 substitute, for each placeholder, the longest value of its type. The tool builds these
strings itself, from this table, from the `Units` texts of the catalog it is compiling and from the key-name
table; no product code runs:

| Type | Sample |
|---|---|
| `name` | The `example` if longer, else 80 units: "Annual-report-2026-final-revised-" … "-v12.xlsx" shortened to `max` |
| `path` | 160 units: "C:\Work\Documents\…\Annual-report-2026-final.xlsx" at `max` |
| `text` | 256 units, or `max` |
| `code` | The `example`, else 16 units ("0x8007045D-ABCDE") |
| `count`, `ordinal`, `number` | 9,999,999,999 in the widest of the regional formats of §2.2 (13 units) |
| `size` | The longest of "1,023 bytes" in the language's `other` form and "999.9 KB" in its unit |
| `rate` | The `size` sample with the language's rate pattern |
| `percent` | "100 %" |
| `duration`, `timeLeft` | "59 min 59 s"; "about 59 min 59 s" in the language's messages |
| `date`, `time`, `dateTime` | "31.12.2026", "11:59:59 PM", "12/31/2026 11:59:59 PM" (the longest of en-US and de-DE patterns) |
| `key`, `command` | A `key` with a fixed chord: the display name of that chord in the language's table. A `key` without a chord: the longest display name in the language's table with three modifiers ("Strg+Alt+Umschalt+Rücktaste"). A `command`: its `example`, else the chord Ctrl+Shift+F12 in the language's key names (the tool reads no key map) |
| `msg` | The `example`, else 60 units of the pseudo-language's filler. A `msg` placeholder that holds a typed word (its `example` is the text of an entry with the role `typedWord` in the same component) is measured with the longest typed word of the catalog that is being compiled |

## 13. Error text with foreign parts

Decision D-L33; `ErrorText.ForPeople` (main plan §4.8). A message that the operating system, .NET or a library
wrote is never FileCat's sentence. FileCat says in the UI language what kind of error it was, then quotes the
foreign text as the system's message, then gives the code.

| Part | Source | Example (English UI on a Czech Windows) |
|---|---|---|
| FileCat's sentence | The selector message `Core.Errors.Foreign` by the error class | Access was denied. |
| The foreign text | A `text` placeholder: escaped, shortened to 256, isolated | System message: “Přístup byl odepřen.” |
| The code | A `msg` placeholder: one of the two code messages, or the exception type's name | (Windows error 5) |

`Core.Errors.Foreign` has one text per member of `ErrorClass`: the class sentence below, followed by
` System message: “{detail}” ({code}).` When the foreign text is empty, `Core.Errors.ForeignNoDetail` is used: the
class sentence without its period, followed by ` ({code}).` With the two code messages below, the area `Errors`
has four messages and 42 English texts. Package L-B1 writes the area by hand from this section; no literal of
today's code holds these texts.

| `ErrorClass` | Class sentence (English) |
|---|---|
| `Access` | Access was denied. |
| `NotFound` | The item was not found. |
| `Sharing` | The item is in use by another program. |
| `DiskFull` | There is not enough free space. |
| `Quota` | The disk quota is used up. |
| `TooLong` | The name or path is too long. |
| `Privilege` | A required privilege is not held. |
| `WriteProtect` | The medium is write-protected. |
| `BadName` | The name is not valid here. |
| `Blocked` | Windows Security blocked the file. |
| `Policy` | A system policy blocked the action. |
| `Device` | The device is not ready or was disconnected. |
| `Offline` | The network location is not reachable. |
| `Hardware` | The device reported a hardware error. |
| `Cloud` | The cloud storage provider is unavailable. |
| `Unsupported` | The operation is not supported here. |
| `Exists` | An item with this name already exists. |
| `Encryption` | The file's encryption could not be kept. |
| `CrossDevice` | The item is on another volume. |
| `Io` | The operation failed. |

- The code is the message `Core.Errors.WindowsError` ("Windows error {number}") for a Win32 error and
  `Core.Errors.Errno` ("errno {number}") for a Unix error, each with a `number` placeholder of the style `plain`,
  and otherwise the exception type's name as a value text of the type `code`
  (`LocalizedText.Of(MessageArg.Code(name))`).
- `ErrorText.Classify` always returns a member; `Io` is what it returns when nothing else fits, and `Io` is the
  one class without a sentence of its own in `ErrorText.Describe`.
- A caller that has its own sentence puts this text after it as a `msg` value:
  `FileCat could not open “{name}”. {reason}`.
- FileCat's own exceptions show their own message and nothing else.
- `ErrorText.Describe(exception)`, which copy, move and delete use today, keeps its nineteen longer sentences
  ("Access is denied. If the destination is a protected folder, Windows Controlled Folder Access may be blocking
  FileCat."): they become the selector message `Core.Jobs.ErrorAdvice` over `ErrorClass`, unchanged in English,
  with the nineteen members other than `Io` in its `members`; for `Io`, where the code shows the foreign message
  today, `Describe` returns `ErrorText.ForPeople(exception)`.
- These texts are new English (rule E-12 of `CONVERSION_RULES.md` §6): today the foreign message stands alone or
  directly after FileCat's sentence.

## 14. Invariant fallbacks

Formatting never throws (decision D-L12). A value that cannot be formatted is written as:

| Type | Fallback |
|---|---|
| `count`, `ordinal`, `number` | `ToString(CultureInfo.InvariantCulture)`; NaN and infinities as "?" |
| `size` | The byte count as an invariant integer with " B" |
| `rate` | A rate that is not finite is `Core.Units.RateZero` (§5) and no fallback |
| `percent` | The fraction × 100 as an invariant number with "%"; NaN and infinities as "?" |
| `duration`, `timeLeft` | Total seconds as an invariant integer with " s" |
| `date`, `time`, `dateTime` | ISO 8601 (`yyyy-MM-dd HH:mm:ss`); a value no calendar can express: "?" |
| `name`, `path`, `text`, `code` | A null value: an empty text |
| `key`, `command` | The chord's invariant form; an unbound command: the command's title |
| `msg` | A null value: an empty text |

One line goes to the log for the first fallback of each message in a session.

## 15. The members of `Fmt`

`public static partial class Fmt` (`FileCat.Core.Localization`). Every function is pure apart from reading the
process's language state, never throws (§14), and writes its result for `Loc.Language` and `Loc.Regional`, or
for the override of the current flow (main plan §4.4).

```csharp
public enum NumberStyle { Integer, Decimal1, Decimal2, Fixed1, Fixed2, Plain, TwoDigits, Hex, Invariant }  // §2.1
public enum SizeStyle { Unit, Compact, Exact, Binary, BinaryWhole }                                  // §4.1
public enum DurationStyle { Default, Padded, Long }                                                  // §6.1
public enum DateStyle { Regional, RegionalMinutes, Column, ColumnSeconds, ColumnMinutes }            // §7
public enum ListKind { And, Or, Plain }                                                              // §8.3
public enum ListNext { OwnScript, Other }                                                            // §8.3
public readonly record struct TimeEstimate(TimeSpan Likely, TimeSpan Pessimistic);                   // §6.2
public interface ICommandKeySource
{
    KeyChord? FirstChord(string commandId);      // the first chord bound to the command now, or null
    LocalizedText? Title(string commandId);      // the command's title, or null for an unknown ID
}

// Values: the text a placeholder of that type would show. For a cell, a column or a label that is a value alone.
public static string Count(long value);
public static string Number(long value, NumberStyle style = NumberStyle.Integer);
public static string Number(double value, NumberStyle style);
public static string Ordinal(long value);
public static string Percent(double fraction, bool decimal1 = false);
public static string Size(long bytes, SizeStyle style = SizeStyle.Unit);
public static string Rate(double bytesPerSecond, bool average = false);
public static string Duration(TimeSpan value, DurationStyle style = DurationStyle.Default);
public static string TimeLeft(TimeEstimate value);
public static string DateAndTime(DateTime local, DateStyle style = DateStyle.Regional);
public static string Date(DateTime local, DateStyle style = DateStyle.Regional);         // Regional or Column
public static string Time(DateTime local, DateStyle style = DateStyle.Regional);         // Regional or RegionalMinutes
public static string Name(string? value, int max = 80);       // escaped and shortened; isolated where §9.3 says
public static string Path(PathValue value, int max = 160);
public static string DateFormat { get; set; }                 // "Culture" or a .NET format; §7

// Joiners (§8.2) and lists (§8.3): they take and return LocalizedText.
public static LocalizedText Sentences(params ReadOnlySpan<LocalizedText?> parts);
public static LocalizedText Lines(params ReadOnlySpan<LocalizedText?> lines);
public static LocalizedText Parts(params ReadOnlySpan<LocalizedText?> parts);
public static LocalizedText Clauses(params ReadOnlySpan<LocalizedText?> clauses);
public static LocalizedText Gap(LocalizedText? left, LocalizedText? right);                // a missing side leaves the other alone
public static LocalizedText LabelValue(LocalizedText label, LocalizedText value);
public static LocalizedText Bullets(IEnumerable<LocalizedText> items);
public static LocalizedText Route(LocalizedText from, LocalizedText to);
public static LocalizedText Range(LocalizedText low, LocalizedText high);
public static LocalizedText List(IEnumerable<LocalizedText> items, ListKind kind);
public static LocalizedText List(IEnumerable<LocalizedText> items, ListKind kind, int max, long moreCount);
public static LocalizedText ListOfNames(IEnumerable<string> names, ListKind kind);
public static LocalizedText ListOfNames(IEnumerable<string> names, ListKind kind, int max, long moreCount);
public static LocalizedText FirstSentence(LocalizedText text);                                       // §8.4
public static LocalizedText? LanguageLine();                    // "Language: {endonym} ({id})"; null when rendering English
```

- **A value as a text.** `LocalizedText.Of(MessageArg value)` (main plan §4.3) makes a text that is one typed
  value: `LocalizedText.Of(MessageArg.Size(bytes))`, `LocalizedText.Of(MessageArg.Name(name))`. It renders like a
  placeholder of that type (escaped, shortened and isolated by its type; English and invariant in `ToEnglish()`)
  and is how a value becomes an item of a list or a part of a joiner: this is how an item's type is given.
  `ListOfNames` is `List` over `LocalizedText.Of(MessageArg.Name(name))`. An accessor's text enters a joiner as
  its `…Text` form; a `string` that a `[DisplayText]` member returned as `LocalizedText.Rendered(text)`.
- A joiner's or a list's result converts to `string` implicitly where a `string` is wanted (a `TextBlock`'s
  text, a status line), so the desktop's call sites read as before.
- `List` with `max` shows the first `max` items and then the item "{moreCount} more" (§8.3). An empty list is the
  empty text; a list of one item is that item.
- `FirstSentence` returns a text whose rendering is the first sentence of `text`'s rendering (§8.4), in the UI
  language and in English alike; its stored form is `en` alone.
- **Key maps.** A `command` placeholder asks `Loc.CommandKeys` for the command's first chord and shows its key
  name; when the source returns no chord it shows the command's title. A front end assigns `Loc.CommandKeys`
  once its key map exists and again never (its implementation reads the live key map, so a rebound key shows at
  once): the desktop application in `AppServices`, filecat-tui when its session has loaded its key overrides.
  While it is `null` (workers, tests that set none, text made before the key map exists) the formatter uses a
  source over `CommandRegistry.CreateDefault()` that it makes once: the command's first default chord and its
  title. `ToEnglish()` uses the same source and English key names.

## 16. The areas `Units` and `Lists` of `FileCat.Core`

Written by hand in package L-A3 as `src/FileCat.Core/Messages/Units.messages.json` and `Lists.messages.json`; the
rewriter never adds to them and never reuses from them. Every message has the role `label`, except `Gap`
(`hint`). The notes below are the catalog's `note` fields; "number" means a `number` placeholder that the
formatter has already written in the regional format.

| Area `Units` | English text | Placeholders | Note |
|---|---|---|---|
| `UnknownSize` | unknown size | | Shown in a sentence where a size is not known. |
| `UnknownSizeShort` | unknown | | Shown in a cell where a size is not known. |
| `Bytes` (plural by `count`) | {count} byte / {count} bytes | `count`: count | A size below 1,024 bytes, or an exact size, as a whole phrase. |
| `ByteSymbol` | {value} B | `value`: number | A size in bytes with the unit's symbol. {value}: a number. |
| `SizeKB`, `SizeMB`, `SizeGB`, `SizeTB`, `SizePB`, `SizeEB` | {value} KB (MB, GB, TB, PB, EB) | `value`: number | A size with its unit; 1 KB is 1,024 bytes. {value}: a number, with decimals in some cases. Write the unit's symbol, not a word. |
| `SizeKiB`, `SizeMiB`, `SizeGiB`, `SizeTiB`, `SizePiB`, `SizeEiB` | {value} KiB (MiB, GiB, TiB, PiB, EiB) | `value`: number | A size with its IEC unit, shown in filecat-tui. {value}: a number. |
| `RateZero` | 0 bytes/s | | A data rate of zero. |
| `RateBelowOne` | <1 byte/s | | A data rate below one byte per second. |
| `RateBytes` | {value} bytes/s | `value`: number | A data rate below 1,024 bytes per second. {value}: a number with one decimal; write the byte symbol, not the word. |
| `Rate` | {size}/s | `size`: msg | A data rate. {size}: a size with its unit, for example "1.5 MB". |
| `DurationS` | {s} s | `s`: number | A duration in seconds. |
| `DurationMin` | {m} min | `m`: number | A duration in minutes. |
| `DurationMinS` | {m} min {s} s | `m`, `s`: number | A duration in minutes and seconds. |
| `DurationH` | {h} h | `h`: number | A duration in hours. |
| `DurationHMin` | {h} h {m} min | `h`, `m`: number | A duration in hours and minutes. |
| `DurationDH` | {d} d {h} h | `d`, `h`: number | A duration in days and hours. |
| `Seconds`, `Minutes`, `Hours`, `Days` (plural by `count`) | {count} second / {count} seconds (minute, hour, day) | `count`: count | A duration that stands alone or after a colon, in whole words. |
| `TimeAFewSeconds` | a few seconds | | Time left: less than ten seconds. Stands alone or after a label. |
| `TimeAbout` | about {duration} | `duration`: msg | Time left. {duration}: a duration, for example "2 min". Use a word for "about" that does not change the form of what follows. |
| `TimeUpTo` | up to {duration} | `duration`: msg | Time left, an upper limit. {duration}: a duration, for example "2 min". |
| `TimeRangeS` | {low}–{high} s | `low`, `high`: number | Time left, a range in seconds. |
| `TimeRangeMin` | {low}–{high} min | `low`, `high`: number | Time left, a range in minutes. |
| `TimeRange` | {low} – {high} | `low`, `high`: msg | Time left, a range of two durations, for example "50 min – 1 h 10 min". |

| Area `Lists` | English text | Placeholders | Note |
|---|---|---|---|
| `ListAndTwo` (selector by `next`: `ownScript`, `other`) | {a} and {b} (both variants) | `a`, `b`: msg; `next`: enum `FileCat.Core.Localization.ListNext` | A list of two items joined by "and". The second variant is used when {b} begins with a digit or with a letter of another script. |
| `ListAndStart`, `ListAndMiddle` | {a}, {b} | `a`, `b`: msg | A list of three or more joined by "and": the first item and the rest; an item in the middle and the rest. |
| `ListAndEnd` (selector by `next`) | {a}, and {b} (both variants) | as `ListAndTwo` | The last two items of a list of three or more. |
| `ListOrTwo`, `ListOrEnd` | {a} or {b}; {a}, or {b} | `a`, `b`: msg | The same for a list joined by "or". |
| `ListOrStart`, `ListOrMiddle` | {a}, {b} | `a`, `b`: msg | As `ListAndStart` and `ListAndMiddle`. |
| `ListPlain` | {a}, {b} | `a`, `b`: msg | Two items of a list that is not a sentence. |
| `CountMore` (plural by `count`) | {count} more / {count} more | `count`: count | The last item of a shortened list: how many items are not shown. |
| `Sentences` | {a} {b} | `a`, `b`: msg | Two whole sentences, one after the other. |
| `Lines` | {a}, a line break, {b} | `a`, `b`: msg | Two lines. Keep as it is. |
| `Parts` | {a} · {b} | `a`, `b`: msg | Two parts of a status row or a caption. |
| `Clauses` | {a}; {b} | `a`, `b`: msg | Two clauses, notes or reasons in one line, where each may hold commas. |
| `Gap` | {a}, two spaces, {b} | `a`, `b`: msg | Two texts on one row with a gap between them. Keep as it is. |
| `LabelValue` | {label}: {value} | `label`, `value`: msg | A label and its value. |
| `Bullet` | • {item} | `item`: msg | One line of a bulleted list. |
| `Route` | {from} → {to} | `from`, `to`: msg | A source and its destination, an old and a new value, or a path through menus. A right-to-left language writes "←". |
| `Range` | {low}–{high} | `low`, `high`: msg | A range of two values, for example "3–7". |
| `LanguageLine` | Language: {endonym} ({id}) | `endonym`: text; `id`: code | The line in the head of a report that says which language the report is written in, for example "Language: Deutsch (de)". |

`Rate`, `TimeAbout`, `TimeUpTo` and `TimeRange` take their parts as `msg` values, which `Fmt` makes with
`LocalizedText.Of`. The areas `Names` and `Counts` are not written by hand: the rules of `CONVERSION_RULES.md` make them in Stage B. The area `Errors` is written by hand by package L-B1 from §13, which has its four messages and their 42 texts.
