using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>
/// An in-memory SFTP server with OpenSSH semantics: listings report links as links (lstat), reads follow links,
/// exclusive creates and plain renames never overwrite, posix-rename replaces, and removing a link removes only the link.
/// </summary>
internal sealed class FakeSftpServer
{
    public sealed class Node
    {
        public required string Name;
        public bool IsDirectory;
        public string? LinkTarget;
        public byte[] Data = [];
        public DateTime Modified = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        public readonly SortedDictionary<string, Node> Children = new(StringComparer.Ordinal);
    }

    public readonly object Lock = new();
    public Node Root { get; } = new() { Name = "", IsDirectory = true };
    public string Home { get; set; } = "/home/user";
    public byte[] HostKey { get; set; } = KeyBlob("ssh-ed25519", 1);
    public string Password { get; set; } = "secret";
    public bool PosixRename { get; set; } = true;
    /// <summary>When set, <c>List</c> refuses a folder with more entries, as the real channels do for a folder shown;
    /// <c>ListAll</c>, for jobs, does not.</summary>
    public int? ShownListingLimit { get; set; }
    /// <summary>How often each folder was listed.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, int> Listings { get; } = new(StringComparer.Ordinal);
    /// <summary>False: a server not known to answer an exact path (SFTP's LSTAT) as it lists it; this one looks through links.</summary>
    public bool LooksUpLinksThemselves { get; set; } = true;
    /// <summary>A server on Windows: in an exact path, a backslash separates folders too. Its listings show plain names.</summary>
    public bool BackslashSeparates { get; set; }
    /// <summary>The paths asked for exactly, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Lookups { get; } = new();
    /// <summary>Folders the user may pass through but not list, such as /home with mode 0711 on a shared server.</summary>
    public HashSet<string> Unlistable { get; } = new(StringComparer.Ordinal);
    public int Connects;
    public int ActiveChannels;
    /// <summary>When set, every channel operation fails as if the connection dropped.</summary>
    public bool Down { get; set; }

    /// <summary>Simulates a server refusing to remove this job's unpublished upload stage.</summary>
    public bool RefuseStageDelete { get; set; }

    /// <summary>Drops the connection once a written file would pass this many bytes (what arrived before stays).</summary>
    public long? DropAfterBytes { get; set; }

    /// <summary>The offsets uploads were continued at.</summary>
    public List<long> WritesAt { get; } = [];

    /// <summary>A faulty server or disk: the next written file keeps the byte at this offset inverted.</summary>
    public long? CorruptAt { get; set; }

    /// <summary>A faulty server or a full disk that says nothing: the next written file keeps only this many bytes.</summary>
    public long? KeepsOnly { get; set; }

    /// <summary>False: a server that does not set times when asked (vsftpd without MFMT, before I43), and says nothing.</summary>
    public bool KeepsTimes { get; set; } = true;

    /// <summary>False: a server not known to rename links themselves (ProFTPD's SFTP renames the target, I46).</summary>
    public bool RenamesLinksThemselves { get; set; } = true;

    /// <summary>False: a server that refuses to continue a file (ProFTPD's FTP without AllowStoreRestart, I47).</summary>
    public bool ContinuesUploads { get; set; } = true;

    /// <summary>What a server that does not continue uploads says (FluentFTP's own sentence ends with a period).</summary>
    public string ContinueRefusal { get; set; } = "the server does not continue uploads (451 Append/Restart not permitted, try again)";

