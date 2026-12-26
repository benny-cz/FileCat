using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Selection;
using FileCat.Core.Threading;

namespace FileCat.Transfers;

public enum LocalCopyDestinationMode { AskIfAmbiguous, IntoFolder, ExactName }

public sealed record LocalCopyOptions(
    ConflictPolicy Conflicts = ConflictPolicy.Ask,
    VerifyMode Verify = VerifyMode.Native,
    Mask? Filter = null,
    long RateLimit = 0,
    bool Flatten = false);

public sealed record LocalCopyInput(
    string DestinationText,
    LocalCopyDestinationMode Mode,
    bool IncludeHidden = true,
    LocalCopyOptions? Options = null,
    bool UsePanelSuggestion = false,
    bool ExpandPath = false,
    JobKind Kind = JobKind.Copy,
    bool RequireSameParent = false,
    bool ReviewSameItem = false);

public sealed record LocalCopyMapping(string Source, string Destination, bool DestinationExists,
    bool MergesDirectory = false);

public sealed class LocalCopyReview
{
    internal LocalCopyReview(LocalCopyDraft draft, int revision, LocalCopyInput input, int rootCount,
        LocalizedText? problem, LocalCopyDestination? destination = null,
        IReadOnlyDictionary<ItemRef, SourcePathReview>? sources = null, bool[]? existingLeaves = null, int skippedLinks = 0,
        int unreadable = 0, string? firstUnreadable = null, int newRelativeFolders = 0,
        IReadOnlyDictionary<string, DestinationPathReview>? existingRelativeFolders = null,
        IReadOnlyDictionary<ItemRef, ReviewedSourceTree>? sourceTrees = null,
        IReadOnlySet<string>? absentDirectoryTargets = null,
        IReadOnlyDictionary<string, SourcePathReview>? sourceDirectories = null,
        IReadOnlyDictionary<string, SourcePathReview>? sourceEntries = null,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? sourceChildren = null)
    {
        SkippedLinkCount = skippedLinks;
        UnreadableCount = unreadable;
        FirstUnreadable = firstUnreadable;
        NewRelativeFolderCount = newRelativeFolders;
        ExistingRelativeFolders = existingRelativeFolders;
        Draft = draft;
        Revision = revision;
        Input = input;
        RootCount = rootCount;
        Problem = problem;
        Mapping = destination;
        Sources = sources;
        SourceTrees = sourceTrees;
        ExistingLeaves = existingLeaves;
        AbsentDirectoryTargets = absentDirectoryTargets;
        SourceDirectories = sourceDirectories;
        SourceEntries = sourceEntries;
        SourceChildren = sourceChildren;
    }

    internal LocalCopyDraft Draft { get; }
    internal LocalCopyDestination? Mapping { get; }
    internal IReadOnlyDictionary<ItemRef, SourcePathReview>? Sources { get; }
    internal IReadOnlyDictionary<ItemRef, ReviewedSourceTree>? SourceTrees { get; }
    internal bool[]? ExistingLeaves { get; }
    internal IReadOnlyDictionary<string, DestinationPathReview>? ExistingRelativeFolders { get; }
    internal IReadOnlySet<string>? AbsentDirectoryTargets { get; }
    internal IReadOnlyDictionary<string, SourcePathReview>? SourceDirectories { get; }
    internal IReadOnlyDictionary<string, SourcePathReview>? SourceEntries { get; }
    internal IReadOnlyDictionary<string, IReadOnlySet<string>>? SourceChildren { get; }
    internal IReadOnlyList<int>? ActionablePositions { get; init; }
    internal IReadOnlyDictionary<ItemRef, string>? ReviewedIncomingNames { get; init; }
    public int SameItemSkipped { get; init; }

    /// <summary>
    /// Links in a reviewed Linux copy: the copy keeps them at their source (it cannot yet create a link it can prove it
    /// made), copies the other items and reports each link in Operations.
    /// </summary>
    public int SkippedLinkCount { get; }

    /// <summary>
    /// Sources this account cannot read (a file it may not open, a folder it may not list), found while reviewing: the copy
    /// would fail for them, so the review says so before it starts (the third review). The first one is named.
    /// </summary>
    public int UnreadableCount { get; }
    public string? FirstUnreadable { get; }
    /// <summary>New reviewed result or source-tree folders planned under the destination.</summary>
    public int NewRelativeFolderCount { get; }
    /// <summary>Existing result or merge folders whose identities a reviewed copy must preserve.</summary>
    public int ExistingRelativeFolderCount => ExistingRelativeFolders?.Count ?? 0;

    /// <summary>How many of the reviewed targets already exist (Operations asks about each), and the first of them.</summary>
    public int ExistingTargetCount => ExistingLeaves?.Count(exists => exists) ?? 0;

    public int FirstExistingTarget => ExistingLeaves is { } leaves ? Array.IndexOf(leaves, true) : -1;

