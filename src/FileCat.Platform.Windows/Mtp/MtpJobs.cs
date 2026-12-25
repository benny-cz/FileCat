using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using System.Security.Cryptography;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Mtp;

/// <summary>
/// Job executors for phones and cameras (P8): uploads from disk (a file or a folder tree), permanent deletes, renames,
/// and new folders. Downloads need nothing here: the general transfer executor reads device content like any other
/// provider's. Every changed folder's remembered object IDs are forgotten, so later steps look items up afresh.
/// </summary>
public static class MtpJobs
{
    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;
        JobExecutors.RegisterModule((job, fs, providers, journal) =>
        {
            if (!providers.TryGet(Schemes.Mtp, out var p) || p is not MtpProvider mtp) return null;
            var r = job.Request;
            bool toDevice = r.Destination?.Scheme == Schemes.Mtp;
            bool fromDevice = r.Sources.Count > 0 && r.Sources.All(s => s.Parent.Scheme == Schemes.Mtp);
            return r.Kind switch
            {
                JobKind.Copy or JobKind.Move when toDevice && r.Sources.All(s => s.Parent.IsFileSystem) => new MtpUploadExecutor(job, fs, journal, mtp),
                JobKind.Delete or JobKind.Recycle when fromDevice => new MtpDeleteExecutor(job, fs, journal, mtp),
                JobKind.Rename when fromDevice && r.Sources.Count == 1 && r.NewName is not null => new MtpRenameExecutor(job, fs, journal, mtp),
                JobKind.CreateDirectory when toDevice && r.NewName is not null => new MtpCreateDirectoryExecutor(job, fs, journal, mtp),
                _ => null,
            };
        });
    }
}

internal abstract class MtpExecutorBase(Job job, IFileSystemOperations fs, JobJournal journal, MtpProvider mtp) : ExecutorBase(job, fs, journal)
{
    protected readonly MtpProvider Mtp = mtp;

    /// <summary>A reviewed device item and its named parent must still be the same objects before a mutation.</summary>
    protected bool ReviewedItemCurrent(ItemRef item, string parentId, LocationCapabilities needed, bool refresh)
    {
        if (item.ProviderSourceIdentity is null) return false;
        try
        {
            if (refresh
                ? !Mtp.MatchesDestinationIdentity(item.Parent, parentId, needed, Job.Token) ||
                  !Mtp.MatchesSelectedSources([item], Job.Token)
                : !Mtp.MatchesBoundDestinationIdentity(item.Parent, parentId, needed))
                return false;
            return StringComparer.Ordinal.Equals(Mtp.Resolve(item.Parent), parentId) &&
                Mtp.Find(item.Parent, item.Name) is { } current &&
                StringComparer.Ordinal.Equals(current.Id, item.ProviderSourceIdentity) &&
                current.IsFolder == (item.Kind == EntryKind.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        { return false; }
    }

    protected static string Display(Location folder, string name) => folder.Path.Length == 0 ? name : folder.Path + "/" + name;

    /// <summary>Why a wanted name is taken by <paramref name="existing"/>: exactly, or in another letter case.</summary>
    protected static LocalizedText Taken(string existing, string wanted) => existing == wanted
        ? MtpMsg.NameTakenReasonText(wanted)
        : MtpMsg.NameTakenInOtherCaseReasonText(existing);

    /// <summary>Why a name cannot be used on a device, or null (MTP names are one path part).</summary>
    protected static LocalizedText? BadName(string name) =>
        name.Length == 0 ? MtpMsg.NameEmptyText : name.Contains('/') || name.Contains('\\') ? MtpMsg.NameHasSlashText : null;
}

internal sealed class MtpUploadExecutor(Job job, IFileSystemOperations fs, JobJournal journal, MtpProvider mtp) : MtpExecutorBase(job, fs, journal, mtp), IHonorsTransferFilter
{
    private const int BufferSize = 1024 * 1024;
    private bool Moving => Job.Request.Kind == JobKind.Move;

    /// <summary>A reviewed terminal upload accepts only the same ordinary local file at the chosen path.</summary>
    internal static bool ReviewedSourceCurrent(string path, SourcePathReview? review, IFileSystemOperations files,
        Action? check = null)
    {
        if (review?.Identity is null || review.Info.IsDirectory || review.Info.IsLink ||
            (review.Info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        try { return review.Matches(path, files, check); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    /// <summary>
    /// What each destination folder holds, listed once per job and kept current as this job adds and removes items.
    /// Listing a folder costs about a quarter millisecond per item on a phone, so looking each name up by listing again
    /// made copying many files quadratic (1,000 small files took over four minutes).
    /// </summary>
    private readonly Dictionary<string, List<PortableObject>> _folders = new(StringComparer.Ordinal);

    private List<PortableObject> Contents(Location folder)
    {
        if (!_folders.TryGetValue(folder.Path, out var items))
            _folders[folder.Path] = items = [.. Mtp.Session(folder.Session!).Children(Mtp.Resolve(folder), Job.Token)];
        return items;
    }

    /// <summary><see cref="MtpProvider.FindSameName"/> against the job's index: letter case does not tell names apart.</summary>
    private PortableObject? SameName(Location folder, string name)
    {
        var matches = Contents(folder).Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count <= 1) return matches.FirstOrDefault();
        var exact = matches.Where(m => m.Name == name).ToList();
        return exact.Count == 1 ? exact[0]
            : throw Fault.New<IOException>(MtpMsg.SeveralItemsInOtherCaseText(name));
    }

    private void Added(Location folder, PortableObject item)
    {
        var items = Contents(folder);
        items.RemoveAll(i => i.Id == item.Id);
        items.Add(item);
    }

    private void Removed(Location folder, string id)
    {
        if (_folders.TryGetValue(folder.Path, out var items)) items.RemoveAll(i => i.Id == id);
    }

    public override void Execute()
    {
        var dest = Job.Request.Destination!;
        var sources = Job.Request.Sources;
        string? boundTarget = Job.Request.ExpectedProviderDestinationIdentity;
        if (boundTarget is not null && sources.Any(source => source.Kind == EntryKind.Directory))
        {
            ExecuteReviewedTrees(dest, sources, boundTarget);
            return;
        }
        if (boundTarget is not null &&
            (Job.Request.ExpectedSources is not { } approved || approved.Count != sources.Count ||
             sources.Any(source => source.Kind != EntryKind.File) ||
             Job.Request.ExpectedSourceTrees is { Count: > 0 } ||
             Job.Request.Options.Conflicts != ConflictPolicy.Skip ||
             !Mtp.MatchesDestinationIdentity(dest, boundTarget, LocationCapabilities.TransferTarget, Job.Token)))
        {
            Job.AddTotals(sources.Count, 0);
            Job.TotalsFinal = true;
            for (int i = 0; i < sources.Count; i++)
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, sources[i].FileSystemPath ?? sources[i].Name,
                    MtpMsg.NotCopiedReviewChangedText,
                    StepOutcome.CanceledBeforeChange);
            }
            return;
        }
        foreach (var s in sources)
        {
            var info = Fs.TryGetInfo(s.FileSystemPath!);
            if (info is null) continue;
            if (!info.IsDirectory) Job.AddTotals(1, info.Size);
            else
                foreach (var f in Directory.EnumerateFiles(info.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    Job.AddTotals(1, new FileInfo(f).Length);
        }
        Job.TotalsFinal = true;
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var s = sources[i];
            SourcePathReview? reviewedSource = null;
            if (Job.Request.ExpectedSources is { } expected &&
                (!expected.TryGetValue(s, out reviewedSource) ||
                 !ReviewedSourceCurrent(s.FileSystemPath!, reviewedSource, Fs, Job.Checkpoint)))
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, s.FileSystemPath ?? s.Name,
                    MtpMsg.NotCopiedLocalFileChangedText,
                    StepOutcome.CanceledBeforeChange);
                continue;
            }
            if (boundTarget is not null &&
                !Mtp.MatchesBoundDestinationIdentity(dest, boundTarget, LocationCapabilities.TransferTarget))
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, s.FileSystemPath ?? s.Name,
                    MtpMsg.NotCopiedDestinationChangedText,
                    StepOutcome.CanceledBeforeChange);
                continue;
            }
            string name = sources.Count == 1 && !string.IsNullOrEmpty(Job.Request.NewName) ? Job.Request.NewName! : s.Name;
            bool ok = Upload(s.FileSystemPath!, dest, name, reviewedSource);
            if (ok) Job.RootCompleted(i);
            else Job.RootFailed(i);
        }
        Job.SetCurrent(null);
    }

