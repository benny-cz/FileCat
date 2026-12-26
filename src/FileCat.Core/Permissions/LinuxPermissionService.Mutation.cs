using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Permissions;

internal sealed unsafe partial class LinuxPermissionService
{
    private const ushort PermissionBits = 0xfff, SetGroupId = 0x400, SetIdBits = 0xc00;
    [Technical]
    private const string AccessAttribute = "system.posix_acl_access";
    [Technical]
    private const string DefaultAttribute = "system.posix_acl_default";
    private const PermissionSections FileSecurity = PermissionSections.Owner | PermissionSections.Group | PermissionSections.Mode | PermissionSections.Access;

    internal static (ReviewedPermissionOperation Review, PermissionSnapshot Expected) Prepare(PermissionInspection inspection, ItemRef source,
        PermissionDraft draft, bool acceptSetIdClear, CancellationToken ct, LinuxGroupAuthority? groupAuthority = null)
    {
        var prepared = !draft.Changes.IsDefaultOrEmpty && draft.Changes.Any(change => change is ChangePermissionFlags)
            ? PrepareProtectionTarget(inspection, source, draft, groupAuthority, acceptSetIdClear, ct)
            : groupAuthority is null ? PrepareTarget(inspection, source, draft, acceptSetIdClear, ct)
            : PrepareGroupTarget(inspection, source, draft, groupAuthority, acceptSetIdClear, ct);
        try { return (new(draft.Scope, [prepared.Target]), prepared.Expected); }
        catch { prepared.Target.Mutation.Dispose(); throw; }
    }

    internal static LocalizedText? ModeReviewRefusal(PermissionSnapshot snapshot)
    {
        if (ReviewedPermissionOperation.ProcessRefusal() is { } refusal) return refusal;
        if (snapshot.BindingProblem is { } problem) return problem;
        if (snapshot.Mount is { } projected) return projected.ChangeRefusal;
        if (!IsWritableObject(snapshot))
            return PermissionsMsg.ChangingModeRequiresBoundFileDirectoryText;
        if (snapshot.Owner.Value is null) return PermissionsMsg.FileCatCouldNotReadOriginalObjectsText;
        if (!IsEffectiveOwner(snapshot)) return PermissionsMsg.OriginalObjectNotOwnedByThisText;
        var sections = SecuritySections(snapshot.Binding!);
        try
        {
            ValidateKnownAcl(snapshot);
            _ = RequireRevision(snapshot, sections);
            return null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException) { return ErrorText.ForPeople(error); }
    }

    internal static ushort PreviewMode(PermissionSnapshot snapshot, ChangePermissionMode change) =>
        ProjectMode(snapshot, change, acceptSetIdClear: true, out _);

    internal static PermissionSnapshot PreviewAccessChange(PermissionSnapshot snapshot, PermissionDelta change) => change switch
    {
        ChangePermissionMode mode => ForecastMode(snapshot, mode, acceptSetIdClear: true, out _),
        ChangePosixAcl { IsDefault: false } access => ForecastAccess(snapshot, access, acceptSetIdClear: true),
        ChangePosixAcl defaults => ForecastDefaults(snapshot, defaults),
        _ => throw Fault.New<NotSupportedException>(PermissionsMsg.SelectSupportedAccessModeChangeText)
    };

