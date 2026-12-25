using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>A text in the code, with what takes it.</summary>
/// <param name="Class">What keeps the text from being counted, a technical position or a marker; <see cref="ProductText.Counted"/> for a text that is counted.</param>
internal sealed record CodeText(TextShape Shape, Place Place, string Class)
{
    public bool IsCounted => Class == ProductText.Counted;
}

/// <summary>Finds the texts of a file (<c>CONVERSION_RULES.md</c> §9.1).</summary>
internal static class CodeTexts
{
    /// <summary>
    /// The texts in the order of the file. The outermost one counts for all the texts inside it. Inside one that is technical
    /// each stands for itself, but for a log message, whose parts are all written to the log.
    /// </summary>
    public static IReadOnlyList<CodeText> In(ProductFile file, SemanticModel model, TechnicalPositions positions, CodeMarkers markers)
    {
        var texts = new List<CodeText>();
        Collect(file.Tree.GetRoot(), isInLog: false);
        return texts;

        void Collect(SyntaxNode node, bool isInLog)
        {
            if (node is ExpressionSyntax expression && TextShape.Of(expression, model) is { } text)
            {
                var place = Place.Of(expression, model);
                string? technical = positions.Of(text, place, file.Path, model) ?? (isInLog ? "P-02" : null) ?? ByMarker(markers.Of(node));
                isInLog |= technical == "P-02";
                texts.Add(new CodeText(text, place, technical ?? ProductText.Counted));
                if (technical is null) return;
            }
            foreach (var child in node.ChildNodes()) Collect(child, isInLog);
        }
    }

    private static string? ByMarker(Marker? marker) => marker is null ? null : marker.Kind == Marker.StoredForm ? "P-17" : marker.Kind;
}
