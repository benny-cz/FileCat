using FileCat.Core.Commands;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRemoteMutationTests
{
    [Fact]
    public void Typed_agent_address_uses_agent_auth_and_switching_back_requires_a_password()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/agent.txt", "agent route");
        using var fixture = new TerminalSessionFixture("remote-agent-address");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));

        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp+agent://user@files.example/"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SSH host key", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("agent.txt", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("Remote password", fixture.Frame(), StringComparison.Ordinal);

        fixture.Key("L", KeyMods.Ctrl); fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/"); fixture.Key("Enter");
        // The key trusted until FileCat exits is not asked about again (H-18): the password question comes next.
        Assert.True(fixture.WaitFor(frame => frame.Contains("Remote password", StringComparison.Ordinal)), fixture.Frame());
        Assert.DoesNotContain("SSH host key", fixture.Frame(), StringComparison.Ordinal);
        session.OnPaste("secret"); fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("agent.txt", StringComparison.Ordinal)), fixture.Frame());
    }

    [Fact]
    public void Typed_address_reviews_trust_then_reads_and_creates_a_server_folder_with_a_journal()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/doc.txt", "remote contents\n");
        using var fixture = new TerminalSessionFixture("remote-mkdir");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user:PUBLIC-TEST-PASSWORD@files.example/");
        fixture.Key("Enter");
        Assert.Contains("without an embedded password", fixture.Frame(), StringComparison.Ordinal);
        Assert.DoesNotContain("PUBLIC-TEST-PASSWORD", fixture.Frame(), StringComparison.Ordinal);
        OpenRemote(fixture, "doc.txt");

        fixture.Key("End");
        fixture.Key("F3");
        Assert.True(fixture.WaitFor(frame => frame.Contains("READ-ONLY VIEW", StringComparison.Ordinal) &&
            frame.Contains("remote contents", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Escape");
        fixture.Key("F7");
        Assert.Contains("CREATE SERVER FOLDER", fixture.Frame(), StringComparison.Ordinal);
        fixture.Type("made");
        Assert.Contains("/made", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => server.Lookup("/home/user/made", true) is not null), fixture.Frame());
        Assert.Single(fixture.Journals());
        Assert.Contains("\"state\":\"Completed\"", File.ReadAllText(fixture.Journals()[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Rename_and_permanent_delete_require_a_current_selection_and_explicit_review()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/old.txt", "exact bytes");
        using var fixture = new TerminalSessionFixture("remote-rename-delete");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        OpenRemote(fixture, "old.txt");

        fixture.Key("End");
        fixture.Key("F2");
        Assert.Contains("RENAME SERVER ITEM", fixture.Frame(), StringComparison.Ordinal);
        // The name part is selected, as in every rename prompt (L-60): typing it keeps the extension.
        fixture.Type("new");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => server.Lookup("/home/user/new.txt", true) is not null), fixture.Frame());
        Assert.Null(server.Lookup("/home/user/old.txt", true));

        Assert.True(fixture.WaitFor(frame => frame.Contains("new.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8");
        Assert.Contains("DELETE FROM SERVER PERMANENTLY", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Contains("Type delete", fixture.Frame(), StringComparison.Ordinal);
        Assert.NotNull(server.Lookup("/home/user/new.txt", true));
        fixture.Type("DELETE");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => server.Lookup("/home/user/new.txt", true) is null), fixture.Frame());
        Assert.Equal(2, fixture.Journals().Length);
        Assert.All(fixture.Journals(), path => Assert.Contains("\"state\":\"Completed\"",
            File.ReadAllText(path), StringComparison.Ordinal));
    }

    private static void OpenRemote(TerminalSessionFixture fixture, string expected)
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
        Assert.DoesNotContain("secret", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady && frame.Contains(expected, StringComparison.Ordinal) &&
            !frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
    }
}
