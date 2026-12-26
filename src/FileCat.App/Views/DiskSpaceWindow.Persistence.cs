using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.App.Services;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Button _save, _openSaved, _compare;
        private CommandFocus? _commandFocus;
        /// <summary>A save, open, compare or export of this tab is running; its command gets the keyboard back after it (M-22).</summary>
        private bool _persistenceBusy
        {
            get => field;
            set { if (field == value) return; field = value; (_commandFocus ??= new(this)).Busy(value); }
        }
        private sealed record SavedChoice(string Name, AnalysisSavedEntry? Entry, AnalysisPendingDeletion? Pending = null, AnalysisPendingReplacement? Replacement = null)
        {
            public override string ToString() => SavedChoiceText(Name, 240, Replacement is not null, Pending?.PayloadPresent, Entry is null ? null : Fmt.Parts(
                LocalizedText.Of(MessageArg.DateAndTime(Entry.SavedUtc.ToLocalTime().DateTime, DateStyle.RegionalMinutes)), DiskSpaceViewModel.Bytes((UInt128)Math.Max(0L, Entry.Bytes)),
                Entry.Coverage == NamespaceCoverage.CompleteUnderPolicy ? null : DiskUsageWindowMsg.PartialResultPartText));
        }

        private async Task SaveAsync()
        {
            if (_disposed || _persistenceBusy || !Model.CanSave) return;
            using var actualWork = _actualWork.Enter();
            _persistenceBusy = true; Model.Interaction(true); Refresh();
            try
            {
                using var revision = Model.CaptureDisplayedRevision();
                var name = new TextBox { Text = DiskUsageWindowMsg.ProposedAnalysisName(DiskSpaceViewModel.FileStamp(DateTime.Now), ".fcdsa"), PlaceholderText = DiskUsageWindowMsg.AnalysisNameExample(".fcdsa"), MaxLength = 120 };
                AutomationProperties.SetName(name, DiskUsageWindowMsg.InventoryFilename);
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = DiskUsageWindowMsg.SaveRevisionExplanation, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Fmt.Lines(DiskUsageWindowMsg.SavedAnalysesFolderText(PathValue.Local(Model.SavedDirectory ?? "")), Fmt.Sentences(
                        DiskUsageWindowMsg.ObservedIntervalText(DiskSpaceViewModel.LocalInterval(revision.Snapshot.Identity.StartedUtc, revision.Snapshot.Identity.ObservedUtc)),
                        revision.Snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.TraversalCompleteText : DiskUsageWindowMsg.PartialStayPartialText, DiskUsageWindowMsg.LiveScanCanContinueText)), TextWrapping = TextWrapping.Wrap },
                    name, error
                } };
                name.TextChanged += (_, _) => error.Text = string.IsNullOrEmpty(name.Text) ? "" : InventoryNameError(name.Text);
                AutomationProperties.SetLiveSetting(error, Avalonia.Automation.AutomationLiveSetting.Assertive);
                WatchEnter(name);
                var result = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.SaveNamedAnalysis, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.SaveNewInventory, true) { IsAvailable = () => InventoryNameError(name.Text) is null }], name);
                // M-21: Cancel stays the default, but a name ended with Enter is told that nothing was saved.
                if (result is not true && !_disposed && EnterPressed(name) && !string.IsNullOrWhiteSpace(name.Text)) Model.SetStatus(NotSavedByEnter);
                if (result is not true || _disposed) return;
                var existing = await WithInventoryProgress(DiskUsageWindowMsg.CheckingInventoryName, token => Model.FindSavedReplacementAsync(name.Text!, token));
                if (_disposed) return;
                if (existing is not null) { await ReplaceSavedAsync(existing.InventoryId, revision); return; }
                var receipt = await WithInventoryProgress(DiskUsageWindowMsg.SavingInventory, token => Model.SaveNewAsync(name.Text!, revision, token));
                if (!_disposed) Model.SetStatus(Fmt.Sentences(DiskUsageMsg.SavedAnalysisStatusText(receipt.Name), revision.Snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.CapturedTraversalCompleteText : DiskUsageWindowMsg.PartialStayPartialText));
            }
            catch (OperationCanceledException) { Model.SetStatus(DiskUsageMsg.InventorySaveCanceledNoSuccessfulSave); }
            catch (AnalysisPublicationUncertainException) { Model.SetStatus(DiskUsageWindowMsg.InventoryDurabilityUncertain); }
            catch (AnalysisCatalogUpdateException ex) { Model.SetStatus(DiskUsageWindowMsg.SavedCatalogIncomplete(ex.Receipt.Name)); }
            catch (Exception ex) when (InventoryError(ex)) { Model.SetStatus(DiskUsageWindowMsg.InventoryNotSaved(ErrorText.ForPeople(ex))); }
            finally { _persistenceBusy = false; Model.Interaction(false); Refresh(); }
        }

        private Task CompareAsync() => OpenSavedAsync(comparing: true);
        private async Task OpenSavedAsync(bool comparing = false)
        {
            if (_disposed || _persistenceBusy || !Model.HasPrivateStorage) return;
            if (comparing && !Model.CanCompare) return;
            using var actualWork = _actualWork.Enter();
            if (comparing && !_window.CanAddSession) { _window.ExplainSessionLimit(); return; }
            AnalysisSessionAdmission.Slot? destination = comparing ? _window._admissionPool.Acquire() : null;
            var openingWork = new AnalysisViewWork();
            _persistenceBusy = true; Refresh();
            AnalysisCatalogSnapshot? catalogLease = null; bool closed = false;
            AnalysisSnapshotLease? captured = null; bool interaction = false; var metric = Model.Metric;
            using var browseCancel = new CancellationTokenSource();
            SavedAnalysisInspectionPanel? inspection = null;
            try
            {
                if (comparing) { Model.Interaction(true); interaction = true; captured = Model.CaptureDisplayedRevision(); }
                var name = new TextBox { Text = Model.SavedInventoryName ?? "", PlaceholderText = DiskUsageWindowMsg.SavedAnalysisNameExample(".fcdsa"), MaxLength = 120 };
                var mapRoots = new CheckBox { Content = DiskUsageWindowMsg.MapRootsForComparison, IsVisible = comparing };
                AutomationProperties.SetName(mapRoots, DiskUsageWindowMsg.MapRecordedRoots);
                AutomationProperties.SetName(name, comparing ? DiskUsageWindowMsg.PreviousInventoryFilename : DiskUsageWindowMsg.SavedInventoryFilename);
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var catalogStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var choices = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 600 };
                AutomationProperties.SetName(choices, DiskUsageWindowMsg.SavedAnalyses); AutomationProperties.SetLiveSetting(catalogStatus, AutomationLiveSetting.Polite);
                var browse = new Button { Content = DiskUsageWindowMsg.BrowseSavedAnalyses };
                inspection = new(Model.SavedDirectory ?? "", () => choices.SelectedItem is SavedChoice selected && selected.Name == name.Text && selected.Replacement is null ? selected.Entry : null,
                    (id, token) => Model.InspectSavedAsync(id, token), browseCancel.Token, _actualWork.RecordUnconfirmedClose);
                bool browsing = false;
                choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is SavedChoice choice) name.Text = choice.Name; inspection.SelectionChanged(); };
                browse.Click += async (_, _) =>
                {
                    if (_disposed || browsing || closed) return;
                    using var actualBrowse = _actualWork.Enter();
                    using var actualOpening = openingWork.Enter();
                    browsing = true; browse.IsEnabled = false; catalogStatus.Text = DiskUsageWindowMsg.ReadingPrivateCatalog;
                    try
                    {
                        var catalog = await Model.ReadSavedCatalogAsync(browseCancel.Token);
                        if (closed || _disposed) { catalog.Dispose(); return; }
                        catalogLease?.Dispose(); catalogLease = catalog;
                        choices.ItemsSource = catalog.Entries.Where(e => !catalog.PendingReplacements.Any(p => p.IncomingId == e.InventoryId)).Select(e => new SavedChoice(e.Name, e))
                            .Concat(comparing ? Enumerable.Empty<SavedChoice>() : catalog.PendingDeletions.Select(p => new SavedChoice(p.Entry.Name, p.Entry, p)))
                            .Concat(comparing ? Enumerable.Empty<SavedChoice>() : catalog.PendingReplacements.Select(p => new SavedChoice(p.Previous.Name, null, Replacement: p)))
                            .Concat(catalog.UnindexedNames.Select(n => new SavedChoice(n, null))).ToArray();
                        choices.IsVisible = true;
                        catalogStatus.Text = Fmt.Lines(CatalogCounts(catalog), comparing ? DiskUsageWindowMsg.SelectPreviousInventoryText : DiskUsageWindowMsg.SelectAnalysisToRestoreText);
                    }
                    catch (OperationCanceledException) { if (!closed && !_disposed) catalogStatus.Text = DiskUsageWindowMsg.CatalogBrowsingCanceled; }
                    catch (Exception ex) when (InventoryError(ex)) { if (!closed && !_disposed) catalogStatus.Text = Fmt.Sentences(DiskUsageWindowMsg.CatalogUnavailableText(ErrorText.ForPeople(ex)), DiskUsageWindowMsg.CanOpenKnownFilenameText); }
                    finally { browsing = false; if (!closed && !_disposed) browse.IsEnabled = true; }
                };
                AutomationProperties.SetLiveSetting(error, Avalonia.Automation.AutomationLiveSetting.Assertive);
                name.TextChanged += (_, _) => { error.Text = string.IsNullOrEmpty(name.Text) ? "" : InventoryNameError(name.Text); inspection.SelectionChanged(); };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = comparing ? DiskUsageWindowMsg.CompareWithSavedExplanation : DiskUsageWindowMsg.BrowseSavedExplanation(".fcdsa"), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = DiskUsageWindowMsg.SavedAnalysesFolder(PathValue.Local(Model.SavedDirectory ?? "")), TextWrapping = TextWrapping.Wrap },
                    browse, catalogStatus, choices, name, inspection, error
                } };
                if (captured is not null)
                {
                    body.Children.Insert(1, new TextBlock { Text = Fmt.Sentences(DiskUsageWindowMsg.CurrentMetricObservedText(DiskSpaceViewModel.MetricTitle(metric),
                        DiskSpaceViewModel.LocalInterval(captured.Snapshot.Identity.StartedUtc, captured.Snapshot.Identity.ObservedUtc)),
                        captured.Snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.CapturedTraversalCompleteText : DiskUsageWindowMsg.CapturedObservationsPartialText), TextWrapping = TextWrapping.Wrap });
                    body.Children.Insert(2, mapRoots);
                }
                SavedChoice? SelectedChoice() => choices.SelectedItem is SavedChoice selected && selected.Name == name.Text ? selected : null;
                var actions = new List<DialogButton>
                {
                    new(DialogContractsMsg.Cancel, false, IsCancel: true), new(comparing ? DiskUsageWindowMsg.CompareObservations : DiskUsageWindowMsg.OpenObservations, true, IsDefault: true)
                    { IsAvailable = () => InventoryNameError(name.Text) is null && SelectedChoice()?.Replacement is null && (comparing ? destination is not null : _window.CanAddSession) }
                };
                if (!comparing)
                {
                    actions.Add(new(DiskUsageWindowMsg.DeleteSelectedAnalysis, SavedAnalysisMaintenanceAction.Delete) { IsAvailable = () => !browsing && SelectedChoice()?.Entry is not null });
                    actions.Add(new(DiskUsageWindowMsg.RestorePendingAnalysis, SavedAnalysisMaintenanceAction.Restore) { IsAvailable = () => !browsing && SelectedChoice()?.Pending?.PayloadPresent == true });
                    actions.Add(new(DiskUsageWindowMsg.ReviewPendingReplacement, SavedAnalysisMaintenanceAction.Replacement) { IsAvailable = () => !browsing && SelectedChoice()?.Replacement is not null });
                }
                var result = await _window._dialogs.ShowCustomAsync(comparing ? DiskUsageWindowMsg.CompareSavedAnalysis : DiskUsageWindowMsg.OpenSavedAnalysis, body, actions, name);
                closed = true;
                if (_disposed) return;
                if (result is SavedAnalysisMaintenanceAction.Replacement && SelectedChoice()?.Replacement is { } replacement)
                {
                    browseCancel.Cancel(); catalogLease?.Dispose(); catalogLease = null;
                    if (inspection is not null) { await inspection.CloseAsync(); inspection = null; }
                    await RecoverSavedAsync(replacement.OperationId); return;
                }
                if (result is SavedAnalysisMaintenanceAction maintenance && SelectedChoice()?.Entry is { } maintained)
                {
                    browseCancel.Cancel(); catalogLease?.Dispose(); catalogLease = null;
                    if (inspection is not null) { await inspection.CloseAsync(); inspection = null; }
                    await MaintainSavedAsync(maintained.InventoryId, maintenance == SavedAnalysisMaintenanceAction.Restore); return;
                }
                if (result is not true) return;
                if (!comparing)
                {
                    if (!_window.CanAddSession) { _window.ExplainSessionLimit(); return; }
                    destination = _window._admissionPool.Acquire();
                }
                var selected = choices.SelectedItem is SavedChoice choice && choice.Name == name.Text ? choice.Entry : null;
                DiskSpaceViewModel loaded;
                if (comparing)
                {
                    using var inputs = await WithInventoryProgress(DiskUsageWindowMsg.ReadingComparisonInputs, token => Model.PrepareComparisonAsync(name.Text!, selected, captured!, metric, token));
                    if (_disposed || !_window.IsVisible) return;
                    System.Collections.Immutable.ImmutableDictionary<string, string>? mapping = null;
                    if (mapRoots.IsChecked == true || !inputs.HasAutomaticRoots)
                    {
                        mapping = await ReviewRootMappingAsync(inputs);
                        if (mapping is null || _disposed) return;
                    }
                    loaded = await WithInventoryProgress(DiskUsageWindowMsg.ComparingObservations, token => inputs.BuildAsync(mapping, token));
                }
                else loaded = await WithInventoryProgress(DiskUsageWindowMsg.OpeningInventory, token => Model.OpenSavedAsync(name.Text!, selected, token));
                if (_disposed || !_window.IsVisible) { loaded.Dispose(); return; }
                var admission = destination!; destination = null;
                try { _window.AddReservedSession(loaded, [], admission); } catch { loaded.Dispose(); throw; }
            }
            catch (OperationCanceledException) { Model.SetStatus(comparing ? DiskUsageWindowMsg.ComparisonCanceledNoPartialComparisonPublished : DiskUsageWindowMsg.InventoryOpeningCanceled); }
            catch (Exception ex) when (InventoryError(ex)) { Model.SetStatus(comparing ? DiskUsageWindowMsg.ComparisonUnavailableReason(ErrorText.ForPeople(ex)) : DiskUsageWindowMsg.InventoryNotOpened(ErrorText.ForPeople(ex))); }
            finally
            {
                closed = true; browseCancel.Cancel(); catalogLease?.Dispose(); captured?.Dispose();
                if (inspection is not null) await inspection.CloseAsync();
                if (interaction) Model.Interaction(false); _persistenceBusy = false; Refresh();
                var actualOpening = openingWork.CloseAsync();
                if (destination is not null) await destination.CloseAfterAsync(actualOpening); else await actualOpening;
            }
        }

        private async Task<T> WithInventoryProgress<T>(string title, Func<CancellationToken, Task<T>> run)
        {
            using var cancel = new CancellationTokenSource(); var closer = new DialogCloser();
            var work = run(cancel.Token);
            if (work.IsCompleted) return await work;
            var dismissed = _window._dialogs.ShowCustomAsync(title,
                new TextBlock { Text = DiskUsageWindowMsg.WorkingInPrivateStore, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 },
                [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
            try
            {
                if (await Task.WhenAny(work, dismissed) == dismissed)
                { cancel.Cancel(); Model.SetStatus(DiskUsageWindowMsg.StoppingInventoryWork); }
                return await work;
            }
            finally { closer.Close(null); }
        }

        private static bool InventoryError(Exception ex) => ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException;
        private static string? InventoryNameError(string? text)
        {
            try { AnalysisPrivateInventoryStore.ValidateName(text ?? ""); return null; }
            catch (ArgumentException) { return DiskUsageWindowMsg.UsePortableFilename(".fcdsa"); }
        }
    }

    /// <summary>A row of the list of saved analyses: the name, then what is pending, or when it was saved and more.</summary>
    private static string SavedChoiceText(string name, int maximum, bool replacementPending, bool? removalPayloadPresent, LocalizedText? saved) => Fmt.Parts([
        LocalizedText.Of(MessageArg.Name(name, maximum)),
        .. replacementPending ? new[] { DiskUsageWindowMsg.ReplacementPendingText, DiskUsageWindowMsg.ReviewRemainingVersionsText }
            : removalPayloadPresent is { } present ? [DiskUsageServicesMsg.PendingRemovalText, present ? DiskUsageWindowMsg.SavedFilePresentText : DiskUsageWindowMsg.SavedFileAbsentText]
            : [saved ?? DiskUsageWindowMsg.UnindexedFileText]]).ToString();

    private static LocalizedText CatalogCounts(AnalysisCatalogSnapshot catalog) => Fmt.Parts(DiskUsageWindowMsg.NamedAnalysesCountText(catalog.Entries.Length),
        DiskUsageWindowMsg.PendingRemovalsCountText(catalog.PendingDeletions.Length), DiskUsageWindowMsg.PendingReplacementsCountText(catalog.PendingReplacements.Length),
        DiskUsageWindowMsg.UnindexedFilesCountText(catalog.UnindexedNames.Length));
}
