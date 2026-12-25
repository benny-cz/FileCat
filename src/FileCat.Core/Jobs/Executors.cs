using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Jobs;

public interface IJobExecutor
{
    void Execute();
}

/// <summary>
/// An executor that applies <see cref="TransferOptions.Filter"/> ("only files matching"). A copy or move with a filter
/// that its executor would not apply is refused before anything changes: it would copy or move more than was asked.
/// </summary>
public interface IHonorsTransferFilter;

/// <summary>
/// An executor that performs <see cref="VerifyMode.ReadBack"/> ("read back and compare content") on the copies it makes,
/// or makes none (a move within one server renames there). A copy or move with that choice whose executor does neither
/// runs as usual and says that its copies were checked by size only: the choice never passes silently (plan PI-06).
/// </summary>
public interface IHonorsReadBackVerification;

public static class JobExecutors
{
    /// <summary>
    /// Whether this admitted route can copy bytes through Job.Throttle. A local Move may instead finish by
    /// renaming on one volume; the UI describes the limit as applying to copied bytes only.
    /// </summary>
    public static bool MayThrottle(JobRequest request)
    {
        if (request.Sources.Count == 0 || request.Destination is not { } destination) return false;
        bool fromFileSystem = request.Sources.All(source => source.Parent.IsFileSystem);
        if (destination.IsFileSystem)
            return request.Kind is JobKind.Copy or JobKind.Extract ||
                request.Kind == JobKind.Move && (fromFileSystem ||
                    request.Sources.All(source => source.Parent.Scheme == Schemes.Sftp));
        if (destination.Scheme == Schemes.Sftp)
            return request.Kind == JobKind.Copy || request.Kind == JobKind.Move && fromFileSystem;
        return false;
    }

    /// <summary>Typed dispatch per operation (plan §7.1): no Cartesian product of provider methods.</summary>
    public static IJobExecutor Create(Job job, IFileSystemOperations fs, ProviderRegistry providers, JobJournal journal)
        => Create(job, fs, providers, journal, Archives.ArchiveJobBackends.Empty, null);

    internal static IJobExecutor Create(Job job, IFileSystemOperations fs, ProviderRegistry providers, JobJournal journal,
        Archives.ArchiveJobBackends archiveBackends, Archives.ArchiveJobOperation? archiveOperation,
        IStorageTransforms? storageTransforms = null, StorageReviewOwner? storageOwner = null)
    {
        var executor = CreateFor(job, fs, providers, journal, archiveBackends, archiveOperation, storageTransforms, storageOwner);
        bool transfer = job.Request.Kind is JobKind.Copy or JobKind.Move or JobKind.Extract;
        if (transfer && job.Request.Options.Filter is not null && executor is not IHonorsTransferFilter)
            return new RefusedExecutor(job, fs, journal,
                JobsMsg.OnlyFilesMatchingNotAvailableThisText);
        if (transfer && job.Request.Options.Verify == VerifyMode.ReadBack && executor is not IHonorsReadBackVerification)
            return new UnverifiedExecutor(executor, job, fs, journal);
        return executor;
    }

    private static IJobExecutor CreateFor(Job job, IFileSystemOperations fs, ProviderRegistry providers, JobJournal journal,
        Archives.ArchiveJobBackends archiveBackends, Archives.ArchiveJobOperation? archiveOperation,
        IStorageTransforms? storageTransforms, StorageReviewOwner? storageOwner)
    {
        var r = job.Request;
        if (r.Kind != JobKind.StorageTransform && r.StorageTransform is not null)
            throw Fault.New<ArgumentException>(JobsMsg.StorageApprovalDoesNotMatchThisText);
        r.EditUpload?.RequireRequest(r);
        bool fsSources = r.Sources.All(s => s.Parent.IsFileSystem);
        switch (r.Kind)
        {
            case JobKind.Permissions:
                return new PermissionExecutor(job, journal, job.PermissionOperation ??
                    throw Fault.New<InvalidOperationException>(JobsMsg.PermissionsRequireLiveReviewedBindingsText));
            case JobKind.ReviewedAnalysisCopy:
                return new ReviewedAnalysisCopyExecutor(job, journal, job.ReviewedAnalysisCopy ??
                    throw Fault.New<InvalidOperationException>(JobsMsg.ReviewedAnalysisCopyRequiresLiveApprovalText));
            case JobKind.StorageTransform:
                if (storageTransforms is null || storageOwner is null) throw Fault.New<InvalidOperationException>(JobsMsg.StorageDispatchRequiresItsLiveReviewedText);
                ReviewedStorageRoots.RequireAction(storageTransforms, r.StorageTransform?.Action ?? throw Fault.New<ArgumentException>(JobsMsg.MissingStorageActionText));
                return new StorageTransformExecutor(job, storageTransforms, storageOwner, journal.Storage);
            case JobKind.Copy or JobKind.Move when fsSources && r.Destination is { IsFileSystem: true }:
                return new TransferExecutor(job, fs, journal);
            case JobKind.Copy or JobKind.Extract when r.Destination is { IsFileSystem: true } && StreamTransferExecutor.CanHandle(r, providers):
                return new StreamTransferExecutor(job, fs, journal, providers);
            case JobKind.Delete when fsSources:
                return new DeleteExecutor(job, fs, journal);
            case JobKind.Recycle when fsSources:
                return new RecycleExecutor(job, fs, journal);
            case JobKind.CreateDirectory or JobKind.CreateFile when r.Destination is { IsFileSystem: true }:
                return new CreateExecutor(job, fs, journal);
            case JobKind.ArchiveUpdate when r.Archive is not null:
                if (r.Archive.Profile is not null)
                    return archiveBackends.Create(job, fs, journal, archiveOperation);
                // Where a ZIP route is composed, every ZIP change takes the worker profile; only an edit session made before
                // then keeps committing through the old route (release text, Downgrade).
                if (!r.Archive.LegacyEditCommit && Path.IsPathFullyQualified(r.Archive.ArchivePath) &&
                    archiveBackends.CoversNow(new Archives.ArchivePlan(r.Archive.ArchivePath, null, [], Profile: Archives.ZipProvider.WorkerProfile)))
                    return new RefusedExecutor(job, fs, journal,
                        JobsMsg.ThisZipChangedThroughFileCatsArchiveText);
                return new Archives.ZipUpdateExecutor(job, fs, journal);
            case JobKind.ArchiveTest:
                return Archives.ProviderArchiveTestExecutor.Select(job, fs, journal, providers);
            case JobKind.Attributes when fsSources:
                return new AttributesExecutor(job, fs, journal);
            case JobKind.ApplyCommand when r.Invocations is not null:
                return new Tools.ApplyCommandExecutor(job, fs, journal);
            case JobKind.VerifyChecksums when fsSources:
                return new Operations.VerifyChecksumsExecutor(job, fs, journal);
            case JobKind.VerifyBeside when fsSources:
                return new Verification.VerifyBesideExecutor(job, fs, journal);
            case JobKind.CreateLink when r.Link is not null:
                return new Operations.LinkExecutor(job, fs, journal);
            case JobKind.Rename when fsSources && r.NewNames is not null:
                return new Operations.BulkRenameExecutor(job, fs, journal);
            case JobKind.Rename when fsSources:
                return new RenameExecutor(job, fs, journal);
            case JobKind.Undo when r.UndoPlan is not null:
                return new UndoExecutor(job, fs, journal);
            default:
                foreach (var module in _modules)
                {
                    if (module(job, fs, providers, journal) is { } handled) return handled;
                }
                if (ExtraExecutors.TryGetValue(r.Kind, out var factory) && factory(job, fs, providers, journal) is { } custom) return custom;
                throw Fault.New<NotSupportedException>(Unsupported(r));
        }
    }

    private static System.Collections.Immutable.ImmutableList<Func<Job, IFileSystemOperations, ProviderRegistry, JobJournal, IJobExecutor?>> _modules = [];

    /// <summary>
    /// A module that handles some requests of any kind (a remote provider's copy, delete, rename…): it returns null
    /// for requests that are not its own. Modules are asked after the built-in cases, in registration order.
    /// </summary>
    public static void RegisterModule(Func<Job, IFileSystemOperations, ProviderRegistry, JobJournal, IJobExecutor?> factory) =>
        ImmutableInterlocked.Update(ref _modules, list => list.Contains(factory) ? list : list.Add(factory));

    /// <summary>Executors contributed by first-party modules (archives, registry, remote) as they arrive.</summary>
    /// <summary>Platform executors; concurrent because platforms register while other jobs may be starting.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<JobKind, Func<Job, IFileSystemOperations, ProviderRegistry, JobJournal, IJobExecutor?>> ExtraExecutors { get; } = new();

    private static LocalizedText Unsupported(JobRequest r) =>
        JobsMsg.NotSupportedBetweenLocationsText(r.Kind, r.Sources.FirstOrDefault()?.Parent.Scheme ?? "?", r.Destination?.Scheme ?? "?");
}

/// <summary>A request refused before anything changed: every item fails with the reason.</summary>
internal sealed class RefusedExecutor(Job job, IFileSystemOperations fs, JobJournal journal, LocalizedText reason) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        var sources = Job.Request.Sources;
        Job.AddTotals(Math.Max(1, sources.Count), 0);
        Issue(IssueSeverity.Error, sources.Count > 0 ? sources[0].Name : string.Empty, reason, StepOutcome.CanceledBeforeChange);
        for (int i = 0; i < sources.Count; i++)
        {
            Job.ItemFailed();
            Job.RootFailed(i);
        }
        if (sources.Count == 0) Job.ItemFailed();
    }
}

/// <summary>
/// A copy or move with "read back and compare content" whose executor cannot read its copies back (release V08 found the
/// choice ignored silently): it runs as usual, then says what the copies were checked by.
/// </summary>
internal sealed class UnverifiedExecutor(IJobExecutor inner, Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        inner.Execute();
        if (Job.ItemsDone > 0)
            Issue(IssueSeverity.Warning, Job.Request.Destination?.Path ?? string.Empty,
                JobsMsg.NotReadBackThisKindCopyText, StepOutcome.Committed);
    }
}

/// <summary>Shared helpers: retry/skip/cancel decisions for I/O failures and plain-language errors.</summary>
internal abstract class ExecutorBase(Job job, IFileSystemOperations fs, JobJournal journal) : IJobExecutor
{
    protected const int MaxRecursiveTreeDepth = 512;
    protected readonly Job Job = job;
    protected readonly IFileSystemOperations Fs = fs;
    protected readonly JobJournal Journal = journal;

    public abstract void Execute();

    /// <summary>
    /// Whether an item planned by a comparison changed since (<see cref="JobRequest.OnlyAsCompared"/>): a file's or link's
    /// size or modified time; for a folder, all it holds, read again (its own time tells nothing of changes deeper in, and
    /// on NTFS it is listed late and stays the same within a clock tick). Such an item stays, and the job says why.
    /// </summary>
    protected bool ChangedSinceCompared(ItemRef source, FileSystemItemInfo now, string path)
    {
        if (!Job.Request.OnlyAsCompared) return false;
        LocalizedText? why;
        if (now.IsDirectory && !now.IsLink)
        {
            var then = Job.Request.ExpectedContents?.GetValueOrDefault(source);
            var contents = then is null ? null : FolderContents.Read(path, Job.Token);
            why = then is null ? JobsMsg.NotRemovedNotAllReadText
                : contents is null ? JobsMsg.NotRemovedNotReadAgainText
                : contents != then ? JobsMsg.NotRemovedContentsChangedText(then.Describe(), contents.Describe())
                : null;
        }
        else
        {
            why = source.Modified > 0 && (now.ModifiedUtc.Ticks != source.Modified || !now.IsDirectory && source.Size >= 0 && now.Size != source.Size)
                ? JobsMsg.NotRemovedChangedText
                : null;
        }
        if (why is null && Job.Request.ResolvingNames?.GetValueOrDefault(source) is { Count: > 0 } names) why = ResolvedByWrittenName(path, names);
        if (why is not null)
        {
            Issue(IssueSeverity.Warning, path, why, StepOutcome.CanceledBeforeChange);
            return true;
        }
        if (Job.Request.ExpectedSourceTrees is { } reviewed && reviewed.TryGetValue(source, out var approved) &&
            approved.Tree.Matches(Fs, approved.Provider, Job.Checkpoint)) return false;
        Issue(IssueSeverity.Warning, path,
            JobsMsg.NotRemovedItsCompleteBytesIdentityText,
            StepOutcome.CanceledBeforeChange);
        return true;
    }

    /// <summary>
    /// The target checked again when a synchronization's removal runs (C-02): why a name the same synchronization writes
    /// beside the item resolves to it, by the exact-name lookup of the comparison, or null when none does. A name that
    /// resolves to the item means its copy did not happen, so the item is the target's only copy of it; a lookup that
    /// cannot tell keeps the item too.
    /// </summary>
    private LocalizedText? ResolvedByWrittenName(string path, IReadOnlyList<string> names)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } folder) return null;
        string leaf = Path.GetFileName(path);
        var facts = LocalFolderNameFacts.Instance;
        var location = Location.FileSystem(folder);
        try
        {
            var described = facts.Describe(location, Job.Token);
            using var lookups = facts.OpenLookups(location, Job.Token);
            var self = lookups.Lookup(leaf, Job.Token);
            foreach (var name in names)
            {
                Job.Checkpoint();
                var found = lookups.Lookup(name, Job.Token);
                if (found.Outcome == Compare.NameLookupOutcome.NotFound) continue;
                if (found.Outcome != Compare.NameLookupOutcome.Found || self.Outcome != Compare.NameLookupOutcome.Found)
                {
                    // Why, always: a lookup's error, or the item itself no longer found by its own name (C2 review).
                    var why = found.Error ?? self.Error ?? (self.Outcome == Compare.NameLookupOutcome.NotFound
                        ? JobsMsg.ItemNoLongerFoundByNameText : JobsMsg.LookupFailedText);
                    return JobsMsg.NotRemovedNameNotCheckedText(Compare.NameEquivalence.Quote(name, leaf), why);
                }
                bool same = described.FileIdsCount && found.FileId is { } id && self.FileId is { } own
                    ? string.Equals(id, own, StringComparison.Ordinal)
                    : found.IsDirectory == self.IsDirectory && found.IsLink == self.IsLink && found.Size == self.Size && found.ModifiedTicks == self.ModifiedTicks;
                if (same) return JobsMsg.NotRemovedNameResolvesText(Compare.NameEquivalence.Quote(name, leaf));
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return JobsMsg.NotRemovedNamesNotCheckedText(ErrorText.ForPeople(ex));
        }
    }

    /// <summary>
    /// The review a replacement binds to, read only where something is to be replaced (review finding F-M1 of f134ba37):
    /// Skip and Keep both read no content, and the replacement's own check through its held handle is the only read after
    /// it. A question shown to the user binds the destination it showed, reviewed as it was asked (<paramref name="atQuestion"/>),
    /// so that a file put in its place while the question waits is never replaced. An answer given without a question
    /// (the job's policy, or one given for all) is reviewed once given; the destination must still have the type, size
    /// and modified time it had when the conflict was found (<paramref name="found"/>). Null when it does not, or cannot
    /// be read; the item is then not replaced.
    /// </summary>
    protected FileTreeReview? ReviewForReplacement(string dst, FileSystemItemInfo found, QuestionReview? atQuestion)
    {
        if (atQuestion is not null) return atQuestion.Review;
        var review = CaptureForReplacement(dst);
        var now = review?.FindItem(dst)?.Version.Info;
        return now is not null && now.IsDirectory == found.IsDirectory && now.IsLink == found.IsLink && now.Size == found.Size &&
            now.ModifiedUtc == found.ModifiedUtc ? review : null;
    }

    protected FileTreeReview? CaptureForReplacement(string dst) => FileTreeReview.Capture(dst, Fs, new LocalFileSystemProvider(),
        Job.Checkpoint, itemLimit: 1, allowLinks: true, bindByIdentity: true);

    /// <summary>A destination reviewed as a question offering to replace it was shown; its review is null where it could not be read.</summary>
    protected sealed record QuestionReview(FileTreeReview? Review);

    /// <summary>
    /// The review a conflict question offering Replace binds to: taken before the question is shown, and not where the
    /// job already holds an answer given for all, which it returns without asking (F-M1 of f134ba37).
    /// </summary>
    protected QuestionReview? ReviewAtQuestion(ConflictRequest request, string dst) =>
        request.CanReplace && !Job.Remembers(request.ClassKey) ? new(CaptureForReplacement(dst)) : null;

    protected static LocalizedText ChangedSinceQuestion => JobsMsg.ChangedSinceQuestionText;

    protected BoundReplacement ReplaceReviewed(string source, string target, FileTreeReview? review, int step,
        ReviewedMoveBinding? reviewedMove = null)
    {
        var root = review?.FindItem(target);
        string? recoveryPath = Fs.PrepareReviewedReplacement(source, target);
        if (recoveryPath is not null) Journal.ReplacementRecovery(step, recoveryPath);
        // Content-reviewed, or (beyond the budget, or kept by a cloud provider) bound by identity, length and last write.
        string? identity = root?.Version.Identity;
        string sha256 = root?.Content?.Sha256 ?? string.Empty;
        long length = root?.Content?.Length ?? (root is null || root.Version.Info.IsDirectory ? -1 : root.Version.Info.Size);
        DateTime? modified = root is { Content: null } ? root.Version.Info.ModifiedUtc : null;
        return (reviewedMove is null
            ? Fs.ReplaceReviewed(source, target, identity, sha256, length, Job.Token, recoveryPath, modified)
            : Fs.ReplaceReviewedMoveIdentified(source, target, identity, sha256, length, reviewedMove, Job.Token,
                recoveryPath, modified))
            ?? new BoundReplacement(false, true,
                Reason: JobsMsg.ReplacementNotBoundText);
    }

    protected static bool IsEfsProtected(FileSystemItemInfo item) =>
        OperatingSystem.IsWindows() && item.Attributes.HasFlag(FileAttributes.Encrypted);

    /// <summary>
    /// How a bound replacement that published nothing is journaled: refused before any change, failed with the original
    /// back at its name, or partly applied with the original kept at a recovery name, which is never recorded as canceled
    /// before any change (review finding W9 of f134ba37).
    /// </summary>
    protected static StepOutcome Unpublished(BoundReplacement bound) => bound.RetainedPath is not null ? StepOutcome.PartiallyApplied
        : bound.Changed ? StepOutcome.CanceledBeforeChange : StepOutcome.Failed;

    protected void Issue(IssueSeverity severity, string path, LocalizedText message, StepOutcome outcome, [Technical] string? cause = null) =>
        Job.AddIssue(new JobIssue(severity, path, message, outcome) { Cause = cause });

    /// <summary>
    /// The previous target a complete replacement left at its recovery name: a note when it was kept by design (the job
    /// completed), a partial change when its removal failed.
    /// </summary>
    /// <summary>
    /// Reports the previous target a replacement kept, and returns where it is now. A completed guarded replacement keeps
    /// it on purpose; beside the target it would be a hidden .bak that a web root or a shared folder exposes, so it moves
    /// to the Trash or Recycle Bin, restorable, bound to its reviewed identity. Where none can take it, it stays and is named.
    /// </summary>
    protected string? ReportRetained(BoundReplacement bound, LocalizedText fallback, string target)
    {
        if (bound.RetainedPath is not { } retained) return null;
        if (!bound.KeptByDesign)
        {
            Issue(IssueSeverity.Warning, retained, bound.Reason ?? fallback, StepOutcome.PartiallyApplied);
            return retained;
        }
        if (bound.RetainedIdentity is { } identity)
        {
            IReadOnlyList<RecycleResult>? moved = null;
            // Recorded as the replaced file, so the Trash shows it under its own name (the third review's M5).
            try { moved = Fs.RecycleIdentifiedAs(retained, identity, target, CancellationToken.None) is { } one ? [one] : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            if (moved is [{ Outcome: RecycleOutcome.Recycled } recycled])
            {
                string place = recycled.RecycledId ?? retained;
                Issue(IssueSeverity.Info, place, recycled.RecycledId is { } id
                    ? JobsMsg.PreviousVersionInBinAsText(RecycleText.Kind, Path.GetFileName(id)) : JobsMsg.PreviousVersionInBinText(RecycleText.Kind),
                    StepOutcome.Committed);
                return place;
            }
        }
        Issue(IssueSeverity.Info, retained, JobsMsg.PreviousVersionKeptAsText(RecycleText.Kind, Path.GetFileName(retained)), StepOutcome.Committed);
        return retained;
    }

    protected void CheckAdministratorPaths(string? source, string target)
    {
        if (!Job.Request.AdministratorFileRetry) return;
        if (source is not null) PathUtil.RequireOrdinaryWindowsPath(source, allowMissing: false);
        PathUtil.RequireOrdinaryWindowsPath(target, allowMissing: true);
    }

    /// <summary>Runs an I/O action; transient sharing violations (antivirus) retry briefly, others ask the user.</summary>
    /// <param name="failure">What did not work, as a title: "Could not move the item".</param>
    protected bool TryIo(string path, LocalizedText failure, Action action)
    {
        int autoRetries = 0;
        while (true)
        {
            Job.Token.ThrowIfCancellationRequested();
            try
            {
                action();
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var cls = ErrorText.Classify(ex);
                // Once the user chose Skip for all sharing errors, retrying every following locked item adds
                // 250 + 500 + 750 ms per item before Ask can apply that remembered answer.
                if (cls == ErrorClass.Sharing && autoRetries < 3 && !Job.HasRememberedSkip("error-" + cls.Token()))
                {
                    autoRetries++;
                    Job.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250 * autoRetries));
                    continue;
                }
                var d = Job.Ask(new ErrorRequest(failure.ToString(), ErrorText.Describe(ex).ToString(), path, CanRetry: true, cls.Token()));
                switch (d.Action)
                {
                    case DecisionAction.Retry:
                        autoRetries = 0;
                        continue;
                    case DecisionAction.Skip:
                        Issue(IssueSeverity.Error, path, Fmt.LabelValue(failure, ErrorText.Describe(ex)), StepOutcome.Skipped, cls.Token());
                        return false;
                    default:
                        throw new OperationCanceledException();
                }
            }
        }
    }
}

public static class ErrorText
{
    public static int Win32Code(Exception ex) => ex.HResult & 0xFFFF;


    /// <summary>What kind of failure an exception is; <see cref="ErrorClass.Io"/> when nothing else fits.</summary>
    public static ErrorClass Classify(Exception ex)
    {
        if (KindOfType(ex) is { } known) return known;
        return HasErrno(ex) ? ClassifyErrno(ex.HResult) : ClassifyWindows(Win32Code(ex));
    }

