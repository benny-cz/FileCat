using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The optional vi keys (M-47): <c>"navigation": "vi"</c> in terminal-keys.json; hjkl, gg/G and Ctrl+D/U on the panels, the
/// viewer, disk usage, Help and the lists; / n N on the panels; q closing viewers and dialogs; : the command palette, which
/// holds what vi's keys took; letters as text wherever a page takes text; and the movement ids the key file remaps.
/// </summary>
public sealed class TerminalViKeysTests
{
    private const string ViFile = "{ \"navigation\": \"vi\" }";

    private static TerminalSessionFixture Fixture(string name, string? keys = ViFile)
    {
        var fixture = new TerminalSessionFixture(name);
        if (keys is not null) File.WriteAllText(Path.Join(fixture.Root, TerminalKeyOverrides.FileName), keys);
        return fixture;
    }

    private static string FocusedRow(string frame) =>
        frame.Split('\n').FirstOrDefault(line => line.StartsWith('>')) ?? "";

    private static string Row(string frame, int row) => frame.Split('\n')[row];

    /// <summary>The panel row a name is focused on, as the number in a name like f07.txt.</summary>
    private static int FocusedNumber(TerminalSessionFixture fixture)
    {
        string row = FocusedRow(fixture.Frame());
        int at = row.IndexOf(" f", StringComparison.Ordinal);
        return at >= 0 && int.TryParse(row.AsSpan(at + 2, 2), out int number) ? number : 0;
    }

    private static string Numbered(int count)
    {
        var lines = new StringBuilder();
        for (int i = 1; i <= count; i++)
            lines.Append($"line {i:000}: ").Append(i % 50 == 0 ? "mark" : "the quick brown fox").Append('\n');
        return lines.ToString();
    }

    private static void WaitTop(TerminalSessionFixture fixture, int line) =>
        Assert.True(fixture.WaitFor(frame => Row(frame, 4).Contains($"line {line:000}:", StringComparison.Ordinal)), fixture.Frame());

