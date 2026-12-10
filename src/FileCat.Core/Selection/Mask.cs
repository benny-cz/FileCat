using System.Text;
using System.Text.RegularExpressions;

namespace FileCat.Core.Selection;

/// <summary>
/// The one mask language shared by selection, quick filter, search, copy filters, and compare (§11):
/// <c>;</c> or <c>,</c> separate masks, <c>|</c> starts exclusions, <c>/…/</c> (optionally <c>/…/i</c>) is a
/// regular expression, quotes protect separators, <c>**</c> spans directories in path matching, and a
/// trailing <c>\</c> or <c>/</c> restricts a mask to directories. <c>@name</c> stands for a saved filter and matches
/// exactly what it matches (its own exclusions included); <c>|@name</c> excludes those items. Name matching is
/// case-insensitive.
/// </summary>
public sealed partial class Mask
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private readonly MaskPart[] _include;
    private readonly MaskPart[] _exclude;

    private Mask(string text, MaskPart[] include, MaskPart[] exclude)
    {
        Text = text;
        _include = include;
        _exclude = exclude;
    }

    public string Text { get; }

    /// <summary>True when the mask matches every name ("*", "*.*", or empty).</summary>
    public bool IsMatchAll => _exclude.Length == 0 && (_include.Length == 0 || _include.Any(p => p.IsMatchAll));

    /// <summary>Set when a regular expression timed out; such names were treated as non-matches.</summary>
    public bool RegexTimedOut { get; private set; }

    public static Mask All { get; } = new("*", [], []);

    /// <summary>Resolves <c>@name</c> to a saved filter's mask text, or null when there is none (set by the app).</summary>
    public static Func<string, string?>? SavedFilters { get; set; }

    public static bool TryParse(string? text, out Mask mask, out string? error) => TryParse(text, false, SavedFilters, out mask, out error);

    /// <summary>Parses with an explicit saved-filter resolver, without replacing the process-wide default.</summary>
    public static bool TryParse(string? text, Func<string, string?>? savedFilters, out Mask mask, out string? error) =>
        TryParse(text, false, savedFilters, out mask, out error);

    /// <param name="plainMeansContains">
    /// Find's rule, as in Salamander: a mask without <c>*</c>, <c>?</c>, or <c>.</c> (and not quoted) matches the names
    /// that contain it, so <c>report</c> finds <c>Q3 report.pdf</c>.
    /// </param>
    public static bool TryParse(string? text, bool plainMeansContains, out Mask mask, out string? error) =>
        TryParse(text, plainMeansContains, SavedFilters, out mask, out error);

    private static bool TryParse(string? text, bool plainMeansContains, Func<string, string?>? savedFilters, out Mask mask, out string? error)
    {
        error = null;
        try
        {
            mask = ParseAt(text ?? string.Empty, 0, plainMeansContains, savedFilters);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            mask = All;
            return false;
        }
    }

    private static Mask ParseAt(string text, int depth, bool plainMeansContains, Func<string, string?>? savedFilters)
    {
        var (inc, exc) = SplitTopLevel(text);
        return new Mask(text, inc.Select(t => ParsePart(t, depth, plainMeansContains, savedFilters)).ToArray(),
            exc.Select(t => ParsePart(t, depth, plainMeansContains, savedFilters)).ToArray());
    }

    /// <summary>A saved-filter name: <c>@</c> followed by a name without wildcards (<c>@*.txt</c> stays a glob).</summary>
    private static bool IsSavedFilterReference(string token) =>
        token.Length > 1 && token[0] == '@' && token.AsSpan(1).IndexOfAny('*', '?') < 0;

    public static Mask Parse(string text) =>
        TryParse(text, out var m, out var error) ? m : throw new FormatException(error);

    /// <summary>Matches a single item name.</summary>
    public bool IsMatch(string name, bool isDirectory = false) => IsMatch(name.AsSpan(), isDirectory);

    /// <summary>Whether a part of the mask is for folders only (it ends in \ or /).</summary>
    public bool NamesFolders => _include.Any(p => p.DirectoriesOnly) || _exclude.Any(p => p.DirectoriesOnly);

    /// <summary>
    /// Whether a panel filtered by this mask shows an item: a file when it matches; a folder always, as in Salamander
    /// and Total Commander (the way on stays open), unless the mask names folders itself.
    /// </summary>
    public bool Shows(ReadOnlySpan<char> name, bool isFolder) => isFolder ? !NamesFolders || IsMatch(name, true) : IsMatch(name, false);

    /// <summary>Matches a single item name in place (spilled listings are matched without building strings).</summary>
    public bool IsMatch(ReadOnlySpan<char> name, bool isDirectory = false)
    {
        bool included = _include.Length == 0 || AnyName(_include, name, isDirectory);
        return included && !AnyName(_exclude, name, isDirectory);
    }

    private bool AnyName(MaskPart[] parts, ReadOnlySpan<char> name, bool isDirectory)
    {
        foreach (var p in parts)
        {
            if (p.DirectoriesOnly && !isDirectory) continue;
            try
            {
                if (p.IsNameMatch(name, isDirectory)) return true;
                if (p.Nested is { RegexTimedOut: true }) RegexTimedOut = true;
            }
            catch (RegexMatchTimeoutException)
            {
                RegexTimedOut = true;
            }
        }
        return false;
    }

    /// <summary>Matches a relative path ("src/app/x.cs") so that <c>**</c> spans directories.</summary>
    public bool IsMatchPath(string relativePath, bool isDirectory = false)
    {
        var normalized = relativePath.Replace('\\', '/');
        bool included = _include.Length == 0 || Any(_include, normalized, isDirectory, pathMode: true);
        return included && !Any(_exclude, normalized, isDirectory, pathMode: true);
    }

    private bool Any(MaskPart[] parts, string value, bool isDirectory, bool pathMode)
    {
        foreach (var p in parts)
        {
            if (p.DirectoriesOnly && !isDirectory) continue;
            try
            {
                if (p.IsMatch(value, pathMode, isDirectory)) return true;
                if (p.Nested is { RegexTimedOut: true }) RegexTimedOut = true;
            }
            catch (RegexMatchTimeoutException)
            {
                RegexTimedOut = true;
            }
        }
        return false;
    }

    public override string ToString() => Text;

    private static (List<string> Include, List<string> Exclude) SplitTopLevel(string text)
    {
        var include = new List<string>();
        var exclude = new List<string>();
        var current = include;
        var sb = new StringBuilder();
        bool inQuotes = false, inRegex = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inRegex)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < text.Length) sb.Append(text[++i]);
                else if (c == '/') inRegex = false;
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                sb.Append(c);
                continue;
            }
            if (!inQuotes && c == '/' && sb.ToString().Trim().Length == 0)
            {
                inRegex = true;
                sb.Append(c);
                continue;
            }
            if (!inQuotes && (c == ';' || c == ','))
            {
                Flush(sb, current);
                continue;
            }
            if (!inQuotes && c == '|' && ReferenceEquals(current, include))
            {
                Flush(sb, current);
                current = exclude;
                continue;
            }
            sb.Append(c);
        }
        if (inQuotes) throw new ArgumentException("Unclosed quote in mask.");
        if (inRegex) throw new ArgumentException("Unclosed regular expression in mask.");
        Flush(sb, current);
        return (include, exclude);

        static void Flush(StringBuilder sb, List<string> list)
        {
            var s = sb.ToString().Trim();
            if (s.Length > 0) list.Add(s);
            sb.Clear();
        }
    }

    private static MaskPart ParsePart(string token, int depth, bool plainMeansContains, Func<string, string?>? savedFilters)
    {
        if (IsSavedFilterReference(token))
        {
            var name = token[1..];
            if (depth >= 8) throw new ArgumentException($"Saved filters refer to each other in a loop (at \"@{name}\").");
            var text = savedFilters?.Invoke(name) ?? throw new ArgumentException($"There is no saved filter named \"{name}\".");
            return new MaskPart(null, null, false) { Nested = ParseAt(text, depth + 1, false, savedFilters) };
        }
        if (token.Length >= 2 && token[0] == '/')
        {
            int close = token.LastIndexOf('/');
            if (close > 0)
            {
                var flags = token[(close + 1)..];
                if (flags.All(f => f is 'i' or 'I'))
                {
                    var options = RegexOptions.CultureInvariant | (flags.Length > 0 ? RegexOptions.IgnoreCase : 0);
                    return new MaskPart(null, new Regex(token[1..close], options, RegexTimeout), false);
                }
            }
        }
        bool quoted = token.Length >= 2 && token[0] == '"' && token[^1] == '"';
        var glob = quoted ? token[1..^1] : token.Replace("\"", "");
        bool dirOnly = glob.Length > 1 && (glob.EndsWith('\\') || glob.EndsWith('/'));
        if (dirOnly) glob = glob[..^1];
        if (plainMeansContains && !quoted && glob.IndexOfAny(['*', '?', '.']) < 0) glob = "*" + glob + "*";
        if (glob == "*.*") glob = "*";
        return new MaskPart(glob, null, dirOnly);
    }

    private sealed class MaskPart(string? glob, Regex? regex, bool directoriesOnly)
    {
        private Regex? _pathRegex;

        public string? Glob => glob;
        public Regex? Expression => regex;

        public bool DirectoriesOnly { get; } = directoriesOnly;

        /// <summary>A saved filter this part stands for.</summary>
        public Mask? Nested { get; init; }

        public bool IsMatchAll => Nested?.IsMatchAll ?? glob == "*" && !DirectoriesOnly;

        private string? _nameGlob;

        public bool IsNameMatch(ReadOnlySpan<char> name, bool isDirectory)
        {
            if (Nested is { } nested) return nested.IsMatch(name, isDirectory);
            if (regex is not null) return regex.IsMatch(name);
            var g = glob!;
            if (g == "*.") return !name.Contains('.');
            return Wildcard.IsMatch(name, _nameGlob ??= g.Replace("**", "*"));
        }

        public bool IsMatch(string value, bool pathMode, bool isDirectory)
        {
            if (Nested is { } nested) return pathMode ? nested.IsMatchPath(value, isDirectory) : nested.IsMatch(value.AsSpan(), isDirectory);
            if (!pathMode) return IsNameMatch(value, isDirectory);
            if (regex is not null) return regex.IsMatch(value);
            var g = glob!;
            // A mask without a separator matches the last path segment, like a name mask.
            if (!g.Contains('/') && !g.Contains('\\'))
            {
                int slash = value.LastIndexOf('/');
                return Wildcard.IsMatch(slash >= 0 ? value[(slash + 1)..] : value, g.Replace("**", "*"));
            }
            _pathRegex ??= Wildcard.ToPathRegex(g.Replace('\\', '/'), RegexTimeout);
            return _pathRegex.IsMatch(value);
        }
    }
}

