using System.Buffers.Binary;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>
/// Reads the native NTFS descriptor for the same object that the terminal properties page observed.
/// The native inspection pin is owned by the caller and must be disposed after copying its snapshot.
/// </summary>
public static class WindowsTerminalPermissionReader
{
    /// <summary>Names only exact basic access masks; the caller must keep the original mask visible too.</summary>
    public static WindowsAccessKind AccessKind(uint mask, byte flags, bool directory)
    {
        uint rights = WindowsFileAccessRights.MapGeneric(mask) | 0x100000 /* SYNCHRONIZE */;
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.FullControl)) return WindowsAccessKind.FullControl;
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.Modify)) return WindowsAccessKind.Modify;
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.ReadAndExecute))
            return directory && (flags & 3) == 2 ? WindowsAccessKind.ListFolderContents : WindowsAccessKind.ReadAndExecute;
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.Read)) return WindowsAccessKind.Read;
        return WindowsAccessKind.Special;
    }

    /// <summary>
    /// Every right a mask grants, by its file or folder name, as the desktop inspector lists them (generic bits mapped as
    /// Windows maps them for files); bits without a name are listed by value.
    /// </summary>
    public static IReadOnlyList<LocalizedText> DescribeRights(uint mask, bool directory)
    {
        uint rights = WindowsFileAccessRights.MapGeneric(mask);
        var names = new List<LocalizedText>();
        uint named = 0;
        void Add(uint bit, LocalizedText file, LocalizedText folder)
        {
            named |= bit;
            if ((rights & bit) != 0) names.Add(directory ? folder : file);
        }
        Add(0x1, PermissionsMsg.ReadDataText, PermissionsMsg.ListFolderText);
        Add(0x2, PermissionsMsg.WriteDataText, PermissionsMsg.CreateFilesText);
        Add(0x4, PermissionsMsg.AppendDataText, PermissionsMsg.CreateFoldersText);
        Add(0x20, PermissionsMsg.ExecuteFileText, PermissionsMsg.TraverseFolderText);
        Add(0x80, PermissionsMsg.ReadAttributesText, PermissionsMsg.ReadAttributesText);
        Add(0x8, PermissionsMsg.ReadExtendedAttributesText, PermissionsMsg.ReadExtendedAttributesText);
        Add(0x100, PermissionsMsg.WriteAttributesText, PermissionsMsg.WriteAttributesText);
        Add(0x10, PermissionsMsg.WriteExtendedAttributesText, PermissionsMsg.WriteExtendedAttributesText);
        Add(0x40, PermissionsMsg.DeleteChildrenText, PermissionsMsg.DeleteSubfoldersFilesText);
        Add(0x10000, PermissionsMsg.DeleteText, PermissionsMsg.DeleteText);
        Add(0x20000, PermissionsMsg.ReadPermissionsRightText, PermissionsMsg.ReadPermissionsRightText);
        Add(0x40000, PermissionsMsg.ChangePermissionsText, PermissionsMsg.ChangePermissionsText);
        Add(0x80000, PermissionsMsg.TakeOwnershipText, PermissionsMsg.TakeOwnershipText);
        Add(0x100000, PermissionsMsg.SynchronizeText, PermissionsMsg.SynchronizeText);
        Add(0x1000000, PermissionsMsg.AccessAuditRulesText, PermissionsMsg.AccessAuditRulesText);
        if ((rights & ~named) is uint other and not 0) names.Add(PermissionsMsg.OtherRightsText("0x" + other.ToString("X8", CultureInfo.InvariantCulture)));
        return names;
    }

    /// <summary>
    /// Which objects a rule reaches, in lower case for a sentence: a file's rule reaches only the file (unless it is
    /// inherit-only); a folder's follows its inheritance flags, as Explorer's "Applies to" names them.
    /// </summary>
    public static LocalizedText DescribeAppliesTo(byte flags, bool directory)
    {
        bool files = (flags & 1) != 0, folders = (flags & 2) != 0, oneLevel = (flags & 4) != 0, inheritOnly = (flags & 8) != 0;
        if (!directory) return inheritOnly ? PermissionsMsg.NothingInheritOnlyFileText : PermissionsMsg.ThisFileOnlyText;
        var scope = (files, folders, inheritOnly) switch
        {
            (false, false, false) => PermissionsMsg.ThisFolderOnlyText,
            (false, false, true) => PermissionsMsg.NothingInheritOnlyNoTargetsText,
            (true, true, false) => PermissionsMsg.ThisFolderSubfoldersFilesText,
            (false, true, false) => PermissionsMsg.ThisFolderSubfoldersText,
            (true, false, false) => PermissionsMsg.ThisFolderFilesText,
            (true, true, true) => PermissionsMsg.SubfoldersFilesOnlyText,
            (false, true, true) => PermissionsMsg.SubfoldersOnlyText,
            (true, false, true) => PermissionsMsg.FilesOnlyText,
        };
        return oneLevel && (files || folders) ? PermissionsMsg.AppliesToOneLevelText(scope) : scope;
    }

    public static PermissionInspection Inspect(ItemRef source, FileDetailsSnapshot properties, CancellationToken cancellation,
        bool qualifyFolderOnly = false)
    {
        if (!OperatingSystem.IsWindows()) throw Fault.New<PlatformNotSupportedException>(PermissionsMsg.WindowsPermissionsRequireWindowsText);
        string path = source.FileSystemPath ?? throw Fault.New<NotSupportedException>(PermissionsMsg.SelectLocalFileFolderText);
        if (!string.Equals(path, properties.Path, StringComparison.Ordinal) ||
            source.Kind is not (EntryKind.File or EntryKind.Directory) ||
            properties.Kind != (source.Kind == EntryKind.File ? FileObjectKind.File : FileObjectKind.Directory) ||
            source.Flags.HasFlag(EntryFlags.Link) || properties.ReparseTag.State == FactState.Known ||
            properties.NativeAttributes.State == FactState.Known &&
            (properties.NativeAttributes.Value & (ulong)FileAttributes.ReparsePoint) != 0)
            throw Fault.New<NotSupportedException>(PermissionsMsg.SelectObservedRegularFileFolderItselfText);
        if (properties.Identity is not { State: FactState.Known, Value: { WindowsFileId: true } identity } ||
            !ulong.TryParse(identity.Device, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong volume) ||
            !UInt128.TryParse(identity.Object, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt128 objectId))
            throw Fault.New<NotSupportedException>(PermissionsMsg.PropertiesPageDidNotObtainNativeText());

        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128LittleEndian(bytes, objectId);
        var subject = new PermissionSubject(source.Parent, path, path,
            new PermissionAuthority(PermissionAuthorityKind.Local, "local", 0),
            source.Kind == EntryKind.File ? PermissionObjectKind.File : PermissionObjectKind.Directory,
            PermissionLinkPolicy.NoFollow, ExpectedObject: new FileIdentity(volume, Convert.ToHexString(bytes)));
        return new WindowsPermissionService(qualifyFolderOnly: qualifyFolderOnly).Inspect(subject,
            WindowsPermissionService.DiscretionarySections, cancellation);
    }
}
