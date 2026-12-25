using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.App.Services;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    internal sealed record ReportOptions(AnalysisReportFormat Format, AnalysisReportScope Scope, bool RedactPaths)
    {
        internal AnalysisReportViewKind ViewKind { get; init; }
        internal AnalysisChartFormat? ChartFormat { get; init; }
        internal bool ComparisonBundle { get; init; }
        internal bool ComparisonReport { get; init; }
        internal int ChartWidth { get; init; } = 1280;
        internal int ChartHeight { get; init; } = 960;
        internal AnalysisReportFormat CaptureFormat => ChartFormat is null ? Format : AnalysisReportFormat.Csv;
        [Technical] internal string Extension => ComparisonBundle ? ".fcdsc" : ChartFormat is { } chart ? chart == AnalysisChartFormat.Svg ? ".svg" : ".png" : Format switch { AnalysisReportFormat.Markdown => ".md", AnalysisReportFormat.Html => ".html", _ => ".csv" };
        internal LocalizedText Description => ComparisonReport && ChartFormat is null ? DescribeComparison() : ComparisonBundle ? DiskUsageWindowMsg.ComparisonBundleHelpText(".fcdsc")
            : ChartFormat is not null ? DescribeChart() : DescribeRows();

        private LocalizedText DescribeComparison() => Fmt.Sentences(
            Scope == AnalysisReportScope.EntireResult ? DiskUsageWindowMsg.ExportEntireComparisonHelpText : DiskUsageWindowMsg.ExportComparisonQueryHelpText,
            DiskUsageWindowMsg.ComparisonReportIncludesText,
            Format == AnalysisReportFormat.Csv ? DiskUsageWindowMsg.ComparisonCsvStreamsText : DiskUsageWindowMsg.ComparisonReportLimitedText(AnalysisLimits.ChartLeaves),
            RedactPaths ? DiskUsageWindowMsg.ComparisonReportRedactedText : DiskUsageWindowMsg.ComparisonReportSensitiveText,
            DiskUsageWindowMsg.ComparisonReportExcludesText);

        private LocalizedText DescribeChart() => Fmt.Sentences(
            DiskUsageWindowMsg.ExportChartHelpText(ChartWidth, ChartHeight),
            RedactPaths ? DiskUsageWindowMsg.ImageRedactedText : DiskUsageWindowMsg.ImageSensitiveText,
            ComparisonReport ? DiskUsageWindowMsg.ComparisonImageIncludesText : null,
            DiskUsageWindowMsg.ImageMemoryBoundedText);

        private LocalizedText DescribeRows() => Fmt.Sentences(
            Scope switch
            {
                AnalysisReportScope.FilteredView => ViewKind switch
                {
                    AnalysisReportViewKind.GroupOverview or AnalysisReportViewKind.SmallGroups => DiskUsageWindowMsg.ExportGroupsHelpText,
                    AnalysisReportViewKind.GroupMembers or AnalysisReportViewKind.SmallGroupMembers => DiskUsageWindowMsg.ExportGroupMembersHelpText,
                    AnalysisReportViewKind.SmallItems => DiskUsageWindowMsg.ExportSmallItemsHelpText,
                    _ => DiskUsageWindowMsg.ExportFolderRowsHelpText
                },
                AnalysisReportScope.SelectedRows => DiskUsageWindowMsg.ExportMarkedPathsHelpText,
                _ => Format == AnalysisReportFormat.Csv ? DiskUsageWindowMsg.ExportEveryRowHelpText : DiskUsageWindowMsg.ExportSummaryHelpText(AnalysisLimits.ChartLeaves)
            },
            Scope == AnalysisReportScope.FilteredView ? DiskUsageWindowMsg.PaginationDoesNotLimitText : null,
            Format != AnalysisReportFormat.Csv && Scope != AnalysisReportScope.EntireResult ? DiskUsageWindowMsg.HumanReportLimitedText(AnalysisLimits.ChartLeaves) : null,
            RedactPaths ? DiskUsageWindowMsg.ReportRedactedText : DiskUsageWindowMsg.ReportSensitiveText,
            Scope == AnalysisReportScope.FilteredView && ViewKind is AnalysisReportViewKind.GroupOverview or AnalysisReportViewKind.SmallGroups
                ? DiskUsageWindowMsg.GroupsStayLabelledText : DiskUsageWindowMsg.BucketsStayInSummaryText,
            DiskUsageWindowMsg.ReportExcludesText);

        /// <summary>The formats of a report, then the pictures of the shown chart.</summary>
        internal static string[] FormatChoices(Func<string, string> chartAs) =>
            [.. Enum.GetValues<AnalysisReportFormat>().Select(format => DiskUsageWindowMsg.ReportFormatChoice(format)), chartAs(SvgPicture), chartAs(PngPicture)];
        [Technical] private const string SvgPicture = "SVG (.svg)", PngPicture = "PNG (.png)";
    }

    internal static async Task<ReportOptions?> ReviewReportOptionsAsync(ViewModels.IDialogService dialogs, bool folderView, int marked, CancellationToken cancellation, AnalysisReportViewKind viewKind = AnalysisReportViewKind.NamespaceRows)
    {
        var format = new ComboBox { ItemsSource = ReportOptions.FormatChoices(format => DiskUsageWindowMsg.CurrentChartAs(format)), SelectedIndex = 0 };
        var scopes = new List<(string Label, AnalysisReportScope Scope)>();
        if (folderView) scopes.Add((viewKind switch { AnalysisReportViewKind.GroupOverview or AnalysisReportViewKind.SmallGroups => DiskUsageWindowMsg.AccountingGroupsScope,
            AnalysisReportViewKind.GroupMembers or AnalysisReportViewKind.SmallGroupMembers => DiskUsageWindowMsg.GroupMembersScope, AnalysisReportViewKind.SmallItems => DiskUsageWindowMsg.SmallItemsScope, _ => DiskUsageWindowMsg.FilteredFolderScope }, AnalysisReportScope.FilteredView));
        if (marked != 0) scopes.Add((DiskUsageWindowMsg.MarkedPathsScope(marked), AnalysisReportScope.SelectedRows));
        scopes.Add((DiskUsageWindowMsg.EntireResultScope, AnalysisReportScope.EntireResult));
        var scope = new ComboBox { ItemsSource = scopes.Select(value => value.Label).ToArray(), SelectedIndex = 0 };
        var redact = new CheckBox { Content = DiskUsageWindowMsg.OmitNamesAndLocations, IsChecked = true };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var size = new ComboBox { ItemsSource = new[] { "960 × 720", "1280 × 960", "1600 × 1200" }, SelectedIndex = 1, IsVisible = false };
        AutomationProperties.SetName(size, DiskUsageWindowMsg.ChartImageDimensions);
        AutomationProperties.SetName(format, DiskUsageWindowMsg.ReportFormat); AutomationProperties.SetName(scope, DiskUsageWindowMsg.ReportScope);
        ReportOptions Read() => new(format.SelectedIndex < 3 ? (AnalysisReportFormat)format.SelectedIndex : AnalysisReportFormat.Markdown, scopes[scope.SelectedIndex].Scope, redact.IsChecked == true)
        { ViewKind = viewKind, ChartFormat = format.SelectedIndex >= 3 ? (AnalysisChartFormat)(format.SelectedIndex - 3) : null,
            ChartWidth = size.SelectedIndex switch { 0 => 960, 2 => 1600, _ => 1280 }, ChartHeight = size.SelectedIndex switch { 0 => 720, 2 => 1200, _ => 960 } };
        void Update()
        {
            bool chart = format.SelectedIndex >= 3; size.IsVisible = chart; scope.IsEnabled = !chart;
            if (chart && folderView && scope.SelectedIndex != 0) scope.SelectedIndex = 0;
            if (format.SelectedIndex >= 0 && scope.SelectedIndex >= 0) detail.Text = Read().Description;
        }
        format.SelectionChanged += (_, _) => Update(); scope.SelectionChanged += (_, _) => Update(); size.SelectionChanged += (_, _) => Update(); redact.IsCheckedChanged += (_, _) => Update(); Update();
        var body = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = DiskUsageWindowMsg.ChooseReportToShare, TextWrapping = TextWrapping.Wrap },
            format, scope, size, redact, detail } };
        if (!folderView) body.Children.Add(new TextBlock { Text = DiskUsageWindowMsg.NoCurrentViewToCapture, TextWrapping = TextWrapping.Wrap });
        var closer = new ViewModels.DialogCloser();
        using var close = cancellation.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => closer.Close(false)));
        var choice = await dialogs.ShowCustomAsync(DiskUsageWindowMsg.ChooseReportScope, body,
            [new ViewModels.DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true), new ViewModels.DialogButton(DiskUsageWindowMsg.ChooseDestination, true)
                { IsAvailable = () => format.SelectedIndex >= 0 && scope.SelectedIndex >= 0 && (Read().ChartFormat is null || folderView) && (Read().Scope != AnalysisReportScope.SelectedRows || Read().Format == AnalysisReportFormat.Csv || marked <= AnalysisLimits.ChartLeaves) }], format, closer: closer);
        return choice is true ? Read() : null;
    }

    private sealed partial class IndexedSessionView
    {
        private readonly Button _exportReport = new() { Content = DiskUsageWindowMsg.ExportReport };
        private async Task ExportReportAsync()
        {
            if (_disposed || _persistenceBusy || !HasInventoryStore) return;
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _persistenceBusy = true; Interaction(true); RefreshIndexedPersistence();
            try
            {
                var chart = (_chartMode.SelectedIndex == 1 ? (Controls.DiskSpace.AnalysisChartControl)_sunburst : _treemap).CaptureExportView();
                var view = CapturePublishedView(); var marks = _selection.Marks.Order().ToImmutableArray();
                await using var source = await _source.RetainAsync(cancel.Token);
                var viewKind = _grouping is null ? _explorer.OtherScopeKey is null ? AnalysisReportViewKind.NamespaceRows : AnalysisReportViewKind.SmallItems
                    : _groupKey is null ? _grouping.OtherScopeKey is null ? AnalysisReportViewKind.GroupOverview : AnalysisReportViewKind.SmallGroups
                    : _grouping.OtherScopeKey is null ? AnalysisReportViewKind.GroupMembers : AnalysisReportViewKind.SmallGroupMembers;
                var options = await ReviewReportOptionsAsync(_window._dialogs, true, marks.Length, cancel.Token, viewKind);
                if (options is null) return; cancel.Token.ThrowIfCancellationRequested();
                var filter = new AnalysisFilterRequest(view.Query, view.CaseSensitive, view.ShowUnknown, view.Root) { RootDisplayIds = view.RootDisplayIds, PanelFilter = view.PanelFilter };
                Task<AnalysisCapturedReport> captureTask = Capture();
                async Task<AnalysisCapturedReport> Capture() => options.Scope == AnalysisReportScope.FilteredView
                    ? _grouping is not null ? await source.CaptureViewReportAsync(_grouping, _groupKey, options.CaptureFormat, view.Sort, view.SortDescending, cancel.Token)
                        : await source.CaptureViewReportAsync(_explorer, _scope, options.CaptureFormat, SavedIndexedSort(view.Sort), view.SortDescending, cancel.Token)
                    : await source.CaptureReportAsync(view.Metric, options.CaptureFormat, options.Scope, filter, _scope, marks,
                    _shownPage?.Scope is { } shownFolder ? DialogText.WholeName(AnalysisNames.DisplayName(shownFolder.Path)) : DiskUsageWindowMsg.AllCapturedLocationsNameText,
                    SavedIndexedSort(view.Sort), view.SortDescending, cancel.Token);
                var closer = new ViewModels.DialogCloser();
                try
                {
                    if (!captureTask.IsCompleted)
                    {
                        var dismissed = _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.PreparingReport, new TextBlock { Text = DiskUsageWindowMsg.PreparingReportScope, TextWrapping = TextWrapping.Wrap },
                            [new ViewModels.DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
                        if (await Task.WhenAny(captureTask, dismissed) == dismissed) cancel.Cancel();
                    }
                    await using var report = await captureTask; closer.Close(null);
                    await using var image = options.ChartFormat is { } imageFormat ? await AnalysisCapturedChart.CaptureAsync(_services!.Io, report, chart ?? throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.NoCurrentChartText), imageFormat, options.ChartWidth, options.ChartHeight, options.RedactPaths, cancel.Token) : null;
                    var descriptor = source.Descriptor;
                    var status = await _window.ExportExternalInventoryAsync(_services!, ExportObservation(descriptor.Identity, descriptor.Coverage, descriptor.Taint), cancel.Token,
                        (prepared, folder, name, token) => image is null ? prepared.ExportReportAsync(report, folder, name, options.RedactPaths, token) : prepared.ExportChartAsync(image, folder, name, options.RedactPaths, token), RememberViewCloseFailure, options);
                    if (!_disposed && status is not null) PersistenceStatus = status;
                }
                finally { closer.Close(null); }
            }
            catch (OperationCanceledException) { if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ReportCanceled; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or AggregateException or OverflowException or FormatException)
            { RememberViewCloseFailure(error); if (!_disposed) PersistenceStatus = DiskUsageWindowMsg.ReportFailed(ErrorText.ForPeople(error)); }
            finally { _persistenceBusy = false; Interaction(false); if (!_disposed) RefreshIndexedPersistence(); }
        }
    }
    private sealed partial class SessionView
    {
        private readonly Button _exportReport = new() { Content = DiskUsageWindowMsg.ExportReport };
        private async Task ExportReportAsync()
        {
            if (_disposed || IsComparison || _persistenceBusy || !Model.CanExport || _actualWork.HasUnconfirmedClose || Model.HistoryServices is not { } services) return;
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Model.HistoryLifetime, _window._indexedLifetime.Token);
            _persistenceBusy = true; Model.Interaction(true); Refresh();
            try
            {
                var chart = (_mode.SelectedIndex == 1 ? (Controls.DiskSpace.AnalysisChartControl)_sunburst : _treemap).CaptureExportView();
                using var revision = Model.CaptureDisplayedRevision(); var tree = Model.Tree!; var view = Model.PublishedReportView;
                string folder = Model.Selection.Scope; var marks = Model.Selection.Marks.Order().ToImmutableArray();
                var scopeInfo = AnalysisSavedCatalog.SplitAggregationScope(folder);
                var viewKind = tree.GroupingDimension == AnalysisGroupingDimension.FolderHierarchy ? scopeInfo.Skipped == 0 ? AnalysisReportViewKind.NamespaceRows : AnalysisReportViewKind.SmallItems
                    : scopeInfo.Scope == AnalysisTree.RootKey ? scopeInfo.Skipped == 0 ? AnalysisReportViewKind.GroupOverview : AnalysisReportViewKind.SmallGroups
                    : scopeInfo.Skipped == 0 ? AnalysisReportViewKind.GroupMembers : AnalysisReportViewKind.SmallGroupMembers;
                var options = await ReviewReportOptionsAsync(_window._dialogs, true, marks.Length, cancel.Token, viewKind);
                if (options is null) return; cancel.Token.ThrowIfCancellationRequested();
                var captureTask = AnalysisCapturedMemoryReport.CaptureAsync(revision, tree, services.Io, options.CaptureFormat, options.Scope, folder, marks, view.Sort, view.SortDescending, cancel.Token,
                    context: new(view.Query, view.CaseSensitive, view.ShowUnknown, view.Root) { PanelFilter = view.PanelFilter });
                var closer = new ViewModels.DialogCloser();
                try
                {
                    if (!captureTask.IsCompleted)
                    {
                        var dismissed = _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.PreparingReport, new TextBlock { Text = DiskUsageWindowMsg.PreparingReportScope, TextWrapping = TextWrapping.Wrap },
                            [new ViewModels.DialogButton(DialogContractsMsg.Cancel, false, IsDefault: true, IsCancel: true)], closer: closer);
                        if (await Task.WhenAny(captureTask, dismissed) == dismissed) cancel.Cancel();
                    }
                    await using var report = await captureTask; closer.Close(null);
                    await using var image = options.ChartFormat is { } imageFormat ? await AnalysisCapturedChart.CaptureAsync(services.Io, report, chart ?? throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.NoCurrentChartText), imageFormat, options.ChartWidth, options.ChartHeight, options.RedactPaths, cancel.Token) : null;
                    var snapshot = revision.Snapshot;
                    var status = await _window.ExportExternalInventoryAsync(services, ExportObservation(snapshot.Identity, snapshot.Coverage, snapshot.Taint), cancel.Token,
                        (prepared, destination, name, token) => image is null ? prepared.ExportReportAsync(report, destination, name, options.RedactPaths, token) : prepared.ExportChartAsync(image, destination, name, options.RedactPaths, token), _actualWork.RecordUnconfirmedClose, options);
                    if (!_disposed && status is not null) Model.SetStatus(status);
                }
                finally { closer.Close(null); }
            }
            catch (OperationCanceledException) { if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.ReportCanceled); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or AggregateException or OverflowException or FormatException)
            { _actualWork.RecordUnconfirmedClose(error); if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.ReportFailed(ErrorText.ForPeople(error))); }
            finally { _persistenceBusy = false; Model.Interaction(false); if (!_disposed) Refresh(); }
        }
    }
}
