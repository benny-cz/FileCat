namespace FileCat.Core.FileSystem;

/// <summary>Whether the identity-bound reviewed deletion and Trash route can act on an item's folder.</summary>
public static class ReviewedRemovalRoute
{
    /// <summary>Null when the route can bind removals there; otherwise the reason it refuses before any change.</summary>
    public static string? Refusal(string path) =>
        OperatingSystem.IsWindows() ? WindowsRefusal(path) : UnixIdentifiedRemoval.RouteRefusal(path);

    /// <summary>
    /// Windows binds a removal through folders held from the volume root of a local fixed or removable drive, never a
    /// network location, and refuses a link or junction above the item, as the removal itself would.
    /// </summary>
    private static string? WindowsRefusal(string path)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "The item's path cannot be used: " + ex.Message;
        }
        string? root = Path.GetPathRoot(full);
        if (root is not { Length: 3 } || root[1] != ':' || root[2] != Path.DirectorySeparatorChar)
            return "Identity-bound removal works on local drives; this item is on a network or device path.";
        try
        {
            var type = new DriveInfo(root).DriveType;
            if (type is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return "Identity-bound removal works on local fixed and removable drives; this item is on " + (type switch
                {
                    DriveType.Network => "a network drive.",
                    DriveType.CDRom => "an optical drive.",
                    _ => "a drive of unknown type.",
                });
            for (string? folder = Path.GetDirectoryName(full); folder is not null && folder.Length > root.Length;
                 folder = Path.GetDirectoryName(folder))
            {
                if (ReparseLinks.IsLink(folder))
                    return "The item's folder is reached through a link or junction (" + folder +
                        "); identity-bound removal does not follow it.";
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "The item's folder could not be checked: " + ex.Message;
        }
    }
}
