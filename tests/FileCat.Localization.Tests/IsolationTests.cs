using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// The marks that keep a value from changing the order of the words around it
/// (<c>docs/design/localization/FORMATTING.md</c> §9.3).
/// </summary>
public sealed class IsolationTests
{
    private const string Ltr = "{2066}", First = "{2068}", End = "{2069}";

    private static readonly SampleMessages Sample = new("""
        "Copied": { "text": "Copied “{name}” to {path}", "args": { "name": "name", "path": "path" }, "role": "status" },
        "Nested": { "text": "Finished: {text}.", "args": { "text": "msg" }, "role": "status" },
        "Sides": { "text": "{left} and {right}", "args": { "left": "name", "right": "name" }, "sides": true, "role": "status" },
        "Product": { "text": "{name} is open in FileCat", "args": { "name": "name" }, "english": true, "note": "Read by a script.", "role": "status" },
        "Written": { "text": "Write {name} in a cell", "args": { "name": "name" }, "role": "status" },
        "Untranslated": { "text": "Nobody has translated {name}", "args": { "name": "name" }, "role": "status" },
        "Hint": { "text": "{key:1-9} Choose   {key} Leave", "args": { "key": { "type": "key", "chord": "Escape" } }, "role": "hint" },
        "ProposedCopy": { "text": "Copy of {name}", "args": { "name": "name" }, "role": "proposedName", "note": "The name that FileCat proposes for a copy." },
        "Finder": { "text": "copy;{name}", "args": { "name": "name" }, "role": "keywords", "note": "Words that people type to find the command." },
        "Heard": { "text": "Copied {text}", "args": { "text": "msg" }, "role": "announcement", "note": "Said after a copy." }
        """,
        ("he", "Copied", "“{name}” הועתק אל {path}"), ("he", "Nested", "הסתיים: {text}."), ("he", "Sides", "{left} מול {right}"), ("he", "Written", "כתוב {name} בתא של {ltr:.NET}"),
        ("he", "Hint", "{key:1-9} בחירה   {key} יציאה"));

    [Fact]
    public void Nothing_is_wrapped_while_isolation_is_off()
    {
        foreach (string language in new[] { "en", "he" })
        {
            using var scope = SeedLanguages.Use(language, "he-IL");
            Assert.All(Everything(), text => Assert.Equal(TextDirection.StripIsolates(text), text));
        }
    }

    /// <summary>One value of each type, with and without letters that are written from right to left.</summary>
    [Fact]
    public void LTR_language_wraps_only_values_with_a_strong_RTL_character()
    {
        using var scope = SeedLanguages.Use("en", "en-US", isolation: true);

        Assert.All(Values(), value => Assert.Equal(TextDirection.StripIsolates(value), value));
        Assert.Equal($"{First}תמונה.txt{End}", Shown(MessageArg.Name("תמונה.txt")));
        Assert.Equal($"{First}גיבוי{End}", Shown(MessageArg.Text("גיבוי")));
        Assert.Equal($"{Ltr}שגיאה 5{End}", Shown(MessageArg.Code("שגיאה 5")));
        Assert.Equal($@"{Ltr}C:\{Ltr}תמונות{End}\2026\{Ltr}קיץ{End}\a.txt{End}", Shown(MessageArg.Path(new PathValue(@"C:\תמונות\2026\קיץ\a.txt", PathSyntax.Windows))));
        Assert.Equal($"Copied “{First}א{End}” to /home/b", TestRows.Cell(Copied("א", "/home/b")));

        // An Arabic letter is of another class than a Hebrew one, and a digit of either script has no direction of its own.
        Assert.Equal($"{First}صورة{End}", Shown(MessageArg.Name("صورة")));
        Assert.Equal("٣.txt", Shown(MessageArg.Name("٣.txt")));
    }

