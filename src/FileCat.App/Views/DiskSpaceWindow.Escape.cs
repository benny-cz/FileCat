using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.Core.Commands;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    /// <summary>
    /// H-03: Esc is one step back, the same in memory, indexed and comparison tabs. A focused text box takes it first:
    /// Esc clears a query that has text, and otherwise leaves the field for the tab's chart (its table while the chart
    /// is hidden). Elsewhere the close key closes the current tab only, after asking when that tab shows results or its
    /// setup form holds typed locations or folder exclusions.
    /// </summary>
    private bool HandleTabKeys(IAnalysisSessionView view, KeyEventArgs e)
    {
        if (e.Handled || _dialogs.IsOpen) return false;
        if (FocusManager?.GetFocusedElement() is TextBox box)
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                // Only a query is cleared. A location or exclusion list is typed work: Esc leaves it as typed, and closing
                // the tab afterwards asks before it discards it (review round 2, L4).
                if (view.IsQuery(box) && !box.IsReadOnly && !string.IsNullOrEmpty(box.Text)) box.Text = "";
                else FocusTab(view);
                e.Handled = true;
                return true;
            }
            // Text fields keep their editing keys; a close key on a function key still acts, as in the main window.
            if (KeyMapper.ToChord(e.Key, e.KeyModifiers) is not { IsFunctionKey: true }) return false;
        }
        if (ResolveAnalysisKey(e, CommandContext.DiskSpace) != CommandIds.DiskSpaceClose) return false;
        e.Handled = true;
        _ = CloseTabAsync(byKey: true);
        return true;
    }

    /// <summary>The close key on a window without tabs closes it: nothing is left in it, and no tab is still opening.</summary>
    private void HandleEmptyWindowKeys(KeyEventArgs e)
    {
        if (e.Handled || _dialogs.IsOpen || _closed || _sessions.Count != 0 || _pendingIndexed != 0 ||
            FocusManager?.GetFocusedElement() is TextBox ||
            ResolveAnalysisKey(e, CommandContext.DiskSpace) != CommandIds.DiskSpaceClose) return;
        e.Handled = true;
        Close();
    }

    /// <summary>
    /// Gives the keyboard to the tab's chart, its table while the chart is hidden or unavailable, and otherwise to the
    /// tab's header, where Esc then closes the tab.
    /// </summary>
    private bool FocusTab(IAnalysisSessionView view)
    {
        foreach (var target in view.EscapeTargets)
            if (target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } && ListKeys.Focus(target)) return true;
        int at = _sessions.IndexOf(view);
        return at >= 0 && at < _items.Count && _items[at].Focus(NavigationMethod.Tab);
    }

    /// <summary>After the close key closed a tab, the keyboard goes to the tab shown now, not to the window or the strip.</summary>
    private void FocusShownTab()
    {
        Dispatcher.UIThread.Post(() =>
        {
            int at = _tabs.SelectedIndex;
            if (_closed || _dialogs.IsOpen || at < 0 || at >= _sessions.Count) return;
            var view = _sessions[at];
            if (view is Visual content && FocusManager?.GetFocusedElement() is Visual focused && content.IsVisualAncestorOf(focused)) return;
            FocusTab(view);
        }, DispatcherPriority.Loaded);
    }
}
