using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FileCat.Terminal;

/// <summary>
/// Puts text the person asked to copy on the system clipboard, write-only (M-50): FileCat never reads the clipboard,
/// because reading it can leak what other programs put there. A local session writes it directly: the Win32 clipboard,
/// pbcopy, wl-copy, or xclip or xsel, each a program that passes the editor handoff's trust check. Over SSH those would
/// fill the server's clipboard, not the person's, so only OSC 52 can reach theirs, and only when FILECAT_OSC52=1 turns it
/// on: the terminal FileCat runs in then puts the text on its own clipboard (in tmux, set-clipboard on). This is the
/// terminal plan's one exception to "no external clipboard side effects": text the person asked for, never provider
/// content on its own.
/// </summary>
internal static class TerminalClipboard
{
    internal enum Route { None, Windows, Pbcopy, WlCopy, Xclip, Xsel, Osc52 }

    private static string? Variable(string name) =>
        (TerminalHandoff.EnvironmentForTest.Value ?? Environment.GetEnvironmentVariable)(name);

    /// <summary>A session reached over SSH: its local clipboard programs would fill the server's clipboard.</summary>
    internal static bool Remote => Variable("SSH_CONNECTION") is { Length: > 0 } || Variable("SSH_TTY") is { Length: > 0 };

    /// <summary>OSC 52 is opt-in: a terminal without it ignores the sequence, and a terminal may keep what it was sent.</summary>
    internal static bool Osc52Allowed => Variable("FILECAT_OSC52")?.Trim().ToLowerInvariant() is "1" or "on" or "yes" or "true";

    /// <summary>The route's name in messages.</summary>
    internal static string Name(Route route) => route switch
    {
        Route.Windows => "Windows clipboard",
        Route.Pbcopy => "pbcopy",
        Route.WlCopy => "wl-copy",
        Route.Xclip => "xclip",
        Route.Xsel => "xsel",
        Route.Osc52 => "OSC 52",
        _ => "none",
    };

    /// <summary>How text reaches the clipboard here, the program that writes it (when one does), or why nothing can.</summary>
    internal static (Route Route, string? Program, string Problem) Choose()
    {
        if (Remote)
            return Osc52Allowed ? (Route.Osc52, null, "") :
                (Route.None, null, "Nothing copied over SSH: FILECAT_OSC52=1 copies through your terminal with OSC 52.");
        if (OperatingSystem.IsWindows()) return (Route.Windows, null, "");
        // A program found but refused by the trust check is reported as such: "not found" would send the person looking.
        string? untrusted = null;
        string? Find(string command)
        {
            if (TerminalHandoff.Resolve(command, out string problem) is { } program) return program;
            if (!problem.EndsWith(NotFound, StringComparison.Ordinal)) untrusted ??= problem;
            return null;
        }
        bool wayland = Variable("WAYLAND_DISPLAY") is { Length: > 0 }, x11 = Variable("DISPLAY") is { Length: > 0 };
        if (OperatingSystem.IsMacOS())
        {
            if (Find("pbcopy") is { } pbcopy) return (Route.Pbcopy, pbcopy, "");
        }
        else
        {
            if (wayland && Find("wl-copy") is { } wlCopy) return (Route.WlCopy, wlCopy, "");
            if (x11 && Find("xclip") is { } xclip) return (Route.Xclip, xclip, "");
            if (x11 && Find("xsel") is { } xsel) return (Route.Xsel, xsel, "");
        }
        if (Osc52Allowed) return (Route.Osc52, null, "");
        if (untrusted is not null) return (Route.None, null, "Nothing copied: " + untrusted);
        string missing = OperatingSystem.IsMacOS() ? "no pbcopy" : wayland || x11 ? "no wl-copy, xclip or xsel" : "no graphical session";
        return (Route.None, null, $"Nothing copied: {missing} here; FILECAT_OSC52=1 copies through your terminal with OSC 52.");
    }

    /// <summary>The end of <see cref="TerminalHandoff.Resolve"/>'s answer when no PATH entry holds the program.</summary>
    private const string NotFound = "was not found on an absolute PATH entry.";

