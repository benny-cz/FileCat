using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Core.Selection;

namespace FileCat.Core.Jobs;

public enum JobKind
{
    Copy,
    Move,
    /// <summary>Move to the Recycle Bin / trash.</summary>
    Recycle,
    /// <summary>Explicit permanent deletion.</summary>
    Delete,
    CreateDirectory,
    CreateFile,
    Rename,
    Extract,
    Restore,
    Checksum,
    Attributes,
    Registry,
    /// <summary>Create or update a ZIP by a staged rebuild (plan §15).</summary>
    ArchiveUpdate,
    /// <summary>Decompress every member and compare its checksum (the archive "test" command).</summary>
    ArchiveTest,
    /// <summary>A plan run by the per-plan administrator broker after one consent (ADR-14).</summary>
    Elevated,
    /// <summary>Symbolic links, junctions, or hard links to the sources, in the destination folder.</summary>
    CreateLink,
    /// <summary>Verify the files listed in checksum manifests (the sources); read-only.</summary>
    VerifyChecksums,
    /// <summary>Run a previewed command once per item (FAR's Apply command).</summary>
    ApplyCommand,
    /// <summary>Check the sources against the checksum files and signatures beside them (D-57); read-only.</summary>
    VerifyBeside,
    /// <summary>A reserved, reviewed filesystem inverse with tracked mutation ownership and retained outcomes.</summary>
    Undo,
    /// <summary>An explicitly reviewed in-place storage transformation; existing numeric values stay stable.</summary>
    StorageTransform,
    /// <summary>Create new copies from an in-process disk-analysis approval.</summary>
    ReviewedAnalysisCopy,
    /// <summary>Reviewed security and ownership changes on retained subject bindings.</summary>
    Permissions,
}

public static class JobKindText
{
    public static LocalizedText DisplayName(this JobKind kind) => NamesMsg.JobKindNameText(kind);
}

public enum RegistryAction { SetValue, DeleteValue, CreateKey, RenameKey, DeleteKey, CopyValue, RenameValue, CopyKey }

/// <summary>Exact type and bytes; null means the value must be absent. No expansion or decoding occurs in jobs.</summary>
public sealed record RegistryValueSnapshot(uint Type, byte[] Data);

/// <summary>One captured Registry mutation. Names are raw; an empty value name denotes the default value.</summary>
public sealed record RegistryChange(
    RegistryAction Action, Location Key, string Name, RegistryValueSnapshot? Expected = null,
    RegistryValueSnapshot? Desired = null, Location? TargetKey = null, string? TargetName = null,
    string? TreeDigest = null);

/// <summary>Job lifecycle (plan §9.1). Canceled and Interrupted are never merged (PI-07).</summary>
public enum JobState
{
    Planning,
    Queued,
    Running,
    AwaitingDecision,
    Pausing,
    Paused,
    Stopping,
    Canceled,
    Interrupted,
    Reconciliation,
    Completed,
    CompletedWithIssues,
    Failed,
}

public static class JobStateExtensions
{
    public static bool IsFinished(this JobState s) => s is JobState.Canceled or JobState.Completed or JobState.CompletedWithIssues or JobState.Failed or JobState.Interrupted;

    public static bool IsActive(this JobState s) => s is JobState.Running or JobState.AwaitingDecision or JobState.Pausing or JobState.Paused or JobState.Stopping;

    public static LocalizedText Describe(this JobState s) => NamesMsg.JobStateNameText(s);
}

/// <summary>Per-step outcomes; processed work is not the same as successful work (plan §9.1).</summary>
public enum StepOutcome
{
    Committed,
    Skipped,
    Failed,
    CanceledBeforeChange,
    PartiallyApplied,
    Uncertain,
}

public static class IssueSeverityText
{
    public static LocalizedText DisplayName(this IssueSeverity severity) => NamesMsg.IssueSeverityNameText(severity);
}

public static class StepOutcomeText
{
    public static LocalizedText DisplayName(this StepOutcome outcome) => NamesMsg.StepOutcomeNameText(outcome);
}

/// <summary>Outcome recorded for one source root. Both receipts can exist when part of a root committed and part failed.</summary>
public enum JobRootOutcome { Pending, Completed, Failed, CompletedAndFailed }

public enum ConflictPolicy
{
    Ask,
    Skip,
    Replace,
    /// <summary>Replace only when the incoming item is newer (version resource first for executables, then time).</summary>
    ReplaceIfNewer,
    KeepBothRenameIncoming,
    KeepBothRenameExisting,
}

