using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private PermissionCurrentObservation? _permissionCurrent;
    private LocalizedText? _permissionCurrentProblem;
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
        _interruptedMessage = null;
    }

    private void ReadPermissionCurrent() => ReadPermissionCurrent(pathChecked: false);

    private void ReadPermissionCurrent(bool pathChecked)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        { _interruptedMessage = RecoveryMsg.BoundCurrentObjectInspectionRequiresLinuxText; return; }
        if (_interrupted.ElementAtOrDefault(_interruptedIndex) is not { IsPermissions: true, PermissionReview: { ServerPath: false } } job ||
            job.Sources.ElementAtOrDefault(_artifactIndex) is not { } path)
        { _interruptedMessage = RecoveryMsg.SelectRetainedLocalPermissionSourceToText; return; }
        // The source's refusal stats its path: read off the loop, and the read starts when it passes, for this very source
        // (review round 3, past pages #3's list).
        if (!pathChecked)
        {
            int index = _interruptedIndex, artifact = _artifactIndex;
            var asNow = PageAsNow();
            WhenPathAllowed(path, () => asNow() && _interruptedIndex == index && _artifactIndex == artifact,
                () => ReadPermissionCurrent(pathChecked: true), problem: new(() => _interruptedMessage, value => _interruptedMessage = value));
            return;
        }
        CancelPermissionCurrent();
        _permissionCurrentBusy = true;
        _interruptedMessage = RecoveryMsg.ReadingCurrentPathItMayNowText;
        int generation = _permissionCurrentGeneration, interrupted = _interruptedGeneration, source = _artifactIndex;
        var stop = _permissionCurrentStop = new CancellationTokenSource();
        _ = ReadPermissionCurrentAsync(job, source, path, generation, interrupted, stop);
    }

    private async Task ReadPermissionCurrentAsync(InterruptedJob job, int source, string path, int generation,
        int interrupted, CancellationTokenSource stop)
    {
        PermissionCurrentObservation? observation = null;
        LocalizedText? problem = null;
        try
        {
            observation = await _io.RunOwned(PathUtil.GetDeviceKey(path), IoPriority.Interactive,
                ct => OperatingSystem.IsWindows()
                    ? WindowsPermissionJournalRecovery.InspectCurrent(job, source, ct)
                    : PermissionJournalRecovery.InspectCurrentUnix(job, source, ct), stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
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
                true => RecoveryMsg.CurrentPathStillNamesRecordedObjectText,
                false => RecoveryMsg.DifferentObjectNowOccupiesThisPathText,
                _ => problem ?? observation?.Problem ?? RecoveryMsg.CurrentIdentityCouldNotMatchedToText
            };
            if (ReferenceEquals(_permissionCurrentStop, stop)) _permissionCurrentStop = null;
            stop.Dispose();
            Changed?.Invoke();
        }, stop.Dispose)) stop.Dispose();
    }
}
