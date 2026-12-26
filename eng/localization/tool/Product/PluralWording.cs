using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Recognizes the code that chooses between an English singular and plural (<c>CONVERSION_RULES.md</c> §3.5).</summary>
internal static class PluralWording
{
    /// <summary>
    /// The number that a condition compares with 1. The condition holds for 1 when <c>IsForOne</c> is set, and for every other
    /// number when it is not.
    /// </summary>
    public static (ExpressionSyntax Number, bool IsForOne)? TestOf(ExpressionSyntax condition, SemanticModel model)
    {
        var (number, isForOne) = TextShape.Bare(condition) switch
        {
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression } test => (OtherThanOne(test), true),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.NotEqualsExpression } test => (OtherThanOne(test), false),
            IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax { Expression: var one } } test when IsOne(one) => (test.Expression, true),
            IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: var one } } } test when IsOne(one) => (test.Expression, false),
            _ => ((ExpressionSyntax?)null, false),
        };
        return number is not null && IsInteger(model.GetTypeInfo(number).Type) ? (number, isForOne) : null;
    }

    /// <summary>A method of FileCat that words a count: it takes one, returns a string, and compares the count with 1.</summary>
    public static bool IsHelper(IMethodSymbol method, Compilation compilation) =>
        method.ReturnType.SpecialType == SpecialType.System_String && method.Parameters.Any(p => IsInteger(p.Type)) && ComparesWithOne(method, compilation);

    /// <summary>The single expression that a method returns; null for a longer body and for one in another project.</summary>
    public static ExpressionSyntax? ResultOf(IMethodSymbol method) => method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
    {
        MethodDeclarationSyntax { ExpressionBody.Expression: var result } => result,
        LocalFunctionStatementSyntax { ExpressionBody.Expression: var result } => result,
        MethodDeclarationSyntax { Body.Statements: [ReturnStatementSyntax { Expression: { } result }] } => result,
        LocalFunctionStatementSyntax { Body.Statements: [ReturnStatementSyntax { Expression: { } result }] } => result,
        _ => null,
    };

    public static bool IsInteger(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] }) type = inner;
        return type?.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32
            or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_IntPtr or SpecialType.System_UIntPtr
            || type is { Name: "Int128" or "UInt128" or "BigInteger" };
    }

    private static bool ComparesWithOne(IMethodSymbol method, Compilation compilation) =>
        ResultOf(method) is { } result && compilation.ContainsSyntaxTree(result.SyntaxTree) && compilation.GetSemanticModel(result.SyntaxTree) is var model
        && result.DescendantNodesAndSelf().OfType<ConditionalExpressionSyntax>()
            .Any(c => TestOf(c.Condition, model) is { Number: var number } && model.GetSymbolInfo(number).Symbol is IParameterSymbol);

    private static ExpressionSyntax? OtherThanOne(BinaryExpressionSyntax test) => IsOne(test.Right) ? test.Left : IsOne(test.Left) ? test.Right : null;

    private static bool IsOne(ExpressionSyntax value) => TextShape.Bare(value) is LiteralExpressionSyntax { Token.Value: 1 or 1L or 1u or 1ul };
}
