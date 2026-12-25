using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Button _reviewMarks = new() { Content = DiskUsageWindowMsg.ReviewMarkedEntries },
            _reviewMemoryBasket = new() { Content = DiskUsageWindowMsg.ReviewCapturedBasket },
            _markMatches = new() { Content = DiskUsageWindowMsg.MarkMatchingFilesThisScope },
            _clearMemoryMarks = new() { Content = DiskUsageWindowMsg.ClearMarks },
            _retryMarkCounts = new() { Content = DiskUsageWindowMsg.UpdateMarkCounts, IsVisible = false };
        private bool _reviewingMarks;
        private DialogCloser? _markReviewCloser;
        private void AddMemorySelectionControls()
        {
            AutomationProperties.SetAutomationId(_basket, "Captured selection summary");
            AutomationProperties.SetLiveSetting(_basket, AutomationLiveSetting.Polite);
            // L-23: the selection model, said once where its counts show.
            ToolTip.SetTip(_basket, new RichTip(DiskUsageWindowMsg.FocusMarksReviewBasket, detail: SelectionModelHelp));
            AutomationProperties.SetHelpText(_basket, SelectionModelHelp);
            _basketHost.Children.Add(_clearMemoryMarks); _basketHost.Children.Add(_reviewMarks);
            _basketHost.Children.Add(_openPanelResults);
            _basketHost.Children.Add(_reviewDuplicates); _basketHost.Children.Add(_reviewMemoryBasket); _basketHost.Children.Add(_reviewMemoryBasketActions); _basketHost.Children.Add(_retryMarkCounts);
            ToolTip.SetTip(_markMatches, new RichTip(DiskUsageWindowMsg.MarkMatchingFilesThisScope, detail: DiskUsageWindowMsg.MarkMatchesInRevision(100_000)));
            ToolTip.SetTip(_reviewMarks, new RichTip(DiskUsageWindowMsg.ReviewMarkedEntries, detail: DiskUsageWindowMsg.InspectMarkedEntries));
            _markMatches.Click += async (_, _) => await Model.MarkMatchingFilesAsync();
            _clearMemoryMarks.Click += (_, _) => Model.ClearMarks();
            _reviewMarks.Click += async (_, _) => await ReviewMarksAsync();
            _openPanelResults.Click += (_, _) => _ = OpenPanelResultsAsync();
            _reviewMemoryBasket.Click += async (_, _) => await ReviewMarksAsync(basket: true);
            _reviewMemoryBasketActions.Click += (_, _) => _ = ReviewCleanupAsync(AnalysisVerb.Recycle, basket: true);
            _reviewDuplicates.Click += (_, _) => _ = ReviewDuplicatesAsync();
            _retryMarkCounts.Click += (_, _) => { Model.ScheduleMarkVisibility(retry: true); Refresh(); };
            AddDeferredSelectionControls();
        }
        private void RefreshMemorySelection()
        {
            Model.ScheduleMarkVisibility();
            RefreshDeferredSelection();
            UpdatePreviewButton(_previewFile, PreviewRefusal(FocusedPreviewPath, Model.BranchRuntime));
            UpdateRevealButton(_revealInPanel, PanelRevealRefusal(Model.HistoryServices, Model.BranchRuntime, FocusedRevealPath));
            UpdateResultsButton(_openPanelResults, Model.HistoryServices, Math.Max(Model.Selection.Marks.Count, FocusedCleanupPath.HasValue ? 1 : 0));
            // M-16: each disabled command says why.
            var noResults = Model.Tree is null ? DiskUsageMsg.WaitUntilFirstResultsShownText : null;
            var marksRefusal = noResults ?? (Model.Selection.Marks.Count == 0 ? DiskUsageWindowMsg.MarkEntriesFirstText : _reviewingMarks ? DiskUsageWindowMsg.ReviewOfMarksOpenText : null);
            var basketRefusal = noResults ?? (Model.Selection.Basket.Count == 0 ? DiskUsageWindowMsg.ReviewBasketEmptyAddEntriesToText : null);
            Offer(_reviewMarks, marksRefusal);
            Offer(_reviewMemoryBasket, basketRefusal ?? (_reviewingMarks ? DiskUsageWindowMsg.ReviewOfMarksOpenText : null));
            Offer(_reviewMemoryBasketActions, basketRefusal);
            Offer(_reviewCleanup, noResults ?? (Model.Selection.Marks.Count == 0 && !FocusedCleanupPath.HasValue ? DiskUsageWindowMsg.MarkOrSelectRealEntryText : null));
            Offer(_reviewDuplicates, marksRefusal);
            Offer(_markMatches, noResults ?? (Model.IsCapturingMatches ? DiskUsageWindowMsg.MatchingFilesBeingMarkedText : null));
            Offer(_clearMemoryMarks, Model.Selection.Marks.Count == 0 && !Model.IsCapturingMatches ? DiskUsageWindowMsg.NothingMarkedText : null);
            _retryMarkCounts.IsVisible = Model.MarkVisibilityError is not null;
            // L-23: the counts in the private-index view's words and order: marks, then the review basket, then where the
            // marks are.
            LocalizedText? where = null;
            if (Model.Selection.Marks.Count != 0)
                where = Model.MarkVisibility is { } counts
                    ? Fmt.Sentences(DiskUsageWindowMsg.MarksInTableText(counts.InScope, Model.ListedMarks, counts.Elsewhere, counts.HiddenByFilter),
                        counts.Missing == 0 ? null : DiskUsageWindowMsg.MarksAbsentText(counts.Missing))
                    : Model.MarkVisibilityError is { } error ? DiskUsageWindowMsg.MarkCountsUnavailableText(error) : DiskUsageWindowMsg.CountingMarksText;
            _basket.Text = Fmt.Sentences(SelectionCounts(Model.Selection.Marks.Count, Model.Selection.Basket.Count), where);
            // H-01: the marks panel takes room only while something is marked, staged or being captured, or a scan
            // offers its deferred selection; marking itself stays in the toolbar's Mark… menu.
            bool setupOnly = Model.Phase == AnalysisPhase.Ready && Model.Tree is null;
            _basketFooter.IsVisible = !setupOnly && (_deferredSelectionHost.IsVisible || Model.Tree is not null &&
                (Model.Selection.Marks.Count != 0 || Model.Selection.Basket.Count != 0 || Model.IsCapturingMatches || Model.MarkVisibilityError is not null));
        }
        private sealed record MarkedEntry(ulong Id, LocalizedText Label) { public override string ToString() => Label; }
        private async Task ReviewMarksAsync(bool basket = false)
        {
            if (_disposed || _reviewingMarks || Model.Tree is not { } tree || Current().Count == 0) return;
            using var actual = _actualWork.Enter(); using var owner = Model.RetainDisplayedOwner();
            _reviewingMarks = true; var closer = new DialogCloser(); _markReviewCloser = closer;
            Model.Interaction(true);
            try
            {
                var captured = Current(); var ids = await Task.Run(() => captured.Order().ToImmutableArray());
                if (_disposed || _window._dialogs.IsOpen) return;
                int offset = 0;
                var list = new ListBox { MinHeight = 120, MaxHeight = 300 };
                AutomationProperties.SetName(list, basket ? DiskUsageWindowMsg.CapturedBasketEntries : DiskUsageWindowMsg.CapturedMarkedEntries);
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetName(details, basket ? DiskUsageWindowMsg.CapturedBasketEntryDetails : DiskUsageWindowMsg.CapturedMarkedEntryDetails);
                var previous = new Button { Content = basket ? DiskUsageWindowMsg.PreviousBasketEntries : DiskUsageWindowMsg.PreviousMarkedEntries };
                var next = new Button { Content = basket ? DiskUsageWindowMsg.NextBasketEntries : DiskUsageWindowMsg.NextMarkedEntries };
                var remove = new Button { Content = basket ? DiskUsageWindowMsg.RemoveSelectedFromBasket : DiskUsageWindowMsg.UnmarkSelectedEntry };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = basket
                        ? Fmt.Sentences(DiskUsageWindowMsg.CapturedEntriesForReviewText, DiskUsageWindowMsg.RemovingChangesOnlyBasketText)
                        : DiskUsageWindowMsg.CapturedMarksExplanationText, TextWrapping = TextWrapping.Wrap },
                    label, list, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { previous, next, remove } }, details
                } };
                list.SelectionChanged += (_, _) =>
                {
                    remove.IsEnabled = list.SelectedItem is MarkedEntry entry && Current().Contains(entry.Id);
                    details.Text = list.SelectedItem is MarkedEntry selected ? Describe(selected.Id) : DiskUsageWindowMsg.ChooseEntryForDetails;
                };
                previous.Click += (_, _) => { if (offset > 0) Load(Math.Max(0, offset - 128)); };
                next.Click += (_, _) => { if (offset + 128 < ids.Length) Load(offset + 128); };
                remove.Click += (_, _) =>
                {
                    if (list.SelectedItem is not MarkedEntry entry || !Current().Contains(entry.Id)) return;
                    if (basket) Model.Selection.RemoveFromBasket(entry.Id); else Model.Selection.ToggleMark(entry.Id);
                    Load(offset, entry.Id); Refresh();
                };
                Load(0);
                await _window._dialogs.ShowCustomAsync(basket ? DiskUsageWindowMsg.ReviewCapturedBasketTitle : DiskUsageWindowMsg.ReviewMarkedEntriesTitle, body,
                    [new DialogButton(DiskUsageWindowMsg.KeepFilesCloseReview, false, IsDefault: true, IsCancel: true)], closer: closer);
                void Load(int start, ulong? focus = null)
                {
                    offset = start;
                    list.ItemsSource = ids.Skip(offset).Take(128).Select(id => new MarkedEntry(id, Fmt.Parts(
                        tree.Items.GetValueOrDefault(AnalysisTree.Key(id)) is { } item ? LocalizedText.Of(MessageArg.Name(item.Name, 256)) : DiskUsageWindowMsg.MissingObservationText,
                        DiskUsageWindowMsg.EntryNumberText((long)id),
                        Current().Contains(id) ? null : basket ? DiskUsageWindowMsg.RemovedFromBasketText : DiskUsageWindowMsg.NoLongerMarkedText))).ToArray();
                    if (focus is { } id) list.SelectedItem = list.Items.OfType<MarkedEntry>().FirstOrDefault(row => row.Id == id);
                    previous.IsEnabled = offset > 0; next.IsEnabled = offset + list.ItemCount < ids.Length;
                    remove.IsEnabled = list.SelectedItem is MarkedEntry selected && Current().Contains(selected.Id);
                    label.Text = CapturedEntriesPage(offset, list.ItemCount, ids.Length, basket, Current().Count);
                }
                LocalizedText Describe(ulong id)
                {
                    var node = tree.Snapshot.Nodes.FirstOrDefault(node => node.Id == id);
                    if (node is null) return DiskUsageWindowMsg.EntryAbsentFromRevisionText;
                    return Fmt.Lines(
                        Fmt.Parts(DiskUsageServicesMsg.CapturedEntryText((long)id), DiskSpaceViewModel.KindLabel(node.Kind), DiskUsageWindowMsg.LocationIdPartText(node.RootId)),
                        DialogText.WholeName(AnalysisNames.DisplayName(node, 512)),
                        Fmt.Parts(DiskUsageWindowMsg.MetadataOfText(DiskSpaceViewModel.MetadataLabel(node.MetadataState)), node.IncludedByPolicy ? DiskUsageWindowMsg.IncludedByScanText : DiskUsageWindowMsg.ExcludedByScanText),
                        DiskUsageWindowMsg.ObservationRevisionText((long)tree.Snapshot.Identity.Revision));
                }
            }
            finally
            {
                closer.Close(null); if (ReferenceEquals(_markReviewCloser, closer)) _markReviewCloser = null;
                _reviewingMarks = false; Model.Interaction(false); if (!_disposed) Refresh();
            }
            ImmutableHashSet<ulong> Current() => basket ? Model.Selection.Basket : Model.Selection.Marks;
        }
    }
}
