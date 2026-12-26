using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>A text as a whole: with the choices around it that a message can make, and with what takes it.</summary>
/// <param name="Node">The expression that the converted code takes the place of.</param>
/// <param name="Steps">The text; for a row that is written in several widths, the text for each, the widest first.</param>
internal sealed record TextRoot(ExpressionSyntax Node, IReadOnlyList<ExpressionSyntax> Steps, Place Place)
{
    /// <summary>The text is a row of keys: the variants of a call of <c>FitKeys</c>.</summary>
    public bool IsRow { get; init; }
}

/// <summary>Finds the texts of a file that the rewriter converts, each as one expression.</summary>
internal static class TextRoots
{
    public const string RowMethod = "FitKeys";

    /// <summary>The counted texts of a file, in its order. A choice that one message makes is one text.</summary>
    public static IReadOnlyList<TextRoot> In(ProductFile file, SemanticModel model, TechnicalPositions positions)
    {
        var roots = new List<TextRoot>();
        var known = new HashSet<ExpressionSyntax>();
        foreach (var text in CodeTexts.In(file, model, positions, new CodeMarkers(file, new Findings())).Where(t => t.IsCounted))
        {
            var root = RowOf(text.Shape.Node) is { } row ? row : RootOf(text.Shape.Node, model);
            if (!known.Add(root)) continue;
            bool isRow = RowOf(text.Shape.Node) == root;
            roots.Add(new TextRoot(root, isRow ? [.. ((InvocationExpressionSyntax)root).ArgumentList.Arguments.Skip(1).Select(a => a.Expression)] : [root], root == text.Shape.Node ? text.Place : Place.Of(root, model)) { IsRow = isRow });
        }
        // A text in the condition of another one's choice has its turn when that one is converted.
        return [.. roots.Where(r => !r.Node.Ancestors().Any(a => a is ExpressionSyntax outer && known.Contains(outer)))];
    }

    /// <summary>The nodes between a text and what takes it, from the inside.</summary>
    public static IEnumerable<SyntaxNode> Around(TextRoot root)
    {
        for (var at = root.Node.Parent; at is not null && at != root.Place.Node && at.Span.Length <= root.Place.Node.Span.Length; at = at.Parent) yield return at;
    }

    /// <summary>The call of <c>FitKeys</c> that has the text, or a choice between texts, as one of its variants.</summary>
    private static InvocationExpressionSyntax? RowOf(ExpressionSyntax text)
    {
        SyntaxNode at = text;
        while (at.Parent is ParenthesizedExpressionSyntax or SwitchExpressionArmSyntax or SwitchExpressionSyntax || at.Parent is ConditionalExpressionSyntax choice && choice.Condition != at) at = at.Parent;
        if (at.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument || list.Arguments.IndexOf(argument) == 0) return null;
        string? name = call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            IdentifierNameSyntax own => own.Identifier.ValueText,
            _ => null,
        };
        return name == RowMethod ? call : null;
    }

    /// <summary>Climbs over the choices that a message makes and over calls that only format.</summary>
    private static ExpressionSyntax RootOf(ExpressionSyntax text, SemanticModel model)
    {
        var root = text;
        while (true)
        {
            SyntaxNode outer = root;
            while (outer.Parent is ParenthesizedExpressionSyntax parentheses) outer = parentheses;
            switch (outer.Parent)
            {
                case ConditionalExpressionSyntax choice when choice.Condition != outer
                    && (PluralWording.TestOf(choice.Condition, model) is not null || TextOutcomes.SystemOf(choice.Condition) is not null) && AreTexts(choice, model):
                    root = choice;
                    continue;
                case SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax choice } arm when arm.Expression == outer
                    && TextOutcomes.MembersOf(choice, CodeValue.Of(choice.GoverningExpression, model)) is not null && AreTexts(choice, model):
                    root = choice;
                    continue;
                case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } } argument when model.GetSymbolInfo(call).Symbol is IMethodSymbol method && OnlyFormats(method, call, argument):
                    root = call;
                    continue;
                default:
                    if (SumAround(root, model) is not { } sum) return root;
                    root = sum;
                    continue;
            }
        }
    }

    /// <summary>The whole sum of strings that a text is chosen for: <c>head + (isLong ? " and more" : "")</c>.</summary>
    private static ExpressionSyntax? SumAround(ExpressionSyntax text, SemanticModel model)
    {
        SyntaxNode at = text;
        while (true)
            switch (at.Parent)
            {
                case ParenthesizedExpressionSyntax:
                case ConditionalExpressionSyntax condition when condition.Condition != at:
                case SwitchExpressionArmSyntax arm when arm.Expression == at:
                case SwitchExpressionSyntax choice when choice.GoverningExpression != at:
                    at = at.Parent;
                    continue;
                case BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) && model.GetTypeInfo(sum).Type?.SpecialType == SpecialType.System_String:
                    while (sum.Parent is BinaryExpressionSyntax outer && outer.IsKind(SyntaxKind.AddExpression)) sum = outer;
                    return sum;
                default:
                    return null;
            }
    }

    /// <summary>Whatever is chosen is a text with a word.</summary>
    private static bool AreTexts(ExpressionSyntax choice, SemanticModel model) => TextShape.Choices(choice).All(c => TextShape.Of(c, model) is { HasWords: true });

    private static bool OnlyFormats(IMethodSymbol method, InvocationExpressionSyntax call, ArgumentSyntax argument) => (method.ContainingType?.Name, method.Name) switch
    {
        ("FormattableString", "Invariant" or "CurrentCulture") => true,
        ("String", "Create") => call.ArgumentList.Arguments[^1] == argument,
        // The text with the places is the first of the literals.
        ("String", "Format") => call.ArgumentList.Arguments.First(a => TextShape.Bare(a.Expression).IsKind(SyntaxKind.StringLiteralExpression) || a == argument) == argument,
        ("LocalizedText", "Rendered") => true,
        _ => false,
    };
}