/// <summary>Verification profiles (plan §9.2); the UI names the actual level, never an unexplained "verified".</summary>
public enum VerifyMode
{
    /// <summary>Native outcome plus size and metadata checks.</summary>
    Native,
    /// <summary>Destination content read back and hashed against the source.</summary>
    ReadBack,
}

public enum QueueMode
{
    /// <summary>Start now (in parallel with other jobs on the device).</summary>
    Start,
    /// <summary>Wait for earlier jobs on the same destination device (TC's F2 Queue).</summary>
    Queue,
}

public sealed class TransferOptions
{
    public ConflictPolicy Conflicts { get; set; } = ConflictPolicy.Ask;
    public VerifyMode Verify { get; set; } = VerifyMode.Native;
    /// <summary>Only items matching this mask are transferred; folders are traversed.</summary>
    public Mask? Filter { get; set; }
    public bool PreserveTimestamps { get; set; } = true;
    public bool PreserveAttributes { get; set; } = true;
    /// <summary>Bytes per second; 0 is unlimited.</summary>
    public long RateLimit { get; set; }
    /// <summary>Result-set sources: drop relative folders instead of recreating them.</summary>
    public bool Flatten { get; set; }
    /// <summary>For Recycle: items the Recycle Bin cannot take are deleted permanently (user confirmed).</summary>
    public bool PermanentlyDeleteUnrecyclable { get; set; }
}

