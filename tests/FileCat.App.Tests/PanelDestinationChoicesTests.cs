using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>
/// GUI audit 2026-12-17 (F5/F6/Alt+F5 destination choices in a real window): long panel paths made each choice a tall
/// block that left "C:" alone on its first line and split folder names at arbitrary letters, and every validation
/// message re-centered the dialog, moving the choices from under the pointer.
/// </summary>
public sealed class PanelDestinationChoicesTests
{
    private const string Segment = "LongFolderNameNoSpaces01";

    [Fact]
    public void Wrappable_paths_break_only_after_separators_and_keep_the_drive_with_its_folder()
    {
        Assert.Equal("C:\u2060\\\u200Ba b\\\u200Bc\\", Formatters.WrappablePath(@"C:\a b\c\"));
        Assert.Equal("/\u200Bhome/\u200Buser", Formatters.WrappablePath("/home/user"));
        Assert.Equal(@"\\" + "\u200Bserver\\\u200Bshare", Formatters.WrappablePath(@"\\server\share"));
        Assert.Equal("Into folder C:\u2060\\\u200Bx", Formatters.WrappablePath(@"Into folder C:\x"));
        Assert.Equal("no separators", Formatters.WrappablePath("no separators"));
        // An escaped hidden character keeps its backslash: a break there would look like a separator (review 2026-12-17).
        string escaped = Formatters.SafeName("evil" + (char)0x202E + "txt.exe");
        Assert.Equal(@"evil\u202Etxt.exe", escaped);
        Assert.Equal("C:\u2060\\\u200Bdir\\\u200B" + escaped, Formatters.WrappablePath(@"C:\dir\" + escaped));
        Assert.Equal("/\u200Bx/\u200Bname\\U0001F600", Formatters.WrappablePath(@"/x/name\U0001F600"));
        Assert.Equal("C:\u2060\\\u200Bnot\\\u200Bu12", Formatters.WrappablePath(@"C:\not\u12"));
    }

    [AvaloniaFact]
    public void A_long_panel_path_wraps_at_its_separators_with_a_plain_accessible_name()
    {
        string longPath = @"C:\QA\long\" + string.Join('\\', Enumerable.Range(1, 12).Select(i => Segment + i)) + @"\";
        var field = new TextBox { Text = longPath };
        var choices = new[]
        {
            new PanelDestination(2, "long", longPath, OperationsMsg.OtherPanelText(2)),
            new PanelDestination(1, "src", @"C:\QA\src\", OperationsMsg.SourcePanelText(1)),
        };
        var row = PanelDestinationChoices.Create(field, choices, _ => { }, value => value, _ => { });
        var window = new Window { Width = 700, Height = 600, Content = new StackPanel { Width = 640, Children = { field, row } } };
        window.Show();
        try
        {
            window.UpdateLayout();
            var buttons = row.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal("Panel 2  " + longPath, AutomationProperties.GetName(buttons[0]));
            Assert.Equal(PanelDestinationChoices.SelectedHelp, AutomationProperties.GetHelpText(buttons[0]));
            Assert.Equal(string.Empty, AutomationProperties.GetHelpText(buttons[1]) ?? string.Empty);
            Assert.Contains("primary", buttons[0].Classes);
            Assert.True(buttons[0].Bounds.Width <= 640.5, "A choice is wider than the dialog: " + buttons[0].Bounds.Width);

            var path = buttons[0].GetVisualDescendants().OfType<TextBlock>().Single(t => t is not AccessText);
            Assert.Equal(longPath, path.Text); // the text itself stays plain; only its layout has break opportunities
            var lines = path.TextLayout.TextLines;
            Assert.True(lines.Count > 1, "The long path did not wrap.");
            string text = Formatters.WrappablePath(path.Text!);
            for (int i = 0; i < lines.Count - 1; i++)
            {
                string line = text.Substring(lines[i].FirstTextSourceIndex, lines[i].Length).TrimEnd(' ', Formatters.ZeroWidthSpace);
                Assert.True(line.EndsWith('\\'), $"Line {i + 1} broke inside a name: \"{line}\"");
                Assert.NotEqual("C:", line.Replace(Formatters.WordJoiner.ToString(), "", StringComparison.Ordinal));
            }
            // The role keeps its own column, and the path's underscores are not access keys.
            var role = Assert.Single(buttons[0].GetVisualDescendants().OfType<AccessText>());
            Assert.Equal("Panel _2", role.Text);
            Assert.Equal("Source panel _1", Assert.Single(buttons[1].GetVisualDescendants().OfType<AccessText>()).Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_centered_dialog_keeps_its_top_while_its_content_changes_and_recenters_when_the_window_resizes()
    {
        var content = new Border { Height = 200 };
        var card = new Border
        {
            Child = content, Width = 300, Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var layer = new DialogLayer { Child = card };
        // The host stands in for the window's client area (a headless window keeps its first size).
        var host = new Grid { Width = 800, Height = 600, Children = { layer } };
        var window = new Window { Width = 1000, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.Equal((600 - 248) / 2.0 + 24, card.Bounds.Y, 1);
            double top = card.Bounds.Y;

            content.Height = 300; // a validation message appears
            window.UpdateLayout();
            Assert.Equal(top, card.Bounds.Y, 1);
            content.Height = 120; // and goes away again
            window.UpdateLayout();
            Assert.Equal(top, card.Bounds.Y, 1);
            content.Height = 500; // grows past the bottom: moves up only as far as it must
            window.UpdateLayout();
            double movedUp = 600 - 548 + 24;
            Assert.Equal(movedUp, card.Bounds.Y, 1);
            // Shrinks again (a refused typed path loses its mapping lines): it stays where it moved instead of
            // dropping back under the pointer and the caret (RC test, 18 December 2026).
            content.Height = 300;
            window.UpdateLayout();
            Assert.Equal(movedUp, card.Bounds.Y, 1);
            content.Height = 200;
            window.UpdateLayout();
            Assert.Equal(movedUp, card.Bounds.Y, 1);

            host.Height = 700; // the window resized: center again
            window.UpdateLayout();
            Assert.Equal(700, layer.Bounds.Height, 1);
            Assert.Equal((700 - 248) / 2.0 + 24, card.Bounds.Y, 1);
            Assert.Equal(250, card.Bounds.X, 1);
        }
        finally { window.Close(); }
    }
}
