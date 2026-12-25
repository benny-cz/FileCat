using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Statements of a file, or one declaration, and what stands in their place in a later version of it.</summary>
/// <param name="Before">At least one, beside one another. Only one that stands alone here can have statements inside it; its head has changed then.</param>
/// <param name="After">Beside one another; none when the code is gone. For a head it is one with as many lists of statements inside it.</param>
internal sealed record ChangedCode(IReadOnlyList<SyntaxNode> Before, IReadOnlyList<SyntaxNode> After)
{
    /// <summary>
    /// Compares two versions of a file. Members are matched by their types, names and parameters, and statements by their
    /// tokens; what differs between two unchanged neighbours belongs together, one to one when it is as many as before.
    /// </summary>
    public static IReadOnlyList<ChangedCode> Between(SyntaxNode before, SyntaxNode after)
    {
        var changes = new List<ChangedCode>();
        Members(MembersIn(before), MembersIn(after), changes);
        return changes;
    }

    /// <summary>The members of a file that are no types, whatever type they are in, by a name that tells them apart.</summary>
    private static List<(string Type, string Name, string Parameters, MemberDeclarationSyntax Node)> MembersIn(SyntaxNode root)
    {
        var members = new List<(string, string, string, MemberDeclarationSyntax)>();
        foreach (var node in root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or BaseTypeDeclarationSyntax).OfType<MemberDeclarationSyntax>())
        {
            if (node is BaseNamespaceDeclarationSyntax or BaseTypeDeclarationSyntax) continue;
            string type = string.Join('.', node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(t => $"{t.Identifier.ValueText}`{(t as TypeDeclarationSyntax)?.TypeParameterList?.Parameters.Count ?? 0}"));
            members.Add((type, NameOf(node), string.Join(',', ParametersOf(node).Select(p => p.Type?.ToString())), node));
        }
        return members;
    }

    private static string NameOf(MemberDeclarationSyntax member) => member switch
    {
        BaseFieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
        MethodDeclarationSyntax method => $"{method.ExplicitInterfaceSpecifier}{method.Identifier.ValueText}`{method.TypeParameterList?.Parameters.Count ?? 0}()",
        PropertyDeclarationSyntax property => $"{property.ExplicitInterfaceSpecifier}{property.Identifier.ValueText}",
        EventDeclarationSyntax named => $"{named.ExplicitInterfaceSpecifier}{named.Identifier.ValueText}",
        EnumMemberDeclarationSyntax value => value.Identifier.ValueText,
        ConstructorDeclarationSyntax constructor => constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ? ".cctor" : ".ctor",
        OperatorDeclarationSyntax sign => $"operator {sign.OperatorToken.ValueText}",
        ConversionOperatorDeclarationSyntax conversion => $"operator {conversion.Type}",
        _ => member.Kind().ToString(),
    };

    private static IEnumerable<ParameterSyntax> ParametersOf(MemberDeclarationSyntax member) => member switch
    {
        BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
        IndexerDeclarationSyntax indexer => indexer.ParameterList.Parameters,
        _ => [],
    };

    private static void Members(List<(string Type, string Name, string Parameters, MemberDeclarationSyntax Node)> before, List<(string Type, string Name, string Parameters, MemberDeclarationSyntax Node)> after, List<ChangedCode> changes)
    {
        // First by everything. A member whose parameters have other types now is the only one left with its name and their number.
        var open = after.ToList();
        var left = new List<(string Type, string Name, string Parameters, MemberDeclarationSyntax Node)>();
        foreach (var member in before)
            if (open.FindIndex(m => m.Type == member.Type && m.Name == member.Name && m.Parameters == member.Parameters) is >= 0 and var at) Take(member.Node, at);
            else left.Add(member);
        foreach (var member in left)
        {
            Func<(string Type, string Name, string Parameters, MemberDeclarationSyntax Node), bool> isLike =
                m => m.Type == member.Type && m.Name == member.Name && ParametersOf(m.Node).Count() == ParametersOf(member.Node).Count();
            if (left.Count(isLike) == 1 && open.Count(isLike) == 1) Take(member.Node, open.FindIndex(m => isLike(m)));
        }

        void Take(MemberDeclarationSyntax old, int at)
        {
            Member(old, open[at].Node, changes);
            open.RemoveAt(at);
        }
    }

    private static void Member(MemberDeclarationSyntax before, MemberDeclarationSyntax after, List<ChangedCode> changes)
    {
        if (AccessorsOf(before) is { Count: > 0 } old && AccessorsOf(after) is { Count: > 0 } present)
        {
            foreach (var accessor in old)
                if (present.FirstOrDefault(a => a.Keyword.ValueText == accessor.Keyword.ValueText) is { } same) Node(accessor, same, changes);
            return;
        }
        Node(before, after, changes);
    }

    /// <summary>The accessors that have a body.</summary>
    private static IReadOnlyList<AccessorDeclarationSyntax> AccessorsOf(MemberDeclarationSyntax member) =>
        member is BasePropertyDeclarationSyntax { AccessorList.Accessors: var accessors } ? [.. accessors.Where(a => a.Body is not null || a.ExpressionBody is not null)] : [];

    private static void Node(SyntaxNode before, SyntaxNode after, List<ChangedCode> changes)
    {
        if (SiteKey.DigestOf(before) == SiteKey.DigestOf(after)) return;
        IReadOnlyList<StatementSyntax>[] old = [.. SiteKey.ListsIn(before).Select(l => l.Statements)], present = [.. SiteKey.ListsIn(after).Select(l => l.Statements)];
        if (old.Length > 0 && old.Length != present.Length) return;
        if (SiteKey.DigestOfHead(before) != SiteKey.DigestOfHead(after)) changes.Add(new ChangedCode([before], [after]));
        foreach (var (first, second) in old.Zip(present)) Statements(first, second, changes);
    }

    private static void Statements(IReadOnlyList<StatementSyntax> before, IReadOnlyList<StatementSyntax> after, List<ChangedCode> changes)
    {
        int first = 0, second = 0;
        foreach (var (old, present) in Same([.. before.Select(SiteKey.DigestOf)], [.. after.Select(SiteKey.DigestOf)]).Append((before.Count, after.Count)))
        {
            Run([.. before.Take(first..old)], [.. after.Take(second..present)], changes);
            (first, second) = (old + 1, present + 1);
        }
    }

    private static void Run(StatementSyntax[] before, StatementSyntax[] after, List<ChangedCode> changes)
    {
        if (before.Length == after.Length)
            foreach (var (old, present) in before.Zip(after)) Node(old, present, changes);
        else if (before.Length > 0 && !before.Any(SiteKey.HasStatements)) changes.Add(new ChangedCode(before, after));
    }

    /// <summary>The places of a longest common sequence of two lists.</summary>
    private static List<(int First, int Second)> Same(string[] first, string[] second)
    {
        var length = new int[first.Length + 1, second.Length + 1];
        for (int i = first.Length - 1; i >= 0; i--)
            for (int j = second.Length - 1; j >= 0; j--)
                length[i, j] = first[i] == second[j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        var same = new List<(int, int)>();
        for (int i = 0, j = 0; i < first.Length && j < second.Length;)
            if (first[i] == second[j]) same.Add((i++, j++));
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        return same;
    }
}
