using System.Globalization;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The terminal's numbers follow the regional format of the person at the computer. Where its locale is not UTF-8, the
/// characters between the digits become ones that it can show (<c>docs/design/localization/FORMATTING.md</c> §2.3).
/// </summary>
[Collection(TerminalTextPolicy.Collection)]
public sealed partial class TerminalNumberTests : IDisposable
{
    private const char NoBreak = (char)0x00a0, NarrowNoBreak = (char)0x202f, Apostrophe = (char)0x2019;
    private static readonly string AllThree = $"a{NoBreak}b{NarrowNoBreak}c{Apostrophe}d";

    public TerminalNumberTests() => Reset();

    public void Dispose() => Reset();

    private static void Reset()
    {
        TerminalText.AsciiOnly = false;
        TerminalTextPolicy.Reset();
    }

    /// <summary>A format that writes a number, and the switch that once made all of them invariant. A Guid's "N" is none.</summary>
    [GeneratedRegex(@"(?<!Guid\.NewGuid\(\))\.ToString\(""N|:N\d?\}|UseInvariantNumbers", RegexOptions.CultureInvariant)]
    private static partial Regex NumberFormat();

    [Fact]
    public void No_number_is_formatted_outside_Fmt()
    {
        if (TerminalNumberFormatTests.TerminalSource() is not { } source)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            // A comment formats nothing: the catalogs' classes quote their messages there, and a key's placeholder is "{key:N}".
            foreach (var (number, line) in File.ReadLines(file).Index())
                if (!line.TrimStart().StartsWith("//", StringComparison.Ordinal) && NumberFormat().IsMatch(line))
                    found.Add($"{relative}:{number + 1}: {line.Trim()}");
        }
        Assert.Empty(found);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("cs-CZ")]
    [InlineData("de-CH")]
    public void Regional_separator_is_shown_on_UTF8_and_is_a_space_on_ASCII_terminals(string region)
    {
        var format = RegionalFormat.ForTest(region);
        using var scope = Loc.UseForTest("en", keyNames: KeyNameUse.Terminal, regional: format);
        string separator = CultureInfo.GetCultureInfo(region).NumberFormat.NumberGroupSeparator;
        string shown = separator[0] switch { NoBreak or NarrowNoBreak => " ", Apostrophe => "'", _ => separator };

        Assert.Equal("1" + separator + "234" + separator + "567", Fmt.Number(1234567));
        Assert.Equal($"1{separator}234{separator}567 items", Drawn(1234567));
        TerminalText.AsciiOnly = true;
        Assert.Equal($"1{shown}234{shown}567 items", Drawn(1234567));

        static string Drawn(int count)
        {
            var frame = new TerminalFrame(40, 3);
            frame.Put(0, 0, DisplayMsg.ItemCountText(count));
            string row = Rows(frame)[0].TrimEnd();
            Assert.Equal(row, Assert.Single(frame.Runs).Text);
            Assert.Equal(row.Length, TerminalText.Width(row));
            return row;
        }
    }

    /// <summary>Whatever brings the three characters: a text, its segments, the title, a key row, data that a page puts as it is.</summary>
    [Fact]
    public void Ascii_session_maps_the_three_characters_everywhere()
    {
        using var scope = Loc.UseForTest("en", keyNames: KeyNameUse.Terminal, regional: RegionalFormat.ForTest("fr-FR"));
        var text = LocalizedText.Rendered(AllThree);
        Assert.All(Everywhere(), row => Assert.Contains(AllThree, row, StringComparison.Ordinal));

        TerminalText.AsciiOnly = true;
        Assert.All(Everywhere(), row =>
        {
            Assert.Contains("a b c'd", row, StringComparison.Ordinal);
            Assert.DoesNotContain('?', row);
        });

        string[] Everywhere()
        {
            var frame = new TerminalFrame(40, 8);
            frame.PutTitle(text);
            frame.Put(1, 0, text);
            frame.Put(2, 0, text.ToSegments());
            frame.Put(3, 0, LocalizedText.Rendered(text), emphasis: true);
            frame.Put(4, 0, AllThree);
            frame.Put(5, 2, TerminalText.PadCell(AllThree, 20));
            frame.Put(7, 0, new TextSegments([.. LocalizedText.Of(MessageArg.Key(new KeyChord("F1", KeyMods.None))).ToSegments(),
                new TextSegment(" " + AllThree, SegmentKind.Literal, null, null)], leftToRightBase: true));
            string[] rows = Rows(frame);
            return [.. rows[..6], rows[7]];
        }
    }

    /// <summary>
    /// A name shows what it is made of there, as every character of a name that the terminal cannot show does: mapped, it would
    /// read as another name.
    /// </summary>
    [Fact]
    public void Ascii_session_escapes_the_three_characters_of_a_name()
    {
        TerminalText.AsciiOnly = true;
        var frame = new TerminalFrame(60, 1);
        frame.Put(0, 0, TerminalEvidence.Name(AllThree));
        Assert.Contains(@"a\u{A0}b\u{202F}c\u{2019}d", Rows(frame)[0], StringComparison.Ordinal);
    }

    /// <summary>
    /// The question of a running job arrives as a finished sentence, whose parts from outside are not marked: everything in it is
    /// escaped, but not what groups the digits of its numbers.
    /// </summary>
    [Theory]
    [InlineData("fr-FR")]
    [InlineData("cs-CZ")]
    [InlineData("de-CH")]
    public void Finished_sentence_keeps_the_grouping_of_its_numbers(string region)
    {
        using var scope = Loc.UseForTest("en", regional: RegionalFormat.ForTest(region));
        string number = Fmt.Number(1234567);
        var question = LocalizedText.Rendered($"Replace {number} members of “a{NoBreak}1{(char)0x202e}.zip”?");
        string escaped = $@"a\u{{A0}}1\u{{202E}}.zip";

        Assert.Equal($"Replace {number} members of “{escaped}”?", TerminalText.Evidence(question).ToString());
        Assert.Equal($"Replace {number} members of “{escaped}”?", Assert.Single(TerminalEvidence.Lines(question.ToString())).ToString());
        TerminalText.AsciiOnly = true;
        var frame = new TerminalFrame(80, 1);
        frame.Put(0, 0, TerminalText.Evidence(question));
        Assert.StartsWith("Replace " + number.Replace(NoBreak, ' ').Replace(NarrowNoBreak, ' ').Replace(Apostrophe, '\'') + " members of ",
            Rows(frame)[0], StringComparison.Ordinal);
        // At the edge of a number, and between other characters, the same ones are part of what came from outside.
        Assert.Equal($@"{NoBreak}1{NoBreak}a{NoBreak}".Replace(NoBreak.ToString(), @"\u{A0}"), TerminalText.SentenceEvidence($"{NoBreak}1{NoBreak}a{NoBreak}"));
    }

    /// <summary>
    /// .NET writes direction marks into the percentages and dates of some regions. <see cref="Fmt"/> takes them out, so the
    /// frame shows neither the marks nor their escapes.
    /// </summary>
    [Theory]
    [InlineData("ar-SA")]
    [InlineData("he-IL")]
    public void Direction_marks_of_a_region_reach_no_screen(string region)
    {
        using var scope = Loc.UseForTest("en", regional: RegionalFormat.ForTest(region));
        string[] texts = [Fmt.Percent(0.42), Fmt.Percent(-0.425, decimal1: true), Fmt.Number(-1234567), Fmt.DateAndTime(new DateTime(2026, 12, 21, 14, 5, 9))];
        foreach (bool ascii in new[] { false, true })
        {
            TerminalText.AsciiOnly = ascii;
            var frame = new TerminalFrame(60, 4);
            for (int i = 0; i < texts.Length; i++) frame.Put(i, 0, LocalizedText.Rendered(texts[i]));
            Assert.All(frame.Runs, run =>
            {
                Assert.DoesNotContain(run.Text, TerminalFrame.IsUnsafe);
                Assert.DoesNotContain(@"\u{", run.Text, StringComparison.Ordinal);
            });
        }
    }

    private static string[] Rows(TerminalFrame frame)
    {
        var composed = frame.Compose(TerminalLook.Build(new LookInputs()));
        return [.. Enumerable.Range(0, composed.Height).Select(composed.RowText)];
    }
}
