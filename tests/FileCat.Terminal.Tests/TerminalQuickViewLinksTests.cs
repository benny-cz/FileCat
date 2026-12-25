using FileCat.Core.Commands;
using FileCat.Core.FileSystem;

namespace FileCat.Terminal.Tests;

/// <summary>
/// L-68: Q shows the focused item in the TARGET panel's place (text, hex or a folder's facts) and follows the focus; Alt+F6
/// reviews symbolic or hard links in the TARGET folder and creates them as one job only when every one can be made.
/// </summary>
public sealed class TerminalQuickViewLinksTests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    /// <summary>Focuses <paramref name="name"/> with the panel's name search (S), as a person would.</summary>
    private static void Focus(TerminalSessionFixture fixture, string name)
    {
        // The search runs off the loop; the focus moves when it is found. A listing that changed meanwhile (the folder
        // reread) asks for the search again.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            fixture.Key("S");
            fixture.Type(name);
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(frame => frame.Contains("Found \"" + name, StringComparison.Ordinal) ||
                frame.Contains("The listing changed", StringComparison.Ordinal)), fixture.Frame());
            if (fixture.Frame().Contains("Found \"" + name, StringComparison.Ordinal)) return;
        }
        Assert.Fail(fixture.Frame());
    }

    /// <summary>Whether <paramref name="text"/> shows in the right half of the screen, where the TARGET panel was.</summary>
    private static bool RightHalf(string frame, string text) =>
        Rows(frame).Any(row => row.IndexOf(text, StringComparison.Ordinal) >= 40);

    [Fact]
    public void Q_shows_the_focused_item_where_the_target_panel_was_and_follows_the_focus()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("quick-view");
        File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), "alpha line\nbeta line\n");
        File.WriteAllBytes(Path.Join(fixture.Source, "blob.bin"), Enumerable.Range(0, 64).Select(i => (byte)i).ToArray());
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub", "inner"));
        File.WriteAllText(Path.Join(fixture.Source, "sub", "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Destination, "kept.txt"), "kept");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("kept.txt", StringComparison.Ordinal)), fixture.Frame());
        Focus(fixture, "notes");
        fixture.Key("Q");
        Assert.True(session.QuickViewForTests);
        // The text file's first lines, where the TARGET listing was.
        Assert.True(fixture.WaitFor(frame => RightHalf(frame, "QUICK VIEW  \"notes.txt\"") && RightHalf(frame, "alpha line") &&
            RightHalf(frame, "beta line") && !frame.Contains("kept.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(RightHalf(fixture.Frame(), "21 B, text"), fixture.Frame());
        // It follows the focus: a binary file's first bytes in hex.
        Focus(fixture, "blob");
        Assert.True(fixture.WaitFor(frame => RightHalf(frame, "binary: the first bytes in hex") &&
            RightHalf(frame, "000000 00 01 02 03 04 05 06 07 ........")), fixture.Frame());
        // A folder's counts and first names, folders first.
        Focus(fixture, "sub");
        Assert.True(fixture.WaitFor(frame => RightHalf(frame, "Folder, 2 items: 1 folder, 1 other item")), fixture.Frame());
        string[] rows = Rows(fixture.Frame());
        int inner = Array.FindIndex(rows, row => row.IndexOf("\"inner\"/", StringComparison.Ordinal) >= 40);
        int file = Array.FindIndex(rows, row => row.IndexOf("\"a.txt\"", StringComparison.Ordinal) >= 40);
        Assert.True(inner > 0 && file == inner + 1, fixture.Frame());
        // Q gives the TARGET listing back; Esc does too.
        fixture.Key("Q");
        Assert.False(session.QuickViewForTests);
        Assert.True(fixture.WaitFor(frame => RightHalf(frame, "kept.txt") && !frame.Contains("QUICK VIEW", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("Q");
        Assert.True(fixture.WaitFor(frame => frame.Contains("QUICK VIEW", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.False(session.QuickViewForTests);
        Assert.Contains("kept.txt", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void Alt_F6_reviews_links_in_the_target_folder_and_creates_them_only_when_every_one_can_be_made()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("links");
        string data = Path.Join(fixture.Source, "data.txt"), other = Path.Join(fixture.Source, "other.txt");
        File.WriteAllText(data, "data");
        File.WriteAllText(other, "other");
        File.WriteAllText(Path.Join(fixture.Destination, "taken.txt"), "taken");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("other.txt", StringComparison.Ordinal)),
            fixture.Frame());
        Focus(fixture, "data");
        fixture.Key("F6", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("CREATE SYMBOLIC LINK", StringComparison.Ordinal) &&
            frame.Contains("1 symbolic link will be created", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("data.txt", session.FieldTextForTests);
        // Its row names the link and, quoted whole, what it points to.
        Assert.Contains(Rows(fixture.Frame(120, 30)), row => row.StartsWith("  \"data.txt\" ", StringComparison.Ordinal) &&
            row.EndsWith(" \"" + data + "\"", StringComparison.Ordinal));
        // A name that exists is a problem on its row, and Enter creates nothing.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("taken.txt");
        Assert.True(fixture.WaitFor(frame => frame.Contains("An item with this name exists.", StringComparison.Ordinal) &&
            frame.Contains("1 link cannot be created as planned", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Null(session.OpenQuestionForTests);
        Assert.Equal("LinkReview", fixture.Stack);
        Assert.Empty(fixture.Journals());
        // Another name: Enter creates the symbolic link as one job.
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("data-link.txt");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 symbolic link will be created", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        if (session.OpenQuestionForTests is not null) fixture.Type("Y");
        string link = Path.Join(fixture.Destination, "data-link.txt");
        Assert.True(fixture.WaitIdle(() => new FileInfo(link).LinkTarget == data), fixture.Frame());
        Assert.Equal("Panels", fixture.Stack);
        // F2 makes a hard link instead: the same file under a second name, no link of its own.
        Focus(fixture, "other");
        fixture.Key("F6", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 symbolic link will be created", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CREATE HARD LINK", StringComparison.Ordinal) &&
            frame.Contains("1 hard link will be created", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        if (session.OpenQuestionForTests is not null) fixture.Type("Y");
        string hard = Path.Join(fixture.Destination, "other.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(hard)), fixture.Frame());
        var made = UnixFiles.Stat(hard);
        Assert.True(made is { IsLink: false } && made.Value.Inode == UnixFiles.Stat(other)!.Value.Inode, fixture.Frame());
        Assert.Equal(2, fixture.Journals().Length);
    }

    [Fact]
    public void A_link_review_refuses_a_folder_inside_itself_and_names_the_reason()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("links-loop");
        Directory.CreateDirectory(Path.Join(fixture.Source, "tree"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("tree/", StringComparison.Ordinal)),
            fixture.Frame());
        // Both panels in the source folder: a link to the folder named like it would take its place.
        fixture.Key("Tab");
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(Path.Join(fixture.Source, "tree"));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => session.PanelLocationForTests(1)?.Path == Path.Join(fixture.Source, "tree")), fixture.Frame());
        fixture.Key("Tab");
        Focus(fixture, "tree");
        fixture.Key("F6", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("The link would be inside the folder it points to", StringComparison.Ordinal)),
            fixture.Frame(120, 30));
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal("No link was created.", session.StatusForTests);
    }
}
