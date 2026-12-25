using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The numpad and the other keys that the kitty keyboard protocol numbers in Unicode's private use area, and the numpad of
/// a terminal in keypad mode: each acts as its main key does, or types nothing. Every key here is the bytes a terminal sends.
/// </summary>
public sealed class TerminalNumpadKeyTests
{
    private static readonly string Esc = ((char)0x1B).ToString();

    /// <summary>The protocol's number for each numpad key, and the main key it doubles.</summary>
    private static readonly (int Numpad, char Main)[] Twins =
    [
        (57399, '0'), (57400, '1'), (57401, '2'), (57402, '3'), (57403, '4'), (57404, '5'), (57405, '6'), (57406, '7'),
        (57407, '8'), (57408, '9'), (57409, '.'), (57410, '/'), (57411, '*'), (57412, '-'), (57413, '+'), (57414, '\r'),
        (57415, '='), (57416, ','),
    ];

    private static string Kitty(int number, string rest = "") => Esc + "[" + number.ToString(CultureInfo.InvariantCulture) + rest + "u";

    /// <summary>The one key and text the bytes give; a key without text has none, whether the toolkit says null or "".</summary>
    private static (KeyChord Chord, string? Text) One(string bytes)
    {
        var (chord, text) = Assert.Single(HostKeys.Decode(bytes));
        return (chord, text is { Length: > 0 } ? text : null);
    }

    [Fact]
    public void Every_numpad_key_gives_the_key_and_text_of_its_main_key()
    {
        foreach (var (numpad, main) in Twins)
        {
            string text = main == '\r' ? "" : ((int)main).ToString(CultureInfo.InvariantCulture);
            // NumLock (128), Shift, Alt, Ctrl and mixtures of them; a press and a repeat, reported as such; and the text the
            // key types, where the terminal reports it.
            foreach (string rest in new[] { "", ";129", ";2", ";3", ";5", ";6", ";7", ";131", ";133", ";1:1", ";1:2", ";129:1" })
                Assert.Equal(HostKeys.Decode(Kitty(main, rest)), HostKeys.Decode(Kitty(numpad, rest)));
            if (text.Length > 0)
                Assert.Equal(HostKeys.Decode(Kitty(main, ";129;" + text)), HostKeys.Decode(Kitty(numpad, ";129;" + text)));
            // A key's release does nothing.
            Assert.Empty(HostKeys.Decode(Kitty(numpad, ";129:3")));
        }
        // The same said outright, for the keys FileCat acts on.
        Assert.Equal((new KeyChord("Enter", KeyMods.None), null), One(Kitty(57414)));
        Assert.Equal((new KeyChord("Enter", KeyMods.None), null), One(Kitty(57414, ";129")));
        Assert.Equal((new KeyChord("Enter", KeyMods.Ctrl), null), One(Kitty(57414, ";133")));
        Assert.Equal((new KeyChord("D1", KeyMods.None), "1"), One(Kitty(57400, ";129;49")));
        Assert.Equal((new KeyChord("D1", KeyMods.None), "1"), One(Kitty(57400, ";129")));
        Assert.Equal((new KeyChord("D1", KeyMods.Alt), null), One(Kitty(57400, ";131")));
        Assert.Equal((new KeyChord("/", KeyMods.None), "/"), One(Kitty(57410)));
        Assert.Equal((new KeyChord("*", KeyMods.None), "*"), One(Kitty(57411)));
        // A Czech numpad types a comma with its decimal key, as the terminal reports.
        Assert.Equal((new KeyChord(",", KeyMods.None), ","), One(Kitty(57409, ";129;44")));
    }

    [Fact]
    public void A_character_that_the_terminal_sends_once_more_after_its_key_is_typed_once()
    {
        foreach (var (numpad, main) in Twins.Where(twin => twin.Main != '\r'))
        {
            string text = ((int)main).ToString(CultureInfo.InvariantCulture);
            foreach (int number in new[] { main, numpad })
            {
                Assert.Equal(main.ToString(), One(Kitty(number, ";129;" + text) + main).Text);
                // The same key pressed twice, and another character after it, are typed.
                Assert.Equal(main.ToString() + main, string.Concat(HostKeys.Decode(Kitty(number, ";129;" + text) + main + main).Select(key => key.Text)));
                Assert.Equal(main + "a", string.Concat(HostKeys.Decode(Kitty(number, ";129;" + text) + "a").Select(key => key.Text)));
            }
        }
    }

