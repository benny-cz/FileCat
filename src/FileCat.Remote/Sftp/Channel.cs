using System.Text;

namespace FileCat.Remote.Sftp;

/// <summary>
/// An item exactly as its folder's listing reports it (lstat): a link is the link itself, not its target. Deleting or
/// renaming through an entry never follows a link, which is why FileCat changes remote items only through entries
/// from a fresh listing of their folder.
/// </summary>
public interface IRemoteEntry
{
    string Name { get; }
    string FullPath { get; }
    bool IsDirectory { get; }
    bool IsLink { get; }
    long Size { get; }
    DateTime ModifiedUtc { get; }
    RemoteSecurityAttributes? SecurityAttributes => null;

    /// <summary>
    /// How precisely the listing states <see cref="ModifiedUtc"/>: zero when exact; a minute or a day for an FTP server's
    /// LIST ("Oct 01 05:09", "Mar 04  2021"), where the time is the start of that minute or day (release issue I45).
    /// </summary>
    TimeSpan ModifiedPrecision => TimeSpan.Zero;

    /// <summary>Removes exactly this entry: a file, a link (never its target), or an empty folder.</summary>
    void Delete();

    /// <summary>Renames exactly this entry to <paramref name="newPath"/>; fails when that name exists.</summary>
    void MoveTo(string newPath);
}

/// <summary>Attributes of an item with links followed (what reading its content would see).</summary>
public readonly record struct RemoteStat(bool IsDirectory, bool IsLink, long Size, DateTime ModifiedUtc)
{
    public RemoteSecurityAttributes? SecurityAttributes { get; init; }

    // The common transfer tuple retains its existing equality. Security callers compare wire observations explicitly.
    public bool Equals(RemoteStat other) =>
        IsDirectory == other.IsDirectory && IsLink == other.IsLink && Size == other.Size && ModifiedUtc == other.ModifiedUtc;

    public override int GetHashCode() => HashCode.Combine(IsDirectory, IsLink, Size, ModifiedUtc);

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("IsDirectory = ").Append(IsDirectory).Append(", IsLink = ").Append(IsLink)
            .Append(", Size = ").Append(Size).Append(", ModifiedUtc = ").Append(ModifiedUtc);
        return true;
    }
}

public enum RemoteSecurityObservation { DirectoryEntry, FollowedStat, ExactLStat }

/// <summary>Nullable fields represent omitted attributes. SFTP v3 sends user and group together.</summary>
public readonly record struct RemoteSecurityAttributes(RemoteSecurityObservation Observation, uint Flags, ulong? Size,
    uint? UserId, uint? GroupId, uint? Permissions, DateTime? ModifiedUtc);

/// <summary>
/// What FileCat asks of one SFTP connection: SSH.NET in the product, an in-memory server in tests. Paths are absolute
/// POSIX paths. Every failure surfaces as <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>, or
/// <see cref="FileNotFoundException"/>, so jobs treat remote errors like local ones.
/// </summary>
public interface ISftpChannel : IDisposable
{
    bool IsConnected { get; }

    /// <summary>The folder the server starts in (usually the user's home folder).</summary>
    string HomeDirectory { get; }

    /// <summary>Entries of a folder, without "." and "..", within the limit for a folder shown.</summary>
    IReadOnlyList<IRemoteEntry> List(string path, CancellationToken ct);

    /// <summary>
    /// The same for a folder a job works in, which must see every entry: within a far larger limit than a folder shown
    /// (review finding R-M9).
    /// </summary>
    IReadOnlyList<IRemoteEntry> ListAll(string path, CancellationToken ct) => List(path, ct);

    /// <summary>Attributes with links followed; null when nothing is there (a dangling link reports itself).</summary>
    RemoteStat? Stat(string path);

    /// <summary>
    /// What answers to exactly <paramref name="path"/>, with a link reported as itself and the name sent as it is (SFTP
    /// LSTAT, no REALPATH first): the lookup of name equivalence (C-02). Null when nothing does. May be called from several
    /// threads at once. A channel without such a request answers with <see cref="Stat"/>.
    /// </summary>
    RemoteStat? LookupExact(string path, CancellationToken ct) => Stat(path);

    /// <summary>
    /// What reading <paramref name="path"/> would see now (links followed), to tell whether content changed; null when no
    /// content is there. SFTP asks the server's own stat of the exact path, one request (release issue I42), where
    /// <see cref="Stat"/> has SSH.NET resolve the path first.
    /// </summary>
    RemoteStat? StatContent(string path) => Stat(path);

    /// <summary>Seekable read-only content (links followed).</summary>
    Stream OpenRead(string path);

    /// <summary>
    /// The same, for a file the caller has just stat'ed at <paramref name="length"/> bytes: a channel that would otherwise
    /// ask the server for the length again (FTP; SFTP's fstat) does not.
    /// </summary>
    Stream OpenRead(string path, long length) => OpenRead(path);

    /// <summary>
    /// Whether <see cref="OpenReadStated"/> sends the stat with the open (SFTP, one round trip; release issue I42) or opens
    /// nothing on the server before the first read (FTP), rather than a stat and then an open: a caller then settles its
    /// own metadata before it calls, where otherwise it does so between the stat and the open.
    /// </summary>
    bool OpensStated => false;

    /// <summary>
    /// A file opened for reading with a stat of it (links followed): nothing opened where nothing or a folder is there.
    /// SFTP sends the open and the stat together (one round trip, I42), so the stat describes the file as opened.
    /// </summary>
    RemoteRead OpenReadStated(string path) =>
        Stat(path) is not { } stat ? new RemoteRead(null, null, false)
        : stat.IsDirectory ? new RemoteRead(stat, null, false)
        : new RemoteRead(stat, OpenRead(path, stat.Size), false);

