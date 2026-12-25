using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.Core.Commands;
using Xunit;

namespace FileCat.App.Tests;

/// <summary>FileCat draws its menu items with a changed copy of Avalonia's theme (docs/design/localization/UI_AND_PLATFORMS.md §3.3).</summary>
public sealed partial class MenuItemThemeTests
{
    /// <summary>
    /// Fails when Avalonia is updated. Then compare the theme's file of both versions, carry the difference over into
    /// <c>Themes/MenuItemTheme.axaml</c>, and write the new version into its first line and into THIRD-PARTY-NOTICES.md.
    /// </summary>
    [Fact]
    public void Copy_matches_the_pinned_Avalonia_version()
    {
        string root = Root();
        string first = File.ReadLines(Path.Combine(root, "src/FileCat.App/Themes/MenuItemTheme.axaml")).First();
        var copied = CopiedVersion().Match(first);
        Assert.True(copied.Success, first);
        string pinned = XDocument.Load(Path.Combine(root, "Directory.Packages.props")).Descendants("PackageVersion")
            .Single(package => (string?)package.Attribute("Include") == "Avalonia.Themes.Fluent").Attribute("Version")!.Value;
        Assert.Equal(pinned, copied.Groups[1].Value);
        Assert.Contains("MenuItem.xaml", File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES.md")), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Gesture_text_is_bound_to_MenuKeyText()
    {
        var item = new MenuItem { Header = "Copy" };
        var window = new Window { Width = 400, Height = 300, Content = new Menu { Items = { new MenuItem { Header = "Top", Items = { item } } } } };
        window.Show();
        try
        {
            ((MenuItem)((Menu)window.Content).Items[0]!).IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var key = item.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_InputGestureText");
            Assert.True(string.IsNullOrEmpty(key.Text));
            MenuKeyText.SetChord(item, KeyChord.Parse("Alt+Enter"));
            Assert.Equal("Alt+Enter", key.Text);
            // A chord keeps its order in a menu that reads from right to left.
            window.FlowDirection = FlowDirection.RightToLeft;
            Assert.Equal(FlowDirection.LeftToRight, key.FlowDirection);
            Assert.Equal(TextTrimming.CharacterEllipsis,
                item.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_HeaderPresenter").TextTrimming);
        }
        finally { window.Close(); }
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "FileCat.slnx"))) folder = folder.Parent ?? throw new InvalidOperationException("The tests run outside the repository.");
        return folder.FullName;
    }

    [GeneratedRegex(@"^<!-- Copied from Avalonia\.Themes\.Fluent (\d+\.\d+\.\d+): src/Avalonia\.Themes\.Fluent/Controls/MenuItem\.xaml \(MIT\)\. ")]
    private static partial Regex CopiedVersion();
}