public sealed class JobRequest
{
    /// <summary>In-process native edit authority; never reconstructed from a source pathname or persisted request.</summary>
    internal Edit.IRetainedEditUpload? EditUpload { get; init; }
    /// <summary>An explicit missing-server-file decision tied to the retained edit snapshot; an existing name is skipped.</summary>
    internal bool EditRecreateApproved { get; init; }
    /// <summary>The immutable captured inverse; ordinary callers obtain it through a Job Undo reservation.</summary>
    public UndoPlan? UndoPlan { get; init; }
    public required JobKind Kind { get; init; }
    public IReadOnlyList<ItemRef> Sources { get; init; } = [];
    public Location? Destination { get; init; }
    /// <summary>New name for single-item copy/move/rename/create operations.</summary>
    public string? NewName { get; init; }
    public TransferOptions Options { get; init; } = new();
    public QueueMode Mode { get; init; } = QueueMode.Start;
    public LocalizedText? Description { get; init; }
    /// <summary>It writes what was edited in an edit session back to where the file came from.</summary>
    public bool IsEditSessionCommit { get; init; }
    /// <summary>For <see cref="JobKind.Attributes"/>.</summary>
    public AttributeChangeSet? Attributes { get; init; }
    /// <summary>Immutable approval facts. Native lifetime authority is held separately by JobManager.</summary>
    public StorageTransformRequest? StorageTransform { get; init; }
    public RegistryChange? Registry { get; init; }
    /// <summary>A previewed import plan, executed in order with per-step journal outcomes.</summary>
    public IReadOnlyList<RegistryChange> RegistryChanges { get; init; } = [];
    /// <summary>
    /// Registry plans normally stop at the first failed change. Independent steps (undo) are each attempted, and each
    /// is still guarded by its own expected state.
    /// </summary>
    public bool IndependentSteps { get; init; }
    /// <summary>
    /// For <see cref="JobKind.Delete"/> and <see cref="JobKind.Recycle"/>: each source goes only while it is as the
    /// comparison that planned it saw it (a file or link: its size and modified time, as its <see cref="ItemRef"/> carries
    /// them; a folder: all it holds, <see cref="ExpectedContents"/>); one that changed since stays (Synchronize's
    /// removals: the target can change while the plan is reviewed).
    /// </summary>
    public bool OnlyAsCompared { get; init; }
    /// <summary>
    /// With <see cref="OnlyAsCompared"/>: for each item to remove, the names the same synchronization writes into its
    /// folder that the folder may take for it (the same wide key, C-02). Before it goes, each is looked up there exactly;
    /// one that resolves to it, or that cannot be looked up, keeps it: the copy into that name did not happen (its conflict
    /// was answered Skip), or the folder resolves names now that it did not when compared.
    /// </summary>
    public IReadOnlyDictionary<ItemRef, IReadOnlyList<string>>? ResolvingNames { get; init; }
    /// <summary>
    /// For copies that replace (Synchronize's replacements): the target file each source replaces, as the comparison saw
    /// it (size, modified UTC ticks), keyed by the source. A target that changed since is not replaced.
    /// </summary>
    public IReadOnlyDictionary<ItemRef, (long Size, long ModifiedTicks)>? ExpectedTargets { get; init; }
    /// <summary>
    /// For a reviewed local copy/move: root source metadata/identity/path must still match before execution and each
    /// root mutation. This is a conservative path check, not a content or recursive snapshot or an atomic handle guard.
    /// </summary>
    public IReadOnlyDictionary<ItemRef, SourcePathReview>? ExpectedSources { get; init; }
    /// <summary>Exact vacant names approved to keep an incoming copy beside an existing alias of its source.</summary>
    public IReadOnlyDictionary<ItemRef, string>? ReviewedIncomingNames { get; init; }
    internal string TransferTargetName(ItemRef root) => ReviewedIncomingNames?.GetValueOrDefault(root) ??
        (Sources.Count == 1 && !string.IsNullOrEmpty(NewName) ? NewName : root.Name);
    /// <summary>The destination folder or nearest existing ancestor approved for a local transfer.</summary>
    public DestinationPathReview? ExpectedDestinationPath { get; init; }
    /// <summary>The device folder object ID approved for an MTP mutation. The device worker rechecks its named ancestry before writing.</summary>
    public string? ExpectedProviderDestinationIdentity { get; init; }
    /// <summary>Existing result or merge folders approved below a reviewed copy destination, keyed by complete path.</summary>
    public IReadOnlyDictionary<string, DestinationPathReview>? ExpectedDestinationChildren { get; init; }
    /// <summary>Linux folder-copy targets whose name was free at review; a new occupant requires another review.</summary>
    public IReadOnlySet<string>? ExpectedAbsentDestinationDirectories { get; init; }
    /// <summary>Linux source folders mapped to the reviewed destination tree, including nested merge paths.</summary>
    public IReadOnlyDictionary<string, SourcePathReview>? ExpectedSourceDirectories { get; init; }
    /// <summary>Reviewed ordinary files and links below Linux folder roots, bound again before copy.</summary>
    public IReadOnlyDictionary<string, SourcePathReview>? ExpectedSourceEntries { get; init; }
    /// <summary>The exact child names of each reviewed Linux source folder, including skipped links.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? ExpectedSourceChildren { get; init; }
    /// <summary>
    /// A local result-set transfer must still match the size, kind and timestamp displayed when its selection was
    /// captured. This catches stale Find/working-set rows; it is not a native identity or content guarantee.
    /// </summary>
    public bool RequireResultSourceMetadata { get; init; }
    /// <summary>Recheck provider-owned selected roots against fresh listings before a reviewed transfer writes.</summary>
    public bool RequireSourceListingRevision { get; init; }
    /// <summary>For a reviewed server target, refuse a missing folder or any linked path component before upload.</summary>
    public bool RequireRemoteDestinationDirectory { get; init; }
    /// <summary>
    /// A bounded interrupted copy/move review of complete ordinary-file bytes and descendant membership.
    /// Each tree must match before destination creation and before its root is processed. Links retain only
    /// their literal metadata; this is not an atomic native mutation or a guarantee about followed targets.
    /// </summary>
    public IReadOnlyDictionary<ItemRef, ReviewedSourceTree>? ExpectedSourceTrees { get; init; }
    /// <summary>
    /// With <see cref="OnlyAsCompared"/>: all each folder held when compared, keyed by the source. A folder goes only while
    /// it still holds just that; one without an entry here is not removed.
    /// </summary>
    public IReadOnlyDictionary<ItemRef, FileSystem.FolderContents>? ExpectedContents { get; init; }
    /// <summary>
    /// For a bulk <see cref="JobKind.Rename"/>: the new name of each source (same order and count). For
    /// <see cref="JobKind.CreateLink"/>: the name of each link, when it differs from the source's name.
    /// </summary>
    public IReadOnlyList<string>? NewNames { get; init; }
    /// <summary>For <see cref="JobKind.CreateLink"/>: which kind of link, and whether symbolic link targets are relative.</summary>
    public Operations.LinkOptions? Link { get; init; }
    /// <summary>
    /// For a copy that replaces one file (an edit commit): the destination must still have this revision, or nothing
    /// is replaced. Null means no destination is expected: then an existing one is not replaced either.
    /// </summary>
    public Resources.ContentRevision? ExpectedTarget { get; init; }
    /// <summary>
    /// SHA-256 of the remote file whose revision was approved for an external-edit commit. A remote server can
    /// replace bytes while retaining the same length and modified time; the upload must check both forms of evidence.
    /// </summary>
    public string? ExpectedTargetSha256 { get; init; }
    /// <summary>For <see cref="JobKind.ApplyCommand"/>: the previewed invocations, one per source, run as shown.</summary>
    public IReadOnlyList<Tools.ApplyInvocation>? Invocations { get; init; }
    /// <summary>For <see cref="JobKind.ArchiveUpdate"/>: the archive and its changes.</summary>
    public Archives.ArchivePlan? Archive { get; init; }
    /// <summary>An already identified Test source. Null leaves format selection to the file names.</summary>
    public string? ArchiveTestProviderScheme { get; init; }
    /// <summary>For <see cref="JobKind.Elevated"/>: the plan the administrator broker displays and runs.</summary>
    public ElevationPlan? Elevation { get; init; }
    /// <summary>A reviewed file operation in the Windows administrator window. Refuse linked paths and cross-volume moves.</summary>
    internal bool AdministratorFileRetry { get; init; }
    /// <summary>
    /// For <see cref="JobKind.VerifyChecksums"/>: the checksum lines that the check of the same files against everything beside
    /// them (it ran first, for the same command) compared, as it read them: the checksum file, the line, the algorithm, the
    /// value, and the file the line named. Those lines are left out here (each file is shown once); a line that reads
    /// otherwise now, or names another file, is checked. The job lets go of them when it ends.
    /// </summary>
    public Verification.ComparedLines? ComparedBeside { get; init; }
    /// <summary>
    /// For <see cref="JobKind.VerifyChecksums"/>: a line for a file that is not there is left out, not reported missing (the
    /// checksum files were found in a folder being checked, not chosen; as sha256sum's --ignore-missing).
    /// </summary>
    public bool IgnoreMissing { get; init; }
}

