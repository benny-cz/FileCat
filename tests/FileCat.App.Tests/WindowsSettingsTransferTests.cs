using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.State;

namespace FileCat.App.Tests;

public sealed class WindowsSettingsTransferTests
{
    private const string Baseline = """
        {
          "SchemaVersion": 1, "Theme": "Psychedelic", "DateFormat": "'Custom date' yyyy-MM-dd",
          "Editor": { "Executable": "private-editor.exe", "FutureToolField": "preserve" },
          "Terminal": { "Shell": "auto", "Defaults": 1 },
          "FutureSetting": { "Preserve": true }
        }
        """;

    [Fact]
    public void Transfer_only_contains_allowed_fields_and_refuses_invalid_payloads()
    {
        string text = AppearanceTransferV1.Export(new AppSettings
        {
            Theme = "Terminal",
            FontSize = 17.5,
            RowDensity = "Comfortable",
            ShowToolbar = false,
            ShowCommandLine = false,
            DateFormat = "private format",
            Editor = new ToolDefinition { Executable = "private-editor.exe" },
            RemoteProfiles = [new RemoteProfile { Host = "private-host" }],
            CheckForUpdates = false,
        }, ThemeManager.Names);
        Assert.DoesNotContain("private", text);
        Assert.DoesNotContain("CheckForUpdates", text);
        var target = new AppSettings { DateFormat = "yyyy-MM-dd HH:mm" };
        Parse(text).ApplyTo(target);
        Assert.Equal("Terminal", target.Theme);
        Assert.Equal(17.5, target.FontSize);
        Assert.Equal("Comfortable", target.RowDensity);
        Assert.False(target.ShowToolbar);
        Assert.False(target.ShowCommandLine);
        Assert.Equal("yyyy-MM-dd HH:mm", target.DateFormat);
        Assert.Null(target.Editor);
        Assert.Empty(target.RemoteProfiles);
        Assert.True(target.CheckForUpdates);
        foreach (string invalid in new[]
        {
            text.Replace("Appearance-1", "Appearance-2"),
            text.Replace("{", "{\"Editor\":\"command\","),
            text.Replace("{", "{\"Theme\":\"Classic\","),
            text.Replace("\"Terminal\"", "\"C:/theme\""),
            text.Replace("17.5", "1e999"),
            text.Replace("17.5", "25"),
            text + new string(' ', AppearanceTransferV1.MaxCharacters),
            Baseline,
        })
            Assert.False(AppearanceTransferV1.TryParse(invalid, ThemeManager.Names, out _));
    }

