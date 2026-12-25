using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FileCat.Terminal.Tests;

/// <summary>
/// RC test, 18 December 2026: in Windows 10's console about one key in two at "Press a key to return to FileCat." did
/// nothing, and a program started from filecat-tui could lose its first key. Terminal.Gui 2.6 reads the console with
/// ReadConsoleW whenever any input record waits; the key-up of the key that started the handoff has no character, so that
/// read waited on after the screen closed and took the next key. The console part runs in a console of its own: a test
/// process has none, or shares its runner's.
/// </summary>
public sealed class TerminalScreenReadReleaseTests
{
    private const string ChildVariable = "FILECAT_TEST_SCREEN_READ_RESULT";

    [Fact]
    public void A_console_read_the_closed_screen_left_waiting_does_not_take_the_next_key()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows console input."); return; }
        string runner = Path.Join(AppContext.BaseDirectory, "FileCat.Terminal.Tests.exe");
        Assert.True(File.Exists(runner), runner);
        string result = Path.Join(Path.GetTempPath(), "filecat-screen-read-" + Guid.NewGuid().ToString("N") + ".txt");
        // A new, hidden console for the child: shell execution gives a console program one of its own.
        Environment.SetEnvironmentVariable(ChildVariable, result);
        try
        {
            var start = new ProcessStartInfo(runner)
            {
                UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "-method " + typeof(TerminalScreenReadReleaseTests).FullName + "." +
                            nameof(Console_child_for_the_screen_read_release),
            };
            using var child = Process.Start(start) ?? throw new InvalidOperationException("The console child did not start.");
            if (!child.WaitForExit(120_000))
            {
                child.Kill(entireProcessTree: true);
                Assert.Fail("The console child did not finish within two minutes.");
            }
            Assert.True(File.Exists(result), $"The console child wrote no result (exit code {child.ExitCode}).");
            Assert.Equal("ok", File.ReadAllText(result));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ChildVariable, null);
            File.Delete(result);
        }
    }

    [Fact]
    public void Console_child_for_the_screen_read_release()
    {
        if (Environment.GetEnvironmentVariable(ChildVariable) is not { Length: > 0 } result)
        {
            Assert.Skip("Runs in a console of its own, started by the test above.");
            return;
        }
        string outcome;
        try { outcome = ReadThroughOwnConsole(); }
        catch (Exception ex) { outcome = "error: " + ex; }
        File.WriteAllText(result, outcome);
        Assert.Equal("ok", outcome);
    }

    [Fact]
    public void A_read_that_takes_the_offered_key_is_offered_another_until_one_stays()
    {
        var steps = new List<string>();
        int pending = 2; // the closed screen's read, then (racing) its loop's next read
        int taken = TerminalCommandInput.ReleaseScreenRead(
            () => { steps.Add("flush"); return true; },
            () => { steps.Add("offer"); return true; },
            () => pending-- > 0 ? 0 : 1,
            wait => steps.Add("settle " + wait));
        Assert.Equal(2, taken);
        string settle = "settle " + TerminalCommandInput.ScreenReleaseSettleMilliseconds;
        Assert.Equal(new[] { "flush", settle, "offer", settle, "offer", settle, "offer", "flush" }, steps);
    }

    [Fact]
    public void Without_a_waiting_read_the_offered_key_is_removed_and_nothing_else_happens()
    {
        var steps = new List<string>();
        int taken = TerminalCommandInput.ReleaseScreenRead(() => { steps.Add("flush"); return true; },
            () => { steps.Add("offer"); return true; }, () => 1, wait => steps.Add("settle"));
        Assert.Equal(0, taken);
        Assert.Equal(new[] { "flush", "settle", "offer", "flush" }, steps);
        // A console that refuses the key ends the release with the console emptied.
        steps.Clear();
        TerminalCommandInput.ReleaseScreenRead(() => { steps.Add("flush"); return true; }, () => false, () => 0, _ => { });
        Assert.Equal(new[] { "flush", "flush" }, steps);
        // A read that never stops taking keys is offered a bounded number.
        int offers = 0;
        Assert.Equal(TerminalCommandInput.ScreenReleaseOffers,
            TerminalCommandInput.ReleaseScreenRead(() => true, () => { offers++; return true; }, () => 0, _ => { }));
        Assert.Equal(TerminalCommandInput.ScreenReleaseOffers, offers);
    }

    private static string ReadThroughOwnConsole()
    {
        IntPtr input = GetStdHandle(-10);
        if (!GetConsoleMode(input, out uint original)) return "no console input";
        const uint ProcessedInput = 0x1, LineInput = 0x2, EchoInput = 0x4, ExtendedFlags = 0x80, VirtualTerminalInput = 0x200;
        // The mode Terminal.Gui's WindowsVTInputHelper sets while its screen is open.
        if (!SetConsoleMode(input, (original | VirtualTerminalInput | ExtendedFlags) & ~(ProcessedInput | LineInput | EchoInput)))
            return "the console refused virtual terminal input: " + Marshal.GetLastWin32Error();
        FlushConsoleInputBuffer(input);
        var screenKeys = new ConcurrentQueue<char>();
        int rounds = 0;
        using var closed = new CancellationTokenSource();
        var screen = new Thread(() =>
        {
            var buffer = new char[256];
            // Terminal.Gui 2.6's input loop (InputImpl.Run with WindowsVTInputHelper): ReadConsoleW whenever any record
            // waits; it looks for its cancellation only once the console is empty.
            while (true)
            {
                while (GetNumberOfConsoleInputEvents(input, out uint waiting) && waiting > 0)
                {
                    if (!ReadConsoleW(input, buffer, (uint)buffer.Length, out uint read, IntPtr.Zero) || read == 0) break;
                    for (int i = 0; i < read; i++) screenKeys.Enqueue(buffer[i]);
                }
                if (closed.IsCancellationRequested) return;
                Interlocked.Increment(ref rounds);
                Thread.Sleep(20);
            }
        }) { IsBackground = true, Name = "Screen input as Terminal.Gui 2.6 reads it" };
        screen.Start();
        // The key that starts the handoff: the screen reads it, then its key-up, which has no character.
        if (!Write(input, Key('R', 0x13, 'r', down: true))) return "could not write the first key: " + Marshal.GetLastWin32Error();
        if (!SpinWait.SpinUntil(() => screenKeys.Contains('r'), 5000)) return "the screen never read r";
        if (!Write(input, Key('R', 0x13, 'r', down: false))) return "could not write the key-up";
        if (!SpinWait.SpinUntil(() => GetNumberOfConsoleInputEvents(input, out uint left) && left == 0, 5000))
            return "the screen did not take the key-up";
        Thread.Sleep(100);
        int before = Volatile.Read(ref rounds);
        Thread.Sleep(200);
        if (Volatile.Read(ref rounds) != before)
            return "the key-up left no read waiting here, so this console cannot show the lost key";
        // The screen closes as Terminal.Gui's does: its loop is cancelled and the console mode restored.
        closed.Cancel();
        SetConsoleMode(input, original);
        TerminalCommandInput.ReleaseScreenRead();
        // The next key belongs to whatever reads next: a program, or FileCat's key prompt.
        if (!Write(input, Key('X', 0x2D, 'x', down: true))) return "could not write the next key";
        if (WaitForSingleObject(input, 3000) != 0)
            return "the next key went to the closed screen, which read: " + new string(screenKeys.ToArray());
        if (!ReadConsoleInput(input, out var record, 1, out uint count) || count != 1 || record.EventType != 1 ||
            record.KeyDown == 0 || record.Character != 'x')
            return $"the next reader got another record: type {record.EventType}, down {record.KeyDown}, character {(int)record.Character}";
        if (!screen.Join(3000)) return "the screen's input loop did not end";
        if (GetNumberOfConsoleInputEvents(input, out uint rest) && rest != 0) return $"{rest} records were left in the console";
        return screenKeys.Contains('x') ? "the closed screen read x as well" : "ok";
    }

    private static InputRecord Key(char virtualKey, ushort scanCode, char character, bool down) => new()
    {
        EventType = 1, KeyDown = down ? 1 : 0, RepeatCount = 1, VirtualKey = virtualKey, ScanCode = scanCode,
        Character = character,
    };

    private static bool Write(IntPtr input, InputRecord record) =>
        WriteConsoleInput(input, [record], 1, out uint written) && written == 1;

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] internal ushort EventType;
        [FieldOffset(4)] internal int KeyDown;
        [FieldOffset(8)] internal ushort RepeatCount;
        [FieldOffset(10)] internal ushort VirtualKey;
        [FieldOffset(12)] internal ushort ScanCode;
        [FieldOffset(14)] internal char Character;
        [FieldOffset(16)] internal uint Controls;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr input, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr input, uint mode);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushConsoleInputBuffer(IntPtr input);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfConsoleInputEvents(IntPtr input, out uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadConsoleW(IntPtr input, [Out] char[] buffer, uint length, out uint read, IntPtr control);
    [DllImport("kernel32.dll", EntryPoint = "WriteConsoleInputW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsoleInput(IntPtr input, InputRecord[] records, uint length, out uint written);
    [DllImport("kernel32.dll", EntryPoint = "ReadConsoleInputW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadConsoleInput(IntPtr input, out InputRecord record, uint length, out uint read);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
