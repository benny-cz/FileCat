using System.Collections.Immutable;
using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Analysis;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>What a reviewed rule does: the text of the rule is chosen by it.</summary>
internal enum ReviewedRuleKind { Allow, Deny, AuditSuccess, AuditFailure, AuditBoth }

internal sealed unsafe partial class WindowsPermissionService
{
    internal static bool SupportsAuthorizedChange(ElevatedStep step)
    {
        if (step is not
            {
                Verb: ElevatedVerb.ChangeFileSecurity,
                Path: { } path,
                FileSecurity: { Scope: PermissionScope.Objects } scope
            }) return false;
        if (scope.Kind == PermissionObjectKind.VolumeRoot)
            return NtfsMetadataVolume.CanonicalGuid(path) == path && scope.FileIds is { Count: 1 } &&
                scope.Sections == PermissionSections.Access && IsRuleEdit(scope.Change);
        return scope.Kind == PermissionObjectKind.File &&
            (scope is { Sections: PermissionSections.Owner, Change.Operation: ElevatedFileSecurityOperation.AssignOwner } ||
                scope.Sections is PermissionSections.Access or PermissionSections.Audit && IsRuleEdit(scope.Change));
    }

    /// <summary>
    /// The helper's reply when the acting administrator's token lacks a privilege the reviewed route needs: every
    /// requested section denied, or a change refused before consent, so nobody approves an operation that cannot run.
    /// Null lets the request proceed. An owner assignment needs restore privilege only after a denied WRITE_OWNER open.
    /// </summary>
    internal static FileSecurityReply? RefuseWithoutPrivileges(ElevatedStep step, Func<string[], IReadOnlyList<string>> missing)
    {
        var scope = step.FileSecurity!;
        if (step.Verb == ElevatedVerb.InspectFileSecurity)
        {
            bool discretionary = (scope.Sections & DiscretionarySections) != 0;
            bool audit = (scope.Sections & PermissionSections.Audit) != 0;
            bool noBackup = missing(["SeBackupPrivilege"]).Count != 0;
            bool noAudit = audit && (noBackup || missing(["SeSecurityPrivilege"]).Count != 0);
            if (discretionary && !noBackup || audit && !noAudit) return null;
            return new(FileSecurityOutcome.Inspected, new(Denied(discretionary), Denied(audit)));
        }
        // l10n: technical (names of Windows' own privileges)
        string[] required = scope.Sections switch
        {
            PermissionSections.Owner => ["SeBackupPrivilege"],
            PermissionSections.Audit => ["SeBackupPrivilege", "SeRestorePrivilege", "SeSecurityPrivilege"],
            _ => ["SeBackupPrivilege", "SeRestorePrivilege"],
        };
        return missing(required).Count == 0 ? null : new(FileSecurityOutcome.ChangeReported,
            Apply: new(FileSecurityChangeStatus.FailedBeforeChange, WindowsFileSecurityPrivilege.PrivilegeNotHeld));

        static FileSecurityDescriptorRead Denied(bool requested) => requested
            ? new(PermissionReadStatus.Denied, NativeError: WindowsFileSecurityPrivilege.PrivilegeNotHeld)
            : new(PermissionReadStatus.Unloaded);
    }

    private static bool IsRuleEdit(ElevatedFileSecurityChange? change) => change is
        {
            Operation: ElevatedFileSecurityOperation.AddRule or ElevatedFileSecurityOperation.ReplaceRule or
                ElevatedFileSecurityOperation.RemoveRule
        };

    internal static PermissionSections AuthorizedRevisionSections(PermissionSections changeSection) =>
        DiscretionarySections | (changeSection == PermissionSections.Audit ? PermissionSections.Audit : PermissionSections.None);

    internal static PermissionSnapshot PreviewAuthorizedChange(PermissionSnapshot original, PermissionDelta delta) =>
        ProjectAuthorizedChange(original, delta).Expected;

