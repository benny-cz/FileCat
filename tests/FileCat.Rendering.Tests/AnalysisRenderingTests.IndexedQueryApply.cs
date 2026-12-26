using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-24: Enter applies the private-index query; other changes keep the applied query and mark the typed one as not applied.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task EnterAppliesTheIndexedQueryAndAMetricChangeKeepsTheAppliedOne()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var list = IndexedList(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Filter indexed observations");
            bool Unapplied() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Not applied" && text.IsEffectivelyVisible);
            // The files the source folder shows under the applied query.
            async Task<string[]> ShownFiles()
            {
                await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(); });
                if (list.Items.OfType<AnalysisHierarchyRow>().All(row => row.Path.Kind == AnalysisKind.Directory))
                {
                    var folder = list.Items.OfType<AnalysisHierarchyRow>().First(row => row.Path.ParentId == 0);
                    list.SelectedItem = folder; Click(window, "Explore selected folder");
                    await Until(() => { Frame(window); return list.Items.OfType<AnalysisHierarchyRow>().Any(row => row.Path.Kind == AnalysisKind.File); });
                }
                return list.Items.OfType<AnalysisHierarchyRow>().Where(row => row.Path.Kind == AnalysisKind.File && row.IsMatch).Select(row => row.Path.Name).ToArray();
            }

            // Typing marks the query as not applied; Enter applies it.
            Assert.True(query.Focus()); query.Text = "name:file-0001.bin"; Frame(window);
            Assert.True(Unapplied());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            // The applied query leaves one matching file under the top folder.
            await Until(() => { Frame(window); return !Unapplied() && list.Items.OfType<AnalysisHierarchyRow>().SingleOrDefault() is { Logical.Files: 1 }; });
            Assert.Equal(new[] { "file-0001.bin" }, await ShownFiles());

            // A metric change with other text typed keeps the applied query, and the typed one stays marked.
            query.Text = "name:file-0002.bin"; Frame(window); Assert.True(Unapplied());
            var metric = window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed metric");
            metric.SelectedIndex = (int)AnalysisMetric.FileSize;
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.StartsWith("Size", StringComparison.Ordinal) == true) &&
                list.Items.OfType<AnalysisHierarchyRow>().SingleOrDefault() is { Logical.Files: 1 }; });
            Assert.Equal(new[] { "file-0001.bin" }, await ShownFiles());
            Assert.True(Unapplied()); Assert.Equal("name:file-0002.bin", query.Text);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // Review round 1, #5: a query that cannot be applied says why beside it, and later rebuilds keep the query shown.
    [AvaloniaFact]
    public async Task AnIndexedQueryThatCannotBeAppliedSaysWhyAndLaterRebuildsKeepTheShownQuery()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow { Width = 1180, Height = 900 };
        await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Filter indexed observations");
            bool Unapplied() => window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Not applied" && text.IsEffectivelyVisible);
            TextBlock Error() => window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "IndexedQueryError");
            // Review round 2, nit b: the live region is named by the reason it shows, so the reason is what it announces.
            string Announced() => Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(Error()).GetName();
            await Until(() => { Frame(window); return IndexedList(window).Items.OfType<AnalysisHierarchyRow>().Any(); });
            Assert.True(query.Focus()); query.Text = "size>bogus-unit"; Frame(window);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => { Frame(window); return CapturedScopeStatus(window).StartsWith("The previous view remains displayed", StringComparison.Ordinal); },
                () => CapturedScopeStatus(window));
            // The typed query is marked as not applied, with its error beside it.
            Assert.True(Unapplied());
            Assert.True(Error().IsEffectivelyVisible); Assert.False(string.IsNullOrWhiteSpace(Error().Text));
            string reason = Error().Text!;
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetName(Error())), "The live region has the fixed name " + AutomationProperties.GetName(Error()));
            Assert.Equal(reason, Announced());
            // A metric change keeps the query shown (none), so it applies rather than failing on the bad query again.
            var metric = window.GetVisualDescendants().OfType<ComboBox>().Single(combo => AutomationLabel(combo) == "Indexed metric");
            metric.SelectedIndex = (int)AnalysisMetric.FileSize;
            await Until(() => { Frame(window); return window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.StartsWith("Size", StringComparison.Ordinal) == true); },
                () => CapturedScopeStatus(window));
            Assert.DoesNotContain("The previous view remains displayed", CapturedScopeStatus(window), StringComparison.Ordinal);
            Assert.True(Unapplied()); Assert.Equal("size>bogus-unit", query.Text);
            // The reason stays while the query is the one typed (review round 2, nit b), in the field's help too.
            Assert.True(Error().IsEffectivelyVisible); Assert.Equal(reason, Error().Text);
            Assert.Equal("Not applied: " + reason, AutomationProperties.GetHelpText(query));
            // Editing the query retires its error.
            query.Text = "size>1"; Frame(window);
            Assert.False(Error().IsEffectivelyVisible); Assert.True(Unapplied());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
