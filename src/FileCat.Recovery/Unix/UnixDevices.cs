using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.Recovery.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Recovery.Unix;

/// <summary>
/// A disk or partition on Linux or macOS read through a descriptor that can only read (D-47). It is opened directly
/// when this user may (root, Linux's disk group, a disk image the user attached on macOS); otherwise the system's own
/// authorization hands one over: UDisks2 asks polkit on Linux, authopen asks for an administrator on macOS. Nothing runs
/// with more rights than that descriptor, and there is no write member.
/// On Linux the descriptor also holds the kernel's exclusive claim on the device (O_EXCL, directly or through UDisks2's
/// flags option; terminal gate 1): the open is refused while a file system on the device is mounted or something else
/// holds it, and while the reader is open no file system on it can be mounted, so no FileCat of any version writes to it.
/// </summary>
public sealed class UnixDeviceSource : IBlockSource, IDevicePathGuard, IDeviceSelectionIdentity, IExclusiveDeviceClaim
{
    private const int MaxChunk = 4 * 1024 * 1024;
    private readonly SafeFileHandle _handle;
    private readonly UnixStat? _identity;
    private readonly int _sector;
    private readonly bool _wholeSectors;
    private readonly bool _exclusiveClaim;

    private UnixDeviceSource(SafeFileHandle handle, string description, long length, int sector, bool wholeSectors, bool exclusiveClaim)
    {
        _handle = handle;
        _identity = UnixFiles.Stat(handle);
        Description = description;
        Length = length;
        _sector = sector;
        _wholeSectors = wholeSectors;
        _exclusiveClaim = exclusiveClaim;
    }

    public string Description { get; }
    public long Length { get; }
    public string? SelectionIdentity => _identity is { Inode: > 0 } selected ? selected.Identity.ToString() : null;

    /// <inheritdoc/>
    public bool HoldsExclusiveClaim => _exclusiveClaim && !_handle.IsClosed;

    /// <summary>
    /// Opens <paramref name="device"/> for reading, asking the system when this user may not. Throws
    /// <see cref="OperationCanceledException"/> when the approval is declined or dismissed,
    /// <see cref="UnauthorizedAccessException"/> when it is refused, <see cref="NotSupportedException"/> when there
    /// is no way to ask (no UDisks2), and on Linux <see cref="DeviceInUseException"/> when the device cannot be held
    /// exclusively (mounted, or in use).
    /// </summary>
    public static UnixDeviceSource Open(string device, string description, CancellationToken ct) =>
        Open(device, description, ct, OpenHandle, exclusiveClaim: OperatingSystem.IsLinux());

