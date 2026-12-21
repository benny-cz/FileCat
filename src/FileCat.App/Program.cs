using Avalonia;
using Avalonia.Media;
using FileCat.Platform.Windows;
using SkiaSharp;

namespace FileCat.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (TryRunStorageCloudQueryWorker(args) is { } workerExit) return workerExit;
        if (args.Length > 0 && Services.ArchiveWorker.IsArgument(args[0])) return Services.ArchiveWorker.Run(args);
        if (args.Length > 0 && Services.ArchiveWorker.IsLinuxArgument(args[0])) return Services.ArchiveWorker.RunLinux(args);
        if (args.Length > 0 && Services.ArchiveWorker.IsMacArgument(args[0])) return Services.ArchiveWorker.RunMac(args);
        // Linux enters a filesystem/network domain here, then replaces this trusted launcher with the worker below.
        if (args.Length > 0 && args[0] == Services.LinuxPictureSandbox.Argument)
            return Services.LinuxPictureSandbox.Run(args);
        // The picture decoder (a process of its own for each picture the viewer shows): no window, no instance check.
        if (args.Length > 0 && args[0] == Services.PictureWorker.Argument) return Services.PictureWorker.Run(args);
        if (args.Length > 0 && args[0] == Services.WindowsContextMenu.HostArgument)
            return Services.WindowsContextMenu.RunHost(args);
        // A narrow read-only Linux process check can run after PolicyKit authorization without starting a GUI.
        if (args.Length > 0 && args[0] == RecoveryProcessCensus.Argument)
            return RecoveryProcessCensus.RunHelper(args);
        // Answered before any window or instance check: packages are smoke-tested this way on machines without a display.
        if (args is ["--version"] or ["-v"])
        {
            var version = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";
            Console.WriteLine("FileCat " + version.Split('+')[0]);
            return 0;
        }
        // Release finding F24: started in a login session's cgroup (Cinnamon), FileCat runs again once inside a scope of the
        // systemd user manager, where its archive worker may go, before it takes the launch guard.
        if (OperatingSystem.IsLinux()) Core.Archives.Linux.LinuxUserScope.EnterIfOutside(args);
        using var startupAdmission = DesktopAdmission.TryOpenInstalled(out string? startupRefusal);
        if (startupRefusal is not null)
        {
            Core.Diagnostics.TraceCheckpoints.Record("startup refused: " + startupRefusal);
            return DesktopAdmission.ShowRefusal(startupRefusal);
        }
        // Admitted (machine permit, legacy census, account owner on /run/user), before the first profile write.
        Core.Diagnostics.TraceCheckpoints.Pass("startup-before-write");
        startupAdmission?.VerifyStartupClaim();
        var options = StartupOptions.Parse(args);
        if (options.NewInstance && options.AdministratorLinkReview is { } review && Core.State.WindowsTokenAuthority.IsHighIntegrity)
        {
            try { options.LinkDraft = Services.AdministratorLinkDraft.Read(review.Path, review.Hash); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                options.LinkDraftProblem = ex.Message;
            }
        }
        if (options.NewInstance && options.AdministratorRequest is { } request && Core.State.WindowsTokenAuthority.IsHighIntegrity)
        {
            try { options.AdministratorTask = Services.AdministratorTask.Read(request.Path, request.Hash); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                       NotSupportedException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                options.LinkDraftProblem = ex.Message;
            }
        }
        using var storageCloudQuery = OperatingSystem.IsWindows() ? StartStorageCloudQuery(typeof(Program)) : null;
        bool menuTrace = Environment.GetEnvironmentVariable("FILECAT_MENU_TRACE") == "1" && options.DataRoot is not null;
        if (menuTrace)
        {
            var paths = Core.State.AppPaths.Resolve(options.Profile, dataRoot: options.DataRoot);
            Core.Diagnostics.AppLog.Initialize(paths.LogDirectory);
            Core.Diagnostics.AppLog.Info($"MenuTrace entry pid={Environment.ProcessId} module={typeof(Program).Module.ModuleVersionId} compat={CompatibleRendering}");
        }
        startupAdmission?.VerifyStartupClaim();
        if (SingleInstance.TryForward(options))
            return 0;
        App.StartupOptions = options;
        App.StartupAdmission = startupAdmission;
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (NoDisplayMessage(ex, Environment.GetEnvironmentVariable("DISPLAY")) is { } noDisplay)
        {
            Console.Error.WriteLine(noDisplay);
            return 1;
        }
        catch (Exception ex) when (menuTrace)
        {
            Core.Diagnostics.AppLog.Error("MenuTrace startup failed", ex);
            Console.Error.WriteLine(ex);
            throw;
        }
        finally
        {
            App.StartupAdmission = null;
            SingleInstance.Release();
        }
    }

    /// <summary>
    /// I682: where FileCat cannot open an X display, Avalonia's X11 platform throws "XOpenDisplay failed". That happens
    /// when no display is set (over SSH, in a text console, or after `su -` or `pkexec`), or when the X server refuses
    /// the connection (another account without the session's X authority). Unhandled, it made .NET print a stack trace
    /// and abort, and Ubuntu filed a crash report. This message says why instead. It is null for any other exception.
    /// </summary>
    internal static string? NoDisplayMessage(Exception ex, string? display)
    {
        if (ex.GetType() != typeof(Exception) || ex.Message != "XOpenDisplay failed") return null;
        return string.IsNullOrEmpty(display)
            ? "FileCat could not open a window: no X display is set (DISPLAY). Start FileCat in a desktop session; on Wayland it uses XWayland."
            : $"FileCat could not open a window on the X display \"{display}\": the X server did not accept the connection. Start FileCat in your desktop session. Another account, such as root, also needs that session's X authority (XAUTHORITY).";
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
        // Skia can return an empty default family on Linux. Avalonia then uses the first installed family,
        // which may be decorative. Set the default here so windows, custom controls and popups share it.
        if (OperatingSystem.IsLinux() && SelectLinuxUiFont(SKFontManager.Default.GetFontFamilies()) is { } font)
            builder = builder.With(new FontManagerOptions { DefaultFamilyName = font });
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
        return builder;
    }

    internal static string? SelectLinuxUiFont(string[] installedFamilies)
    {
        string[] preferredFamilies = ["Ubuntu Sans", "Ubuntu", "Noto Sans", "DejaVu Sans", "Liberation Sans"];
        return preferredFamilies.FirstOrDefault(family => installedFamilies.Contains(family, StringComparer.OrdinalIgnoreCase));
    }
}
