using FileCat.Core.Content;
using FileCat.Core.Resources;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Core.Compare;

public enum TreeDiffKind
{
    Same,
    LeftOnly,
    RightOnly,
    LeftNewer,
    RightNewer,
    /// <summary>Different size or content with times that do not tell which is newer.</summary>
    Different,
    /// <summary>A file on one side, a folder on the other.</summary>
    TypeMismatch,
    /// <summary>Could not be decided: unreadable content or folder, or a link that is not followed.</summary>
    Unknown,
}

/// <param name="RelativePath">Path below both roots, with '/' separators.</param>
/// <param name="LeftFolder">The folder holding the left item (for acting on it); the right one likewise.</param>
public sealed record TreeDiffEntry(string RelativePath, TreeDiffKind Kind, EntryData? Left, EntryData? Right, string? Detail = null)
{
    public Location? LeftFolder { get; init; }
    public Location? RightFolder { get; init; }

    /// <summary>
    /// For a folder on one side only, on a disk or share: all it held when compared (what a synchronization would copy or
    /// remove, and the check that it is still so when that runs). Null elsewhere, and when it could not be read in full.
    /// </summary>
    public FileSystem.FolderContents? Contents { get; init; }

    /// <summary>Complete, finite file bytes and descendant review for a one-sided local item.</summary>
    public ReviewedSourceTree? RemovalReview { get; init; }

    /// <summary>
    /// What name equivalence says when the left is the source and the right the target (C-02): why this entry is not
    /// synchronized that way (the target may resolve its name to another file, or names may collide there), or null.
    /// </summary>
    public NameVerdict? IntoRight { get; init; }

    /// <summary>The same when the right is the source and the left the target.</summary>
    public NameVerdict? IntoLeft { get; init; }

    /// <summary>
    /// For two files that only one direction's target confirmed as one file (a <see cref="NameVerdictKind.OneWay"/> pair):
    /// each side on its own, as an item only on the left and one only on the right, which the other direction plans as its
    /// target's exact names say (a copy of the one and, in Mirror, the removal of the other).
    /// </summary>
    public TreeDiffEntry? LeftApart { get; init; }

    /// <inheritdoc cref="LeftApart"/>
    public TreeDiffEntry? RightApart { get; init; }

    /// <summary>
    /// The right side's own name where the two sides spell it differently and a lookup confirmed them as one file
    /// ("Report.TXT" against "report.txt"); null where the names are the same. <see cref="RelativePath"/> has the left's.
    /// </summary>
    public string? RightName => Left is { } left && Right is { } right && !string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        ? right.Name : null;

    /// <summary>
    /// The detail as a comparison shows it: <see cref="Detail"/>, the right's own spelling of a paired name, and what
    /// name equivalence flags in either direction (a comparison flags what a synchronization would hold back).
    /// </summary>
    public string? Note
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(Detail)) parts.Add(Detail);
            if (RightName is { } other) parts.Add("on the right " + NameEquivalence.Quote(other, Left!.Value.Name));
            if (IntoRight is { Flags: true } right) parts.Add("into the right: " + right.Reason);
            if (IntoLeft is { Flags: true } left) parts.Add("into the left: " + left.Reason);
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }

    public bool IsDifference => Kind != TreeDiffKind.Same;
    public bool IsFolder => (Left ?? Right)?.IsContainer == true;

    /// <summary>The short status shared by the visual difference column and accessibility row name.</summary>
    public string StatusText => Kind switch
    {
        TreeDiffKind.Same => "same",
        TreeDiffKind.LeftOnly => "only left",
        TreeDiffKind.RightOnly => "only right",
        TreeDiffKind.LeftNewer => "newer left",
        TreeDiffKind.RightNewer => "newer right",
        TreeDiffKind.Different => "different",
        TreeDiffKind.TypeMismatch => "file / folder",
        _ => "undecided",
    };

    // Avalonia's native ListBox row peer uses the item text as its name. The record's generated
    // ToString exposed internal source and review objects instead of the difference a user needs.
    public override string ToString() => $"{RelativePath}{(IsFolder ? "/" : "")}, {StatusText}"
        + (Note is { } note ? $", {note}" : "");
}