    /// <summary>The terminal's bounded folder review is the only bound recursive MTP upload route.</summary>
    private void ExecuteReviewedTrees(Location destination, IReadOnlyList<ItemRef> sources, string destinationId)
    {
        var versions = Job.Request.ExpectedSources;
        var trees = Job.Request.ExpectedSourceTrees;
        const LocationCapabilities needed = LocationCapabilities.TransferTarget | LocationCapabilities.CreateDirectory;
        if (Job.Request.Kind != JobKind.Copy || Job.Request.Options.Conflicts != ConflictPolicy.Skip ||
            versions is null || versions.Count != sources.Count || trees is null ||
            trees.Count != sources.Count(source => source.Kind == EntryKind.Directory) ||
            sources.Any(source => source.Kind is not (EntryKind.File or EntryKind.Directory) ||
                source.FileSystemPath is null || !versions.ContainsKey(source) ||
                source.Kind == EntryKind.Directory && !trees.ContainsKey(source)) ||
            !Mtp.MatchesDestinationIdentity(destination, destinationId, needed, Job.Token))
        {
            RefuseReviewedRoots(sources, MtpMsg.NotCopiedReviewedTreeChangedText);
            return;
        }
        foreach (var source in sources)
        {
            if (source.Kind == EntryKind.File) Job.AddTotals(1, Math.Max(0, versions[source].Info.Size));
            else foreach (var item in trees[source].Tree.Items.Where(item => !item.Version.Info.IsDirectory))
                Job.AddTotals(1, item.Content?.Length ?? 0);
        }
        Job.TotalsFinal = true;
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var source = sources[i];
            string path = source.FileSystemPath!;
            bool current = source.Kind == EntryKind.File
                ? ReviewedSourceCurrent(path, versions[source], Fs, Job.Checkpoint)
                : ReviewedTreeCurrent(path, versions[source], trees[source], Fs, Job.Checkpoint);
            if (!current || !Mtp.MatchesDestinationIdentity(destination, destinationId, needed, Job.Token))
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, path,
                    MtpMsg.NotCopiedLocalTreeChangedText,
                    StepOutcome.CanceledBeforeChange);
                continue;
            }
            bool complete = source.Kind == EntryKind.File
                ? Upload(path, destination, source.Name, versions[source])
                : UploadReviewedDirectory(trees[source].Tree, path, destination, destinationId, source.Name);
            if (complete) Job.RootCompleted(i);
            else Job.RootFailed(i);
        }
        Job.SetCurrent(null);
    }

    private void RefuseReviewedRoots(IReadOnlyList<ItemRef> sources, LocalizedText message)
    {
        Job.AddTotals(sources.Count, 0);
        Job.TotalsFinal = true;
        for (int i = 0; i < sources.Count; i++)
        {
            Job.ItemFailed();
            Job.RootFailed(i);
            Issue(IssueSeverity.Warning, sources[i].FileSystemPath ?? sources[i].Name, message,
                StepOutcome.CanceledBeforeChange);
        }
    }

    internal static bool ReviewedTreeCurrent(string path, SourcePathReview? root, ReviewedSourceTree? reviewed,
        IFileSystemOperations files, Action? check = null)
    {
        if (root?.Identity is null || !root.Info.IsDirectory || root.Info.IsLink ||
            (root.Info.Attributes & FileAttributes.ReparsePoint) != 0 || reviewed is null ||
            reviewed.Tree.Root != path || reviewed.Tree.AllowLinks || reviewed.Tree.Items.Count == 0 ||
            reviewed.Tree.Items.Any(item => item.Version.Identity is null || item.Version.Info.IsLink ||
                (item.Version.Info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                !PathUtil.IsSameOrUnder(item.Path, path) ||
                !item.Version.Info.IsDirectory && item.Content is null)) return false;
        try { return root.Matches(path, files, check) && reviewed.Tree.Matches(files, reviewed.Provider, check); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    private static PortableObject? SameNameBound(WpdSession session, string parentId, string name,
        CancellationToken token)
    {
        var matches = session.Children(parentId, token)
            .Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length <= 1) return matches.FirstOrDefault();
        var exact = matches.Where(item => item.Name == name).ToArray();
        return exact.Length == 1 ? exact[0] : throw Fault.New<IOException>(
            MtpMsg.SeveralItemsMatchNameText(name));
    }

    private bool UploadReviewedDirectory(FileTreeReview tree, string source, Location parent, string parentId, string name)
    {
        Job.Checkpoint();
        string target = Display(parent, name);
        const LocationCapabilities needed = LocationCapabilities.TransferTarget | LocationCapabilities.CreateDirectory;
        var directory = tree.Items.FirstOrDefault(item => PathUtil.SafetyComparer.Equals(item.Path, source));
        if (directory is null || !directory.Version.Info.IsDirectory ||
            !ReviewedDirectoryMembersCurrent(tree, source, directory.Version) ||
            !Mtp.MatchesBoundDestinationIdentity(parent, parentId, needed))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, target,
                MtpMsg.NotCopiedFolderChangedBeforeUploadText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        if (BadName(name) is { } bad)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCopiedText, bad), StepOutcome.Failed);
            return false;
        }
        var session = Mtp.Session(parent.Session!);
        PortableObject? existing = null;
        if (!TryIo(target, MtpMsg.CouldNotReadDeviceFolderText, () => existing = SameNameBound(session, parentId, name, Job.Token)))
            return false;
        if (existing is { IsFolder: false })
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, MtpMsg.FileHasFolderNameTreeNotCopiedText,
                StepOutcome.Failed, "conflict-type");
            return false;
        }
        string childId;
        if (existing is { } folder)
            childId = folder.Id;
        else
        {
            string? createdId = null;
            int step = Journal.Intent("device-upload-mkdir", source, target);
            bool created;
            try { created = TryIo(target, MtpMsg.CouldNotCreateReviewedFolderText, () =>
            {
                if (!ReviewedDirectoryMembersCurrent(tree, source, directory.Version) ||
                    !Mtp.MatchesBoundDestinationIdentity(parent, parentId, needed) ||
                    SameNameBound(session, parentId, name, Job.Token) is not null)
                    throw Fault.New<IOException>(MtpMsg.ReviewedFolderOrNameChangedText);
                try
                {
                    createdId = session.CreateFolder(parentId, name);
                    if (string.IsNullOrEmpty(createdId) || session.Get(createdId) is not { } made ||
                        made.ParentId != parentId || made.Name != name || !made.IsFolder)
                        throw Fault.New<IOException>(MtpMsg.NewFolderNotConfirmedText);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Mtp.Changed(parent);
                    Journal.RequireRecovery();
                    throw Fault.New<InvalidOperationException>(
                        MtpMsg.NewFolderMayRemainText, ex);
                }
            }); }
            catch (OperationCanceledException)
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                throw;
            }
            Journal.Done(step, created ? StepOutcome.Committed : StepOutcome.Failed);
            Mtp.Changed(parent);
            if (!created)
            {
                Job.ItemFailed();
                return false;
            }
            childId = createdId!;
        }
        var child = parent.WithPath(Display(parent, existing?.Name ?? name));
        if (!Mtp.MatchesBoundDestinationIdentity(child, childId, needed))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, target, MtpMsg.FolderChangedBeforeContentsText,
                StepOutcome.PartiallyApplied);
            return false;
        }
        bool all = true;
        var children = tree.Items.Where(item => PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(item.Path), source))
            .OrderBy(item => item.Path, StringComparer.Ordinal).ToArray();
        foreach (var item in children)
        {
            Job.Checkpoint();
            string childName = Path.GetFileName(item.Path);
            all &= item.Version.Info.IsDirectory
                ? UploadReviewedDirectory(tree, item.Path, child, childId, childName)
                : UploadReviewedFile(item, child, childId, childName);
        }
        if (!ReviewedDirectoryMembersCurrent(tree, source, directory.Version) ||
            !Mtp.MatchesBoundDestinationIdentity(child, childId, needed))
        {
            Issue(IssueSeverity.Warning, target,
                MtpMsg.FolderChangedDuringUploadText,
                StepOutcome.PartiallyApplied);
            return false;
        }
        return all;
    }

    private bool ReviewedDirectoryMembersCurrent(FileTreeReview tree, string path, SourcePathReview version)
    {
        try
        {
            if (!version.Matches(path, Fs, Job.Checkpoint)) return false;
            var expected = tree.Items.Where(item => PathUtil.SafetyComparer.Equals(Path.GetDirectoryName(item.Path), path))
                .Select(item => item.Path).ToHashSet(PathUtil.SafetyComparer);
            var current = Directory.EnumerateFileSystemEntries(path).ToHashSet(PathUtil.SafetyComparer);
            Job.Checkpoint();
            return expected.SetEquals(current) && version.Matches(path, Fs, Job.Checkpoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    private bool UploadReviewedFile(FileTreeReview.Item item, Location parent, string parentId, string name)
    {
        string target = Display(parent, name);
        var bad = BadName(name);
        if (item.Content is not { } approved || bad is not null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCopiedText, bad ?? MtpMsg.NoReviewedBytesReasonText), StepOutcome.Failed);
            return false;
        }
        byte[] bytes;
        byte[] digest;
        try
        {
            if (approved.Length > JournalRecovery.StagedReviewByteLimit || approved.Length > int.MaxValue)
                throw Fault.New<IOException>(MtpMsg.ReviewedFileTooLargeText);
            using var input = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.SequentialScan);
            if (item.Version.Identity != Fs.GetOpenedFileIdentity(input.SafeFileHandle) ||
                input.Length != approved.Length || !item.Version.Matches(item.Path, Fs, Job.Checkpoint))
                throw Fault.New<IOException>(MtpMsg.LocalFileChangedAfterReviewText);
            bytes = new byte[(int)approved.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                Job.Checkpoint();
                int n = input.Read(bytes, offset, Math.Min(BufferSize, bytes.Length - offset));
                if (n == 0) throw Fault.New<IOException>(MtpMsg.ReviewedFileEndedEarlyText);
                offset += n;
            }
            digest = SHA256.HashData(bytes);
            if (input.ReadByte() != -1 || Convert.ToHexString(digest) != approved.Sha256 ||
                !item.Version.Matches(item.Path, Fs, Job.Checkpoint))
                throw Fault.New<IOException>(MtpMsg.LocalFileBytesChangedText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, item.Path, Fmt.LabelValue(MtpMsg.NotCopiedText, ErrorText.ForPeople(ex)), StepOutcome.CanceledBeforeChange);
            return false;
        }
        const LocationCapabilities needed = LocationCapabilities.TransferTarget | LocationCapabilities.CreateDirectory;
        if (!Mtp.MatchesBoundDestinationIdentity(parent, parentId, needed))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, target, MtpMsg.ReviewedFolderChangedBeforeFileText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        var session = Mtp.Session(parent.Session!);
        PortableObject? existing = null;
        if (!TryIo(target, MtpMsg.CouldNotReadDeviceFolderText, () => existing = SameNameBound(session, parentId, name, Job.Token)))
            return false;
        if (existing is not null)
        {
            if (existing.IsFolder)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, target, MtpMsg.FolderHasFileNameText,
                    StepOutcome.Failed, "conflict-type");
            }
            else
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, target, MtpMsg.SkippedNameExistsText, StepOutcome.Skipped);
            }
            return false;
        }
        Job.SetCurrent(target);
        int step = Journal.Intent("device-upload", item.Path, target);
        string? createdId = null;
        long sent = 0;
        bool attemptedCreate = false;
        bool cleanedAfterCancel = false;
        bool ok;
        try { ok = TryIo(target, MtpMsg.CouldNotCopyReviewedFileText, () =>
        {
            Job.AddBytes(-sent);
            sent = 0;
            attemptedCreate = false;
            createdId = null;
            cleanedAfterCancel = false;
            if (!Mtp.MatchesBoundDestinationIdentity(parent, parentId, needed) ||
                SameNameBound(session, parentId, name, Job.Token) is not null)
                throw Fault.New<IOException>(MtpMsg.FolderOrNameChangedBeforeUploadText);
            Stream? output = null;
            try
            {
                var previousIds = session.Children(parentId, Job.Token).Select(obj => obj.Id)
                    .ToHashSet(StringComparer.Ordinal);
                attemptedCreate = true;
                output = session.CreateFile(parentId, name, bytes.Length);
                using (output)
                    for (int offset = 0; offset < bytes.Length;)
                    {
                        Job.Checkpoint();
                        int count = Math.Min(BufferSize, bytes.Length - offset);
                        output.Write(bytes, offset, count);
                        offset += count;
                        sent += count;
                        Job.AddBytes(count);
                    }
                createdId = MtpUploadEvidence.Identify((output as ICreatedObject)?.CreatedObjectId,
                    name, sent, () => session.Children(parentId, Job.Token)
                        .Where(obj => !previousIds.Contains(obj.Id)).ToArray());
                var stored = MtpUploadEvidence.Verify(createdId, name, sent, digest,
                    session.Get, session.OpenRead, Job.Checkpoint);
                if (stored.ParentId != parentId)
                    throw Fault.New<IOException>(MtpMsg.CreatedFileOutsideFolderText);
                Mtp.Changed(parent);
            }
            catch (Exception ex)
            {
                if (!attemptedCreate) throw;
                createdId ??= (output as ICreatedObject)?.CreatedObjectId;
                cleanedAfterCancel = CleanupReviewedCreatedFile(session, parent, parentId, name, createdId);
                if (!cleanedAfterCancel)
                {
                    Journal.RequireRecovery();
                    throw Fault.New<InvalidOperationException>(
                        MtpMsg.UnverifiedFileMayRemainText, ex);
                }
                throw;
            }
        }); }
        catch (OperationCanceledException)
        {
            if (!attemptedCreate || cleanedAfterCancel) Journal.Done(step, StepOutcome.CanceledBeforeChange);
            else Journal.RequireRecovery();
            throw;
        }
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (!ok) { Job.ItemFailed(); return false; }
        Job.ItemDone();
        return true;
    }

    /// <summary>Only this upload's exact object ID can be removed after an incomplete WPD write.</summary>
    private bool CleanupReviewedCreatedFile(WpdSession session, Location parent, string parentId, string name,
        string? createdId)
    {
        if (string.IsNullOrEmpty(createdId)) return false;
        try
        {
            var current = session.Get(createdId);
            if (current is null)
                return SameNameBound(session, parentId, name, CancellationToken.None) is null;
            if (current.IsFolder || current.ParentId != parentId || current.Name != name) return false;
            session.Delete(createdId, recursive: false);
            Mtp.Changed(parent);
            return session.Get(createdId) is null &&
                SameNameBound(session, parentId, name, CancellationToken.None) is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool Upload(string source, Location folder, string name, SourcePathReview? reviewedSource = null)
    {
        string target = Display(folder, name);
        if (BadName(name) is { } bad)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCopiedText, bad), StepOutcome.Failed);
            return false;
        }
        // Nothing is sent to a device whose driver lists no way to add files: it would refuse every one.
        if (Mtp.Refusal(folder, LocationCapabilities.TransferTarget) is { } refused)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCopiedText, refused), StepOutcome.Failed);
            return false;
        }
        var info = Fs.TryGetInfo(source);
        if (info is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, source, MtpMsg.SourceGoneText, StepOutcome.Failed);
            return false;
        }
        if (info.IsLink)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, source, MtpMsg.LinksNotCopiedText, StepOutcome.Skipped);
            return false;
        }
        PortableObject? existing = null;
        if (!TryIo(target, MtpMsg.CouldNotReadDeviceFolderText, () => existing = SameName(folder, name))) return false;
        if (info.IsDirectory)
        {
            if (existing is { IsFolder: false })
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, target, MtpMsg.FileHasFolderNameNothingCopiedText, StepOutcome.Failed, "conflict-type");
                return false;
            }
            if (existing is null)
            {
                string? created = null;
                if (!TryIo(target, MtpMsg.CouldNotCreateFolderText, () => created = Mtp.Session(folder.Session!).CreateFolder(Mtp.Resolve(folder), name))) return false;
                Added(folder, new PortableObject(created!, name, true, false, -1, DateTime.UtcNow, true, false));
                _folders[Display(folder, name)] = []; // a new folder starts empty
            }
            Mtp.Changed(folder);
            // A folder whose name differs only in letter case is the same folder there: merge into it, under its own name.
            var child = folder.WithPath(Display(folder, existing?.Name ?? name));
            bool all = true;
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                Job.Checkpoint();
                // "Only files matching": the others stay here, and so does their folder when moving.
                if (File.Exists(entry) && Job.Request.Options.Filter is { } filter && !filter.IsMatch(Path.GetFileName(entry)))
                {
                    all &= !Moving;
                    continue;
                }
                all &= Upload(entry, child, Path.GetFileName(entry));
            }
            if (all && Moving) TryIo(source, MtpMsg.CouldNotRemoveMovedFolderText, () => Directory.Delete(source, recursive: false));
            return all;
        }
        PortableObject? replacing = null;
        if (existing is not null)
        {
            switch (Conflict(source, target, info, existing))
            {
                case DecisionAction.Replace:
                    if (existing.IsFolder)
                    {
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, target, MtpMsg.FolderHasThisNameText, StepOutcome.Failed, "conflict-type");
                        return false;
                    }
                    replacing = existing;
                    break;
                case DecisionAction.KeepBothRenameIncoming:
                    name = UniqueName(folder, name);
                    target = Display(folder, name);
                    break;
                case DecisionAction.Skip:
                    Job.ItemSkipped();
                    Issue(IssueSeverity.Info, target, MtpMsg.SkippedNameExistsText, StepOutcome.Skipped);
                    return false;
                default:
                    throw new OperationCanceledException();
            }
        }
        if ((reviewedSource is not null && !ReviewedSourceCurrent(source, reviewedSource, Fs, Job.Checkpoint)) ||
            (Job.Request.ExpectedProviderDestinationIdentity is { } destinationId &&
             !Mtp.MatchesBoundDestinationIdentity(Job.Request.Destination!, destinationId, LocationCapabilities.TransferTarget)))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, target, MtpMsg.NotCopiedChangedBeforeUploadText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        Job.SetCurrent(target);
        int step = Journal.Intent(Moving ? "device-upload-move" : "device-upload", source, target);
        bool ok = replacing is null ? Send(source, folder, name, target, reviewedSource) :
            Replace(source, folder, name, target, replacing, reviewedSource);
        if (ok && Moving)
            ok = TryIo(target, MtpMsg.CouldNotVerifyDeviceFileText, () =>
            {
                var session = Mtp.Session(folder.Session!);
                MtpUploadEvidence.Verify(_createdId, name, _sentSize, _sentHash!, session.Get, session.OpenRead, Job.Checkpoint);
            });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (!ok)
        {
            Job.ItemFailed();
            return false;
        }
        if (Moving && !MtpMoveSafety.RetireJournaled(Journal, source, held => TryIo(source, MtpMsg.CouldNotRemoveMovedFileText, () =>
                MtpMoveSafety.RetireVerifiedSource(source, held, _sentHash ?? throw Fault.New<IOException>(MtpMsg.UploadedSourceHasNoDigestText),
                    _sourceIdentity, Fs.GetVolumeInfo(source).IdentitySurvivesRename))))
        {
            Issue(IssueSeverity.Warning, source, MtpMsg.CopiedOriginalNotRemovedText, StepOutcome.PartiallyApplied);
        }
        Job.ItemDone();
        return true;
    }

    private long _sent;
    private byte[]? _sentHash;
    private long _sentSize;
    private string? _createdId;
    private FileIdentity? _sourceIdentity;

    private static FileIdentity? IdentityOf(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        try { return ProtectedHexFile.Identity(handle); }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// Writes the file under <paramref name="name"/> and checks that the device holds all of it. A cancel or a failure part
    /// way leaves nothing: the device reverts the unfinished file, and whatever it kept anyway is removed.
    /// </summary>
    private bool Send(string source, Location folder, string name, string target, SourcePathReview? reviewedSource = null)
    {
        bool ok = TryIo(target, MtpMsg.CouldNotCopyFileText, () =>
        {
            Job.AddBytes(-_sent);
            _sent = 0;
            _sentHash = null;
            _sentSize = 0;
            _createdId = null;
            _sourceIdentity = null;
            Stream? output = null;
            try
            {
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
                if (reviewedSource is not null && (reviewedSource.Identity != Fs.GetOpenedFileIdentity(input.SafeFileHandle) ||
                    reviewedSource.Info.Size != input.Length || !reviewedSource.Matches(source, Fs, Job.Checkpoint)))
                    throw Fault.New<IOException>(MtpMsg.LocalFileChangedNothingSentText);
                if (Job.Request.ExpectedProviderDestinationIdentity is { } destinationId &&
                    !Mtp.MatchesBoundDestinationIdentity(Job.Request.Destination!, destinationId, LocationCapabilities.TransferTarget))
                    throw Fault.New<IOException>(MtpMsg.DeviceFolderChangedNothingSentText);
                // FAT32 has no 128-bit file ID: the identity is then unknown, and FAT's would not survive the hold rename
                // anyway (review finding R-M2), so the bytes alone decide there.
                if (Moving) _sourceIdentity = IdentityOf(input.SafeFileHandle);
                var session = Mtp.Session(folder.Session!);
                output = session.CreateFile(Mtp.Resolve(folder), name, input.Length);
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (output)
                {
                    var buffer = new byte[BufferSize];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        Job.Checkpoint();
                        output.Write(buffer, 0, n);
                        digest.AppendData(buffer, 0, n);
                        _sent += n;
                        Job.AddBytes(n);
                    }
                }
                byte[] expected = digest.GetHashAndReset();
                Mtp.Changed(folder);
                // A device that does not say which object it created has it found by its name, free when the upload began,
                // and its size; the full readback still has to match. With no single such file, the local source is
                // retained and the transfer reported unverified.
                _createdId = MtpUploadEvidence.Identify((output as ICreatedObject)?.CreatedObjectId, name, _sent,
                    () => session.Children(Mtp.Resolve(folder), Job.Token));
                var stored = MtpUploadEvidence.Verify(_createdId, name, _sent, expected, session.Get, session.OpenRead, Job.Checkpoint);
                _sentHash = expected;
                _sentSize = _sent;
                Added(folder, stored);
            }
            catch
            {
                _createdId ??= (output as ICreatedObject)?.CreatedObjectId;
                RemoveUnfinished(folder, _createdId);
                throw;
            }
        });
        _sent = 0;
        return ok;
    }

    /// <summary>After a cancel or failure, remove only the object ID returned for this attempt.</summary>
    private void RemoveUnfinished(Location folder, string? createdId)
    {
        if (createdId is null) return;
        try
        {
            Mtp.Changed(folder);
            var session = Mtp.Session(folder.Session!);
            MtpUploadEvidence.CleanupCreated(createdId, session.Get, id =>
            {
                session.Delete(id, recursive: false);
                Removed(folder, id);
            });
            Mtp.Changed(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Replacing keeps the old file until the new one is complete on the device: it is written under a temporary name,
    /// then the old file is removed and the new one takes the name. A device that cannot rename gets a second copy under
    /// the real name before the temporary one goes, so the data exists on the device at every moment.
    /// </summary>
    private bool Replace(string source, Location folder, string name, string target, PortableObject old,
        SourcePathReview? reviewedSource)
    {
        // l10n: technical (the name of a temporary file)
        string temporary = "~filecat-" + Guid.NewGuid().ToString("N")[..8] + ".part";
        if (!Send(source, folder, temporary, Display(folder, temporary), reviewedSource)) return false;
        string? temporaryId = _createdId;
        if (!TryIo(target, MtpMsg.CouldNotRemoveOldCopyText, () => Mtp.Session(folder.Session!).Delete(old.Id, recursive: false)))
        {
            RemoveUnfinished(folder, temporaryId);
            return false;
        }
        Removed(folder, old.Id);
        Mtp.Changed(folder);
        bool renamed = false;
        try
        {
            var written = Contents(folder).FirstOrDefault(i => i.Name == temporary) ?? Mtp.Find(folder, temporary)
                          ?? throw Fault.New<IOException>(MtpMsg.NewCopyGoneText);
            var session = Mtp.Session(folder.Session!);
            session.Rename(written.Id, name);
            Mtp.Changed(folder);
            if (session.Get(written.Id) is { } after && after.Name == name)
            {
                Removed(folder, written.Id);
                Added(folder, after);
                renamed = true;
            }
        }
        catch (IOException) { Mtp.Changed(folder); }
        if (renamed) return true;
        // No rename on this device: write the file again under its own name, then drop the temporary copy.
        if (!Send(source, folder, name, target, reviewedSource))
        {
            Issue(IssueSeverity.Error, target, MtpMsg.RenamingNotAllowedCopyKeptText(temporary), StepOutcome.PartiallyApplied);
            return false;
        }
        RemoveUnfinished(folder, temporaryId);
        return true;
    }

    private DecisionAction Conflict(string source, string target, FileSystemItemInfo incoming, PortableObject existing)
    {
        bool newer = existing.ModifiedUtc > DateTime.MinValue && incoming.ModifiedUtc - existing.ModifiedUtc > TimeSpan.FromSeconds(2);
        switch (Job.Request.Options.Conflicts)
        {
            case ConflictPolicy.Skip: return DecisionAction.Skip;
            case ConflictPolicy.Replace: return DecisionAction.Replace;
            case ConflictPolicy.ReplaceIfNewer: return newer ? DecisionAction.Replace : DecisionAction.Skip;
            case ConflictPolicy.KeepBothRenameIncoming or ConflictPolicy.KeepBothRenameExisting: return DecisionAction.KeepBothRenameIncoming;
        }
        var existingInfo = new FileSystemItemInfo(target, existing.IsFolder, false, existing.Size, existing.ModifiedUtc, existing.ModifiedUtc, FileAttributes.Normal);
        string title = existing.Name != Path.GetFileName(target)
            ? MtpMsg.ConflictNameInOtherCase(existing.Name)
            : existing.IsFolder ? MtpMsg.ConflictFolder : MtpMsg.ConflictItem;
        var d = Job.Ask(new ConflictRequest(title,
            Path.GetFileName(target), incoming, existingInfo, source, target, CanReplace: !existing.IsFolder, SameItem: false, TypeMismatch: existing.IsFolder,
            IncomingIsNewer: newer, SuggestedIncomingName: null, SuggestedExistingName: null));
        return d.Action switch
        {
            DecisionAction.ReplaceIfNewer => newer ? DecisionAction.Replace : DecisionAction.Skip,
            DecisionAction.KeepBothRenameExisting => DecisionAction.KeepBothRenameIncoming,
            var a => a,
        };
    }

    private string UniqueName(Location folder, string name)
    {
        string stem = NameParts.GetStem(name), ext = NameParts.GetExtension(name);
        for (int i = 2; i < 10_000; i++)
        {
            string candidate = ext.Length == 0 ? $"{stem} ({i})" : $"{stem} ({i}).{ext}";
            if (SameName(folder, candidate) is null) return candidate;
        }
        throw Fault.New<IOException>(MtpMsg.NoFreeNameFoundText);
    }
}

internal sealed class MtpDeleteExecutor(Job job, IFileSystemOperations fs, JobJournal journal, MtpProvider mtp) : MtpExecutorBase(job, fs, journal, mtp)
{
    public override void Execute()
    {
        var sources = Job.Request.Sources;
        string? boundParent = Job.Request.ExpectedProviderDestinationIdentity;
        Job.AddTotals(sources.Count, 0);
        Job.TotalsFinal = true;
        if (boundParent is not null &&
            (sources.Count != 1 || sources[0].Kind != EntryKind.File || sources[0].ProviderSourceIdentity is null))
        {
            for (int i = 0; i < sources.Count; i++)
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, Display(sources[i].Parent, sources[i].Name),
                    MtpMsg.NotDeletedOneFileOnlyText, StepOutcome.CanceledBeforeChange);
            }
            return;
        }
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var item = sources[i];
            string target = Display(item.Parent, item.Name);
            if (boundParent is not null &&
                !ReviewedItemCurrent(item, boundParent, LocationCapabilities.Delete, refresh: true))
            {
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, target,
                    MtpMsg.NotDeletedAccessChangedText,
                    StepOutcome.CanceledBeforeChange);
                continue;
            }
            if (Mtp.Refusal(item.Parent, LocationCapabilities.Delete) is { } refused)
            {
                Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotDeletedText, refused), StepOutcome.Failed);
                Job.ItemFailed();
                Job.RootFailed(i);
                continue;
            }
            int step = Journal.Intent("device-delete", target);
            PortableObject? obj = null;
            bool found = TryIo(target, MtpMsg.CouldNotFindItemText, () => obj = Mtp.Find(item.Parent, item.Name));
            if (found && (boundParent is not null && obj is null ||
                obj is not null && item.ProviderSourceIdentity is { } reviewedObjectId &&
                !StringComparer.Ordinal.Equals(obj.Id, reviewedObjectId)))
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                Job.ItemFailed();
                Job.RootFailed(i);
                Issue(IssueSeverity.Warning, target,
                    MtpMsg.NotDeletedObjectChangedText, StepOutcome.CanceledBeforeChange);
                continue;
            }
            if (found && obj is null)
            {
                Journal.Done(step, StepOutcome.Committed);
                Issue(IssueSeverity.Info, target, MtpMsg.ItemAlreadyGoneText, StepOutcome.Committed);
                Job.ItemDone();
                Job.RootCompleted(i);
                continue;
            }
            bool ok = found && TryIo(target, MtpMsg.CouldNotDeleteItemText, () =>
            {
                // Retry resumes after an arbitrary wait. Delete only the selected ID, never a new occupant at the name.
                if (boundParent is not null &&
                    !ReviewedItemCurrent(item, boundParent, LocationCapabilities.Delete, refresh: false))
                    throw Fault.New<IOException>(MtpMsg.ObjectOrParentChangedNotDeletedText);
                if (item.ProviderSourceIdentity is { } selectedId &&
                    !StringComparer.Ordinal.Equals(Mtp.Find(item.Parent, item.Name)?.Id, selectedId))
                    throw Fault.New<IOException>(MtpMsg.ObjectChangedNotDeletedText);
                Mtp.Session(item.Parent.Session!).Delete(boundParent is null ? obj!.Id : item.ProviderSourceIdentity!,
                    recursive: boundParent is null && obj!.IsFolder);
            });
            Mtp.Changed(item.Parent);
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

