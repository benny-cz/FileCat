using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// Where a value comes from, as far as one member shows it (<c>CONVERSION_RULES.md</c> §9.2, "How far a value is followed"):
/// through local variables, conditions, <c>??</c>, <c>switch</c> expressions and <c>await</c>. A field, a property, a parameter
/// and the result of a call are where it ends.
/// </summary>
internal sealed class ValueSources(SemanticModel model)
{
    // By member: what its code gives to its local variables, by their names.
    private readonly Dictionary<SyntaxNode, ILookup<string, (SyntaxNode Variable, ExpressionSyntax Value)>> _given = [];

    /// <summary>The expressions that the value may come from, without parentheses and casts. Often it is only one: itself.</summary>
    /// <param name="seen">
    /// The variables that a walk has followed already. A walk that asks again for what it has found, as the one through the
    /// parts of a text does, hands the same set on: a variable may be made from itself.
    /// </param>
    public IEnumerable<ExpressionSyntax> Of(ExpressionSyntax value, HashSet<ISymbol>? seen = null)
    {
        seen ??= NoVariables();
        var open = new Stack<ExpressionSyntax>();
        open.Push(value);
        while (open.TryPop(out var next))
            foreach (var choice in TextShape.Choices(next))
                if (choice is AwaitExpressionSyntax awaited) open.Push(awaited.Expression);
                else if (choice is IdentifierNameSyntax name && model.GetSymbolInfo(name).Symbol is ILocalSymbol local)
                {
                    if (!seen.Add(local)) continue;
                    foreach (var given in GivenTo(local, name)) open.Push(given);
                }
                else yield return choice;
    }

    /// <summary>
    /// What a text is made of: the sources of the value, and in place of a text that joins others the sources of what it joins.
    /// </summary>
    public IEnumerable<ExpressionSyntax> PartsOf(ExpressionSyntax value, HashSet<ISymbol>? seen = null)
    {
        seen ??= NoVariables();
        foreach (var source in Of(value, seen))
            if (TextShape.PiecesIn(source, model) is { } pieces)
                foreach (var part in pieces.Where(p => p.Literal is null).SelectMany(p => PartsOf(p.Node, seen))) yield return part;
            else yield return source;
    }

    /// <summary>The elements of a sequence, as far as the code spells them out: of a list, or what a <c>Select</c> makes.</summary>
    public IEnumerable<ExpressionSyntax> ElementsOf(ExpressionSyntax sequence, HashSet<ISymbol>? seen = null)
    {
        seen ??= NoVariables();
        foreach (var source in Of(sequence, seen))
            switch (source)
            {
                case CollectionExpressionSyntax list:
                    foreach (var element in list.Elements)
                        if (element is ExpressionElementSyntax one) yield return one.Expression;
                        else if (element is SpreadElementSyntax several)
                            foreach (var inner in ElementsOf(several.Expression, seen)) yield return inner;
                    break;
                case ArrayCreationExpressionSyntax { Initializer: { } list }:
                    foreach (var element in list.Expressions) yield return element;
                    break;
                case ImplicitArrayCreationExpressionSyntax { Initializer: { } list }:
                    foreach (var element in list.Expressions) yield return element;
                    break;
                case BaseObjectCreationExpressionSyntax { Initializer: { RawKind: (int)SyntaxKind.CollectionInitializerExpression } list }:
                    foreach (var element in list.Expressions) yield return element;
                    break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call when IsOfSequence(call):
                    if (member.Name.Identifier.ValueText is "Select" or "SelectMany")
                    {
                        foreach (var made in call.ArgumentList.Arguments.SelectMany(a => ResultsOf(a.Expression)))
                            if (member.Name.Identifier.ValueText == "Select") yield return made;
                            else foreach (var inner in ElementsOf(made, seen)) yield return inner;
                        break;
                    }
                    foreach (var element in ElementsOf(member.Expression, seen)) yield return element;
                    if (member.Name.Identifier.ValueText is "Append" or "Prepend")
                        foreach (var added in call.ArgumentList.Arguments) yield return added.Expression;
                    if (member.Name.Identifier.ValueText is "Concat" or "Union")
                        foreach (var added in call.ArgumentList.Arguments.SelectMany(a => ElementsOf(a.Expression, seen))) yield return added;
                    break;
            }
    }

