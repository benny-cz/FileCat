using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;

namespace FileCat.App.Views;

/// <summary>The modeless analysis host. Main-panel navigation never supplies operation targets here.</summary>
public sealed partial class DiskSpaceWindow : Window
{
    private readonly TabControl _tabs = new();
    private readonly List<TabItem> _items = [];
    private readonly List<IAnalysisSessionView> _sessions = [];
    private readonly CancellationTokenSource _indexedLifetime = new();
    private int _pendingIndexed;
    private bool _closed;
    private TaskCompletionSource _indexedIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<Task> _indexedClosures = [];
    private Exception? _indexedCloseError;
    private readonly AnalysisSessionAdmission _admissionPool;
    internal async Task WaitForIndexedCloseAsync()
    {
        while (_pendingIndexed != 0 || _indexedClosures.Count != 0)
        {
            var tasks = _indexedClosures.ToList(); if (_pendingIndexed != 0) tasks.Add(_indexedIdle.Task);
            try { await Task.WhenAll(tasks); } catch { /* The observer records the first close failure. */ }
            await Task.Yield();
        }
        if (_indexedCloseError is not null) throw new IOException("An analysis owner could not close.", _indexedCloseError);
    }
    private void TrackIndexedClose(Task actualClose, AnalysisSessionAdmission.Slot admission)
    {
        Task close = admission.CloseAfterAsync(actualClose);
        _indexedClosures.Add(close); _ = ObserveAsync();
        async Task ObserveAsync()
        {
            try { await close; }
            catch (Exception error) { RecordIndexedCloseFailure(error); }
            finally { _indexedClosures.Remove(close); if (!_closed) RefreshIndexedCloseNotice(); }
        }
    }
    private void RecordIndexedCloseFailure(Exception error)
    {
        _indexedCloseError ??= error;
        if (!_closed) { _notice.Text = AnalysisSessionAdmission.FailedCloseMessage; _notice.IsVisible = true; }
    }
    private void RefreshIndexedCloseNotice()
    {
        _notice.IsVisible = _indexedCloseError is not null || _admissionPool.HasFailedClose;
        if (_notice.IsVisible) _notice.Text = AnalysisSessionAdmission.FailedCloseMessage;
        foreach (var session in _sessions.OfType<SessionView>()) session.RefreshRescanAvailability();
        foreach (var session in _sessions.OfType<IndexedSessionView>()) session.RefreshRuntimeRescanControls();
    }
    private void AdmissionChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) RefreshIndexedCloseNotice(); });
    private readonly Panel _overlay = new() { IsVisible = false };
    private readonly OverlayDialogService _dialogs;
    private readonly Action? _newAnalysis;
    private readonly Func<Keymap> _keymap;
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private bool _forceClose, _askingClose;
    private long _nextTabNumber;
    public int SessionCount => _sessions.Count;
    internal bool CanAddSession => !_closed && _admissionPool.HasCapacity;
    internal bool HasSessions => _sessions.Count > 0;
    internal bool HasTemporaryWork => _sessions.Any(session => session.HasTemporaryWork);
    internal void SelectTemporaryWork()
    {
        int current = _tabs.SelectedIndex;
        if (current >= 0 && current < _sessions.Count && _sessions[current].HasTemporaryWork) return;
        int first = _sessions.FindIndex(session => session.HasTemporaryWork);
        if (first >= 0) _tabs.SelectedIndex = first;
    }
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DescendantFocusWindowAutomationPeer(this);
    public DiskSpaceWindow(Action? newAnalysis = null, Func<Keymap>? keymap = null) : this(newAnalysis, keymap, AnalysisSessionAdmission.Shared) { }
    internal DiskSpaceWindow(Action? newAnalysis, Func<Keymap>? keymap, AnalysisSessionAdmission admissionPool, AppServices? services = null)
    {
        _admissionPool = admissionPool;
        if (_admissionPool.HasFailedClose) { _notice.Text = AnalysisSessionAdmission.FailedCloseMessage; _notice.IsVisible = true; }
        var defaults = new Keymap(CommandRegistry.CreateDefault());
        _keymap = keymap ?? (() => defaults);
        _newAnalysis = newAnalysis; Title = "Disk space — FileCat"; Width = 1180; Height = 780; MinWidth = 360; MinHeight = 360;
        ConfigureAnalysisLayout();
        if (services is null) WindowFit.Attach(this);
        else WindowFit.RememberSize(this, new Size(Width, Height), new Size(MinWidth, MinHeight),
            () => (services.Settings.DiskUsageWidth, services.Settings.DiskUsageHeight), size =>
            {
                services.Settings.DiskUsageWidth = size.Width;
                services.Settings.DiskUsageHeight = size.Height;
                services.SaveSettings();
            });
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://FileCat/Assets/filecat.ico"))); } catch (IOException) { }
        _dialogs = new(_overlay, () => _tabs) { Sizes = services?.DialogSizes };
        AutomationProperties.SetName(_tabs, "Analysis tabs");
        // Up to eight modeless sessions must stay reachable on a narrow screen. Wrap their
        // headers instead of letting the theme's compact dialog tabs clip the later sessions.
        _tabs.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
        var header = new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Margin = new Thickness(10, 8) };
        header.Children.Add(ActionButton("New analysis", () => _newAnalysis?.Invoke(), "Choose another captured scope in a new analysis tab."));
        header.Children.Add(ActionButton("Close analysis", () => _ = CloseTabAsync(), "Close the selected analysis. Active work and review references need a preserving choice."));
        header.Children.Add(ActionButton("Continue in FileCat", Hide, "Hide this window and keep its sessions in the running FileCat instance."));
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        var windowHeader = new StackPanel { Children = { header, _notice } };
        KeepTabsInView(windowHeader);
        var dock = new DockPanel(); DockPanel.SetDock(windowHeader, Dock.Top); dock.Children.Add(windowHeader); dock.Children.Add(_tabs);
        Content = ThemeLayers.Over(new Grid { Children = { dock, _overlay } }, dock);
        ToolTipNames.Install();
        // Overlays are siblings of the tabs, so review-context bindings belong to the window route.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            int selected = _tabs.SelectedIndex;
            if (selected >= 0 && selected < _sessions.Count) _sessions[selected].HandleKeys(e);
        }, RoutingStrategies.Bubble);
        Closing += (_, e) =>
        {
            if (_forceClose || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) return;
            if (HasTemporaryWork)
            {
                e.Cancel = true;
                if (!_askingClose) _ = ConfirmCloseAsync();
            }
        };
        Closed += (_, _) => { _closed = true; _admissionPool.Changed -= AdmissionChanged; _indexedLifetime.Cancel(); _dialogs.CancelAll(); foreach (var session in _sessions) session.Dispose(); _sessions.Clear(); if (_pendingIndexed == 0) _indexedLifetime.Dispose(); };
        _admissionPool.Changed += AdmissionChanged;
    }
    public void AddSession(DiskSpaceViewModel model, IReadOnlyList<string>? roots = null)
    {
        if (_closed) throw new ObjectDisposedException(nameof(DiskSpaceWindow));
        AddReservedSession(model, roots ?? [], _admissionPool.Acquire());
    }
    private void AddReservedSession(DiskSpaceViewModel model, IReadOnlyList<string> roots, AnalysisSessionAdmission.Slot admission)
    {
        SessionView? view = null;
        try { ObjectDisposedException.ThrowIf(_closed, this); view = new SessionView(this, model, roots, admission); AddView(view); }
        catch { if (view is not null) view.Dispose(); else _ = admission.CloseAfterAsync(Task.CompletedTask); throw; }
    }
    private void AddView(IAnalysisSessionView view)
    {
        RefreshIndexedCloseNotice();
        string label = (view.IsComparison ? "Comparison " : "Analysis ") + checked(++_nextTabNumber);
        var item = new AnalysisTabItem
        {
            Header = label,
            Content = view.CreateViewport(),
            Padding = new Thickness(12, 6),
            Margin = new Thickness(0, 0, 4, 0),
            MinHeight = 32
        };
        item.Bind(FontSizeProperty, this.GetObservable(FontSizeProperty));
        AutomationProperties.SetName(item, label);
        _sessions.Add(view); _items.Add(item); _tabs.ItemsSource = _items.ToArray(); _tabs.SelectedItem = item;
    }
    private async Task ConfirmCloseAsync()
    {
        _askingClose = true;
        try
        {
            if (await _dialogs.ConfirmAsync("Close disk space?", "Stop active scans and discard temporary analyses, comparisons and unsaved review references?", "Stop and close", true, "Keep open"))
            { _forceClose = true; Close(); }
        }
        finally { _askingClose = false; }
    }
    private async Task CloseTabAsync()
    {
        int at = _tabs.SelectedIndex;
        if (at < 0 || at >= _sessions.Count) return;
        var view = _sessions[at];
        if (view.HasTemporaryWork &&
            !await _dialogs.ConfirmAsync(!view.IsComparison ? "Close analysis?" : "Close comparison?",
                !view.IsComparison ? "Stop this metadata scan and discard its temporary results and unsaved review references?" : "Discard these temporary comparison observations and display settings? Any independently saved files are unchanged.",
                !view.IsComparison ? "Stop and close" : "Discard comparison", true, "Keep open")) return;
        if (_forceClose || (at = _sessions.IndexOf(view)) < 0) return;
        view.Dispose(); _sessions.RemoveAt(at); _items.RemoveAt(at); _tabs.ItemsSource = _items.ToArray();
        RefreshIndexedCloseNotice();
        if (_items.Count > 0) _tabs.SelectedIndex = Math.Min(at, _items.Count - 1);
    }
    public void ForceClose() { _forceClose = true; Close(); }
    public void ExplainSessionLimit() { _notice.Text = _admissionPool.Refusal; _notice.IsVisible = true; }
    private static Button ActionButton(string text, Action action, string help)
    {
        var button = new Button { Content = text }; button.Click += (_, _) => action();
        ToolTip.SetTip(button, new RichTip(text, detail: help)); AutomationProperties.SetHelpText(button, help); return button;
    }
    private sealed class AnalysisTabItem : TabItem
    {
        protected override Type StyleKeyOverride => typeof(TabItem);
        protected override AutomationPeer OnCreateAutomationPeer() => OperatingSystem.IsMacOS()
            ? new MacTabPeer(this) : new TabPeer(this);
    }
    // Avalonia 12.1's native AXPress dispatches Invoke/Toggle, but its default TabItem peer
    // supplies SelectionItem only. Keep normal tab semantics and add the explicit activation.
    private class TabPeer(AnalysisTabItem owner) : ListItemAutomationPeer(owner), IInvokeProvider
    {
        public void Invoke()
        {
            if (!owner.IsEffectivelyEnabled || !owner.IsEffectivelyVisible ||
                owner.Parent is not TabControl tabs || !tabs.Items.Contains(owner)) return;
            Select(); owner.Focus();
        }
    }
    // macOS presents tabs as radio buttons and obtains their numeric value from Toggle.
    // Selecting an already selected radio tab remains selected; activation never deselects it.
    private sealed class MacTabPeer : TabPeer, IToggleProvider
    {
        private readonly AnalysisTabItem _owner;
        public MacTabPeer(AnalysisTabItem owner) : base(owner)
        {
            _owner = owner;
            owner.PropertyChanged += (_, change) =>
            {
                if (change.Property == TabItem.IsSelectedProperty)
                    RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty,
                        change.GetOldValue<bool>() ? ToggleState.On : ToggleState.Off,
                        change.GetNewValue<bool>() ? ToggleState.On : ToggleState.Off);
            };
        }
        public ToggleState ToggleState => _owner.IsSelected ? ToggleState.On : ToggleState.Off;
        public void Toggle() => Invoke();
    }
    private interface IAnalysisSessionView : IDisposable
    {
        bool HasTemporaryWork { get; }
        bool IsComparison { get; }
        ScrollViewer CreateViewport();
        void HandleKeys(KeyEventArgs args);
    }
    private sealed partial class SessionView : Grid, IAnalysisSessionView
    {
        private readonly DiskSpaceWindow _window;
        private readonly AnalysisSessionAdmission.Slot _admission;
        private readonly AnalysisViewWork _actualWork = new();
        public DiskSpaceViewModel Model { get; }
        public bool HasTemporaryWork => Model.HasTemporaryWork || _openingRecorded;
        public bool IsComparison => Model.Comparison is not null;
        private readonly StackPanel _setup = new() { Spacing = 6, Margin = new Thickness(10) };
        private readonly ScrollViewer _setupViewport;
        private readonly ScrollViewer _toolbarViewport;
        private readonly Border _viewSummary;
        private readonly Button _copyDetails;
        private readonly Button _resultResourceLimits;
        private readonly Button _volumeCapacityRibbon;
        private readonly AnalysisActions _analysisActions = new();
        private readonly WrapPanel _setupActions = new() { ItemSpacing = 7, LineSpacing = 5 };
        private readonly WrapPanel _setupOpenActions = new() { ItemSpacing = 7, LineSpacing = 5 };
        private readonly Button _coverageDetails;
        private readonly StackPanel _roots = new() { Spacing = 5 };
        private readonly List<TextBox> _rootEditors = [];
        private readonly List<Control> _dataControls = [];
        private readonly WrapPanel _basketHost = new() { ItemSpacing = 10, Margin = new Thickness(10, 5) };
        private readonly StackPanel _basketFooter = new() { Spacing = 4 };
        private readonly TextBlock _resolved = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button _start = new() { Content = "Start analysis", IsDefault = true, Classes = { "primary" } };
        private readonly ComboBox _components = new() { ItemsSource = new[] { "Standard allocation", "Detailed allocation" }, MinWidth = 250 };
        private const string UsePanelFilterLabel = "Use panel filter for display after scan";
        private const string UsePrivateIndexLabel = "Use a private index for standard analysis";
        private readonly CheckBox _usePanelFilter = new() { Content = new TextBlock { Text = UsePanelFilterLabel, TextWrapping = TextWrapping.Wrap } };
        private readonly CheckBox _usePrivateIndex = new() { Content = new TextBlock { Text = UsePrivateIndexLabel, TextWrapping = TextWrapping.Wrap } };
        private readonly TextBlock _panelFilterStatus = ReadingLabel("Secondary");
        private readonly TextBox _query = new() { PlaceholderText = "Search within observations…", MinWidth = 180, MaxLength = AnalysisLimits.QueryBytes };
        private readonly CheckBox _case = new() { Content = "Case sensitive" };
        private readonly ComboBox _metric = new() { ItemsSource = new[] { "File size", "Unique file size", "On disk — reported", "Files" }, SelectedIndex = 2, MinWidth = 155 };
        private readonly ComboBox _mode = new() { ItemsSource = new[] { "Treemap", "Sunburst", "Table" }, SelectedIndex = 0, MinWidth = 125 };
        private readonly ComboBox _color = AnalysisColorLegend.CreateSelector();
        private readonly ComboBox _group = new() { ItemsSource = Enum.GetValues<AnalysisGroupingDimension>().Select(AnalysisGroupingRules.Title).ToArray(), MinWidth = 160 };
        private readonly Button _showHierarchy;
        private readonly AnalysisColorLegend _legend = new();
        private readonly ComboBox _sort = new() { ItemsSource = new[] { "Active metric", "Name", "File size", "File paths", "Measurement state" }, MinWidth = 160 };
        private readonly ComboBox _sortDirection = new() { ItemsSource = new[] { "Descending", "Ascending" }, MinWidth = 140 };
        private readonly WrapPanel _breadcrumbs = new() { ItemSpacing = 5, LineSpacing = 4 };
        private ImmutableArray<AnalysisBreadcrumb> _shownBreadcrumbs;
        private readonly ComboBox _rootFilter = new() { MinWidth = 140, MaxWidth = 240 };
        private readonly Button _unknown = new() { Content = "Inspect uncertain results", IsVisible = false };
        private ImmutableArray<RootBinding> _shownRoots = [];
        private sealed record RootChoice(string? Id, string Label) { public override string ToString() => Label; }
        private readonly Button _pause = new() { Content = "Pause" }, _stop = new() { Content = "Stop" };
        private readonly Button _rescan = new() { Content = "Rescan all" };
        private readonly Border _rescanHelp = new() { Focusable = true };
        private readonly TextBlock _summary = MeasureLabel(), _summaryDetails = ReadingLabel("Secondary");
        private readonly TextBlock _folderBoundaryCounts = ReadingLabel("Secondary");
        private string _folderExclusionDetail = "";
        private readonly TextBlock _scope = ReadingLabel("Secondary"), _coverage = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _coverageHeadline = ReadingLabel("Secondary");
        private readonly ReadingStatus _coverageStatus;
        private readonly TextBlock _resultNotice = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap }, _error = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _basket = new() { TextWrapping = TextWrapping.Wrap };
        private readonly SelectionReading _selectionReading = new();
        private readonly TextBlock _inspectorExact = ReadingLabel("Secondary");
        private readonly Expander _measurementDetails = new() { Header = "Measurement details", IsVisible = false };
        private readonly StackPanel _inspectorPanel = new() { Spacing = 8, Margin = new Thickness(10) };
        private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single, Focusable = true };
        private readonly TreemapControl _treemap = new(); private readonly SunburstControl _sunburst = new();
        private readonly Grid _explorer = new() { RowDefinitions = new RowDefinitions("3*,Auto,2*"), ColumnDefinitions = new ColumnDefinitions("*,300"), MinHeight = 240 };
        private readonly Grid _chartHost = new(); private readonly ScrollViewer _inspectorScroll;
        private readonly Grid _table = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        private readonly RankedColumns _tableHeader = new(header: true) { Margin = new Thickness(8, 3, 24, 3) };
        private readonly Button _inspect;
        private ScrollViewer? _viewport;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private bool _updating, _disposed;
        private ImmutableArray<AnalysisTreeItem> _shownRows;
        private long _tableFocusRevision;
        public SessionView(DiskSpaceWindow window, DiskSpaceViewModel model, IReadOnlyList<string> roots, AnalysisSessionAdmission.Slot admission)
        {
            _window = window; Model = model; _admission = admission;
            _query.Text = Model.Query; _case.IsChecked = Model.CaseSensitive; _metric.SelectedIndex = (int)Model.Metric;
            _mode.SelectedIndex = Model.Chart switch { "Sunburst" => 1, "Table" => 2, _ => 0 };
            _color.SelectedIndex = (int)Model.ColorDimension;
            _group.SelectedIndex = (int)Model.Grouping;
            _sort.SelectedIndex = (int)Model.Sort; _sortDirection.SelectedIndex = Model.SortDescending ? 0 : 1;
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto");
            _setup.Children.Add(SectionLabel("Locations to scan"));
            _setup.Children.Add(_roots);
            foreach (string root in roots) AddRoot(root);
            if (_rootEditors.Count == 0) AddRoot("");
            var choose = new WrapPanel { ItemSpacing = 8, LineSpacing = 5 };
            choose.Children.Add(ActionButton("Add location", () => { if (_rootEditors.Count < AnalysisLimits.Roots) AddRoot(""); }, "Add one explicit filesystem location, up to 32."));
            choose.Children.Add(ActionButton("Choose folders…", () => _ = ChooseFoldersAsync(), "Choose source folders without changing the main panels."));
            choose.Children.Add(ActionButton("Choose files…", () => _ = ChooseFilesAsync(), "Choose explicit file paths. Hard links remain separate paths but share verified object charges."));
            _setup.Children.Add(choose);
            _components.SelectedIndex = (int)Model.Components;
            _components.SelectionChanged += (_, _) => Model.Components = (AnalysisComponentPreset)Math.Clamp(_components.SelectedIndex, 0, 1);
            AutomationProperties.SetName(_components, "Allocation components");
            ToolTip.SetTip(_components, new RichTip("Allocation components", detail: "Standard records reported file allocation. Detailed also records supported directory self-allocation. " + AnalysisComponents.UnmeasuredExplanation));
            var scratchDirectory = Model.HistoryServices?.Paths.AnalysisScratchDirectory;
            var setupLimits = window.ResourceLimitsButton(scratchDirectory, () => Model.ScratchReservedBytes);
            _setup.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Children = { _components, setupLimits } });
            if (Model.CanChooseStandardIndex)
            {
                AutomationProperties.SetName(_usePrivateIndex, UsePrivateIndexLabel);
                ToolTip.SetTip(_usePrivateIndex, new RichTip("Private scratch index", detail:
                    "Keep recorded metadata for exploration after the scan. Scratch and free-space limits apply. Secure scratch must be available."));
                _setup.Children.Add(_usePrivateIndex);
            }
            _setup.Children.Add(new TextBlock { Text = "Scans stay within each filesystem and record links as boundaries. Cloud files use local metadata.", TextWrapping = TextWrapping.Wrap });
            AddFolderExclusionSetup();
            if (Model.OfferedPanelFilter is not null)
            {
                if (Model.OfferedPanelFilter.Length == 0)
                    _setup.Children.Add(new TextBlock { Text = "This panel filter uses regular expressions or exceeds the display filter limits. Enter a display query after the scan.", TextWrapping = TextWrapping.Wrap });
                else
                {
                    var mask = AnalysisPanelFilter.Restore(Model.OfferedPanelFilter);
                    AutomationProperties.SetName(_usePanelFilter, UsePanelFilterLabel);
                    ToolTip.SetTip(_usePanelFilter, new RichTip("Panel filter", detail: AnalysisNames.Display(mask.ResolvedDescription, 240, true) +
                        ". The inventory includes everything in the scan scope."));
                    _setup.Children.Add(_usePanelFilter);
                }
            }
            AddFastNtfsSetup();
            _setup.Children.Add(_resolved);
            _setup.Children.Add(_setupOpenActions);
            _setupViewport = AnalysisControlsViewport(_setup, "Analysis setup controls");
            _setupViewport.MaxHeight = 250;
            Children.Add(_setupViewport);
            var toolbar = new StackPanel { Spacing = 6 };
            var nav = new WrapPanel { ItemSpacing = 7, LineSpacing = 5 };
            nav.Children.Add(_start);
            void DataNavigation(string title, Action action, string help)
            { var button = ActionButton(title, action, help); nav.Children.Add(button); _dataControls.Add(button); }
            DataNavigation("Back", Model.Back, "Return to the previous analysis scope.");
            DataNavigation("Forward", Model.Forward, "Return to the next analysis scope.");
            DataNavigation("Up", Model.Parent, "Inspect the parent scope without changing the captured sources.");
            nav.Children.Add(_mode); nav.Children.Add(_metric); nav.Children.Add(_group); nav.Children.Add(_color); nav.Children.Add(_pause); nav.Children.Add(_stop);
            _rescanHelp.Child = _rescan; nav.Children.Add(_rescanHelp);
            AutomationProperties.SetName(_rescanHelp, "Rescan all locations");
            _rescan.Click += async (_, _) => await RescanAllAsync();
            AddBranchRefreshControls(nav);
            AddRecipeControls(_analysisActions.Commands);
            AutomationProperties.SetName(_mode, "Chart view"); AutomationProperties.SetName(_metric, "Analysis metric");
            AutomationProperties.SetName(_group, "Analysis grouping");
            ToolTip.SetTip(_group, new RichTip("Group captured measurements", detail: "Explore by captured folders, file type, extension, modification age or location. Shared charges are counted once. Changing grouping keeps marks and the review basket."));
            _inspect = ActionButton("Inspect selection", () => _ = InspectAsync(), "Open full selection details and actions, including on a narrow screen.");
            nav.Children.Add(_inspect);
            _save = ActionButton("Save…", () => _ = SaveAsync(), "Save the displayed analysis, including all captured paths and metadata. The current display filter does not reduce the saved inventory.");
            _openSaved = ActionButton("Open saved…", () => _ = OpenSavedAsync(), "Open a named inventory from this private profile as inert observations. No source is reconnected or scanned.");
            nav.Children.Add(_save);
            _importExternal.IsVisible = Model.HistoryServices is not null;
            _importExternal.Click += async (_, _) => await ImportExternalAsync();
            ToolTip.SetTip(_importExternal, new RichTip("Import offline observations", detail: "Choose a local .fcdsa inventory or .fcdsc comparison. Imported paths never reconnect sources or authorize file actions. Large inputs must fit the applicable private scratch or comparison-memory limits."));
            _exportExternal.IsVisible = Model.HistoryServices is not null; _exportExternal.Click += async (_, _) => await ExportExternalAsync(); _analysisActions.Commands.Children.Add(_exportExternal);
            ToolTip.SetTip(_exportExternal, new RichTip("Export entire captured inventory", detail: "Choose a folder and new filename, then review sensitive paths and metadata. Display filters do not limit this inventory; existing files are preserved."));
            _exportReport.IsVisible = Model.HistoryServices is not null; _exportReport.Click += async (_, _) => await ExportReportAsync(); _analysisActions.Commands.Children.Add(_exportReport);
            ToolTip.SetTip(_exportReport, new RichTip("Export a captured report (individual analysis)", detail: "Choose Markdown, HTML, spreadsheet-safe CSV or the current PNG/SVG chart, the explicit captured scope, and whether to omit names and locations. Existing files are kept."));
            _analysisActions.Commands.Children.Add(ActionButton("Copy summary", () => _ = CopyCapturedTextAsync(($"{_scope.Text}\n{Model.ScopeSummary}\n{_coverage.Text}", "")),
                "Copy the displayed scope, totals and measurement coverage as text."));
            var history = ActionButton("History…", () => _ = ShowHistoryAsync(), "Browse, open, pin and review removal of this profile's rolling analysis history.");
            history.IsEnabled = Model.HistoryServices is not null; _analysisActions.Commands.Children.Add(history);
            _openComparison = ActionButton("Open comparison…", () => _ = OpenComparisonSavedAsync(), "Open both captured inventories and saved comparison settings from this private profile. Sources remain disconnected.");
            _compare = ActionButton("Compare…", () => _ = CompareAsync(), "Compare the entire captured revision with a saved inventory. Opening and comparison remain offline.");
            nav.Children.Add(_compare);
            _resultResourceLimits = window.ResourceLimitsButton(scratchDirectory, () => Model.ScratchReservedBytes);
            _analysisActions.Commands.Children.Add(_resultResourceLimits);
            _coverageDetails = window.CoverageDetails(() => _coverage.Text + "\n" +
                _folderExclusionDetail + "\n" + Model.Tree?.ComponentCoverageDescription);
            nav.Children.Add(_coverageDetails);
            var filters = new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Children = { _query, _case } };
            filters.Children.Add(_rootFilter); filters.Children.Add(_unknown);
            filters.Children.Add(ActionButton("Clear filter", () =>
            {
                Model.ShowUnknownFilterResults = false; _query.Text = ""; _filterTimer.Stop(); Model.Query = ""; Model.PanelFilter = null; _ = Model.RebuildAsync(true);
            }, "Remove the display query; scan boundaries remain captured."));
            filters.Children.Add(new TextBlock { Text = "Sort table", VerticalAlignment = VerticalAlignment.Center });
            filters.Children.Add(_sort); filters.Children.Add(_sortDirection);
            AutomationProperties.SetName(_sort, "Analysis table sort"); AutomationProperties.SetName(_sortDirection, "Analysis table sort direction");
            AutomationProperties.SetName(_breadcrumbs, "Analysis location breadcrumbs");
            ToolTip.SetTip(_sort, new RichTip("Sort observed table rows", detail: "Numeric sorting uses exact recorded integers. Missing numeric values follow known amounts in either direction. Partial amounts rank by their known subtotal. Charts keep their accounting order; focus and marks keep their observation identities."));
            _volumeCapacityRibbon = window.VolumeCapacityRibbon(() => Model.VolumeCapacities, () => Model.Tree?.Snapshot.Roots ?? [],
                FullVolumeAllocation, CurrentAnalysisCapacityContext);
            toolbar.Children.Add(nav); toolbar.Children.Add(_setupActions); toolbar.Children.Add(_breadcrumbs);
            toolbar.Children.Add(filters); toolbar.Children.Add(_volumeCapacityRibbon);
            toolbar.Children.Add(_analysisActions); toolbar.Children.Add(_legend); toolbar.Children.Add(_resultNotice); toolbar.Children.Add(_error);
            AddRecordedResultControls(toolbar);
            toolbar.Children.Add(_runtimeChangeHint);
            _dataControls.AddRange([_mode, _metric, _group, _color, _pause, _inspect, _save, _compare, _breadcrumbs, _summary,
                _coverageHeadline, _analysisActions, _coverageDetails, filters]);
            _toolbarViewport = AnalysisControlsViewport(toolbar);
            _coverageStatus = new ReadingStatus(_coverageHeadline);
            AutomationProperties.SetAutomationId(_scope, "AnalysisReadingScope");
            AutomationProperties.SetAutomationId(_summary, "AnalysisReadingAmount");
            AutomationProperties.SetAutomationId(_coverageHeadline, "AnalysisReadingCoverage");
            var qualifications = new WrapPanel { ItemSpacing = 9, LineSpacing = 2,
                Children = { _coverageStatus, _summaryDetails, _folderBoundaryCounts, _panelFilterStatus } };
            _viewSummary = ReadingSurface(new StackPanel { Spacing = 2, Children = { _scope, _summary, qualifications } },
                new Thickness(7, 3), new Thickness(2, 0, 0, 0), "Accent");
            var header = new StackPanel { Margin = new Thickness(10, 4), Spacing = 4, Children = { _viewSummary, _toolbarViewport } };
            Grid.SetRow(header, 1); Children.Add(header);
            _chartHost.Children.Add(_treemap); _chartHost.Children.Add(_sunburst); _explorer.Children.Add(_chartHost);
            var splitter = new GridSplitter { Height = 5, ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch };
            Grid.SetRow(splitter, 1); _explorer.Children.Add(splitter);
            _list.ItemTemplate = new FuncDataTemplate<AnalysisTreeItem>((item, _) => item is null ? new Border() : Row(item));
            _list.SelectionChanged += (_, _) => { if (!_updating && _list.SelectedItem is AnalysisTreeItem item) Model.Focus(item.Key); };
            ConfigureTableSelection();
            // ListBox (or a focused mark checkbox) consumes Enter/Space before the window's bubble
            // route. Resolve the analyzer keymap first, preserving editor and overlay guards.
            _list.AddHandler(KeyDownEvent, (_, e) =>
            {
                // A focused mark checkbox owns Space's press/release cycle. Routing its
                // keydown as well would toggle once here and again on the button's keyup.
                if (e.Key == Key.Space && _window.FocusManager?.GetFocusedElement() is CheckBox) return;
                if (e.Key is Key.Enter or Key.Space) HandleKeys(e);
            }, RoutingStrategies.Tunnel);
            _list.DoubleTapped += (_, e) => { if (e.KeyModifiers == KeyModifiers.None && _list.SelectedItem is AnalysisTreeItem item) ActivateItem(item.Key, false, true); };
            bool tablePress = false, releaseWired = false; IPointer? tablePointer = null;
            _list.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!tablePress && e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed)
                { tablePress = true; tablePointer = e.Pointer; Model.Interaction(true); }
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            void EndTablePress() { if (tablePress) { tablePress = false; tablePointer = null; Model.Interaction(false); } }
            void ReleaseTablePress(object? sender, PointerReleasedEventArgs args)
            { if (ReferenceEquals(args.Pointer, tablePointer)) EndTablePress(); }
            void DeactivateTablePress(object? sender, EventArgs args) => EndTablePress();
            // Row selection and mark checkboxes can handle release before it bubbles here.
            // Retire the view freeze after their captured action, including handled releases.
            _list.AddHandler(PointerReleasedEvent, ReleaseTablePress, RoutingStrategies.Bubble, handledEventsToo: true);
            _list.PointerCaptureLost += (_, _) => EndTablePress();
            // Chrome/layout can move the list before release. Retire only this pointer's
            // gesture at the owning window even when its release no longer visits the list.
            _list.AttachedToVisualTree += (_, _) =>
            {
                if (releaseWired) return; releaseWired = true;
                _window.AddHandler(PointerReleasedEvent, ReleaseTablePress, RoutingStrategies.Bubble, handledEventsToo: true);
                _window.Deactivated += DeactivateTablePress;
            };
            _list.DetachedFromVisualTree += (_, _) =>
            {
                if (releaseWired) { releaseWired = false; _window.RemoveHandler(PointerReleasedEvent, ReleaseTablePress); _window.Deactivated -= DeactivateTablePress; }
                EndTablePress();
            };
            string[] headings = ["Mark", "Name", "Active metric", "File size", "Files", "State"];
            for (int i = 0; i < headings.Length; i++)
            {
                var heading = ReadingLabel("Secondary", FontWeight.SemiBold);
                heading.Text = i == 0 ? "" : headings[i];
                heading.TextAlignment = i is >= 2 and <= 4 ? TextAlignment.Right : TextAlignment.Left;
                AutomationProperties.SetName(heading, headings[i]); Grid.SetColumn(heading, i); _tableHeader.Children.Add(heading);
            }
            _table.Children.Add(ReadingSurface(_tableHeader, default, new Thickness(0, 0, 0, 1)));
            Grid.SetRow(_list, 1); _table.Children.Add(_list);
            Grid.SetRow(_table, 2); _explorer.Children.Add(_table);
            var inspectorHeading = SectionLabel("Selection inspector");
            _inspectorPanel.Children.Add(inspectorHeading);
            _inspectorPanel.Children.Add(_selectionReading);
            _measurementDetails.Content = _inspectorExact;
            _inspectorPanel.Children.Add(_measurementDetails);
            _previewFile.Click += (_, _) => _ = PreviewFocusedAsync();
            _inspectorPanel.Children.Add(_previewFile);
            _revealInPanel.Click += (_, _) => _ = RevealFocusedPathAsync(FocusedRevealPath, Model.Tree?.Snapshot.Identity);
            _inspectorPanel.Children.Add(_revealInPanel);
            _bindCurrentSource.Click += (_, _) => { if (RecordedChoice() is { } choice) _ = BindRecordedSourceAsync(choice); };
            _inspectorPanel.Children.Add(_bindCurrentSource);
            _inspectorPanel.Children.Add(ActionButton("Copy path", () => _ = CopyCapturedTextAsync(Model.FocusedClipboardPath()), "Copy the selected path as literal text."));
            _copyDetails = ActionButton("Copy details", () => _ = CopyCapturedTextAsync(($"{_selectionReading.PlainText}\n\n{_inspectorExact.Text}", "")), "Copy the selection explanation and exact captured measurements.");
            _inspectorPanel.Children.Add(_copyDetails);
            _showHierarchy = ActionButton("Show in captured folder", () => _ = Model.ShowFocusedInHierarchyAsync(), "Show this observed entry in the captured folder hierarchy. This does not open or reconnect its current filesystem location.");
            _inspectorPanel.Children.Add(_showHierarchy);
            _inspectorPanel.Children.Add(ActionButton("Mark current members", Model.MarkCurrentMembers, "Capture this group's current real members. Future observations are not selected."));
            _inspectorPanel.Children.Add(ActionButton("Add to review", Model.StageSelection, "Stage inert observation references. Unsupported actions remain skipped; no files change."));
            _inspectorScroll = new ScrollViewer { Content = _inspectorPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var inspectorSurface = ReadingSurface(_inspectorScroll, default, new Thickness(1, 0, 0, 0));
            Grid.SetColumn(inspectorSurface, 1); Grid.SetRowSpan(inspectorSurface, 3); _explorer.Children.Add(inspectorSurface);
            Grid.SetRow(_explorer, 2); Children.Add(_explorer);
            _basketHost.Children.Add(_basket);
            AddMemorySelectionControls();
            var basketViewport = new ScrollViewer
            {
                Content = _basketHost,
                MaxHeight = 180,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
            };
            AutomationProperties.SetName(basketViewport, "Selection and review controls");
            _basketFooter.Children.Add(basketViewport);
            _reviewCleanup.Click += (_, _) => _ = ReviewCleanupAsync(AnalysisVerb.Recycle);
            AutomationProperties.SetHelpText(_reviewCleanup, "Review marked entries, or the focused real entry when there are no marks.");
            _reviewCleanup.HorizontalAlignment = HorizontalAlignment.Left;
            _reviewCleanup.Margin = new Thickness(10, 0, 10, 4);
            _basketFooter.Children.Add(_reviewCleanup);
            Grid.SetRow(_basketFooter, 3); Children.Add(_basketFooter); Grid.SetRow(_status, 4); _status.Margin = new Thickness(10, 3, 10, 8); Children.Add(_status);
            _start.Click += async (_, _) =>
            {
                if (_window._dialogs.IsOpen) return;
                await Model.StartAsync(_rootEditors.Select(e => e.Text ?? "").ToArray(), CaptureFolderExclusions(),
                    _usePanelFilter.IsChecked == true, _usePrivateIndex.IsChecked == true);
            };
            _pause.Click += (_, _) => Model.PauseOrResume(); _stop.Click += (_, _) => Model.Stop();
            _mode.SelectionChanged += (_, _) => { Model.Chart = _mode.SelectedIndex switch { 1 => "Sunburst", 2 => "Table", _ => "Treemap" }; Refresh(); };
            _color.SelectionChanged += (_, _) => { Model.ColorDimension = (AnalysisColorDimension)Math.Clamp(_color.SelectedIndex, 0, 2); Refresh(); };
            _group.SelectionChanged += (_, _) => { if (_updating || _group.SelectedIndex < 0) return; Model.Grouping = (AnalysisGroupingDimension)_group.SelectedIndex; _ = Model.RebuildAsync(true); };
            _metric.SelectionChanged += (_, _) => { if (_updating) return; Model.Metric = (AnalysisMetric)Math.Max(0, _metric.SelectedIndex); _ = Model.RebuildAsync(true); };
            _sort.SelectionChanged += (_, _) => { if (_updating || _sort.SelectedIndex < 0) return; Model.Sort = (AnalysisTableSort)_sort.SelectedIndex; _ = Model.RebuildAsync(true); };
            _sortDirection.SelectionChanged += (_, _) => { if (_updating || _sortDirection.SelectedIndex < 0) return; Model.SortDescending = _sortDirection.SelectedIndex == 0; _ = Model.RebuildAsync(true); };
            // TextChanged is queued, so an initial value notification can arrive after this
            // subscription and start a stale debounce. Observe actual property edits instead.
            _query.PropertyChanged += (_, change) =>
            { if (change.Property != TextBox.TextProperty || _updating) return; _filterTimer.Stop(); _filterTimer.Start(); };
            _case.IsCheckedChanged += (_, _) => { Model.CaseSensitive = _case.IsChecked == true; _ = Model.RebuildAsync(true); };
            _rootFilter.SelectionChanged += (_, _) => { if (!_updating && _rootFilter.SelectedItem is RootChoice choice) { Model.RootFilter = choice.Id; _ = Model.RebuildAsync(true); } };
            _unknown.Click += (_, _) => { Model.ShowUnknownFilterResults = !Model.ShowUnknownFilterResults; _ = Model.RebuildAsync(true); };
            ToolTip.SetTip(_rootFilter, new RichTip("Filter captured location", detail: "Choose one captured binding. Covered locations refer to their observed subtree, without scanning it twice."));
            ToolTip.SetTip(_unknown, new RichTip("Uncertain query results", detail: "Missing metadata may leave a predicate unknown. Inspect that explicit cohort separately from confirmed matches."));
            _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); Model.Query = _query.Text ?? ""; _ = Model.RebuildAsync(true); };
            foreach (var chart in new AnalysisChartControl[] { _treemap, _sunburst })
            { chart.Activated += ActivateItem; chart.InteractionChanged += Model.Interaction; chart.InteractionChanged += active => _color.IsEnabled = !active; }
            _timer.Tick += async (_, _) => { if (IsEffectivelyVisible) { await Model.RebuildAsync(); RefreshRescanAvailability(); RefreshRuntimeChangeHint(); } };
            AttachedToVisualTree += (_, _) => { _timer.Start(); _ = Model.RebuildAsync(true); };
            DetachedFromVisualTree += (_, _) => _timer.Stop();
            Model.Changed += Refresh;
            AutomationProperties.SetName(_list, "Ranked analysis entries"); AutomationProperties.SetName(_query, "Filter observations");
            AutomationProperties.SetName(_rootFilter, "Filter captured location"); AutomationProperties.SetName(_unknown, "Inspect uncertain query results");
            AutomationProperties.SetAutomationId(_status, "Analysis status"); AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) Refresh(); };
            if (Model.Comparison is { } comparison) ShowComparison(comparison);
            Refresh();
        }
        public ScrollViewer CreateViewport()
        {
            Height = 690;
            _viewport = AnalysisControlsViewport(this, "Analysis page");
            _viewport.Name = "AnalysisPageScroll";
            _viewport.LayoutUpdated += (_, _) =>
            {
                if (_disposed || _viewport is null) return;
                if (Model.Comparison is not null)
                {
                    double comparisonHeight = Math.Max(_viewport.Bounds.Height, ComparisonMinimumHeight);
                    if (double.IsFinite(comparisonHeight) && Math.Abs(Height - comparisonHeight) > .5) Height = comparisonHeight;
                    return;
                }
                if (Model.Phase == AnalysisPhase.Ready && Model.Tree is null)
                {
                    // The location form scrolls inside its star row. Its full desired height
                    // must not push the persistent Start and Open controls below the page.
                    _toolbarViewport.MaxHeight = double.PositiveInfinity;
                    double footer = Children.Where(c => c.IsVisible && c != _setupViewport).Sum(c => c.DesiredSize.Height);
                    double setupHeight = Math.Max(_viewport.Bounds.Height, footer + 80);
                    if (double.IsFinite(setupHeight) && Math.Abs(Height - setupHeight) > .5) Height = setupHeight;
                    return;
                }
                // Give the results space alongside the wrapped controls on short or large-text displays.
                // A separate finite list viewport keeps row virtualization active.
                double controlsHeight = _window.ControlsViewportHeight(_viewport.Bounds.Height, _viewSummary.DesiredSize.Height);
                if (_viewport.Bounds.Width < 640 && !_toolbarViewport.IsKeyboardFocusWithin)
                {
                    // Keep the first table row in view when qualifiers take extra lines. The
                    // toolbar can grow again when a user focuses one of its controls.
                    double reserved = _viewSummary.DesiredSize.Height + _tableHeader.DesiredSize.Height + 2 * _window.FontSize + 22;
                    controlsHeight = Math.Min(controlsHeight, Math.Max(24, _viewport.Bounds.Height - reserved));
                }
                _toolbarViewport.MaxHeight = controlsHeight;
                double minimum = Children.Where(c => c.IsVisible && c != _explorer).Sum(c => c.DesiredSize.Height) + (_explorer.IsVisible ? _explorer.MinHeight : 0);
                double height = Math.Max(_viewport.Bounds.Height, minimum);
                if (double.IsFinite(height) && Math.Abs(Height - height) > .5) Height = height;
            };
            return _viewport;
        }
        private void ActivateItem(string key, bool toggleMark, bool open)
        {
            Model.Focus(key, toggleMark, open);
            if (open && Bounds.Width < 900 && Model.Tree?.Items.GetValueOrDefault(key)?.Kind == AnalysisKind.File) _ = InspectAsync();
        }
        private static Control Unavailable(string title, string reason)
        {
            var wrapper = new Border { Focusable = true, Child = new Button { Content = title, IsEnabled = false } };
            ToolTip.SetTip(wrapper, new RichTip(title, detail: reason)); AutomationProperties.SetName(wrapper, title); AutomationProperties.SetHelpText(wrapper, reason); return wrapper;
        }
        private void AddRoot(string path)
        {
            if (_rootEditors.Count >= AnalysisLimits.Roots) return;
            var box = new TextBox { Text = path, HorizontalAlignment = HorizontalAlignment.Stretch };
            var remove = ActionButton("Remove", () =>
            {
                if (_rootEditors.Count <= 1) return;
                _rootEditors.Remove(box);
                if (box.Parent is Grid editorRow) _roots.Children.Remove(editorRow);
                RemoveFolderExclusionEditor(box); NameRootEditors();
            }, "Remove this location before starting.");
            _roots.Children.Add(new LocationEditorRow(box, remove)); _rootEditors.Add(box);
            AddFolderExclusionEditor(box);
            NameRootEditors();
        }
        private void NameRootEditors()
        {
            for (int i = 0; i < _rootEditors.Count; i++)
            {
                var editor = _rootEditors[i]; AutomationProperties.SetName(editor, "Analysis location " + (i + 1));
                NameFolderExclusionEditor(editor, i);
                if (editor.Parent is Grid row)
                    AutomationProperties.SetName(row.Children.OfType<Button>().Single(), "Remove analysis location " + (i + 1));
            }
        }
        private void RefreshBreadcrumbs()
        {
            var trail = Model.Breadcrumbs;
            if (!_shownBreadcrumbs.IsDefault && _shownBreadcrumbs.SequenceEqual(trail)) return;
            _shownBreadcrumbs = trail; _breadcrumbs.Children.Clear();
            for (int i = 0; i < trail.Length; i++)
            {
                if (i > 0) _breadcrumbs.Children.Add(new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center });
                if (i == 1 && trail.Length > 4)
                {
                    var ancestors = ActionButton("Ancestors…", () => { }, "Choose an earlier captured ancestor without reconnecting to a source.");
                    var menu = new ContextMenu(); var entries = new List<MenuItem>();
                    foreach (var ancestor in trail.Skip(1).Take(trail.Length - 3))
                    {
                        string key = ancestor.Key; var entry = new MenuItem { Header = ancestor.Label };
                        entry.Click += (_, _) => Model.NavigateToScope(key); entries.Add(entry);
                    }
                    menu.ItemsSource = entries; ancestors.ContextMenu = menu; ancestors.Click += (_, _) => menu.Open(ancestors);
                    _breadcrumbs.Children.Add(ancestors); i = trail.Length - 3; continue;
                }
                var part = trail[i];
                var label = new TextBlock { Text = part.Label, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
                if (i == trail.Length - 1)
                {
                    label.FontWeight = FontWeight.SemiBold; label.VerticalAlignment = VerticalAlignment.Center;
                    AutomationProperties.SetName(label, "Current location: " + part.Label);
                    ToolTip.SetTip(label, new RichTip("Current captured location", detail: part.Label)); _breadcrumbs.Children.Add(label);
                }
                else
                {
                    var button = ActionButton(part.Label, () => Model.NavigateToScope(part.Key), "Return to this captured ancestor: " + part.Label);
                    button.Content = label; AutomationProperties.SetName(button, "Go to captured location: " + part.Label); _breadcrumbs.Children.Add(button);
                }
            }
        }
        private async Task ChooseFoldersAsync()
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Analyze folders", AllowMultiple = true });
            foreach (var folder in folders) using (folder) if (!_disposed && folder.TryGetLocalPath() is { } path) AddChosenLocation(path);
        }
        private async Task ChooseFilesAsync()
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Analyze files", AllowMultiple = true });
            foreach (var file in files) using (file) if (!_disposed && file.TryGetLocalPath() is { } path) AddChosenLocation(path);
        }
        private void AddChosenLocation(string path)
        {
            if (_rootEditors.FirstOrDefault(e => string.IsNullOrWhiteSpace(e.Text)) is { } blank) blank.Text = path;
            else if (_rootEditors.Count < AnalysisLimits.Roots) AddRoot(path);
            else Model.SetStatus("32 locations are captured. Remove a location before adding another.");
        }
        private Control Row(AnalysisTreeItem item)
        {
            var row = new RankedColumns(header: false) { Margin = new Thickness(4, 3) };
            var mark = new CheckBox { IsChecked = item.NodeId is { } id && Model.Selection.Marks.Contains(id), IsEnabled = item.NodeId.HasValue,
                VerticalAlignment = VerticalAlignment.Center };
            mark.Click += (_, e) => { Model.Focus(item.Key, true); e.Handled = true; };
            void UpdateMark() => mark.IsChecked = item.NodeId is { } id && Model.Selection.Marks.Contains(id);
            mark.AttachedToVisualTree += (_, _) => Model.Changed += UpdateMark; mark.DetachedFromVisualTree += (_, _) => Model.Changed -= UpdateMark;
            row.Children.Add(mark);
            bool package = HasMacPackageName(item, Model.Tree?.Snapshot.Policy);
            string caption = AnalysisNames.Display(item.Name) + (package ? " (package)" : "");
            string[] values = [caption, DiskSpaceViewModel.ValueText(item, Model.Tree?.Projection.Metric ?? Model.Metric), DiskSpaceViewModel.LogicalText(item), DiskSpaceViewModel.FilePathsText(item), DiskSpaceViewModel.StatusText(item)];
            for (int i = 0; i < values.Length; i++)
            {
                var text = new TextBlock
                {
                    Text = i == 0 ? values[i] : KeepMeasurementUnits(values[i]),
                    TextWrapping = i == 0 ? TextWrapping.NoWrap : TextWrapping.Wrap,
                    TextTrimming = i == 0 ? TextTrimming.CharacterEllipsis : TextTrimming.None,
                    TextAlignment = i is >= 1 and <= 3 ? TextAlignment.Right : TextAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(text, i + 1);
                row.Children.Add(text);
            }
            ToolTip.SetTip(row, new RichTip(AnalysisNames.Display(item.Name, 240), detail: $"Active metric: {DiskSpaceViewModel.ValueText(item, Model.Tree?.Projection.Metric ?? Model.Metric, true)}. File size: {DiskSpaceViewModel.LogicalText(item, true)}. File paths: {DiskSpaceViewModel.FilePathsText(item)}.", hints: [DiskSpaceViewModel.EntryExplanation(item) ?? (item.Unknown ? "Some measurements or namespace entries are unavailable." : "Observed metadata, not an immutable filesystem snapshot.")]));
            AutomationProperties.SetName(row, string.Join("; ", values)); return row;
        }
        private void Refresh()
        {
            if (Model.Comparison is not null) return;
            if (_disposed) return; _updating = true;
            try
            {
                bool configuring = Model.Phase == AnalysisPhase.Ready, setupOnly = configuring && Model.Tree is null;
                var openCommands = setupOnly ? _setupActions : _analysisActions.Commands;
                if (_openSaved.Parent != openCommands)
                {
                    _analysisActions.Collapse();
                    foreach (var command in new[] { _openComparison, _importExternal, _openSaved })
                    {
                        (command.Parent as Panel)?.Children.Remove(command);
                        var destination = setupOnly && command != _openSaved ? _setupOpenActions : openCommands;
                        destination.Children.Insert(0, command);
                    }
                }
                RefreshVolumeCapacityRibbon(_volumeCapacityRibbon, Model.Tree is null ? ImmutableDictionary<string, AnalysisVolumeCapacity>.Empty : Model.VolumeCapacities);
                _setupViewport.IsVisible = configuring; _setupViewport.MaxHeight = setupOnly ? double.PositiveInfinity : 250;
                _resultResourceLimits.IsVisible = !configuring;
                _setupViewport.MinHeight = setupOnly ? 80 : 0;
                _roots.IsEnabled = !Model.IsPreparing; _start.IsEnabled = !Model.IsPreparing; _start.IsVisible = configuring;
                _folderExclusionSetup.IsEnabled = !Model.IsPreparing;
                _usePanelFilter.IsEnabled = !Model.IsPreparing;
                _usePrivateIndex.IsEnabled = !Model.IsPreparing;
                RefreshFastNtfsSetup();
                RowDefinitions[0].Height = setupOnly ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
                RowDefinitions[2].Height = setupOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                _explorer.IsVisible = _basketFooter.IsVisible = _basketHost.IsVisible = !setupOnly;
                _viewSummary.IsVisible = !setupOnly;
                foreach (var control in _dataControls) control.IsVisible = !setupOnly;
                Panel statusParent = setupOnly ? _setup : this;
                if (_status.Parent != statusParent)
                {
                    (_status.Parent as Panel)?.Children.Remove(_status);
                    _status.Margin = setupOnly ? default : new Thickness(10, 3, 10, 8);
                    statusParent.Children.Add(_status);
                }
                _stop.IsVisible = Model.Running || Model.IsPreparing;
                _components.IsEnabled = !Model.IsPreparing && Model.Phase == AnalysisPhase.Ready;
                _resolved.Text = Model.ResolvedTargets; _status.Text = Model.Status; _error.Text = Model.FilterError; _error.IsVisible = Model.FilterError is not null;
                _pause.IsEnabled = Model.CanPause; _stop.IsEnabled = Model.Running || Model.IsPreparing;
                _pause.IsVisible = Model.Running || Model.CanPause;
                _rescanHelp.IsVisible = !setupOnly;
                RefreshRescanAvailability();
                _save.IsEnabled = Model.CanSave && !_persistenceBusy;
                _openSaved.IsEnabled = Model.HasPrivateStorage && !_persistenceBusy;
                _importExternal.IsEnabled = Model.HistoryServices is { Io.IsStopped: false } && !_actualWork.HasUnconfirmedClose && !_persistenceBusy;
                _exportExternal.IsVisible = _exportReport.IsVisible = !setupOnly && Model.HistoryServices is not null;
                _exportExternal.IsEnabled = Model.CanExport && !_persistenceBusy && !_actualWork.HasUnconfirmedClose;
                _exportReport.IsEnabled = !IsComparison && Model.CanExport && !_persistenceBusy && !_actualWork.HasUnconfirmedClose;
                _compare.IsEnabled = Model.CanCompare && !_persistenceBusy;
                RefreshComparisonPersistence();
                _stop.Content = Model.IsPreparing ? "Stop binding" : "Stop";
                _pause.Content = Model.Phase is AnalysisPhase.Paused or AnalysisPhase.Pausing ? "Resume" : "Pause";
                var tree = Model.Tree;
                _panelFilterStatus.IsVisible = Model.PanelFilter is not null || Model.PanelFilterApplied;
                _panelFilterStatus.Text = Model.PanelFilterApplied ? "Panel filter active" : Model.Running
                    ? "Panel filter will apply after the scan" : "Preparing panel filter";
                _group.SelectedIndex = (int)Model.Grouping;
                _showHierarchy.IsVisible = tree?.GroupingDimension is not null and not AnalysisGroupingDimension.FolderHierarchy;
                _showHierarchy.IsEnabled = tree?.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.NodeId is not null;
                if (tree is not null && !_shownRoots.Equals(tree.Snapshot.Roots))
                {
                    _shownRoots = tree.Snapshot.Roots;
                    var choices = new[] { new RootChoice(null, "All locations") }.Concat(_shownRoots.Select(r => new RootChoice(r.Id, AnalysisNames.Display(r.Label, 80, true) + " [" + AnalysisNames.Display(Model.RootDisplayId(r.Id), 256) + "]"))).ToArray();
                    _rootFilter.ItemsSource = choices; _rootFilter.SelectedItem = choices.FirstOrDefault(c => c.Id == Model.RootFilter);
                }
                _rootFilter.IsVisible = tree is not null && tree.Snapshot.Roots.Length > 1;
                _unknown.IsVisible = tree is not null && (tree.Projection.UnknownFilterNodes.Count > 0 || tree.Projection.IncludesUnknownFilterResults);
                _unknown.Content = tree?.Projection.IncludesUnknownFilterResults == true ? "Show confirmed matches" : $"Inspect {tree?.Projection.UnknownFilterNodes.Count ?? 0:N0} uncertain results";
                string scopeName = tree is null ? "Captured scope appears here after Start." : ResultScopeName(tree, Model.Selection.Scope);
                RefreshBreadcrumbs();
                bool compact = Bounds.Width > 0 && Bounds.Width < 640;
                bool firstReading = tree is not null && !_scope.IsVisible;
                _scope.Text = AnalysisNames.Display(scopeName);
                _scope.MaxLines = compact ? 1 : 2;
                _scope.TextTrimming = TextTrimming.CharacterEllipsis;
                _scope.IsVisible = tree is not null;
                if (firstReading)
                {
                    _toolbarViewport.Offset = default;
                    if (_viewport is not null) _viewport.Offset = default;
                }
                var (amount, details) = Model.ScopeReading(compact);
                _summary.Text = KeepMeasurementUnits(amount);
                _summaryDetails.Text = details;
                _summaryDetails.IsVisible = details.Length != 0;
                _coverageHeadline.Text = tree is null ? "" : CoverageHeadline(tree.Snapshot.Coverage, tree.Snapshot.Freshness, compact);
                _coverageStatus.IsVisible = tree is not null;
                _coverageStatus.SetWarning(tree is not null && (HasCoverageWarning(tree.Snapshot.Coverage, tree.Snapshot.Freshness) ||
                    tree.Projection.IncludesUnknownFilterResults));
                _coverageDetails.IsVisible = tree is not null;
                string? incompatible = tree?.Projection.Totals.CompatibleBasis == false
                    ? "These locations report different allocation components. Choose one location to view its On disk total."
                    : null;
                _resultNotice.Text = string.Join("\n", new[] { incompatible, Model.AcquisitionWarning, Model.ContinuityNotice }.OfType<string>());
                _resultNotice.IsVisible = tree is not null && _resultNotice.Text.Length > 0;
                int folderRules = tree is null ? 0 : AnalysisFolderExclusions.RuleCount(tree.Snapshot.Policy);
                _folderBoundaryCounts.IsVisible = folderRules != 0;
                ulong skipped = tree?.Snapshot.BoundaryTotals.GetValueOrDefault(AnalysisBoundaryKind.FolderExclusion) ?? 0;
                _folderExclusionDetail = folderRules == 0 ? "" : $"Folder exclusion rules: {folderRules:N0}. Folders skipped: {skipped:N0}.";
                _folderBoundaryCounts.Text = compact ? $"Folders skipped: {skipped:N0}" : _folderExclusionDetail;
                _coverage.Text = tree is null ? "Unknown, unavailable and zero remain separate." :
                    (tree.Snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? "Traversal complete under the captured policy" : "Traversal has gaps") +
                    (tree.Snapshot.Freshness == AnalysisFreshness.Observed ? ". Observed metadata over time." : ". The source may have changed or become unavailable.") +
                    " Reported allocation can share physical blocks; expected free-space gain is unknown.";
                if (tree is not null)
                {
                    var totals = tree.Projection.Totals;
                    ulong issueCount = tree.Snapshot.IssueTotals.Count > 0 ? tree.Snapshot.IssueTotals.Values.Aggregate(0ul, (a, b) => checked(a + b)) : (ulong)tree.Snapshot.Issues.Length;
                    _coverage.Text += $" Missing measurements: {totals.Missing.Values.Aggregate(0ul, (a, b) => checked(a + b)):N0}. Traversal boundaries: {tree.BoundaryCount:N0}; issues: {issueCount:N0}.";
                    _coverage.Text += tree.Snapshot.Policy.ComponentPreset == "detailed"
                        ? " Detailed: directory allocation requested; extra component coverage unknown."
                        : " Standard: reported allocation; extra component coverage unknown.";
                    if (tree.Snapshot.CoverageDetails?.Qualification is { } qualification)
                    {
                        if (!qualification.EnumerationKnown) _coverage.Text += " Enumeration counts are unavailable for this captured revision.";
                        if (!qualification.StaleScopesComplete) _coverage.Text += " Stale-location samples are incomplete; unlisted locations may also be stale.";
                        if (qualification.HasUnlocatedStaleScopes) _coverage.Text += " Some staleness cannot be assigned to a recorded location.";
                    }
                    ToolTip.SetTip(_coverage, new RichTip("Measurement coverage", detail: tree.ComponentCoverageDescription));
                    AutomationProperties.SetHelpText(_coverage, tree.ComponentCoverageDescription);
                    if (!totals.CompatibleBasis) _coverage.Text += " These locations report different allocation components. Choose a location for its On disk view; File size and Files remain available together.";
                    if (tree.Projection.IncludesUnknownFilterResults)
                    {
                        _coverageHeadline.Text += " · showing uncertain filter results";
                        _coverage.Text += " Showing uncertain filter results, not confirmed matches.";
                    }
                    else if (tree.Projection.UnknownFilterNodes.Count > 0) _coverage.Text += $" {tree.Projection.UnknownFilterNodes.Count:N0} uncertain filter results are excluded from confirmed matches.";
                    if (tree.Projection.FilterText != Model.Query)
                    {
                        _coverageHeadline.Text += " · applying filter";
                        _coverage.Text += " The previous valid filter remains displayed while the new query is applied.";
                    }
                    if (Model.Running) _coverage.Text += " Known results so far; table ranking can change.";
                    else if (tree.Snapshot.Coverage != NamespaceCoverage.CompleteUnderPolicy) _coverage.Text += " Recorded partial results; unread scopes remain unknown.";
                    if (Model.ContinuityNotice is { } continuity) _coverage.Text += " " + continuity;
                    if (Model.AcquisitionNotice is { } acquisition) _coverage.Text += " " + acquisition;
                    if (Model.HistoryNotice is { } history) _coverage.Text += " " + history;
                    if (tree.Projection.Metric == AnalysisMetric.UniqueFileSize && totals.IdentityUnverified > 0)
                        _coverage.Text += $" {totals.IdentityUnverified} path bytes have unverified identities and are excluded from unique chart area.";
                }
                if (!_shownRows.Equals(Model.Rows))
                {
                    bool restoreKeyboard = _list.IsKeyboardFocusWithin;
                    bool restoreCheckbox = _window.FocusManager?.GetFocusedElement() is CheckBox;
                    long focusRevision = ++_tableFocusRevision;
                    // A projection replaces virtualized row containers. Keep the stable table
                    // focused while they detach so Enter/Space cannot lose their routing target.
                    if (restoreKeyboard) _list.Focus();
                    _shownRows = Model.Rows; _list.ItemsSource = Model.Rows;
                    if (restoreKeyboard) Dispatcher.UIThread.Post(() =>
                    {
                        // A later publication or explicit focus move wins over this continuation.
                        if (_disposed || focusRevision != _tableFocusRevision || _window._dialogs.IsOpen ||
                            !ReferenceEquals(_window.FocusManager?.GetFocusedElement(), _list)) return;
                        if (_list.SelectedIndex < 0 || _list.ContainerFromIndex(_list.SelectedIndex) is not { } row) return;
                        if (restoreCheckbox && row.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault() is { } mark) mark.Focus();
                        else row.Focus();
                    }, DispatcherPriority.Loaded);
                }
                _list.SelectedItem = Model.Rows.FirstOrDefault(r => r.Key == Model.Selection.Focus);
                if (tree is not null)
                {
                    _legend.SetView(Model.ColorDimension, tree.ObservedUtc);
                    _treemap.SetView(tree, Model.Selection.Scope, Model.Selection.Focus, Model.Selection.Marks, Model.ColorDimension);
                    _sunburst.SetView(tree, Model.Selection.Scope, Model.Selection.Focus, Model.Selection.Marks, Model.ColorDimension);
                    var selected = tree.Items.GetValueOrDefault(Model.Selection.Focus ?? "");
                    _bindCurrentSource.IsVisible = RecordedChoice() is not null;
                    _copyDetails.IsEnabled = selected is not null;
                    _measurementDetails.IsVisible = selected is not null;
                    _inspectorExact.Text = selected is null ? "" : DiskSpaceViewModel.InspectorExactMeasurements(selected, tree.Projection.Metric);
                    var displayPath = Model.FocusedDisplayPath(out var boundary);
                    _selectionReading.Show(selected, tree.Projection.Metric,
                        selected is null ? "Choose an entry in either chart or the table. Marks and the review basket are separate." :
                        DiskSpaceViewModel.StatusText(selected) + "\n" +
                        (boundary is not null ? boundary + "\n" : "") +
                        (HasMacPackageName(selected, tree.Snapshot.Policy) ? MacPackageContents(tree.Snapshot.Policy) + "\n" : "") + displayPath +
                        "\n" +
                        (selected.NameEvidence is { } evidence ? evidence + "\n" : "") +
                        (selected.IdentityUnverified > 0 ? $"Identity-unverified path bytes: {selected.IdentityUnverified}. Aliases may be counted more than once.\n" : "") +
                        (selected.SharedElsewhere ? (selected.ChargeLocation ?? "Shared objects are charged once at their common parent.") + " Removing one alias does not promise free space.\n" : "") +
                        (tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && selected.Synthetic ? $"Current captured members: {selected.Members.Length:N0}. Mark current members captures these paths; future observations are not selected.\n" : "") +
                        (selected.Unknown ? "Some requested measurements or namespace entries are unknown.\n" : "") + "\nObservations do not authorize current filesystem operations.");
                }
                RefreshMemorySelection();
                bool tableOnly = _mode.SelectedIndex == 2 || Bounds.Width < 640;
                _legend.IsVisible = tree is not null && !tableOnly;
                _chartHost.IsVisible = !tableOnly; _treemap.IsVisible = _mode.SelectedIndex == 0; _sunburst.IsVisible = _mode.SelectedIndex == 1;
                _explorer.RowDefinitions[0].Height = tableOnly ? new GridLength(0) : new GridLength(3, GridUnitType.Star);
                _explorer.RowDefinitions[1].Height = tableOnly ? new GridLength(0) : GridLength.Auto;
                _inspectorScroll.IsVisible = Bounds.Width >= 900; _explorer.ColumnDefinitions[1].Width = Bounds.Width >= 900 ? new GridLength(300) : new GridLength(0);
                _inspect.IsVisible = !setupOnly && Bounds.Width < 900; _inspect.IsEnabled = tree is not null;
            }
            finally { _updating = false; }
        }
        private async Task CopyCapturedTextAsync((string? Text, string Refusal) captured)
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            if (captured.Text is not { } text) Model.SetStatus(captured.Refusal);
            else if (_window.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else Model.SetStatus("The clipboard is unavailable.");
        }
        private async Task InspectAsync()
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            var body = new StackPanel { Spacing = 8 }; var closer = new DialogCloser();
            string displayedDetails = _selectionReading.PlainText;
            string? exactDetails = _inspectorExact.Text;
            body.Children.Add(ReadingSurface(_selectionReading.Copy(), new Thickness(9, 6), new Thickness(2, 0, 0, 0), "Accent"));
            if (!string.IsNullOrEmpty(exactDetails))
            {
                var exact = ReadingLabel("Secondary");
                exact.Text = exactDetails;
                body.Children.Add(new Expander { Header = "Measurement details", Content = exact });
            }
            var clipboardPath = Model.FocusedClipboardPath();
            body.Children.Add(clipboardPath.Path is null ? Unavailable("Copy path", clipboardPath.Refusal) :
                ActionButton("Copy path", () => _ = CopyCapturedTextAsync(clipboardPath), "Copy the literal observation path shown here."));
            if (Model.Tree?.Items.ContainsKey(Model.Selection.Focus ?? "") == true)
                body.Children.Add(ActionButton("Copy details", () => _ = CopyCapturedTextAsync(($"{displayedDetails}\n\n{exactDetails}", "")), "Copy the selection explanation and exact captured measurements."));
            if (Model.Tree?.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && Model.Tree?.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.NodeId is not null)
                body.Children.Add(ActionButton("Show in captured folder", () => { _ = Model.ShowFocusedInHierarchyAsync(); closer.Close(true); }, "Navigate within these captured observations; the live source is not opened."));
            body.Children.Add(ActionButton("Mark current members", Model.MarkCurrentMembers, "Capture current real members; future observations are not selected."));
            body.Children.Add(ActionButton("Add to review", Model.StageSelection, "Stage inert references for explicit review."));
            var path = FocusedPreviewPath;
            var reviewIdentity = Model.Tree?.Snapshot.Identity;
            var preview = PrimaryPreviewButton();
            UpdatePreviewButton(preview, PreviewRefusal(path, Model.BranchRuntime));
            bool previewRequested = false;
            preview.Click += (_, _) => { previewRequested = true; closer.Close(null); };
            body.Children.Add(preview);
            var revealPath = FocusedRevealPath;
            var reveal = RevealButton();
            UpdateRevealButton(reveal, PanelRevealRefusal(Model.HistoryServices, Model.BranchRuntime, revealPath));
            bool revealRequested = false;
            reveal.Click += (_, _) => { revealRequested = true; closer.Close(null); };
            body.Children.Add(reveal);
            RecordedSourceChoice? bindRequested = null;
            if (RecordedChoice() is { } recorded)
                body.Children.Add(ActionButton("Bind current source…", () => { bindRequested = recorded; closer.Close(null); },
                    "Choose a current item for a fresh Standard analysis."));
            Model.Interaction(true);
            try { await _window._dialogs.ShowCustomAsync("Selection inspector", body, [new DialogButton("Close details", true, IsDefault: true, IsCancel: true)], closer: closer); }
            finally { Model.Interaction(false); }
            if (previewRequested) await PreviewAsync(path, reviewIdentity);
            else if (revealRequested) await RevealFocusedPathAsync(revealPath, reviewIdentity);
            else if (bindRequested is not null) await BindRecordedSourceAsync(bindRequested);
        }
        public void HandleKeys(KeyEventArgs e)
        {
            if (e.Handled) return;
            if (_window._dialogs.IsOpen)
            {
                if (_window.ResolveAnalysisKey(e, CommandContext.DiskSpaceReview) == CommandIds.DiskSpaceReviewCancel)
                { _window._dialogs.CancelAll(); e.Handled = true; }
                return;
            }
            string? command = _window.ResolveAnalysisKey(e, CommandContext.DiskSpace);
            bool editor = _window.FocusManager?.GetFocusedElement() is TextBox;
            if (command == CommandIds.DiskSpaceClose) { _window.Close(); e.Handled = true; return; }
            if (Model.Comparison is not null)
            {
                if (command == CommandIds.DiskSpaceFilter) { _comparisonQuery?.Focus(); e.Handled = true; }
                return;
            }
            if (command == CommandIds.DiskSpaceFilter) { _query.Focus(); e.Handled = true; return; }
            if (editor) return;
            if (CleanupVerb(command) is { } verb)
            {
                _ = ReviewCleanupAsync(verb);
                e.Handled = true;
                return;
            }
            bool handled = true;
            switch (command)
            {
                case CommandIds.DiskSpaceBack: Model.Back(); break;
                case CommandIds.DiskSpaceForward: Model.Forward(); break;
                case CommandIds.DiskSpaceParent: Model.Parent(); break;
                case CommandIds.DiskSpacePreview: _ = PreviewFocusedAsync(); break;
                case CommandIds.DiskSpaceMark when _list.IsKeyboardFocusWithin || _treemap.IsKeyboardFocusWithin || _sunburst.IsKeyboardFocusWithin: Model.ToggleFocusedMark(); break;
                case CommandIds.DiskSpaceEnter when _list.IsKeyboardFocusWithin || _treemap.IsKeyboardFocusWithin || _sunburst.IsKeyboardFocusWithin:
                    if (Model.Selection.Focus is { } focus) ActivateItem(focus, false, true);
                    break;
                default: handled = false; break;
            }
            e.Handled = handled;
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true; _timer.Stop(); _filterTimer.Stop(); Model.Changed -= Refresh;
            _markReviewCloser?.Close(null);
            _deferredReviewCloser?.Close(null);
            var actualWork = _actualWork.CloseAsync();
            _treemap.Clear(); _sunburst.Clear(); _list.ItemsSource = null; ReleaseComparisonView(); Model.Dispose();
            _window.TrackIndexedClose(Task.WhenAll(Model.CloseCompletion, actualWork), _admission);
        }
    }
}
