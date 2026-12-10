using System.Diagnostics;

namespace FileCat.Core.Archives;

/// <summary>One queue-owned native worker lifetime, including final diagnostics/accounting and actual reaping.</summary>
internal static class ArchiveWorkerSession
{
    internal static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(2);

    /// <summary>
    /// From a worker's launch to its first protocol progress (its conversation reports progress once the worker's hello is
    /// valid); the idle allowance applies from then on. A confined worker's first start can take longer than the idle
    /// allowance: on a busy computer antivirus software scans the application's newly installed files as the worker loads
    /// them (the installed route of 3 December 2026 waited over 30 seconds before its first worker's hello).
    /// </summary>
    internal static readonly TimeSpan StartupAllowance = TimeSpan.FromMinutes(2);

    internal static async Task<T> RunAsync<T>(Func<Guid, TimeSpan, IArchiveWorkerProcess> launch, ArchiveWorkerQueue queue,
        TimeSpan cpu, TimeSpan idle, TimeSpan wall, Func<Guid, IArchiveWorkerProcess, Action, T> conversation, CancellationToken ct,
        TimeSpan? startup = null)
    {
        if (startup is { } given && given <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(startup));
        // The start-up allowance is never shorter than the idle allowance that follows it.
        TimeSpan startupLimit = (startup ?? StartupAllowance) > idle ? startup ?? StartupAllowance : idle;
        using var reservation = await queue.EnterAsync(ct).ConfigureAwait(false); Guid nonce = Guid.NewGuid();
        var process = await Task.Run(() => launch(nonce, cpu), ct).ConfigureAwait(false);
        using var stop = new CancellationTokenSource();
        // progress stays 0 until the conversation first reports progress: until then the start-up allowance applies.
        long began = Stopwatch.GetTimestamp(), progress = 0; ArchiveWriteException? monitorFailure = null;
        long cancellationBegan = 0;
        using var cancellation = ct.Register(SignalCancellation);
        Task watch = Watch(); bool disposed = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            var result = await Task.Run(() => conversation(nonce, process, () => Volatile.Write(ref progress, Stopwatch.GetTimestamp())), CancellationToken.None).ConfigureAwait(false);
            while (!process.HasExited)
            {
                ct.ThrowIfCancellationRequested(); if (Volatile.Read(ref monitorFailure) is { } failure) throw failure;
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested(); if (Volatile.Read(ref monitorFailure) is { } terminal) throw terminal;
            await Finish().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested(); if (Volatile.Read(ref monitorFailure) is { } final) throw final;
            // The kernel's limit (RLIMIT_CPU of the whole seconds on Unix, the job's user time on Windows) stops a worker at its
            // allowance, so a worker at its allowance has exceeded it, as one past it has.
            if (process.TotalProcessorTime >= cpu) throw new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, "The archive worker exceeded its CPU allowance.");
            if (process.MemoryLimitExceeded) throw new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, "The archive worker exceeded its memory allowance.");
            uint exitCode = process.ExitCode; bool diagnosticsExceeded = process.ErrorLimitExceeded;
            if (exitCode != 0 || diagnosticsExceeded)
            {
                var error = Unavailable("terminal"); error.Data["archiveWorkerExitCode"] = exitCode;
                error.Data["archiveWorkerDiagnosticsExceeded"] = diagnosticsExceeded; throw error;
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested(); if (Volatile.Read(ref monitorFailure) is { } failure) throw failure;
            // A footprint stop ends the conversation abruptly; say why rather than that the worker stopped.
            if (process.MemoryLimitExceeded)
                throw new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, "The archive worker exceeded its memory allowance.", ex);
            // So does the kernel's CPU limit, which can stop the worker between two of the monitor's samples.
            if (CpuSpent())
                throw new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, "The archive worker exceeded its CPU allowance.", ex);
            if (ex is ArchiveWriteException) throw; throw Unavailable("conversation", ex);
        }
        finally { if (!disposed) await Finish().ConfigureAwait(false); }

        bool CpuSpent()
        {
            try { return process.TotalProcessorTime >= cpu; }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
        }

        async Task Finish()
        {
            try
            {
                if (ct.IsCancellationRequested)
                {
                    SignalCancellation();
                    // Keep the queue reservation and monitor alive throughout the grace and actual reaping. Never
                    // accept a late successful receipt after cancellation, even when the cooperative exit is zero.
                    while (!process.HasExited && !GraceExpired()) await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
                    if (!process.HasExited) process.Kill();
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            { throw Unavailable("cancellation", ex); }
            finally
            {
                stop.Cancel();
                try { try { await watch.ConfigureAwait(false); } catch (OperationCanceledException) { } }
                finally { await process.DisposeAsync().ConfigureAwait(false); disposed = true; }
            }
        }
        async Task Watch()
        {
            while (!stop.IsCancellationRequested)
            {
                ArchiveWriteException? failure = null;
                try
                {
                    if (process.HasExited) return;
                    if (GraceExpired()) { process.Kill(); return; }
                    long last = Volatile.Read(ref progress);
                    // A worker out of time is a stopped worker (the plan's "worker timeout", §11.7), not an archive that needs
                    // more than the resource policy allows: before its first progress the start-up allowance applies.
                    if (Stopwatch.GetElapsedTime(began) > wall) failure = TimedOut("wall");
                    else if (last == 0 ? Stopwatch.GetElapsedTime(began) > startupLimit : Stopwatch.GetElapsedTime(last) > idle)
                        failure = TimedOut(last == 0 ? "startup" : "idle");
                    else if (process.TotalProcessorTime > cpu || process.ErrorLimitExceeded || process.MemoryLimitExceeded)
                        failure = new(ArchiveWriteReason.BudgetExceeded, "The archive worker exceeded its CPU, memory or output allowance.");
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { failure = Unavailable("monitor", ex); }
                if (failure is not null) { Interlocked.CompareExchange(ref monitorFailure, failure, null); process.Kill(); return; }
                await Task.Delay(10, stop.Token).ConfigureAwait(false);
            }
        }
        bool GraceExpired()
        {
            long signaled = Volatile.Read(ref cancellationBegan);
            return signaled != 0 && Stopwatch.GetElapsedTime(signaled) >= CancellationGrace;
        }
        void SignalCancellation()
        {
            if (Interlocked.CompareExchange(ref cancellationBegan, Stopwatch.GetTimestamp(), 0) != 0) return;
            try { process.RequestCancellation(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                Interlocked.CompareExchange(ref monitorFailure, Unavailable("cancellation", ex), null);
                try { process.Kill(); }
                catch (Exception stopError) when (stopError is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                { monitorFailure!.Data["archiveWorkerCancellationStopFailure"] = stopError; }
            }
        }
    }
    private static ArchiveWriteException TimedOut(string phase)
    {
        string what = phase switch
        {
            "startup" => "did not start within its start-up allowance",
            "idle" => "made no progress within its idle allowance",
            _ => "ran longer than its total time allowance",
        };
        var error = new ArchiveWriteException(ArchiveWriteReason.WorkerUnavailable,
            "The archive worker " + what + " and was stopped. The archive remains unchanged.");
        error.Data["archiveWorkerPhase"] = phase; return error;
    }
    private static ArchiveWriteException Unavailable(string phase, Exception? cause = null)
    {
        const string message = "The archive worker stopped or its boundary could not be monitored. The archive remains unchanged.";
        var error = cause is null ? new ArchiveWriteException(ArchiveWriteReason.WorkerUnavailable, message) : new(ArchiveWriteReason.WorkerUnavailable, message, cause);
        error.Data["archiveWorkerPhase"] = phase; return error;
    }
}
