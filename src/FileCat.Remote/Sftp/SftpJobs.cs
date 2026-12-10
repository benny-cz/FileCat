using System.Diagnostics;
using FileCat.Core.Archives;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Remote.Sftp;

/// <summary>Registers the job executors for SFTP locations with the job engine (idempotent).</summary>
public static class SftpJobs
{
    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;
        JobExecutors.RegisterModule((job, fs, providers, journal) =>
        {
            if (!providers.TryGet(Schemes.Sftp, out var p) || p is not SftpProvider sftp) return null;
            var r = job.Request;
            bool toSftp = r.Destination?.Scheme == Schemes.Sftp;
            bool fromSftp = r.Sources.Count > 0 && r.Sources.All(s => s.Parent.Scheme == Schemes.Sftp);
            bool sameServer = toSftp && fromSftp && r.Sources.All(s => s.Parent.Session == r.Destination!.Session);
            return r.Kind switch
            {
                JobKind.Move when sameServer => new SftpMoveExecutor(job, fs, journal, sftp),
                JobKind.Copy or JobKind.Move when toSftp && (r.Kind == JobKind.Copy || r.Sources.All(s => s.Parent.IsFileSystem)) =>
                    new SftpUploadExecutor(job, fs, journal, sftp, providers),
                JobKind.Move when fromSftp && r.Destination is { IsFileSystem: true } => new SftpDownloadMoveExecutor(job, fs, journal, sftp, providers),
                JobKind.Delete when fromSftp => new SftpDeleteExecutor(job, fs, journal, sftp),
                JobKind.Rename when fromSftp && r.Sources.Count == 1 && r.NewName is not null => new SftpRenameExecutor(job, fs, journal, sftp),
                JobKind.CreateDirectory when toSftp && r.NewName is not null => new SftpCreateDirectoryExecutor(job, fs, journal, sftp),
                _ => null,
            };
        });
    }
}

/// <summary>
/// Shared plumbing: one leased connection per job (re-established after a break when the user retries), and folder
/// listings that are refreshed after every change so remote items are always changed through current entries. A name
/// the job itself added does not refresh its folder's listing for every other name (copying many files into one folder
/// would list the growing folder once per file).
/// </summary>
internal abstract class SftpExecutorBase(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp) : ExecutorBase(job, fs, journal)
{
    protected readonly SftpProvider Sftp = sftp;

    /// <summary>A fresh server entry must still describe the root the person selected. Servers may offer no stable ID,
    /// so this is a conservative kind/size/time check in addition to the channel's entry-bound mutation.</summary>
    protected static bool MatchesSelectedRoot(ItemRef selected, IRemoteEntry fresh)
    {
        if (selected.Size < 0 && selected.Modified == 0 && selected.Flags == EntryFlags.None)
            return true; // Older callers supplied a name only; the channel still binds mutations to a fresh entry.
        bool selectedLink = (selected.Flags & EntryFlags.Link) != 0;
        if (selectedLink != fresh.IsLink) return false;
        if (selectedLink) return true; // Panel metadata for a link may describe its target, not the link itself.
        if (selected.IsContainer != fresh.IsDirectory) return false;
        if (!fresh.IsDirectory && selected.Size >= 0 && selected.Size != fresh.Size) return false;
        if (selected.Modified > 0 && selected.Modified != fresh.ModifiedUtc.Ticks) return false;
        return true;
    }
    private SftpLease? _lease;
    private readonly Dictionary<string, Dictionary<string, IRemoteEntry>> _listings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _added = new(StringComparer.Ordinal);

    protected ISftpChannel Channel => (_lease ??= Sftp.Lease(ConnectionLocation, Job.Token)).Channel;

    /// <summary>The location whose connection the job uses.</summary>
    protected abstract Location ConnectionLocation { get; }

    public sealed override void Execute()
    {
        Exception? primaryError = null;
        try { Run(); }
        catch (Exception error) { primaryError = error; throw; }
        finally
        {
            if (primaryError is null) _lease?.Dispose();
            else
            {
                try { _lease?.Dispose(); }
                catch (Exception closeError) { AppLog.Warn("Could not close a remote job connection after work failed", closeError); }
            }
        }
    }

    protected abstract void Run();

    /// <summary>After a broken connection, the next use connects again.</summary>
    protected void Reconnect()
    {
        if (_lease is null) return;
        var previous = _lease;
        _lease = null;
        ForgetListings();
        previous.Broken = true;
        // The user has chosen Retry after a failed operation; retire its broken channel and admit a new one.
        try { previous.Dispose(); }
        catch (Exception ex) { AppLog.Warn("Could not close a broken remote connection before retry", ex); }
    }

    private void ForgetListings()
    {
        _listings.Clear();
        _added.Clear();
    }

    /// <summary>A folder's entries, listed again when the job added names since it was listed.</summary>
    protected IReadOnlyDictionary<string, IRemoteEntry> Entries(string folder)
    {
        if (_added.ContainsKey(folder)) Changed(folder);
        return Listing(folder);
    }

    /// <summary>One entry: its folder is listed again only when the job itself added this name since.</summary>
    protected IRemoteEntry? Entry(string folder, string name)
    {
        if (_added.TryGetValue(folder, out var names) && names.Contains(name)) Changed(folder);
        return Listing(folder).GetValueOrDefault(name);
    }

    private Dictionary<string, IRemoteEntry> Listing(string folder)
    {
        if (!_listings.TryGetValue(folder, out var map))
        {
            map = new Dictionary<string, IRemoteEntry>(StringComparer.Ordinal);
            foreach (var e in Channel.ListAll(folder, Job.Token)) map[e.Name] = e;
            _listings[folder] = map;
        }
        return map;
    }

    /// <summary>An entry from a listing made now: what a change must act on.</summary>
    protected IRemoteEntry? FreshEntry(string folder, string name)
    {
        Changed(folder);
        return Entry(folder, name);
    }

    protected void Changed(string folder)
    {
        _listings.Remove(folder);
        _added.Remove(folder);
    }

    /// <summary>The job created <paramref name="name"/> in a folder: the folder's listing stays valid for every other name.</summary>
    protected void Added(string folder, string name)
    {
        if (!_listings.ContainsKey(folder)) return;
        if (!_added.TryGetValue(folder, out var names)) _added[folder] = names = new HashSet<string>(StringComparer.Ordinal);
        names.Add(name);
    }

