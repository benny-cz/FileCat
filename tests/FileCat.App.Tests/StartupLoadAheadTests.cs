using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using FileCat.App.Services;

namespace FileCat.App.Tests;

/// <summary>The files a first start has Windows check side by side (first-start plan, phase 2).</summary>
public sealed class StartupLoadAheadTests
{
    [Fact]
    public void Every_listed_file_belongs_to_the_app_or_to_the_runtime()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The list names the files of a Windows package.");
        // A package has them all beside FileCat.exe. A build leaves the runtime's in the shared folder and the native
        // libraries in a folder of their own.
        string platform = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
        string[] folders = [AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "runtimes", platform, "native"), RuntimeEnvironment.GetRuntimeDirectory()];
        Assert.DoesNotContain(StartupLoadAhead.Files, name => !folders.Any(folder => File.Exists(Path.Combine(folder, name))));
        Assert.Equal(StartupLoadAhead.Files.Length, StartupLoadAhead.Files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_file_that_Windows_may_hold_for_long_is_asked_about_at_once_and_none_that_passes_quickly_waits_behind_them()
    {
        Assert.InRange(StartupLoadAhead.Files.Count(name => !IsMicrosofts(name)), 1, StartupLoadAhead.Threads);
        Assert.Equal(["FileCat.Core.dll", "FileCat.Platform.Windows.dll"], StartupLoadAhead.Files[..2]); // The launch checks need them first.
        int others = Array.FindIndex(StartupLoadAhead.Files, 2, name => !IsMicrosofts(name));
        Assert.DoesNotContain(StartupLoadAhead.Files[others..], IsMicrosofts);

        static bool IsMicrosofts(string name) => name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    [Fact]
    public void Main_uses_the_largest_library_only_after_the_checks()
    {
        // .NET loads the libraries that a method uses before its first line, and the check of this one would hold the start alone.
        // Such a method fails under its own name.
        var context = new WithoutCore();
        var main = context.LoadFromAssemblyPath(typeof(StartupLoadAhead).Assembly.Location).GetType("FileCat.App.Program")!.GetMethod("Main")!;
        var stopped = Assert.Throws<TargetInvocationException>(() => main.Invoke(null, [Array.Empty<string>()])).InnerException!;
        Assert.Contains("FileCat.Core", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("FileCat.App.Program.Start(", stopped.StackTrace, StringComparison.Ordinal);
        context.Unload();
    }

    /// <summary>Loads the app once more, without FileCat.Core.</summary>
    private sealed class WithoutCore() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name) =>
            name.Name == "FileCat.Core" ? throw new FileNotFoundException("This test has no FileCat.Core.") : null;
    }

    [Fact]
    public async Task Each_file_is_asked_about_once_and_the_start_awaits_the_answer_about_the_first()
    {
        bool answered = false;
        var asked = new ConcurrentQueue<string>();
        string[] files = ["a", "b", "c", "d", "e"];
        var run = Task.Factory.StartNew(() => StartupLoadAhead.Run(files, threads: 3, name =>
        {
            asked.Enqueue(name);
            if (name == "a") SpinWait.SpinUntil(() => Volatile.Read(ref answered), TimeSpan.FromSeconds(60));
        }, limit: TimeSpan.FromMinutes(1)), TaskCreationOptions.LongRunning);
        Assert.True(SpinWait.SpinUntil(() => asked.Count == files.Length, TimeSpan.FromSeconds(30))); // The others do not wait for the first.
        Assert.False(run.IsCompleted);
        Volatile.Write(ref answered, true);
        await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(files, asked.Order());
    }

    [Fact]
    public async Task The_start_goes_on_when_the_answer_does_not_come()
    {
        bool over = false;
        var run = Task.Factory.StartNew(() => StartupLoadAhead.Run(["a"], threads: 1,
            _ => SpinWait.SpinUntil(() => Volatile.Read(ref over), TimeSpan.FromSeconds(60)), limit: TimeSpan.FromMilliseconds(50)), TaskCreationOptions.LongRunning);
        await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Volatile.Write(ref over, true);
    }

    [Fact]
    public void A_mapped_file_is_neither_loaded_nor_held()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Only Windows checks files as they are mapped.");
        string copy = Path.Combine(Path.GetTempPath(), "filecat-load-ahead-" + Guid.NewGuid().ToString("N") + ".dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "FileCat.Core.dll"), copy);
        try
        {
            Assert.True(StartupLoadAhead.Map(copy));
            using var process = Process.GetCurrentProcess();
            Assert.DoesNotContain(process.Modules.Cast<ProcessModule>(), module => string.Equals(module.FileName, copy, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            // Windows refuses to delete a file that is still mapped as a program.
            File.Delete(copy);
        }
        Assert.False(File.Exists(copy));
        // A missing or damaged file is left to the start itself, which reports it.
        Assert.False(StartupLoadAhead.Map(copy));
        Assert.False(StartupLoadAhead.Map(Path.Combine(AppContext.BaseDirectory, "FileCat.App.Tests.runtimeconfig.json")));
    }
}
