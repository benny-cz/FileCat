using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>
/// Owner-only, descriptor-relative local inventory storage. Symlink ancestors and unqualified filesystems are refused.
/// The directory capability retains and rechecks the complete selected ancestry; imported strings never enter it.
/// </summary>
public sealed unsafe partial class UnixAnalysisPrivateDirectory : AnalysisPrivateDirectory
{
    private readonly bool _mac = OperatingSystem.IsMacOS();
    private readonly bool _permissionJournal;
    private readonly uint _owner;
    private readonly List<(string Name, OwnedHandle Handle, UnixStat Identity)> _chain = [];
    private bool _disposed;
    private SafeHandle Root => _chain[^1].Handle.Handle;
    private int DirectoryFlags => _mac ? 0x100000 | 0x1000000 | 0x100 | 4 : LinuxDirectoryFlags(RuntimeInformation.ProcessArchitecture);
    private int FileFlags => _mac ? 0x1000000 | 0x100 | 4 : LinuxFileFlags(RuntimeInformation.ProcessArchitecture);

    // O_DIRECTORY's and O_NOFOLLOW's values depend on the architecture. ARM64 reads x64's as O_DIRECT, which a folder
    // refuses, and as O_LARGEFILE, which leaves a final link to be followed (I656).
    /// <summary>Linux: a folder, O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW.</summary>
    internal static int LinuxDirectoryFlags(Architecture architecture)
    {
        var (directory, noFollow) = LinuxOpenFlags.ForArchitecture(architecture);
        return directory | LinuxOpenFlags.CloseOnExec | noFollow;
    }

    /// <summary>Linux: a file, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK.</summary>
    internal static int LinuxFileFlags(Architecture architecture) =>
        LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.ForArchitecture(architecture).NoFollow | 0x800;

    /// <summary>Linux: an unnamed file in a held folder, O_TMPFILE (__O_TMPFILE with O_DIRECTORY) | O_CLOEXEC | O_RDWR.</summary>
    internal static int LinuxTemporaryFileFlags(Architecture architecture) =>
        0x400000 | LinuxOpenFlags.ForArchitecture(architecture).Directory | LinuxOpenFlags.CloseOnExec | 2;

    /// <param name="parent">An existing, absolute local directory. No symlink component is followed.</param>
    /// <param name="name">One application-owned private directory name, not an inventory-supplied locator.</param>
    public UnixAnalysisPrivateDirectory(string parent, string name)
        : this(parent, name, permissionJournal: false)
    {
    }

