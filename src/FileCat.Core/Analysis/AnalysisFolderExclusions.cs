using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>A literal folder path relative to one explicitly selected root, using slash separators.</summary>
public sealed record AnalysisFolderExclusion(int RootIndex, string RelativePath);

internal sealed class AnalysisFolderExclusions
{
    public const int Maximum = 32;
    public const int PathCharacters = 1024;
    [Technical]
    public const string IssueCode = "folder-excluded-by-scan-policy";
    [Technical]
    private const string RulePrefix = "folder-path-v1:";
    private readonly ImmutableArray<AnalysisFolderExclusion> _rules;
    public ImmutableArray<string> PolicyRules { get; }

    internal AnalysisFolderExclusions(IReadOnlyList<IAnalysisBackend> sources, ImmutableArray<AnalysisFolderExclusion> rules)
    {
        if (rules.IsDefaultOrEmpty) { _rules = []; PolicyRules = []; return; }
        if (rules.Length > Maximum) throw Fault.New<ArgumentException>(AnalysisMsg.ChooseAtMostFolderExclusionsText(Maximum));
        _rules = rules.Distinct().ToImmutableArray();
        var policy = ImmutableArray.CreateBuilder<string>();
        foreach (var rule in _rules)
        {
            if (rule is null || rule.RootIndex < 0 || rule.RootIndex >= sources.Count)
                throw Fault.New<ArgumentException>(AnalysisMsg.EachFolderExclusionNeedsSelectedLocationText);
            var source = sources[rule.RootIndex];
            var root = source.Root;
            bool windows = root.NameRules == AnalysisNameRules.Windows;
            if (root.Scheme != "file" || source.RootEntry.Kind != AnalysisKind.Directory || root.NameRules == AnalysisNameRules.Provider)
                throw Fault.New<ArgumentException>(AnalysisMsg.FolderExclusionsRequireLocalFolderDriveText);
            // Rules match observed bytes. They never become Win32 path arguments for an open or operation.
            if (rule.RelativePath is not { Length: > 0 and <= PathCharacters } path ||
                path.Split('/').Any(name => !AnalysisNames.IsObservedChild(name, windows, windows ? name.Length * 2 : Encoding.UTF8.GetByteCount(name)) ||
                    name.Any(char.IsControl)))
                throw Fault.New<ArgumentException>(AnalysisMsg.EnterExactFolderPathRelativeToText);
            try { _ = AnalysisRawNames.Encode("utf8", path); }
            catch (InvalidDataException error) { throw Fault.New<ArgumentException>(AnalysisMsg.FolderExclusionNeedsLosslessNameTextText, error); }

            foreach (var selected in sources)
            {
                if (!AnalysisRootPaths.TryRelative(root, selected.Root, StringComparison.Ordinal, out var relative)) continue;
                if (windows) relative = relative.Replace('\\', '/');
                if (relative == path || relative.StartsWith(path + "/", StringComparison.Ordinal))
                    throw Fault.New<ArgumentException>(AnalysisMsg.SelectedLocationInsideFolderExclusionRemoveText);
            }
            // These are data-only literal rules, keyed by the captured locator instead of its session ordinal.
            var encoded = RulePrefix + JsonSerializer.Serialize(new[] { root.Scheme, root.CanonicalLocator, path });
            if (Encoding.UTF8.GetByteCount(encoded) > AnalysisLimits.QueryBytes)
                throw Fault.New<ArgumentException>(AnalysisMsg.FolderExclusionItsLocationTooLongText);
            policy.Add(encoded);
        }
        PolicyRules = policy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
    }

    internal static int RuleCount(ScanPolicy policy) => policy.Exclusions.Count(rule => rule.StartsWith(RulePrefix, StringComparison.Ordinal));

    internal IEnumerable<string> PathsFor(ImmutableArray<RootBinding> roots, int index)
    {
        var active = roots[index];
        foreach (var rule in _rules)
        {
            if (rule.RootIndex == index) yield return rule.RelativePath;
            else if (roots[rule.RootIndex] is { Disposition: AnalysisRootDisposition.Covered, CoveredRelativePath: { } prefix } covered &&
                covered.CoveredByRootId == active.Id)
            {
                if (active.ObservedObjectIdentity is not null && covered.ObservedObjectIdentity == active.ObservedObjectIdentity)
                    yield return rule.RelativePath;
                else
                {
                    if (prefix.Length == 0) throw Fault.New<InvalidOperationException>(AnalysisMsg.ExclusionCouldNotPlacedUnderItsText);
                    yield return prefix + "/" + rule.RelativePath;
                }
            }
        }
    }

    internal byte[][] EncodePaths(ImmutableArray<RootBinding> roots, int index)
    {
        bool windows = roots[index].NameRules == AnalysisNameRules.Windows;
        return PathsFor(roots, index).Distinct(StringComparer.Ordinal).Select(path => windows
            ? AnalysisRawNames.Encode("utf16le", path.Replace('/', '\\'))
            : AnalysisRawNames.Encode("unix-bytes", path)).ToArray();
    }

    internal static AnalysisEntry Apply(AnalysisEntry entry, byte[][] paths)
    {
        // A failed or changed observation already blocks traversal. Keep its native coverage evidence.
        if (!entry.IncludedByPolicy || entry.Kind != AnalysisKind.Directory || entry.MetadataState != MeasurementState.Known) return entry;
        foreach (var path in paths)
        {
            if (entry.RelativeName.AsSpan().SequenceEqual(path))
                return AnalysisEntry.Unavailable(entry.RelativeName, entry.RawName, entry.NameEncoding,
                    AnalysisKind.Directory, MeasurementState.Excluded, IssueCode);
        }
        return entry;
    }
}
