using System.Diagnostics;

namespace FileCat.Core.Tests;

/// <summary>
/// Watches the host while a timing test runs: a thread of its own sleeps 10 ms at a time and keeps the longest time one
/// such sleep took. A paused or starved test machine (a runner VM sharing its host with other jobs) shows here as a sleep
/// of a second or more, so a test can tell the host's stall from the code's own timing.
/// </summary>
internal sealed class HostStallWatch : IDisposable
{
    private readonly Thread _thread;
    private volatile bool _stop;
    private long _longest;

    public HostStallWatch()
    {
        _thread = new Thread(() =>
        {
            while (!_stop)
            {
                long began = Stopwatch.GetTimestamp();
                Thread.Sleep(10);
                long took = Stopwatch.GetTimestamp() - began;
                if (took > Volatile.Read(ref _longest)) Volatile.Write(ref _longest, took);
            }
        }) { IsBackground = true, Name = "Host stall watch" };
        _thread.Start();
    }

    /// <summary>The longest 10 ms sleep the watch saw.</summary>
    public TimeSpan Longest => TimeSpan.FromSeconds((double)Volatile.Read(ref _longest) / Stopwatch.Frequency);

    public void Dispose()
    {
        _stop = true;
        _thread.Join();
    }
}
