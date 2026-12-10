using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>
/// The paired-deployment launch rule on Windows (the owner's decision of 1 December 2026, applied as on Linux): launch
/// admission refuses only when it actually finds a FileCat process that is not a cooperating peer. This account's own
/// processes are recognized by their program image (a renamed apphost still binds FileCat.dll); other accounts' and
/// system processes, whose images an ordinary account often cannot open, by process name and, where readable, the
/// managed host's command line. A process whose image or command line cannot be read is judged by name alone, as on
/// Linux: an unreadable identity is not a find (another account's IIS or service dotnet.exe would otherwise stop every
/// start). Only a process list that cannot be read leaves the census unknown. A FileCat process is a cooperating peer
/// when it, or a parent within four generations
/// (a host's helper worker; each parent started no later than its child, so a reused ID is not mistaken for one), holds
/// a launch marker of the <see cref="WindowsLaunchGuard"/>. Residual risk: a renamed portable copy of an older FileCat
/// running under another account is not seen. Windows has no package-level replacement of older desktop installs, so a
/// running older FileCat (by name) refuses the start instead.
/// </summary>
public static partial class WindowsLegacyProcessCensus
{
    private static readonly HashSet<string> EntryNames = new(StringComparer.OrdinalIgnoreCase)
    { "FileCat", "filecat-tui", "filecat-archive-worker" };
    private static readonly string[] ManagedEntries = ["FileCat.dll", "filecat-tui.dll", "FileCat.Terminal.dll"];

    /// <summary>One process in the census: its parent and start, name, owner and what could be read of it.</summary>
    /// <param name="Own">Runs as this account (its image is judged); null when its owner cannot be read.</param>
    /// <param name="Image">The image binds a FileCat entry assembly; null when it was not or could not be read.</param>
    internal sealed record CensusProcess(int Pid, int ParentPid, long CreateTime, string Name, bool? Own, string? CommandLine,
        bool? Image);

    /// <summary>True when a FileCat process that is not a cooperating peer of <paramref name="guard"/> is found.</summary>
    public static bool? LegacyFileCatRunning(WindowsLaunchGuard guard, Action<int, string, string>? diagnostic = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows process census is Windows-only.");
        ArgumentNullException.ThrowIfNull(guard);
        try
        {
            var processes = Collect(diagnostic);
            return Decide(processes, guard.HasPeerMarker, diagnostic);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or PlatformNotSupportedException)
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
        // Every process is judged (no early return), so a diagnostic names each FileCat the census found.
        bool found = false;
        foreach (var process in processes)
        {
            if (process.Pid == Environment.ProcessId) continue;
            if (!IsFileCat(process, out string? judgedByName))
            {
                if (judgedByName is not null) diagnostic?.Invoke(process.Pid, process.Name, judgedByName);
                continue;
            }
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

    /// <param name="judgedByName">Why a process that is not FileCat by name was judged by its name alone.</param>
    private static bool IsFileCat(CensusProcess process, out string? judgedByName)
    {
        judgedByName = null;
        string name = process.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process.Name[..^4] : process.Name;
        if (EntryNames.Contains(name) || process.Image == true) return true;
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            if (process.CommandLine is null)
            {
                judgedByName = "a .NET host whose command line cannot be read, judged by name";
                return false;
            }
            return ManagedEntries.Any(entry => process.CommandLine.Contains(entry, StringComparison.OrdinalIgnoreCase));
        }
        if (process.Own == true && process.Image is null)
            judgedByName = "this account's process whose program image cannot be read, judged by name";
        return false;
    }

    private static bool Cooperating(CensusProcess process, Func<int, bool> hasMarker, IReadOnlyDictionary<int, CensusProcess> byPid)
    {
        var current = process;
        for (int generation = 0; generation < 5; generation++)
        {
            if (hasMarker(current.Pid)) return true;
            if (current.ParentPid <= 4 || current.ParentPid == current.Pid ||
                !byPid.TryGetValue(current.ParentPid, out var parent) || parent.CreateTime > current.CreateTime)
                return false;
            current = parent;
        }
        return false;
    }

    /// <summary>Every process in one kernel snapshot, with what this account may read of each.</summary>
    private static List<CensusProcess> Collect(Action<int, string, string>? diagnostic)
    {
        var snapshot = Snapshot();
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User ?? throw new IOException("This account's security identifier is unavailable.");
        var images = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        var processes = new List<CensusProcess>(snapshot.Count);
        foreach (var entry in snapshot)
        {
            if (entry.Pid is 0 or 4)
            {
                processes.Add(new CensusProcess(entry.Pid, entry.ParentPid, entry.CreateTime, entry.Name, false, null, false));
                continue;
            }
            using var handle = OpenProcess(QueryLimited, false, (uint)entry.Pid);
            if (handle.IsInvalid)
            {
                // Another account's or a protected process: judged by name only.
                processes.Add(new CensusProcess(entry.Pid, entry.ParentPid, entry.CreateTime, entry.Name, null, null, null));
                continue;
            }
            bool? own = OwnedBy(handle, user);
            string? commandLine = CommandLine(handle);
            bool? image = null;
            if (own == true)
            {
                string? path = ImagePath(handle);
                if (path is not null)
                {
                    if (!images.TryGetValue(path, out image))
                    {
                        image = ClassifyImage(path, out string? problem);
                        images[path] = image;
                        if (image is null) diagnostic?.Invoke(entry.Pid, entry.Name, "image: " + problem);
                    }
                }
            }
            processes.Add(new CensusProcess(entry.Pid, entry.ParentPid, entry.CreateTime, entry.Name, own, commandLine, image));
        }
        return processes;
    }

    private static bool? ClassifyImage(string path, out string? problem)
    {
        problem = null;
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
                FileOptions.RandomAccess);
            // A PE image is judged by its writable data sections; anything else by the whole-file scan.
            if (FileCatProcessImage.IsFileCatPeAppHost(input) is { } apphost) return apphost;
            input.Seek(0, SeekOrigin.Begin);
            return FileCatProcessImage.IsFileCatAppHost(input);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>One entry of the kernel's process list: no process needs to be opened to read these.</summary>
    internal readonly record struct SnapshotEntry(int Pid, int ParentPid, long CreateTime, string Name, int SessionId);

    /// <summary>The kernel's process list (SystemProcessInformation), as .NET's own process enumeration reads it.</summary>
    internal static unsafe List<SnapshotEntry> Snapshot()
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("The Windows process census needs a 64-bit process.");
        uint length = 1 << 20;
        while (true)
        {
            byte[] buffer = new byte[length];
            fixed (byte* start = buffer)
            {
                int status = NtQuerySystemInformation(5 /* SystemProcessInformation */, start, length, out uint needed);
                if (status == unchecked((int)0xC0000004) /* STATUS_INFO_LENGTH_MISMATCH */)
                {
                    length = Math.Max(length * 2, needed + (1u << 16));
                    if (length > 256u << 20) throw new IOException("The Windows process list is too large to read.");
                    continue;
                }
                if (status < 0) throw new IOException($"The Windows process list could not be read (NTSTATUS 0x{status:X8}).");
                var entries = new List<SnapshotEntry>();
                long offset = 0;
                while (true)
                {
                    if (offset < 0 || offset + 0x68 > needed || offset + 0x68 > buffer.Length)
                        throw new IOException("The Windows process list is malformed.");
                    byte* entry = start + offset;
                    uint next = *(uint*)entry;
                    long createTime = *(long*)(entry + 0x20);
                    ushort nameBytes = *(ushort*)(entry + 0x38);
                    char* nameChars = *(char**)(entry + 0x40);
                    long pid = *(long*)(entry + 0x50);
                    long parent = *(long*)(entry + 0x58);
                    int session = *(int*)(entry + 0x64);
                    string name = nameChars is null ? pid == 0 ? "Idle" : "" : new string(nameChars, 0, nameBytes / 2);
                    entries.Add(new SnapshotEntry(checked((int)pid), checked((int)parent), createTime, name, session));
                    if (next == 0) break;
                    offset += next;
                }
                return entries;
            }
        }
    }

