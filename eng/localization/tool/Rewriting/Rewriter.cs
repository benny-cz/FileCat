using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FileCat.Localization.Tool;

/// <summary>A statement that was converted, with what stands there now.</summary>
/// <param name="Names">The names of its messages, in the order of <see cref="SitePlan.Messages"/>.</param>
/// <param name="Edits">The changes in the version of the file that the plan was made for.</param>
internal sealed record ConvertedSite(SitePlan Site, IReadOnlyList<string> Names, string Before, string After, IReadOnlyList<CodeEdit> Edits);

/// <summary>
/// Converts files in memory: plans each statement, writes the messages and the code, and lets the compiler and the rules for
/// catalogs judge the result before anything is kept (<c>CONVERSION_RULES.md</c> §8.3).
/// </summary>
internal sealed class Rewriter(ProductWorkspace code, CatalogBook book, SitePlanner planner)
{
    // A converted text can leave texts of its own in the values that it is given.
    private const int MostPasses = 6;

    private readonly Dictionary<string, string> _changed = new(StringComparer.Ordinal);
    private CatalogBook _book = book;

    /// <summary>The code as it is now.</summary>
    public ProductWorkspace Code { get; private set; } = code;

    /// <summary>The files that are different now, with their new texts: sources, catalogs and accessors.</summary>
    public IReadOnlyDictionary<string, string> Changed => _changed;

    /// <summary>New code for some statements of a file that are changed together or not at all.</summary>
    /// <param name="Messages">The new messages, by the component with the area, and their names.</param>
    /// <param name="Of">What the change is made for.</param>
    private sealed record Change<T>(T Of, ProductFile File, IReadOnlyList<SyntaxNode> Nodes, IReadOnlyList<CodeEdit> Edits, IEnumerable<string> Namespaces, IReadOnlyList<(string Area, string Name)> Messages) where T : class
    {
        /// <summary>The file that is changed, when it is no C#.</summary>
        public AxamlFile? Axaml { get; init; }
    }

    /// <summary>What becomes of the product when some changes are made together.</summary>
    /// <param name="Files">The changed files: sources, catalogs, accessors.</param>
    /// <param name="Refused">What cannot be made so, each with the reason.</param>
    /// <param name="After">What stands in the place of a statement now.</param>
    private sealed record Attempt<T>(ProductWorkspace Code, CatalogBook Book, IReadOnlyList<Change<T>> Changes, IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<T, string> Refused,
        Func<Change<T>, string> After) where T : class;

    /// <summary>A rewriter that begins with other code and with the messages of this one, and changes neither.</summary>
    public Rewriter Fork(ProductWorkspace other) => new(other, _book.Copy(), planner);

    /// <summary>The plans of some files as they are now.</summary>
    public IReadOnlyList<SitePlan> Plan(IReadOnlyList<string> files)
    {
        var plans = new IReadOnlyList<SitePlan>[files.Count];
        Parallel.For(0, files.Count, i =>
        {
            try
            {
                plans[i] = Code.File(files[i]) is { } file ? planner.Plan(file) : [];
            }
            catch (Exception e) when (e is not ToolFailure)
            {
                throw new InvalidOperationException($"{files[i]}: {e.Message}", e);
            }
        });
        return [.. plans.SelectMany(p => p)];
    }

    /// <summary>Converts whatever a rule decides alone. What the compiler or a catalog rule refuses stays, and is a proposal later.</summary>
    public IReadOnlyList<ConvertedSite> ConvertMechanical(IReadOnlyList<string> files)
    {
        var converted = new List<ConvertedSite>();
        for (int pass = 0; pass < MostPasses; pass++)
        {
            var sites = Plan(files).Where(s => s.IsMechanical).ToArray();
            if (Keep(sites, ChangeOf, out _) is not { } done) break;
            converted.AddRange(done.Changes.Select(c => Converted(c, done.After(c))));
            files = [.. done.Changes.Select(c => c.File.Path).Distinct(StringComparer.Ordinal)];
        }
        return converted;
    }

    /// <summary>Converts the texts of an AXAML file that need nothing but an accessor (C-13). Whether the XAML compiler takes it, the next build tells.</summary>
    public IReadOnlyList<ConvertedSite> ConvertAxaml(AxamlFile file)
    {
        var values = file.Texts.ToDictionary(t => t.Site);
        var kept = Keep([.. values.Keys.Where(s => s.IsMechanical)], (site, book) =>
        {
            var change = ChangeOf(site, book);
            return change with { Edits = [AxamlFile.EditOf(values[site], change.Messages[0].Name)], Axaml = file };
        }, out var refused);
        foreach (var (site, reason) in refused) site.Problem($"C-13: {reason}");
        return kept is null ? [] : [.. kept.Changes.Select(c => Converted(c, c.Edits[0].Text))];
    }

