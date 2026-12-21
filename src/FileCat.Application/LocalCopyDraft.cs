using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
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
        string? problem, LocalCopyDestination? destination = null,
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
    public string? Problem { get; }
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
    private readonly Func<string, string?>? _pathRefusal;
    private CancellationTokenSource? _probe;
    private int _revision;
    private long _preparationState;
    private bool _submitted, _disposed;

    private LocalCopyDraft(ListingModel source, Location sourceLocation, SelectionSnapshot roots, int visibleCount,
        Location? suggestion, Func<bool>? suggestionIsCurrent, IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files,
        Func<string, string?>? pathRefusal, int generation, long markRevision, int appliedView, int focusedStore,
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
        IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files, Func<string, string?>? pathRefusal = null,
        bool pinCapturedSelection = false)
    {
        if (!owner.CheckAccess()) throw new InvalidOperationException("Capture the listing on its owning loop.");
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
        DeviceIoScheduler io, IFileSystemOperations files, Func<string, string?>? pathRefusal = null)
    {
        if (!owner.CheckAccess()) throw new InvalidOperationException("Capture the clipboard on its owning loop.");
        if (!sourceLocation.IsFileSystem || roots.CommonParent != sourceLocation || roots.Count == 0 ||
            visibleRoots < 0 || visibleRoots > roots.Count)
            throw new ArgumentException("The internal clipboard needs local roots from one captured folder.", nameof(roots));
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
        Func<string, string?>? pathRefusal = null, CancellationToken ct = default, bool pinCapturedSelection = false)
    {
        if (!owner.CheckAccess()) throw new InvalidOperationException("Capture the listing on its owning loop.");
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
                $"The panels or selection changed. Open a new {(input.Kind == JobKind.Move ? "move" : "copy")} review."));
        if (input.Kind is not (JobKind.Copy or JobKind.Move))
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, "This local review accepts Copy or Move only."));
        if (ResultSetProvider.IsResultSet(_sourceLocation) && input.Options?.Flatten != true)
        {
            string? refusal = input.Kind == JobKind.Move
                ? "Keeping result folders during a move needs a destination-bound rename route. Choose flat target names."
                : !OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()
                ? "Keeping result folders needs a qualified reviewed copy adapter. Choose flat target names."
                : input.Mode == LocalCopyDestinationMode.ExactName
                ? "Keeping result folders needs Into folder, not Use exact name."
                : null;
            if (refusal is not null) return Task.FromResult(new LocalCopyReview(this, revision, input, count, refusal));
        }
        if (count == 0)
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, "No marked items are visible. Include hidden marks or cancel and change the selection."));
        if (input.Options is { RateLimit: < 0 })
            return Task.FromResult(new LocalCopyReview(this, revision, input, count, "Enter a nonnegative transfer rate."));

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
        catch (IOException ex) { return !ex.Message.Contains("permission denied", StringComparison.Ordinal); }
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
                throw new IOException("A reviewed Linux folder copy is limited to 10,000 folders and 512 levels. Narrow the selection.");
            var source = entry.Depth == 0 ? rootEvidence : SourcePathReview.Capture(entry.Source, _files, cancellation.ThrowIfCancellationRequested)
                ?? throw new IOException("A source folder disappeared during review.");
            if (!source.Info.IsDirectory || source.Info.IsLink || source.Identity is null ||
                source.MountId != rootEvidence.MountId)
                throw new IOException("A source folder changed or crossed a Linux mount during review.");
            if (!sourceDirectories.TryAdd(entry.Source, source) && sourceDirectories[entry.Source] != source)
                throw new IOException("A source folder changed during review.");
            string relative = Path.GetRelativePath(sourceRoot, entry.Source);
            string target = relative == "." ? targetRoot : Path.Join(targetRoot, relative);
            if (_pathRefusal?.Invoke(ParentOf(target)) is { } refusal) throw new IOException(refusal);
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
                    throw new IOException("The existing Linux merge folder changed or crossed a mount during review.");
                if (!existingFolders.TryAdd(target, approved) && existingFolders[target].Identity != approved.Identity)
                    throw new IOException("The existing Linux merge folder changed during review.");
            }
            else if (entry.Depth > 0)
                throw new IOException("A file or link occupies the nested folder \"" + target +
                    "\". Resolve that name before copying this folder.");
            var children = new HashSet<string>(PathUtil.SafetyComparer);
            foreach (string child in Directory.EnumerateFileSystemEntries(entry.Source))
            {
                cancellation.ThrowIfCancellationRequested();
                if (++visitedEntries > 100_000)
                    throw new IOException("A reviewed Linux folder copy is limited to 100,000 entries. Narrow the selection.");
                if (PathUtil.HasAmbiguousUnixName(Path.GetFileName(child))) continue;
                children.Add(child);
                if (_files.TryGetInfo(child) is { IsDirectory: true, IsLink: false })
                    pending.Push((child, entry.Depth + 1));
                else
                {
                    var approved = SourcePathReview.Capture(child, _files, cancellation.ThrowIfCancellationRequested)
                        ?? throw new IOException("A source item disappeared during folder review.");
                    if (approved.Identity is null || approved.MountId != rootEvidence.MountId ||
                        !sourceEntries.TryAdd(child, approved) && sourceEntries[child] != approved)
                        throw new IOException("A source item changed or crossed a Linux mount during review.");
                }
            }
            if (!sourceChildren.TryAdd(entry.Source, children) &&
                !children.SetEquals(sourceChildren[entry.Source]))
                throw new IOException("A source folder's children changed during review.");
            if (!source.Matches(entry.Source, _files, cancellation.ThrowIfCancellationRequested))
                throw new IOException("A source folder changed during review. Select it again.");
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
                if (_pathRefusal?.Invoke(checkedPath) is { } problem) throw new IOException(problem);
                var destination = LocalCopyDestination.Resolve(parsed.Path, parsed.HasTrailingSeparator,
                    input.Mode, items.Count, _files, ct);
                if (input.Kind == JobKind.Move &&
                    ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() &&
                      !(OperatingSystem.IsWindows() && _files.SupportsReviewedMoveWithParents)) ||
                     destination.Evidence.CreatesDirectory))
                    throw new NotSupportedException("A reviewed move needs an existing destination folder and a qualified adapter; Windows F2/F6 uses the native adapter for a same-volume rename.");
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
                    var source = item.FileSystemPath ?? throw new IOException(
                        ResultSetProvider.IsResultSet(_sourceLocation) && items.Count > 64
                            ? "Select at most 64 archive or server references for one F5 review. Narrow the marks and try again."
                            : "The transfer source is not a local file.");
                    // The source's folder must be one the session accepts; the source itself may be a link.
                    if (_pathRefusal?.Invoke(ParentOf(source)) is { } sourceProblem) throw new IOException(sourceProblem);
                    if (PathUtil.ValidateNewName(item.Name) is { } nameProblem) throw new IOException(nameProblem);
                    var evidence = SourcePathReview.Capture(source, _files, ct.ThrowIfCancellationRequested)
                        ?? throw new IOException("A selected source is missing. Refresh the panel and select it again.");
                    if (OperatingSystem.IsLinux() && evidence.MountId is null)
                        throw new IOException("The selected source's Linux mount identity is unavailable. The reviewed transfer cannot start.");
                    string target = destination.PathFor(item, input.Options?.Flatten == true);
                    bool caseChange = false;
                    if (input.ReviewSameItem && LocalCopyDestination.IsSameItem(source, target, evidence, destination.Evidence, _files,
                            distinguishCase: true))
                    {
                        if (!SourcePathReview.MatchesSelectionMetadata(item, _files))
                            throw new IOException("A source changed since it was listed. Refresh the panel and select it again.");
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
                                throw new IOException("The move would replace another name for the source itself. Choose a free name.");
                            }
                        }
                        else if (input.Options?.Conflicts == ConflictPolicy.Skip) continue;
                        else if (input.Options?.Conflicts == ConflictPolicy.KeepBothRenameIncoming)
                        {
                            int tries = 0;
                            string keepName = PathUtil.MakeUniqueName(Path.GetFileName(target), name =>
                            {
                                ct.ThrowIfCancellationRequested();
                                if (++tries > 1024) throw new IOException("Choose an exact new name. The Keep both search reached its limit.");
                                string candidate = Path.Join(targetParent, name);
                                return targets.Contains(candidate) || _files.TryGetInfo(candidate) is not null;
                            }, evidence.Info.IsDirectory);
                            if (PathUtil.ValidateNewName(keepName) is { } nameError) throw new IOException(nameError);
                            (keepBothNames ??= new()).Add(item, keepName);
                            target = Path.Join(targetParent, keepName);
                        }
                        else throw new IOException("The copy would write onto its own source. Choose an exact new name, Skip, or Keep both (rename incoming).");
                    }
                    // A link renamed within its folder stays on its mount and is renamed as itself, by identity. A reviewed
                    // Linux copy keeps links at their source and copies the rest; moving one elsewhere needs a reviewed link
                    // backend, which the reviewed move does not have yet.
                    bool linkRename = input.Kind == JobKind.Move && input.RequireSameParent;
                    if (OperatingSystem.IsLinux() && input.Kind == JobKind.Copy && evidence.Info.IsLink) skippedLinks++;
                    else if (OperatingSystem.IsWindows() && input.Kind == JobKind.Copy && evidence.Info.IsLink)
                        throw new IOException("Reviewed Windows link copying needs a native link-creation receipt. Copy an ordinary file.");
                    else if (OperatingSystem.IsWindows() && input.Kind == JobKind.Copy && evidence.Info.IsDirectory)
                    {
                        if (!_files.SupportsReviewedDirectoryCopy || evidence.Identity is null || evidence.ParentIdentity is null)
                            throw new IOException("Reviewed Windows folder copying needs a bound source tree and native folder-creation receipts. This adapter cannot copy the folder.");
                        var provider = new LocalFileSystemProvider();
                        var tree = FileTreeReview.Capture(source, _files, provider,
                            ct.ThrowIfCancellationRequested, bindByIdentity: true)
                            ?? throw new IOException("The Windows folder tree could not be reviewed completely (at most 1,000 entries, with no links). Narrow the selection or remove links and review again.");
                        if (tree.Items.FirstOrDefault(entry => PathUtil.SafetyComparer.Equals(entry.Path, source))?.Version != evidence)
                            throw new IOException("The Windows folder changed while its tree was being reviewed. Select it again.");
                        sourceTrees.Add(item, new ReviewedSourceTree(tree, provider));
                    }
                    else if ((OperatingSystem.IsLinux() || input.Kind == JobKind.Move) && evidence.Info.IsLink && !linkRename)
                        throw new IOException(input.Kind == JobKind.Move
                            ? "Links cannot be moved by a reviewed move yet. Move an ordinary file or folder."
                            : "Reviewed Linux link copying is not yet available. Copy an ordinary file or folder, or use a workflow with a qualified link backend.");
                    if (input.Kind == JobKind.Move && ReviewedRemovalRoute.Refusal(source) is { } routeProblem)
                        throw new IOException(routeProblem);
                    if (!SourcePathReview.MatchesSelectionMetadata(item, _files))
                        throw new IOException("A source changed since it was listed. Refresh the panel and select it again.");
                    if (OperatingSystem.IsWindows() && input.Kind == JobKind.Move)
                    {
                        if (evidence.Identity is null || evidence.ParentIdentity is null || destination.Evidence.Identity is null ||
                            !PathUtil.SafetyComparer.Equals(ParentOf(target), destination.Evidence.Directory) ||
                            !PathUtil.SafetyComparer.Equals(_files.GetVolumeRoot(source), _files.GetVolumeRoot(target)))
                            throw new IOException("Windows F2/F6 needs a same-volume rename into the reviewed destination folder.");
                        if (input.Options?.Filter is not null)
                            throw new IOException("Windows F2/F6 cannot filter a moved folder; clear the filter and review again.");
                    }
                    if (!targets.Add(target))
                        throw new IOException("Two selected sources map to the same destination name. Copy them separately or rename one source first.");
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
                                throw new IOException("The result folder \"" + parent +
                                    "\" is a file or link. Choose a directory without linked components.");
                            var approved = DestinationPathReview.Capture(parent, _files, ct.ThrowIfCancellationRequested);
                            if (approved.CreatesDirectory || approved.Identity is null ||
                                approved.MountId != destination.Evidence.MountId)
                                throw new IOException("The result folder \"" + parent +
                                    "\" changed or crossed a Linux mount during review.");
                            existingRelativeFolders.Add(parent, approved);
                        }
                    }
                    if (input.RequireSameParent &&
                        !PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target)))
                        throw new IOException("Rename keeps the item in its original directory. Choose a sibling name.");
                    if (_pathRefusal?.Invoke(ParentOf(target)) is { } targetProblem) throw new IOException(targetProblem);
                    if (!caseChange && LocalCopyDestination.IsSameItem(source, target, evidence, destination.Evidence, _files,
                            distinguishCase: input.ReviewSameItem))
                        throw new IOException("The destination is the source itself or inside it. Choose a different destination.");
                    var targetInfo = _files.TryGetInfo(target);
                    if (targetInfo is not null && keepBothNames?.ContainsKey(item) == true)
                        throw new IOException("The Keep both name was taken during review. Review the destination again.");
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
                            throw new IOException("The reviewed Windows folder target is a file or link. Choose a free folder name.");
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
                                throw new IOException("The reviewed Windows merge folder \"" + mapped +
                                    "\" is a file or link. Choose a free target or resolve that item first.");
                            var approved = DestinationPathReview.Capture(mapped, _files, ct.ThrowIfCancellationRequested);
                            if (approved.CreatesDirectory || approved.Identity is null)
                                throw new IOException("The reviewed Windows merge folder changed during review.");
                            if (existingRelativeFolders.TryGetValue(mapped, out var previous))
                            {
                                if (previous.Identity != approved.Identity)
                                    throw new IOException("The reviewed Windows merge folder changed during review.");
                            }
                            else existingRelativeFolders.Add(mapped, approved);
                        }
                    }
                    if (input.Kind == JobKind.Move && evidence.Info.IsDirectory && targetInfo is not null && !caseChange)
                        throw new IOException("A folder move does not merge or replace: \"" + Path.GetFileName(target) + "\" already exists there. Choose another name.");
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
                        ? "The selected items are already in this folder. There is nothing to move."
                        : "All selected copies would write onto their own sources. Skip leaves them in place.") { SameItemSkipped = sameItemSkipped };
                if (skippedLinks == count)
                    throw new IOException("A reviewed Linux copy keeps links at their source, and every selected item is a link.");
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
            return new(this, revision, input, items.Count, ex.Message);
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
            throw new InvalidOperationException("This transfer review has expired.");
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
            throw new InvalidOperationException("The transfer review is no longer current. Review the transfer again.");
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
        if (!_owner.CheckAccess()) throw new InvalidOperationException("Use the transfer draft on its owning loop.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        Invalidate();
        _disposed = true;
        _roots.Release();
    }
}