    [AvaloniaFact]
    public async Task Normal_copy_and_session_apply_leave_baseline_and_rotating_backup_byte_identical()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string previous = ThemeManager.RequestedName;
        string fixture = NewFixture();
        var paths = AppPaths.Resolve("Work", dataRoot: fixture);
        Seed(paths, Baseline.Replace("Psychedelic", "Terminal", StringComparison.Ordinal));
        var baseline = Hashes(paths);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: paths);
        try
        {
            var settings = SettingsDialog.ShowAsync(vm);
            Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Desktop theme")
                .SelectedIndex = ThemeManager.Names.ToList().IndexOf("ClassicDark");
            Assert.Equal("ClassicDark", ThemeManager.RequestedName);
            Click(window, SettingsMsg.CopyBetweenSessions);
            Click(window, "Copy saved appearance for administrator");
            string text = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Appearance text to copy").Text!;
            var otherSession = new AppSettings();
            ParseAny(text).ApplyTo(otherSession);
            Assert.Equal("Terminal", otherSession.Theme);
            Assert.Null(otherSession.Editor);
            Click(window, "Close");
            Click(window, "Cancel");
            await settings.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Terminal", ThemeManager.RequestedName);
            vm.SaveWorkspace(null);
            Assert.Equal(baseline, Hashes(paths));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
            ThemeManager.Apply(previous);
            FileCat.Tests.TestCleanup.DeleteTree(fixture);
        }
    }

    [AvaloniaFact]
    public async Task Enter_on_normal_reverse_review_keeps_the_baseline()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string fixture = NewFixture();
        var paths = AppPaths.Resolve(overrideRoot: fixture);
        Seed(paths);
        var baseline = Hashes(paths);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: paths);
        try
        {
            var settings = SettingsDialog.ShowAsync(vm);
            Click(window, SettingsMsg.CopyBetweenSessions);
            window.GetVisualDescendants().OfType<Expander>().Single(x => Equals(x.Header, "Copy back…")).IsExpanded = true;
            Click(window, "Review administrator appearance");
            window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Appearance text").Text =
                AppearanceTransferV1.Export(new AppSettings { Theme = "Classic" }, ThemeManager.Names);
            Click(window, "Review");
            var keep = Assert.Single(window.GetVisualDescendants().OfType<Button>(), x => Equals(x.Content, "Keep my settings"));
            Assert.True(keep.IsDefault);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Click(window, "Close");
            Click(window, "Cancel");
            await settings.WaitAsync(TimeSpan.FromSeconds(5));
            vm.SaveWorkspace(null);
            Assert.Equal("Psychedelic", services.Settings.Theme);
            Assert.Equal(baseline, Hashes(paths));
            Assert.Empty(Directory.EnumerateFiles(paths.SettingsDirectory, "*.appearance-*"));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
            FileCat.Tests.TestCleanup.DeleteTree(fixture);
        }
    }

    [Fact]
    public void Ordinary_windows_settings_merge_disjoint_session_edits_but_refuse_same_field_conflicts()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var first = new WindowsSettingsFile(paths.SettingsFile);
            var second = new WindowsSettingsFile(paths.SettingsFile);
            var firstLive = first.Load(out _);
            var secondLive = second.Load(out _);
            firstLive.ShowHidden = !firstLive.ShowHidden;
            first.Save(firstLive);
            secondLive.DateFormat = "yyyy/MM/dd";
            second.Save(secondLive);

            var merged = JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!;
            Assert.Equal(firstLive.ShowHidden, merged["ShowHidden"]!.GetValue<bool>());
            Assert.Equal("yyyy/MM/dd", merged["DateFormat"]!.GetValue<string>());
            Assert.True(merged["FutureSetting"]!["Preserve"]!.GetValue<bool>());
            Assert.Equal("preserve", merged["Editor"]!["FutureToolField"]!.GetValue<string>());

            var third = new WindowsSettingsFile(paths.SettingsFile);
            var fourth = new WindowsSettingsFile(paths.SettingsFile);
            var thirdLive = third.Load(out _);
            var fourthLive = fourth.Load(out _);
            thirdLive.Theme = "Terminal";
            third.Save(thirdLive);
            string committed = Hash(paths.SettingsFile);
            fourthLive.Theme = "Classic";
            Assert.Contains("Theme", Assert.Throws<IOException>(() => fourth.Save(fourthLive)).Message);
            Assert.Equal(committed, Hash(paths.SettingsFile));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public void Reverse_review_needs_explicit_commit_and_preserves_other_values_through_save_and_undo()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var original = Hashes(paths);
            var store = new WindowsSettingsFile(paths.SettingsFile);
            var live = store.Load(out _);
            var other = new WindowsSettingsFile(paths.SettingsFile);
            var stale = other.Load(out _);
            var review = store.ReviewReplacement(NewAppearance("Terminal"));
            Assert.Contains(review.Changes, change => change.ToString().Contains("Psychedelic → Terminal"));
            store.Save(live); // Leaving the review uncommitted is the same as canceling it.
            Assert.Equal(original, Hashes(paths));
            Assert.Equal("Psychedelic", live.Theme);

            string backup = store.ReplaceAppearance(review, live);
            Assert.Equal(original.Primary, Hash(backup));
            Assert.Equal(original.Backup, Hashes(paths).Backup);
            Assert.Equal("Terminal", live.Theme);
            Assert.Throws<IOException>(() => other.Save(stale));

            live.ShowHidden = !live.ShowHidden;
            store.Save(live);
            var saved = JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!;
            Assert.True(saved["FutureSetting"]!["Preserve"]!.GetValue<bool>());
            Assert.Equal("preserve", saved["Editor"]!["FutureToolField"]!.GetValue<string>());
            Assert.Equal(original.Primary, Hash(backup));

            var reopened = new WindowsSettingsFile(paths.SettingsFile);
            var reopenedLive = reopened.Load(out _);
            reopened.ReplaceAppearance(reopened.ReviewUndo(), reopenedLive);
            Assert.Equal("Psychedelic", reopenedLive.Theme);
            Assert.Equal("'Custom date' yyyy-MM-dd", reopenedLive.DateFormat);
            Assert.Equal(live.ShowHidden, reopenedLive.ShowHidden);
            Assert.Empty(Directory.EnumerateFiles(paths.SettingsDirectory, "*.tmp"));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public void V2_reverse_review_replaces_and_undoes_fonts_themes_and_rules_as_one_checked_profile()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var original = Hashes(paths);
            var store = new WindowsSettingsFile(paths.SettingsFile);
            var live = store.Load(out _);
            var incoming = new AppSettings { Theme = "Classic", FontFamily = "Consolas" };
            incoming.Appearance.ListFontFamily = "Consolas";
            incoming.Appearance.ContentFontFamily = "Cascadia Mono";
            incoming.Appearance.PresetOverrides["Classic"] = new() { ["TextArchive"] = "#123456" };
            incoming.Appearance.HighlightRules.Add(new PanelHighlightRule
            {
                Id = "rule-" + new string('a', 32), Name = "Reports", Glob = "*.log", NameColor = "#123456",
            });
            var review = store.ReviewReplacement(AppearanceTransferV2.Capture(incoming));
            Assert.Contains(review.Changes, change => change.ToString().Contains("Interface font"));
            Assert.Contains(review.Changes, change => change.ToString().Contains("TextArchive"));
            Assert.Contains(review.Changes, change => change.ToString().Contains("Panel rule"));
            string backup = store.ReplaceAppearance(review, live);
            Assert.Equal(original.Primary, Hash(backup));
            Assert.Equal("Consolas", live.FontFamily);
            Assert.Equal("#123456", live.Appearance.PresetOverrides["Classic"]["TextArchive"]);
            Assert.Equal("*.log", live.Appearance.HighlightRules.Single().Glob);
            var saved = JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!;
            Assert.True(saved["FutureSetting"]!["Preserve"]!.GetValue<bool>());
            Assert.Equal("#123456", saved["Appearance"]!["PresetOverrides"]!["Classic"]!["TextArchive"]!.GetValue<string>());
            var reopened = new WindowsSettingsFile(paths.SettingsFile);
            var reopenedLive = reopened.Load(out _);
            reopened.ReplaceAppearance(reopened.ReviewUndo(), reopenedLive);
            Assert.Equal("Psychedelic", reopenedLive.Theme);
            Assert.Equal(string.Empty, reopenedLive.FontFamily);
            Assert.Empty(reopenedLive.Appearance.PresetOverrides);
            Assert.Empty(reopenedLive.Appearance.HighlightRules);
            Assert.Null(JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!["Appearance"]);
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public void Changed_or_read_only_destination_refuses_replacement_and_preserves_live_settings()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var store = new WindowsSettingsFile(paths.SettingsFile);
            var live = store.Load(out _);
            var review = store.ReviewReplacement(NewAppearance());

            File.SetAttributes(paths.SettingsFile, FileAttributes.ReadOnly);
            try { Assert.Throws<IOException>(() => store.ReplaceAppearance(review, live)); }
            finally { File.SetAttributes(paths.SettingsFile, FileAttributes.Normal); }
            Assert.Equal("Psychedelic", live.Theme);
            Assert.Empty(Directory.EnumerateFiles(paths.SettingsDirectory, "*.appearance-*"));

            File.AppendAllText(paths.SettingsFile, " ");
            var changed = Hashes(paths);
            Assert.Throws<IOException>(() => store.ReplaceAppearance(review, live));
            Assert.Equal(changed, Hashes(paths));
            Assert.Equal("Psychedelic", live.Theme);
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public void Export_refuses_missing_corrupt_and_future_primary_without_using_its_backup()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var store = new WindowsSettingsFile(paths.SettingsFile);
            foreach (string invalid in new[] { "{", "{\"SchemaVersion\":999}", "{\"Theme\":\"System\",\"Theme\":\"Classic\"}" })
            {
                File.WriteAllText(paths.SettingsFile, invalid);
                var before = Hashes(paths);
                Assert.Throws<IOException>(() => store.ReadSaved());
                Assert.Equal(before, Hashes(paths));
            }
            File.Delete(paths.SettingsFile);
            Assert.Throws<FileNotFoundException>(() => store.ReadSaved());
            Assert.Single(Directory.EnumerateFiles(paths.SettingsDirectory));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [Fact]
    public void Blocked_atomic_replace_retains_verified_backup_and_cleans_staging()
    {
        if (!OperatingSystem.IsWindows() || WindowsTokenAuthority.IsHighIntegrity) return;
        string root = NewFixture();
        try
        {
            var paths = AppPaths.Resolve(overrideRoot: root);
            Seed(paths);
            var before = Hashes(paths);
            var store = new WindowsSettingsFile(paths.SettingsFile);
            var live = store.Load(out _);
            var review = store.ReviewReplacement(NewAppearance());
            using var held = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Throws<IOException>(() => store.ReplaceAppearance(review, live));
            Assert.Equal(before, Hashes(paths));
            Assert.Equal("Psychedelic", live.Theme);
            string backup = Assert.Single(Directory.EnumerateFiles(paths.SettingsDirectory, "*.appearance-*.bak.recovery"));
            Assert.Equal(before.Primary, Hash(backup));
            Assert.Empty(Directory.EnumerateFiles(paths.SettingsDirectory, "*.tmp"));
        }
        finally { FileCat.Tests.TestCleanup.DeleteTree(root); }
    }

    [AvaloniaFact]
    public async Task High_token_applies_only_in_memory_and_fresh_session_uses_defaults()
    {
        if (!OperatingSystem.IsWindows() || !WindowsTokenAuthority.IsHighIntegrity)
            Assert.Skip("Run in a high-integrity Windows test process.");
        string previous = ThemeManager.RequestedName;
        string fixture = NewFixture();
        var paths = AppPaths.Resolve(dataRoot: fixture);
        Seed(paths);
        var before = Hashes(paths);
        var (services, vm, window, root) = AccessibilityTests.OpenMainWindow(statePaths: paths);
        try
        {
            Assert.Equal("System", services.Settings.Theme);
            Assert.Null(services.AdministratorTransfers);
            Assert.Throws<IOException>(() => new WindowsSettingsFile(paths.SettingsFile).ReadSaved());
            var settings = SettingsDialog.ShowAsync(vm);
            Click(window, SettingsMsg.CopyBetweenSessions);
            Click(window, "Use copied appearance for this session");
            var input = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Appearance text");
            input.Text = AppearanceTransferV1.Export(new AppSettings { Theme = "Terminal", FontSize = 17 }, ThemeManager.Names);
            Click(window, "Review");
            Click(window, "Apply for this session");
            await settings.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Terminal", services.Settings.Theme);
            Assert.Equal("Terminal", ThemeManager.RequestedName);
            Assert.Equal(17, vm.ListFontSize);
            settings = SettingsDialog.ShowAsync(vm);
            Click(window, SettingsMsg.CopyBetweenSessions);
            window.GetVisualDescendants().OfType<Expander>().Single(x => Equals(x.Header, "Copy back…")).IsExpanded = true;
            Click(window, "Copy this session’s appearance");
            string copied = window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Appearance text to copy").Text!;
            var imported = new AppSettings();
            ParseAny(copied).ApplyTo(imported);
            Assert.Equal("Terminal", imported.Theme);
            Click(window, "Close");
            Click(window, "Close");
            await settings.WaitAsync(TimeSpan.FromSeconds(5));
            vm.SaveWorkspace(null);
            Assert.Equal(before, Hashes(paths));
            using var restarted = AppServices.CreateForPaths(paths);
            Assert.Equal("System", restarted.Settings.Theme);
            Assert.Equal(before, Hashes(paths));
        }
        finally
        {
            AccessibilityTests.Close(services, window, root);
            ThemeManager.Apply(previous);
            FileCat.Tests.TestCleanup.DeleteTree(fixture);
        }
    }

    private static string NewFixture() =>
        Path.Combine(Path.GetTempPath(), "filecat-appearance-test-" + Guid.NewGuid().ToString("N"));

    private static void Seed(AppPaths paths, string primary = Baseline)
    {
        File.WriteAllText(paths.SettingsFile, primary);
        File.WriteAllText(paths.SettingsFile + ".bak", """{"Theme":"ClassicDark"}""");
    }

    private static (string Primary, string Backup) Hashes(AppPaths paths) =>
        (Hash(paths.SettingsFile), Hash(paths.SettingsFile + ".bak"));

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static AppearanceTransferV1 NewAppearance(string theme = "Classic") => Parse(AppearanceTransferV1.Export(
        new AppSettings { Theme = theme, DateFormat = "Culture" }, ThemeManager.Names));

    private static AppearanceTransferV1 Parse(string text)
    {
        Assert.True(AppearanceTransferV1.TryParse(text, ThemeManager.Names, out var transfer));
        return Assert.IsType<AppearanceTransferV1>(transfer);
    }

    private static AppearanceTransfer ParseAny(string text)
    {
        Assert.True(AppearanceTransfer.TryParse(text, ThemeManager.Names, out var transfer));
        return Assert.IsAssignableFrom<AppearanceTransfer>(transfer);
    }

    private static void Click(Window window, string text)
    {
        Dispatcher.UIThread.RunJobs();
        var button = window.GetVisualDescendants().OfType<Button>().Last(b => Equals(b.Content, text) && b.IsEffectivelyVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
