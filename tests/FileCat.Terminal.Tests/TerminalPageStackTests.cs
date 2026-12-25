using System.Collections.Concurrent;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The page stack (H-07 and its family: H-09, M-38, M-41, M-42, M-58): overlays nest over the page they were opened
/// from, a page's background result applies while Help or Operations covers it, nothing a completion does changes the
/// page on screen, and closing an overlay shows the page as it now is.
/// </summary>
public sealed class TerminalPageStackTests
{
    private static bool Help(string frame) => frame.Contains("KEY ATLAS", StringComparison.Ordinal);

    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    /// <summary>Cover a load with Help before any of its results can apply, let it finish under Help, then close Help.</summary>
    private static void LoadUnderHelp(TerminalSessionFixture fixture, Func<string, bool> loaded)
    {
        fixture.Key("F1");
        Assert.True(fixture.WaitUnder(loaded, Help), fixture.Session!.RenderWorkingPageForTests(80, 24));
        Assert.True(Help(fixture.Frame()), fixture.Frame());
        fixture.Key("Escape");
        Assert.True(loaded(fixture.Frame()), fixture.Frame());
    }

    [Fact]
    public void A_copy_capture_finishes_under_help_and_its_review_is_shown_when_help_closes()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-capture");
        for (int i = 0; i < 70; i++) File.WriteAllText(Path.Join(fixture.Source, $"f{i:00}.txt"), "x");
        fixture.Start();
        Assert.True(fixture.WaitListed("f00.txt"), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("*", KeyMods.None), "*");
        Assert.True(fixture.WaitFor(frame => frame.Contains("70 marked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        LoadUnderHelp(fixture, frame => frame.Contains("F8 Start", StringComparison.Ordinal));
        Assert.Equal("Review", fixture.Stack);
        Assert.Empty(fixture.Journals());
        // Help closed onto the review, so its submitting key asks first, and only Y answers (C-01).
        fixture.Key("Enter");
        Assert.Equal("Start the copy? Y starts it, Esc goes back.", fixture.Session!.OpenQuestionForTests);
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => Directory.GetFiles(fixture.Destination).Length == 70), fixture.Frame());
    }

