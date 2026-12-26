using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FileCat.Localization.Tool;

/// <summary>
/// Finds the conversions that a person decided: what became of a statement with a text since a commit, unless the rules make
/// the same of it by themselves (<c>CONVERSION_RULES.md</c> §8.6).
/// </summary>
internal sealed class Recorder(Rewriter rewriter, TechnicalPositions positions)
{
    // The name of a group only has to differ from the others of its file.
    private const string GroupName = "group-";

    /// <param name="before">The files as the commit has them.</param>
    /// <param name="left">The places of statements that changed and cannot be recorded, in the commit's version.</param>
    public IReadOnlyList<AcceptedConversion> Record(IReadOnlyList<(string Path, string Text)> before, out IReadOnlyList<(string Path, int Line)> left)
    {
        var places = new List<(string, int)>();
        left = places;
        if (before.Count == 0) return [];
        var old = rewriter.Code.With(before);
        // What the rules make of the old version alone, with the messages of today.
        var ruled = rewriter.Fork(old);
        ruled.ConvertMechanical([.. before.Select(f => f.Path)]);
        return [.. before.SelectMany(f => old.File(f.Path) is { } first && rewriter.Code.File(f.Path) is { } now ? Of(first, ruled.Code.File(f.Path)!, now, places) : [])];
    }

    private IEnumerable<AcceptedConversion> Of(ProductFile before, ProductFile ruled, ProductFile now, List<(string, int)> left)
    {
        var (first, last) = (before.Compilation.GetSemanticModel(before.Tree), now.Compilation.GetSemanticModel(now.Tree));
        var open = TextRoots.In(before, first, positions).Select(r => r.Node).Concat(PassedMessage.In(before, first).Select(p => p.Creation)).Select(SitePlan.SiteOf).ToHashSet();
        var byRules = ChangedCode.Between(before.Tree.GetRoot(), ruled.Tree.GetRoot()).Where(c => c is { Before.Count: 1, After.Count: 1 }).ToDictionary(c => c.Before[0], c => SiteKey.DigestOfHead(c.After[0]));
        int groups = 0;
        foreach (var change in ChangedCode.Between(before.Tree.GetRoot(), now.Tree.GetRoot()))
        {
            if (!change.Before.Any(open.Contains)) continue;
            open.ExceptWith(change.Before);
            if (change is { Before: [var one], After: [var other] } && byRules.TryGetValue(one, out string? same) && same == SiteKey.DigestOfHead(other)) continue;
            SiteKey?[] keys = [.. change.Before.Select(n => SiteKey.Of(n, first))];
            if (keys.Contains(null))
            {
                left.Add(PlaceOf(before, change.Before[0]));
                continue;
            }
            string[] messages = [.. change.After.SelectMany(n => n.DescendantNodes()).OfType<SimpleNameSyntax>().Select(n => last.GetSymbolInfo(n).Symbol).OfType<ISymbol>()
                .Select(AccessorMessages.IdOf).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            string? group = keys.Length > 1 ? GroupName + ++groups : null;
            foreach (var (i, key) in keys.Index()) yield return new AcceptedConversion(before.Path, key!, i == 0 ? messages : [], i == 0 ? AcceptedConversion.ReplacementOf(change.After) : "", group);
        }
        // What stands in the file as it did is open still; the rest is gone in a way that no pair tells.
        var present = SiteKey.SitesIn(now.Tree.GetRoot()).Select(SiteKey.DigestOfHead).ToHashSet(StringComparer.Ordinal);
        left.AddRange(open.Where(n => !present.Contains(SiteKey.DigestOfHead(n))).Select(n => PlaceOf(before, n)));
    }

    private static (string, int) PlaceOf(ProductFile file, SyntaxNode node) => (file.Path, file.Tree.GetLineSpan(node.Span).StartLinePosition.Line + 1);
}
