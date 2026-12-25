using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// Choices that show words and store tokens (<c>CONVERSION_RULES.md</c> §5): what FileCat 1.2.0 stored keeps its meaning,
/// whatever the words read. The files in <c>Baseline/profile-tokens</c> were written by that version, with the second
/// choice of every list.
/// </summary>
public sealed class TokenChoiceTests
{
    private const string Pseudo = "qps-ploc";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Baseline(string name) => Path.Combine(AppContext.BaseDirectory, "Baseline", "profile-tokens", name);

    // ---- T-06: the chart of a saved view ------------------------------------------------------------------------------

    [Fact]
    public void T06_A_saved_view_of_1_2_0_keeps_its_chart()
    {
        byte[] stored = File.ReadAllBytes(Baseline("analysis-view.json"));
        var catalog = Guid.Parse("6f1d3c2a-9b7e-4d58-8a41-0c5e2f7b9d13");
        using var language = Loc.UseForTest(Pseudo);

        var entry = AnalysisSavedCatalog.DecodeEntry(stored, catalog);

        Assert.Equal(("Sunburst", AnalysisMetric.OnDisk), (entry.View.Chart, entry.View.Metric));
        // The checked-in file ends with a line feed.
        Assert.Equal(System.Text.Encoding.UTF8.GetString(stored).TrimEnd('\n'), System.Text.Encoding.UTF8.GetString(AnalysisSavedCatalog.EncodeEntry(catalog, entry)));
    }

    // ---- T-13, T-46, T-57: the settings and the window's panels ---------------------------------------------------------

    [AvaloniaFact]
    public void Settings_of_1_2_0_are_saved_with_every_property_unchanged() =>
        WithProfile((services, vm) =>
        {
            services.Settings.HistorySize++;
            services.SaveSettings();

            Assert.Equal([$"HistorySize: {services.Settings.HistorySize - 1} -> {services.Settings.HistorySize}"],
                Differences("settings.json", services.Paths.SettingsFile));
        });

    [AvaloniaFact]
    public void A_workspace_of_1_2_0_is_saved_with_every_property_unchanged() =>
        WithProfile((services, vm) =>
        {
            vm.Initialize(vm.LoadSavedWorkspace());
            File.Delete(services.Paths.WorkspaceFile);
            vm.SaveWorkspace(null);

            // The focused name is that of the first drive, which each computer has its own of.
            Assert.DoesNotContain(Differences("workspace.json", services.Paths.WorkspaceFile), line => !line.Contains("FocusName", StringComparison.Ordinal));
        });

