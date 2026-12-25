using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using FileCat.App.Services;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.Controls;

/// <summary>
/// The shortcut of a menu item. Avalonia writes a <see cref="MenuItem.InputGesture"/> with English key names of its own
/// ("Alt+Return"). FileCat's items carry a chord instead, and the menu theme (<c>Themes/MenuItemTheme.axaml</c>) shows its name
/// as every other place of FileCat writes it, in the language of the windows.
/// </summary>
public sealed class MenuKeyText
{
    private static int s_installed;

    /// <summary>The chord that the item stands for, or null.</summary>
    public static readonly AttachedProperty<KeyChord?> ChordProperty =
        AvaloniaProperty.RegisterAttached<MenuKeyText, MenuItem, KeyChord?>("Chord");

    /// <summary>What the theme shows. Only a chord sets it.</summary>
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<MenuKeyText, MenuItem, string?>("Text");

    static MenuKeyText() => ChordProperty.Changed.AddClassHandler<MenuItem>((item, e) =>
    {
        // A command without a shortcut gives a chord without a key.
        if (e.NewValue is KeyChord { Key: not null } chord)
        {
            item.SetValue(TextProperty, KeyNames.Display(chord));
            AutomationProperties.SetAcceleratorKey(item, KeyNames.Display(chord, KeyNameUse.Spoken));
        }
        else
        {
            item.ClearValue(TextProperty);
            item.ClearValue(AutomationProperties.AcceleratorKeyProperty);
        }
    });

    private MenuKeyText()
    {
    }

    public static KeyChord? GetChord(MenuItem item) => item.GetValue(ChordProperty);
    public static void SetChord(MenuItem item, KeyChord? chord) => item.SetValue(ChordProperty, chord);

    public static string? GetText(MenuItem item) => item.GetValue(TextProperty);

    /// <summary>Gives the items of Avalonia's own menus, those of a text box, the chord of their gesture, so that they show it as FileCat's do.</summary>
    internal static void Install()
    {
        if (Interlocked.Exchange(ref s_installed, 1) != 0) return;
        MenuItem.InputGestureProperty.Changed.AddClassHandler<MenuItem>((item, e) =>
            SetChord(item, e.NewValue is KeyGesture gesture ? KeyMapper.ToChord(gesture.Key, gesture.KeyModifiers) : null));
    }
}
