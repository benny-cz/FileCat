using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Platform.Windows;

namespace FileCat.Terminal.Tests;

public sealed class TerminalHexEditingTests
{
    [Fact]
    public void Staging_undo_redo_and_discard_never_write_the_original()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-stage");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        fixture.Start();
        Open(fixture);
        fixture.Key("E"); fixture.Type("ff"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("41 → FF", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(path));
        fixture.Key("Enter");
        Assert.Contains("1 changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("U");
        Assert.Contains("0 changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Y");
        Assert.Contains("1 changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("Discard 1 unsaved", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("D");
        Assert.Contains("ACTIVE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(fixture.Root, "hex-recovery"), "*.fcj"));
    }

    [Fact]
    public void Save_As_asks_first_for_an_Enter_that_arrived_while_its_destination_was_read()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-save-as-held");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        var session = fixture.Start();
        Open(fixture);
        fixture.Key("E"); fixture.Type("ff"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("41 → FF", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("1 changed", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("A");
        fixture.Frame();
        // Enter opens the destination review, which reads the folder first; a held Enter arrives while it does (C-01, core
        // review round 2, #1).
        fixture.Key("Enter");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => !frame.Contains("Checking the destination directory", StringComparison.Ordinal)),
            fixture.Frame());
        string[] files = Directory.GetFiles(fixture.Source);
        // Ready, its Enter asks first: the held key created nothing.
        fixture.Key("Enter");
        Assert.Equal("Create the edited copy? Y creates it, Esc goes back.", session.OpenQuestionForTests);
        Assert.Equal(files, Directory.GetFiles(fixture.Source));
    }

    [Fact]
    public void Reviewed_save_changes_only_staged_bytes_and_retires_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-save");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        // "*" marks the staged byte without colour, and the save review lists what it changes (the eighteenth review).
        Assert.True(fixture.WaitFor(frame => frame.Contains("FF*42 43", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("S");
        Assert.Contains("1 changed byte,", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("0x0  1 byte  41 → FF", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(path));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Saved, flushed", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0xFF, 0x42, 0x43 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(fixture.Root, "hex-recovery"), "*.fcj"));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void An_external_change_blocks_in_place_save_before_any_write()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-stale");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        fixture.Key("S");
        File.WriteAllBytes(path, [0x55, 0x42, 0x43]);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed; save is blocked", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0x55, 0x42, 0x43 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(fixture.Root, "hex-recovery"), "*.fcj"));
    }

    [Fact]
    public void Replacing_the_reviewed_name_cannot_redirect_a_hex_save()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-substitute");
        string path = Path.Join(fixture.Source, "notes.bin"), held = path + ".held";
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        fixture.Key("S");
        File.Move(path, held);
        File.WriteAllBytes(path, [0x55, 0x56, 0x57]);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("different file", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(held));
        Assert.Equal(new byte[] { 0x55, 0x56, 0x57 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(fixture.Root, "hex-recovery"), "*.fcj"));
    }

    [Fact]
    public void Save_as_creates_an_edited_copy_without_changing_the_original()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-copy");
        string path = Path.Join(fixture.Source, "notes.bin");
        string copy = Path.Join(fixture.Source, "notes (edited).bin");
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        var files = new UnixFileOperations();
        const string origin = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/notes.bin\r\n";
        Assert.True(files.WriteOriginMark(path, origin));
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        fixture.Key("A");
        Assert.Contains("notes (edited).bin", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create exact new file", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.False(File.Exists(copy));
        ApproveSaveAs(fixture);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Created and verified a new edited copy", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal(new byte[] { 0xFF, 0x42, 0x43 }, File.ReadAllBytes(copy));
        Assert.Equal(origin, files.ReadOriginMark(copy));
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(fixture.Root, "hex-recovery"), "*.fcj"));
    }

    [Fact]
    public void Save_as_refuses_a_destination_directory_replaced_after_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-parent-swap");
        string source = Path.Join(fixture.Source, "notes.bin");
        string selected = Path.Join(fixture.Destination, "selected");
        string moved = Path.Join(fixture.Destination, "moved");
        string output = Path.Join(selected, "copy.bin");
        Directory.CreateDirectory(selected);
        File.WriteAllBytes(source, [0x41, 0x42, 0x43]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        fixture.Key("A");
        fixture.Key("U", FileCat.Core.Commands.KeyMods.Ctrl);
        fixture.Type(output);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create exact new file", StringComparison.Ordinal)),
            fixture.Frame());
        Directory.Move(selected, moved);
        Directory.CreateDirectory(selected);
        ApproveSaveAs(fixture);
        Assert.True(fixture.WaitFor(frame => frame.Contains("reviewed output directory changed", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Empty(Directory.EnumerateFileSystemEntries(selected));
        Assert.Empty(Directory.EnumerateFileSystemEntries(moved));
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(source));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Save_as_preserves_a_name_claimed_after_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-name-conflict");
        string source = Path.Join(fixture.Source, "notes.bin");
        string copy = Path.Join(fixture.Source, "notes (edited).bin");
        File.WriteAllBytes(source, [0x41, 0x42, 0x43]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "ff", "41 → FF");
        fixture.Key("A");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create exact new file", StringComparison.Ordinal)),
            fixture.Frame());
        File.WriteAllBytes(copy, [0x50, 0x45, 0x45, 0x52]);
        ApproveSaveAs(fixture);
        Assert.True(fixture.WaitFor(frame => frame.Contains("requires a new file name", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal(new byte[] { 0x50, 0x45, 0x45, 0x52 }, File.ReadAllBytes(copy));
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(source));
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(fixture.Source).Count());
        Assert.Empty(fixture.Journals());
    }

    [Theory]
    [InlineData(false, new byte[] { 0x61, 0x42, 0x63 })]
    [InlineData(true, new byte[] { 0x41, 0x42, 0x43 })]
    public void Interrupted_save_can_be_finished_or_rolled_back_from_terminal(bool rollback, byte[] expected)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-recover");
        string path = Path.Join(fixture.Source, "notes.bin");
        string recovery = Path.Join(fixture.Root, "hex-recovery");
        Directory.CreateDirectory(recovery, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        using (var file = new ProtectedHexFile(path))
        using (var overlay = new HexPatchOverlay(file))
        {
            overlay.Write(0, [0x61]); overlay.Write(2, [0x63]);
            Assert.Throws<HexSaveInterruptedException>(() => HexSaveJournal.Save(file, overlay, recovery,
                step => { if (step == 1) throw new IOException("Injected stop after the first range."); }));
        }
        Assert.Equal(new byte[] { 0x61, 0x42, 0x43 }, File.ReadAllBytes(path));
        fixture.Start(); Open(fixture, "Interrupted in-place save");
        Assert.Contains("Original 1; replaced 1", fixture.Frame(), StringComparison.Ordinal);
        // B or F chooses; the verb, typed in any case, then Enter, applies it (M-44).
        fixture.Key(rollback ? "B" : "F");
        Assert.Contains(rollback ? "Type rollback >" : "Type finish >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type(rollback ? "ROLLBACK" : "finish");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(rollback ? "Original bytes restored" : "Save finished", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.True(fixture.WaitFor(frame => frame.Contains(rollback ? "41 42 43" : "61 42 63", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(Directory.EnumerateFiles(recovery, "*.fcj"));
    }

    [Fact]
    public void Recovery_list_keeps_a_missing_target_visible_and_never_guesses_a_replacement()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-orphan");
        string path = Path.Join(fixture.Source, "notes.bin"), moved = path + ".moved";
        string recovery = Path.Join(fixture.Root, "hex-recovery");
        Directory.CreateDirectory(recovery, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        using (var file = new ProtectedHexFile(path))
        using (var overlay = new HexPatchOverlay(file))
        {
            overlay.Write(0, [0x61]);
            Assert.Throws<HexSaveInterruptedException>(() => HexSaveJournal.Save(file, overlay, recovery,
                step => { if (step == 0) throw new IOException("Injected stop after journal flush."); }));
        }
        File.Move(path, moved);
        fixture.Start();
        fixture.Key("Y");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX RECOVERY", StringComparison.Ordinal) &&
            frame.Contains("hex-", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("no longer exists", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("F Finish save", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F");
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, File.ReadAllBytes(moved));
        Assert.Single(Directory.EnumerateFiles(recovery, "*.fcj"));
    }

    [Fact]
    public void Recovery_list_finishes_reviewed_ranges_and_retires_the_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-recovery-list");
        string path = Path.Join(fixture.Source, "notes.bin");
        string recovery = Path.Join(fixture.Root, "hex-recovery");
        Directory.CreateDirectory(recovery, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        using (var file = new ProtectedHexFile(path))
        using (var overlay = new HexPatchOverlay(file))
        {
            overlay.Write(0, [0x61]); overlay.Write(2, [0x63]);
            Assert.Throws<HexSaveInterruptedException>(() => HexSaveJournal.Save(file, overlay, recovery,
                step => { if (step == 1) throw new IOException("Injected stop after one range."); }));
        }
        fixture.Start(); fixture.Key("Y");
        Assert.True(fixture.WaitFor(frame => frame.Contains("hex-", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F Finish save", StringComparison.Ordinal) &&
            frame.Contains("Journal ranges now:", StringComparison.Ordinal)), fixture.Frame());
        Assert.Single(Directory.EnumerateFiles(recovery, "*.fcj"));
        // F alone changes nothing: it asks for finish typed, then Enter (M-44).
        fixture.Key("F");
        fixture.Key("Enter");
        Assert.Contains("Type finish, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Single(Directory.EnumerateFiles(recovery, "*.fcj"));
        fixture.Type("Finish");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("No interrupted hex saves", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("Replacement bytes finished and verified", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0x61, 0x42, 0x63 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(recovery, "*.fcj"));
    }

    /// <summary>
    /// A staged run names its offset and length first, then as many bytes as the width holds, after the target and warnings,
    /// which stay on the first screen (the nineteenth review: at 60 columns the length was cut, and runs pushed the target
    /// down). Nothing is written.
    /// </summary>
    [Fact]
    public void The_save_review_lists_each_run_with_its_length_after_the_target()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hex-runs");
        string path = Path.Join(fixture.Source, "notes.bin");
        File.WriteAllBytes(path, new byte[16]);
        fixture.Start(); Open(fixture);
        Stage(fixture, "0102030405060708", "0000000000000000 → 0102030405060708");
        fixture.Key("S");
        string wide = fixture.Frame(80, 24);
        Assert.Contains("0x0  8 bytes  00 00 00 00 00 00 00 00 → 01 02 03 04 05 06 07 08", wide, StringComparison.Ordinal);
        int target = wide.IndexOf("ORIGINAL / in-place target", StringComparison.Ordinal);
        Assert.True(target >= 0 && target < wide.IndexOf("STAGED / 1 run", StringComparison.Ordinal), wide);
        fixture.Frame(60, 18);
        fixture.Key("PageDown");
        Assert.Contains("0x0  8 bytes  00 00 00 00 00 00 ... → 01 02 03 04 05 06 ...", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Contains("D Discard and leave", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("D");
        Assert.Equal(new byte[16], File.ReadAllBytes(path));
        Assert.Empty(fixture.Journals());
    }

    /// <summary>
    /// Enter on the Save As review, which asks first: Enter on the path page opened it, and that key's repeat must not create
    /// the copy unasked (review round 4, #8).
    /// </summary>
    private static void ApproveSaveAs(TerminalSessionFixture fixture)
    {
        fixture.Key("Enter");
        Assert.Equal("Create the edited copy? Y creates it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        fixture.Key("Y");
    }

    internal static void Open(TerminalSessionFixture fixture, string? expected = null)
    {
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Contains("notes.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains(expected ?? "HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
    }

    private static void Stage(TerminalSessionFixture fixture, string value, string expected)
    {
        fixture.Key("E"); fixture.Type(value); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains(expected, StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
    }
}
