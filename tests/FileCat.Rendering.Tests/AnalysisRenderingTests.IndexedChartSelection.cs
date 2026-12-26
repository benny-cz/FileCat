using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-04: in the indexed view a chart click selects the table row, so every command reads one entry.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task IndexedChartClicksSelectTheTableRowAndTheSelectedRowInspectsAgain()
    {
        OrdinaryPreparation();
        using var styles = new ProductStyles();
        using var fixture = new PreparationFixture();
        string root = Path.Combine(fixture.Root, "input");
        Directory.CreateDirectory(Path.Combine(root, "media"));
        for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(root, "media", $"clip-{i}.bin"), new byte[200_000]);
        for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(root, $"note-{i}.txt"), new byte[3_000 + i]);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.Show();
            var opened = await window.AddOwnedAcquisitionAsync(fixture.Services, async token =>
            {
                var owner = await AnalysisIndexedAcquisition.PrepareAsync(fixture.Services, token, indexedStorage: true);
                try { await StartAcquiredAsync(owner, fixture, root); return owner; }
                catch { await owner.DisposeAsync(); throw; }
            });
            var explorer = Assert.IsType<AnalysisDatasetExplorer>(opened.Indexed);
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<ListBox>().Any(box => AutomationLabel(box) == "Indexed analysis entries"); },
                () => ComparisonText(window), TimeSpan.FromSeconds(20));
            var list = IndexedList(window);
            await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(), () => ComparisonText(window), TimeSpan.FromSeconds(20));
            // The index's top level lists the scanned folder; its contents are one level down.
            if (!list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "media"))
            {
                list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
                Click(window, "Explore selected folder");
            }
            await Until(() => list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Name == "media"), () => ComparisonText(window), TimeSpan.FromSeconds(20));
            Frame(window);
            var rows = list.Items.OfType<AnalysisHierarchyRow>().ToArray();
            var media = rows.Single(row => row.Path.Name == "media");
            var note = rows.First(row => row.Path.Name.StartsWith("note-", StringComparison.Ordinal));
            // Another row is selected and inspected first.
            list.SelectedItem = note;
            await Until(() => explorer.Inspection?.Row.Path.Id == note.Path.Id);

            // A click on the folder's tile selects its row; inspector, selection and Explore's target are one entry.
            var chart = window.GetVisualDescendants().OfType<AnalysisChartControl>().Single(control => control.IsEffectivelyVisible);
            var tile = Assert.Single(chart.DrawnParts, part => part.Item.NodeId == media.Path.Id);
            Point? hit = null;
            for (double y = tile.Bounds.Top + 2; y < tile.Bounds.Bottom - 1 && hit is null; y += 3)
                for (double x = tile.Bounds.Left + 2; x < tile.Bounds.Right - 1 && hit is null; x += 3)
                    if (chart.KeyAt(new Point(x, y)) == tile.Item.Key) hit = new Point(x, y);
            Assert.NotNull(hit);
            var origin = chart.TranslatePoint(new Point(0, 0), window)!.Value;
            window.MouseDown(origin + hit.Value, MouseButton.Left); window.MouseUp(origin + hit.Value, MouseButton.Left); Frame(window);
            await Until(() => explorer.Inspection?.Row.Path.Id == media.Path.Id, () => IndexedDetails(window).Text ?? "");
            Assert.Equal(media.Path.Id, Assert.IsType<AnalysisHierarchyRow>(list.SelectedItem).Path.Id);
            Assert.Contains("media", IndexedDetails(window).Text);

            // Clicking the row that is already selected inspects it again, once.
            int before = window.SelectedIndexedInspections!.Value;
            var container = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(list.SelectedItem!));
            var center = container.TranslatePoint(new Point(container.Bounds.Width / 2, container.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left); window.MouseUp(center, MouseButton.Left); Frame(window);
            await Until(() => window.SelectedIndexedInspections == before + 1);
            Frame(window);
            Assert.Equal(before + 1, window.SelectedIndexedInspections);
            Assert.Equal(media.Path.Id, explorer.Inspection?.Row.Path.Id);

            // "Explore selected folder" opens that same entry.
            Click(window, "Explore selected folder");
            await Until(() => explorer.Page?.ParentId == media.Path.Id, () => ComparisonText(window), TimeSpan.FromSeconds(20));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
