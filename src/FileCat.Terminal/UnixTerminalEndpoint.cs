using System.Runtime.InteropServices;

namespace FileCat.Terminal;

/// <summary>
/// Whether the session's terminal has gone: its PTY master closed (a terminal window shut, an SSH connection dropped). A
/// dead terminal can strand the toolkit's input loop, so the host watches for it instead of waiting for input to fail.
/// </summary>
internal static class UnixTerminalEndpoint
{
    private const short PollIn = 0x001, PollOut = 0x004;

    // POLLERR, POLLHUP and POLLNVAL, the same values on Linux and macOS. Linux reports them even with no events
    // requested; macOS only for a descriptor polled for input or output. On macOS 27.2 a slave whose master had closed
    // gave revents 0 with nothing requested, POLLIN|POLLHUP for POLLIN on standard input and POLLHUP for POLLOUT on
    // standard output, and it got SIGHUP. Polling reads nothing, so input bytes stay for the driver.
    private const short LostEvents = 0x008 | 0x010 | 0x020;

    internal static bool IsLost()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return false;
        return IsLost(0, 1);
    }

    /// <summary>The same check for a given input and output descriptor (a test's own PTY).</summary>
    internal static bool IsLost(int input, int output) => Hung(input, PollIn) || Hung(output, PollOut);

    internal static bool WaitForInput(int timeoutMilliseconds)
    {
        var entry = new PollEntry { Descriptor = 0, Requested = PollIn };
        return Poll(ref entry, 1, timeoutMilliseconds) > 0 && (entry.Observed & (PollIn | LostEvents)) == PollIn;
    }

    private static bool Hung(int descriptor, short requested)
    {
        var entry = new PollEntry { Descriptor = descriptor, Requested = requested };
        return Poll(ref entry, 1, 0) > 0 && (entry.Observed & LostEvents) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollEntry
    {
        internal int Descriptor;
        internal short Requested;
        internal short Observed;
    }

    // nfds_t is unsigned long on Linux and unsigned int on macOS; the count travels in a register either way.
    [DllImport("libc", EntryPoint = "poll")]
    private static extern int Poll(ref PollEntry entries, nuint count, int timeoutMilliseconds);
}
