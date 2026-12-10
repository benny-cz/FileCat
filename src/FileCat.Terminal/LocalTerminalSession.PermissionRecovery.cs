using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private PermissionCurrentObservation? _permissionCurrent;
    private string? _permissionCurrentProblem;
    private CancellationTokenSource? _permissionCurrentStop;
    private bool _permissionCurrentBusy;
    private int _permissionCurrentGeneration;

    private void CancelPermissionCurrent()
    {
        ++_permissionCurrentGeneration;
        CancelWork(_permissionCurrentStop);
        _permissionCurrentStop = null;
        _permissionCurrent = null;
        _permissionCurrentProblem = null;
        _permissionCurrentBusy = false;
        _interruptedMessage = "";
    }

    private void ReadPermissionCurrent() => ReadPermissionCurrent(pathChecked: false);

    private void ReadPermissionCurrent(bool pathChecked)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        { _interruptedMessage = "Bound current-object inspection requires Linux, macOS or Windows."; return; }
        if (_interrupted.ElementAtOrDefault(_interruptedIndex) is not { IsPermissions: true, PermissionReview: { ServerPath: false } } job ||
            job.Sources.ElementAtOrDefault(_artifactIndex) is not { } path)
        { _interruptedMessage = "Select a retained local permission source to inspect."; return; }
        // The source's refusal stats its path: read off the loop, and the read starts when it passes, for this very source
        // (review round 3, past pages #3's list).
        if (!pathChecked)
        {
            int index = _interruptedIndex, artifact = _artifactIndex;
            var asNow = PageAsNow();
            WhenPathAllowed(path, () => asNow() && _interruptedIndex == index && _artifactIndex == artifact,
                () => ReadPermissionCurrent(pathChecked: true), problem: new(() => _interruptedMessage, value => _interruptedMessage = value ?? ""));
            return;
        }
        CancelPermissionCurrent();
        _permissionCurrentBusy = true;
        _interruptedMessage = "Reading the current path. It may now name a different object.";
        int generation = _permissionCurrentGeneration, interrupted = _interruptedGeneration, source = _artifactIndex;
        var stop = _permissionCurrentStop = new CancellationTokenSource();
        _ = ReadPermissionCurrentAsync(job, source, path, generation, interrupted, stop);
    }

    private async Task ReadPermissionCurrentAsync(InterruptedJob job, int source, string path, int generation,
        int interrupted, CancellationTokenSource stop)
    {
        PermissionCurrentObservation? observation = null;
        string? problem = null;
        try
        {
            observation = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => OperatingSystem.IsWindows()
                    ? WindowsPermissionJournalRecovery.InspectCurrent(job, source, ct)
                    : PermissionJournalRecovery.InspectCurrentUnix(job, source, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        if (!_owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.Interrupted) || generation != _permissionCurrentGeneration ||
                interrupted != _interruptedGeneration || source != _artifactIndex)
            { stop.Dispose(); return; }
            _permissionCurrent = observation;
            _permissionCurrentProblem = problem;
            _permissionCurrentBusy = false;
            _interruptedMessage = observation?.SameReviewedObject switch
            {
                true => "The current path still names the recorded object; inspect its live security below.",
                false => "A different object now occupies this path. No recovery action was taken.",
                _ => problem ?? observation?.Problem ?? "Current identity could not be matched to the retained intent."
            };
            if (ReferenceEquals(_permissionCurrentStop, stop)) _permissionCurrentStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }
}
