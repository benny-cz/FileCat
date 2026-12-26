using System.Collections.Immutable;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

public sealed partial class DiskSpaceViewModel
{
    private ImmutableArray<string> _runtimeRoots = [];
    private AnalysisComponentPreset _runtimeComponents;
    private AnalysisSession? _rescanSession;
    private bool _rescanIssued;
    public bool IsRescanning { get; private set; }
    public LocalizedText? RescanUnavailableReason => _disposed ? DiskUsageMsg.ThisAnalysisClosedText :
        _services is null || _acquisition is null || _session is null || _runtimeRoots.IsEmpty || Comparison is not null
            ? DiskUsageMsg.OnlyAnalysisStartedThisWindowCanText :
        _rescanIssued ? DiskUsageMsg.ThisResultAlreadyHasNewerObservationText :
        IsPreparing || Running || IsRescanning || !_session.Completion.IsCompletedSuccessfully
            ? DiskUsageMsg.WaitCurrentScanItsSourceHandlesText :
        _session.SourceCloseFailures != 0 || _bindingCloseError is not null || _actualWork.HasUnconfirmedClose
            ? DiskUsageMsg.SourceClosureCouldNotConfirmedKeepText :
        Tree is null ? DiskUsageMsg.WaitCapturedResultToDisplayedText : AnalysisAdmission.Refusal();
    public bool CanRescan => RescanUnavailableReason is null;
    internal AnalysisIndexedAcquisition? BranchRuntime => !_disposed && !IsPreparing && !IsRescanning && !Running &&
        !IsIndexedRuntimePreview && _bindingCloseError is null && !_actualWork.HasUnconfirmedClose &&
        _acquisition is { HasRuntimeBranchContext: true } acquisition ? acquisition : null;
    internal AnalysisIndexedAcquisition? PanelResultsRuntime
    {
        get
        {
            if (_disposed || _bindingCloseError is not null || _actualWork.HasUnconfirmedClose) return null;
            return _acquisition ?? (_transferredPanelRuntime?.TryGetTarget(out var runtime) == true ? runtime : null);
        }
    }
    internal LocalizedText? RuntimeChangeHints(bool staleOnly = false) => _disposed ? null : _acquisition?.ReadRuntimeChangeHints(staleOnly);

    private static string RuntimeReopenLocator(IAnalysisBackend source)
        => AnalysisIndexedAcquisition.RuntimeReopenLocator(source);