public enum IssueSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record JobIssue(IssueSeverity Severity, string Path, LocalizedText Message, StepOutcome Outcome)
{
    internal string? ArchiveMemberPath { get; init; }
    public DateTime TimeUtc { get; } = DateTime.UtcNow;
    /// <summary>How serious it is, as a word before the message in a row of the list.</summary>
    [DisplayText]
    public string SeverityName => Severity.DisplayName();
    /// <summary>A concise, complete label for an issue when it is selected with assistive technology.</summary>
    [DisplayText]
    public string AccessibleSummary => AccessibleSummaryText.ToString();

    /// <summary><see cref="AccessibleSummary"/> as a message, for a sentence that names it.</summary>
    public LocalizedText AccessibleSummaryText => Fmt.Sentences(Fmt.LabelValue(NamesMsg.IssueSeverityNameText(Severity), Message),
        string.IsNullOrWhiteSpace(Path) ? null : JobsMsg.IssuePathText(PathValue.Shown(Path)));
    /// <summary>
    /// Why, when known: the <see cref="ErrorClasses.Token">token</see> of an <see cref="ErrorClass"/>, or a cause that one kind
    /// of job defines.
    /// </summary>
    [Technical]
    public string? Cause { get; init; }
    /// <summary>The technical detail behind a plain-language message, when they differ.</summary>
    public LocalizedText? Details { get; init; }
    /// <summary>Explicit source and target identities, when the operation can establish them.</summary>
    public string? SourcePath { get; init; }
    public string? TargetPath { get; init; }
    /// <summary>True for a local filesystem path, false for a known provider path, null when unspecified.</summary>
    public bool? SourceIsLocal { get; init; }
    public bool? TargetIsLocal { get; init; }
    /// <summary>Recorded intent and effect. Null means this issue alone does not establish that fact.</summary>
    public LocalizedText? RequestedAction { get; init; }
    public LocalizedText? CommittedEffect { get; init; }
    public LocalizedText? SourceDisposition { get; init; }
    public LocalizedText? TargetDisposition { get; init; }
    public LocalizedText? Certainty { get; init; }

    /// <summary>The message says which item it is about, so a summary need not.</summary>
    internal bool MessageNamesPath => Message.NamesPath(Path);

