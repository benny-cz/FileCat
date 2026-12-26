using System.Diagnostics;
using FileCat.Core.Archives.MacOS;

namespace FileCat.Core.Tests;

// These tests need the pipe end their child closed to have no other holder. Twice, with the whole Core suite running in
// parallel on the 8-core macOS CI runner, a write to a child's closed input succeeded, so some other process still held
// its read end; neither test failed alone, and a probe of concurrent process starts did not reproduce it. They run
// alone, after the parallel collections, where no other test starts a process.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessDescriptorIsolationCollection
{
    public const string Name = "Process descriptor isolation";
}

[Collection(ProcessDescriptorIsolationCollection.Name)]
public sealed class MacArchiveExitWaitTests
{
    // The worker's streams wait for its exit when its output ends or its input breaks (the review of the F2 fixes and its
    // verification, finding 3): a shell stands in for a worker the kernel stops at its CPU limit (SIGXCPU) some time after
    // its pipe closed. Without the wait the read ends, or the write fails, while the child still runs. Any Unix runs them:
    // macOS as the worker ends there (its launcher dumps no core), Linux with an exit status, since a SIGXCPU death dumps
    // core there through the system's crash reporter, which holds the exit longer than the wait.
    [Fact]
    public void The_end_of_a_workers_output_waits_for_its_exit()
    {
        using var child = Child("exec 1>&-; sleep 0.3; " + Stop);
        using var output = new MacArchiveProcess.ExitAwaitingOutput(child.StandardOutput.BaseStream, child);
        Assert.Equal(0, output.Read(new byte[16]));
        Assert.True(child.HasExited);
        Assert.Equal(Stopped, unchecked((uint)child.ExitCode));
    }

    [Fact]
    public async Task The_end_of_a_workers_output_waits_for_its_exit_when_read_asynchronously()
    {
        using var child = Child("exec 1>&-; sleep 0.3; " + Stop);
        using var output = new MacArchiveProcess.ExitAwaitingOutput(child.StandardOutput.BaseStream, child);
        Assert.Equal(0, await output.ReadAsync(new byte[16], TestContext.Current.CancellationToken));
        Assert.True(child.HasExited);
        Assert.Equal(Stopped, unchecked((uint)child.ExitCode));
    }

    [Fact]
    public void A_worker_that_closes_its_output_and_runs_on_is_waited_for_no_longer_than_the_exit_wait()
    {
        using var child = Child("exec 1>&-; sleep 30");
        try
        {
            var watch = Stopwatch.StartNew();
            using var output = new MacArchiveProcess.ExitAwaitingOutput(child.StandardOutput.BaseStream, child);
            Assert.Equal(0, output.Read(new byte[16]));
            Assert.InRange(watch.Elapsed, MacArchiveProcess.ExitWait - TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(10));
            Assert.False(child.HasExited);
        }
        finally { child.Kill(entireProcessTree: true); child.WaitForExit(); }
    }

    [Fact]
    public void A_failed_write_to_a_workers_input_waits_for_its_exit()
    {
        using var child = Child("exec 0<&-; echo closed; sleep 0.3; " + Stop, input: true);
        Assert.Equal("closed", child.StandardOutput.ReadLine());
        using var input = new MacArchiveProcess.ExitAwaitingInput(child.StandardInput.BaseStream, child);
        Assert.Throws<IOException>(() => { input.Write(new byte[64 * 1024]); input.Flush(); });
        Assert.True(child.HasExited);
        Assert.Equal(Stopped, unchecked((uint)child.ExitCode));
    }

    [Fact]
    public async Task A_failed_asynchronous_write_to_a_workers_input_waits_for_its_exit()
    {
        using var child = Child("exec 0<&-; echo closed; sleep 0.3; " + Stop, input: true);
        Assert.Equal("closed", await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
        using var input = new MacArchiveProcess.ExitAwaitingInput(child.StandardInput.BaseStream, child);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await input.WriteAsync(new byte[64 * 1024], TestContext.Current.CancellationToken);
            await input.FlushAsync(TestContext.Current.CancellationToken);
        });
        Assert.True(child.HasExited);
        Assert.Equal(Stopped, unchecked((uint)child.ExitCode));
    }

    // How the stand-in ends, and the exit it reports.
    private static string Stop => OperatingSystem.IsMacOS() ? "kill -24 $$" : "exit 9";
    private static uint Stopped => OperatingSystem.IsMacOS() ? MacArchiveProcess.CpuLimitExit : 9u;

    // A shell child running the script without a core dump, its output (and input, when asked) redirected.
    private static Process Child(string script, bool input = false)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix processes and signals.");
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardInput = input, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("ulimit -c 0; " + script);
        return Process.Start(start) ?? throw new InvalidOperationException("The child shell did not start.");
    }
}