    /// <summary>Called with a file's path as it is opened for reading (outside the server's lock): others' changes meanwhile.</summary>
    public Action<string>? OnRead { get; set; }
    /// <summary>Owned test seam: a server that stops reporting a revision after a file is opened.</summary>
    public HashSet<string> NoStatAfterOpen { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> OpenedForRead { get; } = new(StringComparer.Ordinal);

    /// <summary>Called once, on the first write of an upload (outside the server's lock), then cleared.</summary>
    public Action? DuringUpload { get; set; }
    /// <summary>Called before reading a staged file's server metadata, outside the server's lock.</summary>
    public Action<string>? BeforeStat { get; set; }
    /// <summary>One synchronization point after an uploaded stage takes its public name.</summary>
    public Action? AfterRename { get; set; }

    public FakeSftpServer() => Dir(Home);

    public static byte[] KeyBlob(string type, byte seed)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        var blob = new byte[4 + typeBytes.Length + 4 + 32];
        BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)typeBytes.Length);
        typeBytes.CopyTo(blob, 4);
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4 + typeBytes.Length), 32);
        for (int i = 0; i < 32; i++) blob[8 + typeBytes.Length + i] = (byte)(seed * 31 + i);
        return blob;
    }

    public Node Dir(string path)
    {
        lock (Lock)
        {
            var node = Root;
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!node.Children.TryGetValue(part, out var child))
                    node.Children[part] = child = new Node { Name = part, IsDirectory = true };
                node = child;
            }
            return node;
        }
    }

    public Node File(string path, string content)
    {
        lock (Lock)
        {
            var parent = Dir(RemotePath.Parent(path)!);
            var node = new Node { Name = RemotePath.Name(path), Data = Encoding.UTF8.GetBytes(content) };
            parent.Children[node.Name] = node;
            return node;
        }
    }

    public void Link(string path, string target)
    {
        lock (Lock)
        {
            var parent = Dir(RemotePath.Parent(path)!);
            parent.Children[RemotePath.Name(path)] = new Node { Name = RemotePath.Name(path), LinkTarget = target };
        }
    }

    public string Read(string path) => Encoding.UTF8.GetString(Lookup(path, followFinal: true)!.Data);

    public bool Exists(string path) => Lookup(path, followFinal: false) is not null;

    /// <summary>Resolves a path; intermediate links are always followed, the final one only when asked.</summary>
    public Node? Lookup(string path, bool followFinal, int depth = 0)
    {
        if (depth > 16) return null;
        lock (Lock)
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var node = Root;
            string at = "/";
            for (int i = 0; i < parts.Length; i++)
            {
                if (!node.IsDirectory || !node.Children.TryGetValue(parts[i], out var child)) return null;
                at = RemotePath.Combine(at, parts[i]);
                bool last = i == parts.Length - 1;
                if (child.LinkTarget is { } target && (!last || followFinal))
                {
                    string resolved = target.StartsWith('/') ? target : RemotePath.Combine(RemotePath.Parent(at)!, target);
                    child = Lookup(resolved, followFinal: true, depth + 1);
                    if (child is null) return null;
                }
                node = child;
            }
            return node;
        }
    }

    public (Node Parent, string Name) ParentOf(string path)
    {
        var parent = Lookup(RemotePath.Parent(path) ?? "/", followFinal: true) ?? throw new FileNotFoundException("No such folder: " + path);
        if (!parent.IsDirectory) throw new IOException("Not a folder.");
        return (parent, RemotePath.Name(path));
    }
}

internal sealed class FakeConnector(FakeSftpServer server) : ISftpConnector
{
    public ISftpChannel Connect(RemoteProfile profile, ConnectContext context, CancellationToken ct)
    {
        // A refusal with a sentence of FileCat's own, as SshNetConnector makes it.
        if (server.Down) throw Fault.New<IOException>(LocalizedText.Rendered("Could not reach the server."));
        if (!context.ApproveHostKey(server.HostKey)) throw new IOException("Key exchange negotiation failed.");
        if (profile.Auth == RemoteAuth.Password && context.GetSecret(false) != server.Password)
            throw new RemoteAuthenticationException("Permission denied.");
        if (profile.Auth == RemoteAuth.KeyboardInteractive)
        {
            var answers = context.AnswerPrompts("", [("Password: ", false)]);
            if (answers is not [var answer] || answer != server.Password) throw new RemoteAuthenticationException("Permission denied.");
        }
        Interlocked.Increment(ref server.Connects);
        Interlocked.Increment(ref server.ActiveChannels);
        return new FakeChannel(server, profile.IsFtp);
    }
}

internal sealed class FakeChannel(FakeSftpServer server, bool ftp = false) : ISftpChannel
{
    public FakeSftpServer Server => server;

    private bool _closed;

    public bool IsConnected => !_closed && !server.Down;

    public bool RenamesLinksThemselves => server.RenamesLinksThemselves;

    public string HomeDirectory => server.Home;

    private void Check()
    {
        if (!IsConnected) throw new RemoteDisconnectedException("The connection to the server was lost.");
    }

    public IReadOnlyList<IRemoteEntry> List(string path, CancellationToken ct)
    {
        var all = ListAll(path, ct);
        if (all.Count > server.ShownListingLimit) throw new IOException("This folder exceeds the fake server's listing limit for a folder shown.");
        return all;
    }

    public IReadOnlyList<IRemoteEntry> ListAll(string path, CancellationToken ct)
    {
        Check();
        server.Listings.AddOrUpdate(path, 1, (_, n) => n + 1);
        lock (server.Lock)
        {
            var dir = server.Lookup(path, followFinal: true) ?? throw new FileNotFoundException("No such folder: " + path);
            if (!dir.IsDirectory) throw new IOException("Not a folder: " + path);
            if (server.Unlistable.Contains(path)) throw new UnauthorizedAccessException("The server denied permission: " + path);
            return dir.Children.Values.Select(n => (IRemoteEntry)new Entry(this, server, n, RemotePath.Combine(path, n.Name))).ToList();
        }
    }

