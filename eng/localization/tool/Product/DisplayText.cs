using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>What makes a value a text for people.</summary>
internal enum TextOrigin
{
    None,

    /// <summary>A string that holds a text: from an accessor, a <c>Fmt</c> function, a member marked <c>[DisplayText]</c>.</summary>
    Rendered,

    /// <summary>A <c>LocalizedText</c>, which still knows its message.</summary>
    Localized,
}

/// <summary>Tells the values that are texts for people, as the rules of <c>CONVERSION_RULES.md</c> §9.2 see them.</summary>
/// <param name="producers">Further members whose value is a text, by full name; the report on code that reads texts gives them.</param>
internal sealed class DisplayText(SemanticModel model, ValueSources sources, IReadOnlySet<string>? producers = null)
{
    public const string Runtime = "FileCat.Core.Localization";

    private const string Mark = Runtime + ".DisplayTextAttribute";

    /// <summary>One of the expressions that the value may come from is a text for people.</summary>
    public bool Is(ExpressionSyntax value) => OriginOf(value) != TextOrigin.None;

    /// <summary>
    /// The value is, or is turned into, a string with a text for people. A <c>LocalizedText</c> that stays one is none.
    /// </summary>
    public bool IsString(ExpressionSyntax value) =>
        !IsLocalized(model.GetTypeInfo(value).ConvertedType) && Is(value);

    public TextOrigin OriginOf(ExpressionSyntax value)
    {
        var origin = TextOrigin.None;
        foreach (var source in sources.Of(value))
            switch (Direct(source))
            {
                case TextOrigin.Rendered: return TextOrigin.Rendered;
                case TextOrigin.Localized: origin = TextOrigin.Localized; break;
            }
        return origin;
    }

    /// <summary>What an expression itself gives, without following it.</summary>
    public TextOrigin Direct(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax or InterpolatedStringExpressionSyntax or AnonymousFunctionExpressionSyntax) return TextOrigin.None;
        var symbol = model.GetSymbolInfo(expression).Symbol;
        if (symbol is INamespaceOrTypeSymbol) return TextOrigin.None;
        var type = model.GetTypeInfo(expression).Type;
        if (IsLocalized(type)) return TextOrigin.Localized;
        // A mark on a list says it of each of its texts.
        if (expression is ElementAccessExpressionSyntax { Expression: var list } && type?.SpecialType == SpecialType.System_String)
            return model.GetSymbolInfo(list).Symbol is { } named && IsText(named) ? TextOrigin.Rendered : TextOrigin.None;
        if (symbol is null || !IsText(symbol)) return TextOrigin.None;
        // A message with width steps gives the list of them.
        return type is INamedTypeSymbol { TypeArguments: [var element] } && IsLocalized(element) ? TextOrigin.Localized : TextOrigin.Rendered;
    }

    /// <summary>
    /// A member of a generated accessor class. The class is <c>JobsMsg</c> for the area <c>Jobs</c>, in the namespace
    /// <c>FileCat.Core.Messages</c> for the component <c>FileCat.Core</c>.
    /// </summary>
    public static bool IsAccessor(ISymbol symbol) => IsMessagesType(symbol.ContainingType) && symbol.ContainingType.Name.EndsWith("Msg", StringComparison.Ordinal);

    /// <summary>A type in the <c>Messages</c> namespace of a component.</summary>
    public static bool IsMessagesType(ITypeSymbol? type) => type is { ContainingType: null, ContainingNamespace: { Name: "Messages", ContainingNamespace.IsGlobalNamespace: false } };

    public static bool IsLocalized(ITypeSymbol? type) => type is { Name: "LocalizedText" } && SymbolNames.Full(type) == Runtime + ".LocalizedText";

    public static bool IsMarked(ISymbol symbol) => SymbolNames.IsDeclared(symbol, Mark);

    private bool IsText(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { Name: "ToString" } method when IsLocalized(method.ContainingType) => true,
        IMethodSymbol { ContainingType.Name: "Fmt" } method => SymbolNames.Full(method.ContainingType) == Runtime + ".Fmt",
        _ when IsAccessor(symbol) => true,
        _ => IsMarked(symbol) || producers is not null && producers.Contains(SymbolNames.Full(symbol)),
    };
}
