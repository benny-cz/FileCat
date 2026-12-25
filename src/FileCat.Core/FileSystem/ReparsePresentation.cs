using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Metadata;
using FileCat.Core.Resources;
using FileCat.Core.Search;

namespace FileCat.Core.FileSystem;

/// <summary>Observed type only. This taxonomy grants no traversal or mutation permission.</summary>
public enum ReparseKind { None, Unavailable, Unknown, SymbolicLink, MountPoint, WslLink, AppAlias, Cloud, Wof, Special }

public sealed record ReparseDescription(uint Tag, ReparseKind Kind, LocalizedText Label)
{
    public bool IsNameSurrogate => (Tag & 0x20000000) != 0;
    public bool HasLinkPresentation => Kind is ReparseKind.SymbolicLink or ReparseKind.MountPoint or ReparseKind.WslLink;
}

/// <summary>Stored names are never executable commands. Target existence has not been checked.</summary>
public sealed record StoredLinkTarget(string SubstituteName, string PrintName, bool Relative);

public static class ReparsePresentation
{
    public static bool IsCloudTag(uint tag) => (tag & 0xFFFF0FFF) == 0x9000001A;

    public static ReparseDescription Describe(uint tag) => tag switch
    {
        0 => new(tag, ReparseKind.Unavailable, FileSystemMsg.ReparsePointTypeUnavailableText),
        ReparseLinks.SymbolicLinkTag => new(tag, ReparseKind.SymbolicLink, FileSystemMsg.SymbolicLinkText),
        ReparseLinks.MountPointTag => new(tag, ReparseKind.MountPoint, FileSystemMsg.JunctionVolumeMountText),
        ReparseLinks.WslSymbolicLinkTag => new(tag, ReparseKind.WslLink, FileSystemMsg.WslSymbolicLinkText),
        ReparseLinks.AppExecutionAliasTag => new(tag, ReparseKind.AppAlias, FileSystemMsg.AppExecutionAliasText),
        0x80000017 => new(tag, ReparseKind.Wof, FileSystemMsg.WofBackedFileText),
        _ when IsCloudTag(tag) => new(tag, ReparseKind.Cloud, FileSystemMsg.CloudManagedItemText),
        0x80000023 => new(tag, ReparseKind.Special, FileSystemMsg.UnixDomainSocketText),
        0x80000024 => new(tag, ReparseKind.Special, FileSystemMsg.WslFifoText),
        0x80000025 => new(tag, ReparseKind.Special, FileSystemMsg.WslCharacterDeviceText),
        0x80000026 => new(tag, ReparseKind.Special, FileSystemMsg.WslBlockDeviceText),
        0xC0000004 or 0x80000006 => new(tag, ReparseKind.Special, FileSystemMsg.HierarchicalStorageReparsePointText),
        0x80000007 => new(tag, ReparseKind.Special, FileSystemMsg.SingleInstanceStorageText),
        0x80000008 => new(tag, ReparseKind.Special, FileSystemMsg.WimImageMountText),
        0x80000009 => new(tag, ReparseKind.Special, FileSystemMsg.ClusterSharedVolumeText),
        0x8000000A or 0x80000012 => new(tag, ReparseKind.Special, FileSystemMsg.DfsReparsePointText),
        0x80000013 => new(tag, ReparseKind.Special, FileSystemMsg.DataDeduplicationText),
        0x80000014 => new(tag, ReparseKind.Special, FileSystemMsg.NfsReparsePointText),
        0x80000015 or 0x80000021 => new(tag, ReparseKind.Special, FileSystemMsg.ProviderPlaceholderText),
        0x80000018 or 0x90001018 or 0xA000001F or 0xA0000027 or 0xA0001027 => new(tag, ReparseKind.Special, FileSystemMsg.WindowsContainerIsolationText),
        0xA0000019 => new(tag, ReparseKind.Special, FileSystemMsg.GlobalReparsePointText),
        0x9000001C or 0xA0000022 => new(tag, ReparseKind.Special, FileSystemMsg.ProjectedFileSystemReparsePointText),
        0x8000001E or 0x90000027 => new(tag, ReparseKind.Special, FileSystemMsg.AzureFileSyncText),
        0x80000020 => new(tag, ReparseKind.Special, FileSystemMsg.UnhandledReparsePointText),
        0xA0000028 => new(tag, ReparseKind.Special, FileSystemMsg.DatalessCimText),
        0x80000005 => new(tag, ReparseKind.Special, FileSystemMsg.DriveExtenderText),
        0x8000000B => new(tag, ReparseKind.Special, FileSystemMsg.FilterManagerTestTagText),
        0xA0000010 => new(tag, ReparseKind.Special, FileSystemMsg.IisCacheText),
        0xC0000014 => new(tag, ReparseKind.Special, FileSystemMsg.UnusedAppXStreamTagText),
        0x80000016 => new(tag, ReparseKind.Special, FileSystemMsg.DynamicFileFilterText),
        _ => new(tag, ReparseKind.Unknown, FileSystemMsg.ReparsePointUnknownTypeText),
    };

