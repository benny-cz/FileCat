using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Services;

namespace FileCat.App.Views;

/// <summary>Shows the panel locations captured when a transfer or archive review opened.</summary>
internal static class PanelDestinationChoices
{
    /// <summary>The description a screen reader adds to the choice that matches the destination field.</summary>
    internal const string SelectedHelp = "The current destination.";

    internal static Control Create(TextBox field, IReadOnlyList<PanelDestination> choices,
        Action<PanelDestination> choose, Func<string, string?> folderOf, Action<string> announce)
    {
        var rows = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        if (choices[0].Role is null)
            rows.Children.Add(new TextBlock { Text = "Panels:", Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center });
        var buttons = new List<(PanelDestination Choice, Button Button)>();
        PanelDestination? lastChoice = null;
        foreach (var choice in choices)
        {
            bool legacy = choice.Role is null;
            string role = choice.Role ?? $"panel {choice.Number}";
            string path = Formatters.SafeName(choice.Destination);
            string visible = legacy ? choice.Name : $"{role}  {path}";
            if (choice.Refusal is { } refusal) visible += $"  ({refusal})";
            string number = choice.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var button = new Button { Padding = new Thickness(8, 2), IsEnabled = choice.Refusal is null };
            if (legacy)
            {
                button.Content = $"_{number} {visible.Replace("_", "__", StringComparison.Ordinal)}";
                button.MinHeight = 22;
            }
            else
            {
                // The role and the path in columns of their own: a long path wraps under itself at its separators,
                // never between a drive and its folder or inside a name, and its own underscores stay literal.
                string accessRole = role.Replace("_", "__", StringComparison.Ordinal);
                accessRole = role.EndsWith(number, StringComparison.Ordinal)
                    ? accessRole.Insert(accessRole.Length - number.Length, "_") : $"_{number} {accessRole}";
                var roleText = new AccessText { Text = accessRole, VerticalAlignment = VerticalAlignment.Top };
                var pathText = new Controls.PathTextBlock
                {
                    Text = path + (choice.Refusal is { } why ? $"  ({why})" : ""),
                    TextWrapping = TextWrapping.Wrap,
                };
                // The button's own name carries both parts as plain text; the drawn parts stay out of the tree.
                AutomationProperties.SetAccessibilityView(roleText, AccessibilityView.Raw);
                AutomationProperties.SetAccessibilityView(pathText, AccessibilityView.Raw);
                Grid.SetColumn(pathText, 1);
                button.Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { roleText, pathText } };
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
            }
            string automationName = legacy ? $"To {role}: {choice.Destination}" : visible;
            AutomationProperties.SetName(button, automationName);
            if (legacy) ToolTip.SetTip(button, $"{automationName} (Alt+{number})");
            button.Click += (_, _) =>
            {
                lastChoice = choice;
                choose(choice);
                ReflectField();
                FocusField();
                // An access key (Alt+1) moves the keyboard to the dialog itself after this handler has run: give it
                // back to the field, unless it went somewhere else on purpose.
                Dispatcher.UIThread.Post(() =>
                {
                    if (TopLevel.GetTopLevel(field)?.FocusManager?.GetFocusedElement() is Visual focused &&
                        !ReferenceEquals(focused, field) && focused.IsVisualAncestorOf(field)) FocusField();
                }, DispatcherPriority.Input);
            };
            buttons.Add((choice, button));
            rows.Children.Add(button);
        }
        void FocusField()
        {
            field.CaretIndex = field.Text?.Length ?? 0;
            field.Focus();
        }
        void ReflectField()
        {
            string? folder = folderOf(field.Text?.Trim() ?? "");
            bool Matches(PanelDestination choice) => folder is not null && choice.Refusal is null &&
                string.Equals(Path.TrimEndingDirectorySeparator(choice.Destination), Path.TrimEndingDirectorySeparator(folder),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            PanelDestination? selected = lastChoice is { } offered && Matches(offered) ? offered :
                choices.FirstOrDefault(Matches);
            foreach (var (choice, button) in buttons)
            {
                bool current = ReferenceEquals(selected, choice);
                button.Classes.Set("primary", current);
                // Color alone does not tell a screen reader which choice is in effect.
                if (choice.Role is not null) AutomationProperties.SetHelpText(button, current ? SelectedHelp : string.Empty);
            }
            announce(selected is { } panel ? panel.Role ?? $"Panel {panel.Number}" : "Custom path");
        }
        field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) ReflectField(); };
        ReflectField();
        return rows;
    }
}
