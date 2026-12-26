using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

public sealed class TerminalNarrowReviewTests
{
    [Fact]
    public void Copy_move_rename_and_duplicate_show_complete_review_controls_at_sixty_columns()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("narrow-review");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "cat");
        fixture.Start();
        bool WaitFor(string text) => SpinWait.SpinUntil(() =>
            fixture.Frame(60, 18).Contains(text, StringComparison.Ordinal), TimeSpan.FromSeconds(10));

        Assert.True(WaitFor("a.txt"));
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(WaitFor("F8 Start"), fixture.Frame(60, 18));
        string copy = fixture.Frame(60, 18);
        Assert.Contains("F3 Exact name", copy);
        Assert.Contains("Alt+Left/Right roots", copy);
        Assert.Contains("PgUp/PgDn details", copy);
        Assert.Contains("From ", copy);
        Assert.Contains("To   ", copy);
        AssertNoClippedInstructions(copy);

        fixture.Key("Escape");
        fixture.Key("F6");
        Assert.True(WaitFor("Move 1 item"), fixture.Frame(60, 18));
        Assert.True(WaitFor("F8 Start"), fixture.Frame(60, 18));
        string move = fixture.Frame(60, 18);
        Assert.Contains("Same mount: rename", move);
        Assert.Contains("Other mount: compare bytes; delete unchanged source.", move);
        AssertNoClippedInstructions(move);

        fixture.Key("Escape");
        fixture.Key("F2");
        Assert.True(WaitFor("Rename one item"), fixture.Frame(60, 18));
        string rename = fixture.Frame(60, 18);
        Assert.Contains("Edit path before start", rename);
        Assert.Contains("completed journal", rename);
        AssertNoClippedInstructions(rename);

        fixture.Key("Escape");
        fixture.Key("F5", KeyMods.Shift);
        Assert.True(WaitFor("Duplicate one item"), fixture.Frame(60, 18));
        string duplicate = fixture.Frame(60, 18);
        Assert.Contains("proposed sibling", duplicate);
        AssertNoClippedInstructions(duplicate);

        fixture.Key("Escape");
        Assert.Equal("cat", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Destination));
        Assert.Empty(fixture.Journals());
    }

    private static void AssertNoClippedInstructions(string frame)
    {
        var rows = frame.Split('\n');
        Assert.Equal(18, rows.Length);
        foreach (int row in new[] { 6, 7, 8, 9, 11 })
            Assert.DoesNotContain("...", rows[row]);
    }
}