    public static HashSet<ISymbol> NoVariables() => new(SymbolEqualityComparer.Default);

    /// <summary>What an anonymous function returns.</summary>
    public static IEnumerable<ExpressionSyntax> ResultsOf(ExpressionSyntax function) => function is not LambdaExpressionSyntax lambda ? []
        : lambda.ExpressionBody is { } result ? [result]
        : lambda.Block!.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<ReturnStatementSyntax>().Select(r => r.Expression).OfType<ExpressionSyntax>();

    private bool IsOfSequence(InvocationExpressionSyntax call) =>
        model.GetSymbolInfo(call).Symbol is IMethodSymbol { ContainingType.Name: "Enumerable" or "ImmutableArray" };

    private IEnumerable<ExpressionSyntax> GivenTo(ILocalSymbol local, SyntaxNode use)
    {
        SyntaxNode member = use.FirstAncestorOrSelf<MemberDeclarationSyntax>(m => m is not GlobalStatementSyntax) ?? use.SyntaxTree.GetRoot();
        if (!_given.TryGetValue(member, out var given))
            _given[member] = given = member.DescendantNodes().SelectMany(Given).ToLookup(g => g.Name, g => (g.Variable, g.Value));
        foreach (var (variable, value) in given[local.Name])
            if (SymbolEqualityComparer.Default.Equals(variable is IdentifierNameSyntax ? model.GetSymbolInfo(variable).Symbol : model.GetDeclaredSymbol(variable), local)) yield return value;
    }

    /// <summary>The variables that a node gives a value to, by name, with the syntax that names the variable.</summary>
    private static IEnumerable<(string Name, SyntaxNode Variable, ExpressionSyntax Value)> Given(SyntaxNode node)
    {
        switch (node)
        {
            case VariableDeclaratorSyntax { Initializer.Value: { } value } variable:
                return [(variable.Identifier.ValueText, variable, value)];
            case AssignmentExpressionSyntax { Left: IdentifierNameSyntax name } assignment:
                return [(name.Identifier.ValueText, name, assignment.Right)];
            case AssignmentExpressionSyntax { Left: DeclarationExpressionSyntax { Designation: ParenthesizedVariableDesignationSyntax names }, Right: TupleExpressionSyntax values }:
                return names.Variables.Zip(values.Arguments).Where(p => p.First is SingleVariableDesignationSyntax)
                    .Select(p => (((SingleVariableDesignationSyntax)p.First).Identifier.ValueText, (SyntaxNode)p.First, p.Second.Expression));
            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax names, Right: TupleExpressionSyntax values }:
                return names.Arguments.Zip(values.Arguments).SelectMany(p => p.First.Expression switch
                {
                    IdentifierNameSyntax name => [(name.Identifier.ValueText, (SyntaxNode)name, p.Second.Expression)],
                    DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax name } => [(name.Identifier.ValueText, name, p.Second.Expression)],
                    _ => Array.Empty<(string, SyntaxNode, ExpressionSyntax)>(),
                });
            case IsPatternExpressionSyntax test:
                return NamesFor(test.Pattern).Select(n => (n.Identifier.ValueText, (SyntaxNode)n, test.Expression));
            default:
                return [];
        }
    }

    /// <summary>The names that a pattern gives to the tested value itself: <c>text is { Length: > 0 } name</c>.</summary>
    private static IEnumerable<SingleVariableDesignationSyntax> NamesFor(PatternSyntax pattern) => pattern switch
    {
        DeclarationPatternSyntax { Designation: SingleVariableDesignationSyntax name } => [name],
        VarPatternSyntax { Designation: SingleVariableDesignationSyntax name } => [name],
        RecursivePatternSyntax { Designation: SingleVariableDesignationSyntax name } => [name],
        ListPatternSyntax { Designation: SingleVariableDesignationSyntax name } => [name],
        ParenthesizedPatternSyntax inner => NamesFor(inner.Pattern),
        // "is not { } text": behind the test the name has the value.
        UnaryPatternSyntax { RawKind: (int)SyntaxKind.NotPattern } not => NamesFor(not.Pattern),
        BinaryPatternSyntax both => NamesFor(both.Left).Concat(NamesFor(both.Right)),
        _ => [],
    };
}
