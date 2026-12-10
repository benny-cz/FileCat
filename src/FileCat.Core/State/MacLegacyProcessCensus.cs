using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.State;

/// <summary>
/// The paired-deployment launch rule on macOS (the owner's decision of 1 December 2026, applied as on Linux and Windows):
/// launch admission refuses only when it actually finds a FileCat process that is not a cooperating peer. This account's
/// processes are recognized by their program image (a renamed apphost still binds FileCat.dll) and a managed host by its
/// arguments; other accounts' processes, whose arguments this account cannot read, by their program's name. A process
/// whose image or arguments cannot be read is judged by its name alone. A FileCat process is a cooperating peer when it,
/// or a parent within four generations (a host's helper worker; each parent started no later than its child, so a
/// reused ID is not mistaken for one), holds a <see cref="MacLaunchGuard"/> marker. Residual risk: a renamed portable copy
/// of an older FileCat running under another account is not seen.
/// </summary>
public static partial class MacLegacyProcessCensus
{
    private static readonly HashSet<string> EntryNames = new(StringComparer.OrdinalIgnoreCase) { "FileCat", "filecat-tui" };
    private static readonly string[] ManagedEntries = ["FileCat.dll", "filecat-tui.dll", "FileCat.Terminal.dll"];

    /// <summary>One process: its parent and start (microseconds), name, whether it is this account's, and what was read.</summary>
    /// <param name="Image">The image binds a FileCat entry assembly; null when it was not or could not be read.</param>
    /// <param name="Arguments">A managed host's first arguments; null when not read.</param>
    internal sealed record CensusProcess(int Pid, int ParentPid, long Started, string Name, bool Own, bool? Image,
        IReadOnlyList<string>? Arguments);

    /// <summary>True when a FileCat process that is not a cooperating peer of <paramref name="guard"/> is found.</summary>
    public static bool? LegacyFileCatRunning(MacLaunchGuard guard, Action<int, string, string>? diagnostic = null)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("The macOS process census is macOS-only.");
        ArgumentNullException.ThrowIfNull(guard);
        try
        {
            var processes = Collect(diagnostic);
            return processes is null ? null : Decide(processes, pid => guard.HasPeerMarker(pid), diagnostic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostic?.Invoke(0, "census", ex.Message);
            return null;
        }
    }

    /// <summary>The rule itself: true when a FileCat that is not a cooperating peer is found.</summary>
    internal static bool Decide(IReadOnlyList<CensusProcess> processes, Func<int, bool> hasMarker,
        Action<int, string, string>? diagnostic = null)
    {
        var byPid = new Dictionary<int, CensusProcess>();
        foreach (var process in processes) byPid.TryAdd(process.Pid, process);
        bool found = false;
        foreach (var process in processes)
        {
            if (process.Pid == Environment.ProcessId || !IsFileCat(process)) continue;
            if (Cooperating(process, hasMarker, byPid))
            {
                diagnostic?.Invoke(process.Pid, process.Name, "cooperating peer");
                continue;
            }
            diagnostic?.Invoke(process.Pid, process.Name, "match");
            found = true;
        }
        return found;
    }

