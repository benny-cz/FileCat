using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>The rows of the reports that read the code once more. The first row of each names its columns.</summary>
internal static class CodeReports
{
    /// <summary>
    /// The code that compares, searches, cuts, joins or otherwise reads a text for people: the value of a member that gives
    /// one, or a literal that reads like one. A statement with a marker is left out.
    /// </summary>
    public static IEnumerable<string[]> TextFlow(ProductScan scan, IReadOnlyList<FileReport> files)
    {
        var positions = new TechnicalPositions(scan.Lists);
        var producers = TextProducers.Of(scan.Code, positions);
        return Rows(["file", "line", "operation", "member", "expression"], scan, files, (file, model) =>
        {
            var sources = new ValueSources(model);
            var texts = new DisplayText(model, sources, producers);
            var uses = new TextUses(model, sources, texts);
            var markers = new CodeMarkers(file, new Findings());
            var found = new SortedDictionary<(int Start, int Length), string[]>();
            foreach (var node in file.Tree.GetRoot().DescendantNodes())
                if (uses.Of(node) is { } use && markers.Of(node) is null) Add(use.Node, use.Operation, MemberRead(use.Text));
            foreach (var text in CodeTexts.In(file, model, positions, markers))
                if (text.Class == "P-04" && TextShape.IsProse(text.Shape.Text) && text.Place.Kind != PlaceKind.Key)
                    Add(Whole(text.Place.Node), OperationOf(text.Place), "");
            return found.Values;

            void Add(SyntaxNode node, TextOperation operation, string member) =>
                found.TryAdd((node.SpanStart, node.Span.Length), [file.Path, LineOf(node), operation.ToString().ToLowerInvariant(), member, OnOneLine(node)]);

            string MemberRead(ExpressionSyntax text) =>
                sources.Of(text).Where(s => texts.Direct(s) != TextOrigin.None).Select(s => model.GetSymbolInfo(s).Symbol).OfType<ISymbol>().Select(SymbolNames.Full).FirstOrDefault() ?? "";
        });
    }

    /// <summary>The nouns that code counts, each with the helper or the ternary that chooses its number.</summary>
    public static IEnumerable<string[]> PluralNouns(ProductScan scan, IReadOnlyList<FileReport> files) => Rows(["file", "line", "helper", "nouns"], scan, files, (file, model) =>
        file.Tree.GetRoot().DescendantNodes().Select(node => node switch
        {
            InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method && PluralWording.IsHelper(method, file.Compilation) =>
                Row(call, SymbolNames.Full(method), call.ArgumentList.Arguments.Select(a => a.Expression)),
            ConditionalExpressionSyntax condition when PluralWording.TestOf(condition.Condition, model) is not null => Row(condition, "ternary", [condition.WhenTrue, condition.WhenFalse]),
            _ => null,
        }).OfType<string[]>().Select(r => (string[])[file.Path, .. r]));

    /// <summary>What may name a key in the texts that are counted, with what the rule for key tokens makes of it.</summary>
    public static IEnumerable<string[]> Keys(ProductScan scan, IReadOnlyList<FileReport> files)
    {
        var positions = new TechnicalPositions(scan.Lists);
        return Rows(["file", "line", "token", "decision"], scan, files, (file, model) =>
            CodeTexts.In(file, model, positions, new CodeMarkers(file, new Findings())).Where(t => t.IsCounted)
                .SelectMany(t => KeyTokens.Find(t.Shape.Text, positions.RoleOf(t.Place) == "hint").Select(k => (string[])[file.Path, LineOf(t.Shape.Node), k.Text, k.Decision.ToString().ToLowerInvariant()])));
    }

    /// <summary>The places in the tests that hold a text of the product.</summary>
    public static IEnumerable<string[]> Tests(Repository repository, IReadOnlyList<FileReport> files)
    {
        var tests = TestLiterals.Read(repository);
        return
        [
            ["text", "file", "line"],
            .. files.SelectMany(f => f.Texts).Where(t => t.IsCounted).Select(t => t.Text).Distinct(StringComparer.Ordinal)
                .SelectMany(text => tests.Holding(text).Select(t => (string[])[text, t.File, Reports.Number(t.Line)])),
        ];
    }

    private static IEnumerable<string[]> Rows(string[] header, ProductScan scan, IReadOnlyList<FileReport> files, Func<ProductFile, SemanticModel, IEnumerable<string[]>> read)
    {
        var selected = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var code = scan.Code.Files.Where(f => selected.Contains(f.Path)).ToArray();
        var rows = new string[code.Length][][];
        Parallel.For(0, code.Length, i => rows[i] = [.. read(code[i], code[i].Compilation.GetSemanticModel(code[i].Tree))]);
        return rows.SelectMany(r => r).Prepend(header);
    }

    /// <summary>The row of a count's words; null when none of them is written out.</summary>
    private static string[]? Row(SyntaxNode node, string helper, IEnumerable<ExpressionSyntax> words)
    {
        string[] nouns = [.. words.Select(w => TextShape.Bare(w)).Select(w => w switch
        {
            LiteralExpressionSyntax { Token.Value: string noun } => noun,
            InterpolatedStringExpressionSyntax text => text.Contents.ToString(),
            _ => null,
        }).OfType<string>()];
        return nouns.Any(TextShape.HasLetter) ? [LineOf(node), helper, string.Join(" | ", nouns)] : null;
    }

    private static TextOperation OperationOf(Place place) => place.Member?.Name switch
    {
        "Contains" or "ContainsAny" or "StartsWith" or "EndsWith" or "IndexOf" or "IndexOfAny" or "LastIndexOf" or "LastIndexOfAny" => TextOperation.Search,
        "Replace" or "Split" or "SplitAny" or "Trim" or "TrimStart" or "TrimEnd" or "Remove" => TextOperation.Cut,
        _ => TextOperation.Compare,
    };

    /// <summary>The whole comparison or call that a part of one belongs to.</summary>
    private static SyntaxNode Whole(SyntaxNode node) => node.FirstAncestorOrSelf<SyntaxNode>(n =>
        n is BinaryExpressionSyntax or IsPatternExpressionSyntax or InvocationExpressionSyntax or SwitchExpressionSyntax or SwitchLabelSyntax or SwitchExpressionArmSyntax) ?? node;

    private static string LineOf(SyntaxNode node) => Reports.Number(node.SyntaxTree.GetLineSpan(node.Span).StartLinePosition.Line + 1);

    private static string OnOneLine(SyntaxNode node)
    {
        const int longest = 200;
        string code = string.Join(' ', node.ToString().Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return code.Length <= longest ? code : code[..(longest - 1)] + "…";
    }
}
