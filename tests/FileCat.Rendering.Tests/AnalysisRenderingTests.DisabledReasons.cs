using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;

namespace FileCat.Rendering.Tests;

// M-16: every disabled command says why, to the pointer and to assistive technology.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task EveryDisabledCommandSaysWhy()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        var problems = new List<string>();

        // A live scan that is still reading.
        string input = Path.Combine(fixture.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "held"));
        File.WriteAllBytes(Path.Combine(input, "read.bin"), new byte[7]);
        using var gate = new ManualResetEventSlim(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void BeforeChildren(AnalysisEntry directory, CancellationToken cancellation)
        { if (directory.Name != "held") return; entered.TrySetResult(); gate.Wait(TimeSpan.FromSeconds(25), cancellation); }
        using var live = new DiskSpaceViewModel(fixture.Services, path => OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.Analysis.WindowsAnalysisBackend(path, null, BeforeChildren, null)
            : new UnixAnalysisBackend(path, null, BeforeChildren, null));
        var window = new DiskSpaceWindow(null, null, AnalysisSessionAdmission.Shared, fixture.Services) { Width = 1180, Height = 780 };
        Task? run = null;
        try
        {
            window.AddSession(live, [input]); window.Show(); Frame(window);
            run = live.StartAsync([input]);
            await Until(() => entered.Task.IsCompleted && live.Running && live.Tree is not null, () => live.Status, TimeSpan.FromSeconds(25)); Frame(window);
            problems.AddRange(UnexplainedDisabledCommands(window, "scanning"));
            gate.Set(); await run.WaitAsync(TimeSpan.FromSeconds(25));
            await Until(() => live.Phase == AnalysisPhase.Finished, () => live.Status); await live.RebuildAsync(true); Frame(window);
            problems.AddRange(UnexplainedDisabledCommands(window, "finished"));
            // Pausing is not offered once the scan is over; neither is selecting after it.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Equals(button.Content, "Pause"));
        }
        finally { gate.Set(); if (run is not null) await run.WaitAsync(TimeSpan.FromSeconds(25)); window.ForceClose(); await window.WaitForIndexedCloseAsync(); }

        // An offline result in a window without a FileCat profile.
        using var offline = new DiskSpaceViewModel(Fixture()); await offline.RebuildAsync(true);
        var plain = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            plain.AddSession(offline); plain.Show(); Frame(plain);
            problems.AddRange(UnexplainedDisabledCommands(plain, "offline"));
            Assert.Contains("profile", AutomationProperties.GetHelpText(plain.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save…"))));
            // The keyboard reaches an unavailable command through its frame, and the status line says why.
            var frame = plain.GetVisualDescendants().OfType<Border>().Single(border => border.Child is Button { Content: "Rescan all" });
            Assert.True(frame.Focus(NavigationMethod.Tab)); Frame(plain);
            Assert.Contains(plain.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text?.StartsWith("Rescan all is unavailable: ", StringComparison.Ordinal) == true);
        }
        finally { plain.ForceClose(); await plain.WaitForIndexedCloseAsync(); }

        // The private-index view.
        await using var indexed = await IndexedFixture.CreateAsync();
        var indexedWindow = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            await indexedWindow.AddIndexedSessionAsync(indexed.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
            indexedWindow.Show(); Frame(indexedWindow);
            await Until(() => { Frame(indexedWindow); return IndexedList(indexedWindow).ItemCount > 0; });
            problems.AddRange(UnexplainedDisabledCommands(indexedWindow, "indexed"));
        }
        finally { indexedWindow.ForceClose(); await indexedWindow.WaitForIndexedCloseAsync(); }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>The disabled commands, shown or offered in a menu, that do not give a reason to the tooltip and to automation.</summary>
    private static IEnumerable<string> UnexplainedDisabledCommands(Window window, string state)
    {
        var shown = window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible);
        var offered = window.GetVisualDescendants().OfType<DiskSpaceWindow.AnalysisCommandMenu>().Where(menu => menu.IsEffectivelyVisible)
            .SelectMany(menu => menu.Commands.GetLogicalDescendants().OfType<Button>().Where(button => button.IsVisible && menu.MenuCommand(Caption(button)) is not null));
        foreach (var button in shown.Concat(offered).Distinct().Where(button => !button.IsEnabled))
        {
            string name = Caption(button);
            string? help = AutomationProperties.GetHelpText(button);
            object? tip = ToolTip.GetTip(button);
            string tipText = tip is RichTip rich ? rich.Text : tip?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(help)) yield return $"{state}: {name} has no accessible reason.";
            // The reason is stated as such, after the command's name.
            if (!ToolTip.GetShowOnDisabled(button) || !tipText.Contains("Unavailable: " + help, StringComparison.Ordinal)) yield return $"{state}: {name} shows no reason while disabled.";
        }
        static string Caption(Button button) => button.Content as string ?? AutomationProperties.GetName(button) ?? "(unnamed)";
    }
}
