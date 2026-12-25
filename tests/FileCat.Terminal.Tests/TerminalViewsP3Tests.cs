using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Remote.Tests;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings in what lists and the viewer show: the viewer's status joins its header, with less's minimal view on -M
/// (L-33); the panels, disk usage and Find results say where a long list is (I-13); Operations reads bytes and estimates
/// as a person does, and the server delete review counts what its folders hold (I-16).
/// </summary>
public sealed class TerminalViewsP3Tests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    [Fact]
    public void The_viewer_spends_a_row_less_on_chrome_names_the_encoding_and_has_a_minimal_view()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("viewer-chrome");
        File.WriteAllText(Path.Join(fixture.Source, "lines.txt"),
            string.Join('\n', Enumerable.Range(1, 60).Select(i => $"résumé line {i:D2}")) + "\n");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("lines.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("résumé line 01", StringComparison.Ordinal)), fixture.Frame());
        string[] rows = Rows(fixture.Frame(80, 24));
        // The encoding by its name, and no row of its own for "Read-only held file": 18 rows of content where 17 were.
        Assert.Contains("UTF-8", rows[2], StringComparison.Ordinal);
        Assert.DoesNotContain("valid UTF-8 sequences", string.Join('\n', rows), StringComparison.Ordinal);
        Assert.DoesNotContain("Read-only held file", string.Join('\n', rows), StringComparison.Ordinal);
        Assert.Contains("résumé line 01", rows[4], StringComparison.Ordinal);
        Assert.Contains("résumé line 18", rows[21], StringComparison.Ordinal);
        // A key's message takes the header's rule row while it is news.
        fixture.Type("-");
        Assert.Contains("-M minimal view", Rows(fixture.Frame(80, 24))[3], StringComparison.Ordinal);
        Assert.Contains("-M minimal view", Rows(fixture.Frame(60, 18))[3], StringComparison.Ordinal);
        fixture.Key("M", KeyMods.Shift);
        // -M: content on every row but the last, which says where it is.
        rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("résumé line 01", rows[0], StringComparison.Ordinal);
        Assert.Contains("résumé line 23", rows[22], StringComparison.Ordinal);
        Assert.DoesNotContain("READ-ONLY VIEW", string.Join('\n', rows), StringComparison.Ordinal);
        Assert.Contains("Minimal view", rows[23], StringComparison.Ordinal);
        fixture.Key("Down");
        rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("lines.txt", rows[23], StringComparison.Ordinal);
        Assert.Contains("-M full view", rows[23], StringComparison.Ordinal);
        // Paging steps by the rows shown.
        fixture.Key("Home");
        Assert.Contains("résumé line 01", Rows(fixture.Frame(80, 24))[0], StringComparison.Ordinal);
        fixture.Key("PageDown");
        Assert.Contains("résumé line 24", Rows(fixture.Frame(80, 24))[0], StringComparison.Ordinal);
        fixture.Type("-");
        fixture.Key("M", KeyMods.Shift);
        Assert.Contains("READ-ONLY VIEW", fixture.Frame(80, 24), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Fact]
    public void Long_lists_say_where_the_focus_is_on_the_panels_in_disk_usage_and_in_find_results()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("list-positions");
        for (int i = 0; i < 40; i++) File.WriteAllText(Path.Join(fixture.Source, $"item-{i:D2}.txt"), new string('x', i + 1));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("item-00.txt", StringComparison.Ordinal)),
            fixture.Frame());
        // The panels: the focused item's place in the count, once the list is longer than the panel.
        fixture.Key("Home");
        fixture.Key("Down");
        Assert.Contains("1/40 items", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("End");
        Assert.Contains("40/40 items", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("40/40 items", fixture.Frame(60, 18), StringComparison.Ordinal);
        // Disk usage: at the end of the table's header row.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal)), fixture.Frame());
        Assert.EndsWith("1/40", Rows(fixture.Frame(80, 24))[3].TrimEnd(), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.EndsWith("2/40", Rows(fixture.Frame(80, 24))[3].TrimEnd(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // Find results: at the end of the counts' row.
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("item-*");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done  ", StringComparison.Ordinal)), fixture.Frame());
        Assert.EndsWith("1/40", Rows(fixture.Frame(80, 24))[1].TrimEnd(), StringComparison.Ordinal);
        fixture.Key("Down");
        Assert.EndsWith("2/40", Rows(fixture.Frame(80, 24))[1].TrimEnd(), StringComparison.Ordinal);
        fixture.Key("Escape");
    }

    [Theory]
    [InlineData(0.4, "1 s")]
    [InlineData(45, "45 s")]
    [InlineData(61, "2 min")]
    [InlineData(12 * 60, "12 min")]
    [InlineData(180 * 60, "3 h 00 min")]
    [InlineData(3 * 3600 + 7 * 60 + 1, "3 h 08 min")]
    [InlineData(50 * 3600, "2 d 02 h")]
    public void Estimates_read_in_hours_and_minutes(double seconds, string expected) =>
        Assert.Equal("ETA " + expected, DisplayMsg.TimeToEnd(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Operations_reads_the_bytes_a_job_moved_as_a_size()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("operations-bytes");
        File.WriteAllBytes(Path.Join(fixture.Source, "two.bin"), new byte[2 << 20]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("two.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "two.bin"))), fixture.Frame());
        fixture.Key("F12");
        string operations = fixture.Frame();
        Assert.Contains("Bytes 2.0 MiB", operations, StringComparison.Ordinal);
        Assert.DoesNotContain("Bytes 2,097,152", operations, StringComparison.Ordinal);
        // The job's details keep the exact count, with its size beside it.
        fixture.Key("D");
        Assert.Contains("Bytes 2,097,152 / 2,097,152 (2.0 MiB / 2.0 MiB)", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
    }

    [Fact]
    public void The_server_delete_review_counts_what_each_folder_holds()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "a");
        foreach (string name in new[] { "one", "two", "three" }) server.File($"/home/user/box/{name}.txt", name);
        server.File("/home/user/box/inner/four.txt", "four");
        server.File("/home/user/box/inner/five.txt", "five");
        server.Link("/home/user/box/out", "/home/user");
        using var fixture = new TerminalSessionFixture("remote-delete-counts");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
        session.OnPaste("secret");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("box/", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("Home");
        for (int i = 0; i < 4 && !fixture.Frame().Contains("\"box\"", StringComparison.Ordinal); i++) fixture.Key("Down");
        fixture.Key("F8");
        // Three files, a folder with two more, and a link (counted, never followed): seven items.
        Assert.True(fixture.WaitFor(frame => frame.Contains("\"box\"/  (7 items inside)", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("7 items inside them", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(server.Exists("/home/user/box/inner/five.txt"));
    }
}
