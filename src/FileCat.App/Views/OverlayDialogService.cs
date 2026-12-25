using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>
/// In-window modal dialogs on a dimmed backdrop. Keyboard-first: Enter confirms, Esc follows the dialog's
/// implicit-close behavior, Tab cycles inside the dialog, and closing restores the prior focus (plan §4.3).
/// </summary>
public sealed class OverlayDialogService(Panel host, Func<IInputElement?> fallbackFocus,
    Action<FileListControl>? announceRestoredRow = null) : IDialogService
{
    private int _open;

    public bool IsOpen => _open > 0;

    /// <summary>Cancels every open dialog, the topmost first, as Esc would (their window is closing).</summary>
    public void CancelAll()
    {
        for (int i = _sessions.Count - 1; i >= 0; i--)
            if (i < _sessions.Count) _sessions[i].OnEscape();
    }

    private sealed class Session
    {
        public required Border Layer;
        public required Control InitialFocus;
        public IInputElement? PreviousFocus;
        public Func<IInputElement?>? OperationReturnFocus;
        public required Action OnEscape;
        public required Action OnImplicitDismiss;
        public bool DismissOnBackdrop;
        public bool KeepOperationsUsable;
    }

    /// <summary>The operation center that a dialog with <see cref="DialogBehavior.KeepOperationsUsable"/> leaves interactive.</summary>
    public Control? OperationsRegion { get; set; }

    /// <summary>
    /// Where resizable dialogs with a <see cref="DialogBehavior.SizeKey"/> keep the size the user gives them across sessions.
    /// Without it (a window without settings) every dialog opens at its own size.
    /// </summary>
    internal Services.DialogSizeStore? Sizes { get; init; }

    private int? _operationsZIndex;
    /// <summary>True while the topmost dialog leaves the operation center usable.</summary>
    public bool OperationsUsable => _sessions.Count > 0 && _sessions[^1].KeepOperationsUsable && OperationsRegion is not null;

    private bool InOperations(Visual source, Session session) =>
        session.KeepOperationsUsable && OperationsRegion is { } region && IsInCardOrPopup(source, region);

    // Raise the operation center above the backdrop only while the topmost dialog allows it.
    private void UpdateOperationsRegion()
    {
        if (OperationsRegion is not { } region) return;
        if (OperationsUsable) { _operationsZIndex ??= region.ZIndex; region.ZIndex = host.ZIndex + 1; }
        else if (_operationsZIndex is { } original) { region.ZIndex = original; _operationsZIndex = null; }
    }

    /// <summary>Moves the keyboard between the operation center and the dialog that leaves it usable.</summary>
    public bool ToggleOperationsFocus()
    {
        if (!OperationsUsable || OperationsRegion is not { } region) return false;
        var top = _sessions[^1]; var focused = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement();
        if (focused is Visual visual && IsInCardOrPopup(visual, region))
        {
            if (CanFocus(top.InitialFocus)) Controls.ListKeys.Focus(top.InitialFocus);
            return true;
        }
        var target = region.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(element => element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled);
        if (target is not null) target.Focus(NavigationMethod.Tab);
        return true;
    }

    // Open dialogs, the topmost last, and the window whose Esc reaches them wherever the keyboard is.
    private readonly List<Session> _sessions = [];
    private long _focusRevision;
    private TopLevel? _escapeRoot;
    // An event's Source can retain the closed dialog; the guard is needed only while that event is routed.
    private WeakReference<KeyEventArgs>? _escapeClosing;

    internal static bool IsInCardOrPopup(Visual source, Visual card)
    {
        if (ReferenceEquals(source, card) || card.IsVisualAncestorOf(source)) return true;
        return OpenCardPopups(card).Any(popup => popup.Child is Visual child &&
            (ReferenceEquals(source, child) || child.IsVisualAncestorOf(source)));
    }

    private static IEnumerable<Popup> OpenCardPopups(Visual card)
    {
        var popups = TopLevel.GetTopLevel(card)?.OpenedPopups ?? [];
        // A button's flyout is owned by its placement target and can render outside the card's visual tree.
        return popups.Where(popup => card.IsVisualAncestorOf(popup) ||
            popup.IsLightDismissEnabled && popup.PlacementTarget is { } target &&
            (ReferenceEquals(card, target) || card.IsVisualAncestorOf(target)));
    }

    private static bool IsInCardOrPopup(Visual source, Session session) =>
        session.Layer.Child is Visual card && IsInCardOrPopup(source, card);

    /// <summary>
    /// Esc closes the topmost dialog even when the keyboard is outside it (a click elsewhere, focus that never
    /// arrived): the dialog's own handler takes Esc pressed inside it, including what its controls close first.
    /// </summary>
    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        // A dialog that closed itself on this Esc: the one below it stays.
        if (_escapeClosing is { } remembered && remembered.TryGetTarget(out var closing) && ReferenceEquals(e, closing)) return;
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _sessions.Count == 0) return;
        var top = _sessions[^1];
        if (e.Source is Visual source && (ReferenceEquals(source, top.Layer) ||
            IsInCardOrPopup(source, top) || InOperations(source, top))) return;
        e.Handled = true;
        top.OnImplicitDismiss();
    }

    private void OnModalPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_sessions.Count == 0 || e.Source is not Visual source) return;
        var top = _sessions[^1];
        if (InOperations(source, top)) return;
        bool insideDialog = IsInCardOrPopup(source, top);
        bool dismissedPopup = false;
        if (top.Layer.Child is Visual card)
        {
            // A press on a chooser or its popup belongs to that control. A press
            // on another control can close the chooser and still reach its target.
            foreach (var chooser in card.GetVisualDescendants().OfType<ComboBox>())
                if (chooser.IsDropDownOpen && !IsInCardOrPopup(source, chooser))
                {
                    chooser.IsDropDownOpen = false;
                    dismissedPopup = true;
                }
            if (insideDialog) return;

            // Handle light dismiss here before the modal consumes the pointer press.
            foreach (var popup in OpenCardPopups(card).ToArray())
            {
                popup.SetCurrentValue(Popup.IsOpenProperty, false);
                dismissedPopup = true;
            }
        }
        // At minimum window sizes a native hit can land on a footer or other
        // window chrome. Consume the press before the obscured control receives
        // it. If it dismissed a popup, the dialog remains open.
        e.Handled = true;
        if (!dismissedPopup && top.DismissOnBackdrop) top.OnImplicitDismiss();
    }

    private void OnRootGotFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TopLevel root || _sessions.Count == 0 || e.Source is not Visual source) return;
        var currentSession = _sessions[^1];
        if (currentSession.Layer.IsVisualAncestorOf(source) || IsInCardOrPopup(source, currentSession) || InOperations(source, currentSession)) return;
        long focusRevision = _focusRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (focusRevision != _focusRevision || !IsCurrent(currentSession)) return;
            var focused = root.FocusManager?.GetFocusedElement();
            if (focused is Visual visual && (currentSession.Layer.IsVisualAncestorOf(visual) ||
                IsInCardOrPopup(visual, currentSession))) return;
            var target = CanFocus(currentSession.InitialFocus) ? currentSession.InitialFocus : currentSession.Layer.Child;
            if (CanFocus(target)) Controls.ListKeys.Focus(target!);
        }, DispatcherPriority.Input);
    }

    private Session Show(Control card, Control? initialFocus, bool top, Action onEscape, DialogBehavior? behavior = null)
    {
        var focusManager = TopLevel.GetTopLevel(host)?.FocusManager;
        var session = new Session
        {
            PreviousFocus = focusManager?.GetFocusedElement(),
            OperationReturnFocus = (OperationsRegion as OperationsView)?.CaptureReturnFocus(focusManager?.GetFocusedElement()),
            InitialFocus = initialFocus ?? card,
            // Keeps the card's top still while its content changes (see DialogLayer).
            Layer = new Controls.DialogLayer
            {
                Classes = { "backdrop" },
                Child = card,
            },
            OnEscape = onEscape,
            OnImplicitDismiss = behavior?.OnImplicitDismiss ?? onEscape,
            DismissOnBackdrop = behavior?.DismissOnBackdrop ?? true,
            KeepOperationsUsable = behavior?.KeepOperationsUsable == true,
        };
        if (_escapeRoot is null && TopLevel.GetTopLevel(host) is { } root)
        {
            _escapeRoot = root;
            root.AddHandler(InputElement.KeyDownEvent, OnRootKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            root.AddHandler(InputElement.PointerPressedEvent, OnModalPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            root.AddHandler(InputElement.GotFocusEvent, OnRootGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        }
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.Focusable = true;
        bool alignTop = top || behavior?.AlignTop == true;
        card.VerticalAlignment = alignTop ? VerticalAlignment.Top : VerticalAlignment.Center;
        card.Margin = alignTop ? new Thickness(24, 56, 24, 24) : new Thickness(24);
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        session.Layer.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (!IsCurrent(session) || e.Source is not Control target || !session.Layer.IsVisualAncestorOf(target)) return;
            // TextBox owns a precise caret request, including its internal scroll offset. Revealing the
            // whole editor afterward can hide that caret when the editor is taller than the modal body.
            if ((target as TextBox ?? target.FindAncestorOfType<TextBox>()) is { } editor)
            {
                RevealEditorFocus(session, target, editor);
                return;
            }
            long revision = _focusRevision;
            Dispatcher.UIThread.Post(() =>
            {
                if (revision == _focusRevision && IsCurrent(session) && CanFocus(target) &&
                    session.Layer.IsVisualAncestorOf(target) && ReferenceEquals(TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement(), target))
                    target.BringIntoView();
            }, DispatcherPriority.Loaded);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        bool layoutRevealQueued = false;
        session.Layer.LayoutUpdated += (_, _) =>
        {
            if (layoutRevealQueued || !IsCurrent(session)) return;
            var focused = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement() as TextBox;
            if (focused is null || !session.Layer.IsVisualAncestorOf(focused)) return;
            // A search field stays focused while the user scrolls the result/page below it.
            // Revealing it on every layout would pull that deliberate scroll back to the top.
            // l10n: technical (a style class of the field)
            if (focused.Classes.Contains("dialogSearch")) return;
            layoutRevealQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                layoutRevealQueued = false;
                if (IsCurrent(session) && ReferenceEquals(TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement(), focused))
                    RevealShortEditorInDialog(focused);
            }, DispatcherPriority.Background);
        };
        session.Layer.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && IsCurrent(session))
            {
                e.Handled = true;
                _escapeClosing = new(e);
                session.OnImplicitDismiss();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble);
        session.Layer.PointerPressed += (sender, e) =>
        {
            if (ReferenceEquals(e.Source, session.Layer) && IsCurrent(session)) OnModalPointerPressed(sender, e);
        };
        if (card is DialogCard dialogCard)
            dialogCard.CloseRequested += () =>
            {
                if (IsCurrent(session)) session.OnImplicitDismiss();
            };
        if (behavior?.OnImplicitDismiss is not null && card.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Name == "DialogCloseButton") is { } closeButton)
        {
            AutomationProperties.SetHelpText(closeButton, MainWindowMsg.CloseMayNeedReview);
            ToolTip.SetTip(closeButton, ControlsMsg.CloseDialogTip());
        }
        if (_sessions.Count > 0) _sessions[^1].Layer.IsEnabled = false;
        host.Children.Add(session.Layer);
        host.IsVisible = true;
        _open++;
        _sessions.Add(session);
        UpdateOperationsRegion();
        // A headless or partially themed host can have no backdrop brush. Keep the
        // modal layer in the pointer hit tree after styles have had a layout pass.
        Dispatcher.UIThread.Post(() =>
        {
            if (_sessions.Contains(session) && session.Layer.Background is null)
                session.Layer.Background = Brushes.Transparent;
            if (_sessions.Contains(session) && card is Border border && border.Background is null)
                border.Background = Brushes.Transparent;
        }, DispatcherPriority.Loaded);
        if (card is DialogCard announced)
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent(session)) announced.AnnounceOpened();
            }, DispatcherPriority.Background);
        long revision = ++_focusRevision;
        // A list takes focus through its selected item, so its arrow keys work at once.
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _focusRevision || !IsCurrent(session)) return;
            var current = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement();
            // Preserve a choice inside the dialog; focus left behind on the invoking
            // command field or panel must not continue to own a visible modal.
            if (current is Visual visual && session.Layer.IsVisualAncestorOf(visual)) return;
            var target = CanFocus(session.InitialFocus) ? session.InitialFocus : card;
            if (CanFocus(target)) Controls.ListKeys.Focus(target);
        }, DispatcherPriority.Input);
        return session;
    }

    private void RevealEditorFocus(Session session, Control focusTarget, TextBox editor)
    {
        long revision = _focusRevision;
        bool OwnsFocus() => revision == _focusRevision && IsCurrent(session) && CanFocus(editor) &&
            session.Layer.IsVisualAncestorOf(editor) && ReferenceEquals(TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement(), focusTarget);
        // Refocusing an unchanged caret does not necessarily cause a native caret-change notification.
        // Reveal it inside the editor first, then reveal that precise rectangle in the enclosing modal.
        // Loaded runs after pending layout; neither callback forces synchronous layout or steals focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsFocus() || !editor.IsArrangeValid) return;
            if (editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter) return;
            presenter.BringIntoView(presenter.TextLayout.HitTestTextPosition(editor.CaretIndex));
            Dispatcher.UIThread.Post(() =>
            {
                if (!OwnsFocus() || !editor.IsArrangeValid || !presenter.IsArrangeValid) return;
                var caret = presenter.TextLayout.HitTestTextPosition(editor.CaretIndex);
                if (presenter.TranslatePoint(caret.TopLeft, editor) is not { } position) return;
                editor.BringIntoView(new Rect(position, new Size(Math.Max(1, caret.Width), Math.Max(1, caret.Height))));
                RevealShortEditorInDialog(editor);
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }

    private static void RevealShortEditorInDialog(TextBox editor)
    {
        // A native text presenter may consume the caret request inside its own
        // viewport. Later validation text can also move the editor after focus.
        var body = editor.GetVisualAncestors().OfType<ScrollViewer>()
            .FirstOrDefault(view => view.Name == "DialogBodyScroll");
        if (body is not null) DialogLayout.RevealVertically(body, editor);
    }

    private bool IsCurrent(Session? session) => session is not null && _sessions.Count > 0 && ReferenceEquals(_sessions[^1], session);

    private static bool CanFocus(IInputElement? target) => target is Control control && control.IsEffectivelyVisible &&
        control.IsEffectivelyEnabled && TopLevel.GetTopLevel(control) is not null;

    private void Close(Session s)
    {
        bool wasCurrent = IsCurrent(s);
        if (!_sessions.Remove(s)) return;
        host.Children.Remove(s.Layer);
        UpdateOperationsRegion();
        _open = Math.Max(0, _open - 1);
        host.IsVisible = host.Children.Count > 0;
        long revision = ++_focusRevision;
        var remaining = _sessions.LastOrDefault();
        if (remaining is not null) remaining.Layer.IsEnabled = true;
        if (!wasCurrent) return;
        var focusAtClose = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _focusRevision || !ReferenceEquals(_sessions.LastOrDefault(), remaining)) return;
            var current = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement();
            if (current is not null && !ReferenceEquals(current, focusAtClose)) return;
            IInputElement? restore = s.PreviousFocus;
            if (remaining is not null)
            {
                if (restore is not Visual visual || !remaining.Layer.IsVisualAncestorOf(visual) || !CanFocus(restore))
                    restore = remaining.InitialFocus;
            }
            else
            {
                if (s.OperationReturnFocus is { } locate) restore = locate();
                if (!CanFocus(restore)) restore = fallbackFocus();
            }
            if (CanFocus(restore))
            {
                if (restore is Control control) Controls.ListKeys.Focus(control);
                else restore?.Focus();
                if (announceRestoredRow is not null &&
                    remaining is null && restore is FileListControl list &&
                    TopLevel.GetTopLevel(host) is Window window)
                {
                    // Speak the current row after the modal's AX subtree retires.
                    // A second focus event for the same VoiceOver cursor does not
                    // speak the filename, even though the AX focus is correct.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (revision == _focusRevision && !IsOpen && list.IsFocused &&
                            ReferenceEquals(window.FocusManager?.GetFocusedElement(), list))
                            announceRestoredRow(list);
                    }, DispatcherPriority.Background);
                }
            }
        }, DispatcherPriority.Input);
    }

    private static DialogCard Card(string title, Control body, Control? buttons, double maxWidth = 560,
        Control? pinnedReview = null) => new DialogCard(title, body, buttons, maxWidth, pinnedReview);

    private static WrapPanel ButtonRow(params Button[] buttons)
    {
        var row = DialogLayout.Actions(buttons);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var button in buttons) button.ContentTemplate ??= DialogLayout.WrappingText;
        row.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Source is not Button current) return;
            int step = e.Key switch
            {
                Key.Left or Key.Up => -1,
                Key.Right or Key.Down => 1,
                _ => 0,
            };
            int index = Array.IndexOf(buttons, current);
            if (step == 0 || index < 0) return;
            // Keep the action order even when the footer wraps onto more than one line.
            for (int offset = 1; offset < buttons.Length; offset++)
            {
                var next = buttons[(index + step * offset + buttons.Length) % buttons.Length];
                if (!next.Focusable || !CanFocus(next) || !next.Focus(NavigationMethod.Directional)) continue;
                e.Handled = true;
                break;
            }
        };
        return row;
    }

    public Task<PromptResult?> PromptAsync(PromptOptions o)
    {
        var tcs = new TaskCompletionSource<PromptResult?>();
        var box = new TextBox { Text = o.Text, AcceptsReturn = false };
        Avalonia.Automation.AutomationProperties.SetName(box, string.IsNullOrEmpty(o.Message) ? o.Title : o.Message);
        var error = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        // Spoken as it appears, and part of the field's description while shown, as the panel filter's message is.
        Avalonia.Automation.AutomationProperties.SetLiveSetting(error, Avalonia.Automation.AutomationLiveSetting.Assertive);
        var check = o.CheckboxText is null ? null : new CheckBox { Content = o.CheckboxText, IsChecked = o.CheckboxValue };
        var preview = o.Preview is null ? null : new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted", "small" } };
        Session? session = null;
        var ok = new Button { Content = o.ConfirmText, Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = DialogContractsMsg.Cancel };
        var body = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrEmpty(o.Message)) body.Children.Add(new TextBlock { Text = o.Message, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(box);
        if (o.BrowseForFolder)
        {
            var browse = new Button { Content = MainWindowMsg.BrowseFolders };
            AutomationProperties.SetHelpText(browse, MainWindowMsg.BrowseFoldersHelp);
            browse.Click += async (_, _) =>
            {
                if (!IsCurrent(session) || TopLevel.GetTopLevel(host) is not { } top) return;
                IStorageFolder? start = null;
                try
                {
                    if (Path.IsPathFullyQualified(box.Text ?? string.Empty))
                        start = await top.StorageProvider.TryGetFolderFromPathAsync(box.Text!);
                    var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        Title = MainWindowMsg.ChooseExtractionTitle,
                        AllowMultiple = false,
                        SuggestedStartLocation = start,
                    });
                    try
                    {
                        if (IsCurrent(session) && picked.FirstOrDefault()?.TryGetLocalPath() is { } path)
                        {
                            box.Text = path;
                            box.Focus();
                            box.SelectAll();
                        }
                    }
                    finally { foreach (var folder in picked) folder.Dispose(); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    error.Text = MainWindowMsg.FolderPickerNotOpened(ErrorText.ForPeople(ex));
                    error.IsVisible = true;
                }
                finally { start?.Dispose(); }
            };
            body.Children.Add(browse);
        }
        body.Children.Add(error);
        if (check is not null) body.Children.Add(check);
        if (preview is not null) body.Children.Add(preview);
        string hint = Fmt.Parts(o.Hint is { } own ? LocalizedText.Rendered(own) : null, o.History is { Count: > 0 } ? MainWindowMsg.ValueHistoryHintText : null);
        if (hint.Length > 0) body.Children.Add(new TextBlock { Text = hint, Classes = { "muted", "small" } });
        bool held = false; // the box has held text: emptying it is worth a word
        void Validate()
        {
            var text = box.Text ?? string.Empty;
            var msg = o.Validate?.Invoke(text);
            // An empty box nobody has typed in yet is the first step, not a mistake: the button waits without a scolding.
            held |= text.Length > 0;
            bool quiet = !held;
            error.Text = msg ?? string.Empty;
            error.IsVisible = msg is not null && !quiet;
            Avalonia.Automation.AutomationProperties.SetHelpText(box, error.IsVisible ? msg : null);
            ok.IsEnabled = msg is null;
            if (preview is not null) preview.Text = o.Preview?.Invoke(text, check?.IsChecked == true) ?? string.Empty;
        }
        void Finish(PromptResult? r)
        {
            if (tcs.Task.IsCompleted) return;
            Close(session!);
            tcs.TrySetResult(r);
        }
        box.TextChanged += (_, _) => Validate();
        if (check is not null) check.IsCheckedChanged += (_, _) => Validate();
        int historyIndex = -1;
        box.KeyDown += (_, e) =>
        {
            if (o.History is not { Count: > 0 } h) return;
            if (e.Key == Key.Up && historyIndex < h.Count - 1) historyIndex++;
            else if (e.Key == Key.Down && historyIndex > 0) historyIndex--;
            else return;
            box.Text = h[historyIndex];
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !IsCurrent(session)) return;
            e.Handled = true;
            if (ok.IsEnabled)
            {
                Finish(new PromptResult(box.Text ?? string.Empty, check?.IsChecked == true));
                return;
            }
            // Enter on a rejected value keeps the dialog and says why, also before anything was typed.
            bool shown = error.IsVisible;
            held = true;
            Validate();
            if (shown) Controls.LiveRegions.Repeat(error);
        };
        ok.Click += (_, _) => Finish(new PromptResult(box.Text ?? string.Empty, check?.IsChecked == true));
        cancel.Click += (_, _) => Finish(null);
        Validate();
        session = Show(Card(o.Title, body, ButtonRow(cancel, ok)), box, top: true, () => Finish(null));
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsCurrent(session) || !box.IsFocused) return;
            var t = box.Text ?? string.Empty;
            if (o.SelectStem)
            {
                int dot = t.LastIndexOf('.');
                box.SelectionStart = 0;
                box.SelectionEnd = dot > 0 ? dot : t.Length;
            }
            else
            {
                box.SelectAll();
            }
        }, DispatcherPriority.Input);
        return tcs.Task;
    }

    public Task<bool> ConfirmAsync([DisplayText] string title, [DisplayText] string message, string? confirmText = null, bool danger = false, string? cancelText = null) =>
        ConfirmAsync(title, LocalizedText.Rendered(message), confirmText, danger, cancelText);

    public Task<bool> ConfirmAsync(string title, LocalizedText message, string? confirmText = null, bool danger = false, string? cancelText = null) =>
        ConfirmCoreAsync(title, message, confirmText ?? DialogContractsMsg.Ok, danger, cancelText ?? DialogContractsMsg.Cancel, CancellationToken.None);

    public Task<bool> ConfirmReviewAsync(string title, LocalizedText message, IReadOnlyList<OverlayLine> keyPoints,
        string? confirmText = null, bool danger = false, string? cancelText = null) =>
        ConfirmCoreAsync(title, message, confirmText ?? DialogContractsMsg.Ok, danger, cancelText ?? DialogContractsMsg.Cancel, CancellationToken.None,
            keyPoints, InterruptedMsg.KeyPoints, InterruptedMsg.FullDetails);

    /// <summary>Closes only this confirmation when its owning review is stopped.</summary>
    /// <param name="collapseDetails">The complete text opens with a button, whose words take the place of its heading.</param>
    public Task<bool> ConfirmWithCancellationAsync(string title, LocalizedText message, string confirmText, bool danger,
        CancellationToken cancellationToken, IReadOnlyList<OverlayLine>? highlights = null,
        string? summaryHeading = null, string? detailsHeading = null,
        bool collapseDetails = false, IReadOnlyList<LocalizedText>? warnings = null) =>
        ConfirmCoreAsync(title, message, confirmText, danger, DialogContractsMsg.Cancel, cancellationToken, highlights,
            summaryHeading, detailsHeading, collapseDetails, warnings);

    private async Task<bool> ConfirmCoreAsync(string title, LocalizedText message, string confirmText, bool danger,
        string cancelText, CancellationToken cancellationToken, IReadOnlyList<OverlayLine>? highlights = null,
        string? summaryHeading = null, string? detailsHeading = null,
        bool collapseDetails = false, IReadOnlyList<LocalizedText>? warnings = null)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        var shown = ShownText.Of(message);
        var tcs = new TaskCompletionSource<bool>();
        var ok = new Button { Content = confirmText, IsDefault = !danger, Classes = { danger ? "danger" : "primary" } };
        var cancel = new Button { Content = cancelText, IsCancel = true, IsDefault = danger };
        if (highlights is { Count: > 0 })
        {
            // The initial keyboard choice receives focus before NVDA reads
            // the dialog body. Announce the concise key points there, while
            // leaving full paths and the complete review in the visible body.
            var spokenPoints = highlights.Take(3).Select(line => line.Text).Where(line => line.ToString().Length <= 180).ToArray();
            if (spokenPoints.Length > 0)
                AutomationProperties.SetHelpText(danger ? cancel : ok, MainWindowMsg.KeyPointsSpoken(Fmt.Clauses(spokenPoints)));
        }
        // As for an alert: a screen reader reads the focused button, not the message beside it (NVDA and VoiceOver said
        // only "Discard changes? dialog, Discard button"), so the button that starts focused carries the message.
        else if (!shown.IsBlank)
            AutomationProperties.SetHelpText(danger ? cancel : ok, SpokenMessage(shown.Text));
        var text = highlights is { Count: > 0 }
            ? HighlightedReviewBody(highlights, shown, summaryHeading ?? MainWindowMsg.KeyChoices, detailsHeading ?? MainWindowMsg.FullReview, collapseDetails, warnings)
            : MessageBody(shown);
        Session? session = null;
        void Finish(bool r)
        {
            if (tcs.Task.IsCompleted) return;
            Close(session!);
            tcs.TrySetResult(r);
        }
        ok.Click += (_, _) => Finish(true);
        cancel.Click += (_, _) => Finish(false);
        var card = Card(title, text, ButtonRow(cancel, ok), 680);
        if (highlights is { Count: > 0 } || shown.Text.Length > 600)
            card.EnableResizing(host);
        card.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.Source is not Button && IsCurrent(session))
            {
                e.Handled = true;
                Finish(!danger);
            }
        };
        session = Show(card, danger ? cancel : ok, top: false, () => Finish(false));
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => Finish(false), DispatcherPriority.Input));
        return await tcs.Task;
    }

    /// <summary>A message as one spoken line, bounded: screen readers read a focused button's description whole.</summary>
    internal static string SpokenMessage(string message)
    {
        const int Limit = 600;
        string text = string.Join(" ", message.Split(['\r', '\n']).Select(line => line.Trim()).Where(line => line.Length > 0));
        if (text.Length <= Limit) return text;
        int cut = Limit - 1;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut].TrimEnd() + "…";
    }

    /// <summary>
    /// A message as selectable text, a block per line, with space where a blank line separated paragraphs: a line
    /// break inside one wrapped text makes Avalonia's text layout (headless, at least) add empty lines without end.
    /// </summary>
    private static Control MessageBody(ShownText message)
    {
        var lines = message.Lines();
        if (lines.Count == 1) return ReviewLine(message);
        var body = new StackPanel();
        bool paragraph = false;
        foreach (var line in lines)
        {
            if (line.IsBlank)
            {
                paragraph = body.Children.Count > 0;
                continue;
            }
            var block = ReviewLine(line);
            block.Margin = new Thickness(0, paragraph ? 10 : 0, 0, 0);
            body.Children.Add(block);
            paragraph = false;
        }
        return body;
    }

    private static Control HighlightedReviewBody(IReadOnlyList<OverlayLine> highlights, ShownText message,
        [DisplayText] string summaryHeading, [DisplayText] string detailsHeading, bool collapseDetails, IReadOnlyList<LocalizedText>? warnings)
    {
        var summary = new StackPanel { Spacing = 8 };
        summary.Children.Add(new TextBlock
        {
            Text = summaryHeading, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        // Keep the complete wording selectable, but give the decision and its
        // consequences a visual hierarchy instead of another paragraph of text.
        for (int index = 0; index < highlights.Count; index++)
        {
            var line = ReviewLine(highlights[index]);
            if (index == 0)
            {
                line.Classes.Add("reviewPrimaryAction");
                summary.Children.Add(new Border { Classes = { "reviewActionCard" }, Child = line });
            }
            else
            {
                line.Classes.Add(highlights[index].Kind == OverlayLineKind.ExistingItems ? "reviewDecision" : "reviewFact");
                summary.Children.Add(line);
            }
        }
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new Border { Classes = { "reviewHighlights" }, Child = summary });
        if (warnings is { Count: > 0 })
        {
            var effects = new StackPanel { Spacing = 4 };
            effects.Children.Add(new TextBlock { Text = OperationDialogsMsg.ImportantEffects, FontWeight = FontWeight.SemiBold });
            foreach (var warning in warnings)
                effects.Children.Add(ReviewLine(Fmt.Bullets([warning])));
            body.Children.Add(new Border { Classes = { "reviewWarnings" }, Child = effects });
        }
        var detail = ReviewDetailBody(message);
        if (collapseDetails)
        {
            detail.IsVisible = false;
            var toggle = new ToggleButton { Name = "ReviewDetailsToggle" };
            void DescribeToggle()
            {
                toggle.Content = detail.IsVisible ? MainWindowMsg.HideFullReview : MainWindowMsg.ShowFullReview;
                AutomationProperties.SetHelpText(toggle, detail.IsVisible ? MainWindowMsg.HideFullReviewHelp : MainWindowMsg.ShowFullReviewHelp);
            }
            DescribeToggle();
            toggle.IsCheckedChanged += (_, _) =>
            {
                detail.IsVisible = toggle.IsChecked == true;
                DescribeToggle();
            };
            body.Children.Add(toggle);
        }
        else body.Children.Add(new TextBlock
        {
            Text = detailsHeading, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(detail);
        return body;
    }

    private static Control ReviewDetailBody(ShownText message)
    {
        var body = new StackPanel { Spacing = 8 };
        // The original review is still present verbatim and in order. Paragraph
        // boundaries become visible groups; their heading remains selectable.
        StackPanel? section = null;
        foreach (var part in message.Lines())
        {
            if (part.IsEmpty)
            {
                section = null;
                continue;
            }
            var line = ReviewLine(part);
            if (section is null)
            {
                body.Children.Add(new Border { Classes = { "reviewDetailSection" }, Child = section = new StackPanel { Spacing = 4 } });
                if (part.IsHeading) line.Classes.Add("reviewDetailHeading");
            }
            section.Children.Add(line);
        }
        return body;
    }

    internal static SelectableTextBlock ReviewLine(OverlayLine line) => ReviewLine(ShownText.Of(line.Text), line.Kind);

    private static SelectableTextBlock ReviewLine(ShownText line, OverlayLineKind kind = OverlayLineKind.Plain)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        // Inlines retain one selectable line and its original accessibility
        // wording. Only display spans are styled; the review text is untouched.
        var parts = line.Emphasized(kind);
        if (parts.All(part => part.Emphasis == LineEmphasis.None))
        {
            block.Text = line.Text;
            return block;
        }
        block.Inlines = new InlineCollection();
        foreach (var (text, emphasis) in parts)
        {
            var run = new Run(text)
            {
                FontWeight = emphasis switch
                {
                    LineEmphasis.Name => FontWeight.Bold,
                    LineEmphasis.Folder or LineEmphasis.Label => FontWeight.SemiBold,
                    _ => FontWeight.Normal,
                },
            };
            // The link color as the line's style says (ReviewText): on a list's chosen row (Undo's actions) the row's text color.
            if (emphasis is LineEmphasis.Name or LineEmphasis.Folder)
                run.Bind(Run.ForegroundProperty, block.GetObservable(ReviewText.PathForegroundProperty,
                    brush => brush is null ? BindingValue<IBrush?>.Unset : new BindingValue<IBrush?>(brush)));
            block.Inlines.Add(run);
        }
        return block;
    }

    public Task AlertAsync([DisplayText] string title, [DisplayText] string message) => AlertAsync(title, LocalizedText.Rendered(message));

    public Task AlertAsync(string title, LocalizedText message)
    {
        var shown = ShownText.Of(message);
        var tcs = new TaskCompletionSource();
        var ok = new Button { Content = DialogsMsg.Ok, IsDefault = true, Classes = { "primary" } };
        // Focus starts on OK, and a screen reader reads that button, not the message beside it: NVDA said only
        // "Authorized inspection unavailable dialog, OK button". The message is the alert, so OK carries it.
        Avalonia.Automation.AutomationProperties.SetHelpText(ok, SpokenMessage(shown.Text));
        Session? session = null;
        void Finish()
        {
            if (tcs.Task.IsCompleted) return;
            Close(session!);
            tcs.TrySetResult();
        }
        ok.Click += (_, _) => Finish();
        var card = Card(title, MessageBody(shown), ButtonRow(ok), 680);
        if (shown.Text.Length > 600) card.EnableResizing(host);
        session = Show(card, ok, top: false, Finish);
        return tcs.Task;
    }

    public Task<object?> ShowCustomAsync(string title, Control content, IReadOnlyList<DialogButton> buttons, Control? initialFocus = null,
        Func<bool>? canConfirm = null, DialogCloser? closer = null, bool resizable = false,
        Control? pinnedReview = null, DialogBehavior? behavior = null)
    {
        var tcs = new TaskCompletionSource<object?>();
        Session? session = null;
        DialogCard? shownCard = null;
        DispatcherTimer? requery = null;
        var presentationSubscriptions = new List<(DialogButtonPresentation Source, Action Changed)>();
        bool presentationClosed = false;
        bool running = false;
        bool hasAsyncAction = buttons.Any(button => button.InvokeAsync is not null);
        Action? requeryButtons = null;
        Action? refreshClose = null;
        Action<object?>? closerActivation = null;
        Action? closerRequery = null;
        void RetirePresentation()
        {
            presentationClosed = true;
            requery?.Stop();
            if (closerActivation is not null) closer?.Detach(closerActivation);
            if (closerRequery is not null) closer?.DetachRequery(closerRequery);
            foreach (var (source, changed) in presentationSubscriptions) source.Changed -= changed;
            presentationSubscriptions.Clear();
        }
        void Finish(object? r)
        {
            if (tcs.Task.IsCompleted) return;
            RetirePresentation();
            Close(session!);
            tcs.TrySetResult(r);
        }
        async void Activate(DialogButton button, Func<bool>? available)
        {
            if (!IsCurrent(session) || presentationClosed || running || available?.Invoke() == false || button.Validate?.Invoke() == false) return;
            if (button.InvokeAsync is not { } action) { Finish(button.Result); return; }

            running = true;
            var invoker = TopLevel.GetTopLevel(host)?.FocusManager?.GetFocusedElement() as Control;
            SetActionPresentation();
            // The invoking button is unavailable while its action runs, so focus fell to the window: NVDA then named
            // nothing after "Apply with authorization", and Tab started outside the dialog. The dialog keeps focus
            // instead; Enter there waits for the action, and Tab still reaches its controls and Close.
            if (invoker is { IsEffectivelyEnabled: false } && shownCard is { } dialogCard && dialogCard.IsVisualAncestorOf(invoker) && IsCurrent(session))
                dialogCard.Focus();
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsCurrent(session)) await AlertAsync(MainWindowMsg.ActionNotFinished, ErrorText.ForPeople(error));
            }
            finally
            {
                running = false;
                if (!presentationClosed) SetActionPresentation();
            }
        }

        void SetActionPresentation()
        {
            requeryButtons?.Invoke();
            refreshClose?.Invoke();
            if (session is null) return;
            session.KeepOperationsUsable = behavior?.KeepOperationsUsable == true || running && behavior?.KeepOperationsUsableDuringAction == true;
            UpdateOperationsRegion();
        }

        try
        {
            var gated = new List<(Button Button, Func<bool>? Available)>();
            var activate = new List<(DialogButton Definition, Func<bool>? Available)>();
            DialogButton? confirm = null;
            Func<bool>? confirmAvailable = null;
            var btns = buttons.Select(b =>
            {
                // The explicit Enter handlers own asynchronous activation, including options and lists.
                var btn = new Button { Content = b.Text, IsDefault = b.IsDefault && b.InvokeAsync is null, IsCancel = b.IsCancel };
                if (b.TextDirection is { } direction) btn.FlowDirection = direction;
                if (!string.IsNullOrWhiteSpace(b.HelpText))
                    AutomationProperties.SetHelpText(btn, b.HelpText);
                if (b.IsDanger) btn.Classes.Add("danger");
                else if (b.IsDefault) btn.Classes.Add("primary");
                var available = b.IsDefault && canConfirm is not null
                    ? b.IsAvailable is { } own ? () => own() && canConfirm() : canConfirm
                    : b.IsAvailable;
                if (available is not null || hasAsyncAction) gated.Add((btn, available));
                activate.Add((b, available));
                if (b.Presentation is { } presentation)
                {
                    void ApplyPresentation()
                    {
                        if (presentationClosed) return;
                        var snapshot = presentation.Snapshot;
                        btn.Content = snapshot.Text;
                        AutomationProperties.SetName(btn, snapshot.AccessibleName ?? snapshot.Text);
                        AutomationProperties.SetHelpText(btn, snapshot.HelpText ?? b.HelpText ?? string.Empty);
                        // Text and eligibility must describe the same action, including an immediate Enter.
                        btn.IsEnabled = !running && available?.Invoke() != false;
                        requeryButtons?.Invoke();
                    }
                    void Changed()
                    {
                        if (Dispatcher.UIThread.CheckAccess()) ApplyPresentation();
                        else Dispatcher.UIThread.Post(ApplyPresentation);
                    }
                    presentation.Changed += Changed;
                    presentationSubscriptions.Add((presentation, Changed));
                    ApplyPresentation();
                }
                if (b.IsDefault && confirm is null) (confirm, confirmAvailable) = (b, available);
                btn.Click += (_, _) => Activate(b, available);
                return btn;
            }).ToArray();
            // Buttons show whether they would do anything (the predicates are cheap and side-effect free).
            if (gated.Count > 0)
            {
                requeryButtons = () => { foreach (var (button, available) in gated) button.IsEnabled = !running && available?.Invoke() != false; };
                requeryButtons();
                requery = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                requery.Tick += (_, _) => requeryButtons?.Invoke();
                requery.Start();
            }
            var card = Card(title, content, ButtonRow(btns), 760, pinnedReview);
            shownCard = card;
            if (resizable && behavior?.SizeKey is { } sizeKey && Sizes is { } sizes)
                card.EnableResizing(host, behavior.PreferredSize, sizes.Find(sizeKey), size => sizes.Remember(sizeKey, size));
            else if (resizable) card.EnableResizing(host, behavior?.PreferredSize);
            // Enter confirms as soon as the dialog would: whether the default button may act is asked when Enter is pressed,
            // not only when the 200 ms re-check last enabled it, so Enter right after typing is not lost. A button or a
            // multi-line box that used Enter keeps it; a focused list item takes Enter for itself, and in a dialog Enter
            // there still confirms (unless the content acted on it already and so ended the dialog).
            card.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || tcs.Task.IsCompleted || !IsCurrent(session) || e.Source is not Visual source) return;
                bool inListItem = source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item && card.IsVisualAncestorOf(item);
                if (inListItem && behavior?.ConfirmOnListItemEnter == false || e.Handled && !inListItem || confirm is null) return;
                if (!running && confirmAvailable?.Invoke() == false) return;
                e.Handled = true;
                Activate(confirm, confirmAvailable);
            }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            // Enter on a check box or an option confirms, as in Windows dialogs (Space toggles it): Avalonia would click it.
            card.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || tcs.Task.IsCompleted || !IsCurrent(session) || e.Source is not (CheckBox or RadioButton)) return;
                e.Handled = true;
                if (behavior?.ConfirmOnOptionEnter != false && confirm is not null) Activate(confirm, confirmAvailable);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            var cancel = buttons.FirstOrDefault(b => b.IsCancel);
            var defaultIndex = activate.FindIndex(entry => entry.Definition.IsDefault);
            var presentation = behavior?.ClosePresentation;
            if (hasAsyncAction)
            {
                var chosen = behavior ?? new DialogBehavior();
                behavior = chosen with { OnImplicitDismiss = () =>
                {
                    if (running || chosen.OnImplicitDismiss is null) Finish(cancel?.Result);
                    else chosen.OnImplicitDismiss();
                } };
            }
            session = Show(card, initialFocus ?? (defaultIndex >= 0 ? btns[defaultIndex] : null), top: false, () => Finish(cancel?.Result), behavior);
            if (hasAsyncAction || presentation is not null)
            {
                var close = card.CloseButton;
                string ordinaryName = AutomationProperties.GetName(close) ?? ControlsMsg.CloseDialog;
                string ordinaryHelp = AutomationProperties.GetHelpText(close) ?? string.Empty;
                refreshClose = () =>
                {
                    if (presentationClosed) return;
                    var snapshot = running ? new DialogButtonSnapshot(MainWindowMsg.CloseAndDetach, HelpText: MainWindowMsg.CloseAndDetachHelp)
                        : presentation?.Snapshot;
                    AutomationProperties.SetName(close, snapshot?.AccessibleName ?? snapshot?.Text ?? ordinaryName);
                    AutomationProperties.SetHelpText(close, snapshot?.HelpText ?? ordinaryHelp);
                    ToolTip.SetTip(close, MainWindowMsg.CloseActionTip(LocalizedText.Rendered(snapshot?.Text ?? ordinaryName)));
                };
                if (presentation is not null)
                {
                    void Changed()
                    {
                        if (Dispatcher.UIThread.CheckAccess()) refreshClose?.Invoke();
                        else Dispatcher.UIThread.Post(() => refreshClose?.Invoke());
                    }
                    presentation.Changed += Changed;
                    presentationSubscriptions.Add((presentation, Changed));
                }
                refreshClose();
            }
            closerActivation = hasAsyncAction ? result =>
            {
                if (running || !IsCurrent(session)) return;
                var action = activate.FirstOrDefault(entry => Equals(entry.Definition.Result, result));
                if (action.Definition?.InvokeAsync is not null) Activate(action.Definition, action.Available);
                else Finish(result);
            } : Finish;
            closer?.Attach(closerActivation);
            // The content can have the buttons checked at once when what they depend on changes (I529).
            closerRequery = () =>
            {
                if (Dispatcher.UIThread.CheckAccess()) { if (!presentationClosed) requeryButtons?.Invoke(); }
                else Dispatcher.UIThread.Post(() => { if (!presentationClosed) requeryButtons?.Invoke(); });
            };
            closer?.AttachRequery(closerRequery);
            return tcs.Task;
        }
        catch { RetirePresentation(); throw; }
    }

    /// <summary>The order in which the language of the interface sorts names.</summary>
    private static StringComparer ByName => StringComparer.Create(Loc.Language.Culture, ignoreCase: true);

    public Task<KeyboardReferenceChoice?> KeyboardReferenceAsync(IReadOnlyList<KeyboardHelpEntry> commands, string? selectedId = null, bool remapOnly = false)
    {
        var tcs = new TaskCompletionSource<KeyboardReferenceChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = new TextBox { PlaceholderText = remapOnly ? MainWindowMsg.FindCommandToRemap : MainWindowMsg.SearchCommands, MinWidth = 220 };
        Avalonia.Automation.AutomationProperties.SetName(search, MainWindowMsg.SearchKeyboardName);
        // The first entry shows every command, the others one group each, in the order of their shown names.
        var groups = commands.Select(c => c.Category).Distinct().OrderBy(group => group.DisplayName().ToString(), ByName).ToArray();
        var category = new ComboBox { ItemsSource = new[] { MainWindowMsg.AllCategories }.Concat(groups.Select(group => group.DisplayName().ToString())).ToArray(), SelectedIndex = 0, MinWidth = 130, Margin = new Thickness(8, 0, 0, 0) };
        Avalonia.Automation.AutomationProperties.SetName(category, MainWindowMsg.CommandCategoryName);
        var list = new ListBox
        {
            MinHeight = 180,
            MaxHeight = 390,
            Classes = { "choices" },
            ItemTemplate = new FuncDataTemplate<KeyboardHelpEntry>((item, _) =>
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2) };
                var left = new StackPanel();
                left.Children.Add(new TextBlock { Text = item?.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                left.Children.Add(new TextBlock { Text = item is null ? null : Fmt.Parts(item.Category.DisplayName(),
                    item.ContextLabel is { } context ? LocalizedText.Rendered(context) : null, LocalizedText.Of(MessageArg.Code(item.Id)),
                    item.Enabled ? null : MainWindowMsg.CommandUnavailableText), Classes = { "muted", "small" }, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(left);
                var keys = new TextBlock { Text = item?.GestureText ?? DialogContractsMsg.Unbound, Classes = { "muted" }, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(keys, 1);
                row.Children.Add(keys);
                return row;
            }),
        };
        Avalonia.Automation.AutomationProperties.SetName(list, MainWindowMsg.CommandsListName);
        // Menus skip disabled commands in keyboard navigation, so this list is where a keyboard or screen reader user learns
        // why a command is unavailable: the reason is each such item's help text, not only the detail line below it.
        list.ContainerPrepared += (_, e) => Avalonia.Automation.AutomationProperties.SetHelpText(e.Container,
            e.Container.DataContext is KeyboardHelpEntry { Enabled: false } entry ? Unavailable(entry) : null);
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, MinHeight = 24 };
        var count = new TextBlock { Classes = { "muted", "small" } };
        var run = new Button { Content = MainWindowMsg.RunCommand, Classes = { "primary" }, IsDefault = !remapOnly, IsVisible = !remapOnly };
        var change = new Button { Content = remapOnly ? MainWindowMsg.NextSetShortcut : MainWindowMsg.ChangeShortcut };
        Avalonia.Controls.ToolTip.SetTip(change, MainWindowMsg.ChangeShortcutTip());
        var close = new Button { Content = DialogContractsMsg.Close, IsCancel = true };
        var filters = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        filters.Children.Add(search);
        Grid.SetColumn(category, 1);
        filters.Children.Add(category);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = remapOnly
                ? MainWindowMsg.RemapStep
                : MainWindowMsg.KeyboardNote(),
            FontWeight = remapOnly ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal,
            FontSize = remapOnly ? 17 : 14,
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(filters);
        body.Children.Add(count);
        body.Children.Add(list);
        body.Children.Add(detail);
        body.Children.Add(new TextBlock { Text = remapOnly
            ? MainWindowMsg.RemapNote() : MainWindowMsg.ReferenceNote(), Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap });
        Session? session = null;
        void Finish(KeyboardReferenceChoice? choice)
        {
            if (tcs.Task.IsCompleted) return;
            Close(session!);
            tcs.TrySetResult(choice);
        }
        void Accept()
        {
            if (remapOnly) { ChangeShortcut(); return; }
            if (list.SelectedItem is KeyboardHelpEntry { Enabled: true } selected) Finish(new KeyboardReferenceChoice(selected.Id, ChangeShortcut: false));
        }
        void ChangeShortcut()
        {
            if (list.SelectedItem is KeyboardHelpEntry selected) Finish(new KeyboardReferenceChoice(selected.Id, ChangeShortcut: true));
        }
        void Apply()
        {
            var keepId = (list.SelectedItem as KeyboardHelpEntry)?.Id ?? selectedId;
            var terms = (search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            CommandCategory? group = category.SelectedIndex > 0 ? groups[category.SelectedIndex - 1] : null;
            // l10n: same-process (search over shown text)
            var filtered = commands.Where(c =>
                (group is null || c.Category == group) &&
                terms.All(t => (c.Title + " " + c.Category.DisplayName() + " " + c.Gestures + " " + c.Id + " " + c.Description).Contains(t, StringComparison.CurrentCultureIgnoreCase)))
                .OrderBy(c => c.Category.DisplayName().ToString(), ByName).ThenBy(c => c.Title, ByName).ToArray();
            list.ItemsSource = filtered;
            list.SelectedItem = filtered.FirstOrDefault(c => c.Id == keepId) ?? filtered.FirstOrDefault();
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            count.Text = MainWindowMsg.CommandCount(filtered.Length, commands.Count);
            run.IsEnabled = list.SelectedItem is KeyboardHelpEntry { Enabled: true };
        }
        search.TextChanged += (_, _) => Apply();
        category.SelectionChanged += (_, _) => Apply();
        list.SelectionChanged += (_, _) =>
        {
            var item = list.SelectedItem as KeyboardHelpEntry;
            var editLauncher = !remapOnly && item?.Id == CommandIds.ChangeShortcut;
            change.Content = editLauncher ? MainWindowMsg.ChooseCommand : remapOnly ? MainWindowMsg.NextSetShortcut : MainWindowMsg.ChangeShortcut;
            Avalonia.Controls.ToolTip.SetTip(change, editLauncher
                ? MainWindowMsg.ChooseCommandTip
                : MainWindowMsg.ChangeShortcutTip());
            detail.Text = item is null ? MainWindowMsg.NoMatchingCommand : Fmt.Sentences(
                item.ContextLabel is { } context ? MainWindowMsg.ContextOfCommandText(LocalizedText.Rendered(context)) : null,
                item.DefaultGestures is { } keys ? MainWindowMsg.DefaultKeysOfCommandText(LocalizedText.Rendered(keys)) : null,
                !item.Enabled ? Unavailable(item) : LocalizedText.Rendered(string.IsNullOrWhiteSpace(item.Description) ? item.Title : item.Description));
            run.IsEnabled = item?.Enabled == true;
            change.IsEnabled = item is not null;
        };
        search.KeyDown += (_, e) =>
        {
            int n = (list.ItemsSource as KeyboardHelpEntry[])?.Length ?? 0;
            if (e.Key == Key.Enter) { e.Handled = true; Accept(); return; }
            if (e.Key == Key.F2) { e.Handled = true; ChangeShortcut(); return; }
            if (n == 0) return;
            int next = e.Key switch
            {
                Key.Down => Math.Min(n - 1, list.SelectedIndex + 1),
                Key.Up => Math.Max(0, list.SelectedIndex - 1),
                Key.PageDown => Math.Min(n - 1, list.SelectedIndex + 10),
                Key.PageUp => Math.Max(0, list.SelectedIndex - 10),
                _ => -1,
            };
            if (next < 0) return;
            list.SelectedIndex = next;
            list.ScrollIntoView(next);
            e.Handled = true;
        };
        Controls.ListKeys.OnKey(list, Key.Enter, _ =>
        {
            Accept();
            return true;
        });
        Controls.ListKeys.OnKey(list, Key.F2, _ =>
        {
            ChangeShortcut();
            return true;
        });
        list.DoubleTapped += (_, _) => Accept();
        run.Click += (_, _) => Accept();
        change.Click += (_, _) =>
        {
            if (!remapOnly && list.SelectedItem is KeyboardHelpEntry { Id: CommandIds.ChangeShortcut }) Accept();
            else ChangeShortcut();
        };
        close.Click += (_, _) => Finish(null);
        Apply();
        session = Show(Card(remapOnly ? MainWindowMsg.RemapTitle : MainWindowMsg.KeyboardTitle, body, ButtonRow(close, change, run), 840), search, top: false, () => Finish(null));
        return tcs.Task;
    }

    private static LocalizedText Unavailable(KeyboardHelpEntry command) => MainWindowMsg.UnavailableBecauseText(
        command.UnavailableReason is { } reason ? LocalizedText.Rendered(reason) : MainWindowMsg.NotAvailableHereText);

    public Task<ChoiceResult> ChooseAsync(ChoiceOptions o)
    {
        var tcs = new TaskCompletionSource<ChoiceResult>();
        var deleted = new List<int>();
        var pinToggled = new HashSet<int>();
        var all = o.Items.Select((item, index) => new ChoiceRow(item, index)).ToList();
        var filter = new TextBox { PlaceholderText = MainWindowMsg.ChooserFilter };
        Avalonia.Automation.AutomationProperties.SetName(filter, MainWindowMsg.ChooserFilterName(LocalizedText.Rendered(o.Title)));
        // Icon updates borrow realized controls; filtering must not keep retired rows and their bitmaps alive.
        var icons = new System.Runtime.CompilerServices.ConditionalWeakTable<Image, ChoiceRow>();
        var list = new ListBox
        {
            Classes = { "choices" },
            MaxHeight = 420,
            MinHeight = 60,
            ItemTemplate = new FuncDataTemplate<ChoiceRow>((row, _) =>
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                if (row?.Item.Icon is { } icon)
                {
                    var image = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Source = icon() };
                    icons.Add(image, row);
                    g.Children.Add(image);
                }
                var left = new StackPanel { Orientation = Orientation.Vertical };
                Grid.SetColumn(left, 1);
                left.Children.Add(new TextBlock
                {
                    Text = (row?.Pinned == true ? "📌 " : string.Empty) + row?.Item.Title,
                    FontWeight = row?.Item.IsHeader == true ? FontWeight.Bold : FontWeight.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (!string.IsNullOrEmpty(row?.Item.Detail))
                    left.Children.Add(new TextBlock { Text = row.Item.Detail, Classes = { "muted", "small" }, TextTrimming = TextTrimming.CharacterEllipsis });
                g.Children.Add(left);
                if (!string.IsNullOrEmpty(row?.Item.Gesture))
                {
                    var gesture = new TextBlock { Text = row.Item.Gesture, Classes = { "muted", "small" }, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(gesture, 2);
                    g.Children.Add(gesture);
                }
                return g;
            }),
        };
        Avalonia.Automation.AutomationProperties.SetName(list, o.Title);
        var hint = new TextBlock
        {
            Text = o.Hint ?? Fmt.Parts(MainWindowMsg.ChooserHintText(), o.AllowDelete ? MainWindowMsg.ChooserDeleteHintText() : null,
                o.AllowPin ? MainWindowMsg.ChooserPinHintText() : null),
            Classes = { "muted", "small" },
            TextWrapping = TextWrapping.Wrap,
        };
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(filter);
        body.Children.Add(list);
        body.Children.Add(hint);
        Session? session = null;
        List<ChoiceRow> current = all;

        void Apply()
        {
            var q = (filter.Text ?? string.Empty).Trim();
            if (o.Search is { } search) current = search(q).Where(m => !all[m.Index].Deleted).Select(m => all[m.Index].Titled(m.Title)).ToList();
            else if (q.Length == 0) current = all.Where(r => !r.Deleted).ToList();
            else
            {
                var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                current = all.Where(r => !r.Deleted && terms.All(t => r.Haystack.Contains(t, StringComparison.CurrentCultureIgnoreCase))).ToList();
                if (current.Count == 0) current = all.Where(r => !r.Deleted && IsSubsequence(q, r.Item.Title)).ToList();
            }
            list.ItemsSource = current;
            if (current.Count > 0)
            {
                int pre = q.Length == 0 ? current.FindIndex(r => r.Index == o.SelectedIndex) : 0;
                list.SelectedIndex = Math.Max(0, pre);
                list.ScrollIntoView(list.SelectedIndex);
            }
        }
        Action? iconsLoaded = null;
        if (o.Icons?.Native is { } native)
        {
            iconsLoaded = () =>
            {
                foreach (var (image, row) in icons) image.Source = row.Item.Icon?.Invoke();
            };
            native.IconsLoaded += iconsLoaded;
        }
        void Finish(ChoiceResult r)
        {
            if (tcs.Task.IsCompleted) return;
            if (iconsLoaded is not null) o.Icons!.Native!.IconsLoaded -= iconsLoaded;
            Close(session!);
            tcs.TrySetResult(r);
        }
        void Accept(bool alternate)
        {
            if (list.SelectedItem is ChoiceRow row && !row.Item.IsHeader) Finish(new ChoiceResult(row.Index, alternate, deleted) { PinToggled = [.. pinToggled] });
        }
        filter.TextChanged += (_, _) => Apply();
        // An accelerator typed into the empty filter chooses its item at once (a drive letter in the location menu).
        if (o.Accelerators is { Count: > 0 } accelerators)
            filter.AddHandler(InputElement.TextInputEvent, (_, e) =>
            {
                if (string.IsNullOrEmpty(filter.Text) && e.Text is { Length: 1 } typed && accelerators.TryGetValue(char.ToUpperInvariant(typed[0]), out int index))
                {
                    e.Handled = true;
                    Finish(new ChoiceResult(index, false, deleted) { PinToggled = [.. pinToggled] });
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Tunneling: the text box would otherwise take Ctrl+Delete (delete word) before the chooser sees it.
        filter.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            int count = current.Count;
            if (count == 0 && e.Key != Key.Escape) return;
            switch (e.Key)
            {
                case Key.Down: list.SelectedIndex = Math.Min(count - 1, list.SelectedIndex + 1); break;
                case Key.Up: list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1); break;
                case Key.PageDown: list.SelectedIndex = Math.Min(count - 1, list.SelectedIndex + 10); break;
                case Key.PageUp: list.SelectedIndex = Math.Max(0, list.SelectedIndex - 10); break;
                case Key.Enter: Accept((e.KeyModifiers & KeyModifiers.Shift) != 0); break;
                case Key.Insert when o.AllowPin:
                    if (list.SelectedItem is ChoiceRow pin && !pin.Item.IsHeader)
                    {
                        pin.Pinned = !pin.Pinned;
                        if (!pinToggled.Add(pin.Index)) pinToggled.Remove(pin.Index);
                        int keep = list.SelectedIndex;
                        Apply();
                        list.SelectedIndex = Math.Min(keep, current.Count - 1);
                    }
                    break;
                case Key.Delete when o.AllowDelete && (e.KeyModifiers & KeyModifiers.Control) != 0:
                    if (list.SelectedItem is ChoiceRow del)
                    {
                        del.Deleted = true;
                        deleted.Add(del.Index);
                        int keep = list.SelectedIndex;
                        Apply();
                        list.SelectedIndex = Math.Min(keep, current.Count - 1);
                    }
                    break;
                default: return;
            }
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        list.DoubleTapped += (_, _) => Accept(false);
        Controls.ListKeys.OnKey(list, Key.Enter, e =>
        {
            Accept((e.KeyModifiers & KeyModifiers.Shift) != 0);
            return true;
        });
        Apply();
        session = Show(Card(o.Title, body, null, 720), filter, top: true,
            () => Finish(new ChoiceResult(-1, false, deleted) { PinToggled = [.. pinToggled] }));
        return tcs.Task;
    }

    private static bool IsSubsequence(string query, string text)
    {
        int i = 0;
        foreach (var c in text)
        {
            if (i < query.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(query[i])) i++;
        }
        return i == query.Length;
    }

    private sealed class ChoiceRow(ChoiceItem item, int index)
    {
        public ChoiceItem Item { get; } = item;
        public int Index { get; } = index;
        public bool Deleted { get; set; }
        public bool Pinned { get; set; } = item.Pinned;
        // l10n: same-process (search over shown text)
        public string Haystack { get; } = item.Title + " " + item.Detail + " " + item.Gesture;

        /// <summary>The row with the title that a search gives it. A row of its own, because a list draws a row it has already as it was.</summary>
        public ChoiceRow Titled([DisplayText] string? title) => title is null ? this : new(Item with { Title = title }, Index) { Pinned = Pinned };

        // ListBoxItem's default native name uses the bound item's string value.
        // Keep the full choice and its explanation available to screen readers.
        public override string ToString() => TextDirection.StripIsolates(Fmt.List([.. Pinned ? [MainWindowMsg.PinnedEntryText] : Array.Empty<LocalizedText>(), LocalizedText.Rendered(Item.Title),
            .. string.IsNullOrWhiteSpace(Item.Detail) ? Array.Empty<LocalizedText>() : [LocalizedText.Rendered(Item.Detail)]], ListKind.Plain));
    }
}