    // Authorization can wait while a device disappears and another takes its path, even with the same size.
    // Bind both the received descriptor and the current path to the entry observed before asking for access.
    internal static UnixDeviceSource Open(string device, string description, CancellationToken ct,
        Func<string, CancellationToken, SafeFileHandle> openHandle, bool exclusiveClaim = false)
    {
        ct.ThrowIfCancellationRequested();
        if (UnixFiles.Stat(device, followLinks: true) is not { Inode: > 0 } selected)
            throw Fault.New<IOException>(UnixMsg.IdentityCouldNotBeVerifiedText(device));
        SafeFileHandle handle;
        try
        {
            handle = openHandle(device, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && !SameEntry(UnixFiles.Stat(device, followLinks: true), selected))
        {
            // authopen can fail to return a descriptor after approval if the selected device vanished.
            // Preserve actual cancellation, but report a changed source instead of blaming the approval.
            throw Fault.New<IOException>(UnixMsg.SelectedDeviceChangedWhileOpeningText, ex);
        }
        try
        {
            if (!SameEntry(UnixFiles.Stat(handle), selected) || !SameEntry(UnixFiles.Stat(device, followLinks: true), selected))
                throw Fault.New<IOException>(UnixMsg.SelectedDeviceChangedWhileOpeningText);
            return From(handle, device, description, exclusiveClaim: exclusiveClaim);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool SameEntry(UnixStat? actual, UnixStat selected) =>
        actual is { } entry && entry.Device == selected.Device && entry.Inode == selected.Inode;

    /// <summary>Recheck the held descriptor and current path before recovery destination admission.</summary>
    public bool IsCurrentDevicePath(string path)
    {
        if (_identity is not { Inode: > 0 } selected || _handle.IsClosed) return false;
        try
        {
            return SameEntry(UnixFiles.Stat(_handle), selected) && SameEntry(UnixFiles.Stat(path, followLinks: true), selected);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static SafeFileHandle OpenHandle(string device, CancellationToken ct) => OperatingSystem.IsLinux()
        // Linux: the exclusive claim directly, or the same claim opened by UDisks2 (flags O_EXCL|O_CLOEXEC, honoured since
        // OpenDevice first appeared in 2.7.3) and handed over; refused (DeviceInUseException) while the device is in use.
        ? OpenHandle(device, ct, static (path, _) => UnixNative.OpenLinuxExclusive(path),
            static (path, token) => UDisks.Open(path, token, exclusive: true))
        : OpenHandle(device, ct, static (path, _) => File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
            static (path, token) => OperatingSystem.IsMacOS() ? AuthOpen.Open(path, token) : UDisks.Open(path, token));

    internal static SafeFileHandle OpenHandle(string device, CancellationToken ct,
        Func<string, CancellationToken, SafeFileHandle> openDirectly, Func<string, CancellationToken, SafeFileHandle> askSystem)
    {
        try
        {
            return openDirectly(device, ct);
        }
        catch (UnauthorizedAccessException)
        {
        }
        // authopen and UDisks2 return when the person has answered the system's dialog. That wait is the person's,
        // not the drive's: it does not count toward the I/O scheduler's hang threshold (I684).
        using (DeviceIoScheduler.AwaitingUser())
            return askSystem(device, ct);
    }

    /// <summary>
    /// A source over an open descriptor (a device, or an image file standing in for one in tests). macOS's raw devices
    /// (/dev/rdisk…) read whole sectors only; Linux's block devices read any range (<paramref name="wholeSectors"/>
    /// overrides that for tests).
    /// </summary>
    internal static UnixDeviceSource From(SafeFileHandle handle, string device, string description, bool? wholeSectors = null, int? sectorSize = null,
        bool exclusiveClaim = false)
    {
        long length = UnixNative.DeviceLength(handle, out int sector);
        if (length <= 0) length = RandomAccess.GetLength(handle); // a regular file
        if (length <= 0) throw Fault.New<IOException>(UnixMsg.DeviceReportsNoSizeText(device));
        bool whole = wholeSectors ?? (OperatingSystem.IsMacOS() && Path.GetFileName(device).StartsWith("rdisk", StringComparison.Ordinal));
        return new UnixDeviceSource(handle, description, length, sectorSize ?? sector, whole, exclusiveClaim);
    }

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= Length) return 0;
        if (buffer.Length > Length - offset) buffer = buffer[..(int)(Length - offset)];
        if (!_wholeSectors)
        {
            int completed = 0;
            while (completed < buffer.Length)
            {
                int n = RandomAccess.Read(_handle, buffer[completed..], offset + completed);
                if (n == 0) throw Fault.New<IOException>(UnixMsg.SelectedDeviceEndedEarlyText);
                completed += n;
            }
            return completed;
        }
        // Whole sectors around the range, a bounded piece at a time.
        int done = 0;
        byte[] chunk = ArrayPool<byte>.Shared.Rent(MaxChunk + 2 * _sector);
        try
        {
            while (done < buffer.Length)
            {
                long at = offset + done;
                long start = at / _sector * _sector;
                int want = (int)Math.Min(buffer.Length - done, MaxChunk);
                long end = Math.Min(Length, (at + want + _sector - 1) / _sector * _sector);
                int n = RandomAccess.Read(_handle, chunk.AsSpan(0, (int)(end - start)), start);
                int usable = (int)Math.Min(want, n - (at - start));
                if (usable <= 0) throw Fault.New<IOException>(UnixMsg.SelectedDeviceEndedEarlyText);
                chunk.AsSpan((int)(at - start), usable).CopyTo(buffer[done..]);
                done += usable;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        return done;
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>Why FileCat cannot ask the system for access to a drive.</summary>
internal enum DriveAccessObstacle
{
    /// <summary>UDisks2 is not running.</summary>
    NoDiskService,
    /// <summary>UDisks2 is older than 2.7.3, the first version that hands a drive out.</summary>
    OldDiskService,
    /// <summary>There is no system bus to ask.</summary>
    NoSystemBus,
}

/// <summary>Linux: UDisks2 opens a drive for reading after polkit asks the user, and passes FileCat the descriptor.</summary>
internal static class UDisks
{
    /// <summary>
    /// OpenDevice's options: no user interaction when asked, and with <paramref name="exclusive"/> the open(2) flags
    /// O_EXCL|O_CLOEXEC, which UDisks2 passes to open() as they are (every version with OpenDevice, 2.7.3 and later).
    /// </summary>
    internal static DBusValue.Dict Options(bool interactive, bool exclusive)
    {
        var entries = new List<(string Key, DBusValue Value)>();
        // l10n: technical (the name of an option of UDisks2)
        if (!interactive) entries.Add(("auth.no_user_interaction", new DBusValue.Bool(true)));
        // l10n: technical (the name of an option of UDisks2)
        if (exclusive) entries.Add(("flags", new DBusValue.Int32(UnixNative.LinuxExclusive | UnixNative.LinuxCloseOnExec)));
        return new DBusValue.Dict(entries);
    }

    /// <summary>
    /// What UDisks2's failure to open a device means. The kernel's EBUSY for an exclusive open comes back as its
    /// strerror text in UDisks2's Error.Failed message: "Device or resource busy" in English, but in the daemon's own
    /// language elsewhere (a Czech system's udisksd says "Zařízení nebo zdroj je používán"). So any other failure of an
    /// exclusive open is checked against what visibly uses the device (<paramref name="inUse"/>, by default its mounts,
    /// holders and swap), and named as a device in use when something does.
    /// </summary>
    internal static Exception Failure(string device, string name, string message, bool exclusive, Exception inner,
        Func<string, bool>? inUse = null) => name switch
    {
        "org.freedesktop.UDisks2.Error.NotAuthorizedDismissed" => Fault.New<OperationCanceledException>(UnixMsg.ReadRequestDismissedText, inner),
        "org.freedesktop.UDisks2.Error.NotAuthorized" or "org.freedesktop.UDisks2.Error.NotAuthorizedCanObtain" =>
            Fault.New<UnauthorizedAccessException>(UnixMsg.ReadingNotAuthorizedText(device, message), inner),
        "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner" =>
            Fault.New<NotSupportedException>(UnixMsg.CannotAskForAccessText(DriveAccessObstacle.NoDiskService, device), inner),
        "org.freedesktop.DBus.Error.UnknownMethod" =>
            Fault.New<NotSupportedException>(UnixMsg.CannotAskForAccessText(DriveAccessObstacle.OldDiskService, device), inner),
        "org.freedesktop.DBus.Error.UnknownObject" => Fault.New<IOException>(UnixMsg.UDisksDoesNotKnowText(device), inner),
        _ when exclusive && (message.Contains("busy", StringComparison.OrdinalIgnoreCase) || message.Contains("EBUSY", StringComparison.Ordinal) ||
                             (inUse ?? UnixDisks.InUse)(device)) =>
            new DeviceInUseException(device, inner),
        _ when exclusive => Fault.New<IOException>(UnixMsg.UDisksDidNotOpenUnmountFirstText(device, message), inner),
        _ => Fault.New<IOException>(UnixMsg.UDisksDidNotOpenText(device, message), inner),
    };

    public static SafeFileHandle Open(string device, CancellationToken ct, bool interactive = true, bool exclusive = false)
    {
        string name = Path.GetFileName(device);
        DBusConnection bus;
        try
        {
            bus = DBusConnection.System();
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
        {
            throw Fault.New<NotSupportedException>(UnixMsg.CannotAskForAccessText(DriveAccessObstacle.NoSystemBus, device), ex);
        }
        using (bus)
        using (ct.Register(bus.Dispose))
        {
            try
            {
                var reply = bus.Call("org.freedesktop.UDisks2", "/org/freedesktop/UDisks2/block_devices/" + Escape(name), "org.freedesktop.UDisks2.Block",
                    "OpenDevice", [new DBusValue.Str("r"), Options(interactive, exclusive)], DBusConnection.AllowInteractiveAuthorization);
                int index = (int)reply.Body().UInt32();
                for (int i = 0; i < reply.Fds.Count; i++)
                    if (i != index) UnixNative.Close(reply.Fds[i]);
                if (index >= reply.Fds.Count) throw Fault.New<IOException>(UnixMsg.UDisksAnsweredWithoutDriveText);
                return new SafeFileHandle(reply.Fds[index], ownsHandle: true);
            }
            catch (DBusException ex)
            {
                throw Failure(device, ex.Name, ex.Message, exclusive, ex);
            }
            catch (Exception ex) when (ct.IsCancellationRequested && ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
                throw new OperationCanceledException(ct);
            }
        }
    }

    /// <summary>UDisks2's object path element for a kernel name: letters and digits as they are, anything else as _ and its hex code.</summary>
    internal static string Escape(string name) =>
        string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : "_" + ((int)c).ToString("x2", CultureInfo.InvariantCulture)));
}

/// <summary>macOS: authopen asks for an administrator's approval and passes FileCat a descriptor that can only read.</summary>
internal static class AuthOpen
{
    public static SafeFileHandle Open(string device, CancellationToken ct)
    {
        var (ours, theirs) = UnixNative.SocketPair();
        int pid;
        try
        {
            pid = UnixNative.Spawn("/usr/libexec/authopen", ["authopen", "-stdoutpipe", device], theirs, ours);
        }
        catch
        {
            UnixNative.Close(ours);
            throw;
        }
        finally
        {
            UnixNative.Close(theirs);
        }
        var fds = new List<int>();
        using (ct.Register(() => UnixNative.Terminate(pid)))
        {
            try
            {
                var buffer = new byte[64];
                while (fds.Count == 0 && UnixNative.Receive(ours, buffer, fds) > 0) { }
            }
            finally
            {
                UnixNative.Close(ours);
            }
            UnixNative.Wait(pid);
        }
        foreach (int extra in fds.Skip(1)) UnixNative.Close(extra);
        if (fds.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            throw Fault.New<OperationCanceledException>(UnixMsg.ReadingNotApprovedText(device));
        }
        return new SafeFileHandle(fds[0], ownsHandle: true);
    }
}

/// <summary>A disk or partition on Linux or macOS, as recovery offers it (D-47).</summary>
/// <param name="Device">The device to read (/dev/sdb; on macOS the raw /dev/rdisk4).</param>
/// <param name="Disk">The whole disk a partition belongs to; null for a whole disk.</param>
/// <param name="FileSystem">The mounted file system's type, when mounted (vfat, exfat, ntfs3; msdos on macOS).</param>
public sealed record UnixBlockDevice([Technical] string Device, long Length, string? Model, DiskBus Bus, bool Removable, [Technical] string? Disk,
    IReadOnlyList<string> MountPoints, string? FileSystem)
{
    public string Name => Path.GetFileName(Device);
    /// <summary>The system's own word for a bus that FileCat has no name for (macOS: "PCI-Express", "Apple Fabric").</summary>
    public string? SystemBusName { get; init; }
    /// <summary><see cref="Bus"/> as the disk's row shows it; empty for an unknown one.</summary>
    [DisplayText] public string BusText => Bus == DiskBus.Unknown ? SystemBusName ?? "" : Bus.DisplayName();
    /// <summary>A mounted device-mapper or RAID file system is a volume, even without a partition parent.</summary>
    public bool IsLayeredVolume { get; init; }
    /// <summary>The entry observed while building this choice, before any confirmation or authorization wait.</summary>
    public string? Identity { get; init; }
}

/// <summary>
/// The disks and partitions of a Linux or macOS computer (D-47), and which disk a folder is on, so recovery never writes
/// to the disk it reads (plan §17.2). Linux: /sys/block and /proc/self/mountinfo; macOS: diskutil.
/// </summary>
public static class UnixDisks
{
    private const int MaxToolOutputCharacters = 4 << 20;
    private const int MaxSysfsValueBytes = 4096;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnixReadOnly(string path, int flags);
    /// <summary>Mounted file systems whose deleted files a scan finds.</summary>
    [Technical]
    public static readonly string[] RecoverableTypes = ["vfat", "msdos", "exfat", "ntfs", "ntfs3", "fuseblk"];

    public static IReadOnlyList<UnixBlockDevice> List()
    {
        var devices = OperatingSystem.IsLinux() ? Linux("/sys", "/proc/self/mountinfo") : OperatingSystem.IsMacOS() ? Mac() : [];
        return devices.Select(device => device with
        {
            Identity = UnixFiles.Stat(device.Device, followLinks: true) is { Inode: > 0 } selected
                ? selected.Identity.ToString() : null,
        }).ToArray();
    }

    /// <summary>
    /// Linux: what visibly uses <paramref name="device"/> or, for a whole disk, any of its partitions: mounted file systems,
    /// swap, and devices stacked on it (device-mapper, RAID) that sysfs lists as holders. Empty when nothing is seen. Only
    /// the reason shown before the question: the exclusive open of the device itself decides (terminal gate 1).
    /// </summary>
    public static IReadOnlyList<LocalizedText> LinuxUse(UnixBlockDevice device, IReadOnlyList<UnixBlockDevice> all) =>
        LinuxUse(device, all, "/sys", "/proc/swaps");

    /// <summary>
    /// Linux: whether something visibly uses <paramref name="device"/> (<see cref="LinuxUse(UnixBlockDevice, IReadOnlyList{UnixBlockDevice})"/>).
    /// False when nothing is seen, the device is not listed, or that cannot be read; elsewhere always false.
    /// </summary>
    internal static bool InUse(string device)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            var all = List();
            return all.FirstOrDefault(entry => entry.Device == device) is { } listed && LinuxUse(listed, all).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    internal static IReadOnlyList<LocalizedText> LinuxUse(UnixBlockDevice device, IReadOnlyList<UnixBlockDevice> all, [Technical] string sys, [Technical] string swaps)
    {
        var reasons = new List<LocalizedText>();
        var members = new List<UnixBlockDevice> { device };
        if (device.Disk is null) members.AddRange(all.Where(d => d.Disk == device.Device && d.Device != device.Device));
        var swapped = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(swaps))
                foreach (string line in File.ReadLines(swaps).Skip(1))
                {
                    string first = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    if (first.StartsWith("/dev/", StringComparison.Ordinal)) swapped.Add(Path.GetFileName(RealPath(first)));
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var member in members)
        {
            foreach (string point in member.MountPoints) reasons.Add(UnixMsg.DeviceMountedAtText(member.Device, PathValue.Local(point)));
            string holders = Path.Combine(sys, "class", "block", member.Name, "holders");
            try
            {
                if (Directory.Exists(holders))
                    foreach (string holder in Directory.EnumerateFileSystemEntries(holders).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
                    {
                        string? mapped = Read(Path.Combine(sys, "class", "block", holder), "dm/name");
                        reasons.Add(string.IsNullOrEmpty(mapped) ? UnixMsg.DeviceUsedByText(member.Device, holder)
                            : UnixMsg.DeviceUsedByMappedText(member.Device, holder, mapped));
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (swapped.Contains(member.Name)) reasons.Add(UnixMsg.DeviceIsSwapSpaceText(member.Device));
        }
        return reasons;
    }

    // ---- Linux ------------------------------------------------------------------------------------------------

    /// <summary>A mounted file system: where, of what type, from which device.</summary>
    internal sealed record Mount(string MajorMinor, string Point, string Type, string Source);

    /// <summary>/proc/self/mountinfo: mount ID, parent, major:minor, root, mount point, options, optional fields, "-", type, source, options.</summary>
    internal static List<Mount> ParseMountInfo(IEnumerable<string> lines)
    {
        var mounts = new List<Mount>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            int dash = Array.IndexOf(parts, "-");
            if (parts.Length < 7 || dash < 6 || dash + 2 >= parts.Length) continue;
            mounts.Add(new Mount(parts[2], Unescape(parts[4]), parts[dash + 1], Unescape(parts[dash + 2])));
        }
        return mounts;
    }

    /// <summary>mountinfo writes spaces, tabs, newlines, and backslashes in paths as three octal digits after a backslash.</summary>
    private static string Unescape(string field)
    {
        if (!field.Contains('\\')) return field;
        var text = new System.Text.StringBuilder(field.Length);
        for (int i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && IsOctal(field, i + 1))
            {
                text.Append((char)Convert.ToInt32(field.Substring(i + 1, 3), 8)); // only ASCII characters are escaped
                i += 3;
            }
            else text.Append(field[i]);
        }
        return text.ToString();
    }

    private static bool IsOctal(string s, int at) => at + 3 <= s.Length && s.Substring(at, 3).All(c => c is >= '0' and <= '7');

    private static string? Read(string dir, [Technical] string file)
    {
        try
        {
            string path = Path.Combine(dir, file);
            if (!File.Exists(path)) return null;
            // sysfs normally yields a short value from a zero-length pseudo-file. Opening a substituted FIFO
            // normally waits for a writer, so Unix opens nonblocking and refuses a nonseekable descriptor.
            FileStream input;
            if (OperatingSystem.IsWindows())
                input = File.OpenRead(path);
            else
            {
                int nonblock = OperatingSystem.IsMacOS() ? 4 : 2048;
                int closeOnExec = OperatingSystem.IsMacOS() ? 16777216 : 524288;
                int fd = OpenUnixReadOnly(path, nonblock | closeOnExec);
                if (fd < 0) return null;
                var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
                try { input = new FileStream(handle, FileAccess.Read); }
                catch { handle.Dispose(); throw; }
            }
            using (input)
            {
                if (!input.CanSeek || input.Length > MaxSysfsValueBytes) return null;
                byte[] bytes = new byte[MaxSysfsValueBytes + 1];
                int total = 0;
                while (total < bytes.Length)
                {
                    int count = input.Read(bytes, total, bytes.Length - total);
                    if (count == 0) break;
                    total += count;
                }
                if (total > MaxSysfsValueBytes) return null;
                return Encoding.UTF8.GetString(bytes, 0, total).Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    internal static List<UnixBlockDevice> Linux([Technical] string sys, [Technical] string mountInfo)
    {
        var mounts = File.Exists(mountInfo) ? ParseMountInfo(File.ReadLines(mountInfo)) : [];
        var result = new List<UnixBlockDevice>();
        string blocks = Path.Combine(sys, "block");
        if (!Directory.Exists(blocks)) return result;
        foreach (var dir in Directory.EnumerateFileSystemEntries(blocks).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            // RAM disks, optical drives and floppies are not recovery sources here.
            if (name.StartsWith("ram", StringComparison.Ordinal) || name.StartsWith("zram", StringComparison.Ordinal) || name.StartsWith("sr", StringComparison.Ordinal) ||
                name.StartsWith("fd", StringComparison.Ordinal)) continue;
            long length = Sectors(dir);
            if (length <= 0) continue; // no medium, or an unused loop device
            bool layered = name.StartsWith("dm-", StringComparison.Ordinal) || name.StartsWith("md", StringComparison.Ordinal);
            var deviceMounts = MountsOf(mounts, dir, name).ToList();
            // A supported mounted layer is a volume. An unmounted layer remains a whole-source choice: its
            // file system (or deleted partitions) can only be determined by reading it after authorization.
            // Physical slaves remain separate choices; topology resolves them for destination write safety.
            if (layered && deviceMounts.Count > 0 && !deviceMounts.Any(m => RecoverableTypes.Contains(m.Type))) continue;
            string real = RealPath(dir);
            var bus = layered ? name.StartsWith("dm-", StringComparison.Ordinal) ? DiskBus.MappedVolume : DiskBus.RaidVolume
                : name.StartsWith("nvme", StringComparison.Ordinal) ? DiskBus.NVMe
                : name.StartsWith("mmcblk", StringComparison.Ordinal) ? DiskBus.SdCard
                : name.StartsWith("loop", StringComparison.Ordinal) ? DiskBus.LoopDevice
                : real.Contains("/usb", StringComparison.Ordinal) ? DiskBus.Usb
                : name.StartsWith("vd", StringComparison.Ordinal) || real.Contains("/virtio", StringComparison.Ordinal) ? DiskBus.Virtual
                : real.Contains("/ata", StringComparison.Ordinal) ? DiskBus.Sata : DiskBus.Unknown;
            string? model = string.Join(' ', new[] { Read(dir, "device/vendor"), Read(dir, "device/model") ?? Read(dir, "device/name") }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => string.Join(' ', s!.Split(' ', StringSplitOptions.RemoveEmptyEntries))));
            if (model.Length == 0) model = layered ? Read(dir, "dm/name") : null;
            bool removable = Read(dir, "removable") == "1";
            result.Add(new UnixBlockDevice("/dev/" + name, length, model, bus, removable, null, deviceMounts.Select(m => m.Point).ToList(),
                deviceMounts.FirstOrDefault()?.Type) { IsLayeredVolume = layered });
            if (layered) continue;
            IEnumerable<string> partitions;
            try
            {
                partitions = Directory.EnumerateDirectories(dir).Where(d => File.Exists(Path.Combine(d, "partition"))).Order(StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                partitions = [];
            }
            foreach (var part in partitions)
            {
                string partName = Path.GetFileName(part);
                var partMounts = MountsOf(mounts, part, partName).ToList();
                result.Add(new UnixBlockDevice("/dev/" + partName, Sectors(part), model, bus, removable, "/dev/" + name, partMounts.Select(m => m.Point).ToList(),
                    partMounts.FirstOrDefault()?.Type));
            }
        }
        return result;
    }

    private static long Sectors(string dir) => long.TryParse(Read(dir, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out long sectors) ? sectors * 512 : 0;

    /// <summary>Mounts of a block device: by its device numbers, or by its path (FUSE mounts such as ntfs-3g have numbers of their own).</summary>
    private static IEnumerable<Mount> MountsOf(List<Mount> mounts, string dir, string name) =>
        mounts.Where(m => m.MajorMinor == Read(dir, "dev") || m.Source == "/dev/" + name);

    private static string RealPath(string path)
    {
        try
        {
            FileSystemInfo item = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return item.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    /// <summary>File systems in memory: writing there touches no disk.</summary>
    [Technical]
    private static readonly string[] InMemory = ["tmpfs", "ramfs"];

    /// <summary>File systems a virtual machine's host shares with it: stored on the host's disks, none of this system's.</summary>
    [Technical]
    private static readonly string[] HostShares = ["9p", "virtiofs", "vboxsf", "fuse.vmhgfs-fuse"];

    /// <summary>File systems on another computer, named in the mount's source: on its disks, unless that computer is this one.</summary>
    [Technical]
    private static readonly string[] Network = ["nfs", "nfs4", "cifs", "smb3", "fuse.sshfs", "smbfs", "afpfs", "webdav"];

    /// <summary>
    /// Linux: which whole disks a device or a folder lies on, from sysfs and the mount table (tests pass their own of each,
    /// with how a folder's real path is found and which servers are this computer). Null whenever that cannot be told (no
    /// sysfs entry, a device served over the network), which never counts as another disk (release plan V09).
    /// </summary>
    internal sealed class LinuxTopology([Technical] string sys, IReadOnlyList<Mount> mounts, Func<string, string?> resolve, Func<string, bool> thisComputer)
    {
        /// <summary>A device that is read (/dev/sdb1, /dev/mapper/…): the disks it lies on.</summary>
        public IReadOnlyList<string>? DeviceDisks(string device) => BlockDisks(Path.GetFileName(RealPath(device)), written: false);

        /// <summary>
        /// A folder that is written to, placed by its real path (every link resolved) on the mount that holds it; empty when
        /// that is memory or another computer's storage. A folder under /dev (/dev/shm) is a folder like any other.
        /// </summary>
        public IReadOnlyList<string>? FolderDisks(string folder, int depth = 0)
        {
            if (depth > 8) return null;
            if (resolve(folder) is not { } full) return null;
            // The mount over a folder is the last one listed at the longest point that holds it (a later mount hides an earlier).
            var mount = mounts.Select((m, i) => (Mount: m, Order: i))
                .Where(x => full == x.Mount.Point || full.StartsWith(x.Mount.Point.TrimEnd('/') + "/", StringComparison.Ordinal))
                .OrderByDescending(x => x.Mount.Point.Length).ThenByDescending(x => x.Order).Select(x => x.Mount).FirstOrDefault();
            if (mount is null) return null;
            if (InMemory.Contains(mount.Type) || HostShares.Contains(mount.Type)) return [];
            if (Network.Contains(mount.Type)) return ServerOf(mount.Source) is { } server && !thisComputer(server) ? [] : null;
            if (mount.Type == "fuse.gvfsd-fuse") return GvfsDisks(mount.Point, full, thisComputer);
            if (mount.Type == "btrfs") return BtrfsMembers(mount, depth);
            // bcachefs names all its devices, joined by colons.
            if (mount.Source.StartsWith("/dev/", StringComparison.Ordinal))
            {
                var disks = new List<string>();
                foreach (var device in mount.Source.Split(':'))
                {
                    if (!device.StartsWith("/dev/", StringComparison.Ordinal) ||
                        BlockDisks(Path.GetFileName(RealPath(device)), written: true, depth + 1) is not { } under) return null;
                    disks.AddRange(under);
                }
                return disks.Distinct().ToList();
            }
            string byNumbers = Path.Combine(sys, "dev", "block", mount.MajorMinor);
            return Directory.Exists(byNumbers) ? BlockDisks(Path.GetFileName(RealPath(byNumbers)), written: true, depth + 1) : null;
        }

        /// <summary>
        /// A block device (sdb1, dm-0, loop0): a partition's disk, a mapped device's underlying ones. Writing to a loop
        /// device writes its backing file, so where something is written (<paramref name="written"/>) a loop device lies on
        /// itself and on that file's disks; read, it is a disk of its own (writing next to an image file never changes what
        /// the image holds, but writing into the image does).
        /// </summary>
        public IReadOnlyList<string>? BlockDisks(string name, bool written, int depth = 0)
        {
            string dir = Path.Combine(sys, "class", "block", name);
            if (depth > 8 || !Directory.Exists(dir)) return null;
            if (File.Exists(Path.Combine(dir, "partition")))
                return BlockDisks(Path.GetFileName(Path.GetDirectoryName(RealPath(dir))!), written, depth + 1);
            if (name.StartsWith("loop", StringComparison.Ordinal))
            {
                if (!written) return [name];
                // One whose file was deleted, or that has none, cannot be placed.
                string? backing = Read(dir, "loop/backing_file");
                return backing is null || !backing.StartsWith('/') || backing.EndsWith(" (deleted)", StringComparison.Ordinal) ||
                       FolderDisks(backing, depth + 1) is not { } file ? null : [name, .. file];
            }
            // Userspace/network exports (qemu-nbd, Ceph) do not expose their backing disks here. A local server may
            // export a device that also holds FileCat's write folders, so a source is unknown just like a write.
            if (name.StartsWith("nbd", StringComparison.Ordinal) || name.StartsWith("rbd", StringComparison.Ordinal)) return null;
            string slaves = Path.Combine(dir, "slaves");
            // An unavailable dependency directory is incomplete topology, not proof of an independent leaf.
            // It can disappear while a mapped device is being removed; unknown must never establish another disk.
            if (!Directory.Exists(slaves)) return null;
            var members = Directory.EnumerateFileSystemEntries(slaves).Select(Path.GetFileName).OfType<string>().ToList();
            if (members.Count == 0) return [name];
            var disks = new List<string>();
            foreach (var member in members)
            {
                if (BlockDisks(member, written, depth + 1) is not { } under) return null;
                disks.AddRange(under);
            }
            return disks.Distinct().ToList();
        }

        /// <summary>A btrfs file system's disks: every device it spans (sysfs lists them by its id), not only the one mounted.</summary>
        private IReadOnlyList<string>? BtrfsMembers(Mount mount, int depth)
        {
            string root = Path.Combine(sys, "fs", "btrfs");
            if (!mount.Source.StartsWith("/dev/", StringComparison.Ordinal) || !Directory.Exists(root)) return null;
            string name = Path.GetFileName(RealPath(mount.Source));
            foreach (var fs in Directory.EnumerateDirectories(root))
            {
                string devices = Path.Combine(fs, "devices");
                if (!Directory.Exists(devices) || !Directory.EnumerateFileSystemEntries(devices).Any(d => Path.GetFileName(d) == name)) continue;
                var disks = new List<string>();
                foreach (var device in Directory.EnumerateFileSystemEntries(devices))
                {
                    if (BlockDisks(Path.GetFileName(device), written: true, depth + 1) is not { } under) return null;
                    disks.AddRange(under);
                }
                return disks.Distinct().ToList();
            }
            return null;
        }
    }

    /// <summary>
    /// GVFS's folders (/run/user/ID/gvfs/smb-share:server=…,share=…): another computer's storage when the folder names a
    /// server that is not this one; unknown for everything else GVFS serves (archives, which are local files; trash).
    /// </summary>
    private static IReadOnlyList<string>? GvfsDisks(string point, string full, Func<string, bool> thisComputer)
    {
        if (full.Length <= point.TrimEnd('/').Length + 1) return null;
        string first = full[(point.TrimEnd('/').Length + 1)..].Split('/')[0];
        int colon = first.IndexOf(':');
        if (colon < 0) return null;
        string scheme = first[..colon];
        if (scheme is not ("smb-share" or "sftp" or "ftp" or "ftps" or "dav" or "davs" or "afp-volume" or "nfs" or "mtp" or "gphoto2" or "afc")) return null;
        // A phone or a camera is a device of its own.
        if (scheme is "mtp" or "gphoto2" or "afc") return [];
        foreach (var setting in first[(colon + 1)..].Split(','))
            if (setting.StartsWith("server=", StringComparison.Ordinal) || setting.StartsWith("host=", StringComparison.Ordinal))
            {
                string server = Uri.UnescapeDataString(setting[(setting.IndexOf('=') + 1)..]);
                return thisComputer(server) ? null : [];
            }
        return null;
    }

    /// <summary>The server a network mount's source names: //server/share, server:/export, [v6]:/export, user@server:path, a URL.</summary>
    internal static string? ServerOf(string source)
    {
        string s = source;
        if (Uri.TryCreate(s, UriKind.Absolute, out var url) && url.Scheme is "http" or "https") return url.Host;
        if (s.StartsWith("//", StringComparison.Ordinal))
        {
            s = s[2..];
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s[..slash];
            int at = s.LastIndexOf('@');
            return at >= 0 ? s[(at + 1)..] : s;
        }
        int user = s.IndexOf('@');
        if (user >= 0 && user < s.IndexOf(':')) s = s[(user + 1)..];
        if (s.StartsWith('['))
        {
            int close = s.IndexOf(']');
            return close > 1 ? s[1..close] : null;
        }
        int separator = s.IndexOf(':');
        return separator > 0 ? s[..separator] : null;
    }

    /// <summary>A folder's real path: the nearest part of it that exists with every link resolved, then the rest as written.</summary>
    internal static string? ResolveExisting(string path)
    {
        string full = Path.GetFullPath(path);
        var rest = new Stack<string>();
        string? at = full;
        while (at is not null)
        {
            if (Directory.Exists(at) || File.Exists(at))
            {
                if (UnixFiles.RealPath(at) is not { } real) return null;
                foreach (var part in rest) real = Path.Combine(real, part);
                return real;
            }
            rest.Push(Path.GetFileName(at));
            at = Path.GetDirectoryName(at);
        }
        return null;
    }

    /// <summary>The whole disks a device that is read lies on (sdb; disk0 on macOS); null when unknown.</summary>
    public static IReadOnlyList<string>? DeviceDisks(string device) => Guarded(() =>
        OperatingSystem.IsLinux() ? new LinuxTopology("/sys", [], ResolveExisting, ThisComputerLookup).DeviceDisks(device)
        : OperatingSystem.IsMacOS() ? MacDisksOf(device, device: true, 0) : null);

    /// <summary>
    /// The whole disks writing into a folder writes to; empty when it is on no local disk (memory, another computer's
    /// storage); null when unknown, which never counts as another disk.
    /// </summary>
    public static IReadOnlyList<string>? FolderDisks(string folder) => Guarded(() =>
        OperatingSystem.IsLinux() ? new LinuxTopology("/sys", ParseMountInfo(File.ReadLines("/proc/self/mountinfo")), ResolveExisting, ThisComputerLookup).FolderDisks(folder)
        : OperatingSystem.IsMacOS() ? MacDisksOf(folder, device: false, 0) : null);

    private static IReadOnlyList<string>? Guarded(Func<IReadOnlyList<string>?> find)
    {
        try
        {
            return find();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>A device node (/dev/sdb1, /dev/mapper/…, /dev/disk/by-id/…), as opposed to a folder that happens to be under /dev (/dev/shm).</summary>
    internal static bool IsDevicePath(string path) =>
        path.StartsWith("/dev/", StringComparison.Ordinal) && !Directory.Exists(path) &&
        (path.IndexOf('/', 5) < 0 || path.StartsWith("/dev/mapper/", StringComparison.Ordinal) || path.StartsWith("/dev/disk/", StringComparison.Ordinal) ||
         path.StartsWith("/dev/md/", StringComparison.Ordinal));

    /// <summary>
    /// The whole disks a device or a folder lies on (sdb; disk0 on macOS); empty when a folder is on no local disk
    /// (memory, another computer's storage); null when unknown, which never counts as another disk.
    /// </summary>
    public static IReadOnlyList<string>? DisksOf(string pathOrDevice) => IsDevicePath(pathOrDevice) ? DeviceDisks(pathOrDevice) : FolderDisks(pathOrDevice);

    private static bool ThisComputerLookup(string server) => FileCat.Core.Network.ThisComputer.Is(server, TimeSpan.FromSeconds(2));

    /// <summary>
    /// macOS: a device (read), or a folder (written to) by its real path on the volume that holds it; an APFS volume's
    /// physical stores. Written to, an attached disk image lies where its image file is; read, it is a disk of its own.
    /// </summary>
    private static IReadOnlyList<string>? MacDisksOf(string pathOrDevice, bool device, int depth)
    {
        if (depth > 8) return null;
        string target;
        bool written = !device;
        // l10n: technical (macOS's two names of one disk)
        if (device) target = pathOrDevice.Replace("/dev/rdisk", "/dev/disk", StringComparison.Ordinal);
        else
        {
            if (ResolveExisting(pathOrDevice) is not { } full || UnixFiles.MountOf(full) is not { } mount) return null;
            string type = mount.DriveFormat;
            if (InMemory.Contains(type) || HostShares.Contains(type)) return [];
            if (Network.Contains(type) || type is "nfs" or "ftp")
                return MacMountSource(mount.Name) is { } source && ServerOf(source) is { } server && !ThisComputerLookup(server) ? [] : null;
            target = mount.Name;
        }
        // A volume can be replaced at the same mount point, or a device path reused. A previous answer cannot
        // establish safe recovery placement: query the current backing disks whenever admission is checked.
        return MacWholeDisks(target, written, depth);
    }

    /// <summary>macOS: the whole disks under a device or a mounted volume (<paramref name="target"/>), from diskutil.</summary>
    private static IReadOnlyList<string>? MacWholeDisks(string target, bool written, int depth)
        => MacWholeDisks(target, written,
            name => Run("/usr/sbin/diskutil", "info", "-plist", name),
            whole => ImageFileOf("/dev/" + whole) is { } image ? MacDisksOf(image, device: false, depth + 1) : null);

    /// <summary>Resolve every backing member; incomplete replies cannot establish an independent disk.</summary>
    internal static IReadOnlyList<string>? MacWholeDisks(string target, bool written,
        Func<string, string> diskInfo, Func<string, IReadOnlyList<string>?> imageDisks)
    {
        if (Plist(diskInfo(target)) is not Dictionary<string, object?> info) return null;
        List<string> wholes;
        if (info.TryGetValue("APFSPhysicalStores", out var value))
        {
            if (value is not List<object?> stores) return null;
            wholes = [];
            foreach (var store in stores)
            {
                // Dropping an unavailable member would turn a partial answer into proof of another disk.
                if (store is not Dictionary<string, object?> member ||
                    WholeDisk(member.GetValueOrDefault("APFSPhysicalStore") as string) is not { Length: > 0 } disk) return null;
                wholes.Add(disk);
            }
        }
        else if (info.GetValueOrDefault("ParentWholeDisk") is string { Length: > 0 } whole) wholes = [whole];
        else return null;
        if (wholes.Count == 0) return null;
        var disks = new List<string>();
        foreach (var whole in wholes.Distinct())
        {
            if (!written)
            {
                disks.Add(whole);
                continue;
            }
            // A missing reply can be a disappearing image disk. It does not prove physical backing.
            if (Plist(diskInfo(whole)) is not Dictionary<string, object?> wholeInfo ||
                wholeInfo.GetValueOrDefault("BusProtocol") is not string bus || string.IsNullOrWhiteSpace(bus)) return null;
            if (DiskBuses.OfDiskutil(bus) != DiskBus.DiskImage)
            {
                disks.Add(whole);
                continue;
            }
            // An attached disk image is itself, stored in its image file, wherever that is.
            if (imageDisks(whole) is not { } under) return null;
            disks.Add(whole);
            disks.AddRange(under);
        }
        return disks.Distinct().ToList();
    }

    /// <summary>The image file an attached disk image (/dev/diskN) is read from (hdiutil info), or null.</summary>
    private static string? ImageFileOf([Technical] string device)
    {
        if (Plist(Run("/usr/bin/hdiutil", "info", "-plist")) is not Dictionary<string, object?> info || info.GetValueOrDefault("images") is not List<object?> images) return null;
        foreach (var image in images.OfType<Dictionary<string, object?>>())
        {
            if (image.GetValueOrDefault("system-entities") is not List<object?> entities) continue;
            if (entities.OfType<Dictionary<string, object?>>().Any(e => e.GetValueOrDefault("dev-entry") as string == device))
                return image.GetValueOrDefault("image-path") is string path && path.StartsWith('/') ? path : null;
        }
        return null;
    }

    /// <summary>What a macOS mount point is mounted from (//user@server/share for a share), as mount(8) lists it.</summary>
    private static string? MacMountSource(string point)
    {
        string trimmed = point.Length > 1 ? point.TrimEnd('/') : point;
        foreach (var line in Run("/sbin/mount").Split('\n'))
        {
            int on = line.IndexOf(" on " + trimmed + " (", StringComparison.Ordinal);
            if (on > 0) return line[..on];
        }
        return null;
    }

    /// <summary>"disk0" of "disk0s2".</summary>
    private static string? WholeDisk(string? identifier)
    {
        if (identifier is null || identifier.Length < 5) return null;
        int s = identifier.IndexOf('s', 4);
        return s > 0 ? identifier[..s] : identifier;
    }

    /// <summary>Whether writing into <paramref name="folder"/> would write to a disk <paramref name="device"/> lies on: true, false, or null when unknown.</summary>
    public static bool? SharesDisk(string device, string folder)
    {
        var source = DeviceDisks(device);
        var target = FolderDisks(folder);
        if (source is null || target is null) return null;
        return source.Intersect(target).Any();
    }

    // ---- macOS ------------------------------------------------------------------------------------------------

    internal static List<UnixBlockDevice> Mac()
    {
        var result = new List<UnixBlockDevice>();
        if (Plist(Run("/usr/sbin/diskutil", "list", "-plist")) is not Dictionary<string, object?> list ||
            list.GetValueOrDefault("AllDisksAndPartitions") is not List<object?> disks) return result;
        foreach (var entry in disks.OfType<Dictionary<string, object?>>())
        {
            if (entry.GetValueOrDefault("DeviceIdentifier") is not string id) continue;
            var info = Plist(Run("/usr/sbin/diskutil", "info", "-plist", id)) as Dictionary<string, object?> ?? [];
            // APFS containers are made up from partitions of real disks (listed there).
            if (info.ContainsKey("APFSPhysicalStores") || entry.ContainsKey("APFSVolumes") && !entry.ContainsKey("Partitions")) continue;
            long size = Long(entry.GetValueOrDefault("Size"));
            string? model = info.GetValueOrDefault("MediaName") as string;
            string? protocol = info.GetValueOrDefault("BusProtocol") as string;
            var bus = DiskBuses.OfDiskutil(protocol);
            bool removable = info.GetValueOrDefault("RemovableMedia") is true || info.GetValueOrDefault("Removable") is true || info.GetValueOrDefault("Internal") is false;
            result.Add(new UnixBlockDevice("/dev/r" + id, size, string.IsNullOrWhiteSpace(model) ? null : model.Trim(), bus, removable, null, [], null) { SystemBusName = protocol });
            foreach (var part in (entry.GetValueOrDefault("Partitions") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
            {
                if (part.GetValueOrDefault("DeviceIdentifier") is not string partId) continue;
                string? mount = part.GetValueOrDefault("MountPoint") as string;
                string? type = null;
                if (mount is not null && Plist(Run("/usr/sbin/diskutil", "info", "-plist", partId)) is Dictionary<string, object?> partInfo)
                    type = partInfo.GetValueOrDefault("FilesystemType") as string;
                result.Add(new UnixBlockDevice("/dev/r" + partId, Long(part.GetValueOrDefault("Size")), model, bus, removable, "/dev/r" + id,
                    mount is null ? [] : [mount], type) { SystemBusName = protocol });
            }
        }
        return result;
    }

    private static long Long(object? value) => value is long l ? l : 0;

    private static string Run([Technical] string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw Fault.New<IOException>(UnixMsg.ProgramDidNotStartText(PathValue.Local(program)));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = ReadToolOutputAsync(process.StandardOutput, deadline.Token);
        // A helper that fills stderr can otherwise block before exiting, even when stdout is being read.
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        var exited = process.WaitForExitAsync(deadline.Token);
        try
        {
            // A full output budget must refuse promptly even if the helper is then blocked writing its pipe.
            var pending = new List<Task> { exited, output, errors };
            while (pending.Count != 0)
            {
                Task completed = Task.WhenAny(pending).GetAwaiter().GetResult();
                completed.GetAwaiter().GetResult();
                pending.Remove(completed);
            }
            return output.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { throw Fault.New<IOException>(UnixMsg.ProgramDidNotAnswerText(PathValue.Local(program))); }
        finally
        {
            deadline.Cancel();
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private static async Task<string> ReadToolOutputAsync(StreamReader reader, CancellationToken ct)
    {
        var text = new System.Text.StringBuilder();
        char[] buffer = new char[8192];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) return text.ToString();
            if (read > MaxToolOutputCharacters - text.Length)
                throw Fault.New<IOException>(UnixMsg.TopologyOutputExceededBudgetText(MaxToolOutputCharacters));
            text.Append(buffer, 0, read);
        }
    }

    /// <summary>A property list's value: dictionaries, arrays, strings, integers (long), and booleans; other types as their text.</summary>
    internal static object? Plist(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var root = XDocument.Parse(xml, LoadOptions.None).Root?.Elements().FirstOrDefault();
        return root is null ? null : Value(root);
        static object? Value(XElement e) => e.Name.LocalName switch
        {
            "dict" => Dict(e),
            "array" => e.Elements().Select(Value).ToList(),
            "integer" => long.TryParse(e.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0L,
            "true" => true,
            "false" => false,
            _ => e.Value,
        };
        static Dictionary<string, object?> Dict(XElement e)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            string? key = null;
            foreach (var child in e.Elements())
            {
                if (child.Name.LocalName == "key") key = child.Value;
                else if (key is not null)
                {
                    dict[key] = Value(child);
                    key = null;
                }
            }
            return dict;
        }
    }
}
