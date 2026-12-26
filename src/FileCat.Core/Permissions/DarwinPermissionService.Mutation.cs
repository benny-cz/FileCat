using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Permissions;

internal sealed unsafe partial class DarwinPermissionService
{
    private const ushort PermissionBits = 0xfff, SetGroupId = 0x400, SetId = 0xc00;
    private const uint FinderHidden = MacFinderHidden.Hidden, CreateTime = 0x200, ModifyTime = 0x400;
    private const int AtNoFollowAny = 0x800;
    private const uint FsNoFollowAny = 0x800;
    private const PermissionSections WriteSecuritySections = PermissionSections.Owner | PermissionSections.Group |
        PermissionSections.Mode | PermissionSections.Access | PermissionSections.Flags;
    internal static LocalizedText ParentRelativeReviewNotice => PermissionsMsg.ParentRelativeReviewNoticeText;

    internal static LocalizedText? ModeRefusal(PermissionSnapshot snapshot) => snapshot.BindingProblem ??
        (snapshot.Capabilities.FirstOrDefault(capability => capability is { Section: PermissionSections.Mode, Action: PermissionAction.Change }) is { } mode
            ? mode.Availability == PermissionAvailability.Available ? null : mode.Reason ?? PermissionsMsg.DarwinModeChangeUnavailableText
            : PermissionsMsg.DarwinModeChangeNotInspectedText);

    private PermissionSnapshot PrepareWriteAvailability(PermissionSnapshot snapshot, PermissionSections sections, SafeFileHandle parent,
        FileIdentity parentIdentity, string leaf, Mount mount, Entry entry, ref SafeFileHandle? descriptor)
    {
        var route = DarwinBindingRoute.None;
        var basicRefusal = CommonWriteRefusal(snapshot, mount, entry);
        LocalizedText? refusal = basicRefusal;
        bool canTryParent = basicRefusal is null && qualifyParentWrites && snapshot.Binding?.Identity.Kind != PermissionObjectKind.VolumeRoot;
        // A checked parent remains valid if a reviewed mode grants both read and write access on HFS+.
        bool preferParent = canTryParent && mount.Type == "hfs" && entry.Kind == PermissionObjectKind.File;
        if (preferParent) TryParent();
        if (route == DarwinBindingRoute.None && basicRefusal is null && qualifyDescriptorWrites && CanOpenMetadataDescriptor(entry, snapshot.Access))
        {
            bool openedHere = descriptor is null;
            try
            {
                CheckExchangeAdmission(snapshot);
                descriptor ??= OpenMetadataDescriptor(parent, leaf, entry.Kind);
                if (ReadMount(descriptor) != mount || ReadEntry(descriptor, null) != entry)
                    throw new ReadFailure(PermissionReadStatus.Stale, PermissionsMsg.OpenedDescriptorDoesNotIdentifyInspectedText);
                var held = ReadSnapshot(snapshot.Subject, snapshot.Binding!, sections, descriptor, null, entry, mount);
                if (RequireRevision(snapshot, WriteSecuritySections) != RequireRevision(held, WriteSecuritySections))
                    throw new ReadFailure(PermissionReadStatus.Stale, PermissionsMsg.DescriptorSecurityDoesNotMatchOriginalText);
                route = DarwinBindingRoute.Descriptor;
                snapshot = held;
                refusal = null;
            }
            catch (ReadFailure error) when (error.Status is PermissionReadStatus.Denied or PermissionReadStatus.Unsupported)
            { refusal = ErrorText.ForPeople(error); }
            catch (NotSupportedException error) { refusal = ErrorText.ForPeople(error); }
            finally
            {
                if (openedHere && route != DarwinBindingRoute.Descriptor)
                { descriptor?.Dispose(); descriptor = null; }
            }
        }

        if (route == DarwinBindingRoute.None && canTryParent && !preferParent) TryParent();

        if (route == DarwinBindingRoute.None) refusal ??= WritesEnabled
            ? PermissionsMsg.NoQualifiedMacOSWriterCanBindText : PermissionsMsg.ModeWritesMacOSAwaitReleaseQualificationText;
        snapshot = PermissionSnapshots.WithCapabilities(snapshot, sections);
        if (refusal is null && snapshot.Flags.Value is { } flags)
        {
            ulong writable = qualifyProtectionWrites ? FinderHidden | UserProtection : FinderHidden;
            snapshot = snapshot with { Flags = snapshot.Flags with { Value = flags with { WritableBits = writable } } };
        }
        return snapshot with { Binding = snapshot.Binding! with { DarwinRoute = route }, Capabilities = snapshot.Capabilities.Select(capability =>
        {
            if (capability.Action != PermissionAction.Change || capability.Availability != PermissionAvailability.NotQualified) return capability;
            if (capability.Section is PermissionSections.Mode or PermissionSections.Times or PermissionSections.Flags)
                return capability with { Availability = refusal is null ? PermissionAvailability.Available : PermissionAvailability.NotQualified, Reason = refusal };
            if (capability.Section == PermissionSections.Access && qualifyAclWrites && refusal is null &&
                ((entry.Flags & UserProtection) == 0 || qualifyProtectionWrites) &&
                (snapshot.Access.Value?.Acl is not DarwinAcl acl || acl.Entries.Length <= DarwinPermissionAcl.NativeEntryLimit))
                return capability with { Availability = PermissionAvailability.Available, Reason = null };
            if (capability.Section == PermissionSections.Group && qualifyGroupWrites && refusal is null)
                return capability with { Availability = PermissionAvailability.Available, Reason = null };
            return capability;
        }).ToImmutableArray() };

        void TryParent()
        {
            try
            {
                _ = ReadAdmittedParent(parent, parentIdentity, mount, EffectiveUser(), snapshot.Subject.Authority.Id);
                AdmitEntry(snapshot, entry, EffectiveUser(), expectedWritableDirectory: null);
                route = DarwinBindingRoute.ParentRelative;
                refusal = null;
            }
            catch (Exception error) when (error is IOException or ReadFailure or NotSupportedException or UnauthorizedAccessException)
            { refusal = ErrorText.ForPeople(error); }
        }

    }

