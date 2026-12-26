using System.Formats.Tar;
using System.IO.Compression;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;

namespace FileCat.Terminal.Tests;

public sealed class TerminalWorkingSetTests
{
    [Fact]
    public void A_sets_title_is_escaped_and_the_footer_names_find_results_as_the_way_back()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-title-return");
        File.WriteAllText(Path.Join(fixture.Source, "found.bin"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("found.bin", StringComparison.Ordinal)), fixture.Frame());
        // A title with '\' shows it escaped, as names do, in the set's own header too (L-46).
        fixture.Key("W");
        fixture.Key("F7");
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(@"back\slash");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("WORKING SET", StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("F7 creates", StringComparison.Ordinal)) fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(@"back\\slash  ·  0 items", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("Esc Panels", fixture.Frame().Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        // Opened from Find results, Esc goes back there, and the key row says so.
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("found.bin");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("found.bin", StringComparison.Ordinal) &&
            !frame.Contains("Searching", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("W", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("WORKING SET", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Esc Results", fixture.Frame().Split('\n')[^1], StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("SearchResults", fixture.Stack, StringComparison.Ordinal);
    }

    [Fact]
    public void A_question_mark_is_text_in_a_sets_name_and_opens_help_on_the_list()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-question-mark");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("W");
        fixture.Key("F7");
        fixture.Key("U", KeyMods.Ctrl);
        HostKeys.Send(session, "why?");
        Assert.Equal("WorkingSets", fixture.Stack);
        Assert.Contains("New set > why?", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        // On the list of sets ? opens Help, as on every list.
        HostKeys.Send(session, "?");
        Assert.Equal("WorkingSets > Help", fixture.Stack);
    }

    [Fact]
    public void A_long_set_name_keeps_the_selection_marker()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-long-name");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        string name = "a working set whose name is long enough to fill the row-" + new string('x', 14);
        Assert.Equal(70, name.Length);
        fixture.Key("W");
        fixture.Key("F7");
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(name);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("WORKING SET", StringComparison.Ordinal)), fixture.Frame());
        // Creating a set opens it; Esc returns to the list of sets.
        if (!fixture.Frame().Contains("F7 creates", StringComparison.Ordinal)) fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 set", StringComparison.Ordinal)), fixture.Frame());
        // The chosen set's row starts with its marker at 80 columns; the title gives way, keeping its end (M-55).
        string list = fixture.Frame(80, 24);
        string? row = list.Split('\n').FirstOrDefault(line => line.EndsWith("·  0 references", StringComparison.Ordinal));
        Assert.True(row is not null, list);
        Assert.StartsWith("> ", row, StringComparison.Ordinal);
        Assert.Contains("row-xxxxxxxxxxxxxx", row, StringComparison.Ordinal);
    }

    [Fact]
    public void F5_reviews_and_copies_local_plus_archive_files_with_held_linux_staging()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-mixed-copy");
        string local = Path.Join(fixture.Source, "local.bin");
        File.WriteAllBytes(local, [0x4c, 0x00, 0x31]);
        string tree = Path.Join(fixture.Root, "archive-input");
        Directory.CreateDirectory(tree);
        File.WriteAllBytes(Path.Join(tree, "archived.bin"), [0x41, 0x00, 0x32]);
        string archive = Path.Join(fixture.Source, "bundle.zip");
        ZipFile.CreateFromDirectory(tree, archive);
        var files = new UnixFileOperations();
        Assert.True(files.WriteOriginMark(local,
            "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://local.example/file\r\n"));
        Assert.True(files.WriteOriginMark(archive,
            "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://archive.example/file\r\n"));
        byte[] archiveBefore = File.ReadAllBytes(archive);

        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal) &&
            frame.Contains("local.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home"); fixture.Key("Down"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("archived.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Alt);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("WORKING SET / REFERENCES", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape"); fixture.Key("Back");
        // The names are drawn while the folder is still being read; Alt+W needs the whole list.
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("local.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Alt);
        Assert.Contains("Choose a set for 1 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("local.bin", StringComparison.Ordinal) &&
            frame.Contains("archived.bin", StringComparison.Ordinal) && frame.Contains("Working set", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / WORKING SET", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F3");
        Assert.Contains("bundle.zip", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Right");
        Assert.Contains("local.bin", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("DESTINATION · proposed name", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("dst", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "local.bin")) &&
            File.Exists(Path.Join(fixture.Destination, "archived.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x4c, 0x00, 0x31 }, File.ReadAllBytes(Path.Join(fixture.Destination, "local.bin")));
        Assert.Equal(new byte[] { 0x41, 0x00, 0x32 }, File.ReadAllBytes(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal(files.ReadOriginMark(local), files.ReadOriginMark(Path.Join(fixture.Destination, "local.bin")));
        Assert.Equal(files.ReadOriginMark(archive), files.ReadOriginMark(Path.Join(fixture.Destination, "archived.bin")));
        Assert.Equal(archiveBefore, File.ReadAllBytes(archive));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
        Assert.Equal(2, journal.Split("\"t\":\"copy-anonymous\"").Length - 1);
    }

    [Fact]
    public void Sixty_five_local_references_use_the_async_local_review_without_a_provider_batch_limit()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-dense-local");
        for (int i = 0; i < 65; i++)
            File.WriteAllBytes(Path.Join(fixture.Source, $"file-{i:D2}.bin"), [(byte)i]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("65 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy 65 items", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Sixty_five_archive_references_wait_for_a_smaller_provider_batch_without_writing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-dense-archive");
        string tree = Path.Join(fixture.Root, "archive-input");
        Directory.CreateDirectory(tree);
        for (int i = 0; i < 65; i++)
            File.WriteAllBytes(Path.Join(tree, $"member-{i:D2}.bin"), [(byte)i]);
        ZipFile.CreateFromDirectory(tree, Path.Join(fixture.Source, "bundle.zip"));
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("65 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(_ => session.ActiveListingReady), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Select at most 64 archive or server references", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Archive_batch_review_refuses_a_member_changed_after_collection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-archive-stale");
        string tree = Path.Join(fixture.Root, "archive-input");
        Directory.CreateDirectory(tree);
        File.WriteAllBytes(Path.Join(tree, "a.bin"), [0x41]);
        File.WriteAllBytes(Path.Join(tree, "b.bin"), [0x42]);
        string archive = Path.Join(fixture.Source, "bundle.zip");
        ZipFile.CreateFromDirectory(tree, archive);

        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("a.bin", StringComparison.Ordinal) && frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("Choose a set for 2 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("a.bin", StringComparison.Ordinal) && frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        File.WriteAllBytes(Path.Join(tree, "b.bin"), [0x42, 0x43]);
        string replacement = Path.Join(fixture.Root, "replacement.zip");
        ZipFile.CreateFromDirectory(tree, replacement);
        File.Move(replacement, archive, overwrite: true);
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("selected archive member changed", StringComparison.OrdinalIgnoreCase)),
            fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void F5_copies_marked_members_from_two_archives_with_full_path_review_and_skip()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-archive-batch");
        string firstTree = Path.Join(fixture.Root, "first-input");
        string secondTree = Path.Join(fixture.Root, "second-input");
        Directory.CreateDirectory(firstTree);
        Directory.CreateDirectory(secondTree);
        File.WriteAllBytes(Path.Join(firstTree, "a.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(secondTree, "b.bin"), [0x42, 0x00, 0x62]);
        string firstArchive = Path.Join(fixture.Source, "first.zip");
        string secondArchive = Path.Join(fixture.Source, "second.tar");
        ZipFile.CreateFromDirectory(firstTree, firstArchive);
        TarFile.CreateFromDirectory(secondTree, secondArchive, includeBaseDirectory: false);
        var files = new UnixFileOperations();
        Assert.True(files.WriteOriginMark(firstArchive,
            "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://first.example/test\r\n"));
        Assert.True(files.WriteOriginMark(secondArchive,
            "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://second.example/test\r\n"));
        string secondMark = Assert.IsType<string>(files.ReadOriginMark(secondArchive));
        byte[] firstBefore = File.ReadAllBytes(firstArchive), secondBefore = File.ReadAllBytes(secondArchive);
        File.WriteAllBytes(Path.Join(fixture.Destination, "a.bin"), [0x4F, 0x4C, 0x44]);

        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("first.zip", StringComparison.Ordinal) &&
            frame.Contains("second.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home"); fixture.Key("Down"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("Choose a set for 1 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("WORKING SET / REFERENCES", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape"); fixture.Key("Back");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("second.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
            frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("Choose a set for 1 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal) &&
            frame.Contains("b.bin", StringComparison.Ordinal) && frame.Contains("Working set", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("2 member", StringComparison.Ordinal) && frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F3");
        Assert.Contains("first.zip", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Right");
        Assert.Contains("second.tar", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3"); fixture.Key("F2");
        Assert.Contains("Existing names: SKIP", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F2");
        Assert.Contains("Existing names: ASK", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("decision pending F12", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12"); fixture.Key("Enter");
        Assert.Contains("Default: Skip", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x4F, 0x4C, 0x44 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.Null(files.ReadOriginMark(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(secondMark, files.ReadOriginMark(Path.Join(fixture.Destination, "b.bin")));
        Assert.Equal(firstBefore, File.ReadAllBytes(firstArchive));
        Assert.Equal(secondBefore, File.ReadAllBytes(secondArchive));
        Assert.Contains("\"state\":\"CompletedWithIssues\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void F6_moves_two_marked_local_references_and_persists_only_the_completed_new_locations()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-multi-move");
        string a = Path.Join(fixture.Source, "a.bin"), b = Path.Join(fixture.Source, "b.bin");
        File.WriteAllBytes(a, [0x41, 0x00, 0x61]);
        File.WriteAllBytes(b, [0x42, 0x00, 0x62]);
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin", "b.bin"), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal) &&
            frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 2 items", StringComparison.Ordinal) &&
            frame.Contains("Mapping 1 of 2", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "a.bin")) && File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        Assert.False(File.Exists(a)); Assert.False(File.Exists(b));
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));

        fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("W"); fixture.Key("Enter");
        string references = fixture.Frame();
        Assert.Contains("a.bin", references, StringComparison.Ordinal);
        Assert.Contains("b.bin", references, StringComparison.Ordinal);
        Assert.Contains("dst", references, StringComparison.Ordinal);
        Assert.DoesNotContain("/src/", references, StringComparison.Ordinal);
    }

    [Fact]
    public void F6_skip_keeps_the_conflicting_original_and_its_reference_but_follows_a_completed_peer()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-move-skip");
        string a = Path.Join(fixture.Source, "a.bin"), b = Path.Join(fixture.Source, "b.bin");
        File.WriteAllBytes(a, [0x41]); File.WriteAllBytes(b, [0x42]);
        File.WriteAllBytes(Path.Join(fixture.Destination, "a.bin"), [0x4F]);
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin", "b.bin"), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 2 items", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("decision pending F12", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Default: Skip", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter"); // Skip is the explicit default decision for an occupied name.
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(a));
        Assert.False(File.Exists(b));
        Assert.Equal(new byte[] { 0x4F }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(new byte[] { 0x42 }, File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.Contains("\"state\":\"CompletedWithIssues\"", File.ReadAllText(Assert.Single(fixture.Journals())));

        fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("W"); fixture.Key("Enter");
        string[] lines = fixture.Frame().Split('\n');
        Assert.Contains("/src", Assert.Single(lines, line => line.Contains("a.bin", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("/dst", Assert.Single(lines, line => line.Contains("b.bin", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void Panel_marks_copy_two_local_references_from_different_folders_through_one_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-multi-copy");
        string nested = Path.Join(fixture.Source, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(nested, "b.bin"), [0x42, 0x00, 0x62]);
        var session = fixture.Start();
        Assert.True(fixture.WaitListed("a.bin"), fixture.Frame());

        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl); session.OnPaste(nested); fixture.Key("Enter");
        Assert.True(fixture.WaitListed("b.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("Enter");
        Assert.Contains("2 item", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal) &&
            frame.Contains("b.bin", StringComparison.Ordinal) && frame.Contains("Working set", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 2 items", StringComparison.Ordinal) &&
            frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy 2 item", StringComparison.Ordinal) &&
            frame.Contains("a.bin", StringComparison.Ordinal) && frame.Contains("Mapping 1 of 2", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Right", KeyMods.Alt);
        Assert.Contains("b.bin", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "a.bin")) && File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void Panel_F5_refuses_a_working_set_original_changed_since_collection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-panel-stale");
        string original = Path.Join(fixture.Source, "a.bin");
        File.WriteAllBytes(original, [0x41]);
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        File.WriteAllBytes(original, [0x42, 0x43]);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was listed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Panel_F8_removes_a_reference_but_never_deletes_its_original()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-panel-remove");
        string original = Path.Join(fixture.Source, "keep.bin");
        File.WriteAllBytes(original, [0x4B, 0x00, 0x50]);
        fixture.Start();
        Assert.True(fixture.WaitListed("keep.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("keep.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8", KeyMods.Shift);
        Assert.Contains("does not delete originals", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Removed 1 reference", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0x4B, 0x00, 0x50 }, File.ReadAllBytes(original));
        Assert.Empty(fixture.Journals());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void F5_on_an_archive_reference_uses_the_reviewed_extraction_path(bool panel, bool mark)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-extract");
        string tree = Path.Join(fixture.Root, "archive-input");
        Directory.CreateDirectory(tree);
        File.WriteAllBytes(Path.Join(tree, "member.bin"), [0x41, 0x00, 0x61]);
        ZipFile.CreateFromDirectory(tree, Path.Join(fixture.Source, "bundle.zip"));
        fixture.Start();
        Assert.True(fixture.WaitListed("bundle.zip"), fixture.Frame());
        fixture.Key("End"); fixture.Key("Enter");
        Assert.True(fixture.WaitListed("member.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("member.bin", fixture.Frame(), StringComparison.Ordinal);
        if (panel)
        {
            fixture.Key("P");
            Assert.True(fixture.WaitFor(frame => frame.Contains("member.bin", StringComparison.Ordinal) &&
                frame.Contains("Working set opened", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            if (mark)
            {
                fixture.Key("Space");
                Assert.Contains("1 marked", fixture.Frame(), StringComparison.Ordinal);
            }
        }
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "member.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(target) && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(target));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void F5_from_one_reference_does_not_expand_to_other_marks_in_the_source_panel()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-marks");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "alpha");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "beta");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt", "b.txt"), fixture.Frame());
        fixture.Key("Home"); fixture.Key("Down");
        fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift); fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Key("End"); fixture.Key("Space");
        fixture.Key("W"); fixture.Key("Enter"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("source panel has marks", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination)); Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void F5_refuses_a_reference_whose_original_changed_since_collection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-stale-copy");
        string source = Path.Join(fixture.Source, "copy.bin"), target = Path.Join(fixture.Destination, "copy.bin");
        File.WriteAllBytes(source, [0x41, 0x00, 0x61]);
        fixture.Start();
        Assert.True(fixture.WaitListed("copy.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("copy.bin", fixture.Frame(), StringComparison.Ordinal);
        File.WriteAllBytes(source, [0x42, 0x00, 0x62, 0x63]);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was collected", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.False(File.Exists(target)); Assert.Empty(fixture.Journals());
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62, 0x63 }, File.ReadAllBytes(source));
    }

    [Fact]
    public void F5_on_one_unchanged_reference_uses_the_reviewed_local_copy_and_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-copy");
        string source = Path.Join(fixture.Source, "copy.bin"), target = Path.Join(fixture.Destination, "copy.bin");
        File.WriteAllBytes(source, [0x41, 0x00, 0x61]);
        fixture.Start();
        Assert.True(fixture.WaitListed("copy.bin"), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("copy.bin", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy 1 item", StringComparison.Ordinal) &&
            frame.Contains("Into folder", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals()); Assert.False(File.Exists(target));
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && File.Exists(target)), fixture.Frame());
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(target));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void One_find_result_can_be_collected_without_copying_or_changing_the_original()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set-find");
        string source = Path.Join(fixture.Source, "findme.txt");
        File.WriteAllText(source, "search bytes");
        fixture.Start();
        Assert.True(fixture.WaitListed("findme.txt"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("findme.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        // Without the kitty protocol Ctrl+Shift+W arrives as Ctrl+W, so the key row names Alt+W (H-14).
        Assert.Contains("Alt+W Collect", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("Choose a set for 1 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("U", KeyMods.Ctrl); fixture.Type("Search picks"); fixture.Key("Enter");
        Assert.Contains("findme.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");
        Assert.Contains("1 found", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("search bytes", File.ReadAllText(source));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Working_set_persists_local_references_and_removes_only_membership()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("working-set");
        string source = Path.Join(fixture.Source, "notes.txt");
        File.WriteAllText(source, "original bytes");
        fixture.Start();
        Assert.True(fixture.WaitListed("notes.txt"), fixture.Frame());

        fixture.Key("W");
        Assert.Contains("WORKING SETS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F7"); fixture.Key("U", KeyMods.Ctrl); fixture.Type("Review"); fixture.Key("Enter");
        Assert.Contains("WORKING SET / REFERENCES", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.Contains("Choose a set for 1 visible reference", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.Frame().Contains("notes.txt", StringComparison.Ordinal), fixture.Frame());
        Assert.Contains("1 reference", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("original bytes", File.ReadAllText(source));
        Assert.Empty(fixture.Journals());

        fixture.Restart();
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("W");
        Assert.Contains("Review", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("notes.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F8");
        Assert.Contains("original item was not changed", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("notes.txt", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("original bytes", File.ReadAllText(source));
        fixture.Key("Escape"); fixture.Key("F8"); fixture.Key("Enter");
        Assert.Contains("Type the exact set name", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("Review"); fixture.Key("Enter");
        Assert.Contains("Set removed", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("original bytes", File.ReadAllText(source));
        Assert.Empty(fixture.Journals());
    }
}
