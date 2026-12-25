using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace FileCat.Core.FileSystem;

/// <summary>
/// The mount point that holds a path, found from the kernel's mount table without touching the path itself, so a mount
/// that stopped answering is never asked: /proc/self/mountinfo on Linux, getfsstat with MNT_NOWAIT on macOS. On Linux and
/// macOS it is the path's device key (<see cref="PathUtil.GetDeviceKey"/>): every mount has its own I/O lane, so a mount
/// that stops answering holds only its own listings and background work (docs/design/FILECAT_PER_MOUNT_QUEUES.md).
/// </summary>
public static partial class MountPoints
{
    /// <summary>This process's mount table. macOS names are matched in any letter case, as its volumes compare them.</summary>
    private static readonly MountTable Shared = new(ReadCurrent, ignoreCase: OperatingSystem.IsMacOS());

    /// <summary>
    /// The longest mount point that is <paramref name="path"/> or one of its ancestors, by name only, spelled as the mount
    /// table spells it; "/" when the table cannot be read; null on Windows, where a path's root already names its volume.
    /// </summary>
    public static string? Containing(string path) => OperatingSystem.IsWindows() ? null : Shared.MountOf(path);

    /// <summary>
    /// Linux: whether a mount point shows a whole volume (or a whole Btrfs subvolume), not a single folder of one bound to
    /// a place of its own, as a sandbox does. Items on one volume cannot be renamed from one such folder to another.
    /// </summary>
    internal static bool IsWholeVolume(string mountPoint) =>
        Shared.Snapshot().At(mountPoint) is { } mount && IsWholeVolume(mount, point => UnixFiles.Stat(point)?.Inode);

    /// <summary>A Btrfs subvolume's top folder always has inode 256.</summary>
    internal static bool IsWholeVolume(MountEntry mount, Func<string, ulong?> inode) =>
        mount.Root == "/" || mount.Type == "btrfs" && inode(mount.Point) == 256;

    /// <summary>The device key of an absolute Linux or macOS path (<see cref="PathUtil.GetDeviceKey"/>).</summary>
    internal static string KeyOf(string path) => Shared.KeyFor(path);

    /// <summary>The longest of <paramref name="mountPoints"/> that is <paramref name="path"/> or an ancestor of it; "/" if none.</summary>
    internal static string LongestPrefix(IEnumerable<string> mountPoints, string path) =>
        new MountSnapshot(mountPoints.Select(point => new MountEntry(point)), ignoreCase: false).MountOf(MountTable.Normalize(path));

    /// <summary>
    /// The mounts of a /proc/self/mountinfo text: field 5, the mount point, with its octal escapes (\040 for a space)
    /// decoded, the file-system type after the " - " separator, and field 4, the folder of its volume that is mounted.
    /// </summary>
    internal static List<MountEntry> ParseMountInfo(string text)
    {
        var mounts = new List<MountEntry>();
        foreach (string line in text.Split('\n'))
        {
            string[] fields = line.Split(' ');
            if (fields.Length <= 4 || !fields[4].StartsWith('/')) continue;
            // Optional fields (shared:1, master:2...) end at a lone "-"; the type follows it.
            int separator = Array.IndexOf(fields, "-", 6);
            string? type = separator > 0 && separator + 1 < fields.Length ? DecodeOctal(fields[separator + 1]) : null;
            mounts.Add(new MountEntry(DecodeOctal(fields[4]), type, DecodeOctal(fields[3])));
        }
        return mounts;
    }

