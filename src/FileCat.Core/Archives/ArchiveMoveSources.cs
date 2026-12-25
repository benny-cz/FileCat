using System.Security.Cryptography;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

/// <summary>
/// Source accounting for the existing local ZIP route. A move never removes a skipped input, or starts removal
/// until the published archive matches the verified stage. Uses native reviewed deletion when supplied by the adapter;
/// the portable route has the same guarded pathname semantics as ordinary cross-volume local moves, not an atomic
/// filesystem snapshot. Empty directories are removed individually, never recursively.
/// </summary>
internal sealed class ArchiveMoveSources
{
    internal sealed class Input(string path, string? identity, FileSystemItemInfo info, string? mark)
    {
        internal readonly string Path = path;
        internal readonly string? Identity = identity, Mark = mark;
        internal readonly FileSystemItemInfo Info = info;
        internal uint? UnixMode;
        internal byte[]? Hash;
        internal bool Written, Skipped, Removed, ExplicitDirectory;
    }
    private readonly Job job;
    private readonly IFileSystemOperations fs;
    private readonly JobJournal journal;
    private readonly string archive;
    private readonly string? archiveIdentity;
    private readonly List<Input> roots = [];
    private readonly HashSet<string> directoryRoots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Input> inputs = new(StringComparer.Ordinal);
    private int originBytes, removedFiles, removedDirectories;

    internal ArchiveMoveSources(Job job, IFileSystemOperations fs, JobJournal journal, ArchivePlan plan, string archive)
    {
        this.job = job; this.fs = fs; this.journal = journal; this.archive = archive;
        archiveIdentity = fs.GetFileIdentity(archive);
        if (plan.Changes.Count == 0 || plan.Changes.Count != job.Request.Sources.Count ||
            plan.Changes.Any(c => c.Kind is not (ArchiveChangeKind.AddFile or ArchiveChangeKind.AddFolder)))
            throw Fault.New<ArgumentException>(ArchivesMsg.MoveIntoArchiveRequiresSelectedLocalText);
        string realArchive = fs.GetFinalPath(archive) ?? Path.Combine(fs.GetFinalPath(Path.GetDirectoryName(archive)!) ?? Path.GetDirectoryName(archive)!, Path.GetFileName(archive));
        for (int i = 0; i < plan.Changes.Count; i++)
        {
            var change = plan.Changes[i]; string path = Path.GetFullPath(change.SourcePath ?? throw Fault.New<ArgumentException>(ArchivesMsg.MoveSourceRequiredText));
            if (job.Request.Sources[i].FileSystemPath is not { } selected || !PathUtil.SafetyComparer.Equals(Path.GetFullPath(selected), path))
                throw Fault.New<ArgumentException>(ArchivesMsg.MoveSourcesDifferFromSelectedItemsText);
            bool directory = change.Kind == ArchiveChangeKind.AddFolder;
            var input = Capture(path, directory);
            string realSource = fs.GetFinalPath(path) ?? path;
            if (PathUtil.SafetyComparer.Equals(path, archive) || PathUtil.SafetyComparer.Equals(realSource, realArchive) ||
                directory && (PathUtil.IsSameOrUnder(archive, path) || PathUtil.IsSameOrUnder(realArchive, realSource)))
                throw Fault.New<IOException>(ArchivesMsg.ArchiveCannotMovedIntoItselfIntoText);
            roots.Add(input);
            if (directory) directoryRoots.Add(path);
        }
    }

