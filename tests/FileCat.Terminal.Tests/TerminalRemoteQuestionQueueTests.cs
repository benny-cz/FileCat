using FileCat.Core.Commands;
using FileCat.Core.State;
using FileCat.Remote.Sftp;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// Server questions that arrive while the person is not waiting on that server wait for them (H-18): no key meant for a
/// page reaches them, the status line counts them, Operations lists and opens them, a new identity needs the typed word
/// "trust" in either case before O or R (M-72), and a key trusted until FileCat exits is not asked about again.
/// </summary>
public sealed class TerminalRemoteQuestionQueueTests
{
    /// <summary>Connects only once the test opens the gate, so its question arrives after the keys the test sends meanwhile.</summary>
    private sealed class GatedConnector(FakeSftpServer server, ManualResetEventSlim gate) : ISftpConnector
    {
        private readonly FakeConnector _inner = new(server);

        public ISftpChannel Connect(RemoteProfile profile, ConnectContext context, CancellationToken ct)
        {
            gate.Wait(ct);
            return _inner.Connect(profile, context, ct);
        }
    }

    private static void StartConnecting(TerminalSessionFixture fixture)
    {
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Session!.OnPaste("sftp+agent://user@files.example/");
        fixture.Key("Enter");
    }

    [Fact]
    public void A_question_after_other_input_waits_and_no_page_key_answers_it()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/remote.txt", "remote");
        using var gate = new ManualResetEventSlim();
        using var fixture = new TerminalSessionFixture("remote-question-waits");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new GatedConnector(server, gate));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        string knownHosts = Path.Join(Path.GetDirectoryName(fixture.Paths!.Journals)!, "known_hosts");
        try
        {
            StartConnecting(fixture);
            // Input after the call began: Tab to the other panel, then the location prompt with typed text.
            fixture.Key("Tab");
            fixture.Key("L", KeyMods.Ctrl);
            fixture.Key("U", KeyMods.Ctrl);
            fixture.Type("/srv/library");
            gate.Set();
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.WaitingQuestionsForTests.Count == 1; },
                TimeSpan.FromSeconds(10)), fixture.Frame());
            string typing = fixture.Frame();
            Assert.DoesNotContain("REMOTE / VERIFY", typing, StringComparison.Ordinal);
            Assert.Contains("/srv/library", typing, StringComparison.Ordinal);
            fixture.Key("Escape");
            // Tab back to the server's panel (a focus move ends the "Connecting" message): its status line counts the
            // question. On the panels O opens Sort and R the recovery image: neither answers it.
            fixture.Key("Tab");
            Assert.Contains("1 server question waiting: F12 opens Operations.", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("O");
            fixture.Frame();
            fixture.Key("Escape");
            fixture.Key("R");
            fixture.Frame();
            fixture.Key("Escape");
            Assert.Single(session.WaitingQuestionsForTests);
            Assert.False(session.WaitingQuestionsForTests[0].Answer.IsCompleted);
            Assert.False(File.Exists(knownHosts) && File.ReadAllText(knownHosts).Length > 0);

            // Operations lists it; Enter opens it, empty, and for 250 ms only Esc acts.
            fixture.Key("F12");
            string operations = fixture.Frame();
            Assert.Contains("? Server question  user@files.example", operations, StringComparison.Ordinal);
            Assert.Contains("new host key", operations, StringComparison.Ordinal);
            fixture.FramesAdvanceClock = false;
            fixture.Key("Enter");
            Assert.Contains("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
            fixture.Type("trust");
            fixture.Key("O");
            Assert.Contains("Type trust >", fixture.Frame(), StringComparison.Ordinal);
            Assert.DoesNotContain("Type trust > t", fixture.Frame(), StringComparison.Ordinal);
            fixture.Now += 300;
            fixture.FramesAdvanceClock = true;
            // O alone trusts nothing; TRUST typed with Caps Lock, then Shift+O, trusts the key until FileCat exits (M-72).
            fixture.Key("O");
            Assert.Contains("Type trust first", fixture.Frame(), StringComparison.Ordinal);
            Assert.False(server.Connects > 0);
            fixture.Type("TRUST");
            session.OnKey(new KeyChord("O", KeyMods.Shift), "O");
            // The answered question closes onto Operations, where it was opened; Esc returns to the panels.
            Assert.Contains("Operations", fixture.Frame(), StringComparison.Ordinal);
            fixture.Key("Escape");
            Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("remote.txt", StringComparison.Ordinal)),
                fixture.Frame());
            Assert.Empty(session.WaitingQuestionsForTests);
            Assert.Equal(1, server.Connects);

            // Trusted until exit: a new connection to the same server does not ask again.
            server.Down = true;
            fixture.Key("R", KeyMods.Ctrl);
            Assert.True(fixture.WaitFor(frame => frame.Contains("Refresh failed: Could not reach", StringComparison.Ordinal)), fixture.Frame());
            server.Down = false;
            fixture.Key("R", KeyMods.Ctrl);
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return server.Connects >= 2; }, TimeSpan.FromSeconds(10)),
                fixture.Frame());
            Assert.DoesNotContain("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
            Assert.Empty(session.WaitingQuestionsForTests);
        }
        finally { gate.Set(); }
    }

    [Fact]
    public void Ctrl_l_to_the_server_whose_question_waits_shows_it_at_once()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/remote.txt", "remote");
        using var gate = new ManualResetEventSlim();
        using var fixture = new TerminalSessionFixture("remote-question-ctrl-l");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new GatedConnector(server, gate));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        try
        {
            StartConnecting(fixture);
            fixture.Key("Tab");
            gate.Set();
            Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return session.WaitingQuestionsForTests.Count == 1; },
                TimeSpan.FromSeconds(10)), fixture.Frame());
            Assert.DoesNotContain("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
            // Ctrl+L to the same server waits on that question's connection attempt: it shows at once.
            fixture.Key("Tab");
            StartConnecting(fixture);
            Assert.Contains("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
            Assert.Empty(session.WaitingQuestionsForTests);
            fixture.Type("trust");
            fixture.Key("O");
            Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("remote.txt", StringComparison.Ordinal)),
                fixture.Frame());
        }
        finally { gate.Set(); }
    }

    [Fact]
    public void A_question_about_a_server_whose_listing_has_ended_waits_though_no_key_came_since()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/remote.txt", "remote");
        using var gate = new ManualResetEventSlim(initialState: true);
        using var fixture = new TerminalSessionFixture("remote-wait-ends");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new GatedConnector(server, gate));
        Assert.True(fixture.WaitFor(frame => frame.Contains("Left 0 marked", StringComparison.Ordinal)), fixture.Frame());
        StartConnecting(fixture);
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        fixture.Type("trust");
        fixture.Key("O");
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && frame.Contains("remote.txt", StringComparison.Ordinal)),
            fixture.Frame());
        // The other panel lists the same server, trusted until exit: no question, and no key after its Enter.
        fixture.Key("Tab");
        StartConnecting(fixture);
        Assert.True(fixture.WaitFor(frame => session.ActiveListingReady && session.ActiveServerProfileForTests is not null &&
            frame.Contains("ACTIVE R", StringComparison.Ordinal)), fixture.Frame());
        // That listing's call has ended, and its wait with it (core review round 2, #5): a question from another connection
        // to the server waits in Operations instead of taking the screen.
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.HostKey,
            new RemoteProfile { Id = session.ActiveServerProfileForTests!, Host = "files.example", User = "user" })
        {
            HostKey = new HostKeyCheck(HostKeyStatus.Changed, "files.example", 22,
                "ssh-ed25519", "SHA256:shown", "SHA256:previous", "known_hosts"),
        };
        session.ShowRemoteQuestion(question);
        try
        {
            Assert.Single(session.WaitingQuestionsForTests);
            Assert.DoesNotContain("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
        }
        finally { question.Cancel(); }
    }

    [Fact]
    public async Task A_changed_key_accepts_shift_o_after_change_typed_with_caps_lock()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-changed-caps");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.HostKey,
            new RemoteProfile { Host = "example.test", User = "guest" })
        {
            HostKey = new HostKeyCheck(HostKeyStatus.Changed, "example.test", 22,
                "ssh-ed25519", "SHA256:shown", "SHA256:previous", "known_hosts"),
        };
        session.PresentRemoteQuestionForTests(question);
        string shown = fixture.Frame();
        Assert.True(shown.Contains("Type CHANGE >", StringComparison.Ordinal), shown);
        fixture.Type("CHANGE");
        Assert.Contains("Type CHANGE > CHANGE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Session!.OnKey(new KeyChord("R", KeyMods.Shift), "R");
        Assert.Equal(HostKeyDecision.AcceptAndRemember, (await question.Answer)!.Trust);
    }
}