    [Fact]
    public void Delete_checks_finish_under_help_and_the_review_shows_their_result()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-delete");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        LoadUnderHelp(fixture, frame => frame.Contains("Enter Move to", StringComparison.Ordinal) &&
            !frame.Contains("Checking each item", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        fixture.Key("Enter");
        Assert.StartsWith("Move the reviewed items to", fixture.Session!.OpenQuestionForTests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => !File.Exists(Path.Join(fixture.Source, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void Properties_viewer_and_permission_reads_land_under_help()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-reads");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "first line of a.txt");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");

        fixture.Key("A");
        LoadUnderHelp(fixture, frame => frame.Contains("Size  ", StringComparison.Ordinal));
        // The mode review's read of the current mode, then its preparation, each under Help (Linux permission editing is
        // qualified for x64 only; the Properties and viewer reads below hold on every Linux).
        if (LinuxX64Lanes.Qualified)
        {
            fixture.Key("M");
            LoadUnderHelp(fixture, frame => frame.Contains("Observed", StringComparison.Ordinal));
            fixture.Type("0600");
            fixture.Key("Enter");
            LoadUnderHelp(fixture, frame => frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal));
            // Esc goes back one level (M-56): to the mode field, read again with the mode typed, then to Properties.
            fixture.Key("Escape");
            Assert.True(fixture.WaitFor(frame => frame.Contains("New octal mode > 0600", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("Escape");
            Assert.True(fixture.WaitFor(frame => !frame.Contains("REVIEW MODE CHANGE", StringComparison.Ordinal)), fixture.Frame());
        }
        while (fixture.Stack != "Panels" && fixture.Frame().Contains("=^.^=", StringComparison.Ordinal) &&
               !fixture.Frame().Contains("a.txt", StringComparison.Ordinal))
            fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);

        fixture.Key("F3");
        LoadUnderHelp(fixture, frame => frame.Contains("first line of a.txt", StringComparison.Ordinal));
        Assert.Equal("Viewer", fixture.Stack);
    }

    [Fact]
    public void Compare_finished_under_help_reports_what_happened_and_never_a_cancel()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-compare");
        File.WriteAllText(Path.Join(fixture.Source, "left.txt"), "l");
        File.WriteAllText(Path.Join(fixture.Destination, "right.txt"), "r");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("left.txt", StringComparison.Ordinal) &&
            frame.Contains("right.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("F1");
        Assert.True(fixture.WaitUnder(frame => frame.Contains("Compare finished: 2 differences marked", StringComparison.Ordinal), Help),
            fixture.Session.RenderWorkingPageForTests(80, 24));
        fixture.Key("Escape");
        string frame = fixture.Frame();
        Assert.Contains("Compare finished: 2 differences marked", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("canceled", frame, StringComparison.Ordinal);
        Assert.Equal("Panels", fixture.Stack);
    }

    [Fact]
    public void Key_capture_nests_over_help_and_each_escape_unwinds_one_level_to_the_completed_page()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-nested");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        fixture.Key("F1");
        fixture.Key("K");
        Assert.Equal("DeleteReview > Help > KeyCapture", fixture.Stack);
        Assert.True(fixture.WaitUnder(frame => frame.Contains("Enter Move to", StringComparison.Ordinal),
            frame => frame.Contains("KEY CAPTURE", StringComparison.Ordinal)));
        fixture.Key("Escape");
        Assert.Contains("KEY CAPTURE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.True(Help(fixture.Frame()), fixture.Frame());
        fixture.Key("Escape");
        Assert.Contains("Enter Move to", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("DeleteReview", fixture.Stack);
    }

    [Fact]
    public void Operations_over_a_review_returns_to_it_as_it_was_through_job_details()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-operations");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        // A finished job for Operations to list.
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "b.txt"))), fixture.Frame());

        // A review with an edited destination, then Operations over it.
        fixture.Key("Up");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnPaste("/sub");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("dst/sub", StringComparison.Ordinal) &&
            frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        string review = fixture.Frame();
        fixture.Key("F12");
        Assert.Equal("Review > Operations", fixture.Stack);
        Assert.Contains("=^.^=  Operations", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("D");
        Assert.Equal("Review > Operations > OperationDetail", fixture.Stack);
        fixture.Key("Escape");
        Assert.Equal("Review > Operations", fixture.Stack);
        fixture.Key("Escape");
        Assert.Equal("Review", fixture.Stack);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        // The review as it was: its destination, mode and plan; only the note that its key now asks first is added.
        static string WithoutNote(string frame) => string.Join('\n', frame.Split('\n')
            .Where(row => !row.StartsWith("Its key asks first", StringComparison.Ordinal)).Select(row => row.TrimEnd())
            .Where(row => row.Length > 0));
        Assert.Contains("Its key asks first here", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal(WithoutNote(review), WithoutNote(fixture.Frame()));
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
    }

    [Fact]
    public void G_in_job_details_closes_the_pages_below_or_refuses_while_one_holds_a_typed_word()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-leave");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        // A copy onto an existing name, replaced, leaves a note that names the kept previous version (G goes there).
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        // Skip leaves an issue naming the target's a.txt, which G opens in the panels.
        fixture.Key("S");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        Assert.Equal("Panels > Operations", fixture.Stack);
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
        fixture.Key("Escape");

        // A permanent delete review with its word half typed: G refuses, naming it, and nothing closes.
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("DELETE PERMANENTLY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("del");
        fixture.Key("F12");
        fixture.Key("D");
        fixture.Key("I");
        Assert.Equal("DeleteReview > Operations > OperationDetail", fixture.Stack);
        fixture.Key("G");
        Assert.Equal("DeleteReview > Operations > OperationDetail", fixture.Stack);
        Assert.Contains("A review with a typed confirmation is still open", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("DeleteReview", fixture.Stack);
        // Operations closed onto it: a word typed before never counts, so the field is empty again (C-01).
        Assert.DoesNotContain("Type delete > del", fixture.Frame(), StringComparison.Ordinal);

        // Without a typed word, G closes the review through its own close logic and opens the issue's folder.
        fixture.Key("Escape");
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Enter Move to", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F12");
        fixture.Key("D");
        fixture.Key("I");
        fixture.Key("G");
        Assert.Equal("Panels", fixture.Stack);
        Assert.StartsWith("Opened ", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Join(fixture.Source, "a.txt")));
    }

    [Fact]
    public void G_closes_find_checksums_disk_usage_and_a_clean_hex_editor_but_not_unsaved_bytes()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-leave-pages");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        // A copy whose conflict is skipped leaves an issue naming the target's a.txt, which G opens in the panels.
        fixture.Key("End");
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
        // Each page closes through its own close logic, as its Esc does, and G opens the issue's folder.
        void LeaveFrom(string page)
        {
            Assert.Equal(page, fixture.Stack);
            fixture.Key("F12");
            fixture.Key("D");
            fixture.Key("I");
            Assert.Equal(page + " > Operations > OperationDetail", fixture.Stack);
            fixture.Key("G");
            Assert.Equal("Panels", fixture.Stack);
            Assert.StartsWith("Opened ", fixture.Session!.StatusForTests, StringComparison.Ordinal);
            Assert.True(fixture.WaitFor(frame => fixture.Session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)),
                fixture.Frame());
            fixture.Key("End");
        }
        fixture.Key("H");
        Assert.True(fixture.WaitFor(frame => frame.Contains("CHECKSUMS", StringComparison.Ordinal)), fixture.Frame());
        LeaveFrom("Checksums");
        fixture.Key("F");
        Assert.True(fixture.WaitFor(frame => frame.Contains("FIND FILES", StringComparison.Ordinal)), fixture.Frame());
        LeaveFrom("SearchForm");
        fixture.Key("D");
        Assert.True(fixture.WaitFor(frame => frame.Contains("DISK USAGE", StringComparison.Ordinal)), fixture.Frame());
        LeaveFrom("DiskUsage");
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        LeaveFrom("HexEdit");
        // Staged bytes are closed only by the editor's own exit review: G refuses and names the editor.
        fixture.Key("X");
        Assert.True(fixture.WaitFor(frame => frame.Contains("HEX PATCH / LOCAL", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("E"); fixture.Type("ff"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("→ FF", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("HexEdit", fixture.Stack);
        fixture.Key("F12");
        fixture.Key("D");
        fixture.Key("I");
        fixture.Key("G");
        Assert.Equal("HexEdit > Operations > OperationDetail", fixture.Stack);
        Assert.StartsWith("The hex editor is still open", fixture.Session!.StatusForTests, StringComparison.Ordinal);
        Assert.Equal("source", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
    }

    [Fact]
    public void G_names_a_read_only_inspection_page_as_what_it_is()
    {
        // "A review is still open" named pages that review nothing (core review round 2, #14).
        foreach (var (page, name) in new[] { ("PosixAclInspect", "The ACL page"), ("DarwinAclInspect", "The ACL page"),
            ("PermissionInspect", "The permissions page"), ("RegistryEvidence", "The Registry evidence page") })
            Assert.Equal(name + " is still open.", LocalTerminalSession.PageNameForTests(page).ToString());
    }

    [Fact]
    public void D_on_another_job_says_its_details_are_open_and_D_on_the_same_job_returns_to_them()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-details");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "b");
        fixture.Start();
        Assert.True(fixture.WaitListed("b.txt"), fixture.Frame());
        // Two finished copies: a.txt's job, then b.txt's.
        foreach (string name in new[] { "a.txt", "b.txt" })
        {
            fixture.Key(name == "a.txt" ? "Home" : "End");
            if (name == "a.txt") fixture.Key("Down");
            fixture.Key("F5");
            Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("F8");
            Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, name))), fixture.Frame());
        }
        Assert.Equal(2, fixture.Session!.Jobs.Count);
        // The first job's details, then a second Operations over them.
        fixture.Key("F12");
        fixture.Key("Home");
        fixture.Key("D");
        Assert.Equal("Panels > Operations > OperationDetail", fixture.Stack);
        string first = fixture.Frame();
        fixture.Key("F12");
        Assert.Equal("Panels > Operations > OperationDetail > Operations", fixture.Stack);
        // D on the other job names the open details and opens nothing.
        fixture.Key("End");
        fixture.Key("D");
        Assert.Equal("Panels > Operations > OperationDetail > Operations", fixture.Stack);
        Assert.Equal("Another job's details are open. Press Esc there, then choose this one.", fixture.Session.StatusForTests);
        // D on the job whose details are open returns to them as they were.
        fixture.Key("Home");
        fixture.Key("D");
        Assert.Equal("Panels > Operations > OperationDetail", fixture.Stack);
        Assert.Equal(first, fixture.Frame());
    }

