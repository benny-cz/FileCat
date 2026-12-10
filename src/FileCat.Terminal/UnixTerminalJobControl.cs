using System.Runtime.InteropServices;

namespace FileCat.Terminal;

/// <summary>Refuse suspend when no parent shell can put this process group back in the foreground.</summary>
internal static class UnixTerminalJobControl
{
    internal static bool CanSuspend()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return false;
        int group = GetProcessGroup(), foreground = GetForegroundGroup(0);
        if (group <= 0 || foreground != group) return false;
        int parent = GetParentProcess(), session = GetSession(0);
        int parentGroup = parent > 1 ? GetGroup(parent) : -1;
        return parent > 1 && session > 0 && GetSession(parent) == session &&
            parentGroup > 0 && parentGroup != group;
    }

    [DllImport("libc", EntryPoint = "getpgrp")]
    private static extern int GetProcessGroup();
    [DllImport("libc", EntryPoint = "tcgetpgrp", SetLastError = true)]
    private static extern int GetForegroundGroup(int descriptor);
    [DllImport("libc", EntryPoint = "getppid")]
    private static extern int GetParentProcess();
    [DllImport("libc", EntryPoint = "getsid", SetLastError = true)]
    private static extern int GetSession(int pid);
    [DllImport("libc", EntryPoint = "getpgid", SetLastError = true)]
    private static extern int GetGroup(int pid);
}
