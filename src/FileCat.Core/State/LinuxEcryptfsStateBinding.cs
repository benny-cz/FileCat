using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Records;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// Pins the ecryptfs mount root and its local lower directory for one state writer. ecryptfs reports the
/// lower root's inode and filesystem ID through its upper root, but not its device number. A source pathname
/// by itself is insufficient: the kernel keeps the old lower object when that name is rebound.
/// </summary>
internal sealed partial class LinuxEcryptfsStateBinding : IDisposable
{
    private const ulong EcryptfsMagic = 0xf15f;
    private readonly string _mountPoint;
    private readonly string _source;
    private readonly string? _sourceLinkPath;
    private readonly FileIdentity? _sourceLinkIdentity;
    private readonly ulong? _sourceLinkMountId;
    private readonly ulong _upperMountId;
    private readonly ulong _lowerMountId;
    private readonly FileIdentity _upperIdentity;
    private readonly FileIdentity _lowerIdentity;
    private readonly ulong _filesystemId;
    private readonly string _upperMountRecord;
    private readonly string _lowerMountRecord;
    private readonly SafeFileHandle _upper;
    private readonly SafeFileHandle _lower;
    private readonly SafeFileHandle? _sourceLink;

    private LinuxEcryptfsStateBinding(string mountPoint, string source, string? sourceLinkPath,
        FileIdentity? sourceLinkIdentity, ulong? sourceLinkMountId, ulong upperMountId, ulong lowerMountId,
        FileIdentity upperIdentity, FileIdentity lowerIdentity, ulong filesystemId, string upperMountRecord,
        string lowerMountRecord, SafeFileHandle upper, SafeFileHandle lower, SafeFileHandle? sourceLink)
    {
        _mountPoint = mountPoint;
        _source = source;
        _sourceLinkPath = sourceLinkPath;
        _sourceLinkIdentity = sourceLinkIdentity;
        _sourceLinkMountId = sourceLinkMountId;
        _upperMountId = upperMountId;
        _lowerMountId = lowerMountId;
        _upperIdentity = upperIdentity;
        _lowerIdentity = lowerIdentity;
        _filesystemId = filesystemId;
        _upperMountRecord = upperMountRecord;
        _lowerMountRecord = lowerMountRecord;
        _upper = upper;
        _lower = lower;
        _sourceLink = sourceLink;
    }

    internal static LinuxEcryptfsStateBinding? TryOpen(string stateDirectory)
    {
        if (!OperatingSystem.IsLinux() || !HasMagic(stateDirectory, EcryptfsMagic)) return null;
        using var state = OpenAbsoluteDirectory(stateDirectory);
        ulong upperMountId = UnixFiles.LinuxMountId(state) ?? throw Unavailable();
        (string upperRecord, var upperMount) = ReadMount(upperMountId);
        if (upperMount is null || upperMount.Type != "ecryptfs" || upperMount.Root != "/" ||
            !IsUnderMount(stateDirectory, upperMount.MountPoint) || !Path.IsPathFullyQualified(upperMount.Source) ||
            PathUtil.HasAmbiguousUnixName(upperMount.Source))
            throw Unavailable();

        SafeFileHandle? upper = null, lower = null, sourceLink = null;
        try
        {
            upper = OpenAbsoluteDirectory(upperMount.MountPoint);
            var source = OpenLowerSource(upperMount.Source);
            lower = source.Lower;
            sourceLink = source.Link;
            UnixStat upperFacts = UnixFiles.Stat(upper) is { IsDirectory: true, IsLink: false } u ? u : throw Unavailable();
            UnixStat lowerFacts = UnixFiles.Stat(lower) is { IsDirectory: true, IsLink: false } l ? l : throw Unavailable();
            ulong lowerMountId = UnixFiles.LinuxMountId(lower) ?? throw Unavailable();
            (string lowerRecord, var lowerMount) = ReadMount(lowerMountId);
            if (UnixFiles.LinuxMountId(upper) != upperMountId ||
                UnixFiles.Stat(state) is not { IsDirectory: true, IsLink: false } ||
                lowerMount is null || !IsLocalLower(lower, lowerMount.Type) ||
                lowerFacts.Owner != GetEffectiveUserId() || (lowerFacts.Mode & 0x3f) != 0 ||
                upperFacts.Inode != lowerFacts.Inode ||
                !TryFilesystemId(upper, EcryptfsMagic, out ulong upperFsid) ||
                upperFsid == 0 || !TryFilesystemId(lower, null, out ulong lowerFsid) ||
                upperFsid != lowerFsid)
                throw Unavailable();

            var binding = new LinuxEcryptfsStateBinding(upperMount.MountPoint, source.Path,
                sourceLink is null ? null : upperMount.Source, source.LinkIdentity, source.LinkMountId,
                upperMountId, lowerMountId, upperFacts.Identity, lowerFacts.Identity, upperFsid,
                upperRecord, lowerRecord, upper, lower, sourceLink);
            upper = lower = sourceLink = null;
            try { binding.Verify(stateDirectory); return binding; }
            catch { binding.Dispose(); throw; }
        }
        finally { upper?.Dispose(); lower?.Dispose(); sourceLink?.Dispose(); }
    }

