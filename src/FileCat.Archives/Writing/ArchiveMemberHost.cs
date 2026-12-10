using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Archives.Writing;

/// <summary>Complete native review and exact member-scope plans for terminal archive commands.</summary>
internal sealed class ArchiveMemberHost(JobManager jobs, ZipProvider zip, ArchiveProvider archives)
{
    internal sealed record Deletion(ArchivePlan Plan, int PhysicalEntries, long LogicalBytes);

    internal sealed class Review(ArchiveTargetReview target, ArchiveMemberCommandReview members,
        ArchiveJobPassword? password) : IDisposable
    {
        internal string Path => target.Path;
        internal ArchiveWriteProfile Profile => target.Profile;
        internal ArchiveMemberCommandScope? Selected { get; set; }
        internal string? ListingRevision { get; set; }
        internal Location? ListingFolder { get; set; }
        internal void Select(string path, bool directory, int ordinal) =>
            Selected = members.Select(path, directory, ordinal);
        internal bool DirectoryExists(string path) => members.DirectoryExists(path);
        internal string? FolderProblem(string path) => members.FolderProblem(path);
        internal ArchivePlan CreateFolder(string folder, string draft, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!members.DirectoryExists(folder)) throw new IOException("The archive folder changed. Refresh it before creating a folder.");
            string name = draft.TrimEnd('/');
            if (name.Length == 0) throw new ArgumentException("Enter a folder name.", nameof(draft));
            string full = folder.Length == 0 ? name : folder + "/" + name;
            if ((ArchivePaths.Problem(full) ?? members.FolderProblem(full)) is { } problem)
                throw new IOException(problem);
            return target.ReviewMemberChanges([new(ArchiveChangeKind.CreateFolderEntry, full + "/")], ct);
        }
        internal ArchivePlan Rename(string folder, string draft, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var source = Selected ?? throw new IOException("No exact member was reviewed for rename.");
            if (draft.Length == 0 || draft.Contains('/') || draft.Contains('\\'))
                throw new IOException("Enter one new name inside this archive folder.");
            string path = folder.Length == 0 ? draft : folder + "/" + draft;
            if ((ArchivePaths.Problem(path) ?? members.RenameProblem(source, path)) is { } problem)
                throw new IOException(problem);
            return target.ReviewMemberChanges(
                [source.Change(ArchiveChangeKind.Rename, path + (source.Directory ? "/" : ""))], ct);
        }
        internal Deletion Delete(IReadOnlyList<ItemRef> roots, int count, CancellationToken ct)
        {
            if (count < 1 || count > roots.Count || count > ArchiveWritePolicy.MaxMembers)
                throw new IOException("Select at least one member within the archive command limit.");
            if (ListingRevision is null || ListingFolder is null)
                throw new IOException("This archive deletion has no captured listing revision.");
            var changes = new ArchiveChange[count];
            int physical = 0;
            long bytes = 0;
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = roots[i];
                if (item.Parent != ListingFolder || item.ArchiveRevision != ListingRevision ||
                    item.Kind is not (EntryKind.File or EntryKind.Directory) ||
                    (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable)) != 0)
                    throw new IOException("The selected member no longer belongs to this complete archive listing.");
                string path = item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "/" + item.Name;
                if (ArchivePaths.Problem(path) is { } problem) throw new IOException(problem);
                var scope = members.Select(path, item.Kind == EntryKind.Directory, item.Ordinal);
                changes[i] = scope.Change(ArchiveChangeKind.Delete);
                physical = checked(physical + scope.PhysicalEntries);
                bytes = checked(bytes + scope.LogicalBytes);
            }
            return new(target.ReviewMemberChanges(changes, ct), physical, bytes);
        }
        internal ArchivePlan Add(IReadOnlyList<ItemRef> roots, int count, string folder,
            ArchiveAddConflictPolicy conflicts, IFileSystemOperations files, bool moveSources, CancellationToken ct)
        {
            if (count < 1 || count > roots.Count || count > ArchiveWritePolicy.MaxMembers)
                throw new IOException("Select at least one local root within the archive command limit.");
            string? folderProblem = members.DestinationFolderProblem(folder);
            if (!members.DirectoryExists(folder) || folderProblem is not null)
                throw new IOException(folderProblem ?? "The destination archive folder changed. Refresh it before adding files.");
            var changes = new ArchiveChange[count];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var expected = new Dictionary<string, SourcePathReview>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = roots[i];
                if (item.Parent.IsFileSystem is false || item.Kind is not (EntryKind.File or EntryKind.Directory) ||
                    (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable)) != 0 || item.FileSystemPath is not { } path)
                    throw new IOException("Only ordinary local files and folders can be added to this archive.");
                string member = folder.Length == 0 ? item.Name : folder + "/" + item.Name;
                if (ArchivePaths.Problem(member) is { } problem) throw new IOException(problem);
                if (!seen.Add(member)) throw new IOException("Two selected roots have the same archive name. Narrow the marks.");
                if (!SourcePathReview.MatchesSelectionMetadata(item, files))
                    throw new IOException("A selected local source changed since it was listed. Refresh it and review again.");
                var observed = SourcePathReview.Capture(path, files, ct.ThrowIfCancellationRequested)
                    ?? throw new IOException("A selected local source disappeared. Refresh it and review again.");
                if (observed.Info.IsDirectory != item.IsContainer)
                    throw new IOException("A selected local source changed type. Refresh it and review again.");
                expected.Add(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)), observed);
                changes[i] = new(item.IsContainer ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile, member, path);
            }
            return target.CreatePlan(changes, moveSources: moveSources) with
            { AddConflictPolicy = conflicts, ExpectedSourceRoots = expected };
        }
        internal ArchivePlan ReplaceStandalone(IReadOnlyList<ItemRef> roots, int count,
            IFileSystemOperations files, CancellationToken ct)
        {
            if (!ArchiveStandalone.IsStandalone(target.Profile.Format))
                throw new IOException("This target is not a standalone compressed file.");
            if (count != 1 || roots.Count < count)
                throw ArchiveStandalone.OneFileOnly();
            ct.ThrowIfCancellationRequested();
            var item = roots[0];
            if (!item.Parent.IsFileSystem || item.Kind != EntryKind.File ||
                (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable)) != 0 || item.FileSystemPath is not { } path)
                throw ArchiveStandalone.OneFileOnly();
            if (!SourcePathReview.MatchesSelectionMetadata(item, files))
                throw new IOException("The selected local file changed since it was listed. Refresh it and review again.");
            var observed = SourcePathReview.Capture(path, files, ct.ThrowIfCancellationRequested)
                ?? throw new IOException("The selected local file disappeared. Refresh it and review again.");
            if (observed.Info.IsDirectory)
                throw new IOException("The selected local file changed type. Refresh it and review again.");
            string full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            var plan = target.CreatePlan([new(ArchiveChangeKind.Replace, ArchiveStandalone.MemberName, path, Ordinal: 0)]);
            return plan with { ExpectedSourceRoots = new Dictionary<string, SourcePathReview>(StringComparer.Ordinal)
                { [full] = observed } };
        }
        internal ArchiveJobPassword? TakePassword()
        {
            var value = password;
            password = null;
            return value;
        }
        public void Dispose() { password?.Dispose(); password = null; }
    }

    internal async Task<Review> ReviewAsync(Location folder, ArchiveJobPassword? password, CancellationToken ct,
        string? expectedSourceSha256 = null)
    {
        string path;
        ArchiveWriteProfile profile;
        if (folder.Scheme == Schemes.Zip)
        {
            if (!zip.UsesWorkerRoute(folder) || folder.Container is not { IsFileSystem: true } file)
                throw new IOException("This ZIP has no qualified native writer here; extract its members with F5.");
            path = file.Path;
            profile = ZipProvider.WorkerProfile;
        }
        else if (!archives.TryGetWriteTarget(folder, out path, out profile))
            throw new IOException(archives.ReadOnlyReason(folder));
        var probe = new ArchivePlan(path, null, [], Profile: profile);
        if (!jobs.CanReviewArchive(probe))
            throw new IOException(jobs.ArchiveAvailability(probe).Reason ?? "This archive writer is unavailable here.");
        if (password is not null)
            profile = new(profile.Format, profile.Version, profile.CompressionLevel, profile.DictionaryBytes,
                profile.SevenZip, profile.Rar5, new(ArchiveEncryptionMode.Data));
        ArchiveTargetReview target;
        try { target = await jobs.ReviewArchiveUpdateAsync(path, profile, password, ct,
            preserveEncryption: true, expectedSourceSha256: expectedSourceSha256).ConfigureAwait(false); }
        catch (ArchiveWriteException error) when (password is null && error.Reason == ArchiveWriteReason.UnsupportedFeature &&
            error.Message.Contains("existing password", StringComparison.Ordinal))
        { throw new ArchiveWriteException(ArchiveWriteReason.PasswordRequired, "Enter the archive's existing password.", error); }
        var members = new ArchiveMemberCommandReview(target.Assessment, ct);
        if (target.Profile.Encryption.Mode == ArchiveEncryptionMode.None) { password?.Dispose(); password = null; }
        return new(target, members, password);
    }

    internal async Task<Review> ReviewItemAsync(ItemRef item, ArchiveJobPassword? password, CancellationToken ct)
    {
        if (item.Kind is not (EntryKind.File or EntryKind.Directory) ||
            (item.Flags & (EntryFlags.Link | EntryFlags.Unavailable)) != 0 || item.Parent.Container is not { IsFileSystem: true } ||
            item.ArchiveRevision is not { } revision)
            throw new IOException(item.ArchiveMutationProblem ?? "Select an ordinary member in a fresh writable archive listing.");
        string expected = !ArchiveListingRevision.IsToken(revision) ? revision : item.Parent.Scheme == Schemes.Zip
            ? zip.ResolveListingRevision(revision, ct)
            : archives.ResolveListingRevision(revision, ct);
        var review = await ReviewAsync(item.Parent, password, ct, expected).ConfigureAwait(false);
        try
        {
            string path = item.Parent.Path.Length == 0 ? item.Name : item.Parent.Path + "/" + item.Name;
            review.Select(path, item.Kind == EntryKind.Directory, item.Ordinal);
            review.ListingRevision = revision;
            review.ListingFolder = item.Parent;
            return review;
        }
        catch { review.Dispose(); throw; }
    }

    internal Job Submit(Review review, ArchivePlan plan, string description, Action<Job>? register = null,
        QueueMode mode = QueueMode.Start) =>
        jobs.SubmitArchive(plan, review.TakePassword(), mode: mode, description: description, register: register);
}
