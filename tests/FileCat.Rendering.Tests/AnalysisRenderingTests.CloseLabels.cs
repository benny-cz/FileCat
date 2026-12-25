using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FileCat.App.ViewModels;
using FileCat.App.Views;

namespace FileCat.Rendering.Tests;

// L-05: the window's information dialogs close with the standard "Close", not "Close coverage details" or "Close limits".
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task InformationDialogsCloseWithTheStandardClose()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(LayoutFixture()); await model.RebuildAsync(true);
        model.Focus("n:1", open: true); await Until(() => model.Rows.Length == 14);
        model.Focus(model.Rows[0].Key);
        // Narrow enough that the inspector is a dialog of its own ("Inspect selection").
        var window = new DiskSpaceWindow { Width = 600, Height = 700, FontSize = 13 };
        try
        {
            window.AddSession(model); window.Show(); Frame(window); Frame(window);
            foreach (string opener in new[] { "Coverage details", "Resource limits…", "Inspect selection" })
            {
                // Resource limits… is reached through the Analysis actions menu; Coverage details opens after reading.
                Click(window, opener);
                Button[] Closes() => window.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Content as string == "Close").ToArray();
                await Until(() => { Frame(window); return Closes().Length != 0; }, () => opener + " opened no dialog with Close.");
                var close = Assert.Single(Closes());
                Assert.True(close.IsDefault && close.IsCancel, opener + ": Close is not the dialog's default and cancel.");
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible &&
                    button.Content is string text && text.StartsWith("Close ", StringComparison.Ordinal) && text != "Close");
                Click(close); Frame(window);
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button =>
                    button.IsEffectivelyVisible && button.Content as string == "Close");
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
