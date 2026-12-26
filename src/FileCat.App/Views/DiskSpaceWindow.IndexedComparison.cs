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
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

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

    private static bool CanCopyDisplayedComparisonPath(string? path) => path is { Length: > 0 } &&
        System.Text.Encoding.UTF8.GetByteCount(path) <= AnalysisLimits.LocatorBytes;

    private static void UpdateComparisonPathCopy(Button button, string? path, bool ready = true)
    {
        bool available = CanCopyDisplayedComparisonPath(path);
        button.IsEnabled = ready && available;
        // The button's tag keeps which of the three helps it shows, so an unchanged one is not set again.
        int shown = available ? 0 : path is null ? 1 : 2;
        if (Equals(button.Tag, shown)) return;
        button.Tag = shown;
        string help = available ? DiskUsageWindowMsg.CopyDisplayedRecordedPathIncludingAny
            : path is null ? DiskUsageWindowMsg.SelectObservedPathToCopyIts
            : DiskUsageWindowMsg.DisplayedPathExceedsClipboardLimitInventory;
        AutomationProperties.SetHelpText(button, help);
        ToolTip.SetTip(button, new FileCat.App.Controls.RichTip(DiskUsageWindowMsg.CopyDisplayedPath, detail: help));
    }

    internal delegate Task<AnalysisIndexedComparison> IndexedComparisonBuilder(AnalysisDatasetLease previous, AnalysisDatasetLease current,
        AnalysisMetric metric, IReadOnlyDictionary<string, string>? structuralRoots, CancellationToken cancellation);

    internal async Task<bool> AddIndexedComparisonSessionAsync(AnalysisDatasetLease previous, AnalysisDatasetLease current,
        AnalysisMetric metric, IReadOnlyDictionary<string, string>? structuralRoots = null, string? previousName = null,
        CancellationToken cancellation = default, Func<AnalysisComparisonCompatibility, Task<bool>>? reviewLimited = null,
        IndexedComparisonBuilder? compare = null, AppServices? services = null)
    {
        Dispatcher.UIThread.VerifyAccess(); ObjectDisposedException.ThrowIf(_closed, this);
        if (AnalysisIndexedComparison.IndexCapacityRefusal is { } refusal) throw Fault.New<InvalidOperationException>(refusal);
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
        private readonly ComboBox _metric = new() { ItemsSource = Compared.Metrics, MinWidth = 180 };
        private readonly TextBox _queryText = new() { PlaceholderText = DiskUsageWindowMsg.FilterComparisonObservations, MaxLength = AnalysisLimits.QueryBytes, MinWidth = 200 };
        private readonly ComboBox _querySide = new() { ItemsSource = Enum.GetValues<AnalysisComparisonSide>().Select(side => DiskUsageWindowMsg.ComparedSideChoice(side)).ToArray(), SelectedIndex = 0 };
        private readonly ComboBox _cohort = new() { ItemsSource = Enum.GetValues<AnalysisComparisonCohort>().Select(cohort => DiskUsageWindowMsg.ChangeCohortChoice(cohort)).ToArray(), SelectedIndex = 0 };
        private readonly ComboBox _order = new() { ItemsSource = Enum.GetValues<AnalysisComparisonOrder>().Select(order => OrderChoice(order).ToString()).ToArray(), SelectedIndex = 0 };
        private readonly CheckBox _case = new() { Content = DiskUsageWindow2Msg.CaseSensitive }, _uncertain = new() { Content = DiskUsageWindow2Msg.InspectUncertainQueryResults };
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
        public (LocalizedText Scope, AnalysisTabRole? Role) TabScope => (TabScopeName(_currentSource.Descriptor.Roots), AnalysisTabRole.Comparison);
        public bool HoldsResults => true;
        public IEnumerable<Control?> EscapeTargets => [_chartTreemap, _chartSunburst, _rows];
        public bool IsQuery(TextBox box) => ReferenceEquals(box, _queryText);

        internal sealed record DisplayRow(AnalysisIndexedComparisonRow Row, LocalizedText PreviousName, LocalizedText CurrentName, LocalizedText Text);
        internal sealed record DisplayPage(AnalysisDatasetPage<AnalysisIndexedComparisonRow> Page, ImmutableArray<DisplayRow> Rows);
        private sealed class Side(bool previous)
        {
            internal readonly bool Previous = previous;
            internal readonly TextBox Details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 260 };
            internal readonly ListBox Members = new() { MinHeight = 90, MaxHeight = 220 };
            internal readonly TextBlock Range = Text("");
            internal readonly Button Back = new() { Content = DiskUsageWindowMsg.PreviousMembers }, Next = new() { Content = DiskUsageWindowMsg.NextMembers };
            internal Button CopyPath = null!;
            internal AnalysisDatasetPage<AnalysisPathMetadata>? Page;
            internal AnalysisComparisonAccountingEntity? Entity;
            internal LocalizedText Heading = LocalizedText.Empty;
            /// <summary>The text of <see cref="Details"/>.</summary>
            internal LocalizedText Shown { get; set { field = value; Details.Text = value; } } = LocalizedText.Empty;
            // The text is empty when the location is too long to be shown.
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
            _previousLabel = previousName ?? AnalysisPreviousLabel.Inventory; _previousRootIds = previousRootIds; _currentRootIds = currentRootIds;
            _applied = applied ?? new() { Metric = result.Metric }; _queryResult = query;
            Spacing = 10; Margin = new Thickness(10);
            Children.Add(Text(DiskUsageWindowMsg.CompareCapturedObservations, true));
            Children.Add(Text(Compared.BothSides(Fmt.Parts(AnalysisPreviousLabel.DisplayName(_previousLabel, 240), Interval(previous.Descriptor)), Interval(current.Descriptor))));
            Children.Add(Text(Fmt.Sentences(DiskUsageWindowMsg.ComparisonInputsOfflineText,
                result.Taint.HasFlag(AnalysisTaint.ImportedUnverified) ? DiskUsageServicesMsg.ImportedUnverifiedText : null,
                result.Taint.HasFlag(AnalysisTaint.PrivilegedDerived) ? DiskUsageServicesMsg.ContainsPrivilegedMetadataText : null)));
            AutomationProperties.SetName(_metric, DiskUsageWindowMsg.ComparisonMetric); _metric.SelectedIndex = (int)result.Metric;
            _retry = Button(DiskUsageWindowMsg.RetryMetric, () => _ = ChangeMetricAsync(), DiskUsageWindowMsg.RebuildThisMetricFromSameTwo);
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _metric, _retry } });
            AutomationProperties.SetName(_queryText, DiskUsageWindowMsg.ComparisonQuery); AutomationProperties.SetName(_querySide, DiskUsageWindowMsg.ComparisonQuerySide);
            AutomationProperties.SetName(_cohort, DiskUsageWindowMsg.ComparisonChangeCohort); AutomationProperties.SetName(_order, DiskUsageWindowMsg.ComparisonRowOrder);
            AutomationProperties.SetName(_appliedDescription, DiskUsageWindowMsg.AppliedComparisonView);
            _applyView = Button(DiskUsageWindowMsg.ApplyComparisonView, () => _ = ApplyViewAsync(), DiskUsageWindowMsg.ApplyQueryRecordedSideChangeCohort);
            _resetView = Button(DiskUsageWindowMsg.ResetComparisonView, () =>
            {
                _queryText.Text = ""; _querySide.SelectedIndex = _cohort.SelectedIndex = _order.SelectedIndex = 0; _case.IsChecked = _uncertain.IsChecked = false;
                _ = ApplyViewAsync();
            }, DiskUsageWindowMsg.ClearQueryRestoreAllChangesAbsolute);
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
            AutomationProperties.SetName(_summary, DiskUsageWindowMsg.ComparisonTotals); AutomationProperties.SetAutomationId(_status, "Comparison status");
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            AutomationProperties.SetName(_rows, DiskUsageWindowMsg.CapturedComparisonRows);
            _rows.ItemTemplate = new FuncDataTemplate<DisplayRow>((item, _) =>
            {
                var row = Text(item?.Text ?? "");
                if (item is not null && _result is { } shown) ToolTip.SetTip(row, ExactFigures(item.Row, shown.Metric).ToString());
                return row;
            });
            _previousPage = Button(DiskUsageWindowMsg.PreviousComparisonPage, () => _ = RunOrQueue(() => PageAsync(false)), DiskUsageWindowMsg.ShowPrecedingCapturedComparisonRows);
            _nextPage = Button(DiskUsageWindowMsg.NextComparisonPage, () => _ = RunOrQueue(() => PageAsync(true)), DiskUsageWindowMsg.ShowNextCapturedComparisonRows);
            _inspect = Button(DiskUsageWindowMsg.InspectComparisonRow, () => _ = InspectAsync(), DiskUsageWindowMsg.ReadBothCapturedSidesTheirIndependently);
            var copySummary = Button(DiskUsageWindow2Msg.CopySummary, () => _ = CopyComparisonTextAsync($"{_summary.Text}\n{_compatibility.Text}", AnalysisCopied.ComparisonSummary),
                DiskUsageWindowMsg.CopyDisplayedTotalsComparisonScopeAs);
            _copyDetails = Button(DiskUsageWindow2Msg.CopyDetails, () => _ = CopyComparisonTextAsync(
                Compared.BothDetails(_before.Shown, _after.Shown), AnalysisCopied.RowDetails),
                DiskUsageWindowMsg.CopyBothSidesHelp);
            Children.Add(Text(DiskUsageWindowMsg.EachRowCompleteAccountingEntityIncluding));
            Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _previousPage, _nextPage, _range, _inspect, copySummary, _copyDetails } });
            Children.Add(_rows);
            foreach (var side in new[] { _before, _after })
            {
                var compared = Compared.Side(side.Previous);
                AutomationProperties.SetName(side.Details, DiskUsageWindowMsg.ComparisonDetailsName(compared));
                AutomationProperties.SetName(side.Members, DiskUsageWindowMsg.ComparisonPathsName(compared));
                side.Members.ItemTemplate = new FuncDataTemplate<AnalysisPathMetadata>((path, _) => Text(path is null ? ""
                    : DiskUsageWindowMsg.ObservedPathRow(path.RootId, AnalysisNames.DisplayName(path, 160), (long)path.Id, (long)path.ParentId)));
                AutomationProperties.SetName(side.Back, DiskUsageWindowMsg.EarlierPathsName(compared)); AutomationProperties.SetName(side.Next, DiskUsageWindowMsg.LaterPathsName(compared));
                side.Back.Click += async (_, _) => await RunOrQueue(() => MembersAsync(side, false));
                side.Next.Click += async (_, _) => await RunOrQueue(() => MembersAsync(side, true));
                side.Members.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(() => LocateAsync(side)); };
                side.CopyPath = Button(DiskUsageWindowMsg.CopyDisplayedSidePath(compared), () =>
                {
                    if (side.SelectedDisplayPath is { } path && CanCopyDisplayedComparisonPath(path)) _ = CopyComparisonTextAsync(path, side.Previous ? AnalysisCopied.PreviousPath : AnalysisCopied.CurrentPath);
                }, DiskUsageWindowMsg.SelectObservedPathToCopy);
                ToolTip.SetShowOnDisabled(side.CopyPath, true);
                Children.Add(new Expander { Header = DiskUsageWindowMsg.RecordedSideTitle(compared), IsExpanded = true, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel { Spacing = 6, Children = { side.Details, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { side.Back, side.Next, side.Range } }, side.Members, side.CopyPath } } });
            }
            _metric.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(ChangeMetricAsync); };
            _rows.SelectionChanged += async (_, _) => { if (!_publishing) await RunOrQueue(InspectAsync); };
            _queryText.Text = _applied.Query; _querySide.SelectedIndex = (int)_applied.QuerySide;
            _cohort.SelectedIndex = (int)_applied.Cohort; _order.SelectedIndex = (int)_applied.Order;
            _case.IsChecked = _applied.CaseSensitive; _uncertain.IsChecked = _applied.ShowUnknown;
            Publish(page); ShowTotals(result); _status.Text = DiskUsageWindowMsg.CapturedObservationsOffline; Refresh();
        }

        private static TextBlock Text(string text, bool heading = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal };
        private static Button Button(string text, Action run, string help)
        {
            var button = new Button { Content = text }; AutomationProperties.SetHelpText(button, help);
            ToolTip.SetTip(button, new FileCat.App.Controls.RichTip(text, detail: help)); button.Click += (_, _) => run(); return button;
        }
        private static LocalizedText Interval(AnalysisDatasetDescriptor source) => DiskSpaceViewModel.LocalInterval(source.Identity.StartedUtc, source.Identity.ObservedUtc);
        private static LocalizedText OrderChoice(AnalysisComparisonOrder order) => order == AnalysisComparisonOrder.Path ? DiskUsageWindowMsg.RecordedPathOrderText : DiskUsageWindowMsg.RankingChoiceText(order);
        private static LocalizedText Value(AnalysisMeasurement? value, AnalysisMetric metric) =>
            value is { } measurement ? Compared.Value(measurement, metric) : DiskUsageWindowMsg.NoRecordedSideText;
        /// <summary>L-10: a row's exact figures, for its tooltip.</summary>
        private static LocalizedText ExactFigures(AnalysisIndexedComparisonRow row, AnalysisMetric metric) =>
            Compared.Exact(row.Previous?.Value, row.Current?.Value, row.Delta, metric, DiskUsageWindowMsg.NoRecordedSideText);
        internal static async Task<DisplayPage> ReadPageAsync(AnalysisIndexedComparison result, ulong offset, CancellationToken cancellation,
            AnalysisIndexedComparison.Query? query = null, bool before = false)
        {
            var page = query is null
                ? before ? await result.ReadBeforeAsync(offset, PageSize, cancellation) : await result.ReadAsync(offset, PageSize, cancellation)
                : before ? await query.ReadBeforeAsync(offset, PageSize, cancellation) : await query.ReadAsync(offset, PageSize, cancellation);
            var items = ImmutableArray.CreateBuilder<DisplayRow>(page.Rows.Length);
            foreach (var row in page.Rows)
            {
                LocalizedText a = await NameAsync(true, row.Previous), b = await NameAsync(false, row.Current);
                items.Add(new(row, a, b, Fmt.Lines(
                    Fmt.Parts(Compared.Change(row.Change), row.Current is null ? a : b),
                    Fmt.Parts(DiskUsageWindowMsg.ComparedAmountsText(Value(row.Previous?.Value, result.Metric), Value(row.Current?.Value, result.Metric), Compared.Delta(row.Delta, result.Metric)),
                        Compared.Relative(row.Delta, row.RelativePercent)),
                    Fmt.Parts(DiskUsageWindowMsg.ComparisonEvidenceText(row.Evidence),
                        DiskUsageWindowMsg.ObservedPathsBeforeAfterText((long)(row.Previous?.ObservedPaths ?? 0), (long)(row.Current?.ObservedPaths ?? 0))))));
            }
            return new(page, items.ToImmutable());
            async Task<LocalizedText> NameAsync(bool previous, AnalysisComparisonAccountingEntity? entity)
            {
                if (entity is null) return DiskUsageWindowMsg.NoRecordedSideText;
                var member = query is null ? await result.ReadMembersAsync(previous, entity.Id, 0, 1, cancellation) : await query.ReadMembersAsync(previous, entity.Id, 0, 1, cancellation);
                var path = member.Rows.FirstOrDefault();
                return path is null ? DiskUsageWindowMsg.NoRepresentativePathText : DiskUsageWindowMsg.EntryInRootText(path.RootId, AnalysisNames.DisplayName(path, 160));
            }
        }
        private void ShowTotals(AnalysisIndexedComparison result)
        {
            LocalizedText Totals(bool exact) => Compared.Totals(result.PreviousTotals, result.CurrentTotals, result.NetChange, result.Metric, exact);
            _summary.Text = Totals(exact: false);
            ToolTip.SetTip(_summary, new FileCat.App.Controls.RichTip(DiskUsageWindowMsg.ExactAmounts, detail: Totals(exact: true)));
            _compatibility.Text = Fmt.Lines([Fmt.Parts(Compared.Kind(_mapping is not null, result.Compatibility),
                result.Compatibility.ComparableTotals ? null : DiskUsageWindowMsg.LimitedComparisonPartText), .. result.Compatibility.Explanations]);
        }
        private void Publish(DisplayPage page)
        {
            _publishing = true;
            try
            {
                _page = page; _selected = null; _focusedPath = 0; _rows.ItemsSource = page.Rows; _rows.SelectedIndex = -1;
                DescribeApplied();
                _range.Text = page.Page.Rows.Length == 0 ? DiskUsageWindowMsg.NoComparisonRows : DiskUsageWindowMsg.RangeOfTotal((long)(page.Page.Offset + 1), (long)page.Page.NextOffset, (long)page.Page.Total);
                ClearSide(_before); ClearSide(_after);
            }
            finally { _publishing = false; }
        }
        private static void ClearSide(Side side)
        {
            side.Entity = null;
            side.Heading = DiskUsageWindowMsg.SelectComparisonRowToInspectThisText;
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
            try { await run(_lifetime.Token); if (!_disposed && _status.Text == activity) _status.Text = DiskUsageWindowMsg.CapturedObservationsOffline; }
            catch (OperationCanceledException) { if (!_disposed) _status.Text = DiskUsageWindowMsg.CanceledNoPartialViewApplied; }
            catch (Exception error) when (IndexedExpectedError(error))
            {
                _work.RecordUnconfirmedClose(error);
                if (AnalysisCloseUnconfirmedException.IsPresent(error)) _window.RecordIndexedCloseFailure(error);
                if (!_disposed) _status.Text = _result is null ? DiskUsageWindowMsg.RequestedViewUnavailableRetry(ErrorText.ForPeople(error))
                    : DiskUsageWindowMsg.RequestedViewUnavailable(ErrorText.ForPeople(error));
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
        private Task CopyComparisonTextAsync(string text, AnalysisCopied what) => RunAsync(DiskUsageWindowMsg.CopyingCapturedText, async token =>
        {
            token.ThrowIfCancellationRequested();
            if (_window.Clipboard is { } clipboard) { await CopyAsync(clipboard, text, what); _status.Text = CopiedMessage(what); }
            else _status.Text = DiskUsageWindow2Msg.ClipboardUnavailable;
        });

        private Task PageAsync(bool next) => RunAsync(DiskUsageWindowMsg.ReadingComparisonRows, async token =>
        {
            if (_result is null || !next && _page.Page.Offset == 0 || next && !_page.Page.HasMore) return;
            ulong offset = next ? _page.Page.NextOffset : _page.Page.Offset;
            var page = await ReadPageAsync(_result, offset, token, _queryResult, before: !next);
            token.ThrowIfCancellationRequested();
            Publish(page);
        });
        private Task ChangeMetricAsync() => RunAsync(DiskUsageWindowMsg.ComparingSelectedMetric, async token =>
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
                    var accepted = await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewLimitedComparison, Text(DialogText.Paragraphs(
                        DiskUsageWindowMsg.LimitedComparisonExplanationText, Fmt.Lines([.. replacement.Compatibility.Explanations]))),
                        [new DialogButton(DiskUsageWindowMsg.KeepPreviousMetric, false, IsDefault: true, IsCancel: true), new DialogButton(DiskUsageWindowMsg.UseLimitedMetric, true)], closer: _reviewCloser);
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
        private Task ApplyViewAsync() => RunAsync(DiskUsageWindowMsg.ApplyingComparisonView, async token =>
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
            _appliedDescription.Text = Fmt.Lines(
                Fmt.Parts(DiskUsageWindowMsg.AppliedViewText, DiskUsageWindowMsg.ChangeCohortChoiceText(_applied.Cohort), OrderChoice(_applied.Order), DiskUsageWindowMsg.ComparedSideChoiceText(_applied.QuerySide),
                    string.IsNullOrWhiteSpace(_applied.Query) ? DiskUsageWindowMsg.NoTextQueryText : LocalizedText.Of(MessageArg.Text(_applied.Query, 240)),
                    _applied.CaseSensitive ? DiskUsageMsg.QueryCaseSensitiveText : null),
                _queryResult is null ? null : Fmt.Parts(DiskUsageWindowMsg.DefiniteRowsCountText((long)_queryResult.Definite), DiskUsageWindowMsg.UncertainRowsCountText((long)_queryResult.Unknown),
                    _applied.ShowUnknown ? DiskUsageWindowMsg.ShowingUncertainRowsText : DiskUsageWindowMsg.ShowingDefiniteRowsText));
        }
        private Task InspectAsync() => RunAsync(DiskUsageWindowMsg.ReadingRecordedComparisonDetails, async token =>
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
        private sealed record SideRead(AnalysisComparisonAccountingEntity? Entity, AnalysisDatasetPage<AnalysisPathMetadata>? Page, LocalizedText Details);
        private async Task<SideRead> ReadSideAsync(Side side, AnalysisComparisonAccountingEntity? entity, CancellationToken token)
        {
            if (entity is null) return new(null, null, side.Previous ? DiskUsageWindowMsg.NoRecordedPreviousSideThisDoesText : DiskUsageWindowMsg.NoRecordedCurrentSideHistoricalPathsText);
            var full = await _result!.ReadSideAsync(side.Previous, entity.Id, token);
            var page = await _result.ReadMembersAsync(side.Previous, entity.Id, 0, PageSize, token);
            var location = page.Rows.Length == 0 ? DiskUsageWindowMsg.NoRepresentativePathText
                : ShownLocation(await new AnalysisReportLineage(side.Previous ? _previousSource : _currentSource).ResolveAsync(page.Rows[0], token));
            // L-10: the details give the rounded amount and the exact one.
            return new(full, page, Fmt.Lines(
                DiskUsageWindowMsg.RecordedLocationText(location),
                RecordedValue(full.Value, _publishedMetric),
                Fmt.Parts(DiskUsageWindowMsg.ObservedPathsNumberText((long)full.ObservedPaths), full.DirectorySelf ? DiskUsageWindowMsg.DirectorySelfText : DiskUsageWindowMsg.FileObservationsText),
                DiskUsageWindowMsg.FreshEvidenceText(full.Fresh ? DiskUsageWindowMsg.YesText : DiskUsageWindowMsg.NoText),
                DiskUsageWindowMsg.ModifiedAtText(full.ModifiedUtc is { } modified ? DiskSpaceViewModel.LocalTime(modified) : DiskUsageMsg.UnavailableText),
                DiskUsageWindowMsg.ObservedIdentityText(Recorded(full.ObservedIdentity)),
                DiskUsageWindowMsg.VersionEvidenceText(Recorded(full.VersionEvidence)),
                DiskUsageWindowMsg.AttributionParentText(Recorded(full.AttributionParent?.ToString(CultureInfo.InvariantCulture))),
                DiskUsageWindowMsg.CapturedMetadataNoProofText));
            static LocalizedText Recorded(string? value) => value is null ? DiskUsageMsg.UnavailableText : LocalizedText.Of(MessageArg.Text(value, 4096));
        }
        private static void ApplySide(Side side, SideRead value, LocalizedText explanation)
        {
            side.Entity = value.Entity;
            side.Heading = Fmt.Lines(explanation, value.Details);
            ShowMembers(side, value.Page);
        }
        /// <summary>L-10: the rounded amount and, where it says more, the exact one.</summary>
        private static LocalizedText RecordedValue(AnalysisMeasurement value, AnalysisMetric metric) => !value.IsKnown || metric == AnalysisMetric.Files
            ? DiskUsageWindowMsg.RecordedValueText(Compared.Value(value, metric))
            : DiskUsageWindowMsg.RecordedValueExactText(Compared.Value(value, metric), Compared.Value(value, metric, true));
        private static LocalizedText ShownLocation(string? location) => location is null ? AnalysisReportLineage.TooLong : DialogText.ShownPath(location);
        private static void ShowMembers(Side side, AnalysisDatasetPage<AnalysisPathMetadata>? page)
        {
            side.Page = page;
            side.LocatedPath = null;
            side.Shown = side.Heading;
            side.Members.ItemsSource = page?.Rows;
            side.Members.SelectedIndex = -1;
            side.Range.Text = page is null || page.Rows.Length == 0 ? DiskUsageWindowMsg.NoObservedPathsOnSide
                : DiskUsageWindowMsg.ObservedPathsRange((long)page.Offset + 1, (long)page.NextOffset, (long)page.Total);
        }
        private Task MembersAsync(Side side, bool next) => RunAsync(DiskUsageWindowMsg.ReadingObservedPaths, async token =>
        {
            if (_result is null || _selected is null || side.Entity is null || side.Page is null || !next && side.Page.Offset == 0 || next && !side.Page.HasMore) return;
            var page = next ? await _result.ReadMembersAsync(side.Previous, side.Entity.Id, side.Page.NextOffset, PageSize, token)
                : await _result.ReadMembersBeforeAsync(side.Previous, side.Entity.Id, side.Page.Offset, PageSize, token);
            token.ThrowIfCancellationRequested();
            _publishing = true;
            try { ShowMembers(side, page); }
            finally { _publishing = false; }
        });
        private Task LocateAsync(Side side) => RunAsync(DiskUsageWindowMsg.ReadingRecordedLocation, async token =>
        {
            side.LocatedPath = null;
            side.Shown = side.Heading;
            if (side.Members.SelectedItem is not AnalysisPathMetadata path) return;
            string? location = await new AnalysisReportLineage(side.Previous ? _previousSource : _currentSource).ResolveAsync(path, token);
            token.ThrowIfCancellationRequested();
            ShowLocatedPath(side, path, location);
        });
        private void ShowLocatedPath(Side side, AnalysisPathMetadata path, string? location)
        {
            _focusedPath = path.Id;
            _previousFocus = side.Previous;
            side.LocatedPath = (path.Id, location ?? "");
            side.Shown = Fmt.Lines(DiskUsageWindowMsg.SelectedRecordedPathText(ShownLocation(location)), DiskUsageWindowMsg.PathNumberText((long)path.Id), side.Heading);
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