    private static string DecodeOctal(string value)
    {
        if (!value.Contains('\\')) return value;
        var builder = new StringBuilder(value.Length);
        var bytes = new List<byte>();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 3 < value.Length && IsOctal(value, i + 1) && IsOctal(value, i + 2) && IsOctal(value, i + 3))
            {
                bytes.Add((byte)((value[i + 1] - '0') * 64 + (value[i + 2] - '0') * 8 + (value[i + 3] - '0')));
                i += 3;
                continue;
            }
            Flush();
            builder.Append(value[i]);
        }
        Flush();
        return builder.ToString();

        void Flush()
        {
            if (bytes.Count == 0) return;
            builder.Append(Encoding.UTF8.GetString([.. bytes]));
            bytes.Clear();
        }
    }

    private static bool IsOctal(string value, int index) => index < value.Length && value[index] is >= '0' and <= '7';

    /// <summary>The kernel's mount table now, or null when it cannot be read.</summary>
    private static IReadOnlyList<MountEntry>? ReadCurrent()
    {
        try
        {
            var mounts = OperatingSystem.IsMacOS() ? ReadMac() : ParseMountInfo(File.ReadAllText("/proc/self/mountinfo"));
            return mounts is { Count: > 0 } ? mounts : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or
            EntryPointNotFoundException) { return null; }
    }

    // Darwin struct statfs (64-bit inodes): f_mntonname[1024] at 88 of 2168 bytes. MNT_NOWAIT returns what the kernel holds
    // without asking any file system, a stopped one included.
    private const int StatFsSize = 2168, MountOnName = 88, MountNameBytes = 1024, MntNoWait = 2;

    private static unsafe List<MountEntry>? ReadMac()
    {
        bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        int count = arm ? GetFsStat(null, 0, MntNoWait) : GetFsStat64(null, 0, MntNoWait);
        if (count <= 0) return null;
        count += 4; // mounts may appear between the two calls
        byte[] buffer = new byte[count * StatFsSize];
        fixed (byte* start = buffer)
        {
            int filled = arm ? GetFsStat(start, buffer.Length, MntNoWait) : GetFsStat64(start, buffer.Length, MntNoWait);
            if (filled <= 0) return null;
            var mounts = new List<MountEntry>(Math.Min(filled, count));
            for (int i = 0; i < Math.Min(filled, count); i++)
            {
                var name = new ReadOnlySpan<byte>(start + i * StatFsSize + MountOnName, MountNameBytes);
                int end = name.IndexOf((byte)0);
                mounts.Add(new MountEntry(Encoding.UTF8.GetString(end < 0 ? name : name[..end])));
            }
            return mounts;
        }
    }

    [LibraryImport("libc", EntryPoint = "getfsstat")]
    private static unsafe partial int GetFsStat(byte* buffer, int size, int mode);

    [LibraryImport("libc", EntryPoint = "getfsstat$INODE64")]
    private static unsafe partial int GetFsStat64(byte* buffer, int size, int mode);
}

/// <summary>
/// A mount the table lists: where it is mounted, and where the table says it (Linux) its file-system type and the folder of
/// its volume that is mounted there.
/// </summary>
internal readonly record struct MountEntry(string Point, string? Type = null, string? Root = null);

/// <summary>
/// A mount table for keying paths. It is read when first asked; after that a lookup that finds it two seconds old still
/// answers from it and has it read again off the asking thread, so <see cref="PathUtil.GetDeviceKey"/>, which runs per row
/// on the UI thread, never waits for a read but the first. A read that fails keeps the table read before it, so a passing
/// failure moves no path to another lane; with none read yet, every path is on "/".
/// </summary>
internal sealed class MountTable
{
    internal const long RefreshMilliseconds = 2000;
    private readonly Func<IReadOnlyList<MountEntry>?> _read;
    private readonly bool _ignoreCase;
    private readonly Func<long> _clock;
    private readonly Action<Action> _schedule;
    private readonly object _gate = new();
    private MountSnapshot? _snapshot;
    private long _readAt;
    private int _rereading;

    /// <param name="read">The table now, or null when it cannot be read.</param>
    /// <param name="ignoreCase">Whether mount points match a path in any letter case and either Unicode form (macOS).</param>
    /// <param name="clock">Milliseconds, for tests; <see cref="Environment.TickCount64"/> otherwise.</param>
    /// <param name="schedule">Runs a re-read, for tests; the thread pool otherwise.</param>
    internal MountTable(Func<IReadOnlyList<MountEntry>?> read, bool ignoreCase, Func<long>? clock = null, Action<Action>? schedule = null)
    {
        _read = read;
        _ignoreCase = ignoreCase;
        _clock = clock ?? (static () => Environment.TickCount64);
        _schedule = schedule ?? (static work => ThreadPool.UnsafeQueueUserWorkItem(static w => w(), work, preferLocal: false));
    }

    /// <summary>The I/O lane of an absolute path: its mount point, or a gvfs share's own folder (see <see cref="MountSnapshot"/>).</summary>
    internal string KeyFor(string path) => Snapshot().KeyFor(Normalize(path));

    /// <summary>The mount point that holds an absolute path.</summary>
    internal string MountOf(string path) => Snapshot().MountOf(Normalize(path));

    /// <summary>The table to answer from now; a stale one is read again in the background.</summary>
    internal MountSnapshot Snapshot()
    {
        if (Volatile.Read(ref _snapshot) is not { } snapshot)
        {
            lock (_gate)
            {
                if (_snapshot is null) Reread();
                return _snapshot!;
            }
        }
        if (_clock() - Volatile.Read(ref _readAt) >= RefreshMilliseconds && Interlocked.CompareExchange(ref _rereading, 1, 0) == 0)
        {
            // A re-read that cannot be queued is asked for again by the next lookup; this one answers from the table it has.
            try { _schedule(Refresh); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Volatile.Write(ref _rereading, 0); }
        }
        return snapshot;

        void Refresh()
        {
            try { lock (_gate) Reread(); }
            finally { Volatile.Write(ref _rereading, 0); }
        }
    }

