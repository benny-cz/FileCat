using System.Collections.Immutable;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-06: the treemap lays out down to the files, cut off by an area threshold rather than a depth.
public sealed partial class AnalysisRenderingTests
{
    /// <summary>
    /// A folder like the review's: two videos (31 and 12 MiB) five levels down, documents and downloads near the top, and
    /// a source folder of 400 small files.
    /// </summary>
    private static AnalysisSnapshot DeepFixture()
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
        ulong trips = Folder(Folder(Folder(root, "Media"), "2026"), "Trips");
        File(Folder(trips, "Summer"), "summer.mp4", 31 * MiB);
        File(Folder(trips, "Winter"), "winter.mp4", 12 * MiB);
        ulong documents = Folder(root, "Documents");
        File(documents, "thesis.pdf", 3 * MiB / 2); File(documents, "budget.xlsx", MiB); File(documents, "notes.docx", MiB / 2);
        ulong downloads = Folder(root, "Downloads");
        File(downloads, "setup.exe", 2 * MiB); File(downloads, "photos.zip", 4 * MiB / 5);
        ulong source = Folder(Folder(root, "Projects"), "src");
        for (int i = 0; i < 400; i++) File(source, $"module{i:D3}.cs", 1024 + 97 * (i % 41));
        return new(new(Guid.NewGuid(), 1, 1, "deep-fixture", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            [new("r", "file", "Fixture", "/fixture", "fixture-device", IdentityAssurance.Verified, "Fixture")],
            nodes.ToImmutable(), objects.ToImmutable(), facts.ToImmutable(), [], new(), AnalysisPhase.Finished, NamespaceCoverage.CompleteUnderPolicy);
    }

    [AvaloniaFact]
    public async Task TheTreemapReachesDeepFilesByAreaRatherThanDepth()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(DeepFixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            await Until(() => model.Selection.Scope == "n:1"); Frame(window);
            var chart = window.GetVisualDescendants().OfType<TreemapControl>().Single(control => control.IsEffectivelyVisible);
            var parts = chart.DrawnParts.ToArray();
            // From the folder root, both videos five levels down are tiles of their own that the pointer can reach.
            foreach (string video in new[] { "summer.mp4", "winter.mp4" })
            {
                var tile = Assert.Single(parts, part => part.Item.Name == video);
                Assert.True(tile.Bounds.Width >= 24 && tile.Bounds.Height >= 24, video + ": " + tile.Bounds);
                Assert.Equal(tile.Item.Key, chart.KeyAt(tile.Bounds.Center));
            }
            // The folders that hold them are opened, whatever their depth.
            foreach (string folder in new[] { "Media", "2026", "Trips", "Summer", "Winter" })
                Assert.True(Assert.Single(parts, part => part.Item.Name == folder).Branch, folder);
            // Files drawn as tiles of their own (at least 4×4 px each) hold at least 90% of the scope's bytes.
            UInt128 scope = model.Tree!.ScopeValue("n:1"), shown = 0;
            foreach (var part in parts.Where(part => part.Item.Kind == AnalysisKind.File)) shown += part.Item.Value;
            Assert.True((double)shown / (double)scope >= .9, $"{shown} of {scope}");
            Assert.All(parts.Where(part => part.Item.Kind == AnalysisKind.File && !part.Item.Synthetic),
                part => Assert.True(part.Bounds.Width * part.Bounds.Height >= TreemapControl.MinimumTileSide * TreemapControl.MinimumTileSide - 1e-6 ||
                    parts.Count(other => other.Item.ParentKey == part.Item.ParentKey) == 1, part.Item.Name + ": " + part.Bounds));
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
