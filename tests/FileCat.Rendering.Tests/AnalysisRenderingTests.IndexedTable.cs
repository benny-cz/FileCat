using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-07 in the private-index view: the memory table's header, share column, icons, badges and numbers-only cells.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheIndexedTableHasTheDiskUsageTableBasics()
    {
        OrdinaryPreparation();
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), "Needs a listing-denied folder whose own metadata stays readable.");
        using var styles = new ProductStyles();
        using var profile = new PreparationFixture();
        string input = Path.Combine(profile.Root, "input");
        string locked = Directory.CreateDirectory(Path.Combine(input, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "unseen.txt"), "inside the unreadable folder");
        File.WriteAllBytes(Path.Combine(input, "large.bin"), new byte[96 * 1024]);
        File.WriteAllBytes(Path.Combine(input, "small.bin"), new byte[8 * 1024]);
        Directory.CreateDirectory(Path.Combine(input, "empty folder"));
        var window = new DiskSpaceWindow { Width = 1600, Height = 900 };
        var token = TestContext.Current.CancellationToken;
        using (new DeniedListing(locked))
        {
            window.Show();
            try
            {
                var result = await window.AddOwnedAcquisitionAsync(profile.Services, async cancellation =>
                {
                    var owner = await AnalysisIndexedAcquisition.PrepareAsync(profile.Services, cancellation, indexedStorage: true);
                    try { await StartAcquiredAsync(owner, profile, input); return owner; }
                    catch { await owner.DisposeAsync(); throw; }
                }, cancellation: token);
                await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<ListBox>().Any(box => AutomationLabel(box) == "Indexed analysis entries"); });
                var list = IndexedList(window);
                await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(); });
                if (!list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "large.bin"))
                {
                    list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>()); Click(window, "Explore selected folder");
                    await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "large.bin"); });
                }
                Frame(window); Frame(window);

                // The header names the columns, the value column after the measure. Since L-07 each heading is a button that
                // orders the table, the current order's columns marked ▼ (a share orders as the amount it divides).
                var header = window.GetVisualDescendants().OfType<Grid>().Single(grid => AutomationLabel(grid) == "Indexed table columns");
                string measure = DiskSpaceViewModel.MeasureHeading(result.Indexed!.Metric);
                Assert.Equal(new[] { "Name", measure + " ▼", "% of parent ▼", "File size", "Files", "State" },
                    header.Children.OfType<Button>().OrderBy(Grid.GetColumn).Select(button => ((TextBlock)button.Content!).Text));

                // Each listed row, realized in turn (the list virtualizes).
                var rows = new List<Grid>();
                foreach (var item in list.Items.OfType<AnalysisHierarchyRow>().ToArray())
                {
                    list.ScrollIntoView(item); Frame(window);
                    var container = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(item));
                    rows.Add(container.GetVisualDescendants().OfType<Grid>().First(grid => grid.ColumnDefinitions.Count == 7));
                }
                Assert.Equal(4, rows.Count);
                int shownTenths = 0;
                foreach (var row in rows)
                {
                    string name = AutomationLabel(row)!;
                    // An icon tells folders from files.
                    var icon = row.Children.OfType<StackPanel>().Single(cell => Grid.GetColumn(cell) == 1).Children.OfType<Avalonia.Controls.Shapes.Path>().Single();
                    Assert.Contains(AutomationLabel(icon), new[] { "Folder", "File", "Other entry", "Group" });
                    // Numeric cells hold numbers.
                    foreach (var cell in row.Children.OfType<TextBlock>().Where(cell => Grid.GetColumn(cell) is 2 or 4 or 5))
                        Assert.Matches(@"^[\d\s\u00a0\u202f.,]+([ \u00a0](B|KiB|MiB|GiB|TiB|PiB))?$", cell.Text);
                    var share = row.Children.OfType<Grid>().Single(cell => Grid.GetColumn(cell) == 3);
                    string shareText = AutomationLabel(share) ?? "";
                    bool hasAmount = row.Children.OfType<TextBlock>().Any(cell => Grid.GetColumn(cell) == 2);
                    if (hasAmount) shownTenths += Assert.NotNull(ShareTenths(shareText));
                    else
                    {
                        // A row of unknown size shows "unknown" instead of a share, and carries its state badge.
                        Assert.Equal("unknown", shareText);
                        Assert.Contains(row.Children.OfType<Border>(), badge => Grid.GetColumn(badge) == 6);
                    }
                    var caption = row.Children.OfType<StackPanel>().Single(cell => Grid.GetColumn(cell) == 1).Children.OfType<TextBlock>().Single();
                    Assert.StartsWith(caption.Text + ",", name);
                }
                Assert.Contains(rows, row => AutomationLabel(row)!.StartsWith("locked,", StringComparison.Ordinal));
                // The level's accounting buckets show their shares too; together the shown shares make exactly 100%.
                foreach (var bucket in window.GetVisualDescendants().OfType<Button>().Where(button => AutomationLabel(button)?.StartsWith("Inspect ", StringComparison.Ordinal) == true))
                    shownTenths += bucket.Content is string caption ? ShareTenths(caption[(caption.LastIndexOf(" · ", StringComparison.Ordinal) + 3)..]) ?? 0 : 0;
                Assert.Equal(1000, shownTenths);
            }
            finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        }
    }
}
