namespace FileCat.Terminal.Tests;

/// <summary>
/// I-04: ncdu and desktop parity in disk usage. N/S/F/T order the table, P groups files by extension, type or age, wide
/// terminals add file counts, times and a wider bar, the focused row's whole name shows below, D reviews a removal and
/// returns, and R reads the folder shown again.
/// </summary>
public sealed class TerminalDiskUsageParityTests
{
    // The table's rows only: the last three rows are the focused row's details, the status and the keys.
    private static string[] Names(string frame, params string[] names) =>
        frame.Split('\n')[4..^3].Select(line => names.FirstOrDefault(name => line.Contains(name, StringComparison.Ordinal)))
            .OfType<string>().ToArray();

    private static TerminalSessionFixture Analyzed(string name)
    {
        var fixture = new TerminalSessionFixture(name);
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), new byte[50_000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "b.txt"), new byte[90_000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "c.bin"), new byte[10_000]);
        Directory.CreateDirectory(Path.Join(fixture.Source, "many"));
        for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Join(fixture.Source, "many", $"m{i}.log"), new byte[100]);
        File.SetLastWriteTimeUtc(Path.Join(fixture.Source, "a.bin"), DateTime.UtcNow.AddDays(-400));
        File.SetLastWriteTimeUtc(Path.Join(fixture.Source, "b.txt"), DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(Path.Join(fixture.Source, "c.bin"), DateTime.UtcNow.AddDays(-20));
        fixture.Start();
        Assert.True(fixture.WaitListed("c.bin"), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());
        return fixture;
    }

    [Fact]
    public void N_S_F_and_T_order_the_table_and_the_same_key_reverses()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-sort");
        string[] all = ["a.bin", "b.txt", "c.bin", "many/"];
        // Largest first by default: on disk the folder of three small files outweighs c.bin.
        Assert.Equal(["b.txt", "a.bin"], Names(fixture.Frame(120, 30), all)[..2]);
        fixture.Key("N");
        Assert.Equal(["a.bin", "b.txt", "c.bin", "many/"], Names(fixture.Frame(120, 30), all));
        Assert.Contains("(by name, A to Z)", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("N");
        Assert.Equal(["many/", "c.bin", "b.txt", "a.bin"], Names(fixture.Frame(120, 30), all));
        fixture.Key("F");
        Assert.Equal("many/", Names(fixture.Frame(120, 30), all)[0]);
        fixture.Key("T");
        string[] byTime = Names(fixture.Frame(120, 30), ["a.bin", "b.txt", "c.bin"]);
        Assert.Equal(["b.txt", "c.bin", "a.bin"], byTime);
        fixture.Key("S");
        Assert.Equal("b.txt", Names(fixture.Frame(120, 30), all)[0]);
    }

    [Fact]
    public void Wide_terminals_add_counts_times_a_wider_bar_and_the_whole_name_below()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-wide");
        string wide = fixture.Frame(160, 30);
        Assert.Contains("Items", wide, StringComparison.Ordinal);
        Assert.Contains("Modified", wide, StringComparison.Ordinal);
        string manyRow = wide.Split('\n').First(line => line.Contains("many/", StringComparison.Ordinal));
        Assert.Contains(" 3 ", manyRow, StringComparison.Ordinal);
        // The name column starts further right where the bar has more cells.
        int at80 = fixture.Frame(80, 24).Split('\n').First(line => line.Contains("b.txt", StringComparison.Ordinal)).IndexOf("b.txt", StringComparison.Ordinal);
        int at160 = manyRow.IndexOf("many/", StringComparison.Ordinal);
        Assert.True(at160 > at80 + 20, $"name at {at160} wide, {at80} at 80 columns");
        // The detail line leads with the focused row's whole name.
        Assert.Contains("b.txt  ·  File size", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void P_groups_files_by_extension_type_and_age_and_back()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-group");
        // Grouping is built off the loop (review round 2, #12): the table shows it when it lands.
        fixture.Key("P");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 30).Contains(".log", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 30));
        string byExtension = fixture.Frame(120, 30);
        Assert.Contains("Extension", byExtension, StringComparison.Ordinal);
        Assert.Equal([".txt", ".bin", ".log"], Names(byExtension, ".txt", ".bin", ".log"));
        Assert.Contains(".txt  ·  1 file", fixture.Frame(120, 30), StringComparison.Ordinal);
        fixture.Key("P");
        Assert.Contains("Files grouped by type", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        fixture.Key("P");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 30).Contains("1 to 3 years", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 30));
        string byAge = fixture.Frame(120, 30);
        Assert.Contains("today", byAge, StringComparison.Ordinal);
        Assert.Contains("this month", byAge, StringComparison.Ordinal);
        Assert.Contains("1 to 3 years", byAge, StringComparison.Ordinal);
        fixture.Key("P");
        Assert.Contains("many/", fixture.Frame(120, 30), StringComparison.Ordinal);
    }

    [Fact]
    public void A_grouping_that_throws_is_built_again_and_grouping_never_stays_on_screen()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-group-throws");
        int calls = 0;
        // The first grouping throws what the worker does not catch: it still says it ended (review round 3, nit 16).
        fixture.Session!.HoldUsageGroupingForTests = () =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new NotSupportedException("The first grouping fails.");
        };
        fixture.Key("P");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 30).Contains(".log", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 30));
    }

    [Fact]
    public void P_groups_off_the_loop_and_the_table_draws_while_it_does()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-group-held");
        using var gate = new ManualResetEventSlim();
        fixture.Session!.HoldUsageGroupingForTests = () => gate.Wait(TimeSpan.FromSeconds(6));
        try
        {
            // Grouping walks every file of the scope: held, it holds no frame (review round 2, #12).
            fixture.Key("P");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string grouping = fixture.Frame(120, 30);
            watch.Stop();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"the frame took {watch.Elapsed}");
            Assert.Contains("Grouping the files…", grouping, StringComparison.Ordinal);
        }
        finally { gate.Set(); }
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(120, 30).Contains(".log", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(120, 30));
    }

    [Fact]
    public void D_reviews_moving_the_focused_item_to_the_bin_and_returns_to_the_table()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-delete");
        // b.txt is the largest and first.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to", StringComparison.Ordinal) &&
            frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
        // Canceled: nothing was removed, and the table is as it was read.
        Assert.Equal("Nothing was deleted.", fixture.Session!.StatusForTests);
        Assert.True(File.Exists(Path.Join(fixture.Source, "b.txt")));
    }

    [Fact]
    public void D_reviews_the_focused_row_alone_while_the_panel_has_marks_and_moves_only_it()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = new TerminalSessionFixture("du-delete-marks");
        File.WriteAllBytes(Path.Join(fixture.Source, "a-small.bin"), new byte[1_000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "b-small.bin"), new byte[1_000]);
        File.WriteAllBytes(Path.Join(fixture.Source, "z-big.bin"), new byte[200_000]);
        fixture.Start();
        Assert.True(fixture.WaitListed("z-big.bin"), fixture.Frame());
        // The two small files are marked in the panel, whose folder is the one analyzed.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Session!.OnKey(new FileCat.Core.Commands.KeyChord("Space", FileCat.Core.Commands.KeyMods.None), " ");
        fixture.Session.OnKey(new FileCat.Core.Commands.KeyChord("Space", FileCat.Core.Commands.KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 2 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Contains("Share", StringComparison.Ordinal)), fixture.Frame());
        // z-big.bin is the largest and first: D reviews it alone (I-04), not the panel's marks.
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        string review = fixture.Frame();
        Assert.Contains("1 item", review, StringComparison.Ordinal);
        Assert.Contains("z-big.bin", review, StringComparison.Ordinal);
        Assert.DoesNotContain("a-small.bin", review, StringComparison.Ordinal);
        Assert.DoesNotContain("b-small.bin", review, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Source, "z-big.bin"))), fixture.Frame());
        Assert.True(File.Exists(Path.Join(fixture.Source, "a-small.bin")) && File.Exists(Path.Join(fixture.Source, "b-small.bin")));
    }

    [Fact]
    public void A_removal_that_never_opened_leaves_a_later_review_returning_to_the_panels()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-delete-replaced");
        // D waits for the panel's listing to settle; a key meanwhile replaces it, so no review opens.
        fixture.Key("D");
        Assert.Equal("Panels", fixture.Stack);
        fixture.Key("Down");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains("c.bin", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal("Panels", fixture.Stack);
        // A later F8 review on the panels closes back to them, not into the analysis.
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal("Nothing was deleted.", fixture.Session!.StatusForTests);
    }

    [Fact]
    public void R_in_a_folder_below_reads_that_folder_and_keeps_the_whole_analysis()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The private terminal fixture requires Linux.");
        using var fixture = Analyzed("du-reread");
        // By name, the folder is last.
        fixture.Key("N");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("m0.log", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("R");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 24) is var frame && frame.Contains("Done:", StringComparison.Ordinal) &&
            frame.Split('\n')[0].Contains("/many", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(200, 24));
        Assert.Contains("[ ] 2 analyses", fixture.Frame(200, 24), StringComparison.Ordinal);
    }
}
