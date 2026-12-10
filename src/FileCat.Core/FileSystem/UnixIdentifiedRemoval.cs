using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Archives.Unix;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>
/// Identity-bound removal for reviewed deletions on Linux and macOS (APFS). Every name is first set aside with a no-replace rename inside
/// its held parent, checked against the reviewed or just-observed identity, and only then unlinked; a different object
/// gets its name back. Folders are walked through held no-follow descriptors, links are removed as links and never
/// followed, and another mounted file system is never entered. A move to the trash uses the same binding with a
/// no-replace rename into the user's trash on the same file system, so a substituted object is put back, never trashed.
/// A file system without no-replace renames refuses instead of falling back to a pathname operation.
/// </summary>
internal static unsafe partial class UnixIdentifiedRemoval
{
    internal const int MaxDepth = 1024;
    private const int MaxProblems = 64;
    private const string AsidePrefix = ".filecat-removing-";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Test seam: runs right before a name is set aside (a substitute can be staged there).</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeSetAside = new();

    internal static bool Supported => OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 ||
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    private static bool Mac => OperatingSystem.IsMacOS();

    /// <summary>Remove one non-directory name (a file, link, socket or device node) while it binds the identity.</summary>
    internal static BoundDeletion DeleteFile(string path, string identity, CancellationToken ct)
    {
        if (!TryPinParent(path, out var parent, out string leaf, out string? refusal))
            return new BoundDeletion(false, true, refusal);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is null) return new BoundDeletion(false, true, "The item is no longer there.");
            if (facts.Value.Identity.ToString() != identity) return new BoundDeletion(false, true, "Another object now has this name.");
            if (facts.Value.IsDirectory && !facts.Value.IsLink) return new BoundDeletion(false, true, "This name now holds a folder.");
            ct.ThrowIfCancellationRequested();
            string? problem = RemoveName(parent, leaf, identity, directory: false, out bool changed);
            if (problem is null) SyncDirectory(parent);
            return new BoundDeletion(problem is null, changed, problem);
        }
    }

    /// <summary>
    /// Remove the folder that still has <paramref name="identity"/> and what is inside it now. The walk stays on the
    /// folder's own mount, removes links without following them, and keeps anything it cannot bind or remove.
    /// </summary>
    internal static BoundTreeDeletion DeleteTree(string path, string identity, Action checkpoint,
        Func<string, bool>? deleteReadOnly, CancellationToken ct)
    {
        if (!TryPinParent(path, out var parent, out string leaf, out string? refusal))
            return new BoundTreeDeletion(0, 1, [refusal!]);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is not { IsDirectory: true, IsLink: false } root || root.Identity.ToString() != identity)
                return new BoundTreeDeletion(0, 1, ["The reviewed folder no longer has this name; nothing was removed."]);
            ulong? mount = UnixFiles.LinuxMountIdChild(parent, leaf);
            SafeFileHandle held;
            try { held = UnixArchiveNative.ChildDirectory(parent, leaf); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            { return new BoundTreeDeletion(0, 1, ["The reviewed folder could not be opened without following a link: " + ex.Message]); }
            var walk = new Walk(root.Device, mount, checkpoint, deleteReadOnly, ct);
            using (held)
            {
                if (UnixFiles.Stat(held)?.Identity != root.Identity || UnixFiles.LinuxMountId(held) != mount)
                    return new BoundTreeDeletion(0, 1, ["The reviewed folder changed while it was opened; nothing was removed."]);
                bool emptied = walk.Run(held, path, 0);
                SyncDirectory(held);
                if (!emptied) walk.Failed++;
                else if (RemoveName(parent, leaf, identity, directory: true, out _) is { } kept)
                {
                    walk.Failed++;
                    walk.Problem(path + ": " + kept);
                }
                else walk.Done++;
            }
            SyncDirectory(parent);
            return new BoundTreeDeletion(walk.Done, walk.Failed, walk.Problems) { ReadOnlyKept = walk.ReadOnlyKept };
        }
    }

    /// <summary>
    /// Rename exactly the reviewed object to a free destination name on the same file system. The rename never
    /// replaces; if another object had taken the source name, it is renamed back and nothing is reported as moved.
    /// </summary>
    internal static BoundMove MoveIdentified(string source, string destination, string identity, CancellationToken ct,
        string? sourceParentIdentity = null, string? destinationParentIdentity = null)
    {
        if (!TryPinParent(source, out var sourceParent, out string sourceLeaf, out string? refusal))
            return new BoundMove(false, true, refusal);
        using (sourceParent)
        {
            if (sourceParentIdentity is not null &&
                UnixFiles.Stat(sourceParent)?.Identity.ToString() != sourceParentIdentity)
                return new BoundMove(false, true, "The reviewed source parent changed; nothing was moved.");
            if (!TryPinParent(destination, out var destinationParent, out string destinationLeaf, out refusal))
                return new BoundMove(false, true, refusal);
            using (destinationParent)
            {
                if (destinationParentIdentity is not null &&
                    UnixFiles.Stat(destinationParent)?.Identity.ToString() != destinationParentIdentity)
                    return new BoundMove(false, true, "The reviewed destination parent changed; nothing was moved.");
                var facts = UnixFiles.StatChild(sourceParent, sourceLeaf);
                if (facts is null || facts.Value.Identity.ToString() != identity)
                    return new BoundMove(false, true, "Another object now has the source name; nothing was moved.");
                if (UnixFiles.Stat(destinationParent) is not { } target || target.Device != facts.Value.Device)
                    return new BoundMove(false, true, "The destination is on another file system; nothing was moved.");
                ct.ThrowIfCancellationRequested();
                BeforeSetAside.Value?.Invoke(sourceLeaf);
                if (Rename(sourceParent, sourceLeaf, destinationParent, destinationLeaf) != 0)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    return new BoundMove(false, errno is 2 or 17 or 18, errno switch
                    {
                        17 => "An item with the destination name appeared; nothing was moved.",
                        18 => "The destination is on another file system; nothing was moved.",
                        2 => "The source disappeared before it could be moved.",
                        _ => Errno("The item could not be moved", errno),
                    });
                }
                if (UnixFiles.StatChild(destinationParent, destinationLeaf)?.Identity.ToString() != identity)
                {
                    bool back = Rename(destinationParent, destinationLeaf, sourceParent, sourceLeaf) == 0;
                    return new BoundMove(false, true, back
                        ? "Another object took the source name during the move; it was put back and nothing was moved."
                        : "Another object took the source name during the move and now has the destination name.")
                        { Uncertain = !back };
                }
                SyncDirectory(destinationParent);
                SyncDirectory(sourceParent);
                return new BoundMove(true, false);
            }
        }
    }

    /// <summary>
    /// Move exactly the reviewed object to <paramref name="trash"/> on its own file system; with <paramref name="recordAs"/>,
    /// under that path's name and recorded as coming from it.
    /// </summary>
    internal static RecycleResult Trash(string path, string identity, UnixTrash.Location trash, CancellationToken ct,
        string? recordAs = null)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return new RecycleResult(path, RecycleOutcome.Aborted, null, "Identity-bound trash moves are not available on this platform.");
        if (!TryPinParent(path, out var parent, out string leaf, out string? refusal))
            return new RecycleResult(path, RecycleOutcome.Aborted, null, refusal);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is null || facts.Value.Identity.ToString() != identity)
                return new RecycleResult(path, RecycleOutcome.Aborted, null, "Another object now has this name; nothing was moved.");
            SafeFileHandle files;
            try
            {
                UnixTrash.Prepare(trash);
                files = UnixArchiveNative.PinDirectory(UnixFiles.RealPath(trash.Files) ?? trash.Files);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            { return new RecycleResult(path, RecycleOutcome.Aborted, null, "The trash folder cannot be used: " + ex.Message); }
            using (files)
            {
                SafeFileHandle? info;
                try { info = trash.Info is null ? null : UnixArchiveNative.PinDirectory(UnixFiles.RealPath(trash.Info) ?? trash.Info); }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                { return new RecycleResult(path, RecycleOutcome.Aborted, null, "The trash folder cannot be used: " + ex.Message); }
                using (info)
                {
                    if (UnixFiles.Stat(files) is not { IsDirectory: true } filesFacts || filesFacts.Owner != UnixPermissions.CurrentUserId ||
                        info is not null && UnixFiles.Stat(info)?.Owner != UnixPermissions.CurrentUserId)
                        return new RecycleResult(path, RecycleOutcome.Aborted, null, "The trash folder belongs to someone else; nothing was moved.");
                    if (filesFacts.Device != facts.Value.Device)
                        return new RecycleResult(path, RecycleOutcome.Aborted, null, "The trash is on another file system; nothing was moved.");
                    return MoveToTrash(parent, leaf, identity, path, trash, files, info, facts.Value.IsDirectory && !facts.Value.IsLink, ct,
                        recordAs);
                }
            }
        }
    }

    private static RecycleResult MoveToTrash(SafeFileHandle parent, string leaf, string identity, string path,
        UnixTrash.Location trash, SafeFileHandle files, SafeFileHandle? info, bool directory, CancellationToken ct,
        string? recordAs = null)
    {
        string full = Path.GetFullPath(recordAs ?? path).TrimEnd('/');
        string entry = recordAs is null ? leaf : Path.GetFileName(full) is { Length: > 0 } recorded ? recorded : leaf;
        for (int attempt = 0; attempt <= 100; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string name = attempt == 0 ? entry : PathUtil.MakeUniqueName(entry, n => UnixFiles.StatChild(files, n) is not null ||
                info is not null && UnixFiles.StatChild(info, n + ".trashinfo") is not null, directory);
            if (UnixFiles.StatChild(files, name) is not null) continue;
            string? record = null;
            if (info is not null)
            {
                record = name + ".trashinfo";
                if (!TryCreateInfo(info, record, trash, full, out bool taken, out string? error))
                {
                    if (taken) continue;
                    return new RecycleResult(path, RecycleOutcome.Failed, null, error);
                }
            }
            BeforeSetAside.Value?.Invoke(leaf);
            if (Rename(parent, leaf, files, name) != 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (record is not null) Unlink(info!, record, directory: false);
                if (errno == 17 /* EEXIST */) continue;
                return new RecycleResult(path, errno == 2 ? RecycleOutcome.Aborted : RecycleOutcome.Failed, null,
                    errno == 18 ? "The trash is on another file system; nothing was moved." : Errno("The item could not be moved to the trash", errno));
            }
            if (UnixFiles.StatChild(files, name)?.Identity.ToString() != identity)
            {
                bool back = Rename(files, name, parent, leaf) == 0;
                if (back && record is not null) Unlink(info!, record, directory: false);
                return back
                    ? new RecycleResult(path, RecycleOutcome.Aborted, null, "Another object took this name during the move; it was put back and nothing was trashed.")
                    : new RecycleResult(path, RecycleOutcome.Failed, null, "Another object took this name during the move and is now in the trash as " + name + ".");
            }
            SyncDirectory(files);
            SyncDirectory(parent);
            return new RecycleResult(path, RecycleOutcome.Recycled, Path.Combine(trash.Files, name));
        }
        return new RecycleResult(path, RecycleOutcome.Failed, null, "The trash holds too many items with this name.");
    }

    private static bool TryCreateInfo(SafeFileHandle info, string record, UnixTrash.Location trash, string full,
        out bool taken, out string? error)
    {
        taken = false;
        error = null;
        // Only the freedesktop.org trash has info records; the flags are Linux values (macOS uses no record).
        if (Mac) { taken = false; error = "This trash keeps no records on macOS."; return false; }
        int fd = OpenAt(UnixArchiveNative.Fd(info), record, 0x1 /* O_WRONLY */ | 0x40 /* O_CREAT */ | 0x80 /* O_EXCL */ |
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0x180);
        if (fd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            taken = errno == 17;
            error = Errno("The trash record could not be created", errno);
            return false;
        }
        using var file = new SafeFileHandle(fd, ownsHandle: true);
        string recorded = trash.TopDirectory is { } top ? Path.GetRelativePath(top, full) : full;
        byte[] text = Encoding.UTF8.GetBytes("[Trash Info]\nPath=" + UnixTrash.Escape(recorded) + "\nDeletionDate=" +
            DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");
        try
        {
            RandomAccess.Write(file, text, 0);
            RandomAccess.FlushToDisk(file);
            return true;
        }
        catch (IOException ex)
        {
            Unlink(info, record, directory: false);
            error = "The trash record could not be written: " + ex.Message;
            return false;
        }
    }

    private sealed class Walk(ulong device, ulong? mount, Action checkpoint, Func<string, bool>? deleteReadOnly, CancellationToken ct)
    {
        internal int Done, Failed, ReadOnlyKept;
        internal List<string> Problems { get; } = [];

        internal void Problem(string text)
        {
            if (Problems.Count < MaxProblems) Problems.Add(text);
        }

        /// <summary>True when every child of <paramref name="directory"/> was removed.</summary>
        internal bool Run(SafeFileHandle directory, string display, int depth)
        {
            if (depth >= MaxDepth)
            {
                Failed++;
                Problem(display + ": the folder tree exceeds the " + MaxDepth.ToString(CultureInfo.InvariantCulture) + "-level delete limit; the rest is kept.");
                return false;
            }
            List<(string? Name, ulong Inode)> names;
            try { names = Names(directory, ct); }
            catch (IOException ex)
            {
                Failed++;
                Problem(display + ": the folder could not be read: " + ex.Message);
                return false;
            }
            bool all = true;
            foreach (var (name, _) in names)
            {
                checkpoint();
                ct.ThrowIfCancellationRequested();
                if (name is null)
                {
                    Failed++;
                    all = false;
                    Problem(display + ": an entry whose name is not valid UTF-8 is kept.");
                    continue;
                }
                string child = display.EndsWith('/') ? display + name : display + "/" + name;
                if (UnixFiles.StatChild(directory, name) is not { } facts) continue; // already gone
                string identity = facts.Identity.ToString();
                if (facts.IsDirectory && !facts.IsLink)
                {
                    if (facts.Device != device || mount is not null && UnixFiles.LinuxMountIdChild(directory, name) != mount)
                    {
                        Failed++;
                        all = false;
                        Problem(child + ": another file system is mounted here; FileCat does not delete into it.");
                        continue;
                    }
                    SafeFileHandle sub;
                    try { sub = UnixArchiveNative.ChildDirectory(directory, name); }
                    catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                    {
                        Failed++;
                        all = false;
                        Problem(child + ": the folder could not be opened: " + ex.Message);
                        continue;
                    }
                    bool emptied;
                    using (sub)
                    {
                        if (UnixFiles.Stat(sub)?.Identity != facts.Identity)
                        {
                            Failed++;
                            all = false;
                            Problem(child + ": the folder changed while it was being removed and is kept.");
                            continue;
                        }
                        emptied = Run(sub, child, depth + 1);
                        SyncDirectory(sub);
                    }
                    if (!emptied) { all = false; Failed++; continue; }
                    if (RemoveName(directory, name, identity, directory: true, out _) is { } kept)
                    {
                        Failed++;
                        all = false;
                        Problem(child + ": " + kept);
                    }
                    else Done++;
                    continue;
                }
                if (facts.IsRegular && (facts.Mode & 0x80) == 0 && deleteReadOnly is not null && !deleteReadOnly(child))
                {
                    ReadOnlyKept++;
                    all = false;
                    continue;
                }
                if (RemoveName(directory, name, identity, directory: false, out _) is { } problem)
                {
                    Failed++;
                    all = false;
                    Problem(child + ": " + problem);
                }
                else Done++;
            }
            return all;
        }
    }

    /// <summary>Set the name aside, check it still binds the identity, then unlink it. Null when removed.</summary>
    private static string? RemoveName(SafeFileHandle parent, string leaf, string identity, bool directory, out bool changed)
    {
        changed = false;
        if (UnixFiles.StatChild(parent, leaf)?.Identity.ToString() != identity)
        {
            changed = true;
            return "it was replaced and is kept.";
        }
        BeforeSetAside.Value?.Invoke(leaf);
        string aside = AsidePrefix + Guid.NewGuid().ToString("N");
        if (Rename(parent, leaf, parent, aside) != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            changed = errno == 2;
            return errno == 2 ? "it disappeared before it could be removed." : Errno("it could not be set aside for removal", errno);
        }
        if (UnixFiles.StatChild(parent, aside)?.Identity.ToString() != identity)
        {
            changed = true;
            return Rename(parent, aside, parent, leaf) == 0 ? "another object took its name during removal and is kept."
                : "another object took its name during removal and is kept as " + aside + ".";
        }
        if (!Unlink(parent, aside, directory))
        {
            int errno = Marshal.GetLastPInvokeError();
            bool restored = Rename(parent, aside, parent, leaf) == 0;
            return Errno(directory && errno is 39 or 66 ? "new items appeared in it, so it is kept" : "it could not be removed", errno) +
                (restored ? "." : "; it is kept as " + aside + ".");
        }
        return null;
    }

    private static bool TryPinParent(string path, out SafeFileHandle parent, out string leaf, out string? refusal)
    {
        parent = null!;
        leaf = "";
        refusal = null;
        if (!Supported) { refusal = "Identity-bound removal is not available on this platform."; return false; }
        try
        {
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("An absolute path is required.");
            PathUtil.RefuseAmbiguousUnixName(path);
            string full = Path.GetFullPath(path).TrimEnd('/');
            string? directory = Path.GetDirectoryName(full);
            leaf = Path.GetFileName(full);
            if (directory is null || !ValidLeaf(leaf)) throw new ArgumentException("The item has no removable name.");
            // The real parent: links above the item are resolved once; the item itself is then bound by identity.
            string real = UnixFiles.RealPath(directory) ?? throw new IOException("The item's folder is not available.");
            parent = UnixArchiveNative.PinDirectory(real);
            if (!NativeRenameFileSystem(parent))
            {
                parent.Dispose();
                parent = null!;
                refusal = UnqualifiedText;
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            refusal = "The item's folder could not be held: " + ex.Message;
            return false;
        }
    }

    private const string UnqualifiedText = "This file system is not a qualified route for reviewed changes (ext4, XFS, Btrfs, tmpfs or APFS); nothing was changed.";

    /// <summary>Null when a reviewed deletion or Trash move can bind removals in this path's folder; otherwise why not.</summary>
    internal static string? RouteRefusal(string path)
    {
        if (!TryPinParent(path, out var parent, out _, out string? refusal)) return refusal;
        parent.Dispose();
        return null;
    }

    /// <summary>Local Linux file systems with no-replace renames, statx identity and descriptor-relative unlink.</summary>
    internal static bool NativeRenameFileSystem(SafeFileHandle directory)
    {
        // Darwin's struct statfs is about 2.1 KiB (two 1024-byte mount names); Linux's is 120 bytes.
        const int size = 4096;
        byte* buffer = stackalloc byte[size];
        new Span<byte>(buffer, size).Clear();
        if (FStatFs(UnixArchiveNative.Fd(directory), buffer) != 0) return false;
        if (Mac)
        {
            // Darwin's 64-bit-inode statfs keeps f_fstypename[16] at offset 72.
            var name = new ReadOnlySpan<byte>(buffer + 72, 16);
            int end = name.IndexOf((byte)0);
            return end > 0 && name[..end].SequenceEqual("apfs"u8);
        }
        long type = *(long*)buffer;
        return type is 0xEF53 or 0x58465342 or 0x9123683E or 0x01021994;
    }

    private static bool ValidLeaf(string leaf) =>
        leaf.Length > 0 && leaf is not ("." or "..") && !leaf.Contains('/') && !leaf.Contains('\0');

    /// <summary>All names in a held directory, read through a separate descriptor. Invalid UTF-8 is a null name.</summary>
    private static List<(string? Name, ulong Inode)> Names(SafeFileHandle directory, CancellationToken ct)
    {
        int cursor = OpenAt(UnixArchiveNative.Fd(directory), ".", UnixArchiveNative.SafeOpen | UnixArchiveNative.DirectoryFlag, 0);
        if (cursor < 0) throw new IOException(Errno("The folder could not be read", Marshal.GetLastPInvokeError()));
        nint stream = FdOpenDir(cursor);
        if (stream == 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            _ = Close(cursor);
            throw new IOException(Errno("The folder could not be read", errno));
        }
        var names = new List<(string?, ulong)>();
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Marshal.SetLastPInvokeError(0);
                byte* record = ReadDir(stream);
                if (record is null)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    if (errno != 0) throw new IOException(Errno("The folder could not be read", errno));
                    break;
                }
                // glibc/musl dirent64 keeps the name at 19; Darwin's 64-bit-inode dirent at 21 with d_namlen at 18.
                int length = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(record + 16, 2));
                int start = Mac ? 21 : 19, maximum = Mac ? 1048 : 280;
                if (length <= start || length > maximum) throw new IOException("The folder listing was malformed.");
                var available = new ReadOnlySpan<byte>(record + start, length - start);
                int end = available.IndexOf((byte)0);
                if (end <= 0 || end > (Mac ? 1023 : 255) ||
                    Mac && end != BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(record + 18, 2)))
                    throw new IOException("The folder listing was malformed.");
                var raw = available[..end];
                if (raw.SequenceEqual("."u8) || raw.SequenceEqual(".."u8)) continue;
                string? name;
                try { name = StrictUtf8.GetString(raw); }
                catch (DecoderFallbackException) { name = null; }
                names.Add((name, BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(record, 8))));
            }
        }
        finally { _ = CloseDir(stream); }
        return names;
    }

    private static int Rename(SafeFileHandle fromDirectory, string from, SafeFileHandle toDirectory, string to)
    {
        if (!ValidLeaf(from) || !ValidLeaf(to)) { Marshal.SetLastPInvokeError(22); return -1; }
        return Mac
            ? RenameAtXNp(UnixArchiveNative.Fd(fromDirectory), from, UnixArchiveNative.Fd(toDirectory), to, 4 /* RENAME_EXCL */)
            : RenameAt2(UnixArchiveNative.Fd(fromDirectory), from, UnixArchiveNative.Fd(toDirectory), to, 1 /* RENAME_NOREPLACE */);
    }

    private static bool Unlink(SafeFileHandle parent, string leaf, bool directory) =>
        ValidLeaf(leaf) && UnlinkAt(UnixArchiveNative.Fd(parent), leaf, directory ? Mac ? 0x80 : 0x200 /* AT_REMOVEDIR */ : 0) == 0;

    private static void SyncDirectory(SafeFileHandle directory)
    {
        try { UnixArchiveNative.SyncDirectory(directory); }
        catch (Exception ex) when (ex is IOException or Archives.ArchiveWriteException) { }
    }

    private static string Errno(string what, int errno) => what + " (errno " + errno.ToString(CultureInfo.InvariantCulture) + ")";

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int FStatFs(int fd, byte* buffer);
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static partial nint FdOpenDir(int fd);
    [LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static partial byte* ReadDir(nint stream);
    [LibraryImport("libc", EntryPoint = "closedir", SetLastError = true)]
    private static partial int CloseDir(nint stream);
    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAt2(int fromDirectory, string from, int toDirectory, string to, uint flags);
    [LibraryImport("libc", EntryPoint = "renameatx_np", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAtXNp(int fromDirectory, string from, int toDirectory, string to, uint flags);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAt(int directory, string leaf, int flags);
}
