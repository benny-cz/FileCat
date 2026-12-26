using System.Globalization;

namespace FileCat.Localization.Tool;

/// <summary>The rows of the reports that need nothing but what the analyzer has found. The first row of each names its columns.</summary>
internal static class Reports
{
    // A member shows texts to people when so many literals with two words or more go to it, and they are so large a part of all.
    private const int LeastProse = 3;
    private const double LeastShare = 0.2;

    public static IEnumerable<string[]> Units(IReadOnlyList<FileReport> files) =>
    [
        ["file", "line", "column", "class", "kind", "sink", "text"],
        .. files.SelectMany(f => f.Texts).Select(t => (string[])[t.File, Number(t.Line), Number(t.Column), t.Class, t.Form, t.Sink, t.Text]),
    ];

    /// <summary>
    /// The members that show texts, with the role that <c>positions.json</c> gives them. One whose texts are technical by its
    /// position has the position in place of the role: a list of <c>positions.json</c> that names it hides texts.
    /// </summary>
    public static IEnumerable<string[]> Sinks(IReadOnlyList<FileReport> files) =>
    [
        ["sink", "literals", "prose", "role"],
        .. files.SelectMany(f => f.Texts).GroupBy(t => t.Sink)
            .Select(s => (Sink: s.Key, Literals: s.Count(), Prose: s.Count(t => t.IsProse), Role: RoleOf(s)))
            .Where(s => s.Prose >= LeastProse && s.Prose >= LeastShare * s.Literals)
            .OrderByDescending(s => s.Prose).ThenBy(s => s.Sink, StringComparer.Ordinal)
            .Select(s => (string[])[s.Sink, Number(s.Literals), Number(s.Prose), s.Role]),
    ];

    private static string RoleOf(IEnumerable<ProductText> texts) =>
        texts.Select(t => t.Role).FirstOrDefault(r => r is not null)
        ?? string.Join(" ", texts.Where(t => t.IsProse && !t.IsCounted).Select(t => t.Class).Distinct().Order(StringComparer.Ordinal));

    public static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
