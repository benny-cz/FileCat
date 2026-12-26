using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-10, review round 1, #12 and round 2, M2: every segment of 15° or more is labelled, and a label lies inside its segment,
// near 3 and 9 o'clock too, where an upright label runs across the ring rather than along it.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>Two rings: half the bytes in a folder whose segment runs from 12 to 6 o'clock, beside two smaller ones.</summary>
    private static AnalysisSnapshot SideLabelFixture()
    {
        var nodes = ImmutableArray.CreateBuilder<AnalysisNode>(); var objects = ImmutableArray.CreateBuilder<AnalysisObject>();
        var facts = ImmutableArray.CreateBuilder<StorageFact>();
        ulong next = 1;
        ulong Folder(ulong parent, string name) { ulong id = next++; nodes.Add(new(id, "r", parent, name, AnalysisKind.Directory)); return id; }
        void File(ulong parent, string name, long bytes)
        {
            ulong id = next++; string obj = "o" + id;
            nodes.Add(new(id, "r", parent, name, AnalysisKind.File, obj));
            objects.Add(new(obj, "device:" + obj, AnalysisMeasurement.Known((UInt128)bytes), AnalysisMeasurement.Known(1)));
            facts.Add(new(obj, obj, null, "primary", "fixture", AnalysisMeasurement.Known((UInt128)bytes), "fixture", DateTimeOffset.UnixEpoch, []));
        }
        const long MiB = 1024 * 1024;
        ulong root = Folder(0, "Fixture");
        ulong videos = Folder(root, "Videos collection");
        File(videos, "holiday.mp4", 30 * MiB); File(videos, "trip.mp4", 10 * MiB);
        ulong documents = Folder(root, "Documents");
        File(documents, "taxes.pdf", 12 * MiB); File(documents, "letter.docx", 8 * MiB);
        File(Folder(root, "Music"), "album.flac", 20 * MiB);
        return new(new(Guid.NewGuid(), 1, 1, "side-label-fixture", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            [new("r", "file", "Fixture", "/fixture", "fixture-device", IdentityAssurance.Verified, "Fixture")],
            nodes.ToImmutable(), objects.ToImmutable(), facts.ToImmutable(), [], new(), AnalysisPhase.Finished, NamespaceCoverage.CompleteUnderPolicy);
    }

    // The chart alone, at a fixed size, at the product's type sizes: 14 px (15 px comfortable), and 12 px.
    [AvaloniaTheory]
    [InlineData(12.0)]
    [InlineData(14.0)]
    [InlineData(15.0)]
    public async Task EveryWideSegmentIsLabelledInsideItselfAlsoAtThreeOClock(double fontSize)
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(SideLabelFixture()); await model.RebuildAsync(true);
        var chart = new SunburstControl();
        chart.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, fontSize);
        var window = new Window { Width = 560, Height = 560, Content = chart };
        try
        {
            window.Show(); Frame(window);
            chart.SetView(model.Tree!, model.Selection.Scope, null, []); Frame(window); Frame(window);
            var plot = chart.PlotArea; double radius = Math.Min(plot.Width, plot.Height) / 2;
            // The large folder's segment is the one at 3 o'clock, in the innermost of the two rings.
            string videos = model.Tree!.Items.Values.Single(item => item.Name == "Videos collection").Key;
            Assert.Contains(Enumerable.Range(30, 30).Select(percent => chart.KeyAt(plot.Center + new Vector(radius * percent / 100.0, 0))), key => key == videos);
            // Every segment of 15° or more, in both rings, shows its name and size: in itself, or in a callout beside it.
            UInt128 total = model.Tree.ScopeValue(model.Selection.Scope);
            var wide = chart.DrawnParts.Where(part => (double)part.Item.Value / (double)total * 360 >= 15).Select(part => part.Item).ToArray();
            Assert.Equal(8, wide.Length);
            foreach (var item in wide)
                Assert.True(chart.DrawnLabels.Any(label => label.Key == item.Key), $"{item.Name} ({(double)item.Value / (double)total * 360:F0}°) has no label at {fontSize} px.");
            // The largest, whose middle is at 3 o'clock, is labelled in its own segment rather than beside it.
            Assert.Contains(chart.DrawnLabels, label => label.Key == videos && !label.Callout);
            foreach (var callout in chart.DrawnLabels.Where(label => label.Callout))
                Assert.True(new Rect(chart.Bounds.Size).Contains(callout.Box), $"The callout \"{callout.Text}\" ({callout.Box}) leaves the chart.");
            var labels = chart.DrawnLabels.Where(label => !label.Callout).ToArray();
            foreach (var label in labels)
            {
                var box = label.Box.Deflate(0.5);
                for (int i = 0; i <= 8; i++)
                    for (int j = 0; j <= 8; j++)
                    {
                        var point = new Point(box.Left + box.Width * i / 8, box.Top + box.Height * j / 8);
                        string? under = chart.KeyAt(point);
                        Assert.True(under == label.Key, $"The label \"{label.Text}\" ({label.Box}) reaches {point}, over {(under is null ? "no segment" : model.Tree.NameOf(under))}.");
                    }
            }
        }
        finally { window.Close(); }
    }

    // Review round 2, M2: where a ring is too thin for any label, a wide segment's name and size go in a callout beside it,
    // clear of the other labels. Review round 3, L1: callouts stand beside the rings, so the chart is wide, as the window's is.
    [AvaloniaFact]
    public async Task AWideSegmentInATooThinRingGetsACallout()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var chart = new SunburstControl();
        chart.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, 15.0);
        var window = new Window { Width = 720, Height = 360, Content = chart };
        try
        {
            window.Show(); Frame(window);
            chart.SetView(model.Tree!, model.Selection.Scope, null, []); Frame(window); Frame(window);
            UInt128 total = model.Tree!.ScopeValue(model.Selection.Scope);
            var wide = chart.DrawnParts.Where(part => (double)part.Item.Value / (double)total * 360 >= 15).Select(part => part.Item).ToArray();
            Assert.True(wide.Length >= 5, wide.Length + " wide segments");
            foreach (var item in wide)
                Assert.True(chart.DrawnLabels.Any(label => label.Key == item.Key), $"{item.Name} has no label.");
            var callouts = chart.DrawnLabels.Where(label => label.Callout).ToArray();
            Assert.NotEmpty(callouts);
            var chartArea = new Rect(chart.Bounds.Size);
            foreach (var callout in callouts)
            {
                Assert.True(chartArea.Contains(callout.Box), $"The callout \"{callout.Text}\" ({callout.Box}) leaves the chart.");
                Assert.DoesNotContain(chart.DrawnLabels, other => other.Key != callout.Key && other.Box.Intersects(callout.Box));
            }
        }
        finally { window.Close(); }
    }
    /// <summary>
    /// A dense sunburst, as review round 3 probed it: <paramref name="levels"/> levels of <paramref name="fanout"/> equal
    /// folders each, <paramref name="fanout"/> equal files in each deepest folder, and long names ("Project documents 2-0");
    /// beside them a small file, a narrow segment in the first ring.
    /// </summary>
    private static AnalysisSnapshot DenseSunburstFixture(int levels, int fanout)
    {
        var nodes = ImmutableArray.CreateBuilder<AnalysisNode>(); var objects = ImmutableArray.CreateBuilder<AnalysisObject>();
        var facts = ImmutableArray.CreateBuilder<StorageFact>();
        ulong next = 1;
        void Level(ulong parent, string name, int depth)
        {
            for (int index = 0; index < fanout; index++)
            {
                string child = depth == 0 ? "Project documents " + index : name + "-" + index;
                ulong id = next++;
                if (depth == levels)
                {
                    string obj = "o" + id;
                    nodes.Add(new(id, "r", parent, child + ".bin", AnalysisKind.File, obj));
                    objects.Add(new(obj, "device:" + obj, AnalysisMeasurement.Known(1 << 20), AnalysisMeasurement.Known(1)));
                    facts.Add(new(obj, obj, null, "primary", "fixture", AnalysisMeasurement.Known(1 << 20), "fixture", DateTimeOffset.UnixEpoch, []));
                }
                else { nodes.Add(new(id, "r", parent, child, AnalysisKind.Directory)); Level(id, child, depth + 1); }
            }
        }
        nodes.Add(new(next++, "r", 0, "Fixture", AnalysisKind.Directory));
        Level(1, "", 0);
        ulong notes = next++; long all = (long)Math.Pow(fanout, levels + 1) << 20;
        nodes.Add(new(notes, "r", 1, "notes.txt", AnalysisKind.File, "notes"));
        objects.Add(new("notes", "device:notes", AnalysisMeasurement.Known((UInt128)(all / 40)), AnalysisMeasurement.Known(1)));
        facts.Add(new("notes", "notes", null, "primary", "fixture", AnalysisMeasurement.Known((UInt128)(all / 40)), "fixture", DateTimeOffset.UnixEpoch, []));
        return new(new(Guid.NewGuid(), 1, 1, "dense-sunburst-fixture", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            [new("r", "file", "Fixture", "/fixture", "fixture-device", IdentityAssurance.Verified, "Fixture")],
            nodes.ToImmutable(), objects.ToImmutable(), facts.ToImmutable(), [], new(), AnalysisPhase.Finished, NamespaceCoverage.CompleteUnderPolicy);
    }

    // Review round 3, L1: in dense sunbursts no callout overlaps a label or another callout, and none covers the rings: they
    // stand in columns beside them, or in the plot's corners where it is square. Where the chart is wide, as the window's
    // chart is, every segment of 15° or more is named, inside its ring or by a callout; a narrow focused one is named too.
    [AvaloniaTheory]
    [InlineData(856, 336, 14.0, 3, 3, true)]
    [InlineData(720, 360, 12.0, 2, 4, true)]
    [InlineData(1100, 480, 15.0, 5, 2, true)]
    [InlineData(300, 300, 14.0, 3, 3, false)]
    [InlineData(420, 420, 15.0, 5, 2, false)]
    [InlineData(360, 360, 12.0, 2, 4, false)]
    [InlineData(560, 560, 15.0, 3, 3, false)]
    public async Task DenseSunburstCalloutsNeverOverlapAndNameEveryWideSegment(int width, int height, double fontSize, int levels, int fanout, bool wide)
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DenseSunburstFixture(levels, fanout)); await model.RebuildAsync(true);
        var chart = new SunburstControl();
        chart.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, fontSize);
        var window = new Window { Width = width, Height = height, Content = chart };
        try
        {
            window.Show(); Frame(window);
            chart.SetView(model.Tree!, model.Selection.Scope, null, []); Frame(window); Frame(window);
            UInt128 total = model.Tree!.ScopeValue(model.Selection.Scope);
            double Degrees(AnalysisTreeItem item) => (double)item.Value / (double)total * 360;
            var narrow = chart.DrawnParts.Select(part => part.Item).Where(item => Degrees(item) < 15).MinBy(Degrees)!;
            chart.SetView(model.Tree!, model.Selection.Scope, narrow.Key, []); Frame(window); Frame(window);
            var labels = chart.DrawnLabels;
            var plot = chart.PlotArea; double radius = Math.Min(plot.Width, plot.Height) / 2;
            Assert.True(labels.Any(label => label.Key == narrow.Key), $"The focused {narrow.Name} is not named.");
            if (wide)
            {
                var wideItems = chart.DrawnParts.Select(part => part.Item).Where(item => Degrees(item) >= 15).ToArray();
                Assert.True(wideItems.Length >= 12, wideItems.Length + " wide segments");
                Assert.Contains(labels, label => label.Callout);
                foreach (var item in wideItems)
                    Assert.True(labels.Any(label => label.Key == item.Key), $"{item.Name} ({Degrees(item):F0}°) is not named.");
            }
            foreach (var callout in labels.Where(label => label.Callout))
            {
                Assert.True(new Rect(chart.Bounds.Size).Contains(callout.Box), $"The callout \"{callout.Text}\" ({callout.Box}) leaves the chart.");
                var over = labels.FirstOrDefault(other => other != callout && other.Box.Intersects(callout.Box));
                Assert.True(over.Key is null, $"The callout \"{callout.Text}\" ({callout.Box}) overlaps \"{over.Text}\" ({over.Box}).");
                if (callout.Key == narrow.Key) continue;
                double dx = Math.Max(0, Math.Max(callout.Box.Left - plot.Center.X, plot.Center.X - callout.Box.Right));
                double dy = Math.Max(0, Math.Max(callout.Box.Top - plot.Center.Y, plot.Center.Y - callout.Box.Bottom));
                Assert.True(dx * dx + dy * dy >= radius * radius, $"The callout \"{callout.Text}\" ({callout.Box}) covers the rings.");
            }
        }
        finally { window.Close(); }
    }
    // Review round 4, L-C: in the private-index view's smallest chart (316x300) no column beside the rings has room, and a
    // long scope name widens the centre; the focused segment's callout then moves as far as the plot's top or bottom edge,
    // so every segment is named while it is focused. Before, the callout gave up after three chip heights either way, and 15
    // of these 121 segments went unnamed.
    [AvaloniaFact]
    public async Task AFocusedSegmentIsNamedInASmallChartWithAWideCentre()
    {
        using var styles = new ProductStyles();
        var snapshot = DenseSunburstFixture(3, 3);
        snapshot = snapshot with { Nodes = [snapshot.Nodes[0] with { Name = "Project documents archive 2024" }, .. snapshot.Nodes.Skip(1)] };
        using var model = new DiskSpaceViewModel(snapshot); await model.RebuildAsync(true);
        var chart = new SunburstControl();
        chart.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, 14.0);
        var window = new Window { Width = 316, Height = 300, Content = chart };
        try
        {
            window.Show(); Frame(window);
            chart.SetView(model.Tree!, model.Selection.Scope, null, []); Frame(window); Frame(window);
            var items = chart.DrawnParts.Select(part => part.Item).ToArray();
            Assert.True(items.Length > 100, items.Length + " segments");
            var unnamed = new List<string>();
            foreach (var item in items)
            {
                chart.SetView(model.Tree!, model.Selection.Scope, item.Key, []); Frame(window);
                var labels = chart.DrawnLabels;
                if (!labels.Any(label => label.Key == item.Key)) unnamed.Add(item.Name);
                foreach (var label in labels)
                    Assert.DoesNotContain(labels, other => other != label && other.Box.Intersects(label.Box));
            }
            Assert.Empty(unnamed);
        }
        finally { window.Close(); }
    }

    // Review round 4, L-C: the chart's accessible name names the selected entry and its amount, as its label or callout
    // does, so it is named also where the chart has no room to draw either.
    [AvaloniaFact]
    public async Task TheChartsAccessibleNameNamesTheSelectedEntry()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DenseSunburstFixture(2, 3)); await model.RebuildAsync(true);
        var tree = model.Tree!;
        var entry = tree.ChildrenOf(model.Selection.Scope).First();
        foreach (var chart in new AnalysisChartControl[] { new TreemapControl(), new SunburstControl() })
        {
            chart.SetView(tree, model.Selection.Scope, null, []);
            Assert.DoesNotContain("Selected:", AutomationProperties.GetName(chart));
            chart.SetView(tree, model.Selection.Scope, entry.Key, []);
            Assert.Contains($" Selected: {entry.Name} · {DiskSpaceViewModel.ValueText(entry, tree.Metric)}.", AutomationProperties.GetName(chart));
            chart.SetView(tree, model.Selection.Scope, model.Selection.Scope, []);
            Assert.DoesNotContain("Selected:", AutomationProperties.GetName(chart));
        }
    }
}
