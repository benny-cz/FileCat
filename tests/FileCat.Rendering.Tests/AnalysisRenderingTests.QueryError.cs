using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// M-20: an invalid query shows its error in the headline, never "applying filter".
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task AnInvalidQueryShowsItsErrorInsteadOfApplyingFilter()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        string Headline() => window.GetVisualDescendants().OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "AnalysisReadingCoverage").Text ?? "";
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            model.Query = "size:nope"; await model.RebuildAsync(true); Frame(window);
            Assert.NotNull(model.FilterError);
            Assert.Contains("Filter not applied", Headline(), StringComparison.Ordinal);
            Assert.DoesNotContain("applying filter", Headline(), StringComparison.Ordinal);
            model.Query = "name:a"; await model.RebuildAsync(true); Frame(window);
            Assert.Null(model.FilterError);
            Assert.DoesNotContain("Filter not applied", Headline(), StringComparison.Ordinal);
            Assert.DoesNotContain("applying filter", Headline(), StringComparison.Ordinal);
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
