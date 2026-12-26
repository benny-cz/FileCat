using System.Runtime.InteropServices;
using System.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

/// <summary>Consumes the acknowledgement outside Terminal.Gui. The next screen gets a fresh input decoder.</summary>
internal static class TerminalCommandInput
{
    internal static void WaitForKey()
    {
        if (Console.IsInputRedirected || UnixTerminalEndpoint.IsLost()) return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                WaitForWindowsKey();
                return;
            }
            // Use libc to interpret its own platform's termios layout. Both supported Unix layouts fit in this buffer.
            IntPtr previous = Marshal.AllocHGlobal(256);
            IntPtr raw = Marshal.AllocHGlobal(256);
            try
            {
                if (GetAttributes(0, previous) != 0 || GetAttributes(0, raw) != 0) return;
                MakeRaw(raw);
                if (SetAttributes(0, 0, raw) != 0) return;
                try
                {
                    Flush();
                    PromptForKey();
                    ConsumeKey(ReadByte);
                }
                finally { SetAttributes(0, 0, previous); }
            }
            finally
            {
                Marshal.FreeHGlobal(raw);
                Marshal.FreeHGlobal(previous);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        { /* Closing the terminal ends the acknowledgement. */ }
    }

    private static void PromptForKey()
    {
        // The raw mode passes a line feed on as it is: without the carriage return, whatever is written next would start
        // under the end of this line.
        ConsoleText.Write(ConsoleText.Target.Out, TerminalMsg.PressKeyToReturnText);
        Console.Out.Write("\r\n");
        Console.Out.Flush();
    }

    private static void WaitForWindowsKey()
    {
        const uint EnableVirtualTerminalInput = 0x0200;
        IntPtr input = GetStdHandle(-10);
        if (!GetConsoleMode(input, out uint mode) || !SetConsoleMode(input, mode & ~EnableVirtualTerminalInput)) return;
        try
        {
            Flush();
            PromptForKey();
            int pending = -1;
            ConsumeKey(timeout => ReadWindowsKey(input, timeout, ref pending));
        }
        finally { SetConsoleMode(input, mode); }
    }

    private static int ReadWindowsKey(IntPtr input, int timeout, ref int pending)
    {
        if (pending >= 0)
        {
            int value = pending;
            pending = -1;
            return value;
        }
        var clock = Stopwatch.StartNew();
        int remaining = timeout;
        // A genuine console arrow arrives as one record. A ConPTY escape prefix can arrive as text while the
        // remainder is still in flight, so feed that prefix through the same bounded decoder as Unix.
        while (WaitForSingleObject(input, remaining < 0 ? uint.MaxValue : (uint)remaining) == 0 &&
               ReadConsoleInput(input, out var record, 1, out uint count) && count == 1)
        {
            if (record.EventType == 1 && record.KeyDown != 0 && record.VirtualKey is not (0x10 or 0x11 or 0x12) and
                not (>= 0xa0 and <= 0xa5))
            {
                // ConPTY can translate an incomplete ESC [ or ESC O write to Alt plus its first character.
                // Keep that character in the decoder until the continuation arrives or the inter-byte timer expires.
                if ((record.Controls & 3) != 0 && record.Character is '[' or 'O')
                {
                    pending = record.Character;
                    return '\x1b';
                }
                return record.VirtualKey == 0x1b ? '\x1b' : record.Character <= 0x7f ? record.Character : 0;
            }
            if (timeout >= 0)
            {
                remaining = timeout - (int)clock.ElapsedMilliseconds;
                if (remaining <= 0) break;
            }
        }
        return -1;
    }

    private static int ReadByte(int timeout)
    {
        if (!UnixTerminalEndpoint.WaitForInput(timeout)) return -1;
        return Read(0, out byte value, 1) == 1 ? value : -1;
    }

    internal static void ConsumeKey(Func<int, int> read)
    {
        const int Escape = 27;
        const int InterByteTimeout = 500;
        int first = read(-1);
        if (first < 0) return;
        if (first == Escape)
        {
            first = read(InterByteTimeout);
            if (first is '[' or 'O')
            {
                int next = read(InterByteTimeout);
                if (first == '[' && next == '[') next = read(InterByteTimeout); // Linux console F1–F5
                for (int i = 0; i < 63 && next is >= 0x20 and < 0x40; i++)
                    next = read(InterByteTimeout);
                return;
            }
        }
        int remaining = first switch { >= 0xf0 and <= 0xf4 => 3, >= 0xe0 and <= 0xef => 2, >= 0xc2 and <= 0xdf => 1, _ => 0 };
        for (int i = 0; i < remaining; i++)
            if (read(InterByteTimeout) is < 0x80 or > 0xbf) break;
    }