    private void Reread()
    {
        IReadOnlyList<MountEntry>? mounts;
        try { mounts = _read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        { mounts = null; }
        if (mounts is not null) Volatile.Write(ref _snapshot, new MountSnapshot(mounts, _ignoreCase));
        else if (_snapshot is null) Volatile.Write(ref _snapshot, MountSnapshot.Empty);
        Volatile.Write(ref _readAt, _clock());
    }

    /// <summary>
    /// A path named as the kernel resolves it by name: "." and ".." names and doubled separators go, as everywhere on Linux
    /// and macOS, without asking the file system (a link is not followed, so a path through a link is keyed by its own
    /// names). Anything but an absolute path is "/".
    /// </summary>
    internal static string Normalize(string path)
    {
        if (path.Length == 0 || path[0] != '/') return "/";
        ReadOnlySpan<char> p = path;
        if (!p.Contains("//", StringComparison.Ordinal) && !p.Contains("/./", StringComparison.Ordinal) &&
            !p.Contains("/../", StringComparison.Ordinal) && !p.EndsWith("/.", StringComparison.Ordinal) &&
            !p.EndsWith("/..", StringComparison.Ordinal)) return path;
        var names = new List<string>();
        foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == ".") continue;
            if (name == "..") { if (names.Count > 0) names.RemoveAt(names.Count - 1); continue; }
            names.Add(name);
        }
        return "/" + string.Join('/', names);
    }
}

/// <summary>
/// One read of the mount table, for lookups by name: a path's mount is found by trying the path and then each folder
/// above it, one dictionary probe each, with no string made. A gvfs FUSE mount (/run/user/ID/gvfs) holds every share the
/// desktop opened, each answered by its own backend, so there each share's folder is a lane of its own.
/// </summary>
internal sealed class MountSnapshot
{
    internal static readonly MountSnapshot Empty = new([], ignoreCase: false);
    private const string Root = "/";
    private const int MostShareKeys = 4096;
    private readonly Dictionary<string, Mount> _mounts;
    private readonly Dictionary<string, Mount>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    private readonly ConcurrentDictionary<string, string> _shareKeys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _shareLookup;
    private int _shareCount;

    private sealed record Mount(string Point, bool PerShare, MountEntry Entry);

    internal MountSnapshot(IEnumerable<MountEntry> mounts, bool ignoreCase)
    {
        _mounts = new Dictionary<string, Mount>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var entry in mounts)
        {
            if (entry.Point is not { Length: > 0 } raw || raw[0] != '/') continue;
            string point = raw.TrimEnd('/');
            if (point.Length == 0) point = Root;
            var mount = new Mount(point, string.Equals(entry.Type, "fuse.gvfsd-fuse", StringComparison.Ordinal), entry);
            // A mount over another at the same point is the same lane; the later line is the one on top.
            _mounts[point] = mount;
            if (!ignoreCase) continue;
            // macOS compares names whether composed or decomposed (APFS): the other form finds the same mount.
            foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD })
            {
                try { _mounts.TryAdd(point.Normalize(form), mount); }
                catch (ArgumentException) { }
            }
        }
        _lookup = _mounts.GetAlternateLookup<ReadOnlySpan<char>>();
        _shareLookup = _shareKeys.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    internal int Count => _mounts.Count;

    /// <summary>The table's entry for a mount point; null for any other path.</summary>
    internal MountEntry? At(string point) => _mounts.TryGetValue(Trim(point).ToString(), out var mount) ? mount.Entry : null;

    /// <summary>The mount point that holds a normalized absolute path ("/" when none does).</summary>
    internal string MountOf(ReadOnlySpan<char> path) => Find(path, out _)?.Point ?? Root;

    /// <summary>The lane of a normalized absolute path: its mount point, or below a gvfs mount the share's folder.</summary>
    internal string KeyFor(ReadOnlySpan<char> path)
    {
        path = Trim(path);
        if (Find(path, out int length) is not { } mount) return Root;
        if (!mount.PerShare || path.Length <= length + 1) return mount.Point;
        int end = path[(length + 1)..].IndexOf('/');
        var share = end < 0 ? path : path[..(length + 1 + end)];
        if (_shareLookup.TryGetValue(share, out string? key)) return key;
        // Spelled with the mount point as the table has it, then the share's name as the path has it. Kept, so the
        // share's next rows make no string, up to a bound a long session's many shares cannot pass.
        key = string.Concat(mount.Point, share[length..]);
        if (Volatile.Read(ref _shareCount) < MostShareKeys && _shareKeys.TryAdd(key, key)) Interlocked.Increment(ref _shareCount);
        return key;
    }

    private Mount? Find(ReadOnlySpan<char> path, out int length)
    {
        path = Trim(path);
        while (path.Length > 1)
        {
            if (_lookup.TryGetValue(path, out var mount)) { length = path.Length; return mount; }
            int slash = path.LastIndexOf('/');
            if (slash <= 0) break;
            path = path[..slash];
        }
        length = 1;
        return _lookup.TryGetValue(Root, out var root) ? root : null;
    }

    private static ReadOnlySpan<char> Trim(ReadOnlySpan<char> path)
    {
        var trimmed = path.TrimEnd('/');
        return trimmed.Length == 0 ? Root : trimmed;
    }
}
