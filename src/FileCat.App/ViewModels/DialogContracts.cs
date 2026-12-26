using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed record PromptOptions([DisplayText] string Title, [DisplayText] string Message)
{
    public string Text { get; init; } = string.Empty;
    public Func<string, string?>? Validate { get; init; }
    public IReadOnlyList<string>? History { get; init; }
    /// <summary>Select the name without its extension (rename, create file).</summary>
    public bool SelectStem { get; init; }
    [DisplayText] public string ConfirmText { get; init; } = DialogContractsMsg.Ok;
    [DisplayText] public string? CheckboxText { get; init; }
    public bool CheckboxValue { get; init; }
    [DisplayText] public string? Hint { get; init; }
    /// <summary>Offer the platform folder picker beside the editable path.</summary>
    public bool BrowseForFolder { get; init; }
    /// <summary>Describe the result of the current text and checkbox choice.</summary>
    public Func<string, bool, string?>? Preview { get; init; }
}

public sealed record PromptResult(string Text, bool Checked);

public sealed record ChoiceItem([DisplayText] string Title, [DisplayText] string? Detail = null, [DisplayText] string? Gesture = null, object? Tag = null)
{
    public bool IsHeader { get; init; }
    public bool Pinned { get; init; }

    /// <summary>The item's icon, asked for again as icons finish loading (see <see cref="ChoiceOptions.Icons"/>).</summary>
    public Func<Avalonia.Media.IImage?>? Icon { get; init; }
}

/// <summary>What a chooser's own search has found.</summary>
/// <param name="Index">The item's index.</param>
/// <param name="Title">What the row says for this search, when it is not the item's title.</param>
public readonly record struct ChoiceMatch(int Index, [DisplayText] string? Title = null);

/// <param name="Index">Chosen item index, or -1 when canceled.</param>
/// <param name="Alternate">Shift+Enter: the alternate action (e.g. open in the target panel).</param>
/// <param name="Deleted">Items the user removed with Delete (history lists).</param>
public sealed record ChoiceResult(int Index, bool Alternate, IReadOnlyList<int> Deleted)
{
    public static ChoiceResult Canceled { get; } = new(-1, false, []);

    /// <summary>Items whose pinned state the user toggled with Insert (history lists).</summary>
    public IReadOnlyList<int> PinToggled { get; init; } = [];
}

public sealed record KeyboardHelpEntry(string Id, [DisplayText] string Title, CommandCategory Category, [DisplayText] string? Gestures, [DisplayText] string? Description,
    bool Enabled = true, [DisplayText] string? UnavailableReason = null, [DisplayText] string? ContextLabel = null, [DisplayText] string? DefaultGestures = null)
{
    /// <summary>What the keyboard reference shows on the row's right: its shortcut, or "Unbound".</summary>
    public string GestureText => string.IsNullOrEmpty(Gestures) ? DialogContractsMsg.Unbound : Gestures;

    // A list item's accessibility peer falls back to its item's ToString (I653, as I583 for command search): the row's
    // title and shortcut, as shown, never the record's fields.
    public override string ToString() => Title + ", " + GestureText;
}

/// <summary>What the keyboard reference was left with: a command to run, or one whose shortcut to change.</summary>
public sealed record KeyboardReferenceChoice(string CommandId, bool ChangeShortcut);

public sealed record ChoiceOptions([DisplayText] string Title, IReadOnlyList<ChoiceItem> Items)
{
    [DisplayText] public string? Hint { get; init; }
    public int SelectedIndex { get; init; }
    public bool AllowDelete { get; init; }
    /// <summary>Insert pins or unpins the selected item (history lists keep pinned items first and never trim them).</summary>
    public bool AllowPin { get; init; }
    public string? AlternateHint { get; init; }

    /// <summary>Where the items' icons come from: rows show platform icons as they finish loading.</summary>
    public Services.IconProvider? Icons { get; init; }

    /// <summary>
    /// The chooser's own search: the items matching the typed text, best first (the command palette ranks
    /// by synonyms and recent use). Without it, every typed word must appear in an item's title, detail, or shortcut.
    /// </summary>
    public Func<string, IReadOnlyList<ChoiceMatch>>? Search { get; init; }