    private static LocalizedText? CommonWriteRefusal(PermissionSnapshot snapshot, Mount mount, Entry entry)
    {
        if (ReviewedPermissionOperation.ProcessRefusal() is { } refusal) return refusal;
        if (snapshot.Subject.LinkPolicy != PermissionLinkPolicy.NoFollow || snapshot.Binding is not { FileSystem: "apfs" or "hfs", ReadOnly: false })
            return PermissionsMsg.ThisRouteRequiresOriginalEntryWritableText;
        uint user = EffectiveUser();
        if ((mount.Flags & MountIgnoreOwnership) != 0 || (mount.Owner != 0 && mount.Owner != user))
            return PermissionsMsg.ThisRouteRequiresVolumeThatHonorsText;
        if (entry.Owner != user) return PermissionsMsg.ThisRouteRequiresCurrentUserToText;
        if ((entry.Flags & SystemProtection) != 0) return PermissionsMsg.SystemFileProtectionReadOnlyOrdinaryText;
        // A cloud placeholder: its provider owns the item until it is downloaded, as for trees and access checks.
        if ((entry.Flags & MacMaterializationPolicy.DatalessFlag) != 0)
            return PermissionsMsg.ThisItemCloudPlaceholderThatNotText;
        return PermissionRevision.Read(snapshot, WriteSecuritySections) is null
            ? PermissionsMsg.ThisRouteRequiresOriginalModeOwnerText : null;
    }

    internal static PermissionSnapshot PreviewMode(PermissionSnapshot snapshot, ChangePermissionMode change) =>
        ProjectMode(snapshot, change, acceptSetIdClear: true);

    internal static LocalizedText? TimeReviewRefusal(PermissionSnapshot snapshot, ChangePermissionTimes times)
    {
        try { _ = ReviewTimes(snapshot, times); return null; }
        catch (NotSupportedException error) { return ErrorText.ForPeople(error); }
    }

    internal static (ReviewedPermissionOperation Review, PermissionSnapshot Expected) Prepare(PermissionInspection inspection,
        ItemRef source, PermissionDraft draft, bool acceptSetIdClear, CancellationToken ct, DarwinGroupAuthority? groupAuthority = null)
    {
        var prepared = PrepareTarget(inspection, source, draft, acceptSetIdClear, ct, groupAuthority);
        try { return (new(PermissionScope.Objects, [prepared.Target]), prepared.Expected); }
        catch { prepared.Target.Mutation.Dispose(); throw; }
    }

