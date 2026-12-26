using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.Platform;

namespace FileCat.Core.Archives.Linux;

/// <summary>
/// Release finding F24. A desktop that starts programs in its login session's cgroup (Cinnamon on Linux Mint, through
/// LightDM) left FileCat outside the systemd user manager, where the confined archive worker's cgroup lives. The kernel
/// lets an ordinary user move a process only below a cgroup the user may write, so Pack and every other archive change
/// was refused there, with advice meant for SSH logins. Such a start now runs FileCat once more inside a transient scope
/// of the user manager (systemd-run --user --scope), as GNOME and KDE start programs: the process keeps its PID,
/// environment, working folder and arguments. A start that is already inside, run by root, marked as moved, or inside a
/// Snap, a Flatpak or a mounted AppImage (which cannot run the archive worker anyway) stays where it is.
/// </summary>
internal static unsafe partial class LinuxUserScope
{
    /// <summary>Set on the moved start only, so that it is moved once; removed again before FileCat starts anything.</summary>
    [Technical]
    internal const string Marker = "FILECAT_USER_SCOPE";

    /// <summary>Why this start stays where it is, or null when it moves into a user scope.</summary>
    [return: Technical]
    internal static string? Stay(uint uid, string? marker, string membership, bool systemd, bool userManager,
        bool sandboxed, bool appImage, bool dotnetHost)
    {
        if (uid == 0) return "root";
        if (marker is not null) return "moved once already";
        if (LinuxArchiveCgroup.SessionMigrationProblem(membership, uid) is null) return "inside the user service";
        if (!systemd) return "no systemd";
        if (!userManager) return "no running user manager";
        if (sandboxed) return "Snap or Flatpak";
        if (appImage) return "AppImage";
        if (dotnetHost) return "dotnet host";
        return null;
    }

    /// <summary>The command that runs <paramref name="executable"/> with <paramref name="args"/> in a new scope of the user manager.</summary>
    [return: Technical]
    internal static string[] Command(string systemdRun, [Technical] string executable, IReadOnlyList<string> args) =>
        [systemdRun, "--user", "--scope", "--quiet", "--collect", "--", executable, .. args];

    /// <summary>Runs this program again inside a user scope when <see cref="Stay"/> allows it; returns only when it does not.</summary>
    internal static void EnterIfOutside(IReadOnlyList<string> args)
    {
        if (!OperatingSystem.IsLinux()) return;
        string? marker = Environment.GetEnvironmentVariable(Marker);
        // Programs FileCat starts later are judged afresh.
        if (marker is not null) Environment.SetEnvironmentVariable(Marker, null);
        try
        {
            string? executable = Environment.ProcessPath;
            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            string? stay = Stay(LinuxArchiveNative.GetUid(), marker, File.ReadAllText("/proc/self/cgroup"),
                Directory.Exists("/run/systemd/system"),
                runtime is { Length: > 0 } && Path.Exists(Path.Combine(runtime, "systemd", "private")),
                Environment.GetEnvironmentVariable("SNAP") is not null || Environment.GetEnvironmentVariable("FLATPAK_ID") is not null,
                Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 },
                executable is null || Path.GetFileNameWithoutExtension(executable) == "dotnet");
            if (stay is not null || SystemPrograms.Find("systemd-run") is not { } systemdRun || !Probe(systemdRun)) return;
            Exec(Command(systemdRun, executable!, args));
            Diagnostics.AppLog.Warn("FileCat could not move into a systemd user scope: errno " + Marshal.GetLastPInvokeError());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Diagnostics.AppLog.Warn("FileCat stays outside a systemd user scope: " + Fault.English(ex));
        }
    }

    /// <summary>Whether the user manager makes a scope for this login at all: a shell that does nothing, within five seconds.</summary>
    private static bool Probe(string systemdRun)
    {
        var start = new ProcessStartInfo(systemdRun) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in Command(systemdRun, "/bin/sh", ["-c", ":"]).Skip(1)) start.ArgumentList.Add(argument);
        using var probe = Process.Start(start);
        if (probe is null) return false;
        if (probe.WaitForExit(5000)) return probe.ExitCode == 0;
        try { probe.Kill(); } catch (InvalidOperationException) { }
        return false;
    }

    /// <summary>Replaces this process with <paramref name="argv"/>, its environment with the marker added; returns on failure.</summary>
    private static void Exec(string[] argv)
    {
        var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Where(entry => (string)entry.Key != Marker)
            .Select(entry => $"{entry.Key}={entry.Value}")
            .Append(Marker + "=1").ToArray();
        var owned = new List<nint>();
        nint Utf8(string text) { nint pointer = Marshal.StringToCoTaskMemUTF8(text); owned.Add(pointer); return pointer; }
        nint* arguments = stackalloc nint[argv.Length + 1];
        nint* variables = (nint*)NativeMemory.Alloc((nuint)(environment.Length + 1), (nuint)sizeof(nint));
        try
        {
            for (int i = 0; i < argv.Length; i++) arguments[i] = Utf8(argv[i]);
            arguments[argv.Length] = 0;
            for (int i = 0; i < environment.Length; i++) variables[i] = Utf8(environment[i]);
            variables[environment.Length] = 0;
            Execve(arguments[0], arguments, variables);
        }
        finally
        {
            NativeMemory.Free(variables);
            foreach (nint pointer in owned) Marshal.FreeCoTaskMem(pointer);
        }
    }

    [LibraryImport("libc", EntryPoint = "execve", SetLastError = true)]
    private static partial int Execve(nint path, nint* argv, nint* envp);
}
