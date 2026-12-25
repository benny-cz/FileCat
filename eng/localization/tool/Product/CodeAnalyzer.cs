using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Reads the C# files of the product by the rules of <c>CONVERSION_RULES.md</c> §9.</summary>
internal sealed class CodeAnalyzer(PositionsFile lists, AccessorMessages messages)
{
    private readonly TechnicalPositions _positions = new(lists);

    /// <summary>Analyzes every file, in the order given.</summary>
    public IReadOnlyList<FileReport> Run(IReadOnlyList<ProductFile> files)
    {
        var reports = new FileReport[files.Count];
        Parallel.For(0, files.Count, i => reports[i] = Run(files[i]));
        return reports;
    }

    private FileReport Run(ProductFile file)
    {
        var report = new FileReport(file.Path, file.Project);
        var model = file.Compilation.GetSemanticModel(file.Tree);
        var markers = new CodeMarkers(file, report.Findings);
        report.Markers = markers.All;
        report.ExemptingAttributes = file.Tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>().Count(a => IsExempting(a, model));
        foreach (var text in CodeTexts.In(file, model, _positions, markers)) Add(report, text.Shape, text.Place, text.Class);
        new CodeRules(file, model, _positions, lists, messages, markers, report).Check();
        return report;
    }

    private void Add(FileReport report, TextShape text, Place place, string which)
    {
        var at = text.Node.SyntaxTree.GetLineSpan(text.Node.Span).StartLinePosition;
        string words = text.Text;
        report.Texts.Add(new ProductText(report.Path, at.Line + 1, at.Character + 1, which, FormName(text.Form), SinkName(place), words, TextShape.IsProse(words), _positions.RoleOf(place)));
        if (which == ProductText.Counted)
            report.Findings.Add(new Finding(report.Path, at.Line + 1, at.Character + 1, FindingLevel.Error, which, $"the text {Findings.Quote(Shortened(words))} is in no catalog"));
    }

    private static string FormName(TextForm form) => form switch
    {
        TextForm.Literal => "literal",
        TextForm.Interpolated => "interpolated",
        TextForm.Concatenation => "concatenation",
        _ => "builder",
    };

    /// <summary>What takes a text, as the reports name it: by the pattern of <c>positions.json</c> that would name it, or in words.</summary>
    private static string SinkName(Place place) => place.Kind switch
    {
        PlaceKind.Compared => "a comparison",
        PlaceKind.Key => "a key",
        PlaceKind.Read => $"read by {place.Member?.Name}".TrimEnd(),
        PlaceKind.AttributeArgument => "an attribute",
        _ when place.Names is var (member, parameter) => parameter is null ? member : $"{member}#{parameter}",
        PlaceKind.Assigned or PlaceKind.Initial => "a local variable",
        PlaceKind.Returned => "a function without a name",
        _ => "",
    };

    private static string Shortened(string text) => text.Length <= 100 ? text : text[..99] + "…";

    private static bool IsExempting(AttributeSyntax attribute, SemanticModel model) =>
        attribute.Name.ToString().Split('.')[^1] is "Technical" or "TechnicalAttribute" or "Tokens" or "TokensAttribute" or "FormatIdentifiers" or "FormatIdentifiersAttribute"
        && model.GetTypeInfo(attribute).Type is { } type && SymbolNames.Full(type) is TechnicalPositions.Technical or TechnicalPositions.Tokens or TechnicalPositions.FormatIdentifiers;
}
