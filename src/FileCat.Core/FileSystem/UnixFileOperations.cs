using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using FileCat.Core.Edit;

namespace FileCat.Core.FileSystem;

/// <summary>
/// Linux and macOS (P9): where a file came from travels in extended attributes, as Mark-of-the-Web does on Windows. On
/// macOS that is <c>com.apple.quarantine</c>, which makes Gatekeeper check a downloaded program before it first runs; on
/// Linux it is freedesktop's <c>user.xdg.origin.url</c>, which file managers show. Inside FileCat a mark is
/// Zone.Identifier-style text, so the job engine carries it the same way on every platform.
/// </summary>
public class UnixFileOperations : PortableFileOperations, IStrictNoReplaceFileOperations
{
    public const string QuarantineAttribute = "com.apple.quarantine";
    public const string OriginAttribute = "user.xdg.origin.url";

    public override bool CanRetainRenameTarget(string destination) => true;

    /// <summary>Where an item's trash is; tests point it at a private trash folder.</summary>
    internal Func<string, UnixTrash.Location?> TrashFor { get; init; } = UnixTrash.For;

    public override RecycleClassification ClassifyRecycle(string path, long size) =>
        TrashFor(path) is null ? RecycleClassification.NoRecycleBin : RecycleClassification.Recyclable;

    public override BoundDeletion? DeleteIdentifiedFile(string path, string expectedIdentity, CancellationToken ct) =>
        UnixIdentifiedRemoval.Supported ? UnixIdentifiedRemoval.DeleteFile(path, expectedIdentity, ct) : null;

    public override BoundTreeDeletion? DeleteIdentifiedTree(string path, string expectedIdentity, Action checkpoint,
        Func<string, bool>? deleteReadOnly, CancellationToken ct) =>
        UnixIdentifiedRemoval.Supported
            ? UnixIdentifiedRemoval.DeleteTree(path, expectedIdentity, checkpoint, deleteReadOnly, ct) : null;

    public override BoundMove? MoveIdentified(string source, string destination, string expectedIdentity, CancellationToken ct) =>
        UnixIdentifiedRemoval.Supported ? UnixIdentifiedRemoval.MoveIdentified(source, destination, expectedIdentity, ct) : null;

    public override BoundMove? MoveIdentifiedReviewed(string source, string destination, string expectedIdentity,
        string sourceParentIdentity, string destinationParentIdentity, CancellationToken ct,
        ReviewedMoveContent? content = null) =>
        UnixIdentifiedRemoval.Supported
            ? UnixIdentifiedRemoval.MoveIdentified(source, destination, expectedIdentity, ct,
                sourceParentIdentity, destinationParentIdentity)
            : null;

    public override IReadOnlyList<RecycleResult>? RecycleIdentified(IReadOnlyList<(string Path, string Identity)> items,
        Action<string>? itemStarted, CancellationToken ct)
    {
        if (!UnixIdentifiedRemoval.Supported) return null;
        var results = new List<RecycleResult>(items.Count);
        foreach (var (path, identity) in items)
        {
            if (ct.IsCancellationRequested)
            {
                results.Add(new RecycleResult(path, RecycleOutcome.NotAttempted));
                continue;
            }
            itemStarted?.Invoke(path);
            results.Add(TrashFor(path) is { } trash
                ? UnixIdentifiedRemoval.Trash(path, identity, trash, ct)
                : new RecycleResult(path, RecycleOutcome.Aborted, null, "No trash is available for this location."));
        }
        return results;
    }

    public override RecycleResult? RecycleIdentifiedAs(string path, string identity, string recordAs, CancellationToken ct)
    {
        if (!UnixIdentifiedRemoval.Supported) return null;
        return TrashFor(path) is { } trash
            ? UnixIdentifiedRemoval.Trash(path, identity, trash, ct, recordAs)
            : new RecycleResult(path, RecycleOutcome.Aborted, null, "No trash is available for this location.");
    }

    public override void MoveToFreeName(string source, string destination)
    {
        PathUtil.RefuseAmbiguousUnixName(source);
        PathUtil.RefuseAmbiguousUnixName(destination);
        int errno = UnixRename.NoReplace(source, destination);
        if (errno != 0) throw UnixRename.Failure(errno, source, destination);
    }

