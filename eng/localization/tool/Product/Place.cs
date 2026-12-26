using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

internal enum PlaceKind
{
    /// <summary>What takes the value has no name: a loop, a deconstruction, a statement.</summary>
    Other,
    AttributeArgument,
    Argument,

    /// <summary>The key of an indexer or of an entry in a collection initializer.</summary>
    Key,

    /// <summary>An operand of <c>==</c> or <c>!=</c>, a pattern, a <c>case</c> label, what a <c>switch</c> looks at.</summary>
    Compared,

    /// <summary>What a member is called on: <c>"text".Length</c>.</summary>
    Read,
    Assigned,

    /// <summary>The value that a field, a property, a local variable or a parameter starts with.</summary>
    Initial,

    /// <summary>What a member returns. For an anonymous function <see cref="Place.Member"/> is null.</summary>
    Returned,
}

/// <summary>What takes the value of an expression, inside the member that the expression stands in.</summary>
/// <param name="Node">The argument, the assignment, the comparison: the syntax that takes the value.</param>
/// <param name="Member">The method called, the property or variable assigned, the member that returns the value.</param>
/// <param name="Parameter">The parameter that an argument is for.</param>
internal sealed record Place(PlaceKind Kind, SyntaxNode Node, ISymbol? Member = null, IParameterSymbol? Parameter = null)
{
    // No parameter has the name of a keyword.
    private const string Return = "return";

    /// <summary>
    /// The names by which <c>positions.json</c> and the reports know what takes a text. The value that a member returns has
    /// <c>return</c> in place of a parameter. A variable and an anonymous function have no names there.
    /// </summary>
    public (string Member, string? Parameter)? Names => Member switch
    {
        null or ILocalSymbol => null,
        IParameterSymbol parameter => (SymbolNames.Full(parameter.ContainingSymbol), parameter.Name),
        _ when Kind == PlaceKind.Returned => (SymbolNames.Full(Member), Return),
        _ => (SymbolNames.Full(Member), Parameter?.Name),
    };

    /// <summary>
    /// Climbs from an expression to what takes its value. On the way it passes everything that hands the value on: a condition
    /// whose arm it is, a collection that it is an element of, <c>string.Format</c>, <c>Trim</c>.
    /// </summary>
    public static Place Of(ExpressionSyntax value, SemanticModel model)
    {
        SyntaxNode at = value;
        while (at.Parent is { } parent)
        {
            switch (parent)
            {
                case ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax or AwaitExpressionSyntax or PostfixUnaryExpressionSyntax:
                case RefExpressionSyntax:
                case ConditionalExpressionSyntax condition when condition.Condition != at:
                case SwitchExpressionArmSyntax arm when arm.Expression == at:
                case SwitchExpressionSyntax choice when choice.GoverningExpression != at:
                case BinaryExpressionSyntax either when either.IsKind(SyntaxKind.CoalesceExpression) || either.IsKind(SyntaxKind.AddExpression) || either.IsKind(SyntaxKind.AsExpression):
                case InterpolationSyntax or InterpolatedStringExpressionSyntax:
                case ExpressionElementSyntax or SpreadElementSyntax or CollectionExpressionSyntax:
                case ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or StackAllocArrayCreationExpressionSyntax:
                case ArgumentSyntax { Parent: TupleExpressionSyntax } or TupleExpressionSyntax:
                    at = parent;
                    continue;
                case InitializerExpressionSyntax list:
                    if (IsKeyOfPair(list, at, model)) return new Place(PlaceKind.Key, list);
                    at = parent;
                    continue;
                case BaseObjectCreationExpressionSyntax creation when creation.Initializer == at:
                    at = parent;
                    continue;
                case ArgumentSyntax argument:
                    if (argument.Parent is BracketedArgumentListSyntax { Parent: { } indexed }) return new Place(PlaceKind.Key, argument, model.GetSymbolInfo(indexed).Symbol);
                    if (argument.Parent is not ArgumentListSyntax { Parent: { } call } list1 || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
                        return new Place(PlaceKind.Other, argument);
                    var parameter = ParameterOf(method, list1, argument);
                    if (!PassesOn(method, parameter)) return new Place(PlaceKind.Argument, argument, method, parameter);
                    at = call;
                    continue;
                case MemberAccessExpressionSyntax member when member.Expression == at:
                    var read = model.GetSymbolInfo(member).Symbol;
                    if (member.Parent is not InvocationExpressionSyntax reading || !IsHandedOnBy(read)) return new Place(PlaceKind.Read, member, read);
                    at = reading;
                    continue;
                case ConditionalAccessExpressionSyntax or ElementAccessExpressionSyntax:
                    return new Place(PlaceKind.Read, parent);
                case AttributeArgumentSyntax:
                    return new Place(PlaceKind.AttributeArgument, parent);
                case AssignmentExpressionSyntax assignment when assignment.Right == at:
                    return new Place(PlaceKind.Assigned, assignment, model.GetSymbolInfo(assignment.Left).Symbol);
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax or PropertyDeclarationSyntax or ParameterSyntax } initial:
                    return new Place(PlaceKind.Initial, initial, model.GetDeclaredSymbol(initial.Parent!));
                case BinaryExpressionSyntax comparison when comparison.IsKind(SyntaxKind.EqualsExpression) || comparison.IsKind(SyntaxKind.NotEqualsExpression):
                case PatternSyntax or CaseSwitchLabelSyntax or IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax:
                    return new Place(PlaceKind.Compared, parent);
                case ArrowExpressionClauseSyntax or ReturnStatementSyntax or YieldStatementSyntax or AnonymousFunctionExpressionSyntax or SelectClauseSyntax:
                    return new Place(PlaceKind.Returned, parent, ReturningMember(at, model));
                default:
                    return new Place(PlaceKind.Other, parent);
            }
        }
        return new Place(PlaceKind.Other, at);
    }

