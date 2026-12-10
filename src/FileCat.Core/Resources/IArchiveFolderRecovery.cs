namespace FileCat.Core.Resources;

/// <summary>Finds a surviving parent only after a complete archive index confirms the displayed folder is gone.</summary>
public interface IArchiveFolderRecovery
{
    Location? TryNearestExistingFolder(Location location, CancellationToken ct);
}

internal static class ArchiveFolderRecovery
{
    internal static Location? Nearest<T>(Location location, IReadOnlyDictionary<string, List<T>> children)
    {
        if (children.ContainsKey(location.Path)) return null;
        string path = location.Path;
        while (true)
        {
            int slash = path.LastIndexOf('/');
            path = slash < 0 ? string.Empty : path[..slash];
            if (children.ContainsKey(path)) return location.WithPath(path);
            if (path.Length == 0) return null;
        }
    }
}