    public Guid CaptureId => Draft.CaptureId;
    public int Revision { get; }
    public LocalCopyInput Input { get; }
    public int RootCount { get; }
    public LocalizedText? Problem { get; }
    public Location? Destination => Mapping?.Location;
    public string? NewName => Mapping?.NewName;
    public string? ExistingAncestor => Mapping?.Evidence.ExistingAncestor;
    public bool CreatesFolder => Mapping?.Evidence.CreatesDirectory == true;
    public bool IsPrepared => Mapping is not null && Sources is not null && Problem is null;
}

/// <summary>Owner-loop local transfer review. Each probe retains its own selection lease until its worker returns.</summary>
public sealed class LocalCopyDraft : IDisposable
{
    private readonly ListingModel _source;
    private readonly Location _sourceLocation;
    private readonly SelectionSnapshot _roots;
    private readonly int _visibleCount, _generation, _view, _focus;
    private readonly long _markRevision;
    private readonly bool _pinnedSelection;
    private readonly Location? _suggestion;
    private readonly Func<bool>? _suggestionIsCurrent;
    private readonly IUiDispatcher _owner;
    private readonly DeviceIoScheduler _io;
    private readonly IFileSystemOperations _files;
    private readonly Func<string, LocalizedText?>? _pathRefusal;
    private CancellationTokenSource? _probe;
    private int _revision;
    private long _preparationState;
    private bool _submitted, _disposed;

    private LocalCopyDraft(ListingModel source, Location sourceLocation, SelectionSnapshot roots, int visibleCount,
        Location? suggestion, Func<bool>? suggestionIsCurrent, IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files,
        Func<string, LocalizedText?>? pathRefusal, int generation, long markRevision, int appliedView, int focusedStore,
        bool pinnedSelection = false)
    {
        _source = source;
        _sourceLocation = sourceLocation;
        _roots = roots;
        _visibleCount = visibleCount;
        _generation = generation;
        _markRevision = markRevision;
        _pinnedSelection = pinnedSelection;
        _view = appliedView;
        _focus = focusedStore;
        _suggestion = suggestion;
        _suggestionIsCurrent = suggestionIsCurrent;
        _owner = owner;
        _io = io;
        _files = files;
        _pathRefusal = pathRefusal;
    }

    public static LocalCopyDraft? Capture(ListingModel source, Location? suggestion, Func<bool>? suggestionIsCurrent,
        IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files, Func<string, LocalizedText?>? pathRefusal = null,
        bool pinCapturedSelection = false)
    {
        if (!owner.CheckAccess()) throw Fault.New<InvalidOperationException>(DraftsMsg.CaptureListingItsOwningLoopText);
        if (source.Location is not { } location ||
            !location.IsFileSystem && !ResultSetProvider.IsResultSet(location) ||
            source.CaptureTransferRoots() is not { } selection) return null;
        return new(source, location, selection.Roots, selection.VisibleRoots, suggestion, suggestionIsCurrent, owner, io, files,
            pathRefusal, source.Generation, source.MarkRevision, source.AppliedViewSpecVersion,
            source.HasMarks ? -1 : source.FocusedStoreIndex, pinCapturedSelection);
    }

    /// <summary>
    /// A named internal clipboard keeps the captured roots after panel navigation. Its own lease stays with the caller;
    /// this draft retains another one and still reads fresh native source and destination evidence before admission.
    /// </summary>
    public static LocalCopyDraft CapturePinned(SelectionSnapshot roots, ListingModel source, Location sourceLocation,
        int visibleRoots, Location? suggestion, Func<bool>? suggestionIsCurrent, IUiDispatcher owner,
        DeviceIoScheduler io, IFileSystemOperations files, Func<string, LocalizedText?>? pathRefusal = null)
    {
        if (!owner.CheckAccess()) throw Fault.New<InvalidOperationException>(DraftsMsg.CaptureClipboardItsOwningLoopText);
        if (!sourceLocation.IsFileSystem || roots.CommonParent != sourceLocation || roots.Count == 0 ||
            visibleRoots < 0 || visibleRoots > roots.Count)
            throw Fault.Attach(new ArgumentException(DraftsMsg.InternalClipboardNeedsLocalRootsFrom, nameof(roots)), DraftsMsg.InternalClipboardNeedsLocalRootsFromText);
        var retained = roots.Retain(roots.Count);
        try
        {
            return new LocalCopyDraft(source, sourceLocation, retained, visibleRoots, suggestion, suggestionIsCurrent,
                owner, io, files, pathRefusal, source.Generation, source.MarkRevision,
                source.AppliedViewSpecVersion, -1, pinnedSelection: true);
        }
        catch { retained.Release(); throw; }
    }

