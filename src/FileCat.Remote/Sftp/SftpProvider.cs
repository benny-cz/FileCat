using FileCat.Core.Compare;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Ftp;

namespace FileCat.Remote.Sftp;

/// <summary>
/// SFTP folders in panels (plan §14.1). A location's path is an absolute remote path, or "~" until the server has told
/// FileCat its home folder, and its session is the connection profile's id. Nothing here assumes atomic replace,
/// change watches, stable IDs, checksums, or server-side copy.
/// </summary>
public sealed partial class SftpProvider : ResourceProvider, IOriginMarkSource, ISelectedSourceReview
{
    public const string Home = "~";
    private const int MaxLinksResolved = 500;

    private readonly Func<RemoteProfile, RemoteProfile> _addTemporary;
    private readonly Func<IReadOnlyList<RemoteProfile>> _savedProfiles;

    /// <param name="savedProfiles">Saved connections, which typed sftp:// addresses reuse when they name the same server.</param>
    /// <param name="addTemporary">Registers a session-only profile for a typed address and returns the one to use.</param>
    public SftpProvider(SftpConnections connections, Func<IReadOnlyList<RemoteProfile>> savedProfiles, Func<RemoteProfile, RemoteProfile> addTemporary)
    {
        Connections = connections;
        _savedProfiles = savedProfiles;
        _addTemporary = addTemporary;
    }

    public SftpConnections Connections { get; }

    public override string Scheme => Schemes.Sftp;

    public static Location At(RemoteProfile profile, string? path = null) =>
        new(Schemes.Sftp, string.IsNullOrEmpty(path) ? Home : path, session: profile.Id);

    private RemoteProfile? Profile(Location location) => location.Session is { } id ? Connections.Profile(id) : null;

    internal bool IsFtpLocation(Location location) => Profile(location) is { IsFtp: true };

    private SftpNameFacts? _nameFacts;

    /// <summary>Name equivalence in server folders (C-02): each folder probed, lookups by exact name, no file IDs.</summary>
    public override IFolderNameFacts? NameFacts => _nameFacts ??= new SftpNameFacts(this);

    /// <summary>The absolute remote path; "~" and "~/…" use the home folder (the channel's, or the one already known).</summary>
    public string Resolve(Location location, ISftpChannel? channel = null)
    {
        string path = location.Path;
        if (path != Home && !path.StartsWith("~/", StringComparison.Ordinal)) return path;
        string? home = channel?.HomeDirectory ?? (location.Session is { } id ? Connections.HomeOf(id) : null);
        if (home is null) return path;
        return path == Home ? home : RemotePath.Combine(home, path[2..]);
    }

    public SftpLease Lease(Location location, CancellationToken ct) =>
        Connections.Lease(location.Session ?? throw new IOException("This SFTP location names no connection."), ct);

    /// <summary>Preflight a reviewed server target with the same listed-component rule as the job executor.</summary>
    public bool IsOrdinaryDestinationDirectory(Location location, CancellationToken ct)
    {
        using var lease = Lease(location, ct);
        try { return RemoteDirectoryReview.IsOrdinary(lease.Channel, Resolve(location, lease.Channel), ct); }
        catch (RemoteDisconnectedException) { lease.Broken = true; throw; }
    }

    public bool MatchesSelectedSources(IReadOnlyList<ItemRef> items, CancellationToken ct)
    {
        foreach (var group in items.GroupBy(item => item.Parent))
        {
            if (group.Key.Scheme != Scheme) return false;
            using var lease = Lease(group.Key, ct);
            string folder = Resolve(group.Key, lease.Channel);
            IReadOnlyList<IRemoteEntry> listed;
            try { listed = lease.Channel.ListAll(folder, ct); }
            catch (RemoteDisconnectedException) { lease.Broken = true; throw; }
            var budget = new RemoteListingBudget(job: true);
            var fresh = new Dictionary<string, IRemoteEntry>(StringComparer.Ordinal);
            foreach (var entry in listed)
            {
                ct.ThrowIfCancellationRequested();
                budget.Add(entry.Name);
                if (!fresh.TryAdd(entry.Name, entry)) return false;
            }
            foreach (var item in group)
            {
                ct.ThrowIfCancellationRequested();
                if ((item.Flags & EntryFlags.Link) != 0 || !fresh.TryGetValue(item.Name, out var entry) ||
                    entry.IsLink || entry.IsDirectory != item.IsContainer ||
                    !entry.IsDirectory && item.Size >= 0 && entry.Size != item.Size ||
                    item.Modified > 0 && entry.ModifiedUtc.Ticks != item.Modified) return false;
            }
        }
        return true;
    }