/// <summary>Case-insensitive wildcard matching: <c>*</c> any run, <c>?</c> one character.</summary>
public static class Wildcard
{
    /// <summary>Linear-time greedy matcher with single-star backtracking (names never contain separators here).</summary>
    public static bool IsMatch(string text, string pattern) => IsMatch(text.AsSpan(), pattern);

    /// <summary>
    /// Span form of <see cref="IsMatch(string, string)"/>. Keep the allocation-free common path, then allow
    /// canonically equivalent Unicode spellings (notably macOS decomposed filenames) to match the same glob.
    /// </summary>
    public static bool IsMatch(ReadOnlySpan<char> text, string pattern)
    {
        if (MatchRaw(text, pattern)) return true;
        if (!HasNonAscii(text) || !HasNonAscii(pattern)) return false;

        try
        {
            string normalizedText = text.ToString().Normalize(NormalizationForm.FormC);
            string normalizedPattern = pattern.Normalize(NormalizationForm.FormC);
            if (normalizedText.AsSpan().SequenceEqual(text) && normalizedPattern == pattern) return false;
            return MatchRaw(normalizedText, normalizedPattern);
        }
        catch (ArgumentException)
        {
            // An invalid UTF-16 name or mask cannot gain a match through normalization.
            return false;
        }
    }