    /// <summary>Dense-mark capture runs off the owner loop; a changed listing discards its frozen projection.</summary>
    public static async Task<LocalCopyDraft?> CaptureAsync(ListingModel source, Location? suggestion,
        Func<bool>? suggestionIsCurrent, IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files,
        Func<string, LocalizedText?>? pathRefusal = null, CancellationToken ct = default, bool pinCapturedSelection = false)
    {
        if (!owner.CheckAccess()) throw Fault.New<InvalidOperationException>(DraftsMsg.CaptureListingItsOwningLoopText);
        if (source.MarkedCount <= 64) return Capture(source, suggestion, suggestionIsCurrent, owner, io, files, pathRefusal, pinCapturedSelection);
        if (source.Location is not { } location ||
            !location.IsFileSystem && !ResultSetProvider.IsResultSet(location)) return null;
        var captured = await source.CaptureTransferRootsAsync(ct).ConfigureAwait(false);
        if (captured is null) return null;
        var completion = new TaskCompletionSource<LocalCopyDraft?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = ct.Register(() =>
        {
            captured.Dispose();
            completion.TrySetCanceled(ct);
        });
        try
        {
            owner.Post(() =>
            {
                using (captured)
                {
                    try
                    {
                        if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }
                        if (!captured.IsCurrent || !captured.Location.IsFileSystem &&
                            !ResultSetProvider.IsResultSet(captured.Location))
                        { completion.TrySetResult(null); return; }
                        var roots = captured.TakeRoots();
                        try
                        {
                            var draft = new LocalCopyDraft(source, captured.Location, roots,
                                captured.VisibleRoots, suggestion, suggestionIsCurrent, owner, io, files, pathRefusal,
                                captured.Generation, captured.MarkRevision, captured.AppliedView, captured.FocusedStore, pinCapturedSelection);
                            if (!completion.TrySetResult(draft)) draft.Dispose();
                        }
                        catch { roots.Release(); throw; }
                    }
                    catch (Exception error) { completion.TrySetException(error); }
                }
            });
        }
        catch { captured.Dispose(); throw; }
        return await completion.Task.ConfigureAwait(false);
    }

    public Guid CaptureId { get; } = Guid.NewGuid();
    public event Action? PreparationChanged;
    public int RootCount => _roots.Count;
    public int HiddenRootCount => _roots.Count - _visibleCount;
    public long MarkRevision => _markRevision;
    public Location SourceLocation => _sourceLocation;
    public int EffectiveCount(bool includeHidden) => includeHidden ? RootCount : _visibleCount;
    public int PreparedRootCount
    {
        get
        {
            long state = Interlocked.Read(ref _preparationState);
            return (int)(state >> 32) == _revision ? (int)state : 0;
        }
    }

    public bool IsSelectionCurrent
    {
        get { RequireOwner(); return !_disposed && !_submitted && SelectionIsCurrent(); }
    }

    /// <summary>A separate lease for a host's explicitly selected provider route.</summary>
    public SelectionSnapshot RetainRoots(bool includeHidden)
    {
        RequireOwner();
        return _roots.Retain(EffectiveCount(includeHidden));
    }

    public void Invalidate()
    {
        RequireOwner();
        _revision++;
        if (_probe is not { } probe) return;
        _probe = null;
        probe.Cancel();
        probe.Dispose();
    }

    public Task<LocalCopyReview> PrepareAsync(LocalCopyInput input)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Invalidate();
        int revision = _revision;
        Interlocked.Exchange(ref _preparationState, (long)revision << 32);
        int count = EffectiveCount(input.IncludeHidden);
        if (_submitted || !CaptureIsCurrent(input))
            return Task.FromResult(new LocalCopyReview(this, revision, input, count,
                DraftsMsg.OpenNewReviewText(input.Kind == JobKind.Move ? JobKind.Move : JobKind.Copy)));
        if (input.Kind is not (JobKind.Copy or JobKind.Move))
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, DraftsMsg.ThisLocalReviewAcceptsCopyMoveText));
        if (ResultSetProvider.IsResultSet(_sourceLocation) && input.Options?.Flatten != true)
        {
            var refusal = input.Kind == JobKind.Move
                ? DraftsMsg.KeepingResultFoldersDuringMoveNeedsText
                : !OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()
                ? DraftsMsg.KeepingResultFoldersNeedsQualifiedReviewedText
                : input.Mode == LocalCopyDestinationMode.ExactName
                ? DraftsMsg.KeepingResultFoldersNeedsIntoFolderText
                : null;
            if (refusal is not null) return Task.FromResult(new LocalCopyReview(this, revision, input, count, refusal));
        }
        if (count == 0)
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, DraftsMsg.NoMarkedItemsVisibleIncludeHiddenText));
        if (input.Options is { RateLimit: < 0 })
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, DraftsMsg.EnterNonnegativeTransferRateText));

        var cancellation = _probe = new CancellationTokenSource();
        var items = _roots.Retain(count);
        return PrepareOwnedAsync(items, input, revision, cancellation.Token);
    }

    private static string ParentOf(string path) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;

    /// <summary>Whether this account can read a source: open a file for reading, or list a folder. Nothing is read.</summary>
    private static bool CanRead(string path, bool directory)
    {
        try
        {
            if (directory)
            {
                using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                entries.MoveNext();
            }
            else if (OperatingSystem.IsWindows()) File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose();
            else UnixFiles.OpenRegularFileForRead(path).Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException ex) { return ErrorText.Classify(ex) != ErrorClass.Access; }
    }

    private void ReviewLinuxFolderTargets(string sourceRoot, string targetRoot, SourcePathReview rootEvidence,
        DestinationPathReview destination, Dictionary<string, SourcePathReview> sourceDirectories,
        Dictionary<string, SourcePathReview> sourceEntries,
        Dictionary<string, IReadOnlySet<string>> sourceChildren,
        Dictionary<string, DestinationPathReview> existingFolders, HashSet<string> absentFolders,
        HashSet<string> newFolders, CancellationToken cancellation)
    {
        var pending = new Stack<(string Source, int Depth)>();
        int visitedEntries = 0;
        pending.Push((sourceRoot, 0));
        while (pending.TryPop(out var entry))
        {
            cancellation.ThrowIfCancellationRequested();
            if (sourceDirectories.Count >= 10_000 || entry.Depth >= 512)
                throw Fault.New<IOException>(DraftsMsg.ReviewedLinuxFolderCopyLimitedToFoldersText(10_000));
            var source = entry.Depth == 0 ? rootEvidence : SourcePathReview.Capture(entry.Source, _files, cancellation.ThrowIfCancellationRequested)
                ?? throw Fault.New<IOException>(DraftsMsg.SourceFolderDisappearedDuringReviewText);
            if (!source.Info.IsDirectory || source.Info.IsLink || source.Identity is null ||
                source.MountId != rootEvidence.MountId)
                throw Fault.New<IOException>(DraftsMsg.SourceFolderChangedCrossedLinuxMountText);
            if (!sourceDirectories.TryAdd(entry.Source, source) && sourceDirectories[entry.Source] != source)
                throw Fault.New<IOException>(DraftsMsg.SourceFolderChangedDuringReviewText);
            string relative = Path.GetRelativePath(sourceRoot, entry.Source);
            string target = relative == "." ? targetRoot : Path.Join(targetRoot, relative);
            if (_pathRefusal?.Invoke(ParentOf(target)) is { } refusal) throw Fault.New<IOException>(refusal);
            var targetInfo = _files.TryGetInfo(target);
            if (targetInfo is null)
            {
                absentFolders.Add(target);
                if (entry.Depth > 0) newFolders.Add(target);
            }
            else if (targetInfo.IsDirectory && !targetInfo.IsLink)
            {
                var approved = DestinationPathReview.Capture(target, _files, cancellation.ThrowIfCancellationRequested);
                if (approved.CreatesDirectory || approved.Identity is null || approved.MountId != destination.MountId)
                    throw Fault.New<IOException>(DraftsMsg.ExistingLinuxMergeFolderChangedCrossedText);
                if (!existingFolders.TryAdd(target, approved) && existingFolders[target].Identity != approved.Identity)
                    throw Fault.New<IOException>(DraftsMsg.ExistingLinuxMergeFolderChangedDuringText);
            }
            else if (entry.Depth > 0)
                throw Fault.New<IOException>(DraftsMsg.NestedFolderNameTakenText(PathValue.Local(target)));
            var children = new HashSet<string>(PathUtil.SafetyComparer);
            foreach (string child in Directory.EnumerateFileSystemEntries(entry.Source))
            {
                cancellation.ThrowIfCancellationRequested();
                if (++visitedEntries > 100_000)
                    throw Fault.New<IOException>(DraftsMsg.ReviewedLinuxFolderCopyLimitedToEntriesText(100_000));
                if (PathUtil.HasAmbiguousUnixName(Path.GetFileName(child))) continue;
                children.Add(child);
                if (_files.TryGetInfo(child) is { IsDirectory: true, IsLink: false })
                    pending.Push((child, entry.Depth + 1));
                else
                {
                    var approved = SourcePathReview.Capture(child, _files, cancellation.ThrowIfCancellationRequested)
                        ?? throw Fault.New<IOException>(DraftsMsg.SourceItemDisappearedDuringFolderReviewText);
                    if (approved.Identity is null || approved.MountId != rootEvidence.MountId ||
                        !sourceEntries.TryAdd(child, approved) && sourceEntries[child] != approved)
                        throw Fault.New<IOException>(DraftsMsg.SourceItemChangedCrossedLinuxMountText);
                }
            }
            if (!sourceChildren.TryAdd(entry.Source, children) &&
                !children.SetEquals(sourceChildren[entry.Source]))
                throw Fault.New<IOException>(DraftsMsg.SourceFoldersChildrenChangedDuringReviewText);
            if (!source.Matches(entry.Source, _files, cancellation.ThrowIfCancellationRequested))
                throw Fault.New<IOException>(DraftsMsg.SourceFolderChangedDuringReviewSelectText);
        }
    }

    private async Task<LocalCopyReview> PrepareOwnedAsync(SelectionSnapshot items, LocalCopyInput input,
        int revision, CancellationToken cancellation)
    {
        try
        {
            var parsed = LocalCopyDestination.Parse(_sourceLocation, input, _suggestion);
            return await _io.RunOwned(PathUtil.GetDeviceKey(parsed.Path), IoPriority.Interactive, ct =>
            {
                // An exact name's last component is the item's new (or, unchanged, its own) name, which may be a link being
                // renamed as itself: only the folder above it must be free of links (the third review's F2 on a link).
                string checkedPath = input.Mode == LocalCopyDestinationMode.ExactName ? ParentOf(parsed.Path) : parsed.Path;
                if (_pathRefusal?.Invoke(checkedPath) is { } problem) throw Fault.New<IOException>(problem);
                var destination = LocalCopyDestination.Resolve(parsed.Path, parsed.HasTrailingSeparator,
                    input.Mode, items.Count, _files, ct);
                if (input.Kind == JobKind.Move &&
                    ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() &&
                      !(OperatingSystem.IsWindows() && _files.SupportsReviewedMoveWithParents)) ||
                     destination.Evidence.CreatesDirectory))
                    throw Fault.New<NotSupportedException>(DraftsMsg.ReviewedMoveNeedsExistingDestinationFolderText());
                var reviews = new Dictionary<ItemRef, SourcePathReview>(items.Count);
                var sourceTrees = new Dictionary<ItemRef, ReviewedSourceTree>();
                var sourceEntries = new Dictionary<string, SourcePathReview>(PathUtil.SafetyComparer);
                var sourceChildren = new Dictionary<string, IReadOnlySet<string>>(PathUtil.SafetyComparer);
                var targets = new HashSet<string>(PathUtil.SafetyComparer);
                var newRelativeFolders = new HashSet<string>(PathUtil.SafetyComparer);
                var newTreeFolders = new HashSet<string>(PathUtil.SafetyComparer);
                var existingRelativeFolders = new Dictionary<string, DestinationPathReview>(PathUtil.SafetyComparer);
                var absentDirectoryTargets = new HashSet<string>(PathUtil.SafetyComparer);
                var sourceDirectories = new Dictionary<string, SourcePathReview>(PathUtil.SafetyComparer);
                int skippedLinks = 0, unreadable = 0;
                string? firstUnreadable = null;
                var exists = new bool[items.Count];
                List<int>? actionable = input.ReviewSameItem ? new(items.Count) : null;
                Dictionary<ItemRef, string>? keepBothNames = null;
                int progressStep = 1 + (items.Count - 1) / 64;
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var item = items[i];
                    var source = item.FileSystemPath ?? throw Fault.New<IOException>(
                        ResultSetProvider.IsResultSet(_sourceLocation) && items.Count > 64
                            ? DraftsMsg.SelectAtMost64ArchiveServerText()
                            : DraftsMsg.TransferSourceNotLocalFileText);
                    // The source's folder must be one the session accepts; the source itself may be a link.
                    if (_pathRefusal?.Invoke(ParentOf(source)) is { } sourceProblem) throw Fault.New<IOException>(sourceProblem);
                    if (PathUtil.ValidateNewName(item.Name) is { } nameProblem) throw Fault.New<IOException>(nameProblem);
                    var evidence = SourcePathReview.Capture(source, _files, ct.ThrowIfCancellationRequested)
                        ?? throw Fault.New<IOException>(DraftsMsg.SelectedSourceMissingRefreshPanelSelectText);
                    if (OperatingSystem.IsLinux() && evidence.MountId is null)
                        throw Fault.New<IOException>(DraftsMsg.SelectedSourcesLinuxMountIdentityUnavailableText);
                    string target = destination.PathFor(item, input.Options?.Flatten == true);
                    bool caseChange = false;
                    if (input.ReviewSameItem && LocalCopyDestination.IsSameItem(source, target, evidence, destination.Evidence, _files,
                            distinguishCase: true))
                    {
                        if (!SourcePathReview.MatchesSelectionMetadata(item, _files))
                            throw Fault.New<IOException>(DraftsMsg.SourceChangedSinceItListedRefreshText);
                        string targetParent = ParentOf(target);
                        if (input.Kind == JobKind.Move)
                        {
                            string? sourceParent = evidence.ParentIdentity ?? _files.GetFileIdentity(ParentOf(source));
                            bool sameParent = sourceParent is not null && sourceParent == _files.GetFileIdentity(targetParent);
                            if (OperatingSystem.IsLinux()) sameParent &= evidence.MountId == UnixFiles.LinuxMountId(targetParent);
                            caseChange = sameParent && destination.NewName is { } exact &&
                                exact.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && !exact.Equals(item.Name, StringComparison.Ordinal) &&
                                (!OperatingSystem.IsWindows() || WindowsCaseSensitivity.NamesIn(targetParent).Equals(exact, item.Name));
                            if (!caseChange)
                            {
                                if (sameParent && (destination.NewName is null || destination.NewName == item.Name)) continue;
                                throw Fault.New<IOException>(DraftsMsg.MoveWouldReplaceAnotherNameSourceText);
                            }
                        }
                        else if (input.Options?.Conflicts == ConflictPolicy.Skip) continue;
                        else if (input.Options?.Conflicts == ConflictPolicy.KeepBothRenameIncoming)
                        {
                            int tries = 0;
                            string keepName = PathUtil.MakeUniqueName(Path.GetFileName(target), name =>
                            {
                                ct.ThrowIfCancellationRequested();
                                if (++tries > 1024) throw Fault.New<IOException>(DraftsMsg.ChooseExactNewNameKeepBothText);
                                string candidate = Path.Join(targetParent, name);
                                return targets.Contains(candidate) || _files.TryGetInfo(candidate) is not null;
                            }, evidence.Info.IsDirectory);
                            if (PathUtil.ValidateNewName(keepName) is { } nameError) throw Fault.New<IOException>(nameError);
                            (keepBothNames ??= new()).Add(item, keepName);
                            target = Path.Join(targetParent, keepName);
                        }
                        else throw Fault.New<IOException>(DraftsMsg.CopyWouldWriteOntoItsOwnText);
                    }
                    // A link renamed within its folder stays on its mount and is renamed as itself, by identity. A reviewed
                    // Linux copy keeps links at their source and copies the rest; moving one elsewhere needs a reviewed link
                    // backend, which the reviewed move does not have yet.
                    bool linkRename = input.Kind == JobKind.Move && input.RequireSameParent;
                    if (OperatingSystem.IsLinux() && input.Kind == JobKind.Copy && evidence.Info.IsLink) skippedLinks++;
                    else if (OperatingSystem.IsWindows() && input.Kind == JobKind.Copy && evidence.Info.IsLink)
                        throw Fault.New<IOException>(DraftsMsg.ReviewedWindowsLinkCopyingNeedsNativeText);
                    else if (OperatingSystem.IsWindows() && input.Kind == JobKind.Copy && evidence.Info.IsDirectory)
                    {
                        if (!_files.SupportsReviewedDirectoryCopy || evidence.Identity is null || evidence.ParentIdentity is null)
                            throw Fault.New<IOException>(DraftsMsg.ReviewedWindowsFolderCopyingNeedsBoundText);
                        var provider = new LocalFileSystemProvider();
                        var tree = FileTreeReview.Capture(source, _files, provider,
                            ct.ThrowIfCancellationRequested, bindByIdentity: true)
                            ?? throw Fault.New<IOException>(DraftsMsg.WindowsFolderTreeCouldNotReviewedText(1_000));
                        if (tree.Items.FirstOrDefault(entry => PathUtil.SafetyComparer.Equals(entry.Path, source))?.Version != evidence)
                            throw Fault.New<IOException>(DraftsMsg.WindowsFolderChangedWhileItsTreeText);
                        sourceTrees.Add(item, new ReviewedSourceTree(tree, provider));
                    }
                    else if ((OperatingSystem.IsLinux() || input.Kind == JobKind.Move) && evidence.Info.IsLink && !linkRename)
                        throw Fault.New<IOException>(input.Kind == JobKind.Move
                            ? DraftsMsg.LinksCannotMovedByReviewedMoveText
                            : DraftsMsg.ReviewedLinuxLinkCopyingNotYetText);
                    if (input.Kind == JobKind.Move && ReviewedRemovalRoute.Refusal(source) is { } routeProblem)
                        throw Fault.New<IOException>(routeProblem);
                    if (!SourcePathReview.MatchesSelectionMetadata(item, _files))
                        throw Fault.New<IOException>(DraftsMsg.SourceChangedSinceItListedRefreshText);
                    if (OperatingSystem.IsWindows() && input.Kind == JobKind.Move)
                    {
                        if (evidence.Identity is null || evidence.ParentIdentity is null || destination.Evidence.Identity is null ||
                            !PathUtil.SafetyComparer.Equals(ParentOf(target), destination.Evidence.Directory) ||
                            !PathUtil.SafetyComparer.Equals(_files.GetVolumeRoot(source), _files.GetVolumeRoot(target)))
                            throw Fault.New<IOException>(DraftsMsg.WindowsF2F6NeedsSameVolumeText());
                        if (input.Options?.Filter is not null)
                            throw Fault.New<IOException>(DraftsMsg.WindowsF2F6CannotFilterMovedText());
                    }
                    if (!targets.Add(target))
                        throw Fault.New<IOException>(DraftsMsg.TwoSelectedSourcesMapToSameText);
                    if (ResultSetProvider.IsResultSet(_sourceLocation) && input.Options?.Flatten != true &&
                        item.RelativeFolder is { Length: > 0 })
                    {
                        string parent = destination.Location.Path;
                        string relative = Path.GetRelativePath(parent, ParentOf(target));
                        foreach (string segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                        {
                            parent = Path.Join(parent, segment);
                            if (newRelativeFolders.Contains(parent) || existingRelativeFolders.ContainsKey(parent)) continue;
                            if (_files.TryGetInfo(parent) is not { } folder)
                            {
                                newRelativeFolders.Add(parent);
                                continue;
                            }
                            if (!folder.IsDirectory || folder.IsLink)
                                throw Fault.New<IOException>(DraftsMsg.ResultFolderIsFileOrLinkText(PathValue.Local(parent)));
                            var approved = DestinationPathReview.Capture(parent, _files, ct.ThrowIfCancellationRequested);
                            if (approved.CreatesDirectory || approved.Identity is null ||
                                approved.MountId != destination.Evidence.MountId)
                                throw Fault.New<IOException>(DraftsMsg.ResultFolderChangedText(PathValue.Local(parent)));
                            existingRelativeFolders.Add(parent, approved);
                        }
                    }
                    if (input.RequireSameParent &&
                        !PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target)))
                        throw Fault.New<IOException>(DraftsMsg.RenameKeepsItemItsOriginalDirectoryText);
                    if (_pathRefusal?.Invoke(ParentOf(target)) is { } targetProblem) throw Fault.New<IOException>(targetProblem);
                    if (!caseChange && LocalCopyDestination.IsSameItem(source, target, evidence, destination.Evidence, _files,
                            distinguishCase: input.ReviewSameItem))
                        throw Fault.New<IOException>(DraftsMsg.DestinationSourceItselfInsideItChooseText);
                    var targetInfo = _files.TryGetInfo(target);
                    if (targetInfo is not null && keepBothNames?.ContainsKey(item) == true)
                        throw Fault.New<IOException>(DraftsMsg.KeepBothNameTakenDuringReviewText);
                    exists[actionable?.Count ?? i] = targetInfo is not null && !caseChange;
                    actionable?.Add(i);
                    if (OperatingSystem.IsLinux() && input.Kind == JobKind.Copy &&
                        evidence.Info.IsDirectory && !evidence.Info.IsLink)
                        ReviewLinuxFolderTargets(source, target, evidence, destination.Evidence, sourceDirectories,
                            sourceEntries, sourceChildren, existingRelativeFolders, absentDirectoryTargets,
                            newRelativeFolders, ct);
                    if (sourceTrees.TryGetValue(item, out var reviewedTree))
                    {
                        if (targetInfo is not null && (!targetInfo.IsDirectory || targetInfo.IsLink))
                            throw Fault.New<IOException>(DraftsMsg.ReviewedWindowsFolderTargetFileLinkText);
                        foreach (var sourceDirectory in reviewedTree.Tree.Items.Where(entry => entry.Version.Info.IsDirectory))
                        {
                            ct.ThrowIfCancellationRequested();
                            string relative = Path.GetRelativePath(source, sourceDirectory.Path);
                            string mapped = relative == "." ? target : Path.Join(target, relative);
                            if (_files.TryGetInfo(mapped) is not { } targetDirectory)
                            {
                                newTreeFolders.Add(mapped);
                                continue;
                            }
                            if (!targetDirectory.IsDirectory || targetDirectory.IsLink)
                                throw Fault.New<IOException>(DraftsMsg.WindowsMergeFolderIsFileOrLinkText(PathValue.Local(mapped)));
                            var approved = DestinationPathReview.Capture(mapped, _files, ct.ThrowIfCancellationRequested);
                            if (approved.CreatesDirectory || approved.Identity is null)
                                throw Fault.New<IOException>(DraftsMsg.ReviewedWindowsMergeFolderChangedDuringText);
                            if (existingRelativeFolders.TryGetValue(mapped, out var previous))
                            {
                                if (previous.Identity != approved.Identity)
                                    throw Fault.New<IOException>(DraftsMsg.ReviewedWindowsMergeFolderChangedDuringText);
                            }
                            else existingRelativeFolders.Add(mapped, approved);
                        }
                    }
                    if (input.Kind == JobKind.Move && evidence.Info.IsDirectory && targetInfo is not null && !caseChange)
                        throw Fault.New<IOException>(DraftsMsg.FolderMoveDoesNotMergeText(Path.GetFileName(target)));
                    if (!evidence.Info.IsLink && !CanRead(source, evidence.Info.IsDirectory))
                    {
                        unreadable++;
                        firstUnreadable ??= source;
                    }
                    reviews.Add(item, evidence);
                    int prepared = i + 1;
                    ReportPrepared(revision, prepared);
                    if (prepared == items.Count || prepared % progressStep == 0)
                        _owner.Post(() =>
                        {
                            if (!_disposed && !_submitted && _revision == revision) PreparationChanged?.Invoke();
                        });
                }
                ct.ThrowIfCancellationRequested();
                int count = actionable?.Count ?? items.Count;
                int sameItemSkipped = items.Count - count;
                if (count == 0)
                    return new LocalCopyReview(this, revision, input, 0, input.Kind == JobKind.Move
                        ? DraftsMsg.SelectedItemsAlreadyThisFolderThereText
                        : DraftsMsg.AllSelectedCopiesWouldWriteOntoText) { SameItemSkipped = sameItemSkipped };
                if (skippedLinks == count)
                    throw Fault.New<IOException>(DraftsMsg.ReviewedLinuxCopyKeepsLinksAtText);
                newRelativeFolders.UnionWith(newTreeFolders);
                return new LocalCopyReview(this, revision, input, count, null, destination, reviews, exists, skippedLinks,
                    unreadable, firstUnreadable, newRelativeFolders.Count, existingRelativeFolders,
                    sourceTrees.Count == 0 ? null : sourceTrees, absentDirectoryTargets,
                    sourceDirectories.Count == 0 ? null : sourceDirectories,
                    sourceEntries.Count == 0 ? null : sourceEntries,
                    sourceChildren.Count == 0 ? null : sourceChildren)
                { ActionablePositions = sameItemSkipped == 0 ? null : actionable, ReviewedIncomingNames = keepBothNames, SameItemSkipped = sameItemSkipped };
            }, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            cancellation.ThrowIfCancellationRequested();
            return new(this, revision, input, items.Count, ErrorText.ForPeople(ex));
        }
        finally
        {
            items.Release();
        }
    }

    private void ReportPrepared(int revision, int count)
    {
        while (true)
        {
            long previous = Interlocked.Read(ref _preparationState);
            if ((int)(previous >> 32) != revision) return;
            long updated = ((long)revision << 32) | (uint)count;
            if (Interlocked.CompareExchange(ref _preparationState, updated, previous) == previous) return;
        }
    }

    public bool IsCurrent(LocalCopyReview review)
    {
        RequireOwner();
        return !_disposed && !_submitted && ReferenceEquals(review.Draft, this) &&
            review.Revision == _revision && CaptureIsCurrent(review.Input);
    }

    public LocalCopyMapping MappingAt(LocalCopyReview review, int index)
    {
        if (!IsCurrent(review) || review.Mapping is not { } mapping)
            throw Fault.New<InvalidOperationException>(DraftsMsg.ThisTransferReviewHasExpiredText);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, review.RootCount);
        var root = _roots[review.ActionablePositions?[index] ?? index];
        bool exists = review.ExistingLeaves![index];
        string target = mapping.PathFor(root, review.Input.Options?.Flatten == true);
        if (review.ReviewedIncomingNames?.TryGetValue(root, out var keepName) == true) target = Path.Join(ParentOf(target), keepName);
        bool directory = review.Sources?.TryGetValue(root, out var sourceEvidence) == true &&
            sourceEvidence.Info.IsDirectory && !sourceEvidence.Info.IsLink;
        return new(root.FileSystemPath!, target, exists,
            exists && directory && review.ExistingRelativeFolders?.ContainsKey(target) == true);
    }

    public Job Submit(LocalCopyReview review, QueueMode mode, JobManager jobs, Action<Job> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        if (!IsCurrent(review) || !review.IsPrepared || review.Mapping is not { } mapping)
            throw Fault.New<InvalidOperationException>(DraftsMsg.TransferReviewNoLongerCurrentReviewText);
        _submitted = true;
        var items = review.ActionablePositions is { } positions ? _roots.RetainPositions(positions) : _roots.Retain(review.RootCount);
        var options = review.Input.Options ?? new();
        try
        {
            return jobs.SubmitWithRegistration(new JobRequest
            {
                Kind = review.Input.Kind,
                Sources = items,
                Destination = mapping.Location,
                NewName = mapping.NewName,
                ReviewedIncomingNames = review.ReviewedIncomingNames,
                ExpectedSources = review.Sources,
                ExpectedSourceTrees = review.SourceTrees,
                RequireResultSourceMetadata = ResultSetProvider.IsResultSet(_sourceLocation),
                ExpectedDestinationPath = mapping.Evidence,
                ExpectedDestinationChildren = review.ExistingRelativeFolders,
                ExpectedAbsentDestinationDirectories = review.AbsentDirectoryTargets,
                ExpectedSourceDirectories = review.SourceDirectories,
                ExpectedSourceEntries = review.SourceEntries,
                ExpectedSourceChildren = review.SourceChildren,
                Mode = mode,
                Options = new()
                {
                    Conflicts = options.Conflicts,
                    Verify = options.Verify,
                    Filter = options.Filter,
                    RateLimit = options.RateLimit,
                    Flatten = options.Flatten,
                },
            }, register);
        }
        catch
        {
            items.Release();
            throw;
        }
    }

    private bool SelectionIsCurrent() => _pinnedSelection ||
        !_source.IsDisposed && _source.Location == _sourceLocation && ReferenceEquals(_source.Store, _roots.Store)
        && _source.Generation == _generation && _source.MarkRevision == _markRevision
        && _source.ViewSpecVersion == _view && _source.AppliedViewSpecVersion == _view
        && (_focus < 0 || _source.FocusedStoreIndex == _focus);

    private bool CaptureIsCurrent(LocalCopyInput input) => SelectionIsCurrent()
        && (!input.UsePanelSuggestion || _suggestionIsCurrent?.Invoke() == true);

    private void RequireOwner()
    {
        if (!_owner.CheckAccess()) throw Fault.New<InvalidOperationException>(DraftsMsg.UseTransferDraftItsOwningLoopText);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Invalidate();
        _disposed = true;
        _roots.Release();
    }
}
