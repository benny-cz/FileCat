using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

/// <summary>
/// The panels' columns and the marked total (M-33, M-34). Size and Modified show at every width from 60 columns, compact
/// (5 and 6 cells) where a panel is narrow; Alt+T cycles a panel's listing between full, long (mode and owner) and brief.
/// Ctrl+Space counts the focused or marked folders' sizes off the terminal loop; the marks row adds up the marked files
/// and the counted folders, and names the folders not counted yet.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    internal enum ListingMode { Full, Long, Brief }

    private readonly ListingMode[] _listingMode = [ListingMode.Full, ListingMode.Full];

    /// <summary>The cells of each column beside the names, each with the space before it; 0 where it is not shown.</summary>
    private readonly record struct PanelColumns(int Size, int Time, int Mode, int Owner)
    {
        internal int Total => Size + Time + Mode + Owner;
    }

    private const int MinimumNameCells = 12;
    private const int FullSize = 8, CompactSize = 6, FullTime = 13, CompactTime = 7, ModeCells = 11, OwnerCells = 9;

    /// <summary>
    /// The columns a panel <paramref name="width"/> cells wide shows (M-33): full Size and Modified where it has room
    /// (from 52 and 66 cells), compact ones (5 and 6 cells) below that, and in long mode the mode and owner. They give way
    /// (the owner first, the size last) only where the name would drop below 12 cells, so a growing width never loses one.
    /// </summary>
    private static PanelColumns ColumnsFor(int width, ListingMode mode)
    {
        if (mode == ListingMode.Brief) return default;
        int size = width >= 52 ? FullSize : CompactSize, time = width >= 66 ? FullTime : CompactTime;
        int modeCells = mode == ListingMode.Long ? ModeCells : 0, owner = mode == ListingMode.Long ? OwnerCells : 0;
        bool Fits() => width - 3 - size - time - modeCells - owner >= MinimumNameCells;
        if (!Fits()) owner = 0;
        if (!Fits()) modeCells = 0;
        if (!Fits() && time == FullTime) time = CompactTime;
        if (!Fits() && size == FullSize) size = CompactSize;
        if (!Fits()) time = 0;
        if (!Fits()) size = 0;
        return new(size, time, modeCells, owner);
    }

    /// <summary>The headings of the columns, each over its column and with the space before it.</summary>
    private static TerminalLine ColumnsHeader(PanelColumns columns) => TerminalText.Row(
        new("", columns.Size > 0 ? 1 : 0),
        new(columns.Size == FullSize ? SessionMsg.SizeColumnText : SessionMsg.SizeColumnNarrowText, Math.Max(0, columns.Size - 1), AtEnd: true),
        new("", columns.Time > 0 ? 1 : 0),
        new(columns.Time == FullTime ? SessionMsg.ModifiedColumnText : SessionMsg.TimeColumnNarrowText, Math.Max(0, columns.Time - 1)),
        new("", columns.Mode > 0 ? 1 : 0), new(SessionMsg.ModeColumnText, Math.Max(0, columns.Mode - 1)),
        new("", columns.Owner > 0 ? 1 : 0), new(SessionMsg.OwnerColumnText, Math.Max(0, columns.Owner - 1)));

    /// <summary>A row's columns beside its name. Mode and owner are read in batches off the loop and blank until read.</summary>
    private string ColumnsText(ListingModel listing, in EntryData entry, PanelColumns columns)
    {
        if (columns.Total == 0) return "";
        var text = new System.Text.StringBuilder(columns.Total);
        if (columns.Size > 0) text.Append(' ').Append(TerminalText.PadCellStart(ShortSize(entry), columns.Size - 1));
        if (columns.Time == FullTime) text.Append(' ').Append(TerminalText.PadCell(ShortTime(entry), FullTime - 1));
        else if (columns.Time == CompactTime) text.Append(' ').Append(TerminalText.PadCell(CompactTimeText(entry.ModifiedUtc, DateTime.Now), CompactTime - 1));
        if (columns.Mode > 0 || columns.Owner > 0)
        {
            var facts = FactsFor(listing, entry);
            if (columns.Mode > 0) text.Append(' ').Append(TerminalText.PadCell(TerminalText.Cell(facts?.ModeText ?? "", ModeCells - 1), ModeCells - 1));
            if (columns.Owner > 0)
                text.Append(' ').Append(TerminalText.PadCell(TerminalText.Cell(TerminalText.Evidence(facts?.Owner ?? ""), OwnerCells - 1), OwnerCells - 1));
        }
        return text.ToString();
    }

    /// <summary>
    /// The compact time column (6 cells, M-33): the time for today, month and day within the last half year, else the year,
    /// also for a time more than an hour ahead, as ls switches. Month names are English, so the width never changes with
    /// the culture.
    /// </summary>
    [return: Technical]
    internal static string CompactTimeText(DateTime? utc, DateTime now)
    {
        if (utc is not { } at) return "";
        var local = at.ToLocalTime();
        if (local > now.AddHours(1)) return local.ToString("yyyy", CultureInfo.InvariantCulture);
        if (local.Date == now.Date) return local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return now - local < TimeSpan.FromDays(182)
            ? local.ToString("MMM dd", CultureInfo.InvariantCulture)
            : local.ToString("yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>Alt+T: the active panel's listing, full (size and time), long (and mode and owner), or brief (names).</summary>
    private void CycleListingMode()
    {
        var mode = _listingMode[_active] = _listingMode[_active] switch
        {
            ListingMode.Full => ListingMode.Long,
            ListingMode.Long => ListingMode.Brief,
            _ => ListingMode.Full,
        };
        _status = mode switch
        {
            ListingMode.Long => SessionMsg.ListingLongWithModeOwnerAltTText(),
            ListingMode.Brief => SessionMsg.ListingBriefNamesOnlyAltTMakesText(),
            _ => SessionMsg.ListingFullWithSizeTimeAltTText(),
        };
    }

    // The free and total space of each panel's volume (L-32): read off the terminal loop, kept for ten seconds.
    private readonly (string Path, FileSystemVolumeSpace? Space, long ReadAt)?[] _panelSpace = new (string, FileSystemVolumeSpace?, long)?[2];
    private readonly bool[] _panelSpaceReading = new bool[2];
    private const long PanelSpaceKeepMilliseconds = 10_000;

    /// <summary>The space of a panel's local volume as last read, starting a fresh read when it is old or for another folder.</summary>
    private FileSystemVolumeSpace? PanelSpace(int side)
    {
        var listing = _panels[side];
        if (listing.Location is not { IsFileSystem: true } location || InArchive(listing)) return null;
        string path = location.Path;
        var known = _panelSpace[side];
        if ((known is not { } read || read.Path != path || Environment.TickCount64 - read.ReadAt > PanelSpaceKeepMilliseconds) &&
            !_panelSpaceReading[side])
        {
            _panelSpaceReading[side] = true;
            _ = ReadPanelSpaceAsync(side, path);
        }
        return known is { } shown && shown.Path == path ? shown.Space : null;
    }

    private async Task ReadPanelSpaceAsync(int side, string path)
    {
        FileSystemVolumeSpace? space = null;
        try
        {
            space = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Background,
                _ => FileSystemCapacity.QuerySpace(path), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        _owner.TryPost(() =>
        {
            _panelSpaceReading[side] = false;
            if (_disposed) return;
            _panelSpace[side] = (path, space, Environment.TickCount64);
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// The marks row's free space, df style: once when both panels share a volume, else for each local panel; with each
    /// volume's total, or the free space alone where the row is short.
    /// </summary>
    private LocalizedText? PanelSpaceText(bool withTotal)
    {
        var left = PanelSpace(0);
        var right = PanelSpace(1);
        return (left, right) switch
        {
            ({ } one, { } two) when one.VolumeIdentity == two.VolumeIdentity => SessionMsg.FreeSpaceText(VolumeSpaceText(one, withTotal)),
            ({ } one, { } two) => SessionMsg.FreeSpaceInBothText(VolumeSpaceText(one, withTotal), VolumeSpaceText(two, withTotal)),
            ({ } one, null) => SessionMsg.FreeSpaceInLeftText(VolumeSpaceText(one, withTotal)),
            (null, { } two) => SessionMsg.FreeSpaceInRightText(VolumeSpaceText(two, withTotal)),
            _ => null,
        };
    }

    private static LocalizedText VolumeSpaceText(FileSystemVolumeSpace space, bool withTotal) => withTotal && space.TotalBytes > 0
        ? SessionMsg.FreeOfTotalText(ShortBytes(space.AvailableBytes), ShortBytes(space.TotalBytes))
        : TerminalText.Code(ShortBytes(space.AvailableBytes));

    /// <summary>
    /// The marked items' total for the marks row (M-34): the marked files' bytes and the counted folders', exact below a
    /// mebibyte, "at least" where a counted folder had unreadable parts, and how many marked folders are not counted yet.
    /// </summary>
    /// <param name="exact">False where the row is short: the size with a unit, which takes fewer cells.</param>
    private LocalizedText MarkedText(PanelSide side, bool exact = true)
    {
        var listing = _panels[(int)side];
        var text = side == PanelSide.Left ? SessionMsg.MarkedInLeftText(listing.MarkedCount) : SessionMsg.MarkedInRightText(listing.MarkedCount);
        if (listing.MarkedCount == 0) return text;
        var stats = listing.GetMarkStats();
        var size = LocalizedText.Of(MessageArg.Size(stats.Bytes, exact && stats.Bytes < 1 << 20 ? SizeStyle.Exact : SizeStyle.Binary));
        text = stats.LowerBoundDirectories > 0 ? SessionMsg.MarkedLeastSizeText(text, size) : SessionMsg.MarkedTotalSizeText(text, size);
        if (stats.UnsizedDirectories > 0) text = SessionMsg.MarkedUncountedFoldersText(text, stats.UnsizedDirectories);
        return HiddenMarkCount(listing) is > 0 and var hidden ? SessionMsg.MarkedHiddenByFilterText(text, hidden) : text;
    }

    /// <summary><see cref="MarkedText"/> in a few cells: "L:3/4.2K(1h)"; a plus says that some folders are not in the size.</summary>
    private LocalizedText ShortMarkedText(PanelSide side)
    {
        var listing = _panels[(int)side];
        var text = side == PanelSide.Left ? SessionMsg.ShortMarksInLeftText(listing.MarkedCount) : SessionMsg.ShortMarksInRightText(listing.MarkedCount);
        if (listing.MarkedCount == 0) return text;
        var stats = listing.GetMarkStats();
        text = SessionMsg.ShortMarksAndSizeText(text, stats.UnsizedDirectories > 0 ? ShortBytes(stats.Bytes) + "+" : ShortBytes(stats.Bytes));
        return HiddenMarkCount(listing) is > 0 and var hidden ? SessionMsg.ShortMarksHiddenText(text, hidden) : text;
    }

    /// <summary>How many of a panel's marked items its filter hides.</summary>
    private static int HiddenMarkCount(ListingModel listing) =>
        listing.Filter is null || listing.MarkedCount == 0 ? 0 : listing.GetMarkStats().HiddenByFilter;

    /// <summary>One Ctrl+Space count: the panel and folder it was asked in, and the folders still counting.</summary>
    private sealed class FolderSizing(ListingModel listing, Location location)
    {
        internal ListingModel Listing { get; } = listing;
        internal Location Location { get; } = location;
        internal readonly CancellationTokenSource Stop = new();
        internal int Pending, Counted, Partial;
    }

    private FolderSizing? _sizing;

    /// <summary>
    /// Ctrl+Space (M-34): the marked folders not counted yet, or the focused folder, counted at background priority off the
    /// terminal loop, links never followed. Each size lands in the Size column and the marks total; the listing keeps it
    /// across refreshes while the folder's time is unchanged. A folder replaced while it was counted is not given the size.
    /// Esc stops the count.
    /// </summary>
    private void CountFolderSizes() => CountFolderSizes(pathChecked: false);

    private void CountFolderSizes(bool pathChecked)
    {
        var listing = Active;
        if (listing.Location is not { IsFileSystem: true } here || InArchive(listing)) { _status = SessionMsg.FolderSizesNeedLocalFolderText; return; }
        // The folder's refusal stats its path: read off the loop, and the count starts when it passes (review round 3, pages #3).
        if (!pathChecked) { WhenPanelPathAllowed(here.Path, () => CountFolderSizes(pathChecked: true), SessionMsg.FolderSizesNeedLocalFolderText); return; }
        var folders = listing.MarkedCount > 0 ? listing.MarkedUnsizedFolders() : [];
        if (listing.MarkedCount == 0 && listing.TryGetFocused(out var focused) && focused.Kind == EntryKind.Directory &&
            !focused.Has(EntryFlags.Link))
            folders.Add(listing.FocusedStoreIndex);
        if (folders.Count == 0)
        {
            _status = listing.MarkedCount > 0 ? SessionMsg.MarkedFoldersSizesCountedAlreadyText
                : SessionMsg.MarkFoldersPutCursorOneToText;
            return;
        }
        StopFolderSizes(null);
        var sizing = _sizing = new FolderSizing(listing, here);
        var files = _jobs.FileOperations;
        foreach (int index in folders)
        {
            string name = listing.Store[index].Name, path = Path.Join(here.Path, name);
            sizing.Pending++;
            _ = _io.Run(PathUtil.GetDeviceKey(path), IoPriority.Background, ct =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, sizing.Stop.Token);
                // The folder's time as the count begins: the size stays through refreshes while the folder keeps it (I32).
                long? modified = null;
                try { modified = Directory.GetLastWriteTimeUtc(path).Ticks; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
                // One deleted and made again under the same name while it was counted is another folder.
                string? before = files.GetFileIdentity(path);
                var size = DirectorySizer.Compute(path, null, linked.Token);
                return (Size: size, Modified: modified, Replaced: before is not null && files.GetFileIdentity(path) != before);
            }, sizing.Stop.Token).ContinueWith(task => _owner.TryPost(() => FinishFolderSize(sizing, name, task)),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        _status = SessionMsg.CountingFoldersText(folders.Count);
    }

    private void FinishFolderSize(FolderSizing sizing, string name, Task<(SizeProgress Size, long? Modified, bool Replaced)> task)
    {
        sizing.Pending--;
        // A count stopped or replaced meanwhile gives no size; once its last folder is done, nothing reads its token source.
        if (_disposed || !ReferenceEquals(_sizing, sizing))
        {
            if (sizing.Pending == 0) sizing.Stop.Dispose();
            return;
        }
        var listing = sizing.Listing;
        if (!listing.IsDisposed && listing.Location == sizing.Location)
        {
            if (task.IsCompletedSuccessfully && !task.Result.Replaced)
            {
                var (size, modified, _) = task.Result;
                listing.SetComputedSize(name, size.Bytes, true, modified, lowerBound: size.Inaccessible > 0);
                sizing.Counted++;
                if (size.Inaccessible > 0) sizing.Partial++;
            }
            else
            {
                listing.SetComputedSize(name, -1, false);
                if (task.IsCompletedSuccessfully) _status = SessionMsg.FolderReplacedWhileCountedText(TerminalEvidence.Name(name));
            }
        }
        if (sizing.Pending > 0) return;
        _sizing = null;
        sizing.Stop.Dispose();
        if (sizing.Counted > 0)
            _status = Fmt.Sentences(SessionMsg.CountedFoldersText(sizing.Counted),
                sizing.Partial > 0 ? SessionMsg.FoldersWithUnreadablePartsText(sizing.Partial) : null);
        Changed?.Invoke();
    }

    /// <summary>Stops a count under way; the sizes already counted stay. <paramref name="message"/> goes on the status row.</summary>
    private void StopFolderSizes(LocalizedText? message)
    {
        if (_sizing is not { } sizing) return;
        _sizing = null;
        CancelWork(sizing.Stop);
        if (message is not null) _status = message;
    }
}
