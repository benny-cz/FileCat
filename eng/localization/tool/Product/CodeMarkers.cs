using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// The markers of a C# file and what they cover: the statement, or the declaration without a statement, that a marker stands
/// directly above or at the end of. A marker does not reach into the statements inside its own.
/// </summary>
internal sealed class CodeMarkers
{
    private readonly Dictionary<int, Marker> _above = [], _behind = [];
    private readonly HashSet<int> _comments = [];
    private readonly SyntaxTree _tree;

    public CodeMarkers(ProductFile file, Findings findings)
    {
        _tree = file.Tree;
        var all = new List<Marker>();
        foreach (var comment in file.Tree.GetRoot().DescendantTrivia())
        {
            bool isDocumentation = comment.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia);
            if (!isDocumentation && !comment.IsKind(SyntaxKind.SingleLineCommentTrivia)) continue;
            var place = file.Tree.GetLineSpan(comment.Span);
            int line = place.StartLinePosition.Line;
            bool isAlone = string.IsNullOrWhiteSpace(file.Tree.GetText().Lines[line].ToString()[..place.StartLinePosition.Character]);
            if (isAlone)
                for (int i = line; i <= place.EndLinePosition.Line; i++) _comments.Add(i);
            if (isDocumentation || Marker.Read(comment.ToString()[2..], file.Path, line + 1, findings) is not { } marker) continue;
            all.Add(marker);
            if (marker.CoversFile) Whole ??= marker;
            else (isAlone ? _above : _behind)[line] = marker;
        }
        All = all;
    }

    public IReadOnlyList<Marker> All { get; }

    /// <summary>The marker of the whole file.</summary>
    public Marker? Whole { get; }

    /// <summary>The marker that covers a node.</summary>
    public Marker? Of(SyntaxNode node)
    {
        if (Whole is not null) return Whole;
        if (_above.Count + _behind.Count == 0) return null;
        bool isNearest = true;
        foreach (var around in node.AncestorsAndSelf())
        {
            if (around is BlockSyntax || around is not (StatementSyntax or MemberDeclarationSyntax or AccessorDeclarationSyntax)) continue;
            // Of the declarations further out only one that waits for another package covers what is inside it.
            if (At(around) is { } marker && (isNearest || marker.Kind == Marker.Pending)) return marker;
            isNearest = false;
        }
        return null;
    }

    private Marker? At(SyntaxNode carrier)
    {
        var span = _tree.GetLineSpan(carrier.Span);
        int first = span.StartLinePosition.Line, last = span.EndLinePosition.Line;
        for (int line = first - 1; _comments.Contains(line); line--)
            if (_above.TryGetValue(line, out var marker)) return marker;
        return _behind.GetValueOrDefault(last) ?? _behind.GetValueOrDefault(first);
    }
}
