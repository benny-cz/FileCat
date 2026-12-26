using System.Collections.Concurrent;
using FileCat.Core.State;
using FileCat.Core.Threading;

namespace FileCat.Core.Tests;

/// <summary>State persistence semantics run under the ordinary authority used by FileCat itself.</summary>
public static class StateWriteTestAuthority
{
    public static void RequireOrdinaryProcess()
    {
        if (OperatingSystem.IsWindows() && WindowsTokenAuthority.IsHighIntegrity)
            Assert.Skip("State-write semantics require an ordinary Windows token; the elevated lane verifies refusal separately.");
    }
}

/// <summary>A dedicated "UI" thread for tests of UI-thread-affine models.</summary>
public sealed class TestDispatcher : IUiDispatcher, IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public TestDispatcher()
    {
        _thread = new Thread(() =>
        {
            foreach (var a in _queue.GetConsumingEnumerable()) a();
        }) { IsBackground = true, Name = "Test UI" };
        _thread.Start();
    }

    public bool CheckAccess() => Thread.CurrentThread == _thread;

    public void Post(Action action) => _queue.Add(action);

    public Task InvokeAsync(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < timeoutMs)
        {
            if (await InvokeAsync(condition)) return;
            await Task.Delay(10);
        }
        throw new TimeoutException("Condition was not met in time.");
    }

    public void Dispose() => _queue.CompleteAdding();
}

/// <summary>A disposable temporary directory tree.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir(string? root = null)
    {
        Path = System.IO.Path.Combine(root ?? System.IO.Path.GetTempPath(), "filecat-tests", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string content = "x")
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public string Dir(string relative)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            {
                // Listing scratch streams may retire after enumeration. An already removed file
                // must not prevent cleanup of the rest of this test's owned directory.
                try { System.IO.File.SetAttributes(f, FileAttributes.Normal); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