    /// <summary>
    /// Keys that choose an item at once when typed into the empty filter (upper case; the location menu's drive letters).
    /// Typing anything else first filters as usual, and then these keys filter too.
    /// </summary>
    public IReadOnlyDictionary<char, int>? Accelerators { get; init; }
}

/// <summary>A button in a custom dialog; <see cref="Result"/> is returned when chosen.</summary>
public sealed record DialogButton(string Text, object Result, bool IsDefault = false, bool IsCancel = false, bool IsDanger = false)
{
    /// <summary>Optional live text and accessibility, changed together with availability on the UI thread.</summary>
    public DialogButtonPresentation? Presentation { get; init; }

    /// <summary>
    /// When set, the button is enabled only while this is true ("Go to" needs a result): cheap and side-effect free, it
    /// is re-evaluated while the dialog is open.
    /// </summary>
    public Func<bool>? IsAvailable { get; init; }

    /// <summary>Concise consequence announced when this choice receives screen-reader focus.</summary>
    public string? HelpText { get; init; }

    /// <summary>The direction of a text in another language than that of the windows.</summary>
    public Avalonia.Media.FlowDirection? TextDirection { get; init; }

    /// <summary>Runs only on an explicit activation. False keeps this dialog open so field validation can retain the draft and focus.</summary>
    public Func<bool>? Validate { get; init; }
    /// <summary>Runs an explicitly activated action and leaves the dialog open for its result.</summary>
    public Func<Task>? InvokeAsync { get; init; }
}

public sealed record DialogButtonSnapshot(string Text, string? AccessibleName = null, string? HelpText = null);

/// <summary>Presentation only. The dialog's existing result, availability and validation own activation.</summary>
public sealed class DialogButtonPresentation(DialogButtonSnapshot initial)
{
    private DialogButtonSnapshot _snapshot = initial ?? throw new ArgumentNullException(nameof(initial));
    public DialogButtonSnapshot Snapshot => Volatile.Read(ref _snapshot);
    public event Action? Changed;

    public void Update(DialogButtonSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _snapshot, snapshot);
        Changed?.Invoke();
    }
}

/// <summary>Lets a custom dialog's content end it as one of its buttons would (Enter on a search result: "Go to").</summary>
public sealed class DialogCloser
{
    private Action<object?>? _close;
    private Action? _requery;

    internal void Attach(Action<object?> close) => _close = close;
    internal void Detach(Action<object?> close) { if (ReferenceEquals(_close, close)) _close = null; }
    internal void AttachRequery(Action requery) => _requery = requery;
    internal void DetachRequery(Action requery) { if (ReferenceEquals(_requery, requery)) _requery = null; }

    /// <summary>Ends the dialog with <paramref name="result"/>; nothing happens once it has ended.</summary>
    public void Close([Technical] object? result) => _close?.Invoke(result);

    /// <summary>
    /// Has the dialog check its buttons at once, because what decides whether they may act has just changed (I529).
    /// Between the dialog's own checks every 200 ms a button could otherwise still look ready while a click on it did
    /// nothing, so the click was lost.
    /// </summary>
    public void Requery() => _requery?.Invoke();
}

/// <summary>Optional presentation and implicit-dismiss behavior for a custom modal.</summary>
public sealed record DialogBehavior
{
    public bool DismissOnBackdrop { get; init; } = true;
    public bool AlignTop { get; init; }
    /// <summary>Initial size for a resizable dialog, clamped to the available client area.</summary>
    public Avalonia.Size? PreferredSize { get; init; }
    /// <summary>
    /// A stable id, such as "find.advanced", under which a resizable dialog keeps the size the user gives it across sessions;
    /// without one it opens at <see cref="PreferredSize"/> every time. Printable ASCII without spaces, at most 64 characters
    /// (<see cref="Core.State.DialogSizeMemory.IsValidKey"/>), and never made from a title or an item's name.
    /// </summary>
    public string? SizeKey { get; init; }
    /// <summary>Esc and the title-bar close button use this action; explicit buttons keep their own behavior.</summary>
    public Action? OnImplicitDismiss { get; init; }
    /// <summary>
    /// Plan §11.5: while this dialog is on top the operation center stays above its backdrop and usable (pointer, focus and
    /// its shortcut), for example during a format scan. Panel commands remain blocked.
    /// </summary>
    public bool KeepOperationsUsable { get; init; }
    public bool KeepOperationsUsableDuringAction { get; init; }
    public bool ConfirmOnOptionEnter { get; init; } = true;
    public bool ConfirmOnListItemEnter { get; init; } = true;
    public DialogButtonPresentation? ClosePresentation { get; init; }
}

