using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// The literals of the test projects, which hold English texts of the product as statements of their own
/// (<c>CONVERSION_RULES.md</c> §8.5).
/// </summary>
internal sealed partial class TestLiterals
{
    private const string Folder = "tests";

    // A literal is found by its first words. Fewer words than these are no sign that a test is about a text.
    private const int LeastWords = 3;

    private readonly List<(string File, int Line, string Text)> _all;
    private readonly ILookup<string, int> _byText, _byWords;

    private TestLiterals(List<(string File, int Line, string Text)> all)
    {
        _all = all;
        _byText = all.Index().ToLookup(l => l.Item.Text, l => l.Index, StringComparer.Ordinal);
        _byWords = all.Index().SelectMany(l => Runs(l.Item.Text).Distinct(StringComparer.Ordinal).Select(r => (Run: r, l.Index))).ToLookup(r => r.Run, r => r.Index, StringComparer.Ordinal);
    }

    public static TestLiterals Read(Repository repository)
    {
        string[] files = [.. ProductCode.FilesBelow(repository, Folder).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !ProductCode.IsGenerated(f)).Order(StringComparer.Ordinal)];
        var found = new List<(string, int, string)>[files.Length];
        Parallel.For(0, files.Length, i =>
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(repository.Full(files[i])));
            found[i] = [.. tree.GetRoot().DescendantTokens().Where(t => t.RawKind is (int)SyntaxKind.StringLiteralToken or (int)SyntaxKind.InterpolatedStringTextToken
                    or (int)SyntaxKind.SingleLineRawStringLiteralToken or (int)SyntaxKind.MultiLineRawStringLiteralToken)
                .Where(t => TextShape.HasWord(t.ValueText)).Select(t => (files[i], tree.GetLineSpan(t.Span).StartLinePosition.Line + 1, t.ValueText))];
        });
        return new TestLiterals([.. found.SelectMany(f => f)]);
    }

    /// <summary>The literals that are the text, that hold it, or that are a part of it with three words or more.</summary>
    public IEnumerable<(string File, int Line)> Holding(string text)
    {
        var places = new SortedSet<int>(_byText[text]);
        string[] parts = [.. FormatItem().Split(text).Where(p => p.Length > 0)];
        foreach (string part in parts)
            foreach (string run in Runs(part))
                foreach (int at in _byWords[run])
                    if (!places.Contains(at) && (part.Contains(_all[at].Text, StringComparison.Ordinal) || parts.Length == 1 && _all[at].Text.Contains(text, StringComparison.Ordinal)))
                        places.Add(at);
        return places.Select(p => (_all[p].File, _all[p].Line));
    }

    /// <summary>Every three words that follow each other.</summary>
    private static IEnumerable<string> Runs(string text)
    {
        var words = Word().Matches(text).Select(m => m.Value).ToArray();
        for (int i = 0; i + LeastWords <= words.Length; i++) yield return string.Join(' ', words[i..(i + LeastWords)]);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex FormatItem();
}
