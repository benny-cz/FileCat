using FileCat.Core.Compare;
using FileCat.Core.Resources;

namespace FileCat.Remote.Sftp;

/// <summary>
/// Name equivalence in a server's folders (C-02). A server's folders lie outside the known classes: a server can set case
/// sensitivity per folder or serve several file systems under one path, so every folder is probed, and the probe chooses
/// between NFC alone and the wide key. The lookup asks for exactly the name, with a link reported as itself (SFTP LSTAT,
/// with no REALPATH first), up to 16 at a time over one connection; an FTP connection answers one at a time. A server
/// gives no file ID that names the stored file, so a lookup confirms a pair by type, size and modification time.
/// </summary>
internal sealed class SftpNameFacts(SftpProvider provider) : IFolderNameFacts
{
    public FolderFacts Describe(Location folder, CancellationToken ct) => new(FolderClass.Unknown)
    {
        TypeName = provider.IsFtpLocation(folder) ? "FTP" : "SFTP",
        Network = true,
        FileIdsCount = false,
        OneCaseRule = false,
    };

    public INameLookupSession OpenLookups(Location folder, CancellationToken ct)
    {
        var lease = provider.Lease(folder, ct);
        try { return new Session(lease, provider.Resolve(folder, lease.Channel), serial: provider.IsFtpLocation(folder)); }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>A name a server folder cannot hold as FileCat would send it: no part of a path, and valid UTF-8.</summary>
    public string? RefuseName(string name)
    {
        if (RemotePath.ProblemWithName(name) is { } problem) return problem;
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1])) { i++; continue; }
            if (char.IsSurrogate(name[i]) || name[i] == (char)0xFFFD)
                return "The name is not valid Unicode, or stands for bytes that are not, so it cannot be sent to the server as it is.";
        }
        return null;
    }

    private sealed class Session(SftpLease lease, string folder, bool serial) : INameLookupSession
    {
        private readonly Lock _gate = new();

        public NameLookup Lookup(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string path = RemotePath.Combine(folder, name);
            RemoteStat? stat;
            try
            {
                if (serial)
                {
                    lock (_gate) stat = lease.Channel.LookupExact(path, ct);
                }
                else stat = lease.Channel.LookupExact(path, ct);
            }
            catch (FileNotFoundException) { return NameLookup.NotFound; }
            catch (RemoteDisconnectedException)
            {
                lease.Broken = true;
                throw;
            }
            if (stat is not { } found) return NameLookup.NotFound;
            return new NameLookup(NameLookupOutcome.Found)
            {
                IsDirectory = found.IsDirectory,
                IsLink = found.IsLink,
                Size = found.IsDirectory ? -1 : found.Size,
                ModifiedTicks = found.ModifiedUtc > DateTime.MinValue ? found.ModifiedUtc.Ticks : 0,
            };
        }

        public void Dispose() => lease.Dispose();
    }
}
