using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.Rendering.Tests;

// L-04: analysis tabs are named after their scope and how they came, and look like the panels' tabs, not like links.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AnalysisTabsAreNamedAfterTheirScopeAndDrawnAsThePanelsTabs()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string downloads = Directory.CreateDirectory(Path.Combine(fixture.Root, "Downloads")).FullName;
        File.WriteAllText(Path.Combine(downloads, "kept.txt"), "kept");
        using var live = new DiskSpaceViewModel(Fixture()); await live.RebuildAsync(true);
        using var imported = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await imported.RebuildAsync(true);
        using var again = new DiskSpaceViewModel(Fixture()); await again.RebuildAsync(true);
        using var setup = new DiskSpaceViewModel(fixture.Services);
        string output = Path.Combine(AppContext.BaseDirectory, "analysis-renders"); Directory.CreateDirectory(output);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780, FontSize = 13 };
        try
        {
            window.AddSession(live); window.AddSession(imported); window.AddSession(again); window.AddSession(setup, [downloads]);
            window.Show(); Frame(window);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            TabItem[] Items() => tabs.Items.OfType<TabItem>().ToArray();
            // The scanned location's name, how a tab came when it did not come from a scan here, a number for a second tab
            // of the same name, and "New analysis" for a setup form.
            Assert.Equal(new[] { "Fixture", "Fixture (imported)", "Fixture · 2", "New analysis" }, Items().Select(tab => tab.Header as string));
            Assert.All(Items(), tab => Assert.Equal(tab.Header as string, AutomationProperties.GetName(tab)));
            tabs.SelectedIndex = 1; Frame(window);
            // Each tab's close button names its tab.
            Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => AutomationLabel(button) == "Close Fixture (imported)");
            foreach (string theme in new[] { "ClassicDark", "Classic" })
            {
                ThemeManager.Apply(theme); Frame(window);
                var palette = ThemeManager.Current;
                foreach (var tab in Items())
                {
                    Assert.Contains("analysisTab", tab.Classes);
                    // The panels' tab look: the current tab on the panel color with the accent below it, the others muted.
                    var text = Color.Parse(tab.IsSelected ? palette.Text : palette.TextMuted);
                    Assert.Equal(text, Assert.IsAssignableFrom<ISolidColorBrush>(tab.Foreground).Color);
                    Assert.Equal(new Thickness(0, 0, 0, 2), tab.BorderThickness);
                    if (tab.IsSelected)
                    {
                        Assert.Equal(Color.Parse(palette.ActiveAccent), Assert.IsAssignableFrom<ISolidColorBrush>(tab.BorderBrush).Color);
                        Assert.Equal(Color.Parse(palette.Panel), Assert.IsAssignableFrom<ISolidColorBrush>(tab.Background).Color);
                    }
                    // Fluent's underline pipe, which made a lone tab read as a link, is not drawn.
                    Assert.DoesNotContain(tab.GetVisualDescendants().OfType<Border>(), border => border.Name == "PART_SelectedPipe" && border.IsEffectivelyVisible);
                }
                using var frame = new RenderTargetBitmap(new PixelSize(1180, 780)); frame.Render(window);
                frame.Save(Path.Combine(output, $"l04-tabs-{theme}.png"), new PngBitmapEncoderOptions());
            }
            // A setup tab takes its scope's name once its scan shows results.
            tabs.SelectedIndex = 3; Frame(window);
            await setup.StartAsync([downloads]);
            await Until(() => { Frame(window); return Items()[3].Header as string == "Downloads"; }, () => Items()[3].Header as string ?? "");
            Assert.Equal("Downloads", AutomationProperties.GetName(Items()[3]));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); await setup.CloseCompletion; }
    }

    // A tab's name stands inside other names and texts. The marks that keep it apart from the words around it are no part of
    // a name from outside there, so none of them is written out as an escape. What a screen reader says has none.
    [AvaloniaFact]
    public async Task AnalysisTabNamesKeepTheMarksOfTheirDirectionInsideOtherTexts()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles();
        var inventory = Fixture() with { Origin = AnalysisOrigin.ImportedInventory };
        using var first = new DiskSpaceViewModel(inventory); await first.RebuildAsync(true);
        using var second = new DiskSpaceViewModel(inventory); await second.RebuildAsync(true);
        using var language = Loc.UseForTest("qps-plocm", isolation: true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780, FontSize = 13 };
        try
        {
            window.AddSession(first); window.AddSession(second); window.Show(); Frame(window);
            var items = window.GetVisualDescendants().OfType<TabControl>().Single().Items.OfType<TabItem>().ToArray();
            Assert.Equal(2, items.Length);
            var closing = items.Select(item => item.GetVisualDescendants().OfType<Button>().Single()).ToArray();
            Assert.True(window.GetVisualDescendants().OfType<AnalysisTreeTable>().Single(table => table.IsEffectivelyVisible).Focus());
            EscKey(window);
            string?[] spoken = [.. items.Select(AutomationProperties.GetName), .. closing.Select(AutomationProperties.GetName)];
            Assert.All(spoken, name =>
            {
                Assert.Contains("Fixture", name, StringComparison.Ordinal);
                Assert.Same(name, TextDirection.StripIsolates(name!));
                Assert.DoesNotContain("\\u", name, StringComparison.Ordinal);
            });
            string?[] drawn =
            [
                .. items.Select(item => item.Header as string),
                .. closing.Select(button => Assert.IsType<RichTip>(ToolTip.GetTip(button)).GetLogicalDescendants().OfType<TextBlock>().First().Text),
                EscQuestion(window)
            ];
            // Ordinal: a comparison by the rules of a culture passes over the marks.
            Assert.All(drawn, text =>
            {
                Assert.Contains((char)0x2068 + "Fixture" + (char)0x2069, text, StringComparison.Ordinal);
                Assert.DoesNotContain("\\u", text, StringComparison.Ordinal);
            });
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
