using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;

namespace FileCat.Remote.Sftp;

/// <summary>One bounded, link-free server-file observation for an explicit edit commit.</summary>
public static class RemoteEditRevision
{
    public static (ContentRevision? Revision, string? Sha256) Read(SftpProvider provider, Location folder,
        string path, CancellationToken ct, Action? check = null)
    {
        using var lease = provider.Lease(folder, ct);
        try
        {
            var channel = lease.Channel;
            string parent = provider.Resolve(folder, channel);
            if (!parent.StartsWith("/", StringComparison.Ordinal) ||
                RemotePath.Parent(path) != parent || RemotePath.ProblemWithName(RemotePath.Name(path)) is not null)
                throw new IOException("The edited server path no longer belongs to this folder.");
            ReviewOrdinaryFolder(channel, parent, ct, check);
            var beforeEntry = Entry(channel, parent, RemotePath.Name(path), ct, check);
            if (beforeEntry is null) return (null, null);
            if (beforeEntry.IsLink || beforeEntry.IsDirectory)
                throw new IOException("The edited server name is now a link or folder; the private edit is kept.");
            var before = channel.Stat(path);
            if (before is not { IsDirectory: false, IsLink: false } stat ||
                stat.Size != beforeEntry.Size || stat.ModifiedUtc != beforeEntry.ModifiedUtc)
                throw new IOException("The server file changed while its edit was reviewed; the private edit is kept.");
            check?.Invoke();
            byte[] digest;
            using (var stream = channel.OpenRead(path, stat.Size))
                digest = PortableFileOperations.HashStream(stream, HashAlgorithmName.SHA256, ct,
                    progress: _ => check?.Invoke(), expectedLength: stat.Size);
            check?.Invoke();
            var afterEntry = Entry(channel, parent, RemotePath.Name(path), ct, check);
            var after = channel.Stat(path);
            if (afterEntry is not { IsLink: false, IsDirectory: false } latest ||
                after is not { IsDirectory: false, IsLink: false } final ||
                latest.Size != stat.Size || latest.ModifiedUtc != stat.ModifiedUtc ||
                final.Size != stat.Size || final.ModifiedUtc != stat.ModifiedUtc)
                throw new IOException("The server file changed while its edit baseline was checked; the private edit is kept.");
            return (new ContentRevision(stat.Size, stat.ModifiedUtc.Ticks), Convert.ToHexString(digest));
        }
        catch (RemoteDisconnectedException) { lease.Broken = true; throw; }
    }

    private static void ReviewOrdinaryFolder(ISftpChannel channel, string path, CancellationToken ct, Action? check)
    {
        string cursor = "/";
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            check?.Invoke();
            if (Entry(channel, cursor, part, ct, check) is not { IsDirectory: true, IsLink: false })
                throw new IOException("A server folder changed or became a link; the private edit is kept.");
            cursor = RemotePath.Combine(cursor, part);
        }
    }

    private static IRemoteEntry? Entry(ISftpChannel channel, string folder, string name, CancellationToken ct, Action? check)
    {
        var budget = new RemoteListingBudget(job: true);
        IRemoteEntry? found = null;
        foreach (var entry in channel.ListAll(folder, ct))
        {
            ct.ThrowIfCancellationRequested();
            check?.Invoke();
            budget.Add(entry.Name);
            if (entry.Name != name) continue;
            if (found is not null) throw new IOException("The server listed the edited name more than once; the private edit is kept.");
            found = entry;
        }
        return found;
    }
}
