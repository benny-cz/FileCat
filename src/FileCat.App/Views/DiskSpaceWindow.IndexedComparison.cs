using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    /// <summary>The shown comparison tab's count of row inspections, for tests (H-05).</summary>
    internal int? SelectedComparisonInspections => _tabs.SelectedIndex is int index && index >= 0 && index < _sessions.Count &&
        _sessions[index] is IndexedComparisonView view ? view.InspectionsStarted : null;
    /// <summary>Whether any comparison tab is reading, for tests (H-05).</summary>
    internal bool ComparisonReading => _sessions.OfType<IndexedComparisonView>().Any(view => view.Reading);
    /// <summary>The shown comparison tab's displayed metric, for tests (review round 1, #4).</summary>
    internal AnalysisMetric? SelectedComparisonMetric => _tabs.SelectedIndex is int index && index >= 0 && index < _sessions.Count &&
        _sessions[index] is IndexedComparisonView view ? view.PublishedMetric : null;

    private static bool CanCopyDisplayedComparisonPath(string? path) => path is { Length: > 0 } && path != AnalysisReportLineage.TooLong &&
        System.Text.Encoding.UTF8.GetByteCount(path) <= AnalysisLimits.LocatorBytes;

    private static void UpdateComparisonPathCopy(Button button, string? path, bool ready = true)
    {
        bool available = CanCopyDisplayedComparisonPath(path);
        button.IsEnabled = ready && available;
        string help = available ? "Copy the displayed recorded path, including any filename escapes."
            : path is null ? "Select an observed path to copy its displayed text."
            : "The displayed path exceeds the clipboard limit. The inventory retains its raw names.";
        if (Equals(button.Tag, help)) return;
        button.Tag = help;
        AutomationProperties.SetHelpText(button, help);
        ToolTip.SetTip(button, new FileCat.App.Controls.RichTip("Copy displayed path", detail: help));
    }

    internal delegate Task<AnalysisIndexedComparison> IndexedComparisonBuilder(AnalysisDatasetLease previous, AnalysisDatasetLease current,
        AnalysisMetric metric, IReadOnlyDictionary<string, string>? structuralRoots, CancellationToken cancellation);

    internal async Task<bool> AddIndexedComparisonSessionAsync(AnalysisDatasetLease previous, AnalysisDatasetLease current,
        AnalysisMetric metric, IReadOnlyDictionary<string, string>? structuralRoots = null, string? previousName = null,
        CancellationToken cancellation = default, Func<AnalysisComparisonCompatibility, Task<bool>>? reviewLimited = null,
        IndexedComparisonBuilder? compare = null, AppServices? services = null)
    {
        Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(_closed, this);
        if (AnalysisIndexedComparison.IndexCapacityRefusal is { } refusal) throw new InvalidOperationException(refusal);
        AnalysisSessionAdmission.Slot? admission = _admissionPool.Acquire();
        if (_pendingIndexed++ == 0) _indexedIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AnalysisDatasetLease? a = null, b = null; AnalysisIndexedComparison? result = null;
        Exception? unconfirmed = null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _indexedLifetime.Token);
        try
        {
            compare ??= static (old, now, selected, roots, token) => now.CompareIndexedAsync(old, selected, roots, token);
            // Own the exact revisions independently of both originating tabs and catalog handles.
            var mapping = structuralRoots?.ToImmutableDictionary(StringComparer.Ordinal);
            a = await previous.RetainAsync(linked.Token); b = await current.RetainAsync(linked.Token);
            result = await compare(a, b, metric, mapping, linked.Token);
            if (!result.Compatibility.ComparableTotals && reviewLimited is not null && !await reviewLimited(result.Compatibility)) return false;
            var page = await IndexedComparisonView.ReadPageAsync(result, 0, linked.Token);
            linked.Token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_closed, this);
            var view = new IndexedComparisonView(this, admission, a, b, result, mapping, previousName, page, compare, services);
            a = b = null; result = null; admission = null;
            try { AddView(view); } catch { view.Dispose(); throw; }
            return true;
        }
        catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error)) { unconfirmed = error; throw; }
        finally
        {
            try
            {
                var close = ClosePreparedAsync();
                try { if (admission is not null) await admission.CloseAfterAsync(close); else await close; }
                catch (Exception error) when (AnalysisCloseUnconfirmedException.IsPresent(error)) { RecordIndexedCloseFailure(error); throw; }
            }
            finally
            {
                if (--_pendingIndexed == 0) { _indexedIdle.TrySetResult(); if (_closed) _indexedLifetime.Dispose(); else CloseIfLeftEmpty(); }
            }
        }
        async Task ClosePreparedAsync()
        {
            Exception? failure = unconfirmed;
            try { await AnalysisIndexedComparison.CloseAsync(result, b, a); }
            catch (Exception error) { failure = AnalysisViewWork.PreserveCloseFailure(failure, new AnalysisCloseUnconfirmedException(error)); }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed partial class IndexedComparisonView : StackPanel, IAnalysisSessionView
    {
        private const int PageSize = 32;
        private readonly DiskSpaceWindow _window;
        private readonly AnalysisSessionAdmission.Slot _admission;
        private readonly AnalysisDatasetLease _previousSource, _currentSource;
        private readonly ImmutableDictionary<string, string>? _mapping;
        private readonly IndexedComparisonBuilder _compare;
        private readonly AppServices? _services;
        private readonly string _previousLabel;
        private readonly ImmutableDictionary<string, string>? _previousRootIds, _currentRootIds;
        private readonly AnalysisViewWork _work = new();
        private readonly CancellationTokenSource _lifetime = new();
        private AnalysisIndexedComparison? _result;
        private AnalysisIndexedComparison.Query? _queryResult;
        private AnalysisComparisonView _applied;
        private readonly ComboBox _metric = new() { ItemsSource = new[] { "File size", "Unique file size", "On disk — reported", "Files" }, MinWidth = 180 };
        private readonly TextBox _queryText = new() { PlaceholderText = "Filter comparison observations…", MaxLength = AnalysisLimits.QueryBytes, MinWidth = 200 };
        private readonly ComboBox _querySide = new() { ItemsSource = new[] { "Current, otherwise Previous", "Current", "Previous", "Either side" }, SelectedIndex = 0 };
        private readonly ComboBox _cohort = new() { ItemsSource = new[] { "All changes", "Growing", "Shrinking", "Added", "Removed", "Moved / renamed", "Attribution movement", "Different observed object", "Metadata changed", "No observed metadata change", "Unknown change" }, SelectedIndex = 0 };
        private readonly ComboBox _order = new() { ItemsSource = new[] { "Absolute difference", "Relative change", "Current amount", "Recorded path" }, SelectedIndex = 0 };
        private readonly CheckBox _case = new() { Content = "Case sensitive" }, _uncertain = new() { Content = "Inspect uncertain query results" };
        private readonly TextBlock _appliedDescription = Text("");
        private readonly Button _applyView, _resetView;
        private readonly Border _growth;
        private readonly TextBlock _summary = Text(""), _compatibility = Text(""), _status = Text(""), _range = Text("");
        private readonly Button _previousPage, _nextPage, _inspect, _retry, _copyDetails;
        private readonly ListBox _rows = new() { MinHeight = 200, MaxHeight = 440, Focusable = true };
        private readonly Side _before = new(true), _after = new(false);
        private DisplayPage _page;
        private AnalysisMetric _publishedMetric;
        private AnalysisIndexedComparisonRow? _selected;
        private ulong _focusedPath;
        private bool _previousFocus;
        private DialogCloser? _reviewCloser;
        private bool _busy, _disposed, _publishing;
        /// <summary>
        /// H-05: lists, the metric and the page buttons stay enabled while a read runs, so keyboard focus stays where it is.
        /// A selection or command given meanwhile is kept (the latest one) and runs as soon as the read ends.
        /// </summary>
        private Func<Task>? _queued;
        /// <summary>How many row inspections this view has run (H-05 tests one per selected row).</summary>
        internal int InspectionsStarted { get; private set; }
        /// <summary>Whether a read runs or waits to run (lists no longer show it by being disabled, H-05).</summary>
        internal bool Reading => _busy || _queued is not null;
        internal AnalysisMetric PublishedMetric => _publishedMetric;
        internal Task CloseCompletion { get; private set; } = Task.CompletedTask;
        public bool HasTemporaryWork => !_disposed && (_busy || _work.HasUnconfirmedClose || _result is null || _savedComparisonView is null ||
            CaptureAppliedComparisonView() != _savedComparisonView || ComparisonDraftChanged());
        public bool IsComparison => true;
        public (string Scope, string? Kind) TabScope => (TabScopeName(_currentSource.Descriptor.Roots), "comparison");
        public bool HoldsResults => true;
        public IEnumerable<Control?> EscapeTargets => [_chartTreemap, _chartSunburst, _rows];
        public bool IsQuery(TextBox box) => ReferenceEquals(box, _queryText);

        internal sealed record DisplayRow(AnalysisIndexedComparisonRow Row, string PreviousName, string CurrentName, string Text);
        internal sealed record DisplayPage(AnalysisDatasetPage<AnalysisIndexedComparisonRow> Page, ImmutableArray<DisplayRow> Rows);
        private sealed class Side(bool previous)
        {
            internal readonly bool Previous = previous;
            internal readonly TextBox Details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 260 };
            internal readonly ListBox Members = new() { MinHeight = 90, MaxHeight = 220 };
            internal readonly TextBlock Range = Text("");
            internal readonly Button Back = new() { Content = "Previous members" }, Next = new() { Content = "Next members" };
            internal Button CopyPath = null!;
            internal AnalysisDatasetPage<AnalysisPathMetadata>? Page;
            internal AnalysisComparisonAccountingEntity? Entity;
            internal string Heading = "";
            internal (ulong Id, string Text)? LocatedPath;
            internal string? SelectedDisplayPath => LocatedPath is { } located && Members.SelectedItem is AnalysisPathMetadata path && path.Id == located.Id
                ? located.Text : null;
        }

        internal IndexedComparisonView(DiskSpaceWindow window, AnalysisSessionAdmission.Slot admission,
            AnalysisDatasetLease previous, AnalysisDatasetLease current, AnalysisIndexedComparison result,
            ImmutableDictionary<string, string>? mapping, string? previousName, DisplayPage page, IndexedComparisonBuilder compare, AppServices? services,
            AnalysisComparisonView? applied = null, AnalysisIndexedComparison.Query? query = null,
            ImmutableDictionary<string, string>? previousRootIds = null, ImmutableDictionary<string, string>? currentRootIds = null)
        {
            _window = window; _admission = admission; _previousSource = previous; _currentSource = current;
            _result = result; _mapping = mapping; _page = page; _publishedMetric = result.Metric; _compare = compare; _services = services;
            _previousLabel = previousName ?? "captured inventory"; _previousRootIds = previousRootIds; _currentRootIds = currentRootIds;
            _applied = applied ?? new() { Metric = result.Metric }; _queryResult = query;
            Spacing = 10; Margin = new Thickness(10);
            Children.Add(Text("Compare captured observations", true));
            Children.Add(Text("Previous: " + AnalysisNames.Display(previousName ?? "captured inventory", 240) + " · " + Interval(previous.Descriptor) +
                "\nCurrent: " + Interval(current.Descriptor)));
            Children.Add(Text("Both inputs are offline observations. Recorded paths grant no current file actions. File contents were not compared; metadata and locations can be sensitive." +
                (result.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? " Imported observations are unverified." : "") +
                (result.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? " Contains privileged-derived metadata." : "")));
            AutomationProperties.SetName(_metric, "Comparison metric"); _metric.SelectedIndex = (int)result.Metric;
            _retry = Button("Retry metric", () => _ = ChangeMetricAsync(), "Rebuild this metric from the same two captured revisions.");
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _metric, _retry } });
            AutomationProperties.SetName(_queryText, "Comparison query"); AutomationProperties.SetName(_querySide, "Comparison query side");
            AutomationProperties.SetName(_cohort, "Comparison change cohort"); AutomationProperties.SetName(_order, "Comparison row order");
            AutomationProperties.SetName(_appliedDescription, "Applied comparison view");
            _applyView = Button("Apply comparison view", () => _ = ApplyViewAsync(), "Apply the query, recorded side, change cohort and row order together. The current view remains applied if the request is refused.");
            _resetView = Button("Reset comparison view", () =>
            {
                _queryText.Text = ""; _querySide.SelectedIndex = _cohort.SelectedIndex = _order.SelectedIndex = 0; _case.IsChecked = _uncertain.IsChecked = false;
                _ = ApplyViewAsync();
            }, "Clear the query and restore all changes in absolute-difference order.");
            _growth = CreateGrowthInsight();
            ((Button)_growth.Child!).Click += (_, _) =>
            {
                if (_disposed || _busy || _result?.Compatibility.ComparableValues != true) return;
                _queryText.Text = GrowthRecipeQuery;
                _querySide.SelectedIndex = (int)AnalysisComparisonSide.Current;
                _cohort.SelectedIndex = (int)AnalysisComparisonCohort.Growing;
                _order.SelectedIndex = (int)AnalysisComparisonOrder.AbsoluteDifference;
                _uncertain.IsChecked = false;
                _ = ApplyViewAsync();
            };
            Children.Add(_growth);
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _queryText, _querySide, _cohort, _order, _case, _uncertain, _applyView, _resetView } });
            Children.Add(_appliedDescription);
            Children.Add(_summary); Children.Add(_compatibility); Children.Add(_status);
            AddCharts();
            AddOutputs();
            AutomationProperties.SetName(_summary, "Comparison totals"); AutomationProperties.SetAutomationId(_status, "Comparison status");
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            AutomationProperties.SetName(_rows, "Captured comparison rows");
            _rows.ItemTemplate = new FuncDataTemplate<DisplayRow>((item, _) =>
            {
                var row = Text(item?.Text ?? "");
                if (item is not null && _result is { } shown) ToolTip.SetTip(row, ExactFigures(item.Row, shown.Metric));
                return row;
            });
            _previousPage = Button("Previous comparison page", () => _ = RunOrQueue(() => PageAsync(false)), "Show the preceding captured comparison rows.");
            _nextPage = Button("Next comparison page", () => _ = RunOrQueue(() => PageAsync(true)), "Show the next captured comparison rows.");
            _inspect = Button("Inspect comparison row", () => _ = InspectAsync(), "Read both captured sides and their independently paged observed paths.");
            var copySummary = Button("Copy summary", () => _ = CopyComparisonTextAsync($"{_summary.Text}\n{_compatibility.Text}", "the comparison summary"),
                "Copy the displayed totals and comparison scope as text.");
            _copyDetails = Button("Copy details", () => _ = CopyComparisonTextAsync($"Previous\n{_before.Details.Text}\n\nCurrent\n{_after.Details.Text}", "the row's details"),
                "Copy the displayed details for the two recorded sides.");
            Children.Add(Text("Each row is a complete accounting entity, including all observed aliases. Unavailable differences remain unknown; row IDs break ordering ties."));
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _previousPage, _nextPage, _range, _inspect, copySummary, _copyDetails } });
            Children.Add(_rows);
            foreach (var side in new[] { _before, _after })
            {
                string label = side.Previous ? "Previous" : "Current";
                AutomationProperties.SetName(side.Details, label + " comparison details");
                AutomationProperties.SetName(side.Members, label + " observed comparison paths");
                side.Members.ItemTemplate = new FuncDataTemplate<AnalysisPathMetadata>((path, _) => Text(path is null ? "" :
                    "[" + AnalysisNames.Display(path.RootId, 64) + "] " + AnalysisNames.DisplayName(path, 160) + " · path " + path.Id.ToString(CultureInfo.InvariantCulture) + " · parent " + path.ParentId.ToString(CultureInfo.InvariantCulture)));
                AutomationProperties.SetName(side.Back, label + " previous observed paths"); AutomationProperties.SetName(side.Next, label + " next observed paths");
                side.Back.Click += async (_, _) => await RunOrQueue(() => MembersAsync(side, false));
                side.Next.Click += async (_, _) => await RunOrQueue(() => MembersAsync(side, true));
                side.Members.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(() => LocateAsync(side)); };
                side.CopyPath = Button("Copy displayed " + label + " path", () =>
                {
                    if (side.SelectedDisplayPath is { } path && CanCopyDisplayedComparisonPath(path)) _ = CopyComparisonTextAsync(path, "the " + label.ToLowerInvariant() + " path");
                }, "Select an observed path to copy its displayed text, including any filename escapes.");
                ToolTip.SetShowOnDisabled(side.CopyPath, true);
                Children.Add(new Expander { Header = label + " recorded side", IsExpanded = true, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel { Spacing = 6, Children = { side.Details, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { side.Back, side.Next, side.Range } }, side.Members, side.CopyPath } } });
            }
            _metric.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(ChangeMetricAsync); };
            _rows.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(InspectAsync); };
            _queryText.Text = _applied.Query; _querySide.SelectedIndex = (int)_applied.QuerySide;
            _cohort.SelectedIndex = (int)_applied.Cohort; _order.SelectedIndex = (int)_applied.Order;
            _case.IsChecked = _applied.CaseSensitive; _uncertain.IsChecked = _applied.ShowUnknown;
            Publish(page); ShowTotals(result); _status.Text = "Captured observations · offline."; Refresh();
        }

        private static TextBlock Text(string text, bool heading = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal };
        private static Button Button(string text, Action run, string help)
        {
            var button = new Button { Content = text }; AutomationProperties.SetHelpText(button, help);
            ToolTip.SetTip(button, new FileCat.App.Controls.RichTip(text, detail: help)); button.Click += (_, _) => run(); return button;
        }
        private static string Interval(AnalysisDatasetDescriptor source) => DiskSpaceViewModel.LocalInterval(source.Identity.StartedUtc, source.Identity.ObservedUtc);
        // L-10: amounts in the charts' units ("1,2 MiB"); the exact bytes are in the rows' and totals' tooltips.
        private static string Value(AnalysisMeasurement? value, AnalysisMetric metric, bool exact = false) => value is not { } measurement ? "No recorded side" : measurement.IsKnown
            ? exact ? DiskSpaceViewModel.ExactAmount(measurement.Value!.Value, metric) : DiskSpaceViewModel.Amount(measurement.Value!.Value, metric)
            : DiskSpaceViewModel.UnavailableLabel(measurement.State);
        private static string Delta(AnalysisDelta? value, AnalysisMetric metric, bool exact = false) => value is { } d
            ? (d.Magnitude == 0 ? "" : d.Negative ? "−" : "+") + (exact ? DiskSpaceViewModel.ExactAmount(d.Magnitude, metric) : DiskSpaceViewModel.Amount(d.Magnitude, metric)) : "Unknown";
        /// <summary>L-10: a row's exact figures, for its tooltip.</summary>
        private static string ExactFigures(AnalysisIndexedComparisonRow row, AnalysisMetric metric) =>
            "Exact: previous " + Value(row.Previous?.Value, metric, true) + " · current " + Value(row.Current?.Value, metric, true) +
            " · difference " + Delta(row.Delta, metric, true) + ".";
        private static string Change(AnalysisChange change) => change switch
        {
            AnalysisChange.Added => "+ Added", AnalysisChange.Removed => "− Removed", AnalysisChange.Growing => "↑ Growing", AnalysisChange.Shrinking => "↓ Shrinking",
            AnalysisChange.Moved => "Moved / renamed", AnalysisChange.Attribution => "Attribution movement", AnalysisChange.Replaced => "Different observed object",
            AnalysisChange.MetadataChanged => "Metadata changed", AnalysisChange.NoObservedMetadataChange => "No observed metadata change",
            AnalysisChange.PreviouslyUnknown => "Previously unknown", _ => "Unknown"
        };
        private static string Evidence(AnalysisComparisonEvidence evidence) => evidence switch
        { AnalysisComparisonEvidence.CompatibleIdentityAndVersion => "Compatible observed identity and version", AnalysisComparisonEvidence.Structural => "Explicit structural comparison", _ => "Path-based observations" };

        internal static async Task<DisplayPage> ReadPageAsync(AnalysisIndexedComparison result, ulong offset, CancellationToken cancellation,
            AnalysisIndexedComparison.Query? query = null, bool before = false)
        {
            var page = query is null
                ? before ? await result.ReadBeforeAsync(offset, PageSize, cancellation) : await result.ReadAsync(offset, PageSize, cancellation)
                : before ? await query.ReadBeforeAsync(offset, PageSize, cancellation) : await query.ReadAsync(offset, PageSize, cancellation);
            var items = ImmutableArray.CreateBuilder<DisplayRow>(page.Rows.Length);
            foreach (var row in page.Rows)
            {
                string a = await NameAsync(true, row.Previous), b = await NameAsync(false, row.Current);
                string relative = row.Delta is null ? "Relative change unknown" : row.RelativePercent is { } percent
                    ? percent.ToString("+0.###;-0.###;0", CultureInfo.CurrentCulture) + "%" : "New / zero baseline";
                items.Add(new(row, a, b, Change(row.Change) + " · " + (row.Current is null ? a : b) +
                    "\nPrevious: " + Value(row.Previous?.Value, result.Metric) + " · Current: " + Value(row.Current?.Value, result.Metric) +
                    " · Difference: " + Delta(row.Delta, result.Metric) + " · " + relative + "\n" + Evidence(row.Evidence) +
                    " · observed paths: " + (row.Previous?.ObservedPaths ?? 0).ToString("N0") + " → " + (row.Current?.ObservedPaths ?? 0).ToString("N0")));
            }
            return new(page, items.ToImmutable());
            async Task<string> NameAsync(bool previous, AnalysisComparisonAccountingEntity? entity)
            {
                if (entity is null) return "No recorded side";
                var member = query is null ? await result.ReadMembersAsync(previous, entity.Id, 0, 1, cancellation) : await query.ReadMembersAsync(previous, entity.Id, 0, 1, cancellation);
                var path = member.Rows.FirstOrDefault();
                return path is null ? "No representative path" : "[" + AnalysisNames.Display(path.RootId, 64) + "] " + AnalysisNames.DisplayName(path, 160);
            }
        }
        private void ShowTotals(AnalysisIndexedComparison result)
        {
            string Total(AnalysisTotals total, bool exact = false) => !total.CompatibleBasis ? "No combined total · incompatible bases" :
                Value(AnalysisMeasurement.Known(total.Known), result.Metric, exact) + " known" +
                (total.IdentityUnverified > 0 ? " + " + (exact ? DiskSpaceViewModel.ExactBytes(total.IdentityUnverified) : DiskSpaceViewModel.Bytes(total.IdentityUnverified)) + " identity-unverified" : "") +
                (total.Missing.Count > 0 ? " · " + total.Missing.Values.Aggregate(0UL, (a, b) => checked(a + b)).ToString("N0") + " unavailable measurements" : "");
            _summary.Text = "Previous: " + Total(result.PreviousTotals) + "\nCurrent: " + Total(result.CurrentTotals) + "\nObserved net change: " + Delta(result.NetChange, result.Metric);
            ToolTip.SetTip(_summary, new FileCat.App.Controls.RichTip("Exact amounts", detail: "Previous: " + Total(result.PreviousTotals, true) + "\nCurrent: " +
                Total(result.CurrentTotals, true) + "\nObserved net change: " + Delta(result.NetChange, result.Metric, true)));
            _compatibility.Text = (_mapping is not null ? "Explicit structural comparison" : result.Compatibility.VerifiedIdentityContext ? "Recorded comparison" : "Path-based comparison") +
                (result.Compatibility.ComparableTotals ? "" : " · limited comparison") + "\n" + string.Join("\n", result.Compatibility.Explanations);
        }
        private void Publish(DisplayPage page)
        {
            _publishing = true;
            try
            {
                _page = page; _selected = null; _focusedPath = 0; _rows.ItemsSource = page.Rows; _rows.SelectedIndex = -1;
                DescribeApplied();
                _range.Text = page.Page.Rows.Length == 0 ? "No comparison rows" : $"{page.Page.Offset + 1:N0}–{page.Page.NextOffset:N0} of {page.Page.Total:N0}";
                ClearSide(_before); ClearSide(_after);
            }
            finally { _publishing = false; }
        }
        private static void ClearSide(Side side)
        {
            side.Entity = null;
            side.Heading = "Select a comparison row to inspect this recorded side.";
            ShowMembers(side, null);
            side.Range.Text = "";
        }
        private void Refresh()
        {
            bool usable = !_disposed && !_busy && !_work.HasUnconfirmedClose;
            // H-05: what only waits for the current read stays enabled; its action is queued meanwhile (RunOrQueue).
            bool available = !_disposed && !_work.HasUnconfirmedClose;
            _metric.IsEnabled = available; _retry.IsVisible = _result is null; _retry.IsEnabled = usable;
            foreach (var control in new Control[] { _queryText, _querySide, _cohort, _order, _case, _uncertain, _applyView, _resetView }) control.IsEnabled = usable && _result is not null;
            SetGrowthInsightAvailability(_growth, _result?.Compatibility, usable && _result is not null);
            _rows.IsEnabled = available && _result is not null; _inspect.IsEnabled = usable && _result is not null && _rows.SelectedItem is DisplayRow;
            _copyDetails.IsEnabled = usable && _selected is not null;
            _previousPage.IsEnabled = available && _result is not null && _page.Page.Offset != 0;
            _nextPage.IsEnabled = available && _result is not null && _page.Page.HasMore;
            foreach (var side in new[] { _before, _after })
            {
                side.Members.IsEnabled = available && _result is not null;
                side.Back.IsEnabled = available && _result is not null && side.Page?.Offset > 0;
                side.Next.IsEnabled = available && _result is not null && side.Page?.HasMore == true;
                UpdateComparisonPathCopy(side.CopyPath, side.SelectedDisplayPath, usable);
            }
            RefreshCharts(usable);
            RefreshOutputs(usable);
        }
        /// <summary>Runs <paramref name="action"/> now, or keeps it (replacing any kept one) until the current read ends.</summary>
        private Task RunOrQueue(Func<Task> action)
        {
            if (_disposed) return Task.CompletedTask;
            if (_busy) { _queued = action; return Task.CompletedTask; }
            return action();
        }
        private async Task RunAsync(string activity, Func<CancellationToken, Task> run)
        {
            if (_disposed || _busy || _work.HasUnconfirmedClose) return;
            using var actual = _work.Enter(); _busy = true; _status.Text = activity; Refresh();
            try { await run(_lifetime.Token); if (!_disposed && _status.Text == activity) _status.Text = "Captured observations · offline."; }
            catch (OperationCanceledException) { if (!_disposed) _status.Text = "Canceled. No partial view was applied."; }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _work.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) _status.Text = "The requested view is unavailable. " + AnalysisNames.Display(error.Message, 400) +
                    (_result is null ? " The previous displayed page is retained; choose a metric and Retry metric to rebuild its index." : " The previous view is retained.");
            }
            finally
            {
                _busy = false;
                if (!_disposed)
                {
                    if (_result is null)
                    {
                        _publishing = true;
                        try { _metric.SelectedIndex = (int)_publishedMetric; } finally { _publishing = false; }
                    }
                    Refresh();
                    // Review round 1, #4: a metric chosen during a read is applied first, even when a later action took its
                    // place in the one queue slot; that action stays queued and runs on the chosen metric's rows.
                    if (_result is not null && (AnalysisMetric)_metric.SelectedIndex is var chosen && chosen != _publishedMetric && Enum.IsDefined(chosen))
                        _ = ChangeMetricAsync();
                    else if (_queued is { } next) { _queued = null; _ = next(); }
                }
            }
        }
        /// <param name="what">What is copied, for the status line's confirmation (L-17).</param>
        private Task CopyComparisonTextAsync(string text, string what) => RunAsync("Copying captured text…", async token =>
        {
            token.ThrowIfCancellationRequested();
            if (_window.Clipboard is { } clipboard) { await clipboard.SetTextAsync(text); _status.Text = CopiedMessage(what); }
            else _status.Text = "The clipboard is unavailable.";
        });

        private Task PageAsync(bool next) => RunAsync("Reading comparison rows…", async token =>
        {
            if (_result is null || !next && _page.Page.Offset == 0 || next && !_page.Page.HasMore) return;
            ulong offset = next ? _page.Page.NextOffset : _page.Page.Offset;
            var page = await ReadPageAsync(_result, offset, token, _queryResult, before: !next);
            token.ThrowIfCancellationRequested();
            Publish(page);
        });
        private Task ChangeMetricAsync() => RunAsync("Comparing the selected metric…", async token =>
        {
            if (!Enum.IsDefined((AnalysisMetric)_metric.SelectedIndex)) throw new ArgumentOutOfRangeException(nameof(_metric));
            var metric = (AnalysisMetric)_metric.SelectedIndex;
            if (_result is not null && metric == _publishedMetric) return;
            // The comparison places cover the real lifetime, so retire the old owner before admission.
            await CloseChartAsync();
            var old = _result; var oldQuery = _queryResult; _result = null; _queryResult = null;
            await AnalysisIndexedComparison.CloseAsync(oldQuery, old);
            AnalysisIndexedComparison? replacement = null;
            AnalysisIndexedComparison.Query? replacementQuery = null;
            try
            {
                replacement = await _compare(_previousSource, _currentSource, metric, _mapping, token);
                if (!replacement.Compatibility.ComparableTotals)
                {
                    _reviewCloser = new DialogCloser();
                    var accepted = await _window._dialogs.ShowCustomAsync("Review limited comparison", Text(
                        "This metric does not support a qualified combined difference for these inputs. Known side values remain visible; affected differences stay unknown.\n\n" +
                        string.Join("\n", replacement.Compatibility.Explanations)),
                        [new DialogButton("Keep previous metric", false, IsDefault: true, IsCancel: true), new DialogButton("Use limited metric", true)], closer: _reviewCloser);
                    _reviewCloser = null; token.ThrowIfCancellationRequested();
                    if (accepted is not true)
                    {
                        await replacement.DisposeAsync(); replacement = null;
                        _publishing = true; try { _metric.SelectedIndex = (int)_publishedMetric; } finally { _publishing = false; }
                        // Restore the old metric's query owner before re-enabling its retained page.
                        replacement = await _compare(_previousSource, _currentSource, _publishedMetric, _mapping, token);
                        replacementQuery = await BuildQueryAsync(replacement, _applied, token, _previousRootIds, _currentRootIds);
                        _result = replacement; replacement = null; _queryResult = replacementQuery; replacementQuery = null;
                        return;
                    }
                }
                var applied = _applied with { Metric = metric };
                replacementQuery = await BuildQueryAsync(replacement, applied, token, _previousRootIds, _currentRootIds);
                bool retry = metric == _publishedMetric;
                var page = await ReadPageAsync(replacement, retry ? _page.Page.Offset : 0, token, replacementQuery); token.ThrowIfCancellationRequested();
                _result = replacement; replacement = null; _queryResult = replacementQuery; replacementQuery = null;
                _publishedMetric = metric; _applied = applied; Publish(page); ShowTotals(_result);
            }
            finally { await AnalysisIndexedComparison.CloseAsync(replacementQuery, replacement); }
        });
        internal static Task<AnalysisIndexedComparison.Query?> BuildQueryAsync(AnalysisIndexedComparison result, AnalysisComparisonView view, CancellationToken token,
            ImmutableDictionary<string, string>? previousRootIds = null, ImmutableDictionary<string, string>? currentRootIds = null)
        {
            if (string.IsNullOrWhiteSpace(view.Query) && view.Cohort == AnalysisComparisonCohort.All && view.Order == AnalysisComparisonOrder.AbsoluteDifference && view.QuerySide == AnalysisComparisonSide.CurrentOrPrevious)
                return Task.FromResult<AnalysisIndexedComparison.Query?>(null);
            return Build();
            async Task<AnalysisIndexedComparison.Query?> Build() => await result.QueryAsync(view,
                previousRootIds is null ? null : new AnalysisRootDisplayIds(previousRootIds),
                currentRootIds is null ? null : new AnalysisRootDisplayIds(currentRootIds), token);
        }
        private Task ApplyViewAsync() => RunAsync("Applying comparison view…", async token =>
        {
            if (_result is null) return;
            if (string.IsNullOrWhiteSpace(_queryText.Text)) _uncertain.IsChecked = false;
            var view = new AnalysisComparisonView { Metric = _publishedMetric, Query = _queryText.Text ?? "", QuerySide = (AnalysisComparisonSide)_querySide.SelectedIndex,
                Cohort = (AnalysisComparisonCohort)_cohort.SelectedIndex, Order = (AnalysisComparisonOrder)_order.SelectedIndex, CaseSensitive = _case.IsChecked == true, ShowUnknown = _uncertain.IsChecked == true };
            AnalysisComparisonView.Validate(view); AnalysisIndexedComparison.Query? replacement = null;
            try
            {
                replacement = await BuildQueryAsync(_result, view, token, _previousRootIds, _currentRootIds);
                var page = await ReadPageAsync(_result, 0, token, replacement); token.ThrowIfCancellationRequested();
                if (_queryResult is not null) await _queryResult.DisposeAsync();
                _queryResult = replacement; replacement = null; _applied = view; Publish(page);
            }
            finally { if (replacement is not null) await replacement.DisposeAsync(); }
        });
        private void DescribeApplied()
        {
            _appliedDescription.Text = "Applied view · " + _cohort.Items[(int)_applied.Cohort] + " · " + _order.Items[(int)_applied.Order] +
                " · " + _querySide.Items[(int)_applied.QuerySide] + (string.IsNullOrWhiteSpace(_applied.Query) ? " · no text query" : " · " + AnalysisNames.Display(_applied.Query, 240)) +
                (_applied.CaseSensitive ? " · case sensitive" : "") +
                (_queryResult is null ? "" : $"\n{_queryResult.Definite:N0} definite accounting rows · {_queryResult.Unknown:N0} uncertain accounting rows in this change cohort" + (_applied.ShowUnknown ? " · showing uncertain rows" : " · showing definite rows"));
        }
        private Task InspectAsync() => RunAsync("Reading recorded comparison details…", async token =>
        {
            if (_result is null || _rows.SelectedItem is not DisplayRow selected) return;
            InspectionsStarted++;
            await InspectRowAsync(selected.Row, token);
        });
        private async Task InspectRowAsync(AnalysisIndexedComparisonRow row, CancellationToken token)
        {
            var before = await ReadSideAsync(_before, row.Previous, token);
            var after = await ReadSideAsync(_after, row.Current, token);
            token.ThrowIfCancellationRequested(); _selected = row;
            _publishing = true;
            try
            {
                ApplySide(_before, before, row.Explanation); ApplySide(_after, after, row.Explanation);
                _previousFocus = _chartOwner?.Previous == true || row.Current is null;
                _focusedPath = (_previousFocus ? before.Page : after.Page)?.Rows.FirstOrDefault()?.Id ?? 0;
                FocusChart(row, before.Page, after.Page);
            }
            finally { _publishing = false; }
        }
        private sealed record SideRead(AnalysisComparisonAccountingEntity? Entity, AnalysisDatasetPage<AnalysisPathMetadata>? Page, string Details);
        private async Task<SideRead> ReadSideAsync(Side side, AnalysisComparisonAccountingEntity? entity, CancellationToken token)
        {
            if (entity is null) return new(null, null, side.Previous ? "No recorded Previous side. This does not assert a creation date." : "No recorded Current side. Historical paths have no current action target.");
            var full = await _result!.ReadSideAsync(side.Previous, entity.Id, token);
            var page = await _result.ReadMembersAsync(side.Previous, entity.Id, 0, PageSize, token);
            string location = page.Rows.Length == 0 ? "No representative path" : await new AnalysisReportLineage(side.Previous ? _previousSource : _currentSource).ResolveAsync(page.Rows[0], token);
            // L-10: the details give the rounded amount and the exact one.
            string value = Value(full.Value, _publishedMetric), exact = Value(full.Value, _publishedMetric, true);
            return new(full, page, "Recorded location: " + location + "\nValue: " + value + (exact == value ? "" : " (" + exact + ")") +
                "\nObserved paths: " + full.ObservedPaths.ToString("N0") + " · " + (full.DirectorySelf ? "Directory self" : "File observations") +
                "\nFresh captured evidence: " + (full.Fresh ? "Yes" : "No") + "\nModified: " + (full.ModifiedUtc is { } modified ? DiskSpaceViewModel.LocalTime(modified) : "Unavailable") +
                "\nObserved identity: " + AnalysisNames.Display(full.ObservedIdentity ?? "Unavailable", 4096) +
                "\nVersion evidence: " + AnalysisNames.Display(full.VersionEvidence ?? "Unavailable", 4096) +
                "\nAttribution parent: " + (full.AttributionParent?.ToString(CultureInfo.InvariantCulture) ?? "Unavailable") +
                "\nThis is captured metadata, not proof of unchanged content or reclaimable physical space.");
        }
        private static void ApplySide(Side side, SideRead value, string explanation)
        {
            side.Entity = value.Entity;
            side.Heading = explanation + "\n" + value.Details;
            ShowMembers(side, value.Page);
        }
        private static void ShowMembers(Side side, AnalysisDatasetPage<AnalysisPathMetadata>? page)
        {
            side.Page = page;
            side.LocatedPath = null;
            side.Details.Text = side.Heading;
            side.Members.ItemsSource = page?.Rows;
            side.Members.SelectedIndex = -1;
            side.Range.Text = page is null || page.Rows.Length == 0 ? "No observed paths on this side" :
                $"{page.Offset + 1:N0}–{page.NextOffset:N0} of {page.Total:N0} observed paths";
        }
        private Task MembersAsync(Side side, bool next) => RunAsync("Reading observed paths…", async token =>
        {
            if (_result is null || _selected is null || side.Entity is null || side.Page is null || !next && side.Page.Offset == 0 || next && !side.Page.HasMore) return;
            var page = next ? await _result.ReadMembersAsync(side.Previous, side.Entity.Id, side.Page.NextOffset, PageSize, token)
                : await _result.ReadMembersBeforeAsync(side.Previous, side.Entity.Id, side.Page.Offset, PageSize, token);
            token.ThrowIfCancellationRequested();
            _publishing = true;
            try { ShowMembers(side, page); }
            finally { _publishing = false; }
        });
        private Task LocateAsync(Side side) => RunAsync("Reading the recorded location…", async token =>
        {
            side.LocatedPath = null;
            side.Details.Text = side.Heading;
            if (side.Members.SelectedItem is not AnalysisPathMetadata path) return;
            string location = await new AnalysisReportLineage(side.Previous ? _previousSource : _currentSource).ResolveAsync(path, token);
            token.ThrowIfCancellationRequested();
            ShowLocatedPath(side, path, location);
        });
        private void ShowLocatedPath(Side side, AnalysisPathMetadata path, string location)
        {
            _focusedPath = path.Id;
            _previousFocus = side.Previous;
            side.LocatedPath = (path.Id, location);
            side.Details.Text = "Selected recorded path: " + location + "\nPath " + path.Id.ToString(CultureInfo.InvariantCulture) + "\n" + side.Heading;
        }
        public ScrollViewer CreateViewport() => new() { Content = this, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        public void HandleKeys(KeyEventArgs args)
        {
            if (_disposed || _busy || args.Handled || _window._dialogs.IsOpen) return;
            if (args.Key == Key.Enter && _rows.IsKeyboardFocusWithin) { _ = InspectAsync(); args.Handled = true; }
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true; _lifetime.Cancel(); _reviewCloser?.Close(false);
            _services?.AnalysisSavedReferences.Untrack(this);
            _chartTreemap.Clear(); _chartSunburst.Clear(); _chartProjection = null;
            _rows.ItemsSource = null; ClearSide(_before); ClearSide(_after); _selected = null;
            var drained = _work.CloseAsync(); CloseCompletion = CloseAsync(drained); _window.TrackIndexedClose(CloseCompletion, _admission);
        }
        private async Task CloseAsync(Task drained)
        {
            try { await drained; }
            finally
            {
                try { await AnalysisIndexedComparison.CloseAsync(_chartOwner, _queryResult, _result, _currentSource, _previousSource); }
                finally { _result = null; _queryResult = null; _lifetime.Dispose(); }
            }
        }
    }
}
