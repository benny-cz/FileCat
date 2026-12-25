using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Symbolic links as items (the second terminal UX review's H3): Trash, permanent deletion and rename act on the link
/// itself, never on what it points to, and a link no longer refuses a whole selection.
/// </summary>
public sealed class TerminalLinkTests
{
    [Fact]
    public void F8_moves_a_link_and_a_file_to_the_trash_and_the_target_stays()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("link-trash");
        string target = Path.Join(fixture.Destination, "target.txt");
        File.WriteAllText(target, "keep me");
        string link = Path.Join(fixture.Source, "link-to-target");
        File.CreateSymbolicLink(link, target);
        File.WriteAllText(Path.Join(fixture.Source, "plain.txt"), "plain");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("plain.txt", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("All 2 go to the Trash", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => !File.Exists(Path.Join(fixture.Source, "plain.txt")) && !Exists(link) &&
            !fixture.Session!.HasActiveWork), fixture.Frame());
        Assert.Equal("keep me", File.ReadAllText(target));
        string trashed = Path.Join(fixture.Trash.Files, "link-to-target");
        Assert.Equal(target, new FileInfo(trashed).LinkTarget);
        Assert.True(File.Exists(Path.Join(fixture.Trash.Files, "plain.txt")));
    }

    [Fact]
    public void Shift_F8_deletes_a_broken_link_only_after_the_typed_confirmation()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("link-delete");
        string broken = Path.Join(fixture.Source, "broken-link");
        File.CreateSymbolicLink(broken, Path.Join(fixture.Destination, "missing.txt"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("broken-link", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal) &&
            frame.Contains("Waiting for the typed confirmation.", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(Exists(broken));
        fixture.Session!.OnPaste("delete");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => !Exists(broken) && !fixture.Session.HasActiveWork), fixture.Frame());
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void F2_renames_a_link_to_a_folder_as_a_link()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("link-rename");
        string folder = Path.Join(fixture.Destination, "real");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "inside.txt"), "inside");
        string link = Path.Join(fixture.Source, "door");
        Directory.CreateSymbolicLink(link, folder);
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("door", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Rename one item", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(Path.Join(fixture.Source, "portal"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        string renamed = Path.Join(fixture.Source, "portal");
        Assert.True(fixture.WaitFor(_ => Exists(renamed) && !Exists(link) && !fixture.Session.HasActiveWork), fixture.Frame());
        Assert.Equal(folder, new DirectoryInfo(renamed).LinkTarget);
        Assert.Equal("inside", File.ReadAllText(Path.Join(folder, "inside.txt")));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void F5_copies_the_files_of_a_selection_and_keeps_its_link_at_the_source()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("link-copy");
        File.WriteAllText(Path.Join(fixture.Source, "plain.txt"), "plain");
        File.CreateSymbolicLink(Path.Join(fixture.Source, "link"), Path.Join(fixture.Source, "plain.txt"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("plain.txt", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains("1 link stays at its source", StringComparison.Ordinal)), fixture.Frame(120, 30));
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(_ => File.Exists(Path.Join(fixture.Destination, "plain.txt")) && !fixture.Session!.HasActiveWork),
            fixture.Frame());
        Assert.Equal("plain", File.ReadAllText(Path.Join(fixture.Destination, "plain.txt")));
        Assert.False(Exists(Path.Join(fixture.Destination, "link")));
        Assert.True(Exists(Path.Join(fixture.Source, "link")));
    }

    /// <summary>Whether the name exists, as a link or otherwise, without following it.</summary>
    private static bool Exists(string path) => FileCat.Core.FileSystem.UnixFiles.Stat(path) is not null;
}
