using System.Text.RegularExpressions;

namespace FileCat.Localization.Tool;

/// <summary>
/// A comment that takes a text out of the count and says why (<c>CONVERSION_RULES.md</c> §9.4):
/// <c>l10n: technical (another program's literal)</c>.
/// </summary>
/// <param name="CoversFile">The form <c>l10n-file</c>, which stands for the whole file.</param>
internal sealed partial record Marker(string File, int Line, string Kind, string Reason, bool CoversFile)
{
    public const string Technical = "technical";
    public const string StoredForm = "stored-form";
    public const string SameProcess = "same-process";
    public const string Pending = "pending";

    public const string Rule = "L10N-MARK";

    /// <summary>The last line that may hold the marker of a whole file.</summary>
    public const int LastLineForFile = 10;

    private const int LeastWords = 3;

    private static readonly string[] s_kinds = [Technical, StoredForm, SameProcess, Pending];

    /// <summary>Reads the text of a comment. Null when it is no marker, or, with a finding, one that says too little.</summary>
    public static Marker? Read(string comment, string file, int line, Findings findings)
    {
        if (!Start().IsMatch(comment)) return null;
        var match = Form().Match(comment);
        string? problem = !match.Success ? "a marker has the form “l10n: <kind> (<reason>)”"
            : !s_kinds.Contains(match.Groups["kind"].Value) ? $"{Findings.Quote(match.Groups["kind"].Value)} is no kind of marker: {string.Join(", ", s_kinds)}"
            : match.Groups["reason"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < LeastWords ? $"the reason of a marker has at least {LeastWords} words"
            : !match.Groups["file"].Success ? null
            : match.Groups["kind"].Value != Technical ? "a marker for a whole file has the kind “technical”"
            : line > LastLineForFile ? $"a marker for a whole file stands in its first {LastLineForFile} lines"
            : null;
        if (problem is null) return new Marker(file, line, match.Groups["kind"].Value, match.Groups["reason"].Value.Trim(), match.Groups["file"].Success);
        findings.Add(new Finding(file, line, 1, FindingLevel.Error, Rule, problem));
        return null;
    }

    [GeneratedRegex(@"^\s*l10n(?:-file)?\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    [GeneratedRegex(@"^\s*l10n(?<file>-file)?: *(?<kind>[A-Za-z-]+) *\((?<reason>.*)\)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Form();
}