    void IStrictNoReplaceFileOperations.MoveStrictNoReplace(string source, string destination)
    {
        PathUtil.RefuseAmbiguousUnixName(source);
        PathUtil.RefuseAmbiguousUnixName(destination);
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(source)), Path.GetDirectoryName(Path.GetFullPath(destination)),
            StringComparison.Ordinal)) throw new IOException("The saved copy must be published from its destination folder.");
        int errno = UnixRename.NoReplace(source, destination);
        if (errno == 0) return;
        if (errno == 17)
            throw new IOException("Choose a new file name for the edited copy. FileCat needs a destination it can create without replacing another file.");
        if (UnixRename.Unsupported(errno))
            throw new NotSupportedException("This location cannot save the edited copy without risking replacement of an existing file. Choose a different location.");
        throw UnixRename.Failure(errno, source, destination);
    }

    /// <summary>
    /// A rename, never a copy: .NET's File.Move copies and deletes when a rename crosses file systems (btrfs subvolumes,
    /// bind mounts, overlays), unguarded, which the job engine then does itself, verified and journaled. Without
    /// replacing, the new name is claimed atomically (renameat2 with RENAME_NOREPLACE on Linux, renamex_np with
    /// RENAME_EXCL on macOS), so an item that appears there meanwhile is never overwritten. File systems that take no
    /// rename flags (NFS, 9p, FUSE without rename2) claim it with a hard link instead (UnixRename.NoReplaceWithoutFlags).
    /// </summary>
    public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
    {
        PathUtil.RefuseAmbiguousUnixName(source);
        PathUtil.RefuseAmbiguousUnixName(destination);
        if (replaceExisting && Directory.Exists(source) && new DirectoryInfo(source).LinkTarget is null)
            throw new IOException("Directories are merged item by item, never replaced wholesale.");
        if (!replaceExisting)
        {
            int errno = ClaimName(source, destination);
            if (errno == 17 && IsOtherSpelling(source, destination)) errno = NewSpelling(source, destination);
            if (errno != 0) throw UnixRename.Failure(errno, source, destination);
            return;
        }
        int error = UnixRename.Replace(source, destination);
        if (error != 0) throw UnixRename.Failure(error, source, destination);
    }

    private static int ClaimName(string source, string destination)
    {
        int errno = UnixRename.NoReplace(source, destination);
        return UnixRename.Unsupported(errno) ? UnixRename.NoReplaceWithoutFlags(source, destination) : errno;
    }

    // The destination is the source itself spelled another way (letter case, or Unicode normalization) on a file system
    // that ignores the difference: FAT, exFAT, macOS's default APFS.
    private static bool IsOtherSpelling(string source, string destination) =>
        string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.Ordinal)
        && string.Equals(Path.GetFileName(source).Normalize(), Path.GetFileName(destination).Normalize(), StringComparison.OrdinalIgnoreCase)
        && UnixFiles.Stat(source) is { } from && UnixFiles.Stat(destination) is { } to && from.Device == to.Device && from.Inode == to.Inode;

    // A plain rename would not respell the item: Linux takes two names of one item as nothing to do. So it goes through a
    // temporary name, each step claiming its name without replacing, and back if its new name was taken meanwhile.
    private static int NewSpelling(string source, string destination)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(destination) ?? ".", "." + Guid.NewGuid().ToString("N") + ".filecat-rename");
        int errno = ClaimName(source, temporary);
        if (errno != 0) return errno;
        errno = ClaimName(temporary, destination);
        if (errno != 0 && ClaimName(temporary, source) != 0)
            throw new IOException($"\"{Path.GetFileName(destination)}\" was taken while \"{Path.GetFileName(source)}\" was being renamed to it; "
                + $"the item is now named \"{Path.GetFileName(temporary)}\".", errno);
        return errno;
    }

    public override string? ReadOriginMark(string path)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        if (OperatingSystem.IsMacOS())
            return Xattr.Get(path, QuarantineAttribute) is { Length: > 0 } q ? $"[ZoneTransfer]\r\nZoneId=3\r\nQuarantine={q}\r\n" : null;
        if (OperatingSystem.IsLinux())
            return Xattr.Get(path, OriginAttribute) is { Length: > 0 } url ? $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n" : null;
        return null;
    }

    /// <summary>Read a Linux origin mark from the already held source file.</summary>
    internal static string? ReadLinuxOriginMark(SafeFileHandle file) =>
        Xattr.Get(file, OriginAttribute) is { Length: > 0 } url
            ? $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n" : null;

    /// <summary>Write a Linux origin mark to an unnamed output stage.</summary>
    internal static bool WriteLinuxOriginMark(SafeFileHandle file, string mark)
    {
        var (zone, hostUrl, _) = Parse(mark);
        if (zone < 3) return true;
        return !string.IsNullOrWhiteSpace(hostUrl) && Xattr.WriteReadable(file, OriginAttribute, hostUrl);
    }

    public override bool WriteOriginMark(string path, string mark)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        var (zone, hostUrl, quarantine) = Parse(mark);
        // Only content from the internet (zone 3) or an untrusted zone (4) is marked, as on Windows.
        if (zone < 3 && quarantine is null) return true;
        if (OperatingSystem.IsMacOS())
        {
            // flags;hex time;agent;event id — 0081 as browsers write for downloads.
            string value = string.IsNullOrWhiteSpace(quarantine)
                ? $"0081;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x8};FileCat;" : quarantine;
            return Xattr.WriteReadable(path, QuarantineAttribute, value);
        }
        if (OperatingSystem.IsLinux())
            // Linux only has an origin-URL xattr here. A zone-only Internet mark has no value to
            // write, so reporting success would hand out an unmarked copy as if it were safe.
            return !string.IsNullOrWhiteSpace(hostUrl) && Xattr.WriteReadable(path, OriginAttribute, hostUrl);
        return false;
    }

    internal static (int Zone, string? HostUrl, string? Quarantine) Parse(string mark)
    {
        int zone = 0;
        string? host = null, quarantine = null;
        foreach (var raw in mark.Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq], value = line[(eq + 1)..];
            if (key.Equals("ZoneId", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out zone);
            else if (key.Equals("HostUrl", StringComparison.OrdinalIgnoreCase)) host = value;
            else if (key.Equals("Quarantine", StringComparison.OrdinalIgnoreCase)) quarantine = value;
        }
        return (zone, host, quarantine);
    }
}

