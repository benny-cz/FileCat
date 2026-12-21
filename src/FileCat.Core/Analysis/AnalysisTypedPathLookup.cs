using System.Diagnostics;
using FileCat.Core.Threading;

namespace FileCat.Core.Analysis;

public sealed record AnalysisTypedPathResult(AnalysisPathMetadata? Path, string? Problem);

/// <summary>Looks up inert captured names. Unix and provider paths use the graph's exact child index.</summary>
public sealed class AnalysisTypedPathLookup : IAsyncDisposable
{
    private const int MaximumComponents = 256;
    private const int MaximumText = 32 * 1024;
    private static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(2);
    private readonly AnalysisOwnedDatasetIo<State> _owned;

    internal AnalysisTypedPathLookup(AnalysisIndexedGraphReader reader, AnalysisSortedIndexReader? windows,
        DeviceIoScheduler io, AnalysisIoDevices devices) => _owned = new(new State(reader, windows), io, devices);

    public async Task<AnalysisTypedPathResult> ResolveAsync(string typed, ulong currentFolder, CancellationToken cancellation = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(LookupLimit);
        try { return await _owned.RunAsync((state, token) => state.Resolve(typed, currentFolder, token), limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellation.IsCancellationRequested)
        { return Failure("The captured path lookup reached its time limit."); }
    }

    public ValueTask DisposeAsync() => _owned.DisposeAsync();

    private sealed class State(AnalysisIndexedGraphReader graph, AnalysisSortedIndexReader? windows) : IAnalysisScratchOwned
    {
        internal AnalysisTypedPathResult Resolve(string typed, ulong currentFolder, CancellationToken token)
        {
            if (string.IsNullOrEmpty(typed) || typed.Length > MaximumText || typed.Contains('\0'))
                return Failure("Enter a path within the captured locations (up to 32,768 characters).");
            var clock = Stopwatch.StartNew();
            var roots = graph.Header.Roots;
            var current = currentFolder == 0 ? null : graph.ReadPath(currentFolder, token);
            int currentRoot = -1;
            var matches = new List<(int Root, string Relative, int Prefix)>();
            for (int i = 0; i < roots.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var root = roots[i];
                if (root.Id == current?.RootId) currentRoot = i;
                string path = Normalize(typed, root.NameRules);
                foreach (string spelling in new[] { root.CanonicalLocator, root.DisplayLocator, root.Label })
                {
                    string start = Normalize(spelling, root.NameRules).TrimEnd('/');
                    if (start.Length == 0 && !path.StartsWith('/')) continue;
                    var comparison = Comparison(root.NameRules);
                    if (path.Equals(start, comparison)) matches.Add((i, "", start.Length));
                    else if (path.StartsWith(start + '/', comparison)) matches.Add((i, path[(start.Length + 1)..], start.Length));
                }
            }
            int ordinal;
            string relative;
            ulong parent;
            if (matches.Count > 0)
            {
                int longest = matches.Max(match => match.Prefix);
                var best = matches.Where(match => match.Prefix == longest).Distinct().Take(2).ToArray();
                if (best.Length != 1) return Failure("More than one captured location matches this path.");
                (ordinal, relative, _) = best[0];
                parent = RootNode(ordinal, token);
            }
            else
            {
                if (typed.StartsWith('/') || LooksLikeProviderLocator(typed) || (currentRoot < 0 || roots[currentRoot].NameRules == AnalysisNameRules.Windows) &&
                    LooksWindowsAbsolute(typed)) return Failure("This path is outside the captured locations.");
                if (currentRoot < 0 && roots.Length != 1) return Failure("Start with a captured location's name or absolute path.");
                ordinal = currentRoot < 0 ? 0 : currentRoot;
                parent = currentRoot < 0 ? RootNode(ordinal, token) : currentFolder;
                relative = Normalize(typed, roots[ordinal].NameRules);
            }
            if (parent == 0) return Failure("This location has no accessible captured root.");
            var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > MaximumComponents) return Failure("This path exceeds the captured lookup depth limit.");
            var basis = roots[ordinal];
            var node = graph.ReadPath(parent, token);
            foreach (string part in parts)
            {
                token.ThrowIfCancellationRequested();
                if (clock.Elapsed > LookupLimit) return Failure("The captured path lookup reached its time limit.");
                if (part == ".") continue;
                if (part == "..")
                {
                    if (node.ParentId == 0) return Failure("The path goes above its captured root.");
                    node = graph.ReadPath(node.ParentId, token);
                    continue;
                }
                if (!node.IncludedByPolicy) return Failure("This branch was excluded from the capture.");
                if (node.MetadataState != MeasurementState.Known) return Failure("This branch could not be read during the capture.");
                if (node.Kind != AnalysisKind.Directory) return Failure("A path component does not name a captured directory.");
                if (!AnalysisNames.IsOrdinaryChild(part, basis.NameRules == AnalysisNameRules.Windows))
                    return Failure("A path component is invalid for this captured location.");
                var child = FindChild(ordinal, basis, node.Id, part, token);
                if (child.Ambiguous) return Failure("More than one captured item matches a component of this path.");
                if (child.Node is not { } found)
                    return Failure(graph.Header.Coverage == NamespaceCoverage.CompleteUnderPolicy
                        ? "The path was not found in the capture under its scan policy."
                        : "The path was not found in this incomplete capture. Its branch may be unread or excluded.");
                node = found;
            }
            if (!node.IncludedByPolicy) return Failure("This path was excluded from the capture.");
            if (node.MetadataState != MeasurementState.Known) return Failure("This item could not be read during the capture.");
            return new(AnalysisPathMetadata.From(node), null);
        }

        private ulong RootNode(int ordinal, CancellationToken token)
        {
            var range = graph.Children(ordinal, 0, token);
            return range.Count == 1 ? graph.ReadPathRow(graph.ReadIndex(AnalysisIndexedGraphRevision.Children, range.First, token).Value, token).Id : 0;
        }

        private (AnalysisNode? Node, bool Ambiguous) FindChild(int ordinal, RootBinding basis, ulong parent, string part,
            CancellationToken token)
        {
            if (basis.NameRules == AnalysisNameRules.Windows && windows is not null)
            {
                var prefix = AnalysisHierarchyNameKey.Create(parent, 1, part).AsSpan()[..^8];
                var range = windows.PrefixRange(prefix, token);
                if (range.Count > 1) return (null, true);
                if (range.Count == 0) return (null, false);
                return (Confirmed(windows.Read(range.First, token).Value), false);
            }
            AnalysisNode? node = null;
            foreach (string encoding in new[] { "utf8", "unix-bytes" })
            {
                var key = new AnalysisNode(0, basis.Id, parent, part, AnalysisKind.File) { NameEncoding = encoding };
                var range = graph.Find(AnalysisIndexedGraphRevision.Children, AnalysisGraphKeys.Child(new(key, ordinal, 0)), cancellation: token);
                if (range.Count > 1 || range.Count == 1 && node is not null) return (null, true);
                if (range.Count == 1) node = Confirmed(graph.ReadIndex(AnalysisIndexedGraphRevision.Children, range.First, token).Value);
            }
            return (node, false);

            AnalysisNode? Confirmed(ulong row)
            {
                var found = graph.ReadPathRow(row, token);
                return found.RootId == basis.Id && found.ParentId == parent && found.Name.Equals(part, Comparison(basis.NameRules)) &&
                    AnalysisRawNames.HasLosslessText(found) ? found : null;
            }
        }

        public void Dispose()
        {
            try { windows?.Dispose(); }
            finally { graph.Dispose(); }
        }
    }

