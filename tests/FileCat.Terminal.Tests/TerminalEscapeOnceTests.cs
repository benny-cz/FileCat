using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>
/// H-17: a message is escaped exactly once. Statuses and page messages that FileCat makes of evidence (a path as
/// PathEvidence writes it, a name as NameEvidence does, outside text through Evidence) are shown as they are made; the
/// others are escaped once as they are drawn. A name's '\' then reads \\, never \\\\.
/// </summary>
public sealed class TerminalEscapeOnceTests
{
    private const string Once = @"back\\slash", Twice = @"back\\\\slash";

    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    /// <summary>The rows of a wide frame that hold <paramref name="text"/>.</summary>
    private static string[] Rows(TerminalSessionFixture fixture, string text) =>
        [.. fixture.Frame(220, 24).Split('\n').Where(row => row.Contains(text, StringComparison.Ordinal))];

    [Fact]
    public void Hotlist_messages_show_each_escape_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-hotlist");
        Directory.CreateDirectory(Path.Join(fixture.Source, @"back\slash"));
        File.WriteAllText(Path.Join(fixture.Source, @"back\slash", "inner.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("slash", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.txt", StringComparison.Ordinal)), fixture.Frame());
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added ", StringComparison.Ordinal)), fixture.Frame());
        string added = Assert.Single(Rows(fixture, "Added "));
        Assert.Contains(Once + "\".", added, StringComparison.Ordinal);
        Assert.DoesNotContain(Twice, added, StringComparison.Ordinal);
        fixture.Key("D");
        string removed = Assert.Single(Rows(fixture, "Removed "));
        Assert.Contains(Once + "\".", removed, StringComparison.Ordinal);
        Assert.DoesNotContain(Twice, removed, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_search_messages_show_each_escape_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-help");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F1");
        session.OnKey(new KeyChord("/", KeyMods.None), "/");
        fixture.Type(@"zq\zq");
        fixture.Key("Enter");
        string row = Assert.Single(Rows(fixture, "Not in this Help: "));
        Assert.Contains(@"Not in this Help: zq\\zq", row, StringComparison.Ordinal);
        Assert.DoesNotContain(@"zq\\\\zq", row, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disk_images_reading_status_shows_each_escape_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-image");
        File.WriteAllBytes(Path.Join(fixture.Source, @"disk\1.img"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("1.img", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("R");
        // While the image is read the status names it as NameEvidence writes it: drawn before the outcome is taken.
        string reading = Assert.Single(session.Render(220, 24).AsMonospaceText().Split('\n'),
            row => row.Contains("Reading the volumes of", StringComparison.Ordinal));
        Assert.Contains(@"""disk\\1.img"" read-only", reading, StringComparison.Ordinal);
        Assert.DoesNotContain(@"disk\\\\1.img", reading, StringComparison.Ordinal);
        fixture.WaitIdle(() => !session.StatusForTests.StartsWith("Reading the volumes", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clipboard_failure_shows_each_escape_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-clipboard");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "x");
        string programs = Directory.CreateTempSubdirectory("filecat-clip-once-").FullName;
        try
        {
            string xclip = Path.Join(programs, "xclip");
            File.WriteAllText(xclip, "#!/bin/sh\ncat > /dev/null\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(xclip, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            TerminalHandoff.EnvironmentForTest.Value = TerminalSystemClipboardTests.Env(("PATH", programs), ("DISPLAY", ":47"));
            var session = fixture.Start();
            // The clipboard program's failure, outside text, is escaped once where the message is made.
            session.SystemClipboardWriter = (_, _, _) => LocalizedText.Rendered(@"no clipboard at back\slash");
            Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            fixture.Key("C", KeyMods.Ctrl | KeyMods.Shift);
            Assert.True(fixture.WaitFor(frame => frame.Contains("was not copied", StringComparison.Ordinal)), fixture.Frame());
            string row = Assert.Single(Rows(fixture, "was not copied"));
            Assert.Contains("The path was not copied: no clipboard at " + Once, row, StringComparison.Ordinal);
            Assert.DoesNotContain(Twice, row, StringComparison.Ordinal);
        }
        finally
        {
            TerminalHandoff.EnvironmentForTest.Value = null;
            Directory.Delete(programs, recursive: true);
        }
    }

    [Fact]
    public void A_key_files_problem_at_startup_shows_each_escape_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-keys");
        File.WriteAllText(Path.Join(fixture.Root, TerminalKeyOverrides.FileName), "{ \"no\\\\such\": [\"F5\"] }");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("unknown command", StringComparison.Ordinal)), fixture.Frame(220, 24));
        string row = Assert.Single(Rows(fixture, "unknown command"));
        Assert.Contains(@"“no\\such”", row, StringComparison.Ordinal);
        Assert.DoesNotContain(@"no\\\\such", row, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_added_to_a_status_of_evidence_leave_its_escapes_as_they_were()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("once-append");
        string folder = Path.Join(fixture.Source, @"back\slash");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "inner.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("slash", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inner.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("T", KeyMods.Ctrl);
        // As the interrupted-jobs notice lands after a status: it is added as evidence, the status before it kept so.
        session.AppendStatusForTests(@"1 interrupted job found. F12 then I shows them.");
        string row = Assert.Single(Rows(fixture, "Opened tab 2/2"));
        Assert.Contains(Once + " 1 interrupted job found.", row, StringComparison.Ordinal);
        Assert.DoesNotContain(Twice, row, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_hotlist_messages_show_single_separators()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows paths need Windows."); return; }
        using var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
        File.WriteAllText(Path.Join(paths.Left, "a.txt"), "a");
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        string Frame(int width = 200, int height = 24)
        {
            while (pending.TryDequeue(out var callback)) callback();
            return session.Render(width, height).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        try
        {
            Assert.True(Wait(frame => frame.Contains("a.txt", StringComparison.Ordinal)), Frame());
            session.OnKey(new KeyChord("'", KeyMods.None), "'");
            session.OnKey(new KeyChord("A", KeyMods.None), null);
            // "Added "C:\...\src"." with single separators: the message was escaped again as it was drawn.
            Assert.True(Wait(frame => frame.Contains("Added \"" + paths.Left + "\".", StringComparison.Ordinal)), Frame());
            Assert.DoesNotContain(@"\\", Frame(), StringComparison.Ordinal);
            session.OnKey(new KeyChord("D", KeyMods.None), null);
            Assert.Contains("Removed \"" + paths.Left + "\".", Frame(), StringComparison.Ordinal);
            Assert.DoesNotContain(@"\\", Frame(), StringComparison.Ordinal);
        }
        finally { owner.Stop(); }
    }
}
