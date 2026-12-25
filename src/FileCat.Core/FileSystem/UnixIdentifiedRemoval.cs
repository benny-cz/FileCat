using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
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
    [Technical] private const string AsidePrefix = ".filecat-removing-";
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
        if (!TryPinParent(path, out var parent, out string leaf, out LocalizedText? refusal))
            return new BoundDeletion(false, true, refusal);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is null) return new BoundDeletion(false, true, FileSystemMsg.ItemNoLongerThereText);
            if (facts.Value.Identity.ToString() != identity) return new BoundDeletion(false, true, FileSystemMsg.AnotherObjectHasNameText);
            if (facts.Value.IsDirectory && !facts.Value.IsLink) return new BoundDeletion(false, true, FileSystemMsg.NameNowHoldsFolderText);
            ct.ThrowIfCancellationRequested();
            var problem = RemoveName(parent, leaf, identity, directory: false, out bool changed);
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
        if (!TryPinParent(path, out var parent, out string leaf, out LocalizedText? refusal))
            return new BoundTreeDeletion(0, 1, [refusal!]);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is not { IsDirectory: true, IsLink: false } root || root.Identity.ToString() != identity)
                return new BoundTreeDeletion(0, 1, [FileSystemMsg.ReviewedFolderLostNameText]);
            ulong? mount = UnixFiles.LinuxMountIdChild(parent, leaf);
            SafeFileHandle held;
            try { held = UnixArchiveNative.ChildDirectory(parent, leaf); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            { return new BoundTreeDeletion(0, 1, [FileSystemMsg.ReviewedFolderNotOpenedText(ErrorText.ForPeople(ex))]); }
            var walk = new Walk(root.Device, mount, checkpoint, deleteReadOnly, ct);
            using (held)
            {
                if (UnixFiles.Stat(held)?.Identity != root.Identity || UnixFiles.LinuxMountId(held) != mount)
                    return new BoundTreeDeletion(0, 1, [FileSystemMsg.ReviewedFolderChangedWhileOpenedText]);
                bool emptied = walk.Run(held, path, 0);
                SyncDirectory(held);
                if (!emptied) walk.Failed++;
                else if (RemoveName(parent, leaf, identity, directory: true, out _) is { } kept)
                {
                    walk.Failed++;
                    walk.Problem(path, kept);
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
        if (!TryPinParent(source, out var sourceParent, out string sourceLeaf, out LocalizedText? refusal))
            return new BoundMove(false, true, refusal);
        using (sourceParent)
        {
            if (sourceParentIdentity is not null &&
                UnixFiles.Stat(sourceParent)?.Identity.ToString() != sourceParentIdentity)
                return new BoundMove(false, true, FileSystemMsg.SourceParentChangedText);
            if (!TryPinParent(destination, out var destinationParent, out string destinationLeaf, out refusal))
                return new BoundMove(false, true, refusal);
            using (destinationParent)
            {
                if (destinationParentIdentity is not null &&
                    UnixFiles.Stat(destinationParent)?.Identity.ToString() != destinationParentIdentity)
                    return new BoundMove(false, true, FileSystemMsg.DestinationParentChangedText);
                var facts = UnixFiles.StatChild(sourceParent, sourceLeaf);
                if (facts is null || facts.Value.Identity.ToString() != identity)
                    return new BoundMove(false, true, FileSystemMsg.AnotherObjectHasSourceNameText);
                if (UnixFiles.Stat(destinationParent) is not { } target || target.Device != facts.Value.Device)
                    return new BoundMove(false, true, FileSystemMsg.DestinationOnAnotherFileSystemText);
                ct.ThrowIfCancellationRequested();
                BeforeSetAside.Value?.Invoke(sourceLeaf);
                if (Rename(sourceParent, sourceLeaf, destinationParent, destinationLeaf) != 0)
                {
                    int errno = Marshal.GetLastPInvokeError();
                    return new BoundMove(false, errno is 2 or 17 or 18, errno switch
                    {
                        17 => FileSystemMsg.DestinationNameAppearedText,
                        18 => FileSystemMsg.DestinationOnAnotherFileSystemText,
                        2 => FileSystemMsg.SourceDisappearedText,
                        _ => FileSystemMsg.ItemNotMovedErrnoText(errno),
                    });
                }
                if (UnixFiles.StatChild(destinationParent, destinationLeaf)?.Identity.ToString() != identity)
                {
                    bool back = Rename(destinationParent, destinationLeaf, sourceParent, sourceLeaf) == 0;
                    return new BoundMove(false, true, back
                        ? FileSystemMsg.SourceNameTakenPutBackText : FileSystemMsg.SourceNameTakenAtDestinationText)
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
            return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.TrashMovesNotAvailableText);
        if (!TryPinParent(path, out var parent, out string leaf, out LocalizedText? refusal))
            return new RecycleResult(path, RecycleOutcome.Aborted, null, refusal);
        using (parent)
        {
            var facts = UnixFiles.StatChild(parent, leaf);
            if (facts is null || facts.Value.Identity.ToString() != identity)
                return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.AnotherObjectNowHasThisNameText);
            SafeFileHandle files;
            try
            {
                UnixTrash.Prepare(trash);
                files = UnixArchiveNative.PinDirectory(UnixFiles.RealPath(trash.Files) ?? trash.Files);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            { return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.TrashFolderCannotBeUsedText(ErrorText.ForPeople(ex))); }
            using (files)
            {
                SafeFileHandle? info;
                try { info = trash.Info is null ? null : UnixArchiveNative.PinDirectory(UnixFiles.RealPath(trash.Info) ?? trash.Info); }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                { return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.TrashFolderCannotBeUsedText(ErrorText.ForPeople(ex))); }
                using (info)
                {
                    if (UnixFiles.Stat(files) is not { IsDirectory: true } filesFacts || filesFacts.Owner != UnixPermissions.CurrentUserId ||
                        info is not null && UnixFiles.Stat(info)?.Owner != UnixPermissions.CurrentUserId)
                        return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.TrashFolderBelongsToSomeoneElseText);
                    if (filesFacts.Device != facts.Value.Device)
                        return new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.TrashOnAnotherFileSystemText);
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
                // l10n: technical (the name of the trash's record file)
                record = name + ".trashinfo";
                if (!TryCreateInfo(info, record, trash, full, out bool taken, out LocalizedText? error))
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
                    errno == 18 ? FileSystemMsg.TrashOnAnotherFileSystemText : FileSystemMsg.ItemNotMovedToTrashErrnoText(errno));
            }
            if (UnixFiles.StatChild(files, name)?.Identity.ToString() != identity)
            {
                bool back = Rename(files, name, parent, leaf) == 0;
                if (back && record is not null) Unlink(info!, record, directory: false);
                return back
                    ? new RecycleResult(path, RecycleOutcome.Aborted, null, FileSystemMsg.NameTakenPutBackNotTrashedText)
                    : new RecycleResult(path, RecycleOutcome.Failed, null, FileSystemMsg.NameTakenNowInTrashText(name));
            }
            SyncDirectory(files);
            SyncDirectory(parent);
            return new RecycleResult(path, RecycleOutcome.Recycled, Path.Combine(trash.Files, name));
        }
        return new RecycleResult(path, RecycleOutcome.Failed, null, FileSystemMsg.TrashHoldsTooManyItemsWithNameText);
    }

    private static bool TryCreateInfo(SafeFileHandle info, string record, UnixTrash.Location trash, string full,
        out bool taken, out LocalizedText? error)
    {
        taken = false;
        error = null;
        // Only the freedesktop.org trash has info records; the flags are Linux values (macOS uses no record).
        if (Mac) { taken = false; error = FileSystemMsg.TrashKeepsNoRecordsText; return false; }
        int fd = OpenAt(UnixArchiveNative.Fd(info), record, 0x1 /* O_WRONLY */ | 0x40 /* O_CREAT */ | 0x80 /* O_EXCL */ |
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0x180);
        if (fd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            taken = errno == 17;
            error = FileSystemMsg.TrashRecordNotCreatedErrnoText(errno);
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
            error = FileSystemMsg.TrashRecordNotWrittenText(ErrorText.ForPeople(ex));
            return false;
        }
    }

    private sealed class Walk(ulong device, ulong? mount, Action checkpoint, Func<string, bool>? deleteReadOnly, CancellationToken ct)
    {
        internal int Done, Failed, ReadOnlyKept;
        internal List<LocalizedText> Problems { get; } = [];

        internal void Problem(string path, LocalizedText text)
        {
            if (Problems.Count < MaxProblems)
                Problems.Add(Fmt.LabelValue(LocalizedText.Of(MessageArg.Path(PathValue.Local(path), ushort.MaxValue)), text));
        }

        /// <summary>True when every child of <paramref name="directory"/> was removed.</summary>
        internal bool Run(SafeFileHandle directory, string display, int depth)
        {
            if (depth >= MaxDepth)
            {
                Failed++;
                Problem(display, FileSystemMsg.TreeTooDeepToDeleteText(MaxDepth));
                return false;
            }
            List<(string? Name, ulong Inode)> names;
            try { names = Names(directory, ct); }
            catch (IOException ex)
            {
                Failed++;
                Problem(display, FileSystemMsg.FolderNotReadText(ErrorText.ForPeople(ex)));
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
                    Problem(display, FileSystemMsg.EntryNameNotUtf8Text);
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
                        Problem(child, FileSystemMsg.OtherFileSystemMountedHereText);
                        continue;
                    }
                    SafeFileHandle sub;
                    try { sub = UnixArchiveNative.ChildDirectory(directory, name); }
                    catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                    {
                        Failed++;
                        all = false;
                        Problem(child, FileSystemMsg.FolderNotOpenedText(ErrorText.ForPeople(ex)));
                        continue;
                    }
                    bool emptied;
                    using (sub)
                    {
                        if (UnixFiles.Stat(sub)?.Identity != facts.Identity)
                        {
                            Failed++;
                            all = false;
                            Problem(child, FileSystemMsg.FolderChangedWhileRemovedText);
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
                        Problem(child, kept);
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
                    Problem(child, problem);
                }
                else Done++;
            }
            return all;
        }
    }

    /// <summary>Set the name aside, check it still binds the identity, then unlink it. Null when removed.</summary>
    private static LocalizedText? RemoveName(SafeFileHandle parent, string leaf, string identity, bool directory, out bool changed)
    {
        changed = false;
        if (UnixFiles.StatChild(parent, leaf)?.Identity.ToString() != identity)
        {
            changed = true;
            return FileSystemMsg.WasReplacedKeptText;
        }
        BeforeSetAside.Value?.Invoke(leaf);
        string aside = AsidePrefix + Guid.NewGuid().ToString("N");
        if (Rename(parent, leaf, parent, aside) != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            changed = errno == 2;
            return errno == 2 ? FileSystemMsg.DisappearedBeforeRemovalText : FileSystemMsg.NotSetAsideErrnoText(errno);
        }
        if (UnixFiles.StatChild(parent, aside)?.Identity.ToString() != identity)
        {
            changed = true;
            return Rename(parent, aside, parent, leaf) == 0 ? FileSystemMsg.NameTakenDuringRemovalText
                : FileSystemMsg.NameTakenDuringRemovalKeptAsText(aside);
        }
        if (!Unlink(parent, aside, directory))
        {
            int errno = Marshal.GetLastPInvokeError();
            bool restored = Rename(parent, aside, parent, leaf) == 0;
            if (directory && errno is 39 or 66)
                return restored ? FileSystemMsg.NewItemsAppearedErrnoText(errno) : FileSystemMsg.NewItemsAppearedKeptAsErrnoText(errno, aside);
            return restored ? FileSystemMsg.NotRemovedErrnoText(errno) : FileSystemMsg.NotRemovedKeptAsErrnoText(errno, aside);
        }
        return null;
    }

    private static bool TryPinParent(string path, out SafeFileHandle parent, out string leaf, out LocalizedText? refusal)
    {
        parent = null!;
        leaf = "";
        refusal = null;
        if (!Supported) { refusal = FileSystemMsg.RemovalNotAvailableText; return false; }
        try
        {
            if (!Path.IsPathFullyQualified(path)) throw Fault.New<ArgumentException>(FileSystemMsg.AbsolutePathRequiredText);
            PathUtil.RefuseAmbiguousUnixName(path);
            string full = Path.GetFullPath(path).TrimEnd('/');
            string? directory = Path.GetDirectoryName(full);
            leaf = Path.GetFileName(full);
            if (directory is null || !ValidLeaf(leaf)) throw Fault.New<ArgumentException>(FileSystemMsg.ItemHasNoRemovableNameText);
            // The real parent: links above the item are resolved once; the item itself is then bound by identity.
            string real = UnixFiles.RealPath(directory) ?? throw Fault.New<IOException>(FileSystemMsg.ItemFolderNotAvailableText);
            parent = UnixArchiveNative.PinDirectory(real);
            if (!NativeRenameFileSystem(parent))
            {
                parent.Dispose();
                parent = null!;
                refusal = FileSystemMsg.FileSystemNotQualifiedText;
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            refusal = FileSystemMsg.ItemFolderNotHeldText(ErrorText.ForPeople(ex));
            return false;
        }
    }

    /// <summary>Null when a reviewed deletion or Trash move can bind removals in this path's folder; otherwise why not.</summary>
    internal static LocalizedText? RouteRefusal(string path)
    {
        if (!TryPinParent(path, out var parent, out _, out LocalizedText? refusal)) return refusal;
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
        if (cursor < 0) throw Fault.New<IOException>(FileSystemMsg.FolderNotReadErrnoText(Marshal.GetLastPInvokeError()));
        nint stream = FdOpenDir(cursor);
        if (stream == 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            _ = Close(cursor);
            throw Fault.New<IOException>(FileSystemMsg.FolderNotReadErrnoText(errno));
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
                    if (errno != 0) throw Fault.New<IOException>(FileSystemMsg.FolderNotReadErrnoText(errno));
                    break;
                }
                // glibc/musl dirent64 keeps the name at 19; Darwin's 64-bit-inode dirent at 21 with d_namlen at 18.
                int length = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(record + 16, 2));
                int start = Mac ? 21 : 19, maximum = Mac ? 1048 : 280;
                if (length <= start || length > maximum) throw Fault.New<IOException>(FileSystemMsg.FolderListingMalformedText);
                var available = new ReadOnlySpan<byte>(record + start, length - start);
                int end = available.IndexOf((byte)0);
                if (end <= 0 || end > (Mac ? 1023 : 255) ||
                    Mac && end != BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(record + 18, 2)))
                    throw Fault.New<IOException>(FileSystemMsg.FolderListingMalformedText);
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
