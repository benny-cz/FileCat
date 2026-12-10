using System.Diagnostics;

namespace FileCat.Platform.Windows.Shell;

/// <summary>
/// Exit polling for a helper process that never reaches the process handle after the helper was disposed. A verifier
/// that gives up on a conversation (time limit or cancellation) disposes the helper while the abandoned conversation may
/// still wait for the exit: the wait then ends at once instead of polling a closed, possibly reused handle (S-03).
/// </summary>
internal sealed class GuardedProcessExit(Func<bool> hasExited, Func<uint> exitCode, Action dispose) : IDisposable
{
    private readonly object gate = new();
    private bool disposed;

    internal bool WaitForExit(TimeSpan remaining, out int code)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            lock (gate)
            {
                if (disposed) { code = -1; return false; }
                if (hasExited()) { code = unchecked((int)exitCode()); return true; }
            }
            if (clock.Elapsed >= remaining) { code = -1; return false; }
            Thread.Sleep(10);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        dispose();
    }
}
