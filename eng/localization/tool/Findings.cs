using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

internal enum FindingLevel { Error, Warning, Note }

/// <summary>One finding, written in MSBuild's canonical form so that a build shows it as its own error.</summary>
internal sealed record Finding(string File, int Line, int Column, FindingLevel Level, string Rule, string Message)
{
    public override string ToString()
    {
        string level = Level switch { FindingLevel.Error => "error", FindingLevel.Warning => "warning", _ => "note" };
        return string.Create(CultureInfo.InvariantCulture, $"{File}({Line},{Column}): {level} {Rule}: {Message}");
    }
}

/// <summary>The findings of one run, in the order of their places, each on one line.</summary>
internal sealed class Findings
{
    private readonly List<Finding> _all = [];

    public IReadOnlyList<Finding> All => _all;
    public int Errors => _all.Count(f => f.Level == FindingLevel.Error);
    public int Warnings => _all.Count(f => f.Level == FindingLevel.Warning);
    public int Notes => _all.Count(f => f.Level == FindingLevel.Note);

    public void Add(Finding finding) => _all.Add(finding);

    public void Error(SourceText source, int offset, string rule, string message) => At(source, offset, FindingLevel.Error, rule, message);

    public void Warning(SourceText source, int offset, string rule, string message) => At(source, offset, FindingLevel.Warning, rule, message);

    /// <summary>A finding about a line of a file.</summary>
    public void Warning(string file, int line, string rule, string message) => Add(new Finding(file, line, 1, FindingLevel.Warning, rule, message));

    /// <summary>A finding about a file as a whole, or about a file that is not there.</summary>
    public void Error(string file, string rule, string message) => Add(new Finding(file, 1, 1, FindingLevel.Error, rule, message));

    private void At(SourceText source, int offset, FindingLevel level, string rule, string message)
    {
        var (line, column) = source.Locate(offset);
        Add(new Finding(source.Path, line, column, level, rule, message));
    }

    public void WriteTo(TextWriter output) => Write(output, _all);

    public void WriteErrorsTo(TextWriter output) => Write(output, _all.Where(f => f.Level == FindingLevel.Error));

    private static void Write(TextWriter output, IEnumerable<Finding> findings)
    {
        foreach (var finding in findings.OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line).ThenBy(f => f.Column)
                     .ThenBy(f => f.Rule, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal))
            output.WriteLine(finding);
    }

    public string Summary => string.Create(CultureInfo.InvariantCulture, $"{Errors} errors, {Warnings} warnings, {Notes} notes");

    /// <summary>A text as a finding quotes it: on one line, with every character that does not show written as its code point.</summary>
    public static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2).Append('“');
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') { quoted.Append("\\n"); continue; }
            if (Rune.TryGetRuneAt(text, i, out var rune) && Shows(rune))
            {
                quoted.Append(rune);
                i += rune.Utf16SequenceLength - 1;
            }
            else
            {
                quoted.Append('<').Append(CodePoint(Rune.TryGetRuneAt(text, i, out rune) ? rune.Value : text[i])).Append('>');
                if (rune.Utf16SequenceLength == 2) i++;
            }
        }
        return quoted.Append('”').ToString();
    }

    public static string CodePoint(int value) => "U+" + value.ToString("X4", CultureInfo.InvariantCulture);

    private static bool Shows(Rune rune) => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
        or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.SpaceSeparator);
}
