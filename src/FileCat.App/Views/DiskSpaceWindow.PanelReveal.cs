using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static string RevealHelp => DiskUsageWindowMsg.RevealHelp;

    private static Button RevealButton()
    {
        var button = new Button { Content = DiskUsageWindowMsg.RevealInPanel, IsEnabled = false };
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private static LocalizedText? PanelRevealRefusal(AppServices? services, AnalysisIndexedAcquisition? owner, ulong? path)
    {
        if (services?.ShowAnalysisPanelTarget is null) return DiskUsageWindowMsg.MainFileCatWorkspaceUnavailableText;
        if (owner?.HasRuntimeBranchContext != true) return DiskUsageWindowMsg.RevealNeedsLiveAnalysisText;
        return path is null ? DiskUsageWindowMsg.SelectObservedFolderText : null;
    }

    private static void UpdateRevealButton(Button button, LocalizedText? refusal) => UpdatePanelCommand(button, refusal, RevealHelp);

    private static void UpdatePanelCommand(Button button, LocalizedText? refusal, string enabledHelp)
    {
        // M-16: as every command, it says why it is unavailable.
        Offer(button, refusal, enabledHelp);
    }

    /// <summary>
    /// Verifies the entry and shows it in the workspace. A file is selected in its folder; a folder opens, or with
    /// <paramref name="selectFolder"/> is selected in the folder that holds it, which also works for a folder that
    /// cannot be listed (M-05).
    /// </summary>
    private async Task RevealPathAsync(AppServices services, AnalysisIndexedAcquisition owner, SessionIdentity revision,
        ulong path, CancellationToken cancellation, bool selectFolder = false)
    {
        var target = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.VerifyingSelectedEntry,
            token => owner.ReadPanelTargetAsync(revision, path, token, selectFolder), cancellation,
            DiskUsageWindowMsg.VerifyingSelectedEntryHelp);
        cancellation.ThrowIfCancellationRequested();
        var show = selectFolder ? services.SelectAnalysisPanelTarget : services.ShowAnalysisPanelTarget;
        if (_closed || show?.Invoke(target) != true)
            throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.MainFileCatWorkspaceUnavailableText);
    }

    private sealed partial class SessionView
    {
        private readonly Button _revealInPanel = RevealButton();
        private ulong? FocusedRevealPath => Model.Tree?.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.CapturedNode is
            { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true } node &&
            node is { Kind: AnalysisKind.Directory } or { Kind: AnalysisKind.File, ParentId: > 0 } ? node.Id : null;

        private async Task RevealFocusedPathAsync(ulong? path, SessionIdentity? revision)
        {
            if (_disposed || _window._dialogs.IsOpen || PanelRevealRefusal(Model.HistoryServices, Model.BranchRuntime, path) is not null) return;
            if (revision is null || revision != Model.Tree?.Snapshot.Identity)
            {
                Model.SetStatus(DiskUsageWindowMsg.RevisionChangedSelectEntry);
                return;
            }
            using var work = _actualWork.Enter();
            Model.Interaction(true);
            try
            {
                await _window.RevealPathAsync(Model.HistoryServices!, Model.BranchRuntime!, revision, path!.Value, Model.HistoryLifetime);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _actualWork.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.RevealUnavailable(ErrorText.ForPeople(error)));
            }
            finally { Model.Interaction(false); }
        }
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _revealInPanel = RevealButton();
        private ulong? FocusedRevealPath => _focus != 0 && _shownInspection?.Row.Path is
            { IncludedByPolicy: true, MetadataState: MeasurementState.Known, Cloud: not true } path && path.Id == _focus &&
            path is { Kind: AnalysisKind.Directory } or { Kind: AnalysisKind.File, ParentId: > 0 } ? _focus : null;

        private async Task RevealFocusedPathAsync()
        {
            var path = FocusedRevealPath;
            if (_disposed || _window._dialogs.IsOpen || PanelRevealRefusal(_services, _runtimeAcquisition, path) is not null) return;
            using var work = _actualWork.Enter();
            Interaction(true);
            try
            {
                await _window.RevealPathAsync(_services!, _runtimeAcquisition!, _source.Descriptor.Identity, path!.Value, _selectionLifetime.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed) _inspectorStatus.Text = DiskUsageWindowMsg.RevealUnavailable(ErrorText.ForPeople(error));
            }
            finally { Interaction(false); }
        }
    }
}
