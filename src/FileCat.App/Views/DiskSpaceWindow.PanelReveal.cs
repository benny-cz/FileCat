using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private const string RevealHelp = "Verify the selected entry and open its current folder in the workspace.";

    private static Button RevealButton()
    {
        var button = new Button { Content = "Reveal in panel", IsEnabled = false };
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private static string? PanelRevealRefusal(AppServices? services, AnalysisIndexedAcquisition? owner, ulong? path)
    {
        if (services?.ShowAnalysisPanelTarget is null) return "The main FileCat workspace is unavailable.";
        if (owner?.HasRuntimeBranchContext != true) return "Reveal needs a finished live analysis. Bind a current source to start a fresh scan from a saved analysis.";
        return path is null ? "Select an observed folder or a file within an observed folder." : null;
    }

    private static void UpdateRevealButton(Button button, string? refusal) => UpdatePanelCommand(button, refusal, RevealHelp);

    private static void UpdatePanelCommand(Button button, string? refusal, string enabledHelp)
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
        var target = await IndexedComparisonProgressAsync("Verifying the selected entry",
            token => owner.ReadPanelTargetAsync(revision, path, token, selectFolder), cancellation,
            "FileCat checks the selected entry before opening its current folder in the workspace.");
        cancellation.ThrowIfCancellationRequested();
        var show = selectFolder ? services.SelectAnalysisPanelTarget : services.ShowAnalysisPanelTarget;
        if (_closed || show?.Invoke(target) != true)
            throw new InvalidOperationException("The main FileCat workspace is unavailable.");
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
                Model.SetStatus("The displayed revision changed. Select the entry again.");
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
                if (!_disposed) Model.SetStatus("Reveal unavailable. " + AnalysisNames.Display(error.Message, 380));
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
                if (!_disposed) _inspectorStatus.Text = "Reveal unavailable. " + AnalysisNames.Display(error.Message, 380);
            }
            finally { Interaction(false); }
        }
    }
}
