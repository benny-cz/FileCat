using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows;
using SkiaSharp;

namespace FileCat.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var timeline = Services.StartupTimeline.Current;
        timeline.Mark(Services.StartupStep.Main);
        var mainUtc = DateTime.UtcNow; // the first stamp of --benchmark-startup
        if (WorkerRoles.Is(args)) return RunWorker(args);
        // An ordinary start: have Windows check the files it will load side by side instead of one by one. .NET loads
        // the libraries that a method uses before its first line, so everything that needs FileCat.Core is in the next method.
        if (args is not [.., "--version" or "-v"]) Services.StartupLoadAhead.Run();
        return Start(args, timeline, mainUtc);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Start(string[] args, Services.StartupTimeline timeline, DateTime mainUtc)
    {
        var (language, remaining, _) = LanguageArguments.Take(args, 0);
        Loc.Start(language, StartKind.Application, ProcessCatalogs.All);
        Services.NativeBenchmark.Stamps.LocStartUtc = DateTime.UtcNow;
        Loc.IsolationEnabled = true; // Only a window can show the marks. TextClipboard, IsolateFreeNames and the writers of reports take them out.
        // Answered before any window or instance check: packages are smoke-tested this way on machines without a display.
        if (remaining is ["--version"] or ["-v"])
        {
            // l10n: technical (the answer of --version, which scripts and package tests read)
            var version = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";
            // l10n: technical (the answer of --version, which scripts and package tests read)
            Console.WriteLine("FileCat " + version.Split('+')[0]);
            return 0;
        }
        // Release finding F24: started in a login session's cgroup (Cinnamon), FileCat runs again once inside a scope of the
        // systemd user manager, where its archive worker may go, before it takes the launch guard.
        if (OperatingSystem.IsLinux()) Core.Archives.Linux.LinuxUserScope.EnterIfOutside(args);
        using var startupAdmission = DesktopAdmission.TryOpenInstalled(out LocalizedText? startupRefusal);
        if (startupRefusal is not null)
        {
            Core.Diagnostics.TraceCheckpoints.Record("startup refused: " + startupRefusal.ToEnglish());
            return DesktopAdmission.ShowRefusal(startupRefusal);
        }
        timeline.Mark(Services.StartupStep.Admitted);
        // Admitted (machine permit, legacy census, account owner on /run/user), before the first profile write.
        Core.Diagnostics.TraceCheckpoints.Pass("startup-before-write");
        startupAdmission?.VerifyStartupClaim();
        var options = StartupOptions.Parse(remaining);
        Services.NativeBenchmark.Stamps.MainUtc = mainUtc;
        if (options.NewInstance && options.AdministratorLinkReview is { } review && Core.State.WindowsTokenAuthority.IsHighIntegrity)
        {
            try { options.LinkDraft = Services.AdministratorLinkDraft.Read(review.Path, review.Hash); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                options.LinkDraftProblem = ErrorText.ForPeople(ex);
            }
        }
        if (options.NewInstance && options.AdministratorRequest is { } request && Core.State.WindowsTokenAuthority.IsHighIntegrity)
        {
            try { options.AdministratorTask = Services.AdministratorTask.Read(request.Path, request.Hash); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                options.LinkDraftProblem = ErrorText.ForPeople(ex);
            }
        }
        using var storageCloudQuery = OperatingSystem.IsWindows() ? StartStorageCloudQuery(typeof(Program)) : null;
        bool menuTrace = Environment.GetEnvironmentVariable("FILECAT_MENU_TRACE") == "1" && options.DataRoot is not null;
        if (menuTrace)
        {
            var paths = Core.State.AppPaths.Resolve(options.Profile, dataRoot: options.DataRoot);
            Core.Diagnostics.AppLog.Initialize(paths.LogDirectory);
            Core.Diagnostics.AppLog.Info($"MenuTrace entry pid={Environment.ProcessId} module={typeof(Program).Module.ModuleVersionId} compat={CompatibleRendering}");
            Loc.FlushDiagnostics(line => Core.Diagnostics.AppLog.Warn(line));
        }
        startupAdmission?.VerifyStartupClaim();
        if (Services.AppRestart.TryForward(options, SingleInstance.TryForward))
            return 0;
        timeline.Mark(Services.StartupStep.Instance);
        // The last moment for the language: Avalonia fixes the window's fonts when it starts, and they depend on it.
        Loc.OpenProfile(options.BenchmarkCount > 0 ? null : Core.State.AppPaths.Resolve(options.Profile, dataRoot: options.DataRoot).SettingsDirectory);
        App.StartupOptions = options;
        App.StartupAdmission = startupAdmission;
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(remaining);
        }
        catch (Exception ex) when (NoDisplayMessage(ex, Environment.GetEnvironmentVariable("DISPLAY")) is { } noDisplay)
        {
            ConsoleText.WriteLine(ConsoleText.Target.Error, noDisplay);
            return 1;
        }
        catch (Exception ex) when (menuTrace)
        {
            Core.Diagnostics.AppLog.Error("MenuTrace startup failed", ex);
            Console.Error.WriteLine(Fault.EnglishDetails(ex));
            throw;
        }
        finally
        {
            App.StartupAdmission = null;
            SingleInstance.Release();
        }
    }

    /// <summary>Does what another process of FileCat asks for: no window of FileCat's, no settings and no instance check.</summary>
    private static int RunWorker(string[] args)
    {
        // Only the context menu shows a text of FileCat's own, so only its host is told a language, directly after its role.
        string? language = null;
        if (args[0] == Services.WindowsContextMenu.HostArgument) (language, args, _) = LanguageArguments.Take(args, 1);
        Loc.Start(language, StartKind.Worker);
        if (TryRunStorageCloudQueryWorker(args) is { } workerExit) return workerExit;
        if (Services.ArchiveWorker.IsArgument(args[0])) return Services.ArchiveWorker.Run(args);
        if (Services.ArchiveWorker.IsLinuxArgument(args[0])) return Services.ArchiveWorker.RunLinux(args);
        if (Services.ArchiveWorker.IsMacArgument(args[0])) return Services.ArchiveWorker.RunMac(args);
        // Linux enters a filesystem/network domain here, then replaces this trusted launcher with the worker below.
        if (args[0] == Services.LinuxPictureSandbox.Argument) return Services.LinuxPictureSandbox.Run(args);
        // The picture decoder: a process of its own for each picture the viewer shows.
        if (args[0] == Services.PictureWorker.Argument) return Services.PictureWorker.Run(args);
        if (args[0] == Services.WindowsContextMenu.HostArgument) return Services.WindowsContextMenu.RunHost(args);
        // A narrow read-only Linux process check can run after PolicyKit authorization without starting a GUI.
        return RecoveryProcessCensus.RunHelper(args);
    }

    /// <summary>
    /// I682: where FileCat cannot open an X display, Avalonia's X11 platform throws "XOpenDisplay failed". That happens
    /// when no display is set (over SSH, in a text console, or after `su -` or `pkexec`), or when the X server refuses
    /// the connection (another account without the session's X authority). Unhandled, it made .NET print a stack trace
    /// and abort, and Ubuntu filed a crash report. This message says why instead. It is null for any other exception.
    /// </summary>
    internal static LocalizedText? NoDisplayMessage(Exception ex, string? display)
    {
        // l10n: technical (Avalonia's exception text)
        if (ex.GetType() != typeof(Exception) || ex.Message != "XOpenDisplay failed") return null;
        return string.IsNullOrEmpty(display) ? StartupMsg.NoXDisplaySetText : StartupMsg.XDisplayRefusedText(display);
    }

    internal static int? TryRunStorageCloudQueryWorker(string[] args) =>
        args is [WindowsStorageCloudQuery.WorkerArgument] ? WindowsStorageCloudQuery.RunWorker() : null;

    internal static IDisposable StartStorageCloudQuery(Type entryPoint)
    {
        string executable = Environment.ProcessPath ?? Path.Join(AppContext.BaseDirectory, entryPoint.Assembly.GetName().Name + ".exe");
        string? managedEntry = Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? entryPoint.Assembly.Location : null;
        return WindowsStorageCloudQuery.UseWorker(executable, managedEntry);
    }

    /// <summary>FILECAT_RENDERING=compat restores Avalonia's default composition (troubleshooting).</summary>
    public static bool CompatibleRendering =>
        string.Equals(Environment.GetEnvironmentVariable("FILECAT_RENDERING"), "compat", StringComparison.OrdinalIgnoreCase);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
        // TV-01: a low-latency swap chain keeps held-key scrolling at the display rate (continuous paging p95 frame
        // interval 16.8 ms versus 19-21 ms with the default composition); the other modes remain fallbacks.
        if (!CompatibleRendering)
        {
            builder = builder.With(new Win32PlatformOptions
            {
                CompositionMode =
                [
                    Win32CompositionMode.LowLatencyDxgiSwapChain, Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface,
                ],
            });
        }
        return Services.LocalizedApplication.Configure(builder);
    }

    internal static string? SelectLinuxUiFont(string[] installedFamilies)
    {
        // l10n: technical (names of font families)
        string[] preferredFamilies = ["Ubuntu Sans", "Ubuntu", "Noto Sans", "DejaVu Sans", "Liberation Sans"];
        return preferredFamilies.FirstOrDefault(family => installedFamilies.Contains(family, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>
/// The roles that a process of FileCat gives another one. A role is the first argument as it stands, and each has a grammar of
/// its own: with anything before it, a start is an ordinary one.
/// </summary>
internal static class WorkerRoles
{
    internal static bool Is(string[] args) => args is [WindowsStorageCloudQuery.WorkerArgument] || args is [var role, ..] &&
        (Services.ArchiveWorker.IsArgument(role) || Services.ArchiveWorker.IsLinuxArgument(role) || Services.ArchiveWorker.IsMacArgument(role) ||
         role is Services.LinuxPictureSandbox.Argument or Services.PictureWorker.Argument or Services.WindowsContextMenu.HostArgument or
             RecoveryProcessCensus.Argument);
}
