using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Permissions;

/// <summary>
/// One named POSIX access rule on a bound ext4 object. The prepared job owns the native binding after review.
/// </summary>
public sealed class LinuxAclGrantReview : IDisposable
{
    private readonly ItemRef _source;
    private PermissionInspection? _inspection;
    private ReviewedPermissionOperation? _prepared;

    private LinuxAclGrantReview(ItemRef source, PermissionInspection inspection)
    {
        _source = source;
        _inspection = inspection;
        Snapshot = inspection.Snapshot;
        Refusal = LinuxPermissionService.ModeReviewRefusal(Snapshot);
        if (Refusal is null && Snapshot.Binding?.FileSystem != "ext4")
            Refusal = PermissionsMsg.NamedAclGrantsQualifiedLocalWritableText;
        try { BeforeRows = LinuxPermissionAcl.AccessRows(Snapshot); }
        catch (NotSupportedException error) { Refusal ??= ErrorText.ForPeople(error); BeforeRows = []; }
        if (Refusal is null && Snapshot.Access.Status is not (PermissionReadStatus.Present or PermissionReadStatus.Absent))
            Refusal = PermissionsMsg.OriginalPosixAccessRulesCouldNotText;
    }

    public PermissionSnapshot Snapshot { get; }
    public LocalizedText? Refusal { get; private set; }
    public ImmutableArray<PosixAclEntry> BeforeRows { get; }
    public ImmutableArray<PosixAclEntry> DefaultRows => Snapshot.Defaults.Value?.Acl is PosixAcl acl ? acl.Entries : [];
    public PermissionReadStatus DefaultStatus => Snapshot.Defaults.Status;
    public ImmutableArray<PosixAclEntry> ExpectedRows { get; private set; }
    public ImmutableArray<PosixAclEntry> RuleBeforeRows => IsDefaultRule ? DefaultRows : BeforeRows;
    public bool IsDefaultRule { get; private set; }
    public bool IsRemoval { get; private set; }
    public bool IsNamedRemoval { get; private set; }
    public ushort? BeforeMode => Snapshot.Mode.Value;
    public ushort? ExpectedMode { get; private set; }
    public Principal? GrantedPrincipal { get; private set; }
    public byte? GrantedRights { get; private set; }
    public byte? EffectiveRights { get; private set; }
    public byte BeforeMask => RuleBeforeRows.IsEmpty ? (byte)0 : PosixAccessDraft.Mask(RuleBeforeRows);
    public byte? ExpectedMask => ExpectedRows.IsDefaultOrEmpty ? null : PosixAccessDraft.Mask(ExpectedRows);
    public bool IsCaptured => _inspection is not null;
    public bool IsPrepared => _prepared is not null;

