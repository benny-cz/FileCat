using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Archives.MacOS;

/// <summary>
/// The parent side of the macOS archive boundary (route decision of 12 November 2026). It starts the sandbox launcher
/// beside the application with a fixed environment and fixed launch facts, and owns the worker's lifetime: the
/// cancellation pipe, a capped standard error and the memory monitor. macOS gives an ordinary user no hard memory
/// ceiling, so, as the owner's re-scoped gate allows, the parent samples the worker's physical footprint every
/// <see cref="SampleInterval"/> and stops the worker when it exceeds its budget. This is a sampled bound, not a ceiling:
/// between two samples the worker can exceed the budget by what it allocates in that time (about 12 MiB at 800 MiB/s in
/// the spike; up to about 120 MiB for a worker filling memory as fast as the machine allows at 10 ms). The monitor is a
/// thread of this process, so anything that stops this process's threads (a garbage collection pause, the machine
/// suspending this process) also pauses sampling: the overshoot then has no fixed bound. Managed allocations meet the
/// worker runtime's own heap limit first (DOTNET_GCHeapHardLimit, half the budget).
/// </summary>
internal sealed partial class MacArchiveProcess : IArchiveWorkerProcess
{
    /// <summary>The worker's physical footprint budget, as the Linux worker's memory cgroup limit.</summary>
    internal const long MemoryBudget = 768L << 20;
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(5);
    private readonly Process process;
    private readonly AnonymousPipeServerStream cancellation;
    private readonly long budget;
    // The kernel's CPU limit as the launcher sets it: RLIMIT_CPU in whole seconds, the allowance rounded up.
    private readonly TimeSpan kernelCpuLimit;
    private readonly Task<string> errorDrain;
    private readonly Stream input, output;
    private readonly Thread monitor;
    private readonly ManualResetEventSlim stopMonitor = new();
    private readonly object gate = new();
    private Task? disposing;
    private bool disposed;
    private uint finalExit;
    private TimeSpan cpu;
    private int errorExceeded, memoryExceeded;
    private long peak;
    private Exception? stopFailure;

    internal int ProcessId { get; }
    /// <summary>The highest footprint the monitor sampled.</summary>
    internal long PeakFootprint => Interlocked.Read(ref peak);
    internal Task<string> ErrorForQualification => errorDrain;
    public Stream Input => input;
    public Stream Output => output;
    public bool HasExited { get { lock (gate) return disposed || process.HasExited; } }
    public uint ExitCode { get { lock (gate) return disposed ? finalExit : unchecked((uint)process.ExitCode); } }
    public TimeSpan TotalProcessorTime
    {
        get
        {
            lock (gate)
            {
                if (!disposed) SampleCpu();
                return ReportedCpu(cpu, disposed ? finalExit : process.HasExited ? unchecked((uint)process.ExitCode) : (uint?)null, kernelCpuLimit);
            }
        }
    }

    /// <summary>The exit of a worker the kernel stopped at its CPU limit: SIGXCPU, which .NET reports as 128 + 24.</summary>
    internal const uint CpuLimitExit = 128 + 24;

    /// <summary>
    /// The processor time to report: the monitor's last <paramref name="sampled"/> time, or, for a worker the kernel stopped at
    /// its CPU limit, at least that limit. The kernel stops it only once it has spent the limit, while the last sample falls
    /// short by what the worker ran after it: compared with an allowance of whole seconds, the sample alone made such a
    /// worker an unavailable one (the review of the final candidate, finding 3). The launcher executes the worker in its own
    /// process, so the exit is the worker's.
    /// </summary>
    internal static TimeSpan ReportedCpu(TimeSpan sampled, uint? exitCode, TimeSpan kernelLimit) =>
        exitCode == CpuLimitExit && sampled < kernelLimit ? kernelLimit : sampled;
    public bool ErrorLimitExceeded => Volatile.Read(ref errorExceeded) != 0;
    public bool MemoryLimitExceeded => Volatile.Read(ref memoryExceeded) != 0;

