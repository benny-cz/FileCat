using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// L-17: Copy path, Copy details and Copy summary say in the status line that the clipboard changed, and with what.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task CopiesSayInTheStatusLineWhatTheyCopied()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
        model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
        model.Focus(model.Rows[0].Key);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            string Status() => window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && AutomationProperties.GetAutomationId(text) == "Analysis status").Text ?? "";
            foreach (var (command, what) in new[] { ("Copy path", AnalysisCopied.Path), ("Copy details", AnalysisCopied.Details), ("Copy summary", AnalysisCopied.Summary) })
            {
                Click(window, command);
                await Until(() => { Frame(window); return Status() == DiskSpaceWindow.CopiedMessage(what); }, Status);
            }
            Assert.Equal("Copied the summary to the clipboard.", Status());
            Assert.StartsWith("Fixture", await window.Clipboard!.TryGetTextAsync());
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task IndexedCopiesSayInTheStatusLineWhatTheyCopied()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow(); var explorer = await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
        window.Show(); Frame(window);
        try
        {
            string Status() => window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "Indexed analysis status").Text ?? "";
            var list = IndexedList(window); list.SelectedItem = Assert.Single(list.Items.OfType<AnalysisHierarchyRow>());
            await Until(() => FindAnalysisButton(window, "Copy path")?.IsEnabled == true);
            Click(window, "Copy path");
            await Until(() => Status() == "Copied the path to the clipboard.", Status);
            Click(window, "Copy summary");
            await Until(() => Status() == "Copied the summary to the clipboard.", Status);
            Assert.NotNull(explorer);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
