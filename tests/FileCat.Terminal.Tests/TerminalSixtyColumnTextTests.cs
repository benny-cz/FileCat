using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A sentence a page draws on one row fits a 60-column terminal, or its statement offers a form that does: FitKeys, or a
/// test of the width. Pages no real-PTY capture reaches cut 92 sentences at 60 columns ("Try again or Esc to leave it
/// unch..."), and some of them were the page's safety notes.
/// </summary>
public sealed class TerminalSixtyColumnTextTests
{
    private const int Columns = 60;
    private static readonly Regex Interpolated = new(@"\$""(?:[^""{}\\]|\\.|\{[^{}]*\})*""", RegexOptions.CultureInvariant);
    private static readonly Regex Literal = new(@"(?<![\$@""])""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);
    private static readonly Regex CharLiteral = new(@"'(?:[^'\\]|\\.)'", RegexOptions.CultureInvariant);
    private static readonly Regex WidthTest = new(@"_width\s*(?:<=|>=|<|>)\s*\d+", RegexOptions.CultureInvariant);
    private static readonly Regex Column = new(@"^frame\.Put\(\s*[^,]+,\s*(\d+)\s*,", RegexOptions.CultureInvariant);

    [Fact]
    public void Sixty_column_pages_draw_their_sentences_whole()
    {
        string? source = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null && source is null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "src", "FileCat.Terminal", "FileCat.Terminal.csproj")))
                source = Path.Combine(directory.FullName, "src", "FileCat.Terminal");
        if (source is null)
        {
            Assert.Skip("The FileCat sources are not beside this test build.");
            return;
        }
        var found = new List<string>();
        int statements = 0;
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                int at = lines[i].IndexOf("frame.Put(", StringComparison.Ordinal);
                if (at < 0 || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                // The statement: this line from the call on, and the lines up to the one that closes its parentheses.
                var statement = new StringBuilder(lines[i][at..]);
                int last = i;
                while (Depth(statement.ToString()) > 0 && last + 1 < lines.Length) statement.Append(' ').Append(lines[++last].Trim());
                statements++;
                string text = Interpolated.Replace(CharLiteral.Replace(statement.ToString(), "' '"), "$\"\"");
                int column = Column.Match(text) is { Success: true } match ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
                var sentences = Literal.Matches(text).Select(literal => Unescape(literal.Groups[1].Value))
                    .Where(value => value.Contains(' ', StringComparison.Ordinal)).ToList();
                var wide = sentences.Where(value => TerminalText.Width(value) > Columns - column).ToList();
                if (wide.Count == 0) continue;
                bool alternative = (text.Contains("FitKeys(", StringComparison.Ordinal) || WidthTest.IsMatch(text)) &&
                    sentences.Any(value => TerminalText.Width(value) <= Columns - column);
                if (!alternative)
                    found.AddRange(wide.Select(value => $"{relative}:{i + 1}: \"{value}\" ({TerminalText.Width(value)} columns)"));
                i = last;
            }
        }
        Assert.True(statements > 500, $"Only {statements} frame.Put statements were read; the scan lost its way.");
        Assert.Empty(found);
    }

    /// <summary>The parenthesis depth of code with its string and character literals removed.</summary>
    private static int Depth(string code)
    {
        string bare = Literal.Replace(Interpolated.Replace(CharLiteral.Replace(code, "' '"), "$\"\""), "\"\"");
        return bare.Count(c => c == '(') - bare.Count(c => c == ')');
    }

    private static string Unescape(string value) => value.Replace("\\\\", "\\", StringComparison.Ordinal)
        .Replace("\\\"", "\"", StringComparison.Ordinal);
}
