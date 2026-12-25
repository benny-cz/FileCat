using System.Formats.Tar;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings on the archive pages: Archive Delete and Add list their roots on every row they have, with their position and
/// PgUp/PgDn (L-47), and draw their keys and the word field's cursor from the stage on screen (L-50).
/// </summary>
public sealed class TerminalArchivePagesP3Tests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    private static JobManager TarJobs(TerminalSessionFixture fixture, IFileSystemOperations files, ProviderRegistry providers) =>
        new(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar,
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-verify-v2"))]), new NoStorageTransforms(),
            mutationCoordinator: fixture.Paths.MutationOwner);

    private static void WriteTar(string path, int members)
    {
        using var output = File.Create(path);
        using var tar = new TarWriter(output, TarEntryFormat.Ustar);
        for (int i = 0; i < members; i++)
        {
            using var content = new MemoryStream("member"u8.ToArray());
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, $"member-{i:D2}.txt")
            { DataStream = content, ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1700000000) });
        }
    }

    /// <summary>Opens the TAR in TARGET (right panel) and comes back to the left panel.</summary>
    private static void OpenTarget(TerminalSessionFixture fixture, string expected)
    {
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(expected, StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void The_add_review_lists_every_root_its_rows_hold_with_their_position_and_pages()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-add-roots");
        for (int i = 0; i < 12; i++) File.WriteAllText(Path.Join(fixture.Source, $"root-{i:D2}.txt"), "x");
        WriteTar(Path.Join(fixture.Destination, "notes.tar"), 1);
        var session = fixture.Start((files, providers) => TarJobs(fixture, files, providers));
        Assert.True(fixture.WaitFor(frame => frame.Contains("root-00.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        OpenTarget(fixture, "member-00.txt");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ADD TO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        // At 80 x 24 nine roots show (six before), their position above them; PgDn shows the rest.
        string[] rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("Roots 1-9 of 12", rows[8], StringComparison.Ordinal);
        Assert.Contains("root-08.txt", rows[17], StringComparison.Ordinal);
        fixture.Key("PageDown");
        rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("Roots 4-12 of 12", rows[8], StringComparison.Ordinal);
        Assert.Contains("root-11.txt", rows[17], StringComparison.Ordinal);
        fixture.Key("PageUp");
        Assert.Contains("Roots 1-9 of 12", Rows(fixture.Frame(80, 24))[8], StringComparison.Ordinal);
        // At 60 x 18 three show (one before), and PgDn steps by three.
        rows = Rows(fixture.Frame(60, 18));
        Assert.Contains("Roots 1-3 of 12", rows[8], StringComparison.Ordinal);
        fixture.Key("PageDown");
        rows = Rows(fixture.Frame(60, 18));
        Assert.Contains("Roots 4-6 of 12", rows[8], StringComparison.Ordinal);
        Assert.Contains("root-03.txt", rows[9], StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void The_remove_review_lists_every_member_its_rows_hold_with_their_position_and_pages()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-delete-roots");
        WriteTar(Path.Join(fixture.Source, "many.tar"), 12);
        var session = fixture.Start((files, providers) => TarJobs(fixture, files, providers));
        Assert.True(fixture.WaitFor(frame => frame.Contains("many.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("member-11.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOVE ARCHIVE MEMBERS", StringComparison.Ordinal) &&
            frame.Contains("Type delete, then Enter", StringComparison.Ordinal)), fixture.Frame());
        string[] rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("Roots 1-10 of 12", rows[8], StringComparison.Ordinal);
        fixture.Key("PageDown");
        rows = Rows(fixture.Frame(80, 24));
        Assert.Contains("Roots 3-12 of 12", rows[8], StringComparison.Ordinal);
        Assert.Contains("member-11.txt", rows[18], StringComparison.Ordinal);
        rows = Rows(fixture.Frame(60, 18));
        Assert.Contains(" of 12", rows[8], StringComparison.Ordinal);
        Assert.True(rows.Count(row => row.Contains("member-", StringComparison.Ordinal)) >= 4, string.Join('\n', rows));
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void The_archive_pages_offer_only_their_stages_keys_and_no_cursor_where_typing_is_ignored()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal archive fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("archive-stage-keys");
        WriteTar(Path.Join(fixture.Source, "notes.tar"), 2);
        var session = fixture.Start((files, providers) => TarJobs(fixture, files, providers));
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("member-01.txt", StringComparison.Ordinal)),
            fixture.Frame());

        // A new folder: Enter is offered only where it submits; a submitted or refused one shows its name with no cursor.
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create reviewed folder", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("made");
        foreach (string stage in new[] { "Submitting", "Failed" })
        {
            session.SetArchiveStageForTests(stage);
            var frame = session.Render(80, 24);
            string text = frame.AsMonospaceText();
            Assert.DoesNotContain("Enter Create", text, StringComparison.Ordinal);
            Assert.Contains("Esc", Rows(text)[^1], StringComparison.Ordinal);
            Assert.Null(frame.Cursor);
            Assert.Contains("made", text, StringComparison.Ordinal);
            fixture.Type("x");
            Assert.Equal("made", session.FieldTextForTests);
        }
        session.SetArchiveStageForTests("Ready");
        Assert.Contains("Enter Create reviewed folder", fixture.Frame(), StringComparison.Ordinal);
        Assert.NotNull(session.Render(80, 24).Cursor);
        fixture.Key("Escape");

        // Removal: the word field takes typing only once the scope is reviewed.
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type delete, then Enter", StringComparison.Ordinal)), fixture.Frame());
        foreach (string stage in new[] { "Preparing", "Submitting", "Failed" })
        {
            session.SetArchiveStageForTests(stage);
            var frame = session.Render(80, 24);
            Assert.Null(frame.Cursor);
            Assert.DoesNotContain("Type delete", Rows(frame.AsMonospaceText())[^1], StringComparison.Ordinal);
        }
        session.SetArchiveStageForTests("Ready");
        var ready = session.Render(80, 24);
        Assert.Equal(22, ready.Cursor?.Y);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }
}