    private static ErrorClass ClassifyWindows(int code)
    {
        return code switch
        {
            32 or 33 or 1224 => ErrorClass.Sharing,
            39 or 112 => ErrorClass.DiskFull,
            1295 => ErrorClass.Quota,
            5 => ErrorClass.Access,
            2 or 3 => ErrorClass.NotFound,
            206 or 111 => ErrorClass.TooLong,
            1314 => ErrorClass.Privilege,
            19 => ErrorClass.WriteProtect,
            123 or 161 => ErrorClass.BadName,
            225 or 226 => ErrorClass.Blocked,
            1260 or 4551 => ErrorClass.Policy,
            21 or 55 or 1167 => ErrorClass.Device,
            53 or 59 or 64 or 67 or 121 or 1222 or 1231 or 1232 => ErrorClass.Offline,
            483 or 1117 => ErrorClass.Hardware,
            362 or 389 or 395 or 396 or 397 => ErrorClass.Cloud,
            50 => ErrorClass.Unsupported,
            80 or 183 => ErrorClass.Exists,
            6000 => ErrorClass.Encryption,
            17 => ErrorClass.CrossDevice,
            _ => ErrorClass.Io,
        };
    }

    /// <summary>The kind of failure that an exception's type alone tells.</summary>
    private static ErrorClass? KindOfType(Exception ex) => ex switch
    {
        UnauthorizedAccessException => ErrorClass.Access,
        FileNotFoundException or DirectoryNotFoundException => ErrorClass.NotFound,
        _ => null,
    };

    /// <summary>The kind that the number of a <see cref="Win32Exception"/> tells: it keeps that number apart from its HResult, which is the same for all of them.</summary>
    private static ErrorClass? KindOfNumber(Exception ex) => ex is not Win32Exception { NativeErrorCode: > 0 and var number } ? null
        : OperatingSystem.IsWindows() ? ClassifyWindows(number) : ClassifyErrno(number);

    // Linux and macOS: .NET reports the C library's error number itself, whose numbers mean other things on Windows
    // (17 is "exists" there, not "another drive"). A Windows-style code (0x8007xxxx) is read as one everywhere.
    private static bool HasErrno(Exception ex) => !OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF0000) == 0;

    /// <summary>
    /// The number that gave an exception its kind; the name of its type where that told the kind, or where there is no number of the
    /// system: .NET's own codes (0x8013xxxx) are none.
    /// </summary>
    private static LocalizedText Code(Exception ex, ErrorClass kind)
    {
        if (KindOfType(ex) is null)
        {
            if (ex is Win32Exception { NativeErrorCode: > 0 and var number })
                return OperatingSystem.IsWindows() ? ErrorsMsg.WindowsErrorText(number) : ErrorsMsg.ErrnoText(number);
            if (HasErrno(ex) && ex.HResult != 0) return ErrorsMsg.ErrnoText(ex.HResult);
            if (Win32Code(ex) is not 0 and var code && (kind != ErrorClass.Io || (uint)ex.HResult >> 16 is 0 or 0x8007)) return ErrorsMsg.WindowsErrorText(code);
        }
        return LocalizedText.Of(MessageArg.Code(ex.GetType().Name));
    }

    /// <summary>A Linux or macOS error number (errno), in the same classes as Windows' codes.</summary>
    public static ErrorClass ClassifyErrno(int errno)
    {
        bool mac = OperatingSystem.IsMacOS();
        switch (errno)
        {
            case 1 or 13: return ErrorClass.Access; // EPERM, EACCES
            case 2: return ErrorClass.NotFound; // ENOENT
            case 5: return ErrorClass.Hardware; // EIO
            case 6 or 19: return ErrorClass.Device; // ENXIO, ENODEV
            case 16 or 26: return ErrorClass.Sharing; // EBUSY, ETXTBSY
            case 17: return ErrorClass.Exists; // EEXIST
            case 18: return ErrorClass.CrossDevice; // EXDEV
            case 28: return ErrorClass.DiskFull; // ENOSPC
            case 30: return ErrorClass.WriteProtect; // EROFS
        }
        if (mac)
            return errno switch
            {
                63 => ErrorClass.TooLong, // ENAMETOOLONG
                69 => ErrorClass.Quota, // EDQUOT
                45 or 102 => ErrorClass.Unsupported, // ENOTSUP, EOPNOTSUPP
                50 or 51 or 54 or 57 or 60 or 64 or 65 or 70 => ErrorClass.Offline, // ENETDOWN … ESTALE
                _ => ErrorClass.Io,
            };
        return errno switch
        {
            36 => ErrorClass.TooLong, // ENAMETOOLONG
            122 => ErrorClass.Quota, // EDQUOT
            95 => ErrorClass.Unsupported, // EOPNOTSUPP
            100 or 101 or 104 or 107 or 110 or 112 or 113 or 116 => ErrorClass.Offline, // ENETDOWN … ESTALE
            _ => ErrorClass.Io,
        };
    }

    /// <summary>What went wrong, with advice where FileCat has some; otherwise what the exception says to people.</summary>
    public static LocalizedText Describe(Exception ex) => Classify(ex) is not ErrorClass.Io and var error ? JobsMsg.ErrorAdviceText(error) : ForPeople(ex);

    /// <summary>
    /// What an exception says to people: the text it was made with, when FileCat made it. Any other message is that of the system,
    /// of .NET or of a library, in a language of its own: FileCat says what kind of failure it was and quotes that message.
    /// </summary>
    public static LocalizedText ForPeople(Exception exception)
    {
        while (true)
        {
            if (LocalizedText.Of(exception) is { } own) return own;
            switch (exception)
            {
                case AggregateException { InnerExceptions: [var only] }: exception = only; continue;
                case TargetInvocationException { InnerException: { } inner }: exception = inner; continue;
                // The message only points further down: .NET's TLS stream says "The read operation failed, see inner exception." when a
                // server drops the connection.
                case { InnerException: { } inner } when exception.Message.Contains("inner exception", StringComparison.OrdinalIgnoreCase): exception = inner; continue;
            }

            var kind = KindOfNumber(exception) ?? Classify(exception);
            var code = Code(exception, kind);
            return string.IsNullOrWhiteSpace(exception.Message) ? ErrorsMsg.ForeignNoDetailText(kind, code) : ErrorsMsg.ForeignText(kind, exception.Message, code);
        }
    }
}