    public static LinuxAclGrantReview Capture(ItemRef source, FileIdentity expectedObject, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsLinux()) throw Fault.New<PlatformNotSupportedException>(PermissionsMsg.BoundPosixAclChangesRequireLinuxText);
        string path = source.FileSystemPath ?? throw Fault.New<NotSupportedException>(PermissionsMsg.SelectLocalFileFolderText);
        if (source.Kind is not (EntryKind.File or EntryKind.Directory) || source.Flags.HasFlag(EntryFlags.Link))
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectRegularLocalFileFolderSymbolicText);
        var subject = new PermissionSubject(source.Parent, path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0),
            source.Kind == EntryKind.File ? PermissionObjectKind.File : PermissionObjectKind.Directory,
            PermissionLinkPolicy.NoFollow, ExpectedObject: expectedObject);
        var inspection = new LinuxPermissionService(qualifyDefaultWrites: source.Kind == EntryKind.Directory)
            .Inspect(subject, PermissionSections.Ordinary | PermissionSections.Flags,
            cancellation);
        try { return new(source, inspection); }
        catch { inspection.Dispose(); throw; }
    }

    public void Prepare(string numericId, bool group, byte rights, CancellationToken cancellation, bool isDefault = false)
    {
        if (_prepared is not null) throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisAclRuleAlreadyPreparedText);
        if (Refusal is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(LinuxAclGrantReview));
        if (rights > 7) throw new ArgumentOutOfRangeException(nameof(rights));
        if (isDefault && Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory)
            throw Fault.New<NotSupportedException>(PermissionsMsg.DefaultAclRulesRequireBoundDirectoryText);
        if (isDefault && Snapshot.Defaults.Status is not (PermissionReadStatus.Absent or PermissionReadStatus.Present) ||
            isDefault && Snapshot.Defaults.Status == PermissionReadStatus.Present && DefaultRows.IsEmpty)
            throw Fault.New<NotSupportedException>(PermissionsMsg.OriginalDirectoryDefaultAclCouldNotText);
        IsDefaultRule = isDefault;
        IsRemoval = false;
        IsNamedRemoval = false;
        var draft = new PosixAccessDraft(Snapshot, isDefault);
        if (isDefault) draft.CreateDefault();
        if (draft.ValidateNewPrincipal(group, numericId, out var principal) is { } problem)
            throw Fault.New<NotSupportedException>(problem);
        if (!draft.TryAdd(group, numericId, rights, out int index) || index < 0)
            throw Fault.New<NotSupportedException>(PermissionsMsg.NamedAclEntryCouldNotPreparedText);
        try
        {
            var prepared = LinuxPermissionService.Prepare(inspection, _source,
                new PermissionDraft(isDefault ? PermissionScope.DefaultsForNewChildren : PermissionScope.Objects,
                    [new ChangePosixAcl(isDefault, draft.Rows)]),
                acceptSetIdClear: true, cancellation);
            try
            {
                var rows = isDefault ? PosixAccessDraft.DefaultRows(prepared.Expected) :
                    LinuxPermissionAcl.AccessRows(prepared.Expected);
                var row = rows.Single(entry => entry.Principal == principal);
                byte effective = PosixAccessDraft.EffectiveRights(row, PosixAccessDraft.Mask(rows));
                _prepared = prepared.Review;
                ExpectedRows = rows;
                ExpectedMode = prepared.Expected.Mode.Value;
                GrantedPrincipal = principal;
                GrantedRights = rights;
                EffectiveRights = effective;
            }
            catch { prepared.Review.Dispose(); throw; }
        }
        catch
        {
            inspection.Dispose();
            _inspection = null;
            throw;
        }
        inspection.Dispose();
        _inspection = null;
    }

    public void PrepareRemoveAccess(string numericId, bool group, CancellationToken cancellation)
    {
        if (_prepared is not null) throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisAclRuleAlreadyPreparedText);
        if (Refusal is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(LinuxAclGrantReview));
        if (numericId is not { Length: > 0 and <= 10 } || !numericId.All(char.IsAsciiDigit) ||
            !uint.TryParse(numericId, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == uint.MaxValue)
            throw Fault.New<NotSupportedException>(PermissionsMsg.EnterNumericUidGidFrom0Text);
        var principal = new Principal(group ? PrincipalKind.UnixGroup : PrincipalKind.UnixUser,
            id.ToString(CultureInfo.InvariantCulture), Snapshot.Subject.Authority.Id);
        var draft = new PosixAccessDraft(Snapshot);
        int index = -1;
        for (int i = 0; i < draft.Rows.Length; i++)
            if (draft.Rows[i].Principal == principal) { index = i; break; }
        if (index < 0 || !PosixAccessDraft.IsNamed(draft.Rows[index]))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThatNamedAccessRuleNotPresentText);
        var removed = draft.Rows[index];
        byte effective = PosixAccessDraft.EffectiveRights(removed, PosixAccessDraft.Mask(draft.Rows));
        if (!draft.Remove(index)) throw Fault.New<InvalidOperationException>(PermissionsMsg.OnlyOneNamedAccessRuleCanText);
        IsDefaultRule = false;
        IsRemoval = false;
        IsNamedRemoval = true;
        try
        {
            var prepared = LinuxPermissionService.Prepare(inspection, _source,
                new PermissionDraft(PermissionScope.Objects, [new ChangePosixAcl(false, draft.Rows)]),
                acceptSetIdClear: true, cancellation);
            try
            {
                _prepared = prepared.Review;
                ExpectedRows = LinuxPermissionAcl.AccessRows(prepared.Expected);
                ExpectedMode = prepared.Expected.Mode.Value;
                GrantedPrincipal = principal;
                GrantedRights = removed.Rights;
                EffectiveRights = effective;
            }
            catch { prepared.Review.Dispose(); throw; }
        }
        catch
        {
            inspection.Dispose();
            _inspection = null;
            throw;
        }
        inspection.Dispose();
        _inspection = null;
    }

    public void PrepareRemoveDefault(CancellationToken cancellation)
    {
        if (_prepared is not null) throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisAclChangeAlreadyPreparedText);
        if (Refusal is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        var inspection = _inspection ?? throw new ObjectDisposedException(nameof(LinuxAclGrantReview));
        if (Snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory ||
            Snapshot.Defaults.Status != PermissionReadStatus.Present || DefaultRows.IsEmpty)
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectDirectoryWithReadableDefaultAclText);
        IsDefaultRule = true;
        IsRemoval = true;
        IsNamedRemoval = false;
        try
        {
            var prepared = LinuxPermissionService.Prepare(inspection, _source,
                new PermissionDraft(PermissionScope.DefaultsForNewChildren, [new ChangePosixAcl(true, [])]),
                acceptSetIdClear: false, cancellation);
            try
            {
                _prepared = prepared.Review;
                ExpectedRows = PosixAccessDraft.DefaultRows(prepared.Expected);
                ExpectedMode = prepared.Expected.Mode.Value;
            }
            catch { prepared.Review.Dispose(); throw; }
        }
        catch
        {
            inspection.Dispose();
            _inspection = null;
            throw;
        }
        inspection.Dispose();
        _inspection = null;
    }

    public Job Submit(JobManager jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var prepared = Interlocked.Exchange(ref _prepared, null) ??
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ReviewProposedAclEntryBeforeApplyingText);
        try { return jobs.SubmitPermissions(prepared); }
        finally { prepared.Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _prepared, null)?.Dispose();
        Interlocked.Exchange(ref _inspection, null)?.Dispose();
    }
}
