using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Remote.Tests;

/// <summary>
/// A saved password in a locked keyring or keychain: once the person declines to unlock it, the password prompt and the
/// log say that it is locked (O25), and nothing asks to unlock it before anyone has started working (O26).
/// </summary>
public sealed class LockedSecretStoreTests : IDisposable
{
    private const string Locked = "The test keyring is locked.";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filecat-remote-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSftpServer _server = new();
    private readonly LockableStore _store = new();
    private readonly Person _person = new();
    private readonly RemoteProfile _profile = new() { Name = "Saved", Host = "files.example", User = "user", SaveSecret = true };

    public LockedSecretStoreTests()
    {
        Directory.CreateDirectory(_dir);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _store.Values[_profile.SecretKey] = _server.Password;
        // The server is known already, as a restored panel's is.
        using var first = Start();
        first.Lease(_profile.Id, Ct).Dispose();
        _server.Connects = 0;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>A store that asks to be unlocked, as a desktop keyring does.</summary>
    private sealed class LockableStore : ISecretStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool IsLocked { get; set; }
        public bool PersonUnlocks { get; set; }
        public string? Fails { get; set; }
        public int TimesAsked { get; private set; }
        public bool IsPersistent => true;

        public string? Read(string key)
        {
            if (Fails is { } problem) throw Fault.New<IOException>(LocalizedText.Rendered(problem));
            if (IsLocked)
            {
                TimesAsked++;
                IsLocked = !PersonUnlocks;
            }
            return ReadWithoutAsking(key);
        }

        public string? ReadWithoutAsking(string key) =>
            IsLocked ? throw new SecretStoreLockedException(LocalizedText.Rendered(Locked)) : Values.GetValueOrDefault(key);

        public void Write(string key, string secret, string? label = null) => Values[key] = secret;
        public void Delete(string key) => Values.Remove(key);
    }

    /// <summary>Types the given passwords; while nobody has started working, every question is deferred.</summary>
    private sealed class Person : IRemoteInteraction
    {
        public bool AsksNow { get; set; } = true;
        public Queue<string> Types { get; } = new();
        public List<SecretRequest> Asked { get; } = [];

        private void Defer()
        {
            if (!AsksNow) throw new PromptDeferredException("Not connected yet.");
        }

        public HostKeyDecision DecideHostKey(RemoteProfile profile, HostKeyCheck check)
        {
            Defer();
            return HostKeyDecision.AcceptAndRemember;
        }

        public SecretAnswer? AskSecret(RemoteProfile profile, SecretRequest request)
        {
            Defer();
            Asked.Add(request);
            return Types.TryDequeue(out string? typed) ? new SecretAnswer(typed, Save: false) : null;
        }

        public IReadOnlyList<string>? AnswerPrompts(RemoteProfile profile, string instruction, IReadOnlyList<(string Prompt, bool Echo)> prompts) => null;
    }

    /// <summary>Someone presses a key while the server is being reached.</summary>
    private sealed class ConnectorSomeoneWorksDuring(FakeSftpServer server, Person person) : ISftpConnector
    {
        public ISftpChannel Connect(RemoteProfile profile, ConnectContext context, CancellationToken ct)
        {
            person.AsksNow = true;
            return new FakeConnector(server).Connect(profile, context, ct);
        }
    }

    /// <summary>FileCat's connections after a start: nothing typed earlier is known.</summary>
    private SftpConnections Start(ISftpConnector? connector = null) =>
        new(id => id == _profile.Id ? _profile : null, connector ?? new FakeConnector(_server),
            new HostKeyTrust(Path.Combine(_dir, "known_hosts"), []), _store, _person);

    [Fact]
    public void A_keyring_that_stays_locked_is_named_in_the_password_prompt_and_in_the_log()
    {
        using (ProcessAuthority.Assume(elevatedOrRoot: false)) AppLog.Initialize(Path.Combine(_dir, "log"));
        _store.IsLocked = true;
        _person.Types.Enqueue("mistyped");
        _person.Types.Enqueue(_server.Password);
        using var connections = Start();
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Equal(1, _store.TimesAsked);
        Assert.Equal(Locked, _person.Asked[0].SavedProblem?.ToString());
        // The question after a rejected password is about that password only.
        Assert.Equal((true, (string?)null), (_person.Asked[1].Retry, _person.Asked[1].SavedProblem?.ToString()));
        Assert.Equal(2, _person.Asked.Count);
        Assert.Contains(File.ReadAllLines(AppLog.CurrentLogFile), line => line.Contains(Locked, StringComparison.Ordinal));
    }

    [Fact]
    public void Any_other_failure_of_the_store_is_named_in_the_password_prompt()
    {
        _store.Fails = "The test keyring did not answer within 2 minutes.";
        _person.Types.Enqueue(_server.Password);
        using var connections = Start();
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Equal(_store.Fails, Assert.Single(_person.Asked).SavedProblem?.ToString());
    }

    [Fact]
    public void A_password_that_was_never_saved_is_asked_for_without_a_problem()
    {
        _store.Values.Clear();
        _person.Types.Enqueue(_server.Password);
        using var connections = Start();
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Null(Assert.Single(_person.Asked).SavedProblem);
    }

    [Fact]
    public void Nothing_asks_to_unlock_before_anyone_works_and_the_first_retry_does()
    {
        _store.IsLocked = _store.PersonUnlocks = true;
        _person.AsksNow = false;
        using var connections = Start();
        Assert.Throws<PromptDeferredException>(() => connections.Lease(_profile.Id, Ct));
        Assert.Equal((0, 0), (_store.TimesAsked, _server.Connects));
        // Someone presses Ctrl+R: the keyring asks, and the saved password connects without another question.
        _person.AsksNow = true;
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Equal((1, 1), (_store.TimesAsked, _server.Connects));
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public void An_unlocked_keyring_connects_a_restored_panel_by_itself()
    {
        _person.AsksNow = false;
        using var connections = Start();
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Equal((0, 1), (_store.TimesAsked, _server.Connects));
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public void Someone_who_starts_working_while_it_connects_is_asked_to_unlock_instead_of_for_the_password()
    {
        _store.IsLocked = _store.PersonUnlocks = true;
        _person.AsksNow = false;
        using var connections = Start(new ConnectorSomeoneWorksDuring(_server, _person));
        connections.Lease(_profile.Id, Ct).Dispose();
        Assert.Equal((1, 1), (_store.TimesAsked, _server.Connects));
        Assert.Empty(_person.Asked);
    }
}
