using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary><c>summary.md</c>: the tables of <c>INVENTORY.md</c> §1 to §4 for the files that were read.</summary>
internal static class SummaryReport
{
    private const string Exception = "error";

    private static readonly (TextPatterns Pattern, string Name, string Rule)[] s_patterns =
    [
        (TextPatterns.Plain, "Plain literal", "C-01"),
        (TextPatterns.StartOfMember, "Constant, default value or start of a static member", "C-01a"),
        (TextPatterns.Interpolated, "Interpolated string", "C-02"),
        (TextPatterns.Number, "Number placeholder", "C-02, C-12"),
        (TextPatterns.Concatenated, "Concatenation with `+`", "C-03"),
        (TextPatterns.BuiltByAppending, "Chained `Append` calls", "C-03"),
        (TextPatterns.AddedToAnother, "Appended with `+=`", "C-03"),
        (TextPatterns.SpaceAtAnEnd, "Leading or trailing space", "C-03"),
        (TextPatterns.LowerCaseStart, "Starts with a lower-case letter", "C-03, C-04"),
        (TextPatterns.ColonAtTheEnd, "Ends with a colon", "C-03"),
        (TextPatterns.ChosenPhrase, "Conditional phrase inside a placeholder", "C-04"),
        (TextPatterns.InsertedText, "Placeholder filled by a text-producing member", "C-04"),
        (TextPatterns.ArmOfCondition, "Arm of a conditional", "C-04"),
        (TextPatterns.ArmOfSwitch, "Arm of a `switch` expression", "C-04, C-17"),
        (TextPatterns.PluralHelper, "Plural helper call in a placeholder", "C-05"),
        (TextPatterns.CountTernary, "Count ternary in a placeholder", "C-05"),
        (TextPatterns.ArmOfCountTernary, "Arm of a count ternary", "C-05"),
        (TextPatterns.NumberBeforeWord, "Number placeholder followed by a word", "C-05, C-06"),
        (TextPatterns.JoinedList, "`string.Join` in a placeholder", "C-07"),
        (TextPatterns.LineBreak, "Contains a line break", "C-07"),
        (TextPatterns.KeyName, "Key name inside the text", "C-08"),
        (TextPatterns.Element, "Collection element", "C-09, C-17"),
        (TextPatterns.InsertedException, "Inserts an exception's message", "C-10"),
        (TextPatterns.TypographicQuotes, "Value in typographic quotation marks", "C-11"),
        (TextPatterns.StraightQuotes, "Value in straight quotation marks", "C-11"),
        (TextPatterns.FormatClause, "Placeholder with a format clause", "C-12"),
        (TextPatterns.CaseChange, "Case change in a placeholder", "C-14"),
        (TextPatterns.HintRow, "Row of keys in the terminal", "C-15"),
        (TextPatterns.EnumValue, "Enum value written as a word", "C-16"),
        (TextPatterns.Long, "Longer than 200 characters", "C-01"),
    ];

