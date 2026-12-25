using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.FileSystem;

/// <summary>Whether the identity-bound reviewed deletion and Trash route can act on an item's folder.</summary>
public static class ReviewedRemovalRoute
{
    /// <summary>Null when the route can bind removals there; otherwise the reason it refuses before any change.</summary>
    public static LocalizedText? Refusal(string path) =>
        OperatingSystem.IsWindows() ? WindowsRefusal(path) : UnixIdentifiedRemoval.RouteRefusal(path);

    /// <summary>
    /// Windows binds a removal through folders held from the volume root of a local fixed or removable drive, never a
    /// network location, and refuses a link or junction above the item, as the removal itself would.
    /// </summary>
    private static LocalizedText? WindowsRefusal(string path)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return FileSystemMsg.ItemPathCannotBeUsedText(ErrorText.ForPeople(ex));
        }
        string? root = Path.GetPathRoot(full);
        if (root is not { Length: 3 } || root[1] != ':' || root[2] != Path.DirectorySeparatorChar)
            return FileSystemMsg.RemovalNotOnNetworkPathText;
        try
        {
            var type = new DriveInfo(root).DriveType;
            if (type is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return FileSystemMsg.RemovalNotOnDriveOfKindText(type is DriveType.Network or DriveType.CDRom ? type : DriveType.Unknown);
            for (string? folder = Path.GetDirectoryName(full); folder is not null && folder.Length > root.Length;
                 folder = Path.GetDirectoryName(folder))
            {
                if (ReparseLinks.IsLink(folder))
                    return FileSystemMsg.ItemFolderReachedThroughLinkText(PathValue.Local(folder));
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return FileSystemMsg.ItemFolderNotCheckedText(ErrorText.ForPeople(ex));
        }
    }
}
