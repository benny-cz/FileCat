using FileCat.Core.Localization;

namespace FileCat.Localization.Tests;

/// <summary>How a value from outside FileCat is made safe and short (<c>docs/design/localization/FORMATTING.md</c> §9.1).</summary>
public sealed class ValueShorteningTests
{
    private const string Escape = @"\u202E"; // a name with this character would be shown in another order
    private static readonly string Hidden = ((char)0x202E).ToString();

    [Fact]
    public void Name_is_cut_at_whole_units()
    {
        Assert.Equal(new string('a', 80), Fmt.Name(new string('a', 80)));
        Assert.Equal(new string('a', 39) + "…" + new string('b', 40), Fmt.Name(new string('a', 50) + new string('b', 50)));
        Assert.Equal("aaaa…bbbbb", Fmt.Name("aaaaaaaabbbbbbbb", 10));
        Assert.Equal("", Fmt.Name(null));

        // Half a pair or half an escape would show something that the name does not have.
        Assert.Equal("aaa…bbbbb", Fmt.Name("aaa😀aaabbbbbbb", 10));
        Assert.Equal("aaaa…bbbb", Fmt.Name("aaaaaaa😀bbbb", 10));
        Assert.Equal("aa…bbbbb", Fmt.Name($"aa{Hidden}aaabbbbbbb", 10));
        Assert.Equal("aaaa…bbb", Fmt.Name($"aaaaaaa{Hidden}bbb", 10));
        Assert.Equal($"a{Escape}…{Escape}b", Fmt.Name($"a{Hidden}aaaaaaaa{Hidden}b", 15));

        // The limit counts what is shown, and an escape has six characters.
        Assert.Equal($"aaa{Escape}b", Fmt.Name($"aaa{Hidden}b", 10));
        Assert.Equal("aaaa…bbb", Fmt.Name($"aaaa{Hidden}bbb", 10));
    }

    [Theory]
    [InlineData(PathSyntax.Windows, @"C:\Users\someone\Documents\report.pdf", 160, @"C:\Users\someone\Documents\report.pdf")]
    [InlineData(PathSyntax.Windows, @"C:\Users\someone\Documents\report.pdf", 30, @"C:\…\Documents\report.pdf")]
    [InlineData(PathSyntax.Windows, @"C:/Users/someone/Documents/report.pdf", 30, "C:/…/Documents/report.pdf")]
    [InlineData(PathSyntax.Windows, @"\\server\share\folder\sub\report.pdf", 32, @"\\server\share\…\sub\report.pdf")]
    [InlineData(PathSyntax.Slash, "/home/someone/Documents/report.pdf", 24, "/…/Documents/report.pdf")]
    [InlineData(PathSyntax.Slash, "folder/sub/deeper/report.pdf", 20, "…/deeper/report.pdf")]
    [InlineData(PathSyntax.Slash, @"/a\b/c\d", 160, @"/a\b/c\d")] // on Linux a backslash is a character of a name
    [InlineData(PathSyntax.Windows, @"C:\Work\aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.pdf", 20, @"C:\…\aaaaaaa…aaa.pdf")]
    [InlineData(PathSyntax.Slash, "/work/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.pdf", 20, "/…/aaaaaaaa…aaaa.pdf")]
    [InlineData(PathSyntax.Windows, @"C:\aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.pdf", 20, @"C:\aaaaaaaa…aaaa.pdf")]
    [InlineData(PathSyntax.Windows, @"\\a-long-server-name\a-long-share\report.pdf", 30, @"…\report.pdf")] // no room for its root
    [InlineData(PathSyntax.Windows, @"C:\Users\someone\Documents\", 20, @"C:\…\Documents\")]
    [InlineData(PathSyntax.Windows, @"C:\", 3, @"C:\")]
    [InlineData(PathSyntax.Slash, "/", 1, "/")]
    [InlineData(PathSyntax.Slash, "", 160, "")]
    [InlineData(PathSyntax.Slash, null, 160, "")]
    public void Path_keeps_root_and_last_segment(PathSyntax syntax, string? path, int max, string expected)
    {
        Assert.Equal(expected, Fmt.Path(new PathValue(path, syntax), max));
        Assert.True(expected.Length <= Math.Max(max, 3), expected);
    }

    /// <summary>Whatever the limit and the path are, the end of its last name can be read, and no escape is cut.</summary>
    [Fact]
    public void Every_limit_gives_a_path_that_fits()
    {
        string[] paths = [@"C:\Users\someone\Documents\report.pdf", @"\\server\share\folder\report.pdf", @"\\server\share\", @"D:report.pdf", $@"C:\{Hidden}\a{Hidden}b", @"\folder\report.pdf", "report.pdf"];
        foreach (string path in paths)
            for (int max = 8; max < 60; max++)
            {
                string shown = Fmt.Path(new PathValue(path, PathSyntax.Windows), max);
                Assert.True(shown.Length <= max, $"{path} has {shown.Length} characters where there is room for {max}: {shown}");
                Assert.EndsWith(path[^1..], shown, StringComparison.Ordinal);
                Assert.DoesNotContain('\\', shown.Replace(Escape, "", StringComparison.Ordinal).Replace(@"\", "", StringComparison.Ordinal));
                Assert.Equal(shown.Split('u').Length, shown.Split("u202E").Length + shown.Replace(Escape, "", StringComparison.Ordinal).Count(c => c == 'u'));
            }
    }

    [Fact]
    public void Quoted_path_is_whole_and_escaped_as_JSON()
    {
        string path = @"C:\" + new string('a', 300) + "\\b\"c";

        Assert.Equal($"\"C:\\\\{new string('a', 300)}\\\\b\\u0022c\"", Fmt.LabelValue(LocalizedText.Rendered(""), LocalizedText.Of(MessageArg.Path(new PathValue(path, PathSyntax.Windows), quoted: true))));
    }

    [Fact]
    public void Text_is_one_line_and_keeps_its_beginning()
    {
        Assert.Equal("a b c d", LocalizedText.Foreign("a\r\nb\nc\rd"));
        Assert.Equal(new string('a', 255) + "…", LocalizedText.Foreign(new string('a', 257)));
        Assert.Equal("aaaa…", LocalizedText.Of(MessageArg.Text($"aaaa{Hidden}aaaa", 10)));
    }

    [Fact]
    public void Code_in_ASCII_stays_as_it_is()
    {
        Assert.Equal(@"0x80070005 \u202E", LocalizedText.Of(MessageArg.Code(@"0x80070005 \u202E")));
        Assert.Equal($"a {Escape}", LocalizedText.Of(MessageArg.Code($"a\n{Hidden}")));
        Assert.Equal(new string('ä', 300), LocalizedText.Of(MessageArg.Code(new string('ä', 300))));
    }
}