    /// <summary>What would become of some statements, and why some cannot be converted so. Nothing is kept.</summary>
    public (IReadOnlyList<ConvertedSite> Converted, IReadOnlyDictionary<SitePlan, string> Refused) Preview(IReadOnlyList<SitePlan> sites)
    {
        var converted = new Dictionary<SitePlan, ConvertedSite>();
        var refused = new Dictionary<SitePlan, string>();
        for (int before = -1; before < refused.Count;)
        {
            before = refused.Count;
            var open = sites.Where(s => !refused.ContainsKey(s)).ToArray();
            if (open.Length == 0) break;
            var attempt = Try(open, ChangeOf);
            foreach (var change in attempt.Changes) converted[change.Of] = Converted(change, attempt.After(change));
            foreach (var (site, reason) in attempt.Refused) refused.Add(site, reason);
        }
        return ([.. sites.Select(s => converted[s])], refused);
    }

    /// <summary>Converts statements as a report shows them.</summary>
    /// <returns>Those that were converted.</returns>
    public IReadOnlyList<StoredProposal> Accept(IReadOnlyList<StoredProposal> proposals, out IReadOnlyDictionary<StoredProposal, string> refused)
    {
        var problems = new Dictionary<StoredProposal, string>(ReferenceEqualityComparer.Instance);
        var kept = Keep(proposals, (proposal, book) =>
        {
            foreach (var (id, entry) in proposal.Messages)
                if (!book.Add(id, entry)) problems.TryAdd(proposal, $"{id} is another message now");
            if (problems.ContainsKey(proposal) || Code.File(proposal.File) is not { } file) return null;
            return new Change<StoredProposal>(proposal, file, [file.Tree.GetRoot().FindNode(proposal.Site)], proposal.Edits, proposal.Namespaces, [.. proposal.Messages.Select(m => ($"{m.Id.Component}/{m.Id.Area}", m.Id.Name))]);
        }, out var others);
        refused = problems.Concat(others).ToDictionary(p => p.Key, p => p.Value);
        return kept is null ? [] : [.. kept.Changes.Select(c => c.Of)];
    }

    /// <summary>
    /// Makes conversions again that a person accepted or wrote, wherever the statement stands exactly once as it was then
    /// (<c>CONVERSION_RULES.md</c> §8.3).
    /// </summary>
    /// <param name="refused">Those whose statement was found and that the compiler does not take there any more, each with the reason.</param>
    public IReadOnlyList<AcceptedConversion> Replay(IReadOnlyList<AcceptedConversion> accepted, out IReadOnlyList<(AcceptedConversion Conversion, int Line, string Reason)> refused)
    {
        var changes = new Dictionary<AcceptedConversion[], Change<AcceptedConversion[]>>();
        foreach (var file in accepted.Where(a => a.Messages.All(_book.Has)).GroupBy(a => a.File))
        {
            if (Code.File(file.Key) is not { } source) continue;
            var wanted = file.Select(a => a.Key.Statement).ToHashSet(StringComparer.Ordinal);
            var model = source.Compilation.GetSemanticModel(source.Tree);
            var places = SiteKey.SitesIn(source.Tree.GetRoot()).Where(n => wanted.Contains(SiteKey.DigestOfHead(n))).Select(n => (Node: n, Key: SiteKey.Of(n, model))).ToLookup(p => p.Key, p => p.Node);
            foreach (var group in file.GroupBy(a => a.Group ?? (object)a).Select(g => g.ToArray()))
            {
                var nodes = group.Select(a => places[a.Key].ToArray() is [var node] ? node : null).ToArray();
                var edits = group.Zip(nodes, (a, n) => n is null ? null : a.EditsAt(n)).ToArray();
                if (!nodes.Contains(null) && !edits.Contains(null))
                    changes.Add(group, new Change<AcceptedConversion[]>(group, source, nodes!, [.. edits.SelectMany(e => e!)], group.SelectMany(a => NewNamespaces.In(a, source)), []));
            }
        }
        var kept = Keep([.. changes.Keys], (group, _) => changes[group], out var reasons);
        refused = [.. reasons.Select(r => (r.Key[0], changes[r.Key].Nodes[0].GetLocation().GetLineSpan().StartLinePosition.Line + 1, r.Value))];
        return kept is null ? [] : [.. kept.Changes.SelectMany(c => c.Of)];
    }

    private static Change<SitePlan> ChangeOf(SitePlan site, CatalogBook book)
    {
        var names = new Dictionary<MessageDraft, string>(ReferenceEqualityComparer.Instance);
        foreach (var message in site.Messages) names[message] = book.NameOf(message);
        return new Change<SitePlan>(site, site.File, [site.Node], site.Edits(m => names[m]), site.AllNamespaces, [.. site.Messages.Select(m => ($"{m.Area.Component}/{m.Area.Area}", names[m]))]);
    }

    private static ConvertedSite Converted(Change<SitePlan> change, string after) => new(change.Of, [.. change.Messages.Select(m => m.Name)], change.Of.Node.ToString(), after, change.Edits);

