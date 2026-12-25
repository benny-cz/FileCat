using FileCat.Core.Commands;
using FileCat.Core.State;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRemoteEditTests
{
    [Fact]
    public void F4_retains_a_private_copy_until_a_reviewed_job_commits_and_acknowledges_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-commit");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
        string privatePath = OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Server bytes still match", StringComparison.Ordinal)), fixture.Frame());
        // Enter began this commit review and Enter commits it, so it asks first; Y answers (C-01).
        fixture.Key("Enter");
        Assert.Contains("Commit the edit to the server? Y commits it", fixture.Frame(), StringComparison.Ordinal);
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => server.Read("/home/user/a.txt") == "my edited bytes" && fixture.Journals().Length == 1), fixture.Frame());
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Unchanged", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(File.Exists(privatePath));
        Assert.Equal("my edited bytes", File.ReadAllText(privatePath));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
        // The decision is recorded with native edit storage, which Linux ARM64 does not have (it keeps the earlier store).
        if (LinuxX64Lanes.Qualified)
            Assert.Contains("\"editTargetDecision\":\"replace-reviewed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unchanged_server_files_commit_takes_no_typing_and_commits_on_Enter()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-hidden-field");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Server bytes still match", StringComparison.Ordinal)), fixture.Frame());
        // No field is shown for an unchanged server file: a typed y and a paste reach none, and Enter commits (M-73). The
        // field itself is checked, where a frame could not show a hidden field's text (review round 2, #13).
        fixture.Type("y");
        fixture.Session!.OnPaste("pasted");
        Assert.Equal("", fixture.Session.FieldTextForTests);
        fixture.Key("Enter");
        Assert.Contains("Commit the edit to the server? Y commits it", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => server.Read("/home/user/a.txt") == "my edited bytes"), fixture.Frame());
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Session.StatusForTests.StartsWith("Committed and verified",
            StringComparison.Ordinal); }, TimeSpan.FromSeconds(10)), fixture.Session.StatusForTests);
    }

    [Fact]
    public void A_save_copy_and_a_commit_name_a_backslashed_file_with_each_escape_once()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "another file");
        server.File(@"/home/user/a\b.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-once");
        Directory.CreateDirectory(Path.Join(fixture.Destination, @"lo\cal"));
        var session = fixture.Start();
        // TARGET in dst/lo\cal, where Save copy writes.
        Assert.True(fixture.WaitFor(frame => frame.Contains("cal/", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("[1:lo", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        // a\b.txt, after a.txt: the name holds a backslash.
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        // Save copy's outcome, on the page: its path as PathEvidence writes it, escaped once (H-17).
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Saved a separate copy", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(File.Exists(Path.Join(fixture.Destination, @"lo\cal", @"a\b.txt")));
        string saved = fixture.Frame(220, 24);
        Assert.Contains(@"lo\\cal/a\\b.txt""", saved, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\\\", saved, StringComparison.Ordinal);
        // The commit's outcome, on the status: the file's name as NameEvidence writes it, escaped once.
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Server bytes still match", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        fixture.Key("Y");
        Assert.True(fixture.WaitIdle(() => server.Read(@"/home/user/a\b.txt") == "my edited bytes"), fixture.Frame());
        Assert.True(SpinWait.SpinUntil(() =>
        {
            fixture.Frame();
            return session.StatusForTests.StartsWith("Committed and verified", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(10)), session.StatusForTests);
        // Back on the panels the status line shows the outcome, which arrived on its own.
        fixture.Key("Escape");
        string committed = Assert.Single(fixture.Frame(220, 24).Split('\n'),
            row => row.Contains("Committed and verified", StringComparison.Ordinal));
        Assert.Contains(@"Committed and verified ""a\\b.txt""", committed, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\\\", committed, StringComparison.Ordinal);
    }

    [Fact]
    public void Ctrl_J_on_the_edit_page_keeps_the_guard_that_F12_keeps()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-ctrl-j-guard");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PRIVATE SERVER EDIT", StringComparison.Ordinal) &&
            frame.Contains("Enter opens", StringComparison.Ordinal)), fixture.Frame());
        // Help closes onto the page: for 250 ms it takes only Esc, F12 and Ctrl+J alike (C-01; review round 3, L9).
        fixture.FramesAdvanceClock = false;
        fixture.Key("F1");
        fixture.Key("Escape");
        string page = fixture.Stack;
        fixture.Key("F12");
        Assert.Equal(page, fixture.Stack);
        fixture.Session!.OnKey(new KeyChord("J", KeyMods.Ctrl), null);
        Assert.Equal(page, fixture.Stack);
        fixture.Now += 300;
        fixture.Session.OnKey(new KeyChord("J", KeyMods.Ctrl), null);
        Assert.True(fixture.WaitFor(_ => fixture.Stack == "Panels > Operations"), fixture.Stack);
    }

    [Fact]
    public void Ctrl_J_and_Ctrl_Enter_reach_the_edit_page_as_F12_does()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-ctrl-j");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        foreach (var chord in new[] { new KeyChord("J", KeyMods.Ctrl), new KeyChord("Enter", KeyMods.Ctrl) })
        {
            fixture.Key("F4");
            Assert.True(fixture.WaitFor(frame => frame.Contains("PRIVATE SERVER EDIT", StringComparison.Ordinal) &&
                frame.Contains("Enter opens", StringComparison.Ordinal)), fixture.Frame());
            // Operations, as F12 opens it from this page: the edit closes itself first (H-18; core review round 2, #3).
            fixture.Session!.OnKey(chord, null);
            Assert.True(fixture.WaitFor(_ => fixture.Stack == "Panels > Operations"), fixture.Stack);
            fixture.Key("Escape");
            Assert.Equal("Panels", fixture.Stack);
        }
    }

    [Fact]
    public void Save_copy_checks_the_target_folder_and_the_new_name_off_the_loop()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-lane");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        // TARGET's device lane busy, as on a mount that stopped answering (review round 2, #3): F5 waits, the page draws.
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            fixture.Key("F5");
            string waiting = fixture.Frame(200, 24);
            Assert.Contains("Checking " + TerminalText.PathEvidence(fixture.Destination) + "…", waiting, StringComparison.Ordinal);
            Assert.DoesNotContain("New local path", waiting, StringComparison.Ordinal);
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
        string saved = Path.Join(fixture.Destination, "a.txt");
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            fixture.Key("Enter");
            Assert.Contains("Checking " + TerminalText.PathEvidence(saved) + "…", fixture.Frame(200, 24), StringComparison.Ordinal);
            Assert.False(File.Exists(saved));
        }
        Assert.True(fixture.WaitFor(frame => File.Exists(saved) && frame.Contains("Saved a separate copy", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal("my edited bytes", File.ReadAllText(saved));
    }

    [Fact]
    public void Save_copy_answers_fill_the_edit_pages_own_field_and_stale_or_late_ones_save_nothing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-answers");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        string saved = Path.Join(fixture.Destination, "a.txt");
        // F5's TARGET check answers while Help covers the page: the path fills the edit page's own field, never Help's
        // (review round 3, M3).
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            fixture.Key("F5");
            fixture.Key("F1");
        }
        Assert.False(SpinWait.SpinUntil(() => { fixture.Frame(); return session.FieldTextForTests.Length > 0; },
            TimeSpan.FromSeconds(1)), "Help's field took " + session.FieldTextForTests);
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(_ => fixture.Frame(200, 24).Contains("New local path > " + saved,
            StringComparison.Ordinal)), fixture.Frame(200, 24));
        // Enter's check, stale: the path changed before it answered, so nothing is saved and "Checking" goes (L13).
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            fixture.Key("Enter");
            Assert.Contains("Checking " + TerminalText.PathEvidence(saved) + "…", fixture.Frame(200, 24), StringComparison.Ordinal);
            fixture.Type("x");
        }
        Assert.True(fixture.WaitFor(_ => !fixture.Frame(200, 24).Contains("Checking ", StringComparison.Ordinal)), fixture.Frame(200, 24));
        Assert.False(File.Exists(saved));
        // Enter's check, late: past its deadline nothing is saved, and the page says the folder did not answer.
        session.PathCheckDeadline = TimeSpan.FromMilliseconds(300);
        using (HeldLane.Check(session.IoForTests, fixture.Destination))
        {
            fixture.Key("Enter");
            Assert.True(fixture.WaitFor(_ => fixture.Frame(200, 24).Contains(TerminalText.PathEvidence(fixture.Destination) +
                " did not answer; nothing was done.", StringComparison.Ordinal)), fixture.Frame(200, 24));
        }
        session.PathCheckDeadline = TimeSpan.FromSeconds(10);
        Assert.False(File.Exists(saved + "x"));
    }

    [Fact]
    public void Changed_server_bytes_need_an_explicit_overwrite_and_save_copy_never_replaces_a_local_name()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-conflict");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        string privatePath = OpenAndChange(fixture, "my retained work");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        server.File("/home/user/a.txt", "another writer");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type overwrite", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Contains("another writer", server.Read("/home/user/a.txt"), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        fixture.Key("Escape");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string saved = Path.Join(fixture.Destination, "a.txt");
        Assert.True(fixture.WaitFor(frame => File.Exists(saved) && frame.Contains("Saved a separate copy", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("my retained work", File.ReadAllText(saved));
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Choose a new file", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("my retained work", File.ReadAllText(saved));
        fixture.Key("Escape");
        fixture.Key("F8");
        session.OnPaste("DISCARD");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Discarded the private edit", StringComparison.Ordinal)), fixture.Frame());
        Assert.False(File.Exists(privatePath));
        Assert.Equal("another writer", server.Read("/home/user/a.txt"));
    }

    [Fact]
    public void Typed_server_profile_id_survives_restart_and_separates_endpoint_identities()
    {
        var original = new RemoteProfile { Protocol = RemoteProtocols.Sftp, Host = "FILES.Example", Port = 22, User = "user" };
        var same = new RemoteProfile { Protocol = RemoteProtocols.Sftp, Host = "files.example", Port = 22, User = "user" };
        Assert.Equal(TerminalRemoteHost.StableProfileId(original), TerminalRemoteHost.StableProfileId(same));
        Assert.NotEqual(TerminalRemoteHost.StableProfileId(original),
            TerminalRemoteHost.StableProfileId(new RemoteProfile { Protocol = RemoteProtocols.Sftp, Host = "files.example", Port = 22, User = "other" }));
        Assert.NotEqual(TerminalRemoteHost.StableProfileId(original),
            TerminalRemoteHost.StableProfileId(new RemoteProfile { Protocol = RemoteProtocols.FtpExplicitTls, Host = "files.example", Port = 22, User = "user" }));
    }

    [Fact]
    public void Retained_edit_is_listed_and_resumed_after_a_terminal_restart_and_reconnection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-resume");
        var first = fixture.Start();
        first.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        string privatePath = OpenAndChange(fixture, "work after restart");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        var resumed = fixture.Restart();
        resumed.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("E");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RETAINED EDITS", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("PRIVATE SERVER EDIT", StringComparison.Ordinal) &&
            frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("work after restart", File.ReadAllText(privatePath));
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
    }

    [Fact]
    public void A_retained_edit_row_keeps_the_file_name_when_its_location_is_cut()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string folder = "/home/user/" + new string('d', 70);
        var server = new FakeSftpServer();
        server.File(folder + "/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-row-name");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "sftp://user@files.example" + folder + "/");
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "work");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("E");
        Assert.True(fixture.WaitFor(frame => frame.Contains("RETAINED EDITS", StringComparison.Ordinal) &&
            frame.Contains("> server", StringComparison.Ordinal)), fixture.Frame());
        // The name first, then where it lives: at 60 columns the cut takes the end of the location, never the name (L-64).
        string narrow = fixture.Frame(60, 18);
        string row = narrow.Split('\n').FirstOrDefault(line => line.StartsWith("> server", StringComparison.Ordinal)) ??
            throw new Xunit.Sdk.XunitException(narrow);
        Assert.StartsWith("> server   a.txt  on ", row, StringComparison.Ordinal);
        Assert.EndsWith("...", row.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void Server_name_changed_to_a_link_refuses_commit_review_and_keeps_private_bytes()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-link");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        string privatePath = OpenAndChange(fixture, "my private bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        server.File("/home/user/other.txt", "other target");
        server.Link("/home/user/a.txt", "/home/user/other.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("now a link", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Equal("other target", server.Read("/home/user/other.txt"));
        Assert.Equal("my private bytes", File.ReadAllText(privatePath));
    }

    [Fact]
    public void F4_refuses_a_selected_server_file_changed_after_its_panel_listing()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "listed baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-stale-source");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        server.File("/home/user/a.txt", "different replacement bytes");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since its listing", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Equal("different replacement bytes", server.Read("/home/user/a.txt"));
    }

    [Fact]
    public void Missing_server_name_requires_CREATE_before_the_private_edit_can_be_published()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-create");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "recreated work");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        lock (server.Lock) server.Lookup("/home/user", true)!.Children.Remove("a.txt");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type create", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.False(server.Exists("/home/user/a.txt"));
        Assert.Empty(fixture.Journals());
        session.OnPaste("CREATE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => server.Exists("/home/user/a.txt") && fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal("recreated work", server.Read("/home/user/a.txt"));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Unchanged", StringComparison.Ordinal)), fixture.Frame());
        if (LinuxX64Lanes.Qualified)
            Assert.Contains("\"editTargetDecision\":\"recreate-missing\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    internal static string OpenAndChange(TerminalSessionFixture fixture, string changed)
    {
        fixture.Key("Enter");
        using var handoff = fixture.Session!.TakeHandoff();
        Assert.NotNull(handoff);
        Assert.NotNull(handoff.EditedPath);
        Assert.Equal("server baseline", File.ReadAllText(handoff.EditedPath));
        File.WriteAllText(handoff.EditedPath, changed);
        fixture.Session.HandoffFinished(handoff, 0);
        return handoff.EditedPath;
    }

    internal static void Connect(TerminalSessionFixture fixture, string location = "sftp://user@files.example/")
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(location);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
            frame.Contains("Remote password", StringComparison.Ordinal) ||
            fixture.Session!.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
        if (fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal) ||
            fixture.Session!.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)) &&
            fixture.Frame().Contains("Remote password", StringComparison.Ordinal))
        {
            fixture.Session.OnPaste("secret");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
    }
}