    /// <summary>
    /// Whether the text must not be copied raw (M-50): a line break, tab or other C0 control, DEL, a C1 control or a bidi
    /// control (the screen's own guard, <see cref="TerminalFrame.IsUnsafe"/>), or half of a surrogate pair, which no UTF-8
    /// clipboard can hold. Pasted into a shell, a line break runs what precedes it and a bidi control hides the real order.
    /// </summary>
    internal static bool NeedsEscape(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (TerminalFrame.IsUnsafe(c)) return true;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return true;
        }
        return false;
    }

    /// <summary>The OSC 52 sequence that asks the terminal to put <paramref name="text"/> on its clipboard (c), BEL-ended.</summary>
    internal static string Osc52(string text) =>
        (char)0x1B + "]52;c;" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + (char)0x07;

    /// <summary>Writes the text through a local route; null when it is on the clipboard, else why not.</summary>
    internal static string? Write(Route route, string? program, string text)
    {
        try
        {
            return route switch
            {
                Route.Windows when OperatingSystem.IsWindows() => WriteWindows(text),
                Route.Pbcopy or Route.WlCopy when program is not null => Run(program, [], text),
                Route.Xclip when program is not null => Run(program, ["-selection", "clipboard", "-in"], text),
                Route.Xsel when program is not null => Run(program, ["--clipboard", "--input"], text),
                _ => "this route does not write locally.",
            };
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return error.Message;
        }
    }

    /// <summary>
    /// Runs a clipboard program with the text on its standard input. Its output goes to pipes FileCat closes unread, never to
    /// the screen; wl-copy, xclip and xsel leave a child behind that serves the clipboard until something replaces it.
    /// </summary>
    private static string? Run(string program, string[] arguments, string text)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // The text goes in as UTF-8, so the program reads it in a UTF-8 locale: without one, pbcopy took the bytes as
        // MacRoman (a live check found "résumé" pasted back as "r√©sum√©"), as a session started with LANG unset would.
        start.Environment["LC_ALL"] = OperatingSystem.IsMacOS() ? "en_US.UTF-8" : "C.UTF-8";
        using var process = Process.Start(start) ?? throw new IOException(Path.GetFileName(program) + " did not start.");
        using (var stdin = process.StandardInput.BaseStream) stdin.Write(new UTF8Encoding(false).GetBytes(text));
        if (!process.WaitForExit(3000))
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            return Path.GetFileName(program) + " did not finish within 3 seconds.";
        }
        return process.ExitCode == 0 ? null : $"{Path.GetFileName(program)} exited with code {process.ExitCode}.";
    }

    /// <summary>
    /// CF_UNICODETEXT through a message-only window of FileCat's own: EmptyClipboard makes the window that opened the
    /// clipboard its owner, and with no window SetClipboardData fails. The window is destroyed at once, so no other
    /// program's EmptyClipboard waits on a thread that does not pump messages; the text stays on the clipboard.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static string? WriteWindows(string text)
    {
        nint window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        if (window == 0) return $"no clipboard window (error {Marshal.GetLastWin32Error()}).";
        try
        {
            bool open = false;
            for (int attempt = 0; attempt < 10 && !(open = OpenClipboard(window)); attempt++) Thread.Sleep(20);
            if (!open) return "another program holds the clipboard.";
            try
            {
                if (!EmptyClipboard()) return $"the clipboard could not be emptied (error {Marshal.GetLastWin32Error()}).";
                nint memory = GlobalAlloc(0x0002, (nuint)((text.Length + 1) * 2));
                if (memory == 0) return "no memory for the clipboard text.";
                nint target = GlobalLock(memory);
                if (target == 0) { GlobalFree(memory); return "the clipboard text could not be written."; }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                    Marshal.WriteInt16(target, text.Length * 2, 0);
                }
                finally { GlobalUnlock(memory); }
                // Once SetClipboardData takes the memory, the system owns it.
                if (SetClipboardData(13, memory) == 0)
                {
                    int error = Marshal.GetLastWin32Error();
                    GlobalFree(memory);
                    return $"the clipboard refused the text (error {error}).";
                }
                return null;
            }
            finally { CloseClipboard(); }
        }
        finally { DestroyWindow(window); }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint format, nint memory);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint memory);
}
