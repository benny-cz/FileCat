using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Permissions;

/// <summary>
/// A narrow terminal adapter for one Linux mode change. The inspection retains the original native object,
/// preparation converts it to a reviewed job binding, and the job rechecks identity and security before its call.
/// </summary>
public sealed class LinuxModeChangeReview : IUnixModeChangeReview
{
    private PermissionInspection? _inspection;
    private ReviewedPermissionOperation? _prepared;
    private readonly ItemRef _source;

    private LinuxModeChangeReview(ItemRef source, PermissionInspection inspection)
    {
        _source = source;
        _inspection = inspection;
        Snapshot = inspection.Snapshot;
        Refusal = LinuxPermissionService.ModeReviewRefusal(Snapshot);
    }

    public PermissionSnapshot Snapshot { get; }
    public LocalizedText? Refusal { get; }
    public ushort? CurrentMode => Snapshot.Mode.Value;
    public ushort? ExpectedMode { get; private set; }
    public bool IsPrepared => _prepared is not null;
    public LocalizedText NativeCall => PermissionsMsg.NativeCallOnText(NativeCallTarget.HeldDescriptor, "fchmodat2");
    public LocalizedText BindingNotice => PermissionsMsg.OriginalInodeStaysBoundText;
    public bool NamesParentAndEntry => false;

    public static LinuxModeChangeReview Capture(ItemRef source, FileIdentity expectedObject, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsLinux()) throw Fault.New<PlatformNotSupportedException>(PermissionsMsg.BoundModeChangesRequireLinuxText);
        string path = source.FileSystemPath ?? throw Fault.New<NotSupportedException>(PermissionsMsg.SelectLocalFileFolderText);
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectRegularLocalFileFolderSymbolicLinkText);
        var subject = new PermissionSubject(source.Parent, path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0),
            source.Kind == EntryKind.File ? PermissionObjectKind.File : PermissionObjectKind.Directory,
            PermissionLinkPolicy.NoFollow, ExpectedObject: expectedObject);
        var inspection = new LinuxPermissionService().Inspect(subject, PermissionSections.Ordinary | PermissionSections.Flags,
            cancellation);
        try { return new(source, inspection); }
        catch { inspection.Dispose(); throw; }
    }

    /// <summary>Prepare an exact 12-bit mode, including any set-ID effect shown in the later review.</summary>
    public ushort Prepare(ushort bits, CancellationToken cancellation)
    {
        if (bits > 0xfff) throw new ArgumentOutOfRangeException(nameof(bits));
        if (_prepared is not null) throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisModeHasAlreadyPreparedText);
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(LinuxModeChangeReview));
        if (Refusal is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        if (bits == CurrentMode) throw Fault.New<InvalidOperationException>(PermissionsMsg.RequestedModeAlreadyMatchesObservedModeText);
        var draft = new PermissionDraft(PermissionScope.Objects, [new ChangePermissionMode(bits, 0xfff)]);
        var prepared = LinuxPermissionService.Prepare(inspection, _source, draft, acceptSetIdClear: true, cancellation);
        if (prepared.Expected.Mode.Value is not { } expected)
        {
            prepared.Review.Dispose();
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ExpectedModeNotAvailableAfterPreparationText);
        }
        _prepared = prepared.Review;
        ExpectedMode = expected;
        inspection.Dispose();
        _inspection = null;
        return expected;
    }

    public Job Submit(JobManager jobs, Action<Job>? register = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var prepared = Interlocked.Exchange(ref _prepared, null) ??
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ReviewProposedModeBeforeApplyingItText);
        try { return jobs.SubmitPermissions(prepared, register); }
        finally { prepared.Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _prepared, null)?.Dispose();
        Interlocked.Exchange(ref _inspection, null)?.Dispose();
    }
}
