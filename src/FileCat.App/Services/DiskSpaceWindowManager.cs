using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.App.Services;

/// <summary>Lazy per-instance ownership. Construction performs no source enumeration.</summary>
public sealed class DiskSpaceWindowManager(AppServices services) : IDisposable
{
    internal DiskSpaceWindow? Window { get; private set; }
    internal bool HasTemporaryWork => Window?.HasTemporaryWork == true;

    internal void OpenFromTools(IReadOnlyList<string> roots, string? panelFilter = null, bool startAtOnce = false)
    {
        // L-19: a hidden window comes back with the panel's folder: on the tab that already shows it, or in a new tab, so
        // the command never ignores the folder it was given. Without a folder it just comes back.
        if (Window is { IsVisible: false, HasSessions: true } window && (roots.Count == 0 || window.SelectSessionOf(roots))) BringForward();
        else Open(roots, panelFilter, startAtOnce);
    }

    internal void BringForward()
    {
        if (Window is not { } window) return;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }
    internal void ReviewTemporaryWork()
    {
        Window?.SelectTemporaryWork();
        BringForward();
    }

    public void Open(IReadOnlyList<string> roots) => Open(roots, null);

    /// <summary>
    /// Opens a new analysis of <paramref name="roots"/>. With <paramref name="startAtOnce"/> (M-09: a panel's Disk usage
    /// command) the scan starts as if Start had been pressed with the form's defaults; otherwise the setup form shows.
    /// </summary>
    internal void Open(IReadOnlyList<string> roots, string? panelFilter, bool startAtOnce = false)
    {
        var window = Window ??= Create();
        // I-02: the setup form offers the active panel's folder as its large Scan button.
        if (window.CanAddSession) window.AddSession(new DiskSpaceViewModel(services) { OfferedPanelFilter = panelFilter, PanelFolder = services.ActivePanelFolder?.Invoke() },
            roots, startAtOnce && roots.Count > 0);
        else window.ExplainSessionLimit();
        BringForward();
    }
    public void OpenObservations(AnalysisSnapshot snapshot)
    {
        var window = Window ??= Create();
        if (window.CanAddSession) window.AddSession(new DiskSpaceViewModel(snapshot));
        else window.ExplainSessionLimit();
        BringForward();
    }
    /// <summary>
    /// M-26: opens a history entry as a tab of the managed Disk usage window, so New analysis works beside it, its marks
    /// count when FileCat asks before exiting, and Continue in FileCat keeps it reachable. The source is owned from here.
    /// </summary>
    internal async Task OpenHistoryAsync(AnalysisHistoryOpenSource source, CancellationToken cancellation)
    {
        var window = Window ??= Create();
        if (!window.CanAddSession)
        {
            await source.DisposeAsync();
            window.ExplainSessionLimit(); BringForward();
            throw new InvalidOperationException("Eight analyses are open in the Disk usage window. Close one, then open this history entry again.");
        }
        await window.AddHistorySessionAsync(services, source, cancellation);
        BringForward();
    }
    internal void OpenIndexedPreview(IReadOnlyList<string> roots)
    {
        var window = Window ??= Create(indexedPreview: true);
        if (window.CanAddSession) window.AddSession(new DiskSpaceViewModel(services, indexedStorage: true) { PanelFolder = services.ActivePanelFolder?.Invoke() }, roots);
        else window.ExplainSessionLimit();
        BringForward();
    }
    private DiskSpaceWindow Create(bool indexedPreview = false)
    {
        var window = new DiskSpaceWindow(() => { if (indexedPreview) OpenIndexedPreview([]); else Open([]); },
            () => services.Keymap, AnalysisSessionAdmission.Shared, services);
        window.Closed += (_, _) => Window = null; return window;
    }
    public void Dispose() { Window?.ForceClose(); Window = null; }
}
