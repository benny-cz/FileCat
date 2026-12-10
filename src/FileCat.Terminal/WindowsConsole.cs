using System.Runtime.InteropServices;

namespace FileCat.Terminal;

/// <summary>The Windows console checks and settings a terminal session needs before its driver starts.</summary>
internal static class WindowsConsole
{
    private const int StdInput = -10, StdOutput = -11;
    private const uint VirtualTerminalProcessing = 0x0004;

    /// <summary>
    /// True when standard output is a console that accepts virtual terminal sequences (Windows 10 1809 and later, Windows
    /// Terminal, an OpenSSH session's pseudo console). The console's mode is left as it was; the driver sets its own.
    /// </summary>
    internal static bool SupportsVirtualTerminal(out string? problem)
    {
        problem = null;
        if (!OperatingSystem.IsWindows()) return true;
        nint output = GetStdHandle(StdOutput), input = GetStdHandle(StdInput);
        if (!GetConsoleMode(output, out uint mode) || !GetConsoleMode(input, out _))
        {
            problem = "filecat-tui requires an interactive console (Windows Terminal, a console window or an SSH session with a terminal).";
            return false;
        }
        if ((mode & VirtualTerminalProcessing) != 0) return true;
        if (!SetConsoleMode(output, mode | VirtualTerminalProcessing))
        {
            problem = "This console cannot show virtual terminal sequences; filecat-tui needs Windows 10 version 1809 or later.";
            return false;
        }
        SetConsoleMode(output, mode);
        return true;
    }

    /// <summary>
    /// Whether standard output is a console that has or accepts VT processing (spec §3.5 step 7), probed as
    /// <see cref="SupportsVirtualTerminal"/> does, with the console's mode left as it was.
    /// </summary>
    internal static bool AcceptsVirtualTerminal() => OperatingSystem.IsWindows() && SupportsVirtualTerminal(out _);

    /// <summary>
    /// A local conhost session (spec §3.9): Windows, neither <c>WT_SESSION</c> nor <c>TERM_PROGRAM</c> set, outside SSH, and a
    /// console window that is visible. ConPTY hosts (Windows Terminal, an OpenSSH session) and ConEmu keep theirs hidden.
    /// Only there does the console's own color table hold the colors the person sees.
    /// </summary>
    internal static bool IsLocalConhost(Func<string, string?> env) =>
        OperatingSystem.IsWindows() && string.IsNullOrEmpty(env("WT_SESSION")) && string.IsNullOrEmpty(env("TERM_PROGRAM")) &&
        !ColorDepthDetector.InsideSsh(env) && ConsoleWindowVisible() == true;

    /// <summary>
    /// A pseudo console whose window is hidden, without <c>TERM_PROGRAM</c> and outside SSH: Windows Terminal reached through
    /// Windows' default-terminal setting, which sets no <c>WT_SESSION</c> (spec §3.6, a Check).
    /// </summary>
    internal static bool IsHiddenPseudoConsole(Func<string, string?> env) =>
        OperatingSystem.IsWindows() && string.IsNullOrEmpty(env("TERM_PROGRAM")) && !ColorDepthDetector.InsideSsh(env) &&
        ConsoleWindowVisible() == false;

    /// <summary>Whether this process's console window is visible; null without a console or off Windows.</summary>
    internal static bool? ConsoleWindowVisible()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            nint window = GetConsoleWindow();
            return window == 0 ? null : IsWindowVisible(window);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>
    /// The console's own 16 colors in ANSI order (index 1 red, 3 yellow, 4 blue, 6 cyan), and its default foreground and
    /// background, as <c>GetConsoleScreenBufferInfoEx</c> reports them; null where the console cannot say. The table is kept
    /// in console attribute order (1 blue, 3 cyan, 4 red, 6 yellow), so it is mapped here.
    /// </summary>
    internal static (int[] Ansi, int Foreground, int Background)? ReadColorTable()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var info = new ScreenBufferInfoEx { Size = (uint)Marshal.SizeOf<ScreenBufferInfoEx>(), ColorTable = new uint[16] };
            if (!GetConsoleScreenBufferInfoEx(GetStdHandle(StdOutput), ref info) || info.ColorTable is not { Length: 16 } table)
                return null;
            static int Rgb(uint colorRef) => (int)((colorRef & 0xFF) << 16 | (colorRef & 0xFF00) | (colorRef >> 16 & 0xFF));
            var ansi = new int[16];
            for (int i = 0; i < 16; i++) ansi[i] = Rgb(table[ConsoleIndex(i)]);
            int foreground = Rgb(table[info.Attributes & 0xF]), background = Rgb(table[info.Attributes >> 4 & 0xF]);
            return (ansi, foreground, background);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>The console attribute index that holds ANSI index <paramref name="ansi"/>: red and blue, cyan and yellow swap.</summary>
    internal static int ConsoleIndex(int ansi) => (ansi & 8) | ((ansi & 7) switch { 1 => 4, 3 => 6, 4 => 1, 6 => 3, var same => same });

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenBufferInfoEx
    {
        public uint Size;
        public short SizeX, SizeY, CursorX, CursorY;
        public ushort Attributes;
        public short Left, Top, Right, Bottom, MaximumX, MaximumY;
        public ushort PopupAttributes;
        public int FullscreenSupported;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public uint[] ColorTable;
    }

    /// <summary>Use UTF-8 for console input and output while the session runs; disposing restores the code pages.</summary>
    internal static IDisposable UseUtf8()
    {
        if (!OperatingSystem.IsWindows()) return new Restore(0, 0);
        uint input = GetConsoleCP(), output = GetConsoleOutputCP();
        SetConsoleCP(65001);
        SetConsoleOutputCP(65001);
        return new Restore(input, output);
    }

    private sealed class Restore(uint input, uint output) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0 || input == 0 || output == 0) return;
            SetConsoleCP(input);
            SetConsoleOutputCP(output);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(nint handle, out uint mode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(nint handle, uint mode);
    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleCP();
    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleOutputCP();
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCP(uint codePage);
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleOutputCP(uint codePage);
    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleScreenBufferInfoEx(nint handle, ref ScreenBufferInfoEx info);
}
