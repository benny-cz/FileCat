using FileCat.Core.Localization;
using FileCat.Terminal.Messages;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// FileCat's texts on a terminal whose locale is not UTF-8 (LANG=C): the names in them are escaped, and their own signs have an
/// ASCII form (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.5).
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed class TerminalAsciiTextTests : IDisposable
{
    public TerminalAsciiTextTests() => TerminalText.AsciiOnly = true;

    public void Dispose() => TerminalText.AsciiOnly = false;

    /// <summary>A name that a message of the libraries holds as it is gets its escapes when the text becomes a line.</summary>
    [Fact]
    public void Names_in_a_text_are_escaped_and_its_own_signs_are_not()
    {
        var text = Fmt.LabelValue(DisplayMsg.CurrentWorkLabelText, LocalizedText.Of(MessageArg.Name("žluť.txt")));
        TerminalLine line = text;
        Assert.True(line.IsLocalizedText);
        Assert.EndsWith(@"\u{17E}lu\u{165}.txt", line.Text, StringComparison.Ordinal);
        Assert.Equal(line.Text, TerminalText.Shown(text));
        // Wrapped and cut, it is the same text.
        Assert.Equal(line.Text, string.Concat(TerminalText.WordWrap(text, 12).Select(part => part.Text)));
    }

    [Fact]
    public void Quotation_marks_and_the_ellipsis_have_an_ASCII_form()
    {
        Assert.Equal("\"a\" 'b' \"c\"", TerminalText.AsciiSymbols("“a” ‘b’ „c”"));
        Assert.DoesNotContain('?', TerminalText.AsciiSymbols(TerminalText.Shown(SessionMsg.CheckingFolderText)));
    }

    /// <summary>
    /// The ellipsis of a text is three periods there, and the text is measured with them. The mark of a name that was cut keeps
    /// its cells, for it was measured already.
    /// </summary>
    [Fact]
    public void The_ellipsis_of_a_text_is_three_periods()
    {
        var text = SessionMsg.CheckingFolderText;
        Assert.Equal("Checking the folder...", TerminalText.Shown(text));
        Assert.Equal(22, TerminalText.Width(text));
        Assert.Equal(22, TerminalText.Width(text.ToSegments()));
        Assert.Equal(["Checking the ", "folder..."], TerminalText.WordWrap(text, 13).Select(line => line.Text));
        var frame = new TerminalFrame(40, 4);
        frame.Put(0, 0, text);
        frame.Put(1, 0, text.ToSegments());
        Assert.All(frame.Runs, run => Assert.Equal("Checking the folder...", TerminalText.AsciiSymbols(run.Text)));
        Assert.Equal("long na.", TerminalText.AsciiSymbols(TerminalText.Shown(LocalizedText.Of(MessageArg.Name("long na…")))));
    }

    /// <summary>The arrow of a text has two cells there and is measured with them; one in a name stays an escape.</summary>
    [Fact]
    public void The_arrow_of_a_text_has_its_two_character_form()
    {
        var text = Fmt.Route(LocalizedText.Of(MessageArg.Name("a.txt")), LocalizedText.Of(MessageArg.Name("b→c.txt")));
        Assert.Equal(@"a.txt -> b\u{2192}c.txt", TerminalText.Shown(text));
        Assert.Equal(TerminalText.Shown(text).Length, TerminalText.Width(text));
    }

    /// <summary>What a catalog's English holds beyond ASCII is drawn as a sign, never as "?".</summary>
    [Fact]
    public void Every_character_of_the_English_texts_has_an_ASCII_form()
    {
        using var scope = Loc.UseForTest("en", keyNames: KeyNameUse.Terminal);
        var missing = new List<string>();
        foreach (var message in CatalogForTests.All("FileCat.Terminal"))
            foreach (string variant in message.VariantKeys)
                for (int step = 1; step <= Math.Max(1, message.Steps); step++)
                    foreach (var part in CatalogForTests.Sample(message, variant, step).ToSegments().Where(part => part.Kind == SegmentKind.Literal))
                        foreach (char sign in part.Text.Where(c => TerminalText.AsciiSymbols(c.ToString()) == "?" && c != '?').Distinct())
                            missing.Add($"{message.Id}{variant}: U+{(int)sign:X4}");
        Assert.Empty(missing.Distinct());
    }
}