    [Fact]
    public void Menu_pause_media_and_lone_modifier_keys_have_a_name_and_type_nothing()
    {
        Assert.Equal((new KeyChord("Apps", KeyMods.None), null), One(Kitty(57363)));
        Assert.Equal((new KeyChord("Apps", KeyMods.Shift), null), One(Kitty(57363, ";130")));
        Assert.Equal((new KeyChord("Pause", KeyMods.None), null), One(Kitty(57362)));
        // F25 to F35, the media and volume keys, Meta and the fifth-level shift, and a number the protocol may add.
        foreach (int number in Enumerable.Range(57388, 11).Concat(Enumerable.Range(57428, 13)).Concat([57446, 57452, 57454, 57500]))
            foreach (string rest in new[] { "", ";129", ";5", ";1:1" })
            {
                var (chord, text) = One(Kitty(number, rest));
                Assert.Null(text);
                Assert.Equal("Key" + number.ToString("X", CultureInfo.InvariantCulture), chord.Key);
            }
        // Numpad 5 without NumLock, in the protocol's three forms: the toolkit failed on the second, which ended the session.
        foreach (string clear in new[] { Kitty(57427), Esc + "[57427~", Kitty(57427, ";129"), Esc + "[57427;129~" })
            Assert.Equal((new KeyChord("Clear", KeyMods.None), null), One(clear));
        Assert.Equal((new KeyChord("Clear", KeyMods.Ctrl), null), One(Esc + "[57427;5~"));
        foreach (string plain in new[] { Esc + "[E", Esc + "[1;1E", Esc + "[1;129E" })
            Assert.All(HostKeys.Decode(plain), key => Assert.True(string.IsNullOrEmpty(key.Text)));
        // An unknown five-digit key of the older form fails as little as a two-digit one.
        Assert.Empty(HostKeys.Decode(Esc + "[57999~"));
    }

    [Fact]
    public void A_typed_private_use_character_stays_text()
    {
        // A Nerd Font symbol, and the character whose number the protocol gives numpad Enter.
        foreach (string typed in new[] { ((char)0xE0B0).ToString(), ((char)0xE046).ToString() })
        {
            Assert.Equal((new KeyChord(typed, KeyMods.None), typed), One(typed));
            // As text that no key made, which the protocol reports under key number 0.
            Assert.Equal(typed, One(Kitty(0, ";;" + ((int)typed[0]).ToString(CultureInfo.InvariantCulture))).Text);
        }
    }

    [Fact]
    public void Text_that_no_key_made_is_typed()
    {
        // An input method, a dead key or Option on a Mac: key number 0 and the text alone. An accented letter, the @ and [
        // that a Czech Mac layout types with Option, a letter with a combining caron, and two characters at once.
        foreach (string typed in new[] { ((char)0xE5).ToString(), "@", "[", "d" + (char)0x030C, (char)0x65E5 + ((char)0x672C).ToString() })
        {
            string points = string.Join(':', typed.EnumerateRunes().Select(rune => rune.Value.ToString(CultureInfo.InvariantCulture)));
            foreach (string mods in new[] { "", "1", "129" })
            {
                var (chord, text) = One(Kitty(0, ";" + mods + ";" + points));
                Assert.Equal(typed, text);
                Assert.Equal(new KeyChord(typed, KeyMods.None), chord);
            }
        }
        // Without text the number names no key.
        Assert.Empty(HostKeys.Decode(Kitty(0)));
        // A key that types two characters, as the lam-alef key of an Arabic layout does, types both.
        Assert.Equal(((char)0x0644).ToString() + (char)0x0627, One(Kitty(0x0644, ";;1604:1575")).Text);
    }

    [Fact]
    public void The_numpad_of_a_terminal_in_keypad_mode_gives_the_main_keys()
    {
        Assert.Equal((new KeyChord("Enter", KeyMods.None), null), One(Esc + "OM"));
        foreach (var (final, main) in "Xjklmnopqrstuvwxy".Zip("=*+,-./0123456789"))
            Assert.Equal(One(main.ToString()), One(Esc + "O" + final));
        // Typed one after another, and with text between them, each stays itself.
        Assert.Equal(["D1", "-", "A", "Enter", "D2"],
            HostKeys.Decode(Esc + "Oq" + Esc + "Om" + "a" + Esc + "OM" + Esc + "Or").Select(key => key.Chord.Key));
        // Alt+Shift+O and an O right after it, whose three characters name no key: the toolkit failed on them.
        Assert.Empty(HostKeys.Decode(Esc + "OO"));
        Assert.Equal(new KeyChord("A", KeyMods.None), One(Esc + "OOa").Chord);
        // The keys that share the form keep their meaning: F1 to F4, the arrows, Home and End.
        Assert.Equal(["F1", "F2", "F3", "F4", "Up", "Down", "Right", "Left", "Home", "End"],
            "PQRSABCDHF".Select(final => One(Esc + "O" + final).Chord.Key));
    }

    /// <summary>A Windows session without key overrides, on private folders.</summary>
    private sealed class WindowsSession : IDisposable
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private readonly OwnerDispatcher _owner;
        private readonly WindowsPermissionTerminalTests.WindowsTestPaths _paths = new();

