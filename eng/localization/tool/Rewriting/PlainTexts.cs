using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>
/// Makes a choice between a new message and a plain string give a <c>LocalizedText</c> in either case (C-10). C# would turn the
/// message into a string for the other's sake.
/// </summary>
/// <param name="planned">The expressions of a file whose place a message takes.</param>
internal sealed class PlainTexts(IReadOnlySet<SyntaxNode> planned, SemanticModel model)
{
    private const string Variable = "known";

    // One method can have several such choices, and two of them can be converted in one run.
    private readonly HashSet<(SyntaxNode Member, string Name)> _variables = [];

    public void Wrap(SitePlan site, ExpressionSyntax text)
    {
        if (planned.Contains(text)) return;
        switch (text)
        {
            case ParenthesizedExpressionSyntax parentheses:
                Wrap(site, parentheses.Expression);
                return;
            case ConditionalExpressionSyntax choice:
                Wrap(site, choice.WhenTrue);
                Wrap(site, choice.WhenFalse);
                return;
            case SwitchExpressionSyntax choice:
                foreach (var arm in choice.Arms) Wrap(site, arm.Expression);
                return;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } choice:
                if (IsString(choice.Left))
                {
                    string name = FreeVariable(site), before = Space(choice.Left.GetTrailingTrivia(), choice.OperatorToken.LeadingTrivia), after = Space(choice.OperatorToken.TrailingTrivia, choice.Right.GetLeadingTrivia());
                    Change(site, TextSpan.FromBounds(choice.Left.Span.End, choice.Right.SpanStart), $"{before}is {{ }} {name} ? LocalizedText.Rendered({name}) :{after}");
                }
                Wrap(site, choice.Right);
                return;
            case LiteralExpressionSyntax { Token.ValueText: "" } empty when empty.IsKind(SyntaxKind.StringLiteralExpression):
                site.Frame.Add(new FrameEdit(new CodeEdit(empty.Span, "LocalizedText.Empty")));
                return;
            case var other when IsString(other):
                Change(site, new TextSpan(other.SpanStart, 0), "LocalizedText.Rendered(");
                site.Frame.Add(new FrameEdit(new CodeEdit(new TextSpan(other.Span.End, 0), ")")));
                return;
        }
    }

    private static void Change(SitePlan site, TextSpan place, string code)
    {
        site.Frame.Add(new FrameEdit(new CodeEdit(place, code)));
        site.Namespaces.Add(DisplayText.Runtime);
        site.Doubt("C-10: a text that is no message yet stands beside the new one");
    }

    /// <summary>What stands between two tokens: a line's end and an indentation stay; two words need at least a space.</summary>
    private static string Space(params ReadOnlySpan<SyntaxTriviaList> between)
    {
        string space = "";
        foreach (var trivia in between) space += trivia.ToFullString();
        return space.Length > 0 ? space : " ";
    }

    private bool IsString(ExpressionSyntax value) => model.GetTypeInfo(value).Type?.SpecialType == SpecialType.System_String;

    /// <summary>A name that nothing in the member has.</summary>
    private string FreeVariable(SitePlan site)
    {
        SyntaxNode member = site.Node.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? site.Node;
        var taken = member.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
        string name = Variable;
        for (int next = 2; taken.Contains(name) || !_variables.Add((member, name)); next++) name = Variable + next;
        return name;
    }
}
