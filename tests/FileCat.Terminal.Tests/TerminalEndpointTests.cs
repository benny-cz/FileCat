using System.Runtime.InteropServices;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A terminal whose PTY master has closed is seen as lost on Linux and macOS, so a session ends instead of spinning in the
/// toolkit's input loop. macOS reports the hangup only for a descriptor polled for input or output (found when two orphaned
/// sessions on a Mac ran at full CPU and ignored SIGHUP and SIGTERM).
/// </summary>
public sealed class TerminalEndpointTests
{
    [Fact]
    public void A_closed_PTY_master_is_a_lost_terminal_and_a_live_one_is_not()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Assert.Skip("Unix pseudo-terminals."); return; }
        const int ReadWrite = 2;
        int noControllingTerminal = OperatingSystem.IsMacOS() ? 0x20000 : 0x100;
        int master = PosixOpenPt(ReadWrite | noControllingTerminal);
        Assert.True(master >= 0, $"posix_openpt: errno {Marshal.GetLastPInvokeError()}");
        int slave = -1;
        try
        {
            Assert.Equal(0, GrantPt(master));
            Assert.Equal(0, UnlockPt(master));
            string name = Marshal.PtrToStringUTF8(PtsName(master)) ?? throw new InvalidOperationException("ptsname failed");
            slave = Open(name, ReadWrite | noControllingTerminal);
            Assert.True(slave >= 0, $"open {name}: errno {Marshal.GetLastPInvokeError()}");
            Assert.False(UnixTerminalEndpoint.IsLost(slave, slave));
            // Typed input waiting for the driver is not a hangup, and polling leaves it unread.
            byte[] typed = "x\n"u8.ToArray();
            Assert.Equal(typed.Length, (int)Write(master, typed, (nuint)typed.Length));
            Assert.False(UnixTerminalEndpoint.IsLost(slave, slave));
            Assert.Equal(0, Close(master));
            master = -1;
            Assert.True(UnixTerminalEndpoint.IsLost(slave, slave));
        }
        finally
        {
            if (slave >= 0) Close(slave);
            if (master >= 0) Close(master);
        }
    }

    [DllImport("libc", EntryPoint = "posix_openpt", SetLastError = true)]
    private static extern int PosixOpenPt(int flags);

    [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)]
    private static extern int GrantPt(int descriptor);

    [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
    private static extern int UnlockPt(int descriptor);

    [DllImport("libc", EntryPoint = "ptsname", SetLastError = true)]
    private static extern IntPtr PtsName(int descriptor);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern nint Write(int descriptor, byte[] buffer, nuint count);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
}
