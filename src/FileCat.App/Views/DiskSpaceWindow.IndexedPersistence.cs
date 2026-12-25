using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
    private sealed partial class IndexedSessionView : IAnalysisSavedReferenceTarget
    {
        private readonly AppServices? _services;
        // L-07: the same names as the memory view's commands; the dialogs keep their titles.
        private readonly Button _saveInventory = new() { Content = DiskUsageWindow2Msg.Save }, _openInventory = new() { Content = DiskUsageWindow2Msg.OpenSaved };
        private readonly Button _compareInventory = new() { Content = DiskUsageWindow2Msg.Compare };
        private bool _revisionSaved;
        private CommandFocus? _commandFocus;
        /// <summary>A save, open, compare or export of this tab is running; its command gets the keyboard back after it (M-22).</summary>
        private bool _persistenceBusy
        {
            get => field;
            set { if (field == value) return; field = value; (_commandFocus ??= new(this)).Busy(value); }
        }
        private string? _savedInventoryName;
        private Guid? _savedInventoryId;
        private string? _persistenceNotice;
        private string? PersistenceStatus { set { _persistenceNotice = value; _status.Text = value; } }
        // M-25: the notice stays in the status line once, however often the view is published.
        private void AppendPersistenceNotice()
        {
            if (_persistenceNotice is not { } notice || (_status.Text ?? "").Contains(notice, StringComparison.Ordinal)) return;
            _status.Text = string.IsNullOrEmpty(_status.Text) ? notice : _status.Text + "\n" + notice;
        }
        internal void RememberOpenedInventory(AnalysisInventoryReceipt receipt)
        { _savedInventoryName = receipt.Name; _savedInventoryId = receipt.InventoryId; _revisionSaved = true; }
        private CancellationTokenSource? _inventoryCancel;
        private DialogCloser? _inventoryCloser;
        private bool HasInventoryStore => _services is not null && !_services.Io.IsStopped && !_actualWork.HasUnconfirmedClose;
        private void AddIndexedPersistenceControls(WrapPanel bar, WrapPanel actions)
        {
            _services?.AnalysisSavedReferences.Track(this);
            bar.Children.Add(_saveInventory); bar.Children.Add(_compareInventory);
            actions.Children.Add(_openInventory); actions.Children.Add(_openIndexedComparison);
            _openIndexedComparison.Click += async (_, _) => await OpenIndexedComparisonSavedAsync();
            ToolTip.SetTip(_openIndexedComparison, new RichTip(DiskUsageWindowMsg.OpenCapturedComparison, detail: DiskUsageWindowMsg.OpenBothCompleteCapturedInputsApplied));
            _compareInventory.Click += async (_, _) => await OpenInventoryAsync(comparing: true);
            ToolTip.SetTip(_compareInventory, new RichTip(DiskUsageWindowMsg.CompareCapturedObservations, detail: DiskUsageWindowMsg.ChooseSavedAnalysisAsPreviousEntire));
            _importExternal.IsVisible = _services is not null; actions.Children.Add(_importExternal);
            _importExternal.Click += async (_, _) => await ImportExternalAsync();
            ToolTip.SetTip(_importExternal, new RichTip(DiskUsageWindow2Msg.ImportOfflineObservations, detail: DiskUsageWindowMsg.ChooseLocalFcdsaInventoryFcdscComparison));
            _exportExternal.IsVisible = _services is not null; actions.Children.Add(_exportExternal); _exportExternal.Click += async (_, _) => await ExportExternalAsync();
            ToolTip.SetTip(_exportExternal, new RichTip(DiskUsageWindow2Msg.ExportEntireCapturedInventory, detail: DiskUsageWindowMsg.ChooseFolderUnusedFilenameSensitivityReview));
            _exportReport.IsVisible = _services is not null; actions.Children.Add(_exportReport); _exportReport.Click += async (_, _) => await ExportReportAsync();
            ToolTip.SetTip(_exportReport, new RichTip(DiskUsageWindowMsg.ExportCapturedReportTooltip, detail: DiskUsageWindowMsg.ChooseMarkdownHtmlSpreadsheetSafeCsv));
            // M-16: without a FileCat profile there is no history to browse, so the command is not offered.
            var history = new Button { Content = DiskUsageWindow2Msg.History, IsVisible = _services is not null };
            history.Click += async (_, _) => await ShowHistoryAsync(); actions.Children.Add(history);
            _saveInventory.Click += async (_, _) => await SaveInventoryAsync(); _openInventory.Click += async (_, _) => await OpenInventoryAsync();
            ToolTip.SetTip(_saveInventory, new RichTip(DiskUsageWindowMsg.SaveWholeCapturedInventory, detail: DiskUsageWindowMsg.SaveAllRecordedPathsMetadataWithout));
            ToolTip.SetTip(_openInventory, new RichTip(DiskUsageWindowMsg.OpenCapturedObservations, detail: DiskUsageWindowMsg.OpenNamedInventoryFromThisFileCat));
            RefreshIndexedPersistence();
        }
        private void RefreshIndexedPersistence()
        {
            if (_disposed) return;
            // M-16: each disabled command says why.
            var store = _services is null ? DiskUsageMsg.ThisWindowHasNoFileCatProfileText :
                _services.Io.IsStopped ? DiskUsageMsg.FileCatStoppingItsStorageWorkText :
                _actualWork.HasUnconfirmedClose ? DiskUsageMsg.ClosingSourceCouldNotConfirmedKeepText :
                _persistenceBusy ? PersistenceBusy : null;
            Offer(_saveInventory, store); Offer(_openInventory, store);
            Offer(_compareInventory, store ?? (_window.CanAddSession ? null : DiskUsageWindowMsg.EightAnalysesOpenCloseOneToText));
            Offer(_openIndexedComparison, store); Offer(_importExternal, store); Offer(_exportExternal, store); Offer(_exportReport, store);
        }
        void IAnalysisSavedReferenceTarget.ForgetSavedReference(Guid id, string name, bool comparison)
        {
            if (_disposed || comparison || _savedInventoryId != id || !string.Equals(_savedInventoryName, name, StringComparison.OrdinalIgnoreCase)) return;
            _savedInventoryId = null; _savedInventoryName = null; _revisionSaved = false;
            _status.Text = DiskUsageMsg.TheseObservationsNoLongerHaveConfirmed;
            RefreshIndexedPersistence();
        }
        private AnalysisSavedView CapturePublishedView()
        {
            var filter = _grouping?.Filter?.Request ?? _explorer.Filter?.Request ?? new("");
            var metric = _grouping?.Metric ?? _explorer.Metric;
            var dimension = _grouping?.Dimension ?? AnalysisGroupingDimension.FolderHierarchy;
            var sort = _groupPage?.Sort ?? IndexedSavedSort(_shownPage?.Sort ?? AnalysisHierarchySort.Metric);
            bool descending = _groupPage?.Descending ?? _shownPage?.Descending ?? true;
            string scope = _grouping is null ? _explorer.OtherScopeKey ?? (_scope == 0 ? AnalysisTree.RootKey : AnalysisTree.Key(_scope)) : _grouping.OtherScopeKey ?? _groupKey ?? AnalysisTree.RootKey;
            return new(metric, AnalysisChartToken.At(_chartMode.SelectedIndex), filter.Text, filter.RootId,
                scope, filter.CaseSensitive, filter.UnknownOnly, sort, descending)
            { Grouping = dimension, ColorDimension = (AnalysisColorDimension)_color.SelectedIndex, RootDisplayIds = filter.RootDisplayIds, PanelFilter = filter.PanelFilter };
        }
        private static AnalysisTableSort IndexedSavedSort(AnalysisHierarchySort sort) => sort switch
        {
            AnalysisHierarchySort.Metric => AnalysisTableSort.ActiveMetric, AnalysisHierarchySort.Files => AnalysisTableSort.FilePaths,
            AnalysisHierarchySort.FileSize => AnalysisTableSort.FileSize, AnalysisHierarchySort.Name => AnalysisTableSort.Name,
            AnalysisHierarchySort.MetadataState => AnalysisTableSort.MeasurementState, _ => throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.UnsupportedDisplayedTableOrderText)
        };
        private static string? InventoryFilenameError(string? name)
        {
            try { AnalysisPrivateInventoryStore.ValidateName(name ?? ""); return null; }
            catch (ArgumentException) { return DiskUsageWindowMsg.UsePortableFilename(".fcdsa"); }
        }
        private async Task SaveInventoryAsync()
        {
            if (_disposed || _persistenceBusy || !HasInventoryStore) return;
            _persistenceNotice = null;
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _inventoryCancel = cancel; _persistenceBusy = true; Interaction(true); RefreshIndexedPersistence();
            try
            {
                var view = CapturePublishedView(); await using var captured = await _source.RetainAsync(cancel.Token);
                var name = new TextBox { Text = DiskUsageWindowMsg.ProposedAnalysisName(DiskSpaceViewModel.FileStamp(DateTime.Now), ".fcdsa"), MaxLength = 120 };
                AutomationProperties.SetName(name, DiskUsageWindowMsg.InventoryFilename); var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = DiskUsageWindowMsg.SaveInventoryExplanation, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Fmt.Lines(DiskUsageWindowMsg.SavedAnalysesFolderText(PathValue.Local(_services!.Paths.AnalysisSnapshotsDirectory)), Fmt.Sentences(
                        DiskUsageWindowMsg.ObservedIntervalText(DiskSpaceViewModel.LocalInterval(captured.Descriptor.Identity.StartedUtc, captured.Descriptor.Identity.ObservedUtc)),
                        captured.Descriptor.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.CompleteUnderRecordedPolicyText : DiskUsageWindowMsg.PartialStayPartialText)), TextWrapping = TextWrapping.Wrap }, name, error
                } };
                name.TextChanged += (_, _) => error.Text = string.IsNullOrEmpty(name.Text) ? "" : InventoryFilenameError(name.Text);
                var closer = new DialogCloser(); _inventoryCloser = closer;
                WatchEnter(name);
                var result = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.SaveNamedAnalysis, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.SaveNewInventory, true) { IsAvailable = () => InventoryFilenameError(name.Text) is null }], name, closer: closer);
                // M-21: Cancel stays the default, but a name ended with Enter is told that nothing was saved.
                if (result is not true && !_disposed && EnterPressed(name) && !string.IsNullOrWhiteSpace(name.Text)) _status.Text = NotSavedByEnter;
                if (result is not true || _disposed) return;
                var existing = await InventoryProgressAsync(DiskUsageWindowMsg.CheckingInventoryName, token => AnalysisOwnedStoreAccess.FindReplacementTargetAsync(_services!, name.Text!, token), cancel);
                if (_disposed) return;
                if (existing is not null) { await ReplaceInventoryAsync(existing.InventoryId, captured, view, cancel); return; }
                var receipt = await InventoryProgressAsync(DiskUsageWindowMsg.SavingInventory, async token =>
                {
                    AnalysisInventoryReceipt? saved = null;
                    try
                    {
                        await using var prepared = await AnalysisIndexedAcquisition.PrepareAsync(_services!, token, indexedStorage: false);
                        saved = await prepared.SaveInventoryAsync(captured, name.Text!, view, token); return saved;
                    }
                    catch (Exception error) when (saved is not null)
                    { throw new AnalysisPublicationUncertainException(saved.Name, error); }
                }, cancel);
                _revisionSaved = true; _savedInventoryName = receipt.Name; _savedInventoryId = receipt.InventoryId;
                if (!_disposed) _status.Text = DiskUsageWindowMsg.SavedInventoryReceipt(receipt.Name);
            }
            catch (AnalysisCatalogUpdateException error)
            {
                RememberViewCloseFailure(error); _revisionSaved = true; _savedInventoryName = error.Receipt.Name; _savedInventoryId = error.Receipt.InventoryId;
                if (!_disposed) _status.Text = DiskUsageWindowMsg.SavedCatalogIncomplete(error.Receipt.Name);
            }
            catch (AnalysisPublicationUncertainException error)
            { RememberViewCloseFailure(error); if (!_disposed) _status.Text = DiskUsageWindowMsg.InventoryNamePublishedButDurabilityUncertain; }
            catch (OperationCanceledException) { if (!_disposed) _status.Text = DiskUsageMsg.InventorySaveCanceledNoSuccessfulSave; }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed) _status.Text = DiskUsageWindowMsg.InventoryNotSaved(ErrorText.ForPeople(error)); }
            finally
            {
                if (ReferenceEquals(_inventoryCancel, cancel)) _inventoryCancel = null;
                _inventoryCloser = null; _persistenceBusy = false; Interaction(false); RefreshIndexedPersistence();
            }
        }
        private sealed record InventoryChoice(string Name, AnalysisSavedEntry? Entry, AnalysisPendingDeletion? Pending = null, AnalysisPendingReplacement? Replacement = null)
        { public override string ToString() => SavedChoiceText(Name, 200, Replacement is not null, Pending?.PayloadPresent, Entry is null ? null : LocalizedText.Of(MessageArg.DateAndTime(Entry.SavedUtc.ToLocalTime().DateTime, DateStyle.RegionalMinutes))); }
        private async Task<AnalysisCatalogSnapshot> ReadInventoryCatalogAsync(CancellationToken cancellation)
        {
            AnalysisCatalogSnapshot? result = null;
            try
            {
                await using var prepared = await AnalysisIndexedAcquisition.PrepareAsync(_services!, cancellation, indexedStorage: false);
                result = await prepared.ReadCatalogAsync(cancellation); return result;
            }
            catch { result?.Dispose(); throw; }
        }
        private async Task OpenInventoryAsync(bool comparing = false)
        {
            if (_disposed || _persistenceBusy || !HasInventoryStore) return;
            _persistenceNotice = null;
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _persistenceBusy = true; _inventoryCancel = cancel; RefreshIndexedPersistence();
            AnalysisCatalogSnapshot? catalog = null; bool closed = false, loading = false;
            SavedAnalysisInspectionPanel? inspection = null;
            try
            {
                var name = new TextBox { Text = _savedInventoryName ?? "", MaxLength = 120, PlaceholderText = DiskUsageWindowMsg.SavedAnalysisNameExample(".fcdsa") };
                AutomationProperties.SetName(name, DiskUsageWindowMsg.SavedInventoryFilename);
                var choices = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 600 };
                AutomationProperties.SetName(choices, DiskUsageWindowMsg.SavedAnalyses); var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var browse = new Button { Content = DiskUsageWindowMsg.BrowseSavedAnalyses }; var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var mapRoots = new CheckBox { Content = DiskUsageWindowMsg.ReviewStructuralRootMapping, IsVisible = comparing };
                AnalysisMetric comparisonMetric = _grouping?.Metric ?? _explorer.Metric;
                inspection = new(_services!.Paths.AnalysisSnapshotsDirectory, () => choices.SelectedItem is InventoryChoice selected && selected.Name == name.Text && selected.Replacement is null ? selected.Entry : null,
                    (id, token) => AnalysisOwnedStoreAccess.InspectAsync(_services!, id, token), cancel.Token, RememberViewCloseFailure);
                choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is InventoryChoice choice) name.Text = choice.Name; inspection.SelectionChanged(); };
                browse.Click += async (_, _) =>
                {
                    if (loading || closed || _disposed) return; using var page = _actualWork.Enter(); loading = true; browse.IsEnabled = false;
                    try
                    {
                        var data = await ReadInventoryCatalogAsync(cancel.Token);
                        if (closed || _disposed) { data.Dispose(); return; }
                        catalog?.Dispose(); catalog = data;
                        choices.ItemsSource = data.Entries.Where(entry => !data.PendingReplacements.Any(p => p.IncomingId == entry.InventoryId)).Select(entry => new InventoryChoice(entry.Name, entry))
                            .Concat(data.PendingDeletions.Select(p => new InventoryChoice(p.Entry.Name, p.Entry, p)))
                            .Concat(data.PendingReplacements.Select(p => new InventoryChoice(p.Previous.Name, null, Replacement: p)))
                            .Concat(data.UnindexedNames.Select(text => new InventoryChoice(text, null))).ToArray();
                        choices.IsVisible = true; message.Text = CatalogCounts(data);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception exception) when (Expected(exception)) { RememberViewCloseFailure(exception); if (!closed && !_disposed) message.Text = DiskUsageWindowMsg.CatalogUnavailable(ErrorText.ForPeople(exception)); }
                    finally { loading = false; if (!closed && !_disposed) browse.IsEnabled = true; }
                };
                name.TextChanged += (_, _) => { error.Text = string.IsNullOrEmpty(name.Text) ? "" : InventoryFilenameError(name.Text); inspection.SelectionChanged(); };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = comparing
                        ? DiskUsageWindowMsg.ChoosePreviousFromPrivateSavedAnalyses
                        : DiskUsageWindowMsg.SelectAnalysisFromPrivateCatalogTo, TextWrapping = TextWrapping.Wrap },
                    browse, message, choices, name, inspection, mapRoots, error
                } };
                var closer = new DialogCloser(); _inventoryCloser = closer;
                InventoryChoice? SelectedChoice() => choices.SelectedItem is InventoryChoice selected && selected.Name == name.Text ? selected : null;
                var result = await _window._dialogs.ShowCustomAsync(comparing ? DiskUsageWindowMsg.ChoosePreviousAnalysis : DiskUsageWindowMsg.OpenSavedAnalysis, body,
                    [new DialogButton(DialogContractsMsg.Cancel, false, IsCancel: true), new DialogButton(comparing ? DiskUsageWindowMsg.CompareCapturedInventories : DiskUsageWindowMsg.OpenInventory, true, IsDefault: true) { IsAvailable = () => InventoryFilenameError(name.Text) is null && !loading && SelectedChoice()?.Replacement is null && _window.CanAddSession && (!comparing || AnalysisIndexedComparison.IndexCapacityRefusal is null) },
                    new DialogButton(DiskUsageWindowMsg.DeleteSelectedAnalysis, SavedAnalysisMaintenanceAction.Delete) { IsAvailable = () => !loading && SelectedChoice()?.Entry is not null },
                    new DialogButton(DiskUsageWindowMsg.RestorePendingAnalysis, SavedAnalysisMaintenanceAction.Restore) { IsAvailable = () => !loading && SelectedChoice()?.Pending?.PayloadPresent == true },
                    new DialogButton(DiskUsageWindowMsg.ReviewPendingReplacement, SavedAnalysisMaintenanceAction.Replacement) { IsAvailable = () => !loading && SelectedChoice()?.Replacement is not null }], name, closer: closer);
                closed = true; if (_disposed) return;
                if (result is SavedAnalysisMaintenanceAction.Replacement && SelectedChoice()?.Replacement is { } replacement)
                {
                    catalog?.Dispose(); catalog = null;
                    if (inspection is not null) { await inspection.CloseAsync(); inspection = null; }
                    await RecoverSavedAsync(replacement.OperationId, cancel); return;
                }
                if (result is SavedAnalysisMaintenanceAction maintenance && SelectedChoice()?.Entry is { } maintained)
                {
                    catalog?.Dispose(); catalog = null;
                    if (inspection is not null) { await inspection.CloseAsync(); inspection = null; }
                    await MaintainSavedAsync(maintained.InventoryId, maintenance == SavedAnalysisMaintenanceAction.Restore, cancel); return;
                }
                if (result is not true) return;
                string filename = name.Text!; var entry = choices.SelectedItem is InventoryChoice selected && selected.Name == filename ? selected.Entry : null;
                if (!comparing) await InventoryProgressAsync(DiskUsageWindowMsg.OpeningInventory, token => _window.AddSavedIndexedSessionAsync(_services!, filename, entry, token), cancel);
                else
                {
                    await using var previous = await InventoryProgressAsync(DiskUsageWindowMsg.ReadingPreviousInventory, token => LoadIndexedComparisonInputAsync(_services!, filename, entry, token), cancel);
                    if (_disposed) return;
                    System.Collections.Immutable.ImmutableDictionary<string, string>? mapping = null;
                    bool automatic;
                    try { automatic = AnalysisComparison.MapRoots(previous.Descriptor.Roots, previous.Descriptor.Identity, _source.Descriptor.Roots, _source.Descriptor.Identity, null).Count != 0; }
                    catch (InvalidOperationException) { automatic = false; }
                    if (mapRoots.IsChecked == true || !automatic)
                    {
                        var mappingCloser = new DialogCloser(); _inventoryCloser = mappingCloser;
                        mapping = await _window.ReviewRootMappingAsync(previous.Descriptor.Roots, _source.Descriptor.Roots, mappingCloser);
                        if (mapping is null || _disposed) return;
                    }
                    bool added = await InventoryProgressAsync(DiskUsageWindowMsg.ComparingCapturedInventories, token => _window.AddIndexedComparisonSessionAsync(previous, _source, comparisonMetric, mapping, filename, token, ReviewLimitedAsync, services: _services), cancel);
                    if (!added && !_disposed) _status.Text = DiskUsageWindowMsg.ComparisonCanceledOriginalAnalysisRetained;
                    async Task<bool> ReviewLimitedAsync(AnalysisComparisonCompatibility compatibility)
                    {
                        // Dismiss only our progress overlay, without requesting cancellation of its actual work.
                        _inventoryCloser?.Close(null);
                        var reviewCloser = new DialogCloser(); _inventoryCloser = reviewCloser;
                        var accepted = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewLimitedComparison, new TextBlock
                        {
                            Text = DialogText.Paragraphs(DiskUsageWindowMsg.LimitedInputsExplanationText, Fmt.Lines([.. compatibility.Explanations])),
                            TextWrapping = TextWrapping.Wrap
                        }, [new DialogButton(DiskUsageWindowMsg.CancelComparison, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.OpenLimitedComparison, true)], closer: reviewCloser);
                        cancel.Token.ThrowIfCancellationRequested(); return accepted is true && !_disposed;
                    }
                }
            }
            catch (OperationCanceledException) { if (!_disposed) _status.Text = comparing ? DiskUsageWindowMsg.ComparisonCanceledNoPartialComparisonPublished : DiskUsageWindowMsg.InventoryOpenCanceled; }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed) _status.Text = comparing ? DiskUsageWindowMsg.ComparisonUnavailableReason(ErrorText.ForPeople(error)) : DiskUsageWindowMsg.InventoryNotOpened(ErrorText.ForPeople(error)); }
            finally
            {
                closed = true; cancel.Cancel(); catalog?.Dispose(); _persistenceBusy = false; _inventoryCloser = null;
                if (inspection is not null) await inspection.CloseAsync();
                if (ReferenceEquals(_inventoryCancel, cancel)) _inventoryCancel = null; RefreshIndexedPersistence();
            }
        }
        private async Task<T> InventoryProgressAsync<T>(string title, Func<CancellationToken, Task<T>> run, CancellationTokenSource cancel)
        {
            var work = run(cancel.Token); if (work.IsCompleted) return await work;
            var closer = new DialogCloser(); _inventoryCloser = closer;
            var dismissed = _window._dialogs.ShowCustomAsync(title, new TextBlock
                { Text = DiskUsageWindowMsg.WorkingPrivateInventoryStoreCancelRequests, TextWrapping = TextWrapping.Wrap },
                [new DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
            try { if (await Task.WhenAny(work, dismissed) == dismissed && await dismissed is false) cancel.Cancel(); return await work; }
            finally { closer.Close(null); }
        }
    }
}
