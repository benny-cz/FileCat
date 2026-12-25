using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The page-actions menu (Ctrl+G, H-14): the key chosen there is the person's own, so it reaches its page at once, with the
/// page's readiness checks and typed words, and no 250 ms guard or question of its own (C-01).
/// </summary>
public sealed class TerminalPageActionsTests
{
    /// <summary>File operations whose replace deletes the old file, as the reviewed replace does on a local Windows drive.</summary>
    private sealed class ReplacingFileOperations : UnixFileOperations
    {
        public override bool CanReplaceReviewed(string destination) => true;
    }

    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    private static TerminalSessionFixture CopyReview(string name)
    {
        var fixture = new TerminalSessionFixture(name);
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        return fixture;
    }

    /// <summary>Open Ctrl+G and choose the entry that typing <paramref name="filter"/> picks first.</summary>
    private static void Choose(TerminalSessionFixture fixture, string filter)
    {
        fixture.Key("G", KeyMods.Ctrl);
        Assert.Contains("PAGE / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type(filter);
        Assert.Contains("> ", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
    }

    [Fact]
    public void Queue_chosen_on_the_copy_review_queues_the_job_at_once()
    {
        if (!Linux()) return;
        using var fixture = CopyReview("page-actions-queue");
        Choose(fixture, "Queue");
        // Nothing asked, nothing swallowed: the job is accepted by the key itself.
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.Single(fixture.Session.Jobs);
        Assert.DoesNotContain("Its key asks first here", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void A_mode_key_chosen_in_the_menu_acts_and_esc_out_of_the_menu_leaves_the_review_as_it_was()
    {
        if (!Linux()) return;
        using var fixture = CopyReview("page-actions-esc");
        bool native = fixture.Frame(120, 40).Contains("Verification native", StringComparison.Ordinal);
        Choose(fixture, "Verification");
        Assert.DoesNotContain("PAGE / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains(native ? "Verification read back" : "Verification native", fixture.Frame(120, 40), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        // Esc out of the menu: the review's Enter still starts the copy at once.
        fixture.Key("G", KeyMods.Ctrl);
        Assert.Contains("PAGE / ACTIONS", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Contains("F8 Start", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("Its key asks first here", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Null(fixture.Session!.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => File.Exists(Path.Join(fixture.Destination, "a.txt"))), fixture.Frame());
    }

    [Fact]
    public void Start_chosen_on_the_server_transfer_review_keeps_the_typed_replace()
    {
        if (!Linux()) return;
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server bytes");
        using var fixture = new TerminalSessionFixture("page-actions-word");
        File.WriteAllText(Path.Join(fixture.Destination, "a.txt"), "local bytes");
        var session = fixture.Start((_, providers) => JobManager.WithUnixPermissions(
            new ReplacingFileOperations { TrashFor = _ => fixture.Trash }, providers, fixture.Paths!.Journals,
            fixture.Paths.MutationOwner));
        session.RegisterRemoteForTests(new FakeConnector(server));
        ConnectSftp(fixture, "a.txt");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < 3; i++) fixture.Key("F2");
        Assert.Contains("Conflict F2: Replace", fixture.Frame(100, 30), StringComparison.Ordinal);
        fixture.Type("replace");
        Choose(fixture, "Start");
        // The word typed before the menu still counts: the transfer starts.
        Assert.Null(session.OpenQuestionForTests);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
    }

    [Fact]
    public void Operations_chosen_on_a_remote_edit_closes_the_edit_first_as_its_own_f12_does()
    {
        if (!Linux()) return;
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("page-actions-remote-f12");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        ConnectSftp(fixture, "a.txt");
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("RemoteEdit", fixture.Stack);
        // H-18: remote and archive edits close themselves before Operations opens, from the menu as from F12.
        Choose(fixture, "Operations");
        Assert.Equal("Panels > Operations", fixture.Stack);
    }

    [Fact]
    public void The_menu_lists_only_the_keys_the_review_takes()
    {
        if (!Linux()) return;
        using var fixture = CopyReview("page-actions-list");
        string MenuOf()
        {
            fixture.Key("G", KeyMods.Ctrl);
            string menu = fixture.Frame(100, 40);
            Assert.Contains("PAGE / ACTIONS", menu, StringComparison.Ordinal);
            fixture.Key("Escape");
            return menu;
        }
        string copy = MenuOf();
        Assert.Contains("Destination mode", copy, StringComparison.Ordinal);
        Assert.Contains("Verification after copying", copy, StringComparison.Ordinal);
        // F5 acts only on a copy out of a result set.
        Assert.DoesNotContain("Result folders", copy, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Equal("Panels", fixture.Stack);
        // A move takes no verification or rate limit.
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("F8 Start", StringComparison.Ordinal)), fixture.Frame());
        string move = MenuOf();
        Assert.Contains("Destination mode", move, StringComparison.Ordinal);
        Assert.DoesNotContain("Verification", move, StringComparison.Ordinal);
        Assert.DoesNotContain("Rate limit", move, StringComparison.Ordinal);
        fixture.Key("Escape");
        // A rename edits one name in place: no destination modes, hidden marks or root mappings.
        fixture.Key("F2");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Rename one item", StringComparison.Ordinal)), fixture.Frame());
        string rename = MenuOf();
        Assert.DoesNotContain("Destination mode", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("exact name typed", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden marks", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("mapping", rename, StringComparison.Ordinal);
        Assert.Contains("Start", rename, StringComparison.Ordinal);
    }

    /// <summary>Opens the fake server in the active panel, answering its host key and password questions.</summary>
    private static void ConnectSftp(TerminalSessionFixture fixture, string expected)
    {
        var session = fixture.Session!;
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
            frame.Contains("Remote password", StringComparison.Ordinal) ||
            session.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
        if (fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal) ||
                session.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)) &&
            fixture.Frame().Contains("Remote password", StringComparison.Ordinal))
        {
            session.OnPaste("secret");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)),
            fixture.Frame());
    }
}
