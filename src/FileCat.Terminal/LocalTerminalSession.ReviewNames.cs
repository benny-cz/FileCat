using System.Runtime.CompilerServices;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Names on review pages (H-12, M-66). A destructive or undo review must let its items be told apart:
/// <list type="bullet">
/// <item>each name keeps its end, cut in the middle with '…' (<see cref="TerminalText.ReviewCell"/>);</item>
/// <item>names that differ only in Unicode normalization show their code points (<c>caf\u{E9}</c>, <c>cafe\u{301}</c>);</item>
/// <item>rows that would still read the same on screen are marked, and F3 shows every name in full;</item>
/// <item>on a destructive review, a name whose UTS #39 skeleton equals another name's in its folder is flagged.</item>
/// </list>
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>
    /// One row of a review's list: what comes before the name, the raw name or path, and what follows it. A before and
    /// after row (an undo's move back) has a second name after <see cref="Arrow"/>; a row without a name is plain text.
    /// </summary>
    private readonly record struct ReviewItem(string Prefix, string? Name, string Suffix = "", bool IsPath = false,
        string? LooksLike = null, string? Target = null, string Arrow = " -> ", TerminalText.PathStyle? Style = null);

    /// <summary>The most entries of one folder a look-alike check reads: a larger folder is checked against its first ones.</summary>
    private const int LookAlikeNeighbours = 200_000;

    private static string ReviewShown(string value, bool isPath, TerminalText.PathStyle? style, bool twin) => isPath
        ? TerminalText.PathEvidence(value, style ?? TerminalText.LocalPathStyle, twin)
        : TerminalText.NameEvidence(value, twin);

    /// <summary>
    /// The rows of a review's list, each at most <paramref name="width"/> cells: names keep their ends, the suffix gives
    /// way first. <paramref name="twins"/> holds the names or paths that differ from another only in normalization. Rows
    /// that still read alike, judged on their visible cells, start with '≈' instead of a space: <paramref name="alike"/>
    /// says so.
    /// </summary>
    private static string[] ReviewRows(IReadOnlyList<ReviewItem> items, int width, IReadOnlySet<string> twins, out bool alike) =>
        ReviewRows(items, width, twins, out alike, out _);

    /// <param name="cut">Whether any name lost its middle, so that only F3 shows it whole.</param>
    private static string[] ReviewRows(IReadOnlyList<ReviewItem> items, int width, IReadOnlySet<string> twins, out bool alike,
        out bool cut)
    {
        cut = false;
        var rows = new string[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Name is null) { rows[i] = TerminalText.Cell(item.Prefix + item.Suffix, width); continue; }
            string name = ReviewShown(item.Name, item.IsPath, item.Style, twins.Contains(item.Name));
            string suffix = item.LooksLike is { } other
                ? "  LOOKS LIKE " + TerminalText.NameEvidence(other) + item.Suffix : item.Suffix;
            int prefixCells = TerminalText.Width(item.Prefix), suffixCells = TerminalText.Width(suffix);
            int room = width - prefixCells - suffixCells;
            string body;
            if (item.Target is { } target)
            {
                string after = ReviewShown(target, item.IsPath, item.Style, twins.Contains(target));
                int arrowCells = TerminalText.Width(item.Arrow);
                int nameCells = TerminalText.Width(name), afterCells = TerminalText.Width(after);
                // The two names keep at least two thirds of the row between them, each its own end.
                int both = Math.Max(room, Math.Min(nameCells + afterCells + arrowCells,
                    Math.Max(34, (width - prefixCells) * 2 / 3))) - arrowCells;
                int half = both / 2;
                int nameRoom = nameCells <= half ? nameCells : afterCells <= both - half ? both - afterCells : half;
                cut |= nameRoom < nameCells || both - nameRoom < afterCells;
                body = TerminalText.ReviewCell(name, Math.Max(1, nameRoom)) + item.Arrow +
                    TerminalText.ReviewCell(after, Math.Max(1, both - nameRoom));
            }
            else
            {
                // The name keeps at least half the row (and 16 cells); the suffix is cut before the name is.
                int least = Math.Min(TerminalText.Width(name), Math.Max(16, (width - prefixCells) / 2));
                cut |= Math.Max(room, least) < TerminalText.Width(name);
                body = TerminalText.ReviewCell(name, Math.Max(1, Math.Max(room, least)));
            }
            rows[i] = TerminalText.Cell(item.Prefix + body + suffix, width);
        }
        alike = MarkAlikeRows(rows, items.Select(item => item.Prefix + "\0" + item.Name + "\0" + item.Target).ToArray());
        return rows;
    }

    /// <summary>
    /// Marks the rows that read the same on screen, judged on their visible cells alone (the terminal shows every cell in
    /// NFC), but stand for different items; true when any do.
    /// </summary>
    private static bool MarkAlikeRows(string[] rows, IReadOnlyList<string> keys)
    {
        bool alike = false;
        var shown = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rows.Length; i++)
        {
            string visible = TerminalText.Composed(rows[i].TrimEnd());
            if (!shown.TryGetValue(visible, out int first)) { shown.Add(visible, i); continue; }
            if (string.Equals(keys[first], keys[i], StringComparison.Ordinal)) continue;
            alike = true;
            rows[first] = MarkAlike(rows[first]);
            rows[i] = MarkAlike(rows[i]);
        }
        return alike;
    }

    // One cell, as the row it marks counts it: '~' where FileCat's glyphs are ASCII, '≈' drawing wide there (M-66).
    private static string AlikeMark => TerminalText.NarrowGlyphs ? "~" : "≈";

    private static string MarkAlike(string row) =>
        row.StartsWith(AlikeMark, StringComparison.Ordinal) ? row : AlikeMark + (row.Length > 0 ? row[1..] : "");

    /// <summary>The note a review shows when some of its rows read alike.</summary>
    private string AlikeNote => FitKeys(_width,
        $"Names marked {AlikeMark} differ beyond the visible part; F3 shows them in full.",
        $"{AlikeMark} names differ beyond what shows; F3 shows them in full.");

    /// <summary>The note a review shows when a name lost its middle.</summary>
    private string CutNote => FitKeys(_width,
        $"Names cut in the middle ({TerminalText.CutMark}) keep their ends; F3 shows them in full.",
        "F3 shows the names cut in the middle in full.");

    /// <summary>The note under a review's list: alike rows first, then cut names; null when every name shows whole.</summary>
    private string? ListNote(bool alike, bool cut) => alike ? AlikeNote : cut ? CutNote : null;

    /// <summary>
    /// Where a review list starts and how many item rows it draws (H-12): all of <paramref name="height"/>, or one fewer
    /// where the rows that would show need the note on the list's last row. The start is clamped against the rows drawn,
    /// so scrolling always reaches the last item, and paging moves by the rows drawn. <paramref name="layOut"/> builds the
    /// rows from a start for a number of rows and says whether they need the note.
    /// </summary>
    private static (int Start, int Rows) ScrollReviewList(int count, int height, int offset, Func<int, int, bool> layOut)
    {
        for (int rows = Math.Max(1, height); ; rows--)
        {
            int start = Math.Clamp(offset, 0, Math.Max(0, count - rows));
            if (!layOut(start, rows) || rows < height || rows == 1) return (start, rows);
        }
    }

    // The full names of a review's items (F3), an overlay above the review; a page's whole message uses it too (M-53).
    private string _fullNamesTitle = "";
    private string _fullNamesKind = "FULL NAMES";
    private bool _fullNamesWords;
    private IReadOnlyList<string> _fullNames = [];
    private int _fullNamesOffset;

    private void OpenFullNames(string title, IEnumerable<string> lines) => OpenFullText(title, "FULL NAMES", lines, words: false);

    /// <summary>A page's whole message for F3 (M-53), wrapped at words where the page had to cut it.</summary>
    private void OpenFullMessage(string title, string message) => OpenFullText(title, "FULL MESSAGE", [message], words: true);

    private void OpenFullText(string title, string kind, IEnumerable<string> lines, bool words)
    {
        _fullNamesTitle = title;
        _fullNamesKind = kind;
        _fullNamesWords = words;
        _fullNames = lines.ToArray();
        _fullNamesOffset = 0;
        PushOverlay(Page.FullNames);
    }

    /// <summary>One item of a review in full for F3: its path or name, the form of a normalization twin, its look-alike.</summary>
    private static string FullNameLine(string value, bool isPath, bool twin, string? looksLike, TerminalText.PathStyle? style = null)
    {
        string leaf = isPath ? LeafName(value) : value;
        return ReviewShown(value, isPath, style, twin) + (twin ? " " + TerminalText.NormalizationFormName(leaf) : "") +
            (looksLike is { } other ? "  LOOKS LIKE " + TerminalText.NameEvidence(other) : "");
    }

    private void FullNamesKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        int page = Math.Max(1, _height - 4);
        switch (key.Key)
        {
            // Esc and F3 are the person's own way back to the page that opened this: it keeps its typed word and asks
            // nothing (M-56). Enter, a review's own submitting key, may still repeat onto it, so it returns as an overlay
            // does: the word is cleared and the review asks first (C-01).
            case "Escape" or "F3": PopEntry(chosen: true); return;
            case "Enter": PopEntry(); return;
            case "Up": _fullNamesOffset = Math.Max(0, _fullNamesOffset - 1); return;
            case "Down": _fullNamesOffset++; return;
            case "PageUp": _fullNamesOffset = Math.Max(0, _fullNamesOffset - page); return;
            case "PageDown": _fullNamesOffset += page; return;
            case "Home": _fullNamesOffset = 0; return;
            case "End": _fullNamesOffset = int.MaxValue; return;
        }
    }

    private void DrawFullNames(TerminalFrame frame)
    {
        frame.Put(0, 0, "=^.^=  " + _fullNamesTitle + " / " + _fullNamesKind, true, limit: _width, tone: FrameTone.Accent);
        var lines = new List<string>();
        foreach (string item in _fullNames)
            lines.AddRange(_fullNamesWords ? TerminalText.WordWrap(item, Math.Max(1, _width - 1))
                : TerminalText.Wrap(item, Math.Max(1, _width - 1)));
        int rows = Math.Max(1, _height - 4);
        _fullNamesOffset = Math.Clamp(_fullNamesOffset, 0, Math.Max(0, lines.Count - rows));
        for (int i = 0; i < rows && _fullNamesOffset + i < lines.Count; i++)
            frame.Put(2 + i, 0, lines[_fullNamesOffset + i], limit: _width);
        frame.Put(_height - 2, 0, $"Lines {UiCount(Math.Min(lines.Count, _fullNamesOffset + 1))}-" +
            $"{UiCount(Math.Min(lines.Count, _fullNamesOffset + rows))} of {UiCount(lines.Count)}", tone: FrameTone.Muted);
        // Full names are a review's; a whole message (M-53) may be a page's in any stage, a refusal or a password among them.
        frame.Put(_height - 1, 0, _fullNamesWords ? "Up/Down PgUp/PgDn Scroll   Esc Back"
            : "Up/Down PgUp/PgDn Scroll   Esc Back to the review", tone: FrameTone.Accent);
    }

    private static string LeafName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    /// <summary>
    /// Per listing store: the names that differ from another of its names only in normalization (M-66), by C-02's
    /// canonical key.
    /// </summary>
    private sealed class ListingTwins
    {
        internal EntryStore? Store;
        internal int Seen;
        /// <summary>Each canonical form of a non-ASCII name, with the first name seen in that form.</summary>
        internal readonly Dictionary<string, string> FirstByForm = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Twins = new(StringComparer.Ordinal);
    }

    private readonly ConditionalWeakTable<ListingModel, ListingTwins> _listingTwins = new();

    /// <summary>
    /// Whether <paramref name="name"/> has a twin in <paramref name="listing"/> that differs only in Unicode normalization
    /// (M-66): the terminal draws both in NFC, so both show their code points instead. Each entry is read once, as it
    /// arrives. An ASCII name is its own canonical form, so only non-ASCII names are kept; one whose form is ASCII (the
    /// Kelvin sign's "K") is looked up among the names already listed, and a later ASCII name finds its form.
    /// </summary>
    private bool IsNormalizationTwin(ListingModel listing, string name)
    {
        var twins = _listingTwins.GetValue(listing, _ => new ListingTwins());
        var store = listing.Store;
        if (!ReferenceEquals(twins.Store, store))
        {
            twins.Store = store;
            twins.Seen = 0;
            twins.FirstByForm.Clear();
            twins.Twins.Clear();
        }
        for (int count = store.Count; twins.Seen < count; twins.Seen++)
        {
            var entry = store[twins.Seen];
            if (entry.Kind == EntryKind.Parent || entry.Name is not { Length: > 0 } raw) continue;
            if (Ascii.IsValid(raw))
            {
                if (twins.FirstByForm.TryGetValue(raw, out string? composedToIt)) { twins.Twins.Add(raw); twins.Twins.Add(composedToIt); }
                continue;
            }
            string form = NameKeys.Canonical(raw);
            if (twins.FirstByForm.TryGetValue(form, out string? first))
            {
                if (!string.Equals(first, raw, StringComparison.Ordinal)) { twins.Twins.Add(first); twins.Twins.Add(raw); }
                continue;
            }
            twins.FirstByForm.Add(form, raw);
            if (Ascii.IsValid(form) && listing.FindStoreIndex(form) >= 0) { twins.Twins.Add(form); twins.Twins.Add(raw); }
        }
        return twins.Twins.Contains(name);
    }

    /// <summary>
    /// The names among <paramref name="items"/> whose UTS #39 skeleton equals that of another entry in the same folder,
    /// listed or not (<paramref name="neighbours"/>), and that other name: such a name is flagged on a destructive review.
    /// </summary>
    private static Dictionary<string, string> LookAlikes(IEnumerable<string> items, IEnumerable<string> neighbours)
    {
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string item in items) wanted.TryAdd(item, TerminalConfusables.Skeleton(item));
        var skeletons = new HashSet<string>(wanted.Values, StringComparer.Ordinal);
        var bySkeleton = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string name in neighbours)
        {
            string skeleton = TerminalConfusables.Skeleton(name);
            if (!skeletons.Contains(skeleton)) continue;
            if (!bySkeleton.TryGetValue(skeleton, out var names)) bySkeleton[skeleton] = names = [];
            if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
        }
        var flagged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (item, skeleton) in wanted)
            if (bySkeleton.TryGetValue(skeleton, out var names) &&
                names.FirstOrDefault(name => !string.Equals(name, item, StringComparison.Ordinal)) is { } other)
                flagged[item] = other;
        return flagged;
    }

    /// <summary>
    /// Off the owner loop: each local path's name against every entry of its folder, listed or not (H-12). A Cyrillic
    /// look-alike of "paypal.txt" beside the real one is flagged before anything is deleted. <paramref name="found"/> runs
    /// on the owner loop with each flagged path and the name it looks like; a folder that cannot be read adds no flags.
    /// </summary>
    private void FindLocalLookAlikes(IReadOnlyList<string> paths, Action<Dictionary<string, string>> found)
    {
        string[] copy = [.. paths];
        _ = Task.Factory.StartNew(() =>
        {
            var flagged = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var folder in copy.GroupBy(path => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? "",
                StringComparer.Ordinal))
            {
                if (folder.Key.Length == 0) continue;
                List<string> neighbours;
                try { neighbours = Directory.EnumerateFileSystemEntries(folder.Key).Take(LookAlikeNeighbours).Select(LeafName).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
                var byName = LookAlikes(folder.Select(LeafName), neighbours);
                foreach (string path in folder)
                    if (byName.TryGetValue(LeafName(path), out string? other)) flagged[path] = other;
            }
            _owner.TryPost(() => found(flagged));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Off the owner loop: names against the other names of one listed folder (a server folder's listing).</summary>
    private void FindListedLookAlikes(IReadOnlyList<string> names, IReadOnlyList<string> neighbours,
        Action<Dictionary<string, string>> found)
    {
        string[] items = [.. names], others = [.. neighbours];
        _ = Task.Factory.StartNew(() =>
        {
            var flagged = LookAlikes(items, others);
            _owner.TryPost(() => found(flagged));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
