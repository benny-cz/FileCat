using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FileCat.Core.Tests;

/// <summary>
/// The processor time the calling thread has used, user and kernel: the work it did, without the time it waited for a
/// processor. A shared runner's other jobs and the suite's parallel classes stretch the wall clock of a timed piece of
/// work, not this. Windows counts it in scheduler ticks (15.6 ms by default), Linux and macOS finer.
/// </summary>
internal static partial class ThreadProcessorTime
{
    public static TimeSpan Now()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)) throw new Win32Exception();
            return TimeSpan.FromTicks(kernel + user);
        }
        // CLOCK_THREAD_CPUTIME_ID is 16 on macOS and 3 on Linux.
        if (ClockGetTime(OperatingSystem.IsMacOS() ? 16 : 3, out var time) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return TimeSpan.FromTicks(time.Seconds * TimeSpan.TicksPerSecond + time.Nanoseconds / 100);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    // The four times are FILETIMEs, in 100 ns units.
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadTimes(nint thread, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("libc", EntryPoint = "clock_gettime", SetLastError = true)]
    private static partial int ClockGetTime(int clock, out TimeSpec time);
}