/// <param name="Complete">False when stopped (canceled or over <see cref="TreeCompare.MaxEntries"/>): the rest was not compared.</param>
public sealed record TreeCompareResult(IReadOnlyList<TreeDiffEntry> Entries, bool Complete, int FoldersVisited, bool Canceled = false)
{
    public int Count(TreeDiffKind kind) => Entries.Count(e => e.Kind == kind);
}

/// <summary>
/// Recursive directory comparison (plan §16.2, P7): both trees are walked through their providers (disk, archives,
/// servers) in step. It is a preview: it never copies, synchronizes, or deletes. Folders present on one side are
/// reported once (not compared inside; on a disk or share, what they hold is read and stated); links to folders are never
/// followed; times compare at a tolerance (the coarser file system's precision); a content check reads both files.
/// Anything that could not be decided is Unknown, never Same. Names pair as <see cref="NameEquivalence"/> decides for each
/// pair of folders (C-02), with lookups on each side; what either direction of a synchronization would hold back is
/// recorded on the entries (<see cref="TreeDiffEntry.IntoRight"/>, <see cref="TreeDiffEntry.IntoLeft"/>). Folders on one
/// side only are not walked, so the names in a folder a synchronization creates cost no lookups.
/// </summary>
public static class TreeCompare
{
    public const int MaxEntries = 1_000_000;

    public static TreeCompareResult Compare(ProviderRegistry providers, Location left, Location right, CompareCriteria criteria, TimeSpan tolerance,
        CancellationToken ct, Action<string>? progress = null, ComparisonIo? io = null, IFileSystemOperations? files = null,
        NameEquivalence? names = null)
        => CompareAsync(providers, left, right, criteria, tolerance, ct, progress, io, files, names: names).GetAwaiter().GetResult();

