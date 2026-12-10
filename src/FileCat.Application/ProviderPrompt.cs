namespace FileCat.Interactions;

/// <summary>The kind of trust a provider needs before it connects.</summary>
public enum ProviderTrustKind
{
    SshHostKey,
    TlsCertificate,
    UnencryptedFtp,
}

/// <summary>The kind of secret a provider needs. The value is never held in a request.</summary>
public enum ProviderSecretKind
{
    RemotePassword,
    SshKeyPassphrase,
    KeyboardInteractive,
    ArchiveReadPassword,
    ArchiveWritePassword,
}

public abstract record ProviderPromptRequest(string Target);

public sealed record ProviderTrustRequest(ProviderTrustKind Kind, string Target, bool Changed = false)
    : ProviderPromptRequest(Target);

public sealed record ProviderSecretRequest(ProviderSecretKind Kind, string Target, bool Retry = false, bool CanSave = false)
    : ProviderPromptRequest(Target);

public enum ProviderPromptDisposition { Presented, Deferred, Refused }

public readonly record struct ProviderPromptAnswer<T>(ProviderPromptDisposition Disposition, T Value)
{
    public bool Presented => Disposition == ProviderPromptDisposition.Presented;
}

/// <summary>
/// One gate for background provider questions and passwords already entered in a reviewed archive form. It runs no
/// presenter on startup restore, cancellation, a stopped host or a synchronous question on its own UI thread. A host
/// closing while an answer is on screen discards that answer before a provider can use it.
/// </summary>
public static class ProviderPromptGate
{
    public static ProviderPromptAnswer<T> Ask<T>(ProviderPromptRequest request, bool userInitiated,
        bool synchronousOwnerThread, Func<bool> stillAvailable, Func<T> present, T refused)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stillAvailable);
        ArgumentNullException.ThrowIfNull(present);
        bool validKind = request switch
        {
            ProviderTrustRequest trust => Enum.IsDefined(trust.Kind),
            ProviderSecretRequest secret => Enum.IsDefined(secret.Kind),
            _ => false,
        };
        if (!validKind || string.IsNullOrWhiteSpace(request.Target) || request.Target.Length > 2048)
            return new(ProviderPromptDisposition.Refused, refused);
        if (!userInitiated) return new(ProviderPromptDisposition.Deferred, refused);
        if (synchronousOwnerThread || !stillAvailable()) return new(ProviderPromptDisposition.Refused, refused);
        T answer = present();
        bool admitted = false;
        try
        {
            admitted = stillAvailable();
            return admitted
                ? new(ProviderPromptDisposition.Presented, answer)
                : new(ProviderPromptDisposition.Refused, refused);
        }
        finally
        {
            if (!admitted && answer is IDisposable owned && !ReferenceEquals(answer, refused)) owned.Dispose();
        }
    }
}
