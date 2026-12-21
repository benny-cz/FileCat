using System.Globalization;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.State;

/// <summary>
/// The paired-deployment launch rule (owner decision, 1 December 2026). Installed packages replace older FileCat
/// packages, so launch admission refuses only when it actually finds a FileCat process that is not a cooperating
/// peer. A process is recognized by its program image when that can be opened (this account's ordinary processes),
/// otherwise by process name and entry arguments: another account's image, or one of this account's with elevated
/// capabilities such as the systemd user manager, cannot be opened by an ordinary account.
/// A FileCat process is a cooperating peer when it, or a parent within four generations (a host's helper worker),
/// holds a lock on the machine guard's active endpoint, as /proc/locks reports. Residual risk: a renamed portable copy
/// of an older FileCat running under another account is not seen.
/// </summary>
public static partial class LinuxLegacyProcessCensus
{
    private static readonly HashSet<string> EntryNames = new(StringComparer.OrdinalIgnoreCase) { "FileCat", "filecat-tui" };
    private static readonly HashSet<string> ManagedEntries = new(StringComparer.OrdinalIgnoreCase)
        { "FileCat.dll", "FileCat.Terminal.dll" };
    private const int MaxArgumentBytes = 64 * 1024;

    /// <summary>One visible process: its parent, effective owner, name, first arguments and image binding when readable.</summary>
    internal sealed record CensusProcess(int Pid, int ParentPid, uint Owner, string Name, IReadOnlyList<string> Arguments, bool? Image);

    /// <summary>True when a FileCat process that is not a cooperating peer of <paramref name="guard"/> is found.</summary>
    public static bool? LegacyFileCatRunning(MachineLaunchGuard guard, Action<int, string, string>? diagnostic = null)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The Linux process census is Linux-only.");
        ArgumentNullException.ThrowIfNull(guard);
        try
        {
            var (device, inode) = guard.ActiveEndpoint;
            var holders = LockHolders(File.ReadLines("/proc/locks"), device, inode);
            var processes = Collect(diagnostic);
            return processes is null ? null : Decide(processes, holders, UnixPermissions.CurrentUserId, diagnostic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostic?.Invoke(0, "/proc", ex.Message);
            return null;
        }
    }

    /// <summary>Processes holding (not waiting for) any lock on the file with this device and inode.</summary>
    internal static HashSet<int> LockHolders(IEnumerable<string> lines, ulong device, ulong inode)
    {
        uint major = (uint)(device >> 32), minor = (uint)device;
        var holders = new HashSet<int>();
        foreach (string line in lines)
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // "1: FLOCK ADVISORY READ 1234 00:1a:2087 0 EOF"; a waiter has "->" after the index and holds nothing.
            if (fields.Length < 6 || fields[1] == "->") continue;
            if (!int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) || pid <= 0) continue;
            var file = fields[5].Split(':');
            if (file.Length == 3 &&
                uint.TryParse(file[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint lockMajor) &&
                uint.TryParse(file[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint lockMinor) &&
                ulong.TryParse(file[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong lockInode) &&
                lockMajor == major && lockMinor == minor && lockInode == inode)
                holders.Add(pid);
        }
        return holders;
    }

    /// <summary>The rule itself: true when a FileCat that is not a cooperating peer is found.</summary>
    internal static bool? Decide(IReadOnlyList<CensusProcess> processes, IReadOnlySet<int> holders, uint user,
        Action<int, string, string>? diagnostic = null)
    {
        var byPid = new Dictionary<int, CensusProcess>();
        foreach (var process in processes) byPid.TryAdd(process.Pid, process);
        bool found = false;
        foreach (var process in processes)
        {
            if (!IsFileCat(process)) continue;
            if (Cooperating(process, holders, byPid))
            {
                diagnostic?.Invoke(process.Pid, process.Name, "cooperating peer");
                continue;
            }
            diagnostic?.Invoke(process.Pid, process.Name, "match");
            // A diagnostic caller needs every match, including its own fixture process when another FileCat
            // happens to be running. Admission has no diagnostic callback and keeps the first-match fast path.
            if (diagnostic is null) return true;
            found = true;
        }
        return found;
    }

    private static bool IsFileCat(CensusProcess process)
    {
        if (EntryNames.Contains(process.Name)) return true;
        if (process.Arguments.Count > 0)
        {
            string program = Path.GetFileName(process.Arguments[0]);
            if (EntryNames.Contains(program)) return true;
            if (program.StartsWith("dotnet", StringComparison.OrdinalIgnoreCase) &&
                process.Arguments.Skip(1).Take(4).Any(argument => ManagedEntries.Contains(Path.GetFileName(argument))))
                return true;
        }
        return process.Image == true;
    }

    private static bool Cooperating(CensusProcess process, IReadOnlySet<int> holders, IReadOnlyDictionary<int, CensusProcess> byPid)
    {
        var current = process;
        for (int generation = 0; generation < 5; generation++)
        {
            if (holders.Contains(current.Pid)) return true;
            if (current.ParentPid <= 1 || !byPid.TryGetValue(current.ParentPid, out var parent)) return false;
            current = parent;
        }
        return false;
    }

    /// <summary>Visible processes other than this one; null when the /proc inventory itself cannot be read.</summary>
    private static List<CensusProcess>? Collect(Action<int, string, string>? diagnostic)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateDirectories("/proc").ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { diagnostic?.Invoke(0, "/proc", ex.Message); return null; }
        var processes = new List<CensusProcess>();
        foreach (string entry in entries)
        {
            if (!int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ||
                pid == Environment.ProcessId) continue;
            SafeFileHandle directory;
            try { directory = OpenProcess(pid); }
            catch (IOException) { continue; } // it ended
            using (directory)
            {
                uint? owner = UnixFiles.Stat(directory)?.Owner;
                try
                {
                    string stat = ReadProcessEntry(directory, "stat", 4097);
                    if (KernelThreadFromStat(stat) == true) continue;
                    if (StateFromStat(stat) is 'Z' or 'X') continue;
                    if (owner is null) throw new IOException("The process owner is unavailable.");
                    int parent = ParentFromStat(stat) ?? 0;
                    string name = NameFromStat(stat) ?? "?";
                    var arguments = ReadArguments(directory);
                    bool? image = ImageIsFileCat(directory, out _);
                    processes.Add(new CensusProcess(pid, parent, owner.Value, name, arguments, image));
                }
                catch (IOException ex) when (ex.HResult == (unchecked((int)0x80070000) | 3) /* ESRCH */ ||
                                              ex.HResult == (unchecked((int)0x80070000) | 2) /* ENOENT */)
                { /* it ended while it was read */ }
                catch (IOException ex)
                {
                    // Another account's unreadable entry carries no name to judge; this account's becomes unknown later.
                    diagnostic?.Invoke(pid, "?", ex.Message);
                    if (owner is null || owner == UnixPermissions.CurrentUserId)
                        processes.Add(new CensusProcess(pid, 0, UnixPermissions.CurrentUserId, "?", [], null));
                }
            }
        }
        return processes;
    }

    private static IReadOnlyList<string> ReadArguments(SafeFileHandle process)
    {
        string text = ReadProcessEntry(process, "cmdline", MaxArgumentBytes);
        return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take(16).ToArray();
    }

    internal static string? NameFromStat(string stat)
    {
        int start = stat.IndexOf('('), end = stat.LastIndexOf(')');
        return start >= 0 && end > start ? stat[(start + 1)..end] : null;
    }

    internal static int? ParentFromStat(string stat)
    {
        int end = stat.LastIndexOf(')');
        if (end < 0) return null;
        var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parent)
            ? parent : null;
    }
}
