using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Resources;

/// <summary>
/// Random-access byte content with 64-bit offsets (plan §13.1). Implementations must be safe for
/// concurrent reads from multiple threads.
/// </summary>
public interface IContentSource : IDisposable
{
    string DisplayName { get; }

    /// <summary>Current length in bytes, or -1 when unknown (sequential sources).</summary>
    long Length { get; }

    bool CanSeek { get; }

    /// <summary>Reads at <paramref name="offset"/>; returns bytes read, 0 at end of content.</summary>
    int Read(long offset, Span<byte> buffer);

    /// <summary>Revision evidence used to detect external changes; null when unavailable.</summary>
    ContentRevision? GetRevision();

    /// <summary>Local file path when the content is a plain local file, otherwise null.</summary>
    string? LocalPath { get; }
}

/// <summary>
/// Content with parts that are lost (plan §17.1: recovered files whose space was reused or could not be read). Those
/// bytes read as zeros, and whoever copies or shows the content says so instead of passing them off as real data.
/// </summary>
public interface IPartialContent
{
    /// <summary>The ranges that read as zeros only because their data is lost, in content order (may grow while reading).</summary>
    IReadOnlyList<(long Offset, long Length)> MissingRanges { get; }

    /// <summary>Why even the bytes that are there may not be the item's (a recovered file whose start is a guess), or null.</summary>
    LocalizedText? Caveat => null;
}

public static class PartialContent
{
    /// <summary>"24 KiB of 40 KiB are lost (bytes 16,384–40,959) and are zeros here, not the file's data."</summary>
    public static LocalizedText Describe(IReadOnlyList<(long Offset, long Length)> missing, long total)
    {
        long lost = missing.Sum(m => m.Length);
        var ranges = missing.Select(range => Fmt.Range(Position(range.Offset), Position(range.Offset + range.Length - 1)));
        return ResourcesMsg.PartsLostText(lost, total,
            Fmt.List(ranges, missing.Count > Shown ? ListKind.And : ListKind.Plain, Shown, missing.Count - Shown));
    }

    /// <summary>The ranges that are named; the rest is counted.</summary>
    private const int Shown = 3;

    private static LocalizedText Position(long offset) => LocalizedText.Of(MessageArg.Number(offset));
}

/// <summary>Weak revision evidence: length + modification time (+ native file id when known).</summary>
public readonly record struct ContentRevision(long Length, long ModifiedTicks, [Technical] string? NativeId = null);

/// <summary>Local file content opened with full sharing so viewers never block other programs (§9.5).</summary>
public sealed class FileContentSource : IContentSource
{
    private readonly SafeFileHandle _handle;
    private readonly string _path;

    public FileContentSource(string path)
    {
        _path = path;
        // Windows asks for a smart card's PIN inside this open when the file is EFS-encrypted with a key on the card (I685).
        using (FileSystem.SystemPrompts.OpeningContent(path))
            _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
    }

    public string DisplayName => _path;

    public long Length
    {
        get
        {
            try { return RandomAccess.GetLength(_handle); }
            catch (IOException) { return -1; }
        }
    }

    public bool CanSeek => true;

    public string? LocalPath => _path;
    internal SafeFileHandle HeldFile => _handle;

    public int Read(long offset, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        return RandomAccess.Read(_handle, buffer, offset);
    }

    public ContentRevision? GetRevision()
    {
        try
        {
            var fi = new FileInfo(_path);
            return new ContentRevision(RandomAccess.GetLength(_handle), fi.LastWriteTimeUtc.Ticks);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>In-memory content (small archive members, tests).</summary>
public sealed class MemoryContentSource : IContentSource
{
    private byte[]? _data;
    private readonly int _offset;
    private readonly int _length;

    public MemoryContentSource(string displayName, byte[] data) : this(displayName, new ArraySegment<byte>(data)) { }

    /// <summary>Borrow a logical slice without copying unused capacity from an extraction buffer.</summary>
    public MemoryContentSource(string displayName, ArraySegment<byte> data)
    {
        _data = data.Array ?? throw Fault.Attach(new ArgumentException(ResourcesMsg.BackingArrayRequired, nameof(data)), ResourcesMsg.BackingArrayRequiredText);
        _offset = data.Offset;
        _length = data.Count;
        DisplayName = displayName;
    }

    public string DisplayName { get; }
    public long Length => _length;
    public bool CanSeek => true;
    public string? LocalPath => null;

    public int Read(long offset, Span<byte> buffer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var bytes = Volatile.Read(ref _data) ?? throw new ObjectDisposedException(nameof(MemoryContentSource));
        if (offset >= _length) return 0;
        int n = (int)Math.Min(buffer.Length, _length - offset);
        bytes.AsSpan(_offset + (int)offset, n).CopyTo(buffer);
        return n;
    }

    public ContentRevision? GetRevision() => new ContentRevision(_length, 0);

    // The array can be borrowed by the caller or another source. Release this owner's reference
    // without changing its bytes; an already active read keeps its local array until it returns.
    public void Dispose() => Interlocked.Exchange(ref _data, null);
}