    /// <param name="reviewRemovals">Whether each item on one side only is reviewed (its bytes and final path read), so that a
    /// Mirror may remove it as compared; not where the comparison can lead to no synchronization (overlapping folders).</param>
    /// <param name="names">How names pair (and how far the lookups have come); by default each folder's provider decides.</param>
    public static async Task<TreeCompareResult> CompareAsync(ProviderRegistry providers, Location left, Location right, CompareCriteria criteria, TimeSpan tolerance,
        CancellationToken ct, Action<string>? progress = null, ComparisonIo? io = null, IFileSystemOperations? files = null,
        bool reviewRemovals = true, NameEquivalence? names = null)
    {
        names ??= NameEquivalence.For(providers);
        var entries = new List<TreeDiffEntry>();
        var operation = new ArchiveReadOperation(ct) { Lasting = true };
        // Each side has its own budget for reviewing the items it alone holds, so that many new items on one side cannot
        // leave the other side's unreviewed, which a Mirror then keeps (review finding F-M2 of f134ba37).
        long[] remainingReviewBytes = [256L * 1024 * 1024, 256L * 1024 * 1024];
        int[] remainingReviewItems = [4096, 4096];
        int folders = 0;
        bool complete = true;
        var lp = providers.For(left);
        var rp = providers.For(right);

        // A folder's name checks run where its listing did: on its device's worker.
        Task<NameEquivalence.Direction> RunNames(Location folder, Func<NameEquivalence.Direction> work) =>
            io is null ? Task.FromResult(work()) : io.ReviewAsync(providers.For(folder), folder, work, ct);

        // aboveIntoRight and aboveIntoLeft: why a folder above is not synchronized in that direction, which holds for all below.
        async Task Walk(Location l, Location r, string relative, NameVerdict? aboveIntoRight, NameVerdict? aboveIntoLeft)
        {
            ct.ThrowIfCancellationRequested();
            if (entries.Count >= MaxEntries)
            {
                complete = false;
                return;
            }
            folders++;
            progress?.Invoke(relative);
            var (leftItems, leftError, leftOut) = await List(lp, l, ct, io).ConfigureAwait(false);
            var (rightItems, rightError, rightOut) = await List(rp, r, ct, io).ConfigureAwait(false);
            if (leftError is not null || rightError is not null)
            {
                entries.Add(new TreeDiffEntry(relative.Length == 0 ? "." : relative, TreeDiffKind.Unknown, null, null,
                    "The folder could not be read: " + (leftError ?? rightError)) { IntoRight = aboveIntoRight, IntoLeft = aboveIntoLeft });
                return;
            }
            // Names a listing left out (not valid UTF-8) are not compared; the rest of the folder is, and this says so.
            if (leftOut is not null || rightOut is not null)
                entries.Add(new TreeDiffEntry((relative.Length == 0 ? "" : relative + "/") + "(names FileCat cannot address)",
                    TreeDiffKind.Unknown, null, null, "Not compared: " + (leftOut ?? rightOut))
                { LeftFolder = l, RightFolder = r, IntoRight = aboveIntoRight, IntoLeft = aboveIntoLeft });
            var pairs = await names.PairAsync(l, [.. leftItems.OrderBy(e => e.Name, StringComparer.Ordinal)], r,
                [.. rightItems.OrderBy(e => e.Name, StringComparer.Ordinal)], RunNames, ct,
                intoRight: aboveIntoRight is null, intoLeft: aboveIntoLeft is null).ConfigureAwait(false);
            foreach (var pair in pairs)
            {
                ct.ThrowIfCancellationRequested();
                NameVerdict? intoRight = aboveIntoRight ?? pair.IntoRight, intoLeft = aboveIntoLeft ?? pair.IntoLeft;
                // Both folders are recorded, also for one-sided items: synchronization copies into the other side's folder.
                void Add(TreeDiffEntry e) => entries.Add(e with { LeftFolder = l, RightFolder = r, IntoRight = intoRight, IntoLeft = intoLeft });
                if (pair.Left is not { } le)
                {
                    var only = pair.Right!.Value;
                    Add(await OneSided(new TreeDiffEntry(relative.Length == 0 ? only.Name : relative + "/" + only.Name, TreeDiffKind.RightOnly, null, only), rp, r, only).ConfigureAwait(false));
                    continue;
                }
                string path = relative.Length == 0 ? le.Name : relative + "/" + le.Name;
                if (pair.Right is not { } re)
                {
                    Add(await OneSided(new TreeDiffEntry(path, TreeDiffKind.LeftOnly, le, null), lp, l, le).ConfigureAwait(false));
                    continue;
                }
                if (le.IsContainer != re.IsContainer)
                {
                    Add(new TreeDiffEntry(path, TreeDiffKind.TypeMismatch, le, re, le.IsContainer ? "A folder on the left, a file on the right" : "A file on the left, a folder on the right"));
                    continue;
                }
                if (le.IsContainer)
                {
                    if (le.Has(EntryFlags.Link) || re.Has(EntryFlags.Link))
                    {
                        Add(new TreeDiffEntry(path, TreeDiffKind.Unknown, le, re, "A link to a folder: not followed"));
                        continue;
                    }
                    var cl = lp.GetChildLocation(l, le);
                    var cr = rp.GetChildLocation(r, re);
                    if (cl is null || cr is null)
                    {
                        Add(new TreeDiffEntry(path, TreeDiffKind.Unknown, le, re, "The folder cannot be opened"));
                        continue;
                    }
                    // A folder pair its own names hold back in a direction gets a row, so a plan says why nothing in it
                    // moves that way, also where all it holds is the same (C2 review); the row is "same": what differs
                    // inside is listed as it is.
                    if (aboveIntoRight is null && pair.IntoRight is not null || aboveIntoLeft is null && pair.IntoLeft is not null)
                        Add(new TreeDiffEntry(path, TreeDiffKind.Same, le, re));
                    // What holds this folder back in a direction holds back everything in it.
                    await Walk(cl, cr, path, intoRight is null ? null : NameEquivalence.Below(path, intoRight),
                        intoLeft is null ? null : NameEquivalence.Below(path, intoLeft)).ConfigureAwait(false);
                    continue;
                }
                var compared = await CompareFiles(path, l, le, r, re).ConfigureAwait(false);
                // Two files only one direction's target took for one: the other direction's target keeps them apart, and
                // plans each on its own, so each is also read as an item on one side only.
                if (intoRight is { Kind: NameVerdictKind.OneWay } || intoLeft is { Kind: NameVerdictKind.OneWay })
                {
                    var leftApart = await OneSided(new TreeDiffEntry(path, TreeDiffKind.LeftOnly, le, null), lp, l, le).ConfigureAwait(false);
                    var rightApart = await OneSided(new TreeDiffEntry(relative.Length == 0 ? re.Name : relative + "/" + re.Name,
                        TreeDiffKind.RightOnly, null, re), rp, r, re).ConfigureAwait(false);
                    compared = compared with
                    {
                        LeftApart = leftApart with { LeftFolder = l, RightFolder = r },
                        RightApart = rightApart with { LeftFolder = l, RightFolder = r },
                    };
                }
                Add(compared);
            }
        }

        // A folder on one side only, on a disk or share: all it holds, for a plan to state and a removal to check.
        async Task<TreeDiffEntry> OneSided(TreeDiffEntry entry, ResourceProvider provider, Location folder, EntryData data)
        {
            if (!folder.IsFileSystem) return entry;
            string? path = provider.GetItemRef(folder, data).FileSystemPath;
            if (path is null) return entry;
            int side = entry.Kind == TreeDiffKind.LeftOnly ? 0 : 1;
            var spend = new FileTreeReview.Spend();
            FileTreeReview? Capture() => remainingReviewItems[side] <= 0 ? null : FileTreeReview.Capture(path, files ?? new PortableFileOperations(), provider,
                ct.ThrowIfCancellationRequested, byteLimit: Math.Min(remainingReviewBytes[side], JournalRecovery.StagedReviewByteLimit),
                itemLimit: Math.Min(remainingReviewItems[side], 1000), allowLinks: true, spend: spend);
            // It reads the item's bytes and final path: on the device's worker, as the listings are.
            var review = !reviewRemovals ? null : io is null ? Capture() : await io.ReviewAsync(provider, folder, Capture, ct).ConfigureAwait(false);
            // Charged what it read, also a review that gave up: a folder past the limits is not read again and again.
            remainingReviewItems[side] -= spend.Items;
            remainingReviewBytes[side] -= spend.Bytes;
            entry = entry with { RemovalReview = review is null ? null : new ReviewedSourceTree(review, provider) };
            if (data.Kind != EntryKind.Directory || data.Has(EntryFlags.Link) || provider.GetChildLocation(folder, data) is not { IsFileSystem: true } inside)
                return entry;
            progress?.Invoke(entry.RelativePath);
            var contents = io is null ? FileSystem.FolderContents.Read(inside.Path, ct) : await io.ReadFolderContentsAsync(inside, ct).ConfigureAwait(false);
            return entry with { Contents = contents, Detail = contents is null ? "What it holds could not be read in full" : "Holds " + contents.Describe() };
        }

        async Task<TreeDiffEntry> CompareFiles(string path, Location l, EntryData le, Location r, EntryData re)
        {
            bool sizesKnown = le.Size >= 0 && re.Size >= 0;
            bool sizeDiffers = (criteria & (CompareCriteria.Size | CompareCriteria.Content)) != 0 && sizesKnown && le.Size != re.Size;
            // A time a listing states only to the minute or the day stands for all of it (an FTP server's LIST, I45).
            int? compared = (criteria & CompareCriteria.Time) != 0 ? EntryTimes.Compare(le, re, tolerance) : 0;
            int newer = compared ?? 0;
            bool timeDiffers = newer != 0;
            // A size or time a listing does not give decides nothing (V13: undecided never counts as the same).
            bool sizeOpen = (criteria & CompareCriteria.Size) != 0 && !sizesKnown, timeOpen = compared is null;
            string? detail = null;
            bool contentDiffers = false;
            if (!sizeDiffers && (criteria & CompareCriteria.Content) != 0)
            {
                try
                {
                    bool? equal;
                    if (io is not null) equal = await io.ContentEqualAsync(lp.GetItemRef(l, le), rp.GetItemRef(r, re), operation).ConfigureAwait(false);
                    else
                    {
                        using var a = ArchiveReadOperation.OpenContent(lp, lp.GetItemRef(l, le), operation, null, out _);
                        using var b = ArchiveReadOperation.OpenContent(rp, rp.GetItemRef(r, re), operation, null, out _);
                        equal = a is null || b is null ? null : DirectoryCompare.ContentEqual(a, b, ct);
                    }
                    if (equal is null) return new TreeDiffEntry(path, TreeDiffKind.Unknown, le, re, "The content could not be read completely or its revision changed");
                    contentDiffers = !equal.Value;
                    if (equal.Value) sizeOpen = false; // the same content is the same size
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return new TreeDiffEntry(path, TreeDiffKind.Unknown, le, re, "The content could not be read: " + ex.Message);
                }
            }
            if (!sizeDiffers && !timeDiffers && !contentDiffers)
                return sizeOpen || timeOpen
                    ? new TreeDiffEntry(path, TreeDiffKind.Unknown, le, re, sizeOpen && timeOpen ? "Neither the size nor the time is known on both sides"
                        : sizeOpen ? "The size is not known on both sides" : "The time is not known on both sides")
                    : new TreeDiffEntry(path, TreeDiffKind.Same, le, re);
            if (sizeDiffers) detail = $"Sizes {le.Size:N0} and {re.Size:N0} bytes";
            else if (contentDiffers) detail = "Same size, different content";
            if (timeDiffers) return new TreeDiffEntry(path, newer > 0 ? TreeDiffKind.LeftNewer : TreeDiffKind.RightNewer, le, re, detail);
            return new TreeDiffEntry(path, TreeDiffKind.Different, le, re, detail);
        }

        try
        {
            await Walk(left, right, "", null, null).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped by the user: what was compared so far is still true, and the result says it is partial.
            return new TreeCompareResult(entries, false, folders, Canceled: true);
        }
        finally { operation.End(); }
        return new TreeCompareResult(entries, complete, folders);
    }

    private static async Task<(List<EntryData> Items, string? Error, string? LeftOut)> List(ResourceProvider provider, Location location,
        CancellationToken ct, ComparisonIo? io)
    {
        var items = new List<EntryData>();
        var sink = new Sink(items);
        try
        {
            if (io is null) await provider.EnumerateAsync(location, sink, ct).ConfigureAwait(false);
            else await io.EnumerateAsync(provider, location, sink, ct).ConfigureAwait(false);
            items.RemoveAll(e => e.Kind == EntryKind.Parent);
            return (items, sink.Error, sink.LeftOut);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            return (items, ex.Message, sink.LeftOut);
        }
    }

    private sealed class Sink(List<EntryData> into) : IEnumerationSink
    {
        public string? Error { get; private set; }
        public string? LeftOut { get; private set; }
        public bool Whole => true;
        public void AddBatch(ReadOnlySpan<EntryData> entries) => into.AddRange(entries.ToArray());
        public void ReportIssue(string message) => Error ??= message;
        public void ReportNamesLeftOut(int count, string message) => LeftOut ??= message;
    }
}
