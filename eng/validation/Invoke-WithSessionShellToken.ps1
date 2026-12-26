# Dot-source to define Test-SessionShellTokenRoute and Invoke-WithSessionShellToken.
#
# A self-hosted CI runner on a Windows client that starts jobs elevated holds the elevated half of a UAC split token
# (elevation type 2). Enter-MediumIntegrityTestProcess.ps1 relabels such a token to medium integrity, but the token stays
# elevated: no ordinary FileCat process has a token like that, and FileCat's process identity checks (NtfsMetadataPeer)
# refuse it, so the permission and security-pipe tests that run only on Windows 11 x64 clients fail under it. GitHub's
# hosted x64 runners are Windows Server, where those tests skip.
#
# Such a runner sets FILECAT_CI_SESSION_SHELL_TOKEN=1. Test-SessionShellTokenRoute says whether this job takes that route,
# and Invoke-WithSessionShellToken runs a program under the session shell's own token: the UAC-filtered medium token of
# the same user in the same session (elevation type 3), the token an ordinary FileCat window has. The program writes to
# this process's standard handles, and it runs in a job object that ends whatever it leaves running when this process
# closes the job or is killed. Runners that do not opt in, GitHub's included, relabel their token as before.

# $true where the runner opted in and the job token is the elevated half of a split token; an opted-in runner whose session
# has no such shell fails here. $false otherwise: the caller relabels its own token.
function Test-SessionShellTokenRoute {
    if ($env:FILECAT_CI_SESSION_SHELL_TOKEN -ne '1') { return $false }
    if (-not $IsWindows) { throw 'FILECAT_CI_SESSION_SHELL_TOKEN=1 applies to Windows runners only.' }
    Initialize-FileCatCiSessionShell
    $type = [FileCatCiSessionShell]::JobElevationType()
    if ($type -ne 2) {
        Write-Host "CI test token: the job token is not the elevated half of a split token (elevation type $type); relabeling it"
        return $false
    }
    $reason = $null
    if ([FileCatCiSessionShell]::FindShell([ref]$reason) -eq 0) { throw "FILECAT_CI_SESSION_SHELL_TOKEN=1, but $reason." }
    return $true
}