    internal Input Capture(string path, bool directory)
    {
        path = Path.GetFullPath(path);
        if (inputs.TryGetValue(path, out var previous)) return previous;
        if (inputs.Count >= ArchiveWritePolicy.MaxMembers) throw Fault.New<IOException>(ArchivesMsg.TooManyInputsOneArchiveMoveText);
        var info = fs.TryGetInfo(path) ?? throw Fault.Attach(new FileNotFoundException(ArchivesMsg.MoveSourceNoLongerExists, path), ArchivesMsg.MoveSourceNoLongerExistsText);
        if (OperatingSystem.IsWindows()) ArchiveOuterEfs.RequireClear(info.Attributes, ArchiveOuterEfs.PackUnavailable);
        if (info.IsDirectory != directory || info.IsLink || ReparseLinks.IsLink(path) ||
            !directory && !OperatingSystem.IsWindows() && UnixFiles.Stat(path) is not { IsRegular: true })
            throw Fault.New<IOException>(ArchivesMsg.OnlyLocalRegularFilesFoldersCanText);
        string? identity = fs.GetFileIdentity(path);
        if (identity is not null && identity == archiveIdentity)
            throw Fault.New<IOException>(ArchivesMsg.ArchiveItselfLinkToItCannotText);
        string? mark = fs.ReadArchiveSourceOriginMark(path, identity, job.Token);
        if (mark is not null)
        {
            int bytes = Encoding.UTF8.GetByteCount(mark);
            if (bytes > ArchiveOriginSnapshot.MaxBytes || bytes > ArchiveWritePolicy.MaxMetadataBytes - originBytes)
                throw Fault.New<IOException>(ArchivesMsg.SourceDownloadMarksExceedSupportedArchiveText);
            originBytes += bytes;
        }
        var input = new Input(path, identity, info, mark) { UnixMode = UnixFiles.Stat(path)?.Mode }; inputs.Add(path, input); return input;
    }

    internal void RequireCurrent(Input input)
    {
        var now = fs.TryGetInfo(input.Path);
        if (OperatingSystem.IsWindows() && now is not null) ArchiveOuterEfs.RequireClear(now.Attributes, ArchiveOuterEfs.PackUnavailable);
        if (now is null || now.IsDirectory != input.Info.IsDirectory || now.IsLink || ReparseLinks.IsLink(input.Path) ||
            input.Identity is not null && !string.Equals(fs.GetFileIdentity(input.Path), input.Identity, StringComparison.Ordinal) ||
            !now.IsDirectory && (now.Size != input.Info.Size || now.ModifiedUtc != input.Info.ModifiedUtc || now.Attributes != input.Info.Attributes) ||
            input.UnixMode is { } mode && UnixFiles.Stat(input.Path)?.Mode != mode ||
            fs.ReadArchiveSourceOriginMark(input.Path, input.Identity, job.Token) != input.Mark)
            throw Fault.New<IOException>(ArchivesMsg.MoveSourceChangedText(PathValue.Local(input.Path)));
    }

    internal void Recorded(Input input, byte[] hash)
    {
        RequireCurrent(input);
        if (input.Hash is not null && !input.Hash.AsSpan().SequenceEqual(hash)) throw Fault.New<IOException>(ArchivesMsg.AliasedMoveSourceChangedBetweenReadsText);
        input.Hash = hash; input.Written = true;
    }

    internal string? RequiredOrigin(string? original)
    {
        int maximum = -1; string? strongest = null;
        var format = ArchiveOriginFormat.WindowsZoneIdentifier;
        foreach (var input in inputs.Values.Where(i => !i.Skipped && (i.Written || i.Info.IsDirectory && !i.ExplicitDirectory)))
        {
            job.Checkpoint(); RequireCurrent(input);
            if (input.Mark is not { } mark) continue;
            int zone = ArchiveWindowsOriginZone.Parse(ArchiveOriginSnapshot.Present(format, Encoding.UTF8.GetBytes(mark))).DeclaredZone!.Value;
            if (zone > maximum) { maximum = zone; strongest = mark; }
        }
        if (strongest is null) return original;
        if (original is null) return OperatingSystem.IsWindows()
            ? Encoding.UTF8.GetString(ArchiveWindowsOriginZone.ZoneOnly(maximum).Bytes) : strongest;
        var parsed = ArchiveWindowsOriginZone.Parse(ArchiveOriginSnapshot.Present(format, Encoding.UTF8.GetBytes(original)));
        return Encoding.UTF8.GetString(parsed.RaiseTo(Math.Max(maximum, parsed.DeclaredZone!.Value)).Bytes);
    }

