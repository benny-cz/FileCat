using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Messages;
using FileCat.App.Services;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>
    /// The theme picker (View → Theme…): moving through the list puts each theme on FileCat itself at once, with a line
    /// about it; Keep saves the choice and Cancel (Esc) goes back to the theme in use.
    /// </summary>
    public async Task ChooseThemeAsync()
    {
        var s = Services.Settings;
        string original = s.Theme;
        bool originalAnimations = s.ThemeAnimations;
        var names = ThemeManager.Names;
        var list = new ListBox { Classes = { "choices" }, MinWidth = 520, MaxHeight = 420 };
        Avalonia.Automation.AutomationProperties.SetName(list, ThemesMsg.Themes);
        foreach (var name in names)
        {
            var item = new ListBoxItem
            {
                Tag = name,
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = ThemeManager.DisplayName(name), FontWeight = FontWeight.SemiBold },
                        new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, Text = ThemeManager.Description(name), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 },
                    },
                },
            };
            // Named by what it shows: an item holding a panel is otherwise named after it, "Avalonia.Controls.StackPanel" (I653).
            Avalonia.Automation.AutomationProperties.SetName(item, ThemeManager.DisplayName(name));
            Avalonia.Automation.AutomationProperties.SetHelpText(item, ThemeManager.Description(name));
            list.Items.Add(item);
        }
        list.SelectedIndex = Math.Max(0, names.ToList().IndexOf(original));
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string chosen }) return;
            ThemeManager.Apply(chosen);
            Services.Icons.ClearCache();
        };
        var animations = new CheckBox { Content = ThemesMsg.Animate, IsChecked = originalAnimations };
        animations.IsCheckedChanged += (_, _) => ThemeAnimation.SetAllowed(animations.IsChecked == true);
        var body = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        body.Children.Add(new TextBlock { Text = ThemesMsg.Hint(), Classes = { "muted" } });
        body.Children.Add(list);
        body.Children.Add(animations);
        if (ThemeAnimation.SystemPrefersReducedMotion())
            body.Children.Add(new TextBlock { Text = ThemesMsg.ReducedMotion, Classes = { "muted" } });

        // A double-click keeps the theme clicked, as Enter does.
        var closer = new DialogCloser();
        list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Avalonia.Visual v && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ListBoxItem>(v, includeSelf: true) is not null)
                closer.Close(true);
        };
        var answer = await Dialogs.ShowCustomAsync(ThemesMsg.ThemeTitle, body, [new DialogButton(DialogContractsMsg.Cancel, false, IsCancel: true), new DialogButton(ThemesMsg.Keep, true, IsDefault: true)], list,
            closer: closer);
        if (answer is true && list.SelectedItem is ListBoxItem { Tag: string kept })
        {
            s.Theme = kept;
            s.ThemeAnimations = animations.IsChecked == true;
            Services.SaveSettings();
            Notify(ThemesMsg.ChosenText(ThemeManager.DisplayName(kept)));
            return;
        }
        ThemeManager.Apply(original);
        ThemeAnimation.SetAllowed(originalAnimations);
        Services.Icons.ClearCache();
    }
}
