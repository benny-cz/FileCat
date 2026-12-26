using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// By what a statement is found again in another version of its file (<c>CONVERSION_RULES.md</c> §8.6): the member that it
/// stands in, its tokens, and what is around it and what its names mean. Of a statement with others inside it, its head counts.
/// </summary>
/// <param name="Declaration">The documentation ID of the member, with the kind of an accessor.</param>
/// <param name="Statement">The digest of the tokens.</param>
/// <param name="Context">The digest of the block, the statements beside it, and the members and argument types that it is bound to.</param>
internal sealed record SiteKey(string Declaration, string Statement, string Context)
{
    /// <summary>What stands in the head of a statement for each list of statements inside it.</summary>
    public const string Inner = "/*…*/";

    private const string ProgramName = "Program.<Main>$";

    /// <summary>Null for a type, for a member without a name of its own, and for a call that the compiler cannot bind.</summary>
    public static SiteKey? Of(SyntaxNode site, SemanticModel model) =>
        DeclarationOf(site, model) is { } declaration && ContextOf(site, model) is { } context ? new SiteKey(declaration, DigestOfHead(site), context) : null;

    /// <summary>The statements and declarations that a text can stand in.</summary>
    public static IEnumerable<SyntaxNode> SitesIn(SyntaxNode root) => root.DescendantNodesAndSelf().Where(SitePlan.IsSite);

    /// <summary>
    /// The lists of statements directly inside a node, each with its place: a block with its braces, a section of a switch
    /// without its labels, and a statement that stands alone after a condition.
    /// </summary>
    public static IEnumerable<(TextSpan Span, IReadOnlyList<StatementSyntax> Statements)> ListsIn(SyntaxNode node)
    {
        foreach (var inner in node.ChildNodes())
            switch (inner)
            {
                case BlockSyntax block:
                    yield return (block.Span, block.Statements);
                    break;
                case StatementSyntax alone:
                    yield return (alone.Span, [alone]);
                    break;
                case SwitchSectionSyntax section:
                    foreach (var label in section.Labels)
                        foreach (var list in ListsIn(label)) yield return list;
                    yield return (TextSpan.FromBounds(section.Statements[0].SpanStart, section.Statements[^1].Span.End), section.Statements);
                    break;
                default:
                    foreach (var list in ListsIn(inner)) yield return list;
                    break;
            }
    }

    public static bool HasStatements(SyntaxNode site) => ListsIn(site).Any();

    /// <summary>The digest of all tokens, whatever stands between them.</summary>
    public static string DigestOf(SyntaxNode node) => DigestOf(node.DescendantTokens().Select(TextOf));

    // Whether a value may be missing is no part of its type here: that changes with the code around it.
    private static readonly SymbolDisplayFormat s_typeFormat = SymbolDisplayFormat.CSharpErrorMessageFormat.RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The digest of the tokens, with one mark for each list of statements inside.</summary>
    public static string DigestOfHead(SyntaxNode node)
    {
        TextSpan[] lists = [.. ListsIn(node).Select(l => l.Span)];
        if (lists.Length == 0) return DigestOf(node);
        var tokens = new List<string>();
        int next = 0;
        foreach (var token in node.DescendantTokens())
        {
            if (next < lists.Length && token.SpanStart == lists[next].Start) tokens.Add(Inner);
            if (next < lists.Length && lists[next].Contains(token.SpanStart))
            {
                if (token.Span.End == lists[next].End) next++;
            }
            else tokens.Add(TextOf(token));
        }
        return DigestOf(tokens);
    }

    private static string DigestOf(IEnumerable<string> tokens) => RewriteReport.Hash(new JsonArray([.. tokens.Select(t => (JsonNode)t)]).ToJsonString());

    // A string over several lines holds the line ends of its file.
    private static string TextOf(SyntaxToken token) => token.Text.ReplaceLineEndings("\n");

    private static string? DeclarationOf(SyntaxNode site, SemanticModel model)
    {
        foreach (var node in site.AncestorsAndSelf())
            switch (node)
            {
                case AccessorDeclarationSyntax { Parent.Parent: MemberDeclarationSyntax property } accessor:
                    return IdOf(property, model) is { } id ? $"{id}.{accessor.Keyword.ValueText}" : null;
                case GlobalStatementSyntax:
                    return "M:" + ProgramName;
                case BaseTypeDeclarationSyntax:
                    return null;
                case MemberDeclarationSyntax member:
                    return IdOf(member, model);
            }
        return null;
    }

    private static string? IdOf(MemberDeclarationSyntax member, SemanticModel model) =>
        model.GetDeclaredSymbol(member is BaseFieldDeclarationSyntax field ? field.Declaration.Variables[0] : member)?.GetDocumentationCommentId();

    private static string? ContextOf(SyntaxNode site, SemanticModel model)
    {
        var parts = new JsonArray();
        if (site is StatementSyntax statement)
        {
            var siblings = statement.Parent switch
            {
                BlockSyntax block => block.Statements,
                SwitchSectionSyntax section => section.Statements,
                _ => [],
            };
            int at = siblings.IndexOf(statement);
            parts.Add(statement.Parent!.Kind().ToString());
            parts.Add(at > 0 ? DigestOf(siblings[at - 1]) : "start");
            parts.Add(at >= 0 && at + 1 < siblings.Count ? DigestOf(siblings[at + 1]) : "end");
        }
        TextSpan[] lists = [.. ListsIn(site).Select(l => l.Span)];
        foreach (var node in site.DescendantNodes(n => n == site || !lists.Any(l => l.Contains(n.Span))).Where(n => !lists.Any(l => l.Contains(n.Span))))
            switch (node)
            {
                case ArgumentSyntax argument:
                    parts.Add(model.GetTypeInfo(argument.Expression).Type?.ToDisplayString(s_typeFormat) ?? "");
                    break;
                case InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax when model.GetSymbolInfo(node).Symbol is null && !IsNameOf(node, model):
                    return null;
                case SimpleNameSyntax name when model.GetSymbolInfo(name).Symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol:
                    parts.Add(model.GetSymbolInfo(name).Symbol!.OriginalDefinition.GetDocumentationCommentId() ?? "");
                    break;
            }
        return RewriteReport.Hash(parts.ToJsonString());
    }

    private static bool IsNameOf(SyntaxNode node, SemanticModel model) => node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } && model.GetConstantValue(node).HasValue;
}