    /// <summary>
    /// Runs a remote step; failures ask Retry/Skip/Cancel like local ones, and a retry after a lost connection
    /// connects again first. Returns false when the user skipped.
    /// </summary>
    protected bool Remote(string path, string what, Action action)
    {
        while (true)
        {
            Job.Checkpoint();
            try
            {
                action();
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (RefusedOperationException ex)
            {
                // Trying again would be refused again: the item fails with the reason, without a question.
                Issue(IssueSeverity.Error, path, $"Could not {what}: {ex.Message}", StepOutcome.Failed, "refused");
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                bool lost = ex is RemoteDisconnectedException;
                var d = Job.Ask(new ErrorRequest($"Could not {what}", ErrorText.Describe(ex) + (lost ? " Retry connects again." : ""), path, CanRetry: true,
                    lost ? "disconnected" : ErrorText.Classify(ex)));
                switch (d.Action)
                {
                    case DecisionAction.Retry:
                        if (lost || _lease is { Channel.IsConnected: false }) Reconnect();
                        ForgetListings();
                        continue;
                    case DecisionAction.Skip:
                        Issue(IssueSeverity.Error, path, $"Could not {what}: {ErrorText.Describe(ex)}", StepOutcome.Skipped, lost ? "disconnected" : ErrorText.Classify(ex));
                        return false;
                    default:
                        throw new OperationCanceledException();
                }
            }
        }
    }

    /// <summary>
    /// Renames or moves exactly this entry. A link only where the server renames links themselves: ProFTPD's SFTP renamed
    /// and moved a link's target instead (release issue I46), and SSH.NET cannot read a link to check or undo it.
    /// </summary>
    protected void MoveEntry(IRemoteEntry entry, string newPath)
    {
        if (entry.IsLink && !Channel.RenamesLinksThemselves)
            throw new RefusedOperationException("it is a link, and FileCat renames and moves links over SFTP only on OpenSSH servers: others may rename the link's target instead (ProFTPD's SFTP does).");
        entry.MoveTo(newPath);
    }

    /// <summary>
    /// Deletes an entry; a folder (never a link) is emptied bottom-up first. Returns false when something stayed.
    /// <paramref name="count"/> counts items for progress (moves already counted them while copying).
    /// </summary>
    protected bool DeleteTree(IRemoteEntry entry, bool count)
    {
        Job.SetCurrent(entry.FullPath);
        if (entry.IsDirectory && !entry.IsLink)
        {
            IReadOnlyList<IRemoteEntry> children = [];
            if (!Remote(entry.FullPath, "read the folder", () => children = Channel.ListAll(entry.FullPath, Job.Token)))
            {
                if (count) Job.ItemFailed();
                return false;
            }
            if (count) Job.AddTotals(children.Count, 0);
            bool all = true;
            foreach (var child in children)
            {
                Job.Checkpoint();
                all &= DeleteTree(child, count);
            }
            if (!all)
            {
                if (count) Job.ItemFailed();
                Issue(IssueSeverity.Warning, entry.FullPath, "The folder was kept because some items in it were not deleted.", StepOutcome.PartiallyApplied);
                return false;
            }
        }
        bool ok = Remote(entry.FullPath, "delete the item", entry.Delete);
        if (count)
        {
            if (ok) Job.ItemDone();
            else Job.ItemFailed();
        }
        return ok;
    }

    protected static FileSystemItemInfo Info(IRemoteEntry e) =>
        new(e.FullPath, e.IsDirectory && !e.IsLink, e.IsLink, e.IsDirectory ? -1 : e.Size, e.ModifiedUtc, DateTime.MinValue,
            e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal);

    protected string UniqueName(string folder, string name, bool isDirectory)
    {
        var names = Entries(folder);
        return PathUtil.MakeUniqueName(name, n => names.ContainsKey(n), isDirectory);
    }

    /// <summary>A reviewed server target must still be a directory without a linked path component.</summary>
    protected bool ReviewedDestinationCurrent(string path, bool cleanup = false)
    {
        CancellationToken token = cleanup ? CancellationToken.None : Job.Token;
        try
        {
            return RemoteDirectoryReview.IsOrdinary(Channel, path, token, cleanup ? null : Job.Checkpoint);
        }
        catch (OperationCanceledException) when (cleanup) { return false; }
        catch (RemoteDisconnectedException) { Reconnect(); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { return false; }
    }
}

/// <summary>
/// Copies into an SFTP folder (plan §14.1): each file is written under a private temporary name, checked for its size,
/// and then published by renaming; replacing uses posix-rename (atomic) where the server has it and otherwise deletes
/// the old file just before. A move deletes a local source only after its copy is published and checked.
/// </summary>
internal sealed class SftpUploadExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp, ProviderRegistry providers)
    : SftpExecutorBase(job, fs, journal, sftp), IHonorsTransferFilter, IHonorsReadBackVerification
{
    private const int BufferSize = 256 * 1024;
    private int _temp;
    private bool _notedNonAtomic;
    private sealed class PublicationState { public bool RetainStageForReview; }

    private bool Moving => Job.Request.Kind == JobKind.Move;
    private TransferOptions Options => Job.Request.Options;

    protected override Location ConnectionLocation => Job.Request.Destination!;

    private string TempName(string folder) =>
        RemotePath.Combine(folder, $"{JournalRecovery.StagedPrefix}{Path.GetFileNameWithoutExtension(Journal.Path)[^8..]}-{Interlocked.Increment(ref _temp)}");

    protected override void Run()
    {
        var sources = Job.Request.Sources;
        string destFolder = Sftp.Resolve(Job.Request.Destination!, Channel);
        if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
        {
            for (int i = 0; i < sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
            Issue(IssueSeverity.Error, destFolder,
                "Not uploaded: the reviewed server destination is missing, linked, or no longer an ordinary folder. Refresh and review F5 again.",
                StepOutcome.Failed, "review-stale");
            return;
        }
        if(Job.Request.EditUpload is { } retained)
        {
            retained.RequireRequest(Job.Request);
            var observed=retained.Observe(Job.Token);
            // SFTP times have whole-second precision; the native snapshot retains its exact original timestamp.
            var incoming=new FileSystemItemInfo(Job.Request.Sources[0].Name,false,false,observed.Version.Length,
                observed.MemberModified is {} modified?DateTimeOffset.FromUnixTimeSeconds(modified.Seconds).UtcDateTime:DateTime.MinValue,
                DateTime.MinValue,FileAttributes.Normal);
            Job.AddTotals(1,observed.Version.Length);
            bool copied=UploadFile(()=>new RetainedEditUploadStream(retained.OpenReadView(observed,Job.Token),observed.Version),
                incoming,Job.Request.Sources[0].FileSystemPath!,destFolder,Job.Request.NewName!,out _,out _,
                retained:new ArchiveRetainedBinding(retained,observed));
            if(copied)Job.RootCompleted(0);else Job.RootFailed(0);
            CompleteUpload();return;
        }
        if (Job.Request.RequireSourceListingRevision)
        {
            bool current = true;
            foreach (var group in sources.GroupBy(root => root.Parent.Scheme))
            {
                Job.Checkpoint();
                try
                {
                    current &= providers.Get(group.Key) is ISelectedSourceReview review &&
                        review.MatchesSelectedSources(group.ToArray(), Job.Token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
                { current = false; }
            }
            if (!current)
            {
                for (int i = 0; i < sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
                Issue(IssueSeverity.Error, destFolder,
                    "Not uploaded: a selected server source changed or could not be checked after review. Refresh and select it again.",
                    StepOutcome.Failed, "review-stale");
                return;
            }
        }
        CountLocalTotals(sources);
        var movedRoots = Moving ? new List<MovedSource>() : null;
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var source = sources[i];
            SourcePathReview? sourceReview = null;
            if (Job.Request.ExpectedSources is { } reviewed)
            {
                if (source.FileSystemPath is not { } reviewedPath ||
                    !reviewed.TryGetValue(source, out sourceReview) || sourceReview is null ||
                    !ReviewedLocalSourceCurrent(reviewedPath, sourceReview))
                {
                    Job.ItemFailed();
                    Job.RootFailed(i);
                    Issue(IssueSeverity.Error, source.Name,
                        "Not uploaded: the selected local source changed after review. Select it again.", StepOutcome.Failed, "review-stale");
                    continue;
                }
            }
            string name = sources.Count == 1 && !string.IsNullOrEmpty(Job.Request.NewName) ? Job.Request.NewName! : source.Name;
            if (RemotePath.ProblemWithName(name) is not null)
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Error, source.Name, $"\"{name}\" cannot be a name on the server.", StepOutcome.Failed);
                continue;
            }
            // A local path bypasses provider admission; retain the same explicit link scope there too.
            if (source.FileSystemPath is { } linkPath &&
                ((source.Flags & EntryFlags.Link) != 0 || Fs.TryGetInfo(linkPath) is { IsLink: true }))
            {
                SkipLink(source.Name);
                Job.RootFailed(i);
                continue;
            }
            bool ok = source.FileSystemPath is { } local
                ? Directory.Exists(local) && !IsLink(local) ? UploadLocalFolder(local, destFolder, name, sourceReview) : UploadLocalFile(local, destFolder, name, movedRoots, sourceReview)
                : UploadProviderItem(source, destFolder, name);
            if (ok) Job.RootCompleted(i);
            else Job.RootFailed(i);
        }
        if (movedRoots is { Count: > 0 }) RetireMovedSources(movedRoots);
        CompleteUpload();
    }

    private void CompleteUpload()
    {
        if (_timesNotKept > 0)
            Issue(IssueSeverity.Info, _firstTimeNotKept!, _timesNotKept == 1
                ? "The server did not keep this file's modified time: on the server it shows when the file arrived."
                : $"The server did not keep the modified times of {_timesNotKept:N0} uploaded files, this one among them: on the server they show when the files arrived.", StepOutcome.Committed);
        Job.TotalsFinal = true;
        Job.SetCurrent(null);
    }

    /// <summary>Uploaded files whose time the server did not keep (I43), told once at the end.</summary>
    private int _timesNotKept;
    private string? _firstTimeNotKept;

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private bool ReviewedLocalSourceCurrent(string path, SourcePathReview reviewed)
    {
        try { return reviewed.Matches(path, Fs, Job.Checkpoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { return false; }
    }

    private void CountLocalTotals(IReadOnlyList<ItemRef> sources)
    {
        long files = 0, bytes = 0;
        foreach (var s in sources)
        {
            if (s.FileSystemPath is not { } p)
            {
                // Provider folders are counted as their members arrive, without a phantom file for the root.
                if (!s.IsContainer)
                {
                    files++;
                    if (s.Size > 0) bytes += s.Size;
                }
                continue;
            }
            // Do not count a selected link's target or recursively enumerate a linked root.
            if ((s.Flags & EntryFlags.Link) != 0 || Fs.TryGetInfo(p) is { IsLink: true }) continue;
            if (File.Exists(p))
            {
                files++;
                bytes += new FileInfo(p).Length;
                continue;
            }
            try
            {
                foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                {
                    if (Options.Filter is { } filter && !filter.IsMatch(f.Name)) continue;
                    files++;
                    bytes += f.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Job.AddTotals(files, bytes);
    }

    private bool UploadLocalFolder(string local, string destFolder, string name, SourcePathReview? sourceReview = null)
    {
        if (sourceReview is not null && !ReviewedLocalSourceCurrent(local, sourceReview))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, local, "Not uploaded: the selected local folder changed after review.", StepOutcome.Failed, "review-stale");
            return false;
        }
        if (!AdmitName(name, local)) return false;
        string dst = RemotePath.Combine(destFolder, name);
        Job.SetCurrent(local);
        if (!EnsureFolder(destFolder, name, local)) return false;
        bool all = true;
        IEnumerable<FileSystemInfo> children;
        try { children = new DirectoryInfo(local).EnumerateFileSystemInfos().OrderBy(c => c.Name, StringComparer.Ordinal).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, local, "The folder could not be read: " + ErrorText.Describe(ex), StepOutcome.Failed);
            return false;
        }
        var moved = Moving ? new List<MovedSource>() : null;
        foreach (var child in children)
        {
            Job.Checkpoint();
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, child.FullName, "Links are not followed while copying to a server; it was skipped.", StepOutcome.Skipped);
                all &= !Moving; // a move keeps the folder that still holds it
                continue;
            }
            // "Only files matching": the others stay here, and so does their folder when moving.
            if (child is FileInfo && Options.Filter is { } filter && !filter.IsMatch(child.Name))
            {
                all &= !Moving;
                continue;
            }
            all &= child is DirectoryInfo ? UploadLocalFolder(child.FullName, dst, child.Name) : UploadLocalFile(child.FullName, dst, child.Name, moved);
        }
        if (moved is { Count: > 0 }) RetireMovedSources(moved);
        if (all && Moving)
        {
            try { Fs.DeleteDirectory(local); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Issue(IssueSeverity.Warning, local, "Everything was moved, but the emptied folder could not be removed: " + ErrorText.Describe(ex), StepOutcome.PartiallyApplied);
            }
        }
        return all;
    }

    /// <summary>Creates the folder on the server, or merges into an existing one.</summary>
    private bool EnsureFolder(string destFolder, string name, string sourceDisplay)
    {
        string dst = RemotePath.Combine(destFolder, name);
        if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dst, "Not copied: a server destination folder changed or became a link after review.",
                StepOutcome.Failed, "review-stale");
            return false;
        }
        IRemoteEntry? existing = null;
        if (!Remote(dst, "read the destination folder", () => existing = Entry(destFolder, name))) return false;
        if (existing is { IsDirectory: true, IsLink: false }) return true;
        if (existing is not null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, sourceDisplay, $"\"{name}\" exists on the server and is not a folder. Rename one of them, then copy again.", StepOutcome.Failed);
            return false;
        }
        bool made = Remote(dst, "create a folder", () => Channel.CreateDirectory(dst));
        if (made) Added(destFolder, name);
        else Changed(destFolder);
        return made;
    }

    /// <summary>A moved file whose published copy is checked, and its local source removed, with its folder's others.</summary>
    private sealed record MovedSource(string Local, string DestFolder, string Name, FileSystemItemInfo Uploaded, string? ApprovedEfsIdentity);

    /// <param name="moved">Where a moved file waits to be checked with the others of its folder; without it, at once.</param>
    private bool UploadLocalFile(string local, string destFolder, string name, List<MovedSource>? moved = null,
        SourcePathReview? sourceReview = null)
    {
        if (!AdmitName(name, local)) return false;
        FileSystemItemInfo? info = Fs.TryGetInfo(local);
        if (info is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, local, "The file no longer exists.", StepOutcome.Failed);
            return false;
        }
        if (info.IsLink)
        {
            SkipLink(local);
            return false;
        }
        bool ok = UploadFile(() =>
        {
            if (sourceReview is not null && !ReviewedLocalSourceCurrent(local, sourceReview))
                throw new RefusedOperationException("the selected local source changed after review; select it again.");
            return new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
        },
            info, local, destFolder, name, out string published, out string? approvedEfsIdentity,
            unchanged: () => sourceReview is not null ? ReviewedLocalSourceCurrent(local, sourceReview) :
                Fs.TryGetInfo(local) is { } now && now.Size == info.Size && now.ModifiedUtc == info.ModifiedUtc,
            refreshSource: () =>
            {
                if (sourceReview is not null && !ReviewedLocalSourceCurrent(local, sourceReview))
                    throw new RefusedOperationException("the selected local source changed after review; select it again.");
                return info = Fs.TryGetInfo(local) ?? throw new FileNotFoundException("The upload source no longer exists.", local);
            },
            localSourcePath: local, immutableSourceReview: sourceReview is not null);
        if (ok && Moving)
        {
            // Checked against the copy under the name it was published as: "a (2).txt" after Keep both (review finding R-M1).
            var source = new MovedSource(local, destFolder, published, info, approvedEfsIdentity);
            if (moved is not null) moved.Add(source);
            else RetireMovedSources([source]);
        }
        return ok;
    }

    /// <summary>
    /// Checks moved files' published copies and removes their local sources, after their folder's uploads. One listing of
    /// the destination folder serves them all, renewed at most every half minute, where each file used to list the
    /// whole folder again (O(N²) for N files into one folder; review finding R-M3). Each file's bytes are still read
    /// again, on the server and here.
    /// </summary>
    private void RetireMovedSources(IReadOnlyList<MovedSource> moved)
    {
        var listed = new Dictionary<string, Stopwatch>(StringComparer.Ordinal);
        foreach (var source in moved)
        {
            Job.Checkpoint();
            if (!listed.TryGetValue(source.DestFolder, out var age) || age.Elapsed > TimeSpan.FromSeconds(30))
            {
                Changed(source.DestFolder);
                listed[source.DestFolder] = Stopwatch.StartNew();
            }
            DeletePublishedLocalSource(source.Local, source.DestFolder, source.Name, source.Uploaded, source.ApprovedEfsIdentity);
        }
    }

    /// <summary>
    /// Move the pathname out of the way before the final byte check. A concurrent replacement of the original name
    /// then cannot become the object deleted by this job. An interrupted hold is named in the durable journal and is
    /// never removed by generic staging cleanup.
    /// </summary>
    private void DeletePublishedLocalSource(string local, string destFolder, string name, FileSystemItemInfo uploaded, string? approvedEfsIdentity)
    {
        string held = Path.Combine(Path.GetDirectoryName(local)!, ".FileCat-move-hold-" + Guid.NewGuid().ToString("N"));
        // The held file is the user's original, never a staged copy. Journaled as a rename back to its own name through
        // the hold name, and durably before the move: after a crash, interrupted-job review puts it back under its name,
        // or keeps it and says where; it never offers to delete it (review finding R-H1).
        int step = Journal.RenameVia(local, local, held);
        Journal.Flush();
        bool moved = false;
        try
        {
            var current = Fs.TryGetInfo(local);
            if (current is null || current.IsDirectory || current.IsLink ||
                current.Size != uploaded.Size || current.ModifiedUtc != uploaded.ModifiedUtc)
                throw new IOException("The local source changed before it could be removed.");
            string? before = Fs.GetFileIdentity(local);
            if (approvedEfsIdentity is null ? IsEfsProtected(current) : before != approvedEfsIdentity)
                throw new IOException("The current local file has no matching approval to move without Windows EFS protection.");
            Fs.Move(local, held, replaceExisting: false, writeThrough: true);
            moved = true;
            // On FAT and exFAT the longer hold name can move the file's directory entry, and with it its identity (review
            // finding R-M2): there the identity is the held file's from here on, and the bytes compared below decide.
            string? identity = Fs.GetFileIdentity(held);
            var heldInfo = Fs.TryGetInfo(held);
            if (heldInfo is null || heldInfo.IsDirectory || heldInfo.IsLink || heldInfo.Size != uploaded.Size ||
                heldInfo.ModifiedUtc != uploaded.ModifiedUtc ||
                before is not null && identity != before && Fs.GetVolumeInfo(held).IdentitySurvivesRename)
                throw new IOException("The held local source is not the selected file.");
            if (approvedEfsIdentity is null && IsEfsProtected(heldInfo))
                throw new IOException("The local source became EFS-protected and was kept.");

            string remote = RemotePath.Combine(destFolder, name);
            var published = Entry(destFolder, name);
            if (published is null || published.IsDirectory || published.IsLink || published.Size != uploaded.Size)
                throw new IOException("The published server file is no longer the complete expected file.");
            if (!HeldSourceMatchesRemote(held, remote, uploaded.Size))
                throw new IOException("The held local bytes differ from the published server bytes.");
            // The held name is private to this job. A replacement of the original pathname is left untouched. Its time is
            // compared too: a program that still had the file open can rewrite it in place, at the same size (a Low of the
            // review of 67b3d66a).
            if (Fs.TryGetInfo(held) is not { IsDirectory: false, IsLink: false } after || after.Size != uploaded.Size ||
                after.ModifiedUtc != uploaded.ModifiedUtc || identity is not null && Fs.GetFileIdentity(held) != identity)
                throw new IOException("The held local source changed during verification.");
            if (approvedEfsIdentity is null && IsEfsProtected(after))
                throw new IOException("The local source became EFS-protected during verification and was kept.");
            Fs.DeleteFile(held);
            Journal.Done(step, StepOutcome.Committed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException)
        {
            bool restored = !moved;
            if (moved)
            {
                try
                {
                    Fs.Move(held, local, replaceExisting: false, writeThrough: true);
                    restored = true;
                }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // The step stays open, so that interrupted-job review finds the held original and restores it.
                    Journal.RequireRecovery();
                    Journal.Note($"The published remote copy needs review; local source retained at {held}: {ErrorText.Describe(restore)}");
                }
            }
            if (restored) Journal.Done(step, StepOutcome.PartiallyApplied);
            Issue(IssueSeverity.Warning, local, restored
                ? "Copied to the server, but the local source could not be proven identical to the published copy or safely removed. It was kept here; both versions may exist. " + ErrorText.Describe(ex)
                : $"Copied to the server, but the local source could not be restored to its original name. It is retained at {held}; review both locations before retrying. " + ErrorText.Describe(ex),
                restored ? StepOutcome.PartiallyApplied : StepOutcome.Uncertain);
            if (ex is OperationCanceledException) throw;
        }
    }

    /// <summary>
    /// Reads both copies whole, shown as verification, paused and stopped like it, and the server's at the speed limit
    /// (review finding R-M3).
    /// </summary>
    private bool HeldSourceMatchesRemote(string held, string remote, long length)
    {
        Job.SetCurrent(held + " (verifying moved source)");
        Job.AddVerifyTotal(2 * length);
        long verified = 0, streamDone = 0;
        void Progress(long done)
        {
            Job.AddVerified(done - streamDone);
            verified += done - streamDone;
            streamDone = done;
            Job.Checkpoint();
        }
        try
        {
            var pace = new TransferPace();
            byte[] theirHash, ourHash;
            using (var theirStream = Channel.OpenRead(remote, length))
                theirHash = PortableFileOperations.HashStream(theirStream, System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token,
                    done => { Progress(done); Job.Throttle(done, pace); }, length);
            streamDone = 0;
            using (var ourStream = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                ourHash = PortableFileOperations.HashStream(ourStream, System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token, Progress, length);
            return ourHash.AsSpan().SequenceEqual(theirHash);
        }
        catch
        {
            // A retry reads both again: this attempt's reading does not count.
            Job.AddVerified(-verified);
            Job.AddVerifyTotal(-2 * length);
            throw;
        }
    }

    private bool UploadProviderItem(ItemRef item, string destFolder, string name)
    {
        Job.Checkpoint();
        if (!AdmitName(name, item.Name)) return false;
        if ((item.Flags & EntryFlags.Link) != 0)
        {
            SkipLink(item.Name);
            return false;
        }
        var provider = providers.Get(item.Parent.Scheme);
        var derived = OperatingSystem.IsWindows() ? provider as IUnprotectedContentOutput : null;
        if (derived is not null)
        {
            try { derived.RequireClearOutputSource(item.Parent, ContentOutputKind.RemoteUpload); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, item.Name, "Could not read the item for upload: " + ErrorText.Describe(ex), StepOutcome.Failed);
                return false;
            }
        }
        if (item.IsContainer)
        {
            var location = provider.GetChildLocation(item.Parent, new EntryData(item.Name, item.Kind));
            if (location is null)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, item.Name, "This folder cannot be opened for copying.", StepOutcome.Failed);
                return false;
            }
            if (!EnsureFolder(destFolder, name, item.Name)) return false;
            var children = new List<EntryData>();
            var sink = new ListSink(children);
            try { provider.EnumerateAsync(location, sink, Job.Token).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, item.Name, "The folder could not be read: " + ErrorText.Describe(ex), StepOutcome.Failed);
                return false;
            }
            // Readable members may still arrive, but an incomplete listing cannot certify the whole root.
            foreach (string warning in sink.Issues)
                Issue(IssueSeverity.Warning, item.Name, "Folder listing warning: " + warning, StepOutcome.PartiallyApplied);
            bool all = sink.Issues.Count == 0;
            foreach (var c in children)
            {
                Job.Checkpoint();
                if (c.Kind == EntryKind.Parent) continue;
                if (!AdmitName(c.Name, c.Name))
                {
                    all = false;
                    continue;
                }
                if (!c.IsContainer && Options.Filter is { } filter && !filter.IsMatch(c.Name)) continue;
                if (c.Has(EntryFlags.Link))
                {
                    SkipLink(c.Name);
                    continue;
                }
                var child = provider.GetItemRef(location, c);
                Job.Checkpoint();
                // Result providers may supply additional safety flags with the actual item reference.
                if ((child.Flags & EntryFlags.Link) != 0)
                {
                    SkipLink(c.Name);
                    continue;
                }
                Job.AddTotals(c.IsContainer ? 0 : 1, c.IsContainer ? 0 : Math.Max(0, c.Size));
                all &= UploadProviderItem(child, RemotePath.Combine(destFolder, name), c.Name);
            }
            return all;
        }
        var incoming = new FileSystemItemInfo(item.Name, false, false, item.Size, item.Modified > 0 ? new DateTime(item.Modified, DateTimeKind.Utc) : DateTime.MinValue,
            DateTime.MinValue, FileAttributes.Normal);
        return UploadFile(() =>
        {
            var opened = derived is null ? provider.OpenContent(item) : derived.OpenUnprotectedOutput(item, ContentOutputKind.RemoteUpload);
            return new ContentStream(Core.Content.ProgressiveContent.Sequential(opened) ?? throw new IOException("This item has no content to copy."));
        }, incoming,
            provider.GetDisplayPath(item.Parent).TrimEnd('/', '\\') + "/" + item.Name, destFolder, name, out _, out _);
    }

    private bool AdmitName(string name, string sourceDisplay)
    {
        if (RemotePath.ProblemWithName(name) is not { } problem) return true;
        Job.ItemFailed();
        Issue(IssueSeverity.Error, sourceDisplay, $"\"{name}\" cannot be a name on the server: {problem}", StepOutcome.Failed);
        return false;
    }

    private void SkipLink(string name)
    {
        Job.ItemSkipped();
        Issue(IssueSeverity.Info, name, "Links are not followed while copying to a server; it was skipped. Open the target explicitly to copy its contents.", StepOutcome.Skipped);
    }

    /// <param name="unchanged">Whether the source is still the file the upload started with; without it, uploads restart after a break.</param>
    /// <param name="published">The name the copy has on the server: another one after Keep both.</param>
    private bool UploadFile(Func<Stream> openSource, FileSystemItemInfo incoming, string sourceDisplay, string destFolder, string name,
        out string published, out string? approvedEfsIdentity, Func<bool>? unchanged = null, Func<FileSystemItemInfo>? refreshSource = null,
        ArchiveRetainedBinding? retained = null, string? localSourcePath = null, bool immutableSourceReview = false)
    {
        published = name;
        approvedEfsIdentity = null;
        Job.SetCurrent(sourceDisplay);
        string dst = RemotePath.Combine(destFolder, name);
        if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dst, "Not copied: a server destination folder changed or became a link after review.",
                StepOutcome.Failed, "review-stale");
            return false;
        }
        IRemoteEntry? existing = null;
        if (!Remote(dst, "read the destination folder", () => existing = Entry(destFolder, name)))
        {
            Job.ItemFailed();
            return false;
        }
        bool replace = false;
        TargetSnapshot? approvedTarget = null;
        string? approvedSha256 = null;
        if (Job.Request.ExpectedTarget is { } expected)
        {
            // An edit commit: replace exactly the version the edit started from, never someone else's newer one.
            if (existing is null || existing.IsLink || existing.IsDirectory || existing.Size != expected.Length || existing.ModifiedUtc.Ticks != expected.ModifiedTicks)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, dst, existing is null ? "Not written: the file is gone from the server."
                    : existing.IsLink ? "Not written: on the server this name is a link, and FileCat does not write through links; your edit is kept."
                    : "Not written: the file changed on the server after the edit started; your edit is kept.", StepOutcome.Failed, "conflict");
                return false;
            }
            if (Job.Request.ExpectedTargetSha256 is { } expectedSha256)
            {
                string? actualSha256 = null;
                if (!Remote(dst, "check the edited destination content", () =>
                    actualSha256 = HashRemoteTarget(dst, existing.Size)))
                {
                    Job.ItemFailed();
                    return false;
                }
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, dst,
                        "Not written: the file content changed on the server after the edit was reviewed; your edit is kept.",
                        StepOutcome.Failed, "conflict");
                    return false;
                }
            }
            replace = true;
        }
        else if (existing is not null)
        {
            switch (ResolveConflict(sourceDisplay, dst, incoming, existing, destFolder))
            {
                case DecisionAction.Replace:
                    replace = true;
                    approvedTarget = TargetSnapshot.Of(existing);
                    if (!existing.IsDirectory && !existing.IsLink)
                    {
                        if (!Remote(dst, "check the destination content before replacing", () =>
                            approvedSha256 = HashRemoteTarget(dst, existing.Size)))
                        {
                            Job.ItemFailed();
                            return false;
                        }
                    }
                    break;
                case DecisionAction.KeepBothRenameIncoming:
                    name = published = UniqueName(destFolder, name, false);
                    dst = RemotePath.Combine(destFolder, name);
                    break;
                case DecisionAction.KeepBothRenameExisting:
                    string aside = RemotePath.Combine(destFolder, UniqueName(destFolder, name, existing.IsDirectory));
                    if (!Remote(dst, "rename the existing item", () => MoveEntry(FreshEntry(destFolder, name) ?? throw new FileNotFoundException("The existing item is gone."), aside)))
                    {
                        Job.ItemFailed();
                        return false;
                    }
                    Changed(destFolder);
                    Issue(IssueSeverity.Info, dst, $"The existing item was renamed to \"{RemotePath.Name(aside)}\".", StepOutcome.Committed);
                    break;
                case DecisionAction.Skip:
                    Job.ItemSkipped();
                    Issue(IssueSeverity.Info, dst, "Skipped: an item with this name exists on the server.", StepOutcome.Skipped);
                    return false;
                default:
                    throw new OperationCanceledException();
            }
        }
        // A new file is group-committed like local copies (plan §9.3); a move (its source goes) or a replacement is flushed first.
        int step = Journal.Intent(Moving ? "upload-move" : "upload", sourceDisplay, dst, null, durable: Moving || replace);
        string? temp = null;
        long written = 0;
        bool differs = false;
        bool timeKept = true;
        ContentRevision? uploadedRevision = null;
        bool partial = false;
        IReadOnlyList<(long Offset, long Length)>? lost = null;
        string? caveat = null;
        long freshBytes = 0;
        var freshTime = TimeSpan.Zero;
        var freshClock = new Stopwatch();
        string? attemptEfsIdentity = null;
        string? attemptLocalIdentity = null;
        bool sparseInput = false;
        bool skippedEfs = false;
        bool ok;
        var publication = new PublicationState();
        try
        {
            ok = Remote(dst, "copy the file to the server", () =>
            {
                // After a break, the upload continues where the server's copy ends, once that copy is checked; else anew.
                long start = temp is not null && written > 0 && unchanged is not null && unchanged() ? ResumePoint(temp, openSource, incoming.Size) : 0;
                if (start > 0 && QuickerAnew(start, incoming.Size, freshBytes, freshTime, _roundTrip, Channel.AppendsOneRequestAtATime))
                {
                    start = 0;
                    Issue(IssueSeverity.Info, dst, "The upload was interrupted and went again from the start: over this connection that is quicker than continuing where the server's copy ends.", StepOutcome.Committed);
                }
                // A user-approved retry may intentionally copy the new local version. Check resume against the old
                // version first, then retain this attempt's version for bounds, timestamps, verification and deletion.
                if (refreshSource is not null)
                {
                    var previous = incoming;
                    incoming = refreshSource();
                    Job.AddTotals(0, Math.Max(0, incoming.Size) - Math.Max(0, previous.Size));
                }
                // Retire the source reader before server publication. A close failure still leaves only the stage.
                string? freshStage = null;
                // A new copy's time and size question go with its upload (SFTP: through the open handle, I42).
                RemoteStat? stated = null;
                bool statedWithUpload = false;
                using (var input = openSource())
                {
                    attemptEfsIdentity = null;
                    var localInput = OperatingSystem.IsWindows() ? input as FileStream : null;
                    FileAttributes attributes = localInput is null ? 0 : ReadUploadAttributes(localInput);
                    attemptLocalIdentity = localInput is null ? null : Fs.GetOpenedFileIdentity(localInput.SafeFileHandle);
                    sparseInput = attributes.HasFlag(FileAttributes.SparseFile) || retained?.Reviewed.HasSparseMainStream == true;
                    if (localInput is not null && attributes.HasFlag(FileAttributes.Encrypted))
                    {
                        var sourceIdentity = attemptLocalIdentity ?? Fs.GetOpenedFileIdentity(localInput.SafeFileHandle)
                            ?? throw new RefusedOperationException("FileCat could not identify the EFS-protected file opened for upload.");
                        attemptLocalIdentity = sourceIdentity;
                        string destinationDisplay = Sftp.GetDisplayPath(ConnectionLocation.WithPath(dst));
                        freshStage = TempName(destFolder);
                        string freshDisplay = Sftp.GetDisplayPath(ConnectionLocation.WithPath(freshStage));
                        string stageScope = start == 0 ? $"\nTemporary server file: {freshDisplay}"
                            : $"\nTemporary server file to resume: {Sftp.GetDisplayPath(ConnectionLocation.WithPath(temp!))}\nTemporary server file if restarted: {freshDisplay}";
                        string allocation = sparseInput && incoming.Size > 0
                            ? "\nThe upload sends the full logical contents of the sparse file. The server copy may use more disk space." : "";
                        var answer = Job.Ask(new ConfirmRequest("Upload without Windows EFS?",
                            $"The server copy and its temporary file will lose Windows EFS protection.\n\nSource: {sourceDisplay}\nDestination: {destinationDisplay}{stageScope}{allocation}",
                            sourceDisplay, "efs-remote-upload", [DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob])
                        {
                            ProceedLabel = "Upload without EFS",
                            OffersApplyToAll = false,
                        });
                        if (answer.Action == DecisionAction.Skip)
                        {
                            skippedEfs = true;
                            return;
                        }
                        if (answer.Action != DecisionAction.Proceed) throw new OperationCanceledException();
                        attemptEfsIdentity = sourceIdentity;
                    }
                    void RequireApprovedProtection()
                    {
                        if (localInput is not null)
                            RequireUploadProtection(ReadUploadAttributes(localInput), attemptLocalIdentity, attemptLocalIdentity, attemptEfsIdentity);
                    }
                    // Where the server's copy is continued, it is opened first: a server that cannot continue (an FTP server
                    // refusing APPE, I47) makes the upload start again instead.
                    Stream? appendTo = null;
                    if (start > 0)
                    {
                        try { appendTo = Channel.OpenWriteAt(temp!, start); }
                        catch (NotSupportedException ex)
                        {
                            start = 0;
                            Issue(IssueSeverity.Info, dst, $"The upload was interrupted and went again from the start: {ErrorText.WithoutFinalPeriod(ex.Message)}.", StepOutcome.Committed);
                        }
                    }
                    if (start == 0)
                    {
                        DiscardTemp(destFolder, temp);
                        temp = freshStage ?? TempName(destFolder);
                    }
                    else
                    {
                        Issue(IssueSeverity.Info, dst, $"The upload was interrupted and continued at {start:N0} bytes, after the part already on the server was checked.", StepOutcome.Committed);
                    }
                    Job.AddBytes(start - written);
                    written = start;
                    using (appendTo)
                    {
                        if (start > 0) input.Seek(start, SeekOrigin.Begin);
                        // Each stretch read is counted and paced to the speed limit (from this attempt's start), and a pause or
                        // a cancel takes effect at the next read.
                        var pace = new TransferPace();
                        if (start == 0)
                        {
                            freshBytes = 0;
                            freshTime = TimeSpan.Zero;
                            freshClock.Restart();
                        }
                        var paced = new PacedRead(input, n =>
                        {
                            RequireApprovedProtection();
                            written += n;
                            // A new upload's pace, as of its last read (not counting a question that followed a break).
                            if (start == 0) (freshBytes, freshTime) = (written, freshClock.Elapsed);
                            Job.AddBytes(n);
                            Job.Throttle(written - start, pace);
                            Job.Checkpoint();
                        }, input is ContentStream ? null : incoming.Size - start, () =>
                        {
                            Job.Checkpoint();
                            RequireApprovedProtection();
                        });
                        // A new copy goes with requests in flight together (I39), and its time and the question of what the
                        // server holds go with it (I42); a continued one appends where the server's copy ends.
                        if (start == 0)
                        {
                            // The time to keep, once the source is read whole: as computed below for the continued copy.
                            try
                            {
                                stated = Channel.UploadNewStated(paced, temp!, () =>
                                    KeptTime((input as ContentStream)?.Revision, incoming) is var keep && Options.PreserveTimestamps && keep > DateTime.MinValue
                                        ? keep : null);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
                                    throw new RefusedOperationException("the reviewed server destination folder changed during uploading; the incoming copy stayed unpublished.");
                                throw;
                            }
                            statedWithUpload = true;
                        }
                        else paced.CopyTo(appendTo!, BufferSize);
                        paced.EnsureComplete();
                        RequireApprovedProtection();
                        if (input is ContentStream content)
                        {
                            uploadedRevision = content.Revision;
                            partial = content.IsPartial;
                            lost = content.MissingRanges;
                            caveat = content.Caveat;
                        }
                    }
                }
                Job.Checkpoint();
                if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
                    throw new RefusedOperationException("the reviewed server destination folder changed during uploading; the incoming copy stayed unpublished.");
                if (unchanged is not null && !unchanged())
                    throw immutableSourceReview
                        ? new RefusedOperationException("the selected local source changed during uploading; select it again.")
                        : new IOException("The source changed during uploading, so the copy was not published.");
                retained?.File.Review(retained.Reviewed,Job.Token);
                DateTime modified = KeptTime(uploadedRevision, incoming);
                bool keepTime = Options.PreserveTimestamps && modified > DateTime.MinValue;
                RemoteStat? stat = stated;
                if (!statedWithUpload)
                {
                    if (keepTime) Channel.SetModified(temp!, modified);
                    stat = Channel.Stat(temp!);
                }
                if (stat is not { } s || s.Size != written)
                    throw new IOException($"The server holds {(stat is { } x ? x.Size : 0):N0} bytes of the {written:N0} sent, so the copy was not published.");
                // Whether the time held, as the server reports it (whole seconds; two for servers on FAT). A server that
                // reports no time cannot be checked and is not blamed.
                timeKept = !keepTime || s.ModifiedUtc == DateTime.MinValue || Math.Abs((s.ModifiedUtc - modified).TotalSeconds) < 2;
                // "Read back and compare content": the server's copy, before it takes the name.
                // Recovered/uncertain bytes would compare equal to the same guesses. Preserve their warning instead.
                if ((Options.Verify == VerifyMode.ReadBack||retained is not null) && !partial &&
                    !ServerCopyMatches(openSource, temp!, written, sourceDisplay, uploadedRevision, attemptLocalIdentity, attemptEfsIdentity))
                {
                    differs = true;
                    return;
                }
                if (unchanged is not null && !unchanged())
                    throw immutableSourceReview
                        ? new RefusedOperationException("the selected local source changed during verification; select it again.")
                        : new IOException("The source changed during verification, so the copy was not published.");
                retained?.File.Review(retained.Reviewed,Job.Token);
                // Reopen and check the actual local file immediately before publication. Keep
                // its read handle until the remote name is published. Sharing writes and deletion
                // preserves ordinary competing-source handling; an exclusive EFS conversion
                // should conflict with this open, subject to separate native qualification.
                using (var publicationSource = OperatingSystem.IsWindows() && localSourcePath is not null
                    ? new FileStream(localSourcePath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete) : null)
                {
                    if (publicationSource is not null)
                        RequireLocalSourceProtection(publicationSource, attemptLocalIdentity, attemptEfsIdentity);
                    Publish(destFolder, name, temp!, replace, approvedTarget, approvedSha256, publication,retained);
                }
                temp = null;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled part way: the partial copy goes as well (release issue I33: it stayed on the server under its
            // hidden temporary name); nothing was published under the file's name.
            if (!publication.RetainStageForReview) DiscardTemp(destFolder, temp);
            Job.AddBytes(-written);
            Journal.Done(step, StepOutcome.CanceledBeforeChange);
            throw;
        }
        catch
        {
            // Unexpected provider/read/disposal failures still release our staged copy before the job records the
            // original failure. They are not converted into a successful partial upload or silently retried.
            if (!publication.RetainStageForReview) DiscardTemp(destFolder, temp);
            Job.AddBytes(-written);
            Journal.Done(step, StepOutcome.Failed);
            throw;
        }
        if (!ok || differs || skippedEfs)
        {
            if (!publication.RetainStageForReview) DiscardTemp(destFolder, temp);
            Job.AddBytes(-written);
            if (skippedEfs)
            {
                Journal.Done(step, StepOutcome.Skipped);
                Job.ItemSkipped();
                string message = written > 0
                    ? "Skipped the new upload attempt. An earlier attempt may have reached the temporary server file. No final copy was published."
                    : "Skipped the upload because it would lose Windows EFS protection.";
                Issue(IssueSeverity.Info, sourceDisplay, message, StepOutcome.Skipped);
                return false;
            }
            Journal.Done(step, StepOutcome.Failed);
            Job.ItemFailed();
            if (differs) Issue(IssueSeverity.Error, dst, "Read-back verification found different content on the server; the copy was discarded, and nothing was published under this name.", StepOutcome.Failed);
            return false;
        }
        approvedEfsIdentity = attemptEfsIdentity;
        Journal.Done(step, StepOutcome.Committed);
        Job.ItemDone();
        if (sparseInput && written > 0)
            Issue(IssueSeverity.Warning, dst, "The upload sent the full logical contents of a sparse file. The server copy may use more disk space.", StepOutcome.Committed);
        if (approvedEfsIdentity is not null)
            Issue(IssueSeverity.Warning, sourceDisplay, "Uploaded without Windows EFS protection, as approved.", StepOutcome.Committed);
        if (caveat is not null)
            Issue(IssueSeverity.Warning, sourceDisplay, caveat + (lost is { Count: > 0 } ? " " + PartialContent.Describe(lost, written) : ""), StepOutcome.Committed);
        else if (lost is { Count: > 0 })
            Issue(IssueSeverity.Warning, sourceDisplay, PartialContent.Describe(lost, written) + " Check the file before relying on it.", StepOutcome.Committed);
        if (!timeKept && _timesNotKept++ == 0) _firstTimeNotKept = dst;
        return true;
    }

    /// <summary>
    /// The modified time an upload keeps: the one its source stated when it was read (an archive member's, another
    /// server's), else the file's own.
    /// </summary>
    private static DateTime KeptTime(ContentRevision? revision, FileSystemItemInfo incoming) =>
        revision is { ModifiedTicks: > 0 } opened && opened.ModifiedTicks <= DateTime.MaxValue.Ticks
            ? new DateTime(opened.ModifiedTicks, DateTimeKind.Utc) : incoming.ModifiedUtc;

    private FileAttributes ReadUploadAttributes(FileStream source)
    {
        try { return Fs.GetOpenedFileAttributes(source.SafeFileHandle); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new RefusedOperationException("FileCat could not verify Windows EFS protection on the actual opened upload source.");
        }
    }

    private void RequireLocalSourceProtection(FileStream source, string? expectedIdentity, string? approvedEfsIdentity) =>
        RequireUploadProtection(ReadUploadAttributes(source), expectedIdentity, Fs.GetOpenedFileIdentity(source.SafeFileHandle), approvedEfsIdentity);

    internal static void RequireUploadProtection(FileAttributes attributes, string? expectedIdentity,
        string? currentIdentity, string? approvedEfsIdentity)
    {
        if (expectedIdentity is not null && currentIdentity != expectedIdentity)
            throw new RefusedOperationException("The opened upload source changed identity. The earlier remote stage was not published.");
        if (attributes.HasFlag(FileAttributes.Encrypted) && (approvedEfsIdentity is null || currentIdentity != approvedEfsIdentity))
            throw new RefusedOperationException("The opened upload source became EFS-protected without a matching approval. The earlier remote stage was not published.");
        if (approvedEfsIdentity is not null && !attributes.HasFlag(FileAttributes.Encrypted))
            throw new RefusedOperationException("The approved EFS source changed protection before publication. The earlier remote stage was not published.");
    }

    /// <summary>
    /// "Read back and compare content": the server's copy, read back through the connection, has the source's bytes
    /// (SHA-256 of both). Reading all of it also catches what a resume's check of the last 64 KiB cannot: bytes before
    /// that tail that changed on the server during a break.
    /// </summary>
    private bool ServerCopyMatches(Func<Stream> openSource, string temp, long length, string sourceDisplay, ContentRevision? uploadedRevision,
        string? expectedLocalIdentity, string? approvedEfsIdentity)
    {
        Job.SetCurrent(sourceDisplay + " (verifying)");
        Job.AddVerifyTotal(2 * length);
        long verified = 0, streamDone = 0;
        void Progress(long done)
        {
            Job.AddVerified(done - streamDone);
            verified += done - streamDone;
            streamDone = done;
        }
        try
        {
            byte[] ours, theirs;
            using (var source = openSource())
            {
                if (OperatingSystem.IsWindows() && source is FileStream local)
                    RequireLocalSourceProtection(local, expectedLocalIdentity, approvedEfsIdentity);
                if (source is ContentStream content) content.RequireRevision(uploadedRevision);
                ours = PortableFileOperations.HashStream(source, System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token, Progress, length);
                if (OperatingSystem.IsWindows() && source is FileStream afterRead)
                    RequireLocalSourceProtection(afterRead, expectedLocalIdentity, approvedEfsIdentity);
            }
            streamDone = 0;
            using (var copy = Channel.OpenRead(temp, length)) theirs = PortableFileOperations.HashStream(copy, System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token, Progress, length);
            return ours.AsSpan().SequenceEqual(theirs);
        }
        catch
        {
            // A retry reads both again: this attempt's reading does not count.
            Job.AddVerified(-verified);
            Job.AddVerifyTotal(-2 * length);
            throw;
        }
    }

    private readonly record struct TargetSnapshot(bool IsDirectory, bool IsLink, long Size, DateTime ModifiedUtc)
    {
        public static TargetSnapshot Of(IRemoteEntry entry) => new(entry.IsDirectory, entry.IsLink, entry.Size, entry.ModifiedUtc);
    }

    private string HashRemoteTarget(string path, long length)
    {
        string? previousItem = Job.CurrentItem;
        Job.SetCurrent(path + " (checking destination)");
        try
        {
            using var content = Channel.OpenRead(path, length);
            return Convert.ToHexString(PortableFileOperations.HashStream(content,
                System.Security.Cryptography.HashAlgorithmName.SHA256, Job.Token, expectedLength: length));
        }
        finally { Job.SetCurrent(previousItem); }
    }

    private void Publish(string folder, string name, string temp, bool replace, TargetSnapshot? approvedTarget,
        string? approvedSha256, PublicationState publication,ArchiveRetainedBinding? retained=null)
    {
        string dst = RemotePath.Combine(folder, name);
        if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(folder))
            throw new RefusedOperationException("the reviewed server destination folder changed or became a link; the incoming copy stayed unpublished.");
        if (!replace)
        {
            Channel.Rename(temp, dst);
            Added(folder, name);
            return;
        }
        var current = FreshEntry(folder, name);
        // Uploading can take a long time: recheck the edit's approved revision before any target mutation.
        // This fresh metadata check does not provide a server-side atomic compare-and-replace.
        if (Job.Request.ExpectedTarget is { } expected &&
            (current is null || current.IsLink || current.IsDirectory || current.Size != expected.Length || current.ModifiedUtc.Ticks != expected.ModifiedTicks))
            throw new RefusedOperationException(current is null ? "Not written: the file is gone from the server; your edit is kept."
                : "Not written: the file changed on the server while the edit was uploading; your edit is kept.");
        // A normal Replace decision also belongs to the version that was shown before a potentially long upload.
        // Remote metadata is not an atomic compare-and-swap, but rechecking it prevents overwriting an observed
        // change, disappearance or type swap. Never delete the new item merely because the old one was approved.
        if (approvedTarget is { } approved &&
            (current is null || TargetSnapshot.Of(current) != approved))
            throw new RefusedOperationException("Not written: the destination changed on the server during the upload. Review its current version before replacing it.");
        string? expectedSha256 = Job.Request.ExpectedTargetSha256 ?? approvedSha256;
        if (expectedSha256 is not null && current is { IsDirectory: false, IsLink: false } &&
            !string.Equals(HashRemoteTarget(dst, current.Size), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new RefusedOperationException("Not written: the destination content changed on the server during the upload. Review its current version before replacing it; " +
                (Job.Request.ExpectedTarget is null ? "the incoming copy was not published." : "your edit is kept."));
        Changed(folder);
        if (current is { IsLink: true })
        {
            // A link is replaced itself, never through to its target. Some SFTP
            // servers rename the target of a link instead; only a channel
            // known to rename the link may keep it as a recovery backup.
            if (!Channel.RenamesLinksThemselves)
                throw new RefusedOperationException("Not written: this server may rename a link's target. The link and incoming copy were kept; remove or rename the link explicitly after reviewing it.");
            var refreshed = FreshEntry(folder, name);
            if (refreshed is null || TargetSnapshot.Of(refreshed) != TargetSnapshot.Of(current))
                throw new RefusedOperationException("Not written: the destination link changed before replacement. Review the server before trying again.");
            PublishWithRecoveryBackup(folder, dst, temp, refreshed, null, publication);
            return;
        }
        if (current is null)
        {
            Channel.Rename(temp, dst);
            return;
        }
        retained?.File.Review(retained.Reviewed,Job.Token);
        if (Channel.TryReplace(temp, dst)) return;
        // A failed atomic replacement is another round trip. A different client may
        // have changed the target since the checks above, so do not delete the
        // formerly approved entry on the non-atomic fallback path.
        current = FreshEntry(folder, name);
        if (Job.Request.ExpectedTarget is { } fallbackExpected &&
            (current is null || current.IsLink || current.IsDirectory || current.Size != fallbackExpected.Length ||
             current.ModifiedUtc.Ticks != fallbackExpected.ModifiedTicks))
            throw new RefusedOperationException("Not written: the file changed on the server before non-atomic replacement; your edit is kept.");
        if (approvedTarget is { } fallbackApproved &&
            (current is null || TargetSnapshot.Of(current) != fallbackApproved))
            throw new RefusedOperationException("Not written: the destination changed on the server before non-atomic replacement. Review its current version before replacing it.");
        if (expectedSha256 is not null && current is { IsDirectory: false, IsLink: false } &&
            !string.Equals(HashRemoteTarget(dst, current.Size), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new RefusedOperationException("Not written: the destination content changed on the server before non-atomic replacement. Review its current version before replacing it; " +
                (Job.Request.ExpectedTarget is null ? "the incoming copy was not published." : "your edit is kept."));
        if (current is null)
            throw new RefusedOperationException("Not written: the destination disappeared before non-atomic replacement. Review the server before trying again.");
        PublishWithRecoveryBackup(folder, dst, temp, current, expectedSha256, publication,retained);
    }

    private void PublishWithRecoveryBackup(string folder, string dst, string temp, IRemoteEntry current,
        string? expectedSha256, PublicationState publication,ArchiveRetainedBinding? retained=null)
    {
        // Keep the approved old version under this journal's hidden prefix
        // until the new stage has taken the public name. Deleting it first
        // would lose both versions if the second server rename failed.
        string backup = TempName(folder);
        // Keep the observed version, not a live entry wrapper: a test server or
        // another client can change the entry while the rename is in flight.
        TargetSnapshot approvedVersion = TargetSnapshot.Of(current);
        if (FreshEntry(folder, RemotePath.Name(backup)) is not null)
            throw new RefusedOperationException("Not written: the recovery backup name already exists on the server. Review its temporary files before replacing this destination.");
        int backupStep = Journal.Intent("remote-replace-backup", dst, backup, temp);
        void RequireReview(string phase)
        {
            publication.RetainStageForReview = true;
            Journal.RequireRecovery();
            Journal.Note($"Remote replacement {phase}: inspect {dst}, backup {backup}, and incoming stage {temp} before resolving this journal.");
        }
        retained?.File.Review(retained.Reviewed,Job.Token);
        try { current.MoveTo(backup); }
        catch (Exception ex)
        {
            RequireReview("could not move the old version aside");
            if (ex is OperationCanceledException) throw;
            throw new RefusedOperationException($"Not written: the server could not move the old destination aside ({ErrorText.Describe(ex)}). " +
                $"Inspect {dst}, backup {backup}, and incoming stage {temp}; FileCat kept recovery tracking open.");
        }
        IRemoteEntry VerifySavedVersion()
        {
            var saved = FreshEntry(folder, RemotePath.Name(backup));
            if (saved is null)
                throw new RefusedOperationException("The saved destination version disappeared.");
            if (TargetSnapshot.Of(saved) != approvedVersion ||
                expectedSha256 is not null && !string.Equals(HashRemoteTarget(backup, saved.Size), expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new RefusedOperationException("The saved destination version differs from the approved version.");
            return saved;
        }
        try
        {
            // The final check and the server rename are not atomic. Verify the
            // actual item that was moved aside before exposing the incoming
            // upload, and refuse to overwrite a new public entry.
            VerifySavedVersion();
            if (FreshEntry(folder, RemotePath.Name(dst)) is not null)
                throw new RefusedOperationException("Another item appeared at the destination while the old version was moved aside.");
        }
        catch (Exception ex)
        {
            RequireReview("could not verify the saved old version before publication");
            if (ex is OperationCanceledException) throw;
            throw new RefusedOperationException($"Not written: the saved destination could not be verified ({ErrorText.Describe(ex)}). " +
                $"Inspect {dst}, backup {backup}, and incoming stage {temp}; FileCat kept recovery tracking open.");
        }
        try { retained?.File.Review(retained.Reviewed,Job.Token);Channel.Rename(temp, dst); }
        catch (Exception ex)
        {
            RequireReview("could not publish the new version");
            if (ex is OperationCanceledException) throw;
            throw new RefusedOperationException($"Not written: the server could not publish the incoming copy ({ErrorText.Describe(ex)}). " +
                $"Inspect {dst}, backup {backup}, and incoming stage {temp}; FileCat kept recovery tracking open.");
        }
        try
        {
            var saved = VerifySavedVersion();
            saved.Delete();
            Journal.Done(backupStep, StepOutcome.Committed);
        }
        catch (Exception ex)
        {
            Journal.RequireRecovery();
            Journal.Note($"Published {dst}, but backup {backup} requires review: {ErrorText.Describe(ex)}");
            Issue(IssueSeverity.Warning, backup,
                $"The new copy was published, but the old destination backup could not be safely removed. Review {backup} before closing recovery tracking: {ErrorText.Describe(ex)}",
                StepOutcome.PartiallyApplied);
        }
        if (!_notedNonAtomic)
        {
            _notedNonAtomic = true;
            Issue(IssueSeverity.Info, dst, "This server cannot replace a file in one step. FileCat kept the old version under a hidden recovery name until the new copy took its name.", StepOutcome.Committed);
        }
    }

    private const int ResumeCheckBytes = 64 * 1024;

    /// <summary>
    /// Where an interrupted upload can continue (plan §14: partial content is verified before reuse): the size the server
    /// holds of this job's temporary file, when the last 64 KiB there read the same as the source. The server may hold part
    /// of the write that failed, so the bound is the source's length; the check proves those bytes are the source's own.
    /// 0 means starting again.
    /// </summary>
    private long ResumePoint(string temp, Func<Stream> openSource, long sourceLength)
    {
        try
        {
            var asked = Stopwatch.StartNew();
            var found = Channel.Stat(temp);
            _roundTrip = asked.Elapsed;
            if (found is not { IsDirectory: false } stat || stat.Size <= 0 || stat.Size > sourceLength) return 0;
            int n = (int)Math.Min(ResumeCheckBytes, stat.Size);
            var theirs = new byte[n];
            var ours = new byte[n];
            using (var remote = Channel.OpenRead(temp, stat.Size))
            {
                remote.Position = stat.Size - n;
                remote.ReadExactly(theirs);
            }
            using (var local = openSource())
            {
                if (!local.CanSeek) return 0;
                local.Position = stat.Size - n;
                local.ReadExactly(ours);
            }
            return theirs.AsSpan().SequenceEqual(ours) ? stat.Size : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or EndOfStreamException)
        {
            return 0;
        }
    }

    /// <summary>The last stat's round trip (ResumePoint's), as a measure of the connection's latency.</summary>
    private TimeSpan _roundTrip;

    /// <summary>
    /// Whether starting an interrupted upload again is quicker than continuing it, where continuing writes one request at a
    /// time (SFTP; I39): a new upload went at <paramref name="freshBytes"/> per <paramref name="freshTime"/>, a continued
    /// one writes a request (32 KiB with SSH.NET) per round trip. Starting again sends everything once more, so it is
    /// chosen only when at least twice as quick: at 100 ms (0.3 MB/s against 5.7) unless almost all is on the server
    /// already; over a LAN, where the two are close, the upload continues.
    /// </summary>
    internal static bool QuickerAnew(long start, long size, long freshBytes, TimeSpan freshTime, TimeSpan roundTrip, bool appendsOneAtATime)
    {
        if (!appendsOneAtATime || size <= 0 || freshBytes <= 0 || freshTime < TimeSpan.FromSeconds(1) || roundTrip <= TimeSpan.Zero) return false;
        double freshRate = freshBytes / freshTime.TotalSeconds;
        double appendRate = 32 * 1024 / roundTrip.TotalSeconds;
        return 2 * (size / freshRate) < (size - start) / appendRate;
    }

    /// <summary>Removes a temporary file this job wrote (best effort; a leftover is named in the job's issues).</summary>
    private void DiscardTemp(string folder, string? temp)
    {
        if (temp is null) return;
        try
        {
            if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(folder, cleanup: true))
            {
                Journal.RequireRecovery();
                Issue(IssueSeverity.Warning, temp,
                    "A partial copy may remain under the reviewed server folder. That folder changed or could not be checked, so FileCat did not delete by its old path.",
                    StepOutcome.PartiallyApplied, "review-stale");
                return;
            }
            // Listed without the job's cancellation: a cancelled job still removes what it wrote (release issue I33).
            string name = RemotePath.Name(temp);
            Channel.ListAll(folder, CancellationToken.None).FirstOrDefault(e => e.Name == name && !e.IsDirectory)?.Delete();
            Changed(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Issue(IssueSeverity.Warning, temp, "A partial copy is left on the server under this temporary name; delete it when the server is reachable.", StepOutcome.Failed);
        }
    }

    private DecisionAction ResolveConflict(string src, string dst, FileSystemItemInfo incoming, IRemoteEntry existing, string folder)
    {
        var existingInfo = Info(existing);
        bool typeMismatch = existingInfo.IsDirectory;
        // Remote times have one-second precision (SFTP version 3).
        bool newer = incoming.ModifiedUtc - existing.ModifiedUtc > TimeSpan.FromSeconds(2);
        if (!typeMismatch)
        {
            switch (Options.Conflicts)
            {
                case ConflictPolicy.Skip: return DecisionAction.Skip;
                case ConflictPolicy.Replace: return DecisionAction.Replace;
                case ConflictPolicy.ReplaceIfNewer: return newer ? DecisionAction.Replace : DecisionAction.Skip;
                case ConflictPolicy.KeepBothRenameIncoming: return DecisionAction.KeepBothRenameIncoming;
                case ConflictPolicy.KeepBothRenameExisting: return DecisionAction.KeepBothRenameExisting;
            }
        }
        var d = Job.Ask(new ConflictRequest(typeMismatch ? "A folder on the server has this name" : "An item with this name exists on the server",
            RemotePath.Name(dst), incoming, existingInfo, src, dst, CanReplace: !typeMismatch, SameItem: false, TypeMismatch: typeMismatch, IncomingIsNewer: newer,
            SuggestedIncomingName: UniqueName(folder, RemotePath.Name(dst), false), SuggestedExistingName: UniqueName(folder, RemotePath.Name(dst), existing.IsDirectory)));
        return d.Action == DecisionAction.ReplaceIfNewer ? newer ? DecisionAction.Replace : DecisionAction.Skip : d.Action;
    }

    private sealed class ListSink(List<EntryData> into) : IEnumerationSink
    {
        public List<string> Issues { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) => into.AddRange(entries.ToArray());
        public void ReportIssue(string message) => Issues.Add(message);
    }
}

/// <summary>
/// A source as an upload reads it: after each stretch, <paramref name="read"/> counts it, paces the job and lets a pause
/// or a cancel take effect, so an upload that reads at its own pace (SSH.NET's) stays under the job's control.
/// </summary>
internal sealed class PacedRead(Stream inner, Action<int> read, long? expectedLength = null, Action? checkpoint = null) : Stream
{
    private long _done;
    private bool _ended;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        checkpoint?.Invoke();
        _ = buffer.AsSpan(offset, count);
        if (count == 0 || _ended) return 0;
        if (expectedLength < 0) throw new IOException("The upload source has an invalid length.");
        int want = expectedLength is { } limit && limit - _done < count ? (int)(limit - _done) + 1 : count;
        int n = inner.Read(buffer, offset, want);
        if (n < 0 || n > want || n > long.MaxValue - _done || expectedLength is { } maximum && n > maximum - _done)
            throw new IOException("The upload source exceeded its length or returned an invalid read count.");
        if (n == 0)
        {
            if (expectedLength is { } exact && _done != exact) throw new IOException("The upload source ended before its length.");
            _ended = true;
        }
        _done += n;
        if (n > 0) read(n);
        return n;
    }

    public void EnsureComplete()
    {
        if (!_ended && Read(new byte[1], 0, 1) != 0)
            throw new IOException("The server did not consume the complete upload source.");
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A sequential stream over provider content (an archive member, a file on another server).</summary>
internal sealed class ContentStream(IContentSource source) : Stream
{
    private long _position;
    private long _initialLength;
    private long? _expectedLength;
    private ContentRevision? _revision, _requiredRevision;
    private bool _started, _ended;
    private readonly bool _progressive = source is Core.Content.ProgressiveContent;

    public ContentRevision? Revision => _revision;
    public bool IsPartial => source is IPartialContent;
    public IReadOnlyList<(long Offset, long Length)>? MissingRanges => (source as IPartialContent)?.MissingRanges.ToArray();
    public string? Caveat => (source as IPartialContent)?.Caveat;
    public void RequireRevision(ContentRevision? revision) => _requiredRevision = revision;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => source.Length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Span<byte> into = buffer.AsSpan(offset, count);
        if (count == 0 || _ended) return 0;
        // Initialize while the owning upload's using block is active, so a failed revision query still disposes it.
        if (!_started)
        {
            _revision = source.GetRevision();
            _initialLength = source.Length;
            if (_revision is { Length: < -1 } || _initialLength < -1)
                throw new IOException("The upload provider has an invalid length.");
            if (_requiredRevision is { } required && _revision != required)
                throw new IOException("The upload provider changed before verification.");
            // Actual progressive archive members enforce their own deliberate declaration slack and damage limits.
            _expectedLength = _progressive ? null : _revision is { Length: >= 0 } stated ? stated.Length : _initialLength >= 0 ? _initialLength : null;
            _started = true;
        }
        CheckLength();
        int want = _expectedLength is { } limit && limit - _position < count ? (int)(limit - _position) + 1 : count;
        int n = source.Read(_position, into[..want]);
        CheckLength();
        if (n < 0 || n > want || n > long.MaxValue - _position || _expectedLength is { } maximum && n > maximum - _position)
            throw new IOException("The upload provider exceeded its length or returned an invalid read count.");
        _position += n;
        if (n == 0)
        {
            if (_expectedLength is { } exact && _position != exact || !_progressive && source.Length is >= 0 and var final && final != _position)
                throw new IOException("The upload provider ended at a different length than it states.");
            // Some providers query a server here: two queries per accepted complete read, rather than per buffer.
            if (source.GetRevision() != _revision) throw new IOException("The upload provider revision changed while reading.");
            _ended = true;
        }
        return n;
    }

    private void CheckLength()
    {
        if (_progressive) return;
        long current = source.Length;
        if (current < -1 || _initialLength >= 0 && current != _initialLength || current >= 0 && _expectedLength is { } expected && current != expected)
            throw new IOException("The upload provider length changed or contradicts its revision.");
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) source.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Moves within one server by renaming: nothing is copied (so there is no copy to read back), and a folder moves with
/// everything in it.
/// </summary>
internal sealed class SftpMoveExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp)
    : SftpExecutorBase(job, fs, journal, sftp), IHonorsReadBackVerification
{
    protected override Location ConnectionLocation => Job.Request.Destination!;

    protected override void Run()
    {
        var sources = Job.Request.Sources;
        string destFolder = Sftp.Resolve(Job.Request.Destination!, Channel);
        if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
        {
            for (int i = 0; i < sources.Count; i++) { Job.ItemFailed(); Job.RootFailed(i); }
            Issue(IssueSeverity.Error, destFolder,
                "Not moved: the reviewed server destination is missing, linked, or no longer an ordinary folder. Refresh and review F6 again.",
                StepOutcome.Failed, "review-stale");
            return;
        }
        Job.AddTotals(sources.Count, 0);
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var item = sources[i];
            if (Job.Request.RequireRemoteDestinationDirectory && !ReviewedDestinationCurrent(destFolder))
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Error, destFolder,
                    "Not moved: the reviewed server destination folder changed or became a link.", StepOutcome.Failed, "review-stale");
                continue;
            }
            string folder = Sftp.Resolve(item.Parent, Channel);
            string name = sources.Count == 1 && !string.IsNullOrEmpty(Job.Request.NewName) ? Job.Request.NewName! : item.Name;
            string dst = RemotePath.Combine(destFolder, name);
            Job.SetCurrent(RemotePath.Combine(folder, item.Name));
            if (folder == destFolder && name == item.Name)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, dst, "The item is already here.", StepOutcome.Skipped);
                Job.RootFailed(i);
                continue;
            }
            if (item.IsContainer && RemotePath.IsSameOrUnder(dst, RemotePath.Combine(folder, item.Name)))
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, item.Name, "A folder cannot be moved into itself.", StepOutcome.Failed);
                Job.RootFailed(i);
                continue;
            }
            int step = Journal.Intent("remote-move", RemotePath.Combine(folder, item.Name), dst);
            bool ok = Remote(dst, "move the item", () =>
            {
                if (FreshEntry(destFolder, name) is not null)
                    throw Job.Request.RequireRemoteDestinationDirectory
                        ? new RefusedOperationException($"\"{name}\" exists in the reviewed destination folder; nothing was moved. Rename one of them first.")
                        : new IOException($"\"{name}\" exists in the destination folder; nothing was moved. Rename one of them first.");
                var entry = FreshEntry(folder, item.Name) ?? throw new FileNotFoundException($"\"{item.Name}\" no longer exists on the server.");
                if (!MatchesSelectedRoot(item, entry))
                    throw new RefusedOperationException("the selected server item changed since review; refresh its folder and review F6 again.");
                MoveEntry(entry, dst);
                Changed(folder);
                Changed(destFolder);
            });
            Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
            if (ok)
            {
                Job.ItemDone();
                Job.RootCompleted(i);
            }
            else
            {
                Job.ItemFailed();
                Job.RootFailed(i);
            }
        }
    }
}