    /// <summary>
    /// The name Microsoft gives a tag it publishes (the Windows SDK's winnt.h and ntifs.h, MS-FSCC 2.1.2.1); null for
    /// any other tag, third-party ones included.
    /// </summary>
    [return: Technical]
    public static string? TagName(uint tag) => tag switch
    {
        0xA0000003 => "IO_REPARSE_TAG_MOUNT_POINT",
        0xC0000004 => "IO_REPARSE_TAG_HSM",
        0x80000005 => "IO_REPARSE_TAG_DRIVE_EXTENDER",
        0x80000006 => "IO_REPARSE_TAG_HSM2",
        0x80000007 => "IO_REPARSE_TAG_SIS",
        0x80000008 => "IO_REPARSE_TAG_WIM",
        0x80000009 => "IO_REPARSE_TAG_CSV",
        0x8000000A => "IO_REPARSE_TAG_DFS",
        0x8000000B => "IO_REPARSE_TAG_FILTER_MANAGER",
        0xA000000C => "IO_REPARSE_TAG_SYMLINK",
        0xA0000010 => "IO_REPARSE_TAG_IIS_CACHE",
        0x80000012 => "IO_REPARSE_TAG_DFSR",
        0x80000013 => "IO_REPARSE_TAG_DEDUP",
        0xC0000014 => "IO_REPARSE_TAG_APPXSTRM",
        0x80000014 => "IO_REPARSE_TAG_NFS",
        0x80000015 => "IO_REPARSE_TAG_FILE_PLACEHOLDER",
        0x80000016 => "IO_REPARSE_TAG_DFM",
        0x80000017 => "IO_REPARSE_TAG_WOF",
        0x80000018 => "IO_REPARSE_TAG_WCI",
        0x90001018 => "IO_REPARSE_TAG_WCI_1",
        0xA0000019 => "IO_REPARSE_TAG_GLOBAL_REPARSE",
        0x9000001A => "IO_REPARSE_TAG_CLOUD",
        _ when IsCloudTag(tag) => $"IO_REPARSE_TAG_CLOUD_{(tag >> 12) & 0xF:X}",
        0x8000001B => "IO_REPARSE_TAG_APPEXECLINK",
        0x9000001C => "IO_REPARSE_TAG_PROJFS",
        0xA000001D => "IO_REPARSE_TAG_LX_SYMLINK",
        0x8000001E => "IO_REPARSE_TAG_STORAGE_SYNC",
        0xA000001F => "IO_REPARSE_TAG_WCI_TOMBSTONE",
        0x80000020 => "IO_REPARSE_TAG_UNHANDLED",
        0x80000021 => "IO_REPARSE_TAG_ONEDRIVE",
        0xA0000022 => "IO_REPARSE_TAG_PROJFS_TOMBSTONE",
        0x80000023 => "IO_REPARSE_TAG_AF_UNIX",
        0x80000024 => "IO_REPARSE_TAG_LX_FIFO",
        0x80000025 => "IO_REPARSE_TAG_LX_CHR",
        0x80000026 => "IO_REPARSE_TAG_LX_BLK",
        0x90000027 => "IO_REPARSE_TAG_STORAGE_SYNC_FOLDER",
        0xA0000027 => "IO_REPARSE_TAG_WCI_LINK",
        0xA0001027 => "IO_REPARSE_TAG_WCI_LINK_1",
        0xA0000028 => "IO_REPARSE_TAG_DATALESS_CIM",
        _ => null,
    };

