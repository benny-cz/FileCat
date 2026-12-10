using System.IO.Enumeration;
using FileCat.Core.FileSystem;

namespace FileCat.Platform.Windows;

internal sealed unsafe partial class WindowsStorageTransforms
{
    /// <summary>
    /// The file bytes <paramref name="action"/> rewrites in one object, from its attributes and data length alone. The
    /// scope count applies it to directory-listing entries and each held lease to its admission facts, so both agree on
    /// what is work. Nothing is rewritten in a folder, a reparse point, a System, cloud-managed or read-only file (the
    /// engine refuses those), a file already in the requested state, or one past a qualified size limit.
    /// </summary>
    internal static long RewriteLength(StorageAction action, uint attributes, long length)
    {
        const uint never = (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly) |
            0x1000u /* OFFLINE */ | 0x580000u /* RECALL_ON_DATA_ACCESS, UNPINNED, PINNED */;
        if (length <= 0 || (attributes & never) != 0) return 0;
        bool compressed = (attributes & (uint)FileAttributes.Compressed) != 0, encrypted = (attributes & (uint)FileAttributes.Encrypted) != 0;
        bool sparse = (attributes & (uint)FileAttributes.SparseFile) != 0;
        bool rewrites = action switch
        {
            StorageAction.Compress => !compressed && !encrypted && length <= 30_000_000_000L,
            StorageAction.RemoveCompression => compressed && !(sparse && length >= FirstUnqualifiedSparseRemovalLength),
            StorageAction.EncryptEfs => !encrypted,
            StorageAction.DecryptEfs => encrypted,
            _ => false,
        };
        return rewrites ? length : 0;
    }

    public IDisposable? StartScopeCount(IReadOnlyList<IStorageReviewLease> roots, StorageAction action, StorageScope scope,
        IStorageScopeCountSink sink)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(sink);
        if (!Enum.IsDefined(action) || !Enum.IsDefined(scope)) throw new ArgumentException("Count an explicit action and scope.");
        return ScopeCount.Start([.. roots.Select(root => (root.Target.Path, root.Observation.IsDirectory))], action, scope, sink);
    }

    /// <summary>
    /// The advisory count behind a storage job's time estimate, on its own background thread. It reads directory listings
    /// only: no file is opened, no reparse point followed (a mount point or junction is one item, as the engine refuses
    /// it), nothing recalled from a cloud provider. It skips into no System or cloud-managed folder and stops at the
    /// engine's 64-level depth, so its totals follow what the held walk will reach. Its numbers never decide an outcome.
    /// </summary>
    private sealed class ScopeCount : IDisposable
    {
        // Folders the engine refuses, so never lists: by queried attributes, and as a directory listing reports them, where
        // 0x40000 is RECALL_ON_OPEN (a queried 0x40000 means an EA and refuses nothing).
        private const uint NoDescent = (uint)(FileAttributes.ReparsePoint | FileAttributes.System) | 0x1000u | 0x580000u;
        private const uint NoDescentListed = NoDescent | 0x40000u;
        private const int MaximumDepth = 64, Batch = 4096;
        private static readonly EnumerationOptions Listing = new()
        {
            RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false,
            MatchType = MatchType.Win32, BufferSize = 64 * 1024,
        };
        private readonly (string Path, bool IsDirectory)[] _roots;
        private readonly StorageAction _action;
        private readonly StorageScope _scope;
        private readonly IStorageScopeCountSink _sink;
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _thread;
        private long _items, _bytes;

        private ScopeCount((string, bool)[] roots, StorageAction action, StorageScope scope, IStorageScopeCountSink sink)
        {
            _roots = roots; _action = action; _scope = scope; _sink = sink;
            _thread = new Thread(Run) { IsBackground = true, Name = "FileCat storage scope count" };
        }

        internal static ScopeCount Start((string, bool)[] roots, StorageAction action, StorageScope scope, IStorageScopeCountSink sink)
        {
            var count = new ScopeCount(roots, action, scope, sink);
            count._thread.Start();
            return count;
        }

        private void Run()
        {
            bool complete = false;
            try { Count(); complete = true; }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
            finally
            {
                Flush();
                _sink.End(complete && !_stop.IsCancellationRequested);
            }
        }

        private void Count()
        {
            // Overlapping roots: one at or below a folder whose contents are counted is counted there, once.
            var folders = new List<string>();
            foreach (var (path, isDirectory) in _roots.DistinctBy(root => root.Path, StringComparer.OrdinalIgnoreCase).OrderBy(root => root.Path.Length))
            {
                if (folders.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))) continue;
                _sink.WaitWhilePaused(_stop.Token);
                FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
                info.Refresh();
                if (!info.Exists) throw new IOException("A reviewed root is no longer present for counting.");
                Add(1, isDirectory ? 0 : RewriteLength(_action, (uint)info.Attributes, ((FileInfo)info).Length));
                if (!isDirectory || _scope != StorageScope.ExistingDescendants || ((uint)info.Attributes & NoDescent) != 0) continue;
                folders.Add(path.TrimEnd('\\') + "\\");
                Walk(path);
            }
        }

        private void Walk(string root)
        {
            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((root, 1));
            while (pending.TryPop(out var folder))
            {
                _sink.WaitWhilePaused(_stop.Token);
                try
                {
                    var entries = new FileSystemEnumerable<(string? Folder, uint Attributes, long Length)>(folder.Path,
                        (ref FileSystemEntry entry) => (entry.IsDirectory ? entry.ToFullPath() : null, (uint)entry.Attributes, entry.Length), Listing);
                    foreach (var (child, attributes, length) in entries)
                    {
                        _stop.Token.ThrowIfCancellationRequested();
                        if (child is not null)
                        {
                            Add(1, 0);
                            if (folder.Depth < MaximumDepth - 1 && (attributes & NoDescentListed) == 0) pending.Push((child, folder.Depth + 1));
                        }
                        else Add(1, RewriteLength(_action, attributes, length));
                    }
                }
                // A folder that vanished or cannot be listed is the engine's to report; its contents are not counted.
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }

        private void Add(long items, long bytes)
        {
            _items += items; _bytes += bytes;
            if (_items >= Batch) Flush();
        }

        private void Flush()
        {
            if (_items == 0 && _bytes == 0) return;
            _sink.Add(_items, _bytes);
            _items = _bytes = 0;
        }

        public void Dispose()
        {
            _stop.Cancel();
            // A listing in progress ends at its next entry. The job's end never waits long on an advisory count; a
            // thread that is still in a listing then finishes on its own and touches nothing but its sink.
            if (_thread.Join(TimeSpan.FromSeconds(5))) _stop.Dispose();
        }
    }
}
