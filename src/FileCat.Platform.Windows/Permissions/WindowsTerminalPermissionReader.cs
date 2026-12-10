using System.Buffers.Binary;
using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Permissions;
using FileCat.Core.Records;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows.Permissions;

/// <summary>
/// Reads the native NTFS descriptor for the same object that the terminal properties page observed.
/// The native inspection pin is owned by the caller and must be disposed after copying its snapshot.
/// </summary>
public static class WindowsTerminalPermissionReader
{
    /// <summary>What <see cref="DescribeAccess"/> answers for a mask that is no basic combination.</summary>
    public const string SpecialAccess = "Special";

    /// <summary>Names only exact basic access masks; the caller must keep the original mask visible too.</summary>
    public static string DescribeAccess(uint mask, byte flags, bool directory)
    {
        uint rights = WindowsFileAccessRights.MapGeneric(mask) | 0x100000 /* SYNCHRONIZE */;
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.FullControl)) return "Full control";
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.Modify)) return "Modify";
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.ReadAndExecute))
            return directory && (flags & 3) == 2 ? "List folder contents" : "Read and execute";
        if (rights == WindowsFileAccessRights.PresetMask(WindowsFileAccessPreset.Read)) return "Read";
        return SpecialAccess;
    }

    /// <summary>
    /// Every right a mask grants, by its file or folder name, as the desktop inspector lists them (generic bits mapped as
    /// Windows maps them for files); bits without a name are listed by value.
    /// </summary>
    public static IReadOnlyList<string> DescribeRights(uint mask, bool directory)
    {
        uint rights = WindowsFileAccessRights.MapGeneric(mask);
        var names = new List<string>();
        uint named = 0;
        void Add(uint bit, string file, string folder)
        {
            named |= bit;
            if ((rights & bit) != 0) names.Add(directory ? folder : file);
        }
        Add(0x1, "Read data", "List folder");
        Add(0x2, "Write data", "Create files");
        Add(0x4, "Append data", "Create folders");
        Add(0x20, "Execute file", "Traverse folder");
        Add(0x80, "Read attributes", "Read attributes");
        Add(0x8, "Read extended attributes", "Read extended attributes");
        Add(0x100, "Write attributes", "Write attributes");
        Add(0x10, "Write extended attributes", "Write extended attributes");
        Add(0x40, "Delete children", "Delete subfolders and files");
        Add(0x10000, "Delete", "Delete");
        Add(0x20000, "Read permissions", "Read permissions");
        Add(0x40000, "Change permissions", "Change permissions");
        Add(0x80000, "Take ownership", "Take ownership");
        Add(0x100000, "Synchronize", "Synchronize");
        Add(0x1000000, "Access audit rules", "Access audit rules");
        if ((rights & ~named) is uint other and not 0) names.Add($"Other rights 0x{other:X8}");
        return names;
    }

    /// <summary>
    /// Which objects a rule reaches, in lower case for a sentence: a file's rule reaches only the file (unless it is
    /// inherit-only); a folder's follows its inheritance flags, as Explorer's "Applies to" names them.
    /// </summary>
    public static string DescribeAppliesTo(byte flags, bool directory)
    {
        bool files = (flags & 1) != 0, folders = (flags & 2) != 0, oneLevel = (flags & 4) != 0, inheritOnly = (flags & 8) != 0;
        if (!directory) return inheritOnly ? "nothing (inherit-only on a file)" : "this file only";
        string scope = (files, folders, inheritOnly) switch
        {
            (false, false, false) => "this folder only",
            (false, false, true) => "nothing (inherit-only, no targets)",
            (true, true, false) => "this folder, subfolders and files",
            (false, true, false) => "this folder and subfolders",
            (true, false, false) => "this folder and files",
            (true, true, true) => "subfolders and files only",
            (false, true, true) => "subfolders only",
            (true, false, true) => "files only",
        };
        return oneLevel && (files || folders) ? scope + ", one level" : scope;
    }

    public static PermissionInspection Inspect(ItemRef source, FileDetailsSnapshot properties, CancellationToken cancellation,
        bool qualifyFolderOnly = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows permissions require Windows.");
        string path = source.FileSystemPath ?? throw new NotSupportedException("Select a local file or folder.");
        if (!string.Equals(path, properties.Path, StringComparison.Ordinal) ||
            source.Kind is not (EntryKind.File or EntryKind.Directory) ||
            properties.Kind != (source.Kind == EntryKind.File ? FileObjectKind.File : FileObjectKind.Directory) ||
            source.Flags.HasFlag(EntryFlags.Link) || properties.ReparseTag.State == FactState.Known ||
            properties.NativeAttributes.State == FactState.Known &&
            (properties.NativeAttributes.Value & (ulong)FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Select the observed regular file or folder itself; links and reparse points have no local ACL route.");
        if (properties.Identity is not { State: FactState.Known, Source: "FileIdInfo", Value: { } identity } ||
            !ulong.TryParse(identity.Device, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong volume) ||
            !UInt128.TryParse(identity.Object, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt128 objectId))
            throw new NotSupportedException("The properties page did not obtain a native file ID. Press R to read this item again.");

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