    [Fact]
    public void Enter_on_a_decision_already_open_returns_to_it_and_one_decision_page_stays_live()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-decision");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "target");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Waiting for your decision", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        fixture.Key("F12");
        Assert.Equal("Panels > Operations > Decision > Operations", fixture.Stack);
        fixture.Key("Enter");
        Assert.Equal("Panels > Operations > Decision", fixture.Stack);
        Assert.Equal(1, fixture.Stack.Split(" > ").Count(page => page == "Decision"));
        fixture.Key("C");
        Assert.True(fixture.WaitIdle(() => true), fixture.Frame());
        Assert.Equal("target", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
    }

    [Fact]
    public void Help_and_a_second_operations_over_the_interrupted_page_keep_its_state()
    {
        if (!Linux()) return;
        using var fixture = new TerminalSessionFixture("stack-interrupted");
        string first = Path.Join(fixture.Source, "a.bin");
        File.WriteAllBytes(first, [0x41]);
        fixture.Start();
        // Five interrupted copy journals, so job 4 of 5 can be chosen.
        for (int i = 0; i < 5; i++)
        {
            string created = Directory.CreateDirectory(Path.Join(fixture.Destination, $"job{i}")).FullName;
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(created)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(first, EntryKind.File)],
                Destination = Location.FileSystem(fixture.Destination),
                ExpectedDestinationPath = DestinationPathReview.Capture(fixture.Destination, new PortableFileOperations(), () => { }),
            };
            using var journal = JobJournal.Create(fixture.Paths!.Journals,
                new Job(request, LocalizedText.Rendered($"Interrupted copy {i}"), "device", [first], [Path.Join(created, "a.bin")]));
            journal.CopyDestinationDirectoryCreated(created, identity);
            Thread.Sleep(20);
        }
        fixture.Key("F12");
        fixture.Key("I");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(80, 40).Contains("1/5", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
            fixture.Frame(80, 40));
        fixture.Key("Right"); fixture.Key("Right"); fixture.Key("Right");
        fixture.Key("PageDown");
        string before = fixture.Frame(80, 40);
        Assert.Contains("4/5", before, StringComparison.Ordinal);

        fixture.Key("F1");
        Assert.True(Help(fixture.Frame()), fixture.Frame());
        fixture.Key("Escape");
        Assert.Equal(before, fixture.Frame(80, 40));

        fixture.Key("F12");
        Assert.Equal("Panels > Operations > Interrupted > Operations", fixture.Stack);
        fixture.Key("I");
        Assert.Equal("Panels > Operations > Interrupted", fixture.Stack);
        Assert.Equal(before, fixture.Frame(80, 40));
    }

    [Fact]
    public void Quit_stay_returns_to_the_cleanup_confirmation_and_its_admission_lasts_until_that_page_closes()
    {
        LinuxX64Lanes.Require("Reviewed cleanup of an interrupted copy");
        if (!Linux() || ProcessAuthority.IsElevatedOrRoot)
        {
            if (OperatingSystem.IsLinux()) Assert.Skip("The private cleanup fixture requires an ordinary Linux account.");
            return;
        }
        using var fixture = new TerminalSessionFixture("stack-quit");
        string source = Path.Join(fixture.Source, "a.bin");
        string artifact = Path.Join(fixture.Destination, "a.bin");
        File.WriteAllBytes(source, "A\0a"u8.ToArray());
        File.WriteAllBytes(artifact, "A"u8.ToArray());
        // A paced copy paused in Operations keeps work active, so F10 asks instead of quitting.
        byte[] large = new byte[4 * 1024 * 1024];
        File.WriteAllBytes(Path.Join(fixture.Source, "large.bin"), large);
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
        Assert.True(fixture.WaitFor(frame => frame.Contains("large.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Home");
        fixture.Key("Down");
        fixture.Key("Down");
        Assert.Contains("large.bin", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        // The capturing page takes no key but Esc: F7 waits for the review.
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal) &&
            frame.Contains("1 MiB/s", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F8");
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Running", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Paused", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("I");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Named artifacts 1", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("C");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Delete incomplete copy artifact?", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("F10");
        Assert.Contains("Quit FileCat", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("Panels > Operations > CleanupConfirm > Quit", fixture.Stack);
        fixture.Key("Escape");
        Assert.Contains("Delete incomplete copy artifact?", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(File.Exists(artifact));

        // Stay kept the confirmation's admission: delete, typed, then Enter, still acts on it (a released admission would do
        // nothing). The word is the one rule for deleting without a recoverable copy (M-44); a bare D only types a letter.
        fixture.Key("D");
        fixture.Key("Enter");
        Assert.True(File.Exists(artifact));
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type("delete");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("The reviewed incomplete artifact was removed", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.False(File.Exists(artifact));
        Assert.Equal("A\0a"u8.ToArray(), File.ReadAllBytes(source));
        fixture.Key("Escape");
        fixture.Key("P");
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "large.bin"))), fixture.Frame());
    }

    [Fact]
    public void A_remote_edit_discard_finished_under_help_returns_to_the_panels_with_its_outcome()
    {
        if (!Linux()) return;
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("stack-discard");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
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
        fixture.Key("F8");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type discard", StringComparison.Ordinal)), fixture.Frame());
        session.OnPaste("discard");
        fixture.Key("Enter");
        fixture.Key("F1");
        Assert.True(fixture.WaitUnder(frame => frame.Contains("Discarded the private edit", StringComparison.Ordinal), Help),
            fixture.Session!.RenderWorkingPageForTests(80, 24));
        fixture.Key("Escape");
        Assert.Contains("Discarded the private edit", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("Panels", fixture.Stack);
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
    }
}
