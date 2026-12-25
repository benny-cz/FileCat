using System.Buffers.Binary;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Permissions;

internal sealed unsafe partial class WindowsPermissionService
{
    private const ushort DaclProtected = 0x1000, DaclAutoInherited = 0x0400, DaclAutoInheritRequest = 0x0100, DaclDefaulted = 0x0008;
    private const uint ProtectDaclInformation = 0x80000000, UnprotectDaclInformation = 0x20000000;
    private const byte InheritedAce = 0x10, InheritToChildren = 0x03;

    internal sealed record InheritanceParent(PermissionIdentity Identity, PermissionRevision Revision, WindowsDacl Acl, string Locator);

    internal bool CanReviewInheritanceChange(PermissionSnapshot snapshot) =>
        _qualifyInheritanceChanges && CanReviewNativePropagation(snapshot) &&
        snapshot.Binding?.Identity.Kind == PermissionObjectKind.Directory;

    internal static InheritanceParent CaptureInheritanceParent(PermissionSnapshot selected, PropagationBoundary boundary, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var subject = selected.Subject;
        if (selected.Binding != boundary.Root || subject.RawLocator != boundary.Locator || boundary.Ancestors.Length < 2)
            throw new PermissionBindingConflictException(PermissionsMsg.ReviewedFolderHasNoVerifiedInheritanceText);
        var (root, names) = SplitLocalPath(subject.RawLocator);
        if (names.Length + 1 != boundary.Ancestors.Length)
            throw new PermissionBindingConflictException(PermissionsMsg.CapturedFolderAncestryDoesNotMatchText);
        string? locator = Path.GetDirectoryName(subject.RawLocator.TrimEnd('\\'));
        if (string.IsNullOrEmpty(locator))
            throw Fault.New<NotSupportedException>(PermissionsMsg.OriginalParentDirectoryPathUnavailableText);

        try
        {
            using var parent = Walk(root, names[..^1], subject.Authority, ct, out var grandparent, out var chain, out var binding,
                leafReadAccess: ReadControl);
            grandparent?.Dispose();
            if (!chain.Select(stamp => stamp.Identity).SequenceEqual(boundary.Ancestors.Take(boundary.Ancestors.Length - 1)))
                throw new PermissionBindingConflictException(PermissionsMsg.SelectedFoldersInheritanceParentItsAncestryText);
            bool volumeRoot = binding.Identity.Kind == PermissionObjectKind.VolumeRoot;
            var snapshot = PermissionSnapshots.Create(new(Location.FileSystem(locator), locator, locator, subject.Authority,
                binding.Identity.Kind, PermissionLinkPolicy.NoFollow), PermissionModel.WindowsDescriptor,
                binding, DiscretionarySections, DateTimeOffset.UtcNow, Source);
            snapshot = ReadHeldDescriptor(snapshot, DiscretionarySections, parent, ct);
            if (Screen(parent, binding.Identity.MountInstance, volumeRoot, subject.Authority, ct) != chain[^1])
                throw new PermissionBindingConflictException(PermissionsMsg.ParentDirectoryChangedDuringItsAclText);
            if (snapshot.Access.Value?.Acl is not WindowsDacl { Form: WindowsDaclForm.Entries } acl ||
                PermissionRevision.Read(snapshot, DiscretionarySections) is not { } revision)
                throw Fault.New<NotSupportedException>(PermissionsMsg.CompleteParentDaclRequiredToPreviewText);
            return new(binding.Identity, revision, acl, locator);
        }
        catch (ReadFailure error) { throw ReadError(error); }
        catch (Win32Exception error) { throw Fault.New<IOException>(PermissionsMsg.InheritanceParentCouldNotVerifiedText, error); }
    }

    private static void RequireUnchangedInheritanceParent(PermissionSnapshot selected, PropagationBoundary boundary,
        InheritanceParent reviewed, CancellationToken ct)
    {
        var current = CaptureInheritanceParent(selected, boundary, ct);
        if (current.Identity != reviewed.Identity || current.Revision != reviewed.Revision)
            throw new PermissionBindingConflictException(PermissionsMsg.ParentDaclChangedReviewInheritanceAgainText);
    }