    public static string Write(ProductScan scan, PartsFile parts, IReadOnlyList<FileReport> files)
    {
        var texts = files.SelectMany(f => f.Texts).Where(t => t.IsCounted).ToArray();
        var project = files.ToDictionary(f => f.Path, f => f.Project, StringComparer.Ordinal);
        var report = new StringBuilder("# Texts of the product\n\n");
        report.Append(CultureInfo.InvariantCulture, $"{files.Count} files were read. {files.Count(f => f.Texts.Any(t => t.IsCounted))} of them hold {texts.Length} texts for people that are in no catalog.\n");

        Table("By class", ["Class", "Units", "Words"], files.SelectMany(f => f.Texts).GroupBy(t => t.Class).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, Numbers(c.Count(), Words(c)))), last: 2);
        Table("By project", ["Project", "UI units", "UI words", "UI distinct", "Exception units", "Exception words", "Exception distinct"],
            Grouped(texts, t => project[t.File]).Select(p => (p.Key, (long[])[.. Of(p.Where(t => t.Role != Exception)), .. Of(p.Where(t => t.Role == Exception))])), last: 6);
        Table("By part of the conversion", ["Part", "Units", "Words", "Distinct"], Grouped(texts, t => string.Join(", ", parts.PartsOf(t.File).Select(p => p.Id))).Select(p => (p.Key, Of(p))), last: 3);
        Table("By role", ["Role", "Units", "Words", "Distinct"], Grouped(texts, t => t.Role ?? "(none is known)").Select(p => (p.Key, Of(p))), last: 3);

        var selected = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var code = scan.Code.Files.Where(f => selected.Contains(f.Path)).ToArray();
        var (patterns, rendered) = Read(scan, code);
        Table("By pattern", ["Pattern", "UI", "Exception", "Rule"], s_patterns.Select(p => (p.Name, Numbers(patterns.Count(f => !f.IsException && f.Patterns.HasFlag(p.Pattern)), patterns.Count(f => f.IsException && f.Patterns.HasFlag(p.Pattern))))),
            last: 2, end: name => s_patterns.First(p => p.Name == name).Rule, hasTotal: false);
        Table("Calls of `LocalizedText.Rendered`", ["Argument", "Calls"], [("The result of a member marked `[DisplayText]`", Numbers(rendered.Marked)), ("Anything else", Numbers(rendered.Other.Count))], last: 1);
        // A finished text keeps no English and cannot change its language. Where one is wrapped, somebody has to look.
        if (rendered.Other.Count > 0) report.Append('\n').AppendJoin('\n', rendered.Other.Order(StringComparer.Ordinal).Select(place => "- " + place)).Append('\n');
        return report.ToString();

        void Table(string title, string[] columns, IEnumerable<(string Name, long[] Numbers)> rows, int last, Func<string, string>? end = null, bool hasTotal = true)
        {
            var all = rows.ToList();
            report.Append(CultureInfo.InvariantCulture, $"\n## {title}\n\n| {string.Join(" | ", columns)} |\n|---|{string.Concat(columns.Skip(1).Select((_, i) => i < last ? "---:|" : "---|"))}\n");
            foreach (var (name, numbers) in all)
                report.Append(CultureInfo.InvariantCulture, $"| {name} | {string.Join(" | ", numbers.Select(Written))} |{(end is null ? "" : $" {end(name)} |")}\n");
            if (hasTotal && all.Count > 0)
                report.Append(CultureInfo.InvariantCulture, $"| **Total** | {string.Join(" | ", Enumerable.Range(0, last).Select(i => $"**{Written(all.Sum(r => r.Numbers[i]))}**"))} |\n");
        }
    }

    private static (IReadOnlyList<(bool IsException, TextPatterns Patterns)> Texts, (int Marked, IReadOnlyCollection<string> Other) Rendered) Read(ProductScan scan, IReadOnlyList<ProductFile> code)
    {
        var positions = new TechnicalPositions(scan.Lists);
        var producers = TextProducers.Of(scan.Code, positions);
        var found = new (bool, TextPatterns)[code.Count][];
        var other = new ConcurrentBag<string>();
        int marked = 0;
        Parallel.For(0, code.Count, i =>
        {
            var model = code[i].Compilation.GetSemanticModel(code[i].Tree);
            var finder = new PatternFinder(model, producers);
            found[i] = [.. CodeTexts.In(code[i], model, positions, new CodeMarkers(code[i], new Findings())).Where(t => t.IsCounted)
                .Select(t => (positions.RoleOf(t.Place) is var role && role == Exception, finder.Of(t, role)))];
            var texts = new DisplayText(model, new ValueSources(model));
            foreach (var call in code[i].Tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Rendered" } method && DisplayText.IsLocalized(method.ContainingType))
                {
                    // A LocalizedText that is wrapped lost its English for nothing: it is one already.
                    if (call.ArgumentList.Arguments is [{ Expression: var argument }] && texts.OriginOf(argument) == TextOrigin.Rendered) Interlocked.Increment(ref marked);
                    else other.Add($"{code[i].Path}:{call.GetLocation().GetLineSpan().StartLinePosition.Line + 1:D4} `{call.ArgumentList.ToString().ReplaceLineEndings(" ")}`");
                }
        });
        return ([.. found.SelectMany(f => f)], (marked, other));
    }

    private static IEnumerable<IGrouping<string, ProductText>> Grouped(IEnumerable<ProductText> texts, Func<ProductText, string> key) =>
        texts.GroupBy(key).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal);

    private static long[] Of(IEnumerable<ProductText> texts) => Numbers(texts.Count(), Words(texts), texts.Select(t => t.Text).Distinct(StringComparer.Ordinal).Count());

    private static int Words(IEnumerable<ProductText> texts) => texts.Sum(t => SourceRules.Words.Count(t.Text));

    private static long[] Numbers<T>(params T[] numbers) where T : INumber<T> => [.. numbers.Select(long.CreateChecked)];

    private static string Written(long number) => number.ToString("N0", CultureInfo.InvariantCulture);
}
