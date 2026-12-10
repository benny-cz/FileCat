using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private sealed partial class SessionView
    {
        private readonly Button _reviewMarks = new() { Content = "Review marked entries" },
            _reviewMemoryBasket = new() { Content = "Review captured basket" },
            _markMatches = new() { Content = "Mark matching files in this scope" },
            _clearMemoryMarks = new() { Content = "Clear marks" },
            _retryMarkCounts = new() { Content = "Update mark counts", IsVisible = false };
        private bool _reviewingMarks;
        private DialogCloser? _markReviewCloser;
        private void AddMemorySelectionControls()
        {
            AutomationProperties.SetAutomationId(_basket, "Captured selection summary");
            AutomationProperties.SetLiveSetting(_basket, AutomationLiveSetting.Polite);
            // L-23: the selection model, said once where its counts show.
            ToolTip.SetTip(_basket, new RichTip("Focus, marks and the review basket", detail: SelectionModelHelp));
            AutomationProperties.SetHelpText(_basket, SelectionModelHelp);
            _basketHost.Children.Add(_clearMemoryMarks); _basketHost.Children.Add(_reviewMarks);
            _basketHost.Children.Add(_openPanelResults);
            _basketHost.Children.Add(_reviewDuplicates); _basketHost.Children.Add(_reviewMemoryBasket); _basketHost.Children.Add(_reviewMemoryBasketActions); _basketHost.Children.Add(_retryMarkCounts);
            ToolTip.SetTip(_markMatches, new RichTip("Mark matching files in this scope", detail: "Marks regular-file matches in the displayed scope and revision. Focus does not narrow this scope. Context folders, hidden aliases and future observations are excluded. At most 100,000 distinct paths can be marked."));
            ToolTip.SetTip(_reviewMarks, new RichTip("Review marked entries", detail: "Inspect marked entries across locations and filters. Unmarking an entry leaves the independent review basket unchanged."));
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
            string? noResults = Model.Tree is null ? "Wait until the first results are shown." : null;
            string? marksRefusal = noResults ?? (Model.Selection.Marks.Count == 0 ? "Mark entries first." : _reviewingMarks ? "A review of the marks is open." : null);
            string? basketRefusal = noResults ?? (Model.Selection.Basket.Count == 0 ? "The review basket is empty. Add entries to review first." : null);
            Offer(_reviewMarks, marksRefusal);
            Offer(_reviewMemoryBasket, basketRefusal ?? (_reviewingMarks ? "A review of the marks is open." : null));
            Offer(_reviewMemoryBasketActions, basketRefusal);
            Offer(_reviewCleanup, noResults ?? (Model.Selection.Marks.Count == 0 && !FocusedCleanupPath.HasValue ? "Mark entries, or select a real file or folder, first." : null));
            Offer(_reviewDuplicates, marksRefusal);
            Offer(_markMatches, noResults ?? (Model.IsCapturingMatches ? "Matching files are being marked." : null));
            Offer(_clearMemoryMarks, Model.Selection.Marks.Count == 0 && !Model.IsCapturingMatches ? "Nothing is marked." : null);
            _retryMarkCounts.IsVisible = Model.MarkVisibilityError is not null;
            // L-23: the counts in the private-index view's words and order: marks, then the review basket, then where the
            // marks are.
            string text = SelectionCounts(Model.Selection.Marks.Count, Model.Selection.Basket.Count);
            if (Model.Selection.Marks.Count != 0)
            {
                if (Model.MarkVisibility is { } counts)
                    text += $" {counts.InScope:N0} in this scope · {Model.ListedMarks:N0} in this table · {counts.Elsewhere:N0} elsewhere · {counts.HiddenByFilter:N0} marked items hidden by filters" +
                        (counts.Missing == 0 ? "." : $" · {counts.Missing:N0} absent from this captured revision.");
                else text += Model.MarkVisibilityError is { } error ? " Mark scope counts unavailable: " + error : " Counting marked entries in this scope and filter…";
            }
            if (_basket.Text != text) _basket.Text = text;
            // H-01: the marks panel takes room only while something is marked, staged or being captured, or a scan
            // offers its deferred selection; marking itself stays in the toolbar's Mark… menu.
            bool setupOnly = Model.Phase == AnalysisPhase.Ready && Model.Tree is null;
            _basketFooter.IsVisible = !setupOnly && (_deferredSelectionHost.IsVisible || Model.Tree is not null &&
                (Model.Selection.Marks.Count != 0 || Model.Selection.Basket.Count != 0 || Model.IsCapturingMatches || Model.MarkVisibilityError is not null));
        }
        private sealed record MarkedEntry(ulong Id, string Label) { public override string ToString() => Label; }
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
                AutomationProperties.SetName(list, basket ? "Captured basket entries" : "Captured marked entries");
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var details = new TextBlock { TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetName(details, basket ? "Captured basket entry details" : "Captured marked entry details");
                var previous = new Button { Content = basket ? "Previous basket entries" : "Previous marked entries" };
                var next = new Button { Content = basket ? "Next basket entries" : "Next marked entries" };
                var remove = new Button { Content = basket ? "Remove selected from basket" : "Unmark selected entry" };
                var body = new StackPanel { Spacing = 8, Children =
                {
                    new TextBlock { Text = basket
                        ? "Captured entries for review, including entries hidden by the current scope or filters. Removing an entry changes only this basket."
                        : "Captured marks, including entries elsewhere or hidden by filters. Unmarking changes only marks; the review basket is independent. No files are changed here.", TextWrapping = TextWrapping.Wrap },
                    label, list, new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { previous, next, remove } }, details
                } };
                list.SelectionChanged += (_, _) =>
                {
                    remove.IsEnabled = list.SelectedItem is MarkedEntry entry && Current().Contains(entry.Id);
                    details.Text = list.SelectedItem is MarkedEntry selected ? Describe(selected.Id) : "Choose a captured entry for its observation details.";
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
                await _window._dialogs.ShowCustomAsync(basket ? "Review captured basket" : "Review marked entries", body,
                    [new DialogButton("Keep files / Close review", false, IsDefault: true, IsCancel: true)], closer: closer);
                void Load(int start, ulong? focus = null)
                {
                    offset = start;
                    list.ItemsSource = ids.Skip(offset).Take(128).Select(id => new MarkedEntry(id,
                        AnalysisNames.Display(tree.Items.GetValueOrDefault(AnalysisTree.Key(id))?.Name ?? "Missing observation", 256) + " · entry " + id +
                        (Current().Contains(id) ? "" : basket ? " · removed from basket" : " · no longer marked"))).ToArray();
                    if (focus is { } id) list.SelectedItem = list.Items.OfType<MarkedEntry>().FirstOrDefault(row => row.Id == id);
                    previous.IsEnabled = offset > 0; next.IsEnabled = offset + list.ItemCount < ids.Length;
                    remove.IsEnabled = list.SelectedItem is MarkedEntry selected && Current().Contains(selected.Id);
                    label.Text = $"Captured entries {offset + 1:N0}–{offset + list.ItemCount:N0} of {ids.Length:N0}. " +
                        (basket ? $"Current basket: {Current().Count:N0}." : $"Currently marked: {Current().Count:N0}.");
                }
                string Describe(ulong id)
                {
                    var node = tree.Snapshot.Nodes.FirstOrDefault(node => node.Id == id);
                    if (node is null) return "This entry is absent from the captured revision. Its reference can be removed here.";
                    return $"Captured entry {id} · {DiskSpaceViewModel.KindLabel(node.Kind)} · location {AnalysisNames.Display(node.RootId, 64)}\n" + AnalysisNames.DisplayName(node, 512) +
                        $"\nMetadata: {DiskSpaceViewModel.MetadataLabel(node.MetadataState)} · " + (node.IncludedByPolicy ? "included by scan policy" : "excluded by scan policy") +
                        $"\nObservation revision {tree.Snapshot.Identity.Revision:N0}. This reference does not authorize filesystem actions.";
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
