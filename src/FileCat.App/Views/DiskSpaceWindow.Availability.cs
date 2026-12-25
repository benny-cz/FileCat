using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Controls;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class DiskSpaceWindow
{
    private static readonly ConditionalWeakTable<Control, string> UsualHelp = new();
    private static readonly ConditionalWeakTable<Control, OfferedHelp> OfferedHelps = new();
    /// <summary>What a command's help says now: why it cannot run, or else its usual help.</summary>
    private sealed record OfferedHelp(LocalizedText? Refusal, string Usual);

    /// <summary>
    /// M-16: whether a command can run now and, when it cannot, why. The reason is the command's tooltip, shown while it
    /// is disabled, and its accessible help text, so pointer and screen reader users both learn it; the usual help
    /// returns once the command is available again.
    /// </summary>
    internal static void Offer(Control command, LocalizedText? refusal, string? usualHelp = null)
    {
        command.IsEnabled = refusal is null;
        if (usualHelp is not null) UsualHelp.AddOrUpdate(command, usualHelp);
        string usual = UsualHelp.GetValue(command, control => AutomationProperties.GetHelpText(control) ?? "");
        ToolTip.SetShowOnDisabled(command, true);
        var offered = new OfferedHelp(refusal, usual);
        if (OfferedHelps.TryGetValue(command, out var shown) && shown == offered && ToolTip.GetTip(command) is not null) return;
        OfferedHelps.AddOrUpdate(command, offered);
        AutomationProperties.SetHelpText(command, refusal ?? usual);
        string title = (command as ContentControl)?.Content as string ?? AutomationProperties.GetName(command) ?? "";
        ToolTip.SetTip(command, new RichTip(title, detail: refusal is null ? usual : DiskUsageWindow2Msg.UnavailableBecause(refusal)));
    }

    /// <summary>
    /// L-15: a frame around a command takes the keyboard only while the command is off, so the keyboard still reaches the
    /// reason (M-16) but a working command is one Tab stop, not two (as Growth insight's frame does).
    /// </summary>
    private static void FocusFrameWhileOff(Border frame, Button command)
    {
        frame.Focusable = !command.IsEnabled;
        command.PropertyChanged += (_, change) =>
        {
            if (change.Property != InputElement.IsEnabledProperty) return;
            bool hadKeyboard = frame.IsFocused;
            frame.Focusable = !command.IsEnabled;
            // The keyboard that waited on the reason goes on to the command once it works.
            if (hadKeyboard && command.IsEnabled) command.Focus(NavigationMethod.Tab);
        };
    }

    /// <summary>M-21: the status after Enter closed the Save dialog, whose default is Cancel, with a name typed.</summary>
    private static string NotSavedByEnter => DiskUsageWindowMsg.NotSavedByEnter;
    private static readonly AttachedProperty<bool> EnterPressedProperty = AvaloniaProperty.RegisterAttached<DiskSpaceWindow, TextBox, bool>("EnterPressed");
    /// <summary>Notes on the box when Enter is pressed in it, before the dialog acts on its default button.</summary>
    private static bool WatchEnter(TextBox box)
    {
        box.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) box.SetValue(EnterPressedProperty, true); }, RoutingStrategies.Tunnel, handledEventsToo: true);
        return false;
    }
    private static bool EnterPressed(TextBox box) => box.GetValue(EnterPressedProperty);

    /// <summary>
    /// M-22: the command that had the keyboard when a save, open, compare or export started disables itself while it
    /// runs, so the dialog's focus restore falls back to the tab strip. Once the work ends and the command is enabled
    /// again, the keyboard goes back to it, unless the user has moved it elsewhere.
    /// </summary>
    private sealed class CommandFocus(Control owner)
    {
        private Control? _invoker;
        internal void Busy(bool busy)
        {
            var top = TopLevel.GetTopLevel(owner);
            if (busy) { _invoker = top?.FocusManager?.GetFocusedElement() is Control focused && owner.IsVisualAncestorOf(focused) ? focused : null; return; }
            if (Interlocked.Exchange(ref _invoker, null) is not { } invoker) return;
            // After the caller's refresh has enabled it again, and after the dialog's own focus restore.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var current = top?.FocusManager?.GetFocusedElement();
                bool fallback = current is null or TabItem or TabControl || ReferenceEquals(current, top);
                if (fallback && invoker.IsEffectivelyVisible && invoker.IsEffectivelyEnabled && TopLevel.GetTopLevel(invoker) is not null)
                    invoker.Focus(NavigationMethod.Tab);
            }, Avalonia.Threading.DispatcherPriority.Input);
        }
    }

    /// <summary>The refusal while another save, open or export of this tab is running.</summary>
    private static LocalizedText PersistenceBusy => DiskUsageWindowMsg.PersistenceBusyText;
}