/// <summary>
/// File-system copy and move (plan §9.2): every file is written to a unique staged name and then published,
/// so an existing destination is never truncated before its replacement is ready. Cross-volume moves delete a
/// source only after the copy is published and the source is revalidated; directories are removed only when
/// empty, never recursively.
/// </summary>
internal sealed class TransferExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal), IHonorsTransferFilter, IHonorsReadBackVerification
{
    private static readonly EnumerationOptions ChildOptions = new() { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
    private readonly HashSet<string> _stagingDirs = new(PathUtil.SafetyComparer);
    private readonly Dictionary<string, FileIdentity> _destinationChildren = new(PathUtil.SafetyComparer);
    private readonly Dictionary<string, string> _windowsDestinationChildren = new(PathUtil.SafetyComparer);
    private readonly Dictionary<string, VolumeInfo> _volumes = new(PathUtil.SafetyComparer);
    private ReviewedSourceTree? _sourceTree;
    private LinuxCopySourceTree? _copySourceDirectory;
    private int _stagedCounter;
    private readonly object _totalsLock = new();
    private long _discoveredItems, _discoveredBytes, _discoveredVerify;
    private long _admittedItems, _admittedBytes, _admittedVerify;
    private bool _discoveryComplete, _discoveryReliable = true;
    private bool _createdCopyDirectory;
    private bool _createdReviewedWindowsTreeArtifact;
    private bool Move => Job.Kind == JobKind.Move;
    private DestinationPathReview? _destinationReview;
    private ItemRef? _reviewedRoot;

    private sealed class ReviewedDirectoryLeaseScope : IDisposable
    {
        internal IReviewedCopyDirectoryLease? Lease { get; set; }
        public void Dispose() => Lease?.Dispose();
    }

    private void TransferIssue(IssueSeverity severity, string source, string target, LocalizedText message, StepOutcome outcome,
        LocalizedText effect, LocalizedText sourceDisposition, LocalizedText targetDisposition, LocalizedText certainty, [Technical] string? cause = null)
    {
        Job.AddIssue(new JobIssue(severity, source, message, outcome)
        {
            Cause = cause,
            SourcePath = source,
            TargetPath = target,
            SourceIsLocal = true,
            TargetIsLocal = true,
            RequestedAction = NamesMsg.JobKindNameText(Move ? JobKind.Move : JobKind.Copy),
            CommittedEffect = effect,
            SourceDisposition = sourceDisposition,
            TargetDisposition = targetDisposition,
            Certainty = certainty,
        });
    }

    private TransferOptions Options => Job.Request.Options;

    private enum Result { Committed, Skipped, Failed, Filtered }

    public override void Execute()
    {
        var destDir = Job.Request.Destination!.Path;
        CheckAdministratorPaths(null, destDir);
        _destinationReview = Job.Request.ExpectedDestinationPath;
        if (!DestinationStillReviewed()) return;
        // A queued recovery may outlive the UI review. Refuse the whole request before destination creation or
        // discovery when any reviewed root changed or became unavailable.
        if (Job.Request.ExpectedSources is not null || Job.Request.ExpectedSourceTrees is not null || Job.Request.RequireResultSourceMetadata)
            foreach (var source in Job.Request.Sources)
                if (!SourceStillReviewed(source)) return;
        using var discoveryCts = CancellationTokenSource.CreateLinkedTokenSource(Job.Token);
        var discovery = Task.Run(() => Discover(discoveryCts.Token), discoveryCts.Token);
        bool createdDestination = false, committedAllRoots = false;
        try
        {
            if (OperatingSystem.IsLinux() && _destinationReview is { CreatesDirectory: true } pending)
            {
                var createdIdentity = LinuxCopyArtifact.CreateDestinationDirectory(pending, Journal, Job.Checkpoint);
                createdDestination = true;
                _destinationReview = DestinationPathReview.Capture(destDir, Fs, Job.Checkpoint);
                if (_destinationReview.Identity != createdIdentity)
                    throw Fault.New<IOException>(JobsMsg.NewlyCreatedDestinationFolderChangedBeforeText);
            }
            else if (OperatingSystem.IsWindows() && _destinationReview is { CreatesDirectory: true } windowsPending)
            {
                if (Fs is not IReviewedCopyDestinationProvider windowsCopies || windowsPending.Identity is null)
                    throw Fault.New<IOException>(JobsMsg.ThisWindowsAdapterCannotCreateReviewedText);
                string current = windowsPending.ExistingAncestor;
                string identity = windowsPending.Identity;
                foreach (string segment in Path.GetRelativePath(current, destDir)
                    .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    Job.Checkpoint();
                    current = Path.Join(current, segment);
                    string createdPath = current;
                    identity = windowsCopies.CreateReviewedCopyDirectory(windowsPending, createdPath, identity,
                        created => Journal.CopyDestinationDirectoryCreated(createdPath, created),
                        Journal.RequireRecovery, Job.Token);
                    _createdCopyDirectory = true;
                }
                createdDestination = true;
                _destinationReview = DestinationPathReview.Capture(destDir, Fs, Job.Checkpoint);
                if (!string.Equals(_destinationReview.Identity, identity, StringComparison.OrdinalIgnoreCase))
                    throw Fault.New<IOException>(JobsMsg.NewlyCreatedWindowsDestinationFolderChangedText);
            }
            else if (!Directory.Exists(destDir))
            {
                if (_destinationReview is not null)
                    throw Fault.New<IOException>(JobsMsg.ReviewedDestinationFolderDisappearedBeforeText);
                if (!TryIo(destDir, JobsMsg.CouldNotCreateDestinationFolderText, () => Directory.CreateDirectory(destDir)))
                {
                    if (Job.AccessIssueCount > 0) Job.RecordTransferAccessDenied(null);
                    return;
                }
                Journal.Note("created destination " + destDir);
                if (_destinationReview is not null)
                    _destinationReview = DestinationPathReview.Capture(destDir, Fs, Job.Checkpoint);
            }
            var sources = Job.Request.Sources;
            bool everyRootCommitted = true;
            for (int i = 0; i < sources.Count; i++)
            {
                Job.Checkpoint();
                long accessIssues = Job.AccessIssueCount, completed = Job.ItemsDone, changedIssues = Job.ChangedIssueCount;
                var result = ProcessRoot(sources[i], destDir);
                if (result != Result.Committed) everyRootCommitted = false;
                if (result is Result.Committed) Job.RootCompleted(i);
                else if (result is Result.Failed or Result.Skipped)
                {
                    Job.RootFailed(i);
                    if (Job.AccessIssueCount > accessIssues && Job.ItemsDone == completed && Job.ChangedIssueCount == changedIssues)
                        Job.RecordTransferAccessDenied(i);
                }
            }
            committedAllRoots = everyRootCommitted;
        }
        finally
        {
            if ((createdDestination || _createdCopyDirectory || _createdReviewedWindowsTreeArtifact) && !committedAllRoots)
                Journal.RequireRecovery();
            discoveryCts.Cancel();
            try { discovery.Wait(); } catch (AggregateException) { }
            Job.SetCurrent(null);
        }
    }

    private bool DestinationStillReviewed()
    {
        if (_destinationReview is not { } review) return true;
        try
        {
            if (review.Matches(Fs, Job.Checkpoint)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        var message = JobsMsg.DestinationFolderChangedCouldNotCheckedText;
        Job.ItemFailed();
        Issue(IssueSeverity.Error, review.Directory, message, StepOutcome.CanceledBeforeChange);
        Journal.Note(message.ToEnglish() + " " + review.Directory);
        return false;
    }

    private void Discover(CancellationToken ct)
    {
        foreach (var root in Job.Request.Sources)
        {
            if (ct.IsCancellationRequested) return;
            var p = root.FileSystemPath!;
            var info = Fs.TryGetInfo(p);
            if (info is null) { _discoveryReliable = false; continue; }
            if (!info.IsDirectory || info.IsLink)
            {
                CountTransferItem(info.IsLink ? 0 : Math.Max(0, info.Size), VerifyWork(info.IsLink ? 0 : info.Size), discovered: true);
                continue;
            }
            var stack = new Stack<string>();
            stack.Push(p);
            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var fi in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", ChildOptions))
                    {
                        PathUtil.RefuseAmbiguousUnixName(fi.Name);
                        bool link = (fi.Attributes & FileAttributes.ReparsePoint) != 0;
                        if (fi is DirectoryInfo && !link) stack.Push(fi.FullName);
                        else if (Options.Filter is null || Options.Filter.IsMatch(fi.Name))
                        {
                            long size = fi is FileInfo f && !link ? f.Length : 0;
                            CountTransferItem(size, VerifyWork(size), discovered: true);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _discoveryReliable = false; }
            }
        }
        lock (_totalsLock)
        {
            _discoveryComplete = !ct.IsCancellationRequested;
            SetTotalsFinal();
        }
    }

    private void CountTransferItem(long bytes, long verify, bool discovered, bool countItem = true)
    {
        // Discovery is an estimate on a separate worker. It may miss a moved file or stop before the transfer
        // ends. Actual admission independently supplies a lower bound; late discovery must not count it twice.
        // Keep aggregate counters rather than retaining another path entry for every file in a large tree.
        lock (_totalsLock)
        {
            long itemsBefore = Math.Max(_discoveredItems, _admittedItems);
            long bytesBefore = Math.Max(_discoveredBytes, _admittedBytes);
            long verifyBefore = Math.Max(_discoveredVerify, _admittedVerify);
            if (discovered) { _discoveredItems++; _discoveredBytes += bytes; _discoveredVerify += verify; }
            else { if (countItem) _admittedItems++; _admittedBytes += bytes; _admittedVerify += verify; }
            Job.AddTotals(Math.Max(_discoveredItems, _admittedItems) - itemsBefore,
                Math.Max(_discoveredBytes, _admittedBytes) - bytesBefore);
            Job.AddVerifyTotal(Math.Max(_discoveredVerify, _admittedVerify) - verifyBefore);
            SetTotalsFinal();
        }
    }

    private void SetTotalsFinal() => Job.TotalsFinal = _discoveryComplete && _discoveryReliable &&
        _discoveredItems >= _admittedItems && _discoveredBytes >= _admittedBytes && _discoveredVerify >= _admittedVerify;

    private string TargetDirectoryFor(ItemRef root, string destDir)
    {
        if (Options.Flatten || root.RelativeFolder is not { Length: > 0 } rel) return destDir;
        var dir = RelativeFolders.Resolve(destDir, rel);
        if (OperatingSystem.IsLinux() && _destinationReview is { } review)
        {
            if (Move) throw Fault.New<IOException>(JobsMsg.ReviewedMoveCannotKeepResultFoldersText);
            string current = destDir;
            foreach (string segment in rel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Join(current, segment);
                if (Job.Request.ExpectedDestinationChildren?.TryGetValue(current, out var expected) == true)
                {
                    if (!expected.Matches(Fs, Job.Checkpoint))
                        throw Fault.New<IOException>(JobsMsg.ReviewedExistingDestinationFolderChangedText);
                    LinuxCopyArtifact.BindExistingDirectory(review, current, _destinationChildren, expected.Identity);
                }
                else if (_destinationChildren.ContainsKey(current))
                    LinuxCopyArtifact.BindExistingDirectory(review, current, _destinationChildren);
                else
                {
                    LinuxCopyArtifact.CreateCopyDirectory(review, Journal, current, _destinationChildren);
                    _createdCopyDirectory = true;
                }
            }
            return dir;
        }
        if (OperatingSystem.IsWindows() && _destinationReview is { } windowsReview)
        {
            if (Move || Fs is not IReviewedCopyDestinationProvider windowsCopies || windowsReview.Identity is null)
                throw Fault.New<IOException>(JobsMsg.ThisWindowsAdapterCannotKeepReviewedText);
            string current = destDir;
            string parentIdentity = windowsReview.Identity;
            foreach (string segment in rel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Join(current, segment);
                if (Job.Request.ExpectedDestinationChildren?.TryGetValue(current, out var expected) == true)
                {
                    if (expected is not { Identity: not null } || !expected.Matches(Fs, Job.Checkpoint))
                        throw Fault.New<IOException>(JobsMsg.ReviewedResultFolderChangedReviewItsText);
                    parentIdentity = expected.Identity;
                    _windowsDestinationChildren[current] = parentIdentity;
                }
                else if (_windowsDestinationChildren.TryGetValue(current, out var known))
                {
                    Job.Checkpoint();
                    if (!string.Equals(Fs.GetFileIdentity(current), known, StringComparison.OrdinalIgnoreCase))
                        throw Fault.New<IOException>(JobsMsg.CreatedResultFolderChangedReviewItsText);
                    parentIdentity = known;
                }
                else
                {
                    string createdPath = current;
                    parentIdentity = windowsCopies.CreateReviewedCopyDirectory(windowsReview, createdPath,
                        parentIdentity, created => Journal.CopyDestinationDirectoryCreated(createdPath, created),
                        Journal.RequireRecovery, Job.Token);
                    _windowsDestinationChildren.Add(current, parentIdentity);
                    _createdCopyDirectory = true;
                }
            }
            return dir;
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    private Result ProcessRoot(ItemRef root, string destDir)
    {
        var src = root.FileSystemPath!;
        if (!DestinationStillReviewed()) return Result.Failed;
        if (!SourceStillReviewed(root)) return Result.Failed;
        _reviewedRoot = Job.Request.ExpectedDestinationPath is null ? null : root;
        _sourceTree = Job.Request.ExpectedSourceTrees is { } trees && trees.TryGetValue(root, out var reviewed) ? reviewed : null;
        var info = Fs.TryGetInfo(src);
        if (info is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.ItemNoLongerExistsNothingCopiedText, StepOutcome.Failed);
            return Result.Failed;
        }
        var name = Job.Request.TransferTargetName(root);
        string targetDir;
        try { targetDir = TargetDirectoryFor(root, destDir); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, ErrorText.ForPeople(ex), StepOutcome.Failed);
            return Result.Failed;
        }
        var dst = Path.Combine(targetDir, name);
        CheckAdministratorPaths(src, dst);
        if (Job.Request.ReviewedIncomingNames?.ContainsKey(root) == true && Fs.TryGetInfo(dst) is not null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, dst, JobsMsg.ReviewedKeepBothNameNowOccupiedText, StepOutcome.CanceledBeforeChange);
            return Result.Skipped;
        }
        string srcText = PathUtil.NormalizeForCompare(src), dstText = PathUtil.NormalizeForCompare(dst);
        bool reviewedCaseChange = Move && Job.Request.NewName is not null && ReviewedMoveIdentity(src) is not null &&
            string.Equals(srcText, dstText, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetFileName(srcText), Path.GetFileName(dstText), StringComparison.Ordinal);
        if (info.IsDirectory && !info.IsLink && !reviewedCaseChange && InsideItself(dst, src))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.FolderCannotCopiedMovedIntoItselfText, StepOutcome.Failed);
            return Result.Failed;
        }
        // The same text, or (other than in letter case, which is a rename) the same item reached through a link.
        if (Move && (string.Equals(srcText, dstText, StringComparison.Ordinal) ||
                     !string.Equals(srcText, dstText, StringComparison.OrdinalIgnoreCase) && SameItem(src, dst)))
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Info, src, JobsMsg.SourceDestinationSameItemNothingToText, StepOutcome.Skipped);
            return Result.Skipped;
        }
        if (Move && OperatingSystem.IsWindows() && ReviewedMoveIdentity(src) is not null &&
            (!SameVolume(src, dst) || Options.Filter is not null))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src,
                JobsMsg.NotMovedReviewedWindowsMoveNeedsText,
                StepOutcome.CanceledBeforeChange);
            return Result.Failed;
        }
        // Renaming an entire folder would also move files excluded by the requested filter. The
        // existing copy-then-delete traversal leaves excluded children (and their source folders) intact.
        if (Move && SameVolume(src, dst) && (Options.Filter is null || !info.IsDirectory || info.IsLink))
            return MoveByRename(src, dst, info);
        if (Move && Job.Request.AdministratorFileRetry)
            throw Fault.New<IOException>(JobsMsg.AdministratorRetryMovesItemsOnlyByText);
        // A replacement planned by a comparison happens only while the target is as compared: one edited while the plan
        // was reviewed is not overwritten (release plan DPI P10).
        (long Size, long ModifiedTicks)? compared = Job.Request.ExpectedTargets is { } expected && expected.TryGetValue(root, out var seen) ? seen : null;
        if (compared is { } baseline && !TargetStillCompared(dst, baseline))
        {
            Job.ItemSkipped();
            return Result.Skipped;
        }
        if (info.IsDirectory && !info.IsLink && OperatingSystem.IsLinux() && _destinationReview is not null)
        {
            try
            {
                if (Job.Request.ExpectedSources?.TryGetValue(root, out var sourceReview) != true || sourceReview is null)
                    throw Fault.New<IOException>(JobsMsg.CopySourceFolderHasNoReviewedText);
                using var sourceDirectory = new LinuxCopySourceTree(src, sourceReview);
                _copySourceDirectory = sourceDirectory;
                try { return CopyDirectory(src, dst, info); }
                finally { _copySourceDirectory = null; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, src, JobsMsg.ReviewedSourceFolderCouldNotHeldText(ErrorText.Describe(ex)), StepOutcome.Failed);
                return Result.Failed;
            }
        }
        if (info.IsDirectory && !info.IsLink && OperatingSystem.IsWindows() && _destinationReview is not null)
        {
            try { return CopyDirectory(src, dst, info); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Job.ItemFailed();
                if (_createdCopyDirectory || _createdReviewedWindowsTreeArtifact) Journal.RequireRecovery();
                Issue(IssueSeverity.Error, src, JobsMsg.ReviewedWindowsFolderCopyStoppedDetailText(ErrorText.Describe(ex)),
                    _createdCopyDirectory || _createdReviewedWindowsTreeArtifact
                        ? StepOutcome.Uncertain : StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
        }
        return info.IsDirectory && !info.IsLink ? CopyDirectory(src, dst, info) : CopyFileItem(src, dst, info, expectedTarget: compared);
    }

    private bool TargetStillCompared(string path, (long Size, long ModifiedTicks) expected)
    {
        try
        {
            if (Fs.TryGetInfo(path) is { IsDirectory: false, IsLink: false } current &&
                current.Size == expected.Size && current.ModifiedUtc.Ticks == expected.ModifiedTicks) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Issue(IssueSeverity.Warning, path, JobsMsg.NotReplacedFileHereChangedAfterText, StepOutcome.CanceledBeforeChange);
        return false;
    }

    private bool SourceStillReviewed(ItemRef source)
    {
        if (Job.Request.ExpectedSources is null && Job.Request.ExpectedSourceTrees is null && !Job.Request.RequireResultSourceMetadata) return true;
        var path = source.FileSystemPath!;
        try
        {
            bool pathMatches = (!Job.Request.RequireResultSourceMetadata || SourcePathReview.MatchesSelectionMetadata(source, Fs)) &&
                (Job.Request.ExpectedSources is not { } expected ||
                expected.TryGetValue(source, out var review) && review.Matches(path, Fs, Job.Checkpoint));
            bool treeMatches = pathMatches && (Job.Request.ExpectedSourceTrees is not { } trees ||
                (trees.TryGetValue(source, out var reviewed)
                    ? reviewed.Tree.Matches(Fs, reviewed.Provider, Job.Checkpoint)
                    : source.Kind == EntryKind.File && (source.Flags & EntryFlags.Link) == 0 &&
                      Job.Request.ExpectedSources?.ContainsKey(source) == true));
            if (pathMatches && treeMatches) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        Job.ItemFailed();
        Issue(IssueSeverity.Error, path, JobsMsg.NotContinuedSourceChangedCouldNotText, StepOutcome.CanceledBeforeChange);
        return false;
    }

    private bool SourceItemStillReviewed(string path)
    {
        if (_sourceTree is null) return true;
        try
        {
            if (_sourceTree.Tree.MatchesItem(path, Fs, _sourceTree.Provider, Job.Checkpoint)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        RefuseChangedSource(path);
        return false;
    }

    private SourcePathReview? ApprovedCopySource(string path)
    {
        if (_sourceTree?.Tree.FindItem(path)?.Version is { } treeEntry) return treeEntry;
        if (Job.Request.ExpectedSourceEntries?.TryGetValue(path, out var nestedEntry) == true) return nestedEntry;
        return _reviewedRoot is { } root && PathUtil.SafetyComparer.Equals(root.FileSystemPath, path) &&
            Job.Request.ExpectedSources?.TryGetValue(root, out var rootEntry) == true ? rootEntry : null;
    }

    private void RefuseChangedSource(string path)
    {
        Job.ItemFailed();
        Issue(IssueSeverity.Error, path, JobsMsg.NotContinuedSourceChangedCouldNotText, StepOutcome.CanceledBeforeChange);
    }

    private bool SourceRenameStillReviewed(string path, FileSystemItemInfo info)
    {
        if (_sourceTree is null) return true;
        if (!info.IsDirectory || info.IsLink) return SourceItemStillReviewed(path);
        try
        {
            if (_sourceTree.Tree.MatchesSubtree(path, Fs, _sourceTree.Provider, Job.Checkpoint)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        RefuseChangedSource(path);
        return false;
    }

    private bool CopiedItemStillReviewed(string source, string written, LinuxCopyArtifact? artifact = null)
    {
        if (_sourceTree?.Tree.FindItem(source)?.Content is not { } approved) return true;
        bool matches = artifact is not null
            ? artifact.Size == approved.Length && artifact.Hash(_ => Job.Checkpoint(), Job.Token) == approved.Sha256
            : JournalRecovery.ReviewStagedFile(written, new LocalFileSystemProvider(), Job.Checkpoint, approved.Length) is { } copy &&
              copy.Length == approved.Length && copy.Sha256 == approved.Sha256;
        if (matches) return true;
        if (artifact is null) TryDeleteStaged(written);
        Job.ItemFailed();
        Issue(IssueSeverity.Error, source, JobsMsg.NotContinuedCopiedBytesDoNotText, StepOutcome.Failed);
        return false;
    }

    private VolumeInfo Volume(string path)
    {
        var root = VolumeRootOf(path);
        if (!_volumes.TryGetValue(root, out var v))
        {
            v = Fs.GetVolumeInfo(root);
            _volumes[root] = v;
        }
        return v;
    }

    private readonly Dictionary<string, string> _volumeRoots = new(PathUtil.SafetyComparer);

    /// <summary>Volume root of an item's folder, cached per folder (a mounted folder is its own volume).</summary>
    private string VolumeRootOf(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? path;
        if (!_volumeRoots.TryGetValue(dir, out var root))
        {
            root = Fs.GetVolumeRoot(dir);
            _volumeRoots[dir] = root;
        }
        return root;
    }

    private bool SameVolume(string a, string b) => string.Equals(VolumeRootOf(a), VolumeRootOf(b), PathUtil.SafetyComparison);

    /// <summary>
    /// Whether two paths name the same item: the same text, or the same file or folder reached another way (a junction
    /// or symbolic link on the way, a mapped drive, a hard link). Replacing an item with itself, or deleting a moved
    /// source that is its own destination, would lose it.
    /// </summary>
    private bool SameItem(string a, string b)
    {
        string source = PathUtil.NormalizeForCompare(a), destination = PathUtil.NormalizeForCompare(b);
        if (string.Equals(source, destination, StringComparison.Ordinal)) return true;
        if (Fs.GetFileIdentity(a) is { } sourceId && Fs.GetFileIdentity(b) is { } destinationId)
            return sourceId == destinationId;
        return string.Equals(source, destination, PathUtil.SafetyComparison);
    }

    /// <summary>
    /// Whether <paramref name="dst"/> lies in the folder <paramref name="src"/>, also when a link on the way leads there:
    /// copying a folder into itself never ends, and moving it would delete what was copied. Where the destination really
    /// is shows in its deepest folder that exists, with every link resolved; the rest of it is plain names. A mount that
    /// shows the source under another path, such as a bind mount, keeps both paths: only identity shows that a folder on
    /// the destination's way is the source itself.
    /// </summary>
    private bool InsideItself(string dst, string src)
    {
        if (PathUtil.IsSameOrUnder(dst, src)) return true;
        if (Fs.GetFinalPath(src) is { } source)
            for (var at = dst; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
                if (Fs.GetFinalPath(at) is { } real)
                {
                    if (PathUtil.IsSameOrUnder(real, source)) return true;
                    break;
                }
        if (Fs.GetFileIdentity(src) is not { } identity) return false;
        for (var at = dst; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
            if (string.Equals(Fs.GetFileIdentity(at), identity, StringComparison.Ordinal)) return true;
        return false;
    }

    // ---- Same-volume move -----------------------------------------------------------------------------

    /// <summary>
    /// The identity a reviewed local transfer bound to this exact root. Such a root moves only through the adapter's
    /// identity-bound rename; a child moved during a merge is not a reviewed root and keeps the ordinary route.
    /// </summary>
    private SourcePathReview? ReviewedMoveSource(string src) =>
        _reviewedRoot is { FileSystemPath: { } rootPath } root &&
        string.Equals(rootPath, src, PathUtil.SafetyComparison) &&
        Job.Request.ExpectedSources is { } reviews && reviews.TryGetValue(root, out var review) &&
        review.Identity is not null ? review : null;

    private string? ReviewedMoveIdentity(string src) => ReviewedMoveSource(src)?.Identity;

    private Result MoveByRename(string src, string dst, FileSystemItemInfo info)
    {
        CheckAdministratorPaths(src, dst);
        Job.Checkpoint();
        if (!SourceRenameStillReviewed(src, info)) return Result.Failed;
        Job.SetCurrent(src);
        string? reviewedIdentity = ReviewedMoveIdentity(src);
        var existing = Fs.TryGetInfo(dst);
        FileTreeReview? targetReview = null;
        QuestionReview? atQuestion = null;
        bool replace = false;
        var target = dst;
        if (existing is not null)
        {
            bool caseOnly = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(src, dst, StringComparison.Ordinal) && SameItem(src, dst);
            if (!caseOnly)
            {
                if (info.IsDirectory && !info.IsLink && existing.IsDirectory && !existing.IsLink && reviewedIdentity is not null)
                {
                    Job.ItemSkipped();
                    Issue(IssueSeverity.Warning, src, JobsMsg.NotMovedFolderWithThisNameText,
                        StepOutcome.CanceledBeforeChange);
                    return Result.Failed;
                }
                if (info.IsDirectory && !info.IsLink && existing.IsDirectory && !existing.IsLink)
                    return MergeMoveDirectory(src, dst);
                var d = ResolveConflict(src, dst, info, existing, out atQuestion, out var offered, out var conflictExisting,
                    replaceable: !existing.IsDirectory && !existing.IsLink && Fs.CanReplaceReviewed(dst));
                switch (d)
                {
                    case DecisionAction.Skip:
                        Job.ItemSkipped();
                        Issue(IssueSeverity.Info, src, JobsMsg.SkippedItemWithThisNameAlreadyText, StepOutcome.Skipped);
                        return Result.Skipped;
                    case DecisionAction.Replace:
                        if (existing.IsDirectory) return TypeMismatchFailure(src);
                        replace = true;
                        break;
                    case DecisionAction.KeepBothRenameIncoming:
                        if (ApprovedSibling(dst, info.IsDirectory, offered, incoming: true) is not { } incomingSibling)
                            return Result.Failed;
                        target = incomingSibling;
                        break;
                    case DecisionAction.KeepBothRenameExisting:
                        if (ApprovedSibling(dst, existing.IsDirectory, offered, incoming: false) is not { } existingSibling)
                            return Result.Failed;
                        if (reviewedIdentity is not null && OperatingSystem.IsWindows())
                        {
                            if (!RenameReviewedWindowsExisting(dst, existing, atQuestion, existingSibling)) return Result.Failed;
                            break;
                        }
                        if (!RenameExisting(dst, existingSibling, existing, offered, conflictExisting)) return Result.Failed;
                        break;
                    default:
                        throw new OperationCanceledException();
                }
            }
        }
        // A conflict answer can arrive long after the root was admitted.
        CheckAdministratorPaths(src, target);
        if (!SourceRenameStillReviewed(src, info)) return Result.Failed;
        ReviewedMoveBinding? reviewedMove = null;
        if (replace && reviewedIdentity is not null && OperatingSystem.IsWindows())
        {
            var sourceReview = ReviewedMoveSource(src);
            if (sourceReview?.ParentIdentity is not { } sourceParent ||
                _destinationReview is not { CreatesDirectory: false, Identity: { } destinationParent })
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, target,
                    JobsMsg.NotMovedReviewedSourceDestinationFolderText,
                    StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
            reviewedMove = new ReviewedMoveBinding(reviewedIdentity, sourceParent, destinationParent);
        }
        if (replace && (targetReview = ReviewForReplacement(dst, existing!, atQuestion)) is null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, target, ChangedSinceQuestion, StepOutcome.CanceledBeforeChange);
            return Result.Skipped;
        }
        // A rename to a new name loses nothing if interrupted (the item is at one of the two names): group-committed.
        int step = Journal.Intent(replace ? "move-replace" : "move", src, target, null, durable: replace);
        string? retainedTargetPath = null;
        if (reviewedIdentity is not null && !replace)
        {
            // The reviewed root is renamed only while its name still binds the reviewed object; no pathname fallback.
            var sourceReview = ReviewedMoveSource(src);
            var bound = OperatingSystem.IsWindows()
                ? sourceReview?.ParentIdentity is { } sourceParent &&
                    _destinationReview is { CreatesDirectory: false, Identity: { } destinationParent }
                    ? Fs.MoveIdentifiedReviewed(src, target, reviewedIdentity, sourceParent, destinationParent, Job.Token)
                    : null
                : Fs.MoveIdentified(src, target, reviewedIdentity, Job.Token);
            if (bound is not { Moved: true })
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                Job.ItemFailed();
                Issue(IssueSeverity.Warning, src, JobsMsg.NotMovedText(bound?.Reason ?? JobsMsg.CannotBindMoveText),
                    StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
            Journal.Done(step, StepOutcome.Committed);
            goto Moved;
        }
        if (replace)
        {
            BoundReplacement? bound = null;
            // Held open by another program: asked as in use, and Retry tries the same replacement again.
            if (!TryIo(target, JobsMsg.CouldNotReplaceItemText, () =>
                {
                    bound = ReplaceReviewed(src, target, targetReview, step, reviewedMove);
                    if (bound.InUse is { } busy) throw busy;
                }))
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                Job.ItemFailed();
                return Result.Failed;
            }
            Journal.Done(step, bound!.Published ? StepOutcome.Committed : Unpublished(bound));
            if (!bound.Published)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, target, JobsMsg.NotReplacedText(bound.Reason ?? JobsMsg.ReviewedDestinationChangedText), Unpublished(bound));
                if (bound.RetainedPath is not null)
                    Issue(IssueSeverity.Warning, bound.RetainedPath, JobsMsg.OriginalDestinationKeptAtThisRecoveryText, StepOutcome.PartiallyApplied);
                return Result.Failed;
            }
            retainedTargetPath = ReportRetained(bound, JobsMsg.ReplacedFileRemainsAtThisRecoveryNameText, target);
            goto Moved;
        }
        bool ok;
        try
        {
            Fs.Move(src, target, replaceExisting: false);
            ok = true;
        }
        catch (IOException ex) when (ErrorText.Classify(ex) == ErrorClass.CrossDevice)
        {
            // Another volume behind the same drive letter (a mounted folder): use the guarded copy-then-delete path.
            Journal.Done(step, StepOutcome.CanceledBeforeChange);
            if (Job.Request.AdministratorFileRetry) throw;
            return info.IsDirectory && !info.IsLink ? CopyDirectory(src, target, info) : CopyFileItem(src, target, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool refused = false;
            ok = TryIo(src, JobsMsg.CouldNotMoveItemText, () =>
            {
                CheckAdministratorPaths(src, target);
                if (!SourceRenameStillReviewed(src, info)) { refused = true; return; }
                Fs.Move(src, target, replaceExisting: false);
            }) && !refused;
            if (refused)
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
        }
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Skipped);
        if (!ok)
        {
            Job.ItemFailed();
            return Result.Failed;
        }
    Moved:
        var moved = Fs.TryGetInfo(target);
        Job.AddUndo(new UndoStep(UndoKind.MoveBack, target, src, moved?.Size ?? info.Size, (moved?.ModifiedUtc ?? info.ModifiedUtc).Ticks));
        if (replace) Job.RecordUndoRemainder(target, retainedTargetPath is null
            ? JobsMsg.OverwrittenDestinationContentsNotRetainedMovingText
            : JobsMsg.ReplacedDestinationRemainsAtPathMovingText(PathValue.Local(retainedTargetPath)));
        Job.AddBytes(Math.Max(0, info.Size));
        Job.ItemDone();
        return Result.Committed;
    }

    private Result MergeMoveDirectory(string src, string dst)
    {
        bool all = true;
        foreach (var ci in SafeChildren(src))
        {
            Job.Checkpoint();
            var r = MoveByRename(ci.Path, Path.Combine(dst, Path.GetFileName(ci.Path)), ci);
            all &= r == Result.Committed;
        }
        if (all) RemoveIfEmpty(src);
        return all ? Result.Committed : Result.Failed;
    }

    // ---- Copy -----------------------------------------------------------------------------------------

    /// <param name="ensureParent">
    /// With a filter, folders are created only when something inside matches: a folder then asks its parent to exist first,
    /// so every folder is made (and later given its times and permissions) by its own step, whatever order the file
    /// system lists entries in.
    /// </param>
    private Result CopyDirectory(string src, string dst, FileSystemItemInfo info, Func<bool>? ensureParent = null,
        int depth = 0, bool underRenamedRoot = false)
    {
        CheckAdministratorPaths(src, dst);
        Job.Checkpoint();
        bool reviewedWindowsTree = OperatingSystem.IsWindows() && _destinationReview is not null && !Move;
        IDisposable? windowsSourceLease = null;
        if (reviewedWindowsTree)
        {
            if (Fs is not IReviewedCopyDestinationProvider sourceProvider || _sourceTree?.Tree.Items.FirstOrDefault(
                    item => PathUtil.SafetyComparer.Equals(item.Path, src)) is not { } sourceItem)
                throw Fault.New<IOException>(JobsMsg.ReviewedWindowsFolderHasNoCompleteText);
            windowsSourceLease = sourceProvider.HoldReviewedCopySourceDirectory(src, sourceItem.Version, Job.Token);
        }
        using var heldSourceDirectory = windowsSourceLease;
        using var heldTargetDirectory = new ReviewedDirectoryLeaseScope();
        if (_copySourceDirectory is not null && !_copySourceDirectory.RootStillNamed())
        {
            RefuseChangedSource(src);
            return Result.Failed;
        }
        if (depth >= MaxRecursiveTreeDepth)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.FolderTreeExceedsCountLevelCopyText(MaxRecursiveTreeDepth), StepOutcome.Failed);
            return Result.Failed;
        }
        if (!SourceItemStillReviewed(src)) return Result.Failed;
        if (OperatingSystem.IsLinux() && !Move && _destinationReview is not null &&
            (Job.Request.ExpectedSourceDirectories is not { } reviewedFolders ||
             !reviewedFolders.TryGetValue(src, out var reviewedSource) ||
             !reviewedSource.Matches(src, Fs, Job.Checkpoint)))
        {
            RefuseChangedSource(src);
            return Result.Failed;
        }
        Job.SetCurrent(src);
        MacExtendedAttributes.DirectoryMetadata? macMetadata = null;
        LinuxPosixAcl.DirectoryMetadata? linuxMetadata = null;
        if (OperatingSystem.IsMacOS())
        {
            try { macMetadata = MacExtendedAttributes.ProbeDirectory(src); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, src, JobsMsg.SourceFoldersMetadataCouldNotInspectedText(ErrorText.Describe(ex)), StepOutcome.Failed);
                return Result.Failed;
            }
            if (Move && macMetadata is { HasMetadata: true })
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, src, JobsMsg.FolderHasMacOSACLsExtendedAttributesText, StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
        }
        if (OperatingSystem.IsLinux())
        {
            try { linuxMetadata = LinuxPosixAcl.ProbeDirectory(src); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, src, JobsMsg.SourceFoldersPosixAclCouldNotText(ErrorText.Describe(ex)), StepOutcome.Failed);
                return Result.Failed;
            }
            if (_copySourceDirectory is not null && !_copySourceDirectory.MatchesDirectory(src, linuxMetadata.Value.Identity))
            {
                RefuseChangedSource(src);
                return Result.Failed;
            }
        }
        var existing = Fs.TryGetInfo(dst);
        var target = dst;
        bool reviewedAbsentFolderAppeared = Job.Request.ExpectedAbsentDestinationDirectories?.Contains(target) == true &&
            existing is not null;
        bool reviewedMergeFolderDisappeared = Job.Request.ExpectedDestinationChildren?.ContainsKey(target) == true &&
            existing is not { IsDirectory: true, IsLink: false };
        // Keep Both can choose a fresh sibling for a root whose old name is occupied by a file or link.
        // Its descendants had no possible destination at review time. They may only be created beneath that
        // freshly claimed root; an independently appearing occupant still needs another review.
        bool unreviewedLinuxFolder = !(underRenamedRoot && existing is null) &&
            Job.Request.ExpectedAbsentDestinationDirectories?.Contains(target) != true &&
            Job.Request.ExpectedDestinationChildren?.ContainsKey(target) != true &&
            !(depth == 0 && existing is not null && (!existing.IsDirectory || existing.IsLink));
        if (!Move && OperatingSystem.IsLinux() && _destinationReview is not null &&
            (reviewedAbsentFolderAppeared || reviewedMergeFolderDisappeared || unreviewedLinuxFolder))
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, target, JobsMsg.ReviewedDestinationFolderNameChangedReviewText,
                StepOutcome.CanceledBeforeChange);
            return Result.Failed;
        }
        if (reviewedWindowsTree && _destinationReview is { } windowsReview)
        {
            DestinationPathReview? expectedFolder = null;
            bool reviewedExisting = Job.Request.ExpectedDestinationChildren?.TryGetValue(target, out expectedFolder) == true;
            if (reviewedExisting != (existing is not null) || reviewedExisting &&
                (existing is not { IsDirectory: true, IsLink: false } || expectedFolder is not { Identity: not null } ||
                 !expectedFolder.Matches(Fs, Job.Checkpoint)))
                throw Fault.New<IOException>(JobsMsg.ReviewedWindowsMergeFolderChangedNewText);
            if (reviewedExisting)
            {
                if (Fs is not IReviewedCopyDestinationProvider windowsCopies || windowsReview.Identity is null)
                    throw Fault.New<IOException>(JobsMsg.WindowsAdapterCannotHoldReviewedMergeText);
                string parent = Path.GetDirectoryName(target)!;
                string parentIdentity = _windowsDestinationChildren.TryGetValue(parent, out var known)
                    ? known : PathUtil.SafetyComparer.Equals(parent, windowsReview.Directory)
                    ? windowsReview.Identity : throw Fault.New<IOException>(JobsMsg.MergeFolderHasNoReviewedNativeText);
                heldTargetDirectory.Lease = windowsCopies.HoldReviewedCopyDirectory(windowsReview, target,
                    expectedFolder!.Identity!, parentIdentity, Job.Token);
                _windowsDestinationChildren[target] = expectedFolder.Identity!;
            }
        }
        bool renamedRoot = false;
        if (existing is not null && (!existing.IsDirectory || existing.IsLink))
        {
            // Merging into a folder link would write wherever it points: only skipping or keeping both are offered.
            var d = ResolveConflict(src, dst, info, existing, out _, out var offered, out var conflictExisting,
                replaceable: false);
            if (d == DecisionAction.KeepBothRenameIncoming)
            {
                if (ApprovedSibling(dst, true, offered, incoming: true) is not { } incomingSibling)
                    return Result.Failed;
                target = incomingSibling;
                renamedRoot = true;
            }
            else if (d == DecisionAction.KeepBothRenameExisting)
            {
                if (ApprovedSibling(dst, existing.IsDirectory, offered, incoming: false) is not { } existingSibling ||
                    !RenameExisting(dst, existingSibling, existing, offered, conflictExisting)) return Result.Failed;
            }
            else if (d == DecisionAction.Skip)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, src, JobsMsg.SkippedFileWithFoldersNameExistsText, StepOutcome.Skipped);
                return Result.Skipped;
            }
            else
            {
                throw new OperationCanceledException();
            }
            existing = null;
        }
        if (existing is { IsDirectory: true } && macMetadata is { HasMetadata: true })
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.FolderHasMacOSACLsExtendedAttributesMergingText, StepOutcome.CanceledBeforeChange);
            return Result.Failed;
        }
        if (existing is { IsDirectory: true } && linuxMetadata is { HasMetadata: true })
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.FolderHasPosixAclMergingItText, StepOutcome.CanceledBeforeChange);
            return Result.Failed;
        }
        if (existing is { IsDirectory: true } && OperatingSystem.IsLinux() && _destinationReview is { } reviewedDestination)
        {
            try
            {
                string? expectedIdentity = null;
                if (Job.Request.ExpectedDestinationChildren?.TryGetValue(target, out var approved) == true)
                {
                    if (!approved.Matches(Fs, Job.Checkpoint) || approved.Identity is null)
                        throw Fault.New<IOException>(JobsMsg.ReviewedExistingDestinationFolderChanged2Text);
                    expectedIdentity = approved.Identity;
                }
                LinuxCopyArtifact.BindExistingDirectory(reviewedDestination, target, _destinationChildren, expectedIdentity);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Error, target, JobsMsg.ExistingFolderChangedBeforeItsCopyText(ErrorText.Describe(ex)), StepOutcome.CanceledBeforeChange);
                return Result.Failed;
            }
        }
        bool created = false;
        FileIdentity? createdIdentity = null;
        bool EnsureCreated()
        {
            if (created || existing is not null) return true;
            if (ensureParent is not null && !ensureParent()) return false;
            if (OperatingSystem.IsLinux() && _destinationReview is { } review)
            {
                FileIdentity? nativeIdentity = null;
                if (!TryIo(target, JobsMsg.CouldNotCreateFolderText, () =>
                    nativeIdentity = LinuxCopyArtifact.CreateCopyDirectory(review, Journal, target, _destinationChildren))) return false;
                createdIdentity = nativeIdentity;
                created = true;
                _createdCopyDirectory = true;
                return true;
            }
            if (reviewedWindowsTree && _destinationReview is { } windowsReview)
            {
                if (Fs is not IReviewedCopyDestinationProvider windowsCopies || windowsReview.Identity is null)
                    throw Fault.New<IOException>(JobsMsg.WindowsAdapterCannotCreateHoldReviewedText);
                string parent = Path.GetDirectoryName(target)!;
                string parentIdentity = _windowsDestinationChildren.TryGetValue(parent, out var known)
                    ? known : PathUtil.SafetyComparer.Equals(parent, windowsReview.Directory)
                    ? windowsReview.Identity : throw Fault.New<IOException>(JobsMsg.CopyFolderHasNoReviewedNativeText);
                if (!TryIo(target, JobsMsg.CouldNotCreateReviewedFolderText, () =>
                    {
                        string identity = windowsCopies.CreateReviewedCopyDirectory(windowsReview, target,
                            parentIdentity, createdIdentity => Journal.CopyDestinationDirectoryCreated(target, createdIdentity),
                            Journal.RequireRecovery, Job.Token);
                        _createdCopyDirectory = true;
                        _windowsDestinationChildren[target] = identity;
                        heldTargetDirectory.Lease = windowsCopies.HoldReviewedCopyDirectory(windowsReview, target,
                            identity, parentIdentity, Job.Token);
                    })) return false;
                created = true;
                return true;
            }
            if (!TryIo(target, JobsMsg.CouldNotCreateFolderText, () =>
                {
                    CheckAdministratorPaths(src, target);
                    Fs.CreateDirectoryForCopy(target, UnixPermissions.WhileCopying(isDirectory: true));
                })) return false;
            created = true;
            if (macMetadata is { HasMetadata: true } || linuxMetadata is not null) createdIdentity = UnixFiles.Stat(target)?.Identity;
            UnixPermissions.TryCopyFolderMode(src, target, final: false); // no wider than the source while it fills
            return true;
        }
        var children = SafeChildren(src);
        if (_copySourceDirectory is not null && !Move)
        {
            if (Job.Request.ExpectedSourceChildren?.TryGetValue(src, out var approvedChildren) != true ||
                approvedChildren is null ||
                approvedChildren.Count != children.Count ||
                !children.All(child => approvedChildren.Contains(child.Path) &&
                    (child.IsDirectory && !child.IsLink
                        ? Job.Request.ExpectedSourceDirectories?.TryGetValue(child.Path, out var folder) == true &&
                          folder is not null && folder.Matches(child.Path, Fs, Job.Checkpoint)
                        : Job.Request.ExpectedSourceEntries?.TryGetValue(child.Path, out var entry) == true &&
                          entry is not null && entry.Matches(child.Path, Fs, Job.Checkpoint))))
            {
                RefuseChangedSource(src);
                return Result.Failed;
            }
        }
        if (_sourceTree is not null && !_sourceTree.Tree.MatchesChildren(src, children))
        {
            RefuseChangedSource(src);
            return Result.Failed;
        }
        // Check the reviewed membership before making even an empty destination folder.
        if (Options.Filter is null && !EnsureCreated()) return Result.Failed;
        bool allOk = true;
        bool anyTransferred = false;
        foreach (var ci in children)
        {
            Job.Checkpoint();
            var child = ci.Path;
            var childDst = Path.Combine(target, Path.GetFileName(child));
            Result r;
            if (ci.IsDirectory && !ci.IsLink)
            {
                r = CopyDirectory(child, childDst, ci, EnsureCreated, depth + 1, underRenamedRoot || renamedRoot);
            }
            else
            {
                if (Options.Filter is not null && !Options.Filter.IsMatch(Path.GetFileName(child)))
                {
                    allOk = allOk && !Move; // filtered-out items keep the source folder in place
                    continue;
                }
                if (!EnsureCreated()) return Result.Failed;
                r = CopyFileItem(child, childDst, ci);
            }
            anyTransferred |= r == Result.Committed;
            allOk &= r == Result.Committed;
        }
        if (_enumerationFailed.Remove(src)) allOk = false;
        if (_copySourceDirectory is not null && !_copySourceDirectory.RootStillNamed())
        {
            allOk = false;
            Job.ItemFailed();
            Journal.RequireRecovery();
            Issue(IssueSeverity.Error, src,
                JobsMsg.SourceFolderChangedWhileItsCopyText,
                StepOutcome.Uncertain);
        }
        if (created || existing is not null)
        {
            if (created && !OperatingSystem.IsLinux() && !reviewedWindowsTree)
                UnixPermissions.TryCopyFolderMode(src, target, final: true);
            if (reviewedWindowsTree && created)
            {
                try
                {
                    (heldTargetDirectory.Lease ?? throw Fault.New<IOException>(JobsMsg.CreatedFolderHasNoHeldNativeText))
                        .ApplyMetadata(Options.PreserveTimestamps ? info.CreatedUtc : null,
                            Options.PreserveTimestamps ? info.ModifiedUtc : null,
                            Options.PreserveAttributes ? info.Attributes : null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    allOk = false;
                    Job.ItemFailed();
                    Journal.RequireRecovery();
                    Issue(IssueSeverity.Error, target, JobsMsg.CopiedFoldersMetadataCouldNotAppliedText(ErrorText.Describe(ex)), StepOutcome.Uncertain);
                }
            }
            if (Options.PreserveTimestamps && !reviewedWindowsTree)
            {
                if (OperatingSystem.IsLinux() && _destinationReview is { } review)
                {
                    try { LinuxCopyArtifact.SetDirectoryTime(review, target, _destinationChildren, info.ModifiedUtc); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        allOk = false;
                        Job.ItemFailed();
                        Journal.RequireRecovery();
                        Issue(IssueSeverity.Error, target, JobsMsg.CopiedFoldersTimeCouldNotAppliedText(ErrorText.Describe(ex)), StepOutcome.Uncertain);
                    }
                }
                else TrySetTimes(target, info);
            }
            if (created && Options.PreserveAttributes && !reviewedWindowsTree &&
                !(OperatingSystem.IsLinux() && _destinationReview is not null))
                TrySetAttributes(target, info.Attributes);
            if (created && macMetadata is { HasMetadata: true } sourceMetadata)
            {
                try
                {
                    if (createdIdentity is not { } destinationIdentity)
                        throw Fault.New<IOException>(JobsMsg.NewFoldersIdentityCouldNotReadText);
                    MacExtendedAttributes.CopyDirectory(src, target, sourceMetadata.Identity, destinationIdentity, Job.Token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    allOk = false;
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, target, JobsMsg.CopiedFoldersMacOSAclExtendedAttributesText(ErrorText.Describe(ex)), StepOutcome.PartiallyApplied);
                }
            }
            if (created && linuxMetadata is { } sourceAcl)
            {
                try
                {
                    if (createdIdentity is not { } destinationIdentity)
                        throw Fault.New<IOException>(JobsMsg.NewFoldersIdentityCouldNotReadText);
                    if (!LinuxPosixAcl.CopyDirectory(src, target, sourceAcl, destinationIdentity, Job.Token))
                    {
                        if (_destinationReview is not null)
                            throw Fault.New<IOException>(JobsMsg.DestinationCannotApplyReviewedFolderModeText);
                        UnixPermissions.TryCopyFolderMode(src, target, final: true);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    allOk = false;
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, target, JobsMsg.CopiedFoldersPosixAclCouldNotText(ErrorText.Describe(ex)), StepOutcome.PartiallyApplied);
                }
            }
            if (OperatingSystem.IsLinux() && _destinationReview is { } finalDestinationReview)
            {
                try { LinuxCopyArtifact.BindExistingDirectory(finalDestinationReview, target, _destinationChildren); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    allOk = false;
                    Job.ItemFailed();
                    Journal.RequireRecovery();
                    Issue(IssueSeverity.Error, target, JobsMsg.CopiedFolderNoLongerHasItsText(ErrorText.Describe(ex)), StepOutcome.Uncertain);
                }
            }
            if (reviewedWindowsTree && heldTargetDirectory.Lease is { } windowsDirectory &&
                !windowsDirectory.IsNamedAt(target))
            {
                allOk = false;
                Job.ItemFailed();
                Journal.RequireRecovery();
                Issue(IssueSeverity.Error, target, JobsMsg.CopiedFolderNoLongerHasItsReviewedText,
                    StepOutcome.Uncertain);
            }
        }
        if (reviewedWindowsTree && depth == 0 && _reviewedRoot is { } reviewedRoot &&
            !SourceStillReviewed(reviewedRoot))
        {
            allOk = false;
            Journal.RequireRecovery();
        }
        if (Move && allOk) RemoveIfEmpty(src);
        return allOk ? Result.Committed : anyTransferred ? Result.Failed : Result.Failed;
    }

    private readonly HashSet<string> _enumerationFailed = new(PathUtil.SafetyComparer);

    /// <summary>Children with the attributes, sizes, and times the enumeration already returned (no stat per item).</summary>
    private List<FileSystemItemInfo> SafeChildren(string dir)
    {
        List<FileSystemItemInfo> children;
        try
        {
            var unaddressable = new List<string>();
            children = _copySourceDirectory is { } heldSource
                ? heldSource.Children(dir, ChildOptions, unaddressable)
                : AddressableChildren(dir, unaddressable);
            // A name that is not valid UTF-8 cannot be addressed exactly: it stays, said once each, and the rest of the
            // folder is still copied (the third review's H4: one such name failed the whole folder).
            foreach (string name in unaddressable)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, Path.Join(dir, name), JobsMsg.NotCopiedItsNameNotValidText, StepOutcome.Skipped);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _enumerationFailed.Add(dir);
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dir, JobsMsg.FolderNotReadText(ErrorText.Describe(ex)), StepOutcome.Failed, ErrorText.Classify(ex).Token());
            return [];
        }
        return children;
    }

    private static List<FileSystemItemInfo> AddressableChildren(string dir, List<string> unaddressable)
    {
        var children = new List<FileSystemItemInfo>();
        foreach (var fi in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", ChildOptions))
        {
            if (PathUtil.HasAmbiguousUnixName(fi.Name)) unaddressable.Add(fi.Name);
            else children.Add(PortableFileOperations.FromInfo(fi));
        }
        return children;
    }

    private void RemoveIfEmpty(string dir)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Issue(IssueSeverity.Info, dir, JobsMsg.SourceFolderKeptBecauseItStillText, StepOutcome.Skipped);
                return;
            }
            // Removing an emptied folder loses nothing if interrupted: group-committed.
            int step = Journal.Intent("delete-empty-source-dir", dir, null, null, durable: false);
            Fs.DeleteDirectory(dir);
            Journal.Done(step, StepOutcome.Committed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Issue(IssueSeverity.Warning, dir, JobsMsg.EverythingMovedButEmptySourceFolderText(ErrorText.Describe(ex)), StepOutcome.PartiallyApplied);
        }
    }

    /// <summary>
    /// New files below this size are copied straight to their final name (plan §9.2 stages for replacement; a staged
    /// rename per small file doubled copy time). Larger files and every replacement are staged and then published.
    /// </summary>
    internal const long DirectCopyLimit = 1024 * 1024;

    /// <summary>
    /// Source and destination folder pairs already journaled as direct-copy targets. A destination fed from several
    /// source folders (a result set, a working set) gets a record per source folder, so recovery compares each file
    /// with the folder it came from and never with an unrelated namesake (release issue I19).
    /// </summary>
    private readonly HashSet<string> _fillPairs = new(PathUtil.SafetyComparer);

    private void RecordFill(string src, string destinationDirectory)
    {
        var sourceDirectory = Path.GetDirectoryName(src)!;
        if (_fillPairs.Add(sourceDirectory + "\0" + destinationDirectory)) Journal.Fill(sourceDirectory, destinationDirectory);
    }

    private Result CopyFileItem(string src, string dst, FileSystemItemInfo info, bool firstAttempt = true, (long Size, long ModifiedTicks)? expectedTarget = null, bool followLink = false)
    {
        CheckAdministratorPaths(src, dst);
        Job.Checkpoint();
        if (!DestinationStillReviewed()) return Result.Failed;
        if (!SourceItemStillReviewed(src)) return Result.Failed;
        if (_copySourceDirectory is not null && !Move &&
            (Job.Request.ExpectedSourceEntries?.TryGetValue(src, out var approvedEntry) != true ||
             approvedEntry is null ||
             !approvedEntry.Matches(src, Fs, Job.Checkpoint)))
        {
            RefuseChangedSource(src);
            return Result.Failed;
        }
        Job.SetCurrent(src);
        long planned = info.IsLink ? 0 : Math.Max(0, info.Size);
        // Following an admitted link adds its contents, not a second item.
        if (firstAttempt) CountTransferItem(planned, VerifyWork(planned), discovered: false, countItem: !followLink);
        Job.BeginItem(planned, VerifyWork(planned));
        if (info.IsLink && OperatingSystem.IsLinux() && _destinationReview is not null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, src,
                JobsMsg.ReviewedLinuxCopyCannotYetProveText,
                StepOutcome.Skipped);
            return Result.Skipped;
        }
        if (followLink && expectedTarget is { } followedBaseline && !TargetStillCompared(dst, followedBaseline))
        {
            Job.ItemSkipped();
            return Result.Skipped;
        }
        if (firstAttempt && expectedTarget is null && TryFastDirectCopy(src, dst, info, followLink) is { } fast) return fast;
        var target = dst;
        bool replace = false;
        var existing = Fs.TryGetInfo(dst);
        FileTreeReview? targetReview = null;
        QuestionReview? atQuestion = null;
        if (existing is not null)
        {
            if (_reviewedRoot is { } reviewed && reviewed.FileSystemPath == src &&
                Job.Request.ReviewedIncomingNames?.ContainsKey(reviewed) == true)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, dst, JobsMsg.ReviewedKeepBothNameNowOccupiedText, StepOutcome.CanceledBeforeChange);
                return Result.Skipped;
            }
            // A real folder is never replaced by a file or a link: that question offers skipping or keeping both.
            // A Linux reviewed copy offers Replace only on its qualified native filesystem; other file systems
            // retain the platform adapter's replacement policy.
            bool linuxGuardedReplace = _destinationReview is { } destinationReview &&
                LinuxCopyArtifact.CanGuardedReplace(destinationReview, dst, _destinationChildren);
            var d = ResolveConflict(src, dst, info, existing, out atQuestion, out var offered, out var conflictExisting,
                replaceable: !existing.IsDirectory && !existing.IsLink &&
                    (OperatingSystem.IsLinux() && _destinationReview is not null
                        ? linuxGuardedReplace : Fs.CanReplaceReviewed(dst)));
            if (d is not (DecisionAction.Skip or DecisionAction.CancelJob) &&
                (!DestinationStillReviewed() || _reviewedRoot is { } reviewedRoot && !SourceStillReviewed(reviewedRoot)))
                return Result.Failed;
            switch (d)
            {
                case DecisionAction.Skip:
                    Job.ItemSkipped();
                    Job.AddBytes(Math.Max(0, info.Size));
                    TransferIssue(IssueSeverity.Info, src, dst, JobsMsg.SkippedDestinationAlreadyHasThisNameText,
                        StepOutcome.Skipped, JobsMsg.NoTransferAttemptedThisItemText, JobsMsg.OriginalKeptText,
                        JobsMsg.ExistingDestinationKeptText, JobsMsg.ConfirmedBeforeTransferText);
                    return Result.Skipped;
                case DecisionAction.Replace:
                    if (existing.IsDirectory && !existing.IsLink) return TypeMismatchFailure(src);
                    replace = true;
                    break;
                case DecisionAction.KeepBothRenameIncoming:
                    if (ApprovedSibling(dst, false, offered, incoming: true) is not { } incomingSibling)
                        return Result.Failed;
                    target = incomingSibling;
                    break;
                case DecisionAction.KeepBothRenameExisting:
                    if (ApprovedSibling(dst, existing.IsDirectory, offered, incoming: false) is not { } existingSibling)
                        return Result.Failed;
                    if (_destinationReview is not null && OperatingSystem.IsWindows()
                        ? !RenameReviewedWindowsExisting(dst, existing, atQuestion, existingSibling)
                        : !RenameExisting(dst, existingSibling, existing, offered, conflictExisting)) return Result.Failed;
                    break;
                default:
                    throw new OperationCanceledException();
            }
        }

        if (replace && (targetReview = ReviewForReplacement(dst, existing!, atQuestion)) is null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, dst, ChangedSinceQuestion, StepOutcome.CanceledBeforeChange);
            return Result.Skipped;
        }

        CheckAdministratorPaths(src, target);

        if (info.IsLink) return CopyLink(src, target, info, replace, target == dst ? expectedTarget : null, targetReview);

        // PI-05: a move that would drop metadata the destination cannot store asks before anything irreversible.
        bool keepSource = false;
        if (Move && PredictMetadataLoss(src, target) is { } loss)
        {
            var d = Job.Ask(new ConfirmRequest(JobsMsg.MovingWouldLoseFileMetadata,
                JobsMsg.MoveWouldLose(loss.Holder, Path.GetFileName(src), loss.System, loss.Lost), src, "metadata-loss",
                [DecisionAction.Proceed, DecisionAction.KeepSource, DecisionAction.Skip, DecisionAction.CancelJob]) { ProceedLabel = JobsMsg.MoveAnyway });
            switch (d.Action)
            {
                case DecisionAction.Proceed:
                    break;
                case DecisionAction.KeepSource:
                    keepSource = true;
                    break;
                case DecisionAction.Skip:
                    Job.ItemSkipped();
                    TransferIssue(IssueSeverity.Info, src, target, JobsMsg.SkippedMovingItWouldHaveLostText,
                        StepOutcome.Skipped, JobsMsg.NoTransferAttemptedThisItemText, JobsMsg.OriginalKeptText,
                        JobsMsg.DestinationUnchangedByThisItemText, JobsMsg.ConfirmedBeforeTransferText);
                    return Result.Skipped;
                default:
                    throw new OperationCanceledException();
            }
        }

        // Where the bytes go: straight to the new name (small, new, and named like its source, so recovery can match
        // it) or to a staged name that is published afterwards.
        var dir = Path.GetDirectoryName(target)!;
        bool direct = expectedTarget is null && !replace && info.Size is >= 0 and < DirectCopyLimit &&
                      string.Equals(Path.GetFileName(target), Path.GetFileName(src), StringComparison.Ordinal);
        string writeTo;
        if (direct)
        {
            RecordFill(src, dir);
            writeTo = target;
        }
        else
        {
            if (!(_destinationReview is not null && OperatingSystem.IsLinux()) && _stagingDirs.Add(dir))
                Journal.StagingDirectory(dir);
            writeTo = Path.Combine(dir, $"{JournalRecovery.StagedPrefix}{Job.ShortId}-{Interlocked.Increment(ref _stagedCounter)}.tmp");
        }
        bool copied = false;
        bool allowDecrypted = false;
        bool decryptedCopyApproved = false;
        IDecryptedCopyReview? pendingReview = null;
        int quietRetries = 0;
        using var artifact = _destinationReview is not null && OperatingSystem.IsLinux()
            ? new LinuxCopyArtifact(Journal, src, target, writeTo, _destinationReview, anonymous: !direct,
                knownFolders: _destinationChildren) : null;
        string? expectedWindowsParent = null;
        if (OperatingSystem.IsWindows() && _destinationReview is { } reviewedWindowsDestination)
        {
            string parent = Path.GetDirectoryName(writeTo)!;
            if (_windowsDestinationChildren.TryGetValue(parent, out var knownParent))
                expectedWindowsParent = knownParent;
            else if (!PathUtil.SafetyComparer.Equals(parent, reviewedWindowsDestination.Directory))
                throw Fault.New<IOException>(JobsMsg.ReviewedResultFolderHasNoNativeText);
        }
        using var windowsArtifact = _destinationReview is not null && OperatingSystem.IsWindows() &&
            Fs is IReviewedCopyDestinationProvider windowsCopies
            ? windowsCopies.PrepareReviewedCopyDestination(_destinationReview, writeTo, expectedWindowsParent,
                (file, created) =>
            {
                string identity = Fs.GetOpenedFileIdentity(file) ??
                    throw Fault.New<IOException>(JobsMsg.WindowsDidNotIdentifyCreatedCopyText);
                Journal.WindowsCopyArtifactCreated(src, target, writeTo, identity, created, info.Size);
                if (_sourceTree is not null) _createdReviewedWindowsTreeArtifact = true;
            }, Journal.RequireRecovery, Job.Token) : null;
        while (!copied)
        {
            // A retry first tries to preserve protection again.
            bool approvedForAttempt = allowDecrypted;
            allowDecrypted = false;
            var approvedReview = pendingReview;
            pendingReview = null;
            long reported = 0;
            var pace = new TransferPace();
            try
            {
                CheckAdministratorPaths(src, writeTo);
                if (!DestinationStillReviewed() || _reviewedRoot is { } reviewedRoot && !SourceStillReviewed(reviewedRoot))
                    return Result.Failed;
                var options = new FileCopyOptions
                {
                    CopyLinkAsLink = !followLink,
                    NoBuffering = info.Size > 256L * 1024 * 1024,
                    DisablePreallocation = direct,
                    AllowDecryptedDestination = approvedForAttempt,
                    // A move deletes the source next: the copy must be on the device first, not in the write cache.
                    FlushDestination = Move || artifact?.Anonymous == true,
                    ReviewedSource = ApprovedCopySource(src),
                    ReviewedDestination = OperatingSystem.IsWindows() ? _destinationReview : null,
                    ReviewedDestinationLease = windowsArtifact,
                    OpenBoundSource = _copySourceDirectory is { } boundSource && artifact is not null
                        ? () => boundSource.OpenFile(src, info) : null,
                    RecordOpenedSource = artifact is null ? null : file => artifact.RecordSource(file, ApprovedCopySource(src)),
                    OpenCreatedArtifact = artifact is null ? null : artifact.Create,
                    RecordCreatedArtifact = artifact is null ? null : artifact.Record,
                };
                CopyProgressCallback progress = (done, total) =>
                {
                    long advanced = done - reported;
                    Job.AddBytes(advanced);
                    Job.AddDataProcessed(advanced);
                    reported = done;
                    if (Job.IsPaused) Job.Checkpoint();
                    Job.Throttle(done, pace);
                    return Job.IsCancellationRequested ? CopyProgressAction.Cancel : CopyProgressAction.Continue;
                };
                using (approvedReview)
                {
                    if (approvedReview is null) Fs.CopyFile(src, writeTo, options, progress, Job.Token);
                    else approvedReview.Copy(options, progress, Job.Token);
                }
                copied = true;
                decryptedCopyApproved = approvedForAttempt;
            }
            catch (OperationCanceledException)
            {
                // Only the copy engine knows whether it created the destination; it owns failed-copy cleanup.
                Job.AddBytes(-reported);
                if (_destinationReview is not null && File.Exists(writeTo)) Journal.RequireRecovery();
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Job.AddBytes(-reported);
                if (windowsArtifact?.Created == true)
                {
                    if (Job.IsCancellationRequested) throw new OperationCanceledException();
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, writeTo,
                        JobsMsg.ReviewedWindowsCopyCreatedOutputButText(ErrorText.Describe(ex)),
                        StepOutcome.Uncertain);
                    return Result.Failed;
                }
                if (artifact?.Created == true)
                {
                    if (Job.IsCancellationRequested) throw new OperationCanceledException();
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, target, artifact.Anonymous
                        ? JobsMsg.CopyCouldNotFinishItsUnnamedText
                        : JobsMsg.CopyCouldNotFinishItsArtifactText,
                        artifact.Anonymous ? StepOutcome.Failed : StepOutcome.Uncertain);
                    return Result.Failed;
                }
                if (Job.IsCancellationRequested) throw new OperationCanceledException();
                var cls = ErrorText.Classify(ex);
                if (windowsArtifact is not null && File.Exists(writeTo))
                {
                    // CopyFile2 can fail after naming an output but before its first stream callback. There is no
                    // creation receipt for that object, so neither retry nor a conflict answer may adopt it.
                    Journal.RequireRecovery();
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, writeTo,
                        JobsMsg.ReviewedCopyOutputExistsWithoutRecordedText(ErrorText.Describe(ex)),
                        StepOutcome.Uncertain);
                    return Result.Failed;
                }
                if (cls == ErrorClass.Sharing && quietRetries < 3)
                {
                    // Antivirus scans and indexers hold new files briefly: retry quietly before asking.
                    quietRetries++;
                    Job.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250 * quietRetries));
                    continue;
                }
                if (cls == ErrorClass.Exists && direct && firstAttempt)
                {
                    // Another program created the name meanwhile: treat it as the conflict it is (once; a name that
                    // exists but cannot be inspected gets the ordinary question below).
                    return CopyFileItem(src, dst, info, firstAttempt: false, expectedTarget: expectedTarget, followLink: followLink);
                }
                if (cls == ErrorClass.Encryption && !approvedForAttempt)
                {
                    IDecryptedCopyReview? review = null;
                    try
                    {
                        if (Fs is IDecryptedCopyReviewProvider native)
                            review = native.PrepareDecryptedCopy(src, writeTo, followLink, Job.Token);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Job.ItemFailed();
                        TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.CannotReviewDecryptedCopyDetailText(ErrorText.ForPeople(error)),
                            StepOutcome.Failed, JobsMsg.NoDecryptedCopyAttemptedText, JobsMsg.OriginalKeptText,
                            JobsMsg.NoDecryptedOutputProducedText, JobsMsg.ActualInputOutputCouldNotBoundText);
                        return Result.Failed;
                    }
                    Decision d;
                    try
                    {
                        d = Job.Ask(new ConfirmRequest(JobsMsg.CopyWithoutEfsTitle, Fmt.Lines(
                                JobsMsg.CopyWithoutEfsText(PathValue.Local(src), PathValue.Local(target)),
                                direct ? null : JobsMsg.CopyWithoutEfsTemporaryText(PathValue.Local(writeTo)),
                                IsSparseWindowsFile(info) ? JobsMsg.CopyWithoutEfsSparseText : null,
                                Move ? JobsMsg.CopyWithoutEfsMoveText : null),
                            src, "decrypt", [DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob])
                        {
                            ProceedLabel = JobsMsg.CopyDecrypted,
                            OffersApplyToAll = false,
                        });
                        if (d.Action == DecisionAction.Proceed)
                        {
                            allowDecrypted = true;
                            pendingReview = review;
                            review = null;
                            continue;
                        }
                    }
                    finally { review?.Dispose(); }
                    if (d.Action != DecisionAction.Skip) throw new OperationCanceledException();
                    Job.ItemSkipped();
                    TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.SkippedItEncryptedDestinationCannotKeepText,
                        StepOutcome.Skipped, JobsMsg.NoTransferAttemptedThisItemText, JobsMsg.OriginalKeptText,
                        JobsMsg.DestinationUnchangedByThisItemText, JobsMsg.ConfirmedBeforeTransferText);
                    return Result.Skipped;
                }
                var decision = Job.Ask(new ErrorRequest(JobsMsg.CouldNotCopyFile, $"{Path.GetFileName(src)}: {ErrorText.Describe(ex)}", src, true, cls.Token()));
                if (decision.Action == DecisionAction.Retry) continue;
                if (decision.Action == DecisionAction.Skip)
                {
                    Job.ItemFailed();
                    TransferIssue(IssueSeverity.Error, src, target, JobsMsg.NotCopiedText(ErrorText.Describe(ex)),
                        StepOutcome.Failed, JobsMsg.CopyFailedNoPublishedCopyConfirmedText, JobsMsg.OriginalKeptText,
                        JobsMsg.TargetStateNotConfirmedInspectBeforeText, JobsMsg.FailureReportedByCopyOperationText, cls.Token());
                    return Result.Failed;
                }
                throw new OperationCanceledException();
            }
        }
        // A reviewed copy must still own its direct name or hold its unnamed stage before publication.
        if (artifact is not null && !artifact.IsNamedAt(writeTo)) return RefuseChangedCopyArtifact(writeTo);
        if (windowsArtifact is not null && !windowsArtifact.IsNamedAt(writeTo)) return RefuseChangedCopyArtifact(writeTo);
        if (artifact is not null && (!artifact.SourceStillOpened() ||
            _copySourceDirectory is not null && !_copySourceDirectory.RootStillNamed()))
        {
            if (!artifact.Anonymous) Journal.RequireRecovery();
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src,
                JobsMsg.OpenedCopySourceItsReviewedFolderText,
                artifact.Anonymous ? StepOutcome.Failed : StepOutcome.Uncertain);
            return Result.Failed;
        }
        var writtenInfo = artifact?.Anonymous == true ? null : Fs.TryGetInfo(writeTo);
        long? writtenSize = artifact?.Anonymous == true ? artifact.Size : windowsArtifact is not null
            ? windowsArtifact.Size : writtenInfo?.Size;
        if (writtenSize is null || writtenSize != info.Size && info.Size >= 0)
        {
            if (artifact?.Anonymous != true) TryDeleteStaged(writeTo);
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.CopyHasDifferentSizeThanSourceText, StepOutcome.Failed);
            return Result.Failed;
        }
        if (!CopiedItemStillReviewed(src, writeTo, artifact)) return Result.Failed;
        if (Options.Verify == VerifyMode.ReadBack && !ContentEqual(src, writeTo, info.Size, artifact))
        {
            if (artifact?.Anonymous != true) TryDeleteStaged(writeTo);
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.ReadBackVerificationFoundDifferentContentText, StepOutcome.Failed);
            return Result.Failed;
        }
        if (artifact is null) PreserveOrigin(src, writeTo, target);
        if (artifact is null && !Fs.CopyPreservesMetadata && Options.PreserveAttributes)
            TrySetAttributes(writeTo, info.Attributes & ~FileAttributes.ReadOnly);
        if (windowsArtifact is not null && !windowsArtifact.IsNamedAt(writeTo)) return RefuseChangedCopyArtifact(writeTo);

        string? retainedTargetPath = null;
        if (!direct)
        {
            // An unnamed Linux stage is held by its descriptor. The durable creation receipt identifies it, but
            // there is no staged pathname for recovery to inspect after the process has closed that descriptor.
            int step = Journal.Intent(replace ? "replace" : "publish", src, target,
                artifact?.Anonymous == true ? null : writeTo, durable: replace || windowsArtifact is not null);
            bool refused = false, retained = false, artifactChanged = false;
            LocalizedText? refusal = null;
            bool published = TryIo(target, replace ? JobsMsg.CouldNotReplaceItemText : JobsMsg.CouldNotPublishCopyText, () =>
            {
                CheckAdministratorPaths(writeTo, target);
                if (!DestinationStillReviewed() || _reviewedRoot is { } reviewedRoot && !SourceStillReviewed(reviewedRoot) ||
                    _copySourceDirectory is not null && !_copySourceDirectory.RootStillNamed())
                {
                    refused = true;
                    refusal = JobsMsg.ApprovedSourceDestinationFolderChangedText;
                    return;
                }
                // The target may change while copying or while a failed publication waits for Retry.
                // This is a fresh metadata/type check, not an atomic filesystem compare-and-replace.
                if (expectedTarget is { } baseline && target == dst && !TargetStillCompared(target, baseline))
                {
                    refused = true;
                    return;
                }
                if (artifact is not null && !artifact.IsNamedAt(writeTo))
                {
                    artifactChanged = true;
                    return;
                }
                if (windowsArtifact is not null && !windowsArtifact.IsNamedAt(writeTo))
                {
                    artifactChanged = true;
                    return;
                }
                if (replace)
                {
                    // It binds the reviewed identity and bytes (or length and time) through its own held handle.
                    var bound = artifact is not null && OperatingSystem.IsLinux()
                        ? artifact.PublishReplace(target, targetReview, step, Job.Token)
                        : ReplaceReviewed(writeTo, target, targetReview, step,
                            windowsArtifact is { Identity: { } incomingIdentity }
                                ? new ReviewedMoveBinding(incomingIdentity, windowsArtifact.ParentIdentity,
                                    windowsArtifact.ParentIdentity) : null);
                    // Held open by another program: asked as in use, and Retry tries the same replacement again.
                    if (bound.InUse is { } busy) throw busy;
                    if (!bound.Published)
                    {
                        refused = true;
                        refusal = bound.Reason;
                        retained = bound.RetainedPath is not null;
                        if (bound.RetainedPath is not null)
                            Issue(IssueSeverity.Warning, bound.RetainedPath,
                                artifact is null ? JobsMsg.OriginalDestinationRemainsAtThisRecoveryText :
                                    JobsMsg.RetiredDestinationMayAtThisRecoveryText,
                                StepOutcome.PartiallyApplied);
                    }
                    else if (bound.RetainedPath is not null)
                        retainedTargetPath = ReportRetained(bound, JobsMsg.ReplacedDestinationRemainsAtThisRecoveryText, target);
                    return;
                }
                if (artifact is not null) artifact.PublishNoReplace(target);
                else if (windowsArtifact is { Identity: { } identity })
                {
                    var moved = Fs.MoveIdentifiedReviewed(writeTo, target, identity,
                        windowsArtifact.ParentIdentity, windowsArtifact.ParentIdentity, Job.Token);
                    if (moved is not { Moved: true })
                    {
                        refused = true;
                        refusal = moved?.Reason ?? JobsMsg.CopiedFileCouldNotPublishedByText;
                    }
                }
                else Fs.Move(writeTo, target, replaceExisting: false, writeThrough: Move);
            });
            if (artifactChanged)
            {
                Journal.Done(step, StepOutcome.CanceledBeforeChange);
                return RefuseChangedCopyArtifact(writeTo);
            }
            if (!published || refused)
            {
                if (artifact?.Anonymous != true) TryDeleteStaged(writeTo);
                // Moved aside and unable to return to its name, the original is a partial change, never one canceled
                // before any, and the item failed (review finding W9 of f134ba37).
                var unpublished = artifact?.Published == true || artifact?.ReplacementTouchedNamespace == true ? StepOutcome.Uncertain :
                    retained ? StepOutcome.PartiallyApplied : StepOutcome.CanceledBeforeChange;
                if (unpublished == StepOutcome.Uncertain) Journal.RequireRecovery();
                Journal.Done(step, unpublished);
                if (refused)
                    Issue(IssueSeverity.Warning, target, JobsMsg.NotReplacedText(refusal ?? JobsMsg.ReviewedDestinationChangedText), unpublished);
                if (refused && !retained && artifact?.Published != true && artifact?.ReplacementTouchedNamespace != true)
                {
                    Job.ItemSkipped();
                    return Result.Skipped;
                }
                Job.ItemFailed();
                return Result.Failed;
            }
            if (artifact is not null && !artifact.IsNamedAt(target))
            {
                Journal.Done(step, StepOutcome.Uncertain);
                return RefuseChangedCopyArtifact(target);
            }
            if (windowsArtifact is not null && !windowsArtifact.IsNamedAt(target))
            {
                Journal.Done(step, StepOutcome.Uncertain);
                return RefuseChangedCopyArtifact(target);
            }
            if (artifact is not null)
            {
                bool rootCurrent = DestinationStillReviewed();
                bool parentCurrent = artifact.ParentStillNamed();
                bool sourceCurrent = _copySourceDirectory?.RootStillNamed() != false;
                if (!rootCurrent || !parentCurrent || !sourceCurrent)
                {
                    Journal.Done(step, StepOutcome.Uncertain);
                    Journal.RequireRecovery();
                    if (!parentCurrent)
                    {
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, target,
                            JobsMsg.CopysDestinationFolderChangedAfterPublicationText,
                            StepOutcome.Uncertain);
                    }
                    if (!sourceCurrent)
                    {
                        Job.ItemFailed();
                        Issue(IssueSeverity.Error, src,
                            JobsMsg.SourceFolderChangedAfterPublicationReviewText,
                            StepOutcome.Uncertain);
                    }
                    return Result.Failed;
                }
            }
            if (windowsArtifact is not null && !windowsArtifact.ParentStillNamed())
            {
                Journal.Done(step, StepOutcome.Uncertain);
                return RefuseChangedCopyArtifact(target);
            }
            Journal.Done(step, StepOutcome.Committed);
        }
        else if (artifact is not null)
        {
            if (!DestinationStillReviewed() || _reviewedRoot is { } reviewed && !SourceStillReviewed(reviewed))
                return Result.Failed;
            if (_copySourceDirectory is not null && !_copySourceDirectory.RootStillNamed())
            {
                Journal.RequireRecovery();
                Job.ItemFailed();
                Issue(IssueSeverity.Error, src, JobsMsg.SourceFolderChangedAfterItsDirectText,
                    StepOutcome.Uncertain);
                return Result.Failed;
            }
            if (!artifact.ParentStillNamed()) return RefuseChangedCopyArtifact(target);
            if (!artifact.IsNamedAt(target)) return RefuseChangedCopyArtifact(target);
        }
        else if (windowsArtifact is not null &&
            (!DestinationStillReviewed() || !windowsArtifact.ParentStillNamed() ||
             !windowsArtifact.IsNamedAt(target))) return RefuseChangedCopyArtifact(target);
        artifact?.Confirm();
        windowsArtifact?.Confirm();
        if (artifact is null && !Fs.CopyPreservesMetadata && Options.PreserveAttributes &&
            (info.Attributes & FileAttributes.ReadOnly) != 0) TrySetAttributes(target, info.Attributes);
        if (IsSparseWindowsFile(info)) ReportSparseCopy(src, target, direct ? writtenInfo : Fs.TryGetInfo(target));
        if (decryptedCopyApproved && writtenInfo is not null && !writtenInfo.Attributes.HasFlag(FileAttributes.Encrypted))
            Issue(IssueSeverity.Warning, src, JobsMsg.CopiedDecryptedWithApprovalText, StepOutcome.Committed);
        if (!Move)
        {
            Job.ItemDone();
            return Result.Committed;
        }
        Job.RecordUndoRemainder(target, JobsMsg.ThisCopyThenDeleteMoveRouteText);
        if (replace)
            Job.RecordUndoRemainder(retainedTargetPath ?? target, retainedTargetPath is null
                ? JobsMsg.OverwrittenDestinationContentsNotRetainedText
                : JobsMsg.UndoDoesNotRestoreOriginalDestinationText);
        if (keepSource)
        {
            Job.ItemSkipped();
            TransferIssue(IssueSeverity.Info, src, target, JobsMsg.CopiedOriginalKeptBecauseDestinationCannotText,
                StepOutcome.Skipped, JobsMsg.CopyPublishedSourceRemovalNotAttemptedText, JobsMsg.OriginalKeptText,
                JobsMsg.CopyPublishedText, JobsMsg.ObservedAtPublicationLaterExternalChangesText);
            return Result.Skipped;
        }
        if (followLink)
        {
            // The approved operation copied contents through a link. Keep both the link and its referent: the
            // ordinary-file move checks cannot prove either may be removed after following it.
            Job.ItemSkipped();
            TransferIssue(IssueSeverity.Info, src, target, JobsMsg.CopiedLinksContentsSourceLinkItsText,
                StepOutcome.Skipped, JobsMsg.LinkContentsCopiedSourceRemovalNotText, JobsMsg.LinkReferentKeptText,
                JobsMsg.CopyPublishedText, JobsMsg.ObservedAtPublicationLaterExternalChangesText);
            return Result.Skipped;
        }
        return DeleteMovedSource(src, target, info, decryptedCopyApproved);
    }

    private Result RefuseChangedCopyArtifact(string path)
    {
        var message = JobsMsg.CopyArtifactChangedCouldNotConfirmedText;
        Journal.RequireRecovery();
        Journal.Note(message.ToEnglish() + " " + path);
        Job.ItemFailed();
        Issue(IssueSeverity.Error, path, message, StepOutcome.Uncertain);
        return Result.Failed;
    }

    /// <summary>
    /// The common case of a small copy to a free name, without probing the destination first: the engine's
    /// fail-if-exists flag detects a conflict. Any failure returns null, and the careful path (conflict prompts,
    /// retries, explanations) runs from the start. Moves never take this path: they may need the metadata question.
    /// </summary>
    private Result? TryFastDirectCopy(string src, string dst, FileSystemItemInfo info, bool followLink)
    {
        // A reviewed transfer needs its source and destination evidence in the careful path. The fast path does not
        // pass the reviewed source to CopyFile2, and Linux additionally needs a durable created-artifact receipt.
        if (_destinationReview is not null || _reviewedRoot is not null) return null;
        if (Move || info.IsLink || info.Size is < 0 or >= DirectCopyLimit || Options.Verify != VerifyMode.Native) return null;
        if (!string.Equals(Path.GetFileName(dst), Path.GetFileName(src), StringComparison.Ordinal)) return null; // recovery pairs by name
        if (!Fs.CopyPreservesMetadata || !Volume(dst).SupportsNamedStreams) return null;
        RecordFill(src, Path.GetDirectoryName(dst)!);
        long reported = 0;
        var pace = new TransferPace();
        try
        {
            Fs.CopyFile(src, dst, new FileCopyOptions { CopyLinkAsLink = !followLink, DisablePreallocation = true }, (done, total) =>
            {
                long advanced = done - reported;
                Job.AddBytes(advanced);
                Job.AddDataProcessed(advanced);
                reported = done;
                if (Job.IsPaused) Job.Checkpoint();
                Job.Throttle(done, pace);
                return Job.IsCancellationRequested ? CopyProgressAction.Cancel : CopyProgressAction.Continue;
            }, Job.Token);
        }
        catch (OperationCanceledException)
        {
            Job.AddBytes(-reported);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Job.AddBytes(-reported);
            if (Job.IsCancellationRequested) throw new OperationCanceledException();
            return null;
        }
        var written = Fs.TryGetInfo(dst);
        if (written is null || written.Size != info.Size)
        {
            TryDeleteStaged(dst);
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, JobsMsg.CopyHasDifferentSizeThanSourceItText, StepOutcome.Failed);
            return Result.Failed;
        }
        if (!CopiedItemStillReviewed(src, dst)) return Result.Failed;
        if (IsSparseWindowsFile(info)) ReportSparseCopy(src, dst, written);
        Job.ItemDone();
        return Result.Committed;
    }

    private static bool IsSparseWindowsFile(FileSystemItemInfo info) => OperatingSystem.IsWindows() &&
        info.Size > 0 && !info.IsDirectory && !info.IsLink && info.Attributes.HasFlag(FileAttributes.SparseFile);

    private void ReportSparseCopy(string source, string target, FileSystemItemInfo? output)
    {
        if (output is { IsDirectory: false, IsLink: false } && !output.Attributes.HasFlag(FileAttributes.SparseFile))
            TransferIssue(IssueSeverity.Warning, source, target, JobsMsg.DestinationCopyLostSparseFileAttributeText,
                StepOutcome.Committed, JobsMsg.CopyPublishedText, Move ? JobsMsg.SourceRemovalCheckedSeparatelyText : JobsMsg.OriginalKeptText,
                JobsMsg.CopyPublishedWithoutSparseFileAttributeText, JobsMsg.BasedObservedFileAttributesText);
    }

    /// <summary>Metadata a move to <paramref name="target"/> would lose, and what cannot store it, or null (plan §8.1, PI-05).</summary>
    private (DestinationHolder Holder, string System, LocalizedText Lost)? PredictMetadataLoss(string src, string target)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var vol = Volume(target);
        if (vol.SupportsNamedStreams) return null;
        var streams = Fs.GetAlternateStreams(src);
        if (streams.Count == 0) return null;
        static bool IsZone(string s) => s.Equals("Zone.Identifier", StringComparison.OrdinalIgnoreCase);
        var parts = new List<LocalizedText>();
        if (streams.Any(IsZone)) parts.Add(JobsMsg.LostDownloadOriginText);
        var others = streams.Where(s => !IsZone(s)).ToList();
        if (others.Count > 0) parts.Add(LostStreams(others));
        var (holder, system) = Holder(vol);
        return (holder, system, Fmt.List(parts, ListKind.Or));
    }

    /// <summary>The streams that a destination cannot store: one by its name, several by their number and the first names.</summary>
    private static LocalizedText LostStreams(IReadOnlyList<string> names) => names.Count == 1
        ? JobsMsg.LostStreamText(names[0])
        : JobsMsg.LostStreamsText(names.Count, Fmt.ListOfNames(names, names.Count > 3 ? ListKind.And : ListKind.Plain, 3, names.Count - 3));

    /// <summary>What holds the destination, for messages: a share, or the file system by its name where one is known.</summary>
    private static (DestinationHolder Kind, string System) Holder(VolumeInfo vol) =>
        vol.IsRemote ? (DestinationHolder.NetworkShare, string.Empty)
        : vol.FileSystem is { } system ? (DestinationHolder.FileSystem, system)
        : (DestinationHolder.Destination, string.Empty);

    private Result DeleteMovedSource(string src, string target, FileSystemItemInfo before, bool decryptedCopyApproved)
    {
        // Revalidate: a source that changed while it was copied is kept (plan §9.2).
        var now = Fs.TryGetInfo(src);
        if (now is null)
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.CopyPublishedButSourceHadAlreadyText,
                StepOutcome.Uncertain, JobsMsg.CopyPublishedSourceDisappearanceObservedText, JobsMsg.NotPresentWhenCheckedText,
                JobsMsg.CopyPublishedText, JobsMsg.WhoRemovedSourceLaterTargetStateText);
            Job.ItemDone();
            return Result.Committed;
        }
        // The only irreversible step of a move: the published copy must be another file than the source, never the
        // source itself reached through a link.
        if (Fs.GetFileIdentity(src) is { } source && source == Fs.GetFileIdentity(target))
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.NotDeletedDestinationTurnedOutToText,
                StepOutcome.PartiallyApplied, JobsMsg.SourceDeletionRefusedAfterPublicationText, JobsMsg.OriginalKeptText,
                JobsMsg.TargetPathAliasesOriginalText, JobsMsg.ConfirmedByFileIdentityAtDeletionText);
            Job.ItemDone();
            return Result.Failed;
        }
        if (now.Size != before.Size || now.ModifiedUtc != before.ModifiedUtc)
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.CopiedButSourceChangedDuringCopyText,
                StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionRefusedText, JobsMsg.ChangedOriginalKeptText,
                JobsMsg.CopyPublishedText, JobsMsg.BothPathsObservedAtDeletionCheckText);
            Job.ItemDone();
            return Result.Failed;
        }
        // The copy must still be there, whole, when its source goes: an antivirus quarantine or a sync client can take a
        // new file away at once, and the source would then be the only copy (release plan DPI P01).
        if (Fs.TryGetInfo(target) is not { IsDirectory: false } copy || copy.Size != now.Size)
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.NotDeletedCopyNoLongerAtText,
                StepOutcome.PartiallyApplied, JobsMsg.PublicationOccurredSourceDeletionRefusedText, JobsMsg.OriginalKeptText,
                JobsMsg.PublishedCopyNoLongerMatchedText, JobsMsg.TargetStateObservedAtDeletionCheckText);
            Job.ItemDone();
            return Result.Failed;
        }
        // Size and time can be preserved by a writer. Before the irreversible step, read both complete files again,
        // including when read-back verification already passed before publication. This is still a path check, not an
        // atomic native-handle guarantee: later changes and aliases require separate native qualification.
        // A reviewed Linux transfer removes the source only while its name still binds the object that was compared,
        // and a reviewed root only while that object is the one the review approved.
        bool boundSource = (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && _destinationReview is not null;
        string? sourceIdentity = boundSource ? Fs.GetFileIdentity(src) : null;
        if (boundSource && (sourceIdentity is null || ReviewedMoveIdentity(src) is { } approved && approved != sourceIdentity))
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.NotDeletedSourceNoLongerReviewedText,
                StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionRefusedText, JobsMsg.OriginalKeptText,
                JobsMsg.SourceIdentityChangedText, JobsMsg.ObservedAtDeletionCheckText);
            Job.ItemDone();
            return Result.Failed;
        }
        bool matching = false;
        bool requireEfs = !decryptedCopyApproved && (IsEfsProtected(before) || IsEfsProtected(now));
        bool protectionVerified = !requireEfs;
        try
        {
            if (!now.IsDirectory && !now.IsLink && (now.Attributes & FileAttributes.ReparsePoint) == 0 &&
                !copy.IsLink && (copy.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                Job.Checkpoint();
                long planned = 2 * Math.Max(0, now.Size), started = Job.VerifyBytesDone;
                Job.AddVerifyTotal(planned, currentItem: true);
                try { matching = ContentEqual(src, target, now.Size); }
                finally
                {
                    // Refused reads are no longer pending work; only bytes actually read belong to this added check.
                    Job.AddVerifyTotal(Job.VerifyBytesDone - started - planned, currentItem: true);
                }
                var after = Fs.TryGetInfo(src); var copyAfter = Fs.TryGetInfo(target);
                matching &= after is { IsDirectory: false, IsLink: false } && after.Size == now.Size && after.ModifiedUtc == now.ModifiedUtc &&
                    (after.Attributes & FileAttributes.ReparsePoint) == 0 && copyAfter is { IsDirectory: false, IsLink: false } &&
                    copyAfter.Size == copy.Size && copyAfter.ModifiedUtc == copy.ModifiedUtc && (copyAfter.Attributes & FileAttributes.ReparsePoint) == 0;
                matching &= !boundSource || Fs.GetFileIdentity(src) == sourceIdentity;
                requireEfs |= !decryptedCopyApproved && after is not null && IsEfsProtected(after);
                protectionVerified = !requireEfs || copyAfter is not null && IsEfsProtected(copyAfter);
                if (after is not null) now = after;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        if (!protectionVerified)
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.PublishedCopyCouldNotVerifiedAsText,
                StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionRefusedText, JobsMsg.OriginalKeptText,
                JobsMsg.EfsProtectionNotVerifiedText, JobsMsg.NoApprovalToLoseEfsProtectionText);
            Job.ItemDone();
            return Result.Failed;
        }
        if (!matching)
        {
            TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.NotDeletedSourcePublishedCopyChangedText,
                StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionRefusedText, JobsMsg.OriginalKeptText,
                JobsMsg.PublishedCopyMayRemainText, JobsMsg.CompleteEqualityCouldNotEstablishedText);
            Job.ItemDone();
            return Result.Failed;
        }
        int step = Journal.Intent("delete-source", src);
        if (boundSource)
        {
            var removed = Fs.DeleteIdentifiedFile(src, sourceIdentity!, Job.Token);
            bool deleted = removed is { Deleted: true };
            Journal.Done(step, deleted ? StepOutcome.Committed : StepOutcome.CanceledBeforeChange);
            if (!deleted) TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.CopiedButSourceNotDeletedText(removed?.Reason ?? JobsMsg.CannotBindDeletionToSourceText),
                StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionRefusedText, JobsMsg.OriginalKeptText,
                JobsMsg.CopyPublishedText, JobsMsg.ObservedAtIdentityBoundDeletionText);
            Job.ItemDone();
            return deleted ? Result.Committed : Result.Failed;
        }
        bool ok = TryIo(src, JobsMsg.CouldNotDeleteMovedSourceText, () =>
        {
            if (requireEfs && (Fs.TryGetInfo(target) is not { IsDirectory: false, IsLink: false } protectedCopy || !IsEfsProtected(protectedCopy)))
                throw Fault.New<IOException>(JobsMsg.PublishedCopyCouldNoLongerVerifiedText);
            if (now.IsReadOnly) Fs.SetAttributes(src, now.Attributes & ~FileAttributes.ReadOnly);
            Fs.DeleteFile(src);
        });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (!ok) TransferIssue(IssueSeverity.Warning, src, target, JobsMsg.ItemCopiedButSourceCouldNotText,
            StepOutcome.PartiallyApplied, JobsMsg.CopyPublishedSourceDeletionFailedText, JobsMsg.OriginalKeptText,
            JobsMsg.CopyPublishedText, JobsMsg.ObservedAfterFailedDeletionAttemptText);
        Job.ItemDone();
        return ok ? Result.Committed : Result.Failed;
    }

    private Result CopyLink(string src, string target, FileSystemItemInfo info, bool replace, (long Size, long ModifiedTicks)? expectedTarget,
        FileTreeReview? targetReview)
    {
        // A replaced item goes only once its replacement exists: the new link is made under a staged name first.
        string linkAt = target;
        bool staged = replace || expectedTarget is not null;
        if (staged)
        {
            var dir = Path.GetDirectoryName(target)!;
            if (_stagingDirs.Add(dir)) Journal.StagingDirectory(dir);
            linkAt = Path.Combine(dir, $"{JournalRecovery.StagedPrefix}{Job.ShortId}-{Interlocked.Increment(ref _stagedCounter)}.tmp");
        }
        if (Fs.TryCopyLink(src, linkAt, info.IsDirectory, out var error))
        {
            if (staged && PublishLink(src, linkAt, target, info.IsDirectory, expectedTarget, targetReview) is { } result && result != Result.Committed) return result;
            if (Move)
            {
                Job.RecordUndoRemainder(target, JobsMsg.ThisCopiedLinkHasNoRecordedText);
                if (replace) Job.RecordUndoRemainder(target, JobsMsg.ReplacedDestinationEntryNotRetainedText);
                DeleteLinkSource(src, info);
            }
            Job.ItemDone();
            return Result.Committed;
        }
        // Never follow a link silently (plan §8.1): ask.
        var actions = new List<DecisionAction> { DecisionAction.Skip, DecisionAction.FollowLink };
        if (info.IsDirectory && OperatingSystem.IsWindows()) actions.Add(DecisionAction.CreateJunction);
        actions.Add(DecisionAction.CancelJob);
        var reason = error ?? JobsMsg.SystemGaveNoReasonText;
        var d = Job.Ask(new ConfirmRequest(JobsMsg.LinkNotCopiedTitle, Fmt.Sentences(
                info.LinkTarget is { } leadsTo ? JobsMsg.NameIsLinkToText(Path.GetFileName(src), PathValue.Local(leadsTo))
                    : JobsMsg.NameIsLinkText(Path.GetFileName(src)),
                JobsMsg.LinkNotRecreatedText(reason)),
            src, "link", actions));
        switch (d.Action)
        {
            case DecisionAction.FollowLink:
                if (info.IsDirectory)
                {
                    var directoryInfo = info with { IsLink = false, Attributes = info.Attributes & ~FileAttributes.ReparsePoint };
                    return CopyDirectory(src, target, directoryInfo);
                }
                // Link metadata describes the link itself. The selected fallback copies the referent's bytes,
                // while keeping the original source path so a move never deletes the resolved referent.
                try
                {
                    string? resolved = Fs.GetFinalPath(src) ?? new FileInfo(src).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                    if (resolved is null || Fs.TryGetInfo(resolved) is not { IsDirectory: false, IsLink: false } targetInfo)
                        throw Fault.New<IOException>(JobsMsg.LinksTargetCouldNotReadAsText);
                    return CopyFileItem(src, target, targetInfo with { Path = src }, expectedTarget: expectedTarget, followLink: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    Job.ItemFailed();
                    Issue(IssueSeverity.Error, src, JobsMsg.LinksContentsNotCopiedDetailText(ErrorText.Describe(ex)), StepOutcome.Failed);
                    return Result.Failed;
                }
            case DecisionAction.CreateJunction when info.LinkTarget is not null:
                if (TryIo(linkAt, JobsMsg.CouldNotCreateJunctionText, () => Junctions.Create(linkAt, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(src)!, info.LinkTarget)))))
                {
                    if (staged && PublishLink(src, linkAt, target, isDirectory: true, expectedTarget, targetReview) is { } result && result != Result.Committed) return result;
                    if (Move)
                    {
                        Job.RecordUndoRemainder(target, JobsMsg.ThisCreatedJunctionHasNoRecordedText);
                        if (replace) Job.RecordUndoRemainder(target, JobsMsg.ReplacedDestinationEntryNotRetainedText);
                        DeleteLinkSource(src, info);
                    }
                    Job.ItemDone();
                    return Result.Committed;
                }
                return Result.Failed;
            case DecisionAction.Skip:
                Job.ItemSkipped();
                Issue(IssueSeverity.Info, src, JobsMsg.LinkSkippedText(reason), StepOutcome.Skipped);
                return Result.Skipped;
            default:
                throw new OperationCanceledException();
        }
    }

    /// <summary>Puts a staged link in the place of the item it replaces; if that fails, the staged link goes and the item stays.</summary>
    private Result PublishLink(string src, string staged, string target, bool isDirectory, (long Size, long ModifiedTicks)? expectedTarget,
        FileTreeReview? targetReview)
    {
        int step = Journal.Intent("replace", src, target, staged);
        bool refused = false, retained = false;
        bool ok = TryIo(target, JobsMsg.CouldNotReplaceItemText, () =>
        {
            // Link creation and a publication retry may outlive the comparison's initial target check.
            if (expectedTarget is { } baseline && !TargetStillCompared(target, baseline))
            {
                refused = true;
                return;
            }
            // It binds the reviewed identity and bytes (or length and time) through its own held handle.
            if (targetReview is null)
            {
                refused = true;
                return;
            }
            var bound = ReplaceReviewed(staged, target, targetReview, step);
            if (bound.InUse is { } busy) throw busy;
            if (!bound.Published)
            {
                refused = true;
                retained = bound.RetainedPath is not null;
                Issue(IssueSeverity.Warning, target, JobsMsg.NotReplacedText(bound.Reason ?? JobsMsg.ReviewedDestinationChangedText),
                    retained ? StepOutcome.PartiallyApplied : StepOutcome.CanceledBeforeChange);
                if (bound.RetainedPath is not null)
                    Issue(IssueSeverity.Warning, bound.RetainedPath,
                        JobsMsg.OriginalDestinationRemainsAtThisRecoveryText, StepOutcome.PartiallyApplied);
            }
            else ReportRetained(bound, JobsMsg.ReplacedDestinationRemainsAtThisRecoveryText, target);
        });
        ok &= !refused;
        // Moved aside and unable to return to its name, the original is a partial change (review finding W9 of f134ba37).
        Journal.Done(step, ok ? StepOutcome.Committed : retained ? StepOutcome.PartiallyApplied : StepOutcome.CanceledBeforeChange);
        if (ok) return Result.Committed;
        try
        {
            if (isDirectory) Fs.DeleteDirectory(staged);
            else Fs.DeleteFile(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Issue(IssueSeverity.Warning, staged, JobsMsg.TemporaryLinkCouldNotRemovedItText, StepOutcome.PartiallyApplied);
        }
        if (refused && !retained) { Job.ItemSkipped(); return Result.Skipped; }
        Job.ItemFailed();
        return Result.Failed;
    }

    private void DeleteLinkSource(string src, FileSystemItemInfo info)
    {
        int step = Journal.Intent("delete-source-link", src);
        bool ok = TryIo(src, JobsMsg.CouldNotRemoveMovedLinkText, () =>
        {
            if (info.IsDirectory) Fs.DeleteDirectory(src);
            else Fs.DeleteFile(src);
        });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
    }

    private Result TypeMismatchFailure(string src)
    {
        Job.ItemFailed();
        Issue(IssueSeverity.Error, src, JobsMsg.FileFolderCannotReplaceEachOtherText, StepOutcome.Failed);
        return Result.Failed;
    }

    /// <param name="replaceable">False where the existing item must not be replaced (a folder, or a folder link that
    /// a merge would write through): the question then offers only skipping and keeping both.</param>
    /// <param name="atQuestion">The destination's review where a question offering Replace was shown; null otherwise.</param>
    private DecisionAction ResolveConflict(string src, string dst, FileSystemItemInfo incoming, FileSystemItemInfo existing,
        out QuestionReview? atQuestion, out ConflictRequest? offered, out SourcePathReview? conflictExisting,
        bool replaceable = true)
    {
        atQuestion = null;
        offered = null;
        conflictExisting = null;
        bool efs = IsEfsProtected(existing);
        replaceable &= !efs;
        bool typeMismatch = incoming.IsDirectory != existing.IsDirectory;
        bool same = SameItem(src, dst);
        bool newer = IsIncomingNewer(src, dst, incoming, existing);
        var policy = Options.Conflicts;
        if (!typeMismatch && !same && (replaceable || policy is not (ConflictPolicy.Replace or ConflictPolicy.ReplaceIfNewer)))
        {
            switch (policy)
            {
                case ConflictPolicy.Skip: return DecisionAction.Skip;
                case ConflictPolicy.Replace: return DecisionAction.Replace;
                case ConflictPolicy.ReplaceIfNewer: return newer ? DecisionAction.Replace : DecisionAction.Skip;
                case ConflictPolicy.KeepBothRenameIncoming: return DecisionAction.KeepBothRenameIncoming;
                case ConflictPolicy.KeepBothRenameExisting: return DecisionAction.KeepBothRenameExisting;
            }
        }
        if (same && policy is ConflictPolicy.KeepBothRenameIncoming) return DecisionAction.KeepBothRenameIncoming;
        var request = new ConflictRequest(
            same ? JobsMsg.CopyingItemOntoItself : typeMismatch ? JobsMsg.FileFolderHaveSameName :
                efs ? JobsMsg.DestinationUsesWindowsEfs : JobsMsg.ItemWithThisNameAlreadyExists,
            Path.GetFileName(dst), incoming, existing, src, dst,
            CanReplace: !typeMismatch && !same && replaceable, SameItem: same, TypeMismatch: typeMismatch, IncomingIsNewer: newer,
            SuggestedIncomingName: Path.GetFileName(UniqueSibling(dst, incoming.IsDirectory)),
            SuggestedExistingName: same ? null : Path.GetFileName(UniqueSibling(dst, existing.IsDirectory)));
        offered = request;
        if (_destinationReview is not null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            try
            {
                var captured = SourcePathReview.Capture(dst, Fs, Job.Checkpoint);
                if (captured?.Info == existing) conflictExisting = captured;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        atQuestion = ReviewAtQuestion(request, dst);
        var d = Job.Ask(request);
        var action = d.Action == DecisionAction.ReplaceIfNewer ? newer ? DecisionAction.Replace : DecisionAction.Skip : d.Action;
        // An answer given for all conflicts can say Replace where nothing may be replaced here.
        if (same && action is DecisionAction.Replace or DecisionAction.KeepBothRenameExisting) return DecisionAction.KeepBothRenameIncoming;
        if (!replaceable && action == DecisionAction.Replace) return DecisionAction.KeepBothRenameIncoming;
        return action;
    }

    private bool IsIncomingNewer(string src, string dst, FileSystemItemInfo incoming, FileSystemItemInfo existing)
    {
        // Executables compare their version resource first (plan §9.1).
        var ext = Path.GetExtension(src);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var a = FileVersionInfo.GetVersionInfo(src);
                var b = FileVersionInfo.GetVersionInfo(dst);
                if (Version.TryParse(a.FileVersion?.Split(' ')[0], out var va) && Version.TryParse(b.FileVersion?.Split(' ')[0], out var vb) && va != vb)
                    return va > vb;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException) { }
        }
        var precision = Max(Volume(src).TimestampPrecision, Volume(dst).TimestampPrecision);
        return incoming.ModifiedUtc - existing.ModifiedUtc > precision;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private string UniqueSibling(string path, bool isDirectory)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = PathUtil.MakeUniqueName(Path.GetFileName(path), n => Fs.TryGetInfo(Path.Combine(dir, n)) is not null, isDirectory);
        return Path.Combine(dir, name);
    }

    private string? ApprovedSibling(string path, bool isDirectory, ConflictRequest? offered, bool incoming)
    {
        // A conflict question shows an exact Keep Both name. Never silently choose another after the answer.
        string? name = incoming ? offered?.SuggestedIncomingName : offered?.SuggestedExistingName;
        if (offered is not null && name is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Warning, path, JobsMsg.ConflictHasNoReviewedKeepBothText,
                StepOutcome.CanceledBeforeChange);
            return null;
        }
        string sibling = name is null ? UniqueSibling(path, isDirectory) : Path.Combine(Path.GetDirectoryName(path)!, name);
        if (Fs.TryGetInfo(sibling) is null) return sibling;
        Job.ItemFailed();
        Issue(IssueSeverity.Warning, sibling,
            JobsMsg.SuggestedKeepBothNameTakenAfterText,
            StepOutcome.CanceledBeforeChange);
        return null;
    }

    private string? ReviewedDestinationParentIdentity(string parent)
    {
        if (_destinationReview is { CreatesDirectory: false } root &&
            PathUtil.SafetyComparer.Equals(root.Directory, parent)) return root.Identity;
        if (Job.Request.ExpectedDestinationChildren?.TryGetValue(parent, out var child) == true)
            return child.Identity;
        return _destinationChildren.TryGetValue(parent, out var created) ? created.ToString() : null;
    }

    private bool RenameExisting(string path, string newPath, FileSystemItemInfo found,
        ConflictRequest? offered, SourcePathReview? conflictExisting)
    {
        CheckAdministratorPaths(path, newPath);
        bool reviewedUnix = _destinationReview is not null && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
        SourcePathReview? approved = null;
        string? parentIdentity = null;
        if (reviewedUnix)
        {
            try
            {
                approved = offered is not null ? conflictExisting : SourcePathReview.Capture(path, Fs, Job.Checkpoint);
                if (approved?.Info != found || approved.Identity is null || !approved.Matches(path, Fs, Job.Checkpoint))
                    approved = null;
                parentIdentity = ReviewedDestinationParentIdentity(Path.GetDirectoryName(path)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { approved = null; }
            if (approved is null || parentIdentity is null || !DestinationStillReviewed())
            {
                Job.ItemFailed();
                Issue(IssueSeverity.Warning, path,
                    JobsMsg.NotRenamedExistingItemItsReviewedText,
                    StepOutcome.CanceledBeforeChange);
                return false;
            }
        }
        int step = Journal.Intent("rename-existing", path, newPath, null, durable: true);
        bool ok;
        if (reviewedUnix)
        {
            BoundMove? moved;
            try { moved = Fs.MoveIdentifiedReviewed(path, newPath, approved!.Identity!, parentIdentity!, parentIdentity!, Job.Token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Journal.RequireRecovery();
                Job.ItemFailed();
                Issue(IssueSeverity.Error, path,
                    JobsMsg.ReviewedExistingItemRenameCouldNotText(ErrorText.Describe(ex)),
                    StepOutcome.Uncertain);
                return false;
            }
            ok = moved is { Moved: true };
            var outcome = ok ? StepOutcome.Committed : moved?.Uncertain == true
                ? StepOutcome.Uncertain : StepOutcome.CanceledBeforeChange;
            Journal.Done(step, outcome);
            if (!ok)
            {
                if (moved?.Uncertain == true) Journal.RequireRecovery();
                Job.ItemFailed();
                Issue(IssueSeverity.Warning, path,
                    JobsMsg.NotRenamedText(moved?.Reason ?? JobsMsg.CannotBindItemAndParentText),
                    outcome);
                return false;
            }
            if (!DestinationStillReviewed())
            {
                Journal.RequireRecovery();
                return false;
            }
        }
        else
        {
            ok = TryIo(path, JobsMsg.CouldNotRenameExistingItemText, () => Fs.Move(path, newPath, false));
            Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        }
        if (ok)
        {
            Job.RecordUndoRemainder(newPath, JobsMsg.ExistingDestinationRenamedToKeepBothText);
            Issue(IssueSeverity.Info, path, JobsMsg.ExistingItemRenamedToNameText(Path.GetFileName(newPath)), StepOutcome.Committed);
        }
        return ok;
    }

    private bool RenameReviewedWindowsExisting(string path, FileSystemItemInfo found, QuestionReview? atQuestion,
        string retained)
    {
        // The target stays recoverable at a sibling name if publishing the incoming file later fails. Bind the first
        // rename to the file the conflict showed, and record its destination before changing either directory entry.
        var review = !found.IsDirectory && !found.IsLink && !IsEfsProtected(found)
            ? ReviewForReplacement(path, found, atQuestion) : null;
        var item = review?.FindItem(path);
        if (item?.Version.Identity is not { } identity ||
            _destinationReview is not { CreatesDirectory: false, Identity: { } parentIdentity })
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path,
                JobsMsg.NotMovedExistingFileDestinationFolderText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        CheckAdministratorPaths(path, retained);
        int step = Journal.Intent("rename-existing", path, retained, null, durable: true);
        var content = new ReviewedMoveContent(item.Content?.Sha256,
            item.Content?.Length ?? item.Version.Info.Size, item.Version.Info.ModifiedUtc);
        var moved = Fs.MoveIdentifiedReviewed(path, retained, identity, parentIdentity, parentIdentity,
            Job.Token, content);
        Journal.Done(step, moved is { Moved: true } ? StepOutcome.Committed : StepOutcome.CanceledBeforeChange);
        if (moved is not { Moved: true })
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path,
                JobsMsg.NotMovedText(moved?.Reason ?? JobsMsg.CannotBindReviewedNameText),
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        Job.RecordUndoRemainder(retained,
            JobsMsg.ExistingDestinationRenamedToKeepBothText);
        Issue(IssueSeverity.Info, path, JobsMsg.ExistingItemRenamedToNameText(Path.GetFileName(retained)),
            StepOutcome.Committed);
        return true;
    }

    private void PreserveOrigin(string src, string staged, string finalPath)
    {
        var vol = Volume(finalPath);
        // The native engine copies streams (the download mark included) to volumes that store them: nothing to check.
        if (Fs.CopyPreservesMetadata && vol.SupportsNamedStreams) return;
        if (!vol.SupportsNamedStreams && OperatingSystem.IsWindows())
        {
            // Other alternate data streams are dropped as well: name them instead of losing them silently (FS-002).
            var lost = Fs.GetAlternateStreams(src).Where(s => !s.Equals("Zone.Identifier", StringComparison.OrdinalIgnoreCase)).ToList();
            if (lost.Count > 0)
            {
                var (holder, system) = Holder(vol);
                Issue(IssueSeverity.Warning, src, JobsMsg.StreamsNotKeptText(holder, system, LostStreams(lost)), StepOutcome.Committed);
            }
        }
        var mark = Fs.ReadOriginMark(src);
        if (mark is null) return;
        if (!vol.SupportsNamedStreams && OperatingSystem.IsWindows())
        {
            var (holder, system) = Holder(vol);
            Issue(IssueSeverity.Warning, src, JobsMsg.OriginNotStoredText(holder, system), StepOutcome.Committed);
            return;
        }
        if (Fs.ReadOriginMark(staged) is null && !Fs.WriteOriginMark(staged, mark))
            Issue(IssueSeverity.Warning, src, JobsMsg.SecurityMetadataLostDownloadOriginMarkText, StepOutcome.Committed);
    }

    private bool ContentEqual(string a, string b, long length, LinuxCopyArtifact? artifact = null)
    {
        if (length < 0) return false;
        Job.SetCurrent(a, JobItemPhase.Verifying);
        long counted = 0;
        void Read(long done)
        {
            Job.Checkpoint();
            long advanced = done - counted;
            Job.AddVerified(advanced);
            Job.AddDataProcessed(advanced);
            counted = done;
        }
        if (artifact is not null)
        {
            string sourceDigest = artifact.HashSource(Read, Job.Token);
            counted = 0;
            return sourceDigest == artifact.Hash(Read, Job.Token);
        }
        var ha = PortableFileOperations.HashFile(a, HashAlgorithmName.SHA256, Job.Token, Read, length);
        counted = 0;
        var hb = PortableFileOperations.HashFile(b, HashAlgorithmName.SHA256, Job.Token, Read, length);
        return ha.AsSpan().SequenceEqual(hb);
    }

    /// <summary>What verifying a file of <paramref name="size"/> bytes reads: the source and the copy, or nothing.</summary>
    private long VerifyWork(long size) => Options.Verify == VerifyMode.ReadBack ? 2 * Math.Max(0, size) : 0;

    private void TrySetTimes(string path, FileSystemItemInfo info)
    {
        try { Fs.SetTimes(path, info.CreatedUtc, info.ModifiedUtc); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void TrySetAttributes(string path, FileAttributes attributes)
    {
        const FileAttributes Copyable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;
        try
        {
            var current = File.GetAttributes(path);
            var wanted = (current & ~Copyable) | (attributes & Copyable);
            if (wanted != current) Fs.SetAttributes(path, wanted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void TryDeleteStaged(string staged)
    {
        if (_destinationReview is not null)
        {
            Journal.RequireRecovery();
            Issue(IssueSeverity.Warning, staged, JobsMsg.ReviewedCopyArtifactMayRemainInspectText,
                StepOutcome.Uncertain);
            return;
        }
        try
        {
            if (File.Exists(staged)) Fs.DeleteFile(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Issue(IssueSeverity.Warning, staged, JobsMsg.PartialTemporaryFileCouldNotRemovedText, StepOutcome.PartiallyApplied);
        }
    }
}

/// <summary>Permanent deletion (Shift+F8): never follows links; folders are removed only once empty.</summary>
internal sealed class DeleteExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    private const int JournalBatchSize = 256;
    private static readonly EnumerationOptions ChildOptions = new() { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };

    public override void Execute()
    {
        var sources = Job.Request.Sources;
        Run(Enumerable.Range(0, sources.Count).Select(i => (i, sources[i].FileSystemPath!)), sources.Count);
    }


    /// <param name="roots">Positions in the request's sources with their paths, streamed.</param>
    internal void Run(IEnumerable<(int Index, string Path)> roots, int count)
    {
        Job.AddTotals(count, 0);
        // Compared and explicitly reviewed roots retain their per-object validation and intent sequence.
        if (Job.Request.OnlyAsCompared || Job.Request.ExpectedSources is { Count: > 0 })
        {
            foreach (var (index, path) in roots) DeleteRoot(index, path);
            return;
        }

        foreach (var batch in roots.Chunk(JournalBatchSize))
        {
            Job.Checkpoint();
            // Write the whole batch before the first removal. Read each path again at its own dispatch: an earlier
            // removal or another process may change a later path while this job is still running.
            var steps = new int[batch.Length];
            for (int i = 0; i < batch.Length; i++)
                steps[i] = Journal.Intent("delete", batch[i].Path, null, null, durable: false);
            Journal.Flush();
            for (int i = 0; i < batch.Length; i++)
                DeleteRoot(batch[i].Index, batch[i].Path, steps[i]);
        }
    }

    private void DeleteRoot(int index, string path, int? recordedStep = null)
    {
        Job.Checkpoint();
        var info = Fs.TryGetInfo(path);
        if (info is null)
        {
            if (recordedStep is int skipped) Journal.Done(skipped, StepOutcome.Skipped);
            Job.ItemSkipped();
            Issue(IssueSeverity.Info, path, JobsMsg.AlreadyGoneNothingToDeleteText, StepOutcome.Skipped);
            Job.RootCompleted(index);
            return;
        }
        if (index < Job.Request.Sources.Count && ChangedSinceCompared(Job.Request.Sources[index], info, path))
        {
            Job.ItemSkipped();
            Job.RootFailed(index);
            return;
        }
        if (ReviewedRoot(index) is { } reviewed)
        {
            RunReviewed(index, path, info, reviewed);
            return;
        }
        int step = recordedStep ?? Journal.Intent(info.IsDirectory && !info.IsLink ? "delete-tree" : "delete", path);
        bool ok = Job.Request.OnlyAsCompared && info.IsDirectory && !info.IsLink
            ? DeleteComparedTree(path, Job.Request.Sources[index])
            : info.IsDirectory && !info.IsLink ? DeleteTree(path)
            : Job.Request.OnlyAsCompared && index < Job.Request.Sources.Count
                ? DeleteComparedOne(path, info, Job.Request.Sources[index]) : DeleteOne(path, info);
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.PartiallyApplied);
        if (ok) Job.RootCompleted(index);
        else Job.RootFailed(index);
    }

    /// <summary>The root identity an explicit deletion review bound, when the request carries one.</summary>
    private SourcePathReview? ReviewedRoot(int index) =>
        index < Job.Request.Sources.Count && Job.Request.ExpectedSources is { } reviewed &&
        reviewed.TryGetValue(Job.Request.Sources[index], out var review) ? review : null;

    /// <summary>
    /// An explicitly reviewed permanent deletion: the root must still be the reviewed object, and the adapter must bind
    /// each removal to identity (a folder through held descriptors, without following links or entering another mount).
    /// There is no pathname fallback: an adapter that cannot bind refuses before any change.
    /// </summary>
    private void RunReviewed(int index, string path, FileSystemItemInfo info, SourcePathReview reviewed)
    {
        if (reviewed.Identity is not { } identity || !reviewed.Matches(path, Fs, Job.Checkpoint))
        {
            Job.ItemSkipped();
            Job.RootFailed(index);
            Issue(IssueSeverity.Warning, path, JobsMsg.NotDeletedItChangedAfterYouText,
                StepOutcome.CanceledBeforeChange);
            return;
        }
        bool folder = info.IsDirectory && !info.IsLink;
        int step = Journal.Intent(folder ? "delete-tree" : "delete", path);
        bool ok;
        bool changed;
        if (folder)
        {
            HashSet<string>? kept = null;
            var bound = Fs.DeleteIdentifiedTree(path, identity, () => Job.Checkpoint(), DeleteReadOnly, Job.Token);
            if (bound is null)
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, path, JobsMsg.NotDeletedThisFileSystemCannotText,
                    StepOutcome.CanceledBeforeChange);
                ok = false;
                changed = false;
            }
            else
            {
                for (int i = 0; i < bound.Done; i++) Job.ItemDone();
                for (int i = 0; i < bound.Failed; i++) Job.ItemFailed();
                foreach (var problem in bound.Problems)
                    Issue(IssueSeverity.Error, path, JobsMsg.FolderNotFullyDeletedText(problem),
                        bound.Done == 0 ? StepOutcome.CanceledBeforeChange : StepOutcome.PartiallyApplied);
                if (bound.Done > 0) Job.RecordUndoRemainder(path, JobsMsg.ThisFolderPermanentlyDeletedItsDataText);
                ok = bound is { Failed: 0, ReadOnlyKept: 0 };
                changed = bound.Done > 0;
            }

            bool DeleteReadOnly(string child)
            {
                if (kept?.Contains(child) == true) return false;
                if (ConfirmReadOnly(child)) return true;
                (kept ??= new(StringComparer.Ordinal)).Add(child);
                return false;
            }
        }
        else if (info.IsReadOnly && !ConfirmReadOnly(path))
        {
            ok = false;
            changed = false;
        }
        else
        {
            var bound = Fs.DeleteIdentifiedFile(path, identity, Job.Token);
            ok = bound is { Deleted: true };
            changed = ok;
            if (ok)
            {
                Job.ItemDone();
                Job.RecordUndoRemainder(path, JobsMsg.ThisItemPermanentlyDeletedItsDataText);
            }
            else
            {
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, path, bound is null
                    ? JobsMsg.NotDeletedThisFileSystemCannotBindText
                    : JobsMsg.NotDeletedStaysText(bound.Reason ?? JobsMsg.ChangedAfterReviewText),
                    bound is null || bound.Changed ? StepOutcome.CanceledBeforeChange : StepOutcome.Failed);
            }
        }
        Journal.Done(step, ok ? StepOutcome.Committed : changed ? StepOutcome.PartiallyApplied : StepOutcome.CanceledBeforeChange);
        if (ok) Job.RootCompleted(index);
        else Job.RootFailed(index);
    }

    private bool DeleteComparedOne(string path, FileSystemItemInfo info, ItemRef source)
    {
        var review = Job.Request.ExpectedSourceTrees?.GetValueOrDefault(source)?.Tree;
        var root = review?.FindItem(path);
        if (Fs.DeleteReviewedFile(path, root?.Version.Identity, root?.Content?.Sha256 ?? string.Empty,
                root?.Content?.Length ?? -1, Job.Token) is not { } bound)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path, JobsMsg.NotRemovedThisFileSystemCannotText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        if (!bound.Deleted)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path, JobsMsg.NotRemovedText(bound.Reason ?? JobsMsg.ComparedFileChangedText),
                bound.Changed ? StepOutcome.CanceledBeforeChange : StepOutcome.Failed);
            return false;
        }
        Job.ItemDone();
        Job.RecordUndoRemainder(path, JobsMsg.ThisFilePermanentlyDeletedItsDataText);
        return true;
    }

    private bool DeleteComparedTree(string path, ItemRef source)
    {
        var review = Job.Request.ExpectedSourceTrees?.GetValueOrDefault(source)?.Tree;
        if (review is null || !review.Matches(Fs, new LocalFileSystemProvider(), Job.Checkpoint))
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path, JobsMsg.NotRemovedThisFolderNoLongerText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        var entries = review.Items.Select(i => new BoundDeletionEntry(i.Path, i.Version.Identity,
            i.Version.Info.IsDirectory, i.Version.Info.IsLink,
            i.Content?.Sha256, i.Content?.Length ?? -1)).ToArray();
        if (Fs.DeleteReviewedTree(path, entries, Job.Checkpoint, Job.Token) is not { } bound)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, path, JobsMsg.NotRemovedThisFileSystemCannotDeleteText,
                StepOutcome.CanceledBeforeChange);
            return false;
        }
        for (int i = 0; i < bound.Done; i++) Job.ItemDone();
        for (int i = 0; i < bound.Failed; i++) Job.ItemFailed();
        foreach (var problem in bound.Problems)
            Issue(IssueSeverity.Warning, path, JobsMsg.ComparedFolderNotFullyRemovedDetailText(problem),
                bound.Done == 0 ? StepOutcome.CanceledBeforeChange : StepOutcome.PartiallyApplied);
        if (bound.Failed == 0 && bound.Done != entries.Length)
            Issue(IssueSeverity.Warning, path,
                JobsMsg.ComparedFoldersItemCountChangedWhileText,
                bound.Done == 0 ? StepOutcome.CanceledBeforeChange : StepOutcome.PartiallyApplied);
        if (bound.Done > 0)
            Job.RecordUndoRemainder(path, JobsMsg.ThisReviewedFolderPermanentlyDeletedItsText);
        return bound.Failed == 0 && bound.Done == entries.Length;
    }

    private bool DeleteTree(string dir, int depth = 0)
    {
        // The Windows adapter walks and removes through no-follow handles, so a child swapped for a junction or
        // symbolic link after classification is removed as a link and never enumerated as the outside directory. As by
        // name (finding F-M4 of f134ba37): a folder it cannot read asks Retry or Skip, a child another program holds
        // open (antivirus, the indexer) is retried as a locked file is, and a read-only file is deleted only when the
        // user agrees. Each attempt deletes what it can; a read-only file kept once is not asked about again.
        BoundTreeDeletion? bound = null;
        bool unbound = false;
        int done = 0;
        HashSet<string>? kept = null;
        bool reached = TryIo(dir, JobsMsg.CouldNotDeleteFolderText, () =>
        {
            bound = null;
            if (Fs.DeleteTreeBound(dir, () => Job.Checkpoint(), DeleteReadOnly) is not { } attempt)
            {
                unbound = true;
                return;
            }
            done += attempt.Done;
            bound = attempt;
            if (attempt.InUse is { } busy) throw busy;
        });
        if (!unbound)
        {
            for (int i = 0; i < done; i++) Job.ItemDone();
            if (bound is null) Job.ItemFailed(); // the folder itself could not be read, and the answer was Skip
            else
            {
                for (int i = 0; i < bound.Failed; i++) Job.ItemFailed();
                foreach (var problem in bound.Problems)
                    Issue(IssueSeverity.Error, dir, JobsMsg.FolderNotFullyDeletedText(problem), StepOutcome.PartiallyApplied);
            }
            if (done > 0) Job.RecordUndoRemainder(dir, JobsMsg.ThisFolderPermanentlyDeletedItsDataText);
            return reached && bound is { Failed: 0, ReadOnlyKept: 0 };
        }
        if (depth >= MaxRecursiveTreeDepth)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dir, JobsMsg.FolderTreeExceedsCountLevelDeleteText(MaxRecursiveTreeDepth), StepOutcome.Failed);
            return false;
        }
        bool all = true;
        List<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(dir, "*", ChildOptions).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, dir, JobsMsg.FolderNotReadText(ErrorText.Describe(ex)), StepOutcome.Failed);
            return false;
        }
        foreach (var child in children)
        {
            Job.Checkpoint();
            var info = Fs.TryGetInfo(child);
            if (info is null) continue;
            Job.SetCurrent(child);
            if (info.IsDirectory && !info.IsLink && Fs.IsMountPoint(child))
            {
                // On Linux and macOS a folder a drive, a share or a bind mount is mounted at is an ordinary directory:
                // deleting the folder above it must not empty another volume (as rm -r would without --one-file-system).
                Job.ItemSkipped();
                Issue(IssueSeverity.Warning, child, JobsMsg.AnotherFileSystemMountedHereDriveText, StepOutcome.Skipped);
                all = false;
                continue;
            }
            all &= info.IsDirectory && !info.IsLink ? DeleteTree(child, depth + 1) : DeleteOne(child, info);
        }
        if (!all) return false;
        bool removed = TryIo(dir, JobsMsg.CouldNotDeleteFolderText, () => Fs.DeleteDirectory(dir));
        if (removed) { Job.ItemDone(); Job.RecordUndoRemainder(dir, JobsMsg.ThisFolderPermanentlyDeletedItsDataText); }
        else Job.ItemFailed();
        return removed;

        bool DeleteReadOnly(string path)
        {
            if (kept?.Contains(path) == true) return false;
            if (ConfirmReadOnly(path)) return true;
            (kept ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
            return false;
        }
    }

    /// <summary>Asks before a read-only file is deleted: true deletes it, false keeps it (counted as skipped).</summary>
    private bool ConfirmReadOnly(string path)
    {
        var d = Job.Ask(new ConfirmRequest(JobsMsg.ReadOnlyItem, JobsMsg.NameReadOnlyDeleteItAnyway(Path.GetFileName(path)), path, "readonly",
            [DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob]));
        if (d.Action == DecisionAction.Skip)
        {
            Job.ItemSkipped();
            return false;
        }
        if (d.Action != DecisionAction.Proceed) throw new OperationCanceledException();
        return true;
    }

    private bool DeleteOne(string path, FileSystemItemInfo info)
    {
        if (info.IsReadOnly && !info.IsDirectory && !ConfirmReadOnly(path)) return false;
        bool ok = TryIo(path, JobsMsg.CouldNotDeleteItemText, () =>
        {
            if (info.IsReadOnly) Fs.SetAttributes(path, info.Attributes & ~FileAttributes.ReadOnly);
            if (info.IsDirectory) Fs.DeleteDirectory(path); // a directory link: removes only the link
            else Fs.DeleteFile(path);
        });
        if (ok) { Job.ItemDone(); Job.RecordUndoRemainder(path, JobsMsg.ThisItemPermanentlyDeletedItsDataText); }
        else Job.ItemFailed();
        return ok;
    }
}