    internal static (ReviewedPermissionTarget Target, PermissionSnapshot Expected) PrepareTarget(PermissionInspection inspection,
        ItemRef source, PermissionDraft draft, bool acceptSetIdClear, CancellationToken ct, DarwinGroupAuthority? groupAuthority = null)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = inspection.Snapshot;
        if (ModeRefusal(snapshot) is { } refusal) throw Fault.New<NotSupportedException>(refusal);
        if (snapshot.Subject.RawLocator != source.FileSystemPath || draft.Scope != PermissionScope.Objects ||
            draft.Changes.IsDefaultOrEmpty || draft.Changes.Length > 4 || draft.Changes.Select(delta => delta.Section).Distinct().Count() != draft.Changes.Length ||
            draft.Changes.Any(delta => delta is not (ChangePermissionMode or ChangePermissionTimes or ChangePermissionFlags or DarwinAclDelta or AssignPermissionPrincipal { IsOwner: false })))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewOriginalObjectsGroupModeTimesText);
        bool assignsGroup = draft.Changes.Any(change => change is AssignPermissionPrincipal);
        if (assignsGroup || draft.Changes.Any(change => change is DarwinAclDelta))
        {
            if (assignsGroup && (groupAuthority is null || !GroupAuthorityMatches(groupAuthority, ct)))
                throw new PermissionBindingConflictException(PermissionsMsg.OrdinaryMacOSGroupCredentialChangedReviewText);
            var plan = PreviewAccessChanges(snapshot, draft, groupAuthority);
            if (plan.NeedsSetIdConsent && !acceptSetIdClear)
                throw Fault.New<InvalidOperationException>(PermissionsMsg.AcceptReviewedSetIdEffectsBeforeText);
            if (plan.Stages.IsEmpty) throw Fault.New<InvalidOperationException>(PermissionsMsg.RequestedPermissionsAlreadyMatchText);
            var baseline = RequireRevision(snapshot, WriteSecuritySections);
            var prior = baseline;
            var preceding = snapshot;
            var reviewed = ImmutableArray.CreateBuilder<ReviewedPermissionComponent>(plan.Stages.Length);
            foreach (var stage in plan.Stages)
            {
                var after = RequireRevision(stage.Expected, WriteSecuritySections);
                var change = stage.Change is DarwinAclDelta acl
                    ? PrepareAcl(preceding, acl, ProjectAcl(preceding, acl).Payload) : stage.Change;
                reviewed.Add(new(change, prior, after, stage.NativeCall));
                preceding = stage.Expected;
                prior = after;
            }
            return BindTarget(inspection, source, baseline, plan.Expected, reviewed.MoveToImmutable(), ct, assignsGroup ? groupAuthority : null);
        }

        PermissionBinding binding = snapshot.Binding!;
        bool descriptor = binding.DarwinRoute == DarwinBindingRoute.Descriptor;
        var sections = WriteSecuritySections;
        if (draft.Changes.Any(delta => delta is ChangePermissionTimes)) sections |= PermissionSections.Times;
        var original = RequireRevision(snapshot, sections);
        var expected = snapshot;
        var order = OrderDarwinChanges(snapshot, draft.Changes);
        var components = ImmutableArray.CreateBuilder<ReviewedPermissionComponent>(order.Length);
        foreach (var delta in order)
        {
            var before = RequireRevision(expected, sections);
            var change = delta;
            LocalizedText nativeCall;
            switch (delta)
            {
                case ChangePermissionMode mode:
                    expected = ProjectMode(expected, mode, acceptSetIdClear);
                    change = new ChangePermissionMode(expected.Mode.Value!.Value, PermissionBits);
                    nativeCall = NativeCallText.Darwin(descriptor, "fchmod", "fchmodat");
                    break;
                case ChangePermissionTimes times when times.Modified is not null || times.Created is not null:
                    var requested = ReviewTimes(expected, times);
                    var observed = expected.Times!;
                    var current = observed.Value!.Value;
                    change = requested;
                    expected = expected with { Times = observed with { Value = new(requested.Modified ?? current.Modified, requested.Created ?? current.Created) } };
                    nativeCall = NativeCallText.Darwin(descriptor, "fsetattrlist", "setattrlistat", PermissionsMsg.WorkTimesText);
                    break;
                case ChangePermissionFlags flags:
                    expected = PreviewFlags(expected, flags);
                    nativeCall = DescribeFlagCall(flags, descriptor);
                    break;
                default:
                    throw Fault.New<NotSupportedException>(PermissionsMsg.ThisRouteChangesOnlyModeSelectedText);
            }
            components.Add(new(change, before, RequireRevision(expected, sections), nativeCall));
        }
        if (binding.DarwinRoute == DarwinBindingRoute.ParentRelative && binding.Identity.Kind == PermissionObjectKind.Directory && draft.Changes.Length > 1 &&
            (expected.Mode.Value.GetValueOrDefault() & GroupOrOtherWrite) != 0)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ApplyPermissionChangeSeparatelyBecauseItText);

        return BindTarget(inspection, source, original, expected, components.MoveToImmutable(), ct);
    }

    private static (ReviewedPermissionTarget Target, PermissionSnapshot Expected) BindTarget(PermissionInspection inspection,
        ItemRef source, PermissionRevision original, PermissionSnapshot expected, ImmutableArray<ReviewedPermissionComponent> reviewed,
        CancellationToken ct, DarwinGroupAuthority? groupAuthority = null)
    {
        var snapshot = inspection.Snapshot;
        var binding = snapshot.Binding!;
        var pin = inspection.TransferLease<InspectionPin>() ?? throw Fault.New<InvalidOperationException>(PermissionsMsg.ThisDarwinPermissionBindingHasReleasedText);
        IBoundPermissionMutation? mutation = null;
        try
        {
            mutation = binding.DarwinRoute switch
            {
                DarwinBindingRoute.Descriptor when pin.Descriptor is { } handle => new DescriptorMutation(snapshot.Subject, binding, pin, handle, EffectiveUser(), reviewed, groupAuthority),
                DarwinBindingRoute.ParentRelative => new ParentMutation(snapshot.Subject, binding, pin, EffectiveUser(), reviewed, groupAuthority),
                _ => throw Fault.New<InvalidOperationException>(PermissionsMsg.ReviewedDarwinWriteLacksItsOriginalText)
            };
            var current = mutation.CheckCurrent(original.Sections, ct);
            if (original != RequireRevision(current, original.Sections))
                throw new PermissionBindingConflictException(PermissionsMsg.OriginalDarwinPermissionsChangedSinceInspectionText);
            return (new(source, snapshot.Subject, binding, reviewed, RequireRevision(expected, original.Sections), mutation), expected);
        }
        catch
        {
            if (mutation is null) pin.Dispose(); else mutation.Dispose();
            throw;
        }
    }

    private static PermissionSnapshot ProjectMode(PermissionSnapshot snapshot, ChangePermissionMode change, bool acceptSetIdClear, bool? groupMember = null)
    {
        if (snapshot.Mode.Value is not { } original || change.Bits > PermissionBits || change.TouchedBits > PermissionBits)
            throw Fault.New<NotSupportedException>(PermissionsMsg.EnterSupportedBsdModeText);
        ushort mode = (ushort)((original & ~change.TouchedBits) | (change.Bits & change.TouchedBits));
        if (mode != original && (snapshot.Flags.Value.GetValueOrDefault().Bits & (UserProtection | SystemProtection)) != 0)
            throw Fault.New<NotSupportedException>(ActiveProtectionRefusal);
        if (mode != original && (mode & SetGroupId) != 0 && !(groupMember ?? InFileGroup(snapshot)))
            throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.MacOSRequiresMembershipFilesGroupToText);
        if (!acceptSetIdClear && (original & SetId & ~mode) != 0)
            throw Fault.New<InvalidOperationException>(PermissionsMsg.ReviewAcceptClearingExistingSetIdText);
        var projected = snapshot with { Mode = snapshot.Mode with { Value = mode } };
        if (snapshot.Binding?.DarwinRoute == DarwinBindingRoute.Descriptor) CheckExchangeAdmission(projected);
        return projected;
    }

    private static bool InFileGroup(PermissionSnapshot snapshot)
    {
        if (!uint.TryParse(snapshot.Group.Value?.Id, NumberStyles.None, CultureInfo.InvariantCulture, out uint group)) return false;
        return EffectiveGroup() == group || ReadGroupIds().AsSpan().Contains(group);
    }

    private static DateTimeOffset? ReviewTime(DateTimeOffset? time, string fileSystem)
    {
        if (time is not { } value) return null;
        long seconds = value.ToUnixTimeSeconds();
        if (fileSystem == "hfs")
        {
            const long hfsEpoch = -2082844800;
            if (seconds < hfsEpoch || seconds - hfsEpoch > uint.MaxValue)
                throw Fault.New<NotSupportedException>(PermissionsMsg.RequestedDateCannotStoredThisHfsText);
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        long ticks = value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        if (ticks < long.MinValue / 100 || ticks > long.MaxValue / 100)
            throw Fault.New<NotSupportedException>(PermissionsMsg.RequestedDateCannotStoredThisApfsText);
        return value.ToUniversalTime();
    }

    private static ChangePermissionTimes ReviewTimes(PermissionSnapshot snapshot, ChangePermissionTimes times)
    {
        if (snapshot.Binding is not { } binding || snapshot.Times?.Value is not { Modified: not null, Created: { } originalCreation })
            throw Fault.New<NotSupportedException>(PermissionsMsg.OriginalFileTimesCouldNotVerifiedText);
        var modified = ReviewTime(times.Modified, binding.FileSystem);
        var created = ReviewTime(times.Created, binding.FileSystem);
        // Darwin lowers ATTR_CMN_CRTIME when a new ATTR_CMN_MODTIME predates it.
        if (modified is { } change && change < (created ?? originalCreation))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThisModificationTimeWouldChangeCreationText);
        return new(modified, created);
    }

    private static PermissionRevision RequireRevision(PermissionSnapshot snapshot, PermissionSections sections) =>
        PermissionRevision.Read(snapshot, sections) ?? throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewedChangeDependsUnavailableDarwinMetadataText);

    private sealed class ParentMutation(PermissionSubject subject, PermissionBinding binding, InspectionPin pin, uint user,
        ImmutableArray<ReviewedPermissionComponent> components, DarwinGroupAuthority? groupAuthority) : IBoundPermissionMutation
    {
        private readonly DirectoryWatch _watch = new(pin.Handle);
        private LaneObservation? _checked, _previous;
        private ReviewedPermissionComponent? _pending;
        private ushort? _expectedWritableDirectory;
        private PermissionRevision? _expectedDirectoryAcl;
        private bool _folderChanged;

        public PermissionSnapshot CheckCurrent(PermissionSections sections, CancellationToken cancellation)
        {
            _checked = null;
            try
            {
                _checked = ReadBefore(sections, cancellation);
                return _checked.Snapshot;
            }
            catch (Exception error) when (error is ReadFailure or IOException or NotSupportedException or UnauthorizedAccessException)
            { throw new PermissionBindingConflictException(ErrorText.ForPeople(error)); }
        }

        private LaneObservation ReadBefore(PermissionSections sections, CancellationToken ct) => MacMaterializationPolicy.Run(ct, () =>
        {
            if (!GroupAuthorityMatches(groupAuthority, ct)) throw new PermissionBindingConflictException(PermissionsMsg.OrdinaryMacOSGroupCredentialChangedText);
            _watch.TakeChanges();
            var observed = ReadLane(sections);
            if (_watch.TakeChanges() || _previous is { } previous && !SameObservation(previous, observed, sections))
                throw new PermissionBindingConflictException(PermissionsMsg.OriginalEntryParentChangedBeforeNextText);
            return observed;
        }, (_, reason) => throw Fault.New<IOException>(reason));

        public PermissionMutationReturn Apply(PermissionDelta change)
        {
            var prior = _checked ?? throw Fault.New<InvalidOperationException>(PermissionsMsg.DarwinRequiresCurrentCheckedBindingBeforeText);
            _checked = null;
            var component = components.FirstOrDefault(item => ReferenceEquals(item.Change, change)) ??
                throw Fault.New<InvalidOperationException>(PermissionsMsg.DarwinRequiresOriginalReviewedComponentText);
            return MacMaterializationPolicy.Run(CancellationToken.None, () =>
            {
                LaneObservation current;
                try
                {
                    if (!GroupAuthorityMatches(groupAuthority)) return new PermissionMutationReturn(BindingConflict: true);
                    current = ReadLane(component.Before.Sections);
                    if (!SameObservation(prior, current, component.Before.Sections) ||
                        change is ChangePermissionMode { Bits: var mode } && (mode & SetGroupId) != 0 && !InFileGroup(current.Snapshot) ||
                        _watch.TakeChanges()) return new PermissionMutationReturn(BindingConflict: true);
                }
                catch (Exception error) when (error is ReadFailure or IOException or NotSupportedException or UnauthorizedAccessException)
                { return new PermissionMutationReturn(BindingConflict: true); }

                _pending = component;
                int returned = change switch
                {
                    ChangePermissionMode mode => ChangeModeAt(pin.Handle, pin.Leaf, mode.Bits, AtNoFollowAny),
                    ChangePermissionTimes times => SetTimes(pin.Handle, pin.Leaf, times),
                    ChangePermissionFlags flags => MacFinderHidden.SetFlagsAt(pin.Handle, pin.Leaf, PatchFlags(current.Entry.Flags, flags)),
                    ApplyDarwinAcl acl => SetAcl(pin.Handle, pin.Leaf, acl),
                    AssignPermissionPrincipal group => SetGroup(pin.Handle, pin.Leaf, subject, group),
                    _ => throw Fault.New<InvalidOperationException>(PermissionsMsg.ComponentOutsideDarwinParentRouteText)
                };
                return NativeResult(returned);
            }, (_, _) => _pending is null ? new PermissionMutationReturn(BindingConflict: true) : new PermissionMutationReturn());
        }

        public PermissionReadBack Observe(PermissionSections sections)
        {
            try { return MacMaterializationPolicy.Run(CancellationToken.None, () => ReadBack(sections), (_, reason) => Unverified(sections, reason)); }
            catch (Exception error) when (error is ReadFailure or IOException or NotSupportedException or UnauthorizedAccessException)
            { return Unverified(sections, ErrorText.ForPeople(error)); }
        }

        private PermissionReadBack ReadBack(PermissionSections sections)
        {
            bool eventBefore = _watch.TakeChanges();
            ushort? directoryMode = _pending?.Change is ChangePermissionMode mode ? mode.Bits : _expectedWritableDirectory;
            var directoryAcl = _pending?.Change is ApplyDarwinAcl ? _pending.Expected : _expectedDirectoryAcl;
            // The entry has no descriptor here; a full flush through its held folder commits the volume's pending metadata.
            var unflushed = FlushRefusal(pin.Handle, subject.RawLocator);
            var observed = ReadLane(sections, directoryMode, directoryAcl);
            _folderChanged |= eventBefore | _watch.TakeChanges();
            if (_pending is not null)
            {
                _previous = observed;
                if (observed.Entry.Kind == PermissionObjectKind.Directory && directoryMode == observed.Entry.Mode &&
                    (observed.Entry.Mode & GroupOrOtherWrite) != 0 && RequireRevision(observed.Snapshot, _pending.Expected.Sections) == _pending.Expected)
                    _expectedWritableDirectory = directoryMode;
                if (observed.Entry.Kind == PermissionObjectKind.Directory && directoryAcl is { } acl &&
                    RequireRevision(observed.Snapshot, acl.Sections) == acl)
                    _expectedDirectoryAcl = acl;
                _pending = null;
            }
            if (unflushed is not null)
                return new PermissionReadBack(observed.Snapshot, PermissionVerification.Unavailable, _folderChanged, unflushed);
            return new PermissionReadBack(observed.Snapshot, PermissionVerification.SameObject, _folderChanged, _folderChanged
                ? PermissionsMsg.ReviewedEntryMatchedAfterCallOriginalText : null);
        }

        private PermissionReadBack Unverified(PermissionSections sections, LocalizedText reason) => new(
            Unavailable(subject, sections, PermissionReadStatus.Stale, reason), PermissionVerification.Unavailable,
            Detail: Fmt.Sentences(PermissionsMsg.ChangeMayHaveReachedAnotherObjectText, reason));

        private LaneObservation ReadLane(PermissionSections sections, ushort? expectedWritableDirectory = null,
            PermissionRevision? expectedDirectoryAcl = null)
        {
            if (EffectiveUser() != user) throw new PermissionBindingConflictException(PermissionsMsg.OrdinaryDarwinUserChangedText);
            var mount = ReadMount(pin.Handle);
            if (mount != pin.Mount) throw new PermissionBindingConflictException(PermissionsMsg.OriginalDarwinMountChangedText);
            var parent = ReadAdmittedParent(pin.Handle, pin.Identity, mount, user, subject.Authority.Id);

            var entry = ReadEntry(pin.Handle, pin.Leaf);
            if (entry.Object != pin.Entry.Object || entry.FileSystem != mount.Id || entry.Kind != pin.Entry.Kind || entry.Owner != user ||
                entry.Links != pin.Entry.Links)
                throw new PermissionBindingConflictException(PermissionsMsg.OriginalEntryNoLongerMatchesItsText);
            var snapshot = ReadSnapshot(subject, binding, sections, pin.Handle, pin.Leaf, entry, mount);
            bool reviewedAcl = entry.Kind == PermissionObjectKind.Directory && expectedDirectoryAcl is { } revision &&
                RequireRevision(snapshot, revision.Sections) == revision;
            AdmitEntry(snapshot, entry, user, expectedWritableDirectory, reviewedAcl);
            using var currentParent = OpenDirectory(pin.Directory);
            if (UnixFiles.Stat(currentParent)?.Identity != pin.Identity || ReadMount(currentParent) != mount ||
                ReadEntry(pin.Handle, ".") != parent || ReadEntry(pin.Handle, pin.Leaf) != entry)
                throw new PermissionBindingConflictException(PermissionsMsg.OriginalDarwinNamespaceChangedWhileReadingText);
            return new(entry, snapshot);
        }

        public void Dispose() { _watch.Dispose(); pin.Dispose(); }
    }

    private sealed record LaneObservation(Entry Entry, PermissionSnapshot Snapshot);

    private static bool SameObservation(LaneObservation previous, LaneObservation current, PermissionSections sections) =>
        previous.Entry == current.Entry && RequireRevision(previous.Snapshot, sections) == RequireRevision(current.Snapshot, sections);

    private static int SetTimes(SafeFileHandle handle, string? leaf, ChangePermissionTimes times)
    {
        Timespec* values = stackalloc Timespec[2];
        int count = 0;
        var attributes = new AttrList { Count = 5 };
        if (times.Created is { } created) { attributes.Common |= CreateTime; values[count++] = NativeTime(created); }
        if (times.Modified is { } modified) { attributes.Common |= ModifyTime; values[count++] = NativeTime(modified); }
        var size = (nuint)(count * sizeof(Timespec));
        return leaf is null ? SetHeldAttributes(handle, &attributes, values, size, 0)
            : SetAttributesAt(handle, leaf, &attributes, values, size, FsNoFollowAny);
    }

    private static PermissionMutationReturn NativeResult(int returned)
    {
        if (returned == 0) return new();
        int error = Marshal.GetLastPInvokeError();
        return new(error, RejectedBeforeChange: error is 1 or 13 or 22 or 30 or 45 or 62 or 102);
    }

    private static Timespec NativeTime(DateTimeOffset value) => new()
    {
        Seconds = value.ToUnixTimeSeconds(),
        Nanoseconds = value.UtcTicks % TimeSpan.TicksPerSecond * 100
    };

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint EffectiveUser();
    [LibraryImport("libc", EntryPoint = "getegid")]
    private static partial uint EffectiveGroup();
    [LibraryImport("libc", EntryPoint = "getgroups", SetLastError = true)]
    private static partial int SupplementaryGroups(int count, uint* groups);
    [LibraryImport("libc", EntryPoint = "fchmodat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int ChangeModeAt(SafeFileHandle parent, string name, ushort mode, int flags);
    [LibraryImport("libc", EntryPoint = "setattrlistat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int SetAttributesAt(SafeFileHandle parent, string name, AttrList* attributes, void* data, nuint length, uint options);
}