    [Fact]
    public void RTL_language_wraps_every_placeholder_by_type()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);

        Assert.Equal(
            [$"{First}report.pdf{End}", $@"{Ltr}C:\Work{End}", $"{First}Backup{End}", $"{Ltr}0x80070005{End}", $"{Ltr}7{End}", $"{Ltr}2.5{End}", $"{Ltr}3{End}", $"{Ltr}45%{End}",
             $"{First}1.5{{00A0}}MB{End}", $"{First}512{{00A0}}בייטים{End}", $"{First}1.5{{00A0}}MB/שנ׳{End}", $"{First}2 דק׳ 30 שנ׳{End}", $"{First}20–45 שנ׳{End}", $"{First}21.12.2026{End}",
             $"{First}14:05:09{End}", $"{First}21.12.2026 14:05:09{End}", $"{First}Ctrl+C{End}", $"{First}רווח{End}", $"{First}F5{End}", "words"],
            Values().Select(v => TestRows.Cell(v)));

        Assert.Equal($@"{Ltr}C:\{Ltr}תמונות{End}\{Ltr}קיץ{End}\a.txt{End}", Shown(MessageArg.Path(new PathValue(@"C:\תמונות\קיץ\a.txt", PathSyntax.Windows))));
        Assert.Equal($"“{First}a.txt{End}” הועתק אל {Ltr}/home/b{End}", TestRows.Cell(Copied("a.txt", "/home/b")));
        Assert.Equal($"{First}a{End}, {First}b{End} ו-{First}c{End}", TestRows.Cell(Fmt.ListOfNames(["a", "b", "c"], ListKind.And)));
        Assert.Equal("", Shown(MessageArg.Name(""))); // no marks around nothing
    }

    /// <summary>
    /// The name of a file that FileCat creates would hold the marks for ever, and a word that a person types would never be the
    /// same as one with marks. What is only heard needs none either, also around a text that was rendered before.
    /// </summary>
    [Theory]
    [InlineData("en", "en-US")]
    [InlineData("he", "he-IL")]
    public void Proposed_names_typed_words_and_spoken_texts_hold_no_isolate(string language, string region)
    {
        using var scope = SeedLanguages.Use(language, region, isolation: true);
        var name = MessageArg.Name("תמונה.txt");
        Assert.Contains((char)0x2068, Sample.Text("Written", name).ToString());
        Assert.Equal("Copy of תמונה.txt", Sample.Text("ProposedCopy", name).ToString());
        Assert.Equal("copy;תמונה.txt", Sample.Text("Finder", name).ToString());
        string rendered = Sample.Text("Written", name).ToString();
        Assert.Equal("Copied " + TextDirection.StripIsolates(rendered), Sample.Text("Heard", MessageArg.Msg(LocalizedText.Rendered(rendered))).ToString());
    }

    /// <summary>A name with the character that turns a line around would hide its own ending otherwise.</summary>
    [Fact]
    public void Untrusted_value_is_escaped_before_it_is_isolated()
    {
        string name = $"photo{(char)0x202E}gpj.exe";

        using (SeedLanguages.Use("he", "he-IL", isolation: true)) Assert.Equal($@"{First}photo\u202Egpj.exe{End}", Shown(MessageArg.Name(name)));
        using (SeedLanguages.Use("en", "en-US", isolation: true)) Assert.Equal(@"photo\u202Egpj.exe", Shown(MessageArg.Name(name)));
    }

    [Fact]
    public void A_value_cannot_close_the_isolate()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);
        string hostile = $"a{(char)0x2069}b{(char)0x2066}";

        Assert.Equal($@"{First}a\u2069b\u2066{End}", Shown(MessageArg.Name(hostile)));
        Assert.Equal($@"{First}a\u2069b\u2066{End}", Shown(MessageArg.Text(hostile)));
        Assert.Equal($@"{Ltr}a\u2069b\u2066{End}", Shown(MessageArg.Code(hostile)));
        Assert.Equal($@"{Ltr}/a\u2069b\u2066/c{End}", Shown(MessageArg.Path(new PathValue($"/{hostile}/c", PathSyntax.Slash))));
        Assert.Equal($"{Ltr}\"/a\\u2069b\\u2066\"{End}", Shown(MessageArg.Path(new PathValue($"/{hostile}", PathSyntax.Slash), quoted: true)));
        Assert.Equal($@"{First}Ctrl+\u2069{End}", Shown(MessageArg.Key(new Core.Commands.KeyChord(((char)0x2069).ToString(), Core.Commands.KeyMods.Ctrl))));
    }

    [Fact]
    public void Msg_values_are_not_wrapped()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);

        Assert.Equal($"הסתיים: “{First}a{End}” הועתק אל {Ltr}/b{End}.", TestRows.Cell(Sample.Text("Nested", Copied("a", "/b"))));
        Assert.Equal("הסתיים: words.", TestRows.Cell(Sample.Text("Nested", LocalizedText.Rendered("words"))));
    }

    /// <summary>An English sentence keeps its order, and the first of two sides stays at the left.</summary>
    [Fact]
    public void Whole_text_in_English_or_with_two_sides_is_wrapped_in_a_right_to_left_language()
    {
        using (SeedLanguages.Use("he", "he-IL", isolation: true))
        {
            Assert.Equal($"{Ltr}Nobody has translated {First}א{End}{End}", TestRows.Cell(Sample.Text("Untranslated", MessageArg.Name("א"))));
            Assert.Equal($"{Ltr}{First}a{End} is open in FileCat{End}", TestRows.Cell(Sample.Text("Product", MessageArg.Name("a"))));
            Assert.Equal($"{Ltr}{First}א{End} מול {First}b{End}{End}", TestRows.Cell(Sample.Text("Sides", MessageArg.Name("א"), MessageArg.Name("b"))));
            Assert.Equal($"הסתיים: {Ltr}Nobody has translated {First}a{End}{End}.", TestRows.Cell(Sample.Text("Nested", Sample.Text("Untranslated", MessageArg.Name("a")))));

            var sides = Sample.Text("Sides", MessageArg.Name("א"), MessageArg.Name("b")).ToSegments();
            Assert.True(sides.LeftToRightBase);
            Assert.Equal([("א", SegmentKind.FirstStrong), (" מול ", SegmentKind.Literal), ("b", SegmentKind.FirstStrong)], sides.Select(s => (s.Text, s.Kind)));
            Assert.False(Copied("a", "b").ToSegments().LeftToRightBase);
        }
        using (SeedLanguages.Use("en", "en-US", isolation: true)) Assert.Equal("a and b", Sample.Text("Sides", MessageArg.Name("a"), MessageArg.Name("b")));
    }

    /// <summary>A translator marks a term whose sign would be drawn at its other end. The mark is there in every front end's window.</summary>
    [Fact]
    public void Directive_of_a_translation_is_an_isolate()
    {
        using (SeedLanguages.Use("he", "he-IL", isolation: true)) Assert.Equal($"כתוב {First}a{End} בתא של {Ltr}.NET{End}", TestRows.Cell(Sample.Text("Written", MessageArg.Name("a"))));
        using (SeedLanguages.Use("he", "he-IL")) Assert.Equal("כתוב a בתא של .NET", Sample.Text("Written", MessageArg.Name("a")));
        using (SeedLanguages.Use("he", "he-IL", isolation: true)) Assert.Equal($"{First}1-9{End} בחירה   {First}Esc{End} יציאה", TestRows.Cell(Sample.Text("Hint", KeyNames.Chord("Escape"))));
    }

    /// <summary>What leaves the screen is searched, compared and read by other programs, so it has no marks.</summary>
    [Fact]
    public void English_forms_never_hold_an_isolate()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);
        foreach (var text in Everything())
        {
            NoIsolate(text.ToEnglish());
            NoIsolate(text.ToStored(withRendering: true));
            NoIsolate(Fault.English(Fault.New<IOException>(text)));
            NoIsolate(Fault.EnglishDetails(Fault.New<IOException>(text)));
            using (Loc.EnglishScope()) NoIsolate(text);
        }
        Assert.Equal(@"Copied “תמונה” to C:\תמונות", Copied("תמונה", @"C:\תמונות").ToEnglish());

        static void NoIsolate(string text) => Assert.Equal(TextDirection.StripControls(text), text);
    }

    [Fact]
    public void StripIsolates_removes_only_U2066_to_U2069()
    {
        string others = string.Concat(new[] { 0x061C, 0x200B, 0x200E, 0x200F, 0x202A, 0x202E, 0x2065, 0x206A }.Select(c => (char)c));
        string isolates = string.Concat(Enumerable.Range(0x2066, 4).Select(c => (char)c));

        Assert.Equal("a" + others + "b", TextDirection.StripIsolates(isolates + "a" + others + isolates + "b" + isolates));
        string untouched = "report" + others;
        Assert.Same(untouched, TextDirection.StripIsolates(untouched));
    }

    [Fact]
    public void Segments_carry_no_control_character()
    {
        foreach (string language in new[] { "en", "he" })
        {
            using var scope = SeedLanguages.Use(language, "he-IL", isolation: true);
            foreach (var text in Everything())
            {
                var segments = text.ToSegments();
                Assert.All(Flat(segments), s => Assert.Equal(TextDirection.StripControls(s.Text), s.Text));
                Assert.Equal(TextDirection.StripIsolates(text), segments.ToString());
                Assert.All(segments.Where(s => s.Parts is not null), s => Assert.Equal(s.Text, string.Concat(s.Parts!.Select(p => p.Text))));
            }
        }

        static IEnumerable<TextSegment> Flat(IEnumerable<TextSegment> segments) => segments.SelectMany(s => Flat(s.Parts ?? []).Prepend(s));
    }

    [Fact]
    public void Path_segment_has_its_names_as_parts()
    {
        var path = Assert.Single(LocalizedText.Of(MessageArg.Path(new PathValue(@"C:\תמונות\a.txt", PathSyntax.Windows))).ToSegments());

        Assert.Equal((SegmentKind.Path, "path"), (path.Kind, path.PlaceholderType));
        Assert.Equal([("C:", SegmentKind.Literal), (@"\", SegmentKind.Literal), ("תמונות", SegmentKind.LeftToRight), (@"\", SegmentKind.Literal), ("a.txt", SegmentKind.LeftToRight)],
            path.Parts!.Select(p => (p.Text, p.Kind)));
    }

    /// <summary>A saved report holds elements where a window's text holds marks, in a left-to-right language too.</summary>
    [Fact]
    public void Html_puts_each_value_into_an_element_and_holds_no_isolate()
    {
        using (SeedLanguages.Use("en", "en-US", isolation: true))
        {
            Assert.Equal(@"Copied “<bdi>a &amp; &lt;b&gt;</bdi>” to <bdi dir=""ltr"">C:\<bdi dir=""ltr"">תמונות</bdi>\<bdi dir=""ltr"">a.txt</bdi></bdi>", Copied("a & <b>", @"C:\תמונות\a.txt").ToSegments().ToHtml());
            Assert.Equal("Finished: Nobody has translated <bdi>a</bdi>.", Sample.Text("Nested", Sample.Text("Untranslated", MessageArg.Name("a"))).ToSegments().ToHtml());
            Assert.Equal("<bdi dir=\"ltr\">0x80070005</bdi>", LocalizedText.Of(MessageArg.Code("0x80070005")).ToSegments().ToHtml());
            Assert.Equal("&lt;p&gt; words", LocalizedText.Rendered("<p> words").ToSegments().ToHtml());
            Assert.Equal("", default(TextSegments).ToHtml());
        }
        using (SeedLanguages.Use("he", "he-IL", isolation: true))
        {
            Assert.Equal("כתוב <bdi>a</bdi> בתא של <bdi dir=\"ltr\">.NET</bdi>", Sample.Text("Written", MessageArg.Name("a")).ToSegments().ToHtml());
            Assert.Equal("הסתיים: <bdi dir=\"ltr\">Nobody has translated <bdi>a</bdi></bdi>.", Sample.Text("Nested", Sample.Text("Untranslated", MessageArg.Name("a"))).ToSegments().ToHtml());
            Assert.Equal("<bdi dir=\"ltr\">Nobody has translated <bdi>a</bdi></bdi>", Sample.Text("Untranslated", MessageArg.Name("a")).ToSegments().ToHtml());
            Assert.All(Everything(), text => Assert.Equal(TextDirection.StripControls(text.ToSegments().ToHtml()), text.ToSegments().ToHtml()));
        }
    }

    /// <summary>Whether a program may put its own marks around a text (UAX #9, P2 and P3).</summary>
    [Fact]
    public void First_strong_direction()
    {
        Assert.Equal(FirstStrong.None, TextDirection.OfFirstStrong("12:05 - 7"));
        Assert.Equal(FirstStrong.LeftToRight, TextDirection.OfFirstStrong("1.5 MB של"));
        Assert.Equal(FirstStrong.RightToLeft, TextDirection.OfFirstStrong("30 שנ׳ a"));
        Assert.Equal(FirstStrong.RightToLeft, TextDirection.OfFirstStrong(TextDirection.IsolateLeftToRight("a") + " ב")); // what stands in an isolate does not count
        Assert.True(TextDirection.HasRightToLeft("a ب"));
        Assert.True(TextDirection.HasRightToLeft(char.ConvertFromUtf32(0x10900))); // a Phoenician letter, two units long
        Assert.False(TextDirection.HasRightToLeft("字 Жщ ٣"));
    }

    private static LocalizedText Copied(string name, string path) => Sample.Text("Copied", MessageArg.Name(name), MessageArg.Path(new PathValue(path, path.Contains(':') ? PathSyntax.Windows : PathSyntax.Slash)));

    private static LocalizedText[] Everything() =>
        [Copied("תמונה", @"C:\תמונות"), Sample.Text("Written", MessageArg.Name("א")), Sample.Text("Sides", MessageArg.Name("א"), MessageArg.Name("b")), .. Values()];

    private static string Shown(MessageArg value) => TestRows.Cell(LocalizedText.Of(value));

    /// <summary>One value of each type at least. Only a language itself puts letters into them that are written from right to left.</summary>
    private static IEnumerable<LocalizedText> Values() => new[]
    {
        MessageArg.Name("report.pdf"), MessageArg.Path(new PathValue(@"C:\Work", PathSyntax.Windows)), MessageArg.Text("Backup"), MessageArg.Code("0x80070005"), MessageArg.Count(7),
        MessageArg.Number(2.5, NumberStyle.Decimal1), MessageArg.Ordinal(3), MessageArg.Percent(0.45), MessageArg.Size(1_572_864), MessageArg.Size(512), MessageArg.Rate(1_572_864), MessageArg.Duration(TimeSpan.FromSeconds(150)),
        MessageArg.TimeLeft(new TimeEstimate(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(45))), MessageArg.Date(new DateTime(2026, 12, 21, 14, 5, 9)), MessageArg.Time(new DateTime(2026, 12, 21, 14, 5, 9)),
        MessageArg.DateAndTime(new DateTime(2026, 12, 21, 14, 5, 9)), MessageArg.Key(KeyNames.Chord("Ctrl+C")), MessageArg.Key(KeyNames.Chord("Space")), MessageArg.Command("file.copy"),
        MessageArg.Msg(LocalizedText.Rendered("words")),
    }.Select(LocalizedText.Of);
}