    private UnixAnalysisPrivateDirectory(string parent, string name, bool permissionJournal)
    {
        if (!OperatingSystem.IsLinux() && !_mac) throw new PlatformNotSupportedException();
        if (AnalysisAdmission.Refusal() is { } reason) throw Fault.New<InvalidOperationException>(reason);
        if (!Path.IsPathFullyQualified(parent) || parent.Contains('\0') || !AnalysisPrivateInventoryStore.WellFormedText(parent) ||
            parent.Split('/').Any(p => p is "." or "..") || !AnalysisNames.IsOrdinaryChild(name, windows: true))
            throw Fault.New<ArgumentException>(Analysis2Msg.AbsoluteLocalParentSinglePrivateDirectoryText);
        _permissionJournal = permissionJournal;
        _owner = GetEuid();
        try
        {
            Add("/", OpenOwned(null, "/", DirectoryFlags, 0));
            foreach (string component in parent.Split('/', StringSplitOptions.RemoveEmptyEntries))
                Add(component, OpenOwned(Root, component, DirectoryFlags, 0));
            _ = ReadSpace(Root, _mac, _permissionJournal);
            if (MkdirAt(Root, name, 0x1c0) != 0 && Marshal.GetLastPInvokeError() != 17) // 0700; EEXIST
                throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateAnalysisDirectoryCouldNotCreatedText);
            Add(name, OpenOwned(Root, name, DirectoryFlags, 0));
            Verify();
            _ = Space(); // Qualify the filesystem before any payload is written.
        }
        catch { Dispose(); throw; }
    }

    private void Add(string name, OwnedHandle handle)
    {
        try
        {
            var stat = Stat(handle.Handle);
            if (!stat.IsDirectory || stat.IsLink) throw Fault.New<IOException>(Analysis2Msg.AnalysisStorageAncestorNotOrdinaryDirectoryText);
            _chain.Add((name, handle, stat));
        }
        catch { handle.Dispose(); throw; }
    }

    internal override void Verify()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        for (int i = 0; i < _chain.Count; i++)
        {
            var item = _chain[i]; var current = Stat(item.Handle.Handle);
            if (!Same(item.Identity, current) || !current.IsDirectory || current.IsLink)
                throw Fault.New<IOException>(Analysis2Msg.PrivateAnalysisStorageAncestryChangedText);
            if (i == 0) continue;
            using var probe = OpenOwned(_chain[i - 1].Handle.Handle, item.Name, DirectoryFlags, 0);
            if (!Same(current, Stat(probe.Handle))) throw Fault.New<IOException>(Analysis2Msg.SelectedAnalysisStorageDirectoryMovedChangedText);
        }
        Private(Root, directory: true, links: null);
    }

    public override bool MatchesRoot(IAnalysisBackend root)
    {
        Verify();
        var identity = _chain[^1].Identity;
        return root is UnixAnalysisBackend && root.Root.Assurance == IdentityAssurance.Verified && root.RootEntry.Kind == AnalysisKind.Directory &&
            root.RootEntry.Identity == $"{(_mac ? "darwin" : "linux")}:{identity.Device:X}:{identity.Inode:X}";
    }

    internal override (UInt128 Capacity, UInt128 Available) Space()
    {
        return ReadSpace(Root, _mac, _permissionJournal);
    }
    private static (UInt128 Capacity, UInt128 Available) ReadSpace(SafeHandle root, bool mac, bool permissionJournal = false)
    {
        byte* fs = stackalloc byte[4096]; new Span<byte>(fs, 4096).Clear();
        int result = mac && RuntimeInformation.ProcessArchitecture != Architecture.Arm64
            ? FstatFsMac64(root, fs) : FstatFs(root, fs);
        if (result != 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateDestinationFreeSpaceCouldNotText);
        ulong blockSize, blocks, available;
        if (mac)
        {
            var type = new ReadOnlySpan<byte>(fs + 72, 16); int end = type.IndexOf((byte)0);
            if (end <= 0 || Encoding.ASCII.GetString(type[..end]) != "apfs")
                throw Fault.New<IOException>(Analysis2Msg.PrivateAnalysisPublicationRequiresQualifiedLocalText);
            // Darwin statfs64 starts with bsize/iosize, then blocks/bfree/bavail at 8/16/24.
            blockSize = *(uint*)fs; blocks = *(ulong*)(fs + 8); available = *(ulong*)(fs + 24);
        }
        else
        {
            ulong type = *(ulong*)fs;
            bool btrfsJournal = permissionJournal && type == 0x9123683e && RuntimeInformation.ProcessArchitecture == Architecture.X64;
            if (type is not (0xEF53 or 0x58465342) && !btrfsJournal)
                throw Fault.New<IOException>(permissionJournal ? Analysis2Msg.PrivatePermissionsHistoryUnavailableThisText
                    : Analysis2Msg.PrivateAnalysisPublicationUnavailableThisText);
            blockSize = *(ulong*)(fs + 8); blocks = *(ulong*)(fs + 16); available = *(ulong*)(fs + 32);
        }
        if (blockSize == 0) throw Fault.New<IOException>(Analysis2Msg.PrivateDestinationCapacityUnknownText);
        return (checked((UInt128)blockSize * blocks), checked((UInt128)blockSize * available));
    }

    internal override AnalysisPrivateFile CreateStaging()
    {
        var owned = CreateAnonymous();
        try { return new PrivateFile(this, owned, writable: true); }
        catch { owned.Dispose(); throw; }
    }

    internal override AnalysisPrivateScratchFile CreateScratch()
    {
        var owned = CreateAnonymous(unpublishable: true);
        try { return new AnalysisHandleScratchFile(owned.Handle, () => Private(owned.Handle, false, 0), owned.Dispose); }
        catch { owned.Dispose(); throw; }
    }

    private OwnedHandle CreateAnonymous(bool unpublishable = false)
    {
        Verify();
        OwnedHandle owned;
        if (!_mac)
        {
            // O_TMPFILE: no partial inventory name exists, even on process death.
            // O_EXCL with O_TMPFILE forbids linking a scratch descriptor into the namespace.
            // Inventory staging deliberately omits it because publication must remain possible.
            owned = OpenOwned(Root, ".", LinuxTemporaryFileFlags(RuntimeInformation.ProcessArchitecture) | (unpublishable ? 0x80 : 0), 0x180); // 0600
        }
        else
        {
            // Darwin has no O_TMPFILE. Unlink a create-new, random, empty file before writing any payload.
            // This is a local transaction in the verified owner-private directory, never a catalog/manifest cleanup.
            // l10n: technical (the name of a temporary file)
            string temporary = ".staging-" + Guid.NewGuid().ToString("N");
            owned = OpenOwned(Root, temporary, FileFlags | 2 | 0x200 | 0x800, 0x180);
            try
            {
                Private(owned.Handle, directory: false, links: 1); Verify();
                using var probe = OpenOwned(Root, temporary, FileFlags, 0);
                if (!Same(Stat(owned.Handle), Stat(probe.Handle))) throw Fault.New<IOException>(Analysis2Msg.EmptyPrivateStagingEntryChangedText);
                if (UnlinkAt(Root, temporary, 0) != 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.EmptyPrivateStagingEntryCouldNotText);
            }
            catch { owned.Dispose(); throw; }
        }
        try { Private(owned.Handle, directory: false, links: 0); return owned; }
        catch { owned.Dispose(); throw; }
    }

    internal override AnalysisPrivateFile OpenRead(string name)
    {
        AnalysisPrivateNames.Entry(name); Verify();
        OwnedHandle owned;
        try { owned = OpenOwned(Root, name, FileFlags, 0); }
        catch (IOException error) when ((name is AnalysisPrivateNames.PrivateState or AnalysisPrivateNames.CatalogWriteLock || AnalysisPrivateNames.IsCapacityToken(name)) && error.InnerException is Win32Exception { NativeErrorCode: 2 })
        { throw Fault.New<FileNotFoundException>(Analysis2Msg.PrivateAnalysisEntryMissingText, error); }
        try
        {
            Private(owned.Handle, directory: false, links: 1);
            if (AnalysisPrivateNames.NeedsReadLease(name)) LockInventoryRead(owned.Handle);
            return new PrivateFile(this, owned, writable: false);
        }
        catch { owned.Dispose(); throw; }
    }

    private void LockInventoryRead(SafeHandle handle)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (Flock(handle, 1 | 4) == 0) return; // LOCK_SH | LOCK_NB, retained until actual descriptor close.
            int error = Marshal.GetLastPInvokeError();
            if (error == (_mac ? 35 : 11)) throw Fault.New<IOException>(Analysis2Msg.SavedInventoryUseByPrivateStoreText);
            if (error != 4) throw Error(error, Analysis2Msg.PrivateInventoryReaderLockingUnavailableText);
        }
        throw Fault.New<IOException>(Analysis2Msg.PrivateInventoryReaderLockingRepeatedlyText);
    }

    internal override string[] Entries(CancellationToken cancellation)
    {
        Verify(); cancellation.ThrowIfCancellationRequested();
        var names = new List<string>(); var utf8 = new UTF8Encoding(false, true); long bytes = 0;
        using var cursor = OpenOwned(Root, ".", DirectoryFlags, 0);
        if (!Same(Stat(cursor.Handle), Stat(Root))) throw Fault.New<IOException>(Analysis2Msg.PrivateCatalogDirectoryChangedText);
        nint nativeStream = FdOpenDir(Fd(cursor.Handle));
        if (nativeStream == 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateCatalogCouldNotEnumeratedText);
        var stream = cursor.Handle.TransferToDirectory(nativeStream);
        try
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested(); Marshal.SetLastPInvokeError(0);
                nint record = _mac && RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ? ReadDirMac(stream) : ReadDir(stream);
                if (record == 0)
                {
                    if (Marshal.GetLastPInvokeError() != 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateCatalogEnumerationDidNotFinishText);
                    break;
                }
                byte[] raw = UnixAnalysisBackend.ReadName(record, _mac);
                if (raw.AsSpan().SequenceEqual("."u8) || raw.AsSpan().SequenceEqual(".."u8)) continue;
                if (raw.Length == 0 || raw.Contains((byte)0) || raw.Contains((byte)'/')) throw Fault.New<InvalidDataException>(Analysis2Msg.InvalidPrivateCatalogEntryNameText);
                if (names.Count >= AnalysisPrivateNames.DirectoryEntries || (bytes += raw.Length * 4L + 128) > AnalysisPrivateNames.DirectoryNameBytes)
                    throw Fault.New<InvalidDataException>(Analysis2Msg.PrivateCatalogDirectoryExceedsItsEnumerationText);
                try { names.Add(utf8.GetString(raw)); }
                catch (DecoderFallbackException) { throw Fault.New<InvalidDataException>(Analysis2Msg.PrivateCatalogContainsUnsupportedEntryNameText); }
                if ((names.Count & 255) == 0) Verify();
            }
            Verify(); return names.ToArray();
        }
        finally { stream.CloseChecked(); }
    }

    private void Private(SafeHandle handle, bool directory, uint? links)
    {
        var stat = Stat(handle);
        if (stat.Owner != _owner) throw Fault.New<IOException>(Analysis2Msg.AnalysisStorageOwnerDoesNotMatchText);
        if (stat.Mode != (directory ? 0x1c0u : 0x180u)) throw Fault.New<IOException>(Analysis2Msg.AnalysisStoragePermissionsNotOwnerPrivateText);
        if ((directory ? !stat.IsDirectory : !stat.IsRegular) || stat.IsLink)
            throw Fault.New<IOException>(Analysis2Msg.AnalysisStorageNotOrdinaryDirectoryFileText);
        if (links.HasValue && stat.LinkCount != links) throw Fault.New<IOException>(Analysis2Msg.AnalysisStorageHardLinkCountChangedText);
        if (!directory && (stat.Size < 0 || stat.Size > AnalysisLimits.InventoryBytes))
            throw Fault.New<IOException>(Analysis2Msg.PrivateInventoryExceedsSupportedFileSizeText);
        if (!_mac) return; // A zero POSIX group-class mask also denies named-user/group ACL grants.
        // acl_get_fd_np conflates an absent ACL with failed inspection. Query the successful descriptor stat's
        // property presence explicitly instead of treating NULL/ENOENT as evidence of privacy.
        nint security = FileSecInit();
        if (security == 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateAnalysisAclInspectionCouldNotText);
        try
        {
            byte* buffer = stackalloc byte[256];
            int result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? FstatX(handle, buffer, security) : FstatXMac64(handle, buffer, security);
            if (result != 0 || (uint)*(int*)buffer != stat.Device || *(ulong*)(buffer + 8) != stat.Inode ||
                *(uint*)(buffer + 16) != stat.Owner || (*(ushort*)(buffer + 4) & 0xfff) != stat.Mode ||
                FileSecQuery(security, 5, out int present) != 0 || present is not (0 or 1))
                throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateAnalysisACLsCouldNotCheckedText);
            if (present == 0) return;
            if (FileSecGetAcl(security, 5, out nint acl) != 0 || acl == 0)
                throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateAnalysisACLsCouldNotReadText);
            try
            {
                if (AclValid(acl) != 0 || AclGetEntry(acl, 0, out _) != -1 || Marshal.GetLastPInvokeError() != 22)
                    throw Fault.New<IOException>(Analysis2Msg.AnalysisStorageRequiresNoExtendedAclText);
            }
            finally { AclFree(acl); }
        }
        finally { FileSecFree(security); }
    }

    private sealed class PrivateFile : AnalysisPrivateFile
    {
        private readonly UnixAnalysisPrivateDirectory _directory;
        private readonly OwnedHandle _owned;
        private readonly FileStream _stream;
        private readonly bool _writable;
        private readonly string? _permissionJournalName;
        private bool _published;
        private string? _publishedIdentity;
        public PrivateFile(UnixAnalysisPrivateDirectory directory, OwnedHandle owned, bool writable, string? permissionJournalName = null)
        {
            _directory = directory; _owned = owned; _writable = writable;
            _permissionJournalName = permissionJournalName;
            _stream = owned.Handle.OpenStream(writable ? FileAccess.ReadWrite : FileAccess.Read);
        }
        public override Stream Stream => _stream;
        internal override string Identity { get { Verify(); return FileIdentity(_owned.Handle); } }
        internal override string PublishedIdentity => _publishedIdentity ?? throw Fault.New<InvalidOperationException>(Analysis2Msg.PublicationHasNotConfirmedText);
        internal override bool TryLockCapacity()
        {
            if (_writable) throw Fault.New<InvalidOperationException>(Analysis2Msg.CapacityRequiresImmutablePublishedFileText);
            _directory.Verify(); Verify();
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (Flock(_owned.Handle, 2 | 4) == 0) return true; // LOCK_EX | LOCK_NB
                int error = Marshal.GetLastPInvokeError();
                if (error == (_directory._mac ? 35 : 11)) return false;
                if (error != 4) throw Error(error, Analysis2Msg.PrivateProfileCapacityLockingUnavailableText);
            }
            throw Fault.New<IOException>(Analysis2Msg.PrivateProfileCapacityLockingRepeatedlyText);
        }
        public override void Verify()
        {
            _directory.Private(_owned.Handle, false, _writable ? _published && !_directory._mac ? 1u : 0u : 1u);
            if (_permissionJournalName is { } name) _directory.VerifyPermissionJournalName(_owned.Handle, name);
        }
        public override void Flush()
        {
            _stream.Flush(flushToDisk: true);
            if (_directory._mac && Fcntl(_owned.Handle, 51) != 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateInventoryDataDurabilityCouldNotText);
        }
        public override void PublishNew(string name)
        {
            if (!_writable || _published) throw Fault.New<InvalidOperationException>(Analysis2Msg.ThisPrivateFileCannotPublishedText);
            AnalysisPrivateNames.Entry(name); _directory.Verify(); Verify();
            if (_directory._mac)
            {
                // APFS clones the held source, atomically refusing an existing destination. No source-path rename race.
                if (CloneFileAt(_owned.Handle, _directory.Root, name, 0) != 0)
                    throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.InventoryCouldNotPublishedUnderNewText);
            }
            else
            {
                // AT_EMPTY_PATH needs a capability that ordinary analysis workers must not retain. The documented
                // procfs descriptor route names our held file, not a substitutable staging entry.
                using var proc = OpenOwned(null, "/proc", _directory.DirectoryFlags, 0);
                byte* fs = stackalloc byte[512]; new Span<byte>(fs, 512).Clear();
                if (FstatFs(proc.Handle, fs) != 0 || *(ulong*)fs != 0x9fa0) throw Fault.New<IOException>(Analysis2Msg.KernelDescriptorPublicationRouteUnavailableText);
                using var process = OpenOwned(proc.Handle, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), _directory.DirectoryFlags, 0);
                using var descriptors = OpenOwned(process.Handle, "fd", _directory.DirectoryFlags, 0);
                bool sourceHeld = false;
                try
                {
                    _owned.Handle.DangerousAddRef(ref sourceHeld);
                    if (LinkAt(descriptors.Handle, Fd(_owned.Handle).ToString(CultureInfo.InvariantCulture), _directory.Root, name, 0x400) != 0)
                        throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.InventoryCouldNotPublishedUnderNewText);
                }
                finally { if (sourceHeld) _owned.Handle.DangerousRelease(); }
            }
            _published = true;
            try
            {
                using var committed = OpenOwned(_directory.Root, name, _directory.FileFlags | 2, 0);
                _directory.Private(committed.Handle, false, 1);
                if (!_directory._mac && !Same(Stat(committed.Handle), Stat(_owned.Handle)))
                    throw Fault.New<IOException>(Analysis2Msg.NewlyPublishedPrivateInventoryChangedText);
                if (Fsync(committed.Handle) != 0 || _directory._mac && Fcntl(committed.Handle, 51) != 0)
                    throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.NewlyPublishedPrivateInventoryDurabilityCouldText);
                if (Fsync(_directory.Root) != 0) throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateInventoryDirectoryDurabilityCouldNotText);
                _directory.Verify();
                _publishedIdentity = FileIdentity(committed.Handle);
            }
            catch (Exception ex) { throw new AnalysisPublicationUncertainException(name, ex); }
        }
        public override void Dispose() { try { _stream.Dispose(); } finally { _owned.Dispose(); } }
    }

    public override void Dispose()
    {
        if (_disposed) return; _disposed = true;
        try { AnalysisNativeHandle.CloseAll(_chain.AsEnumerable().Reverse().Select(item => item.Handle)); }
        finally { _chain.Clear(); }
    }
    private static bool Same(UnixStat a, UnixStat b) => a.Device == b.Device && a.Inode == b.Inode;
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)] private static partial int Flock(SafeHandle handle, int operation);
    private static UnixStat Stat(SafeHandle handle) => UnixFiles.StatHandle(handle) ?? throw Fault.New<IOException>(Analysis2Msg.PrivateAnalysisStorageIdentityUnavailableText);
    private static int Fd(SafeHandle handle) => checked((int)handle.DangerousGetHandle());
    /// <param name="code">Read by the caller, before it names the text: the first text of a process changes the last error.</param>
    private static IOException Error(int code, LocalizedText message) => Fault.New<IOException>(message, new Win32Exception(code));

    private sealed class OwnedHandle : IDisposable
    {
        public AnalysisNativeHandle Handle { get; }
        public OwnedHandle(int fd, IDisposable reservation) { Handle = AnalysisNativeHandle.UnixFile(fd, reservation); }
        public void Dispose() => Handle.CloseChecked();
    }
    private static OwnedHandle OpenOwned(SafeHandle? parent, [Technical] string name, int flags, uint mode)
    {
        var reservation = AnalysisNativeHandles.Acquire();
        bool parentHeld = false;
        try
        {
            parent?.DangerousAddRef(ref parentHeld);
            int parentFd = parent is null ? -100 : Fd(parent);
            int fd = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && (flags & 0x200) != 0
                ? OpenAtDarwinArm64(parentFd, name, flags, 0, 0, 0, 0, 0, mode)
                : OpenAt(parentFd, name, flags, mode);
            if (fd >= 0) return new(fd, reservation);
            throw Error(Marshal.GetLastPInvokeError(), Analysis2Msg.PrivateAnalysisStorageHandleCouldNotText);
        }
        catch { reservation.Dispose(); throw; }
        finally { if (parentHeld) parent!.DangerousRelease(); }
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int fd, string name, int flags, uint mode);
    // Darwin arm64 puts the variadic mode argument on the stack, even with free argument registers.
    // Fixed P/Invoke does not express C varargs. Occupy x3..x7 so the promoted mode occupies the first
    // 8-byte stack slot, as required by Apple's published ABI. A register-mode call can create with mode 0000.
    // https://developer.apple.com/documentation/xcode/writing-arm64-code-for-apple-platforms
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtDarwinArm64(int fd, string name, int flags, int unused3, int unused4, int unused5, int unused6, int unused7, ulong mode);
    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAt(SafeHandle fd, string name, uint mode);
    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)] private static partial nint FdOpenDir(int fd);
    [LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)] private static partial nint ReadDir(SafeHandle stream);
    [LibraryImport("libc", EntryPoint = "readdir$INODE64", SetLastError = true)] private static partial nint ReadDirMac(SafeHandle stream);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAt(SafeHandle fd, string name, int flags);
    [LibraryImport("libc", EntryPoint = "linkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinkAt(SafeHandle oldFd, string oldName, SafeHandle newFd, string newName, int flags);
    [LibraryImport("libc", EntryPoint = "fclonefileat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int CloneFileAt(SafeHandle sourceFd, SafeHandle targetFd, string name, int flags);
    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)] private static partial int FstatFs(SafeHandle fd, byte* buffer);
    [LibraryImport("libc", EntryPoint = "fstatfs$INODE64", SetLastError = true)] private static partial int FstatFsMac64(SafeHandle fd, byte* buffer);
    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)] private static partial int Fsync(SafeHandle fd);
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static partial int Fcntl(SafeHandle fd, int command);
    [LibraryImport("libc", EntryPoint = "geteuid")] private static partial uint GetEuid();
    [LibraryImport("libc", EntryPoint = "filesec_init", SetLastError = true)] private static partial nint FileSecInit();
    [LibraryImport("libc", EntryPoint = "filesec_free")] private static partial void FileSecFree(nint security);
    [LibraryImport("libc", EntryPoint = "filesec_query_property", SetLastError = true)] private static partial int FileSecQuery(nint security, int property, out int present);
    [LibraryImport("libc", EntryPoint = "filesec_get_property", SetLastError = true)] private static partial int FileSecGetAcl(nint security, int property, out nint acl);
    [LibraryImport("libc", EntryPoint = "fstatx_np", SetLastError = true)] private static partial int FstatX(SafeHandle fd, byte* buffer, nint security);
    [LibraryImport("libc", EntryPoint = "fstatx_np$INODE64", SetLastError = true)] private static partial int FstatXMac64(SafeHandle fd, byte* buffer, nint security);
    [LibraryImport("libc", EntryPoint = "acl_get_entry", SetLastError = true)] private static partial int AclGetEntry(nint acl, int entryId, out nint entry);
    [LibraryImport("libc", EntryPoint = "acl_valid", SetLastError = true)] private static partial int AclValid(nint acl);
    [LibraryImport("libc", EntryPoint = "acl_free")] private static partial int AclFree(nint acl);
}