    /// <summary>The parameter that an argument is for; the last one of a method with <c>params</c> takes several.</summary>
    public static IParameterSymbol? ParameterOf(IMethodSymbol method, ArgumentListSyntax list, ArgumentSyntax argument)
    {
        if (argument.NameColon is { } name) return method.Parameters.FirstOrDefault(p => p.Name == name.Name.Identifier.ValueText);
        int index = list.Arguments.IndexOf(argument);
        return index < method.Parameters.Length ? method.Parameters[index] : method.Parameters.LastOrDefault() is { IsParams: true } last ? last : null;
    }

    /// <summary>The member that a value is returned from: for an accessor its property, for an anonymous function none.</summary>
    private static ISymbol? ReturningMember(SyntaxNode at, SemanticModel model)
    {
        foreach (var around in at.Ancestors())
            switch (around)
            {
                case AnonymousFunctionExpressionSyntax or QueryExpressionSyntax:
                    return null;
                case LocalFunctionStatementSyntax or MemberDeclarationSyntax:
                    return model.GetDeclaredSymbol(around);
                case AccessorDeclarationSyntax { Parent.Parent: { } property }:
                    return model.GetDeclaredSymbol(property);
            }
        return null;
    }

    /// <summary>The first of the two values in <c>{ key, value }</c>, when the collection's <c>Add</c> calls it a key.</summary>
    private static bool IsKeyOfPair(InitializerExpressionSyntax pair, SyntaxNode at, SemanticModel model) =>
        pair.IsKind(SyntaxKind.ComplexElementInitializerExpression) && pair.Expressions.Count > 1 && pair.Expressions[0] == at
        && model.GetCollectionInitializerSymbolInfo(pair).Symbol is IMethodSymbol { Parameters: [{ Name: "key" }, ..] };

    /// <summary>The result of the call is, or holds, what it was given for the parameter.</summary>
    private static bool PassesOn(IMethodSymbol method, IParameterSymbol? parameter) => (method.ContainingType?.Name, method.Name) switch
    {
        ("String", "Format" or "Create" or "Join" or "Concat" or "Insert") => true,
        ("String", "Replace") => parameter?.Name is "newValue",
        ("FormattableString", "Invariant" or "CurrentCulture") => true,
        ("Task" or "ValueTask", "FromResult") => true,
        ("Enumerable", "Concat" or "Append" or "Prepend" or "Repeat" or "Union") => true,
        _ => false,
    };

    /// <summary>The result of the call is, or holds, what the method is called on.</summary>
    private static bool IsHandedOnBy(ISymbol? method) => (method?.ContainingType?.Name, method?.Name) switch
    {
        ("String", "Trim" or "TrimStart" or "TrimEnd" or "ToString" or "Normalize" or "ReplaceLineEndings" or "Replace" or "Insert" or "PadLeft" or "PadRight"
            or "ToUpper" or "ToLower" or "ToUpperInvariant" or "ToLowerInvariant") => true,
        ("StringBuilder", "ToString") => true,
        ("Enumerable" or "ImmutableArray", "Where" or "Concat" or "OfType" or "Cast" or "Append" or "Prepend" or "Union" or "ToArray" or "ToList" or "ToHashSet" or "ToImmutableArray"
            or "AsEnumerable" or "Distinct" or "Reverse" or "Take" or "Skip" or "Order" or "OrderBy" or "First" or "FirstOrDefault" or "Last" or "Single" or "ElementAt") => true,
        _ => false,
    };
}
