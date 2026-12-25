using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.Inspect;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows.Tests;

// The verifier's own start, observed: what it starts, and what of it is left once a check ends.
public sealed partial class CabinetTrustVerifierTests
{
    [Fact]
    public async Task The_native_helper_s_process_job_and_pipes_are_released_after_a_check_a_time_out_and_a_cancellation()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows trust API.");
        var ct = TestContext.Current.CancellationToken;
        string helper = ShellHostClient.FindExecutable() ?? throw new FileNotFoundException("Shell helper is missing.");
        // The worker probe in trust mode sends the ready frame and then never answers.
        string silent = RestrictedProcessLowTokenTests.WorkerProbe;

        // A check: FileCat's helper answers and exits by itself.
        using (var source = Unsigned())
        using (var observed = new ObservedStart())
        {
            using (var lease = new CabinetTrustVerifier(helper, observed.Start).TryAcquire(source, ct, out _))
                Assert.Equal(new SignatureTrustResult(SignatureTrustOutcome.Checked, unchecked((int)0x800B0100), null),
                    lease!.Verify(ReadOnlyMemory<byte>.Empty, ct));
            observed.AssertReleased(exitCode: 0);
        }

        // A time-out: the job ends the helper (exit code 1).
        using (var source = Unsigned())
        using (var observed = new ObservedStart())
        {
            using (var lease = new CabinetTrustVerifier(silent, observed.Start).TryAcquire(source, ct, out _))
            {
                var check = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, ct));
                Assert.Equal(new SignatureTrustResult(SignatureTrustOutcome.TimedOut, 0, null), await check.WaitAsync(TimeSpan.FromSeconds(60), ct));
            }
            observed.AssertReleased(exitCode: 1);
        }

        // A cancellation while the helper is silent.
        using (var source = Unsigned())
        using (var observed = new ObservedStart())
        using (var cancel = new CancellationTokenSource())
        {
            using (var lease = new CabinetTrustVerifier(silent, observed.Start).TryAcquire(source, ct, out _))
            {
                var check = OwnThread(() => lease!.Verify(ReadOnlyMemory<byte>.Empty, cancel.Token));
                Assert.True(observed.Started.Wait(TimeSpan.FromSeconds(30), ct), "The helper did not start.");
                await Task.Delay(500, ct);
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(TimeSpan.FromSeconds(5), ct));
            }
            observed.AssertReleased(exitCode: 1);
        }
    }

    /// <summary>The integrity level of a process's token, as a SID ("S-1-16-4096" is low).</summary>
    private static string IntegrityOf(int processId)
    {
        nint process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out nint token)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                GetTokenInformation(token, 25 /* TokenIntegrityLevel */, 0, 0, out int needed);
                nint data = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!GetTokenInformation(token, 25, data, needed, out _)) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    return new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value;
                }
                finally { Marshal.FreeHGlobal(data); }
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    /// <summary>The volume GUID path of an open file, as the lease names it to the helper.</summary>
    private static unsafe string FinalGuidPath(SafeFileHandle file)
    {
        char* chars = stackalloc char[32768];
        uint length = GetFinalPathNameByHandleW(file, chars, 32768, 1 /* VOLUME_NAME_GUID | FILE_NAME_NORMALIZED */);
        if (length == 0 || length >= 32768) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new string(chars, 0, (int)length);
    }

    /// <summary>
    /// The verifier's own start (an adapter over <c>RestrictedProcess.Start</c> with a strictly low-integrity token, a
    /// job and a memory cap), observed: the process it started, a handle that keeps that process's object for the checks
    /// after it ended, and the parent's ends of its pipes.
    /// </summary>
    private sealed class ObservedStart : IDisposable
    {
        internal static Func<string, string, ITrustHelper> Default { get; } = (Func<string, string, ITrustHelper>)(
            typeof(CabinetTrustVerifier).GetField("_start", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(CabinetTrustVerifier), "_start")).GetValue(new CabinetTrustVerifier("unused"))!;

        /// <summary>The restricted process of a helper the default start returned.</summary>
        internal static RestrictedProcess Process(ITrustHelper helper)
        {
            Assert.Equal("NativeTrustHelper", helper.GetType().Name);
            return (RestrictedProcess)(helper.GetType().GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(helper.GetType().Name, "process")).GetValue(helper)!;
        }

        private nint _pin;
        private int _processId;
        private SafeFileHandle? _input, _output;
        private Exception? _failure;

        internal ManualResetEventSlim Started { get; } = new(false);

        internal ITrustHelper Start(string executable, string arguments)
        {
            var helper = Default(executable, arguments);
            try
            {
                _processId = Process(helper).ProcessId;
                _pin = OpenProcess(Synchronize | QueryLimitedInformation, false, _processId);
                if (_pin == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                _input = ((FileStream)helper.Input).SafeFileHandle;
                _output = ((FileStream)helper.Output).SafeFileHandle;
            }
            catch (Exception error) { _failure = error; }
            Started.Set();
            return helper;
        }

        /// <summary>
        /// The helper's process ended with <paramref name="exitCode"/>, and within 10 seconds no handle of this process
        /// refers to it, to one of its threads or to its job, and the parent's ends of its pipes are closed.
        /// </summary>
        internal void AssertReleased(uint exitCode)
        {
            Assert.True(Started.IsSet, "The verifier started no helper.");
            Assert.Null(_failure);
            // A loaded runner once took longer than 10 seconds to see the helper end (CI, 17 December 2026).
            Assert.Equal(0u, WaitForSingleObject(_pin, 30_000));
            Assert.True(GetExitCodeProcess(_pin, out uint code));
            Assert.Equal(exitCode, code);
            var clock = Stopwatch.StartNew();
            string[] held;
            while ((held = Held()).Length != 0 && clock.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(50);
            Assert.Empty(held);
        }

        private string[] Held()
        {
            var held = new List<string>();
            if (!_input!.IsClosed) held.Add("the parent's end of the helper's input");
            if (!_output!.IsClosed) held.Add("the parent's end of the helper's output");
            var types = HandleTypes.Value;
            foreach (var (value, type) in OwnHandles())
            {
                if (value == _pin) continue;
                if (type == types.Process && GetProcessId(value) == _processId) held.Add($"process handle 0x{value:X}");
                else if (type == types.Thread && GetProcessIdOfThread(value) == _processId) held.Add($"thread handle 0x{value:X}");
                else if (type == types.Job && IsProcessInJob(_pin, value, out bool inJob) && inJob) held.Add($"job handle 0x{value:X}");
            }
            return [.. held];
        }

        public void Dispose()
        {
            if (_pin != 0) CloseHandle(_pin);
            _pin = 0;
            Started.Dispose();
        }
    }

    /// <summary>The object type numbers of a process, a thread and a job in this process's handle table.</summary>
    private static readonly Lazy<(uint Process, uint Thread, uint Job)> HandleTypes = new(() =>
    {
        nint process = OpenProcess(QueryLimitedInformation, false, Environment.ProcessId);
        nint thread = OpenThread(0x0800 /* THREAD_QUERY_LIMITED_INFORMATION */, false, GetCurrentThreadId());
        nint job = CreateJobObjectW(0, 0);
        try
        {
            if (process == 0 || thread == 0 || job == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var types = OwnHandles().ToDictionary(handle => handle.Value, handle => handle.Type);
            return (types[process], types[thread], types[job]);
        }
        finally
        {
            if (process != 0) CloseHandle(process);
            if (thread != 0) CloseHandle(thread);
            if (job != 0) CloseHandle(job);
        }
    });

    /// <summary>This process's handles with their object type numbers (ProcessHandleInformation).</summary>
    private static unsafe List<(nint Value, uint Type)> OwnHandles()
    {
        for (int size = 1 << 16; ;)
        {
            byte[] buffer = new byte[size];
            int status, needed;
            fixed (byte* data = buffer) status = NtQueryInformationProcess(-1, 51 /* ProcessHandleInformation */, data, size, out needed);
            if (status == unchecked((int)0xC0000004)) // STATUS_INFO_LENGTH_MISMATCH
            {
                size = Math.Max(size * 2, needed + 4096);
                continue;
            }
            if (status < 0) throw new Win32Exception(RtlNtStatusToDosError(status));
            // PROCESS_HANDLE_SNAPSHOT_INFORMATION: the count and a reserved word; then for each handle its value, its handle
            // and pointer counts (each a pointer wide), its granted access, its object type number, its attributes and a
            // reserved word.
            int word = IntPtr.Size, entry = 3 * word + 16;
            long count = word == 8 ? BitConverter.ToInt64(buffer, 0) : BitConverter.ToInt32(buffer, 0);
            var handles = new List<(nint, uint)>(checked((int)count));
            for (long i = 0; i < count; i++)
            {
                int at = checked(2 * word + (int)i * entry);
                nint value = word == 8 ? (nint)BitConverter.ToInt64(buffer, at) : BitConverter.ToInt32(buffer, at);
                handles.Add((value, BitConverter.ToUInt32(buffer, at + 3 * word + 4)));
            }
            return handles;
        }
    }

    private const uint Synchronize = 0x00100000, QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetProcessId(nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetProcessIdOfThread(nint thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(nint process, nint job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint size, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(nint token, int kind, nint data, int size, out int needed);

    [DllImport("ntdll.dll")]
    private static extern unsafe int NtQueryInformationProcess(nint process, int kind, void* data, int size, out int needed);

    [DllImport("ntdll.dll")]
    private static extern int RtlNtStatusToDosError(int status);
}
