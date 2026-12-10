using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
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
    public string? Refusal { get; }
    public ushort? CurrentMode => Snapshot.Mode.Value;
    public ushort? ExpectedMode { get; private set; }
    public bool IsPrepared => _prepared is not null;
    public string NativeCall => Snapshot.Binding?.DarwinRoute == DarwinBindingRoute.Descriptor
        ? "fchmod on the retained descriptor" : "fchmodat on the checked parent and name";
    public string BindingNotice => Snapshot.Binding?.DarwinRoute == DarwinBindingRoute.Descriptor
        ? DarwinPermissionService.HeldDescriptorReviewNotice : DarwinPermissionService.ParentRelativeReviewNotice;

    public static DarwinModeChangeReview Capture(ItemRef source, FileIdentity expectedObject,
        bool qualifyParentWrites, bool qualifyDescriptorWrites, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Bound Darwin mode changes require macOS.");
        string path = source.FileSystemPath ?? throw new NotSupportedException("Select a local file or folder.");
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw new NotSupportedException("Select a regular local file or folder; a symbolic link is not a mode target.");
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
        if (_prepared is not null) throw new InvalidOperationException("This mode has already been prepared.");
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(DarwinModeChangeReview));
        if (Refusal is { } refusal) throw new NotSupportedException(refusal);
        if (bits == CurrentMode) throw new InvalidOperationException("The requested mode already matches the observed mode.");
        var draft = new PermissionDraft(PermissionScope.Objects, [new ChangePermissionMode(bits, 0xfff)]);
        var prepared = DarwinPermissionService.Prepare(inspection, _source, draft, acceptSetIdClear: true, cancellation);
        if (prepared.Expected.Mode.Value is not { } expected)
        {
            prepared.Review.Dispose();
            throw new InvalidOperationException("The expected mode was not available after preparation.");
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
            throw new InvalidOperationException("Review the proposed mode before applying it.");
        try { return jobs.SubmitPermissions(prepared, register); }
        finally { prepared.Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _prepared, null)?.Dispose();
        Interlocked.Exchange(ref _inspection, null)?.Dispose();
    }
}