/// <summary>
/// Recycle with a verified per-item outcome (plan §9.2): items the bin cannot take were classified before the
/// job and are either deleted permanently by explicit consent or left alone; a Shell-side permanent deletion is
/// reported, never hidden.
/// </summary>
internal sealed class RecycleExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    /// <summary>Items per Shell operation: bounds memory for huge selections and gives cancellation points.</summary>
    internal const int ChunkSize = 2048;

    public override void Execute()
    {
        var sources = Job.Request.Sources;
        var unrecyclable = new List<(int Index, RecycleClassification Why)>();
        int unrecyclableTotal = 0;
        for (int start = 0; start < sources.Count; start += ChunkSize)
        {
            Job.Checkpoint();
            var recyclable = new List<(int Index, string Path)>();
            var identified = new List<(int Index, string Path, string Identity)>();
            for (int i = start; i < Math.Min(sources.Count, start + ChunkSize); i++)
            {
                var p = sources[i].FileSystemPath!;
                var info = Fs.TryGetInfo(p);
                if (info is null)
                {
                    Job.AddTotals(1, 0);
                    Job.ItemSkipped();
                    Issue(IssueSeverity.Info, p, JobsMsg.AlreadyGoneNothingToDeleteText, StepOutcome.Skipped);
                    Job.RootCompleted(i);
                    continue;
                }
                if (ChangedSinceCompared(sources[i], info, p))
                {
                    Job.AddTotals(1, 0);
                    Job.ItemSkipped();
                    Job.RootFailed(i);
                    continue;
                }
                // A compared removal can go to the bin only bound to the exact compared object: a request that carries its
                // reviewed identity (the terminal's, from the comparison) takes the identified route below; others refuse.
                if (Job.Request.OnlyAsCompared && Job.Request.ExpectedSources?.ContainsKey(sources[i]) != true)
                {
                    Job.AddTotals(1, 0);
                    Job.ItemSkipped();
                    Job.RootFailed(i);
                    Issue(IssueSeverity.Warning, p,
                        JobsMsg.NotRecycledComparedItemText(RecycleText.Kind),
                        StepOutcome.CanceledBeforeChange);
                    continue;
                }
                var review = Job.Request.ExpectedSources?.GetValueOrDefault(sources[i]);
                if (review is not null && (review.Identity is null || !review.Matches(p, Fs, Job.Checkpoint)))
                {
                    Job.AddTotals(1, 0);
                    Job.ItemSkipped();
                    Job.RootFailed(i);
                    Issue(IssueSeverity.Warning, p, JobsMsg.NotMovedItChangedAfterYouText,
                        StepOutcome.CanceledBeforeChange);
                    continue;
                }
                var c = Fs.ClassifyRecycle(p, info.IsDirectory ? -1 : info.Size);
                if (c == RecycleClassification.Recyclable || c == RecycleClassification.Unknown)
                {
                    if (review is not null) identified.Add((i, p, review.Identity!));
                    else recyclable.Add((i, p));
                }
                else
                {
                    unrecyclable.Add((i, c));
                    unrecyclableTotal++;
                }
            }
            Job.AddTotals(recyclable.Count + identified.Count, 0);
            if (recyclable.Count > 0) RecycleChunk(recyclable);
            if (identified.Count > 0) RecycleIdentifiedChunk(identified);
        }
        if (unrecyclable.Count > 0)
        {
            if (Job.Request.Options.PermanentlyDeleteUnrecyclable)
            {
                new DeleteExecutor(Job, Fs, Journal).Run(unrecyclable.Select(u => (u.Index, sources[u.Index].FileSystemPath!)), unrecyclableTotal);
            }
            else
            {
                Job.AddTotals(unrecyclableTotal, 0);
                foreach (var u in unrecyclable)
                {
                    Job.ItemSkipped();
                    Job.RootFailed(u.Index);
                    Issue(IssueSeverity.Warning, sources[u.Index].FileSystemPath!, NotTakenByTheBin(u.Why), StepOutcome.CanceledBeforeChange);
                }
            }
        }
    }

    /// <summary>Why an item stays when the bin does not take it and nobody allowed to delete it for good.</summary>
    private static LocalizedText NotTakenByTheBin(RecycleClassification why) => why switch
    {
        RecycleClassification.NoRecycleBin => JobsMsg.NotDeletedNoBinText(RecycleText.Kind),
        RecycleClassification.TooLarge => JobsMsg.NotDeletedTooLargeForBinText(RecycleText.Kind),
        RecycleClassification.NameTooLong => JobsMsg.NotDeletedPathTooLongForBinText(RecycleText.Kind),
        _ => JobsMsg.NotDeletedBinCannotTakeItText(RecycleText.Kind),
    };

    /// <summary>
    /// Explicitly reviewed roots move only while their names still bind the reviewed objects. An adapter that cannot
    /// bind the move refuses every root before any change; nothing falls back to a pathname move.
    /// </summary>
    private void RecycleIdentifiedChunk(List<(int Index, string Path, string Identity)> items)
    {
        var steps = items.Select(item => Journal.Intent("recycle", item.Path)).ToArray();
        var results = Fs.RecycleIdentified(items.Select(item => (item.Path, item.Identity)).ToList(),
            started => Job.SetCurrent(started), Job.Token);
        if (results is null || results.Count != items.Count)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Job.ItemSkipped();
                Job.RootFailed(items[i].Index);
                Journal.Done(steps[i], StepOutcome.CanceledBeforeChange);
                Issue(IssueSeverity.Warning, items[i].Path,
                    JobsMsg.NotMovedToBinUnboundText(RecycleText.Kind),
                    StepOutcome.CanceledBeforeChange);
            }
            return;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var (index, path, _) = items[i];
            var r = results[i];
            switch (r.Outcome)
            {
                case RecycleOutcome.Recycled:
                    Job.ItemDone();
                    Job.RootCompleted(index);
                    Journal.Done(steps[i], StepOutcome.Committed);
                    if (r.RecycledId is not null) Job.AddUndo(new UndoStep(UndoKind.RestoreRecycled, r.RecycledId, path, 0, 0, r.RecycledId));
                    else Job.RecordUndoRemainder(path, JobsMsg.MovedToBinPlaceUnknownText(RecycleText.Kind));
                    break;
                case RecycleOutcome.PermanentlyDeleted:
                    Job.ItemDone();
                    Job.RootCompleted(index);
                    Journal.Done(steps[i], StepOutcome.Committed);
                    Job.RecordUndoRemainder(path, JobsMsg.PlatformPermanentlyDeletedThisItemInsteadText);
                    Issue(IssueSeverity.Warning, path, JobsMsg.WindowsDeletedThisItemPermanentlyInsteadText, StepOutcome.Committed);
                    break;
                case RecycleOutcome.Aborted or RecycleOutcome.NotAttempted:
                    Job.ItemSkipped();
                    Job.RootFailed(index);
                    Journal.Done(steps[i], StepOutcome.CanceledBeforeChange);
                    if (r.Outcome == RecycleOutcome.Aborted)
                        Issue(IssueSeverity.Warning, path, JobsMsg.NotMovedToBinText(RecycleText.Kind, r.Error ?? JobsMsg.SystemGaveNoReasonText), StepOutcome.CanceledBeforeChange);
                    break;
                default:
                    Job.ItemFailed();
                    Job.RootFailed(index);
                    Journal.Done(steps[i], StepOutcome.Failed);
                    Issue(IssueSeverity.Error, path, JobsMsg.CouldNotMoveToBinText(RecycleText.Kind, r.Error ?? JobsMsg.SystemGaveNoReasonText), StepOutcome.Failed);
                    break;
            }
        }
    }

    private void RecycleChunk(List<(int Index, string Path)> recyclable)
    {
        foreach (var (_, p) in recyclable) Journal.Intent("recycle", p, null, null, durable: false);
        Journal.Flush();
        var results = Fs.Recycle(recyclable.Select(r => r.Path).ToList(), started => Job.SetCurrent(started), Job.Token);
        var byPath = new Dictionary<string, int>(recyclable.Count, PathUtil.SafetyComparer);
        foreach (var (index, path) in recyclable) byPath.TryAdd(path, index);
        foreach (var r in results)
        {
            int root = byPath.TryGetValue(r.Path, out int found) ? found : -1;
            switch (r.Outcome)
            {
                case RecycleOutcome.Recycled:
                    Job.ItemDone();
                    if (root >= 0) Job.RootCompleted(root);
                    if (r.RecycledId is not null) Job.AddUndo(new UndoStep(UndoKind.RestoreRecycled, r.RecycledId, r.Path, 0, 0, r.RecycledId));
                    else Job.RecordUndoRemainder(r.Path, JobsMsg.MovedToBinWithoutIdentityText(RecycleText.Kind));
                    break;
                case RecycleOutcome.PermanentlyDeleted:
                    Job.RecordUndoRemainder(r.Path, JobsMsg.PlatformPermanentlyDeletedThisItemInsteadText);
                    Job.ItemDone();
                    if (root >= 0) Job.RootCompleted(root);
                    Issue(IssueSeverity.Warning, r.Path, JobsMsg.WindowsDeletedThisItemPermanentlyInsteadText, StepOutcome.Committed);
                    break;
                case RecycleOutcome.Aborted:
                    Job.ItemSkipped();
                    if (root >= 0) Job.RootFailed(root);
                    Issue(IssueSeverity.Warning, r.Path, JobsMsg.WouldHaveBeenDeletedPermanentlyText(r.Error ?? JobsMsg.SystemGaveNoReasonText), StepOutcome.CanceledBeforeChange);
                    break;
                case RecycleOutcome.NotAttempted:
                    if (root >= 0) Job.RootFailed(root);
                    break;
                default:
                    Job.ItemFailed();
                    if (root >= 0) Job.RootFailed(root);
                    Issue(IssueSeverity.Error, r.Path, JobsMsg.CouldNotRecycleText(r.Error ?? JobsMsg.SystemGaveNoReasonText), StepOutcome.Failed);
                    break;
            }
        }
    }

}

