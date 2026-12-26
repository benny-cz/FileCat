using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Reviewed same-mount folder moves and renames through the real session, job engine and journal.</summary>
public sealed class TerminalFolderMoveTests
{
    [Fact]
    public void F6_moves_a_reviewed_folder_into_the_target_panel_by_identity()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("folder-move");
        string folder = Path.Join(fixture.Source, "docs");
        Directory.CreateDirectory(Path.Join(folder, "nested"));
        File.WriteAllText(Path.Join(folder, "nested", "x.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 1 item", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains("Same mount: rename", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(Directory.Exists(folder));
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => Directory.Exists(Path.Join(fixture.Destination, "docs"))));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("x", File.ReadAllText(Path.Join(fixture.Destination, "docs", "nested", "x.txt")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"kind\":\"Move\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void F2_renames_a_folder_and_an_existing_folder_name_is_refused_before_any_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("folder-rename");
        string folder = Path.Join(fixture.Source, "build");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "a.o"), "a");
        string taken = Path.Join(fixture.Source, "build.renamed");
        Directory.CreateDirectory(taken);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("build.renamed/", StringComparison.Ordinal) &&
            frame.Contains("build/", StringComparison.Ordinal) && frame.Contains("2 items", StringComparison.Ordinal)));
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F2");
        // The folder's whole name is selected; typing an existing folder's name is refused before any job.
        fixture.Type("build.renamed");
        Assert.True(fixture.WaitFor(frame => frame.Contains("does not merge or replace", StringComparison.Ordinal)));
        fixture.Key("F8");
        fixture.Frame();
        Assert.Empty(fixture.Journals());
        Assert.True(Directory.Exists(folder));
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(Path.Join(fixture.Source, "release"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            !frame.Contains("does not merge", StringComparison.Ordinal) &&
            frame.Contains("Rename one item", StringComparison.Ordinal) && frame.Contains("/src/release", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => Directory.Exists(Path.Join(fixture.Source, "release"))));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("a", File.ReadAllText(Path.Join(fixture.Source, "release", "a.o")));
        Assert.True(Directory.Exists(taken));
    }
}
