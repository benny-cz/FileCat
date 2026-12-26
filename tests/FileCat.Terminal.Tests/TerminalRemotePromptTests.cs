using FileCat.Core.Commands;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Ftp;
using FileCat.Remote.Sftp;
using FileCat.Remote.Tests;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRemotePromptTests
{
    [Fact]
    public void Lost_terminal_cancels_a_real_pending_server_question_before_idle_exit()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        var server = new FakeSftpServer();
        server.File("/home/user/keep.txt", "kept bytes");
        using var fixture = new TerminalSessionFixture("remote-prompt-loss");
        var session = fixture.Start();
        session.RegisterRemoteForTests(new FakeConnector(server));
        fixture.Key("L", KeyMods.Ctrl);
        fixture.Key("U", KeyMods.Ctrl);
        session.OnPaste("sftp://user@files.example/");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("REMOTE / VERIFY", StringComparison.Ordinal)), fixture.Frame());
        Assert.True(session.HasActiveWork);
        session.ForegroundLost();
        Assert.True(SpinWait.SpinUntil(() => { fixture.Frame(); return !session.HasActiveWork; },
            TimeSpan.FromSeconds(10)));
        Assert.Equal("kept bytes", server.Read("/home/user/keep.txt"));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public async Task Changed_host_key_requires_explicit_confirmation_before_accepting_once()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-changed-key");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.HostKey,
            new RemoteProfile { Host = "example.test", User = "guest" })
        {
            HostKey = new HostKeyCheck(HostKeyStatus.Changed, "example.test", 22,
                "ssh-ed25519", "SHA256:shown", "SHA256:previous", "known_hosts"),
        };
        session.PresentRemoteQuestionForTests(question);
        string frame = fixture.Frame();
        Assert.Contains("SHA256:shown", frame, StringComparison.Ordinal);
        Assert.Contains("SHA256:previous", frame, StringComparison.Ordinal);
        fixture.Key("O");
        Assert.False(question.Answer.IsCompleted);
        Assert.Contains("Type CHANGE", fixture.Frame(), StringComparison.Ordinal);
        session.OnPaste("CHANGE");
        fixture.Key("O");
        Assert.Equal(HostKeyDecision.AcceptOnce, (await question.Answer)!.Trust);
        Assert.DoesNotContain("REMOTE / VERIFY", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_ctrl_q_on_the_host_key_prompt_keeps_it_and_says_to_press_again()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-ctrl-q");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.HostKey,
            new RemoteProfile { Host = "example.test", User = "guest" })
        {
            HostKey = new HostKeyCheck(HostKeyStatus.Unknown, "example.test", 22, "ssh-ed25519", "SHA256:shown", null, null),
        };
        session.PresentRemoteQuestionForTests(question);
        fixture.Frame();
        // One press, as to resume output after Ctrl+S: the prompt stays and says what a second press does (M-62).
        fixture.Key("Q", KeyMods.Ctrl);
        string frame = fixture.Frame();
        Assert.Contains("REMOTE / VERIFY", frame, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Q again within 3 seconds", frame, StringComparison.Ordinal);
        Assert.False(question.Answer.IsCompleted);
        // A second press within three seconds rejects the key and opens Quit.
        fixture.Key("Q", KeyMods.Ctrl);
        Assert.Null(await question.Answer);
    }

    [Fact]
    public async Task Password_is_masked_and_cancellation_gives_no_secret()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-password");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.Secret,
            new RemoteProfile { Host = "example.test", User = "guest" })
        {
            Secret = new SecretRequest(false, false, false),
        };
        session.PresentRemoteQuestionForTests(question);
        session.OnPaste("PUBLIC-TEST-SECRET");
        Assert.DoesNotContain("PUBLIC-TEST-SECRET", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Null(await question.Answer);
        Assert.DoesNotContain("PUBLIC-TEST-SECRET", fixture.Frame(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plain_ftp_requires_the_literal_consent_and_can_be_rejected()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-plain-ftp");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.PlainFtp,
            new RemoteProfile { Protocol = RemoteProtocols.Ftp, Host = "example.test", User = "guest" });
        session.PresentRemoteQuestionForTests(question);
        // The question is seen (a frame) before keys act: it ignores every key but Esc for its first 250 ms (H-18).
        fixture.Frame();
        fixture.Key("Enter");
        Assert.False(question.Answer.IsCompleted);
        session.OnPaste("PLAIN");
        fixture.Key("Enter");
        Assert.True((await question.Answer)!.AllowPlain);
    }

    [Fact]
    public async Task Changed_tls_pin_shows_both_hashes_and_requires_change_confirmation()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-changed-tls");
        var session = fixture.Start();
        var certificate = new CertificateInfo("CN=example.test", "CN=Test CA", DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddDays(1), "PRESENTED-SHA256", [LocalizedText.Rendered("Untrusted root")]);
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.Certificate,
            new RemoteProfile { Protocol = RemoteProtocols.FtpExplicitTls, Host = "example.test", User = "guest" })
        {
            Certificate = new CertificateCheck("example.test", 21, certificate, CertificateStatus.Changed, "PREVIOUS-SHA256"),
        };
        session.PresentRemoteQuestionForTests(question);
        string frame = fixture.Frame();
        Assert.Contains("PRESENTED-SHA256", frame, StringComparison.Ordinal);
        Assert.Contains("PREVIOUS-SHA256", frame, StringComparison.Ordinal);
        fixture.Key("R");
        Assert.False(question.Answer.IsCompleted);
        session.OnPaste("CHANGE");
        fixture.Key("R");
        Assert.Equal(HostKeyDecision.AcceptAndRemember, (await question.Answer)!.Trust);
    }

    [Fact]
    public async Task Keyboard_interactive_hides_non_echo_answers_and_submits_each_prompt_in_order()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("remote-keyboard-interactive");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.KeyboardInteractive,
            new RemoteProfile { Host = "example.test", User = "guest" })
        {
            Instruction = "Two factor check",
            Prompts = [("Account", true), ("One-time code", false)],
        };
        session.PresentRemoteQuestionForTests(question);
        fixture.Frame();
        session.OnPaste("guest");
        fixture.Key("Enter");
        session.OnPaste("PUBLIC-ONE-TIME-CODE");
        Assert.DoesNotContain("PUBLIC-ONE-TIME-CODE", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Enter");
        Assert.Equal(["guest", "PUBLIC-ONE-TIME-CODE"], (await question.Answer)!.Replies);
    }
}
