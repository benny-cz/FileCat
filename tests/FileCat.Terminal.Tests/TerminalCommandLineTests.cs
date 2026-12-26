using System.IO.Compression;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>The command line that stays open under the panels (commandLineAlwaysOpen), its setting and a typed cd.</summary>
public sealed class TerminalCommandLineTests
{
    private const string On = "{ \"commandLineAlwaysOpen\": true }";
    private static readonly char Separator = Path.DirectorySeparatorChar;

    /// <summary>A session over a folder with two subfolders and two files; the line stays open unless a test says otherwise.</summary>
    private static TerminalPanelHarness Open(string? settings = On, string? keys = null, Action<string>? populate = null)
    {
        var harness = new TerminalPanelHarness();
        Directory.CreateDirectory(Path.Join(harness.Source, "a b"));
        Directory.CreateDirectory(Path.Join(harness.Source, "sub"));
        File.WriteAllText(Path.Join(harness.Source, "one.txt"), "one");
        File.WriteAllText(Path.Join(harness.Source, "two.txt"), "two");
        populate?.Invoke(harness.Source);
        if (settings is not null) File.WriteAllText(Path.Join(harness.Settings, TerminalCommandSettings.FileName), settings);
        if (keys is not null) File.WriteAllText(Path.Join(harness.Settings, TerminalKeyOverrides.FileName), keys);
        harness.Start();
        harness.Session.HomeForTests = harness.Destination;
        harness.Focus("one.txt");
        return harness;
    }

    private static string? Line(TerminalPanelHarness harness) => harness.Session.CommandLineForTests;

    private static string[] Rows(TerminalPanelHarness harness, int width = 80, int height = 24) =>
        [.. harness.Frame(width, height).Split('\n').Select(row => row.TrimEnd())];

    private static void AssertFolder(TerminalPanelHarness harness, string folder, int side = 0) =>
        Assert.True(harness.Wait(_ => harness.Session.PanelLocationForTests(side)?.Path == folder && harness.Session.ActiveListingReady),
            $"{harness.Session.PanelLocationForTests(side)?.Path} is not {folder}{Environment.NewLine}{harness.Frame()}");

    /// <summary>Enter on the line, then the command FileCat hands to the shell.</summary>
    private static TerminalHandoff Run(TerminalPanelHarness harness)
    {
        harness.Key("Enter");
        TerminalHandoff? handoff = null;
        Assert.True(harness.Wait(_ => (handoff ??= harness.Session.TakeHandoff()) is not null), harness.Frame());
        return handoff!;
    }

    private static void Finish(TerminalPanelHarness harness, TerminalHandoff handoff, int exit = 0, string? failure = null)
    {
        harness.Session.HandoffFinished(handoff, exit, failure is null ? null : LocalizedText.Rendered(failure));
        Assert.True(harness.Wait(_ => harness.Session.ActiveListingReady), harness.Frame());
        // The key that answered the command is let go.
        harness.Now += 5000;
    }

    [Fact]
    public void Off_by_default_nothing_types_and_the_menu_offers_it()
    {
        using var harness = Open(settings: null);
        Assert.Null(Line(harness));
        harness.Type("d");
        Assert.NotEqual("Panels", harness.Stack);
        harness.Key("Escape");
        harness.Type(";");
        Assert.Equal("CommandLine", harness.Stack);
        harness.Key("Escape");
        harness.Key("G", KeyMods.Ctrl);
        Assert.Contains((";", "Focus inline command line"), harness.Session.ActionsForTests);
        Assert.Contains(("", "Command line: always open"), harness.Session.ActionsForTests);
        Assert.DoesNotContain(harness.Session.ActionsForTests, entry => entry.Title.StartsWith("Command line: the command", StringComparison.Ordinal));
    }

    [Fact]
    public void What_is_typed_goes_into_the_line_and_a_sign_acts_only_while_it_is_empty()
    {
        using var harness = Open();
        const string signs = "+-*?!;:";
        for (char c = '!'; c <= '~'; c++)
        {
            harness.Type(c.ToString());
            bool sign = signs.Contains(c);
            Assert.True(Line(harness) == (sign ? "" : c.ToString()), $"{c} left '{Line(harness)}' on the line");
            Assert.Equal(c switch { '+' or '-' => "MarkMask", '?' => "Panels > Help", '!' => "CommandLine", ':' => "Panels > Actions", _ => "Panels" },
                harness.Stack);
            harness.Key("Escape");
            harness.Now += 5000;
            Assert.Equal("Panels", harness.Stack);
            Assert.Equal("", Line(harness));
        }
        // Space marks the row while nothing is typed; with text it is a space, and every sign is itself.
        harness.Type(" ");
        Assert.Equal("", Line(harness));
        Assert.Contains("1 marked", harness.Frame(), StringComparison.Ordinal);
        const string text = "git log -3 --format='%h ?*+!;:' ~ A";
        harness.Type(text);
        Assert.Equal(text, Line(harness));
        Assert.Equal("Panels", harness.Stack);
    }