    /// <summary>
    /// One line for a finished job's notice: its most serious issue (the first error, else the first warning), how many
    /// items share that message, and how many other issues there are. Null when there is nothing worse than information.
    /// </summary>
    public static LocalizedText? Summarize(IReadOnlyList<JobIssue> issues)
    {
        var serious = issues.Where(i => i.Severity >= IssueSeverity.Warning).ToList();
        if (serious.Count == 0) return null;
        var worst = serious.FirstOrDefault(i => i.Severity == IssueSeverity.Error) ?? serious[0];
        int same = serious.Count(i => i.Message == worst.Message);
        int others = serious.Count - same;
        var text = same > 1 ? JobsMsg.SameIssueItemsText(same, worst.Message)
            : worst.Path.Length == 0 || worst.MessageNamesPath ? worst.Message
            : Fmt.LabelValue(LocalizedText.Of(MessageArg.Name(PathUtil.LastPart(worst.Path))), worst.Message);
        return Fmt.Sentences(text, others > 0 ? JobsMsg.OtherIssuesText(others) : null);
    }
}

/// <summary>Counts every issue, including details beyond the bounded retained list.</summary>
public readonly record struct JobIssueTotals(long Total, int Retained, long Info, long Warning, long Error)
{
    public long Omitted => Math.Max(0, Total - Retained);
}

// ---- Decisions ------------------------------------------------------------------------------------------

public enum DecisionAction
{
    Skip,
    Replace,
    ReplaceIfNewer,
    KeepBothRenameIncoming,
    KeepBothRenameExisting,
    Retry,
    Proceed,
    CancelJob,
    /// <summary>Copy the link target's content instead of the link (explicit, never silent).</summary>
    FollowLink,
    CreateJunction,
    /// <summary>Copy instead of moving: the original stays where it is.</summary>
    KeepSource,
    BackUpEfsKey,
    DeclareEfsRecovery,
    AccessEfsKey,
}

public sealed record Decision(DecisionAction Action, bool ApplyToAll = false)
{
    internal StorageEfsRecoverySelection? EfsRecovery { get; init; }
}

/// <summary>A question of a running job. Its words live as long as the question does, so they are rendered when it is asked.</summary>
public abstract record DecisionRequest([DisplayText] string Title, [DisplayText] string Message)
{
    /// <summary>Key for "apply to all similar in this job".</summary>
    [Technical]
    public abstract string ClassKey { get; }
}

public sealed record ConflictRequest([DisplayText] string Title, [DisplayText] string Message, FileSystemItemInfo Incoming, FileSystemItemInfo Existing, string SourcePath, string DestinationPath,
    bool CanReplace, bool SameItem, bool TypeMismatch, bool IncomingIsNewer, string? SuggestedIncomingName, string? SuggestedExistingName) : DecisionRequest(Title, Message)
{
    public override string ClassKey => TypeMismatch ? "conflict-type" : Incoming.IsDirectory ? "conflict-dir" : "conflict-file";
    public string? RenameBackupName { get; init; }
}

/// <param name="ErrorClass">
/// The <see cref="ErrorClasses.Token">token</see> of an <see cref="Jobs.ErrorClass"/>, or a word that one kind of job defines:
/// the errors that one answer covers.
/// </param>
public sealed record ErrorRequest([DisplayText] string Title, [DisplayText] string Message, string Path, bool CanRetry, [Technical] string ErrorClass)
    : DecisionRequest(Title, Message)
{
    public override string ClassKey => "error-" + ErrorClass;
}

public sealed record ConfirmRequest([DisplayText] string Title, [DisplayText] string Message, string Path, [Technical] string ConfirmClass, IReadOnlyList<DecisionAction> Actions) : DecisionRequest(Title, Message)
{
    /// <summary>The initial keyboard action, independent of the display order. Unsupported choices fall back to Cancel.</summary>
    public DecisionAction InitialAction { get; init; } = DecisionAction.Skip;

    /// <summary>Button text for <see cref="DecisionAction.Proceed"/> (what proceeding does, in plain words).</summary>
    [DisplayText]
    public string? ProceedLabel { get; init; }

    /// <summary>
    /// What a screen reader hears with the choice focused first, where the message is a list with examples: its facts as sentences and
    /// the first example. Null where the message itself is said.
    /// </summary>
    [DisplayText]
    public string? Spoken { get; init; }

