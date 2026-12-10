using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using FileCat.Core.State;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace FileCat.Remote.Sftp;

/// <summary>
/// SFTP over SSH.NET (MIT). Remote items are changed only through entries of a fresh listing: SSH.NET's path-based
/// delete and rename resolve the whole path with realpath first, which follows a link in the last part and would act
/// on the link's target (see ADR-17).
/// </summary>
/// <param name="agentAddress">The SSH agent to use for agent sign-in; null for this user's own (SSH_AUTH_SOCK, or on
/// Windows the OpenSSH agent service's pipe).</param>
public sealed class SshNetConnector(string? agentAddress = null, TimeSpan? connectTimeout = null) : ISftpConnector
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private readonly TimeSpan _connectTimeout = connectTimeout ?? ConnectTimeout;

    private sealed class ReviewedKey
    {
        public byte[]? Approved { get; set; }
        public bool OutlastedConnectTimeout { get; set; }
    }

    private sealed class ReviewTimedOutException(string message, Exception inner) : IOException(message, inner);

    public ISftpChannel Connect(RemoteProfile profile, ConnectContext context, CancellationToken ct)
    {
        var reviewed = new ReviewedKey();
        try { return ConnectOnce(profile, context, reviewed, ct); }
        catch (ReviewTimedOutException) when (!ct.IsCancellationRequested)
        {
            // SSH.NET's connection clock also runs while FileCat waits for a person's host-key decision.
            // Give the approved *exact* key one fresh bounded handshake; never extend a silent server or
            // repeat the review for a different key, and never retry after cancellation.
            return ConnectOnce(profile, context, reviewed, ct);
        }
    }

    private ISftpChannel ConnectOnce(RemoteProfile profile, ConnectContext context, ReviewedKey reviewed, CancellationToken ct)
    {
        var methods = new List<AuthenticationMethod>();
        PrivateKeyFile? key = null;
        SshAgentClient? agent = null;
        SftpClient? client = null;
        try
        {
            switch (profile.Auth)
            {
                case RemoteAuth.Key:
                    key = LoadKey(profile, context);
                    methods.Add(new PrivateKeyAuthenticationMethod(profile.User, key));
                    break;
                case RemoteAuth.Agent:
                    // Only needed while signing in: the agent signs the server's challenge, and the key never leaves it.
                    agent = SshAgentClient.Connect(agentAddress ?? SshAgentClient.DefaultAddress()
                        ?? throw new IOException("No SSH agent is known here: SSH_AUTH_SOCK is not set. Start ssh-agent and add your key with ssh-add."));
                    var identities = agent.Identities();
                    if (identities.Count == 0)
                        throw new IOException("The SSH agent holds no keys. Add your key to it (ssh-add, or unlock your password manager), then connect again.");
                    methods.Add(new PrivateKeyAuthenticationMethod(profile.User, new AgentKeySource(agent.Algorithms(identities))));
                    break;
                case RemoteAuth.KeyboardInteractive:
                    methods.Add(Interactive(profile, context));
                    break;
                default:
                    methods.Add(new PasswordAuthenticationMethod(profile.User, context.GetSecret(false) ?? throw new ConnectCanceledException()));
                    // Servers that take passwords only through keyboard-interactive (PAM) get the same password.
                    methods.Add(Interactive(profile, context));
                    break;
            }
            var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, methods.ToArray()) { Timeout = _connectTimeout };
            client = new SftpClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30), OperationTimeout = TimeSpan.FromMinutes(2) };
            client.HostKeyReceived += (_, e) =>
            {
                if (reviewed.Approved is { } approved && e.HostKey.AsSpan().SequenceEqual(approved))
                {
                    e.CanTrust = true;
                    return;
                }
                var watch = Stopwatch.StartNew();
                e.CanTrust = context.ApproveHostKey(e.HostKey);
                if (e.CanTrust)
                {
                    reviewed.Approved = e.HostKey.ToArray();
                    reviewed.OutlastedConnectTimeout |= watch.Elapsed >= _connectTimeout;
                }
            };
            client.ConnectAsync(ct).GetAwaiter().GetResult();
            var approvedKey = reviewed.Approved ?? throw new SshConnectionException("The server host key was not approved.");
            var channel = new SshNetChannel(client, key, Convert.ToHexString(SHA256.HashData(approvedKey)))
                { SocketBuffer = WidenSocketBuffers(client) };
            client = null;
            key = null;
            return channel;
        }
        catch (Exception ex) when (Unwrap(ex) is ConnectCanceledException or PromptDeferredException)
        {
            // A question was declined or deferred: that, not SSH.NET's wrapping, is what the user should see.
            throw Unwrap(ex);
        }
        catch (SshAuthenticationException ex)
        {
            throw new RemoteAuthenticationException(profile.Auth == RemoteAuth.Agent
                ? $"{profile.Display} accepted none of the SSH agent's keys for {profile.User}: {ex.Message}"
                : $"{profile.Display} did not accept the credentials: {ex.Message}", ex);
        }
        catch (SshConnectionException ex)
        {
            throw new IOException($"Could not connect to {profile.Display}: {RemoteErrorText.Reason(ex)}", ex);
        }
        catch (SshOperationTimeoutException ex) when (reviewed.OutlastedConnectTimeout && reviewed.Approved is not null)
        {
            throw new ReviewTimedOutException($"{profile.Display} did not answer within {_connectTimeout.TotalSeconds:0} seconds after its server key was reviewed.", ex);
        }
        catch (SshOperationTimeoutException ex)
        {
            throw new IOException($"{profile.Display} did not answer within {_connectTimeout.TotalSeconds:0} seconds.", ex);
        }
        catch (SocketException ex)
        {
            throw new IOException($"Could not reach {profile.Display}: {ex.Message}", ex);
        }
        catch (SshException ex)
        {
            throw new IOException($"Could not connect to {profile.Display}: {RemoteErrorText.Reason(ex)}", ex);
        }
        finally
        {
            client?.Dispose();
            key?.Dispose();
            agent?.Dispose();
        }
    }

    /// <summary>
    /// The socket buffers a connection gets. SSH.NET fixes them once connected (2 × 68,536 bytes after ConnectAsync, 10 ×
    /// after Connect), which turns off the system's window tuning and holds a transfer to one buffer per round trip:
    /// 1.2 MB/s down and 1.7 up at 100 ms (release issue I41). At 4 MiB the same link carried 12.5 down and 8.4 up; at
    /// 16 MiB, beyond what Windows' window scaling advertises, reads stayed slow. On Linux the system caps the size
    /// (net.core.rmem_max).
    /// </summary>
    internal const int SocketBufferBytes = 4 << 20;

    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>SSH.NET has no setting for its socket; these are where 2026.0 keeps it (a test fails if they move).</summary>
    internal static readonly PropertyInfo? SessionProperty = typeof(BaseClient).GetProperty("Session", Hidden);

    internal static readonly FieldInfo? SocketField = typeof(Session).GetField("_socket", Hidden);

    /// <summary>
    /// Raises a connected client's socket buffers to <see cref="SocketBufferBytes"/>; returns the receive buffer the
    /// system then reports, or -1 where the socket cannot be reached (the connection works as SSH.NET made it).
    /// </summary>
    internal static int WidenSocketBuffers(SftpClient client)
    {
        try
        {
            if (SessionProperty?.GetValue(client) is not Session session || SocketField?.GetValue(session) is not Socket socket) return -1;
            socket.ReceiveBufferSize = SocketBufferBytes;
            socket.SendBufferSize = SocketBufferBytes;
            return socket.ReceiveBufferSize;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or TargetInvocationException or ArgumentException)
        {
            return -1;
        }
    }

    private static Exception Unwrap(Exception ex)
    {
        while (ex is not (ConnectCanceledException or PromptDeferredException) && ex.InnerException is { } inner) ex = inner;
        return ex;
    }

    private static PrivateKeyFile LoadKey(RemoteProfile profile, ConnectContext context)
    {
        if (string.IsNullOrWhiteSpace(profile.KeyFile)) throw new IOException("No private key file is set for this connection.");
        if (!File.Exists(profile.KeyFile)) throw new IOException($"The private key file \"{profile.KeyFile}\" does not exist.");
        try
        {
            return new PrivateKeyFile(profile.KeyFile);
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            string passphrase = context.GetSecret(true) ?? throw new ConnectCanceledException();
            try
            {
                return new PrivateKeyFile(profile.KeyFile, passphrase);
            }
            catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or FormatException)
            {
                throw new RemoteAuthenticationException("The key passphrase is not correct.", ex);
            }
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new IOException($"The private key file could not be read: {ex.Message}", ex);
        }
    }

    private static KeyboardInteractiveAuthenticationMethod Interactive(RemoteProfile profile, ConnectContext context)
    {
        var method = new KeyboardInteractiveAuthenticationMethod(profile.User);
        method.AuthenticationPrompt += (_, e) =>
        {
            var answers = context.AnswerPrompts(e.Instruction ?? "", e.Prompts.Select(p => (p.Request, p.IsEchoed)).ToList());
            if (answers is null) throw new ConnectCanceledException();
            for (int i = 0; i < e.Prompts.Count && i < answers.Count; i++) e.Prompts[i].Response = answers[i];
        };
        return method;
    }
}