    [Fact]
    public void A_letter_command_is_the_menu_its_letter_and_Enter()
    {
        static string[] Keys(TerminalPanelHarness session)
        {
            session.Key("G", KeyMods.Ctrl);
            return [.. session.Session.ActionsForTests.Select(entry => entry.Key).Where(key => key.Length == 1)];
        }
        string[] off;
        using (var plain = Open(settings: null)) off = Keys(plain);
        using var harness = Open();
        string[] keys = Keys(harness);
        // Every plain key the panels have without the line is in the menu with it.
        Assert.Superset(new HashSet<string> { "X", "H", "I", "A", "M", "T", "D", "F", "W", "!", "Q", "O", "'", "~", "/", "S", "+", "-", "*", "Y", "?" },
            off.ToHashSet());
        Assert.Equal(off.Where(key => key != ";"), keys);
        foreach (string key in keys)
        {
            harness.Type(key.ToLowerInvariant());
            Assert.Equal(key, harness.Session.ActionsForTests[0].Key);
            harness.Key("Back");
        }
        harness.Key("Escape");
        foreach (var (key, page) in new[] { ("h", "Checksums"), ("o", "Sort"), ("/", "Filter"), ("f", "SearchForm"), ("t", "CreateItem"), ("s", "PanelFind") })
        {
            harness.Key("G", KeyMods.Ctrl);
            harness.Type(key);
            harness.Key("Enter");
            Assert.Equal(page, harness.Stack);
            for (int i = 0; i < 4 && harness.Stack != "Panels"; i++) { harness.Frame(); harness.Key("Escape"); }
            Assert.Equal("Panels", harness.Stack);
        }
        Assert.Equal("", Line(harness));
    }

    /// <summary>Goes where the panels show something else than a local folder; false where this system has no such place.</summary>
    private static bool GoTo(TerminalPanelHarness harness, string place)
    {
        void Address(string address)
        {
            harness.Key("L", KeyMods.Ctrl);
            harness.Key("U", KeyMods.Ctrl);
            harness.Session.OnPaste(address);
            harness.Key("Enter");
        }
        switch (place)
        {
            case "archive":
                harness.Focus("pack.zip");
                harness.Key("Enter");
                Assert.True(harness.Wait(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), harness.Frame());
                harness.Focus("inside.txt");
                break;
            case "disk image":
                harness.Focus("deleted.img");
                harness.Key("G", KeyMods.Ctrl);
                harness.Type("scan this disk image");
                harness.Key("Enter");
                Assert.True(harness.Wait(frame => frame.Contains("tiny.txt", StringComparison.Ordinal)), harness.Frame());
                break;
            case "registry":
                if (!OperatingSystem.IsWindows()) return false;
                Address("reg:HKCU");
                Assert.True(harness.Wait(_ => harness.Session.PanelLocationForTests(0)?.Scheme == Schemes.Registry &&
                    harness.Session.ActiveListingReady), harness.Frame());
                break;
            case "server":
                // A test's own server needs the private paths that only the Unix fixture has.
                if (OperatingSystem.IsWindows()) return false;
                var server = new FakeSftpServer();
                server.File("/home/user/served.txt", "served");
                harness.Session.RegisterRemoteForTests(new FakeConnector(server));
                Address("sftp://user@files.example/");
                Assert.True(harness.Wait(frame => frame.Contains("SSH host key", StringComparison.Ordinal)), harness.Frame());
                harness.Type("trust");
                harness.Key("O");
                Assert.True(harness.Wait(frame => frame.Contains("Remote password", StringComparison.Ordinal)), harness.Frame());
                harness.Session.OnPaste("secret");
                harness.Key("Enter");
                Assert.True(harness.Wait(frame => frame.Contains("served.txt", StringComparison.Ordinal) && harness.Session.ActiveListingReady),
                    harness.Frame());
                harness.Focus("served.txt");
                break;
            case "working set":
                harness.Key("W", KeyMods.Alt);
                harness.Key("F7");
                harness.Key("Enter");
                Assert.True(harness.Wait(frame => frame.Contains("WORKING SET / REFERENCES", StringComparison.Ordinal)), harness.Frame());
                harness.Key("P");
                Assert.True(harness.Wait(frame => harness.Stack == "Panels" && harness.Session.ActiveListingReady &&
                    frame.Contains("one.txt", StringComparison.Ordinal)), harness.Frame());
                harness.Focus("one.txt");
                break;
        }
        harness.Now += 5000;
        return true;
    }

