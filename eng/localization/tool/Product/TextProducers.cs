using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// The members of FileCat whose value is a text for people, as the code shows it: they return or hold a text that is in no
/// catalog yet, or what another such member gives. After the conversion the mark <c>[DisplayText]</c> says it.
/// </summary>
internal static class TextProducers
{
    /// <summary>The members by their full names.</summary>
    /// <param name="modelOf">Gives the semantic model of a file, for a caller that keeps them.</param>
    public static IReadOnlySet<string> Of(ProductCode code, TechnicalPositions positions, Func<ProductFile, SemanticModel>? modelOf = null)
    {
        var found = new (List<string> Texts, List<(string Member, string Read)> Reads)[code.Files.Count];
        Parallel.For(0, found.Length, i => found[i] = In(code.Files[i], modelOf?.Invoke(code.Files[i]) ?? code.Files[i].Compilation.GetSemanticModel(code.Files[i].Tree), positions));

        var producers = found.SelectMany(f => f.Texts).ToHashSet(StringComparer.Ordinal);
        var readers = found.SelectMany(f => f.Reads).ToLookup(r => r.Read, r => r.Member, StringComparer.Ordinal);
        var open = new Queue<string>(producers);
        while (open.TryDequeue(out string? member))
            foreach (string reader in readers[member])
                if (producers.Add(reader)) open.Enqueue(reader);
        return producers;
    }

    private static (List<string>, List<(string, string)>) In(ProductFile file, SemanticModel model, TechnicalPositions positions)
    {
        var sources = new ValueSources(model);
        var display = new DisplayText(model, sources);
        var texts = CodeTexts.In(file, model, positions, new CodeMarkers(file, new Findings())).Where(t => t.IsCounted).Select(t => MemberOf(t.Place)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var reads = new List<(string, string)>();
        foreach (var node in file.Tree.GetRoot().DescendantNodes())
            if (ValueOf(node) is { } value && model.GetTypeInfo(value).Type is { } type && (type.SpecialType == SpecialType.System_String || DisplayText.IsLocalized(type))
                && MemberOf(Place.Of(value, model)) is { } member)
                foreach (var source in sources.PartsOf(value))
                    if (display.Direct(source) != TextOrigin.None) texts.Add(member); // converted already
                    else if (source is not LiteralExpressionSyntax && model.GetSymbolInfo(source).Symbol is { } read and (IMethodSymbol or IPropertySymbol or IFieldSymbol) && IsOurs(read))
                        reads.Add((member, SymbolNames.Full(read)));
        return ([.. texts], reads);
    }

    /// <summary>What a node gives to a member: the value that it returns or that is assigned to it.</summary>
    private static ExpressionSyntax? ValueOf(SyntaxNode node) => node switch
    {
        ReturnStatementSyntax returned => returned.Expression,
        ArrowExpressionClauseSyntax arrow => arrow.Expression,
        AssignmentExpressionSyntax assigned => assigned.Right,
        EqualsValueClauseSyntax initial => initial.Value,
        _ => null,
    };

    private static string? MemberOf(Place place) => place.Kind is PlaceKind.Returned or PlaceKind.Assigned or PlaceKind.Initial
        && place.Member is { } member and not (ILocalSymbol or IParameterSymbol) && IsOurs(member) ? SymbolNames.Full(member) : null;

    private static bool IsOurs(ISymbol member) => member.ContainingAssembly?.Name.StartsWith("FileCat", StringComparison.Ordinal) == true || member.Locations.Any(l => l.IsInSource);
}