    private static bool IsFileCat(CensusProcess process)
    {
        if (EntryNames.Contains(process.Name) || process.Image == true) return true;
        return process.Name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) && process.Arguments is { } arguments &&
            arguments.Any(argument => ManagedEntries.Any(entry => argument.EndsWith(entry, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool Cooperating(CensusProcess process, Func<int, bool> hasMarker, IReadOnlyDictionary<int, CensusProcess> byPid)
    {
        var current = process;
        for (int generation = 0; generation < 5; generation++)
        {
            if (hasMarker(current.Pid)) return true;
            if (current.ParentPid <= 1 || current.ParentPid == current.Pid ||
                !byPid.TryGetValue(current.ParentPid, out var parent) || parent.Started > current.Started)
                return false;
            current = parent;
        }
        return false;
    }

    /// <summary>Every process the kernel lists, with what this account may read of each; null when the list cannot be read.</summary>
    private static unsafe List<CensusProcess>? Collect(Action<int, string, string>? diagnostic)
    {
        int count = ListAllPids(null, 0);
        if (count <= 0) return null;
        int[] pids = new int[count + 256];
        fixed (int* buffer = pids) count = ListAllPids(buffer, pids.Length * sizeof(int));
        if (count <= 0) return null;
        uint user = UnixPermissions.CurrentUserId;
        var images = new Dictionary<string, bool?>(StringComparer.Ordinal);
        var processes = new List<CensusProcess>(count);
        foreach (int pid in pids.AsSpan(0, Math.Min(count, pids.Length)))
        {
            if (pid <= 0) continue;
            ShortInfo info;
            if (PidInfo(pid, 13 /* PROC_PIDT_SHORTBSDINFO */, 0, &info, sizeof(ShortInfo)) != sizeof(ShortInfo) || info.Pid != pid)
                continue; // gone, or the kernel task
            long started = StartTime(pid);
            string? path = ImagePath(pid);
            string name = path is not null ? Path.GetFileName(path) : ShortName(info);
            bool own = info.UserId == user;
            bool? image = null;
            IReadOnlyList<string>? arguments = null;
            if (own && path is not null)
            {
                if (!images.TryGetValue(path, out image))
                {
                    image = ClassifyImage(path, out string? problem);
                    images[path] = image;
                    if (image is null) diagnostic?.Invoke(pid, name, "image: " + problem + ", judged by name");
                }
                if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)) arguments = Arguments(pid);
            }
            processes.Add(new CensusProcess(pid, (int)info.ParentPid, started, name, own, image, arguments));
        }
        return processes;
    }

    private static bool? ClassifyImage(string path, out string? problem)
    {
        problem = null;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
                FileOptions.SequentialScan);
            return FileCatProcessImage.IsFileCatAppHost(input);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problem = ex.Message;
            return null;
        }
    }

    private static unsafe string? ImagePath(int pid)
    {
        byte* buffer = stackalloc byte[4096];
        int length = PidPath(pid, buffer, 4096);
        return length > 0 ? Encoding.UTF8.GetString(buffer, length) : null;
    }

    private static unsafe string ShortName(ShortInfo info)
    {
        byte* name = info.Command;
        int length = 0;
        while (length < 16 && name[length] != 0) length++;
        return Encoding.UTF8.GetString(name, length);
    }

    /// <summary>When the process started (microseconds since the epoch), from kinfo_proc's p_starttime; 0 when unknown.</summary>
    private static unsafe long StartTime(int pid)
    {
        int* name = stackalloc int[] { 1 /* CTL_KERN */, 14 /* KERN_PROC */, 1 /* KERN_PROC_PID */, pid };
        byte* buffer = stackalloc byte[1024];
        nuint size = 1024;
        if (Sysctl(name, 4, buffer, &size, null, 0) != 0 || size < 16) return 0;
        return *(long*)buffer * 1_000_000 + *(int*)(buffer + 8);
    }

    /// <summary>A process's first arguments (KERN_PROCARGS2), readable for this account's processes; null otherwise.</summary>
    private static unsafe IReadOnlyList<string>? Arguments(int pid)
    {
        int* name = stackalloc int[] { 1 /* CTL_KERN */, 49 /* KERN_PROCARGS2 */, pid };
        const int Limit = 64 * 1024;
        byte[] buffer = new byte[Limit];
        nuint size = Limit;
        fixed (byte* data = buffer)
            if (Sysctl(name, 3, data, &size, null, 0) != 0 || size < 8) return null;
        int argc = BitConverter.ToInt32(buffer, 0);
        int offset = 4;
        // The executable path, then padding NULs, then argc NUL-terminated arguments.
        while (offset < (int)size && buffer[offset] != 0) offset++;
        while (offset < (int)size && buffer[offset] == 0) offset++;
        var arguments = new List<string>();
        while (arguments.Count < Math.Min(argc, 8) && offset < (int)size)
        {
            int end = Array.IndexOf(buffer, (byte)0, offset, (int)size - offset);
            if (end < 0) break;
            arguments.Add(Encoding.UTF8.GetString(buffer, offset, end - offset));
            offset = end + 1;
        }
        return arguments;
    }

    /// <summary>proc_bsdshortinfo (64 bytes) from Darwin's sys/proc_info.h.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private unsafe struct ShortInfo
    {
        [FieldOffset(0)] public uint Pid;
        [FieldOffset(4)] public uint ParentPid;
        [FieldOffset(16)] public fixed byte Command[16];
        [FieldOffset(36)] public uint UserId;
    }

    [LibraryImport("libproc", EntryPoint = "proc_listallpids", SetLastError = true)]
    private static unsafe partial int ListAllPids(int* buffer, int size);
    [LibraryImport("libproc", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static unsafe partial int PidInfo(int pid, int flavor, ulong argument, void* buffer, int size);
    [LibraryImport("libproc", EntryPoint = "proc_pidpath", SetLastError = true)]
    private static unsafe partial int PidPath(int pid, byte* buffer, uint size);
    [LibraryImport("libc", EntryPoint = "sysctl", SetLastError = true)]
    private static unsafe partial int Sysctl(int* name, uint length, void* old, nuint* oldLength, void* @new, nuint newLength);
}