    /// <summary>Makes the changes that can be made together, and keeps the result; null when none can.</summary>
    private Attempt<T>? Keep<T>(IReadOnlyList<T> items, Func<T, CatalogBook, Change<T>?> changeOf, out IReadOnlyDictionary<T, string> refused) where T : class
    {
        var reasons = new Dictionary<T, string>(ReferenceEqualityComparer.Instance);
        refused = reasons;
        while (true)
        {
            var open = items.Where(i => !reasons.ContainsKey(i)).ToArray();
            if (open.Length == 0) return null;
            var attempt = Try(open, changeOf);
            if (attempt.Changes.Count == 0) return null;
            if (attempt.Refused.Count > 0)
            {
                foreach (var (item, reason) in attempt.Refused) reasons[item] = reason;
                continue;
            }
            (Code, _book) = (attempt.Code, attempt.Book);
            _book.Close();
            foreach (var (path, text) in attempt.Files) _changed[path] = text;
            return attempt;
        }
    }

    /// <param name="changeOf">Gives the change with its messages in the book; null for what cannot be made.</param>
    private Attempt<T> Try<T>(IReadOnlyList<T> items, Func<T, CatalogBook, Change<T>?> changeOf) where T : class
    {
        var book = _book.Copy();
        Change<T>[] changes = [.. items.Select(i => changeOf(i, book)).OfType<Change<T>>()];
        var users = changes.SelectMany(c => c.Messages.Select(m => (Message: m, c.Of))).ToLookup(u => u.Message, u => u.Of);
        var refused = new Dictionary<T, string>(ReferenceEqualityComparer.Instance);
        var catalogs = book.Files((area, name, finding) =>
        {
            if (finding.Level == FindingLevel.Error)
                foreach (var user in users[(area, name)]) refused.TryAdd(user, $"{finding.Rule}: {finding.Message}");
        });

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var moved = new Dictionary<string, (Func<TextSpan, TextSpan> Place, Change<T>[] Changes)>(StringComparer.Ordinal);
        foreach (var file in changes.GroupBy(c => c.File.Path))
        {
            Change<T>[] own = [.. file];
            var source = own[0].File;
            var usings = own[0].Axaml?.NamespaceEdits(source.Project) ?? UsingDirectives.Edits(source, own.SelectMany(c => c.Namespaces));
            var (text, place) = CodeEdits.Apply(own[0].Axaml?.Text ?? source.Tree.GetText().ToString(), own.SelectMany(c => c.Edits).Concat(usings));
            texts[file.Key] = text;
            moved[file.Key] = (place, own);
        }
        // Without the accessors of every catalog the compiler has nothing to judge.
        var code = Code;
        if (refused.Count == 0)
        {
            code = Code.With(catalogs.Concat(texts.Select(t => (t.Key, t.Value))).Where(c => c.Item1.EndsWith(".cs", StringComparison.Ordinal)));
            string[] paths = [.. texts.Keys.Where(p => p.EndsWith(".cs", StringComparison.Ordinal))];
            var before = Code.Errors(paths);
            foreach (var (path, found) in code.Errors(paths))
            {
                // An error that the file has already is not the conversion's.
                var known = before[path].Select(IdentityOf).ToList();
                foreach (var error in found.Where(e => !known.Remove(IdentityOf(e))))
                    foreach (var change in GuiltyOf(moved[path], error.Location.SourceSpan)) refused.TryAdd(change.Of, IdentityOf(error));
            }
        }
        var files = catalogs.Select(c => KeyValuePair.Create(c.Path, c.Text)).Concat(texts).ToDictionary(StringComparer.Ordinal);
        return new Attempt<T>(code, book, changes, files, refused, change =>
        {
            var span = moved[change.File.Path].Place(change.Nodes[0].Span);
            return texts[change.File.Path].Substring(span.Start, span.Length);
        });
    }

    /// <summary>The changes of a file that an error comes from: the one that it stands in, those of its member, or all.</summary>
    private static Change<T>[] GuiltyOf<T>((Func<TextSpan, TextSpan> Place, Change<T>[] Changes) file, TextSpan error) where T : class
    {
        Change<T>[] guilty = [.. file.Changes.Where(c => c.Nodes.Any(n => file.Place(n.Span).Contains(error)))];
        if (guilty.Length == 0) guilty = [.. file.Changes.Where(c => MemberOf(c.Nodes[0]) is { } member && file.Place(member.Span).Contains(error))];
        return guilty.Length > 0 ? guilty : file.Changes;
    }

    private static MemberDeclarationSyntax? MemberOf(SyntaxNode node) => node.FirstAncestorOrSelf<MemberDeclarationSyntax>(m => m is not (BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax));

    private static string IdentityOf(Diagnostic error) => $"{error.Id}: {error.GetMessage(CultureInfo.InvariantCulture)}";
}
