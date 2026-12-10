using System.Buffers.Binary;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.State;

namespace FileCat.Terminal;

/// <summary>
/// Compact in-session source names for a finished selection. An unnamed Linux inode outlives the listing
/// lease but never leaves a path to clean after a crash. At most three 128-root blocks are decoded.
/// </summary>
internal sealed class TerminalRootEvidence : IDisposable
{
    private const int BlockSize = 128;
    private const int MaxEncodedName = 4096; // A Linux filesystem path cannot be opened past PATH_MAX.
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly int _count;
    private readonly string? _commonParent;
    private Task? _capture;
    private FileStream? _file;
    private long[] _blocks = [];
    private readonly Dictionary<int, string[]> _cache = [];
    private readonly Queue<int> _cacheOrder = new();
    private string? _problem;
    private bool _ready, _disposed;

    private TerminalRootEvidence(SelectionSnapshot selection)
    {
        _count = selection.Count;
        _commonParent = selection.CommonParent is { IsFileSystem: true } parent ? parent.Path : null;
    }

    internal static TerminalRootEvidence Start(SelectionSnapshot selection, string scratch,
        Func<AccountMutationCoordinator.Lease?> acquire, Action notify)
    {
        var retained = selection.Retain(selection.Count);
        var evidence = new TerminalRootEvidence(retained);
        evidence._capture = Task.Run(() => evidence.Capture(retained, scratch, acquire, notify));
        return evidence;
    }

    internal bool IsPending { get { lock (_gate) return !_ready && _problem is null && !_disposed; } }
    internal string? Problem { get { lock (_gate) return _problem; } }

    private void Capture(SelectionSnapshot selection, string scratch,
        Func<AccountMutationCoordinator.Lease?> acquire, Action notify)
    {
        FileStream? stream = null;
        try
        {
            using var owner = acquire() ?? throw new IOException("No account owner is available for source evidence.");
            owner.Verify();
            var handle = LinuxAnonymousScratch.Open(scratch);
            try { stream = new FileStream(handle, FileAccess.ReadWrite, 64 * 1024); }
            catch { handle.Dispose(); throw; }
            using var writer = new BinaryWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            var blocks = new List<long>(1 + (_count - 1) / BlockSize);
            for (int i = 0; i < _count; i++)
            {
                if (i % BlockSize == 0)
                {
                    _stop.Token.ThrowIfCancellationRequested();
                    owner.Verify();
                    blocks.Add(stream.Position);
                }
                var source = selection[i];
                string pathOrName = _commonParent is null ? source.FileSystemPath ?? source.ToString() : source.Name;
                byte[] bytes = Encoding.UTF8.GetBytes(pathOrName);
                if (bytes.Length > MaxEncodedName) throw new IOException("A source name is too long for the bounded terminal receipt.");
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
            writer.Flush();
            stream.Flush();
            owner.Verify();
            lock (_gate)
            {
                if (!_disposed)
                {
                    _blocks = blocks.ToArray();
                    _file = stream;
                    _ready = true;
                    stream = null;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_gate) if (!_disposed) _problem = ex.Message;
        }
        finally
        {
            stream?.Dispose();
            selection.Release();
            try { notify(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
    }

    internal bool TryGet(int index, out string? path)
    {
        path = null;
        if ((uint)index >= (uint)_count) return false;
        lock (_gate)
        {
            if (!_ready || _file is null) return false;
            try
            {
                int block = index / BlockSize;
                if (!_cache.TryGetValue(block, out var names))
                {
                    names = ReadBlock(block);
                    _cache.Add(block, names);
                    _cacheOrder.Enqueue(block);
                    if (_cacheOrder.Count > 3) _cache.Remove(_cacheOrder.Dequeue());
                }
                string name = names[index % BlockSize];
                path = _commonParent is null ? name : Path.Join(_commonParent, name);
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException)
            {
                _problem = "The retained source names could not be read: " + ex.Message;
                _ready = false;
                return false;
            }
        }
    }

    private string[] ReadBlock(int block)
    {
        var file = _file ?? throw new ObjectDisposedException(nameof(TerminalRootEvidence));
        int length = Math.Min(BlockSize, _count - block * BlockSize);
        var result = new string[length];
        long offset = _blocks[block];
        Span<byte> size = stackalloc byte[4];
        for (int i = 0; i < length; i++)
        {
            ReadExactly(file.SafeFileHandle, size, offset);
            int bytes = BinaryPrimitives.ReadInt32LittleEndian(size);
            if (bytes < 0 || bytes > MaxEncodedName || offset + 4L + bytes > file.Length)
                throw new InvalidDataException("A retained source-name record is incomplete.");
            byte[] data = new byte[bytes];
            ReadExactly(file.SafeFileHandle, data, offset + 4);
            result[i] = Encoding.UTF8.GetString(data);
            offset += 4L + bytes;
        }
        return result;
    }

    private static void ReadExactly(Microsoft.Win32.SafeHandles.SafeFileHandle file, Span<byte> bytes, long offset)
    {
        while (!bytes.IsEmpty)
        {
            int count = RandomAccess.Read(file, bytes, offset);
            if (count == 0) throw new EndOfStreamException("The source-name receipt ended early.");
            bytes = bytes[count..];
            offset += count;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _stop.Cancel();
        _capture?.GetAwaiter().GetResult();
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
            _cache.Clear();
            _cacheOrder.Clear();
        }
        _stop.Dispose();
    }
}
