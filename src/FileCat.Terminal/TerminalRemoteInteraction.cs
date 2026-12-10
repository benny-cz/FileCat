using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Interactions;
using FileCat.Core.State;
using FileCat.Remote.Ftp;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal;

internal enum TerminalRemoteQuestionKind { HostKey, Certificate, PlainFtp, Secret, KeyboardInteractive }

internal sealed record TerminalRemoteAnswer(HostKeyDecision? Trust = null, string? Secret = null,
    IReadOnlyList<string>? Replies = null, bool? AllowPlain = null);

/// <summary>One typed background provider question. No answer is retained in the question after its waiter returns.</summary>
internal sealed class TerminalRemoteQuestion(TerminalRemoteQuestionKind kind, RemoteProfile profile)
{
    private readonly TaskCompletionSource<TerminalRemoteAnswer?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TerminalRemoteQuestionKind Kind { get; } = kind;
    internal RemoteProfile Profile { get; } = profile;
    internal HostKeyCheck? HostKey { get; init; }
    internal CertificateCheck? Certificate { get; init; }
    internal SecretRequest? Secret { get; init; }
    internal string Instruction { get; init; } = string.Empty;
    internal IReadOnlyList<(string Prompt, bool Echo)> Prompts { get; init; } = [];
    internal Task<TerminalRemoteAnswer?> Answer => _answer.Task;
    internal bool TryAnswer(TerminalRemoteAnswer? answer) => _answer.TrySetResult(answer);
    internal void Cancel() => _answer.TrySetResult(null);
}

/// <summary>
/// Moves a provider's synchronous background question to the terminal owner. The shared gate refuses a stopped host and
/// a question that would wait on the owner thread. Every other question reaches the terminal, which shows it at once
/// only while the person waits on that server and otherwise queues it (H-18); each question waits for its own answer, so
/// one waiting question holds no other back. A key or certificate trusted until FileCat exits is not asked about again
/// by the pool's other connections. The terminal may retain credentials in memory only.
/// </summary>
internal sealed class TerminalRemoteInteraction(OwnerDispatcher owner, Func<bool> canAsk,
    Action<TerminalRemoteQuestion> show, Action<string> inform, Action? settled = null) : IRemoteInteraction, IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, byte> _trustedUntilExit = new(StringComparer.Ordinal);
    private int _pendingQuestions;
    private volatile bool _disposed;

    /// <summary>A provider is awaiting admission or an answer; exit-when-idle must not retire it early.</summary>
    internal bool HasPendingQuestion => Volatile.Read(ref _pendingQuestions) != 0;

    public HostKeyDecision DecideHostKey(RemoteProfile profile, HostKeyCheck check)
    {
        // Trusted until exit: the pool's other connections to this server, with this key, do not ask again (H-18).
        string trusted = TrustKey("ssh", check.Host, check.Port, check.Fingerprint);
        if (_trustedUntilExit.ContainsKey(trusted)) return HostKeyDecision.AcceptOnce;
        var decision = Ask(new ProviderTrustRequest(ProviderTrustKind.SshHostKey, profile.Display,
                Changed: check.Status == HostKeyStatus.Changed),
            new(TerminalRemoteQuestionKind.HostKey, profile) { HostKey = check })?.Trust ?? HostKeyDecision.Reject;
        if (decision == HostKeyDecision.AcceptOnce) _trustedUntilExit.TryAdd(trusted, 0);
        return decision;
    }

    public SecretAnswer? AskSecret(RemoteProfile profile, SecretRequest request)
    {
        var answer = Ask(new ProviderSecretRequest(request.Passphrase ? ProviderSecretKind.SshKeyPassphrase
                : ProviderSecretKind.RemotePassword, profile.Display, Retry: request.Retry, CanSave: false),
            new TerminalRemoteQuestion(TerminalRemoteQuestionKind.Secret, profile) { Secret = request });
        return answer?.Secret is { } secret ? new SecretAnswer(secret, Save: false) : null;
    }

    public IReadOnlyList<string>? AnswerPrompts(RemoteProfile profile, string instruction,
        IReadOnlyList<(string Prompt, bool Echo)> prompts) => prompts.Count == 0 ? [] :
        Ask(new ProviderSecretRequest(ProviderSecretKind.KeyboardInteractive, profile.Display),
            new(TerminalRemoteQuestionKind.KeyboardInteractive, profile) { Instruction = instruction, Prompts = prompts })?.Replies;

    public HostKeyDecision DecideCertificate(RemoteProfile profile, CertificateCheck check)
    {
        string trusted = TrustKey("tls", check.Host, check.Port, check.Certificate.Sha256);
        if (_trustedUntilExit.ContainsKey(trusted)) return HostKeyDecision.AcceptOnce;
        var decision = Ask(new ProviderTrustRequest(ProviderTrustKind.TlsCertificate, profile.Display,
                Changed: check.Status == CertificateStatus.Changed),
            new(TerminalRemoteQuestionKind.Certificate, profile) { Certificate = check })?.Trust ?? HostKeyDecision.Reject;
        if (decision == HostKeyDecision.AcceptOnce) _trustedUntilExit.TryAdd(trusted, 0);
        return decision;
    }

    public bool AllowUnencrypted(RemoteProfile profile) =>
        Ask(new ProviderTrustRequest(ProviderTrustKind.UnencryptedFtp, profile.Display),
            new(TerminalRemoteQuestionKind.PlainFtp, profile))?.AllowPlain == true;

    public void Inform(RemoteProfile profile, string message) =>
        owner.TryPost(() => inform($"{profile.Display}: {message}"));

    private static string TrustKey(string kind, string host, int port, string fingerprint) =>
        string.Join('\n', kind, host.ToLowerInvariant(), port.ToString(CultureInfo.InvariantCulture), fingerprint);

    private TerminalRemoteAnswer? Ask(ProviderPromptRequest request, TerminalRemoteQuestion question)
    {
        // Every question reaches the terminal, which decides whether it shows at once or waits (H-18); before, a question
        // that came before the first Ctrl+L was refused and its connection failed.
        var answer = ProviderPromptGate.Ask(request, userInitiated: true, owner.CheckAccess(),
            () => !_disposed && canAsk(), () => Present(question), (TerminalRemoteAnswer?)null);
        return answer.Value;
    }

    private TerminalRemoteAnswer? Present(TerminalRemoteQuestion question)
    {
        Interlocked.Increment(ref _pendingQuestions);
        try
        {
            if (_stopping.IsCancellationRequested) return null;
            if (!owner.TryPost(() => show(question), question.Cancel)) return null;
            try { return question.Answer.WaitAsync(_stopping.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { return null; }
        }
        finally
        {
            if (Interlocked.Decrement(ref _pendingQuestions) == 0 && settled is not null)
                owner.TryPost(settled);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping.Cancel();
    }
}