    /// <summary>Every page is built from the stored tokens and read back: OK may change none of them.</summary>
    [AvaloniaFact]
    public async Task OK_in_Settings_stores_the_tokens_of_1_2_0_again()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var language = Loc.UseForTest(Pseudo);
        using var profile = new Profile();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: profile.Paths);
        try
        {
            services.Settings.HistorySize++;
            var showing = SettingsDialog.ShowAsync(vm);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Accept(window);
            await showing.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            var differences = Differences("settings.json", services.Paths.SettingsFile);
            Assert.Contains(differences, line => line.StartsWith("HistorySize: ", StringComparison.Ordinal));
            string[] tokens = ["Theme:", "RowDensity:", "DateFormat:", "Terminal.", "DefaultVerify:", "Associations", "Appearance.", "FileListRules"];
            Assert.DoesNotContain(differences, line => tokens.Any(token => line.StartsWith(token, StringComparison.Ordinal)));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    private static void WithProfile(Action<AppServices, MainViewModel> check)
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var language = Loc.UseForTest(Pseudo);
        using var profile = new Profile();
        using var services = AppServices.CreateForPaths(profile.Paths);
        var vm = new MainViewModel(services);
        try { check(services, vm); }
        finally { vm.DisposeWorkspaceAutosaveSlot(); }
    }

    // ---- T-52: the pages of Settings ----------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task T52_Every_page_of_Settings_opens_by_its_value()
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(width: 1000, height: 680);
        using var language = Loc.UseForTest(Pseudo);
        try
        {
            foreach (var page in Enum.GetValues<SettingsPage>())
            {
                var showing = vm.ShowSettingsAsync(page);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var card = Assert.Single(window.GetVisualDescendants().OfType<DialogCard>());
                var tabs = Assert.Single(card.GetVisualDescendants().OfType<TabControl>(), tabs => tabs.Items.OfType<TabItem>().Any(tab => tab.Tag is SettingsPage));
                Assert.Equal(page, Assert.IsType<TabItem>(tabs.SelectedItem).Tag);
                Assert.Equal(Enum.GetValues<SettingsPage>(), tabs.Items.OfType<TabItem>().Select(tab => tab.Tag).OfType<SettingsPage>());
                window.GetVisualDescendants().OfType<Button>().Single(button => button.IsCancel && InFooter(button))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await showing.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    // ---- T-53: the button that an interrupted operation asks for ----------------------------------------------------------

    [AvaloniaTheory]
    [InlineData(nameof(JobKind.Copy), "reviewCleanup")]
    [InlineData(nameof(JobKind.StorageTransform), "reviewReport")]
    public void T53_The_action_of_an_interrupted_operation_is_scrolled_into_view(string kind, string action)
    {
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(width: 640, height: 420);
        using var language = Loc.UseForTest(Pseudo);
        try
        {
            vm.Operations.IsOpen = true;
            // Retained files of an unfinished archive write can be cleaned up; changes of the storage are only reported.
            var job = new InterruptedJob(Path.Combine(root, "journal"), kind, "Interrupted", DateTime.UtcNow,
                [Path.Combine(root, "source")], Path.Combine(root, "target"), [], [], 0, 1)
            { ArchiveTransactions = new([], HasRecords: kind == nameof(JobKind.Copy), null) };
            var item = new InterruptedJobViewModel(job, archiveCleanupAvailable: true);
            vm.Operations.Interrupted.Add(item);
            Layout(window);
            Assert.Same(item, vm.Operations.SelectedInterrupted);

            var view = window.GetVisualDescendants().OfType<OperationsView>().Single();
            var recovery = view.FindControl<ScrollViewer>("RecoveryScroll")!;
            Assert.True(recovery.Extent.Height > recovery.Viewport.Height + 1, "The fixture must exercise a clipped recovery card.");
            var button = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains(action) && button.IsEffectivelyVisible);
            Assert.Same(item, button.Tag);
            double Middle() => button.TranslatePoint(new Point(0, button.Bounds.Height / 2), recovery)!.Value.Y;
            recovery.Offset = default;
            Layout(window);
            Assert.True(Middle() > recovery.Viewport.Height, "The fixture must start with the button out of view.");
            typeof(OperationsView).GetMethod("RevealRecoveryAction", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, null);
            Layout(window);

            Assert.InRange(Middle(), 0, recovery.Viewport.Height);
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    // ---- T-57: the built-in rules of a file list -------------------------------------------------------------------------

    [Theory]
    [InlineData("Names and folders", "names")]
    [InlineData("All info", "all")]
    [InlineData("files ONLY", "files")]
    [InlineData("Full paths", "paths")]
    [InlineData("My list", null)]
    [InlineData("files", null)]
    public void T57_A_built_in_rule_is_known_by_its_own_token(string name, string? id)
    {
        using var language = Loc.UseForTest(Pseudo);
        Assert.Equal(id, FileListRule.BuiltInId(name));
    }

    [Fact]
    public void T57_The_token_is_not_stored()
    {
        var rule = FileListRule.BuiltIns[0];
        Assert.Equal(["names", "all", "files", "paths"], FileListRule.BuiltIns.Select(rule => rule.Id));
        var stored = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new AppSettings { FileListRules = [rule] }, StateJsonContext.Default.AppSettings))!;
        Assert.Equal(["Name", "Template", "Recursive", "IncludeFiles", "IncludeFolders"],
            stored["FileListRules"]![0]!.AsObject().Select(property => property.Key));
    }

    /// <summary>The fixture holds a rule named as a built-in one, which an earlier FileCat let settings have.</summary>
    [AvaloniaFact]
    public async Task T57_A_saved_rule_with_a_built_in_name_is_not_listed_and_none_can_be_saved()
    {
        using var authority = ProcessAuthorityScopes.Ordinary();
        using var language = Loc.UseForTest(Pseudo);
        using var profile = new Profile();
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: profile.Paths);
        try
        {
            var showing = FileListDialog.ShowAsync(vm, vm.ActiveTab!);
            Layout(window);
            var card = Assert.Single(window.GetVisualDescendants().OfType<DialogCard>());
            var rules = card.GetVisualDescendants().OfType<ComboBox>().Single(box => box.ItemsSource!.Cast<string>().Contains("My list"));
            Assert.Equal([DialogsMsg.ListNamesAndFolders, DialogsMsg.ListAllInfo, DialogsMsg.ListFilesOnly, DialogsMsg.ListFullPaths, "My list"],
                rules.ItemsSource!.Cast<string>());

            // "Save rule as…" refuses the names of a built-in rule, the stored one and the shown one, however they are written.
            rules.SelectedIndex = FileListRule.BuiltIns.Length;
            card.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == DialogsMsg.ListSaveRule)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);
            var name = window.GetVisualDescendants().OfType<DialogCard>().Last().GetVisualDescendants().OfType<TextBox>().Single();
            Assert.Equal("My list", name.Text);
            foreach (string taken in new[] { " full PATHS ", $" {DialogsMsg.ListFullPaths.ToUpperInvariant()} " })
            {
                name.Text = taken;
                Layout(window);
                Assert.False(Default(window).IsEnabled, taken);
            }
            name.Text = "Mine too";
            Layout(window);
            Accept(window);
            Layout(window);
            Assert.Equal(["My list", "Files only", "Mine too"], services.Settings.FileListRules.Select(rule => rule.Name));

            window.GetVisualDescendants().OfType<Button>().Single(button => button.IsCancel && InFooter(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(await showing.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        }
        finally { AccessibilityTests.Close(services, window, root); }
    }

    // ---- Support ------------------------------------------------------------------------------------------------------

    /// <summary>A state folder that holds the settings and the workspace which FileCat 1.2.0 wrote.</summary>
    private sealed class Profile : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "filecat-app-tests", Guid.NewGuid().ToString("N"));

        public Profile()
        {
            Paths = AppPaths.Resolve(overrideRoot: _root);
            Directory.CreateDirectory(Paths.SettingsDirectory);
            File.Copy(Baseline("settings.json"), Paths.SettingsFile);
            File.Copy(Baseline("workspace.json"), Paths.WorkspaceFile);
        }

        public AppPaths Paths { get; }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>What a saved file lacks of the baseline or holds otherwise, as "path: before -> after". Something new is no difference.</summary>
    private static List<string> Differences(string baseline, string saved)
    {
        var differences = new List<string>();
        Walk(JsonNode.Parse(File.ReadAllText(Baseline(baseline))), JsonNode.Parse(File.ReadAllText(saved)), "");
        return differences;

        void Walk(JsonNode? before, JsonNode? after, string place)
        {
            if (before is JsonObject old && after is JsonObject now)
            {
                foreach (var (name, value) in old) Walk(value, now[name], place.Length == 0 ? name : place + "." + name);
            }
            else if (before is JsonArray olds && after is JsonArray nows && olds.Count == nows.Count)
            {
                for (int i = 0; i < olds.Count; i++) Walk(olds[i], nows[i], $"{place}[{i}]");
            }
            else if (!JsonNode.DeepEquals(before, after)) differences.Add($"{place}: {before?.ToJsonString() ?? "null"} -> {after?.ToJsonString() ?? "null"}");
        }
    }

    private static bool InFooter(Button button) => button.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("dialogFooter"));

    /// <summary>The default button of the dialog in front.</summary>
    private static Button Default(Window window) => window.GetVisualDescendants().OfType<DialogCard>().Last()
        .GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault && InFooter(button));

    private static void Accept(Window window)
    {
        Assert.True(Default(window).IsEffectivelyEnabled);
        Default(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
