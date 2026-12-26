using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>FileCat's one way to put a text on the clipboard (rule A-18 of <c>CONVERSION_RULES.md</c>).</summary>
internal static class TextClipboard
{
    private static int s_installed;

    /// <summary>
    /// Copies a text that a window shows, without the invisible marks that keep its values in order there: a path that is
    /// pasted elsewhere must not hold them.
    /// </summary>
    public static Task SetTextAsync(IClipboard clipboard, string text) => SetExactAsync(clipboard, TextDirection.StripIsolates(text));

    /// <summary>Copies what is the person's own as it is: a name, a path, a command, the content of a file.</summary>
    public static Task SetExactAsync(IClipboard clipboard, string text) => ClipboardExtensions.SetTextAsync(clipboard, text);

    /// <summary>Texts that a person selects and copies go through Avalonia's own controls. Those of FileCat come here too.</summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref s_installed, 1) != 0) return;
        SelectableTextBlock.CopyingToClipboardEvent.AddClassHandler<SelectableTextBlock>((block, e) => Take(block, block.SelectedText, e));
        // What stands in a box that can be edited is the person's own.
        TextBox.CopyingToClipboardEvent.AddClassHandler<TextBox>((box, e) => { if (box.IsReadOnly) Take(box, box.SelectedText, e); });
    }

    private static void Take(Control control, string? selected, RoutedEventArgs e)
    {
        if (e.Handled || string.IsNullOrEmpty(selected) || TopLevel.GetTopLevel(control)?.Clipboard is not { } clipboard) return;
        string text = TextDirection.StripIsolates(selected);
        if (ReferenceEquals(text, selected)) return;
        e.Handled = true;
        _ = SetExactAsync(clipboard, text);
    }
}
