using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// One rule for destructive confirmations (M-44): the verb shown, typed in any case, then Enter. Nothing in scope proceeds
/// on a bare letter. Replacing through the reviewed replace, which deletes the old file (Windows' local drives, H-10), is
/// simulated here with operations that report that capability.
/// </summary>
public sealed class TerminalConfirmationWordTests
{
    /// <summary>File operations whose replace deletes the old file, as the reviewed replace does on a local Windows drive.</summary>
    private sealed class ReplacingFileOperations(UnixTrash.Location trash) : UnixFileOperations
    {
        internal UnixTrash.Location Trash { get; } = trash;
        public override bool CanReplaceReviewed(string destination) => true;
    }

    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    internal static Func<IFileSystemOperations, ProviderRegistry, JobManager> Replacing(TerminalSessionFixture fixture) =>
        (_, providers) => JobManager.WithUnixPermissions(new ReplacingFileOperations(fixture.Trash) { TrashFor = _ => fixture.Trash },
            providers, fixture.Paths!.Journals, fixture.Paths.MutationOwner);

    [Theory]
    [InlineData("delete")]
    [InlineData("DELETE")]
    [InlineData("Delete")]
    public void A_permanent_delete_takes_its_word_in_any_case_and_never_a_bare_letter(string word)
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-delete-" + word);
        string path = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(path, "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Delete permanently", StringComparison.Ordinal) &&
            !frame.Contains("Checking each item", StringComparison.Ordinal)), fixture.Frame());
        // A bare letter, Y or D, is only typed; Enter then refuses.
        fixture.Key("D");
        fixture.Key("Enter");
        fixture.Key("Y");
        fixture.Key("Enter");
        Assert.True(File.Exists(path));
        Assert.Empty(fixture.Journals());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type(word);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(path)), fixture.Frame());
    }

    [Fact]
    public void A_word_that_is_not_exactly_the_verb_is_refused()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-near-miss");
        string path = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(path, "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Delete permanently", StringComparison.Ordinal) &&
            !frame.Contains("Checking each item", StringComparison.Ordinal)), fixture.Frame());
        foreach (string nearMiss in new[] { "delet", "deletes", " delete", "delete ", "dеlete" })
        {
            fixture.Key("U", KeyMods.Ctrl);
            fixture.Session!.OnPaste(nearMiss);
            fixture.Key("Enter");
            Assert.True(File.Exists(path), nearMiss);
        }
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_sync_that_deletes_and_replaces_asks_for_each_word_in_turn()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-sync-both");
        var stamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        File.WriteAllText(Path.Join(fixture.Source, "changed.txt"), "new contents");
        File.SetLastWriteTimeUtc(Path.Join(fixture.Source, "changed.txt"), stamp.AddHours(1));
        File.WriteAllText(Path.Join(fixture.Destination, "changed.txt"), "old");
        File.SetLastWriteTimeUtc(Path.Join(fixture.Destination, "changed.txt"), stamp);
        File.WriteAllText(Path.Join(fixture.Destination, "extra.txt"), "extra");
        fixture.Start(Replacing(fixture));
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("M");
        fixture.Key("P");
        string plan = fixture.Frame(100, 30);
        Assert.Contains("MIRROR PERMANENT", plan, StringComparison.Ordinal);
        // H-10: where a replace deletes the old file, the review says so before anything runs.
        Assert.Contains("1 file replaced: the old file is deleted", plan, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Type delete >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.Contains("Type replace >", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("each old file is deleted", fixture.Frame(100, 30), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        // The second word is checked as the first was: a near miss or a bare letter does nothing.
        fixture.Type("r");
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("Replace");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length > 0), fixture.Frame());
    }

    [Fact]
    public void One_conflict_takes_R_and_apply_to_all_asks_for_replace_where_the_old_file_is_deleted()
    {
        LinuxX64Lanes.Require("Replacing an existing file");
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-decision");
        foreach (string name in new[] { "a.txt", "b.txt" })
        {
            File.WriteAllText(Path.Join(fixture.Source, name), "new " + name);
            File.WriteAllText(Path.Join(fixture.Destination, name), "old " + name);
        }
        fixture.Start(Replacing(fixture));
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("*", KeyMods.None), "*");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("Replace deletes the old file", fixture.Frame(100, 30), StringComparison.Ordinal);
        // Apply-to-all on: every later conflict would be replaced the same way, so R asks for the word.
        fixture.Key("A");
        Assert.Contains("every later conflict of this kind", fixture.Frame(100, 40), StringComparison.Ordinal);
        fixture.Key("R");
        Assert.Contains("Type replace >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Type replace, then press Enter", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        fixture.Type("REPLACE");
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations", fixture.Stack);
    }

    [Fact]
    public void G_in_job_details_is_refused_while_a_decision_below_holds_its_typed_replace()
    {
        LinuxX64Lanes.Require("Replacing an existing file");
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-decision-leave");
        foreach (string name in new[] { "a.txt", "b.txt" })
        {
            File.WriteAllText(Path.Join(fixture.Source, name), "new " + name);
            File.WriteAllText(Path.Join(fixture.Destination, name), "old " + name);
        }
        fixture.Start(Replacing(fixture));
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        // A first copy whose conflict is skipped leaves an issue that G opens in the panels.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("S");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        fixture.Key("Escape");
        // A second copy waits for its decision, with apply-to-all on and replace half typed.
        fixture.Key("Down");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("A");
        fixture.Key("R");
        Assert.Contains("Type replace >", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("rep");
        // From a second Operations, the first job's issue: G would leave the decision and its word unseen.
        fixture.Key("F12");
        fixture.Key("Up");
        fixture.Key("D");
        fixture.Key("I");
        Assert.Equal("Panels > Operations > Decision > Operations > OperationDetail", fixture.Stack);
        fixture.Key("G");
        Assert.Equal("Panels > Operations > Decision > Operations > OperationDetail", fixture.Stack);
        Assert.Contains("A decision with a typed confirmation is still open", fixture.Session!.StatusForTests,
            StringComparison.Ordinal);
        Assert.Equal("old b.txt", File.ReadAllText(Path.Join(fixture.Destination, "b.txt")));
    }

    [Fact]
    public void A_single_conflict_is_replaced_with_R_alone()
    {
        LinuxX64Lanes.Require("Replacing an existing file");
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("word-decision-one");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "NEW");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "OLD");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("R");
        string Read(string path) { try { return File.ReadAllText(path); } catch (FileNotFoundException) { return ""; } }
        Assert.True(fixture.WaitIdle(() => Read(Path.Join(fixture.Destination, "a.txt")) == "NEW"), fixture.Frame());
    }

    [Fact]
    public void A_download_that_replaces_local_files_asks_for_replace()
    {
        if (!Linux()) return;
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server bytes");
        using var fixture = new TerminalSessionFixture("word-download");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "local bytes");
        var session = fixture.Start(Replacing(fixture));
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
            frame.Contains("Remote password", StringComparison.Ordinal) ||
            session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
        if (fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal) ||
                session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)) &&
            fixture.Frame().Contains("Remote password", StringComparison.Ordinal))
        {
            session.OnPaste("secret");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        // F2 steps the conflict rule to Replace: the review warns and asks for the word.
        for (int i = 0; i < 3; i++) fixture.Key("F2");
        string review = fixture.Frame(100, 30);
        Assert.Contains("Conflict F2: Replace", review, StringComparison.Ordinal);
        Assert.Contains("Replace deletes each old local file", review, StringComparison.Ordinal);
        Assert.Contains("Type replace >", review, StringComparison.Ordinal);
        // The word's field leaves the list's position and keys in place, in the list and in the full paths (F3).
        Assert.Contains("Roots 1-1/1   Up/Down Select   PgUp/PgDn Page   F3 Full paths", review, StringComparison.Ordinal);
        fixture.Key("F3");
        string details = fixture.Frame(100, 30);
        Assert.Contains("Left/Right Root   F3 List", details, StringComparison.Ordinal);
        Assert.Contains("Type replace >", details, StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Contains("F3 Full paths", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Type replace, then press Enter", fixture.Frame(100, 30), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        fixture.Type("REPLACE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
    }
}
