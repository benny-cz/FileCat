using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Remote.Messages;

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
                throw Fault.New<IOException>(SftpMsg.EditedPathLeftFolderText);
            ReviewOrdinaryFolder(channel, parent, ct, check);
            if (Entry(channel, parent, RemotePath.Name(path), ct, check) is not { } beforeEntry) return (null, null);
            if (beforeEntry.IsLink || beforeEntry.IsDirectory)
                throw Fault.New<IOException>(SftpMsg.EditedNameIsLinkOrFolderText);
            var before = channel.Stat(path);
            if (before is not { IsDirectory: false, IsLink: false } stat ||
                stat.Size != beforeEntry.Size || stat.ModifiedUtc != beforeEntry.ModifiedUtc)
                throw Fault.New<IOException>(SftpMsg.ServerFileChangedDuringReviewText);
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
                throw Fault.New<IOException>(SftpMsg.ServerFileChangedDuringBaselineText);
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
                throw Fault.New<IOException>(SftpMsg.ServerFolderChangedOrLinkText);
            cursor = RemotePath.Combine(cursor, part);
        }
    }

    /// <summary>What the folder holds under exactly this name, a link as itself: the server is asked for it, or else the folder is listed.</summary>
    private static RemoteStat? Entry(ISftpChannel channel, string folder, string name, CancellationToken ct, Action? check)
    {
        if (RemoteDirectoryReview.CanLookUp(channel, name)) return RemoteDirectoryReview.Lookup(channel, folder, name, ct);
        var budget = new RemoteListingBudget(job: true);
        IRemoteEntry? found = null;
        foreach (var entry in channel.ListAll(folder, ct))
        {
            ct.ThrowIfCancellationRequested();
            check?.Invoke();
            budget.Add(entry.Name);
            if (entry.Name != name) continue;
            if (found is not null) throw Fault.New<IOException>(SftpMsg.EditedNameListedMoreThanOnceText);
            found = entry;
        }
        return found is null ? null : new RemoteStat(found.IsDirectory, found.IsLink, found.Size, found.ModifiedUtc);
    }
}