internal sealed class CreateExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        var parent = Job.Request.Destination!.Path;
        var name = Job.Request.NewName ?? throw Fault.New<InvalidOperationException>(JobsMsg.NameRequiredText);
        var full = Path.GetFullPath(Path.Combine(parent, name));
        CheckAdministratorPaths(null, full);
        if (!PathUtil.IsSameOrUnder(full, parent)) throw Fault.New<InvalidOperationException>(JobsMsg.NameMustStayInsideCurrentFolderText);
        Job.AddTotals(1, 0);
        if (Fs.TryGetInfo(full) is not null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, full, JobsMsg.ItemWithThisNameAlreadyExists2Text, StepOutcome.Failed);
            return;
        }
        int step = Journal.Intent(Job.Kind == JobKind.CreateDirectory ? "mkdir" : "mkfile", full);
        if ((Job.Kind is JobKind.CreateDirectory or JobKind.CreateFile) &&
            Job.Request.ExpectedDestinationPath is { } reviewedParent)
        {
            bool created = false;
            try
            {
                Fs.CreateReviewedLeaf(reviewedParent, parent, name, Job.Kind == JobKind.CreateDirectory, Job.Checkpoint, Journal);
                created = true;
                // This path holds a creation receipt, but pathname-based inverse deletion is not yet a qualified
                // external-writer-safe undo. Preserve the journal and withhold automatic removal.
                Journal.Done(step, StepOutcome.Committed);
                Job.ItemDone();
            }
            catch
            {
                if (created) Journal.RequireRecovery();
                Job.ItemFailed();
                throw;
            }
            return;
        }
        bool ok;
        if (Job.Kind == JobKind.CreateDirectory)
        {
            var created = new List<string>();
            for (var p = full; p is not null && !Directory.Exists(p); p = Path.GetDirectoryName(p)) created.Add(p);
            ok = TryIo(full, JobsMsg.CouldNotCreateTheFolderText, () =>
            {
                CheckAdministratorPaths(null, full);
                Directory.CreateDirectory(full);
            });
            // Recorded outermost first so that undo (which runs in reverse) removes the deepest folder first.
            if (ok) foreach (var c in Enumerable.Reverse(created)) Job.AddUndo(new UndoStep(UndoKind.RemoveEmptyDirectory, c, c, 0, 0));
        }
        else
        {
            ok = TryIo(full, JobsMsg.CouldNotCreateTheFileText, () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                using var _ = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            });
            if (ok) Job.AddUndo(new UndoStep(UndoKind.RemoveCreatedFile, full, full, 0, File.GetLastWriteTimeUtc(full).Ticks));
        }
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (ok) Job.ItemDone();
        else Job.ItemFailed();
    }
}

