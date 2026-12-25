using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using FileCat.Core.Commands;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalFileDiffTests
{
    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    public void Outer_archive_member_compares_to_local_namesake_without_writing(string format)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-archive-" + format);
        string archive = Path.Join(fixture.Source, "bundle." + format);
        string local = Path.Join(fixture.Destination, "notes.txt");
        CreateArchive(archive, format, "first\nchanged\n");
        File.WriteAllText(local, "first\nsecond\n");
        byte[] before = File.ReadAllBytes(archive), localBefore = File.ReadAllBytes(local);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle." + format, StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        WaitForBothPanelsToFinishListing(fixture, session);
        fixture.Key("End"); fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("Changed", StringComparison.Ordinal)), fixture.Frame(120, 30));
        fixture.Key("Tab");
        Assert.Contains("FILE DIFF / HEX", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Equal(localBefore, File.ReadAllBytes(local));
        Assert.Empty(fixture.Journals());
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar")]
    public void Changed_outer_archive_with_same_member_metadata_is_refused_before_comparison(string format)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-archive-stale-" + format);
        string archive = Path.Join(fixture.Source, "bundle." + format);
        string local = Path.Join(fixture.Destination, "notes.txt");
        CreateArchive(archive, format, "first\nchanged\n");
        File.WriteAllText(local, "first\nsecond\n");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle." + format, StringComparison.Ordinal)));
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        WaitForBothPanelsToFinishListing(fixture, session);
        fixture.Key("End");
        string replacement = Path.Join(fixture.Root, "replacement." + format);
        CreateArchive(replacement, format, "first\nmutated\n"); // Same length and member timestamp.
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(archive));
        File.Move(replacement, archive, overwrite: true);
        byte[] current = File.ReadAllBytes(archive), localBefore = File.ReadAllBytes(local);
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("archive or selected member changed", StringComparison.Ordinal)),
            fixture.Frame(120, 30));
        Assert.Equal(current, File.ReadAllBytes(archive));
        Assert.Equal(localBefore, File.ReadAllBytes(local));
        Assert.Empty(fixture.Journals());
    }

    private static void WaitForBothPanelsToFinishListing(TerminalSessionFixture fixture, LocalTerminalSession session)
    {
        // The name can render in the other panel before its listing is complete; I correctly refuses until both settle.
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
    }

    private static void CreateArchive(string path, string format, string content)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
        using var output = File.Create(path);
        if (format == "zip")
        {
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("notes.txt");
            entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open(); stream.Write(bytes);
        }
        else
        {
            using var tar = new TarWriter(output, TarEntryFormat.Ustar);
            using var data = new MemoryStream(bytes);
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "notes.txt")
            {
                DataStream = data,
                ModificationTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
            });
        }
    }

    [Fact]
    public void I_compares_namesakes_with_line_endings_and_exact_hex_without_writing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-text");
        string left = Path.Join(fixture.Source, "notes.txt");
        string right = Path.Join(fixture.Destination, "notes.txt");
        File.WriteAllText(left, "first\nsecond\n");
        File.WriteAllText(right, "first\r\nchanged\n");
        byte[] leftBefore = File.ReadAllBytes(left), rightBefore = File.ReadAllBytes(right);
        fixture.Start();
        Assert.True(fixture.WaitListedInBoth("notes.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("Line-ending change", StringComparison.Ordinal)), fixture.Frame(120, 30));
        string text = fixture.Frame(120, 30);
        Assert.Contains("[LF]", text, StringComparison.Ordinal);
        Assert.Contains("[CRLF]", text, StringComparison.Ordinal);
        Assert.Contains("LEFT", text, StringComparison.Ordinal);
        Assert.Contains("RIGHT", text, StringComparison.Ordinal);
        fixture.Key("Down");
        string changed = fixture.Frame(120, 30);
        Assert.Contains("Changed", changed, StringComparison.Ordinal);
        Assert.Contains("second", changed, StringComparison.Ordinal);
        Assert.Contains("changed", changed, StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.Contains("FILE DIFF / HEX", fixture.Frame(120, 30), StringComparison.Ordinal);
        Assert.Contains("Offset 0x", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("P");
        string paths = fixture.Frame(120, 30);
        Assert.Contains(left, paths, StringComparison.Ordinal);
        Assert.Contains(right, paths, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("FILE DIFF / HEX", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(leftBefore, File.ReadAllBytes(left));
        Assert.Equal(rightBefore, File.ReadAllBytes(right));
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Page Down and Page Up through a long hunk show every row once, and the HUNK row says which: the step was two rows
    /// longer than the page, so two rows of every page were never drawn (the twelfth review).
    /// </summary>
    [Fact]
    public void C_and_n_N_are_named_in_the_file_diff_keys_C_in_the_viewers_and_both_in_Help()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-keys");
        File.WriteAllText(Path.Join(fixture.Source, "tabs.txt"), "a\tb\nsame\n");
        File.WriteAllText(Path.Join(fixture.Destination, "tabs.txt"), "a\tc\nsame\n");
        var session = fixture.Start();
        Assert.True(fixture.WaitListedInBoth("tabs.txt"), fixture.Frame());
        fixture.Key("End");
        // The viewer's C marks tabs (H-08): its key row names it where there is room, in the text view.
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW  [TEXT]", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Tab Hex  I Facts  Shift+H Help", fixture.Frame(80, 24).Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Escape");
        // File diff names n/N (L-39) and C beside its hunk keys.
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("HUNK 1 / 1", StringComparison.Ordinal)), fixture.Frame());
        Assert.StartsWith("Up/Down/n/N Hunk  PgUp/PgDn Lines  Tab Text/Hex  C Tabs  P Paths  Esc Back",
            fixture.Frame(80, 24).Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Escape");
        var help = session.HelpLinesForTests(120).Select(line => line.Text.TrimEnd()).ToList();
        Assert.Contains("  n/N            goes to the next / previous hunk", help);
        Assert.Contains("  C              marks tabs in the text", help);
    }

    [Fact]
    public void Paging_a_long_hunk_shows_every_line_and_says_which()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-pages");
        string left = Path.Join(fixture.Source, "long.txt"), right = Path.Join(fixture.Destination, "long.txt");
        File.WriteAllText(left, string.Concat(Enumerable.Range(0, 20).Select(i => $"left {i:D2}\n")));
        File.WriteAllText(right, string.Concat(Enumerable.Range(0, 20).Select(i => $"right {i:D2}\n")));
        fixture.Start();
        Assert.True(fixture.WaitListedInBoth("long.txt"), fixture.Frame());
        fixture.Key("End");
        // A panel message stays with the panels: the diff showed "Nothing was deleted." as a warning (the sixteenth review).
        fixture.Key("C", KeyMods.Ctrl);
        Assert.Contains("Internal clipboard", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("HUNK 1 / 1", StringComparison.Ordinal)), fixture.Frame(60, 18));
        Assert.DoesNotContain("Internal clipboard", fixture.Frame(60, 18), StringComparison.Ordinal);
        static (int First, int Last, int Total) Range(string frame)
        {
            var match = System.Text.RegularExpressions.Regex.Match(frame, @"HUNK 1 / 1   Lines (\d+)-(\d+)/(\d+)");
            Assert.True(match.Success, frame);
            return (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value));
        }
        foreach (string key in new[] { "PageDown", "PageUp" })
        {
            var seen = new HashSet<int>();
            var (first, last, total) = Range(fixture.Frame(60, 18));
            Assert.Equal(40, total);
            for (int step = 0; step < 20; step++)
            {
                string frame = fixture.Frame(60, 18);
                for (int line = first; line <= last; line++) seen.Add(line);
                // Each listed line is on screen: the first side's lines as "<", the other side's as ">".
                Assert.Contains(first <= 20 ? $"left {first - 1:D2}" : $"right {first - 21:D2}", frame, StringComparison.Ordinal);
                if (key == "PageDown" ? last >= total : first <= 1) break;
                fixture.Key(key);
                (first, last, total) = Range(fixture.Frame(60, 18));
            }
            Assert.Equal(Enumerable.Range(1, total), seen.Order());
        }
        // Every line of this hunk fits, so Pan is not named and one key row holds the keys at 60 columns.
        string[] rows = fixture.Frame(60, 18).Split('\n');
        Assert.StartsWith("Up/Down Hunk  PgUp/PgDn Lines  Tab Mode  P Paths  Esc Back", rows[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("Left/Right", rows[^1], StringComparison.Ordinal);
        // Pan stops where the hunk's longest line still shows: these lines fit, so Right moves nothing and blanks nothing.
        fixture.Key("Home");
        fixture.Key("Right");
        string unpanned = fixture.Frame(60, 18);
        Assert.Contains("left 00", unpanned, StringComparison.Ordinal);
        Assert.DoesNotContain("pan +", unpanned, StringComparison.Ordinal);
        // Hex mode counts runs, and at 60 columns its rows hold eight bytes, so no row is cut in its ASCII column.
        fixture.Key("Tab");
        string hex = fixture.Frame(60, 18);
        Assert.Contains("RUN 1 / ", hex, StringComparison.Ordinal);
        Assert.Contains(hex.Split('\n'), row => row.StartsWith("L 0x", StringComparison.Ordinal) && row.TrimEnd().EndsWith('|'));
        Assert.DoesNotContain(hex.Split('\n'), row => row.StartsWith("L 0x", StringComparison.Ordinal) && row.Contains("...", StringComparison.Ordinal));
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Hex mode pages through a run's bytes and says which lines are shown, and a run longer than its 4 KiB sample says so:
    /// a fixed 32-byte sample hid most of a run without a word (the fourteenth review).
    /// </summary>
    [Fact]
    public void Hex_mode_pages_through_a_run_and_says_how_much_is_shown()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-hex-pages");
        byte[] zeros = new byte[10_000], changed = new byte[10_000];
        for (int i = 100; i < 200; i++) changed[i] = 0xFF;
        for (int i = 1_000; i < 7_000; i++) changed[i] = 0xEE;
        File.WriteAllBytes(Path.Join(fixture.Source, "bin.dat"), zeros);
        File.WriteAllBytes(Path.Join(fixture.Destination, "bin.dat"), changed);
        fixture.Start();
        Assert.True(fixture.WaitListedInBoth("bin.dat"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / HEX", StringComparison.Ordinal) &&
            frame.Contains("RUN 1 / 2", StringComparison.Ordinal)), fixture.Frame(60, 18));
        // The first run: 100 bytes from 0x64 with eight around it, 116 bytes in lines of eight at 60 columns.
        string first = fixture.Frame(60, 18);
        Assert.Contains("RUN 1 / 2   Lines 1-3/15", first, StringComparison.Ordinal);
        Assert.Contains("Offset 0x64  ·  100 differing bytes", first, StringComparison.Ordinal);
        Assert.DoesNotContain("shown", first, StringComparison.Ordinal);
        fixture.Key("PageDown");
        Assert.Contains("RUN 1 / 2   Lines 4-6/15", fixture.Frame(60, 18), StringComparison.Ordinal);
        // n/N step through the runs as through hunks (L-39), named where the row has room.
        Assert.Contains("Up/Down/n/N Run  PgUp/PgDn Lines", fixture.Frame(60, 18), StringComparison.Ordinal);
        // The second run is longer than the sample: it says how much of it is shown.
        fixture.Key("Down");
        string second = fixture.Frame(60, 18);
        // 4,096 bytes of the run and the eight before it, in 513 lines: "4.0 KiB" counts the run's own bytes (the seventeenth
        // review: the sample had started eight bytes early and held 4,088 of them).
        Assert.Contains("RUN 2 / 2   Lines 1-3/513", second, StringComparison.Ordinal);
        Assert.Contains("Offset 0x3E8  ·  6,000 differing bytes  ·  4.0 KiB shown", second, StringComparison.Ordinal);
        // A binary pair has no text side: Tab is not named, and pressing it says why here, not later on the panels.
        Assert.DoesNotContain("Tab ", second, StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.Contains("This pair has no text view; the note below says why.", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Contains("Offset 0x3E8  ·  6,000 differing bytes  ·  first 4.0 KiB shown", fixture.Frame(80, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// The pan reaches the end of a line counted in the cells drawn: a line of tabs expands to 8 cells each (H-08), far wider
    /// than its length, and the pan stopped at its length (the fourteenth review). Pan is named where it can move.
    /// </summary>
    [Fact]
    public void The_pan_counts_the_cells_a_line_is_drawn_in()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-pan-cells");
        File.WriteAllText(Path.Join(fixture.Source, "tabs.txt"), "same\n" + new string('\t', 30) + "end left\n");
        File.WriteAllText(Path.Join(fixture.Destination, "tabs.txt"), "same\n" + new string('\t', 30) + "end right\n");
        fixture.Start();
        Assert.True(fixture.WaitListedInBoth("tabs.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("HUNK 1 / 1", StringComparison.Ordinal)), fixture.Frame(60, 18));
        Assert.Contains("Left/Right Pan", fixture.Frame(60, 18), StringComparison.Ordinal);
        for (int i = 0; i < 20; i++) fixture.Key("Right");
        string end = fixture.Frame(60, 18);
        Assert.Contains("end left", end, StringComparison.Ordinal);
        Assert.Contains("end right", end, StringComparison.Ordinal);
        Assert.Matches(@"pan \+\d+", end);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// A byte's marks sit on its own cells at any address width: past 4 GiB the address takes a ninth digit, and marks drawn
    /// at fixed columns covered the neighbouring digits, showing bytes that are not in the file (the fifteenth review).
    /// </summary>
    [Theory]
    [InlineData(8, 0x10L, 8)]
    [InlineData(9, 0x100000000L, 8)]
    [InlineData(9, 0x100000000L, 12)]
    [InlineData(16, 0x7FFFFFFFFFFFFF00L, 12)]
    public void Hex_marks_sit_on_their_own_bytes_at_any_address_width(int digits, long address, int perRow)
    {
        byte[] bytes = [.. Enumerable.Range(0, perRow).Select(i => (byte)(0x41 + i))];
        string line = LocalTerminalSession.HexSampleLine("L", "0x" + address.ToString("X" + digits, CultureInfo.InvariantCulture), bytes, 0, perRow);
        for (int i = 0; i < perRow; i++)
        {
            var (hex, ascii) = LocalTerminalSession.HexColumns(digits, perRow, i);
            Assert.Equal(bytes[i].ToString("X2", CultureInfo.InvariantCulture), line.Substring(hex, 2));
            Assert.Equal((char)bytes[i], line[ascii]);
        }
    }

    [Fact]
    public void Two_marked_binary_files_show_exact_difference_and_no_text_claim()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-binary");
        string left = Path.Join(fixture.Source, "a.bin");
        string right = Path.Join(fixture.Source, "b.bin");
        File.WriteAllBytes(left, [0, 1, 2, 3, 4]);
        File.WriteAllBytes(right, [0, 1, 2, 9, 4]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        Assert.Contains("Left 2 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / HEX", StringComparison.Ordinal) &&
            frame.Contains("Offset 0x3", StringComparison.Ordinal)), fixture.Frame(120, 30));
        string frame = fixture.Frame(120, 30);
        Assert.Contains("At least one file looks binary", frame, StringComparison.Ordinal);
        Assert.Contains("00 01 02 03 04", frame, StringComparison.Ordinal);
        fixture.Key("T");
        Assert.Contains("FILE DIFF / HEX", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4 }, File.ReadAllBytes(left));
        Assert.Equal(new byte[] { 0, 1, 2, 9, 4 }, File.ReadAllBytes(right));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Connected_server_file_compares_with_local_namesake_and_refuses_a_later_revision()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/notes.txt", "first\nchanged\n");
        using var fixture = new TerminalSessionFixture("file-diff-server");
        string local = Path.Join(fixture.Source, "notes.txt");
        File.WriteAllText(local, "first\nsecond\n");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
            frame.Contains("Remote password", StringComparison.Ordinal) ||
            session.ActiveListingReady && frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
        if (fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal) ||
            session.ActiveListingReady && frame.Contains("notes.txt", StringComparison.Ordinal)) &&
            fixture.Frame().Contains("Remote password", StringComparison.Ordinal))
        {
            session.OnPaste("secret");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Split("notes.txt", StringSplitOptions.None).Length >= 3), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal) &&
            frame.Contains("Changed", StringComparison.Ordinal)), fixture.Frame(120, 30));
        fixture.Key("P");
        string paths = fixture.Frame(120, 30);
        Assert.Contains("sftp://", paths, StringComparison.Ordinal);
        Assert.Contains(local, paths, StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");
        Assert.Equal("first\nchanged\n", server.Read("/home/user/notes.txt"));
        Assert.Equal("first\nsecond\n", File.ReadAllText(local));
        Assert.Empty(fixture.Journals());

        server.File("/home/user/notes.txt", "changed after listing");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was listed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("changed after listing", server.Read("/home/user/notes.txt"));
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Ctrl+Q's first press answers on the page that is open, on its key row, and the hint leaves when its three seconds
    /// end. As a panel message the diff never showed it, and the panels showed it after it had run out (the seventeenth
    /// review).
    /// </summary>
    [Fact]
    public void Ctrl_Q_answers_on_the_open_page_and_its_hint_runs_out()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("file-diff-quit-hint");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "left\n");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "right\n");
        fixture.Start();
        // Both listings complete, not only drawn: under load I once came before the other panel's listing settled.
        Assert.True(fixture.WaitListedInBoth("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FILE DIFF / TEXT", StringComparison.Ordinal)), fixture.Frame(60, 18));
        fixture.Key("Q", KeyMods.Ctrl);
        Assert.Equal("Ctrl+Q again within 3 seconds quits; F10 quits at once.", fixture.Frame(60, 18).Split('\n')[^1].TrimEnd());
        Assert.Equal("Press Ctrl+Q again within 3 seconds to quit (F10 quits at once).",
            fixture.Frame(80, 24).Split('\n')[^1].TrimEnd());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Split("a.txt", StringSplitOptions.None).Length >= 3 &&
            !frame.Contains("Ctrl+Q again", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("Ctrl+Q again", fixture.Frame(60, 18), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
    }
}
