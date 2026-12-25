using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Button _openComparison;
        private Button? _comparisonSave;
        private Button? _comparisonExport;
        private Button? _comparisonReportExport;
        private TextBlock? _comparisonPersistenceStatus;
        private sealed record ComparisonChoice(string Name)
        { public override string ToString() => AnalysisNames.Display(Name, 240); }

        private void AddComparisonPersistence(StackPanel footer)
        {
            _comparisonSave = ActionButton(DiskUsageWindowMsg.SaveComparison, () => _ = SaveComparisonAsync(),
                DiskUsageWindowMsg.SaveBothCapturedInventoriesAppliedMetric);
            _comparisonPersistenceStatus = SessionText(Model.SavedComparisonName is { } name ? DiskUsageWindowMsg.OpenedSavedComparison(name) : Model.Status);
            AutomationProperties.SetAutomationId(_comparisonPersistenceStatus, "Comparison storage status");
            AutomationProperties.SetLiveSetting(_comparisonPersistenceStatus, AutomationLiveSetting.Polite);
            _comparisonExport = ActionButton(DiskUsageWindowMsg.ExportComparisonBundle, () => _ = ExportComparisonBundleAsync(),
                DiskUsageWindowMsg.ExportBothInventoriesToFolder);
            _comparisonExport.IsVisible = Model.HistoryServices is not null;
            _comparisonReportExport = ActionButton(DiskUsageWindowMsg.ExportComparisonReport, () => _ = ExportComparisonReportAsync(),
                DiskUsageWindowMsg.ExportCapturedComparisonAsMarkdownInert);
            _comparisonReportExport.IsVisible = Model.HistoryServices is not null;
            footer.Children.Add(_comparisonSave); footer.Children.Add(_comparisonExport); footer.Children.Add(_comparisonReportExport); footer.Children.Add(_comparisonPersistenceStatus); RefreshComparisonPersistence();
        }
        private void RefreshComparisonPersistence()
        {
            Offer(_openComparison, _persistenceBusy ? PersistenceBusy : Model.PrivateStorageRefusal);
            if (_comparisonExport is not null) _comparisonExport.IsEnabled = Model.CanExportComparison && !_persistenceBusy && !_comparisonChartBusy && !_comparisonChartUnapplied && !_actualWork.HasUnconfirmedClose;
            if (_comparisonReportExport is not null) _comparisonReportExport.IsEnabled = Model.CanExportComparison && !_persistenceBusy && !_comparisonChartBusy && !_comparisonChartUnapplied && !_actualWork.HasUnconfirmedClose;
            if (_comparisonSave is not null)
            {
                _comparisonSave.IsEnabled = Model.CanSaveComparison && !_persistenceBusy && !_comparisonChartBusy && !_comparisonChartUnapplied;
                ToolTip.SetTip(_comparisonSave, new RichTip(DiskUsageWindowMsg.SaveComparisonTooltip, detail: _comparisonChartUnapplied
                    ? DiskUsageWindowMsg.WaitSelectedChartToFinishChoose
                    : DiskUsageWindowMsg.SaveBothCapturedInventoriesAppliedComparison));
            }
            if (_comparisonPersistenceStatus is not null) _comparisonPersistenceStatus.Text = Model.Status;
        }
        private async Task SaveComparisonAsync()
        {
            if (_disposed || _persistenceBusy || _comparisonChartBusy || _comparisonChartUnapplied || !Model.CanSaveComparison) return;
            using var actualWork = _actualWork.Enter(); using var captured = Model.CaptureComparison();
            _persistenceBusy = true; RefreshComparisonPersistence();
            try
            {
                var name = new TextBox { Text = Model.SavedComparisonName ?? DiskUsageWindowMsg.ProposedPlainComparisonName(".fcdsc"), MaxLength = 120, MinWidth = 200 };
                AutomationProperties.SetName(name, DiskUsageWindowMsg.ComparisonFilename);
                var error = SessionText(""); AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
                name.TextChanged += (_, _) => error.Text = ComparisonNameError(name.Text) ?? "";
                var body = new StackPanel
                {
                    Spacing = 8,
                    Children =
                {
                    SessionText(DiskUsageWindowMsg.SaveComparisonExplanation),
                    SessionText(DiskUsageWindowMsg.PrivateComparisonFolder(PathValue.Local(Model.SavedDirectory ?? ""))),
                    SessionText(Fmt.Parts(DiskUsageWindowMsg.CapturedMetricText(DiskSpaceViewModel.MetricTitle(captured.View.Metric)),
                            captured.View.Chart == AnalysisComparisonChartMode.Table ? DiskUsageMsg.ChartNameText(AnalysisComparisonChartMode.Table)
                                : DiskUsageWindowMsg.ComparedChartText(captured.View.PreviousChart ? ComparedCapture.Previous : ComparedCapture.Current))),name,error
                }
                };
                if (captured.Taint.HasFlag(AnalysisTaint.PrivilegedDerived))
                    body.Children.Insert(1, SessionText(DiskUsageWindowMsg.ContainsPrivilegedDerivedObservationsThisPrivate));
                var result = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.SaveNamedComparison, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.SaveNewComparison, true) { IsAvailable = () => ComparisonNameError(name.Text) is null }], name);
                if (result is not true || _disposed) return;
                await WithInventoryProgress(DiskUsageWindowMsg.SavingComparison, token => Model.SaveComparisonNewAsync(name.Text!, captured, token));
            }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageMsg.ComparisonSaveCanceledNoSuccessfulSave); }
            catch (AnalysisPublicationUncertainException) { Model.SetStatus(DiskUsageWindowMsg.ComparisonNamePublishedButDurabilityUncertain); }
            catch (Exception error) when (InventoryError(error) || error is FormatException or OverflowException)
            { Model.SetStatus(DiskUsageWindowMsg.ComparisonNotSaved(ErrorText.ForPeople(error))); }
            finally { _persistenceBusy = false; if (!_disposed) RefreshComparisonPersistence(); }
        }
        private async Task OpenComparisonSavedAsync()
        {
            if (_disposed || _persistenceBusy || !Model.HasPrivateStorage) return;
            using var actualWork = _actualWork.Enter();
            AnalysisSessionAdmission.Slot? destination = null;
            var opening = new AnalysisViewWork(); using var cancel = new CancellationTokenSource(); bool closed = false, browsing = false;
            _persistenceBusy = true; RefreshComparisonPersistence();
            try
            {
                var name = new TextBox { Text = "", PlaceholderText = DiskUsageWindowMsg.ComparisonNameExample(".fcdsc"), MaxLength = 120, MinWidth = 200 };
                AutomationProperties.SetName(name, DiskUsageWindowMsg.SavedComparisonFilename);
                var error = SessionText(""); var status = SessionText("");
                AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
                var choices = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 600 };
                AutomationProperties.SetName(choices, DiskUsageWindowMsg.SavedComparisons);
                choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is ComparisonChoice choice) name.Text = choice.Name; };
                ComparisonChoice? SelectedChoice() => choices.SelectedItem is ComparisonChoice choice && choice.Name == name.Text ? choice : null;
                var browse = new Button { Content = DiskUsageWindowMsg.BrowseSavedComparisons };
                browse.Click += async (_, _) =>
                {
                    if (_disposed || closed || browsing) return;
                    using var actualBrowse = _actualWork.Enter(); using var actualOpening = opening.Enter(); browsing = true; browse.IsEnabled = false;
                    status.Text = DiskUsageWindowMsg.ReadingThisProfilesPrivateComparisonNames;
                    try
                    {
                        var names = await Model.ReadSavedComparisonNamesAsync(cancel.Token);
                        if (_disposed || closed) return;
                        choices.ItemsSource = names.Select(value => new ComparisonChoice(value)).ToArray(); choices.IsVisible = true;
                        status.Text = DiskUsageWindowMsg.SavedComparisonsRestoredOffline(names.Length);
                    }
                    catch (OperationCanceledException) { if (!_disposed && !closed) status.Text = DiskUsageWindowMsg.ComparisonBrowsingCanceled; }
                    catch (Exception exception) when (InventoryError(exception))
                    { if (!_disposed && !closed) status.Text = DiskUsageWindowMsg.ComparisonNamesUnavailable(ErrorText.ForPeople(exception)); }
                    finally { browsing = false; if (!_disposed && !closed) browse.IsEnabled = true; }
                };
                name.TextChanged += (_, _) => error.Text = string.IsNullOrEmpty(name.Text) ? "" : ComparisonNameError(name.Text) ?? "";
                var body = new StackPanel
                {
                    Spacing = 8,
                    Children =
                {
                    SessionText(DiskUsageWindowMsg.OpenComparisonExplanation),
                    SessionText(DiskUsageWindowMsg.PrivateComparisonFolder(PathValue.Local(Model.SavedDirectory ?? ""))),browse,status,choices,name,error
                }
                };
                var result = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.OpenSavedComparison, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsCancel: true), new DialogButton(DiskUsageWindowMsg.OpenComparisonObservations, true, IsDefault: true) { IsAvailable = () => ComparisonNameError(name.Text) is null && _window.CanAddSession },
                    new DialogButton(DiskUsageWindowMsg.DeleteSelectedComparison, SavedAnalysisMaintenanceAction.Delete) { IsAvailable = () => !browsing && SelectedChoice() is not null }], name);
                closed = true; if (_disposed) return;
                if (result is SavedAnalysisMaintenanceAction.Delete && SelectedChoice() is { } selected)
                {
                    cancel.Cancel(); await opening.CloseAsync(); await DeleteSavedComparisonAsync(selected.Name); return;
                }
                if (result is not true) return;
                if (!_window.CanAddSession) { _window.ExplainSessionLimit(); return; }
                destination = _window._admissionPool.Acquire();
                var loaded = await WithInventoryProgress(DiskUsageWindowMsg.OpeningComparison, token => Model.OpenSavedComparisonAsync(name.Text!, token));
                if (_disposed || !_window.IsVisible) { loaded.Dispose(); return; }
                var admission = destination!; destination = null;
                try { _window.AddReservedSession(loaded, [], admission); } catch { loaded.Dispose(); throw; }
            }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageWindowMsg.OpeningSavedComparisonCanceled); }
            catch (Exception error) when (InventoryError(error) || error is FormatException or OverflowException)
            { Model.SetStatus(DiskUsageWindowMsg.ComparisonNotOpened(ErrorText.ForPeople(error))); }
            finally
            {
                closed = true; cancel.Cancel(); _persistenceBusy = false; if (!_disposed) RefreshComparisonPersistence();
                var actualOpening = opening.CloseAsync(); if (destination is not null) await destination.CloseAfterAsync(actualOpening); else await actualOpening;
            }
        }
        private async Task DeleteSavedComparisonAsync(string name)
        {
            try
            {
                await using var captured = await WithInventoryProgress(DiskUsageWindowMsg.CheckingSavedComparison, token => Model.PrepareSavedComparisonMaintenanceAsync(name, token));
                if (_disposed || !await SavedComparisonMaintenanceDialog.ConfirmAsync(_window._dialogs, captured.Review, Model.SavedDirectory ?? "", Model.HistoryLifetime))
                { Model.SetStatus(DiskUsageWindowMsg.SavedComparisonKept); return; }
                if (_disposed || !_window.IsVisible) return;
                var outcome = await WithInventoryProgress(DiskUsageWindowMsg.DeletingSavedComparison, token => captured.DeleteAsync(token));
                Model.SetStatus(outcome.Detail);
            }
            catch (OwnedAnalysisComparisonDeletionException error) { _actualWork.RecordUnconfirmedClose(error); Model.SetStatus(error.Outcome.Detail); }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageWindowMsg.SavedComparisonMaintenanceCanceledNoSuccessful); }
            catch (Exception error) when (InventoryError(error) || error is FormatException or OverflowException)
            { _actualWork.RecordUnconfirmedClose(error); Model.SetStatus(DiskUsageWindowMsg.SavedComparisonNotChanged(ErrorText.ForPeople(error))); }
        }
        private static string? ComparisonNameError(string? value)
        {
            try { AnalysisPrivateInventoryStore.ValidateComparisonName(value ?? ""); return null; }
            catch (ArgumentException) { return DiskUsageWindowMsg.UsePortableFilename(".fcdsc"); }
        }
    }
}