    /// <summary>
    /// What a tag means in plain words, a line each: the meaning, the tag's number and published name ("Tag 0x… · IO_…"),
    /// then what the number's flag bits say. What the Reparse type column explains for a value; a tag FileCat does not
    /// know is still described by its bits.
    /// </summary>
    public static IReadOnlyList<TipLine> Explain(uint tag)
    {
        var code = new TipLine(Fmt.Parts(FileSystemMsg.ReparseTagText($"0x{tag:X8}"),
            TagName(tag) is { } name ? LocalizedText.Of(MessageArg.Code(name)) : null), TipLineKind.Code);
        if (tag == 0) return [Meaning(tag), code];
        var bits = Fmt.Parts((tag & 0x80000000) != 0 ? FileSystemMsg.ReparseTagMicrosoftText : FileSystemMsg.ReparseTagThirdPartyText,
            (tag & 0x20000000) != 0 ? FileSystemMsg.ReparseTagNameSurrogateText : null,
            (tag & 0x10000000) != 0 ? FileSystemMsg.ReparseTagFolderContentsText : null);
        return [Meaning(tag), code, bits];
    }

    private static LocalizedText Meaning(uint tag) => tag switch
    {
        0 => FileSystemMsg.ReparsePointWhoseTagCouldNotText,
        ReparseLinks.SymbolicLinkTag => FileSystemMsg.SymbolicLinkWindowsFollowsPathStoredText,
        ReparseLinks.MountPointTag => FileSystemMsg.JunctionVolumeMountPointOpeningThisText,
        ReparseLinks.WslSymbolicLinkTag => FileSystemMsg.LinuxSymbolicLinkMadeWslLinuxText,
        ReparseLinks.AppExecutionAliasTag => FileSystemMsg.AppExecutionAliasRunningItStartsText,
        0x80000017 => FileSystemMsg.FileWhoseDataWindowsOverlayFilterText,
        _ when IsCloudTag(tag) => FileSystemMsg.CloudFilesItemThatSyncAppText,
        0x80000023 => FileSystemMsg.UnixDomainSocketAfunixAddressProgramText,
        0x80000024 => FileSystemMsg.LinuxNamedPipeFifoMadeWslText,
        0x80000025 => FileSystemMsg.LinuxCharacterDeviceFileMadeWslText,
        0x80000026 => FileSystemMsg.LinuxBlockDeviceFileMadeWslText,
        0xC0000004 or 0x80000006 => FileSystemMsg.HierarchicalStorageManagementObsoleteProductDataText,
        0x80000005 => FileSystemMsg.DriveExtenderFromWindowsHomeServerText,
        0x80000007 => FileSystemMsg.SingleInstanceStorageSisIdenticalFilesText,
        0x80000008 => FileSystemMsg.ItemWimImageMountedThroughWimText,
        0x80000009 => FileSystemMsg.ClusterSharedVolumesVersion1FromText,
        0x8000000A => FileSystemMsg.DfsNamespaceLinkClientsThatOpenText,
        0x8000000B => FileSystemMsg.UsedByFilterManagerTestHarnessText,
        0xA0000010 => FileSystemMsg.UsedByInternetInformationServicesIisText,
        0x80000012 => FileSystemMsg.UsedByDfsReplicationText,
        0x80000013 => FileSystemMsg.FileOptimizedByDataDeduplicationItsText,
        0xC0000014 => FileSystemMsg.AppXStreamTagThatMicrosoftListsText,
        0x80000014 => FileSystemMsg.UsedByWindowsNfsComponentExampleText,
        0x80000015 => FileSystemMsg.ObsoletePlaceholderFileFromWindows81sText,
        0x80000016 => FileSystemMsg.UsedByDynamicFileFilterText,
        0x80000018 or 0x90001018 or 0xA000001F or 0xA0000027 or 0xA0001027 or 0x80000020 =>
            FileSystemMsg.UsedByWindowsContainerIsolationFilesText,
        0xA0000019 => FileSystemMsg.NamedPipeLinkFromWindowsContainerText,
        0x9000001C => FileSystemMsg.ProjectedFileSystemPlaceholderProviderAppText,
        0xA0000022 => FileSystemMsg.ProjectedFileSystemTombstoneMarksProjectedText,
        0x8000001E => FileSystemMsg.AzureFileSyncFileWhoseDataText,
        0x90000027 => FileSystemMsg.AzureFileSyncFolderText,
        0x80000021 => FileSystemMsg.OneDriveTagThatMicrosoftListsAsText,
        0xA0000028 => FileSystemMsg.MicrosoftListsThisTagWindowsSdkText,
        _ => (tag & 0x80000000) != 0
            ? FileSystemMsg.MicrosoftTagThatFileCatDoesNotText
            : FileSystemMsg.TagThatFileCatDoesNotKnowText,
    };

