using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>Adds the namespaces that new code needs, each at its place among the others.</summary>
internal static class UsingDirectives
{
    public static IEnumerable<CodeEdit> Edits(ProductFile file, IEnumerable<string> namespaces)
    {
        var root = (CompilationUnitSyntax)file.Tree.GetRoot();
        var spaces = root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString()).ToArray();
        var known = file.Compilation.SyntaxTrees.SelectMany(t => ((CompilationUnitSyntax)t.GetRoot()).Usings.Where(u => t == file.Tree || u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)))
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)).Select(u => u.Name!.ToString().Replace("global::", "", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        string[] missing = [.. namespaces.Distinct(StringComparer.Ordinal).Where(n => !known.Contains(n) && !spaces.Any(s => s == n || s.StartsWith(n + ".", StringComparison.Ordinal))).Order(Order.Instance)];

        // Only plain directives of the file itself are in order.
        var directives = root.Usings.Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && !u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)).ToArray();
        foreach (var place in missing.GroupBy(n => directives.LastOrDefault(d => Order.Instance.Compare(d.Name!.ToString(), n) < 0)))
        {
            string lines = string.Concat(place.Select(n => $"using {n};\n"));
            if (place.Key is { } before) yield return new CodeEdit(new TextSpan(before.FullSpan.End, 0), lines);
            else if (directives.Length > 0) yield return new CodeEdit(new TextSpan(directives[0].SpanStart, 0), lines);
            else if (root.Usings.Count > 0) yield return new CodeEdit(new TextSpan(root.Usings[0].SpanStart, 0), lines);
            else yield return new CodeEdit(new TextSpan(root.GetFirstToken().SpanStart, 0), lines + "\n");
        }
    }

    /// <summary>The namespaces of .NET first, then ordinal order.</summary>
    private sealed class Order : IComparer<string>
    {
        public static Order Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            bool first = IsOfSystem(x!), second = IsOfSystem(y!);
            return first == second ? string.CompareOrdinal(x, y) : first ? -1 : 1;
        }

        private static bool IsOfSystem(string name) => name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
    }
}
