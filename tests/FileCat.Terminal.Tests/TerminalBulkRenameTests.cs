using FileCat.Core.Commands;
using FileCat.Core.Operations;

namespace FileCat.Terminal.Tests;

/// <summary>Bulk rename: rules, the full preview, collision refusal, a counter chain, and Undo.</summary>
public sealed class TerminalBulkRenameTests
{
    [Fact]
    public void M_previews_counter_names_renames_the_marked_items_and_undo_restores_them()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("bulk-rename");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "A");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "B");
        File.WriteAllText(Path.Join(fixture.Source, "c.log"), "C");
        Directory.CreateDirectory(Path.Join(fixture.Source, "keep"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("c.log", StringComparison.Ordinal)));
        // Rows: .., keep/, a.txt, b.txt, c.log. Space marks and moves on, so three presses mark the three files.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Down");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 3 marked", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("doc_[C]");
        for (int i = 0; i < 8; i++) fixture.Key("Tab");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("doc_01.txt", StringComparison.Ordinal) &&
            frame.Contains("doc_02.txt", StringComparison.Ordinal) && frame.Contains("doc_03.log", StringComparison.Ordinal) &&
            frame.Contains("3 items will be renamed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, "doc_03.log"))), fixture.Frame());
        Assert.Equal("A", File.ReadAllText(Path.Join(fixture.Source, "doc_01.txt")));
        Assert.Equal("B", File.ReadAllText(Path.Join(fixture.Source, "doc_02.txt")));
        Assert.Equal("C", File.ReadAllText(Path.Join(fixture.Source, "doc_03.log")));
        Assert.False(File.Exists(Path.Join(fixture.Source, "a.txt")));
        Assert.True(Directory.Exists(Path.Join(fixture.Source, "keep")));
        Assert.Empty(Directory.GetFiles(fixture.Source, BulkRenameRunner.TempPrefix + "*"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("doc_01.txt", StringComparison.Ordinal) &&
            frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("Z", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("UNDO", StringComparison.Ordinal) &&
            frame.Contains("rename back", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, "c.log"))), fixture.Frame());
        Assert.Equal("A", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));
        Assert.Equal("C", File.ReadAllText(Path.Join(fixture.Source, "c.log")));
        Assert.False(File.Exists(Path.Join(fixture.Source, "doc_01.txt")));
    }

    /// <summary>
    /// Page Down moves the preview by the rows it shows: at 60x18 it shows three, and a step of six passed rows four to
    /// six without drawing them (the twelfth review).
    /// </summary>
    [Fact]
    public void Page_Down_in_a_narrow_preview_shows_the_next_rows()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("rename-pages");
        for (int i = 1; i <= 9; i++) File.WriteAllText(Path.Join(fixture.Source, $"p{i}.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("p9.txt", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("M");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("These rules change no name.", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
        string first = fixture.Frame(60, 18);
        Assert.Contains("p1.txt", first, StringComparison.Ordinal);
        Assert.Contains("p3.txt", first, StringComparison.Ordinal);
        Assert.DoesNotContain("p4.txt", first, StringComparison.Ordinal);
        // The preview's key row says which rows it shows.
        Assert.Contains("PgUp/PgDn Preview 1-3/9", first, StringComparison.Ordinal);
        fixture.Key("PageDown");
        string second = fixture.Frame(60, 18);
        Assert.Contains("PgUp/PgDn Preview 4-6/9", second, StringComparison.Ordinal);
        Assert.Contains("p4.txt", second, StringComparison.Ordinal);
        Assert.Contains("p6.txt", second, StringComparison.Ordinal);
        Assert.DoesNotContain("p3.txt", second, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Colliding_names_rename_nothing_and_a_counter_chain_renames_through_temporary_names()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("bulk-rename-chain");
        File.WriteAllText(Path.Join(fixture.Source, "1.txt"), "one");
        File.WriteAllText(Path.Join(fixture.Source, "2.txt"), "two");
        File.WriteAllText(Path.Join(fixture.Source, "zz.txt"), "taken");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("zz.txt", StringComparison.Ordinal)));
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 2 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("M");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("same");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Another item gets the same name", StringComparison.Ordinal) &&
            frame.Contains("2 names need attention", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Resolve the marked names first", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("one", File.ReadAllText(Path.Join(fixture.Source, "1.txt")));

        // 1.txt -> 2.txt and 2.txt -> 3.txt: 2.txt is taken only by an item that leaves, so the plan is valid.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("[C]");
        for (int i = 0; i < 7; i++) fixture.Key("Tab");
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("2 items will be renamed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Source, "3.txt"))), fixture.Frame());
        Assert.Equal("one", File.ReadAllText(Path.Join(fixture.Source, "2.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Join(fixture.Source, "3.txt")));
        Assert.False(File.Exists(Path.Join(fixture.Source, "1.txt")));
        Assert.Equal("taken", File.ReadAllText(Path.Join(fixture.Source, "zz.txt")));
        Assert.Empty(Directory.GetFiles(fixture.Source, BulkRenameRunner.TempPrefix + "*"));
    }
}
