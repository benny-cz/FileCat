using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Remote.Ftp;
using FileCat.Remote.Messages;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>What FileCat.Remote says in the language of the interface, and what stays English whatever that language is.</summary>
public sealed class RemoteTextTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filecat-remote-texts", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The runtime looks for the constructors when the exception is made: a missing one would replace the reason.</summary>
    [Fact]
    public void Exceptions_with_and_without_a_cause_carry_their_text()
    {
        using var scope = Loc.UseForTest("qps-ploc");
        var text = SftpMsg.ConnectionNotConfiguredText;
        var cause = new IOException("the cause");
        Assert.All<Exception>(
        [
            Fault.New<CertificateRejectedException>(text), Fault.New<HostKeyRejectedException>(text), Fault.New<RefusedOperationException>(text),
            Fault.New<RemoteAuthenticationException>(text), Fault.New<RemoteDisconnectedException>(text), Fault.New<SftpPermissionPathConflictException>(text),
        ], error => Carries(error, null));
        Assert.All<Exception>(
        [
            Fault.New<CertificateRejectedException>(text, cause), Fault.New<RemoteAuthenticationException>(text, cause),
            Fault.New<RemoteDisconnectedException>(text, cause), Fault.New<SftpPermissionPathConflictException>(text, cause),
        ], error => Carries(error, cause));

        void Carries(Exception error, Exception? inner)
        {
            Assert.Equal((text.ToString(), inner), (error.Message, error.InnerException));
            Assert.Equal("This connection is not configured any more.", Fault.English(error));
            Assert.NotEqual(error.Message, Fault.English(error));
        }
    }

    /// <summary>The label stays in the system's password store, where a later start in another language reads it again.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void The_label_in_the_password_store_is_English_in_every_language(string language)
    {
        using var scope = Loc.UseForTest(language);
        Assert.Equal(
        [
            "FileCat: Work (SFTP, me@files.example)", "FileCat: Work (FTPS (explicit TLS), me@files.example)",
            "FileCat: Work (FTPS (implicit TLS), me@files.example)", "FileCat: Work (FTP (unencrypted), me@files.example:2121)",
        ],
        new (string Protocol, int Port)[]
        {
            (RemoteProtocols.Sftp, 22), (RemoteProtocols.FtpExplicitTls, 21), (RemoteProtocols.FtpImplicitTls, 990), (RemoteProtocols.Ftp, 2121),
        }.Select(kind => SftpConnections.StoreLabel(new RemoteProfile
        { Name = "Work", User = "me", Host = "files.example", Protocol = kind.Protocol, Port = kind.Port })));
    }

    /// <summary>A failed operation says its reason in the language of the interface, and its journal says it in English.</summary>
    [Fact]
    public async Task A_refused_rename_is_told_in_the_interface_s_language_and_kept_in_English()
    {
        using var scope = Loc.UseForTest("qps-ploc");
        var server = new FakeSftpServer();
        server.File("/r/a.txt", "a");
        server.File("/r/b.txt", "b");
        var profile = new RemoteProfile { Name = "Test", Host = "files.example", User = "user" };
        var ui = new ScriptedInteraction { HostKeyAnswer = HostKeyDecision.AcceptOnce };
        ui.Secrets.Enqueue("secret");
        using var connections = new SftpConnections(id => id == profile.Id ? profile : null, new FakeConnector(server),
            new HostKeyTrust(Path.Combine(_dir, "known_hosts"), []), new SessionSecretStore(), ui);
        var providers = new ProviderRegistry();
        providers.Register(new SftpProvider(connections, () => [profile], p => p));
        SftpJobs.Register();
        var jobs = new JobManager(new PortableFileOperations(), providers, Path.Combine(_dir, "journal"));

        var job = jobs.Submit(new JobRequest
        { Kind = JobKind.Rename, Sources = [new ItemRef(SftpProvider.At(profile, "/r"), "a.txt", EntryKind.File)], NewName = "b.txt" });
        string? question = null, reason = null;
        while (!job.State.IsFinished())
        {
            if (job.Decision is { Task.IsCompleted: false } decision)
            {
                if (decision.Request is ErrorRequest error) (question, reason) = (error.Title, error.Message);
                decision.Resolve(new Decision(DecisionAction.Skip));
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        var issue = Assert.Single(job.Issues);
        const string English = "Could not rename the item: An item named “b.txt” exists; nothing was renamed.";
        Assert.Equal(English, issue.Message.ToEnglish());
        Assert.NotEqual(English, issue.Message.ToString());
        Assert.Equal(SftpMsg.CouldNotRenameItem, question);
        Assert.Equal(SftpMsg.NameExistsNothingRenamed("b.txt"), reason);
        Assert.Equal("b", server.Read("/r/b.txt"));
    }
}