internal sealed class MtpRenameExecutor(Job job, IFileSystemOperations fs, JobJournal journal, MtpProvider mtp) : MtpExecutorBase(job, fs, journal, mtp)
{
    public override void Execute()
    {
        var item = Job.Request.Sources[0];
        string newName = Job.Request.NewName!;
        string target = Display(item.Parent, item.Name);
        string? boundParent = Job.Request.ExpectedProviderDestinationIdentity;
        Job.AddTotals(1, 0);
        Job.TotalsFinal = true;
        if (boundParent is not null && !ReviewedItemCurrent(item, boundParent, LocationCapabilities.Rename, refresh: true))
        {
            Job.ItemFailed();
            Job.RootFailed(0);
            Issue(IssueSeverity.Warning, target,
                MtpMsg.NotRenamedAccessChangedText,
                StepOutcome.CanceledBeforeChange);
            return;
        }
        if (BadName(newName) is { } bad)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotRenamedText, bad), StepOutcome.Failed);
            return;
        }
        if (Mtp.Refusal(item.Parent, LocationCapabilities.Rename) is { } refused)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotRenamedText, refused), StepOutcome.Failed);
            return;
        }
        PortableObject? obj = null, clash = null;
        bool ok = TryIo(target, MtpMsg.CouldNotReadDeviceFolderText, () =>
        {
            obj = Mtp.Find(item.Parent, item.Name);
            clash = Mtp.FindSameName(item.Parent, newName);
        });
        // A taken name is not something a retry fixes: it fails at once, with the reason (renaming to the item's own
        // name in another letter case is fine).
        LocalizedText? refusal = !ok ? null : obj is null ? MtpMsg.ItemGoneReasonText
            : item.ProviderSourceIdentity is { } reviewedObjectId && !StringComparer.Ordinal.Equals(obj.Id, reviewedObjectId)
                ? MtpMsg.ObjectChangedReasonText
            : clash is not null && clash.Id != obj.Id ? Taken(clash.Name, newName) : null;
        if (refusal is not null)
        {
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotRenamedText, refusal), StepOutcome.Failed, "conflict");
            ok = false;
        }
        else if (ok)
        {
            int step = Journal.Intent("device-rename", target, Display(item.Parent, newName));
            ok = TryIo(target, MtpMsg.CouldNotRenameItemText, () =>
            {
                // TryIo may pause for a decision and retry. Never mutate a replacement at this name.
                if (boundParent is not null && !ReviewedItemCurrent(item, boundParent, LocationCapabilities.Rename, refresh: false))
                    throw Fault.New<IOException>(MtpMsg.ObjectOrParentChangedNotRenamedText);
                if (item.ProviderSourceIdentity is { } selectedId &&
                    !StringComparer.Ordinal.Equals(Mtp.Find(item.Parent, item.Name)?.Id, selectedId))
                    throw Fault.New<IOException>(MtpMsg.ObjectChangedNotRenamedText);
                if (boundParent is not null && Mtp.FindSameName(item.Parent, newName) is { } nowTaken &&
                    nowTaken.Id != obj!.Id)
                    throw Fault.New<IOException>(MtpMsg.NameTakenNotRenamedText);
                Mtp.Session(item.Parent.Session!).Rename(obj!.Id, newName);
            });
            Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        }
        Mtp.Changed(item.Parent);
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