internal sealed class RenameExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    public override void Execute()
    {
        var root = Job.Request.Sources[0];
        var src = root.FileSystemPath!;
        var newName = Job.Request.NewName ?? throw Fault.New<InvalidOperationException>(JobsMsg.NewNameRequiredText);
        var dst = Path.Combine(Path.GetDirectoryName(src)!, newName);
        CheckAdministratorPaths(src, dst);
        Job.AddTotals(1, 0);
        var info = Fs.TryGetInfo(src);
        if (info is null)
        {
            Job.ItemFailed();
            Issue(IssueSeverity.Error, src, OperationsMsg.ItemNoLongerExistsText, StepOutcome.Failed);
            Job.RootFailed(0);
            return;
        }
        var existing = Fs.TryGetInfo(dst);
        if (existing is not null)
        {
            string? sourceIdentity = Fs.GetFileIdentity(src), targetIdentity = Fs.GetFileIdentity(dst);
            bool otherSpelling = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) ||
                !OperatingSystem.IsWindows() && string.Equals(src.Normalize(), dst.Normalize(), StringComparison.OrdinalIgnoreCase);
            // A case-sensitive directory can contain both spellings. If they resolve to the same entry,
            // the ordinary rename path still handles case-only and normalization-only renames.
            if (!otherSpelling || sourceIdentity != targetIdentity)
            {
                ResolveRenameConflict(src, dst, info, existing, sourceIdentity, targetIdentity);
                return;
            }
        }
        int step = Journal.Intent("rename", src, dst);
        bool ok = TryIo(src, JobsMsg.CouldNotRenameItemText, () =>
        {
            CheckAdministratorPaths(src, dst);
            Fs.Move(src, dst, replaceExisting: false);
        });
        Journal.Done(step, ok ? StepOutcome.Committed : StepOutcome.Failed);
        if (!ok)
        {
            Job.ItemFailed();
            Job.RootFailed(0);
            return;
        }
        var after = Fs.TryGetInfo(dst);
        Job.AddUndo(new UndoStep(UndoKind.MoveBack, dst, src, after?.Size ?? info.Size, (after?.ModifiedUtc ?? info.ModifiedUtc).Ticks));
        Job.ItemDone();
        Job.RootCompleted(0);
    }

    private void ResolveRenameConflict(string src, string dst, FileSystemItemInfo incoming, FileSystemItemInfo existing,
        string? sourceIdentity, string? targetIdentity)
    {
        bool efs = IsEfsProtected(existing);
        bool same = sourceIdentity is not null && sourceIdentity == targetIdentity;
        bool typeMismatch = existing.IsDirectory != incoming.IsDirectory;
        bool eligible = !same && !typeMismatch && !existing.IsLink && !efs;
        bool replaceFile = eligible && !existing.IsDirectory && Fs.CanReplaceReviewed(dst);
        // l10n: stored-form (the name of the item that is kept beside the renamed one)
        string? backupName = eligible && !replaceFile && sourceIdentity is not null && targetIdentity is not null &&
            !existing.Attributes.HasFlag(FileAttributes.ReparsePoint) && Fs.CanRetainRenameTarget(dst)
            ? $"Saved before rename {Guid.NewGuid():N}.bak" : null;
        var request = new ConflictRequest(efs ? JobsMsg.DestinationUsesWindowsEfs : JobsMsg.ItemWithThisNameAlreadyExists,
            Path.GetFileName(dst), incoming, existing, src, dst, replaceFile || backupName is not null, same, typeMismatch, false, null, null)
        { RenameBackupName = backupName };
        var atQuestion = replaceFile ? ReviewAtQuestion(request, dst) : null;
        var decision = Job.Ask(request);
        if (decision.Action == DecisionAction.Skip)
        {
            Job.ItemSkipped();
            Job.RootFailed(0);
            return;
        }
        if (decision.Action != DecisionAction.Replace || !request.CanReplace) throw new OperationCanceledException();

        string? backup = backupName is null ? null : Path.Combine(Path.GetDirectoryName(dst)!, backupName);
        var review = replaceFile ? ReviewForReplacement(dst, existing, atQuestion) : null;
        if (replaceFile && review is null)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, dst, ChangedSinceQuestion, StepOutcome.CanceledBeforeChange);
            Job.RootFailed(0);
            return;
        }
        int step = Journal.Intent("rename-replace", src, dst, null, durable: true);
        if (backup is not null) Journal.ReplacementRecovery(step, backup);
        BoundReplacement? bound = null;
        // Held open by another program: asked as in use, and Retry tries the same replacement again.
        if (!TryIo(dst, JobsMsg.CouldNotReplaceItemText, () =>
            {
                bound = backup is null ? ReplaceReviewed(src, dst, review, step)
                    : ReplaceKeepingOriginal(src, dst, backup, incoming, existing, sourceIdentity!, targetIdentity!);
                if (bound.InUse is { } busy) throw busy;
            }))
        {
            Journal.Done(step, StepOutcome.CanceledBeforeChange);
            Job.ItemFailed();
            Job.RootFailed(0);
            return;
        }
        if (backup is not null && bound!.RetainedPath is not null) Journal.RequireRecovery();
        else Journal.Done(step, bound!.Published ? StepOutcome.Committed : Unpublished(bound));
        if (bound.RetainedPath is not null)
            Issue(IssueSeverity.Warning, bound.RetainedPath, bound.Reason ?? JobsMsg.ReplacedFileRemainsAtThisRecoveryNameText, StepOutcome.PartiallyApplied);
        if (!bound.Published)
        {
            Job.ItemSkipped();
            Issue(IssueSeverity.Warning, dst, JobsMsg.NotReplacedText(bound.Reason ?? JobsMsg.ReviewedDestinationChangedText), Unpublished(bound));
            Job.RootFailed(0);
            return;
        }
        if (backup is not null)
            Issue(IssueSeverity.Info, backup, JobsMsg.PreviousItemSavedUnderBackupNameText, StepOutcome.Committed);
        Job.ItemDone();
        Job.RootCompleted(0);
    }

    private BoundReplacement ReplaceKeepingOriginal(string src, string dst, string backup, FileSystemItemInfo incoming,
        FileSystemItemInfo existing, string sourceIdentity, string targetIdentity)
    {
        CheckAdministratorPaths(src, dst);
        if (Fs.GetFileIdentity(src) != sourceIdentity || Fs.TryGetInfo(src) != incoming ||
            Fs.GetFileIdentity(dst) != targetIdentity || Fs.TryGetInfo(dst) != existing)
            return new(false, true, Reason: JobsMsg.SourceDestinationChangedAfterConflictQuestionText);

        Fs.MoveToFreeName(dst, backup);
        // Publication and rollback both claim a free name so a new occupant survives either path.
        try
        {
            Job.Token.ThrowIfCancellationRequested();
            if (Fs.GetFileIdentity(backup) != targetIdentity || Fs.GetFileIdentity(src) != sourceIdentity)
                throw Fault.New<IOException>(JobsMsg.SourceDestinationChangedDuringRenameText);
            Fs.MoveToFreeName(src, dst);
            return new(true, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            try
            {
                if (Fs.GetFileIdentity(backup) != targetIdentity)
                    return new(false, true, backup, JobsMsg.BackupChangedKeptReviewText);
                Fs.MoveToFreeName(backup, dst);
                return new(false, false, Reason: Fmt.Sentences(JobsMsg.OriginalDestinationRestoredText, ErrorText.Describe(ex)));
            }
            catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
            {
                return new(false, false, backup, Fmt.Sentences(JobsMsg.OriginalDestinationAtBackupNameText, ErrorText.Describe(restore)));
            }
        }
    }
}

