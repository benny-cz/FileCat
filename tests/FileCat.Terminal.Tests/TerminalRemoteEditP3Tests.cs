using FileCat.Core.Commands;
using FileCat.Core.Edit;
using FileCat.Core.Localization;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// P3 findings on the private server edit page: a kept edit is named in the terminal's words with its whole path (M-74),
/// the commit text wraps, Esc while the commit is sealed says what happens, and Save copy refuses a control character in
/// the server's name (L-62).
/// </summary>
public sealed class TerminalRemoteEditP3Tests
{
    private static string[] Rows(string frame) => frame.Split('\n');

    [Fact]
    public void A_failed_edit_names_its_kept_folder_whole_and_E_as_the_way_to_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-kept");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        // The store's failure as it raises one it could not clean up.
        string folder = "/home/user/.local/share/FileCat/edit-sessions-native/0f1e2d3c4b5a69788796a5b4c3d2e1f0-private";
        var note = LocalizedText.Rendered($"FileCat kept the unfinished copy of “a.txt” at {folder}: Owned interrupted edit copy.");
        session.RemoteEditCreationFailureForTests = () =>
        {
            var error = new IOException("Owned interrupted edit copy");
            RetainedEditCreation.Attach(error, new(folder, note, RetainedCreationKind.Listed));
            return error;
        };
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("could not be opened", StringComparison.Ordinal) ||
            frame.Contains("did not open", StringComparison.Ordinal)), fixture.Frame());
        foreach ((int width, int height) in new[] { (60, 18), (80, 24) })
        {
            string frame = fixture.Frame(width, height);
            // The message area wraps: the whole kept path, and the terminal's way to the edit, not the desktop's menu.
            string[] area = Rows(frame)[11..(height - 1)];
            Assert.Contains(folder, string.Concat(area.Select(row => row.Trim())), StringComparison.Ordinal);
            Assert.Contains("E lists retained edits", string.Join(" ", area.Select(row => row.Trim())), StringComparison.Ordinal);
            Assert.DoesNotContain("Edit sessions", frame, StringComparison.Ordinal);
        }
        // F3 shows the whole message.
        fixture.Key("F3");
        string full = fixture.Frame(60, 18);
        Assert.Contains("E lists retained", full, StringComparison.Ordinal);
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
    }

    [Fact]
    public void The_commit_review_text_wraps_whole_at_80_columns()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-wrap");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Server bytes still match", StringComparison.Ordinal)), fixture.Frame());
        foreach ((int width, int height) in new[] { (80, 24), (60, 18) })
        {
            string[] rows = Rows(fixture.Frame(width, height));
            Assert.Equal("Server bytes still match the edit baseline. Enter commits the captured private copy.",
                (rows[8].TrimEnd() + " " + rows[9].TrimEnd()).Trim());
        }
        fixture.Key("Escape");
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void Esc_while_the_commit_is_sealed_says_what_happens_and_submits_nothing_after()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-sealing");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        string working = OpenAndChange(fixture, "my edited bytes");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Server bytes still match", StringComparison.Ordinal)), fixture.Frame());
        // The working copy's lane is held, so the commit stays in "Sealing" while Esc arrives.
        using (new HeldLane(session.IoForTests, working))
        {
            fixture.Key("Enter");
            fixture.Key("Y");
            Assert.Contains("Sealing a private commit snapshot", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Escape");
            Assert.Contains("while it was sealed", session.StatusForTests, StringComparison.Ordinal);
            Assert.Contains("F12", session.StatusForTests, StringComparison.Ordinal);
        }
        Assert.False(SpinWait.SpinUntil(() => { fixture.Frame(); return fixture.Journals().Length > 0; }, TimeSpan.FromSeconds(1)));
        Assert.Equal("server baseline", server.Read("/home/user/a.txt"));
    }

    [Fact]
    public void Save_copy_refuses_a_control_character_the_server_name_brought()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "another file");
        // U+0085 (NEL): a control character the private edit storage keeps, and no local name should get.
        server.File("/home/user/b\u0085c.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("remote-edit-copy-name");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("F5");
        Assert.True(fixture.WaitFor(frame => frame.Contains("New local path", StringComparison.Ordinal)), fixture.Frame());
        // The server's name is proposed, and its line break is said at once.
        Assert.Contains("control characters are refused", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame().Contains("control characters are refused", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5)), fixture.Frame());
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Destination));
        // Another name saves.
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste(Path.Join(fixture.Destination, "bc.txt"));
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Saved a separate copy", StringComparison.Ordinal)), fixture.Frame());
        Assert.Equal("server baseline", File.ReadAllText(Path.Join(fixture.Destination, "bc.txt")));
        fixture.Key("Escape");
    }

    private static string OpenAndChange(TerminalSessionFixture fixture, string changed)
    {
        fixture.Key("Enter");
        using var handoff = fixture.Session!.TakeHandoff();
        Assert.NotNull(handoff);
        Assert.NotNull(handoff.EditedPath);
        File.WriteAllText(handoff.EditedPath, changed);
        fixture.Session.HandoffFinished(handoff, 0);
        return handoff.EditedPath;
    }

    private static void Connect(TerminalSessionFixture fixture)
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session.OnPaste("secret");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains("a.txt", StringComparison.Ordinal)),
            fixture.Frame());
    }
}
