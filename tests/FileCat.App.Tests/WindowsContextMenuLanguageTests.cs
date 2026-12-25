using System.Diagnostics;
using FileCat.App.Services;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>The program that shows the Windows context menu words one item of FileCat's own, so it is told the language.</summary>
public sealed class WindowsContextMenuLanguageTests
{
    [Fact]
    public void Language_stands_directly_after_the_role()
    {
        string[] arguments = [WindowsContextMenu.BackgroundOption, "10", "20", "C:\\x"];
        Assert.Equal([WindowsContextMenu.HostArgument, .. arguments], WindowsContextMenu.HostArguments(arguments));

        using var scope = Loc.UseForTest("en");
        string[] all = WindowsContextMenu.HostArguments(arguments);
        Assert.Equal([WindowsContextMenu.HostArgument, "--ui-language", "en", .. arguments], all);
        Assert.True(WorkerRoles.Is(all));
        Assert.Equal([WindowsContextMenu.HostArgument, .. arguments], LanguageArguments.Take(all, 1).Remaining);
    }

    [Fact]
    public void A_language_before_a_role_makes_an_ordinary_start()
    {
        foreach (string role in new[] { WindowsContextMenu.HostArgument, PictureWorker.Argument, LinuxPictureSandbox.Argument, ArchiveWorker.Argument, RecoveryProcessCensus.Argument })
        {
            Assert.True(WorkerRoles.Is([role, "x"]), role);
            Assert.False(WorkerRoles.Is(["--ui-language", "en", role, "x"]), role);
        }
        Assert.False(WorkerRoles.Is([]));
        Assert.False(WorkerRoles.Is(["C:\\", PictureWorker.Argument]));
    }

    [Fact]
    public async Task Host_takes_the_language_off_before_it_reads_its_arguments()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows Shell menus are Windows-only.");
        if (!WindowsContextMenu.CanStartHost()) Assert.Skip("The Shell helper starts only from an ordinary (not elevated) token.");
        if (WindowsContextMenu.HostStartInfo() is null) Assert.Skip("The FileCat apphost is not beside the tests.");
        // A folder that is gone is an answer of its own, and no menu is built for it.
        string[] arguments = [WindowsContextMenu.ProbeOption, WindowsContextMenu.BackgroundOption, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))];
        var plain = await RunAsync([WindowsContextMenu.HostArgument, .. arguments]);
        Assert.Equal(1, plain.ExitCode);
        Assert.Matches(@"^\w+ 0x[0-9A-F]{8}", plain.Problem);
        Assert.Equal(plain, await RunAsync([WindowsContextMenu.HostArgument, "--ui-language", "en", .. arguments]));
        Assert.Equal(plain, await RunAsync([WindowsContextMenu.HostArgument, "--ui-language=nobody", .. arguments]));
    }

    private static async Task<(int ExitCode, string Problem)> RunAsync(string[] arguments)
    {
        var start = WindowsContextMenu.HostStartInfo()!;
        start.RedirectStandardError = true;
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start)!;
        var problem = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        try
        {
            await Task.Factory.StartNew(() => child.WaitForExit(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
        return (child.ExitCode, await problem.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
    }
}
