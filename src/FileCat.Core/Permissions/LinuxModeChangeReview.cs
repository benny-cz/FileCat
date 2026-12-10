using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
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
    public string? Refusal { get; }
    public ushort? CurrentMode => Snapshot.Mode.Value;
    public ushort? ExpectedMode { get; private set; }
    public bool IsPrepared => _prepared is not null;
    public string NativeCall => "fchmodat2 on the held descriptor";
    public string BindingNotice => "The original inode and mount remain bound through review.";

    public static LinuxModeChangeReview Capture(ItemRef source, FileIdentity expectedObject, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Bound mode changes require Linux.");
        string path = source.FileSystemPath ?? throw new NotSupportedException("Select a local file or folder.");
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw new NotSupportedException("Select a regular local file or folder; a symbolic link is not a mode target.");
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
        if (_prepared is not null) throw new InvalidOperationException("This mode has already been prepared.");
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(LinuxModeChangeReview));
        if (Refusal is { } refusal) throw new NotSupportedException(refusal);
        if (bits == CurrentMode) throw new InvalidOperationException("The requested mode already matches the observed mode.");
        var draft = new PermissionDraft(PermissionScope.Objects, [new ChangePermissionMode(bits, 0xfff)]);
        var prepared = LinuxPermissionService.Prepare(inspection, _source, draft, acceptSetIdClear: true, cancellation);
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
