using System.Buffers.Binary;
using System.Collections.Immutable;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>Byte patches for one explicit Windows ACE occurrence. Bytes outside the chosen entry are carried through.</summary>
internal static class WindowsPermissionAclPatch
{
    private const byte Inherited = 0x10;

    internal static bool HasRepeatedExplicitRules(WindowsDacl dacl) => dacl.Entries
        .Where(entry => entry.Kind != WindowsAceKind.Opaque && (entry.Flags & Inherited) == 0)
        .GroupBy(entry => (entry.Type, entry.Flags, entry.Principal)).Any(rules => rules.Skip(1).Any());

    internal static WindowsAce SimpleEntry(WindowsAceKind kind, Principal principal, uint mask, byte flags = 0)
    {
        byte type = kind switch
        {
            WindowsAceKind.Allow => 0,
            WindowsAceKind.Deny => 1,
            _ => throw Fault.New<NotSupportedException>(PermissionsMsg.CreateKnownAllowDenyAccessEntryText)
        };
        return new(type, flags, kind, mask, principal, SimpleEntryBytes(type, flags, mask, principal));
    }

    internal static ImmutableArray<byte> SimpleEntryBytes(byte type, byte flags, uint mask, Principal principal)
    {
        byte[] sid = WindowsPermissionDescriptor.SidBytes(principal, principal.Authority);
        var bytes = new byte[8 + sid.Length];
        bytes[0] = type;
        bytes[1] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), mask);
        sid.CopyTo(bytes, 8);
        return ImmutableArray.Create(bytes);
    }

    internal static ImmutableArray<byte> Replace(WindowsDacl baseline, ChangeWindowsAce change, string authority)
    {
        var observed = RequireExplicitAcl(baseline, authority);
        if ((uint)change.Occurrence >= (uint)observed.Entries.Length)
            throw new PermissionBindingConflictException(PermissionsMsg.ReviewedWindowsAclOccurrenceNoLongerText);
        var original = observed.Entries[change.Occurrence];
        if (!original.Bytes.AsSpan().SequenceEqual(change.Expected.Bytes.AsSpan()))
            throw new PermissionBindingConflictException(PermissionsMsg.BytesReviewedWindowsAclOccurrenceChangedText);
        if (original.Kind == WindowsAceKind.Opaque || (original.Flags & Inherited) != 0)
            throw Fault.New<NotSupportedException>(PermissionsMsg.OnlyKnownExplicitAccessEntryCanText);
        var entries = observed.Entries;
        if (change.Replacement is null) entries = entries.RemoveAt(change.Occurrence);
        else
        {
            var replacement = ValidateSimpleEntry(change.Replacement, authority);
            if (replacement.Flags != original.Flags)
                throw Fault.New<NotSupportedException>(PermissionsMsg.InheritanceFlagsRequireTheirOwnReviewText);
            entries = entries.SetItem(change.Occurrence, replacement);
        }
        return Serialize(observed, entries);
    }

    internal static ImmutableArray<byte> InsertCanonical(WindowsDacl baseline, WindowsAce entry, string authority, bool directory = false,
        bool ensure = false)
    {
        var observed = RequireExplicitAcl(baseline, authority);
        var addition = ValidateSimpleEntry(entry, authority);
        if ((!directory && addition.Flags != 0) || (directory && (addition.Flags & ~0x03) != 0))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ThisAccessEntryHasInheritanceFlagsText);
        if (ensure && observed.Entries.Any(rule => rule.Bytes.AsSpan().SequenceEqual(addition.Bytes.AsSpan())))
            return Serialize(observed, observed.Entries);
        if (ensure && observed.Entries.Any(rule => rule.Type == addition.Type && rule.Flags == addition.Flags && rule.Principal == addition.Principal))
            throw Fault.New<NotSupportedException>(PermissionsMsg.SimilarExplicitRuleAlreadyExistsReviewText);
        int insertion = observed.Entries.Length;
        int lastBlock = -1;
        for (int index = 0; index < observed.Entries.Length; index++)
        {
            var current = observed.Entries[index];
            if (current.Kind == WindowsAceKind.Opaque)
                throw Fault.New<NotSupportedException>(PermissionsMsg.OpaqueRulePreventsChoosingCanonicalInsertionText);
            int block = (current.Flags & Inherited) != 0 ? 2 : current.Kind == WindowsAceKind.Deny ? 0 : 1;
            if (block < lastBlock) throw Fault.New<NotSupportedException>(PermissionsMsg.ReviewExistingNoncanonicalOrderBeforeAddingText);
            lastBlock = block;
            if (insertion == observed.Entries.Length && (block == 2 || block == 1 && addition.Kind == WindowsAceKind.Deny))
                insertion = index;
        }
        return Serialize(observed, observed.Entries.Insert(insertion, addition));
    }

    internal static ImmutableArray<byte> ConvertInheritance(WindowsDacl baseline, string authority, WindowsInheritanceAction action)
    {
        var observed = RequireExplicitAcl(baseline, authority);
        if (action == WindowsInheritanceAction.ProtectCopy)
        {
            var entries = observed.Entries.Select(entry =>
            {
                if ((entry.Flags & Inherited) == 0) return entry;
                if (entry.Kind == WindowsAceKind.Opaque)
                    throw Fault.New<NotSupportedException>(PermissionsMsg.InheritedRuleUsesFormatFileCatCannotText);
                byte flags = (byte)(entry.Flags & ~Inherited);
                return entry with { Flags = flags, Bytes = entry.Bytes.SetItem(1, flags) };
            }).ToImmutableArray();
            return Serialize(observed, entries);
        }
        if (action is WindowsInheritanceAction.ProtectRemove or WindowsInheritanceAction.Enable)
            return Serialize(observed, observed.Entries.Where(entry => (entry.Flags & Inherited) == 0).ToImmutableArray());
        throw new ArgumentOutOfRangeException(nameof(action));
    }

    private static WindowsDacl RequireExplicitAcl(WindowsDacl baseline, string authority)
    {
        var observed = WindowsPermissionDescriptor.Dacl(baseline.SecurityDescriptor.AsSpan(), authority);
        if (observed.Form != WindowsDaclForm.Entries || observed.Revision is not (2 or 4))
            throw Fault.New<NotSupportedException>(PermissionsMsg.ReplacingAbsentNullUnsupportedDaclRequiresText);
        return observed;
    }

    private static WindowsAce ValidateSimpleEntry(WindowsAce entry, string authority)
    {
        if (entry.Kind == WindowsAceKind.Opaque || (entry.Flags & Inherited) != 0 ||
            entry.Bytes.Length is < 16 or > 76)
            throw Fault.New<NotSupportedException>(PermissionsMsg.ReplacementMustKnownExplicitAllowDenyText);
        var descriptor = new byte[28 + entry.Bytes.Length];
        descriptor[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(2), 0x8004);
        descriptor[16] = 20;
        descriptor[20] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(22), (ushort)(descriptor.Length - 20));
        descriptor[24] = 1;
        entry.Bytes.AsSpan().CopyTo(descriptor.AsSpan(28));
        var validated = WindowsPermissionDescriptor.Dacl(descriptor, authority).Entries[0];
        if (validated.Kind != entry.Kind || validated.Type != entry.Type || validated.Flags != entry.Flags ||
            validated.Mask != entry.Mask || validated.Principal != entry.Principal || validated.Bytes.Length != entry.Bytes.Length)
            throw Fault.New<InvalidDataException>(PermissionsMsg.TypedWindowsAccessEntryDiffersFromText);
        return validated;
    }

    private static ImmutableArray<byte> Serialize(WindowsDacl observed, ImmutableArray<WindowsAce> entries)
    {
        var descriptor = observed.SecurityDescriptor.AsSpan();
        int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[16..]);
        return Serialize(descriptor[offset..], 8 + observed.Entries.Sum(entry => entry.Bytes.Length),
            entries.Select(entry => entry.Bytes).ToImmutableArray());
    }

    internal static ImmutableArray<byte> Serialize(ReadOnlySpan<byte> acl, int previousEnd, ImmutableArray<ImmutableArray<byte>> entries)
    {
        int previousLength = BinaryPrimitives.ReadUInt16LittleEndian(acl[2..]);
        var trailing = acl.Slice(previousEnd, previousLength - previousEnd);
        int size = 8 + entries.Sum(entry => entry.Length) + trailing.Length;
        if (size > ushort.MaxValue || entries.Length > PermissionSnapshots.MaxAclEntries)
            throw Fault.New<OverflowException>(PermissionsMsg.PatchedWindowsAclExceedsItsNativeText);
        var bytes = new byte[size];
        acl[..8].CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)size);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)entries.Length);
        int cursor = 8;
        foreach (var entry in entries)
        {
            entry.AsSpan().CopyTo(bytes.AsSpan(cursor));
            cursor += entry.Length;
        }
        trailing.CopyTo(bytes.AsSpan(cursor));
        return ImmutableArray.Create(bytes);
    }
}
