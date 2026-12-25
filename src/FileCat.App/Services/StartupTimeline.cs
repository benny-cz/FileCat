using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>The steps of an ordinary start, in the order they happen.</summary>
internal enum StartupStep
{
    /// <summary>Program.Main's first statement: the .NET host and runtime have started.</summary>
    Main,
    /// <summary>The launch guard let this process start.</summary>
    Admitted,
    /// <summary>No running FileCat took the arguments over.</summary>
    Instance,
    /// <summary>Avalonia and its native libraries have started.</summary>
    Platform,
    /// <summary>The application's own XAML (themes, styles) is loaded.</summary>
    Xaml,
    /// <summary>Settings, stores and providers are open. The log starts here.</summary>
    Services,
    /// <summary>The main window is on the screen.</summary>
    Window,
    /// <summary>The window has drawn its first frame: menus, toolbar and key bar.</summary>
    FirstFrame,
    /// <summary>The panels, which are built after the first frame, are drawn too.</summary>
    Panels,
}

/// <summary>
/// Where the time of a start goes (docs/design/FILECAT_WINDOWS_FIRST_START_PLAN.md, phase 1). A step costs one clock read
/// and is kept in memory; when the panels are drawn, one line in the diagnostics log says how long after the process's
/// creation each step was reached.
/// </summary>
internal sealed class StartupTimeline
{
    /// <summary>This process's start.</summary>
    internal static readonly StartupTimeline Current = new();

    // One element per step. The frames are stamped where they are drawn, on another thread.
    private readonly long[] _stamps = new long[(int)StartupStep.Panels + 1];
    private DateTime _mainUtc;
    private bool _written;

    /// <summary>Records that <paramref name="step"/> is reached. The first time counts; nothing is written.</summary>
    internal void Mark(StartupStep step) => Mark(step, Stopwatch.GetTimestamp(), DateTime.UtcNow);

    internal void Mark(StartupStep step, long timestamp, DateTime utc)
    {
        if (_stamps[(int)step] != 0) return;
        _stamps[(int)step] = timestamp;
        if (step == StartupStep.Main) _mainUtc = utc;
    }

    /// <summary>
    /// The end of a start, from the main window's Opened handler: stamps its first frame and the one with the panels, which
    /// the window builds at background priority after it opened, then writes the line.
    /// </summary>
    internal async Task FinishAsync(TopLevel window)
    {
        Mark(StartupStep.Window);
        if (ElementComposition.GetElementVisual(window)?.Compositor is not { } compositor) return;
        // Stamped off the UI thread, which may be busy with the panels by the time the frame is on the screen.
        _ = compositor.RequestCompositionBatchCommitAsync().Rendered.ContinueWith(_ => Mark(StartupStep.FirstFrame),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await compositor.RequestCompositionBatchCommitAsync().Rendered;
        Mark(StartupStep.Panels);
        Write();
    }

    /// <summary>Writes the line, once. A process that did not come through Main, as a test's, has none.</summary>
    internal void Write()
    {
        if (_written || _stamps[(int)StartupStep.Main] == 0) return;
        _written = true;
        using var process = Process.GetCurrentProcess();
        AppLog.Info(Describe(process.StartTime.ToUniversalTime()));
    }

    /// <summary>
    /// The line. Only the time from the process's creation to Main compares two clock readings of the day; every later step
    /// is counted from Main on the steady clock, so a clock that Windows corrects meanwhile changes nothing.
    /// </summary>
    internal string Describe(DateTime createdUtc)
    {
        double beforeMain = Math.Max(0, (_mainUtc - createdUtc).TotalMilliseconds);
        // l10n: technical (a line of the log)
        var line = new StringBuilder("Startup timeline, ms since the process was created:");
        foreach (var step in Enum.GetValues<StartupStep>())
        {
            line.Append(' ').Append(Name(step)).Append('=');
            if (_stamps[(int)step] is 0) line.Append('-');
            else line.Append((beforeMain + Stopwatch.GetElapsedTime(_stamps[(int)StartupStep.Main], _stamps[(int)step]).TotalMilliseconds)
                .ToString("0", CultureInfo.InvariantCulture));
        }
        return line.ToString();
    }

    [return: Technical]
    private static string Name(StartupStep step) => step switch
    {
        StartupStep.Main => "main",
        StartupStep.Admitted => "admitted",
        StartupStep.Instance => "instance",
        StartupStep.Platform => "platform",
        StartupStep.Xaml => "xaml",
        StartupStep.Services => "services",
        StartupStep.Window => "window",
        StartupStep.FirstFrame => "first-frame",
        StartupStep.Panels => "panels",
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };
}