function Initialize-FileCatCiSessionShell {
    if (-not ('FileCatCiSessionShell' -as [type])) {
        Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

public static class FileCatCiSessionShell
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimit limit, int length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr data, int length, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr duplicate);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string application, StringBuilder commandLine, uint flags,
        IntPtr environment, string directory, ref StartupInfo startup, out ProcessInformation information);

    private const uint ProcessQueryLimited = 0x1000, TokenQuery = 0x8, TokenDuplicate = 0x2, TokenAssignPrimary = 0x1, MaximumAllowed = 0x02000000;
    private const int TokenUser = 1, TokenElevationType = 18, TokenIntegrityLevel = 25;
    private const string MediumIntegrity = "S-1-16-8192";

    private static int ElevationType(IntPtr token)
    {
        IntPtr data = Marshal.AllocHGlobal(4);
        try
        {
            int length;
            if (!GetTokenInformation(token, TokenElevationType, data, 4, out length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation(TokenElevationType)");
            return Marshal.ReadInt32(data);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    // TokenUser and TokenIntegrityLevel both start with a SID_AND_ATTRIBUTES.
    private static string Sid(IntPtr token, int kind)
    {
        int length;
        GetTokenInformation(token, kind, IntPtr.Zero, 0, out length);
        if (length <= 0 || length > 4096) throw new InvalidOperationException("Token information " + kind + " has length " + length + ".");
        IntPtr data = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(token, kind, data, length, out length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation(" + kind + ")");
            return new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static bool IsFilteredMedium(IntPtr token, string user)
    {
        return ElevationType(token) == 3 && Sid(token, TokenIntegrityLevel) == MediumIntegrity && Sid(token, TokenUser) == user;
    }

    public static int JobElevationType()
    {
        IntPtr self;
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out self)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken");
        try { return ElevationType(self); }
        finally { CloseHandle(self); }
    }

    // The process id of this user's shell in this session with a UAC-filtered medium token, or 0 and why there is none.
    public static int FindShell(out string reason)
    {
        IntPtr self;
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out self)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken");
        int type;
        string user;
        try { type = ElevationType(self); user = Sid(self, TokenUser); }
        finally { CloseHandle(self); }
        if (type != 2)
        {
            reason = "the job token is not the elevated half of a UAC split token (elevation type " + type + ")";
            return 0;
        }
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process shell in Process.GetProcessesByName("explorer"))
        {
            using (shell)
            {
                if (shell.SessionId != session) continue;
                IntPtr process = OpenProcess(ProcessQueryLimited, false, shell.Id);
                if (process == IntPtr.Zero) continue;
                try
                {
                    IntPtr token;
                    if (!OpenProcessToken(process, TokenQuery, out token)) continue;
                    try
                    {
                        if (IsFilteredMedium(token, user))
                        {
                            reason = null;
                            return shell.Id;
                        }
                    }
                    finally { CloseHandle(token); }
                }
                finally { CloseHandle(process); }
            }
        }
        reason = "no explorer.exe of " + user + " with a UAC-filtered medium token runs in session " + session;
        return 0;
    }

    private static IntPtr Inheritable(int which, List<IntPtr> owned)
    {
        IntPtr handle = GetStdHandle(which);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return IntPtr.Zero;
        IntPtr copy;
        if (!DuplicateHandle(GetCurrentProcess(), handle, GetCurrentProcess(), out copy, 0, true, 2 /* DUPLICATE_SAME_ACCESS */))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateHandle(standard handle " + which + ")");
        owned.Add(copy);
        return copy;
    }

    // Starts the command line under the shell's token in a kill-on-close job; returns the process handle.
    public static IntPtr Start(int shellPid, string application, string commandLine, string directory, IDictionary environment,
        out IntPtr job, out int pid)
    {
        job = IntPtr.Zero;
        pid = 0;
        IntPtr self, shell = IntPtr.Zero, shellToken = IntPtr.Zero, token = IntPtr.Zero, block = IntPtr.Zero;
        string user;
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out self)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken");
        try { user = Sid(self, TokenUser); }
        finally { CloseHandle(self); }
        var owned = new List<IntPtr>();
        try
        {
            shell = OpenProcess(ProcessQueryLimited, false, shellPid);
            if (shell == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcess(shell " + shellPid + ")");
            if (!OpenProcessToken(shell, TokenQuery | TokenDuplicate | TokenAssignPrimary, out shellToken))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken(shell)");
            if (!DuplicateTokenEx(shellToken, MaximumAllowed, IntPtr.Zero, 2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out token))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx(shell)");
            if (!IsFilteredMedium(token, user)) throw new InvalidOperationException("The shell's token is no longer this user's UAC-filtered medium token.");

            var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in environment) variables[Convert.ToString(entry.Key)] = Convert.ToString(entry.Value);
            var text = new StringBuilder();
            foreach (var variable in variables) text.Append(variable.Key).Append('=').Append(variable.Value).Append('\0');
            text.Append('\0');
            block = Marshal.StringToHGlobalUni(text.ToString());

            var startup = new StartupInfo();
            startup.cb = Marshal.SizeOf(typeof(StartupInfo));
            startup.lpDesktop = "winsta0\\default";
            startup.dwFlags = 0x100 | 0x1; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW
            startup.wShowWindow = 0;       // SW_HIDE
            startup.hStdInput = Inheritable(-10, owned);
            startup.hStdOutput = Inheritable(-11, owned);
            startup.hStdError = Inheritable(-12, owned);

            ProcessInformation information;
            const uint Suspended = 0x4, UnicodeEnvironment = 0x400, NoWindow = 0x08000000;
            if (!CreateProcessWithTokenW(token, 0, application, new StringBuilder(commandLine), Suspended | UnicodeEnvironment | NoWindow,
                    block, directory, ref startup, out information))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessWithTokenW");
            try
            {
                job = CreateJobObjectW(IntPtr.Zero, null);
                if (job == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject");
                var limit = new ExtendedLimit();
                limit.Basic.LimitFlags = 0x2000 | 0x800; // KILL_ON_JOB_CLOSE | BREAKAWAY_OK
                if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref limit, Marshal.SizeOf(typeof(ExtendedLimit))))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject");
                if (!AssignProcessToJobObject(job, information.hProcess))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject");
                if (ResumeThread(information.hThread) == uint.MaxValue)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread");
            }
            catch
            {
                TerminateProcess(information.hProcess, 1);
                CloseHandle(information.hProcess);
                if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
                throw;
            }
            finally { CloseHandle(information.hThread); }
            pid = information.dwProcessId;
            return information.hProcess;
        }
        finally
        {
            foreach (IntPtr handle in owned) CloseHandle(handle);
            if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
            if (token != IntPtr.Zero) CloseHandle(token);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            if (shell != IntPtr.Zero) CloseHandle(shell);
        }
    }

    public static bool Wait(IntPtr process, uint milliseconds)
    {
        uint result = WaitForSingleObject(process, milliseconds);
        if (result == 0) return true;
        if (result == 0x102) return false; // WAIT_TIMEOUT
        throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject");
    }

    public static int ExitCode(IntPtr process)
    {
        uint code;
        if (!GetExitCodeProcess(process, out code)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetExitCodeProcess");
        return unchecked((int)code);
    }

    public static void Close(IntPtr handle) { if (handle != IntPtr.Zero) CloseHandle(handle); }
}
'@
    }
}

