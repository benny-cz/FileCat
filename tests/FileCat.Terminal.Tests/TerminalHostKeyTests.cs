using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Keys on every host (H-14): the host table, Help and the key rows that never advertise a chord the host takes, and the
/// routes without F-keys or Alt (? and the C menu for Help, Key capture and Quit, Alt+1 as F1, Ctrl+G page actions).
/// </summary>
public sealed partial class TerminalHostKeyTests
{
    private sealed record Profile(string Name, Dictionary<string, string> Env, bool Kitty = false, bool Mac = false)
    {
        internal TerminalHost Host() => TerminalHost.Detect(name => Env.GetValueOrDefault(name), Kitty, Mac);
        public override string ToString() => Name;
    }

    private static readonly Profile[] Profiles =
    [
        new("Windows Terminal", new() { ["WT_SESSION"] = "1" }),
        new("GNOME Terminal on GNOME", new() { ["GNOME_TERMINAL_SCREEN"] = "/org/gnome/Terminal/screen/1", ["VTE_VERSION"] = "7600", ["XDG_CURRENT_DESKTOP"] = "GNOME" }),
        new("xfce4-terminal on Xfce", new() { ["VTE_VERSION"] = "7600", ["XDG_CURRENT_DESKTOP"] = "XFCE" }),
        new("Konsole on KDE", new() { ["KONSOLE_VERSION"] = "240802", ["XDG_CURRENT_DESKTOP"] = "KDE" }),
        new("Terminator", new() { ["TERMINATOR_UUID"] = "urn:uuid:1" }),
        new("Tilix", new() { ["TILIX_ID"] = "1" }),
        new("kitty", new() { ["KITTY_WINDOW_ID"] = "1", ["TERM"] = "xterm-kitty" }, Kitty: true),
        new("WezTerm", new() { ["TERM_PROGRAM"] = "WezTerm" }, Kitty: true),
        new("Ghostty", new() { ["TERM_PROGRAM"] = "ghostty" }, Kitty: true),
        new("macOS Terminal", new() { ["TERM_PROGRAM"] = "Apple_Terminal" }, Mac: true),
        new("iTerm2", new() { ["TERM_PROGRAM"] = "iTerm.app" }, Mac: true),
        new("urxvt in GNU screen", new() { ["TERM"] = "rxvt-unicode-256color", ["STY"] = "1.pts-0" }),
        new("tmux in Zellij", new() { ["TMUX"] = "/tmp/tmux", ["ZELLIJ"] = "0" }),
        new("an unidentified terminal over SSH", new()),
    ];

    /// <summary>A key row or a sentence as the host shows it. Its keys are written "{F1}".</summary>
    private static string Shown(TerminalHost host, string row) => host.Advertise(HintRowTests.Row(row)).ToString();

    // A key with a modifier, an F-key or a named key, alone or in a group that slashes join ("Ctrl+F3/F4"), as a screen writes it.
    // A modifier with punctuation is a chord too (Alt+., I-07); / is left out, as it joins a group's keys. What stands in
    // straight quotation marks is written into the key file ("Home"): it is what arrives, not what a person presses.
    [GeneratedRegex(@"(?<![\w+/""])(?:(?:(?:Ctrl|Alt|Shift)\+)*(?:F\d{1,2}|PgUp|PgDn|Left|Right|Up|Down|Tab|Enter|Home|End|[A-Z0-9])(?:/(?:F\d{1,2}|PgUp|PgDn|Left|Right|Up|Down|[A-Z0-9]))*|(?:(?:Ctrl|Alt|Shift)\+)+[.,;'=`\[\]\-])(?![\w+])")]
    private static partial Regex ShownKeys();

    /// <summary>The keys that a screen names although the host takes them: what a person reads there, whatever has written it.</summary>
    private static string[] TakenKeysOn(TerminalHost host, string screen) =>
        [.. ShownKeys().Matches(screen).Select(match => match.Value)
            .Where(keys => keys.Contains('+') || keys.Length > 1 && keys[0] == 'F' && char.IsAsciiDigit(keys[1]) || host.Takes.Contains(keys))
            .SelectMany(TerminalHost.Chords).Where(host.IsTaken).Distinct(StringComparer.Ordinal)];

