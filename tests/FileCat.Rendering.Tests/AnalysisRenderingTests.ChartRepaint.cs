using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// H-02, review round 1, #8: a repaint that keeps the layout (focus, hover, refresh) reads no folder's children again.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>A tree that counts how often a chart asks for a folder's children.</summary>
    private sealed class CountingChartData(AnalysisTree tree) : IAnalysisChartData
    {
        public int ChildrenRead;
        public AnalysisMetric Metric => tree.Metric;
        public DateTimeOffset ObservedUtc => tree.ObservedUtc;
        public ImmutableDictionary<string, AnalysisTreeItem> Items => tree.Items;
        public string ParentOf(string key) => tree.ParentOf(key);
        public string NameOf(string key) => tree.NameOf(key);
        public UInt128 ScopeValue(string key) => tree.ScopeValue(key);
        public ImmutableArray<AnalysisTreeItem> ChildrenOf(string key) { ChildrenRead++; return tree.ChildrenOf(key); }
    }

    [AvaloniaFact]
    public async Task ATreemapRepaintThatKeepsItsLayoutReadsNoFolderAgain()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var data = new CountingChartData(model.Tree!);
        var chart = new TreemapControl();
        var window = new Window { Width = 900, Height = 600, Content = chart };
        try
        {
            window.Show(); Frame(window);
            chart.SetView(data, "n:1", null, []); Frame(window); Frame(window);
            int laidOut = data.ChildrenRead;
            Assert.True(laidOut > 0);
            // A new focus, a hover and a plain refresh repaint the same layout: its folders' tints are already known.
            var tile = chart.DrawnParts.First(part => part.Item.Kind == AnalysisKind.Directory).Item.Key;
            chart.SetView(data, "n:1", tile, []); Frame(window);
            chart.InvalidateVisual(); Frame(window);
            chart.SetView(data, "n:1", null, []); Frame(window);
            Assert.Equal(laidOut, data.ChildrenRead);
            // A new layout reads them again.
            window.Width = 700; Frame(window); Frame(window);
            Assert.True(data.ChildrenRead > laidOut);
        }
        finally { window.Close(); }
    }
}