# Runs the program under the session shell's token and returns its exit code.
function Invoke-WithSessionShellToken {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$ArgumentList = @()
    )
    Initialize-FileCatCiSessionShell
    $reason = $null
    $shell = [FileCatCiSessionShell]::FindShell([ref]$reason)
    if ($shell -eq 0) { throw "The session shell's token is unavailable: $reason." }
    # CreateProcessWithTokenW takes at most 1024 command-line characters and test filters can be longer, so the command
    # travels in an environment variable that the started PowerShell removes before it runs the command.
    $environment = [Environment]::GetEnvironmentVariables()
    $environment['FILECAT_CI_SESSION_SHELL_COMMAND'] = [string](ConvertTo-Json -InputObject (@($FilePath) + @($ArgumentList)) -Compress)
    $pwsh = [Environment]::ProcessPath
    $script = '$c = ConvertFrom-Json -InputObject $env:FILECAT_CI_SESSION_SHELL_COMMAND -NoEnumerate; ' +
        'Remove-Item Env:FILECAT_CI_SESSION_SHELL_COMMAND; $a = @($c | Select-Object -Skip 1); & $c[0] @a; exit $LASTEXITCODE'
    $commandLine = "`"$pwsh`" -NoLogo -NoProfile -NonInteractive -Command `"$script`""
    $job = [IntPtr]::Zero
    $childId = 0
    $process = [FileCatCiSessionShell]::Start($shell, $pwsh, $commandLine, (Get-Location).ProviderPath, $environment, [ref]$job, [ref]$childId)
    Write-Host "CI test token: the session shell's UAC-filtered medium token (explorer.exe $shell); started process $childId"
    try {
        while (-not [FileCatCiSessionShell]::Wait($process, 1000)) { }
        return [FileCatCiSessionShell]::ExitCode($process)
    }
    finally {
        [FileCatCiSessionShell]::Close($process)
        # Closing the kill-on-close job ends whatever the program left running.
        [FileCatCiSessionShell]::Close($job)
    }
}
