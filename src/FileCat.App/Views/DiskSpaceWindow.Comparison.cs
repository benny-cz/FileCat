using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.ViewModels;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    /// <summary>Words of the language in which a comparison is searched; the same in every language.</summary>
    [Tokens]
    private static class ComparisonQueryWords
    {
        internal const string All = "name/path/ext/type, size/allocated/delta, modified, root, state", Last = "change", Operators = "AND/OR/NOT";
        internal const string Example = "delta>1MiB OR change:removed";
    }

    /// <summary>The words that both comparison views use for the same thing.</summary>
    private static class Compared
    {
        internal static string[] Metrics => [.. Enum.GetValues<AnalysisMetric>().Select(metric => DiskUsageMsg.MetricTitle(metric))];

        /// <summary>What a chart draws: the current amounts (0) or the previous ones (1).</summary>
        internal static string[] SideChoices => [DiskUsageWindowMsg.ComparedAmountsChoice(ComparedCapture.Current), DiskUsageWindowMsg.ComparedAmountsChoice(ComparedCapture.Previous)];

        /// <summary>Two lines, one for each of the compared analyses.</summary>
        internal static LocalizedText BothDetails(LocalizedText previous, LocalizedText current) => DialogText.Paragraphs(
            Fmt.Lines(DiskUsageMsg.ComparedSideNameText(ComparedCapture.Previous), previous),
            Fmt.Lines(DiskUsageMsg.ComparedSideNameText(ComparedCapture.Current), current));

        internal static LocalizedText BothSides(LocalizedText previous, LocalizedText current) => Fmt.Lines(
            Fmt.LabelValue(DiskUsageMsg.ComparedSideNameText(ComparedCapture.Previous), previous),
            Fmt.LabelValue(DiskUsageMsg.ComparedSideNameText(ComparedCapture.Current), current));

        /// <summary>What a chart shows: the side, the metric and the scope.</summary>
        internal static LocalizedText ChartAmounts(bool previous, AnalysisMetric metric, string scope) =>
            Fmt.Parts(DiskUsageMsg.RecordedAmountsText(Side(previous)), DiskSpaceViewModel.MetricTitle(metric), DialogText.WholeName(scope));

        internal static LocalizedText Change(AnalysisChange change) => DiskUsageWindowMsg.ObservedChangeText(Enum.IsDefined(change) ? change : AnalysisChange.Unknown);

        // L-10: amounts in the charts' units ("1,2 MiB"); the exact bytes are in the rows' and totals' tooltips.
        internal static LocalizedText Value(AnalysisMeasurement measurement, AnalysisMetric metric, bool exact = false) => !measurement.IsKnown
            ? DiskSpaceViewModel.UnavailableLabel(measurement.State)
            : exact ? DiskSpaceViewModel.ExactAmount(measurement.Value!.Value, metric) : DiskSpaceViewModel.Amount(measurement.Value!.Value, metric);

        internal static LocalizedText Delta(AnalysisDelta? delta, AnalysisMetric metric, bool exact = false)
        {
            if (delta is not { } value) return DiskUsageMsg.UnknownText;
            var amount = exact ? DiskSpaceViewModel.ExactAmount(value.Magnitude, metric) : DiskSpaceViewModel.Amount(value.Magnitude, metric);
            return value.Magnitude == 0 ? amount : value.Negative ? DiskUsageWindowMsg.AmountLessText(amount) : DiskUsageWindowMsg.AmountMoreText(amount);
        }

        /// <summary>L-10: a row's exact figures, for its tooltip.</summary>
        /// <param name="none">What stands for a side that has no such entry.</param>
        internal static LocalizedText Exact(AnalysisMeasurement? previous, AnalysisMeasurement? current, AnalysisDelta? delta, AnalysisMetric metric, LocalizedText none) =>
            DiskUsageWindowMsg.ExactComparedAmountsText(previous is { } old ? Value(old, metric, true) : none, current is { } now ? Value(now, metric, true) : none, Delta(delta, metric, true));

        internal static LocalizedText Relative(AnalysisDelta? delta, double? percent) => delta is null ? DiskUsageWindowMsg.RelativeChangeUnknownText
            : percent is not { } value ? DiskUsageWindowMsg.NewFromZeroText
            : value > 0 ? DiskUsageWindowMsg.RelativeGrowthText(value)
            : value < 0 ? DiskUsageWindowMsg.RelativeShrinkageText(-value) : DiskUsageWindowMsg.RelativeStandstillText(value);

        internal static LocalizedText Totals(AnalysisTotals previous, AnalysisTotals current, AnalysisDelta? change, AnalysisMetric metric, bool exact = false) =>
            DiskUsageWindowMsg.ComparedTotalsText(Total(previous, metric, exact), Total(current, metric, exact), Delta(change, metric, exact));

        private static LocalizedText Total(AnalysisTotals total, AnalysisMetric metric, bool exact)
        {
            if (!total.CompatibleBasis) return DiskUsageWindowMsg.NoCombinedTotalText;
            var known = Value(AnalysisMeasurement.Known(total.Known), metric, exact);
            return Fmt.Parts(total.IdentityUnverified > 0
                    ? DiskUsageWindowMsg.KnownAndUnverifiedText(known, exact ? DiskSpaceViewModel.ExactBytes(total.IdentityUnverified) : DiskSpaceViewModel.Bytes(total.IdentityUnverified))
                    : DiskUsageMsg.KnownAmountText(known),
                total.Missing.Count > 0 ? DiskUsageWindowMsg.UnavailableMeasurementsCountText((long)total.Missing.Values.Aggregate(0ul, (a, b) => checked(a + b))) : null);
        }

        /// <summary>What the two compared analyses have in common.</summary>
        internal static LocalizedText Kind(bool structural, AnalysisComparisonCompatibility compatibility) => structural ? DiskUsageWindowMsg.ExplicitStructuralComparisonText
            : compatibility.VerifiedIdentityContext ? DiskUsageWindowMsg.RecordedComparisonText : DiskUsageWindowMsg.PathBasedComparisonText;

        /// <summary>How many rows an exported report has.</summary>
        internal static LocalizedText ReportRows(long rows, long matching, bool limited) => limited
            ? DiskUsageWindowMsg.AccountingRowsLimitedText((long)rows, (long)matching) : DiskUsageWindowMsg.AccountingRowsCapturedText((long)rows);

        internal static ComparedCapture Side(bool previous) => previous ? ComparedCapture.Previous : ComparedCapture.Current;
    }
    private sealed partial class SessionView
    {
        private StackPanel? _comparisonHeading, _comparisonFooter;
        private ComboBox? _comparisonStatus;
        private TextBox? _comparisonQuery;
        private AnalysisComparisonQueryResult? _comparisonQueryResult;
        private CancellationTokenSource? _comparisonQueryCancel;
        private int _comparisonQueryGeneration;
        private ListBox? _comparisonRows;
        private double ComparisonMinimumHeight => (_comparisonHeading?.DesiredSize.Height ?? 0) + (_comparisonFooter?.DesiredSize.Height ?? 0) + (_comparisonChartHost?.IsVisible == true ? _comparisonChartHost.DesiredSize.Height : 0) + 220;
        private TextBlock SessionText(string text, double? size = null)
        {
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            if (size.HasValue)
            {
                label.Bind(TextBlock.FontSizeProperty, new Binding(nameof(FontSize))
                {
                    Source = _window,
                    Converter = new FuncValueConverter<double, double>(value => Math.Max(value, size.Value))
                });
                if (size.Value >= 18) label.FontWeight = FontWeight.SemiBold;
            }
            return label;
        }

        private void ShowComparison(AnalysisComparisonResult comparison)
        {
            var savedView = Model.ComparisonView;
            _comparisonQueryResult = Model.TakeRestoredComparisonQuery();
            foreach (var child in Children) child.IsVisible = false;
            var heading = _comparisonHeading = new StackPanel { Spacing = 7, Margin = new Thickness(10, 5) };
            heading.Children.Add(SessionText(DiskUsageWindowMsg.CompareObservationsTitle(DiskSpaceViewModel.MetricTitle(comparison.Metric)), 20));
            heading.Children.Add(SessionText(DiskUsageWindowMsg.ExportCapturedComparisonReportsSelectedRecorded));
            heading.Children.Add(SessionText(DiskUsageWindowMsg.SavedPrevious(AnalysisPreviousLabel.DisplayName(Model.ComparisonPreviousName ?? "", 240))));
            AddComparisonMetric(heading, comparison.Metric);
            var details = new StackPanel { Spacing = 7 };
            details.Children.Add(SessionText(DiskUsageWindowMsg.ComparisonIntervals(Interval(Model.ComparisonPreviousIdentity), Interval(Model.ComparisonCurrentIdentity))));
            LocalizedText Totals(bool exact) => Compared.Totals(comparison.PreviousTotals, comparison.CurrentTotals, comparison.NetChange, comparison.Metric, exact);
            var totals = Totals(exact: false);
            var totalsText = SessionText(totals, 16);
            ToolTip.SetTip(totalsText, new RichTip(DiskUsageWindowMsg.ExactAmounts, detail: Totals(exact: true)));
            heading.Children.Add(totalsText);
            details.Children.Add(SessionText(Fmt.Lines([.. comparison.Compatibility.Explanations])));
            var comparisonKind = Fmt.Parts(Compared.Kind(Model.ComparisonIsStructural, comparison.Compatibility), comparison.Compatibility.ComparableTotals ? null : DiskUsageWindowMsg.LimitedPartText);
            var evidence = new Expander { Header = SessionText(Fmt.Parts(comparisonKind, DiskUsageWindowMsg.DetailsAndCompatibilityText)), Content = details, IsExpanded = false };
            AutomationProperties.SetName(evidence, DiskUsageWindowMsg.ComparisonObservationDetailsCompatibility); heading.Children.Add(evidence);
            if (comparison.Taint.HasFlag(AnalysisTaint.PrivilegedDerived)) heading.Children.Add(SessionText(DiskUsageWindowMsg.ContainsPrivilegedDerivedObservationsPrivate));
            var list = _comparisonRows = new ListBox { MinHeight = 180, Focusable = true, SelectionMode = SelectionMode.Single };
            var count = SessionText(""); AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
            var status = _comparisonStatus = new ComboBox
            {
                MinWidth = 180,
                ItemsSource = Enum.GetValues<AnalysisComparisonCohort>().Select(cohort => DiskUsageWindowMsg.CohortChoice(cohort)).ToArray(),
                SelectedIndex = (int)savedView.Cohort
            };
            var sort = new ComboBox { MinWidth = 180, ItemsSource = Enum.GetValues<AnalysisComparisonOrder>().Select(order => DiskUsageWindowMsg.RankingChoice(order)).ToArray(), SelectedIndex = (int)savedView.Order };
            AutomationProperties.SetName(status, DiskUsageWindowMsg.ComparisonStatus); AutomationProperties.SetName(sort, DiskUsageWindowMsg.ComparisonSort);
            ToolTip.SetTip(status, new RichTip(DiskUsageWindowMsg.ComparisonStatus, detail: DiskUsageWindowMsg.ShowAddedRemovedGrownShrunkMoved));
            ToolTip.SetTip(sort, new RichTip(DiskUsageWindowMsg.ComparisonRanking, detail: DiskUsageWindowMsg.AbsoluteDifferenceDefaultRelativeRankingExplicit));
            var filterBody = new StackPanel { Spacing = 7 };
            var filters = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { status, sort } }; filterBody.Children.Add(filters);
            var query = _comparisonQuery = new TextBox { Text = savedView.Query, PlaceholderText = DiskUsageWindowMsg.ComparisonQueryExample(ComparisonQueryWords.Example), MaxLength = AnalysisLimits.QueryBytes, MinWidth = 180,
                // L-16: the query takes the width it has (at least 180 px), on a row of its own, rather than a fixed 310 px.
                HorizontalAlignment = HorizontalAlignment.Stretch };
            var querySide = new ComboBox { ItemsSource = Enum.GetValues<AnalysisComparisonSide>().Select(side => DiskUsageWindowMsg.QuerySideChoice(side)).ToArray(), SelectedIndex = (int)savedView.QuerySide, MinWidth = 180 };
            var sensitive = new CheckBox { Content = DiskUsageWindow2Msg.CaseSensitive, IsChecked = savedView.CaseSensitive };
            var queryError = SessionText(string.IsNullOrWhiteSpace(savedView.Query) ? "" : DiskUsageWindowMsg.RestoredAppliedQuery(savedView.Query)); AutomationProperties.SetLiveSetting(queryError, AutomationLiveSetting.Assertive);
            var unknown = new CheckBox { Content = DiskUsageWindowMsg.InspectUncertainQueryMatches, IsVisible = _comparisonQueryResult is { Unknown.IsEmpty: false }, IsChecked = savedView.ShowUnknown };
            AutomationProperties.SetName(query, DiskUsageWindowMsg.ComparisonQuery); AutomationProperties.SetName(querySide, DiskUsageWindowMsg.ComparisonQuerySide);
            AutomationProperties.SetName(unknown, DiskUsageWindowMsg.InspectUncertainComparisonMatches);
            string queryHelp = DiskUsageWindowMsg.ComparisonQueryHelp(ComparisonQueryWords.All, ComparisonQueryWords.Last, ComparisonQueryWords.Operators);
            ToolTip.SetTip(query, new RichTip(DiskUsageWindowMsg.ComparisonQuery, detail: queryHelp)); AutomationProperties.SetHelpText(query, queryHelp);
            var apply = new Button { Content = DiskUsageWindowMsg.ApplyComparisonQuery };
            // R3-3: the query controls whose outcome the status line reports: those it opened with, last applied or tried, or
            // cleared. Avalonia raises TextChanged through the dispatcher, after the change that caused it, and a quick query can
            // finish first; only controls that differ from these are an edit still to apply.
            (string Query, bool CaseSensitive, int Side) reported = (savedView.Query, savedView.CaseSensitive, (int)savedView.QuerySide);
            (string, bool, int) Controls() => (query.Text ?? "", sensitive.IsChecked == true, querySide.SelectedIndex);
            var growth = CreateGrowthInsight();
            ((Button)growth.Child!).Click += (_, _) =>
            {
                if (!apply.IsEnabled || !Model.ComparisonReady || !comparison.Compatibility.ComparableValues) return;
                query.Text = GrowthRecipeQuery;
                querySide.SelectedIndex = (int)AnalysisComparisonSide.Current;
                _ = ApplyQuery(growthPreset: true);
            };
            SetGrowthInsightAvailability(growth, comparison.Compatibility, Model.ComparisonReady);
            heading.Children.Add(growth);
            async Task ApplyQuery(bool growthPreset = false)
            {
                if (_disposed || !apply.IsEnabled) return;
                using var actualWork = _actualWork.Enter();
                _comparisonQueryCancel?.Cancel(); using var cancel = new CancellationTokenSource(); _comparisonQueryCancel = cancel;
                int generation = ++_comparisonQueryGeneration; apply.IsEnabled = false;
                SetGrowthInsightAvailability(growth, comparison.Compatibility, ready: false);
                string expression = query.Text ?? ""; bool caseSensitive = sensitive.IsChecked == true; var side = (AnalysisComparisonSide)querySide.SelectedIndex;
                reported = (expression, caseSensitive, (int)side);
                queryError.Text = DiskUsageWindowMsg.ApplyingQueryToRecordedObservations;
                try
                {
                    var result = await Model.QueryComparisonAsync(expression, caseSensitive, side, cancel.Token);
                    if (_disposed || cancel.IsCancellationRequested || generation != _comparisonQueryGeneration) { result.Dispose(); return; }
                    var previous = _comparisonQueryResult; _comparisonQueryResult = result;
                    Model.SetComparisonView(Model.ComparisonView with { Query = expression, CaseSensitive = caseSensitive, QuerySide = side, ShowUnknown = false });
                    unknown.IsChecked = false; unknown.IsVisible = !result.Unknown.IsEmpty;
                    if (growthPreset)
                    {
                        status.SelectedIndex = (int)AnalysisComparisonCohort.Growing;
                        sort.SelectedIndex = (int)AnalysisComparisonOrder.AbsoluteDifference;
                    }
                    queryError.Text = query.Text == expression && (sensitive.IsChecked == true) == caseSensitive && querySide.SelectedIndex == (int)side
                        ? string.IsNullOrWhiteSpace(expression) ? DiskUsageWindowMsg.AppliedQueryAll : DiskUsageWindowMsg.AppliedQuery(expression)
                        : DiskUsageWindowMsg.QueryControlsChanged;
                    Filter(); previous?.Dispose();
                }
                catch (OperationCanceledException) { if (!_disposed && generation == _comparisonQueryGeneration) queryError.Text = DiskUsageWindowMsg.QueryCanceledLastAppliedRowsRemain; }
                catch (Exception ex) when (ex is FormatException or OverflowException or InvalidOperationException or InvalidDataException)
                { if (!_disposed && generation == _comparisonQueryGeneration) queryError.Text = DiskUsageMsg.FilterNotApplied(ErrorText.ForPeople(ex)); }
                finally
                {
                    if (ReferenceEquals(_comparisonQueryCancel, cancel)) _comparisonQueryCancel = null;
                    if (!_disposed)
                    {
                        apply.IsEnabled = true;
                        SetGrowthInsightAvailability(growth, comparison.Compatibility, Model.ComparisonReady);
                        Draft();
                    }
                }
            }
            apply.Click += (_, _) => _ = ApplyQuery();
            query.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = ApplyQuery(); } };
            void Draft()
            {
                if (!_disposed) Model.SetComparisonDraftChanged(query.Text != Model.ComparisonView.Query || (sensitive.IsChecked == true) != Model.ComparisonView.CaseSensitive || querySide.SelectedIndex != (int)Model.ComparisonView.QuerySide);
            }
            void Edited() { Draft(); if (!_disposed && apply.IsEnabled && Controls() != reported) queryError.Text = DiskUsageWindowMsg.QueryChangedChooseApplyComparisonQuery; }
            query.TextChanged += (_, _) => Edited(); querySide.SelectionChanged += (_, _) => Edited(); sensitive.IsCheckedChanged += (_, _) => Edited();
            var queryControls = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { querySide, sensitive, apply } };
            queryControls.Children.Add(ActionButton(DiskUsageWindowMsg.ClearComparisonQuery, () =>
            {
                _comparisonQueryCancel?.Cancel(); ++_comparisonQueryGeneration; reported = ("", sensitive.IsChecked == true, querySide.SelectedIndex);
                query.Text = ""; unknown.IsChecked = false; unknown.IsVisible = false;
                list.ItemsSource = null; _comparisonQueryResult?.Dispose(); _comparisonQueryResult = null;
                Model.SetComparisonView(Model.ComparisonView with { Query = "", ShowUnknown = false }); Draft(); queryError.Text = DiskUsageWindowMsg.AllObservationsNoQueryApplied; Filter();
            }, DiskUsageWindowMsg.RemoveComparisonQueryUncertainCohortFull));
            filterBody.Children.Add(query); filterBody.Children.Add(queryControls); filterBody.Children.Add(unknown); filterBody.Children.Add(queryError);
            var filterDisclosure = new Expander { Header = SessionText(DiskUsageWindowMsg.FilterRankComparisonRows), Content = filterBody, IsExpanded = false };
            AutomationProperties.SetName(filterDisclosure, DiskUsageWindowMsg.ComparisonQueryRankingControls); heading.Children.Add(filterDisclosure);
            AutomationProperties.SetName(list, DiskUsageWindowMsg.ComparisonRows);
            list.ItemTemplate = new FuncDataTemplate<AnalysisComparisonRow>((row, _) =>
            {
                if (row is null) return new Border();
                var body = new StackPanel { Spacing = 4, Margin = new Thickness(8, 6) };
                var title = Fmt.Parts(Compared.Change(row.Change), Compared.Delta(row.Delta, comparison.Metric), Compared.Relative(row.Delta, row.RelativePercent));
                body.Children.Add(SessionText(title, 15));
                if (row.Current is { } current) body.Children.Add(SessionText(SideLine(ComparedCapture.Current, current)));
                if (row.Previous is { } previous) body.Children.Add(SessionText(SideLine(ComparedCapture.Previous, previous)));
                body.Children.Add(SessionText(row.Evidence == AnalysisComparisonEvidence.CompatibleIdentityAndVersion ? DiskUsageWindowMsg.CompatibleIdentityEvidence : DiskUsageWindowMsg.ComparisonEvidence(row.Evidence)));
                AutomationProperties.SetName(body, Fmt.Clauses(title, DialogText.ShownPath(row.Current?.Paths[0] ?? row.Previous!.Paths[0])));
                ToolTip.SetTip(body, new RichTip(DiskUsageWindowMsg.ObservedDifference,
                    detail: Fmt.Sentences(row.Explanation, DiskUsageWindowMsg.InspectForBothPathSetsText(DiskUsageWindowMsg.ComparisonEvidenceText(row.Evidence))),
                    hints: [ExactAmounts(row)]));
                return body;
            });
            LocalizedText SideLine(ComparedCapture side, AnalysisComparisonEntity entity) => Fmt.LabelValue(DiskUsageMsg.ComparedSideNameText(side),
                Fmt.Parts(entity.Paths.Length > 1 ? DiskUsageWindowMsg.PathWithAliasesText(PathValue.Shown(entity.Paths[0]), entity.Paths.Length) : DialogText.ShownPath(entity.Paths[0]),
                    Compared.Value(entity.Value, comparison.Metric)));
            LocalizedText ExactAmounts(AnalysisComparisonRow row) => Compared.Exact(row.Previous?.Value, row.Current?.Value, row.Delta, comparison.Metric, DiskUsageWindowMsg.NoAmountText);
            bool updatingRows = false;
            void Filter()
            {
                if (_disposed || !Model.ComparisonReady || !ReferenceEquals(_comparisonRows, list)) return;
                Model.SetComparisonView(Model.ComparisonView with { Cohort = (AnalysisComparisonCohort)Math.Max(0, status.SelectedIndex), Order = (AnalysisComparisonOrder)Math.Max(0, sort.SelectedIndex), ShowUnknown = unknown.IsChecked == true });
                IEnumerable<AnalysisComparisonRow> rows = _comparisonQueryResult is { } applied
                    ? unknown.IsChecked == true ? applied.Unknown : applied.Matches : comparison.Rows;
                rows = AnalysisComparisonProjection.Apply(rows, Model.ComparisonView.Cohort, Model.ComparisonView.Order);
                var selected = list.SelectedItem as AnalysisComparisonRow;
                var anchor = Model.ComparisonView; var shown = rows.ToArray();
                selected ??= shown.SingleOrDefault(row => anchor.FocusNode != 0 && (anchor.PreviousFocus ? row.Previous : row.Current)?.NodeIds.Contains(anchor.FocusNode) == true);
                updatingRows = true;
                try { list.ItemsSource = shown; if (selected is not null && shown.Contains(selected)) list.SelectedItem = selected; }
                finally { updatingRows = false; }
                count.Text = DiskUsageWindowMsg.AccountingRowsShown(Fmt.Parts(DiskUsageWindowMsg.RowsOfTotalText(shown.Length, comparison.Rows.Length),
                    DiskUsageWindowMsg.CohortChoiceText(Model.ComparisonView.Cohort), DiskUsageWindowMsg.RankingChoiceText(Model.ComparisonView.Order),
                    _comparisonQueryResult is null ? null : DiskUsageWindowMsg.AppliedQueryPartText,
                    _comparisonQueryResult is { } filtered ? DiskUsageWindowMsg.UncertainMatchesCountText(filtered.Unknown.Length) : null));
            }
            status.SelectionChanged += (_, _) => Filter(); sort.SelectionChanged += (_, _) => Filter(); unknown.IsCheckedChanged += (_, _) => Filter();
            list.SelectionChanged += (_, _) =>
            {
                if (_disposed || updatingRows || !Model.ComparisonReady || !ReferenceEquals(_comparisonRows, list)) return;
                var row = list.SelectedItem as AnalysisComparisonRow;
                bool previous = row?.Current is null && row?.Previous is not null;
                ulong node = (previous ? row?.Previous : row?.Current)?.NodeIds.FirstOrDefault() ?? 0;
                Model.SetComparisonView(Model.ComparisonView with { FocusNode = node, PreviousFocus = previous });
            };
            list.DoubleTapped += (_, _) => _ = InspectComparisonAsync();
            list.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = InspectComparisonAsync(); } }, RoutingStrategies.Tunnel);
            var footer = _comparisonFooter = new StackPanel { Spacing = 6, Margin = new Thickness(10, 6) };
            footer.Children.Add(ActionButton(DiskUsageWindowMsg.InspectComparisonEntry, () => _ = InspectComparisonAsync(), DiskUsageWindowMsg.ReadBothPathSetsMeasuredValues));
            footer.Children.Add(ActionButton(DiskUsageWindow2Msg.CopySummary, () => _ = CopyCapturedTextAsync((Fmt.Lines(DiskSpaceViewModel.MetricTitle(comparison.Metric), totals, comparisonKind), ""), AnalysisCopied.ComparisonSummary),
                DiskUsageWindowMsg.CopyDisplayedTotalsComparisonScopeAs));
            AddComparisonPersistence(footer);
            footer.Children.Add(SessionText(DiskUsageWindowMsg.OfflineMetadataComparisonReportedAllocationNot));
            var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
            var table = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(10, 4) };
            table.Children.Add(count); Grid.SetRow(list, 1); table.Children.Add(list);
            panel.Children.Add(heading); Grid.SetRow(table, 2); panel.Children.Add(table); Grid.SetRow(footer, 3); panel.Children.Add(footer);
            AddComparisonCharts(heading, list, panel);
            Grid.SetRowSpan(panel, 5); Children.Add(panel); Filter();
            if (savedView.FocusNode != 0)
                list.SelectedItem = list.Items.Cast<AnalysisComparisonRow>().SingleOrDefault(row =>
                    (savedView.PreviousFocus ? row.Previous : row.Current)?.NodeIds.Contains(savedView.FocusNode) == true);
        }

        private async Task InspectComparisonAsync(AnalysisComparisonRow? selected = null)
        {
            if (_disposed) return;
            using var actualWork = _actualWork.Enter();
            if (_disposed || _window._dialogs.IsOpen || Model.Comparison is not { } comparison) return;
            var row = selected ?? _comparisonRows?.SelectedItem as AnalysisComparisonRow;
            if (row is null) { _comparisonRows?.Focus(); return; }
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(SessionText(Fmt.Parts(Compared.Change(row.Change), Compared.Delta(row.Delta, comparison.Metric), Compared.Relative(row.Delta, row.RelativePercent)), 17));
            // L-10: the inspector gives the exact figures beside the rounded ones.
            body.Children.Add(SessionText(Compared.Exact(row.Previous?.Value, row.Current?.Value, row.Delta, comparison.Metric, DiskUsageWindowMsg.NoAmountText)));
            body.Children.Add(SessionText(row.Explanation));
            body.Children.Add(SessionText(DiskUsageWindowMsg.MetadataEvidence(DiskUsageWindowMsg.ComparisonEvidenceText(row.Evidence))));
            void Side(ComparedCapture side, AnalysisComparisonEntity? entity)
            {
                body.Children.Add(SessionText(Fmt.LabelValue(DiskUsageMsg.ComparedSideNameText(side),
                    entity is null ? DiskUsageWindowMsg.NoComparableEntryText : Compared.Value(entity.Value, comparison.Metric)), 16));
                if (entity is null) return;
                body.Children.Add(SessionText(Fmt.Parts(
                    DiskUsageWindowMsg.ObservedModifiedTimeText(entity.ModifiedUtc is { } modified ? DiskSpaceViewModel.LocalTime(modified) : DiskUsageMsg.UnknownText),
                    DiskUsageMsg.PathsCountText(entity.Paths.Length))));
                var paths = new ListBox
                {
                    ItemsSource = entity.Paths,
                    MaxHeight = 180,
                    MinHeight = 60,
                    ItemTemplate = new FuncDataTemplate<string>((path, _) => SessionText(path ?? ""))
                };
                AutomationProperties.SetName(paths, DiskUsageWindowMsg.ObservedPathsOfSide(side)); body.Children.Add(paths);
                var copyPath = ActionButton(DiskUsageWindowMsg.CopyDisplayedSidePath(side), () =>
                {
                    if (paths.SelectedItem is string path && CanCopyDisplayedComparisonPath(path))
                        _ = CopyCapturedTextAsync((path, ""), side == ComparedCapture.Previous ? AnalysisCopied.PreviousPath : AnalysisCopied.CurrentPath);
                }, DiskUsageWindowMsg.SelectObservedPathToCopy);
                ToolTip.SetShowOnDisabled(copyPath, true);
                UpdateComparisonPathCopy(copyPath, null);
                paths.SelectionChanged += (_, _) => UpdateComparisonPathCopy(copyPath, paths.SelectedItem as string);
                if (entity.Paths.Length == 1) paths.SelectedIndex = 0;
                body.Children.Add(copyPath);
            }
            Side(ComparedCapture.Previous, row.Previous); Side(ComparedCapture.Current, row.Current);
            if (comparison.Metric == AnalysisMetric.OnDisk)
            {
                // L-21: the bases scan both snapshots, off the UI thread; the entry opens once they are read.
                var read = await Model.ComparisonBasesAsync(row.Previous, row.Current);
                if (_disposed || _window._dialogs.IsOpen || !ReferenceEquals(Model.Comparison, comparison)) return;
                foreach (bool previous in new[] { true, false })
                {
                    string title = previous ? DiskUsageWindowMsg.PreviousRecordedMeasurementBases : DiskUsageWindowMsg.CurrentRecordedMeasurementBases;
                    body.Children.Add(SessionText(title, 16));
                    var descriptions = previous ? read.Previous : read.Current;
                    if (descriptions.IsEmpty) body.Children.Add(SessionText(DiskUsageWindowMsg.NoMeasurementBasesRecordedThisEntry));
                    var bases = new ListBox
                    {
                        ItemsSource = descriptions,
                        MaxHeight = 140,
                        MinHeight = 40,
                        ItemTemplate = new FuncDataTemplate<string>((basis, _) => SessionText(basis ?? ""))
                    };
                    AutomationProperties.SetName(bases, title); body.Children.Add(bases);
                }
            }
            string description = string.Join('\n', body.Children.OfType<TextBlock>().Select(label => label.Text));
            body.Children.Add(ActionButton(DiskUsageWindow2Msg.CopyDetails, () => _ = CopyCapturedTextAsync((description, ""), AnalysisCopied.EntryDetails),
                DiskUsageWindowMsg.CopySelectedChangesDisplayedMeasurements));
            await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.ComparisonEntry, body, [new DialogButton(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true)]);
        }

        private static LocalizedText Interval(SessionIdentity? identity) => identity is null ? DiskUsageWindowMsg.UnknownObservationIntervalText : DiskSpaceViewModel.LocalInterval(identity.StartedUtc, identity.ObservedUtc);
        private void ReleaseComparisonView()
        {
            _comparisonQueryCancel?.Cancel(); ++_comparisonQueryGeneration;
            RetireComparisonChart();
            if (_comparisonRows is null) return;
            _comparisonRows.ItemsSource = null; _comparisonRows.ItemTemplate = null; Children.Clear();
            _comparisonQueryResult?.Dispose(); _comparisonQueryResult = null;
            _comparisonRows = null; _comparisonHeading = null; _comparisonFooter = null; _comparisonStatus = null; _comparisonQuery = null;
        }
    }
}
