using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>No test writes the real clipboard unless it sets a session's writer itself (M-50).</summary>
internal static class NoRealClipboard
{
#pragma warning disable CA2255 // The test assembly's own guard, in place before any session exists.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Install() =>
        LocalTerminalSession.DefaultSystemClipboardWriter = (_, _, _) => LocalizedText.Rendered("the tests never write the real clipboard.");
}

/// <summary>
/// Copy path, Copy name and Copy hash (M-50): the route each session takes, OSC 52 only over SSH and only when allowed,
/// the escaped form for names that could run or hide a command, and the keys on the panels and Checksums.
/// </summary>
public sealed class TerminalSystemClipboardTests
{
    internal static Func<string, string?> Env(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);
        return name => map.TryGetValue(name, out string? value) ? value : null;
    }

    /// <summary>What a session handed to its clipboard routes: a local writer, or the terminal (OSC 52).</summary>
    internal sealed class Copies
    {
        internal ConcurrentQueue<(TerminalClipboard.Route Route, string Text)> Local { get; } = new();
        internal ConcurrentQueue<string> Terminal { get; } = new();

        internal static Copies Attach(LocalTerminalSession session)
        {
            var copies = new Copies();
            session.SystemClipboardWriter = (route, _, text) => { copies.Local.Enqueue((route, text)); return null; };
            session.TerminalWriteRequested += copies.Terminal.Enqueue;
            return copies;
        }
    }

    /// <summary>A folder holding stand-ins for clipboard programs that record their arguments and input.</summary>
    private sealed class FakePrograms : IDisposable
    {
        internal FakePrograms(params string[] names)
        {
            Folder = Directory.CreateTempSubdirectory("filecat-clip-").FullName;
            foreach (string name in names)
            {
                string program = Path.Join(Folder, name);
                File.WriteAllText(program, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$0.args\"\nprintf '%s' \"$LC_ALL\" > \"$0.locale\"\ncat > \"$0.out\"\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        internal string Folder { get; }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }

    [Fact]
    public void Over_ssh_only_an_opted_in_osc52_route_exists()
    {
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "192.0.2.1 50000 192.0.2.2 22"));
            var (route, program, problem) = TerminalClipboard.Choose();
            Assert.Equal(TerminalClipboard.Route.None, route);
            Assert.Null(program);
            Assert.Equal("Nothing copied over SSH: FILECAT_OSC52=1 copies through your terminal with OSC 52.", problem);
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_TTY", "/dev/pts/3"), ("FILECAT_OSC52", "1"));
            Assert.Equal(TerminalClipboard.Route.Osc52, TerminalClipboard.Choose().Route);
            // An SSH session never fills the server's clipboard, even where a display and a clipboard program exist.
            using var programs = new FakePrograms("xclip", "pbcopy");
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "x"), ("DISPLAY", ":47"), ("PATH", programs.Folder));
            Assert.Equal(TerminalClipboard.Route.None, TerminalClipboard.Choose().Route);
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void A_local_session_takes_its_platforms_route_or_says_there_is_none()
    {
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env();
            var (route, program, problem) = TerminalClipboard.Choose();
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(TerminalClipboard.Route.Windows, route);
                return;
            }
            Assert.Equal(TerminalClipboard.Route.None, route);
            Assert.Null(program);
            Assert.Equal(OperatingSystem.IsMacOS()
                ? "Nothing copied: no pbcopy here; FILECAT_OSC52=1 copies through your terminal with OSC 52."
                : "Nothing copied: no graphical session here; FILECAT_OSC52=1 copies through your terminal with OSC 52.", problem);
            // Opted in, a session without a local route sends OSC 52 to its own terminal.
            TerminalHandoff.EnvironmentForTest.Value = Env(("FILECAT_OSC52", "on"));
            Assert.Equal(TerminalClipboard.Route.Osc52, TerminalClipboard.Choose().Route);
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void A_clipboard_program_another_account_can_change_is_refused_by_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The group-writable folder check is the Linux route's."); return; }
        using var programs = new FakePrograms("xclip");
        File.SetUnixFileMode(programs.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("PATH", programs.Folder), ("DISPLAY", ":47"));
            var (route, _, problem) = TerminalClipboard.Choose();
            Assert.Equal(TerminalClipboard.Route.None, route);
            Assert.StartsWith("Nothing copied: ", problem, StringComparison.Ordinal);
            Assert.Contains("can be changed by another account", problem, StringComparison.Ordinal);
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void A_unix_route_runs_the_trusted_program_with_the_exact_text_on_its_input()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("pbcopy, wl-copy, xclip and xsel are the Unix routes.");
        string name = OperatingSystem.IsMacOS() ? "pbcopy" : "xclip";
        using var programs = new FakePrograms(name);
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("PATH", programs.Folder), ("DISPLAY", ":47"));
            var (route, program, problem) = TerminalClipboard.Choose();
            Assert.True(route == (OperatingSystem.IsMacOS() ? TerminalClipboard.Route.Pbcopy : TerminalClipboard.Route.Xclip), problem);
            string text = "/tmp/r" + (char)0xE9 + "sum" + (char)0xE9 + " folder/report one.txt";
            Assert.Null(TerminalClipboard.Write(route, program, text));
            string fake = Path.Join(programs.Folder, name);
            // UTF-8 without a byte order mark or a line end: exactly the text.
            Assert.Equal(Encoding.UTF8.GetBytes(text), File.ReadAllBytes(fake + ".out"));
            Assert.Equal(OperatingSystem.IsMacOS() ? "\n" : "-selection\nclipboard\n-in\n", File.ReadAllText(fake + ".args"));
            // It reads the UTF-8 text in a UTF-8 locale, whatever the session's own locale is.
            Assert.Equal(OperatingSystem.IsMacOS() ? "en_US.UTF-8" : "C.UTF-8", File.ReadAllText(fake + ".locale"));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void The_osc52_sequence_is_exact()
    {
        Assert.Equal((char)0x1B + "]52;c;L3RtcC9h" + (char)0x07, TerminalClipboard.Osc52("/tmp/a"));
        string path = "/home/a b/r" + (char)0xE9 + "sum" + (char)0xE9 + ".txt";
        Assert.Equal((char)0x1B + "]52;c;" + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)) + (char)0x07,
            TerminalClipboard.Osc52(path));
    }

    [Theory]
    [InlineData(0x0A)]
    [InlineData(0x0D)]
    [InlineData(0x09)]
    [InlineData(0x1B)]
    [InlineData(0x7F)]
    [InlineData(0x85)]
    [InlineData(0x9B)]
    [InlineData(0x061C)]
    [InlineData(0x200E)]
    [InlineData(0x202E)]
    [InlineData(0x2066)]
    [InlineData(0x2069)]
    [InlineData(0xD800)]
    public void A_line_break_control_bidi_control_or_lone_surrogate_is_never_copied_raw(int code) =>
        Assert.True(TerminalClipboard.NeedsEscape("a" + (char)code + "b"));

    [Fact]
    public void Ordinary_names_and_paths_are_copied_raw()
    {
        Assert.False(TerminalClipboard.NeedsEscape("report one.txt"));
        Assert.False(TerminalClipboard.NeedsEscape(@"C:\Users\a\r" + (char)0xE9 + "sum" + (char)0xE9 + ".txt"));
        Assert.False(TerminalClipboard.NeedsEscape((char)0x540D + "前" + char.ConvertFromUtf32(0x1F431)));
    }

    [Fact]
    public void Copy_path_and_copy_name_hand_the_focused_items_exact_text_to_the_local_route()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-path");
        string file = Path.Join(fixture.Source, "report one.txt");
        File.WriteAllText(file, "x");
        using var programs = new FakePrograms("xclip");
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("PATH", programs.Folder), ("DISPLAY", ":47"));
            var copies = Copies.Attach(fixture.Start());
            Assert.True(fixture.WaitFor(frame => frame.Contains("report one.txt", StringComparison.Ordinal)));
            fixture.Key("End");
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Copied the path to the clipboard (xclip).", StringComparison.Ordinal)),
                fixture.Frame());
            var (route, text) = Assert.Single(copies.Local);
            Assert.Equal(TerminalClipboard.Route.Xclip, route);
            Assert.Equal(file, text);
            fixture.Key("N", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Copied the name to the clipboard (xclip).", StringComparison.Ordinal)),
                fixture.Frame());
            Assert.Equal("report one.txt", copies.Local.Last().Text);
            // On "..", the folder's own path. Nothing went to the terminal: this is a local session.
            fixture.Key("Home");
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return copies.Local.Count == 3; }, TimeSpan.FromSeconds(10)));
            Assert.Equal(fixture.Source, copies.Local.Last().Text);
            Assert.Empty(copies.Terminal);
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void A_name_with_an_escape_character_is_copied_in_its_escaped_form_and_the_message_says_so()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-escaped");
        string name = "evil" + (char)0x1B + "[2Jname" + (char)0x0A + "rm -rf ~.txt";
        File.WriteAllText(Path.Join(fixture.Source, name), "x");
        using var programs = new FakePrograms("xclip");
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("PATH", programs.Folder), ("DISPLAY", ":47"));
            var copies = Copies.Attach(fixture.Start());
            Assert.True(fixture.WaitFor(frame => frame.Contains("evil", StringComparison.Ordinal)));
            fixture.Key("End");
            fixture.Key("N", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Copied the name in escaped form to the clipboard (xclip)",
                StringComparison.Ordinal) && frame.Contains("bidi character", StringComparison.Ordinal)), fixture.Frame());
            string copied = Assert.Single(copies.Local).Text;
            Assert.Equal(TerminalText.Evidence(name), copied);
            Assert.DoesNotContain((char)0x1B, copied);
            Assert.DoesNotContain((char)0x0A, copied);
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return copies.Local.Count == 2; }, TimeSpan.FromSeconds(10)));
            Assert.Equal(TerminalText.BarePathEvidence(Path.Join(fixture.Source, name)), copies.Local.Last().Text);
            Assert.False(TerminalClipboard.NeedsEscape(copies.Local.Last().Text));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void Over_ssh_the_terminal_gets_the_exact_osc52_sequence_only_when_allowed()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-osc52");
        string file = Path.Join(fixture.Source, "plain.txt");
        File.WriteAllText(file, "x");
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "192.0.2.1 50000 192.0.2.2 22"), ("FILECAT_OSC52", "1"));
            var copies = Copies.Attach(fixture.Start());
            Assert.True(fixture.WaitFor(frame => frame.Contains("plain.txt", StringComparison.Ordinal)));
            fixture.Key("End");
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.Contains("Sent the path to your terminal's clipboard (OSC 52).", fixture.Frame(), StringComparison.Ordinal);
            Assert.Equal(TerminalClipboard.Osc52(file), Assert.Single(copies.Terminal));
            // Without FILECAT_OSC52 nothing is written to the terminal, and the person is told why.
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "192.0.2.1 50000 192.0.2.2 22"));
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.Contains("Nothing copied over SSH: FILECAT_OSC52=1", fixture.Frame(), StringComparison.Ordinal);
            Assert.Single(copies.Terminal);
            Assert.Empty(copies.Local);
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void The_actions_menu_lists_both_copies_and_runs_them()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-actions");
        File.WriteAllText(Path.Join(fixture.Source, "listed.txt"), "x");
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "x"), ("FILECAT_OSC52", "1"));
            var session = fixture.Start();
            // Without the kitty protocol Ctrl+Shift+C and Ctrl+Shift+N arrive as Ctrl+C and Ctrl+N (H-14): the menu lists both
            // entries without a key, as their route.
            session.Host = TerminalHost.Detect(_ => null, kittyKeyboard: false, macOS: false);
            var copies = Copies.Attach(session);
            Assert.True(fixture.WaitFor(frame => frame.Contains("listed.txt", StringComparison.Ordinal)));
            fixture.Key("End");
            fixture.Key("C");
            string menu = fixture.Frame(100, 60);
            Assert.Contains("Copy the path to the system clipboard", menu, StringComparison.Ordinal);
            Assert.DoesNotContain("Ctrl+Shift+C", menu, StringComparison.Ordinal);
            Assert.DoesNotContain("Ctrl+Shift+N", menu, StringComparison.Ordinal);
            fixture.Key("Escape");
            // A host that keeps no chord and has the kitty protocol: the menu shows every entry's own key.
            session.Host = TerminalHost.Detect(_ => null, kittyKeyboard: true, macOS: false);
            fixture.Key("C");
            menu = fixture.Frame(100, 60);
            Assert.Contains("Ctrl+Shift+C Copy the path to the system clipboard", menu, StringComparison.Ordinal);
            Assert.Contains("Ctrl+Shift+N Copy the name to the system clipboard", menu, StringComparison.Ordinal);
            for (int i = 0; i < 80 && !fixture.Frame(100, 60).Contains("> Ctrl+Shift+N", StringComparison.Ordinal); i++) fixture.Key("Down");
            fixture.Key("Enter");
            Assert.Equal(TerminalClipboard.Osc52("listed.txt"), Assert.Single(copies.Terminal));
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void On_checksums_up_and_down_pick_a_hash_and_F5_copies_exactly_that_hash()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-hash");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "abc");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "hello");
        string first = Convert.ToHexStringLower(SHA256.HashData("abc"u8));
        string second = Convert.ToHexStringLower(SHA256.HashData("hello"u8));
        try
        {
            TerminalHandoff.EnvironmentForTest.Value = Env(("SSH_CONNECTION", "x"), ("FILECAT_OSC52", "1"));
            var copies = Copies.Attach(fixture.Start());
            Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)));
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("Insert");
            fixture.Key("Insert");
            fixture.Key("H");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Done: 2 hashed", StringComparison.Ordinal)), fixture.Frame());
            string page = fixture.Frame();
            Assert.Contains("Up/Down Pick", page, StringComparison.Ordinal);
            Assert.Contains("F5 Copy hash", page, StringComparison.Ordinal);
            fixture.Key("F5");
            Assert.Contains("Sent the SHA-256 hash to your terminal's clipboard (OSC 52).", fixture.Frame(), StringComparison.Ordinal);
            Assert.Equal(TerminalClipboard.Osc52(first), Assert.Single(copies.Terminal));
            fixture.Key("Down");
            fixture.Key("F5");
            Assert.Equal(TerminalClipboard.Osc52(second), copies.Terminal.Last());
            // The message gives way to the verdict at the next key; the pick stays at the end.
            fixture.Key("Down");
            Assert.Contains("Type or paste an expected value", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("F5");
            Assert.Equal(3, copies.Terminal.Count);
            Assert.Equal(TerminalClipboard.Osc52(second), copies.Terminal.Last());
        }
        finally { TerminalHandoff.EnvironmentForTest.Value = null; }
    }

    [Fact]
    public void Help_documents_the_clipboard_routes_osc52_tmux_and_ctrl_c_two_meanings()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("copy-help");
        var session = fixture.Start();
        // A host that keeps no chord and carries Ctrl+Shift chords (the kitty protocol), so Help names them as they are.
        session.Host = TerminalHost.Detect(_ => null, kittyKeyboard: true, macOS: false);
        string atlas = string.Join(" ", session.HelpLinesForTests(400).Select(line => line.Text));
        Assert.Contains("FILECAT_OSC52=1", atlas, StringComparison.Ordinal);
        Assert.Contains("set -g set-clipboard on", atlas, StringComparison.Ordinal);
        Assert.Contains("never allow-passthrough", atlas, StringComparison.Ordinal);
        Assert.Contains("never reads it", atlas, StringComparison.Ordinal);
        Assert.Contains("Ctrl+C stops it instead", atlas, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Shift+C", atlas, StringComparison.Ordinal);
        Assert.Contains("F5 copies it", atlas, StringComparison.Ordinal);
    }
}
