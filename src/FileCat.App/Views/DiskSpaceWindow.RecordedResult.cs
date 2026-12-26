using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly TextBlock _previewNotice = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button _recordedResult = new() { Content = DiskUsageWindowMsg.OpenRecordedResult }, _cancelRecorded = new() { Content = DiskUsageWindowMsg.StopOpening, IsVisible = false };
        private readonly Border _recordedHelp = new() { Focusable = true };
        private CancellationTokenSource? _recordedOpenCancel;
        private bool _openingRecorded;
        private LocalizedText? _recordedReason;

        private void AddRecordedResultControls(StackPanel toolbar)
        {
            _recordedHelp.Child = _recordedResult; FocusFrameWhileOff(_recordedHelp, _recordedResult);
            var bar = new WrapPanel { ItemSpacing = 8, Children = { _recordedHelp, _cancelRecorded } };
            toolbar.Children.Add(_previewNotice); toolbar.Children.Add(bar);
            AutomationProperties.SetName(_previewNotice, DiskUsageWindowMsg.RecordedPreviewNotice);
            AutomationProperties.SetName(_recordedHelp, DiskUsageWindowMsg.OpenAllRecorded);
            _recordedResult.Click += async (_, _) => await OpenRecordedResultAsync();
            _cancelRecorded.Click += (_, _) =>
            {
                _recordedOpenCancel?.Cancel();
                Model.SetStatus(DiskUsageWindowMsg.StoppingResultOpening);
                RefreshRecordedResultAvailability();
            };
            RefreshRecordedResultAvailability();
        }

        private void RefreshRecordedResultAvailability()
        {
            if (_disposed) return;
            _previewNotice.Text = Model.RuntimePreviewNotice; _previewNotice.IsVisible = Model.RuntimePreviewNotice is not null;
            _recordedHelp.IsVisible = Model.IsIndexedRuntimePreview;
            var refusal = _openingRecorded ? DiskUsageWindowMsg.RecordedResultBeingPreparedText : Model.RecordedResultUnavailableReason ??
                (!_window.CanAddSession ? _window._admissionPool.Refusal : null);
            _recordedResult.IsEnabled = refusal is null;
            var detail = refusal ?? DiskUsageWindowMsg.OpenRecordedResultHelpText;
            if (_recordedReason != detail)
            {
                _recordedReason = detail;
                AutomationProperties.SetHelpText(_recordedHelp, detail);
                ToolTip.SetTip(_recordedHelp, new RichTip(DiskUsageWindowMsg.AllRecordedObservations, detail: detail));
            }
            _cancelRecorded.IsVisible = _openingRecorded; _cancelRecorded.IsEnabled = _recordedOpenCancel?.IsCancellationRequested == false;
        }

        private async Task OpenRecordedResultAsync()
        {
            if (_disposed || _openingRecorded || Model.HistoryServices is null) return;
            // The preview's view updates wait while the recorded result takes over its displayed revision.
            _openingRecorded = true; IDisposable? held = null;
            try { held = await Model.HoldViewUpdatesAsync(Model.HistoryLifetime); }
            catch (OperationCanceledException) { }
            finally { _openingRecorded = false; }
            if (held is null) return;
            using (held) await OpenHeldRecordedResultAsync();
        }

        private async Task OpenHeldRecordedResultAsync()
        {
            if (_disposed || _openingRecorded || Model.HistoryServices is not { } services) return;
            if (Model.RecordedResultUnavailableReason is { } refusal) { Model.SetStatus(DiskUsageWindowMsg.RecordedResultUnavailable(refusal)); RefreshRecordedResultAvailability(); return; }
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Model.HistoryLifetime);
            using var captured = Model.CaptureDisplayedRevision(); var before = captured.Snapshot;
            var saved = Model.PublishedReportView; string scope = Model.Selection.Scope; string? focus = Model.Selection.Focus;
            ulong? restoredFocus = null; LocalizedText? scopeNotice = null;
            _openingRecorded = true; _recordedOpenCancel = cancel;
            try
            {
                RefreshRecordedResultAvailability();
                Model.SetStatus(DiskUsageWindowMsg.OpeningEveryRecordedEntry);
                await _window.AddPreparedIndexedSessionAsync(Model.AcquireRecordedDatasetAsync, saved.Metric, null, saved, cancel.Token, services,
                    historyNotice: Model.HistoryNotice, tabRole: AnalysisTabRole.Recorded, prepareView: async (current, token) =>
                    {
                        if (before.Identity.SessionId != current.Descriptor.Identity.SessionId || before.Identity.Epoch != current.Descriptor.Identity.Epoch ||
                            before.Identity.HostProfile != current.Descriptor.Identity.HostProfile)
                            throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.CaptureChangedBeforeOpeningText);
                        var aggregate = AnalysisSavedCatalog.SplitAggregationScope(scope);
                        string nextScope = aggregate.Scope;
                        if (aggregate.Skipped != 0)
                            scopeNotice = DiskUsageWindowMsg.PreviewSubsetClearedText;
                        if (saved.Grouping == AnalysisGroupingDimension.FolderHierarchy)
                        {
                            var mappedScope = await MatchAsync(aggregate.Scope, directory: true);
                            nextScope = mappedScope is { } id ? AnalysisTree.Key(id) : AnalysisTree.RootKey;
                            if (aggregate.Scope != AnalysisTree.RootKey && mappedScope is null)
                                scopeNotice = DiskUsageWindowMsg.PreviewFolderUnverifiedText;
                        }
                        restoredFocus = saved.Grouping == AnalysisGroupingDimension.FolderHierarchy ? await MatchAsync(focus, directory: false) : null;
                        return saved with { Scope = nextScope };

                        async Task<ulong?> MatchAsync(string? key, bool directory)
                        {
                            if (key is null || !key.StartsWith("n:", StringComparison.Ordinal) ||
                                !ulong.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)) return null;
                            var previous = before.Nodes.FirstOrDefault(node => node.Id == id);
                            if (previous is null || directory && previous.Kind != AnalysisKind.Directory) return null;
                            AnalysisPathMetadata next;
                            try { next = await current.ReadPathAsync(id, token); } catch (ArgumentOutOfRangeException) { return null; }
                            return previous.RootId == next.RootId && previous.Kind == next.Kind && previous.Name == next.Name &&
                                previous.NameEncoding == next.NameEncoding && previous.ObservedIdentity == next.ObservedIdentity &&
                                (previous.RawName.IsDefaultOrEmpty ? AnalysisRawNames.Encode(previous.NameEncoding, previous.Name).AsSpan() : previous.RawName.AsSpan())
                                    .SequenceEqual(next.RawName.IsDefaultOrEmpty ? AnalysisRawNames.Encode(next.NameEncoding, next.Name) : next.RawName.AsSpan()) ? id : null;
                        }
                    }, restoredFocus: () => restoredFocus, runtimeHandoff: () => Model.DetachRecordedResultOwner(), preparedViewNotice: () => scopeNotice);
                Model.RecordedResultPublished();
            }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus(error is OperationCanceledException ? DiskUsageWindowMsg.OpeningStopped
                    : Fmt.Sentences(DiskUsageWindowMsg.RecordedResultUnavailableText(ErrorText.ForPeople(error)), DiskUsageWindowMsg.PreviewAndScanKeptText));
            }
            finally { _recordedOpenCancel = null; _openingRecorded = false; if (!_disposed) RefreshRecordedResultAvailability(); }
        }
    }
}
