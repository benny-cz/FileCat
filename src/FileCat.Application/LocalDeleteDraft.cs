using System.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.Threading;

namespace FileCat.Transfers;

/// <summary>Hidden marks stay out of a deletion unless the review explicitly includes them.</summary>
public sealed record LocalDeleteInput(bool Permanent, bool IncludeHidden = false);

public enum LocalDeleteRootKind { File, Folder, Link, Special }

/// <summary>
/// One reviewed root as it is now. A permanent folder review also counts what is inside, within a time and entry
/// budget: <see cref="Partial"/> says the count stopped early, so it is a lower bound.
/// </summary>
public sealed record LocalDeleteRoot(string Path, LocalDeleteRootKind Kind, long Bytes, long Files, long Folders,
    long Links, long Other, bool Partial, int Mounts, int Unreadable, string? TrashProblem)
{
    /// <summary>Names inside that are not valid UTF-8: FileCat cannot remove them, so they and their folders stay.</summary>
    public int Unaddressable { get; init; }
}

public sealed class LocalDeleteReview
{
    internal LocalDeleteReview(LocalDeleteDraft draft, int revision, LocalDeleteInput input, int rootCount,
        string? problem, IReadOnlyList<LocalDeleteRoot>? roots = null,
        IReadOnlyDictionary<ItemRef, SourcePathReview>? sources = null)
    {
        Draft = draft;
        Revision = revision;
        Input = input;
        RootCount = rootCount;
        Problem = problem;
        Roots = roots ?? [];
        Sources = sources;
    }

    internal LocalDeleteDraft Draft { get; }
    internal IReadOnlyDictionary<ItemRef, SourcePathReview>? Sources { get; }

    public Guid CaptureId => Draft.CaptureId;
    public int Revision { get; }
    public LocalDeleteInput Input { get; }
    public int RootCount { get; }
    public string? Problem { get; }
    public IReadOnlyList<LocalDeleteRoot> Roots { get; }
    public int TrashableCount => Roots.Count(root => root.TrashProblem is null);
    public long Bytes => Roots.Sum(root => root.Bytes);
    public long Files => Roots.Sum(root => root.Files);
    public long Folders => Roots.Sum(root => root.Folders);
    public long Links => Roots.Sum(root => root.Links);
    public long Other => Roots.Sum(root => root.Other);
    public int Mounts => Roots.Sum(root => root.Mounts);
    public int Unreadable => Roots.Sum(root => root.Unreadable);
    public int Unaddressable => Roots.Sum(root => root.Unaddressable);
    public bool Partial => Roots.Any(root => root.Partial);
    public bool IsPrepared => Sources is not null && Problem is null && (Input.Permanent || TrashableCount > 0);
}

/// <summary>
/// Owner-loop local deletion review over one frozen selection, with the same capture, lease and revision rules as a
/// transfer draft. The accepted review binds every root's identity: the job refuses a root that changed, and the
/// adapter removes or trashes only the reviewed objects, never falling back to a pathname operation.
/// </summary>
public sealed class LocalDeleteDraft : IDisposable
{
    internal const long ScanEntryLimit = 2_000_000;
    internal static readonly TimeSpan ScanTimeLimit = TimeSpan.FromSeconds(4);
    private readonly ListingModel _source;
    private readonly Location _sourceLocation;
    private readonly SelectionSnapshot _roots;
    private readonly int _visibleCount, _generation, _view, _focus;
    private readonly long _markRevision;
    private readonly IUiDispatcher _owner;
    private readonly DeviceIoScheduler _io;
    private readonly IFileSystemOperations _files;
    private readonly Func<string, string?>? _pathRefusal;
    private CancellationTokenSource? _probe;
    private int _revision;
    private long _preparationState;
    private bool _submitted, _disposed;

    // While a permanent deletion counts what its folders hold: the entries counted so far, the folder being read and the
    // preparation they belong to (L-67), and when the review was last told.
    private long _scanEntries;
    private string? _scanFolder;
    private int _scanRevision = -1;
    private long _scanToldAt;

    /// <summary>Runs as the count enters each folder, for tests that hold it there while the review draws.</summary>
    internal static Action<string>? ScanFolderForTests { get; set; }

