namespace FileCat.Remote.Sftp;

/// <summary>Read each server path component as a listed entry before treating a folder as a write target.</summary>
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
            var child = channel.ListAll(cursor, ct).FirstOrDefault(entry =>
                string.Equals(entry.Name, part, StringComparison.Ordinal));
            if (child is not { IsDirectory: true, IsLink: false }) return false;
            cursor = RemotePath.Combine(cursor, part);
        }
        ct.ThrowIfCancellationRequested();
        checkpoint?.Invoke();
        channel.ListAll(cursor, ct);
        return true;
    }
}