/// <summary>
/// Deletes on a server (no Recycle Bin, so always permanent and confirmed by the UI). Links are removed themselves;
/// folders are emptied bottom-up through fresh listings.
/// </summary>
internal sealed class SftpDeleteExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp) : SftpExecutorBase(job, fs, journal, sftp)
{
    protected override Location ConnectionLocation => Job.Request.Sources[0].Parent;

    protected override void Run()
    {
        var sources = Job.Request.Sources;
        Job.AddTotals(sources.Count, 0);
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var item = sources[i];
            string folder = Sftp.Resolve(item.Parent, Channel);
            string path = RemotePath.Combine(folder, item.Name);
            int step = Journal.Intent("remote-delete", path);
            IRemoteEntry? entry = null;
            if (!Remote(path, "read the folder", () => entry = FreshEntry(folder, item.Name)))
            {
                Journal.Done(step, StepOutcome.Failed);
                Job.ItemFailed();
                Job.RootFailed(i);
                continue;
            }
            if (entry is null)
            {
                Journal.Done(step, StepOutcome.Committed);
                Issue(IssueSeverity.Info, path, "It was already gone.", StepOutcome.Committed);
                Job.ItemDone();
                Job.RootCompleted(i);
                continue;
            }
            if (!MatchesSelectedRoot(item, entry))
            {
                Journal.Done(step, StepOutcome.Failed);
                Issue(IssueSeverity.Error, path,
                    "The server item changed since it was selected. Refresh its folder and review the current item before deleting it.",
                    StepOutcome.Failed);
                Job.ItemFailed();
                Job.RootFailed(i);
                continue;
            }
            bool ok = DeleteTree(entry, count: true);
            Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.PartiallyApplied);
            if (ok) Job.RootCompleted(i);
            else Job.RootFailed(i);
        }
        Job.TotalsFinal = true;
    }
}

