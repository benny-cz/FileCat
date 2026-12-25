using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Compare;

/// <summary>One-way synchronization modes (plan §16.2; approved scope: no two-way sync, no stored state).</summary>
public enum SyncMode
{
    /// <summary>Copy items missing from the target and replace older target files; nothing is removed.</summary>
    Update,
    /// <summary>Make the target like the source: also replace differing files and remove items only in the target.</summary>
    Mirror,
}

public enum SyncAction
{
    /// <summary>Nothing can be done for this item (undecided, file against folder, or a name the target may take for another).</summary>
    None,
    /// <summary>Copy an item the target lacks.</summary>
    Copy,
    /// <summary>Replace an older target file, still only if the source is newer when the job runs.</summary>
    ReplaceOlder,
    /// <summary>Replace the target file whatever its time.</summary>
    Replace,
    /// <summary>Remove an item only in the target (Recycle Bin unless deleting permanently was chosen).</summary>
    Remove,
}

/// <summary>A proposed step; <see cref="Include"/> is the user's per-item choice.</summary>
public sealed class SyncItem(TreeDiffEntry entry, SyncAction action, bool include, LocalizedText reason)
{
    public TreeDiffEntry Entry { get; } = entry;
    public SyncAction Action { get; } = action;
    public LocalizedText Reason { get; } = reason;
    public bool Include { get; set; } = include && action != SyncAction.None;
    public bool CanInclude => Action != SyncAction.None;

    // Native ListBox peers use the item text as the row name. Describe the reviewed
    // step and its current choice instead of exposing this class name to screen readers.
    public override string ToString() => Fmt.List([CompareMsg.SyncStepText(Action, Entry.PathAsShown),
        Include ? CompareMsg.StepIncludedText : CompareMsg.StepExcludedText, Reason], ListKind.Plain).ToString();
}