    /// <summary>Creates a new file; fails when the name exists.</summary>
    Stream CreateNew(string path);

    /// <summary>
    /// Writes <paramref name="input"/>, from its position to its end, into a new file (failing when the name exists), with
    /// as many requests in flight as the protocol allows: SFTP's one-at-a-time stream writes managed 0.29 MB/s at a 100 ms
    /// round trip (release issue I39). Reading <paramref name="input"/> may block or throw, to pace, pause or cancel.
    /// </summary>
    void UploadNew(Stream input, string path)
    {
        using var output = CreateNew(path);
        input.CopyTo(output, 256 * 1024);
    }

    /// <summary>
    /// <see cref="UploadNew"/>, then the modified time <paramref name="modified"/> names once the input has been read
    /// (null: none; a server refusing it is not an error, I43), then what the server holds for the new file (null:
    /// nothing). SFTP sends the time and the question through the open handle behind the last write, so the whole
    /// upload of a small file costs two round trips (release issue I42); others ask in turn.
    /// </summary>
    RemoteStat? UploadNewStated(Stream input, string path, Func<DateTime?> modified)
    {
        UploadNew(input, path);
        if (modified() is { } utc) SetModified(path, utc);
        return Stat(path);
    }

    /// <summary>
    /// Whether writing at an offset (<see cref="OpenWriteAt"/>) sends one request at a time, so continuing an upload is
    /// slower than <see cref="UploadNew"/> on a slow link (SFTP through SSH.NET).
    /// </summary>
    bool AppendsOneRequestAtATime => false;

    /// <summary>
    /// Whether the server renames a link itself when asked to rename it. ProFTPD's SFTP renames (and moves) the link's
    /// target instead, wherever it is (release issue I46); FTP servers and OpenSSH rename the link.
    /// </summary>
    bool RenamesLinksThemselves => true;

    /// <summary>
    /// Continues writing a file this job created, from <paramref name="offset"/> (an interrupted upload). Throws
    /// <see cref="NotSupportedException"/> where the server cannot, and the upload then starts again.
    /// </summary>
    Stream OpenWriteAt(string path, long offset);

    void CreateDirectory(string path);

    /// <summary>Renames a file this job created (never a link) to a name that does not exist.</summary>
    void Rename(string source, string target);

    /// <summary>
    /// Atomically replaces <paramref name="target"/> with <paramref name="source"/> (posix-rename@openssh.com). Returns
    /// false, changing nothing, when the server lacks the extension. The target must not be a link.
    /// </summary>
    bool TryReplace(string source, string target);

    /// <summary>
    /// Asks the server to give a file this modified time. A server that refuses or cannot is not an error (the content
    /// arrived); whether the time held shows in a <see cref="Stat"/> afterwards, which is how jobs report it (I43).
    /// </summary>
    void SetModified(string path, DateTime utc);
}

/// <summary>A file opened for reading, with a stat of it.</summary>
/// <param name="Stat">What is at the path, links followed; null when nothing is.</param>
/// <param name="Content">The opened file; null when nothing was opened (nothing there, or a folder).</param>
/// <param name="StatIsOpenedRevision">The stat describes the content as opened (asked with the open, or before a read
/// that opens it only when it begins), so a revision asked for before the first read can be this stat rather than
/// another question to the server.</param>
public sealed record RemoteRead(RemoteStat? Stat, Stream? Content, bool StatIsOpenedRevision);

/// <summary>The connection broke; the work can continue after reconnecting only where it is provably safe.</summary>
public sealed class RemoteDisconnectedException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>FileCat will not do this on this server, whatever is tried again: the item fails with the reason.</summary>
public sealed class RefusedOperationException(string message) : IOException(message);

internal static class RemoteErrorText
{
    /// <summary>
    /// What a library failure says for the user: its own words, or, where those only point further down (.NET's TLS
    /// stream says "The read operation failed, see inner exception." when the server drops an FTPS connection), the
    /// first inner failure that says what happened.
    /// </summary>
    public static string Reason(Exception ex)
    {
        while (ex.InnerException is { } inner && ex.Message.Contains("inner exception", StringComparison.OrdinalIgnoreCase)) ex = inner;
        return ex.Message;
    }
}

/// <summary>Remote paths are POSIX: '/' separates, names are raw, and nothing is case-folded.</summary>
public static class RemotePath
{
    public static string Combine(string folder, string name) => folder.EndsWith('/') ? folder + name : folder + "/" + name;

    /// <summary>The parent folder, or null at the root.</summary>
    public static string? Parent(string path)
    {
        if (path == "/" || path.Length == 0) return null;
        string trimmed = path.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "/" : trimmed[..slash];
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it (ordinal: servers are case-sensitive).</summary>
    public static bool IsSameOrUnder(string path, string folder)
    {
        string f = folder.TrimEnd('/');
        return path == f || path.StartsWith(f + "/", StringComparison.Ordinal) || f.Length == 0;
    }

    public static string Name(string path)
    {
        string trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    /// <summary>Why a name a server reported cannot be used as one path part, or null.</summary>
    public static string? ProblemWithName(string name) =>
        name.Length == 0 ? "The server reported an empty name."
        : name is "." or ".." ? "The server reported a relative name."
        : name.Contains('/') || name.Contains('\0') ? "The server reported a name with a slash or NUL."
        : null;
}