    [Fact]
    public void Keys_that_a_screen_shows_are_found()
    {
        var gnome = Gnome();
        Assert.Equal(["F1", "F10"], TakenKeysOn(gnome, "F1 Help  F3 View  F10 Quit"));
        Assert.Equal(["Ctrl+PgUp"], TakenKeysOn(gnome, "Backspace or Ctrl+PgUp opens Parent").Take(1));
        Assert.Empty(TakenKeysOn(gnome, "? Help  F3 View  Ctrl+Q twice Quit"));
    }

    [Fact]
    public void The_host_table_names_what_each_terminal_and_desktop_takes()
    {
        var wt = Profiles[0].Host();
        Assert.Equal("Windows Terminal", wt.Name);
        Assert.True(wt.IsTaken("Ctrl+Shift+W") && wt.IsTaken("Ctrl+Tab") && wt.IsTaken("Alt+Left") && wt.IsTaken("F11"));
        Assert.False(wt.IsTaken("F1"));
        var gnome = Profiles[1].Host();
        Assert.True(gnome.IsTaken("F1") && gnome.IsTaken("F10") && gnome.IsTaken("Alt+3") && gnome.IsTaken("Alt+F7"));
        var mac = Profiles[9].Host();
        Assert.True(mac.IsTaken("Alt+W") && mac.IsTaken("Home") && mac.IsTaken("Ctrl+Up"));
        mac.AltArrived = true;
        Assert.False(mac.IsTaken("Alt+W"));
        Assert.False(Profiles[^1].Host().Known);
        // Without the kitty protocol Ctrl+Shift+W is Ctrl+W, everywhere; with it, kitty keeps it for itself anyway.
        Assert.True(Profiles[^1].Host().IsTaken("Ctrl+Shift+W"));
        Assert.True(Profiles[6].Host().IsTaken("Ctrl+Shift+W"));

        // Without the kitty protocol every Ctrl+Shift+letter arrives as Ctrl+letter: M-50's Copy path (Ctrl+Shift+C) would
        // fill the file buffer (Ctrl+C) and Copy name would be Ctrl+N. With it, the table's terminals keep both chords for
        // Copy and New window; another letter arrives.
        var ssh = Profiles[^1].Host();
        Assert.True(ssh.IsTaken("Ctrl+Shift+C") && ssh.IsTaken("Ctrl+Shift+N") && ssh.IsTaken("Ctrl+Shift+X"));
        Assert.Equal("the C menu copies the path", Shown(ssh, "{Ctrl+Shift+C} copies the path"));
        foreach (var kitty in Profiles.Where(profile => profile.Kitty).Select(profile => profile.Host()))
            Assert.True(kitty.IsTaken("Ctrl+Shift+C") && kitty.IsTaken("Ctrl+Shift+N") && !kitty.IsTaken("Ctrl+Shift+X"), kitty.Name);
        Assert.True(wt.IsTaken("Ctrl+Shift+C") && gnome.IsTaken("Ctrl+Shift+N"));
        // Where Option types characters, Alt+. does not arrive either, and its route is the C menu (I-07).
        var option = Profiles[9].Host();
        var hiddenFiles = HintRowTests.Row("{Alt+.} shows or hides hidden files");
        Assert.Equal([KeyChord.Parse("Alt+.")], option.TakenChordsIn(hiddenFiles));
        Assert.Equal("the C menu shows or hides hidden files", option.Advertise(hiddenFiles).ToString());
        option.AltArrived = true;
        Assert.Empty(option.TakenChordsIn(hiddenFiles));
        Assert.Empty(wt.TakenChordsIn(hiddenFiles));

        Assert.Equal("Alt+W adds the selection", Shown(wt, "{Alt+W} or {Ctrl+Shift+W} adds the selection"));
        Assert.Equal("[ and ] go Back/Forward", Shown(wt, "{Alt+Left}/{Right} go Back/Forward"));
        // GNOME keeps F10: Quit's route is Ctrl+Q pressed twice, never one Ctrl+Q (review round 2).
        Assert.Equal("? Help F3 View Ctrl+Q twice Quit", Shown(Profiles[1].Host(), "{F1} Help {F3} View {F10} Quit"));
        Assert.Equal("Bksp opens Parent", Shown(gnome, "{Back} or {Ctrl+PageUp} opens Parent"));
        Assert.Equal("O sorts", Shown(mac, "{Ctrl+F3}/{F4}/{F5}/{F6}/{F7} sorts"));
    }

