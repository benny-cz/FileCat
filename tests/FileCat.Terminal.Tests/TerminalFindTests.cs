using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.Terminal.Tests;

/// <summary>Find files: criteria, streamed results, original navigation, reading, and a separate reviewed F5 copy.</summary>
public sealed class TerminalFindTests
{
    [Fact]
    public void Finds_P_without_the_result_set_provider_says_so_and_keeps_the_results()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-no-sets");
        File.WriteAllText(Path.Join(fixture.Source, "report.txt"), "x");
        // No working-sets file, so no result-set panel provider (review round 2, #13): P said "No provider for scheme".
        var session = fixture.Start(workingSets: false);
        Assert.True(fixture.WaitFor(frame => frame.Contains("report.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("report.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        string frame = fixture.Frame(200, 24);
        Assert.Contains("The result-set panel provider is unavailable.", frame, StringComparison.Ordinal);
        Assert.Contains("1 found", frame, StringComparison.Ordinal);
    }

    [Fact]
    public void Stepping_to_a_tab_of_Find_results_names_it_as_its_location_row_does()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-tab-status");
        File.WriteAllText(Path.Join(fixture.Source, "report.txt"), "x");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("report.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("T", KeyMods.Ctrl);
        Assert.StartsWith("Opened tab 2/2", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("report.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("report.txt", StringComparison.Ordinal)),
            fixture.Frame());
        // Ctrl+Tab to the folder's tab and back: the results' tab is named as its location row names it, where the status
        // read Tab 2/2: "" (review round 2, #10).
        fixture.Key("Tab", KeyMods.Ctrl);
        Assert.StartsWith("Tab 1/2: ", session.StatusForTests, StringComparison.Ordinal);
        fixture.Key("Tab", KeyMods.Ctrl);
        string status = session.StatusForTests;
        Assert.StartsWith("Tab 2/2: ", status, StringComparison.Ordinal);
        Assert.NotEqual("Tab 2/2: \"\"", status);
        Assert.True(status.Length > "Tab 2/2: ".Length, status);
    }

    [Fact]
    public void A_result_panel_escapes_a_name_alike_at_the_top_of_the_search_and_below_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-names");
        // U+2026 inside a name: Evidence keeps it, the form for names in paths writes its code point.
        string Name = "a" + (char)0x2026 + "b.txt";
        Directory.CreateDirectory(Path.Join(fixture.Source, "sub"));
        File.WriteAllText(Path.Join(fixture.Source, Name), "x");
        File.WriteAllText(Path.Join(fixture.Source, "sub", Name), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("sub/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Session!.OnPaste(Name); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        // The same name reads the same at the search's top as in a subfolder (review round 2, nit 17).
        string shown = TerminalText.BareNameEvidence(Name, TerminalText.LocalPathStyle);
        Assert.NotEqual(TerminalText.Evidence(Name), shown);
        Assert.True(fixture.WaitFor(frame => frame.Contains("sub/" + shown, StringComparison.Ordinal)), fixture.Frame(200, 24));
        string[] rows = fixture.Frame(200, 24).Split('\n');
        Assert.Single(rows, row => row.Contains("sub/" + shown, StringComparison.Ordinal));
        Assert.Single(rows, row => row.Contains(" " + shown, StringComparison.Ordinal) && !row.Contains("sub/", StringComparison.Ordinal));
    }

    [Fact]
    public void Find_panel_can_keep_distinct_relative_folders_for_same_named_local_results()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The reviewed folder-creation route requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-folders");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "two"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "same.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(fixture.Source, "two", "same.bin"), [0x42, 0x00, 0x62]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("same.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/same.bin", StringComparison.Ordinal) &&
            frame.Contains("two/same.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        Assert.Contains("2 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("same destination name", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Keep relative paths", StringComparison.Ordinal) &&
            frame.Contains("Create 2 destination folders", StringComparison.Ordinal) &&
            (frame.Contains("dst/one/", StringComparison.Ordinal) || frame.Contains("dst/two/", StringComparison.Ordinal))),
            fixture.Frame());
        // The results come in directory order, which ext4's name hashing sets per filesystem: either root comes first.
        string other = fixture.Frame().Contains("dst/one/", StringComparison.Ordinal) ? "dst/two/" : "dst/one/";
        fixture.Key("Right", KeyMods.Alt);
        Assert.Contains(other, fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        string first = Path.Join(fixture.Destination, "one", "same.bin");
        string second = Path.Join(fixture.Destination, "two", "same.bin");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && File.Exists(first) && File.Exists(second)), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(first));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(second));
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Source, "one", "same.bin")));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(Path.Join(fixture.Source, "two", "same.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Equal(2, journal.Split("\"t\":\"copy-directory\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_panel_reuses_a_new_nested_folder_under_a_reviewed_existing_parent()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The reviewed folder-creation route requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-nested-folders");
        string source = Directory.CreateDirectory(Path.Join(fixture.Source, "one", "deep")).FullName;
        File.WriteAllBytes(Path.Join(source, "a.bin"), [0x41]);
        File.WriteAllBytes(Path.Join(source, "b.bin"), [0x42]);
        string existing = Directory.CreateDirectory(Path.Join(fixture.Destination, "one")).FullName;
        File.WriteAllBytes(Path.Join(existing, "sentinel.bin"), [0x51]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("*.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/deep/a.bin", StringComparison.Ordinal) &&
            frame.Contains("one/deep/b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Use 1 reviewed existing folder", StringComparison.Ordinal) &&
            frame.Contains("Create 1 destination folder", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "one", "deep");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(target, "a.bin")) && File.Exists(Path.Join(target, "b.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(Path.Join(target, "a.bin")));
        Assert.Equal(new byte[] { 0x42 }, File.ReadAllBytes(Path.Join(target, "b.bin")));
        Assert.Equal(new byte[] { 0x51 }, File.ReadAllBytes(Path.Join(existing, "sentinel.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Equal(1, journal.Split("\"t\":\"copy-directory\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_panel_copies_into_a_reviewed_existing_relative_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The reviewed folder-creation route requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-occupied-folder");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "same.bin"), [0x41]);
        string occupied = Directory.CreateDirectory(Path.Join(fixture.Destination, "one")).FullName;
        File.WriteAllBytes(Path.Join(occupied, "keep.bin"), [0x4F, 0x4C, 0x44]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("same.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/same.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Use 1 reviewed existing folder", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal) &&
            frame.Contains("dst/one/", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(occupied, "same.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(Path.Join(occupied, "same.bin")));
        Assert.Equal(new byte[] { 0x4F, 0x4C, 0x44 }, File.ReadAllBytes(Path.Join(occupied, "keep.bin")));
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(Path.Join(fixture.Source, "one", "same.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.DoesNotContain("\"t\":\"copy-directory\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Completed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_panel_refuses_a_reviewed_existing_relative_folder_replaced_before_start()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The reviewed folder-creation route requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-existing-folder-race");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "same.bin"), [0x41]);
        string occupied = Directory.CreateDirectory(Path.Join(fixture.Destination, "one")).FullName;
        File.WriteAllBytes(Path.Join(occupied, "keep.bin"), [0x4F, 0x4C, 0x44]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("same.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/same.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Use 1 reviewed existing folder", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal)), fixture.Frame());
        string retired = occupied + "-original";
        Directory.Move(occupied, retired);
        string replacement = Directory.CreateDirectory(occupied).FullName;
        File.WriteAllBytes(Path.Join(replacement, "sentinel.bin"), [0x51]);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(Path.Join(retired, "same.bin")));
        Assert.False(File.Exists(Path.Join(replacement, "same.bin")));
        Assert.Equal(new byte[] { 0x4F, 0x4C, 0x44 }, File.ReadAllBytes(Path.Join(retired, "keep.bin")));
        Assert.Equal(new byte[] { 0x51 }, File.ReadAllBytes(Path.Join(replacement, "sentinel.bin")));
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(Path.Join(fixture.Source, "one", "same.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"outcome\":\"Committed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_panel_refuses_a_relative_folder_created_after_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The reviewed folder-creation route requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-folder-race");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "a.bin"), [0x41, 0x00, 0x61]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("a.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Keep relative paths", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal)), fixture.Frame());
        string contested = Directory.CreateDirectory(Path.Join(fixture.Destination, "one")).FullName;
        File.WriteAllBytes(Path.Join(contested, "sentinel.bin"), [0x4F, 0x4C, 0x44]);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(Path.Join(contested, "a.bin")));
        Assert.Equal(new byte[] { 0x4F, 0x4C, 0x44 }, File.ReadAllBytes(Path.Join(contested, "sentinel.bin")));
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Source, "one", "a.bin")));
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"outcome\":\"Committed\"", journal, StringComparison.Ordinal);
    }

    [Fact]
    public void Completed_find_panel_reviews_two_flattened_local_origins_from_different_folders()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-copy");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "two"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "a.bin"), [0x41, 0x00, 0x61]);
        File.WriteAllBytes(Path.Join(fixture.Source, "two", "b.bin"), [0x42, 0x00, 0x62]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("*.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Results: Find", StringComparison.Ordinal) &&
            frame.Contains("one/a.bin", StringComparison.Ordinal) && frame.Contains("two/b.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 2 items", StringComparison.Ordinal) &&
            frame.Contains("Flat target names", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy 2 items", StringComparison.Ordinal) &&
            frame.Contains("Flat target names", StringComparison.Ordinal) && frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Right", KeyMods.Alt);
        Assert.Contains("b.bin", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 &&
            File.Exists(Path.Join(fixture.Destination, "a.bin")) && File.Exists(Path.Join(fixture.Destination, "b.bin"))), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(Path.Join(fixture.Destination, "a.bin")));
        Assert.Equal(new byte[] { 0x42, 0x00, 0x62 }, File.ReadAllBytes(Path.Join(fixture.Destination, "b.bin")));
        Assert.False(Directory.Exists(Path.Join(fixture.Destination, "one")));
        Assert.False(Directory.Exists(Path.Join(fixture.Destination, "two")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void F6_from_a_find_panel_follows_the_moved_original_and_clears_its_old_relative_folder()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-move");
        string nested = Path.Join(fixture.Source, "one");
        Directory.CreateDirectory(nested);
        string source = Path.Join(nested, "found.bin"), target = Path.Join(fixture.Destination, "found.bin");
        File.WriteAllBytes(source, [0x41, 0x00, 0x61]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("found.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("one/found.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Move 1 item", StringComparison.Ordinal) &&
            frame.Contains("Flat target names", StringComparison.Ordinal) &&
            frame.Contains("Enter/F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && File.Exists(target)), fixture.Frame());
        Assert.False(File.Exists(source));
        Assert.Equal(new byte[] { 0x41, 0x00, 0x61 }, File.ReadAllBytes(target));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Contains("found.bin", StringComparison.Ordinal) &&
            !frame.Contains("one/found.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(140, 30) is { } frame &&
            frame.Contains("Original:", StringComparison.Ordinal) &&
            frame.Contains("/dst/found.bin", StringComparison.Ordinal) &&
            !frame.Contains("one/found.bin", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), fixture.Frame(140, 30));
    }

    [Fact]
    public void Find_panel_refuses_two_origins_that_flatten_to_one_target_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-collision");
        Directory.CreateDirectory(Path.Join(fixture.Source, "one"));
        Directory.CreateDirectory(Path.Join(fixture.Source, "two"));
        File.WriteAllBytes(Path.Join(fixture.Source, "one", "same.bin"), [0x41]);
        File.WriteAllBytes(Path.Join(fixture.Source, "two", "same.bin"), [0x42]);
        fixture.Start();
        Assert.True(fixture.WaitListed("one/"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("same.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("same.bin", StringComparison.Ordinal) &&
            frame.Contains("Results: Find", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("same destination name", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        fixture.Key("Escape"); fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Removed 2 reference", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0x41 }, File.ReadAllBytes(Path.Join(fixture.Source, "one", "same.bin")));
        Assert.Equal(new byte[] { 0x42 }, File.ReadAllBytes(Path.Join(fixture.Source, "two", "same.bin")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Find_panel_keeps_collected_metadata_and_refuses_a_changed_original()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-panel-stale");
        string source = Path.Join(fixture.Source, "found.bin");
        File.WriteAllBytes(source, [0x41]);
        fixture.Start();
        Assert.True(fixture.WaitListed("found.bin"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("found.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        File.WriteAllBytes(source, [0x42, 0x43]);
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[changed]", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was listed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal(new byte[] { 0x42, 0x43 }, File.ReadAllBytes(source));
    }

    [Fact]
    public void F5_on_a_find_result_reviews_one_local_original_and_journals_its_copy()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-copy");
        byte[] expected = [0x41, 0x00, 0x61];
        File.WriteAllBytes(Path.Join(fixture.Source, "found.bin"), expected);
        fixture.Start();
        Assert.True(fixture.WaitListed("found.bin"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("found.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("F5 Copy one", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Copy 1 item", StringComparison.Ordinal) &&
            frame.Contains("found.bin", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "found.bin");
        Assert.True(fixture.WaitIdle(() => File.Exists(target) && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(expected, File.ReadAllBytes(target));
        Assert.Equal(expected, File.ReadAllBytes(Path.Join(fixture.Source, "found.bin")));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())));
    }

    [Fact]
    public void F5_on_a_find_result_refuses_an_original_changed_after_search()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-stale-copy");
        string source = Path.Join(fixture.Source, "found.bin");
        File.WriteAllBytes(source, [0x41]);
        fixture.Start();
        Assert.True(fixture.WaitListed("found.bin"), fixture.Frame());
        fixture.Key("F7", KeyMods.Alt); fixture.Key("U", KeyMods.Ctrl); fixture.Type("found.bin"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        File.WriteAllBytes(source, [0x42, 0x43]);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was collected", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
    }

    [Fact]
    public void Find_from_an_open_archive_searches_its_members_without_searching_sibling_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-open-archive");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(Path.Join(tree, "docs"));
        File.WriteAllText(Path.Join(tree, "docs", "readme.txt"), "only inside this archive\n");
        ZipFile.CreateFromDirectory(tree, Path.Join(fixture.Source, "bundle.zip"));
        File.WriteAllText(Path.Join(fixture.Source, "readme.txt"), "sibling file\n");
        fixture.Start();
        Assert.True(fixture.WaitListed("bundle.zip"), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("docs/", StringComparison.Ordinal) &&
            frame.Contains("bundle.zip", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("F7", KeyMods.Alt);
        Assert.Contains("Current archive folder (already inside)", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("readme.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal) && frame.Contains("docs/readme.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("only inside this archive", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(">  readme.txt", StringComparison.Ordinal) &&
            frame.Contains("bundle.zip", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Find_keeps_the_second_duplicate_archive_member_when_opening_its_panel()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-archive-duplicates");
        string archive = Path.Join(fixture.Source, "duplicates.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var first = new StreamWriter(zip.CreateEntry("repeat.txt").Open())) first.Write("first version\n");
            using (var second = new StreamWriter(zip.CreateEntry("repeat.txt").Open())) second.Write("second version\n");
        }
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("duplicates.zip", StringComparison.Ordinal)));
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("repeat.txt");
        for (int i = 0; i < 7; i++) fixture.Key("Down");
        fixture.Key("Space");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("2 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Down");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("second version", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("Enter");
        // The archive's own panel, listed (its duplicate-name notice keeps it from "ready"), with its second member focused:
        // the results already named both, so F3 could run before the panel focused a member.
        Assert.True(fixture.WaitFor(frame => frame.Contains("[1:duplicates.zip]", StringComparison.Ordinal) &&
            frame.Contains("2 items", StringComparison.Ordinal) && frame.Contains("   repeat.txt", StringComparison.Ordinal) &&
            frame.IndexOf(">  repeat.txt", StringComparison.Ordinal) > frame.IndexOf("   repeat.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("second version", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Find_inside_archives_views_the_exact_member_then_navigates_to_it_for_reviewed_extraction()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-archive");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(Path.Join(tree, "docs"));
        File.WriteAllText(Path.Join(tree, "docs", "readme.txt"), "from the archive\n");
        string archive = Path.Join(fixture.Source, "bundle.zip");
        ZipFile.CreateFromDirectory(tree, archive);
        byte[] before = SHA256.HashData(File.ReadAllBytes(archive));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.zip", StringComparison.Ordinal)));

        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("readme.txt");
        for (int i = 0; i < 7; i++) fixture.Key("Down");
        fixture.Key("Space");
        Assert.Contains("[x] Inside archives (names only)", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal) && frame.Contains("bundle.zip", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("from the archive", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("1 found", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string output = Path.Join(fixture.Destination, "readme.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(output)), fixture.Frame());
        Assert.Equal("from the archive\n", File.ReadAllText(output));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(archive)));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())), StringComparison.Ordinal);
    }

    [Fact]
    public void Find_matches_names_and_text_goes_to_a_result_and_reads_it_without_changing_anything()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find");
        Directory.CreateDirectory(Path.Join(fixture.Source, "logs", "old"));
        File.WriteAllText(Path.Join(fixture.Source, "logs", "app.log"), "ok\nerror: disk full\n");
        File.WriteAllText(Path.Join(fixture.Source, "logs", "old", "app.1.log"), "all fine\n");
        File.WriteAllText(Path.Join(fixture.Source, "notes.txt"), "error in notes\n");
        File.WriteAllText(Path.Join(fixture.Source, ".hidden.log"), "error hidden\n");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("logs", StringComparison.Ordinal)));

        fixture.Key("F7", KeyMods.Alt);
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND FILES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("*.log");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("3 found", StringComparison.Ordinal)), fixture.Frame());
        string names = fixture.Frame();
        Assert.Contains("logs/app.log", names, StringComparison.Ordinal);
        Assert.Contains("logs/old/app.1.log", names, StringComparison.Ordinal);
        Assert.Contains(".hidden.log", names, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.txt", names, StringComparison.Ordinal);

        // A text search without hidden items: only the visible .log file that contains the text. Plain F opens the
        // form too, for terminals that lose Alt+F7.
        fixture.Key("F");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F2 Last results", StringComparison.Ordinal)));
        fixture.Key("Down");
        fixture.Type("error");
        fixture.Key("Down");
        fixture.Key("Down");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[ ] Include hidden items", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("logs/app.log", fixture.Frame(), StringComparison.Ordinal);

        // F3 reads the result; Esc returns to the results, Enter opens its folder with it focused.
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("error: disk full", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND", StringComparison.Ordinal) &&
            frame.Contains("1 found", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Found", StringComparison.Ordinal) &&
            frame.Contains("app.log", StringComparison.Ordinal) && !frame.Contains("notes.txt", StringComparison.Ordinal)),
            fixture.Frame());

        Assert.Empty(fixture.Journals());
        Assert.Equal("ok\nerror: disk full\n", File.ReadAllText(Path.Join(fixture.Source, "logs", "app.log")));
        Assert.Equal(4, Directory.EnumerateFiles(fixture.Source, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void An_invalid_mask_or_regex_stays_in_the_form_with_the_reason()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("find-invalid");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)));
        fixture.Key("F7", KeyMods.Alt);
        fixture.Key("Down");
        fixture.Type("(unclosed");
        for (int i = 0; i < 5; i++) fixture.Key("Down");
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND FILES", StringComparison.Ordinal) &&
            frame.Contains("Regular expression", StringComparison.Ordinal) && frame.Contains("[x] Regular expression", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Contains("Regular expression:", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)));
    }

    [Fact]
    public void Large_find_counts_and_narrow_form_stay_readable_in_a_space_grouping_culture()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("grouped-find");
        for (int i = 0; i < 1006; i++)
            File.WriteAllBytes(Path.Join(fixture.Source, $"f{i:D4}.bin"), [0x4D]);

        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            fixture.Start();
            string count = Fmt.Number(1006);
            Assert.True(fixture.WaitListed(count + " items"), fixture.Frame());
            fixture.Key("F");
            string form = fixture.Frame(60, 18);
            Assert.Contains("Names: *.log;*.txt", form, StringComparison.Ordinal);
            Assert.Contains("Text empty: names only.", form, StringComparison.Ordinal);
            Assert.Contains("Up/Down Field", form, StringComparison.Ordinal);
            Assert.DoesNotContain("^v Field", form, StringComparison.Ordinal);
            fixture.Key("Enter");
            Assert.True(SpinWait.SpinUntil(() =>
                fixture.Frame(60, 18).Contains("Done  " + count + " found", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), fixture.Frame(60, 18));
            fixture.Key("P");
            Assert.True(SpinWait.SpinUntil(() =>
                fixture.Frame(60, 18).Contains(count + " references", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
            Assert.True(SpinWait.SpinUntil(() =>
                fixture.Frame(60, 18).Contains(count + " items", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
            Assert.Empty(fixture.Journals());
            Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
            Assert.Equal(1006, Directory.GetFiles(fixture.Source).Length);
            Assert.Equal(new byte[] { 0x4D }, File.ReadAllBytes(Path.Join(fixture.Source, "f0000.bin")));
            Assert.Equal(new byte[] { 0x4D }, File.ReadAllBytes(Path.Join(fixture.Source, "f1005.bin")));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }
}
