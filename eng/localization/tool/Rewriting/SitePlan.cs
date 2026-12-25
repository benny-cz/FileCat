using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>A text with what becomes of it.</summary>
internal sealed record PlannedText(TextRoot Root, TextContext Context, TextPlan Plan)
{
    /// <summary>The code around the text does not say that it wants a string.</summary>
    public bool NeedsString { get; init; }

    public string Code(CodeStyle style, bool deferred)
    {
        if (Root is { IsRow: true, Steps.Count: 1 }) return $"[{Plan.Code!.Write(style, deferred)}]";
        string code = Plan.Code is NoCode && deferred ? "LocalizedText.Empty" : Plan.Code!.Write(style, deferred);
        if (Plan.Code is JoinedCode && !deferred && NeedsString) code += ".ToString()";
        return Plan.Code is ChoiceCode or SwitchCode or SpacedCode && BindsTighter(Root.Node) ? $"({code})" : code;
    }

    /// <summary>What is around an expression takes less than a whole choice.</summary>
    private static bool BindsTighter(ExpressionSyntax node) => node.Parent switch
    {
        ConditionalExpressionSyntax choice => choice.WhenFalse != node,
        BinaryExpressionSyntax or CastExpressionSyntax or MemberAccessExpressionSyntax or InterpolationSyntax or PostfixUnaryExpressionSyntax or ConditionalAccessExpressionSyntax or ElementAccessExpressionSyntax => true,
        _ => false,
    };
}

/// <summary>A change that the conversion of a text needs around it.</summary>
/// <param name="Repeated">The code of this text stands once more behind <paramref name="Edit"/>'s.</param>
internal readonly record struct FrameEdit(CodeEdit Edit, PlannedText? Repeated = null);

/// <summary>
/// A statement, or a declaration that is no statement, with everything that its conversion changes. It is converted as a whole
/// or not at all.
/// </summary>
internal sealed class SitePlan(ProductFile file, SyntaxNode node)
{
    public ProductFile File { get; } = file;
    public SyntaxNode Node { get; } = node;

    public List<PlannedText> Texts { get; } = [];
    public List<FrameEdit> Frame { get; } = [];
    public HashSet<string> Namespaces { get; } = new(StringComparer.Ordinal);

    /// <summary>Why a person has to convert it, each reason with its rule.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>What a person has to read it for, each beginning with its rule.</summary>
    public List<string> Doubts { get; } = [];

    public bool IsMechanical => Problems.Count == 0 && Doubts.Count == 0;

    /// <summary>The line of the first text; that of the statement when no text could be planned.</summary>
    public int Line => File.Tree.GetLineSpan((Texts.Count > 0 ? Texts[0].Root.Node : Node).Span).StartLinePosition.Line + 1;

    public IEnumerable<MessageDraft> Messages => Texts.SelectMany(t => t.Plan.Messages);

    public IEnumerable<string> AllNamespaces => Namespaces.Concat(Texts.Where(t => t.Plan.Code is not null).SelectMany(t => t.Plan.Code!.Namespaces));

    public void Problem(string reason)
    {
        if (!Problems.Contains(reason)) Problems.Add(reason);
    }

    public void Doubt(string reason)
    {
        if (!Doubts.Contains(reason)) Doubts.Add(reason);
    }

    /// <summary>The edits of the file that convert the texts which can be converted.</summary>
    public IReadOnlyList<CodeEdit> Edits(Func<MessageDraft, string> nameOf)
    {
        var edits = new List<CodeEdit>();
        foreach (var text in Texts.Where(t => t.Plan.Code is not null))
        {
            var span = text.Root.IsRow ? TextSpan.FromBounds(text.Root.Steps[0].Parent!.SpanStart, text.Root.Steps[^1].Parent!.Span.End) : text.Root.Node.Span;
            // What an exception is given besides stays; the message goes to Fault.Attach once more.
            bool isAttached = Frame.Any(f => f.Repeated == text);
            edits.Add(new CodeEdit(span, text.Code(StyleAt(span.Start), text.Context.IsDeferred && !isAttached)));
        }
        foreach (var (edit, repeated) in Frame)
            edits.Add(repeated is null ? edit : edit with { Text = edit.Text + repeated.Code(new CodeStyle(nameOf, "", int.MaxValue), deferred: true) + ")" });
        return edits;

        CodeStyle StyleAt(int position)
        {
            var line = File.Tree.GetText().Lines.GetLineFromPosition(position);
            string indent = line.ToString() is var words ? words[..^words.TrimStart().Length] : "";
            return new CodeStyle(nameOf, indent, CodeLine.Longest - (position - line.Start));
        }
    }

    /// <summary>The statement that a text stands in, or the declaration when it is in none.</summary>
    public static SyntaxNode SiteOf(SyntaxNode text) => text.Ancestors().First(n => IsSite(n) || n.Parent is null);

    public static bool IsSite(SyntaxNode node) => node is StatementSyntax and not BlockSyntax or MemberDeclarationSyntax or AccessorDeclarationSyntax { ExpressionBody: not null };
}