    /// <summary>
    /// While a permanent deletion counts what its folders hold (up to four seconds): the entries counted so far and the
    /// folder being read, so a large folder does not look frozen (L-67). (0, null) before the count or for another review.
    /// </summary>
    public (long Entries, string? Folder) ScanProgress =>
        Volatile.Read(ref _scanRevision) == _revision ? (Interlocked.Read(ref _scanEntries), Volatile.Read(ref _scanFolder)) : (0, null);

    /// <summary>The count's progress, from its thread: told to the review at most ten times a second.</summary>
    private void ReportScan(int revision, long entries, string folder, bool entered)
    {
        Interlocked.Exchange(ref _scanEntries, entries);
        Volatile.Write(ref _scanFolder, folder);
        Volatile.Write(ref _scanRevision, revision);
        if (entered) ScanFolderForTests?.Invoke(folder);
        long now = Environment.TickCount64;
        long told = Interlocked.Read(ref _scanToldAt);
        if (now - told < 100 || Interlocked.CompareExchange(ref _scanToldAt, now, told) != told) return;
        _owner.Post(() => { if (!_disposed && !_submitted && _revision == revision) PreparationChanged?.Invoke(); });
    }

    private LocalDeleteDraft(ListingModel source, Location sourceLocation, SelectionSnapshot roots, int visibleCount,
        IUiDispatcher owner, DeviceIoScheduler io, IFileSystemOperations files, Func<string, string?>? pathRefusal,
        int generation, long markRevision, int appliedView, int focusedStore)
    {
        _source = source;
        _sourceLocation = sourceLocation;
        _roots = roots;
        _visibleCount = visibleCount;
        _owner = owner;
        _io = io;
        _files = files;
        _pathRefusal = pathRefusal;
        _generation = generation;
        _markRevision = markRevision;
        _view = appliedView;
        _focus = focusedStore;
    }

    /// <summary>
    /// The marked items, or the focused one without marks. <paramref name="focusedOnly"/> takes the focused item alone
    /// whatever is marked, bound to that focus: a review of one row (a disk usage row's removal).
    /// </summary>
    public static LocalDeleteDraft? Capture(ListingModel source, IUiDispatcher owner, DeviceIoScheduler io,
        IFileSystemOperations files, Func<string, string?>? pathRefusal = null, bool focusedOnly = false)
    {
        if (!owner.CheckAccess()) throw new InvalidOperationException("Capture the listing on its owning loop.");
        if (source.Location is not { IsFileSystem: true } location ||
            (focusedOnly ? source.CaptureFocusedRoot() : source.CaptureTransferRoots()) is not { } selection) return null;
        return new(source, location, selection.Roots, selection.VisibleRoots, owner, io, files, pathRefusal,
            source.Generation, source.MarkRevision, source.AppliedViewSpecVersion,
            source.HasMarks && !focusedOnly ? -1 : source.FocusedStoreIndex);
    }

