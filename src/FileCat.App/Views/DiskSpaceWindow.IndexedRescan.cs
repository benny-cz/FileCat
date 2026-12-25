using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Threading;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        private readonly Button _runtimeRescan = new() { Content = DiskUsageWindow2Msg.RescanAll },
            _runtimePause = new() { Content = DiskUsageWindowMsg.PauseRescan, IsVisible = false }, _runtimeStop = new() { Content = DiskUsageWindowMsg.StopRescan, IsVisible = false };
        private readonly Border _runtimeRescanHelp = new() { Focusable = true };
        private CancellationTokenSource? _runtimeRescanCancel;
        private AnalysisIndexedAcquisition? _runtimeRefresh;
        private bool _runtimeRescanIssued;
        private AnalysisPhase _runtimePhase;

        private void AddRuntimeRescanControls(WrapPanel bar)
        {
            _runtimeRescanHelp.Child = _runtimeRescan; FocusFrameWhileOff(_runtimeRescanHelp, _runtimeRescan); bar.Children.Add(_runtimeRescanHelp); bar.Children.Add(_runtimePause); bar.Children.Add(_runtimeStop);
            AddBranchRefreshControls(bar);
            AutomationProperties.SetName(_runtimeRescanHelp, DiskUsageWindowMsg.RescanCapturedLocations);
            _runtimeRescan.Click += async (_, _) => await RescanRuntimeAsync();
            _runtimePause.Click += (_, _) =>
            {
                if (_runtimeRefresh is null) return;
                try
                {
                    if (_runtimePhase is AnalysisPhase.Paused or AnalysisPhase.Pausing) _runtimeRefresh.RuntimeSession.Resume();
                    else _runtimeRefresh.RuntimeSession.Pause();
                }
                catch (ObjectDisposedException) { }
            };
            _runtimeStop.Click += (_, _) => StopRuntimeRescan();
            ToolTip.SetTip(_runtimePause, new RichTip(DiskUsageWindowMsg.PauseContinueRescan, detail: DiskUsageWindowMsg.PauseNewWorkCurrentRescanPrevious));
            ToolTip.SetTip(_runtimeStop, new RichTip(DiskUsageWindowMsg.StopTheRescan, detail: DiskUsageWindowMsg.StopSchedulingNewWorkKeepPartial));
            RefreshRuntimeRescanControls();
        }

        internal void RefreshRuntimeRescanControls()
        {
            if (_disposed) return;
            RefreshVolumeCapacityRibbon(_volumeCapacityRibbon, CurrentCapacity);
            RefreshBranchAvailability();
            var refusal = _runtimeAcquisition is null ? DiskUsageWindowMsg.TheseCapturedObservationsHaveNoRuntimeText :
                _runtimeRescanIssued ? DiskUsageWindowMsg.ThisEpochHasStartedSuccessorRescanText :
                _runtimeAcquisition.RuntimeHasSuccessor ? DiskUsageWindowMsg.ThisEpochAlreadyHasSuccessorRescanText :
                _runtimeRescanCancel is not null || _runtimeBranchCancel is not null ? DiskUsageWindowMsg.AnalysisRefreshAlreadyProgressText :
                !_runtimeAcquisition.HasRuntimeRescanContext ? DiskUsageWindowMsg.WaitActualSourceClosureUnconfirmedSourceText :
                !_window._admissionPool.HasCapacity ? _window._admissionPool.Refusal :
                _actualWork.HasUnconfirmedClose ? DiskUsageWindowMsg.OwnerCouldNotClosePreserveThisText : null;
            Offer(_runtimeRescan, refusal, DiskUsageWindowMsg.ScanSameCapturedLocationsComponentPolicy);
            string detail = refusal?.ToString() ?? DiskUsageWindowMsg.ScanSameCapturedLocationsComponentPolicy;
            AutomationProperties.SetHelpText(_runtimeRescanHelp, detail);
            ToolTip.SetTip(_runtimeRescanHelp, new RichTip(DiskUsageWindowMsg.RescanCapturedLocations, detail: detail));
            bool active = _runtimeRescanCancel is not null;
            _runtimeStop.IsVisible = active; _runtimePause.IsVisible = active && _runtimeRefresh is not null;
            _runtimePause.Content = _runtimePhase is AnalysisPhase.Paused or AnalysisPhase.Pausing ? DiskUsageWindowMsg.ContinueRescan : DiskUsageWindowMsg.PauseRescan;
        }

        private void StopRuntimeRescan()
        {
            if (_runtimeRefresh is null) { _runtimeRescanCancel?.Cancel(); return; }
            try { _runtimeRefresh.RuntimeSession.Stop(); } catch (ObjectDisposedException) { }
        }

        private async Task RescanRuntimeAsync()
        {
            if (_disposed || _runtimeRescanCancel is not null || _runtimeBranchCancel is not null || _runtimeRescanIssued || _runtimeAcquisition is not { HasRuntimeRescanContext: true } original || _services is null)
                return;
            using var actual = _actualWork.Enter();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _runtimeRescanCancel = cancel; _runtimePhase = AnalysisPhase.Scanning;
            var captured = CapturePublishedView(); ulong scope = _scope, focus = _focus;
            ulong? restored = null;
            string? preparingDevice = null; bool bindingUnresponsive = false;
            void HealthChanged(string device, DeviceHealth health)
            {
                if (health != DeviceHealth.NotResponding) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed || !ReferenceEquals(_runtimeRescanCancel, cancel) || _runtimeRefresh is not null ||
                        !StringComparer.OrdinalIgnoreCase.Equals(device, Volatile.Read(ref preparingDevice))) return;
                    bindingUnresponsive = true; cancel.Cancel();
                    _status.Text = DiskUsageWindowMsg.RescanBindingStoppedBecauseDeviceNot;
                });
            }
            _services.Io.HealthChanged += HealthChanged;
            var progress = new Progress<AnalysisProgress>(update => Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || !ReferenceEquals(_runtimeRescanCancel, cancel) || update.SessionId != _source.Descriptor.Identity.SessionId ||
                    update.Epoch != _source.Descriptor.Identity.Epoch + 1) return;
                _runtimePhase = update.Phase;
                _status.Text = DiskUsageMsg.RescanProgress(DiskSpaceViewModel.PhaseLabel(update.Phase), DiskUsageMsg.ObservedPathsCountText((long)update.ObservedPaths),
                    DiskUsageMsg.IssuesCountText((long)update.Issues));
                RefreshRuntimeRescanControls();
            }));
            RefreshRuntimeRescanControls();
            try
            {
                await _window.AddOwnedAcquisitionAsync(_services, async token =>
                {
                    var next = await original.BeginRescanAsync(progress, token, device => Volatile.Write(ref preparingDevice, device));
                    _runtimeRefresh = next; _runtimeRescanIssued = true;
                    if (_disposed) { await next.DisposeAsync(); token.ThrowIfCancellationRequested(); throw new ObjectDisposedException(nameof(IndexedSessionView)); }
                    RefreshRuntimeRescanControls(); return next;
                }, captured with { Scope = AnalysisTree.RootKey }, cancel.Token, async (current, token) =>
                {
                    ulong? mappedScope = captured.Grouping == AnalysisGroupingDimension.FolderHierarchy
                        ? await AnalysisRefreshNavigation.MapAsync(_source, current, scope, token) : null;
                    restored = focus == 0 || captured.Grouping != AnalysisGroupingDimension.FolderHierarchy ? null : await AnalysisRefreshNavigation.MapAsync(_source, current, focus, token);
                    return captured with { Scope = mappedScope is > 0 ? AnalysisTree.Key(mappedScope.Value) : AnalysisTree.RootKey };
                }, () => restored, tabRole: AnalysisTabRole.Rescan);
                if (!_disposed) _status.Text = DiskUsageWindowMsg.RefreshedObservationsOpenedAnotherTabThis;
            }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _status.Text = bindingUnresponsive ? DiskUsageWindowMsg.RescanDeviceNotResponding
                    : Fmt.Sentences(DiskUsageWindowMsg.RescanUnavailableText(ErrorText.ForPeople(error)), DiskUsageWindowMsg.PreviousObservationsKeptText);
            }
            finally
            {
                _services.Io.HealthChanged -= HealthChanged;
                _runtimeRescanCancel = null; _runtimeRefresh = null;
                if (!_disposed) RefreshRuntimeRescanControls();
            }
        }

        internal async Task RestoreRuntimeFocusAsync(ulong focus)
        {
            _publishing = true;
            try
            {
                _list.SelectedItem = _shownPage?.Children.Rows.FirstOrDefault(row => row.Path.Id == focus);
                if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
            }
            finally { _publishing = false; }
            await InspectAsync(focus);
        }
    }
}
