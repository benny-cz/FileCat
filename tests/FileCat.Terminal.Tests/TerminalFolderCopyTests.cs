namespace FileCat.Terminal.Tests;

public sealed class TerminalFolderCopyTests
{
    [Fact]
    public void F5_existing_folder_review_describes_the_merge_and_preserves_unrelated_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal folder fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("folder-copy-merge");
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "docs")).FullName;
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "docs")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(target, "keep.bin"), [0x11]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Merge into the reviewed folder", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(target, "incoming.bin"))));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(Path.Join(target, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target, "keep.bin")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void F5_nested_merge_shows_both_reviewed_folders_and_copies_into_the_exact_tree()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal folder fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("folder-copy-nested-merge");
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "docs", "nested")).FullName;
        string target = Directory.CreateDirectory(Path.Join(fixture.Destination, "docs", "nested")).FullName;
        File.WriteAllBytes(Path.Join(source, "incoming.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(target, "keep.bin"), [0x11]);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Use 2 reviewed existing folders.", StringComparison.Ordinal) &&
            frame.Contains("Merge into the reviewed folder", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(target, "incoming.bin"))));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(Path.Join(source, "incoming.bin")));
        Assert.Equal([0x41, 0x00, 0x61], File.ReadAllBytes(Path.Join(target, "incoming.bin")));
        Assert.Equal([0x11], File.ReadAllBytes(Path.Join(target, "keep.bin")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }
}