        internal WindowsSession()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Join(Folder, "a.txt"), "a");
            _owner = new OwnerDispatcher(_pending.Enqueue);
            Session = new LocalTerminalSession(_paths, _owner, jobFactory: (files, providers) =>
                new JobManager(files, providers, _paths.Journals, ArchiveJobBackends.Empty, new NoStorageTransforms(),
                    mutationCoordinator: _paths.MutationOwner));
        }

        internal LocalTerminalSession Session { get; }
        internal string Folder => Path.Join(_paths.Left, "sub");

        internal string Frame()
        {
            while (_pending.TryDequeue(out var callback)) callback();
            return Session.Render(80, 24).AsMonospaceText();
        }

        internal bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));

        public void Dispose()
        {
            _owner.Stop();
            Session.Dispose();
            _paths.Dispose();
        }
    }

    /// <summary>
    /// Opens the folder <c>sub</c> with numpad Enter, types a command that writes <c>a1</c> to a file, its digit on the
    /// numpad, and presses numpad Enter; then runs the command FileCat hands over and returns what it wrote.
    /// </summary>
    private static string RunFromNumpad(LocalTerminalSession session, Func<Func<string, bool>, bool> wait, Func<string> frame,
        string rest, string folder)
    {
        Assert.True(wait(shown => shown.Contains("sub/", StringComparison.Ordinal)), frame());
        session.OnKey(new KeyChord("End", KeyMods.None), null);
        HostKeys.Send(session, Kitty(57414, rest));
        Assert.True(wait(shown => shown.Contains("a.txt", StringComparison.Ordinal)), frame());
        HostKeys.Send(session, ";");
        Assert.True(wait(shown => shown.Contains("Enter Run", StringComparison.Ordinal)), frame());
        HostKeys.Send(session, "echo a" + Kitty(57400, ";129;49") + ">out.txt");
        Assert.Contains("; echo a1>out.txt", frame(), StringComparison.Ordinal);
        HostKeys.Send(session, Kitty(57414, rest));
        using var handoff = session.TakeHandoff();
        Assert.True(handoff is not null, frame());
        Assert.Equal(0, handoff.Run());
        return File.ReadAllText(Path.Join(folder, "out.txt")).TrimEnd();
    }

    [Theory]
    [InlineData("")]
    [InlineData(";129")]
    public void Numpad_Enter_runs_the_command_line(string rest)
    {
        if (OperatingSystem.IsWindows())
        {
            using var windows = new WindowsSession();
            Assert.Equal("a1", RunFromNumpad(windows.Session, windows.Wait, windows.Frame, rest, windows.Folder));
            return;
        }
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("numpad-command");
        string folder = Directory.CreateDirectory(Path.Join(fixture.Source, "sub")).FullName;
        File.WriteAllText(Path.Join(folder, "a.txt"), "a");
        var session = fixture.Start();
        Assert.Equal("a1", RunFromNumpad(session, fixture.WaitFor, () => fixture.Frame(), rest, folder));
    }

    [Fact]
    public void Numpad_1_opens_the_first_hotlist_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("numpad-hotlist");
        Directory.CreateDirectory(Path.Join(fixture.Source, "deep"));
        File.WriteAllText(Path.Join(fixture.Source, "deep", "inside.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        HostKeys.Send(session, "'a");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Down");
        HostKeys.Send(session, Kitty(57414, ";129"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside.txt", StringComparison.Ordinal)), fixture.Frame());
        HostKeys.Send(session, "'");
        HostKeys.Send(session, Kitty(57400, ";129;49"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("deep/", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Hotlist: ", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void Numpad_Enter_submits_a_password_and_adds_nothing_to_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("numpad-password");
        FileCat.Tests.ArchivePasswordReadFixture.Create(Path.Join(fixture.Source, "protected.7z"), rar: false, hidden: true, password: "Secret1");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("protected.7z", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        HostKeys.Send(session, Kitty(57414));
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
        // The last character on the numpad; Pause and Volume up between them; and numpad Enter.
        HostKeys.Send(session, "Secret" + Kitty(57362) + Kitty(57439) + Kitty(57400, ";129;49"));
        HostKeys.Send(session, Kitty(57414, ";129"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("folder/", StringComparison.Ordinal) &&
            !frame.Contains("UNLOCK ARCHIVE", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Numpad_Enter_accepts_a_copy_review_and_leaves_its_destination_alone()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("numpad-copy");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "copied");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        // Keys that type nothing leave the destination as it is, too.
        string before = fixture.Frame();
        HostKeys.Send(session, Kitty(57362) + Kitty(57440) + Kitty(57427) + Esc + "[57427~");
        Assert.Equal(before, fixture.Frame());
        HostKeys.Send(session, Kitty(57414, ";129"));
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
        Assert.Equal("copied", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
        Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(fixture.Destination).Select(Path.GetFileName));
    }

    [Fact]
    public void Menu_opens_the_Actions_menu_and_numpad_signs_act_on_the_panels()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("numpad-panels");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        HostKeys.Send(session, Kitty(57363));
        Assert.Contains("FILECAT / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Numpad / opens the filter, as / does, and never the shell that the desktop's Num/ opens.
        HostKeys.Send(session, Kitty(57410, ";129;47"));
        Assert.Null(session.TakeHandoff());
        HostKeys.Send(session, "a" + Kitty(57362) + Kitty(57439) + Kitty(57446, ";9") + Kitty(57388));
        string shown = fixture.Frame();
        Assert.Contains(shown.Split('\n'), line => line.TrimEnd().EndsWith("> a", StringComparison.Ordinal));
        Assert.DoesNotContain(@"\u{", shown, StringComparison.Ordinal);
    }
}
