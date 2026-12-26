using System.Globalization;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

/// <summary>
/// Quick view (L-68): Q shows the ACTIVE panel's focused item in the TARGET panel's place, following the focus: a file's
/// first lines as text, a binary file's first bytes in hex, a folder's counts and first names, a link's target. It reads
/// local items only, off the terminal loop on the item's device lane, never follows a link, and reads at most 32 KiB of a
/// file; Q again or Esc gives the TARGET listing back. The TARGET folder stays the destination of F5 and F6 meanwhile.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int QuickViewBytes = 32 * 1024;
    private const int QuickViewNames = 10_000;

    private bool _quickView;

    /// <summary>What the quick view shows for one item: its key (the item as listed), a title, a facts line and rows.</summary>
    private sealed record QuickViewContent([property: Technical] string Key, LocalizedText Title, LocalizedText Facts, IReadOnlyList<(string Text, FrameTone Tone)> Lines);

    private QuickViewContent? _quickContent;
    private string? _quickKey;
    private CancellationTokenSource? _quickStop;

    /// <summary>For tests: whether the quick view is on.</summary>
    internal bool QuickViewForTests => _quickView;

    /// <summary>Q on the panels, or the shared Quick view command: shows or hides the quick view (L-68).</summary>
    private void ToggleQuickView()
    {
        if (_quickView)
        {
            CloseQuickView();
            _status = ViewersMsg.QuickViewClosedTargetPanelShowsText;
            return;
        }
        if (_width < 80 || _height < 24)
        {
            _status = ViewersMsg.QuickViewTakesTargetPanelsPlaceText;
            return;
        }
        _quickView = true;
        _status = CommandLineOn ? ViewersMsg.QuickViewOpenedPlainText() : ViewersMsg.QuickViewOpenedText();
    }

    private void CloseQuickView()
    {
        _quickView = false;
        CancelWork(_quickStop);
        _quickStop = null;
        _quickKey = null;
        _quickContent = null;
    }

    /// <summary>The focused item as listed: a new key starts a new read.</summary>
    private static string QuickViewKey(ListingModel listing, in EntryData entry) =>
        string.Join('\0', listing.Location?.ToString() ?? "", entry.Name, entry.Kind.ToString(),
            entry.Size.ToString(CultureInfo.InvariantCulture), entry.Modified.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Draws the quick view in the TARGET panel's region (columns <paramref name="x"/> to <paramref name="x"/> +
    /// <paramref name="width"/>, rows above <paramref name="bottom"/>), starting a read when the focused item changed.
    /// </summary>
    private void DrawQuickView(TerminalFrame frame, int x, int width, int bottom)
    {
        var listing = Active;
        LocalizedText title, facts;
        IReadOnlyList<(string Text, FrameTone Tone)> lines = [];
        if (!listing.TryGetFocused(out var entry) || entry.Kind == EntryKind.Parent)
        {
            _quickKey = null;
            title = ViewersMsg.QuickViewText;
            facts = ViewersMsg.FocusItemActivePanelText;
        }
        else
        {
            string key = QuickViewKey(listing, entry);
            if (key != _quickKey) StartQuickView(listing, entry, key);
            if (_quickContent is { } content && content.Key == key)
                (title, facts, lines) = (content.Title, content.Facts, content.Lines);
            else (title, facts) = (QuickViewTitle(entry.Name), ViewersMsg.QuickViewReadingText);
        }
        frame.Put(0, x, title, limit: width, tone: FrameTone.Target);
        frame.Put(1, x, facts, limit: width, tone: FrameTone.Muted);
        frame.PutRule(2, x, width);
        for (int i = 0; i < lines.Count && 3 + i < bottom; i++)
            frame.Put(3 + i, x, TerminalText.Cell(lines[i].Text, width), limit: width, tone: lines[i].Tone);
    }

    private static LocalizedText QuickViewTitle(string name) => Fmt.Gap(ViewersMsg.QuickViewText, TerminalEvidence.Name(name));

    private void StartQuickView(ListingModel listing, in EntryData entry, string key)
    {
        CancelWork(_quickStop);
        _quickStop = null;
        _quickKey = key;
        _quickContent = null;
        var title = QuickViewTitle(entry.Name);
        // Only local items are read here; a server's, a device's or an archive's item is viewed with F3.
        if (listing.Location is not { IsFileSystem: true } location || InArchive(listing))
        {
            _quickContent = new(key, title, ViewersMsg.QuickViewReadsLocalFilesFoldersText(), []);
            return;
        }
        if (entry.Has(EntryFlags.Link))
        {
            var target = FactsFor(listing, entry)?.LinkTarget is { } linked ? TerminalEvidence.Path(linked) : ViewersMsg.TargetNotReadYetText;
            _quickContent = new(key, title, ViewersMsg.LinkNotFollowedText(target), []);
            return;
        }
        if (entry.Has(EntryFlags.Offline | EntryFlags.Unavailable | EntryFlags.Protected))
        {
            _quickContent = new(key, title, ViewersMsg.NotReadItemOfflineUnavailableProtectedText, []);
            return;
        }
        string path = Path.Join(location.Path, entry.Name);
        bool folder = entry.Kind == EntryKind.Directory;
        int rows = Math.Max(1, _height - 9);
        int width = Math.Max(10, (_width - 2) / 2);
        int tabStop = _tabStop;
        var stop = _quickStop = new CancellationTokenSource();
        var paths = _paths;
        _ = _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
        {
            // The same check as the viewer's: a local drive and no link on the way.
            if (paths.RefusalShown(path) is { } refusal) return new QuickViewContent(key, title, refusal, []);
            return folder ? QuickFolder(key, title, path, rows, ct) : QuickFile(key, title, path, rows, width, tabStop, ct);
        }, stop.Token).ContinueWith(task =>
        {
            var content = task.IsCompletedSuccessfully ? task.Result
                : task.IsCanceled ? null
                : new QuickViewContent(key, title, task.Exception?.GetBaseException() is { } error
                    ? ViewersMsg.NotReadDetailText(ErrorText.ForPeople(error)) : ViewersMsg.NotReadUnknownText, []);
            if (!_owner.TryPost(() =>
                {
                    if (ReferenceEquals(_quickStop, stop)) _quickStop = null;
                    stop.Dispose();
                    if (_disposed || content is null || !_quickView || _quickKey != key) return;
                    _quickContent = content;
                    Changed?.Invoke();
                }))
                stop.Dispose();
        }, TaskScheduler.Default);
    }

    /// <summary>A folder's counts and first names, without entering it further or following a link.</summary>
    private static QuickViewContent QuickFolder(string key, LocalizedText title, string path, int rows, CancellationToken ct)
    {
        int folders = 0, others = 0;
        bool more = false;
        var names = new List<(string Name, bool Folder)>();
        foreach (var child in new DirectoryInfo(path).EnumerateFileSystemInfos("*",
            new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            ct.ThrowIfCancellationRequested();
            if (folders + others >= QuickViewNames) { more = true; break; }
            bool isFolder = child is DirectoryInfo && (child.Attributes & FileAttributes.ReparsePoint) == 0;
            if (isFolder) folders++; else others++;
            names.Add((child.Name, isFolder));
        }
        names.Sort((a, b) => a.Folder != b.Folder ? (a.Folder ? -1 : 1) : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        var kinds = PlainList(OperationsMsg.FoldersInFoldersText(folders), ViewersMsg.OtherItemsText(others));
        return new QuickViewContent(key, title, folders + others == 0 ? ViewersMsg.FolderIsEmptyText
            : more ? ViewersMsg.FolderHoldsAtLeastText(folders + others, kinds) : ViewersMsg.FolderHoldsItemsText(folders + others, kinds),
            names.Take(rows).Select(item => (TerminalText.NameEvidence(item.Name) + (item.Folder ? "/" : ""),
                item.Folder ? FrameTone.Target : FrameTone.Default)).ToList());
    }

    /// <summary>A file's first lines as text, or its first bytes in hex where it looks binary; never more than 32 KiB.</summary>
    private static QuickViewContent QuickFile(string key, LocalizedText title, string path, int rows, int width, int tabStop,
        CancellationToken ct)
    {
        // A FIFO, socket or device is never opened: its kind is said instead.
        if (!OperatingSystem.IsWindows())
        {
            if (UnixFiles.Stat(path) is not { } facts) return new QuickViewContent(key, title, ViewersMsg.ItemGoneCannotReadText, []);
            if (!facts.IsRegular) return new QuickViewContent(key, title, ViewersMsg.FifoSocketDeviceNotReadText, []);
        }
        using var source = HeldContentSource.Open(path);
        long length = source.Length;
        var buffer = new byte[(int)Math.Min(QuickViewBytes, Math.Max(0, length))];
        int read = buffer.Length == 0 ? 0 : source.Read(0, buffer);
        ct.ThrowIfCancellationRequested();
        var bytes = buffer.AsSpan(0, read);
        var guess = TextDecoding.Detect(bytes);
        var lines = new List<(string, FrameTone)>();
        if (guess.LooksBinary)
        {
            int perRow = width >= 75 ? 16 : 8;
            for (int at = 0; at < read && lines.Count < rows; at += perRow)
            {
                var row = bytes.Slice(at, Math.Min(perRow, read - at)).ToArray();
                string hex = string.Join(' ', row.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
                string ascii = new(row.Select(b => b is >= 0x20 and <= 0x7e ? (char)b : '.').ToArray());
                lines.Add(($"{at:X6} {TerminalText.PadCell(hex, perRow * 3 - 1)} {ascii}", FrameTone.Default));
            }
            return new QuickViewContent(key, title, ViewersMsg.BinaryFirstBytesText(length), lines);
        }
        string text = guess.Encoding.GetString(bytes[Math.Min(guess.PreambleLength, read)..]);
        // Cut at 32 KiB, the last line may be partial (and end inside a character): it is left out.
        if (read < length && text.LastIndexOf('\n') is > 0 and var end) text = text[..end];
        foreach (string line in text.Split('\n'))
        {
            if (lines.Count >= rows) break;
            lines.Add((TerminalText.ContentEvidence(line.TrimEnd('\r'), null, tabStop, 0, false), FrameTone.Default));
        }
        return new QuickViewContent(key, title, ViewersMsg.SizeOfTextText(length), lines);
    }
}
