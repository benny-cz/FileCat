using System.ComponentModel;
using FileCat.Core.Archives;
using FileCat.Core.Archives.MacOS;

namespace FileCat.Core.Tests;

public sealed class ArchiveWorkerSessionDiagnosticsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    [Fact]
    public async Task Controlled_child_CPU_observation_remains_valid_at_the_process_exit_boundary()
    {
        await using var child = ArchiveAssessmentClientTests.Child.Start(Guid.NewGuid(), "exit0");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!child.HasExited) await Task.Delay(10, timeout.Token);
        Assert.Equal(0u, child.ExitCode);
        Assert.True(child.TotalProcessorTime >= TimeSpan.Zero);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_native_monitor_observation_retains_its_cause_and_releases_only_after_reaping(bool exitObservation)
    {
        var cause = new Win32Exception(5, "Owned diagnostic native observation."); var queue = new ArchiveWorkerQueue();
        var process = new Controlled { ObservationFailure = cause, FailExitObservation = exitObservation };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Run(process, queue, () => 7));
        Assert.Equal(ArchiveWriteReason.WorkerUnavailable, error.Reason); Assert.Same(cause, error.InnerException);
        Assert.Equal("monitor", error.Data["archiveWorkerPhase"]); Assert.True(process.Killed); Assert.True(process.Disposed);
        var next = new Controlled { Exited = true }; Assert.Equal(7, await Run(next, queue, () => 7)); Assert.True(next.Disposed);
    }
    [Theory]
    [InlineData(7u, false)]
    [InlineData(0u, true)]
    public async Task Terminal_rejection_keeps_exact_exit_and_diagnostic_facts(uint exit, bool diagnostics)
    {
        var process = new Controlled { Exited = true, ExitCode = exit, ErrorLimitExceeded = diagnostics };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Run(process, new(), () => 7));
        Assert.Equal("terminal", error.Data["archiveWorkerPhase"]); Assert.Equal(exit, error.Data["archiveWorkerExitCode"]);
        Assert.Equal(diagnostics, error.Data["archiveWorkerDiagnosticsExceeded"]); Assert.True(process.Disposed);
    }
    [Fact]
    public async Task Conversation_IO_failure_is_distinct_from_a_native_monitor_or_terminal_failure()
    {
        var cause = new IOException("Owned conversation failure."); var process = new Controlled();
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => Run(process, new(), () => throw cause));
        Assert.Same(cause, error.InnerException); Assert.Equal("conversation", error.Data["archiveWorkerPhase"]); Assert.True(process.Disposed);
    }
    private static Task<int> Run(Controlled process, ArchiveWorkerQueue queue, Func<int> conversation) => ArchiveWorkerSession.RunAsync(
        (_, _) => process, queue, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), (_, _, _) => conversation(), Ct);

    // A worker's start, up to its first progress, has the start-up allowance: a cold start slower than the idle allowance
    // (the installed route of 3 December 2026) completes. The idle allowance applies after the first progress.
    [Fact]
    public async Task A_start_slower_than_the_idle_allowance_completes_within_the_startup_allowance()
    {
        var process = new Controlled();
        int result = await ArchiveWorkerSession.RunAsync((_, _) => process, new(), TimeSpan.FromSeconds(30),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1), (_, _, progress) =>
            {
                Thread.Sleep(600); // the cold start: no progress for six idle allowances
                progress();
                process.Exited = true; return 7;
            }, Ct, startup: TimeSpan.FromSeconds(20));
        // Under an idle clock counted from launch, the monitor stopped this worker and the session threw.
        Assert.Equal(7, result); Assert.True(process.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_worker_out_of_time_is_stopped_as_a_worker_timeout_not_a_resource_refusal(bool started)
    {
        var process = new Controlled();
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => ArchiveWorkerSession.RunAsync<int>((_, _) => process, new(),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1), (_, _, progress) =>
            {
                if (started) progress();
                // A stalled worker: its conversation ends only when the monitor stops it, as a pipe read would.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!process.Killed && clock.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(5);
                throw new IOException("The stopped worker's pipe closed.");
            }, Ct, startup: started ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(400)));
        Assert.Equal(ArchiveWriteReason.WorkerUnavailable, error.Reason);
        Assert.Equal(started ? "idle" : "startup", error.Data["archiveWorkerPhase"]);
        Assert.Contains(started ? "made no progress within its idle allowance" : "did not start within its start-up allowance",
            error.Message, StringComparison.Ordinal);
        Assert.Equal("FileCat stopped processing this archive safely. No replacement was published.",
            ArchiveWriteMessages.ForUser(error, ArchiveWriteFormat.Zip, null));
        Assert.True(process.Killed); Assert.True(process.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CPU_and_memory_overruns_stay_resource_refusals(bool memory)
    {
        var process = new Controlled { Cpu = memory ? TimeSpan.Zero : TimeSpan.FromSeconds(5), MemoryExceeded = memory };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => ArchiveWorkerSession.RunAsync<int>((_, _) => process, new(),
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), (_, _, progress) =>
            {
                progress();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!process.Killed && clock.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(5);
                throw new IOException("The stopped worker's pipe closed.");
            }, Ct));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.True(process.Killed); Assert.True(process.Disposed);
    }

    // The kernel's CPU limit stops a worker at its allowance, possibly between two of the monitor's samples: the conversation
    // breaks off, or the worker ends with a non-zero code. Either is the CPU allowance, not a stopped worker (the review of
    // 3 December 2026).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_worker_the_kernel_stopped_at_its_CPU_allowance_is_a_resource_refusal(bool completed)
    {
        var process = new Controlled { Exited = true, ExitCode = 137, Cpu = TimeSpan.FromSeconds(30) };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => ArchiveWorkerSession.RunAsync<int>((_, _) => process, new(),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1),
            (_, _, _) => completed ? 7 : throw new EndOfStreamException("The stopped worker's output ended."), Ct));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Contains("CPU allowance", error.Message, StringComparison.Ordinal);
        Assert.True(process.Disposed);
    }

    // On macOS the kernel stops the worker at its CPU limit with SIGXCPU (exit 152), while the parent's last CPU sample falls
    // short of the limit by what the worker ran after it; at an allowance of whole seconds (the cap, or an input of a multiple
    // of 512 KiB) the sample alone made the worker an unavailable one (the review of the final candidate, finding 3).
    // MacArchiveProcess reports such a worker's time as at least its kernel limit, and the session then refuses for the
    // allowance, whether the conversation broke off or completed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_macOS_worker_stopped_at_its_CPU_limit_short_of_its_last_sample_is_a_resource_refusal(bool completed)
    {
        TimeSpan allowance = TimeSpan.FromSeconds(2), sampled = allowance - TimeSpan.FromMilliseconds(4);
        Assert.Equal(allowance, MacArchiveProcess.ReportedCpu(sampled, MacArchiveProcess.CpuLimitExit, allowance));
        var process = new Controlled
        {
            Exited = true, ExitCode = MacArchiveProcess.CpuLimitExit,
            Cpu = MacArchiveProcess.ReportedCpu(sampled, MacArchiveProcess.CpuLimitExit, allowance),
        };
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => ArchiveWorkerSession.RunAsync<int>((_, _) => process, new(),
            allowance, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1),
            (_, _, _) => completed ? 7 : throw new EndOfStreamException("The stopped worker's output ended."), Ct));
        Assert.Equal(ArchiveWriteReason.BudgetExceeded, error.Reason);
        Assert.Contains("CPU allowance", error.Message, StringComparison.Ordinal);
        Assert.True(process.Disposed);
    }

    // Only the kernel's CPU stop raises the reported time, and never above what was sampled: another exit (a stop by the
    // parent, a crash, a signal of another limit) or a running worker keeps its sample.
    [Theory]
    [InlineData(1996, 152u, 2000, 2000)]
    [InlineData(2000, 152u, 2000, 2000)]
    [InlineData(2600, 152u, 2000, 2600)]
    [InlineData(1996, 137u, 2000, 1996)]
    [InlineData(1996, 153u, 2000, 1996)]
    [InlineData(1996, 0u, 2000, 1996)]
    [InlineData(1996, null, 2000, 1996)]
    public void A_macOS_worker_reports_at_least_its_kernel_CPU_limit_only_when_that_limit_stopped_it(int sampledMs, uint? exit, int limitMs, int reportedMs)
    {
        Assert.Equal(152u, MacArchiveProcess.CpuLimitExit);
        Assert.Equal(TimeSpan.FromMilliseconds(reportedMs),
            MacArchiveProcess.ReportedCpu(TimeSpan.FromMilliseconds(sampledMs), exit, TimeSpan.FromMilliseconds(limitMs)));
    }

    [Fact]
    public async Task Cancellation_exit_observation_failure_still_reaps_and_keeps_the_queue_until_disposal_finishes()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var process = new CancellationFault { FailObservation = true }; var queue = new ArchiveWorkerQueue();
        Task run = ArchiveWorkerSession.RunAsync((_, _) => process, queue, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30),
            TimeSpan.FromMinutes(1), (_, _, _) => { cancellation.Cancel(); return 7; }, cancellation.Token);
        await process.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var pending = queue.EnterAsync(Ct).AsTask(); Assert.False(pending.IsCompleted);
        process.Reap.SetResult();
        var error = await Assert.ThrowsAsync<ArchiveWriteException>(() => run);
        Assert.Equal("cancellation", error.Data["archiveWorkerPhase"]); Assert.Same(process.Cause, error.InnerException);
        Assert.True(process.Disposed); using var next = await pending;
    }

    [Fact]
    public async Task Native_signal_and_stop_failures_do_not_throw_from_the_UI_cancellation_callback()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var process = new CancellationFault { FailSignalAndStop = true }; process.Reap.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveWorkerSession.RunAsync((_, _) => process, new(),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), (_, _, _) =>
            { Assert.Null(Record.Exception(() => cancellation.Cancel())); return 7; }, cancellation.Token));
        Assert.True(process.Disposed);
    }

    private sealed class CancellationFault : IArchiveWorkerProcess
    {
        internal readonly Win32Exception Cause = new(5, "Owned cancellation observation failure.");
        internal readonly TaskCompletionSource Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously), Reap = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool FailObservation, FailSignalAndStop, Disposed;
        private bool signaled, exited;
        public Stream Input => Stream.Null; public Stream Output => Stream.Null;
        public bool HasExited => Disposed || (signaled && FailObservation ? throw Cause : exited);
        public uint ExitCode => 0; public TimeSpan TotalProcessorTime => TimeSpan.Zero; public bool ErrorLimitExceeded => false;
        public void RequestCancellation() { signaled = true; if (FailSignalAndStop) throw Cause; }
        public void Kill() { exited = true; if (FailSignalAndStop) throw new Win32Exception(6, "Owned cancellation stop failure."); }
        public async ValueTask DisposeAsync() { Disposing.SetResult(); await Reap.Task; Disposed = true; }
    }
    private sealed class Controlled : IArchiveWorkerProcess
    {
        internal volatile bool Exited, Killed, Disposed;
        internal Exception? ObservationFailure;
        internal bool FailExitObservation;
        internal TimeSpan Cpu { get; init; }
        internal bool MemoryExceeded { get; init; }
        public Stream Input => Stream.Null; public Stream Output => Stream.Null;
        public bool HasExited => !Killed && ObservationFailure is not null && FailExitObservation ? throw ObservationFailure : Exited;
        public uint ExitCode { get; init; }
        public TimeSpan TotalProcessorTime => ObservationFailure is not null && !FailExitObservation ? throw ObservationFailure : Cpu;
        public bool ErrorLimitExceeded { get; init; }
        public bool MemoryLimitExceeded => MemoryExceeded;
        public void Kill() { Killed = true; Exited = true; }
        public ValueTask DisposeAsync() { Kill(); Disposed = true; return ValueTask.CompletedTask; }
    }
}