/// <summary>
/// A move from a server to disk copies the bytes and reports that the server originals were kept. SFTP and FTP expose
/// only pathname deletion here; neither can condition it on the exact object and bytes that FileCat downloaded.
/// </summary>
internal sealed class SftpDownloadMoveExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp, ProviderRegistry providers)
    : SftpExecutorBase(job, fs, journal, sftp), IHonorsTransferFilter, IHonorsReadBackVerification
{
    protected override Location ConnectionLocation => Job.Request.Sources[0].Parent;

    protected override void Run()
    {
        new StreamTransferExecutor(Job, Fs, Journal, providers).Execute();
        foreach (int i in Job.CompletedRootIndices.ToList())
        {
            Job.Checkpoint();
            var item = Job.Request.Sources[i];
            string folder = Sftp.Resolve(item.Parent, Channel);
            string path = RemotePath.Combine(folder, item.Name);
            Issue(IssueSeverity.Warning, path,
                "Copied to disk; the server original was kept because this server cannot bind deletion to the exact downloaded object. It exists in both places.",
                StepOutcome.PartiallyApplied);
        }
    }
}

internal sealed class SftpRenameExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp) : SftpExecutorBase(job, fs, journal, sftp)
{
    protected override Location ConnectionLocation => Job.Request.Sources[0].Parent;