    [Fact]
    public void Help_and_key_rows_never_show_a_chord_the_host_takes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        foreach (var profile in Profiles)
        {
            using var fixture = new TerminalSessionFixture("host-keys");
            File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
            var session = fixture.Start();
            var host = session.Host = profile.Host();
            Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            void Check(string page, string text)
            {
                string[] taken = TakenKeysOn(host, text);
                Assert.True(taken.Length == 0, $"{profile}: {page} shows {string.Join(", ", taken)}{Environment.NewLine}{text}");
            }
            string KeyRow() => fixture.Frame().Split('\n')[^1];

            Check("the panels' key row", KeyRow());
            fixture.Session!.OnKey(new KeyChord("F1", KeyMods.None), null);
            string help = fixture.Frame(220, 700);
            Assert.Contains("KEY ATLAS", help, StringComparison.Ordinal);
            Check("Help", help);
            if (host.Known) Assert.Contains("Detected: " + host.Name, help, StringComparison.Ordinal);
            fixture.Key("Escape");
            fixture.Key("C");
            Check("the Actions menu", fixture.Frame(120, 60));
            fixture.Key("Escape");
            fixture.Key("O");
            Check("the sort menu's key row", KeyRow());
            fixture.Key("Escape");
            fixture.Session.OnKey(new KeyChord("F12", KeyMods.None), null);
            Check("Operations' key row", KeyRow());
            fixture.Key("Escape");
            fixture.Session.OnKey(new KeyChord("F5", KeyMods.None), null);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Destination", StringComparison.Ordinal)), fixture.Frame());
            string review = fixture.Frame();
            Check("the copy review's key rows", string.Join('\n', review.Split('\n')[^14..]));
            fixture.Session.OnKey(new KeyChord("G", KeyMods.Ctrl), null);
            Assert.Contains("PAGE / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Escape");
            fixture.Key("Escape");
            fixture.Session.OnKey(new KeyChord("F8", KeyMods.None), null);
            Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO", StringComparison.Ordinal)), fixture.Frame());
            Check("the delete review's key row", KeyRow());
            fixture.Key("Escape");
        }
    }

    [Fact]
    public void Help_quit_key_capture_and_page_actions_have_routes_without_f_keys()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-routes");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        session.Host = Profiles[1].Host();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        // ? opens Help on the panels; GNOME Terminal keeps F1, so the key row names ? instead.
        Assert.Contains("? Help", fixture.Frame().Split('\n')[^1], StringComparison.Ordinal);
        session.OnKey(new KeyChord("/", KeyMods.Shift), "?");
        Assert.Contains("KEY ATLAS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // The Actions menu's filter takes ? as text, as a palette's entry key can be ? (core review round 2, #9).
        fixture.Key("C");
        Assert.Equal("Panels > Actions", fixture.Stack);
        session.OnKey(new KeyChord("/", KeyMods.Shift), "?");
        Assert.Equal("Panels > Actions", fixture.Stack);
        fixture.Key("Escape");
        // Alt+1 acts as F1 where Alt arrives: ESC 1, as a terminal sends it, reaches the session as Alt with D1.
        HostKeys.Send(session, (char)0x1B + "1");
        Assert.Contains("KEY ATLAS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // The C menu holds Help, Key capture, Operations and Quit.
        fixture.Key("C");
        string menu = fixture.Frame(120, 60);
        Assert.Contains("Help: the key atlas", menu, StringComparison.Ordinal);
        Assert.Contains("Key capture: what each key sends here", menu, StringComparison.Ordinal);
        Assert.Contains("Quit FileCat", menu, StringComparison.Ordinal);
        fixture.Key("End");
        fixture.Key("Up");
        fixture.Key("Enter");
        Assert.Contains("KEY CAPTURE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        // Ctrl+G on the copy review lists its keys; Enter sends the chosen one to the review (Esc cancels it).
        fixture.Key("End");
        session.OnKey(new KeyChord("F5", KeyMods.None), null);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Destination", StringComparison.Ordinal)), fixture.Frame());
        session.OnKey(new KeyChord("G", KeyMods.Ctrl), null);
        string actions = fixture.Frame();
        Assert.Contains("PAGE / ACTIONS", actions, StringComparison.Ordinal);
        Assert.Contains("Use the exact name typed", actions, StringComparison.Ordinal);
        fixture.Key("End");
        fixture.Key("Up");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("Destination", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Alt_digits_as_the_host_delivers_them_act_as_f_keys_and_show_that_alt_arrives()
    {
        // The host names digit keys D0 to D9, with Alt from an Esc prefix or the kitty protocol alike.
        char escape = (char)0x1B;
        Assert.Equal(new[] { (new KeyChord("D5", KeyMods.Alt), (string?)"") }, HostKeys.Decode(escape + "5"));
        Assert.Equal(new[] { (new KeyChord("D1", KeyMods.Alt), (string?)"") }, HostKeys.Decode(escape + "[49;3u"));
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-alt-digits");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        // macOS Terminal sends characters for Option until it is set to send Meta: Help warns until an Alt chord arrives.
        session.Host = Profiles[9].Host();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        HostKeys.Send(session, escape + "1");
        string help = fixture.Frame(200, 400);
        Assert.Contains("KEY ATLAS", help, StringComparison.Ordinal);
        Assert.True(session.Host.AltArrived);
        Assert.DoesNotContain("Use Option as Meta key", help, StringComparison.Ordinal);
        fixture.Key("Escape");
        // Alt+5 is F5: the copy review of the focused file.
        HostKeys.Send(session, escape + "5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        // Alt+0 is F10, which quits at once with nothing running.
        bool stopped = false;
        session.StopRequested += () => stopped = true;
        HostKeys.Send(session, escape + "0");
        Assert.True(stopped);
    }

    [Fact]
    public void Under_zellij_help_says_what_quits_and_never_advertises_ctrl_h()
    {
        // Zellij keeps Ctrl+Q: F10, its route, quits at once, so the double press gives way as a whole.
        // (The sentences that say it are in TerminalHostRouteTests.Quit_sentences_select_by_QuitRoutes.)
        var zellij = Profiles[12].Host();
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-zellij");
        var session = fixture.Start();
        session.Host = zellij;
        string help = string.Join(" ", session.HelpLinesForTests(200).Select(line => line.Text));
        Assert.Contains("F10 quits", help, StringComparison.Ordinal);
        Assert.DoesNotContain("F10 twice", help, StringComparison.Ordinal);
        Assert.DoesNotContain("F10 too", help, StringComparison.Ordinal);
        // Ctrl+H is never advertised (I-07): without the kitty protocol it is Backspace, which opens Parent.
        Assert.DoesNotContain("Ctrl+H", help, StringComparison.Ordinal);
        Assert.DoesNotContain("Backspace do it too", help, StringComparison.Ordinal);
        // Zellij keeps Ctrl+G: Help names no row without a key, and no "list them on ." (review round 2).
        Assert.DoesNotContain("lists a review's F-key actions", help, StringComparison.Ordinal);
        Assert.DoesNotContain("list them on", help, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_the_host_keeps_F10_quit_reads_ctrl_q_twice_and_the_key_row_keeps_its_end()
    {
        // GNOME Terminal keeps F10 (and F1): F10's route is Ctrl+Q pressed twice, never a single Ctrl+Q (review round 2).
        var gnome = Gnome();
        Assert.Equal("Ctrl+Q twice Quit", Shown(gnome, "{F10} Quit"));
        // Where the host keeps Ctrl+Q as well, the C menu's Quit is the route.
        var both = TerminalHost.Detect(name => name switch { "GNOME_TERMINAL_SCREEN" => "1", "ZELLIJ" => "0", _ => null }, false, false);
        Assert.Equal("the C menu Quit", Shown(both, "{F10} Quit"));
        // A key row takes its routes before it is cut to the width: it was cut, ending in "...".
        var frame = new TerminalFrame(30, 2) { KeyRow = text => gnome.Advertise(text) };
        frame.Put(1, 0, HintRowTests.Row("{F1} Help  {F10} Quit"));
        string row = string.Concat(frame.Compose(TerminalLook.Build(new LookInputs { Tier = GlyphTier.Safe })).Rows[1].Select(cell => cell.Text));
        Assert.Equal("? Help  Ctrl+Q twice Quit", row.TrimEnd());
    }

    private static TerminalHost Gnome() => TerminalHost.Detect(name => name switch
    {
        "GNOME_TERMINAL_SCREEN" => "/org/gnome/Terminal/screen/1", "VTE_VERSION" => "7600", "XDG_CURRENT_DESKTOP" => "GNOME", _ => null,
    }, false, false);

    [Fact]
    public void Where_the_host_keeps_F10_key_rows_fit_its_longer_route_and_cover_the_row_under_them()
    {
        // F10's route, "Ctrl+Q twice", is 9 cells longer: rows are fitted as the host shows them (review round 3, L7).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-gnome-key-rows");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        session.Host = Gnome();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        foreach (var (width, height) in new[] { (60, 18), (40, 12) })
        {
            string keys = fixture.Frame(width, height).Split('\n')[height - 1];
            Assert.Contains("Ctrl+Q twice Quit", keys, StringComparison.Ordinal);
            Assert.DoesNotContain("...", keys, StringComparison.Ordinal);
        }
        // Ctrl+Q's first press covers the whole key row: no tail of the row under it stays.
        fixture.Key("Q", KeyMods.Ctrl);
        string pending = fixture.Frame(40, 12).Split('\n')[11];
        Assert.Equal("Ctrl+Q again within 3 seconds quits.", pending.TrimEnd());
        // A shorter row put over a longer one at the start of the key row covers it.
        var frame = new TerminalFrame(30, 2) { KeyRow = text => Gnome().Advertise(text) };
        frame.Put(1, 0, HintRowTests.Row("{Enter} Open  {Back} Up  {F3} View  {F10} Quit"));
        frame.Put(1, 0, HintRowTests.Row("{F10} Quit"));
        string row = string.Concat(frame.Compose(TerminalLook.Build(new LookInputs { Tier = GlyphTier.Safe })).Rows[1].Select(cell => cell.Text));
        Assert.Equal("Ctrl+Q twice Quit", row.TrimEnd());
    }

    [Fact]
    public void Text_typed_into_Helps_find_on_the_key_row_shows_as_typed_where_the_host_routes_keys()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-gnome-help-find");
        var session = fixture.Start();
        session.Host = Gnome();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F1");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Key atlas", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("/");
        fixture.Type("F10");
        // Typed text is no key hint: F10 stays F10, never GNOME's route for it (review round 4, #15).
        string last = fixture.Frame(80, 24).Split('\n')[23];
        Assert.Contains("Find in Help > F10", last, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+Q", last, StringComparison.Ordinal);
    }

    [Fact]
    public void Shift_sends_home_end_and_pages_where_macos_terminal_keeps_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("host-mac-home");
        foreach (string name in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        session.Host = Profiles[9].Host();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End", KeyMods.Shift);
        Assert.Contains("\"c.txt\"", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Home", KeyMods.Shift);
        string home = fixture.Frame();
        // The parent row, focused: at the fixture's root its line reads "Top of the fixture".
        Assert.True(home.Contains("Top of the fixture", StringComparison.Ordinal), home);
        string help = fixture.Frame();
        session.OnKey(new KeyChord("/", KeyMods.Shift), "?");
        help = fixture.Frame(200, 400);
        Assert.Contains("Use Option as Meta key", help, StringComparison.Ordinal);
        Assert.Contains("press them with Shift", help, StringComparison.Ordinal);
    }
}