    private static unsafe bool? OwnedBy(SafeProcessHandle process, SecurityIdentifier user)
    {
        if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out var token)) return null;
        using (token)
        {
            byte* buffer = stackalloc byte[256];
            if (!GetTokenInformation(token, 1 /* TokenUser */, buffer, 256, out _)) return null;
            nint sid = *(nint*)buffer; // TOKEN_USER.User.Sid
            return new SecurityIdentifier(sid).Equals(user);
        }
    }

    private static unsafe string? CommandLine(SafeProcessHandle process)
    {
        uint length = 1024;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            byte[] buffer = new byte[length];
            fixed (byte* start = buffer)
            {
                int status = NtQueryInformationProcess(process, 60 /* ProcessCommandLineInformation */, start, length, out uint needed);
                if (status is unchecked((int)0xC0000004) or unchecked((int)0x80000005) or unchecked((int)0xC0000023))
                {
                    if (needed <= length || needed > 1 << 20) return null;
                    length = needed;
                    continue;
                }
                if (status < 0) return null;
                ushort bytes = *(ushort*)start;
                char* text = *(char**)(start + 8);
                return text is null ? "" : new string(text, 0, bytes / 2);
            }
        }
        return null;
    }

    private static unsafe string? ImagePath(SafeProcessHandle process)
    {
        for (int capacity = 1024; capacity <= 32768; capacity *= 2)
        {
            var image = new char[capacity];
            uint length = (uint)capacity;
            bool success;
            fixed (char* chars = image) success = QueryFullProcessImageName(process, 0, chars, ref length);
            if (success) return length > 0 && length < capacity ? new string(image, 0, (int)length) : null;
            if (Marshal.GetLastPInvokeError() != 122 /* ERROR_INSUFFICIENT_BUFFER */) return null;
        }
        return null;
    }

    private const uint QueryLimited = 0x1000;

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(int informationClass, byte* buffer, uint length, out uint returnLength);
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(SafeProcessHandle process, int informationClass, byte* buffer,
        uint length, out uint returnLength);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* image, ref uint length);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, byte* buffer,
        uint length, out uint returnLength);
}