    internal void RemoveAfterPublication(string expectedDigest, string? requiredMark)
    {
        job.AddTotals(inputs.Count, 0);
        job.RecordUndoRemainder(archive, ArchivesMsg.MoveIsNotUndoneText);
        var children = inputs.Values.Where(i => Path.GetDirectoryName(i.Path) is not null).GroupBy(i => Path.GetDirectoryName(i.Path)!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        try
        {
            job.SetSummary(ArchivesMsg.RemovingOriginalsText);
            using var held = fs.HoldRegularFile(archive);
            string? publishedIdentity = fs.GetFileIdentity(archive);
            using var published = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            UnixStat? unix = UnixFiles.Stat(published.SafeFileHandle);
            string digest = Convert.ToHexString(Hash(published));
            if (digest != expectedDigest || publishedIdentity is null || fs.GetFileIdentity(archive) != publishedIdentity ||
                unix is not null && (UnixFiles.Stat(published.SafeFileHandle) != unix || unix.Value.Identity.ToString() != publishedIdentity) ||
                fs.ReadOriginMark(archive) != requiredMark)
                throw Fault.New<IOException>(ArchivesMsg.PublishedArchiveChangedBeforeSourceRemovalText);
            var version = fs.TryGetInfo(archive) ?? throw Fault.New<IOException>(ArchivesMsg.PublishedArchiveNoLongerAvailableText);
            void CheckArchive()
            {
                job.Checkpoint(); var now = fs.TryGetInfo(archive);
                if (now is null || now.Size != version.Size || now.ModifiedUtc != version.ModifiedUtc ||
                    publishedIdentity is not null && fs.GetFileIdentity(archive) != publishedIdentity ||
                    unix is not null && UnixFiles.Stat(published.SafeFileHandle) != unix || fs.ReadOriginMark(archive) != requiredMark)
                    throw new ArchiveChanged();
            }
            foreach (var input in inputs.Values.Where(i => !i.Info.IsDirectory))
            {
                CheckArchive();
                if (!input.Written || input.Skipped) { job.ItemSkipped(); continue; }
                Remove(input, () =>
                {
                    RequireCurrent(input); RequireParents(input);
                    RequireNoUnstoredData(input);
                    if (input.Identity is null || input.Hash is null) throw Fault.New<IOException>(ArchivesMsg.SourceIdentityCouldNotConfirmedText);
                    var result = fs.DeleteReviewedFile(input.Path, input.Identity, Convert.ToHexString(input.Hash), input.Info.Size, job.Token);
                    if (result is not null)
                    {
                        if (result.Deleted) return;
                        throw Fault.New<IOException>(result.Reason ?? ArchivesMsg.ReviewedSourceNotRemovedText);
                    }
                    using var sourceLease = fs.HoldRegularFile(input.Path, ChosenRoot(input.Path));
                    using (var source = new FileStream(input.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                    {
                        var before = UnixFiles.Stat(source.SafeFileHandle);
                        if (source.Length != input.Info.Size || !Hash(source).AsSpan().SequenceEqual(input.Hash) ||
                            before is not null && UnixFiles.Stat(source.SafeFileHandle) != before)
                            throw Fault.New<IOException>(ArchivesMsg.SourceContentChangedAfterItArchivedText);
                    }
                    CheckArchive(); RequireCurrent(input); RequireParents(input); job.Checkpoint(); fs.DeleteFile(input.Path);
                });
            }
            foreach (var input in inputs.Values.Where(i => i.Info.IsDirectory).OrderByDescending(i => i.Path.Length))
            {
                CheckArchive();
                if (input.Skipped || input.ExplicitDirectory && !input.Written) { job.ItemSkipped(); continue; }
                Remove(input, () =>
                {
                    RequireCurrent(input); RequireParents(input);
                    RequireNoUnstoredData(input);
                    if (input.Identity is null) throw Fault.New<IOException>(ArchivesMsg.SourceFolderIdentityCouldNotConfirmedText);
                    if (children.TryGetValue(input.Path, out var capturedChildren) && capturedChildren.Any(c => !c.Removed))
                        throw Fault.New<IOException>(ArchivesMsg.NotEveryCapturedChildConfirmedMovedText);
                    if (Directory.EnumerateFileSystemEntries(input.Path).Any()) throw Fault.New<IOException>(ArchivesMsg.FolderStillContainsSkippedChangedNewText);
                    var result = fs.DeleteReviewedTree(input.Path, [new(input.Path, input.Identity, true, false, null, 0)], job.Checkpoint, job.Token);
                    if (result is not null)
                    { if (result.Failed != 0 || result.Done != 1) throw Fault.New<IOException>(Fmt.Clauses([.. result.Problems])); return; }
                    using var parent = fs.HoldDirectory(Path.GetDirectoryName(input.Path)!, ChosenRoot(input.Path));
                    RequireCurrent(input); job.Checkpoint(); fs.DeleteDirectory(input.Path);
                });
            }
            void Remove(Input input, Action action)
            {
                job.SetCurrent(input.Path, JobItemPhase.RemovingOriginal);
                int step = journal.Intent("archive-move-delete", input.Path, archive);
                try
                {
                    action();
                }
                catch (OperationCanceledException) { journal.Done(step, StepOutcome.CanceledBeforeChange); throw; }
                catch (ArchiveChanged) { journal.Done(step, StepOutcome.CanceledBeforeChange); throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { journal.Done(step, StepOutcome.PartiallyApplied, "Archive saved; source removal not completed. " + Fault.English(ex)); Warn(input.Path, ErrorText.ForPeople(ex)); job.ItemSkipped(); return; }
                // Namespace mutation already succeeded. A subsequent journal failure must never be described as
                // a retained source or cause another deletion attempt; stop and report the committed partial move.
                input.Removed = true;
                if (input.Info.IsDirectory) removedDirectories++; else removedFiles++;
                job.ItemDone(); journal.Done(step, StepOutcome.Committed);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { Warn(archive, ErrorText.ForPeople(ex)); }
        finally
        {
            for (int i = 0; i < roots.Count; i++)
            { if (roots[i].Removed) job.RootCompleted(i); else job.RootFailed(i); }
            int kept = inputs.Count(i => !i.Value.Removed);
            var items = Fmt.List([kept == 0 ? ArchivesMsg.MovedFilesText(removedFiles) : ArchivesMsg.OriginalFilesText(removedFiles),
                ArchivesMsg.MovedFoldersText(removedDirectories)], ListKind.And);
            job.SetSummary(kept == 0 ? ArchivesMsg.MovedToArchiveText(items)
                : job.IsCancellationRequested ? ArchivesMsg.OriginalsNotRemovedMoveCanceledText(items, kept)
                : ArchivesMsg.OriginalsNotRemovedText(items, kept));
        }
    }

    private string? ChosenRoot(string path)
    {
        string? chosen = null;
        for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
            if (directoryRoots.Contains(parent)) chosen = parent;
        return chosen;
    }
    private void RequireParents(Input input)
    {
        for (string? path = Path.GetDirectoryName(input.Path); path is not null && inputs.TryGetValue(path, out var parent); path = Path.GetDirectoryName(path))
            RequireCurrent(parent);
    }
    private void RequireNoUnstoredData(Input input)
    {
        // Ordinary ZIP entries do not encode alternate streams, resource forks or opaque extended attributes.
        // Retain such a source after adding its primary data, rather than silently destroying the extra data.
        if (OperatingSystem.IsWindows())
        {
            if (fs.GetAlternateStreams(input.Path).Any(n => !n.Equals("Zone.Identifier", StringComparison.OrdinalIgnoreCase)))
                throw Fault.New<IOException>(ArchivesMsg.SourceHasAdditionalDataStreamsThatText);
        }
        else
        {
            string origin = OperatingSystem.IsMacOS() ? UnixFileOperations.QuarantineAttribute : UnixFileOperations.OriginAttribute;
            if (new UnixHiddenData().List(input.Path).Any(a => a.Name != origin))
                throw Fault.New<IOException>(ArchivesMsg.SourceHasAdditionalExtendedDataMetadataText);
        }
    }
    private byte[] Hash(Stream stream)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[1 << 20];
        long expected = stream.Length, total = 0;
        job.AddVerifyTotal(expected);
        try
        {
            while (true)
            {
                job.Checkpoint(); int count = stream.Read(buffer); if (count == 0) break;
                total += count; job.AddVerified(count); job.AddDataProcessed(count);
                if (total > expected) throw Fault.New<IOException>(ArchivesMsg.FileGrewDuringMoveVerificationText); hash.AppendData(buffer, 0, count);
            }
            if (total != expected || stream.Length != expected) throw Fault.New<IOException>(ArchivesMsg.FileChangedLengthDuringMoveVerificationText);
            return hash.GetHashAndReset();
        }
        finally { job.AddVerifyTotal(total - expected); }
    }
    private void Warn(string path, LocalizedText reason) => job.AddIssue(new(IssueSeverity.Warning, path,
        ArchivesMsg.SourceRemovalNotCompletedText(reason), StepOutcome.PartiallyApplied));
    private sealed class ArchiveChanged : IOException
    {
        public ArchiveChanged() : this(ArchivesMsg.ArchiveChangedDuringRemovalText) { }
        private ArchiveChanged(LocalizedText text) : base(text.ToString()) => Fault.Attach(this, text);
    }
}