    public RemoteStat? Stat(string path)
    {
        Check();
        server.BeforeStat?.Invoke(path);
        lock (server.Lock)
        {
            if (server.NoStatAfterOpen.Contains(path) && server.OpenedForRead.Contains(path)) return null;
            var node = server.Lookup(path, followFinal: true) ?? server.Lookup(path, followFinal: false);
            if (node is null) return null;
            return new RemoteStat(node.IsDirectory, node.LinkTarget is not null, node.Data.Length, node.Modified);
        }
    }

    /// <summary>
    /// SFTP's LSTAT: links in the folders above are followed, the item itself is not. A server answers for "." and ".." too,
    /// though it lists neither. FTP has no such request.
    /// </summary>
    public bool LooksUpLinksThemselves => !ftp && server.LooksUpLinksThemselves;

    public RemoteStat? LookupExact(string path, CancellationToken ct)
    {
        if (ftp) return Stat(path);
        Check();
        ct.ThrowIfCancellationRequested();
        server.Lookups.Enqueue(path);
        lock (server.Lock)
        {
            string asked = WithoutDots(server.BackslashSeparates ? path.Replace('\\', '/') : path);
            return server.Lookup(asked, followFinal: !server.LooksUpLinksThemselves) is { } node
                ? new RemoteStat(node.IsDirectory, node.LinkTarget is not null, node.Data.Length, node.Modified) : null;
        }
    }

    private static string WithoutDots(string path)
    {
        var parts = new List<string>();
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..") parts.RemoveRange(Math.Max(0, parts.Count - 1), Math.Min(1, parts.Count));
            else if (part != ".") parts.Add(part);
        }
        return "/" + string.Join('/', parts);
    }

    public Stream OpenRead(string path)
    {
        Check();
        server.OnRead?.Invoke(path);
        lock (server.Lock)
        {
            var node = server.Lookup(path, followFinal: true) ?? throw new FileNotFoundException("No such file: " + path);
            if (node.IsDirectory) throw new IOException("It is a folder.");
            server.OpenedForRead.Add(path);
            return new MemoryStream(node.Data.ToArray(), writable: false);
        }
    }

    public Stream CreateNew(string path)
    {
        Check();
        lock (server.Lock)
        {
            var (parent, name) = server.ParentOf(path);
            if (parent.Children.ContainsKey(name)) throw new IOException("The file exists: " + path);
            var node = new FakeSftpServer.Node { Name = name };
            parent.Children[name] = node;
            return new CommitStream(this, node);
        }
    }

    public Stream OpenWriteAt(string path, long offset)
    {
        Check();
        lock (server.Lock)
        {
            var node = server.Lookup(path, followFinal: false) ?? throw new FileNotFoundException("No such file: " + path);
            if (!server.ContinuesUploads) throw Fault.New<NotSupportedException>(LocalizedText.Rendered(server.ContinueRefusal));
            server.WritesAt.Add(offset);
            var stream = new CommitStream(this, node);
            stream.Write(node.Data.AsSpan(0, (int)Math.Min(offset, node.Data.Length)));
            return stream;
        }
    }

    public void CreateDirectory(string path)
    {
        Check();
        lock (server.Lock)
        {
            var (parent, name) = server.ParentOf(path);
            if (parent.Children.ContainsKey(name)) throw new IOException("It exists: " + path);
            parent.Children[name] = new FakeSftpServer.Node { Name = name, IsDirectory = true };
        }
    }

    public void Rename(string source, string target)
    {
        Check();
        lock (server.Lock)
        {
            var (from, fromName) = server.ParentOf(source);
            var (to, toName) = server.ParentOf(target);
            if (!from.Children.TryGetValue(fromName, out var node)) throw new FileNotFoundException("No such item: " + source);
            if (to.Children.ContainsKey(toName)) throw new IOException("The target exists: " + target);
            from.Children.Remove(fromName);
            node.Name = toName;
            to.Children[toName] = node;
        }
        if (server.AfterRename is { } after)
        {
            server.AfterRename = null;
            after();
        }
    }

    public bool TryReplace(string source, string target)
    {
        Check();
        if (!server.PosixRename) return false;
        lock (server.Lock)
        {
            var (from, fromName) = server.ParentOf(source);
            var (to, toName) = server.ParentOf(target);
            if (!from.Children.TryGetValue(fromName, out var node)) throw new FileNotFoundException("No such item: " + source);
            if (to.Children.TryGetValue(toName, out var existing) && existing.IsDirectory) throw new IOException("The target is a folder.");
            from.Children.Remove(fromName);
            node.Name = toName;
            to.Children[toName] = node;
            return true;
        }
    }

    public void SetModified(string path, DateTime utc)
    {
        Check();
        lock (server.Lock)
        {
            var node = server.Lookup(path, followFinal: true) ?? throw new FileNotFoundException(path);
            if (server.KeepsTimes) node.Modified = utc;
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        Interlocked.Decrement(ref server.ActiveChannels);
    }

    private sealed class Entry(FakeChannel channel, FakeSftpServer server, FakeSftpServer.Node node, string fullPath) : IRemoteEntry
    {
        public string Name => node.Name;
        public string FullPath => fullPath;
        public bool IsDirectory => node.IsDirectory;
        public bool IsLink => node.LinkTarget is not null;
        public long Size => node.Data.Length;
        public DateTime ModifiedUtc => node.Modified;

        public void Delete()
        {
            channel.Check();
            if (server.RefuseStageDelete && node.Name.StartsWith(".fc-", StringComparison.Ordinal))
                throw new IOException("Owned test server refused stage cleanup.");
            lock (server.Lock)
            {
                var (parent, name) = server.ParentOf(fullPath);
                if (!parent.Children.TryGetValue(name, out var current) || !ReferenceEquals(current, node)) throw new FileNotFoundException("It changed: " + fullPath);
                if (node.IsDirectory && node.Children.Count > 0) throw new IOException("The folder is not empty.");
                parent.Children.Remove(name);
            }
        }

        public void MoveTo(string newPath)
        {
            channel.Check();
            lock (server.Lock)
            {
                var (parent, name) = server.ParentOf(fullPath);
                var (to, toName) = server.ParentOf(newPath);
                if (!parent.Children.TryGetValue(name, out var current) || !ReferenceEquals(current, node)) throw new FileNotFoundException("It changed: " + fullPath);
                if (to.Children.ContainsKey(toName)) throw new IOException("The target exists: " + newPath);
                parent.Children.Remove(name);
                node.Name = toName;
                to.Children[toName] = node;
            }
        }
    }

    /// <summary>Writes land in the node as they happen, like a server file being written.</summary>
    private sealed class CommitStream(FakeChannel channel, FakeSftpServer.Node node) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            channel.Check();
            if (channel.Server.DuringUpload is { } meanwhile)
            {
                channel.Server.DuringUpload = null;
                meanwhile();
            }
            // A scripted drop: the server keeps what arrived before the connection went.
            if (channel.Server.DropAfterBytes is { } limit && Length + count > limit)
            {
                int kept = (int)Math.Max(0, limit - Length);
                base.Write(buffer, offset, kept);
                node.Data = ToArray();
                channel.Server.DropAfterBytes = null;
                channel.Server.Down = true;
                throw new RemoteDisconnectedException("The connection to the server was lost.");
            }
            base.Write(buffer, offset, count);
            Stored();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            channel.Check();
            base.Write(buffer);
            Stored();
        }

        private void Stored()
        {
            if (channel.Server.CorruptAt is { } at && at < Length)
            {
                GetBuffer()[at] ^= 0xFF;
                channel.Server.CorruptAt = null;
            }
            node.Data = channel.Server.KeepsOnly is { } kept && kept < Length ? ToArray()[..(int)kept] : ToArray();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) channel.Server.KeepsOnly = null;
            base.Dispose(disposing);
        }
    }
}