/// <summary>Overlay dialogs owned by the main window. Enter confirms; Esc follows each dialog's close behavior.</summary>
public interface IDialogService
{
    Task<PromptResult?> PromptAsync(PromptOptions options);
    /// <summary>Asks for a yes; without other words the buttons are OK and Cancel.</summary>
    Task<bool> ConfirmAsync([DisplayText] string title, [DisplayText] string message, string? confirmText = null, bool danger = false, string? cancelText = null);
    /// <summary>The same for a text whose paths stand out: a dialog finds them in the parts of the text, in every language.</summary>
    Task<bool> ConfirmAsync(string title, LocalizedText message, string? confirmText = null, bool danger = false, string? cancelText = null) =>
        ConfirmAsync(title, message.ToString(), confirmText, danger, cancelText);
    /// <summary>Show explicit decision facts ahead of the complete explanation. Nonvisual dialog hosts retain the full message.</summary>
    Task<bool> ConfirmReviewAsync(string title, LocalizedText message, IReadOnlyList<OverlayLine> keyPoints,
        string? confirmText = null, bool danger = false, string? cancelText = null) =>
        ConfirmAsync(title, message, confirmText, danger, cancelText);
    Task AlertAsync([DisplayText] string title, [DisplayText] string message);
    /// <summary>The same for a text whose paths stand out.</summary>
    Task AlertAsync(string title, LocalizedText message) => AlertAsync(title, message.ToString());
    Task<ChoiceResult> ChooseAsync(ChoiceOptions options);
    /// <param name="selectedId">The command selected when it opens (after changing its shortcut).</param>
    Task<KeyboardReferenceChoice?> KeyboardReferenceAsync(IReadOnlyList<KeyboardHelpEntry> commands, string? selectedId = null, bool remapOnly = false);
    /// <summary>
    /// Hosts arbitrary content with buttons; returns the chosen button result or the cancel result on implicit close.
    /// The default button is
    /// enabled only while <paramref name="canConfirm"/> (cheap, side-effect free; re-evaluated while open) is true.
    /// <paramref name="closer"/> lets the content end the dialog itself.
    /// </summary>
    Task<object?> ShowCustomAsync(string title, Control content, IReadOnlyList<DialogButton> buttons, Control? initialFocus = null,
        Func<bool>? canConfirm = null, DialogCloser? closer = null, bool resizable = false,
        Control? pinnedReview = null, DialogBehavior? behavior = null);
    bool IsOpen { get; }
}

/// <summary>
/// The main window's part in giving a waiting operation's decision the keyboard: an operation the user started and is
/// still waiting for (no key press or click since) takes the keyboard to its Review decision… action.
/// </summary>
public interface IDecisionFocusActions
{
    /// <summary>Counts the key presses (a held key's repeats excluded) and pointer presses this window has received.</summary>
    long InputSerial { get; }

    /// <summary>
    /// Moves the keyboard from the active panel to the job's Review decision… action once no key is held, if the
    /// window has received no key press or click since <paramref name="inputSerial"/> and the panel still has it.
    /// </summary>
    void FocusWaitingDecision(FileCat.Core.Jobs.Job job, long inputSerial);
}