    private static string Normalize(string path, AnalysisNameRules rules) => rules == AnalysisNameRules.Windows
        ? path.Replace('\\', '/') : path;

    private static StringComparison Comparison(AnalysisNameRules rules) => rules == AnalysisNameRules.Windows
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool LooksWindowsAbsolute(string path) => path.StartsWith('\\') ||
        path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\';

    private static bool LooksLikeProviderLocator(string path)
    {
        int end = path.IndexOf("://", StringComparison.Ordinal);
        if (end < 1 || !char.IsAsciiLetter(path[0])) return false;
        for (int i = 1; i < end; i++)
            if (!char.IsAsciiLetterOrDigit(path[i]) && path[i] is not ('+' or '-' or '.')) return false;
        return true;
    }

    private static AnalysisTypedPathResult Failure(string text) => new(null, text);
}

public sealed partial class AnalysisDatasetLease
{
    /// <summary>Build the case-insensitive lookup only for datasets that need it, within their own scratch budget.</summary>
    public async Task<AnalysisTypedPathLookup> OpenTypedPathLookupAsync(CancellationToken cancellation = default)
    {
        AnalysisIndexedGraphReader? reader = await _owned.RunAsync((graph, _) => graph.Retain(), cancellation).ConfigureAwait(false);
        AnalysisSortedIndexReader? names = null;
        try
        {
            if (Descriptor.Roots.Any(root => root.NameRules == AnalysisNameRules.Windows))
            {
                var held = reader;
                using var workspace = held.BorrowWorkspace();
                using var entries = WindowsNames(held, cancellation).GetEnumerator();
                var sorted = await AnalysisExternalSort.BuildSparseAsync(workspace, _io, _device, entries, cancellation).ConfigureAwait(false);
                try { names = await AnalysisIo.Run(_io, _device, _ => sorted.Acquire(), cancellation).ConfigureAwait(false); }
                finally { await AnalysisIo.ReleaseScratchAsync(_io, _device, sorted).ConfigureAwait(false); }
            }
            var lookup = new AnalysisTypedPathLookup(reader, names, _io, _device);
            reader = null; names = null;
            return lookup;
        }
        finally
        {
            try { if (names is not null) await AnalysisIo.ReleaseScratchAsync(_io, _device, names).ConfigureAwait(false); }
            finally { if (reader is not null) await AnalysisIo.ReleaseScratchAsync(_io, _device, reader).ConfigureAwait(false); }
        }
    }

    private static IEnumerable<AnalysisSortInput> WindowsNames(AnalysisIndexedGraphReader reader, CancellationToken cancellation)
    {
        for (ulong row = 1, count = reader.Count(AnalysisIndexedGraph.Paths); row <= count; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = reader.ReadPathRowRecord(row, cancellation);
            var node = path.Node;
            byte[]? key = node.ParentId != 0 && reader.Header.Roots[path.RootIndex].NameRules == AnalysisNameRules.Windows
                ? AnalysisHierarchyNameKey.Create(node.ParentId, node.Id, node.Name) : null;
            yield return new(key is null ? null : new AnalysisSortEntry(key, row), 512 + node.RawName.Length + node.Name.Length * 2);
        }
    }
}