    [Fact]
    public void Vi_keys_move_the_panels_open_folders_and_find_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-panels");
        foreach (string folder in new[] { "alpha", "beta" })
        {
            Directory.CreateDirectory(Path.Join(fixture.Source, folder));
            File.WriteAllText(Path.Join(fixture.Source, folder, "inside-" + folder + ".txt"), folder);
        }
        foreach (string name in new[] { "notes.md", "zeta.txt", "znotes.txt" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("znotes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        Assert.Contains("..", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // j and k move a row; G is the end and gg the top.
        fixture.Type("j");
        Assert.Contains("alpha/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains("beta/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains("alpha/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("G");
        Assert.Contains("znotes.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("g");
        // The first g waits for the second.
        Assert.Contains("znotes.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("g");
        Assert.Contains("..", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // A g followed by another key is dropped, and the key acts: g then j moves down a row.
        fixture.Type("gj");
        Assert.Contains("alpha/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // l opens the focused folder and h goes back up to it.
        fixture.Type("l");
        Assert.True(fixture.WaitFor(frame => frame.Contains("inside-alpha.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("h");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("alpha/", StringComparison.Ordinal)), fixture.Frame());

        // / is vi's search, the S prompt that jumps as a name is typed (M-48); n and N repeat it.
        fixture.Type("/");
        Assert.Contains("Find name >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("no");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("n next   N previous", session.StatusForTests, StringComparison.Ordinal);
        fixture.Type("n");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("znotes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("N");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("notes.md", StringComparison.Ordinal)), fixture.Frame());

        // H was Checksums: vi keys say where it went and open nothing; q does nothing on the panels.
        fixture.Type("H");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Contains(": then checksum opens Checksums", session.StatusForTests, StringComparison.Ordinal);
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        // : is the command palette, the Actions menu, where typing filters: Checksums is there.
        fixture.Type(":");
        Assert.Contains("FILECAT / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("checksum");
        Assert.Contains("Calculate checksums", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CHECKSUMS", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("Checksums", fixture.Stack);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Ctrl_D_and_Ctrl_U_move_half_a_page_on_the_panels()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-half-page");
        for (int i = 1; i <= 60; i++) File.WriteAllText(Path.Join(fixture.Source, $"f{i:00}.txt"), "content of f" + i.ToString("00"));
        fixture.Start();
        Assert.True(fixture.WaitListed("f01.txt"), fixture.Frame());
        // A page is what PgDn moves (from .., f00 would be row 0); half of it is what Ctrl+D moves.
        fixture.Key("Home");
        fixture.Key("PageDown");
        int page = FocusedNumber(fixture);
        Assert.True(page > 4, page.ToString());
        fixture.Key("Home");
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Equal(page / 2, FocusedNumber(fixture));
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Equal(page / 2 * 2, FocusedNumber(fixture));
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Equal(page / 2, FocusedNumber(fixture));
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Contains("..", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Vi_keys_scroll_the_viewer_and_colon_120_goes_to_line_120()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-viewer");
        File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), Numbered(300).Replace("line 007: the quick brown fox",
            "line 007: " + new string('w', 120), StringComparison.Ordinal));
        fixture.Start();
        Assert.True(fixture.WaitListed("notes.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            Row(frame, 4).Length > 0 && !frame.Contains("Loading", StringComparison.Ordinal)), fixture.Frame());
        WaitTop(fixture, 1);
        fixture.Type("j"); WaitTop(fixture, 2);
        fixture.Type("k"); WaitTop(fixture, 1);
        // Ctrl+D and Ctrl+U are half a page, as less's d and u: 9 of 18 rows at 80x24 (L-33).
        fixture.Key("D", KeyMods.Ctrl); WaitTop(fixture, 10);
        fixture.Key("U", KeyMods.Ctrl); WaitTop(fixture, 1);
        // l and h pan long lines.
        fixture.Type("l");
        Assert.Contains("pan +16", Row(fixture.Frame(), 2), StringComparison.Ordinal);
        fixture.Type("h");
        Assert.DoesNotContain("pan +", Row(fixture.Frame(), 2), StringComparison.Ordinal);
        fixture.Type("G"); WaitTop(fixture, 283);
        fixture.Type("gg"); WaitTop(fixture, 1);
        // : is the viewer's palette in vi mode; a line typed there goes to that line, as :120 does in vim.
        fixture.Type(":");
        Assert.Contains("VIEWER / COMMANDS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("120");
        Assert.Contains("Go to line 120", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Enter");
        WaitTop(fixture, 120);
        Assert.Equal("Viewer", fixture.Stack);
        // The palette names the viewer's keys: "wrap" finds -S, which wraps the long line.
        fixture.Type(":");
        fixture.Type("wrap");
        Assert.Contains("-S", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("wrapped", Row(fixture.Frame(), 2), StringComparison.Ordinal);
        // ? searches backward, in every mode (M-35); q closes the viewer.
        fixture.Type("?");
        Assert.Contains("Find text backward >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("mark");
        fixture.Key("Enter");
        WaitTop(fixture, 100);
        fixture.Type("q");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Vi_keys_browse_disk_usage_and_its_palette_goes_to_the_item()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-disk-usage");
        // Three folders of different sizes, largest first in the table: big, mid, small.
        foreach (var (folder, size) in new[] { ("big", 64 * 1024), ("mid", 16 * 1024), ("small", 4 * 1024) })
        {
            Directory.CreateDirectory(Path.Join(fixture.Source, folder));
            File.WriteAllBytes(Path.Join(fixture.Source, folder, folder + "-data.bin"), new byte[size]);
        }
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("small/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("small/", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("big/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains("mid/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("G");
        Assert.Contains("small/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains("mid/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("gg");
        Assert.Contains("big/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Contains("small/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Contains("big/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // l opens the focused folder and h goes back up.
        fixture.Type("l");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("big-data.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("h");
        Assert.True(fixture.WaitFor(frame => FocusedRow(frame).Contains("big/", StringComparison.Ordinal)), fixture.Frame());
        // G is the end here: Go to is in the palette, which the key row names.
        Assert.Contains(": Go to", fixture.Frame(120, 24).Split('\n')[^1], StringComparison.Ordinal);
        fixture.Type(":");
        Assert.Contains("DISK USAGE / COMMANDS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("go to");
        Assert.Contains("Go to this item in the panel", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Equal("Panels", fixture.Stack);
        Assert.StartsWith("Focused \"big\"", session.StatusForTests, StringComparison.Ordinal);
        Assert.Contains("big/", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // D comes back to the analysis, and q returns to the panels keeping it.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
    }

    [Fact]
    public void Vi_keys_scroll_Help_q_closes_it_and_K_takes_a_capital()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-help");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        string Position() => Row(fixture.Frame(), 22);
        // ? opens Help on the panels, at PANELS.
        fixture.Type("?");
        Assert.Contains("Key atlas 1-18 /", Position(), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains("Key atlas 2-19 /", Position(), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains("Key atlas 1-18 /", Position(), StringComparison.Ordinal);
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Contains("Key atlas 9-26 /", Position(), StringComparison.Ordinal);
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Contains("Key atlas 1-18 /", Position(), StringComparison.Ordinal);
        // l and h step through the sections; G is the end and gg the top.
        fixture.Type("l");
        Assert.Contains("[VI KEYS]", Position(), StringComparison.Ordinal);
        fixture.Type("h");
        Assert.Contains("[PANELS]", Position(), StringComparison.Ordinal);
        fixture.Type("G");
        Assert.DoesNotContain("Key atlas 1-", Position(), StringComparison.Ordinal);
        fixture.Type("gg");
        Assert.Contains("Key atlas 1-18 /", Position(), StringComparison.Ordinal);
        // The VI KEYS table names vi's keys, and says they are on.
        var help = session.HelpLinesForTests(80).Select(line => line.Text).ToList();
        int vi = help.IndexOf("VI KEYS");
        Assert.StartsWith("  j/k ", help[vi + 1], StringComparison.Ordinal);
        Assert.Contains(help, line => line.StartsWith("  gg/G ", StringComparison.Ordinal));
        Assert.Contains(help, line => line.StartsWith("  Ctrl+D/Ctrl+U ", StringComparison.Ordinal));
        Assert.Contains(help, line => line.StartsWith("Vi keys are on", StringComparison.Ordinal));
        // Under vi keys too, every section starts with its key table at 60, 80 and 120 columns (M-49).
        foreach (int width in new[] { 60, 80, 120 })
        {
            var lines = session.HelpLinesForTests(width);
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Tone == FrameTone.Accent)
                {
                    bool taskFirst = LocalTerminalSession.HelpReadabilityEnabled && lines[i].Text == "REVIEWED TRANSFERS";
                    Assert.True(i + 1 < lines.Count && (taskFirst
                        ? lines[i + 1].Tone == FrameTone.Default && lines[i + 1].Text.StartsWith("Copy to the other panel.", StringComparison.Ordinal)
                        : lines[i + 1].Tone == FrameTone.Target && lines[i + 1].Text.StartsWith("  ", StringComparison.Ordinal)) &&
                        TerminalText.Width(lines[i + 1].Text) <= width, $"{lines[i].Text} at {width}");
                }
        }
        // Under vi keys k moves up, so Key capture takes the capital K.
        fixture.Type("k");
        Assert.Equal("Panels > Help", fixture.Stack);
        fixture.Type("K");
        Assert.Equal("Panels > Help > KeyCapture", fixture.Stack);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("Panels > Help", fixture.Stack);
        // In Help's search field letters are text.
        fixture.Type("/");
        fixture.Type("jk");
        Assert.Contains("Find in Help > jk", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Question_mark_searches_Help_backward_and_n_goes_on_backward()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        // In every mode (M-47): here without vi keys.
        using var fixture = Fixture("help-backward", keys: null);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        // The top line's place in the atlas, from the position row, which a line down and back up shows again.
        int Top()
        {
            fixture.Key("Down");
            fixture.Key("Up");
            var match = Regex.Match(Row(fixture.Frame(), 22), @"Key atlas ([\d,]+)-");
            Assert.True(match.Success, Row(fixture.Frame(), 22));
            return int.Parse(match.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        }
        fixture.Key("F1");
        fixture.Frame();
        fixture.Key("End");
        fixture.Frame();
        int end = Top();
        // ? opens the field backward; Enter finds the last match above the top line, and n goes on backward.
        session.OnKey(new KeyChord("/", KeyMods.Shift), "?");
        Assert.Contains("Find backward in Help >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("stop");
        fixture.Key("Enter");
        Assert.Contains("Found stop.  n previous  N next", fixture.Frame(), StringComparison.Ordinal);
        int last = Top();
        Assert.True(last < end, $"{last} after {end}");
        fixture.Type("n");
        int previous = Top();
        Assert.True(previous < last, $"{previous} after {last}");
        // N goes the other way, back to the match below.
        fixture.Type("N");
        Assert.Equal(last, Top());
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Vi_keys_move_through_Operations_and_Find_results_and_q_closes_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-lists");
        for (int i = 1; i <= 30; i++) File.WriteAllText(Path.Join(fixture.Source, $"f{i:00}.txt"), "content of f" + i.ToString("00"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("f01.txt", StringComparison.Ordinal)), fixture.Frame());
        // Three copies, so Operations lists three jobs.
        foreach (int file in new[] { 1, 2, 3 })
        {
            fixture.Key("Home");
            for (int i = 0; i < file; i++) fixture.Type("j");
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("F8");
            Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, $"f{file:00}.txt"))), fixture.Frame());
        }
        var jobs = session.Jobs;
        Assert.Equal(3, jobs.Count);
        fixture.Key("F12");
        Assert.Contains(jobs[2].ShortId, FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains(jobs[1].ShortId, FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("gg");
        Assert.Contains(jobs[0].ShortId, FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains(jobs[1].ShortId, FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("G");
        Assert.Contains(jobs[2].ShortId, FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);

        // Find's results: j, G, gg and Ctrl+D move; Enter opens the chosen result in the panel.
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        // The form's field takes vi letters as text.
        fixture.Type("f*.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("30 found", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("SearchResults", fixture.Stack);
        string first = FocusedRow(fixture.Frame());
        fixture.Type("j");
        string second = FocusedRow(fixture.Frame());
        Assert.NotEqual(first, second);
        fixture.Type("G");
        string last = FocusedRow(fixture.Frame());
        Assert.NotEqual(second, last);
        fixture.Type("gg");
        Assert.Equal(first, FocusedRow(fixture.Frame()));
        fixture.Key("D", KeyMods.Ctrl);
        string half = FocusedRow(fixture.Frame());
        Assert.NotEqual(first, half);
        Assert.NotEqual(last, half);
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Equal(first, FocusedRow(fixture.Frame()));
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void On_a_decision_j_and_k_answer_nothing_q_leaves_it_and_job_details_reach_Go_to_through_the_palette()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-decision");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("G");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        // k (Keep both without vi keys) and j answer nothing: the decision waits, and the page says why.
        fixture.Type("k");
        fixture.Type("j");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        Assert.Contains("Vi keys: j and k answer nothing here", fixture.Frame(), StringComparison.Ordinal);
        Assert.Single(Directory.EnumerateFiles(fixture.Destination));
        // q leaves it waiting, as Esc does; Enter comes back, and S skips.
        fixture.Type("q");
        Assert.Equal("Panels > Operations", fixture.Stack);
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        fixture.Key("S");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
        // In the job's issues G is the end; Go to is in the palette.
        fixture.Key("D");
        fixture.Key("I");
        Assert.Equal("Panels > Operations > OperationDetail", fixture.Stack);
        Assert.Contains(": Go to item", fixture.Frame(120, 24).Split('\n')[^1], StringComparison.Ordinal);
        fixture.Type("G");
        Assert.Equal("Panels > Operations > OperationDetail", fixture.Stack);
        fixture.Type(":");
        Assert.Contains("JOB DETAILS / COMMANDS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("go");
        fixture.Key("Enter");
        Assert.Equal("Panels", fixture.Stack);
        Assert.StartsWith("Opened ", session.StatusForTests, StringComparison.Ordinal);
    }

    [Fact]
    public void A_palette_opened_above_the_actions_menu_leaves_the_menu_as_it_was()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-nested-palettes");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("G");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
        // The panels' C menu, Operations over it, a job's details, and their own palette over those.
        fixture.Key("C");
        Assert.Contains("FILECAT / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        string menu = fixture.Frame(100, 60);
        fixture.Key("F12");
        fixture.Key("D");
        HostKeys.Send(session, ":");
        Assert.Equal("Panels > Actions > Operations > OperationDetail > Actions", fixture.Stack);
        Assert.Contains("JOB DETAILS / COMMANDS", fixture.Frame(), StringComparison.Ordinal);
        // Esc three times: the C menu is the panels' Actions menu again, with its own entries.
        fixture.Key("Escape");
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("Panels > Actions", fixture.Stack);
        Assert.Equal(menu, fixture.Frame(100, 60));
        Assert.DoesNotContain("JOB DETAILS", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Help_with_vi_keys_names_where_h_and_l_act_and_how_the_hotlist_opens()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-help-text");
        var session = fixture.Start();
        string help = Regex.Replace(string.Join(" ", session.HelpLinesForTests(400).Select(line => line.Text)), @"\s+", " ");
        // The hotlist (I-07) is the Bookmarks command; with vi keys Ctrl+D is half a page, so ' and the palette open it.
        Assert.DoesNotContain("Bookmarks and Swap panels, the shared commands on them, are not in the terminal", help,
            StringComparison.Ordinal);
        Assert.Contains("the hotlist, which the shared Bookmarks command opens on Ctrl+D, opens with ' or from the palette", help,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+D, too where it arrives", help, StringComparison.Ordinal);
        Assert.Contains("with vi keys Ctrl+D is half a page", help, StringComparison.Ordinal);
        // h and l move left and right only where a page has sides: not in Operations, Find results, the hotlist or sets.
        Assert.Contains("move left and right in the viewer, Help, a job's details, the Interrupted page and file diff", help,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Help and the lists", help, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_palette_opened_with_colon_shows_its_filter_as_a_colon_line()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-colon-label");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("G");
        // C opens the Actions menu: its filter reads "Filter >", and Key capture, which K opens from Help, has no key here.
        fixture.Key("C");
        string capture = fixture.Frame(100, 60).Split('\n').First(row => row.Contains("Key capture: what", StringComparison.Ordinal));
        Assert.StartsWith("Key capture: what", capture.TrimStart('>', ' '), StringComparison.Ordinal);
        fixture.Type("x");
        Assert.StartsWith("Filter > x", Row(fixture.Frame(), 3), StringComparison.Ordinal);
        fixture.Key("Escape");
        // : opens the same menu as vi's command line.
        HostKeys.Send(session, ":");
        fixture.Type("x");
        Assert.StartsWith(":x", Row(fixture.Frame(), 3), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Ctrl+G on a review lists its keys under "Filter >" too.
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("G", KeyMods.Ctrl);
        fixture.Type("x");
        Assert.StartsWith("Filter > x", Row(fixture.Frame(), 3), StringComparison.Ordinal);
    }

    [Fact]
    public void Q_closes_dialogs_and_inspection_pages_but_letters_are_text_in_prompts()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-dialogs");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Type("G");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("j");
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("O");
        Assert.Equal("Sort", fixture.Stack);
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("F12");
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        // Prompts take every letter as text: Location, the filter and the S prompt.
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("hjklgGq:");
        Assert.Contains("Location > hjklgGq:", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Type("/");
        fixture.Type("jk");
        Assert.Contains("Find name > jk", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // The palette's filter is text too, and C opens the same menu (its filter reads "Filter >", as : is not typed).
        fixture.Key("C");
        fixture.Type("jkq");
        Assert.Contains("Filter > jkq", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        // The panel filter is in the palette in vi mode.
        fixture.Type(":");
        fixture.Type("filter");
        Assert.Contains("Filter the panel by a name mask", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Filter >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Without_vi_keys_the_panels_gain_only_the_question_mark()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-off", keys: null);
        Directory.CreateDirectory(Path.Join(fixture.Source, "alpha"));
        foreach (string name in new[] { "b.txt", "c.txt" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        string focused = FocusedRow(fixture.Frame());
        Assert.Contains("alpha/", focused, StringComparison.Ordinal);
        // j, k, l, g, G, q, : and Ctrl+U do nothing here, as before.
        fixture.Type("jklgGq:");
        fixture.Key("U", KeyMods.Ctrl);
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal(focused, FocusedRow(fixture.Frame()));
        // Without vi keys Ctrl+D is the shared Bookmarks command: the hotlist (I-07).
        fixture.Key("D", KeyMods.Ctrl);
        Assert.Equal("Panels > Hotlist", fixture.Stack);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal(focused, FocusedRow(fixture.Frame()));
        // h is still Checksums (nothing to hash on a folder), / the filter, and ? opens Help.
        fixture.Type("h");
        Assert.StartsWith("Mark or focus ordinary files to hash.", session.StatusForTests, StringComparison.Ordinal);
        fixture.Type("/");
        Assert.Contains("Filter >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Type("?");
        Assert.Equal("Panels > Help", fixture.Stack);
        // Help says how to turn vi keys on, in the VI KEYS table.
        var help = session.HelpLinesForTests(80).Select(line => line.Text).ToList();
        Assert.StartsWith("  \"navigation\"", help[help.IndexOf("VI KEYS") + 1], StringComparison.Ordinal);
        Assert.Contains(help, line => line.StartsWith("Vi keys are off", StringComparison.Ordinal));
        fixture.Key("Escape");
    }

    [Fact]
    public void Movement_ids_remap_keys_without_vi_mode_and_never_act_in_a_prompt()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("move-ids", "{ \"move.down\": [\"Ctrl+N\"], \"move.up\": [\"Ctrl+P\"], \"move.bottom\": [\"Ctrl+X Ctrl+E\"] }");
        foreach (string name in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Join(fixture.Source, name), name);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("N", KeyMods.Ctrl);
        Assert.Contains("a.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("N", KeyMods.Ctrl);
        Assert.Contains("b.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("P", KeyMods.Ctrl);
        Assert.Contains("a.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // Two keys in turn: Ctrl+X waits, Ctrl+E then goes to the end.
        fixture.Key("X", KeyMods.Ctrl);
        Assert.Contains("a.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("E", KeyMods.Ctrl);
        Assert.Contains("c.txt", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // vi's keys stay off: j moves nothing.
        fixture.Key("Home");
        fixture.Type("j");
        Assert.Contains("..", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // In a prompt Ctrl+P is the prompt's own key, never a movement.
        fixture.Key("S");
        fixture.Key("P", KeyMods.Ctrl);
        Assert.Equal("PanelFind", fixture.Stack);
        Assert.Contains("..", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Key capture names the movement a key makes.
        fixture.Key("F1");
        fixture.Key("K");
        fixture.Key("N", KeyMods.Ctrl);
        Assert.Contains("move: move.down", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void The_Actions_menu_filters_fuzzily_as_you_type()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("actions-filter", keys: null);
        File.WriteAllText(Path.Join(fixture.Source, "one.txt"), "one");
        fixture.Start();
        Assert.True(fixture.WaitListed("one.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("C");
        string menu = fixture.Frame();
        Assert.Contains("Type to filter", menu, StringComparison.Ordinal);
        Assert.Contains("> F3", FocusedRow(menu), StringComparison.Ordinal);
        // The letters in order, not together: "prop" finds the properties entry first.
        fixture.Type("prop");
        menu = fixture.Frame();
        Assert.Contains("Filter > prop", menu, StringComparison.Ordinal);
        Assert.Contains("Read local entry properties", FocusedRow(menu), StringComparison.Ordinal);
        Assert.Contains(" matching · ", Row(menu, 22), StringComparison.Ordinal);
        // Words count together: "copy path" finds the entry that copies the path.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("copy path");
        Assert.Contains("Copy the path", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // A key's name finds its entry; Up and Down move within the matches.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("f5");
        Assert.Contains("Review copy to TARGET", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // Nothing matching says so; Backspace widens the filter again.
        fixture.Type("qqq");
        Assert.Contains("Nothing here matches", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Equal("Panels > Actions", fixture.Stack);
        foreach (char _ in "qqqf5") fixture.Key("Back");
        Assert.Contains("> F3", FocusedRow(fixture.Frame()), StringComparison.Ordinal);
        // Enter runs the chosen match through the panel's own route.
        fixture.Type("prop");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PROPERTIES / LOCAL ENTRY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        // Esc closes the menu, filtered or not; it opens unfiltered again.
        fixture.Key("C");
        fixture.Type("theme");
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("C");
        Assert.Contains("Type to filter", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void The_disk_usage_palette_offers_its_orders_groups_and_removal_and_the_hotlist_takes_j_and_k()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = Fixture("vi-du-hotlist");
        Directory.CreateDirectory(Path.Join(fixture.Source, "alpha"));
        File.WriteAllBytes(Path.Join(fixture.Source, "alpha", "a.bin"), new byte[8192]);
        File.WriteAllBytes(Path.Join(fixture.Source, "top.bin"), new byte[4096]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("top.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        // I-04's keys are in the disk usage palette, which runs them on the table.
        fixture.Type(":");
        string palette = fixture.Frame(120, 40);
        foreach (string entry in new[] { "Order by name", "Order by size", "Order by file count", "Order by modification time",
                     "Group the files", "Review moving the focused item to the bin", "Read the folder shown again" })
            Assert.Contains(entry, palette, StringComparison.Ordinal);
        fixture.Type("order by name");
        fixture.Key("Enter");
        Assert.Contains("(by name, A to Z)", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
        // The hotlist (I-07) is a list: j and k move in it, and q closes it.
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        // The folder is checked off the terminal loop before it is added.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Home");
        fixture.Type("j");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        session.OnKey(new KeyChord("'", KeyMods.None), "'");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Added", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("> 2", fixture.Frame(120, 24), StringComparison.Ordinal);
        fixture.Type("k");
        Assert.Contains("> 1", fixture.Frame(120, 24), StringComparison.Ordinal);
        fixture.Type("j");
        Assert.Contains("> 2", fixture.Frame(120, 24), StringComparison.Ordinal);
        fixture.Type("q");
        Assert.Equal("Panels", fixture.Stack);
    }
}