/// <summary>
/// Turns a recursive comparison into a one-way plan (Total Commander's Synchronize directories, plan §16.2): a proposal
/// per difference that the user can override, deletions only as explicit items of Mirror, names the target folder
/// may take for one another held back (C-02), and execution only through ordinary jobs.
/// </summary>
public static class SyncPlanner
{
    /// <summary>
    /// Why two folders cannot be synchronized, or null: one is the other or lies inside it, also through a link or a
    /// junction on the way (their final paths decide, as for a copy into itself), or under another path that only the
    /// folders' identities show, such as a bind mount (<paramref name="identity"/>, where given: a folder on one path's way
    /// up that is the other folder). Synchronizing them would copy a folder into itself, or remove the source as an item
    /// only in the target (release issue I94).
    /// </summary>
    public static LocalizedText? Overlap(string left, string right, Func<string, string?> finalPath, Func<string, string?>? identity = null)
    {
        static bool Nested(string a, string b) => FileSystem.PathUtil.IsSameOrUnder(a, b) || FileSystem.PathUtil.IsSameOrUnder(b, a);
        static LocalizedText Because(LocalizedText overlap) => Fmt.Sentences(overlap, CompareMsg.SynchronizingCouldCopyIntoItselfText);
        if (Nested(left, right)) return Because(CompareMsg.FoldersOverlapInsideText);
        if (finalPath(left) is { } l && finalPath(right) is { } r && Nested(l, r))
            return Because(CompareMsg.FoldersOverlapThroughLinkText);
        if (identity is not null && (Holds(left, right) || Holds(right, left)))
            return Because(CompareMsg.FoldersOverlapElsewhereText);
        return null;

        // Whether item, or a folder on its way up, is the folder container itself, reached under another path.
        bool Holds(string container, string item)
        {
            if (identity(container) is not { } id) return false;
            for (string? at = item; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
                if (string.Equals(identity(at), id, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <param name="targetReplaces">Whether files in the target can be replaced, bound to what was compared (a local
    /// Windows drive). Where they cannot (Linux, macOS, network shares: the owner's policy of 2b62355f), a file that
    /// differs is kept, and the plan says so before anything runs.</param>
    /// <remarks>
    /// Which names the target folder may take for one another was decided per folder when the trees were compared
    /// (<see cref="NameEquivalence"/>, C-02): an entry that direction holds back (the target already resolves its name, a
    /// pair the target did not confirm, names that may collide there) is listed, and nothing in it is copied, replaced or
    /// removed. Two files that only the other direction's target confirmed as one file are planned here each on its own
    /// (<see cref="TreeDiffEntry.LeftApart"/>, <see cref="TreeDiffEntry.RightApart"/>), as this target's exact names say.
    /// </remarks>
    public static List<SyncItem> Propose(TreeCompareResult comparison, bool sourceIsLeft, SyncMode mode, bool targetReplaces = true)
    {
        // A pair confirmed only the other way is planned apart here, also where the two files are the same.
        TreeDiffEntry[]? Apart(TreeDiffEntry e) => (sourceIsLeft ? e.IntoRight : e.IntoLeft) is { Kind: NameVerdictKind.OneWay } &&
            e.LeftApart is { } left && e.RightApart is { } right ? [left, right] : null;
        // A pair held back this way by its own names is listed where nothing else would say why it does not move: a folder
        // pair whose contents are all the same, a same file (C2 review). What only inherits a folder's verdict is not.
        bool HeldHere(TreeDiffEntry e) => !e.IsDifference && Apart(e) is null &&
            (sourceIsLeft ? e.IntoRight : e.IntoLeft) is { Kind: not NameVerdictKind.Inherited };
        var differences = comparison.Entries.Where(e => e.IsDifference || Apart(e) is not null || HeldHere(e)).ToList();
        var items = new List<SyncItem>(differences.Count);
        foreach (var entry in differences)
        {
            if (Apart(entry) is { } apart) items.AddRange(apart.Select(Plan));
            else items.Add(Plan(entry));
        }
        return items;

        SyncItem Plan(TreeDiffEntry e)
        {
            if (UnsafeSegment(e.RelativePath) is { } bad) return new SyncItem(e, SyncAction.None, false, CompareMsg.NotSynchronizedBecauseText(bad));
            if ((sourceIsLeft ? e.IntoRight : e.IntoLeft) is { } names) return new SyncItem(e, SyncAction.None, false, names.Reason);
            var (sourceOnly, targetOnly) = sourceIsLeft ? (TreeDiffKind.LeftOnly, TreeDiffKind.RightOnly) : (TreeDiffKind.RightOnly, TreeDiffKind.LeftOnly);
            var (sourceNewer, targetNewer) = sourceIsLeft ? (TreeDiffKind.LeftNewer, TreeDiffKind.RightNewer) : (TreeDiffKind.RightNewer, TreeDiffKind.LeftNewer);
            // A folder only in the target goes only with all it held when compared, so that must be known (a disk's or share's).
            bool unread = e.Contents is null && (e.Left ?? e.Right) is { Kind: EntryKind.Directory } folder && !folder.Has(EntryFlags.Link);
            bool unreviewed = e.RemovalReview is null;
            var holds = e.Contents is { } contents ? contents.Describe() : null;
            return e.Kind switch
            {
                var k when k == sourceOnly => new(e, SyncAction.Copy, true, !e.IsFolder ? CompareMsg.OnlyInSourceText
                    : holds is null ? CompareMsg.OnlyInSourceFolderText : CompareMsg.OnlyInSourceFolderHoldingText(holds)),
                var k when !targetReplaces && (k == sourceNewer || k == targetNewer || k == TreeDiffKind.Different) =>
                    new(e, SyncAction.None, false, Fmt.LabelValue(k == sourceNewer ? CompareMsg.NewerInSourceText
                        : k == targetNewer ? CompareMsg.NewerInTargetText : CompareMsg.IsDifferentText, CompareMsg.KeptNotReplacedText)),
                var k when k == sourceNewer => new(e, SyncAction.ReplaceOlder, true, CompareMsg.NewerInSourceText),
                var k when k == targetOnly && mode == SyncMode.Mirror && unread =>
                    new(e, SyncAction.None, false, CompareMsg.MirrorLeavesUnreadText),
                var k when k == targetOnly && mode == SyncMode.Mirror && unreviewed =>
                    new(e, SyncAction.None, false, CompareMsg.MirrorLeavesUnreviewedText),
                var k when k == targetOnly => mode == SyncMode.Mirror
                    ? new(e, SyncAction.Remove, true, !e.IsFolder ? CompareMsg.MirrorRemovesText
                        : holds is null ? CompareMsg.MirrorRemovesFolderText : CompareMsg.MirrorRemovesFolderHoldingText(holds))
                    : new(e, SyncAction.None, false, CompareMsg.UpdateKeepsText),
                var k when k == targetNewer => new(e, SyncAction.Replace, false, CompareMsg.NewerInTargetKeptText),
                TreeDiffKind.Different => mode == SyncMode.Mirror
                    ? new(e, SyncAction.Replace, true, e.Detail is { } detail ? CompareMsg.MirrorReplacesDetailText(detail) : CompareMsg.MirrorReplacesText)
                    : new(e, SyncAction.Replace, false, CompareMsg.DifferentKeptText),
                TreeDiffKind.TypeMismatch =>
                    new(e, SyncAction.None, false, Fmt.LabelValue(e.Detail ?? CompareMsg.FileAndFolderText, CompareMsg.ResolveByHandText)),
                _ => new(e, SyncAction.None, false, e.Detail ?? CompareMsg.CouldNotBeComparedText),
            };
        }
    }

    /// <summary>Why a path segment cannot be written below the target (a server may list a name like "..\x"), or null.</summary>
    private static LocalizedText? UnsafeSegment(string relativePath)
    {
        foreach (var segment in relativePath.Split('/'))
            if (Jobs.SafeNames.Validate(segment) is { } bad) return CompareMsg.SegmentRefusedText(segment, bad);
        return null;
    }

    /// <summary>
    /// The jobs for the included items, in the order they should run: copies of new items (asking about anything that
    /// appeared meanwhile), replacements of older files (skipped if the target became newer), unconditional replacements,
    /// then removals. Items keep their folders below the target root. Empty groups make no job.
    /// </summary>
    public static List<JobRequest> BuildRequests(IEnumerable<SyncItem> items, bool sourceIsLeft, Location targetRoot, ProviderRegistry providers, bool deletePermanently)
    {
        var copy = new List<ItemRef>();
        var replaceOlder = new List<ItemRef>();
        var replace = new List<ItemRef>();
        var remove = new List<ItemRef>();
        // The target each replacement replaces, as compared: one edited meanwhile is not overwritten.
        var expected = new Dictionary<ItemRef, (long Size, long ModifiedTicks)>();
        // What each folder to remove held when compared: one changed since stays.
        var held = new Dictionary<ItemRef, FileSystem.FolderContents>();
        var removalReviews = new Dictionary<ItemRef, ReviewedSourceTree>();
        // The names written into each folder below the target root, by their wide key, and each removal's folder and key:
        // a removal that a written name may resolve to is checked again when it runs (C-02).
        var written = new Dictionary<(string Folder, string Key), List<string>>();
        var removals = new List<(ItemRef Item, string Folder, string Name)>();
        foreach (var item in items.Where(i => i.Include && i.CanInclude))
        {
            var e = item.Entry;
            int slash = e.RelativePath.LastIndexOf('/');
            string relative = slash < 0 ? string.Empty : e.RelativePath[..slash].Replace('/', Path.DirectorySeparatorChar);
            if (item.Action == SyncAction.Remove)
            {
                var (folder, data) = sourceIsLeft ? (e.RightFolder, e.Right) : (e.LeftFolder, e.Left);
                if (folder is null || data is not { } d) continue;
                var gone = providers.For(folder).GetItemRef(folder, d);
                remove.Add(gone);
                removals.Add((gone, relative, d.Name));
                if (e.Contents is { } contents) held[gone] = contents;
                if (e.RemovalReview is { } review) removalReviews[gone] = review;
                continue;
            }
            var (sourceFolder, sourceData) = sourceIsLeft ? (e.LeftFolder, e.Left) : (e.RightFolder, e.Right);
            if (sourceFolder is null || sourceData is not { } s) continue;
            var nameKey = (relative, NameKeys.Wide(s.Name));
            if (!written.TryGetValue(nameKey, out var beside)) written[nameKey] = beside = [];
            beside.Add(s.Name);
            var reference = providers.For(sourceFolder).GetItemRef(sourceFolder, s);
            var withFolder = new ItemRef(reference.Parent, reference.Name, reference.Kind, reference.Size, reference.Modified)
            {
                Flags = reference.Flags,
                Ordinal = reference.Ordinal,
                RelativeFolder = relative,
            };
            (item.Action switch { SyncAction.Copy => copy, SyncAction.ReplaceOlder => replaceOlder, _ => replace }).Add(withFolder);
            if (item.Action is SyncAction.Replace or SyncAction.ReplaceOlder && (sourceIsLeft ? e.Right : e.Left) is { } target && target.Modified > 0)
                expected[withFolder] = (target.Size, target.Modified);
        }
        var requests = new List<JobRequest>();
        void Transfer(List<ItemRef> sources, ConflictPolicy conflicts, LocalizedText description)
        {
            if (sources.Count == 0) return;
            requests.Add(new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = sources,
                Destination = targetRoot,
                Options = new TransferOptions { Conflicts = conflicts },
                Mode = QueueMode.Queue,
                Description = description,
                ExpectedTargets = conflicts is ConflictPolicy.Replace or ConflictPolicy.ReplaceIfNewer ? expected : null,
            });
        }
        Transfer(copy, ConflictPolicy.Ask, CompareMsg.SynchronizeCopyNewItemsText);
        Transfer(replaceOlder, ConflictPolicy.ReplaceIfNewer, CompareMsg.SynchronizeReplaceOlderFilesText);
        Transfer(replace, ConflictPolicy.Replace, CompareMsg.SynchronizeReplaceFilesText);
        if (remove.Count > 0)
        {
            var resolving = new Dictionary<ItemRef, IReadOnlyList<string>>();
            foreach (var (item, folder, name) in removals)
                if (written.TryGetValue((folder, NameKeys.Wide(name)), out var names) && names.Where(n => n != name).ToArray() is { Length: > 0 } others)
                    resolving[item] = others;
            requests.Add(new JobRequest
            {
                Kind = deletePermanently ? JobKind.Delete : JobKind.Recycle,
                Sources = remove,
                Mode = QueueMode.Queue,
                Description = CompareMsg.SynchronizeRemoveItemsOnlyTargetText,
                OnlyAsCompared = true,
                ExpectedContents = held,
                ExpectedSourceTrees = removalReviews,
                ResolvingNames = resolving.Count == 0 ? null : resolving,
            });
        }
        return requests;
    }

    /// <summary>None of the included steps changes anything.</summary>
    public static bool IsEmpty(IEnumerable<SyncItem> items) => !items.Any(i => i.Include && i.CanInclude &&
        i.Action is SyncAction.Copy or SyncAction.ReplaceOlder or SyncAction.Replace or SyncAction.Remove);

    /// <summary>"Copy 3 items, replace 2, remove 1" for the included steps.</summary>
    public static LocalizedText Describe(IEnumerable<SyncItem> items)
    {
        var chosen = items.Where(i => i.Include && i.CanInclude).ToList();
        int copy = chosen.Count(i => i.Action == SyncAction.Copy);
        int replace = chosen.Count(i => i.Action is SyncAction.ReplaceOlder or SyncAction.Replace);
        int remove = chosen.Count(i => i.Action == SyncAction.Remove);
        var parts = new List<LocalizedText>();
        if (copy > 0) parts.Add(CompareMsg.CopyCountText(copy));
        if (replace > 0) parts.Add(CompareMsg.ReplaceCountText(replace));
        if (remove > 0) parts.Add(CompareMsg.RemoveCountText(remove));
        return parts.Count == 0 ? CompareMsg.NothingToDoText : Fmt.List(parts, ListKind.Plain);
    }
}