    // A sibling tab keeps every old mark, basket reference, immutable revision and save owner
    // in its original epoch. Numeric path IDs are never silently reassigned to the new result.
    internal async Task<DiskSpaceViewModel?> CreateRescannedAsync()
    {
        if (RescanUnavailableReason is { } refusal) { SetStatus(refusal); return null; }
        var services = _services!; var previous = _acquisition!; var previousPhase = Phase;
        var view = _publishedView!; var before = Tree!;
        string scope = Selection.Scope; string? focus = Selection.Focus;
        using var actualWork = _actualWork.Enter();
        using var preparation = new CancellationTokenSource(); _preparationCancel = preparation;
        var binding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _bindingCompletion = binding;
        AnalysisIndexedAcquisition? next = null; DiskSpaceViewModel? result = null;
        var prepared = new List<IAnalysisBackend>();
        IsRescanning = IsPreparing = true;
        void HealthChanged(string device, DeviceHealth health)
        {
            if (health != DeviceHealth.NotResponding) return;
            services.Ui.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_preparationCancel, preparation) || device != _preparationDevice) return;
                preparation.Cancel(); SetStatus(DiskUsageMsg.RescanBindingStoppedBecauseDeviceNot);
            });
        }
        services.Io.HealthChanged += HealthChanged;
        try
        {
            SetStatus(DiskUsageMsg.RevalidatingCapturedLocationsThisResultIts);
            preparation.Token.ThrowIfCancellationRequested();
            next = await AnalysisIndexedAcquisition.PrepareRescanAsync(previous, preparation.Token, key => _preparationDevice = key);
            foreach (string path in _runtimeRoots)
            {
                preparation.Token.ThrowIfCancellationRequested();
                _preparationDevice = PathUtil.GetDeviceKey(path);
                var source = await AnalysisIo.Run(services.Io, _preparationDevice, _ => _prepareSource(path), preparation.Token);
                prepared.Add(source); // Own a late native return before observing cancellation.
                preparation.Token.ThrowIfCancellationRequested();
            }
            if (_disposed) return null;
            Phase = AnalysisPhase.Refreshing;
            SetStatus(DiskUsageMsg.RescanningMetadataPreviousResultStaysThis);
            preparation.Token.ThrowIfCancellationRequested();
            if (_disposed) return null;
            var progress = new LatestProgress(services.Ui, update =>
            {
                if (_disposed || !IsRescanning || _rescanSession is null || update.SessionId != before.Snapshot.Identity.SessionId ||
                    update.Epoch != before.Snapshot.Identity.Epoch + 1) return;
                Phase = update.Phase;
                SetStatus(DiskUsageMsg.RescanProgress(PhaseLabel(update.Phase), DiskUsageMsg.ObservedPathsCountText(update.ObservedPaths), DiskUsageMsg.IssuesCountText(Counted(update.Issues))));
            });
            var session = next.Start(prepared.ToArray(), progress, _runtimeComponents);
            _rescanSession = session; _rescanIssued = true; prepared.Clear();
            _preparationCancel = null; _preparationDevice = null; IsPreparing = false; Changed?.Invoke();
            await session.Completion; // Stop retains a partial successor; actual native work remains owned.
            if (_disposed) return null;
            var snapshot = session.Snapshot();
            result = new(services, _prepareSource, _indexedStorage)
            {
                _session = session, _acquisition = next, _runtimeRoots = _runtimeRoots, _runtimeComponents = _runtimeComponents,
                Components = _runtimeComponents, Phase = snapshot.Phase, SourceCloseFailures = session.SourceCloseFailures,
                Metric = view.Metric, Chart = Chart, ColorDimension = ColorDimension, Grouping = view.Grouping,
                Query = view.Query, RootFilter = view.Root, CaseSensitive = view.CaseSensitive, PanelFilter = view.PanelFilter,
                ShowUnknownFilterResults = view.ShowUnknown, Sort = view.Sort, SortDescending = view.SortDescending,
                _rootDisplayIds = view.RootDisplayIds,
                _privateStorageUnavailable = next.MemoryPreparationNotice is not null
            };
            next = null;
            result.SetContinuityNotice(result._acquisition!.Profile);
            result.HistoryObservation = result.ObserveHistoryAsync(result._acquisition);
            string newScope = AnalysisRefreshNavigation.Map(before, snapshot, scope) ?? AnalysisTree.RootKey;
            result.Selection.ResetNavigation(newScope);
            await result.RebuildAsync(true, preparation.Token);
            if (_disposed) return null;
            if (result.Tree is null) throw Fault.New<InvalidOperationException>(DiskUsageMsg.RefreshedViewCouldNotPreparedText);
            string? newFocus = focus is null ? null : AnalysisRefreshNavigation.Map(before, snapshot, focus);
            if (newFocus is not null && result.Tree.Items.ContainsKey(newFocus)) result.Focus(newFocus);
            result.SetStatus(Fmt.Sentences(DiskUsageMsg.RescanResultText(PhaseLabel(snapshot.Phase)),
                session.SourceCloseFailures == 0 ? null : DiskUsageMsg.AnotherRescanUnavailableText,
                focus is not null && newFocus is null ? DiskUsageMsg.FocusedEntryNotVerifiedText : null));
            SetStatus(DiskUsageMsg.RescanFinishedRefreshedObservationsOpenNew);
            var published = result; result = null; return published;
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        { SetStatus(DiskUsageMsg.RescanBindingStoppedPreviousObservations); return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        { SetStatus(DiskUsageMsg.RescanUnavailable(ErrorText.ForPeople(error))); return null; }
        finally
        {
            try
            {
                var closes = prepared.Select(ReleasePreparedSourceAsync).ToList();
                if (next is not null) closes.Add(next.DisposeAsync().AsTask());
                if (result is not null) { result.Dispose(); closes.Add(result.CloseCompletion); }
                await Task.WhenAll(closes);
            }
            catch (Exception error)
            { _bindingCloseError ??= error; SetStatus(DiskUsageMsg.RescanHandlesCouldNotClosedKeep); }
            finally
            {
                services.Io.HealthChanged -= HealthChanged;
                if (ReferenceEquals(_preparationCancel, preparation)) _preparationCancel = null;
                _preparationDevice = null; _rescanSession = null; IsPreparing = IsRescanning = false; Phase = previousPhase;
                binding.TrySetResult(); if (!_disposed) Changed?.Invoke();
            }
        }
    }
}
