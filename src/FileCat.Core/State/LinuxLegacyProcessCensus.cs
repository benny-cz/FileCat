using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// Read-only, fail-closed Linux process census for FileCat launch admission. It recognizes the same
/// apphost bindings and conservative process names as the desktop scanner. A negative answer is useful
/// only when every visible process image and the /proc inventory were inspectable.
/// </summary>
public static partial class LinuxLegacyProcessCensus
{
    private const int NonBlock = 0x800, NoControllingTerminal = 0x100;
    [Technical]
    private static readonly HashSet<string> KnownProcessNames = new(StringComparer.OrdinalIgnoreCase)
        { "FileCat", "filecat-tui", "dotnet" };

    public static bool? OtherFileCatRunning() => OtherFileCatRunning(null, null, null);

    internal static bool? OtherFileCatRunning(Func<Process[]>? enumerate, Func<string?>? listingLimit,
        CensusDiagnostic? diagnostic, int? excludedPid = null)
    {
        if (!OperatingSystem.IsLinux()) throw Fault.New<PlatformNotSupportedException>(StateMsg.LinuxProcessCensusLinuxOnlyText);
        var snapshot = new List<Process>();
        try
        {
            snapshot.AddRange((enumerate ?? Process.GetProcesses)());
            bool unknown = false;
            foreach (var process in snapshot)
            {
                if (process.Id == Environment.ProcessId || process.Id == excludedPid) continue;
                try
                {
                    if (process.HasExited) continue;
                    using var directory = OpenProcess(process.Id);
                    string stat = ReadProcessEntry(directory, "stat", 4097);
                    if (StateFromStat(stat) is 'Z' or 'X' &&
                        ExitedFromStatus(ReadProcessEntry(directory, "status", 16384)) == true) continue;
                    bool? kernel = KernelThreadFromStat(stat);
                    if (kernel == true) continue;
                    unknown |= kernel is null;
                    string name = process.ProcessName;
                    if (KnownProcessNames.Contains(name))
                    {
                        diagnostic?.Invoke(process.Id, name, "match");
                        return true;
                    }
                    bool? match = ImageIsFileCat(directory, out string? reason);
                    if (match == true)
                    {
                        diagnostic?.Invoke(process.Id, name, "match");
                        return true;
                    }
                    if (match is null)
                        diagnostic?.Invoke(process.Id, name, reason ?? "unknown image identity");
                    unknown |= match is null;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or
                                           IOException or UnauthorizedAccessException)
                {
                    diagnostic?.Invoke(process.Id, "?", ex.GetType().Name + ": " + ex.Message);
                    unknown = true;
                }
            }
            if (unknown) return null;
            string? limit = (listingLimit ?? LinuxProcessVisibility.ListingLimit)();
            if (limit is not null)
            {
                diagnostic?.Invoke(0, "/proc", limit);
                return null;
            }
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        { return null; }
        finally { foreach (var process in snapshot) process.Dispose(); }
    }

    private static SafeFileHandle OpenProcess(int pid)
    {
        int fd = OpenNative("/proc/" + pid.ToString(CultureInfo.InvariantCulture),
            LinuxOpenFlags.CloseOnExec | LinuxOpenFlags.Current.Directory);
        if (fd < 0) throw ProcessError("directory", Marshal.GetLastPInvokeError());
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    private static string ReadProcessEntry(SafeFileHandle process, [Technical] string leaf, int limit)
    {
        using var entry = OpenProcessEntry(process, leaf, 0);
        using var input = new FileStream(entry, FileAccess.Read, 1);
        var bytes = new byte[limit];
        int length = 0, count;
        while (length < bytes.Length && (count = input.Read(bytes, length, bytes.Length - length)) > 0) length += count;
        return Encoding.UTF8.GetString(bytes, 0, length);
    }

    private static bool? ImageIsFileCat(SafeFileHandle process, [Technical] out string? unknownReason)
    {
        SafeFileHandle image;
        try { image = OpenProcessEntry(process, "exe", NonBlock | NoControllingTerminal); }
        catch (IOException ex) { unknownReason = ex.Message; return null; }
        using (image)
        {
            if (UnixFiles.Stat(image) is not { IsRegular: true })
            { unknownReason = "the process image is not a regular file"; return null; }
            using var input = new FileStream(image, FileAccess.Read, 1);
            bool? result = FileCatProcessImage.IsFileCatAppHost(input);
            unknownReason = result is null ? "incomplete image read" : null;
            return result;
        }
    }

    private static SafeFileHandle OpenProcessEntry(SafeFileHandle process, [Technical] string leaf, int flags)
    {
        bool added = false;
        try
        {
            process.DangerousAddRef(ref added);
            int fd = OpenAtNative((int)process.DangerousGetHandle(), leaf, LinuxOpenFlags.CloseOnExec | flags, 0);
            if (fd < 0) throw ProcessError(leaf, Marshal.GetLastPInvokeError());
            return new SafeFileHandle(fd, ownsHandle: true);
        }
        finally { if (added) process.DangerousRelease(); }
    }

    // l10n: technical (what a check of the program prints; the census itself only counts the failure)
    private static IOException ProcessError([Technical] string entry, int error) =>
        new($"Cannot open the process {entry}: {new Win32Exception(error).Message} (errno {error.ToString(CultureInfo.InvariantCulture)})",
            unchecked((int)0x80070000) | error);

    internal static char? StateFromStat(string stat)
    {
        int end = stat.LastIndexOf(')');
        if (stat.Length > 4096 || end < 0) return null;
        var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 0 && fields[0].Length == 1 ? fields[0][0] : null;
    }

    internal static bool? ExitedFromStatus(string status)
    {
        char? state = null;
        int? threads = null;
        foreach (string line in status.Split('\n'))
        {
            if (line.StartsWith("State:", StringComparison.Ordinal))
            {
                string value = line["State:".Length..].Trim();
                if (value.Length > 0) state = value[0];
            }
            else if (line.StartsWith("Threads:", StringComparison.Ordinal) &&
                     int.TryParse(line["Threads:".Length..].Trim(), NumberStyles.None,
                         CultureInfo.InvariantCulture, out int count)) threads = count;
        }
        if (state is null || threads is null) return null;
        return state is 'Z' or 'X' && threads <= 1;
    }

    internal static bool? KernelThreadFromStat(string stat)
    {
        int end = stat.LastIndexOf(')');
        if (stat.Length > 4096 || end < 0) return null;
        var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 6 && uint.TryParse(fields[6], NumberStyles.None,
            CultureInfo.InvariantCulture, out uint flags) ? (flags & 0x00200000) != 0 : null;
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenNative(string path, int flags);

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAtNative(int directory, string path, int flags, uint mode);
}
