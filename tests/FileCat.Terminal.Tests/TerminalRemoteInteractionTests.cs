using System.Collections.Concurrent;
using FileCat.Core.State;
using FileCat.Remote.Sftp;

namespace FileCat.Terminal.Tests;

public sealed class TerminalRemoteInteractionTests
{
    private static Task<T> OnWorker<T>(Func<T> run)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try { result.TrySetResult(run()); }
            catch (Exception error) { result.TrySetException(error); }
        }) { IsBackground = true }.Start();
        return result.Task;
    }

    private static RemoteProfile Profile => new() { Host = "example.test", User = "guest" };

    private static HostKeyCheck Unknown => new(HostKeyStatus.Unknown, "example.test", 22,
        "ssh-ed25519", "SHA256:shown", null, null);

    [Fact]
    public async Task Every_question_reaches_the_terminal_off_the_owner_thread_and_one_answered_until_exit_is_not_asked_again()
    {
        var scheduled = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(scheduled.Enqueue);
        var shown = new ConcurrentQueue<TerminalRemoteQuestion>();
        // On the owner thread a question would wait on itself: refused.
        using var remote = new TerminalRemoteInteraction(owner, () => true, shown.Enqueue, _ => { });
        Assert.Equal(HostKeyDecision.Reject, remote.DecideHostKey(Profile, Unknown));
        Assert.Empty(shown);
        // Before any Ctrl+L a question is no longer refused (H-18): the terminal receives it and decides whether it waits.
        int settled = 0;
        using var active = new TerminalRemoteInteraction(owner, () => true, shown.Enqueue, _ => { }, () => settled++);
        Task<HostKeyDecision> decision = OnWorker(() => active.DecideHostKey(Profile, Unknown));
        Assert.True(Pump());
        Assert.True(active.HasPendingQuestion);
        Assert.True(shown.TryDequeue(out var question));
        Assert.Equal("SHA256:shown", question.HostKey!.Fingerprint);
        // A second server's question is not held behind the first.
        var other = new RemoteProfile { Host = "other.test", User = "guest" };
        Task<HostKeyDecision> otherDecision = OnWorker(() => active.DecideHostKey(other,
            new HostKeyCheck(HostKeyStatus.Unknown, "other.test", 22, "ssh-ed25519", "SHA256:other", null, null)));
        Assert.True(Pump());
        Assert.True(shown.TryDequeue(out var second));
        Assert.Equal("SHA256:other", second.HostKey!.Fingerprint);
        Assert.True(second.TryAnswer(null));
        Assert.Equal(HostKeyDecision.Reject,
            await otherDecision.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.True(question.TryAnswer(new TerminalRemoteAnswer(Trust: HostKeyDecision.AcceptOnce)));
        Assert.Equal(HostKeyDecision.AcceptOnce,
            await decision.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        // Trusted until FileCat exits: the pool's next three connections with that key do not ask again.
        for (int i = 0; i < 3; i++)
            Assert.Equal(HostKeyDecision.AcceptOnce, await OnWorker(() => active.DecideHostKey(Profile, Unknown))
                .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Empty(shown);
        // A different key for the same server is asked about again, and a new session asks again.
        Task<HostKeyDecision> changed = OnWorker(() => active.DecideHostKey(Profile,
            new HostKeyCheck(HostKeyStatus.Changed, "example.test", 22, "ssh-ed25519", "SHA256:new", "SHA256:shown", null)));
        Assert.True(Pump());
        Assert.True(shown.TryDequeue(out var again));
        again.Cancel();
        Assert.Equal(HostKeyDecision.Reject, await changed.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        using var fresh = new TerminalRemoteInteraction(owner, () => true, shown.Enqueue, _ => { });
        Task<HostKeyDecision> asked = OnWorker(() => fresh.DecideHostKey(Profile, Unknown));
        Assert.True(Pump());
        Assert.True(shown.TryDequeue(out var freshQuestion));
        freshQuestion.Cancel();
        await asked.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        Assert.True(SpinWait.SpinUntil(() => { while (scheduled.TryDequeue(out var run)) run(); return settled > 0; },
            TimeSpan.FromSeconds(15)));
        owner.Stop();

        // Runs what the interaction posted to the owner, in order, until a question shows.
        bool Pump() => SpinWait.SpinUntil(() => { while (scheduled.TryDequeue(out var run)) run(); return !shown.IsEmpty; },
            TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Stopping_the_owner_or_disposing_the_session_rejects_waiting_questions()
    {
        var scheduled = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(scheduled.Enqueue);
        using var remote = new TerminalRemoteInteraction(owner, () => true, _ => throw new Exception("Unexpected presenter"), _ => { });
        Task<HostKeyDecision> decision = OnWorker(() => remote.DecideHostKey(Profile, Unknown));
        Assert.True(SpinWait.SpinUntil(() => !scheduled.IsEmpty, TimeSpan.FromSeconds(15)));
        owner.Stop();
        Assert.Equal(HostKeyDecision.Reject,
            await decision.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));

        var next = new OwnerDispatcher(_ => { });
        using var pending = new TerminalRemoteInteraction(next, () => true, _ => { }, _ => { });
        Task<HostKeyDecision> waiting = OnWorker(() => pending.DecideHostKey(Profile, Unknown));
        Assert.True(SpinWait.SpinUntil(() => pending.HasPendingQuestion, TimeSpan.FromSeconds(15)));
        pending.Dispose();
        Assert.Equal(HostKeyDecision.Reject,
            await waiting.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.False(pending.HasPendingQuestion);
        next.Stop();
    }

    [Fact]
    public async Task Password_answer_is_memory_only_and_cancel_is_a_null_answer()
    {
        var scheduled = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(scheduled.Enqueue);
        TerminalRemoteQuestion? shown = null;
        using var remote = new TerminalRemoteInteraction(owner, () => true, question => shown = question, _ => { });
        Task<SecretAnswer?> answer = OnWorker(() => remote.AskSecret(Profile, new SecretRequest(false, false, false)));
        Assert.True(SpinWait.SpinUntil(() => scheduled.TryDequeue(out var run) && Run(run), TimeSpan.FromSeconds(15)));
        Assert.NotNull(shown);
        Assert.True(shown.TryAnswer(new TerminalRemoteAnswer(Secret: "password")));
        Assert.Equal(new SecretAnswer("password", Save: false),
            await answer.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));

        shown = null;
        Task<SecretAnswer?> canceled = OnWorker(() => remote.AskSecret(Profile, new SecretRequest(false, true, false)));
        Assert.True(SpinWait.SpinUntil(() => scheduled.TryDequeue(out var run) && Run(run), TimeSpan.FromSeconds(15)));
        shown!.Cancel();
        Assert.Null(await canceled.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        owner.Stop();

        bool Run(Action action) { action(); return true; }
    }
}