    /// <summary>Dense-mark capture runs off the owner loop; a changed listing discards its frozen projection.</summary>
    public static async Task<LocalDeleteDraft?> CaptureAsync(ListingModel source, IUiDispatcher owner,
        DeviceIoScheduler io, IFileSystemOperations files, Func<string, string?>? pathRefusal = null,
        CancellationToken ct = default)
    {
        if (!owner.CheckAccess()) throw new InvalidOperationException("Capture the listing on its owning loop.");
        if (source.MarkedCount <= 64) return Capture(source, owner, io, files, pathRefusal);
        if (source.Location is not { IsFileSystem: true }) return null;
        var captured = await source.CaptureTransferRootsAsync(ct).ConfigureAwait(false);
        if (captured is null) return null;
        var completion = new TaskCompletionSource<LocalDeleteDraft?>(TaskCreationOptions.RunContinuationsAsynchronously);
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
                        if (!captured.IsCurrent || !captured.Location.IsFileSystem)
                        { completion.TrySetResult(null); return; }
                        var roots = captured.TakeRoots();
                        try
                        {
                            var draft = new LocalDeleteDraft(source, captured.Location, roots, captured.VisibleRoots,
                                owner, io, files, pathRefusal, captured.Generation, captured.MarkRevision,
                                captured.AppliedView, captured.FocusedStore);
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

    public void Invalidate()
    {
        RequireOwner();
        _revision++;
        if (_probe is not { } probe) return;
        _probe = null;
        probe.Cancel();
        probe.Dispose();
    }

    public Task<LocalDeleteReview> PrepareAsync(LocalDeleteInput input)
    {
        RequireOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Invalidate();
        int revision = _revision;
        Interlocked.Exchange(ref _preparationState, (long)revision << 32);
        int count = EffectiveCount(input.IncludeHidden);
        if (_submitted || !SelectionIsCurrent())
            return Task.FromResult(new LocalDeleteReview(this, revision, input, count,
                "The panel or selection changed. Open a new deletion review."));
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows())
            return Task.FromResult(new LocalDeleteReview(this, revision, input, count,
                "Reviewed deletion is available on Linux, macOS and Windows in this build."));
        if (count == 0)
            return Task.FromResult(new LocalDeleteReview(this, revision, input, count,
                "No marked items are visible. Include hidden marks or cancel and change the selection."));
        var cancellation = _probe = new CancellationTokenSource();
        var items = _roots.Retain(count);
        return PrepareOwnedAsync(items, input, revision, cancellation.Token);
    }

    private async Task<LocalDeleteReview> PrepareOwnedAsync(SelectionSnapshot items, LocalDeleteInput input,
        int revision, CancellationToken cancellation)
    {
        try
        {
            return await _io.RunOwned(PathUtil.GetDeviceKey(_sourceLocation.Path), IoPriority.Interactive, ct =>
            {
                var reviews = new Dictionary<ItemRef, SourcePathReview>(items.Count);
                var roots = new List<LocalDeleteRoot>(items.Count);
                var clock = Stopwatch.StartNew();
                long scanned = 0;
                int progressStep = 1 + (items.Count - 1) / 64;
                Action<long, string, bool> progress = (entries, folder, entered) => ReportScan(revision, entries, folder, entered);
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var item = items[i];
                    string path = item.FileSystemPath ?? throw new IOException("The selected item is not a local file.");
                    // The item's folder must be one the session accepts; the item itself may be a link, removed as a link.
                    if (_pathRefusal?.Invoke(ParentOf(path)) is { } refusal) throw new IOException(refusal);
                    var evidence = SourcePathReview.Capture(path, _files, ct.ThrowIfCancellationRequested)
                        ?? throw new IOException("A selected item is missing. Refresh the panel and select it again.");
                    if (evidence.Identity is null || OperatingSystem.IsLinux() && evidence.MountId is null)
                        throw new IOException("A selected item's identity is unavailable, so its deletion cannot be bound to it.");
                    if (!SourcePathReview.MatchesSelectionMetadata(item, _files))
                        throw new IOException("A selected item changed since it was listed. Refresh the panel and select it again.");
                    if (OperatingSystem.IsWindows())
                    {
                        roots.Add(PrepareWindowsRoot(path, input, clock, ref scanned, progress, ct));
                        reviews.Add(item, evidence);
                        ReportPrepared(revision, i + 1);
                        int done = i + 1;
                        if (done == items.Count || done % progressStep == 0)
                            _owner.Post(() =>
                            {
                                if (!_disposed && !_submitted && _revision == revision) PreparationChanged?.Invoke();
                            });
                        continue;
                    }
                    var facts = UnixFiles.Stat(path) ?? throw new IOException("A selected item is missing.");
                    var kind = facts.IsLink ? LocalDeleteRootKind.Link : facts.IsDirectory ? LocalDeleteRootKind.Folder :
                        facts.IsRegular ? LocalDeleteRootKind.File : LocalDeleteRootKind.Special;
                    if (kind == LocalDeleteRootKind.Folder &&
                        (UnixFiles.Stat(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!, followLinks: true)
                            is not { } parent || parent.Device != facts.Device ||
                         UnixFiles.LinuxMountId(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!) != evidence.MountId))
                        throw new IOException(TerminalSafeName(item.Name) +
                            " is where another file system is mounted. FileCat does not delete a mount point or move it to the Trash.");
                    string? route = ReviewedRemovalRoute.Refusal(path);
                    if (route is not null && input.Permanent) throw new IOException(route);
                    string? trashProblem = route;
                    if (!input.Permanent && trashProblem is null)
                    {
                        var classification = _files.ClassifyRecycle(path, facts.IsDirectory && !facts.IsLink ? -1 : facts.Size);
                        if (classification is not (RecycleClassification.Recyclable or RecycleClassification.Unknown))
                            trashProblem = RecycleText.Explain(classification);
                    }
                    var counts = new Counts();
                    if (kind == LocalDeleteRootKind.Folder && input.Permanent)
                        Scan(path, facts.Device, evidence.MountId, counts, clock, ref scanned, progress, ct);
                    else if (kind == LocalDeleteRootKind.File) counts.Bytes = facts.Size;
                    roots.Add(new LocalDeleteRoot(path, kind, counts.Bytes, counts.Files, counts.Folders, counts.Links,
                        counts.Other, counts.Partial, counts.Mounts, counts.Unreadable, trashProblem) { Unaddressable = counts.Unaddressable });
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
                string? problem = !input.Permanent && roots.All(root => root.TrashProblem is not null)
                    ? "None of these items can go to the Trash here: " + roots[0].TrashProblem +
                      " A permanent deletion needs its own review."
                    : null;
                return new LocalDeleteReview(this, revision, input, items.Count, problem, roots, reviews);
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

    private sealed class Counts
    {
        internal long Bytes, Files, Folders, Links, Other;
        internal int Mounts, Unreadable, Unaddressable;
        internal bool Partial;
    }

    /// <summary>
    /// Counts a folder's contents without following a link or entering another mount, within the budget, telling
    /// <paramref name="progress"/> each folder it enters and every 1,024 entries (L-67).
    /// </summary>
    private static void Scan(string root, ulong device, ulong? mount, Counts counts, Stopwatch clock, ref long scanned,
        Action<long, string, bool> progress, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            progress(scanned, directory, true);
            IEnumerator<string> children;
            try { children = Directory.EnumerateFileSystemEntries(directory).GetEnumerator(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { counts.Unreadable++; continue; }
            using (children)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (scanned >= ScanEntryLimit || clock.Elapsed >= ScanTimeLimit) { counts.Partial = true; return; }
                    try { if (!children.MoveNext()) break; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { counts.Unreadable++; break; }
                    if (++scanned % 1024 == 0) progress(scanned, directory, false);
                    string child = children.Current;
                    if (PathUtil.HasAmbiguousUnixName(child)) { counts.Unaddressable++; continue; }
                    if (UnixFiles.Stat(child) is not { } facts) continue;
                    if (facts.IsLink) counts.Links++;
                    else if (facts.IsDirectory)
                    {
                        if (facts.Device != device || UnixFiles.LinuxMountId(child) != mount) { counts.Mounts++; continue; }
                        counts.Folders++;
                        pending.Push(child);
                    }
                    else if (facts.IsRegular) { counts.Files++; counts.Bytes += facts.Size; }
                    else counts.Other++;
                }
            }
        }
    }

    /// <summary>
    /// Windows: the item's own attributes decide its kind. A symbolic link, junction or volume mount point goes as a link
    /// and is never entered; another reparse point (a cloud placeholder) is the file or folder it stands for, as the
    /// removal treats it. A permanent folder deletion counts its contents without entering a link.
    /// </summary>
    private LocalDeleteRoot PrepareWindowsRoot(string path, LocalDeleteInput input, Stopwatch clock, ref long scanned,
        Action<long, string, bool> progress, CancellationToken ct)
    {
        var attributes = File.GetAttributes(path);
        bool directory = (attributes & FileAttributes.Directory) != 0;
        var kind = ReparseLinks.IsLink(path) ? LocalDeleteRootKind.Link : directory ? LocalDeleteRootKind.Folder :
            (attributes & FileAttributes.Device) != 0 ? LocalDeleteRootKind.Special : LocalDeleteRootKind.File;
        long size = kind == LocalDeleteRootKind.File ? new FileInfo(path).Length : -1;
        string? route = ReviewedRemovalRoute.Refusal(path);
        if (route is not null && input.Permanent) throw new IOException(route);
        string? trashProblem = route;
        if (!input.Permanent && trashProblem is null)
        {
            var classification = _files.ClassifyRecycle(path, kind == LocalDeleteRootKind.Folder ? -1 : Math.Max(0, size));
            if (classification is not (RecycleClassification.Recyclable or RecycleClassification.Unknown))
                trashProblem = RecycleText.Explain(classification);
        }
        var counts = new Counts();
        if (kind == LocalDeleteRootKind.Folder && input.Permanent) ScanWindows(path, counts, clock, ref scanned, progress, ct);
        else if (kind == LocalDeleteRootKind.File) counts.Bytes = size;
        return new LocalDeleteRoot(path, kind, counts.Bytes, counts.Files, counts.Folders, counts.Links,
            counts.Other, counts.Partial, counts.Mounts, counts.Unreadable, trashProblem);
    }

    /// <summary>Windows: counts a folder's contents without entering a reparse point, within the budget, telling its progress.</summary>
    private static void ScanWindows(string root, Counts counts, Stopwatch clock, ref long scanned,
        Action<long, string, bool> progress, CancellationToken ct)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            progress(scanned, directory, true);
            IEnumerator<FileSystemInfo> children;
            try { children = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options).GetEnumerator(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { counts.Unreadable++; continue; }
            using (children)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (scanned >= ScanEntryLimit || clock.Elapsed >= ScanTimeLimit) { counts.Partial = true; return; }
                    try { if (!children.MoveNext()) break; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { counts.Unreadable++; break; }
                    if (++scanned % 1024 == 0) progress(scanned, directory, false);
                    var child = children.Current;
                    bool link;
                    try { link = (child.Attributes & FileAttributes.ReparsePoint) != 0 && ReparseLinks.IsLink(child.FullName); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { counts.Unreadable++; continue; }
                    if (link) counts.Links++;
                    else if (child is DirectoryInfo) { counts.Folders++; pending.Push(child.FullName); }
                    else if (child is FileInfo file) { counts.Files++; counts.Bytes += file.Length; }
                    else counts.Other++;
                }
            }
        }
    }

    private static string ParentOf(string path) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;

    private static string TerminalSafeName(string name) =>
        "\"" + new string(name.Select(c => char.IsControl(c) ? '?' : c).ToArray()) + "\"";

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

    public bool IsCurrent(LocalDeleteReview review)
    {
        RequireOwner();
        return !_disposed && !_submitted && ReferenceEquals(review.Draft, this) && review.Revision == _revision &&
            SelectionIsCurrent();
    }

    /// <summary>Submit the accepted revision exactly once, binding every root to its reviewed identity.</summary>
    public Job Submit(LocalDeleteReview review, JobManager jobs, Action<Job> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        if (!IsCurrent(review) || !review.IsPrepared || review.Sources is null)
            throw new InvalidOperationException("The deletion review is no longer current. Review it again.");
        _submitted = true;
        var items = _roots.Retain(review.RootCount);
        try
        {
            return jobs.SubmitWithRegistration(new JobRequest
            {
                Kind = review.Input.Permanent ? JobKind.Delete : JobKind.Recycle,
                Sources = items,
                ExpectedSources = review.Sources,
                Mode = QueueMode.Start,
                Options = new() { PermanentlyDeleteUnrecyclable = false },
            }, register);
        }
        catch
        {
            items.Release();
            throw;
        }
    }

    private bool SelectionIsCurrent() =>
        !_source.IsDisposed && _source.Location == _sourceLocation && ReferenceEquals(_source.Store, _roots.Store)
        && _source.Generation == _generation && _source.MarkRevision == _markRevision
        && _source.ViewSpecVersion == _view && _source.AppliedViewSpecVersion == _view
        && (_focus < 0 || _source.FocusedStoreIndex == _focus);

    private void RequireOwner()
    {
        if (!_owner.CheckAccess()) throw new InvalidOperationException("Use the deletion draft on its owning loop.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        Invalidate();
        _disposed = true;
        _roots.Release();
    }
}
