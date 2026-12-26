using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls.DiskSpace;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Commands;

namespace FileCat.Rendering.Tests;

// H-03: Esc is one step back in every tab kind. A focused text box takes it first (a query is cleared, then left for the
// chart); elsewhere it closes the current tab only, after asking when that tab shows results or holds typed setup work.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task EscInAQueryClearsItThenLeavesTheFieldForTheChartAndNeverClosesTheWindow()
    {
        using var styles = new ProductStyles();
        using var model = new DiskSpaceViewModel(Fixture()); await model.RebuildAsync(true);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(model); window.Show(); Frame(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Filter observations");
            Assert.True(query.Focus()); query.Text = "picture";
            await Until(() => model.Query == "picture");
            EscKey(window);
            Assert.Equal("", query.Text); Assert.Same(query, EscFocused(window));
            Assert.True(window.IsVisible); Assert.Equal(1, window.SessionCount); Assert.Null(EscQuestion(window));
            // The cleared query applies as typing it away would.
            await Until(() => model.Query == "");
            EscKey(window);
            Assert.IsType<TreemapControl>(EscFocused(window));
            Assert.True(window.IsVisible); Assert.Equal(1, window.SessionCount); Assert.Null(EscQuestion(window));
            // Without a chart (the Table view), the table takes the keyboard instead.
            window.GetVisualDescendants().OfType<FileCat.App.Controls.DiskSpace.AnalysisViewSwitch>().Single(view => AutomationLabel(view) == "Chart view").SelectedIndex = 2; Frame(window);
            Assert.True(query.Focus()); EscKey(window);
            Assert.True(window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Ranked analysis entries").IsKeyboardFocusWithin);
            Assert.True(window.IsVisible); Assert.Equal(1, window.SessionCount); Assert.Null(EscQuestion(window));
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task EscOnATabWithResultsAsksAboutThatTabOnlyAndNeverClosesOtherTabs()
    {
        using var styles = new ProductStyles();
        using var temporary = new DiskSpaceViewModel(Fixture()); await temporary.RebuildAsync(true);
        using var imported = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await imported.RebuildAsync(true);
        Assert.True(temporary.HasTemporaryWork); Assert.False(imported.HasTemporaryWork);
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(temporary); window.AddSession(imported); window.Show(); Frame(window);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single(); Assert.Equal(1, tabs.SelectedIndex);
            Assert.True(EscVisibleTable(window).Focus());
            // Results that closing would not discard still take a question: a key is pressed by mistake more easily than a button.
            EscKey(window);
            Assert.Equal("Close Fixture (imported)?", EscQuestion(window));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text == "This tab holds no temporary results or unsaved review references, so closing it discards nothing. Other tabs stay open.");
            // Esc answers the question with Keep open, and the keyboard returns to the table.
            EscKey(window);
            Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount); Assert.True(EscVisibleTable(window).IsKeyboardFocusWithin);
            // Enter takes its default, which closes this tab and no other.
            EscKey(window);
            Assert.Equal("Close Fixture (imported)?", EscQuestion(window));
            Assert.Equal("Close tab", Assert.IsType<Button>(EscFocused(window)).Content);
            EscPress(window, Key.Enter, PhysicalKey.Enter);
            Assert.Null(EscQuestion(window)); Assert.Equal(1, window.SessionCount); Assert.True(window.IsVisible);
            Assert.Equal("Fixture", Assert.IsAssignableFrom<TabItem>(tabs.SelectedItem).Header);
            // The keyboard went to the tab shown now, not to the window.
            Assert.IsType<TreemapControl>(EscFocused(window));
            // Temporary results ask the preserving question, whose default keeps them.
            EscKey(window);
            Assert.Equal("Close Fixture?", EscQuestion(window));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text?.Contains("Other tabs stay open.", StringComparison.Ordinal) == true);
            Assert.Equal("Keep open", Assert.IsType<Button>(EscFocused(window)).Content);
            EscPress(window, Key.Enter, PhysicalKey.Enter);
            Assert.Null(EscQuestion(window)); Assert.Equal(1, window.SessionCount); Assert.True(window.IsVisible);
            Assert.False(temporary.Running); Assert.NotNull(temporary.Tree);
            // The last tab's close takes the then empty window with it.
            EscKey(window); Click(window, "Stop and close");
            await Until(() => !window.IsVisible);
            Assert.Equal(0, window.SessionCount);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task EscInALocationOrExclusionBoxKeepsTheTypedTextAndLeavesTheField()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string typed = Path.Combine(fixture.Root, "typed location");
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(new DiskSpaceViewModel(fixture.Services), [typed]); window.Show(); Frame(window);
            var location = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Analysis location 1");
            Assert.True(location.Focus()); EscKey(window);
            // A location is typed work, not a query: Esc leaves it as typed. Before any result there is no chart or table,
            // so the tab's header takes the keyboard.
            Assert.Equal(typed, location.Text);
            Assert.Equal("New analysis", Assert.IsAssignableFrom<TabItem>(EscFocused(window)).Header);
            Assert.True(window.IsVisible); Assert.Equal(1, window.SessionCount); Assert.Null(EscQuestion(window));
            ShowSetupOptions(window);
            window.GetVisualDescendants().OfType<Expander>().Single(expander => Equals(expander.Header, "Exclude folders…")).IsExpanded = true; Frame(window);
            var exclusions = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Excluded folders for location 1");
            Assert.True(exclusions.Focus()); exclusions.Text = "Projects/Cache"; EscKey(window);
            Assert.Equal("Projects/Cache", exclusions.Text); Assert.Equal(typed, location.Text);
            Assert.IsAssignableFrom<TabItem>(EscFocused(window)); Assert.True(window.IsVisible); Assert.Null(EscQuestion(window));
            // Review round 2, L4: the typed exclusion is work the tab would discard, so the next Esc asks first, and the
            // keyboard's first choice keeps the tab: Esc in the question leaves everything as typed.
            EscKey(window);
            await Until(() => EscQuestion(window) == "Close New analysis?");
            Assert.Contains(DiskSpaceWindow.TypedSetupQuestion, ComparisonText(window));
            Assert.Equal("Keep open", Assert.IsAssignableFrom<Button>(EscFocused(window)).Content);
            EscKey(window);
            await Until(() => EscQuestion(window) is null);
            Assert.True(window.IsVisible); Assert.Equal(1, window.SessionCount);
            Assert.Equal("Projects/Cache", exclusions.Text); Assert.Equal(typed, location.Text);
            // Discarding on purpose closes the tab; as the last tab, it takes the window with it.
            EscKey(window);
            await Until(() => EscQuestion(window) == "Close New analysis?");
            Click(window, "Discard and close");
            await Until(() => !window.IsVisible);
            Assert.Equal(0, window.SessionCount);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    // H-03, review round 2, L4: a setup tab whose form is as it opened closes at once; an edited location asks first.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASetupTabAsksBeforeClosingOnlyWhenItsFormWasEdited(bool edited)
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        string opened = Path.Combine(fixture.Root, "opened with");
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(new DiskSpaceViewModel(fixture.Services), [opened]); window.AddSession(new DiskSpaceViewModel(fixture.Services), []);
            window.Show(); Frame(window);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 0; Frame(window);
            var location = window.GetVisualDescendants().OfType<TextBox>().Single(text => text.IsEffectivelyVisible && AutomationLabel(text) == "Analysis location 1");
            if (edited) location.Text = opened + "-edited";
            Assert.True(location.Focus()); EscKey(window); EscKey(window);
            if (edited)
            {
                await Until(() => EscQuestion(window) == "Close New analysis?");
                Click(window, "Discard and close");
            }
            await Until(() => window.SessionCount == 1);
            Assert.True(window.IsVisible);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task TheCloseKeyActsFromATextBoxOnlyAsAFunctionKey()
    {
        using var styles = new ProductStyles();
        using var first = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await first.RebuildAsync(true);
        using var second = new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }); await second.RebuildAsync(true);
        var map = new Keymap(CommandRegistry.CreateDefault(), new Dictionary<string, string[]> { [CommandIds.DiskSpaceClose] = ["Ctrl+W", "F4"] });
        var window = new DiskSpaceWindow(keymap: () => map);
        try
        {
            window.AddSession(first); window.AddSession(second); window.Show(); Frame(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => text.IsEffectivelyVisible && AutomationLabel(text) == "Filter observations");
            Assert.True(query.Focus()); query.Text = "picture";
            // A remapped close key that edits text stays with the field.
            EscPress(window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
            Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount); Assert.Equal("picture", query.Text);
            // Esc is no longer the close key, but the field still takes it: clear, then leave.
            EscKey(window); Assert.Equal("", query.Text); Assert.Same(query, EscFocused(window));
            EscKey(window); Assert.IsType<TreemapControl>(EscFocused(window));
            EscKey(window); Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount);
            // A function key still closes from a field, as panel commands do in the main window.
            Assert.True(query.Focus()); EscPress(window, Key.F4, PhysicalKey.F4);
            Assert.Equal("Close Fixture (imported) · 2?", EscQuestion(window));
            Click(window, "Close tab"); Frame(window);
            Assert.Equal(1, window.SessionCount); Assert.True(window.IsVisible);
            EscPress(window, Key.W, PhysicalKey.W, RawInputModifiers.Control);
            Assert.Equal("Close Fixture (imported)?", EscQuestion(window));
            Click(window, "Keep open"); Frame(window);
            Assert.Equal(1, window.SessionCount); Assert.True(window.IsVisible);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task IndexedTabsTakeEscLikeMemoryTabs()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles(); await using var fixture = await IndexedFixture.CreateAsync();
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }));
            await window.AddIndexedSessionAsync(fixture.Lease!, AnalysisMetric.Files, cancellation: TestContext.Current.CancellationToken);
            window.Show(); Frame(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Filter indexed observations");
            Assert.True(query.Focus()); query.Text = "name:match-target.bin";
            EscKey(window);
            Assert.Equal("", query.Text); Assert.Same(query, EscFocused(window));
            Assert.True(window.IsVisible); Assert.Equal(2, window.SessionCount); Assert.Null(EscQuestion(window));
            EscKey(window);
            Assert.IsType<TreemapControl>(EscFocused(window));
            // The read-only inspector is left at once, with its text.
            var inspector = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Captured metadata inspector");
            string? shown = inspector.Text; Assert.True(inspector.Focus()); EscKey(window);
            Assert.Equal(shown, inspector.Text); Assert.IsType<TreemapControl>(EscFocused(window)); Assert.Null(EscQuestion(window));
            // On the chart, Esc asks about this tab only.
            EscKey(window);
            Assert.Equal("Close " + DiskSpaceWindow.TabScopeName(fixture.Lease!.Descriptor.Roots) + "?", EscQuestion(window));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text?.EndsWith("Other tabs stay open.", StringComparison.Ordinal) == true);
            EscKey(window);
            Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount);
            EscKey(window); Click(window, "Stop and close");
            await Until(() => window.SessionCount == 1); Frame(window);
            Assert.True(window.IsVisible);
            Assert.Equal("Fixture (imported)", Assert.IsAssignableFrom<TabItem>(window.GetVisualDescendants().OfType<TabControl>().Single().SelectedItem).Header);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
        Assert.Equal(fixture.Payload, File.ReadAllBytes(fixture.PayloadPath));
    }

    [AvaloniaFact]
    public async Task ComparisonTabsTakeEscLikeAnalysisTabs()
    {
        OrdinaryPreparation(); using var fixture = new PreparationFixture(); using var styles = new ProductStyles();
        using var source = new DiskSpaceViewModel(fixture.Services, ImportedFixture()) { Metric = AnalysisMetric.FileSize };
        await source.RebuildAsync(true); await source.SaveNewAsync("escape.fcdsa");
        using var comparison = await source.CompareSavedAsync("escape.fcdsa");
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(source); window.AddSession(comparison); window.Show(); Frame(window);
            window.GetVisualDescendants().OfType<Expander>().Single(expander => AutomationLabel(expander) == "Comparison query and ranking controls").IsExpanded = true; Frame(window);
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(text => AutomationLabel(text) == "Comparison query");
            Assert.True(query.Focus()); query.Text = "change:removed";
            EscKey(window);
            Assert.Equal("", query.Text); Assert.Same(query, EscFocused(window));
            Assert.True(window.IsVisible); Assert.Equal(2, window.SessionCount); Assert.Null(EscQuestion(window));
            // The comparison shows its table until a chart is chosen, so the table takes the keyboard.
            EscKey(window);
            Assert.True(window.GetVisualDescendants().OfType<ListBox>().Single(list => AutomationLabel(list) == "Comparison rows").IsKeyboardFocusWithin);
            EscKey(window);
            Assert.Equal("Close Fixture (comparison)?", EscQuestion(window));
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                text.Text?.EndsWith("Other tabs stay open.", StringComparison.Ordinal) == true);
            EscKey(window);
            Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount);
            EscKey(window); Click(window, "Discard comparison");
            await Until(() => window.SessionCount == 1); Frame(window);
            Assert.True(window.IsVisible);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    [AvaloniaFact]
    public async Task IndexedComparisonTabsTakeEscLikeAnalysisTabs()
    {
        OrdinaryPreparation(); using var styles = new ProductStyles();
        await using var a = await IndexedFixture.CreateAsync(); await using var b = await IndexedFixture.CreateAsync();
        var mapping = new Dictionary<string, string> { [a.Lease!.Descriptor.Roots.Single().Id] = b.Lease!.Descriptor.Roots.Single().Id };
        var window = new DiskSpaceWindow();
        try
        {
            window.AddSession(new DiskSpaceViewModel(Fixture() with { Origin = AnalysisOrigin.ImportedInventory }));
            Assert.True(await window.AddIndexedComparisonSessionAsync(a.Lease, b.Lease, AnalysisMetric.FileSize, mapping, "recorded.fcdsa", TestContext.Current.CancellationToken));
            window.Show(); Frame(window);
            var query = ComparisonControl<TextBox>(window, "Comparison query")!;
            Assert.True(query.Focus()); query.Text = "name:match-target.bin";
            EscKey(window);
            Assert.Equal("", query.Text); Assert.Same(query, EscFocused(window));
            Assert.True(window.IsVisible); Assert.Equal(2, window.SessionCount); Assert.Null(EscQuestion(window));
            var rows = ComparisonControl<ListBox>(window, "Captured comparison rows")!;
            EscKey(window);
            Assert.True(rows.IsKeyboardFocusWithin);
            var details = ComparisonControl<TextBox>(window, "Previous comparison details")!;
            string? shown = details.Text; Assert.True(details.Focus()); EscKey(window);
            Assert.Equal(shown, details.Text); Assert.True(rows.IsKeyboardFocusWithin); Assert.Null(EscQuestion(window));
            EscKey(window);
            Assert.Equal("Close " + DiskSpaceWindow.TabScopeName(b.Lease.Descriptor.Roots) + " (comparison)?", EscQuestion(window));
            EscKey(window);
            Assert.Null(EscQuestion(window)); Assert.Equal(2, window.SessionCount);
            EscKey(window); Click(window, "Discard comparison");
            await Until(() => window.SessionCount == 1); Frame(window);
            Assert.True(window.IsVisible);
        }
        finally { if (window.IsVisible) window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }

    private static void EscKey(Window window) => EscPress(window, Key.Escape, PhysicalKey.Escape);
    private static void EscPress(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        // The key that closes the last tab closes the window, which then takes no release.
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
        // The dialog's focus and the moved keyboard are posted; let them land before the next look.
        Dispatcher.UIThread.RunJobs(); if (window.IsVisible) Frame(window);
    }
    private static IInputElement? EscFocused(Window window) => window.FocusManager?.GetFocusedElement();
    private static ListBox EscVisibleTable(Window window) =>
        window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible && AutomationLabel(list) == "Ranked analysis entries");
    /// <summary>The title of the open question, if any.</summary>
    private static string? EscQuestion(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
        .SingleOrDefault(text => text.IsEffectivelyVisible && text.Classes.Contains("dialogTitle"))?.Text;
}
