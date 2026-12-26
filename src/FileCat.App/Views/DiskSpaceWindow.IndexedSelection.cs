using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
    private sealed partial class IndexedSessionView
    {
        private readonly AnalysisSelectionState _selection = new();
        internal void SetReviewedMarks(AnalysisSelection selection) { _selection.MarkCaptured(selection.NodeIds); RefreshSelection(); }
        private readonly CancellationTokenSource _selectionLifetime = new();
        private CancellationTokenSource? _memberCaptureCancel;
        private bool _capturingMembers, _updatingMarks, _reviewingBasket;
        private ulong? _basketInspection;
        private bool _inspectsBasket = true;
        private readonly TextBlock _selectionSummary = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button _markFocused = new() { Content = DiskUsageWindowMsg.ToggleFocusedMark }, _markMembers = new() { Content = DiskUsageWindow2Msg.MarkCurrentMembers },
            _clearMarks = new() { Content = DiskUsageWindowMsg.ClearMarks }, _stageBasket = new() { Content = DiskUsageWindow2Msg.AddToReviewBasket },
            _reviewBasket = new() { Content = DiskUsageWindowMsg.ReviewCapturedBasket }, _clearBasket = new() { Content = DiskUsageWindowMsg.ClearReviewBasket },
            _reviewMarked = new() { Content = DiskUsageWindowMsg.ReviewMarkedEntries }, _recountMarks = new() { Content = DiskUsageWindowMsg.UpdateMarkCounts, IsVisible = false },
            _markMatches = new() { Content = DiskUsageWindowMsg.MarkMatchingFilesThisScope };

        private void AddSelectionControls()
        {
            AutomationProperties.SetAutomationId(_selectionSummary, "Indexed captured selection");
            // L-23: the selection model, said once where its counts show, as in the memory view.
            ToolTip.SetTip(_selectionSummary, new RichTip(DiskUsageWindowMsg.FocusMarksReviewBasket, detail: SelectionModelHelp));
            AutomationProperties.SetHelpText(_selectionSummary, SelectionModelHelp);
            AutomationProperties.SetLiveSetting(_selectionSummary, AutomationLiveSetting.Polite);
            // L-23: a command's explanation is its usual help, so its tooltip keeps it when M-16 offers it again; set as a
            // bare tooltip, the first Offer replaced it with the title alone.
            static void Explain(Button button, string help)
            {
                AutomationProperties.SetHelpText(button, help);
                ToolTip.SetTip(button, new RichTip(button.Content as string ?? "", detail: help));
            }
            var bar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            foreach (var button in new[] { _markFocused, _markMembers, _markMatches, _clearMarks, _reviewMarked, _reviewDuplicates, _reviewCleanup, _stageBasket, _reviewBasket, _reviewBasketActions, _clearBasket, _recountMarks }) bar.Children.Add(button);
            bar.Children.Add(_openPanelResults);
            _openPanelResults.Click += (_, _) => _ = OpenPanelResultsAsync();
            _main.Children.Add(_selectionSummary); _main.Children.Add(bar);
            // M-16: a captured inventory never runs a scan, so it offers no selection after one.
            _showCapturedFolder.Click += (_, _) => _ = ShowCapturedFolderAsync();
            Explain(_showCapturedFolder, DiskUsageWindowMsg.FindSelectedEntryThisInventorysRecorded);
            Explain(_markMembers, DiskUsageWindowMsg.MarksCapturedRealEntriesFocusedGroup(100_000));
            Explain(_stageBasket, AddToBasketHelp);
            _markFocused.Click += (_, _) => { if (_focus != 0) ToggleMark(_focus); };
            _markMembers.Click += (_, _) => _ = MarkMembersAsync();
            Explain(_markMatches, DiskUsageWindowMsg.MarksRegularFileMatchesCurrentCaptured(100_000));
            _markMatches.Click += (_, _) => _ = MarkMatchingFilesAsync();
            _clearMarks.Click += (_, _) => { CancelTableRange(); _memberCaptureCancel?.Cancel(); _selection.ClearMarks(); RefreshSelection(); };
            _stageBasket.Click += (_, _) =>
            {
                try { _selection.StageCaptured(_selection.Marks.Count != 0 ? _selection.Marks : _focus == 0 ? [] : [_focus]); RefreshSelection(); }
                catch (InvalidOperationException error) { _status.Text = ErrorText.ForPeople(error); }
            };
            _reviewBasket.Click += (_, _) => _ = ReviewCapturedAsync(basket: true);
            _reviewCleanup.Click += (_, _) => _ = ReviewCleanupAsync(AnalysisVerb.Recycle);
            AutomationProperties.SetHelpText(_reviewCleanup, DiskUsageWindow2Msg.ReviewMarkedEntriesFocusedRealEntry);
            _reviewBasketActions.Click += (_, _) => _ = ReviewCleanupAsync(AnalysisVerb.Recycle, basket: true);
            _reviewMarked.Click += (_, _) => _ = ReviewCapturedAsync(basket: false);
            _reviewDuplicates.Click += (_, _) => _ = ReviewDuplicatesAsync();
            _recountMarks.Click += (_, _) => { _visibilityOwner = null; RefreshSelection(); };
            _clearBasket.Click += (_, _) => { _selection.ClearBasket(); RefreshSelection(); };
            _list.AddHandler(KeyDownEvent, (_, args) =>
            {
                // M-23: as in memory tabs, the keymap's Disk usage commands reach the tab before the list's own navigation.
                if (args.Key == Key.Space && _window.FocusManager?.GetFocusedElement() is CheckBox) return;
                if (args.Key is Key.Space or Key.Enter || _window.ResolveAnalysisKey(args, FileCat.Core.Commands.CommandContext.DiskSpace) is not null) HandleKeys(args);
            }, RoutingStrategies.Tunnel);
            bool pressed = false, wired = false; IPointer? pointer = null;
            _list.AddHandler(PointerPressedEvent, (_, args) =>
            {
                if (!pressed && args.GetCurrentPoint(_list).Properties.IsLeftButtonPressed)
                { pressed = true; pointer = args.Pointer; Interaction(true); }
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            void EndPress() { if (pressed) { pressed = false; pointer = null; Interaction(false); } }
            void Release(object? sender, PointerReleasedEventArgs args) { if (ReferenceEquals(pointer, args.Pointer)) EndPress(); }
            void Deactivate(object? sender, EventArgs args) => EndPress();
            _list.AddHandler(PointerReleasedEvent, Release, RoutingStrategies.Bubble, handledEventsToo: true);
            _list.PointerCaptureLost += (_, _) => EndPress();
            _list.AttachedToVisualTree += (_, _) =>
            {
                if (wired) return; wired = true;
                _window.AddHandler(PointerReleasedEvent, Release, RoutingStrategies.Bubble, handledEventsToo: true); _window.Deactivated += Deactivate;
            };
            _list.DetachedFromVisualTree += (_, _) =>
            {
                if (wired) { wired = false; _window.RemoveHandler(PointerReleasedEvent, Release); _window.Deactivated -= Deactivate; }
                EndPress();
            };
            ConfigureIndexedRanges();
        }
        private void ToggleMark(ulong path)
        {
            if (_disposed) return;
            CancelTableRange();
            try { _selection.ToggleMark(path); }
            catch (InvalidOperationException error) { _status.Text = ErrorText.ForPeople(error); }
            RefreshSelection();
        }
        private void RefreshSelection()
        {
            if (_disposed) return;
            RefreshBranchAvailability();
            UpdatePreviewButton(_previewFile, PreviewRefusal(FocusedPreviewPath, _runtimeAcquisition));
            UpdateRevealButton(_revealInPanel, PanelRevealRefusal(_services, _runtimeAcquisition, FocusedRevealPath));
            UpdateResultsButton(_openPanelResults, _services, Math.Max(_selection.Marks.Count, _focus == 0 ? 0 : 1));
            RefreshClipboardButton();
            _bindIndexedSource.IsVisible = IndexedRecordedChoice() is not null;
            ScheduleMarkVisibility();
            // M-16: each disabled command says why.
            var noFocus = _focus != 0 ? null : DiskUsageWindowMsg.SelectEntryChartListFirstText;
            var noMarks = _selection.Marks.Count != 0 ? null : DiskUsageWindowMsg.MarkEntriesFirstText;
            var emptyBasket = _selection.Basket.Count != 0 ? null : DiskUsageWindowMsg.ReviewBasketEmptyAddEntriesToText;
            var reviewing = _reviewingBasket ? DiskUsageWindowMsg.ReviewOpenText : null;
            Offer(_markFocused, noFocus);
            Offer(_showCapturedFolder, noFocus);
            Offer(_markMembers, _grouping is null ? DiskUsageWindowMsg.GroupEntriesFirstMembersMarkedByText : _capturingMembers ? DiskUsageWindowMsg.GroupMembersBeingMarkedText : null);
            Offer(_markMatches, _capturingMembers ? DiskUsageWindowMsg.GroupMembersBeingMarkedText : _actualWork.HasUnconfirmedClose ? DiskUsageMsg.ClosingSourceCouldNotConfirmedKeepText : null);
            Offer(_clearMarks, _selection.Marks.Count != 0 || _capturingMembers ? null : DiskUsageWindowMsg.NothingMarkedText);
            Offer(_stageBasket, _selection.Marks.Count != 0 || _focus != 0 ? null : DiskUsageWindowMsg.MarkEntriesSelectOneFirstText);
            Offer(_reviewBasket, emptyBasket ?? reviewing);
            Offer(_reviewCleanup, _selection.Marks.Count != 0 || _focus != 0 ? null : DiskUsageWindowMsg.MarkEntriesSelectOneFirstText);
            Offer(_reviewBasketActions, emptyBasket);
            Offer(_reviewMarked, noMarks ?? reviewing);
            Offer(_reviewDuplicates, noMarks ?? reviewing);
            Offer(_clearBasket, emptyBasket is null ? null : DiskUsageWindowMsg.ReviewBasketAlreadyEmptyText);
            _updatingMarks = true;
            try { foreach (var check in _list.GetVisualDescendants().OfType<CheckBox>()) if (check.Tag is ulong path) check.IsChecked = _selection.Marks.Contains(path); }
            finally { _updatingMarks = false; }
            UpdateCharts();
        }
        private async Task MarkMembersAsync()
        {
            if (_disposed || _capturingMembers || _actualWork.HasUnconfirmedClose || _grouping is not { } groups) return;
            CancelTableRange();
            if (_focus != 0) { try { _selection.MarkCaptured([_focus]); } catch (InvalidOperationException error) { _status.Text = ErrorText.ForPeople(error); } RefreshSelection(); return; }
            using var actualWork = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _memberCaptureCancel = cancel; _capturingMembers = true;
            string? key = _groupFocus ?? _groupKey; _status.Text = DiskUsageWindowMsg.CapturingThisGroupsObservedMembers; RefreshSelection();
            try
            {
                var captured = await groups.CaptureMembersAsync(key, cancellation: cancel.Token);
                cancel.Token.ThrowIfCancellationRequested(); if (_disposed) return;
                var identity = _source.Descriptor.Identity;
                if (captured.SessionId != identity.SessionId || captured.Epoch != identity.Epoch || captured.Revision != identity.Revision)
                    throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.CapturedGroupBelongsToAnotherObservationText);
                _selection.MarkCaptured(captured.NodeIds); _status.Text = DiskUsageWindowMsg.CapturedGroupMembers(captured.NodeIds.Length);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { if (!_disposed) _status.Text = DiskUsageWindowMsg.MemberCaptureCanceledNoCapturedMembers; }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed) _status.Text = DiskUsageWindowMsg.MemberCaptureNotApplied(ErrorText.ForPeople(error)); }
            finally { _capturingMembers = false; if (ReferenceEquals(_memberCaptureCancel, cancel)) _memberCaptureCancel = null; RefreshSelection(); }
        }

        private async Task MarkMatchingFilesAsync()
        {
            if (_disposed || _capturingMembers || _actualWork.HasUnconfirmedClose) return;
            CancelTableRange();
            using var actual = _actualWork.Enter(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token);
            _memberCaptureCancel = cancel; _capturingMembers = true;
            var groups = _grouping; var explorer = _explorer; string? key = _groupKey; ulong folder = _scope;
            _status.Text = DiskUsageMsg.CapturingMatchingFilesThisDisplayedScope; RefreshSelection();
            try
            {
                var captured = groups is not null ? await groups.CaptureMatchingFilesAsync(key, cancellation: cancel.Token) :
                    await explorer.CaptureMatchingFilesAsync(folder, cancellation: cancel.Token);
                cancel.Token.ThrowIfCancellationRequested(); if (_disposed) return;
                var identity = _source.Descriptor.Identity;
                if (captured.SessionId != identity.SessionId || captured.Epoch != identity.Epoch || captured.Revision != identity.Revision)
                    throw Fault.New<InvalidOperationException>(DiskUsageWindowMsg.TheseCapturedMatchesBelongToAnotherText);
                _selection.MarkCaptured(captured.NodeIds);
                _status.Text = DiskUsageWindowMsg.MarkedMatchingFiles(captured.NodeIds.Length);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { if (!_disposed) _status.Text = DiskUsageMsg.MatchingFileCaptureCanceledNoCaptured; }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed) _status.Text = DiskUsageWindowMsg.MatchingCaptureNotApplied(ErrorText.ForPeople(error)); }
            finally { _capturingMembers = false; if (ReferenceEquals(_memberCaptureCancel, cancel)) _memberCaptureCancel = null; RefreshSelection(); }
        }

        private sealed record BasketEntry(ulong Id, LocalizedText Label) { public override string ToString() => Label; }
        private async Task ReviewCapturedAsync(bool basket)
        {
            if (_disposed || _reviewingBasket || Current().Count == 0 || _actualWork.HasUnconfirmedClose) return;
            using var actualWork = _actualWork.Enter();
            _reviewingBasket = true; RefreshSelection();
            using var reviewCancel = CancellationTokenSource.CreateLinkedTokenSource(_selectionLifetime.Token); var reviewToken = reviewCancel.Token;
            ulong[] captured = Current().Order().ToArray(); int offset = 0; bool closed = false, loading = false;
            var closer = new DialogCloser(); var list = new ListBox { MinHeight = 120, MaxHeight = 320 };
            AutomationProperties.SetName(list, basket ? DiskUsageWindowMsg.CapturedBasketEntries : DiskUsageWindowMsg.CapturedMarkedEntries);
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            // L-11: the page buttons name what the dialog lists, as the memory view's do: the basket, or the marked entries.
            var previous = new Button { Content = basket ? DiskUsageWindowMsg.PreviousBasketEntries : DiskUsageWindowMsg.PreviousMarkedEntries };
            var next = new Button { Content = basket ? DiskUsageWindowMsg.NextBasketEntries : DiskUsageWindowMsg.NextMarkedEntries };
            var remove = new Button { Content = basket ? DiskUsageWindowMsg.RemoveSelectedFromBasket : DiskUsageWindowMsg.UnmarkSelectedEntry }; var inspect = new Button { Content = basket ? DiskUsageWindowMsg.InspectCapturedBasketEntry : DiskUsageWindowMsg.InspectCapturedMarkedEntry };
            list.SelectionChanged += (_, _) => ReviewButtons();
            var bar = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { previous, next, remove, inspect } };
            var body = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = Fmt.Sentences(DiskUsageWindowMsg.CapturedEntriesForReviewText, DiskUsageWindowMsg.NoFilesChangedHereText,
                basket ? DiskUsageWindowMsg.RemovingChangesOnlyBasketText : DiskUsageWindowMsg.UnmarkingKeepsBasketText), TextWrapping = TextWrapping.Wrap }, label, list, bar } };
            using var registration = _selectionLifetime.Token.Register(() => Dispatcher.UIThread.Post(() => closer.Close(null)));
            try
            {
                await LoadAsync(0); if (_disposed) return;
                previous.Click += async (_, _) => { if (!loading && offset != 0) await LoadAsync(Math.Max(0, offset - 128)); };
                next.Click += async (_, _) => { if (!loading && offset + 128 < captured.Length) await LoadAsync(offset + 128); };
                remove.Click += (_, _) =>
                {
                    if (list.SelectedItem is not BasketEntry entry || !Current().Contains(entry.Id)) return;
                    if (basket) _selection.RemoveFromBasket(entry.Id); else { CancelTableRange(); _selection.ToggleMark(entry.Id); }
                    var replacement = entry with { Label = Fmt.Parts(entry.Label, RemovedLabel()) };
                    list.ItemsSource = list.Items.OfType<BasketEntry>().Select(row => row.Id == entry.Id ? replacement : row).ToArray(); list.SelectedItem = replacement;
                    RefreshSelection(); ReviewLabel(); ReviewButtons();
                };
                inspect.Click += (_, _) => { if (list.SelectedItem is BasketEntry entry) { closer.Close(null); _basketInspection = entry.Id; _inspectsBasket = basket; _selectedGroupedItem = null; _groupFocus = null; _ = InspectAsync(entry.Id); } };
                await _window._dialogs.ShowCustomAsync(basket ? DiskUsageWindowMsg.ReviewCapturedBasketTitle : DiskUsageWindowMsg.ReviewMarkedEntriesTitle, body, [new DialogButton(DiskUsageWindowMsg.KeepFilesCloseReview, false, IsDefault: true, IsCancel: true)], closer: closer);
            }
            catch (OperationCanceledException) when (reviewToken.IsCancellationRequested) { }
            catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!_disposed) _status.Text = DiskUsageWindowMsg.SelectionReviewUnavailable(ErrorText.ForPeople(error)); }
            finally { closed = true; reviewCancel.Cancel(); closer.Close(null); _reviewingBasket = false; RefreshSelection(); }
            async Task LoadAsync(int requestedOffset)
            {
                if (closed || _disposed) return;
                using var actualPage = _actualWork.Enter();
                loading = true; previous.IsEnabled = next.IsEnabled = remove.IsEnabled = inspect.IsEnabled = false;
                try
                {
                    var rows = new List<BasketEntry>();
                    for (int at = requestedOffset; at < Math.Min(captured.Length, requestedOffset + 128); at++)
                    {
                        if (closed || _disposed) return;
                        var path = await _source.ReadPathAsync(captured[at], reviewToken);
                        rows.Add(new(path.Id, Fmt.Parts(DialogText.WholeName(AnalysisNames.DisplayName(path, 256)), DiskUsageMsg.QueryLocationText(path.RootId),
                            DiskUsageWindowMsg.EntryNumberText((long)path.Id), Current().Contains(path.Id) ? null : RemovedLabel())));
                    }
                    if (closed || _disposed) return;
                    offset = requestedOffset; list.ItemsSource = rows; ReviewLabel();
                }
                catch (Exception error) when (Expected(error)) { RememberViewCloseFailure(error); if (!closed && !_disposed) label.Text = DiskUsageWindowMsg.PageUnavailable(ErrorText.ForPeople(error)); }
                finally { loading = false; if (!closed && !_disposed) ReviewButtons(); }
            }
            ImmutableHashSet<ulong> Current() => basket ? _selection.Basket : _selection.Marks;
            LocalizedText RemovedLabel() => basket ? DiskUsageWindowMsg.RemovedFromBasketText : DiskUsageWindowMsg.NoLongerMarkedText;
            void ReviewLabel() => label.Text = CapturedEntriesPage(offset, list.ItemCount, captured.Length, basket, Current().Count);
            void ReviewButtons()
            {
                previous.IsEnabled = !loading && offset != 0; next.IsEnabled = !loading && offset + list.ItemCount < captured.Length;
                inspect.IsEnabled = !loading && list.SelectedItem is BasketEntry;
                remove.IsEnabled = !loading && list.SelectedItem is BasketEntry entry && Current().Contains(entry.Id);
            }
        }
    }
}