    // A volume root and every file DACL rule edit are written as a descriptor (see HasLegacyDacl): SetSecurityInfo would
    // rebuild inherited entries from the current parent or convert a legacy DACL.
    private static bool WritesAuthorizedDescriptor(PermissionSnapshot original, PermissionDelta delta) =>
        original.Binding?.Identity.Kind == PermissionObjectKind.VolumeRoot || delta is AddWindowsAce or ChangeWindowsAce;

    private static (PermissionSnapshot Expected, uint Section, ImmutableArray<byte> Bytes) ProjectAuthorizedChange(
        PermissionSnapshot original, PermissionDelta delta)
    {
        if (original.Binding?.Identity.Kind == PermissionObjectKind.VolumeRoot) return ProjectFolderOnly(original, delta);
        if (WritesAuthorizedDescriptor(original, delta))
        {
            var (expected, section, acl) = Project(original, delta);
            return (expected, section, ObjectDaclDescriptor(original.Inheritance.Value!.Value, acl, original.Subject.Authority.Id));
        }
        if (delta is not ChangeWindowsAuditAce audit) return Project(original, delta);
        if (original.Audit.Value?.Acl is not WindowsSacl baseline)
            throw Fault.New<NotSupportedException>(PermissionsMsg.CompleteSystemAclRequiredToEditText);
        var projected = WindowsPermissionAuditPatch.ProjectFile(baseline, audit, original.Subject.Authority.Id);
        return (original with
        {
            Audit = original.Audit with { Status = PermissionReadStatus.Present, Value = new PermissionAclValue(projected) }
        }, SaclInformation, WindowsPermissionDescriptor.SaclWriteDescriptor(projected));
    }

    private static PermissionRevision RequireAuthorizedRevision(PermissionSnapshot snapshot, PermissionSections changeSection) =>
        PermissionRevision.Read(snapshot, AuthorizedRevisionSections(changeSection)) ??
        throw Fault.New<IOException>(PermissionsMsg.SecuritySectionsNeededToVerifyWindowsText);

    internal readonly record struct OwnerAssignment(Principal Principal, WindowsPermissionToken.Stamp RequesterToken,
        WindowsPermissionToken.Stamp ActingToken, bool CanUseWriteOwner)
    {
        internal static OwnerAssignment Review(Principal requested, WindowsPermissionToken.OwnerSet requester, WindowsPermissionToken.OwnerSet actor)
        {
            if (!requester.Choices.Contains(requested))
                throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.SelectedOwnerNotAssignableByAuthenticatedText);
            return new(requested, requester.Stamp, actor.Stamp, actor.Choices.Contains(requested));
        }