/// <summary>Scripted answers for connection prompts.</summary>
internal sealed class ScriptedInteraction : IRemoteInteraction
{
    public HostKeyDecision HostKeyAnswer { get; set; } = HostKeyDecision.AcceptAndRemember;
    public Action<HostKeyCheck>? BeforeHostKeyAnswer { get; set; }
    public Queue<string?> Secrets { get; } = new();
    public bool SaveSecret { get; set; }
    public List<HostKeyCheck> HostKeyQuestions { get; } = [];
    public List<SecretRequest> SecretQuestions { get; } = [];
    public List<string> Informed { get; } = [];

    public void Inform(RemoteProfile profile, LocalizedText message) => Informed.Add(message);

    public HostKeyDecision DecideHostKey(RemoteProfile profile, HostKeyCheck check)
    {
        HostKeyQuestions.Add(check);
        BeforeHostKeyAnswer?.Invoke(check);
        return HostKeyAnswer;
    }

    public SecretAnswer? AskSecret(RemoteProfile profile, SecretRequest request)
    {
        SecretQuestions.Add(request);
        return Secrets.Count > 0 && Secrets.Dequeue() is { } s ? new SecretAnswer(s, SaveSecret) : null;
    }

    public IReadOnlyList<string>? AnswerPrompts(RemoteProfile profile, string instruction, IReadOnlyList<(string Prompt, bool Echo)> prompts) =>
        Secrets.Count > 0 && Secrets.Dequeue() is { } s ? [s] : null;
}