    public PermissionSnapshot[] InspectFtpPermissions(Location location, IReadOnlyList<PermissionSubject> subjects, CancellationToken ct)
    {
        if (Profile(location) is not { IsFtp: true } profile || subjects.Any(subject =>
            subject.OriginalLocation != location || subject.Authority.Kind != PermissionAuthorityKind.RemoteSession ||
            subject.Authority.Id != profile.Id || subject.Kind is not (PermissionObjectKind.File or PermissionObjectKind.Directory)))
            return Unavailable(PermissionReadStatus.Unsupported, "These items do not belong to a configured FTP connection.");
        string protocol = profile.Protocol;
        try
        {
            using var lease = Lease(location, ct);
            if (lease.Channel is not FtpChannel channel) return Unavailable(PermissionReadStatus.Unsupported, "This connection has no FTP permission observations.");
            try
            {
                var authority = new PermissionAuthority(PermissionAuthorityKind.RemoteSession, profile.Id, lease.Generation);
                var snapshots = channel.InspectPermissions(Resolve(location, channel), subjects, protocol, authority, ct);
                return lease.IsCurrent && Profile(location) == profile && profile.Protocol == protocol ? snapshots
                    : Unavailable(PermissionReadStatus.Stale, "The FTP connection changed during inspection. Refresh the folder and try again.");
            }
            catch (RemoteDisconnectedException) { lease.Broken = true; throw; }
        }
        catch (UnauthorizedAccessException) { return Unavailable(PermissionReadStatus.Denied, "The server denied the permission listing."); }
        catch (IOException error) { return Unavailable(PermissionReadStatus.Failed, error.Message); }

        PermissionSnapshot[] Unavailable(PermissionReadStatus status, string reason) =>
            subjects.Select(subject => FtpChannel.Unavailable(subject, status, reason)).ToArray();
    }

    public override string GetDisplayPath(Location location)
    {
        string path = Resolve(location);
        var profile = Profile(location);
        return (profile?.Protocol ?? RemoteProtocols.Sftp) + "://" + (profile?.Display ?? "(closed connection)") + (path.StartsWith('/') ? path : "/" + path);
    }

    public override string GetDisplayName(Location location)
    {
        string path = Resolve(location);
        if (path == "/" || path == Home) return Profile(location)?.Display ?? "SFTP";
        return RemotePath.Name(path);
    }

    public override Location? GetParent(Location location)
    {
        string path = Resolve(location);
        if (!path.StartsWith('/')) return null;
        return RemotePath.Parent(path) is { } parent ? location.WithPath(parent) : null;
    }

    public override string? GetNameInParent(Location location)
    {
        string path = Resolve(location);
        return path.StartsWith('/') && path != "/" ? RemotePath.Name(path) : null;
    }

    /// <summary>One queue per server: its bandwidth and connection limit are what jobs share.</summary>
    public override string GetDeviceKey(Location location) =>
        Profile(location) is { } p ? $"{p.Protocol}://{p.Host.ToLowerInvariant()}:{p.Port}" : "sftp";

    public override LocationCapabilities GetCapabilities(Location location) =>
        LocationCapabilities.Enumerate | LocationCapabilities.ReadContent | LocationCapabilities.CreateDirectory | LocationCapabilities.Delete |
        LocationCapabilities.Rename | LocationCapabilities.TransferTarget | LocationCapabilities.MoveSource;

    public override string ExplainUnavailable(Location location, LocationCapabilities capability) => capability switch
    {
        LocationCapabilities.Recycle => "Servers have no Recycle Bin; items on a server are deleted permanently after you confirm.",
        LocationCapabilities.Watch => "Servers do not report changes; press Ctrl+R to refresh.",
        LocationCapabilities.CreateFile => "New files are not created on servers directly yet; create the file in a local folder and copy it with F5.",
        LocationCapabilities.ExternalEdit => "Files on servers open in an editor through edit sessions (F4).",
        _ => base.ExplainUnavailable(location, capability),
    };