    /// <summary>Parses the data portion, excluding the 8-byte reparse header; malformed UTF-16 is refused.</summary>
    public static StoredLinkTarget? ParseLink(uint tag, ReadOnlySpan<byte> data)
    {
        int header = tag switch { ReparseLinks.SymbolicLinkTag => 12, ReparseLinks.MountPointTag => 8, _ => 0 };
        if (header == 0 || data.Length < header || data.Length > 16 * 1024 - 8) return null;
        uint flags = header == 12 ? BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) : 0;
        if ((flags & ~1u) != 0) return null;
        try
        {
            string? sub = Name(data, header, 0), print = Name(data, header, 4);
            return sub is null || print is null || sub.Length == 0 ? null : new(sub, print, (flags & 1) != 0);
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static string? Name(ReadOnlySpan<byte> data, int header, int field)
    {
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(data[field..]);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(data[(field + 2)..]);
        if (((offset | length) & 1) != 0 || offset > data.Length - header || length > data.Length - header - offset) return null;
        string name = new UnicodeEncoding(false, false, true).GetString(data.Slice(header + offset, length));
        return name.Contains('\0') ? null : name;
    }
}

/// <summary>Shared, cached-only row presentation. Provider descriptions retain ownership.</summary>
public static class EntryPresentation
{
    public static bool IsWindowsFileSystem(in EntryData entry, Location? location = null)
    {
        var origin = (entry.Tag as ResultTag)?.Parent ?? location;
        return OperatingSystem.IsWindows() && (origin is null || origin.IsFileSystem);
    }

    public static bool IsLink(in EntryData entry, Location? location = null)
    {
        var origin = (entry.Tag as ResultTag)?.Parent ?? location;
        if ((origin is null || origin.IsFileSystem) && (entry.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            return OperatingSystem.IsWindows() ? ReparsePresentation.Describe(entry.NativeReparseTag).HasLinkPresentation : true;
        return entry.Has(EntryFlags.Link);
    }

    [DisplayText]
    public static string Kind(in EntryData entry, Location? location = null) => entry.Tag is IDisplayDetails details
        ? details.KindText
        : IsWindowsFileSystem(entry, location) && (entry.Attributes & (uint)FileAttributes.ReparsePoint) != 0
            ? ReparsePresentation.Describe(entry.NativeReparseTag).Label
            : IsLink(entry, location) ? FileSystemMsg.SymbolicLink : string.Empty;
}
