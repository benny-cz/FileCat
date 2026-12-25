namespace FileCat.Remote.Sftp;

/// <summary>
/// Look at each folder of a server path as itself, never through a link, before treating the last one as a write target.
/// A job asks again for every file it writes, so where the server can be asked this must not cost a listing of every folder.
/// </summary>
internal static class RemoteDirectoryReview
{
    internal static bool IsOrdinary(ISftpChannel channel, string path, CancellationToken ct,
        Action? checkpoint = null)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal)) return false;
        string cursor = "/";
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            bool ordinary = CanLookUp(channel, part)
                ? Lookup(channel, cursor, part, ct) is { IsDirectory: true, IsLink: false }
                : channel.ListAll(cursor, ct).FirstOrDefault(entry =>
                    string.Equals(entry.Name, part, StringComparison.Ordinal)) is { IsDirectory: true, IsLink: false };
            if (!ordinary) return false;
            cursor = RemotePath.Combine(cursor, part);
        }
        ct.ThrowIfCancellationRequested();
        checkpoint?.Invoke();
        // By now the server has answered for the folder itself, except for the root, which has no name in a folder above it.
        if (channel.LooksUpLinksThemselves) return cursor != "/" || channel.LookupExact(cursor, ct) is { IsDirectory: true };
        channel.ListAll(cursor, ct);
        return true;
    }

    /// <summary>
    /// Whether to ask the server for this name instead of listing its folder. A server on Windows takes a backslash for a
    /// separator too: asked for www\current it looks through www, which may be a link. Such a name counts only where a listing
    /// has it.
    /// </summary>
    internal static bool CanLookUp(ISftpChannel channel, string name) => channel.LooksUpLinksThemselves && !name.Contains('\\');

    /// <summary>
    /// What the folder holds under exactly this name, a link as itself, where <see cref="CanLookUp"/> allows to ask. "." and
    /// "..", which a server would answer for though no listing reports them, are not there.
    /// </summary>
    internal static RemoteStat? Lookup(ISftpChannel channel, string folder, string name, CancellationToken ct) =>
        RemotePath.ProblemWithName(name) is null ? channel.LookupExact(RemotePath.Combine(folder, name), ct) : null;
}