    /// <summary>
    /// sftp://[user@]host[:port][/path] (the IETF SFTP URI draft): the path is absolute, "/~/…" is inside the home
    /// folder, and no path opens the home folder. A password in the address is ignored, never stored. FTP servers use
    /// ftpes:// (explicit TLS), ftps:// (implicit TLS), or ftp:// (unencrypted, confirmed before connecting), as in
    /// FileZilla and WinSCP.
    /// </summary>
    public override bool TryParse(string text, Location? current, out Location? location)
    {
        location = null;
        var t = text.Trim();
        int colon = t.IndexOf("://", StringComparison.Ordinal);
        if (colon <= 0) return false;
        string protocol = t[..colon].ToLowerInvariant();
        if (protocol is not (RemoteProtocols.Sftp or RemoteProtocols.FtpExplicitTls or RemoteProtocols.FtpImplicitTls or RemoteProtocols.Ftp)) return false;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return false;
        string user = Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        int port = uri.Port > 0 && !uri.IsDefaultPort ? uri.Port : RemoteProtocols.DefaultPort(protocol);
        string host = uri.IdnHost.Trim('[', ']');
        string path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (path is "" or "/" || path == "/~") path = Home;
        else if (path.StartsWith("/~/", StringComparison.Ordinal)) path = path[1..];
        var saved = _savedProfiles().FirstOrDefault(p => p.Protocol == protocol && string.Equals(p.Host, host, StringComparison.OrdinalIgnoreCase) && p.Port == port &&
                                                         (user.Length == 0 || string.Equals(p.User, user, StringComparison.Ordinal)));
        var profile = saved ?? _addTemporary(new RemoteProfile
        {
            Name = (user.Length > 0 ? user + "@" : "") + host,
            Host = host,
            Port = port,
            Protocol = protocol,
            // FTP without a user name signs in anonymously; SFTP uses the local user name, like ssh.
            User = user.Length > 0 ? user : RemoteProtocols.IsFtp(protocol) ? "anonymous" : Environment.UserName,
            Temporary = true,
        });
        location = At(profile, path);
        return true;
    }

    public override Task EnumerateAsync(Location location, IEnumerationSink sink, CancellationToken ct) => Task.Run(() =>
    {
        // Off the UI thread: connecting may need the user (host key, password) through the UI.
        using var lease = Lease(location, ct);
        try
        {
            string path = Resolve(location, lease.Channel);
            // A job or a comparison must see the folder whole, within a larger bound than a folder shown (review
            // finding R-M9).
            var budget = new RemoteListingBudget(job: sink.Whole);
            var list = sink.Whole ? lease.Channel.ListAll(path, ct) : lease.Channel.List(path, ct);
            if (list.Count > budget.EntryLimit) throw budget.Exceeded();
            var batch = new List<EntryData>(list.Count);
            int links = 0;
            foreach (var e in list)
            {
                ct.ThrowIfCancellationRequested();
                budget.Add(e.Name);
                if (RemotePath.ProblemWithName(e.Name) is { } problem)
                {
                    sink.ReportIssue($"{problem} It is not shown.");
                    continue;
                }
                var kind = e.IsDirectory ? EntryKind.Directory : EntryKind.File;
                long size = e.Size;
                var modified = e.ModifiedUtc;
                var flags = e.Name.StartsWith('.') ? EntryFlags.Hidden : EntryFlags.None;
                var precision = EntryTimes.FlagFor(e.ModifiedPrecision);
                if (e.IsLink)
                {
                    // Show what the link points to; the link itself is what delete and rename act on.
                    flags |= EntryFlags.Link;
                    if (links++ < MaxLinksResolved && lease.Channel.Stat(e.FullPath) is { IsLink: false } target)
                    {
                        kind = target.IsDirectory ? EntryKind.Directory : EntryKind.File;
                        size = target.Size;
                        modified = target.ModifiedUtc;
                        precision = EntryFlags.None; // a stat states the time to the second
                    }
                    else flags |= EntryFlags.Unavailable;
                }
                batch.Add(new EntryData(e.Name, kind, kind == EntryKind.Directory ? -1 : size, modified.Ticks) { Flags = flags | precision });
            }
            sink.AddBatch(batch.ToArray());
        }
        catch (Exception ex)
        {
            if (ex is RemoteDisconnectedException) lease.Broken = true;
            try { lease.Dispose(); }
            catch (Exception closeError) { AppLog.Warn("Could not close a remote connection after listing failed", closeError); }
            throw;
        }
    }, ct);

    public override Location? GetChildLocation(Location parent, in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return GetParent(parent);
        if (entry.Kind != EntryKind.Directory) return null;
        string folder = Resolve(parent);
        return parent.WithPath(folder == Home ? "~/" + entry.Name : RemotePath.Combine(folder, entry.Name));
    }

    /// <summary>The absolute path of an item in a listed folder.</summary>
    public string PathOf(ItemRef item, ISftpChannel? channel = null) => RemotePath.Combine(Resolve(item.Parent, channel), item.Name);

    // FTP also marks MLSD entries missing from LIST as links. An explicit file copy can read the named item
    // just as the viewer does. OpenContent checks the current type before opening a file stream.
    public override bool CanCopySelectedFileLink(ItemRef item) => Profile(item.Parent) is { IsFtp: true };

