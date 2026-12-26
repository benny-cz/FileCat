using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRemoteTransferTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public void Collected_server_reference_F5_reopens_the_original_before_remote_review(bool changed, bool panel, bool mark)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "download bytes");
        using var fixture = new TerminalSessionFixture("remote-set-copy");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("WORKING SETS", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        if (panel)
        {
            fixture.Key("P");
            Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt", StringComparison.Ordinal) &&
                frame.Contains("Working set opened", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
            if (mark)
            {
                fixture.Key("Space");
                Assert.Contains("1 marked", fixture.Frame(), StringComparison.Ordinal);
            }
        }
        if (changed) server.File("/home/user/a.txt", "changed source bytes after collection");
        fixture.Key("F5");
        if (changed)
        {
            Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was collected", StringComparison.Ordinal)),
                fixture.Frame());
            Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
            Assert.Empty(fixture.Journals());
            Assert.Equal("changed source bytes after collection", server.Read("/home/user/a.txt"));
            return;
        }
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "a.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(target)), fixture.Frame());
        Assert.Equal("download bytes", File.ReadAllText(target));
        Assert.Equal("download bytes", server.Read("/home/user/a.txt"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Collected_server_reference_survives_restart_and_requires_a_reconnected_profile()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "persisted server bytes");
        using var fixture = new TerminalSessionFixture("remote-set-restart");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);

        fixture.Restart();
        fixture.Key("W"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.Contains("connected server reference", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());

        fixture.Key("Escape"); fixture.Key("Escape");
        fixture.Session!.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("W"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "a.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(target)), fixture.Frame());
        Assert.Equal("persisted server bytes", File.ReadAllText(target));
        Assert.Equal("persisted server bytes", server.Read("/home/user/a.txt"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_local_to_server_F5_copies_selected_bytes_and_finishes_a_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/marker.txt", "existing");
        using var fixture = new TerminalSessionFixture("remote-upload");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "upload bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "marker.txt");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.Contains("COPY / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => server.Exists("/home/user/a.txt")), fixture.Frame());
        Assert.Equal("upload bytes", server.Read("/home/user/a.txt"));
        Assert.Single(fixture.Journals());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void Local_to_server_F5_defaults_to_all_marks_and_F4_can_exclude_hidden_ones(bool excludeHidden, int expectedRoots)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/marker.txt", "existing");
        using var fixture = new TerminalSessionFixture("remote-hidden-upload");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "alpha");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "beta");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab"); Connect(fixture, "marker.txt"); fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("b.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        session.OnKey(new KeyChord("/", KeyMods.None), "/");
        fixture.Type("a.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt 1/2", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("2 roots", StringComparison.Ordinal) &&
            frame.Contains("1 hidden by filter included", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        if (excludeHidden)
        {
            fixture.Key("F4");
            Assert.True(fixture.WaitFor(frame => frame.Contains("1 hidden by filter excluded", StringComparison.Ordinal) &&
                frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        }
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(expectedRoots, Assert.Single(session.Jobs).Request.Sources.Count);
        Assert.Equal("alpha", server.Read("/home/user/a.txt"));
        Assert.Equal(!excludeHidden, server.Exists("/home/user/b.txt"));
        if (!excludeHidden) Assert.Equal("beta", server.Read("/home/user/b.txt"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Local_to_server_F4_recaptures_visible_scope_after_a_hidden_link_refusal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/marker.txt", "existing");
        using var fixture = new TerminalSessionFixture("remote-hidden-link");
        string source = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(source, "alpha");
        File.CreateSymbolicLink(Path.Join(fixture.Source, "z-link"), source);
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab"); Connect(fixture, "marker.txt"); fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("z-link", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        session.OnKey(new KeyChord("/", KeyMods.None), "/"); fixture.Type("a.txt"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("a.txt 1/2", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.Contains("link or unsupported item is selected", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("1 root ", StringComparison.Ordinal) &&
            frame.Contains("1 hidden by filter excluded", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal("a.txt", Assert.Single(Assert.Single(session.Jobs).Request.Sources).Name);
        Assert.Equal("alpha", server.Read("/home/user/a.txt"));
        Assert.False(server.Exists("/home/user/z-link"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(Assert.Single(fixture.Journals())),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_server_to_local_F5_copies_selected_bytes_and_finishes_a_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "download bytes");
        using var fixture = new TerminalSessionFixture("remote-download");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.Contains("COPY / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        string target = Path.Join(fixture.Destination, "a.txt");
        Assert.True(fixture.WaitIdle(() => File.Exists(target)), fixture.Frame());
        Assert.Equal("download bytes", File.ReadAllText(target));
        Assert.Single(fixture.Journals());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_local_source_changed_before_upload_is_refused_without_a_server_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/marker.txt", "existing");
        using var fixture = new TerminalSessionFixture("remote-upload-stale");
        string source = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(source, "reviewed bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "marker.txt");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        File.WriteAllText(source, "a different source version");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(server.Exists("/home/user/a.txt"));
        string journal = File.ReadAllText(fixture.Journals()[0]);
        Assert.Contains("\"state\":\"Failed\"", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("\"outcome\":\"Committed\"", journal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "old bytes", "CompletedWithIssues")]
    [InlineData(3, "new bytes", "Completed")]
    public void Reviewed_conflict_policy_controls_server_bytes_and_journal(int f2Presses, string expected, string state)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "old bytes");
        using var fixture = new TerminalSessionFixture("remote-conflict");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "new bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < f2Presses; i++) fixture.Key("F2");
        Assert.Contains(f2Presses == 1 ? "Conflict F2: Skip" : "Conflict F2: Replace", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(expected, server.Read("/home/user/a.txt"));
        Assert.Contains($"\"state\":\"{state}\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_server_source_changed_before_download_is_refused_without_a_local_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "reviewed bytes");
        using var fixture = new TerminalSessionFixture("remote-download-stale");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        server.File("/home/user/a.txt", "a different source version");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(File.Exists(Path.Join(fixture.Destination, "a.txt")));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_server_destination_replaced_by_a_link_is_refused_without_following_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.Dir("/home/user/dst");
        server.Dir("/home/user/other");
        using var fixture = new TerminalSessionFixture("remote-linked-destination");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "upload bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        server.Link("/home/user/dst", "/home/user/other");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(server.Exists("/home/user/other/a.txt"));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reviewed_server_to_server_F5_copies_into_the_second_panel_folder(bool collected)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server source bytes");
        server.Dir("/home/user/dst");
        using var fixture = new TerminalSessionFixture("remote-server-copy");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        if (collected)
        {
            fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
            fixture.Key("F7"); fixture.Key("Enter");
            Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        }
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => server.Exists("/home/user/dst/a.txt"));
        Assert.True(fixture.WaitIdle(() => server.Exists("/home/user/dst/a.txt")), fixture.Frame());
        Assert.Equal("server source bytes", server.Read("/home/user/dst/a.txt"));
        Assert.Equal("server source bytes", server.Read("/home/user/a.txt"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Cancel_in_operations_keeps_the_local_source_and_no_published_server_file()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/marker.txt", "existing");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        server.DuringUpload = () => { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); };
        using var fixture = new TerminalSessionFixture("remote-upload-cancel");
        string source = Path.Join(fixture.Source, "a.bin");
        byte[] bytes = new byte[2 * 1024 * 1024];
        new Random(47).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "marker.txt");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.bin", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            fixture.Key("Enter");
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), fixture.Frame());
            fixture.Key("F12");
            fixture.Key("C");
        }
        finally { release.Set(); }
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.False(server.Exists("/home/user/a.bin"));
        Assert.DoesNotContain(server.Lookup("/home/user", true)!.Children.Keys,
            name => name.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
        Assert.Contains("\"state\":\"Canceled\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_same_server_F6_moves_the_selected_entry_with_a_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "moved bytes");
        server.Dir("/home/user/dst");
        using var fixture = new TerminalSessionFixture("remote-server-move");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F6");
        Assert.Contains("MOVE / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("existing destination names are refused", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. The server will move", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => server.Exists("/home/user/dst/a.txt"));
        Assert.True(fixture.WaitIdle(() => server.Exists("/home/user/dst/a.txt")), fixture.Frame());
        Assert.False(server.Exists("/home/user/a.txt"));
        Assert.Equal("moved bytes", server.Read("/home/user/dst/a.txt"));
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Collected_server_F6_follows_only_a_completed_original(bool conflict, bool panel)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "source bytes");
        server.Dir("/home/user/dst");
        if (conflict) server.File("/home/user/dst/a.txt", "occupied bytes");
        using var fixture = new TerminalSessionFixture("remote-set-move");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.Contains("a.txt", fixture.Frame(), StringComparison.Ordinal);
        if (panel)
        {
            fixture.Key("P");
            // F6 waits for the panel's listing too: drawn before it was ready, it missed F6 (Linux ARM64, 2 runs in 4).
            Assert.True(fixture.WaitFor(frame => session.ActiveListingReady &&
                frame.Contains("Working set opened", StringComparison.Ordinal) &&
                frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
            fixture.Key("End");
        }
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready. The server will move", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains(conflict ? "\"state\":\"Failed\"" : "\"state\":\"Completed\"", journal,
            StringComparison.Ordinal);
        Assert.Equal(conflict, server.Exists("/home/user/a.txt"));
        Assert.Equal(conflict ? "occupied bytes" : "source bytes", server.Read("/home/user/dst/a.txt"));
        if (conflict) Assert.Equal("source bytes", server.Read("/home/user/a.txt"));

        fixture.Key("W"); fixture.Key("Enter");
        string row = Assert.Single(fixture.Frame().Split('\n'), line => line.Contains("a.txt", StringComparison.Ordinal));
        if (conflict) Assert.DoesNotContain("/dst", row, StringComparison.Ordinal);
        else Assert.Contains("/dst", row, StringComparison.Ordinal);
        if (!conflict && !panel)
        {
            fixture.Restart();
            fixture.Key("W"); fixture.Key("Enter");
            string persisted = Assert.Single(fixture.Frame().Split('\n'), line => line.Contains("a.txt", StringComparison.Ordinal));
            Assert.Contains("/dst", persisted, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Collected_server_F6_refuses_an_original_changed_since_collection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "collected bytes");
        server.Dir("/home/user/dst");
        using var fixture = new TerminalSessionFixture("remote-set-move-stale");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        server.File("/home/user/a.txt", "changed bytes after collection");

        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed since it was collected", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Equal("changed bytes after collection", server.Read("/home/user/a.txt"));
        Assert.False(server.Exists("/home/user/dst/a.txt"));
        Assert.Empty(fixture.Journals());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Marked_server_references_use_one_review_and_follow_only_moved_roots(bool move, bool conflict)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "alpha bytes");
        server.File("/home/user/b.txt", "beta bytes");
        server.Dir("/home/user/dst");
        if (conflict) server.File("/home/user/dst/a.txt", "occupied bytes");
        using var fixture = new TerminalSessionFixture("remote-set-batch");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        if (move)
        {
            fixture.Key("Tab");
            Connect(fixture, "dst", "sftp://user@files.example/~/dst");
            fixture.Key("Tab");
        }
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("b.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("End"); fixture.Key("Space"); fixture.Key("Up"); fixture.Key("Space");
        Assert.Contains("2 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working set opened", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal) && frame.Contains("b.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        Assert.Contains("2 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key(move ? "F6" : "F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains(move ? "MOVE / SERVER REVIEW" : "COPY / SERVER REVIEW",
            StringComparison.Ordinal) && frame.Contains("2 roots", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());

        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains(conflict ? "\"state\":\"CompletedWithIssues\"" : "\"state\":\"Completed\"",
            journal, StringComparison.Ordinal);
        if (move)
        {
            Assert.Equal(conflict, server.Exists("/home/user/a.txt"));
            Assert.False(server.Exists("/home/user/b.txt"));
            Assert.Equal(conflict ? "occupied bytes" : "alpha bytes", server.Read("/home/user/dst/a.txt"));
            Assert.Equal("beta bytes", server.Read("/home/user/dst/b.txt"));
            fixture.Key("W"); fixture.Key("Enter");
            string[] rows = fixture.Frame().Split('\n');
            string a = Assert.Single(rows, row => row.Contains("a.txt", StringComparison.Ordinal));
            string b = Assert.Single(rows, row => row.Contains("b.txt", StringComparison.Ordinal));
            Assert.Equal(!conflict, a.Contains("/dst", StringComparison.Ordinal));
            Assert.Contains("/dst", b, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("alpha bytes", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
            Assert.Equal("beta bytes", File.ReadAllText(Path.Join(fixture.Destination, "b.txt")));
            Assert.Equal("alpha bytes", server.Read("/home/user/a.txt"));
            Assert.Equal("beta bytes", server.Read("/home/user/b.txt"));
        }
    }

    [Fact]
    public void Marked_server_references_refuse_a_changed_original_before_batch_submission()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "alpha bytes");
        server.File("/home/user/b.txt", "beta bytes");
        using var fixture = new TerminalSessionFixture("remote-set-batch-stale");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "b.txt");
        fixture.Key("A", KeyMods.Ctrl);
        Assert.Contains("2 marked", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter"); fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working set opened", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal) && frame.Contains("b.txt", StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        server.File("/home/user/a.txt", "changed after collection");

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("collected original changed", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal("changed after collection", server.Read("/home/user/a.txt"));
        Assert.Equal("beta bytes", server.Read("/home/user/b.txt"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Marked_server_references_from_two_folders_review_full_sources_and_follow_only_moved_roots(
        bool move, bool conflict)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "alpha bytes");
        server.File("/home/user/sub/b.txt", "beta bytes");
        server.Dir("/home/user/dst");
        if (conflict) server.File("/home/user/dst/a.txt", "occupied bytes");
        using var fixture = new TerminalSessionFixture("remote-set-two-folders");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        CollectTwoServerFolders(fixture, move);

        fixture.Key(move ? "F6" : "F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains(move ? "MOVE / SERVER REVIEW" : "COPY / SERVER REVIEW",
            StringComparison.Ordinal) && frame.Contains("FROM 2 server folders", StringComparison.Ordinal) &&
            frame.Contains("/home/user/sub/b.txt", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F3");
        Assert.Contains("SOURCE · exact selected original", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Right");
        Assert.Contains("/home/user/sub/b.txt", fixture.Frame(), StringComparison.Ordinal);
        Assert.Contains("DESTINATION · proposed name in TARGET", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F3");
        Assert.Empty(fixture.Journals());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        string journal = File.ReadAllText(Assert.Single(fixture.Journals()));
        Assert.Contains(conflict ? "\"state\":\"CompletedWithIssues\"" : "\"state\":\"Completed\"",
            journal, StringComparison.Ordinal);
        if (move)
        {
            Assert.Equal(conflict, server.Exists("/home/user/a.txt"));
            Assert.False(server.Exists("/home/user/sub/b.txt"));
            Assert.Equal(conflict ? "occupied bytes" : "alpha bytes", server.Read("/home/user/dst/a.txt"));
            Assert.Equal("beta bytes", server.Read("/home/user/dst/b.txt"));
            fixture.Key("W"); fixture.Key("Enter");
            string[] rows = fixture.Frame().Split('\n');
            string a = Assert.Single(rows, row => row.Contains("a.txt", StringComparison.Ordinal));
            string b = Assert.Single(rows, row => row.Contains("b.txt", StringComparison.Ordinal));
            Assert.Equal(!conflict, a.Contains("/dst", StringComparison.Ordinal));
            Assert.Contains("/dst", b, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("alpha bytes", File.ReadAllText(Path.Join(fixture.Destination, "a.txt")));
            Assert.Equal("beta bytes", File.ReadAllText(Path.Join(fixture.Destination, "b.txt")));
            Assert.Equal("alpha bytes", server.Read("/home/user/a.txt"));
            Assert.Equal("beta bytes", server.Read("/home/user/sub/b.txt"));
        }
    }

    [Fact]
    public void Two_folder_server_batch_refuses_a_second_original_changed_after_collection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "alpha bytes");
        server.File("/home/user/sub/b.txt", "beta bytes");
        using var fixture = new TerminalSessionFixture("remote-set-two-folders-stale");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        CollectTwoServerFolders(fixture, move: false);
        server.File("/home/user/sub/b.txt", "changed after collection");

        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("collected original changed or disappeared", StringComparison.Ordinal)),
            fixture.Frame());
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal("alpha bytes", server.Read("/home/user/a.txt"));
        Assert.Equal("changed after collection", server.Read("/home/user/sub/b.txt"));
    }

    [Fact]
    public void Two_folder_server_batch_refuses_duplicate_target_names_before_a_job()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "first bytes");
        server.File("/home/user/sub/a.txt", "second bytes");
        using var fixture = new TerminalSessionFixture("remote-set-two-folders-duplicate");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        CollectTwoServerFolders(fixture, move: false, secondName: "a.txt");

        fixture.Key("F5");
        Assert.Contains("same target name", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal("first bytes", server.Read("/home/user/a.txt"));
        Assert.Equal("second bytes", server.Read("/home/user/sub/a.txt"));
    }

    [Fact]
    public void Remote_review_pages_through_a_long_source_and_the_complete_target_path()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        string nested = string.Join('/', Enumerable.Range(0, 10).Select(index => new string((char)('a' + index), 72)));
        var server = new FakeSftpServer();
        server.File("/home/user/" + nested + "/a.txt", "source bytes");
        using var fixture = new TerminalSessionFixture("remote-long-path");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt", "sftp://user@files.example/~/" + nested);
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COPY / SERVER REVIEW", StringComparison.Ordinal) &&
            frame.Contains("Ready.", StringComparison.Ordinal)), fixture.Frame());
        Assert.Contains("> 1. \"a.txt\"", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("F2");
        Assert.Contains("Conflict F2: Skip", fixture.Frame(), StringComparison.Ordinal);

        fixture.Key("F3");
        string first = fixture.Frame();
        Assert.Contains("SOURCE · exact selected original", first, StringComparison.Ordinal);
        Assert.Contains("sftp://user@files.example/home/user/", first, StringComparison.Ordinal);
        Assert.DoesNotContain("DESTINATION · proposed name in TARGET", first, StringComparison.Ordinal);
        fixture.Key("PageDown");
        string last = fixture.Frame();
        Assert.Contains("DESTINATION · proposed name in TARGET", last, StringComparison.Ordinal);
        Assert.Contains(Path.Join(fixture.Destination, "a.txt"),
            new string(last.Where(c => !char.IsWhiteSpace(c)).ToArray()), StringComparison.Ordinal);
        Assert.Contains("Esc List", last, StringComparison.Ordinal);
        // Esc goes back one level (M-56): to the review's list, with its conflict choice; a second Esc closes it.
        fixture.Key("Escape");
        string back = fixture.Frame();
        Assert.Contains("COPY / SERVER REVIEW", back, StringComparison.Ordinal);
        Assert.Contains("> 1. \"a.txt\"", back, StringComparison.Ordinal);
        Assert.Contains("Conflict F2: Skip", back, StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.DoesNotContain("COPY / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.Empty(fixture.Journals());
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Destination));
        Assert.Equal("source bytes", server.Read("/home/user/" + nested + "/a.txt"));
    }

    [Fact]
    public void Reviewed_same_server_F6_refuses_an_existing_destination_and_keeps_both_files()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "source bytes");
        server.File("/home/user/dst/a.txt", "target bytes");
        using var fixture = new TerminalSessionFixture("remote-server-move-conflict");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F6");
        Assert.Contains("MOVE / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. The server will move", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal("source bytes", server.Read("/home/user/a.txt"));
        Assert.Equal("target bytes", server.Read("/home/user/dst/a.txt"));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_same_server_F6_refuses_a_source_changed_after_selection()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "reviewed bytes");
        server.Dir("/home/user/dst");
        using var fixture = new TerminalSessionFixture("remote-server-move-stale");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F6");
        Assert.Contains("MOVE / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. The server will move", StringComparison.Ordinal)), fixture.Frame());
        server.File("/home/user/a.txt", "a different source version");
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal("a different source version", server.Read("/home/user/a.txt"));
        Assert.False(server.Exists("/home/user/dst/a.txt"));
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Reviewed_same_server_F6_refuses_a_destination_changed_to_a_link()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "source bytes");
        server.Dir("/home/user/dst");
        var unrelated = server.Dir("/home/user/other");
        using var fixture = new TerminalSessionFixture("remote-server-move-link");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture, "a.txt");
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F6");
        Assert.Contains("MOVE / SERVER REVIEW", fixture.Frame(), StringComparison.Ordinal);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. The server will move", StringComparison.Ordinal)), fixture.Frame());
        server.Link("/home/user/dst", "/home/user/other");
        fixture.Key("Enter");
        AnswerConnectionPromptsUntil(fixture, _ => fixture.Journals().Length == 1 && !session.HasActiveWork);
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.Equal("source bytes", server.Read("/home/user/a.txt"));
        Assert.Empty(unrelated.Children);
        Assert.Contains("\"state\":\"Failed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Linked_server_target_is_refused_in_review_before_any_job_or_write()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.Dir("/home/user/real");
        server.Link("/home/user/alias", "/home/user/real");
        using var fixture = new TerminalSessionFixture("remote-linked-target-review");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "source bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "alias", "sftp://user@files.example/~/alias");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("server target has a linked", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.Empty(fixture.Journals());
        Assert.Empty(server.Dir("/home/user/real").Children);
        Assert.Equal("source bytes", File.ReadAllText(Path.Join(fixture.Source, "a.txt")));
    }

    [Fact]
    public void Destination_changed_during_upload_keeps_an_unresolved_stage_for_review_without_deleting_elsewhere()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        var original = server.Dir("/home/user/dst");
        var unrelated = server.Dir("/home/user/other");
        server.DuringUpload = () => server.Link("/home/user/dst", "/home/user/other");
        using var fixture = new TerminalSessionFixture("remote-destination-swap");
        File.WriteAllText(Path.Join(fixture.Source, "a.txt"), "upload bytes");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("Tab");
        Connect(fixture, "dst", "sftp://user@files.example/~/dst");
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Ready. Existing names", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1), fixture.Frame());
        Assert.False(server.Exists("/home/user/other/a.txt"));
        Assert.Empty(unrelated.Children);
        Assert.Contains(original.Children.Keys, name => name.StartsWith(JournalRecovery.StagedPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain("\"t\":\"end\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    private static void CollectTwoServerFolders(TerminalSessionFixture fixture, bool move, string secondName = "b.txt")
    {
        Connect(fixture, "a.txt");
        if (move)
        {
            fixture.Key("Tab");
            Connect(fixture, "dst", "sftp://user@files.example/~/dst");
            fixture.Key("Tab");
        }
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Contains("a.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("F7"); fixture.Key("Enter");
        Assert.True(fixture.Frame().Contains("Created the set and added 1 reference", StringComparison.Ordinal), fixture.Frame());
        fixture.Key("Escape"); fixture.Key("Escape");

        Connect(fixture, secondName, "sftp://user@files.example/~/sub");
        fixture.Key("End"); fixture.Key("W", KeyMods.Ctrl | KeyMods.Shift);
        fixture.Key("Enter");
        Assert.True(fixture.Frame().Contains("Added 1 reference", StringComparison.Ordinal), fixture.Frame());
        fixture.Key("P");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working set opened", StringComparison.Ordinal) &&
            frame.Contains("a.txt", StringComparison.Ordinal) && frame.Contains(secondName, StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("A", KeyMods.Ctrl);
        Assert.Contains("2 marked", fixture.Frame(), StringComparison.Ordinal);
    }

    private static void Connect(TerminalSessionFixture fixture, string expected, string address = "sftp://user@files.example/")
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste(address);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
            frame.Contains("Remote password", StringComparison.Ordinal) ||
            fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)), fixture.Frame());
        if (fixture.Frame().Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
        if (fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal) ||
            fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal)) &&
            fixture.Frame().Contains("Remote password", StringComparison.Ordinal))
        {
            fixture.Session.OnPaste("secret");
            fixture.Key("Enter");
        }
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal) &&
            !frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
    }

    private static void AnswerConnectionPromptsUntil(TerminalSessionFixture fixture, Func<string, bool> finished)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            Assert.True(fixture.WaitFor(frame => finished(frame) || frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal) ||
                frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
            string frame = fixture.Frame();
            if (finished(frame)) return;
            if (frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)) { fixture.Type("trust"); fixture.Key("O"); }
            else if (frame.Contains("Remote password", StringComparison.Ordinal))
            {
                fixture.Session!.OnPaste("secret");
                fixture.Key("Enter");
            }
        }
    }
}