internal sealed partial class SshNetChannel(SftpClient client, IDisposable? key, string hostKeyDigest) : ISftpChannel
{
    /// <summary>The connection's socket receive buffer as the system reports it after widening (-1: not reached).</summary>
    internal int SocketBuffer { get; init; } = -1;

    /// <summary>Reports every SFTP request this connection sends, by its protocol name ("Open", "Write"…), for tests.</summary>
    internal void ObserveRequests(Action<string>? observer) =>
        client.ObserveRequests(observer is null ? null : type => observer(type.ToString()));

    public bool IsConnected => client.IsConnected;

    public string HomeDirectory { get; } = client.WorkingDirectory;

    public IReadOnlyList<IRemoteEntry> List(string path, CancellationToken ct) => Wrap(() => ListBoundedAsync(path, ct, job: false).GetAwaiter().GetResult());

    public IReadOnlyList<IRemoteEntry> ListAll(string path, CancellationToken ct) => Wrap(() => ListBoundedAsync(path, ct, job: true).GetAwaiter().GetResult());

    private async Task<IReadOnlyList<IRemoteEntry>> ListBoundedAsync(string path, CancellationToken ct, bool job)
    {
        var entries = new List<IRemoteEntry>();
        var budget = new RemoteListingBudget(job);
        // SSH.NET closes a listing's directory handle with the token the listing was given: stopped, it never sent the
        // close, and the server kept the handle for the life of the connection (a Low of the review of d1757bca). So the
        // listing itself runs without a token, and a stop stops waiting for it; its handle is closed once the server has
        // answered the request under way.
        var listing = client.ListDirectoryAsync(path, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
        Task<bool> next = Task.FromResult(false);
        try
        {
            while (await (next = listing.MoveNextAsync().AsTask()).WaitAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var file = listing.Current;
                if (file.Name is "." or "..") continue;
                budget.Add(file.Name);
                entries.Add(new Entry(file, RemotePath.Combine(path, file.Name)));
            }
        }
        finally
        {
            _ = next.ContinueWith(answered =>
                {
                    _ = answered.Exception;
                    return listing.DisposeAsync().AsTask();
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap()
                .ContinueWith(closed => _ = closed.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return entries;
    }

    public RemoteStat? Stat(string path) => Wrap<RemoteStat?>(() =>
    {
        try
        {
            return Followed(client.GetAttributes(path));
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    });

    public RemoteStat? LookupExact(string path, CancellationToken ct) => Wrap(() =>
        client.LStatExactAsync(path, ct).GetAwaiter().GetResult() is { } a ? new RemoteStat(a.IsDirectory, a.IsSymbolicLink, a.Size, a.LastWriteTimeUtc) : (RemoteStat?)null);

    private static RemoteStat Followed(SftpFileAttributes a) => new(a.IsDirectory, a.IsSymbolicLink, a.Size, a.LastWriteTimeUtc)
        { SecurityAttributes = ProjectSecurity(a.WireAttributes, RemoteSecurityObservation.FollowedStat) };

    /// <summary>
    /// The server's own stat of the exact path (it follows links itself): one request, where <see cref="Stat"/> costs two
    /// (SSH.NET has the server resolve the path first). A dangling link is no content.
    /// </summary>
    public RemoteStat? StatContent(string path) => Wrap(() => client.StatExact(path) is { } a ? Followed(a) : (RemoteStat?)null);

    public Stream OpenRead(string path) => Wrap<Stream>(() => new ChannelStream(client.Open(path, FileMode.Open, FileAccess.Read)));

    /// <summary>A file just stat'ed: opened without asking its length again (SSH.NET's open sends an fstat after it).</summary>
    public Stream OpenRead(string path, long length) => Wrap<Stream>(() => new ChannelStream(client.OpenReadExact(path, length)));

    public bool OpensStated => true;

    /// <summary>
    /// The open and the stat of the exact path go together and are answered in one round trip; the stat, handled right
    /// after the open, describes the file as opened. The read's close is not waited for: whatever this connection sends
    /// next is handled after it.
    /// </summary>
    public RemoteRead OpenReadStated(string path) => Wrap(() =>
    {
        var read = client.OpenReadStatedExact(path);
        return new RemoteRead(read.Attributes is { } a ? Followed(a) : null, read.Content is { } content ? new ChannelStream(content) : null,
            StatIsOpenedRevision: true);
    });

    public Stream CreateNew(string path) => Wrap<Stream>(() => new ChannelStream(client.Open(path, FileMode.CreateNew, FileAccess.Write)));

    public bool AppendsOneRequestAtATime => true;

    /// <summary>
    /// OpenSSH renames a link itself; ProFTPD's mod_sftp renames its target (I46, the lab: its own banner is
    /// "SSH-2.0-mod_sftp"), and other servers are not known. SSH.NET offers no way to read a link before renaming it.
    /// </summary>
    public bool RenamesLinksThemselves { get; } = client.ConnectionInfo.ServerVersion?.StartsWith("SSH-2.0-OpenSSH", StringComparison.Ordinal) == true;

    /// <summary>SSH.NET's upload keeps many write requests in flight (5.7 MB/s where stream writes made 0.29 at 100 ms).</summary>
    public void UploadNew(Stream input, string path) => Wrap(() =>
    {
        // canOverride false: opened with create-exclusive, as CreateNew is.
        client.UploadFile(input, path, canOverride: false);
        return true;
    });

    /// <summary>
    /// The same writes in flight on a file opened at the exact path (create-exclusive, as before), and behind the last
    /// write, on its handle, the time, a stat and the close: the open's round trip, then one for everything else (release
    /// issue I42), where SSH.NET's upload, setting the time and the stat took ten. A time the server refused
    /// through the handle, or did not keep, is asked again through the path as before (SETSTAT with the access time the
    /// file has), which a server may take where it refuses fsetstat; a refusal there is no error either (I43).
    /// </summary>
    public RemoteStat? UploadNewStated(Stream input, string path, Func<DateTime?> modified) => Wrap(() =>
    {
        var sent = client.UploadNewExact(input, path, modified);
        var attributes = sent.Attributes;
        if (attributes is not null && sent.Modified is { } wanted &&
            (sent.TimeRefused is not null || attributes.LastWriteTimeUtc > DateTime.MinValue && Math.Abs((attributes.LastWriteTimeUtc - wanted).TotalSeconds) >= 2))
        {
            var accessed = attributes.LastAccessTimeUtc > DateTime.MinValue ? attributes.LastAccessTimeUtc : DateTime.UtcNow;
            (attributes, _) = client.SetModifiedExact(path, accessed, wanted);
        }
        return attributes is null ? (RemoteStat?)null : Followed(attributes);
    });

    public Stream OpenWriteAt(string path, long offset) => Wrap<Stream>(() =>
    {
        var stream = client.Open(path, FileMode.Open, FileAccess.Write); // never truncates
        stream.Seek(offset, SeekOrigin.Begin);
        return new ChannelStream(stream);
    });

    /// <summary>
    /// The folder at exactly this path: SSH.NET's CreateDirectory had the server resolve it first, a round trip that also
    /// followed a link put in the name meanwhile, so the folder went to the link's target. Now the server refuses the name.
    /// </summary>
    public void CreateDirectory(string path) => Wrap(() => client.CreateDirectoryExact(path));

    /// <summary>
    /// Renames exactly <paramref name="source"/> to exactly <paramref name="target"/> (SSH_FXP_RENAME, which never replaces).
    /// SSH.NET's RenameFile had the server resolve both paths first: two round trips, each following a link in the last
    /// part, so a link put in either name meanwhile was renamed through to its target (release issue I42).
    /// </summary>
    public void Rename(string source, string target) => Wrap(() => client.RenameExact(source, target));

    public bool TryReplace(string source, string target) => Wrap(() =>
    {
        try
        {
            client.RenameFile(source, target, isPosix: true);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    });

    public void SetModified(string path, DateTime utc)
    {
        // Some servers refuse to set times (no SETSTAT); the content already arrived, and the job's stat tells.
        try { Wrap(() => client.SetLastWriteTimeUtc(path, utc)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not RemoteDisconnectedException && client.IsConnected) { }
    }

    public void Dispose()
    {
        try { client.Dispose(); }
        catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException) { }
        key?.Dispose();
    }

    internal static void Wrap(Action action) => Wrap(() =>
    {
        action();
        return 0;
    });

    /// <summary>SSH.NET errors as the exceptions jobs already understand.</summary>
    internal static T Wrap<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (SftpPathNotFoundException ex)
        {
            throw new FileNotFoundException("The item does not exist on the server: " + ex.Message, ex);
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new UnauthorizedAccessException("The server denied permission: " + ex.Message, ex);
        }
        catch (SshConnectionException ex)
        {
            throw new RemoteDisconnectedException("The connection to the server was lost: " + RemoteErrorText.Reason(ex), ex);
        }
        catch (SshOperationTimeoutException ex)
        {
            throw new RemoteDisconnectedException("The server stopped answering.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            throw new RemoteDisconnectedException("The connection was closed.", ex);
        }
        catch (SocketException ex)
        {
            throw new RemoteDisconnectedException("The connection to the server was lost: " + RemoteErrorText.Reason(ex), ex);
        }
        catch (SshException ex)
        {
            throw new IOException(RemoteErrorText.Reason(ex), ex);
        }
    }

    private sealed class Entry(ISftpFile file, string fullPath) : IRemoteEntry
    {
        public string Name => file.Name;
        public string FullPath => fullPath;
        public bool IsDirectory => file.IsDirectory;
        public bool IsLink => file.IsSymbolicLink;
        public long Size => file.Length;
        public DateTime ModifiedUtc => file.LastWriteTimeUtc;
        public RemoteSecurityAttributes? SecurityAttributes =>
            ProjectSecurity(file.Attributes.WireAttributes, RemoteSecurityObservation.DirectoryEntry);

        // SftpFile acts on its own listed path (remove, rmdir, rename) without realpath.
        public void Delete() => Wrap(file.Delete);

        public void MoveTo(string newPath) => Wrap(() => file.MoveTo(newPath));
    }

    /// <summary>An SFTP file stream whose errors surface like local I/O errors.</summary>
    private sealed class ChannelStream(SftpFileStream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => Wrap(() => inner.Length);

        public override long Position
        {
            get => Wrap(() => inner.Position);
            set => Wrap(() => inner.Position = value);
        }

        public override void Flush() => Wrap(inner.Flush);
        public override int Read(byte[] buffer, int offset, int count) => Wrap(() => inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer)
        {
            int length = buffer.Length;
            var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
            try
            {
                int n = Wrap(() => inner.Read(rented, 0, length));
                rented.AsSpan(0, n).CopyTo(buffer);
                return n;
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => Wrap(() => inner.Seek(offset, origin));
        public override void SetLength(long value) => Wrap(() => inner.SetLength(value));
        public override void Write(byte[] buffer, int offset, int count) => Wrap(() => inner.Write(buffer, offset, count));

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { inner.Dispose(); }
                catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException) { }
            }
            base.Dispose(disposing);
        }
    }
}