/// <summary>Extended attributes through libc, never following a link (a link carries no mark of its own).</summary>
internal static partial class Xattr
{
    private const int MacNoFollow = 0x0001;
    internal const int MaxValueBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static IOException ReadFailure(string name, int error) =>
        new($"The origin attribute '{name}' could not be read (errno {error}).");

    private static bool MissingAttribute(int error) =>
        OperatingSystem.IsMacOS() ? error == 93 /* ENOATTR */ : error == 61 /* ENODATA */;

    public static string? Get(string path, string name)
    {
        try
        {
            nint size = OperatingSystem.IsMacOS() ? MacGet(path, name, null, 0, 0, MacNoFollow) : LinuxGet(path, name, null, 0);
            if (size < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (MissingAttribute(error)) return null;
                throw ReadFailure(name, error);
            }
            if (size == 0 || size > MaxValueBytes)
                throw new IOException($"The origin attribute '{name}' is empty or exceeds {MaxValueBytes} bytes.");
            var buffer = new byte[size];
            nint read = OperatingSystem.IsMacOS() ? MacGet(path, name, buffer, size, 0, MacNoFollow) : LinuxGet(path, name, buffer, size);
            if (read < 0) throw ReadFailure(name, Marshal.GetLastPInvokeError());
            if (read != size) throw new IOException($"The origin attribute '{name}' changed while it was read.");
            string value;
            try { value = StrictUtf8.GetString(buffer).TrimEnd('\0'); }
            catch (DecoderFallbackException ex) { throw new IOException($"The origin attribute '{name}' is not valid UTF-8.", ex); }
            if (value.Length == 0) throw new IOException($"The origin attribute '{name}' is empty.");
            return value;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        { throw new IOException($"The origin attribute '{name}' cannot be read on this system.", ex); }
    }

    public static bool WriteReadable(string path, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || StrictUtf8.GetByteCount(value) > MaxValueBytes) return false;
        return Set(path, name, value) && string.Equals(Get(path, name), value, StringComparison.Ordinal);
    }

    /// <summary>Read the value through the source file held by a reviewed Linux copy.</summary>
    public static string? Get(SafeFileHandle file, string name)
    {
        int descriptor = checked((int)file.DangerousGetHandle());
        nint size = LinuxFGet(descriptor, name, null, 0);
        if (size < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (MissingAttribute(error)) return null;
            throw ReadFailure(name, error);
        }
        if (size == 0 || size > MaxValueBytes)
            throw new IOException($"The origin attribute '{name}' is empty or exceeds {MaxValueBytes} bytes.");
        var buffer = new byte[size];
        nint read = LinuxFGet(descriptor, name, buffer, size);
        if (read < 0) throw ReadFailure(name, Marshal.GetLastPInvokeError());
        if (read != size) throw new IOException($"The origin attribute '{name}' changed while it was read.");
        try
        {
            var value = StrictUtf8.GetString(buffer).TrimEnd('\0');
            return value.Length > 0 ? value : throw new IOException($"The origin attribute '{name}' is empty.");
        }
        catch (DecoderFallbackException error)
        {
            throw new IOException($"The origin attribute '{name}' is not valid UTF-8.", error);
        }
    }

    public static bool WriteReadable(SafeFileHandle file, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || StrictUtf8.GetByteCount(value) > MaxValueBytes) return false;
        var bytes = StrictUtf8.GetBytes(value);
        int descriptor = checked((int)file.DangerousGetHandle());
        return LinuxFSet(descriptor, name, bytes, bytes.Length, 0) == 0 &&
            string.Equals(Get(file, name), value, StringComparison.Ordinal);
    }

    public static bool Set(string path, string name, string value)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            int result = OperatingSystem.IsMacOS() ? MacSet(path, name, bytes, bytes.Length, 0, MacNoFollow) : LinuxSet(path, name, bytes, bytes.Length, 0);
            return result == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    [LibraryImport("libc", EntryPoint = "getxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint MacGet(string path, string name, byte[]? value, nint size, uint position, int options);

    [LibraryImport("libc", EntryPoint = "setxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacSet(string path, string name, byte[] value, nint size, uint position, int options);

    [LibraryImport("libc", EntryPoint = "lgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxGet(string path, string name, byte[]? value, nint size);

    [LibraryImport("libc", EntryPoint = "lsetxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxSet(string path, string name, byte[] value, nint size, int flags);

    [LibraryImport("libc", EntryPoint = "fgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxFGet(int descriptor, string name, byte[]? value, nint size);

    [LibraryImport("libc", EntryPoint = "fsetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinuxFSet(int descriptor, string name, byte[] value, nint size, int flags);
}
