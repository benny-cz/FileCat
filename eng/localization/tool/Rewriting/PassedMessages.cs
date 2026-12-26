using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>An exception that is made with nothing but the message of another one (<c>CONVERSION_RULES.md</c> §3.10, item 7).</summary>
/// <param name="From">The exception whose message it takes.</param>
internal sealed record PassedMessage(BaseObjectCreationExpressionSyntax Creation, IMethodSymbol Constructor, ArgumentSyntax Message, ExpressionSyntax From)
{
    /// <summary>Those of a file that no marker covers, in its order.</summary>
    public static IEnumerable<PassedMessage> In(ProductFile file, SemanticModel model)
    {
        var markers = new CodeMarkers(file, new Findings());
        foreach (var creation in file.Tree.GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            if (creation.ArgumentList?.Arguments.FirstOrDefault(a => FromOf(a, model) is not null) is { } message
                && model.GetSymbolInfo(creation).Symbol is IMethodSymbol constructor && SymbolNames.IsException(constructor.ContainingType) && markers.Of(creation) is null)
                yield return new PassedMessage(creation, constructor, message, FromOf(message, model)!);
    }

    private static ExpressionSyntax? FromOf(ArgumentSyntax argument, SemanticModel model) =>
        TextShape.Bare(argument.Expression) is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Message", Expression: var exception }
            && SymbolNames.IsException(model.GetTypeInfo(exception).Type) ? exception : null;
}
