using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>What the process that follows this one is started with.</summary>
/// <param name="AppImage">The file that the variable APPIMAGE names: the folder that an AppImage runs from is gone once it ends.</param>
/// <param name="NamedWorkspace">The workspace that this session has just been saved to, when another one owns the usual workspace.</param>
internal sealed record RestartInputs(string? AppImage, string? ProcessPath, string EntryAssembly, string? Profile,
    string? DataRoot, string? AnalysisScratch, bool NewInstance, string? NamedWorkspace, int ProcessId);

/// <summary>
/// FileCat's own restart, which another language needs. The window closes as at any exit, and the next process is started when
/// everything is saved and released. Nothing is stopped or discarded for it.
/// </summary>
internal static class AppRestart
{
    /// <summary>How long the next process waits for this one to end.</summary>
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private static readonly AsyncLocal<Func<ProcessStartInfo, bool>?> TestStarter = new();
    private static string? s_namedWorkspace;

    /// <summary>The window closes for a restart, and not for an exit.</summary>
    internal static bool Requested { get; private set; }

    /// <summary>Whether FileCat may end now: what the window's own closing asks. If not, the first cause.</summary>
    internal static bool CanRestart(MainViewModel vm, out LocalizedText reason)
    {
        bool canClose = vm.CanCloseImmediately(reviewAnalyses: true);
        var jobs = vm.Services.Jobs;
        int running = jobs.Jobs.Count(job => !job.State.IsFinished());
        reason = canClose ? LocalizedText.Empty
            : jobs.HasActiveWork ? running > 1 ? LanguageMsg.OperationsStillRunningText(running) : LanguageMsg.OperationStillRunningText
            : MainViewModel.UnsavedHexEditors().Count > 0 ? LanguageMsg.HexEditorWindowHasUnsavedChangesText
            : LanguageMsg.DiskUsageAnalysesOpenNotSavedText;
        return canClose;
    }

    internal static void Request(Window mainWindow)
    {
        Requested = true;
        mainWindow.Close();
    }

    /// <summary>The window stays open after all.</summary>
    internal static void Cancel() => (Requested, s_namedWorkspace) = (false, null);

    /// <summary>Keeps the workspace that the closing window was saved to: null for the usual one.</summary>
    internal static void UseSavedWorkspace(string? name) => s_namedWorkspace = name;

    /// <summary>
    /// Starts the next process, if the window has closed for that. The application calls it last: the services are released
    /// then, and the next process does not meet their locks.
    /// </summary>
    internal static void StartIfRequested()
    {
        if (!Requested) return;
        string? workspace = s_namedWorkspace;
        Cancel();
        var options = App.StartupOptions;
        try
        {
            var start = BuildStartInfo(new RestartInputs(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.ProcessPath,
                typeof(AppRestart).Assembly.Location, options.Profile, options.DataRoot, options.AnalysisScratchParent, options.NewInstance,
                workspace, Environment.ProcessId));
            if (!(TestStarter.Value ?? Start)(start)) AppLog.Warn("Restart: no process was started.");
        }
        // The application has ended, so nothing can be shown; the choice counts when a person starts FileCat again.
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or PlatformNotSupportedException)
        {
            AppLog.Error("Restart: FileCat could not start again", ex);
        }

        static bool Start(ProcessStartInfo start)
        {
            using var process = Process.Start(start);
            return process is not null;
        }
    }

    /// <summary>
    /// The command line of the next process. What this one was asked to open, its layout reset, its administrator options and
    /// its language were for its own start and are left out.
    /// </summary>
    internal static ProcessStartInfo BuildStartInfo(RestartInputs inputs)
    {
        bool isAppImage = !string.IsNullOrEmpty(inputs.AppImage);
        // l10n: technical (for the log: the application has ended)
        string program = (isAppImage ? inputs.AppImage : inputs.ProcessPath) ?? throw new InvalidOperationException("The program's own file is not known.");
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        if (!isAppImage && Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(inputs.EntryAssembly);
        Add("--profile", inputs.Profile);
        Add("--data", inputs.DataRoot);
        if (inputs.AnalysisScratch is { } scratch)
        {
            // Without a value the option names FileCat's own folder.
            start.ArgumentList.Add("--analysis-scratch");
            if (scratch.Length > 0) start.ArgumentList.Add(scratch);
        }
        // The usual workspace belongs to another session then, and so does its window.
        if (inputs.NewInstance || inputs.NamedWorkspace is not null) start.ArgumentList.Add("--new-instance");
        Add("--workspace", inputs.NamedWorkspace);
        Add(StartupOptions.RestartedFromArgument, inputs.ProcessId.ToString(CultureInfo.InvariantCulture));
        return start;

        void Add(string option, string? value)
        {
            if (value is null) return;
            start.ArgumentList.Add(option);
            start.ArgumentList.Add(value);
        }
    }

    /// <summary>
    /// Hands the start to a running FileCat. A start that a restart has made waits for the process before it to end first:
    /// that one would otherwise still be the running FileCat.
    /// </summary>
    internal static bool TryForward(StartupOptions options, Func<StartupOptions, bool> forward, Func<int, RunningProcess?>? find = null)
    {
        if (options.RestartedFrom is { } previous) WaitFor(previous, find ?? Find);
        return forward(options);
    }

    /// <summary>A process that is there. An ID can have gone to another program, so its name decides whether it is FileCat.</summary>
    internal sealed record RunningProcess(string Name, Func<TimeSpan, bool> WaitForExit);

    private static void WaitFor(int processId, Func<int, RunningProcess?> find)
    {
        using var self = Process.GetCurrentProcess();
        if (processId == self.Id) return;
        try
        {
            if (find(processId) is { } previous && previous.Name.Equals(self.ProcessName, StringComparison.OrdinalIgnoreCase)) previous.WaitForExit(WaitLimit);
        }
        // It has ended meanwhile, or the system does not tell: the start goes on like any other.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    /// <exception cref="ArgumentException">No process has this ID.</exception>
    private static RunningProcess Find(int processId)
    {
        var process = Process.GetProcessById(processId);
        return new RunningProcess(process.ProcessName, limit =>
        {
            using (process) return process.WaitForExit(limit);
        });
    }

    /// <summary>Starts nothing for a test, in its own asynchronous flow.</summary>
    internal static IDisposable UseStarterForTest(Func<ProcessStartInfo, bool> starter)
    {
        TestStarter.Value = starter;
        return new Reset();
    }

    private sealed class Reset : IDisposable
    {
        public void Dispose() => TestStarter.Value = null;
    }
}
