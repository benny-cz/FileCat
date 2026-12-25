using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Permissions;

/// <summary>A macOS mode review that uses the qualified desktop Darwin writer and its retained native binding.</summary>
public sealed class DarwinModeChangeReview : IUnixModeChangeReview
{
    private PermissionInspection? _inspection;
    private ReviewedPermissionOperation? _prepared;
    private readonly ItemRef _source;

    private DarwinModeChangeReview(ItemRef source, PermissionInspection inspection)
    {
        _source = source;
        _inspection = inspection;
        Snapshot = inspection.Snapshot;
        Refusal = DarwinPermissionService.ModeRefusal(Snapshot);
    }

    public PermissionSnapshot Snapshot { get; }
    public LocalizedText? Refusal { get; }
    public ushort? CurrentMode => Snapshot.Mode.Value;
    public ushort? ExpectedMode { get; private set; }
    public bool IsPrepared => _prepared is not null;
    public LocalizedText NativeCall => NamesParentAndEntry
        ? PermissionsMsg.NativeCallOnText(NativeCallTarget.CheckedParentAndName, "fchmodat")
        : PermissionsMsg.NativeCallOnText(NativeCallTarget.RetainedDescriptor, "fchmod");
    public LocalizedText BindingNotice => NamesParentAndEntry
        ? DarwinPermissionService.ParentRelativeReviewNotice : DarwinPermissionService.HeldDescriptorReviewNotice;
    public bool NamesParentAndEntry => Snapshot.Binding?.DarwinRoute != DarwinBindingRoute.Descriptor;

    public static DarwinModeChangeReview Capture(ItemRef source, FileIdentity expectedObject,
        bool qualifyParentWrites, bool qualifyDescriptorWrites, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsMacOS()) throw Fault.New<PlatformNotSupportedException>(PermissionsMsg.BoundDarwinModeChangesRequireMacOSText);
        string path = source.FileSystemPath ?? throw Fault.New<NotSupportedException>(PermissionsMsg.SelectLocalFileFolderText);
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectRegularLocalFileFolderSymbolicLinkText);
        var subject = new PermissionSubject(source.Parent, path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0),
            source.Kind == EntryKind.File ? PermissionObjectKind.File : PermissionObjectKind.Directory,
            PermissionLinkPolicy.NoFollow, ExpectedObject: expectedObject);
        var inspection = new DarwinPermissionService(qualifyParentWrites: qualifyParentWrites,
            qualifyDescriptorWrites: qualifyDescriptorWrites).Inspect(subject,
            PermissionSections.Ordinary | PermissionSections.Flags, cancellation);
        try { return new(source, inspection); }
        catch { inspection.Dispose(); throw; }
    }

    public ushort Prepare(ushort bits, CancellationToken cancellation)
    {
        if (bits > 0xfff) throw new ArgumentOutOfRangeException(nameof(bits));
        if (_prepared is not null) throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisModeHasAlreadyPreparedText);
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(DarwinModeChangeReview));
        if (Refusal is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        if (bits == CurrentMode) throw Fault.New<InvalidOperationException>(PermissionsMsg.RequestedModeAlreadyMatchesObservedModeText);
        var draft = new PermissionDraft(PermissionScope.Objects, [new ChangePermissionMode(bits, 0xfff)]);
        var prepared = DarwinPermissionService.Prepare(inspection, _source, draft, acceptSetIdClear: true, cancellation);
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
