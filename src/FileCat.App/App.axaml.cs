using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.State;

namespace FileCat.App;

public partial class App : Avalonia.Application
{
    public static StartupOptions StartupOptions { get; set; } = new();
    internal static DesktopAdmission? StartupAdmission { get; set; }

    /// <summary>
    /// Set only by the never-shipped archive qualification host (tests/FileCat.ArchiveQualificationHost) through
    /// InternalsVisibleTo: the same application with explicitly composed native archive or storage backends for
    /// screen-reader and layout qualification. Ordinary startup registers only qualified routes.
    /// </summary>
    internal static Func<StartupOptions, AppServices>? QualificationServices { get; set; }

    public override void Initialize()
    {
        StartupTimeline.Current.Mark(StartupStep.Platform);
        AvaloniaXamlLoader.Load(this);
        // Avalonia looks for this menu right after Initialize and adds its own items to it. It makes one about itself when there is none.
        if (OperatingSystem.IsMacOS()) NativeMenu.SetMenu(this, new NativeMenu());
        LocalizedApplication.Install(this);
        StartupTimeline.Current.Mark(StartupStep.Xaml);
    }

    /// <summary>
    /// FileCat's own items of the application menu of macOS. The key map handles their keys, so they show none.
    /// </summary>
    internal static NativeMenu BuildMacMenu(MainViewModel vm)
    {
        var menu = new NativeMenu();
        foreach (string id in new[] { CommandIds.About, CommandIds.Settings })
        {
            var item = new NativeMenuItem(AccessKeys.Strip(vm.Services.Commands.Get(id)!.ShownTitle));
            item.Click += (_, _) => vm.Execute(id);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>
    /// Puts FileCat's items at the start of the application menu, before those that Avalonia has added (Services, Hide, Show All, Quit).
    /// Avalonia follows the items of its menu, but does not notice another menu that is set after the start.
    /// </summary>
    internal static void AddToMacMenu(NativeMenu menu, MainViewModel vm)
    {
        var own = BuildMacMenu(vm).Items;
        for (int at = 0; own.Count > 0; at++)
        {
            var item = own[0];
            own.RemoveAt(0);
            menu.Items.Insert(at, item);
        }
    }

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
        StartupTimeline.Current.Mark(StartupStep.Services);
        Loc.FlushDiagnostics(line => AppLog.Warn(line)); // The services have opened the log.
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
        LocalizedText? workspaceSlotWarning = null;
        bool requireWorkspaceSlot = !benchmark && !ProcessAuthority.IsElevatedOrRoot;
        if (requireWorkspaceSlot)
        {
            try { workspaceSlot = WorkspaceAutosaveSlot.Open(services.Paths); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { workspaceSlotWarning = Fmt.Sentences(StartupMsg.WorkspaceAutosavePausedText(ErrorText.ForPeople(ex)),
                AppServices.LocalStateVolumeRepairAdvice(services.Paths, ex)); }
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
            LocalizedText? workspaceWarning = null;
            if (!benchmark && !StartupOptions.ResetLayout && StartupOptions.Workspace is null)
            {
                workspaceWarning = services.AdministratorWorkspaceWarning;
                try { remembered = vm.PrepareRememberedWorkspace(); }
                catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                {
                    workspaceWarning = Fmt.Sentences(ServicesMsg.CouldNotLoadRememberedWorkspaceText, ErrorText.ForPeople(ex));
                }
            }
            try
            {
                vm.Initialize(remembered?.State ?? state);
                if (workspaceSlotWarning is not null) vm.Notify(workspaceSlotWarning, true);
                else if (workspaceSlot is { IsPrimary: false })
                    vm.Notify(StartupMsg.AnotherSessionOwnsWorkspaceAutosaveText(Path.GetFileNameWithoutExtension(workspaceSlot.WorkspacePath)));
                if (remembered is not null)
                {
                    if (remembered.Skipped > 0)
                        workspaceWarning = StartupMsg.RememberedWorkspaceSkippedFoldersText(remembered.Skipped);
                    vm.RetainWorkspaceTransferPaths(remembered);
                    remembered = null;
                }
            }
            finally { remembered?.Dispose(); }
            vm.OpenArguments(StartupOptions, initial: true);
            desktop.MainWindow = window;
            if (OperatingSystem.IsMacOS() && NativeMenu.GetMenu(this) is { } menu) AddToMacMenu(menu, vm);
            if (StartupOptions.LinkDraft is { } draft)
                window.Opened += async (_, _) => await vm.ReviewAdministratorLinkDraftAsync(draft);
            else if (StartupOptions.AdministratorTask is { } request)
                window.Opened += async (_, _) => await vm.ReviewAdministratorTaskAsync(request, StartupOptions.AdministratorRequest);
            else if (StartupOptions.LinkDraftProblem is { } draftProblem)
                window.Opened += async (_, _) => await vm.Dialogs.AlertAsync(StartupMsg.CouldNotReopenAdministratorRequest, draftProblem);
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
            desktop.Exit += (_, _) => EndSession(vm, benchmarkRoot);
            if (!benchmark)
            {
                var startupUpdateCheck = new CancellationTokenSource();
                window.Opened += (_, _) => _ = StartupTimeline.Current.FinishAsync(window);
                window.Opened += (_, _) => services.AnalysisHistory.StartMaintenance();
                // After the other notices of the start, which are raised before the window opens.
                window.Opened += (_, _) => Dispatcher.UIThread.Post(() => LanguageOfferPresenter.Present(Loc.Decision, vm), DispatcherPriority.Background);
                // A measured start is one of a hundred in a row, each in a new profile: none of them asks the server for updates.
                if (!StartupOptions.BenchmarkStartup)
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
                if (StartupOptions.BenchmarkStartup)
                    window.Opened += (_, _) => NativeBenchmark.RunStartup(window, StartupOptions, NativeBenchmark.Stamps);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>What the application does last. The window has closed and saved its state.</summary>
    internal static void EndSession(MainViewModel vm, string? benchmarkRoot = null)
    {
        // Sign-out or a forced exit: running jobs stop at their next safe boundary and journal the rest.
        vm.StopJobsForExit(TimeSpan.FromSeconds(3));
        vm.Services.Dispose();
        vm.DisposeWorkspaceAutosaveSlot();
        if (benchmarkRoot is not null)
        {
            try { Directory.Delete(benchmarkRoot, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        AppRestart.StartIfRequested(); // The last statement: the next process needs what this one has just released.
    }

    internal static void NotifyAdministratorNotice(MainViewModel vm) =>
        vm.Notify(AdministratorNotice(OperatingSystem.IsWindows(), vm.Services.AdministratorTransfers is not null));

    /// <summary>
    /// What an administrator window (Windows), or FileCat running as root, says when it starts. Root keeps out of the
    /// profile it finds, the caller's under sudo -E as well as its own (I655), so it says that it saves nothing.
    /// </summary>
    internal static LocalizedText AdministratorNotice(bool windows, bool transfers) => windows
        ? Fmt.Sentences(StartupMsg.RunningAsAdministratorText, transfers ? StartupMsg.UseSettingsToRememberPreferencesText : null)
        : StartupMsg.RunningAsRootText;

    /// <summary>What a UI exception FileCat survived says; an administrator window, or root (I655), keeps no log to point to.</summary>
    internal static LocalizedText CrashNotice(LocalizedText detail) => Fmt.Sentences(StartupMsg.SomethingWentWrongText(detail),
        ProcessAuthority.IsElevatedOrRoot ? StartupMsg.KeptRunningDiagnosticsOmittedText(ProcessAuthority.Account) : StartupMsg.KeptRunningDetailsInLogText);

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
                AppLog.AppendCrash(services.Paths.LogDirectory, $"{now:O}\n{Fault.EnglishDetails(e.Exception)}\n\n");
            }
            catch (IOException) { }
            if (recent.Count > 5) return; // repeated failures: let the process end rather than loop
            e.Handled = true;
            vm.Notify(CrashNotice(ErrorText.ForPeople(e.Exception)), true);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                object details = e.ExceptionObject is Exception ex ? Fault.EnglishDetails(ex) : e.ExceptionObject;
                AppLog.AppendCrash(services.Paths.LogDirectory, $"{DateTime.UtcNow:O} (fatal)\n{details}\n\n");
                vm.SaveWorkspace(null);
            }
            catch (Exception) { }
        };
    }
}