    internal static (ReviewedPermissionTarget Target, PermissionSnapshot Expected) PrepareTarget(PermissionInspection inspection, ItemRef source,
        PermissionDraft draft, bool acceptSetIdClear, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ReviewedPermissionOperation.ProcessRefusal() is { } refusal) throw Fault.New<UnauthorizedAccessException>(refusal);
        var original = inspection.Snapshot;
        RequireUnprotected(original);
        if (!IsWritableObject(original) || original.Subject.RawLocator != source.FileSystemPath)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThisChangeRequiresRetainedFileDirectoryText);
        if (!IsEffectiveOwner(original)) throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.OriginalObjectNotOwnedByThisText);
        var binding = original.Binding!;
        bool editDefaults = draft.Scope == PermissionScope.DefaultsForNewChildren;
        if (editDefaults)
        {
            if (binding.Identity.Kind != PermissionObjectKind.Directory || draft.Changes.IsDefaultOrEmpty ||
                draft.Changes is not [ChangePosixAcl { IsDefault: true }])
                throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewOneDefaultAclChangeSelectedText);
        }
        else if (draft.Scope != PermissionScope.Objects || draft.Changes.IsDefaultOrEmpty || draft.Changes.Length > 2 ||
            draft.Changes.Any(change => change is not (ChangePermissionMode or ChangePosixAcl { IsDefault: false } or ChangePermissionTimes)) ||
            draft.Changes.Count(change => change is not ChangePermissionTimes) > 1 || draft.Changes.Count(change => change is ChangePermissionTimes) > 1)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewSingleAccessModeChangeOptionalText);

        bool security = draft.Changes.Any(change => change is ChangePermissionMode or ChangePosixAcl);
        var sections = security ? SecuritySections(binding) : PermissionSections.Owner;
        if (draft.Changes.Any(change => change is ChangePermissionTimes)) sections |= PermissionSections.Times;
        var startingRevision = RequireRevision(original, sections);
        var expected = original;
        var components = ImmutableArray.CreateBuilder<ReviewedPermissionComponent>(draft.Changes.Length);
        foreach (var change in draft.Changes.OrderBy(change => change is ChangePermissionTimes))
        {
            var before = RequireRevision(expected, sections);
            var stage = ProjectObjectChange(expected, change, acceptSetIdClear);
            expected = stage.Expected;
            components.Add(new(stage.Change, before, RequireRevision(expected, sections), stage.NativeCall));
        }
        return BindPreparedTarget(inspection, source, expected, components.MoveToImmutable(), startingRevision, ct, editDefaults);
    }

    private static PermissionChangeStage ProjectObjectChange(PermissionSnapshot snapshot, PermissionDelta change, bool acceptSetIdClear)
    {
        switch (change)
        {
            case ChangePermissionMode { Bits: <= PermissionBits, TouchedBits: <= PermissionBits } mode:
                var expected = ForecastMode(snapshot, mode, acceptSetIdClear, out ushort requested);
                return new(new ChangePermissionMode(requested, PermissionBits), expected, NativeCallText.Of("fchmodat2", NativeCallTarget.HeldDescriptor));
            case ChangePosixAcl { IsDefault: false } access:
                return new(access, ForecastAccess(snapshot, access, acceptSetIdClear), NativeCallText.Of("setxattr", NativeCallTarget.HeldDescriptor));
            case ChangePosixAcl defaults:
                return new(defaults, ForecastDefaults(snapshot, defaults), NativeCallText.Of(defaults.Entries.IsEmpty
                    ? "removexattr" : "setxattr", NativeCallTarget.HeldDescriptor, PermissionsMsg.WorkDefaultAclText));
            case ChangePermissionTimes { Modified: { } modified, Created: null } when CanWriteModifiedTime(modified):
                return new(change, snapshot with { Times = snapshot.Times! with { Value = new(modified.ToUniversalTime(), null) } },
                    NativeCallText.Of("utimensat", NativeCallTarget.HeldDescriptor));
            default:
                throw Fault.New<NotSupportedException>(PermissionsMsg.ThisComponentUnavailableReviewedLinuxObjectText);
        }
    }

    private static (ReviewedPermissionTarget Target, PermissionSnapshot Expected) BindPreparedTarget(PermissionInspection inspection,
        ItemRef source, PermissionSnapshot expected, ImmutableArray<ReviewedPermissionComponent> components, PermissionRevision startingRevision,
        CancellationToken ct, bool editDefaults = false, LinuxGroupAuthority? groupAuthority = null, bool reviewProtection = false)
    {
        var original = inspection.Snapshot;
        var binding = original.Binding!;
        var sections = startingRevision.Sections;
        var final = RequireRevision(expected, sections);
        var mutation = inspection.TransferLease<LinuxBoundPermission>() ??
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisLinuxPermissionBindingHasAlreadyText);
        try
        {
            if (editDefaults && !mutation.DefaultWritesEnabled)
                throw Fault.New<NotSupportedException>(PermissionsMsg.LinuxDefaultAclWriterHasNotText);
            if (groupAuthority is not null) mutation.AdmitGroupReview(groupAuthority);
            if (reviewProtection) mutation.AdmitProtectionReview(ct);
            var current = mutation.CheckCurrent(sections, ct);
            if (binding != current.Binding || startingRevision != RequireRevision(current, sections))
                throw new PermissionBindingConflictException(PermissionsMsg.CurrentStateChangedSinceInspectionText);
            return (new(source, original.Subject, binding, components, final, mutation), expected);
        }
        catch
        {
            mutation.Dispose();
            throw;
        }
    }

    internal static bool CanWriteModifiedTime(DateTimeOffset modified) => modified.UtcDateTime.Year is >= 1970 and <= 2445;

    private static PermissionSections SecuritySections(PermissionBinding binding) => binding.PosixAclDisabled
        ? FileSecurity & ~PermissionSections.Access
        : binding.Identity.Kind == PermissionObjectKind.Directory ? FileSecurity | PermissionSections.Defaults : FileSecurity;

    private static bool IsWritableObject(PermissionSnapshot snapshot) => OperatingSystem.IsLinux() &&
        snapshot.Binding is { ReadOnly: false, LinkCount: > 0, Identity.Kind: PermissionObjectKind.File or PermissionObjectKind.Directory } binding &&
        SupportsMount(binding.FileSystem, additionalFileSystems: true) &&
        snapshot.Subject.LinkPolicy == PermissionLinkPolicy.NoFollow;

    private static bool IsEffectiveOwner(PermissionSnapshot snapshot) => snapshot.Owner.Value is { } owner &&
        owner.Id == GetEffectiveUid().ToString(CultureInfo.InvariantCulture);

    private static PermissionRevision RequireRevision(PermissionSnapshot snapshot, PermissionSections sections) =>
        PermissionRevision.Read(snapshot, sections) ??
        throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewedChangeDependsSecurityTimeInformationText);

    private static PermissionSnapshot ForecastMode(PermissionSnapshot snapshot, ChangePermissionMode change, bool acceptSetIdClear, out ushort requested,
        bool? mayRetainSetGroupId = null)
    {
        ValidateKnownAcl(snapshot);
        ushort projected = ProjectMode(snapshot, change, acceptSetIdClear, out requested, mayRetainSetGroupId);
        var access = snapshot.Access;
        if (access.Value?.Acl is PosixAcl acl)
            access = access with { Value = new(LinuxPermissionAcl.WithMode(acl, projected, snapshot.Subject.Authority.Id)) };
        return snapshot with { Mode = snapshot.Mode with { Value = projected }, Access = access };
    }

    private static ushort ProjectMode(PermissionSnapshot snapshot, ChangePermissionMode change, bool acceptSetIdClear, out ushort requested,
        bool? mayRetainSetGroupId = null)
    {
        ushort oldMode = snapshot.Mode.Value!.Value;
        requested = (ushort)((oldMode & ~change.TouchedBits) | (change.Bits & change.TouchedBits));
        return requested == oldMode ? oldMode : ForecastSetId(snapshot, requested, change.TouchedBits, acceptSetIdClear, mayRetainSetGroupId);
    }

    private static PermissionSnapshot ForecastAccess(PermissionSnapshot snapshot, ChangePosixAcl change, bool acceptSetIdClear,
        bool? mayRetainSetGroupId = null)
    {
        if (snapshot.Binding?.PosixAclDisabled == true) throw Fault.New<NotSupportedException>(PermissionsMsg.ThisFilesystemHasPosixACLsDisabledText);
        ValidateKnownAcl(snapshot);
        ushort oldMode = snapshot.Mode.Value!.Value;
        var acl = LinuxPermissionAcl.Encode(change.Entries, snapshot.Subject.Authority.Id);
        ushort projected = LinuxPermissionAcl.ProjectMode(acl, oldMode);
        var access = acl.Entries.Length == 3
            ? snapshot.Access with { Status = PermissionReadStatus.Absent, Value = null }
            : snapshot.Access with { Status = PermissionReadStatus.Present, Value = new(acl) };
        var current = snapshot with { Mode = snapshot.Mode with { Value = projected }, Access = access };
        var sections = PermissionSections.Mode | PermissionSections.Access;
        if (RequireRevision(current, sections) != RequireRevision(snapshot, sections))
            current = current with { Mode = snapshot.Mode with { Value = ForecastSetId(snapshot, projected, 0, acceptSetIdClear, mayRetainSetGroupId) } };
        return current;
    }

    private static PermissionSnapshot ForecastDefaults(PermissionSnapshot snapshot, ChangePosixAcl change)
    {
        if (snapshot.Binding?.PosixAclDisabled == true) throw Fault.New<NotSupportedException>(PermissionsMsg.ThisFilesystemHasPosixACLsDisabledText);
        ValidateKnownAcl(snapshot);
        if (snapshot.Binding?.Identity.Kind != PermissionObjectKind.Directory ||
            snapshot.Defaults.Status != PermissionReadStatus.Absent && snapshot.Defaults.Value?.Acl is not PosixAcl)
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectedDirectorysCurrentDefaultAclCouldText);
        if (change.Entries.IsDefault)
            throw Fault.New<InvalidDataException>(PermissionsMsg.DefaultAclEditRequiresSuppliedRuleText);
        if (change.Entries.IsEmpty)
            return snapshot with { Defaults = snapshot.Defaults with { Status = PermissionReadStatus.Absent, Value = null } };
        var acl = LinuxPermissionAcl.Encode(change.Entries, snapshot.Subject.Authority.Id);
        return snapshot with { Defaults = snapshot.Defaults with { Status = PermissionReadStatus.Present, Value = new(acl) } };
    }

    private static void ValidateKnownAcl(PermissionSnapshot snapshot)
    {
        if (snapshot.Binding?.PosixAclDisabled == true && snapshot.Model == PermissionModel.UnixMode) return;
        // A denied, failed or unsupported read (a seccomp policy that refuses getxattr, say) is not an ACL with unknown rules.
        if (snapshot.Access.Status is not (PermissionReadStatus.Present or PermissionReadStatus.Absent))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThisChangeDependsAccessAclFileCatText);
        if ((snapshot.Access.Status != PermissionReadStatus.Absent && snapshot.Access.Value?.Acl is not PosixAcl) ||
            snapshot.Defaults.Value?.Acl is OpaquePermissionAcl)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThisChangeDependsPosixAclWithText);
    }

    private static ushort ForecastSetId(PermissionSnapshot snapshot, ushort requested, ushort touched, bool acceptClear,
        bool? mayRetainSetGroupId = null)
    {
        if ((requested & SetGroupId) != 0 && !(mayRetainSetGroupId ?? MayRetainSetGroupId(snapshot)))
        {
            if ((touched & SetGroupId) != 0)
                throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.KernelWouldClearRequestedSetGroupText);
            requested &= unchecked((ushort)~SetGroupId);
        }
        if (!acceptClear && (snapshot.Mode.Value!.Value & SetIdBits & ~requested) != 0)
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ReviewAcceptClearingExistingSetIdText);
        return requested;
    }

    private static bool MayRetainSetGroupId(PermissionSnapshot snapshot)
    {
        if (!uint.TryParse(snapshot.Group.Value?.Id, NumberStyles.None, CultureInfo.InvariantCulture, out uint group))
            throw Fault.New<NotSupportedException>(PermissionsMsg.FileGroupCouldNotVerifiedText);
        if (GetEffectiveGid() == group) return true;
        int count = GetGroups(0, null);
        if (count is < 0 or > 65536) throw Fault.New<IOException>(PermissionsMsg.CurrentSupplementaryGroupsCouldNotVerifiedText);
        var groups = new uint[count];
        fixed (uint* ids = groups)
            if (GetGroups(groups.Length, ids) != count) throw Fault.New<IOException>(PermissionsMsg.CurrentSupplementaryGroupsChangedDuringReviewText);
        if (groups.Contains(group)) return true;
        int* header = stackalloc int[2] { 0x20080522, 0 };
        uint* capabilities = stackalloc uint[6];
        if (CapGet(header, capabilities) != 0) throw Fault.New<IOException>(PermissionsMsg.CurrentFileSetIdCapabilityCouldText);
        return (capabilities[0] & (1u << 4)) != 0; // CAP_FSETID
    }

    private sealed class LinuxBoundPermission(PermissionSubject subject, PermissionBinding binding, SafeFileHandle pin,
        string[] names, Stamp[] ancestry, bool qualifyDefaultWrites, bool qualifyGroupWrites, bool additionalFileSystems,
        bool qualifyProtectionWrites, Stamp[]? treeParent) : IBoundPermissionMutation
    {
        private Stamp? _checked;
        private LinuxGroupAuthority? _groupAuthority;
        private LinuxGroupAuthority? _flagAuthority;
        private SafeFileHandle? _flagsHandle;
        private uint? _checkedFlags;
        private int? _resetFromDepth;
        internal bool DefaultWritesEnabled => qualifyDefaultWrites;
        internal Stamp[] TreeAncestry => ancestry;
        internal void PreserveTreeResetProtection(int sourceDepth) => _resetFromDepth = sourceDepth;

        internal Stamp EnumerateTree(Action<string?, ulong> visit, CancellationToken ct)
        {
            var before = ReadStamp(pin);
            UnixArchiveNative.EnumerateSelectionNames(pin, visit, ct);
            if (ReadStamp(pin) != before)
                throw new ReadFailure(PermissionReadStatus.Stale, PermissionsMsg.DirectoryChangedWhileCapturingItsEntriesText);
            return before;
        }

        internal void ConfirmTreeListing(Stamp listing)
        {
            try
            {
                if (ReadStamp(pin) == listing) return;
            }
            catch (ReadFailure) { }
            throw new PermissionBindingConflictException(PermissionsMsg.DirectoryChangedWhileCapturingItsEntriesReviewText);
        }

        internal Stamp ReadTreeChild(string name, ulong inode)
        {
            using var child = OpenSameMountChild(pin, name, PinFlags, PermissionStep.BindDirectoryEntry);
            var facts = ReadStamp(child);
            if (facts.Mount != ancestry[^1].Mount || facts.Device != ancestry[^1].Device)
                throw new ReadFailure(PermissionReadStatus.Unsupported, PermissionsMsg.EntryCrossesMountBtrfsSubvolumeBoundaryText, 18); // EXDEV
            if (facts.Inode != inode)
                throw new ReadFailure(PermissionReadStatus.Stale, PermissionsMsg.DirectoryEntryChangedDuringReviewText);
            return facts;
        }

        internal LinuxAccessReport CheckEffectiveAccess(CancellationToken cancellation) =>
            CheckBoundAccess(pin, binding, names, ancestry, additionalFileSystems, NamespaceMatches, cancellation);

        internal LinuxBrokerTarget DuplicateBrokerTarget(CancellationToken cancellation)
        {
            var original = ancestry[^1];
            using var proc = OpenOwnProc(out string pid, cancellation);
            var mounts = ReadMounts(proc, pid, cancellation);
            if (!NamespaceMatches(mounts, cancellation, original) || ReadStamp(pin) != original)
                throw new PermissionBindingConflictException(PermissionsMsg.OriginalItemChangedBeforeItCouldText);

            // The broker compares the non-recycled mount ID. The ordinary inspector still uses mountinfo's ID.
            const uint required = Type | Inode | UniqueMountId;
            byte* facts = stackalloc byte[256];
            new Span<byte>(facts, 256).Clear();
            if (Statx(pin, "", AtEmptyPath, required, facts) != 0)
                throw Failure(PermissionStep.ReadHeldMountIdentity, Marshal.GetLastPInvokeError());
            if ((*(uint*)facts & required) != required || *(ulong*)(facts + 144) == 0)
                throw Fault.New<NotSupportedException>(PermissionsMsg.KernelDidNotReturnUniqueMountText);
            var identity = new LinuxBrokerIdentity(*(ulong*)(facts + 144), *(ulong*)(facts + 32),
                *(uint*)(facts + 136), *(uint*)(facts + 140), (ushort)(*(ushort*)(facts + 28) & 0xf000));
            if (identity.Inode != original.Inode || identity.Kind != original.FileKind ||
                ((ulong)identity.DeviceMajor << 32 | identity.DeviceMinor) != original.Device || ReadStamp(pin) != original)
                throw new PermissionBindingConflictException(PermissionsMsg.HeldItemChangedWhileReadingItsText);

            cancellation.ThrowIfCancellationRequested();
            int descriptor = DuplicateBrokerPin(pin, 1030 /* F_DUPFD_CLOEXEC */, 3);
            if (descriptor < 0) throw Failure(PermissionStep.DuplicateDescriptor, Marshal.GetLastPInvokeError());
            return new(subject.RawLocator == "/" ? "/" : subject.RawLocator.TrimEnd('/'),
                identity, new SafeFileHandle((nint)descriptor, ownsHandle: true));
        }

        internal void AdmitGroupReview(LinuxGroupAuthority authority)
        {
            if (!qualifyGroupWrites) throw Fault.New<NotSupportedException>(PermissionsMsg.LinuxGroupWriterAwaitsReleaseQualificationText);
            _groupAuthority = authority;
        }

        internal void AdmitProtectionReview(CancellationToken ct)
        {
            if (!qualifyProtectionWrites || binding.FileSystem != "ext4" || binding.ReadOnly != false)
                throw Fault.New<NotSupportedException>(PermissionsMsg.LinuxInodeProtectionSetterAwaitsReleaseText);
            try
            {
                using var proc = OpenOwnProc(out string pid, ct);
                _flagAuthority = ReadGroupAuthority(proc, pid);
                if ((_flagAuthority.Capabilities & ImmutableCapability) == 0)
                    throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.ChangingInodeProtectionRequiresCaplinuximmutableText);
                _flagsHandle = OpenFlagHandle(proc, pid, pin, ancestry[^1], ct);
            }
            catch (ReadFailure failure) when (failure.Status is PermissionReadStatus.Stale or PermissionReadStatus.Gone)
            {
                throw new PermissionBindingConflictException(ErrorText.ForPeople(failure));
            }
            catch (ReadFailure failure) { throw Fault.New<IOException>(ErrorText.ForPeople(failure)); }
        }

        public PermissionSnapshot CheckCurrent(PermissionSections sections, CancellationToken cancellation)
        {
            _checked = null;
            _checkedFlags = null;
            try
            {
                using var proc = OpenOwnProc(out string pid, cancellation);
                if (_groupAuthority is { } credentials && ReadGroupAuthority(proc, pid) != credentials)
                    throw new PermissionBindingConflictException(PermissionsMsg.FileCatsGroupCredentialsChangedSinceReviewText);
                if (_flagAuthority is { } flagCredentials && ReadGroupAuthority(proc, pid) != flagCredentials)
                    throw new PermissionBindingConflictException(PermissionsMsg.FileCatsInodeProtectionCredentialsChangedSinceText);
                var mounts = ReadMounts(proc, pid, cancellation);
                var observed = ReadBound(sections, proc, pid, mounts, cancellation, out var stamp);
                if (!NamespaceMatches(mounts, cancellation, stamp))
                    throw new PermissionBindingConflictException(PermissionsMsg.OriginalNamespaceChangedAfterInspectionText);
                if ((stamp.Valid & Uid) == 0)
                    throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.StatxDidNotReturnOriginalObjectsText);
                if (GetEffectiveUid() == 0 || stamp.User != GetEffectiveUid())
                    throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.OriginalObjectNotOwnedByThisText);
                if (_flagsHandle is not null && observed.Flags.Value is { KnownBits: uint.MaxValue } flags)
                    _checkedFlags = (uint)flags.Bits;
                _checked = stamp;
                return observed;
            }
            catch (ReadFailure failure) when (failure.Status is PermissionReadStatus.Stale or PermissionReadStatus.Gone)
            {
                throw new PermissionBindingConflictException(ErrorText.ForPeople(failure));
            }
            catch (ReadFailure failure) { throw Fault.New<IOException>(ErrorText.ForPeople(failure)); }
        }

        public PermissionMutationReturn Apply(PermissionDelta change)
        {
            var checkedStamp = _checked;
            _checked = null;
            var checkedFlags = _checkedFlags;
            _checkedFlags = null;
            if (checkedStamp is null) throw Fault.New<InvalidOperationException>(PermissionsMsg.OriginalPermissionsMustRecheckedBeforeCallText);
            try
            {
                if (ReadStamp(pin) != checkedStamp) return new(RejectedBeforeChange: true);
                if (_flagsHandle is not null)
                {
                    if (!HasImmutableCapability()) return new(1, RejectedBeforeChange: true);
                    if (ReadInodeFlags(_flagsHandle) != checkedFlags || ReadStamp(pin) != checkedStamp)
                        return new(RejectedBeforeChange: true, BindingConflict: true, Detail: PermissionsMsg.ReviewedInodeFlagsSecurityStateChangedText);
                }
                if (checkedStamp.Value.Protection != 0 && change is not ChangePermissionFlags)
                    return new(1, RejectedBeforeChange: true); // EPERM
                return change switch
                {
                    ChangePermissionFlags flags when _flagsHandle is not null && checkedFlags is { } current =>
                        ApplyInodeFlags(_flagsHandle, current, flags),
                    ChangePermissionMode { Bits: <= PermissionBits, TouchedBits: PermissionBits } mode =>
                        NativeResult(FchmodAt2(452, pin, "", mode.Bits, AtEmptyPath)),
                    ChangePosixAcl acl when !acl.IsDefault || DefaultWritesEnabled => ApplyAcl(acl, checkedStamp.Value),
                    AssignPermissionPrincipal { IsOwner: false } group when _groupAuthority is { } credentials &&
                        TryGroupId(group.Principal, subject.Authority.Id, out uint gid) && credentials.Includes(gid) =>
                        NativeResult(FchownAt(pin, "", uint.MaxValue, gid, AtEmptyPath)),
                    ChangePermissionTimes { Modified: { } modified, Created: null } => ApplyTime(modified),
                    _ => throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisChangeNotPreparedHeldLinuxText)
                };
            }
            catch (ReadFailure failure) { return new(failure.Error, RejectedBeforeChange: true); }
        }

        private static PermissionMutationReturn ApplyInodeFlags(SafeFileHandle handle, uint current, ChangePermissionFlags change)
        {
            if (change.TouchedBits == 0 || (change.TouchedBits & ~(ulong)InodeProtection) != 0 ||
                (change.Bits & ~change.TouchedBits) != 0)
                throw Fault.New<InvalidOperationException>(PermissionsMsg.OnlyReviewedImmutableAppendOnlyBitsText);
            uint flags = (current & ~(uint)change.TouchedBits) | (uint)change.Bits;
            return NativeResult(InodeFlagIoctl(handle, SetInodeFlags, &flags));
        }

        private PermissionMutationReturn ApplyAcl(ChangePosixAcl change, Stamp checkedStamp)
        {
            var result = new PermissionMutationReturn(RejectedBeforeChange: true);
            bool remove = change.IsDefault && change.Entries.IsEmpty;
            var attribute = change.IsDefault ? DefaultAttribute : AccessAttribute;
            var encoded = remove ? null : LinuxPermissionAcl.Encode(change.Entries, subject.Authority.Id);
            using var proc = OpenOwnProc(out string pid, CancellationToken.None);
            WithProcPin(proc, pid, pin, checkedStamp, CancellationToken.None, entry =>
            {
                if (ReadStamp(pin) != checkedStamp) return;
                if (encoded is null)
                    result = NativeResult(RemoveXattr(entry, attribute));
                else
                    fixed (byte* bytes = encoded.Bytes.AsSpan())
                        result = NativeResult(SetXattr(entry, attribute, bytes, (nuint)encoded.Bytes.Length, 0));
            });
            return result;
        }

        private PermissionMutationReturn ApplyTime(DateTimeOffset modified)
        {
            long seconds = modified.ToUnixTimeSeconds();
            var times = stackalloc TimeSpec[2];
            times[0] = new() { Nanoseconds = 0x3ffffffe }; // UTIME_OMIT preserves atime.
            times[1] = new() { Seconds = seconds, Nanoseconds = modified.UtcTicks % TimeSpan.TicksPerSecond * 100 };
            return NativeResult(UtimensAt(pin, "", times, AtEmptyPath));
        }

        private static PermissionMutationReturn NativeResult(long result)
        {
            if (result == 0) return new();
            int error = Marshal.GetLastPInvokeError();
            // Refusals of a single-inode metadata update: EPERM, E2BIG, EACCES, EINVAL, ENOSPC, EROFS, ERANGE, ENOSYS,
            // EOPNOTSUPP and EDQUOT (an ACL larger than the inode's attribute space, or a quota). The executor still
            // requires a read-back of the original state before it reports the object unchanged.
            return new(error, RejectedBeforeChange: error is 1 or 7 or 13 or 22 or 28 or 30 or 34 or 38 or 95 or 122);
        }

        public PermissionReadBack Observe(PermissionSections sections)
        {
            using var proc = OpenOwnProc(out string pid, CancellationToken.None);
            var mounts = ReadMounts(proc, pid, CancellationToken.None);
            var unflushed = FlushRefusal(mounts);
            var observed = ReadBound(sections, proc, pid, mounts, CancellationToken.None, out _);
            if (unflushed is not null) return new(observed, PermissionVerification.Unavailable, Detail: unflushed);
            bool changed = !NamespaceMatches(mounts, CancellationToken.None);
            return new(observed, PermissionVerification.SameObject, changed, changed
                ? PermissionsMsg.OriginalObjectVerifiedItsHeldDescriptorText : null);
        }

        // The kernel answers a read-back from memory, so a device that fails before the filesystem commits a change can lose
        // it after it read back as applied (ext4 on a failed device: chmod and statx succeed, syncfs fails with EIO, and the
        // mode on disk is unchanged). Ask the object's own filesystem to write its pending changes first; an error leaves
        // the result unverified. Without a readable root on the same mount, the read-back stays the kernel's view.
        private LocalizedText? FlushRefusal(Dictionary<ulong, Mount> mounts)
        {
            var held = ancestry[^1];
            if (!mounts.TryGetValue(held.Mount, out var mount)) return null;
            var (directory, noFollow) = FileSystem.LinuxOpenFlags.Current;
            int fd = Open(mount.Path, directory | noFollow | FileSystem.LinuxOpenFlags.CloseOnExec);
            if (fd < 0) return null;
            using var root = new SafeFileHandle(fd, ownsHandle: true);
            try
            {
                var stamp = ReadStamp(root);
                if (stamp.Mount != held.Mount || stamp.Device != held.Device) return null;
            }
            catch (Exception error) when (error is IOException or ReadFailure) { return null; }
            if (SyncFs(root) == 0) return null;
            int failure = Marshal.GetLastPInvokeError();
            return PermissionsMsg.FilesystemCouldNotWriteItsPendingText(failure);
        }

        private PermissionSnapshot ReadBound(PermissionSections sections, SafeFileHandle proc, string pid, Dictionary<ulong, Mount> mounts,
            CancellationToken ct, out Stamp stamp)
        {
            stamp = ReadStamp(pin);
            if (stamp.Identity != ancestry[^1].Identity || (stamp.Valid & ChangeTime) == 0)
                throw new PermissionBindingConflictException(PermissionsMsg.HeldObjectCouldNotCorroborateItsText);
            var mount = AdmitMount(pin, stamp, mounts, binding.MountRoot, additionalFileSystems);
            if (mount.FileSystem != binding.FileSystem || mount.PosixAclDisabled != binding.PosixAclDisabled)
                throw new PermissionBindingConflictException(PermissionsMsg.MountedFilesystemItsAclPolicyChangedAfterText);
            var observed = ReadSnapshot(subject, binding with { ReadOnly = mount.ReadOnly }, pin, stamp, proc, pid, sections, ct,
                _flagsHandle, qualifyProtectionWrites);
            if (ReadStamp(pin) != stamp)
                throw new PermissionBindingConflictException(PermissionsMsg.HeldObjectChangedWhileReadingRequestedText);
            return observed;
        }

        private bool NamespaceMatches(Dictionary<ulong, Mount> mounts, CancellationToken ct, Stamp? stamp = null)
        {
            try
            {
                using var fresh = Walk(names, mounts, additionalFileSystems, ct, out var current, out _, treeParent);
                return (!stamp.HasValue || current[^1] == stamp) && ancestry.Select(value => value.Identity).SequenceEqual(current.Select(value => value.Identity)) &&
                    (_resetFromDepth is not { } depth || current.Skip(depth).All(value => value.ResetUnprotected == true));
            }
            catch (ReadFailure) { return false; }
        }

        public void Dispose()
        {
            _flagsHandle?.Dispose();
            pin.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec { public long Seconds, Nanoseconds; }

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUid();
    [LibraryImport("libc", EntryPoint = "getegid")]
    private static partial uint GetEffectiveGid();
    [LibraryImport("libc", EntryPoint = "getgroups", SetLastError = true)]
    private static partial int GetGroups(int count, uint* groups);
    [LibraryImport("libc", EntryPoint = "capget", SetLastError = true)]
    private static partial int CapGet(int* header, uint* capabilities);
    [LibraryImport("libc", EntryPoint = "syscall", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial long FchmodAt2(long syscall, SafeFileHandle pin, string name, uint mode, int flags);
    [LibraryImport("libc", EntryPoint = "utimensat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UtimensAt(SafeFileHandle pin, string name, TimeSpec* times, int flags);
    [LibraryImport("libc", EntryPoint = "setxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int SetXattr(string name, string attribute, byte* buffer, nuint length, int flags);
    [LibraryImport("libc", EntryPoint = "removexattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RemoveXattr(string name, string attribute);
}
