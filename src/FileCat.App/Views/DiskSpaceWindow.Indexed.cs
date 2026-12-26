using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    /// <summary>The shown indexed tab's count of started entry inspections, for tests (H-04).</summary>
    internal int? SelectedIndexedInspections => _tabs.SelectedIndex is int index && index >= 0 && index < _sessions.Count &&
        _sessions[index] is IndexedSessionView view ? view.InspectionsStarted : null;

    // Internal until the indexed acquisition/profile-quota and complete product gates are qualified.
    internal Task<AnalysisDatasetExplorer> AddIndexedSessionAsync(AnalysisDatasetLease source, AnalysisMetric metric = AnalysisMetric.OnDisk,
        AnalysisFilterRequest? filter = null, CancellationToken cancellation = default, AppServices? services = null, string? historyNotice = null) =>
        AddPreparedIndexedSessionAsync(token => source.RetainAsync(token), metric, filter, null, cancellation, services, historyNotice: historyNotice);

    internal async Task<AnalysisDatasetExplorer> AddPreparedIndexedSessionAsync(Func<CancellationToken, Task<AnalysisDatasetLease>> prepareSource,
        AnalysisMetric metric, AnalysisFilterRequest? filter, AnalysisSavedView? saved, CancellationToken cancellation, AppServices? services = null,
        Func<AnalysisInventoryReceipt?>? openedInventory = null, string? historyNotice = null, IAsyncDisposable? additionalOwner = null,
        AnalysisSessionAdmission.Slot? reservedAdmission = null, AnalysisIndexedAcquisition? runtimeAcquisition = null,
        Func<AnalysisDatasetLease, CancellationToken, Task<AnalysisSavedView?>>? prepareView = null, Func<ulong?>? restoredFocus = null,
        Func<DiskSpaceViewModel.RecordedResultHandoff>? runtimeHandoff = null, Func<LocalizedText?>? preparedViewNotice = null,
        AnalysisSelection? reviewedMarks = null, AnalysisTabRole? tabRole = null)
    {
        AnalysisSessionAdmission.Slot? admission = reservedAdmission;
        try
        {
            Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(_closed, this);
            if (runtimeHandoff is not null && (additionalOwner is not null || runtimeAcquisition is not null))
                throw Fault.New<ArgumentException>(DiskUsageWindowMsg.ChooseEitherImmediateTransactionalRuntimeText);
            admission ??= _admissionPool.Acquire();
        }
        catch
        {
            var close = additionalOwner?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            if (admission is not null) await admission.CloseAfterAsync(close); else await close;
            throw;
        }
        if (_pendingIndexed++ == 0) _indexedIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AnalysisDatasetLease? retained = null; AnalysisDatasetExplorer? explorer = null;
        Exception? unconfirmed = null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _indexedLifetime.Token);
        try
        {
            retained = await prepareSource(linked.Token);
            if (prepareView is not null) saved = await prepareView(retained, linked.Token);
            var restoreNotice = preparedViewNotice?.Invoke(); ulong scope = 0, offset = 0; int skipped = 0;
            if (saved is not null)
            {
                AnalysisSavedCatalog.ValidateView(saved); metric = saved.Metric;
                string? root = saved.Root;
                if (root is not null && !retained.Descriptor.Roots.Any(r => r.Id == root))
                { root = null; restoreNotice = DiskUsageMsg.SavedLocationAbsentShowingAllCapturedText; }
                filter = new(saved.Query, saved.CaseSensitive, saved.ShowUnknown, root) { RootDisplayIds = saved.RootDisplayIds, PanelFilter = saved.PanelFilter };
                if (saved.Grouping == AnalysisGroupingDimension.FolderHierarchy)
                {
                    var restored = await RestoreIndexedScopeAsync(retained, saved.Scope, linked.Token);
                    scope = restored.Scope; skipped = restored.Skipped;
                    if (restored.Notice is not null) restoreNotice = Fmt.Sentences(restoreNotice, restored.Notice);
                }
            }
            explorer = await AnalysisDatasetExplorer.CreateAsync(retained, metric, filter, linked.Token);
            if (saved is not null && scope != 0)
            {
                await explorer.InspectAsync(scope, maximum: 1, cancellation: linked.Token);
                if (explorer.Inspection?.Row.IsVisible != true)
                { scope = offset = 0; skipped = 0; restoreNotice = Fmt.Sentences(restoreNotice, DiskUsageWindowMsg.SavedFolderAbsentShowingTopLevelText); }
            }
            if (skipped != 0)
            {
                AnalysisDatasetExplorer? other = null;
                try { other = await explorer.CreateScopeAsync(scope, skipped, linked.Token); }
                catch (ArgumentOutOfRangeException)
                { restoreNotice = Fmt.Sentences(restoreNotice, DiskUsageWindowMsg.SavedOtherSubsetAbsentShowingItsText); }
                if (other is not null) { var previous = explorer; explorer = other; await previous.DisposeAsync(); }
            }
            ulong? focus = restoredFocus?.Invoke();
            if (focus is { } focused && (saved is null || saved.Grouping == AnalysisGroupingDimension.FolderHierarchy))
            {
                if (await explorer.InspectAsync(focused, maximum: 1, cancellation: linked.Token) && explorer.Inspection?.Row.IsVisible == true)
                {
                    var position = await explorer.LocateChildAsync(focused, saved is null ? AnalysisHierarchySort.Metric : SavedIndexedSort(saved.Sort), saved?.SortDescending ?? true, linked.Token);
                    if (position.ParentId == scope) offset = position.Offset / 128 * 128;
                    else focus = null;
                }
                else focus = null;
            }
            await Task.WhenAll(explorer.LoadPageAsync(scope, saved is null ? AnalysisHierarchySort.Metric : SavedIndexedSort(saved.Sort), offset,
                cancellation: linked.Token, descending: saved?.SortDescending ?? true), explorer.LoadChartAsync(scope, linked.Token));
            linked.Token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_closed, this);
            var view = await IndexedSessionView.CreateAsync(this, retained, explorer, filter ?? new(""), admission, saved, restoreNotice, linked.Token, services);
            DiskSpaceViewModel.RecordedResultHandoff? transfer = null;
            try
            {
                view._historyOwner = additionalOwner; additionalOwner = null;
                view._runtimeAcquisition = runtimeAcquisition;
                if (reviewedMarks is not null)
                {
                    var identity = retained.Descriptor.Identity;
                    if (reviewedMarks.SessionId != identity.SessionId || reviewedMarks.Epoch != identity.Epoch || reviewedMarks.Revision != identity.Revision ||
                        reviewedMarks.Kind != AnalysisSelectionKind.VisibleMatches || reviewedMarks.NodeIds.Length > AnalysisLimits.ReviewPaths)
                        throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.ReviewedMarksBelongToAnotherCapturedText);
                    view.SetReviewedMarks(reviewedMarks);
                }
                view.SetHistoryNotice(historyNotice);
                if (openedInventory?.Invoke() is { } receipt) view.RememberOpenedInventory(receipt);
                view.RefreshRuntimeRescanControls();
                if (focus is { } restored) await view.RestoreRuntimeFocusAsync(restored);
                linked.Token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_closed, this);
                if (runtimeHandoff is not null)
                {
                    transfer = runtimeHandoff();
                    view._historyOwner = transfer.Acquisition; view._runtimeAcquisition = transfer.Acquisition;
                    view.RefreshRuntimeRescanControls();
                }
                linked.Token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_closed, this);
                AddView(view, tabRole);
                transfer?.Commit();
            }
            catch
            {
                if (transfer?.TryRollback() == true) { view._historyOwner = null; view._runtimeAcquisition = null; }
                retained = null; explorer = null; admission = null; view.Dispose(); await view.CloseCompletion; throw;
            }
            retained = null; admission = null; var result = explorer; explorer = null; return result;
        }
        catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error)) { unconfirmed = error; throw; }
        finally
        {
            try
            {
                Task close = ClosePreparedAsync();
                try { if (admission is not null) await admission.CloseAfterAsync(close); else await close; }
                catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error)) { RecordIndexedCloseFailure(error); throw; }
            }
            finally
            {
                if (--_pendingIndexed == 0) { _indexedIdle.TrySetResult(); if (_closed) _indexedLifetime.Dispose(); else CloseIfLeftEmpty(); }
            }
            async Task ClosePreparedAsync()
            {
                Exception? failure = unconfirmed;
                void Remember(Exception error) => failure = failure is null ? error : new AggregateException(failure, error);
                try { if (explorer is not null) await explorer.DisposeAsync(); } catch (Exception error) { Remember(error as AnalysisCloseUnconfirmedException ?? new AnalysisCloseUnconfirmedException(error)); }
                try { if (retained is not null) await retained.DisposeAsync(); } catch (Exception error) { Remember(error as AnalysisCloseUnconfirmedException ?? new AnalysisCloseUnconfirmedException(error)); }
                try { if (additionalOwner is not null) await additionalOwner.DisposeAsync(); } catch (Exception error) { Remember(error as AnalysisCloseUnconfirmedException ?? new AnalysisCloseUnconfirmedException(error)); }
                if (failure is not null)
                {
                    if (failure is not AnalysisCloseUnconfirmedException && AnalysisCloseUnconfirmedException.IsPresent(failure))
                        throw new AnalysisCloseUnconfirmedException(failure);
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }
            }
        }
    }

    private static bool IndexedExpectedError(Exception error) => AnalysisCloseUnconfirmedException.IsPresent(error) ||
        error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException or OperationCanceledException or KeyNotFoundException;

    private sealed partial class IndexedSessionView : StackPanel, IAnalysisSessionView
    {
        private readonly DiskSpaceWindow _window;
        private readonly AnalysisSessionAdmission.Slot _admission;
        private readonly AnalysisViewWork _actualWork = new();
        private readonly AnalysisDatasetLease _source;
        internal IAsyncDisposable? _historyOwner;
        private AnalysisDatasetExplorer _explorer;
        private AnalysisExplorerPage? _shownPage;
        private AnalysisIndexedChart? _shownChart;
        private AnalysisExplorerInspection? _shownInspection;
        private readonly ComboBox _metric = new() { ItemsSource = Compared.Metrics, MinWidth = 180 };
        private readonly ComboBox _chartMode = new() { ItemsSource = AnalysisChartToken.Names, SelectedIndex = 0 };
        private readonly ComboBox _color = AnalysisColorLegend.CreateSelector();
        private readonly AnalysisColorLegend _legend = new();
        private readonly ComboBox _sort = new() { ItemsSource = Enum.GetValues<AnalysisHierarchySort>().Select(order => DiskUsageWindow2Msg.TableColumn(OrderColumn(order))).ToArray(), SelectedIndex = 0 };
        private readonly CheckBox _descending = new() { Content = DiskUsageWindowMsg.Descending, IsChecked = true };
        private readonly ComboBox _roots = new() { MinWidth = 160 };
        private readonly TextBox _query = new() { PlaceholderText = DiskUsageWindow2Msg.SearchWithinObservations, MinWidth = 200, MaxLength = AnalysisLimits.QueryBytes };
        private readonly CheckBox _case = new() { Content = DiskUsageWindow2Msg.CaseSensitive }, _unknown = new() { Content = DiskUsageWindow2Msg.InspectUncertainQueryResults };
        private readonly TextBlock _status = ReadingLabel("Secondary"), _summary = MeasureLabel(), _range = new(), _inspectorStatus = ReadingLabel("Accent");
        /// <summary>M-25: the coverage chip of the reading; messages go to the status line (<see cref="_status"/>) below the view.</summary>
        private readonly TextBlock _coverageLine = ReadingLabel("Secondary");
        private readonly TextBlock _readingScope = ReadingLabel("Secondary"), _readingDetails = ReadingLabel("Secondary");
        private readonly ReadingStatus _readingStatus;
        private string _plainSummary = "";
        /// <summary>The scope, amount and facts that the reading shows.</summary>
        private (LocalizedText Scope, LocalizedText Amount, LocalizedText Facts) _shownReading = (DiskUsageWindowMsg.AllLocationsText, LocalizedText.Empty, LocalizedText.Empty);
        private string _coverageDetail = "";
        private readonly StackPanel _resultSummary = new() { Spacing = 4 };
        private readonly ScrollViewer _resultControls;
        private readonly TextBlock _historyNotice = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        internal void SetHistoryNotice(string? notice) { _historyNotice.Text = notice; _historyNotice.IsVisible = notice is not null; }
        private readonly TextBox _details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 180, MaxHeight = 420 };
        private readonly SelectionReading _inspectionReading = new() { IsVisible = false };
        private readonly Grid _body = new() { ColumnSpacing = 12, RowSpacing = 12 };
        private readonly StackPanel _main = new() { Spacing = 8 }, _inspector = new() { Spacing = 8 };
        private readonly Border _inspectorSurface;
        private bool? _wide;
        private readonly StackPanel _breadcrumbs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private readonly StackPanel _buckets = new() { Spacing = 4 };
        /// <summary>I-11: the chart's and the table's least heights; the window's spare height grows them (16 : 9).</summary>
        internal const double LeastChartHeight = 300, LeastListHeight = 420;
        private readonly ListBox _list = new() { MinHeight = 220, MaxHeight = LeastListHeight, Focusable = true };
        private readonly TreemapControl _treemap = new() { Height = LeastChartHeight };
        private readonly SunburstControl _sunburst = new() { Height = LeastChartHeight, IsVisible = false };
        private readonly Button _previous, _next, _parent, _back, _forward, _copyInspectorDetails;
        private readonly Button _volumeCapacityRibbon;
        private readonly Button[] _evidence = new Button[6];
        private readonly List<(ulong Parent, ulong Offset, int Skipped)> _past = [], _future = [];
        private readonly List<ulong> _pageOffsets = [];
        private CancellationTokenSource? _buildCancel, _navigationCancel;
        private Task _buildTask = Task.CompletedTask;
        private TaskCompletionSource? _interactionEnd;
        private bool _interacting;
        private int _interactionDepth;
        private double? _interactionStatusHeight;
        private ulong _scope, _offset, _focus;
        private string? _chartFocusKey;
        private int _navigation, _inspection;
        /// <summary>How many entry inspections this view has started (H-04 tests that a click on the selected row inspects again).</summary>
        internal int InspectionsStarted { get; private set; }
        private bool _disposed, _building, _again, _publishing;
        private string? _rootId;
        /// <summary>The choices of the location box: all locations, then each captured one.</summary>
        private readonly LocalizedText[] _locationNames;
        public bool HasTemporaryWork => _persistenceBusy || _runtimeRescanCancel is not null || _selection.Marks.Count != 0 || _selection.Basket.Count != 0 ||
            !_revisionSaved && _source.Descriptor.Origin == AnalysisOrigin.LiveSession && _source.Descriptor.Persistence == AnalysisPersistence.Temporary;
        public bool IsComparison => false;
        public (LocalizedText Scope, AnalysisTabRole? Role) TabScope => (TabScopeName(_source.Descriptor.Roots), OriginRole(_source.Descriptor.Origin));
        public bool ShowsLocations(IReadOnlyList<string> roots) => _source.Descriptor.Origin == AnalysisOrigin.LiveSession &&
            DiskSpaceViewModel.SameLocations(_source.Descriptor.Roots, roots);
        public bool HoldsResults => true;
        public IEnumerable<Control?> EscapeTargets => [_treemap, _sunburst, _list];
        public bool IsQuery(TextBox box) => ReferenceEquals(box, _query);

        internal IndexedSessionView(DiskSpaceWindow window, AnalysisDatasetLease source, AnalysisDatasetExplorer explorer, AnalysisFilterRequest filter,
            AnalysisSessionAdmission.Slot admission, AnalysisSavedView? saved = null, LocalizedText? restoreNotice = null,
            AnalysisDatasetGroupExplorer? groups = null, GroupPage? groupedPage = null, AppServices? services = null)
        {
            _services = services;
            _window = window; _source = source; _explorer = explorer; _rootId = filter.RootId; _admission = admission;
            _selection.BindIdentity(source.Descriptor.Identity);
            _grouping = groups; _groupPage = groupedPage; _groupKey = groupedPage?.Scope?.Definition.Key;
            Spacing = 10; Margin = new Thickness(10);
            _metric.SelectedIndex = (int)explorer.Metric; _query.Text = filter.Text; _case.IsChecked = filter.CaseSensitive; _unknown.IsChecked = filter.UnknownOnly;
            _panelFilter = filter.PanelFilter;
            _scope = explorer.Page?.ParentId ?? 0;
            _offset = groupedPage?.Offset ?? explorer.Page?.Children.Offset ?? 0;
            if (saved is not null)
            {
                _sort.SelectedIndex = (int)SavedIndexedSort(saved.Sort); _descending.IsChecked = saved.SortDescending;
                _chartMode.SelectedIndex = AnalysisChartToken.IndexOf(saved.Chart);
                _color.SelectedIndex = (int)saved.ColorDimension;
                _group.SelectedIndex = (int)saved.Grouping;
            }
            else if (window.Width < 640) _chartMode.SelectedIndex = 2;
            _locationNames = [DiskUsageWindowMsg.AllCapturedLocationsNameText, .. source.Descriptor.Roots.Select(root =>
                DiskUsageMsg.LocationWithIdText(root.Label, filter.RootDisplayIds?.GetValueOrDefault(root.Id) ?? root.Id))];
            _roots.ItemsSource = _locationNames.Select(name => name.ToString()).ToArray();
            _roots.SelectedIndex = filter.RootId is null ? 0 : 1 + Array.FindIndex(source.Descriptor.Roots.ToArray(), root => root.Id == filter.RootId);
            AutomationProperties.SetName(_query, DiskUsageWindowMsg.FilterIndexedObservations); AutomationProperties.SetName(_metric, DiskUsageWindowMsg.IndexedMetric);
            AutomationProperties.SetName(_roots, DiskUsageWindowMsg.IndexedCapturedLocation); AutomationProperties.SetName(_sort, DiskUsageWindowMsg.IndexedTableOrder);
            AutomationProperties.SetName(_descending, DiskUsageWindowMsg.IndexedDescendingTableOrder);
            AutomationProperties.SetName(_chartMode, DiskUsageWindowMsg.IndexedChartMode); AutomationProperties.SetAutomationId(_status, "Indexed analysis status");
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            AutomationProperties.SetName(_details, DiskUsageWindowMsg.CapturedMetadataInspector); AutomationProperties.SetLiveSetting(_inspectorStatus, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(_inspectorStatus, "Indexed inspector status");
            var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            // L-07: the table is ordered from its column headers, as in the memory view; the order's state stays in these two
            // controls, which are not shown.
            _sort.IsVisible = _descending.IsVisible = false;
            toolbar.Children.Add(_metric); toolbar.Children.Add(_group); toolbar.Children.Add(_chartMode); toolbar.Children.Add(_color); toolbar.Children.Add(_sort); toolbar.Children.Add(_descending); toolbar.Children.Add(_roots);
            AutomationProperties.SetName(_group, DiskUsageWindowMsg.IndexedGrouping);
            var filters = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            filters.Children.Add(_query); filters.Children.Add(_draftMarker); filters.Children.Add(_draftError); filters.Children.Add(_case); filters.Children.Add(_unknown);
            // Review round 2, nit b: the live region is named by its text, the reason, so the reason is what it announces.
            AutomationProperties.SetAutomationId(_draftError, "IndexedQueryError"); AutomationProperties.SetLiveSetting(_draftError, AutomationLiveSetting.Polite);
            filters.Children.Add(ActionButton(DiskUsageWindowMsg.ApplyFilter, ApplyDraft, DiskUsageWindowMsg.ApplyThisQueryToCapturedObservations));
            filters.Children.Add(ActionButton(DiskUsageWindow2Msg.ClearFilter, () => { _query.Text = ""; _unknown.IsChecked = false; _panelFilter = null; ApplyDraft(); }, DiskUsageWindowMsg.ClearQueryPanelDisplayFilterUncertain));
            // M-24: Enter applies the query, as the case and uncertain-results options do; other changes keep the applied one.
            _query.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { ApplyDraft(); e.Handled = true; } },
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _query.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) RefreshDraftMarker(); };
            _case.IsCheckedChanged += (_, _) => { if (!_publishing) ApplyDraft(); };
            _unknown.IsCheckedChanged += (_, _) => { if (!_publishing) ApplyDraft(); };
            ToolTip.SetTip(_draftMarker, DiskUsageWindowMsg.QueryBoxNotAppliedYetPress());
            var navigation = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            var actions = new AnalysisActions();
            actions.Commands.Children.Add(ActionButton(DiskUsageWindow2Msg.CopySummary, () => _ = CopyCapturedTextAsync($"{_plainSummary}\n{_coverageLine.Text}\n{_coverageDetail}", AnalysisCopied.Summary),
                DiskUsageWindowMsg.CopyDisplayedTotalsCoverageAsText));
            actions.Commands.Children.Add(window.ResourceLimitsButton(services?.Paths.AnalysisScratchDirectory, () => _source.ScratchReservedBytes));
            _volumeCapacityRibbon = window.VolumeCapacityRibbon(() => CurrentCapacity, () => _source.Descriptor.Roots,
                FullVolumeAllocation, CurrentAnalysisCapacityContext);
            AddIndexedPersistenceControls(navigation, actions.Commands);
            AddRuntimeRescanControls(navigation);
            AddRecipeControls(actions.Commands);
            _back = ActionButton(DiskUsageWindow2Msg.Back, () => _ = HistoryAsync(false), DiskUsageWindowMsg.ReturnToPrecedingAnalysisScope);
            _forward = ActionButton(DiskUsageWindow2Msg.Forward, () => _ = HistoryAsync(true), DiskUsageWindow2Msg.ReturnToNextAnalysisScope);
            // L-07: Up, as in the memory view (and Bksp Up in the terminal).
            _parent = ActionButton(DiskUsageWindow2Msg.Up, () => _ = ParentAsync(), DiskUsageWindow2Msg.ParentLevelHelp);
            navigation.Children.Add(_back); navigation.Children.Add(_forward); navigation.Children.Add(_parent);
            navigation.Children.Add(ActionButton(DiskUsageWindow2Msg.InspectSelection, () => { _details.BringIntoView(); _details.Focus(); }, DiskUsageWindowMsg.ReadCopyCapturedMetadataWithKeyboard));
            navigation.Children.Add(window.CoverageDetails(() => new[] { _coverageLine.Text, _coverageDetail,
                _runtimeAcquisition?.ReadRuntimeChangeHints() }, unreadAsync: UnreadItemsListAsync));
            var provenance = Fmt.Sentences(source.Descriptor.Origin == AnalysisOrigin.ImportedInventory
                ? DiskUsageWindowMsg.OfflineImportedObservationsUnverifiedRecordedText : DiskUsageWindowMsg.CapturedObservationsText,
                source.Descriptor.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageWindowMsg.PrivilegedDerivedMetadataText : null,
                DiskUsageWindowMsg.FileMetadataSensitiveText);
            var provenanceLabel = new TextBlock { Text = provenance, TextWrapping = TextWrapping.Wrap,
                [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FcTextMuted") };
            AutomationProperties.SetName(provenanceLabel, DiskUsageWindowMsg.AnalysisProvenance(provenance));
            AutomationProperties.SetAutomationId(_readingScope, "AnalysisReadingScope");
            AutomationProperties.SetAutomationId(_summary, "AnalysisReadingAmount");
            _readingStatus = new ReadingStatus(_coverageLine);
            AutomationProperties.SetAutomationId(_coverageLine, "Indexed analysis coverage");
            _resultSummary.Children.Add(ReadingSurface(new StackPanel { Spacing = 2,
                Children = { _readingScope, _summary, _readingStatus, _readingDetails } },
                new Thickness(7, 3), new Thickness(2, 0, 0, 0), "Accent"));
            var trail = new ScrollViewer { Content = _breadcrumbs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
            _resultSummary.Children.Add(Services.DesktopReleaseFeatures.IndexedPathEntry ? IndexedTypedPathControl(trail) : trail);
            Children.Add(_resultSummary);
            var controls = new StackPanel { Spacing = 6, Children = { toolbar, navigation, filters, _volumeCapacityRibbon, actions, _legend, provenanceLabel, _historyNotice } };
            AddRuntimeChangeHint(controls);
            _resultControls = AnalysisControlsViewport(controls);
            Children.Add(_resultControls);
            _inspectorSurface = ReadingSurface(_inspector, new Thickness(8), new Thickness(1, 0, 0, 0));
            _body.Children.Add(_main); _body.Children.Add(_inspectorSurface); Children.Add(_body);
            // M-25: the status line, as in the memory view: navigation, saving, marking and errors speak here.
            _status.TextWrapping = TextWrapping.Wrap; _status.Margin = new Thickness(2, 3, 2, 8);
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            Children.Add(_status);
            _main.Children.Add(_treemap); _main.Children.Add(_sunburst); _main.Children.Add(_buckets);
            var pageBar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            _previous = ActionButton(DiskUsageWindowMsg.PreviousEntries, () => _ = PreviousPageAsync(), DiskUsageWindowMsg.ShowPrecedingPageCapturedEntries);
            _next = ActionButton(DiskUsageWindowMsg.NextEntries, () => _ = NextPageAsync(), DiskUsageWindowMsg.ShowNextPageCapturedEntries);
            pageBar.Children.Add(_previous); pageBar.Children.Add(_next); pageBar.Children.Add(_range); _main.Children.Add(pageBar);
            AutomationProperties.SetName(_list, DiskUsageWindowMsg.IndexedAnalysisEntries);
            Avalonia.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
                { Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
            // M-07: the same columns as the memory table: mark, name with its icon, measure, share of the level, file size,
            // files and a state badge; numeric cells hold numbers only.
            _list.ItemTemplate = new FuncDataTemplate<object>((row, _) => DisplayItem(row) is { } item ? IndexedRow(row, item) : new TextBlock());
            // I-11: the aligned column header is the table's heading; the text line that repeated it out of line is gone.
            _main.Children.Add(ReadingSurface(IndexedTableHeader(), default, new Thickness(0, 0, 0, 1)));
            _main.Children.Add(_list);
            AddSelectionControls();
            _exploreFolder = ActionButton(DiskUsageWindowMsg.ExploreSelectedFolder, () => { if (_list.SelectedItem is AnalysisHierarchyRow { Path.Kind: AnalysisKind.Directory } row) _ = NavigateAsync(row.Path.Id); }, DiskUsageWindowMsg.OpenSelectedFolderWithinThisAnalysis);
            _main.Children.Add(_exploreFolder);
            _exploreGroup = ActionButton(DiskUsageWindowMsg.ExploreSelectedGroup, ExploreGroup, DiskUsageWindowMsg.OpenCapturedMembersSelectedAccountingGroup);
            _main.Children.Add(_exploreGroup);
            var inspectorHeading = SectionLabel(DiskUsageWindow2Msg.SelectionInspector);
            // M-03: the safety qualifier is the heading's tooltip, not a line under every entry.
            ToolTip.SetTip(inspectorHeading, DiskUsageWindow2Msg.RecordedObservationsNotLiveFilesActing);
            _inspector.Children.Add(inspectorHeading); _inspector.Children.Add(_inspectorStatus); _inspector.Children.Add(_inspectionReading); _inspector.Children.Add(_details);
            _inspector.Children.Add(_showCapturedFolder);
            _previewFile.Click += (_, _) => _ = PreviewFocusedAsync();
            _inspector.Children.Add(_previewFile);
            _revealInPanel.Click += (_, _) => _ = RevealFocusedPathAsync();
            _inspector.Children.Add(_revealInPanel);
            _bindIndexedSource.Click += (_, _) => _ = BindIndexedSourceAsync();
            _inspector.Children.Add(_bindIndexedSource);
            _copyCapturedPath.Click += (_, _) => _ = CopyCapturedPathAsync();
            _inspector.Children.Add(_copyCapturedPath);
            _copyInspectorDetails = ActionButton(DiskUsageWindow2Msg.CopyDetails, () => _ = CopyCapturedTextAsync(_inspectionReading.IsVisible
                ? _inspectionReading.PlainText + "\n\n" + _details.Text : _details.Text, AnalysisCopied.Details), DiskUsageWindowMsg.CopyInformationShownInspector);
            _inspector.Children.Add(_copyInspectorDetails);
            SetClipboardInspection(null);
            var evidence = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            string[] captions = [DiskUsageWindowMsg.FirstAliases, DiskUsageWindowMsg.MoreAliases, DiskUsageWindowMsg.FirstFacts, DiskUsageWindowMsg.MoreFacts, DiskUsageWindowMsg.FirstIssues, DiskUsageWindowMsg.MoreIssues];
            for (int index = 0; index < captions.Length; index++)
            {
                int action = index; _evidence[index] = ActionButton(captions[index], () => _ = EvidenceAsync(action), DiskUsageWindowMsg.PageCapturedInspectorEvidenceTotalsMay); evidence.Children.Add(_evidence[index]);
            }
            _inspector.Children.Add(evidence); AddGroupEvidence();
            _list.SelectionChanged += (_, _) => SelectEntry();
            // H-04: a click on the row that is already selected inspects it again (SelectionChanged stays silent then), so
            // the row always brings its entry back into the inspector.
            object? selectedAtPress = null;
            _list.AddHandler(PointerPressedEvent, (_, _) => selectedAtPress = _list.SelectedItem, RoutingStrategies.Tunnel, handledEventsToo: true);
            _list.Tapped += (_, args) =>
            {
                if (args.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } container) return;
                if (_list.ItemFromContainer(container) is { } tapped && ReferenceEquals(tapped, selectedAtPress) && ReferenceEquals(tapped, _list.SelectedItem))
                    SelectEntry();
            };
            _list.DoubleTapped += (_, args) =>
            {
                if (args.KeyModifiers != KeyModifiers.None || args.Source is Control source &&
                    (source is CheckBox || source.GetVisualAncestors().OfType<CheckBox>().Any())) return;
                OpenEntry();
            };
            _metric.SelectionChanged += (_, _) => { if (!_publishing) _ = RebuildAsync(change: AnalysisRebuildChange.Measure); };
            _group.SelectionChanged += (_, _) => { if (!_publishing) _ = RebuildAsync(change: AnalysisRebuildChange.Grouping); };
            _roots.SelectionChanged += (_, _) => { if (!_publishing) { _rootId = _roots.SelectedIndex > 0 ? _source.Descriptor.Roots[_roots.SelectedIndex - 1].Id : null; _ = RebuildAsync(change: AnalysisRebuildChange.Location); } };
            _sort.SelectionChanged += (_, _) => OrderChanged();
            _descending.IsCheckedChanged += (_, _) => OrderChanged();
            _chartMode.SelectionChanged += (_, _) => UpdateCharts();
            _color.SelectionChanged += (_, _) => UpdateCharts();
            _treemap.Activated += ActivateChart; _sunburst.Activated += ActivateChart;
            AddEntryMenus();
            _treemap.InteractionChanged += Interaction; _sunburst.InteractionChanged += Interaction;
            PropertyChanged += (_, change) => { if (change.Property == BoundsProperty) LayoutMode(Bounds.Width); };
            LayoutMode(window.Width);
            Publish(explorer);
            if (restoreNotice is not null) _status.Text = string.IsNullOrEmpty(_status.Text) ? restoreNotice : _status.Text + "\n" + restoreNotice;
        }
        /// <param name="name">The captured name of the scope; null for a grouped view of everything.</param>
        /// <param name="grouping">How a grouped view groups its entries; null for the captured folders.</param>
        /// <param name="otherItems">Whether the view shows the small entries that the chart sums.</param>
        private void UpdateIndexedReading(string? name, LocalizedText? grouping, bool otherItems, LocalizedText amount, LocalizedText facts,
            NamespaceCoverage coverage, AnalysisFreshness freshness, bool uncertainMatches)
        {
            LocalizedText Scope(int max) => Fmt.Parts(otherItems ? DiskUsageMsg.OtherSmallItemsText : null,
                string.IsNullOrEmpty(name) ? null : LocalizedText.Of(MessageArg.Name(name, max)), grouping);
            var scope = Scope(120);
            _readingScope.Text = scope;
            // L-14: a scope cut at 120 characters is whole in its tooltip and accessible name.
            var fullScope = Scope(4096);
            ToolTip.SetTip(_readingScope, fullScope.IsEmpty ? null : new RichTip(scope, detail: fullScope));
            AutomationProperties.SetName(_readingScope, fullScope.IsEmpty ? null : DiskUsageWindowMsg.ReviewScope(fullScope));
            _summary.Text = KeepMeasurementUnits(amount);
            ShowReadingLabel(_readingDetails, KeepMeasurementUnits(facts));
            _shownReading = (scope, amount, facts);
            _plainSummary = Fmt.Lines(scope, Fmt.Parts(amount, facts));
            _readingStatus.SetWarning(HasCoverageWarning(coverage, freshness) || uncertainMatches);
        }

        private void LayoutMode(double width)
        {
            bool wide = width >= 900; if (_wide == wide) return; _wide = wide;
            _body.ColumnDefinitions = new(wide ? "3*,2*" : "*"); _body.RowDefinitions = new(wide ? "Auto" : "Auto,Auto");
            Grid.SetColumn(_inspectorSurface, wide ? 1 : 0); Grid.SetRow(_inspectorSurface, wide ? 0 : 1);
            _inspectorSurface.BorderThickness = wide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        }
        private void Interaction(bool active)
        {
            if (_disposed) return;
            if (active)
            {
                if (_interactionDepth++ == 0)
                {
                    _interacting = true; _interactionEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    // Status text can wrap differently while the query waits to publish.
                    // Keep its rendered space until release so the pressed row stays put.
                    if (_status.Bounds.Height > 0)
                    { _interactionStatusHeight = _status.Height; _status.Height = _status.Bounds.Height; }
                }
            }
            else if (_interactionDepth > 0 && --_interactionDepth == 0)
            {
                _interacting = false;
                if (_interactionStatusHeight is { } height) { _status.Height = height; _interactionStatusHeight = null; }
                _interactionEnd?.TrySetResult(); _interactionEnd = null;
            }
            _color.IsEnabled = !_interacting;
        }
        private Task WaitForInteractionAsync(CancellationToken cancellation) => _interacting && _interactionEnd is { } end ? end.Task.WaitAsync(cancellation) : Task.CompletedTask;
        public ScrollViewer CreateViewport()
        {
            var viewport = AnalysisControlsViewport(this, DiskUsageWindowMsg.IndexedAnalysisPage);
            viewport.LayoutUpdated += (_, _) =>
            {
                if (_disposed) return;
                _resultControls.MaxHeight = WholeRows(_resultControls, _window.ControlsViewportHeight(viewport.Bounds.Height, _resultSummary.DesiredSize.Height)); // L-02
                GiveSpareHeight(viewport.Bounds.Height);
            };
            return viewport;
        }

        /// <summary>
        /// I-11: the chart and the table take the height the page leaves them in its viewport, shared as the memory view
        /// shares it (16 : 9), so a tall window shows more of both; they never get less than 300 and 420 px, below which the
        /// page scrolls as before. The rest of the page keeps its height, so the next pass sets the same values.
        /// </summary>
        private void GiveSpareHeight(double viewport)
        {
            if (viewport <= 0 || !IsEffectivelyVisible) return;
            bool chart = _treemap.IsVisible || _sunburst.IsVisible;
            double chartShown = _treemap.IsVisible ? _treemap.Bounds.Height : _sunburst.IsVisible ? _sunburst.Bounds.Height : 0;
            double listShown = _list.IsVisible ? _list.Bounds.Height : 0;
            // The page's own measured height: the viewport stretches a shorter page to its full height.
            double spare = Math.Floor(viewport - (DesiredSize.Height - chartShown - listShown));
            double chartHeight = LeastChartHeight, listHeight = LeastListHeight;
            bool grows = spare > (chart ? LeastChartHeight : 0) + LeastListHeight;
            if (grows)
            {
                if (chart) chartHeight = Math.Min(Math.Max(LeastChartHeight, Math.Floor(spare * 16 / 25)), spare - LeastListHeight);
                listHeight = spare - (chart ? chartHeight : 0);
            }
            if (Math.Abs(_treemap.Height - chartHeight) >= 1) _treemap.Height = _sunburst.Height = chartHeight;
            if (Math.Abs(_list.MaxHeight - listHeight) >= 1) _list.MaxHeight = listHeight;
            // A grown table keeps its area down to the window's edge, as the memory view's does; below that it fits its
            // rows between 220 and 420 px, as before.
            double fixedHeight = grows ? listHeight : double.NaN;
            if (!(double.IsNaN(fixedHeight) && double.IsNaN(_list.Height)) && Math.Abs(_list.Height - fixedHeight) is not < 1) _list.Height = fixedHeight;
        }
        private void ActivateChart(string key, bool mark, bool enter)
        {
            if (_disposed || _window._dialogs.IsOpen) return;
            _chartFocusKey = key;
            _basketInspection = null;
            if (_grouping is not null) { ActivateGroupChart(key, enter, mark); return; }
            if (_shownChart is not { } chart) return;
            if (chart.Remainders.TryGetValue(key, out var remainder))
            {
                if (enter) _ = remainder.GeometryScope ? NavigateAsync(remainder.Parent, geometrySkipped: checked((int)remainder.Offset)) : NavigateAsync(remainder.Parent, remainder.Offset);
                else FocusOtherChartItem(); return;
            }
            var aggregate = AnalysisSavedCatalog.SplitAggregationScope(key);
            if (aggregate.Skipped != 0 && (aggregate.Scope == AnalysisTree.RootKey ||
                chart.Items.TryGetValue(aggregate.Scope, out var capturedParent) && capturedParent is { Kind: AnalysisKind.Directory, NodeId: not null }))
            {
                ulong parent = aggregate.Scope == AnalysisTree.RootKey ? 0 : chart.Items[aggregate.Scope].NodeId!.Value;
                if (enter) _ = NavigateAsync(parent, geometrySkipped: aggregate.Skipped); else FocusOtherChartItem(); return;
            }
            if (!chart.Items.TryGetValue(key, out var item) || item.NodeId is not { } id)
            {
                ++_inspection; _focus = 0; _shownInspection = null;
                SetClipboardInspection(null);
                foreach (var button in _evidence) Offer(button, DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText);
                _inspectorStatus.Text = DiskUsageWindowMsg.CapturedAccountingBucket;
                _details.Text = DiskUsageWindowMsg.ThisAccountingGroupNotFilesystemEntry;
                RefreshSelection(); UpdateCharts(); return;
            }
            if (mark) ToggleMark(id);
            if (enter && item.Kind == AnalysisKind.Directory) { _ = NavigateAsync(id, geometrySkipped: 0); return; }
            // H-04: the chart and the table select one entry, so every command (Explore selected folder, marks, Preview,
            // Reveal, the basket, cleanup review) reads the same focus. A tile the table does not list clears the row.
            var shown = _list.Items.OfType<AnalysisHierarchyRow>().FirstOrDefault(row => row.Path.Id == id);
            if (!ReferenceEquals(_list.SelectedItem, shown))
            {
                _publishing = true;
                try { _list.SelectedItem = shown; } finally { _publishing = false; }
                _chartFocusKey = key;
            }
            _ = InspectAsync(id);
        }
        private void FocusOtherChartItem()
        {
            ++_inspection; _focus = 0; _shownInspection = null; _groupFocus = null;
            SetClipboardInspection(null);
            foreach (var button in _evidence) Offer(button, DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText);
            _inspectorStatus.Text = DiskUsageWindowMsg.OtherSmallItemsCapturedAccountingSubset;
            _details.Text = DiskUsageWindowMsg.ThisBucketSummarizesCapturedItemsNot();
            RefreshSelection(); UpdateCharts();
        }
        /// <summary>The change waiting for the next build, and the one being built now (a request meanwhile redoes both).</summary>
        private AnalysisRebuildChange? _rebuildChange, _rebuildInFlight;
        /// <summary>The progress that this view announced last, which <see cref="StatusAfterProgress"/> takes away.</summary>
        private string? _progressStatus;
        private Task RebuildAsync(CapturedFolderRequest? capturedFolder = null, AnalysisRebuildChange change = AnalysisRebuildChange.Query)
        {
            CancelIndexedPathRequest();
            _persistenceNotice = null;
            if (_disposed || _actualWork.HasUnconfirmedClose) return Task.CompletedTask; _again = true; _buildCancel?.Cancel();
            _requestedFolder = capturedFolder;
            if (capturedFolder is not null) change = AnalysisRebuildChange.Folder;
            // A build that runs now is canceled and done again with this change too.
            var pending = _rebuildChange ?? (_building ? _rebuildInFlight : null);
            _rebuildChange = pending is { } earlier && earlier != change ? AnalysisRebuildChange.Several : change;
            return _building ? _buildTask : _buildTask = BuildLoopAsync();
        }
        /// <summary>L-13: the status while a rebuild applies <paramref name="change"/>, and once it waits for an interaction to end.</summary>
        private (LocalizedText Applying, LocalizedText Ready) RebuildMessages(AnalysisRebuildChange change) => (change switch
        {
            AnalysisRebuildChange.Measure => DiskUsageWindowMsg.MeasuringByText((AnalysisMetric)Math.Max(0, _metric.SelectedIndex)),
            AnalysisRebuildChange.Grouping => DiskUsageWindowMsg.ApplyingGroupingText((AnalysisGroupingDimension)Math.Max(0, _group.SelectedIndex)),
            AnalysisRebuildChange.Location => _roots.SelectedIndex <= 0 ? DiskUsageWindowMsg.ShowingAllLocationsText
                : DiskUsageWindowMsg.ShowingLocationText(_locationNames[_roots.SelectedIndex]),
            AnalysisRebuildChange.Order => DiskUsageWindowMsg.OrderingTableText,
            AnalysisRebuildChange.Folder => DiskUsageWindowMsg.OpeningInCapturedFolderText,
            AnalysisRebuildChange.Several => DiskUsageWindowMsg.ApplyingChangesText,
            _ => DiskUsageWindowMsg.ApplyingQueryText,
        }, DiskUsageWindowMsg.RebuildReadyText(change));
        private void OrderChanged()
        {
            RefreshIndexedSortHeaders();
            if (_publishing) return;
            _pageOffsets.Clear();
            // A pending query may already own a complete page waiting for a captured gesture.
            // Rebuild that pending request too; an order change must not publish its older page.
            if (_building) _ = RebuildAsync(change: AnalysisRebuildChange.Order); else _ = NavigateAsync(_scope, record: false);
        }
        private async Task BuildLoopAsync()
        {
            using var actualWork = _actualWork.Enter();
            _building = true;
            try
            {
                while (_again && !_disposed)
                {
                    _again = false; using var cancel = new CancellationTokenSource(); _buildCancel = cancel;
                    AnalysisDatasetExplorer? next = null; AnalysisDatasetGroupExplorer? nextGroups = null; AnalysisFilterRequest? requested = null;
                    _rebuildInFlight = _rebuildChange ?? AnalysisRebuildChange.Query; _rebuildChange = null;
                    var (applying, ready) = RebuildMessages(_rebuildInFlight.Value);
                    _status.Text = _progressStatus = applying;
                    try
                    {
                        var capturedFolder = _requestedFolder; requested = _requestedFilter;
                        var metric = capturedFolder?.Metric ?? (AnalysisMetric)Math.Max(0, _metric.SelectedIndex);
                        // M-24: only Apply, Enter and the query options apply the typed query; other rebuilds keep the applied one.
                        var request = capturedFolder?.Filter ?? (_requestedFilter ?? AppliedFilter()) with { RootId = _rootId };
                        var dimension = capturedFolder is null ? (AnalysisGroupingDimension)Math.Max(0, _group.SelectedIndex) : AnalysisGroupingDimension.FolderHierarchy;
                        ulong initialScope = 0, initialOffset = 0, initialFocus = 0; LocalizedText? navigationNotice = null;
                        GroupPage? nextPage = null;
                        if (dimension == AnalysisGroupingDimension.FolderHierarchy)
                        {
                            next = await AnalysisDatasetExplorer.CreateAsync(_source, metric, request, cancel.Token);
                            if (capturedFolder is not null)
                            {
                                if (capturedFolder.Identity != _source.Descriptor.Identity) throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.ThisEntryBelongsToAnotherCapturedText);
                                AnalysisPathMetadata? path = null;
                                try { path = await _source.ReadPathAsync(capturedFolder.Path, cancel.Token); }
                                catch (ArgumentOutOfRangeException) { navigationNotice = DiskUsageMsg.SelectedEntryAbsentFromThisCapturedText; }
                                if (path is not null)
                                {
                                    await next.InspectAsync(path.Id, maximum: 1, cancellation: cancel.Token);
                                    if (next.Inspection?.Row.IsVisible != true)
                                    {
                                        await next.DisposeAsync(); next = null; request = new("");
                                        next = await AnalysisDatasetExplorer.CreateAsync(_source, metric, request, cancel.Token);
                                        navigationNotice = DiskUsageWindowMsg.ClearedDisplayFiltersToShowThisText;
                                    }
                                    bool inParent = path.Kind != AnalysisKind.Directory || capturedFolder.InParent && path.ParentId != 0;
                                    initialScope = inParent ? path.ParentId : path.Id; initialFocus = path.Id;
                                    if (inParent) initialOffset = (await next.LocateChildAsync(path.Id, capturedFolder.Sort, capturedFolder.Descending, cancel.Token)).Offset;
                                }
                            }
                            await Task.WhenAll(next.LoadPageAsync(initialScope, capturedFolder?.Sort ?? (AnalysisHierarchySort)_sort.SelectedIndex, initialOffset,
                                cancellation: cancel.Token, descending: capturedFolder?.Descending ?? _descending.IsChecked == true), next.LoadChartAsync(initialScope, cancel.Token));
                        }
                        else
                        {
                            // Grouping owns its query/accounting. Keep the existing hierarchy only
                            // as an immutable metadata inspector; rebuilding both old/new pairs
                            // would needlessly exceed the graph-consumer budget during replacement.
                            nextGroups = await AnalysisDatasetGroupExplorer.CreateAsync(_source, metric, dimension, request, cancel.Token);
                            nextPage = await LoadGroupedPageAsync(nextGroups, null, 0, GroupSort(), _descending.IsChecked == true, cancel.Token);
                        }
                        if (_interacting) _status.Text = _progressStatus = ready;
                        await WaitForInteractionAsync(cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested(); if (_disposed) return;
                        ++_navigation; ++_inspection; _navigationCancel?.Cancel(); _focus = initialFocus; _chartFocusKey = null; _scope = initialScope; _offset = initialOffset;
                        _past.Clear(); _future.Clear(); _groupPast.Clear(); _groupFuture.Clear(); _pageOffsets.Clear();
                        _groupKey = _groupFocus = null; _selectedGroupedItem = null;
                        var old = next is null ? null : _explorer; var oldGroups = _grouping;
                        if (next is not null) { _explorer = next; next = null; }
                        _grouping = nextGroups; nextGroups = null; _groupPage = nextPage;
                        bool retainedDraft = capturedFolder is not null && ApplyCapturedFolderControls(capturedFolder, request);
                        try
                        {
                            if (capturedFolder is not null) _basketInspection = null;
                            Publish(_explorer);
                            if (capturedFolder is not null)
                            {
                                _status.Text = Fmt.Sentences(navigationNotice ?? DiskUsageWindowMsg.ShowingEntryItsCapturedFolderNoText,
                                    retainedDraft ? DiskUsageWindowMsg.FilterDraftRetainedText : null);
                                if (ReferenceEquals(_requestedFolder, capturedFolder)) _requestedFolder = null;
                            }
                        }
                        finally { try { if (oldGroups is not null) await oldGroups.DisposeAsync(); } finally { if (old is not null) await old.DisposeAsync(); } }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                    catch (Exception error) when (Expected(error))
                    {
                        RememberViewCloseFailure(error);
                        if (!_disposed && !cancel.IsCancellationRequested)
                        {
                            _status.Text = DiskUsageWindowMsg.PreviousViewRemainsText(ErrorText.ForPeople(error));
                            // Review round 1, #5: the view still shows the query it showed; later rebuilds keep that one rather
                            // than the query that failed, the typed one is marked not applied, and a query error says why.
                            if (requested is not null && ReferenceEquals(_requestedFilter, requested))
                            {
                                _requestedFilter = _grouping?.Filter?.Request ?? _explorer.Filter?.Request;
                                if (error is FormatException or OverflowException or ArgumentException) _failedQuery = (requested, ErrorText.ForPeople(error));
                            }
                            RefreshDraftMarker();
                        }
                    }
                    finally
                    {
                        try { try { if (nextGroups is not null) await nextGroups.DisposeAsync(); } finally { if (next is not null) await next.DisposeAsync(); } }
                        catch (Exception error) { RememberViewCloseFailure(error); throw; }
                        finally { if (ReferenceEquals(_buildCancel, cancel)) _buildCancel = null; }
                    }
                }
            }
            finally { _building = false; }
        }
        private async Task<bool> NavigateAsync(ulong parent, ulong offset = 0, bool record = true, AnalysisHierarchySort? sort = null,
            bool? descending = null, CancellationToken cancellation = default, int? geometrySkipped = null, Action? onPublished = null,
            bool typedPath = false)
        {
            if (!typedPath) CancelIndexedPathRequest();
            if (_grouping is not null) return await NavigateGroupAsync(_groupKey, offset, record);
            if (_disposed || _actualWork.HasUnconfirmedClose) return false;
            CancelRequestedFolder();
            using var actualWork = _actualWork.Enter();
            int version = ++_navigation; ++_inspection; _navigationCancel?.Cancel();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _selectionLifetime.Token); _navigationCancel = cancel;
            var original = _explorer; int skipped = geometrySkipped ?? (parent == _scope ? original.GeometrySkipped : 0);
            var old = (_scope, _offset, original.GeometrySkipped); AnalysisDatasetExplorer? candidate = null; bool published = false;
            _status.Text = _progressStatus = DiskUsageWindowMsg.LoadingCapturedEntries;
            try
            {
                if (skipped != original.GeometrySkipped || original.GeometrySkipped != 0 && parent != original.GeometryParent)
                    candidate = await original.CreateScopeAsync(parent, skipped, cancel.Token);
                var explorer = candidate ?? original;
                bool[] loaded = await Task.WhenAll(explorer.LoadPageAsync(parent, sort ?? (AnalysisHierarchySort)_sort.SelectedIndex, offset,
                    cancellation: cancel.Token, descending: descending ?? _descending.IsChecked == true), explorer.LoadChartAsync(parent, cancel.Token));
                await WaitForInteractionAsync(cancel.Token);
                if (_disposed || cancel.IsCancellationRequested || version != _navigation || !ReferenceEquals(original, _explorer) || loaded.Any(done => !done)) return false;
                if (record && old != (parent, offset, skipped)) { Push(_past, old); _future.Clear(); }
                ++_inspection;
                if (parent != _scope || skipped != original.GeometrySkipped) { _pageOffsets.Clear(); _focus = 0; _chartFocusKey = null; }
                _scope = parent; _offset = offset; bool replaced = candidate is not null;
                if (replaced) { _explorer = explorer; candidate = null; }
                published = true;
                try { onPublished?.Invoke(); Publish(explorer); }
                finally { if (replaced) await original.DisposeAsync(); }
                return !_disposed && version == _navigation && ReferenceEquals(explorer, _explorer);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                if (!_disposed && version == _navigation) _status.Text = published
                    ? DiskUsageWindowMsg.PreviousCapturedViewNotClosedText(ErrorText.ForPeople(error)) : DiskUsageWindowMsg.PreviousViewRemainsText(ErrorText.ForPeople(error));
                return false;
            }
            finally
            {
                try { if (candidate is not null) await candidate.DisposeAsync(); }
                catch (Exception error) { RememberViewCloseFailure(error); throw; }
                finally { if (ReferenceEquals(_navigationCancel, cancel)) _navigationCancel = null; }
            }
        }
        public bool TryNavigateHistory(bool forward)
        {
            if (!(forward ? _forward : _back).IsEffectivelyEnabled) return false;
            _ = HistoryAsync(forward);
            return true;
        }

        private async Task HistoryAsync(bool forward)
        {
            if (_grouping is not null) { await GroupHistoryAsync(forward); return; }
            var source = forward ? _future : _past; if (source.Count == 0) return;
            var target = source[^1]; int count = source.Count; var previous = (_scope, _offset, _explorer.GeometrySkipped);
            await NavigateAsync(target.Parent, target.Offset, record: false, geometrySkipped: target.Skipped, onPublished: () =>
            {
                // History belongs to the displayed scope. Publish it before waiting for the
                // previous owner's actual close, so a fresh Back/Forward sees the new stacks.
                if (source.Count == count && source[^1] == target)
                { source.RemoveAt(source.Count - 1); Push(forward ? _past : _future, previous); }
            });
        }
        private async Task NextPageAsync()
        {
            ulong? next = _grouping is not null ? _groupPage is { HasMore: true } grouped ? grouped.NextOffset : null : _shownPage is { Children.HasMore: true } page ? page.Children.NextOffset : null;
            if (next is { } offset) { ulong previous = _offset; if (await NavigateAsync(_scope, offset, false)) { if (_pageOffsets.Count == AnalysisLimits.NavigationHistory) _pageOffsets.RemoveAt(0); _pageOffsets.Add(previous); Buttons(); } }
        }
        private async Task PreviousPageAsync()
        { if (_offset != 0) { ulong previous = _pageOffsets.Count > 0 ? _pageOffsets[^1] : 0; if (await NavigateAsync(_scope, previous, false)) { if (_pageOffsets.Count > 0) _pageOffsets.RemoveAt(_pageOffsets.Count - 1); Buttons(); } } }
        /// <summary>
        /// M-03 (review round 2, L1): the private-index view reads plainly, as the memory view's <c>ScopeReading</c> does:
        /// the amount in the rows' own measure and its noun ("1,2 MiB on disk", "302 files"), never "known"; then how many
        /// files (or reference paths), their file size, and whether some sizes are unknown. The exact qualifiers stay in the
        /// inspector and Coverage details.
        /// </summary>
        /// <param name="references">Whether the counted paths only refer to files that another group already counts.</param>
        /// <param name="unknown">
        /// Review round 3, L3: whether the measure's own amount is partly unknown, as the memory view's <c>item.Unknown</c>
        /// says it: missing values of the measure, identity-unverified bytes for unique size, unmeasured evidence or an
        /// incomplete namespace. Then, as when some file sizes are unknown, the reading says "some sizes unknown".
        /// </param>
        private static (LocalizedText Amount, LocalizedText Facts) PlainReading(AnalysisTotals totals, AnalysisLogicalTotals logical, AnalysisMetric metric, bool references, bool unknown)
        {
            UInt128 area = AnalysisGroupedChart.Area(totals, metric);
            bool none = area == 0 && (totals.Missing.Count != 0 || metric == AnalysisMetric.UniqueFileSize && totals.IdentityUnverified != 0);
            var amount = !totals.CompatibleBasis ? DiskUsageMsg.NoCombinedSizeOnDiskText
                : none ? metric == AnalysisMetric.Files ? DiskUsageWindowMsg.FileCountUnknownText : DiskUsageWindowMsg.SizeUnknownText
                : DiskSpaceViewModel.MeasuredAmount(area, metric);
            return (amount, Fmt.Parts(
                metric == AnalysisMetric.Files ? null : references ? DiskUsageWindowMsg.ReferencePathsText((long)logical.Files) : DialogContractsMsg.FilesText((long)logical.Files),
                metric == AnalysisMetric.FileSize ? null : DiskSpaceViewModel.MeasuredAmount(logical.KnownBytes, AnalysisMetric.FileSize),
                !none && (unknown || logical.UnknownFiles > 0) ? DiskUsageMsg.SomeSizesUnknownText : null));
        }

        /// <summary>The sentences that the coverage line of a folder view and of a grouped view both begin with.</summary>
        private static LocalizedText CoverageSentences(NamespaceCoverage coverage, AnalysisFreshness freshness, AnalysisFilterSummary? filter) => Fmt.Sentences(
            DiskUsageWindowMsg.AsSentenceText(CoverageHeadline(coverage, freshness)),
            filter is null ? null : DiskUsageWindowMsg.AsSentenceText(Fmt.Clauses(
                DiskUsageWindowMsg.DefiniteMatchesText((long)filter.DefinitePaths), DiskUsageWindowMsg.UncertainResultsText((long)filter.UnknownPaths))),
            filter?.Request.UnknownOnly == true ? DiskUsageWindowMsg.ShowingUncertainResultsText : null,
            filter?.Request.PanelFilter is null ? null : DiskUsageWindowMsg.PanelFilterAppliedText);

        /// <summary>The number of a captured entry, as the program writes it in every language.</summary>
        private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

        /// <summary>Whether the measure's own amount is partly unknown (review round 3, L3), for a total without a scope row.</summary>
        private static bool MeasureUnknown(AnalysisTotals totals, AnalysisMetric metric) =>
            totals.Missing.Count != 0 || metric == AnalysisMetric.UniqueFileSize && totals.IdentityUnverified != 0;

        private void Publish(AnalysisDatasetExplorer explorer)
        {
            RefreshIndexedSortHeaders();
            RefreshDraftMarker();
            _exploreGroup.IsVisible = _grouping is not null;
            _exploreFolder.IsVisible = _grouping is null;
            _groupEvidence.IsVisible = _grouping is not null;
            if (_grouping is not null && _groupPage is { } grouped) { PublishGroup(_grouping, grouped); return; }
            _groupCharges.IsEnabled = _firstCharges.IsEnabled = _moreCharges.IsEnabled = false;
            if (explorer.Page is not { } page) return;
            _shownPage = page; _shownChart = explorer.Chart; _shownInspection = null;
            SetClipboardInspection(null);
            bool focusTable = _list.IsKeyboardFocusWithin; _publishing = true;
            // Review round 2, M1: a page of a longer level shows each row against the level's total in the rows' own measure
            // (On disk counts identity-unverified bytes too), as a grouped page does; none where the bases differ.
            RefreshListShares(page.Children.Rows.Cast<object>().Select(DisplayItem).OfType<AnalysisTreeItem>(),
                page.Children.Offset == 0 && !page.Children.HasMore, page.Buckets.Select(bucket => AnalysisIndexedChart.Bucket(bucket, explorer.Metric)),
                page.Scope?.Totals is { } levelTotals ? AnalysisGroupedChart.Area(levelTotals, explorer.Metric) : null);
            try { _list.ItemsSource = page.Children.Rows; _list.SelectedItem = page.Children.Rows.FirstOrDefault(row => row.Path.Id == _focus); }
            finally { _publishing = false; }
            if (focusTable) _list.Focus();
            var totals = page.Scope?.Totals ?? explorer.Totals; var logical = page.Scope?.Logical ?? explorer.LogicalTotals;
            bool unknown = page.Scope is { } scopeRow
                ? scopeRow.HasUnmeasuredEvidence || scopeRow.NamespaceIncomplete || MeasureUnknown(scopeRow.Totals, explorer.Metric)
                : MeasureUnknown(totals, explorer.Metric);
            var (scopeAmount, facts) = PlainReading(totals, logical, explorer.Metric, references: false, unknown);
            if (totals.IdentityUnverified > 0) facts = Fmt.Parts(facts, DiskSpaceViewModel.IdentityNote(totals.IdentityUnverified, explorer.Metric));
            string scope = page.Scope?.Path.Name ?? (explorer.Descriptor.Roots.Length == 1 ? explorer.Descriptor.Roots[0].Label : DiskUsageWindowMsg.AllLocations);
            UpdateIndexedReading(scope, null, page.GeometrySkipped != 0, scopeAmount, facts, explorer.Descriptor.Coverage, explorer.Descriptor.Freshness, explorer.Filter?.Request.UnknownOnly == true);
            ulong missing = totals.Missing.Values.Aggregate(0UL, (sum, count) => checked(sum + count));
            _status.Text = StatusAfterProgress(_status.Text, _progressStatus);
            int folderRules = AnalysisFolderExclusions.RuleCount(explorer.Descriptor.Policy);
            _coverageLine.Text = Fmt.Sentences(page.GeometrySkipped != 0 ? DiskUsageWindowMsg.ExactOtherSubsetText : null,
                CoverageSentences(explorer.Descriptor.Coverage, explorer.Descriptor.Freshness, explorer.Filter),
                folderRules == 0 ? null : DiskUsageWindow2Msg.FolderExclusionCountsText(folderRules,
                    (long)explorer.Descriptor.BoundaryTotals.GetValueOrDefault(AnalysisBoundaryKind.FolderExclusion)));
            _coverageDetail = Fmt.Sentences(DiskUsageWindowMsg.MissingMeasurementsText((long)missing),
                explorer.Chart?.DetailLimited == true ? DiskUsageWindowMsg.SmallChartItemsSummarizedText : null, DiskUsageWindowMsg.UsesPrivateIndexText);
            _range.Text = Fmt.Parts(page.Children.Total == 0 ? DiskUsageWindowMsg.NoEntriesText
                    : DiskUsageWindowMsg.EntriesRangeText((long)(page.Children.Offset + 1), (long)page.Children.NextOffset, (long)page.Children.Total),
                ColumnTitle(OrderColumn(page.Sort), explorer.Metric), page.Descending ? DiskUsageWindowMsg.DescendingText : DiskUsageWindowMsg.AscendingText,
                page.GeometrySkipped != 0 ? DiskUsageWindowMsg.ExactGeometrySubsetText : null);
            _breadcrumbs.Children.Clear(); _breadcrumbs.Children.Add(ActionButton(DiskUsageWindowMsg.AllLocations, () => _ = NavigateAsync(0, geometrySkipped: 0), DiskUsageWindowMsg.ExploreCapturedLocations));
            if (!page.AncestorsComplete) _breadcrumbs.Children.Add(new TextBlock { Text = "…" });
            foreach (var path in page.Ancestors.AddRange(page.Scope is null ? [] : new[] { page.Scope.Path }))
            { ulong id = path.Id; _breadcrumbs.Children.Add(ActionButton(AnalysisNames.DisplayName(path, 80), () => _ = NavigateAsync(id, geometrySkipped: 0), DiskUsageWindowMsg.ExploreThisCapturedDirectory)); }
            if (page.GeometrySkipped != 0)
            {
                _breadcrumbs.Children.Add(new TextBlock { Text = DiskUsageMsg.OtherSmallItems, TextWrapping = TextWrapping.Wrap });
            }
            AppendPersistenceNotice();
            _details.Text = DiskUsageWindowMsg.ChooseTableEntryChartItemTo;
            _inspectorStatus.Text = DiskUsageWindowMsg.NoEntrySelected;
            _buckets.Children.Clear();
            foreach (var bucket in page.Buckets)
            {
                var bucketItem = AnalysisIndexedChart.Bucket(bucket, explorer.Metric);
                var title = DiskUsageWindowMsg.BucketTitleText(bucket.Kind);
                var amount = DiskSpaceViewModel.ValueText(bucketItem, explorer.Metric);
                var button = ActionButton(BucketCaption(title, amount, bucketItem), () =>
                {
                    ++_inspection; _focus = 0; _chartFocusKey = null; foreach (var control in _evidence) Offer(control, DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText);
                    SetClipboardInspection(null);
                    _details.Text = DialogText.Paragraphs(
                        Fmt.Lines(title, DiskSpaceViewModel.InspectorMeasurements(bucketItem, explorer.Metric)), DiskUsageWindowMsg.BucketExplanationText(bucket.Kind),
                        Fmt.Lines(DiskSpaceViewModel.InspectorExactMeasurements(bucketItem, explorer.Metric), Fmt.Sentences(
                            DiskUsageWindowMsg.AsSentenceText(Fmt.Clauses(DiskUsageWindowMsg.UnverifiedPathBytesText(DiskSpaceViewModel.Counted(bucket.Totals.IdentityUnverified)),
                                DiskUsageWindowMsg.ObservedObjectsText((long)bucket.Objects), DiskUsageWindowMsg.ObservedAliasesText((long)bucket.ObservedAliases),
                                DiskUsageWindowMsg.ChargesCountText((long)bucket.Charges))),
                            DiskUsageWindowMsg.BucketNotAPathText,
                            bucket.Totals.Missing.Count == 0 ? null : DiskUsageWindowMsg.AsSentenceText(DiskUsageWindowMsg.MissingAmountsText(DiskSpaceViewModel.MissingLabel(bucket.Totals.Missing))))));
                    UpdateCharts();
                }, DiskUsageWindowMsg.InspectThisNonFileAccountingBucket);
                AutomationProperties.SetName(button, DiskUsageWindowMsg.InspectBucket(bucket.Kind)); _buckets.Children.Add(button);
            }
            foreach (var button in _evidence) Offer(button, DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText);
            UpdateCharts(); Buttons();
            if (_focus != 0) _ = InspectAsync(_focus);
        }
        private void Buttons()
        {
            RefreshIndexedPersistence();
            RefreshSelection();
            if (_grouping is not null) { GroupButtons(); return; }
            // M-16: the paging and history commands say why they are unavailable.
            Offer(_previous, _offset > 0 ? null : DiskUsageWindowMsg.ThisFirstPageEntriesText); Offer(_next, _shownPage?.Children.HasMore == true ? null : DiskUsageWindowMsg.ThisLastPageEntriesText);
            _parent.IsEnabled = _parent.IsVisible = _scope != 0 || _explorer.GeometrySkipped != 0;
            Offer(_back, _past.Count > 0 ? null : DiskUsageWindowMsg.ThereNoEarlierScopeToReturnText); Offer(_forward, _future.Count > 0 ? null : DiskUsageWindowMsg.ThereNoLaterScopeToReturnText);
            _back.IsVisible = _forward.IsVisible = _past.Count != 0 || _future.Count != 0; }
        private void UpdateCharts()
        {
            _treemap.IsVisible = _chartMode.SelectedIndex == 0;
            _sunburst.IsVisible = _chartMode.SelectedIndex == 1;
            _legend.IsVisible = _chartMode.SelectedIndex != 2;
            IAnalysisChartData? chart = _grouping is not null ? _groupPage?.Chart : _shownChart;
            if (chart is null) return;
            string scope = _grouping is not null ? _groupPage!.Chart.Scope : _shownChart!.Scope;
            string? focus = _chartFocusKey ?? (_focus == 0 ? _groupFocus : _grouping is not null && _selectedGroupedItem?.NodeId == _focus ? _selectedGroupedItem.Key : AnalysisTree.Key(_focus));
            var color = (AnalysisColorDimension)Math.Clamp(_color.SelectedIndex, 0, 2);
            _legend.SetView(color, chart.ObservedUtc);
            _treemap.SetView(chart, scope, focus, _selection.Marks, color); _sunburst.SetView(chart, scope, focus, _selection.Marks, color);
        }
        /// <summary>Reads a captured entry into the inspector; the entry menu waits for the last one (review round 2, L5).</summary>
        internal Task InspectAsync(ulong path, ulong alias = 0, ulong fact = 0, ulong issue = 0) => _inspecting = InspectCoreAsync(path, alias, fact, issue);
        private async Task InspectCoreAsync(ulong path, ulong alias, ulong fact, ulong issue)
        {
            if (_disposed || _actualWork.HasUnconfirmedClose) return;
            using var actualWork = _actualWork.Enter();
            if (_disposed) return; int version = ++_inspection; _focus = path; InspectionsStarted++; RefreshSelection(); var explorer = _explorer;
            SetClipboardInspection(null);
            foreach (var button in _evidence) Offer(button, DiskUsageWindowMsg.SelectedEntrysDetailsBeingReadText);
            _inspectorStatus.Text = DiskUsageWindowMsg.LoadingCapturedMetadata;
            try
            {
                if (!await explorer.InspectAsync(path, alias, fact, issue, maximum: 32) || _disposed || version != _inspection || !ReferenceEquals(explorer, _explorer)) return;
                var detail = explorer.Inspection!; _shownInspection = detail;
                SetClipboardInspection(detail);
                _bindIndexedSource.IsVisible = IndexedRecordedChoice() is not null;
                RefreshBranchAvailability();
                UpdatePreviewButton(_previewFile, PreviewRefusal(FocusedPreviewPath, _runtimeAcquisition));
                UpdateRevealButton(_revealInPanel, PanelRevealRefusal(_services, _runtimeAcquisition, FocusedRevealPath));
                var item = _selectedGroupedItem?.NodeId == path ? _selectedGroupedItem : AnalysisIndexedChart.Row(detail.Row, explorer.Metric);
                var metric = _grouping?.Metric ?? explorer.Metric;
                var text = new List<LocalizedText?>();
                bool basketOnly = _basketInspection == path;
                if (!basketOnly)
                    _inspectionReading.Show(item, metric, item.IncludedByPolicy ? LocalizedText.Empty : DiskUsageMsg.ExcludedByPolicyText, AnalysisNames.DisplayName(detail.Row.Path, 256));
                var boundary = detail.Issues.Rows.Select(issue => DiskSpaceViewModel.DescribeBoundary(issue.Code))
                    .FirstOrDefault(description => description is not null);
                text.Add(boundary);
                if (HasMacPackageName(item, explorer.Descriptor.Policy, detail.Row.Path.Name)) text.Add(MacPackageContents(explorer.Descriptor.Policy));
                text.Add(LocalizedText.Of(MessageArg.Text((detail.AncestorsComplete ? "" : "… / ") + string.Join(" / ",
                    detail.Ancestors.Select(p => AnalysisNames.DisplayName(p, 128)).Append(AnalysisNames.DisplayName(detail.Row.Path, 256))), int.MaxValue)));
                if (basketOnly)
                {
                    var length = detail.Row.Path.Kind != AnalysisKind.File ? DiskUsageWindowMsg.NotAFileText
                        : detail.Object is { LogicalLength: { IsKnown: true } measured } ? DiskSpaceViewModel.ExactBytes(measured.Value!.Value)
                        : detail.Object is { } recorded ? DiskSpaceViewModel.MeasurementLabel(recorded.LogicalLength.State) : DiskUsageMsg.UnknownText;
                    text.Add(DiskUsageWindowMsg.CapturedFileSizeText(length));
                    text.Add(_inspectsBasket ? DiskUsageWindowMsg.CapturedBasketEntryText : DiskUsageWindowMsg.CapturedMarkedEntryText);
                }
                else
                {
                    text.Add(DiskSpaceViewModel.InspectorExactMeasurements(item, metric));
                    if (item.IsFilterContext) text.Add(DiskSpaceViewModel.EntryExplanation(item));
                    if (_grouping is not null) text.Add(DiskUsageWindowMsg.AssignedAmountExplanationText(DiskSpaceViewModel.MeasureHeading(metric)));
                }
                text.Add(DiskUsageWindowMsg.MetadataOriginCoverageText(DiskSpaceViewModel.MetadataLabel(item.MetadataState), DiskSpaceViewModel.OriginLabel(explorer.Descriptor.Origin), DiskSpaceViewModel.CoverageLabel(explorer.Descriptor.Coverage), explorer.Descriptor.Identity.Revision));
                text.Add(DiskUsageWindowMsg.NameEncodingAndIdText(detail.Row.Path.NameEncoding, Id(path)));
                if (!detail.Row.Path.RawName.IsDefaultOrEmpty) text.Add(DiskUsageWindowMsg.RawNameBytesText(
                    Convert.ToHexString(detail.Row.Path.RawName.AsSpan(0, Math.Min(256, detail.Row.Path.RawName.Length))) + (detail.Row.Path.RawName.Length > 256 ? "…" : "")));
                text.Add(DiskUsageWindowMsg.AliasesRangeText((long)detail.Aliases.Offset, (long)detail.Aliases.NextOffset, (long)detail.Aliases.Total));
                text.Add(Fmt.Bullets(detail.Aliases.Rows.Select(entry =>
                    DiskUsageWindowMsg.AliasRowText(Id(entry.Id), AnalysisNames.DisplayName(entry, 128), Id(entry.ParentId)))));
                text.Add(DiskUsageWindowMsg.StorageFactsRangeText((long)detail.Facts.Offset, (long)detail.Facts.NextOffset, (long)detail.Facts.Total));
                text.Add(Fmt.Bullets(detail.Facts.Rows.Select(entry => DiskUsageWindowMsg.StorageFactRowText(entry.ComponentId,
                    entry.Measurement.IsKnown ? DiskSpaceViewModel.ExactBytes(entry.Measurement.Value!.Value) : DiskSpaceViewModel.MeasurementLabel(entry.Measurement.State),
                    entry.Method, entry.BasisId))));
                text.Add(DiskUsageWindowMsg.IssuesRangeText((long)detail.Issues.Offset, (long)detail.Issues.NextOffset, (long)detail.Issues.Total));
                text.Add(Fmt.Bullets(detail.Issues.Rows.Select(entry =>
                    Fmt.LabelValue(DiskSpaceViewModel.MeasurementLabel(entry.State), LocalizedText.Of(MessageArg.Text(entry.Code, 256))))));
                _details.Text = Fmt.Lines([.. text]);
                _inspectorStatus.Text = DiskUsageWindowMsg.CapturedMetadataReady(AnalysisNames.DisplayName(detail.Row.Path, 80));
                _inspectionReading.IsVisible = !basketOnly;
                // M-16: the evidence pages say why they cannot move.
                Offer(_evidence[0], alias > 0 ? null : DiskUsageWindowMsg.FirstAliasesShownText); Offer(_evidence[1], detail.Aliases.HasMore ? null : DiskUsageWindowMsg.AllAliasesShownText);
                Offer(_evidence[2], fact > 0 ? null : DiskUsageWindowMsg.FirstStorageFactsShownText); Offer(_evidence[3], detail.Facts.HasMore ? null : DiskUsageWindowMsg.AllStorageFactsShownText); Offer(_evidence[4], issue > 0 ? null : DiskUsageWindowMsg.FirstIssuesShownText); Offer(_evidence[5], detail.Issues.HasMore ? null : DiskUsageWindowMsg.AllIssuesShownText);
                UpdateCharts();
            }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed && version == _inspection) { _inspectorStatus.Text = DiskUsageWindowMsg.InspectorUnavailable; _details.Text = ErrorText.ForPeople(error); } }
        }
        private Task EvidenceAsync(int action)
        {
            if (_shownInspection is not { } detail || _focus == 0) return Task.CompletedTask;
            return InspectAsync(_focus, action switch { 0 => 0, 1 => detail.Aliases.NextOffset, _ => detail.Aliases.Offset },
                action switch { 2 => 0, 3 => detail.Facts.NextOffset, _ => detail.Facts.Offset }, action switch { 4 => 0, 5 => detail.Issues.NextOffset, _ => detail.Issues.Offset });
        }
        public void HandleKeys(KeyEventArgs args)
        {
            if (_disposed || args.Handled) return;
            if (_window._dialogs.IsOpen)
            {
                if (_window.ResolveAnalysisKey(args, CommandContext.DiskSpaceReview) == CommandIds.DiskSpaceReviewCancel)
                { _window._dialogs.CancelAll(); args.Handled = true; }
                return;
            }
            // M-23: keys resolve through the shared keymap, as in memory tabs, so remapped chords work here too.
            var command = _window.ResolveAnalysisKey(args, CommandContext.DiskSpace);
            if (command == CommandIds.DiskSpaceFilter) { _query.Focus(); args.Handled = true; return; }
            if (_window.FocusManager?.GetFocusedElement() is TextBox) return;
            if (CleanupVerb(command) is { } verb)
            {
                _ = ReviewCleanupAsync(verb);
                args.Handled = true;
                return;
            }
            bool inView = _list.IsKeyboardFocusWithin || _treemap.IsKeyboardFocusWithin || _sunburst.IsKeyboardFocusWithin;
            bool handled = true;
            switch (command)
            {
                case CommandIds.DiskSpaceBack: _ = HistoryAsync(false); break;
                case CommandIds.DiskSpaceForward: _ = HistoryAsync(true); break;
                case CommandIds.DiskSpaceParent: _ = ParentAsync(); break;
                case CommandIds.DiskSpacePreview: _ = PreviewFocusedAsync(); break;
                case CommandIds.DiskSpaceMark when inView && _window.FocusManager?.GetFocusedElement() is not CheckBox:
                    if (_focus != 0) ToggleMark(_focus);
                    break;
                case CommandIds.DiskSpaceEnter when _list.IsKeyboardFocusWithin: OpenEntry(); break;
                case CommandIds.DiskSpaceEnter when _grouping is not null && (_treemap.IsKeyboardFocusWithin || _sunburst.IsKeyboardFocusWithin) && _groupPage is { } grouped:
                    string? key = _focus == 0 ? _groupFocus : AnalysisTree.Key(_focus);
                    key ??= grouped.Chart.ChildrenOf(grouped.Chart.Scope).FirstOrDefault()?.Key;
                    if (key is not null) ActivateGroupChart(key, true);
                    break;
                default: handled = false; break;
            }
            args.Handled = handled;
        }
        private static void Push(List<(ulong Parent, ulong Offset, int Skipped)> history, (ulong Parent, ulong Offset, int Skipped) value)
        { if (history.Count == AnalysisLimits.NavigationHistory) history.RemoveAt(0); history.Add(value); }
        private static bool Expected(Exception error) => IndexedExpectedError(error);
        private void RememberViewCloseFailure(Exception error)
        {
            _actualWork.RecordUnconfirmedClose(error);
            if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
        }
        internal Task CloseCompletion { get; private set; } = Task.CompletedTask;
        public void Dispose()
        {
            _runtimeChangeTimer.Stop();
            if (_disposed) return; _disposed = true; ++_navigation; ++_inspection; _buildCancel?.Cancel(); _navigationCancel?.Cancel();
            _services?.AnalysisSavedReferences.Untrack(this);
            _memberCaptureCancel?.Cancel(); _selectionLifetime.Cancel(); _selection.ClearMarks(); _selection.ClearBasket();
            _markVisibilityCancel?.Cancel(); _visibilityMarks = null; _markVisibility = null; _visibilityOwner = null;
            CancelTableRange();
            _inventoryCancel?.Cancel(); _inventoryCloser?.Close(false);
            _runtimeRescanCancel?.Cancel(); StopRuntimeRescan();
            var actualWork = _actualWork.CloseAsync();
            _treemap.Clear(); _sunburst.Clear(); _list.ItemsSource = null; _details.Text = ""; _breadcrumbs.Children.Clear(); _buckets.Children.Clear();
            _shownPage = null; _shownChart = null; _shownInspection = null; _clipboardPath = null;
            _groupPage = null; _selectedGroupedItem = null; _chargePage = null;
            CloseCompletion = CloseAsync(actualWork);
            _window.TrackIndexedClose(CloseCompletion, _admission);
        }
        private async Task CloseAsync(Task actualWork)
        {
            // Explorer disposal cancels its inspection/page/chart lanes. View continuations
            // must also unwind before their admission can be reused in another window.
            try { await CloseIndexedPathLookupAsync(); }
            finally { await CloseIndexedViewAsync(actualWork); }
        }

        private async Task CloseIndexedViewAsync(Task actualWork)
        {
            try { await _buildTask; }
            finally { try { await _explorer.DisposeAsync(); } finally { try { await actualWork; } finally { try { if (_grouping is not null) await _grouping.DisposeAsync(); } finally { try { await _source.DisposeAsync(); } finally { try { if (_historyOwner is not null) await _historyOwner.DisposeAsync(); } finally { _selectionLifetime.Dispose(); } } } } } }
        }
    }
}

/// <summary>L-13: what a rebuild of a private-index view applies, so the status line names it rather than calling every rebuild a query.</summary>
internal enum AnalysisRebuildChange
{
    Query,
    Measure,
    Grouping,
    Location,
    Order,
    Folder,
    Several,
}
