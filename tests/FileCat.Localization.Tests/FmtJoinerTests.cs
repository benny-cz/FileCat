using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>What joins finished texts, and the first sentence of one (<c>docs/design/localization/FORMATTING.md</c> §8.2 and §8.4).</summary>
public sealed class FmtJoinerTests
{
    private static readonly SampleMessages Sample = new("""
        "Volume": { "text": "Volume {number} is missing. Insert it now.", "args": { "number": "ordinal" }, "role": "status" },
        "Close": { "text": "Close {name}. Then try again.", "args": { "name": "name" }, "role": "status" }
        """, ("cs", "Volume", "{number}. svazek chybí. Vložte ho."), ("cs", "Close", "Zavřete {name}. Pak to zkuste znovu."));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Sentences", MemberType = typeof(TestRows))]
    public void Sentences(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Sentences(p));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Lines", MemberType = typeof(TestRows))]
    public void Lines(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Lines(p));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Parts", MemberType = typeof(TestRows))]
    public void Parts(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Parts(p));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Clauses", MemberType = typeof(TestRows))]
    public void Clauses(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Clauses(p));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Gap", MemberType = typeof(TestRows))]
    public void Gap(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Gap(p[0], p[1]));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "LabelValue", MemberType = typeof(TestRows))]
    public void LabelValue(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.LabelValue(p[0], p[1]));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Bullets", MemberType = typeof(TestRows))]
    public void Bullets(string language, string parts, string expected) => Check(language, parts, expected, Fmt.Bullets);

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Route", MemberType = typeof(TestRows))]
    public void Route(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Route(p[0], p[1]));

    [Theory]
    [MemberData(nameof(TestRows.Of), "joiners", "Range", MemberType = typeof(TestRows))]
    public void Range(string language, string parts, string expected) => Check(language, parts, expected, p => Fmt.Range(p[0], p[1]));

    [Theory]
    [MemberData(nameof(TestRows.Of), "sentences", "first", MemberType = typeof(TestRows))]
    public void FirstSentence_per_language(string language, string text, string expected) => First(language, text, expected);

    [Theory]
    [MemberData(nameof(TestRows.Of), "sentences", "goesOn", MemberType = typeof(TestRows))]
    public void FirstSentence_does_not_end_at_an_ordinal_a_single_letter_or_a_listed_abbreviation(string language, string text, string expected) => First(language, text, expected);

    /// <summary>What is null, a value without a text or a rendered text without one is no part; a message always is one.</summary>
    [Fact]
    public void Empty_parts_are_left_out()
    {
        using var scope = SeedLanguages.Use("en", "en-US");
        var (name, none) = (LocalizedText.Of(MessageArg.Name("a")), LocalizedText.Of(MessageArg.Name("")));

        Assert.Equal("a", Fmt.Parts(null, none, name, LocalizedText.Rendered(""), LocalizedText.Foreign(""), LocalizedText.FromStored(null), null));
        Assert.Same(name, Fmt.Parts(null, name));
        Assert.Equal("", Fmt.Parts());
        Assert.Equal("", Fmt.Sentences(null, null));
        Assert.Equal(["a", "a", "", "a  a"], new[] { Fmt.Gap(name, null), Fmt.Gap(null, name), Fmt.Gap(null, none), Fmt.Gap(name, name) }.Select(t => t.ToString()));
        Assert.Equal("a · 0 B", Fmt.Parts(name, LocalizedText.Of(MessageArg.Size(0, SizeStyle.Binary))));
    }

    /// <summary>A name can hold any sign, and a long one is cut; neither ends FileCat's sentence.</summary>
    [Fact]
    public void FirstSentence_does_not_end_inside_a_value()
    {
        using var scope = SeedLanguages.Use("en", "en-US");
        var name = LocalizedText.Of(MessageArg.Name("Dr. Who. Series 1"));
        var text = Fmt.Sentences(Fmt.LabelValue(LocalizedText.Rendered("Copying"), Fmt.Route(name, LocalizedText.Rendered("here."))), LocalizedText.Rendered("Wait."));

        Assert.Equal("Copying: Dr. Who. Series 1 → here.", Fmt.FirstSentence(text));
        Assert.Equal("Copying: Dr. Who. Series 1 → here.", Fmt.FirstSentence(text).ToEnglish());
    }

    /// <summary>"1. svazek" is one word more, and "report.txt. Close it" is not.</summary>
    [Fact]
    public void Period_after_a_number_ends_no_sentence_and_one_after_a_name_does()
    {
        using var scope = SeedLanguages.Use("cs", "cs-CZ");

        Assert.Equal("1. svazek chybí.", Fmt.FirstSentence(Sample.Text("Volume", MessageArg.Ordinal(1))));
        Assert.Equal("Zavřete report.txt.", Fmt.FirstSentence(Sample.Text("Close", MessageArg.Name("report.txt"))));
        Assert.Equal([("Zavřete ", SegmentKind.Literal), ("report.txt", SegmentKind.FirstStrong), (".", SegmentKind.Literal)],
            Fmt.FirstSentence(Sample.Text("Close", MessageArg.Name("report.txt"))).ToSegments().Select(s => (s.Text, s.Kind)));
        Assert.Equal("Volume 1 is missing.", Fmt.FirstSentence(Sample.Text("Volume", MessageArg.Ordinal(1))).ToEnglish());
        Assert.Equal("""{"en":"Volume 1 is missing."}""", Fmt.FirstSentence(Sample.Text("Volume", MessageArg.Ordinal(1))).ToStored());
    }

    /// <summary>The mark around an English text in a right-to-left interface closes behind the first sentence.</summary>
    [Fact]
    public void First_sentence_of_an_English_text_keeps_its_direction()
    {
        using var scope = SeedLanguages.Use("he", "he-IL", isolation: true);
        var first = Fmt.FirstSentence(Sample.Text("Close", MessageArg.Name("report.txt")));

        Assert.Equal("{2066}Close {2068}report.txt{2069}.{2069}", TestRows.Cell(first));
        Assert.True(first.ToSegments().LeftToRightBase);
    }

    [Fact]
    public void LanguageLine_names_the_language_except_in_English()
    {
        using (SeedLanguages.Use("en", "en-US")) Assert.Null(Fmt.LanguageLine());
        using (SeedLanguages.Use("de", "de-DE")) Assert.Equal("Language: Deutsch (de)", Fmt.LanguageLine()!);
        using (Loc.EnglishScope()) Assert.Null(Fmt.LanguageLine());
    }

    private static void Check(string language, string parts, string expected, Func<LocalizedText[], LocalizedText> join)
    {
        using var scope = SeedLanguages.Use(language, "en-US");

        Assert.Equal(expected, TestRows.Cell(join([.. parts.Split('|').Select(LocalizedText.Rendered)])!));
    }

    private static void First(string language, string text, string expected)
    {
        using var scope = SeedLanguages.Use(language, "en-US");

        Assert.Equal(expected, TestRows.Cell(Fmt.FirstSentence(LocalizedText.Rendered(TestRows.Text(text)))!));
    }
}
