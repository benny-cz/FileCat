using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>The names that the product uses where C# takes nothing but a constant.</summary>
internal static class NeededConstants
{
    public static IReadOnlySet<string> In(ProductCode code) =>
        code.Files.AsParallel().SelectMany(f => f.Tree.GetRoot().DescendantNodes().SelectMany(Places)).SelectMany(p => p.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            .Select(n => n.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<SyntaxNode> Places(SyntaxNode node) => node switch
    {
        AttributeArgumentSyntax argument => [argument.Expression],
        CaseSwitchLabelSyntax label => [label.Value],
        ConstantPatternSyntax pattern => [pattern.Expression],
        RelationalPatternSyntax pattern => [pattern.Expression],
        ParameterSyntax { Default.Value: { } value } => [value],
        FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword) => field.Declaration.Variables.Select(v => v.Initializer!.Value),
        LocalDeclarationStatementSyntax { IsConst: true } local => local.Declaration.Variables.Select(v => v.Initializer!.Value),
        _ => [],
    };
}
