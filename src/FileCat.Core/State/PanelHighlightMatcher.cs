using System.Buffers;
using System.Text;
using FileCat.Core.Compare;
using FileCat.Core.Resources;

namespace FileCat.Core.State;

/// <summary>
/// Applies the first enabled user rule to captured file-list metadata. A missing folder name rule makes name-based
/// conditions inapplicable; it never guesses case behavior or reads an item to complete its attributes.
/// </summary>
public sealed class PanelHighlightMatcher
{
    private const int MaxNameCodeUnits = 1024;
    private const int MaxNormalizedCodeUnits = 4096;
    private readonly NameKey? _nameKey;
    private readonly Compiled[] _rules;

    private sealed record Compiled(PanelHighlightRule Rule, int Index, string? Glob, string? Extension);

    /// <param name="rules">Already validated, bounded appearance rules, in their saved order.</param>
    /// <param name="nameKey">The current folder's observed name rule, or null until that rule is known.</param>
    public PanelHighlightMatcher(IReadOnlyList<PanelHighlightRule> rules, NameKey? nameKey)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count > AppearanceCustomizationPolicy.MaxRules)
            throw new ArgumentOutOfRangeException(nameof(rules));
        _nameKey = nameKey;
        _rules = rules.Select((rule, index) => new { rule, index }).Where(item => item.rule.Enabled)
            .Select(item => new Compiled(item.rule, item.index,
            item.rule.Glob.Length == 0 || nameKey is null ? null : NameKeys.Of(nameKey.Value, item.rule.Glob),
            item.rule.Extension.Length == 0 || nameKey is null ? null : NameKeys.Of(nameKey.Value, item.rule.Extension)))
            .ToArray();
    }

    public PanelHighlightRule? FirstMatch(in EntryData entry) => FirstMatchWithIndex(entry)?.Rule;

    public (PanelHighlightRule Rule, int Index)? FirstMatchWithIndex(in EntryData entry)
    {
        if (entry.Kind is not (EntryKind.File or EntryKind.Directory) || entry.Name.Length > MaxNameCodeUnits)
            return null;
        string? normalizedName = null;
        foreach (var compiled in _rules)
        {
            var rule = compiled.Rule;
            if (rule.Kind == "File" && entry.Kind != EntryKind.File ||
                rule.Kind == "Folder" && entry.Kind != EntryKind.Directory ||
                !AttributeMatches(rule.Attribute, entry.Flags)) continue;
            if (rule.Glob.Length > 0 || rule.Extension.Length > 0)
            {
                if (_nameKey is null) continue;
                normalizedName ??= NameKeys.Of(_nameKey.Value, entry.Name);
                if (normalizedName.Length > MaxNormalizedCodeUnits) return null;
                if (compiled.Glob is { } glob && !GlobMatches(normalizedName, glob)) continue;
                if (compiled.Extension is { } extension &&
                    (entry.Kind != EntryKind.File || !normalizedName.EndsWith(extension, StringComparison.Ordinal))) continue;
            }
            return (rule, compiled.Index);
        }
        return null;
    }

    private static bool AttributeMatches(string attribute, EntryFlags flags) => attribute switch
    {
        "None" => true,
        "Compressed" => (flags & EntryFlags.Compressed) != 0,
        "Encrypted" => (flags & EntryFlags.Encrypted) != 0,
        "Hidden" => (flags & EntryFlags.Hidden) != 0,
        "System" => (flags & EntryFlags.System) != 0,
        "Link" => (flags & EntryFlags.Link) != 0,
        _ => false,
    };

    // Greedy bounded glob. '?' consumes one Unicode scalar, including a supplementary character; '*' consumes a run.
    // The policy bounds the pattern, and names above the cap cannot enter this matcher.
    private static bool GlobMatches(string name, string pattern)
    {
        int ni = 0, pi = 0, lastStarPattern = -1, afterStarName = -1;
        while (ni < name.Length)
        {
            if (pi < pattern.Length && pattern[pi] == '*')
            {
                lastStarPattern = ++pi;
                afterStarName = ni;
                continue;
            }
            int current = ScalarAt(name, ni, out int nameUnits);
            if (pi < pattern.Length)
            {
                int wanted = ScalarAt(pattern, pi, out int patternUnits);
                if (wanted == '?' || wanted == current)
                {
                    ni += nameUnits;
                    pi += patternUnits;
                    continue;
                }
            }
            if (lastStarPattern < 0) return false;
            if (afterStarName >= name.Length) return false;
            _ = ScalarAt(name, afterStarName, out int advance);
            afterStarName += advance;
            ni = afterStarName;
            pi = lastStarPattern;
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static int ScalarAt(string text, int index, out int units)
    {
        if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out units) == OperationStatus.Done)
            return rune.Value;
        units = 1;
        return text[index];
    }
}