    internal void Verify(params string[] stateDirectories)
    {
        UnixStat lowerFacts = UnixFiles.Stat(_lower) is { IsDirectory: true, IsLink: false } heldLower
            ? heldLower : throw Unavailable();
        if (lowerFacts.Owner != GetEffectiveUserId() || (lowerFacts.Mode & 0x3f) != 0)
            throw Unavailable();
        if (UnixFiles.Stat(_upper)?.Identity != _upperIdentity || UnixFiles.LinuxMountId(_upper) != _upperMountId ||
            lowerFacts.Identity != _lowerIdentity || UnixFiles.LinuxMountId(_lower) != _lowerMountId ||
            !TryFilesystemId(_upper, EcryptfsMagic, out ulong upperFsid) || upperFsid != _filesystemId ||
            !TryFilesystemId(_lower, null, out ulong lowerFsid) || lowerFsid != _filesystemId ||
            ReadMount(_upperMountId).Record != _upperMountRecord ||
            ReadMount(_lowerMountId).Record != _lowerMountRecord)
            throw Unavailable();

        using var namedUpper = OpenAbsoluteDirectory(_mountPoint);
        using var namedLower = OpenAbsoluteDirectory(_source);
        UnixStat namedLowerFacts = UnixFiles.Stat(namedLower) is { IsDirectory: true, IsLink: false } named
            ? named : throw Unavailable();
        if (UnixFiles.Stat(namedUpper)?.Identity != _upperIdentity ||
            UnixFiles.LinuxMountId(namedUpper) != _upperMountId ||
            namedLowerFacts.Identity != _lowerIdentity || namedLowerFacts.Owner != lowerFacts.Owner ||
            (namedLowerFacts.Mode & 0x3f) != 0 ||
            UnixFiles.LinuxMountId(namedLower) != _lowerMountId)
            throw Unavailable();

        if (_sourceLink is not null)
        {
            using var namedLink = OpenSourceEntry(_sourceLinkPath!);
            UnixStat heldLink = UnixFiles.Stat(_sourceLink) is { IsLink: true } held
                ? held : throw Unavailable();
            UnixStat currentLink = UnixFiles.Stat(namedLink) is { IsLink: true } current
                ? current : throw Unavailable();
            if (heldLink.Identity != _sourceLinkIdentity || currentLink.Identity != _sourceLinkIdentity ||
                heldLink.Owner != GetEffectiveUserId() || currentLink.Owner != heldLink.Owner ||
                UnixFiles.LinuxMountId(_sourceLink) != _sourceLinkMountId ||
                UnixFiles.LinuxMountId(namedLink) != _sourceLinkMountId ||
                ReadHeldLink(_sourceLink) != _source || ReadHeldLink(namedLink) != _source)
                throw Unavailable();
        }

        foreach (string path in stateDirectories)
        {
            if (!IsUnderMount(path, _mountPoint)) throw Unavailable();
            using var state = OpenAbsoluteDirectory(path);
            if (UnixFiles.LinuxMountId(state) != _upperMountId ||
                UnixFiles.Stat(state) is not { IsDirectory: true, IsLink: false })
                throw Unavailable();
        }
    }

    public void Dispose()
    {
        _upper.Dispose();
        _lower.Dispose();
        _sourceLink?.Dispose();
    }

    internal static bool IsEcryptfs(string path) => OperatingSystem.IsLinux() && HasMagic(path, EcryptfsMagic);

    private static bool IsLocalLower(SafeFileHandle lower, string type) =>
        type is "ext4" or "xfs" or "btrfs" or "tmpfs" && WorkspaceAutosaveSlot.IsLocalLinuxVolume(lower);