        internal void Verify(WindowsPermissionToken.OwnerSet requester, WindowsPermissionToken.OwnerSet actor)
        {
            if (RequesterToken != requester.Stamp || ActingToken != actor.Stamp ||
                !requester.Choices.Contains(Principal) || CanUseWriteOwner != actor.Choices.Contains(Principal))
                throw new PermissionBindingConflictException(PermissionsMsg.WindowsTokenItsAssignableOwnerChoicesText);
        }
    }

    internal static (LocalizedText Description, OwnerAssignment? Owner) DescribeAuthorizedChange(ElevatedStep step,
        NtfsMetadataPeer requester, NtfsMetadataPeer actor, CancellationToken cancellation)
    {
        var (root, names, subject) = AuthorizedChangeSubject(step);
        var reviewed = step.FileSecurity!;
        bool audit = reviewed.Sections == PermissionSections.Audit;
        OwnerAssignment? owner = reviewed.Change is { Operation: ElevatedFileSecurityOperation.AssignOwner, OwnerSid: { } ownerSid }
            ? OwnerAssignment.Review(new(PrincipalKind.WindowsSid, ownerSid, subject.Authority.Id),
                requester.ReadOwnerChoices(subject.Authority.Id), actor.ReadOwnerChoices(subject.Authority.Id))
            : null;
        var description = WindowsFileSecurityPrivilege.Read(audit, () =>
        {
            using var file = Walk(root, names, subject.Authority, cancellation, out var parent, out var chain, out var binding,
                leafReadAccess: ReadControl | (audit ? AccessSystemSecurity : 0), backupIntent: true);
            using (parent)
            {
                var (snapshot, _, _, _) = CheckAuthorizedChange(reviewed, requester.UserSid.Value, owner?.Principal,
                    subject, file, binding, chain, cancellation);
                var change = reviewed.Change!;
                if (change.Operation == ElevatedFileSecurityOperation.AssignOwner)
                    return PermissionsMsg.OwnerChangeText(snapshot.Owner.Value!.Value.Id, change.OwnerSid!);
                var entry = (audit, change.Index) switch
                {
                    (true, { } index) => PermissionsMsg.AuditEntryChangeAtText(index + 1),
                    (true, null) => PermissionsMsg.AuditEntryChangeText,
                    (false, { } index) => PermissionsMsg.AccessEntryChangeAtText(index + 1),
                    (false, null) => PermissionsMsg.AccessEntryChangeText,
                };
                return Fmt.Lines(entry, PermissionsMsg.RuleBeforeText(DescribeRule(change.OldRule)), PermissionsMsg.RuleAfterText(DescribeRule(change.NewRule)));
            }
        });
        return (description, owner);
    }

    internal static FileSecurityApply ApplyAuthorizedChange(ElevatedStep step, NtfsMetadataPeer requester, NtfsMetadataPeer actor,
        OwnerAssignment? ownerAssignment, Func<bool> isCurrent, CancellationToken cancellation)
    {
        bool dispatched = false;
        uint errorCode = 0;
        try
        {
            var (root, names, subject) = AuthorizedChangeSubject(step);
            var reviewed = step.FileSecurity!;
            bool owner = reviewed.Sections == PermissionSections.Owner;
            bool audit = reviewed.Sections == PermissionSections.Audit;
            bool volumeRoot = reviewed.Kind == PermissionObjectKind.VolumeRoot;
            if (owner != ownerAssignment.HasValue)
                throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.OwnerChangeRequiresVerifiedRequesterText);
            if (ownerAssignment is { CanUseWriteOwner: true } &&
                WindowsFileSecurityPrivilege.WithOwnerAccess(() => Attempt(useRestore: false)) is { } applied)
                return applied;
            return WindowsFileSecurityPrivilege.Write(audit, () => Attempt(useRestore: true))!;

            FileSecurityApply? Attempt(bool useRestore)
            {
                CheckRequest();
                SafeFileHandle file;
                SafeFileHandle? parent;
                FileStamp[] chain;
                PermissionBinding binding;
                try
                {
                    uint access = ReadControl | (useRestore ? WriteDac : 0) | (owner ? WriteOwner : 0) | (audit ? AccessSystemSecurity : 0);
                    file = Walk(root, names, subject.Authority, cancellation, out parent, out chain, out binding,
                        leafReadAccess: access, backupIntent: true);
                }
                catch (ReadFailure failure) when (!useRestore && failure.Status == PermissionReadStatus.Denied)
                {
                    // Only a denied handle acquisition can fall back to the approved restore route.
                    return null;
                }
                using (file)
                using (parent)
                {
                    var (_, section, bytes, descriptorWrite) = CheckAuthorizedChange(reviewed, requester.UserSid.Value,
                        ownerAssignment?.Principal, subject, file, binding, chain, cancellation);
                    using var latest = Walk(root, names, subject.Authority, cancellation, out var latestParent, out var current, out var currentBinding,
                        backupIntent: true);
                    using (latestParent)
                    {
                        RequireReviewedTarget(reviewed, current, currentBinding);
                        if (ownerAssignment is { } assignment)
                            assignment.Verify(requester.ReadOwnerChoices(subject.Authority.Id), actor.ReadOwnerChoices(subject.Authority.Id));
                        if (binding != currentBinding || chain[^1] != current[^1] ||
                            Screen(file, binding.Identity.MountInstance, volumeRoot, subject.Authority, cancellation) != chain[^1])
                            return new FileSecurityApply(FileSecurityChangeStatus.Conflict);

                        CheckRequest();
                        fixed (byte* payload = bytes.AsSpan())
                        {
                            dispatched = true;
                            if (descriptorWrite)
                            {
                                int status = NtSetSecurityObject(file, section, payload);
                                errorCode = status < 0 ? (uint)StatusToDosError(status) : 0;
                            }
                            else errorCode = SetSecurityInfo(file, 1 /* SE_FILE_OBJECT */, section,
                                owner ? payload : null, null, section == DaclInformation ? payload : null, audit ? payload : null);
                        }

                        // Observe the same handle after dispatch, including when cancellation or a Win32 error races the write.
                        var after = Screen(file, binding.Identity.MountInstance, volumeRoot, subject.Authority, CancellationToken.None);
                        if (after.Identity != chain[^1].Identity || after.Links != reviewed.LinkCount)
                            return new FileSecurityApply(FileSecurityChangeStatus.Uncertain, errorCode);
                        var observed = ReadAuthorizedChangeSnapshot(subject, binding, file, after, audit, CancellationToken.None);
                        string revision = RequireAuthorizedRevision(observed, reviewed.Sections).Digest;
                        string before = reviewed.Change!.Before;
                        string expected = reviewed.Change.Expected;
                        if (errorCode == 0 && revision == expected)
                            return new FileSecurityApply(FileSecurityChangeStatus.Verified, ObservedRevision: revision);
                        return revision == before && errorCode is 5 or 87 or 1307 or 1314 or 1336
                            ? new FileSecurityApply(FileSecurityChangeStatus.FailedBeforeChange, errorCode, revision)
                            : new FileSecurityApply(FileSecurityChangeStatus.Uncertain, errorCode, revision);
                    }
                }
            }

            void CheckRequest()
            {
                cancellation.ThrowIfCancellationRequested();
                if (!isCurrent()) throw new OperationCanceledException();
            }
        }
        catch (Exception ex) when (IsAuthorizedChangeFailure(ex))
        {
            if (dispatched) return new(FileSecurityChangeStatus.Uncertain, errorCode);
            if (IsAuthorizedBindingConflict(ex))
                return new(FileSecurityChangeStatus.Conflict);
            uint native = ex switch
            {
                ReadFailure { Error: { } readError } => unchecked((uint)readError),
                Win32Exception win32 => unchecked((uint)win32.NativeErrorCode),
                _ => 0,
            };
            return new(FileSecurityChangeStatus.FailedBeforeChange, native);
        }
    }

    internal static bool IsAuthorizedChangeFailure(Exception ex) =>
        ex is ReadFailure or IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException or
            InvalidDataException or OverflowException;

    internal static bool IsAuthorizedBindingConflict(Exception ex) =>
        ex is ReadFailure { Status: PermissionReadStatus.Stale or PermissionReadStatus.Gone } or PermissionBindingConflictException;

    private static (string Root, string[] Names, PermissionSubject Subject) AuthorizedChangeSubject(ElevatedStep step)
    {
        if (!ElevationBroker.IsNativeFileSecurityHost || !SupportsAuthorizedChange(step))
            throw Fault.New<NotSupportedException>(PermissionsMsg.InstalledHelperRequiresReviewedSecurityChangeText);
        string path = step.Path!;
        var (root, names) = SplitLocalPath(path);
        var authority = new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0);
        return (root, names, new(Location.FileSystem(path), path, path, authority, step.FileSecurity!.Kind, PermissionLinkPolicy.NoFollow));
    }

    private static (PermissionSnapshot Before, uint Section, ImmutableArray<byte> Bytes, bool DescriptorWrite) CheckAuthorizedChange(
        ElevatedFileSecurityScope reviewed, string requesterSid, Principal? assignedOwner, PermissionSubject subject, SafeFileHandle file,
        PermissionBinding binding, FileStamp[] chain, CancellationToken cancellation)
    {
        RequireReviewedTarget(reviewed, chain, binding);
        if (binding.ReadOnly != false) throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewedWindowsVolumeReadOnlyText);
        bool audit = reviewed.Sections == PermissionSections.Audit;
        var original = ReadAuthorizedChangeSnapshot(subject, binding, file, chain[^1], audit, cancellation);
        var change = reviewed.Change!;
        if (RequireAuthorizedRevision(original, reviewed.Sections).Digest != change.Before)
            throw new PermissionBindingConflictException(PermissionsMsg.ReviewedSecurityDescriptorChangedText);

        string ownerSid = original.Owner.Value?.Id ?? throw Fault.New<IOException>(PermissionsMsg.ReviewedOwningSidCouldNotReadText);
        PermissionDelta delta;
        if (change.Operation == ElevatedFileSecurityOperation.AssignOwner)
        {
            if (assignedOwner is not { } principal || principal.Id != change.OwnerSid)
                throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.ThisOperationRequiresIndependentlyReviewedOwnerText);
            delta = new AssignPermissionPrincipal(true, principal);
        }
        else if (audit)
        {
            if (original.Audit.Value?.Acl is not WindowsSacl sacl)
                throw Fault.New<NotSupportedException>(PermissionsMsg.CompleteSystemAclRequiredToEditText);
            var replacement = change.NewRule is { } newRule ? WindowsPermissionAuditPatch.FileEntry(
                new(PrincipalKind.WindowsSid, newRule.Sid, subject.Authority.Id), newRule.Rights, newRule.Flags) : null;
            WindowsAuditAce? existing = null;
            if (change.Index is int index)
            {
                var old = change.OldRule!;
                if ((uint)index >= sacl.Entries.Length)
                    throw new PermissionBindingConflictException(PermissionsMsg.ReviewedAuditEntryOccurrenceNoLongerText);
                existing = sacl.Entries[index];
                if (!WindowsPermissionAuditPatch.CanEditFileEntry(existing) ||
                    existing.Flags != old.Flags || existing.Mask != old.Rights || existing.Principal?.Id != old.Sid)
                    throw new PermissionBindingConflictException(PermissionsMsg.ReviewedAuditEntryOccurrenceChangedText);
            }
            delta = new ChangeWindowsAuditAce(change.Index, existing, replacement);
        }
        else
        {
            if (original.Access.Value?.Acl is not WindowsDacl { Form: WindowsDaclForm.Entries } acl)
                throw Fault.New<NotSupportedException>(PermissionsMsg.ReadableDiscretionaryAclWithKnownEntryText);
            var replacement = change.NewRule is { } added ? WindowsPermissionAclPatch.SimpleEntry(
                added.Type == ElevatedFileSecurityRuleType.Allow ? WindowsAceKind.Allow : WindowsAceKind.Deny,
                new(PrincipalKind.WindowsSid, added.Sid, subject.Authority.Id), added.Rights, added.Flags) : null;
            if (change.Index is int index)
            {
                var old = change.OldRule!;
                if ((uint)index >= acl.Entries.Length)
                    throw new PermissionBindingConflictException(PermissionsMsg.ReviewedAccessRuleOccurrenceNoLongerText);
                var existing = acl.Entries[index];
                byte type = old.Type == ElevatedFileSecurityRuleType.Allow ? (byte)0 : (byte)1;
                if (existing.Type != type || existing.Flags != old.Flags || existing.Mask != old.Rights || existing.Principal?.Id != old.Sid)
                    throw new PermissionBindingConflictException(PermissionsMsg.ReviewedAccessRuleOccurrenceChangedText);
                delta = new ChangeWindowsAce(index, existing, replacement);
            }
            else
            {
                delta = new AddWindowsAce(replacement!);
            }
        }
        if (reviewed.Kind == PermissionObjectKind.File && reviewed.LinkCount > 1 && ownerSid != requesterSid &&
            !StrictlyRestrictsFileAccess(original.Access.Value?.Acl as WindowsDacl, delta))
            throw Fault.New<UnauthorizedAccessException>(PermissionsMsg.FileOwnedByAnotherAccountHasText);

        var projection = ProjectAuthorizedChange(original, delta);
        if (RequireAuthorizedRevision(projection.Expected, reviewed.Sections).Digest != change.Expected)
            throw new PermissionBindingConflictException(PermissionsMsg.ProjectedDescriptorDiffersFromReviewedResultText);
        // Audit changes are always written as a SACL-only descriptor (see WindowsPermissionDescriptor.SaclWriteDescriptor).
        return (original, projection.Section, projection.Bytes, WritesAuthorizedDescriptor(original, delta) || delta is ChangeWindowsAuditAce);
    }

    private static PermissionSnapshot ReadAuthorizedChangeSnapshot(PermissionSubject subject, PermissionBinding binding,
        SafeFileHandle file, FileStamp stamp, bool audit, CancellationToken cancellation)
    {
        var now = DateTimeOffset.UtcNow;
        var candidate = PermissionSnapshots.Create(subject, PermissionModel.WindowsDescriptor, binding,
            audit ? DiscretionarySections | PermissionSections.Audit : DiscretionarySections, now, Source);
        var snapshot = audit
            ? ReadCompleteSecurityDescriptor(file, cancellation, descriptor =>
            {
                var ordinary = Decode(candidate, DiscretionarySections, descriptor, now);
                var sacl = WindowsPermissionDescriptor.Sacl(descriptor, subject.Authority.Id);
                return ordinary with { Audit = new(sacl.Present ? PermissionReadStatus.Present : PermissionReadStatus.Absent,
                    Source, now, new PermissionAclValue(sacl)) };
            })
            : ReadHeldDescriptor(candidate, DiscretionarySections, file, cancellation);
        if (Screen(file, binding.Identity.MountInstance, binding.Identity.Kind == PermissionObjectKind.VolumeRoot, subject.Authority, cancellation) != stamp)
            throw new PermissionBindingConflictException(PermissionsMsg.HeldWindowsItemChangedWhileReadingText);
        return snapshot;
    }

    internal static bool StrictlyRestrictsFileAccess(WindowsDacl? acl, PermissionDelta delta)
    {
        if (acl is not { Form: WindowsDaclForm.Entries } ||
            acl.Entries.Any(rule => rule.Kind == WindowsAceKind.Opaque || rule.Principal?.Id == "S-1-3-4" /* OWNER RIGHTS */))
            return false;
        return delta switch
        {
            AddWindowsAce { Entry: { Kind: WindowsAceKind.Deny, Flags: 0, Mask: > 0, Principal: { Id: not "S-1-3-4" } } } => true,
            ChangeWindowsAce { Expected: { Kind: WindowsAceKind.Allow, Flags: 0 }, Replacement: null } => true,
            ChangeWindowsAce { Expected: { Flags: 0, Mask: uint oldMask } before, Replacement: { Flags: 0, Mask: uint newMask } after }
                when before.Kind == after.Kind && before.Principal == after.Principal =>
                StrictMaskChange(before.Kind, WindowsFileAccessRights.MapGeneric(oldMask), WindowsFileAccessRights.MapGeneric(newMask)),
            _ => false,
        };
    }

    private static bool StrictMaskChange(WindowsAceKind kind, uint before, uint after) => before != after &&
        (kind == WindowsAceKind.Allow && (after & ~before) == 0 || kind == WindowsAceKind.Deny && (before & ~after) == 0);

    private static LocalizedText DescribeRule(ElevatedFileSecurityRule? rule)
    {
        if (rule is null) return PermissionsMsg.NoRuleText;
        var kind = rule.Type switch
        {
            ElevatedFileSecurityRuleType.Allow => ReviewedRuleKind.Allow,
            ElevatedFileSecurityRuleType.Deny => ReviewedRuleKind.Deny,
            _ => (rule.Flags & 0xc0) switch
            {
                0x40 => ReviewedRuleKind.AuditSuccess,
                0x80 => ReviewedRuleKind.AuditFailure,
                _ => ReviewedRuleKind.AuditBoth,
            },
        };
        return PermissionsMsg.RuleInWordsText(kind, rule.Sid, $"0x{rule.Rights:X8}", $"0x{rule.Flags:X2}");
    }
}