    private static bool MatchRaw(ReadOnlySpan<char> text, string pattern) =>
        pattern.Contains('?') ? IsBacktrackingMatch(text, pattern) : IsStarMatch(text, pattern);

    private static bool HasNonAscii(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (c > 0x7f) return true;
        return false;
    }

    /// <summary>The general matcher (any mix of <c>*</c> and <c>?</c>).</summary>
    internal static bool IsBacktrackingMatch(ReadOnlySpan<char> text, string pattern)
    {
        int t = 0, p = 0, starP = -1, starT = -1;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                starP = ++p;
                starT = t;
                continue;
            }
            if (p < pattern.Length && (pattern[p] == '?' || CharEq(pattern[p], text[t])))
            {
                p++;
                t++;
                continue;
            }
            if (starP >= 0)
            {
                t = ++starT;
                p = starP;
                continue;
            }
            return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>
    /// Star-only patterns (almost every mask): the literal runs between stars are found left to right with vectorized
    /// ordinal-ignore-case searches, the same case folding as the general matcher. Masking a million names stays fast.
    /// </summary>
    internal static bool IsStarMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        int star = pattern.IndexOf('*');
        if (star < 0) return text.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        var head = pattern[..star];
        if (!text.StartsWith(head, StringComparison.OrdinalIgnoreCase)) return false;
        int lastStar = pattern.LastIndexOf('*');
        var tail = pattern[(lastStar + 1)..];
        if (text.Length - head.Length < tail.Length || !text.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) return false;
        var middle = text[head.Length..(text.Length - tail.Length)];
        var rest = lastStar > star ? pattern[(star + 1)..lastStar] : ReadOnlySpan<char>.Empty;
        while (!rest.IsEmpty)
        {
            int next = rest.IndexOf('*');
            var segment = next < 0 ? rest : rest[..next];
            rest = next < 0 ? ReadOnlySpan<char>.Empty : rest[(next + 1)..];
            if (segment.IsEmpty) continue;
            int at = middle.IndexOf(segment, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            middle = middle[(at + segment.Length)..];
        }
        return true;
    }

    /// <summary>
    /// Path glob to regex: <c>**/</c> spans zero or more directories, <c>**</c> anything, <c>*</c> and <c>?</c>
    /// stay within one segment.
    /// </summary>
    public static Regex ToPathRegex(string glob, TimeSpan timeout)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                bool slash = i + 2 < glob.Length && glob[i + 2] == '/';
                sb.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*') sb.Append("[^/]*");
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout);
    }

    private static bool CharEq(char a, char b) =>
        a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
}
