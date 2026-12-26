using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The real clipboard (M-50). These run only where FILECAT_TEST_LIVE_CLIPBOARD=1 says this desktop's clipboard may be
/// overwritten: a disposable VM, a private X or Wayland server, or a CI account; never a person's own session. Copy path
/// goes through a session to the platform's route, and the platform's own reader gets back exactly the path.
/// </summary>
public sealed class TerminalSystemClipboardLiveTests
{
    private static readonly string Name = "live r" + (char)0xE9 + "sum" + (char)0xE9 + " " + (char)0x540D + ".txt";

    private static void RequireOptIn()
    {
        if (Environment.GetEnvironmentVariable("FILECAT_TEST_LIVE_CLIPBOARD") != "1")
            Assert.Skip("Set FILECAT_TEST_LIVE_CLIPBOARD=1 only where this desktop's clipboard may be overwritten.");
    }

    [Fact]
    public void Copy_path_puts_the_exact_path_on_the_linux_clipboard()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The Linux routes: wl-copy, xclip or xsel.");
        RequireOptIn();
        var (route, _, problem) = TerminalClipboard.Choose();
        Assert.True(route is TerminalClipboard.Route.WlCopy or TerminalClipboard.Route.Xclip or TerminalClipboard.Route.Xsel, problem);
        using var fixture = new TerminalSessionFixture("live-clip");
        string file = Path.Join(fixture.Source, Name);
        File.WriteAllText(file, "x");
        var session = fixture.Start();
        session.SystemClipboardWriter = TerminalClipboard.Write;
        Assert.True(fixture.WaitFor(frame => frame.Contains("live r", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copied the path to the clipboard (" + TerminalClipboard.Name(route) + ").",
            StringComparison.Ordinal)), fixture.Frame());
        string read = route switch
        {
            TerminalClipboard.Route.WlCopy => Output("wl-paste", "--no-newline"),
            TerminalClipboard.Route.Xclip => Output("xclip", "-selection", "clipboard", "-out"),
            _ => Output("xsel", "--clipboard", "--output"),
        };
        Assert.Equal(file, read);
    }

    [Fact]
    public void Copy_path_puts_the_exact_path_on_the_macos_pasteboard()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("The macOS route: pbcopy.");
        RequireOptIn();
        var (route, program, problem) = TerminalClipboard.Choose();
        Assert.True(route == TerminalClipboard.Route.Pbcopy, problem);
        // The session's own text: the private terminal fixture is Linux's, so this is the path a session would hand over.
        string path = Path.Join(Path.GetTempPath(), Name);
        Assert.Null(TerminalClipboard.Write(route, program, path));
        Assert.Equal(path, Output("pbpaste"));
    }

    [Fact]
    public void Copy_path_puts_the_exact_path_on_the_windows_clipboard()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The Win32 clipboard route."); return; }
        RequireOptIn();
        var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
        string file = Path.Join(paths.Left, Name);
        File.WriteAllText(file, "x");
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(pending.Enqueue);
        using var session = new LocalTerminalSession(paths, owner, jobFactory: (files, providers) =>
            new JobManager(files, providers, paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                mutationCoordinator: paths.MutationOwner));
        string Frame()
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(80, 24).AsMonospaceText();
        }
        session.SystemClipboardWriter = TerminalClipboard.Write;
        Assert.True(SpinWait.SpinUntil(() => Frame().Contains("live r", StringComparison.Ordinal), TimeSpan.FromSeconds(15)), Frame());
        session.OnKey(new KeyChord("End", KeyMods.None), null);
        session.OnKey(new KeyChord("C", KeyMods.Ctrl | KeyMods.Shift), null);
        Assert.True(SpinWait.SpinUntil(() => Frame().Contains("Copied the path to the clipboard (Windows clipboard).",
            StringComparison.Ordinal), TimeSpan.FromSeconds(15)), Frame());
        Assert.Equal(file, ReadWindowsClipboard());
    }

    private static string Output(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["LANG"] = "en_US.UTF-8";
        start.StandardOutputEncoding = new UTF8Encoding(false);
        using var process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(10_000));
        return text;
    }

    [SupportedOSPlatform("windows")]
    private static string ReadWindowsClipboard()
    {
        Assert.True(SpinWait.SpinUntil(() => OpenClipboard(0), TimeSpan.FromSeconds(2)));
        try
        {
            nint data = GetClipboardData(13);
            Assert.NotEqual(0, data);
            nint text = GlobalLock(data);
            try { return Marshal.PtrToStringUni(text) ?? ""; }
            finally { GlobalUnlock(data); }
        }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint memory);
}