    private static (PermissionSnapshot Expected, uint Section, ImmutableArray<byte> Bytes) ProjectInheritance(
        PermissionSnapshot original, WindowsDacl baseline, WindowsAclControl control, ChangeWindowsInheritance change, InheritanceParent? parent)
    {
        bool enable = change.Action == WindowsInheritanceAction.Enable;
        if (control.IsProtected != enable)
            throw Fault.New<NotSupportedException>(enable ? PermissionsMsg.WindowsInheritanceAlreadyEnabledText : PermissionsMsg.DaclAlreadyProtectedText);
        string authority = original.Subject.Authority.Id;
        var explicitBytes = WindowsPermissionAclPatch.ConvertInheritance(baseline, authority, change.Action);
        var bytes = enable ? MergeParentInheritance(original, explicitBytes, (parent ??
            throw Fault.New<NotSupportedException>(PermissionsMsg.VerifiedParentDaclRequiredToEnableText)).Acl, directory: true) : explicitBytes;
        ushort retained = (ushort)(control.Flags & ~(DaclProtected | DaclAutoInheritRequest | DaclDefaulted));
        var expectedControl = control with
        {
            Flags = (ushort)(retained | (enable ? DaclAutoInherited : DaclProtected))
        };
        var expectedDacl = WindowsPermissionDescriptor.ProjectDacl(expectedControl, bytes, authority);
        // NTFS can collapse repeated explicit ACEs during a protection change. The review promises each occurrence.
        if (WindowsPermissionAclPatch.HasRepeatedExplicitRules(expectedDacl))
            throw Fault.New<NotSupportedException>(PermissionsMsg.WindowsMayMergeRepeatedAccessRulesText);
        return (original with
        {
            Access = original.Access with { Value = new PermissionAclValue(expectedDacl) },
            Inheritance = original.Inheritance with { Value = expectedControl }
        }, DaclInformation | (enable ? UnprotectDaclInformation : ProtectDaclInformation), bytes);
    }

    private static ImmutableArray<byte> MergeParentInheritance(PermissionSnapshot original, ImmutableArray<byte> explicitBytes,
        WindowsDacl parent, bool directory)
    {
        if (parent.Entries.Any(entry => entry.Kind == WindowsAceKind.Opaque && (entry.Flags & InheritToChildren) != 0))
            throw Fault.New<NotSupportedException>(PermissionsMsg.InheritableParentRuleUsesFormatFileCatText);
        if (original.Owner.Value is not { } owner || original.Group.Value is not { } group)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ObjectsOwnerPrimaryGroupRequiredToText);

        var creator = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, new SecurityIdentifier(owner.Id),
            new SecurityIdentifier(group.Id), null, explicitBytes.IsEmpty ? new RawAcl(2, 0) : new RawAcl(explicitBytes.ToArray(), 0));
        byte[] creatorBytes = new byte[creator.BinaryLength];
        creator.GetBinaryForm(creatorBytes, 0);
        string authority = original.Subject.Authority.Id;
        var explicitRules = explicitBytes.IsEmpty ? ImmutableArray<WindowsAce>.Empty :
            WindowsPermissionDescriptor.ProjectDacl(original.Inheritance.Value!.Value, explicitBytes, authority).Entries;
        var mapping = new FileGenericMapping { Read = 0x00120089, Write = 0x00120116, Execute = 0x001200a0, All = 0x001f01ff };
        nint descriptor = 0;
        try
        {
            // This call only combines descriptors in memory. Authorization stays on the separately opened filesystem handle.
            const uint deriveDaclWithoutToken = 0x01 | 0x08 | 0x10;
            fixed (byte* source = parent.SecurityDescriptor.AsSpan())
            fixed (byte* child = creatorBytes)
                if (!CreatePrivateObjectSecurityEx(source, child, out descriptor, 0, directory, deriveDaclWithoutToken, 0, &mapping))
                    throw Fault.New<IOException>(PermissionsMsg.WindowsCouldNotProjectInheritedRulesText, new Win32Exception(Marshal.GetLastPInvokeError()));
            if (descriptor == 0 || !IsValidSecurityDescriptor(descriptor))
                throw Fault.New<IOException>(PermissionsMsg.WindowsReturnedInvalidInheritanceProjectionText);
            uint length = GetSecurityDescriptorLength(descriptor);
            if (length is < 20 or > PermissionSnapshots.MaxSectionBytes)
                throw Fault.New<IOException>(PermissionsMsg.InheritanceProjectionExceedsDescriptorLimitText);
            var raw = new ReadOnlySpan<byte>((void*)descriptor, (int)length);
            var merged = WindowsPermissionDescriptor.Dacl(raw, authority);
            if (merged.Form != WindowsDaclForm.Entries || merged.Entries.Length < explicitRules.Length ||
                explicitRules.Where((entry, index) => !entry.Bytes.AsSpan().SequenceEqual(merged.Entries[index].Bytes.AsSpan())).Any() ||
                merged.Entries.Skip(explicitRules.Length).Any(entry => (entry.Flags & InheritedAce) == 0))
                throw Fault.New<NotSupportedException>(PermissionsMsg.WindowsMergeCouldNotPreserveEveryText);

            int offset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(raw[16..]));
            return ImmutableArray.Create(raw.Slice(offset, BinaryPrimitives.ReadUInt16LittleEndian(raw[(offset + 2)..])).ToArray());
        }
        finally { if (descriptor != 0) _ = DestroyPrivateObjectSecurity(ref descriptor); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileGenericMapping { internal uint Read, Write, Execute, All; }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePrivateObjectSecurityEx(byte* parent, byte* creator, out nint descriptor, nint objectType,
        [MarshalAs(UnmanagedType.Bool)] bool container, uint flags, nint token, FileGenericMapping* mapping);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyPrivateObjectSecurity(ref nint descriptor);
}