    /// <summary>At most this many keys are offered to a read left waiting; each is followed by a short settle.</summary>
    internal const int ScreenReleaseOffers = 8;
    internal const int ScreenReleaseSettleMilliseconds = 30;

    /// <summary>
    /// Windows: satisfies a console read that the closed screen's input loop left waiting, before a command, an editor or
    /// the key prompt gets the terminal. Terminal.Gui 2.6 reads the console with ReadConsoleW whenever any input record
    /// waits, and the key-up of the key that started the handoff is a record without a character: that read then waits
    /// for the next key, and closing the screen does not end it. The next key, the program's first or the one at "Press a
    /// key to return to FileCat.", went to the closed screen (RC test, 18 December 2026: about one key in two in Windows
    /// 10's console). Cancelling the read (CancelIoEx) is not enough: the thread returns, but the console still completes
    /// the read with the next key. So the console is emptied, and a key no program sees is offered until a read no longer
    /// takes it at once; that key is then removed. The closed screen's loop ends once it finds the console empty, and what
    /// it read goes nowhere: its input queue closed with it. The toolkit reads standard input's handle, as this does.
    /// </summary>
    internal static void ReleaseScreenRead()
    {
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected) return;
        IntPtr input = GetStdHandle(-10);
        if (!GetConsoleMode(input, out _)) return;
        var offered = new[] { ReleaseKey };
        ReleaseScreenRead(() => FlushConsoleInputBuffer(input),
            () => WriteConsoleInput(input, offered, 1, out uint written) && written == 1,
            () => GetNumberOfConsoleInputEvents(input, out uint waiting) ? (int)waiting : -1, Thread.Sleep);
    }

    /// <summary>The release with the console's operations given; returns how many offered keys a waiting read took.</summary>
    internal static int ReleaseScreenRead(Func<bool> flush, Func<bool> offer, Func<int> waiting, Action<int> sleep)
    {
        flush();
        // The closed screen's loop, if it is not waiting in a read, sees the empty console and ends meanwhile.
        sleep(ScreenReleaseSettleMilliseconds);
        int taken = 0;
        for (int i = 0; i < ScreenReleaseOffers; i++)
        {
            if (!offer()) break;
            // A waiting read takes the key while it is written; one that stays means no read waits.
            if (waiting() != 0) break;
            taken++;
            sleep(ScreenReleaseSettleMilliseconds);
        }
        flush();
        return taken;
    }

    // A private-use character without a key: it means nothing to a program or to FileCat's keys.
    private static readonly ConsoleInputRecord ReleaseKey = new()
    {
        EventType = 1, KeyDown = 1, RepeatCount = 1, VirtualKey = 0xE7 /* VK_PACKET: a character, not a key */, Character = (char)0xE000,
    };

    internal static void Flush()
    {
        if (Console.IsInputRedirected) return;
        if (OperatingSystem.IsWindows())
        {
            IntPtr input = GetStdHandle(-10);
            if (!FlushConsoleInputBuffer(input)) return;
            // ConPTY can still be turning an already received paste or key sequence into console records.
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 120 && WaitForSingleObject(input, 35) == 0)
                if (!FlushConsoleInputBuffer(input)) break;
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            FlushTerminal(0, OperatingSystem.IsMacOS() ? 1 : 0); // TCIFLUSH
    }

    [DllImport("libc", EntryPoint = "tcgetattr")]
    private static extern int GetAttributes(int descriptor, IntPtr attributes);
    [DllImport("libc", EntryPoint = "tcsetattr")]
    private static extern int SetAttributes(int descriptor, int action, IntPtr attributes);
    [DllImport("libc", EntryPoint = "cfmakeraw")]
    private static extern void MakeRaw(IntPtr attributes);
    [DllImport("libc", EntryPoint = "read")]
    private static extern nint Read(int descriptor, out byte value, nuint count);
    [DllImport("libc", EntryPoint = "tcflush")]
    private static extern int FlushTerminal(int descriptor, int selector);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr input, out uint mode);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr input, uint mode);
    [DllImport("kernel32.dll", EntryPoint = "ReadConsoleInputW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadConsoleInput(IntPtr input, out ConsoleInputRecord record, uint length, out uint read);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushConsoleInputBuffer(IntPtr input);
    [DllImport("kernel32.dll", EntryPoint = "WriteConsoleInputW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsoleInput(IntPtr input, ConsoleInputRecord[] records, uint length, out uint written);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfConsoleInputEvents(IntPtr input, out uint count);

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct ConsoleInputRecord
    {
        [FieldOffset(0)] internal ushort EventType;
        [FieldOffset(4)] internal int KeyDown;
        [FieldOffset(8)] internal ushort RepeatCount;
        [FieldOffset(10)] internal ushort VirtualKey;
        [FieldOffset(14)] internal ushort Character;
        [FieldOffset(16)] internal uint Controls;
    }
}
