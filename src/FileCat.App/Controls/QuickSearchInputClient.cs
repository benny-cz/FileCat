using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using FileCat.App.ViewModels;

namespace FileCat.App.Controls;

/// <summary>
/// The file list as the system's input methods see it. The quick search takes finished text from the window's text input; what
/// an input method is still composing reaches this client alone, and the panel shows it after the typed text. With a client that
/// took no such text, Windows would show a Pinyin reading nowhere until a word is chosen.
/// </summary>
internal sealed class QuickSearchInputClient(FileListControl list) : TextInputMethodClient
{
    private Control? _composed, _statusRow;
    private bool _isMoveQueued;

    public override Visual TextViewVisual => list;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => false;
    public override string SurroundingText => "";
    public override TextSelection Selection { get => default; set { } }

    /// <summary>
    /// Where an input method opens its list of words, in the coordinates of the file list: the end of the composed text, or the
    /// start of the status row while no search shows there.
    /// </summary>
    public override Rect CursorRectangle
    {
        get
        {
            var (shown, x) = _composed is { IsEffectivelyVisible: true } ? (_composed, _composed.Bounds.Width) : (_statusRow, 0);
            return shown?.TranslatePoint(new Point(x, 0), list) is { } at ? new Rect(at, new Size(1, shown.Bounds.Height)) : default;
        }
    }

    public override void SetPreeditText(string? preeditText)
    {
        if (list.Tab is { } tab) tab.QuickSearchPreedit = string.IsNullOrEmpty(preeditText) ? null : preeditText;
        QueueMove();
    }

    /// <summary>The panel's parts that show the search: the text block of the composed text, and the row that it is in.</summary>
    internal void ShowIn(Control composed, Control statusRow)
    {
        (_composed, _statusRow) = (composed, statusRow);
        foreach (var part in new[] { composed, statusRow })
            part.PropertyChanged += (_, change) =>
            {
                if (change.Property == Visual.BoundsProperty) QueueMove();
            };
    }

    /// <summary>Drops what is being composed, here and in the input method. Nothing of it reaches the search.</summary>
    internal void Cancel(TabViewModel? tab)
    {
        if (tab?.QuickSearchPreedit is null) return;
        tab.QuickSearchPreedit = null;
        RequestReset();
    }

    /// <summary>The new place is known after the layout, which arranges a text block before the rows around it.</summary>
    private void QueueMove()
    {
        if (_isMoveQueued) return;
        _isMoveQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isMoveQueued = false;
            RaiseCursorRectangleChanged();
        }, DispatcherPriority.Loaded);
    }
}
