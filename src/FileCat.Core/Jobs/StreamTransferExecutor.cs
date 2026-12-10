using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Core.Jobs;

/// <summary>Junction creation is Windows-only; the Windows adapter installs the implementation.</summary>
public static class Junctions
{
    public static Action<string, string>? CreateHandler { get; set; }

    public static void Create(string junctionPath, string targetDirectory)
    {
        if (CreateHandler is null) throw new PlatformNotSupportedException("Junctions are not supported on this platform.");
        CreateHandler(junctionPath, targetDirectory);
    }
}

/// <summary>A provider that can hand out origin data (Mark of the Web) for items it contains.</summary>
public interface IOriginMarkSource
{
    /// <summary>Origin mark to propagate to extracted content, or null.</summary>
    string? GetOriginMark(Location container);
}

/// <summary>
/// Common byte-stream strategy (plan §7.1): copies items from any provider that exposes content (archives,
/// remote, recovery) into a file-system destination, through staged names, with Mark-of-the-Web propagated
/// from the outermost container to every extracted item (plan §8.1, §15). A folder counts as completed only when all of
/// it arrived; server-to-local Move keeps server originals because pathname deletion has no object binding.
/// </summary>
internal sealed class StreamTransferExecutor(Job job, IFileSystemOperations fs, JobJournal journal, ProviderRegistry providers)
    : ExecutorBase(job, fs, journal), IHonorsTransferFilter, IHonorsReadBackVerification
{
    private const int BufferSize = 1024 * 1024;
    // One copy buffer for the whole job (items are copied one at a time): a fresh 1 MiB array per item is a large-object
    // allocation, zeroed every time, and for thousands of small archive members it drove full collections that stalled
    // extraction (R22). Every read writes only the bytes it returned, so an earlier item's bytes never reach a copy.
    private byte[]? _buffer;
    private byte[] CopyBuffer => _buffer ??= new byte[BufferSize];

    /// <summary>1980-01-01: a content revision that states an earlier "time" states a version counter or nothing.</summary>
    private const long MinimumFileTimeTicks = 624_511_296_000_000_000;
    private readonly HashSet<string> _stagingDirs = new(PathUtil.SafetyComparer);
    private int _staged;
    private string? _originMark;
    private sealed record BackingFile(string Path, string? FinalPath, string Identity);
    private readonly List<BackingFile> _backingFiles = [];
    private Location[] _sourceParents = [];
    private bool _guardedMixed;
    private ArchiveReadOperation? _archiveRead;

    public static bool CanHandle(JobRequest r, ProviderRegistry providers) =>
        r.Sources.Count > 0 && Listing.ItemSources.Parents(r.Sources)!.All(p => providers.IsRegistered(p.Scheme) &&
            (providers.Get(p.Scheme).GetCapabilities(p) & LocationCapabilities.ReadContent) != 0);

    public override void Execute()
    {
        try { Transfer(); }
        finally { _archiveRead?.End(); }
    }

    private void Transfer()
    {
        var destDir = Job.Request.Destination!.Path;
        // Checked before anything is created: a refused destination must stay untouched.
        _sourceParents = Job.Request.Sources.Select(s => s.Parent).Distinct().ToArray();
        _guardedMixed = Job.Request.RequireSourceListingRevision && Job.Request.Sources.Any(s => s.Parent.IsFileSystem);
        if (_guardedMixed && (OperatingSystem.IsLinux() is false ||
            Job.Request.ExpectedDestinationPath is not { CreatesDirectory: false } ||
            Job.Request.Sources.Any(s => s.IsContainer ||
                !Job.Request.Options.Flatten && s.RelativeFolder is { Length: > 0 } ||
                BackingPath(s) is null)))
        {
            for (int i = 0; i < Job.Request.Sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
            Issue(IssueSeverity.Error, destDir,
                "Mixed provider F5 currently needs reviewed Linux files from local paths or archives, " +
                "an existing local destination folder and a flat target mapping. Nothing was written.",
                StepOutcome.CanceledBeforeChange);
            return;
        }
        foreach (var parent in _sourceParents)
        {
            if (providers.Get(parent.Scheme).CheckTransferDestination(parent, destDir) is not { } refusal) continue;
            for (int i = 0; i < Job.Request.Sources.Count; i++)
            {
                Job.ItemFailed();
                Job.RootFailed(i);
            }
            Issue(IssueSeverity.Error, destDir, refusal, StepOutcome.Failed);
            return;
        }
        try
        {
            ReviewBackingSources();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            for (int i = 0; i < Job.Request.Sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
            Issue(IssueSeverity.Error, destDir, "Not copied: the source paths could not be checked: " + ex.Message, StepOutcome.Failed);
            return;
        }
        if (Job.Request.RequireSourceListingRevision)
        {
            bool current = true;
            foreach (var group in Job.Request.Sources.GroupBy(root => root.Parent.Scheme))
            {
                Job.Checkpoint();
                try
                {
                    current &= group.Key == Schemes.FileSystem
                        ? ReviewedLocalSourcesCurrent(group.ToArray())
                        : providers.Get(group.Key) is ISelectedSourceReview review &&
                            review.MatchesSelectedSources(group.ToArray(), Job.Token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
                { current = false; }
            }
            if (!current)
            {
                for (int i = 0; i < Job.Request.Sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
                Issue(IssueSeverity.Error, destDir,
                    "Not copied: a selected source changed or could not be checked after review. Refresh and select it again.",
                    StepOutcome.Failed, "review-stale");
                return;
            }
        }
        // A reviewed destination (the terminal's) must still be the folder that was reviewed: refused before any write.
        if (!ReviewedDestinationCurrent())
        {
            for (int i = 0; i < Job.Request.Sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
            return;
        }
        if (!Directory.Exists(destDir) && !CreateDestinationDirectory(_sourceParents[0], destDir, destDir, "create the destination folder")) return;
        var sources = Job.Request.Sources;
        for (int index = 0; index < sources.Count; index++)
        {
            Job.Checkpoint();
            var root = sources[index];
            // A batch can contain roots from different archives or servers. Carry the origin of this
            // root through its descendants, never the first root's mark into unrelated outputs.
            try { _originMark = root.Parent.IsFileSystem ? null : FindOriginMark(root.Parent); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, root.Name, "Not copied: this source's origin could not be checked: " +
                    ErrorText.Describe(ex), StepOutcome.Failed);
                Job.RootFailed(index);
                continue;
            }
            var name = sources.Count == 1 && !string.IsNullOrEmpty(Job.Request.NewName) ? Job.Request.NewName! : root.Name;
            if (SafeNames.Validate(name) is { } bad)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, root.Name, $"Not extracted: {bad}", StepOutcome.Failed);
                Job.RootFailed(index);
                continue;
            }
            if ((root.Flags & EntryFlags.Link) != 0 &&
                (Job.Kind != JobKind.Copy || root.Kind != EntryKind.File || !providers.For(root.Parent).CanCopySelectedFileLink(root)))
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, root.Name, LinkSkipMessage(root.Parent), StepOutcome.Skipped);
                Job.RootFailed(index);
                continue;
            }
            string targetDir;
            try
            {
                // Result and sync items keep their folders below the destination.
                targetDir = Job.Request.Options.Flatten || root.RelativeFolder is not { Length: > 0 } rel ? destDir : RelativeFolders.Resolve(destDir, rel);
                if (targetDir != destDir)
                {
                    if (!DestinationAllowed(root.Parent, targetDir)) { Job.RootFailed(index); continue; }
                    if (!CreateDestinationDirectory(root.Parent, targetDir, destDir, "create the destination folder")) { Job.RootFailed(index); continue; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, root.Name, "Not copied: its folder could not be created: " + ex.Message, StepOutcome.Failed);
                Job.RootFailed(index);
                continue;
            }
            var dst = Path.Combine(targetDir, name);
            if (!PathUtil.IsSameOrUnder(Path.GetFullPath(dst), destDir))
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, root.Name, "Not extracted: the name would escape the destination folder.", StepOutcome.Failed);
                Job.RootFailed(index);
                continue;
            }
            bool ok = root.IsContainer ? CopyContainer(root, dst, destDir) : CopyItem(root, dst, destDir);
            if (ok) Job.RootCompleted(index);
            else Job.RootFailed(index);
        }
        Job.TotalsFinal = true;
        Job.SetCurrent(null);
    }

    private bool DestinationAllowed(Location source, string folder)
    {
        if (DestinationRefusal(source, folder) is not { } refusal) return true;
        Job.ItemFailed();
        Issue(IssueSeverity.Error, folder, refusal, StepOutcome.Failed);
        return false;
    }

    /// <param name="destRoot">The destination the user chose: no folder below it may be a link (AC-20).</param>
    private bool CreateDestinationDirectory(Location source, string folder, string destRoot, string what) =>
        TryIo(folder, what, () =>
        {
            // Source review, an I/O failure or an error decision can change admission before this attempt.
            // Empty folders also write to the destination; do not wait for a later file-staging check.
            if (DestinationRefusal(source, folder) is { } refusal) throw new IOException(refusal);
            string full = Path.GetFullPath(folder);
            var missing = new Stack<string>();
            string cursor = full;
            while (!Directory.Exists(cursor))
            {
                missing.Push(cursor);
                cursor = Path.GetDirectoryName(cursor) ?? throw new IOException("The destination has no existing parent folder.");
            }
            foreach (string next in missing)
            {
                using var parent = Fs.HoldDirectory(cursor, destRoot);
                Fs.CreateDirectory(next);
                cursor = next;
            }
            using var final = Fs.HoldDirectory(full, destRoot);
        });

    private string? DestinationRefusal(Location source, string folder)
    {
        // Every selected recovery source matters, including one that another item has not read yet.
        // Retain the distinct parents once; do not enumerate a potentially large selection for every file.
        foreach (var parent in _sourceParents)
        {
            Job.Checkpoint();
            if (providers.Get(parent.Scheme).CheckTransferDestination(parent, folder) is { } refusal) return refusal;
        }
        // A traversed child may itself have a different provider/source from the selected root.
        return _sourceParents.Contains(source) ? null : providers.Get(source.Scheme).CheckTransferDestination(source, folder);
    }

    private void ReviewBackingSources()
    {
        // Protect every selected backing file, including the outer file of a nested container. Another selected
        // source must not be replaced by the first item in the same job. Keep identities observed before copying
        // as well as checking current paths later; a rename must not discard the earlier identity.
        var seen = new HashSet<string>(PathUtil.SafetyComparer);
        foreach (var item in Job.Request.Sources)
        {
            if (item.Parent.IsFileSystem && Job.Request.ExpectedSources?.ContainsKey(item) == true &&
                item.FileSystemPath is { } localPath)
                RememberBacking(localPath);
            for (var location = item.Parent.Container; location is not null; location = location.Container)
                if (location.IsFileSystem) RememberBacking(location.Path);
        }

        void RememberBacking(string selected)
        {
            Job.Checkpoint();
            var path = Path.GetFullPath(selected);
            if (!seen.Add(path)) return;
            var final = Fs.GetFinalPath(path);
            var identity = Fs.GetFileIdentity(final ?? path);
            // A path alone cannot follow a container renamed during a copy. Without its initial
            // stable identity, later cleanup or publication could mistake those bytes for output.
            // Refuse before opening content or creating any destination entry.
            if (string.IsNullOrEmpty(identity))
                throw new IOException("The selected source file or container identity is unavailable. The copy was stopped to preserve its bytes.");
            _backingFiles.Add(new(path, final, identity));
        }
    }

    private bool ReviewedLocalSourcesCurrent(IReadOnlyList<ItemRef> items)
    {
        if (!OperatingSystem.IsLinux() || Job.Request.ExpectedSources is not { } expected) return false;
        foreach (var item in items)
        {
            Job.Checkpoint();
            if (item.IsContainer || item.FileSystemPath is not { } path ||
                !expected.TryGetValue(item, out var review) || review is null ||
                !review.Matches(path, Fs, Job.Checkpoint)) return false;
        }
        return true;
    }

    private static string? BackingPath(ItemRef item)
    {
        if (item.FileSystemPath is { } local) return local;
        for (var location = item.Parent.Container; location is not null; location = location.Container)
            if (location.IsFileSystem && Path.IsPathFullyQualified(location.Path)) return location.Path;
        return null;
    }

    private void CheckBackingTarget(string target, bool observeCancellation = true)
    {
        if (_backingFiles.Count == 0) return;
        const string refusal = "The output would replace a source image or container file. Choose another name or destination.";
        var path = Path.GetFullPath(target);
        foreach (var backing in _backingFiles)
            if (PathUtil.SafetyComparer.Equals(path, backing.Path)) throw new IOException(refusal);
        var observed = Fs.ObserveResolvedFile(path);
        var final = observed.FinalPath;
        var identity = observed.Identity;
        foreach (var backing in _backingFiles)
        {
            if (observeCancellation) Job.Checkpoint();
            var current = Fs.ObserveResolvedFile(backing.Path);
            var currentFinal = current.FinalPath;
            var currentIdentity = current.Identity;
            // A formerly observed container that moved or changed identity may now occupy the output.
            // Missing answers are not proof that cleanup or publication would leave its bytes alone.
            if (backing.Identity is not null && !StringComparer.Ordinal.Equals(backing.Identity, currentIdentity) ||
                (backing.FinalPath is not null || backing.Identity is not null) && currentFinal is null && currentIdentity is null)
                throw new IOException("The source image or container file identity changed or can no longer be checked. The copy was stopped to preserve its bytes.");
            if (final is not null && (PathUtil.SafetyComparer.Equals(final, backing.FinalPath) ||
                    PathUtil.SafetyComparer.Equals(final, currentFinal)) ||
                identity is not null && (StringComparer.Ordinal.Equals(identity, backing.Identity) ||
                    StringComparer.Ordinal.Equals(identity, currentIdentity))) throw new IOException(refusal);
        }
    }

    private string? FindOriginMark(Location location)
    {
        // Walk to the outermost container: a marked download marks everything extracted from it, at any depth.
        for (var l = location; l is not null; l = l.Container)
        {
            if (l.IsFileSystem)
            {
                var m = Fs.ReadOriginMark(l.Path);
                if (m is not null) return m;
            }
            if (providers.TryGet(l.Scheme, out var p) && p is IOriginMarkSource s && s.GetOriginMark(l) is { } mark) return mark;
        }
        return null;
    }

    private static string LinkSkipMessage(Location parent) =>
        parent.Scheme is Schemes.Archive or Schemes.Zip
            ? "Links inside archives are not followed or extracted."
            : "Links are not followed implicitly while copying; open the target explicitly to copy its contents.";

    private bool CopyContainer(ItemRef dir, string dst, string destRoot)
    {
        var provider = providers.Get(dir.Parent.Scheme);
        var location = provider.GetChildLocation(dir);
        if (location is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dir.Name, "This folder cannot be opened for copying.", StepOutcome.Failed);
            return false;
        }
        // A descendant can be a different mount or a link into the recovery source's disk.
        // The admitted root does not establish where this particular folder writes.
        if (!DestinationAllowed(dir.Parent, dst)) return false;
        if (!Directory.Exists(dst) && !CreateDestinationDirectory(dir.Parent, dst, destRoot, "create a folder")) return false;
        IDisposable heldDirectory;
        try { heldDirectory = Fs.HoldDirectory(dst, destRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dst, "Not extracted: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        using var directoryLease = heldDirectory;
        var children = new List<EntryData>();
        var sink = new ListSink(children);
        try
        {
            provider.EnumerateAsync(location, sink, Job.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dir.Name, "The folder could not be read: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        // A non-fatal listing problem can leave members unknown. Keep the readable members, but never claim the
        // entire root arrived (a remote move uses that claim before considering deletion of its source).
        foreach (string warning in sink.Issues)
            Issue(IssueSeverity.Warning, dir.Name, "Folder listing warning: " + warning, StepOutcome.PartiallyApplied);
        bool all = sink.Issues.Count == 0;
        foreach (var c in children)
        {
            Job.Checkpoint();
            if (SafeNames.Validate(c.Name) is { } bad)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, c.Name, "Not extracted: " + bad, StepOutcome.Failed);
                all = false;
                continue;
            }
            var childDst = Path.Combine(dst, c.Name);
            if (!PathUtil.IsSameOrUnder(Path.GetFullPath(childDst), destRoot))
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, c.Name, "Not extracted: the name would escape the destination folder.", StepOutcome.Failed);
                all = false;
                continue;
            }
            // Link targets require an explicit scope choice; folder links can also recurse back up the tree.
            if (c.Has(EntryFlags.Link))
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, c.Name, LinkSkipMessage(location), StepOutcome.Skipped);
                all &= Job.Kind != JobKind.Move;
                continue;
            }
            // "Only files matching": the others stay where they are, and so does their folder when moving.
            if (!c.IsContainer && Job.Request.Options.Filter is { } filter && !filter.IsMatch(c.Name))
            {
                all &= Job.Kind != JobKind.Move;
                continue;
            }
            var child = provider.GetItemRef(location, c);
            Job.Checkpoint();
            if ((child.Flags & EntryFlags.Link) != 0)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, c.Name, LinkSkipMessage(child.Parent), StepOutcome.Skipped);
                all &= Job.Kind != JobKind.Move;
                continue;
            }
            all &= c.IsContainer ? CopyContainer(child, childDst, destRoot) : CopyItem(child, childDst, destRoot);
        }
        return all;
    }

    private bool ReviewedDestinationCurrent()
    {
        if (Job.Request.ExpectedDestinationPath is not { } review) return true;
        try
        {
            if (review.Matches(Fs, Job.Checkpoint)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        Issue(IssueSeverity.Error, review.Directory,
            "The destination folder changed or could not be checked. Review the extraction again.", StepOutcome.CanceledBeforeChange);
        return false;
    }

    private bool CopyItem(ItemRef item, string dst, string destRoot)
    {
        Job.SetCurrent(item.Name);
        IDisposable heldDirectory;
        try { heldDirectory = Fs.HoldDirectory(Path.GetDirectoryName(dst)!, destRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dst, "Not extracted: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        using var directoryLease = heldDirectory;
        var provider = providers.Get(item.Parent.Scheme);
        var target = dst;
        bool replace = false;
        var existing = Fs.TryGetInfo(dst);
        FileTreeReview? targetReview = null;
        QuestionReview? atQuestion = null;
        if (existing is not null)
        {
            var incoming = new FileSystemItemInfo(item.Name, false, false, item.Size, item.Modified > 0 ? new DateTime(item.Modified, DateTimeKind.Utc) : DateTime.MinValue, DateTime.MinValue, FileAttributes.Normal);
            // What this file system cannot replace bound to its review (a link, or on Linux, macOS or a network share, by
            // the owner's policy) is not offered for replacement, and a policy to replace asks instead: before anything
            // is extracted, not refused after it.
            bool efs = IsEfsProtected(existing);
            bool replaceable = !existing.IsDirectory && !existing.IsLink && !efs &&
                (_guardedMixed
                    ? LinuxCopyArtifact.CanGuardedReplace(Job.Request.ExpectedDestinationPath!, dst, null)
                    : Fs.CanReplaceReviewed(dst));
            var policy = Job.Request.Options.Conflicts;
            if (!replaceable && policy is ConflictPolicy.Replace or ConflictPolicy.ReplaceIfNewer) policy = ConflictPolicy.Ask;
            DecisionAction Ask(FileSystemItemInfo shown)
            {
                var request = new ConflictRequest(efs ? "The destination uses Windows EFS" : "An item with this name already exists", Path.GetFileName(dst), incoming, shown, item.Name, dst,
                    replaceable, false, shown.IsDirectory, incoming.ModifiedUtc > shown.ModifiedUtc, Path.GetFileName(Unique(dst)), null);
                atQuestion = ReviewAtQuestion(request, dst);
                return Job.Ask(request).Action;
            }
            var action = policy switch
            {
                ConflictPolicy.Skip => DecisionAction.Skip,
                ConflictPolicy.Replace => DecisionAction.Replace,
                ConflictPolicy.KeepBothRenameIncoming => DecisionAction.KeepBothRenameIncoming,
                ConflictPolicy.ReplaceIfNewer => incoming.ModifiedUtc > existing.ModifiedUtc.AddSeconds(2) ? DecisionAction.Replace : DecisionAction.Skip,
                _ => Ask(existing),
            };
            if (action == DecisionAction.ReplaceIfNewer) action = incoming.ModifiedUtc > existing.ModifiedUtc ? DecisionAction.Replace : DecisionAction.Skip;
            // An answer given for all conflicts can say Replace where nothing may be replaced here.
            if (!replaceable && action == DecisionAction.Replace) action = DecisionAction.KeepBothRenameIncoming;
            switch (action)
            {
                case DecisionAction.Skip:
                    Job.ItemSkipped();
                    return false;
                case DecisionAction.Replace when !existing.IsDirectory:
                    replace = true;
                    break;
                case DecisionAction.KeepBothRenameIncoming:
                    target = Unique(dst);
                    break;
                case DecisionAction.CancelJob:
                    throw new OperationCanceledException();
                default:
                    Job.ItemSkipped();
                    return false;
            }
        }
        try { CheckBackingTarget(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, "Not copied: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        if (replace && (targetReview = ReviewForReplacement(dst, existing!, atQuestion)) is null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, dst, ChangedSinceQuestion, StepOutcome.CanceledBeforeChange);
            return false;
        }
        IContentSource? content;
        try
        {
            // Read once from start to end: a large archive member is then decompressed straight into the copy.
            content = OpenExtractionSource(provider, item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, item.Name, "Could not read the item: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        if (content is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, item.Name, "This item has no readable content (for example an encrypted archive entry).", StepOutcome.Failed);
            return false;
        }
        using var heldSource = content as LinuxReviewedFileContentSource;
        LinuxCopyArtifact? guarded = null;
        try
        {
            if (_guardedMixed)
                guarded = new LinuxCopyArtifact(Journal, BackingPath(item)!, target, target,
                    Job.Request.ExpectedDestinationPath!, anonymous: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!ReferenceEquals(content, heldSource)) content.Dispose();
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, "The reviewed destination could not be held: " + ex.Message, StepOutcome.Failed);
            return false;
        }
        using var guardedArtifact = guarded;
        var dir = Path.GetDirectoryName(target)!;
        var staged = Path.Combine(dir, $"{JournalRecovery.StagedPrefix}{Job.ShortId}-{Interlocked.Increment(ref _staged)}.tmp");
        bool stagedOwned = false;
        void DiscardOwnedStaging()
        {
            if (!stagedOwned) return;
            try
            {
                // Creation ownership does not authorize deleting a source container renamed into this path later.
                // Cleanup still runs during cancellation, while backing identity/path checks remain required.
                CheckBackingTarget(staged, observeCancellation: false);
                File.Delete(staged);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        long written = 0;
        IReadOnlyList<(long Offset, long Length)>? lost = null;
        string? caveat = null;
        // A source that can be read at any offset and describes its version can resume after a dropped connection or a
        // phone that locked part way; any other source fails the item as before.
        ContentRevision? revision = null;
        long? expectedLength = null;
        bool partial = content is IPartialContent;
        bool resumable = false;
        int failures = 0;
        void DisposeContent()
        {
            // Clear ownership before calling a provider that may throw during disposal.
            var owned = content;
            content = null;
            if (!ReferenceEquals(owned, heldSource)) owned?.Dispose();
        }
        void CheckLength()
        {
            Job.Checkpoint();
            long stated = content!.Length;
            if (stated < -1 || expectedLength is { } expected && stated >= 0 && stated != expected)
                throw new IOException("The source length changed or contradicts its copy revision.");
        }
        void RetainVersion()
        {
            revision = content!.GetRevision();
            if (heldSource is not null) _originMark = heldSource.ReadOriginMark();
            long stated = content.Length;
            if (revision is { Length: < -1 }) throw new IOException("The source stated an invalid copy revision length.");
            // Progressive archive members enforce their own declared-size slack, ratio and checksum limits.
            // Ordinary providers must deliver exactly the version/length they opened, even without read-back.
            expectedLength = content is Content.ProgressiveContent ? null
                : revision is { Length: >= 0 } r ? r.Length : stated >= 0 ? stated : null;
            partial = content is IPartialContent;
            resumable = content.CanSeek && revision is { Length: >= 0 } && !partial && heldSource is null;
            CheckLength();
        }
        try
        {
            try
            {
                // Keep metadata admission inside the lifetime/cleanup scope too: a refused query still closes its content.
                RetainVersion();
                // Conflict decisions and opening/querying content can take time or change topology.
                // Revalidate the actual staging folder before creating a file there.
                if (!DestinationAllowed(item.Parent, dir)) return false;
                heldSource?.CheckStillReviewed();
                CheckBackingTarget(target);
                // Durable once per folder, so recovery finds staged leftovers there.
                if (guarded is null && _stagingDirs.Add(dir)) Journal.StagingDirectory(dir);
                using (var outStream = guarded is null
                    ? new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.SequentialScan)
                    : new FileStream(guarded.Create(), FileAccess.ReadWrite, 1, false))
                {
                    if (guarded is null) stagedOwned = true;
                    else guarded.Record(outStream.SafeFileHandle);
                    // The folder's name is held, but while it was empty a standard user could have made it a mount point
                    // to another folder for an elevated FileCat to write into. With this file in it, it can no longer
                    // become one; if it already had, nothing is written there (AC-20).
                    if (Fs.HeldDirectoryRedirected(directoryLease))
                        throw new IOException("The destination folder became a link before anything was written; nothing was written through it.");
                    var buffer = CopyBuffer;
                    var pace = new TransferPace();
                    while (true)
                    {
                        CheckLength();
                        int want = expectedLength is { } length && length - written < buffer.Length
                            ? (int)(length - written) + 1 : buffer.Length;
                        int n;
                        try
                        {
                            n = content!.Read(written, buffer.AsSpan(0, want));
                        }
                        catch (Exception ex) when (resumable && ex is IOException or UnauthorizedAccessException)
                        {
                            DisposeContent();
                            content = Resume(provider, item, ex, ++failures, revision!.Value, outStream, ref written);
                            if (content is null)
                            {
                                // Skipped: the item fails, and its partial copy goes.
                                throw new SkippedTransferException(ex);
                            }
                            // Resume may have explicitly restarted a changed file. Retain the version supplying this
                            // new copy, rather than attaching the interrupted version to read-back or remote deletion.
                            RetainVersion();
                            continue;
                        }
                        CheckLength();
                        if (n < 0 || n > want || written > long.MaxValue - n || expectedLength is { } expected && n > expected - written)
                            throw new IOException("The source exceeded its copy length or returned an invalid read count.");
                        if (n == 0)
                        {
                            if (expectedLength is { } exact && written != exact)
                                throw new IOException("The source ended before its copy length.");
                            break;
                        }
                        outStream.Write(buffer, 0, n);
                        written += n;
                        Job.AddBytes(n);
                        Job.AddDataProcessed(n);
                        Job.Throttle(written, pace);
                    }
                    CheckLength();
                    if (content is not Content.ProgressiveContent && content.Length is >= 0 and var finalLength && finalLength != written)
                        throw new IOException("The source ended at a different length than it states.");
                    // Some providers query a server here. One final query covers the whole copy, avoiding a query per buffer.
                    // This is weak provider evidence; it cannot detect a change that restores the original revision.
                    if (content!.GetRevision() != revision) throw new IOException("The source revision changed during copying.");
                    lost = (content as IPartialContent)?.MissingRanges;
                    caveat = (content as IPartialContent)?.Caveat;
                    // Through the open handle: no second open, and later writes on it cannot change the time. The time is the
                    // one the source stated when this content was opened, where it gives one: an FTP server's listing may
                    // carry only the minute, or for older files the day, where its MDTM gives the second (I43).
                    long modified = revision is { ModifiedTicks: > MinimumFileTimeTicks } stated ? stated.ModifiedTicks : item.Modified;
                    if (modified > 0) File.SetLastWriteTimeUtc(outStream.SafeFileHandle, new DateTime(modified, DateTimeKind.Utc));
                    if (guarded is not null) outStream.Flush(true);
                }
                if (_originMark is not null)
                {
                    // Origin attributes are writes too: reading or querying content may have changed admission.
                    if (DestinationRefusal(item.Parent, dir) is { } refusal) throw new IOException(refusal);
                    if (guarded is null) CheckBackingTarget(staged);
                    if (!(guarded?.WriteOriginMark(_originMark) ?? Fs.WriteOriginMark(staged, _originMark)))
                        Issue(IssueSeverity.Warning, item.Name, "Security metadata lost: the download origin (Mark of the Web) could not be written to the extracted file.", StepOutcome.Committed);
                }
                guarded?.Flush();
                // "Read back and compare content", before the copy takes its name. Recovered content with lost parts reads the
                // same guesses again, so it is not read back; its caveat says what it is.
                if (Job.Request.Options.Verify == VerifyMode.ReadBack && !partial)
                {
                    DisposeContent();
                    if (guarded is null) CheckBackingTarget(staged);
                    if (VerifyCopy(provider, item, staged, written, revision, guarded) is not true and var verified)
                    {
                        Job.AddBytes(-written);
                        DiscardOwnedStaging();
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, item.Name, verified is false
                            ? "Read-back verification found different content; the copy was discarded."
                            : "Not copied: the source could not be read again to verify the copy, so the copy was discarded.", verified is false ? StepOutcome.Failed : StepOutcome.Skipped);
                        return false;
                    }
                }
            }
            finally
            {
                DisposeContent();
            }
            // Reading, verification or closing a provider can change the path. Refuse before publication and use
            // the same owned-staging/progress cleanup as other failed copies. Separate checks are not atomic rename.
            if (guarded is null) CheckBackingTarget(staged);
            CheckBackingTarget(target);
            heldSource?.CheckStillReviewed();
            if (guarded is not null && (!guarded.IsNamedAt(target) || !guarded.ParentStillNamed()))
                throw new IOException("The held copy stage or reviewed destination folder changed before publication.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            Job.AddBytes(-written);
            DiscardOwnedStaging();
            if (ex is OperationCanceledException) throw;
            Job.ItemFailed();
            if (ex is SkippedTransferException skipped)
                Issue(IssueSeverity.Error, item.Name, "Not copied: the transfer stopped part way and was skipped: " + ErrorText.Describe(skipped.InnerException!), StepOutcome.Skipped);
            else Issue(IssueSeverity.Error, item.Name, "Could not extract: " + ErrorText.Describe(ex), StepOutcome.Failed);
            return false;
        }
        catch
        {
            // Keep the original unexpected failure, but release the owned partial copy and its progress first.
            Job.AddBytes(-written);
            DiscardOwnedStaging();
            throw;
        }
        // Publishing a new item is group-committed like local copies (plan §9.3); replacing one is flushed first.
        int step = Journal.Intent(replace ? "replace" : "publish", item.Name, target,
            guarded is null ? staged : null, durable: replace);
        bool refused = false, retained = false;
        string? replaceRefusal = null;
        bool ok = TryIo(target, "publish the extracted item", () =>
        {
            // Every retry is a new publication attempt; the preceding failure or decision can change aliases.
            // A successful staging check does not admit a later publication after content/decision work.
            // Check again inside the retry action; a changed or unknown source disk must still refuse.
            if (DestinationRefusal(item.Parent, dir) is { } refusal) throw new IOException(refusal);
            if (Job.Request.ExpectedDestinationPath is { } reviewed && !reviewed.Matches(Fs, Job.Checkpoint))
                throw new IOException("The destination folder changed after the review; nothing more is published there.");
            heldSource?.CheckStillReviewed();
            CheckBackingTarget(target);
            if (guarded is null) CheckBackingTarget(staged);
            else if (!guarded.IsNamedAt(target) || !guarded.ParentStillNamed())
                throw new IOException("The held copy stage or reviewed destination folder changed before publication.");
            if (replace)
            {
                // It binds the reviewed identity and bytes (or length and time) through its own held handle.
                var bound = guarded is null
                    ? ReplaceReviewed(staged, target, targetReview, step)
                    : guarded.PublishReplace(target, targetReview, step, Job.Token);
                // Held open by another program: asked as in use, and Retry tries the same replacement again.
                if (bound.InUse is { } busy) throw busy;
                if (!bound.Published)
                {
                    refused = true;
                    replaceRefusal = bound.Reason;
                    retained = bound.RetainedPath is not null;
                    if (bound.RetainedPath is not null)
                        Issue(IssueSeverity.Warning, bound.RetainedPath,
                            "The original destination remains at this recovery name.", StepOutcome.PartiallyApplied);
                }
                else ReportRetained(bound, "The replaced destination remains at this recovery name.", target);
                return;
            }
            if (guarded is null) Fs.Move(staged, target, replaceExisting: false);
            else guarded.PublishNoReplace(target);
        });
        ok &= !refused;
        // Moved aside and unable to return to its name, the original is a partial change, never one canceled before any
        // (review finding W9 of f134ba37).
        var unpublished = guarded is { Published: true } or { ReplacementTouchedNamespace: true }
            ? StepOutcome.Uncertain : retained ? StepOutcome.PartiallyApplied : StepOutcome.CanceledBeforeChange;
        if (ok && guarded is not null &&
            (!guarded.IsNamedAt(target) || !guarded.ParentStillNamed() ||
             Job.Request.ExpectedDestinationPath is { } reviewed && !reviewed.Matches(Fs, Job.Checkpoint)))
        {
            ok = false;
            Journal.RequireRecovery();
            Issue(IssueSeverity.Error, target,
                "The destination changed after publication. Review the retained journal and filesystem.",
                StepOutcome.Uncertain);
        }
        if (!ok && unpublished == StepOutcome.Uncertain) Journal.RequireRecovery();
        Journal.Done(step, ok ? StepOutcome.Committed : guarded is not null ? unpublished : refused ? unpublished : StepOutcome.Failed);
        if (!ok)
        {
            Job.AddBytes(-written);
            DiscardOwnedStaging();
            Job.ItemFailed();
            if (refused) Issue(IssueSeverity.Warning, target,
                "Not replaced: " + (replaceRefusal ?? "the destination's complete bytes or identity changed after the conflict review, or could not be read completely."),
                unpublished);
            return false;
        }
        guarded?.Confirm();
        Job.ItemDone();
        // A recovered file with lost parts is still worth having, but never passed off as complete (plan §17.1).
        if (caveat is not null)
            Issue(IssueSeverity.Warning, item.Name, caveat + (lost is { Count: > 0 } ? " " + PartialContent.Describe(lost, written) : ""), StepOutcome.Committed);
        else if (lost is { Count: > 0 })
            Issue(IssueSeverity.Warning, item.Name, PartialContent.Describe(lost, written) + " Check the file before relying on it.", StepOutcome.Committed);
        return true;
    }

    /// <summary>
    /// "Read back and compare content" (plan §9.2): the source is read again from its provider — downloaded again from a
    /// server, decompressed again from an archive — and compared with the copy on disk by SHA-256. False: they differ;
    /// null: the source could not be read again and the user skipped.
    /// </summary>
    private bool? VerifyCopy(ResourceProvider provider, ItemRef item, string staged, long length,
        ContentRevision? copiedRevision, LinuxCopyArtifact? guarded = null)
    {
        Job.SetCurrent(item.Name + " (verifying)");
        Job.AddVerifyTotal(2 * length);
        while (true)
        {
            long verified = 0, streamDone = 0;
            void Progress(long done)
            {
                long advanced = done - streamDone;
                Job.AddVerified(advanced);
                Job.AddDataProcessed(advanced);
                verified += advanced;
                streamDone = done;
            }
            try
            {
                byte[] theirs;
                using (var again = OpenExtractionSource(provider, item) ?? throw new IOException("The item has no readable content any more."))
                    theirs = HashContent(again, length, copiedRevision, Progress);
                streamDone = 0;
                var ours = guarded is null
                    ? PortableFileOperations.HashFile(staged, System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token, Progress, length)
                    : Convert.FromHexString(guarded.Hash(Progress, Job.Token));
                return theirs.AsSpan().SequenceEqual(ours);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                // A second attempt reads both again: this one's reading does not count.
                Job.AddVerified(-verified);
                var d = Job.Ask(new ErrorRequest("Could not verify the copy", $"{item.Name}: {ErrorText.Describe(ex)}", item.Name, CanRetry: true, ErrorText.Classify(ex)));
                if (d.Action == DecisionAction.Retry) continue;
                Job.AddVerifyTotal(-2 * length);
                if (d.Action == DecisionAction.Skip) return null;
                throw new OperationCanceledException();
            }
            catch
            {
                Job.AddVerified(-verified);
                Job.AddVerifyTotal(-2 * length);
                throw;
            }
        }
    }

    private byte[] HashContent(IContentSource source, long length, ContentRevision? copiedRevision, Action<long> progress)
    {
        var revision = source.GetRevision();
        if (copiedRevision is not null && revision != copiedRevision) throw new IOException("The source revision changed before read-back verification.");
        void CheckVersion()
        {
            Job.Checkpoint();
            long stated = source.Length;
            if (stated >= 0 && stated != length ||
                revision is { } r && r.Length != length ||
                source is IPartialContent partial && (partial.MissingRanges.Count != 0 || partial.Caveat is not null))
                throw new IOException("The source changed or is incomplete during read-back verification.");
        }
        CheckVersion();
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = CopyBuffer; // The copy that read into it has finished.
        long offset = 0;
        while (true)
        {
            CheckVersion();
            int want = length - offset < buffer.Length ? (int)(length - offset) + 1 : buffer.Length;
            int n = source.Read(offset, buffer.AsSpan(0, want));
            CheckVersion();
            if (n < 0 || n > want || n > length - offset) throw new IOException("The source exceeded its read-back length or returned an invalid read count.");
            if (n == 0)
            {
                if (offset != length) throw new IOException("The source ended before its read-back length.");
                break;
            }
            hash.AppendData(buffer, 0, n);
            offset += n;
            progress(offset);
        }
        // Some real providers query a server for revisions. Check the complete read once more, without adding a
        // network metadata request for every buffer. This remains weak provider evidence, not an atomic snapshot.
        if (source.GetRevision() != revision) throw new IOException("The source revision changed during read-back verification.");
        return hash.GetHashAndReset();
    }

    private const int ResumeCheckBytes = 64 * 1024;

    private IContentSource? OpenExtractionSource(ResourceProvider provider, ItemRef item)
    {
        // A reviewed local source is read through its held review; an archive or provider member through main's
        // operation-scoped reader (Windows extraction reads through the unprotected-output route there).
        if (item.Parent.IsFileSystem)
        {
            if (Job.Request.ExpectedSources?.TryGetValue(item, out var reviewed) == true &&
                item.FileSystemPath is { } path)
                return new LinuxReviewedFileContentSource(path, reviewed, Fs, Job.Checkpoint);
            if (Job.Request.RequireSourceListingRevision)
                throw new IOException("A selected local source lacks a held file review.");
        }
        var opened = ArchiveReadOperation.OpenContent(provider, item, _archiveRead ??= new(Job.Token) { Lasting = true },
            OperatingSystem.IsWindows() ? ContentOutputKind.Extraction : null, out _);
        return Content.ProgressiveContent.Sequential(opened);
    }

    /// <summary>
    /// After the source failed part way (plan §14: "verify resumable partial content before reuse"): the first failure
    /// retries on its own after a second, later ones ask. The part already copied is kept only when the source is
    /// provably the same file: the same size and time, and its first 64 KiB and the last 64 KiB before the break read the
    /// same. Otherwise the copy starts again from the beginning, and the job says so. Returns null when the user skips.
    /// </summary>
    private IContentSource? Resume(ResourceProvider provider, ItemRef item, Exception error, int failures, ContentRevision revision, FileStream staged, ref long written)
    {
        while (true)
        {
            if (failures > 1)
            {
                var d = Job.Ask(new ErrorRequest("The transfer stopped part way",
                    $"{ErrorText.Describe(error)} {written:N0} of {revision.Length:N0} bytes were copied. Retry continues where it stopped once FileCat has checked that the file is unchanged.",
                    item.Name, CanRetry: true, "transfer"));
                if (d.Action == DecisionAction.Skip) return null;
                if (d.Action != DecisionAction.Retry) throw new OperationCanceledException();
            }
            else
            {
                Job.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
            }
            Job.Checkpoint();
            IContentSource? next = null;
            try
            {
                next = OpenExtractionSource(provider, item) ?? throw new IOException("The item has no readable content any more.");
                if (Unchanged(next, revision, staged, written))
                {
                    staged.Position = written;
                    Issue(IssueSeverity.Info, item.Name, $"The transfer was interrupted and resumed at {written:N0} bytes, after the part already copied was checked against the source.", StepOutcome.Committed);
                }
                else
                {
                    Job.AddBytes(-written);
                    written = 0;
                    staged.SetLength(0);
                    staged.Position = 0;
                    Issue(IssueSeverity.Info, item.Name, "The transfer was interrupted, and the file could not be shown to be unchanged at its source, so it was copied again from the start.", StepOutcome.Committed);
                }
                var resumed = next;
                next = null; // The caller takes ownership only after every admission check succeeds.
                return resumed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex;
                failures = Math.Max(failures + 1, 2);
            }
            finally
            {
                next?.Dispose();
            }
        }
    }

    /// <summary>
    /// The same size and time, and the start and the bytes just before <paramref name="written"/> read the same from both.
    /// The start holds a file's metadata: an iPhone, reconnected, sends some photos again with other bytes there at the
    /// same size and time, which a check of the bytes before the break alone took for the same file. The start is read
    /// first, so a device that reads only forward goes through the part already copied once, as before.
    /// </summary>
    private static bool Unchanged(IContentSource source, ContentRevision revision, FileStream staged, long written)
    {
        if (source.GetRevision() is not { } now || now != revision || written > now.Length) return false;
        int n = (int)Math.Min(ResumeCheckBytes, written);
        int head = (int)Math.Min(ResumeCheckBytes, written - n);
        return ReadsTheSame(source, staged, 0, head) && ReadsTheSame(source, staged, written - n, n);
    }

    private static bool ReadsTheSame(IContentSource source, FileStream staged, long offset, int count)
    {
        if (count == 0) return true;
        var theirs = new byte[count];
        var ours = new byte[count];
        for (int done = 0; done < count;)
        {
            int got = source.Read(offset + done, theirs.AsSpan(done));
            if (got <= 0 || got > count - done) return false;
            done += got;
        }
        staged.Position = offset;
        staged.ReadExactly(ours);
        return theirs.AsSpan().SequenceEqual(ours);
    }

    /// <summary>The user skipped an item whose transfer stopped part way.</summary>
    private sealed class SkippedTransferException(Exception inner) : IOException(inner.Message, inner);

    private string Unique(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        return Path.Combine(dir, PathUtil.MakeUniqueName(Path.GetFileName(path), n => File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n))));
    }

    private sealed class ListSink(List<EntryData> list) : IEnumerationSink
    {
        public List<string> Issues { get; } = [];
        public bool Whole => true;
        public void AddBatch(ReadOnlySpan<EntryData> entries)
        {
            foreach (var e in entries) list.Add(e);
        }

        public void ReportIssue(string message) => Issues.Add(message);
    }
}

/// <summary>Validation of member names from untrusted containers before they touch the file system (plan §15).</summary>
/// <summary>Folders recreated below a destination (result sets, synchronization): every segment is a plain name.</summary>
public static class RelativeFolders
{
    /// <summary>The folder below <paramref name="destination"/>; throws <see cref="ArgumentException"/> when a segment is unsafe.</summary>
    public static string Resolve(string destination, string relative)
    {
        var dir = destination;
        foreach (var segment in relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (SafeNames.Validate(segment) is { } bad) throw new ArgumentException($"The folder \"{segment}\" is not recreated: {bad}");
            dir = Path.Combine(dir, segment);
        }
        if (!PathUtil.IsSameOrUnder(Path.GetFullPath(dir), destination)) throw new ArgumentException("The folder would escape the destination.");
        return dir;
    }
}

public static class SafeNames
{
    public static string? Validate(string name)
    {
        if (string.IsNullOrEmpty(name)) return "the name is empty.";
        if (name is "." or "..") return "\".\" and \"..\" are not allowed.";
        if (name.Contains('/') || name.Contains('\\')) return "the name contains a path separator.";
        if (name.Contains(':')) return "the name contains ':' (alternate data streams or drive references are not extracted).";
        if (Path.IsPathRooted(name)) return "absolute paths are not extracted.";
        return PathUtil.ValidateNewName(name);
    }
}
