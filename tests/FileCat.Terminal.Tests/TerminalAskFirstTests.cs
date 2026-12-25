using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Asking first (C-01): a submitting key that may be a held or repeating key, or meant for another page, never starts,
/// queues, grants, removes or commits anything. Held keys are sent as a terminal sends them: a first press, then repeats
/// every 30 ms after the keyboard's initial delay.
/// </summary>
public sealed class TerminalAskFirstTests
{
    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    [Fact]
    public void An_Enter_typed_while_the_extract_reviews_opening_check_runs_makes_the_review_ask_first()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-first-late-open");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllBytes(Path.Join(tree, "a.bin"), [0x41]);
        using (var output = File.Create(Path.Join(fixture.Source, "bundle.tar.gz")))
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest))
            System.Formats.Tar.TarFile.CreateFromDirectory(tree, gzip, includeBaseDirectory: false);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar.gz", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        using var release = new ManualResetEventSlim();
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) release.Wait(TimeSpan.FromSeconds(10));
        };
        try
        {
            // F5 with TARGET's check held: the review is not open yet, and Enter, a held key's first press, reaches the
            // panels (review round 4, #6).
            fixture.Key("F5");
            Assert.Equal("Panels", fixture.Stack);
            fixture.Key("Enter");
        }
        finally
        {
            fixture.Paths.BeforeRefusal = null;
            release.Set();
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        // The key's next repeat asks first.
        fixture.Key("Enter");
        Assert.Equal("Start the extraction? Y starts it, Esc goes back.", session.OpenQuestionForTests);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.bin")));
    }

    [Fact]
    public void A_held_Enter_that_opens_hex_Save_As_review_asks_before_creating_the_copy()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-first-hex-save-as");
        File.WriteAllBytes(Path.Join(fixture.Source, "notes.bin"), [0x41, 0x42, 0x43]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("notes.bin", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E"); fixture.Type("ff"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("41 → FF", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("A");
        // Enter, a held key's first press, opens the review; its own checks finish before the first repeat, as on a local
        // disk (review round 4, #8).
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Create exact new file", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.PageReadyForTests; }, TimeSpan.FromSeconds(10)));
        fixture.Key("Enter");
        Assert.Equal("Create the edited copy? Y creates it, Esc goes back.", session.OpenQuestionForTests);
        Assert.False(File.Exists(Path.Join(fixture.Source, "notes (edited).bin")));
    }

    [Fact]
    public void An_Enter_held_while_Bulk_rename_computes_its_preview_asks_first_once_it_shows()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-first-bulk-rename");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "A");
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("BULK RENAME", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("doc_[N");
        // Enter, held: its first press arrives while the typed rule's preview is computed (C-01; review round 3, M1).
        using var computing = new ManualResetEventSlim();
        session.HoldRenamePreviewForTests = () => computing.Wait(TimeSpan.FromSeconds(10));
        fixture.Type("]");
        fixture.Key("Enter");
        session.HoldRenamePreviewForTests = null;
        computing.Set();
        Assert.True(fixture.WaitFor(frame => frame.Contains("doc_a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("Rename the items? Y renames them, Esc goes back.", session.OpenQuestionForTests);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
    }

    [Fact]
    public void An_Enter_held_while_the_extract_review_checks_asks_first_once_it_is_ready()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-first-extract");
        string tree = Path.Join(fixture.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllBytes(Path.Join(tree, "a.bin"), [0x41]);
        using (var output = File.Create(Path.Join(fixture.Source, "bundle.tar.gz")))
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest))
            System.Formats.Tar.TarFile.CreateFromDirectory(tree, gzip, includeBaseDirectory: false);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("bundle.tar.gz", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        using var checking = new ManualResetEventSlim();
        session.HoldExtractChecksForTests = () => checking.Wait(TimeSpan.FromSeconds(10));
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("EXTRACT", StringComparison.Ordinal)), fixture.Frame());
        // Enter, held: its first press arrives while the review checks its sources and TARGET (C-01; review round 3, M1).
        fixture.Key("Enter");
        checking.Set();
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.bin")));
        fixture.Key("Enter");
        Assert.Equal("Start the extraction? Y starts it, Esc goes back.", session.OpenQuestionForTests);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.bin")));
    }

    [Fact]
    public void An_Enter_that_closes_the_pack_details_while_the_probe_runs_makes_the_review_ask_first()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-first-pack-details");
        File.WriteAllBytes(Path.Join(fixture.Source, "a.bin"), [0x41]);
        var session = fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5", KeyMods.Alt);
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("F3 Paths", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
        // A new name starts a new probe; F3 opens the details, and Enter, held, closes them while the probe runs (review
        // round 3, M2).
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("new.zi");
        // The probe of the new name reads its refusal: held there while F3 and Enter arrive.
        using var probing = new ManualResetEventSlim();
        fixture.Paths!.BeforeRefusal = path =>
        {
            if (path.StartsWith(fixture.Root, StringComparison.Ordinal)) probing.Wait(TimeSpan.FromSeconds(10));
        };
        fixture.Type("p");
        fixture.Key("F3");
        fixture.Key("Enter");
        fixture.Paths.BeforeRefusal = null;
        probing.Set();
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.PageReadyForTests; }, TimeSpan.FromSeconds(10)),
            fixture.Frame());
        // Its repeat asks first instead of creating the archive.
        fixture.Key("Enter");
        Assert.Equal("Create the archive? Y creates it, Esc goes back.", session.OpenQuestionForTests);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "new.zip")));
    }

    /// <summary>Hold <paramref name="key"/>: repeats every 30 ms after <paramref name="delay"/> ms, for as long as asked.</summary>
    private static void Hold(TerminalSessionFixture fixture, string key, int delay, int repeats, Func<bool>? until = null)
    {
        fixture.FramesAdvanceClock = false;
        fixture.Key(key);
        fixture.Frame();
        fixture.Now += delay;
        for (int i = 0; i < repeats || until is not null && !until(); i++)
        {
            fixture.Key(key);
            fixture.Frame();
            fixture.Now += 30;
            if (i > 2000) break;
        }
        fixture.FramesAdvanceClock = true;
    }

    /// <summary>Open the compare form with subfolders on, so Enter starts a compare that ends in the Sync review.</summary>
    private static void SubfolderCompare(TerminalSessionFixture fixture)
    {
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
    }

    private static TerminalSessionFixture SyncFixture(string name)
    {
        var fixture = new TerminalSessionFixture(name);
        File.WriteAllText(Path.Join(fixture.Source, "new.txt"), "new");
        fixture.Start();
        Assert.True(fixture.WaitListed("new.txt"), fixture.Frame());
        return fixture;
    }

    [Fact]
    public void A_compare_that_finishes_under_help_shows_the_sync_review_and_enter_starts_nothing()
    {
        if (!Linux()) return;
        using var fixture = SyncFixture("ask-help");
        SubfolderCompare(fixture);
        fixture.Key("Enter");
        fixture.Key("F1");
        Assert.True(fixture.WaitUnder(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal),
            frame => frame.Contains("KEY ATLAS", StringComparison.Ordinal)), fixture.Session!.RenderWorkingPageForTests(80, 24));
        // Enter closes Help as usual; the next Enter on the Sync review only asks.
        fixture.Key("Enter");
        Assert.Contains("SYNCHRONIZE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Equal("Start the synchronization? Y starts it, Esc goes back.", fixture.Session.OpenQuestionForTests);
        Assert.Contains("Start the synchronization? Y starts it", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        Assert.Contains("SYNCHRONIZE", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "new.txt")));
        // The opening key, then the answer, acts.
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "new.txt"))), fixture.Frame());
    }

    [Fact]
    public void A_compare_that_finishes_under_quit_returns_to_the_sync_review_and_enter_starts_nothing()
    {
        if (!Linux()) return;
        using var fixture = SyncFixture("ask-quit");
        // A paused paced copy keeps work active, so F10 asks instead of quitting.
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), new byte[4 * 1024 * 1024]);
        Assert.True(fixture.WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home"); fixture.Key("Down");
        Assert.Contains(">  large.bin", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        // The capturing page takes no key but Esc: F7 waits for the review.
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 MiB/s", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Running", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Paused", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        int jobs = fixture.Session!.Jobs.Count;

        SubfolderCompare(fixture);
        fixture.Key("Enter");
        fixture.Key("F10");
        Assert.True(fixture.WaitUnder(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal),
            frame => frame.Contains("Quit FileCat", StringComparison.Ordinal)), fixture.Session.RenderWorkingPageForTests(80, 24));
        // Enter is Stay on Quit; on the Sync review it only asks.
        fixture.Key("Enter");
        Assert.Contains("SYNCHRONIZE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.NotNull(fixture.Session.OpenQuestionForTests);
        Assert.Equal(jobs, fixture.Session.Jobs.Count);
        Assert.False(File.Exists(Path.Join(fixture.Destination, "new.txt")));
        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Key("F12"); fixture.Key("P");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "large.bin"))), fixture.Frame());
    }

    [Theory]
    [InlineData(250)]
    [InlineData(1000)]
    [InlineData(1500)]
    [InlineData(5000)]
    public void Enter_held_across_the_switch_from_comparing_to_the_sync_review_starts_nothing(int delay)
    {
        if (!Linux()) return;
        using var fixture = SyncFixture("ask-held-compare-" + delay);
        SubfolderCompare(fixture);
        // The Enter that starts the compare is held across the switch and well past it.
        int afterSwitch = 0;
        Hold(fixture, "Enter", delay, 0, () =>
            fixture.Session!.RenderWorkingPageForTests(80, 24).Contains("SYNCHRONIZE", StringComparison.Ordinal) && ++afterSwitch > 60);
        Assert.Equal("Start the synchronization? Y starts it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "new.txt")));
    }

    [Theory]
    [InlineData(250)]
    [InlineData(5000)]
    public void Enter_held_while_help_closes_onto_a_review_starts_nothing(int delay)
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-held-help-" + delay);
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F1");
        // Enter closes Help, and repeats onto the review.
        Hold(fixture, "Enter", delay, 100);
        Assert.Equal("Start the copy? Y starts it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        Assert.Empty(fixture.Journals());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
    }

    [Theory]
    [InlineData(250)]
    [InlineData(1500)]
    public void Enter_pressed_while_the_delete_checks_run_makes_the_review_ask_first(int delay)
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-held-delete-" + delay);
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        // The checks finish on the owner loop, which runs only between frames: this Enter arrives while they run.
        fixture.Key("F8");
        Hold(fixture, "Enter", delay, 100);
        Assert.StartsWith("Move the reviewed items to", fixture.Session!.OpenQuestionForTests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_word_typed_while_the_permanent_delete_checks_run_never_counts()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-word-checks");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        fixture.Type("delete");
        Hold(fixture, "Enter", 250, 100);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        Assert.Empty(fixture.Journals());
        Assert.DoesNotContain("Type delete > delete", fixture.Frame(), StringComparison.Ordinal);
        // Typed now, after the checks, it deletes.
        fixture.Type("delete");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Source, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void Full_names_closed_with_esc_keep_the_typed_word_and_the_review_acts_on_its_own_enter()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-full-names-esc");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        // Shift+F8, the word, then F3 and Esc: the review comes back with its word (M-56), and its Enter deletes.
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for the typed confirmation.", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Type("delete");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        Assert.Contains("FULL NAMES", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("Ready.", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Source, "b.txt"))), fixture.Frame());
        // F8, then F3 and Esc: the review's Enter moves the item to the Trash without a question.
        Assert.True(fixture.WaitFor(frame => !frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        fixture.Key("Escape");
        fixture.Key("Enter");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Trash.Files, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void Enter_closing_full_names_onto_a_review_makes_its_enter_ask_first()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-full-names-enter");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE TO TRASH", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        // Enter closes the names and repeats onto the review (C-01).
        Hold(fixture, "Enter", 250, 20);
        Assert.StartsWith("Move the reviewed items to", fixture.Session!.OpenQuestionForTests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Enter_pressed_during_a_capture_makes_the_copy_review_ask_and_without_it_enter_acts_at_once()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-capture");
        for (int i = 0; i < 100; i++) File.WriteAllText(Path.Join(fixture.Source, $"f{i:000}.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("f000.txt"), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("*", KeyMods.None), "*");
        Assert.True(fixture.WaitFor(frame => frame.Contains("100 marked", StringComparison.Ordinal)), fixture.Frame());

        // Enter during Capturing: the review asks first.
        fixture.Key("F5");
        // The worker can finish before the next frame on a fast host. The first held key still enters Capturing now.
        Assert.Contains("Capturing", fixture.Stack, StringComparison.Ordinal);
        Hold(fixture, "Enter", 250, 100, () => fixture.Frame().Contains("F8 Start", StringComparison.Ordinal));
        for (int i = 0; i < 20; i++) { fixture.Key("Enter"); fixture.Frame(); }
        Assert.Equal("Start the copy? Y starts it, Esc goes back.", fixture.Session.OpenQuestionForTests);
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);

        // No key during Capturing: the person watched the review become ready, and Enter acts at once.
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => Directory.GetFiles(fixture.Destination).Length == 100), fixture.Frame());
    }

    [Fact]
    public void Y_held_during_the_mode_preparation_and_typed_words_only_open_its_question()
    {
        LinuxX64Lanes.Require("Linux permission editing");
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-mode");
        if (!OperatingSystem.IsLinux()) return;
        string path = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(path, "a");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("A");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Size  ", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("M");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Observed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("0644");
        fixture.Key("Enter");
        // Y is the review's submitting key; it arrives while the review is prepared.
        Hold(fixture, "Y", 250, 100, () => fixture.Frame().Contains("REVIEW MODE CHANGE", StringComparison.Ordinal));
        for (int i = 0; i < 20; i++) { fixture.Key("Y"); fixture.Frame(); }
        Assert.Equal("Apply the mode change? Enter applies it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        // A word typed on a page that submits with Y only opens (or keeps) its question, and the question's answer is Enter.
        fixture.Key("Escape");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        fixture.Type("every");
        Assert.NotNull(fixture.Session.OpenQuestionForTests);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => Mode(path).HasFlag(UnixFileMode.OtherRead)), fixture.Frame());
    }

    private static UnixFileMode Mode(string path) => OperatingSystem.IsLinux() ? File.GetUnixFileMode(path) : default;

    [Fact]
    public void The_cleanup_confirmation_keeps_its_action_line_scrolls_and_shows_a_trailing_space_at_60_by_18()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!Linux() || ProcessAuthority.IsElevatedOrRoot)
        {
            if (OperatingSystem.IsLinux()) Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        using var fixture = new TerminalSessionFixture("cleanup-long-paths");
        string[] folders = ["a-folder-whose-name-makes-the-path-long", "another-folder-name-for-more-length", "third"];
        string sourceFolder = Path.Join([fixture.Source, .. folders]), targetFolder = Path.Join([fixture.Destination, .. folders]);
        Directory.CreateDirectory(sourceFolder);
        Directory.CreateDirectory(targetFolder);
        string source = Path.Join(sourceFolder, "a.bin "), artifact = Path.Join(targetFolder, "a.bin ");
        Assert.True(artifact.Length >= 120, artifact.Length.ToString());
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        File.WriteAllBytes(artifact, "A"u8.ToArray());
        fixture.Start();
        using (var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(targetFolder),
            };
            using var journal = JobJournal.Create(fixture.Paths!.Journals,
                new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [source], [artifact]));
            journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
        }
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Named artifacts 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("C");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(60, 18).Contains("Delete incomplete copy artifact?", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(60, 18));
        string page = fixture.Frame(60, 18);
        // The word, its field and the way out stay on the bottom rows (M-59).
        Assert.Contains("Type delete >", page, StringComparison.Ordinal);
        Assert.Contains("Esc Keep it", page, StringComparison.Ordinal);
        // The details scroll; the paths show the name's trailing space as a code point, never as a lost blank.
        var seen = new System.Text.StringBuilder(page);
        for (int i = 0; i < 6; i++) { fixture.Key("PageDown"); seen.Append(fixture.Frame(60, 18)); }
        Assert.Contains(@"a.bin\u{20}", seen.ToString().Replace("\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Type delete >", fixture.Frame(60, 18), StringComparison.Ordinal);
        // The one path that is deleted is quoted as the others are (M-59).
        Assert.Contains("Owned artifact " + TerminalText.PathEvidence(artifact), fixture.Frame(400, 30), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(File.Exists(artifact));
    }

    [Fact]
    public void Keys_held_while_the_cleanup_check_runs_act_on_nothing_and_its_word_is_asked()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!Linux() || ProcessAuthority.IsElevatedOrRoot)
        {
            if (OperatingSystem.IsLinux()) Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        using var fixture = new TerminalSessionFixture("ask-cleanup");
        string source = Path.Join(fixture.Source, "a.bin");
        string artifact = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        File.WriteAllBytes(artifact, "A"u8.ToArray());
        fixture.Start();
        using (var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(fixture.Destination),
            };
            using var journal = JobJournal.Create(fixture.Paths!.Journals,
                new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [source], [artifact]));
            journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
        }
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Named artifacts 1", StringComparison.Ordinal)), fixture.Frame());
        // C starts the check; Enter, the confirmation's key, is held through it. The confirmation asks for its word (M-44),
        // which no held key types: nothing acts, and the field stays empty.
        fixture.Key("C");
        Hold(fixture, "Enter", 250, 100, () => fixture.Frame().Contains("Delete incomplete copy artifact?", StringComparison.Ordinal));
        for (int i = 0; i < 20; i++) { fixture.Key("Enter"); fixture.Frame(); }
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(File.Exists(artifact));
        Assert.Contains("Type delete >", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("Type delete > d", fixture.Frame(), StringComparison.OrdinalIgnoreCase);
        // A bare D, the old key, only types; the word in capitals, then Enter, acts.
        fixture.Key("D");
        fixture.Key("Enter");
        Assert.True(File.Exists(artifact));
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("The reviewed incomplete artifact was removed", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.False(File.Exists(artifact));
    }

    [Fact]
    public void Enter_held_through_a_remote_commit_read_only_opens_its_question()
    {
        if (!Linux()) return;
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("ask-remote-commit");
        var session = fixture.Start();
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
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        using (var handoff = session.TakeHandoff())
        {
            Assert.NotNull(handoff?.EditedPath);
            File.WriteAllText(handoff!.EditedPath!, "edited");
            session.HandoffFinished(handoff, 0);
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        // The Enter that begins the commit review is held through the server read and onto the review.
        Hold(fixture, "Enter", 250, 100, () => fixture.Frame().Contains("Server bytes still match", StringComparison.Ordinal));
        for (int i = 0; i < 20; i++) { fixture.Key("Enter"); fixture.Frame(); }
        Assert.Equal("Commit the edit to the server? Y commits it, Esc goes back.", session.OpenQuestionForTests);
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Keys_in_the_first_250_ms_do_nothing_but_esc_still_goes_back()
    {
        if (!Linux()) return;
        using var fixture = SyncFixture("ask-guard");
        File.WriteAllText(Path.Join(fixture.Source, "second.txt"), "2");
        SubfolderCompare(fixture);
        // The clock stands still until the Sync review shows: the switch happens at Now.
        fixture.FramesAdvanceClock = false;
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        // 100 ms after the switch, Space and Down do nothing.
        fixture.Now += 100;
        string before = fixture.Frame();
        fixture.Session!.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Down");
        Assert.Equal(before, fixture.Frame());
        // Esc within the 250 ms still goes back.
        fixture.Now += 100;
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void A_word_typed_on_the_sync_confirmation_is_cleared_when_help_closes_and_held_enter_runs_nothing()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-sync-word");
        File.WriteAllText(Path.Join(fixture.Destination, "extra.txt"), "extra");
        File.WriteAllText(Path.Join(fixture.Source, "keep.txt"), "keep");
        fixture.Start();
        Assert.True(fixture.WaitListed("keep.txt"), fixture.Frame());
        SubfolderCompare(fixture);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("M");
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MIRROR PERMANENT", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("Type delete >", fixture.Frame(60, 18), StringComparison.Ordinal);
        fixture.Type("delete");
        fixture.Key("F1");
        Hold(fixture, "Enter", 250, 100);
        Assert.True(File.Exists(Path.Join(fixture.Destination, "extra.txt")));
        Assert.Empty(fixture.Journals());
        Assert.DoesNotContain("Type delete > delete", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_confirmation_that_asks_for_its_word_shows_no_ask_first_hint()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!Linux() || ProcessAuthority.IsElevatedOrRoot)
        {
            if (OperatingSystem.IsLinux()) Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        using var fixture = new TerminalSessionFixture("ask-hint-word");
        string source = Path.Join(fixture.Source, "a.bin");
        string artifact = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        File.WriteAllBytes(artifact, "A"u8.ToArray());
        fixture.Start();
        using (var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(fixture.Destination),
            };
            using var journal = JobJournal.Create(fixture.Paths!.Journals,
                new Job(request, LocalizedText.Rendered("Incomplete direct copy"), "device", [source], [artifact]));
            journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
        }
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Named artifacts 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("C");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Delete incomplete copy artifact?", StringComparison.Ordinal)),
            fixture.Frame());
        // Help closes onto the confirmation: its Enter asks for the word delete, never a question, so no hint says that
        // Y confirms (Y only types into the field).
        fixture.Key("F1");
        fixture.Key("Escape");
        string frame = fixture.Frame();
        Assert.Contains("Type delete >", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("Its key asks first here", frame, StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(File.Exists(artifact));
    }

    [Fact]
    public void A_page_in_the_place_of_one_that_asked_first_takes_its_key_as_usual()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-next-page");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        // Help closes onto Bulk rename, which asks first from then on; Esc there gives its place back to the panels.
        fixture.Key("M");
        Assert.Equal("BulkRename", fixture.Stack);
        fixture.Key("F1");
        fixture.Key("Escape");
        Assert.Equal("BulkRename", fixture.Stack);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        // The copy review opened in that place was watched as it became ready: its Enter acts at once.
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("Its key asks first here", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void Leaving_for_the_panels_from_job_details_hands_nothing_on_to_the_next_review()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-leave");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        // A copy whose conflict is skipped leaves an issue that G opens in the panels.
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
        Assert.Equal("Panels", fixture.Stack);
        // The Sync review asks first (its compare started with Enter); G in job details closes it unseen.
        SubfolderCompare(fixture);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("D");
        fixture.Key("I");
        Assert.Equal("SyncReview > Operations > OperationDetail", fixture.Stack);
        fixture.Key("G");
        Assert.Equal("Panels", fixture.Stack);
        Assert.StartsWith("Opened ", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        // A review opened on the panels now asks nothing the Sync review asked.
        int journals = fixture.Journals().Length;
        fixture.Key("End");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to", StringComparison.Ordinal) &&
            !frame.Contains("Checking each item", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Null(fixture.Session.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == journals + 1), fixture.Frame());
    }

    [Fact]
    public void A_review_whose_enter_was_dropped_while_too_small_asks_first_once_the_terminal_grows()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("ask-small");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Frame(50, 15);
        fixture.Key("Enter");
        Assert.Contains("Approval paused", fixture.Frame(50, 15), StringComparison.Ordinal);
        Assert.Contains("F8 Start", fixture.Frame(80, 24), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Equal("Start the copy? Y starts it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        Assert.Empty(fixture.Journals());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
    }
}