    /// <summary>
    /// Whether the answer may apply to later questions of the same class in this operation. False for a question that
    /// covers the whole operation at once, such as an archive review, where "do the same" has nothing to apply to.
    /// </summary>
    public bool OffersApplyToAll { get; init; } = true;

    public override string ClassKey => "confirm-" + ConfirmClass;
}

public sealed class PendingDecision(Job job, DecisionRequest request)
{
    private readonly TaskCompletionSource<Decision> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Job Job { get; } = job;
    public DecisionRequest Request { get; } = request;
    public Task<Decision> Task => _tcs.Task;

    public void Resolve(Decision decision) => _tcs.TrySetResult(decision);
    public bool TryResolve(Decision decision) =>
        ReferenceEquals(Job.Decision, this) && !Job.IsCancellationRequested && _tcs.TrySetResult(decision);
}

// ---- Undo --------------------------------------------------------------------------------------------------

public enum UndoKind
{
    /// <summary>Rename/move back when the current identity still matches.</summary>
    MoveBack,
    /// <summary>Restore from the Recycle Bin through the recorded bin item.</summary>
    RestoreRecycled,
    /// <summary>Remove a created folder when it is still empty.</summary>
    RemoveEmptyDirectory,
    /// <summary>Delete a created empty file when unchanged.</summary>
    RemoveCreatedFile,
    /// <summary>One item of a bulk rename; all such steps are undone together, through temporary names when they depend on each other.</summary>
    RenameBatchBack,
    /// <summary>Apply the recorded inverse Registry change as a new job; its own expected-state guard decides eligibility.</summary>
    RegistryInverse,
    /// <summary>Remove a created symbolic link or junction while it still points where it was made to (To; Size 1 for a folder link).</summary>
    RemoveCreatedLink,
    /// <summary>Remove a created hard link while it and its original (To) are still the same file (identity in RecycledId).</summary>
    RemoveCreatedHardLink,
}

/// <param name="From">Current location of the item (the result of the operation).</param>
/// <param name="To">Where undo puts it back.</param>
/// <param name="Registry">For <see cref="UndoKind.RegistryInverse"/>: the guarded change that reverts one committed step.</param>
public sealed record UndoStep(UndoKind Kind, string From, string To, long Size, long ModifiedTicks, string? RecycledId = null,
    RegistryChange? Registry = null);

/// <summary>Where a system keeps deleted items: Windows' Recycle Bin, macOS' Trash, or the trash of any other system.</summary>
public enum BinKind { RecycleBin, MacTrash, Trash }

/// <summary>Plain-language names and refusal reasons for the current system's recycle/trash service.</summary>
public static class RecycleText
{
    /// <summary>Which of them this system has: the selector of a text that names it.</summary>
    public static BinKind Kind => KindOn(Loc.Host);

    internal static BinKind KindOn(HostSystem host) => host switch
    {
        HostSystem.Windows => BinKind.RecycleBin,
        HostSystem.MacOS => BinKind.MacTrash,
        _ => BinKind.Trash,
    };

    /// <summary>The name of the place that lists the items in Windows' Recycle Bin.</summary>
    internal static LocalizedText RecycleBinName => JobsMsg.BinNameText(BinKind.RecycleBin);


    /// <summary>Why an item cannot go there, as a sentence.</summary>
    public static LocalizedText Refusal(FileSystem.RecycleClassification c) => c switch
    {
        FileSystem.RecycleClassification.NoRecycleBin => JobsMsg.NoBinHereText(Kind),
        FileSystem.RecycleClassification.TooLarge => JobsMsg.TooLargeForBinText(Kind),
        FileSystem.RecycleClassification.NameTooLong => JobsMsg.PathTooLongForBinText(Kind),
        _ => JobsMsg.BinCannotTakeItemText(Kind),
    };
}

/// <summary>
/// Attribute and time changes. The legacy mode fields remain readable so an old request carrying them can be refused.
/// </summary>
public sealed record AttributeChangeSet(FileAttributes Set, FileAttributes Clear, DateTime? ModifiedUtc, DateTime? CreatedUtc, bool Recursive,
    UnixFileMode ModeSet = 0, UnixFileMode ModeClear = 0)
{
    public bool ChangesPermissions => (ModeSet | ModeClear) != 0;
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool AffectsUnixPermissions => ChangesPermissions || ((Set | Clear) & FileAttributes.ReadOnly) != 0;
}
