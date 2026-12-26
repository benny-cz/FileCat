using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>One process-wide cap, including pending opens and owners still closing in old windows.</summary>
internal sealed class AnalysisSessionAdmission
{
    internal static AnalysisSessionAdmission Shared { get; } = new();
    private readonly object _gate = new();
    private int _reserved;
    private bool _failedClose;
    internal event Action? Changed;
    internal static LocalizedText FailedCloseMessage => DiskUsageServicesMsg.AnalysisCouldNotCloseCompletelyText;
    internal bool HasFailedClose { get { lock (_gate) return _failedClose; } }
    internal bool HasCapacity { get { lock (_gate) return _reserved < AnalysisLimits.Sessions; } }
    internal LocalizedText Refusal { get { lock (_gate) return Fmt.Sentences(DiskUsageServicesMsg.EightAnalysesOpenText,
        _failedClose ? DiskUsageServicesMsg.SomeAnalysesNotClosedText : DiskUsageServicesMsg.WaitForAnalysisToCloseText); } }
    internal Slot Acquire()
    {
        lock (_gate)
        {
            if (_reserved >= AnalysisLimits.Sessions)
                throw Fault.New<InvalidOperationException>(Refusal);
            _reserved++;
        }
        NotifyChanged(); return new(this);
    }
    private void Release() { lock (_gate) _reserved--; NotifyChanged(); }
    private void FailedClose() { lock (_gate) _failedClose = true; NotifyChanged(); }
    private void NotifyChanged()
    {
        // UI notifications cannot acquire authority over successful admission or actual closure.
        // One stale/closed subscriber must not strand a place or suppress other windows.
        foreach (Action observer in Changed?.GetInvocationList() ?? [])
            try { observer(); } catch (Exception) { }
    }
    internal sealed class Slot(AnalysisSessionAdmission owner)
    {
        private int _closing;
        internal async Task CloseAfterAsync(Task actualClose)
        {
            if (Interlocked.Exchange(ref _closing, 1) != 0) throw Fault.New<InvalidOperationException>(DiskUsageServicesMsg.AnalysisAdmissionAlreadyTransferredToClosureText);
            // An unverified failed close keeps its reservation until process exit. Another window
            // must not reclaim it merely because a tab or its error notification disappeared.
            try { await actualClose.ConfigureAwait(false); }
            catch { owner.FailedClose(); throw; }
            owner.Release();
        }
    }
}
