using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Button _deferSelection = new() { Content = DiskUsageWindowMsg.SelectAllAfterScanCompletes },
            _cancelDeferredSelection = new() { Content = DiskUsageWindowMsg.CancelDeferredSelection },
            _reviewDeferredSelection = new() { Content = DiskUsageWindowMsg.ReviewDeferredMatches };
        private readonly TextBlock _deferredSelectionSummary = new() { TextWrapping = TextWrapping.Wrap };
        private readonly StackPanel _deferredSelectionHost = new() { Spacing = 4 };
        private DialogCloser? _deferredReviewCloser;
        private bool _reviewingDeferredSelection;
        private void AddDeferredSelectionControls()
        {
            // M-13: requesting the selection is a marking command in the Mark… menu, offered while the scan runs, so the
            // footer below the chart changes only once something was requested.
            _markMenu.Commands.Children.Add(_deferSelection);
            var bar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8,
                Children = { _cancelDeferredSelection, _reviewDeferredSelection } };
            _deferredSelectionHost.Children.Add(bar); _deferredSelectionHost.Children.Add(_deferredSelectionSummary);
            _basketHost.Children.Add(_deferredSelectionHost);
            AutomationProperties.SetAutomationId(_deferredSelectionSummary, "Deferred selection summary");
            AutomationProperties.SetLiveSetting(_deferredSelectionSummary, AutomationLiveSetting.Polite);
            _deferSelection.Click += (_, _) => Model.RequestSelectionAfterScan();
            _cancelDeferredSelection.Click += (_, _) => Model.CancelDeferredSelection();
            _reviewDeferredSelection.Click += async (_, _) => await ReviewDeferredSelectionAsync();
        }
        private void RefreshDeferredSelection()
        {
            _deferredSelectionHost.MaxWidth = Math.Max(120, Bounds.Width - 48);
            _deferredSelectionHost.IsVisible = Model.HasDeferredSelection || Model.CanReviewDeferredSelection || Model.DeferredSelectionText is not null;
            // M-13: offered in the Mark… menu while the scan runs. M-16: when it cannot be used, it says why.
            _deferSelection.IsVisible = Model.Running && !Model.IsRescanning;
            Offer(_deferSelection, Model.CanRequestDeferredSelection ? null : Model.DeferredSelectionUnavailableReason ?? DiskUsageWindowMsg.SelectionAlreadyRequestedEndThisScanText,
                DiskUsageWindowMsg.RequestMatchingRegularFilePathsFrom(100_000));
            _cancelDeferredSelection.IsVisible = Model.HasDeferredSelection;
            _reviewDeferredSelection.IsVisible = Model.CanReviewDeferredSelection;
            bool recorded = Model.HasIndexedDeferredReview || Model.IsIndexedRuntimePreview;
            Offer(_reviewDeferredSelection, !Model.CanReviewDeferredSelection ? DiskUsageWindowMsg.RequestedMatchesNotReadyReviewYetText :
                _reviewingDeferredSelection ? DiskUsageWindowMsg.ReviewRequestedMatchesOpenText : null, recorded
                    ? DiskUsageWindowMsg.InspectExactCapturedMatchesThenExplicitly
                    : DiskUsageWindowMsg.InspectExactBoundedSetCapturedAfter);
            _deferredSelectionSummary.Text = Model.DeferredSelectionText ?? Model.DeferredSelectionUnavailableReason ?? DiskUsageWindowMsg.CaptureThisDisplayedQueryScopeThenText;
        }
        private async Task ReviewDeferredSelectionAsync()
        {
            if (_disposed || _reviewingDeferredSelection || !Model.CanReviewDeferredSelection) return;
            if (Model.HasIndexedDeferredReview) { await ReviewIndexedDeferredSelectionAsync(); return; }
            using var actual = _actualWork.Enter(); using var review = Model.CaptureDeferredSelectionReview();
            _reviewingDeferredSelection = true; var closer = new DialogCloser(); _deferredReviewCloser = closer; Model.Interaction(true);
            try
            {
                RefreshDeferredSelection();
                var snapshot = review.Snapshot; var ids = review.Selection.NodeIds;
                if (_disposed || _window._dialogs.IsOpen) return;
                int offset = 0;
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var list = new ListBox { MinHeight = 100, MaxHeight = 300, ItemTemplate = DialogLayout.WrappingListText };
                ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
                AutomationProperties.SetName(list, DiskUsageWindowMsg.DeferredCapturedMatches);
                var previous = new Button { Content = DiskUsageWindowMsg.PreviousDeferredMatches }; var next = new Button { Content = DiskUsageWindowMsg.NextDeferredMatches };
                var apply = new Button { Content = DiskUsageWindowMsg.AddReviewedMatchesToMarks };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Fmt.Lines(
                        Fmt.Parts(DiskUsageWindowMsg.MatchingFilePathsCountText(ids.Length), DiskUsageWindowMsg.FinalCapturedRevisionText((long)review.Selection.Revision)),
                        DiskUsageWindowMsg.ReviewScopeText(review.ScopeLabel),
                        DiskUsageWindowMsg.ReviewQueryText(review.Selection.FilterSummary is { IsEmpty: false } query ? query : DiskUsageWindowMsg.AllCapturedMatchesText),
                        snapshot.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.CompleteUnderRecordedPolicyText : DiskUsageWindowMsg.PartialReviewResultsText,
                        DiskUsageWindowMsg.AddingMarksChangesNoFilesText) },
                    label, list, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { previous, next } }, error, apply
                } };
                previous.Click += (_, _) => { if (offset > 0) Load(Math.Max(0, offset - 128)); };
                next.Click += (_, _) => { if (offset + 128 < ids.Length) Load(offset + 128); };
                apply.Click += (_, _) =>
                {
                    try { Model.ApplyReviewedDeferredSelection(review); closer.Close(true); }
                    catch (InvalidOperationException exception) { error.Text = ErrorText.ForPeople(exception); apply.IsEnabled = false; }
                };
                void UpdateEligibility() => apply.IsEnabled = ids.Length != 0 && Model.CanApplyDeferredSelection(review);
                Load(0); Model.Changed += UpdateEligibility;
                try
                {
                    await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewSelectionAfterScan, body,
                        [new DialogButton(DiskUsageWindowMsg.KeepMarksUnchangedCloseReview, false, IsDefault: true, IsCancel: true)], closer: closer);
                }
                finally { Model.Changed -= UpdateEligibility; }
                void Load(int start)
                {
                    offset = start;
                    list.ItemsSource = ids.Skip(offset).Take(128).Select(id =>
                    {
                        var node = review.Node(id); var parts = new Stack<string>(); var current = node; int depth = 0, characters = 0;
                        while (current.ParentId != 0)
                        {
                            if (++depth > AnalysisLimits.Depth) throw Fault.New<InvalidDataException>(DiskUsageWindowMsg.InvalidCapturedReviewAncestryText);
                            string name = AnalysisNames.DisplayName(current, 256);
                            if (characters + name.Length > 500) { parts.Push("…"); break; }
                            parts.Push(name); characters += name.Length + 1; current = review.Node(current.ParentId);
                        }
                        string path = AnalysisNames.Display(string.Join('/', parts), 512);
                        return Fmt.Parts(LocalizedText.Of(MessageArg.Name(AnalysisNames.DisplayName(node, 256))), LocalizedText.Of(MessageArg.Path(PathValue.Shown(path), 512)),
                            DiskUsageMsg.QueryLocationText(node.RootId), DiskUsageWindowMsg.EntryNumberText((long)id)).ToString();
                    }).ToArray();
                    label.Text = ids.Length == 0 ? DiskUsageWindowMsg.NoMatchingFilePathsThisCaptured : DiskUsageWindowMsg.CapturedMatchesRange(offset + 1, offset + list.ItemCount, ids.Length);
                    previous.IsEnabled = offset > 0; next.IsEnabled = offset + list.ItemCount < ids.Length; UpdateEligibility();
                }
            }
            finally
            {
                closer.Close(null); if (ReferenceEquals(_deferredReviewCloser, closer)) _deferredReviewCloser = null;
                _reviewingDeferredSelection = false; Model.Interaction(false); if (!_disposed) Refresh();
            }
        }
    }
}
