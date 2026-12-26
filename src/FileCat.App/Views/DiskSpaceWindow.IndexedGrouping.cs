using System.Collections.Immutable;
using System.Globalization;
using System.Text;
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
    private sealed partial class IndexedSessionView
    {
        private readonly ComboBox _group = new()
        {
            ItemsSource = Enum.GetValues<AnalysisGroupingDimension>().Select(dimension => AnalysisGroupingRules.Title(dimension).ToString()).ToArray(), SelectedIndex = 0
        };
        private readonly Button _exploreGroup, _exploreFolder;
        private readonly WrapPanel _groupEvidence = new() { ItemSpacing = 8, LineSpacing = 8, IsVisible = false };
        private readonly Button _groupCharges = new() { Content = DiskUsageWindowMsg.AccountingCharges, IsEnabled = false };
        private readonly Button _firstCharges = new() { Content = DiskUsageWindowMsg.FirstCharges, IsEnabled = false };
        private readonly Button _moreCharges = new() { Content = DiskUsageWindowMsg.MoreCharges, IsEnabled = false };
        private AnalysisDatasetGroupExplorer? _grouping;
        private GroupPage? _groupPage;
        private string? _groupKey, _groupFocus, _chargeScope;
        private AnalysisTreeItem? _selectedGroupedItem;
        private AnalysisDatasetPage<AnalysisObjectCharge>? _chargePage;
        private ulong? _chargeOwner;
        private readonly List<(string? Group, ulong Offset, int Skipped)> _groupPast = [], _groupFuture = [];

        // Both table and geometry are bounded. The chart always uses the largest first page,
        // independently of table order, with the undisplayed amount represented exactly once.
        internal sealed record GroupPage(AnalysisDatasetGroup? Scope, ulong Offset, ulong Total,
            ImmutableArray<object> Rows, AnalysisGroupedChart Chart, AnalysisTableSort Sort, bool Descending)
        {
            internal ulong NextOffset => checked(Offset + (ulong)Rows.Length);
            internal bool HasMore => NextOffset < Total;
        }
        internal static async Task<IndexedSessionView> CreateAsync(DiskSpaceWindow window, AnalysisDatasetLease source,
            AnalysisDatasetExplorer explorer, AnalysisFilterRequest filter, AnalysisSessionAdmission.Slot admission,
            AnalysisSavedView? saved, LocalizedText? notice, CancellationToken cancellation, AppServices? services = null)
        {
            AnalysisDatasetGroupExplorer? groups = null;
            try
            {
                GroupPage? page = null;
                if (saved is not null && saved.Grouping != AnalysisGroupingDimension.FolderHierarchy)
                {
                    groups = await AnalysisDatasetGroupExplorer.CreateAsync(source, saved.Metric, saved.Grouping, filter, cancellation);
                    var aggregate = AnalysisSavedCatalog.SplitAggregationScope(saved.Scope);
                    string? key = aggregate.Scope == AnalysisTree.RootKey ? null : aggregate.Scope;
                    try
                    {
                        if (key is not null) _ = await groups.ReadGroupAsync(key, cancellation);
                        if (aggregate.Skipped != 0)
                        {
                            var other = await groups.CreateScopeAsync(key, aggregate.Skipped, cancellation); var previous = groups; groups = other; await previous.DisposeAsync();
                        }
                    }
                    catch (KeyNotFoundException)
                    { key = null; AddNotice(DiskUsageMsg.SavedGroupAbsentFromTheseMatchingText); }
                    catch (ArgumentOutOfRangeException) when (aggregate.Skipped != 0)
                    { AddNotice(DiskUsageWindowMsg.SavedOtherSubsetAbsentShowingItsText); }
                    page = await LoadGroupedPageAsync(groups, key, 0, saved.Sort, saved.SortDescending, cancellation);
                }
                cancellation.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(window._closed, window);
                var result = new IndexedSessionView(window, source, explorer, filter, admission, saved, notice, groups, page, services); groups = null; return result;
                void AddNotice(LocalizedText text) => notice = Fmt.Sentences(notice, text);
            }
            finally { if (groups is not null) await groups.DisposeAsync(); }
        }
        private static async Task<GroupPage> LoadGroupedPageAsync(AnalysisDatasetGroupExplorer groups, string? key, ulong offset,
            AnalysisTableSort sort, bool descending, CancellationToken cancellation)
        {
            if (key is null)
            {
                var rows = await groups.ReadGroupsAsync(offset, cancellation: cancellation, sort: sort, descending: descending);
                var chart = await AnalysisGroupedChart.BuildAsync(groups, cancellation: cancellation);
                return new(null, rows.Offset, rows.Total, rows.Rows.Cast<object>().ToImmutableArray(), chart, sort, descending);
            }
            var scope = await groups.ReadGroupAsync(key, cancellation);
            var members = await groups.ReadMemberRowsAsync(key, offset, sort: sort, descending: descending, cancellation: cancellation);
            var detail = await AnalysisGroupedChart.BuildAsync(groups, key, cancellation);
            return new(scope, members.Offset, members.Total, members.Rows.Cast<object>().ToImmutableArray(), detail, sort, descending);
        }
        private AnalysisTableSort GroupSort() => _sort.SelectedIndex switch
        {
            1 => AnalysisTableSort.FilePaths, 2 => AnalysisTableSort.FileSize, 3 => AnalysisTableSort.Name,
            4 => AnalysisTableSort.MeasurementState, _ => AnalysisTableSort.ActiveMetric
        };
        private AnalysisTreeItem? DisplayItem(object? row) => row switch
        {
            AnalysisHierarchyRow folder => AnalysisIndexedChart.Row(folder, _explorer.Metric),
            AnalysisDatasetGroup group when _grouping is { } groups => AnalysisGroupedChart.GroupItem(group, groups.Dimension, groups.Metric, AnalysisTree.RootKey),
            AnalysisDatasetGroupRow member when _grouping is { } groups => GroupMemberItem(member, groups.Metric),
            _ => null
        };
        private AnalysisTreeItem GroupMemberItem(AnalysisDatasetGroupRow member, AnalysisMetric metric)
        {
            var item = AnalysisGroupedChart.MemberItem(member, _groupKey ?? AnalysisTree.RootKey, metric);
            return _groupPage?.Scope?.Kind == AnalysisGroupKind.SharedAcrossGroups ? item with { Key = "group-reference:" + _groupKey + ":" + item.Key } : item;
        }
        private void SelectEntry()
        {
            if (_publishing || _disposed) return;
            _chartFocusKey = null;
            _basketInspection = null;
            if (!_rangeSelectionChanging && _list.SelectedItem is { } selected) { CancelTableRange(); SetRangeAnchor(selected); }
            switch (_list.SelectedItem)
            {
                case AnalysisDatasetGroup group: InspectGroup(group); _inspecting = Task.CompletedTask; break;
                case AnalysisDatasetGroupRow row:
                    _groupFocus = null; _selectedGroupedItem = DisplayItem(row); ResetCharges(_groupKey, row.Member.Path.Id);
                    _ = InspectAsync(row.Member.Path.Id); break;
                case AnalysisHierarchyRow row:
                    _selectedGroupedItem = null; _ = InspectAsync(row.Path.Id); break;
            }
        }
        private void OpenEntry()
        {
            if (_list.SelectedItem is AnalysisDatasetGroup group) _ = NavigateGroupAsync(group.Definition.Key);
            else if (_list.SelectedItem is AnalysisDatasetGroupRow { Member.Path.Kind: AnalysisKind.Directory } member) _ = ShowCapturedFolderAsync(member.Member.Path.Id);
            else if (_list.SelectedItem is AnalysisHierarchyRow { Path.Kind: AnalysisKind.Directory } row) _ = NavigateAsync(row.Path.Id);
            else SelectEntry();
        }
        private void ExploreGroup()
        { if (_list.SelectedItem is AnalysisDatasetGroup group) _ = NavigateGroupAsync(group.Definition.Key); }
        private Task<bool> ParentAsync() => _grouping is not null ? NavigateGroupAsync(_grouping.GeometrySkipped != 0 ? _groupKey : null, geometrySkipped: 0) :
            NavigateAsync(_explorer.GeometrySkipped != 0 ? _scope : _shownPage?.Scope?.Path.ParentId ?? 0, geometrySkipped: 0);

        private async Task<bool> NavigateGroupAsync(string? key, ulong offset = 0, bool record = true, AnalysisTableSort? sort = null, bool? descending = null,
            CancellationToken cancellation = default, int? geometrySkipped = null, Action? onPublished = null)
        {
            if (_disposed || _actualWork.HasUnconfirmedClose || _grouping is not { } groups) return false;
            CancelRequestedFolder();
            using var actualWork = _actualWork.Enter();
            int version = ++_navigation; ++_inspection; _navigationCancel?.Cancel();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _selectionLifetime.Token); _navigationCancel = cancel;
            int skipped = geometrySkipped ?? (key == _groupKey ? groups.GeometrySkipped : 0);
            var old = (_groupKey, _offset, groups.GeometrySkipped); AnalysisDatasetGroupExplorer? candidate = null; bool published = false;
            _status.Text = DiskUsageWindowMsg.LoadingCapturedGroupsMembers;
            try
            {
                if (skipped != groups.GeometrySkipped || groups.GeometrySkipped != 0 && key != groups.GeometryParent)
                    candidate = await groups.CreateScopeAsync(key, skipped, cancel.Token);
                var owner = candidate ?? groups;
                var page = await LoadGroupedPageAsync(owner, key, offset, sort ?? GroupSort(), descending ?? _descending.IsChecked == true, cancel.Token);
                await WaitForInteractionAsync(cancel.Token);
                if (_disposed || cancel.IsCancellationRequested || version != _navigation || !ReferenceEquals(groups, _grouping)) return false;
                if (record && old != (key, offset, skipped)) { PushGroup(_groupPast, old); _groupFuture.Clear(); }
                ++_inspection; // A late response from the old displayed page cannot replace the new inspector.
                if (key != _groupKey || skipped != groups.GeometrySkipped) { _pageOffsets.Clear(); _focus = 0; _chartFocusKey = null; _groupFocus = null; _selectedGroupedItem = null; }
                _groupKey = key; _offset = offset; _groupPage = page; bool replaced = candidate is not null;
                if (replaced) { _grouping = owner; candidate = null; }
                published = true;
                try { onPublished?.Invoke(); Publish(_explorer); }
                finally { if (replaced) await groups.DisposeAsync(); }
                return !_disposed && version == _navigation && ReferenceEquals(owner, _grouping);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
            catch (Exception error) when (Expected(error))
            { RememberViewCloseFailure(error); if (!_disposed && version == _navigation) _status.Text = published
                ? DiskUsageWindowMsg.PreviousOwnerNotClosedText(ErrorText.ForPeople(error)) : DiskUsageWindowMsg.PreviousViewRemainsText(ErrorText.ForPeople(error)); return false; }
            finally
            {
                try { if (candidate is not null) await candidate.DisposeAsync(); }
                catch (Exception error) { RememberViewCloseFailure(error); throw; }
                finally { if (ReferenceEquals(_navigationCancel, cancel)) _navigationCancel = null; }
            }
        }
        private async Task GroupHistoryAsync(bool forward)
        {
            var source = forward ? _groupFuture : _groupPast; if (source.Count == 0) return;
            var target = source[^1]; int count = source.Count; var old = (_groupKey, _offset, _grouping!.GeometrySkipped);
            await NavigateGroupAsync(target.Group, target.Offset, false, geometrySkipped: target.Skipped, onPublished: () =>
            { if (source.Count == count && source[^1] == target) { source.RemoveAt(source.Count - 1); PushGroup(forward ? _groupPast : _groupFuture, old); } });
        }
        private static void PushGroup(List<(string? Group, ulong Offset, int Skipped)> history, (string? Group, ulong Offset, int Skipped) value)
        { if (history.Count == AnalysisLimits.NavigationHistory) history.RemoveAt(0); history.Add(value); }
        private void GroupButtons()
        {
            _previous.IsEnabled = _offset > 0; _next.IsEnabled = _groupPage?.HasMore == true;
            _parent.IsEnabled = _parent.IsVisible = _groupKey is not null || _grouping?.GeometrySkipped > 0;
            _back.IsEnabled = _groupPast.Count != 0; _forward.IsEnabled = _groupFuture.Count != 0;
            _back.IsVisible = _forward.IsVisible = _groupPast.Count != 0 || _groupFuture.Count != 0;
            _exploreGroup.IsEnabled = _groupKey is null;
        }
        private void PublishGroup(AnalysisDatasetGroupExplorer groups, GroupPage page)
        {
            _shownPage = null; _shownChart = null; _shownInspection = null;
            bool focusTable = _list.IsKeyboardFocusWithin; _publishing = true;
            try
            {
                // Review round 1, #6: a page of a longer level shows each row against the level's total, as folders do.
                RefreshListShares(page.Rows.Select(DisplayItem).OfType<AnalysisTreeItem>(), page.Offset == 0 && !page.HasMore, [],
                    AnalysisGroupedChart.Area(page.Scope?.Totals ?? groups.Totals, groups.Metric));
                _list.ItemsSource = page.Rows;
                _list.SelectedItem = page.Rows.FirstOrDefault(row => row is AnalysisDatasetGroup group ? group.Definition.Key == _groupFocus :
                    row is AnalysisDatasetGroupRow member && member.Member.Path.Id == _focus);
            }
            finally { _publishing = false; }
            if (focusTable) _list.Focus();
            var totals = page.Scope?.Totals ?? groups.Totals; var logical = page.Scope?.MemberLogical ?? groups.LogicalTotals;
            var grouping = AnalysisGroupingRules.Title(groups.Dimension);
            var (amount, facts) = PlainReading(totals, logical, groups.Metric, page.Scope?.Kind == AnalysisGroupKind.SharedAcrossGroups,
                MeasureUnknown(totals, groups.Metric));
            if (totals.IdentityUnverified != 0) facts = Fmt.Parts(facts, DiskSpaceViewModel.IdentityNote(totals.IdentityUnverified, groups.Metric));
            UpdateIndexedReading(page.Scope is { } shownGroup ? AnalysisNames.Shown(shownGroup.Definition.Label) : null, grouping, groups.GeometrySkipped != 0, amount, facts, groups.Descriptor.Coverage, groups.Descriptor.Freshness,
                groups.Filter?.Request.UnknownOnly == true);
            _status.Text = DiskUsageWindowMsg.GroupedViewReady;
            _coverageLine.Text = Fmt.Sentences(CoverageSentences(groups.Descriptor.Coverage, groups.Descriptor.Freshness, groups.Filter),
                groups.GeometrySkipped != 0 ? DiskUsageWindowMsg.ExactOtherSubsetText : null);
            _coverageDetail = Fmt.Sentences(totals.Missing.Count == 0 ? DiskUsageWindowMsg.MissingMeasurementsText(0) : DiskUsageWindowMsg.MissingMeasurementsByStateText(Missing(totals)),
                page.Chart.DetailLimited ? DiskUsageWindowMsg.ChartDetailSummarizedText : null);
            _range.Text = Fmt.Parts(page.Total == 0 ? DiskUsageWindowMsg.NoEntriesText
                    : DiskUsageWindowMsg.EntriesRangeText((long)(page.Offset + 1), (long)page.NextOffset, (long)page.Total),
                ColumnTitle(OrderColumn(page.Sort), groups.Metric), page.Descending ? DiskUsageWindowMsg.DescendingText : DiskUsageWindowMsg.AscendingText,
                groups.GeometrySkipped != 0 ? DiskUsageWindowMsg.ExactGeometrySubsetText : null);
            _breadcrumbs.Children.Clear(); _breadcrumbs.Children.Add(ActionButton(DiskUsageWindowMsg.AllGroups, () => _ = NavigateGroupAsync(null, geometrySkipped: 0), DiskUsageWindowMsg.ExploreEveryAccountingGroupThisCaptured));
            if (page.Scope is { } scope) _breadcrumbs.Children.Add(ActionButton(AnalysisNames.Display(AnalysisNames.Shown(scope.Definition.Label), 128), () => _ = NavigateGroupAsync(scope.Definition.Key, geometrySkipped: 0), DiskUsageWindowMsg.ExploreThisCapturedAccountingGroup));
            if (groups.GeometrySkipped != 0)
                _breadcrumbs.Children.Add(new TextBlock { Text = DiskUsageMsg.OtherSmallItems, TextWrapping = TextWrapping.Wrap });
            _buckets.Children.Clear();
            if (page.Scope is { HasSharedAccounting: true } shared)
                _buckets.Children.Add(ActionButton(DiskUsageWindowMsg.SharedChargedOnce(Amount(shared.Shared, groups.Metric)), () =>
                { InspectGroup(shared); ResetCharges(shared.Definition.Key, 0); _ = ChargesAsync(0); }, DiskUsageWindowMsg.SharedChargedOnceHelp));
            ResetCharges(page.Scope?.Definition.Key, _focus == 0 ? null : _focus);
            foreach (var button in _evidence) button.IsEnabled = false;
            _inspectionReading.IsVisible = false;
            _details.Text = DiskUsageWindowMsg.ChooseGroupCapturedMemberGroupRows;
            _inspectorStatus.Text = DiskUsageWindowMsg.NoEntrySelected;
            AppendPersistenceNotice();
            UpdateCharts(); Buttons();
            if (_focus != 0) _ = InspectAsync(_focus);
            else if (_list.SelectedItem is AnalysisDatasetGroup selected) InspectGroup(selected);
        }
        private void ActivateGroupChart(string key, bool enter, bool mark = false)
        {
            if (_disposed || _groupPage is not { } page) return;
            if (page.Chart.Remainders.TryGetValue(key, out var remainder))
            {
                if (!enter) { FocusOtherChartItem(); return; }
                _ = NavigateGroupAsync(remainder.Parent, geometrySkipped: remainder.Skipped); return;
            }
            var aggregate = AnalysisSavedCatalog.SplitAggregationScope(key);
            if (aggregate.Skipped != 0 && (aggregate.Scope == (_groupKey ?? AnalysisTree.RootKey) || page.Chart.Items.TryGetValue(aggregate.Scope, out var parent) && parent.GroupDefinition is not null))
            {
                if (enter) _ = NavigateGroupAsync(aggregate.Scope == AnalysisTree.RootKey ? null : aggregate.Scope, geometrySkipped: aggregate.Skipped);
                else FocusOtherChartItem(); return;
            }
            if (!page.Chart.Items.TryGetValue(key, out var item)) return;
            if (item.GroupDefinition is not null)
            {
                var group = page.Rows.OfType<AnalysisDatasetGroup>().FirstOrDefault(group => group.Definition.Key == key);
                if (enter) _ = NavigateGroupAsync(key, geometrySkipped: 0);
                else if (group is not null) { _list.SelectedItem = group; InspectGroup(group); _inspecting = Task.CompletedTask; }
                // Review round 3, M2: a group the table's page does not list is read first; the entry menu waits for it.
                else _inspecting = InspectChartGroupAsync(key);
            }
            else if (item.NodeId is { } path)
            {
                if (mark) ToggleMark(path);
                _selectedGroupedItem = item; _groupFocus = null; ResetCharges(_groupKey, path);
                _publishing = true;
                try { _list.SelectedItem = page.Rows.OfType<AnalysisDatasetGroupRow>().FirstOrDefault(row => row.Member.Path.Id == path); } finally { _publishing = false; }
                _ = InspectAsync(path);
                if (enter && item.Kind == AnalysisKind.Directory) _ = ShowCapturedFolderAsync(path);
            }
            else if (page.Scope is { } scope) { InspectGroup(scope); ResetCharges(scope.Definition.Key, 0); _ = ChargesAsync(0); }
        }
        /// <summary>
        /// Reads a group that the table's page does not list, then inspects it. Review round 4, L-D: null when the group is
        /// inspected (or another inspection took its place); the error when the read failed, so the entry selected before
        /// is still the one inspected.
        /// </summary>
        private async Task<string?> InspectChartGroupAsync(string key)
        {
            if (_disposed || _actualWork.HasUnconfirmedClose || _grouping is not { } groups) return DiskUsageWindowMsg.AnalysisViewCannotReadGroupsNow;
            using var work = _actualWork.Enter(); int version = ++_inspection;
            try
            {
                var group = await groups.ReadGroupAsync(key);
                if (!_disposed && version == _inspection && ReferenceEquals(groups, _grouping)) InspectGroup(group);
                return null;
            }
            catch (Exception error) when (Expected(error))
            {
                RememberViewCloseFailure(error);
                string reason = ErrorText.ForPeople(error);
                // As a path's read that fails: its end replaces what the inspector's status said while it ran (review round 4, nit 3).
                if (!_disposed && version == _inspection) { _inspectorStatus.Text = DiskUsageWindowMsg.InspectorUnavailable; _details.Text = reason; }
                return reason;
            }
        }
        private void InspectGroup(AnalysisDatasetGroup group)
        {
            if (_disposed || _grouping is not { } groups) return;
            _basketInspection = null;
            _inspectionReading.IsVisible = false;
            ++_inspection; _focus = 0; _groupFocus = group.Definition.Key; _selectedGroupedItem = null; _shownInspection = null;
            RefreshSelection();
            foreach (var button in _evidence) button.IsEnabled = false;
            _details.Text = Fmt.Lines(group.Definition.Label,
                DiskUsageWindowMsg.AccountingGroupKindText(AnalysisGroupingRules.Title(groups.Dimension)),
                Fmt.LabelValue(DiskSpaceViewModel.MeasureHeading(groups.Metric), Amount(group.Totals, groups.Metric)),
                DiskUsageWindowMsg.AsSentenceText(Fmt.Clauses(DiskUsageWindowMsg.CapturedMembersText((long)group.Members), DiskUsageWindowMsg.AccountingChargesCountText((long)group.Charges))),
                DiskUsageWindowMsg.GroupFileSizeText(DiskSpaceViewModel.Counted(group.MemberLogical.KnownBytes), (long)group.MemberLogical.UnknownFiles),
                DiskUsageWindowMsg.GroupChargesExplanationText(group.Kind),
                DiskUsageWindowMsg.SharedSubtotalText(Amount(group.Shared, groups.Metric)),
                DiskUsageWindowMsg.MissingAmountsText(Missing(group.Totals)),
                DiskUsageWindowMsg.GroupHasNoAuthorityText);
            _inspectorStatus.Text = DiskUsageWindowMsg.CapturedAccountingGroupReady; ResetCharges(group.Definition.Key, null); UpdateCharts();
        }
        private static LocalizedText Amount(AnalysisTotals totals, AnalysisMetric metric) => !totals.CompatibleBasis ? DiskUsageWindowMsg.IncompatibleBasesText :
            AnalysisGroupedChart.Area(totals, metric) == 0 && (totals.Missing.Count != 0 || metric == AnalysisMetric.UniqueFileSize && totals.IdentityUnverified != 0) ? DiskUsageMsg.UnknownText :
            DiskUsageMsg.KnownAmountText(metric == AnalysisMetric.Files ? DiskSpaceViewModel.NumberText(totals.Known) : DiskSpaceViewModel.Bytes(AnalysisGroupedChart.Area(totals, metric)));
        private static LocalizedText Missing(AnalysisTotals totals) => DiskSpaceViewModel.MissingLabel(totals.Missing);
        /// <summary>One line of the captured accounting charges: what was measured, how, and for how many paths.</summary>
        private static LocalizedText ChargeRow(AnalysisObjectCharge charge, AnalysisMetric metric) => Fmt.Parts(
            Fmt.LabelValue(charge.ComponentId is { } component ? LocalizedText.Of(MessageArg.Text(component, 128)) : DiskUsageWindowMsg.PrimaryContentText,
                !charge.Measurement.IsKnown ? DiskSpaceViewModel.MeasurementLabel(charge.Measurement.State)
                : metric == AnalysisMetric.Files ? DiskUsageMsg.PathsCountText(DiskSpaceViewModel.Counted(charge.Measurement.Value!.Value))
                : DiskSpaceViewModel.ExactBytes(charge.Measurement.Value!.Value)),
            DiskUsageWindowMsg.ChargeBasisText(charge.BasisId is { } basis ? LocalizedText.Of(MessageArg.Text(basis, 128)) : DiskUsageWindowMsg.NotReportedText),
            DiskUsageWindowMsg.ObservedAliasesText((long)charge.ObservedAliases),
            charge.IdentityUnverified ? DiskUsageMsg.IdentityUnverifiedText : DiskUsageWindowMsg.CapturedIdentityText,
            charge.DirectorySelf ? DiskUsageWindowMsg.DirectoryMetadataText : null);
        private void AddGroupEvidence()
        {
            _groupCharges.Click += (_, _) => _ = ChargesAsync(0); _firstCharges.Click += (_, _) => _ = ChargesAsync(0);
            _moreCharges.Click += (_, _) => { if (_chargePage is { HasMore: true } page) _ = ChargesAsync(page.NextOffset); };
            _groupEvidence.Children.Add(_groupCharges); _groupEvidence.Children.Add(_firstCharges); _groupEvidence.Children.Add(_moreCharges);
            _inspector.Children.Add(_groupEvidence);
            AutomationProperties.SetName(_groupEvidence, DiskUsageWindowMsg.CapturedGroupedAccountingEvidence);
        }
        private void ResetCharges(string? key, ulong? owner)
        {
            _chargeScope = key; _chargeOwner = owner; _chargePage = null;
            _groupCharges.IsEnabled = _grouping is not null && key is not null;
            _firstCharges.IsEnabled = _moreCharges.IsEnabled = false;
        }
        private async Task ChargesAsync(ulong offset)
        {
            if (_disposed || _actualWork.HasUnconfirmedClose || _grouping is not { } groups || _chargeScope is not { } key) return;
            using var work = _actualWork.Enter(); int version = ++_inspection; ulong? owner = _chargeOwner;
            _inspectorStatus.Text = DiskUsageWindowMsg.LoadingCapturedAccountingCharges;
            try
            {
                var page = await groups.ReadChargesAsync(key, owner, offset, maximum: 32);
                if (_disposed || version != _inspection || !ReferenceEquals(groups, _grouping)) return;
                _chargePage = page; _shownInspection = null;
                foreach (var button in _evidence) button.IsEnabled = false;
                _details.Text = Fmt.Lines([
                    owner == 0 ? DiskUsageWindowMsg.ChargesOfSharedSubtotalText : owner is null ? DiskUsageWindowMsg.ChargesOfWholeGroupText : DiskUsageWindowMsg.ChargesOfMemberText,
                    DiskUsageWindowMsg.ChargesRangeText((long)page.Offset, (long)page.NextOffset, (long)page.Total),
                    .. page.Rows.Select(charge => ChargeRow(charge, groups.Metric)),
                    DiskUsageWindowMsg.TheseAccountingRecordsDoNotAuthorizeText]);
                _inspectorStatus.Text = DiskUsageWindowMsg.CapturedAccountingChargesReady;
                _firstCharges.IsEnabled = offset != 0; _moreCharges.IsEnabled = page.HasMore;
            }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed && version == _inspection) _inspectorStatus.Text = DiskUsageWindowMsg.ChargesUnavailable(ErrorText.ForPeople(error)); }
        }
    }
}