    private MacArchiveProcess(Process process, AnonymousPipeServerStream cancellation, long budget, TimeSpan kernelCpuLimit)
    {
        this.process = process; this.cancellation = cancellation; this.budget = budget; this.kernelCpuLimit = kernelCpuLimit;
        ProcessId = process.Id;
        input = new ExitAwaitingInput(process.StandardInput.BaseStream, process);
        output = new ExitAwaitingOutput(process.StandardOutput.BaseStream, process);
        errorDrain = DrainError();
        monitor = new Thread(Monitor) { IsBackground = true, Name = "FileCat archive memory monitor" };
        monitor.Start();
    }

    /// <summary>
    /// Starts <paramref name="request"/> in the sandboxed worker of the application whose executable is
    /// <paramref name="executable"/> (desktop FileCat, terminal filecat-tui, or the boundary tests' probe),
    /// with the launcher beside it.
    /// </summary>
    internal static MacArchiveProcess Start(string executable, Guid nonce, TimeSpan cpuLimit, IReadOnlyList<string> request, long memoryBudget = MemoryBudget)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        ArgumentNullException.ThrowIfNull(request);
        if (nonce == Guid.Empty || cpuLimit < TimeSpan.FromSeconds(1) || cpuLimit > TimeSpan.FromHours(2) || memoryBudget < 64L << 20 ||
            request.Count is 0 or > MacArchiveIsolation.MaximumRequest || request.Any(a => a is null || a.Length > 4096 || a.IndexOf('\0') >= 0))
            throw new ArgumentException("A fixed bounded macOS archive launch is required.");
        if (Environment.IsPrivilegedProcess) throw MacArchiveIsolation.Unavailable("Archive workers are not started from an administrator process.");
        var (image, launcher) = ValidateBundle(executable);
        var start = new ProcessStartInfo(launcher)
        {
            WorkingDirectory = Path.GetDirectoryName(launcher)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        foreach (var (key, value) in new (string, string)[]
        {
            ("DOTNET_EnableDiagnostics", "0"), ("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1"),
            ("DOTNET_GCHeapHardLimit", "18000000"), ("TZ", "UTC"), ("LANG", "C"), ("LC_ALL", "C"), ("PATH", "/nonexistent"),
        }) start.Environment[key] = value;
        int kernelSeconds = checked((int)Math.Ceiling(cpuLimit.TotalSeconds));
        foreach (string argument in new[] { MacArchiveIsolation.LauncherArgument, image, nonce.ToString("D"),
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture), kernelSeconds.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(argument);
        foreach (string argument in request) start.ArgumentList.Add(argument);
        var cancellation = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        try
        {
            start.ArgumentList.Add(ArchiveWorkerCancellation.Argument); start.ArgumentList.Add(cancellation.GetClientHandleAsString());
            var process = Process.Start(start) ?? throw MacArchiveIsolation.Unavailable("The macOS archive worker did not start.");
            cancellation.DisposeLocalCopyOfClientHandle();
            return new(process, cancellation, memoryBudget, TimeSpan.FromSeconds(kernelSeconds));
        }
        catch { cancellation.Dispose(); throw; }
    }

    /// <summary>
    /// The executable and its launcher: exact local paths in one folder, owned by this user or root, writable by no one else.
    /// </summary>
    // Bundles found valid stay so for this process; availability is asked on keypresses.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> bundleProblems = new(StringComparer.Ordinal);

    /// <summary>Why no sandboxed worker can start from <paramref name="executable"/> (for example a missing launcher), or null.</summary>
    internal static string? BundleProblem(string executable) => bundleProblems.GetOrAdd(executable, path =>
    {
        try { ValidateBundle(path); return null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException) { return ex.Message; }
    });

    internal static (string Image, string Launcher) ValidateBundle(string executable)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable) || UnixFiles.RealPath(executable) != executable)
            throw MacArchiveIsolation.Unavailable("The macOS archive executable must be an exact local application path.");
        string folder = Path.GetDirectoryName(executable)!, image = Path.GetFileName(executable);
        if (image is not ("FileCat" or "filecat-tui" or "FileCat.WorkerProbe"))
            throw MacArchiveIsolation.Unavailable("The macOS archive worker runs only in FileCat's own executable.");
        string launcher = Path.Combine(folder, MacArchiveIsolation.LauncherFileName);
        // Owned by root, by this user, or by the account that owns the application this process runs (an app another user
        // dragged into /Applications belongs to that user, and whoever runs it already trusts that account), and writable
        // by no one else.
        uint user = GetUid();
        uint? installer = Environment.ProcessPath is { } running ? UnixFiles.Stat(running)?.Owner : null;
        foreach (string path in new[] { folder, executable, launcher })
        {
            var info = UnixFiles.Stat(path) ?? throw MacArchiveIsolation.Unavailable("The macOS archive worker launcher is missing from this application.");
            if (info.IsLink || (info.Owner != 0 && info.Owner != user && info.Owner != installer) || (info.Mode & 0x12) != 0 ||
                (path == folder ? !info.IsDirectory : !info.IsRegular))
                throw MacArchiveIsolation.Unavailable("The macOS archive worker launcher is not a private part of this application.");
        }
        return (image, launcher);
    }

    public void Kill()
    {
        lock (gate)
        {
            if (disposed) return;
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { } // Exited between the check and the signal.
            catch (System.ComponentModel.Win32Exception ex) { stopFailure ??= ex; }
        }
    }

    public void RequestCancellation() { lock (gate) { if (!disposed) cancellation.Dispose(); } }

    public ValueTask DisposeAsync()
    {
        // Finish runs outside the gate: for a worker that has already exited it completes synchronously, and it joins the
        // monitor, which takes the gate on every sample.
        lock (gate) return new(disposing ??= Task.Run(Finish));
    }

    private async Task Finish()
    {
        Kill();
        await process.WaitForExitAsync().ConfigureAwait(false);
        stopMonitor.Set(); monitor.Join();
        try { await errorDrain.ConfigureAwait(false); }
        finally
        {
            lock (gate) { SampleCpu(); finalExit = unchecked((uint)process.ExitCode); disposed = true; }
            cancellation.Dispose(); process.Dispose(); stopMonitor.Dispose();
        }
        if (stopFailure is not null) throw new IOException("The macOS archive worker could not be stopped.", stopFailure);
    }

    // Caller holds the gate. After exit the last sample stands (TotalProcessorTime reports at least the kernel's CPU limit for
    // a worker it stopped there).
    private void SampleCpu()
    {
        try { cpu = process.TotalProcessorTime; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private unsafe void Monitor()
    {
        ulong* usage = stackalloc ulong[64]; // rusage_info_v4 is 296 bytes
        while (!stopMonitor.Wait(SampleInterval))
        {
            bool sampled = ProcPidRusage(ProcessId, 4 /* RUSAGE_INFO_V4 */, usage) == 0;
            // .NET reaps the child before HasExited reports it, so a sample taken while it has not exited is this
            // worker's own: its process ID cannot have been reused yet.
            lock (gate) { if (disposed || process.HasExited) return; SampleCpu(); }
            if (!sampled) continue;
            long footprint = (long)Math.Min(usage[9] /* ri_phys_footprint */, long.MaxValue);
            long seen = Interlocked.Read(ref peak);
            while (footprint > seen && Interlocked.CompareExchange(ref peak, footprint, seen) != seen) seen = Interlocked.Read(ref peak);
            if (footprint > budget)
            {
                Volatile.Write(ref memoryExceeded, 1);
                Kill();
                return;
            }
        }
    }

    private async Task<string> DrainError()
    {
        byte[] buffer = new byte[4096]; using var retained = new MemoryStream(); int total = 0;
        while (true)
        {
            int count = await process.StandardError.BaseStream.ReadAsync(buffer).ConfigureAwait(false);
            if (count == 0) break;
            int keep = Math.Min(count, Math.Max(0, 16 * 1024 - checked((int)retained.Length)));
            if (keep > 0) retained.Write(buffer, 0, keep);
            total = Math.Min(65_537, total + count);
            if (total > 64 * 1024 && Interlocked.Exchange(ref errorExceeded, 1) == 0) Kill();
        }
        return Encoding.UTF8.GetString(retained.ToArray()); // qualification diagnostics only; never a product reason
    }

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUid();
    [LibraryImport("libc", EntryPoint = "proc_pid_rusage")]
    private static unsafe partial int ProcPidRusage(int pid, int flavor, void* buffer);

    /// <summary>
    /// How long the worker's streams wait for its exit when its output ends or its input breaks. XNU closes an exiting
    /// process's pipes before its exit can be collected, so a conversation that met the end of the output of a worker the
    /// kernel stopped at its CPU limit, or failed to write to its input, could ask for its processor time before the exit
    /// was known, and the session took the last sample, short of the limit, for a worker that was unavailable (the review
    /// of the F2 fixes, finding 3, and its verification, finding 3).
    /// </summary>
    internal static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(1);

    private static void AwaitExit(Process process)
    {
        try { process.WaitForExit(ExitWait); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static async ValueTask AwaitExitAsync(Process process, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(ExitWait);
        try { await process.WaitForExitAsync(wait.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>The worker's output, whose end waits up to <see cref="ExitWait"/> for the worker to exit.</summary>
    internal sealed class ExitAwaitingOutput(Stream inner, Process process) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Ended(inner.Read(buffer, offset, count), count);
        public override int Read(Span<byte> buffer) => Ended(inner.Read(buffer), buffer.Length);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0 && buffer.Length > 0) await AwaitExitAsync(process, cancellationToken).ConfigureAwait(false);
            return read;
        }

        private int Ended(int read, int asked)
        {
            if (read == 0 && asked > 0) AwaitExit(process);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// The worker's input, whose failed write or flush waits up to <see cref="ExitWait"/> for the worker to exit before
    /// it throws: the kernel's stop breaks the pipe as it closes the worker's end.
    /// </summary>
    internal sealed class ExitAwaitingInput(Stream inner, Process process) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            try { inner.Write(buffer, offset, count); }
            catch (IOException) { AwaitExit(process); throw; }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try { inner.Write(buffer); }
            catch (IOException) { AwaitExit(process); throw; }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (IOException) { await AwaitExitAsync(process, cancellationToken).ConfigureAwait(false); throw; }
        }

        public override void Flush()
        {
            try { inner.Flush(); }
            catch (IOException) { AwaitExit(process); throw; }
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            try { await inner.FlushAsync(cancellationToken).ConfigureAwait(false); }
            catch (IOException) { await AwaitExitAsync(process, cancellationToken).ConfigureAwait(false); throw; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>The macOS worker roles through <see cref="MacArchiveProcess"/>; see <see cref="Unix.UnixArchiveJobBackend"/>.</summary>
internal static class MacArchiveJobBackend
{
    internal static IArchiveJobBackend Create(ArchiveWriteFormat format, string executable, bool retainArtifacts = false)
    {
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("An absolute application worker is required.", nameof(executable));
        IArchiveWorkerProcess Start(Guid nonce, TimeSpan cpu, string role) => MacArchiveProcess.Start(executable, nonce, cpu, [role, nonce.ToString("D")]);
        return Unix.UnixArchiveJobBackend.Create(format,
            (nonce, cpu) => Start(nonce, cpu, "archive-assess-v2"),
            (nonce, cpu) => Start(nonce, cpu, "archive-transform-v2"),
            (nonce, cpu) => Start(nonce, cpu, "archive-verify-v2"),
            _ => !OperatingSystem.IsMacOS() ? ArchiveJobAvailability.Unqualified
                : MacArchiveProcess.BundleProblem(executable) is { } problem ? new(false, problem) : ArchiveJobAvailability.Ready, retainArtifacts);
    }
}