    private static (string Record, UnixFileRecords.LinuxMount? Mount) ReadMount(ulong id)
    {
        try
        {
            string wanted = id.ToString(CultureInfo.InvariantCulture);
            foreach (string line in File.ReadLines("/proc/self/mountinfo"))
            {
                string[] fields = line.Split(' ');
                if (fields[0] == wanted)
                    return (line, UnixFileRecords.ParseLinuxMount(fields));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        throw Unavailable();
    }

    private static bool IsUnderMount(string path, string mountPoint) =>
        Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path &&
        (path == mountPoint || path.StartsWith(mountPoint.TrimEnd('/') + "/", StringComparison.Ordinal));

    // A standard encrypted home mounts a final-component .Private symlink. Pin that link itself with
    // O_PATH|O_NOFOLLOW, resolve only its absolute target through no-follow components, and retain both
    // handles. The upper/lower inode and filesystem-ID check below is still the admission decision.
    internal static (SafeFileHandle Lower, string Path, SafeFileHandle? Link,
        FileIdentity? LinkIdentity, ulong? LinkMountId) OpenLowerSource(string source)
    {
        SafeFileHandle? entry = OpenSourceEntry(source);
        try
        {
            UnixStat facts = UnixFiles.Stat(entry) ?? throw Unavailable();
            if (facts.IsDirectory && !facts.IsLink)
            {
                var lower = entry;
                entry = null;
                return (lower, source, null, null, null);
            }
            if (!facts.IsLink || facts.Owner != GetEffectiveUserId()) throw Unavailable();
            ulong mountId = UnixFiles.LinuxMountId(entry) ?? throw Unavailable();
            string target = ReadHeldLink(entry);
            SafeFileHandle lowerTarget = OpenAbsoluteDirectory(target);
            var link = entry;
            entry = null;
            return (lowerTarget, target, link, facts.Identity, mountId);
        }
        finally { entry?.Dispose(); }
    }

    private static SafeFileHandle OpenSourceEntry(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            PathUtil.HasAmbiguousUnixName(path)) throw Unavailable();
        string? parentPath = Path.GetDirectoryName(path);
        string leaf = Path.GetFileName(path);
        if (parentPath is null || leaf.Length == 0 || leaf is "." or "..") throw Unavailable();
        using var parent = OpenAbsoluteDirectory(parentPath);
        int flags = 0x200000 /* O_PATH */ | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec;
        int fd = OpenAt(checked((int)parent.DangerousGetHandle()), leaf, flags);
        if (fd < 0) throw Unavailable();
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private static unsafe string ReadHeldLink(SafeFileHandle link)
    {
        const int limit = 4096;
        byte* buffer = stackalloc byte[limit];
        nint count = ReadLinkAt(checked((int)link.DangerousGetHandle()), "", buffer, limit);
        if (count <= 0 || count >= limit) throw Unavailable();
        string target;
        try { target = new UTF8Encoding(false, true).GetString(new ReadOnlySpan<byte>(buffer, (int)count)); }
        catch (DecoderFallbackException) { throw Unavailable(); }
        if (!Path.IsPathFullyQualified(target) || Path.GetFullPath(target) != target ||
            PathUtil.HasAmbiguousUnixName(target)) throw Unavailable();
        return target;
    }

    private static SafeFileHandle OpenAbsoluteDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            PathUtil.HasAmbiguousUnixName(path)) throw Unavailable();
        int flags = 0x200000 /* O_PATH */ | LinuxOpenFlags.Current.Directory |
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec;
        int root = Open("/", flags);
        if (root < 0) throw Unavailable();
        var held = new SafeFileHandle(root, ownsHandle: true);
        try
        {
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or "..") throw Unavailable();
                int child = OpenAt(checked((int)held.DangerousGetHandle()), part, flags);
                if (child < 0) throw Unavailable();
                var next = new SafeFileHandle(child, ownsHandle: true);
                held.Dispose();
                held = next;
            }
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    private static unsafe bool HasMagic(string path, ulong magic)
    {
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        return StatFs(path, buffer) == 0 && *(ulong*)buffer == magic;
    }

    private static unsafe bool TryFilesystemId(SafeFileHandle handle, ulong? magic, out ulong fsid)
    {
        byte* buffer = stackalloc byte[256];
        new Span<byte>(buffer, 256).Clear();
        bool ok = FStatFs(handle, buffer) == 0 && (magic is null || *(ulong*)buffer == magic);
        fsid = ok ? *(ulong*)(buffer + 56) : 0; // Linux 64-bit struct statfs.f_fsid (two int32 values).
        return ok;
    }

    private static IOException Unavailable() =>
        new("Workspace autosave needs a verified local state volume: the ecryptfs mount and its private local lower store could not be bound.");

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string path, int flags);
    [LibraryImport("libc", EntryPoint = "readlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static unsafe partial nint ReadLinkAt(int directory, string path, byte* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "statfs", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int StatFs(string path, byte* buffer);
    [LibraryImport("libc", EntryPoint = "fstatfs")]
    private static unsafe partial int FStatFs(SafeFileHandle handle, byte* buffer);
}
