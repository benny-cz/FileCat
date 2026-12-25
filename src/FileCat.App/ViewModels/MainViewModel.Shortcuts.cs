using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>
    /// A command's shortcut, changed by pressing it (from the keyboard reference, F2) instead of writing Settings →
    /// Keyboard lines: the chord replaces the command's shortcuts, and a command that used it gives it up, after the
    /// dialog says which. "No shortcut" leaves the command unbound; "Default" restores its built-in shortcuts.
    /// </summary>
    internal async Task ChangeShortcutAsync(string id)
    {
        var changed = await CaptureShortcutAsync(id, Services.Settings.KeyBindings);
        if (changed is not { } result) return;
        Services.Settings.KeyBindings = result.Bindings;
        ApplySettings();
        Notify(result.Message);
    }

    /// <summary>Uses the same capture dialog for a private Settings draft without applying it.</summary>
    internal async Task<(Dictionary<string, string[]> Bindings, LocalizedText Message)?> CaptureShortcutAsync(
        string id, IReadOnlyDictionary<string, string[]> current)
    {
        if (Services.Commands.Get(id) is not { } def) return null;
        var keymap = new Keymap(Services.Commands, current);
        var now = keymap.GetChords(id);
        KeyChord? pressed = null;
        string? taker = null;
        var keys = new TextBlock { Text = ShortcutsMsg.PressNew, FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var status = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        var capture = new Border
        {
            Focusable = true,
            MinWidth = 420,
            MinHeight = 60,
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = keys,
            [!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FcFocusBorder"),
        };
        AutomationProperties.SetName(capture, ShortcutsMsg.NewShortcut);
        var closer = new DialogCloser();
        capture.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            // Enter assigns (at once, however quickly it follows the shortcut) and Esc cancels, as in every dialog,
            // and Tab moves on; any other key (with or without modifiers) is the shortcut. A modifier alone waits.
            if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter && pressed is not null)
            {
                e.Handled = true;
                closer.Close("assign");
                return;
            }
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Escape or Key.Tab) return;
            if (KeyMapper.ToChord(e.Key, e.KeyModifiers) is not { } chord) return;
            e.Handled = true;
            pressed = chord;
            keys.Text = KeyNames.Display(chord);
            taker = ShortcutOwner(chord, def, keymap);
            var otherContexts = keymap.Uses(chord)
                .Where(other => other.Id != def.Id && other.Id != taker)
                .Select(other => ShortcutsMsg.CommandInContextText(other.ShownTitle, other.Context.DisplayName()))
                .ToArray();
            status.Text = Fmt.Sentences(now.Contains(chord) ? ShortcutsMsg.AlreadyThisCommandsText
                : taker is not null ? ShortcutsMsg.UsedByText(TitleOf(taker))
                : ShortcutsMsg.NobodyGivesUpText,
                otherContexts.Length > 0 ? ShortcutsMsg.AlsoRunsText(Fmt.List(otherContexts, ListKind.And)) : null);
            status.Classes.Set("warning", taker is not null);
        }, RoutingStrategies.Tunnel);
        static LocalizedText Keys(IEnumerable<KeyChord> chords) => Fmt.List(chords.Select(chord => LocalizedText.Of(MessageArg.Key(chord))), ListKind.Plain);
        var standard = new List<KeyChord>();
        foreach (string stored in def.DefaultGestures)
            if (KeyChord.TryParse(stored, out var chord)) standard.Add(chord);
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = ShortcutsMsg.Current(def.ShownTitle, def.Context.DisplayName(),
                    now.Count == 0 ? ShortcutsMsg.NowNoneText : ShortcutsMsg.NowKeysText(Keys(now)),
                    standard.Count == 0 ? ShortcutsMsg.DefaultNoneText : ShortcutsMsg.DefaultKeysText(Keys(standard))), TextWrapping = TextWrapping.Wrap },
                capture,
                status,
            },
        };
        var result = await Dialogs.ShowCustomAsync(ShortcutsMsg.ChangeTitle, body,
        [
            new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true),
            new DialogButton(ShortcutsMsg.NoShortcut, "none") { IsAvailable = () => now.Count > 0 },
            new DialogButton(ShortcutsMsg.Default, "default") { IsAvailable = () => current.ContainsKey(id) },
            new DialogButton(ShortcutsMsg.Assign, "assign", IsDefault: true) { IsAvailable = () => pressed is not null },
        ], capture, closer: closer);
        var bindings = new Dictionary<string, string[]>(current, StringComparer.Ordinal);
        LocalizedText done;
        switch (result as string)
        {
            case "assign" when pressed is { } chord:
                bindings[id] = [chord.ToInvariantString()];
                if (taker is not null)
                    bindings[taker] = keymap.GetChords(taker).Where(c => c != chord).Select(c => c.ToInvariantString()).ToArray();
                var keysNow = LocalizedText.Of(MessageArg.Key(chord));
                done = taker is null ? ShortcutsMsg.AssignedText(def.ShownTitle, keysNow) : ShortcutsMsg.AssignedFromText(def.ShownTitle, keysNow, TitleOf(taker));
                break;
            case "none":
                bindings[id] = [];
                done = ShortcutsMsg.NoShortcutNowText(def.ShownTitle);
                break;
            case "default":
                bindings.Remove(id);
                done = ShortcutsMsg.DefaultAgainText(def.ShownTitle);
                break;
            default:
                return null;
        }
        return (bindings, done);
    }

    /// <summary>The other command a chord runs where <paramref name="def"/> would run (its context, or everywhere).</summary>
    private string? ShortcutOwner(KeyChord chord, CommandDefinition def, Keymap keymap) =>
        Services.Commands.All.FirstOrDefault(d => d.Id != def.Id && keymap.GetChords(d.Id).Contains(chord) &&
            (d.Context == def.Context || d.Context == CommandContext.Global || def.Context == CommandContext.Global))?.Id;
}
