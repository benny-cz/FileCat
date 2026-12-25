using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static Button ResultsButton()
    {
        var button = new Button { Content = DiskUsageWindowMsg.ShowSelectionInResults, IsEnabled = false };
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private static LocalizedText? PanelResultsRefusal(AppServices? services, int selected)
    {
        if (services?.ShowAnalysisPanelFolder is null) return DiskUsageWindowMsg.MainFileCatWorkspaceUnavailableText;
        if (selected == 0) return DiskUsageServicesMsg.MarkEntriesFocusOneObservedPathText;
        return selected > AnalysisPanelFolder.MaximumEntries ? AnalysisPanelResults.LimitMessage : null;
    }

    private static void UpdateResultsButton(Button button, AppServices? services, int selected) =>
        UpdatePanelCommand(button, PanelResultsRefusal(services, selected),
            DiskUsageWindowMsg.ShowSelectionInResultsHelp);

    private async Task ShowPanelResultsAsync(AppServices services, CleanupSelection selection, IReadOnlyList<RootBinding> roots, AnalysisTaint taint,
        Func<ulong, CancellationToken, Task<AnalysisPathMetadata>> read, AnalysisIndexedAcquisition? owner,
        SessionIdentity revision, CancellationToken cancellation)
    {
        var listing = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.ReadingSelectedObservations,
            token => AnalysisPanelResults.ReadAsync(selection.Paths, selection.Label, roots, taint, read, token,
                owner is null ? null : (path, ct) => owner.CapturePanelTargetAsync(revision, roots, path, read, ct)), cancellation,
            DiskUsageWindowMsg.ReadingSelectedObservationsHelp);
        cancellation.ThrowIfCancellationRequested();
        if (_closed || services.ShowAnalysisPanelFolder?.Invoke(listing) != true)
            throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.MainFileCatWorkspaceUnavailableText);
    }

    private sealed partial class SessionView
    {
        private readonly Button _openPanelResults = ResultsButton();

        private async Task OpenPanelResultsAsync(CleanupSelection? reviewed = null)
        {
            if (_disposed || _window._dialogs.IsOpen || Model.Tree is not { } tree || Model.HistoryServices is not { } services) return;
            // L-22: the cleanup review passes the entries it reviewed (the basket's too).
            var selected = reviewed ?? CleanupSelection.Capture(Model.Selection, FocusedCleanupPath, basket: false);
            if (PanelResultsRefusal(services, selected.Paths.Count) is not null) return;
            using var work = _actualWork.Enter();
            using var owner = Model.RetainDisplayedOwner();
            var snapshot = tree.Snapshot;
            Model.Interaction(true);
            try
            {
                await _window.ShowPanelResultsAsync(services, selected, snapshot.Roots, snapshot.Taint,
                    (id, token) => ReadRecipeMemoryPathAsync(snapshot, id, token), Model.PanelResultsRuntime, snapshot.Identity, Model.HistoryLifetime);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _actualWork.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.ResultsNotOpened(ErrorText.ForPeople(error)));
            }
            finally { Model.Interaction(false); }
        }
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _openPanelResults = ResultsButton();

        private async Task OpenPanelResultsAsync(CleanupSelection? reviewed = null)
        {
            if (_disposed || _window._dialogs.IsOpen || _actualWork.HasUnconfirmedClose || _services is not { } services) return;
            var selected = reviewed ?? CleanupSelection.Capture(_selection, _focus == 0 ? null : _focus, basket: false);
            if (PanelResultsRefusal(services, selected.Paths.Count) is not null) return;
            using var work = _actualWork.Enter();
            Interaction(true);
            try
            {
                var descriptor = _source.Descriptor;
                await _window.ShowPanelResultsAsync(services, selected, descriptor.Roots, descriptor.Taint,
                    _source.ReadPathAsync, _runtimeAcquisition, descriptor.Identity, _selectionLifetime.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _status.Text = DiskUsageWindowMsg.ResultsNotOpened(ErrorText.ForPeople(error));
            }
            finally { Interaction(false); }
        }
    }
}
