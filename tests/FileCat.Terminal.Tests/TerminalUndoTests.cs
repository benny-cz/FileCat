using FileCat.Core.Commands;

namespace FileCat.Terminal.Tests;

/// <summary>Guarded Undo of terminal jobs through the reserved inverse plan, the job engine and real files.</summary>
public sealed class TerminalUndoTests
{
    /// <summary>The left panel's columns of an 80-column frame.</summary>
    private static string Left(string frame) =>
        string.Join('\n', frame.Split('\n').Select(line => line.Length > 39 ? line[..39] : line));

    [Fact]
    public void Ctrl_Z_reviews_and_restores_a_trashed_file_and_its_trash_record_goes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("undo-trash");
        string item = Path.Join(fixture.Source, "a.bin");
        File.WriteAllBytes(item, "A\0a"u8.ToArray());
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(item)));
        Assert.Single(Directory.GetFiles(fixture.Trash.Files));

        fixture.Key("Z", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("=^.^=  UNDO", StringComparison.Ordinal) &&
            frame.Contains("restore from the Trash", StringComparison.Ordinal) &&
            frame.Contains("Most recent undoable operation.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Undo canceled; nothing changed.", StringComparison.Ordinal)));
        Assert.False(File.Exists(item));

        fixture.Key("Z", KeyMods.Ctrl);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Undo", StringComparison.Ordinal)));
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => File.Exists(item)));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(item));
        Assert.Empty(Directory.GetFiles(fixture.Trash.Files));
        Assert.Empty(Directory.GetFiles(fixture.Trash.Info!));
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)));
    }

    [Fact]
    public void U_in_Operations_moves_a_moved_folder_back_and_a_copy_offers_no_undo()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("undo-move");
        string folder = Path.Join(fixture.Source, "docs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, "x.txt"), "x");
        File.WriteAllText(Path.Join(fixture.Source, "z.bin"), "z");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal)));
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
        fixture.Key("F8");
        string moved = Path.Join(fixture.Destination, "docs");
        Assert.True(fixture.WaitIdle(() => Directory.Exists(moved)));
        Assert.False(Directory.Exists(folder));
        Assert.True(fixture.WaitFor(frame => !Left(frame).Contains("docs/", StringComparison.Ordinal) &&
            Left(frame).Contains("z.bin", StringComparison.Ordinal)));

        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)));
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "z.bin"))));

        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy", StringComparison.Ordinal)));
        fixture.Key("Home");
        fixture.Key("U");
        Assert.True(fixture.WaitFor(frame => frame.Contains("=^.^=  UNDO", StringComparison.Ordinal) &&
            frame.Contains("move back", StringComparison.Ordinal) &&
            frame.Contains("Newer finished operations are not covered.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => Directory.Exists(folder)));
        Assert.False(Directory.Exists(moved));
        Assert.Equal("x", File.ReadAllText(Path.Join(folder, "x.txt")));
        // The Undo job's own completion status can arrive after U and replace the refusal; U on a copy changes nothing,
        // so it is pressed again until the refusal is what the status line says. The refusal shows on Operations, where U
        // was pressed: a message belongs to the page whose key set it (L-29), and Escape returns to the panels without it.
        bool refused = false;
        for (int attempt = 0; attempt < 5 && !refused; attempt++)
        {
            fixture.Key("F12");
            fixture.Key("Home");
            fixture.Key("Down");
            fixture.Key("U");
            refused = fixture.WaitFor(frame => frame.Contains("have no Undo.", StringComparison.Ordinal) ||
                frame.Contains("no longer available", StringComparison.Ordinal));
            fixture.Key("Escape");
        }
        Assert.True(refused, fixture.Frame());
        Assert.True(File.Exists(Path.Join(fixture.Destination, "z.bin")));
    }
}
