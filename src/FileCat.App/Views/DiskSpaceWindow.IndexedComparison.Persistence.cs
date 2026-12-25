using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static string? IndexedComparisonNameError(string? name)
    {
        try { AnalysisPrivateInventoryStore.ValidateComparisonName(name ?? ""); return null; }
        catch (ArgumentException) { return DiskUsageWindowMsg.UsePortableFilename(".fcdsc"); }
    }

    private async Task<T> IndexedComparisonProgressAsync<T>(string title, Func<CancellationToken, Task<T>> run, CancellationToken lifetime,
        string? detail = null)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var work = run(cancel.Token); if (work.IsCompleted) return await work;
        var closer = new DialogCloser();
        using var close = cancel.Token.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        var dismissed = _dialogs.ShowCustomAsync(title,
            new TextBlock { Text = detail ?? DiskUsageWindowMsg.WorkingWithObservations, TextWrapping = TextWrapping.Wrap },
            [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
        try { if (await Task.WhenAny(work, dismissed) == dismissed && await dismissed is false) cancel.Cancel(); return await work; }
        finally { closer.Close(null); }
    }

    private async Task OpenIndexedComparisonAsync(AppServices services, CancellationToken lifetime, AnalysisViewWork owner)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime, _indexedLifetime.Token);
        var browsing = new AnalysisViewWork(); bool closed = false, busy = false;
        var closer = new DialogCloser();
        using var close = cancel.Token.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        try
        {
            var name = new TextBox { PlaceholderText = DiskUsageWindowMsg.ComparisonNameExample(".fcdsc"), MaxLength = 120, MinWidth = 220 };
            AutomationProperties.SetName(name, DiskUsageWindowMsg.SavedComparisonFilename);
            var choices = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 600 };
            AutomationProperties.SetName(choices, DiskUsageWindowMsg.SavedComparisons);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is string selected) name.Text = selected; };
            name.TextChanged += (_, _) => error.Text = string.IsNullOrEmpty(name.Text) ? "" : IndexedComparisonNameError(name.Text);
            var browse = new Button { Content = DiskUsageWindowMsg.BrowseSavedComparisons };
            browse.Click += async (_, _) =>
            {
                if (closed || busy) return; using var actual = browsing.Enter(); busy = true; browse.IsEnabled = false;
                try
                {
                    await using var prepared = await AnalysisIndexedAcquisition.PrepareAsync(services, cancel.Token, indexedStorage: false);
                    var names = await prepared.ReadComparisonNamesAsync(cancel.Token);
                    if (closed) return;
                    choices.ItemsSource = names; choices.IsVisible = true; status.Text = DiskUsageWindowMsg.SavedComparisonsFound(names.Length);
                }
                catch (OperationCanceledException) { }
                catch (Exception exception) when (IndexedExpectedError(exception))
                { browsing.RecordUnconfirmedClose(exception); if (!closed) status.Text = DiskUsageWindowMsg.ComparisonNamesUnavailable(ErrorText.ForPeople(exception)); }
                finally { busy = false; if (!closed) browse.IsEnabled = true; }
            };
            var body = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = DiskUsageWindowMsg.OpenBothInventoriesFromProfile, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = DiskUsageWindowMsg.OneIndexedComparisonAtOnce, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = DiskUsageWindowMsg.SavedComparisonsFolder(PathValue.Local(services.Paths.AnalysisSnapshotsDirectory)), TextWrapping = TextWrapping.Wrap },
                browse, status, choices, name, error
            } };
            var accepted = await _dialogs.ShowCustomAsync(DiskUsageWindowMsg.OpenSavedComparison, body,
                [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.OpenComparisonObservations, true)
                    { HelpText = DiskUsageWindowMsg.CloseOpenIndexedComparisonBeforeOpening,
                      IsAvailable = () => !busy && !browsing.HasUnconfirmedClose && CanAddSession && AnalysisIndexedComparison.IndexCapacityRefusal is null && IndexedComparisonNameError(name.Text) is null },
                 new DialogButton(DiskUsageWindowMsg.DeleteSelectedComparison, SavedAnalysisMaintenanceAction.Delete)
                    { HelpText = DiskUsageWindowMsg.ReviewRemovalSelectedPrivateComparisonCopy,
                      IsAvailable = () => !busy && !browsing.HasUnconfirmedClose && choices.SelectedItem is string selected && selected == name.Text }], name, closer: closer);
            closed = true; cancel.Token.ThrowIfCancellationRequested();
            if (accepted is SavedAnalysisMaintenanceAction.Delete && choices.SelectedItem is string selectedName && selectedName == name.Text)
            {
                await browsing.CloseAsync();
                await DeleteIndexedComparisonAsync(services, selectedName, owner, cancel.Token); return;
            }
            if (accepted is not true) return;
            await IndexedComparisonProgressAsync(DiskUsageWindowMsg.OpeningComparison, async token =>
            { await AddSavedIndexedComparisonSessionAsync(services, name.Text!, token); return true; }, cancel.Token);
        }
        finally { closed = true; cancel.Cancel(); await browsing.CloseAsync(); }
    }

    private async Task DeleteIndexedComparisonAsync(AppServices services, string name, AnalysisViewWork owner, CancellationToken cancellation)
    {
        try
        {
            var captured = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.CheckingSavedComparison,
                token => AnalysisOwnedStoreAccess.PrepareComparisonAsync(services, name, owner, token), cancellation);
            OwnedAnalysisComparisonDeletionOutcome outcome;
            try
            {
                if (!await SavedComparisonMaintenanceDialog.ConfirmAsync(_dialogs, captured.Review, services.Paths.AnalysisSnapshotsDirectory, cancellation)) return;
                cancellation.ThrowIfCancellationRequested();
                outcome = await IndexedComparisonProgressAsync(DiskUsageWindowMsg.DeletingSavedComparison, captured.DeleteAsync, cancellation);
            }
            finally { await captured.DisposeAsync(); }
            cancellation.ThrowIfCancellationRequested();
            await ShowComparisonMaintenanceOutcomeAsync(DiskUsageWindowMsg.SavedComparison, outcome.Detail, cancellation);
        }
        catch (OwnedAnalysisComparisonDeletionException error)
        {
            owner.RecordUnconfirmedClose(error);
            if (!cancellation.IsCancellationRequested) await ShowComparisonMaintenanceOutcomeAsync(DiskUsageWindowMsg.SavedComparisonRemoval, error.Outcome.Detail, cancellation);
            throw;
        }
    }
    private async Task ShowComparisonMaintenanceOutcomeAsync(string title, string detail, CancellationToken cancellation)
    {
        var closer = new DialogCloser();
        using var close = cancellation.Register(() => Dispatcher.UIThread.Post(() => closer.Close(false)));
        await _dialogs.ShowCustomAsync(title, new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap },
            [new DialogButton(DialogContractsMsg.Ok, true, IsDefault: true, IsCancel: true)], closer: closer);
    }

    private sealed partial class IndexedComparisonView : IAnalysisSavedReferenceTarget
    {
        private AnalysisComparisonView? _savedComparisonView;
        private Guid? _savedComparisonId;
        private string? _savedComparisonName;
        internal void RememberSavedComparison(Guid id, string name, AnalysisComparisonView view)
        { _savedComparisonId = id; _savedComparisonName = name; _savedComparisonView = view; }
        void IAnalysisSavedReferenceTarget.ForgetSavedReference(Guid id, string name, bool comparison)
        {
            if (_disposed || !comparison || _savedComparisonId != id || !string.Equals(_savedComparisonName, name, StringComparison.OrdinalIgnoreCase)) return;
            _savedComparisonId = null; _savedComparisonName = null; _savedComparisonView = null;
            _status.Text = DiskUsageWindowMsg.TheseComparisonObservationsNoLongerHave;
        }
        private bool ComparisonDraftChanged() => (_queryText.Text ?? "") != _applied.Query || _querySide.SelectedIndex != (int)_applied.QuerySide ||
            _cohort.SelectedIndex != (int)_applied.Cohort || _order.SelectedIndex != (int)_applied.Order ||
            (_case.IsChecked == true) != _applied.CaseSensitive || (_uncertain.IsChecked == true) != _applied.ShowUnknown ||
            _chartChoice.SelectedIndex != _chartMode || _chartMode != 0 && _chartSide.SelectedIndex != (_chartOwner?.Previous == true ? 1 : 0);
        private Button _saveBundle = null!, _exportBundle = null!, _openBundle = null!;
        private void AddBundleControls()
        {
            _services?.AnalysisSavedReferences.Track(this);
            _saveBundle = Button(DiskUsageWindowMsg.SaveNamedComparisonButton, () => _ = SaveBundleAsync(), DiskUsageWindowMsg.SaveBothCompleteCapturedInventoriesTheir);
            _exportBundle = Button(DiskUsageWindowMsg.ExportComparisonBundle, () => _ = ExportBundleAsync(), DiskUsageWindowMsg.ExportBothInventoriesToNewFile);
            _openBundle = Button(DiskUsageWindow2Msg.OpenComparison, () => _ = RunAsync(DiskUsageWindowMsg.OpeningSavedComparison, async token =>
            { if (_services is { } services) await _window.OpenIndexedComparisonAsync(services, token, _work); }), DiskUsageWindowMsg.OpenManageSavedComparisonFromThis);
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _saveBundle, _exportBundle, _openBundle } });
        }
        private AnalysisComparisonView CaptureAppliedComparisonView()
        {
            return _applied with { Chart = (AnalysisComparisonChartMode)_chartMode, PreviousChart = _chartOwner?.Previous == true,
                ChartScope = _chartProjection?.Scope ?? AnalysisTree.RootKey, FocusNode = _focusedPath, PreviousFocus = _focusedPath != 0 && _previousFocus };
        }
        private Task SaveBundleAsync() => RunAsync(DiskUsageWindowMsg.SavingCapturedComparison, async token =>
        {
            if (_result is null || _services is not { } services) return;
            var savedView = CaptureAppliedComparisonView();
            await using var captured = await _result.CaptureBundleAsync(savedView, _previousLabel, _previousRootIds, _currentRootIds, token);
            var name = new TextBox { Text = DiskUsageWindowMsg.ProposedComparisonName(DiskSpaceViewModel.FileStamp(DateTime.Now), ".fcdsc"), MaxLength = 120 };
            AutomationProperties.SetName(name, DiskUsageWindowMsg.ComparisonFilename); var error = Text("");
            name.TextChanged += (_, _) => error.Text = IndexedComparisonNameError(name.Text) ?? "";
            var body = new StackPanel { Spacing = 8, Children =
            {
                Text(DiskUsageWindowMsg.SaveBothInventoriesExplanation),
                Text(DiskUsageWindowMsg.SavedComparisonsFolder(PathValue.Local(services.Paths.AnalysisSnapshotsDirectory))), name, error
            } };
            _reviewCloser = new DialogCloser();
            try
            {
                var accepted = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.SaveNamedComparison, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.SaveNewComparison, true)
                        { IsAvailable = () => IndexedComparisonNameError(name.Text) is null }], name, closer: _reviewCloser);
                token.ThrowIfCancellationRequested(); if (accepted is not true) return;
                var receipt = await _window.IndexedComparisonProgressAsync(DiskUsageWindowMsg.SavingComparison, async stop =>
                {
                    AnalysisComparisonReceipt? saved = null;
                    try
                    {
                        await using var prepared = await AnalysisIndexedAcquisition.PrepareAsync(services, stop, indexedStorage: false);
                        saved = await prepared.SaveComparisonAsync(captured, name.Text!, stop); return saved;
                    }
                    catch (Exception exception) when (saved is not null) { throw new AnalysisPublicationUncertainException(saved.Name, exception); }
                }, token);
                if (!_disposed)
                {
                    RememberSavedComparison(receipt.ComparisonId, receipt.Name, savedView);
                    _status.Text = DiskUsageWindowMsg.SavedComparisonReceipt(receipt.Name);
                }
            }
            catch (AnalysisExportTargetExistsException) { if (!_disposed) _status.Text = DiskUsageWindowMsg.ThatSavedComparisonAlreadyExistsKept; }
            catch (AnalysisPublicationUncertainException exception)
            { _work.RecordUnconfirmedClose(exception); if (!_disposed) _status.Text = DiskUsageWindowMsg.ComparisonNamePublishedKeepThatFile; }
            finally { _reviewCloser = null; }
        });
        private Task ExportBundleAsync() => RunAsync(DiskUsageWindowMsg.ExportingCapturedComparison, async token =>
        {
            if (_result is null || _services is not { } services) return;
            await using var captured = await _result.CaptureBundleAsync(CaptureAppliedComparisonView(), _previousLabel, _previousRootIds, _currentRootIds, token);
            var status = await _window.ExportExternalInventoryAsync(services,
                ObservationsOfBoth(_result), token,
                (prepared, folder, name, stop) => prepared.ExportComparisonAsync(captured, folder, name, stop), _work.RecordUnconfirmedClose,
                new ReportOptions(AnalysisReportFormat.Markdown, AnalysisReportScope.EntireResult, false) { ComparisonBundle = true });
            if (!_disposed && status is not null) _status.Text = status;
        });
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _openIndexedComparison = new() { Content = DiskUsageWindow2Msg.OpenComparison };
        private async Task OpenIndexedComparisonSavedAsync()
        {
            if (_disposed || _persistenceBusy || !HasInventoryStore) return;
            using var actual = _actualWork.Enter(); _persistenceBusy = true; RefreshIndexedPersistence();
            try { await _window.OpenIndexedComparisonAsync(_services!, _selectionLifetime.Token, _actualWork); }
            catch (OperationCanceledException) { }
            catch (Exception exception) when (Expected(exception))
            { RememberViewCloseFailure(exception); if (!_disposed) _status.Text = DiskUsageWindowMsg.ComparisonNotOpened(ErrorText.ForPeople(exception)); }
            finally { _persistenceBusy = false; if (!_disposed) RefreshIndexedPersistence(); }
        }
    }
}
