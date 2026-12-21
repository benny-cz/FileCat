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
    /// <summary>
    /// M-15: the chart's share of the height it splits with the table, as the user last dragged it. Every tab of this
    /// window uses it, and refreshes keep it.
    /// </summary>
    internal double ChartShare { get; private set; } = 16 / 25.0;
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
        _newAnalysis = newAnalysis; Title = "Disk usage — FileCat"; Width = 1180; Height = 780; MinWidth = 360; MinHeight = 360;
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
        // M-01: New analysis, Close analysis and Continue in FileCat live in the tab strip ("+", each tab's close
        // button and Hide), so the window spends no row of its own on them (H-01).
        var add = StripButton("+", "New analysis", "Choose another captured scope in a new analysis tab.", () => _newAnalysis?.Invoke());
        add.IsVisible = newAnalysis is not null;
        var hide = StripButton("Hide", "Hide", "Continue in FileCat: hide this window and keep its tabs in the running FileCat instance.", Hide);
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _notice.Margin = new Thickness(10, 4);
        var windowHeader = new StackPanel { Children = { _notice } };
        KeepTabsInView(windowHeader, add, hide);
        var dock = new DockPanel(); DockPanel.SetDock(windowHeader, Dock.Top); dock.Children.Add(windowHeader); dock.Children.Add(_tabs);
        Content = ThemeLayers.Over(new Grid { Children = { dock, _overlay } }, dock);
        ToolTipNames.Install();
        // Overlays are siblings of the tabs, so review-context bindings belong to the window route.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            int selected = _tabs.SelectedIndex;
            if (selected < 0 || selected >= _sessions.Count) { HandleEmptyWindowKeys(e); return; }
            // Every tab kind takes Esc and the close key by one rule (H-03) before its own keys.
            var view = _sessions[selected];
            if (!HandleTabKeys(view, e)) view.HandleKeys(e);
        }, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnHistoryButtonPressed, RoutingStrategies.Tunnel);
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
    private void OnHistoryButtonPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_dialogs.IsOpen) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return;

        int selected = _tabs.SelectedIndex;
        if (selected >= 0 && selected < _sessions.Count &&
            _sessions[selected].TryNavigateHistory(forward: kind == PointerUpdateKind.XButton2Pressed))
            e.Handled = true;
    }

    /// <summary>Adds an analysis tab; with <paramref name="startAtOnce"/> its scan starts without the setup form (M-09).</summary>
    public void AddSession(DiskSpaceViewModel model, IReadOnlyList<string>? roots = null, bool startAtOnce = false)
    {
        if (_closed) throw new ObjectDisposedException(nameof(DiskSpaceWindow));
        var view = AddReservedSession(model, roots ?? [], _admissionPool.Acquire());
        if (startAtOnce) view.StartAtOnce();
    }
    private SessionView AddReservedSession(DiskSpaceViewModel model, IReadOnlyList<string> roots, AnalysisSessionAdmission.Slot admission, string? tabRole = null)
    {
        SessionView? view = null;
        try { ObjectDisposedException.ThrowIf(_closed, this); view = new SessionView(this, model, roots, admission); AddView(view, tabRole); return view; }
        catch { if (view is not null) view.Dispose(); else _ = admission.CloseAfterAsync(Task.CompletedTask); throw; }
    }
    private void AddView(IAnalysisSessionView view, string? tabRole = null)
    {
        RefreshIndexedCloseNotice();
        _closeWhenEmpty = false; // L-18: a tab that arrives keeps the window.
        // L-04: the tab is named after its scope and how it came ("Downloads", "C:\ (rescan)"), not "Analysis N".
        string label = UniqueTabName(TabName(view, tabRole), null);
        var item = new AnalysisTabItem
        {
            Role = tabRole,
            Classes = { "analysisTab" },
            Header = label,
            HeaderTemplate = new FuncDataTemplate<string>((text, _) => TabHeader(text)),
            Content = view.CreateViewport(),
            Padding = new Thickness(10, 2, 4, 2),
            Margin = new Thickness(0, 0, 4, 0),
            // A tab stays a 32-pixel target at every text size and on every platform's fonts: at 28 the Linux fonts left a
            // tab of large text below it.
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
            if (await _dialogs.ConfirmAsync("Close Disk usage?", "Stop active scans and discard temporary analyses, comparisons and unsaved review references?", "Stop and close", true, "Keep open"))
            { _forceClose = true; Close(); }
        }
        finally { _askingClose = false; }
    }
    /// <summary>A tab's header: its name and its own close button (M-01), which closes that tab, selected or not.</summary>
    private Control TabHeader(string? label)
    {
        var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button
        {
            // Review round 1, #13: a 24 px square target (WCAG 2.5.8) inside the tab's 32 px height.
            Content = "✕", Padding = new Thickness(0), MinHeight = 24, MinWidth = 24, Margin = new Thickness(6, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(close, "Close " + label);
        ToolTip.SetTip(close, new RichTip("Close " + label, detail: "Close this tab. Active work and results ask first; other tabs stay open. Esc closes the tab shown."));
        close.Click += (_, _) =>
        {
            int at = close.FindAncestorOfType<TabItem>() is { } tab ? _items.IndexOf(tab) : -1;
            if (at >= 0 && at < _sessions.Count) _ = CloseTabAsync(_sessions[at]);
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { name, close } };
    }
    private static Button StripButton(string content, string name, string help, Action action)
    {
        var button = ActionButton(content, action, help);
        button.MinHeight = 32; button.Padding = new Thickness(8, 2); button.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(button, name);
        return button;
    }
    private async Task CloseTabAsync(IAnalysisSessionView? target = null, bool byKey = false)
    {
        int at = target is null ? _tabs.SelectedIndex : _sessions.IndexOf(target);
        if (at < 0 || at >= _sessions.Count) return;
        var view = _sessions[at];
        // The question names the tab it closes; no other tab closes with it.
        string title = "Close " + (_items[at].Header as string ?? (view.IsComparison ? "comparison" : "analysis")) + "?";
        string others = _sessions.Count > 1 ? " Other tabs stay open." : "";
        if (view.HasTemporaryWork)
        {
            if (!await _dialogs.ConfirmAsync(title,
                (!view.IsComparison ? "Stop this metadata scan and discard its temporary results and unsaved review references?" : "Discard these temporary comparison observations and display settings? Any independently saved files are unchanged.") + others,
                !view.IsComparison ? "Stop and close" : "Discard comparison", true, "Keep open")) return;
        }
        // H-03: a key is pressed by mistake more easily than a button, so the close key also asks before it closes
        // results that nothing would discard.
        else if (byKey && view.HoldsResults &&
            !await _dialogs.ConfirmAsync(title,
                (!view.IsComparison ? "This tab holds no temporary results or unsaved review references, so closing it discards nothing."
                    : "This comparison and its display settings are saved, so closing the tab discards nothing.") + others,
                "Close tab", false, "Keep open")) return;
        // Review round 2, L4 (H-03): a setup form's typed locations and folder exclusions are the user's work. Closing the
        // tab, by key or by its button, asks first; the keyboard's first choice keeps the tab open.
        else if (view.HasTypedSetup &&
            !await _dialogs.ConfirmAsync(title, TypedSetupQuestion + others, "Discard and close", true, "Keep open")) return;
        if (_forceClose || (at = _sessions.IndexOf(view)) < 0) return;
        var shown = _tabs.SelectedItem as TabItem;
        view.Dispose(); _sessions.RemoveAt(at); _items.RemoveAt(at); _tabs.ItemsSource = _items.ToArray();
        RefreshIndexedCloseNotice();
        if (_items.Count > 0)
        {
            // Closing a tab in the background keeps the one shown.
            if (shown is not null && _items.Contains(shown)) _tabs.SelectedItem = shown;
            else _tabs.SelectedIndex = Math.Min(at, _items.Count - 1);
            if (byKey) FocusShownTab();
        }
        // L-18: the last tab takes the then empty window with it, by the close key or by its own button (an empty window
        // offered nothing). A tab still opening there keeps the window until it arrives, or closes it if it does not come.
        else if (!_closed)
        {
            if (_pendingIndexed == 0) Close();
            else _closeWhenEmpty = true;
        }
    }
    /// <summary>L-18: the last tab closed while another was still opening; the window closes if none arrives.</summary>
    private bool _closeWhenEmpty;
    /// <summary>L-18: called as a pending tab's opening ends: an empty window whose last tab was closed meanwhile closes.</summary>
    private void CloseIfLeftEmpty()
    {
        if (!_closeWhenEmpty || _closed || _pendingIndexed != 0) return;
        _closeWhenEmpty = false;
        if (_sessions.Count == 0) Dispatcher.UIThread.Post(() => { if (!_closed && _sessions.Count == 0 && _pendingIndexed == 0) Close(); });
    }
    /// <summary>The question before a setup tab with typed locations or exclusions closes (review round 2, L4).</summary>
    internal const string TypedSetupQuestion = "This tab's form holds locations or folder exclusions you typed. Closing the tab discards them.";
    public void ForceClose() { _forceClose = true; Close(); }
    public void ExplainSessionLimit() { _notice.Text = _admissionPool.Refusal; _notice.IsVisible = true; }
    private static Button ActionButton(string text, Action action, string help)
    {
        var button = new Button { Content = text }; button.Click += (_, _) => action();
        ToolTip.SetTip(button, new RichTip(text, detail: help)); AutomationProperties.SetHelpText(button, help);
        ToolTip.SetShowOnDisabled(button, true); return button;
    }
    /// <summary>
    /// L-04: a tab's name: its scope (the scanned location's name, "+ N more" for several) and, for a tab that came from
    /// another, how it came ("rescan", "refresh", "saved", "imported", "comparison").
    /// </summary>
    private static string TabName(IAnalysisSessionView view, string? role)
    {
        var (scope, kind) = view.TabScope;
        role ??= kind;
        return role is null ? scope : scope + " (" + role + ")";
    }

    /// <summary>How a tab came, as its data tells: a saved or imported inventory; a live analysis needs no word.</summary>
    private static string? OriginRole(AnalysisOrigin origin) => origin switch
    {
        AnalysisOrigin.OwnSavedInventory => "saved",
        AnalysisOrigin.ImportedInventory => "imported",
        _ => null
    };

    /// <summary>The scope part of a tab's name for its captured locations.</summary>
    internal static string TabScopeName(IReadOnlyList<RootBinding> roots)
    {
        if (roots.Count == 0) return "New analysis";
        string first = AnalysisNames.Display(DiskSpaceViewModel.WithoutLongPathPrefix(roots[0].Label), 40);
        return roots.Count == 1 ? first : first + " + " + (roots.Count - 1).ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " more";
    }

    /// <summary>
    /// The name, numbered when another open tab has it already ("Downloads · 2"). A number is never given twice for one name,
    /// so a new tab never takes the name of one closed before it.
    /// </summary>
    private string UniqueTabName(string name, TabItem? self)
    {
        bool Taken(string candidate) => _items.Any(item => !ReferenceEquals(item, self) && Equals(item.Header, candidate));
        if (!Taken(name)) return name;
        int number = Math.Max(2, _tabNumbers.GetValueOrDefault(name) + 1);
        while (Taken(Numbered(number))) number++;
        _tabNumbers[name] = number;
        return Numbered(number);
        string Numbered(int value) => name + " · " + value.ToString(System.Globalization.CultureInfo.CurrentCulture);
    }
    private readonly Dictionary<string, int> _tabNumbers = new(StringComparer.Ordinal);

    /// <summary>
    /// L-19: shows the tab that is the analysis of <paramref name="roots"/> (the latest one), if there is one; the manager
    /// adds a tab for them otherwise.
    /// </summary>
    internal bool SelectSessionOf(IReadOnlyList<string> roots)
    {
        int at = _sessions.FindLastIndex(view => view.ShowsLocations(roots));
        if (at < 0) return false;
        _tabs.SelectedIndex = at;
        return true;
    }

    /// <summary>Names the tab of <paramref name="view"/> anew once its scope is known or changes (a setup tab that starts).</summary>
    private void RefreshTabName(IAnalysisSessionView view)
    {
        int at = _sessions.IndexOf(view);
        if (at < 0 || at >= _items.Count || _items[at] is not AnalysisTabItem item) return;
        string wanted = TabName(view, item.Role);
        // A numbered name stays while its base name is unchanged.
        if (item.Header is string shown && (shown == wanted || shown.StartsWith(wanted + " · ", StringComparison.Ordinal))) return;
        string label = UniqueTabName(wanted, item);
        item.Header = label; AutomationProperties.SetName(item, label);
    }

    private sealed class AnalysisTabItem : TabItem
    {
        /// <summary>How the tab came, when it came from another ("rescan", "refresh"); null names it by its scope alone.</summary>
        internal string? Role { get; init; }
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
        /// <summary>L-04: what the tab's name says: its captured scope, and how it came when its data tells (saved, imported).</summary>
        (string Scope, string? Kind) TabScope { get; }
        /// <summary>L-19: whether the tab is the analysis of these typed locations (a setup form holding them, or their scan).</summary>
        bool ShowsLocations(IReadOnlyList<string> roots) => false;
        /// <summary>Whether the tab shows results, so the close key asks before closing it even when nothing would be discarded.</summary>
        bool HoldsResults { get; }
        /// <summary>Whether the tab is a setup form holding locations or folder exclusions other than those it opened with.</summary>
        bool HasTypedSetup => false;
        /// <summary>Where Esc takes the keyboard out of a text box, in order: the tab's charts, then its table.</summary>
        IEnumerable<Control?> EscapeTargets { get; }
        /// <summary>Whether <paramref name="box"/> is one of the tab's queries, which Esc clears before it leaves them.</summary>
        bool IsQuery(TextBox box);
        ScrollViewer CreateViewport();
        void HandleKeys(KeyEventArgs args);
        bool TryNavigateHistory(bool forward) => false;
    }
    private sealed partial class SessionView : Grid, IAnalysisSessionView
    {
        private readonly DiskSpaceWindow _window;
        private readonly AnalysisSessionAdmission.Slot _admission;
        private readonly AnalysisViewWork _actualWork = new();
        public DiskSpaceViewModel Model { get; }
        public bool HasTemporaryWork => Model.HasTemporaryWork || _openingRecorded;
        public bool IsComparison => Model.Comparison is not null;
        public (string Scope, string? Kind) TabScope => Model.Comparison is not null ? (TabScopeName(Model.ComparisonCurrentRoots), "comparison")
            : (Model.Tree?.Snapshot ?? Model.Observation) is { } shown ? (TabScopeName(shown.Roots), OriginRole(shown.Origin)) : ("New analysis", null);
        // The captured locations once results show; before that (a setup form, a scan not yet shown), the rows it started from.
        public bool ShowsLocations(IReadOnlyList<string> roots) => Model.Comparison is null &&
            ((Model.Tree?.Snapshot ?? Model.Observation) is { } shown
                ? shown.Origin == AnalysisOrigin.LiveSession && DiskSpaceViewModel.SameLocations(shown.Roots, roots)
                : _rootEditors.Select(editor => editor.Text ?? "").Where(text => !string.IsNullOrWhiteSpace(text)).SequenceEqual(roots));
        public bool HoldsResults => Model.Tree is not null || IsComparison;
        /// <summary>
        /// Review round 2, L4: the tab is still its setup form, and the form holds locations or folder exclusions other than
        /// those it opened with: typed work, which closing the tab would discard.
        /// </summary>
        public bool HasTypedSetup => !_disposed && Model.Tree is null && Model.Phase == AnalysisPhase.Ready &&
            (!_rootEditors.Select(editor => editor.Text ?? "").SequenceEqual(_openedLocations) ||
             _folderExclusionEditors.Values.Any(editor => !string.IsNullOrWhiteSpace(editor.Paths.Text)));
        /// <summary>The setup form's locations as the tab opened with them.</summary>
        private readonly string[] _openedLocations = [];
        public IEnumerable<Control?> EscapeTargets => IsComparison
            ? [_comparisonTreemap, _comparisonSunburst, _comparisonRows] : [_treemap, _sunburst, _list];
        public bool IsQuery(TextBox box) => ReferenceEquals(box, _query) || ReferenceEquals(box, _comparisonQuery);
        private readonly StackPanel _setup = new() { Spacing = 6, Margin = new Thickness(10) };
        /// <summary>M-09: the scan's choices, folded under Options unless the user always wants them.</summary>
        private readonly StackPanel _setupOptionsPanel = new() { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        private readonly Expander _setupOptions = new() { Header = "Options", HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ScrollViewer _setupViewport;
        private readonly ScrollViewer _toolbarViewport;
        private readonly Border _viewSummary;
        private readonly Button _copyDetails, _copyPath, _markMembers, _addToReview;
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
        private readonly AnalysisViewSwitch _mode = new("Chart view", "Treemap", "Sunburst", "Table");
        private readonly AnalysisCommandMenu _searchOptions = new("Search options", "Case sensitivity and clearing the display query.") { Content = "▾" };
        private readonly AnalysisCommandMenu _markMenu = new("Mark…", "Mark the matching files in this scope. Marked entries can then be reviewed together.");
        private readonly Button _noticeChip = new() { IsVisible = false };
        private readonly ComboBox _color = AnalysisColorLegend.CreateSelector();
        private readonly ComboBox _group = new() { ItemsSource = Enum.GetValues<AnalysisGroupingDimension>().Select(AnalysisGroupingRules.Title).ToArray(), MinWidth = 160 };
        private readonly Button _showHierarchy;
        private readonly AnalysisColorLegend _legend = new();
        // M-01: the table's order is chosen in its column headers; one header button per sortable column.
        private readonly List<(AnalysisTableSort Order, Button Header, TextBlock Label, string Title)> _sortHeaders = [];
        private readonly WrapPanel _breadcrumbs = new() { ItemSpacing = 5, LineSpacing = 4 };
        /// <summary>I-09: the breadcrumb's path as text to edit; shown in its place by "Go to…".</summary>
        private readonly TextBox _typedLocation = new() { IsVisible = false, MinWidth = 160, VerticalContentAlignment = VerticalAlignment.Center };
        private ImmutableArray<AnalysisBreadcrumb> _shownBreadcrumbs;
        private readonly ComboBox _rootFilter = new() { MinWidth = 140, MaxWidth = 240 };
        private readonly Button _unknown = new() { Content = "Inspect uncertain results", IsVisible = false };
        private ImmutableArray<RootBinding> _shownRoots = [];
        private sealed record RootChoice(string? Id, string Label) { public override string ToString() => Label; }
        private readonly Button _pause = new() { Content = "Pause" }, _stop = new() { Content = "Stop" };
        // M-13: Pause and Stop, and after the scan Rescan all, share one slot that keeps the widest width it had at this
        // window width, so the toolbar keeps its rows when the scan ends.
        private readonly Panel _scanSlot = new();
        private string? _statusHint;
        private readonly StackPanel _scanControls = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private double _scanSlotWidth, _scanSlotWindowWidth = -1;
        // M-13: the scan's progress in the summary line: a bar only when the total is known, then paths, bytes and time.
        private readonly ProgressBar _scanProgressBar = new() { Minimum = 0, Maximum = 100, Width = 88, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _scanProgressText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        private readonly StackPanel _scanProgress = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
        private readonly DispatcherTimer _scanTicker = new() { Interval = TimeSpan.FromSeconds(1) };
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
        // I-03: the table is a tree; its rows say their level and whether they are open.
        private readonly AnalysisTreeTable _list = new() { SelectionMode = SelectionMode.Single, Focusable = true };
        private readonly TreemapControl _treemap = new(); private readonly SunburstControl _sunburst = new();
        private readonly Grid _explorer = new() { RowDefinitions = new RowDefinitions("16*,Auto,9*"), ColumnDefinitions = new ColumnDefinitions("*,300"), MinHeight = 240 };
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
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto");
            // I-02: the start view: Scan the active panel's folder first, the form for other locations, then the volumes
            // and recent folders under the options.
            AddScanPanelFolder();
            _setup.Children.Add(SectionLabel("Locations to scan"));
            _setup.Children.Add(_roots);
            foreach (string root in roots) AddRoot(root);
            if (_rootEditors.Count == 0) AddRoot("");
            _openedLocations = [.. _rootEditors.Select(editor => editor.Text ?? "")];
            // M-09: Start sits right under the locations it scans; the scan's choices fold away under Options.
            var choose = new WrapPanel { ItemSpacing = 8, LineSpacing = 5 };
            choose.Children.Add(_start);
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
            _setupOptionsPanel.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 5, Children = { _components, setupLimits } });
            if (Model.CanChooseStandardIndex)
            {
                AutomationProperties.SetName(_usePrivateIndex, UsePrivateIndexLabel);
                ToolTip.SetTip(_usePrivateIndex, new RichTip("Private scratch index", detail:
                    "Keep recorded metadata for exploration after the scan. Scratch and free-space limits apply. Secure scratch must be available."));
                _setupOptionsPanel.Children.Add(_usePrivateIndex);
            }
            _setupOptionsPanel.Children.Add(new TextBlock { Text = "Scans stay within each filesystem and record links as boundaries. Cloud files use local metadata.", TextWrapping = TextWrapping.Wrap });
            AddFolderExclusionSetup();
            if (Model.OfferedPanelFilter is not null)
            {
                if (Model.OfferedPanelFilter.Length == 0)
                    _setupOptionsPanel.Children.Add(new TextBlock { Text = "This panel filter uses regular expressions or exceeds the display filter limits. Enter a display query after the scan.", TextWrapping = TextWrapping.Wrap });
                else
                {
                    var mask = AnalysisPanelFilter.Restore(Model.OfferedPanelFilter);
                    AutomationProperties.SetName(_usePanelFilter, UsePanelFilterLabel);
                    ToolTip.SetTip(_usePanelFilter, new RichTip("Panel filter", detail: AnalysisNames.Display(mask.ResolvedDescription, 240, true) +
                        ". The inventory includes everything in the scan scope."));
                    _setupOptionsPanel.Children.Add(_usePanelFilter);
                }
            }
            AddFastNtfsSetup();
            AddAlwaysShowOptions();
            _setup.Children.Add(_setupOptions);
            AddStartLists();
            _setup.Children.Add(_resolved);
            _setup.Children.Add(_setupOpenActions);
            _setupViewport = AnalysisControlsViewport(_setup, "Analysis setup controls");
            _setupViewport.MaxHeight = 250;
            Children.Add(_setupViewport);
            // H-01, M-01: above the chart there is one navigation row, one summary line and a compact toolbar. Secondary
            // commands live in the Analysis actions menu, marking in the Mark… menu, the search options in the search
            // box's menu, the colors with the chart's legend, and the table order in its column headers.
            var nav = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
            var scopeHistory = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 8, 0) };
            void DataNavigation(string title, Action action, string help, string icon)
            { var button = ActionButton(title, action, help); scopeHistory.Children.Add(button); CompactWith(button, icon); }
            DataNavigation("Back", Model.Back, "Return to the previous analysis scope.", CommandIds.Back);
            DataNavigation("Forward", Model.Forward, "Return to the next analysis scope.", CommandIds.Forward);
            DataNavigation("Up", Model.Parent, "Inspect the parent scope without changing the captured sources.", CommandIds.Parent);
            // I-09: the breadcrumb's path can be typed: "Go to…" swaps it for a box holding the location shown.
            var typeLocation = ActionButton("Go to…", ShowTypedLocation, "Type a folder's path within this analysis, from its captured location or the folder shown, and press Enter to go there.");
            AutomationProperties.SetName(typeLocation, "Type a location");
            AutomationProperties.SetName(_typedLocation, "Captured location to go to");
            AutomationProperties.SetHelpText(_typedLocation, "Enter goes to this folder or entry of the analysis; Esc returns to the breadcrumbs.");
            _typedLocation.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.KeyModifiers != KeyModifiers.None) return;
                if (e.Key == Key.Escape) { e.Handled = true; HideTypedLocation(); }
                else if (e.Key == Key.Enter) { e.Handled = true; GoToTypedLocation(); }
            }, RoutingStrategies.Tunnel);
            _typedLocation.LostFocus += (_, _) => { if (_typedLocation.IsVisible) HideTypedLocation(focusTrail: false); };
            var trail = new Grid { Children = { _breadcrumbs, _typedLocation } };
            var navigation = new DockPanel { Children = { scopeHistory, typeLocation, trail } };
            DockPanel.SetDock(scopeHistory, Dock.Left); DockPanel.SetDock(typeLocation, Dock.Right); _dataControls.Add(navigation);
            nav.Children.Add(_mode); nav.Children.Add(_group); nav.Children.Add(_metric);
            _searchOptions.Commands.Children.Add(_case);
            nav.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _query, _searchOptions } });
            nav.Children.Add(_rootFilter);
            _scanControls.Children.Add(_pause); _scanControls.Children.Add(_stop);
            _rescanHelp.Child = _rescan; FocusFrameWhileOff(_rescanHelp, _rescan); _scanSlot.Children.Add(_scanControls); _scanSlot.Children.Add(_rescanHelp); nav.Children.Add(_scanSlot);
            _scanSlot.SizeChanged += (_, change) =>
            {
                if (change.NewSize.Width <= _scanSlotWidth) return;
                _scanSlotWidth = change.NewSize.Width; _scanSlot.MinWidth = _scanSlotWidth;
            };
            AutomationProperties.SetName(_rescanHelp, "Rescan all locations");
            _rescan.Click += async (_, _) => await RescanAllAsync();
            AddBranchRefreshControls(nav);
            AddRecipeControls(_analysisActions.Commands);
            AutomationProperties.SetName(_metric, "Analysis metric");
            AutomationProperties.SetName(_group, "Analysis grouping");
            ToolTip.SetTip(_group, new RichTip("Group captured measurements", detail: "Explore by captured folders, file type, extension, modification age or location. Shared charges are counted once. Changing grouping keeps marks and the review basket."));
            _inspect = ActionButton("Inspect selection", () => _ = InspectAsync(), "Open full selection details and actions, including on a narrow screen.");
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
            _analysisActions.Commands.Children.Add(ActionButton("Copy summary", () => _ = CopyCapturedTextAsync(($"{_scope.Text}\n{Model.ScopeSummary}\n{_coverage.Text}", ""), "the summary"),
                "Copy the displayed scope, totals and measurement coverage as text."));
            var history = ActionButton("History…", () => _ = ShowHistoryAsync(), "Browse, open, pin and review removal of this profile's rolling analysis history.");
            // M-16: without a FileCat profile there is no history to browse, so the command is not offered.
            history.IsVisible = Model.HistoryServices is not null; _analysisActions.Commands.Children.Add(history);
            _openComparison = ActionButton("Open comparison…", () => _ = OpenComparisonSavedAsync(), "Open both captured inventories and saved comparison settings from this private profile. Sources remain disconnected.");
            _compare = ActionButton("Compare…", () => _ = CompareAsync(), "Compare the entire captured revision with a saved inventory. Opening and comparison remain offline.");
            nav.Children.Add(_compare);
            _markMenu.Commands.Children.Add(_markMatches);
            nav.Children.Add(_markMenu); nav.Children.Add(_analysisActions); nav.Children.Add(_inspect);
            CompactWith(_save, CommandIds.SaveWorkspace); CompactWith(_compare, CommandIds.CompareDirectories); CompactWith(_rescan, CommandIds.Refresh);
            CompactWith(_markMenu, CommandIds.MarkSelectMask); CompactWith(_analysisActions, CommandIds.ContextMenu); CompactWith(_inspect, CommandIds.Properties);
            _resultResourceLimits = window.ResourceLimitsButton(scratchDirectory, () => Model.ScratchReservedBytes);
            _analysisActions.Commands.Children.Add(_resultResourceLimits);
            // Permanent notices live in the details (H-01, M-03): coverage details and its notes carry them.
            _coverageDetails = window.CoverageDetails(() => string.Join("\n", new[] { _coverage.Text, _folderExclusionDetail,
                Model.Tree?.ComponentCoverageDescription, _resultNotice.Text, Model.RuntimeChangeHints() }.Where(part => !string.IsNullOrEmpty(part))), unreadAsync: UnreadItemsListAsync);
            _searchOptions.Commands.Children.Add(ActionButton("Clear filter", () =>
            {
                Model.ShowUnknownFilterResults = false; _query.Text = ""; _filterTimer.Stop(); Model.Query = ""; Model.PanelFilter = null; _ = Model.RebuildAsync(true);
            }, "Remove the display query; scan boundaries remain captured."));
            AutomationProperties.SetName(_breadcrumbs, "Analysis location breadcrumbs");
            _volumeCapacityRibbon = window.VolumeCapacityRibbon(() => Model.VolumeCapacities, () => Model.Tree?.Snapshot.Roots ?? [],
                FullVolumeAllocation, CurrentAnalysisCapacityContext);
            foreach (var link in new[] { _coverageDetails, _volumeCapacityRibbon, _noticeChip }) link.Classes.Add("analysisLink");
            _noticeChip.Classes.Add("warning");
            _noticeChip.Click += (_, _) => _coverageDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var toolbar = new StackPanel { Spacing = 4, Children = { nav, _setupActions, _error } };
            AddRecordedResultControls(toolbar);
            toolbar.Children.Add(_runtimeChangeHint);
            _dataControls.AddRange([_mode, _metric, _group, _pause, _inspect, _save, _compare, _markMenu, _summary,
                _coverageHeadline, _analysisActions, _coverageDetails, _query, _searchOptions]);
            _toolbarViewport = AnalysisControlsViewport(toolbar);
            _coverageStatus = new ReadingStatus(_coverageHeadline);
            AutomationProperties.SetAutomationId(_scope, "AnalysisReadingScope");
            AutomationProperties.SetAutomationId(_summary, "AnalysisReadingAmount");
            AutomationProperties.SetAutomationId(_coverageHeadline, "AnalysisReadingCoverage");
            // One summary line: where, how much, how complete, and links to the details.
            _scope.MaxLines = 1; _scope.TextWrapping = TextWrapping.NoWrap; _scope.TextTrimming = TextTrimming.CharacterEllipsis;
            _scope.FontWeight = FontWeight.SemiBold; _scope.VerticalAlignment = VerticalAlignment.Center; _scope.MaxWidth = 420;
            _summary.TextWrapping = TextWrapping.NoWrap; _summary.VerticalAlignment = VerticalAlignment.Center;
            _scanProgress.Children.Add(_scanProgressBar); _scanProgress.Children.Add(_scanProgressText);
            AutomationProperties.SetName(_scanProgress, "Scan progress"); AutomationProperties.SetName(_scanProgressBar, "Scan progress");
            AutomationProperties.SetLiveSetting(_scanProgressText, AutomationLiveSetting.Off);
            ToolTip.SetTip(_scanProgress, new RichTip("Scan progress", detail: ScanProgressHelp));
            _scanTicker.Tick += (_, _) => { RefreshScanProgress(); ReserveScanReadings(); };
            var qualifications = new ReservedWrapPanel { ItemSpacing = 10, LineSpacing = 2,
                Children = { _scope, _summary, _scanProgress, _coverageStatus, _summaryDetails, _folderBoundaryCounts, _panelFilterStatus, _noticeChip, _unknown, _coverageDetails, _volumeCapacityRibbon } };
            foreach (var child in qualifications.Children) child.VerticalAlignment = VerticalAlignment.Center;
            _viewSummary = ReadingSurface(qualifications, new Thickness(7, 2), new Thickness(2, 0, 0, 0), "Accent");
            var header = new StackPanel { Margin = new Thickness(10, 0, 10, 2), Spacing = 3, Classes = { "analysisHeader" }, Children = { navigation, _viewSummary, _toolbarViewport } };
            Grid.SetRow(header, 1); Children.Add(header);
            // M-01: the color choice sits with the legend, a strip of named swatches above the chart.
            _color.MinWidth = 0;
            var legendStrip = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Children = { _color, _legend } };
            DockPanel.SetDock(_color, Dock.Left); _legend.Margin = new Thickness(8, 0, 0, 0);
            _chartHost.RowDefinitions = new RowDefinitions("Auto,*");
            Grid.SetRow(_treemap, 1); Grid.SetRow(_sunburst, 1);
            _chartHost.Children.Add(legendStrip); _chartHost.Children.Add(_treemap); _chartHost.Children.Add(_sunburst); _explorer.Children.Add(_chartHost);
            // A named Tab stop that shows its focus; Up/Down resize as a drag does, and the share is kept either way.
            var splitter = new GridSplitter
            {
                Height = 5, ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch,
                Classes = { "resizeBoundary" },
            };
            AutomationProperties.SetName(splitter, "Boundary between chart and table");
            AutomationProperties.SetHelpText(splitter, "Up and Down arrows make the chart smaller or larger.");
            Grid.SetRow(splitter, 1); _explorer.Children.Add(splitter);
            void KeepChartShare()
            {
                double chart = _explorer.RowDefinitions[0].ActualHeight, table = _explorer.RowDefinitions[2].ActualHeight;
                if (chart + table > 0) _window.ChartShare = Math.Clamp(chart / (chart + table), .1, .9);
                ApplySplit(tableOnly: false);
            }
            splitter.DragCompleted += (_, _) => KeepChartShare();
            splitter.KeyUp += (_, e) => { if (e.Key is Key.Up or Key.Down) KeepChartShare(); };
            _list.ItemTemplate = new FuncDataTemplate<AnalysisTreeItem>((item, _) => item is null ? new Border() : Row(item));
            _list.SelectionChanged += (_, _) => { if (!_updating && _list.SelectedItem is AnalysisTreeItem item) Model.Focus(item.Key); };
            _list.RowState = item => item is AnalysisTreeItem row ? Model.TableRow(row) : null;
            _list.ExpandRow = (item, open) => { if (item is AnalysisTreeItem row) Model.SetExpanded(row.Key, open); };
            ConfigureTableSelection();
            // ListBox (or a focused mark checkbox) consumes Enter/Space before the window's bubble
            // route. Resolve the analyzer keymap first, preserving editor and overlay guards.
            _list.AddHandler(KeyDownEvent, (_, e) =>
            {
                // A focused mark checkbox owns Space's press/release cycle. Routing its
                // keydown as well would toggle once here and again on the button's keyup.
                if (e.Key == Key.Space && _window.FocusManager?.GetFocusedElement() is CheckBox) return;
                // I-03: Right opens a folder row, then goes to its first row; Left closes it, then goes to its folder's row.
                if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None && !_window._dialogs.IsOpen && TreeKey(e.Key == Key.Right))
                { e.Handled = true; return; }
                // M-23: any key the keymap gives a Disk usage command (Alt+Left, a remapped Mark…) reaches the tab before
                // the list uses it for its own navigation.
                if (e.Key is Key.Enter or Key.Space || _window.ResolveAnalysisKey(e, CommandContext.DiskSpace) is not null) HandleKeys(e);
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
            // M-07: the share of the level sits beside the measure it divides.
            string[] headings = ["Mark", "Name", "Measure", "% of parent", "File size", "Files", "State"];
            // I-03: every column orders the table; a share orders as the amount it divides, within each folder.
            AnalysisTableSort?[] orders = [null, AnalysisTableSort.Name, AnalysisTableSort.ActiveMetric, AnalysisTableSort.ActiveMetric, AnalysisTableSort.FileSize, AnalysisTableSort.FilePaths, AnalysisTableSort.MeasurementState];
            for (int i = 0; i < headings.Length; i++)
            {
                var heading = ReadingLabel("Secondary", FontWeight.SemiBold);
                heading.Text = i == 0 ? "" : headings[i];
                heading.TextAlignment = i is >= 2 and <= 5 ? TextAlignment.Right : TextAlignment.Left;
                AutomationProperties.SetName(heading, headings[i]);
                Control cell = heading;
                if (orders[i] is { } order)
                {
                    // M-01: a click on a column header orders the table by it; a second click reverses the order.
                    var sort = new Button
                    {
                        Content = heading, Padding = default, MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = default,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = i is >= 2 and <= 5 ? HorizontalAlignment.Right : HorizontalAlignment.Left
                    };
                    AutomationProperties.SetName(sort, "Order by " + headings[i]);
                    ToolTip.SetTip(sort, new RichTip("Order by " + headings[i], detail: "Click again to reverse the order. Numeric sorting uses exact recorded integers; missing values follow known amounts either way, and partial amounts rank by their known subtotal. Charts keep their accounting order."));
                    sort.Click += (_, _) => SortBy(order);
                    _sortHeaders.Add((order, sort, heading, headings[i]));
                    cell = sort;
                }
                Grid.SetColumn(cell, i); _tableHeader.Children.Add(cell);
            }
            _tableHeader.WideChanged += RefreshSortHeaders;
            // H-01: a compact row pitch (at most 28 px at the default size) leaves room for more rows.
            _list.Styles.Add(new Avalonia.Styling.Style(selector => Avalonia.Styling.Selectors.OfType<ListBoxItem>(selector))
            { Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(4, 1)), new Avalonia.Styling.Setter(MinHeightProperty, 0d) } });
            _table.Children.Add(ReadingSurface(_tableHeader, default, new Thickness(0, 0, 0, 1)));
            Grid.SetRow(_list, 1); _table.Children.Add(_list);
            Grid.SetRow(_table, 2); _explorer.Children.Add(_table);
            var inspectorHeading = SectionLabel("Selection inspector");
            // M-03: the safety qualifier is the heading's tooltip, not a line under every entry.
            ToolTip.SetTip(inspectorHeading, "Recorded observations, not live files: acting on an entry first reviews its current state.");
            _inspectorPanel.Children.Add(inspectorHeading);
            _inspectorPanel.Children.Add(_selectionReading);
            _measurementDetails.Content = _inspectorExact;
            _inspectorPanel.Children.Add(_measurementDetails);
            // M-01: the inspector's actions are one compact row, Preview and Reveal in panel first as its primary buttons.
            var inspectorActions = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
            _previewFile.Click += (_, _) => _ = PreviewFocusedAsync();
            _previewFile.Classes.Add("primary"); inspectorActions.Children.Add(_previewFile);
            _revealInPanel.Click += (_, _) => _ = RevealFocusedPathAsync(FocusedRevealPath, Model.Tree?.Snapshot.Identity);
            _revealInPanel.Classes.Add("primary"); inspectorActions.Children.Add(_revealInPanel);
            _bindCurrentSource.Click += (_, _) => { if (RecordedChoice() is { } choice) _ = BindRecordedSourceAsync(choice); };
            inspectorActions.Children.Add(_bindCurrentSource);
            _copyPath = ActionButton("Copy path", () => _ = CopyCapturedTextAsync(Model.FocusedClipboardPath(), "the path"), "Copy the selected path as literal text.");
            inspectorActions.Children.Add(_copyPath);
            _copyDetails = ActionButton("Copy details", () => _ = CopyCapturedTextAsync(($"{_selectionReading.PlainText}\n\n{_inspectorExact.Text}", ""), "the details"), "Copy the selection explanation and exact captured measurements.");
            inspectorActions.Children.Add(_copyDetails);
            _showHierarchy = ActionButton("Show in captured folder", () => _ = Model.ShowFocusedInHierarchyAsync(), "Show this observed entry in the captured folder hierarchy. This does not open or reconnect its current filesystem location.");
            inspectorActions.Children.Add(_showHierarchy);
            _markMembers = ActionButton("Mark current members", Model.MarkCurrentMembers, "Capture this group's current real members. Future observations are not selected.");
            inspectorActions.Children.Add(_markMembers);
            _addToReview = ActionButton("Add to review basket", Model.StageSelection, AddToBasketHelp);
            inspectorActions.Children.Add(_addToReview);
            _inspectorPanel.Children.Add(inspectorActions);
            _inspectorScroll = new ScrollViewer { Content = _inspectorPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var inspectorSurface = ReadingSurface(_inspectorScroll, default, new Thickness(1, 0, 0, 0));
            Grid.SetColumn(inspectorSurface, 1); Grid.SetRowSpan(inspectorSurface, 3); _explorer.Children.Add(inspectorSurface);
            Grid.SetRow(_explorer, 2); Children.Add(_explorer);
            _basketHost.Children.Add(_basket);
            AddMemorySelectionControls();
            AddEntryMenus();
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
            _start.Click += async (_, _) => await StartFromSetupAsync();
            _pause.Click += (_, _) => Model.PauseOrResume(); _stop.Click += (_, _) => Model.Stop();
            _mode.SelectionChanged += (_, _) => { Model.Chart = _mode.SelectedIndex switch { 1 => "Sunburst", 2 => "Table", _ => "Treemap" }; Refresh(); };
            _color.SelectionChanged += (_, _) => { Model.ColorDimension = (AnalysisColorDimension)Math.Clamp(_color.SelectedIndex, 0, 2); Refresh(); };
            _group.SelectionChanged += (_, _) => { if (_updating || _group.SelectedIndex < 0) return; Model.Grouping = (AnalysisGroupingDimension)_group.SelectedIndex; _ = Model.RebuildAsync(true); };
            _metric.SelectionChanged += (_, _) => { if (_updating) return; Model.Metric = (AnalysisMetric)Math.Max(0, _metric.SelectedIndex); _ = Model.RebuildAsync(true); };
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
            // L-21: a tab shown again keeps its projection; it is built again only when its data changed meanwhile (a scan
            // that went on while the tab was hidden), as the timer does. A forced rebuild re-projected the whole analysis at
            // every tab switch.
            AttachedToVisualTree += (_, _) => { _timer.Start(); _ = Model.RebuildAsync(); };
            DetachedFromVisualTree += (_, _) => _timer.Stop();
            Model.Changed += Refresh;
            AutomationProperties.SetName(_list, "Ranked analysis entries"); AutomationProperties.SetName(_query, "Filter observations");
            AutomationProperties.SetName(_rootFilter, "Filter captured location"); AutomationProperties.SetName(_unknown, "Inspect uncertain query results");
            AutomationProperties.SetAutomationId(_status, "Analysis status"); AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) Refresh(); };
            // M-16: the keyboard reaches an unavailable command through its focusable frame; the status line then says why.
            AddHandler(GotFocusEvent, (_, e) =>
            {
                if (e.Source is not Border { Child: Button { IsEnabled: false } command }) return;
                string? reason = AutomationProperties.GetHelpText(command);
                if (string.IsNullOrEmpty(reason)) return;
                _statusHint = ((command.Content as string) ?? AutomationProperties.GetName(command) ?? "This command") + " is unavailable: " + reason;
                _status.Text = _statusHint;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(LostFocusEvent, (_, e) =>
            {
                if (_statusHint is null || e.Source is not Border) return;
                _statusHint = null; _status.Text = Model.Status;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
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
                // L-02: the controls viewport shows whole rows of controls, never a row cut through the middle.
                _toolbarViewport.MaxHeight = WholeRows(_toolbarViewport, controlsHeight);
                double minimum = Children.Where(c => c.IsVisible && c != _explorer).Sum(c => c.DesiredSize.Height) + (_explorer.IsVisible ? _explorer.MinHeight : 0);
                double height = Math.Max(_viewport.Bounds.Height, minimum);
                if (double.IsFinite(height) && Math.Abs(Height - height) > .5) Height = height;
            };
            return _viewport;
        }
        private void ActivateItem(string key, bool toggleMark, bool open)
        {
            // M-08, I-03: a tile drawn below the table's top level opens the folders that hold it, and its row is selected
            // there; the chart keeps its level.
            if (!open && Model.Tree is { } tree && tree.Items.ContainsKey(key) && key != Model.Selection.Scope &&
                tree.ParentOf(key) != Model.Selection.Scope && Model.RevealInTable(key))
            {
                if (toggleMark) Model.Focus(key, toggleMark: true);
                return;
            }
            Model.Focus(key, toggleMark, open);
            if (open && !InspectorFits && Model.Tree?.Items.GetValueOrDefault(key)?.Kind == AnalysisKind.File) _ = InspectAsync();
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
                {
                    var remove = row.Children.OfType<Button>().Single();
                    AutomationProperties.SetName(remove, "Remove analysis location " + (i + 1));
                    // L-12: the form keeps one row; its Remove says so rather than doing nothing.
                    Offer(remove, _rootEditors.Count <= 1 ? "The form keeps one location row. Clear it, or add another location first." : null,
                        "Remove this location before starting.");
                }
            }
        }
        /// <summary>I-09: the path box in the breadcrumb's place, holding the location shown, all of it selected.</summary>
        private void ShowTypedLocation()
        {
            if (_disposed || Model.Tree is null) return;
            _typedLocation.Text = Model.TypedLocationText();
            _breadcrumbs.IsVisible = false; _typedLocation.IsVisible = true;
            _typedLocation.Focus(NavigationMethod.Tab);
            _typedLocation.SelectAll();
        }

        private void HideTypedLocation(bool focusTrail = true)
        {
            _typedLocation.IsVisible = false; _breadcrumbs.IsVisible = true;
            if (focusTrail) _breadcrumbs.Children.OfType<Button>().LastOrDefault()?.Focus(NavigationMethod.Tab);
        }

        /// <summary>I-09: Enter in the path box: go there, or say that nothing captured is there and keep the text to correct.</summary>
        private void GoToTypedLocation()
        {
            string typed = _typedLocation.Text ?? "";
            if (Model.GoToTypedLocation(typed)) { HideTypedLocation(focusTrail: false); return; }
            Model.SetStatus("Nothing captured in this analysis is at " + AnalysisNames.Display(typed.Trim(), 240) + ".");
            _typedLocation.SelectAll();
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
                var label = new TextBlock { Text = DiskSpaceViewModel.WithoutLongPathPrefix(part.Label), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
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
            var row = new RankedColumns(header: false) { Margin = new Thickness(4, 1) };
            // H-01: the theme draws the box inside a 32 px band; the row lends it 20 px and lets the band overhang, so a
            // row stays within 28 px and the whole box shows.
            var mark = new CheckBox { IsChecked = item.NodeId is { } id && Model.Selection.Marks.Contains(id), IsEnabled = item.NodeId.HasValue,
                VerticalAlignment = VerticalAlignment.Center, MinHeight = 0, MinWidth = 0, Padding = default, Margin = new Thickness(0, -6) };
            mark.Click += (_, e) => { Model.Focus(item.Key, true); e.Handled = true; };
            void UpdateMark() => mark.IsChecked = item.NodeId is { } id && Model.Selection.Marks.Contains(id);
            mark.AttachedToVisualTree += (_, _) => Model.Changed += UpdateMark; mark.DetachedFromVisualTree += (_, _) => Model.Changed -= UpdateMark;
            row.Children.Add(mark);
            bool package = HasMacPackageName(item, Model.Tree?.Snapshot.Policy);
            string caption = AnalysisNames.Display(item.Name) + (package ? " (package)" : "");
            var metric = Model.Tree?.Projection.Metric ?? Model.Metric;
            // M-07: an icon tells folders from files; numeric cells hold numbers only, and a state shows as a badge only
            // when the row is not plainly observed.
            // I-03: a row sits indented by its depth below the scope, after its folder's open or closed arrow.
            var place = Model.TableRow(item);
            // The name gets the column's remaining width, so a long one ends in an ellipsis: a horizontal StackPanel measured
            // it unbounded and it ran over the size column (GUI audit 2026-12-17).
            var name = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(TreeIndent * (place?.Depth ?? 0), 0, 0, 0) };
            name.Children.Add(TreeExpander(item, caption, place));
            var icon = EntryIcon(item); Grid.SetColumn(icon, 1); name.Children.Add(icon);
            var label = new TextBlock { Name = "RowName", Text = caption, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 2); name.Children.Add(label);
            Grid.SetColumn(name, 1); row.Children.Add(name);
            string? amount = DiskSpaceViewModel.AmountCell(item, metric), size = DiskSpaceViewModel.SizeCell(item), files = DiskSpaceViewModel.FilesCell(item);
            int? share = place?.Share;
            // An entry of unknown size says so; one charged elsewhere or not measured has no share to show.
            string shareText = share is { } known ? DiskSpaceViewModel.ShareText(known) : item.Unknown && item.Value == 0 ? "unknown" : "";
            foreach (var (column, value) in new[] { (2, amount), (4, size), (5, files) })
            {
                var text = new TextBlock { Text = value is null ? "" : KeepMeasurementUnits(value), TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(text, column); row.Children.Add(text);
            }
            row.Children.Add(ShareCell(share, shareText));
            string? badge = DiskSpaceViewModel.StateBadge(item);
            if (badge is not null) row.Children.Add(StateBadge(badge));
            // M-19: the row reads "name, measure value, share", then what is not plain about it; its box reads "Mark name".
            AutomationProperties.SetName(mark, "Mark " + caption);
            string status = DiskSpaceViewModel.StatusText(item);
            string rowName = caption + ", " + DiskSpaceViewModel.MeasureHeading(metric) + " " + DiskSpaceViewModel.ValueText(item, metric) +
                (shareText.Length == 0 ? "" : ", " + (share is null ? "share " + shareText : shareText + " of parent")) +
                ", file size " + DiskSpaceViewModel.LogicalText(item) + ", " + DiskSpaceViewModel.FilesPhrase(item) +
                (status == "Observed" ? "" : ", " + status);
            ToolTip.SetTip(row, new RichTip(AnalysisNames.Display(item.Name, 240), detail: $"{DiskSpaceViewModel.MeasureHeading(Model.Tree?.Projection.Metric ?? Model.Metric)}: {DiskSpaceViewModel.ValueText(item, Model.Tree?.Projection.Metric ?? Model.Metric, true)}. File size: {DiskSpaceViewModel.LogicalText(item, true)}. File paths: {DiskSpaceViewModel.FilePathsText(item)}.", hints: [DiskSpaceViewModel.EntryExplanation(item) ?? (item.Unknown ? "Some measurements or namespace entries are unavailable." : "Observed metadata, not an immutable filesystem snapshot.")]));
            AutomationProperties.SetName(row, rowName); return row;
        }
        /// <summary>M-15: the chart and the table divide their height by the window's kept share, so a refresh keeps the split.</summary>
        private void ApplySplit(bool tableOnly)
        {
            var chart = tableOnly ? new GridLength(0) : new GridLength(_window.ChartShare, GridUnitType.Star);
            var table = new GridLength(tableOnly ? 1 : 1 - _window.ChartShare, GridUnitType.Star);
            if (_explorer.RowDefinitions[0].Height != chart) _explorer.RowDefinitions[0].Height = chart;
            if (_explorer.RowDefinitions[2].Height != table) _explorer.RowDefinitions[2].Height = table;
        }
        /// <summary>M-13: the summary line's scan progress; while the scan runs a timer keeps its elapsed time current.</summary>
        private void RefreshScanProgress()
        {
            var progress = _disposed ? null : Model.ScanProgress;
            bool shown = progress is not null && _viewSummary.IsVisible;
            _scanProgress.IsVisible = shown;
            if (progress is { } reading)
            {
                if (_scanProgressText.Text != reading.Text) _scanProgressText.Text = reading.Text;
                _scanProgressBar.IsVisible = reading.Percent is not null; _scanProgressBar.Value = reading.Percent ?? 0;
                AutomationProperties.SetHelpText(_scanProgress, reading.Detail);
                if (!Equals(_scanProgress.Tag, reading.Detail))
                { _scanProgress.Tag = reading.Detail; ToolTip.SetTip(_scanProgress, new RichTip("Scan progress", detail: reading.Detail + "\n\n" + ScanProgressHelp)); }
            }
            bool ticking = shown && Model.Running;
            if (ticking != _scanTicker.IsEnabled) _scanTicker.IsEnabled = ticking;
        }
        private const string ScanProgressHelp = "Files and bytes read so far, and the time spent reading. A percentage shows only when the scan covers whole volumes, against their used space; it stays below 100% until the scan finishes, because hard links, compression and sparse files can make the bytes read exceed the used space.";
        /// <summary>
        /// M-11: whether the 300 px inspector fits beside a table that still shows all of its columns at the current text
        /// size; otherwise the table keeps the width and the inspector opens as the "Inspect selection" pane.
        /// </summary>
        private bool InspectorFits
        {
            get
            {
                // The width the table does not get besides the inspector (margins, borders, the scroll bar), as laid out.
                if (_tableHeader.Bounds.Width > 0 && Bounds.Width > 0)
                    _tableOverhead = Math.Max(0, Bounds.Width - _tableHeader.Bounds.Width - (_inspectorScroll.IsVisible ? 300 : 0));
                return Bounds.Width - _tableOverhead - 300 >= RankedColumns.WideWidth(GetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty));
            }
        }
        private double _tableOverhead = 60;

        /// <summary>L-14: where the scope sits: " in Data › Projects", from the captured folders above it ("" at the top).</summary>
        private static string ScopeTrail(ImmutableArray<AnalysisBreadcrumb> trail) => trail.IsDefaultOrEmpty || trail.Length < 2 ? ""
            : " in " + string.Join(" › ", trail.Take(trail.Length - 1).Select(part => DiskSpaceViewModel.WithoutLongPathPrefix(AnalysisNames.Display(part.Label))));

        /// <summary>L-09: the chart's "Other small items" bucket under <paramref name="key"/>: its sums, and how many entries it holds.</summary>
        private static (AnalysisTreeItem Item, int Count) OtherBucket(AnalysisTree tree, string key)
        {
            var members = tree.ChildrenOf(key);
            return (AnalysisChartControl.OtherItem(key, tree.ParentOf(key), members), members.Length);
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
                // I-02: the start view's choices stand until an analysis starts.
                _startLists.IsVisible = setupOnly; _startLists.IsEnabled = !Model.IsPreparing;
                if (_scanPanelFolder is not null) { _scanPanelFolder.IsVisible = setupOnly; _scanPanelFolder.IsEnabled = !Model.IsPreparing; }
                _folderExclusionSetup.IsEnabled = !Model.IsPreparing;
                _usePanelFilter.IsEnabled = !Model.IsPreparing;
                _usePrivateIndex.IsEnabled = !Model.IsPreparing;
                RefreshFastNtfsSetup();
                RowDefinitions[0].Height = setupOnly ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
                RowDefinitions[2].Height = setupOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                _explorer.IsVisible = _basketHost.IsVisible = !setupOnly;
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
                RefreshScanProgress();
                _components.IsEnabled = !Model.IsPreparing && Model.Phase == AnalysisPhase.Ready;
                _resolved.Text = Model.ResolvedTargets; _status.Text = _statusHint ?? Model.Status; _error.Text = Model.FilterError; _error.IsVisible = Model.FilterError is not null;
                Offer(_pause, Model.CanPause ? null : Model.IsPreparing ? "Pause is available once the scan has started." : "This scan cannot pause now.");
                _stop.IsEnabled = Model.Running || Model.IsPreparing;
                _pause.IsVisible = Model.Running || Model.CanPause;
                _scanControls.IsVisible = _pause.IsVisible || _stop.IsVisible;
                _rescanHelp.IsVisible = !setupOnly && !_scanControls.IsVisible;
                if (Bounds.Width != _scanSlotWindowWidth) { _scanSlotWindowWidth = Bounds.Width; _scanSlotWidth = 0; _scanSlot.MinWidth = 0; }
                RefreshRescanAvailability();
                // M-16: each disabled command says why.
                Offer(_save, _persistenceBusy ? PersistenceBusy : Model.SaveRefusal);
                Offer(_openSaved, _persistenceBusy ? PersistenceBusy : Model.PrivateStorageRefusal);
                Offer(_importExternal, _persistenceBusy ? PersistenceBusy : Model.HistoryServices is not { Io.IsStopped: false } ? "FileCat is stopping its storage work." :
                    _actualWork.HasUnconfirmedClose ? "Closing a source could not be confirmed. Keep these observations and restart FileCat." : null);
                _exportExternal.IsVisible = _exportReport.IsVisible = !setupOnly && Model.HistoryServices is not null;
                string? exportRefusal = _persistenceBusy ? PersistenceBusy : _actualWork.HasUnconfirmedClose
                    ? "Closing a source could not be confirmed. Keep these observations and restart FileCat." : Model.ExportRefusal;
                Offer(_exportExternal, exportRefusal);
                Offer(_exportReport, IsComparison ? "A comparison exports from its own Export menu." : exportRefusal);
                Offer(_compare, _persistenceBusy ? PersistenceBusy : Model.CompareRefusal);
                RefreshComparisonPersistence();
                _stop.Content = Model.IsPreparing ? "Stop binding" : "Stop";
                _pause.Content = Model.Phase is AnalysisPhase.Paused or AnalysisPhase.Pausing ? "Resume" : "Pause";
                var tree = Model.Tree;
                _panelFilterStatus.IsVisible = Model.PanelFilter is not null || Model.PanelFilterApplied;
                _panelFilterStatus.Text = Model.PanelFilterApplied ? "Panel filter active" : Model.Running
                    ? "Panel filter will apply after the scan" : "Preparing panel filter";
                _group.SelectedIndex = (int)Model.Grouping;
                _showHierarchy.IsVisible = tree?.GroupingDimension is not null and not AnalysisGroupingDimension.FolderHierarchy;
                Offer(_showHierarchy, tree?.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.NodeId is not null ? null
                    : "Select an observed entry; a group has no single captured folder.");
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
                _scope.Text = DiskSpaceViewModel.WithoutLongPathPrefix(AnalysisNames.Display(scopeName));
                // L-14: the heading may be cut; its tooltip and accessible name give it whole, with the captured folders that hold it.
                string fullScope = tree is null ? "" : _scope.Text + ScopeTrail(Model.Breadcrumbs);
                if (!Equals(_scope.Tag, fullScope))
                {
                    _scope.Tag = fullScope;
                    ToolTip.SetTip(_scope, fullScope.Length == 0 ? null : new RichTip(_scope.Text, detail: fullScope));
                    AutomationProperties.SetName(_scope, fullScope.Length == 0 ? null : "Scope: " + fullScope);
                }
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
                bool coverageWarning = false;
                _coverageHeadline.Text = tree is null ? "" : CoverageReading(tree, compact, out coverageWarning);
                _coverageStatus.IsVisible = tree is not null;
                _coverageStatus.SetWarning(tree is not null && (coverageWarning || tree.Projection.IncludesUnknownFilterResults));
                _coverageDetails.IsVisible = tree is not null;
                string? incompatible = tree?.Projection.Totals.CompatibleBasis == false
                    ? "These locations report different allocation components. Choose one location to view its On disk total."
                    : null;
                _resultNotice.Text = string.Join("\n", new[] { incompatible, Model.AcquisitionWarning, Model.ContinuityNotice }.OfType<string>());
                // H-01, M-03: notices are kept in the coverage details; a warning that changes how the totals read shows as one chip.
                string? warning = incompatible ?? Model.AcquisitionWarning ?? Model.ContinuityNotice;
                _noticeChip.IsVisible = tree is not null && warning is not null;
                _noticeChip.Content = incompatible is not null ? "Allocation bases differ" : Model.AcquisitionWarningTitle ?? "Comparison by recorded paths";
                ToolTip.SetTip(_noticeChip, _resultNotice.Text); AutomationProperties.SetHelpText(_noticeChip, _resultNotice.Text);
                int folderRules = tree is null ? 0 : AnalysisFolderExclusions.RuleCount(tree.Snapshot.Policy);
                _folderBoundaryCounts.IsVisible = folderRules != 0;
                ulong skipped = tree?.Snapshot.BoundaryTotals.GetValueOrDefault(AnalysisBoundaryKind.FolderExclusion) ?? 0;
                _folderExclusionDetail = folderRules == 0 ? "" : $"Folder exclusion rules: {folderRules:N0}. Folders skipped: {skipped:N0}.";
                _folderBoundaryCounts.Text = compact ? $"Folders skipped: {skipped:N0}" : _folderExclusionDetail;
                _folderBoundaryBound = compact ? $"Folders skipped: {CountBound:N0}" : $"Folder exclusion rules: {folderRules:N0}. Folders skipped: {CountBound:N0}.";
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
                    // M-20: a query that cannot be parsed never becomes the shown filter; the headline gives its error, not "applying".
                    if (Model.FilterError is { } filterError)
                    {
                        _coverageHeadline.Text += " · " + AnalysisNames.Display(filterError, 90);
                        _coverage.Text += " " + filterError + " The previous valid filter remains displayed.";
                    }
                    else if (tree.Projection.FilterText != Model.Query)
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
                ReserveScanReadings();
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
                RefreshSortHeaders();
                if (tree is not null)
                {
                    _legend.SetView(Model.ColorDimension, tree.ObservedUtc);
                    _treemap.SetView(tree, Model.Selection.Scope, Model.Selection.Focus, Model.Selection.Marks, Model.ColorDimension);
                    _sunburst.SetView(tree, Model.Selection.Scope, Model.Selection.Focus, Model.Selection.Marks, Model.ColorDimension);
                    var selected = tree.Items.GetValueOrDefault(Model.Selection.Focus ?? "");
                    // L-09: the chart's "Other small items" is no entry of the tree; the inspector shows its sums, and says what
                    // it holds and what its commands do, as the private-index view does.
                    (AnalysisTreeItem Item, int Count)? bucket = selected is null && Model.Selection.Focus is { } focusKey &&
                        focusKey.StartsWith("other:", StringComparison.Ordinal) ? OtherBucket(tree, focusKey) : null;
                    _bindCurrentSource.IsVisible = RecordedChoice() is not null;
                    Offer(_copyDetails, selected is null && bucket is null ? "Select an entry in the chart or the table first." : null);
                    _measurementDetails.IsVisible = (selected ?? bucket?.Item) is not null;
                    _inspectorExact.Text = (selected ?? bucket?.Item) is { } inspected ? DiskSpaceViewModel.InspectorExactMeasurements(inspected, tree.Projection.Metric) : "";
                    var displayPath = Model.FocusedDisplayPath(out var boundary);
                    if (bucket is { } other) _selectionReading.Show(other.Item, tree.Projection.Metric, OtherBucketNotes(other.Count));
                    else _selectionReading.Show(selected, tree.Projection.Metric,
                        selected is null ? "Choose an entry in either chart or the table to inspect it." :
                        (DiskSpaceViewModel.StatusText(selected) + "\n" +
                        (boundary is not null ? boundary + "\n" : "") +
                        (HasMacPackageName(selected, tree.Snapshot.Policy) ? MacPackageContents(tree.Snapshot.Policy) + "\n" : "") + displayPath +
                        "\n" +
                        (selected.NameEvidence is { } evidence ? evidence + "\n" : "") +
                        (selected.IdentityUnverified > 0 ? $"Identity-unverified path bytes: {selected.IdentityUnverified}. Aliases may be counted more than once.\n" : "") +
                        (selected.SharedElsewhere ? (selected.ChargeLocation ?? "Shared objects are charged once at their common parent.") + " Removing one alias does not promise free space.\n" : "") +
                        (tree.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && selected.Synthetic ? $"Current captured members: {selected.Members.Length:N0}. Mark current members captures these paths; future observations are not selected.\n" : "") +
                        (selected.Unknown ? "Some requested measurements or namespace entries are unknown.\n" : "")).TrimEnd('\n'));
                }
                RefreshMemorySelection();
                bool tableOnly = _mode.SelectedIndex == 2 || Bounds.Width < 640;
                // L-02: below 640 px only the table shows, so the chart view choice is unavailable, and says why.
                bool narrow = Bounds.Width > 0 && Bounds.Width < 640;
                if (_mode.IsEnabled == narrow)
                {
                    _mode.IsEnabled = !narrow;
                    const string narrowReason = "The chart needs a window at least 640 px wide; a narrow window shows the table.";
                    AutomationProperties.SetHelpText(_mode, narrow ? narrowReason : null);
                    ToolTip.SetShowOnDisabled(_mode, true);
                    ToolTip.SetTip(_mode, narrow ? new RichTip("Chart view", detail: "Unavailable: " + narrowReason) : null);
                }
                ApplyCompactToolbar(Bounds.Width > 0 && Bounds.Width < 640);
                _legend.IsVisible = tree is not null && !tableOnly;
                _chartHost.IsVisible = !tableOnly; _treemap.IsVisible = _mode.SelectedIndex == 0; _sunburst.IsVisible = _mode.SelectedIndex == 1;
                ApplySplit(tableOnly);
                _explorer.RowDefinitions[1].Height = tableOnly ? new GridLength(0) : GridLength.Auto;
                // M-11: the inspector takes its 300 px only when the table keeps every column beside it.
                bool inspector = InspectorFits;
                _inspectorScroll.IsVisible = inspector; _explorer.ColumnDefinitions[1].Width = inspector ? new GridLength(300) : new GridLength(0);
                _inspect.IsVisible = !setupOnly && !inspector; Offer(_inspect, tree is null ? "Wait until the first results are shown." : null);
                // L-04: a setup tab takes its scope's name once its scan shows results.
                _window.RefreshTabName(this);
            }
            finally { _updating = false; }
        }
        /// <param name="what">What is copied, for the status line's confirmation (L-17): "the path", "the details".</param>
        private async Task CopyCapturedTextAsync((string? Text, string Refusal) captured, string what)
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            if (captured.Text is not { } text) Model.SetStatus(captured.Refusal);
            else if (_window.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                // L-17: the status line says that the clipboard changed, and with what.
                if (!_disposed) Model.SetStatus(CopiedMessage(what));
            }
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
                ActionButton("Copy path", () => _ = CopyCapturedTextAsync(clipboardPath, "the path"), "Copy the literal observation path shown here."));
            if (Model.Tree?.Items.ContainsKey(Model.Selection.Focus ?? "") == true)
                body.Children.Add(ActionButton("Copy details", () => _ = CopyCapturedTextAsync(($"{displayedDetails}\n\n{exactDetails}", ""), "the details"), "Copy the selection explanation and exact captured measurements."));
            if (Model.Tree?.GroupingDimension != AnalysisGroupingDimension.FolderHierarchy && Model.Tree?.Items.GetValueOrDefault(Model.Selection.Focus ?? "")?.NodeId is not null)
                body.Children.Add(ActionButton("Show in captured folder", () => { _ = Model.ShowFocusedInHierarchyAsync(); closer.Close(true); }, "Navigate within these captured observations; the live source is not opened."));
            body.Children.Add(ActionButton("Mark current members", Model.MarkCurrentMembers, "Capture current real members; future observations are not selected."));
            body.Children.Add(ActionButton("Add to review basket", Model.StageSelection, AddToBasketHelp));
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
            try { await _window._dialogs.ShowCustomAsync("Selection inspector", body, [new DialogButton("Close", true, IsDefault: true, IsCancel: true)], closer: closer); }
            finally { Model.Interaction(false); }
            if (previewRequested) await PreviewAsync(path, reviewIdentity);
            else if (revealRequested) await RevealFocusedPathAsync(revealPath, reviewIdentity);
            else if (bindRequested is not null) await BindRecordedSourceAsync(bindRequested);
        }
        public bool TryNavigateHistory(bool forward)
        {
            if (IsComparison || (forward ? Model.Selection.ForwardScope : Model.Selection.BackScope) is null) return false;
            if (forward) Model.Forward();
            else Model.Back();
            return true;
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
            // The window has already applied Esc and the close key, as for every tab kind (H-03).
            string? command = _window.ResolveAnalysisKey(e, CommandContext.DiskSpace);
            bool editor = _window.FocusManager?.GetFocusedElement() is TextBox;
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
            if (_disposed) return; _disposed = true; _timer.Stop(); _filterTimer.Stop(); _scanTicker.Stop(); Model.Changed -= Refresh; _startViewLoad?.Cancel();
            _markReviewCloser?.Close(null);
            _deferredReviewCloser?.Close(null);
            var actualWork = _actualWork.CloseAsync();
            _treemap.Clear(); _sunburst.Clear(); _list.ItemsSource = null; ReleaseComparisonView(); Model.Dispose();
            _window.TrackIndexedClose(Task.WhenAll(Model.CloseCompletion, actualWork), _admission);
        }
    }

    /// <summary>
    /// L-23: the one selection model of both views, said once where the counts show: the focused entry is what the inspector
    /// shows; marks are what the review commands act on (the focused entry when nothing is marked); the review basket is a
    /// kept copy of marks for later, which only its own commands change.
    /// </summary>
    internal const string SelectionModelHelp = "The focused entry is the one the inspector shows. Marked entries are what Review cleanup, " +
        "Show selection in results and the other review commands act on; with nothing marked they act on the focused entry. " +
        "The review basket keeps a copy of marks for later: Add to review basket fills it, and only its own commands change it.";

    /// <summary>L-23: what Add to review basket does, in both views.</summary>
    internal const string AddToBasketHelp = "Add the current marks, or the focused real entry when no paths are marked, to the review basket. " +
        "Later filtering and navigation do not change this membership.";

    /// <summary>L-23: the selection counts, in the same words and order in both views.</summary>
    internal static string SelectionCounts(int marked, int basket) => $"{marked:N0} marked · {basket:N0} in review basket.";

    /// <summary>L-17: the status line's confirmation of a copy ("Copied the path to the clipboard.").</summary>
    internal static string CopiedMessage(string what) => "Copied " + what + " to the clipboard.";

    /// <summary>L-09: what the chart's "Other small items" bucket is, and what its commands do (it is no file or folder).</summary>
    internal static string OtherBucketNotes(int count) =>
        $"{count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} {(count == 1 ? "entry" : "entries")} of this folder, each too small to draw on its own, summed in the chart. " +
        "This is no file or folder: Enter or a double-click shows the entries in the chart and the table, and Mark current members marks these entries only.";
}
