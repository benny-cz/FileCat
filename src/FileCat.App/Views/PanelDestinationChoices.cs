using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.Core.Commands;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

/// <summary>Shows the panel locations captured when a transfer or archive review opened.</summary>
internal static class PanelDestinationChoices
{
    /// <summary>The description a screen reader adds to the choice that matches the destination field.</summary>
    [DisplayText]
    internal static string SelectedHelp => OperationDialogsMsg.CurrentDestinationHelp;

    internal static Control Create(TextBox field, IReadOnlyList<PanelDestination> choices,
        Action<PanelDestination> choose, Func<string, string?> folderOf, Action<LocalizedText> announce)
    {
        var rows = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        if (choices[0].Role is null)
            rows.Children.Add(new TextBlock { Text = OperationDialogsMsg.PanelsLabel, Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center });
        var buttons = new List<(PanelDestination Choice, Button Button)>();
        PanelDestination? lastChoice = null;
        foreach (var choice in choices)
        {
            var refusal = choice.Refusal is { } reason ? OperationDialogsMsg.ChoiceRefusedText(reason) : null;
            var button = new Button { Padding = new Thickness(8, 2), IsEnabled = choice.Refusal is null };
            if (choice.Role is not { } role)
            {
                button.Content = WithAccessKey(Fmt.Gap(DialogText.WholeName(choice.Name), refusal), choice.Number);
                button.MinHeight = 22;
                var folder = PathValue.Shown(choice.Destination);
                AutomationProperties.SetName(button, OperationDialogsMsg.PanelChoiceName(choice.Number, folder));
                ToolTip.SetTip(button, OperationDialogsMsg.PanelChoiceTip(choice.Number, folder,
                    new KeyChord("D" + choice.Number.ToString(CultureInfo.InvariantCulture), KeyMods.Alt)));
            }
            else
            {
                // The role and the path in columns of their own: a long path wraps under itself at its separators,
                // never between a drive and its folder or inside a name, and its own underscores stay literal.
                var place = Fmt.Gap(DialogText.ShownPath(choice.Destination), refusal);
                var roleText = new AccessText { Text = WithAccessKey(role, choice.Number), VerticalAlignment = VerticalAlignment.Top };
                var pathText = new Controls.PathTextBlock { Text = place, TextWrapping = TextWrapping.Wrap };
                // The button's own name carries both parts as plain text; the drawn parts stay out of the tree.
                AutomationProperties.SetAccessibilityView(roleText, AccessibilityView.Raw);
                AutomationProperties.SetAccessibilityView(pathText, AccessibilityView.Raw);
                Grid.SetColumn(pathText, 1);
                button.Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { roleText, pathText } };
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                AutomationProperties.SetName(button, Fmt.Gap(role, place));
            }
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
            announce(selected is { } panel ? panel.Role ?? OperationDialogsMsg.PanelNumberText(panel.Number) : OperationDialogsMsg.CustomPathText);
        }
        field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) ReflectField(); };
        ReflectField();
        return rows;
    }

    /// <summary>
    /// A choice with the panel's number as its access key: the number that the text itself holds (“Source panel _1”), else the
    /// number in front of it. Underscores of a name stay literal.
    /// </summary>
    private static string WithAccessKey(LocalizedText text, int panel)
    {
        var shown = new StringBuilder();
        bool marked = false;
        foreach (var part in text.ToSegments())
        {
            if (!marked && part.PlaceholderType is "number" or "ordinal")
            {
                shown.Append('_');
                marked = true;
            }
            shown.Append(part.Text.Replace("_", "__", StringComparison.Ordinal));
        }
        return marked ? shown.ToString() : $"_{Fmt.Number(panel)} {shown}";
    }
}
