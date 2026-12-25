using FileCat.Interactions;

namespace FileCat.Application.Tests;

public sealed class ProviderPromptGateTests
{
    [Fact]
    public void Restored_connection_defers_trust_and_secret_questions_without_calling_the_presenter()
    {
        int calls = 0;
        ProviderPromptRequest[] questions =
        [
            new ProviderTrustRequest(ProviderTrustKind.SshHostKey, "user@server"),
            new ProviderTrustRequest(ProviderTrustKind.TlsCertificate, "user@server"),
            new ProviderTrustRequest(ProviderTrustKind.UnencryptedFtp, "user@server"),
            new ProviderSecretRequest(ProviderSecretKind.RemotePassword, "user@server"),
            new ProviderSecretRequest(ProviderSecretKind.SshKeyPassphrase, "user@server"),
            new ProviderSecretRequest(ProviderSecretKind.KeyboardInteractive, "user@server"),
        ];
        foreach (var question in questions)
        {
            var answer = ProviderPromptGate.Ask(question, userInitiated: false,
                synchronousOwnerThread: false, () => true, () => { calls++; return "answer"; }, "refused");
            Assert.Equal(ProviderPromptDisposition.Deferred, answer.Disposition);
            Assert.Equal("refused", answer.Value);
        }
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Stopped_host_and_owner_thread_refuse_before_a_provider_can_obtain_a_secret()
    {
        int calls = 0;
        foreach (bool ownerThread in new[] { true, false })
        {
            var answer = ProviderPromptGate.Ask(new ProviderSecretRequest(ProviderSecretKind.ArchiveReadPassword, "/tmp/private.7z"),
                userInitiated: true, synchronousOwnerThread: ownerThread, () => ownerThread,
                () => { calls++; return "secret"; }, "refused");
            Assert.Equal(ProviderPromptDisposition.Refused, answer.Disposition);
            Assert.Equal("refused", answer.Value);
        }
        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_password_returned_while_the_host_closes_is_disposed_and_never_admitted()
    {
        bool available = true;
        var password = new OwnedPassword();
        var answer = ProviderPromptGate.Ask(new ProviderSecretRequest(ProviderSecretKind.ArchiveWritePassword, "/tmp/new.7z"),
            userInitiated: true, synchronousOwnerThread: false, () => available,
            () => { available = false; return password; }, (OwnedPassword?)null);
        Assert.Equal(ProviderPromptDisposition.Refused, answer.Disposition);
        Assert.Null(answer.Value);
        Assert.True(password.Disposed);
    }

    [Fact]
    public void Canceling_a_secret_prompt_returns_no_secret_and_an_admitted_password_stays_owned_by_the_caller()
    {
        var request = new ProviderSecretRequest(ProviderSecretKind.ArchiveWritePassword, "/tmp/new.7z");
        var canceled = ProviderPromptGate.Ask<OwnedPassword?>(request, true, false, () => true,
            () => null, null);
        Assert.True(canceled.Presented);
        Assert.Null(canceled.Value);

        var password = new OwnedPassword();
        var admitted = ProviderPromptGate.Ask<OwnedPassword?>(request, true, false, () => true,
            () => password, null);
        Assert.True(admitted.Presented);
        Assert.Same(password, admitted.Value);
        Assert.False(password.Disposed);
        admitted.Value!.Dispose();
        Assert.True(password.Disposed);
    }

    private sealed class OwnedPassword : IDisposable
    {
        internal bool Disposed;
        public void Dispose() => Disposed = true;
    }
}
