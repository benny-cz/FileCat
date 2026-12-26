using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// An expression of the product where it is evaluated. In a helper that words a count, the helper's parameters stand for what
/// the caller gives them.
/// </summary>
internal sealed class CodeValue
{
    private readonly ExpressionSyntax _whole;
    private readonly IReadOnlyDictionary<ISymbol, CodeValue>? _arguments;
    private readonly ITypeSymbol? _present;

    private CodeValue(ExpressionSyntax whole, SemanticModel model, IReadOnlyDictionary<ISymbol, CodeValue>? arguments, ITypeSymbol? present = null) =>
        (_whole, Node, Model, _arguments, _present) = (whole, TextShape.Bare(whole), model, arguments, present);

    /// <summary>The expression without parentheses and casts around it.</summary>
    public ExpressionSyntax Node { get; }

    public SemanticModel Model { get; }

    /// <summary>The type of the expression itself: a cast around it counts, a conversion does not.</summary>
    public ITypeSymbol? Type => _present ?? Model.GetTypeInfo(_whole).Type;

    public ISymbol? Symbol => Model.GetSymbolInfo(Node).Symbol;

    /// <summary>The expression; for a parameter of a helper, the caller's argument.</summary>
    public static CodeValue Of(ExpressionSyntax expression, SemanticModel model, IReadOnlyDictionary<ISymbol, CodeValue>? arguments = null) =>
        arguments is not null && TextShape.Bare(expression) is IdentifierNameSyntax name && model.GetSymbolInfo(name).Symbol is { } symbol && arguments.TryGetValue(symbol, out var given)
            ? given : new CodeValue(expression, model, arguments);

    /// <summary>What this value holds when it is not missing; its type is <paramref name="type"/> then.</summary>
    public CodeValue Present(ITypeSymbol type) => new(_whole, Model, _arguments, type);

    /// <summary>A part of this expression.</summary>
    public CodeValue Inner(ExpressionSyntax part) => Of(part, Model, _arguments);

    /// <summary>The result of a helper, with this call's arguments for its parameters. Null when an argument is missing or the call has others.</summary>
    public CodeValue? ResultOf(InvocationExpressionSyntax call, IMethodSymbol method, ExpressionSyntax result)
    {
        var given = new Dictionary<ISymbol, CodeValue>(SymbolEqualityComparer.Default);
        var model = Model.Compilation.GetSemanticModel(result.SyntaxTree);
        foreach (var argument in call.ArgumentList.Arguments)
        {
            if (Place.ParameterOf(method, call.ArgumentList, argument) is not { } parameter || parameter.IsParams) return null;
            given[parameter.OriginalDefinition] = Inner(argument.Expression);
        }
        foreach (var parameter in method.Parameters)
            if (!given.ContainsKey(parameter.OriginalDefinition))
            {
                if (parameter.DeclaringSyntaxReferences is not [var place] || place.GetSyntax() is not ParameterSyntax { Default.Value: { } value }) return null;
                given[parameter.OriginalDefinition] = new CodeValue(value, model, null);
            }
        return Of(result, model, given);
    }

    /// <summary>The expression as code of the caller.</summary>
    public string Code => _present is null ? Written : ReceiverOf(Written, _whole) + ".GetValueOrDefault()";

    /// <summary>The code of a string for a parameter that takes no null. Nothing stands for a missing one, as in an interpolated string.</summary>
    public string TextCode => MayBeMissing ? $"{Receiver} ?? \"\"" : Code;

    /// <summary>The code that writes the value of another type as a string.</summary>
    /// <param name="arguments">Those of its <c>ToString</c>.</param>
    public string ToStringCode(string arguments = "") => MayBeMissing ? $"{Receiver}?.ToString({arguments}) ?? \"\"" : $"{Receiver}.ToString({arguments})";

    private bool MayBeMissing => _present is null && Type is { IsReferenceType: true } && Model.GetTypeInfo(_whole).Nullability.FlowState == NullableFlowState.MaybeNull;

    /// <summary>The expression as something that a member can be called on.</summary>
    public string Receiver => _present is null ? ReceiverOf(Written, _whole) : Code;

    private string Written
    {
        get
        {
            if (_arguments is null) return _whole.ToString();
            var parameters = _whole.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(n => Model.GetSymbolInfo(n).Symbol is { } s && _arguments.ContainsKey(s));
            return _whole.ReplaceNodes(parameters, (name, _) =>
            {
                string code = _arguments[Model.GetSymbolInfo(name).Symbol!].Code;
                return SyntaxFactory.ParseExpression(IsSimple(code) ? code : $"({code})").WithTriviaFrom(name);
            }).ToString();
        }
    }

    /// <summary>The bare expression as code of the caller, without the casts around it.</summary>
    public string BareCode => _arguments is null ? Node.ToString() : new CodeValue(Node, Model, _arguments).Code;

    private static string ReceiverOf(string code, ExpressionSyntax whole) =>
        whole is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax or LiteralExpressionSyntax or ParenthesizedExpressionSyntax && whole.ToString() == code
            ? code : $"({code})";

    private static bool IsSimple(string code) => code.All(c => char.IsLetterOrDigit(c) || c is '_' or '.');
}