    /// <summary>
    /// Content for viewing and copying: the item keeps one connection leased until the content is disposed. Call it
    /// off the UI thread, because connecting may ask the user.
    /// </summary>
    public override IContentSource? OpenContent(ItemRef item)
    {
        var lease = Lease(item.Parent, CancellationToken.None);
        try
        {
            string path = PathOf(item, lease.Channel);
            string displayName;
            RemoteRead read;
            if (lease.Channel.OpensStated)
            {
                // Resolve metadata before opening the stream: a profile lookup can fail, and no content owner exists yet.
                displayName = GetDisplayPath(item.Parent.WithPath(path));
                // The stat goes with the open (SFTP: one round trip, release issue I42).
                read = lease.Channel.OpenReadStated(path);
            }
            else
            {
                var stat = lease.Channel.Stat(path) ?? throw new FileNotFoundException($"\"{item.Name}\" no longer exists on the server.");
                if (stat.IsDirectory) throw new IOException($"\"{item.Name}\" is a folder.");
                // Resolve metadata before opening the stream: a profile lookup can fail, and no content owner exists yet.
                displayName = GetDisplayPath(item.Parent.WithPath(path));
                read = new RemoteRead(stat, lease.Channel.OpenRead(path, stat.Size), StatIsOpenedRevision: false);
            }
            if (read.Content is not { } content)
                throw read.Stat is { IsDirectory: true } ? new IOException($"\"{item.Name}\" is a folder.")
                    : new FileNotFoundException($"\"{item.Name}\" no longer exists on the server.");
            try
            {
                return new SftpContentSource(lease, content, displayName, path, read.Stat!.Value, read.StatIsOpenedRevision);
            }
            catch
            {
                content.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            if (ex is RemoteDisconnectedException) lease.Broken = true;
            try { lease.Dispose(); }
            catch (Exception closeError) { AppLog.Warn("Could not close a remote connection after opening failed", closeError); }
            throw;
        }
    }

    /// <summary>Downloads are marked as coming from the internet (ZoneId 3), naming the server but never the user.</summary>
    public string? GetOriginMark(Location container) =>
        Profile(container) is { } p ? $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={p.Protocol}://{p.Host}{(p.Port == RemoteProtocols.DefaultPort(p.Protocol) ? "" : ":" + p.Port)}/\r\n" : "[ZoneTransfer]\r\nZoneId=3\r\n";
}

/// <summary>Random-access content of a remote file over one leased connection.</summary>
/// <param name="statIsOpenedRevision">The stat describes the content as opened (<see cref="RemoteRead.StatIsOpenedRevision"/>):
/// until the first read, the revision is that stat's, not another question to the server (release issue I42).</param>
internal sealed class SftpContentSource(SftpLease lease, Stream stream, string displayName, string path, RemoteStat stat,
    bool statIsOpenedRevision = false) : IContentSource
{
    private readonly object _lock = new();
    private SftpLease? _lease = lease;
    private Stream? _stream = stream;
    private bool _disposed;
    private ContentRevision? _openedRevision = statIsOpenedRevision && !stat.IsDirectory ? new ContentRevision(stat.Size, stat.ModifiedUtc.Ticks) : null;

    public string DisplayName => displayName;

    public long Length => stat.Size;

    public bool CanSeek => true;

    public string? LocalPath => null;

    public int Read(long offset, Span<byte> buffer)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            // From the first read on, a revision is asked of the server again: the stat taken with the open no longer
            // speaks for what was read.
            _openedRevision = null;
            if (offset >= stat.Size || buffer.IsEmpty) return 0;
            try
            {
                _stream!.Position = offset;
                int requested = (int)Math.Min(buffer.Length, stat.Size - offset);
                int read = 0;
                while (read < requested)
                {
                    int next = _stream.Read(buffer.Slice(read, requested - read));
                    if (next <= 0)
                        throw new EndOfStreamException("The remote file ended before its reported size.");
                    read += next;
                }
                return read;
            }
            catch (RemoteDisconnectedException)
            {
                _lease!.Broken = true;
                throw;
            }
        }
    }

    public ContentRevision? GetRevision()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Before any read, the stat taken with the open describes this content (I42): a copy's first question.
            if (_openedRevision is { } opened) return opened;
            try
            {
                // FTP uses the same control connection for metadata and a data transfer's final reply. A viewer or
                // resumed copy may ask for the revision part way through the file; release that transfer first.
                if (_stream is Ftp.FtpReadStream ftp) ftp.FinishTransfer();
                return _lease!.Channel.StatContent(path) is { IsDirectory: false } current
                    ? new ContentRevision(current.Size, current.ModifiedUtc.Ticks) : null;
            }
            catch (RemoteDisconnectedException) { _lease!.Broken = true; throw; }
        }
    }

    public void Dispose()
    {
        SftpLease retiredLease;
        Stream retiredStream;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            retiredLease = _lease!;
            retiredStream = _stream!;
            _lease = null;
            _stream = null;
        }
        try
        {
            retiredStream.Dispose();
        }
        catch
        {
            // A failed transfer close leaves the connection unsafe to reuse, but still returns its slot.
            retiredLease.Broken = true;
            try { retiredLease.Dispose(); }
            catch (Exception ex) { AppLog.Warn("Could not close a failed remote content connection", ex); }
            throw;
        }
        retiredLease.Dispose();
    }
}
