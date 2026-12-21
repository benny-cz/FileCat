using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Diagnostics;
using FileCat.Core.Platform;
using FileCat.Core.State;

namespace FileCat.App;

public partial class App : Application
{
    public static StartupOptions StartupOptions { get; set; } = new();
    internal static DesktopAdmission? StartupAdmission { get; set; }

    /// <summary>
    /// Set only by the never-shipped archive qualification host (tests/FileCat.ArchiveQualificationHost) through
    /// InternalsVisibleTo: the same application with explicitly composed native archive or storage backends for
    /// screen-reader and layout qualification. Ordinary startup registers only qualified routes.
    /// </summary>
    internal static Func<StartupOptions, AppServices>? QualificationServices { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        try { CompleteFrameworkInitialization(); }
        finally { StartupAdmission?.ReleaseStartupClaim(); }
    }

    private void CompleteFrameworkInitialization()
    {
        PlatformFactory.WindowsFactory = () => new Platform.Windows.WindowsPlatform();
        bool benchmark = StartupOptions.BenchmarkCount > 0;
        // The TV-01 benchmark runs on isolated, temporary state with synthetic listings.
        string? benchmarkRoot = benchmark ? Path.Combine(Path.GetTempPath(), "FileCat-benchmark-" + Guid.NewGuid().ToString("N")) : null;
        var services = QualificationServices?.Invoke(StartupOptions) ?? AppServices.Initialize(StartupOptions.Profile, benchmarkRoot,
            StartupOptions.DataRoot, StartupOptions.AnalysisScratchParent, StartupAdmission?.MutationOwner);
        if (StartupAdmission is { } admission) services.EnterDeviceScan = admission.TryEnterScan;
        string syntheticRoot = Path.Combine(benchmarkRoot ?? services.Paths.TempDirectory, "synthetic");
        if (benchmark)
        {
            for (int i = 0; i < 4; i++) Directory.CreateDirectory(Path.Combine(syntheticRoot, "synthetic-" + i));
            services.Providers.Register(new SyntheticListingProvider(services.Providers.Get(Core.Resources.Schemes.FileSystem), syntheticRoot, StartupOptions.BenchmarkCount));
        }
        AppLog.Info($"FileCat starting on {services.Platform.Name}, profile {services.Paths.ProfileName}{(services.Paths.IsPortable ? " (portable)" : "")}");
        ThemeManager.ConfigureAppearance(services.Settings.Appearance, services.Settings.FontFamily);
        ThemeManager.Apply(services.Settings.Theme);
        ThemeAnimation.SetAllowed(services.Settings.ThemeAnimations);
        Controls.AtSpiLayoutNames.Install(this);
        Controls.LiveRegions.Install();
        Controls.ComboBoxAnnouncements.Install();
        Controls.ToolTipNames.Install();
        Controls.SyntheticModifierKeys.Install();
        Controls.MacLayoutNotices.Install();
        if (PlatformSettings is { } ps)
        {
            // System follows dark mode and high contrast; any other theme gives way to high contrast while it is on.
            ps.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(ThemeManager.PlatformColorsChanged);
        }
        services.Icons.Native = NativeIconSource.TryCreate(services.Shell, () => services.AllowedShellPictures) ?? MacIconSource.TryCreate() ?? FreedesktopIconSource.TryCreate();

        var vm = new MainViewModel(services);
        WorkspaceAutosaveSlot? workspaceSlot = null;
        string? workspaceSlotWarning = null;
        bool requireWorkspaceSlot = !benchmark && !ProcessAuthority.IsElevatedOrRoot;
        if (requireWorkspaceSlot)
        {
            try { workspaceSlot = WorkspaceAutosaveSlot.Open(services.Paths); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { workspaceSlotWarning = "Workspace autosave is paused because its private local slot could not be claimed: " +
                Formatters.SafeName(ex.Message) + AppServices.LocalStateVolumeRepairAdvice(services.Paths, ex); }
        }
        vm.ConfigureWorkspaceAutosave(workspaceSlot, requireWorkspaceSlot);
        // A newer FileCat's layout is neither used nor saved over, even when the user resets the layout (plan §19.1).
        WorkspaceState? state = vm.LoadSavedWorkspace(reset: StartupOptions.ResetLayout);

        InstallCrashGuard(services, vm);
        UiStallMonitor.Start();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(vm, vm.LoadStartupWindowPlacement(state, StartupOptions.ResetLayout));
#if FILECAT_TEST_HOOKS
            TraceHooks.Attach(vm, window);
#endif
            // Periodic autosave keeps the layout recoverable even after a hard crash (plan §19.2).
            var autosave = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (_, _) => vm.SaveWorkspace(null));
            autosave.Start();
            WorkspaceTransfer.Prepared? remembered = null;
            string? workspaceWarning = null;
            if (!benchmark && !StartupOptions.ResetLayout && StartupOptions.Workspace is null)
            {
                workspaceWarning = services.AdministratorWorkspaceWarning;
                try { remembered = vm.PrepareRememberedWorkspace(); }
                catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                {
                    workspaceWarning = "Could not load the remembered workspace. " + Formatters.SafeName(ex.Message);
                }
            }
            try
            {
                vm.Initialize(remembered?.State ?? state);
                if (workspaceSlotWarning is not null) vm.Notify(workspaceSlotWarning, true);
                else if (workspaceSlot is { IsPrimary: false })
                    vm.Notify("Another FileCat session owns the usual workspace autosave. This window saves its layout as named workspace '" +
                        Path.GetFileNameWithoutExtension(workspaceSlot.WorkspacePath) + "' so it can be opened later.");
                if (remembered is not null)
                {
                    if (remembered.Skipped > 0)
                        workspaceWarning = $"The remembered workspace skipped {remembered.Skipped} unavailable or linked folders.";
                    vm.RetainWorkspaceTransferPaths(remembered);
                    remembered = null;
                }
            }
            finally { remembered?.Dispose(); }
            vm.OpenArguments(StartupOptions, initial: true);
            desktop.MainWindow = window;
            if (StartupOptions.LinkDraft is { } draft)
                window.Opened += async (_, _) => await vm.ReviewAdministratorLinkDraftAsync(draft);
            else if (StartupOptions.AdministratorTask is { } request)
                window.Opened += async (_, _) => await vm.ReviewAdministratorTaskAsync(request, StartupOptions.AdministratorRequest);
            else if (StartupOptions.LinkDraftProblem is { } draftProblem)
                window.Opened += async (_, _) => await vm.Dialogs.AlertAsync("Could not reopen the administrator request", draftProblem);
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            // Signing out or shutting down while operations run: Windows shows the reason set by the view model and
            // lets the user decide; interrupted jobs are reviewed at the next start.
            desktop.ShutdownRequested += (_, e) =>
            {
                if (vm.ShouldBlockSessionEnd) e.Cancel = true;
            };
            if (!benchmark && services.Shell.IsElevated)
                NotifyAdministratorNotice(vm);
            if (services.AdministratorTransferWarning is { } appearanceWarning) vm.Notify(appearanceWarning, true);
            if (workspaceWarning is not null) vm.Notify(workspaceWarning, true);
            if (services.Paths.PortableUnavailableReason is { } portable) vm.Notify(portable, true);
            desktop.Exit += (_, _) =>
            {
                // Sign-out or a forced exit: running jobs stop at their next safe boundary and journal the rest.
                vm.StopJobsForExit(TimeSpan.FromSeconds(3));
                services.Dispose();
                vm.DisposeWorkspaceAutosaveSlot();
                if (benchmarkRoot is not null)
                {
                    try { Directory.Delete(benchmarkRoot, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            };
            if (!benchmark)
            {
                var startupUpdateCheck = new CancellationTokenSource();
                window.Opened += (_, _) => services.AnalysisHistory.StartMaintenance();
                window.Opened += (_, _) => Dispatcher.UIThread.Post(
                    () => _ = vm.CheckForUpdatesOnStartupAsync(startupUpdateCheck.Token), DispatcherPriority.Background);
                window.Closed += (_, _) => startupUpdateCheck.Cancel();
            }
            if (benchmark)
            {
                window.Opened += async (_, _) => await NativeBenchmark.RunAsync(window, vm, services, StartupOptions, syntheticRoot);
            }
            else
            {
                SingleInstance.ArgumentsReceived += args => Dispatcher.UIThread.Post(() =>
                {
                    vm.OpenArguments(StartupOptions.Parse(args));
                    if (window.WindowState == Avalonia.Controls.WindowState.Minimized) window.WindowState = Avalonia.Controls.WindowState.Normal;
                    window.Activate();
                });
                SingleInstance.StartServer(StartupOptions.Profile, StartupOptions.DataRoot);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static void NotifyAdministratorNotice(MainViewModel vm) =>
        vm.Notify(AdministratorNotice(OperatingSystem.IsWindows(), vm.Services.AdministratorTransfers is not null));

    /// <summary>
    /// What an administrator window (Windows), or FileCat running as root, says when it starts. Root keeps out of the
    /// profile it finds, the caller's under sudo -E as well as its own (I655), so it says that it saves nothing.
    /// </summary>
    internal static string AdministratorNotice(bool windows, bool transfers) => windows
        ? "FileCat is running as administrator. Operations have full rights, drag and drop from other programs is blocked, and the normal profile is read-only." +
          (transfers ? " Use Settings to remember copied preferences for later administrator launches." : "")
        : "FileCat is running as root. Operations have full rights, and FileCat keeps out of your profile: it started with the " +
          "default settings and saves nothing, so changes last only until it closes. Start FileCat as your usual user to keep them.";

    /// <summary>What a UI exception FileCat survived says; an administrator window, or root (I655), keeps no log to point to.</summary>
    internal static string CrashNotice(string message) => "Something went wrong: " + message +
        (Core.State.ProcessAuthority.IsElevatedOrRoot
            ? $" FileCat kept running; persisted diagnostics are omitted while it runs {Core.State.ProcessAuthority.RunningAs}."
            : " FileCat kept running; details are in the diagnostics log.");

    /// <summary>
    /// A UI exception is logged with its stack and reported instead of terminating FileCat; jobs keep their
    /// journals either way. A tight loop of failures (e.g. a failing render) still ends the process.
    /// </summary>
    private static void InstallCrashGuard(AppServices services, MainViewModel vm)
    {
        var recent = new Queue<DateTime>();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            var now = DateTime.UtcNow;
            recent.Enqueue(now);
            while (recent.Count > 0 && now - recent.Peek() > TimeSpan.FromSeconds(3)) recent.Dequeue();
            AppLog.Error("Unhandled UI exception", e.Exception);
            try
            {
                AppLog.AppendCrash(services.Paths.LogDirectory, $"{now:O}\n{e.Exception}\n\n");
            }
            catch (IOException) { }
            if (recent.Count > 5) return; // repeated failures: let the process end rather than loop
            e.Handled = true;
            vm.Notify(CrashNotice(e.Exception.Message), true);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                AppLog.AppendCrash(services.Paths.LogDirectory, $"{DateTime.UtcNow:O} (fatal)\n{e.ExceptionObject}\n\n");
                vm.SaveWorkspace(null);
            }
            catch (Exception) { }
        };
    }
}