/// <summary>Guarded undo (plan §9.3): each step is eligible only when the current state still matches.</summary>
public static class UndoService
{
    /// <summary>Low-level compatibility helper. UI callers reserve and submit a tracked JobManager inverse.</summary>
    public static IReadOnlyList<string> Undo(Job job, IFileSystemOperations fs)
    {
        var runner = new UndoRunner(job.SnapshotUndo(), fs, () => { });
        runner.Run();
        return runner.Report(JobsMsg.InverseDidNotRunText).Outcomes.Select(o => UndoReport.Describe(o).ToString()).ToArray();
    }
}

/// <summary>
/// Sets attributes and times. The recursive enumerator skips links and visits folders after their children.
/// </summary>
internal sealed class AttributesExecutor(Job job, IFileSystemOperations fs, JobJournal journal) : ExecutorBase(job, fs, journal)
{
    private const FileAttributes Editable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;

    public override void Execute()
    {
        var change = Job.Request.Attributes ?? throw Fault.New<InvalidOperationException>(JobsMsg.NoAttributeChangeText);
        if (!OperatingSystem.IsWindows() && change.AffectsUnixPermissions)
            throw Fault.New<NotSupportedException>(JobsMsg.UnixModeChangesRequireBoundPermissionsText);
        var sources = Job.Request.Sources;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        for (int i = 0; i < sources.Count; i++)
        {
            Job.Checkpoint();
            var path = sources[i].FileSystemPath!;
            bool ok = true;
            if (change.Recursive && Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
            {
                var folders = new List<string>();
                var inside = new System.IO.Enumeration.FileSystemEnumerable<(string Path, bool IsDirectory)>(path,
                    (ref System.IO.Enumeration.FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory), options);
                foreach (var (child, isDirectory) in inside)
                {
                    Job.Checkpoint();
                    PathUtil.RefuseAmbiguousUnixName(child);
                    if (isDirectory) folders.Add(child);
                    else ok &= Apply(child, change);
                }
                // Deepest folders first: a folder changes only once nothing inside it is left to change.
                for (int f = folders.Count - 1; f >= 0; f--)
                {
                    Job.Checkpoint();
                    ok &= Apply(folders[f], change);
                }
            }
            ok = Apply(path, change) && ok;
            if (ok) Job.RootCompleted(i);
            else Job.RootFailed(i);
        }
    }

    private bool Apply(string path, AttributeChangeSet change)
    {
        Job.SetCurrent(path);
        Job.AddTotals(1, 0);
        bool uncertain = false;
        bool ok = TryIo(path, JobsMsg.CouldNotChangeAttributesText, () =>
        {
            var info = Fs.TryGetInfo(path) ?? throw Fault.Attach(new FileNotFoundException(OperationsMsg.ItemNoLongerExists, path), OperationsMsg.ItemNoLongerExistsText);
            bool times = change.ModifiedUtc is not null || change.CreatedUtc is not null;
            if (!OperatingSystem.IsWindows())
            {
                if (times) Fs.SetTimes(path, change.CreatedUtc, change.ModifiedUtc);
                if (OperatingSystem.IsMacOS() && ((change.Set | change.Clear) & FileAttributes.Hidden) != 0)
                {
                    try
                    {
                        if (!MacFinderHidden.Set(path, (change.Set & FileAttributes.Hidden) != 0, Job.Token))
                            Issue(IssueSeverity.Info, path, JobsMsg.FinderHiddenLeftUnchangedLinkText, StepOutcome.Skipped);
                    }
                    catch (MacFinderHidden.UncertainException error)
                    {
                        uncertain = true;
                        Issue(IssueSeverity.Error, path, ErrorText.ForPeople(error), StepOutcome.Uncertain);
                    }
                }
                return;
            }
            var current = info.Attributes;
            var wanted = (current & ~change.Clear & Editable | change.Set & Editable) | current & ~Editable;
            bool readOnlyDance = times && (current & FileAttributes.ReadOnly) != 0;
            if (times)
            {
                if (readOnlyDance) Fs.SetAttributes(path, current & ~FileAttributes.ReadOnly);
                Fs.SetTimes(path, change.CreatedUtc, change.ModifiedUtc);
            }
            if (wanted != current || readOnlyDance)
                Fs.SetAttributes(path, wanted == 0 ? FileAttributes.Normal : wanted);
        });
        ok &= !uncertain;
        if (ok) Job.ItemDone();
        else Job.ItemFailed();
        return ok;
    }
}
