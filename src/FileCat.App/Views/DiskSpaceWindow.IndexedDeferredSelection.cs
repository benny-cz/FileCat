using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private async Task ReviewIndexedDeferredSelectionAsync()
        {
            if (_disposed || _reviewingDeferredSelection || !Model.HasIndexedDeferredReview || _window._dialogs.IsOpen) return;
            using var actual = _actualWork.Enter(); using var review = Model.CaptureIndexedDeferredSelectionReview();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Model.HistoryLifetime);
            _reviewingDeferredSelection = true; var closer = new DialogCloser(); _deferredReviewCloser = closer;
            bool approved = false, closed = false, loading = false, pageAvailable = false; int offset = 0;
            Task load = Task.CompletedTask;
            var label = new TextBlock { Text = DiskUsageWindowMsg.LoadingCapturedMatchesNoMarksHave, TextWrapping = TextWrapping.Wrap };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var list = new ListBox { MinHeight = 100, MaxHeight = 300, ItemTemplate = DialogLayout.WrappingListText };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            var previous = new Button { Content = DiskUsageWindowMsg.PreviousDeferredMatches }; var next = new Button { Content = DiskUsageWindowMsg.NextDeferredMatches };
            var apply = new Button { Content = DiskUsageWindowMsg.OpenReviewedMatchesNewTab };
            AutomationProperties.SetName(list, DiskUsageWindowMsg.DeferredCapturedMatches);
            AutomationProperties.SetAutomationId(label, "Deferred recorded page status"); AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(error, "Deferred recorded page error"); AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
            ToolTip.SetTip(apply, new RichTip(DiskUsageWindowMsg.OpenReviewedMatches, detail: DiskUsageWindowMsg.OpenFullRecordedResultWithExactly));
            ToolTip.SetTip(previous, new RichTip(DiskUsageWindowMsg.PreviousCapturedMatches, detail: DiskUsageWindowMsg.InspectPreviousPageThisFixedCompleted));
            ToolTip.SetTip(next, new RichTip(DiskUsageWindowMsg.NextCapturedMatches, detail: DiskUsageWindowMsg.InspectNextPageThisFixedCompleted));
            var body = new StackPanel { Spacing = 8, Children =
            {
                new TextBlock { Text = Fmt.Lines(
                    Fmt.Parts(DiskUsageWindowMsg.MatchingFilePathsCountText(review.Selection.NodeIds.Length), DiskUsageWindowMsg.FinalCapturedRevisionText((long)review.Selection.Revision)),
                    DiskUsageWindowMsg.ReviewScopeText(review.ScopeLabel),
                    DiskUsageWindowMsg.ReviewQueryText(review.Selection.FilterSummary is { IsEmpty: false } query ? query : DiskUsageWindowMsg.AllCapturedMatchesText),
                    review.Dataset.Descriptor.Coverage == NamespaceCoverage.CompleteUnderPolicy ? DiskUsageWindowMsg.CompleteUnderRecordedPolicyText : DiskUsageWindowMsg.SetCoversRecordedMatchesText,
                    DiskUsageWindowMsg.OpenMarksInNewTabText), TextWrapping = TextWrapping.Wrap },
                label, list, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { previous, next } }, error, apply
            } };
            void Eligibility()
            {
                if (closed || _disposed) return;
                previous.IsEnabled = !loading && offset > 0;
                next.IsEnabled = !loading && offset + list.ItemCount < review.Selection.NodeIds.Length;
                apply.IsEnabled = !loading && pageAvailable && review.Selection.NodeIds.Length != 0 && Model.CanApplyIndexedDeferredSelection(review) && _window.CanAddSession;
                AutomationProperties.SetHelpText(apply, !_window.CanAddSession ? _window._admissionPool.Refusal :
                    !Model.CanApplyIndexedDeferredSelection(review) ? DiskUsageWindowMsg.ThisReviewCanceledReplacedItsRuntime :
                    DiskUsageWindowMsg.OpenExactlyThisCapturedSetAs);
            }
            Action capacityChanged = () => Dispatcher.UIThread.Post(Eligibility);
            previous.Click += async (_, _) => { if (!loading && offset > 0) { load = LoadAsync(Math.Max(0, offset - 128)); await load; } };
            next.Click += async (_, _) => { if (!loading && offset + 128 < review.Selection.NodeIds.Length) { load = LoadAsync(offset + 128); await load; } };
            apply.Click += (_, _) =>
            {
                if (!loading && pageAvailable && review.Selection.NodeIds.Length != 0 && Model.CanApplyIndexedDeferredSelection(review) && _window.CanAddSession)
                { approved = true; closer.Close(true); }
                else Eligibility();
            };
            Model.Interaction(true);
            try
            {
                try
                {
                    RefreshDeferredSelection();
                    load = LoadAsync(0);
                    if (_disposed || cancel.IsCancellationRequested || _window._dialogs.IsOpen) return;
                    Model.Changed += Eligibility; _window._admissionPool.Changed += capacityChanged;
                    try
                    {
                        await _window._dialogs.ShowCustomAsync(DiskUsageWindowMsg.ReviewSelectionAfterScan, body,
                            [new DialogButton(DiskUsageWindowMsg.KeepPreviewUnchangedCloseReview, false, IsDefault: true, IsCancel: true)], closer: closer);
                    }
                    finally { Model.Changed -= Eligibility; _window._admissionPool.Changed -= capacityChanged; }
                }
                finally { closed = true; closer.Close(null); }
                if (approved && !_disposed && Model.CanApplyIndexedDeferredSelection(review))
                    await OpenIndexedDeferredResultAsync(review, cancel.Token);
            }
            finally
            {
                closed = true; cancel.Cancel(); closer.Close(null); Model.Interaction(false);
                await load; // The retained review owns metadata reads through their actual return.
                if (ReferenceEquals(_deferredReviewCloser, closer)) _deferredReviewCloser = null;
                _reviewingDeferredSelection = false; if (!_disposed) Refresh();
            }

            async Task LoadAsync(int start)
            {
                loading = true; pageAvailable = false; error.Text = ""; Eligibility();
                try
                {
                    var rows = new List<string>(); var ids = review.Selection.NodeIds;
                    for (int i = start; i < Math.Min(ids.Length, start + 128); i++) rows.Add(await CaptionAsync(ids[i]));
                    cancel.Token.ThrowIfCancellationRequested(); if (closed || _disposed) return;
                    offset = start; list.ItemsSource = rows; pageAvailable = true;
                    label.Text = ids.Length == 0 ? DiskUsageWindowMsg.NoMatchingFilePathsThisCaptured : DiskUsageWindowMsg.CapturedMatchesRange(offset + 1, offset + rows.Count, ids.Length);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (Exception failure) when (IndexedExpectedError(failure))
                {
                    if (AnalysisCloseUnconfirmedException.IsPresent(failure)) _window.RecordIndexedCloseFailure(failure);
                    if (!closed && !_disposed) error.Text = Fmt.Sentences(DiskUsageWindowMsg.CapturedPageUnavailableText(ErrorText.ForPeople(failure)), DiskUsageWindowMsg.NoMarksChangedText);
                }
                finally { loading = false; Eligibility(); }
            }
            async Task<string> CaptionAsync(ulong id)
            {
                var path = await review.Dataset.ReadPathAsync(id, cancel.Token); var current = path;
                var parts = new Stack<string>(); int depth = 0, characters = 0;
                while (current.ParentId != 0)
                {
                    if (++depth > AnalysisLimits.Depth) throw Fault.New<InvalidDataException>(DiskUsageWindowMsg.InvalidCapturedReviewAncestryText);
                    string name = AnalysisNames.DisplayName(current, 256);
                    if (characters + name.Length > 500) { parts.Push("…"); break; }
                    parts.Push(name); characters += name.Length + 1;
                    current = await review.Dataset.ReadPathAsync(current.ParentId, cancel.Token);
                }
                var root = review.Dataset.Descriptor.Roots.First(r => r.Id == path.RootId);
                return Fmt.Parts(LocalizedText.Of(MessageArg.Name(AnalysisNames.DisplayName(path, 256))), LocalizedText.Of(MessageArg.Name(AnalysisNames.Display(root.Label, 120))),
                    LocalizedText.Of(MessageArg.Path(PathValue.Shown(AnalysisNames.Display(string.Join('/', parts), 512)), 512)));
            }
        }

        private async Task OpenIndexedDeferredResultAsync(AnalysisDeferredIndexedReview review, CancellationToken cancellation)
        {
            if (!Model.CanApplyIndexedDeferredSelection(review) || Model.HistoryServices is not { } services) return;
            try
            {
                if (_disposed || !Model.CanApplyIndexedDeferredSelection(review)) return;
                await _window.AddPreparedIndexedSessionAsync(token => review.Dataset.RetainAsync(token), review.View.Metric, null, review.View,
                    cancellation, services, historyNotice: Model.HistoryNotice,
                    runtimeHandoff: () => Model.DetachRecordedResultOwner(review.Request), reviewedMarks: review.Selection, tabRole: AnalysisTabRole.Selection);
            }
            catch (Exception failure) when (IndexedExpectedError(failure))
            {
                if (AnalysisCloseUnconfirmedException.IsPresent(failure)) _window.RecordIndexedCloseFailure(failure);
                if (!_disposed) Model.SetStatus(DiskUsageWindowMsg.ReviewedMatchesKept(ErrorText.ForPeople(failure)));
                return;
            }
            // Publication already owns the runtime. Notifications cannot roll back that ownership.
            Model.AcceptIndexedDeferredPublication(review);
        }
    }
}
