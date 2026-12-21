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
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;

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
        Func<DiskSpaceViewModel.RecordedResultHandoff>? runtimeHandoff = null, Func<string?>? preparedViewNotice = null,
        AnalysisSelection? reviewedMarks = null, string? tabRole = null)
    {
        AnalysisSessionAdmission.Slot? admission = reservedAdmission;
        try
        {
            Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(_closed, this);
            if (runtimeHandoff is not null && (additionalOwner is not null || runtimeAcquisition is not null))
                throw new ArgumentException("Choose either immediate or transactional runtime ownership.");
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
            string? restoreNotice = preparedViewNotice?.Invoke(); ulong scope = 0, offset = 0; int skipped = 0;
            if (saved is not null)
            {
                AnalysisSavedCatalog.ValidateView(saved); metric = saved.Metric;
                string? root = saved.Root;
                if (root is not null && !retained.Descriptor.Roots.Any(r => r.Id == root))
                { root = null; restoreNotice = "The saved location is absent. Showing all captured locations."; }
                filter = new(saved.Query, saved.CaseSensitive, saved.ShowUnknown, root) { RootDisplayIds = saved.RootDisplayIds, PanelFilter = saved.PanelFilter };
                if (saved.Grouping == AnalysisGroupingDimension.FolderHierarchy)
                {
                    var restored = await RestoreIndexedScopeAsync(retained, saved.Scope, linked.Token);
                    scope = restored.Scope; skipped = restored.Skipped; string? scopeNotice = restored.Notice;
                    if (scopeNotice is not null) restoreNotice = restoreNotice is null ? scopeNotice : restoreNotice + " " + scopeNotice;
                }
            }
            explorer = await AnalysisDatasetExplorer.CreateAsync(retained, metric, filter, linked.Token);
            if (saved is not null && scope != 0)
            {
                await explorer.InspectAsync(scope, maximum: 1, cancellation: linked.Token);
                if (explorer.Inspection?.Row.IsVisible != true)
                { scope = offset = 0; skipped = 0; restoreNotice = (restoreNotice is null ? "" : restoreNotice + " ") + "The saved folder is absent from the matching observations. Showing the captured top level."; }
            }
            if (skipped != 0)
            {
                AnalysisDatasetExplorer? other = null;
                try { other = await explorer.CreateScopeAsync(scope, skipped, linked.Token); }
                catch (ArgumentOutOfRangeException)
                { restoreNotice = (restoreNotice is null ? "" : restoreNotice + " ") + "The saved Other subset is absent. Showing its captured parent; no selection was restored."; }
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
                        throw new InvalidOperationException("Reviewed marks belong to another captured result or exceed its review limit.");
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
        private readonly ComboBox _metric = new() { ItemsSource = new[] { "File size", "Unique file size", "On disk — reported", "Files" }, MinWidth = 180 };
        private readonly ComboBox _chartMode = new() { ItemsSource = new[] { "Treemap", "Sunburst", "Table" }, SelectedIndex = 0 };
        private readonly ComboBox _color = AnalysisColorLegend.CreateSelector();
        private readonly AnalysisColorLegend _legend = new();
        private readonly ComboBox _sort = new() { ItemsSource = new[] { "Measure", "Files", "File size", "Name", "State" }, SelectedIndex = 0 };
        private readonly CheckBox _descending = new() { Content = "Descending", IsChecked = true };
        private readonly ComboBox _roots = new() { MinWidth = 160 };
        private readonly TextBox _query = new() { PlaceholderText = "Search within observations…", MinWidth = 200, MaxLength = AnalysisLimits.QueryBytes };
        private readonly CheckBox _case = new() { Content = "Case sensitive" }, _unknown = new() { Content = "Inspect uncertain query results" };
        private readonly TextBlock _status = ReadingLabel("Secondary"), _summary = MeasureLabel(), _range = new(), _inspectorStatus = ReadingLabel("Accent");
        /// <summary>M-25: the coverage chip of the reading; messages go to the status line (<see cref="_status"/>) below the view.</summary>
        private readonly TextBlock _coverageLine = ReadingLabel("Secondary");
        private readonly TextBlock _readingScope = ReadingLabel("Secondary"), _readingDetails = ReadingLabel("Secondary");
        private readonly ReadingStatus _readingStatus;
        private string _plainSummary = "";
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
        public bool HasTemporaryWork => _persistenceBusy || _runtimeRescanCancel is not null || _selection.Marks.Count != 0 || _selection.Basket.Count != 0 ||
            !_revisionSaved && _source.Descriptor.Origin == AnalysisOrigin.LiveSession && _source.Descriptor.Persistence == AnalysisPersistence.Temporary;
        public bool IsComparison => false;
        public (string Scope, string? Kind) TabScope => (TabScopeName(_source.Descriptor.Roots), OriginRole(_source.Descriptor.Origin));
        public bool ShowsLocations(IReadOnlyList<string> roots) => _source.Descriptor.Origin == AnalysisOrigin.LiveSession &&
            DiskSpaceViewModel.SameLocations(_source.Descriptor.Roots, roots);
        public bool HoldsResults => true;
        public IEnumerable<Control?> EscapeTargets => [_treemap, _sunburst, _list];
        public bool IsQuery(TextBox box) => ReferenceEquals(box, _query);

        internal IndexedSessionView(DiskSpaceWindow window, AnalysisDatasetLease source, AnalysisDatasetExplorer explorer, AnalysisFilterRequest filter,
            AnalysisSessionAdmission.Slot admission, AnalysisSavedView? saved = null, string? restoreNotice = null,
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
                _chartMode.SelectedIndex = saved.Chart == "Sunburst" ? 1 : saved.Chart == "Table" ? 2 : 0;
                _color.SelectedIndex = (int)saved.ColorDimension;
                _group.SelectedIndex = (int)saved.Grouping;
            }
            else if (window.Width < 640) _chartMode.SelectedIndex = 2;
            _roots.ItemsSource = new[] { "All captured locations" }.Concat(source.Descriptor.Roots.Select(root => AnalysisNames.Display(root.Label, 120) + " [" + AnalysisNames.Display(filter.RootDisplayIds?.GetValueOrDefault(root.Id) ?? root.Id, 64) + "]")).ToArray();
            _roots.SelectedIndex = filter.RootId is null ? 0 : 1 + Array.FindIndex(source.Descriptor.Roots.ToArray(), root => root.Id == filter.RootId);
            AutomationProperties.SetName(_query, "Filter indexed observations"); AutomationProperties.SetName(_metric, "Indexed metric");
            AutomationProperties.SetName(_roots, "Indexed captured location"); AutomationProperties.SetName(_sort, "Indexed table order");
            AutomationProperties.SetName(_descending, "Indexed descending table order");
            AutomationProperties.SetName(_chartMode, "Indexed chart mode"); AutomationProperties.SetAutomationId(_status, "Indexed analysis status");
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            AutomationProperties.SetName(_details, "Captured metadata inspector"); AutomationProperties.SetLiveSetting(_inspectorStatus, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(_inspectorStatus, "Indexed inspector status");
            var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            // L-07: the table is ordered from its column headers, as in the memory view; the order's state stays in these two
            // controls, which are not shown.
            _sort.IsVisible = _descending.IsVisible = false;
            toolbar.Children.Add(_metric); toolbar.Children.Add(_group); toolbar.Children.Add(_chartMode); toolbar.Children.Add(_color); toolbar.Children.Add(_sort); toolbar.Children.Add(_descending); toolbar.Children.Add(_roots);
            AutomationProperties.SetName(_group, "Indexed grouping");
            var filters = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            filters.Children.Add(_query); filters.Children.Add(_draftMarker); filters.Children.Add(_draftError); filters.Children.Add(_case); filters.Children.Add(_unknown);
            // Review round 2, nit b: the live region is named by its text, the reason, so the reason is what it announces.
            AutomationProperties.SetAutomationId(_draftError, "IndexedQueryError"); AutomationProperties.SetLiveSetting(_draftError, AutomationLiveSetting.Polite);
            filters.Children.Add(ActionButton("Apply filter", ApplyDraft, "Apply this query to the captured observations."));
            filters.Children.Add(ActionButton("Clear filter", () => { _query.Text = ""; _unknown.IsChecked = false; _panelFilter = null; ApplyDraft(); }, "Clear the query, panel display filter and uncertain-results cohort."));
            // M-24: Enter applies the query, as the case and uncertain-results options do; other changes keep the applied one.
            _query.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { ApplyDraft(); e.Handled = true; } },
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _query.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) RefreshDraftMarker(); };
            _case.IsCheckedChanged += (_, _) => { if (!_publishing) ApplyDraft(); };
            _unknown.IsCheckedChanged += (_, _) => { if (!_publishing) ApplyDraft(); };
            ToolTip.SetTip(_draftMarker, "The query in the box is not applied yet. Press Enter or Apply filter to apply it; other changes keep the applied query.");
            var navigation = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            var actions = new AnalysisActions();
            actions.Commands.Children.Add(ActionButton("Copy summary", () => _ = CopyCapturedTextAsync($"{_plainSummary}\n{_coverageLine.Text}\n{_coverageDetail}", "the summary"),
                "Copy the displayed totals and coverage as text."));
            actions.Commands.Children.Add(window.ResourceLimitsButton(services?.Paths.AnalysisScratchDirectory, () => _source.ScratchReservedBytes));
            _volumeCapacityRibbon = window.VolumeCapacityRibbon(() => CurrentCapacity, () => _source.Descriptor.Roots,
                FullVolumeAllocation, CurrentAnalysisCapacityContext);
            AddIndexedPersistenceControls(navigation, actions.Commands);
            AddRuntimeRescanControls(navigation);
            AddRecipeControls(actions.Commands);
            _back = ActionButton("Back", () => _ = HistoryAsync(false), "Return to the preceding analysis scope.");
            _forward = ActionButton("Forward", () => _ = HistoryAsync(true), "Return to the next analysis scope.");
            // L-07: Up, as in the memory view (and Bksp Up in the terminal).
            _parent = ActionButton("Up", () => _ = ParentAsync(), "Explore the preceding group level or captured parent directory.");
            navigation.Children.Add(_back); navigation.Children.Add(_forward); navigation.Children.Add(_parent);
            navigation.Children.Add(ActionButton("Inspect selection", () => { _details.BringIntoView(); _details.Focus(); }, "Read and copy captured metadata with the keyboard."));
            navigation.Children.Add(window.CoverageDetails(() => string.Join("\n", new[] { _coverageLine.Text, _coverageDetail,
                _runtimeAcquisition?.ReadRuntimeChangeHints() }.Where(part => !string.IsNullOrEmpty(part))), unreadAsync: UnreadItemsListAsync));
            string provenance = source.Descriptor.Origin == AnalysisOrigin.ImportedInventory
                ? "Offline imported observations · unverified. Recorded locations are not connected."
                : "Captured observations.";
            if (source.Descriptor.Taint.HasFlag(AnalysisTaint.PrivilegedDerived)) provenance += " Privileged-derived metadata.";
            provenance += " File metadata can be sensitive.";
            var provenanceLabel = new TextBlock { Text = provenance, TextWrapping = TextWrapping.Wrap,
                [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FcTextMuted") };
            AutomationProperties.SetName(provenanceLabel, "Analysis provenance: " + provenance);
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
            _previous = ActionButton("Previous entries", () => _ = PreviousPageAsync(), "Show the preceding page of captured entries.");
            _next = ActionButton("Next entries", () => _ = NextPageAsync(), "Show the next page of captured entries.");
            pageBar.Children.Add(_previous); pageBar.Children.Add(_next); pageBar.Children.Add(_range); _main.Children.Add(pageBar);
            AutomationProperties.SetName(_list, "Indexed analysis entries");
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
            _exploreFolder = ActionButton("Explore selected folder", () => { if (_list.SelectedItem is AnalysisHierarchyRow { Path.Kind: AnalysisKind.Directory } row) _ = NavigateAsync(row.Path.Id); }, "Open the selected folder within this analysis.");
            _main.Children.Add(_exploreFolder);
            _exploreGroup = ActionButton("Explore selected group", ExploreGroup, "Open the captured members of the selected accounting group.");
            _main.Children.Add(_exploreGroup);
            var inspectorHeading = SectionLabel("Selection inspector");
            // M-03: the safety qualifier is the heading's tooltip, not a line under every entry.
            ToolTip.SetTip(inspectorHeading, "Recorded observations, not live files: acting on an entry first reviews its current state.");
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
            _copyInspectorDetails = ActionButton("Copy details", () => _ = CopyCapturedTextAsync(_inspectionReading.IsVisible
                ? _inspectionReading.PlainText.TrimEnd() + "\n\n" + _details.Text : _details.Text, "the details"), "Copy the information shown in the inspector.");
            _inspector.Children.Add(_copyInspectorDetails);
            SetClipboardInspection(null);
            var evidence = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            string[] captions = ["First aliases", "More aliases", "First facts", "More facts", "First issues", "More issues"];
            for (int index = 0; index < captions.Length; index++)
            {
                int action = index; _evidence[index] = ActionButton(captions[index], () => _ = EvidenceAsync(action), "Page captured inspector evidence; totals may exceed the displayed page."); evidence.Children.Add(_evidence[index]);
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
            _metric.SelectionChanged += (_, _) => { if (!_publishing) _ = RebuildAsync(change: RebuildChange.Measure); };
            _group.SelectionChanged += (_, _) => { if (!_publishing) _ = RebuildAsync(change: RebuildChange.Grouping); };
            _roots.SelectionChanged += (_, _) => { if (!_publishing) { _rootId = _roots.SelectedIndex > 0 ? _source.Descriptor.Roots[_roots.SelectedIndex - 1].Id : null; _ = RebuildAsync(change: RebuildChange.Location); } };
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
            if (restoreNotice is not null) _status.Text += " " + restoreNotice;
        }
        private void UpdateIndexedReading(string scope, string amount, string facts, NamespaceCoverage coverage,
            AnalysisFreshness freshness, bool uncertainMatches)
        {
            _readingScope.Text = AnalysisNames.Display(scope, 120);
            // L-14: a scope cut at 120 characters is whole in its tooltip and accessible name.
            string fullScope = AnalysisNames.Display(scope);
            ToolTip.SetTip(_readingScope, fullScope.Length == 0 ? null : new RichTip(_readingScope.Text, detail: fullScope));
            AutomationProperties.SetName(_readingScope, fullScope.Length == 0 ? null : "Scope: " + fullScope);
            _summary.Text = KeepMeasurementUnits(amount);
            ShowReadingLabel(_readingDetails, KeepMeasurementUnits(facts));
            _plainSummary = _readingScope.Text + "\n" + amount + " · " + facts;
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
            var viewport = AnalysisControlsViewport(this, "Indexed analysis page");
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
                foreach (var button in _evidence) Offer(button, "The selected entry's details are being read.");
                _inspectorStatus.Text = "Captured accounting bucket.";
                _details.Text = "This accounting group is not a filesystem entry. Explore its parent in the table to inspect the captured file paths.";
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
            foreach (var button in _evidence) Offer(button, "The selected entry's details are being read.");
            _inspectorStatus.Text = "Other small items — captured accounting subset.";
            _details.Text = "This bucket summarizes captured items and is not a file path. Press Enter or double-click to explore its exact subset.";
            RefreshSelection(); UpdateCharts();
        }
        /// <summary>L-13: what a rebuild applies, so the status line names it rather than calling every rebuild a query.</summary>
        private enum RebuildChange { Query, Measure, Grouping, Location, Order, Folder, Several }
        /// <summary>The change waiting for the next build, and the one being built now (a request meanwhile redoes both).</summary>
        private RebuildChange? _rebuildChange, _rebuildInFlight;
        /// <summary>The progress message the build loop showed last, which publication then clears.</summary>
        private string? _rebuildStatus;
        private Task RebuildAsync(CapturedFolderRequest? capturedFolder = null, RebuildChange change = RebuildChange.Query)
        {
            CancelIndexedPathRequest();
            _persistenceNotice = null;
            if (_disposed || _actualWork.HasUnconfirmedClose) return Task.CompletedTask; _again = true; _buildCancel?.Cancel();
            _requestedFolder = capturedFolder;
            if (capturedFolder is not null) change = RebuildChange.Folder;
            // A build that runs now is canceled and done again with this change too.
            var pending = _rebuildChange ?? (_building ? _rebuildInFlight : null);
            _rebuildChange = pending is { } earlier && earlier != change ? RebuildChange.Several : change;
            return _building ? _buildTask : _buildTask = BuildLoopAsync();
        }
        /// <summary>L-13: the status while a rebuild applies <paramref name="change"/>, and once it waits for an interaction to end.</summary>
        private (string Applying, string Ready) RebuildMessages(RebuildChange change) => change switch
        {
            RebuildChange.Measure => ($"Measuring by {_metric.SelectionBoxItem as string ?? "the chosen measure"}…", "Measure ready. Finish the current interaction to display it."),
            RebuildChange.Grouping => (_group.SelectedIndex <= 0 ? "Showing the captured folders…" : $"Grouping by {(_group.SelectionBoxItem as string ?? "the chosen grouping").ToLowerInvariant()}…",
                "Grouping ready. Finish the current interaction to display it."),
            RebuildChange.Location => (_roots.SelectedIndex <= 0 ? "Showing all captured locations…" : $"Showing {_roots.SelectionBoxItem as string ?? "the chosen location"}…",
                "Location ready. Finish the current interaction to display it."),
            RebuildChange.Order => ("Ordering the table…", "Order ready. Finish the current interaction to display it."),
            RebuildChange.Folder => ("Opening the entry in its captured folder…", "Captured folder ready. Finish the current interaction to display it."),
            RebuildChange.Several => ("Applying the changes to captured observations…", "Changes ready. Finish the current interaction to display them."),
            _ => ("Applying the query to captured observations…", "Query ready. Finish the current interaction to display it."),
        };
        private void OrderChanged()
        {
            RefreshIndexedSortHeaders();
            if (_publishing) return;
            _pageOffsets.Clear();
            // A pending query may already own a complete page waiting for a captured gesture.
            // Rebuild that pending request too; an order change must not publish its older page.
            if (_building) _ = RebuildAsync(change: RebuildChange.Order); else _ = NavigateAsync(_scope, record: false);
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
                    _rebuildInFlight = _rebuildChange ?? RebuildChange.Query; _rebuildChange = null;
                    var (applying, ready) = RebuildMessages(_rebuildInFlight.Value);
                    _status.Text = _rebuildStatus = applying;
                    try
                    {
                        var capturedFolder = _requestedFolder; requested = _requestedFilter;
                        var metric = capturedFolder?.Metric ?? (AnalysisMetric)Math.Max(0, _metric.SelectedIndex);
                        // M-24: only Apply, Enter and the query options apply the typed query; other rebuilds keep the applied one.
                        var request = capturedFolder?.Filter ?? (_requestedFilter ?? AppliedFilter()) with { RootId = _rootId };
                        var dimension = capturedFolder is null ? (AnalysisGroupingDimension)Math.Max(0, _group.SelectedIndex) : AnalysisGroupingDimension.FolderHierarchy;
                        ulong initialScope = 0, initialOffset = 0, initialFocus = 0; string? navigationNotice = null;
                        GroupPage? nextPage = null;
                        if (dimension == AnalysisGroupingDimension.FolderHierarchy)
                        {
                            next = await AnalysisDatasetExplorer.CreateAsync(_source, metric, request, cancel.Token);
                            if (capturedFolder is not null)
                            {
                                if (capturedFolder.Identity != _source.Descriptor.Identity) throw new InvalidOperationException("This entry belongs to another captured revision.");
                                AnalysisPathMetadata? path = null;
                                try { path = await _source.ReadPathAsync(capturedFolder.Path, cancel.Token); }
                                catch (ArgumentOutOfRangeException) { navigationNotice = "The selected entry is absent from this captured revision. Showing the captured top level."; }
                                if (path is not null)
                                {
                                    await next.InspectAsync(path.Id, maximum: 1, cancellation: cancel.Token);
                                    if (next.Inspection?.Row.IsVisible != true)
                                    {
                                        await next.DisposeAsync(); next = null; request = new("");
                                        next = await AnalysisDatasetExplorer.CreateAsync(_source, metric, request, cancel.Token);
                                        navigationNotice = "Cleared the display filters to show this captured entry. No live location was opened.";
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
                        if (_interacting) _status.Text = _rebuildStatus = ready;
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
                                _status.Text = navigationNotice ?? "Showing the entry in its captured folder. No live location was opened.";
                                if (retainedDraft) _status.Text += " A newer filter draft is retained; use Apply filter to display it.";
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
                            _status.Text = "The previous view remains displayed. " + AnalysisNames.Display(error.Message, 500);
                            // Review round 1, #5: the view still shows the query it showed; later rebuilds keep that one rather
                            // than the query that failed, the typed one is marked not applied, and a query error says why.
                            if (requested is not null && ReferenceEquals(_requestedFilter, requested))
                            {
                                _requestedFilter = _grouping?.Filter?.Request ?? _explorer.Filter?.Request;
                                if (error is FormatException or OverflowException or ArgumentException) _failedQuery = (requested, AnalysisNames.Display(error.Message, 240));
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
            _status.Text = "Loading captured entries…";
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
                if (!_disposed && version == _navigation) _status.Text = (published ? "The scope is displayed, but the previous captured view did not close successfully. " : "The previous view remains displayed. ") + AnalysisNames.Display(error.Message, 500);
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
        /// <param name="unknown">
        /// Review round 3, L3: whether the measure's own amount is partly unknown, as the memory view's <c>item.Unknown</c>
        /// says it: missing values of the measure, identity-unverified bytes for unique size, unmeasured evidence or an
        /// incomplete namespace. Then, as when some file sizes are unknown, the reading says "some sizes unknown".
        /// </param>
        private static (string Amount, string Facts) PlainReading(AnalysisTotals totals, AnalysisLogicalTotals logical, AnalysisMetric metric, string paths, bool unknown)
        {
            static string Count(ulong count, string one, string many) => count.ToString("N0", CultureInfo.CurrentCulture) + " " + (count == 1 ? one : many);
            UInt128 area = AnalysisGroupedChart.Area(totals, metric);
            bool none = area == 0 && (totals.Missing.Count != 0 || metric == AnalysisMetric.UniqueFileSize && totals.IdentityUnverified != 0);
            string amount = !totals.CompatibleBasis ? "No combined size on disk: the locations measure allocation differently"
                : none ? metric == AnalysisMetric.Files ? "File count unknown" : "Size unknown"
                : metric == AnalysisMetric.Files ? Count((ulong)area, "file", "files")
                : DiskSpaceViewModel.Bytes(area) + " " + DiskSpaceViewModel.MeasureNoun(metric);
            var facts = new List<string>();
            if (metric != AnalysisMetric.Files) facts.Add(paths == "files" ? Count(logical.Files, "file", "files") : Count(logical.Files, "reference path", "reference paths"));
            if (metric != AnalysisMetric.FileSize) facts.Add(DiskSpaceViewModel.Bytes(logical.KnownBytes) + " " + DiskSpaceViewModel.MeasureNoun(AnalysisMetric.FileSize));
            if (!none && (unknown || logical.UnknownFiles > 0)) facts.Add("some sizes unknown");
            return (amount, string.Join(" · ", facts));
        }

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
            var (scopeAmount, facts) = PlainReading(totals, logical, explorer.Metric, "files", unknown);
            if (totals.IdentityUnverified > 0) facts += " · " + DiskSpaceViewModel.IdentityNote(totals.IdentityUnverified, explorer.Metric);
            string scope = page.Scope?.Path.Name ?? (explorer.Descriptor.Roots.Length == 1 ? explorer.Descriptor.Roots[0].Label : "All locations");
            UpdateIndexedReading(page.GeometrySkipped != 0 ? "Other small items · " + scope : scope,
                scopeAmount, facts, explorer.Descriptor.Coverage, explorer.Descriptor.Freshness, explorer.Filter?.Request.UnknownOnly == true);
            ulong missing = totals.Missing.Values.Aggregate(0UL, (sum, count) => checked(sum + count));
            if (_status.Text == "Loading captured entries…" || _status.Text == _rebuildStatus) _status.Text = "";
            _coverageLine.Text = CoverageHeadline(explorer.Descriptor.Coverage, explorer.Descriptor.Freshness) + ".";
            if (explorer.Filter is { } applied) _coverageLine.Text += $" {applied.DefinitePaths:N0} definite matches; {applied.UnknownPaths:N0} uncertain results.";
            _coverageDetail = $"Missing measurements: {missing:N0}." +
                (explorer.Chart?.DetailLimited == true ? " Small chart items are summarized; use the table for every entry." : "") +
                " This result uses a private index of captured metadata.";
            if (explorer.Filter?.Request.UnknownOnly == true) _coverageLine.Text += " Showing uncertain filter results.";
            if (explorer.Filter?.Request.PanelFilter is not null) _coverageLine.Text += " Panel filter applied to results.";
            int folderRules = AnalysisFolderExclusions.RuleCount(explorer.Descriptor.Policy);
            if (folderRules != 0) _coverageLine.Text += $" Folder exclusion rules: {folderRules:N0}. Folders skipped: {explorer.Descriptor.BoundaryTotals.GetValueOrDefault(AnalysisBoundaryKind.FolderExclusion):N0}.";
            _range.Text = page.Children.Total == 0 ? "No entries" : $"Entries {page.Children.Offset + 1:N0}–{page.Children.NextOffset:N0} of {page.Children.Total:N0}";
            _range.Text += " · " + (page.Sort switch { AnalysisHierarchySort.FileSize => "File size", AnalysisHierarchySort.Files => "Files", AnalysisHierarchySort.Name => "Name", AnalysisHierarchySort.MetadataState => "State", _ => DiskSpaceViewModel.MeasureHeading(explorer.Metric) }) +
                (page.Descending ? " · Descending" : " · Ascending");
            _breadcrumbs.Children.Clear(); _breadcrumbs.Children.Add(ActionButton("All locations", () => _ = NavigateAsync(0, geometrySkipped: 0), "Explore captured locations."));
            if (!page.AncestorsComplete) _breadcrumbs.Children.Add(new TextBlock { Text = "…" });
            foreach (var path in page.Ancestors.AddRange(page.Scope is null ? [] : new[] { page.Scope.Path }))
            { ulong id = path.Id; _breadcrumbs.Children.Add(ActionButton(AnalysisNames.DisplayName(path, 80), () => _ = NavigateAsync(id, geometrySkipped: 0), "Explore this captured directory.")); }
            if (page.GeometrySkipped != 0)
            {
                _breadcrumbs.Children.Add(new TextBlock { Text = "Other small items", TextWrapping = TextWrapping.Wrap });
                _coverageLine.Text = "Exact Other subset. " + _coverageLine.Text;
                _range.Text += " · exact geometry subset";
            }
            AppendPersistenceNotice();
            _details.Text = "Choose a table entry or chart item to inspect its captured metadata. Related evidence is paged.";
            _inspectorStatus.Text = "No entry selected.";
            _buckets.Children.Clear();
            foreach (var bucket in page.Buckets)
            {
                var bucketItem = AnalysisIndexedChart.Bucket(bucket, explorer.Metric);
                string title = bucket.Kind == AnalysisHierarchyBucketKind.SharedFiles ? "Shared hard-linked files" : "Directory allocation";
                string amount = DiskSpaceViewModel.ValueText(bucketItem, explorer.Metric);
                var button = ActionButton(BucketCaption(title, amount, bucketItem), () =>
                {
                    ++_inspection; _focus = 0; _chartFocusKey = null; foreach (var control in _evidence) Offer(control, "The selected entry's details are being read.");
                    SetClipboardInspection(null);
                    _details.Text = title + "\n" + DiskSpaceViewModel.InspectorMeasurements(bucketItem, explorer.Metric) + "\n\n" +
                        (bucket.Kind == AnalysisHierarchyBucketKind.SharedFiles
                            ? "The matching paths remain available in the table."
                            : "Directory metadata allocation is separate from file contents and file-path counts.") +
                        "\n\n" + DiskSpaceViewModel.InspectorExactMeasurements(bucketItem, explorer.Metric) +
                        $"\n{bucket.Totals.IdentityUnverified} identity-unverified path bytes; {bucket.Objects:N0} observed objects; {bucket.ObservedAliases:N0} observed aliases; {bucket.Charges:N0} charges. This accounting bucket is not a file path." +
                        (bucket.Totals.Missing.Count == 0 ? "" : " Missing: " + DiskSpaceViewModel.MissingLabel(bucket.Totals.Missing) + ".");
                    UpdateCharts();
                }, "Inspect this non-file accounting bucket and its exact measurements.");
                AutomationProperties.SetName(button, "Inspect " + title); _buckets.Children.Add(button);
            }
            foreach (var button in _evidence) Offer(button, "The selected entry's details are being read.");
            UpdateCharts(); Buttons();
            if (_focus != 0) _ = InspectAsync(_focus);
        }
        private void Buttons()
        {
            RefreshIndexedPersistence();
            RefreshSelection();
            if (_grouping is not null) { GroupButtons(); return; }
            // M-16: the paging and history commands say why they are unavailable.
            Offer(_previous, _offset > 0 ? null : "This is the first page of entries."); Offer(_next, _shownPage?.Children.HasMore == true ? null : "This is the last page of entries.");
            _parent.IsEnabled = _parent.IsVisible = _scope != 0 || _explorer.GeometrySkipped != 0;
            Offer(_back, _past.Count > 0 ? null : "There is no earlier scope to return to."); Offer(_forward, _future.Count > 0 ? null : "There is no later scope to return to.");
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
            foreach (var button in _evidence) Offer(button, "The selected entry's details are being read.");
            _inspectorStatus.Text = "Loading captured metadata…";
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
                var text = new System.Text.StringBuilder();
                bool basketOnly = _basketInspection == path;
                if (!basketOnly)
                    _inspectionReading.Show(item, metric, item.IncludedByPolicy ? "" : "Excluded by policy", AnalysisNames.DisplayName(detail.Row.Path, 256));
                var boundary = detail.Issues.Rows.Select(issue => DiskSpaceViewModel.DescribeBoundary(issue.Code))
                    .FirstOrDefault(description => description is not null);
                if (boundary is not null) text.AppendLine(boundary);
                if (HasMacPackageName(item, explorer.Descriptor.Policy, detail.Row.Path.Name)) text.AppendLine(MacPackageContents(explorer.Descriptor.Policy));
                text.AppendLine((detail.AncestorsComplete ? "" : "… / ") + string.Join(" / ", detail.Ancestors.Select(p => AnalysisNames.DisplayName(p, 128)).Append(AnalysisNames.DisplayName(detail.Row.Path, 256))));
                if (basketOnly)
                {
                    string length = detail.Object is { LogicalLength: { IsKnown: true } measured } ? measured.Value!.Value.ToString(CultureInfo.InvariantCulture) + " bytes"
                        : detail.Object is { } recorded ? DiskSpaceViewModel.MeasurementLabel(recorded.LogicalLength.State) : "Unknown";
                    text.AppendLine("Captured file size: " + (detail.Row.Path.Kind != AnalysisKind.File ? "Not a file" : length));
                    text.AppendLine("Captured " + _referenceInspectionLabel + " entry. Its metadata is independent of the current query; no amount assigned by the current group is shown.");
                }
                else
                {
                    text.AppendLine(DiskSpaceViewModel.InspectorExactMeasurements(item, metric));
                    if (item.IsFilterContext && DiskSpaceViewModel.EntryExplanation(item) is { } explanation)
                        text.AppendLine(explanation);
                    if (_grouping is not null) text.AppendLine(DiskSpaceViewModel.MeasureHeading(metric) + " is the amount assigned to this entry in the displayed accounting group. File size describes the captured path; shared charges are shown once in their accounting group.");
                }
                text.AppendLine($"Metadata: {DiskSpaceViewModel.MetadataLabel(item.MetadataState)}; from {DiskSpaceViewModel.OriginLabel(explorer.Descriptor.Origin)}; coverage: {DiskSpaceViewModel.CoverageLabel(explorer.Descriptor.Coverage)}; observed revision: {explorer.Descriptor.Identity.Revision}.");
                text.AppendLine("Name encoding: " + detail.Row.Path.NameEncoding + "; captured path ID: " + path);
                if (!detail.Row.Path.RawName.IsDefaultOrEmpty) text.AppendLine("Raw name bytes: " + Convert.ToHexString(detail.Row.Path.RawName.AsSpan(0, Math.Min(256, detail.Row.Path.RawName.Length))) + (detail.Row.Path.RawName.Length > 256 ? "…" : ""));
                text.AppendLine($"Aliases {detail.Aliases.Offset:N0}–{detail.Aliases.NextOffset:N0} of {detail.Aliases.Total:N0}:");
                foreach (var entry in detail.Aliases.Rows) text.AppendLine($"  {entry.Id}: {AnalysisNames.DisplayName(entry, 128)} (parent {entry.ParentId})");
                text.AppendLine($"Storage facts {detail.Facts.Offset:N0}–{detail.Facts.NextOffset:N0} of {detail.Facts.Total:N0}:");
                foreach (var entry in detail.Facts.Rows) text.AppendLine("  " + AnalysisNames.Display(entry.ComponentId, 64) + ": " + (entry.Measurement.IsKnown ? entry.Measurement.Value!.Value.ToString(CultureInfo.InvariantCulture) + " bytes" : DiskSpaceViewModel.MeasurementLabel(entry.Measurement.State)) + " · " + AnalysisNames.Display(entry.Method, 128) + " · basis " + AnalysisNames.Display(entry.BasisId, 128));
                text.AppendLine($"Issues {detail.Issues.Offset:N0}–{detail.Issues.NextOffset:N0} of {detail.Issues.Total:N0}:");
                foreach (var entry in detail.Issues.Rows) text.AppendLine("  " + DiskSpaceViewModel.MeasurementLabel(entry.State) + ": " + AnalysisNames.Display(entry.Code, 256));
                _details.Text = text.ToString(); _inspectorStatus.Text = "Captured metadata ready for " + AnalysisNames.DisplayName(detail.Row.Path, 80) + ".";
                _inspectionReading.IsVisible = !basketOnly;
                // M-16: the evidence pages say why they cannot move.
                Offer(_evidence[0], alias > 0 ? null : "The first aliases are shown."); Offer(_evidence[1], detail.Aliases.HasMore ? null : "All aliases are shown.");
                Offer(_evidence[2], fact > 0 ? null : "The first storage facts are shown."); Offer(_evidence[3], detail.Facts.HasMore ? null : "All storage facts are shown."); Offer(_evidence[4], issue > 0 ? null : "The first issues are shown."); Offer(_evidence[5], detail.Issues.HasMore ? null : "All issues are shown.");
                UpdateCharts();
            }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed && version == _inspection) { _inspectorStatus.Text = "Inspector unavailable."; _details.Text = AnalysisNames.Display(error.Message, 500); } }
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