    private static void Places(string folder)
    {
        using (var zip = ZipFile.Open(Path.Join(folder, "pack.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("inside.txt").Open()))
            writer.Write("inside");
        using var image = new GZipStream(File.OpenRead(Path.Join(AppContext.BaseDirectory, "TestData", "Recovery", "fat12.img.gz")),
            CompressionMode.Decompress);
        using var output = File.Create(Path.Join(folder, "deleted.img"));
        image.CopyTo(output);
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("archive")]
    [InlineData("disk image")]
    [InlineData("registry")]
    [InlineData("server")]
    [InlineData("working set")]
    public void A_letter_that_no_command_has_here_chooses_nothing(string place)
    {
        using var harness = Open(populate: Places);
        if (!GoTo(harness, place)) { Assert.Skip("This system's fixture has no such place."); return; }
        int stops = 0;
        harness.Session.StopRequested += () => stops++;
        int without = 0;
        for (char c = '!'; c <= '~'; c++)
        {
            if (char.IsAsciiLetterUpper(c)) continue;
            harness.Key("G", KeyMods.Ctrl);
            harness.Type(c.ToString());
            var entries = harness.Session.ActionsForTests;
            // The command with this key is there first; without one, its best match in words is another command.
            if (entries.Count > 0 && entries[0].Key.Equals(c.ToString(), StringComparison.OrdinalIgnoreCase)) { harness.Key("Escape"); continue; }
            Assert.DoesNotContain(entries, entry => entry.Key.Equals(c.ToString(), StringComparison.OrdinalIgnoreCase));
            string page = harness.Frame();
            Assert.Contains(entries.Count == 0 ? "Nothing here matches" : "No command here has the key", page, StringComparison.Ordinal);
            Assert.DoesNotContain(page.Split('\n'), row => row.StartsWith("> ", StringComparison.Ordinal));
            harness.Key("Enter");
            Assert.True(harness.Stack == "Panels > Actions", $"{place}: Ctrl+G, {c}, Enter led to {harness.Stack}: {harness.Session.StatusForTests}");
            if (entries.Count > 0)
            {
                // An arrow key still chooses among them.
                harness.Key("Down");
                Assert.Contains(harness.Frame().Split('\n'), row => row.StartsWith("> ", StringComparison.Ordinal));
            }
            harness.Key("Escape");
            without++;
        }
        Assert.Equal(0, stops);
        Assert.NotEqual(0, without);
        // A word chooses its best match, as in any menu.
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("sort");
        harness.Key("Enter");
        Assert.Equal("Sort", harness.Stack);
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("disk image")]
    [InlineData("registry")]
    [InlineData("server")]
    [InlineData("working set")]
    public void Every_plain_key_that_acts_in_another_place_has_an_entry_there(string place)
    {
        using var harness = Open(settings: null, populate: Places);
        if (!GoTo(harness, place)) { Assert.Skip("This system's fixture has no such place."); return; }
        // A refusal is only words, so what a key says does not count: it acts where a page opens or the panels change.
        (string, bool, Location?, string?, string) State() => (harness.Stack, harness.Session.QuickViewForTests,
            harness.Session.PanelLocationForTests(0), harness.Session.FocusedNameForTests,
            string.Join("   ", (harness.Frame().Split('\n').FirstOrDefault(line => line.Contains(" marked", StringComparison.Ordinal)) ?? "")
                .Split("   ").Take(2)));
        var start = harness.Session.PanelLocationForTests(0);
        string? focused = harness.Session.FocusedNameForTests;
        int found = 0;
        for (char c = '!'; c <= '~'; c++)
        {
            // A capital is its letter's command, C is this menu, and [ ] ~ leave the place: their entries need a history.
            if (char.IsAsciiLetterUpper(c) || c is 'c' or '[' or ']' or '~') continue;
            harness.Key("G", KeyMods.Ctrl);
            var keys = harness.Session.ActionsForTests.Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            harness.Key("Escape");
            harness.Now += 5000;
            var before = State();
            harness.Type(c.ToString());
            var after = State();
            if (after != before)
            {
                found++;
                Assert.True(keys.Contains(c.ToString()), $"{place}: no menu entry for {c}: {before} -> {after}");
            }
            for (int i = 0; i < 4 && harness.Stack != "Panels"; i++) { harness.Frame(); harness.Key("Escape"); }
            if (harness.Session.QuickViewForTests) harness.Key("Escape");
            if (after.Item5 != before.Item5 && c != 'u') harness.Type("u");
            // A disk image has a tab of its own; back to it from the other one.
            if (c is ',' or '.' && harness.Session.PanelLocationForTests(0) != start)
            {
                harness.Type(c == ',' ? "." : ",");
                Assert.True(harness.Wait(_ => harness.Session.FocusedNameForTests == focused), harness.Frame());
            }
            harness.Now += 5000;
            Assert.True(harness.Stack == "Panels" && harness.Session.PanelLocationForTests(0) == start && harness.Session.FocusedNameForTests == focused,
                $"{place}: {c} left {harness.Stack} at {harness.Session.PanelLocationForTests(0)}, {harness.Session.FocusedNameForTests}: {harness.Session.StatusForTests}");
        }
        Assert.NotEqual(0, found);
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("disk image")]
    [InlineData("server")]
    [InlineData("working set")]
    public void Q_in_the_menu_is_the_quick_view_everywhere_it_works(string place)
    {
        using var harness = Open(populate: Places);
        if (!GoTo(harness, place)) { Assert.Skip("This system's fixture has no such place."); return; }
        foreach (bool shown in new[] { true, false })
        {
            harness.Key("G", KeyMods.Ctrl);
            harness.Type("q");
            harness.Key("Enter");
            Assert.Equal(("Panels", shown), (harness.Stack, harness.Session.QuickViewForTests));
        }
    }

    [Theory]
    [InlineData("[57441;2u")]
    [InlineData("[57442;5u")]
    [InlineData("[57443;3u")]
    public void Shift_Ctrl_or_Alt_pressed_alone_changes_nothing(string bytes)
    {
        // Alt on the way to Alt+Tab, in a terminal that reports it, while the command's folder is still being checked.
        using var checking = new ManualResetEventSlim();
        using var harness = Open();
        harness.Session.InlineCheckWait = TimeSpan.Zero;
        harness.Session.HoldPathChecksForTests = () => checking.Wait(TimeSpan.FromSeconds(10));
        harness.Type("echo hello");
        harness.Key("Enter");
        string shown = harness.Session.StatusForTests;
        Assert.Contains("Checking", shown, StringComparison.Ordinal);
        string modifier = (char)0x1B + bytes;
        HostKeys.Send(harness.Session, modifier);
        Assert.Equal(shown, harness.Session.StatusForTests);
        checking.Set();
        TerminalHandoff? handoff = null;
        Assert.True(harness.Wait(_ => (handoff ??= harness.Session.TakeHandoff()) is not null), harness.Frame());
        Finish(harness, handoff!);
        // Nor does it end a message, or a key that is held.
        harness.Type("cd missing");
        harness.Key("Enter");
        Assert.True(harness.Wait(_ => harness.Session.StatusForTests.Contains("not an existing", StringComparison.Ordinal)), harness.Frame());
        HostKeys.Send(harness.Session, modifier);
        Assert.Contains("not an existing", harness.Session.StatusForTests, StringComparison.Ordinal);
        // Key capture shows what arrived.
        harness.Key("Escape");
        harness.Now += 5000;
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("key capture");
        harness.Key("Enter");
        Assert.EndsWith("KeyCapture", harness.Stack, StringComparison.Ordinal);
        HostKeys.Send(harness.Session, modifier);
        Assert.Contains("+None", harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Other_keys_act_on_the_panels_and_the_text_stays()
    {
        using var harness = Open();
        harness.Type("dir");
        harness.Key("Down");
        Assert.Equal("two.txt", harness.Session.FocusedNameForTests);
        harness.Key("Insert");
        Assert.Contains("1 marked", harness.Frame(), StringComparison.Ordinal);
        harness.Key("Tab");
        Assert.Contains("ACTIVE", harness.Frame(), StringComparison.Ordinal);
        harness.Key("Tab");
        harness.Key("F1");
        Assert.Equal("Panels > Help", harness.Stack);
        harness.Key("Escape");
        harness.Key("L", KeyMods.Ctrl);
        Assert.Equal("Location", harness.Stack);
        harness.Key("Escape");
        for (int i = 0; i < 2; i++) harness.Key("Up");
        Assert.Equal("sub", harness.Session.FocusedNameForTests);
        harness.Key("Up", KeyMods.Ctrl);
        AssertFolder(harness, Path.Join(harness.Source, "sub"));
        Assert.Equal("dir", Line(harness));
        // The cursor keys edit the text while there is some, and the panels have them again without it.
        harness.Key("Home");
        harness.Type("x");
        harness.Key("Delete");
        harness.Key("End");
        harness.Key("Back");
        Assert.Equal("xi", Line(harness));
        harness.Key("W", KeyMods.Ctrl);
        Assert.Equal("", Line(harness));
    }

    [Fact]
    public void Enter_runs_the_line_in_the_active_folder_and_Ctrl_P_brings_it_back()
    {
        using var harness = Open();
        harness.Type("echo %f");
        var handoff = Run(harness);
        Assert.True(handoff.IsCommand);
        Assert.True(handoff.WaitAfterCommand);
        Assert.Equal(harness.Source, handoff.WorkingDirectory);
        if (!OperatingSystem.IsWindows()) Assert.Equal(["-c", "echo one.txt"], handoff.Arguments);
        // Until the command has the terminal, no key changes what it is.
        harness.Type("x");
        harness.Key("Enter");
        Assert.Equal("echo %f", Line(harness));
        Finish(harness, handoff);
        Assert.Equal("", Line(harness));
        Assert.Contains("Command finished; panels rechecked.", harness.Session.StatusForTests, StringComparison.Ordinal);

        harness.Type("second");
        Finish(harness, Run(harness), exit: 3);
        Assert.Equal("", Line(harness));
        Assert.Contains("exited with code 3", harness.Session.StatusForTests, StringComparison.Ordinal);

        // A command that never started stays, with why.
        harness.Type("third");
        Finish(harness, Run(harness), failure: "The command folder was replaced before launch.");
        Assert.Equal("third", Line(harness));
        Assert.Equal("The command folder was replaced before launch.", harness.Session.StatusForTests);
        harness.Key("P", KeyMods.Ctrl);
        Assert.Equal("second", Line(harness));
        harness.Key("P", KeyMods.Ctrl);
        Assert.Equal("echo %f", Line(harness));
        harness.Key("P", KeyMods.Ctrl);
        Assert.Contains("earliest", harness.Session.StatusForTests, StringComparison.Ordinal);
        harness.Key("N", KeyMods.Ctrl);
        harness.Key("N", KeyMods.Ctrl);
        Assert.Equal("third", Line(harness));
        harness.Key("N", KeyMods.Ctrl);
        Assert.Contains("no later command", harness.Session.StatusForTests, StringComparison.Ordinal);
        // A changed command is a new one, which the later ones lead back to.
        harness.Key("P", KeyMods.Ctrl);
        harness.Type("!");
        harness.Key("P", KeyMods.Ctrl);
        Assert.Equal("second", Line(harness));
        harness.Key("N", KeyMods.Ctrl);
        Assert.Equal("second!", Line(harness));
        // The menu has both, for a terminal that keeps the chords.
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("the command before");
        harness.Key("Enter");
        Assert.Equal("second", Line(harness));
    }

    [Fact]
    public void A_command_that_waits_for_its_folder_is_given_up_by_another_key()
    {
        using var checking = new ManualResetEventSlim();
        using var harness = Open();
        harness.Session.InlineCheckWait = TimeSpan.Zero;
        harness.Session.HoldPathChecksForTests = () => checking.Wait(TimeSpan.FromSeconds(10));
        harness.Type("dir");
        harness.Key("Enter");
        harness.Type("x");
        checking.Set(); // The answer comes after the key that gave the command up.
        for (int i = 0; i < 20; i++) { harness.Frame(); Thread.Sleep(10); }
        Assert.Null(harness.Session.TakeHandoff());
        Assert.Equal("dirx", Line(harness));
        Assert.DoesNotContain("Checking", harness.Session.StatusForTests, StringComparison.Ordinal);
        harness.Key("Back");
        harness.Key("Enter");
        harness.Key("Enter");
        TerminalHandoff? handoff = null;
        Assert.True(harness.Wait(_ => (handoff ??= harness.Session.TakeHandoff()) is not null), harness.Frame());
        Finish(harness, handoff!);
        Assert.Equal("", Line(harness));
        Assert.Null(harness.Session.TakeHandoff());
    }

    [Fact]
    public void A_folder_that_cannot_run_a_command_keeps_the_text()
    {
        using var harness = Open(populate: folder =>
        {
            using var zip = ZipFile.Open(Path.Join(folder, "pack.zip"), ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("inside.txt").Open());
            writer.Write("inside");
        });
        harness.Focus("pack.zip");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), harness.Frame());
        harness.Type("dir");
        harness.Key("Enter");
        Assert.Contains("Open an ordinary local folder", harness.Session.StatusForTests, StringComparison.Ordinal);
        Assert.Equal("dir", Line(harness));
        Assert.Null(harness.Session.TakeHandoff());
        // cd works everywhere: .. leaves the archive as Backspace does.
        harness.Key("Escape");
        harness.Type("cd ..");
        harness.Key("Enter");
        AssertFolder(harness, harness.Source);
        Assert.Equal("", Line(harness));
    }

    [Fact]
    public void A_cd_moves_the_active_panel()
    {
        using var harness = Open();
        void Cd(string typed, string folder, int side = 0)
        {
            harness.Type(typed);
            harness.Key("Enter");
            AssertFolder(harness, folder, side);
            Assert.Equal("", Line(harness));
            Assert.Null(harness.Session.TakeHandoff());
            harness.Now += 5000;
        }
        string sub = Path.Join(harness.Source, "sub");
        Cd("cd sub", sub);
        Cd("cd ..", harness.Source);
        Cd("cd \"a b\"", Path.Join(harness.Source, "a b"));
        Cd($"cd ..{Separator}sub", sub);
        Cd("cd..", harness.Source);
        Cd(OperatingSystem.IsWindows() ? "cd /d " + sub : "cd '" + sub + "'", sub);
        Cd("cd ~", harness.Destination);
        Cd("cd " + (OperatingSystem.IsWindows() ? harness.Source : harness.Source.Replace(" ", "\\ ")), harness.Source);
        // The other panel, once it is the active one.
        harness.Key("Tab");
        Cd("cd " + harness.Source, harness.Source, side: 1);
        harness.Key("Tab");
        // Each is a command to bring back.
        harness.Key("P", KeyMods.Ctrl);
        Assert.Equal("cd " + harness.Source, Line(harness));
    }

    [Fact]
    public void A_cd_that_leads_nowhere_keeps_the_text_and_the_folder()
    {
        using var harness = Open();
        harness.Type("cd missing");
        harness.Key("Enter");
        Assert.True(harness.Wait(_ => harness.Session.StatusForTests.Contains("not an existing ordinary directory", StringComparison.Ordinal)),
            harness.Session.StatusForTests);
        Assert.Equal("cd missing", Line(harness));
        AssertFolder(harness, harness.Source);
        harness.Key("Escape");
        // A line that does more than cd is the shell's.
        harness.Type("cd sub && echo x");
        Finish(harness, Run(harness));
        AssertFolder(harness, harness.Source);
    }

    [Fact]
    public void After_the_semicolon_a_refused_cd_does_not_stop_the_next_command()
    {
        using var harness = Open(settings: null);
        // The cd's own check begins while the one of the command's folder still runs.
        harness.Session.InlineCheckWait = TimeSpan.Zero;
        harness.Type(";cd missing");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("not an existing ordinary directory", StringComparison.Ordinal)), harness.Frame());
        harness.Key("U", KeyMods.Ctrl);
        harness.Type("echo hello");
        Assert.DoesNotContain("not an existing", harness.Frame(), StringComparison.Ordinal);
        var handoff = Run(harness);
        Assert.True(handoff.IsCommand);
        if (!OperatingSystem.IsWindows()) Assert.Equal(["-c", "echo hello"], handoff.Arguments);
        Finish(harness, handoff);
        Assert.Equal("Panels", harness.Stack);
    }

    [Fact]
    public void After_the_semicolon_a_cd_moves_the_panel_too()
    {
        using var harness = Open(settings: null);
        harness.Type(";cd missing");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("not an existing ordinary directory", StringComparison.Ordinal)), harness.Frame());
        Assert.Equal("CommandLine", harness.Stack);
        harness.Key("U", KeyMods.Ctrl);
        harness.Type("cd sub");
        harness.Key("Enter");
        AssertFolder(harness, Path.Join(harness.Source, "sub"));
        Assert.Equal("Panels", harness.Stack);
        Assert.Null(harness.Session.TakeHandoff());
        // ! reviews the line as it is, for the shell.
        harness.Type("!cd ..");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("Run reviewed command", StringComparison.Ordinal)), harness.Frame());
        AssertFolder(harness, Path.Join(harness.Source, "sub"));
    }

    [Theory]
    [InlineData("cd src", "src")]
    [InlineData("cd", "")]
    [InlineData("cd ~", "~")]
    [InlineData("cd ~/x y", "~/x y")]
    [InlineData("cd %f", "a b.txt", true)]
    [InlineData("cd sub/%f", "sub/a b.txt")]
    [InlineData("cd %%f", "%f")]
    public void The_folder_of_a_cd_reads_as_the_shell_reads_it(string typed, string folder, bool literal = false)
    {
        foreach (bool windows in new[] { true, false })
        {
            // sh takes one word without quotes; FileCat takes the rest of the line, as cmd.exe does.
            var change = Folder(typed, windows);
            Assert.Equal((folder, literal), (change!.Folder, change.Literal));
            Assert.Null(change.Problem);
        }
    }

    [Theory]
    [InlineData("cd 'a b'", false, "a b")]
    [InlineData("cd a\\ b", false, "a b")]
    [InlineData("cd \"$HOME/a \\\"b\\\"\"", false, "/home/me/a \"b\"")]
    [InlineData("cd ${HOME}/x", false, "/home/me/x")]
    [InlineData("cd '$HOME'", false, "$HOME")]
    [InlineData("cd %USERPROFILE%\\x", true, "C:\\Users\\me\\x")]
    [InlineData("cd \"%USERPROFILE%\"", true, "C:\\Users\\me")]
    [InlineData("cd %nothing%", true, "%nothing%")]
    [InlineData("cd a'b", true, "a'b")]
    [InlineData("cd \"a & b\"", true, "a & b")]
    public void Quotes_and_variables_are_the_platforms_shells(string typed, bool windows, string folder) =>
        Assert.Equal(folder, Folder(typed, windows)!.Folder);

    [Theory]
    [InlineData("cd src && make", null)]
    [InlineData("cd src | more", null)]
    [InlineData("cd src > x", null)]
    [InlineData("cd src; make", false)]
    [InlineData("cd $(pwd)", false)]
    [InlineData("cd `pwd`", false)]
    [InlineData("cd 'open", false)]
    [InlineData("cd %s", null)]
    [InlineData("cdrom", null)]
    [InlineData("dir", null)]
    public void What_only_a_shell_can_do_stays_the_shells(string typed, bool? windows)
    {
        foreach (bool host in windows is { } one ? new[] { one } : [true, false]) Assert.Null(Folder(typed, host));
    }

    [Fact]
    public void A_quoted_tilde_is_a_name_and_an_unset_variable_is_named()
    {
        Assert.Equal(new TerminalCommandLine.FolderChange("~", Literal: true), Folder("cd '~'", windows: false));
        Assert.Equal(new TerminalCommandLine.FolderChange("~", Literal: true), Folder("cd \\~", windows: false));
        Assert.Equal("The variable NOWHERE is not set.", Folder("cd $NOWHERE", windows: false)!.Problem);
        var line = new TerminalCommandLine();
        Assert.Null(line.Field.PasteLine("cd "));
        Assert.Null(line.InsertName("$HOME & %f"));
        foreach (bool windows in new[] { true, false })
            Assert.Equal(new TerminalCommandLine.FolderChange("$HOME & %f", Literal: true), line.FolderOfCd("x", windows, _ => "wrong"));
    }

    private static TerminalCommandLine.FolderChange? Folder(string typed, bool windows)
    {
        var line = new TerminalCommandLine();
        Assert.Null(line.Field.PasteLine(typed));
        return line.FolderOfCd("a b.txt", windows, name => name switch { "HOME" => "/home/me", "USERPROFILE" => @"C:\Users\me", _ => null });
    }

    [Fact]
    public void A_key_held_past_the_end_of_its_work_does_not_act_on_the_panels()
    {
        using var harness = Open();
        harness.FramesAdvanceClock = false;
        string sub = Path.Join(harness.Source, "sub");
        harness.Type("cd sub");
        harness.Key("Enter");
        AssertFolder(harness, sub);
        // A keyboard repeats after up to a second, then at least twice a second.
        foreach (int later in new[] { 1000, 500, 500, 30, 500 })
        {
            harness.Now += later;
            harness.Key("Enter");
            AssertFolder(harness, sub);
        }
        harness.Type("xy");
        for (int i = 0; i < 12; i++)
        {
            harness.Key("Back");
            harness.Now += i == 1 ? 1000 : 33;
        }
        Assert.Equal("", Line(harness));
        AssertFolder(harness, sub);
        Assert.Contains("Let go of", harness.Session.StatusForTests, StringComparison.Ordinal);
        // Let go, and pressed again.
        harness.Now += 1300;
        harness.Key("Back");
        AssertFolder(harness, harness.Source);
        // Another key says it was let go: the next Enter counts.
        harness.Type("cd sub");
        harness.Key("Enter");
        AssertFolder(harness, sub);
        harness.Key("Home");
        harness.Key("Enter");
        AssertFolder(harness, harness.Source);
    }

    [Fact]
    public void A_key_that_answered_a_command_does_not_act_on_the_panels()
    {
        using var harness = Open();
        harness.FramesAdvanceClock = false;
        harness.Type("dir");
        harness.Session.HandoffFinished(Run(harness), 0);
        Assert.True(harness.Wait(_ => harness.Session.ActiveListingReady), harness.Frame());
        foreach (string key in new[] { "Enter", "Back", "Delete", "Escape" })
        {
            harness.Now += 100;
            harness.Key(key);
            Assert.Equal("Panels", harness.Stack);
            AssertFolder(harness, harness.Source);
        }
        Assert.Contains("Command finished", harness.Session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void The_menu_turns_it_on_and_off_and_the_file_keeps_everything_else()
    {
        const string written = "// mine\n{\n\t\"waitAfterCommand\": false, // no wait\n\t\"openers\": [ ],\n}\n";
        using var harness = Open(settings: written);
        string file = Path.Join(harness.Settings, TerminalCommandSettings.FileName);
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("always open");
        harness.Key("Enter");
        Assert.Equal("", Line(harness));
        Assert.Contains("letters type there now", harness.Session.StatusForTests, StringComparison.Ordinal);
        Assert.Equal(written.Replace("{\n", "{\n\t\"commandLineAlwaysOpen\": true,\n", StringComparison.Ordinal), File.ReadAllText(file).ReplaceLineEndings("\n"));
        harness.Restart();
        harness.Focus("one.txt");
        harness.Type("dir");
        Assert.Equal("dir", Line(harness));
        // No wait after its commands either.
        var handoff = Run(harness);
        Assert.False(handoff.WaitAfterCommand);
        Finish(harness, handoff);
        harness.Type("left over");
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("opens with");
        harness.Key("Enter");
        Assert.Null(Line(harness));
        Assert.Contains("\"commandLineAlwaysOpen\": false,", File.ReadAllText(file), StringComparison.Ordinal);
        harness.Type(";");
        Assert.Equal("CommandLine", harness.Stack);
        Assert.DoesNotContain("left over", harness.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_settings_file_FileCat_cannot_read_is_left_alone_and_the_line_opens_for_this_session()
    {
        const string written = "{ \"commandLine\": 1 }";
        using var harness = Open(settings: written);
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("always open");
        harness.Key("Enter");
        Assert.Equal("", Line(harness));
        Assert.Contains("Not saved: terminal-commands.json could not be read", harness.Session.StatusForTests, StringComparison.Ordinal);
        Assert.Equal(written, File.ReadAllText(Path.Join(harness.Settings, TerminalCommandSettings.FileName)));
    }

    [Theory]
    [InlineData(null, "{\n  \"commandLineAlwaysOpen\": true\n}\n")]
    [InlineData("{}", "{\n  \"commandLineAlwaysOpen\": true\n}")]
    [InlineData("{\"enterToOpen\":true}", "{ \"commandLineAlwaysOpen\": true,\"enterToOpen\":true}")]
    [InlineData("{\r\n    \"enterToOpen\": true\r\n}", "{\r\n    \"commandLineAlwaysOpen\": true,\r\n    \"enterToOpen\": true\r\n}")]
    [InlineData("{\n  // first\n  \"enterToOpen\": true\n}", "{\n  \"commandLineAlwaysOpen\": true,\n  // first\n  \"enterToOpen\": true\n}")]
    [InlineData("{ \"commandLineAlwaysOpen\" : false /* off */ }", "{ \"commandLineAlwaysOpen\" : true /* off */ }")]
    [InlineData("{ \"commandLineAlwaysOpen\": true, \"commandLineAlwaysOpen\": false }",
        "{ \"commandLineAlwaysOpen\": true, \"commandLineAlwaysOpen\": true }")]
    public void Saving_changes_one_value(string? before, string after) => Assert.Equal(after,
        Encoding.UTF8.GetString(TerminalCommandSettings.WithCommandLineAlwaysOpen(before is null ? null : Encoding.UTF8.GetBytes(before), open: true)));

    [Fact]
    public void The_line_has_a_row_of_its_own_and_the_cursor_once_it_has_text()
    {
        using var harness = Open(populate: folder =>
        {
            for (int i = 0; i < 40; i++) File.WriteAllText(Path.Join(folder, $"z{i:D2}.txt"), "x");
        });
        foreach (var (width, height) in new[] { (80, 24), (60, 18), (120, 30) })
        {
            string[] rows = Rows(harness, width, height);
            // The marks, the focused item, the line, the keys.
            Assert.Contains(width < 80 ? "TARGET" : "marked", rows[height - 4], StringComparison.Ordinal);
            Assert.Contains("one.txt", rows[height - 3], StringComparison.Ordinal);
            Assert.EndsWith("src>", rows[height - 2], StringComparison.Ordinal);
            Assert.Contains("Ctrl+G Menu", rows[height - 1], StringComparison.Ordinal);
            Assert.Contains("F10 Quit", rows[height - 1], StringComparison.Ordinal);
            Assert.DoesNotContain("C Menu", rows[height - 1].Replace("Ctrl+G Menu", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("X Hex", rows[height - 1], StringComparison.Ordinal);
            Assert.True(rows[height - 1].Length <= width);
            var empty = harness.Draw(width, height);
            Assert.True(empty.Cursor is null || empty.Cursor.Value.Y < height - 2);
            harness.Type("dir");
            var typed = harness.Draw(width, height);
            Assert.Equal(height - 2, typed.Cursor!.Value.Y);
            Assert.EndsWith("src> dir", Rows(harness, width, height)[height - 2], StringComparison.Ordinal);
            Assert.StartsWith("Enter Run  Esc Clear", Rows(harness, width, height)[height - 1], StringComparison.Ordinal);
            // The last row of the list is above the marks, not under the line.
            harness.Key("PageDown");
            harness.Key("PageDown");
            Assert.Contains(harness.Session.FocusedNameForTests!, string.Join('\n', Rows(harness, width, height)[..(height - 4)]), StringComparison.Ordinal);
            harness.Key("Escape");
            harness.Now += 5000;
            harness.Key("Home");
            harness.Focus("one.txt");
        }
        // Too small for the line: its text waits, and letters do nothing there.
        harness.Type("dir");
        Assert.DoesNotContain("src>", harness.Frame(59, 17), StringComparison.Ordinal);
        harness.Type("x");
        Assert.Null(Line(harness));
        Assert.EndsWith("src> dir", Rows(harness)[22], StringComparison.Ordinal);
        // A page over the panels has the row; the line comes back with them.
        harness.Key("L", KeyMods.Ctrl);
        Assert.DoesNotContain("src> dir", harness.Frame(), StringComparison.Ordinal);
        harness.Key("Escape");
        Assert.EndsWith("src> dir", Rows(harness)[22], StringComparison.Ordinal);
    }

    [Fact]
    public void Vi_keys_type_too_and_a_colon_opens_the_menu()
    {
        using var harness = Open(keys: "{ \"navigation\": \"vi\" }");
        harness.Type("jj");
        Assert.Equal("jj", Line(harness));
        Assert.Equal("one.txt", harness.Session.FocusedNameForTests);
        harness.Key("Escape");
        harness.Now += 5000;
        harness.Type(":");
        Assert.Equal("Panels > Actions", harness.Stack);
        Assert.Contains(harness.Session.ActionsForTests, entry => entry.Key == "H");
        Assert.Contains(harness.Session.ActionsForTests, entry => entry.Key == "/");
        harness.Key("Escape");
        // Elsewhere they are vi's keys, as before.
        harness.Key("F1");
        string help = harness.Frame();
        harness.Type("j");
        Assert.NotEqual(help, harness.Frame());
    }

    [Fact]
    public void Ctrl_P_that_a_key_file_gives_to_a_command_stays_that_commands()
    {
        using var harness = Open(keys: "{ \"" + CommandIds.NewTab + "\": [\"Ctrl+P\"] }");
        harness.Type("dir");
        Finish(harness, Run(harness));
        harness.Key("P", KeyMods.Ctrl);
        Assert.True(harness.Wait(frame => frame.Contains("2/2", StringComparison.Ordinal)), harness.Frame());
        Assert.Equal("", Line(harness));
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("the command before");
        Assert.Equal("", harness.Session.ActionsForTests[0].Key);
        harness.Key("Enter");
        Assert.Equal("dir", Line(harness));
    }

    [Fact]
    public void Pasted_text_goes_into_the_line_as_one_command()
    {
        using var harness = Open();
        harness.Type("echo ");
        harness.Session.OnPaste("a;b\n");
        Assert.Equal("echo a;b", Line(harness));
        harness.Session.OnPaste("x\ny");
        Assert.Contains("Paste a single command", harness.Session.StatusForTests, StringComparison.Ordinal);
        Assert.Equal("echo a;b", Line(harness));
        Assert.Null(harness.Session.TakeHandoff());
    }

    [Fact]
    public void The_menu_inserts_the_focused_name_and_runs_a_reviewed_command()
    {
        using var harness = Open();
        harness.Type("type ");
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("insert focused");
        harness.Key("Enter");
        Assert.Equal("type one.txt", Line(harness));
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("!");
        harness.Key("Enter");
        Assert.Equal("CommandLine", harness.Stack);
        harness.Type("echo x");
        harness.Key("Enter");
        Assert.True(harness.Wait(frame => frame.Contains("Run reviewed command", StringComparison.Ordinal)), harness.Frame());
        harness.Type("r");
        var handoff = harness.Session.TakeHandoff()!;
        Finish(harness, handoff);
        Assert.Equal("Panels", harness.Stack);
        Assert.Equal("type one.txt", Line(harness));
        harness.Key("P", KeyMods.Ctrl);
        Assert.Equal("echo x", Line(harness));
    }

    [Fact]
    public void Messages_Help_and_Key_capture_name_the_keys_that_work()
    {
        using var harness = Open(populate: folder => File.WriteAllBytes(Path.Join(folder, "disk.img"), new byte[4096]));
        harness.Focus("disk.img");
        Assert.True(harness.Wait(frame => frame.Contains("Ctrl+G, R, Enter scans it for deleted items", StringComparison.Ordinal), width: 160), harness.Frame(160));
        string help = string.Join('\n', harness.Session.HelpLinesForTests(200).Select(line => line.Text));
        Assert.Contains("press Ctrl+G, then it, then Enter", help, StringComparison.Ordinal);
        Assert.DoesNotContain("C or Ctrl+G", help, StringComparison.Ordinal);
        Assert.DoesNotContain("focuses the inline command line", help, StringComparison.Ordinal);
        // F2 is the rename on the panels: a name goes into the open line through the menu, and with F2 only after !.
        Assert.Contains("use Ctrl+G, then Insert focused name; after !, use F2.", help, StringComparison.Ordinal);
        Assert.DoesNotContain("In the command field use F2", help, StringComparison.Ordinal);
        harness.Key("G", KeyMods.Ctrl);
        harness.Type("key capture");
        harness.Key("Enter");
        harness.Type("d");
        Assert.Contains("panel: command line", harness.Frame(), StringComparison.Ordinal);
        harness.Type("+");
        Assert.DoesNotContain("panel: command line", harness.Frame().Split('\n')[4], StringComparison.Ordinal);
    }
}