internal sealed class MtpCreateDirectoryExecutor(Job job, IFileSystemOperations fs, JobJournal journal, MtpProvider mtp) : MtpExecutorBase(job, fs, journal, mtp)
{
    public override void Execute()
    {
        var folder = Job.Request.Destination!;
        string name = Job.Request.NewName!;
        string target = Display(folder, name);
        Job.AddTotals(1, 0);
        Job.TotalsFinal = true;
        if (Job.Request.ExpectedProviderDestinationIdentity is { } reviewed &&
            !Mtp.MatchesDestinationIdentity(folder, reviewed, LocationCapabilities.CreateDirectory, Job.Token))
        {
            Job.ItemFailed();
            Job.RootFailed(0);
            Issue(IssueSeverity.Warning, target,
                MtpMsg.NotCreatedAccessChangedText,
                StepOutcome.CanceledBeforeChange);
            return;
        }
        if (BadName(name) is { } bad)
        {
            Job.ItemFailed();
            Job.RootFailed(0);
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCreatedText, bad), StepOutcome.Failed);
            return;
        }
        if (Mtp.Refusal(folder, LocationCapabilities.CreateDirectory) is { } refused)
        {
            Job.ItemFailed();
            Job.RootFailed(0);
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCreatedText, refused), StepOutcome.Failed);
            return;
        }
        PortableObject? clash = null;
        bool ok = TryIo(target, MtpMsg.CouldNotReadDeviceFolderText, () => clash = Mtp.FindSameName(folder, name));
        if (ok && clash is not null)
        {
            Issue(IssueSeverity.Error, target, Fmt.LabelValue(MtpMsg.NotCreatedText, Taken(clash.Name, name)), StepOutcome.Failed, "conflict");
            ok = false;
        }
        else if (ok)
        {
            // The folder may change while a queued job waits. Check immediately before the first write too.
            if (Job.Request.ExpectedProviderDestinationIdentity is { } expected &&
                !Mtp.MatchesDestinationIdentity(folder, expected, LocationCapabilities.CreateDirectory, Job.Token))
            {
                Issue(IssueSeverity.Warning, target,
                    MtpMsg.NotCreatedDestinationChangedText, StepOutcome.CanceledBeforeChange);
                ok = false;
            }
            else
            {
                int step = Journal.Intent("device-mkdir", target);
                ok = TryIo(target, MtpMsg.CouldNotCreateFolderText, () =>
                {
                    // TryIo may pause for a decision and retry, so bind every attempt to the same reviewed folder.
                    if (Job.Request.ExpectedProviderDestinationIdentity is { } bound &&
                        !Mtp.MatchesDestinationIdentity(folder, bound, LocationCapabilities.CreateDirectory, Job.Token))
                        throw Fault.New<IOException>(MtpMsg.DestinationChangedNoFolderText);
                    Mtp.Session(folder.Session!).CreateFolder(
                        Job.Request.ExpectedProviderDestinationIdentity ?? Mtp.Resolve(folder), name);
                });
                Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
            }
        }
        Mtp.Changed(folder);
        if (ok) { Job.ItemDone(); Job.RootCompleted(0); }
        else { Job.ItemFailed(); Job.RootFailed(0); }
    }
}