/// <summary>UI-only actions a view model asks the window to perform.</summary>
public interface IViewActions
{
    void FocusActivePanel();
    Task<string?> RenameInlineAsync(PromptOptions options);
    void FocusPathBox();
    void FocusPanelFilter();
    void FocusCommandLine();
    /// <summary>Puts the keyboard in the command search (Ctrl+Shift+P); false where the window shows none.</summary>
    bool FocusCommandSearch();
    /// <summary>Closes the main window (used when the user chose to exit once operations finish).</summary>
    void CloseWhenIdle();
    void OpenMenuBar();
    void ShowContextMenu();
    void ShowNotification(LocalizedText message, bool isError = false);
    /// <summary>Rebuilds menus and gesture hints after key bindings change.</summary>
    void ReloadChrome();
    Avalonia.Input.Platform.IClipboard? Clipboard { get; }
    TopLevel? TopLevel { get; }
}

/// <summary>The measured panel host, excluding variable menu, toolbar, operations, command-line and key-bar chrome.</summary>
public interface IWorkspaceViewportProvider
{
    Avalonia.Size? WorkspaceViewport { get; }
}

/// <summary>Focuses the measured splitter next to the active panel for explicit keyboard resizing.</summary>
public interface IPanelResizeActions
{
    bool BeginPanelResize(PanelViewModel panel);
}

/// <summary>Opens the active panel's ancestor menu using its provider-derived breadcrumb segments.</summary>
public interface IBreadcrumbActions
{
    bool OpenAncestorMenu();
}

/// <summary>What the messages of many dialogs are made of.</summary>
internal static class DialogText
{
    /// <summary>Paragraphs with an empty line between them; what is null or empty is left out.</summary>
    public static LocalizedText Paragraphs(params ReadOnlySpan<LocalizedText?> parts)
    {
        LocalizedText? text = null;
        foreach (var part in parts)
            if (part is { IsEmpty: false }) text = text is null ? part : DialogContractsMsg.ParagraphsText(text, part);
        return text ?? LocalizedText.Empty;
    }

    /// <summary>Up to <paramref name="max"/> lines with a bullet, then how many more there are.</summary>
    /// <param name="total">The full count when <paramref name="items"/> holds only the first ones.</param>
    public static LocalizedText Bullets(IEnumerable<LocalizedText> items, int max = 8, int total = -1) => Fmt.Bullets(FirstOf(items, max, total));

    /// <summary><see cref="Bullets"/> of names, which stand whole.</summary>
    public static LocalizedText Names(IEnumerable<string> names, int max = 8, int total = -1) => Bullets(names.Select(WholeName), max, total);

    /// <summary>The first items, then how many more there are.</summary>
    public static List<LocalizedText> FirstOf(IEnumerable<LocalizedText> items, int max = 8, int total = -1)
    {
        var first = new List<LocalizedText>();
        int count = 0;
        foreach (var item in items)
            if (count++ < max) first.Add(item);
        if (total >= 0) count = total;
        if (count > first.Count) first.Add(DialogContractsMsg.MoreItemsText(count - first.Count));
        return first;
    }

    /// <summary>What a selection holds: "3 files and 2 folders (1.5 GB + folder contents)".</summary>
    public static LocalizedText SizeSummary(int files, int folders, long bytes, bool folderContentsExcluded)
    {
        var parts = new List<LocalizedText>(2);
        if (files > 0) parts.Add(DialogContractsMsg.FilesText(files));
        if (folders > 0) parts.Add(DialogContractsMsg.FoldersText(folders));
        var items = parts.Count == 0 ? LocalizedText.Empty : Fmt.List(parts, ListKind.And);
        return bytes <= 0 ? items : folderContentsExcluded
            ? DialogContractsMsg.ItemsWithSizeAndFolderContentsText(items, bytes) : DialogContractsMsg.ItemsWithSizeText(items, bytes);
    }

    /// <summary>A path that stands on a line of its own, where it is never shortened.</summary>
    public static LocalizedText WholePath(string path) => LocalizedText.Of(MessageArg.Path(PathValue.Local(path), ushort.MaxValue));

    /// <summary>A location as its provider writes it, on a line of its own, where it is never shortened.</summary>
    public static LocalizedText ShownPath(string location) => LocalizedText.Of(MessageArg.Path(PathValue.Shown(location), ushort.MaxValue));

    /// <summary>A name that stands on a line of its own, where it is never shortened.</summary>
    public static LocalizedText WholeName(string name) => LocalizedText.Of(MessageArg.Name(name, ushort.MaxValue));
}
