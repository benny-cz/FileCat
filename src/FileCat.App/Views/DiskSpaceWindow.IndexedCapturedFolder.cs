using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class IndexedSessionView
    {
        /// <param name="InParent">M-05: show a folder in the folder that holds it, selected there, rather than its contents.</param>
        private sealed record CapturedFolderRequest(SessionIdentity Identity, ulong Path, AnalysisMetric Metric,
            AnalysisFilterRequest Filter, AnalysisFilterRequest Draft, AnalysisHierarchySort Sort, bool Descending, bool InParent = false);
        private CapturedFolderRequest? _requestedFolder;
        private void CancelRequestedFolder()
        { if (_requestedFolder is not null) { _requestedFolder = null; _again = false; _buildCancel?.Cancel(); } }
        private readonly Button _showCapturedFolder = new() { Content = DiskUsageWindow2Msg.ShowCapturedFolder };
        private string? _panelFilter;
        /// <summary>The query last applied (by Apply, Enter or a query option), shown or still being prepared.</summary>
        private AnalysisFilterRequest? _requestedFilter;
        private readonly TextBlock _draftMarker = new() { Text = DiskUsageWindowMsg.NotApplied, IsVisible = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        /// <summary>
        /// Review round 1, #5: why the typed query could not be applied, shown beside it while it is the query typed (as
        /// M-20). Review round 2, nit b: a rebuild of something else (a metric, a grouping) leaves it there.
        /// </summary>
        private readonly TextBlock _draftError = new() { IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 420,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        private (AnalysisFilterRequest Draft, LocalizedText Error)? _failedQuery;
        /// <summary>M-24: applies the typed query and its options.</summary>
        private void ApplyDraft() { _requestedFilter = DraftFilter(); RefreshDraftMarker(); _ = RebuildAsync(); }
        /// <summary>The query the view shows now, with the location chosen now.</summary>
        private AnalysisFilterRequest AppliedFilter() => (_grouping?.Filter?.Request ?? _explorer.Filter?.Request) is { } applied
            ? applied with { RootId = _rootId } : DraftFilter() with { Text = "", CaseSensitive = false, UnknownOnly = false };
        /// <summary>Marks a typed query that is not the one shown.</summary>
        private void RefreshDraftMarker()
        {
            var applied = _requestedFilter ?? _grouping?.Filter?.Request ?? _explorer.Filter?.Request;
            bool unapplied = (_query.Text ?? "") != (applied?.Text ?? "") || (_case.IsChecked == true) != (applied?.CaseSensitive ?? false) ||
                (_unknown.IsChecked == true) != (applied?.UnknownOnly ?? false);
            _draftMarker.IsVisible = unapplied;
            var draft = DraftFilter();
            bool failed = unapplied && _failedQuery is { } failure && failure.Draft.Text == draft.Text &&
                failure.Draft.CaseSensitive == draft.CaseSensitive && failure.Draft.UnknownOnly == draft.UnknownOnly;
            _draftError.IsVisible = failed; _draftError.Text = failed ? _failedQuery!.Value.Error : "";
            Avalonia.Automation.AutomationProperties.SetHelpText(_query, failed ? DiskUsageWindowMsg.QueryNotApplied(_failedQuery!.Value.Error)
                : unapplied ? DiskUsageWindowMsg.QueryNotAppliedYet() : null);
        }
        private AnalysisFilterRequest DraftFilter() => new(_query.Text ?? "", _case.IsChecked == true, _unknown.IsChecked == true, _rootId)
        { RootDisplayIds = (_grouping?.Filter?.Request ?? _explorer.Filter?.Request)?.RootDisplayIds, PanelFilter = _panelFilter };
        private Task ShowCapturedFolderAsync(ulong? selected = null, bool inParent = false)
        {
            ulong path = selected ?? _focus;
            if (_disposed || path == 0 || _actualWork.HasUnconfirmedClose) return Task.CompletedTask;
            CancelTableRange();
            var request = new CapturedFolderRequest(_source.Descriptor.Identity, path, _grouping?.Metric ?? _explorer.Metric,
                _grouping?.Filter?.Request ?? _explorer.Filter?.Request ?? new(""), DraftFilter(),
                _groupPage is { } group ? SavedIndexedSort(group.Sort) : _shownPage?.Sort ?? AnalysisHierarchySort.Metric,
                _groupPage?.Descending ?? _shownPage?.Descending ?? true) { InParent = inParent };
            return RebuildAsync(request);
        }
        private bool ApplyCapturedFolderControls(CapturedFolderRequest captured, AnalysisFilterRequest effective)
        {
            bool keepDraft = DraftFilter() != captured.Draft;
            _requestedFilter = effective;
            _publishing = true;
            try
            {
                _metric.SelectedIndex = (int)captured.Metric; _group.SelectedIndex = 0; _sort.SelectedIndex = (int)captured.Sort; _descending.IsChecked = captured.Descending;
                _rootId = effective.RootId;
                _roots.SelectedIndex = effective.RootId is null ? 0 : 1 + Array.FindIndex(_source.Descriptor.Roots.ToArray(), root => root.Id == effective.RootId);
                if (!keepDraft)
                {
                    _query.Text = effective.Text; _case.IsChecked = effective.CaseSensitive; _unknown.IsChecked = effective.UnknownOnly;
                    _panelFilter = effective.PanelFilter;
                }
            }
            finally { _publishing = false; }
            return keepDraft;
        }
    }
}
