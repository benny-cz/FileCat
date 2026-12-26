using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>Finds the namespaces that a piece of converted code needs, which the piece itself does not say.</summary>
internal static class NewNamespaces
{
    // Where the types come from that a conversion brings into a file, besides the accessors of its component.
    private static readonly string[] s_known = [DisplayText.Runtime, "FileCat.Core.Jobs", "FileCat.Core.Commands", "System.Globalization"];

    public static IReadOnlyList<string> In(AcceptedConversion conversion, ProductFile file)
    {
        string[] candidates = [.. conversion.Messages.Select(MessageId.Parse).OfType<MessageId>().Select(m => m.Component + ".Messages").Distinct(StringComparer.Ordinal), .. s_known];
        var code = CSharpSyntaxTree.ParseText($"class C {{ void M() {{ {conversion.Replacement}\n}} }}", (CSharpParseOptions)file.Tree.Options).GetRoot();
        // A type stands at the start of a chain of members, or alone.
        var names = code.DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Parent is not MemberAccessExpressionSyntax access || access.Expression == n).Select(n => n.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        return [.. candidates.Where(c => names.Any(n => file.Compilation.GetTypeByMetadataName($"{c}.{n}") is not null))];
    }
}