    protected override void Run()
    {
        var item = Job.Request.Sources[0];
        string newName = Job.Request.NewName!;
        string folder = Sftp.Resolve(item.Parent, Channel);
        string path = RemotePath.Combine(folder, item.Name), target = RemotePath.Combine(folder, newName);
        Job.AddTotals(1, 0);
        Job.SetCurrent(path);
        if (RemotePath.ProblemWithName(newName) is { } problem)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, path, $"\"{newName}\" cannot be a name on the server: {problem}", StepOutcome.Failed);
            return;
        }
        int step = Journal.Intent("remote-rename", path, target);
        bool ok = Remote(path, "rename the item", () =>
        {
            if (FreshEntry(folder, newName) is not null) throw new IOException($"An item named \"{newName}\" exists; nothing was renamed.");
            var fresh = FreshEntry(folder, item.Name) ?? throw new FileNotFoundException($"\"{item.Name}\" no longer exists on the server.");
            if (!MatchesSelectedRoot(item, fresh))
                throw new IOException("The server item changed since it was selected. Refresh its folder and review the current item before renaming it.");
            MoveEntry(fresh, target);
        });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (ok)
        {
            Job.ItemDone();
            Job.RootCompleted(0);
        }
        else
        {
            Job.ItemFailed();
            Job.RootFailed(0);
        }
    }
}

internal sealed class SftpCreateDirectoryExecutor(Job job, IFileSystemOperations fs, JobJournal journal, SftpProvider sftp) : SftpExecutorBase(job, fs, journal, sftp)
{
    protected override Location ConnectionLocation => Job.Request.Destination!;

    protected override void Run()
    {
        string folder = Sftp.Resolve(Job.Request.Destination!, Channel);
        string name = Job.Request.NewName!;
        string path = RemotePath.Combine(folder, name);
        Job.AddTotals(1, 0);
        Job.SetCurrent(path);
        if (RemotePath.ProblemWithName(name) is { } problem)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, path, $"\"{name}\" cannot be a name on the server: {problem}", StepOutcome.Failed);
            return;
        }
        int step = Journal.Intent("remote-mkdir", path);
        bool ok = Remote(path, "create the folder", () =>
        {
            if (FreshEntry(folder, name) is not null)
                throw new IOException($"An item named \"{name}\" exists; no folder was created.");
            Channel.CreateDirectory(path);
        });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (ok) Job.ItemDone();
        else Job.ItemFailed();
    }
}
